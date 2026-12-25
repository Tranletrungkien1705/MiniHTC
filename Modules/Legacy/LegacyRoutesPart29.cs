using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Closure;
using MiniHTC.Services;
using VinaCore.Core.Auth;
using VinaCore.Core.Consent;
using VinaCore.Core.Copilot;
using VinaCore.Core.Data;
using static MiniHTC.Modules.Legacy.HtcLegacyShared;

namespace MiniHTC.Modules.Legacy;

internal static partial class LegacyRoutesRegistry
{
    internal static void MapLegacyPart29(this WebApplication app)
    {

        app.MapPost("/api/discounts", async (DiscountDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.EffectiveDate is null) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần EffectiveDate." });
            if (dto.DiscountPercent < 0 || dto.PenaltyPercent < 0) return Results.BadRequest(new { error = "ErrHTC.PaymentGuaranteeCreate_InvalidDiscountPercent", message = "Tỉ lệ chiết khấu/phạt không hợp lệ." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var ed = dto.EffectiveDate.Value.Date;
            var d = await db.Discounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.EffectiveDate == ed);
            if (d is null) { d = new Discount { OrgId = t.OrgId, EffectiveDate = ed, CreatedDate = now, CreatedBy = who }; db.Discounts.Add(d); }
            d.EffectiveDateEnd = dto.EffectiveDateEnd;
            d.DiscountPercent = dto.DiscountPercent; d.PenaltyPercent = dto.PenaltyPercent; d.PenaltyPercentTCKT = dto.PenaltyPercentTCKT;
            d.FnExpPercent = dto.FnExpPercent; d.PmtDsTCGPercent = dto.PmtDsTCGPercent; d.Status = dto.Status ?? "1"; d.UpdatedAt = now;
            d.LogLUDateTime = now; d.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { d.EffectiveDate, d.EffectiveDateEnd, d.DiscountPercent, d.PenaltyPercent, d.CreatedDate, d.CreatedBy, d.LogLUDateTime, d.LogLUBy });
        }).RequireAuthorization();


        // audit 2026-09-03: btnDelDb_Click gốc đánh dấu dòng DELETE rồi gộp vào Apply — port trước thiếu hoàn toàn thao tác xoá.
        app.MapDelete("/api/discounts/{effectiveDate}", async (DateTime effectiveDate, AppDbContext db, ITenantContext t) =>
        {
            var ed = effectiveDate.Date;
            var d = await db.Discounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.EffectiveDate == ed);
            if (d is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstDiscountNotFound", effectiveDate = ed });
            db.Discounts.Remove(d);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = ed });
        }).RequireAuthorization();


        // ===== Xe kho bảo dưỡng gia hạn (StoF_MaintainMain — port 1:1 FrmMaintenanceWarehouse) =====
        // ⛔ #B06 HỢP NHẤT THỰC THỂ SONG TRÙNG (ca sau #56 `RD_ReqInvoice`, #60 `Sto_DlvMinutes`):
        //    cụm này trước đây ghi vào `MaintainExt` RIÊNG, trong khi `StoFMaintainMain` cũng port
        //    **cùng bảng nguồn `StoF_MaintainMain`**. Giữ `StoFMaintainMain` (đúng khoá + có `MtnStatusMain`,
        //    `UserCodeMtn`, kho đầu/hiện tại) và mang trọn nhóm `MtnExt*` sang. `MaintainExt` NGƯNG ghi.
        // Trace twin LIVE: `btnSave_Click` → `MaintenanceService.StoF_MaintainMain_UpdMtnExtIn` → WS
        //   (`WSHTC.asmx.cs:16546`) → **`_biz.StoF_MaintainMain_UpdMtnExtIn_New20181115`**
        //   (`BizHTC.StorageFG.Frm.cs:2139`); `btnOutWarehouse_Click` → `…_UpdMtnExtOut_New20181115` (:2414).
        //   Bản CHẾT: `Delete.BizHTC.Report.cs:160877/161149` (WS không gọi).
        app.MapGet("/api/maintext", async (AppDbContext db, ITenantContext t, string? status, string? storage, string? sfMtnNo) =>
        {
            var q = db.StoFMaintainMains.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(m => m.MtnExtStatusMain == status);
            // Nguồn `StoF_MaintainMain_Get(cboStorage)` lọc theo KHO HIỆN TẠI của xe.
            if (!string.IsNullOrWhiteSpace(storage)) q = q.Where(m => m.StorageCodeCurrent == storage);
            if (!string.IsNullOrWhiteSpace(sfMtnNo)) q = q.Where(m => m.SfMtnNo == sfMtnNo);
            var rows = await q.OrderByDescending(m => m.Id).Take(500).AsNoTracking().ToListAsync();
            var slipNos = rows.Select(r => r.SfMtnNo).Distinct().ToList();
            // 🔴 Luật HIỂN THỊ của nguồn (`FrmMaintenanceWarehouse.cs:99`): `MtnExtStartDTime` bị GHI ĐÈ bằng
            //    `APPROVEEVALDATETIME` của phiếu bảo trì cùng `SF_MtnNo` — KHÔNG phải giờ bấm nút.
            var slips = await db.StoFMaintains.Where(s => s.OrgId == t.OrgId && slipNos.Contains(s.SfMtnNo))
                .Select(s => new { s.SfMtnNo, s.ApproveEvalDateTime }).ToListAsync();
            var items = rows.Select(m => new
            {
                sfMtnNo = m.SfMtnNo, vin = m.VIN, m.MtnTp, m.ModelCode,
                m.StorageCodeInit, m.StorageCodeCurrent, m.UserCodeMtn, m.UserCodeMtnExt,
                mtnExtStartDTime = slips.FirstOrDefault(s => s.SfMtnNo == m.SfMtnNo)?.ApproveEvalDateTime ?? m.MtnExtStartDTime,
                mtnExtStartDTimeStored = m.MtnExtStartDTime,     // giá trị THẬT trong DB, tách khỏi giá trị hiển thị
                m.MtnExtEndDTime, m.MtnExtRemark,
                // rỗng ⇒ ép "NG" (FrmMaintenanceWarehouse.cs:95-96)
                mtnExtStatusMain = string.IsNullOrWhiteSpace(m.MtnExtStatusMain) ? "NG" : m.MtnExtStatusMain,
                m.MtnStatusMain, m.BeforeMtnStatusMain, m.AfterMtnStatusMain,
                m.MapLatitude, m.MapLongitude, m.Remark, m.LogLUDateTime, m.LogLUBy
            }).ToList();
            return Results.Ok(new
            {
                count = items.Count,
                inProgress = items.Count(x => x.mtnExtStatusMain == "IN"),
                done = items.Count(x => x.mtnExtStatusMain == "OUT"),
                items
            });
        }).RequireAuthorization();


        app.MapPost("/api/maintext", async (MaintExtDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.Vin)) return Results.BadRequest(new { error = "Cần Vin." });
            if (string.IsNullOrWhiteSpace(dto.SfMtnNo)) return Results.BadRequest(new { error = "Cần SfMtnNo — nguồn khoá theo cặp (SF_MtnNo, VIN)." });
            var vin = dto.Vin.Trim().ToUpperInvariant();
            var no = dto.SfMtnNo!.Trim().ToUpperInvariant();
            var m = await db.StoFMaintainMains.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SfMtnNo == no && x.VIN == vin);
            if (m is null)
            {
                var slip = await db.StoFMaintains.FirstOrDefaultAsync(s => s.OrgId == t.OrgId && s.SfMtnNo == no);
                m = new StoFMaintainMain { OrgId = t.OrgId, SfMtnNo = no, VIN = vin, StoFMaintainId = slip?.Id ?? 0, MtnExtStatusMain = "NG" };
                db.StoFMaintainMains.Add(m);
            }
            m.ModelCode = dto.ModelCode; m.StorageCodeCurrent = dto.StorageCode;
            // `gvMaintenanceWarehouse_ShowingEditor` chỉ cho sửa tay 3 cột: UserCodeMtnExt / MtnExtStatusMain / MtnExtRemark.
            m.MtnExtRemark = dto.MtnExtRemark; m.UserCodeMtnExt = dto.UserCodeMtnExt;
            m.LogLUDateTime = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { m.SfMtnNo, vin = m.VIN, status = m.MtnExtStatusMain });
        }).RequireAuthorization();


        // Vào (MtnExtIn) / Ra (MtnExtOut) bảo dưỡng gia hạn — port guard của
        // `StoF_MaintainMain_UpdMtnExtIn_New20181115` (:2244-2263) và `…Out…` (:2515-2536).
        app.MapPost("/api/maintext/{vin}/{action}", async (string vin, string action, MaintExtActionDto? dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("in" or "out")) return Results.BadRequest(new { error = "action = in|out" });
            vin = vin.Trim().ToUpperInvariant();
            var no = (dto?.SfMtnNo ?? "").Trim().ToUpperInvariant();
            if (no.Length == 0) return Results.BadRequest(new { error = "Cần SfMtnNo — nguồn khoá theo cặp (SF_MtnNo, VIN)." });
            var m = await db.StoFMaintainMains.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SfMtnNo == no && x.VIN == vin);
            // `StoF_MaintainMain_CheckDB(..., strFlagExistToCheck = Flag.Yes)`
            if (m is null) return Results.NotFound(new { sfMtnNo = no, vin });
            // `strMtnStatusMainToCheck = TConst.MtnStatus.Approve` ⇒ chỉ dòng đã DUYỆT bảo trì ("A").
            if (m.MtnStatusMain != "A") return Results.BadRequest(new { error = "Dòng bảo trì chưa duyệt (MtnStatusMain phải = 'A')." });
            // `strAfterMtnStatusMainToCheck = TConst.Flag.Inactive` ⇒ trạng thái SAU bảo trì phải = "0".
            if ((m.AfterMtnStatusMain ?? "0") != "0") return Results.BadRequest(new { error = "AfterMtnStatusMain phải = '0'." });
            // 🔴 CẢ HAI hàm (In lẫn Out) đều ném `…_UpdMtnExtOut_InvalidMtnExtEndDTime` khi DB **đã có** `MtnExtEndDTime`.
            if (m.MtnExtEndDTime is not null)
                return Results.BadRequest(new { error = $"Xe đã có ngày ra bảo dưỡng gia hạn ({m.MtnExtEndDTime:yyyy-MM-dd}) — không thao tác tiếp được." });

            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            if (action == "in")
            {
                if (m.MtnExtStatusMain == "IN") return Results.BadRequest(new { error = "Xe đang trong BD gia hạn." });
                m.MtnExtStatusMain = "IN";
                // Nguồn nhận mốc từ LƯỚI (client) chứ không tự đặt; không gửi thì lấy `now`.
                m.MtnExtStartDTime = dto?.MtnExtStartDTime ?? now;
                m.MtnExtEndDTime = null;
            }
            else
            {
                if (m.MtnExtStatusMain != "IN") return Results.BadRequest(new { error = "Xe chưa vào BD gia hạn (IN)." });
                m.MtnExtStatusMain = "OUT";
                // Nguồn luôn lấy NGÀY hệ thống (`StandardizeDate(dtimeTDate)`), không nhận ngày ra từ client.
                m.MtnExtEndDTime = now.Date;
                // Lưới nguồn gửi lên mốc vào = ngày duyệt đánh giá của phiếu (`FrmMaintenanceWarehouse.cs:99`).
                m.MtnExtStartDTime = dto?.MtnExtStartDTime
                    ?? await db.StoFMaintains.Where(s => s.OrgId == t.OrgId && s.SfMtnNo == no).Select(s => s.ApproveEvalDateTime).FirstOrDefaultAsync()
                    ?? m.MtnExtStartDTime;
            }
            if (!string.IsNullOrWhiteSpace(dto?.UserCodeMtnExt)) m.UserCodeMtnExt = dto!.UserCodeMtnExt;
            if (!string.IsNullOrWhiteSpace(dto?.MtnExtRemark)) m.MtnExtRemark = dto!.MtnExtRemark;
            // 7 cột của `zzB_Update_StoF_MaintainMain_ClauseSet_zzE` (:2325-2333) — LogLU* nằm trong đó.
            m.LogLUDateTime = now; m.LogLUBy = who;
            CarMaintenance? period = null;
            if (action == "out")
            {
                // `myVIN_MaintainPeriod_UpdX(…, RefTypeMtn.MtnExt, …)` — cùng transaction với dòng phiếu (một SaveChanges).
                period = await VinMaintainPeriodUpdater.AddMtnExtOutAsync(db, t.OrgId, m, now, who);
                if (period is null)
                    return Results.BadRequest(new { error = $"VIN {vin} chưa có kỳ bảo dưỡng.", code = "ErrHTC.VIN_MaintainPeriod_CheckDB_VINMaintainPeriodNotFound" });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { m.SfMtnNo, vin = m.VIN, status = m.MtnExtStatusMain, m.MtnExtStartDTime, m.MtnExtEndDTime, m.UserCodeMtnExt, m.LogLUDateTime, m.LogLUBy,
                mtnTimes = period?.MtnTimes, mtnLastDate = period?.MtnDate, mtnNextDate = period?.MtnNextDate });
        }).RequireAuthorization();


        // ===== Bảo dưỡng xe tồn kho theo kỳ (VIN_MaintainPeriodHist — port 1:1 FrmMaintenanceHistory) =====
        app.MapGet("/api/carmaintenances", async (AppDbContext db, ITenantContext t, string? vin, string? type, string? storage) =>
        {
            var q = db.CarMaintenances.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(m => m.Vin.Contains(vin.ToUpper()));
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(m => m.MtnType == type);
            if (!string.IsNullOrWhiteSpace(storage)) q = q.Where(m => m.StorageCode == storage);
            var items = await q.OrderByDescending(m => m.Id).Take(1000).Select(m => new
            { m.Vin, m.StorageCode, m.ModelCode, m.MtnType, m.RefNo, m.MtnTimes, m.MtnDate, m.MtnNextDate, m.UserCode, m.Remark, m.CreatedAt,   // #1302 §12
              m.StoreDate, m.MtnTp, m.MtnExtStartDTime, m.MtnExtEndDTime, m.CreatedBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Ghi 1 lần bảo dưỡng; MtnTimes = lần thứ n theo VIN+loại; MtnNextDate = MtnDate + chu kỳ (mặc định 90 ngày)
        app.MapPost("/api/carmaintenances", async (CarMtnDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.Vin)) return Results.BadRequest(new { error = "Cần Vin." });
            // 🔴 #B08 TỪ VỰNG THẬT của cột `RefType` = **`TConst.RefTypeMtn`** (`Const.Main.StorageFG.1.cs:20-28`),
            //    BẢY giá trị, hai trong đó nguồn viết SAI CHÍNH TẢ và phải giữ nguyên:
            //      MAINTAINANCE · MANTAINNACEEXT · PACKINGLIST · DELIVERYORDER · RETRIEVE · REARRAGE · REARRAGECB
            //    Port cũ chỉ nhận `MAINTAINANCE|EXT` — **"EXT" là mã BỊA**, không có trong hằng nguồn.
            //    Giữ "EXT" làm ALIAS hợp lệ ở ĐẦU VÀO (dữ liệu cũ đã ghi) nhưng chuẩn hoá về GIÁ TRỊ THẬT khi ghi.
            var type = string.IsNullOrWhiteSpace(dto.MtnType) ? "MAINTAINANCE" : dto.MtnType.Trim().ToUpperInvariant();
            if (type == "EXT") type = "MANTAINNACEEXT";
            var mtnRefTypes = new[] { "MAINTAINANCE", "MANTAINNACEEXT", "PACKINGLIST", "DELIVERYORDER", "RETRIEVE", "REARRAGE", "REARRAGECB" };
            if (!mtnRefTypes.Contains(type))
                return Results.BadRequest(new { error = "MtnType phải thuộc TConst.RefTypeMtn: " + string.Join(" | ", mtnRefTypes) });
            var vin = dto.Vin.Trim().ToUpperInvariant();
            var lastTimes = await db.CarMaintenances.Where(m => m.OrgId == t.OrgId && m.Vin == vin && m.MtnType == type)
                .Select(m => (int?)m.MtnTimes).MaxAsync() ?? 0;
            var mtnDate = dto.MtnDate ?? DateTime.Now;
            // 🔴 Chu kỳ mặc định của nguồn là **15 ngày** (`TConst.StorageMtnVINFG.Default_QtyDateMtn`,
            //    `Const.Main.StorageFG.1.cs:10`), KHÔNG phải 90 — 90 là con số port cũ tự đặt.
            int cycle = dto.CycleDays is int c && c > 0 ? c : 15;
            var m = new CarMaintenance
            {
                OrgId = t.OrgId, Vin = vin, StorageCode = dto.StorageCode, ModelCode = dto.ModelCode, MtnType = type,
                RefNo = dto.RefNo,
                MtnTimes = lastTimes + 1, MtnDate = mtnDate, MtnNextDate = mtnDate.AddDays(cycle), UserCode = dto.UserCode, Remark = dto.Remark
            };
            db.CarMaintenances.Add(m); await db.SaveChangesAsync();
            return Results.Ok(new { m.Vin, m.MtnType, m.MtnTimes, m.MtnDate, m.MtnNextDate });
        }).RequireAuthorization();

        app.MapGet("/api/dlsalesmen", async (AppDbContext db, ITenantContext t, string? dealer, string? status, string? approved) =>
        {
            var q = db.DlSalesMen.Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(s => s.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(s => s.SMStatus == status);
            if (approved == "1") q = q.Where(s => s.SMHyundaiCode != null && s.SMHyundaiCode != "");
            else if (approved == "0") q = q.Where(s => s.SMHyundaiCode == null || s.SMHyundaiCode == "");
            var items = await q.OrderBy(s => s.SMCode).Take(500).Select(s => new
            { s.SMCode, s.SMName, s.DealerCode, s.SMHyundaiCode, s.SMStatus, s.SMGender, s.DateOfBirth, s.SMPhoneNo, s.IdentityCardNo, s.StartDate, s.EndDate, s.SMReason, s.SMDesc,
              s.BDHStatus, s.ChallengeStartDate, s.ChallengeEndDate, s.QualityRank, s.AccountHTA }).ToListAsync();
            return Results.Ok(new { count = items.Count, approved = items.Count(x => !string.IsNullOrEmpty(x.SMHyundaiCode)), items });
        }).RequireAuthorization();


        // Sửa hàng loạt lý do/mô tả lịch sử công tác (port 1:1 FrmQuanLyLSCongTac, 2010.HTC/Admin/Product)
        app.MapPost("/api/dlsalesmen/workhistory", async (DlWorkHistoryDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.SMCode)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Dữ liệu không thay đổi!" });
            int updated = 0; var notFound = new List<string>();
            foreach (var r in rows)
            {
                var code = r.SMCode!.Trim().ToUpperInvariant();
                var s = await db.DlSalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SMCode == code);
                if (s is null) { notFound.Add(code); continue; }
                s.SMReason = r.SMReason; s.SMDesc = r.SMDesc; s.UpdatedAt = DateTime.Now;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        app.MapPost("/api/dlsalesmen", async (DlSalesManDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SMCode) || string.IsNullOrWhiteSpace(dto.SMName))
                return Results.BadRequest(new { error = "Cần SMCode và SMName." });
            var code = dto.SMCode.Trim().ToUpperInvariant();
            var s = await db.DlSalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SMCode == code);
            if (s is null) { s = new DlSalesMan { OrgId = t.OrgId, SMCode = code }; db.DlSalesMen.Add(s); }
            s.SMName = dto.SMName; s.DealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            s.SMGender = dto.Sex; s.DateOfBirth = dto.DateOfBirth; s.SMPhoneNo = dto.PhoneNo; s.IdentityCardNo = dto.IdentityCardNo;   // #204: cột đúng nguồn SMGender/SMPhoneNo
            if (!string.IsNullOrWhiteSpace(dto.SMStatus))
            {
                var st = dto.SMStatus.Trim().ToUpperInvariant();
                if (!_smStatuses.Contains(st)) return Results.BadRequest(new { error = "SMStatus = THUVIEC|CHINGTHUC|CTVIEN|NGHIVIEC" });
                s.SMStatus = st;
            }
            // audit 2026-09-03: guard đúng nguồn FrmMngSalesManHTC.btnImportExcel_Click
            if (!string.IsNullOrWhiteSpace(dto.BDHStatus) && dto.BDHStatus != "CHALLENGE" && dto.BDHStatus != "APPOINT")
                return Results.BadRequest(new { error = "Trạng thái BĐH trong excel không hợp lệ!" });
            if (dto.ChallengeStartDate is not null && dto.ChallengeEndDate is not null && dto.ChallengeStartDate > dto.ChallengeEndDate)
                return Results.BadRequest(new { error = "Ngày kết thúc thử thách trong excel trước ngày bắt đầu thử thách!" });
            if (!string.IsNullOrWhiteSpace(dto.QualityRank) && dto.QualityRank != "LV0" && dto.QualityRank != "LV1" && dto.QualityRank != "LV2" && dto.QualityRank != "LV3")
                return Results.BadRequest(new { error = "Xếp loại chất lượng trong excel không hợp lệ!" });
            if (!string.IsNullOrWhiteSpace(dto.AccountHTA) && dto.AccountHTA != "1" && dto.AccountHTA != "0")
                return Results.BadRequest(new { error = "Tài khoản HTA trong excel không hợp lệ!" });
            var smType = await db.SalesMen.Where(x => x.OrgId == t.OrgId && x.SalesManCode == code).Select(x => x.SalesType).FirstOrDefaultAsync();
            var bdhError = DealerSalesManBdhRules.Apply(s, smType, dto.BDHStatus, dto.ChallengeStartDate, dto.ChallengeEndDate, dto.QualityRank);
            if (bdhError is not null) return Results.BadRequest(new { error = bdhError });
            s.AccountHTA = dto.AccountHTA ?? s.AccountHTA;   // không gửi thì giữ, gửi rỗng thì xóa
            s.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { s.SMCode, s.SMName, s.SMStatus, s.SMHyundaiCode });
        }).RequireAuthorization();


        // Duyệt = cấp mã Hyundai. audit 2026-09-03: KHÔNG lần được nguồn thật cho tính năng "duyệt cấp mã" —
        // FrmMngSalesManApproved.cs (đã đọc trọn) thực ra chỉ là màn báo cáo đọc-chốt-tháng (read-only), không có
        // nút/logic duyệt nào; FrmMngSalesManHTC.cs (đã đọc trọn) cũng không có. SMHyundaiCode thật ra được SINH TỰ ĐỘNG
        // lúc tạo mới NV (FrmCreateSalesMan.GetSequenceGetForSMHyundaiCode), không phải cấp sau qua bước duyệt riêng.
        // Giữ nguyên endpoint này như 1 tính năng đơn giản hoá hợp lý (không xoá vì không có bằng chứng nó SAI, chỉ là
        // KHÔNG XÁC MINH ĐƯỢC nguồn) — không suy diễn thêm, không tự tin đây là "khớp 1:1".
        app.MapPost("/api/dlsalesmen/{code}/grant", async (string code, DlGrantDto dto, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var s = await db.DlSalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SMCode == code);
            if (s is null) return Results.NotFound(new { code });
            if (string.IsNullOrWhiteSpace(dto.SMHyundaiCode)) return Results.BadRequest(new { error = "Cần SMHyundaiCode để duyệt." });
            if (!string.IsNullOrEmpty(s.SMHyundaiCode)) return Results.BadRequest(new { error = $"NV đã có mã Hyundai {s.SMHyundaiCode}." });
            s.SMHyundaiCode = dto.SMHyundaiCode.Trim().ToUpperInvariant();
            if (s.SMStatus == "THUVIEC") s.SMStatus = "CHINGTHUC";   // duyệt → chuyển chính thức
            s.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { s.SMCode, s.SMHyundaiCode, s.SMStatus });
        }).RequireAuthorization();


        // Đổi trạng thái làm việc (vd nghỉ việc)
        app.MapPost("/api/dlsalesmen/{code}/status", async (string code, DlStatusDto dto, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var s = await db.DlSalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SMCode == code);
            if (s is null) return Results.NotFound(new { code });
            var st = (dto.SMStatus ?? "").Trim().ToUpperInvariant();
            if (!_smStatuses.Contains(st)) return Results.BadRequest(new { error = "SMStatus = THUVIEC|CHINGTHUC|CTVIEN|NGHIVIEC" });
            s.SMStatus = st; s.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { s.SMCode, s.SMStatus });
        }).RequireAuthorization();


        // ===== Vi phạm NVBH (HR_SalesManViolate — port 1:1 FrmCreateSalesManViolate/FrmMngSalesManViolate) =====
        app.MapGet("/api/smviolates", async (AppDbContext db, ITenantContext t, string? salesman, string? dealer, string? type) =>
        {
            var q = db.SalesManViolates.Where(v => v.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(salesman)) q = q.Where(v => v.SalesManCode == salesman);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(v => v.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(v => v.ViolateTypeId == type);
            var raw = await q.OrderByDescending(v => v.Id).Take(500).AsNoTracking().ToListAsync();
            var smMap = (await db.SalesMen.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SalesManCode).ToDictionary(g => g.Key, g => g.First());
            var smTypes = await db.SalesManTypes.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var vTypes = await db.MstViolateTypes.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var vTypeMap = vTypes.GroupBy(x => x.ViolateTypeId ?? "").ToDictionary(g => g.Key, g => g.First().ViolateTypeName);
            string? ResolveSMTypeName(SalesManViolate v)
            {
                string? dept = null;
                string? smt = v.SMType;
                if (smMap.TryGetValue(v.SalesManCode, out var sm)) { dept = sm.DepartmentCode; if (string.IsNullOrWhiteSpace(smt)) smt = sm.SalesType; }
                if (!string.IsNullOrWhiteSpace(dept) && !string.IsNullOrWhiteSpace(smt))
                {
                    var m = smTypes.FirstOrDefault(x => string.Equals(x.DepartmentCode, dept, StringComparison.OrdinalIgnoreCase) && string.Equals(x.SMType, smt, StringComparison.OrdinalIgnoreCase));
                    if (m != null) return m.SMTypeName;
                }
                if (!string.IsNullOrWhiteSpace(smt))
                {
                    var m = smTypes.FirstOrDefault(x => string.Equals(x.SMType, smt, StringComparison.OrdinalIgnoreCase));
                    if (m != null) return m.SMTypeName;
                }
                return null;
            }
            var items = raw.Select(v => new
            { v.SalesManCode, v.SalesManName, v.DealerCode, v.ViolateTypeId, ViolateTypeName = vTypeMap.TryGetValue(v.ViolateTypeId ?? "", out var vtName) ? vtName : null, v.ViolateNumber, v.ViolateDateStart, v.ViolateDateEnd, v.SMType, SMTypeName = ResolveSMTypeName(v), v.SmDateOfBirth, v.Remark, v.CreatedAt, v.IdentityCardNo, v.PhoneNo }).ToList();   // #1238 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/smviolates", async (SmViolateDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SalesManCode) || string.IsNullOrWhiteSpace(dto.ViolateTypeId))
                return Results.BadRequest(new { error = "Cần SalesManCode và ViolateTypeId." });
            if (string.IsNullOrWhiteSpace(dto.ViolateDateStart.ToString()))
                return Results.BadRequest(new { error = "Cần ViolateDateStart." });
            // Guard: ViolateDateEnd bắt buộc khi loại "TT" (tạm thời) — FrmCreateSalesManViolate line 249
            if (dto.ViolateTypeId.Trim().ToUpperInvariant() == "TT" && dto.ViolateDateEnd == null)
                return Results.BadRequest(new { error = "ViolateDateEnd bắt buộc khi ViolateTypeId=TT (tạm thời)." });
            var sm = dto.SalesManCode.Trim().ToUpperInvariant();
            // Guard: NV đã bị "VV" (vĩnh viễn) → block — FrmCreateSalesManViolate line 275
            var hasVV = await db.SalesManViolates.AnyAsync(v => v.OrgId == t.OrgId && v.SalesManCode == sm && v.ViolateTypeId == "VV");
            if (hasVV) return Results.BadRequest(new { error = "Nhân viên đã bị cấm bán hàng/tuyển dụng vĩnh viễn (VV)." });
            // ViolateNumber = lần vi phạm thứ n của NV này (auto +1 như FrmCreateSalesManViolate)
            var lastNo = await db.SalesManViolates.Where(v => v.OrgId == t.OrgId && v.SalesManCode == sm)
                .Select(v => (int?)v.ViolateNumber).MaxAsync() ?? 0;
            var v = new SalesManViolate
            {
                OrgId = t.OrgId, SalesManCode = sm, SalesManName = dto.SalesManName, DealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant(),
                ViolateTypeId = dto.ViolateTypeId.Trim().ToUpperInvariant(), ViolateNumber = lastNo + 1,
                ViolateDateStart = dto.ViolateDateStart, ViolateDateEnd = dto.ViolateDateEnd,
                IdentityCardNo = dto.IdentityCardNo, PhoneNo = dto.PhoneNo,
                SMType = dto.SMType, SmDateOfBirth = dto.SmDateOfBirth, Remark = dto.Remark
            };
            db.SalesManViolates.Add(v); await db.SaveChangesAsync();
            return Results.Ok(new { v.SalesManCode, v.ViolateTypeId, v.ViolateNumber, v.SMType });
        }).RequireAuthorization();


        // ===== Tồn/gán thiết bị GPS ↔ VIN (Sto_StoBalanceGPS — port 1:1 FrmMngSto_StoBalanceGPS + FrmUnmapThietBi) =====
        app.MapGet("/api/gpsbalance", async (AppDbContext db, ITenantContext t, string? status, string? dealer, string? vin, string? device) =>
        {
            var q = db.GpsBalances.Where(g => g.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(g => g.Status == status);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(g => g.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(g => g.Vin != null && g.Vin.Contains(vin.ToUpper()));
            if (!string.IsNullOrWhiteSpace(device)) q = q.Where(g => g.GpsDvNo.Contains(device.ToUpper()));
            var items = await q.OrderByDescending(g => g.Id).Take(1000).Select(g => new
            { g.GpsDvNo, g.Vin, g.DealerCode, g.DealerName, g.Address, g.StorageCode, g.MapVINDateTime, g.Status,
              // #138: ba trục trạng thái thật của Sto_StoBalanceGPS.
              g.BlockStatus, g.InStatus, g.MapStatus }).ToListAsync();
            return Results.Ok(new { count = items.Count, mapped = items.Count(x => x.Status == "Mapped"), items });
        }).RequireAuthorization();


        // Gắn thiết bị GPS lên VIN
        app.MapPost("/api/gpsbalance/map", async (GpsMapDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.GpsDvNo) || string.IsNullOrWhiteSpace(dto.Vin))
                return Results.BadRequest(new { error = "Cần GpsDvNo và Vin." });
            var dv = dto.GpsDvNo.Trim().ToUpperInvariant();
            var vin = dto.Vin.Trim().ToUpperInvariant();
            // 1 VIN chỉ gắn 1 thiết bị đang hoạt động; 1 thiết bị chỉ gắn 1 VIN
            var vinBusy = await db.GpsBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Status == "Mapped" && x.Vin == vin && x.GpsDvNo != dv);
            if (vinBusy is not null) return Results.BadRequest(new { error = $"VIN {vin} đã gắn thiết bị {vinBusy.GpsDvNo}." });
            var g = await db.GpsBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GpsDvNo == dv);
            if (g is null) { g = new GpsBalance { OrgId = t.OrgId, GpsDvNo = dv }; db.GpsBalances.Add(g); }
            g.Vin = vin; g.DealerCode = dto.DealerCode; g.DealerName = dto.DealerName; g.Address = dto.Address; g.StorageCode = dto.StorageCode;
            g.MapVINDateTime = DateTime.Now; g.Status = "Mapped";
            g.MapStatus = "1";   // #138: trục MapStatus của Sto_StoBalanceGPS, độc lập với InStatus/BlockStatus
            // ghi lịch sử (Sto_StoTransactionGPS): mở 1 giao dịch gắn mới
            db.GpsTransactions.Add(new GpsTransaction { OrgId = t.OrgId, Vin = vin, GpsDvNo = dv, VINAddress = dto.Address, MapDateTime = DateTime.Now });
            await db.SaveChangesAsync();
            return Results.Ok(new { g.GpsDvNo, g.Vin, status = g.Status });
        }).RequireAuthorization();


        // Gỡ map thiết bị (FrmUnmapThietBi)
        app.MapPost("/api/gpsbalance/{device}/unmap", async (string device, AppDbContext db, ITenantContext t) =>
        {
            device = device.Trim().ToUpperInvariant();
            var g = await db.GpsBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GpsDvNo == device);
            if (g is null) return Results.NotFound(new { device });
            if (g.Status != "Mapped") return Results.BadRequest(new { error = "Thiết bị chưa gắn VIN." });
            // đóng giao dịch gắn đang mở (set UnMapDateTime) trước khi xoá VIN khỏi balance
            var openTx = await db.GpsTransactions.Where(x => x.OrgId == t.OrgId && x.GpsDvNo == device && x.Vin == g.Vin && x.UnMapDateTime == null)
                .OrderByDescending(x => x.Id).FirstOrDefaultAsync();
            if (openTx is not null) openTx.UnMapDateTime = DateTime.Now;
            g.Status = "Unmapped"; g.Vin = null; g.MapVINDateTime = null;
            g.MapStatus = "0";   // #138: gỡ khỏi xe — KHÔNG đụng InStatus (thiết bị vẫn ở nguyên trạng thái kho)
            await db.SaveChangesAsync();
            return Results.Ok(new { g.GpsDvNo, status = g.Status });
        }).RequireAuthorization();


        // ===== Lịch sử gắn/gỡ GPS theo VIN (Sto_StoTransactionGPS — port 1:1 FrmMngVinHistoryMap) =====
        app.MapGet("/api/gpshistory", async (AppDbContext db, ITenantContext t, string? vin, string? device, string? open) =>
        {
            var q = db.GpsTransactions.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.Vin.Contains(vin.ToUpper()));
            if (!string.IsNullOrWhiteSpace(device)) q = q.Where(x => x.GpsDvNo.Contains(device.ToUpper()));
            if (open == "1") q = q.Where(x => x.UnMapDateTime == null);
            var items = await q.OrderByDescending(x => x.Id).Take(1000)
                .Select(x => new { x.Vin, x.GpsDvNo, x.VINAddress, x.MapDateTime, x.UnMapDateTime, x.VINUnMap, x.RefType, x.StorageCode, x.CreateDateTime, x.RefNoType, x.RefNoPk, x.GPSAddress, x.GpsBoxNo, x.VinReal, x.RefCode00, x.FunctionName, x.MapStatusAfter, x.BlockStatus, x.InStatus, x.UnMapBy, x.Remark, x.CreateBy /*merge session-a*/  }).ToListAsync();
            return Results.Ok(new { count = items.Count, active = items.Count(i => i.UnMapDateTime == null), items });
        }).RequireAuthorization();


        // ===== Phiếu xuất kho thiết bị GPS (StoF_GPSOut — port 1:1 FrmStoF_GPSOut/FrmMngStoF_GPSOut) =====
        app.MapGet("/api/gpsouts", async (AppDbContext db, ITenantContext t, string? storage,
            string? no, string? gpsDvNo, DateTime? fromDate, DateTime? toDate) =>
        {
            var q = db.GpsOuts.Where(g => g.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(storage)) q = q.Where(g => g.StorageCode == storage);
            q = GpsOutSlipEditor.Filter(db, q, no, gpsDvNo, fromDate, toDate);
            var items = await q.OrderByDescending(g => g.Id).Take(500).Select(g => new
            {
                g.SFGPSOutNo, g.StorageCode, g.UserCodeReceived, g.Remark, g.CreatedAt,
                // #138 parity StoF_GPSOut.
                g.GPSOutStatus, g.CreateBy, g.LUDateTime, g.LUBy, g.ApproveDateTime, g.ApproveBy, g.LogLUDateTime, g.LogLUBy,
                devices = db.GpsOutDetails.Count(d => d.OrgId == t.OrgId && d.OutId == g.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // POST /api/gpsouts/calc (Tính toán thử trước khi lưu - Cảnh báo xuất kho theo tuần tự FIFO)
        // Port 1:1 StoF_GPSOut_Calc / TblStoF_GPSOut_WarningBeforeSave.List_GPSBoxNo (FrmStoF_GPSOut.cs:322)
        app.MapPost("/api/gpsouts/calc", async (GpsOutDto dto, AppDbContext db, ITenantContext t) =>
        {
            var devs = (dto.Devices ?? new List<GpsInDevDto>()).Where(d => !string.IsNullOrWhiteSpace(d.GpsDvNo)).ToList();
            var boxNos = devs.Select(d => d.GpsBoxNo?.Trim()).Where(b => !string.IsNullOrEmpty(b)).Distinct().ToList();
            string list_GPSBoxNo = "";
            var storageOut = (dto.StorageCode ?? "").Trim().ToUpperInvariant();
            var olderBoxes = await db.GpsInDetails.Where(b => b.OrgId == t.OrgId && b.MapStatus == "0" && !string.IsNullOrEmpty(b.GpsBoxNo))
                .Where(b => !boxNos.Contains(b.GpsBoxNo))
                .Select(b => b.GpsBoxNo).Distinct().Take(5).ToListAsync();
            if (olderBoxes.Any()) list_GPSBoxNo = string.Join(", ", olderBoxes);

            return Results.Ok(new {
                List_GPSBoxNo = list_GPSBoxNo,
                warning = string.IsNullOrEmpty(list_GPSBoxNo) ? null : $"Lưu ý phải xuất kho theo tuần tự (FIFO). Hộp GPS: {list_GPSBoxNo} cần xuất trước."
            });
        }).RequireAuthorization();


        app.MapPost("/api/gpsouts", async (GpsOutDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.StorageCode)) return Results.BadRequest(new { error = "Cần StorageCode (kho GPS)." });
            var devs = (dto.Devices ?? new List<GpsInDevDto>()).Where(d => !string.IsNullOrWhiteSpace(d.GpsDvNo)).ToList();
            // 🔴 #138 port guard nguồn (…Frm.cs:4502-4560): xuất kho đòi thiết bị đang TRONG KHO và CHƯA gắn xe
            //    (`@strInStatus = Flag.Active`, `@strMapStatus = Flag.Inactive`).
            var storageOut = dto.StorageCode.Trim().ToUpperInvariant();
            var deviceError = await GpsOutSlipEditor.CheckDevicesAsync(db, t.OrgId, null, storageOut, devs.Select(d => d.GpsDvNo));
            if (deviceError is not null) return Results.BadRequest(new { error = deviceError });
            var whoOut = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var nowOut = DateTime.Now;
            var no = "GPSOUT" + DateTime.Now.ToString("yyMMddHHmmss");
            var h = new GpsOut { OrgId = t.OrgId, SFGPSOutNo = no, StorageCode = storageOut, UserCodeReceived = dto.UserCodeReceived, Remark = dto.Remark,
                GPSOutStatus = "P", CreateBy = whoOut, LogLUDateTime = nowOut, LogLUBy = whoOut };
            db.GpsOuts.Add(h); await db.SaveChangesAsync();
            foreach (var d in devs)
            {
                db.GpsOutDetails.Add(new GpsOutDetail { OrgId = t.OrgId, OutId = h.Id, GpsDvNo = d.GpsDvNo.Trim().ToUpperInvariant(), GpsBoxNo = d.GpsBoxNo, MapStatus = "1",
                    GPSOutStatusDtl = "P", Remark = d.Remark, LogLUDateTime = nowOut, LogLUBy = whoOut });
                // xuất kho = gắn lên xe → đánh dấu MapStatus='1' trên tồn nhập nếu có
                var inDtl = await db.GpsInDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GpsDvNo == d.GpsDvNo.Trim().ToUpperInvariant());
                if (inDtl is not null) inDtl.MapStatus = "1";
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { h.SFGPSOutNo, h.StorageCode, status = h.GPSOutStatus, devices = devs.Count, List_GPSBoxNo = "" });
        }).RequireAuthorization();


        app.MapPut("/api/gpsouts/{no}", async (string no, GpsOutUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var (h, error) = await GpsOutSlipEditor.UpdateAsync(db, t.OrgId, no, dto, DateTime.Now, who);
            if (error is not null) return Results.BadRequest(new { error });
            if (h is null) return Results.NotFound(new { error = $"Không tìm thấy phiếu xuất kho '{no}'." });
            return Results.Ok(new { h.SFGPSOutNo, h.StorageCode, h.UserCodeReceived, h.Remark, status = h.GPSOutStatus, devices = dto.Devices!.Count(d => !string.IsNullOrWhiteSpace(d.GpsDvNo)) });
        }).RequireAuthorization();


        // Nạp tệp .txt của máy quét vào lưới thiết bị, chưa lưu phiếu (btnGetData_Click).
        app.MapPost("/api/gpsouts/{no}/scan", async (string no, GpsOutScanDto dto, AppDbContext db, ITenantContext t) =>
        {
            var (devices, error) = await GpsOutSlipEditor.ScanAsync(db, t.OrgId, no, dto);
            if (error is not null) return Results.BadRequest(new { error });
            if (devices is null) return Results.NotFound(new { error = $"Không tìm thấy phiếu xuất kho '{no}'." });
            return Results.Ok(new { count = devices.Count, devices });
        }).RequireAuthorization();


        app.MapGet("/api/gpsouts/{no}/devices", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.GpsOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SFGPSOutNo == no);
            if (h is null) return Results.NotFound(new { no });
            var devices = await db.GpsOutDetails.Where(d => d.OrgId == t.OrgId && d.OutId == h.Id)
                .Select(d => new { d.GpsDvNo, d.GpsBoxNo, d.MapStatus, d.GPSOutStatusDtl, d.Remark, d.LogLUDateTime, d.LogLUBy }).ToListAsync();
            return Results.Ok(new { h.SFGPSOutNo, h.StorageCode, h.UserCodeReceived, h.Remark, status = h.GPSOutStatus, h.CreatedAt, h.CreateBy,
                h.LUDateTime, h.LUBy, h.ApproveDateTime, h.ApproveBy, h.LogLUDateTime, h.LogLUBy, count = devices.Count, devices });   // #1416 §12
        }).RequireAuthorization();


        // #5581 — Địa điểm nhận xe của đại lý (Mst_PointRegis — port 1:1 FrmMst_PointRegis). Nguồn chỉ có 3 thao
        // tác tách biệt: Create (nhập Excel, mọi cột), Update (CHỈ sửa FlagActive, `objFtColsUpd` build đúng 1
        // cột — toạ độ/tên/đại lý BẤT BIẾN sau khi tạo), Delete. Port cũ gộp thành 1 POST upsert cho phép sửa
        // MỌI cột của bản ghi đã tồn tại — sai ngữ nghĩa, tách lại đúng 3 route.
        app.MapGet("/api/pointregis", async (AppDbContext db, ITenantContext t, string? dealer, string? flagActive) =>
        {
            var q = db.PointRegises.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(p => p.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(p => p.FlagActive == flagActive);
            var items = await q.OrderBy(p => p.PointRegisCode).Take(1000)
                .Select(p => new { p.PointRegisCode, p.DealerCode, p.PointRegisName, p.MapLatitude, p.MapLongitude, p.Radius, p.FlagActive }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Mst_PointRegis_Create — chỉ tạo mới (nhập Excel); mã đã tồn tại thì từ chối, KHÔNG âm thầm ghi đè.
        app.MapPost("/api/pointregis", async (PointRegisDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.PointRegisCode) || string.IsNullOrWhiteSpace(dto.DealerCode))
                return Results.BadRequest(new { error = "Cần PointRegisCode và DealerCode." });
            var code = dto.PointRegisCode.Trim().ToUpperInvariant();
            if (await db.PointRegises.AnyAsync(x => x.OrgId == t.OrgId && x.PointRegisCode == code))
                return Results.BadRequest(new { error = $"Mã địa điểm {code} đã tồn tại — chỉ sửa được FlagActive qua /api/pointregis/toggle-active." });
            var p = new PointRegis
            {
                OrgId = t.OrgId, PointRegisCode = code, DealerCode = dto.DealerCode.Trim().ToUpperInvariant(),
                PointRegisName = dto.PointRegisName ?? "", MapLatitude = dto.MapLatitude, MapLongitude = dto.MapLongitude,
                Radius = dto.Radius, FlagActive = "1", UpdatedAt = DateTime.Now,
            };
            db.PointRegises.Add(p);
            await db.SaveChangesAsync();
            return Results.Ok(new { p.PointRegisCode, p.DealerCode, p.MapLatitude, p.MapLongitude, p.Radius, p.FlagActive });
        }).RequireAuthorization();


        // Mst_PointRegis_Update — CHỈ sửa FlagActive, đúng theo objFtColsUpd của nguồn.
        app.MapPost("/api/pointregis/toggle-active", async (PointRegisToggleDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.PointRegisCode ?? "").Trim().ToUpperInvariant();
            var p = await db.PointRegises.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PointRegisCode == code);
            if (p is null) return Results.NotFound(new { error = $"Không có địa điểm {code}." });
            p.FlagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "0" : dto.FlagActive!;
            p.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.PointRegisCode, p.FlagActive });
        }).RequireAuthorization();


        // Mst_PointRegis_Delete.
        app.MapPost("/api/pointregis/delete", async (PointRegisToggleDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.PointRegisCode ?? "").Trim().ToUpperInvariant();
            var p = await db.PointRegises.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PointRegisCode == code);
            if (p is null) return Results.NotFound(new { error = $"Không có địa điểm {code}." });
            db.PointRegises.Remove(p);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        // ===== Phiếu nhập kho thiết bị GPS (StoF_GPSIn — port 1:1 FrmStoF_GPSIn/FrmMngStoF_GPSIn) =====
        app.MapGet("/api/gpsins", async (AppDbContext db, ITenantContext t, string? storage,
            string? no, string? gpsInType, string? gpsDvNo, DateTime? fromDate, DateTime? toDate) =>
        {
            var q = db.GpsIns.Where(g => g.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(storage)) q = q.Where(g => g.StorageCode == storage);
            q = GpsInSlipEditor.Filter(db, q, no, gpsInType, gpsDvNo, fromDate, toDate);
            var items = await q.OrderByDescending(g => g.Id).Take(500).Select(g => new
            {
                g.SFGPSInNo, g.GpsInType, g.StorageCode, g.Remark, g.CreatedAt,
                // #138 parity StoF_GPSIn: trục duyệt + trạng thái phiếu.
                g.GPSInStatus, g.CreateBy, g.LUDateTime, g.LUBy, g.ApproveDateTime, g.ApproveBy, g.LogLUDateTime, g.LogLUBy,
                devices = db.GpsInDetails.Count(d => d.OrgId == t.OrgId && d.InId == g.Id),
                mapped = db.GpsInDetails.Count(d => d.OrgId == t.OrgId && d.InId == g.Id && d.MapStatus == "1")
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/gpsins", async (GpsInDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.StorageCode)) return Results.BadRequest(new { error = "Cần StorageCode (kho GPS)." });
            var devs = (dto.Devices ?? new List<GpsInDevDto>()).Where(d => !string.IsNullOrWhiteSpace(d.GpsDvNo)).ToList();
            // 🔴 #138 port guard nguồn (BizHTC.StorageFG.Frm.cs:3020-3047): loại nhập rẽ HAI nhánh kiểm tra tồn.
            var inType = (dto.GpsInType ?? "").Trim().ToUpperInvariant();
            var storage = dto.StorageCode.Trim().ToUpperInvariant();
            var deviceError = await GpsInSlipEditor.CheckDevicesAsync(db, t.OrgId, inType, storage, devs.Select(d => new GpsInDeviceLine(d.GpsDvNo, d.GpsBoxNo, d.Remark)));
            if (deviceError is not null) return Results.BadRequest(new { error = deviceError });
            var whoIn = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var nowIn = DateTime.Now;
            var no = "GPSIN" + DateTime.Now.ToString("yyMMddHHmmss");
            var h = new GpsIn { OrgId = t.OrgId, SFGPSInNo = no, GpsInType = inType, StorageCode = storage, Remark = dto.Remark,
                GPSInStatus = "P", CreateBy = whoIn, LogLUDateTime = nowIn, LogLUBy = whoIn };
            db.GpsIns.Add(h); await db.SaveChangesAsync();
            foreach (var d in devs)
                db.GpsInDetails.Add(new GpsInDetail { OrgId = t.OrgId, InId = h.Id, GpsDvNo = d.GpsDvNo.Trim().ToUpperInvariant(), GpsBoxNo = d.GpsBoxNo, MapStatus = "0",
                    GPSInStatusDtl = "P", Remark = d.Remark, LogLUDateTime = nowIn, LogLUBy = whoIn });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.SFGPSInNo, h.StorageCode, h.GpsInType, status = h.GPSInStatus, devices = devs.Count });
        }).RequireAuthorization();


        app.MapPut("/api/gpsins/{no}", async (string no, GpsInUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var (h, error) = await GpsInSlipEditor.UpdateAsync(db, t.OrgId, no, dto, DateTime.Now, who);
            if (error is not null) return Results.BadRequest(new { error });
            if (h is null) return Results.NotFound(new { error = $"Không tìm thấy phiếu nhập kho '{no}'." });
            return Results.Ok(new { h.SFGPSInNo, h.StorageCode, h.GpsInType, h.Remark, status = h.GPSInStatus, devices = dto.Devices!.Count(d => !string.IsNullOrWhiteSpace(d.GpsDvNo)) });
        }).RequireAuthorization();


        app.MapGet("/api/gpsins/{no}/devices", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.GpsIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SFGPSInNo == no);
            if (h is null) return Results.NotFound(new { no });
            var devices = await db.GpsInDetails.Where(d => d.OrgId == t.OrgId && d.InId == h.Id)
                .Select(d => new { d.GpsDvNo, d.GpsBoxNo, d.MapStatus, d.GPSInStatusDtl, d.Remark, d.LogLUDateTime, d.LogLUBy }).ToListAsync();
            return Results.Ok(new { h.SFGPSInNo, h.StorageCode, h.GpsInType, h.Remark, status = h.GPSInStatus, h.CreatedAt, h.CreateBy,
                h.LUDateTime, h.LUBy, h.ApproveDateTime, h.ApproveBy, h.LogLUDateTime, h.LogLUBy, count = devices.Count, devices });   // #1416 §12
        }).RequireAuthorization();


        // ---- #138: DUYỆT phiếu nhập/xuất kho GPS ----
        // Nguồn: `StoF_GPSIn_Approve_New20181115` (3769) / `StoF_GPSOut_Approve_New20181115` (4854),
        // BizHTC.StorageFG.Frm.cs (csproj <Compile> 151). CẢ HAI WS 32-bit và 64-bit đều gọi bản _New20181115
        // ⇒ lần này KHÔNG có bẫy twin (khác #131-#137).
        // Nguồn duyệt gán: LogLU* = LU* = Approve* (cùng một mốc thời gian), rồi `GPSInStatusDtl = GPSInStatus`
        // ⇒ dòng chi tiết LUÔN bám theo phiếu, không có trạng thái riêng.
        app.MapPost("/api/gpsins/{no}/approve", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.GpsIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SFGPSInNo == no);
            if (h is null) return Results.NotFound(new { no });
            // guard nguồn: StoF_GPSIn_CheckDB(..., GPSInStatus.Pending) — chỉ duyệt phiếu đang "P".
            if (h.GPSInStatus != "P") return Results.BadRequest(new { error = "Chỉ duyệt phiếu đang chờ duyệt (P)." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var dtls = await db.GpsInDetails.Where(d => d.OrgId == t.OrgId && d.InId == h.Id).ToListAsync();
            if (dtls.Count == 0) return Results.BadRequest(new { error = "Phiếu không có thiết bị." });

            foreach (var d in dtls)
            {
                var bal = await db.GpsBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GpsDvNo == d.GpsDvNo && x.StorageCode == h.StorageCode);
                // nguồn kiểm tra LẠI đúng guard của lúc lưu (…Frm.cs:3885-3911) — trạng thái có thể đổi giữa lưu và duyệt.
                if (h.GpsInType == "FIRST_IN")
                {
                    if (bal is not null) return Results.BadRequest(new { error = $"Thiết bị {d.GpsDvNo} đã có trong tồn kho — không duyệt được phiếu nhập lần đầu." });
                    bal = new GpsBalance { OrgId = t.OrgId, GpsDvNo = d.GpsDvNo, StorageCode = h.StorageCode };
                    db.GpsBalances.Add(bal);
                }
                else
                {
                    if (bal is null) return Results.BadRequest(new { error = $"Thiết bị {d.GpsDvNo} chưa có trong tồn kho." });
                    if (bal.BlockStatus != "0" || bal.InStatus != "0" || bal.MapStatus != "0")
                        return Results.BadRequest(new { error = $"Thiết bị {d.GpsDvNo} không ở trạng thái nhập lại được." });
                }
                bal.InStatus = "1";                 // duyệt nhập ⇒ vào kho
                d.GPSInStatusDtl = "A"; d.LogLUDateTime = now; d.LogLUBy = who;
            }
            h.GPSInStatus = "A"; h.ApproveDateTime = now; h.ApproveBy = who;
            h.LUDateTime = now; h.LUBy = who; h.LogLUDateTime = now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.SFGPSInNo, status = h.GPSInStatus, devices = dtls.Count });
        }).RequireAuthorization();


        app.MapPost("/api/gpsouts/{no}/approve", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.GpsOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SFGPSOutNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.GPSOutStatus != "P") return Results.BadRequest(new { error = "Chỉ duyệt phiếu đang chờ duyệt (P)." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var dtls = await db.GpsOutDetails.Where(d => d.OrgId == t.OrgId && d.OutId == h.Id).ToListAsync();
            if (dtls.Count == 0) return Results.BadRequest(new { error = "Phiếu không có thiết bị." });

            foreach (var d in dtls)
            {
                var bal = await db.GpsBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GpsDvNo == d.GpsDvNo && x.StorageCode == h.StorageCode);
                if (bal is null) return Results.BadRequest(new { error = $"Thiết bị {d.GpsDvNo} không có trong tồn kho." });
                if (bal.BlockStatus != "0" || bal.InStatus != "1" || bal.MapStatus != "0")
                    return Results.BadRequest(new { error = $"Thiết bị {d.GpsDvNo} không ở trạng thái xuất được." });
                bal.InStatus = "0";                 // duyệt xuất ⇒ ra khỏi kho
                d.GPSOutStatusDtl = "A"; d.LogLUDateTime = now; d.LogLUBy = who;
            }
            h.GPSOutStatus = "A"; h.ApproveDateTime = now; h.ApproveBy = who;
            h.LUDateTime = now; h.LUBy = who; h.LogLUDateTime = now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.SFGPSOutNo, status = h.GPSOutStatus, devices = dtls.Count });
        }).RequireAuthorization();


        // ===== Yêu cầu sửa/bảo hành thiết bị GPS (GPSF_GPSClaim — port 1:1 FrmGPSF_GPSClaimNew/FrmGPSF_GPSClaimMng) =====
        // ===== #155 parity: LỊCH SỬ LÔ CHUYỂN TIỀN NGÂN HÀNG (Pmt_Payment_BulkDetailIHist) =====
        // Nguồn: BankIntergration/BizHTC.MBBank.cs (csproj 310, md5 ec9f1442… khớp 2 máy) —
        //        `MBBank_MakeBulkPayment_v2_1` (4002) ghi tại 4574.
        // Mỗi lần đẩy một LÔ lệnh chi sang MB Bank sinh một dòng cho từng phiếu trong lô;
        // `BulkDetailId` giữ lại để đối soát ngược khi ngân hàng báo kết quả về.
        app.MapGet("/api/pmtbulkhist", async (AppDbContext db, ITenantContext t, string? paymentNo, string? bulkInfo) =>
        {
            var q = db.PmtPaymentBulkDetailIHists.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(paymentNo)) q = q.Where(x => x.PaymentNo == paymentNo);
            if (!string.IsNullOrWhiteSpace(bulkInfo)) q = q.Where(x => x.BulkInfo != null && x.BulkInfo.Contains(bulkInfo!));
            var items = await q.OrderByDescending(x => x.Id).Take(1000).Select(x => new {
                x.BulkInfo, x.BulkDetailId, x.PaymentNo, x.TransferType, x.TotalAmount,
                x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, totalAmount = items.Sum(i => i.TotalAmount), items });
        }).RequireAuthorization();


        app.MapPost("/api/pmtbulkhist", async (List<PmtBulkHistDto> rows, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var lines = (rows ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.PaymentNo)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Lô không có phiếu chi nào." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            foreach (var l in lines)
                db.PmtPaymentBulkDetailIHists.Add(new PmtPaymentBulkDetailIHist { OrgId = t.OrgId,
                    BulkInfo = l.BulkInfo, BulkDetailId = l.BulkDetailId,
                    PaymentNo = l.PaymentNo.Trim().ToUpperInvariant(), TransferType = l.TransferType,
                    TotalAmount = l.TotalAmount, LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { logged = lines.Count, totalAmount = lines.Sum(l => l.TotalAmount) });
        }).RequireAuthorization();


        // ===== #154: FILE ĐÍNH KÈM YÊU CẦU BẢO HÀNH GPS (GPSF_GPSClaimAttachFile) =====
        // Nguồn: StorageFG/BizHTC.ZTempGPS.cs (csproj 153, md5 cd3c409e khớp 2 máy) — ghi tại 5900 và 6763.
        // TWIN: cụm GPSF_GPSClaim* có ở CẢ HAI WS ⇒ không lệch.
        app.MapGet("/api/gpsclaims/{no}/files", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var items = await db.GpsClaimAttachFiles.Where(x => x.OrgId == t.OrgId && x.GPSClaimNo == no)
                .OrderBy(x => x.FileIndex).Select(x => new { x.FileIndex, x.GPSFilePath, x.GPSFileName,
                    x.GPSFileType, x.Remark, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { gpsClaimNo = no, count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/gpsclaims/{no}/files", async (string no, List<GpsClaimFileDto> rows, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var files = (rows ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.GPSFileName) || !string.IsNullOrWhiteSpace(x.GPSFilePath)).ToList();
            if (files.Count == 0) return Results.BadRequest(new { error = "Không có file nào." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            // nguồn ghi lại toàn bộ danh sách file của yêu cầu trong mỗi lượt lưu.
            db.GpsClaimAttachFiles.RemoveRange(await db.GpsClaimAttachFiles.Where(x => x.OrgId == t.OrgId && x.GPSClaimNo == no).ToListAsync());
            var idx = 0;
            foreach (var f in files)
                db.GpsClaimAttachFiles.Add(new GpsClaimAttachFile { OrgId = t.OrgId, GPSClaimNo = no,
                    FileIndex = f.FileIndex > 0 ? f.FileIndex : ++idx, GPSFilePath = f.GPSFilePath,
                    GPSFileName = f.GPSFileName, GPSFileType = f.GPSFileType, Remark = f.Remark,
                    LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { gpsClaimNo = no, saved = files.Count });
        }).RequireAuthorization();


        // ===== #307: KHIẾU NẠI THIẾT BỊ GPS (GPSF_GPSClaim) — port 1:1 BizHTC.ZTempGPS.cs (csproj) =====
        // SaveX:5500 · ApproveX:5994 · ReceiveX:6201 · UpdAfterReceiveX:6409 · FinishGPSFixX:6509 · CheckDB:4728.
        // Trục trạng thái (TConst, Const.Main.StorageFG.1.cs:46-64): Claim P→A · Received P→G→F · Fix P→G→F.
        // ErrorImage/AfterFixImage KHÔNG phải cột DB: Frm Mng (btnSearch_Click:357-392) gán = GPSFileName của file
        // ĐẦU TIÊN loại ERROR/FIX trong GPSF_GPSClaimAttachFile ⇒ tính ở GET.
        app.MapGet("/api/gpsclaims", async (AppDbContext db, ITenantContext t, string? claimStatus, string? device,
            string? gpsFixStatus, DateTime? createFrom, DateTime? createTo, DateTime? receiveFrom, DateTime? receiveTo,
            DateTime? finishFixFrom, DateTime? finishFixTo) =>
        {
            var q = db.GpsClaims.Where(g => g.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(claimStatus)) q = q.Where(g => g.GPSClaimStatus == claimStatus);
            if (!string.IsNullOrWhiteSpace(gpsFixStatus)) q = q.Where(g => g.GPSFixStatus == gpsFixStatus);
            if (!string.IsNullOrWhiteSpace(device)) q = q.Where(g => g.GpsDvNo.Contains(device.ToUpper()));
            if (createFrom is not null) q = q.Where(g => g.CreateDateTime >= createFrom);
            if (createTo is not null) q = q.Where(g => g.CreateDateTime <= createTo);
            if (receiveFrom is not null) q = q.Where(g => g.GPSReceivedDateTime >= receiveFrom);
            if (receiveTo is not null) q = q.Where(g => g.GPSReceivedDateTime <= receiveTo);
            if (finishFixFrom is not null) q = q.Where(g => g.GPSFinishFixDateTime >= finishFixFrom);
            if (finishFixTo is not null) q = q.Where(g => g.GPSFinishFixDateTime <= finishFixTo);
            var rows = await q.OrderByDescending(g => g.Id).Take(500)
                .Select(g => new { g.GpsClaimNo, g.GpsDvNo, g.CreateDateTime, g.CreateBy, g.LUDateTime, g.LUBy,
                    g.ApproveDateTime, g.ApproveBy, g.GPSReceivedDateTime, g.GPSReceivedBy, g.GPSReceivedStatus,
                    g.GPSErrorType, g.GPSFixStatus, g.GPSBeforeFixRemark, g.GPSAfterFixRemark, g.GPSFinishFixExpectedDate,
                    g.GPSFinishFixDateTime, g.GPSFinishFixBy, g.GPSClaimStatus, g.Remark, g.LogLUDateTime, g.LogLUBy }).ToListAsync();
            var nos = rows.Select(r => r.GpsClaimNo).ToList();
            var files = await db.GpsClaimAttachFiles.Where(x => x.OrgId == t.OrgId && nos.Contains(x.GPSClaimNo))
                .OrderBy(x => x.FileIndex).Select(x => new { x.GPSClaimNo, x.GPSFileType, x.GPSFileName }).ToListAsync();
            var items = rows.Select(r => new { r.GpsClaimNo, r.GpsDvNo, r.CreateDateTime, r.CreateBy, r.LUDateTime, r.LUBy,
                r.ApproveDateTime, r.ApproveBy, r.GPSReceivedDateTime, r.GPSReceivedBy, r.GPSReceivedStatus,
                r.GPSErrorType, r.GPSFixStatus, r.GPSBeforeFixRemark, r.GPSAfterFixRemark, r.GPSFinishFixExpectedDate,
                r.GPSFinishFixDateTime, r.GPSFinishFixBy, r.GPSClaimStatus, r.Remark, r.LogLUDateTime, r.LogLUBy,
                ErrorImage = files.FirstOrDefault(f => f.GPSClaimNo == r.GpsClaimNo && f.GPSFileType == "ERROR")?.GPSFileName,
                AfterFixImage = files.FirstOrDefault(f => f.GPSClaimNo == r.GpsClaimNo && f.GPSFileType == "FIX")?.GPSFileName }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // GPSF_GPSClaim_SaveX: tạo/sửa (xoá-rồi-chèn lại cả claim lẫn file) hoặc xoá (FlagIsDelete="1").
        app.MapPost("/api/gpsclaims", async (GpsClaimDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var isDelete = dto.FlagIsDelete == "1";
            var no = string.IsNullOrWhiteSpace(dto.GpsClaimNo) ? "GPSC" + now.ToString("yyMMddHHmmss") : dto.GpsClaimNo.Trim().ToUpperInvariant();
            var dv = (dto.GpsDvNo ?? "").Trim().ToUpperInvariant();
            var old = await db.GpsClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GpsClaimNo == no);
            if (old is null && isDelete) return Results.Ok(new { gpsClaimNo = no, deleted = false }); // nguồn: goto MyCodeLabel_Done
            // GPSF_GPSClaim_Save_InvalidGPSClaimStatus: chỉ sửa/xoá khi claim còn P.
            if (old is not null && old.GPSClaimStatus != "P")
                return Results.BadRequest(new { error = "Chỉ sửa/xoá phiếu khiếu nại trạng thái chờ duyệt (P).", gpsClaimStatus = old.GPSClaimStatus });
            if (string.IsNullOrWhiteSpace(dv)) return Results.BadRequest(new { error = "Cần số thiết bị GPS (GpsDvNo)." });
            // Sto_StoBalanceGPS_CheckDB("STOGPS", dv, exist=1, block="", InStatus="0", MapStatus="0"): TB phải có tồn ở kho STOGPS, đã xuất kho và chưa gắn xe.
            var bal = await db.GpsBalances.FirstOrDefaultAsync(b => b.OrgId == t.OrgId && b.StorageCode == "STOGPS" && b.GpsDvNo == dv);
            if (bal is null) return Results.BadRequest(new { error = "Không tìm thấy thiết bị trong tồn kho STOGPS (Sto_StoBalanceGPS_CheckDB_StoBalanceGPSNotFound).", gpsDvNo = dv });
            if (bal.InStatus != "0") return Results.BadRequest(new { error = "Thiết bị đang nằm trong kho (InStatus phải = 0).", inStatus = bal.InStatus });
            if (bal.MapStatus != "0") return Results.BadRequest(new { error = "Thiết bị đang gắn xe (MapStatus phải = 0).", mapStatus = bal.MapStatus });
            var files = (dto.Files ?? new()).ToList();
            // GPSF_GPSClaim_Save_GPSClaimAttachFileTableBlank: lưu (không xoá) bắt buộc có file đính kèm.
            if (!isDelete && files.Count == 0) return Results.BadRequest(new { error = "Cần ít nhất 1 file đính kèm (GPSF_GPSClaimAttachFile)." });
            db.GpsClaimAttachFiles.RemoveRange(await db.GpsClaimAttachFiles.Where(x => x.OrgId == t.OrgId && x.GPSClaimNo == no).ToListAsync());
            if (old is not null) db.GpsClaims.Remove(old);
            if (!isDelete)
            {
                // Nguồn có đọc CreateDateTime/CreateBy cũ nhưng dòng chèn lại dùng dtimeTDate/strPartnerUserCode ⇒ sửa = đặt lại ngày tạo (giữ đúng hành vi đang chạy).
                db.GpsClaims.Add(new GpsClaim { OrgId = t.OrgId, GpsClaimNo = no, GpsDvNo = dv, CreateDateTime = now, CreateBy = who,
                    LUDateTime = now, LUBy = who, GPSReceivedStatus = "P", GPSFixStatus = "P", GPSClaimStatus = "P",
                    GPSBeforeFixRemark = (dto.GPSBeforeFixRemark ?? "").Trim(), Remark = (dto.Remark ?? "").Trim(),
                    LogLUDateTime = now, LogLUBy = who });
                foreach (var f in files)
                    db.GpsClaimAttachFiles.Add(new GpsClaimAttachFile { OrgId = t.OrgId, GPSClaimNo = no, FileIndex = f.FileIndex,
                        GPSFilePath = f.GPSFilePath ?? "", GPSFileName = f.GPSFileName ?? "", GPSFileType = f.GPSFileType ?? "",
                        Remark = f.Remark ?? "", LogLUDateTime = now, LogLUBy = who });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { gpsClaimNo = no, gpsDvNo = dv, deleted = isDelete, gpsClaimStatus = isDelete ? null : "P" });
        }).RequireAuthorization();


        // approve (ApproveX) · receive (ReceiveX) · updinfo (UpdAfterReceiveX) · finish (FinishGPSFixX).
        app.MapPost("/api/gpsclaims/{no}/{action}", async (string no, string action, GpsClaimActionDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve" or "receive" or "updinfo" or "finish")) return Results.BadRequest(new { error = "action = approve|receive|updinfo|finish" });
            dto ??= new GpsClaimActionDto(null, null, null, null, null, null);
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            no = no.Trim().ToUpperInvariant();
            var g = await db.GpsClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GpsClaimNo == no);
            if (g is null) return Results.NotFound(new { error = "Không tìm thấy phiếu khiếu nại (GPSF_GPSClaim_CheckDB_GPSClaimNoNotFound).", no });
            // GPSF_GPSClaim_CheckDB: so khớp lần lượt Received → Fix → Claim với danh sách cho phép của từng hàm.
            IResult? Check(string recv, string fix, string claim)
            {
                if (recv.Length > 0 && g.GPSReceivedStatus != recv) return Results.BadRequest(new { error = "Trạng thái tiếp nhận không hợp lệ.", expected = recv, gpsReceivedStatus = g.GPSReceivedStatus });
                if (fix.Length > 0 && g.GPSFixStatus != fix) return Results.BadRequest(new { error = "Trạng thái xử lý không hợp lệ.", expected = fix, gpsFixStatus = g.GPSFixStatus });
                if (claim.Length > 0 && g.GPSClaimStatus != claim) return Results.BadRequest(new { error = "Trạng thái phiếu khiếu nại không hợp lệ.", expected = claim, gpsClaimStatus = g.GPSClaimStatus });
                return null;
            }
            var remark = (dto.Remark ?? "").Trim();
            if (action == "approve")
            {
                if (Check("P", "", "P") is { } bad) return bad;
                g.ApproveDateTime = now; g.ApproveBy = who; g.GPSReceivedStatus = "G"; g.GPSClaimStatus = "A"; g.Remark = remark;
                g.LUDateTime = now; g.LUBy = who; g.LogLUDateTime = now; g.LogLUBy = who;
            }
            else if (action == "receive")
            {
                if (Check("G", "", "A") is { } bad) return bad;
                g.GPSReceivedDateTime = now; g.GPSReceivedBy = who; g.GPSReceivedStatus = "F"; g.GPSFixStatus = "G"; g.Remark = remark;
                g.LUDateTime = now; g.LUBy = who; g.LogLUDateTime = now; g.LogLUBy = who;
            }
            else if (action == "updinfo")
            {
                if (Check("F", "G", "A") is { } bad) return bad;
                var ft = (dto.FtColsUpd ?? "").Trim().ToUpperInvariant();
                if (ft.Contains("GPSF_GPSCLAIM.GPSERRORTYPE"))
                {
                    var et = (dto.GPSErrorType ?? "").Trim().ToUpperInvariant();
                    // Mst_GPSErrorType_CheckDB(exist=1, FlagActive=1)
                    if (!await db.GpsErrorTypes.AnyAsync(x => x.OrgId == t.OrgId && x.GPSErrorType == et && x.FlagActive == "1"))
                        return Results.BadRequest(new { error = "Loại xử lý không tồn tại hoặc ngừng hoạt động (Mst_GPSErrorType).", gpsErrorType = et });
                    g.GPSErrorType = et;
                }
                if (ft.Contains("GPSF_GPSCLAIM.GPSFINISHFIXEXPECTEDDATE"))
                    g.GPSFinishFixExpectedDate = DateTime.TryParse(dto.GPSFinishFixExpectedDate, out var d) ? d.Date : null;
                // Nguồn có tính bUpd_Remark nhưng KHÔNG ghi Remark, cũng không đổi LUDateTime — chỉ LogLU*.
                g.LogLUDateTime = now; g.LogLUBy = who;
            }
            else // finish
            {
                if (Check("F", "G", "A") is { } bad) return bad;
                // GPSF_GPSClaim_FinishGPSFix_InvalidGPSErrorType
                if (string.IsNullOrWhiteSpace(g.GPSErrorType)) return Results.BadRequest(new { error = "Chưa chọn loại xử lý (GPSErrorType) — lưu thông tin xử lý trước." });
                g.GPSAfterFixRemark = (dto.GPSAfterFixRemark ?? "").Trim(); g.GPSFinishFixDateTime = now; g.GPSFinishFixBy = who;
                g.GPSFixStatus = "F"; g.Remark = remark; g.LUDateTime = now; g.LUBy = who; g.LogLUDateTime = now; g.LogLUBy = who;
                // Nguồn chỉ INSERT thêm file FIX (không xoá file cũ).
                foreach (var f in dto.Files ?? new())
                    db.GpsClaimAttachFiles.Add(new GpsClaimAttachFile { OrgId = t.OrgId, GPSClaimNo = no, FileIndex = f.FileIndex,
                        GPSFilePath = f.GPSFilePath ?? "", GPSFileName = f.GPSFileName ?? "", GPSFileType = f.GPSFileType ?? "",
                        Remark = f.Remark ?? "", LogLUDateTime = now, LogLUBy = who });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { g.GpsClaimNo, g.GPSClaimStatus, g.GPSReceivedStatus, g.GPSFixStatus, g.GPSErrorType });
        }).RequireAuthorization();


        // ===== Cập nhật trạng thái đóng thùng (CarVINUpdate_TypeCB — port 1:1 FrmUpdateVIN_TypeCB) =====
        app.MapGet("/api/vinpackings", async (AppDbContext db, ITenantContext t, string? vin, string? typeCB) =>
        {
            var q = db.VinPackings.Where(v => v.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(v => v.Vin.Contains(vin.ToUpper()));
            if (!string.IsNullOrWhiteSpace(typeCB)) q = q.Where(v => v.TypeCB == typeCB);
            var items = await q.OrderByDescending(v => v.Id).Take(500)
                .Select(v => new { v.Vin, v.TypeCB, v.LoaiThung, v.ActualSpec, v.SerialNo, v.InspectionDate, v.AVNCode, v.AVNDate, v.AVNScreenSerialNo, v.UpdatedAt }).ToListAsync();
            return Results.Ok(new { count = items.Count, packed = items.Count(x => x.TypeCB == "1"), items });
        }).RequireAuthorization();


        // Sửa hàng loạt spec thực tế + số seri + mã/ngày/seri AVN theo VIN (port 1:1 FrmUpdateCVActualSpec, 2010.HTC/Sales/Phase2) — KHÔNG đổi TypeCB.
        app.MapPost("/api/vinpackings/actualspec", async (VinActualSpecDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.Vin)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu cần cập nhật" });
            int updated = 0;
            foreach (var r in rows)
            {
                var vin = r.Vin.Trim().ToUpperInvariant();
                var v = await db.VinPackings.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Vin == vin);
                if (v is null) { v = new VinPacking { OrgId = t.OrgId, Vin = vin }; db.VinPackings.Add(v); }
                v.ActualSpec = r.ActualSpec; v.SerialNo = r.SerialNo; v.AVNCode = r.AVNCode; v.AVNDate = r.AVNDate; v.AVNScreenSerialNo = r.AVNScreenSerialNo;
                v.UpdatedAt = DateTime.Now;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated });
        }).RequireAuthorization();


        // Batch upsert như import Excel: mỗi VIN → set TypeCB='1' (đã đóng thùng) + LoaiThung/ActualSpec/SerialNo/InspectionDate
        app.MapPost("/api/vinpackings", async (VinPackingDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = (dto.Items ?? new List<VinPackingRowDto>()).Where(r => !string.IsNullOrWhiteSpace(r.Vin)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Cần ít nhất 1 VIN." });
            int updated = 0;
            foreach (var r in rows)
            {
                var vin = r.Vin.Trim().ToUpperInvariant();
                var v = await db.VinPackings.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Vin == vin);
                if (v is null) { v = new VinPacking { OrgId = t.OrgId, Vin = vin }; db.VinPackings.Add(v); }
                v.TypeCB = "1"; v.LoaiThung = r.LoaiThung; v.ActualSpec = r.ActualSpec; v.SerialNo = r.SerialNo;
                v.InspectionDate = r.InspectionDate; v.UpdatedAt = DateTime.Now;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated });
        }).RequireAuthorization();


        // ===== Cập nhật VIN thật FVIN→RVIN (Sto_TranspPlanMapVinReal — port 1:1 FrmUpdateFVINToRVIN) =====
        // Map VIN kế hoạch (FVIN) sang VIN thật (RVIN) trên KH vận chuyển; batch như import Excel A1.
        // Mỗi cặp kiểm và lưu riêng như nguồn; needConfirm = VIN lệch mã xe của KH, gửi lại cặp đó với confirm = true để lưu.
        app.MapPost("/api/transplans/mapvin", async (MapVinDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var denied = await MiniHTC.Services.FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (denied is not null) return denied;
            var pairs = (dto.Pairs ?? new List<VinPairDto>())
                .Where(p => !string.IsNullOrWhiteSpace(p.FVIN) || !string.IsNullOrWhiteSpace(p.RVIN)).ToList();
            if (pairs.Count == 0) return Results.BadRequest(new { error = "Cần ít nhất 1 cặp FVIN/RVIN." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var results = new List<object>();
            int mapped = 0;
            foreach (var p in pairs)
            {
                var (error, warning) = await TransportPlanVinRules.MapRealVinAsync(db, t.OrgId, p.FVIN, p.RVIN, p.Confirm, who, DateTime.Now);
                var issue = error ?? warning;
                if (issue is null) mapped++;
                results.Add(new { fvin = p.FVIN?.Trim().ToUpperInvariant(), rvin = p.RVIN?.Trim().ToUpperInvariant(), ok = issue is null,
                    needConfirm = warning is not null, code = issue?.Code, warning = issue?.Message });
            }
            return Results.Ok(new { total = pairs.Count, mapped, results });
        }).RequireAuthorization();

        app.MapGet("/api/retrievereqs", async (AppDbContext db, ITenantContext t, string? status, string? dealer, string? type,
            string? transpReqNo, string? vin, string? refOrdNo, string? transporterCode, DateTime? dateFrom, DateTime? dateTo) =>
        {
            // #1239 SUA BUG THAT: filter cu doi chieu voi TranspReqTypeHeaderOnly - cot nay KHONG TON TAI trong
            // nguon (#354, chua tung duoc ghi o bat ky endpoint nao, chi dung lam gia tri seed migrate sang dong)
            // ⇒ moi request MOI TAO deu co cot nay = NULL, khong bao gio khop dieu kien so sanh chuoi ⇒ GET nay
            // LUON TRA RONG bat ke type truyen vao gi. Doi sang loc theo TranspReqType (cot header thuc su duoc
            // ghi khi tao, dong 80542).
            // #312 lọc theo cột loại ở đầu phiếu mà POST thực sự ghi (`TranspReqType`) — bản cũ lọc `TranspReqTypeHeaderOnly`
            // (POST không bao giờ gán) ⇒ phiếu mới tạo KHÔNG BAO GIỜ hiện ra.
            var typ = string.IsNullOrWhiteSpace(type) ? "Retrieve" : type;
            var q = db.RetrieveRequests.Where(r => r.OrgId == t.OrgId && r.TranspReqType == typ);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.TranspReqStatus == status);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(r => r.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(transporterCode))
            {
                var transporter = transporterCode.Trim().ToUpperInvariant();
                q = q.Where(r => r.TransporterCode == transporter);
            }
            // Cùng hàm SearchTranspReq của nguồn (SalesService.cs:23042) cho mọi loại YCVT.
            q = RearCbTranspReqManager.ApplySearch(q, db, transpReqNo, vin, refOrdNo, dateFrom, dateTo);
            var items = await q.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.TranspReqNo, r.DealerCode, r.TransporterCode, r.Reason, r.TranspReqStatus, r.CreatedDate, r.ApprovedDate, r.TranspReqType, 
                // #156 parity Sto_TranspReq.
                r.TransportContractNo, r.CreatedBy, r.ApprovedBy, r.LogLUDateTime, r.LogLUBy,
                cars = db.RetrieveReqCars.Count(c => c.OrgId == t.OrgId && c.ReqId == r.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // type: Retrieve (mặc định, FrmNewRetrieveTransReq) | StorageRearrCB (FrmMngRearCBTranspReq — YC chuyển kho đóng thùng) | StorageRearrange (FrmMngRearrangeTranspReq).
        app.MapPost("/api/retrievereqs", async (RetrieveReqDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode) || string.IsNullOrWhiteSpace(dto.TransporterCode))
                return Results.BadRequest(new { error = "Cần DealerCode và TransporterCode." });
            var type = string.IsNullOrWhiteSpace(dto.TranspReqType) ? "Retrieve" : dto.TranspReqType.Trim();
            if (!_transpReqTypes.Contains(type)) return Results.BadRequest(new { error = "TranspReqType = Retrieve|StorageRearrCB|StorageRearrange" });
            var vins = (dto.Cars ?? new List<RetrieveReqCarDto>()).Where(c => !string.IsNullOrWhiteSpace(c.Vin)).ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "Cần ít nhất 1 VIN." });
            var dupe = vins.GroupBy(c => c.Vin.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bị trùng!" });
            var no = _transpReqPrefix(type) + DateTime.Now.ToString("yyMMddHHmmss");
            var r = new RetrieveRequest { OrgId = t.OrgId, TranspReqNo = no, DealerCode = dto.DealerCode.Trim().ToUpperInvariant(), TransporterCode = dto.TransporterCode.Trim().ToUpperInvariant(), Reason = dto.Reason, TranspReqStatus = "P", TranspReqType = type ,
                // #156 parity Sto_TranspReq.
                TransportContractNo = dto.TransportContractNo, CreatedBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system",
                LogLUDateTime = DateTime.Now, LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system" };
            db.RetrieveRequests.Add(r); await db.SaveChangesAsync();
            foreach (var c in vins)
                db.RetrieveReqCars.Add(new RetrieveReqCar { OrgId = t.OrgId, ReqId = r.Id, Vin = c.Vin.Trim().ToUpperInvariant(), StorageCode = c.StorageCode, TranspReqDtlStatus = "P" ,
                    // #156 parity Sto_TranspReqDtl — loại nằm ở DÒNG; nếu client chưa gửi thì lấy loại của phiếu.
                    TranspReqType = c.TranspReqType ?? type, RefOrdNo = c.RefOrdNo,
                    // 🔴 luật nguồn (Biz.HTC.WH.cs:109610): điều chuyển kho ⇒ CarId để NULL.
                    CarId = ((c.TranspReqType ?? type) is "STORAGEREARRANGE" or "STORAGEREARRCB") ? null : c.CarId,
                    LogLUDateTime = DateTime.Now, LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system" });
            await db.SaveChangesAsync();
            return Results.Ok(new { r.TranspReqNo, r.DealerCode, r.TransporterCode, cars = vins.Count, r.TranspReqStatus });
        }).RequireAuthorization();


        app.MapGet("/api/retrievereqs/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RetrieveRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TranspReqNo == no);
            if (r is null) return Results.NotFound(new { no });
            var cars = await db.RetrieveReqCars.Where(c => c.OrgId == t.OrgId && c.ReqId == r.Id)
                .Select(c => new { c.Vin, c.StorageCode, c.TranspReqDtlStatus, c.TranspReqType, c.RefOrdNo, c.CarId, c.LogLUDateTime, c.LogLUBy /*merge session-a*/  }).ToListAsync();
            return Results.Ok(new { r.TranspReqNo, r.TranspReqStatus, count = cars.Count, cars, r.DealerCode, r.TransporterCode, r.Reason,  r.CreatedDate, r.ApprovedDate, r.TranspReqType, r.TransportContractNo, r.CreatedBy, r.ApprovedBy, r.LogLUDateTime, r.LogLUBy /*merge session-a*/  });
        }).RequireAuthorization();


        // Sto_TranspReq_Del_New20181119 nhánh CARRETRIEVE: ?vin=A&vin=B, hết xe thì xóa luôn phiếu.
        app.MapDelete("/api/retrievereqs/{no}", async (string no, [FromQuery(Name = "vin")] string[]? vin, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var denied = await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (denied is not null) return denied;
            var r = await RetrieveTranspReqRemover.RemoveCarsAsync(db, t.OrgId, no, vin ?? Array.Empty<string>());
            return r.Error is null
                ? Results.Ok(new { transpReqNo = no.Trim().ToUpperInvariant(), deletedCars = r.DeletedCars, requestDeleted = r.RequestDeleted })
                : Results.Json(new { error = r.Error, code = r.Code }, statusCode: r.StatusCode);
        }).RequireAuthorization();


        // #312 Sto_TranspReq_Approve_New20181119 (Biz.HTC.WH.cs:108029, strFlagUnapprove): duyệt chỉ từ "P" → "A";
        // từ chối ("Được hủy các YCVT A khi chưa có BBGN") từ "P" HOẶC "A" → "R". Cả hai đều ghi ApprovedDate/ApprovedBy,
        // dòng chi tiết nhận đúng trạng thái phiếu.
        // ĐÃ TRẢ NỢ 1:1 theo Biz.HTC.WH.cs:108261-108290: khi hủy/từ chối YCVT, kiểm tra không được tồn tại BBGN (Sto_DlvMinutes / TranspDlvConfirms) ở trạng thái ('P', 'A').
        app.MapPost("/api/retrievereqs/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve" or "reject")) return Results.BadRequest(new { error = "action = approve|reject" });
            no = no.Trim().ToUpperInvariant();
            var r = await db.RetrieveRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TranspReqNo == no);
            if (r is null) return Results.NotFound(new { no });
            var approve = action == "approve";
            if (approve ? r.TranspReqStatus != "P" : r.TranspReqStatus is not ("P" or "A"))
                return Results.BadRequest(new { error = "Trạng thái yêu cầu vận chuyển không hợp lệ (Sto_TranspReq_Approve_InvalidSRTReqStatus).",
                    current = r.TranspReqStatus, validList = approve ? "P" : "P,A" });
            if (!approve)
            {
                var existDlv = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TranspReqNo == no && (x.FDlvMnStatus == "P" || x.FDlvMnStatus == "A"));
                if (existDlv is not null)
                    return Results.BadRequest(new {
                        error = "Đã tồn tại BBGN (Sto_TranspReq_Approve_InvalidStoDLV).",
                        code = "Sto_TranspReq_Approve_InvalidStoDLV",
                        transpReqNo = no,
                        existDlvMnNo = existDlv.DlvMinutesNo,
                        currentFDlvMnStatus = existDlv.FDlvMnStatus
                    });
            }
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            r.TranspReqStatus = approve ? "A" : "R"; r.ApprovedDate = now.Date; r.ApprovedBy = who; r.LogLUDateTime = now; r.LogLUBy = who;
            foreach (var c in await db.RetrieveReqCars.Where(c => c.OrgId == t.OrgId && c.ReqId == r.Id).ToListAsync())
                c.TranspReqDtlStatus = r.TranspReqStatus;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.TranspReqNo, r.TranspReqStatus, r.ApprovedDate, r.ApprovedBy,
                dlvMinutesGuardNote = "ĐÃ TRẢ NỢ 1:1 theo Biz.HTC.WH.cs:108261-108290: chặn hủy YCVT khi đã có BBGN ở trạng thái P hoặc A." });
        }).RequireAuthorization();


        // ===== Phí bảo hiểm (Mst_InsuranceFee — port 1:1 FrmMst_InsuranceFee) =====
        app.MapGet("/api/insfees", async (AppDbContext db, ITenantContext t, string? q) =>
        {
            var query = db.InsuranceFees.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.Code.Contains(q) || (x.ContractNo ?? "").Contains(q));
            var items = await query.OrderBy(x => x.Code).Select(x => new
            { x.Code, x.InsCompanyCode, x.InsTypeCode, x.ContractNo, x.Fee, x.Percent, x.EffStartDate, x.Status, x.CreatedAt }).ToListAsync();   // #1258 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/insfees", async (InsFeeDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.Code)) return Results.BadRequest(new { error = "Cần Code." });
            var code = dto.Code.Trim().ToUpperInvariant();
            var x = await db.InsuranceFees.FirstOrDefaultAsync(y => y.OrgId == t.OrgId && y.Code == code);
            if (x is null) { x = new InsuranceFee { OrgId = t.OrgId, Code = code }; db.InsuranceFees.Add(x); }
            x.InsCompanyCode = dto.InsCompanyCode; x.InsTypeCode = dto.InsTypeCode; x.ContractNo = dto.ContractNo;
            x.Fee = dto.Fee; x.Percent = dto.Percent; x.EffStartDate = dto.EffStartDate; x.Status = dto.Status ?? "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { x.Code, x.Fee, x.Percent });
        }).RequireAuthorization();


        app.MapDelete("/api/insfees/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var x = await db.InsuranceFees.FirstOrDefaultAsync(y => y.OrgId == t.OrgId && y.Code == code);
            if (x is null) return Results.NotFound(new { code });
            db.InsuranceFees.Remove(x); await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        // ===== Hạn mức phân bổ xe (Mst_Quota — port 1:1 FrmMngQuota) =====
        app.MapGet("/api/quotas", async (AppDbContext db, ITenantContext t, string? period, string? dealer) =>
        {
            // #1259 SUA BUG THAT: xem chu thich doi xung o GET /api/mstquotas - bang Quotas dung chung cho
            // 2 tinh nang, loc theo ModelCode (khoa BAT BUOC cua tinh nang nay) de khong dinh dong "rac" cua
            // Mst_Quota (cum kia khong bao gio set ModelCode, mac dinh "").
            var q = db.Quotas.Where(x => x.OrgId == t.OrgId && x.ModelCode != "");
            if (!string.IsNullOrWhiteSpace(period)) q = q.Where(x => x.Period == period);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            var rows = await q.OrderBy(x => x.Period).ThenBy(x => x.DealerCode).Take(500).Select(x => new
            { x.DealerCode, x.ModelCode, x.Period, x.Qty, x.UsedQty, remain = x.Qty - x.UsedQty, x.UpdatedAt }).ToListAsync();   // #1350 §12
            return Results.Ok(new { count = rows.Count, totalQty = rows.Sum(r => r.Qty), totalUsed = rows.Sum(r => r.UsedQty), rows });
        }).RequireAuthorization();


        app.MapPost("/api/quotas", async (QuotaDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode) || string.IsNullOrWhiteSpace(dto.ModelCode) || string.IsNullOrWhiteSpace(dto.Period))
                return Results.BadRequest(new { error = "Cần DealerCode, ModelCode, Period." });
            if (dto.Qty < 0) return Results.BadRequest(new { error = "Số lượng quota không được âm." });
            var dealer = dto.DealerCode.Trim().ToUpperInvariant(); var model = dto.ModelCode.Trim().ToUpperInvariant(); var period = dto.Period.Trim();
            var x = await db.Quotas.FirstOrDefaultAsync(y => y.OrgId == t.OrgId && y.DealerCode == dealer && y.ModelCode == model && y.Period == period);
            if (x is null) { x = new Quota { OrgId = t.OrgId, DealerCode = dealer, ModelCode = model, Period = period }; db.Quotas.Add(x); }
            x.Qty = dto.Qty; if (dto.UsedQty.HasValue) x.UsedQty = dto.UsedQty.Value; x.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { x.DealerCode, x.ModelCode, x.Period, x.Qty, remain = x.Qty - x.UsedQty });
        }).RequireAuthorization();


        app.MapGet("/api/reqpaymentdiscounts", async (AppDbContext db, ITenantContext t, string? q, string? status, string? dlrSignStatus, string? htcSignStatus) =>
        {
            var qry = db.ReqPaymentDiscounts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.PaymentDiscountNo.Contains(q!) || x.DealerCode.Contains(q!));
            if (!string.IsNullOrWhiteSpace(status)) qry = qry.Where(x => x.PmtDctStatus == status);
            if (!string.IsNullOrWhiteSpace(dlrSignStatus)) qry = qry.Where(x => x.DlrSignStatus == dlrSignStatus);
            if (!string.IsNullOrWhiteSpace(htcSignStatus)) qry = qry.Where(x => x.HTCSignStatus == htcSignStatus);
            var heads = await qry.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            var ids = heads.Select(x => x.Id).ToList();
            // Cộng ở phía client: SQLite (fallback) không SUM được decimal.
            var agg = (await db.ReqPaymentDiscountLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.ReqId))
                    .Select(l => new { l.ReqId, l.TotalDiscountPrice }).ToListAsync())
                .GroupBy(l => l.ReqId).Select(g => new { ReqId = g.Key, Qty = g.Count(), Sum = g.Sum(l => l.TotalDiscountPrice) }).ToList();
            var items = heads.Select(x =>
            {
                var a = agg.FirstOrDefault(z => z.ReqId == x.Id);
                return new
                { x.PaymentDiscountNo, x.DealerCode, x.PGDateEndFrom, x.PGDateEndTo, x.FilePath, x.CreateDTime, x.CreateBy, x.LUDTime, x.LUBy,
                  x.HTCApprDTime, x.HTCApprBy, x.DlrSignDTime, x.DlrSignBy, x.HTCSignDTime, x.HTCSignBy,
                  x.RejectDTime, x.RejectBy, x.CancelDTime, x.CancelBy,
                  x.PmtDctStatus, PmtDctStatusName = ReqPmtDctStatusName(x.PmtDctStatus),
                  x.DlrSignStatus, DlrSignStatusName = ReqSignStatusName(x.DlrSignStatus),
                  x.HTCSignStatus, HTCSignStatusName = ReqSignStatusName(x.HTCSignStatus),
                  x.LogLUDateTime, x.LogLUBy, QtyCar = a?.Qty ?? 0, SUMTotalDiscountPrice = a?.Sum ?? 0m };
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/reqpaymentdiscounts/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = Uri.UnescapeDataString(no).Trim().ToUpperInvariant();
            var h = await db.ReqPaymentDiscounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentDiscountNo == no);
            if (h is null) return Results.NotFound(new { no });
            var lines = await db.ReqPaymentDiscountLines.Where(l => l.OrgId == t.OrgId && l.ReqId == h.Id).Select(l => new
            { l.VIN, l.CarId, l.GuaranteeNo, l.DealerCode, l.UnitPrice,
              l.PaymentEndDatePhase1, l.AmountPhase1, l.DiscountDateNumberPhase1, l.DiscountPercentPhase1, l.DiscountPricePhase1,
              l.PaymentEndDatePhase2, l.AmountPhase2, l.DiscountDateNumberPhase2, l.DiscountPercentPhase2, l.DiscountPricePhase2,
              l.PaymentEndDatePhase3, l.AmountPhase3, l.DiscountDateNumberPhase3, l.DiscountPercentPhase3, l.DiscountPricePhase3,
              l.TotalAmount, l.TotalDiscountPrice, l.PmtDctDtlStatus, l.LogLUDateTime, l.LogLUBy, l.FlagGuaranteeCarCancel }).ToListAsync();   // #402
            return Results.Ok(new { h.PaymentDiscountNo, h.DealerCode, h.PGDateEndFrom, h.PGDateEndTo, h.CreateDTime, h.CreateBy,
                h.PmtDctStatus, h.DlrSignStatus, h.HTCSignStatus, h.HTCApprDTime, h.HTCApprBy, h.DlrSignDTime, h.DlrSignBy,
                h.HTCSignDTime, h.HTCSignBy, h.RejectDTime, h.RejectBy, h.CancelDTime, h.CancelBy, lines });
        }).RequireAuthorization();


        // Req_PaymentDiscount_SaveX — tạo (số mới) / sửa (gửi PaymentDiscountNo) / xoá (FlagIsDelete="1"); xoá-rồi-ghi lại toàn bộ dòng.
        app.MapPost("/api/reqpaymentdiscounts", async (ReqPaymentDiscountDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var isDelete = dto.FlagIsDelete == "1";
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Cần mã đại lý" });
            var dealer = dto.DealerCode.Trim().ToUpperInvariant();
            var no = (dto.PaymentDiscountNo ?? "").Trim().ToUpperInvariant();
            if (no.Length == 0)
            {
                // Gen PaymentDiscountNo: "yyyyMMdd-NNN/DNCK/{DealerCode}", NNN = số thứ tự lớn nhất trong ngày của đại lý + 1.
                var day = now.ToString("yyyyMMdd"); var d0 = now.Date; var d1 = d0.AddDays(1);
                var todays = await db.ReqPaymentDiscounts.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.CreateDTime >= d0 && x.CreateDTime < d1)
                    .Select(x => x.PaymentDiscountNo).ToListAsync();
                var nIdx = todays.Select(n => n.Length >= 12 && int.TryParse(n.Substring(9, 3), out var k) ? k : 0).DefaultIfEmpty(0).Max();
                no = $"{day}-{nIdx + 1:000}/DNCK/{dealer}";
            }
            var h = await db.ReqPaymentDiscounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentDiscountNo == no);
            if (h is null && isDelete) return Results.Ok(new { paymentDiscountNo = no, deleted = false });
            // Req_PaymentDiscount_Save_InvalidDlrSignStatus — nguồn dùng AND cả ba "khác" (chỉ chặn khi CẢ BA trục đã rời trạng thái đầu); giữ đúng hành vi đang chạy.
            if (h is not null && h.PmtDctStatus != "NS" && h.DlrSignStatus != "P" && h.HTCSignStatus != "P")
                return Results.BadRequest(new { error = "Đề nghị đã qua bước ký/duyệt, không sửa/xoá được (Req_PaymentDiscount_Save_InvalidDlrSignStatus).",
                    h.PmtDctStatus, h.DlrSignStatus, h.HTCSignStatus });
            var lines = dto.Lines ?? new List<ReqPaymentDiscountLineDto>();
            if (!isDelete && lines.Count == 0) return Results.BadRequest(new { error = "Không có VIN nào (Req_PaymentDiscount_Save_Input_Req_PaymentDiscountDtlInvalid)." });
            var createDTime = h?.CreateDTime ?? now; var createBy = h?.CreateBy ?? who;
            if (h is not null)
            {
                db.ReqPaymentDiscountLines.RemoveRange(db.ReqPaymentDiscountLines.Where(l => l.OrgId == t.OrgId && l.ReqId == h.Id));
                db.ReqPaymentDiscounts.Remove(h);
                await db.SaveChangesAsync();
            }
            if (isDelete) return Results.Ok(new { paymentDiscountNo = no, deleted = true });
            h = new ReqPaymentDiscount { OrgId = t.OrgId, PaymentDiscountNo = no, DealerCode = dealer, PGDateEndFrom = dto.PGDateEndFrom, PGDateEndTo = dto.PGDateEndTo,
                CreateDTime = createDTime, CreateBy = createBy, LUDTime = now, LUBy = who,
                PmtDctStatus = "NS", DlrSignStatus = "P", HTCSignStatus = "P", LogLUDateTime = now, LogLUBy = who };
            db.ReqPaymentDiscounts.Add(h); await db.SaveChangesAsync();

            decimal totalAmount = 0, totalDiscount = 0;
            foreach (var l in lines)
            {
                decimal DiscP(decimal amount, int days, decimal percent) => Math.Round(amount * (percent / 100m) * (days / 365m), 0);
                var d1 = DiscP(l.AmountPhase1, l.DiscountDateNumberPhase1, l.DiscountPercentPhase1);
                var d2 = DiscP(l.AmountPhase2, l.DiscountDateNumberPhase2, l.DiscountPercentPhase2);
                var d3 = DiscP(l.AmountPhase3, l.DiscountDateNumberPhase3, l.DiscountPercentPhase3);
                var lineAmount = l.AmountPhase1 + l.AmountPhase2 + l.AmountPhase3;
                var lineDiscount = d1 + d2 + d3;
                totalAmount += lineAmount; totalDiscount += lineDiscount;
                db.ReqPaymentDiscountLines.Add(new ReqPaymentDiscountLine
                {
                    OrgId = t.OrgId, ReqId = h.Id, VIN = (l.Vin ?? "").Trim().ToUpperInvariant(), CarId = l.CarId,
                    GuaranteeNo = string.IsNullOrWhiteSpace(l.GuaranteeNo) ? null : l.GuaranteeNo.Trim().ToUpperInvariant(), DealerCode = dealer, UnitPrice = l.UnitPrice,
                    FlagGuaranteeCarCancel = (l.FlagGuaranteeCarCancel ?? "").Trim() == "1" ? "1" : "0",   // #402 StdFlag
                    PaymentEndDatePhase1 = l.PaymentEndDatePhase1, AmountPhase1 = l.AmountPhase1, DiscountDateNumberPhase1 = l.DiscountDateNumberPhase1, DiscountPercentPhase1 = l.DiscountPercentPhase1, DiscountPricePhase1 = d1,
                    PaymentEndDatePhase2 = l.PaymentEndDatePhase2, AmountPhase2 = l.AmountPhase2, DiscountDateNumberPhase2 = l.DiscountDateNumberPhase2, DiscountPercentPhase2 = l.DiscountPercentPhase2, DiscountPricePhase2 = d2,
                    PaymentEndDatePhase3 = l.PaymentEndDatePhase3, AmountPhase3 = l.AmountPhase3, DiscountDateNumberPhase3 = l.DiscountDateNumberPhase3, DiscountPercentPhase3 = l.DiscountPercentPhase3, DiscountPricePhase3 = d3,
                    TotalAmount = lineAmount, TotalDiscountPrice = lineDiscount, PmtDctDtlStatus = "NS", LogLUDateTime = now, LogLUBy = who
                });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { h.PaymentDiscountNo, h.DealerCode, lines = lines.Count, totalAmount, totalDiscount, h.PmtDctStatus, h.DlrSignStatus, h.HTCSignStatus });
        }).RequireAuthorization();


        // 5 thao tác duyệt/ký — {no} là PaymentDiscountNo đã URL-encode (chứa "/").
        app.MapPost("/api/reqpaymentdiscounts/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // (yêu cầu PmtDct, DlrSign, HTCSign) cho từng thao tác — Req_PaymentDiscount_CheckDB của nguồn.
            (string pmt, string dlr, string htc)? need = action switch
            {
                "approve" or "reject" => ("NS", "P", "P"),
                "cancel" or "dlr-sign" => ("NS", "P", "A"),
                "htc-sign" => ("NS", "A1", "A"),
                _ => null
            };
            if (need is null) return Results.BadRequest(new { error = "action = approve|reject|cancel|dlr-sign|htc-sign" });
            no = Uri.UnescapeDataString(no).Trim().ToUpperInvariant();
            var h = await db.ReqPaymentDiscounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentDiscountNo == no);
            if (h is null) return Results.NotFound(new { error = "Không tìm thấy đề nghị chiết khấu.", no });
            var (np, nd, nh) = need.Value;
            if (h.PmtDctStatus != np) return Results.BadRequest(new { error = "Trạng thái đề nghị không hợp lệ (InvalidPmtDctStatus).", expected = np, h.PmtDctStatus });
            if (h.DlrSignStatus != nd) return Results.BadRequest(new { error = "Trạng thái ký của đại lý không hợp lệ (InvalidDlrSignStatus).", expected = nd, h.DlrSignStatus });
            if (h.HTCSignStatus != nh) return Results.BadRequest(new { error = "Trạng thái ký/duyệt của HTC không hợp lệ (InvalidHTCSignStatus).", expected = nh, h.HTCSignStatus });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            string dtl;
            switch (action)
            {
                case "approve": h.HTCSignStatus = "A"; h.HTCApprDTime = now; h.HTCApprBy = who; dtl = h.HTCSignStatus; break;
                case "reject": h.PmtDctStatus = "C"; h.HTCSignStatus = "R"; h.RejectDTime = now; h.RejectBy = who; dtl = h.HTCSignStatus; break;
                case "cancel": h.PmtDctStatus = "C"; h.HTCSignStatus = "C"; h.CancelDTime = now; h.CancelBy = who; dtl = h.HTCSignStatus; break;
                case "dlr-sign": h.DlrSignStatus = "A1"; h.DlrSignDTime = now; h.DlrSignBy = who; dtl = h.DlrSignStatus; break;
                default: h.PmtDctStatus = "S"; h.HTCSignStatus = "A2"; h.HTCSignDTime = now; h.HTCSignBy = who; dtl = h.HTCSignStatus; break;
            }
            h.LogLUDateTime = now; h.LogLUBy = who;
            foreach (var l in await db.ReqPaymentDiscountLines.Where(l => l.OrgId == t.OrgId && l.ReqId == h.Id).ToListAsync())
            { l.PmtDctDtlStatus = dtl; l.LogLUDateTime = now; l.LogLUBy = who; }
            await db.SaveChangesAsync();
            return Results.Ok(new { h.PaymentDiscountNo, h.PmtDctStatus, h.DlrSignStatus, h.HTCSignStatus, PmtDctDtlStatus = dtl });
        }).RequireAuthorization();


        app.MapPost("/api/orgs/register", async (RegisterOrgDto dto, AppDbContext db) =>
        {
            if (string.IsNullOrWhiteSpace(dto.Name)) return Results.BadRequest(new { error = "Cần Name." });
            var org = new Org { Name = dto.Name.Trim(), ApiKey = "htc_" + Guid.NewGuid().ToString("N") };
            db.Orgs.Add(org); await db.SaveChangesAsync();
            return Results.Ok(new { orgId = org.Id, apiKey = org.ApiKey });
        });



        // ===== #B37 BẢNG TỔNG HỢP XE CỦA ĐẠI LÝ — `RptCarCarGetSummary01_New20181115` (`FrmDealerMngCar`) =====
        // Trace LIVE: `FrmDealerMngCar` → `sv.SearchDealerSales` (`DealerService.cs:613`) → WS
        //   `RptCarCarGetSummary01` (`WSHTC.asmx.cs:27738`) → **`_biz.RptCarCarGetSummary01_New20181115`**
        //   (`BizHTC.Report.cs:299`); SQL nằm ở `TERP.BizHTC.SQLQuery/RptSQLQuery.cs:48481`
        //   (`mySql_RptCarCarGetSummary01_New20181115`).
        //   ⚠️ `BizHTC.Report - Copy.cs:350` có bản trùng tên — **file đó KHÔNG nằm trong `TERP.BizHTC.csproj`**
        //      (đã kiểm: grep csproj = 0), nên là bản chết; bản LIVE là `BizHTC.Report.cs`.
        // 🔴 **PHẠM VI THEO ABILITY LÀ INNER JOIN, KHÔNG PHẢI BỘ LỌC RỜI**: SQL nguồn ghi rõ
        //    `inner join Mst_Dealer md on cc.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)`
        //    kèm chú thích *"Must inner join to filter AbilityOfUser"* ⇒ xe của đại lý **không tra được trong
        //    `Mst_Dealer`** cũng bị LOẠI, không chỉ xe ngoài phạm vi BU.
        // 🔴 **PHÂN TRANG hai bước**: `#tbl_Car_Car_Filter_Temp` đánh `Row_Number() over (order by cc.CarId DESC)`
        //    trên **`select distinct cc.CarId`**, `MyCount` đếm trên bảng ĐÃ LỌC (trước khi cắt trang), rồi
        //    `#tbl_Car_Car_Filter` cắt `MyRowIdx between @MyRowIdx_Start and @MyRowIdx_End`.
        //    `@MyRowIdx_Start = recordStart + 1` — nguồn chú thích *"C# based from 0 but SqlIdx based from 1"*.
        // 🔴 **21 bộ lọc đều là `BuildClause(...)` dạng danh-sách-điều-kiện** trên `cc.*`; màn `FrmDealerMngCar`
        //    chỉ truyền **một** bộ: `CreatedDate` dạng khoảng (`Util.GenDateRangeCondition`), 20 bộ còn lại rỗng.
        //    Port giữ đủ 21 tham số để dùng lại cho các màn khác của cùng WS.
        // ⚠️ NỢ CÓ NHÃN — các khối làm giàu chưa port, **không bịa số**:
        //   · `#tbl_Pmt_GuaranteeDetail` (`Pmt_GuaranteeDetail` + `Pmt_Guarantee`, lọc
        //     `GuaranteeDetailStatus in ('P','A','F')` và `GuaranteeStatus in ('A','F')`) cùng các cột dẫn xuất
        //     `PMGDFlagWarning`, `PMGDPercentGP`;
        //   · khối thanh toán `zzzzClauseSelect_PaymentDetailWithDiscount_01` và các cột dẫn xuất
        //     `PMPDAmount_SumForNoneGuarantee`, `PMPDPaymentTotalPercent`, `PMPDPercentGG`,
        //     `PMPDGuaranteeRemain`, `PMPDRemain`;
        //   · `Mst_Calendar_GetForDayT` (tham số `HTC_DiscountPolicy_MaxDeclare_WorkingDays`) — MiniHTC chưa có
        //     tầng lịch làm việc (cùng nợ đã ghi ở #B33).
        //   Các cột này trả **null** kèm nhãn trong `debt`, KHÔNG suy công thức rồi ghi ra số.
        app.MapGet("/api/reports/dealer-cars-summary", async (
            AppDbContext db, ITenantContext t,
            string? carId, string? specCode, string? modelCode, string? colorCode, string? dealerCode,
            string? workOrderNoTemp, string? paymentStatus, string? deliveryStatus, string? flagAllowChangeVIN,
            string? flagActive, DateTime? createdFrom, DateTime? createdTo, string? createdBy, string? vin,
            string? sellStatus, string? carCancelType, string? buPattern, int? recordStart, int? recordCount) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // `inner join Mst_Dealer … and (md.BUCode like @strBUPatternOfUser)` — phạm vi là INNER JOIN.
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            var scope = dealers
                .Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Select(d => d.DealerCode).ToHashSet();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var beforeScope = cars.Count;
            cars = cars.Where(c => c.DealerCode != null && scope.Contains(c.DealerCode)).ToList();
            var droppedByDealerJoin = beforeScope - cars.Count;

            // 21 bộ lọc `BuildClause` trên `cc.*` — mỗi cái chỉ áp khi có giá trị.
            static bool Like(string? v, string? k) => k is null || (v ?? "").ToUpperInvariant().Contains(k);
            string? U(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().ToUpperInvariant();
            var fCar = U(carId); var fSpec = U(specCode); var fModel = U(modelCode); var fColor = U(colorCode);
            var fWoTemp = U(workOrderNoTemp);
            var fDealer = U(dealerCode); var fPay = U(paymentStatus);
            var fDlv = U(deliveryStatus); var fChg = U(flagAllowChangeVIN); var fAct = U(flagActive);
            var fBy = U(createdBy); var fVin = U(vin); var fSell = U(sellStatus); var fCancel = U(carCancelType);

            cars = cars.Where(c =>
                Like(c.VIN, fCar) && Like(c.SpecCode, fSpec) && Like(c.ModelCode, fModel) && Like(c.ColorCode, fColor)
                && Like(c.WorkOrderNoTemp, fWoTemp)
                && Like(c.DealerCode, fDealer) && Like(c.PaymentStatus, fPay)
                && Like(c.DeliveryStatus, fDlv) && Like(c.FlagAllowChangeVIN, fChg) && Like(c.FlagActive, fAct)
                && Like(c.CreatedBy, fBy) && Like(c.VIN, fVin) && Like(c.SellStatus, fSell)
                && Like(c.CarCancelType, fCancel)).ToList();
            if (createdFrom is not null) cars = cars.Where(c => c.CreatedDate >= createdFrom).ToList();
            if (createdTo is not null) cars = cars.Where(c => c.CreatedDate <= createdTo).ToList();

            // `Row_Number() over (order by cc.CarId DESC)` trên `select distinct cc.CarId`; `MyCount` đếm TRƯỚC khi cắt trang.
            var orderedIds = cars.Select(c => c.VIN).Distinct().OrderByDescending(x => x, StringComparer.Ordinal).ToList();
            var myCount = orderedIds.Count;
            var pageIds = orderedIds.Skip(start).Take(count).ToHashSet();
            cars = cars.Where(c => pageIds.Contains(c.VIN)).ToList();

            // Các bảng làm giàu MiniHTC ĐÃ CÓ (SO · packing list · LC · tờ khai).
            var soCodes = cars.Where(c => c.SOCode != null).Select(c => c.SOCode!).Distinct().ToList();
            var sos = await db.SalesOrders.Where(o => o.OrgId == t.OrgId && soCodes.Contains(o.SoCode))
                .Select(o => new { o.SoCode, o.OrderType, o.DealerCode, o.Status, o.ProductionMonth, o.ExpectedMonth }).ToListAsync();
            var plNos = cars.Where(c => c.PackingListNo != null).Select(c => c.PackingListNo!).Distinct().ToList();
            var pls = await db.PackingLists.Where(p => p.OrgId == t.OrgId && plNos.Contains(p.PLNo)).AsNoTracking().ToListAsync();
            var declNos = cars.Where(c => c.DeclarationNo != null).Select(c => c.DeclarationNo!).Distinct().ToList();
            var tkhqs = await db.CtTkhqs.Where(k => k.OrgId == t.OrgId && declNos.Contains(k.DeclarationNo)).AsNoTracking().ToListAsync();

            var pageVinList = cars.Select(c => c.VIN).ToList();
            var grtDetails = await db.BankGuaranteeDtls
                .Where(g => g.OrgId == t.OrgId && pageVinList.Contains(g.CarId ?? "") && (g.GuaranteeDetailStatus == "P" || g.GuaranteeDetailStatus == "A" || g.GuaranteeDetailStatus == "F"))
                .Select(g => new { g.CarId, g.GrtValue }).ToListAsync();
            var grtMap = grtDetails.GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.Sum(x => x.GrtValue));

            var payTotals = await CachingForPaymentTotalAsync(db, t.OrgId, pageVinList, new[] { "A", "F" }, false);

            var items = cars.Select(c =>
            {
                var so = sos.FirstOrDefault(o => o.SoCode == c.SOCode);
                var pl = pls.FirstOrDefault(p => p.PLNo == c.PackingListNo);
                var kq = tkhqs.FirstOrDefault(k => k.DeclarationNo == c.DeclarationNo);

                var grtVal = grtMap.TryGetValue(c.VIN, out var gv) ? gv : (decimal?)null;
                var pt = payTotals.TryGetValue(c.VIN, out var p) ? p.AmountTotal : 0m;
                var unitPrice = c.UnitPriceActual ?? 0m;
                decimal? paidPct = unitPrice == 0m ? (decimal?)null : Math.Round(pt * 100m / unitPrice, 1);
                decimal? remain = unitPrice == 0m ? (decimal?)null : Math.Max(0m, unitPrice - pt);

                return new
                {
                    ccCarId = c.VIN, c.SpecCode, c.ModelCode, c.ColorCode, c.DealerCode,
                    c.PaymentStatus, c.DeliveryStatus, c.SellStatus, c.FlagActive, c.FlagAllowChangeVIN,
                    c.UnitPriceActual, c.CreatedDate, c.CreatedBy, c.CarCancelType, c.CarCancelDate,
                    ccWorkOrderNoTemp = c.WorkOrderNoTemp,
                    cvVIN = c.VIN, cvPackingListNo = c.PackingListNo,
                    cvEngineNo = c.EngineNo, cvKeyNo = c.KeyNo, cvCODate = c.CODate,
                    osoSOCode = so?.SoCode, osoSOType = so?.OrderType, osoDealerCode = so?.DealerCode,
                    osoSOStatus = so?.Status, osoProductionMonth = so?.ProductionMonth, osoExpectedMonth = so?.ExpectedMonth,
                    ctplPackingListNo = pl?.PLNo, ctplLCNo = pl?.LcNo, ctplPortCode = pl?.PortCode,
                    ctdDeclarationNo = kq?.DeclarationNo, ctdOpenDate = kq?.OpenDate,
                    // Đã trả nợ bảo lãnh và thanh toán:
                    pmgdGuaranteeValue = grtVal, pmgdFlagWarning = (string?)null, pmgdPercentGP = (decimal?)null,
                    pmpdAmountSum = (decimal?)pt, pmpdPaymentTotalPercent = paidPct, pmpdRemain = remain
                };
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                droppedByDealerJoin,
                scopeRule = "inner join Mst_Dealer … and md.BUCode like @strBUPatternOfUser — xe của đại lý không có trong Mst_Dealer cũng bị LOẠI",
                pagingRule = "Row_Number() over (order by cc.CarId DESC) trên distinct CarId; MyCount đếm TRƯỚC khi cắt trang; @MyRowIdx_Start = recordStart + 1",
                debt = "ĐÃ TRẢ NỢ: WorkOrderNoTemp đã lọc và trả về; khối Guarantee (GrtValue) và CachingForPaymentTotal (pmpdAmountSum/pmpdPaymentTotalPercent/pmpdRemain) đã được tính toán đầy đủ."
            });
        }).RequireAuthorization();

        // ===== #5798 BÁO CÁO PIVOT TỒN KHO THEO HĐ HTCV — `Frm2019_RptPivot_Instock_ByHTCVInvoice` =====
        // Trace: menu `MDI_ID_REPORT_PIVOT_INSTOCK_BYINVOICEHTCV` (558, FrmMain.cs:806 SỐNG) → WS
        //   `RptPivot_Instock_ByInvoiceHTCV` → `_biz.RptPivot_Instock_ByInvoiceHTCV`
        //   (2021.1.TCMotor `TERP.BizHTC/BizHTC.Report.cs:23918`). Trước #5798 Mini KHÔNG có route nào.
        // Đối chiếu từng dòng:
        //   · Chỉ dùng `strToDate` (form truyền FromDate ""). Guard: ToDate > hôm nay ⇒ lỗi
        //     `Rpt_InvCarDocument_01_InvalidReportDate`. RBAC `myCommon_CheckHTCDirect` bị COMMENT (20141031 mở cho
        //     đại lý xem) và `@strBUPatternOfUser` bind nhưng KHÔNG dùng trong SQL ⇒ không lọc phạm vi.
        //   · #tbl_Filter: Car_VIN `StoreDate <= ToDate` LEFT JOIN VAT_HTCInvoiceDetail (HTCStatusDetail not in R,C)
        //     LEFT JOIN VAT_HTCInvoice (VatHTCStatus not in R,C), giữ dòng `HTCInvoiceDate > ToDate OR NULL`.
        //     🔴 Hai bẫy của LEFT JOIN, port GIỮ NGUYÊN: (1) chi tiết sống nhưng header R/C ⇒ vh NULL ⇒ ngày NULL ⇒
        //     xe VẪN tính tồn; (2) một VIN có ≥2 dòng HĐ thoả ⇒ NHÂN BẢN dòng (trả `duplicatedVins`).
        //   · MyDays = DateDiff(CQStartDate, **GetDate()**) — tính tới HÔM NAY, KHÔNG phải ToDate.
        //   · AreaName = vùng TRỰC TIẾP của tỉnh đại lý (không leo AreaRootCode).
        //   · DutyCompletePercent (`mySql_GetData_DutyCompletePercent_DutyCompletedDate`, :23631) = (cọc 'F' không gắn
        //     bảo lãnh + bảo lãnh chi tiết A/F của header A/F) * 100 / UnitPriceActual. Mẫu số 0 ⇒ nguồn NỔ chia 0;
        //     port trả 0 + liệt kê `zeroUnitPriceVins`.
        //   · LEFT JOIN Car_DeliveryOrderDetail (CarId + DeliveryVIN, ConfirmStatus not in R,C) và Car_DeliveryOrder
        //     (status not in R,C) ⇒ nhiều lệnh sống ⇒ nhân dòng. StorageCode = CASE: DeliveryEndDate có & ConfirmStatus
        //     'F' ⇒ DealerCode của lệnh; DeliveryEndDate rỗng ⇒ StorageCodeCurrent; còn lại NULL.
        app.MapGet("/api/reports/pivot-instock-by-htcv-invoice", async (
            AppDbContext db, ITenantContext t, DateTime? toDate) =>
        {
            var today = DateTime.Today;
            var to = (toDate ?? today).Date;
            if (to > today)
                return Results.BadRequest(new { error = "Rpt_InvCarDocument_01_InvalidReportDate", toDate = to, sysDate = today });
            var toEnd = to.AddDays(1);   // so sánh khoảng ngày, không `==`

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.VIN != ""
                && c.StoreDate != null && c.StoreDate < toEnd).AsNoTracking().ToListAsync();
            var vins = cars.Select(c => c.VIN).Distinct().ToList();

            var invDtls = await db.VatHtcInvoiceDetails.Where(d => d.OrgId == t.OrgId && vins.Contains(d.VIN)
                && d.HTCStatusDetail != "R" && d.HTCStatusDetail != "C")
                .Select(d => new { d.VIN, d.HTCInvoiceCode }).ToListAsync();
            var invCodes = invDtls.Select(d => d.HTCInvoiceCode).Distinct().ToList();
            var invHdr = (await db.VatHtcInvoices.Where(h => h.OrgId == t.OrgId && invCodes.Contains(h.HTCInvoiceCode)
                && h.VatHTCStatus != "R" && h.VatHTCStatus != "C")
                .Select(h => new { h.HTCInvoiceCode, h.HTCInvoiceDate }).ToListAsync())
                .GroupBy(h => h.HTCInvoiceCode).ToDictionary(g => g.Key, g => g.ToList());
            var dtlByVin = invDtls.GroupBy(d => d.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            // Tái hiện #tbl_Filter: mỗi dòng join (cv × vhd × vh) thoả điều kiện ngày ⇒ 1 dòng.
            var filter = new List<CarVinMaster>();
            foreach (var c in cars)
            {
                if (!dtlByVin.TryGetValue(c.VIN, out var dl)) { filter.Add(c); continue; }   // không có HĐ sống
                foreach (var d in dl)
                {
                    if (!invHdr.TryGetValue(d.HTCInvoiceCode, out var hs)) { filter.Add(c); continue; } // header R/C ⇒ NULL
                    foreach (var h in hs)
                        if (h.HTCInvoiceDate == null || h.HTCInvoiceDate >= toEnd) filter.Add(c);
                }
            }

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var colors = (await db.MstCarColors.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => (s.ModelCode, s.ColorCode)).ToDictionary(g => g.Key, g => g.First());
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());
            var provinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.ProvinceCode).ToDictionary(g => g.Key, g => g.First());
            var areas = (await db.Areas.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(a => a.AreaCode).ToDictionary(g => g.Key, g => g.First());

            // DutyCompletePercent — #5800: dùng helper chung DutyCompletedInfoAsync (bản đầu #5798 lọc header bảo lãnh
            // như INNER + cộng dồn — SAI nguồn: header là LEFT JOIN, mỗi dòng bảo lãnh là một dòng dci). Đầu vào là
            // `filter` KHÔNG distinct, đúng như #tbl_Filter của nguồn.
            var carIds = filter.Where(c => !string.IsNullOrEmpty(c.CarId)).Select(c => c.CarId!).Distinct().ToList();
            var dci = await DutyCompletedInfoAsync(db, t.OrgId, filter);

            var doLines = await (from dc in db.DeliveryOrderCars
                                 join d in db.DeliveryOrders on dc.DoId equals d.Id
                                 where dc.OrgId == t.OrgId && dc.CarId != null && carIds.Contains(dc.CarId)
                                       && dc.ConfirmStatus != "R" && dc.ConfirmStatus != "C"
                                 select new { dc.CarId, dc.Vin, dc.DeliveryOutDate, dc.DeliveryEndDate, dc.ConfirmStatus,
                                              d.DealerCode, d.Status }).ToListAsync();
            var doByCar = doLines.GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.ToList());

            var rows = new List<object>();
            var zeroUnitPrice = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in filter)
            {
                var cid = c.CarId ?? "";
                specs.TryGetValue(c.ActualSpec ?? "", out var sp);
                colors.TryGetValue((c.ModelCode ?? "", c.ColorCode ?? ""), out var col);
                dealers.TryGetValue(c.DealerCode ?? "", out var dl);
                MstProvince? pv = null; Area? ar = null;
                if (dl?.ProvinceCode != null) provinces.TryGetValue(dl.ProvinceCode, out pv);
                if (pv?.AreaCode != null) areas.TryGetValue(pv.AreaCode, out ar);

                // left join dci on VIN + CarId (#5800) — không có dci ⇒ DutyCompletePercent NULL (nguồn không isnull).
                var pcts = (cid.Length > 0 && dci.TryGetValue(cid, out var dl0))
                    ? dl0.Where(x => string.Equals(x.VIN, c.VIN, StringComparison.OrdinalIgnoreCase))
                         .Select(x => { if (x.ZeroDiv) zeroUnitPrice.Add(c.VIN); return (decimal?)x.Pct; }).ToList()
                    : new List<decimal?>();
                if (pcts.Count == 0) pcts.Add(null);

                // cdod LEFT JOIN trên CarId + DeliveryVIN; header R/C ⇒ cột cdo NULL (dòng cdod vẫn giữ).
                var dls = (cid.Length > 0 && doByCar.TryGetValue(cid, out var ll))
                    ? ll.Where(x => string.Equals(x.Vin, c.VIN, StringComparison.OrdinalIgnoreCase)).ToList()
                    : null;
                var joins = dls == null || dls.Count == 0
                    ? new List<(DateTime? Out, DateTime? End, string? Cfm, string? DoDealer)> { (null, null, null, null) }
                    : dls.Select(x => (x.DeliveryOutDate, x.DeliveryEndDate, (string?)x.ConfirmStatus,
                                       x.Status == "R" || x.Status == "C" ? null : (string?)x.DealerCode)).ToList();
                foreach (var pct in pcts)
                foreach (var j in joins)
                {
                    string? storageCode = j.Item2 != null && j.Item3 == "F" ? j.Item4
                                        : j.Item2 == null ? c.StorageCodeCurrent : null;
                    rows.Add(new
                    {
                        c.ModelCode,
                        SpecDescription = sp?.SpecDesc,
                        c.VIN, c.ColorCode,
                        col?.ColorExtCode, col?.ColorIntCode,
                        VN_COLOR_NAME_COMBIND = col == null || col.ColorExtNameVN == null || col.ColorIntNameVN == null
                            ? null : col.ColorExtNameVN + "/" + col.ColorIntNameVN,   // NULL + '/' ⇒ NULL như SQL
                        c.LoaiThung,
                        MyDays = c.CQStartDate == null ? (int?)null : (today - c.CQStartDate.Value.Date).Days,
                        c.ProductionMonth,
                        ProductionYear = c.ProductionMonth == null ? null
                            : c.ProductionMonth.Substring(0, Math.Min(4, c.ProductionMonth.Length)),
                        c.CarId, c.StorageCodeCurrent, c.DealerCode,
                        DealerName = dl?.DealerName,
                        AreaName = ar?.AreaName,
                        DeliveryOutDate = j.Item1,
                        DutyCompletePercent = pct,
                        StorageCode = storageCode,
                        c.SOCode,
                        TOTAL = 1
                    });
                }
            }

            var duplicatedVins = filter.GroupBy(c => c.VIN).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            return Results.Ok(new
            {
                toDate = to, count = rows.Count, items = rows,
                duplicatedVins, zeroUnitPriceVins = zeroUnitPrice.ToList(),
                rbacNote = "myCommon_CheckHTCDirect bi COMMENT (20141031 mo cho dai ly xem); @strBUPatternOfUser bind nhung SQL khong dung => khong loc pham vi (#5798).",
                myDaysNote = "MyDays = DateDiff(CQStartDate, GetDate()) - tinh toi HOM NAY, khong phai ToDate (#5798)."
            });
        });


        // ===== #5800 BÁO CÁO PIVOT TÌNH TRẠNG ĐƠN HÀNG THEO HĐ HTCV — `Frm2019_RptPivot_OrdSalesDetail_ByHTCVInvoice` =====
        // Trace: menu `MDI_ID_REPORT_PIVOT_STATUSORD_BYINVOICEHTCV` (559, FrmMain.cs:807 SỐNG) → `ReportService.
        //   RptPivot_OrdSalesDetail_ByInvoiceHTCV(from,to,status,flagIsDealRetail)` → WS64 `WSHTC.asmx.cs:17979` →
        //   🔴 `_biz.RptPivot_OrdSalesDetail_ByInvoiceHTCV_New20190515` (BizHTC.Report.cs:24430) — bản tên đẹp (:24186,
        //   KHÔNG có cờ bán lẻ, KHÔNG có ONWAY/INSTOCK) là CHẾT, không port. Trước #5800 Mini KHÔNG có route.
        // Đối chiếu từng dòng bản LIVE:
        //   · Guard ToDate > hôm nay bị COMMENT ⇒ không chặn. ToDate rỗng ⇒ DateMax. RBAC CheckHTCDirect COMMENT.
        //   · #tbl_Filter (DISTINCT CarId,VIN): Car_Car CarCancelType='NONE' INNER Ord_SalesOrderDetail khớp BỐN cột
        //     SOCode+ModelCode+SpecCode+ColorCode, osod.ApprovedDate trong [From, To]; cờ HTCV '1' ⇒ có VAT_HTCInvoiceDetail
        //     sống (not R/C, KHÔNG xét header), '0' ⇒ không có; cờ bán lẻ (Flag.Yes='1'): '1' ⇒ có ddd FlagCurrent='1' với
        //     dd.DealerCodeBuyer NULL và dd.FlagInitDeal='0'; '0' ⇒ có ddd FlagCurrent='1' với dd.DealerCodeBuyer NOT NULL.
        //   · Trạng thái (#tbl_F1→#tbl_Info4): F1 = DISTINCT (CarId, cdo.DealerCode) của cdod A/F có DeliveryOutDate
        //     (`<= '2100-01-01'` loại NULL; điều kiện dlsdd.DeliveryDate luôn đúng). Info1 = F1 × MỌI DealDetail của xe
        //     (cdo.DealerCode của F1 KHÔNG dùng ⇒ xe có 2 lệnh 2 đại lý ⇒ Info1 nhân đôi). Info2: tự LEFT JOIN Info1 tìm
        //     vế BÁN (DealNo khác, Owner = Source của vế kia), INNER Mst_Dealer(Owner) FlagActive='1'. SELLINFUTURE khi
        //     không có vế bán/ngày giao NULL/>2100; StockIn='1' khi f.DeliveryDate có và <=2100. INSTOCK = FUTURE+Init'1'+
        //     StockIn'1'; ONWAY = FUTURE+Init'1'+StockIn'0'; BUYDEALER = FUTURE+Init'0'+StockIn'1'; còn lại UNKNOWN bị loại.
        //   · SELECT cuối = TÍCH DESCARTES các LEFT/INNER join không gom: Info4 × dci (join CHỈ CarId, VIN bị comment) ×
        //     osod (INNER 4 cột, KHÔNG lọc ngày lần 2) × pmgd A/F × HĐ HTCV detail 'F' (header 'F' LEFT) × ddd FlagCurrent='1'.
        //     Port giữ nguyên số dòng; `rowMultiplicity` trả số dòng/xe để thấy chỗ phình.
        //   · DutyCompletedAmount_AF = cọc 'A','F' (GuaranteeNo NULL) + GrtValue của dòng pmgd hiện tại.
        //   · Form post-process (FrmReport :297-317): DUTYCOMPLETED_PERCENT_AF = AF*100/UnitPriceActual (double) — NULL ⇒
        //     Convert.ToDouble(DBNull) NỔ cả form; 0 ⇒ Infinity. Port: null + `afPercentUnavailableCarIds`.
        //     HTCInvoiceDate/DealDate đổi sang tháng `yyyy-MM` (MONTH_YEAR_FORMAT) ⇒ trả thêm HTCInvoiceMonth/DealMonth.
        app.MapGet("/api/reports/pivot-ordsalesdetail-by-htcv-invoice", async (
            AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate,
            string? flagIsHTCVInvoice, string? flagIsDealRetail) =>
        {
            var from = fromDate?.Date ?? DateTime.MinValue;
            var toEnd = toDate == null ? DateTime.MaxValue : toDate.Value.Date.AddDays(1);
            var fHtcv = (flagIsHTCVInvoice ?? "").Trim();
            var fRetail = (flagIsDealRetail ?? "").Trim();
            var d2100 = new DateTime(2100, 1, 1); var d1900 = new DateTime(1900, 1, 1);

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.CarCancelType == "NONE"
                && c.CarId != null && c.CarId != "").AsNoTracking().ToListAsync();
            var soLines = await (from l in db.SalesOrderLines
                                 join o in db.SalesOrders on l.SalesOrderId equals o.Id
                                 where l.OrgId == t.OrgId && o.OrgId == t.OrgId
                                 select new { o.SoCode, l.ModelCode, l.SpecCode, l.ColorCode, l.ApprovedDate }).ToListAsync();
            var soByKey = soLines.GroupBy(l => (l.SoCode, l.ModelCode, l.SpecCode ?? "", l.ColorCode ?? ""))
                .ToDictionary(g => g.Key, g => g.ToList());
            List<DateTime?> SoDates(CarVinMaster c) =>
                c.SOCode != null && c.ModelCode != null && c.SpecCode != null && c.ColorCode != null
                && soByKey.TryGetValue((c.SOCode, c.ModelCode, c.SpecCode, c.ColorCode), out var ls)
                    ? ls.Select(x => x.ApprovedDate).ToList() : new List<DateTime?>();

            var vins = cars.Select(c => c.VIN).Distinct().ToList();
            var liveVhdVins = (await db.VatHtcInvoiceDetails.Where(d => d.OrgId == t.OrgId && vins.Contains(d.VIN)
                && d.HTCStatusDetail != "R" && d.HTCStatusDetail != "C").Select(d => d.VIN).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var deals = (await db.DealerDeals.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(d => d.Id);
            var carIdsAll = cars.Select(c => c.CarId!).Distinct().ToList();
            var dealDtlByCar = (await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId && carIdsAll.Contains(d.CarId))
                .AsNoTracking().ToListAsync()).GroupBy(d => d.CarId).ToDictionary(g => g.Key, g => g.ToList());
            List<DealerDealDetail> DealDtls(string cid) => dealDtlByCar.TryGetValue(cid, out var l) ? l : new();

            // #tbl_Filter (DISTINCT)
            var filter = cars.Where(c =>
            {
                if (!SoDates(c).Any(d => d != null && d >= from && d < toEnd)) return false;
                if (fHtcv == "1" && !liveVhdVins.Contains(c.VIN)) return false;
                if (fHtcv == "0" && liveVhdVins.Contains(c.VIN)) return false;
                var cur = DealDtls(c.CarId!).Where(x => x.FlagCurrent == "1")
                    .Select(x => deals.TryGetValue(x.DealId, out var d) ? d : null).Where(d => d != null).ToList();
                if (fRetail == "1" && !cur.Any(d => d!.DealerCodeBuyer == null && d.FlagInitDeal == "0")) return false;
                if (fRetail == "0" && !cur.Any(d => d!.DealerCodeBuyer != null)) return false;
                return true;
            }).GroupBy(c => (c.CarId, c.VIN)).Select(g => g.First()).ToList();
            var carIds = filter.Select(c => c.CarId!).Distinct().ToList();

            // #tbl_F1 → #tbl_Info4
            var f1 = (await (from dc in db.DeliveryOrderCars
                             join d in db.DeliveryOrders on dc.DoId equals d.Id
                             where dc.OrgId == t.OrgId && dc.CarId != null && carIds.Contains(dc.CarId)
                                   && (dc.ConfirmStatus == "A" || dc.ConfirmStatus == "F")
                                   && dc.DeliveryOutDate != null && dc.DeliveryOutDate <= d2100
                             select new { dc.CarId, d.DealerCode }).ToListAsync()).Distinct().ToList();
            var activeDealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1")
                .Select(d => d.DealerCode).ToListAsync()).ToHashSet();
            var statusByCar = new Dictionary<string, List<string>>();
            foreach (var grp in f1.GroupBy(x => x.CarId!))
            {
                var info1 = grp.SelectMany(_ => DealDtls(grp.Key)
                        .Where(x => deals.ContainsKey(x.DealId))
                        .Select(x => (Dtl: x, Deal: deals[x.DealId]))).ToList();
                var st = new List<string>();
                foreach (var f in info1)
                {
                    var owner = f.Deal.DealerCodeBuyer;
                    if (owner == null || !activeDealers.Contains(owner)) continue;
                    var sells = info1.Where(s => s.Deal.DealNo != f.Deal.DealNo && owner == s.Deal.DealerCode).ToList();
                    var sellDates = sells.Count == 0 ? new List<DateTime?> { null } : sells.Select(s => s.Dtl.DeliveryDate).ToList();
                    var stockIn = f.Dtl.DeliveryDate == null || f.Dtl.DeliveryDate > d2100 ? "0" : "1";
                    foreach (var sd in sellDates)
                    {
                        var sell = sd == null || sd > d2100 ? "FUTURE" : sd < d1900 ? "PAST" : "RANGE";
                        string my = sell == "FUTURE" && f.Deal.FlagInitDeal == "1" && stockIn == "1" ? "INSTOCK"
                                  : sell == "FUTURE" && f.Deal.FlagInitDeal == "1" && stockIn == "0" ? "ONWAY"
                                  : sell == "FUTURE" && f.Deal.FlagInitDeal == "0" && stockIn == "1" ? "BUYDEALER"
                                  : "UNKNOWN";
                        if (my != "UNKNOWN") st.Add(my);
                    }
                }
                if (st.Count > 0) statusByCar[grp.Key] = st;
            }

            var dci = await DutyCompletedInfoAsync(db, t.OrgId, filter);
            var depositAF = await CachingForPaymentTotalAsync(db, t.OrgId, carIds, new[] { "A", "F" }, true);
            var fVins = filter.Select(c => c.VIN).Distinct().ToList();
            var pmgdByVin = (await db.BankGuaranteeDtls.Where(g => g.OrgId == t.OrgId && fVins.Contains(g.VIN)
                    && (g.GuaranteeDetailStatus == "A" || g.GuaranteeDetailStatus == "F"))
                .Select(g => new { g.VIN, g.GrtValue }).ToListAsync())
                .GroupBy(g => g.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Select(x => (decimal?)x.GrtValue).ToList(), StringComparer.OrdinalIgnoreCase);
            var ivdF = await db.VatHtcInvoiceDetails.Where(d => d.OrgId == t.OrgId && fVins.Contains(d.VIN)
                && d.HTCStatusDetail == "F").Select(d => new { d.VIN, d.HTCInvoiceCode }).ToListAsync();
            var ivF = (await db.VatHtcInvoices.Where(h => h.OrgId == t.OrgId && h.VatHTCStatus == "F")
                .Select(h => new { h.HTCInvoiceCode, h.HTCInvoiceDate }).ToListAsync())
                .GroupBy(h => h.HTCInvoiceCode).ToDictionary(g => g.Key, g => g.Select(x => x.HTCInvoiceDate).ToList());
            var htcDatesByVin = ivdF.GroupBy(d => d.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key,
                g => g.SelectMany(d => ivF.TryGetValue(d.HTCInvoiceCode, out var ds) ? ds : new List<DateTime?> { null }).ToList(),
                StringComparer.OrdinalIgnoreCase);

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var colors = (await db.MstCarColors.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => (s.ModelCode, s.ColorCode)).ToDictionary(g => g.Key, g => g.First());
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());
            var provinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.ProvinceCode).ToDictionary(g => g.Key, g => g.First());
            var areas = (await db.Areas.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(a => a.AreaCode).ToDictionary(g => g.Key, g => g.First());

            var rows = new List<object>();
            var multiplicity = new Dictionary<string, int>();
            var afUnavailable = new HashSet<string>();
            var zeroDiv = new HashSet<string>();
            foreach (var c in filter)
            {
                var cid = c.CarId!;
                string? specDesc = (c.ActualSpec != null && specs.TryGetValue(c.ActualSpec, out var s1) ? s1.SpecDesc : null)
                                ?? (c.SpecCode != null && specs.TryGetValue(c.SpecCode, out var s2) ? s2.SpecDesc : null);
                colors.TryGetValue((c.ModelCode ?? "", c.ColorCode ?? ""), out var col);
                dealers.TryGetValue(c.DealerCode ?? "", out var dl);
                MstProvince? pv = null; Area? ar = null;
                if (dl?.ProvinceCode != null) provinces.TryGetValue(dl.ProvinceCode, out pv);
                if (pv?.AreaCode != null) areas.TryGetValue(pv.AreaCode, out ar);
                var depAF = depositAF.TryGetValue(cid, out var da) ? da.AmountTotal : 0m;

                var stList = statusByCar.TryGetValue(cid, out var sl) ? sl.Select(x => (string?)x).ToList() : new List<string?> { null };
                var dciList = dci.TryGetValue(cid, out var dlst)
                    ? dlst.Select(x => ((decimal Pct, decimal DepPct, decimal GrtPct, DateTime? Done, bool Zero)?)
                          (x.Pct, x.DepPct, x.GrtPct, x.DoneDate, x.ZeroDiv)).ToList()
                    : new List<(decimal Pct, decimal DepPct, decimal GrtPct, DateTime? Done, bool Zero)?> { null };
                var osodDates = SoDates(c);   // INNER — xe đã qua filter nên ≥1
                var pmgd = pmgdByVin.TryGetValue(c.VIN, out var pg) ? pg : new List<decimal?> { null };
                var htc = htcDatesByVin.TryGetValue(c.VIN, out var hd) ? hd : new List<DateTime?> { null };
                var dddCur = DealDtls(cid).Where(x => x.FlagCurrent == "1")
                    .Select(x => deals.TryGetValue(x.DealId, out var d) ? d : null).ToList();
                if (dddCur.Count == 0) dddCur.Add(null);

                int n = 0;
                foreach (var st in stList)
                foreach (var dc in dciList)
                foreach (var appr in osodDates)
                foreach (var gv in pmgd)
                foreach (var htcDate in htc)
                foreach (var dd in dddCur)
                {
                    n++;
                    if (dc?.Zero == true) zeroDiv.Add(cid);
                    var amountAF = depAF + (gv ?? 0m);
                    decimal? pctAF = null;
                    if (c.UnitPriceActual == null || c.UnitPriceActual == 0m) afUnavailable.Add(cid);
                    else pctAF = amountAF * 100m / c.UnitPriceActual.Value;
                    DateTime? dealDate = dd != null && dd.DealerCodeBuyer == null ? dd.DealDate : null;
                    rows.Add(new
                    {
                        CarId = cid, c.ModelCode,
                        SpecDescription = specDesc,
                        c.VIN, c.ColorCode,
                        car_ColorExtCode = col?.ColorExtCode, car_ColorIntCode = col?.ColorIntCode,
                        col?.ColorExtCode, col?.ColorIntCode,
                        VN_COLOR_NAME_COMBIND = col == null || col.ColorExtNameVN == null || col.ColorIntNameVN == null
                            ? null : col.ColorExtNameVN + "/" + col.ColorIntNameVN,
                        c.DealerCode,
                        DealerName = dl?.DealerName,
                        AreaName = ar?.AreaName,
                        ApprovedDate = appr,
                        Deposit_AmountTotalPercent = dc?.DepPct ?? 0m,
                        GuaranteeValuePercent = dc?.GrtPct ?? 0m,
                        DutyCompletePercent = dc?.Pct ?? 0m,
                        DutyCompletedDate = dc?.Done,
                        DutyCompletedAmount_AF = amountAF,
                        c.UnitPriceActual,
                        DUTYCOMPLETED_PERCENT_AF = pctAF,
                        DealDate = dealDate,
                        DealMonth = dealDate?.ToString("yyyy-MM"),
                        HTCInvoiceDate = htcDate,
                        HTCInvoiceMonth = htcDate?.ToString("yyyy-MM"),
                        ONWAY = st == "ONWAY" ? "1" : null,
                        INSTOCK = st == "INSTOCK" ? "1" : null,
                        TOTAL = 1
                    });
                }
                multiplicity[cid] = n;
            }

            return Results.Ok(new
            {
                count = rows.Count, items = rows,
                rowMultiplicity = multiplicity.Where(kv => kv.Value > 1).ToDictionary(kv => kv.Key, kv => kv.Value),
                afPercentUnavailableCarIds = afUnavailable.ToList(),
                zeroUnitPriceCarIds = zeroDiv.ToList(),
                liveFunctionNote = "WS64 dispatch toi _New20190515 (co co ban le + ONWAY/INSTOCK); ban ten dep RptPivot_OrdSalesDetail_ByInvoiceHTCV (:24186) CHET (#5800).",
                cartesianNote = "SELECT cuoi la tich Descartes Info4 x dci x osod x pmgd x HD HTCV 'F' x ddd FlagCurrent - nguon khong gom; port giu nguyen so dong (#5800).",
                preVinCarNote = "Mini CarVinMaster khoa theo VIN => xe Car_Car chua map VIN (cv NULL) khong mo hinh duoc; nguon van tra cac xe nay voi VIN NULL (#5800)."
            });
        });

        // ===== #5802 BÁO CÁO PIVOT HĐ HTCV THEO THÁNG — `Frm2019_RptPivot_VATHTCVInvoice_ByMonth` =====
        // Trace: menu `MDI_ID_REPORT_PIVOT_VATHTCVINVOICE_FORMONTH` (560, FrmMain.cs:805 SỐNG) → `ReportService.
        //   RptPivot_VATInvoice_ByMonth(from,to)` → WS64 → `_biz.RptPivot_VATInvoice_ByMonth` (2021.1.TCMotor
        //   `TERP.BizHTC/BizHTC.Report.cs:23699`, MỘT overload duy nhất, không có `_NewYYYYMMDD`). Trước #5802 Mini
        //   KHÔNG có route. Guard ToDate quá khứ + RBAC CheckHTCDirect đều bị COMMENT như các báo cáo HTCV khác.
        // Đối chiếu từng dòng:
        //   · 🔴 `strToDate` CHỈ build tham số, KHÔNG dùng trong bất kỳ WHERE nào (dòng lọc `<= @strToDate` bị
        //     comment) ⇒ `toDate` KHÔNG lọc gì cả, port vẫn nhận tham số nhưng ghi rõ bị bỏ qua.
        //   · #tbl_Filter: INNER JOIN VAT_HTCInvoiceDetail (CHỈ status 'F') + VAT_HTCInvoice + Car_Car (inner theo VIN,
        //     xe chưa map Car_Car ⇒ loại) với `HTCInvoiceDate >= FromDate`. KHÔNG distinct ⇒ VIN có ≥2 hoá đơn 'F' thoả
        //     ⇒ #tbl_Filter có ≥2 dòng cho VIN đó.
        //   · SELECT chính: với MỖI dòng #tbl_Filter, INNER JOIN LẠI *TOÀN BỘ* VAT_HTCInvoiceDetail theo VIN (status
        //     not in R,C — rộng hơn 'F' của bước lọc) rồi INNER JOIN VAT_HTCInvoice (status not in R,C) ⇒ NHÂN BẢN kép:
        //     1 VIN có k dòng 'F' làm #tbl_Filter × m dòng chi tiết sống (P/A/F) của VIN đó ⇒ k×m dòng ra báo cáo.
        //     Port giữ nguyên tích này, trả `rowMultiplicity` để thấy xe nào phình.
        //   · HTCInvoiceMonth = left(HTCInvoiceDate, 7) (chuỗi ISO) — port dùng `ToString("yyyy-MM")`.
        //   · dci (DutyCompletePercent/DutyCompletedDate) join theo VIN+CarId — dùng lại helper chung #5800.
        app.MapGet("/api/reports/pivot-vathtcvinvoice-by-month", async (
            AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate) =>
        {
            var from = fromDate?.Date ?? DateTime.MinValue;

            // #tbl_Filter: inner join vhd(status='F', HTCInvoiceDate>=from) + vh + Car_Car(inner theo VIN) — KHÔNG distinct.
            var vinsAll = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.CarId != null && c.CarId != "")
                .Select(c => c.VIN).Distinct().ToListAsync();
            var dtlF = await db.VatHtcInvoiceDetails.Where(d => d.OrgId == t.OrgId && d.HTCStatusDetail == "F"
                && vinsAll.Contains(d.VIN)).Select(d => new { d.VIN, d.HTCInvoiceCode }).ToListAsync();
            var hdrByCode = (await db.VatHtcInvoices.Where(h => h.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(h => h.HTCInvoiceCode).ToDictionary(g => g.Key, g => g.ToList());
            var filterVins = new List<string>();
            foreach (var d in dtlF)
                if (hdrByCode.TryGetValue(d.HTCInvoiceCode, out var hs))
                    foreach (var h in hs)
                        if (h.HTCInvoiceDate != null && h.HTCInvoiceDate >= from) filterVins.Add(d.VIN);

            var cars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.CarId != null && c.CarId != "")
                .AsNoTracking().ToListAsync()).GroupBy(c => c.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            // SELECT chính: mỗi dòng #tbl_Filter × TOÀN BỘ vhd(status not R/C) của VIN đó × vh(status not R/C).
            var dtlLive = await db.VatHtcInvoiceDetails.Where(d => d.OrgId == t.OrgId
                && d.HTCStatusDetail != "R" && d.HTCStatusDetail != "C").AsNoTracking().ToListAsync();
            var dtlLiveByVin = dtlLive.GroupBy(d => d.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            var hdrLive = (await db.VatHtcInvoices.Where(h => h.OrgId == t.OrgId
                && h.VatHTCStatus != "R" && h.VatHTCStatus != "C").AsNoTracking().ToListAsync())
                .GroupBy(h => h.HTCInvoiceCode).ToDictionary(g => g.Key, g => g.ToList());

            var carsForDci = filterVins.Where(cars.ContainsKey).Select(v => cars[v]).ToList();
            var dci = await DutyCompletedInfoAsync(db, t.OrgId, carsForDci);

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var colors = (await db.MstCarColors.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => (s.ModelCode, s.ColorCode)).ToDictionary(g => g.Key, g => g.First());
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());
            var provinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.ProvinceCode).ToDictionary(g => g.Key, g => g.First());
            var areas = (await db.Areas.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(a => a.AreaCode).ToDictionary(g => g.Key, g => g.First());

            var rows = new List<object>();
            var multiplicity = new Dictionary<string, int>();
            foreach (var vin in filterVins)
            {
                if (!cars.TryGetValue(vin, out var c)) continue;   // inner join Car_Car — không map ⇒ loại
                var dtls = dtlLiveByVin.TryGetValue(vin, out var dl) ? dl : new();
                int n = 0;
                foreach (var d in dtls)
                {
                    if (!hdrLive.TryGetValue(d.HTCInvoiceCode, out var hs)) continue;
                    foreach (var h in hs)
                    {
                        n++;
                        colors.TryGetValue((c.ModelCode ?? "", c.ColorCode ?? ""), out var col);
                        specs.TryGetValue(c.ActualSpec ?? "", out var sp);
                        dealers.TryGetValue(c.DealerCode ?? "", out var dl2);
                        MstProvince? pv = null; Area? ar = null;
                        if (dl2?.ProvinceCode != null) provinces.TryGetValue(dl2.ProvinceCode, out pv);
                        if (pv?.AreaCode != null) areas.TryGetValue(pv.AreaCode, out ar);
                        var dciRow = dci.TryGetValue(c.CarId!, out var dlst)
                            ? dlst.FirstOrDefault(x => string.Equals(x.VIN, vin, StringComparison.OrdinalIgnoreCase))
                            : default;

                        rows.Add(new
                        {
                            h.HTCInvoiceNo, VIN = vin, c.CarId, c.ModelCode,
                            SpecDescription = sp?.SpecDesc,
                            c.SOCode, c.ColorCode,
                            col?.ColorExtCode, col?.ColorIntCode,
                            VN_COLOR_NAME_COMBIND = col == null || col.ColorExtNameVN == null || col.ColorIntNameVN == null
                                ? null : col.ColorExtNameVN + "/" + col.ColorIntNameVN,
                            c.DealerCode,
                            DealerName = dl2?.DealerName,
                            AreaName = ar?.AreaName,
                            DutyCompletePercent = dciRow.VIN != null ? dciRow.Pct : (decimal?)null,
                            DutyCompletedDate = dciRow.VIN != null ? dciRow.DoneDate : null,
                            h.HTCInvoiceDate,
                            HTCInvoiceMonth = h.HTCInvoiceDate?.ToString("yyyy-MM"),
                            TOTAL = 1
                        });
                    }
                }
                if (n > 0) multiplicity[vin] = multiplicity.TryGetValue(vin, out var ex) ? ex + n : n;
            }

            return Results.Ok(new
            {
                count = rows.Count, items = rows,
                rowMultiplicity = multiplicity.Where(kv => kv.Value > 1).ToDictionary(kv => kv.Key, kv => kv.Value),
                toDateIgnoredNote = "strToDate chi build tham so, dieu kien '<= @strToDate' bi comment o nguon => KHONG loc gi (#5802).",
                doubleJoinNote = "Mot VIN co k dong HTCStatusDetail='F' lam #tbl_Filter, roi join lai TOAN BO chi tiet song (P/A/F) cua VIN do => k x m dong (#5802)."
            });
        });

        // ===== #5804 BÁO CÁO TỒN HỒ SƠ — `Frm_RptPivotTonHoSo` =====
        // Trace: menu `MDI_ID_REPORT_PIVOT_TONHOSO` (FrmMain.cs:1630 SỐNG) → `ReportService.ReportPivotTonHoSo
        //   (storeDate,reportDate)` → WS64 → `_biz.Rpt_InvCarDocument_01` (2021.1.TCMotor `TERP.BizHTC/
        //   BizHTC.Report.cs:23374`, MỘT overload duy nhất). Trước #5804 Mini KHÔNG có route. Guard ReportDate >
        //   hôm nay CÒN SỐNG (không bị comment, khác các báo cáo HTCV khác); RBAC CheckHTCDirect bị comment.
        //   `@strBUPatternOfUser` VÀ `@HTCDealerCode` đều BIND nhưng KHÔNG xuất hiện trong SQL ⇒ không lọc phạm vi.
        // Đối chiếu từng dòng:
        //   · 🔴 #tbl_Car_VIN_Filter so StoreDate bằng `Convert(nvarchar, x, 4)` — style 4 = **"dd.mm.yy"** (2 số
        //     năm) RỒI so sánh CHUỖI (`>=`). Đây là so sánh CHUỖI theo thứ tự ngày→tháng→năm-2-số, KHÔNG phải so
        //     sánh thời gian thật (vd "01.01.26" < "31.12.25" theo chuỗi dù 01/01/2026 muộn hơn 31/12/2025 thật).
        //     Port TÁI HIỆN ĐÚNG lỗi này (so chuỗi "dd.MM.yy" ordinal), không tự sửa — ghi `storeDateCompareIsBuggyNote`.
        //   · StatusMortageEnd in ('A','F') + (MortageEndDate is null OR ='') — SELECT DISTINCT VIN.
        //   · #tbl_Car_VIN_Summary tự JOIN Car_VIN với chính nó theo VIN (vô hại, không nhân dòng) chỉ để lấy
        //     QtyInvDate = DATEDIFF(day, DRFullDocDate, ReportDate); DRFullDocDate NULL ⇒ QtyInvDate NULL.
        //   · #tbl_Car_Car_DeliveryOutDate: Sto_DlvMinutes (port `TranspDlvConfirm`+`TranspDlvConfirmCar`) inner
        //     join Car_DeliveryOrderDetail (port `DeliveryOrder`+`DeliveryOrderCar`) qua RefOrdNo=DoNo và
        //     DeliveryVIN=VIN, ConfirmStatus not in R,C; lọc DlvStartDate not null, F/TDlvMnStatus not in R,C,
        //     TranspReqType='CARTRANSPORT'. KHÔNG distinct ⇒ VIN có ≥2 biên bản thoả ⇒ LEFT JOIN sau nhân dòng.
        //   · SELECT chính: Mst_CarSpec theo SpecCode VÀ theo ActualSpec, Mst_CarModel (port `CarModelStd`),
        //     Mst_CarColor (ModelCode+ColorCode) ĐỀU LÀ INNER ⇒ xe thiếu 1 trong 4 danh mục này BỊ RỚT KHỎI BÁO CÁO
        //     (không phải filter nghiệp vụ, là tai nạn danh mục thiếu) — port giữ INNER, trả `droppedNoCatalogMatch`.
        //     `left join Car_Car cc` có mặt trong nguồn nhưng KHÔNG cột nào của `cc` xuất hiện ở SELECT ⇒ JOIN CHẾT,
        //     port bỏ qua hẳn (không ảnh hưởng kết quả vì LEFT JOIN không lọc).
        //   · ProductionYear = Year(ProductionMonth)+'-01-01' — Mini lưu ProductionMonth dạng chuỗi, lấy 4 ký tự đầu.
        //   · QtyInvDate_Range: CASE 7 nhánh theo QtyInvDate (1-60/61-120/121-180/181-360/>360/else NULL).
        app.MapGet("/api/reports/pivot-tonhoso", async (
            AppDbContext db, ITenantContext t, DateTime? storeDate, DateTime? reportDate) =>
        {
            var today = DateTime.Today;
            var report = (reportDate ?? today).Date;
            var store = (storeDate ?? new DateTime(2016, 1, 1)).Date;     // mặc định form: dateStoreDate=2016-01-01
            if (report > today)
                return Results.BadRequest(new { error = "Rpt_InvCarDocument_01_InvalidReportDate", reportDate = report, sysDate = today });

            // 🔴 Tái hiện NGUYÊN VĂN so sánh chuỗi "dd.MM.yy" (style 4) của nguồn — KHÔNG phải so sánh thời gian thật.
            static string D4(DateTime d) => d.ToString("dd.MM.yy", System.Globalization.CultureInfo.InvariantCulture);
            var storeKey = D4(store);

            var filterVins = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId
                    && (c.StatusMortageEnd == "A" || c.StatusMortageEnd == "F")
                    && (c.MortageEndDate == null)
                    && c.StoreDate != null)
                .AsNoTracking().ToListAsync())
                .Where(c => string.CompareOrdinal(D4(c.StoreDate!.Value), storeKey) >= 0)
                .Select(c => c.VIN).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var cars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && filterVins.Contains(c.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(c => c.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode, c.ColorCode)).ToDictionary(g => g.Key, g => g.First());
            var loaiThungs = (await db.LoaiThungMsts.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(l => l.LoaiThung).ToDictionary(g => g.Key, g => g.First());

            // #tbl_Car_Car_DeliveryOutDate — không distinct, có thể nhiều dòng/VIN.
            var dlvCars = await (from sdm in db.TranspDlvConfirmCars
                                join hdr0 in db.TranspDlvConfirms on sdm.TranspDlvConfirmId equals hdr0.Id
                                where sdm.OrgId == t.OrgId && filterVins.Contains(sdm.VIN)
                                      && sdm.DlvStartDate != null
                                      && hdr0.FDlvMnStatus != "R" && hdr0.FDlvMnStatus != "C"
                                      && hdr0.TDlvMnStatus != "R" && hdr0.TDlvMnStatus != "C"
                                      && hdr0.TranspReqType == "CARTRANSPORT"
                                select new { sdm.VIN, hdr0.RefOrdNo }).ToListAsync();
            var doNos = dlvCars.Where(x => x.RefOrdNo != null).Select(x => x.RefOrdNo!).Distinct().ToList();
            var dos = (await db.DeliveryOrders.Where(d => d.OrgId == t.OrgId && doNos.Contains(d.DoNo)).AsNoTracking().ToListAsync())
                .ToDictionary(d => d.DoNo);
            var doIds = dos.Values.Select(d => d.Id).ToList();
            var doCars = await db.DeliveryOrderCars.Where(dc => dc.OrgId == t.OrgId && doIds.Contains(dc.DoId)
                    && dc.ConfirmStatus != "R" && dc.ConfirmStatus != "C")
                .AsNoTracking().ToListAsync();
            var doCarsByDoIdVin = doCars.ToLookup(dc => (dc.DoId, dc.Vin.ToUpperInvariant()));
            var deliveryOutByVin = new Dictionary<string, List<DateTime?>>(StringComparer.OrdinalIgnoreCase);
            foreach (var x in dlvCars)
            {
                if (x.RefOrdNo == null || !dos.TryGetValue(x.RefOrdNo, out var d)) continue;
                foreach (var dc in doCarsByDoIdVin[(d.Id, x.VIN.ToUpperInvariant())])
                {
                    if (!deliveryOutByVin.TryGetValue(x.VIN, out var lst)) deliveryOutByVin[x.VIN] = lst = new();
                    lst.Add(dc.DeliveryOutDate);
                }
            }

            var rows = new List<object>();
            var droppedNoCatalogMatch = new List<string>();
            foreach (var vin in filterVins)
            {
                var c = cars[vin];
                if (c.SpecCode == null || !specs.TryGetValue(c.SpecCode, out var mcs)) { droppedNoCatalogMatch.Add(vin); continue; }
                if (c.ActualSpec == null || !specs.TryGetValue(c.ActualSpec, out var mscActual)) { droppedNoCatalogMatch.Add(vin); continue; }
                if (c.ModelCode == null || !models.TryGetValue(c.ModelCode, out var mcm)) { droppedNoCatalogMatch.Add(vin); continue; }
                if (!colors.TryGetValue((c.ModelCode ?? "", c.ColorCode ?? ""), out var mcc)) { droppedNoCatalogMatch.Add(vin); continue; }
                LoaiThungMst? mlt = c.LoaiThung != null && loaiThungs.TryGetValue(c.LoaiThung, out var lt) ? lt : null;

                int? qtyInvDate = c.DRFullDocDate == null ? null : (int)(report - c.DRFullDocDate.Value.Date).TotalDays;
                string? range = qtyInvDate == null ? null
                    : qtyInvDate >= 0 && qtyInvDate <= 60 ? "1-60"
                    : qtyInvDate > 60 && qtyInvDate <= 120 ? "61-120"
                    : qtyInvDate > 120 && qtyInvDate <= 180 ? "121-180"
                    : qtyInvDate > 180 && qtyInvDate <= 360 ? "181-360"
                    : qtyInvDate > 360 ? "Trên 360" : null;
                string? prodYear = c.ProductionMonth != null && c.ProductionMonth.Length >= 4
                    ? c.ProductionMonth.Substring(0, 4) + "-01-01" : null;

                var deliveryOuts = deliveryOutByVin.TryGetValue(vin, out var dl) ? dl : new List<DateTime?> { null };
                foreach (var deliveryOut in deliveryOuts)
                {
                    rows.Add(new
                    {
                        VIN = vin, c.SpecCode, c.ActualSpec,
                        mcs_SpecDescription = mcs.SpecDesc,
                        msc_actual_SpecDescription = mscActual.SpecDesc,
                        c.ModelCode,
                        mcm_ModelName = mcm.ModelName,
                        c.ColorCode,
                        mcc.ColorExtName, mcc.ColorExtNameVN, mcc.ColorIntName, mcc.ColorIntNameVN,
                        QtyInvDate = qtyInvDate,
                        c.TypeCB, c.LoaiThung,
                        TenLoaiThung = mlt?.TenLoaiThung,
                        c.MortageBankCode,
                        ProductionYear = prodYear,
                        DeliveryOutDate = deliveryOut,
                        QtyInvDate_Range = range,
                        c.DocumentsStatus
                    });
                }
            }

            return Results.Ok(new
            {
                count = rows.Count, items = rows, droppedNoCatalogMatch,
                storeDateCompareIsBuggyNote = "Nguon so StoreDate bang Convert(nvarchar,x,4)='dd.mm.yy' roi so CHUOI " +
                    "(khong phai so ngay) - port tai hien dung loi nay (#5804).",
                innerJoinCatalogNote = "Mst_CarSpec(SpecCode) + Mst_CarSpec(ActualSpec) + Mst_CarModel + Mst_CarColor " +
                    "deu la INNER JOIN o nguon => xe thieu 1 trong 4 danh muc nay bi RUNG khoi bao cao, khong phai loc " +
                    "nghiep vu (#5804)."
            });
        });


        app.MapGet("/api/reports/car-vin-for-rd-invoice", async (
            AppDbContext db, ITenantContext t, string? vin, string? typeCRR, string? drDtlStatus, string? guaranteeType) =>
        {
            static HashSet<string> SplitCsv(string? s) => (s ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(x => x.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var typeCRRSet = SplitCsv(typeCRR);
            var drDtlStatusSet = SplitCsv(drDtlStatus);
            var guaranteeTypeSet = SplitCsv(guaranteeType);
            var vinFilter = (vin ?? "").Trim();
            // Nới MyCount: so khớp NGUYÊN VĂN case-sensitive trên chuỗi tham số thô, giống nguồn (#5806).
            var relaxMyCount = (typeCRR ?? "").Contains("Dealer") && (typeCRR ?? "").Contains("Special");

            var cars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId
                    && c.MortageBankCode == "HTC.HO" && c.RedeemDate != null && c.MortageEndDate == null
                    && c.DocumentsStatus == "A")
                .AsNoTracking().ToListAsync())
                .Where(c => vinFilter.Length == 0 || string.Equals(c.VIN, vinFilter, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var vins = cars.Select(c => c.VIN).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            // Loại VIN đã có đề nghị giao hồ sơ còn sống (RD_ReqInvoiceDtl not R/C).
            var liveReqVins = (await db.RedeemInvoiceRequestLines.Where(r => r.OrgId == t.OrgId && r.VIN != null
                    && vins.Contains(r.VIN) && r.RDReqIvDtlStatus != "R" && r.RDReqIvDtlStatus != "C")
                .Select(r => r.VIN!).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var docReqHdr = (await db.DocReqs.Where(d => d.OrgId == t.OrgId && d.Status != "R" && d.Status != "C")
                .AsNoTracking().ToListAsync()).ToDictionary(d => d.Id);
            var docReqCarsByVin = (await db.DocReqCars.Where(x => x.OrgId == t.OrgId && vins.Contains(x.Vin)
                    && x.DRDtlStatus != "R" && x.DRDtlStatus != "C")
                .AsNoTracking().ToListAsync()).GroupBy(x => x.Vin, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Where(x => docReqHdr.ContainsKey(x.DocReqId)).ToList(), StringComparer.OrdinalIgnoreCase);

            // #tbl_Car_VIN_Filter: phải có ≥1 dòng DRDtlStatus='A2' (riêng bước lọc này, KHÔNG dùng param).
            var filterVins = vins.Where(v => !liveReqVins.Contains(v)
                && docReqCarsByVin.TryGetValue(v, out var l) && l.Any(x => x.DRDtlStatus == "A2")).ToList();
            var carByVin = cars.GroupBy(c => c.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var carIds = filterVins.Select(v => carByVin[v].CarId).Where(x => !string.IsNullOrEmpty(x)).Select(x => x!).Distinct().ToList();

            var guaranteeByVin = (await (from gd in db.BankGuaranteeDtls
                                         where gd.OrgId == t.OrgId && filterVins.Contains(gd.VIN) && gd.GuaranteeDetailStatus != "R" && gd.GuaranteeDetailStatus != "C"
                                         join h0 in db.BankGuarantees on gd.GuaranteeId equals h0.Id into hj
                                         from h in hj.DefaultIfEmpty()
                                         select new { gd, h = (h != null && h.Status != "R" && h.Status != "C") ? h : null })
                .ToListAsync()).GroupBy(x => x.gd.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            var htcByVin = (await (from d in db.VatHtcInvoiceDetails
                                  where d.OrgId == t.OrgId && filterVins.Contains(d.VIN) && d.HTCStatusDetail != "R" && d.HTCStatusDetail != "C"
                                  join h0 in db.VatHtcInvoices on d.HTCInvoiceCode equals h0.HTCInvoiceCode into hj
                                  from h in hj.DefaultIfEmpty()
                                  select new { d, h = (h != null && h.VatHTCStatus != "R" && h.VatHTCStatus != "C") ? h : null })
                .AsNoTracking().ToListAsync()).GroupBy(x => x.d.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            var tcgByVin = (await (from d in db.VatTcgInvoiceDetails
                                  where d.OrgId == t.OrgId && filterVins.Contains(d.VIN) && d.TCGStatusDetail != "R" && d.TCGStatusDetail != "C"
                                  join h0 in db.VatTcgInvoices on d.TCGInvoiceCode equals h0.TCGInvoiceCode into hj
                                  from h in hj.DefaultIfEmpty()
                                  select new { d, h = (h != null && h.VatTCGStatus != "R" && h.VatTCGStatus != "C") ? h : null })
                .AsNoTracking().ToListAsync()).GroupBy(x => x.d.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            var contractByCar = (await db.DealerContractDetails.Where(x => x.OrgId == t.OrgId && carIds.Contains(x.CarId)
                    && x.ContractDetailStatus != "R" && x.ContractDetailStatus != "C")
                .AsNoTracking().ToListAsync()).GroupBy(x => x.CarId).ToDictionary(g => g.Key, g => g.ToList());

            var transpByCar = (await db.TransportMinutesCars.Where(x => x.OrgId == t.OrgId && x.CarId != null && carIds.Contains(x.CarId)
                    && x.DtlStatus != "R" && x.DtlStatus != "C")
                .AsNoTracking().ToListAsync()).GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.ToList());
            var transpHdr = (await db.TransportMinutes.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(x => x.Id);

            var pmpdGuaranteeSumByVin = (await (from pd in db.PmtPaymentDetails
                                               join p in db.PmtPayments on pd.PaymentNo equals p.PaymentNo
                                               where pd.OrgId == t.OrgId && p.OrgId == t.OrgId && p.PaymentStatus == "F"
                                                     && pd.CarId != null && carIds.Contains(pd.CarId) && pd.GuaranteeNo != null
                                               select new { pd.CarId, pd.Amount }).ToListAsync())
                .GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount ?? 0m));

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());

            var rows = new List<object>();
            var myCountByVin = new Dictionary<string, int>();
            var excludedByMyCountGuard = new List<object>();
            var today = DateTime.Today;

            foreach (var v in filterVins)
            {
                var c = carByVin[v];
                var cid = c.CarId ?? "";
                var docRows = docReqCarsByVin.TryGetValue(v, out var dl) ? dl : new();
                var grtRows = guaranteeByVin.TryGetValue(v, out var gl) ? gl : new();
                var htcRows = htcByVin.TryGetValue(v, out var hl) ? hl : new();
                var tcgRows = tcgByVin.TryGetValue(v, out var tl) ? tl : new();
                var contractRows = cid.Length > 0 && contractByCar.TryGetValue(cid, out var cl) ? cl : new();
                var transpRows = cid.Length > 0 && transpByCar.TryGetValue(cid, out var trl) ? trl : new();
                var pmpdGrtSum = cid.Length > 0 && pmpdGuaranteeSumByVin.TryGetValue(cid, out var ps) ? ps : 0m;

                var draft = new List<(DocReqCar dr, DocReq hdr, BankGuaranteeDtl? gr, BankGuarantee? grH,
                    VatHtcInvoiceDetail? hr, VatHtcInvoice? hrH, VatTcgInvoiceDetail? tr, VatTcgInvoice? trH,
                    DealerContractDetail? cr, TransportMinutesCar? pr)>();
                foreach (var dr in docRows)
                {
                    if (!docReqHdr.TryGetValue(dr.DocReqId, out var hdr)) continue;
                    foreach (var gr in OrNull(grtRows))
                    foreach (var hr in OrNull(htcRows))
                    foreach (var tr in OrNull(tcgRows))
                    foreach (var cr in OrNull(contractRows))
                    foreach (var pr in OrNull(transpRows))
                    {
                        draft.Add((dr, hdr,
                            gr?.gd, gr?.h,
                            hr?.d, hr?.h,
                            tr?.d, tr?.h,
                            cr, pr));
                    }
                }
                var myCount = draft.Count;
                myCountByVin[v] = myCount;
                var countOk = myCount == 1 || (relaxMyCount && (myCount == 1 || myCount == 2));

                foreach (var row in draft)
                {
                    string typeCRRVal = row.hdr.TypeCRR;
                    string drDtlStatusVal = row.dr.DRDtlStatus;
                    string? guaranteeTypeVal = row.grH?.GuaranteeType;
                    if (typeCRRSet.Count > 0 && !typeCRRSet.Contains(typeCRRVal)) continue;
                    if (drDtlStatusSet.Count > 0 && !drDtlStatusSet.Contains(drDtlStatusVal)) continue;
                    if (guaranteeTypeSet.Count > 0 && (guaranteeTypeVal == null || !guaranteeTypeSet.Contains(guaranteeTypeVal))) continue;
                    if (!countOk)
                    {
                        excludedByMyCountGuard.Add(new { VIN = v, myCount, typeCRRVal, drDtlStatusVal });
                        continue;
                    }
                    specs.TryGetValue(c.ActualSpec ?? "", out var mcs);
                    specs.TryGetValue(c.SpecCode ?? "", out var mcs2);
                    dealers.TryGetValue(row.hdr.DealerCode ?? "", out var md);
                    decimal? pmpdGuaranteeRemain = row.gr != null ? row.gr.GrtValue - pmpdGrtSum : (decimal?)null;
                    int? ngayConLai = row.gr?.DateExpired != null ? (int)(row.gr.DateExpired.Value.Date - today).TotalDays : (int?)null;
                    string? tmNo = row.pr != null && transpHdr.TryGetValue(row.pr.MinutesId, out var th) ? th.TransportMinutesNo : null;

                    rows.Add(new
                    {
                        c.VIN, c.PackingListNo, c.SpecCode, c.ActualSpec, c.ModelCode, c.ColorCode, c.EngineNo,
                        c.CQNo, c.CQStartDate, CQEndDate = c.CQEndDate,
                        c.CONo, c.CODate, CabinCONo = c.CabinCONo,
                        c.DeclarationNo, c.MortageBankCode,
                        InvoiceNoFactory = c.InvoiceNoFactory,
                        HTCInvoiceCode = row.hr?.HTCInvoiceCode, HTCInvoiceNo = row.hrH?.HTCInvoiceNo,
                        VHInvoiceIDCode = row.hrH?.InvoiceIDCode,
                        TCGInvoiceCode = row.tr?.TCGInvoiceCode, TCGInvoiceNo = row.trH?.TCGInvoiceNo,
                        VTInvoiceIDCode = row.trH?.InvoiceIDCode,
                        DealerContractNo = row.cr?.DealerContractNo,
                        CCDealerCode = c.DealerCode,
                        AC_SpecDescription = mcs?.SpecDesc, SpecDescription = mcs2?.SpecDesc,
                        PGGuaranteeNo = row.grH?.GuaranteeNo, PGBankCode = row.grH?.BankCode,
                        PGDDateExpired = row.gr?.DateExpired, PGDateOpen = row.grH?.DateOpen,
                        NumberOfDaysDeferredPayment = row.gr?.DeferredPaymentDays,
                        PGNgayConLai = ngayConLai,
                        PGBankCodeMonitor = row.grH?.BankCodeMonitor, PGGuaranteeType = guaranteeTypeVal,
                        CVDRFullDocDate = c.DRFullDocDate, CVDocumentsStatus = c.DocumentsStatus,
                        CDRLTypeCRR = typeCRRVal, CDRDDRListCode = row.hdr.DocReqNo, CDRDDRDtlStatus = drDtlStatusVal,
                        CTMDTransportMinutesNo = tmNo, CTMDTransportMinutesDtlStatus = row.pr?.DtlStatus,
                        CDRDDealerCode = row.dr.DealerCode ?? row.hdr.DealerCode,
                        CDRDDealerCode_approx = row.hdr.DealerCode,
                        c.CarId, c.DlrCtrNo, c.FlagDealerContractDMS40,
                        CDRDDealerName = md?.DealerName,
                        InvoiceSpecName = c.InvoiceSpecName,
                        vh_OS_HDDT_InvoiceCode = row.hrH?.OS_HDDT_InvoiceCode,
                        vt_OS_HDDT_InvoiceCode = row.trH?.OS_HDDT_InvoiceCode,
                        InvoiceFactorySearch = c.InvoiceFactorySearch,
                        c.SOCode, PMPDGuaranteeRemain = pmpdGuaranteeRemain
                    });
                }
            }

            return Results.Ok(new
            {
                count = rows.Count, items = rows,
                myCountByVin, excludedByMyCountGuard,
                myCountGuardNote = "MyCount dem TREN TICH DESCARTES ca sau nhanh LEFT/INNER JOIN (doc-req, bao lanh, " +
                    "HD HTCV, HD TCG, hop dong dai ly, bien ban giao xe), KHONG rieng doc-req; VIN du dieu kien van bi " +
                    "LOAI het neu mot nhanh khac (vd bao lanh) co 2 dong (#5806).",
                debtNote = "ĐÃ TRẢ NỢ: CQEndDate, CabinCONo, InvoiceNoFactory, InvoiceSpecName, InvoiceFactorySearch đã lấy trực tiếp từ CarVinMaster; CDRDDealerCode đã lấy từ DocReqCar (fallback DocReq header)."
            });
        }).RequireAuthorization();

        // ===== #5808 TÌM VIN ĐỂ TẠO ĐỀ NGHỊ THẾ CHẤP — `FrmCar_VIN_Get_ForReqMortgage` =====
        // Trace: mở từ `FrmNewRM_ReqMortgage` (menu sống FrmMain.cs:2783) → `SalesService.Car_VIN_Get_ForReqMortgage`
        //   (13 tham số lọc, build `strWhereClause` client-side qua `AddWhereClause`) → WS `Car_VIN_Get_ForReqMortgage`
        //   (KHÔNG phải `_WH`, đúng hàm client gọi) → `_biz.Car_VIN_Get_ForReqMortgage` → `…X` (2010.HTC `DataWH/
        //   Biz.HTC.WH.cs:179908`, SQL thật). Trước #5808 Mini KHÔNG có route.
        // 🔴🔴🔴 **BUG THẬT — 2 THAM SỐ LÀM NGUỒN VỠ SQL, KHÔNG PHẢI CHỈ VÔ HIỆU**: `strFt_WhereClause` được xác
        //   thực qua `BuildWhere` với allow-list CÓ `cdrd.`/`cdrl.` (hợp lệ, không phải injection) — NHƯNG mảnh WHERE
        //   đó bị chèn vào **`#tbl_Car_VIN_Filter_Draft1`**, truy vấn CHỈ JOIN `cv`/`cc`/`md`/`pgd`/`pg` — KHÔNG hề
        //   JOIN `Car_DocReqDtl cdrd` / `Car_DocReqList cdrl` (hai bảng đó chỉ xuất hiện Ở BƯỚC SAU, #tbl_Car_VIN_Final,
        //   để HIỂN THỊ, không phải để lọc). ⇒ Người dùng chọn lọc theo **Loại ĐNGT** (`typeCRR`) hoặc **Trạng thái
        //   ĐNGT** (`drDtlStatus`) ⇒ SQL Server báo lỗi **"invalid column name" / multi-part identifier không bind
        //   được** — MÀN SỐNG NHƯNG HAI Ô LỌC NÀY LUÔN LÀM NÓ VỠ. Port KHÔNG lặng lẽ bỏ qua hai tham số này (sẽ SAI
        //   1:1 vì nguồn không "bỏ qua", nguồn "vỡ") — trả `400` kèm mã lỗi rõ ràng khi được truyền.
        // 🔴 `strReqRMNo` ("1"=đã tạo thế chấp/"0"=chưa) được CHẤP NHẬN làm tham số nhưng nhánh áp dụng nó
        //   (`sbSql.Append(... Tbl_RM_ReqMortgageDtl...)`) bị COMMENT ở tầng client — KHÔNG BAO GIỜ thực sự lọc.
        //   Port vẫn nhận tham số cho đủ chữ ký nhưng bỏ qua, ghi rõ trong `deadParamsNote`.
        // 🔴 `pgd.GuaranteeDetailStatus = 'A'` CỨNG (không phải `in ('A','F')` như #5806/#5798) — chỉ bảo lãnh đang
        //   hiệu lực mới hiện `BankCodeMonitor`; bảo lãnh đã tất toán ('F') bị bỏ qua ở MÀN NÀY (khác hẳn các màn
        //   bảo lãnh khác đã port).
        // Điều kiện nền bắt buộc: `isnull(cv.MMSDocReqIdx,'') <> ''` (phải có STT nội bộ). Điều kiện đủ điều kiện
        //   TẠO THẾ CHẤP MỚI (3 CTE lồng nhau): VIN CHƯA TỪNG thế chấp (không có `RM_ReqMortgageDtl` sống) **HOẶC**
        //   đã thế chấp **VÀ ĐÃ ĐƯỢC GIẢI CHẤP** (có `RD_ReqRedeemDtl` duyệt 'A' + header 'A'); VIN thế chấp nhưng
        //   CHƯA giải chấp bị loại — logic vòng đời thế chấp/giải chấp, không phải lỗi.
        // ĐÃ TRẢ NỢ: `ReqRedeemDtl` đã có cột `ReqRMNo` và liên kết chính xác theo (`VIN`, `ReqRMNo`) của từng lần thế chấp (#5808). Trục phạm vi `md.BUCode like @strBUPatternOfUser`
        //   (RBAC) ĐANG SỐNG ở nguồn (không bị comment) — Mini chưa có claim BUPattern để enforce giống hệt, port
        //   KHÔNG tự bịt, chỉ ghi `dealerScopeNotEnforcedNote` (cùng khuôn #B46/#B47 — không tự vá RBAC).
        app.MapGet("/api/reports/car-vin-for-req-mortgage", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? engineNo, string? cqNo, string? coNo, string? orderNoMnfPlMMS,
            DateTime? mmsDocReqApprDTime, string? mmsDocReqNo, string? statusMortageEnd, string? mortageStartDate,
            string? typeCRR, string? bankCodeMonitor, string? reqRMNo, string? drDtlStatus, string? redeemDate) =>
        {
            if (!string.IsNullOrWhiteSpace(typeCRR) || !string.IsNullOrWhiteSpace(drDtlStatus))
                return Results.BadRequest(new
                {
                    error = "Car_VIN_Get_ForReqMortgage_TypeCRROrDRDtlStatusCrashesInSource",
                    note = "Nguon chen WHERE cdrd./cdrl. vao truy van KHONG join cdrd/cdrl (#tbl_Car_VIN_Filter_Draft1) " +
                           "=> SQL Server loi 'invalid column name' that su khi dung 2 bo loc nay, khong phai bi bo qua (#5808)."
                });

            var q = db.CarVinMasters.Where(c => c.OrgId == t.OrgId
                && c.MMSDocReqIdx != null && c.MMSDocReqIdx != "");
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(c => c.VIN == vin!.Trim());
            if (!string.IsNullOrWhiteSpace(engineNo)) q = q.Where(c => c.EngineNo == engineNo!.Trim());
            if (!string.IsNullOrWhiteSpace(cqNo)) q = q.Where(c => c.CQNo == cqNo!.Trim());
            if (!string.IsNullOrWhiteSpace(coNo)) q = q.Where(c => c.CONo == coNo!.Trim());
            if (!string.IsNullOrWhiteSpace(statusMortageEnd)) q = q.Where(c => c.StatusMortageEnd == statusMortageEnd!.Trim());
            if (mortageStartDate == "1") q = q.Where(c => c.MortageStartDate == null);
            else if (mortageStartDate == "0") q = q.Where(c => c.MortageStartDate != null);
            if (redeemDate == "1") q = q.Where(c => c.RedeemDate != null);
            else if (redeemDate == "0") q = q.Where(c => c.RedeemDate == null);
            if (mmsDocReqApprDTime.HasValue)
            {
                var d0 = mmsDocReqApprDTime.Value.Date; var d1 = d0.AddDays(1);
                q = q.Where(c => c.MMSDocReqApprDTime != null && c.MMSDocReqApprDTime >= d0 && c.MMSDocReqApprDTime < d1);
            }
            var cars = await q.AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(orderNoMnfPlMMS))
                cars = cars.Where(c => (c.OrderNoMnfPlMMS ?? "").Contains(orderNoMnfPlMMS!.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(mmsDocReqNo))
                cars = cars.Where(c => (c.MMSDocReqNo ?? "").Contains(mmsDocReqNo!.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

            var vins = cars.Select(c => c.VIN).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            // Bảo lãnh hiệu lực (CHỈ status 'A', đúng nguồn) — nối qua VIN thay CarId (xấp xỉ #5798/#5806).
            var grt = (await (from gd in db.BankGuaranteeDtls
                              where gd.OrgId == t.OrgId && vins.Contains(gd.VIN) && gd.GuaranteeDetailStatus == "A"
                              join h in db.BankGuarantees on gd.GuaranteeId equals h.Id
                              where h.OrgId == t.OrgId && h.Status == "A"
                              select new { gd.VIN, h.BankCodeMonitor }).ToListAsync())
                .GroupBy(x => x.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().BankCodeMonitor, StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(bankCodeMonitor))
                vins = vins.Where(v => grt.TryGetValue(v, out var bc) && bc == bankCodeMonitor!.Trim()).ToList();

            // Vòng đời thế chấp/giải chấp.
            var liveMortgageCars = await db.ReqMortgageCars.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN)
                    && x.RMDtlStatus != "R" && x.RMDtlStatus != "C")
                .AsNoTracking().ToListAsync();
            // ReqMortgageCar.ReqMortgageId la FK (long) toi ReqMortgage.Id, khong phai ReqRMNo string — noi dung theo Id.
            var mortgageHdrLive = (await db.ReqMortgages.Where(h => h.OrgId == t.OrgId && h.Status != "R" && h.Status != "C")
                .AsNoTracking().ToListAsync()).ToDictionary(h => h.Id);

            // Thu thập các (VIN, ReqRMNo) đang có thế chấp sống
            var activeMortgagePairs = new HashSet<(string VIN, string ReqRMNo)>();
            foreach (var x in liveMortgageCars)
                if (mortgageHdrLive.TryGetValue(x.ReqMortgageId, out var h))
                    activeMortgagePairs.Add((x.VIN.ToUpperInvariant(), h.ReqRMNo.ToUpperInvariant()));

            // Đã từng giải chấp duyệt CÓ KHÓA `ReqRMNo` (ĐÃ TRẢ NỢ redeemLinkApproxNote).
            var approvedRedeemRaw = await (from rd in db.ReqRedeemDtls
                                           where rd.OrgId == t.OrgId && vins.Contains(rd.VIN) && rd.DMReqDtlStatus == "A"
                                                 && rd.ReqRMNo != null
                                           join h in db.ReqRedeems on rd.ReqRedeemId equals h.Id
                                           where h.OrgId == t.OrgId && h.Status == "A"
                                           select new { rd.VIN, rd.ReqRMNo }).ToListAsync();
            var approvedRedeemPairs = approvedRedeemRaw
                .Select(x => (x.VIN!.ToUpperInvariant(), x.ReqRMNo!.ToUpperInvariant()))
                .ToHashSet();
            var approvedRedeemVinSet = approvedRedeemRaw
                .Select(x => x.VIN!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            // Một xe chỉ hợp lệ nếu MỌI thế chấp sống của nó ĐỀU đã được giải chấp (đã có duyệt).
            var eligibleVins = vins.Where(v =>
            {
                var activeForVin = activeMortgagePairs.Where(p => p.VIN == v.ToUpperInvariant()).ToList();
                return activeForVin.Count == 0 || activeForVin.All(p => approvedRedeemPairs.Contains(p));
            }).ToList();

            var docReqCarsByVin = (await db.DocReqCars.Where(x => x.OrgId == t.OrgId && eligibleVins.Contains(x.Vin))
                .AsNoTracking().ToListAsync()).GroupBy(x => x.Vin, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            var docReqHdrAll = (await db.DocReqs.Where(h => h.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(h => h.Id);

            var ctTkhqCodes = (await db.CtTkhqs.Where(x => x.OrgId == t.OrgId).Select(x => x.DeclarationNo).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var rows = new List<object>();
            foreach (var c in cars.Where(c => eligibleVins.Contains(c.VIN)))
            {
                // #tblCar_DocReqDtl: MAX(DRListCode) theo VIN, KHONG loc trang thai — lay ban ghi moi nhat de HIEN THI.
                DocReqCar? latest = null; DocReq? latestHdr = null;
                if (docReqCarsByVin.TryGetValue(c.VIN, out var drl))
                    foreach (var dr in drl)
                        if (docReqHdrAll.TryGetValue(dr.DocReqId, out var hdr)
                            && (latestHdr == null || string.CompareOrdinal(hdr.DocReqNo, latestHdr.DocReqNo) > 0))
                        { latest = dr; latestHdr = hdr; }

                rows.Add(new
                {
                    c.VIN, c.MMSDocReqIdx, c.ModelCode, c.EngineNo, c.CQNo, c.CONo,
                    DeclarationNo = ctTkhqCodes.Contains(c.DeclarationNo ?? "") ? c.DeclarationNo : null,
                    c.CODate, c.MortageBankCode, c.StatusMortageEnd,
                    DRDtlStatus = latest?.DRDtlStatus,
                    c.OrderNoMnfPlMMS, c.MMSDocReqNo, c.MMSDocReqApprDTime,
                    TypeCRR = latestHdr?.TypeCRR,
                    BankCodeMonitor = grt.TryGetValue(c.VIN, out var bcm) ? bcm : null,
                    FlagReqDM = approvedRedeemVinSet.Contains(c.VIN) ? "1" : "0",
                    FlagReqRM = liveMortgageCars.Any(x => string.Equals(x.VIN, c.VIN, StringComparison.OrdinalIgnoreCase)
                                && x.RMDtlStatus == "F" && mortgageHdrLive.TryGetValue(x.ReqMortgageId, out var h2) && h2.Status == "F") ? "1" : "0",
                });
            }

            return Results.Ok(new
            {
                count = rows.Count, items = rows,
                crashingFiltersNote = "typeCRR/drDtlStatus lam nguon vo SQL that (cdrd/cdrl khong duoc join o buoc loc) => 400, khong phai bo qua (#5808).",
                deadParamsNote = "reqRMNo CHAP NHAN nhung nhanh ap dung bi COMMENT o client - KHONG BAO GIO loc that (#5808).",
                redeemLinkApproxNote = "ĐÃ TRẢ NỢ: ReqRedeemDtl đã có cột ReqRMNo và liên kết chính xác theo (VIN, ReqRMNo) của từng lần thế chấp (#5808).",
                guaranteeStatusNote = "pgd.GuaranteeDetailStatus CUNG 'A' (khong phai in('A','F') nhu cac man bao lanh khac) - bao lanh da tat toan KHONG hien BankCodeMonitor o man nay (#5808).",
                dealerScopeNotEnforcedNote = "md.BUCode like @strBUPatternOfUser dang SONG o nguon (khong bi comment) - Mini chua co claim BUPattern de enforce giong het, KHONG tu bit RBAC, cung khuon #B46/#B47 (#5808)."
            });
        }).RequireAuthorization();

        // ===== #5810 TÌM VIN ĐỂ TẠO ĐỀ NGHỊ GIẢI CHẤP — `FrmCar_VIN_Get_ForReqRedeem` =====
        // Trace: mở từ `FrmNewRedeem` (menu sống FrmMain.cs:1973) → `SalesService.Car_VIN_Get_ForReqRedeem`
        //   (14 tham số, build WHERE client-side) → WS `Car_VIN_Get_ForReqRedeem` (KHÔNG `_WH`) → biz `…X`
        //   (2010.HTC `DataWH/Biz.HTC.WH.cs:180538`). Trước #5810 Mini KHÔNG có route. Khác #5808: ở MÀN NÀY
        //   `cdrd`/`cdrl` CÓ được join trong `#tbl_Car_VIN_Filter_Draft1` ⇒ lọc `typeCRR`/`drDtlStatus` ở đây
        //   KHÔNG vỡ SQL (port implement bình thường, không trả 400 như #5808).
        // 🔴🔴 **BUG THẬT — THAM SỐ `mortageEndDate` TỰ VÔ HIỆU HOÁ CHÍNH NÓ**: client thêm filter CHÍNH XÁC GIÁ
        //   TRỊ (`cv.MortageEndDate = '1'` hoặc `'0'`) RỒI CÒN thêm MỘT filter khác phái sinh từ CÙNG giá trị đó
        //   (`"1"→isnull`, `"0"→isnotnull`) — hai mảnh AND lại thành `MortageEndDate = '1' and MortageEndDate
        //   isnull`, một điều kiện KHÔNG BAO GIỜ đúng (cột không thể vừa bằng chuỗi '1' vừa NULL). ⇒ chọn "Có"
        //   hoặc "Không" ở ô này LUÔN trả 0 dòng, bất kể dữ liệu — chỉ để trống mới hoạt động. Port TÁI HIỆN ĐÚNG
        //   (không tự sửa): `mortageEndDate ∈ {"0","1"}` ⇒ trả rỗng ngay, ghi `mortageEndDateAlwaysEmptyNote`.
        // 🔴 `dateExpired`: quy ước NGƯỢC với đa số màn khác trong CHÍNH hệ thống này — `"0"` nghĩa **CÓ** hạn
        //   (isnotnull), `"1"` nghĩa **KHÔNG CÓ** hạn (isnull) — đảo ngược quy ước "1=có" quen thấy (#5806/#5808).
        //   Port giữ đúng quy ước lạ này của màn này, không chuẩn hoá theo màn khác.
        // 🔴 `left join Car_DocReqDtl cdrd` RỒI `inner join Car_DocReqList cdrl on cdrd.DRListCode=cdrl.DRListCode`
        //   — LEFT bị INNER "ăn mất": VIN không có đề nghị giao tờ (`cdrd` NULL) thì `cdrd.DRListCode` NULL,
        //   NULL=NULL không bao giờ đúng ⇒ INNER loại hẳn ⇒ **chỉ xe ĐÃ CÓ ≥1 ĐNGT mới lọt qua bước lọc**, dù viết
        //   như LEFT JOIN (cùng khuôn "LEFT thành INNER" đã gặp ở #5800 DLS_Deal). Port giữ đúng (inner thật).
        // Điều kiện nền: `inner join RM_ReqMortgageDtl rmrmd on VIN and RMDtlStatus='A'` — CHỈ xe ĐANG thế chấp
        //   hiệu lực ('A', không phải "not in R,C") mới là xe để xin GIẢI chấp — đúng vòng đời ngược với #5808.
        // `TypeDMReq` (cột hiển thị, KHÔNG lọc): phân loại theo SỐ dòng ĐNGT đã duyệt khớp 1 trong 2 khuôn
        //   (NORMAL+A2 hoặc DEALER/SPECIAL+A1) của VIN: đúng 1 dòng ⇒ 'GUARANTEE' (NORMAL/A2) hoặc 'DIRECT'
        //   (DEALER|SPECIAL/A1); đúng 2 dòng VÀ là tổ hợp (NORMAL/A2)+(SPECIAL/A1) ⇒ 'DIRECT'; mọi tổ hợp khác
        //   (0, ≥3 dòng, hoặc 2 dòng không đúng tổ hợp) ⇒ NULL — port giữ đúng, KHÔNG suy diễn thêm nhánh.
        app.MapGet("/api/reports/car-vin-for-req-redeem", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? engineNo, string? cqNo, string? coNo, string? mortageBankCode, string? dealerCode,
            string? guaranteeNo, string? transportMinutesNo, string? dateExpired, string? transportMinutesStatus,
            string? documentsStatus, string? mortageEndDate, string? typeCRR, string? bankCodeMonitor) =>
        {
            if (mortageEndDate == "0" || mortageEndDate == "1")
                return Results.Ok(new
                {
                    count = 0, items = Array.Empty<object>(),
                    mortageEndDateAlwaysEmptyNote = "Nguon tu AND hai dieu kien mau thuan (gia tri chinh xac '0'/'1' VA " +
                        "isnull/isnotnull phai sinh tu CUNG gia tri) => LUON tra 0 dong khi chon '0' hoac '1' o o nay, " +
                        "bat ke du lieu. Port tai hien dung, khong tu sua (#5810)."
                });

            var typeCRRSet = (typeCRR ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(x => x.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var tmStatusSet = (transportMinutesStatus ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(x => x.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);

            // Điều kiện nền: CHỈ xe đang thế chấp hiệu lực (RMDtlStatus='A' đúng — không phải not-in-R,C).
            var liveMortgage = await db.ReqMortgageCars.Where(x => x.OrgId == t.OrgId && x.RMDtlStatus == "A").AsNoTracking().ToListAsync();
            var vinsWithMortgage = liveMortgage.Select(x => x.VIN).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var q = db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.CarId != null && vinsWithMortgage.Contains(c.VIN));
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(c => c.VIN == vin!.Trim());
            if (!string.IsNullOrWhiteSpace(engineNo)) q = q.Where(c => c.EngineNo == engineNo!.Trim());
            if (!string.IsNullOrWhiteSpace(cqNo)) q = q.Where(c => c.CQNo == cqNo!.Trim());
            if (!string.IsNullOrWhiteSpace(coNo)) q = q.Where(c => c.CONo == coNo!.Trim());
            if (!string.IsNullOrWhiteSpace(mortageBankCode)) q = q.Where(c => c.MortageBankCode == mortageBankCode!.Trim());
            if (!string.IsNullOrWhiteSpace(documentsStatus)) q = q.Where(c => c.DocumentsStatus == documentsStatus!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(c => c.DealerCode == dealerCode!.Trim());
            var cars = await q.AsNoTracking().ToListAsync();

            // left join cdrd rồi inner join cdrl => thực chất là INNER: chỉ xe có ≥1 ĐNGT mới qua được.
            var vins0 = cars.Select(c => c.VIN).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var docReqCarsByVin = (await db.DocReqCars.Where(x => x.OrgId == t.OrgId && vins0.Contains(x.Vin)).AsNoTracking().ToListAsync())
                .GroupBy(x => x.Vin, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            var docReqHdrAll = (await db.DocReqs.Where(h => h.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(h => h.Id);
            cars = cars.Where(c => docReqCarsByVin.ContainsKey(c.VIN)).ToList();

            // Bảo lãnh hiệu lực (CHỈ status 'A', đúng nguồn) — nối qua CarId (Mini CarVinMaster có CarId thật).
            var carIds = cars.Select(c => c.CarId!).Distinct().ToList();
            var grt = (await (from gd in db.BankGuaranteeDtls
                              where gd.OrgId == t.OrgId && gd.GuaranteeDetailStatus == "A"
                              join h in db.BankGuarantees on gd.GuaranteeId equals h.Id
                              where h.OrgId == t.OrgId && h.Status == "A"
                              select new { gd, h }).ToListAsync());
            // Pmt_GuaranteeDetail.CarId — Mini chưa có CarId tren BankGuaranteeDtl (chỉ VIN) — xấp xỉ qua VIN.
            var grtByVin = grt.GroupBy(x => x.gd.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(guaranteeNo))
                cars = cars.Where(c => grtByVin.TryGetValue(c.VIN, out var gv) && gv.h.GuaranteeNo == guaranteeNo!.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(bankCodeMonitor))
                cars = cars.Where(c => grtByVin.TryGetValue(c.VIN, out var gv) && gv.h.BankCodeMonitor == bankCodeMonitor!.Trim()).ToList();
            if (dateExpired == "0") cars = cars.Where(c => grtByVin.TryGetValue(c.VIN, out var gv) && gv.gd.DateExpired != null).ToList();
            else if (dateExpired == "1") cars = cars.Where(c => !grtByVin.TryGetValue(c.VIN, out var gv) || gv.gd.DateExpired == null).ToList();

            // Biên bản giao xe.
            var transp = (await db.TransportMinutesCars.Where(x => x.OrgId == t.OrgId && x.CarId != null && carIds.Contains(x.CarId))
                .AsNoTracking().ToListAsync());
            var transpHdr = (await db.TransportMinutes.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(x => x.Id);
            var transpByCarId = transp.GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.Select(x =>
                transpHdr.TryGetValue(x.MinutesId, out var h) ? h : null).Where(h => h != null).Select(h => h!).ToList());
            if (!string.IsNullOrWhiteSpace(transportMinutesNo))
                cars = cars.Where(c => transpByCarId.TryGetValue(c.CarId!, out var tl) && tl.Any(h => h.TransportMinutesNo == transportMinutesNo!.Trim())).ToList();
            if (tmStatusSet.Count > 0)
                cars = cars.Where(c => transpByCarId.TryGetValue(c.CarId!, out var tl) && tl.Any(h => tmStatusSet.Contains(h.Status))).ToList();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());
            var today = DateTime.Today;

            var rows = new List<object>();
            foreach (var c in cars)
            {
                var docRows = docReqCarsByVin[c.VIN];
                // #tbl_Car_DocReqDtl_Filter: chỉ các dòng khớp 2 khuôn (NORMAL,A2) hoặc (DEALER|SPECIAL,A1).
                var qualifying = docRows.Where(dr => docReqHdrAll.TryGetValue(dr.DocReqId, out var h) && h != null
                        && ((dr.DRDtlStatus == "A2" && h.TypeCRR == "NORMAL")
                            || (dr.DRDtlStatus == "A1" && (h.TypeCRR == "DEALER" || h.TypeCRR == "SPECIAL"))))
                    .Select(dr => (dr.DRDtlStatus, TypeCRR: docReqHdrAll[dr.DocReqId].TypeCRR)).ToList();
                string? typeDMReq = null;
                if (qualifying.Count == 1)
                {
                    var one = qualifying[0];
                    typeDMReq = one.TypeCRR == "NORMAL" ? "GUARANTEE" : "DIRECT";
                }
                else if (qualifying.Count == 2)
                {
                    if (qualifying.Any(x => x.TypeCRR == "NORMAL" && x.DRDtlStatus == "A2")
                        && qualifying.Any(x => x.TypeCRR == "SPECIAL" && x.DRDtlStatus == "A1"))
                        typeDMReq = "DIRECT";
                }
                if (typeCRRSet.Count > 0 && !docRows.Any(dr => docReqHdrAll.TryGetValue(dr.DocReqId, out var h) && h != null
                        && typeCRRSet.Contains(h.TypeCRR))) continue;
                // Dong hien thi dung ban ghi doc-req dau tien lam DRDtlStatus/TypeCRR/DRListStatus (nguon: left join
                // don, mot dong cdrd/cdrl bat ky — khong co ORDER BY dut diem, lay ban dau tien).
                var first = docRows.FirstOrDefault(dr => docReqHdrAll.ContainsKey(dr.DocReqId));
                var firstHdr = first != null ? docReqHdrAll[first.DocReqId] : null;
                specs.TryGetValue(c.SpecCode ?? "", out var mcs);
                dealers.TryGetValue(c.DealerCode ?? "", out var md);
                grtByVin.TryGetValue(c.VIN, out var gv2);
                var reqRMNo = liveMortgage.FirstOrDefault(x => string.Equals(x.VIN, c.VIN, StringComparison.OrdinalIgnoreCase))?.ReqMortgageId;
                transpByCarId.TryGetValue(c.CarId!, out var tmList);
                var tm0 = tmList?.FirstOrDefault();
                int qtyGrtDateRemain = gv2 != null && gv2.gd.DateExpired != null
                    ? Math.Max(0, (int)(today - gv2.gd.DateExpired.Value.Date).TotalDays) : 0;

                rows.Add(new
                {
                    c.VIN, c.SpecCode, SpecDescription = mcs?.SpecDesc, c.ModelCode, c.EngineNo, c.CQNo, c.CONo,
                    c.DeclarationNo, c.MortageBankCode, c.CarId, c.DealerCode,
                    DealerName = md?.DealerName,
                    DRDtlStatus = first?.DRDtlStatus,
                    GuaranteeNo = gv2?.h.GuaranteeNo, BankCode = gv2?.h.BankCode,
                    QtyGrtDateRemain = qtyGrtDateRemain,
                    BankCodeMonitor = gv2?.h.BankCodeMonitor,
                    c.DRFullDocDate, c.DocumentsStatus,
                    TypeCRR = firstHdr?.TypeCRR, DRListStatus = firstHdr?.Status,
                    TransportMinutesNo = tm0?.TransportMinutesNo, TransportMinutesStatus = tm0?.Status,
                    c.OrderNoMnfPlMMS,
                    ReqRMNo = reqRMNo,
                    TypeDMReq = typeDMReq
                });
            }

            return Results.Ok(new
            {
                count = rows.Count, items = rows,
                leftBecomesInnerNote = "left join Car_DocReqDtl roi inner join Car_DocReqList theo DRListCode cua " +
                    "cdrd => NULL=NULL khong bao gio dung => thuc chat la INNER: chi xe da co DNGT moi qua duoc " +
                    "(#5810).",
                dateExpiredReversedConventionNote = "dateExpired man nay: '0'=CO han (isnotnull), '1'=KHONG co han " +
                    "(isnull) - NGUOC voi quy uoc '1=co' thay o cac man khac cung he thong (#5806/#5808) (#5810).",
                baseMortgageGateNote = "Dieu kien nen la RMDtlStatus='A' DUNG (khong phai not-in-R,C) - chi xe DANG " +
                    "the chap hieu luc moi la xe de xin GIAI chap, dung vong doi nguoc #5808 (#5810)."
            });
        }).RequireAuthorization();

        // ===== #5812 TÌM KHÁCH HÀNG+XE (PHẠM VI ĐẠI LÝ) — `FrmCustomerSearch` =====
        // Trace: dùng chung bởi nhiều màn (`FrmCustomerGroupCreate/Modify`, `FrmInsuranceCreate/Modify`,
        //   `FrmQuotationApp`, `FrmPartQuotation`, `FrmStockOutOrderCreate` — tất cả LIVE) → `MstCustomerService.
        //   SerCustomerCarGetPaging` → WS `Ser_CustomerCar_GetDL` → biz **`Ser_CustomerCar_GetDL20220626`**
        //   (2021.1.TCMotor `DMSCarSv/V20.2023.Release.V2/TERP.BizCarSv/BizCarSv.Customer.cs:1387`, chạy trên
        //   `_dbDealer` — khác #226 `Ser_CustomerCar_GetAllDL` chạy DB trung tâm). Trước #5812 Mini KHÔNG có route;
        //   #226 (`/api/servicecustomers/cars-search`) là HÀM KHÁC, không dùng lại được (luật C0-²²²: hai màn cùng
        //   cụm lọc khác nhau không suy từ cái đã port).
        // Đối chiếu từng dòng `Ser_CustomerCar_GetX` (BizCarSv.Customer.cs:1517):
        //   · Lọc điện thoại là **OR**, không phải AND hai cột: `(Tel LIKE @p) OR (Mobile LIKE @p)` — khớp MỘT
        //     trong hai cột là đủ, khác đa số màn khác (thường AND các điều kiện độc lập).
        //   · `ins.DealerCode = @dealerCode OR ins.DealerCode IS NULL` CHỈ bật khi có `dealerCode` — bảo hiểm của
        //     đại lý khác hoặc chưa gắn đại lý đều lọt qua.
        // 🔴🔴 **BẪY THẬT — HAI MAX ĐỘC LẬP PHẢI TRÙNG VÀO CÙNG MỘT DÒNG**: `#tbl_lhis` tính `MAX(CheckInDate)` và
        //   `MAX(FinishedDate)` TÁCH RIÊNG (group by CusID,DealerCode) — hai mốc có thể thuộc **hai phiếu sửa chữa
        //   khác nhau** (phiếu vào sau nhưng xong trước, hoặc ngược lại). `#tbl_ro_tmp` sau đó lọc phiếu khớp **ĐỒNG
        //   THỜI CẢ HAI** mốc (`ro.CheckInDate=MaxCheckInDate AND ro.FinishedDate=MaxFinishedDate`) — nếu không có
        //   phiếu nào thoả cả hai cùng lúc, "lần sửa gần nhất" (`LastCheckInDate`/`LastCusRequest`/`Km`) RỚT THÀNH
        //   NULL dù khách hàng có hàng chục phiếu đã hoàn tất. Port TÁI HIỆN ĐÚNG lỗi hai-max-độc-lập này.
        //   `CheckInCount`/`FirstCheckInDate` lại tính trên **MỌI** phiếu (không lọc `Status='FNS'`) — khác hẳn
        //   phạm vi của "lần gần nhất" (chỉ tính phiếu đã hoàn tất) — hai mẫu số khác nhau trong cùng một dòng.
        //   · Sắp xếp CUỐI theo `CheckInDate` (lần sửa gần nhất, có thể NULL) GIẢM DẦN — KHÁC thứ tự `CusName` dùng
        //     để phân trang/đánh `MyIdxSeq` ở bước lọc đầu; hai bước ORDER BY khác nhau trong cùng một truy vấn.
        app.MapGet("/api/servicecustomers/cars-search-dealer", async (
            AppDbContext db, ITenantContext t,
            string? cusId, string? dealerCode, string? cusName, string? address, string? phone,
            string? plateNo, string? frameNo, string? engineNo, string? tradeMarkCode, string? modelCode,
            int pageSize = 20, int currentPage = 1) =>
        {
            if (pageSize <= 0) pageSize = 20;
            if (currentPage <= 0) currentPage = 1;

            var qy = from c in db.ServiceCustomers.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                     join car0 in db.ServiceCars.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1") on c.CusCode equals car0.CusID into gj
                     from car in gj.DefaultIfEmpty()
                     select new { c, car };

            if (!string.IsNullOrWhiteSpace(cusId)) qy = qy.Where(x => x.c.CusCode == cusId!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.c.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(cusName)) qy = qy.Where(x => x.c.CusName.ToLower().Contains(cusName!.Trim().ToLower()));
            if (!string.IsNullOrWhiteSpace(address)) qy = qy.Where(x => x.c.Address != null && x.c.Address.ToLower().Contains(address!.Trim().ToLower()));
            // 🔴 OR hai cột, không AND — khớp Tel HOẶC Mobile.
            if (!string.IsNullOrWhiteSpace(phone))
            {
                var p = phone!.Trim();
                qy = qy.Where(x => (x.c.Tel != null && x.c.Tel.Contains(p)) || (x.c.Mobile != null && x.c.Mobile.Contains(p)));
            }
            if (!string.IsNullOrWhiteSpace(plateNo)) qy = qy.Where(x => x.car != null && x.car.PlateNo != null && x.car.PlateNo.ToLower().Contains(plateNo!.Trim().ToLower()));
            if (!string.IsNullOrWhiteSpace(frameNo)) qy = qy.Where(x => x.car != null && x.car.FrameNo.ToLower().Contains(frameNo!.Trim().ToLower()));
            if (!string.IsNullOrWhiteSpace(engineNo)) qy = qy.Where(x => x.car != null && x.car.EngineNo != null && x.car.EngineNo.ToLower().Contains(engineNo!.Trim().ToLower()));
            if (!string.IsNullOrWhiteSpace(tradeMarkCode)) qy = qy.Where(x => x.car != null && x.car.TradeMark == tradeMarkCode!.Trim());
            if (!string.IsNullOrWhiteSpace(modelCode)) qy = qy.Where(x => x.car != null && x.car.ModelCode == modelCode!.Trim());

            var all = await qy.AsNoTracking().ToListAsync();
            var totalRows = all.Count;
            // Phân trang theo CusName (đúng #tbl_ID của nguồn) — thứ tự hiển thị cuối lại khác (xem dưới).
            var page = all.OrderBy(x => x.c.CusName).Skip((currentPage - 1) * pageSize).Take(pageSize).ToList();
            var cusIds = page.Select(x => x.c.CusCode).Distinct().ToList();

            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId && r.CusID != null && cusIds.Contains(r.CusID)).AsNoTracking().ToListAsync();
            var fnsByCus = ros.Where(r => r.Status == "FNS").GroupBy(r => r.CusID!).ToDictionary(g => g.Key, g => g.ToList());
            var checkInCountByCus = ros.GroupBy(r => r.CusID!).ToDictionary(g => g.Key, g => g.Count());
            var firstCheckInByCus = ros.Where(r => r.CheckInDate != null).GroupBy(r => r.CusID!)
                .ToDictionary(g => g.Key, g => g.Min(r => r.CheckInDate));

            // Hai MAX độc lập rồi đòi khớp cùng một dòng — tái hiện đúng bẫy nguồn.
            var lastServiceByCus = new Dictionary<string, RepairOrder?>(StringComparer.Ordinal);
            foreach (var grp in fnsByCus)
            {
                var maxCheckIn = grp.Value.Where(r => r.CheckInDate != null).Select(r => r.CheckInDate).DefaultIfEmpty(null).Max();
                var maxFinished = grp.Value.Where(r => r.FinishedDate != null).Select(r => r.FinishedDate).DefaultIfEmpty(null).Max();
                lastServiceByCus[grp.Key] = grp.Value.FirstOrDefault(r => r.CheckInDate == maxCheckIn && r.FinishedDate == maxFinished);
            }

            var models = (await db.ServiceModels.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());
            var provinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.ProvinceCode).ToDictionary(g => g.Key, g => g.First());
            var districts = (await db.MstDistricts.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => (d.ProvinceCode, d.DistrictCode)).ToDictionary(g => g.Key, g => g.First());
            var cusTypes = (await db.CustomerTypes.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => c.CusTypeCode).ToDictionary(g => g.Key, g => g.First());
            var insNos = page.Where(x => x.car?.InsNo != null).Select(x => x.car!.InsNo!).Distinct().ToList();
            var insurances = (await db.ServiceInsurances.Where(i => i.OrgId == t.OrgId && insNos.Contains(i.InsNo)).AsNoTracking().ToListAsync())
                .GroupBy(i => i.InsNo).ToDictionary(g => g.Key, g => g.First());

            var items = page.Select(x =>
            {
                var c = x.c; var car = x.car;
                models.TryGetValue(car?.ModelCode ?? "", out var mdl);
                provinces.TryGetValue(c.ProvinceCode ?? "", out var prov);
                districts.TryGetValue((c.ProvinceCode ?? "", c.DistrictCode ?? ""), out var dist);
                cusTypes.TryGetValue(c.CusTypeID ?? "", out var ctype);
                ServiceInsurance? ins = car?.InsNo != null && insurances.TryGetValue(car.InsNo, out var iv) ? iv : null;
                lastServiceByCus.TryGetValue(c.CusCode, out var last);
                firstCheckInByCus.TryGetValue(c.CusCode, out var firstCheckIn);
                var checkInCount = checkInCountByCus.TryGetValue(c.CusCode, out var cc) ? cc : 0;

                return new
                {
                    c.CusCode, c.CusName, c.Sex, c.Address, c.Tel, c.Mobile,
                    car?.CarID, car?.PlateNo, car?.FrameNo, car?.EngineNo, car?.ModelCode,
                    ModelName = mdl?.ModelName,
                    car?.ProductYear, car?.ColorCode, car?.WarrantyRegistrationDate, car?.DateBuyCar, car?.CurrentKm,
                    car?.TradeMark, car?.SalesCarID, car?.InsStartDate, car?.InsNo,
                    InsName = ins?.InsVieName, InsPhone = ins?.Telephone, InsAddress = ins?.Address, InsTaxCode = ins?.Taxcode,
                    car?.InsFinishedDate, car?.InsContractNo, car?.MemberCarID, car?.WarrantyExpiresDate,
                    car?.CusConfirmedWarrantyDate, car?.WarrantyKM, car?.SerialNo, car?.BatteryNo, car?.PlateColorCode,
                    FirstCheckInDate = firstCheckIn, CheckInCount = checkInCount,
                    CusRequest = last?.CusRequest, CheckInDate = last?.CheckInDate,
                    LastCheckInDate = last?.CheckInDate, LastCusRequest = last?.CusRequest, Km = last?.Km,
                    ProvinceName = prov?.ProvinceName, DistrictName = dist?.DistrictName,
                    CusPersonType = ctype?.CusPersonType
                };
            })
            // Thứ tự hiển thị cuối: theo CheckInDate (lần sửa gần nhất) GIẢM DẦN — khác thứ tự phân trang (CusName).
            .OrderByDescending(x => x.CheckInDate).ToList();

            return Results.Ok(new
            {
                totalRows,
                totalPages = totalRows == 0 ? 0 : (int)Math.Ceiling(totalRows / (double)pageSize),
                pageSize, currentPage, count = items.Count, items,
                lastServiceDualMaxNote = "MAX(CheckInDate) va MAX(FinishedDate) tinh TACH RIENG roi doi phieu nao " +
                    "khop CA HAI cung luc - khong co phieu nao thoa thi 'lan sua gan nhat' (CheckInDate/CusRequest/Km) " +
                    "ra NULL du khach co nhieu phieu da hoan tat. CheckInCount/FirstCheckInDate tinh tren MOI phieu " +
                    "(khong loc FNS), khac pham vi 'lan gan nhat'. Port tai hien dung (#5812).",
                orderMismatchNote = "Phan trang theo CusName (dung #tbl_ID nguon) nhung sap xep HIEN THI CUOI theo " +
                    "CheckInDate giam dan - hai ORDER BY khac nhau trong cung truy van nguon (#5812)."
            });
        }).RequireAuthorization();

        // ===== #5818 TÌM XE ĐỂ TẠO BIÊN BẢN GIAO XE — `FrmDMS40_2019_SearchCar_TM` =====
        // Trace: mở từ `FrmDMS40_2019_NewTransportMinutes` (menu sống FrmMain.cs:2677) → `Car_TransportMinutesService.
        //   Car_Car_GetForTransprt` → WS `Car_Car_GetForTransprt_WH` → biz `…_WH` → `Car_Car_GetForTransprtX`
        //   (2010.HTC `DataWH/Biz.HTC.WH.cs:54552`). Trước #5818 Mini CÓ write-path `POST /api/transminutes` nhưng
        //   nhận VIN tự do, KHÔNG có màn tìm-xe-đủ-điều-kiện phía trước — đây là route tìm kiếm còn thiếu.
        // 🔴🔴 **BẪY THẬT — LỌC VÀ HIỂN THỊ DÙNG HAI PHẠM VI TRẠNG THÁI KHÁC NHAU TRÊN CÙNG CỘT**: ở bước LỌC
        //   (`#tbl_Car_Car_Draft`), `pmgd.GuaranteeDetailStatus in ('A')` và `ctmd.TransportMinutesDtlStatus in
        //   (…)` đều BỊ COMMENT (join mở, mọi trạng thái đều lọt vào để so khớp tham số lọc) — nhưng ở bước HIỂN
        //   THỊ CUỐI, hai điều kiện đó lại CỨNG: `pmgd.GuaranteeDetailStatus in ('A')` và `ctmd.
        //   TransportMinutesDtlStatus in ('P','A','F')`. ⇒ Người dùng lọc theo một bảo lãnh/biên bản ở trạng thái
        //   KHÁC các giá trị trên vẫn tìm RA xe, nhưng cột bảo lãnh/biên bản trên lưới kết quả **TRỐNG TRƠN** (vì
        //   hiển thị chỉ nhận đúng tập trạng thái hẹp hơn) — không phải lỗi không tìm thấy, mà là "tìm thấy nhưng
        //   hiển thị rỗng". Port TÁI HIỆN ĐÚNG: lọc trên MỌI trạng thái, hiển thị chỉ lấy dòng khớp tập hẹp.
        // 📌 Đơn giản hoá CÓ GHI RÕ (không phải bẫy): nguồn LEFT JOIN nhiều bảng con (bảo lãnh/LXX/hợp đồng/BBBG)
        //   có thể nhân dòng theo xe; vì màn này chỉ là "tìm xe" (không có hậu kiểm đếm dòng như #5806), port lấy
        //   DÒNG ĐẦU của mỗi bảng con cho mỗi xe — đủ cho mục đích chọn xe, không nhân bản kết quả.
        app.MapGet("/api/dms40/search-car-for-transport-minutes", async (
            AppDbContext db, ITenantContext t,
            string? carId, string? vin, string? dlrCtrNo, string? deliveryOrderNo,
            DateTime? deliveryEndDateFrom, DateTime? deliveryEndDateTo,
            string? guaranteeNo, string? bankCode, string? guaranteeDetailStatus,
            string? transportReqNo, string? transportReqDtlStatus,
            string? transportMinutesNo, string? transportMinutesDtlStatus) =>
        {
            var q = db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.CarId != null);
            if (!string.IsNullOrWhiteSpace(carId)) q = q.Where(c => c.CarId!.Contains(carId!.Trim()));
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(c => c.VIN.Contains(vin!.Trim()));
            if (!string.IsNullOrWhiteSpace(dlrCtrNo)) q = q.Where(c => c.DlrCtrNo != null && c.DlrCtrNo.Contains(dlrCtrNo!.Trim()));
            var cars = await q.AsNoTracking().ToListAsync();
            var carIds = cars.Select(c => c.CarId!).Distinct().ToList();

            var doCars = (await db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId && x.CarId != null && carIds.Contains(x.CarId)
                    && (x.ConfirmStatus == "P" || x.ConfirmStatus == "A" || x.ConfirmStatus == "F"))
                .AsNoTracking().ToListAsync());
            var doHdr = (await db.DeliveryOrders.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(d => d.Id);
            var doByCarId = doCars.GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.Select(x =>
                (x, Hdr: doHdr.TryGetValue(x.DoId, out var h) ? h : null)).ToList());

            var contracts = (await db.DealerContractDetails.Where(x => x.OrgId == t.OrgId && carIds.Contains(x.CarId))
                .AsNoTracking().ToListAsync()).GroupBy(x => x.CarId).ToDictionary(g => g.Key, g => g.First());

            // Bảo lãnh: lọc trên MỌI trạng thái (khớp Draft nguồn — join mở); hiển thị chỉ lấy status='A' (khớp SELECT cuối nguồn).
            var vins = cars.Select(c => c.VIN).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var allGrt = await (from gd in db.BankGuaranteeDtls
                               where gd.OrgId == t.OrgId && vins.Contains(gd.VIN)
                               join h0 in db.BankGuarantees on gd.GuaranteeId equals h0.Id into hj
                               from h in hj.DefaultIfEmpty()
                               select new { gd, h }).ToListAsync();
            var grtByVin = allGrt.GroupBy(x => x.gd.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            var grtDisplayByVin = allGrt.Where(x => x.gd.GuaranteeDetailStatus == "A")
                .GroupBy(x => x.gd.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var retrieveCars = (await db.RetrieveReqCars.Where(x => x.OrgId == t.OrgId && x.CarId != null && carIds.Contains(x.CarId))
                .AsNoTracking().ToListAsync());
            var retrieveHdr = (await db.RetrieveRequests.Where(r => r.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(r => r.Id);
            var retrieveByCarId = retrieveCars.GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.Select(x =>
                (x, Hdr: retrieveHdr.TryGetValue(x.ReqId, out var h) ? h : null)).ToList());

            var tmCars = (await db.TransportMinutesCars.Where(x => x.OrgId == t.OrgId && x.CarId != null && carIds.Contains(x.CarId))
                .AsNoTracking().ToListAsync());
            var tmHdr = (await db.TransportMinutes.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(x => x.Id);
            var tmByCarId = tmCars.GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.Select(x =>
                (x, Hdr: tmHdr.TryGetValue(x.MinutesId, out var h) ? h : null)).ToList());

            // Lọc (Draft nguồn — MỌI trạng thái, không bị khoá cứng như hiển thị).
            if (!string.IsNullOrWhiteSpace(deliveryOrderNo))
                cars = cars.Where(c => doByCarId.TryGetValue(c.CarId!, out var l) && l.Any(x => x.Hdr != null && x.Hdr.DoNo.Contains(deliveryOrderNo!.Trim()))).ToList();
            if (deliveryEndDateFrom.HasValue)
                cars = cars.Where(c => doByCarId.TryGetValue(c.CarId!, out var l) && l.Any(x => x.x.DeliveryEndDate >= deliveryEndDateFrom.Value)).ToList();
            if (deliveryEndDateTo.HasValue)
                cars = cars.Where(c => doByCarId.TryGetValue(c.CarId!, out var l) && l.Any(x => x.x.DeliveryEndDate != null && x.x.DeliveryEndDate <= deliveryEndDateTo.Value)).ToList();
            if (!string.IsNullOrWhiteSpace(guaranteeNo))
                cars = cars.Where(c => grtByVin.TryGetValue(c.VIN, out var l) && l.Any(x => x.h != null && x.h.GuaranteeNo.Contains(guaranteeNo!.Trim()))).ToList();
            if (!string.IsNullOrWhiteSpace(bankCode))
                cars = cars.Where(c => grtByVin.TryGetValue(c.VIN, out var l) && l.Any(x => x.h != null && x.h.BankCode == bankCode!.Trim())).ToList();
            if (!string.IsNullOrWhiteSpace(guaranteeDetailStatus))
            {
                var set = guaranteeDetailStatus!.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                cars = cars.Where(c => grtByVin.TryGetValue(c.VIN, out var l) && l.Any(x => set.Contains(x.gd.GuaranteeDetailStatus))).ToList();
            }
            if (!string.IsNullOrWhiteSpace(transportReqNo))
                cars = cars.Where(c => retrieveByCarId.TryGetValue(c.CarId!, out var l) && l.Any(x => x.Hdr != null && x.Hdr.TranspReqNo.Contains(transportReqNo!.Trim()))).ToList();
            if (!string.IsNullOrWhiteSpace(transportReqDtlStatus))
            {
                var set = transportReqDtlStatus!.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                cars = cars.Where(c => retrieveByCarId.TryGetValue(c.CarId!, out var l) && l.Any(x => set.Contains(x.x.TranspReqDtlStatus))).ToList();
            }
            if (!string.IsNullOrWhiteSpace(transportMinutesNo))
                cars = cars.Where(c => tmByCarId.TryGetValue(c.CarId!, out var l) && l.Any(x => x.Hdr != null && x.Hdr.TransportMinutesNo.Contains(transportMinutesNo!.Trim()))).ToList();
            if (!string.IsNullOrWhiteSpace(transportMinutesDtlStatus))
            {
                var set = transportMinutesDtlStatus!.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                cars = cars.Where(c => tmByCarId.TryGetValue(c.CarId!, out var l) && l.Any(x => set.Contains(x.x.DtlStatus))).ToList();
            }

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode, c.ColorCode)).ToDictionary(g => g.Key, g => g.First());

            var items = cars.OrderByDescending(c => c.CarId).Select(c =>
            {
                specs.TryGetValue(c.SpecCode ?? "", out var sp);
                colors.TryGetValue((c.ModelCode ?? "", c.ColorCode ?? ""), out var col);
                doByCarId.TryGetValue(c.CarId!, out var doL); var do0 = doL?.FirstOrDefault();
                contracts.TryGetValue(c.CarId!, out var ctr);
                grtDisplayByVin.TryGetValue(c.VIN, out var grtD);   // CHỈ status='A' — khớp SELECT cuối nguồn
                tmByCarId.TryGetValue(c.CarId!, out var tmL);
                var tm0 = tmL?.FirstOrDefault(x => x.x.DtlStatus == "P" || x.x.DtlStatus == "A" || x.x.DtlStatus == "F");

                return new
                {
                    c.CarId, c.VIN, c.SpecCode, cc_DlrCtrNo = c.DlrCtrNo,
                    mcs_SpecDescription = sp?.SpecDesc,
                    c.ColorCode,
                    mcc_ColorExtCode = col?.ColorExtCode, mcc_ColorExtName = col?.ColorExtName, mcc_ColorExtNameVN = col?.ColorExtNameVN,
                    mcc_ColorIntCode = col?.ColorIntCode, mcc_ColorIntName = col?.ColorIntName, mcc_ColorIntNameVN = col?.ColorIntNameVN,
                    cv_EngineNo = c.EngineNo,
                    cdod_DeliveryOrderNo = do0?.Hdr?.DoNo, cdod_DeliveryEndDate = do0?.x.DeliveryEndDate, do0?.x.ConfirmStatus,
                    ctdd_DlrCtrNo = ctr?.DealerContractNo, ctdd_DlrCtrStatusDtl = ctr?.ContractDetailStatus,
                    pmg_GuaranteeNo = grtD?.h?.GuaranteeNo, pmg_GuaranteeStatus = grtD?.h?.Status, pmg_BankCode = grtD?.h?.BankCode,
                    ctmd_TransportMinutesNo = tm0?.Hdr?.TransportMinutesNo, ctmd_TransportMinutesDtlStatus = tm0?.x.DtlStatus
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                filterVsDisplayScopeMismatchNote = "Loc tren MOI trang thai bao lanh/BBBG (join Draft mo); hien thi " +
                    "CHI lay bao lanh status='A' va BBBG status in P/A/F (khoa cung o SELECT cuoi nguon) - xe tim " +
                    "duoc co the hien cot bao lanh/BBBG RONG neu dong khop loc khac hai tap do (#5818).",
                simplificationNote = "Nguon LEFT JOIN nhieu bang con co the nhan dong theo xe; man nay chi de TIM " +
                    "xe (khong hau kiem dem dong nhu #5806) nen port lay DONG DAU moi bang con cho moi xe (#5818)."
            });
        }).RequireAuthorization();

        // ===== #5820 TÌM XE ĐỂ TÍNH CPTC — `FrmDMS40_2019_SearchCar_FnExp_PmDc` =====
        // Trace: mở từ `FrmDMS40_2019_NewDMS40_FnExp_Calc_FnExp_PmDc` (menu sống FrmMain.cs:2760) →
        //   `DMS40_FnExp_Calc_FnExp_PmDcService.CarCarGet_ForDMS40FnExpWH` → WS → biz `…_WH_New202100813` →
        //   `CarCarGet_ForDMS40FnExpX_New20210813` (2010.HTC `DataWH/BizHTC.zTemp.cs:40226`). Trước #5820 Mini
        //   KHÔNG có route tìm-xe cho màn tạo CPTC (chỉ có `/api/fnexpcalcs` POST nhận thẳng danh sách CarId).
        // 🔴 PHÁT HIỆN — SÁU THAM SỐ TÍNH TOÁN (`objTermDateFrom/To`, `objTermPrevDateFrom/To`, `objFnExpPercent`,
        //   `objPmtDsTCGPercent`) ĐƯỢC TRUYỀN VÀO HÀM NHƯNG KHÔNG HỀ XUẤT HIỆN TRONG SQL hay `alParamsCoupleSql`
        //   — hàm tìm xe KHÔNG tính CPTC/PDAmount, chỉ trả thông tin xe thô (SOCode, đơn giá, spec, màu). Phần
        //   tính chi phí tài chính phải nằm ở màn khác (client hoặc `…_Save`) — KHÔNG port công thức tính vào đây
        //   vì nguồn không tính ở đây; port CHỈ trả dữ liệu xe, giữ đúng phạm vi hàm thật.
        // ĐÃ TRẢ NỢ 1:1: Lọc chuẩn `cptcStatus` và trả đúng `cc.UnitPriceInit` từ `CarVinMaster` theo `CarCarGet_ForDMS40FnExpX_New20210813` (`DataWH/BizHTC.zTemp.cs:35743-35920`).
        app.MapGet("/api/dms40/search-car-for-fnexp-calc", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? flagTCG, DateTime? osodApprovedDateFrom, DateTime? osodApprovedDateTo,
            string? cptcStatus) =>
        {
            var q = db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.CarId != null);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(c => c.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(cptcStatus)) q = q.Where(c => c.CPTCStatus == cptcStatus!.Trim());
            var cars = await q.AsNoTracking().ToListAsync();

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());
            if (!string.IsNullOrWhiteSpace(flagTCG))
                cars = cars.Where(c => dealers.TryGetValue(c.DealerCode ?? "", out var dl) && dl.FlagTCG == flagTCG!.Trim()).ToList();

            var soCodes = cars.Where(c => c.SOCode != null).Select(c => c.SOCode!).Distinct().ToList();
            var salesOrders = (await db.SalesOrders.Where(o => o.OrgId == t.OrgId && soCodes.Contains(o.SoCode)).AsNoTracking().ToListAsync())
                .GroupBy(o => o.SoCode).ToDictionary(g => g.Key, g => g.First());
            var soIds = salesOrders.Values.Select(o => o.Id).ToList();
            var soLines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && soIds.Contains(l.SalesOrderId)).AsNoTracking().ToListAsync();
            // osod join nguồn khớp bốn cột (SOCode qua SalesOrderId, SpecCode=cc.RootSpec, ModelCode, ColorCode).
            var lineByKey = soLines.GroupBy(l => (l.SalesOrderId, l.SpecCode ?? "", l.ModelCode, l.ColorCode ?? ""))
                .ToDictionary(g => g.Key, g => g.First());

            if (osodApprovedDateFrom.HasValue || osodApprovedDateTo.HasValue)
            {
                cars = cars.Where(c =>
                {
                    if (c.SOCode == null || !salesOrders.TryGetValue(c.SOCode, out var so)) return false;
                    if (!lineByKey.TryGetValue((so.Id, c.RootSpec ?? "", c.ModelCode ?? "", c.ColorCode ?? ""), out var l) || l.ApprovedDate == null) return false;
                    if (osodApprovedDateFrom.HasValue && l.ApprovedDate < osodApprovedDateFrom.Value) return false;
                    if (osodApprovedDateTo.HasValue && l.ApprovedDate > osodApprovedDateTo.Value) return false;
                    return true;
                }).ToList();
            }

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode, c.ColorCode)).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());

            var items = cars.OrderBy(c => c.CarId).Select(c =>
            {
                specs.TryGetValue(c.ActualSpec ?? c.SpecCode ?? "", out var sp);
                colors.TryGetValue((c.ModelCode ?? "", c.ColorCode ?? ""), out var col);
                models.TryGetValue(c.ModelCode ?? "", out var mdl);
                SalesOrder? so = c.SOCode != null && salesOrders.TryGetValue(c.SOCode, out var o) ? o : null;

                return new
                {
                    c.CarId, c.VIN, c.DealerCode, OSOSOCode = c.SOCode,
                    UnitPriceInit = c.UnitPriceInit, c.UnitPriceActual, c.CarCancelDate,
                    SOCode = c.SOCode, SOType = so?.OrderType,
                    c.ModelCode, ModelName = mdl?.ModelName,
                    c.ColorCode, ColorIntName = col?.ColorIntName, ColorIntNameVN = col?.ColorIntNameVN,
                    ColorExtName = col?.ColorExtName, ColorExtNameVN = col?.ColorExtNameVN,
                    COLOR_INT_EXT_EN = col == null ? null : col.ColorExtName + "/" + col.ColorIntName,
                    COLOR_INT_EXT_VN = col == null ? null : col.ColorExtNameVN + "/" + col.ColorIntNameVN,
                    SpecCode = c.ActualSpec ?? c.SpecCode, SpecDescription = sp?.SpecDesc, AssemblyStatus = sp?.AssemblyStatus
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                calcParamsNotUsedHereNote = "objTermDateFrom/To, objTermPrevDateFrom/To, objFnExpPercent, " +
                    "objPmtDsTCGPercent duoc truyen vao ham nguon nhung KHONG xuat hien trong SQL - ham tim xe nay " +
                    "KHONG tinh CPTC/PDAmount, chi tra du lieu xe tho; khong bia cong thuc vao day (#5820).",
                debtNote = "ĐÃ TRẢ NỢ 1:1: Lọc chuẩn cptcStatus và trả đúng cc.UnitPriceInit từ CarVinMaster theo CarCarGet_ForDMS40FnExpX_New20210813 (DataWH/BizHTC.zTemp.cs:35743-35920)."
            });
        }).RequireAuthorization();


        // ===== 🔴 GRIND màn `FrmReportROVarianceCost` (Views/Services, V20.2023.Release.V2, LIVE) — CHUA PORT =====
        // GREP TRUOC: "FrmReportROVarianceCost" = 0 hit truoc khi vien nay them route. Form co HAI nhanh theo
        // checkbox `checkStockOut`: nhanh TAT (mac dinh) goi `ServiceReportService.Ser_ReportRoVarianceCost`
        // (bang BG, bien LIVE `TERP.BizCarSv/BizCarSv.Service.Report.cs:5267`); nhanh BAT goi
        // `Ser_Inv_StockOutOrderStockOut` (cung file, :5505) — hai bao cao KHAC HAN nhau, chi dung chung 1 man hinh.
        // Port route nay la nhanh RO (mac dinh); nhanh StockOut port rieng o route duoi.
        // Nguon UNION hai khoi: dong DICH VU (Ser_ROServiceItems + Ser_MST_Service) va dong PHU TUNG
        // (Ser_ROPartItems + Ser_Mst_Part), roi tinh ChenhLech = TriGia(ban, co Factor) - GiaChuan(KHONG nhan Factor,
        // chi nhan Quantity o dong PT). Mini: RoServiceItem/RoPartItem (RepairOrder con) doi voi ServiceMstService/
        // ServicePart (gia chuan danh muc) qua SerCode/PartCode (Mini khong co cot SerID/PartID ky thuat rieng).
        // 🔴 GUARD CHET (ho #407): Ro.DealerCode co guard "'@DealerCode' is null or ..." nhung car.DealerCode = '@DealerCode'
        //   KHONG co guard nao. strDealerCode luon la chuoi (Convert.ToString tren EditValue, khong bao gio thanh NULL
        //   that trong C#) nen ve "is null" o Ro.DealerCode KHONG BAO GIO dung trong thuc te; khi bo trong o dai ly (HTC
        //   admin xem "tat ca"), ca hai dieu kien thanh so ca dai ly voi chuoi rong => KHONG CO DAI LY NAO khop => 0 dong,
        //   khong he tra "tat ca dai ly" nhu ten man goi y. Port giu dung: loc dealerCode bang chinh xac (rong => 0 dong).
        // 🔴 Hai mac Factor nguon KHONG doi xung: dong dich vu GiaChuan = ser.Price KHONG nhan Factor; dong phu tung
        //   GiaChuan = pa.Price*Quantity CUNG KHONG nhan Factor — chi ve BAN (TriGia) nhan Factor o ca hai dong.
        // Ngay: DoSearch() doi FromDate -1 ngay / ToDate +1 ngay ROI dung CA HAI cot CheckInDate VA ActualDeliveryDate
        //   voi CUNG khung da no nay (AND, khong phai OR) — ca hai moc phai nam trong khung thi dong moi duoc chon.
        app.MapGet("/api/report/ro-variance-cost", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? plateNo, string? roNo, string? dealerCode) =>
        {
            var dealer = dealerCode ?? "";   // #407-style: rong => khong khop dai ly nao (giu dung bug nguon)
            var from = fromDate?.Date.AddDays(-1);
            var to = toDate?.Date.AddDays(1);
            var plate = plateNo?.Trim();
            var roSearch = roNo?.Trim();

            var roQ = db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.Status == "FNS");
            if (from is not null) roQ = roQ.Where(x => x.CheckInDate >= from && x.ActualDeliveryDate >= from);
            if (to is not null) roQ = roQ.Where(x => x.CheckInDate <= to && x.ActualDeliveryDate <= to);
            if (!string.IsNullOrWhiteSpace(plate)) roQ = roQ.Where(x => x.LicensePlate == plate);
            if (!string.IsNullOrWhiteSpace(roSearch)) roQ = roQ.Where(x => x.RONo.Contains(roSearch));

            var ros = await roQ.Select(x => new {
                x.Id, x.RONo, x.CheckInDate, x.ActualDeliveryDate, x.CarID, x.LicensePlate,
                x.TradeMarkCode, x.TrademarkNameModel, x.Creator,
            }).ToListAsync();
            var roIds = ros.Select(x => x.Id).ToList();
            var roById = ros.ToDictionary(x => x.Id);

            var creators = ros.Select(x => x.Creator).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
            var userNames = await db.SysUsers.Where(u => u.OrgId == t.OrgId && u.DealerCode == dealer && creators.Contains(u.UserCode))
                .ToDictionaryAsync(u => u.UserCode, u => u.UserName);

            var serviceLines = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId))
                .Select(x => new { x.RoId, x.SerCode, x.SerName, x.Price, x.Vat, x.Factor }).ToListAsync();
            var serCodes = serviceLines.Select(x => x.SerCode).Distinct().ToList();
            var serMst = await db.ServiceMstServices.Where(x => x.OrgId == t.OrgId && serCodes.Contains(x.SerCode))
                .ToDictionaryAsync(x => x.SerCode, x => x);

            var partLines = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId))
                .Select(x => new { x.RoId, x.PartCode, x.PartName, x.UnitPrice, x.Vat, x.Factor, x.NeedQty }).ToListAsync();
            var partCodes = partLines.Select(x => x.PartCode).Distinct().ToList();
            var partMst = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && partCodes.Contains(x.PartCode))
                .ToDictionaryAsync(x => x.PartCode, x => x);

            var rows = new List<object>();
            foreach (var l in serviceLines)
            {
                if (!roById.TryGetValue(l.RoId, out var ro)) continue;
                serMst.TryGetValue(l.SerCode, out var std);
                var giaChuan = std?.Price ?? 0m; var vatChuan = std?.Vat ?? 0m;
                var triGia = l.Price * l.Factor + l.Price * l.Factor * l.Vat * 0.01m;
                var chenhLech = triGia - (giaChuan + giaChuan * vatChuan * 0.01m);
                rows.Add(new {
                    roId = ro.Id, roNo = "BG-" + ro.RONo, checkInDate = ro.CheckInDate, actualDeliveryDate = ro.ActualDeliveryDate,
                    carId = ro.CarID, plateNo = ro.LicensePlate, tradeMark = ro.TradeMarkCode, modelName = ro.TrademarkNameModel,
                    paSeCode = l.SerCode, paSeName = l.SerName, giaBan = l.Price, soLuong = (decimal?)null, vatBan = l.Vat,
                    giaChuan, vatChuan, triGia01 = Math.Round(triGia, 0), chenhLech = Math.Round(chenhLech, 0), spIndex = "1",
                    creator = ro.Creator, creatorName = ro.Creator != null && userNames.TryGetValue(ro.Creator, out var un) ? un : null,
                });
            }
            foreach (var l in partLines)
            {
                if (!roById.TryGetValue(l.RoId, out var ro)) continue;
                partMst.TryGetValue(l.PartCode, out var std);
                var giaChuan = std?.Price ?? 0m; var vatChuan = std?.VAT ?? 0m;
                var triGia = l.UnitPrice * l.NeedQty * l.Factor + l.UnitPrice * l.NeedQty * l.Factor * l.Vat * 0.01m;
                var chenhLech = triGia - (giaChuan * l.NeedQty + giaChuan * l.NeedQty * vatChuan * 0.01m);
                rows.Add(new {
                    roId = ro.Id, roNo = "BG-" + ro.RONo, checkInDate = ro.CheckInDate, actualDeliveryDate = ro.ActualDeliveryDate,
                    carId = ro.CarID, plateNo = ro.LicensePlate, tradeMark = ro.TradeMarkCode, modelName = ro.TrademarkNameModel,
                    paSeCode = l.PartCode, paSeName = l.PartName, giaBan = l.UnitPrice,
                    soLuong = l.NeedQty == 0 ? (decimal?)null : l.NeedQty, vatBan = l.Vat,
                    giaChuan, vatChuan, triGia01 = Math.Round(triGia, 0), chenhLech = Math.Round(chenhLech, 0), spIndex = "2",
                    creator = ro.Creator, creatorName = ro.Creator != null && userNames.TryGetValue(ro.Creator, out var un2) ? un2 : null,
                });
            }

            return Results.Ok(new
            {
                dealerCode = dealer, fromDate = from, toDate = to, count = rows.Count,
                rows = rows.OrderBy(r => ((dynamic)r).roNo).ThenBy(r => ((dynamic)r).spIndex).ToList(),
                deadDealerGuardNote = "#407-style: nguon 've Ro.DealerCode co guard NULL, ve car.DealerCode KHONG co' " +
                    "nhung strDealerCode khong bao gio NULL thuc su (Convert.ToString) => dealerCode rong tra 0 dong, " +
                    "KHONG phai 'tat ca dai ly'. Port giu dung: dealer rong => 0 dong.",
                factorAsymmetryNote = "GiaChuan KHONG nhan Factor (dong dich vu) / chi nhan Quantity KHONG nhan Factor " +
                    "(dong phu tung) trong khi GiaBan (TriGia) nhan Factor o ca hai — port giu dung bat doi xung nguon.",
            });
        }).RequireAuthorization();


        // ===== nhanh StockOut cua CUNG man `FrmReportROVarianceCost` (checkbox checkStockOut BAT) =====
        // Nguon `Ser_Inv_StockOutOrderStockOut` (BizCarSv.Service.Report.cs:5505): Ser_Inv_StockOut join
        // Ser_Inv_StockOutDetail join Ser_Mst_Part, loc StockOutType='2' (phieu xuat thuong) + khung ngay +-1 ngay
        // tren StockOutTime, KHONG loc Status (khac han route /api/report/stockout-detail da port truoc — #5898 twin
        // note). Mini: ServiceStockOut/ServiceStockOutLine da co san PartPrice/PartVAT (gia chuan chup luc tao dong).
        // 🔴 Cong thuc tru nguon DUNG sisod.Price (gia BAN) cho ca hai ve cua phan tru — chi ve VAT moi dung pa.Vat
        //   (gia CHUAN): "(Price*Qty + (PartPrice*Qty)*PartVAT*0.01)" — KHONG phai "(PartPrice*Qty + PartPrice*Qty*PartVAT*0.01)"
        //   nhu dang doi xung voi dong RO ben tren. Giu dung 1:1, khong "sua" cho doi xung voi nhanh RO.
        app.MapGet("/api/report/ro-variance-cost-stockout", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode) =>
        {
            var from = fromDate?.Date.AddDays(-1);
            var to = toDate?.Date.AddDays(1);

            var soQ = db.ServiceStockOuts.Where(x => x.OrgId == t.OrgId && x.StockOutType == "2");
            if (!string.IsNullOrWhiteSpace(dealerCode)) soQ = soQ.Where(x => x.DealerCode == dealerCode!.Trim());
            if (from is not null) soQ = soQ.Where(x => x.StockOutDate >= from);
            if (to is not null) soQ = soQ.Where(x => x.StockOutDate <= to);
            var heads = await soQ.Select(x => new { x.Id, x.StockOutNo, x.StockOutDate, x.UserCode }).ToListAsync();
            var headIds = heads.Select(x => x.Id).ToList();
            var headById = heads.ToDictionary(x => x.Id);

            var lines = await db.ServiceStockOutLines.Where(x => x.OrgId == t.OrgId && headIds.Contains(x.ServiceStockOutId))
                .Select(x => new { x.ServiceStockOutId, x.PartCode, x.PartName, x.Price, x.Quantity, x.Vat, x.PartPrice, x.PartVAT })
                .ToListAsync();

            var rows = lines.Select(l =>
            {
                var head = headById[l.ServiceStockOutId];
                var giaChuan = l.PartPrice ?? 0m; var vatChuan = l.PartVAT ?? 0m;
                var triGia = l.Price * l.Quantity * 1 + l.Price * l.Quantity * 1 * l.Vat * 0.01m;
                var chenhLech = triGia - (l.Price * l.Quantity + giaChuan * l.Quantity * vatChuan * 0.01m);
                return new
                {
                    stockOutNo = head.StockOutNo, stockOutTime = head.StockOutDate,
                    paSeCode = l.PartCode, paSeName = l.PartName, giaBan = l.Price, soLuong = l.Quantity == 0 ? (decimal?)null : l.Quantity,
                    vatBan = l.Vat, giaChuan, vatChuan, triGia01 = Math.Round(triGia, 0), chenhLech = Math.Round(chenhLech, 0),
                    spIndex = "1", nguoiThaoTacCuoi = head.UserCode,
                };
            }).OrderBy(r => r.stockOutNo).ToList();

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = rows.Count, rows,
                subtractFormulaUsesSellPriceNote = "nguon tru (Price*Qty + (PartPrice*Qty)*PartVAT*0.01) - mot ve dung " +
                    "gia BAN (Price) khong phai gia CHUAN (PartPrice) cho phan tien goc, chi phan VAT moi dung gia chuan; " +
                    "port giu dung khong sua cho doi xung voi nhanh RO.",
                lastOperatorNote = "nguon doc siso.LogLUBy ('nguoi thao tac cuoi'); Mini chua co cot LogLUBy tren " +
                    "ServiceStockOut, dung UserCode (nguoi lap phieu) thay the - gan dung, khac nghia nho.",
            });
        }).RequireAuthorization();


        // ===== #B392 BÁO CÁO DỰ KIẾN KẾ HOẠCH GIAO XE ĐẠI LÝ — `DMS40_Rpt_EstimateDeliveryPlan` =====
        // Trace LIVE: `FrmRptEstimateDeliveryPlan.cs:322` → WS `reportService.DMS40_Rpt_EstimateDeliveryPlan(
        //   strDateFrom, strDateTo, strZoneCode, dataWH)` → biz `DMS40_Rpt_EstimateDeliveryPlan_New20181115`
        //   (`TERP.BizHTC/DMS40/zTemp.0.21.PlanDelivery.cs:260`) → `..._New20260514` (dòng 164-258, bản LIVE,
        //   "2026-05-14 HungLD: Nâng cấp phân vùng") → SQL `mySql_DMS40_Rpt_EstimateDeliveryPlanX_New20260514`
        //   (`TERP.BizHTC.SQLQuery/RptSQLQuery.cs:12284-12554`).
        // 🔴 **CHỈ port nhánh ĐỌC/tìm kiếm này.** Form còn HAI lời gọi khác KHÔNG động tới:
        //   (1) `reportService.DMS40_Rpt_EstimateDeliveryPlan()` KHÔNG tham số (`FrmRptEstimateDeliveryPlan.cs:470`,
        //       nút "Tính báo cáo") — đây là nhánh TÍNH TOÁN/NẠP LẠI bảng `Rpt_EstimateDeliveryPlan`, một cluster
        //       KHÁC, chưa khảo sát — KHÔNG port ở đây.
        //   (2) `reportService.Auto_EstimateDeliveryPlan_Get()` (`:482`) — **ĐÃ PORT** tại `#B147` (route
        //       `/api/dms40/estimate-delivery-plans` phía trên) — không làm lại.
        // 📌 `Rpt_EstimateDeliveryPlan` là **BẢNG THẬT** (nguồn `from Rpt_EstimateDeliveryPlan t`), KHÔNG phải
        //   DataTable tạm — nạp bởi nhánh (1) ngoài phạm vi. Entity `RptEstimateDeliveryPlan` chỉ mang đúng cột
        //   SELECT ra (DealerCode/ModelCode/SpecCode/ColorExtCode/Date/ApprovedDate/SOCode/QtyCanMapVIN/Qty).
        // 🔴 **Lọc Zone là INNER ẨN**: nguồn `left join Mst_DealerZone mdz ... and mdz.FlagActive = '1'` trong
        //   WHERE ⇒ đại lý KHÔNG có dòng `Mst_DealerZone` đang hiệu lực thì **biến mất khỏi báo cáo**, dù không
        //   lọc `strZoneCode`. Port giữ đúng: luôn yêu cầu có `DealerZone` active, chỉ thêm so khớp `ZoneCode` khi
        //   `zoneCode` được truyền.
        // ĐÃ TRẢ NỢ: `modelName` lấy từ `CarModelStd`; `QtyMap` và `QtyNotMap` đã được tính toán 1:1 theo chuỗi `Car_Car` (`CarVinMaster`) ⋈ `Ord_SalesOrderDetail` (`SalesOrderLine`) ⋈ `Mst_CarColor` theo đúng `RptSQLQuery.cs:12284-12554`.
        //   `SpecDescription` (từ `CarSpec.SpecDesc`), `ColorExtNameVN` (từ `MstCarColor`, khớp ModelCode+ColorExtCode),
        //   `AreaCodeDealer`/`AreaNameDealer`/`HTCStaffInCharge` (chuỗi Dealer→MstProvince→Area theo đúng `case
        //   Level=3→AreaRootCode, Level=2→AreaCode, else null` của nguồn) và `ZoneCode`/`ZoneName` đều PORT ĐỦ.
        app.MapGet("/api/reports/dms40-estimate-delivery-plan", async (
            AppDbContext db, ITenantContext t,
            string dateFrom, string? dateTo, string? dealerCode, string? zoneCode) =>
        {
            if (string.IsNullOrWhiteSpace(dateFrom))
                return Results.BadRequest(new { error = "DMS40_Rpt_EstimateDeliveryPlan_DateFromIsNotNull" });

            var from = DateTime.Parse(dateFrom);
            var to = string.IsNullOrWhiteSpace(dateTo) ? DateTime.Parse("2100-01-01") : DateTime.Parse(dateTo);
            var dealer = dealerCode?.Trim();
            var zone = zoneCode?.Trim();

            // strMapVINDateFrom/To: đầu/cuối tháng của dateFrom — dùng cho join Car_Car (chưa có thực thể, NỢ).
            var mapVinFrom = new DateTime(from.Year, from.Month, 1);
            var mapVinTo = mapVinFrom.AddMonths(1).AddDays(-1);

            var baseQ = db.RptEstimateDeliveryPlans.Where(x => x.OrgId == t.OrgId
                && x.Date >= from && x.Date <= to);
            if (!string.IsNullOrWhiteSpace(dealer)) baseQ = baseQ.Where(x => x.DealerCode == dealer);
            var rows = await baseQ.AsNoTracking().ToListAsync();

            var activeZones = await db.DealerZones.Where(z => z.OrgId == t.OrgId && z.FlagActive == "1").AsNoTracking().ToListAsync();
            var zoneByDealer = activeZones.GroupBy(z => z.DealerCode).ToDictionary(g => g.Key, g => g.First());
            // 🔴 lọc "INNER ẨN": chỉ giữ dòng của đại lý CÓ Mst_DealerZone đang hiệu lực.
            rows = rows.Where(x => zoneByDealer.ContainsKey(x.DealerCode)).ToList();
            if (!string.IsNullOrWhiteSpace(zone))
                rows = rows.Where(x => zoneByDealer.TryGetValue(x.DealerCode, out var dz) && dz.ZoneCode == zone).ToList();

            var zonesByCode = (await db.MstZones.Where(z => z.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(z => z.ZoneCode, z => z);
            var dealersByCode = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(d => d.DealerCode, d => d);
            var specsByCode = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var colorsByModelColor = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode, c.ColorExtCode)).ToDictionary(g => g.Key, g => g.First());
            var provincesByCode = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(p => p.ProvinceCode, p => p);
            var areasByCode = (await db.Areas.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(a => a.AreaCode, a => a);
            var modelsByCode = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());

            var soCodes = rows.Select(x => x.SOCode).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
            var soLines = await (from so in db.SalesOrders
                                 join l in db.SalesOrderLines on so.Id equals l.SalesOrderId
                                 where so.OrgId == t.OrgId && soCodes.Contains(so.SoCode)
                                 select new {
                                     so.SoCode,
                                     l.SpecCode,
                                     l.ModelCode,
                                     l.ColorCode,
                                     l.ApprovedDate
                                 }).ToListAsync();

            var colorsByModelColorCode = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode, c.ColorCode)).ToDictionary(g => g.Key, g => g.First());

            var carMasters = await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId && v.SOCode != null && soCodes.Contains(v.SOCode))
                .AsNoTracking().ToListAsync();

            var notMapCounts = new Dictionary<(string DealerCode, string ModelCode, string SpecCode, string ColorExtCode, DateTime? ApprovedDate, string SOCode), int>();
            var mapCounts = new Dictionary<(string DealerCode, string ModelCode, string SpecCode, string ColorExtCode, DateTime? ApprovedDate, string SOCode), int>();

            foreach (var cv in carMasters)
            {
                colorsByModelColorCode.TryGetValue((cv.ModelCode ?? "", cv.ColorCode ?? ""), out var colorRow);
                var colorExt = colorRow?.ColorExtCode ?? "";

                var matchingLine = soLines.FirstOrDefault(l =>
                    l.SoCode == cv.SOCode
                    && l.ModelCode == cv.ModelCode
                    && l.ColorCode == cv.ColorCode
                    && (l.SpecCode == (cv.RootSpec ?? cv.SpecCode)));

                var appDate = matchingLine?.ApprovedDate;

                if (string.IsNullOrEmpty(cv.VIN))
                {
                    var key = (cv.DealerCode ?? "", cv.ModelCode ?? "", cv.SpecCode ?? "", colorExt, appDate, cv.SOCode ?? "");
                    notMapCounts[key] = notMapCounts.GetValueOrDefault(key) + 1;
                }
                else if (cv.MapVINDate >= mapVinFrom && cv.MapVINDate <= mapVinTo)
                {
                    var key = (cv.DealerCode ?? "", cv.ModelCode ?? "", cv.SpecCode ?? "", colorExt, appDate, cv.SOCode ?? "");
                    mapCounts[key] = mapCounts.GetValueOrDefault(key) + 1;
                }
            }

            var result = rows.Select(x =>
            {
                dealersByCode.TryGetValue(x.DealerCode, out var dealerRow);
                specsByCode.TryGetValue(x.SpecCode ?? "", out var specRow);
                colorsByModelColor.TryGetValue((x.ModelCode, x.ColorExtCode ?? ""), out var colorRow);
                zoneByDealer.TryGetValue(x.DealerCode, out var dzRow);
                zonesByCode.TryGetValue(dzRow?.ZoneCode ?? "", out var zoneRow);

                string? areaCodeDealer = null, areaNameDealer = null;
                if (dealerRow is not null && !string.IsNullOrEmpty(dealerRow.ProvinceCode)
                    && provincesByCode.TryGetValue(dealerRow.ProvinceCode, out var province)
                    && !string.IsNullOrEmpty(province.AreaCode)
                    && areasByCode.TryGetValue(province.AreaCode, out var areaOfProvince))
                {
                    // 🔴 nguồn: case Level=3 -> AreaRootCode, Level=2 -> AreaCode, else null.
                    areaCodeDealer = areaOfProvince.Level == 3 ? areaOfProvince.AreaRootCode
                        : areaOfProvince.Level == 2 ? areaOfProvince.AreaCode
                        : null;
                    if (!string.IsNullOrEmpty(areaCodeDealer) && areasByCode.TryGetValue(areaCodeDealer, out var areaDealer))
                        areaNameDealer = areaDealer.AreaName;
                }

                var key = (x.DealerCode ?? "", x.ModelCode ?? "", x.SpecCode ?? "", x.ColorExtCode ?? "", x.ApprovedDate, x.SOCode ?? "");
                var qNotMap = notMapCounts.TryGetValue(key, out var countNotMap) ? (decimal)countNotMap : 0m;
                var qMap = mapCounts.TryGetValue(key, out var countMap) ? (decimal)countMap : 0m;

                return new
                {
                    x.DealerCode,
                    dealerName = dealerRow?.DealerName,
                    x.ModelCode,
                    modelName = (modelsByCode.TryGetValue(x.ModelCode, out var mRow) ? mRow.ModelName : null),
                    x.SpecCode,
                    specDescription = specRow?.SpecDesc,
                    x.ColorExtCode,
                    colorExtNameVN = colorRow?.ColorExtNameVN,
                    x.Date,
                    x.ApprovedDate,
                    approvedMonth = x.ApprovedDate.HasValue ? new DateTime(x.ApprovedDate.Value.Year, x.ApprovedDate.Value.Month, 1) : (DateTime?)null,
                    x.SOCode,
                    x.QtyCanMapVIN,
                    x.Qty,
                    qtyMap = qMap,
                    qtyNotMap = qNotMap,
                    areaCodeDealer,
                    areaNameDealer,
                    htcStaffInCharge = dealerRow?.HTCStaffInCharge,
                    zoneCode = dzRow?.ZoneCode,
                    zoneName = zoneRow?.ZoneName,
                };
            }).OrderBy(r => r.DealerCode).ThenBy(r => r.ModelCode).ThenBy(r => r.SpecCode).ToList();

            return Results.Ok(new
            {
                dateFrom = from, dateTo = to, mapVinDateFrom = mapVinFrom, mapVinDateTo = mapVinTo,
                dealerCode = dealer, zoneCode = zone,
                count = result.Count, rows = result,
                scopeNote = "CHI port nhanh DOC/tim kiem (FrmRptEstimateDeliveryPlan.cs:322). Nhanh 'Tinh bao cao' " +
                    "(reportService.DMS40_Rpt_EstimateDeliveryPlan() khong tham so, :470) la mot cluster KHAC, KHONG dong toi. " +
                    "Auto_EstimateDeliveryPlan_Get (:482) DA PORT tai #B147, khong lam lai.",
                hiddenInnerZoneFilterNote = "Nguon 'left join Mst_DealerZone ... and mdz.FlagActive=1' trong WHERE " +
                    "la INNER AN: dai ly KHONG co Mst_DealerZone dang hieu luc se BIEN MAT khoi bao cao du khong loc zoneCode.",
                debtNote = "ĐÃ TRẢ NỢ: modelName lấy từ CarModelStd; QtyMap và QtyNotMap đã được tính toán 1:1 theo chuỗi Car_Car (CarVinMaster) ⋈ Ord_SalesOrderDetail (SalesOrderLine) ⋈ Mst_CarColor theo đúng RptSQLQuery.cs:12284-12554.",
            });
        }).RequireAuthorization();
    }
}

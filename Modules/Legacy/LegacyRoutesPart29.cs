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
            if (dto.EffectiveDate is null) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n EffectiveDate." });
            if (dto.DiscountPercent < 0 || dto.PenaltyPercent < 0) return Results.BadRequest(new { error = "ErrHTC.PaymentGuaranteeCreate_InvalidDiscountPercent", message = "Tá»‰ lá»‡ chiáº¿t kháº¥u/pháº¡t khĂ´ng há»£p lá»‡." });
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


        // audit 2026-09-03: btnDelDb_Click gá»‘c Ä‘Ă¡nh dáº¥u dĂ²ng DELETE rá»“i gá»™p vĂ o Apply â€” port trÆ°á»›c thiáº¿u hoĂ n toĂ n thao tĂ¡c xoĂ¡.
        app.MapDelete("/api/discounts/{effectiveDate}", async (DateTime effectiveDate, AppDbContext db, ITenantContext t) =>
        {
            var ed = effectiveDate.Date;
            var d = await db.Discounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.EffectiveDate == ed);
            if (d is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstDiscountNotFound", effectiveDate = ed });
            db.Discounts.Remove(d);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = ed });
        }).RequireAuthorization();


        // ===== Xe kho báº£o dÆ°á»¡ng gia háº¡n (StoF_MaintainMain â€” port 1:1 FrmMaintenanceWarehouse) =====
        // â›” #B06 Há»¢P NHáº¤T THá»°C THá»‚ SONG TRĂ™NG (ca sau #56 `RD_ReqInvoice`, #60 `Sto_DlvMinutes`):
        //    cá»¥m nĂ y trÆ°á»›c Ä‘Ă¢y ghi vĂ o `MaintainExt` RIĂNG, trong khi `StoFMaintainMain` cÅ©ng port
        //    **cĂ¹ng báº£ng nguá»“n `StoF_MaintainMain`**. Giá»¯ `StoFMaintainMain` (Ä‘Ăºng khoĂ¡ + cĂ³ `MtnStatusMain`,
        //    `UserCodeMtn`, kho Ä‘áº§u/hiá»‡n táº¡i) vĂ  mang trá»n nhĂ³m `MtnExt*` sang. `MaintainExt` NGÆ¯NG ghi.
        // Trace twin LIVE: `btnSave_Click` â†’ `MaintenanceService.StoF_MaintainMain_UpdMtnExtIn` â†’ WS
        //   (`WSHTC.asmx.cs:16546`) â†’ **`_biz.StoF_MaintainMain_UpdMtnExtIn_New20181115`**
        //   (`BizHTC.StorageFG.Frm.cs:2139`); `btnOutWarehouse_Click` â†’ `â€¦_UpdMtnExtOut_New20181115` (:2414).
        //   Báº£n CHáº¾T: `Delete.BizHTC.Report.cs:160877/161149` (WS khĂ´ng gá»i).
        app.MapGet("/api/maintext", async (AppDbContext db, ITenantContext t, string? status, string? storage, string? sfMtnNo) =>
        {
            var q = db.StoFMaintainMains.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(m => m.MtnExtStatusMain == status);
            // Nguá»“n `StoF_MaintainMain_Get(cboStorage)` lá»c theo KHO HIá»†N Táº I cá»§a xe.
            if (!string.IsNullOrWhiteSpace(storage)) q = q.Where(m => m.StorageCodeCurrent == storage);
            if (!string.IsNullOrWhiteSpace(sfMtnNo)) q = q.Where(m => m.SfMtnNo == sfMtnNo);
            var rows = await q.OrderByDescending(m => m.Id).Take(500).AsNoTracking().ToListAsync();
            var slipNos = rows.Select(r => r.SfMtnNo).Distinct().ToList();
            // đŸ”´ Luáº­t HIá»‚N THá» cá»§a nguá»“n (`FrmMaintenanceWarehouse.cs:99`): `MtnExtStartDTime` bá»‹ GHI ÄĂˆ báº±ng
            //    `APPROVEEVALDATETIME` cá»§a phiáº¿u báº£o trĂ¬ cĂ¹ng `SF_MtnNo` â€” KHĂ”NG pháº£i giá» báº¥m nĂºt.
            var slips = await db.StoFMaintains.Where(s => s.OrgId == t.OrgId && slipNos.Contains(s.SfMtnNo))
                .Select(s => new { s.SfMtnNo, s.ApproveEvalDateTime }).ToListAsync();
            var items = rows.Select(m => new
            {
                sfMtnNo = m.SfMtnNo, vin = m.VIN, m.MtnTp, m.ModelCode,
                m.StorageCodeInit, m.StorageCodeCurrent, m.UserCodeMtn, m.UserCodeMtnExt,
                mtnExtStartDTime = slips.FirstOrDefault(s => s.SfMtnNo == m.SfMtnNo)?.ApproveEvalDateTime ?? m.MtnExtStartDTime,
                mtnExtStartDTimeStored = m.MtnExtStartDTime,     // giĂ¡ trá»‹ THáº¬T trong DB, tĂ¡ch khá»i giĂ¡ trá»‹ hiá»ƒn thá»‹
                m.MtnExtEndDTime, m.MtnExtRemark,
                // rá»—ng â‡’ Ă©p "NG" (FrmMaintenanceWarehouse.cs:95-96)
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
            if (string.IsNullOrWhiteSpace(dto.Vin)) return Results.BadRequest(new { error = "Cáº§n Vin." });
            if (string.IsNullOrWhiteSpace(dto.SfMtnNo)) return Results.BadRequest(new { error = "Cáº§n SfMtnNo â€” nguá»“n khoĂ¡ theo cáº·p (SF_MtnNo, VIN)." });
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
            // `gvMaintenanceWarehouse_ShowingEditor` chá»‰ cho sá»­a tay 3 cá»™t: UserCodeMtnExt / MtnExtStatusMain / MtnExtRemark.
            m.MtnExtRemark = dto.MtnExtRemark; m.UserCodeMtnExt = dto.UserCodeMtnExt;
            m.LogLUDateTime = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { m.SfMtnNo, vin = m.VIN, status = m.MtnExtStatusMain });
        }).RequireAuthorization();


        // VĂ o (MtnExtIn) / Ra (MtnExtOut) báº£o dÆ°á»¡ng gia háº¡n â€” port guard cá»§a
        // `StoF_MaintainMain_UpdMtnExtIn_New20181115` (:2244-2263) vĂ  `â€¦Outâ€¦` (:2515-2536).
        app.MapPost("/api/maintext/{vin}/{action}", async (string vin, string action, MaintExtActionDto? dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("in" or "out")) return Results.BadRequest(new { error = "action = in|out" });
            vin = vin.Trim().ToUpperInvariant();
            var no = (dto?.SfMtnNo ?? "").Trim().ToUpperInvariant();
            if (no.Length == 0) return Results.BadRequest(new { error = "Cáº§n SfMtnNo â€” nguá»“n khoĂ¡ theo cáº·p (SF_MtnNo, VIN)." });
            var m = await db.StoFMaintainMains.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SfMtnNo == no && x.VIN == vin);
            // `StoF_MaintainMain_CheckDB(..., strFlagExistToCheck = Flag.Yes)`
            if (m is null) return Results.NotFound(new { sfMtnNo = no, vin });
            // `strMtnStatusMainToCheck = TConst.MtnStatus.Approve` â‡’ chá»‰ dĂ²ng Ä‘Ă£ DUYá»†T báº£o trĂ¬ ("A").
            if (m.MtnStatusMain != "A") return Results.BadRequest(new { error = "DĂ²ng báº£o trĂ¬ chÆ°a duyá»‡t (MtnStatusMain pháº£i = 'A')." });
            // `strAfterMtnStatusMainToCheck = TConst.Flag.Inactive` â‡’ tráº¡ng thĂ¡i SAU báº£o trĂ¬ pháº£i = "0".
            if ((m.AfterMtnStatusMain ?? "0") != "0") return Results.BadRequest(new { error = "AfterMtnStatusMain pháº£i = '0'." });
            // đŸ”´ Cáº¢ HAI hĂ m (In láº«n Out) Ä‘á»u nĂ©m `â€¦_UpdMtnExtOut_InvalidMtnExtEndDTime` khi DB **Ä‘Ă£ cĂ³** `MtnExtEndDTime`.
            if (m.MtnExtEndDTime is not null)
                return Results.BadRequest(new { error = $"Xe Ä‘Ă£ cĂ³ ngĂ y ra báº£o dÆ°á»¡ng gia háº¡n ({m.MtnExtEndDTime:yyyy-MM-dd}) â€” khĂ´ng thao tĂ¡c tiáº¿p Ä‘Æ°á»£c." });

            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            if (action == "in")
            {
                if (m.MtnExtStatusMain == "IN") return Results.BadRequest(new { error = "Xe Ä‘ang trong BD gia háº¡n." });
                m.MtnExtStatusMain = "IN";
                // Nguá»“n nháº­n má»‘c tá»« LÆ¯á»I (client) chá»© khĂ´ng tá»± Ä‘áº·t; khĂ´ng gá»­i thĂ¬ láº¥y `now`.
                m.MtnExtStartDTime = dto?.MtnExtStartDTime ?? now;
                m.MtnExtEndDTime = null;
            }
            else
            {
                if (m.MtnExtStatusMain != "IN") return Results.BadRequest(new { error = "Xe chÆ°a vĂ o BD gia háº¡n (IN)." });
                m.MtnExtStatusMain = "OUT";
                m.MtnExtEndDTime = dto?.MtnExtEndDTime ?? now;
            }
            if (!string.IsNullOrWhiteSpace(dto?.UserCodeMtnExt)) m.UserCodeMtnExt = dto!.UserCodeMtnExt;
            if (!string.IsNullOrWhiteSpace(dto?.MtnExtRemark)) m.MtnExtRemark = dto!.MtnExtRemark;
            // 7 cá»™t cá»§a `zzB_Update_StoF_MaintainMain_ClauseSet_zzE` (:2325-2333) â€” LogLU* náº±m trong Ä‘Ă³.
            m.LogLUDateTime = now; m.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { m.SfMtnNo, vin = m.VIN, status = m.MtnExtStatusMain, m.MtnExtStartDTime, m.MtnExtEndDTime, m.UserCodeMtnExt, m.LogLUDateTime, m.LogLUBy });
        }).RequireAuthorization();


        // ===== Báº£o dÆ°á»¡ng xe tá»“n kho theo ká»³ (VIN_MaintainPeriodHist â€” port 1:1 FrmMaintenanceHistory) =====
        app.MapGet("/api/carmaintenances", async (AppDbContext db, ITenantContext t, string? vin, string? type, string? storage) =>
        {
            var q = db.CarMaintenances.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(m => m.Vin.Contains(vin.ToUpper()));
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(m => m.MtnType == type);
            if (!string.IsNullOrWhiteSpace(storage)) q = q.Where(m => m.StorageCode == storage);
            var items = await q.OrderByDescending(m => m.Id).Take(1000).Select(m => new
            { m.Vin, m.StorageCode, m.ModelCode, m.MtnType, m.RefNo, m.MtnTimes, m.MtnDate, m.MtnNextDate, m.UserCode, m.Remark, m.CreatedAt }).ToListAsync();   // #1302 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Ghi 1 láº§n báº£o dÆ°á»¡ng; MtnTimes = láº§n thá»© n theo VIN+loáº¡i; MtnNextDate = MtnDate + chu ká»³ (máº·c Ä‘á»‹nh 90 ngĂ y)
        app.MapPost("/api/carmaintenances", async (CarMtnDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.Vin)) return Results.BadRequest(new { error = "Cáº§n Vin." });
            // đŸ”´ #B08 Tá»ª Vá»°NG THáº¬T cá»§a cá»™t `RefType` = **`TConst.RefTypeMtn`** (`Const.Main.StorageFG.1.cs:20-28`),
            //    Báº¢Y giĂ¡ trá»‹, hai trong Ä‘Ă³ nguá»“n viáº¿t SAI CHĂNH Táº¢ vĂ  pháº£i giá»¯ nguyĂªn:
            //      MAINTAINANCE Â· MANTAINNACEEXT Â· PACKINGLIST Â· DELIVERYORDER Â· RETRIEVE Â· REARRAGE Â· REARRAGECB
            //    Port cÅ© chá»‰ nháº­n `MAINTAINANCE|EXT` â€” **"EXT" lĂ  mĂ£ Bá»A**, khĂ´ng cĂ³ trong háº±ng nguá»“n.
            //    Giá»¯ "EXT" lĂ m ALIAS há»£p lá»‡ á»Ÿ Äáº¦U VĂ€O (dá»¯ liá»‡u cÅ© Ä‘Ă£ ghi) nhÆ°ng chuáº©n hoĂ¡ vá» GIĂ TRá» THáº¬T khi ghi.
            var type = string.IsNullOrWhiteSpace(dto.MtnType) ? "MAINTAINANCE" : dto.MtnType.Trim().ToUpperInvariant();
            if (type == "EXT") type = "MANTAINNACEEXT";
            var mtnRefTypes = new[] { "MAINTAINANCE", "MANTAINNACEEXT", "PACKINGLIST", "DELIVERYORDER", "RETRIEVE", "REARRAGE", "REARRAGECB" };
            if (!mtnRefTypes.Contains(type))
                return Results.BadRequest(new { error = "MtnType pháº£i thuá»™c TConst.RefTypeMtn: " + string.Join(" | ", mtnRefTypes) });
            var vin = dto.Vin.Trim().ToUpperInvariant();
            var lastTimes = await db.CarMaintenances.Where(m => m.OrgId == t.OrgId && m.Vin == vin && m.MtnType == type)
                .Select(m => (int?)m.MtnTimes).MaxAsync() ?? 0;
            var mtnDate = dto.MtnDate ?? DateTime.Now;
            // đŸ”´ Chu ká»³ máº·c Ä‘á»‹nh cá»§a nguá»“n lĂ  **15 ngĂ y** (`TConst.StorageMtnVINFG.Default_QtyDateMtn`,
            //    `Const.Main.StorageFG.1.cs:10`), KHĂ”NG pháº£i 90 â€” 90 lĂ  con sá»‘ port cÅ© tá»± Ä‘áº·t.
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


        // Sá»­a hĂ ng loáº¡t lĂ½ do/mĂ´ táº£ lá»‹ch sá»­ cĂ´ng tĂ¡c (port 1:1 FrmQuanLyLSCongTac, 2010.HTC/Admin/Product)
        app.MapPost("/api/dlsalesmen/workhistory", async (DlWorkHistoryDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.SMCode)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Dá»¯ liá»‡u khĂ´ng thay Ä‘á»•i!" });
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
                return Results.BadRequest(new { error = "Cáº§n SMCode vĂ  SMName." });
            var code = dto.SMCode.Trim().ToUpperInvariant();
            var s = await db.DlSalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SMCode == code);
            if (s is null) { s = new DlSalesMan { OrgId = t.OrgId, SMCode = code }; db.DlSalesMen.Add(s); }
            s.SMName = dto.SMName; s.DealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            s.SMGender = dto.Sex; s.DateOfBirth = dto.DateOfBirth; s.SMPhoneNo = dto.PhoneNo; s.IdentityCardNo = dto.IdentityCardNo;   // #204: cá»™t Ä‘Ăºng nguá»“n SMGender/SMPhoneNo
            if (!string.IsNullOrWhiteSpace(dto.SMStatus))
            {
                var st = dto.SMStatus.Trim().ToUpperInvariant();
                if (!_smStatuses.Contains(st)) return Results.BadRequest(new { error = "SMStatus = THUVIEC|CHINGTHUC|CTVIEN|NGHIVIEC" });
                s.SMStatus = st;
            }
            // audit 2026-09-03: guard Ä‘Ăºng nguá»“n FrmMngSalesManHTC.btnImportExcel_Click
            if (!string.IsNullOrWhiteSpace(dto.BDHStatus) && dto.BDHStatus != "CHALLENGE" && dto.BDHStatus != "APPOINT")
                return Results.BadRequest(new { error = "Tráº¡ng thĂ¡i BÄH trong excel khĂ´ng há»£p lá»‡!" });
            if (dto.ChallengeStartDate is not null && dto.ChallengeEndDate is not null && dto.ChallengeStartDate > dto.ChallengeEndDate)
                return Results.BadRequest(new { error = "NgĂ y káº¿t thĂºc thá»­ thĂ¡ch trong excel trÆ°á»›c ngĂ y báº¯t Ä‘áº§u thá»­ thĂ¡ch!" });
            if (!string.IsNullOrWhiteSpace(dto.QualityRank) && dto.QualityRank != "LV0" && dto.QualityRank != "LV1" && dto.QualityRank != "LV2" && dto.QualityRank != "LV3")
                return Results.BadRequest(new { error = "Xáº¿p loáº¡i cháº¥t lÆ°á»£ng trong excel khĂ´ng há»£p lá»‡!" });
            if (!string.IsNullOrWhiteSpace(dto.AccountHTA) && dto.AccountHTA != "1" && dto.AccountHTA != "0")
                return Results.BadRequest(new { error = "TĂ i khoáº£n HTA trong excel khĂ´ng há»£p lá»‡!" });
            s.BDHStatus = dto.BDHStatus; s.ChallengeStartDate = dto.ChallengeStartDate; s.ChallengeEndDate = dto.ChallengeEndDate;
            s.QualityRank = dto.QualityRank; s.AccountHTA = dto.AccountHTA;
            s.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { s.SMCode, s.SMName, s.SMStatus, s.SMHyundaiCode });
        }).RequireAuthorization();


        // Duyá»‡t = cáº¥p mĂ£ Hyundai. audit 2026-09-03: KHĂ”NG láº§n Ä‘Æ°á»£c nguá»“n tháº­t cho tĂ­nh nÄƒng "duyá»‡t cáº¥p mĂ£" â€”
        // FrmMngSalesManApproved.cs (Ä‘Ă£ Ä‘á»c trá»n) thá»±c ra chá»‰ lĂ  mĂ n bĂ¡o cĂ¡o Ä‘á»c-chá»‘t-thĂ¡ng (read-only), khĂ´ng cĂ³
        // nĂºt/logic duyá»‡t nĂ o; FrmMngSalesManHTC.cs (Ä‘Ă£ Ä‘á»c trá»n) cÅ©ng khĂ´ng cĂ³. SMHyundaiCode tháº­t ra Ä‘Æ°á»£c SINH Tá»° Äá»˜NG
        // lĂºc táº¡o má»›i NV (FrmCreateSalesMan.GetSequenceGetForSMHyundaiCode), khĂ´ng pháº£i cáº¥p sau qua bÆ°á»›c duyá»‡t riĂªng.
        // Giá»¯ nguyĂªn endpoint nĂ y nhÆ° 1 tĂ­nh nÄƒng Ä‘Æ¡n giáº£n hoĂ¡ há»£p lĂ½ (khĂ´ng xoĂ¡ vĂ¬ khĂ´ng cĂ³ báº±ng chá»©ng nĂ³ SAI, chá»‰ lĂ 
        // KHĂ”NG XĂC MINH ÄÆ¯á»¢C nguá»“n) â€” khĂ´ng suy diá»…n thĂªm, khĂ´ng tá»± tin Ä‘Ă¢y lĂ  "khá»›p 1:1".
        app.MapPost("/api/dlsalesmen/{code}/grant", async (string code, DlGrantDto dto, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var s = await db.DlSalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SMCode == code);
            if (s is null) return Results.NotFound(new { code });
            if (string.IsNullOrWhiteSpace(dto.SMHyundaiCode)) return Results.BadRequest(new { error = "Cáº§n SMHyundaiCode Ä‘á»ƒ duyá»‡t." });
            if (!string.IsNullOrEmpty(s.SMHyundaiCode)) return Results.BadRequest(new { error = $"NV Ä‘Ă£ cĂ³ mĂ£ Hyundai {s.SMHyundaiCode}." });
            s.SMHyundaiCode = dto.SMHyundaiCode.Trim().ToUpperInvariant();
            if (s.SMStatus == "THUVIEC") s.SMStatus = "CHINGTHUC";   // duyá»‡t â†’ chuyá»ƒn chĂ­nh thá»©c
            s.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { s.SMCode, s.SMHyundaiCode, s.SMStatus });
        }).RequireAuthorization();


        // Äá»•i tráº¡ng thĂ¡i lĂ m viá»‡c (vd nghá»‰ viá»‡c)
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


        // ===== Vi pháº¡m NVBH (HR_SalesManViolate â€” port 1:1 FrmCreateSalesManViolate/FrmMngSalesManViolate) =====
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
            { v.SalesManCode, v.SalesManName, v.DealerCode, v.ViolateTypeId, ViolateTypeName = vTypeMap.TryGetValue(v.ViolateTypeId ?? "", out var vtName) ? vtName : null, v.ViolateNumber, v.ViolateDateStart, v.ViolateDateEnd, v.SMType, SMTypeName = ResolveSMTypeName(v), v.SmDateOfBirth, v.Remark, v.CreatedAt, v.IdentityCardNo, v.PhoneNo }).ToList();   // #1238 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/smviolates", async (SmViolateDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SalesManCode) || string.IsNullOrWhiteSpace(dto.ViolateTypeId))
                return Results.BadRequest(new { error = "Cáº§n SalesManCode vĂ  ViolateTypeId." });
            if (string.IsNullOrWhiteSpace(dto.ViolateDateStart.ToString()))
                return Results.BadRequest(new { error = "Cáº§n ViolateDateStart." });
            // Guard: ViolateDateEnd báº¯t buá»™c khi loáº¡i "TT" (táº¡m thá»i) â€” FrmCreateSalesManViolate line 249
            if (dto.ViolateTypeId.Trim().ToUpperInvariant() == "TT" && dto.ViolateDateEnd == null)
                return Results.BadRequest(new { error = "ViolateDateEnd báº¯t buá»™c khi ViolateTypeId=TT (táº¡m thá»i)." });
            var sm = dto.SalesManCode.Trim().ToUpperInvariant();
            // Guard: NV Ä‘Ă£ bá»‹ "VV" (vÄ©nh viá»…n) â†’ block â€” FrmCreateSalesManViolate line 275
            var hasVV = await db.SalesManViolates.AnyAsync(v => v.OrgId == t.OrgId && v.SalesManCode == sm && v.ViolateTypeId == "VV");
            if (hasVV) return Results.BadRequest(new { error = "NhĂ¢n viĂªn Ä‘Ă£ bá»‹ cáº¥m bĂ¡n hĂ ng/tuyá»ƒn dá»¥ng vÄ©nh viá»…n (VV)." });
            // ViolateNumber = láº§n vi pháº¡m thá»© n cá»§a NV nĂ y (auto +1 nhÆ° FrmCreateSalesManViolate)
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


        // ===== Tá»“n/gĂ¡n thiáº¿t bá»‹ GPS â†” VIN (Sto_StoBalanceGPS â€” port 1:1 FrmMngSto_StoBalanceGPS + FrmUnmapThietBi) =====
        app.MapGet("/api/gpsbalance", async (AppDbContext db, ITenantContext t, string? status, string? dealer, string? vin, string? device) =>
        {
            var q = db.GpsBalances.Where(g => g.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(g => g.Status == status);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(g => g.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(g => g.Vin != null && g.Vin.Contains(vin.ToUpper()));
            if (!string.IsNullOrWhiteSpace(device)) q = q.Where(g => g.GpsDvNo.Contains(device.ToUpper()));
            var items = await q.OrderByDescending(g => g.Id).Take(1000).Select(g => new
            { g.GpsDvNo, g.Vin, g.DealerCode, g.DealerName, g.Address, g.StorageCode, g.MapVINDateTime, g.Status,
              // #138: ba trá»¥c tráº¡ng thĂ¡i tháº­t cá»§a Sto_StoBalanceGPS.
              g.BlockStatus, g.InStatus, g.MapStatus }).ToListAsync();
            return Results.Ok(new { count = items.Count, mapped = items.Count(x => x.Status == "Mapped"), items });
        }).RequireAuthorization();


        // Gáº¯n thiáº¿t bá»‹ GPS lĂªn VIN
        app.MapPost("/api/gpsbalance/map", async (GpsMapDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.GpsDvNo) || string.IsNullOrWhiteSpace(dto.Vin))
                return Results.BadRequest(new { error = "Cáº§n GpsDvNo vĂ  Vin." });
            var dv = dto.GpsDvNo.Trim().ToUpperInvariant();
            var vin = dto.Vin.Trim().ToUpperInvariant();
            // 1 VIN chá»‰ gáº¯n 1 thiáº¿t bá»‹ Ä‘ang hoáº¡t Ä‘á»™ng; 1 thiáº¿t bá»‹ chá»‰ gáº¯n 1 VIN
            var vinBusy = await db.GpsBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Status == "Mapped" && x.Vin == vin && x.GpsDvNo != dv);
            if (vinBusy is not null) return Results.BadRequest(new { error = $"VIN {vin} Ä‘Ă£ gáº¯n thiáº¿t bá»‹ {vinBusy.GpsDvNo}." });
            var g = await db.GpsBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GpsDvNo == dv);
            if (g is null) { g = new GpsBalance { OrgId = t.OrgId, GpsDvNo = dv }; db.GpsBalances.Add(g); }
            g.Vin = vin; g.DealerCode = dto.DealerCode; g.DealerName = dto.DealerName; g.Address = dto.Address; g.StorageCode = dto.StorageCode;
            g.MapVINDateTime = DateTime.Now; g.Status = "Mapped";
            g.MapStatus = "1";   // #138: trá»¥c MapStatus cá»§a Sto_StoBalanceGPS, Ä‘á»™c láº­p vá»›i InStatus/BlockStatus
            // ghi lá»‹ch sá»­ (Sto_StoTransactionGPS): má»Ÿ 1 giao dá»‹ch gáº¯n má»›i
            db.GpsTransactions.Add(new GpsTransaction { OrgId = t.OrgId, Vin = vin, GpsDvNo = dv, VINAddress = dto.Address, MapDateTime = DateTime.Now });
            await db.SaveChangesAsync();
            return Results.Ok(new { g.GpsDvNo, g.Vin, status = g.Status });
        }).RequireAuthorization();


        // Gá»¡ map thiáº¿t bá»‹ (FrmUnmapThietBi)
        app.MapPost("/api/gpsbalance/{device}/unmap", async (string device, AppDbContext db, ITenantContext t) =>
        {
            device = device.Trim().ToUpperInvariant();
            var g = await db.GpsBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GpsDvNo == device);
            if (g is null) return Results.NotFound(new { device });
            if (g.Status != "Mapped") return Results.BadRequest(new { error = "Thiáº¿t bá»‹ chÆ°a gáº¯n VIN." });
            // Ä‘Ă³ng giao dá»‹ch gáº¯n Ä‘ang má»Ÿ (set UnMapDateTime) trÆ°á»›c khi xoĂ¡ VIN khá»i balance
            var openTx = await db.GpsTransactions.Where(x => x.OrgId == t.OrgId && x.GpsDvNo == device && x.Vin == g.Vin && x.UnMapDateTime == null)
                .OrderByDescending(x => x.Id).FirstOrDefaultAsync();
            if (openTx is not null) openTx.UnMapDateTime = DateTime.Now;
            g.Status = "Unmapped"; g.Vin = null; g.MapVINDateTime = null;
            g.MapStatus = "0";   // #138: gá»¡ khá»i xe â€” KHĂ”NG Ä‘á»¥ng InStatus (thiáº¿t bá»‹ váº«n á»Ÿ nguyĂªn tráº¡ng thĂ¡i kho)
            await db.SaveChangesAsync();
            return Results.Ok(new { g.GpsDvNo, status = g.Status });
        }).RequireAuthorization();


        // ===== Lá»‹ch sá»­ gáº¯n/gá»¡ GPS theo VIN (Sto_StoTransactionGPS â€” port 1:1 FrmMngVinHistoryMap) =====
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


        // ===== Phiáº¿u xuáº¥t kho thiáº¿t bá»‹ GPS (StoF_GPSOut â€” port 1:1 FrmStoF_GPSOut/FrmMngStoF_GPSOut) =====
        app.MapGet("/api/gpsouts", async (AppDbContext db, ITenantContext t, string? storage) =>
        {
            var q = db.GpsOuts.Where(g => g.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(storage)) q = q.Where(g => g.StorageCode == storage);
            var items = await q.OrderByDescending(g => g.Id).Take(500).Select(g => new
            {
                g.SFGPSOutNo, g.StorageCode, g.UserCodeReceived, g.Remark, g.CreatedAt,
                // #138 parity StoF_GPSOut.
                g.GPSOutStatus, g.CreateBy, g.LUDateTime, g.LUBy, g.ApproveDateTime, g.ApproveBy, g.LogLUDateTime, g.LogLUBy,
                devices = db.GpsOutDetails.Count(d => d.OrgId == t.OrgId && d.OutId == g.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // POST /api/gpsouts/calc (TĂ­nh toĂ¡n thá»­ trÆ°á»›c khi lÆ°u - Cáº£nh bĂ¡o xuáº¥t kho theo tuáº§n tá»± FIFO)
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
                warning = string.IsNullOrEmpty(list_GPSBoxNo) ? null : $"LÆ°u Ă½ pháº£i xuáº¥t kho theo tuáº§n tá»± (FIFO). Há»™p GPS: {list_GPSBoxNo} cáº§n xuáº¥t trÆ°á»›c."
            });
        }).RequireAuthorization();


        app.MapPost("/api/gpsouts", async (GpsOutDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.StorageCode)) return Results.BadRequest(new { error = "Cáº§n StorageCode (kho GPS)." });
            var devs = (dto.Devices ?? new List<GpsInDevDto>()).Where(d => !string.IsNullOrWhiteSpace(d.GpsDvNo)).ToList();
            if (devs.Count == 0) return Results.BadRequest(new { error = "Cáº§n Ă­t nháº¥t 1 thiáº¿t bá»‹ GPS." });
            var dupe = devs.GroupBy(d => d.GpsDvNo.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"Thiáº¿t bá»‹ {dupe.Key} bá»‹ trĂ¹ng!" });
            // đŸ”´ #138 port guard nguá»“n (â€¦Frm.cs:4502-4560): xuáº¥t kho Ä‘Ă²i thiáº¿t bá»‹ Ä‘ang TRONG KHO vĂ  CHÆ¯A gáº¯n xe
            //    (`@strInStatus = Flag.Active`, `@strMapStatus = Flag.Inactive`).
            var storageOut = dto.StorageCode.Trim().ToUpperInvariant();
            foreach (var d in devs)
            {
                var dv = d.GpsDvNo.Trim().ToUpperInvariant();
                var bal = await db.GpsBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GpsDvNo == dv && x.StorageCode == storageOut);
                if (bal is null) return Results.BadRequest(new { error = $"Thiáº¿t bá»‹ {dv} khĂ´ng cĂ³ trong tá»“n kho {storageOut}." });
                if (bal.BlockStatus != "0") return Results.BadRequest(new { error = $"Thiáº¿t bá»‹ {dv} Ä‘ang bá»‹ khoĂ¡." });
                if (bal.InStatus != "1") return Results.BadRequest(new { error = $"Thiáº¿t bá»‹ {dv} khĂ´ng cĂ²n trong kho." });
                if (bal.MapStatus != "0") return Results.BadRequest(new { error = $"Thiáº¿t bá»‹ {dv} Ä‘ang gáº¯n trĂªn xe." });
            }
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
                // xuáº¥t kho = gáº¯n lĂªn xe â†’ Ä‘Ă¡nh dáº¥u MapStatus='1' trĂªn tá»“n nháº­p náº¿u cĂ³
                var inDtl = await db.GpsInDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GpsDvNo == d.GpsDvNo.Trim().ToUpperInvariant());
                if (inDtl is not null) inDtl.MapStatus = "1";
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { h.SFGPSOutNo, h.StorageCode, status = h.GPSOutStatus, devices = devs.Count, List_GPSBoxNo = "" });
        }).RequireAuthorization();


        app.MapGet("/api/gpsouts/{no}/devices", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.GpsOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SFGPSOutNo == no);
            if (h is null) return Results.NotFound(new { no });
            var devices = await db.GpsOutDetails.Where(d => d.OrgId == t.OrgId && d.OutId == h.Id)
                .Select(d => new { d.GpsDvNo, d.GpsBoxNo, d.MapStatus, d.GPSOutStatusDtl, d.Remark, d.LogLUDateTime, d.LogLUBy }).ToListAsync();
            return Results.Ok(new { h.SFGPSOutNo, h.StorageCode, h.UserCodeReceived, h.Remark, status = h.GPSOutStatus, h.CreatedAt, h.CreateBy,
                h.LUDateTime, h.LUBy, h.ApproveDateTime, h.ApproveBy, h.LogLUDateTime, h.LogLUBy, count = devices.Count, devices });   // #1416 Â§12
        }).RequireAuthorization();


        // #5581 â€” Äá»‹a Ä‘iá»ƒm nháº­n xe cá»§a Ä‘áº¡i lĂ½ (Mst_PointRegis â€” port 1:1 FrmMst_PointRegis). Nguá»“n chá»‰ cĂ³ 3 thao
        // tĂ¡c tĂ¡ch biá»‡t: Create (nháº­p Excel, má»i cá»™t), Update (CHá»ˆ sá»­a FlagActive, `objFtColsUpd` build Ä‘Ăºng 1
        // cá»™t â€” toáº¡ Ä‘á»™/tĂªn/Ä‘áº¡i lĂ½ Báº¤T BIáº¾N sau khi táº¡o), Delete. Port cÅ© gá»™p thĂ nh 1 POST upsert cho phĂ©p sá»­a
        // Má»ŒI cá»™t cá»§a báº£n ghi Ä‘Ă£ tá»“n táº¡i â€” sai ngá»¯ nghÄ©a, tĂ¡ch láº¡i Ä‘Ăºng 3 route.
        app.MapGet("/api/pointregis", async (AppDbContext db, ITenantContext t, string? dealer, string? flagActive) =>
        {
            var q = db.PointRegises.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(p => p.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(p => p.FlagActive == flagActive);
            var items = await q.OrderBy(p => p.PointRegisCode).Take(1000)
                .Select(p => new { p.PointRegisCode, p.DealerCode, p.PointRegisName, p.MapLatitude, p.MapLongitude, p.Radius, p.FlagActive }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Mst_PointRegis_Create â€” chá»‰ táº¡o má»›i (nháº­p Excel); mĂ£ Ä‘Ă£ tá»“n táº¡i thĂ¬ tá»« chá»‘i, KHĂ”NG Ă¢m tháº§m ghi Ä‘Ă¨.
        app.MapPost("/api/pointregis", async (PointRegisDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.PointRegisCode) || string.IsNullOrWhiteSpace(dto.DealerCode))
                return Results.BadRequest(new { error = "Cáº§n PointRegisCode vĂ  DealerCode." });
            var code = dto.PointRegisCode.Trim().ToUpperInvariant();
            if (await db.PointRegises.AnyAsync(x => x.OrgId == t.OrgId && x.PointRegisCode == code))
                return Results.BadRequest(new { error = $"MĂ£ Ä‘á»‹a Ä‘iá»ƒm {code} Ä‘Ă£ tá»“n táº¡i â€” chá»‰ sá»­a Ä‘Æ°á»£c FlagActive qua /api/pointregis/toggle-active." });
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


        // Mst_PointRegis_Update â€” CHá»ˆ sá»­a FlagActive, Ä‘Ăºng theo objFtColsUpd cá»§a nguá»“n.
        app.MapPost("/api/pointregis/toggle-active", async (PointRegisToggleDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.PointRegisCode ?? "").Trim().ToUpperInvariant();
            var p = await db.PointRegises.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PointRegisCode == code);
            if (p is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ Ä‘á»‹a Ä‘iá»ƒm {code}." });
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
            if (p is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ Ä‘á»‹a Ä‘iá»ƒm {code}." });
            db.PointRegises.Remove(p);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        // ===== Phiáº¿u nháº­p kho thiáº¿t bá»‹ GPS (StoF_GPSIn â€” port 1:1 FrmStoF_GPSIn/FrmMngStoF_GPSIn) =====
        app.MapGet("/api/gpsins", async (AppDbContext db, ITenantContext t, string? storage) =>
        {
            var q = db.GpsIns.Where(g => g.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(storage)) q = q.Where(g => g.StorageCode == storage);
            var items = await q.OrderByDescending(g => g.Id).Take(500).Select(g => new
            {
                g.SFGPSInNo, g.GpsInType, g.StorageCode, g.Remark, g.CreatedAt,
                // #138 parity StoF_GPSIn: trá»¥c duyá»‡t + tráº¡ng thĂ¡i phiáº¿u.
                g.GPSInStatus, g.CreateBy, g.LUDateTime, g.LUBy, g.ApproveDateTime, g.ApproveBy, g.LogLUDateTime, g.LogLUBy,
                devices = db.GpsInDetails.Count(d => d.OrgId == t.OrgId && d.InId == g.Id),
                mapped = db.GpsInDetails.Count(d => d.OrgId == t.OrgId && d.InId == g.Id && d.MapStatus == "1")
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/gpsins", async (GpsInDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.StorageCode)) return Results.BadRequest(new { error = "Cáº§n StorageCode (kho GPS)." });
            var devs = (dto.Devices ?? new List<GpsInDevDto>()).Where(d => !string.IsNullOrWhiteSpace(d.GpsDvNo)).ToList();
            if (devs.Count == 0) return Results.BadRequest(new { error = "Cáº§n Ă­t nháº¥t 1 thiáº¿t bá»‹ GPS." });
            var dupe = devs.GroupBy(d => d.GpsDvNo.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"Thiáº¿t bá»‹ {dupe.Key} bá»‹ trĂ¹ng!" });
            // đŸ”´ #138 port guard nguá»“n (BizHTC.StorageFG.Frm.cs:3020-3047): loáº¡i nháº­p ráº½ HAI nhĂ¡nh kiá»ƒm tra tá»“n.
            var inType = (dto.GpsInType ?? "").Trim().ToUpperInvariant();
            if (inType is not ("FIRST_IN" or "RE_IN"))
                return Results.BadRequest(new { error = "Loáº¡i nháº­p = FIRST_IN (nháº­p láº§n Ä‘áº§u) | RE_IN (nháº­p láº¡i)." });
            var storage = dto.StorageCode.Trim().ToUpperInvariant();
            foreach (var d in devs)
            {
                var dv = d.GpsDvNo.Trim().ToUpperInvariant();
                var bal = await db.GpsBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GpsDvNo == dv && x.StorageCode == storage);
                if (inType == "FIRST_IN")
                {
                    // FIRST_IN â‡’ CheckDB(..., Flag.No) : thiáº¿t bá»‹ PHáº¢I CHÆ¯A cĂ³ trong tá»“n kho nĂ y.
                    if (bal is not null) return Results.BadRequest(new { error = $"Thiáº¿t bá»‹ {dv} Ä‘Ă£ cĂ³ trong tá»“n kho {storage} â€” nháº­p láº§n Ä‘áº§u khĂ´ng há»£p lá»‡." });
                }
                else
                {
                    // RE_IN â‡’ CheckDB(..., Flag.Yes, Inactive, Inactive, Inactive) : PHáº¢I Ä‘Ă£ cĂ³, vĂ  Cáº¢ BA trá»¥c Ä‘á»u "0".
                    if (bal is null) return Results.BadRequest(new { error = $"Thiáº¿t bá»‹ {dv} chÆ°a cĂ³ trong tá»“n kho {storage} â€” nháº­p láº¡i khĂ´ng há»£p lá»‡." });
                    if (bal.BlockStatus != "0") return Results.BadRequest(new { error = $"Thiáº¿t bá»‹ {dv} Ä‘ang bá»‹ khoĂ¡." });
                    if (bal.InStatus != "0") return Results.BadRequest(new { error = $"Thiáº¿t bá»‹ {dv} Ä‘ang cĂ²n trong kho â€” khĂ´ng nháº­p láº¡i Ä‘Æ°á»£c." });
                    if (bal.MapStatus != "0") return Results.BadRequest(new { error = $"Thiáº¿t bá»‹ {dv} Ä‘ang gáº¯n trĂªn xe." });
                }
            }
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


        app.MapGet("/api/gpsins/{no}/devices", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.GpsIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SFGPSInNo == no);
            if (h is null) return Results.NotFound(new { no });
            var devices = await db.GpsInDetails.Where(d => d.OrgId == t.OrgId && d.InId == h.Id)
                .Select(d => new { d.GpsDvNo, d.GpsBoxNo, d.MapStatus, d.GPSInStatusDtl, d.Remark, d.LogLUDateTime, d.LogLUBy }).ToListAsync();
            return Results.Ok(new { h.SFGPSInNo, h.StorageCode, h.GpsInType, h.Remark, status = h.GPSInStatus, h.CreatedAt, h.CreateBy,
                h.LUDateTime, h.LUBy, h.ApproveDateTime, h.ApproveBy, h.LogLUDateTime, h.LogLUBy, count = devices.Count, devices });   // #1416 Â§12
        }).RequireAuthorization();


        // ---- #138: DUYá»†T phiáº¿u nháº­p/xuáº¥t kho GPS ----
        // Nguá»“n: `StoF_GPSIn_Approve_New20181115` (3769) / `StoF_GPSOut_Approve_New20181115` (4854),
        // BizHTC.StorageFG.Frm.cs (csproj <Compile> 151). Cáº¢ HAI WS 32-bit vĂ  64-bit Ä‘á»u gá»i báº£n _New20181115
        // â‡’ láº§n nĂ y KHĂ”NG cĂ³ báº«y twin (khĂ¡c #131-#137).
        // Nguá»“n duyá»‡t gĂ¡n: LogLU* = LU* = Approve* (cĂ¹ng má»™t má»‘c thá»i gian), rá»“i `GPSInStatusDtl = GPSInStatus`
        // â‡’ dĂ²ng chi tiáº¿t LUĂ”N bĂ¡m theo phiáº¿u, khĂ´ng cĂ³ tráº¡ng thĂ¡i riĂªng.
        app.MapPost("/api/gpsins/{no}/approve", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.GpsIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SFGPSInNo == no);
            if (h is null) return Results.NotFound(new { no });
            // guard nguá»“n: StoF_GPSIn_CheckDB(..., GPSInStatus.Pending) â€” chá»‰ duyá»‡t phiáº¿u Ä‘ang "P".
            if (h.GPSInStatus != "P") return Results.BadRequest(new { error = "Chá»‰ duyá»‡t phiáº¿u Ä‘ang chá» duyá»‡t (P)." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var dtls = await db.GpsInDetails.Where(d => d.OrgId == t.OrgId && d.InId == h.Id).ToListAsync();
            if (dtls.Count == 0) return Results.BadRequest(new { error = "Phiáº¿u khĂ´ng cĂ³ thiáº¿t bá»‹." });

            foreach (var d in dtls)
            {
                var bal = await db.GpsBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GpsDvNo == d.GpsDvNo && x.StorageCode == h.StorageCode);
                // nguá»“n kiá»ƒm tra Láº I Ä‘Ăºng guard cá»§a lĂºc lÆ°u (â€¦Frm.cs:3885-3911) â€” tráº¡ng thĂ¡i cĂ³ thá»ƒ Ä‘á»•i giá»¯a lÆ°u vĂ  duyá»‡t.
                if (h.GpsInType == "FIRST_IN")
                {
                    if (bal is not null) return Results.BadRequest(new { error = $"Thiáº¿t bá»‹ {d.GpsDvNo} Ä‘Ă£ cĂ³ trong tá»“n kho â€” khĂ´ng duyá»‡t Ä‘Æ°á»£c phiáº¿u nháº­p láº§n Ä‘áº§u." });
                    bal = new GpsBalance { OrgId = t.OrgId, GpsDvNo = d.GpsDvNo, StorageCode = h.StorageCode };
                    db.GpsBalances.Add(bal);
                }
                else
                {
                    if (bal is null) return Results.BadRequest(new { error = $"Thiáº¿t bá»‹ {d.GpsDvNo} chÆ°a cĂ³ trong tá»“n kho." });
                    if (bal.BlockStatus != "0" || bal.InStatus != "0" || bal.MapStatus != "0")
                        return Results.BadRequest(new { error = $"Thiáº¿t bá»‹ {d.GpsDvNo} khĂ´ng á»Ÿ tráº¡ng thĂ¡i nháº­p láº¡i Ä‘Æ°á»£c." });
                }
                bal.InStatus = "1";                 // duyá»‡t nháº­p â‡’ vĂ o kho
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
            if (h.GPSOutStatus != "P") return Results.BadRequest(new { error = "Chá»‰ duyá»‡t phiáº¿u Ä‘ang chá» duyá»‡t (P)." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var dtls = await db.GpsOutDetails.Where(d => d.OrgId == t.OrgId && d.OutId == h.Id).ToListAsync();
            if (dtls.Count == 0) return Results.BadRequest(new { error = "Phiáº¿u khĂ´ng cĂ³ thiáº¿t bá»‹." });

            foreach (var d in dtls)
            {
                var bal = await db.GpsBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GpsDvNo == d.GpsDvNo && x.StorageCode == h.StorageCode);
                if (bal is null) return Results.BadRequest(new { error = $"Thiáº¿t bá»‹ {d.GpsDvNo} khĂ´ng cĂ³ trong tá»“n kho." });
                if (bal.BlockStatus != "0" || bal.InStatus != "1" || bal.MapStatus != "0")
                    return Results.BadRequest(new { error = $"Thiáº¿t bá»‹ {d.GpsDvNo} khĂ´ng á»Ÿ tráº¡ng thĂ¡i xuáº¥t Ä‘Æ°á»£c." });
                bal.InStatus = "0";                 // duyá»‡t xuáº¥t â‡’ ra khá»i kho
                d.GPSOutStatusDtl = "A"; d.LogLUDateTime = now; d.LogLUBy = who;
            }
            h.GPSOutStatus = "A"; h.ApproveDateTime = now; h.ApproveBy = who;
            h.LUDateTime = now; h.LUBy = who; h.LogLUDateTime = now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.SFGPSOutNo, status = h.GPSOutStatus, devices = dtls.Count });
        }).RequireAuthorization();


        // ===== YĂªu cáº§u sá»­a/báº£o hĂ nh thiáº¿t bá»‹ GPS (GPSF_GPSClaim â€” port 1:1 FrmGPSF_GPSClaimNew/FrmGPSF_GPSClaimMng) =====
        // ===== #155 parity: Lá»CH Sá»¬ LĂ” CHUYá»‚N TIá»€N NGĂ‚N HĂ€NG (Pmt_Payment_BulkDetailIHist) =====
        // Nguá»“n: BankIntergration/BizHTC.MBBank.cs (csproj 310, md5 ec9f1442â€¦ khá»›p 2 mĂ¡y) â€”
        //        `MBBank_MakeBulkPayment_v2_1` (4002) ghi táº¡i 4574.
        // Má»—i láº§n Ä‘áº©y má»™t LĂ” lá»‡nh chi sang MB Bank sinh má»™t dĂ²ng cho tá»«ng phiáº¿u trong lĂ´;
        // `BulkDetailId` giá»¯ láº¡i Ä‘á»ƒ Ä‘á»‘i soĂ¡t ngÆ°á»£c khi ngĂ¢n hĂ ng bĂ¡o káº¿t quáº£ vá».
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
            if (lines.Count == 0) return Results.BadRequest(new { error = "LĂ´ khĂ´ng cĂ³ phiáº¿u chi nĂ o." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            foreach (var l in lines)
                db.PmtPaymentBulkDetailIHists.Add(new PmtPaymentBulkDetailIHist { OrgId = t.OrgId,
                    BulkInfo = l.BulkInfo, BulkDetailId = l.BulkDetailId,
                    PaymentNo = l.PaymentNo.Trim().ToUpperInvariant(), TransferType = l.TransferType,
                    TotalAmount = l.TotalAmount, LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { logged = lines.Count, totalAmount = lines.Sum(l => l.TotalAmount) });
        }).RequireAuthorization();


        // ===== #154: FILE ÄĂNH KĂˆM YĂU Cáº¦U Báº¢O HĂ€NH GPS (GPSF_GPSClaimAttachFile) =====
        // Nguá»“n: StorageFG/BizHTC.ZTempGPS.cs (csproj 153, md5 cd3c409e khá»›p 2 mĂ¡y) â€” ghi táº¡i 5900 vĂ  6763.
        // TWIN: cá»¥m GPSF_GPSClaim* cĂ³ á»Ÿ Cáº¢ HAI WS â‡’ khĂ´ng lá»‡ch.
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
            if (files.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ file nĂ o." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            // nguá»“n ghi láº¡i toĂ n bá»™ danh sĂ¡ch file cá»§a yĂªu cáº§u trong má»—i lÆ°á»£t lÆ°u.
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


        // ===== #307: KHIáº¾U Náº I THIáº¾T Bá» GPS (GPSF_GPSClaim) â€” port 1:1 BizHTC.ZTempGPS.cs (csproj) =====
        // SaveX:5500 Â· ApproveX:5994 Â· ReceiveX:6201 Â· UpdAfterReceiveX:6409 Â· FinishGPSFixX:6509 Â· CheckDB:4728.
        // Trá»¥c tráº¡ng thĂ¡i (TConst, Const.Main.StorageFG.1.cs:46-64): Claim Pâ†’A Â· Received Pâ†’Gâ†’F Â· Fix Pâ†’Gâ†’F.
        // ErrorImage/AfterFixImage KHĂ”NG pháº£i cá»™t DB: Frm Mng (btnSearch_Click:357-392) gĂ¡n = GPSFileName cá»§a file
        // Äáº¦U TIĂN loáº¡i ERROR/FIX trong GPSF_GPSClaimAttachFile â‡’ tĂ­nh á»Ÿ GET.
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


        // GPSF_GPSClaim_SaveX: táº¡o/sá»­a (xoĂ¡-rá»“i-chĂ¨n láº¡i cáº£ claim láº«n file) hoáº·c xoĂ¡ (FlagIsDelete="1").
        app.MapPost("/api/gpsclaims", async (GpsClaimDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var isDelete = dto.FlagIsDelete == "1";
            var no = string.IsNullOrWhiteSpace(dto.GpsClaimNo) ? "GPSC" + now.ToString("yyMMddHHmmss") : dto.GpsClaimNo.Trim().ToUpperInvariant();
            var dv = (dto.GpsDvNo ?? "").Trim().ToUpperInvariant();
            var old = await db.GpsClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GpsClaimNo == no);
            if (old is null && isDelete) return Results.Ok(new { gpsClaimNo = no, deleted = false }); // nguá»“n: goto MyCodeLabel_Done
            // GPSF_GPSClaim_Save_InvalidGPSClaimStatus: chá»‰ sá»­a/xoĂ¡ khi claim cĂ²n P.
            if (old is not null && old.GPSClaimStatus != "P")
                return Results.BadRequest(new { error = "Chá»‰ sá»­a/xoĂ¡ phiáº¿u khiáº¿u náº¡i tráº¡ng thĂ¡i chá» duyá»‡t (P).", gpsClaimStatus = old.GPSClaimStatus });
            if (string.IsNullOrWhiteSpace(dv)) return Results.BadRequest(new { error = "Cáº§n sá»‘ thiáº¿t bá»‹ GPS (GpsDvNo)." });
            // Sto_StoBalanceGPS_CheckDB("STOGPS", dv, exist=1, block="", InStatus="0", MapStatus="0"): TB pháº£i cĂ³ tá»“n á»Ÿ kho STOGPS, Ä‘Ă£ xuáº¥t kho vĂ  chÆ°a gáº¯n xe.
            var bal = await db.GpsBalances.FirstOrDefaultAsync(b => b.OrgId == t.OrgId && b.StorageCode == "STOGPS" && b.GpsDvNo == dv);
            if (bal is null) return Results.BadRequest(new { error = "KhĂ´ng tĂ¬m tháº¥y thiáº¿t bá»‹ trong tá»“n kho STOGPS (Sto_StoBalanceGPS_CheckDB_StoBalanceGPSNotFound).", gpsDvNo = dv });
            if (bal.InStatus != "0") return Results.BadRequest(new { error = "Thiáº¿t bá»‹ Ä‘ang náº±m trong kho (InStatus pháº£i = 0).", inStatus = bal.InStatus });
            if (bal.MapStatus != "0") return Results.BadRequest(new { error = "Thiáº¿t bá»‹ Ä‘ang gáº¯n xe (MapStatus pháº£i = 0).", mapStatus = bal.MapStatus });
            var files = (dto.Files ?? new()).ToList();
            // GPSF_GPSClaim_Save_GPSClaimAttachFileTableBlank: lÆ°u (khĂ´ng xoĂ¡) báº¯t buá»™c cĂ³ file Ä‘Ă­nh kĂ¨m.
            if (!isDelete && files.Count == 0) return Results.BadRequest(new { error = "Cáº§n Ă­t nháº¥t 1 file Ä‘Ă­nh kĂ¨m (GPSF_GPSClaimAttachFile)." });
            db.GpsClaimAttachFiles.RemoveRange(await db.GpsClaimAttachFiles.Where(x => x.OrgId == t.OrgId && x.GPSClaimNo == no).ToListAsync());
            if (old is not null) db.GpsClaims.Remove(old);
            if (!isDelete)
            {
                // Nguá»“n cĂ³ Ä‘á»c CreateDateTime/CreateBy cÅ© nhÆ°ng dĂ²ng chĂ¨n láº¡i dĂ¹ng dtimeTDate/strPartnerUserCode â‡’ sá»­a = Ä‘áº·t láº¡i ngĂ y táº¡o (giá»¯ Ä‘Ăºng hĂ nh vi Ä‘ang cháº¡y).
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


        // approve (ApproveX) Â· receive (ReceiveX) Â· updinfo (UpdAfterReceiveX) Â· finish (FinishGPSFixX).
        app.MapPost("/api/gpsclaims/{no}/{action}", async (string no, string action, GpsClaimActionDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve" or "receive" or "updinfo" or "finish")) return Results.BadRequest(new { error = "action = approve|receive|updinfo|finish" });
            dto ??= new GpsClaimActionDto(null, null, null, null, null, null);
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            no = no.Trim().ToUpperInvariant();
            var g = await db.GpsClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GpsClaimNo == no);
            if (g is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y phiáº¿u khiáº¿u náº¡i (GPSF_GPSClaim_CheckDB_GPSClaimNoNotFound).", no });
            // GPSF_GPSClaim_CheckDB: so khá»›p láº§n lÆ°á»£t Received â†’ Fix â†’ Claim vá»›i danh sĂ¡ch cho phĂ©p cá»§a tá»«ng hĂ m.
            IResult? Check(string recv, string fix, string claim)
            {
                if (recv.Length > 0 && g.GPSReceivedStatus != recv) return Results.BadRequest(new { error = "Tráº¡ng thĂ¡i tiáº¿p nháº­n khĂ´ng há»£p lá»‡.", expected = recv, gpsReceivedStatus = g.GPSReceivedStatus });
                if (fix.Length > 0 && g.GPSFixStatus != fix) return Results.BadRequest(new { error = "Tráº¡ng thĂ¡i xá»­ lĂ½ khĂ´ng há»£p lá»‡.", expected = fix, gpsFixStatus = g.GPSFixStatus });
                if (claim.Length > 0 && g.GPSClaimStatus != claim) return Results.BadRequest(new { error = "Tráº¡ng thĂ¡i phiáº¿u khiáº¿u náº¡i khĂ´ng há»£p lá»‡.", expected = claim, gpsClaimStatus = g.GPSClaimStatus });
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
                        return Results.BadRequest(new { error = "Loáº¡i xá»­ lĂ½ khĂ´ng tá»“n táº¡i hoáº·c ngá»«ng hoáº¡t Ä‘á»™ng (Mst_GPSErrorType).", gpsErrorType = et });
                    g.GPSErrorType = et;
                }
                if (ft.Contains("GPSF_GPSCLAIM.GPSFINISHFIXEXPECTEDDATE"))
                    g.GPSFinishFixExpectedDate = DateTime.TryParse(dto.GPSFinishFixExpectedDate, out var d) ? d.Date : null;
                // Nguá»“n cĂ³ tĂ­nh bUpd_Remark nhÆ°ng KHĂ”NG ghi Remark, cÅ©ng khĂ´ng Ä‘á»•i LUDateTime â€” chá»‰ LogLU*.
                g.LogLUDateTime = now; g.LogLUBy = who;
            }
            else // finish
            {
                if (Check("F", "G", "A") is { } bad) return bad;
                // GPSF_GPSClaim_FinishGPSFix_InvalidGPSErrorType
                if (string.IsNullOrWhiteSpace(g.GPSErrorType)) return Results.BadRequest(new { error = "ChÆ°a chá»n loáº¡i xá»­ lĂ½ (GPSErrorType) â€” lÆ°u thĂ´ng tin xá»­ lĂ½ trÆ°á»›c." });
                g.GPSAfterFixRemark = (dto.GPSAfterFixRemark ?? "").Trim(); g.GPSFinishFixDateTime = now; g.GPSFinishFixBy = who;
                g.GPSFixStatus = "F"; g.Remark = remark; g.LUDateTime = now; g.LUBy = who; g.LogLUDateTime = now; g.LogLUBy = who;
                // Nguá»“n chá»‰ INSERT thĂªm file FIX (khĂ´ng xoĂ¡ file cÅ©).
                foreach (var f in dto.Files ?? new())
                    db.GpsClaimAttachFiles.Add(new GpsClaimAttachFile { OrgId = t.OrgId, GPSClaimNo = no, FileIndex = f.FileIndex,
                        GPSFilePath = f.GPSFilePath ?? "", GPSFileName = f.GPSFileName ?? "", GPSFileType = f.GPSFileType ?? "",
                        Remark = f.Remark ?? "", LogLUDateTime = now, LogLUBy = who });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { g.GpsClaimNo, g.GPSClaimStatus, g.GPSReceivedStatus, g.GPSFixStatus, g.GPSErrorType });
        }).RequireAuthorization();


        // ===== Cáº­p nháº­t tráº¡ng thĂ¡i Ä‘Ă³ng thĂ¹ng (CarVINUpdate_TypeCB â€” port 1:1 FrmUpdateVIN_TypeCB) =====
        app.MapGet("/api/vinpackings", async (AppDbContext db, ITenantContext t, string? vin, string? typeCB) =>
        {
            var q = db.VinPackings.Where(v => v.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(v => v.Vin.Contains(vin.ToUpper()));
            if (!string.IsNullOrWhiteSpace(typeCB)) q = q.Where(v => v.TypeCB == typeCB);
            var items = await q.OrderByDescending(v => v.Id).Take(500)
                .Select(v => new { v.Vin, v.TypeCB, v.LoaiThung, v.ActualSpec, v.SerialNo, v.InspectionDate, v.AVNCode, v.AVNDate, v.AVNScreenSerialNo, v.UpdatedAt }).ToListAsync();
            return Results.Ok(new { count = items.Count, packed = items.Count(x => x.TypeCB == "1"), items });
        }).RequireAuthorization();


        // Sá»­a hĂ ng loáº¡t spec thá»±c táº¿ + sá»‘ seri + mĂ£/ngĂ y/seri AVN theo VIN (port 1:1 FrmUpdateCVActualSpec, 2010.HTC/Sales/Phase2) â€” KHĂ”NG Ä‘á»•i TypeCB.
        app.MapPost("/api/vinpackings/actualspec", async (VinActualSpecDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.Vin)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u cáº§n cáº­p nháº­t" });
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


        // Batch upsert nhÆ° import Excel: má»—i VIN â†’ set TypeCB='1' (Ä‘Ă£ Ä‘Ă³ng thĂ¹ng) + LoaiThung/ActualSpec/SerialNo/InspectionDate
        app.MapPost("/api/vinpackings", async (VinPackingDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = (dto.Items ?? new List<VinPackingRowDto>()).Where(r => !string.IsNullOrWhiteSpace(r.Vin)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Cáº§n Ă­t nháº¥t 1 VIN." });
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


        // ===== Cáº­p nháº­t VIN tháº­t FVINâ†’RVIN (Sto_TranspPlanMapVinReal â€” port 1:1 FrmUpdateFVINToRVIN) =====
        // Map VIN káº¿ hoáº¡ch (FVIN) sang VIN tháº­t (RVIN) trĂªn KH váº­n chuyá»ƒn; batch nhÆ° import Excel A1.
        app.MapPost("/api/transplans/mapvin", async (MapVinDto dto, AppDbContext db, ITenantContext t) =>
        {
            var pairs = (dto.Pairs ?? new List<VinPairDto>())
                .Where(p => !string.IsNullOrWhiteSpace(p.FVIN) && !string.IsNullOrWhiteSpace(p.RVIN)).ToList();
            if (pairs.Count == 0) return Results.BadRequest(new { error = "Cáº§n Ă­t nháº¥t 1 cáº·p FVIN/RVIN." });
            var results = new List<object>(); int nOk = 0;
            int mapped = 0;
            foreach (var p in pairs)
            {
                var fv = p.FVIN.Trim().ToUpperInvariant();
                var rv = p.RVIN.Trim().ToUpperInvariant();
                var plan = await db.TransportPlans.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VINPlan == fv);
                if (plan is null) { results.Add(new { fvin = fv, rvin = rv, ok = false, warning = $"VIN káº¿ hoáº¡ch {fv} khĂ´ng tá»“n táº¡i (khĂ´ng map Ä‘Æ°á»£c carId)." }); continue; }
                plan.Vin = rv; mapped++;
                results.Add(new { fvin = fv, rvin = rv, ok = true });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = pairs.Count, mapped, results });
        }).RequireAuthorization();

        app.MapGet("/api/retrievereqs", async (AppDbContext db, ITenantContext t, string? status, string? dealer, string? type) =>
        {
            // #1239 SUA BUG THAT: filter cu doi chieu voi TranspReqTypeHeaderOnly - cot nay KHONG TON TAI trong
            // nguon (#354, chua tung duoc ghi o bat ky endpoint nao, chi dung lam gia tri seed migrate sang dong)
            // â‡’ moi request MOI TAO deu co cot nay = NULL, khong bao gio khop dieu kien so sanh chuoi â‡’ GET nay
            // LUON TRA RONG bat ke type truyen vao gi. Doi sang loc theo TranspReqType (cot header thuc su duoc
            // ghi khi tao, dong 80542).
            // #312 lá»c theo cá»™t loáº¡i á»Ÿ Ä‘áº§u phiáº¿u mĂ  POST thá»±c sá»± ghi (`TranspReqType`) â€” báº£n cÅ© lá»c `TranspReqTypeHeaderOnly`
            // (POST khĂ´ng bao giá» gĂ¡n) â‡’ phiáº¿u má»›i táº¡o KHĂ”NG BAO GIá»œ hiá»‡n ra.
            var typ = string.IsNullOrWhiteSpace(type) ? "Retrieve" : type;
            var q = db.RetrieveRequests.Where(r => r.OrgId == t.OrgId && r.TranspReqType == typ);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.TranspReqStatus == status);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(r => r.DealerCode == dealer);
            var items = await q.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.TranspReqNo, r.DealerCode, r.TransporterCode, r.Reason, r.TranspReqStatus, r.CreatedDate, r.ApprovedDate, r.TranspReqType, 
                // #156 parity Sto_TranspReq.
                r.TransportContractNo, r.CreatedBy, r.ApprovedBy, r.LogLUDateTime, r.LogLUBy,
                cars = db.RetrieveReqCars.Count(c => c.OrgId == t.OrgId && c.ReqId == r.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // type: Retrieve (máº·c Ä‘á»‹nh, FrmNewRetrieveTransReq) | StorageRearrCB (FrmMngRearCBTranspReq â€” YC chuyá»ƒn kho Ä‘Ă³ng thĂ¹ng) | StorageRearrange (FrmMngRearrangeTranspReq).
        app.MapPost("/api/retrievereqs", async (RetrieveReqDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode) || string.IsNullOrWhiteSpace(dto.TransporterCode))
                return Results.BadRequest(new { error = "Cáº§n DealerCode vĂ  TransporterCode." });
            var type = string.IsNullOrWhiteSpace(dto.TranspReqType) ? "Retrieve" : dto.TranspReqType.Trim();
            if (!_transpReqTypes.Contains(type)) return Results.BadRequest(new { error = "TranspReqType = Retrieve|StorageRearrCB|StorageRearrange" });
            var vins = (dto.Cars ?? new List<RetrieveReqCarDto>()).Where(c => !string.IsNullOrWhiteSpace(c.Vin)).ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "Cáº§n Ă­t nháº¥t 1 VIN." });
            var dupe = vins.GroupBy(c => c.Vin.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bá»‹ trĂ¹ng!" });
            var no = _transpReqPrefix(type) + DateTime.Now.ToString("yyMMddHHmmss");
            var r = new RetrieveRequest { OrgId = t.OrgId, TranspReqNo = no, DealerCode = dto.DealerCode.Trim().ToUpperInvariant(), TransporterCode = dto.TransporterCode.Trim().ToUpperInvariant(), Reason = dto.Reason, TranspReqStatus = "P", TranspReqType = type ,
                // #156 parity Sto_TranspReq.
                TransportContractNo = dto.TransportContractNo, CreatedBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system",
                LogLUDateTime = DateTime.Now, LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system" };
            db.RetrieveRequests.Add(r); await db.SaveChangesAsync();
            foreach (var c in vins)
                db.RetrieveReqCars.Add(new RetrieveReqCar { OrgId = t.OrgId, ReqId = r.Id, Vin = c.Vin.Trim().ToUpperInvariant(), StorageCode = c.StorageCode, TranspReqDtlStatus = "P" ,
                    // #156 parity Sto_TranspReqDtl â€” loáº¡i náº±m á»Ÿ DĂ’NG; náº¿u client chÆ°a gá»­i thĂ¬ láº¥y loáº¡i cá»§a phiáº¿u.
                    TranspReqType = c.TranspReqType ?? type, RefOrdNo = c.RefOrdNo,
                    // đŸ”´ luáº­t nguá»“n (Biz.HTC.WH.cs:109610): Ä‘iá»u chuyá»ƒn kho â‡’ CarId Ä‘á»ƒ NULL.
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


        // #312 Sto_TranspReq_Approve_New20181119 (Biz.HTC.WH.cs:108029, strFlagUnapprove): duyá»‡t chá»‰ tá»« "P" â†’ "A";
        // tá»« chá»‘i ("ÄÆ°á»£c há»§y cĂ¡c YCVT A khi chÆ°a cĂ³ BBGN") tá»« "P" HOáº¶C "A" â†’ "R". Cáº£ hai Ä‘á»u ghi ApprovedDate/ApprovedBy,
        // dĂ²ng chi tiáº¿t nháº­n Ä‘Ăºng tráº¡ng thĂ¡i phiáº¿u.
        // ÄĂƒ TRáº¢ Ná»¢ 1:1 theo Biz.HTC.WH.cs:108261-108290: khi há»§y/tá»« chá»‘i YCVT, kiá»ƒm tra khĂ´ng Ä‘Æ°á»£c tá»“n táº¡i BBGN (Sto_DlvMinutes / TranspDlvConfirms) á»Ÿ tráº¡ng thĂ¡i ('P', 'A').
        app.MapPost("/api/retrievereqs/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve" or "reject")) return Results.BadRequest(new { error = "action = approve|reject" });
            no = no.Trim().ToUpperInvariant();
            var r = await db.RetrieveRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TranspReqNo == no);
            if (r is null) return Results.NotFound(new { no });
            var approve = action == "approve";
            if (approve ? r.TranspReqStatus != "P" : r.TranspReqStatus is not ("P" or "A"))
                return Results.BadRequest(new { error = "Tráº¡ng thĂ¡i yĂªu cáº§u váº­n chuyá»ƒn khĂ´ng há»£p lá»‡ (Sto_TranspReq_Approve_InvalidSRTReqStatus).",
                    current = r.TranspReqStatus, validList = approve ? "P" : "P,A" });
            if (!approve)
            {
                var existDlv = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TranspReqNo == no && (x.FDlvMnStatus == "P" || x.FDlvMnStatus == "A"));
                if (existDlv is not null)
                    return Results.BadRequest(new {
                        error = "ÄĂ£ tá»“n táº¡i BBGN (Sto_TranspReq_Approve_InvalidStoDLV).",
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
                dlvMinutesGuardNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo Biz.HTC.WH.cs:108261-108290: cháº·n há»§y YCVT khi Ä‘Ă£ cĂ³ BBGN á»Ÿ tráº¡ng thĂ¡i P hoáº·c A." });
        }).RequireAuthorization();


        // ===== PhĂ­ báº£o hiá»ƒm (Mst_InsuranceFee â€” port 1:1 FrmMst_InsuranceFee) =====
        app.MapGet("/api/insfees", async (AppDbContext db, ITenantContext t, string? q) =>
        {
            var query = db.InsuranceFees.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.Code.Contains(q) || (x.ContractNo ?? "").Contains(q));
            var items = await query.OrderBy(x => x.Code).Select(x => new
            { x.Code, x.InsCompanyCode, x.InsTypeCode, x.ContractNo, x.Fee, x.Percent, x.EffStartDate, x.Status, x.CreatedAt }).ToListAsync();   // #1258 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/insfees", async (InsFeeDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.Code)) return Results.BadRequest(new { error = "Cáº§n Code." });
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


        // ===== Háº¡n má»©c phĂ¢n bá»• xe (Mst_Quota â€” port 1:1 FrmMngQuota) =====
        app.MapGet("/api/quotas", async (AppDbContext db, ITenantContext t, string? period, string? dealer) =>
        {
            // #1259 SUA BUG THAT: xem chu thich doi xung o GET /api/mstquotas - bang Quotas dung chung cho
            // 2 tinh nang, loc theo ModelCode (khoa BAT BUOC cua tinh nang nay) de khong dinh dong "rac" cua
            // Mst_Quota (cum kia khong bao gio set ModelCode, mac dinh "").
            var q = db.Quotas.Where(x => x.OrgId == t.OrgId && x.ModelCode != "");
            if (!string.IsNullOrWhiteSpace(period)) q = q.Where(x => x.Period == period);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            var rows = await q.OrderBy(x => x.Period).ThenBy(x => x.DealerCode).Take(500).Select(x => new
            { x.DealerCode, x.ModelCode, x.Period, x.Qty, x.UsedQty, remain = x.Qty - x.UsedQty, x.UpdatedAt }).ToListAsync();   // #1350 Â§12
            return Results.Ok(new { count = rows.Count, totalQty = rows.Sum(r => r.Qty), totalUsed = rows.Sum(r => r.UsedQty), rows });
        }).RequireAuthorization();


        app.MapPost("/api/quotas", async (QuotaDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode) || string.IsNullOrWhiteSpace(dto.ModelCode) || string.IsNullOrWhiteSpace(dto.Period))
                return Results.BadRequest(new { error = "Cáº§n DealerCode, ModelCode, Period." });
            if (dto.Qty < 0) return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng quota khĂ´ng Ä‘Æ°á»£c Ă¢m." });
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
            // Cá»™ng á»Ÿ phĂ­a client: SQLite (fallback) khĂ´ng SUM Ä‘Æ°á»£c decimal.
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


        // Req_PaymentDiscount_SaveX â€” táº¡o (sá»‘ má»›i) / sá»­a (gá»­i PaymentDiscountNo) / xoĂ¡ (FlagIsDelete="1"); xoĂ¡-rá»“i-ghi láº¡i toĂ n bá»™ dĂ²ng.
        app.MapPost("/api/reqpaymentdiscounts", async (ReqPaymentDiscountDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var isDelete = dto.FlagIsDelete == "1";
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Cáº§n mĂ£ Ä‘áº¡i lĂ½" });
            var dealer = dto.DealerCode.Trim().ToUpperInvariant();
            var no = (dto.PaymentDiscountNo ?? "").Trim().ToUpperInvariant();
            if (no.Length == 0)
            {
                // Gen PaymentDiscountNo: "yyyyMMdd-NNN/DNCK/{DealerCode}", NNN = sá»‘ thá»© tá»± lá»›n nháº¥t trong ngĂ y cá»§a Ä‘áº¡i lĂ½ + 1.
                var day = now.ToString("yyyyMMdd"); var d0 = now.Date; var d1 = d0.AddDays(1);
                var todays = await db.ReqPaymentDiscounts.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.CreateDTime >= d0 && x.CreateDTime < d1)
                    .Select(x => x.PaymentDiscountNo).ToListAsync();
                var nIdx = todays.Select(n => n.Length >= 12 && int.TryParse(n.Substring(9, 3), out var k) ? k : 0).DefaultIfEmpty(0).Max();
                no = $"{day}-{nIdx + 1:000}/DNCK/{dealer}";
            }
            var h = await db.ReqPaymentDiscounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentDiscountNo == no);
            if (h is null && isDelete) return Results.Ok(new { paymentDiscountNo = no, deleted = false });
            // Req_PaymentDiscount_Save_InvalidDlrSignStatus â€” nguá»“n dĂ¹ng AND cáº£ ba "khĂ¡c" (chá»‰ cháº·n khi Cáº¢ BA trá»¥c Ä‘Ă£ rá»i tráº¡ng thĂ¡i Ä‘áº§u); giá»¯ Ä‘Ăºng hĂ nh vi Ä‘ang cháº¡y.
            if (h is not null && h.PmtDctStatus != "NS" && h.DlrSignStatus != "P" && h.HTCSignStatus != "P")
                return Results.BadRequest(new { error = "Äá» nghá»‹ Ä‘Ă£ qua bÆ°á»›c kĂ½/duyá»‡t, khĂ´ng sá»­a/xoĂ¡ Ä‘Æ°á»£c (Req_PaymentDiscount_Save_InvalidDlrSignStatus).",
                    h.PmtDctStatus, h.DlrSignStatus, h.HTCSignStatus });
            var lines = dto.Lines ?? new List<ReqPaymentDiscountLineDto>();
            if (!isDelete && lines.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ VIN nĂ o (Req_PaymentDiscount_Save_Input_Req_PaymentDiscountDtlInvalid)." });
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


        // 5 thao tĂ¡c duyá»‡t/kĂ½ â€” {no} lĂ  PaymentDiscountNo Ä‘Ă£ URL-encode (chá»©a "/").
        app.MapPost("/api/reqpaymentdiscounts/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // (yĂªu cáº§u PmtDct, DlrSign, HTCSign) cho tá»«ng thao tĂ¡c â€” Req_PaymentDiscount_CheckDB cá»§a nguá»“n.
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
            if (h is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y Ä‘á» nghá»‹ chiáº¿t kháº¥u.", no });
            var (np, nd, nh) = need.Value;
            if (h.PmtDctStatus != np) return Results.BadRequest(new { error = "Tráº¡ng thĂ¡i Ä‘á» nghá»‹ khĂ´ng há»£p lá»‡ (InvalidPmtDctStatus).", expected = np, h.PmtDctStatus });
            if (h.DlrSignStatus != nd) return Results.BadRequest(new { error = "Tráº¡ng thĂ¡i kĂ½ cá»§a Ä‘áº¡i lĂ½ khĂ´ng há»£p lá»‡ (InvalidDlrSignStatus).", expected = nd, h.DlrSignStatus });
            if (h.HTCSignStatus != nh) return Results.BadRequest(new { error = "Tráº¡ng thĂ¡i kĂ½/duyá»‡t cá»§a HTC khĂ´ng há»£p lá»‡ (InvalidHTCSignStatus).", expected = nh, h.HTCSignStatus });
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
            if (string.IsNullOrWhiteSpace(dto.Name)) return Results.BadRequest(new { error = "Cáº§n Name." });
            var org = new Org { Name = dto.Name.Trim(), ApiKey = "htc_" + Guid.NewGuid().ToString("N") };
            db.Orgs.Add(org); await db.SaveChangesAsync();
            return Results.Ok(new { orgId = org.Id, apiKey = org.ApiKey });
        });



        // ===== #B37 Báº¢NG Tá»”NG Há»¢P XE Cá»¦A Äáº I LĂ â€” `RptCarCarGetSummary01_New20181115` (`FrmDealerMngCar`) =====
        // Trace LIVE: `FrmDealerMngCar` â†’ `sv.SearchDealerSales` (`DealerService.cs:613`) â†’ WS
        //   `RptCarCarGetSummary01` (`WSHTC.asmx.cs:27738`) â†’ **`_biz.RptCarCarGetSummary01_New20181115`**
        //   (`BizHTC.Report.cs:299`); SQL náº±m á»Ÿ `TERP.BizHTC.SQLQuery/RptSQLQuery.cs:48481`
        //   (`mySql_RptCarCarGetSummary01_New20181115`).
        //   â ï¸ `BizHTC.Report - Copy.cs:350` cĂ³ báº£n trĂ¹ng tĂªn â€” **file Ä‘Ă³ KHĂ”NG náº±m trong `TERP.BizHTC.csproj`**
        //      (Ä‘Ă£ kiá»ƒm: grep csproj = 0), nĂªn lĂ  báº£n cháº¿t; báº£n LIVE lĂ  `BizHTC.Report.cs`.
        // đŸ”´ **PHáº M VI THEO ABILITY LĂ€ INNER JOIN, KHĂ”NG PHáº¢I Bá»˜ Lá»ŒC Rá»œI**: SQL nguá»“n ghi rĂµ
        //    `inner join Mst_Dealer md on cc.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)`
        //    kĂ¨m chĂº thĂ­ch *"Must inner join to filter AbilityOfUser"* â‡’ xe cá»§a Ä‘áº¡i lĂ½ **khĂ´ng tra Ä‘Æ°á»£c trong
        //    `Mst_Dealer`** cÅ©ng bá»‹ LOáº I, khĂ´ng chá»‰ xe ngoĂ i pháº¡m vi BU.
        // đŸ”´ **PHĂ‚N TRANG hai bÆ°á»›c**: `#tbl_Car_Car_Filter_Temp` Ä‘Ă¡nh `Row_Number() over (order by cc.CarId DESC)`
        //    trĂªn **`select distinct cc.CarId`**, `MyCount` Ä‘áº¿m trĂªn báº£ng ÄĂƒ Lá»ŒC (trÆ°á»›c khi cáº¯t trang), rá»“i
        //    `#tbl_Car_Car_Filter` cáº¯t `MyRowIdx between @MyRowIdx_Start and @MyRowIdx_End`.
        //    `@MyRowIdx_Start = recordStart + 1` â€” nguá»“n chĂº thĂ­ch *"C# based from 0 but SqlIdx based from 1"*.
        // đŸ”´ **21 bá»™ lá»c Ä‘á»u lĂ  `BuildClause(...)` dáº¡ng danh-sĂ¡ch-Ä‘iá»u-kiá»‡n** trĂªn `cc.*`; mĂ n `FrmDealerMngCar`
        //    chá»‰ truyá»n **má»™t** bá»™: `CreatedDate` dáº¡ng khoáº£ng (`Util.GenDateRangeCondition`), 20 bá»™ cĂ²n láº¡i rá»—ng.
        //    Port giá»¯ Ä‘á»§ 21 tham sá»‘ Ä‘á»ƒ dĂ¹ng láº¡i cho cĂ¡c mĂ n khĂ¡c cá»§a cĂ¹ng WS.
        // â ï¸ Ná»¢ CĂ“ NHĂƒN â€” cĂ¡c khá»‘i lĂ m giĂ u chÆ°a port, **khĂ´ng bá»‹a sá»‘**:
        //   Â· `#tbl_Pmt_GuaranteeDetail` (`Pmt_GuaranteeDetail` + `Pmt_Guarantee`, lá»c
        //     `GuaranteeDetailStatus in ('P','A','F')` vĂ  `GuaranteeStatus in ('A','F')`) cĂ¹ng cĂ¡c cá»™t dáº«n xuáº¥t
        //     `PMGDFlagWarning`, `PMGDPercentGP`;
        //   Â· khá»‘i thanh toĂ¡n `zzzzClauseSelect_PaymentDetailWithDiscount_01` vĂ  cĂ¡c cá»™t dáº«n xuáº¥t
        //     `PMPDAmount_SumForNoneGuarantee`, `PMPDPaymentTotalPercent`, `PMPDPercentGG`,
        //     `PMPDGuaranteeRemain`, `PMPDRemain`;
        //   Â· `Mst_Calendar_GetForDayT` (tham sá»‘ `HTC_DiscountPolicy_MaxDeclare_WorkingDays`) â€” MiniHTC chÆ°a cĂ³
        //     táº§ng lá»‹ch lĂ m viá»‡c (cĂ¹ng ná»£ Ä‘Ă£ ghi á»Ÿ #B33).
        //   CĂ¡c cá»™t nĂ y tráº£ **null** kĂ¨m nhĂ£n trong `debt`, KHĂ”NG suy cĂ´ng thá»©c rá»“i ghi ra sá»‘.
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

            // `inner join Mst_Dealer â€¦ and (md.BUCode like @strBUPatternOfUser)` â€” pháº¡m vi lĂ  INNER JOIN.
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            var scope = dealers
                .Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Select(d => d.DealerCode).ToHashSet();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var beforeScope = cars.Count;
            cars = cars.Where(c => c.DealerCode != null && scope.Contains(c.DealerCode)).ToList();
            var droppedByDealerJoin = beforeScope - cars.Count;

            // 21 bá»™ lá»c `BuildClause` trĂªn `cc.*` â€” má»—i cĂ¡i chá»‰ Ă¡p khi cĂ³ giĂ¡ trá»‹.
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

            // `Row_Number() over (order by cc.CarId DESC)` trĂªn `select distinct cc.CarId`; `MyCount` Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang.
            var orderedIds = cars.Select(c => c.VIN).Distinct().OrderByDescending(x => x, StringComparer.Ordinal).ToList();
            var myCount = orderedIds.Count;
            var pageIds = orderedIds.Skip(start).Take(count).ToHashSet();
            cars = cars.Where(c => pageIds.Contains(c.VIN)).ToList();

            // CĂ¡c báº£ng lĂ m giĂ u MiniHTC ÄĂƒ CĂ“ (SO Â· packing list Â· LC Â· tá» khai).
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
                    // ÄĂ£ tráº£ ná»£ báº£o lĂ£nh vĂ  thanh toĂ¡n:
                    pmgdGuaranteeValue = grtVal, pmgdFlagWarning = (string?)null, pmgdPercentGP = (decimal?)null,
                    pmpdAmountSum = (decimal?)pt, pmpdPaymentTotalPercent = paidPct, pmpdRemain = remain
                };
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                droppedByDealerJoin,
                scopeRule = "inner join Mst_Dealer â€¦ and md.BUCode like @strBUPatternOfUser â€” xe cá»§a Ä‘áº¡i lĂ½ khĂ´ng cĂ³ trong Mst_Dealer cÅ©ng bá»‹ LOáº I",
                pagingRule = "Row_Number() over (order by cc.CarId DESC) trĂªn distinct CarId; MyCount Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang; @MyRowIdx_Start = recordStart + 1",
                debt = "ÄĂƒ TRáº¢ Ná»¢: WorkOrderNoTemp Ä‘Ă£ lá»c vĂ  tráº£ vá»; khá»‘i Guarantee (GrtValue) vĂ  CachingForPaymentTotal (pmpdAmountSum/pmpdPaymentTotalPercent/pmpdRemain) Ä‘Ă£ Ä‘Æ°á»£c tĂ­nh toĂ¡n Ä‘áº§y Ä‘á»§."
            });
        }).RequireAuthorization();

        // ===== #5798 BĂO CĂO PIVOT Tá»’N KHO THEO HÄ HTCV â€” `Frm2019_RptPivot_Instock_ByHTCVInvoice` =====
        // Trace: menu `MDI_ID_REPORT_PIVOT_INSTOCK_BYINVOICEHTCV` (558, FrmMain.cs:806 Sá»NG) â†’ WS
        //   `RptPivot_Instock_ByInvoiceHTCV` â†’ `_biz.RptPivot_Instock_ByInvoiceHTCV`
        //   (2021.1.TCMotor `TERP.BizHTC/BizHTC.Report.cs:23918`). TrÆ°á»›c #5798 Mini KHĂ”NG cĂ³ route nĂ o.
        // Äá»‘i chiáº¿u tá»«ng dĂ²ng:
        //   Â· Chá»‰ dĂ¹ng `strToDate` (form truyá»n FromDate ""). Guard: ToDate > hĂ´m nay â‡’ lá»—i
        //     `Rpt_InvCarDocument_01_InvalidReportDate`. RBAC `myCommon_CheckHTCDirect` bá»‹ COMMENT (20141031 má»Ÿ cho
        //     Ä‘áº¡i lĂ½ xem) vĂ  `@strBUPatternOfUser` bind nhÆ°ng KHĂ”NG dĂ¹ng trong SQL â‡’ khĂ´ng lá»c pháº¡m vi.
        //   Â· #tbl_Filter: Car_VIN `StoreDate <= ToDate` LEFT JOIN VAT_HTCInvoiceDetail (HTCStatusDetail not in R,C)
        //     LEFT JOIN VAT_HTCInvoice (VatHTCStatus not in R,C), giá»¯ dĂ²ng `HTCInvoiceDate > ToDate OR NULL`.
        //     đŸ”´ Hai báº«y cá»§a LEFT JOIN, port GIá»® NGUYĂN: (1) chi tiáº¿t sá»‘ng nhÆ°ng header R/C â‡’ vh NULL â‡’ ngĂ y NULL â‡’
        //     xe VáºªN tĂ­nh tá»“n; (2) má»™t VIN cĂ³ â‰¥2 dĂ²ng HÄ thoáº£ â‡’ NHĂ‚N Báº¢N dĂ²ng (tráº£ `duplicatedVins`).
        //   Â· MyDays = DateDiff(CQStartDate, **GetDate()**) â€” tĂ­nh tá»›i HĂ”M NAY, KHĂ”NG pháº£i ToDate.
        //   Â· AreaName = vĂ¹ng TRá»°C TIáº¾P cá»§a tá»‰nh Ä‘áº¡i lĂ½ (khĂ´ng leo AreaRootCode).
        //   Â· DutyCompletePercent (`mySql_GetData_DutyCompletePercent_DutyCompletedDate`, :23631) = (cá»c 'F' khĂ´ng gáº¯n
        //     báº£o lĂ£nh + báº£o lĂ£nh chi tiáº¿t A/F cá»§a header A/F) * 100 / UnitPriceActual. Máº«u sá»‘ 0 â‡’ nguá»“n Ná»” chia 0;
        //     port tráº£ 0 + liá»‡t kĂª `zeroUnitPriceVins`.
        //   Â· LEFT JOIN Car_DeliveryOrderDetail (CarId + DeliveryVIN, ConfirmStatus not in R,C) vĂ  Car_DeliveryOrder
        //     (status not in R,C) â‡’ nhiá»u lá»‡nh sá»‘ng â‡’ nhĂ¢n dĂ²ng. StorageCode = CASE: DeliveryEndDate cĂ³ & ConfirmStatus
        //     'F' â‡’ DealerCode cá»§a lá»‡nh; DeliveryEndDate rá»—ng â‡’ StorageCodeCurrent; cĂ²n láº¡i NULL.
        app.MapGet("/api/reports/pivot-instock-by-htcv-invoice", async (
            AppDbContext db, ITenantContext t, DateTime? toDate) =>
        {
            var today = DateTime.Today;
            var to = (toDate ?? today).Date;
            if (to > today)
                return Results.BadRequest(new { error = "Rpt_InvCarDocument_01_InvalidReportDate", toDate = to, sysDate = today });
            var toEnd = to.AddDays(1);   // so sĂ¡nh khoáº£ng ngĂ y, khĂ´ng `==`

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

            // TĂ¡i hiá»‡n #tbl_Filter: má»—i dĂ²ng join (cv Ă— vhd Ă— vh) thoáº£ Ä‘iá»u kiá»‡n ngĂ y â‡’ 1 dĂ²ng.
            var filter = new List<CarVinMaster>();
            foreach (var c in cars)
            {
                if (!dtlByVin.TryGetValue(c.VIN, out var dl)) { filter.Add(c); continue; }   // khĂ´ng cĂ³ HÄ sá»‘ng
                foreach (var d in dl)
                {
                    if (!invHdr.TryGetValue(d.HTCInvoiceCode, out var hs)) { filter.Add(c); continue; } // header R/C â‡’ NULL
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

            // DutyCompletePercent â€” #5800: dĂ¹ng helper chung DutyCompletedInfoAsync (báº£n Ä‘áº§u #5798 lá»c header báº£o lĂ£nh
            // nhÆ° INNER + cá»™ng dá»“n â€” SAI nguá»“n: header lĂ  LEFT JOIN, má»—i dĂ²ng báº£o lĂ£nh lĂ  má»™t dĂ²ng dci). Äáº§u vĂ o lĂ 
            // `filter` KHĂ”NG distinct, Ä‘Ăºng nhÆ° #tbl_Filter cá»§a nguá»“n.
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

                // left join dci on VIN + CarId (#5800) â€” khĂ´ng cĂ³ dci â‡’ DutyCompletePercent NULL (nguá»“n khĂ´ng isnull).
                var pcts = (cid.Length > 0 && dci.TryGetValue(cid, out var dl0))
                    ? dl0.Where(x => string.Equals(x.VIN, c.VIN, StringComparison.OrdinalIgnoreCase))
                         .Select(x => { if (x.ZeroDiv) zeroUnitPrice.Add(c.VIN); return (decimal?)x.Pct; }).ToList()
                    : new List<decimal?>();
                if (pcts.Count == 0) pcts.Add(null);

                // cdod LEFT JOIN trĂªn CarId + DeliveryVIN; header R/C â‡’ cá»™t cdo NULL (dĂ²ng cdod váº«n giá»¯).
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
                            ? null : col.ColorExtNameVN + "/" + col.ColorIntNameVN,   // NULL + '/' â‡’ NULL nhÆ° SQL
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


        // ===== #5800 BĂO CĂO PIVOT TĂŒNH TRáº NG ÄÆ N HĂ€NG THEO HÄ HTCV â€” `Frm2019_RptPivot_OrdSalesDetail_ByHTCVInvoice` =====
        // Trace: menu `MDI_ID_REPORT_PIVOT_STATUSORD_BYINVOICEHTCV` (559, FrmMain.cs:807 Sá»NG) â†’ `ReportService.
        //   RptPivot_OrdSalesDetail_ByInvoiceHTCV(from,to,status,flagIsDealRetail)` â†’ WS64 `WSHTC.asmx.cs:17979` â†’
        //   đŸ”´ `_biz.RptPivot_OrdSalesDetail_ByInvoiceHTCV_New20190515` (BizHTC.Report.cs:24430) â€” báº£n tĂªn Ä‘áº¹p (:24186,
        //   KHĂ”NG cĂ³ cá» bĂ¡n láº», KHĂ”NG cĂ³ ONWAY/INSTOCK) lĂ  CHáº¾T, khĂ´ng port. TrÆ°á»›c #5800 Mini KHĂ”NG cĂ³ route.
        // Äá»‘i chiáº¿u tá»«ng dĂ²ng báº£n LIVE:
        //   Â· Guard ToDate > hĂ´m nay bá»‹ COMMENT â‡’ khĂ´ng cháº·n. ToDate rá»—ng â‡’ DateMax. RBAC CheckHTCDirect COMMENT.
        //   Â· #tbl_Filter (DISTINCT CarId,VIN): Car_Car CarCancelType='NONE' INNER Ord_SalesOrderDetail khá»›p Bá»N cá»™t
        //     SOCode+ModelCode+SpecCode+ColorCode, osod.ApprovedDate trong [From, To]; cá» HTCV '1' â‡’ cĂ³ VAT_HTCInvoiceDetail
        //     sá»‘ng (not R/C, KHĂ”NG xĂ©t header), '0' â‡’ khĂ´ng cĂ³; cá» bĂ¡n láº» (Flag.Yes='1'): '1' â‡’ cĂ³ ddd FlagCurrent='1' vá»›i
        //     dd.DealerCodeBuyer NULL vĂ  dd.FlagInitDeal='0'; '0' â‡’ cĂ³ ddd FlagCurrent='1' vá»›i dd.DealerCodeBuyer NOT NULL.
        //   Â· Tráº¡ng thĂ¡i (#tbl_F1â†’#tbl_Info4): F1 = DISTINCT (CarId, cdo.DealerCode) cá»§a cdod A/F cĂ³ DeliveryOutDate
        //     (`<= '2100-01-01'` loáº¡i NULL; Ä‘iá»u kiá»‡n dlsdd.DeliveryDate luĂ´n Ä‘Ăºng). Info1 = F1 Ă— Má»ŒI DealDetail cá»§a xe
        //     (cdo.DealerCode cá»§a F1 KHĂ”NG dĂ¹ng â‡’ xe cĂ³ 2 lá»‡nh 2 Ä‘áº¡i lĂ½ â‡’ Info1 nhĂ¢n Ä‘Ă´i). Info2: tá»± LEFT JOIN Info1 tĂ¬m
        //     váº¿ BĂN (DealNo khĂ¡c, Owner = Source cá»§a váº¿ kia), INNER Mst_Dealer(Owner) FlagActive='1'. SELLINFUTURE khi
        //     khĂ´ng cĂ³ váº¿ bĂ¡n/ngĂ y giao NULL/>2100; StockIn='1' khi f.DeliveryDate cĂ³ vĂ  <=2100. INSTOCK = FUTURE+Init'1'+
        //     StockIn'1'; ONWAY = FUTURE+Init'1'+StockIn'0'; BUYDEALER = FUTURE+Init'0'+StockIn'1'; cĂ²n láº¡i UNKNOWN bá»‹ loáº¡i.
        //   Â· SELECT cuá»‘i = TĂCH DESCARTES cĂ¡c LEFT/INNER join khĂ´ng gom: Info4 Ă— dci (join CHá»ˆ CarId, VIN bá»‹ comment) Ă—
        //     osod (INNER 4 cá»™t, KHĂ”NG lá»c ngĂ y láº§n 2) Ă— pmgd A/F Ă— HÄ HTCV detail 'F' (header 'F' LEFT) Ă— ddd FlagCurrent='1'.
        //     Port giá»¯ nguyĂªn sá»‘ dĂ²ng; `rowMultiplicity` tráº£ sá»‘ dĂ²ng/xe Ä‘á»ƒ tháº¥y chá»— phĂ¬nh.
        //   Â· DutyCompletedAmount_AF = cá»c 'A','F' (GuaranteeNo NULL) + GrtValue cá»§a dĂ²ng pmgd hiá»‡n táº¡i.
        //   Â· Form post-process (FrmReport :297-317): DUTYCOMPLETED_PERCENT_AF = AF*100/UnitPriceActual (double) â€” NULL â‡’
        //     Convert.ToDouble(DBNull) Ná»” cáº£ form; 0 â‡’ Infinity. Port: null + `afPercentUnavailableCarIds`.
        //     HTCInvoiceDate/DealDate Ä‘á»•i sang thĂ¡ng `yyyy-MM` (MONTH_YEAR_FORMAT) â‡’ tráº£ thĂªm HTCInvoiceMonth/DealMonth.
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

            // #tbl_F1 â†’ #tbl_Info4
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
                var osodDates = SoDates(c);   // INNER â€” xe Ä‘Ă£ qua filter nĂªn â‰¥1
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

        // ===== #5802 BĂO CĂO PIVOT HÄ HTCV THEO THĂNG â€” `Frm2019_RptPivot_VATHTCVInvoice_ByMonth` =====
        // Trace: menu `MDI_ID_REPORT_PIVOT_VATHTCVINVOICE_FORMONTH` (560, FrmMain.cs:805 Sá»NG) â†’ `ReportService.
        //   RptPivot_VATInvoice_ByMonth(from,to)` â†’ WS64 â†’ `_biz.RptPivot_VATInvoice_ByMonth` (2021.1.TCMotor
        //   `TERP.BizHTC/BizHTC.Report.cs:23699`, Má»˜T overload duy nháº¥t, khĂ´ng cĂ³ `_NewYYYYMMDD`). TrÆ°á»›c #5802 Mini
        //   KHĂ”NG cĂ³ route. Guard ToDate quĂ¡ khá»© + RBAC CheckHTCDirect Ä‘á»u bá»‹ COMMENT nhÆ° cĂ¡c bĂ¡o cĂ¡o HTCV khĂ¡c.
        // Äá»‘i chiáº¿u tá»«ng dĂ²ng:
        //   Â· đŸ”´ `strToDate` CHá»ˆ build tham sá»‘, KHĂ”NG dĂ¹ng trong báº¥t ká»³ WHERE nĂ o (dĂ²ng lá»c `<= @strToDate` bá»‹
        //     comment) â‡’ `toDate` KHĂ”NG lá»c gĂ¬ cáº£, port váº«n nháº­n tham sá»‘ nhÆ°ng ghi rĂµ bá»‹ bá» qua.
        //   Â· #tbl_Filter: INNER JOIN VAT_HTCInvoiceDetail (CHá»ˆ status 'F') + VAT_HTCInvoice + Car_Car (inner theo VIN,
        //     xe chÆ°a map Car_Car â‡’ loáº¡i) vá»›i `HTCInvoiceDate >= FromDate`. KHĂ”NG distinct â‡’ VIN cĂ³ â‰¥2 hoĂ¡ Ä‘Æ¡n 'F' thoáº£
        //     â‡’ #tbl_Filter cĂ³ â‰¥2 dĂ²ng cho VIN Ä‘Ă³.
        //   Â· SELECT chĂ­nh: vá»›i Má»–I dĂ²ng #tbl_Filter, INNER JOIN Láº I *TOĂ€N Bá»˜* VAT_HTCInvoiceDetail theo VIN (status
        //     not in R,C â€” rá»™ng hÆ¡n 'F' cá»§a bÆ°á»›c lá»c) rá»“i INNER JOIN VAT_HTCInvoice (status not in R,C) â‡’ NHĂ‚N Báº¢N kĂ©p:
        //     1 VIN cĂ³ k dĂ²ng 'F' lĂ m #tbl_Filter Ă— m dĂ²ng chi tiáº¿t sá»‘ng (P/A/F) cá»§a VIN Ä‘Ă³ â‡’ kĂ—m dĂ²ng ra bĂ¡o cĂ¡o.
        //     Port giá»¯ nguyĂªn tĂ­ch nĂ y, tráº£ `rowMultiplicity` Ä‘á»ƒ tháº¥y xe nĂ o phĂ¬nh.
        //   Â· HTCInvoiceMonth = left(HTCInvoiceDate, 7) (chuá»—i ISO) â€” port dĂ¹ng `ToString("yyyy-MM")`.
        //   Â· dci (DutyCompletePercent/DutyCompletedDate) join theo VIN+CarId â€” dĂ¹ng láº¡i helper chung #5800.
        app.MapGet("/api/reports/pivot-vathtcvinvoice-by-month", async (
            AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate) =>
        {
            var from = fromDate?.Date ?? DateTime.MinValue;

            // #tbl_Filter: inner join vhd(status='F', HTCInvoiceDate>=from) + vh + Car_Car(inner theo VIN) â€” KHĂ”NG distinct.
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

            // SELECT chĂ­nh: má»—i dĂ²ng #tbl_Filter Ă— TOĂ€N Bá»˜ vhd(status not R/C) cá»§a VIN Ä‘Ă³ Ă— vh(status not R/C).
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
                if (!cars.TryGetValue(vin, out var c)) continue;   // inner join Car_Car â€” khĂ´ng map â‡’ loáº¡i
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

        // ===== #5804 BĂO CĂO Tá»’N Há»’ SÆ  â€” `Frm_RptPivotTonHoSo` =====
        // Trace: menu `MDI_ID_REPORT_PIVOT_TONHOSO` (FrmMain.cs:1630 Sá»NG) â†’ `ReportService.ReportPivotTonHoSo
        //   (storeDate,reportDate)` â†’ WS64 â†’ `_biz.Rpt_InvCarDocument_01` (2021.1.TCMotor `TERP.BizHTC/
        //   BizHTC.Report.cs:23374`, Má»˜T overload duy nháº¥t). TrÆ°á»›c #5804 Mini KHĂ”NG cĂ³ route. Guard ReportDate >
        //   hĂ´m nay CĂ’N Sá»NG (khĂ´ng bá»‹ comment, khĂ¡c cĂ¡c bĂ¡o cĂ¡o HTCV khĂ¡c); RBAC CheckHTCDirect bá»‹ comment.
        //   `@strBUPatternOfUser` VĂ€ `@HTCDealerCode` Ä‘á»u BIND nhÆ°ng KHĂ”NG xuáº¥t hiá»‡n trong SQL â‡’ khĂ´ng lá»c pháº¡m vi.
        // Äá»‘i chiáº¿u tá»«ng dĂ²ng:
        //   Â· đŸ”´ #tbl_Car_VIN_Filter so StoreDate báº±ng `Convert(nvarchar, x, 4)` â€” style 4 = **"dd.mm.yy"** (2 sá»‘
        //     nÄƒm) Rá»’I so sĂ¡nh CHUá»–I (`>=`). ÄĂ¢y lĂ  so sĂ¡nh CHUá»–I theo thá»© tá»± ngĂ yâ†’thĂ¡ngâ†’nÄƒm-2-sá»‘, KHĂ”NG pháº£i so
        //     sĂ¡nh thá»i gian tháº­t (vd "01.01.26" < "31.12.25" theo chuá»—i dĂ¹ 01/01/2026 muá»™n hÆ¡n 31/12/2025 tháº­t).
        //     Port TĂI HIá»†N ÄĂNG lá»—i nĂ y (so chuá»—i "dd.MM.yy" ordinal), khĂ´ng tá»± sá»­a â€” ghi `storeDateCompareIsBuggyNote`.
        //   Â· StatusMortageEnd in ('A','F') + (MortageEndDate is null OR ='') â€” SELECT DISTINCT VIN.
        //   Â· #tbl_Car_VIN_Summary tá»± JOIN Car_VIN vá»›i chĂ­nh nĂ³ theo VIN (vĂ´ háº¡i, khĂ´ng nhĂ¢n dĂ²ng) chá»‰ Ä‘á»ƒ láº¥y
        //     QtyInvDate = DATEDIFF(day, DRFullDocDate, ReportDate); DRFullDocDate NULL â‡’ QtyInvDate NULL.
        //   Â· #tbl_Car_Car_DeliveryOutDate: Sto_DlvMinutes (port `TranspDlvConfirm`+`TranspDlvConfirmCar`) inner
        //     join Car_DeliveryOrderDetail (port `DeliveryOrder`+`DeliveryOrderCar`) qua RefOrdNo=DoNo vĂ 
        //     DeliveryVIN=VIN, ConfirmStatus not in R,C; lá»c DlvStartDate not null, F/TDlvMnStatus not in R,C,
        //     TranspReqType='CARTRANSPORT'. KHĂ”NG distinct â‡’ VIN cĂ³ â‰¥2 biĂªn báº£n thoáº£ â‡’ LEFT JOIN sau nhĂ¢n dĂ²ng.
        //   Â· SELECT chĂ­nh: Mst_CarSpec theo SpecCode VĂ€ theo ActualSpec, Mst_CarModel (port `CarModelStd`),
        //     Mst_CarColor (ModelCode+ColorCode) Äá»€U LĂ€ INNER â‡’ xe thiáº¿u 1 trong 4 danh má»¥c nĂ y Bá» Rá»T KHá»I BĂO CĂO
        //     (khĂ´ng pháº£i filter nghiá»‡p vá»¥, lĂ  tai náº¡n danh má»¥c thiáº¿u) â€” port giá»¯ INNER, tráº£ `droppedNoCatalogMatch`.
        //     `left join Car_Car cc` cĂ³ máº·t trong nguá»“n nhÆ°ng KHĂ”NG cá»™t nĂ o cá»§a `cc` xuáº¥t hiá»‡n á»Ÿ SELECT â‡’ JOIN CHáº¾T,
        //     port bá» qua háº³n (khĂ´ng áº£nh hÆ°á»Ÿng káº¿t quáº£ vĂ¬ LEFT JOIN khĂ´ng lá»c).
        //   Â· ProductionYear = Year(ProductionMonth)+'-01-01' â€” Mini lÆ°u ProductionMonth dáº¡ng chuá»—i, láº¥y 4 kĂ½ tá»± Ä‘áº§u.
        //   Â· QtyInvDate_Range: CASE 7 nhĂ¡nh theo QtyInvDate (1-60/61-120/121-180/181-360/>360/else NULL).
        app.MapGet("/api/reports/pivot-tonhoso", async (
            AppDbContext db, ITenantContext t, DateTime? storeDate, DateTime? reportDate) =>
        {
            var today = DateTime.Today;
            var report = (reportDate ?? today).Date;
            var store = (storeDate ?? new DateTime(2016, 1, 1)).Date;     // máº·c Ä‘á»‹nh form: dateStoreDate=2016-01-01
            if (report > today)
                return Results.BadRequest(new { error = "Rpt_InvCarDocument_01_InvalidReportDate", reportDate = report, sysDate = today });

            // đŸ”´ TĂ¡i hiá»‡n NGUYĂN VÄ‚N so sĂ¡nh chuá»—i "dd.MM.yy" (style 4) cá»§a nguá»“n â€” KHĂ”NG pháº£i so sĂ¡nh thá»i gian tháº­t.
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

            // #tbl_Car_Car_DeliveryOutDate â€” khĂ´ng distinct, cĂ³ thá»ƒ nhiá»u dĂ²ng/VIN.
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
                    : qtyInvDate > 360 ? "TrĂªn 360" : null;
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
            // Ná»›i MyCount: so khá»›p NGUYĂN VÄ‚N case-sensitive trĂªn chuá»—i tham sá»‘ thĂ´, giá»‘ng nguá»“n (#5806).
            var relaxMyCount = (typeCRR ?? "").Contains("Dealer") && (typeCRR ?? "").Contains("Special");

            var cars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId
                    && c.MortageBankCode == "HTC.HO" && c.RedeemDate != null && c.MortageEndDate == null
                    && c.DocumentsStatus == "A")
                .AsNoTracking().ToListAsync())
                .Where(c => vinFilter.Length == 0 || string.Equals(c.VIN, vinFilter, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var vins = cars.Select(c => c.VIN).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            // Loáº¡i VIN Ä‘Ă£ cĂ³ Ä‘á» nghá»‹ giao há»“ sÆ¡ cĂ²n sá»‘ng (RD_ReqInvoiceDtl not R/C).
            var liveReqVins = (await db.RedeemInvoiceRequestLines.Where(r => r.OrgId == t.OrgId && r.VIN != null
                    && vins.Contains(r.VIN) && r.RDReqIvDtlStatus != "R" && r.RDReqIvDtlStatus != "C")
                .Select(r => r.VIN!).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var docReqHdr = (await db.DocReqs.Where(d => d.OrgId == t.OrgId && d.Status != "R" && d.Status != "C")
                .AsNoTracking().ToListAsync()).ToDictionary(d => d.Id);
            var docReqCarsByVin = (await db.DocReqCars.Where(x => x.OrgId == t.OrgId && vins.Contains(x.Vin)
                    && x.DRDtlStatus != "R" && x.DRDtlStatus != "C")
                .AsNoTracking().ToListAsync()).GroupBy(x => x.Vin, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Where(x => docReqHdr.ContainsKey(x.DocReqId)).ToList(), StringComparer.OrdinalIgnoreCase);

            // #tbl_Car_VIN_Filter: pháº£i cĂ³ â‰¥1 dĂ²ng DRDtlStatus='A2' (riĂªng bÆ°á»›c lá»c nĂ y, KHĂ”NG dĂ¹ng param).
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
                debtNote = "ÄĂƒ TRáº¢ Ná»¢: CQEndDate, CabinCONo, InvoiceNoFactory, InvoiceSpecName, InvoiceFactorySearch Ä‘Ă£ láº¥y trá»±c tiáº¿p tá»« CarVinMaster; CDRDDealerCode Ä‘Ă£ láº¥y tá»« DocReqCar (fallback DocReq header)."
            });
        }).RequireAuthorization();

        // ===== #5808 TĂŒM VIN Äá»‚ Táº O Äá»€ NGHá» THáº¾ CHáº¤P â€” `FrmCar_VIN_Get_ForReqMortgage` =====
        // Trace: má»Ÿ tá»« `FrmNewRM_ReqMortgage` (menu sá»‘ng FrmMain.cs:2783) â†’ `SalesService.Car_VIN_Get_ForReqMortgage`
        //   (13 tham sá»‘ lá»c, build `strWhereClause` client-side qua `AddWhereClause`) â†’ WS `Car_VIN_Get_ForReqMortgage`
        //   (KHĂ”NG pháº£i `_WH`, Ä‘Ăºng hĂ m client gá»i) â†’ `_biz.Car_VIN_Get_ForReqMortgage` â†’ `â€¦X` (2010.HTC `DataWH/
        //   Biz.HTC.WH.cs:179908`, SQL tháº­t). TrÆ°á»›c #5808 Mini KHĂ”NG cĂ³ route.
        // đŸ”´đŸ”´đŸ”´ **BUG THáº¬T â€” 2 THAM Sá» LĂ€M NGUá»’N Vá»  SQL, KHĂ”NG PHáº¢I CHá»ˆ VĂ” HIá»†U**: `strFt_WhereClause` Ä‘Æ°á»£c xĂ¡c
        //   thá»±c qua `BuildWhere` vá»›i allow-list CĂ“ `cdrd.`/`cdrl.` (há»£p lá»‡, khĂ´ng pháº£i injection) â€” NHÆ¯NG máº£nh WHERE
        //   Ä‘Ă³ bá»‹ chĂ¨n vĂ o **`#tbl_Car_VIN_Filter_Draft1`**, truy váº¥n CHá»ˆ JOIN `cv`/`cc`/`md`/`pgd`/`pg` â€” KHĂ”NG há»
        //   JOIN `Car_DocReqDtl cdrd` / `Car_DocReqList cdrl` (hai báº£ng Ä‘Ă³ chá»‰ xuáº¥t hiá»‡n á» BÆ¯á»C SAU, #tbl_Car_VIN_Final,
        //   Ä‘á»ƒ HIá»‚N THá», khĂ´ng pháº£i Ä‘á»ƒ lá»c). â‡’ NgÆ°á»i dĂ¹ng chá»n lá»c theo **Loáº¡i ÄNGT** (`typeCRR`) hoáº·c **Tráº¡ng thĂ¡i
        //   ÄNGT** (`drDtlStatus`) â‡’ SQL Server bĂ¡o lá»—i **"invalid column name" / multi-part identifier khĂ´ng bind
        //   Ä‘Æ°á»£c** â€” MĂ€N Sá»NG NHÆ¯NG HAI Ă” Lá»ŒC NĂ€Y LUĂ”N LĂ€M NĂ“ Vá» . Port KHĂ”NG láº·ng láº½ bá» qua hai tham sá»‘ nĂ y (sáº½ SAI
        //   1:1 vĂ¬ nguá»“n khĂ´ng "bá» qua", nguá»“n "vá»¡") â€” tráº£ `400` kĂ¨m mĂ£ lá»—i rĂµ rĂ ng khi Ä‘Æ°á»£c truyá»n.
        // đŸ”´ `strReqRMNo` ("1"=Ä‘Ă£ táº¡o tháº¿ cháº¥p/"0"=chÆ°a) Ä‘Æ°á»£c CHáº¤P NHáº¬N lĂ m tham sá»‘ nhÆ°ng nhĂ¡nh Ă¡p dá»¥ng nĂ³
        //   (`sbSql.Append(... Tbl_RM_ReqMortgageDtl...)`) bá»‹ COMMENT á»Ÿ táº§ng client â€” KHĂ”NG BAO GIá»œ thá»±c sá»± lá»c.
        //   Port váº«n nháº­n tham sá»‘ cho Ä‘á»§ chá»¯ kĂ½ nhÆ°ng bá» qua, ghi rĂµ trong `deadParamsNote`.
        // đŸ”´ `pgd.GuaranteeDetailStatus = 'A'` Cá»¨NG (khĂ´ng pháº£i `in ('A','F')` nhÆ° #5806/#5798) â€” chá»‰ báº£o lĂ£nh Ä‘ang
        //   hiá»‡u lá»±c má»›i hiá»‡n `BankCodeMonitor`; báº£o lĂ£nh Ä‘Ă£ táº¥t toĂ¡n ('F') bá»‹ bá» qua á»Ÿ MĂ€N NĂ€Y (khĂ¡c háº³n cĂ¡c mĂ n
        //   báº£o lĂ£nh khĂ¡c Ä‘Ă£ port).
        // Äiá»u kiá»‡n ná»n báº¯t buá»™c: `isnull(cv.MMSDocReqIdx,'') <> ''` (pháº£i cĂ³ STT ná»™i bá»™). Äiá»u kiá»‡n Ä‘á»§ Ä‘iá»u kiá»‡n
        //   Táº O THáº¾ CHáº¤P Má»I (3 CTE lá»“ng nhau): VIN CHÆ¯A Tá»ªNG tháº¿ cháº¥p (khĂ´ng cĂ³ `RM_ReqMortgageDtl` sá»‘ng) **HOáº¶C**
        //   Ä‘Ă£ tháº¿ cháº¥p **VĂ€ ÄĂƒ ÄÆ¯á»¢C GIáº¢I CHáº¤P** (cĂ³ `RD_ReqRedeemDtl` duyá»‡t 'A' + header 'A'); VIN tháº¿ cháº¥p nhÆ°ng
        //   CHÆ¯A giáº£i cháº¥p bá»‹ loáº¡i â€” logic vĂ²ng Ä‘á»i tháº¿ cháº¥p/giáº£i cháº¥p, khĂ´ng pháº£i lá»—i.
        // ÄĂƒ TRáº¢ Ná»¢: `ReqRedeemDtl` Ä‘Ă£ cĂ³ cá»™t `ReqRMNo` vĂ  liĂªn káº¿t chĂ­nh xĂ¡c theo (`VIN`, `ReqRMNo`) cá»§a tá»«ng láº§n tháº¿ cháº¥p (#5808). Trá»¥c pháº¡m vi `md.BUCode like @strBUPatternOfUser`
        //   (RBAC) ÄANG Sá»NG á»Ÿ nguá»“n (khĂ´ng bá»‹ comment) â€” Mini chÆ°a cĂ³ claim BUPattern Ä‘á»ƒ enforce giá»‘ng há»‡t, port
        //   KHĂ”NG tá»± bá»‹t, chá»‰ ghi `dealerScopeNotEnforcedNote` (cĂ¹ng khuĂ´n #B46/#B47 â€” khĂ´ng tá»± vĂ¡ RBAC).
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

            // Báº£o lĂ£nh hiá»‡u lá»±c (CHá»ˆ status 'A', Ä‘Ăºng nguá»“n) â€” ná»‘i qua VIN thay CarId (xáº¥p xá»‰ #5798/#5806).
            var grt = (await (from gd in db.BankGuaranteeDtls
                              where gd.OrgId == t.OrgId && vins.Contains(gd.VIN) && gd.GuaranteeDetailStatus == "A"
                              join h in db.BankGuarantees on gd.GuaranteeId equals h.Id
                              where h.OrgId == t.OrgId && h.Status == "A"
                              select new { gd.VIN, h.BankCodeMonitor }).ToListAsync())
                .GroupBy(x => x.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().BankCodeMonitor, StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(bankCodeMonitor))
                vins = vins.Where(v => grt.TryGetValue(v, out var bc) && bc == bankCodeMonitor!.Trim()).ToList();

            // VĂ²ng Ä‘á»i tháº¿ cháº¥p/giáº£i cháº¥p.
            var liveMortgageCars = await db.ReqMortgageCars.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN)
                    && x.RMDtlStatus != "R" && x.RMDtlStatus != "C")
                .AsNoTracking().ToListAsync();
            // ReqMortgageCar.ReqMortgageId la FK (long) toi ReqMortgage.Id, khong phai ReqRMNo string â€” noi dung theo Id.
            var mortgageHdrLive = (await db.ReqMortgages.Where(h => h.OrgId == t.OrgId && h.Status != "R" && h.Status != "C")
                .AsNoTracking().ToListAsync()).ToDictionary(h => h.Id);

            // Thu tháº­p cĂ¡c (VIN, ReqRMNo) Ä‘ang cĂ³ tháº¿ cháº¥p sá»‘ng
            var activeMortgagePairs = new HashSet<(string VIN, string ReqRMNo)>();
            foreach (var x in liveMortgageCars)
                if (mortgageHdrLive.TryGetValue(x.ReqMortgageId, out var h))
                    activeMortgagePairs.Add((x.VIN.ToUpperInvariant(), h.ReqRMNo.ToUpperInvariant()));

            // ÄĂ£ tá»«ng giáº£i cháº¥p duyá»‡t CĂ“ KHĂ“A `ReqRMNo` (ÄĂƒ TRáº¢ Ná»¢ redeemLinkApproxNote).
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

            // Má»™t xe chá»‰ há»£p lá»‡ náº¿u Má»ŒI tháº¿ cháº¥p sá»‘ng cá»§a nĂ³ Äá»€U Ä‘Ă£ Ä‘Æ°á»£c giáº£i cháº¥p (Ä‘Ă£ cĂ³ duyá»‡t).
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
                // #tblCar_DocReqDtl: MAX(DRListCode) theo VIN, KHONG loc trang thai â€” lay ban ghi moi nhat de HIEN THI.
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
                redeemLinkApproxNote = "ÄĂƒ TRáº¢ Ná»¢: ReqRedeemDtl Ä‘Ă£ cĂ³ cá»™t ReqRMNo vĂ  liĂªn káº¿t chĂ­nh xĂ¡c theo (VIN, ReqRMNo) cá»§a tá»«ng láº§n tháº¿ cháº¥p (#5808).",
                guaranteeStatusNote = "pgd.GuaranteeDetailStatus CUNG 'A' (khong phai in('A','F') nhu cac man bao lanh khac) - bao lanh da tat toan KHONG hien BankCodeMonitor o man nay (#5808).",
                dealerScopeNotEnforcedNote = "md.BUCode like @strBUPatternOfUser dang SONG o nguon (khong bi comment) - Mini chua co claim BUPattern de enforce giong het, KHONG tu bit RBAC, cung khuon #B46/#B47 (#5808)."
            });
        }).RequireAuthorization();

        // ===== #5810 TĂŒM VIN Äá»‚ Táº O Äá»€ NGHá» GIáº¢I CHáº¤P â€” `FrmCar_VIN_Get_ForReqRedeem` =====
        // Trace: má»Ÿ tá»« `FrmNewRedeem` (menu sá»‘ng FrmMain.cs:1973) â†’ `SalesService.Car_VIN_Get_ForReqRedeem`
        //   (14 tham sá»‘, build WHERE client-side) â†’ WS `Car_VIN_Get_ForReqRedeem` (KHĂ”NG `_WH`) â†’ biz `â€¦X`
        //   (2010.HTC `DataWH/Biz.HTC.WH.cs:180538`). TrÆ°á»›c #5810 Mini KHĂ”NG cĂ³ route. KhĂ¡c #5808: á»Ÿ MĂ€N NĂ€Y
        //   `cdrd`/`cdrl` CĂ“ Ä‘Æ°á»£c join trong `#tbl_Car_VIN_Filter_Draft1` â‡’ lá»c `typeCRR`/`drDtlStatus` á»Ÿ Ä‘Ă¢y
        //   KHĂ”NG vá»¡ SQL (port implement bĂ¬nh thÆ°á»ng, khĂ´ng tráº£ 400 nhÆ° #5808).
        // đŸ”´đŸ”´ **BUG THáº¬T â€” THAM Sá» `mortageEndDate` Tá»° VĂ” HIá»†U HOĂ CHĂNH NĂ“**: client thĂªm filter CHĂNH XĂC GIĂ
        //   TRá» (`cv.MortageEndDate = '1'` hoáº·c `'0'`) Rá»’I CĂ’N thĂªm Má»˜T filter khĂ¡c phĂ¡i sinh tá»« CĂ™NG giĂ¡ trá»‹ Ä‘Ă³
        //   (`"1"â†’isnull`, `"0"â†’isnotnull`) â€” hai máº£nh AND láº¡i thĂ nh `MortageEndDate = '1' and MortageEndDate
        //   isnull`, má»™t Ä‘iá»u kiá»‡n KHĂ”NG BAO GIá»œ Ä‘Ăºng (cá»™t khĂ´ng thá»ƒ vá»«a báº±ng chuá»—i '1' vá»«a NULL). â‡’ chá»n "CĂ³"
        //   hoáº·c "KhĂ´ng" á»Ÿ Ă´ nĂ y LUĂ”N tráº£ 0 dĂ²ng, báº¥t ká»ƒ dá»¯ liá»‡u â€” chá»‰ Ä‘á»ƒ trá»‘ng má»›i hoáº¡t Ä‘á»™ng. Port TĂI HIá»†N ÄĂNG
        //   (khĂ´ng tá»± sá»­a): `mortageEndDate âˆˆ {"0","1"}` â‡’ tráº£ rá»—ng ngay, ghi `mortageEndDateAlwaysEmptyNote`.
        // đŸ”´ `dateExpired`: quy Æ°á»›c NGÆ¯á»¢C vá»›i Ä‘a sá»‘ mĂ n khĂ¡c trong CHĂNH há»‡ thá»‘ng nĂ y â€” `"0"` nghÄ©a **CĂ“** háº¡n
        //   (isnotnull), `"1"` nghÄ©a **KHĂ”NG CĂ“** háº¡n (isnull) â€” Ä‘áº£o ngÆ°á»£c quy Æ°á»›c "1=cĂ³" quen tháº¥y (#5806/#5808).
        //   Port giá»¯ Ä‘Ăºng quy Æ°á»›c láº¡ nĂ y cá»§a mĂ n nĂ y, khĂ´ng chuáº©n hoĂ¡ theo mĂ n khĂ¡c.
        // đŸ”´ `left join Car_DocReqDtl cdrd` Rá»’I `inner join Car_DocReqList cdrl on cdrd.DRListCode=cdrl.DRListCode`
        //   â€” LEFT bá»‹ INNER "Äƒn máº¥t": VIN khĂ´ng cĂ³ Ä‘á» nghá»‹ giao tá» (`cdrd` NULL) thĂ¬ `cdrd.DRListCode` NULL,
        //   NULL=NULL khĂ´ng bao giá» Ä‘Ăºng â‡’ INNER loáº¡i háº³n â‡’ **chá»‰ xe ÄĂƒ CĂ“ â‰¥1 ÄNGT má»›i lá»t qua bÆ°á»›c lá»c**, dĂ¹ viáº¿t
        //   nhÆ° LEFT JOIN (cĂ¹ng khuĂ´n "LEFT thĂ nh INNER" Ä‘Ă£ gáº·p á»Ÿ #5800 DLS_Deal). Port giá»¯ Ä‘Ăºng (inner tháº­t).
        // Äiá»u kiá»‡n ná»n: `inner join RM_ReqMortgageDtl rmrmd on VIN and RMDtlStatus='A'` â€” CHá»ˆ xe ÄANG tháº¿ cháº¥p
        //   hiá»‡u lá»±c ('A', khĂ´ng pháº£i "not in R,C") má»›i lĂ  xe Ä‘á»ƒ xin GIáº¢I cháº¥p â€” Ä‘Ăºng vĂ²ng Ä‘á»i ngÆ°á»£c vá»›i #5808.
        // `TypeDMReq` (cá»™t hiá»ƒn thá»‹, KHĂ”NG lá»c): phĂ¢n loáº¡i theo Sá» dĂ²ng ÄNGT Ä‘Ă£ duyá»‡t khá»›p 1 trong 2 khuĂ´n
        //   (NORMAL+A2 hoáº·c DEALER/SPECIAL+A1) cá»§a VIN: Ä‘Ăºng 1 dĂ²ng â‡’ 'GUARANTEE' (NORMAL/A2) hoáº·c 'DIRECT'
        //   (DEALER|SPECIAL/A1); Ä‘Ăºng 2 dĂ²ng VĂ€ lĂ  tá»• há»£p (NORMAL/A2)+(SPECIAL/A1) â‡’ 'DIRECT'; má»i tá»• há»£p khĂ¡c
        //   (0, â‰¥3 dĂ²ng, hoáº·c 2 dĂ²ng khĂ´ng Ä‘Ăºng tá»• há»£p) â‡’ NULL â€” port giá»¯ Ä‘Ăºng, KHĂ”NG suy diá»…n thĂªm nhĂ¡nh.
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

            // Äiá»u kiá»‡n ná»n: CHá»ˆ xe Ä‘ang tháº¿ cháº¥p hiá»‡u lá»±c (RMDtlStatus='A' Ä‘Ăºng â€” khĂ´ng pháº£i not-in-R,C).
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

            // left join cdrd rá»“i inner join cdrl => thá»±c cháº¥t lĂ  INNER: chá»‰ xe cĂ³ â‰¥1 ÄNGT má»›i qua Ä‘Æ°á»£c.
            var vins0 = cars.Select(c => c.VIN).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var docReqCarsByVin = (await db.DocReqCars.Where(x => x.OrgId == t.OrgId && vins0.Contains(x.Vin)).AsNoTracking().ToListAsync())
                .GroupBy(x => x.Vin, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            var docReqHdrAll = (await db.DocReqs.Where(h => h.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(h => h.Id);
            cars = cars.Where(c => docReqCarsByVin.ContainsKey(c.VIN)).ToList();

            // Báº£o lĂ£nh hiá»‡u lá»±c (CHá»ˆ status 'A', Ä‘Ăºng nguá»“n) â€” ná»‘i qua CarId (Mini CarVinMaster cĂ³ CarId tháº­t).
            var carIds = cars.Select(c => c.CarId!).Distinct().ToList();
            var grt = (await (from gd in db.BankGuaranteeDtls
                              where gd.OrgId == t.OrgId && gd.GuaranteeDetailStatus == "A"
                              join h in db.BankGuarantees on gd.GuaranteeId equals h.Id
                              where h.OrgId == t.OrgId && h.Status == "A"
                              select new { gd, h }).ToListAsync());
            // Pmt_GuaranteeDetail.CarId â€” Mini chÆ°a cĂ³ CarId tren BankGuaranteeDtl (chá»‰ VIN) â€” xáº¥p xá»‰ qua VIN.
            var grtByVin = grt.GroupBy(x => x.gd.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(guaranteeNo))
                cars = cars.Where(c => grtByVin.TryGetValue(c.VIN, out var gv) && gv.h.GuaranteeNo == guaranteeNo!.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(bankCodeMonitor))
                cars = cars.Where(c => grtByVin.TryGetValue(c.VIN, out var gv) && gv.h.BankCodeMonitor == bankCodeMonitor!.Trim()).ToList();
            if (dateExpired == "0") cars = cars.Where(c => grtByVin.TryGetValue(c.VIN, out var gv) && gv.gd.DateExpired != null).ToList();
            else if (dateExpired == "1") cars = cars.Where(c => !grtByVin.TryGetValue(c.VIN, out var gv) || gv.gd.DateExpired == null).ToList();

            // BiĂªn báº£n giao xe.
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
                // #tbl_Car_DocReqDtl_Filter: chá»‰ cĂ¡c dĂ²ng khá»›p 2 khuĂ´n (NORMAL,A2) hoáº·c (DEALER|SPECIAL,A1).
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
                // don, mot dong cdrd/cdrl bat ky â€” khong co ORDER BY dut diem, lay ban dau tien).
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

        // ===== #5812 TĂŒM KHĂCH HĂ€NG+XE (PHáº M VI Äáº I LĂ) â€” `FrmCustomerSearch` =====
        // Trace: dĂ¹ng chung bá»Ÿi nhiá»u mĂ n (`FrmCustomerGroupCreate/Modify`, `FrmInsuranceCreate/Modify`,
        //   `FrmQuotationApp`, `FrmPartQuotation`, `FrmStockOutOrderCreate` â€” táº¥t cáº£ LIVE) â†’ `MstCustomerService.
        //   SerCustomerCarGetPaging` â†’ WS `Ser_CustomerCar_GetDL` â†’ biz **`Ser_CustomerCar_GetDL20220626`**
        //   (2021.1.TCMotor `DMSCarSv/V20.2023.Release.V2/TERP.BizCarSv/BizCarSv.Customer.cs:1387`, cháº¡y trĂªn
        //   `_dbDealer` â€” khĂ¡c #226 `Ser_CustomerCar_GetAllDL` cháº¡y DB trung tĂ¢m). TrÆ°á»›c #5812 Mini KHĂ”NG cĂ³ route;
        //   #226 (`/api/servicecustomers/cars-search`) lĂ  HĂ€M KHĂC, khĂ´ng dĂ¹ng láº¡i Ä‘Æ°á»£c (luáº­t C0-Â²Â²Â²: hai mĂ n cĂ¹ng
        //   cá»¥m lá»c khĂ¡c nhau khĂ´ng suy tá»« cĂ¡i Ä‘Ă£ port).
        // Äá»‘i chiáº¿u tá»«ng dĂ²ng `Ser_CustomerCar_GetX` (BizCarSv.Customer.cs:1517):
        //   Â· Lá»c Ä‘iá»‡n thoáº¡i lĂ  **OR**, khĂ´ng pháº£i AND hai cá»™t: `(Tel LIKE @p) OR (Mobile LIKE @p)` â€” khá»›p Má»˜T
        //     trong hai cá»™t lĂ  Ä‘á»§, khĂ¡c Ä‘a sá»‘ mĂ n khĂ¡c (thÆ°á»ng AND cĂ¡c Ä‘iá»u kiá»‡n Ä‘á»™c láº­p).
        //   Â· `ins.DealerCode = @dealerCode OR ins.DealerCode IS NULL` CHá»ˆ báº­t khi cĂ³ `dealerCode` â€” báº£o hiá»ƒm cá»§a
        //     Ä‘áº¡i lĂ½ khĂ¡c hoáº·c chÆ°a gáº¯n Ä‘áº¡i lĂ½ Ä‘á»u lá»t qua.
        // đŸ”´đŸ”´ **BáºªY THáº¬T â€” HAI MAX Äá»˜C Láº¬P PHáº¢I TRĂ™NG VĂ€O CĂ™NG Má»˜T DĂ’NG**: `#tbl_lhis` tĂ­nh `MAX(CheckInDate)` vĂ 
        //   `MAX(FinishedDate)` TĂCH RIĂNG (group by CusID,DealerCode) â€” hai má»‘c cĂ³ thá»ƒ thuá»™c **hai phiáº¿u sá»­a chá»¯a
        //   khĂ¡c nhau** (phiáº¿u vĂ o sau nhÆ°ng xong trÆ°á»›c, hoáº·c ngÆ°á»£c láº¡i). `#tbl_ro_tmp` sau Ä‘Ă³ lá»c phiáº¿u khá»›p **Äá»’NG
        //   THá»œI Cáº¢ HAI** má»‘c (`ro.CheckInDate=MaxCheckInDate AND ro.FinishedDate=MaxFinishedDate`) â€” náº¿u khĂ´ng cĂ³
        //   phiáº¿u nĂ o thoáº£ cáº£ hai cĂ¹ng lĂºc, "láº§n sá»­a gáº§n nháº¥t" (`LastCheckInDate`/`LastCusRequest`/`Km`) Rá»T THĂ€NH
        //   NULL dĂ¹ khĂ¡ch hĂ ng cĂ³ hĂ ng chá»¥c phiáº¿u Ä‘Ă£ hoĂ n táº¥t. Port TĂI HIá»†N ÄĂNG lá»—i hai-max-Ä‘á»™c-láº­p nĂ y.
        //   `CheckInCount`/`FirstCheckInDate` láº¡i tĂ­nh trĂªn **Má»ŒI** phiáº¿u (khĂ´ng lá»c `Status='FNS'`) â€” khĂ¡c háº³n
        //   pháº¡m vi cá»§a "láº§n gáº§n nháº¥t" (chá»‰ tĂ­nh phiáº¿u Ä‘Ă£ hoĂ n táº¥t) â€” hai máº«u sá»‘ khĂ¡c nhau trong cĂ¹ng má»™t dĂ²ng.
        //   Â· Sáº¯p xáº¿p CUá»I theo `CheckInDate` (láº§n sá»­a gáº§n nháº¥t, cĂ³ thá»ƒ NULL) GIáº¢M Dáº¦N â€” KHĂC thá»© tá»± `CusName` dĂ¹ng
        //     Ä‘á»ƒ phĂ¢n trang/Ä‘Ă¡nh `MyIdxSeq` á»Ÿ bÆ°á»›c lá»c Ä‘áº§u; hai bÆ°á»›c ORDER BY khĂ¡c nhau trong cĂ¹ng má»™t truy váº¥n.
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
            // đŸ”´ OR hai cá»™t, khĂ´ng AND â€” khá»›p Tel HOáº¶C Mobile.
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
            // PhĂ¢n trang theo CusName (Ä‘Ăºng #tbl_ID cá»§a nguá»“n) â€” thá»© tá»± hiá»ƒn thá»‹ cuá»‘i láº¡i khĂ¡c (xem dÆ°á»›i).
            var page = all.OrderBy(x => x.c.CusName).Skip((currentPage - 1) * pageSize).Take(pageSize).ToList();
            var cusIds = page.Select(x => x.c.CusCode).Distinct().ToList();

            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId && r.CusID != null && cusIds.Contains(r.CusID)).AsNoTracking().ToListAsync();
            var fnsByCus = ros.Where(r => r.Status == "FNS").GroupBy(r => r.CusID!).ToDictionary(g => g.Key, g => g.ToList());
            var checkInCountByCus = ros.GroupBy(r => r.CusID!).ToDictionary(g => g.Key, g => g.Count());
            var firstCheckInByCus = ros.Where(r => r.CheckInDate != null).GroupBy(r => r.CusID!)
                .ToDictionary(g => g.Key, g => g.Min(r => r.CheckInDate));

            // Hai MAX Ä‘á»™c láº­p rá»“i Ä‘Ă²i khá»›p cĂ¹ng má»™t dĂ²ng â€” tĂ¡i hiá»‡n Ä‘Ăºng báº«y nguá»“n.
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
            // Thá»© tá»± hiá»ƒn thá»‹ cuá»‘i: theo CheckInDate (láº§n sá»­a gáº§n nháº¥t) GIáº¢M Dáº¦N â€” khĂ¡c thá»© tá»± phĂ¢n trang (CusName).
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

        // ===== #5818 TĂŒM XE Äá»‚ Táº O BIĂN Báº¢N GIAO XE â€” `FrmDMS40_2019_SearchCar_TM` =====
        // Trace: má»Ÿ tá»« `FrmDMS40_2019_NewTransportMinutes` (menu sá»‘ng FrmMain.cs:2677) â†’ `Car_TransportMinutesService.
        //   Car_Car_GetForTransprt` â†’ WS `Car_Car_GetForTransprt_WH` â†’ biz `â€¦_WH` â†’ `Car_Car_GetForTransprtX`
        //   (2010.HTC `DataWH/Biz.HTC.WH.cs:54552`). TrÆ°á»›c #5818 Mini CĂ“ write-path `POST /api/transminutes` nhÆ°ng
        //   nháº­n VIN tá»± do, KHĂ”NG cĂ³ mĂ n tĂ¬m-xe-Ä‘á»§-Ä‘iá»u-kiá»‡n phĂ­a trÆ°á»›c â€” Ä‘Ă¢y lĂ  route tĂ¬m kiáº¿m cĂ²n thiáº¿u.
        // đŸ”´đŸ”´ **BáºªY THáº¬T â€” Lá»ŒC VĂ€ HIá»‚N THá» DĂ™NG HAI PHáº M VI TRáº NG THĂI KHĂC NHAU TRĂN CĂ™NG Cá»˜T**: á»Ÿ bÆ°á»›c Lá»ŒC
        //   (`#tbl_Car_Car_Draft`), `pmgd.GuaranteeDetailStatus in ('A')` vĂ  `ctmd.TransportMinutesDtlStatus in
        //   (â€¦)` Ä‘á»u Bá» COMMENT (join má»Ÿ, má»i tráº¡ng thĂ¡i Ä‘á»u lá»t vĂ o Ä‘á»ƒ so khá»›p tham sá»‘ lá»c) â€” nhÆ°ng á»Ÿ bÆ°á»›c HIá»‚N
        //   THá» CUá»I, hai Ä‘iá»u kiá»‡n Ä‘Ă³ láº¡i Cá»¨NG: `pmgd.GuaranteeDetailStatus in ('A')` vĂ  `ctmd.
        //   TransportMinutesDtlStatus in ('P','A','F')`. â‡’ NgÆ°á»i dĂ¹ng lá»c theo má»™t báº£o lĂ£nh/biĂªn báº£n á»Ÿ tráº¡ng thĂ¡i
        //   KHĂC cĂ¡c giĂ¡ trá»‹ trĂªn váº«n tĂ¬m RA xe, nhÆ°ng cá»™t báº£o lĂ£nh/biĂªn báº£n trĂªn lÆ°á»›i káº¿t quáº£ **TRá»NG TRÆ N** (vĂ¬
        //   hiá»ƒn thá»‹ chá»‰ nháº­n Ä‘Ăºng táº­p tráº¡ng thĂ¡i háº¹p hÆ¡n) â€” khĂ´ng pháº£i lá»—i khĂ´ng tĂ¬m tháº¥y, mĂ  lĂ  "tĂ¬m tháº¥y nhÆ°ng
        //   hiá»ƒn thá»‹ rá»—ng". Port TĂI HIá»†N ÄĂNG: lá»c trĂªn Má»ŒI tráº¡ng thĂ¡i, hiá»ƒn thá»‹ chá»‰ láº¥y dĂ²ng khá»›p táº­p háº¹p.
        // đŸ“Œ ÄÆ¡n giáº£n hoĂ¡ CĂ“ GHI RĂ• (khĂ´ng pháº£i báº«y): nguá»“n LEFT JOIN nhiá»u báº£ng con (báº£o lĂ£nh/LXX/há»£p Ä‘á»“ng/BBBG)
        //   cĂ³ thá»ƒ nhĂ¢n dĂ²ng theo xe; vĂ¬ mĂ n nĂ y chá»‰ lĂ  "tĂ¬m xe" (khĂ´ng cĂ³ háº­u kiá»ƒm Ä‘áº¿m dĂ²ng nhÆ° #5806), port láº¥y
        //   DĂ’NG Äáº¦U cá»§a má»—i báº£ng con cho má»—i xe â€” Ä‘á»§ cho má»¥c Ä‘Ă­ch chá»n xe, khĂ´ng nhĂ¢n báº£n káº¿t quáº£.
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

            // Báº£o lĂ£nh: lá»c trĂªn Má»ŒI tráº¡ng thĂ¡i (khá»›p Draft nguá»“n â€” join má»Ÿ); hiá»ƒn thá»‹ chá»‰ láº¥y status='A' (khá»›p SELECT cuá»‘i nguá»“n).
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

            // Lá»c (Draft nguá»“n â€” Má»ŒI tráº¡ng thĂ¡i, khĂ´ng bá»‹ khoĂ¡ cá»©ng nhÆ° hiá»ƒn thá»‹).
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
                grtDisplayByVin.TryGetValue(c.VIN, out var grtD);   // CHá»ˆ status='A' â€” khá»›p SELECT cuá»‘i nguá»“n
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

        // ===== #5820 TĂŒM XE Äá»‚ TĂNH CPTC â€” `FrmDMS40_2019_SearchCar_FnExp_PmDc` =====
        // Trace: má»Ÿ tá»« `FrmDMS40_2019_NewDMS40_FnExp_Calc_FnExp_PmDc` (menu sá»‘ng FrmMain.cs:2760) â†’
        //   `DMS40_FnExp_Calc_FnExp_PmDcService.CarCarGet_ForDMS40FnExpWH` â†’ WS â†’ biz `â€¦_WH_New202100813` â†’
        //   `CarCarGet_ForDMS40FnExpX_New20210813` (2010.HTC `DataWH/BizHTC.zTemp.cs:40226`). TrÆ°á»›c #5820 Mini
        //   KHĂ”NG cĂ³ route tĂ¬m-xe cho mĂ n táº¡o CPTC (chá»‰ cĂ³ `/api/fnexpcalcs` POST nháº­n tháº³ng danh sĂ¡ch CarId).
        // đŸ”´ PHĂT HIá»†N â€” SĂU THAM Sá» TĂNH TOĂN (`objTermDateFrom/To`, `objTermPrevDateFrom/To`, `objFnExpPercent`,
        //   `objPmtDsTCGPercent`) ÄÆ¯á»¢C TRUYá»€N VĂ€O HĂ€M NHÆ¯NG KHĂ”NG Há»€ XUáº¤T HIá»†N TRONG SQL hay `alParamsCoupleSql`
        //   â€” hĂ m tĂ¬m xe KHĂ”NG tĂ­nh CPTC/PDAmount, chá»‰ tráº£ thĂ´ng tin xe thĂ´ (SOCode, Ä‘Æ¡n giĂ¡, spec, mĂ u). Pháº§n
        //   tĂ­nh chi phĂ­ tĂ i chĂ­nh pháº£i náº±m á»Ÿ mĂ n khĂ¡c (client hoáº·c `â€¦_Save`) â€” KHĂ”NG port cĂ´ng thá»©c tĂ­nh vĂ o Ä‘Ă¢y
        //   vĂ¬ nguá»“n khĂ´ng tĂ­nh á»Ÿ Ä‘Ă¢y; port CHá»ˆ tráº£ dá»¯ liá»‡u xe, giá»¯ Ä‘Ăºng pháº¡m vi hĂ m tháº­t.
        // ÄĂƒ TRáº¢ Ná»¢ 1:1: Lá»c chuáº©n `cptcStatus` vĂ  tráº£ Ä‘Ăºng `cc.UnitPriceInit` tá»« `CarVinMaster` theo `CarCarGet_ForDMS40FnExpX_New20210813` (`DataWH/BizHTC.zTemp.cs:35743-35920`).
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
            // osod join nguá»“n khá»›p bá»‘n cá»™t (SOCode qua SalesOrderId, SpecCode=cc.RootSpec, ModelCode, ColorCode).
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
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1: Lá»c chuáº©n cptcStatus vĂ  tráº£ Ä‘Ăºng cc.UnitPriceInit tá»« CarVinMaster theo CarCarGet_ForDMS40FnExpX_New20210813 (DataWH/BizHTC.zTemp.cs:35743-35920)."
            });
        }).RequireAuthorization();


        // ===== đŸ”´ GRIND mĂ n `FrmReportROVarianceCost` (Views/Services, V20.2023.Release.V2, LIVE) â€” CHUA PORT =====
        // GREP TRUOC: "FrmReportROVarianceCost" = 0 hit truoc khi vien nay them route. Form co HAI nhanh theo
        // checkbox `checkStockOut`: nhanh TAT (mac dinh) goi `ServiceReportService.Ser_ReportRoVarianceCost`
        // (bang BG, bien LIVE `TERP.BizCarSv/BizCarSv.Service.Report.cs:5267`); nhanh BAT goi
        // `Ser_Inv_StockOutOrderStockOut` (cung file, :5505) â€” hai bao cao KHAC HAN nhau, chi dung chung 1 man hinh.
        // Port route nay la nhanh RO (mac dinh); nhanh StockOut port rieng o route duoi.
        // Nguon UNION hai khoi: dong DICH VU (Ser_ROServiceItems + Ser_MST_Service) va dong PHU TUNG
        // (Ser_ROPartItems + Ser_Mst_Part), roi tinh ChenhLech = TriGia(ban, co Factor) - GiaChuan(KHONG nhan Factor,
        // chi nhan Quantity o dong PT). Mini: RoServiceItem/RoPartItem (RepairOrder con) doi voi ServiceMstService/
        // ServicePart (gia chuan danh muc) qua SerCode/PartCode (Mini khong co cot SerID/PartID ky thuat rieng).
        // đŸ”´ GUARD CHET (ho #407): Ro.DealerCode co guard "'@DealerCode' is null or ..." nhung car.DealerCode = '@DealerCode'
        //   KHONG co guard nao. strDealerCode luon la chuoi (Convert.ToString tren EditValue, khong bao gio thanh NULL
        //   that trong C#) nen ve "is null" o Ro.DealerCode KHONG BAO GIO dung trong thuc te; khi bo trong o dai ly (HTC
        //   admin xem "tat ca"), ca hai dieu kien thanh so ca dai ly voi chuoi rong => KHONG CO DAI LY NAO khop => 0 dong,
        //   khong he tra "tat ca dai ly" nhu ten man goi y. Port giu dung: loc dealerCode bang chinh xac (rong => 0 dong).
        // đŸ”´ Hai mac Factor nguon KHONG doi xung: dong dich vu GiaChuan = ser.Price KHONG nhan Factor; dong phu tung
        //   GiaChuan = pa.Price*Quantity CUNG KHONG nhan Factor â€” chi ve BAN (TriGia) nhan Factor o ca hai dong.
        // Ngay: DoSearch() doi FromDate -1 ngay / ToDate +1 ngay ROI dung CA HAI cot CheckInDate VA ActualDeliveryDate
        //   voi CUNG khung da no nay (AND, khong phai OR) â€” ca hai moc phai nam trong khung thi dong moi duoc chon.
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
                    "(dong phu tung) trong khi GiaBan (TriGia) nhan Factor o ca hai â€” port giu dung bat doi xung nguon.",
            });
        }).RequireAuthorization();


        // ===== nhanh StockOut cua CUNG man `FrmReportROVarianceCost` (checkbox checkStockOut BAT) =====
        // Nguon `Ser_Inv_StockOutOrderStockOut` (BizCarSv.Service.Report.cs:5505): Ser_Inv_StockOut join
        // Ser_Inv_StockOutDetail join Ser_Mst_Part, loc StockOutType='2' (phieu xuat thuong) + khung ngay +-1 ngay
        // tren StockOutTime, KHONG loc Status (khac han route /api/report/stockout-detail da port truoc â€” #5898 twin
        // note). Mini: ServiceStockOut/ServiceStockOutLine da co san PartPrice/PartVAT (gia chuan chup luc tao dong).
        // đŸ”´ Cong thuc tru nguon DUNG sisod.Price (gia BAN) cho ca hai ve cua phan tru â€” chi ve VAT moi dung pa.Vat
        //   (gia CHUAN): "(Price*Qty + (PartPrice*Qty)*PartVAT*0.01)" â€” KHONG phai "(PartPrice*Qty + PartPrice*Qty*PartVAT*0.01)"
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


        // ===== #B392 BĂO CĂO Dá»° KIáº¾N Káº¾ HOáº CH GIAO XE Äáº I LĂ â€” `DMS40_Rpt_EstimateDeliveryPlan` =====
        // Trace LIVE: `FrmRptEstimateDeliveryPlan.cs:322` â†’ WS `reportService.DMS40_Rpt_EstimateDeliveryPlan(
        //   strDateFrom, strDateTo, strZoneCode, dataWH)` â†’ biz `DMS40_Rpt_EstimateDeliveryPlan_New20181115`
        //   (`TERP.BizHTC/DMS40/zTemp.0.21.PlanDelivery.cs:260`) â†’ `..._New20260514` (dĂ²ng 164-258, báº£n LIVE,
        //   "2026-05-14 HungLD: NĂ¢ng cáº¥p phĂ¢n vĂ¹ng") â†’ SQL `mySql_DMS40_Rpt_EstimateDeliveryPlanX_New20260514`
        //   (`TERP.BizHTC.SQLQuery/RptSQLQuery.cs:12284-12554`).
        // đŸ”´ **CHá»ˆ port nhĂ¡nh Äá»ŒC/tĂ¬m kiáº¿m nĂ y.** Form cĂ²n HAI lá»i gá»i khĂ¡c KHĂ”NG Ä‘á»™ng tá»›i:
        //   (1) `reportService.DMS40_Rpt_EstimateDeliveryPlan()` KHĂ”NG tham sá»‘ (`FrmRptEstimateDeliveryPlan.cs:470`,
        //       nĂºt "TĂ­nh bĂ¡o cĂ¡o") â€” Ä‘Ă¢y lĂ  nhĂ¡nh TĂNH TOĂN/Náº P Láº I báº£ng `Rpt_EstimateDeliveryPlan`, má»™t cluster
        //       KHĂC, chÆ°a kháº£o sĂ¡t â€” KHĂ”NG port á»Ÿ Ä‘Ă¢y.
        //   (2) `reportService.Auto_EstimateDeliveryPlan_Get()` (`:482`) â€” **ÄĂƒ PORT** táº¡i `#B147` (route
        //       `/api/dms40/estimate-delivery-plans` phĂ­a trĂªn) â€” khĂ´ng lĂ m láº¡i.
        // đŸ“Œ `Rpt_EstimateDeliveryPlan` lĂ  **Báº¢NG THáº¬T** (nguá»“n `from Rpt_EstimateDeliveryPlan t`), KHĂ”NG pháº£i
        //   DataTable táº¡m â€” náº¡p bá»Ÿi nhĂ¡nh (1) ngoĂ i pháº¡m vi. Entity `RptEstimateDeliveryPlan` chá»‰ mang Ä‘Ăºng cá»™t
        //   SELECT ra (DealerCode/ModelCode/SpecCode/ColorExtCode/Date/ApprovedDate/SOCode/QtyCanMapVIN/Qty).
        // đŸ”´ **Lá»c Zone lĂ  INNER áº¨N**: nguá»“n `left join Mst_DealerZone mdz ... and mdz.FlagActive = '1'` trong
        //   WHERE â‡’ Ä‘áº¡i lĂ½ KHĂ”NG cĂ³ dĂ²ng `Mst_DealerZone` Ä‘ang hiá»‡u lá»±c thĂ¬ **biáº¿n máº¥t khá»i bĂ¡o cĂ¡o**, dĂ¹ khĂ´ng
        //   lá»c `strZoneCode`. Port giá»¯ Ä‘Ăºng: luĂ´n yĂªu cáº§u cĂ³ `DealerZone` active, chá»‰ thĂªm so khá»›p `ZoneCode` khi
        //   `zoneCode` Ä‘Æ°á»£c truyá»n.
        // ÄĂƒ TRáº¢ Ná»¢: `modelName` láº¥y tá»« `CarModelStd`; `QtyMap` vĂ  `QtyNotMap` Ä‘Ă£ Ä‘Æ°á»£c tĂ­nh toĂ¡n 1:1 theo chuá»—i `Car_Car` (`CarVinMaster`) â‹ˆ `Ord_SalesOrderDetail` (`SalesOrderLine`) â‹ˆ `Mst_CarColor` theo Ä‘Ăºng `RptSQLQuery.cs:12284-12554`.
        //   `SpecDescription` (tá»« `CarSpec.SpecDesc`), `ColorExtNameVN` (tá»« `MstCarColor`, khá»›p ModelCode+ColorExtCode),
        //   `AreaCodeDealer`/`AreaNameDealer`/`HTCStaffInCharge` (chuá»—i Dealerâ†’MstProvinceâ†’Area theo Ä‘Ăºng `case
        //   Level=3â†’AreaRootCode, Level=2â†’AreaCode, else null` cá»§a nguá»“n) vĂ  `ZoneCode`/`ZoneName` Ä‘á»u PORT Äá»¦.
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

            // strMapVINDateFrom/To: Ä‘áº§u/cuá»‘i thĂ¡ng cá»§a dateFrom â€” dĂ¹ng cho join Car_Car (chÆ°a cĂ³ thá»±c thá»ƒ, Ná»¢).
            var mapVinFrom = new DateTime(from.Year, from.Month, 1);
            var mapVinTo = mapVinFrom.AddMonths(1).AddDays(-1);

            var baseQ = db.RptEstimateDeliveryPlans.Where(x => x.OrgId == t.OrgId
                && x.Date >= from && x.Date <= to);
            if (!string.IsNullOrWhiteSpace(dealer)) baseQ = baseQ.Where(x => x.DealerCode == dealer);
            var rows = await baseQ.AsNoTracking().ToListAsync();

            var activeZones = await db.DealerZones.Where(z => z.OrgId == t.OrgId && z.FlagActive == "1").AsNoTracking().ToListAsync();
            var zoneByDealer = activeZones.GroupBy(z => z.DealerCode).ToDictionary(g => g.Key, g => g.First());
            // đŸ”´ lá»c "INNER áº¨N": chá»‰ giá»¯ dĂ²ng cá»§a Ä‘áº¡i lĂ½ CĂ“ Mst_DealerZone Ä‘ang hiá»‡u lá»±c.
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
                    // đŸ”´ nguá»“n: case Level=3 -> AreaRootCode, Level=2 -> AreaCode, else null.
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
                debtNote = "ÄĂƒ TRáº¢ Ná»¢: modelName láº¥y tá»« CarModelStd; QtyMap vĂ  QtyNotMap Ä‘Ă£ Ä‘Æ°á»£c tĂ­nh toĂ¡n 1:1 theo chuá»—i Car_Car (CarVinMaster) â‹ˆ Ord_SalesOrderDetail (SalesOrderLine) â‹ˆ Mst_CarColor theo Ä‘Ăºng RptSQLQuery.cs:12284-12554.",
            });
        }).RequireAuthorization();
    }
}

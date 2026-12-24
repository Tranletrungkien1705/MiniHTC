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
    internal static void MapLegacyPart18(this WebApplication app)
    {

        // ===== Khoang sửa chữa (Cavity — port 1:1 FrmCavityCreate/Search, TCMotor) =====
        // ===== 🔴 #296 KHOANG ĐANG / KHÔNG CÒN SỬ DỤNG — `Ser_CavityGetStatus` (`BizCarSv.Service.cs:13360`) =====
        // Trạng thái sử dụng **KHÔNG lưu thành cột** — nguồn TÍNH từ cặp `StartUseDate`/`FinishUseDate` so với
        //   `GetDate()`, và so cả `is null` LẪN `= ''` (cột lưu kiểu CHUỖI):
        //
        //   ĐANG dùng  ⇔  `StartUseDate` rỗng/null
        //                 HOẶC (`StartUseDate <= nay` VÀ `FinishUseDate` rỗng/null)
        //                 HOẶC (`StartUseDate <= nay` VÀ `FinishUseDate >= nay`)
        //   KHÔNG dùng ⇔  `StartUseDate > nay`   HOẶC   (`FinishUseDate` khác rỗng VÀ `< nay`)
        //
        // 🔴 ĐIỂM DỄ PORT SAI: **"chưa tới ngày bắt đầu" (`StartUseDate > nay`) bị xếp vào nhóm KHÔNG CÒN SỬ DỤNG**,
        //   chung với "đã hết hạn". Nguồn chỉ có HAI nhóm, không tách "chưa hiệu lực" thành nhóm thứ ba.
        app.MapGet("/api/cavities/usestatus", async (AppDbContext db, ITenantContext t, string? inUse) =>
        {
            var rows = await db.Cavities.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var now = DateTime.Now;
            static bool Empty(string? v) => string.IsNullOrWhiteSpace(v);
            static DateTime? D(string? v) => DateTime.TryParse(v, out var d) ? d : null;

            bool InUse(Cavity c)
            {
                if (Empty(c.StartUseDate)) return true;
                var s = D(c.StartUseDate);
                if (s is null || s > now) return false;          // chưa tới ngày bắt đầu ⇒ KHÔNG dùng
                if (Empty(c.FinishUseDate)) return true;
                var f = D(c.FinishUseDate);
                return f is not null && f >= now;
            }

            var items = rows.Select(c => new
            {
                c.CavityNo, c.CavityName, c.CavityType, c.DealerCode, c.Status, c.FlagActive,
                c.StartUseDate, c.FinishUseDate,
                inUse = InUse(c),
            }).ToList();
            if (inUse == "1") items = items.Where(x => x.inUse).ToList();
            else if (inUse == "0") items = items.Where(x => !x.inUse).ToList();

            return Results.Ok(new { count = items.Count, items,
                note = "Chưa tới ngày bắt đầu được xếp vào nhóm KHÔNG CÒN sử dụng (đúng nguồn — chỉ có 2 nhóm)." });
        }).RequireAuthorization();


        // #296 SỬA khoang — nguồn có `Ser_CavityUpdate` riêng (`Service.cs:12971`), port cũ chỉ có upsert + toggle.
        // #945: nguồn khoá thật là `CavityID` (PK số) + `(CavityNo, DealerCode)` — route dùng `CavityNo` làm khoá nên
        // thêm `dealerCode` (tuỳ chọn) để phân biệt khi hai đại lý cùng dùng một mã khoang (nay Create đã cho phép).
        app.MapPut("/api/cavities/{code}", async (string code, CavityUpdateDto dto, AppDbContext db, ITenantContext t, string? dealerCode, string? partnerUserCode) =>
        {
            var no = code.Trim().ToUpperInvariant();
            var dl = dealerCode?.Trim().ToUpperInvariant();
            var c = await db.Cavities.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CavityNo == no && (dl == null || x.DealerCode == dl));
            if (c is null) return Results.NotFound(new { error = "ErrCarSv.Ser_CavityNo_NotFound", cavityNo = no });

            if (dto.CavityName != null) c.CavityName = dto.CavityName;
            if (dto.CavityType != null) c.CavityType = dto.CavityType;
            if (!string.IsNullOrWhiteSpace(dto.DealerCode)) c.DealerCode = dto.DealerCode.Trim().ToUpperInvariant();
            // Nguồn chỉ ghi Note/IsActive/Status khi tham số KHÁC RỖNG (xem Ser_CavityCreate:12813-12827).
            if (!string.IsNullOrWhiteSpace(dto.Note)) c.Note = dto.Note;
            if (!string.IsNullOrWhiteSpace(dto.IsActive)) c.FlagActive = dto.IsActive!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.Status)) c.Status = dto.Status!.Trim();
            if (dto.StartUseDate != null) c.StartUseDate = dto.StartUseDate;
            if (dto.FinishUseDate != null) c.FinishUseDate = dto.FinishUseDate;
            // #1102 SỬA BUG THẬT: nguồn `Ser_CavityUpdate` (Service.cs:13672) ghi LogLUBy = strPartnerUserCode
            // (actor server) — port cũ nhận thẳng dto.LogLUBy tự client gửi. Đổi sang partnerUserCode đúng quy ước.
            var now = DateTime.Now;
            c.LogLUDateTime = now;
            c.LogLUBy = (partnerUserCode ?? "system").Trim();
            c.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                c.Id, c.CavityNo, c.DealerCode, c.CavityName, c.CavityType, c.CompartmentType, c.Status,
                c.StartUseDate, c.FinishUseDate, c.Note, c.FlagActive,
                c.CreatedDate, c.CreatedBy, c.LogLUDateTime, c.LogLUBy, c.CreatedAt, c.UpdatedAt,
                updated = true
            });
        }).RequireAuthorization();


        app.MapGet("/api/cavities", async (AppDbContext db, ITenantContext t, string? q, string? compartment, string? active) =>
        {
            var query = db.Cavities.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.CavityNo.Contains(q!) || (x.CavityName != null && x.CavityName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(compartment)) query = query.Where(x => x.CompartmentType == compartment);
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderBy(x => x.CavityNo).Take(500)
                // #296 §12: cột bổ sung có mặt ở CẢ GET lẫn POST
                .Select(x => new { x.Id, x.CavityNo, x.CavityName, x.CompartmentType, x.StartUseDate, x.FinishUseDate, x.Note, x.FlagActive,
                    x.DealerCode, x.CavityType, x.Status,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt }).ToListAsync();   // #1476: nguồn Ser_CavityGet SELECT ca.* ⇒ echo đủ cột (POST đã ghi #1047, GET chưa echo)
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/cavities/{code}", async (string code, AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            var no = code.Trim().ToUpperInvariant();
            var dl = dealerCode?.Trim().ToUpperInvariant();
            var x = await db.Cavities.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CavityNo == no && (dl == null || c.DealerCode == dl));
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_CavityNo_NotFound", cavityNo = no });
            return Results.Ok(new
            {
                x.Id, x.CavityNo, x.CavityName, x.CompartmentType, x.StartUseDate, x.FinishUseDate, x.Note, x.FlagActive,
                x.DealerCode, x.CavityType, x.Status,
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapGet("/api/cavities/{dealerCode}/{code}", async (string dealerCode, string code, AppDbContext db, ITenantContext t) =>
        {
            var no = code.Trim().ToUpperInvariant();
            var dl = dealerCode.Trim().ToUpperInvariant();
            var x = await db.Cavities.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CavityNo == no && c.DealerCode == dl);
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_CavityNo_NotFound", dealerCode = dl, cavityNo = no });
            return Results.Ok(new
            {
                x.Id, x.CavityNo, x.CavityName, x.CompartmentType, x.StartUseDate, x.FinishUseDate, x.Note, x.FlagActive,
                x.DealerCode, x.CavityType, x.Status,
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #945 companion-scan (#400/#401 mở rộng CheckExist*): `CheckCavityFieldEmpty`/`CheckExistCavityNo`
        // (`BizCarSv.Service.cs:13275/:13304`) — #296 ĐÃ thêm cột `DealerCode` vào entity/DTO, nhưng Create KHÔNG
        // dùng đúng nó =====
        // Nguồn bắt buộc `strDealerCode` không rỗng (`CheckCavityFieldEmpty`, ném `Ser_Engineer_DealerEmpty` — mã lỗi
        // VAY từ cụm Engineer, giữ nguyên vì đây là 1:1) và khoá trùng mã là CẶP `(CavityNo, DealerCode)`
        // (`CheckExistCavityNo`), KHÔNG PHẢI riêng `CavityNo`. Create cũ (Mini) không set `DealerCode` khi tạo mới VÀ
        // tra trùng chỉ theo `CavityNo` — hai đại lý không thể cùng dùng một mã khoang dù nguồn cho phép, trong khi PUT
        // (Update, đã port đúng ở #296) đã set `DealerCode` — bất đối xứng Create/Update (luật #404).
        app.MapPost("/api/cavities", async (CavityDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.CavityNo)) return Results.BadRequest(new { error = "ErrCarSv.Ser_Cavity_CavityNoEmpty", message = "Chưa nhập mã khoang." });
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ErrCarSv.Ser_Cavity_DealerEmpty", message = "Chưa có mã đại lý." });
            if (string.IsNullOrWhiteSpace(dto.CavityName)) return Results.BadRequest(new { error = "ErrCarSv.Ser_Cavity_CavityNameEmpty", message = "Chưa nhập tên khoang." });
            if (!string.IsNullOrWhiteSpace(dto.IsActive) && dto.IsActive != "0" && dto.IsActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "Cờ hoạt động không hợp lệ." });
            // #249: `FrmCavityCreate.cs:93` `regex.IsMatch(txtCavityNo.Text)`
            if (HasSpecialChar(dto.CavityNo!.Trim()))
                return Results.BadRequest(new { error = "Mã khoang không được phép chứa các ký tự đặc biệt" });
            var code = dto.CavityNo.Trim().ToUpperInvariant();
            var dl = dto.DealerCode!.Trim().ToUpperInvariant();
            var ex = await db.Cavities.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CavityNo == code && x.DealerCode == dl);
            var now = DateTime.Now;
            var by = (partnerUserCode ?? "system").Trim();
            // `CheckExistCavityNo` (BizCarSv.Service.cs:13275) — Ser_CavityCreate ném `Ser_CavityNo_Exist` khi cặp
            // (CavityNo, DealerCode) đã có. Trước đây nhánh này là UPSERT (nuốt guard); muốn sửa dùng PUT /api/cavities/{code}.
            if (ex is not null)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_CavityNo_Exist", message = "Mã khoang đã tồn tại.", cavityNo = code, dealerCode = dl });
            // #1047: nguồn `Ser_CavityCreate` ghi VÔ ĐIỀU KIỆN CreatedDate/CreatedBy/LogLUDateTime/LogLUBy
            // cùng giá trị strTDate/strPartnerUserCode lúc TẠO — thiếu hẳn ở port cũ.
            var r = new Cavity
            {
                OrgId = t.OrgId, CavityNo = code, DealerCode = dl, CavityName = dto.CavityName, CompartmentType = dto.CompartmentType,
                StartUseDate = dto.StartUseDate, FinishUseDate = dto.FinishUseDate, Note = dto.Note, FlagActive = dto.IsActive ?? "1",
                CavityType = dto.CavityType, Status = dto.Status,   // #1005
                CreatedDate = now, CreatedBy = by, LogLUDateTime = now, LogLUBy = by,
                CreatedAt = now, UpdatedAt = now
            };   // #1047
            db.Cavities.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new
            {
                r.Id, r.CavityNo, r.DealerCode, r.CavityName, r.CavityType, r.CompartmentType, r.Status,
                r.StartUseDate, r.FinishUseDate, r.Note, r.FlagActive,
                r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, r.CreatedAt, r.UpdatedAt,
                updated = false
            });
        }).RequireAuthorization();


        app.MapPost("/api/cavities/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            code = code.Trim().ToUpperInvariant();
            var x = await db.Cavities.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.CavityNo == code);
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_CavityNo_NotFound", cavityNo = code });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            // #1206 SUA BUG THAT: nhat quan voi POST cung bang (#1102/#1124, Ser_CavityUpdate luon ghi
            // LogLUDateTime/LogLUBy khi sua khoang) — toggle truoc do khong dong dau cot nao.
            var now = DateTime.Now;
            var by = (partnerUserCode ?? "system").Trim();
            x.LogLUDateTime = now; x.LogLUBy = by; x.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { x.CavityNo, flagActive = x.FlagActive, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/cavities/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var no = code.Trim().ToUpperInvariant();
            var c = await db.Cavities.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CavityNo == no);
            if (c is null) return Results.NotFound(new { error = "ErrCarSv.Ser_CavityNo_NotFound", cavityNo = no });
            db.Cavities.Remove(c);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no });
        }).RequireAuthorization();


        // ===== #145 Cấp bảo dưỡng theo mốc km (MaintenanceLevelMst — port 1:1 FrmMstMaintenanceLevelMng, TCMotor) =====
        app.MapGet("/api/maintenancelevels", async (AppDbContext db, ITenantContext t, string? active) =>
        {
            var query = db.MaintenanceLevelMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderBy(x => x.Km).Take(500)
                .Select(x => new { x.Id, x.Km, x.MaintenanceCount, x.Note, x.FlagActive, x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #145 #Round160 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/maintenancelevels/{km:int}", async (int km, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.MaintenanceLevelMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Km == km);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROMaintanceSetting_NotFound", km });
            return Results.Ok(new { row.Id, row.Km, row.MaintenanceCount, row.Note, row.FlagActive, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        // Upsert theo mốc km (mỗi mốc km 1 cấp bảo dưỡng).
        app.MapPost("/api/maintenancelevels", async (MaintenanceLevelDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Km <= 0 || dto.MaintenanceCount <= 0)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_ROMaintanceSetting_Save_InvalidValue", message = "Mốc km và số lần bảo dưỡng phải lớn hơn 0." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var ex = await db.MaintenanceLevelMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Km == dto.Km);
            if (ex is not null)
            {
                ex.MaintenanceCount = dto.MaintenanceCount;
                ex.Note = dto.Note;
                ex.FlagActive = fa;
                ex.LogLUDateTime = now;
                ex.LogLUBy = who;
                ex.UpdatedAt = now;
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.Id, ex.Km, ex.MaintenanceCount, ex.Note, ex.FlagActive, ex.CreatedAt, ex.CreatedDate, ex.CreatedBy, ex.LogLUDateTime, ex.LogLUBy, ex.UpdatedAt, updated = true });
            }
            var r = new MaintenanceLevelMst
            {
                OrgId = t.OrgId,
                Km = dto.Km,
                MaintenanceCount = dto.MaintenanceCount,
                Note = dto.Note,
                FlagActive = fa,
                CreatedDate = dto.CreatedDate ?? now,
                CreatedBy = dto.CreatedBy ?? who,
                LogLUDateTime = now,
                LogLUBy = who,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.MaintenanceLevelMsts.Add(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { r.Id, r.Km, r.MaintenanceCount, r.Note, r.FlagActive, r.CreatedAt, r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, r.UpdatedAt, updated = false });
        }).RequireAuthorization();


        app.MapPut("/api/maintenancelevels/{km:int}", async (int km, MaintenanceLevelDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (km <= 0 || dto.MaintenanceCount <= 0)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_ROMaintanceSetting_Save_InvalidValue", message = "Mốc km và số lần bảo dưỡng phải lớn hơn 0." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });
            var ex = await db.MaintenanceLevelMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Km == km);
            if (ex is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROMaintanceSetting_NotFound", km });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            ex.MaintenanceCount = dto.MaintenanceCount;
            ex.Note = dto.Note;
            ex.FlagActive = fa;
            ex.LogLUDateTime = now;
            ex.LogLUBy = who;
            ex.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { ex.Id, ex.Km, ex.MaintenanceCount, ex.Note, ex.FlagActive, ex.CreatedAt, ex.CreatedDate, ex.CreatedBy, ex.LogLUDateTime, ex.LogLUBy, ex.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/maintenancelevels/{km:int}/toggle", async (int km, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var x = await db.MaintenanceLevelMsts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.Km == km);
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROMaintanceSetting_NotFound", km });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            x.LogLUDateTime = DateTime.Now;
            x.LogLUBy = who;
            x.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { x.Km, flagActive = x.FlagActive, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/maintenancelevels/{km:int}", async (int km, AppDbContext db, ITenantContext t) =>
        {
            var x = await db.MaintenanceLevelMsts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.Km == km);
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROMaintanceSetting_NotFound", km });
            db.MaintenanceLevelMsts.Remove(x);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = km });
        }).RequireAuthorization();


        // ===== #145 Phụ tùng phát sinh (ExtraPartMst — port 1:1 FrmMstExtraPartsMng, TCMotor) =====
        app.MapGet("/api/extraparts", async (AppDbContext db, ITenantContext t, string? q, string? active) =>
        {
            var query = db.ExtraPartMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.PartCode.Contains(q!) || (x.PartName != null && x.PartName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderBy(x => x.PartCode).Take(500)
                .Select(x => new { x.Id, x.PartCode, x.PartName, x.Unit, x.Price, x.MaxQuantity, x.FlagActive, x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #145 #Round160 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/extraparts/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.ExtraPartMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_PartExtra_NotFound", code = c });
            return Results.Ok(new { row.Id, row.PartCode, row.PartName, row.Unit, row.Price, row.MaxQuantity, row.FlagActive, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        // Upsert theo mã phụ tùng phát sinh.
        app.MapPost("/api/extraparts", async (ExtraPartDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.PartCode)) return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_PartExtraSave_PartExIDNotExistInList", message = "Chưa nhập mã phụ tùng." });
            if (string.IsNullOrWhiteSpace(dto.PartName)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa nhập tên phụ tùng." });
            if (dto.Price < 0 || dto.MaxQuantity < 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_NOT_NUMERIC", message = "Giá/SL tối đa không hợp lệ." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });
            var code = dto.PartCode.Trim().ToUpperInvariant();
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var ex = await db.ExtraPartMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == code);
            if (ex is not null)
            {
                ex.PartName = dto.PartName;
                ex.Unit = dto.Unit;
                ex.Price = dto.Price;
                ex.MaxQuantity = dto.MaxQuantity;
                ex.FlagActive = fa;
                ex.LogLUDateTime = now;
                ex.LogLUBy = who;
                ex.UpdatedAt = now;
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.Id, ex.PartCode, ex.PartName, ex.Unit, ex.Price, ex.MaxQuantity, ex.FlagActive, ex.CreatedAt, ex.CreatedDate, ex.CreatedBy, ex.LogLUDateTime, ex.LogLUBy, ex.UpdatedAt, updated = true });
            }
            var r = new ExtraPartMst
            {
                OrgId = t.OrgId,
                PartCode = code,
                PartName = dto.PartName,
                Unit = dto.Unit,
                Price = dto.Price,
                MaxQuantity = dto.MaxQuantity,
                FlagActive = fa,
                CreatedDate = dto.CreatedDate ?? now,
                CreatedBy = dto.CreatedBy ?? who,
                LogLUDateTime = now,
                LogLUBy = who,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.ExtraPartMsts.Add(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { r.Id, r.PartCode, r.PartName, r.Unit, r.Price, r.MaxQuantity, r.FlagActive, r.CreatedAt, r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, r.UpdatedAt, updated = false });
        }).RequireAuthorization();


        app.MapPut("/api/extraparts/{code}", async (string code, ExtraPartDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(c)) return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_PartExtraSave_PartExIDNotExistInList", message = "Chưa nhập mã phụ tùng." });
            if (string.IsNullOrWhiteSpace(dto.PartName)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa nhập tên phụ tùng." });
            if (dto.Price < 0 || dto.MaxQuantity < 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_NOT_NUMERIC", message = "Giá/SL tối đa không hợp lệ." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });
            var ex = await db.ExtraPartMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == c);
            if (ex is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_PartExtra_NotFound", code = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            ex.PartName = dto.PartName;
            ex.Unit = dto.Unit;
            ex.Price = dto.Price;
            ex.MaxQuantity = dto.MaxQuantity;
            ex.FlagActive = fa;
            ex.LogLUDateTime = now;
            ex.LogLUBy = who;
            ex.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { ex.Id, ex.PartCode, ex.PartName, ex.Unit, ex.Price, ex.MaxQuantity, ex.FlagActive, ex.CreatedAt, ex.CreatedDate, ex.CreatedBy, ex.LogLUDateTime, ex.LogLUBy, ex.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/extraparts/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = code.Trim().ToUpperInvariant();
            var x = await db.ExtraPartMsts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.PartCode == code);
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_PartExtra_NotFound", code });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            x.LogLUDateTime = DateTime.Now;
            x.LogLUBy = who;
            x.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { x.PartCode, flagActive = x.FlagActive, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/extraparts/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = code.Trim().ToUpperInvariant();
            var x = await db.ExtraPartMsts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.PartCode == c);
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_PartExtra_NotFound", code = c });
            db.ExtraPartMsts.Remove(x);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();


        // ===== Công việc phát sinh (ExtraWorkMst — port 1:1 FrmMstExtraWorkMng, TCMotor) =====
        app.MapGet("/api/extraworks", async (AppDbContext db, ITenantContext t, string? q, string? active) =>
        {
            var query = db.ExtraWorkMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.ExtraWorkCode.Contains(q!) || (x.ExtraWorkName != null && x.ExtraWorkName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderBy(x => x.ExtraWorkCode).Take(500)
                .Select(x => new { x.Id, x.ExtraWorkCode, x.ExtraWorkName, x.MaxPrice, x.Vat, x.Remark, x.FlagActive,
                    x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #1328 #Round160 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/extraworks/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.ExtraWorkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ExtraWorkCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROWorkArising_NotFound", code = c });
            return Results.Ok(new { row.Id, row.ExtraWorkCode, row.ExtraWorkName, row.MaxPrice, row.Vat, row.Remark, row.FlagActive, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        // Upsert theo mã công việc phát sinh.
        app.MapPost("/api/extraworks", async (ExtraWorkDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ExtraWorkCode)) return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_ROWorkArisingSave_ROWArisCodeNotExistInList", message = "Chưa nhập mã công việc." });
            if (string.IsNullOrWhiteSpace(dto.ExtraWorkName)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa nhập tên công việc." });
            if (dto.MaxPrice < 0 || dto.Vat < 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_NOT_NUMERIC", message = "Giá tối đa/VAT không hợp lệ." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });
            var code = dto.ExtraWorkCode.Trim().ToUpperInvariant();
            var by1092 = (partnerUserCode ?? "system").Trim(); var now1092 = DateTime.Now;
            var ex = await db.ExtraWorkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ExtraWorkCode == code);
            if (ex is not null)
            {
                ex.ExtraWorkName = dto.ExtraWorkName; ex.MaxPrice = dto.MaxPrice; ex.Vat = dto.Vat; ex.Remark = dto.Remark; ex.FlagActive = fa;
                // #1092: nhanh SUA nguon CHỈ ghi LogLUDateTime/LogLUBy (CreatedDate/CreatedBy bi COMMENT trong nguon).
                ex.LogLUDateTime = now1092; ex.LogLUBy = by1092; ex.UpdatedAt = now1092;
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.Id, ex.ExtraWorkCode, ex.ExtraWorkName, ex.MaxPrice, ex.Vat, ex.Remark, ex.FlagActive, ex.CreatedAt, ex.CreatedDate, ex.CreatedBy, ex.LogLUDateTime, ex.LogLUBy, ex.UpdatedAt, updated = true });
            }
            // #1092: nhanh TAO nguon ghi du 4 cot nhat ky.
            var r = new ExtraWorkMst { OrgId = t.OrgId, ExtraWorkCode = code, ExtraWorkName = dto.ExtraWorkName, MaxPrice = dto.MaxPrice, Vat = dto.Vat, Remark = dto.Remark, FlagActive = fa,
                CreatedDate = dto.CreatedDate ?? now1092, CreatedBy = dto.CreatedBy ?? by1092, LogLUDateTime = now1092, LogLUBy = by1092, CreatedAt = now1092, UpdatedAt = now1092 };
            db.ExtraWorkMsts.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new
            {
                r.Id, r.ExtraWorkCode, r.ExtraWorkName, r.MaxPrice, r.Vat, r.Remark, r.FlagActive, r.CreatedAt, r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, r.UpdatedAt,
                updated = false,
                // ===== #785: hai hàm ghi của `Ser_MST_ROWorkArising` =====
                sourceSaveAndDeleteShareOneErrorCode = "#785: ca _Save lan _Delete deu nem Ser_MST_ROWorkArisingSave_ROWArisCodeNotExistInList => khuon dat ten ma loi gan cung chu Save cho CA HO ham",
                sourceIsTheOriginalOfPatternIn784 = "#785: o cum ROComplaintDiagnosticError (#784) ma ...Save_... CHI duoc nem trong _Delete vi _Save ben do KHONG guard; ban goc nay thi CA HAI deu nem => thu bi danh roi khi chep la CAI GUARD, khong phai cai ten",
                sourceParamNameIsFromAnotherCluster = "#785: _Save lay ds_ListROWarrantyWork.Tables[Ser_MST_ROWorkArising] — bang KHOP ten ham, ten THAM SO lac => chuoi chep: ROWarrantyWork_Save -> ROWorkArising_Save -> ROComplaintDiagnosticError_Save",
                sourceNPlusOneStartsHere = "#785: _Save goi ExecQuery BEN TRONG vong for tung dong; #784 ghi cung hien tuong o ban chep => N+1 duoc nhan ban CUNG KHOI",
                sourceWritesBothMainAndWh = "AM TINH: _Save ghi ca _dbMain lan _dbWH bang SaveData(..., alColumnEffective) => CAN, khong dinh #726",
                sourceDeleteIsStricterThanSave = "_Delete co CA Raise lan this.Check* => chat hon _Save — cung hinh dang save mo, delete chat da ghi o #782",
            });
        }).RequireAuthorization();


        app.MapPut("/api/extraworks/{code}", async (string code, ExtraWorkDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(c)) return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_ROWorkArisingSave_ROWArisCodeNotExistInList", message = "Chưa nhập mã công việc." });
            if (string.IsNullOrWhiteSpace(dto.ExtraWorkName)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa nhập tên công việc." });
            if (dto.MaxPrice < 0 || dto.Vat < 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_NOT_NUMERIC", message = "Giá tối đa/VAT không hợp lệ." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });
            var ex = await db.ExtraWorkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ExtraWorkCode == c);
            if (ex is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROWorkArising_NotFound", code = c });
            var by = (partnerUserCode ?? "system").Trim();
            var now = DateTime.Now;
            ex.ExtraWorkName = dto.ExtraWorkName;
            ex.MaxPrice = dto.MaxPrice;
            ex.Vat = dto.Vat;
            ex.Remark = dto.Remark;
            ex.FlagActive = fa;
            ex.LogLUDateTime = now;
            ex.LogLUBy = by;
            ex.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { ex.Id, ex.ExtraWorkCode, ex.ExtraWorkName, ex.MaxPrice, ex.Vat, ex.Remark, ex.FlagActive, ex.CreatedAt, ex.CreatedDate, ex.CreatedBy, ex.LogLUDateTime, ex.LogLUBy, ex.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/extraworks/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            code = code.Trim().ToUpperInvariant();
            var x = await db.ExtraWorkMsts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.ExtraWorkCode == code);
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROWorkArising_NotFound", code });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            // #1131 cùng luật #1092: toggle = gọi Ser_MST_ROWorkArising_Save nhánh SỬA — luôn ghi LogLUDateTime/LogLUBy
            // (CreatedDate/CreatedBy bị comment trong nguồn nên KHÔNG đụng ở đây, đúng khuôn #1092).
            x.LogLUDateTime = DateTime.Now;
            x.LogLUBy = (partnerUserCode ?? "system").Trim();
            x.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { x.ExtraWorkCode, flagActive = x.FlagActive, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/extraworks/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = code.Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(c)) return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_ROWorkArisingSave_ROWArisCodeNotExistInList" });
            var x = await db.ExtraWorkMsts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.ExtraWorkCode == c);
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROWorkArising_NotFound", code = c });
            db.ExtraWorkMsts.Remove(x);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();


        // ===== 🔴🔴 #1505 `Ser_MST_ROWorkArising_Delete` (LIVE, `BizCarSv.AssignmentOfWork.cs:6350-6495`) — ĐƯỜNG XOÁ CÒN THIẾU =====
        // Master `Ser_MST_ROWorkArising` đã port dưới tên `ExtraWorkMst` (`/api/extraworks` + `/toggle`), nhưng `_Delete`
        // CHƯA TỪNG có đường xoá. Nguồn là hàm **CmCenter** nhận `DataSet ds_ListROWorkArising` (bảng `Ser_MST_ROWorkArising`):
        //   · Với TỪNG dòng: `ROWArisCode` rỗng ⇒ ném `Ser_MST_ROWorkArisingSave_ROWArisCodeNotExistInList`;
        //     ngược lại gọi `CheckExistROWorkArising` (4 tham số) ⇒ mã KHÔNG tồn tại ⇒ ném `Ser_MST_ROWorkArising_NotFound`.
        //   · Rồi `delete Ser_MST_ROWorkArising where ROWArisCode = <mã>` chạy trên **CẢ HAI** CSDL (`_dbMain` + `_dbWH`).
        // ⚠️ Nguồn dùng `BuildClauseConditionList("and", "ROWArisCode", <mã>, "|")` — mã là một phần tử đơn nên thành
        //   `and ROWArisCode = '<mã>'`; Mini xoá theo đúng mã (không tách `|`).
        // ⚠️ Nguồn KHÔNG guard ràng buộc tham chiếu (khác `Ser_MST_PartGroup_Delete` #839) — xoá thẳng sau khi kiểm tồn tại.
        // ⚠️ Nguồn xoá CỨNG (không phải xoá mềm `FlagActive`).
        app.MapPost("/api/extraworks/delete", async (List<string> codes, AppDbContext db, ITenantContext t) =>
        {
            var wanted = (codes ?? new()).Select(c => (c ?? "").Trim().ToUpperInvariant()).Where(c => c.Length > 0).Distinct().ToList();
            if (wanted.Count == 0) return Results.BadRequest(new { error = "Ser_MST_ROWorkArisingSave_ROWArisCodeNotExistInList" });
            var rows = await db.ExtraWorkMsts.Where(x => x.OrgId == t.OrgId && wanted.Contains(x.ExtraWorkCode)).ToListAsync();
            // Guard nguồn: mọi mã gửi lên PHẢI tồn tại (CheckExistROWorkArising) — thiếu mã nào ⇒ ném Ser_MST_ROWorkArising_NotFound.
            var found = rows.Select(x => x.ExtraWorkCode).ToHashSet();
            var missing = wanted.Where(c => !found.Contains(c)).ToList();
            if (missing.Count > 0)
                return Results.BadRequest(new { error = "Ser_MST_ROWorkArising_NotFound", missing });
            db.ExtraWorkMsts.RemoveRange(rows);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = rows.Count, codes = wanted });
        }).RequireAuthorization();


        // ===== 🔴 #1506 DANH MỤC KHO PHỤ TÙNG DỊCH VỤ (`Ser_Inv_Stock`) — BẢNG MASTER CHƯA TỪNG CÓ TRONG MINI =====
        // Nguồn `BizCarSv.Inventory.Master.cs`: `SerStockGet` `:1483` (LIVE, WS `HTCWSCarSv/WSCarSv.asmx.cs:5157`),
        // `SerStockCreate` `:1779`, `SerStockUpdate` `:1620`. grep `Ser_Inv_Stock` trong Mini = **0** ⇒ cả bảng lẫn route đều thiếu.
        // `SerStockGet`: `SELECT * FROM Ser_Inv_Stock` với 4 lọc (StockNo/DealerCode/StockName/Address) — mỗi lọc chỉ áp khi
        // tham số khác rỗng; KHÔNG ORDER BY trong nguồn (Mini sắp theo StockNo cho ổn định kết quả).
        app.MapGet("/api/servicestocks", async (AppDbContext db, ITenantContext t, string? stockNo, string? dealer, string? stockName, string? address) =>
        {
            var q = db.ServiceStocks.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(stockNo)) q = q.Where(x => x.StockNo == stockNo);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(stockName)) q = q.Where(x => x.StockName != null && x.StockName.Contains(stockName!));
            if (!string.IsNullOrWhiteSpace(address)) q = q.Where(x => x.Address != null && x.Address.Contains(address!));
            var items = await q.OrderBy(x => x.StockNo).Take(500)
                .Select(x => new { x.StockNo, x.StockName, x.Contact, x.Address, x.Email, x.TelePhone, x.Fax, x.Mobi, x.Manager, x.Description, x.DealerCode, x.FlagActive,
                    x.CreatedAt, x.UpdatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #1506 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Upsert theo mã kho — `SerStockCreate` ghi đủ 4 cột nhật ký khi TẠO; `SerStockUpdate` chỉ ghi LogLUDateTime/LogLUBy.
        app.MapPost("/api/servicestocks", async (ServiceStockDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.StockNo)) return Results.BadRequest(new { error = "Chưa nhập mã kho.", code = "ErrCarSv.Ser_Inv_Stock_NotExist" });
            var code = dto.StockNo.Trim().ToUpperInvariant();
            var by = (partnerUserCode ?? "system").Trim(); var now = DateTime.Now;
            var ex = await db.ServiceStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockNo == code);
            if (ex is not null)
            {
                ex.StockName = dto.StockName; ex.Contact = dto.Contact; ex.Address = dto.Address; ex.Email = dto.Email;
                ex.TelePhone = dto.TelePhone; ex.Fax = dto.Fax; ex.Mobi = dto.Mobi; ex.Manager = dto.Manager;
                ex.Description = dto.Description; ex.DealerCode = dto.DealerCode;
                ex.FlagActive = string.IsNullOrWhiteSpace(dto.IsActive) ? "1" : dto.IsActive!.Trim();
                ex.LogLUDateTime = now; ex.LogLUBy = by;   // #1506: nhánh SỬA chỉ ghi LogLUDateTime/LogLUBy
                ex.UpdatedAt = now;
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.StockNo, updated = true, ex.CreatedAt, ex.UpdatedAt });
            }
            var r = new ServiceStock { OrgId = t.OrgId, StockNo = code, StockName = dto.StockName, Contact = dto.Contact, Address = dto.Address, Email = dto.Email,
                TelePhone = dto.TelePhone, Fax = dto.Fax, Mobi = dto.Mobi, Manager = dto.Manager, Description = dto.Description, DealerCode = dto.DealerCode,
                FlagActive = string.IsNullOrWhiteSpace(dto.IsActive) ? "1" : dto.IsActive!.Trim(),
                CreatedAt = dto.CreatedAt ?? now, UpdatedAt = now,
                CreatedDate = now, CreatedBy = by, LogLUDateTime = now, LogLUBy = by };   // #1506: nhánh TẠO ghi đủ 4 cột
            db.ServiceStocks.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.StockNo, updated = false, r.CreatedAt, r.UpdatedAt });
        }).RequireAuthorization();


        // ===== Nhà cung cấp phụ tùng dịch vụ — ⛔ #380 HỢP NHẤT SONG SINH: ServiceSupplier ≡ SerMstSupplier (cùng Ser_MST_Supplier,
        // cùng FrmMstSupplierCreate). Bản chuẩn = SerMstSupplier. Route cũ giữ tham số/hình JSON nhưng ĐỌC/GHI bảng chuẩn (cùng màn ⇒ bí danh).
        app.MapGet("/api/servicesuppliers", async (AppDbContext db, ITenantContext t, string? q, string? dealer, string? active) =>
        {
            var query = db.SerMstSuppliers.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.SupplierCode.Contains(q!) || (x.SupplierName != null && x.SupplierName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(dealer)) query = query.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderBy(x => x.SupplierCode).Take(500)
                .Select(x => new { x.SupplierCode, x.SupplierName, x.Phone, x.Fax, x.ContactName, x.ContactPhone, x.Address, x.DealerCode, x.FlagActive,
                    x.CreatedDate,  x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt }).ToListAsync();   // #1329 §12
            return Results.Ok(new { count = items.Count, items, mergedInto = "/api/sersuppliers" });
        }).RequireAuthorization();


        // Upsert theo mã nhà cung cấp — cùng luật nguồn với /api/sersuppliers (Mã + Tên + Địa chỉ bắt buộc).
        app.MapPost("/api/servicesuppliers", async (ServiceSupplierDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SupplierCode)) return Results.BadRequest(new { error = "Chưa nhập mã nhà cung cấp.", code = "ErrCarSv.Ser_Mst_Supplier_CodeEmpty" });
            if (string.IsNullOrWhiteSpace(dto.SupplierName)) return Results.BadRequest(new { error = "Chưa nhập tên nhà cung cấp.", code = "ErrCarSv.Ser_Mst_Supplier_NameEmpty" });
            if (string.IsNullOrWhiteSpace(dto.Address)) return Results.BadRequest(new { error = "Chưa nhập địa chỉ.", code = "ErrCarSv.Ser_Mst_Supplier_AddressEmpty" });
            var code = dto.SupplierCode.Trim().ToUpperInvariant();
            var ex = await db.SerMstSuppliers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SupplierCode.ToUpper() == code);
            var updated = ex is not null;
            var by1189 = (partnerUserCode ?? "system").Trim(); var now1189 = DateTime.Now;
            if (ex is null) { ex = new SerMstSupplier { OrgId = t.OrgId, SupplierCode = code, CreatedAt = dto.CreatedAt ?? now1189, CreatedDate = now1189, CreatedBy = by1189 }; db.SerMstSuppliers.Add(ex); }
            ex.SupplierName = dto.SupplierName; ex.Phone = dto.Phone; ex.Fax = dto.Fax; ex.ContactName = dto.ContactName; ex.ContactPhone = dto.ContactPhone;
            // #1189 (session-a): Create ghi đủ 4 cột nhật ký, Update chỉ LogLU*.
            if (!updated) { ex.CreatedDate = now1189; ex.CreatedBy = by1189; ex.CreatedAt = dto.CreatedAt ?? now1189; }
            ex.LogLUDateTime = now1189; ex.LogLUBy = by1189; ex.Address = dto.Address; ex.DealerCode = dto.DealerCode; ex.FlagActive = "1"; ex.UpdatedAt = now1189;
            await db.SaveChangesAsync();
            return Results.Ok(new { ex.SupplierCode, updated, ex.CreatedAt, ex.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/servicesuppliers/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            code = code.Trim().ToUpperInvariant();
            var x = await db.SerMstSuppliers.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.SupplierCode.ToUpper() == code);
            if (x is null) return Results.NotFound(new { error = "Không tìm thấy nhà cung cấp.", code = "ErrCarSv.Ser_Mst_Supplier_NotFound", supplierCode = code });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1"; x.UpdatedAt = DateTime.Now;
            // #1189: toggle = SerSupplierUpdate nhánh strIsActive đổi — luôn ghi LogLUDateTime/LogLUBy.
            x.LogLUDateTime = DateTime.Now; x.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { x.SupplierCode, flagActive = x.FlagActive, x.UpdatedAt, x.LogLUDateTime, x.LogLUBy });
        }).RequireAuthorization();


        // ===== Thời hạn bảo hành theo model (WarrantyPeriodMst — port 1:1 FrmMngMst_WarrantyPeriod, TCMotor/Admin/Product) =====
        app.MapGet("/api/warrantyperiods", async (AppDbContext db, ITenantContext t, string? model, string? active) =>
        {
            var q = db.WarrantyPeriodMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode.Contains(model!.ToUpper()));
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(x => x.FlagActive == active);
            var items = await q.OrderBy(x => x.ModelCode).Take(500)
                .Select(x => new
                {
                    x.Id,
                    x.ModelCode,
                    x.ModelName,
                    x.DealerWarrantyPeriod,
                    x.HtcvWarrantyPeriod,
                    x.LimitedWarrantyKM,
                    x.StoragePeriod,
                    x.FlagActive,
                    x.CreatedDate,
                    x.CreatedBy,
                    x.LogLUDateTime,
                    x.LogLUBy,
                    x.CreatedAt,
                    x.UpdatedAt
                }).ToListAsync();   // #1260 #Round153 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Upsert theo model (mỗi model 1 cấu hình thời hạn bảo hành).
        app.MapPost("/api/warrantyperiods", async (WarrantyPeriodDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ModelCode))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa chọn model." });
            if (dto.DealerWarrantyPeriod < 0 || dto.HtcvWarrantyPeriod < 0 || dto.LimitedWarrantyKM < 0 || dto.StoragePeriod < 0)
                return Results.BadRequest(new { error = "ErrHTC.Mst_WarrantyPeriodCreate_InvalidValue", message = "Giá trị thời hạn/số km không hợp lệ." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_Mst_WarrantyPeriodInvalidFlagActive", message = "FlagActive chỉ nhận 0 hoặc 1." });

            var user = (partnerUserCode ?? "system").Trim();
            var md = dto.ModelCode.Trim().ToUpperInvariant();
            var ex = await db.WarrantyPeriodMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == md);
            if (ex is not null)
            {
                ex.ModelName = dto.ModelName;
                ex.DealerWarrantyPeriod = dto.DealerWarrantyPeriod;
                ex.HtcvWarrantyPeriod = dto.HtcvWarrantyPeriod;
                ex.LimitedWarrantyKM = dto.LimitedWarrantyKM;
                ex.StoragePeriod = dto.StoragePeriod;
                ex.FlagActive = dto.FlagActive ?? "1";
                ex.LogLUDateTime = DateTime.Now;
                ex.LogLUBy = user;
                ex.UpdatedAt = DateTime.Now;
                await db.SaveChangesAsync();
                return Results.Ok(new
                {
                    ex.Id,
                    ex.ModelCode,
                    ex.ModelName,
                    ex.DealerWarrantyPeriod,
                    ex.HtcvWarrantyPeriod,
                    ex.LimitedWarrantyKM,
                    ex.StoragePeriod,
                    ex.FlagActive,
                    ex.CreatedDate,
                    ex.CreatedBy,
                    ex.LogLUDateTime,
                    ex.LogLUBy,
                    ex.CreatedAt,
                    ex.UpdatedAt,
                    updated = true
                });
            }
            var r = new WarrantyPeriodMst
            {
                OrgId = t.OrgId,
                ModelCode = md,
                ModelName = dto.ModelName,
                DealerWarrantyPeriod = dto.DealerWarrantyPeriod,
                HtcvWarrantyPeriod = dto.HtcvWarrantyPeriod,
                LimitedWarrantyKM = dto.LimitedWarrantyKM,
                StoragePeriod = dto.StoragePeriod,
                FlagActive = dto.FlagActive ?? "1",
                CreatedDate = DateTime.Now,
                CreatedBy = user,
                LogLUDateTime = DateTime.Now,
                LogLUBy = user,
                CreatedAt = DateTime.Now,
                UpdatedAt = DateTime.Now
            };
            db.WarrantyPeriodMsts.Add(r);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                r.Id,
                r.ModelCode,
                r.ModelName,
                r.DealerWarrantyPeriod,
                r.HtcvWarrantyPeriod,
                r.LimitedWarrantyKM,
                r.StoragePeriod,
                r.FlagActive,
                r.CreatedDate,
                r.CreatedBy,
                r.LogLUDateTime,
                r.LogLUBy,
                r.CreatedAt,
                r.UpdatedAt,
                updated = false
            });
        }).RequireAuthorization();


        app.MapPost("/api/warrantyperiods/{model}/toggle", async (string model, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            model = model.Trim().ToUpperInvariant();
            var x = await db.WarrantyPeriodMsts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.ModelCode == model);
            if (x is null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_Mst_WarrantyPeriodNotFound", model });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            x.LogLUDateTime = DateTime.Now;
            x.LogLUBy = (partnerUserCode ?? "system").Trim();
            x.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                x.Id,
                x.ModelCode,
                flagActive = x.FlagActive,
                x.LogLUDateTime,
                x.LogLUBy,
                x.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapDelete("/api/warrantyperiods/{model}", async (string model, AppDbContext db, ITenantContext t) =>
        {
            model = model.Trim().ToUpperInvariant();
            var x = await db.WarrantyPeriodMsts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.ModelCode == model);
            if (x is null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_Mst_WarrantyPeriodNotFound", model });
            db.WarrantyPeriodMsts.Remove(x);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = model });
        }).RequireAuthorization();


        // ===== Kho ảo ↔ model được phép chứa (StorageGlobalMap — port 1:1 FrmMst_StorageGlobal, Admin/Dealer) =====
        app.MapGet("/api/storageglobalmaps", async (AppDbContext db, ITenantContext t, string? storage, string? model, string? active) =>
        {
            var q = db.StorageGlobalMaps.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(storage)) q = q.Where(x => x.StorageCode == storage);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(x => x.FlagActive == active);
            var items = await q.OrderBy(x => x.StorageCode).ThenBy(x => x.ModelCode).Take(500)
                .Select(x => new
                {
                    x.Id,
                    x.StorageCode,
                    x.ModelCode,
                    x.FlagActive,
                    x.CreatedDate,
                    x.CreatedBy,
                    x.LogLUDateTime,
                    x.LogLUBy,
                    x.CreatedAt,
                    x.UpdatedAt
                }).ToListAsync();   // #1260 #Round153 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Gán 1 model vào kho ảo (mỗi cặp kho+model 1 dòng; đã có = kích hoạt lại).
        app.MapPost("/api/storageglobalmaps", async (StorageGlobalMapDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.StorageCode))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa chọn kho ảo." });
            if (string.IsNullOrWhiteSpace(dto.ModelCode))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa chọn model." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.Mst_StorageGlobal_CheckDB_InvalidFlagActiveNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });

            var user = (partnerUserCode ?? "system").Trim();
            var st = dto.StorageCode.Trim().ToUpperInvariant();
            var md = dto.ModelCode.Trim().ToUpperInvariant();
            var ex = await db.StorageGlobalMaps.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StorageCode == st && x.ModelCode == md);
            if (ex is not null)
            {
                ex.FlagActive = dto.FlagActive ?? "1";
                ex.LogLUDateTime = DateTime.Now;
                ex.LogLUBy = user;
                ex.UpdatedAt = DateTime.Now;
                await db.SaveChangesAsync();
                return Results.Ok(new
                {
                    ex.Id,
                    ex.StorageCode,
                    ex.ModelCode,
                    ex.FlagActive,
                    ex.CreatedDate,
                    ex.CreatedBy,
                    ex.LogLUDateTime,
                    ex.LogLUBy,
                    ex.CreatedAt,
                    ex.UpdatedAt,
                    updated = true
                });
            }
            var r = new StorageGlobalMap
            {
                OrgId = t.OrgId,
                StorageCode = st,
                ModelCode = md,
                FlagActive = dto.FlagActive ?? "1",
                CreatedDate = DateTime.Now,
                CreatedBy = user,
                LogLUDateTime = DateTime.Now,
                LogLUBy = user,
                CreatedAt = DateTime.Now,
                UpdatedAt = DateTime.Now
            };
            db.StorageGlobalMaps.Add(r);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                r.Id,
                r.StorageCode,
                r.ModelCode,
                r.FlagActive,
                r.CreatedDate,
                r.CreatedBy,
                r.LogLUDateTime,
                r.LogLUBy,
                r.CreatedAt,
                r.UpdatedAt,
                updated = false
            });
        }).RequireAuthorization();


        app.MapPost("/api/storageglobalmaps/{storage}/{model}/toggle", async (string storage, string model, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            storage = storage.Trim().ToUpperInvariant();
            model = model.Trim().ToUpperInvariant();
            var x = await db.StorageGlobalMaps.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.StorageCode == storage && v.ModelCode == model);
            if (x is null)
                return Results.NotFound(new { error = "ErrHTC.Mst_StorageGlobal_CheckDB_MstStorageGlobalNotFound", storage, model });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            x.LogLUDateTime = DateTime.Now;
            x.LogLUBy = (partnerUserCode ?? "system").Trim();
            x.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                x.Id,
                x.StorageCode,
                x.ModelCode,
                flagActive = x.FlagActive,
                x.LogLUDateTime,
                x.LogLUBy,
                x.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapDelete("/api/storageglobalmaps/{storage}/{model}", async (string storage, string model, AppDbContext db, ITenantContext t) =>
        {
            storage = storage.Trim().ToUpperInvariant();
            model = model.Trim().ToUpperInvariant();
            var x = await db.StorageGlobalMaps.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.StorageCode == storage && v.ModelCode == model);
            if (x is null)
                return Results.NotFound(new { error = "ErrHTC.Mst_StorageGlobal_CheckDB_MstStorageGlobalNotFound", storage, model });
            db.StorageGlobalMaps.Remove(x);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = storage + "/" + model });
        }).RequireAuthorization();


        // ===== Ký tự VIN → năm sản xuất (VinProductionYear — port 1:1 FrmMst_VINProductionYear_Actual, Admin/Product) =====
        app.MapGet("/api/vinproductionyears", async (AppDbContext db, ITenantContext t, string? vinChar, string? year, string? active) =>
        {
            var q = db.VinProductionYears.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vinChar)) q = q.Where(x => x.VinChar == vinChar!.ToUpper());
            if (!string.IsNullOrWhiteSpace(year)) q = q.Where(x => x.ProductionYear == year);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(x => x.FlagActive == active);
            var items = await q.OrderBy(x => x.VinChar).Take(500)
                .Select(x => new
                {
                    x.Id,
                    x.VinChar,
                    x.ProductionYear,
                    x.AssemblyStatus,
                    x.FlagActive,
                    x.CreatedDate,
                    x.CreatedBy,
                    x.LogLUDateTime,
                    x.LogLUBy,
                    x.CreatedAt,
                    x.UpdatedAt
                }).ToListAsync();   // #1261 #Round153 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Upsert theo ký tự VIN + trạng thái lắp ráp (cùng 1 ký tự có thể khác năm theo CKD/CBU).
        app.MapPost("/api/vinproductionyears", async (VinProductionYearDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.VinChar))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa nhập ký tự VIN." });
            if (dto.VinChar.Trim().Length > 1)
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Ký tự VIN chỉ được nhập 1 ký tự." });
            if (string.IsNullOrWhiteSpace(dto.ProductionYear))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa nhập năm sản xuất." });
            if (!int.TryParse(dto.ProductionYear.Trim(), out _))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Năm sản xuất phải là số nguyên." });

            var asm = (dto.AssemblyStatus ?? "").Trim().ToUpperInvariant();
            if (!string.IsNullOrWhiteSpace(asm) && asm != "CBU" && asm != "CKD")
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Loại xe chỉ được nhập là CBU hoặc CKD." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });

            var user = (partnerUserCode ?? "system").Trim();
            var vc = dto.VinChar.Trim().ToUpperInvariant();
            var ex = await db.VinProductionYears.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VinChar == vc && (x.AssemblyStatus ?? "") == asm);
            if (ex is not null)
            {
                ex.ProductionYear = dto.ProductionYear.Trim();
                ex.FlagActive = dto.FlagActive ?? "1";
                ex.LogLUDateTime = DateTime.Now;
                ex.LogLUBy = user;
                ex.UpdatedAt = DateTime.Now;
                await db.SaveChangesAsync();
                return Results.Ok(new
                {
                    ex.Id,
                    ex.VinChar,
                    ex.ProductionYear,
                    ex.AssemblyStatus,
                    ex.FlagActive,
                    ex.CreatedDate,
                    ex.CreatedBy,
                    ex.LogLUDateTime,
                    ex.LogLUBy,
                    ex.CreatedAt,
                    ex.UpdatedAt,
                    updated = true
                });
            }
            var r = new VinProductionYear
            {
                OrgId = t.OrgId,
                VinChar = vc,
                ProductionYear = dto.ProductionYear.Trim(),
                AssemblyStatus = asm,
                FlagActive = dto.FlagActive ?? "1",
                CreatedDate = DateTime.Now,
                CreatedBy = user,
                LogLUDateTime = DateTime.Now,
                LogLUBy = user,
                CreatedAt = DateTime.Now,
                UpdatedAt = DateTime.Now
            };
            db.VinProductionYears.Add(r);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                r.Id,
                r.VinChar,
                r.ProductionYear,
                r.AssemblyStatus,
                r.FlagActive,
                r.CreatedDate,
                r.CreatedBy,
                r.LogLUDateTime,
                r.LogLUBy,
                r.CreatedAt,
                r.UpdatedAt,
                updated = false
            });
        }).RequireAuthorization();


        app.MapPost("/api/vinproductionyears/{vinChar}/{asm}/toggle", async (string vinChar, string asm, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            vinChar = vinChar.Trim().ToUpperInvariant();
            asm = asm.Trim().ToUpperInvariant();
            if (asm == "-") asm = "";
            var x = await db.VinProductionYears.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.VinChar == vinChar && (v.AssemblyStatus ?? "") == asm);
            if (x is null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstVINProductionYearNotFound", vinChar, asm });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            x.LogLUDateTime = DateTime.Now;
            x.LogLUBy = (partnerUserCode ?? "system").Trim();
            x.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                x.Id,
                x.VinChar,
                x.AssemblyStatus,
                flagActive = x.FlagActive,
                x.LogLUDateTime,
                x.LogLUBy,
                x.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapDelete("/api/vinproductionyears/{vinChar}/{asm}", async (string vinChar, string asm, AppDbContext db, ITenantContext t) =>
        {
            vinChar = vinChar.Trim().ToUpperInvariant();
            asm = asm.Trim().ToUpperInvariant();
            if (asm == "-") asm = "";
            var x = await db.VinProductionYears.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.VinChar == vinChar && (v.AssemblyStatus ?? "") == asm);
            if (x is null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstVINProductionYearNotFound", vinChar, asm });
            db.VinProductionYears.Remove(x);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = vinChar });
        }).RequireAuthorization();


        // ===== Biên độ tỉ lệ đặt hàng/kế hoạch — ⛔ #389 HỢP NHẤT SONG SINH Mst_AmplitudeApprOrd: OrderAmplitude ≡ AmplitudeApprOrd (FrmMstTiLeDatHangKeHoach).
        // Bản chuẩn port đúng `_Get`/`_Save` (/api/dms40/amplitude-appr-ord). Route này là BÍ DANH: GET đọc chuẩn + tên ĐL/model bằng join (nguồn chỉ lưu MÃ);
        // POST = _Save một dòng (guard ModelCode); /toggle ⇒ 400 (nguồn không có cờ hiệu lực).
        app.MapGet("/api/orderamplitudes", async (AppDbContext db, ITenantContext t, string? dealer, string? model, string? active) =>
        {
            var q = db.AmplitudeApprOrds.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode == model);
            if (active == "0") q = q.Where(x => false);
            var items = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.ModelCode).Take(500)
                .Select(x => new { x.DealerCode,
                    DealerName = db.Dealers.Where(d => d.OrgId == t.OrgId && d.DealerCode == x.DealerCode).Select(d => d.DealerName).FirstOrDefault(),
                    x.ModelCode,
                    ModelName = db.CarModelStds.Where(m => m.OrgId == t.OrgId && m.ModelCode == x.ModelCode).Select(m => m.ModelName).FirstOrDefault(),
                    x.AmplitudeOrdMax, x.AmplitudePlanMax, FlagActive = "1", x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #1261 §12
            return Results.Ok(new { count = items.Count, items, mergedInto = "/api/dms40/amplitude-appr-ord" });
        }).RequireAuthorization();


        app.MapPost("/api/orderamplitudes", async (OrderAmplitudeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Chưa chọn đại lý." });
            if (string.IsNullOrWhiteSpace(dto.ModelCode)) return Results.BadRequest(new { error = "Chưa chọn model." });
            if (dto.AmplitudeOrdMax < 0 || dto.AmplitudePlanMax < 0) return Results.BadRequest(new { error = "Biên độ không hợp lệ." });
            var dl = dto.DealerCode.Trim().ToUpperInvariant(); var md = dto.ModelCode.Trim().ToUpperInvariant();
            if (!await db.CarModelStds.AnyAsync(m => m.OrgId == t.OrgId && m.ModelCode == md))
                return Results.BadRequest(new { error = "Mst_AmplitudeApprOrd_Save_InvalidModelCode", check = new { ModelCode = md } });
            var ex = await db.AmplitudeApprOrds.Where(x => x.OrgId == t.OrgId && x.DealerCode == dl && x.ModelCode == md).ToListAsync();
            db.AmplitudeApprOrds.RemoveRange(ex);   // _Save: xoá theo khoá đôi rồi chèn lại
            db.AmplitudeApprOrds.Add(new AmplitudeApprOrd { OrgId = t.OrgId, DealerCode = dl, ModelCode = md, AmplitudeOrdMax = dto.AmplitudeOrdMax, AmplitudePlanMax = dto.AmplitudePlanMax,
                LogLUDateTime = DateTime.Now, LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system" });
            await db.SaveChangesAsync();
            return Results.Ok(new { DealerCode = dl, ModelCode = md, updated = ex.Count > 0 });
        }).RequireAuthorization();


        app.MapPost("/api/orderamplitudes/{dealer}/{model}/toggle", (string dealer, string model) =>
            Results.BadRequest(new { error = "Mst_AmplitudeApprOrd không có cờ hiệu lực — muốn bỏ thì XOÁ (_Save FlagIsDelete=1).", route = "/api/dms40/amplitude-appr-ord/save" })).RequireAuthorization();


        // ===== Tham số hệ thống PDI (ParamPdi — port 1:1 FrmMst_ParamPDI, Admin/Dealer) =====
        app.MapGet("/api/parampdis", async (AppDbContext db, ITenantContext t, string? code) =>
        {
            var q = db.ParamPdis.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(code)) q = q.Where(x => x.ParamCode.Contains(code!.ToUpper()));
            var items = await q.OrderBy(x => x.ParamCode).Take(500)
                .Select(x => new { x.ParamCode, x.ParamName, x.ParamValue, updatedAt = x.UpdatedAt.ToString("yyyy-MM-dd HH:mm"), x.CreatedAt }).ToListAsync();   // #1261 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Upsert theo mã tham số. Riêng DEAL.PDIHOUR: giá trị PHẢI là số nguyên (giống guard WinForm).
        app.MapPost("/api/parampdis", async (ParamPdiDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ParamCode)) return Results.BadRequest(new { error = "Chưa nhập mã tham số." });
            var code = dto.ParamCode.Trim().ToUpperInvariant();
            var val = (dto.ParamValue ?? "").Trim();
            if (code == "DEAL.PDIHOUR" && (string.IsNullOrEmpty(val) || !int.TryParse(val, out _)))
                return Results.BadRequest(new { error = "Số giờ PDI phải là số nguyên!" });
            var ex = await db.ParamPdis.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ParamCode == code);
            if (ex is not null)
            {
                ex.ParamName = dto.ParamName; ex.ParamValue = val; ex.UpdatedAt = DateTime.Now;
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.ParamCode, updated = true });
            }
            var r = new ParamPdi { OrgId = t.OrgId, ParamCode = code, ParamName = dto.ParamName, ParamValue = val };
            db.ParamPdis.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.ParamCode, updated = false });
        }).RequireAuthorization();


        app.MapDelete("/api/parampdis/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var x = await db.ParamPdis.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.ParamCode == code);
            if (x is null) return Results.NotFound(new { code });
            db.ParamPdis.Remove(x); await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        // ===== Danh sách email nhận cảnh báo (WarningEmail — port 1:1 FrmMst_Warning_Email, Admin/Product) =====
        app.MapGet("/api/warningemails", async (AppDbContext db, ITenantContext t, string? type, string? active) =>
        {
            var q = db.WarningEmails.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(x => x.WarningType.Contains(type!.ToUpper()));
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(x => x.FlagActive == active);
            var items = await q.OrderBy(x => x.WarningType).Take(500)
                .Select(x => new { x.WarningType, x.WarningName, x.EmailList, x.FlagActive, updatedAt = x.UpdatedAt.ToString("yyyy-MM-dd HH:mm"), x.CreatedAt }).ToListAsync();   // #1261 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Upsert theo loại cảnh báo (Mst_EmailStaffWarning_Update): mỗi loại 1 danh sách email; nhập lại = cập nhật.
        app.MapPost("/api/warningemails", async (WarningEmailDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.WarningType)) return Results.BadRequest(new { error = "Chưa chọn loại cảnh báo." });
            if (string.IsNullOrWhiteSpace(dto.EmailList)) return Results.BadRequest(new { error = "Vui lòng nhập danh sách email!" });
            var type = dto.WarningType.Trim().ToUpperInvariant();
            var ex = await db.WarningEmails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WarningType == type);
            if (ex is not null)
            {
                ex.WarningName = dto.WarningName; ex.EmailList = dto.EmailList.Trim(); ex.FlagActive = "1"; ex.UpdatedAt = DateTime.Now;
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.WarningType, updated = true });
            }
            var r = new WarningEmail { OrgId = t.OrgId, WarningType = type, WarningName = dto.WarningName, EmailList = dto.EmailList.Trim(), FlagActive = "1" };
            db.WarningEmails.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.WarningType, updated = false });
        }).RequireAuthorization();


        app.MapPost("/api/warningemails/{type}/toggle", async (string type, AppDbContext db, ITenantContext t) =>
        {
            type = type.Trim().ToUpperInvariant();
            var x = await db.WarningEmails.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.WarningType == type);
            if (x is null) return Results.NotFound(new { type });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { x.WarningType, flagActive = x.FlagActive });
        }).RequireAuthorization();


        // ===== Hạn mức số ngày trễ vận tải (DelayTransport — port 1:1 FrmMst_QuanLyHanMucDoTreVanTai, Admin/Product) =====
        app.MapGet("/api/delaytransports", async (AppDbContext db, ITenantContext t, string? dealer, string? storage, string? active) =>
        {
            var q = db.DelayTransports.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(storage)) q = q.Where(x => x.StorageCode == storage);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(x => x.FlagActive == active);
            var items = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.StorageCode).Take(500)
                .Select(x => new { x.DealerCode, x.DealerName, x.StorageCode, x.StorageName, x.DelayDays, x.FlagActive, x.CreatedAt }).ToListAsync();   // #1294 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Upsert theo (đại lý + kho): mỗi cặp 1 hạn mức số ngày trễ; nhập lại = cập nhật.
        app.MapPost("/api/delaytransports", async (DelayTransportDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Chưa chọn đại lý." });
            if (string.IsNullOrWhiteSpace(dto.StorageCode)) return Results.BadRequest(new { error = "Chưa chọn kho." });
            if (dto.DelayDays < 0) return Results.BadRequest(new { error = "Số ngày trễ không hợp lệ." });
            var dl = dto.DealerCode.Trim().ToUpperInvariant(); var st = dto.StorageCode.Trim().ToUpperInvariant();
            var ex = await db.DelayTransports.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dl && x.StorageCode == st);
            if (ex is not null)
            {
                ex.DealerName = dto.DealerName; ex.StorageName = dto.StorageName; ex.DelayDays = dto.DelayDays; ex.FlagActive = "1";
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.DealerCode, ex.StorageCode, updated = true });
            }
            var r = new DelayTransport { OrgId = t.OrgId, DealerCode = dl, DealerName = dto.DealerName, StorageCode = st, StorageName = dto.StorageName, DelayDays = dto.DelayDays, FlagActive = "1" };
            db.DelayTransports.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.DealerCode, r.StorageCode, updated = false });
        }).RequireAuthorization();


        app.MapPost("/api/delaytransports/{dealer}/{storage}/toggle", async (string dealer, string storage, AppDbContext db, ITenantContext t) =>
        {
            dealer = dealer.Trim().ToUpperInvariant(); storage = storage.Trim().ToUpperInvariant();
            var x = await db.DelayTransports.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.DealerCode == dealer && v.StorageCode == storage);
            if (x is null) return Results.NotFound(new { dealer, storage });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { x.DealerCode, x.StorageCode, flagActive = x.FlagActive });
        }).RequireAuthorization();


        // ===== Chi phí lưu kho theo kho + loại chi phí (InventoryCost — port 1:1 FrmMst_QuanLyChiPhiLuuKho, Admin/Product) =====
        app.MapGet("/api/inventorycosts", async (AppDbContext db, ITenantContext t, string? storage, string? costType, string? active) =>
        {
            var q = db.InventoryCosts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(storage)) q = q.Where(x => x.StorageCode == storage);
            if (!string.IsNullOrWhiteSpace(costType)) q = q.Where(x => x.CostTypeCode == costType);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(x => x.FlagActive == active);
            var items = await q.OrderBy(x => x.StorageCode).ThenBy(x => x.CostTypeCode).Take(500)
                .Select(x => new { x.StorageCode, x.StorageName, x.CostTypeCode, x.CostTypeName, x.UnitPrice, x.FlagActive, x.CreatedAt }).ToListAsync();   // #1294 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Upsert theo (kho + loại chi phí): mỗi cặp 1 đơn giá; nhập lại = cập nhật.
        app.MapPost("/api/inventorycosts", async (InventoryCostDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.StorageCode)) return Results.BadRequest(new { error = "Chưa chọn kho." });
            if (string.IsNullOrWhiteSpace(dto.CostTypeCode)) return Results.BadRequest(new { error = "Chưa chọn loại chi phí." });
            if (dto.UnitPrice < 0) return Results.BadRequest(new { error = "Đơn giá không hợp lệ." });
            var st = dto.StorageCode.Trim().ToUpperInvariant(); var ct = dto.CostTypeCode.Trim().ToUpperInvariant();
            var ex = await db.InventoryCosts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StorageCode == st && x.CostTypeCode == ct);
            if (ex is not null)
            {
                ex.StorageName = dto.StorageName; ex.CostTypeName = dto.CostTypeName; ex.UnitPrice = dto.UnitPrice; ex.FlagActive = "1";
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.StorageCode, ex.CostTypeCode, updated = true });
            }
            var r = new InventoryCost { OrgId = t.OrgId, StorageCode = st, StorageName = dto.StorageName, CostTypeCode = ct, CostTypeName = dto.CostTypeName, UnitPrice = dto.UnitPrice, FlagActive = "1" };
            db.InventoryCosts.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.StorageCode, r.CostTypeCode, updated = false });
        }).RequireAuthorization();


        app.MapPost("/api/inventorycosts/{storage}/{costType}/toggle", async (string storage, string costType, AppDbContext db, ITenantContext t) =>
        {
            storage = storage.Trim().ToUpperInvariant(); costType = costType.Trim().ToUpperInvariant();
            var x = await db.InventoryCosts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.StorageCode == storage && v.CostTypeCode == costType);
            if (x is null) return Results.NotFound(new { storage, costType });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { x.StorageCode, x.CostTypeCode, flagActive = x.FlagActive });
        }).RequireAuthorization();


        // ===== Đơn giá thiết bị GPS theo hợp đồng (GpsUnitPrice — port 1:1 FrmMst_UnitPriceGPS, Admin/Product) =====
        // ⛔ HỢP NHẤT THỰC THỂ SONG TRÙNG (ca thứ 6 — CUỐI của sweep, #59): khối này trước đây ghi vào
        // `GpsUnitPrice` RIÊNG, trong khi `/api/unitpricegps` ghi vào `MstUnitPriceGPS` —
        // **cùng bảng nguồn `Mst_UnitPriceGPS`**, cột gần như y hệt. Nay dùng CHUNG một bảng.
        app.MapGet("/api/gpsunitprices", async (AppDbContext db, ITenantContext t, string? contract, string? active) =>
        {
            var qy = db.MstUnitPriceGpsItems.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(contract)) qy = qy.Where(x => x.ContractNo.Contains(contract!));
            if (!string.IsNullOrWhiteSpace(active)) qy = qy.Where(x => x.FlagActive == active);
            var items = await qy.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.Id, x.ContractNo, x.UnitPrice, x.FlagActive,
                effStartDate = x.EffStartDate.HasValue ? x.EffStartDate.Value.ToString("yyyy-MM-dd") : "",
                x.UpdatedAt, x.LogLUDateTime, x.LogLUBy   // #1422 §12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Upsert theo số hợp đồng. Guard của nguồn (Mst_UnitPriceGPS_Save): số HĐ + **ngày hiệu lực** + đơn giá
        // đều BẮT BUỘC, đơn giá không âm; lưu xong nguồn set FlagActive = "1".
        app.MapPost("/api/gpsunitprices", async (GpsUnitPriceDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ContractNo)) return Results.BadRequest(new { error = "Chưa nhập số hợp đồng." });
            if (dto.UnitPrice < 0) return Results.BadRequest(new { error = "Đơn giá không hợp lệ." });
            if (dto.EffStartDate is null) return Results.BadRequest(new { error = "Chưa nhập ngày hiệu lực." });
            var no = dto.ContractNo.Trim();
            var ex = await db.MstUnitPriceGpsItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ContractNo == no);
            var updated = ex is not null;
            if (ex is null) { ex = new MstUnitPriceGPS { OrgId = t.OrgId, ContractNo = no }; db.MstUnitPriceGpsItems.Add(ex); }
            ex.UnitPrice = dto.UnitPrice; ex.EffStartDate = dto.EffStartDate;
            ex.FlagActive = "1";                       // nguồn luôn set Flag.Active khi lưu
            ex.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { ex.ContractNo, updated });
        }).RequireAuthorization();


        app.MapPost("/api/gpsunitprices/{contract}/toggle", async (string contract, AppDbContext db, ITenantContext t) =>
        {
            contract = contract.Trim();
            var x = await db.MstUnitPriceGpsItems.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.ContractNo == contract);
            if (x is null) return Results.NotFound(new { contract });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1"; x.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { x.ContractNo, flagActive = x.FlagActive });
        }).RequireAuthorization();

        app.MapGet("/api/invoiceids", async (AppDbContext db, ITenantContext t, string? type, string? active) =>
        {
            var q = db.InvoiceIDs.Where(i => i.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(i => i.InvoiceIDType == type);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(i => i.FlagActive == active);
            var items = await q.OrderByDescending(i => i.Id).Take(500).Select(i => new { i.InvoiceIDCode, i.InvoiceIDType, i.EffectiveDate, i.FlagActive, i.CreatedAt }).ToListAsync();   // #1294 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/invoiceids", async (InvoiceIDDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.InvoiceIDType) || !_invIdTypes.Contains(dto.InvoiceIDType))
                return Results.BadRequest(new { error = "Loại HĐ = HTC | HTCLD | TCG." });
            if (string.IsNullOrWhiteSpace(dto.InvoiceIDCode)) return Results.BadRequest(new { error = $"Số hiệu hóa đơn {dto.InvoiceIDType} bắt buộc nhập" });
            if (dto.EffectiveDate is null) return Results.BadRequest(new { error = "Ngày hiệu lực bắt buộc nhập" });
            if (dto.EffectiveDate.Value.Date < DateTime.Now.Date) return Results.BadRequest(new { error = "Ngày hiệu lực không hợp lệ (không được trong quá khứ)." });
            var code = dto.InvoiceIDCode.Trim();
            if (await db.InvoiceIDs.AnyAsync(i => i.OrgId == t.OrgId && i.InvoiceIDType == dto.InvoiceIDType && i.InvoiceIDCode == code))
                return Results.BadRequest(new { error = $"Số hiệu {code} loại {dto.InvoiceIDType} đã tồn tại!" });
            var i2 = new InvoiceID { OrgId = t.OrgId, InvoiceIDCode = code, InvoiceIDType = dto.InvoiceIDType, EffectiveDate = dto.EffectiveDate.Value, FlagActive = "1", CreatedDate = DateTime.Now, CreatedBy = "system", LogLUDateTime = DateTime.Now, LogLUBy = "system" };   // #B188 nguon ghi du 4 cot vet sua
            db.InvoiceIDs.Add(i2); await db.SaveChangesAsync();
            return Results.Ok(new { i2.InvoiceIDCode, i2.InvoiceIDType, message = "Đã thêm mới thành công" });
        }).RequireAuthorization();


        app.MapPost("/api/invoiceids/{type}/{code}/toggle", async (string type, string code, AppDbContext db, ITenantContext t) =>
        {
            type = type.Trim().ToUpperInvariant(); code = code.Trim();
            var i = await db.InvoiceIDs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InvoiceIDType == type && x.InvoiceIDCode == code);
            if (i is null) return Results.NotFound(new { type, code });
            i.FlagActive = i.FlagActive == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { i.InvoiceIDCode, i.InvoiceIDType, flagActive = i.FlagActive });
        }).RequireAuthorization();


        // ===== Phân bổ xe theo vùng (CarAllocationByArea — port 1:1 FrmMst_CarAllocationByArea, 2010.HTC/Admin/Product) =====
        app.MapGet("/api/carallocations", async (AppDbContext db, ITenantContext t, string? model, string? active) =>
        {
            var q = db.CarAllocationByAreas.Where(a => a.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(a => a.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(a => a.FlagActive == active);
            var items = await q.OrderByDescending(a => a.Id).Take(500).Select(a => new { a.ModelCode, a.SpecCode, a.MBPercent, a.MTPercent, a.MNPercent, a.FlagActive, a.CreatedAt }).ToListAsync();   // #1262 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/carallocations", async (CarAllocationDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ModelCode)) return Results.BadRequest(new { error = "Mã Model không được để trống!" });
            if (string.IsNullOrWhiteSpace(dto.SpecCode)) return Results.BadRequest(new { error = "Mã Spec không được để trống!" });
            if (dto.MBPercent < 0 || dto.MTPercent < 0 || dto.MNPercent < 0) return Results.BadRequest(new { error = "Tỷ lệ không hợp lệ." });
            if (dto.MBPercent + dto.MTPercent + dto.MNPercent != 100) return Results.BadRequest(new { error = "Tổng tỷ lệ 3 miền phải = 100%!" });
            var md = dto.ModelCode.Trim().ToUpperInvariant(); var sp = dto.SpecCode.Trim().ToUpperInvariant();
            var ex = await db.CarAllocationByAreas.FirstOrDefaultAsync(a => a.OrgId == t.OrgId && a.ModelCode == md && a.SpecCode == sp);
            if (ex is not null) { ex.MBPercent = dto.MBPercent; ex.MTPercent = dto.MTPercent; ex.MNPercent = dto.MNPercent; ex.FlagActive = "1"; await db.SaveChangesAsync(); return Results.Ok(new { ex.ModelCode, ex.SpecCode, updated = true }); }
            var a2 = new CarAllocationByArea { OrgId = t.OrgId, ModelCode = md, SpecCode = sp, MBPercent = dto.MBPercent, MTPercent = dto.MTPercent, MNPercent = dto.MNPercent, FlagActive = "1" };
            db.CarAllocationByAreas.Add(a2); await db.SaveChangesAsync();
            return Results.Ok(new { a2.ModelCode, a2.SpecCode, updated = false });
        }).RequireAuthorization();


        app.MapPost("/api/carallocations/{model}/{spec}/toggle", async (string model, string spec, AppDbContext db, ITenantContext t) =>
        {
            model = model.Trim().ToUpperInvariant(); spec = spec.Trim().ToUpperInvariant();
            var a = await db.CarAllocationByAreas.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == model && x.SpecCode == spec);
            if (a is null) return Results.NotFound(new { model, spec });
            a.FlagActive = a.FlagActive == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { a.ModelCode, a.SpecCode, flagActive = a.FlagActive });
        }).RequireAuthorization();


        // ===== Mã OCN xe (CarOCN — port 1:1 FrmCarOCN, 2010.HTC/Admin/Product) =====
        app.MapGet("/api/carocns", async (AppDbContext db, ITenantContext t, string? model, string? active, string? q) =>
        {
            var query = db.CarOCNs.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(model)) query = query.Where(c => c.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(c => c.FlagActive == active);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(c => c.OCNCode.Contains(q) || (c.OCNDesc != null && c.OCNDesc.Contains(q)));
            var items = await query.OrderByDescending(c => c.Id).Take(500).Select(c => new { c.OCNCode, c.ModelCode, c.OCNDesc, c.FlagActive, c.CreatedAt }).ToListAsync();   // #1262 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/carocns", async (CarOCNDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.OCNCode)) return Results.BadRequest(new { error = "Chưa nhập mã OCN." });
            if (string.IsNullOrWhiteSpace(dto.ModelCode)) return Results.BadRequest(new { error = "Chưa nhập model." });
            // audit 2026-09-03: nguồn (gviewDbAdvancedOption_ValidatingEditor/gviewExcel_ValidatingEditor) bắt buộc
            // MỌI cột editable không rỗng, kể cả OCN_Desc — port trước để OCNDesc optional.
            if (string.IsNullOrWhiteSpace(dto.OCNDesc)) return Results.BadRequest(new { error = "Chưa nhập mô tả OCN." });
            var oc = dto.OCNCode.Trim().ToUpperInvariant(); var md = dto.ModelCode.Trim().ToUpperInvariant();
            if (await db.CarOCNs.AnyAsync(c => c.OrgId == t.OrgId && c.OCNCode == oc && c.ModelCode == md))
                return Results.BadRequest(new { error = $"OCN {oc} của model {md} đã tồn tại!" });
            var c = new CarOCN { OrgId = t.OrgId, OCNCode = oc, ModelCode = md, OCNDesc = dto.OCNDesc, FlagActive = "1" };
            db.CarOCNs.Add(c); await db.SaveChangesAsync();
            return Results.Ok(new { c.OCNCode, c.ModelCode });
        }).RequireAuthorization();


        app.MapPost("/api/carocns/{model}/{code}/toggle", async (string model, string code, AppDbContext db, ITenantContext t) =>
        {
            model = model.Trim().ToUpperInvariant(); code = code.Trim().ToUpperInvariant();
            var c = await db.CarOCNs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == model && x.OCNCode == code);
            if (c is null) return Results.NotFound(new { model, code });
            c.FlagActive = c.FlagActive == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { c.OCNCode, c.ModelCode, flagActive = c.FlagActive });
        }).RequireAuthorization();



        // ===== Ngân hàng đại lý (DealerBank — port 1:1 FrmDealerBank, 2010.HTC/Admin/Product) =====
        app.MapGet("/api/dealerbanks", async (AppDbContext db, ITenantContext t, string? dealer, string? bank, string? active) =>
        {
            var q = db.DealerBanks.Where(b => b.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(b => b.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(bank)) q = q.Where(b => b.BankCode == bank);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(b => b.FlagActive == active);
            var items = await q.OrderByDescending(b => b.Id).Take(500)
                .Select(b => new { b.BankCode, b.DealerCode, b.BankBranchCode, b.BankBranchName,
                    b.CreditContractNo, b.CreditContractDate, b.CreditAmount,
                    b.FlagBankGrt, b.FlagBankPmt, b.FlagActive,
                    b.Remark, b.LogLUDateTime, b.LogLUBy, b.CreatedAt }).ToListAsync();   // #1263 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dealerbanks", async (DealerBankDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // audit 2026-09-03: bổ sung guard đúng nguồn FrmDealerBank.btnImport_Click/gviewDb_ValidateRow
            if (string.IsNullOrWhiteSpace(dto.BankCode)) return Results.BadRequest(new { error = "Mã ngân hàng không được để trống!" });
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Mã đại lý không được để trống!" });
            var bk = dto.BankCode.Trim().ToUpperInvariant(); var dl = dto.DealerCode.Trim().ToUpperInvariant();
            // #324 đọc danh mục ngân hàng từ bảng riêng MstBanks (trước đọc bảng chung Masters.Category="Bank" ⇒ 2 nguồn sự thật).
            if (!await db.MstBanks.AnyAsync(m => m.OrgId == t.OrgId && m.BankCode == bk && m.FlagActive == "1"))
                return Results.BadRequest(new { error = $"Mã ngân hàng {bk} không hợp lệ!" });
            if (!await db.Dealers.AnyAsync(d => d.OrgId == t.OrgId && d.DealerCode == dl && d.Status == "1"))
                return Results.BadRequest(new { error = $"Mã đại lý {dl} không hợp lệ!" });
            if (dto.CreditAmount < 0) return Results.BadRequest(new { error = "Phải >= 0!" });
            if (!string.IsNullOrWhiteSpace(dto.FlagBankGrt) && dto.FlagBankGrt != "0" && dto.FlagBankGrt != "1")
                return Results.BadRequest(new { error = "Kiểu dữ liệu không chính xác" });
            if (!string.IsNullOrWhiteSpace(dto.FlagBankPmt) && dto.FlagBankPmt != "0" && dto.FlagBankPmt != "1")
                return Results.BadRequest(new { error = "Kiểu dữ liệu không chính xác" });
            if (await db.DealerBanks.AnyAsync(b => b.OrgId == t.OrgId && b.BankCode == bk && b.DealerCode == dl))
                return Results.BadRequest(new { error = $"Ngân hàng {bk} của đại lý {dl} đã tồn tại!" });
            var b = new DealerBank
            {
                OrgId = t.OrgId, BankCode = bk, DealerCode = dl, BankBranchCode = dto.BankBranchCode, BankBranchName = dto.BankBranchName,
                CreditContractNo = dto.CreditContractNo, CreditContractDate = dto.CreditContractDate,
                CreditAmount = dto.CreditAmount, FlagBankGrt = dto.FlagBankGrt ?? "0", FlagBankPmt = dto.FlagBankPmt ?? "0", FlagActive = "1",
                // 🔴 #133 parity Mst_BankDealer (KHÔNG phải Mst_DealerBank — bảng tên đó không tồn tại):
                //    nguồn ghi thêm Remark + dấu vết sửa (Biz.HTC.WH.cs:4966-4968).
                Remark = dto.Remark,
                LogLUDateTime = DateTime.Now,
                LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"
            };
            db.DealerBanks.Add(b); await db.SaveChangesAsync();
            return Results.Ok(new { b.BankCode, b.DealerCode });
        }).RequireAuthorization();


        app.MapPost("/api/dealerbanks/{dealer}/{bank}/toggle", async (string dealer, string bank, AppDbContext db, ITenantContext t) =>
        {
            dealer = dealer.Trim().ToUpperInvariant(); bank = bank.Trim().ToUpperInvariant();
            var b = await db.DealerBanks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.BankCode == bank);
            if (b is null) return Results.NotFound(new { dealer, bank });
            b.FlagActive = b.FlagActive == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { b.BankCode, b.DealerCode, flagActive = b.FlagActive });
        }).RequireAuthorization();


        // ===== Ngưỡng tồn kho đại lý (DealerInventoryThreshold — port 1:1 FrmMst_DealerInventoryThreshold, 2010.HTC/Admin/Product) =====
        app.MapGet("/api/dealerinvthresholds", async (AppDbContext db, ITenantContext t, string? dealer, string? model, string? active) =>
        {
            var q = db.DealerInventoryThresholds.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(x => x.FlagActive == active);
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new { x.DealerCode, x.ModelCode, x.Qty, x.FlagActive, x.CreatedAt }).ToListAsync();   // #1263 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dealerinvthresholds", async (DealerInvThresholdDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Chưa nhập mã đại lý." });
            if (string.IsNullOrWhiteSpace(dto.ModelCode)) return Results.BadRequest(new { error = "Chưa nhập model." });
            if (dto.Qty < 0) return Results.BadRequest(new { error = "Số lượng ngưỡng không hợp lệ." });
            var dl = dto.DealerCode.Trim().ToUpperInvariant(); var md = dto.ModelCode.Trim().ToUpperInvariant();
            var ex = await db.DealerInventoryThresholds.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dl && x.ModelCode == md);
            if (ex is not null) { ex.Qty = dto.Qty; ex.FlagActive = "1"; await db.SaveChangesAsync(); return Results.Ok(new { ex.DealerCode, ex.ModelCode, ex.Qty, updated = true }); }
            var x2 = new DealerInventoryThreshold { OrgId = t.OrgId, DealerCode = dl, ModelCode = md, Qty = dto.Qty, FlagActive = "1" };
            db.DealerInventoryThresholds.Add(x2); await db.SaveChangesAsync();
            return Results.Ok(new { x2.DealerCode, x2.ModelCode, x2.Qty, updated = false });
        }).RequireAuthorization();


        app.MapPost("/api/dealerinvthresholds/{dealer}/{model}/toggle", async (string dealer, string model, AppDbContext db, ITenantContext t) =>
        {
            dealer = dealer.Trim().ToUpperInvariant(); model = model.Trim().ToUpperInvariant();
            var x = await db.DealerInventoryThresholds.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.DealerCode == dealer && v.ModelCode == model);
            if (x is null) return Results.NotFound(new { dealer, model });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { x.DealerCode, x.ModelCode, flagActive = x.FlagActive });
        }).RequireAuthorization();


        // ===== #B148/#B149/#B150 ĐỐI CHIẾU PARITY + VÁ CỤM NGƯỠNG TỒN ĐẠI LÝ =====
        //       nguồn `Mst_DealerInventoryThreshold_GetX` / `_Update` / `_Delete` (`DMS40/0.01.Master.cs`)
        // Trace LIVE: WS64 `:97481` (Get) · `:97622` (Update) · `:97695` (Delete) · `:97551` (CreateMulti).
        // **3B đo theo dải dòng tường minh, khớp cả 2 máy**:
        //   `12674,12833 / 7496ac4ee9c1118a035b7157a7183992`  (`GetX` — thân thật, dùng chung cho `_Get` và `_GetWH`)
        //   `12834,13003 / b87aecb2843bfa5d03deb7356f8c993c`  (`_Update`)
        //   `13004,13143 / 9fec5d8d166100e3885d46c3c1660043`  (`_Delete`)
        // 📌 Màn này **đã port từ trước** (`/api/dealerinvthresholds` …). Lượt này **đọc nguồn rồi đối chiếu**
        //   và tìm ra **BỐN gap thật** — vá ba, ghi nợ một:
        // 🔴 **GAP 1 — `_Update` của nguồn là CẬP NHẬT TỪNG PHẦN, port cũ ghi đè cả cụm**:
        //     nguồn dựng `alColumnEffective` theo cờ `strFt_Cols_Upd.Contains("…DealerCode"/"…ModelCode"/
        //     "…Qty"/"…FlagActive")` ⇒ **chỉ cột được yêu cầu mới bị ghi**.
        //     Port cũ (`POST /api/dealerinvthresholds`) là upsert đặt luôn `FlagActive = "1"` ⇒ **sửa số lượng
        //     cũng BẬT LẠI bản đã tắt** — hành vi nguồn không có. ⇒ thêm `PUT` cập nhật từng phần (#B149).
        // 🔴 **GAP 2 — thiếu hẳn đường XOÁ**: nguồn `_Delete` **xoá THẬT** (`dt.Rows[0].Delete()` rồi
        //     `SaveData`), không phải đổi cờ. Port cũ chỉ có `/toggle`. ⇒ thêm `DELETE` (#B150).
        //     ⚠️ Đối chiếu **#B117**: hàm tên `…_Deleted` bên hoá đơn **KHÔNG xoá** mà đổi trạng thái.
        //       ⇒ **Tên không quyết định hành vi** — phải đọc thân (luật `C0-…sextusdecimus`).
        // 🔴 **GAP 3 — thiếu cột vết sửa**: nguồn thêm `LogLUDateTime` + `LogLUBy` vào `alColumnEffective`
        //     **vô điều kiện** ở cả `_Update` lẫn `_Delete`. ⇒ §12 bổ sung hai cột (entity + Seeder + response).
        //     ⚠️ **Lỗi định dạng CÓ THẬT trong nguồn**: `DateTime.Now.ToString(**"yyyyMMddHH:mm:ss"**)` —
        //       **thiếu dấu phân cách ngày và khoảng trắng** ⇒ chuỗi kiểu `2026090814:23:11`.
        //       Cùng file có **77** chỗ dùng đúng `"yyyy-MM-dd HH:mm:ss"`, chỉ **1** chỗ này sai;
        //       `Biz.HTC.WH.cs` có thêm **10** chỗ cùng lỗi. **KHÔNG port lỗi này** — MiniHTC ghi
        //       `DateTime` thật; ghi nhận để nghiệp vụ sửa nguồn.
        // 🔴 **GAP 4 (ghi nợ, chưa vá)** — `_Get` của nguồn có **phân trang `MyIdxSeq` + bảng `MySummaryTable`
        //     với `MyCount` đếm TRƯỚC khi cắt trang**; port cũ `Take(500)` cứng và **không trả tổng số**
        //     ⇒ giao diện không biết còn bao nhiêu dòng. Vá ngay ở #B148 bằng `recordStart/recordCount`.
        // ✅ Guard nguồn giữ nguyên: `_Update`/`_Delete` gọi `Mst_DealerInventoryThreshold_CheckDB(…,
        //    TConst.Flag.Active)` ⇒ **chỉ thao tác được trên bản đang hiệu lực**.
        // ✅ Nguồn ghi **cả `_dbMain` và `_dbWH`** (`SaveData` hai lần) — MiniHTC một CSDL.
        app.MapGet("/api/dealerinvthresholds/paged", async (
            AppDbContext db, ITenantContext t, string? dealer, string? model, string? active,
            int? recordStart, int? recordCount) =>
        {
            var q = db.DealerInventoryThresholds.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer.Trim());
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode == model.Trim());
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(x => x.FlagActive == active.Trim());

            // 🔴 Nguồn sắp `order by mmi.DealerCode, mmi.ModelCode` (tăng dần) — KHÔNG phải theo Id giảm dần.
            var all = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.ModelCode).AsNoTracking().ToListAsync();
            var myCount = all.Count;                                   // đếm TRƯỚC khi cắt trang
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Mst_DealerInventoryThreshold = page.Select((x, i) => new
                {
                    MyIdxSeq = start + i,
                    x.DealerCode, x.ModelCode, x.Qty, x.FlagActive, x.LogLUDateTime, x.LogLUBy
                }),
                recordStart = start, recordCount = count,
                gap4Note = "GAP 4 (da va o day): _Get cua nguon co phan trang MyIdxSeq + bang MySummaryTable voi MyCount DEM TRUOC KHI CAT TRANG; port cu Take(500) cung va KHONG tra tong so => giao dien khong biet con bao nhieu dong.",
                orderNote = "Nguon sap 'order by mmi.DealerCode, mmi.ModelCode' (TANG DAN) - port cu sap theo Id GIAM DAN."
            });
        }).RequireAuthorization();


        app.MapPut("/api/dealerinvthresholds/{dealer}/{model}", async (
            string dealer, string model, DealerInvThresholdUpdDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dl = (dealer ?? "").Trim().ToUpperInvariant();
            var md = (model ?? "").Trim().ToUpperInvariant();
            var x = await db.DealerInventoryThresholds
                .FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.DealerCode == dl && v.ModelCode == md);
            if (x is null) return Results.NotFound(new { dealer = dl, model = md });

            // ✅ Guard nguồn: CheckDB(..., TConst.Flag.Active) ⇒ chỉ sửa được bản ĐANG HIỆU LỰC.
            if (x.FlagActive != "1")
                return Results.BadRequest(new
                {
                    error = "Mst_DealerInventoryThreshold_Update",
                    check = new { x.DealerCode, x.ModelCode, x.FlagActive },
                    note = "Nguon goi Mst_DealerInventoryThreshold_CheckDB(..., TConst.Flag.Active) => CHI thao tac duoc tren ban dang hieu luc."
                });

            // 🔴 CẬP NHẬT TỪNG PHẦN — chỉ cột được gửi mới ghi (đúng `alColumnEffective` của nguồn).
            var written = new List<string>();
            if (dto.Qty is not null) { x.Qty = dto.Qty.Value; written.Add("Qty"); }
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) { x.FlagActive = dto.FlagActive.Trim(); written.Add("FlagActive"); }
            // LogLU* luôn ghi (vô điều kiện, đúng nguồn).
            x.LogLUDateTime = DateTime.Now; written.Add("LogLUDateTime");
            x.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; written.Add("LogLUBy");
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                x.DealerCode, x.ModelCode, x.Qty, x.FlagActive, x.LogLUDateTime, x.LogLUBy,
                columnsWritten = written,
                partialUpdateNote = "CAP NHAT TUNG PHAN: nguon dung alColumnEffective theo co strFt_Cols_Upd.Contains('...DealerCode'/'...ModelCode'/'...Qty'/'...FlagActive') => CHI cot duoc yeu cau moi bi ghi. Port cu (POST /api/dealerinvthresholds) la upsert dat luon FlagActive = '1' => SUA SO LUONG CUNG BAT LAI ban da tat - hanh vi nguon KHONG CO.",
                logLuNote = "Nguon them LogLUDateTime + LogLUBy vao alColumnEffective VO DIEU KIEN. LOI DINH DANG CO THAT trong nguon: DateTime.Now.ToString('yyyyMMddHH:mm:ss') - THIEU dau phan cach ngay va khoang trang => chuoi kieu '2026090814:23:11'. Cung file co 77 cho dung dung 'yyyy-MM-dd HH:mm:ss', chi 1 cho nay sai; Biz.HTC.WH.cs co them 10 cho cung loi. KHONG port loi nay.",
                twoDbNote = "Nguon SaveData HAI LAN (_dbMain va _dbWH)."
            });
        }).RequireAuthorization();


        app.MapDelete("/api/dealerinvthresholds/{dealer}/{model}", async (
            string dealer, string model, AppDbContext db, ITenantContext t) =>
        {
            var dl = (dealer ?? "").Trim().ToUpperInvariant();
            var md = (model ?? "").Trim().ToUpperInvariant();
            var x = await db.DealerInventoryThresholds
                .FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.DealerCode == dl && v.ModelCode == md);
            if (x is null) return Results.NotFound(new { dealer = dl, model = md });

            if (x.FlagActive != "1")
                return Results.BadRequest(new
                {
                    error = "Mst_DealerInventoryThreshold_Delete",
                    check = new { x.DealerCode, x.ModelCode, x.FlagActive },
                    note = "Nguon goi CheckDB(..., TConst.Flag.Active) truoc khi xoa."
                });

            // 🔴 XOÁ THẬT — nguồn `dt.Rows[0].Delete()` rồi SaveData, KHÔNG phải đổi cờ.
            db.DealerInventoryThresholds.Remove(x);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                deleted = true, dealerCode = dl, modelCode = md,
                hardDeleteNote = "XOA THAT: nguon chay dt_Mst_DealerInventoryThreshold.Rows[0].Delete() roi SaveData - KHONG phai doi co. Doi chieu #B117: ham ten '..._Deleted' ben hoa don thi KHONG xoa ma doi trang thai => TEN KHONG QUYET DINH HANH VI, phai doc than (luat C0-...sextusdecimus).",
                twoDbNote = "Nguon SaveData HAI LAN (_dbMain va _dbWH)."
            });
        }).RequireAuthorization();


        // ===== #B151/#B152 NGƯỠNG BÁN HÀNG THEO ĐẠI LÝ × MODEL — `Mst_MngRateTonKhoBanHang_Get` / `_Save`
        //       (`DMS40/0.01.Master.cs`) =====
        // Trace LIVE: WS64 chỉ có **HAI cửa** cho cụm này — `_Get` và `_Save` (không có `_Update`/`_Delete`
        //   riêng; xoá đi kèm `_Save` qua cờ). **3B đo theo dải dòng tường minh, khớp cả 2 máy**:
        //   `7288,7524 / 9e9962fa54f8350ea064e4fecb7874d1`  (`_Get`)
        //   `7525,7838 / 01366eb32abda53d25e3a73b08a83a9b`  (`_Save`)
        //   ⚠️ Biên `_Save` phải chặn ở `#endregion` + `#region // Auto_MapVIN_MapRound:` (dòng 7839);
        //     nếu chặn theo "hàm `public` kế tiếp" sẽ ra **2400 dòng** — trùm sang cụm khác
        //     (đúng cảnh báo `C0-…tricesimustertius`: **độ dài dải bất thường = dấu hiệu trùm lố**).
        // 🔴 **ĐỪNG NHẦM VỚI `Mst_DealerInventoryThreshold` (#B148–#B150)** — hai bảng **rất giống nhau**:
        //     cùng khoá `(DealerCode, ModelCode)`, cùng màn kiểu master, cùng `left join Mst_Dealer` +
        //     `Mst_CarModel`. Khác biệt thật:
        //       · bảng kia là **ngưỡng TỒN** (`Qty`, có `FlagActive`, có `_Update`/`_Delete` riêng);
        //       · bảng này là **ngưỡng BÁN** (`NguongBH`, có `Remark`, **KHÔNG có `FlagActive`**,
        //         chỉ có `_Save` gộp cả thêm/sửa/xoá).
        //     ⇒ Không có cờ hiệu lực nghĩa là **không có khái niệm "tắt tạm"** — muốn bỏ thì **xoá hẳn**.
        // 🔴 Cột ghi (`MyBuildDBDT_Common`): `DealerCode` · `ModelCode` · **`NguongBH`** · `Remark` ·
        //   `LogLUDateTime` · `LogLUBy`.
        // 🔴 **`_Save` = xoá theo khoá rồi chèn lại**, `FlagIsDelete = "1"` (`TConst.Flag.Yes`) ⇒ **chỉ xoá**
        //   — **cùng khuôn #B138/#B141**, nhưng ở đây khoá chỉ **hai** cột (kia bốn/ba cột).
        // 🔴 Guard: bảng đầu vào thiếu ⇒ `…_Save_Input_Mst_MngRateTonKhoBanHangTblNotFound`;
        //   `ModelCode` không tồn tại ⇒ `…_Save_InvalidModelCode`.
        //   ⚠️ **KHÔNG có guard cho `DealerCode`** dù nó cũng là nửa khoá — nguồn chỉ kiểm model.
        //     Ghi lại, **không tự thêm** (thêm guard = từ chối dữ liệu mà hệ cũ vẫn nhận).
        // 🔴 `_Get`: phân trang `MyIdxSeq` + `MyCount` **đếm trước khi cắt trang**; sắp
        //   **`DealerCode asc, ModelCode asc`**; trả **hai bảng** `MySummaryTable` + `Mst_MngRateTonKhoBanHang`.
        // 📌 §12: thực thể `MngRateTonKhoBanHang` + Seeder + DbSet + DTO + có ở **cả POST và GET**.
        app.MapGet("/api/dms40/mngrate-tonkho-banhang", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? modelCode,
            int? recordStart, int? recordCount) =>
        {
            var q = db.MngRateTonKhoBanHangs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode.Trim());
            if (!string.IsNullOrWhiteSpace(modelCode)) q = q.Where(x => x.ModelCode == modelCode.Trim());

            var all = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.ModelCode).AsNoTracking().ToListAsync();
            var myCount = all.Count;                                   // đếm TRƯỚC khi cắt trang
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName }).ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First().DealerName);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId)
                .Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Mst_MngRateTonKhoBanHang = page.Select((x, i) => new
                {
                    MyIdxSeq = start + i,
                    x.DealerCode, x.ModelCode, x.NguongBH, x.Remark, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
                    md_DealerName = dealers.TryGetValue(x.DealerCode, out var dn) ? dn : null,
                    mcm_ModelName = models.TryGetValue(x.ModelCode, out var mn) ? mn : null
                }),
                recordStart = start, recordCount = count,
                notSameAsInventoryThresholdNote = "DUNG NHAM VOI Mst_DealerInventoryThreshold (#B148-#B150): hai bang RAT GIONG NHAU (cung khoa DealerCode+ModelCode, cung left join Mst_Dealer + Mst_CarModel). Khac that: bang kia la NGUONG TON (Qty, CO FlagActive, co _Update/_Delete rieng); bang nay la NGUONG BAN (NguongBH, co Remark, KHONG co FlagActive, chi co _Save gop ca them/sua/xoa). Khong co co hieu luc nghia la KHONG CO khai niem 'tat tam' - muon bo thi XOA HAN.",
                pagingNote = "Phan trang MyIdxSeq + MyCount DEM TRUOC KHI CAT TRANG; sap DealerCode asc, ModelCode asc; tra HAI bang MySummaryTable + Mst_MngRateTonKhoBanHang."
            });
        }).RequireAuthorization();


        app.MapPost("/api/dms40/mngrate-tonkho-banhang/save", async (
            MngRateTonKhoBanHangSaveDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Rows is null)
                return Results.BadRequest(new { error = "Mst_MngRateTonKhoBanHang_Save_Input_Mst_MngRateTonKhoBanHangTblNotFound" });

            var isDelete = (dto.FlagIsDelete ?? "0").Trim() == "1";
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => m.ModelCode).ToListAsync()).ToHashSet();

            // 🔴 CHỈ kiểm ModelCode — nguồn KHÔNG có guard cho DealerCode. Không tự thêm.
            foreach (var r in dto.Rows)
            {
                var mc = (r.ModelCode ?? "").Trim();
                if (!models.Contains(mc))
                    return Results.BadRequest(new { error = "Mst_MngRateTonKhoBanHang_Save_InvalidModelCode", check = new { ModelCode = mc } });
            }

            var keys = dto.Rows.Select(r => ((r.DealerCode ?? "").Trim(), (r.ModelCode ?? "").Trim())).ToHashSet();
            var existing = await db.MngRateTonKhoBanHangs.Where(x => x.OrgId == t.OrgId).ToListAsync();
            var toDelete = existing.Where(x => keys.Contains((x.DealerCode, x.ModelCode))).ToList();
            db.MngRateTonKhoBanHangs.RemoveRange(toDelete);

            var inserted = 0;
            if (!isDelete)
                foreach (var r in dto.Rows)
                {
                    db.MngRateTonKhoBanHangs.Add(new MngRateTonKhoBanHang
                    {
                        OrgId = t.OrgId,
                        DealerCode = (r.DealerCode ?? "").Trim(),
                        ModelCode = (r.ModelCode ?? "").Trim(),
                        NguongBH = r.NguongBH,
                        Remark = r.Remark,
                        CreatedDate = r.CreatedDate ?? now,
                        CreatedBy = r.CreatedBy ?? by,
                        LogLUDateTime = now, LogLUBy = by
                    });
                    inserted++;
                }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                flagIsDelete = isDelete ? "1" : "0",
                deleted = toDelete.Count, inserted,
                deleteInsertNote = "_Save = xoa theo khoa roi chen lai; FlagIsDelete = '1' (TConst.Flag.Yes) => CHI XOA - cung khuon #B138/#B141, nhung o day khoa chi HAI cot (kia bon/ba cot).",
                guardNote = "Guard: bang dau vao thieu => _Save_Input_..._TblNotFound; ModelCode khong ton tai => _Save_InvalidModelCode. KHONG co guard cho DealerCode du no cung la nua khoa - nguon chi kiem model. Ghi lai, KHONG tu them (them guard = tu choi du lieu ma he cu van nhan).",
                columnsNote = "Cot ghi (MyBuildDBDT_Common): DealerCode, ModelCode, NguongBH, Remark, LogLUDateTime, LogLUBy.",
                twoDbNote = "Nguon ghi ca _dbMain va _dbWH."
            });
        }).RequireAuthorization();


        // ===== #B153/#B154 BIÊN ĐỘ DUYỆT ĐƠN HÀNG — `Mst_AmplitudeApprOrd_Get` / `_Save`
        //       (`DataWH/BizHTC.zTemp.cs`) =====
        // **3B đo theo dải dòng tường minh, khớp cả 2 máy**:
        //   `55872,56111 / 49d47ffd4f4d139c8330cc68af1d9c35`  (`_Get`)
        //   `55560,55871 / 6b00596d22dd5dfdedb8e82ab0f1f5fa`  (`_Save`)
        //   ⚠️ `_Save` nằm **TRƯỚC** `_Get` trong file (55560 < 55872) — thứ tự khai báo **không** theo
        //     thứ tự nghiệp vụ; đừng giả định "Get đứng trước Save" khi dò biên.
        // 🔴 **HAI NGƯỠNG RIÊNG BIỆT, KHÔNG PHẢI MỘT**: `AmplitudeOrdMax` (biên độ **đơn hàng**) và
        //   `AmplitudePlanMax` (biên độ **kế hoạch**). Dùng lẫn ⇒ **duyệt sai hạn mức**. Khoá `(DealerCode, ModelCode)`.
        // 🔴 **Cụm thứ BA cùng khuôn trong một lượt** — ba bảng master khác nhau, **cùng khoá đôi**
        //   `(DealerCode, ModelCode)`, cùng `left join Mst_Dealer` + `Mst_CarModel`, cùng phân trang:
        //     · `Mst_DealerInventoryThreshold` (#B148–#B150) — ngưỡng **tồn**, có `FlagActive`, có `_Delete` riêng;
        //     · `Mst_MngRateTonKhoBanHang`     (#B151–#B152) — ngưỡng **bán**, có `Remark`, chỉ `_Get`/`_Save`;
        //     · `Mst_AmplitudeApprOrd`         (#B153–#B154) — **biên độ duyệt**, hai cột ngưỡng, chỉ `_Get`/`_Save`.
        //   ⇒ Ba bảng **không thay thế được cho nhau**; nhìn lướt rất dễ nhầm.
        // 🔴 `_Save`: **xoá theo khoá đôi rồi chèn lại**, `FlagIsDelete = "1"` ⇒ **chỉ xoá** (khuôn #B152).
        //   Guard: bảng đầu vào thiếu ⇒ `…_Save_Input_Mst_AmplitudeApprOrdTblNotFound`;
        //   `ModelCode` sai ⇒ `…_Save_InvalidModelCode`. **Không có guard `DealerCode`** — **y hệt #B152**,
        //   ⇒ đây là **thói quen của cả cụm**, không phải sơ suất một chỗ. Vẫn **không tự thêm**.
        // 🔴 `_Get`: sắp **`DealerCode asc, ModelCode asc`**, `MyCount` **đếm trước khi cắt trang**,
        //   trả **hai bảng** `MySummaryTable` + `Mst_AmplitudeApprOrd`.
        // 📌 §12: thực thể `AmplitudeApprOrd` + Seeder + DbSet + DTO + có ở **cả POST và GET**.
        app.MapGet("/api/dms40/amplitude-appr-ord", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? modelCode,
            int? recordStart, int? recordCount) =>
        {
            var q = db.AmplitudeApprOrds.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode.Trim());
            if (!string.IsNullOrWhiteSpace(modelCode)) q = q.Where(x => x.ModelCode == modelCode.Trim());

            var all = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.ModelCode).AsNoTracking().ToListAsync();
            var myCount = all.Count;                                   // đếm TRƯỚC khi cắt trang
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName }).ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First().DealerName);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId)
                .Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Mst_AmplitudeApprOrd = page.Select((x, i) => new
                {
                    MyIdxSeq = start + i,
                    x.DealerCode, x.ModelCode, x.AmplitudeOrdMax, x.AmplitudePlanMax, x.LogLUDateTime, x.LogLUBy,
                    md_DealerName = dealers.TryGetValue(x.DealerCode, out var dn) ? dn : null,
                    mcm_ModelName = models.TryGetValue(x.ModelCode, out var mn) ? mn : null
                }),
                recordStart = start, recordCount = count,
                twoThresholdNote = "HAI NGUONG RIENG BIET, KHONG PHAI MOT: AmplitudeOrdMax (bien do DON HANG) va AmplitudePlanMax (bien do KE HOACH). Dung lan => DUYET SAI HAN MUC.",
                threeSiblingTablesNote = "CUM THU BA CUNG KHUON: ba bang master khac nhau, CUNG KHOA DOI (DealerCode, ModelCode), cung left join Mst_Dealer + Mst_CarModel, cung phan trang: Mst_DealerInventoryThreshold (#B148-#B150, nguong TON, co FlagActive, co _Delete rieng); Mst_MngRateTonKhoBanHang (#B151-#B152, nguong BAN, co Remark); Mst_AmplitudeApprOrd (#B153-#B154, BIEN DO DUYET, hai cot nguong). Ba bang KHONG thay the duoc cho nhau.",
                declOrderNote = "_Save nam TRUOC _Get trong file (55560 < 55872) - thu tu khai bao KHONG theo thu tu nghiep vu; dung gia dinh 'Get dung truoc Save' khi do bien."
            });
        }).RequireAuthorization();


        app.MapPost("/api/dms40/amplitude-appr-ord/save", async (
            AmplitudeApprOrdSaveDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Rows is null)
                return Results.BadRequest(new { error = "Mst_AmplitudeApprOrd_Save_Input_Mst_AmplitudeApprOrdTblNotFound" });

            var isDelete = (dto.FlagIsDelete ?? "0").Trim() == "1";
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => m.ModelCode).ToListAsync()).ToHashSet();
            foreach (var r in dto.Rows)
            {
                var mc = (r.ModelCode ?? "").Trim();
                if (!models.Contains(mc))
                    return Results.BadRequest(new { error = "Mst_AmplitudeApprOrd_Save_InvalidModelCode", check = new { ModelCode = mc } });
            }

            var keys = dto.Rows.Select(r => ((r.DealerCode ?? "").Trim(), (r.ModelCode ?? "").Trim())).ToHashSet();
            var existing = await db.AmplitudeApprOrds.Where(x => x.OrgId == t.OrgId).ToListAsync();
            var toDelete = existing.Where(x => keys.Contains((x.DealerCode, x.ModelCode))).ToList();
            db.AmplitudeApprOrds.RemoveRange(toDelete);

            var inserted = 0;
            if (!isDelete)
                foreach (var r in dto.Rows)
                {
                    db.AmplitudeApprOrds.Add(new AmplitudeApprOrd
                    {
                        OrgId = t.OrgId,
                        DealerCode = (r.DealerCode ?? "").Trim(),
                        ModelCode = (r.ModelCode ?? "").Trim(),
                        AmplitudeOrdMax = r.AmplitudeOrdMax,
                        AmplitudePlanMax = r.AmplitudePlanMax,
                        LogLUDateTime = now, LogLUBy = by
                    });
                    inserted++;
                }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                flagIsDelete = isDelete ? "1" : "0",
                deleted = toDelete.Count, inserted,
                deleteInsertNote = "_Save = xoa theo KHOA DOI roi chen lai; FlagIsDelete = '1' => CHI XOA (khuon #B152).",
                noDealerGuardNote = "Guard chi kiem ModelCode - KHONG co guard DealerCode, y het #B152 => day la THOI QUEN CUA CA CUM, khong phai so suat mot cho. Van KHONG tu them.",
                columnsNote = "Cot ghi: DealerCode, ModelCode, AmplitudeOrdMax, AmplitudePlanMax, LogLUDateTime, LogLUBy.",
                twoDbNote = "Nguon ghi ca _dbMain va _dbWH."
            });
        }).RequireAuthorization();


        // ===== #B155 CHI TIẾT LOẠI HUỶ HỢP ĐỒNG — `Mst_CtrCancelTypeDtl_Get` (`DMS40/0.01.Master.cs`) =====
        // Cửa public `:13144` là **vỏ mỏng (122 dòng)** gọi thân thật `Mst_CtrCancelTypeDtl_GetX` `:13267`.
        // **3B đo TRÊN THÂN THẬT, khớp cả 2 máy**: `13267,13438 / a1a7696ab6646ab1732d6836b17cc849`.
        // 🔴 Khoá **MỘT cột** `CtrCTDNo`; sắp `mcctd.CtrCTDNo asc`; `MyCount` đếm **trước** khi cắt trang;
        //   trả **hai bảng** `MySummaryTable` + `Mst_CtrCancelTypeDtl`.
        // 🔴 WS64 **chỉ có cửa `_Get`** cho bảng này — **không** có `_Add`/`_Update`/`_Delete`.
        //   ⇒ Đây là **danh mục chỉ đọc từ phía ứng dụng**; dữ liệu nạp bằng đường khác (script/DB).
        //     **Không tự sinh** endpoint ghi — làm vậy là **mở một cửa nguồn không có**.
        app.MapGet("/api/dms40/ctr-cancel-type-dtls", async (
            AppDbContext db, ITenantContext t, string? ctrCTDNo, string? flagActive,
            int? recordStart, int? recordCount) =>
        {
            var q = db.CtrCancelTypeDtls.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(ctrCTDNo)) q = q.Where(x => x.CtrCTDNo == ctrCTDNo.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive.Trim());

            var all = await q.OrderBy(x => x.CtrCTDNo).AsNoTracking().ToListAsync();
            var myCount = all.Count;                                   // đếm TRƯỚC khi cắt trang
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Mst_CtrCancelTypeDtl = page.Select((x, i) => new
                {
                    MyIdxSeq = start + i,
                    x.CtrCTDNo, x.CtrCancelTypeCode, x.CtrCTDName, x.FlagActive, x.LogLUDateTime, x.LogLUBy
                }),
                recordStart = start, recordCount = count,
                readOnlyNote = "WS64 CHI CO cua _Get cho bang nay - KHONG co _Add/_Update/_Delete => day la DANH MUC CHI DOC tu phia ung dung; du lieu nap bang duong khac (script/DB). KHONG tu sinh endpoint ghi - lam vay la MO MOT CUA NGUON KHONG CO.",
                wrapperNote = "Cua public :13144 la VO MONG (122 dong) goi than that Mst_CtrCancelTypeDtl_GetX :13267 - 3B do tren THAN THAT."
            });
        }).RequireAuthorization();


        // ===== #B156/#B157 NHÓM PHÂN BỔ NGUỒN CUNG — `Mst_MapVINSupplyDistributionSum_Get` / `_Update`
        //       (`DMS40/0.01.Master.cs`) =====
        // Cửa `_Get` `:13504` là vỏ mỏng gọi `…_GetX` `:13627`.
        // **3B đo theo dải dòng tường minh, khớp cả 2 máy**:
        //   `13627,13776 / 5488c244749ee62992b8a94d2b0e5e8d`  (`_GetX`)
        //   `13777,13920 / ac0bd12064259fbc6366719f8a489114`  (`_Update`)
        //   ⚠️ Biên `_Update` chặn ở `#endregion` dòng **13921**, không phải ở "hàm `public` kế tiếp".
        // 🔴 **Chỉ HAI cột sửa được**: `SPDBSName` và `FlagActive` (`bUpd_SPDBSName` / `bUpd_FlagActive`).
        //   **`SPDBSCode` KHÔNG nằm trong danh sách sửa** ⇒ mã nhóm là **bất biến**; muốn đổi mã phải tạo bản
        //   mới. Port cho sửa `SPDBSCode` là **mở một khả năng nguồn cố ý chặn**.
        // 🔴 **Cập nhật TỪNG PHẦN** đúng khuôn #B149: chỉ cột được yêu cầu mới ghi; `LogLUDateTime`/`LogLUBy`
        //   ghi **vô điều kiện**.
        //   ✅ Ở hàm này nguồn dùng **đúng** định dạng `"yyyy-MM-dd HH:mm:ss"` — **khác** `Mst_DealerInventoryThreshold`
        //     (#B148) dùng nhầm `"yyyyMMddHH:mm:ss"`. ⇒ Xác nhận lỗi kia là **lỗi gõ đơn lẻ**, không phải quy ước.
        // 🔴 `_Update` gọi `Mst_MapVINSupplyDistributionSum_CheckDB` trước khi ghi (bản phải tồn tại).
        // 🔴 `_Get`: sắp **`mmi.SPDBSCode`**, `MyCount` đếm trước khi cắt trang, hai bảng ra.
        // 📌 §12: `CtrCancelTypeDtl` + `MapVinSupplyDistSum` + Seeder + DbSet + DTO + có ở cả POST và GET.
        app.MapGet("/api/dms40/mapvin-supply-distsum", async (
            AppDbContext db, ITenantContext t, string? spdbsCode, string? flagActive,
            int? recordStart, int? recordCount) =>
        {
            var q = db.MapVinSupplyDistSums.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(spdbsCode)) q = q.Where(x => x.SPDBSCode == spdbsCode.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive.Trim());

            var all = await q.OrderBy(x => x.SPDBSCode).AsNoTracking().ToListAsync();
            var myCount = all.Count;
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Mst_MapVINSupplyDistributionSum = page.Select((x, i) => new
                {
                    MyIdxSeq = start + i,
                    x.SPDBSCode, x.SPDBSName, x.FlagActive, x.LogLUDateTime, x.LogLUBy
                }),
                recordStart = start, recordCount = count,
                orderNote = "Sap theo mmi.SPDBSCode; MyCount dem TRUOC khi cat trang; hai bang ra."
            });
        }).RequireAuthorization();


        app.MapPut("/api/dms40/mapvin-supply-distsum/{spdbsCode}", async (
            string spdbsCode, MapVinSupplyDistSumUpdDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (spdbsCode ?? "").Trim();
            var x = await db.MapVinSupplyDistSums.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.SPDBSCode == code);
            if (x is null)
                return Results.NotFound(new
                {
                    error = "Mst_MapVINSupplyDistributionSum_Update",
                    check = new { SPDBSCode = code },
                    note = "Nguon goi Mst_MapVINSupplyDistributionSum_CheckDB truoc khi ghi - ban phai ton tai."
                });

            // 🔴 CHỈ HAI cột sửa được; SPDBSCode là BẤT BIẾN (không có trong danh sách bUpd_*).
            var written = new List<string>();
            if (dto.SPDBSName is not null) { x.SPDBSName = dto.SPDBSName; written.Add("SPDBSName"); }
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) { x.FlagActive = dto.FlagActive.Trim(); written.Add("FlagActive"); }
            x.LogLUDateTime = DateTime.Now; written.Add("LogLUDateTime");
            x.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; written.Add("LogLUBy");
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                x.SPDBSCode, x.SPDBSName, x.FlagActive, x.LogLUDateTime, x.LogLUBy,
                columnsWritten = written,
                immutableKeyNote = "CHI HAI cot sua duoc: SPDBSName va FlagActive (bUpd_SPDBSName / bUpd_FlagActive). SPDBSCode KHONG nam trong danh sach sua => ma nhom la BAT BIEN; muon doi ma phai tao ban moi. Port cho sua SPDBSCode la MO MOT KHA NANG NGUON CO Y CHAN.",
                partialUpdateNote = "Cap nhat TUNG PHAN dung khuon #B149: chi cot duoc yeu cau moi ghi; LogLUDateTime/LogLUBy ghi VO DIEU KIEN.",
                dateFormatNote = "O ham nay nguon dung DUNG dinh dang 'yyyy-MM-dd HH:mm:ss' - KHAC Mst_DealerInventoryThreshold (#B148) dung nham 'yyyyMMddHH:mm:ss'. Xac nhan loi kia la LOI GO DON LE, khong phai quy uoc.",
                twoDbNote = "Nguon SaveData hai lan (_dbMain va _dbWH)."
            });
        }).RequireAuthorization();


        // ===== #B158/#B159/#B160 BA DANH MỤC CHỈ ĐỌC — `Mst_GPSErrorType_Get` · `Mst_Marriage_Get` ·
        //       `Mst_DisbursementType_Get` =====
        // 🔴 **Cả ba chỉ có ĐÚNG MỘT cửa `_Get` ở WS64** (đếm bằng `grep -o "_biz.<Tên>_[A-Za-z]*" | sort -u`)
        //   ⇒ **danh mục chỉ đọc**, không sinh endpoint ghi (luật `C0-…undequadragesimus`).
        // **3B đo theo dải dòng tường minh, khớp cả 2 máy**:
        //   `StorageFG/BizHTC.ZTempGPS.cs        4507,4727      / 249d94ac3b160908a4e79dc20a30fc14`
        //   `DataWH/Biz.HTC.WH.cs                <xem dưới>     / 57d5f68938a5eb74287150a81b5d7b30`
        //   `BankIntergration/BizHTC.VietinBank.cs 27131,27303  / 8017e36267ede43bfbae7c8bda0dde0b`
        // 🔴🔴 **CA 3B LỆCH ĐẦU TIÊN — file khác nhau giữa hai máy**: `Biz.HTC.WH.cs` có
        //   **212978 dòng ở laptop** và **212983 dòng ở máy 150**; `Mst_Marriage_GetX` bắt đầu ở
        //   **191826** (laptop) và **191831** (máy 150) — **lệch đúng 5 dòng**.
        //   Đo theo cùng một dải số ⇒ **md5 khác nhau** (`57d5f689…` vs `db534beb…`) — dễ bị hiểu nhầm là
        //   "hai máy có mã khác nhau". Định vị **theo TÊN trên từng máy** rồi đo `157` dòng ⇒ **md5 khớp**.
        //   ⇒ Đây đúng là ca mà luật 3B ("tìm hàm theo TÊN trên mỗi máy vì offset khác nhau") viết ra để bắt.
        // 🔴 **`Mst_Marriage` KHÔNG SẮP XẾP**: dòng `--order by mm.MarriageCode` **bị comment**, trong khi
        //   hai danh mục kia sắp rõ ràng (`GPSErrorType`, `mdt.DisbursementType asc`).
        //   Mà bảng Draft vẫn đánh `identity(bigint,0,1) MyIdxSeq` ⇒ **số thứ tự phụ thuộc thứ tự SQL Server
        //   trả về**, không ổn định giữa các lần chạy ⇒ **phân trang có thể trùng/sót dòng** khi người dùng
        //   lật trang. Ghi lại, **không tự thêm `order by`** (thêm là đổi thứ tự dữ liệu người dùng đang thấy).
        //   📌 Port MiniHTC sắp theo `MarriageCode` để **ổn định**, và **gắn cờ `sourceHasNoOrderBy`** nói rõ
        //     đây là **khác biệt có chủ ý** so với nguồn.
        // 🔴 `Mst_GPSErrorType_Get` nhận **BA danh sách điều kiện rời** (`…GPSErrorTypeConditionList`,
        //   `…GPSGPSErrorTypeNameConditionList` ⚠️ **tên có `GPSGPS` lặp** — giữ nguyên, `…FlagActiveConditionList`)
        //   thay vì một `strFt_WhereClause` chung như hai màn kia.
        // 🔴 Cả ba: `MyCount` đếm **trước** khi cắt trang, trả **hai bảng** `MySummaryTable` + bảng dữ liệu.
        // 📌 §12: `GpsErrorType` · `MstMarriage` · `DisbursementType` + Seeder + DbSet + response.
        app.MapGet("/api/masters/gps-error-types", async (
            AppDbContext db, ITenantContext t, string? gpsErrorType, string? gpsErrorTypeName,
            string? flagActive, int? recordStart, int? recordCount) =>
        {
            var q = db.GpsErrorTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(gpsErrorType)) q = q.Where(x => x.GPSErrorType == gpsErrorType.Trim());
            if (!string.IsNullOrWhiteSpace(gpsErrorTypeName)) q = q.Where(x => x.GPSErrorTypeName == gpsErrorTypeName.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive.Trim());

            var all = await q.OrderBy(x => x.GPSErrorType).AsNoTracking().ToListAsync();
            var myCount = all.Count;
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Mst_GPSErrorType = page.Select((x, i) => new
                {
                    MyIdxSeq = start + i,
                    x.GPSErrorType,
                    x.GPSErrorTypeName,
                    x.FlagActive,
                    x.CreatedDate,
                    x.CreatedBy,
                    x.LogLUDateTime,
                    x.LogLUBy
                }),
                recordStart = start, recordCount = count,
                readOnlyNote = "Chi co DUNG MOT cua _Get o WS64 => danh muc CHI DOC, khong sinh endpoint ghi (luat C0-...undequadragesimus).",
                threeFilterNote = "Nhan BA danh sach dieu kien roi (...GPSErrorTypeConditionList, ...GPSGPSErrorTypeNameConditionList - TEN CO 'GPSGPS' LAP, giu nguyen -, ...FlagActiveConditionList) thay vi mot strFt_WhereClause chung nhu hai man kia."
            });
        }).RequireAuthorization();


        app.MapGet("/api/masters/gps-error-types/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.GpsErrorTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GPSErrorType == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_GPSErrorType_CheckDB_GPSErrorTypeNotFound", gpsErrorType = c });
            return Results.Ok(new
            {
                row.Id, row.GPSErrorType, row.GPSErrorTypeName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/masters/gps-error-types", async (GpsErrorTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.GPSErrorType ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần GPSErrorType." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.Mst_GPSErrorType_CheckDB_InvalidFlagActiveNotMatch", message = "FlagActive chỉ nhận 0/1." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var row = await db.GpsErrorTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GPSErrorType == code);
            var updated = row is not null;
            if (row is null)
            {
                row = new GpsErrorType
                {
                    OrgId = t.OrgId,
                    GPSErrorType = code,
                    CreatedDate = DateTime.Now,
                    CreatedBy = who
                };
                db.GpsErrorTypes.Add(row);
            }
            row.GPSErrorTypeName = dto.GPSErrorTypeName?.Trim();
            row.FlagActive = fa;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.GPSErrorType, row.GPSErrorTypeName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy,
                updated
            });
        }).RequireAuthorization();


        app.MapPost("/api/masters/gps-error-types/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.GpsErrorTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GPSErrorType == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_GPSErrorType_CheckDB_GPSErrorTypeNotFound", gpsErrorType = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.GPSErrorType, row.FlagActive, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        // #5660 — Mst_Marriage (`Biz.HTC.WH.cs:191522/191826` — xác nhận lại đúng số dòng đã ghi, `--order by
        // mm.MarriageCode` quả thật bị comment). Nguồn chỉ có `_Get`+`_CheckDB`, không Save — master DBA nạp.
        app.MapGet("/api/masters/marriages", async (
            AppDbContext db, ITenantContext t, string? marriageCode, string? flagActive,
            int? recordStart, int? recordCount) =>
        {
            var q = db.MstMarriages.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(marriageCode)) q = q.Where(x => x.MarriageCode == marriageCode.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive.Trim());

            // 📌 KHÁC NGUỒN CÓ CHỦ Ý: nguồn KHÔNG sắp (dòng order by bị comment) ⇒ MyIdxSeq không ổn định.
            var all = await q.OrderBy(x => x.MarriageCode).AsNoTracking().ToListAsync();
            var myCount = all.Count;
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Mst_Marriage = page.Select((x, i) => new { MyIdxSeq = start + i, x.MarriageCode, x.MarriageName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }),
                recordStart = start, recordCount = count,
                sourceHasNoOrderBy = true,
                noOrderByNote = "Mst_Marriage KHONG SAP XEP: dong '--order by mm.MarriageCode' BI COMMENT, trong khi hai danh muc kia sap ro rang. Bang Draft van danh identity(bigint,0,1) MyIdxSeq => SO THU TU PHU THUOC THU TU SQL SERVER TRA VE, khong on dinh giua cac lan chay => phan trang co the TRUNG/SOT DONG khi lat trang. Port MiniHTC sap theo MarriageCode de ON DINH - day la KHAC BIET CO CHU Y so voi nguon, khong tu them order by vao nguon.",
                machineDiffNote = "CA 3B LECH DAU TIEN: Biz.HTC.WH.cs co 212978 dong o laptop va 212983 dong o may 150; Mst_Marriage_GetX bat dau o 191826 (laptop) va 191831 (may 150) - lech dung 5 dong. Do theo cung mot dai so => md5 KHAC NHAU; dinh vi THEO TEN tren tung may roi do 157 dong => md5 KHOP (57d5f68938a5eb74287150a81b5d7b30)."
            });
        }).RequireAuthorization();


        app.MapGet("/api/masters/marriages/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var r = await db.MstMarriages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MarriageCode == c);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstMarriageNotFound", marriageCode = c });
            return Results.Ok(new
            {
                r.Id, r.MarriageCode, r.MarriageName, r.FlagActive,
                r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/masters/marriages", async (MstMarriageDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.MarriageCode ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần MarriageCode." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0/1." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var row = await db.MstMarriages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MarriageCode == code);
            var updated = row is not null;
            if (row is null)
            {
                row = new MstMarriage
                {
                    OrgId = t.OrgId,
                    MarriageCode = code,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? who
                };
                db.MstMarriages.Add(row);
            }
            row.MarriageName = dto.MarriageName;
            row.FlagActive = fa;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.MarriageCode, row.MarriageName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, updated
            });
        }).RequireAuthorization();


        app.MapPost("/api/masters/marriages/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.MstMarriages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MarriageCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstMarriageNotFound", marriageCode = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.MarriageCode, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();
    }
}

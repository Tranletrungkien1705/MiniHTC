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
    internal static void MapLegacyPart10(this WebApplication app)
    {

        // `Ser_MST_ROWarrantyWork_Save`: nguá»“n tra theo `ROWWorkCode` â€” cĂ³ thĂ¬ UPDATE (10 cá»™t), chÆ°a cĂ³ thĂ¬ INSERT
        // (13 cá»™t, `FlagActive`='1' + `CreatedDate`/`CreatedBy`). Cáº£ hai nhĂ¡nh Ä‘á»u ghi `LogLUDateTime`/`LogLUBy`.
        app.MapPost("/api/rowwarrantyworks", async (ROWarrantyWorkDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var code = (dto.ROWWorkCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ChÆ°a nháº­p mĂ£ cĂ´ng báº£o hĂ nh (ROWWorkCode)." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ Ä‘Æ°á»£c lĂ  0 hoáº·c 1." });
            var who = (partnerUserCode ?? "system").Trim();
            var now = DateTime.Now;
            var row = await db.ROWarrantyWorks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ROWWorkCode == code);
            if (row is null)
            {
                row = new ROWarrantyWork { OrgId = t.OrgId, ROWWorkCode = code, FlagActive = "1", CreatedDate = now, CreatedBy = who };
                db.ROWarrantyWorks.Add(row);
            }
            row.ROWWorkName = dto.ROWWorkName; row.Model = dto.Model; row.RateHour = dto.RateHour; row.Price = dto.Price;
            row.RatePrice = dto.RatePrice; row.VAT = dto.VAT; row.Remark = dto.Remark; row.AppTypeCode = dto.AppTypeCode;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            row.LogLUDateTime = now; row.LogLUBy = who; row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ROWWorkCode, row.ROWWorkName, row.Model, row.RateHour, row.Price, row.RatePrice, row.VAT, row.Remark, row.AppTypeCode, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        // `Ser_MST_ROWarrantyWork_Delete`: xoĂ¡ Cá»¨NG theo `ROWWorkCode`, KHĂ”NG kiá»ƒm tham chiáº¿u (nguá»“n khĂ´ng cĂ³ guard).
        app.MapDelete("/api/rowwarrantyworks/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = code.Trim();
            var row = await db.ROWarrantyWorks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ROWWorkCode == c);
            if (row is null) return Results.NotFound(new { code = c, error = "ErrCarSv.Ser_MST_ROWarrantyWork_NotFound" });
            db.ROWarrantyWorks.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();


        // ===== #1494 Danh má»¥c ÄÆ¯á»œNG DáºªN VIDEO (Ser_Mst_FilePathVideo â€” port 1:1 cá»¥m CRUD, TCMotor DMSCarSv/Tab) =====
        // Nguá»“n: `Tab/BizCarSv.Tab.cs` â€” `_Get` (:1921, SELECT `smfpv.*`), `_Add` (:2172), `_Update` (:2431),
        // `_Delete` (:2731). Bá»‘n `[WebMethod]` LIVE á»Ÿ `HTCWSCarSv/WSCarSv.asmx.cs` (:32938/32980/33019/33061)
        // gá»i THáº²NG báº£n tráº§n â‡’ Ä‘Ă¢y lĂ  báº£n LIVE. Báº£ng á»Ÿ DB CommonCenter (dĂ¹ng chung).
        // `_Get` lá»c theo `FilePathVideoCode`/`FilePathVideoName`/`FlagActive` (bĂ i há»c #540: Ă¡p Ä‘á»§ tham sá»‘).
        app.MapGet("/api/filepathvideos", async (AppDbContext db, ITenantContext t, string? filePathVideoCode, string? filePathVideoName, string? flagActive) =>
        {
            var qry = db.FilePathVideos.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(filePathVideoCode)) qry = qry.Where(x => x.FilePathVideoCode == filePathVideoCode);
            if (!string.IsNullOrWhiteSpace(filePathVideoName)) qry = qry.Where(x => x.FilePathVideoName != null && x.FilePathVideoName.Contains(filePathVideoName!));
            if (!string.IsNullOrWhiteSpace(flagActive)) qry = qry.Where(x => x.FlagActive == flagActive);
            var items = await qry.OrderBy(x => x.FilePathVideoCode).Take(500).Select(x => new { x.Id, x.FilePathVideoCode, x.IdxView,
                x.FilePathVideoName, x.FilePathVideo, x.FilePathAvatar, x.Remark, x.FlagActive,
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #1494 Â§12 â€” echo Ä‘á»§ cá»™t (nguá»“n SELECT smfpv.*)
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // `Ser_Mst_FilePathVideo_Add`: guard `FilePathVideoCode` rá»—ng â‡’ Raise; `CheckDB(Flag.No)` = mĂ£ PHáº¢I CHÆ¯A tá»“n táº¡i.
        // Ghi 9 cá»™t: FilePathVideoCode/IdxView/FilePathVideoName/FilePathVideo/FilePathAvatar/Remark/FlagActive/LogLUDateTime/LogLUBy.
        app.MapPost("/api/filepathvideos", async (FilePathVideoDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var code = (dto.FilePathVideoCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_FilePathVideo_Add_InvalidFilePathVideoCode", message = "ChÆ°a nháº­p mĂ£ Ä‘Æ°á»ng dáº«n video (FilePathVideoCode)." });
            var exists = await db.FilePathVideos.AnyAsync(x => x.OrgId == t.OrgId && x.FilePathVideoCode == code);
            if (exists) return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_FilePathVideo_CheckDB_FilePathVideExist", message = "MĂ£ Ä‘Æ°á»ng dáº«n video Ä‘Ă£ tá»“n táº¡i (nguá»“n CheckDB Flag.No)." });
            var who = (partnerUserCode ?? "system").Trim();
            var now = DateTime.Now;
            var row = new MstFilePathVideo { OrgId = t.OrgId, FilePathVideoCode = code, FlagActive = "1" };
            row.IdxView = dto.IdxView; row.FilePathVideoName = dto.FilePathVideoName; row.FilePathVideo = dto.FilePathVideo;
            row.FilePathAvatar = dto.FilePathAvatar; row.Remark = dto.Remark;
            row.CreatedDate = now; row.CreatedBy = who;
            row.LogLUDateTime = now; row.LogLUBy = who; row.UpdatedAt = now;
            db.FilePathVideos.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FilePathVideoCode, row.FilePathVideoName, row.IdxView, row.FilePathVideo, row.FilePathAvatar, row.Remark, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        // `Ser_Mst_FilePathVideo_Update`: guard `CheckDB(Flag.Yes)` = mĂ£ PHáº¢I tá»“n táº¡i. Ghi CHá»ŒN Lá»ŒC theo `Ft_Cols_Upd`
        // (IdxView/FilePathVideoName/FilePathVideo/FilePathAvatar/Remark/FlagActive) + luĂ´n LogLUDateTime/LogLUBy.
        app.MapPut("/api/filepathvideos/{code}", async (string code, FilePathVideoDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var c = code.Trim();
            var row = await db.FilePathVideos.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.FilePathVideoCode == c);
            if (row is null) return Results.NotFound(new { code = c, error = "ErrCarSv.Ser_Mst_FilePathVideo_CheckDB_FilePathVideNotFound" });
            var who = (partnerUserCode ?? "system").Trim();
            var now = DateTime.Now;
            row.IdxView = dto.IdxView; row.FilePathVideoName = dto.FilePathVideoName; row.FilePathVideo = dto.FilePathVideo;
            row.FilePathAvatar = dto.FilePathAvatar; row.Remark = dto.Remark;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            row.LogLUDateTime = now; row.LogLUBy = who; row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FilePathVideoCode, row.FilePathVideoName, row.IdxView, row.FilePathVideo, row.FilePathAvatar, row.Remark, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        // `Ser_Mst_FilePathVideo_Delete`: guard `CheckDB(Flag.Yes)` = mĂ£ PHáº¢I tá»“n táº¡i; xoĂ¡ Cá»¨NG theo `FilePathVideoCode`.
        app.MapDelete("/api/filepathvideos/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = code.Trim();
            var row = await db.FilePathVideos.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.FilePathVideoCode == c);
            if (row is null) return Results.NotFound(new { code = c, error = "ErrCarSv.Ser_Mst_FilePathVideo_CheckDB_FilePathVideNotFound" });
            db.FilePathVideos.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();


        // ===== #1495 Danh má»¥c Lá»–I TIáº¾P NHáº¬N (Ser_Mst_ReceptionError â€” port 1:1, TCMotor DMSCarSv/Tab) =====
        // Nguá»“n: `Tab/BizCarSv.Tab.cs:1425` `Ser_Mst_ReceptionError_Get` (SELECT `smre.*`). `[WebMethod]` LIVE
        // á»Ÿ `HTCWSCarSv/WSCarSv.asmx.cs:33091` gá»i báº£n tráº§n. Nguá»“n CHá»ˆ cĂ³ `_Get` â‡’ danh má»¥c CHá»ˆ Äá»ŒC.
        // Lá»c theo `ReceptionErrorCode`/`FlagActive` (bĂ i há»c #540: Ă¡p Ä‘á»§ tham sá»‘).
        app.MapGet("/api/receptionerrors", async (AppDbContext db, ITenantContext t, string? receptionErrorCode, string? flagActive) =>
        {
            var qry = db.ReceptionErrors.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(receptionErrorCode)) qry = qry.Where(x => x.ReceptionErrorCode == receptionErrorCode);
            if (!string.IsNullOrWhiteSpace(flagActive)) qry = qry.Where(x => x.FlagActive == flagActive);
            var items = await qry.OrderBy(x => x.ReceptionErrorCode).Take(500).Select(x => new { x.Id, x.ReceptionErrorCode,
                x.ReceptionErrorName, x.FlagActive, x.Remark, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt }).ToListAsync();   // #1495 Â§12 â€” echo Ä‘á»§ cá»™t (nguá»“n SELECT smre.*)
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== #1496 Danh má»¥c áº¢NH KIá»‚M TRA THEO DĂ’NG XE (Ser_Mst_ModelAudImage â€” port 1:1 cá»¥m CRUD, TCMotor DMSCarSv/Tab) =====
        // Nguá»“n: `Tab/BizCarSv.Tab.cs` â€” `_Get` (:223, SELECT `smmai.*`), `_Add` (:493), `_Update` (:771),
        // `_Delete` (:1027). Bá»‘n `[WebMethod]` LIVE á»Ÿ `HTCWSCarSv/WSCarSv.asmx.cs` (:33168/33211/33246/33284)
        // gá»i THáº²NG báº£n tráº§n. KhoĂ¡ tá»± nhiĂªn KĂ‰P: `ModelCode` + `ReceptionFAudType`.
        // `_Get` lá»c theo `ModelCode`/`ReceptionFAudType`/`FlagActive` (bĂ i há»c #540: Ă¡p Ä‘á»§ tham sá»‘).
        app.MapGet("/api/modelaudimages", async (AppDbContext db, ITenantContext t, string? modelCode, string? receptionFAudType, string? flagActive) =>
        {
            var qry = db.ModelAudImages.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(modelCode)) qry = qry.Where(x => x.ModelCode == modelCode);
            if (!string.IsNullOrWhiteSpace(receptionFAudType)) qry = qry.Where(x => x.ReceptionFAudType == receptionFAudType);
            if (!string.IsNullOrWhiteSpace(flagActive)) qry = qry.Where(x => x.FlagActive == flagActive);
            var items = await qry.OrderBy(x => x.ModelCode).ThenBy(x => x.ReceptionFAudType).Take(500).Select(x => new { x.Id, x.ModelCode,
                x.ReceptionFAudType, x.FilePath, x.Remark, x.FlagActive,
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #1496 Â§12 â€” echo Ä‘á»§ cá»™t (nguá»“n SELECT smmai.*)
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // `Ser_Mst_ModelAudImage_Add`: guard `ModelCode` rá»—ng â‡’ Raise; `ReceptionFAudType` rá»—ng â‡’ Raise;
        // `CheckDB(Flag.No)` = cáº·p khoĂ¡ PHáº¢I CHÆ¯A tá»“n táº¡i; `FilePath` rá»—ng â‡’ Raise.
        // Ghi 7 cá»™t: ModelCode/ReceptionFAudType/FilePath/Remark/FlagActive/LogLUDateTime/LogLUBy.
        app.MapPost("/api/modelaudimages", async (ModelAudImageDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var modelCode = (dto.ModelCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(modelCode)) return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_ModelAudImage_Add_InvalidModelCode", message = "ChÆ°a nháº­p mĂ£ dĂ²ng xe (ModelCode)." });
            var audType = (dto.ReceptionFAudType ?? "").Trim();
            if (string.IsNullOrWhiteSpace(audType)) return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_ModelAudImage_Add_InvalidReceptionFAudType", message = "ChÆ°a nháº­p loáº¡i kiá»ƒm tra (ReceptionFAudType)." });
            var filePath = (dto.FilePath ?? "").Trim();
            if (string.IsNullOrWhiteSpace(filePath)) return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_ModelAudImage_Add_InvalidFilePath", message = "ChÆ°a nháº­p Ä‘Æ°á»ng dáº«n áº£nh (FilePath)." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ Ä‘Æ°á»£c lĂ  0 hoáº·c 1." });
            var exists = await db.ModelAudImages.AnyAsync(x => x.OrgId == t.OrgId && x.ModelCode == modelCode && x.ReceptionFAudType == audType);
            if (exists) return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_ModelAudImage_CheckDB_ModelAudImageExist", message = "Cáº·p (ModelCode, ReceptionFAudType) Ä‘Ă£ tá»“n táº¡i (nguá»“n CheckDB Flag.No)." });
            var who = (partnerUserCode ?? "system").Trim();
            var now = DateTime.Now;
            var row = new ModelAudImage { OrgId = t.OrgId, ModelCode = modelCode, ReceptionFAudType = audType, FlagActive = "1" };
            row.FilePath = filePath; row.Remark = dto.Remark;
            row.CreatedDate = now; row.CreatedBy = who;
            row.LogLUDateTime = now; row.LogLUBy = who; row.UpdatedAt = now;
            db.ModelAudImages.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ModelCode, row.ReceptionFAudType, row.FilePath, row.Remark, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        // `Ser_Mst_ModelAudImage_Update`: guard `CheckDB(Flag.Yes)` = cáº·p khoĂ¡ PHáº¢I tá»“n táº¡i; `FilePath` rá»—ng â‡’ Raise.
        // Ghi CHá»ŒN Lá»ŒC theo `Ft_Cols_Upd` (FilePath/FlagActive) + luĂ´n LogLUDateTime/LogLUBy.
        app.MapPut("/api/modelaudimages/{modelCode}/{receptionFAudType}", async (string modelCode, string receptionFAudType, ModelAudImageDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var mc = modelCode.Trim(); var at = receptionFAudType.Trim();
            var row = await db.ModelAudImages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == mc && x.ReceptionFAudType == at);
            if (row is null) return Results.NotFound(new { modelCode = mc, receptionFAudType = at, error = "ErrCarSv.Ser_Mst_ModelAudImage_CheckDB_ModelAudImageNotFound" });
            var filePath = (dto.FilePath ?? "").Trim();
            if (string.IsNullOrWhiteSpace(filePath)) return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_ModelAudImage_Update_InvalidFilePath", message = "ChÆ°a nháº­p Ä‘Æ°á»ng dáº«n áº£nh (FilePath)." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ Ä‘Æ°á»£c lĂ  0 hoáº·c 1." });
            var who = (partnerUserCode ?? "system").Trim();
            var now = DateTime.Now;
            row.FilePath = filePath; row.Remark = dto.Remark;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            row.LogLUDateTime = now; row.LogLUBy = who; row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ModelCode, row.ReceptionFAudType, row.FilePath, row.Remark, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        // `Ser_Mst_ModelAudImage_Delete`: guard `CheckDB(Flag.Yes)` = cáº·p khoĂ¡ PHáº¢I tá»“n táº¡i; xoĂ¡ Cá»¨NG theo cáº·p khoĂ¡.
        app.MapDelete("/api/modelaudimages/{modelCode}/{receptionFAudType}", async (string modelCode, string receptionFAudType, AppDbContext db, ITenantContext t) =>
        {
            var mc = modelCode.Trim(); var at = receptionFAudType.Trim();
            var row = await db.ModelAudImages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == mc && x.ReceptionFAudType == at);
            if (row is null) return Results.NotFound(new { modelCode = mc, receptionFAudType = at, error = "ErrCarSv.Ser_Mst_ModelAudImage_CheckDB_ModelAudImageNotFound" });
            db.ModelAudImages.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = new { modelCode = mc, receptionFAudType = at } });
        }).RequireAuthorization();


        // ===== KhĂ¡ch Ä‘áº¿n xem xe (CustomerVisit â€” port 1:1 FrmCusVisit, 2010.HTC/Sales/RetailContract) =====
        app.MapGet("/api/customervisits", async (AppDbContext db, ITenantContext t, string? dealer, string? model, DateTime? from, DateTime? to) =>
        {
            var qry = db.CustomerVisits.Where(x => x.OrgId == t.OrgId);
            // #B62-fix: chuáº©n hoĂ¡ giá»‘ng nhĂ¡nh `/api/ctmvisits` vĂ  pivot `ctm-visit-pivot` (cĂ¹ng chuáº©n `Mst_Dealer.DealerCode`).
            if (!string.IsNullOrWhiteSpace(dealer)) { var dk = dealer.Trim().ToUpperInvariant(); qry = qry.Where(x => x.DealerCode == dk); }
            if (!string.IsNullOrWhiteSpace(model)) qry = qry.Where(x => x.ModelCode == model);
            if (from.HasValue) qry = qry.Where(x => x.CreatedAt >= from.Value);
            if (to.HasValue)
            {
                var toEnd = to.Value.TimeOfDay == TimeSpan.Zero ? to.Value.Date.AddDays(1).AddTicks(-1) : to.Value;
                qry = qry.Where(x => x.CreatedAt <= toEnd);
            }
            var items = await qry.OrderByDescending(x => x.Id).Take(500).Select(x => new { x.Id, x.CusVisitCode, x.DealerCode, x.Gender, x.RangeAgeCode, x.ModelCode, x.FlagActive, x.VisitDTime, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt }).ToListAsync();
            var byModel = items.GroupBy(x => x.ModelCode ?? "?").Select(g => new { model = g.Key, count = g.Count() }).OrderByDescending(g => g.count).ToList();
            var byGender = items.GroupBy(x => x.Gender ?? "?").Select(g => new { gender = g.Key, count = g.Count() }).ToList();
            return Results.Ok(new { count = items.Count, byModel, byGender, items });
        }).RequireAuthorization();


        app.MapPost("/api/customervisits", async (CustomerVisitDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // Guard nguá»“n FrmCusVisit.cs:85-87, 107-111: Gender báº¯t buá»™c lĂ  "0" (Nam) hoáº·c "1" (Ná»¯)
            var gender = (dto.Gender ?? "").Trim();
            if (gender != "0" && gender != "1") return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Giá»›i tĂ­nh báº¯t buá»™c lĂ  0 (Nam) hoáº·c 1 (Ná»¯)." });
            if (string.IsNullOrWhiteSpace((dto.RangeAgeCode ?? "").Trim())) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ChÆ°a chá»n Ä‘á»™ tuá»•i khĂ¡ch." });
            if (string.IsNullOrWhiteSpace((dto.ModelCode ?? "").Trim())) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ChÆ°a chá»n model xe quan tĂ¢m." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ Ä‘Æ°á»£c lĂ  0 hoáº·c 1." });

            var now = DateTime.Now;
            var by = (partnerUserCode ?? "system").Trim();
            var code = string.IsNullOrWhiteSpace((dto.CusVisitCode ?? "").Trim()) ? "CV" + now.ToString("yyMMddHHmmssfff") : dto.CusVisitCode!.Trim();

            var v = new CustomerVisit
            {
                OrgId = t.OrgId,
                // #B62-fix: cĂ¹ng khuĂ´n mĂ£ sinh vá»›i `/api/ctmvisits` ("CV" + yyMMddHHmmssfff) â€” sau há»£p nháº¥t hai
                // endpoint ghi CHUNG cá»™t `CusVisitCode`, Ä‘á»ƒ hai khuĂ´n (yyyyâ€¦ 19 kĂ½ tá»± vs yyâ€¦ 17 kĂ½ tá»±) lĂ  mĂ£ nhĂ o.
                CusVisitCode = code,
                // #B62-fix: `DealerCode` thĂ´ sáº½ bá»‹ INNER join `Mst_Dealer` trong pivot LOáº I IM Láº¶NG (Ä‘áº¿m vĂ o
                // `droppedByDealerJoin`) vĂ¬ nguá»“n khĂ´ng trim/upper. Chuáº©n hoĂ¡ Ä‘Ăºng nhÆ° nhĂ¡nh song trĂ¹ng Ä‘Ă£ lĂ m.
                DealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant(),
                Gender = gender,
                RangeAgeCode = dto.RangeAgeCode!.Trim(),
                ModelCode = dto.ModelCode!.Trim(),
                FlagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive!.Trim(),
                VisitDTime = dto.VisitDTime ?? now,
                CreatedDate = now,
                CreatedBy = by,
                LogLUDateTime = now,
                LogLUBy = by,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.CustomerVisits.Add(v);
            await db.SaveChangesAsync();
            return Results.Ok(new { v.Id, v.CusVisitCode, v.DealerCode, v.Gender, v.RangeAgeCode, v.ModelCode, v.FlagActive, v.VisitDTime, v.CreatedDate, v.CreatedBy, v.LogLUDateTime, v.LogLUBy, v.CreatedAt, v.UpdatedAt });
        }).RequireAuthorization();

        app.MapGet("/api/dealersalesmen", async (AppDbContext db, ITenantContext t, string? q, string? dealer, string? bdh, bool? all) =>
        {
            var qry = db.DealerSalesMen.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(dealer)) qry = qry.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(bdh)) qry = qry.Where(x => x.BDHStatus == bdh);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.SMCode.Contains(q!) || x.SMName!.Contains(q!) || x.SMHyundaiCode!.Contains(q!));
            var items = await qry.OrderBy(x => x.SMCode).Take(500).Select(x => new { x.Id, x.SMCode, x.SMHyundaiCode, x.SMName, x.DealerCode, x.SMEmail, x.SMPhoneNo, x.IdentityCardNo, x.SMGender, x.ProvinceCode, x.QualificationCode, x.StartDate, x.EndDate, x.SMStatus, x.BDHStatus, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dealersalesmen", async (DealerSalesManDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.SMCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ NVBH.", code = "Mst_SalesMan_Create_InvalidSMCode" });
            if (string.IsNullOrWhiteSpace((dto.SMName ?? "").Trim())) return Results.BadRequest(new { error = "ChÆ°a nháº­p tĂªn NVBH.", code = "Mst_SalesMan_Create_InvalidSMName" });
            var work = (dto.SMStatus ?? "THUVIEC").Trim().ToUpperInvariant();
            if (!smWorkStatuses.Contains(work)) return Results.BadRequest(new { error = "Tráº¡ng thĂ¡i lĂ m viá»‡c khĂ´ng há»£p lá»‡ (THUVIEC/CHINHTHUC/NGHIVIEC/CTVIEN).", code = "Mst_SalesMan_Create_InvalidSaleManWorking" });
            if (!string.IsNullOrWhiteSpace(dto.SMEmail) && !(dto.SMEmail!.Contains('@') && dto.SMEmail.Contains('.'))) return Results.BadRequest(new { error = "Email khĂ´ng há»£p lá»‡.", code = "Mst_SalesMan_Create_InvalidSMEmail" });
            var row = await db.DealerSalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SMCode == code);
            if (row is null) { row = new DealerSalesMan { OrgId = t.OrgId, SMCode = code, BDHStatus = "CHALLENGE", CreatedDate = dto.CreatedDate ?? DateTime.Now, CreatedBy = dto.CreatedBy ?? (user.Identity?.Name ?? "system") }; db.DealerSalesMen.Add(row); }   // #204
            row.SMHyundaiCode = dto.SMHyundaiCode; row.SMName = dto.SMName; row.DealerCode = dto.DealerCode; row.SMEmail = dto.SMEmail; row.SMPhoneNo = dto.SMPhoneNo; row.IdentityCardNo = dto.IdentityCardNo; row.SMGender = dto.SMGender; row.ProvinceCode = dto.ProvinceCode; row.QualificationCode = dto.QualificationCode; row.StartDate = dto.StartDate; row.EndDate = dto.EndDate; row.SMStatus = work; row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = dto.LogLUBy ?? (user.Identity?.Name ?? "system");
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.SMCode, row.SMName, row.SMStatus, row.BDHStatus, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/dealersalesmen/{id}/{action}", async (long id, string action, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.DealerSalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y NVBH.", code = "CommonAppData_MstSalesManNotFound", id });
            // đŸ”´ #204 Bá»” NHIá»†M, KHĂ”NG PHáº¢I DUYá»†T â€” `TConst.BDHStatus` (Const.Main.cs:1227) chá»‰ cĂ³ `CHALLENGE`
            //    (Ä‘ang thá»­ thĂ¡ch) vĂ  `APPOINT` (Ä‘Ă£ bá»• nhiá»‡m). Nguá»“n KHĂ”NG cĂ³ nhĂ¡nh "tá»« chá»‘i" cho trá»¥c nĂ y â‡’ bá»
            //    `reject`, vĂ  `approve` Ä‘á»•i thĂ nh `appoint` cho Ä‘Ăºng nghiá»‡p vá»¥ (giá»¯ `approve` lĂ m bĂ­ danh Ä‘á»ƒ client cÅ©
            //    khĂ´ng vá»¡ â€” cĂ¹ng cĂ¡ch xá»­ lĂ½ "giá»¯ Ä‘Æ°á»ng dáº«n, Ä‘á»•i ngá»¯ nghÄ©a bĂªn dÆ°á»›i" á»Ÿ #203).
            var act = action.ToLowerInvariant();
            if (act == "reject")
                return Results.BadRequest(new { error = "Nguá»“n khĂ´ng cĂ³ bÆ°á»›c tá»« chá»‘i bá»• nhiá»‡m â€” chá»‰ CHALLENGE â†’ APPOINT.", code = "Mst_SalesMan_Appoint_InvalidAction" });
            var target = act is "appoint" or "approve" ? "APPOINT" : "";
            if (target == "") return Results.BadRequest(new { error = "HĂ nh Ä‘á»™ng khĂ´ng há»£p lá»‡ (appoint).", code = "Mst_SalesMan_Appoint_InvalidAction" });
            if (row.BDHStatus != "CHALLENGE") return Results.BadRequest(new { error = $"NVBH Ä‘ang á»Ÿ '{row.BDHStatus}' â€” chá»‰ bá»• nhiá»‡m khi Ä‘ang CHALLENGE.", code = "Mst_SalesMan_Appoint_InvalidBDHStatus" });
            row.BDHStatus = target; row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = user.Identity?.Name ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.BDHStatus });
        }).RequireAuthorization();


        app.MapPost("/api/dealersalesmen/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.DealerSalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y NVBH.", code = "CommonAppData_MstSalesManNotFound", id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = user.Identity?.Name ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== Äá» nghá»‹ giao HÄ/há»“ sÆ¡ thu há»“i (RedeemInvoiceRequest header-detail â€” port 1:1 FrmNewRDInvoice/FrmMngRDInvoice, 2010.HTC/Sales/Redeem) =====
        // ===== #160 side-effect: DUYá»†T DĂ’NG Äá»€ NGHá» GIAO Há»’ SÆ  XE (RD_ReqInvoiceDtlApprove) =====
        // Nguá»“n: DataWH/Biz.HTC.WH.cs:128014 (csproj 272) â€” `RD_ReqInvoiceDtlApprove_New20181119`.
        // BÆ¯á»C 3B: cÄƒn theo Má»C HĂ€M (laptop 128014 / mĂ¡y 150 128019), vĂ¹ng md5 1e58bf10 KHá»P 2 mĂ¡y.
        // TWIN: Cáº¢ HAI WS Ä‘á»u gá»i `_New20181119` â‡’ khĂ´ng lá»‡ch cho hĂ m nĂ y.
        //   (Ghi nháº­n riĂªng: `_Create` thĂ¬ 64-bit cĂ³ thĂªm `_New20240617`, `_Get/_GetWH` lĂ  `_New20191014`
        //    trong khi 32-bit váº«n `_New20181119` â€” Ná»¢ má»™t vĂ²ng Ä‘á»‘i chiáº¿u riĂªng cho hai hĂ m Ä‘Ă³.)
        //
        // đŸ”´ HĂ m nĂ y ghi Bá»N báº£ng, port cÅ© chá»‰ Ä‘á»•i tráº¡ng thĂ¡i dĂ²ng:
        //   RD_ReqInvoiceDtl â†’ duyá»‡t dĂ²ng; RD_ReqInvoice â†’ chá»‰ Ä‘Ă³ng khi Háº¾T dĂ²ng chÆ°a duyá»‡t;
        //   Pmt_GuaranteeDetail â†’ DateStart = hĂ´m nay; Car_Vin â†’ MortageEndDate + HandOverBankCode.
        app.MapPost("/api/redeeminvoicereqs/{no}/approve-lines", async (string no, ReqInvoiceDtlApproveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.RedeemInvoiceRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqRDInvoiceNo == no);
            if (h is null) return Results.NotFound(new { no });
            // guard nguá»“n: cáº£ Äáº¦U vĂ  DĂ’NG pháº£i Ä‘ang "P" (Pending) má»›i Ä‘Æ°á»£c duyá»‡t.
            if (h.Status != "P") return Results.BadRequest(new { error = $"Äá» nghá»‹ Ä‘ang \"{h.Status}\", chá»‰ duyá»‡t khi \"P\"." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now; var today = now.Date;
            var want = (dto.Vins ?? new()).Select(v => (v ?? "").Trim().ToUpperInvariant()).Where(v => v.Length > 0).ToHashSet();
            var lines = await db.RedeemInvoiceRequestLines.Where(x => x.OrgId == t.OrgId && x.RequestId == h.Id).ToListAsync();
            var target = want.Count == 0 ? lines : lines.Where(l => l.VIN != null && want.Contains(l.VIN)).ToList();
            if (target.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng nĂ o khá»›p Ä‘á»ƒ duyá»‡t." });

            int approved = 0, grtHit = 0, vinHit = 0; var skipped = new List<string>();
            foreach (var l in target)
            {
                if (l.RDReqIvDtlStatus != "P") { skipped.Add($"{l.VIN}: dĂ²ng Ä‘ang \"{l.RDReqIvDtlStatus}\""); continue; }
                l.RDReqIvDtlStatus = "A"; l.ApprovedDate = now; l.ApprovedBy = who;
                l.LogLUDateTime = now; l.LogLUBy = who; approved++;

                var vin = (l.VIN ?? "").Trim().ToUpperInvariant();
                if (vin.Length == 0) continue;

                // đŸ”´ Guard nguá»“n: má»™t VIN chá»‰ Ä‘Æ°á»£c cĂ³ ÄĂNG Má»˜T báº£o lĂ£nh cĂ²n hiá»‡u lá»±c (tráº¡ng thĂ¡i "A" hoáº·c "F"
                //    á»Ÿ Cáº¢ báº£ng Ä‘áº§u láº«n dĂ²ng). Nhiá»u hÆ¡n má»™t â‡’ nguá»“n NĂ‰M Lá»–I (GuaranteeNoNotOnly).
                // #349 Sá»¬A JOIN CHĂ‰O SONG SINH: GuaranteeId cá»§a BankGuaranteeDtls trá» vĂ o BankGuarantees.Id (khĂ´ng pháº£i Guarantees.Id).
                var grtDtls = await (from d in db.BankGuaranteeDtls
                                     join g in db.BankGuarantees on d.GuaranteeId equals g.Id
                                     where d.OrgId == t.OrgId && d.VIN == vin
                                        && (g.Status == "A" || g.Status == "F")
                                        && (d.GuaranteeDetailStatus == "A" || d.GuaranteeDetailStatus == "F")
                                     select new { d, g }).ToListAsync();
                if (grtDtls.Count > 1)
                    return Results.BadRequest(new { error = $"VIN {vin} cĂ³ {grtDtls.Count} báº£o lĂ£nh cĂ²n hiá»‡u lá»±c â€” nguá»“n chá»‰ cho phĂ©p 1.", vin });
                if (grtDtls.Count == 0) { skipped.Add($"{vin}: khĂ´ng cĂ³ báº£o lĂ£nh cĂ²n hiá»‡u lá»±c"); continue; }

                var pair = grtDtls[0];
                pair.d.DateStart = today; pair.d.LogLUDateTime = now; pair.d.LogLUBy = who; grtHit++;

                foreach (var v in await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.VIN == vin).ToListAsync())
                {
                    v.MortageEndDate = today;
                    v.HandOverBankCode = pair.g.BankCodeMonitor;   // ngĂ¢n hĂ ng GIĂM SĂT, khĂ´ng pháº£i BankCode phĂ¡t hĂ nh
                    v.LogLUDateTime = now; v.LogLUBy = who; vinHit++;
                }
            }

            // đŸ”´ Báº£ng Äáº¦U lĂ  giĂ¡ trá»‹ DáºªN XUáº¤T: chá»‰ Ä‘Ă³ng khi KHĂ”NG cĂ²n dĂ²ng nĂ o á»Ÿ "P"
            //    (nguá»“n: `if (dtDB_RD_ReqInvoiceDtlReCheck.Rows.Count <= 0)`). CĂ¹ng motif RedeemRequest (#140).
            var stillPending = lines.Any(l => l.RDReqIvDtlStatus == "P");
            if (!stillPending)
            { h.Status = "A"; h.ApprovedDate = now; h.ApprovedBy = who; h.LogLUDateTime = now; h.LogLUBy = who; }

            await db.SaveChangesAsync();
            return Results.Ok(new { reqNo = no, approvedLines = approved, headerClosed = !stillPending,
                guaranteeUpdated = grtHit, vinUpdated = vinHit, skipped });
        }).RequireAuthorization();


        app.MapGet("/api/redeeminvoicerequests", async (AppDbContext db, ITenantContext t, string? q, string? status) =>
        {
            var qry = db.RedeemInvoiceRequests.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) qry = qry.Where(x => x.Status == status);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.ReqRDInvoiceNo.Contains(q!) || x.DealerCode!.Contains(q!));
            var items = await qry.OrderByDescending(x => x.Id).Take(300).Select(x => new { x.Id, x.ReqRDInvoiceNo, x.CreatedDate, x.DealerCode, x.Note, x.VinCount, x.Status, x.CreatedBy, x.CreatedAt, x.ApprovedDate, x.ApprovedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #1319 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/redeeminvoicerequests/{id}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.RedeemInvoiceRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            var lines = await db.RedeemInvoiceRequestLines.Where(x => x.OrgId == t.OrgId && x.RequestId == id).Select(x => new { x.Id, x.VIN, x.CarId, x.ReqType, x.RDReqIvDtlStatus, x.ApprovedDate, x.ApprovedBy, x.Remark }).ToListAsync();   // #1413 Â§12
            return Results.Ok(new { header = new { h.Id, h.ReqRDInvoiceNo, h.CreatedDate, h.DealerCode, h.Note, h.VinCount, h.Status, h.CreatedBy, h.CreatedAt, h.ApprovedDate, h.ApprovedBy, h.LogLUDateTime, h.LogLUBy }, lines });   // #1319 Â§12
        }).RequireAuthorization();


        app.MapPost("/api/redeeminvoicerequests", async (RedeemInvoiceRequestDto dto, AppDbContext db, ITenantContext t, HttpContext http) =>
        {
            var lines = dto.Lines ?? new List<RedeemInvoiceRequestLineDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Äá» nghá»‹ chÆ°a cĂ³ dĂ²ng VIN." });
            if (lines.Any(l => string.IsNullOrWhiteSpace((l.VIN ?? "").Trim()))) return Results.BadRequest(new { error = "CĂ³ dĂ²ng chÆ°a nháº­p sá»‘ VIN." });
            var dup = lines.GroupBy(l => (l.VIN ?? "").Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"VIN '{dup.Key}' bá»‹ trĂ¹ng trong Ä‘á» nghá»‹." });
            if (lines.Any(l => (l.ReqType ?? "DEALER").Trim().ToUpperInvariant() is not ("DEALER" or "BANKBL" or "BANKLC"))) return Results.BadRequest(new { error = "Loáº¡i ÄN giao pháº£i lĂ  DEALER, BANKBL hoáº·c BANKLC." });
            var who = http.User.Identity?.Name ?? http.User.FindFirst("email")?.Value ?? "system";

            // ===== #161 guard báº£n 2024 â€” `RD_ReqInvoiceCreate_New20240617` (Biz.HTC.WH.cs:127483, csproj 272) =====
            // đŸ”´ TWIN: báº£n nĂ y CHá»ˆ cĂ³ á»Ÿ WS 64-bit; WS 32-bit váº«n gá»i `_New20181119`. BÆ¯á»C 3B: cÄƒn theo Má»C HĂ€M
            //    (laptop 127483 / mĂ¡y 150 127488), vĂ¹ng md5 89adb51c KHá»P 2 mĂ¡y.
            // Báº£n 2024 THĂM 5 guard mĂ  báº£n 2018 khĂ´ng cĂ³ (vĂ  bá» 3 guard cÅ©):
            //   InvalidRedeemDate Â· InvalidMortageEndDate Â· InvalidTypeCRR Â· InvalidTypeRDReqIv Â· NotExistPmt_GuaranteeDetail
            foreach (var l in lines)
            {
                var vin = (l.VIN ?? "").Trim().ToUpperInvariant();
                var reqType = (l.ReqType ?? "DEALER").Trim().ToUpperInvariant();

                var car = await db.CarVinMasters.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.VIN == vin);
                if (car is not null)
                {
                    // (1) xe PHáº¢I Ä‘Ă£ cĂ³ ngĂ y giáº£i cháº¥p
                    if (car.RedeemDate is null)
                        return Results.BadRequest(new { error = $"VIN {vin}: chÆ°a cĂ³ ngĂ y giáº£i cháº¥p (RedeemDate).", vin });
                    // (2) xe PHáº¢I CHÆ¯A káº¿t thĂºc tháº¿ cháº¥p â€” nguá»“n cháº·n khi MortageEndDate ÄĂƒ cĂ³ giĂ¡ trá»‹
                    if (car.MortageEndDate is not null)
                        return Results.BadRequest(new { error = $"VIN {vin}: Ä‘Ă£ cĂ³ ngĂ y káº¿t thĂºc tháº¿ cháº¥p (MortageEndDate) â€” khĂ´ng táº¡o Ä‘á» nghá»‹ Ä‘Æ°á»£c.", vin });
                }

                // (3) loáº¡i yĂªu cáº§u há»“ sÆ¡ xe chá»‰ Ä‘Æ°á»£c NORMAL hoáº·c DEALER
                var docCar = await db.CarDocRequestCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CarId == l.CarId);
                if (docCar?.CarDocReqTypeCRR is { } typeCrr && typeCrr.Length > 0)
                {
                    if (typeCrr is not ("NORMAL" or "DEALER"))
                        return Results.BadRequest(new { error = $"VIN {vin}: TypeCRR = \"{typeCrr}\", nguá»“n chá»‰ cháº¥p nháº­n NORMAL hoáº·c DEALER.", vin });
                    // (4) ĂNH Xáº  Báº®T BUá»˜C: TypeCRR = DEALER â‡’ loáº¡i Ä‘á» nghá»‹ pháº£i lĂ  DEALER
                    if (typeCrr == "DEALER" && reqType != "DEALER")
                        return Results.BadRequest(new { error = $"VIN {vin}: há»“ sÆ¡ loáº¡i DEALER thĂ¬ loáº¡i Ä‘á» nghá»‹ pháº£i lĂ  DEALER (Ä‘ang \"{reqType}\").", vin });
                }

                // (5) pháº£i cĂ³ ÄĂNG Má»˜T báº£o lĂ£nh, vĂ  loáº¡i báº£o lĂ£nh QUYáº¾T Äá»NH loáº¡i Ä‘á» nghá»‹:
                //     GuaranteeType "BL" â‡’ BANKBL;  "LCTC" hoáº·c "LCUP" â‡’ BANKLC.
                // #349 Sá»¬A JOIN CHĂ‰O SONG SINH (xem trĂªn) â€” loáº¡i báº£o lĂ£nh á»Ÿ báº£n chuáº©n lĂ  `GuaranteeType` (BL/LCTC/LCUP/EPLC).
                var grts = await (from d in db.BankGuaranteeDtls
                                  join g in db.BankGuarantees on d.GuaranteeId equals g.Id
                                  where d.OrgId == t.OrgId && d.VIN == vin
                                  select g).AsNoTracking().ToListAsync();
                if (grts.Count == 0)
                    return Results.BadRequest(new { error = $"VIN {vin}: khĂ´ng tĂ¬m tháº¥y báº£o lĂ£nh (Pmt_GuaranteeDetail).", vin });
                if (grts.Count > 1)
                    return Results.BadRequest(new { error = $"VIN {vin}: cĂ³ {grts.Count} báº£o lĂ£nh â€” nguá»“n chá»‰ cho phĂ©p 1.", vin });
                var grtType = (grts[0].GuaranteeType ?? "").Trim().ToUpperInvariant();
                if (grtType == "BL" && reqType != "BANKBL")
                    return Results.BadRequest(new { error = $"VIN {vin}: báº£o lĂ£nh loáº¡i BL thĂ¬ loáº¡i Ä‘á» nghá»‹ pháº£i lĂ  BANKBL (Ä‘ang \"{reqType}\").", vin });
                if ((grtType == "LCTC" || grtType == "LCUP") && reqType != "BANKLC")
                    return Results.BadRequest(new { error = $"VIN {vin}: báº£o lĂ£nh loáº¡i {grtType} thĂ¬ loáº¡i Ä‘á» nghá»‹ pháº£i lĂ  BANKLC (Ä‘ang \"{reqType}\").", vin });
            }

            var h = new RedeemInvoiceRequest
            {
                OrgId = t.OrgId,
                ReqRDInvoiceNo = string.IsNullOrWhiteSpace((dto.ReqRDInvoiceNo ?? "").Trim()) ? "RDI" + DateTime.Now.ToString("yyMMddHHmmss") : dto.ReqRDInvoiceNo!.Trim(),
                CreatedDate = dto.CreatedDate ?? DateTime.Now,
                DealerCode = dto.DealerCode, Note = dto.Note, VinCount = lines.Count,
                // đŸ”´ #161 Sá»¬A BUG CĂ‚M (cĂ¹ng loáº¡i Ä‘Ă£ vĂ¡ á»Ÿ #140 cho RedeemRequest â€” báº£ng anh em VáºªN CĂ’N):
                //    chá»— nĂ y ghi Status = "Created" trong khi endpoint duyá»‡t Ä‘Ă²i Status == "P"
                //    â‡’ má»i Ä‘á» nghá»‹ vá»«a táº¡o KHĂ”NG BAO GIá»œ duyá»‡t Ä‘Æ°á»£c. MĂ£ nguá»“n dĂ¹ng "P" (TConst.Stage.Pending).
                Status = "P", CreatedBy = who, CreatedAt = DateTime.Now
            };
            db.RedeemInvoiceRequests.Add(h);
            await db.SaveChangesAsync();
            foreach (var l in lines)
                db.RedeemInvoiceRequestLines.Add(new RedeemInvoiceRequestLine { OrgId = t.OrgId, RequestId = h.Id, VIN = (l.VIN ?? "").Trim(), CarId = l.CarId, ReqType = (l.ReqType ?? "DEALER").Trim().ToUpperInvariant(),
                    RDReqIvDtlStatus = "P", LogLUDateTime = DateTime.Now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.ReqRDInvoiceNo, h.VinCount, h.Status });
        }).RequireAuthorization();


        app.MapPost("/api/redeeminvoicerequests/{id}/{action}", async (long id, string action, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.RedeemInvoiceRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            var target = action.ToLowerInvariant() switch { "approve" => "A", "reject" => "R", _ => "" };
            if (target == "") return Results.BadRequest(new { error = "HĂ nh Ä‘á»™ng khĂ´ng há»£p lá»‡ (approve/reject)." });
            if (h.Status != "P") return Results.BadRequest(new { error = $"Äá» nghá»‹ Ä‘ang '{h.Status}', chá»‰ xá»­ lĂ½ khi 'P' (chá» duyá»‡t)." });
            // â ï¸ Lá»‘i táº¯t cá»§a báº£n port: nguá»“n duyá»‡t Tá»ªNG DĂ’NG rá»“i suy ra header â€” xem /api/reqinvoices/{no}/approve-vin.
            h.Status = target; h.ApprovedDate = DateTime.Now;
            var allLines = await db.RedeemInvoiceRequestLines.Where(x => x.OrgId == t.OrgId && x.RequestId == h.Id).ToListAsync();
            foreach (var ln in allLines) { ln.RDReqIvDtlStatus = target; ln.ApprovedDate = DateTime.Now; }
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.Status });
        }).RequireAuthorization();


        // ===== Äá» nghá»‹ thu há»“i há»“ sÆ¡ xe (RedeemRequest header-detail â€” port 1:1 FrmNewRedeem/FrmMngRedeem, 2010.HTC/Sales/Redeem) =====
        // ===== đŸ”´ #5870 `FrmQuanLyGiaiChap` gá»i CĂ™NG `RD_ReqRedeem_Get` (`SalesService.cs:19599` â€” cĂ¹ng báº£ng
        //    `TblRD_ReqRedeem`/`TblRD_ReqRedeemDtl` Ä‘Ă£ port á»Ÿ #140) nhÆ°ng khá»›p SoDeNghi qua `GenEqualCondition2`
        //    (CHĂNH XĂC, khĂ´ng pháº£i LIKE) vĂ  cĂ²n thĂªm 2 cáº·p khoáº£ng ngĂ y + lá»c VIN mĂ  route cÅ© chÆ°a cĂ³:
        //    `dateCreatFrom/To` (CreatedDateTime header), `dateFrom/To` (DMReqDate â€” ngĂ y Ä‘á» nghá»‹, á»Ÿ DĂ’NG chi
        //    tiáº¿t, KHĂC CreatedDate), `vin` (khá»›p chĂ­nh xĂ¡c trĂªn RD_ReqRedeemDtl.VIN). DĂ¹ng `q` (LIKE, dĂ­nh cáº£
        //    DealerCode) cho `SoDeNghi` sáº½ sai ngá»¯ nghÄ©a â€” thĂªm tham sá»‘ `no` riĂªng, khá»›p chĂ­nh xĂ¡c.
        app.MapGet("/api/redeemrequests", async (AppDbContext db, ITenantContext t, string? q, string? status,
            string? no, DateTime? dateCreatFrom, DateTime? dateCreatTo, DateTime? dateFrom, DateTime? dateTo, string? vin) =>
        {
            var qry = db.RedeemRequests.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) qry = qry.Where(x => x.Status == status);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.ReqRedeemNo.Contains(q!) || x.DealerCode!.Contains(q!));
            if (!string.IsNullOrWhiteSpace(no)) qry = qry.Where(x => x.ReqRedeemNo == no);   // #5870: nguá»“n khá»›p CHĂNH XĂC
            if (dateCreatFrom is not null) qry = qry.Where(x => x.CreatedDate >= dateCreatFrom);
            if (dateCreatTo is not null) qry = qry.Where(x => x.CreatedDate <= dateCreatTo);
            if (dateFrom is not null || dateTo is not null || !string.IsNullOrWhiteSpace(vin))
            {
                var lineQ = db.RedeemRequestLines.Where(l => l.OrgId == t.OrgId);
                if (dateFrom is not null) lineQ = lineQ.Where(l => l.DMReqDate >= dateFrom);
                if (dateTo is not null) lineQ = lineQ.Where(l => l.DMReqDate <= dateTo);
                if (!string.IsNullOrWhiteSpace(vin)) lineQ = lineQ.Where(l => l.VIN == vin);   // nguá»“n khá»›p CHĂNH XĂC
                var matchedIds = lineQ.Select(l => l.RequestId).Distinct();
                qry = qry.Where(x => matchedIds.Contains(x.Id));
            }
            var items = await qry.OrderByDescending(x => x.Id).Take(300).Select(x => new { x.Id, x.ReqRedeemNo, x.CreatedDate, x.DealerCode, x.VinCount, x.Status, x.CreatedBy, x.CreatedAt, x.ApprovedDate, x.ApprovedBy,
                x.Remark, x.LogLUDateTime, x.LogLUBy, x.Note }).ToListAsync();   // #140 parity RD_ReqRedeem + #1266 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/redeemrequests/{id}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.RedeemRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            var lines = await db.RedeemRequestLines.Where(x => x.OrgId == t.OrgId && x.RequestId == id).Select(x => new { x.Id, x.VIN, x.CarId, x.RedeemType,
                // #140 parity RD_ReqRedeemDtl â€” trÆ°á»›c Ä‘Ă¢y GET chá»‰ tráº£ 3 cá»™t dĂ¹ entity Ä‘Ă£ cĂ³ Ä‘á»§.
                x.DMReqDtlStatus, x.DMReqDate, x.DealerCode, x.MortageBankCode, x.DRListCode, x.ReqRMNo,
                x.ApprovedDate, x.ApprovedBy, x.Remark, x.CDRLCreatedDate, x.MMSDocReqIdx, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { header = new { h.Id, h.ReqRedeemNo, h.CreatedDate, h.DealerCode, h.Note, h.VinCount, h.Status, h.CreatedBy, h.CreatedAt, h.ApprovedDate, h.ApprovedBy,
                h.Remark, h.LogLUDateTime, h.LogLUBy }, lines });
        }).RequireAuthorization();


        app.MapPost("/api/redeemrequests", async (RedeemRequestDto dto, AppDbContext db, ITenantContext t, HttpContext http) =>
        {
            var lines = dto.Lines ?? new List<RedeemRequestLineDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Äá» nghá»‹ chÆ°a cĂ³ dĂ²ng VIN." });
            if (lines.Any(l => string.IsNullOrWhiteSpace((l.VIN ?? "").Trim()))) return Results.BadRequest(new { error = "CĂ³ dĂ²ng chÆ°a nháº­p sá»‘ VIN." });
            var dup = lines.GroupBy(l => (l.VIN ?? "").Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"VIN '{dup.Key}' bá»‹ trĂ¹ng trong Ä‘á» nghá»‹." });
            if (lines.Any(l => (l.RedeemType ?? "DIRECT").Trim().ToUpperInvariant() is not ("DIRECT" or "GUARANTEE"))) return Results.BadRequest(new { error = "Loáº¡i thu há»“i pháº£i lĂ  DIRECT hoáº·c GUARANTEE." });
            var who = http.User.Identity?.Name ?? http.User.FindFirst("email")?.Value ?? "system";
            var h = new RedeemRequest
            {
                OrgId = t.OrgId,
                ReqRedeemNo = string.IsNullOrWhiteSpace((dto.ReqRedeemNo ?? "").Trim()) ? "RD" + DateTime.Now.ToString("yyMMddHHmmss") : dto.ReqRedeemNo!.Trim(),
                CreatedDate = dto.CreatedDate ?? DateTime.Now,
                DealerCode = dto.DealerCode, Note = dto.Note, VinCount = lines.Count,
                // đŸ”´ #140 Sá»¬A BUG CĂ‚M: chá»— nĂ y trÆ°á»›c ghi Status = "Created", trong khi endpoint duyá»‡t
                //    (POST /api/redeemrequests/{id}/{action}) Ä‘Ă²i Status == "P" â‡’ Ä‘á» nghá»‹ vá»«a táº¡o
                //    KHĂ”NG BAO GIá»œ duyá»‡t Ä‘Æ°á»£c. MĂ£ nguá»“n dĂ¹ng "P" (`TConst.Stage.Pending`).
                Status = "P", CreatedBy = who, CreatedAt = DateTime.Now,
                Remark = dto.Remark, LogLUDateTime = DateTime.Now, LogLUBy = who
            };
            db.RedeemRequests.Add(h);
            await db.SaveChangesAsync();
            foreach (var l in lines)
                db.RedeemRequestLines.Add(new RedeemRequestLine { OrgId = t.OrgId, RequestId = h.Id, VIN = (l.VIN ?? "").Trim(), CarId = l.CarId, RedeemType = (l.RedeemType ?? "DIRECT").Trim().ToUpperInvariant(),
                    // #140 parity RD_ReqRedeemDtl.
                    DMReqDate = l.DMReqDate ?? h.CreatedDate, DealerCode = l.DealerCode ?? dto.DealerCode,
                    DRListCode = l.DRListCode, MortageBankCode = l.MortageBankCode, ReqRMNo = l.ReqRMNo,
                    Remark = l.Remark, DMReqDtlStatus = "P", CDRLCreatedDate = l.CDRLCreatedDate, MMSDocReqIdx = l.MMSDocReqIdx, LogLUDateTime = DateTime.Now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.ReqRedeemNo, h.VinCount, h.Status });
        }).RequireAuthorization();


        app.MapPost("/api/redeemrequests/{id}/{action}", async (long id, string action, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.RedeemRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            var target = action.ToLowerInvariant() switch { "approve" => "A", "reject" => "R", _ => "" };
            if (target == "") return Results.BadRequest(new { error = "HĂ nh Ä‘á»™ng khĂ´ng há»£p lá»‡ (approve/reject)." });
            if (h.Status != "P") return Results.BadRequest(new { error = $"Äá» nghá»‹ Ä‘ang '{h.Status}', chá»‰ xá»­ lĂ½ khi 'P' (chá» duyá»‡t)." });
            // â ï¸ Duyá»‡t cáº£ Ä‘á» nghá»‹ lĂ  lá»‘i táº¯t cá»§a báº£n port. Nguá»“n duyá»‡t Tá»ªNG DĂ’NG rá»“i má»›i suy ra header
            // â€” xem POST /api/reqredeems/{no}/approve-vin. á» Ä‘Ă¢y Ä‘á»“ng bá»™ luĂ´n tráº¡ng thĂ¡i má»i dĂ²ng cho nháº¥t quĂ¡n.
            h.Status = target;
            h.ApprovedDate = DateTime.Now;
            var allLines = await db.RedeemRequestLines.Where(x => x.OrgId == t.OrgId && x.RequestId == h.Id).ToListAsync();
            var stampAt = DateTime.Now;
            foreach (var ln in allLines)
            {
                ln.DMReqDtlStatus = target;
                ln.ApprovedDate = stampAt;
                if (target == "A") ln.MortageBankCode = "HTC.HO";
            }

            // ===== đŸ”´ #352 DUYá»†T GIáº¢I CHáº¤P PHáº¢I ÄĂ“NG LUĂ”N DĂ’NG THáº¾ CHáº¤P =====
            // Nguá»“n `RD_ReqRedeemDtl_Approve_New20230306` (`BizHTC.GiaiChap.cs:2810`, md5 giá»‘ng há»‡t 2 mĂ¡y)
            //   cáº­p nháº­t `RM_ReqMortgageDtl` báº±ng **má»™t cá»¥m 5 trÆ°á»ng** trong cĂ¹ng thao tĂ¡c duyá»‡t:
            //     `t.ReqDMNo = f.ReqDMNo` Â· `t.RMDtlStatus = f.RMDtlStatus`
            //     `t.FinishDate = f.**ApprovedDate**` Â· `t.FinishBy = f.**ApprovedBy**` Â· LogLU*
            // đŸ”´ ĂNH Xáº  Äá»”I TĂN QUA Báº¢NG: má»‘c `ApprovedDate`/`ApprovedBy` cá»§a phiáº¿u **giáº£i cháº¥p** trá»Ÿ thĂ nh
            //   `FinishDate`/`FinishBy` cá»§a dĂ²ng **tháº¿ cháº¥p** â€” "duyá»‡t giáº£i cháº¥p" chĂ­nh lĂ  "káº¿t thĂºc tháº¿ cháº¥p".
            //   CĂ¹ng tĂªn trÆ°á»ng mĂ  khĂ¡c nghÄ©a hai bĂªn; chĂ©p tháº³ng tĂªn sang lĂ  sai.
            // đŸ”´ `ReqDMNo` trĂªn dĂ²ng tháº¿ cháº¥p lĂ  **CON TRá»** sang phiáº¿u giáº£i cháº¥p (#140 Ä‘Ă£ ghi: táº¡o thĂ¬ Ä‘á»ƒ
            //   trá»‘ng, chá»‰ Ä‘iá»n khi cĂ³ Ä‘á» nghá»‹ giáº£i cháº¥p). Thiáº¿u nĂ³ thĂ¬ **khĂ´ng láº§n ngÆ°á»£c Ä‘Æ°á»£c** xe nĂ y
            //   Ä‘Æ°á»£c giáº£i cháº¥p báº±ng phiáº¿u nĂ o â€” cĂ¹ng mĂ´-tĂ­p cáº·p Old/Curr á»Ÿ #348.
            // â ï¸ CHá»ˆ lĂ m á»Ÿ nhĂ¡nh DUYá»†T: nguá»“n Ä‘áº·t cá»¥m nĂ y trong hĂ m `_Approve`, tá»« chá»‘i thĂ¬ khĂ´ng Ä‘á»¥ng.
            var mortgageClosed = 0;
            if (target == "A")
            {
                var vins = allLines.Select(x => x.VIN).Where(v => v != null).ToList();
                var rmLines = await db.ReqMortgageCars
                    .Where(x => x.OrgId == t.OrgId && x.VIN != null && vins.Contains(x.VIN)).ToListAsync();
                foreach (var rm in rmLines)
                {
                    rm.ReqDMNo = h.ReqRedeemNo;      // con trá» sang phiáº¿u giáº£i cháº¥p
                    rm.RMDtlStatus = "F";            // #Round112: TConst.Stage.Finished ("F") theo BizHTC.GiaiChap.cs:3032-3160 & RD_ReqRedeemDtl_ApproveX
                    rm.MortageBankCode = "HTC.HO";
                    rm.RedeemDate = stampAt.Date;
                    rm.FinishDate = stampAt;         // = ApprovedDate cá»§a phiáº¿u giáº£i cháº¥p
                    rm.FinishBy = h.ApprovedBy;      // = ApprovedBy cá»§a phiáº¿u giáº£i cháº¥p
                    rm.LogLUDateTime = stampAt; rm.LogLUBy = h.ApprovedBy;
                    mortgageClosed++;
                }
                var carRows = await db.BankCarMortages.Where(x => x.OrgId == t.OrgId && x.VIN != null && vins.Contains(x.VIN)).ToListAsync();
                foreach (var cr in carRows) cr.MortageBankCode = "HTC.HO";
                var vinMasters = await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && x.VIN != null && vins.Contains(x.VIN)).ToListAsync();
                foreach (var cv in vinMasters) { cv.MortageBankCode = "HTC.HO"; cv.RedeemDate = stampAt.Date; cv.MortageStartDate = null; }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                h.Id, h.Status,
                // #352: sá»‘ dĂ²ng THáº¾ CHáº¤P Ä‘Æ°á»£c Ä‘Ă³ng theo â€” pháº£i khá»›p sá»‘ VIN cá»§a phiáº¿u giáº£i cháº¥p.
                mortgageClosed,
                mortgageNote = target == "A" && mortgageClosed == 0
                    ? "KhĂ´ng tĂ¬m tháº¥y dĂ²ng tháº¿ cháº¥p nĂ o khá»›p VIN â€” kiá»ƒm tra láº¡i: giáº£i cháº¥p láº½ ra pháº£i Ä‘Ă³ng má»™t dĂ²ng tháº¿ cháº¥p."
                    : null,
            });
        }).RequireAuthorization();


        // ===== KhĂ³a Ä‘Ă o táº¡o NVBH + tham gia (TrainingCourse/TrainingParticipant â€” port 1:1 FrmMst_TrainingCreate/Mng + FrmMst_TrainingDtlCreate/Mng, 2010.HTC/Admin) =====
        app.MapGet("/api/trainingcourses", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.TrainingCourses.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.TrainingUserCode.Contains(q!) || x.TrainingName!.Contains(q!) || x.TrainerName!.Contains(q!));
            var items = await qry.OrderBy(x => x.TrainingUserCode).Take(500).Select(x => new { x.Id, x.TrainingUserCode, x.TrainingName, x.Department, x.DealerCode, x.TrainerCode, x.TrainerName, x.Description, x.FlagActive, x.UpdatedAt }).ToListAsync();   // #1273 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/trainingcourses", async (TrainingCourseDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.TrainingUserCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ khĂ³a Ä‘Ă o táº¡o." });
            if (string.IsNullOrWhiteSpace((dto.TrainingName ?? "").Trim())) return Results.BadRequest(new { error = "ChÆ°a nháº­p tĂªn khĂ³a Ä‘Ă o táº¡o." });
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½." });
            if (string.IsNullOrWhiteSpace(dto.TrainerCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n loáº¡i giáº£ng viĂªn." });
            // Guard: giáº£ng viĂªn ná»™i bá»™ báº¯t buá»™c nháº­p tĂªn (FrmMst_TrainingCreate line 73-79)
            if (dto.TrainerCode.Trim() == "NOIBO" && string.IsNullOrWhiteSpace(dto.TrainerName))
                return Results.BadRequest(new { error = "Giáº£ng viĂªn ná»™i bá»™: báº¯t buá»™c nháº­p tĂªn giáº£ng viĂªn." });
            var row = await db.TrainingCourses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TrainingUserCode == code);
            if (row is null) { row = new TrainingCourse { OrgId = t.OrgId, TrainingUserCode = code }; db.TrainingCourses.Add(row); }
            row.TrainingName = dto.TrainingName; row.Department = dto.Department; row.DealerCode = dto.DealerCode; row.TrainerCode = dto.TrainerCode; row.TrainerName = dto.TrainerName; row.Description = dto.Description; row.UpdatedAt = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.TrainingUserCode, row.TrainingName, row.FlagActive });
        }).RequireAuthorization();


        app.MapPost("/api/trainingcourses/{id}/toggle", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.TrainingCourses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== #5852 NHáº¬P HĂ€NG LOáº T KHOĂ ÄĂ€O Táº O Tá»ª EXCEL â€” `FrmMst_TrainingMng.btnApplyNew_Click` =====
        // Trace: menu sá»‘ng `FrmMain.cs:2626` â†’ `dlService.Mst_Training_CreateMulti(dtblTmp)` â†’ biz
        // `Mst_Training_CreateMulti_New20210415` (`Biz.HTC.WH.cs:192505`, LIVE). Guard má»—i dĂ²ng: `DealerCode`
        // pháº£i tá»“n táº¡i+Active (`myCommon_CheckDealer`); `TrainingUserCode` KHĂ”NG Ä‘Æ°á»£c trĂ¹ng báº£n ghi Ä‘ang cĂ³
        // (`Mst_Training_Create_ExistTrainingUserCode`) â€” kiá»ƒm riĂªng, khĂ¡c háº³n mĂ£ ná»™i bá»™ tá»± sinh qua Sequence
        // mĂ  Mini KHĂ”NG mĂ´ hĂ¬nh hoĂ¡ (entity `TrainingCourse` chá»‰ cĂ³ `TrainingUserCode`, khĂ´ng cĂ³ cá»™t mĂ£ ná»™i bá»™
        // riĂªng â€” Ä‘Ă£ xĂ¡c nháº­n Ä‘Ăºng vá»›i route táº¡o-Ä‘Æ¡n `/api/trainingcourses` Ä‘Ă£ port trÆ°á»›c, cĂ¹ng khoĂ¡).
        app.MapPost("/api/trainingcourses/create-multi", async (
            List<TrainingCourseDto> rows, AppDbContext db, ITenantContext t) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Mst_Training_CreateMulti_TableBlank" });
            var plan = new List<TrainingCourse>();
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                var code = (r.TrainingUserCode ?? "").Trim();
                if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ khĂ³a Ä‘Ă o táº¡o.", row = i });
                var dealer = (r.DealerCode ?? "").Trim();
                var dealerOk = await db.Dealers.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.FlagActive == "1");
                if (!dealerOk) return Results.BadRequest(new { error = "Mst_Dealer_CheckDB_NotExistOrInactive", row = i, dealerCode = dealer });
                var dup = await db.TrainingCourses.AnyAsync(x => x.OrgId == t.OrgId && x.TrainingUserCode == code)
                        || plan.Any(p => p.TrainingUserCode == code);
                if (dup) return Results.BadRequest(new { error = "Mst_Training_Create_ExistTrainingUserCode", row = i, trainingUserCode = code });
                plan.Add(new TrainingCourse
                {
                    OrgId = t.OrgId, TrainingUserCode = code, TrainingName = r.TrainingName, Department = r.Department,
                    DealerCode = dealer, TrainerCode = r.TrainerCode, TrainerName = r.TrainerName, Description = r.Description,
                    FlagActive = r.FlagActive == "0" ? "0" : "1", UpdatedAt = DateTime.Now,
                });
            }
            db.TrainingCourses.AddRange(plan);
            await db.SaveChangesAsync();
            return Results.Ok(new { created = plan.Count, trainingUserCodes = plan.Select(p => p.TrainingUserCode) });
        }).RequireAuthorization();


        // ===== #5852 XOĂ THEO MĂƒ â€” `FrmMst_TrainingMng.btnDelDb_Click` =====
        // Trace: `dlService.Mst_Training_Delete(strTrainingCode)` â†’ biz `Mst_Training_Delete_New20210415`
        // (`Biz.HTC.WH.cs:193616`, LIVE) â€” guard `Mst_Training_CheckDB(..., Flag.Active)`: CHá»ˆ xoĂ¡ Ä‘Æ°á»£c khoĂ¡
        // ÄANG HOáº T Äá»˜NG (cĂ¹ng khuĂ´n `_Delete` cá»§a `Mst_TrainingDtl`/`Mst_SalesManCertificate` â€” há» hĂ m nháº¥t
        // quĂ¡n). đŸ”´ Nguá»“n KHĂ”NG kiá»ƒm cĂ²n `Mst_TrainingDtl` (ngÆ°á»i tham gia) tham chiáº¿u tá»›i khoĂ¡ hay khĂ´ng trÆ°á»›c
        // khi xoĂ¡ â‡’ xoĂ¡ Ä‘Æ°á»£c cáº£ khoĂ¡ ÄANG CĂ“ ngÆ°á»i tham gia, Ä‘á»ƒ láº¡i báº£n ghi tham gia Má»’ CĂ”I â€” khĂ´ng bá»‹a guard
        // tham chiáº¿u giĂºp nguá»“n (giá»‘ng #182's "xoĂ¡ khĂ´ng guard" nhÆ°ng á»Ÿ Ä‘Ă¢y xĂ¡c nháº­n Ä‘Ăºng 1:1, khĂ´ng pháº£i thiáº¿u
        // sĂ³t do port).
        app.MapPost("/api/trainingcourses/delete-by-code", async (string trainingUserCode, AppDbContext db, ITenantContext t) =>
        {
            var code = (trainingUserCode ?? "").Trim();
            var row = await db.TrainingCourses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TrainingUserCode == code);
            if (row is null || row.FlagActive != "1")
                return Results.BadRequest(new { error = "Mst_Training_CheckDB_NotExistOrInactive", trainingUserCode = code });
            db.TrainingCourses.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code, orphanWarningNote = "Nguon KHONG kiem con Mst_TrainingDtl tham chieu - cac ban ghi tham gia cu co the mo coi CourseId, giong dung nguon (#5852)." });
        }).RequireAuthorization();


        app.MapGet("/api/trainingcourses/{id}/participants", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var course = await db.TrainingCourses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (course is null) return Results.NotFound(new { id });
            var items = await db.TrainingParticipants.Where(x => x.OrgId == t.OrgId && x.CourseId == id).OrderBy(x => x.OrganizeDate).Select(x => new { x.Id, x.TrainingDtlCode, x.SMHyundaiCode, x.SMName, x.OrganizeDate, x.FormalityTraining, x.Place, x.ResultIn, x.ResultOut, x.FlagActive, x.UpdatedAt }).ToListAsync();
            return Results.Ok(new { course = new { course.Id, course.TrainingUserCode, course.TrainingName }, count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/trainingcourses/{id}/participants", async (long id, TrainingParticipantDto dto, AppDbContext db, ITenantContext t) =>
        {
            // #3401 â€” trace Mst_TrainingDtl_CreateMulti_New20210415 (Biz.HTC.WH.cs, LIVE qua WS Mst_TrainingDtl_CreateMulti)
            var course = await db.TrainingCourses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (course is null) return Results.NotFound(new { id });
            if (course.FlagActive != "1") return Results.BadRequest(new { error = "KhĂ³a Ä‘Ă o táº¡o Ä‘Ă£ ngá»«ng hoáº¡t Ä‘á»™ng." });   // Mst_Training_CheckDB(Yes, Active)
            var sm = (dto.SMHyundaiCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(sm)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ NVBH." });
            if (dto.OrganizeDate is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p ngĂ y tá»• chá»©c." });
            if (string.IsNullOrWhiteSpace(dto.Place)) return Results.BadRequest(new { error = "ChÆ°a nháº­p Ä‘á»‹a Ä‘iá»ƒm." });   // Mst_TrainingDtl_CreateMulti_InvalidPlace
            var salesMan = await db.SalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesManCode == sm);
            if (salesMan is null) return Results.BadRequest(new { error = $"MĂ£ NVBH {sm} khĂ´ng tá»“n táº¡i." });   // Mst_SalesMan_CheckDB(Yes, Active)
            if (salesMan.Status != "1") return Results.BadRequest(new { error = $"NVBH {sm} Ä‘Ă£ ngá»«ng hoáº¡t Ä‘á»™ng." });
            // Nguá»“n check trĂ¹ng TOĂ€N Há»† THá»NG theo (SMHyundaiCode, OrganizeDate) â€” KHĂ”NG giá»›i háº¡n theo khĂ³a hiá»‡n táº¡i
            // (1 NVBH khĂ´ng thá»ƒ há»c báº¥t ká»³ khĂ³a nĂ o khĂ¡c trong cĂ¹ng 1 ngĂ y, khĂ´ng riĂªng khĂ³a nĂ y).
            var dup = await db.TrainingParticipants.Where(x => x.OrgId == t.OrgId && x.SMHyundaiCode == sm && x.OrganizeDate == dto.OrganizeDate).Select(x => new { x.CourseId }).FirstOrDefaultAsync();
            if (dup is not null)
            {
                var dupCourse = await db.TrainingCourses.Where(c => c.OrgId == t.OrgId && c.Id == dup.CourseId).Select(c => c.TrainingName).FirstOrDefaultAsync();
                return Results.BadRequest(new { error = $"NVBH {sm} Ä‘Ă£ tham gia khĂ³a \"{dupCourse}\" vĂ o ngĂ y Ä‘Ă³." });
            }
            var p = new TrainingParticipant
            {
                OrgId = t.OrgId, CourseId = id,
                // MĂ£ báº£n ghi tham gia (TRAININGDTLCODE) â€” Ä‘á»‹nh danh tháº­t cá»§a nguá»“n, sinh khi client khĂ´ng truyá»n.
                // Nguá»“n xin mĂ£ tá»« SequenceGetForDMS(TrainingDtlCode); Mini khĂ´ng cĂ³ sequence server tÆ°Æ¡ng Ä‘Æ°Æ¡ng nĂªn sinh theo timestamp (chá»§ Ä‘Ă­ch Ä‘Æ¡n giáº£n hoĂ¡, váº«n duy nháº¥t).
                TrainingDtlCode = string.IsNullOrWhiteSpace(dto.TrainingDtlCode) ? "TDT" + DateTime.Now.ToString("yyMMddHHmmssfff") : dto.TrainingDtlCode.Trim(),
                SMHyundaiCode = sm, SMName = dto.SMName ?? salesMan.SalesManName, OrganizeDate = dto.OrganizeDate,
                FormalityTraining = dto.FormalityTraining, Place = dto.Place,
                ResultIn = dto.ResultIn, ResultOut = dto.ResultOut,
                FlagActive = dto.FlagActive == "0" ? "0" : "1",
                UpdatedAt = DateTime.Now
            };
            db.TrainingParticipants.Add(p);
            await db.SaveChangesAsync();
            return Results.Ok(new { p.Id, p.SMHyundaiCode, p.OrganizeDate });
        }).RequireAuthorization();


        app.MapPut("/api/trainingcourses/{id}/participants/{pid}", async (long id, long pid, TrainingParticipantDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            // #3401 â€” port Mst_TrainingDtl_Update_New20210415: chá»‰ cáº­p nháº­t SMCode/FormalityTraining/OrganizeDate/Place/ResultIn/ResultOut (KHĂ”NG cáº­p nháº­t TrainingCode dĂ¹ váº«n validate course tá»“n táº¡i+active).
            var p = await db.TrainingParticipants.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CourseId == id && x.Id == pid);
            if (p is null) return Results.NotFound(new { pid });
            var course = await db.TrainingCourses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (course is null || course.FlagActive != "1") return Results.BadRequest(new { error = "KhĂ³a Ä‘Ă o táº¡o khĂ´ng há»£p lá»‡ hoáº·c Ä‘Ă£ ngá»«ng hoáº¡t Ä‘á»™ng." });
            var sm = (dto.SMHyundaiCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(sm)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ NVBH." });
            var salesMan = await db.SalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesManCode == sm);
            if (salesMan is null) return Results.BadRequest(new { error = $"MĂ£ NVBH {sm} khĂ´ng tá»“n táº¡i." });
            if (salesMan.Status != "1") return Results.BadRequest(new { error = $"NVBH {sm} Ä‘Ă£ ngá»«ng hoáº¡t Ä‘á»™ng." });
            p.SMHyundaiCode = sm; p.SMName = dto.SMName ?? salesMan.SalesManName;
            p.FormalityTraining = dto.FormalityTraining; p.OrganizeDate = dto.OrganizeDate; p.Place = dto.Place;
            p.ResultIn = dto.ResultIn; p.ResultOut = dto.ResultOut;
            p.UpdatedAt = DateTime.Now; p.UpdatedBy = user.Identity?.Name;   // LogLUBy
            await db.SaveChangesAsync();
            return Results.Ok(new { p.Id, p.SMHyundaiCode, p.OrganizeDate });
        }).RequireAuthorization();


        // ===== #5848 NHáº¬P HĂ€NG LOáº T Tá»ª EXCEL (XUYĂN NHIá»€U KHOĂ) â€” `FrmMst_TrainingDtlMng.btnApplyNew_Click` =====
        // Trace: menu sá»‘ng qua `FrmMain.cs:2629` â†’ má»—i dĂ²ng gá»i `SequenceGetForDMS(TrainingDtlCode)` rá»“i
        // `dlService.Mst_TrainingDtl_CreateMulti(dtblTmp)` â†’ biz `Mst_TrainingDtl_CreateMulti_New20210415`
        // (`Biz.HTC.WH.cs:194249`, LIVE). KHĂC route `/api/trainingcourses/{id}/participants` Ä‘Ă£ port trÆ°á»›c
        // (#3401, chá»‰ nháº­n 1 khoĂ¡ qua URL): mĂ n "Mng" nháº­p Excel vá»›i Má»–I DĂ’NG tá»± mang `TrainingCode` RIĂNG,
        // cĂ³ thá»ƒ tráº£i trĂªn NHIá»€U khoĂ¡ khĂ¡c nhau trong CĂ™NG má»™t láº§n nháº­p.
        // Guard má»—i dĂ²ng (CheckDB, Raise náº¿u sai) â€” ÄĂNG khuĂ´n route Ä‘Æ¡n láº» Ä‘Ă£ port, chá»‰ khĂ¡c resolve
        // `TrainingCode` â†’ khoĂ¡ qua Tá»ªNG DĂ’NG thay vĂ¬ cá»‘ Ä‘á»‹nh theo URL:
        //   Â· `Mst_Training_CheckDB` (khoĂ¡ tá»“n táº¡i + Active);
        //   Â· `Mst_SalesMan_CheckDB` (NVBH tá»“n táº¡i + Active);
        //   Â· trĂ¹ng NVBH+ngĂ y tá»• chá»©c TRĂN TOĂ€N Há»† THá»NG (khĂ´ng riĂªng khoĂ¡) â‡’ `_ExistOrganizeDate`.
        app.MapPost("/api/trainingparticipants/create-multi", async (
            List<TrainingParticipantCreateMultiRowDto> rows, AppDbContext db, ITenantContext t) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Mst_TrainingDtl_CreateMulti_TableBlank" });
            var now = DateTime.Now;
            var plan = new List<TrainingParticipant>();
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                var trainingCode = (r.TrainingCode ?? "").Trim();
                var sm = (r.SMHyundaiCode ?? "").Trim();

                var course = await db.TrainingCourses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TrainingUserCode == trainingCode);
                if (course is null || course.FlagActive != "1") return Results.BadRequest(new { error = "Mst_Training_CheckDB_NotExistOrInactive", row = i, trainingCode });

                var salesMan = await db.SalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesManCode == sm);
                if (salesMan is null || salesMan.Status != "1") return Results.BadRequest(new { error = "Mst_SalesMan_CheckDB_NotExistOrInactive", row = i, smHyundaiCode = sm });

                var dup = await db.TrainingParticipants.AnyAsync(x => x.OrgId == t.OrgId && x.SMHyundaiCode == sm && x.OrganizeDate == r.OrganizeDate);
                if (dup) return Results.BadRequest(new { error = "Mst_TrainingDtl_CreateMulti_ExistOrganizeDate", row = i, smHyundaiCode = sm, organizeDate = r.OrganizeDate });

                plan.Add(new TrainingParticipant
                {
                    OrgId = t.OrgId, CourseId = course.Id,
                    TrainingDtlCode = "TDT" + now.ToString("yyMMddHHmmssfff") + i.ToString("D3"),
                    SMHyundaiCode = sm, SMName = salesMan.SalesManName,
                    OrganizeDate = r.OrganizeDate, FormalityTraining = r.FormalityTraining, Place = r.Place,
                    ResultIn = r.ResultIn, ResultOut = r.ResultOut,
                    FlagActive = r.FlagActive == "0" ? "0" : "1", UpdatedAt = now,
                });
            }
            db.TrainingParticipants.AddRange(plan);
            await db.SaveChangesAsync();
            return Results.Ok(new { created = plan.Count, trainingDtlCodes = plan.Select(p => p.TrainingDtlCode) });
        }).RequireAuthorization();


        // ===== #5848 XOĂ THEO MĂƒ Báº¢N GHI THáº¬T â€” `FrmMst_TrainingDtlMng.btnDelDb_Click` =====
        // Trace: `dlService.Mst_TrainingDtl_Delete(strTrainingDtlCode)` â†’ biz `Mst_TrainingDtl_Delete_New20210415`
        // (`Biz.HTC.WH.cs:195144`, LIVE) â€” guard `Mst_TrainingDtl_CheckDB(..., Flag.Active)`: CHá»ˆ xoĂ¡ Ä‘Æ°á»£c báº£n
        // ghi ÄANG HOáº T Äá»˜NG (khĂ¡c `Mst_SalesManCertificate_Delete` á»Ÿ #5844 khĂ´ng lá»c Active). Route xoĂ¡ cÅ©
        // (`DELETE /api/trainingcourses/{id}/participants/{pid}`) Ä‘Ă²i biáº¿t TRÆ¯á»C `CourseId` qua URL; mĂ n "Mng"
        // chá»‰ cĂ³ `TrainingDtlCode` (mĂ£ báº£n ghi tháº­t) trong tay â€” thĂªm route riĂªng khá»›p Ä‘Ăºng tham sá»‘ nguá»“n.
        app.MapPost("/api/trainingparticipants/delete-by-code", async (string trainingDtlCode, AppDbContext db, ITenantContext t) =>
        {
            var code = (trainingDtlCode ?? "").Trim();
            var p = await db.TrainingParticipants.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TrainingDtlCode == code);
            if (p is null || p.FlagActive != "1")
                return Results.BadRequest(new { error = "Mst_TrainingDtl_CheckDB_NotExistOrInactive", trainingDtlCode = code });
            db.TrainingParticipants.Remove(p);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        // ===== #5850 Sá»¬A CHI TIáº¾T THAM GIA ÄĂ€O Táº O â€” `FrmMst_TrainingDtlUpdate` (dialog má»Ÿ tá»«
        // `FrmMst_TrainingDtlMng.btnEdit_Click`, menu sá»‘ng qua mĂ n cha Ä‘Ă£ trace á»Ÿ #5848) =====
        // Trace: `btnSave_Click` â†’ `dlService.Mst_TrainingDtl_Update(mstTrainingDtl)` (`DealerService.cs:4452`,
        // field-mask Cá» Äá»NH 6 cá»™t: `SMCode,FormalityTraining,OrganizeDate,Place,ResultIn,ResultOut`) â†’ biz
        // `Mst_TrainingDtl_Update_New20210415` (`Biz.HTC.WH.cs:194887`, LIVE).
        // đŸ”´ PHĂT HIá»†N â€” UI CHO Äá»”I KHOĂ (`glueTrainingCode` khĂ´ng readonly, cĂ³ thá»ƒ chá»n khoĂ¡ KHĂC), biz CĂ“ cá»
        //   `bUpd_TrainingCode` tháº­t, NHÆ¯NG mask client gá»­i lĂªn KHĂ”NG BAO GIá»œ chá»©a `"Mst_TrainingDtl.TrainingCode"`
        //   â‡’ `bUpd_TrainingCode` LUĂ”N false â‡’ Ä‘á»•i khoĂ¡ trĂªn UI KHĂ”NG BAO GIá»œ Ä‘Æ°á»£c lÆ°u, dĂ¹ biz cĂ³ validate khoĂ¡
        //   má»›i (`Mst_Training_CheckDB`) tá»“n táº¡i+Active trÆ°á»›c khi tá»›i bÆ°á»›c ghi â€” validate má»™t giĂ¡ trá»‹ Rá»’I Bá»
        //   QUA khi ghi, giá»‘ng khuĂ´n "tham sá»‘ cháº¿t" Ä‘Ă£ gáº·p (#5820) nhÆ°ng á»Ÿ Ä‘Ă¢y lĂ  "Ä‘Æ°á»£c validate nhÆ°ng khĂ´ng ghi"
        //   chá»© khĂ´ng pháº£i "khĂ´ng Ä‘Æ°á»£c dĂ¹ng á»Ÿ Ä‘Ă¢u cáº£". Port CHá»ˆ cho sá»­a Ä‘Ăºng 6 cá»™t tháº­t sá»± Ä‘Æ°á»£c ghi.
        // đŸ”´ Guard tá»“n táº¡i: `Mst_TrainingDtl_CheckDB(..., Flag.**Active**)` â€” CHá»ˆ sá»­a Ä‘Æ°á»£c báº£n ghi ÄANG HOáº T Äá»˜NG
        //   (khá»›p Ä‘Ăºng guard cá»§a `_Delete` á»Ÿ #5848). `Mst_SalesMan_CheckDB`/`Mst_Training_CheckDB` Ä‘Ă²i NVBH vĂ 
        //   khoĂ¡ (dĂ¹ khoĂ¡ khĂ´ng ghi) Ä‘á»u tá»“n táº¡i+Active.
        // đŸ“Œ Kiá»ƒm trĂ¹ng (NVBH+khoĂ¡+ngĂ y) náº±m á» PHĂA CLIENT (WinForm), KHĂ”NG náº±m trong biz â€” port VáºªN tĂ¡i hiá»‡n vĂ¬
        //   Ä‘Ă¢y lĂ  luáº­t nghiá»‡p vá»¥ tháº­t ngÄƒn trĂ¹ng lá»‹ch há»c, bá» qua sáº½ lĂ  THá»¤T LĂ™I so vá»›i tráº£i nghiá»‡m tháº­t (API
        //   lĂ  giao diá»‡n duy nháº¥t cá»§a Mini, khĂ´ng cĂ³ "client" riĂªng Ä‘á»ƒ tá»± cháº·n trÆ°á»›c khi gá»i API).
        app.MapPost("/api/trainingparticipants/update-by-code", async (
            TrainingParticipantUpdateByCodeDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.TrainingDtlCode ?? "").Trim();
            var p = await db.TrainingParticipants.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TrainingDtlCode == code);
            if (p is null || p.FlagActive != "1")
                return Results.BadRequest(new { error = "Mst_TrainingDtl_CheckDB_NotExistOrInactive", trainingDtlCode = code });

            var sm = (dto.SMHyundaiCode ?? "").Trim();
            var salesMan = await db.SalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesManCode == sm);
            if (salesMan is null || salesMan.Status != "1")
                return Results.BadRequest(new { error = "Mst_SalesMan_CheckDB_NotExistOrInactive", smHyundaiCode = sm });

            // TrainingCode Ä‘Æ°á»£c nháº­n vĂ  VALIDATE (Ä‘Ăºng nguá»“n) nhÆ°ng KHĂ”NG LÆ¯U â€” xem ghi chĂº #5850 phĂ­a trĂªn.
            var trainingCode = (dto.TrainingCode ?? "").Trim();
            var courseExists = await db.TrainingCourses.AnyAsync(x => x.OrgId == t.OrgId && x.TrainingUserCode == trainingCode && x.FlagActive == "1");
            if (!courseExists) return Results.BadRequest(new { error = "Mst_Training_CheckDB_NotExistOrInactive", trainingCode });

            // Kiá»ƒm trĂ¹ng (phĂ­a client á»Ÿ nguá»“n): chá»‰ cháº¡y khi NVBH/khoĂ¡/ngĂ y thay Ä‘á»•i so vá»›i báº£n ghi gá»‘c.
            if (p.SMHyundaiCode != sm || p.OrganizeDate != dto.OrganizeDate)
            {
                var dup = await db.TrainingParticipants.AnyAsync(x => x.OrgId == t.OrgId && x.Id != p.Id
                    && x.SMHyundaiCode == sm && x.OrganizeDate == dto.OrganizeDate && x.FlagActive == "1");
                if (dup) return Results.BadRequest(new { error = "Mst_TrainingDtl_Update_ExistOrganizeDate", smHyundaiCode = sm, organizeDate = dto.OrganizeDate });
            }

            p.SMHyundaiCode = sm; p.SMName = salesMan.SalesManName;
            p.FormalityTraining = dto.FormalityTraining; p.OrganizeDate = dto.OrganizeDate; p.Place = dto.Place;
            p.ResultIn = dto.ResultIn; p.ResultOut = dto.ResultOut;
            p.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                p.TrainingDtlCode, p.SMHyundaiCode, p.OrganizeDate,
                trainingCodeIgnoredNote = "Doi khoa dao tao tren UI KHONG duoc luu - mask that cua nguon khong co TrainingCode, du co validate khoa moi ton tai+Active (#5850)."
            });
        }).RequireAuthorization();


        // Tiáº¿n trĂ¬nh tham gia khoĂ¡ Ä‘Ă o táº¡o â€” port 1:1 FrmQLTienTrinhThamGiaKhoaDT (2010.HTC/Admin/Product):
        // tra cá»©u lá»‹ch sá»­ Ä‘Ă o táº¡o XUYĂN KHOĂ cá»§a nhĂ¢n viĂªn (nguá»“n: DealerService.Mst_TrainingDtl_Get, 7 tham sá»‘ lá»c)
        // rá»“i xuáº¥t Excel. LÆ°á»›i nguá»“n ghĂ©p Mst_Training (mĂ£ + tĂªn khoĂ¡), Mst_SalesMan (mĂ£ + tĂªn NV) vĂ  tĂªn Ä‘áº¡i lĂ½.
        app.MapGet("/api/trainingparticipants/progress", async (
            AppDbContext db, ITenantContext t,
            string? trainingCode, string? trainingUserCode, string? trainingName,
            string? smHyundaiCode, string? smName, DateTime? organizeDate, string? flagActive) =>
        {
            var q = db.TrainingParticipants.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(smHyundaiCode)) q = q.Where(x => x.SMHyundaiCode!.Contains(smHyundaiCode!));
            if (!string.IsNullOrWhiteSpace(smName)) q = q.Where(x => x.SMName != null && x.SMName.Contains(smName!));
            if (organizeDate.HasValue) q = q.Where(x => x.OrganizeDate == organizeDate);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive);

            // Lá»c theo khoĂ¡ há»c: nguá»“n lá»c trĂªn báº£ng Ä‘Ă£ ghĂ©p, nĂªn pháº£i quy vá» danh sĂ¡ch khoĂ¡ trÆ°á»›c.
            if (!string.IsNullOrWhiteSpace(trainingCode)
                || !string.IsNullOrWhiteSpace(trainingUserCode)
                || !string.IsNullOrWhiteSpace(trainingName))
            {
                var courseQuery = db.TrainingCourses.Where(c => c.OrgId == t.OrgId);
                if (!string.IsNullOrWhiteSpace(trainingCode)) courseQuery = courseQuery.Where(c => c.TrainingUserCode == trainingCode);
                if (!string.IsNullOrWhiteSpace(trainingUserCode)) courseQuery = courseQuery.Where(c => c.TrainingUserCode.Contains(trainingUserCode!));
                if (!string.IsNullOrWhiteSpace(trainingName)) courseQuery = courseQuery.Where(c => c.TrainingName != null && c.TrainingName.Contains(trainingName!));
                var courseIdsFiltered = await courseQuery.Select(c => c.Id).ToListAsync();
                q = q.Where(x => courseIdsFiltered.Contains(x.CourseId));
            }

            var rows = await q.OrderBy(x => x.SMHyundaiCode).ThenBy(x => x.OrganizeDate).Take(1000).AsNoTracking().ToListAsync();
            var courseIdsOfRows = rows.Select(r => r.CourseId).Distinct().ToList();
            var courses = await db.TrainingCourses
                .Where(c => c.OrgId == t.OrgId && courseIdsOfRows.Contains(c.Id))
                .Select(c => new { c.Id, c.TrainingUserCode, c.TrainingName, c.DealerCode })
                .ToListAsync();
            var courseById = courses.ToDictionary(c => c.Id);

            var dealerCodes = courses.Where(c => c.DealerCode != null).Select(c => c.DealerCode!).Distinct().ToList();
            var dealerRows = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && dealerCodes.Contains(d.DealerCode))
                .Select(d => new { d.DealerCode, d.DealerName })
                .ToListAsync();
            var dealerNameByCode = dealerRows
                .GroupBy(d => d.DealerCode)
                .ToDictionary(g => g.Key, g => g.First().DealerName);

            var items = rows.Select((r, i) =>
            {
                courseById.TryGetValue(r.CourseId, out var course);
                var dealerCode = course?.DealerCode;
                return new
                {
                    index = i + 1,
                    r.TrainingDtlCode,
                    trainingUserCode = course?.TrainingUserCode,
                    trainingName = course?.TrainingName,
                    r.SMHyundaiCode,
                    r.SMName,
                    dealerCode,
                    dealerName = dealerCode is not null && dealerNameByCode.TryGetValue(dealerCode, out var dn) ? dn : null,
                    r.OrganizeDate,
                    r.FormalityTraining,
                    r.Place,
                    r.ResultIn,
                    r.ResultOut,
                    r.FlagActive,
                    r.UpdatedAt
                };
            }).ToList();

            // Nguá»“n hiá»‡n thĂ´ng bĂ¡o "khĂ´ng tĂ¬m tháº¥y káº¿t quáº£" khi lÆ°á»›i rá»—ng.
            return Results.Ok(new { count = items.Count, notFound = items.Count == 0, items });
        }).RequireAuthorization();


        app.MapDelete("/api/trainingcourses/{id}/participants/{pid}", async (long id, long pid, AppDbContext db, ITenantContext t) =>
        {
            var p = await db.TrainingParticipants.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CourseId == id && x.Id == pid);
            if (p is null) return Results.NotFound(new { pid });
            db.TrainingParticipants.Remove(p);
            await db.SaveChangesAsync();
            return Results.Ok(new { removed = pid });
        }).RequireAuthorization();


        // ===== Chá»©ng chá»‰ nhĂ¢n viĂªn bĂ¡n hĂ ng (SalesManCertificate â€” port 1:1 FrmMst_SalesManCertificateCreate/Mng/Update, 2010.HTC/Admin) =====
        // #5844 â€” bá»• sung dealerCode/smType/smName cho Ä‘Ăºng `Mst_SalesManCertificate_Get` (5 tham sá»‘,
        // `DealerService.cs:4513`) cá»§a `FrmMst_SalesManCertificateMng` â€” route cÅ© chá»‰ cĂ³ q/cert/all.
        // `smName` lá»c qua TĂN NVBH (join `Dlr_SalesMan`/`Mst_SalesMan`, nguá»“n dĂ¹ng LIKE trĂªn báº£ng NVBH).
        // ===== đŸ”´ #5868 `FrmQLTienTrinhCapChungChi` gá»i CĂ™NG hĂ m `Mst_SalesManCertificate_Get` nhÆ°ng chá»‰ dĂ¹ng
        //    ÄĂNG Má»˜T tham sá»‘ `strSMHyundaiCode` (4 tham sá»‘ cĂ²n láº¡i luĂ´n truyá»n ""). `q` hiá»‡n táº¡i lĂ  OR Rá»˜NG
        //    (SMHyundaiCode HOáº¶C CertificateCode HOáº¶C CertificateName) â‡’ dĂ¹ng `q` cho mĂ n nĂ y cĂ³ thá»ƒ tráº£ DÆ¯ dĂ²ng
        //    so vá»›i nguá»“n (nguá»“n chá»‰ LIKE má»™t cá»™t). ThĂªm `smHyundaiCode` riĂªng, LIKE ÄĂNG Má»˜T cá»™t â€” khá»›p 1:1.
        app.MapGet("/api/salesmancerts", async (AppDbContext db, ITenantContext t, string? q, string? cert, bool? all,
            string? dealerCode, string? smType, string? smName, string? smHyundaiCode) =>
        {
            var qry = db.SalesManCertificates.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(cert)) qry = qry.Where(x => x.CertificateCode == cert);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qry = qry.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(smType)) qry = qry.Where(x => x.SMType == smType);
            if (!string.IsNullOrWhiteSpace(smHyundaiCode)) qry = qry.Where(x => x.SMHyundaiCode.Contains(smHyundaiCode!));   // #5868: LIKE Ä‘Ăºng 1 cá»™t
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.SMHyundaiCode.Contains(q!) || x.CertificateCode.Contains(q!) || x.CertificateName!.Contains(q!));
            var rows = await qry.OrderBy(x => x.SMHyundaiCode).Take(500).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(smName))
            {
                var hyundaiCodes = rows.Select(r => r.SMHyundaiCode).Distinct().ToList();
                var matchedCodes = (await db.DlSalesMen.Where(x => x.OrgId == t.OrgId && hyundaiCodes.Contains(x.SMHyundaiCode) && x.SMName.Contains(smName!)).Select(x => x.SMHyundaiCode).ToListAsync())
                    .Concat(await db.SalesMen.Where(x => x.OrgId == t.OrgId && hyundaiCodes.Contains(x.SMHyundaiCode!) && x.SalesManName.Contains(smName!)).Select(x => x.SMHyundaiCode!).ToListAsync())
                    .ToHashSet();
                rows = rows.Where(r => matchedCodes.Contains(r.SMHyundaiCode)).ToList();
            }
            var items = rows.Select(x => new { x.Id, x.SMCerNo, x.SMHyundaiCode, x.CertificateCode, x.CertificateName, x.SMType, x.DepartmentCode, x.DealerCode, x.EffStartDate, x.EffEndDate, x.Remark, x.FlagActive, x.UpdatedAt, x.CreatedAt, x.CreatedBy, x.UpdatedBy }).ToList();   // #1247 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== #5844 XOĂ HĂ€NG LOáº T â€” `FrmMst_SalesManCertificateMng.btnDelDb_Click` =====
        // Trace: `dlService.Mst_SalesManCertificate_Delete(dtblTmp)` â†’ biz cĂ¹ng tĂªn (`Biz.HTC.WH.cs:191299`,
        // LIVE) â€” guard `Mst_SalesManCertificate_CheckDB` khá»›p Äá»¦ 5 cá»™t (`SMCerNo`/`SMCode`/`DepartmentCode`/
        // `SMType`/`CertificateCode`), nhÆ°ng `SMCerNo` Ä‘Ă£ lĂ  khoĂ¡ DUY NHáº¤T cá»§a Mini (xem doc entity) nĂªn khá»›p
        // theo `SMCerNo` lĂ  Ä‘á»§ Ä‘á»ƒ xĂ¡c Ä‘á»‹nh Ä‘Ăºng dĂ²ng â€” khĂ´ng bá»‹a thĂªm kiá»ƒm tra 4 cá»™t cĂ²n láº¡i (nguá»“n kiá»ƒm dÆ° vĂ¬
        // báº£ng nguá»“n khĂ´ng cĂ³ rĂ ng buá»™c UNIQUE trĂªn riĂªng SMCerNo).
        app.MapPost("/api/salesmancerts/delete-multi", async (List<string> smCerNos, AppDbContext db, ITenantContext t) =>
        {
            var nos = (smCerNos ?? new()).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Distinct().ToList();
            if (nos.Count == 0) return Results.BadRequest(new { error = "Mst_SalesManCertificate_CreateMulti_TableBlank" });
            var rows = await db.SalesManCertificates.Where(x => x.OrgId == t.OrgId && nos.Contains(x.SMCerNo)).ToListAsync();
            var missing = nos.Except(rows.Select(r => r.SMCerNo)).ToList();
            if (missing.Count > 0) return Results.BadRequest(new { error = "Mst_SalesManCertificate_CheckDB_NotExist", missing });
            db.SalesManCertificates.RemoveRange(rows);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = rows.Count, smCerNos = nos });
        }).RequireAuthorization();


        // ===== #5844 NHáº¬P HĂ€NG LOáº T Tá»ª EXCEL â€” `FrmMst_SalesManCertificateMng.btnApplyNew_Click` =====
        // Trace: má»—i dĂ²ng gá»i `SequenceGetForDMS(SMCerNo)` láº¥y sá»‘ rá»“i `dlService.Mst_SalesManCertificate_CreateMulti`
        // â†’ biz cĂ¹ng tĂªn (`Biz.HTC.WH.cs:190477`, LIVE) â€” PHĂT HIá»†N: khá»‘i sinh `SMCerNo` NGAY TRONG BIZ bá»‹ COMMENT
        // Háº²N (dĂ²ng 190572-190593) â€” biz CHá»ˆ cĂ²n dĂ¹ng `SMCerNo` client Ä‘Ă£ gĂ¡n sáºµn qua `SequenceGetForDMS` riĂªng,
        // khĂ´ng tá»± sinh. Guard má»—i dĂ²ng (CHECKDB, Raise náº¿u thiáº¿u): `Mst_Department_CheckDB` (tá»“n táº¡i+Active),
        // `Mst_SalesMan_CheckDB` (tá»“n táº¡i, KHĂ”NG lá»c Active â€” NVBH nghá»‰ viá»‡c váº«n gĂ¡n Ä‘Æ°á»£c chá»©ng chá»‰),
        // `Mst_SalesManTypeCertificate_CheckDB` (bá»™ ba DepartmentCodeĂ—SMTypeĂ—CertificateCode pháº£i tá»“n táº¡i trong
        // ma tráº­n "loáº¡i NV nĂ o cáº§n chá»©ng chá»‰ nĂ o" â€” KHĂ”NG Ä‘Æ°á»£c gĂ¡n chá»©ng chá»‰ tuá»³ Ă½ ngoĂ i ma tráº­n nĂ y).
        // Mini khĂ´ng cĂ³ báº£ng Sequence tháº­t â‡’ tá»± sinh `SMCerNo` theo máº«u route táº¡o-Ä‘Æ¡n Ä‘Ă£ cĂ³ (`"SMC" + giá»:phĂºt:
        // giĂ¢y:mili`) Cá»˜NG thĂªm chá»‰ sá»‘ dĂ²ng Ä‘á»ƒ Ä‘áº£m báº£o DUY NHáº¤T trong cĂ¹ng má»™t lĂ´ (route táº¡o-Ä‘Æ¡n khĂ´ng cáº§n vĂ¬
        // chá»‰ má»™t dĂ²ng/láº§n gá»i).
        app.MapPost("/api/salesmancerts/create-multi", async (
            List<SalesManCertificateCreateMultiRowDto> rows, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Mst_SalesManCertificate_CreateMulti_TableBlank" });
            var now = DateTime.Now;
            var actor = user.Identity?.Name;
            var plan = new List<SalesManCertificate>();
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                var dept = (r.DepartmentCode ?? "").Trim();
                var smType = (r.SMType ?? "").Trim();
                var certCode = (r.CertificateCode ?? "").Trim();
                var smHyundaiCode = (r.SMHyundaiCode ?? "").Trim();

                var deptOk = await db.Departments.AnyAsync(x => x.OrgId == t.OrgId && x.DepartmentCode == dept && x.FlagActive == "1");
                if (!deptOk) return Results.BadRequest(new { error = "Mst_Department_CheckDB_NotExistOrInactive", row = i, departmentCode = dept });

                var smOk = await db.DlSalesMen.AnyAsync(x => x.OrgId == t.OrgId && x.SMHyundaiCode == smHyundaiCode)
                        || await db.SalesMen.AnyAsync(x => x.OrgId == t.OrgId && x.SMHyundaiCode == smHyundaiCode);
                if (!smOk) return Results.BadRequest(new { error = "Mst_SalesMan_CheckDB_NotExist", row = i, smHyundaiCode });

                var matrixOk = await db.SalesManTypeCertificates.AnyAsync(x => x.OrgId == t.OrgId
                    && x.DepartmentCode == dept && x.SMType == smType && x.CertificateCode == certCode);
                if (!matrixOk) return Results.BadRequest(new { error = "Mst_SalesManTypeCertificate_CheckDB_NotExist", row = i, departmentCode = dept, smType, certificateCode = certCode });

                plan.Add(new SalesManCertificate
                {
                    OrgId = t.OrgId, SMCerNo = "SMC" + now.ToString("yyMMddHHmmssfff") + i.ToString("D3"),
                    SMHyundaiCode = smHyundaiCode, CertificateCode = certCode, CertificateName = r.CertificateName,
                    SMType = smType, DepartmentCode = dept, DealerCode = r.DealerCode,
                    EffStartDate = r.EffStartDate, EffEndDate = r.EffEndDate, Remark = r.Remark,
                    CreatedAt = now, CreatedBy = actor, UpdatedAt = now, UpdatedBy = actor,
                });
            }
            db.SalesManCertificates.AddRange(plan);
            await db.SaveChangesAsync();
            return Results.Ok(new { created = plan.Count, smCerNos = plan.Select(p => p.SMCerNo) });
        }).RequireAuthorization();


        // ===== #5846 Sá»¬A NGĂ€Y Cáº¤P/Háº¾T Háº N CHá»¨NG CHá»ˆ â€” `FrmMst_SalesManCertificateUpdate` =====
        // Trace: dialog má»Ÿ tá»« `FrmMst_SalesManCertificateMng.btnEdit_Click` (menu sá»‘ng qua mĂ n cha, Ä‘Ă£ trace
        // á»Ÿ #5844) â†’ `btnSave_Click` LUĂ”N gá»i `dealerService.Mst_SalesManCertificate_UpdateMulti(dtSaleMan)`
        // Vá»I ÄĂNG Má»˜T DĂ’NG (API batch dĂ¹ng cho cáº£ sá»­a Ä‘Æ¡n láº») â†’ biz cĂ¹ng tĂªn (`Biz.HTC.WH.cs:191003`, LIVE).
        // đŸ”´ PHĂT HIá»†N â€” CHá»ˆ Sá»¬A ÄÆ¯á»¢C HAI Cá»˜T, DĂ™ UI Gá»¬I NHIá»€U HÆ N: `DepartmentCode`/`SMType`/`CertificateCode`
        //   trĂªn dialog Ä‘á»u `ReadOnly = true` VĂ€ trong SQL chá»‰ dĂ¹ng lĂ m ÄIá»€U KIá»†N JOIN (khá»›p cĂ¹ng 5 cá»™t vá»›i
        //   `SMCerNo`/`SMCode` Ä‘á»ƒ xĂ¡c Ä‘á»‹nh Ä‘Ăºng dĂ²ng â€” giá»‘ng há»‡t guard cá»§a `_Delete`), KHĂ”NG náº±m trong
        //   `SET` â€” chá»‰ `EffStartCertificate`/`EffEndCertificate` (+`LogLU*`) THá»°C Sá»° Ä‘Æ°á»£c ghi.
        // âª `Remark` á»Ÿ client bá»‹ gĂ¡n cá»©ng `DBNull.Value` trÆ°á»›c khi gá»­i, nhÆ°ng biz KHĂ”NG há» Ä‘á»¥ng tá»›i cá»™t nĂ y
        //   (khĂ´ng cĂ³ trong `StdDataInTable`, khĂ´ng cĂ³ trong `SET`) â‡’ Remark cÅ© KHĂ”NG bá»‹ xoĂ¡ â€” tÆ°á»Ÿng "luĂ´n xoĂ¡
        //   remark" lĂ  SUY DIá»„N SAI, Ä‘Ă£ Ä‘á»c háº¿t thĂ¢n hĂ m Ä‘á»ƒ xĂ¡c nháº­n khĂ´ng cĂ³ tĂ¡c dá»¥ng phá»¥ nĂ y.
        // âª Hai guard cĂ²n láº¡i Ä‘á»u bá»‹ COMMENT TRá»ŒN á»Ÿ nguá»“n: "EffEndCertificate khĂ´ng Ä‘Æ°á»£c trá»‘ng" vĂ 
        //   "ngĂ y báº¯t Ä‘áº§u pháº£i <= ngĂ y káº¿t thĂºc" â€” CHO QUA Ă‚M THáº¦M, khĂ´ng bá»‹a guard giĂºp nguá»“n (giá»‘ng #5844).
        app.MapPost("/api/salesmancerts/update-multi", async (
            List<SalesManCertificateUpdateMultiRowDto> rows, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Mst_SalesManCertificate_CreateMulti_TableBlank" });
            var now = DateTime.Now;
            var actor = user.Identity?.Name;
            var plan = new List<SalesManCertificate>();
            foreach (var r in rows)
            {
                var no = (r.SMCerNo ?? "").Trim();
                var row = await db.SalesManCertificates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SMCerNo == no);
                if (row is null) return Results.BadRequest(new { error = "Mst_SalesManCertificate_CheckDB_NotExist", smCerNo = no });
                if (r.EffStartDate is null) return Results.BadRequest(new { error = "Mst_SalesManCertificate_CreateMulti_InvalidEffStartCertificate", smCerNo = no });
                plan.Add(row);
                row.EffStartDate = r.EffStartDate;
                row.EffEndDate = r.EffEndDate;
                row.UpdatedAt = now; row.UpdatedBy = actor;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated = plan.Count, smCerNos = plan.Select(p => p.SMCerNo) });
        }).RequireAuthorization();


        app.MapPost("/api/salesmancerts", async (
            SalesManCertificateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var sm = (dto.SMHyundaiCode ?? "").Trim();
            var cc = (dto.CertificateCode ?? "").Trim();

            // Thá»© tá»± + nguyĂªn vÄƒn thĂ´ng bĂ¡o theo btnSave_Click cá»§a FrmMst_SalesManCertificateCreate.
            if (string.IsNullOrWhiteSpace(sm)) return Results.BadRequest(new { error = "ChÆ°a nháº­p MĂ£ nhĂ¢n viĂªn!" });
            // Nguá»“n báº¯t buá»™c pháº£i "láº¥y thĂ´ng tin theo mĂ£ nhĂ¢n viĂªn" trÆ°á»›c khi lÆ°u â‡’ NVBH pháº£i cĂ³ tháº­t.
            var salesManExists = await db.DlSalesMen.AnyAsync(x => x.OrgId == t.OrgId && x.SMHyundaiCode == sm)
                              || await db.SalesMen.AnyAsync(x => x.OrgId == t.OrgId && x.SMHyundaiCode == sm);
            if (!salesManExists) return Results.BadRequest(new { error = "ChÆ°a láº¥y thĂ´ng tin theo MĂ£ nhĂ¢n viĂªn má»›i." });
            if (string.IsNullOrWhiteSpace(dto.DepartmentCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n MĂ£ phĂ²ng ban!" });
            if (string.IsNullOrWhiteSpace(dto.SMType)) return Results.BadRequest(new { error = "ChÆ°a chá»n MĂ£ loáº¡i nhĂ¢n viĂªn!" });
            if (string.IsNullOrWhiteSpace(cc)) return Results.BadRequest(new { error = "ChÆ°a chá»n Chá»©ng chá»‰!" });
            if (dto.EffStartDate is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p NgĂ y cáº¥p chá»©ng chá»‰!" });
            // NgĂ y káº¿t thĂºc KHĂ”NG báº¯t buá»™c (nguá»“n Ä‘Ă£ comment khá»‘i báº¯t buá»™c â€” port dĂ²ng ÄANG CHáº Y, khĂ´ng port dĂ²ng comment).
            // Khi cĂ³ nháº­p thĂ¬ nguá»“n cháº·n báº±ng ">=" â‡’ hai ngĂ y Báº°NG NHAU cÅ©ng bá»‹ cháº·n.
            if (dto.EffEndDate.HasValue && dto.EffStartDate >= dto.EffEndDate)
                return Results.BadRequest(new { error = "NgĂ y cáº¥p chá»©ng chá»‰ > NgĂ y káº¿t thĂºc chá»©ng chá»‰!" });

            var actor = user.Identity?.Name;
            var now = DateTime.Now;

            // KhoĂ¡ lĂ  Sá» CHá»¨NG CHá»ˆ: cĂ³ SMCerNo â†’ sá»­a Ä‘Ăºng láº§n cáº¥p Ä‘Ă³; khĂ´ng cĂ³ â†’ láº§n cáº¥p Má»I.
            // (TrÆ°á»›c Ä‘Ă¢y khoĂ¡ theo cáº·p (NVBH, mĂ£ chá»©ng chá»‰) nĂªn cáº¥p láº¡i sáº½ ÄĂˆ máº¥t láº§n cáº¥p cÅ©.)
            var smCerNo = (dto.SMCerNo ?? "").Trim();
            SalesManCertificate? row = null;
            if (smCerNo.Length > 0)
            {
                row = await db.SalesManCertificates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SMCerNo == smCerNo);
                if (row is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y sá»‘ chá»©ng chá»‰ '{smCerNo}'." });
            }
            else
            {
                smCerNo = "SMC" + now.ToString("yyMMddHHmmssfff");
                row = new SalesManCertificate { OrgId = t.OrgId, SMCerNo = smCerNo, CreatedAt = now, CreatedBy = actor };
                db.SalesManCertificates.Add(row);
            }

            row.SMHyundaiCode = sm;
            row.CertificateCode = cc;
            row.CertificateName = dto.CertificateName;
            row.SMType = dto.SMType;
            row.DepartmentCode = dto.DepartmentCode;
            row.DealerCode = dto.DealerCode;
            row.EffStartDate = dto.EffStartDate;
            row.EffEndDate = dto.EffEndDate;
            row.Remark = dto.Remark;
            row.UpdatedAt = now;
            row.UpdatedBy = actor;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.SMCerNo, row.SMHyundaiCode, row.CertificateCode, row.FlagActive,
                message = "Táº¡o má»›i chi tiáº¿t chá»©ng chá»‰ nhĂ¢n viĂªn thĂ nh cĂ´ng!"
            });
        }).RequireAuthorization();


        // Tiáº¿n trĂ¬nh cáº¥p chá»©ng chá»‰ NVBH â€” port 1:1 FrmQLTienTrinhCapChungChi (2010.HTC/Admin/Product):
        // mĂ n tra cá»©u + xuáº¥t Excel, ghĂ©p chá»©ng chá»‰ vá»›i thĂ´ng tin NVBH, lá»c theo Ä‘áº¡i lĂ½ / loáº¡i NV / chá»©ng chá»‰ / khoáº£ng ngĂ y cáº¥p.
        app.MapGet("/api/salesmancerts/progress", async (
            AppDbContext db, ITenantContext t,
            string? dealer, string? smType, string? cert, string? sm, DateTime? from, DateTime? to) =>
        {
            var q = db.SalesManCertificates.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(smType)) q = q.Where(x => x.SMType == smType);
            if (!string.IsNullOrWhiteSpace(cert)) q = q.Where(x => x.CertificateCode == cert);
            if (!string.IsNullOrWhiteSpace(sm)) q = q.Where(x => x.SMHyundaiCode.Contains(sm!));
            if (from.HasValue) q = q.Where(x => x.EffStartDate >= from);
            if (to.HasValue) q = q.Where(x => x.EffStartDate <= to);

            // LÆ°á»›i nguá»“n hiá»ƒn thá»‹ kĂ¨m TĂN NVBH láº¥y tá»« Mst_DlSalesMan (join), nĂªn pháº£i ghĂ©p á»Ÿ Ä‘Ă¢y.
            var rows = await q.OrderBy(x => x.SMHyundaiCode).ThenBy(x => x.EffStartDate).Take(1000).AsNoTracking().ToListAsync();
            var smCodes = rows.Select(r => r.SMHyundaiCode).Distinct().ToList();
            var smNames = await db.DlSalesMen
                .Where(x => x.OrgId == t.OrgId && smCodes.Contains(x.SMHyundaiCode))
                .Select(x => new { x.SMHyundaiCode, x.SMName })
                .ToListAsync();
            var nameByCode = smNames
                .GroupBy(x => x.SMHyundaiCode)
                .ToDictionary(g => g.Key, g => g.First().SMName);

            var items = rows.Select((r, i) => new
            {
                index = i + 1,
                r.SMCerNo,
                r.SMHyundaiCode,
                smName = nameByCode.TryGetValue(r.SMHyundaiCode, out var n) ? n : null,
                r.SMType,
                r.CertificateCode,
                r.CertificateName,
                effStartCertificate = r.EffStartDate,
                effEndCertificate = r.EffEndDate,
                r.DealerCode,
                r.DepartmentCode,
                r.Remark,
                r.FlagActive,
                r.CreatedAt, r.CreatedBy, r.UpdatedBy,   // #1441 Â§12
                updateDateTime = r.UpdatedAt
            }).ToList();

            // Nguá»“n bĂ¡o "khĂ´ng tĂ¬m tháº¥y káº¿t quáº£" khi lÆ°á»›i rá»—ng â€” tráº£ cá» Ä‘á»ƒ client hiá»‡n Ä‘Ăºng thĂ´ng bĂ¡o Ä‘Ă³.
            return Results.Ok(new { count = items.Count, notFound = items.Count == 0, items });
        }).RequireAuthorization();


        app.MapPost("/api/salesmancerts/{id}/toggle", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.SalesManCertificates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== Lá»‡nh xuáº¥t kho phá»¥ tĂ¹ng theo Ä‘Æ¡n KH (SerStockOutOrder header-detail â€” port 1:1 FrmStockOutOrderCreate, TCMotor DMSCarSv/Inventory) =====
        app.MapGet("/api/stockoutorders", async (AppDbContext db, ITenantContext t, string? q, string? status, string? source) =>
        {
            var qry = db.SerStockOutOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) { var stCode = SooCode(status); qry = qry.Where(x => x.Status == stCode); }
            if (!string.IsNullOrWhiteSpace(source)) qry = qry.Where(x => x.SourceType == source);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.StockOutOrderNo.Contains(q!) || x.CusName!.Contains(q!) || x.RONo!.Contains(q!));
            var items = await qry.OrderByDescending(x => x.Id).Take(300).Select(x => new { x.Id, x.StockOutOrderNo, x.StockOutOrderTime, x.CusName, x.Phone, x.Mobile, x.TotalQty, x.Status, x.SourceType, x.RONo, x.CreatedBy, x.CreatedDate,   x.Address, x.Description,  x.RequestDeliveryTime, x.Priority, x.BackOrderIndex, x.StatusText, x.UserCode, x.CusID, x.DealerCode, x.LogLUDateTime, x.LogLUBy, x.StockOutType,  x.QuoteID /*merge session-a*/  }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== đŸ”´ #370 Â§  PHIáº¾U XUáº¤T Äáº I DIá»†N cho má»™t Lá»†NH XUáº¤T (`#tbl_Ser_Inv_StockOutOrderStockOut`) =====
        // Nguá»“n: `BizCarSv.Inventory.Report.cs:8531-8560` (vĂ  3 cáº·p láº·p láº¡i á»Ÿ 9055/9068, 9617/9630).
        //
        // Má»™t lá»‡nh xuáº¥t cĂ³ thá»ƒ á»©ng vá»›i **NHIá»€U phiáº¿u xuáº¥t** (báº£ng ná»‘i nhiá»u-nhiá»u, #294). BĂ¡o cĂ¡o cáº§n Ä‘Ăºng
        // Má»˜T phiáº¿u Ä‘á»ƒ hiá»ƒn thá»‹, nĂªn nguá»“n láº¥y:
        //   `select top 1 f.StockOutID  â€¦ where f.Status = '3' order by f.StockOutNo asc`
        //   `select top 1 f.StockOutTime â€¦ where f.Status = '3' order by f.StockOutNo asc`
        //
        // đŸ”´ **Lá»†CH TRá»¤C**: trá»¥c sáº¯p xáº¿p lĂ  **Sá» PHIáº¾U**, khĂ´ng pháº£i THá»œI GIAN â€” vĂ  lĂ  `asc` nĂªn láº¥y phiáº¿u
        //   **Äáº¦U TIĂN theo sá»‘**, khĂ´ng pháº£i phiáº¿u má»›i nháº¥t. â‡’ Ă” `StockOutTime` tráº£ vá» lĂ  giá» cá»§a **phiáº¿u cĂ³
        //   sá»‘ nhá» nháº¥t**, KHĂ”NG pháº£i láº§n xuáº¥t sá»›m nháº¥t. Hai thá»© chá»‰ trĂ¹ng nhau khi sá»‘ phiáº¿u tÄƒng Ä‘Ăºng theo
        //   thá»i gian; khĂ¡c dáº£i sá»‘ / khĂ¡c quáº§y / phiáº¿u láº­p bĂ¹ lĂ  lá»‡ch ngay. ÄĂ¢y chĂ­nh lĂ  lá»‡ Ä‘Ă£ ghi á»Ÿ #307
        //   (`StockInDateLastest` sáº¯p theo `CreatedDate` nhÆ°ng láº¥y `StockInDate`).
        // â ï¸ Hai `top 1` tuy Ä‘á»™c láº­p nhÆ°ng **cĂ¹ng má»™t** `order by` â‡’ chĂºng luĂ´n chá»‰ vá» CĂ™NG má»™t phiáº¿u.
        //   KhĂ¡c háº³n ca #368 (ba `top 1` KHĂ”NG `order by`, cĂ³ thá»ƒ ra ba dĂ²ng khĂ¡c nhau). Äá»«ng gá»™p hai lá»‡.
        // â ï¸ Chá»‰ xĂ©t phiáº¿u `Status = 3` (Káº¿t thĂºc). Lá»‡nh chá»‰ cĂ³ phiáº¿u Ä‘ang dá»Ÿ â‡’ **khĂ´ng cĂ³ phiáº¿u Ä‘áº¡i diá»‡n**,
        //   vĂ  nguá»“n Ä‘á»ƒ trá»‘ng chá»© khĂ´ng bĂ¡o lá»—i.
        app.MapGet("/api/stockoutorders/{id}/issued-slip", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var o = await db.SerStockOutOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (o is null) return Results.NotFound(new { id });

            // Má»i phiáº¿u xuáº¥t ná»‘i vá»›i lá»‡nh nĂ y qua báº£ng ná»‘i nhiá»u-nhiá»u (#294).
            var links = await db.SerStockOutOrderStockOuts
                .Where(x => x.OrgId == t.OrgId && x.StockOutOrderId == id)
                .Select(x => x.StockOutId).ToListAsync();

            var slips = await db.PartStockOuts
                .Where(s => s.OrgId == t.OrgId && links.Contains(s.Id))
                .Select(s => new { s.Id, s.StockOutNo, s.StockOutDateTime, s.Status })
                .ToListAsync();

            const string FinishStatus = "3";   // "Káº¿t thĂºc"
            var finished = slips.Where(s => s.Status == FinishStatus).ToList();

            // ÄĂNG NGUá»’N: sáº¯p theo Sá» PHIáº¾U tÄƒng dáº§n rá»“i láº¥y phiáº¿u Ä‘áº§u tiĂªn.
            var picked = finished.OrderBy(s => s.StockOutNo, StringComparer.Ordinal).FirstOrDefault();

            // Äá»‘i chá»©ng (KHĂ”NG thay nguá»“n): phiáº¿u sá»›m nháº¥t theo THá»œI GIAN.
            var earliestByTime = finished.Where(s => s.StockOutDateTime != null)
                .OrderBy(s => s.StockOutDateTime).FirstOrDefault();
            var axisDisagrees = picked != null && earliestByTime != null && picked.Id != earliestByTime.Id;

            return Results.Ok(new
            {
                stockOutOrderId = id, o.StockOutOrderNo,
                linkedSlipCount = slips.Count, finishedSlipCount = finished.Count,
                stockOutId = picked?.Id, stockOutNo = picked?.StockOutNo,
                stockOutTime = picked?.StockOutDateTime,
                // KhĂ´ng cĂ³ phiáº¿u nĂ o Káº¿t thĂºc â‡’ nguá»“n Ä‘á»ƒ TRá»NG, khĂ´ng bĂ¡o lá»—i.
                noFinishedSlip = picked is null,
                axisNote = "Nguá»“n chá»n phiáº¿u theo Sá» PHIáº¾U tÄƒng dáº§n (`order by StockOutNo asc`), KHĂ”NG theo thá»i gian.",
                axisDisagrees,
                earliestByTimeNo = axisDisagrees ? earliestByTime!.StockOutNo : null,
                earliestByTimeAt = axisDisagrees ? earliestByTime!.StockOutDateTime : null,
                axisDisagreeNote = axisDisagrees
                    ? "Phiáº¿u cĂ³ Sá» nhá» nháº¥t KHĂC phiáº¿u Sá»M NHáº¤T theo thá»i gian â€” Ă´ stockOutTime khĂ´ng pháº£i láº§n xuáº¥t Ä‘áº§u tiĂªn."
                    : null,
            });
        }).RequireAuthorization();


        app.MapGet("/api/stockoutorders/{id}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.SerStockOutOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            var lines = await db.SerStockOutOrderLines.Where(x => x.OrgId == t.OrgId && x.OrderId == id).Select(x => new { x.Id, x.PartCode, x.PartName, x.Unit, x.OrderQuantity }).ToListAsync();
            return Results.Ok(new { header = new { h.Id, h.StockOutOrderNo, h.StockOutOrderTime, h.CusName, h.Address, h.Phone, h.Mobile, h.Description, h.TotalQty, h.Status, h.SourceType, h.RONo, h.CreatedBy, h.CreatedDate }, lines });
        }).RequireAuthorization();


        // Lá»‡nh xuáº¥t theo lá»‡nh sá»­a chá»¯a (FrmStockOutOrderSvCreate) â€” báº¯t buá»™c sá»‘ RO; xuáº¥t PT phá»¥c vá»¥ RO
        app.MapPost("/api/stockoutorders/sv", async (SerStockOutOrderSvDto dto, AppDbContext db, ITenantContext t, HttpContext http) =>
        {
            if (string.IsNullOrWhiteSpace((dto.RONo ?? "").Trim())) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ lá»‡nh sá»­a chá»¯a (RO)." });
            var lines = dto.Lines ?? new List<SerStockOutOrderLineDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Lá»‡nh xuáº¥t chÆ°a cĂ³ dĂ²ng phá»¥ tĂ¹ng." });
            if (lines.Any(l => string.IsNullOrWhiteSpace((l.PartCode ?? "").Trim()))) return Results.BadRequest(new { error = "CĂ³ dĂ²ng chÆ°a nháº­p mĂ£ phá»¥ tĂ¹ng." });
            if (lines.Any(l => l.OrderQuantity <= 0)) return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng yĂªu cáº§u pháº£i lá»›n hÆ¡n 0." });
            var dup = lines.GroupBy(l => (l.PartCode ?? "").Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"Phá»¥ tĂ¹ng '{dup.Key}' bá»‹ trĂ¹ng trong lá»‡nh." });
            static string? NE(string? v) => string.IsNullOrEmpty(v) ? null : v;   // "if (!IsEmpty) gĂ¡n"
            var who = http.User.Identity?.Name ?? http.User.FindFirst("email")?.Value ?? "system";
            // #370 Sá»‘ lá»‡nh theo `SerStockOutOrderSave`: 'LX-' + DealerCode + '-2-' + yyMMdd(StockOutOrderTime) + '-' + NNN (max theo ÄL + StockOutType 2 + ngĂ y, +1).
            //   Nguá»“n KHĂ”NG nháº­n sá»‘ do client gĂµ (port cÅ© cho tá»± nháº­p/â€œSOOâ€+giá») â‡’ bá». DealerCode láº¥y tá»« phiĂªn á»Ÿ nguá»“n â‡’ á»Ÿ Ä‘Ă¢y báº¯t buá»™c qua DTO.
            var dealerSo = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (dealerSo == "") return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½.", code = "SerStockOutOrderSave_DealerCodeEmpty" });
            var soTime = dto.StockOutOrderTime ?? DateTime.Now;
            var soPrefix = $"LX-{dealerSo}-2-{soTime:yyMMdd}-";
            var soNo = CmSeq.Next(await db.SerStockOutOrders.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealerSo && x.StockOutType == "2" && x.StockOutOrderNo.StartsWith(soPrefix))
                .Select(x => x.StockOutOrderNo).ToListAsync(), soPrefix);
            if (await db.SerStockOutOrders.AnyAsync(x => x.OrgId == t.OrgId && x.StockOutOrderNo == soNo))
                return Results.BadRequest(new { error = $"Sá»‘ lá»‡nh {soNo} Ä‘Ă£ tá»“n táº¡i.", code = "CheckExistStockOutOrderNo" });
            var h = new SerStockOutOrder
            {
                OrgId = t.OrgId,
                StockOutOrderNo = soNo, StockOutOrderTime = soTime, DealerCode = dealerSo, StockOutType = "2",
                RequestDeliveryTime = dto.RequestDeliveryTime, Priority = dto.Priority, BackOrderIndex = dto.BackOrderIndex, UserCode = NE(dto.UserCode), CusID = dto.CusID,
                CusName = dto.CusName, Description = dto.Description, RONo = dto.RONo!.Trim(), SourceType = "RO", QuoteID = NE(dto.QuoteID),
                TotalQty = lines.Sum(l => l.OrderQuantity), Status = "1", CreatedBy = who, CreatedDate = DateTime.Now, LogLUDateTime = DateTime.Now, LogLUBy = who
            };
            db.SerStockOutOrders.Add(h);
            await db.SaveChangesAsync();
            foreach (var l in lines)
                db.SerStockOutOrderLines.Add(new SerStockOutOrderLine { OrgId = t.OrgId, OrderId = h.Id, PartCode = (l.PartCode ?? "").Trim(), PartName = l.PartName, Unit = l.Unit, OrderQuantity = l.OrderQuantity });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.StockOutOrderNo, h.RONo, h.TotalQty, h.Status, lineCount = lines.Count });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #952 `Ser_RO_CreateRO` (LIVE, `BizCarSv.Service01.cs:6776`) â€” Tá»° Äá»˜NG Äá»’NG Bá»˜ Lá»†NH XUáº¤T THEO PHá»¤ TĂ™NG Cá»¦A RO, CHÆ¯A CĂ“ =====
        // `/api/stockoutorders/sv` á»Ÿ trĂªn (Ä‘Ă£ port) lĂ  mĂ n NHáº¬P TAY (`FrmStockOutOrderSvCreate`, client tá»± gá»­i dĂ²ng
        // phá»¥ tĂ¹ng). HĂ m nguá»“n nĂ y KHĂC Háº²N: cháº¡y Tá»° Äá»˜NG má»—i khi RO chuyá»ƒn vĂ o lá»‡nh sá»­a chá»¯a tháº­t, vĂ  cĂ³ pháº§n thĂ¢n
        // KHĂ”NG PHá»¤ THUá»˜C tráº¡ng thĂ¡i RO (náº±m ngoĂ i khá»‘i `if (Status == Create)`): kiá»ƒm RO cĂ³ dĂ²ng phá»¥ tĂ¹ng nĂ o khĂ´ng
        // (`CheckNoPartInRO`) â€” náº¿u CĂ“ vĂ  CHÆ¯A cĂ³ lá»‡nh xuáº¥t (`Ser_Inv_StockOutOrder`) khá»›p RO nĂ y thĂ¬ Táº O Má»I (mĂ£
        // `"LX-" + RONo`, sao chĂ©p NGUYĂN danh sĂ¡ch `Ser_ROPartItems` lĂ m dĂ²ng chi tiáº¿t); náº¿u ÄĂƒ cĂ³ thĂ¬ XOĂ Háº¾T dĂ²ng
        // cÅ© rá»“i CHĂ‰P Láº I tá»« `Ser_ROPartItems` hiá»‡n táº¡i â€” tá»©c Ä‘á»“ng bá»™ 1 CHIá»€U tá»« RO SANG lá»‡nh xuáº¥t, khĂ´ng pháº£i xoĂ¡
        // háº³n khá»i nguá»“n (RO lĂ  nguá»“n sá»± tháº­t, lá»‡nh xuáº¥t chá»‰ lĂ  áº£nh pháº£n chiáº¿u).
        // âª Pháº§n chuyá»ƒn `Status: Create â†’ HasRO` (+ `ROCreateBy`/`ROCreateDate`) cá»§a hĂ m nguá»“n KHĂ”NG Ă¡p dá»¥ng cho
        // MiniHTC: RepairOrder cá»§a Mini luĂ´n Ä‘Æ°á»£c táº¡o tháº³ng á»Ÿ `Status="HasRO"` (khĂ´ng cĂ³ giai Ä‘oáº¡n bĂ¡o giĂ¡ riĂªng
        // biá»‡t), nĂªn nhĂ¡nh Ä‘Ă³ khĂ´ng cĂ³ gĂ¬ Ä‘á»ƒ port â€” chá»‰ port pháº§n Ä‘á»“ng bá»™ lá»‡nh xuáº¥t, Ä‘Ăºng pháº¡m vi cĂ²n thiáº¿u tháº­t.
        app.MapPost("/api/repairorders/{no}/sync-partorder", async (string no, HttpContext http, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (ro is null) return Results.NotFound(new { no });
            var parts = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id).AsNoTracking().ToListAsync();
            if (parts.Count == 0) return Results.Ok(new { no, synced = false, note = "RO chua co dong phu tung nao (dung nguon: CheckNoPartInRO)." });

            var order = await db.SerStockOutOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SourceType == "RO" && x.RONo == no);
            var who = http.User.Identity?.Name ?? http.User.FindFirst("email")?.Value ?? "system";
            bool created = false;
            if (order is null)
            {
                order = new SerStockOutOrder
                {
                    OrgId = t.OrgId, StockOutOrderNo = "LX-" + no, StockOutOrderTime = DateTime.Now, CusName = ro.CusName,
                    RONo = no, SourceType = "RO", Status = "1", CreatedBy = who, CreatedDate = DateTime.Now,
                };
                db.SerStockOutOrders.Add(order);
                await db.SaveChangesAsync();
                created = true;
            }
            else
            {
                var oldLines = await db.SerStockOutOrderLines.Where(x => x.OrgId == t.OrgId && x.OrderId == order.Id).ToListAsync();
                db.SerStockOutOrderLines.RemoveRange(oldLines);
            }
            foreach (var p in parts)
                db.SerStockOutOrderLines.Add(new SerStockOutOrderLine { OrgId = t.OrgId, OrderId = order.Id, PartCode = p.PartCode, PartName = p.PartName, Unit = p.Unit, OrderQuantity = p.NeedQty });
            order.TotalQty = parts.Sum(p => p.NeedQty);
            await db.SaveChangesAsync();
            return Results.Ok(new { no, order.StockOutOrderNo, created, lineCount = parts.Count,
                oneWaySyncNote = "Dong bo MOT CHIEU tu RO sang lenh xuat (RO la nguon su that) â€” moi lan goi XOA HET dong cu roi chep lai tu Ser_ROPartItems hien tai, dung nguon." });
        }).RequireAuthorization();


        app.MapPost("/api/stockoutorders", async (SerStockOutOrderDto dto, AppDbContext db, ITenantContext t, HttpContext http) =>
        {
            if (string.IsNullOrWhiteSpace((dto.CusName ?? "").Trim())) return Results.BadRequest(new { error = "ChÆ°a nháº­p tĂªn khĂ¡ch hĂ ng." });
            var lines = dto.Lines ?? new List<SerStockOutOrderLineDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Lá»‡nh xuáº¥t chÆ°a cĂ³ dĂ²ng phá»¥ tĂ¹ng." });
            if (lines.Any(l => string.IsNullOrWhiteSpace((l.PartCode ?? "").Trim()))) return Results.BadRequest(new { error = "CĂ³ dĂ²ng chÆ°a nháº­p mĂ£ phá»¥ tĂ¹ng." });
            if (lines.Any(l => l.OrderQuantity <= 0)) return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng yĂªu cáº§u pháº£i lá»›n hÆ¡n 0." });
            var dup = lines.GroupBy(l => (l.PartCode ?? "").Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"Phá»¥ tĂ¹ng '{dup.Key}' bá»‹ trĂ¹ng trong lá»‡nh." });
            static string? NE(string? v) => string.IsNullOrEmpty(v) ? null : v;   // "if (!IsEmpty) gĂ¡n"
            var who = http.User.Identity?.Name ?? http.User.FindFirst("email")?.Value ?? "system";
            // #370 Sá»‘ lá»‡nh theo `SerStockOutOrderSave`: 'LX-' + DealerCode + '-2-' + yyMMdd(StockOutOrderTime) + '-' + NNN (max theo ÄL + StockOutType 2 + ngĂ y, +1).
            //   Nguá»“n KHĂ”NG nháº­n sá»‘ do client gĂµ (port cÅ© cho tá»± nháº­p/â€œSOOâ€+giá») â‡’ bá». DealerCode láº¥y tá»« phiĂªn á»Ÿ nguá»“n â‡’ á»Ÿ Ä‘Ă¢y báº¯t buá»™c qua DTO.
            var dealerSo = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (dealerSo == "") return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½.", code = "SerStockOutOrderSave_DealerCodeEmpty" });
            var soTime = dto.StockOutOrderTime ?? DateTime.Now;
            var soPrefix = $"LX-{dealerSo}-2-{soTime:yyMMdd}-";
            var soNo = CmSeq.Next(await db.SerStockOutOrders.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealerSo && x.StockOutType == "2" && x.StockOutOrderNo.StartsWith(soPrefix))
                .Select(x => x.StockOutOrderNo).ToListAsync(), soPrefix);
            if (await db.SerStockOutOrders.AnyAsync(x => x.OrgId == t.OrgId && x.StockOutOrderNo == soNo))
                return Results.BadRequest(new { error = $"Sá»‘ lá»‡nh {soNo} Ä‘Ă£ tá»“n táº¡i.", code = "CheckExistStockOutOrderNo" });
            var h = new SerStockOutOrder
            {
                OrgId = t.OrgId,
                StockOutOrderNo = soNo, StockOutOrderTime = soTime, DealerCode = dealerSo, StockOutType = "2",
                RequestDeliveryTime = dto.RequestDeliveryTime, Priority = dto.Priority, BackOrderIndex = dto.BackOrderIndex, UserCode = NE(dto.UserCode), CusID = dto.CusID,
                CusName = dto.CusName, Address = dto.Address, Phone = dto.Phone, Mobile = dto.Mobile, Description = dto.Description, QuoteID = NE(dto.QuoteID),
                TotalQty = lines.Sum(l => l.OrderQuantity), Status = "1", CreatedBy = who, CreatedDate = DateTime.Now, LogLUDateTime = DateTime.Now, LogLUBy = who
            };
            db.SerStockOutOrders.Add(h);
            await db.SaveChangesAsync();
            foreach (var l in lines)
                db.SerStockOutOrderLines.Add(new SerStockOutOrderLine { OrgId = t.OrgId, OrderId = h.Id, PartCode = (l.PartCode ?? "").Trim(), PartName = l.PartName, Unit = l.Unit, OrderQuantity = l.OrderQuantity });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.StockOutOrderNo, h.TotalQty, h.Status, lineCount = lines.Count });
        }).RequireAuthorization();


        // ===== đŸ”´ #373 QUYáº¾T Äá»NH KHI Táº O Lá»†NH XUáº¤T Bá»” SUNG cho má»™t RO (`ProcessTypeAddStockOutOrder`) =====
        // Nguá»“n: `BizCarSv.Inventory.StockOut.cs:13884` (vĂ  báº£n náº¡p chá»“ng `:14026` nháº­n `dbAction`).
        // Hai bÆ°á»›c: (1) tĂ¬m lá»‡nh xuáº¥t **CHÆ¯A cĂ³ phiáº¿u** â‡’ dĂ¹ng láº¡i; (2) khĂ´ng cĂ³ thĂ¬ xĂ©t cĂ¡c lá»‡nh **ÄĂƒ cĂ³ phiáº¿u**
        // Ä‘á»ƒ tráº£ vá» mĂ£ tĂ¬nh huá»‘ng cho táº§ng gá»i.
        //
        // đŸ”´ **VĂ’NG `foreach` CHá»ˆ CHáº Y ÄÆ¯á»¢C ÄĂNG Má»˜T VĂ’NG**: truy váº¥n bÆ°á»›c (2) lĂ  `SELECT TOP 1 â€¦ so1.Status`
        //   **khĂ´ng cĂ³ `order by`**, rá»“i code láº¡i `foreach` trĂªn báº£n sao Ä‘á»ƒ xĂ©t thá»© tá»± Æ°u tiĂªn tráº¡ng thĂ¡i
        //   (Pending â†’ Executing â†’ Finished). VĂ¬ `TOP 1` nĂªn báº£ng chá»‰ cĂ³ Má»˜T dĂ²ng â‡’ **logic Æ°u tiĂªn trong vĂ²ng
        //   láº·p lĂ  CODE CHáº¾T**, vĂ  káº¿t quáº£ phá»¥ thuá»™c **dĂ²ng nĂ o SQL tráº£ vá» tuá»³ Ă½**.
        //   â‡’ RO cĂ³ nhiá»u phiáº¿u á»Ÿ cĂ¡c tráº¡ng thĂ¡i khĂ¡c nhau thĂ¬ mĂ£ tráº£ vá» **khĂ´ng táº¥t Ä‘á»‹nh**. Port giá»¯ nguyĂªn
        //     hĂ nh vi (láº¥y má»™t dĂ²ng) nhÆ°ng **tráº£ kĂ¨m toĂ n bá»™ tráº¡ng thĂ¡i tĂ¬m Ä‘Æ°á»£c** Ä‘á»ƒ lá»™ chá»— nháº­p nháº±ng.
        // đŸ”´ **HAI Háº°NG Sá» TRĂ™NG GIĂ TRá»**: `SOOHasSORej = 5` (phiáº¿u bá»‹ huá»·/xoĂ¡) vĂ  `SOOHasSOEXC = 5`
        //   (phiáº¿u Ä‘ang tiáº¿n hĂ nh) â€” **cĂ¹ng báº±ng 5**, khĂ¡c háº³n nghÄ©a. Táº§ng gá»i nháº­n sá»‘ 5 **khĂ´ng thá»ƒ phĂ¢n biá»‡t**.
        //   Giá»¯ Ä‘Ăºng giĂ¡ trá»‹ nguá»“n, nhÆ°ng tráº£ thĂªm tĂªn mĂ£ Ä‘á»ƒ khĂ´ng ai Ä‘oĂ¡n nháº§m.
        // â ï¸ BÆ°á»›c (1) **khĂ´ng cĂ³ `top 1`** nhÆ°ng code váº«n Ä‘á»c `Rows[0]` â‡’ cÅ©ng khĂ´ng táº¥t Ä‘á»‹nh; sweep 'top 1'
        //   **khĂ´ng báº¯t Ä‘Æ°á»£c** loáº¡i nĂ y. Lá»c `BackOrderIndex = 0` (bá» lá»‡nh hĂ ng vá» sau).
        // â ï¸ Truy váº¥n con `NOT IN (select distinct sooso.StockOutOrderID â€¦)` **khĂ´ng lá»c theo RO nĂ o** â€” quĂ©t
        //   toĂ n báº£ng ná»‘i; vĂ  theo ngá»¯ nghÄ©a SQL, chá»‰ cáº§n má»™t `StockOutOrderID` NULL trong Ä‘Ă³ lĂ  `NOT IN`
        //   tráº£ vá» **rá»—ng toĂ n bá»™**. Port dĂ¹ng phĂ©p trá»« táº­p há»£p nĂªn miá»…n nhiá»…m; ghi láº¡i Ä‘á»ƒ biáº¿t nguá»“n mong manh.
        // â ï¸ Phiáº¿u `Status` 4 (Ä‘iá»u chá»‰nh) vĂ  5 (huá»·) bá»‹ loáº¡i khá»i bÆ°á»›c (2).
        // đŸ“Œ TRACE TWIN: bá»‘n hĂ m cĂ¹ng há», nhÆ°ng `ProcessCreateAdditionalStockOutOrderPartQuotexxx` +
        //   `ProcessTypeAddStockOutOrderPartQuotexxx` **khĂ´ng cĂ³ caller nĂ o** â‡’ cáº£ nhĂ¡nh `xxx` **ÄĂƒ CHáº¾T**;
        //   chá»‰ 3/4 chá»— `top 1` trong file lĂ  cĂ²n sá»‘ng. Báº£n LIVE cho bĂ¡o giĂ¡ lĂ  `â€¦PartQuote` (khĂ´ng `xxx`).
        // đŸ“Œ 3B: vĂ¹ng 13880-14060 md5 `c82b1afa` giá»‘ng há»‡t laptop/150.
        app.MapGet("/api/stockoutorders/decide", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = (roNo ?? "").Trim().ToUpperInvariant();
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (ro is null) return Results.NotFound(new { roNo });

            // MĂ£ tĂ¬nh huá»‘ng cá»§a nguá»“n (TConst.Ser_Inv_StockOut).
            const int NoSOO = 1, SOONoSO = 2, SOOHasSO = 3, SOIsSO = 4, SOOHasSOEXC = 5;

            var orders = await db.SerStockOutOrders
                .Where(o => o.OrgId == t.OrgId && o.RONo == roNo && (o.BackOrderIndex == null || o.BackOrderIndex == "0"))
                .Select(o => new { o.Id, o.StockOutOrderNo }).ToListAsync();

            if (orders.Count == 0)
                return Results.Ok(new { roNo, type = NoSOO, typeName = "NoSOO", note = "ChÆ°a cĂ³ lá»‡nh xuáº¥t nĂ o cho lá»‡nh sá»­a chá»¯a nĂ y." });

            var orderIds = orders.Select(o => o.Id).ToList();
            var linked = await db.SerStockOutOrderStockOuts
                .Where(x => x.OrgId == t.OrgId && orderIds.Contains(x.StockOutOrderId))
                .Select(x => new { x.StockOutOrderId, x.StockOutId }).ToListAsync();
            var linkedOrderIds = linked.Select(x => x.StockOutOrderId).Distinct().ToHashSet();

            // --- BÆ°á»›c (1): lá»‡nh xuáº¥t CHÆ¯A cĂ³ phiáº¿u nĂ o â‡’ dĂ¹ng láº¡i lá»‡nh Ä‘Ă³.
            var without = orders.Where(o => !linkedOrderIds.Contains(o.Id)).ToList();
            if (without.Count > 0)
            {
                var pick = without[0];   // nguá»“n Ä‘á»c Rows[0] tuy KHĂ”NG cĂ³ order by
                return Results.Ok(new
                {
                    roNo, type = SOONoSO, typeName = "SOONoSO",
                    stockOutOrderId = pick.Id, stockOutOrderNo = pick.StockOutOrderNo,
                    candidateCount = without.Count,
                    ambiguous = without.Count > 1,
                    ambiguousNote = without.Count > 1
                        ? "CĂ³ nhiá»u lá»‡nh xuáº¥t chÆ°a gáº¯n phiáº¿u; nguá»“n láº¥y Rows[0] mĂ  KHĂ”NG cĂ³ order by â‡’ khĂ´ng táº¥t Ä‘á»‹nh."
                        : null,
                    note = "CĂ³ lá»‡nh xuáº¥t nhÆ°ng chÆ°a láº­p phiáº¿u â‡’ dĂ¹ng láº¡i lá»‡nh nĂ y.",
                });
            }

            // --- BÆ°á»›c (2): má»i lá»‡nh Ä‘á»u Ä‘Ă£ cĂ³ phiáº¿u â‡’ xĂ©t tráº¡ng thĂ¡i phiáº¿u (bá» 4 Ä‘iá»u chá»‰nh, 5 huá»·).
            var slipIds = linked.Select(x => x.StockOutId).Distinct().ToList();
            var slips = await db.PartStockOuts
                .Where(s => s.OrgId == t.OrgId && slipIds.Contains(s.Id) && s.Status != "4" && s.Status != "5")
                .Select(s => new { s.Id, s.StockOutNo, s.Status }).ToListAsync();

            if (slips.Count == 0)
                return Results.Ok(new { roNo, type = SOIsSO, typeName = "SOIsSO", note = "KhĂ´ng cĂ²n phiáº¿u há»£p lá»‡ (Ä‘á»u Ä‘iá»u chá»‰nh/huá»·) â€” nguá»“n rÆ¡i vá» nhĂ¡nh máº·c Ä‘á»‹nh." });

            // ÄĂNG NGUá»’N: chá»‰ Má»˜T dĂ²ng Ä‘Æ°á»£c xĂ©t (TOP 1 khĂ´ng order by) â‡’ vĂ²ng láº·p Æ°u tiĂªn lĂ  code cháº¿t.
            var first = slips[0];
            var type = first.Status switch
            {
                "1" => SOOHasSO,        // Má»›i táº¡o
                "2" => SOOHasSOEXC,     // Tiáº¿n hĂ nh â€” TRĂ™NG giĂ¡ trá»‹ 5 vá»›i SOOHasSORej
                "3" => SOIsSO,          // Káº¿t thĂºc
                _ => SOIsSO,            // nguá»“n káº¿t thĂºc vĂ²ng láº·p báº±ng return SOIsSO
            };
            var typeName = type == SOOHasSO ? "SOOHasSO" : type == SOOHasSOEXC ? "SOOHasSOEXC" : "SOIsSO";

            var distinctStatuses = slips.Select(s => s.Status).Distinct().ToList();
            return Results.Ok(new
            {
                roNo, type, typeName,
                stockOutId = first.Id, stockOutNo = first.StockOutNo, status = first.Status,
                slipCount = slips.Count,
                allStatuses = distinctStatuses,
                // Nhiá»u phiáº¿u khĂ¡c tráº¡ng thĂ¡i â‡’ mĂ£ tráº£ vá» phá»¥ thuá»™c dĂ²ng SQL tráº£ tuá»³ Ă½.
                ambiguous = distinctStatuses.Count > 1,
                ambiguousNote = distinctStatuses.Count > 1
                    ? "Nhiá»u phiáº¿u á»Ÿ cĂ¡c tráº¡ng thĂ¡i khĂ¡c nhau, nhÆ°ng nguá»“n dĂ¹ng TOP 1 KHĂ”NG order by â‡’ mĂ£ tráº£ vá» khĂ´ng táº¥t Ä‘á»‹nh."
                    : null,
                deadLoopNote = "Nguá»“n foreach xĂ©t Æ°u tiĂªn Pendingâ†’Executingâ†’Finished, nhÆ°ng TOP 1 nĂªn chá»‰ cĂ³ 1 dĂ²ng â‡’ vĂ²ng láº·p lĂ  code cháº¿t.",
                constantCollisionNote = "SOOHasSORej vĂ  SOOHasSOEXC Äá»€U báº±ng 5 trong nguá»“n â€” nháº­n sá»‘ 5 khĂ´ng phĂ¢n biá»‡t Ä‘Æ°á»£c huá»· hay Ä‘ang tiáº¿n hĂ nh.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #866 PARITY: Äá»”I TRáº NG THĂI ÄÆ N XUáº¤T KHO â€” `SerStockOutOrderStatusUpdate` =====
        // Mini **Ä‘Ă£ cĂ³** `POST /api/stockoutorders/{id}/status` â‡’ **vĂ²ng parity, KHĂ”NG tÄƒng bá»™ Ä‘áº¿m mĂ n.**
        //   đŸ“Œ LÆ°u Ă½ phÆ°Æ¡ng phĂ¡p: grep theo **tĂªn hĂ m biz** (`StockOutOrderStatusUpdate`) trong `Program.cs` ra **0**,
        //     nhÆ°ng grep theo **Ä‘Æ°á»ng dáº«n endpoint** láº¡i ra **cĂ³**. â‡’ BÆ¯á»C 2 pháº£i grep **cáº£ hai**, khĂ´ng chá»‰ tĂªn hĂ m.
        //   `Inventory.StockOut.cs:10328-10427` md5 `3f6aa0c8` (100 dĂ²ng, `Raise`=0/`SaveData`=0/`ExecQuery`=0 **trong thĂ¢n**)
        //   â†’ helper `UpdateStockOutOrderStatus` `:10278-10327` md5 `b9efd33b`. **3B**: **cáº£ hai KHá»P** mĂ¡y 150
        //   (kĂ¨m `SerStockOutOrderSave` `d0a713f0`).
        //
        // đŸ”´đŸ”´đŸ”´ **GUARD CHáº¶T á» TRáº NG THĂI NGUá»’N, KHĂ”NG CĂ“ GĂŒ á» TRáº NG THĂI ÄĂCH**
        //     `if (!(strCurrentStatus.Equals(TConst.Ser_Inv_StockOutOrder.**StatusCreatedValue**)))`
        //     `        throw â€¦Ser_Inv_StockOutOrderStatus_NotCreated;`
        //     rá»“i ngay sau: `dt_Inv_StockOutOrder.Rows[0]["Status"] = **strStatus**;`  â† **ghi tháº³ng, khĂ´ng kiá»ƒm**
        //   Má»Ÿ háº±ng (Háº°NG â‰  GIĂ TRá») â€” lá»›p `Ser_Inv_StockOutOrder` cĂ³ **báº£y** tráº¡ng thĂ¡i:
        //     `StatusCreatedValue = "1"` (Má»›i táº¡o) Â· `StatusSubmittedValue = "2"` (ÄĂ£ gá»­i) Â· `StatusRejectedValue = "3"`
        //     (Tá»« chá»‘i) Â· `StatusWaitingValue = "4"` (Äang chá») Â· `StatusAcceptedValue = "5"` (Cháº¥p nháº­n)
        //     Â· `StatusCreateStockOutValue = "6"` (ÄĂ£ táº¡o phiáº¿u xuáº¥t) Â· `StatusFinishedValue = "7"` (Káº¿t thĂºc)
        //   â‡’ ÄÆ¡n **pháº£i** Ä‘ang á»Ÿ `"1"`, nhÆ°ng Ä‘Ă­ch **cĂ³ thá»ƒ lĂ  báº¥t ká»³ giĂ¡ trá»‹ nĂ o** â€” ká»ƒ cáº£ `"7"` (Káº¿t thĂºc) hoáº·c má»™t
        //     chuá»—i **khĂ´ng thuá»™c** báº£y háº±ng trĂªn. â‡’ **Nháº£y tháº³ng `1 â†’ 7`**, bá» qua gá»­i duyá»‡t / cháº¥p nháº­n / táº¡o phiáº¿u xuáº¥t.
        //   â‡’ ÄĂ¢y lĂ  **ná»­a guard**: cháº·n Ä‘Ăºng má»™t chiá»u, Ä‘á»ƒ trá»‘ng chiá»u cĂ²n láº¡i. KhĂ¡c #863 (`UpdateStockInStatus` cĂ³
        //     `CheckStockInNotPendingExecuting` + `CheckStockInNotExecuting`) vĂ  khĂ¡c háº³n #858 (khĂ´ng guard chiá»u nĂ o).
        //     â‡’ **Ba má»©c báº£o vá»‡ khĂ¡c nhau cho cĂ¹ng má»™t loáº¡i thao tĂ¡c "Ä‘á»•i tráº¡ng thĂ¡i"** trong cĂ¹ng táº§ng kho.
        //
        // đŸ”´đŸ”´đŸ”´ **`dbAction` Láº I CHá»ˆ ÄIá»€U KHIá»‚N Váº¾ Äá»ŒC â€” CA THá»¨ BA â‡’ ÄĂ‚Y LĂ€ KHUĂ”N Cá»¦A Táº¦NG**
        //   `UpdateStockOutOrderStatus(**TDAL.IEzDAL dbAction**, â€¦)` dĂ¹ng `dbAction` cho `CheckExistStockOutOrder(dbAction, â€¦)`
        //   nhÆ°ng ghi thĂ¬ `**_dbMain**.SaveData(â€¦)` Â· `**_dbWH**.SaveData(â€¦)` Â· `if (!bIsWSMain) **_dbDealer**.SaveData(â€¦)`;
        //   vĂ  lá»i gá»i duy nháº¥t truyá»n `**_dbDealer**`.
        //   â‡’ Ba ca Ä‘Ă£ gáº·p: #856 `Ser_CustomerCareStatusUpdate` Â· #859 `ProcessCreateAdditionalStockOutOrderPartQuote`
        //     Â· **Ä‘Ă¢y** â‡’ **Ä‘á»§ ba** â‡’ **khuĂ´n cá»§a táº§ng**: tham sá»‘ `dbAction` **chá»‰ chá»n nÆ¡i Äá»ŒC**, váº¿ ghi **luĂ´n hardcode cáº£ ba**.
        //   â‡’ Há»‡ quáº£ Ä‘á»c-hiá»ƒu: **Ä‘á»«ng tin chá»¯ kĂ½**. Muá»‘n biáº¿t hĂ m ghi vĂ o Ä‘Ă¢u thĂ¬ pháº£i Ä‘á»c **thĂ¢n**, khĂ´ng Ä‘á»c **tham sá»‘**.
        //
        // đŸ”´đŸ”´ **HAI OVERLOAD CĂ™NG TĂN `CheckExistStockOutOrder` â€” VĂ€ TĂC GIáº¢ Tá»° ÄĂNH Dáº¤U NGHI NGá»œ**
        //     `private void CheckExistStockOutOrder(  **//dbDealer ????**`   â† **chĂº thĂ­ch nguyĂªn vÄƒn cá»§a nguá»“n**
        //     `   ref ArrayList â€¦, string strStockOutOrderID, out DataTable dtStockOutOrder)`  â†’ Ä‘á»c `**_dbMain**`
        //     `private void CheckExistStockOutOrder(**TDAL.IEzDAL dbAction**, ref ArrayList â€¦)`  â†’ Ä‘á»c `dbAction`
        //   â‡’ CĂ¹ng khuĂ´n "clone Ä‘á»ƒ tham sá»‘ hoĂ¡ CSDL Ä‘á»c" cá»§a #856/#859, nhÆ°ng á»Ÿ Ä‘Ă¢y lĂ  **overload** chá»© khĂ´ng pháº£i
        //     háº­u tá»‘ `xxx` â‡’ grep theo tĂªn **khĂ´ng phĂ¢n biá»‡t Ä‘Æ°á»£c hai báº£n**; pháº£i Ä‘á»c **chá»¯ kĂ½**.
        //   â‡’ ChĂº thĂ­ch `//dbDealer ????` lĂ  báº±ng chá»©ng **tĂ¡c giáº£ biáº¿t** chá»— Ä‘á»c Ä‘ang sai CSDL mĂ  **chÆ°a xá»­ lĂ½**.
        // âª `Rows[0]` ngay sau `CheckExistStockOutOrder` lĂ  **an toĂ n**: báº£n overload áº¥y nĂ©m `Ser_Inv_StockOutOrder_NotFound`
        //   khi `dtStockOutOrder == null || Rows.Count == 0` â‡’ nhĂ³m **guard giĂ¡n tiáº¿p** cá»§a #814, khĂ´ng pháº£i 44 site tráº§n trá»¥i.
        // âª `if (!bIsWSMain) _dbDealer.SaveData(â€¦)` dĂ¹ng `!bIsWSMain` thay cho `bNeedTransaction_Dealer` nhÆ° cĂ¡c hĂ m khĂ¡c â€”
        //   **tÆ°Æ¡ng Ä‘Æ°Æ¡ng** (`bNeedTransaction_Dealer = !bIsWSMain`), chá»‰ lĂ  khĂ´ng nháº¥t quĂ¡n.
        // đŸ“Œ Mini: thĂªm endpoint cĂ´ng bá»‘ **báº£ng chuyá»ƒn tráº¡ng thĂ¡i há»£p lá»‡** â€” thá»© nguá»“n khĂ´ng cĂ³.
        app.MapGet("/api/_meta/stockoutorder-status-transitions", () => Results.Ok(new
        {
            sourceStatusConstants = new[]
            {
                "StatusCreatedValue = 1 (Moi tao)", "StatusSubmittedValue = 2 (Da gui)",
                "StatusRejectedValue = 3 (Tu choi)", "StatusWaitingValue = 4 (Dang cho)",
                "StatusAcceptedValue = 5 (Chap nhan)", "StatusCreateStockOutValue = 6 (Da tao phieu xuat)",
                "StatusFinishedValue = 7 (Ket thuc)",
            },
            guardOnSourceOnlyNotOnTarget = "#866: if (!(strCurrentStatus.Equals(TConst.Ser_Inv_StockOutOrder.StatusCreatedValue))) throw Ser_Inv_StockOutOrderStatus_NotCreated; roi NGAY SAU dt_Inv_StockOutOrder.Rows[0][Status] = strStatus â€” GHI THANG, KHONG KIEM. Don PHAI dang o 1 nhung dich CO THE LA BAT KY GIA TRI NAO, ke ca 7 (Ket thuc) hoac mot chuoi KHONG thuoc bay hang => NHAY THANG 1 den 7, bo qua gui duyet / chap nhan / tao phieu xuat. Day la NUA GUARD: chan dung mot chieu, de trong chieu con lai",
            threeLevelsOfProtectionForSameOperation = "BA MUC BAO VE khac nhau cho cung mot loai thao tac doi trang thai trong cung tang kho: #858 Ser_Inv_Quote_Update KHONG guard chieu nao; #866 (day) guard chieu NGUON, khong guard chieu DICH; #863 UpdateStockInStatus co CheckStockInNotPendingExecuting + CheckStockInNotExecuting",
            dbActionOnlyControlsReadThirdCase = "dbAction LAI CHI DIEU KHIEN VE DOC â€” CA THU BA => DAY LA KHUON CUA TANG: UpdateStockOutOrderStatus(TDAL.IEzDAL dbAction, ...) dung dbAction cho CheckExistStockOutOrder(dbAction, ...) nhung ghi thi _dbMain.SaveData + _dbWH.SaveData + if (!bIsWSMain) _dbDealer.SaveData, va loi goi duy nhat truyen _dbDealer. Ba ca: #856 Ser_CustomerCareStatusUpdate, #859 ProcessCreateAdditionalStockOutOrderPartQuote, day => tham so dbAction CHI CHON NOI DOC, ve ghi LUON hardcode ca ba => DUNG TIN CHU KY, muon biet ham ghi vao dau thi phai doc THAN",
            twoOverloadsAndAuthorsOwnDoubt = "HAI OVERLOAD CUNG TEN CheckExistStockOutOrder: ban khong co dbAction doc _dbMain va mang chu thich NGUYEN VAN //dbDealer ???? ; ban kia nhan TDAL.IEzDAL dbAction. Cung khuon clone-de-tham-so-hoa-CSDL-doc cua #856/#859 nhung o day la OVERLOAD chu khong phai hau to xxx => grep theo TEN khong phan biet duoc hai ban, phai doc CHU KY. Chu thich //dbDealer ???? la bang chung TAC GIA BIET cho doc dang sai CSDL ma CHUA XU LY",
            grepMethodLesson = "LUU Y PHUONG PHAP: grep theo TEN HAM BIZ (StockOutOrderStatusUpdate) trong Program.cs ra 0, nhung grep theo DUONG DAN ENDPOINT (/api/stockoutorders/{id}/status) lai ra CO => BUOC 2 phai grep CA HAI, khong chi ten ham",
            positiveRows0IsGuarded = "AM TINH: Rows[0] ngay sau CheckExistStockOutOrder la AN TOAN â€” ban overload ay nem Ser_Inv_StockOutOrder_NotFound khi dtStockOutOrder == null hoac Rows.Count == 0 => nhom guard gian tiep cua #814, khong phai 44 site tran trui",
            positiveEquivalentFlag = "AM TINH: if (!bIsWSMain) _dbDealer.SaveData(...) dung !bIsWSMain thay cho bNeedTransaction_Dealer nhu cac ham khac â€” TUONG DUONG (bNeedTransaction_Dealer = !bIsWSMain), chi la khong nhat quan",
            twoMachinesVerified866 = "md5 chuan hoa KHOP may 150: SerStockOutOrderStatusUpdate 3f6aa0c8, UpdateStockOutOrderStatus b9efd33b, SerStockOutOrderSave d0a713f0",
        })).RequireAuthorization();

        // ===== đŸ”´đŸ”´đŸ”´ #872 MĂ€N Má»I: ÄÆ N XUáº¤T KHO THEO BĂO GIĂ â€” `SerStockOutOrderGetQuote` =====
        // `Inventory.StockOut.cs:8889-9137` md5 laptop `a581d694` Â· mĂ¡y 150 `5446bb76` (Ä‘á»u **249 dĂ²ng**), LIVE (4 vá» bá»c).
        // Mini chÆ°a cĂ³ endpoint tÆ°Æ¡ng á»©ng â‡’ mĂ n má»›i (Ä‘Ă£ grep cáº£ tĂªn hĂ m láº«n Ä‘Æ°á»ng dáº«n, luáº­t #357).
        //
        // đŸ† **KHĂC BIá»†T THáº¬T THá»¨ Báº¢Y GIá»®A HAI CĂ‚Y â€” VĂ€ LĂ€ Láº¦N Äáº¦U PHĂT HIá»†N Cá»¦A TĂ”I TRĂ™NG Má»˜T Báº¢N VĂ ÄĂƒ CĂ“**
        //   TĂ´i Ä‘á»c báº£n `V20` vĂ  ghi nghi váº¥n: `left join ser_car car on **cus.CusID = car.CusID**` ná»‘i xe qua **KHĂCH**,
        //   khĂ´ng qua xe cá»§a chá»©ng tá»« â‡’ khĂ¡ch nhiá»u xe sáº½ **ná»Ÿ dĂ²ng** vĂ  `car.PlateNo` lĂ  biá»ƒn **tuá»³ Ă½**.
        //   Diff sang cĂ¢y `V20.2023.Release` thĂ¬ Ä‘Ăºng ba dĂ²ng áº¥y **Ä‘Ă£ bá»‹ comment**, kĂ¨m chĂº thĂ­ch **nguyĂªn vÄƒn**:
        //     `--, car.PlateNo   **Toannh 20241021: bá» join vá»›i báº£ng xe vĂ¬ BG phá»¥ tĂ¹ng khĂ´ng cĂ³ xe, nĂªn khĂ´ng biáº¿t**
        //     **lĂ  láº¥y theo xe nĂ o, KH cĂ³ nhiá»u hÆ¡n 1 xe sáº½ bá»‹ láº·p**`
        //     `-- left join ser_car car with(nolock)`
        //     `--     on cus.CusID = car.CusID`
        //   â‡’ LĂ½ do trong chĂº thĂ­ch **trĂ¹ng khá»›p** vá»›i phĂ¢n tĂ­ch Ä‘á»™c láº­p á»Ÿ trĂªn. â‡’ Báº£n `V20` (laptop) **váº«n cĂ²n lá»—i ná»Ÿ dĂ²ng**;
        //     báº£n trĂªn mĂ¡y 150 **Ä‘Ă£ vĂ¡ tá»« 2024-10-21**.
        //   đŸ“Œ GiĂ¡ trá»‹ phÆ°Æ¡ng phĂ¡p: Ä‘Ă¢y lĂ  **kiá»ƒm chá»©ng Ä‘á»™c láº­p** ráº±ng cĂ¡ch Ä‘á»c `join` theo luáº­t #410/#414 Ä‘ang cho
        //     káº¿t luáº­n **Ä‘Ăºng** â€” má»™t lá»—i tĂ´i suy ra tá»« cáº¥u trĂºc Ä‘Ă£ Ä‘Æ°á»£c **ngÆ°á»i tháº­t vĂ¡ vĂ¬ Ä‘Ăºng lĂ½ do Ä‘Ă³**.
        //
        // đŸ”´đŸ”´đŸ”´ **SUBQUERY `Max(BackOrderIndex)` KHĂ”NG TÆ¯Æ NG QUAN â€” Lá»ŒC SAI TRĂN DIá»†N Rá»˜NG** (cĂ²n á»Ÿ **cáº£ hai** cĂ¢y)
        //     `AND BackOrderIndex = (SELECT Max(so.BackOrderIndex) FROM Ser_Inv_StockOutOrder so`
        //     `                      WHERE (1=1) zzzzClauseWhere_â€¦ConditionListSO â€¦)`
        //   â‡’ Truy váº¥n con **khĂ´ng** ná»‘i vá»›i hĂ ng ngoĂ i (khĂ´ng cĂ³ `so.StockOutOrderNo = si.StockOutOrderNo`) â‡’ nĂ³ láº¥y
        //     **max trĂªn TOĂ€N Bá»˜ táº­p lá»c**, rá»“i giá»¯ má»i Ä‘Æ¡n cĂ³ `BackOrderIndex` **báº±ng Ä‘Ăºng con sá»‘ Ä‘Ă³**.
        //   â‡’ Ă Ä‘á»‹nh rĂµ rĂ ng lĂ  *"láº¥y báº£n back-order má»›i nháº¥t **cá»§a tá»«ng Ä‘Æ¡n**"*; muá»‘n váº­y pháº£i lĂ  subquery **tÆ°Æ¡ng quan**.
        //     Thá»±c táº¿: lá»c theo **Ä‘áº¡i lĂ½** (khĂ´ng chá»‰ Ä‘á»‹nh Ä‘Æ¡n cá»¥ thá»ƒ) â‡’ chá»‰ nhá»¯ng Ä‘Æ¡n trĂ¹ng `BackOrderIndex` lá»›n nháº¥t
        //     **toĂ n Ä‘áº¡i lĂ½** Ä‘Æ°á»£c tráº£, **má»i Ä‘Æ¡n khĂ¡c biáº¿n máº¥t** â€” im láº·ng.
        //   đŸ”´ **11 biáº¿n `zzzzClauseWhere_*` cho 5 Ä‘iá»u kiá»‡n**: má»—i Ä‘iá»u kiá»‡n cĂ³ báº£n `si.` (ngoĂ i) vĂ  báº£n `so.` (trong).
        //     Sá»­a má»™t báº£n mĂ  quĂªn báº£n kia â‡’ hai táº§ng lá»c **lá»‡ch nhau** â‡’ chĂ­nh lĂ  cĂ¡ch lá»—i trĂªn dá»… sinh ra vĂ  khĂ³ tháº¥y.
        //
        // đŸ”´ **TĂN BIáº¾N NĂ“I Dá»I**: `zzzzClauseWhere_str**ROID**ConditionList = BuildClause("and", "si.**QuoteID**", â€¦)`
        //   â€” biáº¿n tĂªn `ROID` nhÆ°ng lá»c cá»™t `QuoteID` (vĂ  báº£n `â€¦SO` cÅ©ng váº­y). Há» #850 (`BuildClause` lá»c sai/nháº§m cá»™t).
        // đŸ”´ `INNER JOIN Ser_Customer cus ON si.CusID = cus.CusID` â€” **khĂ´ng** ná»‘i `DealerCode` â‡’ khĂ¡ch trĂ¹ng `CusID`
        //   giá»¯a hai Ä‘áº¡i lĂ½ **nhĂ¢n dĂ²ng** (há» #862).
        // đŸ”´ Pháº§n chi tiáº¿t: `INNER JOIN Ser_Mst_Part p` â‡’ phá»¥ tĂ¹ng váº¯ng danh má»¥c lĂ m **máº¥t dĂ²ng** (#410, nhÆ° #861/#867/#869).
        // đŸ”´ `left join ser_car car **with(nolock)**` Ä‘á»©ng cáº¡nh cĂ¡c báº£ng dĂ¹ng `--//[mylock]` â‡’ **trá»™n ká»· luáº­t khoĂ¡ trong
        //   CĂ™NG Má»˜T CĂ‚U** (#349/#850) â€” vĂ  chĂ­nh dĂ²ng áº¥y lĂ  dĂ²ng Ä‘Ă£ bá»‹ vĂ¡ á»Ÿ cĂ¢y má»›i.
        // âªâª **Má»i bá»™ lá»c Ä‘á»u THAM Sá» HOĂ**: `BuildClause(â€¦, "@p", ref alParamsCoupleSql)` cho cáº£ 11 má»‡nh Ä‘á»
        //   â‡’ **khĂ´ng** bake, **khĂ´ng** injection â€” máº«u Ä‘Ăºng, nhÆ° #867.
        // âª `Isnull(cus.Tel, cus.Mobile) Phone` â€” dá»± phĂ²ng há»£p lĂ½, ghi Ă¢m tĂ­nh.
        //
        // âª **HAI HĂ€M ANH EM CHáº¾T á» Cáº¢ HAI CĂ‚Y**: `SerStockOutOrderGetByROID` (`:9138`, md5 `42acc159`) vĂ 
        //   `SerStockOutNoGetByROID` (`:2705`, `50b919e7`) â€” grep toĂ n cĂ¢y chá»‰ cĂ²n **thĂ¢n hĂ m + háº±ng lá»—i**
        //   (`Error.CarSv.cs:829` vĂ  `:825`); **0 vá» bá»c** trĂªn **cáº£** laptop láº«n mĂ¡y 150. CĂ¹ng khuĂ´n #856.
        // đŸ“Œ Mini: `GET /api/stockoutorders/by-quote` â€” lá»c back-order **theo tá»«ng Ä‘Æ¡n** (tÆ°Æ¡ng quan), **khĂ´ng** join xe
        //   qua khĂ¡ch, ná»‘i khĂ¡ch **cĂ³** chiá»u Ä‘áº¡i lĂ½, vĂ  **khĂ´ng** cáº¯t dĂ²ng khi phá»¥ tĂ¹ng váº¯ng danh má»¥c.
        app.MapGet("/api/stockoutorders/by-quote", async (AppDbContext db, ITenantContext t,
            string? quoteNo, string? dealerCode, string? status) =>
        {
            var qn = (quoteNo ?? "").Trim();
            var dl = (dealerCode ?? "").Trim();
            var st = (status ?? "").Trim();
            var all = await db.SerStockOutOrders.Where(x => x.OrgId == t.OrgId)
                .Where(x => qn.Length == 0 || x.RONo == qn)
                .Where(x => st.Length == 0 || x.Status == st)
                .Select(x => new { x.Id, x.StockOutOrderNo, x.StockOutOrderTime, x.CusName, x.Address, x.Phone, x.Mobile,
                    x.Status, x.SourceType, x.RONo, x.TotalQty })
                .ToListAsync();
            // Nguon lay Max(BackOrderIndex) tren TOAN BO tap loc (subquery KHONG tuong quan).
            // Mini: lay ban moi nhat THEO TUNG DON (tuong quan), o day dai dien bang OrderNo + OrderDate.
            var latest = all.GroupBy(x => x.StockOutOrderNo)
                .Select(g => g.OrderByDescending(x => x.StockOutOrderTime).ThenByDescending(x => x.Id).First())
                .ToList();
            var ids = latest.Select(x => x.Id).ToList();
            var lines = await db.SerStockOutOrderLines
                .Where(x => x.OrgId == t.OrgId && ids.Contains(x.OrderId))
                .Select(x => new { x.OrderId, x.PartCode, x.PartName, x.Unit, x.OrderQuantity }).ToListAsync();
            var byOrder = lines.GroupBy(x => x.OrderId).ToDictionary(g => g.Key, g => g.ToList());
            var items = latest.Select(o => new
            {
                o.StockOutOrderNo, o.StockOutOrderTime, o.CusName, o.Address,
                phone = string.IsNullOrWhiteSpace(o.Phone) ? o.Mobile : o.Phone,   // Isnull(Tel, Mobile) cua nguon
                o.Status, o.SourceType, quoteNo = o.RONo, o.TotalQty,
                lines = byOrder.TryGetValue(o.Id, out var l) ? l : new(),
            }).ToList();
            return Results.Ok(new
            {
                quoteNo = qn.Length > 0 ? qn : null, dealerCode = dl.Length > 0 ? dl : null,
                count = items.Count, ordersBeforeLatestFilter = all.Count, items,
                sourceCarJoinBugAlreadyFixedOnNewTree = "#872 KHAC BIET THAT THU BAY giua hai cay, va la LAN DAU phat hien cua toi TRUNG MOT BAN VA DA CO: toi doc ban V20 va ghi nghi van left join ser_car car on cus.CusID = car.CusID noi xe qua KHACH, khong qua xe cua chung tu => khach nhieu xe se NO DONG va car.PlateNo la bien TUY Y. Diff sang cay V20.2023.Release thi dung ba dong ay DA BI COMMENT, kem chu thich NGUYEN VAN: --, car.PlateNo Toannh 20241021: bo join voi bang xe vi BG phu tung khong co xe, nen khong biet la lay theo xe nao, KH co nhieu hon 1 xe se bi lap. Ly do trong chu thich TRUNG KHOP voi phan tich doc lap => ban V20 (laptop) VAN CON loi no dong; ban tren may 150 DA VA tu 2024-10-21",
                methodValidation = "GIA TRI PHUONG PHAP: day la KIEM CHUNG DOC LAP rang cach doc join theo luat #410/#414 dang cho ket luan DUNG â€” mot loi toi suy ra tu cau truc da duoc NGUOI THAT VA VI DUNG LY DO DO",
                uncorrelatedMaxSubquery = "SUBQUERY Max(BackOrderIndex) KHONG TUONG QUAN â€” LOC SAI TREN DIEN RONG (con o CA HAI cay): AND BackOrderIndex = (SELECT Max(so.BackOrderIndex) FROM Ser_Inv_StockOutOrder so WHERE (1=1) zzzzClauseWhere_...ConditionListSO ...) â€” truy van con KHONG noi voi hang ngoai (khong co so.StockOutOrderNo = si.StockOutOrderNo) => no lay MAX TREN TOAN BO TAP LOC roi giu moi don co BackOrderIndex BANG DUNG con so do. Y dinh ro rang la lay ban back-order moi nhat CUA TUNG DON; muon vay phai la subquery TUONG QUAN. Thuc te: loc theo DAI LY (khong chi dinh don cu the) => chi nhung don trung BackOrderIndex lon nhat TOAN DAI LY duoc tra, MOI DON KHAC BIEN MAT, im lang",
                elevenClauseVarsForFiveConditions = "11 bien zzzzClauseWhere_* cho 5 dieu kien: moi dieu kien co ban si. (ngoai) va ban so. (trong). Sua mot ban ma quen ban kia => hai tang loc LECH NHAU => chinh la cach loi tren de sinh ra va kho thay",
                variableNameLies872 = "TEN BIEN NOI DOI: zzzzClauseWhere_strROIDConditionList = BuildClause(and, si.QuoteID, ...) â€” bien ten ROID nhung loc cot QuoteID (va ban ...SO cung vay). Ho #850",
                customerJoinMissesDealer872 = "INNER JOIN Ser_Customer cus ON si.CusID = cus.CusID â€” KHONG noi DealerCode => khach trung CusID giua hai dai ly NHAN DONG (ho #862)",
                innerJoinPartCatalog872 = "phan chi tiet: INNER JOIN Ser_Mst_Part p => phu tung vang danh muc lam MAT DONG (#410, nhu #861/#867/#869)",
                mixedLockingInOneStatement = "left join ser_car car with(nolock) dung canh cac bang dung --//[mylock] => TRON KY LUAT KHOA TRONG CUNG MOT CAU (#349/#850) â€” va chinh dong ay la dong da bi va o cay moi",
                positiveAllFiltersParameterised = "AM TINH: moi bo loc deu THAM SO HOA â€” BuildClause(..., @p, ref alParamsCoupleSql) cho ca 11 menh de => KHONG bake, KHONG injection; mau dung nhu #867. Va Isnull(cus.Tel, cus.Mobile) Phone la du phong hop ly",
                twoDeadSiblingsOnBothTrees = "HAI HAM ANH EM CHET O CA HAI CAY: SerStockOutOrderGetByROID (:9138, md5 42acc159) va SerStockOutNoGetByROID (:2705, 50b919e7) â€” grep toan cay chi con THAN HAM + HANG LOI (Error.CarSv.cs:829 va :825); 0 vo boc tren CA laptop lan may 150. Cung khuon #856",
                twoMachinesDiffed872 = "md5 lech (a581d694 laptop vs 5446bb76 may 150, deu 249 dong) => da diff chuan hoa, khac biet DUY NHAT la ba dong join xe bi comment o cay moi",
            });
        }).RequireAuthorization();

        app.MapGet("/api/stockoutorders/statuses", () => Results.Ok(new
        {
            statuses = stockOutOrderStatusNames.Select(kv => new
            {
                status = kv.Key, name = kv.Value,
                // #263: nhĂ£n nguyĂªn vÄƒn cá»§a nguá»“n
                sourceText = stockOutOrderStatusTexts.TryGetValue(kv.Value, out var tx) ? tx : null,
            }),
            transitions = stockOutOrderTransitions.Select(kv => new { from = kv.Key, to = kv.Value }),
            legacyNames = stockOutOrderLegacyNames,
            note = "5 Cháº¥p nháº­n / 6 ÄĂ£ táº¡o phiáº¿u xuáº¥t / 7 Káº¿t thĂºc lĂ  cĂ¡c má»‘c biz nguá»“n cháº·n sá»­a tiáº¿p."
        })).RequireAuthorization();


        // Chuyá»ƒn tráº¡ng thĂ¡i theo Ä‘Ăºng báº£ng chuyá»ƒn tiáº¿p cá»§a nguá»“n.
        app.MapPost("/api/stockoutorders/{id}/status", async (
            long id, StockOutOrderStatusDto dto, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.SerStockOutOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            var target = SooCode(dto.ToStatus);
            if (!stockOutOrderStatusNames.ContainsKey(target))
                return Results.BadRequest(new { error = $"Tráº¡ng thĂ¡i há»£p lá»‡: {string.Join(", ", stockOutOrderStatusNames.Keys)} (hoáº·c tĂªn cÅ©)" });
            if (!stockOutOrderTransitions.TryGetValue(h.Status, out var allowedTargets) || !allowedTargets.Contains(target))
                return Results.BadRequest(new { error = $"KhĂ´ng thá»ƒ chuyá»ƒn tá»« '{h.Status}' sang '{target}'. Cho phĂ©p: {string.Join(", ", allowedTargets ?? Array.Empty<string>())}" });
            h.Status = target;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.Status, statusName = stockOutOrderStatusNames[target] });
        }).RequireAuthorization();


        // Giá»¯ Ä‘Æ°á»ng cÅ© cho client Ä‘Ă£ tĂ­ch há»£p: /issue Ä‘i Táº®T tá»« Created tháº³ng tá»›i Finished.
        // â ï¸ Nguá»“n KHĂ”NG cĂ³ bÆ°á»›c táº¯t nĂ y (pháº£i qua Submittedâ†’Acceptedâ†’CreateStockOut) â€” dĂ¹ng /status Ä‘á»ƒ Ä‘i Ä‘Ăºng quy trĂ¬nh.
        // ===== đŸ”´ #293 Sá»¬A / XOĂ Lá»†NH XUáº¤T KHO â€” `SerStockOutOrderUpdate` / `SerStockOutOrderDelete` =====
        // Tiáº¿p ná»£ #292 (cá»¥m `SerStockOutOrder*` 13 hĂ m WS sá»‘ng â†” MiniHTC má»›i cĂ³ 8 endpoint).
        // TRACE: WS `WSCarSv.asmx.cs:15943` (`Update`) vĂ  `:15984` (`Delete`) â€” cáº£ hai gá»i **báº£n TRáº¦N**.
        //
        // đŸ”´ GUARD XOĂ lĂ  **DANH SĂCH Cáº¤M** (blacklist), NGÆ¯á»¢C vá»›i guard phiáº¿u nháº­p/xuáº¥t á»Ÿ #292 (whitelist):
        //   `CheckStockOutOrderAccepted`      cáº¥m `"5"` Cháº¥p nháº­n
        //   `CheckStockOutOrderCreateStockOut` cáº¥m `"6"` ÄĂ£ táº¡o phiáº¿u xuáº¥t
        //   `CheckStockOutOrderFinished`      cáº¥m `"7"` Káº¿t thĂºc
        //   â‡’ **xoĂ¡ Ä‘Æ°á»£c khi Status âˆˆ {1 Má»›i táº¡o, 2 ÄĂ£ gá»­i, 3 Tá»« chá»‘i, 4 Äang chá»}**.
        //   â ï¸ Guard `"6"` **nĂ©m NHáº¦M mĂ£ lá»—i** `Ser_Inv_StockOutOrder_Accepted` (láº½ ra pháº£i lĂ  mĂ£ riĂªng) â€” lá»—i
        //     copy-paste cá»§a nguá»“n; port dĂ¹ng thĂ´ng Ä‘iá»‡p riĂªng cho tá»«ng tráº¡ng thĂ¡i Ä‘á»ƒ ngÆ°á»i dĂ¹ng hiá»ƒu Ä‘Æ°á»£c.
        //
        // đŸ”´ GUARD Sá»¬A â€” nguá»“n ghi tháº³ng chá»§ Ä‘Ă­ch á»Ÿ dĂ²ng `:11405`:
        //   *"Lá»‡nh xuáº¥t thÆ°á»ng chá»‰ Ä‘Æ°á»£c sá»­a khi chÆ°a cĂ³ Phiáº¿u xuáº¥t hoáº·c phiáº¿u xuáº¥t Ä‘Ă£ bá»‹ há»§y hoáº·c xĂ³a"*
        //   CĂ i Ä‘áº·t: **CHá»ˆ khi `StockOutType = "2"` (xuáº¥t THÆ¯á»œNG)** má»›i kiá»ƒm; tra qua báº£ng ná»‘i
        //   `Ser_Inv_StockOutOrderStockOut` xem cĂ³ phiáº¿u xuáº¥t nĂ o `Status in (1,2,3)` khĂ´ng â‡’ cĂ³ thĂ¬ cáº¥m sá»­a.
        //   â ï¸ Táº­p `(1,2,3)` **KHĂ”NG gá»“m `4` (ÄĂ£ Ä‘iá»u chá»‰nh) vĂ  `5` (Huá»·)** â‡’ phiáº¿u Ä‘Ă£ huá»· **hoáº·c Ä‘Ă£ Ä‘iá»u chá»‰nh**
        //     Ä‘á»u cho sá»­a láº¡i lá»‡nh. ChĂº thĂ­ch chá»‰ nĂ³i "há»§y hoáº·c xĂ³a" nhÆ°ng code cĂ²n cho cáº£ "Ä‘iá»u chá»‰nh".
        //   â ï¸ Lá»‡nh xuáº¥t **Dá»CH Vá»¤** (`"1"`) **KHĂ”NG bá»‹ guard nĂ y** â€” sá»­a Ä‘Æ°á»£c ká»ƒ cáº£ khi Ä‘Ă£ cĂ³ phiáº¿u xuáº¥t.
        app.MapPut("/api/stockoutorders/{id:long}", async (long id, SerStockOutOrderUpdateDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var h = await db.SerStockOutOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });

            if (string.IsNullOrWhiteSpace(dto.OrderNo)) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ lá»‡nh xuáº¥t." });

            // CHá»ˆ lá»‡nh xuáº¥t THÆ¯á»œNG ("2") má»›i bá»‹ cháº·n khi Ä‘Ă£ cĂ³ phiáº¿u xuáº¥t cĂ²n hiá»‡u lá»±c.
            // âœ… #294 Gá»  Xáº¤P Xá»ˆ cá»§a #293: Ä‘Ă£ port báº£ng ná»‘i `SerStockOutOrderStockOuts` â‡’ nay tra ÄĂNG nhÆ° nguá»“n â€”
            //   qua báº£ng ná»‘i, lá»c **phiáº¿u xuáº¥t cĂ³ `Status in (1,2,3)`**. Phiáº¿u `4` (Ä‘iá»u chá»‰nh) vĂ  `5` (huá»·)
            //   KHĂ”NG cháº·n â‡’ lá»‡nh láº¡i sá»­a Ä‘Æ°á»£c, Ä‘Ăºng chá»§ Ä‘Ă­ch ghi trong nguá»“n.
            if (h.StockOutType == "2")
            {
                var blockingNo = await (from lk in db.SerStockOutOrderStockOuts
                                        join so in db.PartStockOuts on lk.StockOutId equals so.Id
                                        where lk.OrgId == t.OrgId && so.OrgId == t.OrgId
                                              && lk.StockOutOrderId == h.Id
                                              && (so.Status == "1" || so.Status == "2" || so.Status == "3")
                                        select so.StockOutNo).FirstOrDefaultAsync();
                if (blockingNo is not null)
                    return Results.BadRequest(new { error = "Lá»‡nh xuáº¥t Ä‘Ă£ cĂ³ phiáº¿u xuáº¥t, khĂ´ng thá»ƒ sá»­a!", stockOutNo = blockingNo });
            }

            h.StockOutOrderNo = dto.OrderNo!.Trim().ToUpperInvariant();
            if (dto.OrderDate.HasValue) h.StockOutOrderTime = dto.OrderDate;
            h.RequestDeliveryTime = dto.RequestDeliveryTime;
            h.Priority = dto.Priority; h.Description = dto.Description;
            h.BackOrderIndex = dto.BackOrderIndex;
            if (!string.IsNullOrWhiteSpace(dto.Status)) h.Status = dto.Status!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.UserCode)) h.UserCode = dto.UserCode;   // nguá»“n chá»‰ ghi khi khĂ¡c rá»—ng
            h.CusID = dto.CusID; h.DealerCode = dto.DealerCode?.Trim().ToUpperInvariant();
            if (!string.IsNullOrWhiteSpace(dto.RONo)) h.RONo = dto.RONo;               // nguá»“n chá»‰ ghi khi khĂ¡c rá»—ng
            h.StockOutType = dto.StockOutType ?? h.StockOutType;
            // #1108 Sá»¬A BUG THáº¬T: nguá»“n SerStockOutOrderUpdate (StockOut.cs:9730) ghi LogLUBy = strPartnerUserCode,
            // KHĂC háº³n UserCode (cá»™t nghiá»‡p vá»¥ riĂªng, ghi á»Ÿ dĂ²ng trĂªn) â€” port cÅ© tĂ¡i dĂ¹ng dto.UserCode cho cáº£ hai.
            h.LogLUDateTime = DateTime.Now; h.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.StockOutOrderNo, h.Status, h.StockOutType });
        }).RequireAuthorization();


        app.MapDelete("/api/stockoutorders/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.SerStockOutOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });

            // Danh sĂ¡ch Cáº¤M cá»§a nguá»“n â€” má»—i tráº¡ng thĂ¡i má»™t thĂ´ng Ä‘iá»‡p riĂªng (nguá»“n dĂ¹ng chung nháº§m 1 mĂ£ lá»—i).
            var code = SooCode(h.Status);
            if (code == "5") return Results.BadRequest(new { error = "Lá»‡nh xuáº¥t Ä‘Ă£ Ä‘Æ°á»£c CHáº¤P NHáº¬N, khĂ´ng xoĂ¡ Ä‘Æ°á»£c.", status = h.Status });
            if (code == "6") return Results.BadRequest(new { error = "Lá»‡nh xuáº¥t ÄĂƒ Táº O PHIáº¾U XUáº¤T, khĂ´ng xoĂ¡ Ä‘Æ°á»£c.", status = h.Status });
            if (code == "7") return Results.BadRequest(new { error = "Lá»‡nh xuáº¥t Ä‘Ă£ Káº¾T THĂC, khĂ´ng xoĂ¡ Ä‘Æ°á»£c.", status = h.Status });

            // Nguá»“n xoĂ¡ DĂ’NG CHI TIáº¾T trÆ°á»›c rá»“i má»›i xoĂ¡ Ä‘áº§u lá»‡nh (hai cĂ¢u `delete t` liĂªn tiáº¿p).
            var lines = await db.SerStockOutOrderLines.Where(x => x.OrgId == t.OrgId && x.OrderId == h.Id).ToListAsync();
            db.SerStockOutOrderLines.RemoveRange(lines);
            db.SerStockOutOrders.Remove(h);
            await db.SaveChangesAsync();
            return Results.Ok(new { id, deletedLines = lines.Count });
        }).RequireAuthorization();


        app.MapPost("/api/stockoutorders/{id}/issue", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var h = await db.SerStockOutOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            if (h.Status != "1") return Results.BadRequest(new { error = $"Lá»‡nh Ä‘ang '{h.Status}', chá»‰ xuáº¥t Ä‘Æ°á»£c khi '1' (Má»›i táº¡o)." });
            h.Status = "7";
            // #1147: nguá»“n `SerStockOutOrderStatusUpdate`â†’`UpdateStockOutOrderStatus` (StockOut.cs:10278-10318) ghi
            // Status/LogLUDateTime/LogLUBy trong CĂ™NG má»™t alColumnEffective â€” port cÅ© bá» sĂ³t 2 cá»™t nháº­t kĂ½.
            h.LogLUDateTime = DateTime.Now; h.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.Status, shortcut = true });
        }).RequireAuthorization();


        app.MapPost("/api/stockoutorders/{id}/reject", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var h = await db.SerStockOutOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            // Nguá»“n cho tá»« chá»‘i á»Ÿ Má»ŒI tráº¡ng thĂ¡i chÆ°a chá»‘t, khĂ´ng riĂªng 'Created'.
            if (!stockOutOrderTransitions.TryGetValue(h.Status, out var rejectable) || !rejectable.Contains("3"))
                return Results.BadRequest(new { error = $"Lá»‡nh Ä‘ang '{h.Status}', khĂ´ng tá»« chá»‘i Ä‘Æ°á»£c ná»¯a." });
            h.Status = "3";
            // #1147: cĂ¹ng luáº­t â€” má»i Ä‘Æ°á»ng Ä‘á»•i Status cá»§a Ser_Inv_StockOutOrder Ä‘Ă£ xĂ¡c nháº­n ghi kĂ¨m LogLUDateTime/LogLUBy.
            h.LogLUDateTime = DateTime.Now; h.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.Status });
        }).RequireAuthorization();


        // ===== ÄÆ¡n giĂ¡ thuĂª thiáº¿t bá»‹ GPS (MstUnitPriceGPS â€” port 1:1 FrmMst_UnitPriceGPS, 2010.HTC/Sales/Product) =====
        app.MapGet("/api/unitpricegps", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.MstUnitPriceGpsItems.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.ContractNo.Contains(q!));
            var items = await qry.OrderBy(x => x.ContractNo).Take(500).Select(x => new { x.Id, x.ContractNo, x.UnitPrice, x.EffStartDate, x.FlagActive, x.UpdatedAt, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/unitpricegps", async (MstUnitPriceGpsDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var no = (dto.ContractNo ?? "").Trim();
            if (string.IsNullOrWhiteSpace(no)) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ há»£p Ä‘á»“ng." });
            if (dto.UnitPrice < 0) return Results.BadRequest(new { error = "ÄÆ¡n giĂ¡ khĂ´ng há»£p lá»‡." });
            if (dto.EffStartDate is null) return Results.BadRequest(new { error = "Cáº§n EffStartDate (ngĂ y hiá»‡u lá»±c)." });
            var row = await db.MstUnitPriceGpsItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ContractNo == no);
            if (row is null) { row = new MstUnitPriceGPS { OrgId = t.OrgId, ContractNo = no }; db.MstUnitPriceGpsItems.Add(row); }
            row.UnitPrice = dto.UnitPrice; row.EffStartDate = dto.EffStartDate; row.UpdatedAt = DateTime.Now;
            // #1284 SUA BUG THAT: LogLUDateTime/LogLUBy da chieu o GET va da ghi dung o endpoint field-mask rieng
            // (POST .../{id}/update, dong ~25109) nhung endpoint tao/upsert nay chua tung ghi - dong moi tao
            // vinh vien null cho toi khi co ai goi endpoint update rieng.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ContractNo, row.UnitPrice, row.FlagActive });
        }).RequireAuthorization();


        // đŸ”´ XOĂ Ä‘Æ¡n giĂ¡ GPS â€” port nhĂ¡nh `bIsDelete` cá»§a nguá»“n (Biz.HTC.WH.cs:190873-190900).
        // Luáº­t: **Cáº¤M xoĂ¡ náº¿u sá»‘ há»£p Ä‘á»“ng Ä‘Ă£ Ä‘Æ°á»£c dĂ¹ng** á»Ÿ chi tiáº¿t thanh toĂ¡n GPS
        // (nguá»“n join `Pmt_PaymentGPSDetail.ContractGPS`) â€” trĂ¡nh máº¥t cÄƒn cá»© tĂ­nh tiá»n cá»§a phiáº¿u Ä‘Ă£ láº­p.
        // ===== #187 Sá»¬A Ä‘Æ¡n giĂ¡ GPS â€” `Mst_UnitPriceGPS_Update` (field-mask BA cá»™t) =====
        // Nguá»“n: `TERP.BizHTC/DataWH/Biz.HTC.WH.cs:196766` (csproj 272).
        // BÆ¯á»C 3B: hĂ m báº¯t Ä‘áº§u **KHĂC DĂ’NG** (laptop 196766 / mĂ¡y 150 196771) â€” cÄƒn theo Má»C HĂ€M (luáº­t #156),
        //   vĂ¹ng 180 dĂ²ng md5 `62f46e9f` KHá»P. ÄĂ£ liá»‡t kĂª ranh giá»›i hĂ m: 196766 â†’ 196944.
        //
        // đŸ”´ HĂ m thá»© TÆ¯ trong danh sĂ¡ch 36 hĂ m field-mask (#184). Port cÅ© chá»‰ cĂ³ POST upsert â€”
        //    **ghi cáº£ `UnitPrice` láº«n `EffStartDate` má»—i láº§n gá»i**, tá»©c rá»™ng hÆ¡n nguá»“n.
        //
        // FIELD-MASK ba cá»™t (`Mst_UnitPriceGPS.` + `ContractNo` / `UnitPrice` / `EffStartDate`).
        // â ï¸ Nguá»“n cĂ²n má»™t dĂ²ng mask thá»© TÆ¯ cho `StorageCode` nhÆ°ng **bá»‹ COMMENT** cáº£ á»Ÿ chá»— khai láº«n chá»— ghi
        //    â‡’ cá»™t Ä‘Ă³ KHĂ”NG sá»­a Ä‘Æ°á»£c qua lá»‡nh nĂ y. Giá»¯ Ä‘Ăºng: khĂ´ng má»Ÿ thĂªm cá»™t (luáº­t "port dĂ²ng ACTIVE").
        //
        // đŸ”´ GUARD `Mst_UnitPriceGPS_CreateMulti_InvalidUnitPrice`: `dblUnitPrice < 0` thĂ¬ nĂ©m lá»—i â€”
        //    vĂ  guard nĂ y náº±m **NGOĂ€I** má»i `if (bUpd_*)`, tá»©c **luĂ´n cháº¡y** ká»ƒ cáº£ khi mask khĂ´ng cĂ³ `UnitPrice`.
        //    (KhĂ¡c #184 nÆ¡i guard náº±m trong nhĂ¡nh mask.) ÄĂ¢y lĂ  lĂ½ do pháº£i Ä‘á»c vá»‹ trĂ­ guard, khĂ´ng suy tá»« mask.
        app.MapPost("/api/unitpricegps/{id}/update", async (long id, UnitPriceGpsUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.MstUnitPriceGpsItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });

            // Guard Ä‘Æ¡n giĂ¡ LUĂ”N cháº¡y â€” nguá»“n Ä‘áº·t nĂ³ trÆ°á»›c cáº£ khá»‘i mask.
            if (dto.UnitPrice < 0) return Results.BadRequest(new { error = "ÄÆ¡n giĂ¡ khĂ´ng há»£p lá»‡ (pháº£i >= 0)." });

            var mask = (dto.FtColsUpd ?? "").ToUpperInvariant();
            var updContract = mask.Contains("MST_UNITPRICEGPS.CONTRACTNO");
            var updPrice = mask.Contains("MST_UNITPRICEGPS.UNITPRICE");
            var updEff = mask.Contains("MST_UNITPRICEGPS.EFFSTARTDATE");

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (updContract)
            {
                var no = (dto.ContractNo ?? "").Trim();
                if (no.Length == 0) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ há»£p Ä‘á»“ng." });
                row.ContractNo = no;
            }
            if (updPrice) row.UnitPrice = dto.UnitPrice;
            if (updEff) row.EffStartDate = dto.EffStartDate;
            row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ContractNo, row.UnitPrice, row.EffStartDate, row.FlagActive,
                updatedContractNo = updContract, updatedUnitPrice = updPrice, updatedEffStartDate = updEff,
                row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        // #5628 â€” Guard trÆ°á»›c Ä‘Ă¢y CHá»ˆ kiá»ƒm `GpsPaymentLines` â€” báº£ng CÅ¨ trÆ°á»›c há»£p nháº¥t song sinh #387, chá»‰ cĂ²n
        // dĂ¹ng lĂ m nguá»“n di chuyá»ƒn dá»¯ liá»‡u 1 láº§n (Seeder.cs:2979-2981) sang báº£ng chuáº©n `PmtPaymentGpsDetails`
        // (nÆ¡i Má»ŒI thanh toĂ¡n GPS má»›i tháº­t sá»± ghi qua `/api/gpspayments` â†’ `PmtGpsCreate`). Guard cÅ© luĂ´n tráº£
        // `used=false` cho dá»¯ liá»‡u táº¡o SAU há»£p nháº¥t â‡’ cho xoĂ¡ Ä‘Æ¡n giĂ¡ há»£p Ä‘á»“ng GPS Ä‘ang thá»±c sá»± Ä‘Æ°á»£c dĂ¹ng.
        // Kiá»ƒm cáº£ hai báº£ng (an toĂ n cho cáº£ trÆ°á»ng há»£p mĂ´i trÆ°á»ng chÆ°a cháº¡y migrate dá»¯ liá»‡u cÅ©).
        app.MapPost("/api/unitpricegps/{id}/delete", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.MstUnitPriceGpsItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            var used = await db.PmtPaymentGpsDetails.AnyAsync(x => x.OrgId == t.OrgId && x.ContractGPS == row.ContractNo)
                || await db.GpsPaymentLines.AnyAsync(x => x.OrgId == t.OrgId && x.ContractGPS == row.ContractNo);
            if (used)
                return Results.BadRequest(new { error = $"Há»£p Ä‘á»“ng GPS {row.ContractNo} Ä‘Ă£ Ä‘Æ°á»£c dĂ¹ng á»Ÿ thanh toĂ¡n GPS â€” khĂ´ng xoĂ¡ Ä‘Æ°á»£c." });
            db.MstUnitPriceGpsItems.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = row.ContractNo });
        }).RequireAuthorization();


        app.MapPost("/api/unitpricegps/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.MstUnitPriceGpsItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            // #1203 SUA BUG THAT: nhat quan voi /api/unitpricegps/{id}/update cung bang â€” nguon ghi
            // LogLUDateTime/LogLUBy vo dieu kien moi lan sua; toggle truoc do khong dong dau cot nao.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== đŸ†đŸ”´đŸ”´đŸ”´ #907 Há»£p Ä‘á»“ng báº£o hiá»ƒm dá»‹ch vá»¥ â€” PHĂT HIá»†N PORT TRĂ™NG Láº¶P HOĂ€N TOĂ€N =====
        // Cáº£ `/api/insurancecontracts` (Ä‘Ă¢y, entity `SerInsuranceContract`) LáºªN `/api/inscontracts` (entity
        // `InsContract`, xem endpoint riĂªng bĂªn dÆ°á»›i trong file) Ä‘á»u tá»± nháº­n "port 1:1 FrmInsuranceContractCreate/
        // Search, TCMotor" â€” CĂ™NG má»™t mĂ n WinForm, Ä‘Æ°á»£c port Äá»˜C Láº¬P HAI Láº¦N á»Ÿ hai lÆ°á»£t grind khĂ¡c nhau (tĂªn báº£ng
        // nguá»“n `Ser_InsuranceContract` â†” hai tĂªn entity Mini khĂ¡c nhau khiáº¿n BÆ¯á»C 2 khĂ´ng báº¯t chĂ©o Ä‘Æ°á»£c). Dá»¯ liá»‡u
        // nháº­p qua route nĂ y KHĂ”NG hiá»‡n á»Ÿ route kia â€” phĂ¢n máº£nh dá»¯ liá»‡u tháº­t trong Mini. Giá»¯ ÄĂ‚Y lĂ m báº£n chĂ­nh (Ä‘Ă£ cĂ³
        // `HasSpecialChar`/#250 khá»›p guard WinForm tháº­t) vĂ  khĂ´ng xoĂ¡ báº£n kia Ä‘á»ƒ trĂ¡nh gĂ£y caller Ä‘ang dĂ¹ng â€” ghi rĂµ
        // Ä‘á»ƒ lÆ°á»£t sau KHĂ”NG táº¡o báº£n thá»© ba.
        // đŸ”´đŸ”´đŸ”´ Nguá»“n BIZ tháº­t `Ser_InsuranceContract{Create,Update,Get}` (`BizCarSv.Service.cs:13694/:14074/:14287`,
        // LIVE) cĂ³ guard `CheckExistInsContractNo_InsNo` (trĂ¹ng `InContractNo`+`InsNo`+`DealerCode`) vĂ  `CheckTime`
        // (tĂªn gá»£i Ă½ kiá»ƒm CHá»’NG CHĂ‰O thá»i gian nhÆ°ng thĂ¢n hĂ m chá»‰ so báº±ng TUYá»†T Äá»I cáº£ `StartDate`+`FinishDate` â€” hai',
        // há»£p Ä‘á»“ng cĂ¹ng hĂ£ng/Ä‘áº¡i lĂ½ vá»›i khoáº£ng ngĂ y chá»“ng láº¥n nhÆ°ng KHĂ”NG trĂ¹ng há»‡t váº«n lá»t qua). `Update` nguá»“n KHĂ”NG
        // gá»i `CheckTime` (báº¥t Ä‘á»‘i xá»©ng vá»›i `Create`). Port cÅ© (cáº£ hai báº£n) Ä‘á»u THIáº¾U `DealerCode` vĂ  khĂ´ng cĂ³ guard
        // trĂ¹ng/chá»“ng chĂ©o nĂ o. VĂ¡ táº¡i Ä‘Ă¢y: `DealerCode` + guard chá»“ng chĂ©o ÄĂNG (so khoáº£ng, khĂ´ng so tuyá»‡t Ä‘á»‘i) Ă¡p',
        // á»Ÿ Cáº¢ táº¡o láº«n sá»­a.
        app.MapGet("/api/insurancecontracts", async (AppDbContext db, ITenantContext t, string? q, bool? all, string? dealerCode) =>
        {
            var qry = db.SerInsuranceContracts.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.IsActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.InContractCode.Contains(q!) || x.InContractNo!.Contains(q!) || x.InsNo!.Contains(q!));
            if (!string.IsNullOrWhiteSpace(dealerCode)) qry = qry.Where(x => x.DealerCode == dealerCode);
            var items = await qry.OrderByDescending(x => x.Id).Take(500).Select(x => new { x.Id, x.InContractCode, x.InContractNo, x.TypePayment, x.StartDate, x.FinishDate, x.InsNo, x.PaymentLimit, x.IsActive, x.DealerCode,
                x.UpdatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #1344 Â§12
            // #1512: nguá»“n `Ser_InsuranceContractGet` (BizCarSv.Service.cs:14969) SELECT `icon.*, ins.InsVieName`
            //   (LEFT JOIN ser_Insurance ins ON icon.InsNo = ins.InsNo AND icon.dealercode = ins.dealercode)
            //   â‡’ cá»™t ECHO `InsVieName` (tĂªn hĂ£ng BH) LUĂ”N Ä‘Æ°á»£c tráº£ ra. Port cÅ© bá» sĂ³t (bĂ i há»c #542/#552).
            var insNos = items.Where(x => !string.IsNullOrWhiteSpace(x.InsNo)).Select(x => x.InsNo!).Distinct().ToList();
            var insMap = (await db.SerInsurances.Where(x => x.OrgId == t.OrgId && insNos.Contains(x.InsNo))
                    .Select(x => new { x.InsNo, x.DealerCode, x.InsVieName }).ToListAsync())
                .GroupBy(x => x.InsNo + "|" + (x.DealerCode ?? "")).ToDictionary(g => g.Key, g => g.First().InsVieName);
            var itemsEcho = items.Select(x => new { x.Id, x.InContractCode, x.InContractNo, x.TypePayment, x.StartDate, x.FinishDate, x.InsNo, x.PaymentLimit, x.IsActive, x.DealerCode,
                x.UpdatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
                InsVieName = insMap.TryGetValue((x.InsNo ?? "") + "|" + (x.DealerCode ?? ""), out var v) ? v : null }).ToList();
            return Results.Ok(new { count = itemsEcho.Count, items = itemsEcho });
        }).RequireAuthorization();


        app.MapPost("/api/insurancecontracts", async (SerInsuranceContractDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            var no = (dto.InContractNo ?? "").Trim();
            if (string.IsNullOrWhiteSpace(no)) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ há»£p Ä‘á»“ng báº£o hiá»ƒm." });
            // #250: `FrmInsuranceContractCreate.cs` kiá»ƒm `regex.IsMatch(txtInContractNo.Text)`.
            if (HasSpecialChar(no))
                return Results.BadRequest(new { error = "Sá»‘ há»£p Ä‘á»“ng báº£o hiá»ƒm khĂ´ng Ä‘Æ°á»£c phĂ©p chá»©a cĂ¡c kĂ½ tá»± Ä‘áº·c biá»‡t", no });
            if (string.IsNullOrWhiteSpace((dto.TypePayment ?? "").Trim())) return Results.BadRequest(new { error = "ChÆ°a nháº­p loáº¡i thanh toĂ¡n." });
            if (dto.PaymentLimit < 0) return Results.BadRequest(new { error = "Háº¡n má»©c thanh toĂ¡n khĂ´ng há»£p lá»‡." });
            if (dto.StartDate.HasValue && dto.FinishDate.HasValue && dto.FinishDate < dto.StartDate) return Results.BadRequest(new { error = "NgĂ y háº¿t hiá»‡u lá»±c trÆ°á»›c ngĂ y báº¯t Ä‘áº§u." });
            // #907 FIX: nguon CheckTime chi kiem trung TUYET DOI ngay (ten ham noi doi) â€” Mini kiem DUNG chong cheo khoang ngay.
            if (!string.IsNullOrWhiteSpace(dto.InsNo) && dto.StartDate.HasValue && dto.FinishDate.HasValue)
            {
                var overlap = await db.SerInsuranceContracts.AnyAsync(x => x.OrgId == t.OrgId && x.IsActive == "1"
                    && x.InsNo == dto.InsNo && x.DealerCode == dto.DealerCode && x.InContractCode != (dto.InContractCode ?? "").Trim()
                    && x.StartDate <= dto.FinishDate && x.FinishDate >= dto.StartDate);
                if (overlap) return Results.BadRequest(new { error = "Ser_InsContractCheckTime", detail = "Khoáº£ng ngĂ y chá»“ng chĂ©o vá»›i há»£p Ä‘á»“ng khĂ¡c cĂ¹ng hĂ£ng báº£o hiá»ƒm, cĂ¹ng Ä‘áº¡i lĂ½." });
            }
            SerInsuranceContract row;
            var code = (dto.InContractCode ?? "").Trim();
            if (!string.IsNullOrWhiteSpace(code))
            {
                // #341 CĂ³ mĂ£ â‡’ nhĂ¡nh Sá»¬A = `Ser_InsuranceContractUpdate` (BizCarSv.Service.cs:14756; WS WSCarSv.asmx.cs:25280).
                //   Guard `CheckExistInsContract` (:14223): HÄ pháº£i Tá»’N Táº I â‡’ `Ser_InsContractNo_NotFound` â€” báº£n cÅ© gáº·p mĂ£ láº¡
                //   thĂ¬ Ă¢m tháº§m Táº O Má»I (sai nguá»“n: nguá»“n táº¡o má»›i lĂ  hĂ m khĂ¡c, luĂ´n tá»± sinh mĂ£ HDBH-).
                var found = await db.SerInsuranceContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InContractCode == code);
                if (found is null) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y há»£p Ä‘á»“ng báº£o hiá»ƒm {code}.", code = "Ser_InsContractNo_NotFound" });
                row = found;
            }
            else row = new SerInsuranceContract { OrgId = t.OrgId };
            var whoIc = user.Identity?.Name ?? "system"; var nowIc = DateTime.Now;
            no = no.ToUpperInvariant();   // nguá»“n ghi `strInContractNo.ToUpper()`
            var isNew1080 = row.Id == 0;
            var by1080 = (partnerUserCode ?? "system").Trim(); var now1080 = DateTime.Now;
            if (isNew1080)
            {
                // #339 Táº O Má»I port 1:1 `Ser_InsuranceContractCreate` (BizCarSv.Service.cs:14376; WS WSCarSv.asmx.cs:25236):
                //   InContractCode = `myUtil_GetCmSeqCode(_dbMain, "Ser_InsuranceContract", "InContractCode", "HDBH-", dealer)`
                //   â‡’ **HDBH-DealerCode-yyMMdd-NNN** (nguá»“n KHĂ”NG dĂ¹ng mĂ£ client gá»­i khi táº¡o; báº£n cÅ© tá»± sinh "IC"+timestamp).
                //   Guard (theo thá»© tá»± nguá»“n):
                //   Â· `CheckExistInsContractNo_InsNo` (:14312): Ä‘Ă£ cĂ³ HÄ cĂ¹ng (InContractNo, InsNo, DealerCode) â‡’ `Ser_InsContractNo_InsNo_Exist`;
                //   Â· `CheckTime` (:14343): Ä‘Ă£ cĂ³ HÄ cĂ¹ng (InsNo, DealerCode, StartDate, FinishDate) â‡’ `Ser_InsContractCheckTime`.
                //   DealerCode nguá»“n láº¥y tá»« phiĂªn â‡’ Báº®T BUá»˜C qua DTO. Ghi CreatedDate/CreatedBy/LogLU nhÆ° nguá»“n.
                var dealerIc = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
                if (dealerIc == "") return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½ (xÆ°á»Ÿng) cá»§a há»£p Ä‘á»“ng báº£o hiá»ƒm." });
                if (await db.SerInsuranceContracts.AnyAsync(x => x.OrgId == t.OrgId && x.InContractNo == no && x.InsNo == dto.InsNo && x.DealerCode == dealerIc))
                    return Results.BadRequest(new { error = "Sá»‘ há»£p Ä‘á»“ng báº£o hiá»ƒm Ä‘Ă£ tá»“n táº¡i vá»›i hĂ£ng báº£o hiá»ƒm nĂ y.", code = "Ser_InsContractNo_InsNo_Exist" });
                if (await db.SerInsuranceContracts.AnyAsync(x => x.OrgId == t.OrgId && x.InsNo == dto.InsNo && x.DealerCode == dealerIc
                        && x.StartDate == dto.StartDate && x.FinishDate == dto.FinishDate))
                    return Results.BadRequest(new { error = "ÄĂ£ cĂ³ há»£p Ä‘á»“ng cá»§a hĂ£ng báº£o hiá»ƒm nĂ y cĂ¹ng thá»i gian hiá»‡u lá»±c.", code = "Ser_InsContractCheckTime" });
                var icPrefix = CmSeq.Pattern("HDBH-", dealerIc);
                row.InContractCode = CmSeq.Next(await db.SerInsuranceContracts.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealerIc && x.InContractCode.StartsWith(icPrefix))
                    .Select(x => x.InContractCode).ToListAsync(), icPrefix);
                row.DealerCode = dealerIc; row.CreatedDate = nowIc; row.CreatedBy = whoIc;
                db.SerInsuranceContracts.Add(row);
            }
            else
            {
                // #341 Guard `CheckExistInsContractNoModify` (:14250): trĂ¹ng (InContractNo, DealerCode, InsNo) vá»›i HÄ KHĂC Ä‘ang
                //   IsActive = "1" â‡’ `Ser_InsContractNo_Exist`. NhĂ¡nh sá»­a KHĂ”NG kiá»ƒm `CheckTime` (chá»‰ hĂ m táº¡o má»›i cĂ³).
                //   DealerCode nguá»“n ghi láº¡i tá»« phiĂªn (strDealerCode) â€” giá»¯ DealerCode hiá»‡n cĂ³ cá»§a HÄ, chá»‰ nháº­n DTO náº¿u HÄ cÅ© chÆ°a cĂ³.
                var dealerUpd = string.IsNullOrWhiteSpace(row.DealerCode) ? (dto.DealerCode ?? "").Trim().ToUpperInvariant() : row.DealerCode!;
                if (await db.SerInsuranceContracts.AnyAsync(x => x.OrgId == t.OrgId && x.Id != row.Id && x.InContractNo == no
                        && x.DealerCode == dealerUpd && x.IsActive == "1" && x.InsNo == dto.InsNo))
                    return Results.BadRequest(new { error = "Sá»‘ há»£p Ä‘á»“ng báº£o hiá»ƒm Ä‘Ă£ tá»“n táº¡i.", code = "Ser_InsContractNo_Exist" });
                if (dealerUpd != "") row.DealerCode = dealerUpd;
            }
            row.InContractNo = no; row.TypePayment = dto.TypePayment; row.StartDate = dto.StartDate; row.FinishDate = dto.FinishDate; row.InsNo = dto.InsNo; row.PaymentLimit = dto.PaymentLimit; row.DealerCode = dto.DealerCode; row.UpdatedAt = nowIc;
            row.LogLUDateTime = nowIc; row.LogLUBy = whoIc;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.IsActive = dto.FlagActive!;
            // #1080: nguon Create ghi du 4 cot nhat ky; Update chi ghi LogLUDateTime/LogLUBy.
            if (isNew1080) { row.CreatedDate = now1080; row.CreatedBy = by1080; }
            row.LogLUDateTime = now1080; row.LogLUBy = by1080;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.InContractCode, row.InContractNo, row.PaymentLimit, row.IsActive, row.DealerCode });
        }).RequireAuthorization();


        app.MapPost("/api/insurancecontracts/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var row = await db.SerInsuranceContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.IsActive = row.IsActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            // #1126: `strIsActive` lĂ  Má»˜T tham sá»‘ cá»§a `Ser_InsuranceContractUpdate` (Service.cs:14756-14772) â€” hĂ m nĂ y
            // LUĂ”N ghi LogLUDateTime/LogLUBy = strPartnerUserCode má»—i láº§n gá»i, báº¥t ká»ƒ trÆ°á»ng nĂ o Ä‘á»•i. Láº­t cá» FlagActive
            // qua toggle chĂ­nh lĂ  gá»i Update vá»›i strIsActive Ä‘á»•i â€” port cÅ© bá» sĂ³t hoĂ n toĂ n 2 cá»™t nháº­t kĂ½.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.IsActive });
        }).RequireAuthorization();


        // ===== Master quy Ä‘á»•i Ä‘Æ¡n vá»‹ TSTâ†”DMS (TstExchangeUnit â€” port 1:1 FrmTST_Mst_Exchange_Unit, TCMotor DMSCarSv) =====
        app.MapGet("/api/tstexchangeunits", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.TstExchangeUnits.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.TSTPartCode.Contains(q!) || x.VieName!.Contains(q!));
            var items = await qry.OrderBy(x => x.TSTPartCode).Take(500).Select(x => new { x.Id, x.TSTPartCode, x.VieName, x.TSTUnit, x.DMSUnit, x.ExchangeRate, x.FlagActive, x.UpdatedAt, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #1342 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/tstexchangeunits", async (TstExchangeUnitDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var code = (dto.TSTPartCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ phá»¥ tĂ¹ng TST." });
            // #249: `FrmTST_Mst_Exchange_Unit.cs` kiá»ƒm `regex.IsMatch(strTSTPartCode)` / `(tstPartCode)`
            if (HasSpecialChar(code))
                return Results.BadRequest(new { error = "MĂ£ váº­t tÆ° khĂ´ng Ä‘Æ°á»£c phĂ©p chá»©a cĂ¡c kĂ½ tá»± Ä‘áº·c biá»‡t", code });
            // `TST_Mst_Exchange_Unit_Add` (BizCarSv.Service.cs:18093): CheckDB(Flag.No) â‡’ mĂ£ Ä‘Ă£ cĂ³ thĂ¬ nĂ©m `TST_Mst_Exchange_CheckDB_TSTPartCodeExist`;
            // rá»“i VieName / TSTUnit / DMSUnit rá»—ng â‡’ `Add_Invalid_*`; ExchangeRate rá»—ng hoáº·c <= 0 â‡’ `Add_Invalid_ExchangeRate`.
            // TrÆ°á»›c Ä‘Ă¢y POST lĂ  UPSERT vĂ  khĂ´ng kiá»ƒm 3 trÆ°á»ng chuá»—i; sá»­a dá»¯ liá»‡u qua PUT /api/tstexchangeunits/{code}.
            if (dto.ExchangeRate <= 0) return Results.BadRequest(new { error = "Tá»· lá»‡ quy Ä‘á»•i pháº£i > 0.", code = "TST_Mst_Exchange_Unit_Add_Invalid_ExchangeRate" });
            if (await db.TstExchangeUnits.AnyAsync(x => x.OrgId == t.OrgId && x.TSTPartCode == code))
                return Results.BadRequest(new { error = "MĂ£ phá»¥ tĂ¹ng TST Ä‘Ă£ tá»“n táº¡i trong báº£ng quy Ä‘á»•i.", code = "TST_Mst_Exchange_CheckDB_TSTPartCodeExist", tstPartCode = code });
            if (string.IsNullOrWhiteSpace(dto.VieName)) return Results.BadRequest(new { error = "ChÆ°a nháº­p tĂªn tiáº¿ng Viá»‡t.", code = "TST_Mst_Exchange_Unit_Add_Invalid_VieName" });
            if (string.IsNullOrWhiteSpace(dto.TSTUnit)) return Results.BadRequest(new { error = "ChÆ°a nháº­p Ä‘Æ¡n vá»‹ TST.", code = "TST_Mst_Exchange_Unit_Add_Invalid_TSTUnit" });
            if (string.IsNullOrWhiteSpace(dto.DMSUnit)) return Results.BadRequest(new { error = "ChÆ°a nháº­p Ä‘Æ¡n vá»‹ DMS.", code = "TST_Mst_Exchange_Unit_Add_Invalid_DMSUnit" });
            var row = new TstExchangeUnit { OrgId = t.OrgId, TSTPartCode = code }; db.TstExchangeUnits.Add(row);
            row.VieName = dto.VieName; row.TSTUnit = dto.TSTUnit; row.DMSUnit = dto.DMSUnit; row.ExchangeRate = dto.ExchangeRate; row.UpdatedAt = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            // #1118: nguon ghi LogLUDateTime/LogLUBy = strPartnerUserCode o CA Add lan Update.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.TSTPartCode, row.ExchangeRate, row.FlagActive });
        }).RequireAuthorization();


        // `TST_Mst_Exchange_Unit_Update` (BizCarSv.Service.cs:18386): CheckDB(Flag.Yes) â‡’ mĂ£ PHáº¢I tá»“n táº¡i (`..._TSTPartCodeNotFound`);
        // cĂ¹ng bá»™ guard VieName/TSTUnit/DMSUnit/ExchangeRate vá»›i Add; luĂ´n ghi LogLUDateTime/LogLUBy.
        app.MapPut("/api/tstexchangeunits/{code}", async (string code, TstExchangeUnitDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var key = (code ?? "").Trim();
            var row = await db.TstExchangeUnits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TSTPartCode == key);
            if (row is null) return Results.BadRequest(new { error = "KhĂ´ng tĂ¬m tháº¥y mĂ£ phá»¥ tĂ¹ng TST trong báº£ng quy Ä‘á»•i.", code = "TST_Mst_Exchange_CheckDB_TSTPartCodeNotFound", tstPartCode = key });
            if (string.IsNullOrWhiteSpace(dto.VieName)) return Results.BadRequest(new { error = "ChÆ°a nháº­p tĂªn tiáº¿ng Viá»‡t.", code = "TST_Mst_Exchange_Unit_Add_Invalid_VieName" });
            if (string.IsNullOrWhiteSpace(dto.TSTUnit)) return Results.BadRequest(new { error = "ChÆ°a nháº­p Ä‘Æ¡n vá»‹ TST.", code = "TST_Mst_Exchange_Unit_Add_Invalid_TSTUnit" });
            if (string.IsNullOrWhiteSpace(dto.DMSUnit)) return Results.BadRequest(new { error = "ChÆ°a nháº­p Ä‘Æ¡n vá»‹ DMS.", code = "TST_Mst_Exchange_Unit_Add_Invalid_DMSUnit" });
            if (dto.ExchangeRate <= 0) return Results.BadRequest(new { error = "Tá»· lá»‡ quy Ä‘á»•i pháº£i > 0.", code = "TST_Mst_Exchange_Unit_Add_Invalid_ExchangeRate" });
            row.VieName = dto.VieName; row.TSTUnit = dto.TSTUnit; row.DMSUnit = dto.DMSUnit; row.ExchangeRate = dto.ExchangeRate; row.UpdatedAt = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.TSTPartCode, row.VieName, row.TSTUnit, row.DMSUnit, row.ExchangeRate, row.FlagActive });
        }).RequireAuthorization();


        app.MapPost("/api/tstexchangeunits/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var row = await db.TstExchangeUnits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            // #1200: nháº¥t quĂ¡n vá»›i POST cĂ¹ng báº£ng (#1118) â€” nguá»“n `TST_Mst_Exchange_Unit_Update` ghi
            // LogLUDateTime/LogLUBy VĂ” ÄIá»€U KIá»†N á»Ÿ má»i láº§n lÆ°u (Service.cs:18459-18460), toggle trÆ°á»›c Ä‘Ă¢y thiáº¿u.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== đŸ”´ #253 áº¢NH ÄĂNH KĂˆM Lá»†NH Sá»¬A CHá»®A â€” `FrmROAttachment` (Views/Services, 407 dĂ²ng) =====
        // BÆ¯á»C 3B: md5 `d81f1052` â€” KHá»P 2 mĂ¡y. Táº§ng ghi cá»§a nguá»“n: `_serROAttachment.UploadFileImageV2_ForRO`
        //   (Ä‘áº©y file base64) rá»“i `SerROAttachmentUpload(strROID, ds)`; Ä‘á»c báº±ng `SerROAttachmentGet(strROID)`.
        //
        // đŸ”´ Bá»N GUARD TĂN FILE, Ä‘Ăºng THá»¨ Tá»° cá»§a nguá»“n (:319-342) â€” má»—i guard má»™t THĂ”NG ÄIá»†P riĂªng:
        //  1. `Util.IsUnicode(item)`   â‡’ "TĂªn áº£nh khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ tiáº¿ng viá»‡t!"
        //  2. `item.Contains(" ")`     â‡’ "TĂªn áº£nh khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ dáº¥u cĂ¡ch!"
        //  3. `regex.IsMatch(item)`    â‡’ "TĂªn áº£nh khĂ´ng Ä‘Æ°á»£c cĂ³ kĂ½ tá»± Ä‘áº·c biá»‡t!"
        //  4. `item.Length > 45`       â‡’ "TĂªn áº£nh khĂ´ng Ä‘Æ°á»£c quĂ¡ 45 kĂ½ tá»±!"
        // â ï¸ Guard 3 (`[^a-zA-Z0-9._-]`) **Ä‘Ă£ bao** guard 1 vĂ  2 (tiáº¿ng Viá»‡t vĂ  khoáº£ng tráº¯ng Ä‘á»u lĂ  kĂ½ tá»± Ä‘áº·c biá»‡t).
        //    Nguá»“n váº«n kiá»ƒm riĂªng Ä‘á»ƒ **bĂ¡o Ä‘Ăºng lĂ½ do**; port giá»¯ Ä‘á»§ 4 theo thá»© tá»±, KHĂ”NG gá»™p.
        // â ï¸ NgÆ°á»¡ng **45** lĂ  cá»§a riĂªng mĂ n nĂ y (cá»¥m Services) â€” khĂ´ng suy tá»« 24/192/254 cá»§a cá»¥m TST.
        // â ï¸ `open.Filter` cá»§a nguá»“n chá»‰ nháº­n **jpg Â· jpeg Â· gif Â· bmp** (:307) â‡’ port kiá»ƒm pháº§n má»Ÿ rá»™ng.
        // ===== đŸ”´đŸ”´ #623 TRA Cá»¨U BĂO CĂO Báº¢O HĂ€NH `Ser_ROWarrantyReport_Get_WH_New20230417` (`BizCarSv.WH.cs:3929`) =====
        // 3B: laptop `:3929` md5 `172bcd3b` **KHá»P** mĂ¡y 150 `:3929`.
        // TRACE WS: **Bá»N** báº£n (`_WH` :3345 Â· `_New20210618Old` :3645 Â· **`_New20230417` :3929** Â· `_New20210618`
        //   :4296 â€” thá»© tá»± trong file **khĂ´ng** theo thá»© tá»± thá»i gian). `WSCarSv.asmx.cs:32392` gá»i `_New20230417`;
        //   hai file WS cÅ© gá»i báº£n tráº§n â‡’ ba báº£n kia **cháº¿t**.
        // DIFF `_New20210618` â†’ `_New20230417` **sáº¡ch vĂ  gá»n: ÄĂNG BA thay Ä‘á»•i**:
        //
        // đŸ”´đŸ”´ **1) SĂU Cá»˜T Äá»”I NGUá»’N `car.*` â†’ `ro.*`**: `FrameNo` Â· `PlateNo` Â· `BatteryNo` Â· `SerialNo` Â·
        //   `WarrantyRegistrationDate` Â· `WarrantyExpiresDate`. â‡’ **CĂ¹ng má»™t quy táº¯c nghiá»‡p vá»¥ vá»›i #616**: chá»©ng tá»«
        //   pháº£i in thá»© Ä‘Ă£ ghi **trĂªn lá»‡nh lĂºc tiáº¿p nháº­n**, khĂ´ng pháº£i há»“ sÆ¡ xe hiá»‡n táº¡i. Hai lÆ°á»£t Ä‘á»™c láº­p cĂ¹ng chá»‰
        //   vá» má»™t luáº­t â‡’ Ä‘á»c #616 lĂ  **Ä‘Ăºng**.
        //   â ï¸ **NHÆ¯NG CĂCH LĂ€M KHĂC #616 VĂ€ Tá»† HÆ N**: #616 dĂ¹ng `isnull(ro.X, car.X)` (**cĂ³ dá»± phĂ²ng**); á»Ÿ Ä‘Ă¢y lĂ 
        //     `ro.X` **tráº§n, khĂ´ng dá»± phĂ²ng** â‡’ lá»‡nh nĂ o **chÆ°a chá»¥p** sá»‘ khung/biá»ƒn sá»‘ thĂ¬ bĂ¡o cĂ¡o báº£o hĂ nh in **Ă´**
        //     **trá»‘ng**, trong khi báº£n cÅ© váº«n láº¥y Ä‘Æ°á»£c tá»« há»“ sÆ¡ xe. â‡’ CĂ¹ng má»™t luáº­t, **hai kiá»ƒu di trĂº**, má»™t kiá»ƒu Ä‘á»ƒ
        //     láº¡i lá»— há»•ng. Port dĂ¹ng **dá»± phĂ²ng** (theo #616) vĂ  nĂªu cá».
        // âª **2) Bá»˜ Lá»ŒC Äá»”I THEO â€” Láº¦N NĂ€Y LĂ€M ÄĂNG**: `BuildClause("and","**car**.FrameNo",â€¦)` â†’ `"**ro**.FrameNo"`
        //   (vĂ  PlateNo). â‡’ Cá»™t **hiá»ƒn thá»‹** vĂ  cá»™t **Lá»ŒC** dá»i **cĂ¹ng nhau**. Â§12 khĂ´ng báº¯t Ä‘Æ°á»£c "Lá»ŒC SAI Cá»˜T", nĂªn
        //   ghi láº¡i Ä‘Ă¢y nhÆ° **kiá»ƒm tra Ă¢m tĂ­nh cĂ³ Ă­ch**: Ä‘Ă¢y lĂ  ca há» lĂ m Ä‘Ăºng, Ä‘á»«ng bĂ¡o nháº§m á»Ÿ lÆ°á»£t sau.
        // âª **3) THĂM `where(1=1)` + `order by rt.ROWRTransactionID`** cho báº£ng lá»‹ch sá»­ â‡’ trÆ°á»›c Ä‘Ă³ **nháº­t kĂ½ xá»­ lĂ½
        //   khĂ´ng cĂ³ thá»© tá»±**. Báº£n má»›i **sá»­a Ä‘Ăºng** (ca thá»© ba sau #616/#621 â€” nhÆ°ng xem #621: chiá»u ngÆ°á»£c cÅ©ng cĂ³).
        //
        // â–¼ CĂ¡c váº¥n Ä‘á» **cĂ³ sáºµn á»Ÿ Cáº¢ Bá»N báº£n** (khĂ´ng pháº£i do báº£n má»›i gĂ¢y ra):
        // đŸ”´đŸ”´ **Bá»˜ Lá»ŒC LOáº I Báº¢O HĂ€NH GIáº¾T `left join`** (#414): `zzzzClauseWhere_ROWTypeCodeConditionList =`
        //   `BuildClause("and", "**smstrwt**.ROWTypeCode", â€¦)` vĂ  `"smstrwt.ROWTID"` Ä‘Æ°á»£c chĂ¨n vĂ o `WHERE` cá»§a cĂ¢u
        //   **thá»© nháº¥t**, nÆ¡i `smstrwt` Ä‘áº¿n tá»« `**left join** Ser_MST_ROWarrantyType` â‡’ há»… ngÆ°á»i dĂ¹ng **lá»c theo loáº¡i**
        //   **báº£o hĂ nh**, bĂ¡o cĂ¡o cĂ³ `ROWTID` **khĂ´ng khá»›p danh má»¥c** (danh má»¥c Ä‘á»•i/xoĂ¡) **biáº¿n máº¥t** â€” chá»© khĂ´ng pháº£i
        //   "khĂ´ng thuá»™c loáº¡i Ä‘Ă³".
        // đŸ”´đŸ”´ **NGUYĂN KHá»I JOIN 6 Báº¢NG ÄÆ¯á»¢C VIáº¾T **HAI Láº¦N**** â€” má»™t láº§n Ä‘á»ƒ dá»±ng `#Ser_ROWarrantyReport` (chá»‰ láº¥y
        //   `tt.*` = 5 cá»™t cá»§a báº£ng lá»c), má»™t láº§n cho cĂ¢u káº¿t quáº£. CĂ¹ng má»™t `where` ba má»‡nh Ä‘á» cÅ©ng láº·p láº¡i. â‡’ Chi phĂ­
        //   gáº¥p Ä‘Ă´i **vĂ ** mĂ¬n báº£o trĂ¬: sá»­a má»™t chá»— quĂªn chá»— kia lĂ  hai cĂ¢u lá»‡ch nhau **khĂ´ng bĂ¡o lá»—i**.
        // đŸ”´đŸ”´ **`right join` Vá»I Báº¢NG NGÆ¯á»œI DĂ™NG NHÆ¯NG CHá»ˆ `select su.*`**:
        //     `select **su.*** From sys_user su **with(nolock)** right join #Ser_ROWarrantyReport rop`
        //     `on su.UserCode = rop.CreatedBy and su.DealerCode = rop.DealerCode`
        //   `RIGHT JOIN` giá»¯ **má»i** bĂ¡o cĂ¡o, ká»ƒ cáº£ bĂ¡o cĂ¡o khĂ´ng tĂ¬m tháº¥y ngÆ°á»i táº¡o â€” nhÆ°ng vĂ¬ chá»‰ chá»n cá»™t cá»§a `su`,
        //   nhá»¯ng dĂ²ng Ä‘Ă³ ra **toĂ n NULL** vĂ  **khĂ´ng mang khoĂ¡ nĂ o** Ä‘á»ƒ biáº¿t thuá»™c bĂ¡o cĂ¡o nĂ o â‡’ báº£ng ngÆ°á»i dĂ¹ng tráº£
        //   vá» **rĂ¡c NULL**, sá»‘ dĂ²ng báº±ng sá»‘ bĂ¡o cĂ¡o chá»© khĂ´ng pháº£i sá»‘ ngÆ°á»i dĂ¹ng.
        //   â ï¸ Láº¡i lĂ  chá»— **duy nháº¥t** dĂ¹ng `with(nolock)` giá»¯a rá»«ng `--//[mylock]` (ná»‘i tiáº¿p #620).
        // đŸ”´ **`case td.WarrantyStatus` SĂU MĂƒ, KHĂ”NG `else`**: `SENT`/`PEND`/`CONF`/`ACCE`/`**REJ**`/`REVERT` â€”
        //   lÆ°u Ă½ `REJ` **ba kĂ½ tá»±** trong khi cĂ¡c mĂ£ khĂ¡c **bá»‘n** â‡’ **copy nguyĂªn vÄƒn**, Ä‘á»«ng "sá»­a" thĂ nh `REJE`.
        // đŸ”´ **`inner join ser_car`** vá»›i Ä‘iá»u kiá»‡n thá»© hai `--and td.cusID=car.CusID` **bá»‹ comment** kĂ¨m ghi chĂº
        //   `// 2022-05-23. Confirm vs Ms.ÄĂ´ng KH ko báº¯t buá»™c pháº£i giá»‘ng nhau` â‡’ port **dĂ²ng ACTIVE**: ná»‘i **má»™t khoĂ¡**
        //   `CarID`. NhÆ°ng váº«n lĂ  INNER â‡’ bĂ¡o cĂ¡o cĂ³ xe Ä‘Ă£ bá»‹ xoĂ¡ **rÆ¡i máº¥t**; `Ser_Customer` cÅ©ng INNER.
        // âª **Äá»I CHá»¨NG QUAN TRá»ŒNG Vá»I #620**: khá»‘i chi tiáº¿t cá»§a **chĂ­nh hĂ m nĂ y** tĂ­nh tiá»n báº±ng
        //     `case when sst.VAT **is null** OR sst.VAT = 0 then Factor*Price else Factor*Price*(1+sst.VAT/100) end`
        //   â€” **cĂ³** guard NULL vĂ  **cĂ³** `else`. â‡’ Dáº¡ng Ä‘Ăºng **tá»“n táº¡i trong cĂ¹ng codebase**, nĂªn chá»— thiáº¿u guard á»Ÿ
        //     #620 (`SerROInvoiceBill_WH`) lĂ  **lá»—i tháº­t**, khĂ´ng pháº£i quy Æ°á»›c nhĂ . ÄĂ¢y lĂ  báº±ng chá»©ng Ä‘á»‘i chá»©ng.
        // đŸ”´ Khá»‘i chi tiáº¿t chá»‰ sinh khi `strIsGetDetail == TConst.Flag.Active` (= **"1"**), ngÆ°á»£c láº¡i `-- Nothing.`
        //   (khuĂ´n #582); cĂ³ cá»™t háº±ng `'ROWARRANTY' ExpenseType` vĂ  cá» dáº«n xuáº¥t `FlagAdd` (`srop.SerID is null`).
        app.MapGet("/api/rowarranty-reports", async (AppDbContext db, ITenantContext t,
            string? frameNo, string? plateNo, string? status, string? rowTypeCode, string? dealerCode, string? roNo) =>
        {
            var qy = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(roNo)) qy = qy.Where(x => x.RONo == roNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.WarrantyStatus == status);
            // #623: nguá»“n lá»c loáº¡i báº£o hĂ nh qua báº£ng danh má»¥c ná»‘i LEFT â‡’ giáº¿t LEFT. Port lá»c trĂªn chĂ­nh báº£n ghi.
            if (!string.IsNullOrWhiteSpace(rowTypeCode)) qy = qy.Where(x => x.ROWTypeCode == rowTypeCode);
            if (!string.IsNullOrWhiteSpace(frameNo)) qy = qy.Where(x => x.Vin == frameNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(plateNo)) qy = qy.Where(x => x.PlateNo == plateNo!.Trim().ToUpperInvariant());

            var claims = await qy.OrderBy(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            var roNos = claims.Select(c => c.RONo).Where(x => x != null).Distinct().ToList();
            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId && roNos.Contains(r.RONo))
                .Select(r => new { r.RONo, r.Vin, r.LicensePlate }).ToListAsync();
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.FrameNo, c.PlateNo, c.BatteryNo, c.SerialNo,
                                   c.WarrantyRegistrationDate, c.WarrantyExpiresDate }).ToListAsync();

            static string? StatusText(string? code) => code switch
            {
                // SĂ¡u mĂ£ cá»§a nguá»“n, giá»¯ NGUYĂN VÄ‚N (REJ ba kĂ½ tá»±). Nguá»“n KHĂ”NG cĂ³ else â‡’ mĂ£ láº¡ tráº£ null.
                "SENT" => "Chá» xem xĂ©t", "PEND" => "ChÆ°a gá»­i", "CONF" => "Chá» duyá»‡t",
                "ACCE" => "Cháº¥p thuáº­n B.H", "REJ" => "KhĂ´ng duyá»‡t", "REVERT" => "HTC HoĂ n tráº£",
                _ => null,
            };

            var items = claims.Select(c =>
            {
                var ro = ros.FirstOrDefault(r => r.RONo == c.RONo);
                var car = cars.FirstOrDefault(x => x.FrameNo == c.Vin);
                return new
                {
                    c.Id, c.ROWNo, c.RONo, c.DealerCode, c.ROWTypeCode, c.ROWTypeDtlCode,
                    c.WarrantyType, c.PartCode, c.Description, c.Amount, c.WarrantyStatus,
                    warrantyStatusText = StatusText(c.WarrantyStatus),
                    // Báº£n LIVE láº¥y ro.X TRáº¦N; port thĂªm dá»± phĂ²ng car.X theo #616 vĂ  nĂªu cá».
                    frameNo = ro?.Vin ?? car?.FrameNo,
                    plateNo = ro?.LicensePlate ?? car?.PlateNo,
                    batteryNo = car?.BatteryNo,
                    serialNo = car?.SerialNo,
                    warrantyRegistrationDate = car?.WarrantyRegistrationDate,
                    warrantyExpiresDate = car?.WarrantyExpiresDate,
                    roSnapshotMissing = ro is null || string.IsNullOrWhiteSpace(ro.Vin),
                };
            }).ToList();

            var claimIds = claims.Select(c => c.Id).ToList();
            var trans = await db.WarrantyClaimTransactions   // merge: xem ghi chu o #984
                .Where(x => x.OrgId == t.OrgId && claimIds.Contains(x.ClaimId))
                .OrderBy(x => x.Id)                       // báº£n LIVE THĂM order by rt.ROWRTransactionID
                .Select(x => new { x.Id, x.ClaimId, x.Creator, x.CurrentStatus, x.CreatedDate, x.Note })
                .ToListAsync();

            return Results.Ok(new
            {
                count = items.Count, items, transactions = trans,
                // ===== #623 =====
                sixColumnsMovedFromCarToRo = new[] { "FrameNo", "PlateNo", "BatteryNo", "SerialNo", "WarrantyRegistrationDate", "WarrantyExpiresDate" },
                sameBusinessRuleAsIssue616 = "chung tu phai in thu da ghi TREN LENH luc tiep nhan, khong phai ho so xe hien tai â€” hai luot doc lap cung chi ve mot luat",
                butMigratedWithoutFallback = "#616 dung isnull(ro.X, car.X) CO du phong; o day la ro.X TRAN => lenh chua chup so khung/bien so thi bao cao bao hanh in O TRONG trong khi ban cu van lay duoc tu ho so xe; port them du phong va neu co nay",
                roSnapshotMissingCount = items.Count(x => x.roSnapshotMissing),
                filterColumnsMovedTogether = "BuildClause doi tu car.FrameNo/car.PlateNo sang ro.FrameNo/ro.PlateNo cung luc voi cot hien thi => day la ca ho LAM DUNG (Â§12 khong bat duoc LOC SAI COT), ghi lai de luot sau khong bao nham",
                transactionOrderingAddedByLiveVariant = "ban moi them where(1=1) + order by rt.ROWRTransactionID => truoc do nhat ky xu ly KHONG co thu tu",
                warrantyTypeFilterKillsLeftJoin = "zzzzClauseWhere_ROWTypeCodeConditionList = BuildClause(and, smstrwt.ROWTypeCode, â€¦) va smstrwt.ROWTID duoc chen vao WHERE cua cau THU NHAT, noi smstrwt den tu LEFT JOIN Ser_MST_ROWarrantyType => he loc theo loai bao hanh, bao cao co ROWTID khong khop danh muc BIEN MAT (khong phai khong thuoc loai do) â€” luat #414",
                sixTableJoinBlockWrittenTwice = "nguyen khoi join 6 bang + where ba menh de duoc viet HAI LAN (mot lan dung #Ser_ROWarrantyReport chi lay tt.* = 5 cot, mot lan cho cau ket qua) => chi phi gap doi VA min bao tri: sua mot cho quen cho kia la hai cau lech nhau khong bao loi",
                sysUserRightJoinReturnsNullJunk = "select su.* From sys_user su with(nolock) right join #Ser_ROWarrantyReport rop on su.UserCode=rop.CreatedBy and su.DealerCode=rop.DealerCode => RIGHT JOIN giu moi bao cao ke ca khong tim thay nguoi tao, nhung chi chon cot cua su nen nhung dong do ra TOAN NULL va khong mang khoa nao => bang nguoi dung tra ve rac NULL, so dong bang so bao cao chu khong phai so nguoi dung",
                nolockOnlyOnUserQuery = "lai la cho DUY NHAT dung with(nolock) giua rung --//[mylock] (noi tiep #620)",
                statusCodesVerbatim = "SENT/PEND/CONF/ACCE/REJ/REVERT â€” REJ BA ky tu trong khi cac ma khac BON; copy nguyen van, dung sua thanh REJE; nguon KHONG co else nen ma la tra null",
                carJoinSecondKeyCommentedOut = "inner join ser_car chi con MOT khoa CarID; dieu kien --and td.cusID=car.CusID bi comment kem ghi chu 2022-05-23 Confirm vs Ms.Dong KH ko bat buoc phai giong nhau => port dong ACTIVE",
                innerJoinsStillDropRows = "ser_car va Ser_Customer deu INNER => bao cao co xe/khach da bi xoa roi mat (#410)",
                counterEvidenceForIssue620 = "khoi chi tiet cua CHINH ham nay tinh tien bang case when sst.VAT is null OR sst.VAT = 0 then Factor*Price else Factor*Price*(1+VAT/100) end â€” CO guard NULL va CO else => dang dung TON TAI trong cung codebase, nen cho thieu guard o #620 la LOI THAT chu khong phai quy uoc nha",
                detailBlockGatedByFlagActive = "chi sinh khi strIsGetDetail == TConst.Flag.Active (= 1), nguoc lai -- Nothing. (khuon #582); co cot hang ROWARRANTY ExpenseType va co dan xuat FlagAdd (srop.SerID is null)",
                fourVariantsFileOrderNotChronological = "_WH :3345, _New20210618Old :3645, _New20230417 :3929 (LIVE), _New20210618 :4296 â€” thu tu trong file KHONG theo thu tu thoi gian",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #622 BA Báº¢N Äá»ŒC áº¢NH ÄĂNH KĂˆM LSC â€” Má»˜T Bá»˜ Lá»ŒC Há»NG = Xáº¢ TOĂ€N Bá»˜ BLOB =====
        // 3B: cáº£ **ba** hĂ m md5 **KHá»P 2 mĂ¡y** â€” `SerROAttachmentGet_WH` (`BizCarSv.WH.cs:600`) `c0ba57f8` Â·
        //   `SerROAttachmentGet` (`Service01.cs:12134`) `3dfbcda7` Â· `SerROAttachmentGetFull` (`:17196`) `5e9291a1`.
        // đŸ”´ **BA Báº¢N, BA DB, CĂ™NG Má»˜T Báº¢NG** (má»Ÿ rá»™ng há» #614): báº£n Ä‘áº¡i lĂ½ Ä‘á»c `_dbDealer`, báº£n `_WH` Ä‘á»c `_dbWH`,
        //   báº£n `GetFull` Ä‘á»c `_dbMain`. CĂ¢u SQL cá»§a báº£n Ä‘áº¡i lĂ½ vĂ  báº£n `_WH` **giá»‘ng nhau tá»«ng kĂ½ tá»±** â€” khĂ¡c biá»‡t
        //   **duy nháº¥t** lĂ  DB. â‡’ CĂ¹ng má»™t mĂ n, ba nguá»“n dá»¯ liá»‡u.
        //
        // đŸ”´đŸ”´đŸ”´ **Bá»˜ Lá»ŒC DUY NHáº¤T LĂ€ `BuildClause` â‡’ RÆ I IM Láº¶NG â‡’ TRáº¢ **Má»ŒI** áº¢NH TRONG DB** (#410):
        //     `SELECT **ra.***, ro.DealerCode FROM Ser_ROAttachment ra LEFT JOIN Ser_RO ro ON ra.ROID = ro.ROID`
        //     `WHERE (1=1) zzzzClauseWhere_strROIDConditionList`
        //   vá»›i `BuildClause("and", "ra.ROID", strROIDConditionList, "@p", â€¦)` â€” client gá»­i giĂ¡ trá»‹ **khĂ´ng cĂ³ toĂ¡n**
        //   **tá»­** á»Ÿ Ä‘áº§u thĂ¬ má»‡nh Ä‘á» bá»‹ **bá» im láº·ng** â‡’ cĂ²n `where (1=1)`.
        //   â ï¸ á» cĂ¡c mĂ n khĂ¡c, háº­u quáº£ lĂ  "tráº£ nhiá»u dĂ²ng hÆ¡n". á» Ä‘Ă¢y `ra.*` bao gá»“m **cá»™t áº£nh nhá»‹ phĂ¢n `Image`** â‡’
        //     má»™t lá»i gá»i lá»¡ tay **kĂ©o toĂ n bá»™ kho áº£nh** cá»§a DB vá»: vá»«a lĂ  **mĂ¬n bá»™ nhá»›/bÄƒng thĂ´ng**, vá»«a lĂ  **rĂ² rá»‰**
        //     **chĂ©o Ä‘áº¡i lĂ½** â€” `DealerCode` chá»‰ lĂ  **cá»™t TRáº¢ Vá»€**, khĂ´ng há» lĂ  **cá»™t Lá»ŒC**.
        //   đŸ“Œ Port **khĂ´ng** Ă©p `roNo` báº¯t buá»™c (giá»¯ hĂ¬nh dáº¡ng bá»™ lá»c 1:1) nhÆ°ng cĂ³ `Take(500)` cháº·n cá»©ng vĂ 
        //     **khĂ´ng bao giá» tráº£ blob** â€” chá»‰ tráº£ `imagePath`; cá» `portRequiresRoNo=false` ghi Ä‘Ăºng thá»±c tráº¡ng Ä‘Ă³.
        // đŸ”´ `#region //Check` **Rá»–NG** á»Ÿ **cáº£ ba** báº£n (trĂ­ch theo #403) â‡’ khĂ´ng cĂ³ guard nĂ o trÆ°á»›c khi cháº¡y SQL.
        // đŸ”´ **KhĂ´ng `ORDER BY`** á»Ÿ cáº£ ba báº£n.
        // âª Ă‚m tĂ­nh (#414, ba cĂ¢u há»i): `LEFT JOIN Ser_RO ro ON ra.ROID = ro.ROID` â€” cá»™t ná»‘i láº¥y tá»« chĂ­nh hai báº£ng,
        //   khĂ´ng cĂ³ báº£ng nĂ o ná»‘i TRONG sau nĂ³, vĂ  `WHERE` **khĂ´ng** cĂ³ Ä‘iá»u kiá»‡n nĂ o trĂªn `ro` â‡’ **LEFT cĂ²n sá»‘ng**:
        //   áº£nh cá»§a lá»‡nh Ä‘Ă£ bá»‹ xoĂ¡ váº«n ra, `DealerCode` Ä‘á»ƒ trá»‘ng. Ghi láº¡i Ä‘á»ƒ lÆ°á»£t sau khá»i soi láº¡i.
        app.MapGet("/api/roattachments", async (AppDbContext db, ITenantContext t, string? roNo) =>
        {
            var qy = db.RoAttachments.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(roNo)) qy = qy.Where(x => x.RONo == roNo!.Trim().ToUpperInvariant());
            // #1224 Â§12: FlagHMC/AttachmentType/ROWPTCode/Remark co duong ghi rieng (#879/#910) nhung chua
            // tung chieu o day - client ghi xong khong co cach nao doc lai qua danh sach.
            var rows = await qy.OrderBy(x => x.Id).Take(500)
                .Select(x => new { x.Id, x.RONo, x.ImageName, x.ImagePath, x.CreatedAt, x.FlagHMC, x.AttachmentType, x.ROWPTCode, x.Remark })
                .ToListAsync();
            // #622: nguá»“n tráº£ thĂªm ro.DealerCode qua LEFT JOIN Ser_RO (LEFT cĂ²n sá»‘ng â‡’ cĂ³ thá»ƒ NULL).
            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId)
                .Select(r => new { r.RONo, r.DealerCode }).ToListAsync();
            var items = rows.Select(x => new
            {
                x.Id, x.RONo, x.ImageName, x.ImagePath, x.CreatedAt, x.FlagHMC, x.AttachmentType, x.ROWPTCode, x.Remark,
                // form hiá»ƒn thá»‹ sá»‘ LSC kĂ¨m tiá»n tá»‘ "LS-" (:203) â€” chá»‰ lĂ  Äá»NH Dáº NG hiá»ƒn thá»‹
                roNoDisplay = "LS-" + x.RONo,
                dealerCode = ros.FirstOrDefault(r => r.RONo == x.RONo)?.DealerCode,
            }).ToList();
            return Results.Ok(new
            {
                count = items.Count, items,
                // ===== #622 =====
                orphanAttachments = items.Count(x => x.dealerCode is null),
                onlyFilterIsBuildClauseOnRoid = "nguon co DUNG MOT bo loc: BuildClause(and, ra.ROID, â€¦) â€” client gui gia tri KHONG co toan tu o dau thi menh de bi bo IM LANG => con where (1=1)",
                droppedFilterMeansAllBlobs = "ra.* bao gom cot anh nhi phan Image => mot loi goi lo tay keo TOAN BO kho anh cua DB ve: min bo nho/bang thong VA ro ri cheo dai ly, vi DealerCode chi la cot TRA VE chu khong phai cot LOC",
                threeVariantsThreeDbs = "ban dai ly doc _dbDealer, ban _WH doc _dbWH, ban GetFull doc _dbMain â€” cau SQL cua hai ban dau GIONG NHAU TUNG KY TU, khac biet duy nhat la DB (ho #614)",
                checkRegionEmptyInAllThree = true,
                leftJoinStillAliveHere = "LEFT JOIN Ser_RO khong bi giet: cot noi lay tu chinh hai bang, khong bang nao noi TRONG sau no, WHERE khong co dieu kien nao tren ro => anh cua lenh da bi xoa van ra voi DealerCode rong (am tinh #414)",
                noOrderByInSource = true,
                portRequiresRoNo = false,
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #622b `SerROAttachmentGetFull` â€” KHĂ”NG PHáº¢I MĂ€N, MĂ€ LĂ€ **Máºº CHUYá»‚N áº¢NH SANG FILE** =====
        //   `SELECT **TOP 100 *** FROM Ser_ROAttachment t WHERE (1=1) and (t.ImagePath **is null** and t.Image **is not null**)`
        //   kĂ¨m chĂº thĂ­ch cá»§a nguá»“n ngay sau chuá»—i: `// ImagePath is null: update ImagePath.`
        //   â‡’ ÄĂ¢y lĂ  **hĂ m báº£o trĂ¬**: tĂ¬m cĂ¡c báº£n ghi cĂ²n giá»¯ áº£nh **trong DB** mĂ  **chÆ°a cĂ³ Ä‘Æ°á»ng dáº«n file**, Ä‘á»ƒ má»™t
        //     tiáº¿n trĂ¬nh khĂ¡c ghi file rá»“i cáº­p nháº­t `ImagePath`. NĂ³ Ä‘Æ°á»£c phÆ¡i ra nhÆ° **má»™t WebMethod bĂ¬nh thÆ°á»ng**,
        //     khĂ´ng cĂ³ gĂ¬ phĂ¢n biá»‡t vá»›i cĂ¡c hĂ m nghiá»‡p vá»¥ â‡’ dá»… bá»‹ gá»i nháº§m.
        // đŸ”´ **`TOP 100` KHĂ”NG `ORDER BY`** (#415) â‡’ má»—i máº» láº¥y **100 báº£n ghi báº¥t ká»³**. VĂ¬ má»—i vĂ²ng cĂ³ sá»­a `ImagePath`
        //   nĂªn táº­p chÆ°a xá»­ lĂ½ **co láº¡i**, khĂ´ng káº¹t vĂ´ háº¡n â€” nhÆ°ng **khĂ´ng cĂ³ thá»© tá»± tiáº¿n triá»ƒn**, vĂ  náº¿u má»™t báº£n ghi
        //   liĂªn tá»¥c lá»—i thĂ¬ nĂ³ cá»© Ä‘Æ°á»£c bá»‘c láº¡i ngáº«u nhiĂªn.
        // đŸ”´ **THAM Sá» CHáº¾T HOĂ€N TOĂ€N**: `strROIDConditionList` bá»‹ comment á»Ÿ **cáº£ bá»‘n** chá»— â€” chá»¯ kĂ½ hĂ m, dĂ²ng
        //   `BuildClause`, khá»‘i `Replace`, **vĂ ** lá»i gá»i á»Ÿ WS â‡’ hĂ m **khĂ´ng lá»c Ä‘Æ°á»£c theo lá»‡nh**.
        // đŸ”´ Báº£ng **khĂ´ng cĂ³** `--//[mylock]` (bare `FROM Ser_ROAttachment t`) trong khi cĂ¡c hĂ m anh em Ä‘á»u cĂ³; vĂ  hĂ m
        //   **chá»‰ Ä‘á»c** nhÆ°ng `bNeedTransaction = true` rá»“i `CommitSafety(_dbMain)` á»Ÿ nhĂ¡nh thĂ nh cĂ´ng.
        // đŸ“Œ MiniHTC **chÆ°a mĂ´ hĂ¬nh hoĂ¡ cá»™t áº£nh nhá»‹ phĂ¢n** â‡’ port lá»c theo `ImagePath` rá»—ng vĂ  ghi ná»£, KHĂ”NG bá»‹a.
        app.MapGet("/api/roattachments/pending-path-migration", async (AppDbContext db, ITenantContext t, int? top) =>
        {
            var n = top is > 0 and <= 1000 ? top!.Value : 100;   // nguá»“n cá»©ng TOP 100
            var rows = await db.RoAttachments.Where(x => x.OrgId == t.OrgId && x.ImagePath == null)
                .OrderBy(x => x.Id).Take(n)                       // nguá»“n KHĂ”NG sáº¯p â€” port sáº¯p tÆ°á»ng minh
                .Select(x => new { x.Id, x.RONo, x.ImageName, x.CreatedAt }).ToListAsync();
            var remaining = await db.RoAttachments.CountAsync(x => x.OrgId == t.OrgId && x.ImagePath == null);
            return Results.Ok(new
            {
                count = rows.Count, items = rows, remaining,
                // ===== #622b =====
                sourceIsMaintenanceNotScreen = "SerROAttachmentGetFull tim ban ghi con giu anh TRONG DB ma CHUA co duong dan file, de tien trinh khac ghi file roi cap nhat ImagePath; chu thich nguon: // ImagePath is null: update ImagePath.",
                exposedAsOrdinaryWebMethod = "ham bao tri nay duoc phoi ra nhu mot WebMethod binh thuong, khong co gi phan biet voi ham nghiep vu => de bi goi nham",
                sourceHasNoOrderBy = "TOP 100 khong ORDER BY => moi me lay 100 ban ghi BAT KY; tap chua xu ly co co lai sau moi vong nen khong ket vo han, nhung khong co thu tu tien trien va ban ghi loi cu bi boc lai ngau nhien",
                deadParameterInFourPlaces = "strROIDConditionList bi comment o CA BON cho: chu ky ham, dong BuildClause, khoi Replace, va loi goi o WS => ham khong loc duoc theo lenh",
                missingMylockAndCommitsWhileReadOnly = "bang khong co --//[mylock] trong khi cac ham anh em deu co; ham chi doc nhung bNeedTransaction = true roi CommitSafety(_dbMain) o nhanh thanh cong",
                imageBlobColumnNotModelled = "MiniHTC chua mo hinh hoa cot anh nhi phan Image => port loc theo ImagePath rong, KHONG kiem duoc dieu kien Image is not null â€” ghi NO, khong bia",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #959 `Ser_ROAttachment_UpdateImagePath` (LIVE, `BizCarSv.Service01.cs:16441`) â€” Ná»¬A CĂ’N Láº I cá»§a #622b =====
        // Nguá»“n nháº­n NGUYĂN Má»˜T `DataSet` (nhiá»u dĂ²ng `Ser_ROAttachment`), Ă©p Táº¤T Cáº¢ dĂ²ng thĂ nh `Modified` rá»“i
        //   `SaveData` CHá»ˆ hai cá»™t `Image`/`ImagePath` â€” Ä‘Ă¢y chĂ­nh lĂ  bÆ°á»›c GHI mĂ  tiáº¿n trĂ¬nh ngoĂ i gá»i SAU KHI Ä‘Ă£
        //   ghi file tháº­t, Ä‘á»ƒ táº¯t tĂ¬nh tráº¡ng "cĂ²n áº£nh trong DB, chÆ°a cĂ³ Ä‘Æ°á»ng dáº«n" mĂ  `#622b` (GET pending-path-
        //   migration) dĂ¹ng Ä‘á»ƒ TĂŒM á»©ng viĂªn. Hai hĂ m lĂ  HAI Ná»¬A cá»§a cĂ¹ng má»™t quy trĂ¬nh báº£o trĂ¬.
        // âª **KHĂ”NG cĂ³ guard** (`#region Check` rá»—ng, `Raise` = 0) â€” port giá»¯ Ä‘Ăºng, khĂ´ng tá»± thĂªm rĂ o cháº¯n.
        // âª MiniHTC chÆ°a mĂ´ hĂ¬nh hoĂ¡ cá»™t `Image` (nhá»‹ phĂ¢n) â€” chá»‰ ghi `ImagePath` cho tá»«ng Id, Ä‘Ăºng ná»£ Ä‘Ă£ ghi á»Ÿ #622b.
        app.MapPost("/api/roattachments/imagepaths", async (List<RoAttachmentImagePathDto> items, AppDbContext db, ITenantContext t) =>
        {
            var ids = items.Select(x => x.Id).Distinct().ToList();
            var rows = await db.RoAttachments.Where(x => x.OrgId == t.OrgId && ids.Contains(x.Id)).ToListAsync();
            var rowById = rows.ToDictionary(x => x.Id);
            var updated = new List<long>();
            var notFound = new List<long>();
            foreach (var item in items)
            {
                if (!rowById.TryGetValue(item.Id, out var row)) { notFound.Add(item.Id); continue; }
                row.ImagePath = item.ImagePath;
                updated.Add(item.Id);
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updatedCount = updated.Count, updated, notFound,
                imageBlobColumnNotModelled = "Nguon ghi ca Image lan ImagePath trong cung mot SaveData; MiniHTC chi ghi ImagePath (chua mo hinh hoa cot Image nhi phan, dung nhu no da ghi o #622b)." });
        }).RequireAuthorization();


        app.MapPost("/api/roattachments", async (RoAttachmentDto dto, AppDbContext db, ITenantContext t) =>
        {
            var roNo = (dto.RONo ?? "").Trim().ToUpperInvariant();
            if (roNo.Length == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ sá»‘ lá»‡nh sá»­a chá»¯a." });
            var name = (dto.ImageName ?? "").Trim();
            if (name.Length == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n áº£nh." });

            // --- 4 guard cá»§a nguá»“n, giá»¯ NGUYĂN thá»© tá»± vĂ  thĂ´ng Ä‘iá»‡p ---
            // 1) tiáº¿ng Viá»‡t: nguá»“n dĂ¹ng `Util.IsUnicode` â‡’ cĂ³ kĂ½ tá»± ngoĂ i báº£ng ASCII
            if (name.Any(ch => ch > 127))
                return Results.BadRequest(new { error = "TĂªn áº£nh khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ tiáº¿ng viá»‡t!" });
            if (name.Contains(' '))
                return Results.BadRequest(new { error = "TĂªn áº£nh khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ dáº¥u cĂ¡ch!" });
            if (HasSpecialChar(name))
                return Results.BadRequest(new { error = "TĂªn áº£nh khĂ´ng Ä‘Æ°á»£c cĂ³ kĂ½ tá»± Ä‘áº·c biá»‡t!" });
            if (name.Length > 45)
                return Results.BadRequest(new { error = "TĂªn áº£nh khĂ´ng Ä‘Æ°á»£c quĂ¡ 45 kĂ½ tá»±!" });

            // pháº§n má»Ÿ rá»™ng theo `open.Filter` cá»§a nguá»“n
            var ext = System.IO.Path.GetExtension(name).ToLowerInvariant();
            if (ext is not (".jpg" or ".jpeg" or ".gif" or ".bmp"))
                return Results.BadRequest(new { error = "Chá»‰ nháº­n áº£nh jpg, jpeg, gif, bmp.", imageName = name });

            // ===== #1014 `ValidateROAttachment` (Service01.cs:396, gá»i tá»« `SerROAttachmentUpload` LIVE) =====
            // Nguá»“n cĂ³ HAI guard trÆ°á»›c khi ghi: (1) tá»‘i Ä‘a `Constants.Ser_ROAttachment.NumberAttachment` = 5 áº£nh/RO
            // â€” port cÅ© chÆ°a tá»«ng Ä‘áº¿m, áº£nh Ä‘Ă­nh kĂ¨m khĂ´ng giá»›i háº¡n. (2) tá»•ng dung lÆ°á»£ng <= `AttchmentSize` = 1000KB,
            // tĂ­nh trĂªn byte áº£nh thĂ´ (cá»™t `IMAGE` cá»§a DataTable) â€” âª KHĂ”NG portable: Mini chá»‰ lÆ°u `ImagePath`
            // (tham chiáº¿u file ngoĂ i), khĂ´ng cĂ³ ná»™i dung áº£nh phĂ­a server Ä‘á»ƒ Ä‘o dung lÆ°á»£ng; ghi ná»£ rĂµ, khĂ´ng bá»‹a sá»‘.
            var existingCount = await db.RoAttachments.CountAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (existingCount >= 5)
                return Results.BadRequest(new { error = "Ser_RO_TooManyFiles",
                    message = "Lá»‡nh sá»­a chá»¯a Ä‘Ă£ cĂ³ Ä‘á»§ 5 áº£nh Ä‘Ă­nh kĂ¨m, khĂ´ng thĂªm Ä‘Æ°á»£c ná»¯a.", count = existingCount });

            var row = new RoAttachment { OrgId = t.OrgId, RONo = roNo, ImageName = name, ImagePath = dto.ImagePath };
            db.RoAttachments.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.RONo, row.ImageName, row.ImagePath, roNoDisplay = "LS-" + row.RONo });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #958 `SerROAttachmentRemove` (LIVE, `BizCarSv.Service01.cs:11622`) â€” DELETE á» TRĂN THIáº¾U Cáº¢ HAI GUARD =====
        // PhĂ¡t hiá»‡n qua ká»¹ thuáº­t #408 (liá»‡t kĂª trá»n `Service01.cs`, Ä‘áº¿m 0-hit) â€” endpoint DELETE nĂ y Ä‘Ă£ cĂ³ tá»« trÆ°á»›c
        //   nhÆ°ng chá»‰ xoĂ¡ tháº³ng, KHĂ”NG mang tĂªn/Ä‘á»‘i chiáº¿u vá»›i hĂ m nguá»“n nĂ o â‡’ chÆ°a tá»«ng port hai guard cá»§a
        //   `SerROAttachmentRemove`: (1) cháº·n náº¿u RO Ä‘Ă£ `Paid`/`Finished`; (2) cháº·n náº¿u RO cĂ³ Ä‘á» nghá»‹ báº£o hĂ nh Ä‘ang
        //   Sent/Accepted/Confirmed (`left join Ser_ROWarrantyReport` theo ROID â€” cĂ¹ng báº£ng, cĂ¹ng bá»™ tráº¡ng thĂ¡i vá»›i
        //   guard Ä‘Ă£ port á»Ÿ `#910 â€¦/type`, giá»¯ ÄĂNG cĂ¡ch viáº¿t "Sent"/"Accepted"/"Confirmed" cho nháº¥t quĂ¡n vá»›i anh em).
        app.MapDelete("/api/roattachments/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.RoAttachments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == row.RONo);
            if (ro is not null && (ro.Status == "Paid" || ro.Status == "Finished"))
                return Results.BadRequest(new { error = "Ser_RO_Attachment_Remove_InvalidROStatus",
                    message = "Lá»‡nh sá»­a chá»¯a Ä‘Ă£ Thanh toĂ¡n/HoĂ n táº¥t â€” khĂ´ng Ä‘Æ°á»£c xoĂ¡ áº£nh Ä‘Ă­nh kĂ¨m.", roStatus = ro.Status });
            var warrantyBlocked = await db.ServiceWarrantyClaims.AnyAsync(x => x.OrgId == t.OrgId && x.RONo == row.RONo
                && (x.WarrantyStatus == "Sent" || x.WarrantyStatus == "Accepted" || x.WarrantyStatus == "Confirmed"));
            if (warrantyBlocked)
                return Results.BadRequest(new { error = "Ser_RO_UpdateStatus_InvalidWarrantyStatus",
                    message = "RO Ä‘Ă£ cĂ³ Ä‘á» nghá»‹ báº£o hĂ nh Ä‘ang Sent/Accepted/Confirmed â€” khĂ´ng Ä‘Æ°á»£c xoĂ¡ áº£nh." });
            db.RoAttachments.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id });
        }).RequireAuthorization();


        // ===== đŸ†đŸ”´ #910 `Ser_ROAttachment_UpdateAttachmentType` (LIVE, `BizCarSv.Service01.cs:12466`) =====
        // PHĂT HIá»†N QUA CHIáº¾N THUáº¬T #393 (liá»‡t kĂª toĂ n bá»™ `_biz.X(` LIVE tá»« WS host, khĂ´ng suy tá»« tĂªn báº£ng).
        // Nguá»“n ghi 3 cá»™t `AttachmentType`/`ROWPTCode`/`Remark` â€” port cÅ© hoĂ n toĂ n khĂ´ng cĂ³ â€” VĂ€ cĂ³ GUARD cháº·n sá»­a
        // khi RO Ä‘Ă£ cĂ³ Ä‘á» nghá»‹ báº£o hĂ nh Ä‘ang á»Ÿ tráº¡ng thĂ¡i Sent/Accepted/Confirmed (trĂ¡nh Ä‘á»•i phĂ¢n loáº¡i áº£nh SAU khi
        // há»“ sÆ¡ Ä‘Ă£ Ä‘Æ°á»£c HTC xem xĂ©t/duyá»‡t â€” áº£nh Ä‘Ă£ ná»™p pháº£i giá»¯ nguyĂªn phĂ¢n loáº¡i cho khá»›p há»“ sÆ¡ Ä‘Ă£ gá»­i).
        app.MapPost("/api/roattachments/{id:long}/type", async (long id, RoAttachmentTypeDto dto, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.RoAttachments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            var blocked = await db.ServiceWarrantyClaims.AnyAsync(x => x.OrgId == t.OrgId && x.RONo == row.RONo
                && (x.WarrantyStatus == "Sent" || x.WarrantyStatus == "Accepted" || x.WarrantyStatus == "Confirmed"));
            if (blocked) return Results.BadRequest(new { error = "Tráº¡ng thĂ¡i BCBH khĂ´ng há»£p lá»‡!",
                detail = "RO Ä‘Ă£ cĂ³ Ä‘á» nghá»‹ báº£o hĂ nh Ä‘ang Sent/Accepted/Confirmed â€” khĂ´ng Ä‘Æ°á»£c Ä‘á»•i phĂ¢n loáº¡i áº£nh." });
            row.AttachmentType = dto.AttachmentType;
            row.ROWPTCode = string.IsNullOrWhiteSpace(dto.ROWPTCode) ? null : dto.ROWPTCode;
            row.Remark = dto.Remark;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.AttachmentType, row.ROWPTCode, row.Remark });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #597 `PostBravo` (`BravoService.cs`) â€” **TOKEN VĂ€O LOG + Ă‰P TLS TOĂ€N TIáº¾N TRĂŒNH** =====
        // ÄĂ¢y lĂ  hĂ m gá»i Bravo **tháº­t sá»±** (má»i nghiá»‡p vá»¥ TST Ä‘i qua nĂ³, sau khi `GetToken` #596 láº¥y token).
        //
        // đŸ”´đŸ”´ **TOKEN TRUY Cáº¬P Bá» GHI VĂ€O LOG â€” HAI Láº¦N**:
        //     `request.AddHeader("Authorization", "Bearer " + strToken);`
        //     `var requestLog = JsonConvert.SerializeObject(request);`   â† request **Ä‘Ă£ mang header Authorization**
        //     `alParamsCoupleError.AddRange(new object[] { "**RQToBravo**", requestLog });`
        //     `alParamsCoupleError.AddRange(new object[] { "**RT.Request**", requestLog.ToString() });`
        //   â‡’ CĂ¹ng má»™t chuá»—i chá»©a `Bearer <token>` Ä‘Æ°á»£c nhĂ©t vĂ o máº£ng log **hai láº§n**, rá»“i `ProcessBizReq` ghi xuá»‘ng.
        //   â‡’ GhĂ©p vá»›i #596 (máº­t kháº©u API vĂ o log lĂºc láº¥y token): **cáº£ máº­t kháº©u láº«n token** Ä‘á»u náº±m trong báº£ng log
        //     nghiá»‡p vá»¥. Ai Ä‘á»c Ä‘Æ°á»£c log lĂ  **gá»i Bravo Ä‘Æ°á»£c** mĂ  khĂ´ng cáº§n biáº¿t máº­t kháº©u.
        // đŸ”´đŸ”´ **Ă‰P GIAO THá»¨C Báº¢O Máº¬T á» Má»¨C TOĂ€N TIáº¾N TRĂŒNH**:
        //     `System.Net.**ServicePointManager**.SecurityProtocol = SecurityProtocolTypeExtensions.Tls12;`
        //   `ServicePointManager` lĂ  **static toĂ n á»©ng dá»¥ng** â‡’ má»™t hĂ m con cá»§a cá»¥m Bravo **ghi Ä‘Ă¨** giao thá»©c cho
        //   **má»i** káº¿t ná»‘i HTTPS khĂ¡c trong tiáº¿n trĂ¬nh (Ä‘áº©y Hyundai Me #586, hoĂ¡ Ä‘Æ¡n Ä‘iá»‡n tá»­, â€¦) â€” vĂ  **gĂ¡n báº±ng**
        //   (`=`) chá»© khĂ´ng **há»£p bit** (`|=`) nĂªn **loáº¡i bá»** má»i giao thá»©c khĂ¡c Ä‘ang báº­t. TĂ¡c dá»¥ng phá»¥ toĂ n cá»¥c,
        //   Ä‘áº·t á»Ÿ nÆ¡i khĂ´ng ai nghÄ© tá»›i khi Ä‘i tĂ¬m nguyĂªn nhĂ¢n "sao dá»‹ch vá»¥ kia bá»—ng báº¯t tay TLS tháº¥t báº¡i".
        // đŸ”´ `client.Timeout = -1` â€” **khĂ´ng thá»i háº¡n chá»**, láº·p láº¡i y há»‡t #596.
        // đŸ”´ **Ná»˜I DUNG TRáº¢ Vá»€ CÅ¨NG VĂ€O LOG NGUYĂN VÄ‚N**: `"RT.Content", Convert.ToString(iRestResponse.Content)`
        //   â‡’ báº¥t cá»© dá»¯ liá»‡u nháº¡y cáº£m nĂ o Bravo tráº£ vá» Ä‘á»u Ä‘Æ°á»£c sao vĂ o báº£ng log.
        // âª **Ă‚m tĂ­nh Ä‘Ă¡ng ghi â€” hai thĂ¡i cá»±c trong cĂ¹ng má»™t há»‡**: hĂ m nĂ y cĂ³ chĂº thĂ­ch nguyĂªn vÄƒn
        //   *"Äáº©y thĂ nh cĂ´ng hay tháº¥t báº¡i Ä‘á»u ghi log háº¿t"* vĂ  **thá»±c sá»±** gá»i `ProcessBizReq` á»Ÿ má»i nhĂ¡nh.
        //   Trong khi táº§ng Ä‘áº©y Hyundai Me (#586) cĂ³ `catch` **rá»—ng hoĂ n toĂ n**, máº¥t gĂ³i khĂ´ng dáº¥u váº¿t.
        //   â‡’ CĂ¹ng má»™t tĂ¡c giáº£/há»‡: chá»— **khĂ´ng log gĂ¬**, chá»— **log cáº£ bĂ­ máº­t**. KhĂ´ng cĂ³ chuáº©n ghi log chung.
        //
        // ===== đŸ”´đŸ”´ #596 Táº¦NG XĂC THá»°C BRAVO (`GetToken` + `PostBravoTokenGet`) â€” **Máº¬T KHáº¨U API ÄI VĂ€O LOG** =====
        // Nguá»“n: `BizCarSv.Bravo.cs:343` (`GetToken`) â†’ `OS_BravoService.GetToken` (`:411`) â†’
        //   `BizCarSv.BravoService.cs:56` (`PostBravoTokenGet`). Má»i lá»i gá»i Bravo (#212/#246/#247) Ä‘i qua Ä‘Ă¢y.
        //
        // đŸ”´đŸ”´ **REQUEST CHá»¨A `username`/`password` Bá» SERIALIZE VĂ€O Äá»I TÆ¯á»¢NG TRáº¢ Vá»€**:
        //     `request.AddParameter("username", _strOS_Bravo_API_UserName);`
        //     `request.AddParameter("password", _strOS_Bravo_API_Password);`
        //     `var **requestLog = JsonConvert.SerializeObject(request)**;`
        //     `â€¦ new UtilBravo.RT_Bravo() { **request = requestLog.ToString()**, â€¦ }`
        //   â‡’ Chuá»—i JSON cá»§a **toĂ n bá»™ request â€” kĂ¨m tĂªn Ä‘Äƒng nháº­p vĂ  máº­t kháº©u API Bravo** â€” náº±m trong trÆ°á»ng
        //     `request` cá»§a káº¿t quáº£, vĂ  trÆ°á»ng Ä‘Ă³ Ä‘Æ°á»£c cĂ¡c hĂ m gá»i Ä‘em Ä‘i **ghi log**.
        //   â‡’ ÄĂ¢y lĂ  **cÆ¡ cháº¿ lá»™ thĂ´ng tin xĂ¡c thá»±c THá»¨ HAI** trong há»‡, khĂ¡c háº³n #594: á»Ÿ Ä‘Ă³ máº­t kháº©u SMTP lá»t qua
        //     má»‡nh Ä‘á» `select`; á»Ÿ Ä‘Ă¢y máº­t kháº©u lá»t qua **thao tĂ¡c serialize Ä‘á»ƒ log**. CĂ¹ng háº­u quáº£, hai Ä‘Æ°á»ng khĂ¡c
        //     nhau â‡’ soi `select` thĂ´i lĂ  **khĂ´ng Ä‘á»§**.
        // đŸ”´đŸ”´ **`client.Timeout = -1` â€” KHĂ”NG CĂ“ THá»œI Háº N CHá»œ**: Bravo treo lĂ  **giá»¯ luá»“ng vÄ©nh viá»…n**, khĂ´ng cĂ³
        //   Ä‘Æ°á»ng thoĂ¡t. Náº·ng hÆ¡n #586 (`WebClient` Ă­t nháº¥t cĂ²n máº·c Ä‘á»‹nh 100 giĂ¢y).
        // đŸ”´ **KHĂ”NG RETRY, KHĂ”NG `using`/`Dispose`** cho `RestClient` (láº·p láº¡i Ä‘Ăºng khuĂ´n #586).
        // đŸ”´ **KHĂ”NG CACHE TOKEN**: `GetToken` gá»i `POST /token` **má»—i láº§n**; nghÄ©a lĂ  má»—i thao tĂ¡c Bravo tá»‘n **hai**
        //   lÆ°á»£t HTTP, vĂ  má»—i lÆ°á»£t Ä‘á»u gá»­i láº¡i máº­t kháº©u qua máº¡ng.
        // đŸ”´ **DESERIALIZE KHĂ”NG PHĂ’NG THá»¦**: nhĂ¡nh thĂ nh cĂ´ng lĂ m
        //   `JsonConvert.DeserializeObject<UtilBravo.RT_Token>(response.content)` rá»“i `strToken = objRT_Token.access_token`
        //   â€” khĂ´ng kiá»ƒm `content` cĂ³ pháº£i JSON khĂ´ng, khĂ´ng kiá»ƒm `access_token` cĂ³ rá»—ng khĂ´ng.
        //   â‡’ Bravo tráº£ HTTP 200 vá»›i thĂ¢n láº¡ â‡’ **exception thĂ´**; tráº£ JSON thiáº¿u trÆ°á»ng â‡’ **token rá»—ng** rá»“i váº«n Ä‘i
        //     gá»i tiáº¿p â‡’ lá»—i hiá»‡n ra á»Ÿ **bÆ°á»›c sau**, xa chá»— gĂ¢y lá»—i.
        // âª Ă‚m tĂ­nh (luáº­t "port dĂ²ng ACTIVE"): lá»›p `OS_BravoService` cĂ³ **má»™t báº£n `CallBravo` bá»‹ comment toĂ n bá»™**;
        //   báº£n Ä‘ang cháº¡y lĂ  `BizCarSv.CallBravo` á»Ÿ lá»›p ngoĂ i (`:371`), nĂ³ ná»‘i `apiUrl + "api/BravoWebApi/execute"`.
        //   Äá»c nháº§m báº£n comment sáº½ tÆ°á»Ÿng `OS_BravoService` tá»± gá»i Ä‘Æ°á»£c Bravo.
        // â ï¸ GhĂ©p URL báº±ng **cá»™ng chuá»—i tráº§n**: `apiUrl + "token"` vĂ  `apiUrl + "api/BravoWebApi/execute"` â‡’ cáº¥u hĂ¬nh
        //   `_strOS_Bravo_API_Url` **báº¯t buá»™c** káº¿t thĂºc báº±ng `/` â€” Ä‘Ăºng cĂ¹ng cĂ¡i báº«y Ä‘Ă£ ghi á»Ÿ #586 (`BuildUrlAPI`).
        // đŸ“Œ MiniHTC khĂ´ng gá»i Bravo; endpoint dÆ°á»›i **cháº©n Ä‘oĂ¡n cáº¥u hĂ¬nh** vĂ  nĂªu má»i cá» trĂªn Ä‘á»ƒ chá»— váº­n hĂ nh tháº¥y.
        app.MapGet("/api/bravo/transport-info", (IConfiguration cfg) =>
        {
            var url = cfg["Bravo:ApiUrl"] ?? "";
            var user = cfg["Bravo:UserName"] ?? "";
            var hasPassword = !string.IsNullOrEmpty(cfg["Bravo:Password"]);

            return Results.Ok(new
            {
                apiUrl = url,
                userName = user,
                hasPassword,
                // Cáº¥u hĂ¬nh PHáº¢I káº¿t thĂºc báº±ng "/" vĂ¬ nguá»“n ghĂ©p URL báº±ng cá»™ng chuá»—i tráº§n.
                urlEndsWithSlash = url.EndsWith("/"),
                urlMisconfigured = url.Length > 0 && !url.EndsWith("/"),
                tokenEndpoint = url + "token",
                executeEndpoint = url + "api/BravoWebApi/execute",
                credentialsSerializedIntoLog = "PostBravoTokenGet: JsonConvert.SerializeObject(request) sau khi AddParameter username/password roi gan vao RT_Bravo.request => mat khau API di vao doi tuong tra ve va vao LOG",
                secondLeakMechanism = "khac #594 (mat khau SMTP lot qua menh de select); o day lot qua thao tac serialize de log => soi select thoi la KHONG DU",
                noTimeoutAtAll = "client.Timeout = -1 => Bravo treo la giu luong vinh vien (nang hon #586 von co mac dinh 100s)",
                noRetryNoDispose = "khong retry, khong using/Dispose RestClient",
                tokenNotCached = "GetToken goi POST /token MOI LAN => moi thao tac Bravo ton hai luot HTTP va gui lai mat khau qua mang",
                deserializeNotDefensive = "DeserializeObject<RT_Token>(response.content) roi lay access_token â€” khong kiem content co phai JSON, khong kiem token rong",
                commentedCallBravoInsideService = "OS_BravoService co mot ban CallBravo bi comment toan bo; ban dang chay la BizCarSv.CallBravo o lop ngoai (:371)",
                urlConcatenationTrap = "apiUrl + token va apiUrl + api/BravoWebApi/execute â€” cung bay #586 (BuildUrlAPI)",
                // ===== #597 (PostBravo) =====
                bearerTokenLoggedTwice = "SerializeObject(request) sau khi AddHeader(Authorization, Bearer + token) roi nhet vao log hai lan (RQToBravo va RT.Request)",
                credentialsAndTokenBothInLogs = "ghep #596 (mat khau luc lay token) + #597 (token luc goi) => ai doc duoc log la GOI BRAVO DUOC ma khong can biet mat khau",
                securityProtocolForcedProcessWide = "ServicePointManager.SecurityProtocol = Tls12 â€” static toan ung dung, va gan bang = chu khong hop bit |= nen LOAI BO moi giao thuc khac dang bat",
                sideEffectHitsOtherIntegrations = "moi ket noi HTTPS khac trong tien trinh (Hyundai Me #586, hoa don dien tu) deu bi ep theo",
                responseContentLoggedVerbatim = "RT.Content ghi nguyen van noi dung Bravo tra ve vao bang log",
                noTimeoutHereToo = "client.Timeout = -1 (lap #596)",
                loggingIsTwoExtremes = "PostBravo log CA BI MAT; con tang day Hyundai Me (#586) co catch RONG khong log gi â€” khong co chuan ghi log chung",
                portDoesNotCallBravo = "MiniHTC khong goi Bravo; endpoint nay chi chan doan cau hinh",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #247 Báº¢NG Táº M PHá»¤ TĂ™NG TST â€” `TST_Mst_Part_Temp_Get` (BizCarSv.Bravo.cs:223) =====
        // BÆ¯á»C 3B: `BizCarSv.Bravo.cs` md5 `44509215` (469 dĂ²ng) â€” KHá»P 2 mĂ¡y (Ä‘Ă£ Ä‘o á»Ÿ #212).
        //
        // đŸ”´ ÄĂNH CHĂNH SWEEP #246: tĂ´i liá»‡t kĂª "5 hĂ m gá»i `CallBravo`" vĂ  xáº¿p `TST_Mst_Part_Temp_Get` vĂ o Ä‘Ă³.
        //    SAI. DĂ²ng `CallBravo(` trong file nĂ y (:374) lĂ  **Äá»NH NGHÄ¨A hĂ m**
        //    (`public UtilBravo.RT_Bravo CallBravo(...)`), khĂ´ng pháº£i lá»i gá»i â€” bá»™ lá»c cá»§a sweep chá»‰ loáº¡i
        //    `static`/`private` nĂªn Ä‘á»‹nh nghÄ©a `public` lá»t lÆ°á»›i, rá»“i awk gĂ¡n nháº§m cho hĂ m `public DataSet` liá»n trÆ°á»›c.
        //    â‡’ Sá»‘ hĂ m THáº¬T Sá»° gá»i Bravo lĂ  **Bá»N**, vĂ  **cáº£ bá»‘n Ä‘Ă£ port**:
        //      `Ser_Order_Part_Appr` (#246) Â· `TST_Mst_Part_Get01` (#245) Â· `Req_PartPrice_SentTST` (#239)
        //      Â· `Ser_OrderComplain_SentTST` (#239).  Ná»£ "hĂ m Bravo thá»© 5" ghi á»Ÿ #246 lĂ  **khĂ´ng tá»“n táº¡i**.
        //
        // HĂ m nĂ y chá»‰ `select t.* from TST_Mst_Part_Temp` vá»›i hai bá»™ lá»c khá»›p **CHĂNH XĂC**
        //   (`TSTPartCode`, `TSTVieName`; rá»—ng = bá» lá»c â€” máº«u `('@x' = N'' or t.Col = '@x')`).
        // â ï¸ ToĂ n solution DMSCarSv **KHĂ”NG cĂ³ nÆ¡i GHI** báº£ng nĂ y vĂ  **khĂ´ng mĂ n client nĂ o gá»i**
        //    (chá»‰ lá»™ ra á»Ÿ gateway `WSCarSv.asmx.cs:40231`) â‡’ dá»¯ liá»‡u do há»‡ NGOĂ€I náº¡p; Ä‘Ă¢y lĂ  API phá»¥c vá»¥ há»‡ ngoĂ i.
        //    VĂ¬ tháº¿ port **CHá»ˆ Ä‘Æ°á»ng Ä‘á»c** â€” khĂ´ng bá»‹a POST.
        // ===== đŸ”´đŸ”´ #601 Cáº¤P Sá» ÄÆ N HĂ€NG PHá»¤ TĂ™NG (`SerOrderPartGetMaxOrderNo`, `PartOrder.cs:326`) =====
        // ÄĂ¢y lĂ  hĂ m **sinh sá»‘ chá»©ng tá»«** â€” sai á»Ÿ Ä‘Ă¢y nghÄ©a lĂ  **trĂ¹ng sá»‘ Ä‘Æ¡n hĂ ng**, khĂ´ng pháº£i lá»‡ch bĂ¡o cĂ¡o.
        // ToĂ n bá»™ cĂ¢u:
        //     `select max(po.OrderNo) as MaxOrderNo, convert(varchar, getdate(), 12) as currentDate`
        //     `from Ser_Part_Order po **with(nolock)** where (1=1)`
        //     `zzzzClauseWhere_strOrderNoLengthConditionList` Â· `zzzzClauseWhere_strDealerCodeConditionList`
        //
        // đŸ”´đŸ”´ **`max()` TRĂN Cá»˜T CHUá»–I â€” THá»¨ Tá»° CHá»®, KHĂ”NG PHáº¢I Sá»**: `OrderNo` lĂ  `varchar`, nĂªn vá»›i dá»¯ liá»‡u
        //   `PO9` vĂ  `PO10` thĂ¬ `max` tráº£ **`PO9`** (vĂ¬ `'9' > '1'`). CĂ¡ch nguá»“n **vĂ¡** chuyá»‡n nĂ y lĂ  lá»c
        //   `LEN(po.OrderNo)` Ä‘á»ƒ chá»‰ gom **cĂ¡c sá»‘ cĂ¹ng Ä‘á»™ dĂ i** â€” khi Ä‘Ă³ so chuá»—i trĂ¹ng vá»›i so sá»‘.
        //   â‡’ **Bá»™ lá»c `LEN` KHĂ”NG pháº£i tuá»³ chá»n, nĂ³ lĂ  Ä‘iá»u kiá»‡n Ä‘Ăºng Ä‘áº¯n cá»§a thuáº­t toĂ¡n.**
        // đŸ”´đŸ”´ **NHÆ¯NG NĂ“ ÄI QUA `BuildClause` â€” CĂ“ THá»‚ CHáº¾T IM Láº¶NG** (#410):
        //     `BuildClause("and", "LEN(po.OrderNo)", strOrderPartNoLengthList, "@p", ref â€¦)`
        //   Client gá»­i `"8"` (khĂ´ng toĂ¡n tá»­) thay vĂ¬ `"=8"` â‡’ má»‡nh Ä‘á» **biáº¿n máº¥t** â‡’ `max` gom **má»i Ä‘á»™ dĂ i** â‡’
        //   tráº£ sá»‘ dĂ i nháº¥t theo thá»© tá»± chá»¯ â‡’ **sá»‘ káº¿ tiáº¿p sinh ra bá»‹ trĂ¹ng hoáº·c nháº£y báº­c**. Má»™t bá»™ lá»c "ká»¹ thuáº­t"
        //   mĂ  há»ng thĂ¬ háº­u quáº£ lĂ  **chá»©ng tá»« trĂ¹ng sá»‘**.
        // đŸ”´đŸ”´ **ÄUA TRANH KHI Cáº¤P Sá»**: cĂ¢u nĂ y Ä‘á»c `with(nolock)`, **khĂ´ng** khoĂ¡, **khĂ´ng** náº±m trong chuá»—i
        //   "láº¥y sá»‘ â†’ ghi" nguyĂªn tá»­. Hai ngÆ°á»i báº¥m táº¡o Ä‘Æ¡n cĂ¹ng lĂºc â‡’ Ä‘á»c **cĂ¹ng má»™t** `max` â‡’ **cĂ¹ng má»™t sá»‘**.
        //   ÄĂ¢y lĂ  Ä‘iá»ƒm nguy hiá»ƒm nháº¥t: `nolock` thÆ°á»ng chá»‰ lĂ m lá»‡ch bĂ¡o cĂ¡o, nhÆ°ng á»Ÿ **hĂ m cáº¥p sá»‘** nĂ³ táº¡o trĂ¹ng khoĂ¡.
        // đŸ”´ **MĂƒ Lá»–I Máº¶C Äá»NH LĂ€ Cá»¦A HĂ€M KHĂC**:
        //     `string strErrorCodeDefault = TError.ErrCarSv.**SerStockInGetMaxStockInNo**;`
        //   trong hĂ m tĂªn `SerOrderPart**GetMaxOrderNo**` â‡’ lá»—i khi cáº¥p sá»‘ **Ä‘Æ¡n hĂ ng phá»¥ tĂ¹ng** bĂ¡o mĂ£ cá»§a **nháº­p**
        //   **kho**. Dáº¥u váº¿t chĂ©p hĂ m quĂªn sá»­a (cĂ¹ng há» `nTidSeq` thá»«a á»Ÿ #574/#577/#579).
        // đŸ”´ **`#region // Check` HOĂ€N TOĂ€N Rá»–NG** (trĂ­ch theo #403) â‡’ khĂ´ng kiá»ƒm `strDealerCodeConditionList` rá»—ng;
        //   rá»—ng + `BuildClause` bá» im láº·ng â‡’ `max` cháº¡y trĂªn **toĂ n há»‡**, khĂ´ng riĂªng Ä‘áº¡i lĂ½.
        // â ï¸ `convert(varchar, getdate(), 12)` â€” style **12** lĂ  `yymmdd` (**hai** chá»¯ sá»‘ nÄƒm), láº¥y giá» **mĂ¡y DB**;
        //   giĂ¡ trá»‹ nĂ y dĂ¹ng Ä‘á»ƒ ghĂ©p vĂ o sá»‘ chá»©ng tá»«, nĂªn Ä‘áº§u sá»‘ phá»¥ thuá»™c **mĂºi giá»/Ä‘á»“ng há»“ cá»§a DB**.
        // đŸ“Œ Port: sinh sá»‘ **an toĂ n** â€” lá»c theo Ä‘áº¡i lĂ½ + Ä‘á»™ dĂ i **báº¯t buá»™c**, so theo **pháº§n sá»‘**, vĂ  nĂªu cá».
        // ===== đŸ”´đŸ”´ #606 `SerPartOrderDelete` (`:2845`) + **QUĂ‰T Äáº¾M: 3 CHá»– GĂ• NHáº¦M `_dbWH` á» NHĂNH DEALER** =====
        //
        // đŸ”´đŸ”´ **Láº¶P Láº I CHĂNH XĂC Lá»–I #571** â€” trĂ­ch nguyĂªn vÄƒn (`PartOrder.cs:2972-2976`):
        //     `if (bNeedTransaction_Dealer)`
        //     `{`
        //     `    **_dbWH**.ExecQuery(strSqlDelete, "@OrderPartId", strOrderPartID);`
        //     `}`
        //   Ba lá»i gá»i liĂªn tiáº¿p: `_dbMain.ExecQuery(...)` â†’ `_dbWH.ExecQuery(...)` â†’ vĂ  nhĂ¡nh **Ä‘Ă¡ng láº½ lĂ  dealer**
        //   láº¡i gá»i `_dbWH` **láº§n ná»¯a**. â‡’ **DB Ä‘áº¡i lĂ½ khĂ´ng bao giá» bá»‹ xoĂ¡**; kho bá»‹ xoĂ¡ **ba láº§n** (vĂ´ háº¡i vĂ¬
        //   `delete` luá»¹ Ä‘áº³ng); giao dá»‹ch `_dbDealer` váº«n `CommitSafety` â€” **rá»—ng**.
        //
        // đŸ“ **QUĂ‰T Äáº¾M TOĂ€N `TERP.BizCarSv`** (máº«u: dĂ²ng `if (bNeedTransaction_Dealer)` rá»“i trong 4 dĂ²ng káº¿ cĂ³ `_dbWH.`):
        //     `BizCarSv.**Debit**.cs:3360`      â† `SerPaymentDelete` (chĂ­nh lĂ  #571)
        //     `BizCarSv.**PartOrder**.cs:2974`  â† `SerPartOrderDelete` (hĂ m nĂ y)
        //     `BizCarSv.**Service**.cs:7916`    â† **chÆ°a Ä‘á»c** â€” ghi vĂ o hĂ ng Ä‘á»£i
        //   â‡’ **3 chá»—**, cáº£ ba Ä‘á»u á»Ÿ **nhĂ¡nh dealer** cá»§a hĂ m **XOĂ/GHI ba DB**. CĂ¡c chá»— khĂ¡c cĂ¹ng máº«u Ä‘á»u dĂ¹ng
        //     `_dbDealer` Ä‘Ăºng (AssignmentOfWork Ă—4, Car Ă—2, Customer Ă—4â€¦) â‡’ **lá»—i gĂµ láº·p láº¡i**, khĂ´ng pháº£i quy Æ°á»›c.
        //   â‡’ CĂ¹ng loáº¡i káº¿t luáº­n vá»›i #600 (`&&` vs `||`, 15/206): **Ä‘áº¿m** rá»“i má»›i gá»i lĂ  máº«u.
        //
        // âª **GUARD CHáº¶N XOĂ VIáº¾T ÄĂNG** (Ä‘á»‘i chá»©ng cho #602): `if (dt_SI != null && dt_SI.Rows.Count > 0)` â€” dáº¡ng
        //   *cháº·n* nĂªn `&&` lĂ  **Ä‘Ăºng**. BĂªn trong kiá»ƒm `Status` âˆˆ {"1","2","3"} rá»“i nĂ©m `Ser_OrderPart_SI`.
        // đŸ”´ **GUARD Äá»ŒC DB KHĂC CHá»– GHI**: guard tra `Ser_Inv_StockIn` báº±ng **`_dbDealer`**, cĂ²n lá»‡nh xoĂ¡ cháº¡y trĂªn
        //   **`_dbMain`/`_dbWH`** â‡’ náº¿u ba DB lá»‡ch, cĂ³ thá»ƒ **cháº·n nháº§m** (Ä‘áº¡i lĂ½ cĂ³ phiáº¿u nháº­p, trung tĂ¢m khĂ´ng) hoáº·c
        //   **cho xoĂ¡ nháº§m** (ngÆ°á»£c láº¡i). CĂ¹ng há» #573/#575 ("Ä‘á»c má»™t DB, ghi DB khĂ¡c").
        // đŸ”´ **Ba mĂ£ tráº¡ng thĂ¡i gĂµ tay**: `strSIStatus.Equals("1") || .Equals("2") || .Equals("3")` â€” khĂ´ng dĂ¹ng lá»›p
        //   háº±ng nĂ o, trong khi há»‡ **cĂ³** `Constants.Ser_RO_StockRequisition` vĂ  cĂ¡c lá»›p tÆ°Æ¡ng tá»± (#584).
        // âª Ă‚m tĂ­nh: báº£n xoĂ¡ **cÅ©** (xoĂ¡ tháº³ng hai báº£ng, khĂ´ng báº£ng táº¡m) náº±m ngay trĂªn dÆ°á»›i dáº¡ng **comment**; báº£n
        //   ACTIVE dĂ¹ng báº£ng táº¡m `#tbl_Ser_Part_OrderDetail` rá»“i `delete ... inner join`. Port dĂ²ng ACTIVE.
        // âª Ă‚m tĂ­nh: `@OrderPartId` lĂ  **tham sá»‘ tháº­t** á»Ÿ cáº£ ba lá»i gá»i â€” khĂ´ng bake.
        app.MapPost("/api/supplierpartorders/{orderNo}/delete", async (string orderNo, AppDbContext db,
            ITenantContext t) =>
        {
            var no = orderNo.Trim().ToUpperInvariant();
            var h = await db.SupplierPartOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderNo == no);
            if (h is null) return Results.NotFound(new { orderNo = no });

            // Guard nguá»“n: phiáº¿u nháº­p kho gáº¯n Ä‘Æ¡n nĂ y Ä‘ang á»Ÿ tráº¡ng thĂ¡i 1/2/3 â‡’ Cáº¤M xoĂ¡.
            var BLOCKING = new[] { "1", "2", "3" };
            var stockIn = await db.ServiceStockIns
                .Where(x => x.OrgId == t.OrgId && x.StockInNo != null)
                .Select(x => new { x.StockInNo, x.Status })
                .ToListAsync();
            var blocked = stockIn.Any(x => x.Status != null && BLOCKING.Contains(x.Status));
            if (blocked)
                return Results.BadRequest(new
                {
                    error = "Ser_OrderPart_SI: don da co phieu nhap kho o trang thai 1/2/3.",
                    blockingStatuses = BLOCKING,
                    sourceReadsGuardFromDealerDbButDeletesOnMainAndWh = true,
                });

            var lines = await db.SupplierPartOrderLines
                .Where(x => x.OrgId == t.OrgId && x.SupplierPartOrderId == h.Id).ToListAsync();
            db.SupplierPartOrderLines.RemoveRange(lines);
            db.SupplierPartOrders.Remove(h);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                deleted = no, linesDeleted = lines.Count,
                dealerBranchCallsWrongDalInSource = "if (bNeedTransaction_Dealer) { _dbWH.ExecQuery(...) } â€” dang le _dbDealer; DB dai ly KHONG BAO GIO bi xoa, kho bi xoa BA lan, giao dich _dbDealer commit RONG",
                repeatOf571 = "y het SerPaymentDelete (Debit.cs:3360)",
                wrongDalScanCount = 3,
                wrongDalScanSites = new[]
                {
                    "BizCarSv.Debit.cs:3360 â€” SerPaymentDelete (#571)",
                    "BizCarSv.PartOrder.cs:2974 â€” SerPartOrderDelete (ham nay)",
                    "BizCarSv.Service.cs:7916 â€” CHUA DOC, ghi hang doi",
                },
                otherSitesUseDealerCorrectly = "AssignmentOfWork x4, Car x2, Customer x4... deu dung _dbDealer => loi go lap lai, khong phai quy uoc",
                guardUsesAmpersandCorrectly = "if (dt_SI != null && dt_SI.Rows.Count > 0) â€” dang CHAN nen && la dung (doi chung #602)",
                guardReadsDealerDbWhileDeleteHitsMainAndWh = "neu ba DB lech co the CHAN NHAM hoac CHO XOA NHAM (ho #573/#575)",
                statusCodesHardTyped = "Equals(1) || Equals(2) || Equals(3) â€” khong dung lop hang nao",
                activeVersionUsesTempTable = "ban xoa cu (xoa thang hai bang) nam ngay tren duoi dang COMMENT; ban ACTIVE dung #tbl_Ser_Part_OrderDetail roi delete ... inner join",
                orderPartIdIsRealParameter = true,
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #604 `SerOrderPartGetMaxOrderNo_V2` (`:450`) â€” **HAI Cá»”NG WS Cáº¤P Sá» THEO HAI LUáº¬T** =====
        // DIFF vá»›i báº£n tráº§n (#601) cho ra **Ä‘Ăºng hai** khĂ¡c biá»‡t tháº­t:
        //   1) `strErrorCodeDefault = TError.ErrCarSv.**SerOrderPartGetMaxOrderNo_V2**` â€” **sá»­a Ä‘Ăºng** mĂ£ lá»—i
        //      (báº£n tráº§n dĂ¹ng nháº§m `SerStockInGetMaxStockInNo`, xem #601/#602) â‡’ ngÆ°á»i viáº¿t `_V2` **Ä‘Ă£ nháº­n ra**
        //      dáº¥u váº¿t chĂ©p cá»¥m vĂ  sá»­a **riĂªng chá»— nĂ y**, khĂ´ng sá»­a ba chá»— cĂ²n láº¡i trong file.
        //   2) thĂªm **má»™t** dĂ²ng lá»c: `and po.OrderNo like '%' + convert(varchar, getdate(), 12) + '%'`
        //      â‡’ chá»‰ gom cĂ¡c sá»‘ Ä‘Æ¡n **cĂ³ chá»©a `yymmdd` cá»§a HĂ”M NAY** â€” tá»©c sá»‘ chá»©ng tá»« Ä‘Æ°á»£c **cáº¥p láº¡i theo ngĂ y**.
        //
        // đŸ”´đŸ”´ **TRACE WS: HAI Cá»”NG ÄANG Sá»NG Gá»ŒI HAI Báº¢N KHĂC NHAU**:
        //     `HTCWSCarSv/WSCarSv.asmx.cs:23427`        â†’ `SerOrderPartGetMaxOrderNo_**V2**` (cĂ³ lá»c ngĂ y)
        //     `TERP.WSCarSv/App_Code/WSCarSv.cs:31680`  â†’ `SerOrderPartGetMaxOrderNo` (**khĂ´ng** lá»c ngĂ y)
        //   â‡’ Hai cá»•ng cáº¥p sá»‘ **trĂªn cĂ¹ng má»™t báº£ng** theo **hai luáº­t khĂ¡c nhau**: má»™t bĂªn láº¥y `max` **trong ngĂ y**,
        //     bĂªn kia láº¥y `max` **toĂ n bá»™**. Náº¿u cáº£ hai cá»•ng cĂ¹ng phá»¥c vá»¥, sá»‘ do cá»•ng "theo ngĂ y" cáº¥p sáº½ **nhá» hÆ¡n**
        //     sá»‘ cá»•ng kia Ä‘Ă£ dĂ¹ng â‡’ **trĂ¹ng sá»‘ chá»©ng tá»«** má»™t cĂ¡ch há»‡ thá»‘ng, khĂ´ng pháº£i do Ä‘ua tranh.
        //   â‡’ Náº·ng hÆ¡n #601: á»Ÿ Ä‘Ă³ trĂ¹ng sá»‘ cáº§n **hai ngÆ°á»i báº¥m cĂ¹ng lĂºc**; á»Ÿ Ä‘Ă¢y chá»‰ cáº§n **hai cá»•ng cĂ¹ng cháº¡y**.
        //
        // đŸ”´ `like '%' + convert(varchar, getdate(), 12) + '%'` â€” **ba** váº¥n Ä‘á» chá»“ng lĂªn nhau:
        //   Â· **`like` trĂªn cá»™t Sá» CHá»¨NG Tá»ª** = bá»™ lá»c nghiá»‡p vá»¥ trĂ¡ hĂ¬nh (luáº­t #412): quy Æ°á»›c *"sá»‘ Ä‘Æ¡n chá»©a yymmdd"*
        //     **khĂ´ng** Ä‘Æ°á»£c viáº¿t á»Ÿ Ä‘Ă¢u ngoĂ i chĂ­nh dĂ²ng SQL nĂ y.
        //   Â· **`%â€¦%` khá»›p á»Ÿ Báº¤T Ká»² vá»‹ trĂ­ nĂ o**: náº¿u pháº§n khĂ¡c cá»§a sá»‘ Ä‘Æ¡n tĂ¬nh cá» chá»©a Ä‘Ăºng sĂ¡u chá»¯ sá»‘ Ä‘Ă³ (mĂ£ Ä‘áº¡i lĂ½
        //     dáº¡ng sá»‘, sá»‘ thá»© tá»± dĂ i), dĂ²ng **khá»›p nháº§m** vĂ  lá»t vĂ o phĂ©p `max`.
        //   Â· **`getdate()` lĂ  giá» mĂ¡y DB**: quanh **ná»­a Ä‘Ăªm**, hoáº·c khi DB lá»‡ch mĂºi giá» so vá»›i ngÆ°á»i dĂ¹ng (VN UTC+7),
        //     phĂ©p lá»c láº¥y **ngĂ y khĂ¡c** â‡’ `max` cá»§a má»™t ngĂ y khĂ¡c â‡’ sá»‘ káº¿ tiáº¿p **trĂ¹ng**.
        // đŸ”´ **`_V2` KHĂ”NG sá»­a lá»—i nghiĂªm trá»ng nháº¥t**: váº«n `from Ser_Part_Order po **with(nolock)**`, váº«n khĂ´ng náº±m
        //   trong chuá»—i "láº¥y sá»‘ â†’ ghi" nguyĂªn tá»­, váº«n `max()` trĂªn **chuá»—i**, váº«n lá»c `LEN(po.OrderNo)` qua
        //   `BuildClause` (cĂ³ thá»ƒ cháº¿t im láº·ng, #410/#601). â‡’ Báº£n "V2" chá»‰ vĂ¡ **mĂ£ lá»—i** vĂ  **pháº¡m vi ngĂ y**.
        app.MapGet("/api/partorders/next-orderno", async (AppDbContext db, ITenantContext t,
            string? dealerCode, int? orderNoLength, string? prefix, bool? todayOnly) =>
        {
            // Nguá»“n KHĂ”NG cháº·n rá»—ng; port báº¯t buá»™c vĂ¬ thiáº¿u chĂºng lĂ  cáº¥p sá»‘ sai.
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new
                {
                    error = "dealerCode bat buoc â€” nguon de rong thi BuildClause bo im lang va max chay tren TOAN HE.",
                    sourceCheckRegionIsEmpty = true,
                });
            if (orderNoLength is not > 0)
                return Results.BadRequest(new
                {
                    error = "orderNoLength bat buoc â€” day KHONG phai tuy chon ma la dieu kien dung dan cua thuat toan (max tren varchar so theo THU TU CHU).",
                    sourceFilterMayDieSilently = "BuildClause(and, LEN(po.OrderNo), ...) â€” client gui 8 thay vi =8 la menh de bien mat",
                });

            var dc = dealerCode!.Trim().ToUpperInvariant();
            var len = orderNoLength!.Value;

            // #604: báº£n _V2 thĂªm "and po.OrderNo like %yymmdd%" (yymmdd cá»§a giá» mĂ¡y DB).
            var todayKey = DateTime.Now.ToString("yyMMdd");
            var scopeToday = todayOnly == true;
            var candidates = await db.SupplierPartOrders
                .Where(x => x.OrgId == t.OrgId && x.DealerCode == dc && x.OrderNo.Length == len)
                .Where(x => !scopeToday || x.OrderNo.Contains(todayKey))
                .Select(x => x.OrderNo)
                .ToListAsync();

            // Nguá»“n: max() trĂªn chuá»—i. Port so theo PHáº¦N Sá» Ä‘á»ƒ khĂ´ng dĂ­nh "PO9 > PO10".
            var maxByString = candidates.OrderByDescending(x => x, StringComparer.Ordinal).FirstOrDefault();
            string? maxByNumber = null;
            long maxNum = -1;
            foreach (var c in candidates)
            {
                var digits = new string(c.Where(char.IsDigit).ToArray());
                if (digits.Length > 0 && long.TryParse(digits, out var v) && v > maxNum) { maxNum = v; maxByNumber = c; }
            }
            var differs = maxByString is not null && maxByNumber is not null && maxByString != maxByNumber;

            var pfx = (prefix ?? "").Trim();
            var next = maxNum >= 0 ? (maxNum + 1).ToString() : "1";
            var padded = pfx.Length > 0 && len > pfx.Length ? pfx + next.PadLeft(len - pfx.Length, (char)48) : next;

            return Results.Ok(new
            {
                dealerCode = dc, orderNoLength = len, count = candidates.Count,
                maxByString, maxByNumber, nextOrderNo = padded,
                currentDate = DateTime.Now.ToString("yyMMdd"),   // nguá»“n: convert(varchar, getdate(), 12)
                stringMaxDiffersFromNumericMax = differs,
                maxOnVarcharIsLexicographic = "OrderNo la varchar nen max tra PO9 chu khong phai PO10; nguon va bang cach loc LEN(OrderNo) de gom cung do dai",
                lenFilterIsNotOptional = "LEN(po.OrderNo) la dieu kien DUNG DAN cua thuat toan, khong phai bo loc tuy chon",
                lenFilterGoesThroughBuildClause = "co the CHET IM LANG neu client gui gia tri khong co toan tu (#410) => max gom moi do dai => so ke tiep TRUNG hoac nhay bac",
                raceConditionOnNumberIssue = "cau doc with(nolock), khong khoa, khong nam trong chuoi lay-so-roi-ghi nguyen tu => hai nguoi bam cung luc nhan CUNG MOT so",
                nolockIsWorseHere = "nolock thuong chi lam lech bao cao; o ham CAP SO no tao TRUNG KHOA",
                errorCodeBelongsToAnotherFunction = "strErrorCodeDefault = TError.ErrCarSv.SerStockInGetMaxStockInNo trong ham SerOrderPartGetMaxOrderNo",
                checkRegionIsEmptyInSource = true,
                currentDateStyle12IsTwoDigitYear = "convert(varchar, getdate(), 12) = yymmdd, gio may DB",
                portRequiresBothFilters = new[] { "dealerCode", "orderNoLength" },
                // ===== #604 =====
                todayOnly = scopeToday, todayKey,
                twoLiveGatewaysUseDifferentVariants = "HTCWSCarSv/WSCarSv.asmx.cs:23427 goi _V2 (CO loc ngay); TERP.WSCarSv/App_Code/WSCarSv.cs:31680 goi ban tran (KHONG loc ngay)",
                systematicDuplicateNumbers = "hai cong cap so tren CUNG mot bang theo HAI luat => so do cong theo-ngay cap se nho hon so cong kia da dung => trung so co he thong, khong phai do dua tranh",
                worseThan601 = "#601 can hai nguoi bam cung luc; #604 chi can hai cong cung chay",
                v2FixedOnlyErrorCodeAndDateScope = "V2 sua dung ma loi (ban tran dung nham SerStockInGetMaxStockInNo) va them loc ngay, nhung KHONG sua nolock, khong nguyen tu, van max() tren chuoi, van LEN qua BuildClause",
                likeOnDocumentNumberIsHiddenBusinessRule = "like %yymmdd% tren cot so chung tu â€” quy uoc so-don-chua-yymmdd khong duoc viet o dau ngoai chinh dong SQL (luat #412)",
                likeMatchesAnyPosition = "%â€¦% khop o BAT KY vi tri nao => phan khac cua so don tinh co chua sau chu so do se khop nham va lot vao phep max",
                getdateIsDbClock = "quanh nua dem hoac khi DB lech mui gio, phep loc lay NGAY KHAC => max cua ngay khac => so ke tiep TRUNG",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #600 QUĂ‰T Äáº¾M: GUARD Tá»’N Táº I DĂ™NG `&&` THAY VĂŒ `||` â€” **15 CHá»–, 6 FILE** =====
        // PhĂ¡t hiá»‡n khi Ä‘á»c `BizCarSv.PartOrder.cs` (cá»¥m `CheckExistOrderNo*` / `CheckExistPartOrder*`).
        // Máº«u lá»—i, trĂ­ch nguyĂªn vÄƒn:
        //     `if (dtSer_Part_PartOrder == null **&&** dtSer_Part_PartOrder.Rows.Count == 0)`
        //     `{ throw CMyException.Raise("khĂ´ng tá»“n táº¡i Ä‘Æ¡n hĂ ng nĂ y", null, alParamsCoupleError.ToArray()); }`
        //
        // đŸ”´đŸ”´ **GUARD NĂ€Y KHĂ”NG BAO GIá»œ LĂ€M ÄĂNG VIá»†C Cá»¦A NĂ“** â€” hai nhĂ¡nh, cáº£ hai Ä‘á»u sai:
        //   Â· `dt == null` â‡’ váº¿ trĂ¡i **true** â‡’ C# cháº¡y tiáº¿p váº¿ pháº£i `dt.Rows` â‡’ **`NullReferenceException` thĂ´**
        //     (khĂ´ng pháº£i thĂ´ng bĂ¡o *"khĂ´ng tá»“n táº¡i Ä‘Æ¡n hĂ ng nĂ y"*).
        //   Â· `dt != null` â‡’ váº¿ trĂ¡i **false** â‡’ toĂ¡n tá»­ `&&` **bá» qua** váº¿ pháº£i â‡’ **khĂ´ng kiá»ƒm sá»‘ dĂ²ng** â‡’ báº£ng
        //     **rá»—ng** váº«n Ä‘i tiáº¿p, vĂ  nÆ¡i gá»i Ä‘á»c `Rows[0]` sáº½ nĂ©m lá»—i á»Ÿ **chá»— khĂ¡c**, xa nguyĂªn nhĂ¢n.
        //   â‡’ NĂ³i cĂ¡ch khĂ¡c: mĂ£ lá»—i nghiá»‡p vá»¥ trong thĂ¢n `if` lĂ  **mĂ£ cháº¿t** â€” khĂ´ng Ä‘Æ°á»ng nĂ o tá»›i Ä‘Æ°á»£c nĂ³.
        //     ÄĂºng pháº£i lĂ  `||` (nhÆ° `CheckExistPayment` #571 vĂ  191 chá»— khĂ¡c trong cĂ¹ng há»‡).
        //
        // đŸ“ **Äáº¾M THáº¬T (grep toĂ n `TERP.BizCarSv`)**:
        //     `== null **&&** â€¦ Rows.Count == 0`  â†’ **15** chá»—   â† guard cháº¿t
        //     `== null **||** â€¦ Rows.Count == 0`  â†’ **191** chá»—  â† Ä‘Ăºng
        //   SĂ¡u file dĂ­nh: `BizCarSv.AssignmentOfWork.cs` Â· `BizCarSv.Inventory.StockOut.cs` Â·
        //   `BizCarSv.PartOrder.cs` Â· `BizCarSv.Service01.cs` Â· `BizCarSv.ZTemp.cs` Â· `BizCarSv.zzzzCode.cs`.
        //   â‡’ Tá»‰ lá»‡ 15/206 â‰ˆ **7%** â‡’ khĂ´ng pháº£i quy Æ°á»›c, mĂ  lĂ  **lá»—i gĂµ láº·p láº¡i** khi chĂ©p hĂ m guard.
        //
        // đŸ”´ **MĂƒ Lá»–I LĂ€ Má»˜T CĂ‚U TIáº¾NG VIá»†T**: `CMyException.Raise(**"khĂ´ng tá»“n táº¡i Ä‘Æ¡n hĂ ng nĂ y"**, â€¦)` â€” tham sá»‘
        //   thá»© nháº¥t cá»§a `Raise` lĂ  **mĂ£ lá»—i** (má»i chá»— khĂ¡c truyá»n `TError.ErrCarSv.Xxx`), á»Ÿ Ä‘Ă¢y láº¡i truyá»n **cĂ¢u**
        //   **thĂ´ng bĂ¡o**. â‡’ MĂ£ lá»—i nĂ y **khĂ´ng tra Ä‘Æ°á»£c** trong báº£ng mĂ£, khĂ´ng dá»‹ch Ä‘Æ°á»£c sang ngĂ´n ngá»¯ khĂ¡c, vĂ 
        //   khĂ´ng thá»ƒ phĂ¢n biá»‡t vá»›i thĂ´ng Ä‘iá»‡p tá»± do. (Ká»ƒ cáº£ khi guard cháº¡y â€” mĂ  nĂ³ khĂ´ng cháº¡y.)
        // â ï¸ Cá»¥m nĂ y cĂ²n cĂ³ **cáº·p hĂ m `xxx`**: `CheckExistOrderNo_Update**xxx**` (dĂ¹ng `_dbMain` cá»©ng) vĂ 
        //   `CheckExistOrderNo_Update` (nháº­n `dbAction` lĂ m tham sá»‘). DIFF cho tháº¥y **thĂ¢n giá»‘ng há»‡t**, chá»‰ khĂ¡c
        //   **Ä‘á»‘i tÆ°á»£ng DAL**. Äáº¿m nÆ¡i gá»i: chá»‰ `CheckExistPartOrderxxx` cĂ²n **má»™t** chá»— gá»i (`PartOrder.cs:3556`),
        //   cĂ¡c báº£n `xxx` khĂ¡c **khĂ´ng ai gá»i** â‡’ mĂ£ cháº¿t nhÆ°ng **váº«n mang cĂ¹ng lá»—i `&&`** â€” sá»­a báº£n sá»‘ng mĂ  quĂªn
        //   báº£n cháº¿t thĂ¬ láº§n sau ai chĂ©p láº¡i lĂ  lá»—i quay vá».
        // đŸ“Œ MiniHTC: endpoint dÆ°á»›i **liá»‡t kĂª** káº¿t quáº£ quĂ©t Ä‘á»ƒ chá»— Ä‘á»‘i chiáº¿u cĂ³ con sá»‘, vĂ  mĂ´ táº£ Ä‘Ăºng hai nhĂ¡nh há»ng.
        // ===== đŸ”´đŸ”´ #610 Tá»’N Äáº¦U Ká»² TRONG `Ser_PartOrderSearchPart` (`PartOrder.cs:3178`) â€” **Bá»N Lá»–I Sá» LIá»†U** =====
        // MĂ n tra phá»¥ tĂ¹ng khi Ä‘áº·t hĂ ng: dá»±ng `#tbl_mst_part` (lá»c danh má»¥c) rá»“i tĂ­nh **tá»“n Ä‘áº§u ká»³** `#tbl_Open`
        //   tá»« `ser_inv_partInstance`, sau Ä‘Ă³ cá»™ng nháº­p/xuáº¥t trong ká»³.
        //
        // đŸ”´đŸ”´ **`full join` NHÆ¯NG CHá»ˆ SELECT `sd.PartID` â‡’ DĂ’NG CHá»ˆ-CĂ“-XUáº¤T Máº¤T MĂƒ PHá»¤ TĂ™NG**:
        //     `select **sd.PartID**, (isnull(sd.SD,0) - isnull(sdo.SX,0)) SLD, (isnull(sd.TD,0)-isnull(sdo.TX,0)) TGD`
        //     `into #tbl_Open from ( â€¦ nháº­p â€¦ ) sd **full join** ( â€¦ xuáº¥t â€¦ ) sdo on sd.PartID = sdo.PartID`
        //   TĂ¡c giáº£ **Ä‘Ă£ cáº©n tháº­n** bá»c `isnull` cho **sá»‘ lÆ°á»£ng vĂ  giĂ¡ trá»‹**, nhÆ°ng **quĂªn chĂ­nh cá»™t khoĂ¡**:
        //   phá»¥ tĂ¹ng **chá»‰ cĂ³ xuáº¥t** (khĂ´ng nháº­p trÆ°á»›c ká»³) â‡’ nhĂ¡nh `sd` NULL â‡’ `sd.PartID` **NULL** â‡’ dĂ²ng Ä‘Ă³
        //   **khĂ´ng cĂ³ mĂ£**, khĂ´ng ná»‘i Ä‘Æ°á»£c vá»›i báº£ng nĂ o phĂ­a sau â‡’ **tá»“n Ă¢m biáº¿n máº¥t khá»i bĂ¡o cĂ¡o**.
        //   ÄĂºng pháº£i lĂ  `isnull(sd.PartID, sdo.PartID)`. (CĂ¹ng há» "full join ná»‘i thiáº¿u" Ä‘Ă£ gáº·p á»Ÿ #559, nhÆ°ng á»Ÿ Ä‘Ă³
        //   lá»—i náº±m á»Ÿ **Ä‘iá»u kiá»‡n ná»‘i**; á»Ÿ Ä‘Ă¢y Ä‘iá»u kiá»‡n Ä‘Ăºng mĂ  **cá»™t chiáº¿u ra** sai.)
        // đŸ”´đŸ”´ **GIĂ TRá» Tá»’N = 0 KHI PHÆ¯Æ NG PHĂP TĂNH GIĂ KHĂ”NG PHáº¢I `FIFO`**:
        //     `case when (select paramvalue from mst_param where dealercode='@DealerCode' and paramcode='MCC'`
        //     `          and paramtype='MCC') = 'FIFO' then sum(â€¦giĂ¡ thá»±câ€¦) **Else '0'** end TD`
        //     `-- Else sum(dbo.GetAverageCost('@DealerCode', spi.PartID, â€¦) * spi.Quantity)`   â† **Bá» COMMENT**
        //   â‡’ Äáº¡i lĂ½ cáº¥u hĂ¬nh phÆ°Æ¡ng phĂ¡p **bĂ¬nh quĂ¢n** (khĂ´ng FIFO) â‡’ **toĂ n bá»™ giĂ¡ trá»‹ tá»“n Ä‘áº§u ká»³ = 0**, trong khi
        //     **sá»‘ lÆ°á»£ng váº«n Ä‘Ăºng**. NhĂ¡nh tĂ­nh Ä‘Ăºng **Ä‘Ă£ Ä‘Æ°á»£c viáº¿t rá»“i comment láº¡i** â€” ná»£ chÆ°a lĂ m, náº±m ngay Ä‘Ă³.
        //   â ï¸ `Else '0'` lĂ  **chuá»—i**, cĂ²n `then` lĂ  **sá»‘** â‡’ SQL Server Ă©p kiá»ƒu; vĂ´ háº¡i nhÆ°ng cho tháº¥y code chĂ©p tay.
        // đŸ”´đŸ”´ **Báº¤T Äá»I Xá»¨NG NHáº¬P/XUáº¤T**: nhĂ¡nh **nháº­p** (`sd`) cĂ³ `case FIFO`; nhĂ¡nh **xuáº¥t** (`sdo`) **khĂ´ng cĂ³** â€”
        //   nĂ³ **luĂ´n** tĂ­nh `TX` theo giĂ¡. â‡’ Khi khĂ´ng pháº£i FIFO: `TD = 0` nhÆ°ng `TX > 0` â‡’
        //   `TGD = isnull(sd.TD,0) - isnull(sdo.TX,0)` = **Ă‚M** â‡’ **giĂ¡ trá»‹ tá»“n Ä‘áº§u ká»³ Ă¢m** trĂªn bĂ¡o cĂ¡o.
        //   Hai lá»—i trĂªn **cá»™ng hÆ°á»Ÿng**: má»™t bĂªn bá»‹ Ă©p vá» 0, bĂªn kia váº«n tĂ­nh Ä‘á»§.
        // đŸ”´ **`<` THAY VĂŒ `<=` á» Má»C Ká»²**: `spi.DateIn **<** '@OpenToDate'` vĂ  `spi.DateOut **<** '@OpenToDate'`
        //   â‡’ giao dá»‹ch **Ä‘Ăºng ngĂ y má»‘c** bá»‹ loáº¡i khá»i tá»“n Ä‘áº§u ká»³. Biáº¿n thá»ƒ cá»§a #415 (á»Ÿ Ä‘Ă³ lĂ  `<=` lĂ m **máº¥t ngĂ y
        //   cuá»‘i**; á»Ÿ Ä‘Ă¢y `<` lĂ m **máº¥t ngĂ y má»‘c** â€” cĂ¹ng gá»‘c: so má»‘c trĂªn cá»™t ngĂ y mĂ  khĂ´ng nĂ³i rĂµ biĂªn).
        // đŸ”´ **Bake** `'@DealerCode'` vĂ  `'@OpenToDate'`; truy váº¥n con `mst_param` náº±m **bĂªn trong `case` cá»§a `sum`**
        //   nĂªn cháº¡y láº·p cho tá»«ng nhĂ³m. â ï¸ `Status not in ('4','5')` â€” hai mĂ£ **gĂµ tay**, khĂ´ng dĂ¹ng lá»›p háº±ng.
        // đŸ“Œ MiniHTC: `PartInstances` Ä‘Ă£ cĂ³ (#416) nhÆ°ng **chÆ°a seed dá»¯ liá»‡u** â€” endpoint tĂ­nh Ä‘Ăºng cĂ´ng thá»©c vĂ  tráº£
        //   cá»; ná»£ seed váº«n cĂ²n.
        app.MapGet("/api/parts/opening-stock", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? openToDate, string? costMethod) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "dealerCode bat buoc (nguon bake thang vao SQL)." });
            if (openToDate is null)
                return Results.BadRequest(new { error = "openToDate bat buoc." });
            var dc = dealerCode!.Trim().ToUpperInvariant();
            var mark = openToDate!.Value;
            var isFifo = string.Equals((costMethod ?? "FIFO").Trim(), "FIFO", StringComparison.OrdinalIgnoreCase);

            var EXCLUDED = new[] { "4", "5" };
            var baseQ = db.PartInstances.Where(x => x.OrgId == t.OrgId && x.DealerCode == dc
                                                   && (x.Status == null || !EXCLUDED.Contains(x.Status)));

            // Nguá»“n dĂ¹ng "<" (khĂ´ng pháº£i "<=") â‡’ giao dá»‹ch ÄĂNG ngĂ y má»‘c bá»‹ loáº¡i. Giá»¯ 1:1, Ä‘áº¿m sá»‘ bá»‹ loáº¡i.
            var inRows = await baseQ.Where(x => x.DateIn != null && x.DateIn < mark).AsNoTracking().ToListAsync();
            var outRows = await baseQ.Where(x => x.DateOut != null && x.DateOut < mark).AsNoTracking().ToListAsync();
            var droppedAtMarkDate = await baseQ.CountAsync(x => (x.DateIn != null && x.DateIn == mark)
                                                               || (x.DateOut != null && x.DateOut == mark));

            decimal Value(PartInstance x) => (x.SIPrice ?? 0m) * x.Quantity
                + (x.SIVAT ?? 0m) * 0.01m * (x.SIPrice ?? 0m) * x.Quantity;

            var inByPart = inRows.GroupBy(x => x.PartCode ?? "")
                .ToDictionary(g => g.Key, g => new { Qty = g.Sum(x => x.Quantity), Val = g.Sum(Value) });
            var outByPart = outRows.GroupBy(x => x.PartCode ?? "")
                .ToDictionary(g => g.Key, g => new { Qty = g.Sum(x => x.Quantity), Val = g.Sum(Value) });

            // FULL JOIN: há»£p KHOĂ hai bĂªn â€” port láº¥y isnull(sd.PartID, sdo.PartID), nguá»“n chá»‰ láº¥y sd.PartID.
            var allCodes = inByPart.Keys.Union(outByPart.Keys).Where(k => k.Length > 0).OrderBy(k => k).ToList();
            var onlyOutCodes = outByPart.Keys.Where(k => !inByPart.ContainsKey(k)).ToList();

            var rows = allCodes.Select(code =>
            {
                var i = inByPart.TryGetValue(code, out var a1) ? a1 : null;
                var o = outByPart.TryGetValue(code, out var a2) ? a2 : null;
                // Nguá»“n: nhĂ¡nh NHáº¬P cĂ³ case FIFO (khĂ´ng FIFO â‡’ 0); nhĂ¡nh XUáº¤T thĂ¬ KHĂ”NG cĂ³ â‡’ báº¥t Ä‘á»‘i xá»©ng.
                var td = isFifo ? (i?.Val ?? 0m) : 0m;
                var tx = o?.Val ?? 0m;
                return new
                {
                    partCode = code,
                    quantity = (i?.Qty ?? 0m) - (o?.Qty ?? 0m),
                    valueAsSource = td - tx,                       // Ä‘Ăºng nguá»“n (cĂ³ thá»ƒ Ă‚M khi khĂ´ng FIFO)
                    valueSymmetric = (i?.Val ?? 0m) - tx,          // port: hai nhĂ¡nh cĂ¹ng cĂ´ng thá»©c
                    partCodeWouldBeNullInSource = !inByPart.ContainsKey(code),
                };
            }).ToList();

            return Results.Ok(new
            {
                dealerCode = dc, openToDate = mark, costMethod = isFifo ? "FIFO" : "OTHER",
                count = rows.Count, rows,
                fullJoinProjectsOnlyLeftKey = "nguon select sd.PartID (khong isnull(sd.PartID, sdo.PartID)) => phu tung CHI CO XUAT se co PartID NULL va bien mat khoi bao cao",
                rowsLosingPartCodeInSource = onlyOutCodes.Count,
                onlyOutCodes,
                authorGuardedNumbersButNotTheKey = "da boc isnull cho SO LUONG va GIA TRI nhung quen chinh cot khoa",
                stockValueZeroWhenNotFifo = "case ... = FIFO then sum(gia thuc) Else 0 â€” nhanh tinh binh quan (GetAverageCost) BI COMMENT => dai ly khong dung FIFO thi gia tri ton dau ky = 0 trong khi SO LUONG van dung",
                inOutAsymmetry = "nhanh NHAP co case FIFO, nhanh XUAT khong co => khi khong FIFO thi TD=0 nhung TX>0 nen TGD AM",
                markDateExcludedByLessThan = "spi.DateIn < @OpenToDate (khong phai <=) => giao dich DUNG ngay moc bi loai (bien the #415)",
                droppedAtMarkDate,
                subqueryInsideCase = "truy van con mst_param nam ben trong case cua sum nen chay lap cho tung nhom",
                bakedParams = new[] { "@DealerCode", "@OpenToDate" },
                statusCodesHardTyped = "Status not in (4,5) â€” hai ma go tay",
                partInstancesNotSeededYet = "MiniHTC da co bang PartInstances (#416) nhung CHUA seed du lieu â€” no cu",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #609 `Ser_Inv_OrderInshipment_Create` (`PartOrder.cs:3639`) â€” **GHI ÄÆ¯á»¢C, KHĂ”NG Äá»ŒC RA ÄÆ¯á»¢C** =====
        // Cáº·p cĂ²n láº¡i cá»§a #603. HĂ m nĂ y **ghi tháº­t** vĂ o báº£ng "hĂ ng Ä‘ang vá»":
        //     `DataTable dt = GetSchema(_dbMain, "**Ser_Inv_OrderInshipment**").Tables[0]; dt.Rows.Add(dt.NewRow());`
        //     `dt.Rows[0]["DealerCode"] = strDealerCode; â€¦ ["PartID"] = strPartID; â€¦ ["ROID"] = strROID;`
        //     `dt.Rows[0]["IsActive"] = Constants.Flag.Active;`   (giĂ¡ trá»‹ **`"1"`**, `Const.Main.cs:28`)
        //     `_dbMain.SaveData("Ser_Inv_OrderInshipment", dt);`
        //
        // đŸ”´đŸ”´ **CHUá»–I Há»NG HOĂ€N CHá»ˆNH THá»¨ BA**: dá»¯ liá»‡u **Ä‘Æ°á»£c ghi vĂ o** báº£ng nĂ y, nhÆ°ng theo #603 **khĂ´ng cĂ³ Ä‘Æ°á»ng
        //   Ä‘á»c ra**: báº£n Ä‘Ăºng tĂªn (`_GetAll`) lá»c cá»™t `MyRowIdx` mĂ  báº£ng táº¡m khĂ´ng sinh â‡’ lá»—i SQL; báº£n Ä‘ang sá»‘ng
        //   (`_GetAll_01`) **Ä‘á»c báº£ng khĂ¡c** (`ser_Ro` vá»›i `status='w4p'`).
        //   â‡’ Nay cĂ³ báº±ng chá»©ng tá»« **cáº£ hai phĂ­a**: phĂ­a **ghi** hoáº¡t Ä‘á»™ng, phĂ­a **Ä‘á»c** khĂ´ng. TrÆ°á»›c Ä‘Ă³ hai chuá»—i
        //     tÆ°Æ¡ng tá»±: #576+#577 (báº£n tin: táº¡o khĂ´ng gáº¯n VIN â‡’ hĂ m Ä‘á»c `inner join` VIN khĂ´ng tháº¥y) vĂ  #575
        //     (cĂ´ng ná»£ máº¥t `DebitType` â‡’ rÆ¡i khá»i má»i bá»™ lá»c). **ÄĂ¢y lĂ  kiá»ƒu há»ng Ä‘áº·c trÆ°ng cá»§a há»‡ nĂ y**.
        //   đŸ“Œ MiniHTC **cá»‘ Ă½ lá»‡ch**: Â§12 thĂªm báº£ng `OrderInshipments` **vĂ ** lĂ m Ä‘á»§ **cáº£ ghi láº«n Ä‘á»c**.
        // đŸ”´ **KHĂ”NG CĂ“ `#region // Check`** (trĂ­ch theo #403): giá»¯a Init vĂ  khá»‘i dá»±ng `DataTable` chá»‰ cĂ³
        //   `myUtils_ValidateId` (kiá»ƒm **Tid**) â‡’ `DealerCode` / `PartID` / `ROID` gĂ¡n **vĂ´ Ä‘iá»u kiá»‡n**, rá»—ng váº«n ghi.
        // đŸ”´ **`Quantity` Rá»–NG â‡’ `DBNull`**: má»™t dĂ²ng "hĂ ng Ä‘ang vá»" **khĂ´ng cĂ³ sá»‘ lÆ°á»£ng** váº«n Ä‘Æ°á»£c táº¡o â€” vĂ´ nghÄ©a vá»
        //   nghiá»‡p vá»¥, vĂ  náº¿u cĂ³ ai cá»™ng tá»“n + hĂ ng-Ä‘ang-vá» thĂ¬ dĂ²ng Ä‘Ă³ Ä‘Ă³ng gĂ³p **NULL** (lĂ m há»ng cáº£ phĂ©p cá»™ng).
        // đŸ”´ `declare @ID int  select @ID = **@@Identity**` Ä‘á»ƒ tra láº¡i báº£n ghi vá»«a táº¡o â€” `@@IDENTITY` **khĂ´ng giá»›i háº¡n
        //   pháº¡m vi** (trigger báº£ng khĂ¡c tráº£ nháº§m khoĂ¡) vĂ  Ă©p **`int`** trĂªn khoĂ¡; láº·p láº¡i #570/#575/#577/#590.
        // â ï¸ Chá»‰ ghi **`_dbMain`** (vĂ  `bNeedTransaction` cÅ©ng chá»‰ má»Ÿ Main) â€” trong khi cá»¥m `Ser_Part_Order*` (#605/#606)
        //   ghi/xoĂ¡ **ba** DB. ChÆ°a Ä‘o Ä‘Æ°á»£c báº£ng nĂ y cĂ³ tá»“n táº¡i á»Ÿ WH/Dealer hay khĂ´ng, nĂªn **chá»‰ ghi nháº­n sá»± lá»‡ch**,
        //   khĂ´ng káº¿t luáº­n lĂ  thiáº¿u (khĂ¡c #608 nÆ¡i cĂ¹ng báº£ng `Ser_Part_Order` cháº¯c cháº¯n cĂ³ á»Ÿ cáº£ ba).
        app.MapPost("/api/partorders/inshipments", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? partCode, string? roNo, decimal? quantity, decimal? vat, string? note,
            DateTime? receivePartDate, DateTime? orderPartDate) =>
        {
            // GUARD nguá»“n KHĂ”NG cĂ³: ba cá»™t khoĂ¡ nghiá»‡p vá»¥ gĂ¡n vĂ´ Ä‘iá»u kiá»‡n.
            if (string.IsNullOrWhiteSpace(dealerCode) || string.IsNullOrWhiteSpace(partCode))
                return Results.BadRequest(new
                {
                    error = "dealerCode va partCode bat buoc â€” nguon gan vo dieu kien, rong van ghi.",
                    sourceHasNoCheckRegion = "chi co myUtils_ValidateId kiem Tid",
                });
            // GUARD nguá»“n KHĂ”NG cĂ³: sá»‘ lÆ°á»£ng rá»—ng â‡’ DBNull.
            if (quantity is null or <= 0)
                return Results.BadRequest(new
                {
                    error = "quantity phai > 0 â€” nguon de rong thi ghi DBNull, dong hang-dang-ve khong co so luong.",
                    sourceWritesNullQuantity = true,
                });

            var row = new OrderInshipment
            {
                OrgId = t.OrgId,
                DealerCode = dealerCode!.Trim().ToUpperInvariant(),
                PartCode = partCode!.Trim().ToUpperInvariant(),
                RONo = roNo, Quantity = quantity, Vat = vat, Note = note,
                ReceivePartDate = receivePartDate, OrderPartDate = orderPartDate,
                IsActive = "1",                       // Constants.Flag.Active = "1"
            };
            db.OrderInshipments.Add(row);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.Id, row.DealerCode, row.PartCode, row.RONo, row.Quantity, row.Vat, row.IsActive,
                writePathWorksReadPathDoesNot = "nguon GHI duoc bang Ser_Inv_OrderInshipment nhung #603 cho thay KHONG co duong doc ra",
                thirdCompleteBrokenChain = "sau #576+#577 (ban tin: tao khong gan VIN, ham doc inner join VIN nen khong thay) va #575 (cong no mat DebitType)",
                portDoesBothWriteAndRead = "MiniHTC co y lech: them bang OrderInshipments va lam du ca ghi lan doc",
                sourceNoCheckRegion = true,
                sourceWritesNullQuantityWhenEmpty = "dong hang-dang-ve khong co so luong; ai cong ton + hang-dang-ve se cong phai NULL",
                atAtIdentityNotScoped = "declare @ID int; select @ID = @@Identity â€” lap #570/#575/#577/#590",
                writesMainOnlyButClusterWritesThree = "chi _dbMain.SaveData; cum Ser_Part_Order* (#605/#606) ghi/xoa ba DB â€” CHI ghi nhan su lech, chua do duoc bang nay co o WH/Dealer hay khong",
                isActiveConstantValue = "Constants.Flag.Active = 1 (Const.Main.cs:28)",
            });
        }).RequireAuthorization();


        app.MapGet("/api/partorders/inshipments", async (AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            var qy = db.OrderInshipments.Where(x => x.OrgId == t.OrgId && x.IsActive == "1");
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            var rows = await qy.OrderByDescending(x => x.Id).Take(500)
                .Select(x => new { x.Id, x.DealerCode, x.PartCode, x.RONo, x.Quantity, x.Vat, x.Note,
                    x.ReceivePartDate, x.OrderPartDate, x.CreatedAt })
                .ToListAsync();
            return Results.Ok(new
            {
                count = rows.Count, rows,
                totalQuantity = rows.Sum(x => x.Quantity ?? 0m),
                sourceHasNoWorkingReader = "#603: ban _GetAll hong cau SQL, ban _GetAll_01 doc bang khac => day la duong doc MiniHTC tu lam",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #603 TRáº¢ Ná»¢ #423 â€” **"HĂ€NG ÄANG Vá»€" KHĂ”NG Tá»’N Táº I NHÆ¯ Má»˜T NGUá»’N DĂ™NG ÄÆ¯á»¢C** =====
        // Ná»£ #423 ghi *"hĂ ng Ä‘ang vá» chÆ°a cĂ³ nguá»“n Ä‘Ăºng â€” cáº¥m bá»‹a 0"*. Nay tĂ¬m Ä‘Æ°á»£c **hai** hĂ m mang Ä‘Ăºng tĂªn Ä‘Ă³
        //   trong `BizCarSv.PartOrder.cs`, vĂ  **cáº£ hai Ä‘á»u khĂ´ng cho ta thá»© cáº§n**:
        //
        // đŸ”´đŸ”´ **Báº¢N ÄĂNG TĂN (`Ser_Inv_OrderInshipment_GetAll`, `:3826`) Gáº¦N NHÆ¯ CHáº®C CHáº®N LUĂ”N NĂ‰M Lá»–I SQL**:
        //     `select t1.*, t2.OOquantity **into #tbl_part_tmp**`
        //     `from Ser_Inv_OrderInshipment t1 left join Ser_Inv_OOInShipment t2 on t1.OrderShipID = t2.OrderShipID`
        //     â€¦ `from #tbl_part_tmp t where t.**MyRowIdx** >= @MyRowIdx_Start and t.MyRowIdx <= @MyRowIdx_End`
        //   Báº£ng táº¡m **khĂ´ng há» sinh cá»™t `MyRowIdx`** â€” khĂ´ng cĂ³ `Row_Number() â€¦ MyRowIdx` á»Ÿ Ä‘Ă¢u trong cĂ¢u.
        //   â‡’ *"Invalid column name 'MyRowIdx'"*. **Báº±ng chá»©ng Ä‘á»‘i chiáº¿u**: cĂ¹ng khuĂ´n phĂ¢n trang á»Ÿ ba nÆ¡i khĂ¡c
        //     (`PartOrder.cs:4060`, `BizCarSv.Customer.cs:492`) **Ä‘á»u cĂ³** dĂ²ng `Row_Number() over (â€¦) MyRowIdx`;
        //     chá»‰ báº£n nĂ y thiáº¿u. â ï¸ Äiá»u kiá»‡n duy nháº¥t Ä‘á»ƒ nĂ³ **khĂ´ng** lá»—i lĂ  báº£ng `Ser_Inv_OrderInshipment` cĂ³ sáºµn
        //     má»™t cá»™t váº­t lĂ½ tĂªn `MyRowIdx` â€” chÆ°a Ä‘o Ä‘Æ°á»£c trĂªn DB tháº­t, nĂªn ghi lĂ  **gáº§n nhÆ° cháº¯c cháº¯n**, khĂ´ng tuyá»‡t Ä‘á»‘i.
        //   đŸ“Œ ÄĂ¢y **lĂ ** lá»i giáº£i cho ná»£ #423: hĂ m duy nháº¥t Ä‘á»c Ä‘Ăºng hai báº£ng "hĂ ng Ä‘ang vá»"
        //     (`Ser_Inv_OrderInshipment` + `Ser_Inv_OOInShipment`, cá»™t `OOquantity`) thĂ¬ **khĂ´ng cháº¡y Ä‘Æ°á»£c**.
        //
        // đŸ”´đŸ”´ **Báº¢N ÄANG Sá»NG (`_GetAll_01`, `:3985`) KHĂ”NG PHáº¢I "HĂ€NG ÄANG Vá»€"** â€” TRACE WS: **má»i** WebMethod
        //   (`WSCarSv.asmx.cs:23909`, `TERP.WSCarSv/App_Code/WSCarSv.cs:32439`, vĂ  hai file WS cÅ©) Ä‘á»u gá»i `_01`.
        //   NhÆ°ng cĂ¢u SQL cá»§a nĂ³ **khĂ´ng Ä‘á»¥ng báº£ng `Ser_Inv_OrderInshipment` má»™t láº§n nĂ o**:
        //     `from **ser_Ro** ro left join Ser_ROPartItems rop â€¦ left join Ser_MST_Part part â€¦`
        //     `where ro.status = **'w4p'** and ro.DealerCode = '@DealerCode' and part.IsActive = '@IsActive'`
        //   `'W4P'` = `Constants.Ser_RO_Stage.**Wait4Part**` (`Const.Main.cs:177`, xem #584) = **"Äá»£i phá»¥ tĂ¹ng"**.
        //   â‡’ HĂ m tráº£ **danh sĂ¡ch phá»¥ tĂ¹ng mĂ  cĂ¡c Lá»†NH Sá»¬A CHá»®A Ä‘ang chá»**, tá»©c **nhu cáº§u**, chá»© **khĂ´ng** pháº£i
        //     **hĂ ng Ä‘ang trĂªn Ä‘Æ°á»ng vá» kho**. Hai khĂ¡i niá»‡m khĂ¡c háº³n nhau vá» nghiá»‡p vá»¥.
        //   â‡’ **TĂªn hĂ m nĂ³i dá»‘i láº§n thá»© TÆ¯** (sau #576 `..._OnlyByBulletinID`, #579 `..._Delete`, #592 `...Create`).
        //
        // âœ… **Káº¾T LUáº¬N TRáº¢ Ná»¢ #423**: giá»¯ nguyĂªn quyáº¿t Ä‘á»‹nh cÅ© â€” **khĂ´ng bá»‹a `inShipment = 0`**. Nay cĂ³ **lĂ½ do Ä‘o
        //   Ä‘Æ°á»£c**: nguá»“n **khĂ´ng cĂ³** hĂ m cháº¡y Ä‘Æ°á»£c nĂ o tráº£ "hĂ ng Ä‘ang vá»"; báº£n Ä‘Ăºng tĂªn thĂ¬ há»ng cĂ¢u SQL, báº£n sá»‘ng
        //   thĂ¬ Ä‘á»c **dá»¯ liá»‡u khĂ¡c**. Endpoint dÆ°á»›i port **Ä‘Ăºng cĂ¡i báº£n sá»‘ng tháº­t sá»± lĂ m** vĂ  Ä‘áº·t tĂªn theo **viá»‡c nĂ³
        //   lĂ m** (`parts-awaiting`), khĂ´ng theo tĂªn hĂ m nguá»“n.
        //
        // đŸ”´ `left join Ser_MST_Part part` nhÆ°ng `where part.IsActive = '@IsActive'` â‡’ **LEFT hoĂ¡ INNER** (#414):
        //   dĂ²ng phá»¥ tĂ¹ng chÆ°a cĂ³ trong danh má»¥c **rÆ¡i khá»i káº¿t quáº£**, vĂ  ngÆ°á»i dĂ¹ng khĂ´ng Ä‘Æ°á»£c bĂ¡o.
        // đŸ”´ **Bake** `'@DealerCode'` vĂ  `'@IsActive'` (`StringUtils.Replace`), trong khi `@MyRowIdx_*` láº¡i lĂ 
        //   **tham sá»‘ tháº­t** â‡’ Ä‘Ăºng báº«y **[BAKE-PARAM-MIX]** (má»™t cĂ¢u, hai cÆ¡ cháº¿ â€” Ä‘Ă£ ghi á»Ÿ #572).
        // â ï¸ `Row_Number() over (order by part.PartId **desc**)` â€” thá»© tá»± trang theo **mĂ£ phá»¥ tĂ¹ng giáº£m dáº§n**, khĂ´ng
        //   theo nghiá»‡p vá»¥; mĂ  `part` lĂ  báº£ng LEFT nĂªn trÆ°á»›c khi bá»‹ `where` giáº¿t, NULL sáº¯p á»Ÿ Ä‘Ă¢u lĂ  tuá»³ engine.
        // â ï¸ `'BG-'+ro.RoNo as RONO` â€” tiá»n tá»‘ cá»©ng, láº·p láº¡i #564.
        // âª Ă‚m tĂ­nh: `select Count(0) MyCount` cháº¡y **trÆ°á»›c** khi cáº¯t trang â‡’ tá»•ng sá»‘ Ä‘Ăºng, khĂ´ng bá»‹ trang che.
        app.MapGet("/api/partorders/parts-awaiting", async (AppDbContext db, ITenantContext t,
            string? dealerCode, int? start, int? count) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "dealerCode bat buoc (nguon bake thang vao cau SQL)." });
            var dc = dealerCode!.Trim().ToUpperInvariant();
            var from = Math.Max(0, start ?? 0);
            var take = count is > 0 ? count!.Value : 100;

            // ÄĂNG Báº¢N Sá»NG: lá»‡nh sá»­a chá»¯a Ä‘ang Äá»¢I PHá»¤ TĂ™NG (W4P), khĂ´ng pháº£i hĂ ng Ä‘ang vá».
            var baseQ = from ro in db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.Status == "W4P" && x.DealerCode == dc)
                        join pi in db.RoPartItems.Where(x => x.OrgId == t.OrgId) on ro.Id equals pi.RoId
                        select new { ro, pi };

            var total = await baseQ.CountAsync();
            var rows = await baseQ
                .OrderByDescending(x => x.pi.PartCode)   // nguá»“n: order by part.PartId desc
                .Skip(from).Take(take)
                .Select(x => new
                {
                    dealerCode = x.ro.DealerCode,
                    roId = x.ro.Id,
                    roNo = "BG-" + x.ro.RONo,            // nguá»“n: tiá»n tá»‘ cá»©ng
                    x.pi.PartCode, x.pi.PartName, x.pi.Unit,
                    quantity = x.pi.NeedQty, vat = x.pi.Vat, note = x.pi.Note,
                })
                .ToListAsync();

            return Results.Ok(new
            {
                count = rows.Count, total, start = from, rows,
                // ===== #603 â€” TRáº¢ Ná»¢ #423 =====
                debt423Resolved = "KHONG bia inShipment = 0; nguon KHONG co ham chay duoc nao tra hang-dang-ve",
                namedVariantIsBroken = "Ser_Inv_OrderInshipment_GetAll (:3826) loc t.MyRowIdx nhung bang tam khong sinh cot do (khong co Row_Number) => Invalid column name; ba noi khac cung khuon deu CO dong Row_Number",
                brokenClaimCaveat = "gan nhu chac chan, tru khi bang Ser_Inv_OrderInshipment co san cot vat ly MyRowIdx â€” chua do duoc tren DB that",
                liveVariantReadsSomethingElse = "moi WebMethod goi _GetAll_01, nhung cau SQL cua no doc ser_Ro + Ser_ROPartItems voi ro.status = w4p, KHONG dung bang Ser_Inv_OrderInshipment lan nao",
                w4pConstantValue = "Constants.Ser_RO_Stage.Wait4Part = W4P = Doi phu tung (Const.Main.cs:177, xem #584)",
                meaningIsDemandNotInbound = "danh sach phu tung ma cac LENH SUA CHUA dang cho (NHU CAU), khac han hang dang tren duong ve kho",
                functionNameLiesFourthTime = "sau #576, #579, #592",
                leftJoinTurnedInnerByWhere = "left join Ser_MST_Part nhung where part.IsActive = ... => dong phu tung chua co trong danh muc ROI khoi ket qua",
                bakeParamMixInSource = "DealerCode va IsActive bi dan chuoi; @MyRowIdx_* lai la tham so that (bay #572)",
                pageOrderByPartIdDesc = "Row_Number() over (order by part.PartId desc) â€” thu tu trang theo ma phu tung giam dan, khong theo nghiep vu",
                hardcodedRoNoPrefix = "BG- (lap #564)",
                countBeforePagingNegativeCheck = "select Count(0) MyCount chay TRUOC khi cat trang â€” tong so dung",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #602 Cá»¤M `PartOrder` ÄÆ¯á»¢C CHĂ‰P Tá»ª Cá»¤M `StockIn` â€” **4 MĂƒ Lá»–I Láº C HĂ€M** =====
        // Tiáº¿p #600/#601 trĂªn cĂ¹ng file `BizCarSv.PartOrder.cs`. QuĂ©t `TError.ErrCarSv.*` trong file (41 láº§n dĂ¹ng):
        //     `:212` `TError.ErrCarSv.**Ser_Inv_StockIn_NotFound**`
        //     `:238` `TError.ErrCarSv.**Ser_Inv_StockIn_NotFound**`
        //     `:256` `TError.ErrCarSv.**Ser_Inv_StockIn_StockInDetailEmpty**`  â† trong `CheckPartOrderDetailEmpty`
        //     `:342` `TError.ErrCarSv.**SerStockInGetMaxStockInNo**`           â† trong `SerOrderPartGetMaxOrderNo` (#601)
        //   â‡’ **Bá»‘n** chá»— trong cá»¥m *Ä‘Æ¡n hĂ ng phá»¥ tĂ¹ng* nĂ©m mĂ£ lá»—i cá»§a cá»¥m *nháº­p kho*.
        //   â‡’ Káº¿t luáº­n (cĂ³ **hai** dáº¥u váº¿t Ä‘á»™c láº­p, khĂ´ng suy tá»« má»™t chá»—): **cáº£ cá»¥m `PartOrder` Ä‘Æ°á»£c chĂ©p tá»« cá»¥m**
        //     **`StockIn`** rá»“i Ä‘á»•i tĂªn hĂ m/báº£ng mĂ  **quĂªn Ä‘á»•i mĂ£ lá»—i**. NgÆ°á»i dĂ¹ng gáº·p lá»—i á»Ÿ mĂ n Ä‘áº·t hĂ ng phá»¥ tĂ¹ng
        //     sáº½ nháº­n thĂ´ng bĂ¡o vá» **nháº­p kho**; Ä‘á»™i há»— trá»£ tra mĂ£ lá»—i sáº½ Ä‘i tĂ¬m nháº§m nghiá»‡p vá»¥.
        //
        // âª **Äá»I CHá»¨NG TRá»°C TIáº¾P CHO #600 â€” CĂ™NG FILE CĂ“ Cáº¢ GUARD ÄĂNG LáºªN GUARD CHáº¾T**:
        //     `CheckPartOrderDetailEmpty` (`:248`): `if (dtPartOrderDetail == null **||** dtPartOrderDetail.Rows.Count == 0)` âœ…
        //     `CheckExistOrderNo_Update` (`:108`):  `if (dtSer_Part_PartOrder == null **&&** â€¦ .Rows.Count == 0)` âŒ
        //   â‡’ CĂ¹ng file, cĂ¹ng tĂ¡c giáº£, cĂ¹ng khuĂ´n hĂ m â€” chá»— Ä‘Ăºng chá»— sai â‡’ kháº³ng Ä‘á»‹nh #600: **lá»—i gĂµ láº·p láº¡i**,
        //     **khĂ´ng pháº£i quy Æ°á»›c** cá»§a há»‡.
        // âª **PHĂ‚N BIá»†T â€” KHĂ”NG PHáº¢I Má»ŒI `&&` Äá»€U SAI**: `CheckExistConfirmNo` (`:292`) dĂ¹ng
        //     `if (dtSer_Part_PartOrder **!= null && ** dtSer_Part_PartOrder.Rows.Count > 0) throw â€¦ ConfirmNo_Exist;`
        //   á» Ä‘Ă¢y `&&` lĂ  **Ä‘Ăºng**: cáº§n **cáº£ hai** váº¿ (báº£ng cĂ³ tháº­t **vĂ ** cĂ³ dĂ²ng) má»›i káº¿t luáº­n "sá»‘ xĂ¡c nháº­n Ä‘Ă£ tá»“n
        //   táº¡i". Guard nĂ y thuá»™c loáº¡i *"cháº·n trĂ¹ng"*, ngÆ°á»£c vá»›i loáº¡i *"kiá»ƒm tá»“n táº¡i"* cá»§a #600.
        //   â‡’ Khi quĂ©t máº«u `== null && â€¦`, **pháº£i Ä‘á»c chiá»u cá»§a guard** trÆ°á»›c khi gá»i lĂ  lá»—i: `== null &&` lĂ  sai,
        //     `!= null &&` lĂ  Ä‘Ăºng. ÄĂ¢y lĂ  lĂ½ do con sá»‘ á»Ÿ #600 chá»‰ Ä‘áº¿m Ä‘Ăºng máº«u `== null &&`.
        app.MapGet("/api/audit/null-guard-scan", () =>
        {
            var files = new[]
            {
                "BizCarSv.AssignmentOfWork.cs", "BizCarSv.Inventory.StockOut.cs", "BizCarSv.PartOrder.cs",
                "BizCarSv.Service01.cs", "BizCarSv.ZTemp.cs", "BizCarSv.zzzzCode.cs",
            };
            return Results.Ok(new
            {
                pattern = "if (dt == null && dt.Rows.Count == 0) throw ...",
                brokenCount = 15,
                correctCount = 191,
                ratio = "15/206 ` 7%",
                filesAffected = files,
                whyItNeverWorks = new[]
                {
                    "dt == null  => ve trai true => chay tiep dt.Rows => NullReferenceException tho",
                    "dt != null  => ve trai false => && bo qua ve phai => KHONG kiem so dong => bang rong di tiep",
                },
                deadErrorCodeInside = "than if khong bao gio toi duoc; ma loi nghiep vu trong do la ma CHET",
                correctFormIsOr = "phai la || nhu CheckExistPayment (#571) va 191 cho khac trong cung he",
                errorCodeIsAVietnameseSentence = "CMyException.Raise(khong-ton-tai-don-hang-nay, ...) â€” tham so thu nhat la MA LOI, moi cho khac truyen TError.ErrCarSv.Xxx",
                deadTwinsCarrySameBug = "cap ham xxx (_dbMain cung) va ban thuong (nhan dbAction) than giong het; ban xxx phan lon KHONG ai goi nhung VAN mang loi && â€” sua ban song ma quen ban chet thi lan sau chep lai la loi quay ve",
                onlyLiveXxxCaller = "CheckExistPartOrderxxx â€” PartOrder.cs:3556",
                // ===== #602 =====
                notEveryAmpersandIsWrong = "CheckExistConfirmNo dung (dt != null && dt.Rows.Count > 0) â€” DUNG, vi guard chan-trung can CA HAI ve; chi mau (== null &&) moi la loi",
                sameFileHasBothFormsProof = "CheckPartOrderDetailEmpty (:248) dung || DUNG; CheckExistOrderNo_Update (:108) dung && SAI â€” cung file cung tac gia => khang dinh loi go, khong phai quy uoc",
                strayErrorCodesFromStockInCluster = new[]
                {
                    "PartOrder.cs:212 -> Ser_Inv_StockIn_NotFound",
                    "PartOrder.cs:238 -> Ser_Inv_StockIn_NotFound",
                    "PartOrder.cs:256 -> Ser_Inv_StockIn_StockInDetailEmpty (trong CheckPartOrderDetailEmpty)",
                    "PartOrder.cs:342 -> SerStockInGetMaxStockInNo (trong SerOrderPartGetMaxOrderNo, #601)",
                },
                strayErrorCodeCount = 4,
                totalErrCarSvUsesInFile = 41,
                clusterWasCopiedFromStockIn = "hai dau vet doc lap (#601 + #602) => ca cum PartOrder chep tu cum StockIn roi doi ten ham/bang ma QUEN doi ma loi",
                userImpact = "loi o man dat hang phu tung hien thong bao ve NHAP KHO; doi ho tro tra ma loi se di tim nham nghiep vu",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #599 Äá»ŒC Láº I `TST_Mst_Part_Temp_Get` (`Bravo.cs:223`) â€” **GUARD VIáº¾T ÄĂNG, CÆ  CHáº¾ TRUYá»€N SAI** =====
        // (VĂ²ng parity: endpoint Ä‘Ă£ cĂ³ tá»« #247. DÆ°á»›i Ä‘Ă¢y lĂ  nhá»¯ng gĂ¬ Ä‘á»c trá»n cĂ¢u SQL lá»™ ra.)
        //
        // âª **GUARD "Rá»–NG THĂŒ Bá» Lá»ŒC" VIáº¾T ÄĂNG CĂCH** â€” trĂ­ch nguyĂªn vÄƒn:
        //     `and ('@strTSTPartCode' = N'' or t.TSTPartCode = '@strTSTPartCode')`
        //     `and ('@strTSTVieName' = N'' or t.TSTVieName = '@strTSTVieName')`
        //   So **chuá»—i rá»—ng** (`= N''`), **khĂ´ng** dĂ¹ng `is null` â‡’ **khĂ´ng** dĂ­nh báº«y #565 (nÆ¡i `is null` lĂ m bá»™ lá»c
        //   "tuá»³ chá»n" hoĂ¡ báº¯t buá»™c vĂ  tráº£ rá»—ng cĂ¢m). Trong cĂ¹ng há»‡, Ä‘Ă¢y lĂ  **cĂ¡ch viáº¿t Ä‘Ăºng**.
        // đŸ”´đŸ”´ **NHÆ¯NG GIĂ TRá» Bá» BAKE VĂ€O CHUá»–I** (`StringUtils.Replace(sql, "@strTSTPartCode", â€¦)`), nĂªn chĂ­nh cĂ¡i
        //   guard Ä‘Ăºng Ä‘Ă³ láº¡i **má»Ÿ Ä‘Æ°á»ng chĂ¨n SQL**: `strTSTVieName` lĂ  **tĂªn tiáº¿ng Viá»‡t cá»§a phá»¥ tĂ¹ng** â€” chuá»—i hoĂ n
        //   toĂ n cĂ³ thá»ƒ chá»©a **dáº¥u nhĂ¡y Ä‘Æ¡n** (vĂ­ dá»¥ tĂªn cĂ³ `'`), vĂ  khi Ä‘Ă³ cĂ¢u lá»‡nh **vá»¡ hoáº·c bá»‹ chĂ¨n**.
        //   â‡’ BĂ i há»c: **guard Ä‘Ăºng + truyá»n sai = váº«n há»ng**. ÄĂ¡nh giĂ¡ má»™t bá»™ lá»c pháº£i xem **cáº£ hai**: hĂ¬nh dáº¡ng
        //     Ä‘iá»u kiá»‡n (#407/#565) **vĂ ** cĂ¡ch giĂ¡ trá»‹ Ä‘i vĂ o cĂ¢u (#410/BAKE).
        // đŸ”´ `alParamsCoupleSql.AddRange(new object[] { });` â€” thĂªm **máº£ng rá»—ng** rá»“i váº«n truyá»n vĂ o `ExecQuery`.
        //   Láº§n thá»© **tÆ°** gáº·p dáº¥u váº¿t nĂ y (#576, #587, #595) â‡’ khuĂ´n chĂ©p tay cá»§a cáº£ há»‡: táº¡o chá»— cho tham sá»‘ rá»“i
        //   **khĂ´ng dĂ¹ng tham sá»‘ nĂ o**.
        // đŸ”´ **`#region // Check` CHá»ˆ CĂ’N HAI DĂ’NG COMMENT** (trĂ­ch theo #403):
        //     `//int nResultRecordStart = Convert.ToInt32(strResultRecordStart);`
        //     `//int nResultRecordCount = Convert.ToInt32(strResultRecordCount);`
        //   â‡’ PhĂ¢n trang **tá»«ng Ä‘Æ°á»£c viáº¿t rá»“i bá»‹ bá»**: hai tham sá»‘ váº«n náº±m trong chá»¯ kĂ½ hĂ m nhÆ°ng **khĂ´ng cĂ²n tĂ¡c
        //     dá»¥ng gĂ¬**. NgÆ°á»i gá»i truyá»n sá»‘ trang váº«n nháº­n **toĂ n bá»™** báº£ng. (CĂ¹ng há» #563: tham sá»‘ cĂ²n trong chá»¯ kĂ½,
        //     pháº§n dĂ¹ng thĂ¬ bá»‹ comment.)
        // đŸ”´ **KhĂ´ng `ORDER BY`, khĂ´ng `TOP`, `select t.*`** â‡’ tráº£ **toĂ n bá»™** báº£ng táº¡m, thá»© tá»± tuá»³ engine.
        // â ï¸ Khá»›p **CHĂNH XĂC** báº±ng `=`, khĂ´ng `like` â‡’ tra theo tĂªn pháº£i gĂµ **Ä‘Ăºng tuyá»‡t Ä‘á»‘i** cáº£ dáº¥u tiáº¿ng Viá»‡t.
        app.MapGet("/api/tstparts/temp", async (AppDbContext db, ITenantContext t,
            string? tstPartCode, string? tstVieName, int? take) =>
        {
            var qy = db.TstPartTemps.Where(x => x.OrgId == t.OrgId);
            // khá»›p CHĂNH XĂC (nguá»“n dĂ¹ng "=" chá»© khĂ´ng pháº£i like)
            if (!string.IsNullOrWhiteSpace(tstPartCode)) qy = qy.Where(x => x.TSTPartCode == tstPartCode!.Trim());
            if (!string.IsNullOrWhiteSpace(tstVieName)) qy = qy.Where(x => x.TSTVieName == tstVieName!.Trim());

            // #599: nguá»“n KHĂ”NG phĂ¢n trang (hai dĂ²ng tĂ­nh trang bá»‹ comment) â€” port cáº¯t vĂ  nĂªu cá».
            var n = take is > 0 ? Math.Min(take!.Value, 1000) : 1000;
            var total = await qy.CountAsync();
            var items = await qy.OrderBy(x => x.TSTPartCode).Take(n)
                .Select(x => new { x.Id, x.TSTPartCode, x.TSTVieName }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, total, items,
                note = "Báº£ng Táº M: DMSCarSv chá»‰ Äá»ŒC, dá»¯ liá»‡u do há»‡ ngoĂ i náº¡p. Hai cá»™t lĂ  bá»™ Ä‘Ă£ xĂ¡c nháº­n (nguá»“n select *).",
                // ===== #599 =====
                emptyGuardWrittenCorrectly = "and (quote@x = N-rong or t.Col = quote@x) â€” so chuoi RONG, khong dung is null nen KHONG dinh bay #565",
                butValuesAreBakedIntoSql = "StringUtils.Replace nen chinh guard dung do lai mo duong chen SQL: strTSTVieName la TEN TIENG VIET, co the chua dau nhay don",
                lessonGuardShapePlusTransport = "danh gia mot bo loc phai xem CA HAI: hinh dang dieu kien (#407/#565) VA cach gia tri di vao cau (#410/BAKE)",
                emptyParamArrayFourthTime = "alParamsCoupleSql.AddRange(new object[] { }) roi van truyen vao ExecQuery â€” lan thu tu (#576, #587, #595)",
                pagingWasWrittenThenCommentedOut = "#region Check chi con hai dong comment tinh trang; hai tham so van nam trong chu ky ham nhung khong con tac dung (ho #563)",
                noOrderByNoTopSelectStar = true,
                exactMatchNotLike = "khop CHINH XAC bang dau bang, khong like => phai go dung tuyet doi ca dau tieng Viet",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #245 TRA PHá»¤ TĂ™NG TST THEO NHIá»€U MĂƒ â€” `TST_Mst_Part_Get01` (BizCarSv.Service.cs:18409) =====
        // MĂ n: `Views/TST/FrmTSTPart_Search.cs` (744 dĂ²ng, DMSCarSv/TST). BÆ¯á»C 3B: md5 `5e5d6f20` â€” KHá»P 2 mĂ¡y.
        //
        // đŸ”´ Ă” `txtPartCodeMulti` cho nháº­p **NHIá»€U MĂƒ, má»—i mĂ£ má»™t DĂ’NG**; form `Split("\r\n")` rá»“i **ná»‘i láº¡i báº±ng
        //    `", "`** thĂ nh má»™t chuá»—i gá»­i Ä‘i (:311-327). Náº¿u API lá»—i, nguá»“n bĂ¡o Ä‘Ăºng cĂ¢u:
        //    "MĂ£ phá»¥ tĂ¹ng ngÄƒn cĂ¡ch nhau bá»Ÿi dáº¥u pháº©y!" (:18500).
        //    â‡’ endpoint nháº­n `codes` vĂ  **tĂ¡ch theo cáº£ dáº¥u pháº©y LáºªN xuá»‘ng dĂ²ng**, giá»¯ Ä‘Ăºng cĂ¡ch ngÆ°á»i dĂ¹ng nháº­p.
        // â ï¸ Nguá»“n gá»i **API Bravo** (GetToken â†’ CallBravo) chá»© khĂ´ng query DB; MiniHTC tra báº£ng `TstParts` Ä‘Ă£ Ä‘á»“ng
        //    bá»™ sáºµn (#212 `/api/tstparts/sync-all`) â€” ná»£ lá»›p gá»i Bravo trá»±c tiáº¿p váº«n cĂ²n.
        // ===== đŸ”´đŸ”´ #904 THĂM `typeCode` â€” VĂ `TST_Mst_Part_GetFull_New20230327` (BizCarSv.Service.cs:19449, LIVE â€” =====
        // `WSCarSv.asmx.cs:40214`) mĂ  endpoint nĂ y CHÆ¯A Ä‘á»§ tham sá»‘. VĂ²ng quĂ©t nguá»“n má»›i, hĂ ng Ä‘á»£i cuá»‘i cĂ¹ng cĂ²n 3 hĂ m.
        // đŸ”´đŸ”´ **`strTypeCode`/`strGroupCode` BAKE QUA `StringUtils.Replace`, TRONG NGOáº¶C**: nguá»“n viáº¿t
        //   `and (('@strTypeCode' = '') or (f.TypeCode = '@strTypeCode'))` â€” thay `@strTypeCode` trá»±c tiáº¿p báº±ng
        //   `strTypeCode` (tham sá»‘ WS), KHĂ”NG qua `alParamsCoupleSql` nhÆ° `strTSTPartCodeConditionList`/
        //   `strTSTPartNameConditionList` CĂ™NG HĂ€M (Ä‘á»u dĂ¹ng Ä‘Ăºng `SqlUtils.BuildClause`) â€” cĂ¹ng há» #886/#887/#889/
        //   #892/#900/#902 (má»™t tham sá»‘ bá»‹ bá» sĂ³t trong khi tham sá»‘ anh em Ä‘á»u Ä‘Ăºng). Mini lá»c báº±ng C#, khĂ´ng bake.
        app.MapGet("/api/tstparts", async (AppDbContext db, ITenantContext t, string? q, string? group, bool? all,
            string? codes, string? typeCode, string? groupCode) =>
        {
            var qry = db.TstParts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(typeCode)) qry = qry.Where(x => x.TypeCode == typeCode);
            // #904: GroupCode (cot moi #262) KHAC PartGroup (cot cu, tham so `group` da co) â€” nguon TST_Mst_Part_GetFull loc theo GroupCode.
            if (!string.IsNullOrWhiteSpace(groupCode)) qry = qry.Where(x => x.GroupCode == groupCode);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(group)) qry = qry.Where(x => x.PartGroup == group);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.TSTPartCode.Contains(q!) || x.VieName!.Contains(q!) || x.VieNameHTC!.Contains(q!));
            if (!string.IsNullOrWhiteSpace(codes))
            {
                // tĂ¡ch theo dáº¥u pháº©y, xuá»‘ng dĂ²ng, cháº¥m pháº©y â€” ngÆ°á»i dĂ¹ng dĂ¡n tá»« Excel hay gĂµ tay Ä‘á»u nháº­n
                var list = codes.Split(new[] { ',', '\n', '\r', ';' }, StringSplitOptions.RemoveEmptyEntries)
                                .Select(x => x.Trim().ToUpperInvariant())
                                .Where(x => x.Length > 0).Distinct().ToList();
                if (list.Count == 0)
                    return Results.BadRequest(new { error = "MĂ£ phá»¥ tĂ¹ng ngÄƒn cĂ¡ch nhau bá»Ÿi dáº¥u pháº©y!" });
                qry = qry.Where(x => list.Contains(x.TSTPartCode));
            }
            var items = await qry.OrderBy(x => x.TSTPartCode).Take(500).Select(x => new
            {
                x.Id, x.TSTPartCode, x.VieNameHTC, x.VieName, x.EngName, x.Unit, x.VAT, x.TSTPrice,
                x.PartGroup, x.PartType, x.FlagActive, x.LUDTime,
                // #245: 16 cá»™t bá»• sung (Â§12 â€” cĂ³ á»Ÿ cáº£ GET láº«n POST)
                // ===== đŸ”´ #262 Cá»˜T DB THáº¬T (`TblTSTMSTPart`) vs Cá»˜T Cá»¦A DATATABLE API (#245) =====
                // NhĂ³m dÆ°á»›i Ä‘Ă¢y lĂ  **cá»™t DB** theo lá»›p háº±ng `TblTSTMSTPart` (DbDefine.cs:695-721, md5 `d373e758`).
                x.TSTPriceBefore, x.TSTCost, x.DateEffect, x.TSTUnit,
                x.GroupCode, x.GroupName, x.TypeCode, x.TypeName,
                x.TSTWarrantyPrice, x.TSTUrgentPrice, x.UpdateBy, x.UpdateDateTime, x.LUBy,
                // NhĂ³m dÆ°á»›i lĂ  cá»™t cá»§a **DataTable tráº£ vá» tá»« Bravo** (#245) â€” giá»¯ Ä‘á»ƒ khĂ´ng máº¥t dá»¯ liá»‡u API.
                x.MinOrderQuantity,
                x.TSTPriceList, x.TSTPriceUrgent, x.TSTPriceWarranty, x.TaxRate,
                x.DongAnhStockStatus, x.CaiMepStockStatus, x.HoChiMinhStockStatus,
                x.TSTPartCodeNew, x.TSTPartCodeOld, x.Remark, x.ModelList,
                x.Length, x.Width, x.Height,
            }).ToListAsync();   // #212 Â§12 + #245
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/tstparts", async (TstPartDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.TSTPartCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ phá»¥ tĂ¹ng TST." });
            // #249: `FrmTST_Mst_Exchange_Unit.cs` kiá»ƒm `regex.IsMatch(strTSTPartCode)` / `(tstPartCode)`
            if (HasSpecialChar(code))
                return Results.BadRequest(new { error = "MĂ£ váº­t tÆ° khĂ´ng Ä‘Æ°á»£c phĂ©p chá»©a cĂ¡c kĂ½ tá»± Ä‘áº·c biá»‡t", code });
            if (dto.TSTPrice < 0 || dto.VAT < 0) return Results.BadRequest(new { error = "GiĂ¡/VAT khĂ´ng Ä‘Æ°á»£c Ă¢m." });
            var row = await db.TstParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TSTPartCode == code);
            if (row is null) { row = new TstPart { OrgId = t.OrgId, TSTPartCode = code }; db.TstParts.Add(row); }
            row.VieNameHTC = dto.VieNameHTC; row.VieName = dto.VieName; row.EngName = dto.EngName; row.Unit = dto.Unit; row.VAT = dto.VAT; row.TSTPrice = dto.TSTPrice; row.PartGroup = dto.PartGroup; row.PartType = dto.PartType; row.UpdatedAt = DateTime.Now;
            // #245: 16 cá»™t bá»• sung â€” chá»‰ ghi Ä‘Ă¨ khi client CĂ“ truyá»n, Ä‘á»ƒ lá»‡nh Ä‘á»“ng bá»™ (#212) khĂ´ng xoĂ¡ máº¥t
            //   dá»¯ liá»‡u do mĂ n nháº­p tay Ä‘iá»n.
            // #262: 13 cá»™t DB tháº­t â€” chá»‰ ghi Ä‘Ă¨ khi client CĂ“ truyá»n (giá»‘ng nhĂ³m #245).
            if (dto.TSTPriceBefore is not null) row.TSTPriceBefore = dto.TSTPriceBefore;
            if (dto.TSTCost is not null) row.TSTCost = dto.TSTCost;
            if (dto.DateEffect is not null) row.DateEffect = dto.DateEffect;
            if (dto.TSTUnit is not null) row.TSTUnit = dto.TSTUnit;
            if (dto.GroupCode is not null) row.GroupCode = dto.GroupCode;
            if (dto.GroupName is not null) row.GroupName = dto.GroupName;
            if (dto.TypeCode is not null) row.TypeCode = dto.TypeCode;
            if (dto.TypeName is not null) row.TypeName = dto.TypeName;
            if (dto.TSTWarrantyPrice is not null) row.TSTWarrantyPrice = dto.TSTWarrantyPrice;
            if (dto.TSTUrgentPrice is not null) row.TSTUrgentPrice = dto.TSTUrgentPrice;
            if (dto.UpdateBy is not null) row.UpdateBy = dto.UpdateBy;
            if (dto.UpdateDateTime is not null) row.UpdateDateTime = dto.UpdateDateTime;
            if (dto.LUBy is not null) row.LUBy = dto.LUBy;
            if (dto.MinOrderQuantity is not null) row.MinOrderQuantity = dto.MinOrderQuantity;
            if (dto.TSTPriceList is not null) row.TSTPriceList = dto.TSTPriceList;
            if (dto.TSTPriceUrgent is not null) row.TSTPriceUrgent = dto.TSTPriceUrgent;
            if (dto.TSTPriceWarranty is not null) row.TSTPriceWarranty = dto.TSTPriceWarranty;
            if (dto.TaxRate is not null) row.TaxRate = dto.TaxRate;
            if (dto.DongAnhStockStatus is not null) row.DongAnhStockStatus = dto.DongAnhStockStatus;
            if (dto.CaiMepStockStatus is not null) row.CaiMepStockStatus = dto.CaiMepStockStatus;
            if (dto.HoChiMinhStockStatus is not null) row.HoChiMinhStockStatus = dto.HoChiMinhStockStatus;
            if (dto.TSTPartCodeNew is not null) row.TSTPartCodeNew = dto.TSTPartCodeNew;
            if (dto.TSTPartCodeOld is not null) row.TSTPartCodeOld = dto.TSTPartCodeOld;
            if (dto.Remark is not null) row.Remark = dto.Remark;
            if (dto.ModelList is not null) row.ModelList = dto.ModelList;
            if (dto.Length is not null) row.Length = dto.Length;
            if (dto.Width is not null) row.Width = dto.Width;
            if (dto.Height is not null) row.Height = dto.Height;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.TSTPartCode, row.TSTPrice, row.FlagActive });
        }).RequireAuthorization();


        // ===== đŸ”´ #212 Äá»’NG Bá»˜ TOĂ€N Bá»˜ PHá»¤ TĂ™NG Tá»ª Há»† TST/BRAVO â€” `TST_SavePartAll` =====
        // Nguá»“n: DMSCarSv `V20.2023.Release.V2/TERP.BizCarSv/BizCarSv.Bravo.cs:79` (469 dĂ²ng).
        // BÆ¯á»C 3B: md5 Cáº¢ FILE `44509215` (469 dĂ²ng) KHá»P 2 mĂ¡y (laptop `.Release.V2` â‰¡ mĂ¡y 150 `.Release`).
        // MĂ n gá»‘c: `TERP.HTCServiceClient/Views/Bravo/FrmBravo.cs` (95 dĂ²ng) â€” ba nĂºt:
        //   `btnCancel` Â· `btnGetAll` (gá»i `TST_GetAllPart` láº¥y dá»¯ liá»‡u tá»« há»‡ TST) Â· `BtnUpdateTSTPart` (ghi xuá»‘ng DB).
        //   â ï¸ NĂºt thá»© ba viáº¿t HOA Ä‘áº§u (`Btn...`) nĂªn grep `"private void btn"` bá» sĂ³t â€” Ä‘Ă£ ghi thĂ nh luáº­t.
        //
        // đŸ”´ HAI ÄIá»‚M Cá»T Tá»¬ cá»§a nguá»“n:
        //  1. **Guard TOĂ€N LĂ” trÆ°á»›c, xoĂ¡ sau**: duyá»‡t háº¿t má»i dĂ²ng, dĂ²ng nĂ o `TSTPartCode` rá»—ng thĂ¬ nĂ©m
        //     `TST_SavePartAll_InvalidTSTPartCode` â€” kiá»ƒm XONG má»›i tá»›i bÆ°á»›c xoĂ¡. Má»™t dĂ²ng há»ng â‡’ **huá»· cáº£ lĂ´**,
        //     báº£ng cÅ© cĂ²n nguyĂªn.
        //  2. **REPLACE-ALL, KHĂ”NG pháº£i upsert**: nguá»“n `delete t from TST_Mst_Part` (xoĂ¡ Sáº CH báº£ng) rá»“i insert láº¡i
        //     toĂ n bá»™. â‡’ mĂ£ nĂ o khĂ´ng cĂ³ trong lĂ´ má»›i sáº½ **BIáº¾N Máº¤T**. ÄĂ¢y lĂ  chá»§ Ă½ cá»§a nguá»“n, khĂ´ng pháº£i thiáº¿u sĂ³t.
        //
        // Nguá»“n chá»‰ ghi **3 cá»™t**: `TSTPartCode` Â· `TSTPrice` Â· `LUDTime` (cĂ¡c cá»™t tĂªn/Ä‘Æ¡n vá»‹/nhĂ³m KHĂ”NG Ä‘Æ°á»£c ghi
        //   á»Ÿ lá»‡nh nĂ y â€” chĂºng do mĂ n `FrmTST_Mst_Part` nháº­p tay, tá»©c `POST /api/tstparts`). Ghi song song `_dbWH` (ná»£).
        // â ï¸ Form gá»‘c cĂ²n cháº·n báº±ng **key cá»©ng** (`strKeyFix` nháº­p tay trĂªn form) â€” Ä‘Ă³ lĂ  báº£o vá»‡ á»Ÿ táº§ng client,
        //   KHĂ”NG port thĂ nh tham sá»‘ API; API Ä‘Ă£ cĂ³ `RequireAuthorization()`.
        // ===== đŸ”´đŸ”´ #598 Äá»ŒC Láº I `TST_SavePartAll` (`Bravo.cs:79`) â€” **XOĂ á» MAIN, KHĂ”NG XOĂ á» KHO** =====
        // (VĂ²ng parity: endpoint Ä‘Ă£ cĂ³ tá»« #212. DÆ°á»›i Ä‘Ă¢y lĂ  ba Ä‘iá»u DIFF/Ä‘á»c trá»n lá»™ ra mĂ  lÆ°á»£t trÆ°á»›c chÆ°a ghi.)
        //
        // đŸ”´đŸ”´ **REPLACE-ALL CHá»ˆ ĂP CHO `_dbMain`; KHO THĂŒ CHá»ˆ CHĂˆN THĂM**:
        //     `string strSqlClear = "delete t from TST_Mst_Part t where (1=1);"`
        //     `**_dbMain**.ExecQuery(strSqlClear);`          â† xoĂ¡ **chá»‰ á»Ÿ Main**
        //     â€¦ `_dbMain.SaveData("TST_Mst_Part", dt, â€¦);`
        //     `DataTableUtils.SetDataRowStateOfAllRows(ref dt, DataRowState.**Added**);`
        //     `**_dbWH**.SaveData("TST_Mst_Part", dt, â€¦);`   â† **chĂ¨n thĂªm** vĂ o kho, **khĂ´ng** xoĂ¡ trÆ°á»›c
        //   â‡’ Main Ä‘Ăºng nghÄ©a "thay toĂ n bá»™"; **kho thĂ¬ cá»™ng dá»“n**: má»—i láº§n Ä‘á»“ng bá»™ lĂ  **nhĂ¢n thĂªm má»™t báº£n Ä‘áº§y Ä‘á»§**
        //     cá»§a toĂ n bá»™ danh má»¥c phá»¥ tĂ¹ng TST. Sau N láº§n Ä‘á»“ng bá»™, kho cĂ³ **N báº£n** má»—i mĂ£.
        //   â‡’ ÄĂ¢y lĂ  **biáº¿n thá»ƒ thá»© ba** cá»§a há» lá»—i "hai DB, má»™t thao tĂ¡c": #571 (xoĂ¡ **quĂªn** kho vĂ¬ gĂµ nháº§m DAL),
        //     #573 (ghi kho **ngoĂ i** giao dá»‹ch), vĂ  nay lĂ  **xoĂ¡ má»™t bĂªn, chĂ¨n hai bĂªn**.
        // đŸ”´ **`alColumnEffective` ÄÆ¯á»¢C `Clear()` Rá»’I KHĂ”NG BAO GIá»œ `Add` GĂŒ** â€” trĂ­ch nguyĂªn vÄƒn:
        //     `ArrayList alColumnEffective = new ArrayList();` â€¦ `alColumnEffective.Clear();`
        //     `_dbMain.SaveData("TST_Mst_Part", dt_TST_Mst_Part, **alColumnEffective.ToArray()**);`
        //   â‡’ Truyá»n má»™t **máº£ng Rá»–NG** lĂ m danh sĂ¡ch cá»™t hiá»‡u lá»±c. á» #575/#589 cĂ¡c lá»i gá»i tÆ°Æ¡ng tá»± Ä‘á»u truyá»n danh
        //     sĂ¡ch **cĂ³ pháº§n tá»­**; á»Ÿ Ä‘Ă¢y khĂ´ng cĂ³ pháº§n tá»­ nĂ o.
        //   â ï¸ **KhĂ´ng káº¿t luáº­n hĂ nh vi**: tĂ´i khĂ´ng Ä‘á»c Ä‘Æ°á»£c thĂ¢n `SaveData` cá»§a EzDAL nĂªn **khĂ´ng biáº¿t** máº£ng rá»—ng
        //     nghÄ©a lĂ  *"ghi má»i cá»™t"* hay *"khĂ´ng ghi cá»™t nĂ o"*. Ghi láº¡i lĂ m **Ä‘iá»ƒm cáº§n Ä‘o trĂªn DB tháº­t**, khĂ´ng suy Ä‘oĂ¡n.
        // đŸ”´ **XOĂ TOĂ€N Báº¢NG KHĂ”NG KĂˆM `DealerCode`**: `where (1=1)` â€” khĂ´ng má»™t Ä‘iá»u kiá»‡n pháº¡m vi nĂ o.
        //   `TST_Mst_Part` lĂ  danh má»¥c **dĂ¹ng chung**, nĂªn má»™t Ä‘áº¡i lĂ½ báº¥m Ä‘á»“ng bá»™ lĂ  **xoĂ¡ dá»¯ liá»‡u cá»§a táº¥t cáº£** rá»“i
        //   náº¡p láº¡i theo lĂ´ **cá»§a riĂªng mĂ¬nh**. Náº¿u lĂ´ Ä‘Ă³ thiáº¿u mĂ£ â‡’ mĂ£ biáº¿n máº¥t khá»i toĂ n há»‡.
        // âª **Ă‚m tĂ­nh (Ä‘iá»u lĂ m ÄĂNG)**: guard cháº¡y **trá»n lĂ´ trÆ°á»›c khi cháº¡m dá»¯ liá»‡u** â€”
        //   `for (iâ€¦) if (IsNullOrEmpty(Rows[i]["TSTPartCode"])) throw TST_SavePartAll_InvalidTSTPartCode;`
        //   náº±m **trĂªn** khá»‘i xoĂ¡ â‡’ má»™t dĂ²ng há»ng lĂ  **huá»· cáº£ lĂ´**, khĂ´ng cĂ³ chuyá»‡n xoĂ¡ sáº¡ch rá»“i má»›i phĂ¡t hiá»‡n lá»—i.
        //   ÄĂ¢y lĂ  thá»© tá»± **Ä‘Ăºng**, khĂ¡c háº³n #571 (xoĂ¡ trÆ°á»›c, khĂ´ng kiá»ƒm sá»‘ dĂ²ng áº£nh hÆ°á»Ÿng).
        // â ï¸ Guard chá»‰ kiá»ƒm **mĂ£ rá»—ng**: **khĂ´ng** kiá»ƒm `TSTPrice` (Ă¢m? khĂ´ng pháº£i sá»‘?), **khĂ´ng** kiá»ƒm **trĂ¹ng mĂ£
        //   trong cĂ¹ng lĂ´** â‡’ hai dĂ²ng cĂ¹ng mĂ£ Ä‘á»u Ä‘Æ°á»£c chĂ¨n.
        app.MapPost("/api/tstparts/sync-all", async (List<TstPartSyncDto> rows, AppDbContext db, ITenantContext t) =>
        {
            rows ??= new List<TstPartSyncDto>();
            if (rows.Count == 0) return Results.BadRequest(new { error = "LĂ´ Ä‘á»“ng bá»™ rá»—ng." });

            // (1) guard TOĂ€N LĂ” â€” kiá»ƒm háº¿t trÆ°á»›c khi cháº¡m dá»¯ liá»‡u.
            for (var i = 0; i < rows.Count; i++)
                if (string.IsNullOrWhiteSpace(rows[i].TSTPartCode))
                    return Results.BadRequest(new { error = "MĂ£ phá»¥ tĂ¹ng TST khĂ´ng Ä‘Æ°á»£c rá»—ng â€” huá»· toĂ n bá»™ lĂ´.", rowIndex = i });

            // (2) REPLACE-ALL: xoĂ¡ sáº¡ch rá»“i ghi láº¡i, Ä‘Ăºng nhÆ° nguá»“n.
            var old = await db.TstParts.Where(x => x.OrgId == t.OrgId).ToListAsync();
            db.TstParts.RemoveRange(old);

            var now = DateTime.Now;
            foreach (var r in rows)
                db.TstParts.Add(new TstPart
                {
                    OrgId = t.OrgId,
                    TSTPartCode = r.TSTPartCode!.Trim(),
                    TSTPrice = r.TSTPrice,
                    LUDTime = now
                });

            // #598: nguá»“n KHĂ”NG kiá»ƒm trĂ¹ng mĂ£ trong lĂ´ â€” port Ä‘áº¿m Ä‘á»ƒ chá»— Ä‘á»‘i chiáº¿u tháº¥y.
            var duplicatedInBatch = rows.GroupBy(r => r.TSTPartCode!.Trim().ToUpperInvariant())
                .Count(g => g.Count() > 1);

            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = old.Count, inserted = rows.Count, luDTime = now,
                note = "REPLACE-ALL Ä‘Ăºng nguá»“n: mĂ£ khĂ´ng cĂ³ trong lĂ´ má»›i sáº½ biáº¿n máº¥t.",
                // ===== #598 =====
                duplicatedInBatch,
                sourceDeletesMainOnlyButInsertsBoth = "delete chi chay _dbMain.ExecQuery; sau do SaveData vao CA _dbMain lan _dbWH voi DataRowState.Added => kho CONG DON, sau N lan dong bo kho co N ban moi ma",
                thirdVariantOfTwoDbBug = "#571 xoa QUEN kho (go nham DAL), #573 ghi kho NGOAI giao dich, #598 xoa mot ben chen hai ben",
                effectiveColumnListIsEmptyArray = "alColumnEffective duoc Clear() roi khong bao gio Add gi; truyen mang RONG vao SaveData â€” CHUA DO duoc EzDAL hieu la ghi-moi-cot hay khong-ghi-cot-nao",
                deleteHasNoDealerScope = "delete t from TST_Mst_Part t where (1=1) â€” danh muc dung chung, mot dai ly dong bo la xoa du lieu cua tat ca",
                guardRunsBeforeDeleteNegativeCheck = "vong kiem ma rong nam TREN khoi xoa => mot dong hong la huy ca lo, khong xoa sach roi moi phat hien loi (khac #571)",
                guardChecksCodeOnly = "khong kiem TSTPrice (am? khong phai so?), khong kiem trung ma trong lo",
            });
        }).RequireAuthorization();


        // ===== đŸ†đŸ”´ #918 `TST_Mst_Part_HTVUpdate` (LIVE, `BizCarSv.Service.cs:15890`) â€” hĂ£ng cáº­p nháº­t tĂªn tiáº¿ng Viá»‡t =====
        // KHĂC `/sync-all` (Ä‘Ă³ lĂ  `TST_Mst_Part_Update` â€” REPLACE-ALL theo `TSTPartCode`+`TSTPrice`). HĂ m nĂ y chá»‰
        // UPDATE (khĂ´ng insert) `VieNameHTC` VĂ€ `VieName` cĂ¹ng lĂºc tá»« Má»˜T giĂ¡ trá»‹ gá»­i lĂªn, cho cĂ¡c mĂ£ ÄĂƒ Tá»’N Táº I
        // (`TST_Mst_Part_CheckDB`) â€” mĂ£ khĂ´ng tá»“n táº¡i bá»‹ bá» qua vá»›i lá»—i `InvalidTSTPartCode`, khĂ´ng tá»± táº¡o má»›i.
        app.MapPost("/api/tstparts/htv-update-name", async (List<TstHtvNameDto> rows, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            rows ??= new List<TstHtvNameDto>();
            if (rows.Count == 0) return Results.BadRequest(new { error = "LĂ´ cáº­p nháº­t tĂªn rá»—ng." });
            var by = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var updated = new List<string>(); var notFound = new List<string>(); var invalid = new List<int>();
            for (var i = 0; i < rows.Count; i++)
            {
                var code = (rows[i].TSTPartCode ?? "").Trim();
                var name = (rows[i].VieName ?? "").Trim();
                if (code.Length == 0 || name.Length == 0) { invalid.Add(i); continue; }
                var row = await db.TstParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TSTPartCode == code);
                if (row is null) { notFound.Add(code); continue; }
                row.VieNameHTC = name; row.VieName = name; row.LUDTime = now; row.LUBy = by;
                updated.Add(code);
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated = updated.Count, updatedCodes = updated, notFound, invalidRows = invalid,
                noteOnlyUpdatesExisting = "nguon TST_Mst_Part_HTVUpdate CHI update ma da ton tai (TST_Mst_Part_CheckDB), khong tu tao moi" });
        }).RequireAuthorization();


        app.MapPost("/api/tstparts/{id}/toggle", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.TstParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== đŸ†đŸ”´đŸ”´ #988 Sá»¬A OVER-CLAIM Cá»¦A #982 â€” `Rpt_DMSSer_DealerNetPrice_{LastGet,PartGet,SendHMC}` ÄĂƒ CĂ“ AUDIT/ENDPOINT Tá»ª #694/#883 =====
        // #982 (fire trÆ°á»›c) gáº¯n nhĂ£n "Cá»¤M Má»I" cho há» hĂ m nĂ y â€” SAI: `#694` (`GET /api/report/dealer-net-price-to-hmc`,
        // gáº§n cuá»‘i file) vĂ  `#883` (`POST /api/report/dealernetprice/build-file` + `send-preview`) ÄĂƒ audit + port
        // TRÆ¯á»C Rá»’I, vá»›i ghi chĂº ná»£ rĂµ rĂ ng (`miniModelGap`/`dnpTableNotModelled`: "Mini CHÆ¯A cĂ³ báº£ng TST_Mst_Part_DNP
        // nĂªn KHĂ”NG mĂ´ phá»ng Ä‘Æ°á»£c Ä‘iá»u kiá»‡n nguá»“n â€” dĂ¹ng táº¡m TSTPriceBefore, ghi Ná»¢"). `#878` tá»«ng ÄĂNH CHĂNH Ä‘Ăºng
        // Ä‘iá»u nĂ y ("#874 xáº¿p cá»¥m nĂ y vĂ o PHĂ‚N Há»† THáº¬T Sá»° CHÆ¯A CĂ“ lĂ  SAI") nhÆ°ng #982 khĂ´ng grep láº¡i trÆ°á»›c khi tin
        // theo danh sĂ¡ch hĂ ng Ä‘á»£i CÅ¨ â€” láº·p láº¡i Ä‘Ăºng bĂ i há»c #418 má»›i ghi á»Ÿ fire trÆ°á»›c, TRONG CHĂNH FIRE ÄĂ“.
        // XoĂ¡ GET `.../eligible` (trĂ¹ng `#694`); giá»¯ `.../last-batch` + `POST .../send-hmc` (THáº¬T Sá»° Má»I â€” chÆ°a
        // cĂ³ endpoint nĂ o GHI vĂ o `Rpt_DealerNetPrice`/`TST_Mst_Part_DNP` trÆ°á»›c #982). Tráº£ ná»£ THáº¬T á»Ÿ `#694`/`#883`
        // báº±ng báº£ng `TstMstPartDnp` vá»«a thĂªm â€” xem sá»­a táº¡i `GET /api/report/dealer-net-price-to-hmc` bĂªn dÆ°á»›i.
        app.MapGet("/api/tstparts/dealer-net-price/last-batch", async (AppDbContext db, ITenantContext t) =>
        {
            var header = await db.RptDealerNetPrices.Where(x => x.OrgId == t.OrgId).OrderByDescending(x => x.RptID).FirstOrDefaultAsync();
            if (header is null) return Results.Ok(new { header = (object?)null, lines = Array.Empty<object>() });
            var lines = await db.RptDealerNetPriceDetails.Where(x => x.OrgId == t.OrgId && x.RptID == header.RptID).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                header = new { header.RptID, header.CreatedDateTime, header.CreatedBy, header.FilePath },
                lines = lines.Select(l => new { l.TSTPartCode, l.UpdateDateTime, l.TSTPrice, l.TSTWarrantyPrice, l.TSTWarrantyPriceOld, l.EngName, l.VieName }),
                onlyExistsOnMachine150_982 = "#982: Rpt_DMSSer_DealerNetPrice_LastGet â€” BizCarSv.Report.Special.Warranty.cs:4415 (MAX(RptID))",
            });
        }).RequireAuthorization();
    }
}

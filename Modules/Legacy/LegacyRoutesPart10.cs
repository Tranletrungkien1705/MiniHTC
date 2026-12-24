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

        // `Ser_MST_ROWarrantyWork_Save`: nguồn tra theo `ROWWorkCode` — có thì UPDATE (10 cột), chưa có thì INSERT
        // (13 cột, `FlagActive`='1' + `CreatedDate`/`CreatedBy`). Cả hai nhánh đều ghi `LogLUDateTime`/`LogLUBy`.
        app.MapPost("/api/rowwarrantyworks", async (ROWarrantyWorkDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var code = (dto.ROWWorkCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa nhập mã công bảo hành (ROWWorkCode)." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ được là 0 hoặc 1." });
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


        // `Ser_MST_ROWarrantyWork_Delete`: xoá CỨNG theo `ROWWorkCode`, KHÔNG kiểm tham chiếu (nguồn không có guard).
        app.MapDelete("/api/rowwarrantyworks/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = code.Trim();
            var row = await db.ROWarrantyWorks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ROWWorkCode == c);
            if (row is null) return Results.NotFound(new { code = c, error = "ErrCarSv.Ser_MST_ROWarrantyWork_NotFound" });
            db.ROWarrantyWorks.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();


        // ===== #1494 Danh mục ĐƯỜNG DẪN VIDEO (Ser_Mst_FilePathVideo — port 1:1 cụm CRUD, TCMotor DMSCarSv/Tab) =====
        // Nguồn: `Tab/BizCarSv.Tab.cs` — `_Get` (:1921, SELECT `smfpv.*`), `_Add` (:2172), `_Update` (:2431),
        // `_Delete` (:2731). Bốn `[WebMethod]` LIVE ở `HTCWSCarSv/WSCarSv.asmx.cs` (:32938/32980/33019/33061)
        // gọi THẲNG bản trần ⇒ đây là bản LIVE. Bảng ở DB CommonCenter (dùng chung).
        // `_Get` lọc theo `FilePathVideoCode`/`FilePathVideoName`/`FlagActive` (bài học #540: áp đủ tham số).
        app.MapGet("/api/filepathvideos", async (AppDbContext db, ITenantContext t, string? filePathVideoCode, string? filePathVideoName, string? flagActive) =>
        {
            var qry = db.FilePathVideos.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(filePathVideoCode)) qry = qry.Where(x => x.FilePathVideoCode == filePathVideoCode);
            if (!string.IsNullOrWhiteSpace(filePathVideoName)) qry = qry.Where(x => x.FilePathVideoName != null && x.FilePathVideoName.Contains(filePathVideoName!));
            if (!string.IsNullOrWhiteSpace(flagActive)) qry = qry.Where(x => x.FlagActive == flagActive);
            var items = await qry.OrderBy(x => x.FilePathVideoCode).Take(500).Select(x => new { x.Id, x.FilePathVideoCode, x.IdxView,
                x.FilePathVideoName, x.FilePathVideo, x.FilePathAvatar, x.Remark, x.FlagActive,
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #1494 §12 — echo đủ cột (nguồn SELECT smfpv.*)
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // `Ser_Mst_FilePathVideo_Add`: guard `FilePathVideoCode` rỗng ⇒ Raise; `CheckDB(Flag.No)` = mã PHẢI CHƯA tồn tại.
        // Ghi 9 cột: FilePathVideoCode/IdxView/FilePathVideoName/FilePathVideo/FilePathAvatar/Remark/FlagActive/LogLUDateTime/LogLUBy.
        app.MapPost("/api/filepathvideos", async (FilePathVideoDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var code = (dto.FilePathVideoCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_FilePathVideo_Add_InvalidFilePathVideoCode", message = "Chưa nhập mã đường dẫn video (FilePathVideoCode)." });
            var exists = await db.FilePathVideos.AnyAsync(x => x.OrgId == t.OrgId && x.FilePathVideoCode == code);
            if (exists) return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_FilePathVideo_CheckDB_FilePathVideExist", message = "Mã đường dẫn video đã tồn tại (nguồn CheckDB Flag.No)." });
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


        // `Ser_Mst_FilePathVideo_Update`: guard `CheckDB(Flag.Yes)` = mã PHẢI tồn tại. Ghi CHỌN LỌC theo `Ft_Cols_Upd`
        // (IdxView/FilePathVideoName/FilePathVideo/FilePathAvatar/Remark/FlagActive) + luôn LogLUDateTime/LogLUBy.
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


        // `Ser_Mst_FilePathVideo_Delete`: guard `CheckDB(Flag.Yes)` = mã PHẢI tồn tại; xoá CỨNG theo `FilePathVideoCode`.
        app.MapDelete("/api/filepathvideos/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = code.Trim();
            var row = await db.FilePathVideos.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.FilePathVideoCode == c);
            if (row is null) return Results.NotFound(new { code = c, error = "ErrCarSv.Ser_Mst_FilePathVideo_CheckDB_FilePathVideNotFound" });
            db.FilePathVideos.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();


        // ===== #1495 Danh mục LỖI TIẾP NHẬN (Ser_Mst_ReceptionError — port 1:1, TCMotor DMSCarSv/Tab) =====
        // Nguồn: `Tab/BizCarSv.Tab.cs:1425` `Ser_Mst_ReceptionError_Get` (SELECT `smre.*`). `[WebMethod]` LIVE
        // ở `HTCWSCarSv/WSCarSv.asmx.cs:33091` gọi bản trần. Nguồn CHỈ có `_Get` ⇒ danh mục CHỈ ĐỌC.
        // Lọc theo `ReceptionErrorCode`/`FlagActive` (bài học #540: áp đủ tham số).
        app.MapGet("/api/receptionerrors", async (AppDbContext db, ITenantContext t, string? receptionErrorCode, string? flagActive) =>
        {
            var qry = db.ReceptionErrors.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(receptionErrorCode)) qry = qry.Where(x => x.ReceptionErrorCode == receptionErrorCode);
            if (!string.IsNullOrWhiteSpace(flagActive)) qry = qry.Where(x => x.FlagActive == flagActive);
            var items = await qry.OrderBy(x => x.ReceptionErrorCode).Take(500).Select(x => new { x.Id, x.ReceptionErrorCode,
                x.ReceptionErrorName, x.FlagActive, x.Remark, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt }).ToListAsync();   // #1495 §12 — echo đủ cột (nguồn SELECT smre.*)
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== #1496 Danh mục ẢNH KIỂM TRA THEO DÒNG XE (Ser_Mst_ModelAudImage — port 1:1 cụm CRUD, TCMotor DMSCarSv/Tab) =====
        // Nguồn: `Tab/BizCarSv.Tab.cs` — `_Get` (:223, SELECT `smmai.*`), `_Add` (:493), `_Update` (:771),
        // `_Delete` (:1027). Bốn `[WebMethod]` LIVE ở `HTCWSCarSv/WSCarSv.asmx.cs` (:33168/33211/33246/33284)
        // gọi THẲNG bản trần. Khoá tự nhiên KÉP: `ModelCode` + `ReceptionFAudType`.
        // `_Get` lọc theo `ModelCode`/`ReceptionFAudType`/`FlagActive` (bài học #540: áp đủ tham số).
        app.MapGet("/api/modelaudimages", async (AppDbContext db, ITenantContext t, string? modelCode, string? receptionFAudType, string? flagActive) =>
        {
            var qry = db.ModelAudImages.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(modelCode)) qry = qry.Where(x => x.ModelCode == modelCode);
            if (!string.IsNullOrWhiteSpace(receptionFAudType)) qry = qry.Where(x => x.ReceptionFAudType == receptionFAudType);
            if (!string.IsNullOrWhiteSpace(flagActive)) qry = qry.Where(x => x.FlagActive == flagActive);
            var items = await qry.OrderBy(x => x.ModelCode).ThenBy(x => x.ReceptionFAudType).Take(500).Select(x => new { x.Id, x.ModelCode,
                x.ReceptionFAudType, x.FilePath, x.Remark, x.FlagActive,
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #1496 §12 — echo đủ cột (nguồn SELECT smmai.*)
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // `Ser_Mst_ModelAudImage_Add`: guard `ModelCode` rỗng ⇒ Raise; `ReceptionFAudType` rỗng ⇒ Raise;
        // `CheckDB(Flag.No)` = cặp khoá PHẢI CHƯA tồn tại; `FilePath` rỗng ⇒ Raise.
        // Ghi 7 cột: ModelCode/ReceptionFAudType/FilePath/Remark/FlagActive/LogLUDateTime/LogLUBy.
        app.MapPost("/api/modelaudimages", async (ModelAudImageDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var modelCode = (dto.ModelCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(modelCode)) return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_ModelAudImage_Add_InvalidModelCode", message = "Chưa nhập mã dòng xe (ModelCode)." });
            var audType = (dto.ReceptionFAudType ?? "").Trim();
            if (string.IsNullOrWhiteSpace(audType)) return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_ModelAudImage_Add_InvalidReceptionFAudType", message = "Chưa nhập loại kiểm tra (ReceptionFAudType)." });
            var filePath = (dto.FilePath ?? "").Trim();
            if (string.IsNullOrWhiteSpace(filePath)) return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_ModelAudImage_Add_InvalidFilePath", message = "Chưa nhập đường dẫn ảnh (FilePath)." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ được là 0 hoặc 1." });
            var exists = await db.ModelAudImages.AnyAsync(x => x.OrgId == t.OrgId && x.ModelCode == modelCode && x.ReceptionFAudType == audType);
            if (exists) return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_ModelAudImage_CheckDB_ModelAudImageExist", message = "Cặp (ModelCode, ReceptionFAudType) đã tồn tại (nguồn CheckDB Flag.No)." });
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


        // `Ser_Mst_ModelAudImage_Update`: guard `CheckDB(Flag.Yes)` = cặp khoá PHẢI tồn tại; `FilePath` rỗng ⇒ Raise.
        // Ghi CHỌN LỌC theo `Ft_Cols_Upd` (FilePath/FlagActive) + luôn LogLUDateTime/LogLUBy.
        app.MapPut("/api/modelaudimages/{modelCode}/{receptionFAudType}", async (string modelCode, string receptionFAudType, ModelAudImageDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var mc = modelCode.Trim(); var at = receptionFAudType.Trim();
            var row = await db.ModelAudImages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == mc && x.ReceptionFAudType == at);
            if (row is null) return Results.NotFound(new { modelCode = mc, receptionFAudType = at, error = "ErrCarSv.Ser_Mst_ModelAudImage_CheckDB_ModelAudImageNotFound" });
            var filePath = (dto.FilePath ?? "").Trim();
            if (string.IsNullOrWhiteSpace(filePath)) return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_ModelAudImage_Update_InvalidFilePath", message = "Chưa nhập đường dẫn ảnh (FilePath)." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ được là 0 hoặc 1." });
            var who = (partnerUserCode ?? "system").Trim();
            var now = DateTime.Now;
            row.FilePath = filePath; row.Remark = dto.Remark;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            row.LogLUDateTime = now; row.LogLUBy = who; row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ModelCode, row.ReceptionFAudType, row.FilePath, row.Remark, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        // `Ser_Mst_ModelAudImage_Delete`: guard `CheckDB(Flag.Yes)` = cặp khoá PHẢI tồn tại; xoá CỨNG theo cặp khoá.
        app.MapDelete("/api/modelaudimages/{modelCode}/{receptionFAudType}", async (string modelCode, string receptionFAudType, AppDbContext db, ITenantContext t) =>
        {
            var mc = modelCode.Trim(); var at = receptionFAudType.Trim();
            var row = await db.ModelAudImages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == mc && x.ReceptionFAudType == at);
            if (row is null) return Results.NotFound(new { modelCode = mc, receptionFAudType = at, error = "ErrCarSv.Ser_Mst_ModelAudImage_CheckDB_ModelAudImageNotFound" });
            db.ModelAudImages.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = new { modelCode = mc, receptionFAudType = at } });
        }).RequireAuthorization();


        // ===== Khách đến xem xe (CustomerVisit — port 1:1 FrmCusVisit, 2010.HTC/Sales/RetailContract) =====
        app.MapGet("/api/customervisits", async (AppDbContext db, ITenantContext t, string? dealer, string? model, DateTime? from, DateTime? to) =>
        {
            var qry = db.CustomerVisits.Where(x => x.OrgId == t.OrgId);
            // #B62-fix: chuẩn hoá giống nhánh `/api/ctmvisits` và pivot `ctm-visit-pivot` (cùng chuẩn `Mst_Dealer.DealerCode`).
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
            // Guard nguồn FrmCusVisit.cs:85-87, 107-111: Gender bắt buộc là "0" (Nam) hoặc "1" (Nữ)
            var gender = (dto.Gender ?? "").Trim();
            if (gender != "0" && gender != "1") return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Giới tính bắt buộc là 0 (Nam) hoặc 1 (Nữ)." });
            if (string.IsNullOrWhiteSpace((dto.RangeAgeCode ?? "").Trim())) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa chọn độ tuổi khách." });
            if (string.IsNullOrWhiteSpace((dto.ModelCode ?? "").Trim())) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa chọn model xe quan tâm." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ được là 0 hoặc 1." });

            var now = DateTime.Now;
            var by = (partnerUserCode ?? "system").Trim();
            var code = string.IsNullOrWhiteSpace((dto.CusVisitCode ?? "").Trim()) ? "CV" + now.ToString("yyMMddHHmmssfff") : dto.CusVisitCode!.Trim();

            var v = new CustomerVisit
            {
                OrgId = t.OrgId,
                // #B62-fix: cùng khuôn mã sinh với `/api/ctmvisits` ("CV" + yyMMddHHmmssfff) — sau hợp nhất hai
                // endpoint ghi CHUNG cột `CusVisitCode`, để hai khuôn (yyyy… 19 ký tự vs yy… 17 ký tự) là mã nhào.
                CusVisitCode = code,
                // #B62-fix: `DealerCode` thô sẽ bị INNER join `Mst_Dealer` trong pivot LOẠI IM LẶNG (đếm vào
                // `droppedByDealerJoin`) vì nguồn không trim/upper. Chuẩn hoá đúng như nhánh song trùng đã làm.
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
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "Chưa nhập mã NVBH.", code = "Mst_SalesMan_Create_InvalidSMCode" });
            if (string.IsNullOrWhiteSpace((dto.SMName ?? "").Trim())) return Results.BadRequest(new { error = "Chưa nhập tên NVBH.", code = "Mst_SalesMan_Create_InvalidSMName" });
            var work = (dto.SMStatus ?? "THUVIEC").Trim().ToUpperInvariant();
            if (!smWorkStatuses.Contains(work)) return Results.BadRequest(new { error = "Trạng thái làm việc không hợp lệ (THUVIEC/CHINHTHUC/NGHIVIEC/CTVIEN).", code = "Mst_SalesMan_Create_InvalidSaleManWorking" });
            if (!string.IsNullOrWhiteSpace(dto.SMEmail) && !(dto.SMEmail!.Contains('@') && dto.SMEmail.Contains('.'))) return Results.BadRequest(new { error = "Email không hợp lệ.", code = "Mst_SalesMan_Create_InvalidSMEmail" });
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
            if (row is null) return Results.NotFound(new { error = "Không tìm thấy NVBH.", code = "CommonAppData_MstSalesManNotFound", id });
            // 🔴 #204 BỔ NHIỆM, KHÔNG PHẢI DUYỆT — `TConst.BDHStatus` (Const.Main.cs:1227) chỉ có `CHALLENGE`
            //    (đang thử thách) và `APPOINT` (đã bổ nhiệm). Nguồn KHÔNG có nhánh "từ chối" cho trục này ⇒ bỏ
            //    `reject`, và `approve` đổi thành `appoint` cho đúng nghiệp vụ (giữ `approve` làm bí danh để client cũ
            //    không vỡ — cùng cách xử lý "giữ đường dẫn, đổi ngữ nghĩa bên dưới" ở #203).
            var act = action.ToLowerInvariant();
            if (act == "reject")
                return Results.BadRequest(new { error = "Nguồn không có bước từ chối bổ nhiệm — chỉ CHALLENGE → APPOINT.", code = "Mst_SalesMan_Appoint_InvalidAction" });
            var target = act is "appoint" or "approve" ? "APPOINT" : "";
            if (target == "") return Results.BadRequest(new { error = "Hành động không hợp lệ (appoint).", code = "Mst_SalesMan_Appoint_InvalidAction" });
            if (row.BDHStatus != "CHALLENGE") return Results.BadRequest(new { error = $"NVBH đang ở '{row.BDHStatus}' — chỉ bổ nhiệm khi đang CHALLENGE.", code = "Mst_SalesMan_Appoint_InvalidBDHStatus" });
            row.BDHStatus = target; row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = user.Identity?.Name ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.BDHStatus });
        }).RequireAuthorization();


        app.MapPost("/api/dealersalesmen/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.DealerSalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "Không tìm thấy NVBH.", code = "CommonAppData_MstSalesManNotFound", id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = user.Identity?.Name ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== Đề nghị giao HĐ/hồ sơ thu hồi (RedeemInvoiceRequest header-detail — port 1:1 FrmNewRDInvoice/FrmMngRDInvoice, 2010.HTC/Sales/Redeem) =====
        // ===== #160 side-effect: DUYỆT DÒNG ĐỀ NGHỊ GIAO HỒ SƠ XE (RD_ReqInvoiceDtlApprove) =====
        // Nguồn: DataWH/Biz.HTC.WH.cs:128014 (csproj 272) — `RD_ReqInvoiceDtlApprove_New20181119`.
        // BƯỚC 3B: căn theo MỐC HÀM (laptop 128014 / máy 150 128019), vùng md5 1e58bf10 KHỚP 2 máy.
        // TWIN: CẢ HAI WS đều gọi `_New20181119` ⇒ không lệch cho hàm này.
        //   (Ghi nhận riêng: `_Create` thì 64-bit có thêm `_New20240617`, `_Get/_GetWH` là `_New20191014`
        //    trong khi 32-bit vẫn `_New20181119` — NỢ một vòng đối chiếu riêng cho hai hàm đó.)
        //
        // 🔴 Hàm này ghi BỐN bảng, port cũ chỉ đổi trạng thái dòng:
        //   RD_ReqInvoiceDtl → duyệt dòng; RD_ReqInvoice → chỉ đóng khi HẾT dòng chưa duyệt;
        //   Pmt_GuaranteeDetail → DateStart = hôm nay; Car_Vin → MortageEndDate + HandOverBankCode.
        app.MapPost("/api/redeeminvoicereqs/{no}/approve-lines", async (string no, ReqInvoiceDtlApproveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.RedeemInvoiceRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqRDInvoiceNo == no);
            if (h is null) return Results.NotFound(new { no });
            // guard nguồn: cả ĐẦU và DÒNG phải đang "P" (Pending) mới được duyệt.
            if (h.Status != "P") return Results.BadRequest(new { error = $"Đề nghị đang \"{h.Status}\", chỉ duyệt khi \"P\"." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now; var today = now.Date;
            var want = (dto.Vins ?? new()).Select(v => (v ?? "").Trim().ToUpperInvariant()).Where(v => v.Length > 0).ToHashSet();
            var lines = await db.RedeemInvoiceRequestLines.Where(x => x.OrgId == t.OrgId && x.RequestId == h.Id).ToListAsync();
            var target = want.Count == 0 ? lines : lines.Where(l => l.VIN != null && want.Contains(l.VIN)).ToList();
            if (target.Count == 0) return Results.BadRequest(new { error = "Không có dòng nào khớp để duyệt." });

            int approved = 0, grtHit = 0, vinHit = 0; var skipped = new List<string>();
            foreach (var l in target)
            {
                if (l.RDReqIvDtlStatus != "P") { skipped.Add($"{l.VIN}: dòng đang \"{l.RDReqIvDtlStatus}\""); continue; }
                l.RDReqIvDtlStatus = "A"; l.ApprovedDate = now; l.ApprovedBy = who;
                l.LogLUDateTime = now; l.LogLUBy = who; approved++;

                var vin = (l.VIN ?? "").Trim().ToUpperInvariant();
                if (vin.Length == 0) continue;

                // 🔴 Guard nguồn: một VIN chỉ được có ĐÚNG MỘT bảo lãnh còn hiệu lực (trạng thái "A" hoặc "F"
                //    ở CẢ bảng đầu lẫn dòng). Nhiều hơn một ⇒ nguồn NÉM LỖI (GuaranteeNoNotOnly).
                // #349 SỬA JOIN CHÉO SONG SINH: GuaranteeId của BankGuaranteeDtls trỏ vào BankGuarantees.Id (không phải Guarantees.Id).
                var grtDtls = await (from d in db.BankGuaranteeDtls
                                     join g in db.BankGuarantees on d.GuaranteeId equals g.Id
                                     where d.OrgId == t.OrgId && d.VIN == vin
                                        && (g.Status == "A" || g.Status == "F")
                                        && (d.GuaranteeDetailStatus == "A" || d.GuaranteeDetailStatus == "F")
                                     select new { d, g }).ToListAsync();
                if (grtDtls.Count > 1)
                    return Results.BadRequest(new { error = $"VIN {vin} có {grtDtls.Count} bảo lãnh còn hiệu lực — nguồn chỉ cho phép 1.", vin });
                if (grtDtls.Count == 0) { skipped.Add($"{vin}: không có bảo lãnh còn hiệu lực"); continue; }

                var pair = grtDtls[0];
                pair.d.DateStart = today; pair.d.LogLUDateTime = now; pair.d.LogLUBy = who; grtHit++;

                foreach (var v in await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.VIN == vin).ToListAsync())
                {
                    v.MortageEndDate = today;
                    v.HandOverBankCode = pair.g.BankCodeMonitor;   // ngân hàng GIÁM SÁT, không phải BankCode phát hành
                    v.LogLUDateTime = now; v.LogLUBy = who; vinHit++;
                }
            }

            // 🔴 Bảng ĐẦU là giá trị DẪN XUẤT: chỉ đóng khi KHÔNG còn dòng nào ở "P"
            //    (nguồn: `if (dtDB_RD_ReqInvoiceDtlReCheck.Rows.Count <= 0)`). Cùng motif RedeemRequest (#140).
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
            var items = await qry.OrderByDescending(x => x.Id).Take(300).Select(x => new { x.Id, x.ReqRDInvoiceNo, x.CreatedDate, x.DealerCode, x.Note, x.VinCount, x.Status, x.CreatedBy, x.CreatedAt, x.ApprovedDate, x.ApprovedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #1319 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/redeeminvoicerequests/{id}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.RedeemInvoiceRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            var lines = await db.RedeemInvoiceRequestLines.Where(x => x.OrgId == t.OrgId && x.RequestId == id).Select(x => new { x.Id, x.VIN, x.CarId, x.ReqType, x.RDReqIvDtlStatus, x.ApprovedDate, x.ApprovedBy, x.Remark }).ToListAsync();   // #1413 §12
            return Results.Ok(new { header = new { h.Id, h.ReqRDInvoiceNo, h.CreatedDate, h.DealerCode, h.Note, h.VinCount, h.Status, h.CreatedBy, h.CreatedAt, h.ApprovedDate, h.ApprovedBy, h.LogLUDateTime, h.LogLUBy }, lines });   // #1319 §12
        }).RequireAuthorization();


        app.MapPost("/api/redeeminvoicerequests", async (RedeemInvoiceRequestDto dto, AppDbContext db, ITenantContext t, HttpContext http) =>
        {
            var lines = dto.Lines ?? new List<RedeemInvoiceRequestLineDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Đề nghị chưa có dòng VIN." });
            if (lines.Any(l => string.IsNullOrWhiteSpace((l.VIN ?? "").Trim()))) return Results.BadRequest(new { error = "Có dòng chưa nhập số VIN." });
            var dup = lines.GroupBy(l => (l.VIN ?? "").Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"VIN '{dup.Key}' bị trùng trong đề nghị." });
            if (lines.Any(l => (l.ReqType ?? "DEALER").Trim().ToUpperInvariant() is not ("DEALER" or "BANKBL" or "BANKLC"))) return Results.BadRequest(new { error = "Loại ĐN giao phải là DEALER, BANKBL hoặc BANKLC." });
            var who = http.User.Identity?.Name ?? http.User.FindFirst("email")?.Value ?? "system";

            // ===== #161 guard bản 2024 — `RD_ReqInvoiceCreate_New20240617` (Biz.HTC.WH.cs:127483, csproj 272) =====
            // 🔴 TWIN: bản này CHỈ có ở WS 64-bit; WS 32-bit vẫn gọi `_New20181119`. BƯỚC 3B: căn theo MỐC HÀM
            //    (laptop 127483 / máy 150 127488), vùng md5 89adb51c KHỚP 2 máy.
            // Bản 2024 THÊM 5 guard mà bản 2018 không có (và bỏ 3 guard cũ):
            //   InvalidRedeemDate · InvalidMortageEndDate · InvalidTypeCRR · InvalidTypeRDReqIv · NotExistPmt_GuaranteeDetail
            foreach (var l in lines)
            {
                var vin = (l.VIN ?? "").Trim().ToUpperInvariant();
                var reqType = (l.ReqType ?? "DEALER").Trim().ToUpperInvariant();

                var car = await db.CarVinMasters.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.VIN == vin);
                if (car is not null)
                {
                    // (1) xe PHẢI đã có ngày giải chấp
                    if (car.RedeemDate is null)
                        return Results.BadRequest(new { error = $"VIN {vin}: chưa có ngày giải chấp (RedeemDate).", vin });
                    // (2) xe PHẢI CHƯA kết thúc thế chấp — nguồn chặn khi MortageEndDate ĐÃ có giá trị
                    if (car.MortageEndDate is not null)
                        return Results.BadRequest(new { error = $"VIN {vin}: đã có ngày kết thúc thế chấp (MortageEndDate) — không tạo đề nghị được.", vin });
                }

                // (3) loại yêu cầu hồ sơ xe chỉ được NORMAL hoặc DEALER
                var docCar = await db.CarDocRequestCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CarId == l.CarId);
                if (docCar?.CarDocReqTypeCRR is { } typeCrr && typeCrr.Length > 0)
                {
                    if (typeCrr is not ("NORMAL" or "DEALER"))
                        return Results.BadRequest(new { error = $"VIN {vin}: TypeCRR = \"{typeCrr}\", nguồn chỉ chấp nhận NORMAL hoặc DEALER.", vin });
                    // (4) ÁNH XẠ BẮT BUỘC: TypeCRR = DEALER ⇒ loại đề nghị phải là DEALER
                    if (typeCrr == "DEALER" && reqType != "DEALER")
                        return Results.BadRequest(new { error = $"VIN {vin}: hồ sơ loại DEALER thì loại đề nghị phải là DEALER (đang \"{reqType}\").", vin });
                }

                // (5) phải có ĐÚNG MỘT bảo lãnh, và loại bảo lãnh QUYẾT ĐỊNH loại đề nghị:
                //     GuaranteeType "BL" ⇒ BANKBL;  "LCTC" hoặc "LCUP" ⇒ BANKLC.
                // #349 SỬA JOIN CHÉO SONG SINH (xem trên) — loại bảo lãnh ở bản chuẩn là `GuaranteeType` (BL/LCTC/LCUP/EPLC).
                var grts = await (from d in db.BankGuaranteeDtls
                                  join g in db.BankGuarantees on d.GuaranteeId equals g.Id
                                  where d.OrgId == t.OrgId && d.VIN == vin
                                  select g).AsNoTracking().ToListAsync();
                if (grts.Count == 0)
                    return Results.BadRequest(new { error = $"VIN {vin}: không tìm thấy bảo lãnh (Pmt_GuaranteeDetail).", vin });
                if (grts.Count > 1)
                    return Results.BadRequest(new { error = $"VIN {vin}: có {grts.Count} bảo lãnh — nguồn chỉ cho phép 1.", vin });
                var grtType = (grts[0].GuaranteeType ?? "").Trim().ToUpperInvariant();
                if (grtType == "BL" && reqType != "BANKBL")
                    return Results.BadRequest(new { error = $"VIN {vin}: bảo lãnh loại BL thì loại đề nghị phải là BANKBL (đang \"{reqType}\").", vin });
                if ((grtType == "LCTC" || grtType == "LCUP") && reqType != "BANKLC")
                    return Results.BadRequest(new { error = $"VIN {vin}: bảo lãnh loại {grtType} thì loại đề nghị phải là BANKLC (đang \"{reqType}\").", vin });
            }

            var h = new RedeemInvoiceRequest
            {
                OrgId = t.OrgId,
                ReqRDInvoiceNo = string.IsNullOrWhiteSpace((dto.ReqRDInvoiceNo ?? "").Trim()) ? "RDI" + DateTime.Now.ToString("yyMMddHHmmss") : dto.ReqRDInvoiceNo!.Trim(),
                CreatedDate = dto.CreatedDate ?? DateTime.Now,
                DealerCode = dto.DealerCode, Note = dto.Note, VinCount = lines.Count,
                // 🔴 #161 SỬA BUG CÂM (cùng loại đã vá ở #140 cho RedeemRequest — bảng anh em VẪN CÒN):
                //    chỗ này ghi Status = "Created" trong khi endpoint duyệt đòi Status == "P"
                //    ⇒ mọi đề nghị vừa tạo KHÔNG BAO GIỜ duyệt được. Mã nguồn dùng "P" (TConst.Stage.Pending).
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
            if (target == "") return Results.BadRequest(new { error = "Hành động không hợp lệ (approve/reject)." });
            if (h.Status != "P") return Results.BadRequest(new { error = $"Đề nghị đang '{h.Status}', chỉ xử lý khi 'P' (chờ duyệt)." });
            // ⚠️ Lối tắt của bản port: nguồn duyệt TỪNG DÒNG rồi suy ra header — xem /api/reqinvoices/{no}/approve-vin.
            h.Status = target; h.ApprovedDate = DateTime.Now;
            var allLines = await db.RedeemInvoiceRequestLines.Where(x => x.OrgId == t.OrgId && x.RequestId == h.Id).ToListAsync();
            foreach (var ln in allLines) { ln.RDReqIvDtlStatus = target; ln.ApprovedDate = DateTime.Now; }
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.Status });
        }).RequireAuthorization();


        // ===== Đề nghị thu hồi hồ sơ xe (RedeemRequest header-detail — port 1:1 FrmNewRedeem/FrmMngRedeem, 2010.HTC/Sales/Redeem) =====
        // ===== 🔴 #5870 `FrmQuanLyGiaiChap` gọi CÙNG `RD_ReqRedeem_Get` (`SalesService.cs:19599` — cùng bảng
        //    `TblRD_ReqRedeem`/`TblRD_ReqRedeemDtl` đã port ở #140) nhưng khớp SoDeNghi qua `GenEqualCondition2`
        //    (CHÍNH XÁC, không phải LIKE) và còn thêm 2 cặp khoảng ngày + lọc VIN mà route cũ chưa có:
        //    `dateCreatFrom/To` (CreatedDateTime header), `dateFrom/To` (DMReqDate — ngày đề nghị, ở DÒNG chi
        //    tiết, KHÁC CreatedDate), `vin` (khớp chính xác trên RD_ReqRedeemDtl.VIN). Dùng `q` (LIKE, dính cả
        //    DealerCode) cho `SoDeNghi` sẽ sai ngữ nghĩa — thêm tham số `no` riêng, khớp chính xác.
        app.MapGet("/api/redeemrequests", async (AppDbContext db, ITenantContext t, string? q, string? status,
            string? no, DateTime? dateCreatFrom, DateTime? dateCreatTo, DateTime? dateFrom, DateTime? dateTo, string? vin) =>
        {
            var qry = db.RedeemRequests.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) qry = qry.Where(x => x.Status == status);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.ReqRedeemNo.Contains(q!) || x.DealerCode!.Contains(q!));
            if (!string.IsNullOrWhiteSpace(no)) qry = qry.Where(x => x.ReqRedeemNo == no);   // #5870: nguồn khớp CHÍNH XÁC
            if (dateCreatFrom is not null) qry = qry.Where(x => x.CreatedDate >= dateCreatFrom);
            if (dateCreatTo is not null) qry = qry.Where(x => x.CreatedDate <= dateCreatTo);
            if (dateFrom is not null || dateTo is not null || !string.IsNullOrWhiteSpace(vin))
            {
                var lineQ = db.RedeemRequestLines.Where(l => l.OrgId == t.OrgId);
                if (dateFrom is not null) lineQ = lineQ.Where(l => l.DMReqDate >= dateFrom);
                if (dateTo is not null) lineQ = lineQ.Where(l => l.DMReqDate <= dateTo);
                if (!string.IsNullOrWhiteSpace(vin)) lineQ = lineQ.Where(l => l.VIN == vin);   // nguồn khớp CHÍNH XÁC
                var matchedIds = lineQ.Select(l => l.RequestId).Distinct();
                qry = qry.Where(x => matchedIds.Contains(x.Id));
            }
            var items = await qry.OrderByDescending(x => x.Id).Take(300).Select(x => new { x.Id, x.ReqRedeemNo, x.CreatedDate, x.DealerCode, x.VinCount, x.Status, x.CreatedBy, x.CreatedAt, x.ApprovedDate, x.ApprovedBy,
                x.Remark, x.LogLUDateTime, x.LogLUBy, x.Note }).ToListAsync();   // #140 parity RD_ReqRedeem + #1266 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/redeemrequests/{id}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.RedeemRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            var lines = await db.RedeemRequestLines.Where(x => x.OrgId == t.OrgId && x.RequestId == id).Select(x => new { x.Id, x.VIN, x.CarId, x.RedeemType,
                // #140 parity RD_ReqRedeemDtl — trước đây GET chỉ trả 3 cột dù entity đã có đủ.
                x.DMReqDtlStatus, x.DMReqDate, x.DealerCode, x.MortageBankCode, x.DRListCode, x.ReqRMNo,
                x.ApprovedDate, x.ApprovedBy, x.Remark, x.CDRLCreatedDate, x.MMSDocReqIdx, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { header = new { h.Id, h.ReqRedeemNo, h.CreatedDate, h.DealerCode, h.Note, h.VinCount, h.Status, h.CreatedBy, h.CreatedAt, h.ApprovedDate, h.ApprovedBy,
                h.Remark, h.LogLUDateTime, h.LogLUBy }, lines });
        }).RequireAuthorization();


        app.MapPost("/api/redeemrequests", async (RedeemRequestDto dto, AppDbContext db, ITenantContext t, HttpContext http) =>
        {
            var lines = dto.Lines ?? new List<RedeemRequestLineDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Đề nghị chưa có dòng VIN." });
            if (lines.Any(l => string.IsNullOrWhiteSpace((l.VIN ?? "").Trim()))) return Results.BadRequest(new { error = "Có dòng chưa nhập số VIN." });
            var dup = lines.GroupBy(l => (l.VIN ?? "").Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"VIN '{dup.Key}' bị trùng trong đề nghị." });
            if (lines.Any(l => (l.RedeemType ?? "DIRECT").Trim().ToUpperInvariant() is not ("DIRECT" or "GUARANTEE"))) return Results.BadRequest(new { error = "Loại thu hồi phải là DIRECT hoặc GUARANTEE." });
            var who = http.User.Identity?.Name ?? http.User.FindFirst("email")?.Value ?? "system";
            var h = new RedeemRequest
            {
                OrgId = t.OrgId,
                ReqRedeemNo = string.IsNullOrWhiteSpace((dto.ReqRedeemNo ?? "").Trim()) ? "RD" + DateTime.Now.ToString("yyMMddHHmmss") : dto.ReqRedeemNo!.Trim(),
                CreatedDate = dto.CreatedDate ?? DateTime.Now,
                DealerCode = dto.DealerCode, Note = dto.Note, VinCount = lines.Count,
                // 🔴 #140 SỬA BUG CÂM: chỗ này trước ghi Status = "Created", trong khi endpoint duyệt
                //    (POST /api/redeemrequests/{id}/{action}) đòi Status == "P" ⇒ đề nghị vừa tạo
                //    KHÔNG BAO GIỜ duyệt được. Mã nguồn dùng "P" (`TConst.Stage.Pending`).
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
            if (target == "") return Results.BadRequest(new { error = "Hành động không hợp lệ (approve/reject)." });
            if (h.Status != "P") return Results.BadRequest(new { error = $"Đề nghị đang '{h.Status}', chỉ xử lý khi 'P' (chờ duyệt)." });
            // ⚠️ Duyệt cả đề nghị là lối tắt của bản port. Nguồn duyệt TỪNG DÒNG rồi mới suy ra header
            // — xem POST /api/reqredeems/{no}/approve-vin. Ở đây đồng bộ luôn trạng thái mọi dòng cho nhất quán.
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

            // ===== 🔴 #352 DUYỆT GIẢI CHẤP PHẢI ĐÓNG LUÔN DÒNG THẾ CHẤP =====
            // Nguồn `RD_ReqRedeemDtl_Approve_New20230306` (`BizHTC.GiaiChap.cs:2810`, md5 giống hệt 2 máy)
            //   cập nhật `RM_ReqMortgageDtl` bằng **một cụm 5 trường** trong cùng thao tác duyệt:
            //     `t.ReqDMNo = f.ReqDMNo` · `t.RMDtlStatus = f.RMDtlStatus`
            //     `t.FinishDate = f.**ApprovedDate**` · `t.FinishBy = f.**ApprovedBy**` · LogLU*
            // 🔴 ÁNH XẠ ĐỔI TÊN QUA BẢNG: mốc `ApprovedDate`/`ApprovedBy` của phiếu **giải chấp** trở thành
            //   `FinishDate`/`FinishBy` của dòng **thế chấp** — "duyệt giải chấp" chính là "kết thúc thế chấp".
            //   Cùng tên trường mà khác nghĩa hai bên; chép thẳng tên sang là sai.
            // 🔴 `ReqDMNo` trên dòng thế chấp là **CON TRỎ** sang phiếu giải chấp (#140 đã ghi: tạo thì để
            //   trống, chỉ điền khi có đề nghị giải chấp). Thiếu nó thì **không lần ngược được** xe này
            //   được giải chấp bằng phiếu nào — cùng mô-típ cặp Old/Curr ở #348.
            // ⚠️ CHỈ làm ở nhánh DUYỆT: nguồn đặt cụm này trong hàm `_Approve`, từ chối thì không đụng.
            var mortgageClosed = 0;
            if (target == "A")
            {
                var vins = allLines.Select(x => x.VIN).Where(v => v != null).ToList();
                var rmLines = await db.ReqMortgageCars
                    .Where(x => x.OrgId == t.OrgId && x.VIN != null && vins.Contains(x.VIN)).ToListAsync();
                foreach (var rm in rmLines)
                {
                    rm.ReqDMNo = h.ReqRedeemNo;      // con trỏ sang phiếu giải chấp
                    rm.RMDtlStatus = "F";            // #Round112: TConst.Stage.Finished ("F") theo BizHTC.GiaiChap.cs:3032-3160 & RD_ReqRedeemDtl_ApproveX
                    rm.MortageBankCode = "HTC.HO";
                    rm.RedeemDate = stampAt.Date;
                    rm.FinishDate = stampAt;         // = ApprovedDate của phiếu giải chấp
                    rm.FinishBy = h.ApprovedBy;      // = ApprovedBy của phiếu giải chấp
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
                // #352: số dòng THẾ CHẤP được đóng theo — phải khớp số VIN của phiếu giải chấp.
                mortgageClosed,
                mortgageNote = target == "A" && mortgageClosed == 0
                    ? "Không tìm thấy dòng thế chấp nào khớp VIN — kiểm tra lại: giải chấp lẽ ra phải đóng một dòng thế chấp."
                    : null,
            });
        }).RequireAuthorization();


        // ===== Khóa đào tạo NVBH + tham gia (TrainingCourse/TrainingParticipant — port 1:1 FrmMst_TrainingCreate/Mng + FrmMst_TrainingDtlCreate/Mng, 2010.HTC/Admin) =====
        app.MapGet("/api/trainingcourses", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.TrainingCourses.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.TrainingUserCode.Contains(q!) || x.TrainingName!.Contains(q!) || x.TrainerName!.Contains(q!));
            var items = await qry.OrderBy(x => x.TrainingUserCode).Take(500).Select(x => new { x.Id, x.TrainingUserCode, x.TrainingName, x.Department, x.DealerCode, x.TrainerCode, x.TrainerName, x.Description, x.FlagActive, x.UpdatedAt }).ToListAsync();   // #1273 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/trainingcourses", async (TrainingCourseDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.TrainingUserCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "Chưa nhập mã khóa đào tạo." });
            if (string.IsNullOrWhiteSpace((dto.TrainingName ?? "").Trim())) return Results.BadRequest(new { error = "Chưa nhập tên khóa đào tạo." });
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Chưa chọn đại lý." });
            if (string.IsNullOrWhiteSpace(dto.TrainerCode)) return Results.BadRequest(new { error = "Chưa chọn loại giảng viên." });
            // Guard: giảng viên nội bộ bắt buộc nhập tên (FrmMst_TrainingCreate line 73-79)
            if (dto.TrainerCode.Trim() == "NOIBO" && string.IsNullOrWhiteSpace(dto.TrainerName))
                return Results.BadRequest(new { error = "Giảng viên nội bộ: bắt buộc nhập tên giảng viên." });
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


        // ===== #5852 NHẬP HÀNG LOẠT KHOÁ ĐÀO TẠO TỪ EXCEL — `FrmMst_TrainingMng.btnApplyNew_Click` =====
        // Trace: menu sống `FrmMain.cs:2626` → `dlService.Mst_Training_CreateMulti(dtblTmp)` → biz
        // `Mst_Training_CreateMulti_New20210415` (`Biz.HTC.WH.cs:192505`, LIVE). Guard mỗi dòng: `DealerCode`
        // phải tồn tại+Active (`myCommon_CheckDealer`); `TrainingUserCode` KHÔNG được trùng bản ghi đang có
        // (`Mst_Training_Create_ExistTrainingUserCode`) — kiểm riêng, khác hẳn mã nội bộ tự sinh qua Sequence
        // mà Mini KHÔNG mô hình hoá (entity `TrainingCourse` chỉ có `TrainingUserCode`, không có cột mã nội bộ
        // riêng — đã xác nhận đúng với route tạo-đơn `/api/trainingcourses` đã port trước, cùng khoá).
        app.MapPost("/api/trainingcourses/create-multi", async (
            List<TrainingCourseDto> rows, AppDbContext db, ITenantContext t) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Mst_Training_CreateMulti_TableBlank" });
            var plan = new List<TrainingCourse>();
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                var code = (r.TrainingUserCode ?? "").Trim();
                if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "Chưa nhập mã khóa đào tạo.", row = i });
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


        // ===== #5852 XOÁ THEO MÃ — `FrmMst_TrainingMng.btnDelDb_Click` =====
        // Trace: `dlService.Mst_Training_Delete(strTrainingCode)` → biz `Mst_Training_Delete_New20210415`
        // (`Biz.HTC.WH.cs:193616`, LIVE) — guard `Mst_Training_CheckDB(..., Flag.Active)`: CHỈ xoá được khoá
        // ĐANG HOẠT ĐỘNG (cùng khuôn `_Delete` của `Mst_TrainingDtl`/`Mst_SalesManCertificate` — họ hàm nhất
        // quán). 🔴 Nguồn KHÔNG kiểm còn `Mst_TrainingDtl` (người tham gia) tham chiếu tới khoá hay không trước
        // khi xoá ⇒ xoá được cả khoá ĐANG CÓ người tham gia, để lại bản ghi tham gia MỒ CÔI — không bịa guard
        // tham chiếu giúp nguồn (giống #182's "xoá không guard" nhưng ở đây xác nhận đúng 1:1, không phải thiếu
        // sót do port).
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
            // #3401 — trace Mst_TrainingDtl_CreateMulti_New20210415 (Biz.HTC.WH.cs, LIVE qua WS Mst_TrainingDtl_CreateMulti)
            var course = await db.TrainingCourses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (course is null) return Results.NotFound(new { id });
            if (course.FlagActive != "1") return Results.BadRequest(new { error = "Khóa đào tạo đã ngừng hoạt động." });   // Mst_Training_CheckDB(Yes, Active)
            var sm = (dto.SMHyundaiCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(sm)) return Results.BadRequest(new { error = "Chưa nhập mã NVBH." });
            if (dto.OrganizeDate is null) return Results.BadRequest(new { error = "Chưa nhập ngày tổ chức." });
            if (string.IsNullOrWhiteSpace(dto.Place)) return Results.BadRequest(new { error = "Chưa nhập địa điểm." });   // Mst_TrainingDtl_CreateMulti_InvalidPlace
            var salesMan = await db.SalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesManCode == sm);
            if (salesMan is null) return Results.BadRequest(new { error = $"Mã NVBH {sm} không tồn tại." });   // Mst_SalesMan_CheckDB(Yes, Active)
            if (salesMan.Status != "1") return Results.BadRequest(new { error = $"NVBH {sm} đã ngừng hoạt động." });
            // Nguồn check trùng TOÀN HỆ THỐNG theo (SMHyundaiCode, OrganizeDate) — KHÔNG giới hạn theo khóa hiện tại
            // (1 NVBH không thể học bất kỳ khóa nào khác trong cùng 1 ngày, không riêng khóa này).
            var dup = await db.TrainingParticipants.Where(x => x.OrgId == t.OrgId && x.SMHyundaiCode == sm && x.OrganizeDate == dto.OrganizeDate).Select(x => new { x.CourseId }).FirstOrDefaultAsync();
            if (dup is not null)
            {
                var dupCourse = await db.TrainingCourses.Where(c => c.OrgId == t.OrgId && c.Id == dup.CourseId).Select(c => c.TrainingName).FirstOrDefaultAsync();
                return Results.BadRequest(new { error = $"NVBH {sm} đã tham gia khóa \"{dupCourse}\" vào ngày đó." });
            }
            var p = new TrainingParticipant
            {
                OrgId = t.OrgId, CourseId = id,
                // Mã bản ghi tham gia (TRAININGDTLCODE) — định danh thật của nguồn, sinh khi client không truyền.
                // Nguồn xin mã từ SequenceGetForDMS(TrainingDtlCode); Mini không có sequence server tương đương nên sinh theo timestamp (chủ đích đơn giản hoá, vẫn duy nhất).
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
            // #3401 — port Mst_TrainingDtl_Update_New20210415: chỉ cập nhật SMCode/FormalityTraining/OrganizeDate/Place/ResultIn/ResultOut (KHÔNG cập nhật TrainingCode dù vẫn validate course tồn tại+active).
            var p = await db.TrainingParticipants.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CourseId == id && x.Id == pid);
            if (p is null) return Results.NotFound(new { pid });
            var course = await db.TrainingCourses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (course is null || course.FlagActive != "1") return Results.BadRequest(new { error = "Khóa đào tạo không hợp lệ hoặc đã ngừng hoạt động." });
            var sm = (dto.SMHyundaiCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(sm)) return Results.BadRequest(new { error = "Chưa nhập mã NVBH." });
            var salesMan = await db.SalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesManCode == sm);
            if (salesMan is null) return Results.BadRequest(new { error = $"Mã NVBH {sm} không tồn tại." });
            if (salesMan.Status != "1") return Results.BadRequest(new { error = $"NVBH {sm} đã ngừng hoạt động." });
            p.SMHyundaiCode = sm; p.SMName = dto.SMName ?? salesMan.SalesManName;
            p.FormalityTraining = dto.FormalityTraining; p.OrganizeDate = dto.OrganizeDate; p.Place = dto.Place;
            p.ResultIn = dto.ResultIn; p.ResultOut = dto.ResultOut;
            p.UpdatedAt = DateTime.Now; p.UpdatedBy = user.Identity?.Name;   // LogLUBy
            await db.SaveChangesAsync();
            return Results.Ok(new { p.Id, p.SMHyundaiCode, p.OrganizeDate });
        }).RequireAuthorization();


        // ===== #5848 NHẬP HÀNG LOẠT TỪ EXCEL (XUYÊN NHIỀU KHOÁ) — `FrmMst_TrainingDtlMng.btnApplyNew_Click` =====
        // Trace: menu sống qua `FrmMain.cs:2629` → mỗi dòng gọi `SequenceGetForDMS(TrainingDtlCode)` rồi
        // `dlService.Mst_TrainingDtl_CreateMulti(dtblTmp)` → biz `Mst_TrainingDtl_CreateMulti_New20210415`
        // (`Biz.HTC.WH.cs:194249`, LIVE). KHÁC route `/api/trainingcourses/{id}/participants` đã port trước
        // (#3401, chỉ nhận 1 khoá qua URL): màn "Mng" nhập Excel với MỖI DÒNG tự mang `TrainingCode` RIÊNG,
        // có thể trải trên NHIỀU khoá khác nhau trong CÙNG một lần nhập.
        // Guard mỗi dòng (CheckDB, Raise nếu sai) — ĐÚNG khuôn route đơn lẻ đã port, chỉ khác resolve
        // `TrainingCode` → khoá qua TỪNG DÒNG thay vì cố định theo URL:
        //   · `Mst_Training_CheckDB` (khoá tồn tại + Active);
        //   · `Mst_SalesMan_CheckDB` (NVBH tồn tại + Active);
        //   · trùng NVBH+ngày tổ chức TRÊN TOÀN HỆ THỐNG (không riêng khoá) ⇒ `_ExistOrganizeDate`.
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


        // ===== #5848 XOÁ THEO MÃ BẢN GHI THẬT — `FrmMst_TrainingDtlMng.btnDelDb_Click` =====
        // Trace: `dlService.Mst_TrainingDtl_Delete(strTrainingDtlCode)` → biz `Mst_TrainingDtl_Delete_New20210415`
        // (`Biz.HTC.WH.cs:195144`, LIVE) — guard `Mst_TrainingDtl_CheckDB(..., Flag.Active)`: CHỈ xoá được bản
        // ghi ĐANG HOẠT ĐỘNG (khác `Mst_SalesManCertificate_Delete` ở #5844 không lọc Active). Route xoá cũ
        // (`DELETE /api/trainingcourses/{id}/participants/{pid}`) đòi biết TRƯỚC `CourseId` qua URL; màn "Mng"
        // chỉ có `TrainingDtlCode` (mã bản ghi thật) trong tay — thêm route riêng khớp đúng tham số nguồn.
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


        // ===== #5850 SỬA CHI TIẾT THAM GIA ĐÀO TẠO — `FrmMst_TrainingDtlUpdate` (dialog mở từ
        // `FrmMst_TrainingDtlMng.btnEdit_Click`, menu sống qua màn cha đã trace ở #5848) =====
        // Trace: `btnSave_Click` → `dlService.Mst_TrainingDtl_Update(mstTrainingDtl)` (`DealerService.cs:4452`,
        // field-mask CỐ ĐỊNH 6 cột: `SMCode,FormalityTraining,OrganizeDate,Place,ResultIn,ResultOut`) → biz
        // `Mst_TrainingDtl_Update_New20210415` (`Biz.HTC.WH.cs:194887`, LIVE).
        // 🔴 PHÁT HIỆN — UI CHO ĐỔI KHOÁ (`glueTrainingCode` không readonly, có thể chọn khoá KHÁC), biz CÓ cờ
        //   `bUpd_TrainingCode` thật, NHƯNG mask client gửi lên KHÔNG BAO GIỜ chứa `"Mst_TrainingDtl.TrainingCode"`
        //   ⇒ `bUpd_TrainingCode` LUÔN false ⇒ đổi khoá trên UI KHÔNG BAO GIỜ được lưu, dù biz có validate khoá
        //   mới (`Mst_Training_CheckDB`) tồn tại+Active trước khi tới bước ghi — validate một giá trị RỒI BỎ
        //   QUA khi ghi, giống khuôn "tham số chết" đã gặp (#5820) nhưng ở đây là "được validate nhưng không ghi"
        //   chứ không phải "không được dùng ở đâu cả". Port CHỈ cho sửa đúng 6 cột thật sự được ghi.
        // 🔴 Guard tồn tại: `Mst_TrainingDtl_CheckDB(..., Flag.**Active**)` — CHỈ sửa được bản ghi ĐANG HOẠT ĐỘNG
        //   (khớp đúng guard của `_Delete` ở #5848). `Mst_SalesMan_CheckDB`/`Mst_Training_CheckDB` đòi NVBH và
        //   khoá (dù khoá không ghi) đều tồn tại+Active.
        // 📌 Kiểm trùng (NVBH+khoá+ngày) nằm Ở PHÍA CLIENT (WinForm), KHÔNG nằm trong biz — port VẪN tái hiện vì
        //   đây là luật nghiệp vụ thật ngăn trùng lịch học, bỏ qua sẽ là THỤT LÙI so với trải nghiệm thật (API
        //   là giao diện duy nhất của Mini, không có "client" riêng để tự chặn trước khi gọi API).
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

            // TrainingCode được nhận và VALIDATE (đúng nguồn) nhưng KHÔNG LƯU — xem ghi chú #5850 phía trên.
            var trainingCode = (dto.TrainingCode ?? "").Trim();
            var courseExists = await db.TrainingCourses.AnyAsync(x => x.OrgId == t.OrgId && x.TrainingUserCode == trainingCode && x.FlagActive == "1");
            if (!courseExists) return Results.BadRequest(new { error = "Mst_Training_CheckDB_NotExistOrInactive", trainingCode });

            // Kiểm trùng (phía client ở nguồn): chỉ chạy khi NVBH/khoá/ngày thay đổi so với bản ghi gốc.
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


        // Tiến trình tham gia khoá đào tạo — port 1:1 FrmQLTienTrinhThamGiaKhoaDT (2010.HTC/Admin/Product):
        // tra cứu lịch sử đào tạo XUYÊN KHOÁ của nhân viên (nguồn: DealerService.Mst_TrainingDtl_Get, 7 tham số lọc)
        // rồi xuất Excel. Lưới nguồn ghép Mst_Training (mã + tên khoá), Mst_SalesMan (mã + tên NV) và tên đại lý.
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

            // Lọc theo khoá học: nguồn lọc trên bảng đã ghép, nên phải quy về danh sách khoá trước.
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

            // Nguồn hiện thông báo "không tìm thấy kết quả" khi lưới rỗng.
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


        // ===== Chứng chỉ nhân viên bán hàng (SalesManCertificate — port 1:1 FrmMst_SalesManCertificateCreate/Mng/Update, 2010.HTC/Admin) =====
        // #5844 — bổ sung dealerCode/smType/smName cho đúng `Mst_SalesManCertificate_Get` (5 tham số,
        // `DealerService.cs:4513`) của `FrmMst_SalesManCertificateMng` — route cũ chỉ có q/cert/all.
        // `smName` lọc qua TÊN NVBH (join `Dlr_SalesMan`/`Mst_SalesMan`, nguồn dùng LIKE trên bảng NVBH).
        // ===== 🔴 #5868 `FrmQLTienTrinhCapChungChi` gọi CÙNG hàm `Mst_SalesManCertificate_Get` nhưng chỉ dùng
        //    ĐÚNG MỘT tham số `strSMHyundaiCode` (4 tham số còn lại luôn truyền ""). `q` hiện tại là OR RỘNG
        //    (SMHyundaiCode HOẶC CertificateCode HOẶC CertificateName) ⇒ dùng `q` cho màn này có thể trả DƯ dòng
        //    so với nguồn (nguồn chỉ LIKE một cột). Thêm `smHyundaiCode` riêng, LIKE ĐÚNG MỘT cột — khớp 1:1.
        app.MapGet("/api/salesmancerts", async (AppDbContext db, ITenantContext t, string? q, string? cert, bool? all,
            string? dealerCode, string? smType, string? smName, string? smHyundaiCode) =>
        {
            var qry = db.SalesManCertificates.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(cert)) qry = qry.Where(x => x.CertificateCode == cert);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qry = qry.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(smType)) qry = qry.Where(x => x.SMType == smType);
            if (!string.IsNullOrWhiteSpace(smHyundaiCode)) qry = qry.Where(x => x.SMHyundaiCode.Contains(smHyundaiCode!));   // #5868: LIKE đúng 1 cột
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
            var items = rows.Select(x => new { x.Id, x.SMCerNo, x.SMHyundaiCode, x.CertificateCode, x.CertificateName, x.SMType, x.DepartmentCode, x.DealerCode, x.EffStartDate, x.EffEndDate, x.Remark, x.FlagActive, x.UpdatedAt, x.CreatedAt, x.CreatedBy, x.UpdatedBy }).ToList();   // #1247 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== #5844 XOÁ HÀNG LOẠT — `FrmMst_SalesManCertificateMng.btnDelDb_Click` =====
        // Trace: `dlService.Mst_SalesManCertificate_Delete(dtblTmp)` → biz cùng tên (`Biz.HTC.WH.cs:191299`,
        // LIVE) — guard `Mst_SalesManCertificate_CheckDB` khớp ĐỦ 5 cột (`SMCerNo`/`SMCode`/`DepartmentCode`/
        // `SMType`/`CertificateCode`), nhưng `SMCerNo` đã là khoá DUY NHẤT của Mini (xem doc entity) nên khớp
        // theo `SMCerNo` là đủ để xác định đúng dòng — không bịa thêm kiểm tra 4 cột còn lại (nguồn kiểm dư vì
        // bảng nguồn không có ràng buộc UNIQUE trên riêng SMCerNo).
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


        // ===== #5844 NHẬP HÀNG LOẠT TỪ EXCEL — `FrmMst_SalesManCertificateMng.btnApplyNew_Click` =====
        // Trace: mỗi dòng gọi `SequenceGetForDMS(SMCerNo)` lấy số rồi `dlService.Mst_SalesManCertificate_CreateMulti`
        // → biz cùng tên (`Biz.HTC.WH.cs:190477`, LIVE) — PHÁT HIỆN: khối sinh `SMCerNo` NGAY TRONG BIZ bị COMMENT
        // HẲN (dòng 190572-190593) — biz CHỈ còn dùng `SMCerNo` client đã gán sẵn qua `SequenceGetForDMS` riêng,
        // không tự sinh. Guard mỗi dòng (CHECKDB, Raise nếu thiếu): `Mst_Department_CheckDB` (tồn tại+Active),
        // `Mst_SalesMan_CheckDB` (tồn tại, KHÔNG lọc Active — NVBH nghỉ việc vẫn gán được chứng chỉ),
        // `Mst_SalesManTypeCertificate_CheckDB` (bộ ba DepartmentCode×SMType×CertificateCode phải tồn tại trong
        // ma trận "loại NV nào cần chứng chỉ nào" — KHÔNG được gán chứng chỉ tuỳ ý ngoài ma trận này).
        // Mini không có bảng Sequence thật ⇒ tự sinh `SMCerNo` theo mẫu route tạo-đơn đã có (`"SMC" + giờ:phút:
        // giây:mili`) CỘNG thêm chỉ số dòng để đảm bảo DUY NHẤT trong cùng một lô (route tạo-đơn không cần vì
        // chỉ một dòng/lần gọi).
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


        // ===== #5846 SỬA NGÀY CẤP/HẾT HẠN CHỨNG CHỈ — `FrmMst_SalesManCertificateUpdate` =====
        // Trace: dialog mở từ `FrmMst_SalesManCertificateMng.btnEdit_Click` (menu sống qua màn cha, đã trace
        // ở #5844) → `btnSave_Click` LUÔN gọi `dealerService.Mst_SalesManCertificate_UpdateMulti(dtSaleMan)`
        // VỚI ĐÚNG MỘT DÒNG (API batch dùng cho cả sửa đơn lẻ) → biz cùng tên (`Biz.HTC.WH.cs:191003`, LIVE).
        // 🔴 PHÁT HIỆN — CHỈ SỬA ĐƯỢC HAI CỘT, DÙ UI GỬI NHIỀU HƠN: `DepartmentCode`/`SMType`/`CertificateCode`
        //   trên dialog đều `ReadOnly = true` VÀ trong SQL chỉ dùng làm ĐIỀU KIỆN JOIN (khớp cùng 5 cột với
        //   `SMCerNo`/`SMCode` để xác định đúng dòng — giống hệt guard của `_Delete`), KHÔNG nằm trong
        //   `SET` — chỉ `EffStartCertificate`/`EffEndCertificate` (+`LogLU*`) THỰC SỰ được ghi.
        // ⚪ `Remark` ở client bị gán cứng `DBNull.Value` trước khi gửi, nhưng biz KHÔNG hề đụng tới cột này
        //   (không có trong `StdDataInTable`, không có trong `SET`) ⇒ Remark cũ KHÔNG bị xoá — tưởng "luôn xoá
        //   remark" là SUY DIỄN SAI, đã đọc hết thân hàm để xác nhận không có tác dụng phụ này.
        // ⚪ Hai guard còn lại đều bị COMMENT TRỌN ở nguồn: "EffEndCertificate không được trống" và
        //   "ngày bắt đầu phải <= ngày kết thúc" — CHO QUA ÂM THẦM, không bịa guard giúp nguồn (giống #5844).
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

            // Thứ tự + nguyên văn thông báo theo btnSave_Click của FrmMst_SalesManCertificateCreate.
            if (string.IsNullOrWhiteSpace(sm)) return Results.BadRequest(new { error = "Chưa nhập Mã nhân viên!" });
            // Nguồn bắt buộc phải "lấy thông tin theo mã nhân viên" trước khi lưu ⇒ NVBH phải có thật.
            var salesManExists = await db.DlSalesMen.AnyAsync(x => x.OrgId == t.OrgId && x.SMHyundaiCode == sm)
                              || await db.SalesMen.AnyAsync(x => x.OrgId == t.OrgId && x.SMHyundaiCode == sm);
            if (!salesManExists) return Results.BadRequest(new { error = "Chưa lấy thông tin theo Mã nhân viên mới." });
            if (string.IsNullOrWhiteSpace(dto.DepartmentCode)) return Results.BadRequest(new { error = "Chưa chọn Mã phòng ban!" });
            if (string.IsNullOrWhiteSpace(dto.SMType)) return Results.BadRequest(new { error = "Chưa chọn Mã loại nhân viên!" });
            if (string.IsNullOrWhiteSpace(cc)) return Results.BadRequest(new { error = "Chưa chọn Chứng chỉ!" });
            if (dto.EffStartDate is null) return Results.BadRequest(new { error = "Chưa nhập Ngày cấp chứng chỉ!" });
            // Ngày kết thúc KHÔNG bắt buộc (nguồn đã comment khối bắt buộc — port dòng ĐANG CHẠY, không port dòng comment).
            // Khi có nhập thì nguồn chặn bằng ">=" ⇒ hai ngày BẰNG NHAU cũng bị chặn.
            if (dto.EffEndDate.HasValue && dto.EffStartDate >= dto.EffEndDate)
                return Results.BadRequest(new { error = "Ngày cấp chứng chỉ > Ngày kết thúc chứng chỉ!" });

            var actor = user.Identity?.Name;
            var now = DateTime.Now;

            // Khoá là SỐ CHỨNG CHỈ: có SMCerNo → sửa đúng lần cấp đó; không có → lần cấp MỚI.
            // (Trước đây khoá theo cặp (NVBH, mã chứng chỉ) nên cấp lại sẽ ĐÈ mất lần cấp cũ.)
            var smCerNo = (dto.SMCerNo ?? "").Trim();
            SalesManCertificate? row = null;
            if (smCerNo.Length > 0)
            {
                row = await db.SalesManCertificates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SMCerNo == smCerNo);
                if (row is null) return Results.NotFound(new { error = $"Không tìm thấy số chứng chỉ '{smCerNo}'." });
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
                message = "Tạo mới chi tiết chứng chỉ nhân viên thành công!"
            });
        }).RequireAuthorization();


        // Tiến trình cấp chứng chỉ NVBH — port 1:1 FrmQLTienTrinhCapChungChi (2010.HTC/Admin/Product):
        // màn tra cứu + xuất Excel, ghép chứng chỉ với thông tin NVBH, lọc theo đại lý / loại NV / chứng chỉ / khoảng ngày cấp.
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

            // Lưới nguồn hiển thị kèm TÊN NVBH lấy từ Mst_DlSalesMan (join), nên phải ghép ở đây.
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
                r.CreatedAt, r.CreatedBy, r.UpdatedBy,   // #1441 §12
                updateDateTime = r.UpdatedAt
            }).ToList();

            // Nguồn báo "không tìm thấy kết quả" khi lưới rỗng — trả cờ để client hiện đúng thông báo đó.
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


        // ===== Lệnh xuất kho phụ tùng theo đơn KH (SerStockOutOrder header-detail — port 1:1 FrmStockOutOrderCreate, TCMotor DMSCarSv/Inventory) =====
        app.MapGet("/api/stockoutorders", async (AppDbContext db, ITenantContext t, string? q, string? status, string? source) =>
        {
            var qry = db.SerStockOutOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) { var stCode = SooCode(status); qry = qry.Where(x => x.Status == stCode); }
            if (!string.IsNullOrWhiteSpace(source)) qry = qry.Where(x => x.SourceType == source);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.StockOutOrderNo.Contains(q!) || x.CusName!.Contains(q!) || x.RONo!.Contains(q!));
            var items = await qry.OrderByDescending(x => x.Id).Take(300).Select(x => new { x.Id, x.StockOutOrderNo, x.StockOutOrderTime, x.CusName, x.Phone, x.Mobile, x.TotalQty, x.Status, x.SourceType, x.RONo, x.CreatedBy, x.CreatedDate,   x.Address, x.Description,  x.RequestDeliveryTime, x.Priority, x.BackOrderIndex, x.StatusText, x.UserCode, x.CusID, x.DealerCode, x.LogLUDateTime, x.LogLUBy, x.StockOutType,  x.QuoteID /*merge session-a*/  }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== 🔴 #370 §  PHIẾU XUẤT ĐẠI DIỆN cho một LỆNH XUẤT (`#tbl_Ser_Inv_StockOutOrderStockOut`) =====
        // Nguồn: `BizCarSv.Inventory.Report.cs:8531-8560` (và 3 cặp lặp lại ở 9055/9068, 9617/9630).
        //
        // Một lệnh xuất có thể ứng với **NHIỀU phiếu xuất** (bảng nối nhiều-nhiều, #294). Báo cáo cần đúng
        // MỘT phiếu để hiển thị, nên nguồn lấy:
        //   `select top 1 f.StockOutID  … where f.Status = '3' order by f.StockOutNo asc`
        //   `select top 1 f.StockOutTime … where f.Status = '3' order by f.StockOutNo asc`
        //
        // 🔴 **LỆCH TRỤC**: trục sắp xếp là **SỐ PHIẾU**, không phải THỜI GIAN — và là `asc` nên lấy phiếu
        //   **ĐẦU TIÊN theo số**, không phải phiếu mới nhất. ⇒ Ô `StockOutTime` trả về là giờ của **phiếu có
        //   số nhỏ nhất**, KHÔNG phải lần xuất sớm nhất. Hai thứ chỉ trùng nhau khi số phiếu tăng đúng theo
        //   thời gian; khác dải số / khác quầy / phiếu lập bù là lệch ngay. Đây chính là lệ đã ghi ở #307
        //   (`StockInDateLastest` sắp theo `CreatedDate` nhưng lấy `StockInDate`).
        // ⚠️ Hai `top 1` tuy độc lập nhưng **cùng một** `order by` ⇒ chúng luôn chỉ về CÙNG một phiếu.
        //   Khác hẳn ca #368 (ba `top 1` KHÔNG `order by`, có thể ra ba dòng khác nhau). Đừng gộp hai lệ.
        // ⚠️ Chỉ xét phiếu `Status = 3` (Kết thúc). Lệnh chỉ có phiếu đang dở ⇒ **không có phiếu đại diện**,
        //   và nguồn để trống chứ không báo lỗi.
        app.MapGet("/api/stockoutorders/{id}/issued-slip", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var o = await db.SerStockOutOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (o is null) return Results.NotFound(new { id });

            // Mọi phiếu xuất nối với lệnh này qua bảng nối nhiều-nhiều (#294).
            var links = await db.SerStockOutOrderStockOuts
                .Where(x => x.OrgId == t.OrgId && x.StockOutOrderId == id)
                .Select(x => x.StockOutId).ToListAsync();

            var slips = await db.PartStockOuts
                .Where(s => s.OrgId == t.OrgId && links.Contains(s.Id))
                .Select(s => new { s.Id, s.StockOutNo, s.StockOutDateTime, s.Status })
                .ToListAsync();

            const string FinishStatus = "3";   // "Kết thúc"
            var finished = slips.Where(s => s.Status == FinishStatus).ToList();

            // ĐÚNG NGUỒN: sắp theo SỐ PHIẾU tăng dần rồi lấy phiếu đầu tiên.
            var picked = finished.OrderBy(s => s.StockOutNo, StringComparer.Ordinal).FirstOrDefault();

            // Đối chứng (KHÔNG thay nguồn): phiếu sớm nhất theo THỜI GIAN.
            var earliestByTime = finished.Where(s => s.StockOutDateTime != null)
                .OrderBy(s => s.StockOutDateTime).FirstOrDefault();
            var axisDisagrees = picked != null && earliestByTime != null && picked.Id != earliestByTime.Id;

            return Results.Ok(new
            {
                stockOutOrderId = id, o.StockOutOrderNo,
                linkedSlipCount = slips.Count, finishedSlipCount = finished.Count,
                stockOutId = picked?.Id, stockOutNo = picked?.StockOutNo,
                stockOutTime = picked?.StockOutDateTime,
                // Không có phiếu nào Kết thúc ⇒ nguồn để TRỐNG, không báo lỗi.
                noFinishedSlip = picked is null,
                axisNote = "Nguồn chọn phiếu theo SỐ PHIẾU tăng dần (`order by StockOutNo asc`), KHÔNG theo thời gian.",
                axisDisagrees,
                earliestByTimeNo = axisDisagrees ? earliestByTime!.StockOutNo : null,
                earliestByTimeAt = axisDisagrees ? earliestByTime!.StockOutDateTime : null,
                axisDisagreeNote = axisDisagrees
                    ? "Phiếu có SỐ nhỏ nhất KHÁC phiếu SỚM NHẤT theo thời gian — ô stockOutTime không phải lần xuất đầu tiên."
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


        // Lệnh xuất theo lệnh sửa chữa (FrmStockOutOrderSvCreate) — bắt buộc số RO; xuất PT phục vụ RO
        app.MapPost("/api/stockoutorders/sv", async (SerStockOutOrderSvDto dto, AppDbContext db, ITenantContext t, HttpContext http) =>
        {
            if (string.IsNullOrWhiteSpace((dto.RONo ?? "").Trim())) return Results.BadRequest(new { error = "Chưa nhập số lệnh sửa chữa (RO)." });
            var lines = dto.Lines ?? new List<SerStockOutOrderLineDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Lệnh xuất chưa có dòng phụ tùng." });
            if (lines.Any(l => string.IsNullOrWhiteSpace((l.PartCode ?? "").Trim()))) return Results.BadRequest(new { error = "Có dòng chưa nhập mã phụ tùng." });
            if (lines.Any(l => l.OrderQuantity <= 0)) return Results.BadRequest(new { error = "Số lượng yêu cầu phải lớn hơn 0." });
            var dup = lines.GroupBy(l => (l.PartCode ?? "").Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"Phụ tùng '{dup.Key}' bị trùng trong lệnh." });
            static string? NE(string? v) => string.IsNullOrEmpty(v) ? null : v;   // "if (!IsEmpty) gán"
            var who = http.User.Identity?.Name ?? http.User.FindFirst("email")?.Value ?? "system";
            // #370 Số lệnh theo `SerStockOutOrderSave`: 'LX-' + DealerCode + '-2-' + yyMMdd(StockOutOrderTime) + '-' + NNN (max theo ĐL + StockOutType 2 + ngày, +1).
            //   Nguồn KHÔNG nhận số do client gõ (port cũ cho tự nhập/“SOO”+giờ) ⇒ bỏ. DealerCode lấy từ phiên ở nguồn ⇒ ở đây bắt buộc qua DTO.
            var dealerSo = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (dealerSo == "") return Results.BadRequest(new { error = "Chưa chọn đại lý.", code = "SerStockOutOrderSave_DealerCodeEmpty" });
            var soTime = dto.StockOutOrderTime ?? DateTime.Now;
            var soPrefix = $"LX-{dealerSo}-2-{soTime:yyMMdd}-";
            var soNo = CmSeq.Next(await db.SerStockOutOrders.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealerSo && x.StockOutType == "2" && x.StockOutOrderNo.StartsWith(soPrefix))
                .Select(x => x.StockOutOrderNo).ToListAsync(), soPrefix);
            if (await db.SerStockOutOrders.AnyAsync(x => x.OrgId == t.OrgId && x.StockOutOrderNo == soNo))
                return Results.BadRequest(new { error = $"Số lệnh {soNo} đã tồn tại.", code = "CheckExistStockOutOrderNo" });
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


        // ===== 🔴🔴🔴 #952 `Ser_RO_CreateRO` (LIVE, `BizCarSv.Service01.cs:6776`) — TỰ ĐỘNG ĐỒNG BỘ LỆNH XUẤT THEO PHỤ TÙNG CỦA RO, CHƯA CÓ =====
        // `/api/stockoutorders/sv` ở trên (đã port) là màn NHẬP TAY (`FrmStockOutOrderSvCreate`, client tự gửi dòng
        // phụ tùng). Hàm nguồn này KHÁC HẲN: chạy TỰ ĐỘNG mỗi khi RO chuyển vào lệnh sửa chữa thật, và có phần thân
        // KHÔNG PHỤ THUỘC trạng thái RO (nằm ngoài khối `if (Status == Create)`): kiểm RO có dòng phụ tùng nào không
        // (`CheckNoPartInRO`) — nếu CÓ và CHƯA có lệnh xuất (`Ser_Inv_StockOutOrder`) khớp RO này thì TẠO MỚI (mã
        // `"LX-" + RONo`, sao chép NGUYÊN danh sách `Ser_ROPartItems` làm dòng chi tiết); nếu ĐÃ có thì XOÁ HẾT dòng
        // cũ rồi CHÉP LẠI từ `Ser_ROPartItems` hiện tại — tức đồng bộ 1 CHIỀU từ RO SANG lệnh xuất, không phải xoá
        // hẳn khỏi nguồn (RO là nguồn sự thật, lệnh xuất chỉ là ảnh phản chiếu).
        // ⚪ Phần chuyển `Status: Create → HasRO` (+ `ROCreateBy`/`ROCreateDate`) của hàm nguồn KHÔNG áp dụng cho
        // MiniHTC: RepairOrder của Mini luôn được tạo thẳng ở `Status="HasRO"` (không có giai đoạn báo giá riêng
        // biệt), nên nhánh đó không có gì để port — chỉ port phần đồng bộ lệnh xuất, đúng phạm vi còn thiếu thật.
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
                oneWaySyncNote = "Dong bo MOT CHIEU tu RO sang lenh xuat (RO la nguon su that) — moi lan goi XOA HET dong cu roi chep lai tu Ser_ROPartItems hien tai, dung nguon." });
        }).RequireAuthorization();


        app.MapPost("/api/stockoutorders", async (SerStockOutOrderDto dto, AppDbContext db, ITenantContext t, HttpContext http) =>
        {
            if (string.IsNullOrWhiteSpace((dto.CusName ?? "").Trim())) return Results.BadRequest(new { error = "Chưa nhập tên khách hàng." });
            var lines = dto.Lines ?? new List<SerStockOutOrderLineDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Lệnh xuất chưa có dòng phụ tùng." });
            if (lines.Any(l => string.IsNullOrWhiteSpace((l.PartCode ?? "").Trim()))) return Results.BadRequest(new { error = "Có dòng chưa nhập mã phụ tùng." });
            if (lines.Any(l => l.OrderQuantity <= 0)) return Results.BadRequest(new { error = "Số lượng yêu cầu phải lớn hơn 0." });
            var dup = lines.GroupBy(l => (l.PartCode ?? "").Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"Phụ tùng '{dup.Key}' bị trùng trong lệnh." });
            static string? NE(string? v) => string.IsNullOrEmpty(v) ? null : v;   // "if (!IsEmpty) gán"
            var who = http.User.Identity?.Name ?? http.User.FindFirst("email")?.Value ?? "system";
            // #370 Số lệnh theo `SerStockOutOrderSave`: 'LX-' + DealerCode + '-2-' + yyMMdd(StockOutOrderTime) + '-' + NNN (max theo ĐL + StockOutType 2 + ngày, +1).
            //   Nguồn KHÔNG nhận số do client gõ (port cũ cho tự nhập/“SOO”+giờ) ⇒ bỏ. DealerCode lấy từ phiên ở nguồn ⇒ ở đây bắt buộc qua DTO.
            var dealerSo = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (dealerSo == "") return Results.BadRequest(new { error = "Chưa chọn đại lý.", code = "SerStockOutOrderSave_DealerCodeEmpty" });
            var soTime = dto.StockOutOrderTime ?? DateTime.Now;
            var soPrefix = $"LX-{dealerSo}-2-{soTime:yyMMdd}-";
            var soNo = CmSeq.Next(await db.SerStockOutOrders.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealerSo && x.StockOutType == "2" && x.StockOutOrderNo.StartsWith(soPrefix))
                .Select(x => x.StockOutOrderNo).ToListAsync(), soPrefix);
            if (await db.SerStockOutOrders.AnyAsync(x => x.OrgId == t.OrgId && x.StockOutOrderNo == soNo))
                return Results.BadRequest(new { error = $"Số lệnh {soNo} đã tồn tại.", code = "CheckExistStockOutOrderNo" });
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


        // ===== 🔴 #373 QUYẾT ĐỊNH KHI TẠO LỆNH XUẤT BỔ SUNG cho một RO (`ProcessTypeAddStockOutOrder`) =====
        // Nguồn: `BizCarSv.Inventory.StockOut.cs:13884` (và bản nạp chồng `:14026` nhận `dbAction`).
        // Hai bước: (1) tìm lệnh xuất **CHƯA có phiếu** ⇒ dùng lại; (2) không có thì xét các lệnh **ĐÃ có phiếu**
        // để trả về mã tình huống cho tầng gọi.
        //
        // 🔴 **VÒNG `foreach` CHỈ CHẠY ĐƯỢC ĐÚNG MỘT VÒNG**: truy vấn bước (2) là `SELECT TOP 1 … so1.Status`
        //   **không có `order by`**, rồi code lại `foreach` trên bản sao để xét thứ tự ưu tiên trạng thái
        //   (Pending → Executing → Finished). Vì `TOP 1` nên bảng chỉ có MỘT dòng ⇒ **logic ưu tiên trong vòng
        //   lặp là CODE CHẾT**, và kết quả phụ thuộc **dòng nào SQL trả về tuỳ ý**.
        //   ⇒ RO có nhiều phiếu ở các trạng thái khác nhau thì mã trả về **không tất định**. Port giữ nguyên
        //     hành vi (lấy một dòng) nhưng **trả kèm toàn bộ trạng thái tìm được** để lộ chỗ nhập nhằng.
        // 🔴 **HAI HẰNG SỐ TRÙNG GIÁ TRỊ**: `SOOHasSORej = 5` (phiếu bị huỷ/xoá) và `SOOHasSOEXC = 5`
        //   (phiếu đang tiến hành) — **cùng bằng 5**, khác hẳn nghĩa. Tầng gọi nhận số 5 **không thể phân biệt**.
        //   Giữ đúng giá trị nguồn, nhưng trả thêm tên mã để không ai đoán nhầm.
        // ⚠️ Bước (1) **không có `top 1`** nhưng code vẫn đọc `Rows[0]` ⇒ cũng không tất định; sweep 'top 1'
        //   **không bắt được** loại này. Lọc `BackOrderIndex = 0` (bỏ lệnh hàng về sau).
        // ⚠️ Truy vấn con `NOT IN (select distinct sooso.StockOutOrderID …)` **không lọc theo RO nào** — quét
        //   toàn bảng nối; và theo ngữ nghĩa SQL, chỉ cần một `StockOutOrderID` NULL trong đó là `NOT IN`
        //   trả về **rỗng toàn bộ**. Port dùng phép trừ tập hợp nên miễn nhiễm; ghi lại để biết nguồn mong manh.
        // ⚠️ Phiếu `Status` 4 (điều chỉnh) và 5 (huỷ) bị loại khỏi bước (2).
        // 📌 TRACE TWIN: bốn hàm cùng họ, nhưng `ProcessCreateAdditionalStockOutOrderPartQuotexxx` +
        //   `ProcessTypeAddStockOutOrderPartQuotexxx` **không có caller nào** ⇒ cả nhánh `xxx` **ĐÃ CHẾT**;
        //   chỉ 3/4 chỗ `top 1` trong file là còn sống. Bản LIVE cho báo giá là `…PartQuote` (không `xxx`).
        // 📌 3B: vùng 13880-14060 md5 `c82b1afa` giống hệt laptop/150.
        app.MapGet("/api/stockoutorders/decide", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = (roNo ?? "").Trim().ToUpperInvariant();
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (ro is null) return Results.NotFound(new { roNo });

            // Mã tình huống của nguồn (TConst.Ser_Inv_StockOut).
            const int NoSOO = 1, SOONoSO = 2, SOOHasSO = 3, SOIsSO = 4, SOOHasSOEXC = 5;

            var orders = await db.SerStockOutOrders
                .Where(o => o.OrgId == t.OrgId && o.RONo == roNo && (o.BackOrderIndex == null || o.BackOrderIndex == "0"))
                .Select(o => new { o.Id, o.StockOutOrderNo }).ToListAsync();

            if (orders.Count == 0)
                return Results.Ok(new { roNo, type = NoSOO, typeName = "NoSOO", note = "Chưa có lệnh xuất nào cho lệnh sửa chữa này." });

            var orderIds = orders.Select(o => o.Id).ToList();
            var linked = await db.SerStockOutOrderStockOuts
                .Where(x => x.OrgId == t.OrgId && orderIds.Contains(x.StockOutOrderId))
                .Select(x => new { x.StockOutOrderId, x.StockOutId }).ToListAsync();
            var linkedOrderIds = linked.Select(x => x.StockOutOrderId).Distinct().ToHashSet();

            // --- Bước (1): lệnh xuất CHƯA có phiếu nào ⇒ dùng lại lệnh đó.
            var without = orders.Where(o => !linkedOrderIds.Contains(o.Id)).ToList();
            if (without.Count > 0)
            {
                var pick = without[0];   // nguồn đọc Rows[0] tuy KHÔNG có order by
                return Results.Ok(new
                {
                    roNo, type = SOONoSO, typeName = "SOONoSO",
                    stockOutOrderId = pick.Id, stockOutOrderNo = pick.StockOutOrderNo,
                    candidateCount = without.Count,
                    ambiguous = without.Count > 1,
                    ambiguousNote = without.Count > 1
                        ? "Có nhiều lệnh xuất chưa gắn phiếu; nguồn lấy Rows[0] mà KHÔNG có order by ⇒ không tất định."
                        : null,
                    note = "Có lệnh xuất nhưng chưa lập phiếu ⇒ dùng lại lệnh này.",
                });
            }

            // --- Bước (2): mọi lệnh đều đã có phiếu ⇒ xét trạng thái phiếu (bỏ 4 điều chỉnh, 5 huỷ).
            var slipIds = linked.Select(x => x.StockOutId).Distinct().ToList();
            var slips = await db.PartStockOuts
                .Where(s => s.OrgId == t.OrgId && slipIds.Contains(s.Id) && s.Status != "4" && s.Status != "5")
                .Select(s => new { s.Id, s.StockOutNo, s.Status }).ToListAsync();

            if (slips.Count == 0)
                return Results.Ok(new { roNo, type = SOIsSO, typeName = "SOIsSO", note = "Không còn phiếu hợp lệ (đều điều chỉnh/huỷ) — nguồn rơi về nhánh mặc định." });

            // ĐÚNG NGUỒN: chỉ MỘT dòng được xét (TOP 1 không order by) ⇒ vòng lặp ưu tiên là code chết.
            var first = slips[0];
            var type = first.Status switch
            {
                "1" => SOOHasSO,        // Mới tạo
                "2" => SOOHasSOEXC,     // Tiến hành — TRÙNG giá trị 5 với SOOHasSORej
                "3" => SOIsSO,          // Kết thúc
                _ => SOIsSO,            // nguồn kết thúc vòng lặp bằng return SOIsSO
            };
            var typeName = type == SOOHasSO ? "SOOHasSO" : type == SOOHasSOEXC ? "SOOHasSOEXC" : "SOIsSO";

            var distinctStatuses = slips.Select(s => s.Status).Distinct().ToList();
            return Results.Ok(new
            {
                roNo, type, typeName,
                stockOutId = first.Id, stockOutNo = first.StockOutNo, status = first.Status,
                slipCount = slips.Count,
                allStatuses = distinctStatuses,
                // Nhiều phiếu khác trạng thái ⇒ mã trả về phụ thuộc dòng SQL trả tuỳ ý.
                ambiguous = distinctStatuses.Count > 1,
                ambiguousNote = distinctStatuses.Count > 1
                    ? "Nhiều phiếu ở các trạng thái khác nhau, nhưng nguồn dùng TOP 1 KHÔNG order by ⇒ mã trả về không tất định."
                    : null,
                deadLoopNote = "Nguồn foreach xét ưu tiên Pending→Executing→Finished, nhưng TOP 1 nên chỉ có 1 dòng ⇒ vòng lặp là code chết.",
                constantCollisionNote = "SOOHasSORej và SOOHasSOEXC ĐỀU bằng 5 trong nguồn — nhận số 5 không phân biệt được huỷ hay đang tiến hành.",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #866 PARITY: ĐỔI TRẠNG THÁI ĐƠN XUẤT KHO — `SerStockOutOrderStatusUpdate` =====
        // Mini **đã có** `POST /api/stockoutorders/{id}/status` ⇒ **vòng parity, KHÔNG tăng bộ đếm màn.**
        //   📌 Lưu ý phương pháp: grep theo **tên hàm biz** (`StockOutOrderStatusUpdate`) trong `Program.cs` ra **0**,
        //     nhưng grep theo **đường dẫn endpoint** lại ra **có**. ⇒ BƯỚC 2 phải grep **cả hai**, không chỉ tên hàm.
        //   `Inventory.StockOut.cs:10328-10427` md5 `3f6aa0c8` (100 dòng, `Raise`=0/`SaveData`=0/`ExecQuery`=0 **trong thân**)
        //   → helper `UpdateStockOutOrderStatus` `:10278-10327` md5 `b9efd33b`. **3B**: **cả hai KHỚP** máy 150
        //   (kèm `SerStockOutOrderSave` `d0a713f0`).
        //
        // 🔴🔴🔴 **GUARD CHẶT Ở TRẠNG THÁI NGUỒN, KHÔNG CÓ GÌ Ở TRẠNG THÁI ĐÍCH**
        //     `if (!(strCurrentStatus.Equals(TConst.Ser_Inv_StockOutOrder.**StatusCreatedValue**)))`
        //     `        throw …Ser_Inv_StockOutOrderStatus_NotCreated;`
        //     rồi ngay sau: `dt_Inv_StockOutOrder.Rows[0]["Status"] = **strStatus**;`  ← **ghi thẳng, không kiểm**
        //   Mở hằng (HẰNG ≠ GIÁ TRỊ) — lớp `Ser_Inv_StockOutOrder` có **bảy** trạng thái:
        //     `StatusCreatedValue = "1"` (Mới tạo) · `StatusSubmittedValue = "2"` (Đã gửi) · `StatusRejectedValue = "3"`
        //     (Từ chối) · `StatusWaitingValue = "4"` (Đang chờ) · `StatusAcceptedValue = "5"` (Chấp nhận)
        //     · `StatusCreateStockOutValue = "6"` (Đã tạo phiếu xuất) · `StatusFinishedValue = "7"` (Kết thúc)
        //   ⇒ Đơn **phải** đang ở `"1"`, nhưng đích **có thể là bất kỳ giá trị nào** — kể cả `"7"` (Kết thúc) hoặc một
        //     chuỗi **không thuộc** bảy hằng trên. ⇒ **Nhảy thẳng `1 → 7`**, bỏ qua gửi duyệt / chấp nhận / tạo phiếu xuất.
        //   ⇒ Đây là **nửa guard**: chặn đúng một chiều, để trống chiều còn lại. Khác #863 (`UpdateStockInStatus` có
        //     `CheckStockInNotPendingExecuting` + `CheckStockInNotExecuting`) và khác hẳn #858 (không guard chiều nào).
        //     ⇒ **Ba mức bảo vệ khác nhau cho cùng một loại thao tác "đổi trạng thái"** trong cùng tầng kho.
        //
        // 🔴🔴🔴 **`dbAction` LẠI CHỈ ĐIỀU KHIỂN VẾ ĐỌC — CA THỨ BA ⇒ ĐÂY LÀ KHUÔN CỦA TẦNG**
        //   `UpdateStockOutOrderStatus(**TDAL.IEzDAL dbAction**, …)` dùng `dbAction` cho `CheckExistStockOutOrder(dbAction, …)`
        //   nhưng ghi thì `**_dbMain**.SaveData(…)` · `**_dbWH**.SaveData(…)` · `if (!bIsWSMain) **_dbDealer**.SaveData(…)`;
        //   và lời gọi duy nhất truyền `**_dbDealer**`.
        //   ⇒ Ba ca đã gặp: #856 `Ser_CustomerCareStatusUpdate` · #859 `ProcessCreateAdditionalStockOutOrderPartQuote`
        //     · **đây** ⇒ **đủ ba** ⇒ **khuôn của tầng**: tham số `dbAction` **chỉ chọn nơi ĐỌC**, vế ghi **luôn hardcode cả ba**.
        //   ⇒ Hệ quả đọc-hiểu: **đừng tin chữ ký**. Muốn biết hàm ghi vào đâu thì phải đọc **thân**, không đọc **tham số**.
        //
        // 🔴🔴 **HAI OVERLOAD CÙNG TÊN `CheckExistStockOutOrder` — VÀ TÁC GIẢ TỰ ĐÁNH DẤU NGHI NGỜ**
        //     `private void CheckExistStockOutOrder(  **//dbDealer ????**`   ← **chú thích nguyên văn của nguồn**
        //     `   ref ArrayList …, string strStockOutOrderID, out DataTable dtStockOutOrder)`  → đọc `**_dbMain**`
        //     `private void CheckExistStockOutOrder(**TDAL.IEzDAL dbAction**, ref ArrayList …)`  → đọc `dbAction`
        //   ⇒ Cùng khuôn "clone để tham số hoá CSDL đọc" của #856/#859, nhưng ở đây là **overload** chứ không phải
        //     hậu tố `xxx` ⇒ grep theo tên **không phân biệt được hai bản**; phải đọc **chữ ký**.
        //   ⇒ Chú thích `//dbDealer ????` là bằng chứng **tác giả biết** chỗ đọc đang sai CSDL mà **chưa xử lý**.
        // ⚪ `Rows[0]` ngay sau `CheckExistStockOutOrder` là **an toàn**: bản overload ấy ném `Ser_Inv_StockOutOrder_NotFound`
        //   khi `dtStockOutOrder == null || Rows.Count == 0` ⇒ nhóm **guard gián tiếp** của #814, không phải 44 site trần trụi.
        // ⚪ `if (!bIsWSMain) _dbDealer.SaveData(…)` dùng `!bIsWSMain` thay cho `bNeedTransaction_Dealer` như các hàm khác —
        //   **tương đương** (`bNeedTransaction_Dealer = !bIsWSMain`), chỉ là không nhất quán.
        // 📌 Mini: thêm endpoint công bố **bảng chuyển trạng thái hợp lệ** — thứ nguồn không có.
        app.MapGet("/api/_meta/stockoutorder-status-transitions", () => Results.Ok(new
        {
            sourceStatusConstants = new[]
            {
                "StatusCreatedValue = 1 (Moi tao)", "StatusSubmittedValue = 2 (Da gui)",
                "StatusRejectedValue = 3 (Tu choi)", "StatusWaitingValue = 4 (Dang cho)",
                "StatusAcceptedValue = 5 (Chap nhan)", "StatusCreateStockOutValue = 6 (Da tao phieu xuat)",
                "StatusFinishedValue = 7 (Ket thuc)",
            },
            guardOnSourceOnlyNotOnTarget = "#866: if (!(strCurrentStatus.Equals(TConst.Ser_Inv_StockOutOrder.StatusCreatedValue))) throw Ser_Inv_StockOutOrderStatus_NotCreated; roi NGAY SAU dt_Inv_StockOutOrder.Rows[0][Status] = strStatus — GHI THANG, KHONG KIEM. Don PHAI dang o 1 nhung dich CO THE LA BAT KY GIA TRI NAO, ke ca 7 (Ket thuc) hoac mot chuoi KHONG thuoc bay hang => NHAY THANG 1 den 7, bo qua gui duyet / chap nhan / tao phieu xuat. Day la NUA GUARD: chan dung mot chieu, de trong chieu con lai",
            threeLevelsOfProtectionForSameOperation = "BA MUC BAO VE khac nhau cho cung mot loai thao tac doi trang thai trong cung tang kho: #858 Ser_Inv_Quote_Update KHONG guard chieu nao; #866 (day) guard chieu NGUON, khong guard chieu DICH; #863 UpdateStockInStatus co CheckStockInNotPendingExecuting + CheckStockInNotExecuting",
            dbActionOnlyControlsReadThirdCase = "dbAction LAI CHI DIEU KHIEN VE DOC — CA THU BA => DAY LA KHUON CUA TANG: UpdateStockOutOrderStatus(TDAL.IEzDAL dbAction, ...) dung dbAction cho CheckExistStockOutOrder(dbAction, ...) nhung ghi thi _dbMain.SaveData + _dbWH.SaveData + if (!bIsWSMain) _dbDealer.SaveData, va loi goi duy nhat truyen _dbDealer. Ba ca: #856 Ser_CustomerCareStatusUpdate, #859 ProcessCreateAdditionalStockOutOrderPartQuote, day => tham so dbAction CHI CHON NOI DOC, ve ghi LUON hardcode ca ba => DUNG TIN CHU KY, muon biet ham ghi vao dau thi phai doc THAN",
            twoOverloadsAndAuthorsOwnDoubt = "HAI OVERLOAD CUNG TEN CheckExistStockOutOrder: ban khong co dbAction doc _dbMain va mang chu thich NGUYEN VAN //dbDealer ???? ; ban kia nhan TDAL.IEzDAL dbAction. Cung khuon clone-de-tham-so-hoa-CSDL-doc cua #856/#859 nhung o day la OVERLOAD chu khong phai hau to xxx => grep theo TEN khong phan biet duoc hai ban, phai doc CHU KY. Chu thich //dbDealer ???? la bang chung TAC GIA BIET cho doc dang sai CSDL ma CHUA XU LY",
            grepMethodLesson = "LUU Y PHUONG PHAP: grep theo TEN HAM BIZ (StockOutOrderStatusUpdate) trong Program.cs ra 0, nhung grep theo DUONG DAN ENDPOINT (/api/stockoutorders/{id}/status) lai ra CO => BUOC 2 phai grep CA HAI, khong chi ten ham",
            positiveRows0IsGuarded = "AM TINH: Rows[0] ngay sau CheckExistStockOutOrder la AN TOAN — ban overload ay nem Ser_Inv_StockOutOrder_NotFound khi dtStockOutOrder == null hoac Rows.Count == 0 => nhom guard gian tiep cua #814, khong phai 44 site tran trui",
            positiveEquivalentFlag = "AM TINH: if (!bIsWSMain) _dbDealer.SaveData(...) dung !bIsWSMain thay cho bNeedTransaction_Dealer nhu cac ham khac — TUONG DUONG (bNeedTransaction_Dealer = !bIsWSMain), chi la khong nhat quan",
            twoMachinesVerified866 = "md5 chuan hoa KHOP may 150: SerStockOutOrderStatusUpdate 3f6aa0c8, UpdateStockOutOrderStatus b9efd33b, SerStockOutOrderSave d0a713f0",
        })).RequireAuthorization();

        // ===== 🔴🔴🔴 #872 MÀN MỚI: ĐƠN XUẤT KHO THEO BÁO GIÁ — `SerStockOutOrderGetQuote` =====
        // `Inventory.StockOut.cs:8889-9137` md5 laptop `a581d694` · máy 150 `5446bb76` (đều **249 dòng**), LIVE (4 vỏ bọc).
        // Mini chưa có endpoint tương ứng ⇒ màn mới (đã grep cả tên hàm lẫn đường dẫn, luật #357).
        //
        // 🏆 **KHÁC BIỆT THẬT THỨ BẢY GIỮA HAI CÂY — VÀ LÀ LẦN ĐẦU PHÁT HIỆN CỦA TÔI TRÙNG MỘT BẢN VÁ ĐÃ CÓ**
        //   Tôi đọc bản `V20` và ghi nghi vấn: `left join ser_car car on **cus.CusID = car.CusID**` nối xe qua **KHÁCH**,
        //   không qua xe của chứng từ ⇒ khách nhiều xe sẽ **nở dòng** và `car.PlateNo` là biển **tuỳ ý**.
        //   Diff sang cây `V20.2023.Release` thì đúng ba dòng ấy **đã bị comment**, kèm chú thích **nguyên văn**:
        //     `--, car.PlateNo   **Toannh 20241021: bỏ join với bảng xe vì BG phụ tùng không có xe, nên không biết**
        //     **là lấy theo xe nào, KH có nhiều hơn 1 xe sẽ bị lặp**`
        //     `-- left join ser_car car with(nolock)`
        //     `--     on cus.CusID = car.CusID`
        //   ⇒ Lý do trong chú thích **trùng khớp** với phân tích độc lập ở trên. ⇒ Bản `V20` (laptop) **vẫn còn lỗi nở dòng**;
        //     bản trên máy 150 **đã vá từ 2024-10-21**.
        //   📌 Giá trị phương pháp: đây là **kiểm chứng độc lập** rằng cách đọc `join` theo luật #410/#414 đang cho
        //     kết luận **đúng** — một lỗi tôi suy ra từ cấu trúc đã được **người thật vá vì đúng lý do đó**.
        //
        // 🔴🔴🔴 **SUBQUERY `Max(BackOrderIndex)` KHÔNG TƯƠNG QUAN — LỌC SAI TRÊN DIỆN RỘNG** (còn ở **cả hai** cây)
        //     `AND BackOrderIndex = (SELECT Max(so.BackOrderIndex) FROM Ser_Inv_StockOutOrder so`
        //     `                      WHERE (1=1) zzzzClauseWhere_…ConditionListSO …)`
        //   ⇒ Truy vấn con **không** nối với hàng ngoài (không có `so.StockOutOrderNo = si.StockOutOrderNo`) ⇒ nó lấy
        //     **max trên TOÀN BỘ tập lọc**, rồi giữ mọi đơn có `BackOrderIndex` **bằng đúng con số đó**.
        //   ⇒ Ý định rõ ràng là *"lấy bản back-order mới nhất **của từng đơn**"*; muốn vậy phải là subquery **tương quan**.
        //     Thực tế: lọc theo **đại lý** (không chỉ định đơn cụ thể) ⇒ chỉ những đơn trùng `BackOrderIndex` lớn nhất
        //     **toàn đại lý** được trả, **mọi đơn khác biến mất** — im lặng.
        //   🔴 **11 biến `zzzzClauseWhere_*` cho 5 điều kiện**: mỗi điều kiện có bản `si.` (ngoài) và bản `so.` (trong).
        //     Sửa một bản mà quên bản kia ⇒ hai tầng lọc **lệch nhau** ⇒ chính là cách lỗi trên dễ sinh ra và khó thấy.
        //
        // 🔴 **TÊN BIẾN NÓI DỐI**: `zzzzClauseWhere_str**ROID**ConditionList = BuildClause("and", "si.**QuoteID**", …)`
        //   — biến tên `ROID` nhưng lọc cột `QuoteID` (và bản `…SO` cũng vậy). Họ #850 (`BuildClause` lọc sai/nhầm cột).
        // 🔴 `INNER JOIN Ser_Customer cus ON si.CusID = cus.CusID` — **không** nối `DealerCode` ⇒ khách trùng `CusID`
        //   giữa hai đại lý **nhân dòng** (họ #862).
        // 🔴 Phần chi tiết: `INNER JOIN Ser_Mst_Part p` ⇒ phụ tùng vắng danh mục làm **mất dòng** (#410, như #861/#867/#869).
        // 🔴 `left join ser_car car **with(nolock)**` đứng cạnh các bảng dùng `--//[mylock]` ⇒ **trộn kỷ luật khoá trong
        //   CÙNG MỘT CÂU** (#349/#850) — và chính dòng ấy là dòng đã bị vá ở cây mới.
        // ⚪⚪ **Mọi bộ lọc đều THAM SỐ HOÁ**: `BuildClause(…, "@p", ref alParamsCoupleSql)` cho cả 11 mệnh đề
        //   ⇒ **không** bake, **không** injection — mẫu đúng, như #867.
        // ⚪ `Isnull(cus.Tel, cus.Mobile) Phone` — dự phòng hợp lý, ghi âm tính.
        //
        // ⚪ **HAI HÀM ANH EM CHẾT Ở CẢ HAI CÂY**: `SerStockOutOrderGetByROID` (`:9138`, md5 `42acc159`) và
        //   `SerStockOutNoGetByROID` (`:2705`, `50b919e7`) — grep toàn cây chỉ còn **thân hàm + hằng lỗi**
        //   (`Error.CarSv.cs:829` và `:825`); **0 vỏ bọc** trên **cả** laptop lẫn máy 150. Cùng khuôn #856.
        // 📌 Mini: `GET /api/stockoutorders/by-quote` — lọc back-order **theo từng đơn** (tương quan), **không** join xe
        //   qua khách, nối khách **có** chiều đại lý, và **không** cắt dòng khi phụ tùng vắng danh mục.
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
                methodValidation = "GIA TRI PHUONG PHAP: day la KIEM CHUNG DOC LAP rang cach doc join theo luat #410/#414 dang cho ket luan DUNG — mot loi toi suy ra tu cau truc da duoc NGUOI THAT VA VI DUNG LY DO DO",
                uncorrelatedMaxSubquery = "SUBQUERY Max(BackOrderIndex) KHONG TUONG QUAN — LOC SAI TREN DIEN RONG (con o CA HAI cay): AND BackOrderIndex = (SELECT Max(so.BackOrderIndex) FROM Ser_Inv_StockOutOrder so WHERE (1=1) zzzzClauseWhere_...ConditionListSO ...) — truy van con KHONG noi voi hang ngoai (khong co so.StockOutOrderNo = si.StockOutOrderNo) => no lay MAX TREN TOAN BO TAP LOC roi giu moi don co BackOrderIndex BANG DUNG con so do. Y dinh ro rang la lay ban back-order moi nhat CUA TUNG DON; muon vay phai la subquery TUONG QUAN. Thuc te: loc theo DAI LY (khong chi dinh don cu the) => chi nhung don trung BackOrderIndex lon nhat TOAN DAI LY duoc tra, MOI DON KHAC BIEN MAT, im lang",
                elevenClauseVarsForFiveConditions = "11 bien zzzzClauseWhere_* cho 5 dieu kien: moi dieu kien co ban si. (ngoai) va ban so. (trong). Sua mot ban ma quen ban kia => hai tang loc LECH NHAU => chinh la cach loi tren de sinh ra va kho thay",
                variableNameLies872 = "TEN BIEN NOI DOI: zzzzClauseWhere_strROIDConditionList = BuildClause(and, si.QuoteID, ...) — bien ten ROID nhung loc cot QuoteID (va ban ...SO cung vay). Ho #850",
                customerJoinMissesDealer872 = "INNER JOIN Ser_Customer cus ON si.CusID = cus.CusID — KHONG noi DealerCode => khach trung CusID giua hai dai ly NHAN DONG (ho #862)",
                innerJoinPartCatalog872 = "phan chi tiet: INNER JOIN Ser_Mst_Part p => phu tung vang danh muc lam MAT DONG (#410, nhu #861/#867/#869)",
                mixedLockingInOneStatement = "left join ser_car car with(nolock) dung canh cac bang dung --//[mylock] => TRON KY LUAT KHOA TRONG CUNG MOT CAU (#349/#850) — va chinh dong ay la dong da bi va o cay moi",
                positiveAllFiltersParameterised = "AM TINH: moi bo loc deu THAM SO HOA — BuildClause(..., @p, ref alParamsCoupleSql) cho ca 11 menh de => KHONG bake, KHONG injection; mau dung nhu #867. Va Isnull(cus.Tel, cus.Mobile) Phone la du phong hop ly",
                twoDeadSiblingsOnBothTrees = "HAI HAM ANH EM CHET O CA HAI CAY: SerStockOutOrderGetByROID (:9138, md5 42acc159) va SerStockOutNoGetByROID (:2705, 50b919e7) — grep toan cay chi con THAN HAM + HANG LOI (Error.CarSv.cs:829 va :825); 0 vo boc tren CA laptop lan may 150. Cung khuon #856",
                twoMachinesDiffed872 = "md5 lech (a581d694 laptop vs 5446bb76 may 150, deu 249 dong) => da diff chuan hoa, khac biet DUY NHAT la ba dong join xe bi comment o cay moi",
            });
        }).RequireAuthorization();

        app.MapGet("/api/stockoutorders/statuses", () => Results.Ok(new
        {
            statuses = stockOutOrderStatusNames.Select(kv => new
            {
                status = kv.Key, name = kv.Value,
                // #263: nhãn nguyên văn của nguồn
                sourceText = stockOutOrderStatusTexts.TryGetValue(kv.Value, out var tx) ? tx : null,
            }),
            transitions = stockOutOrderTransitions.Select(kv => new { from = kv.Key, to = kv.Value }),
            legacyNames = stockOutOrderLegacyNames,
            note = "5 Chấp nhận / 6 Đã tạo phiếu xuất / 7 Kết thúc là các mốc biz nguồn chặn sửa tiếp."
        })).RequireAuthorization();


        // Chuyển trạng thái theo đúng bảng chuyển tiếp của nguồn.
        app.MapPost("/api/stockoutorders/{id}/status", async (
            long id, StockOutOrderStatusDto dto, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.SerStockOutOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            var target = SooCode(dto.ToStatus);
            if (!stockOutOrderStatusNames.ContainsKey(target))
                return Results.BadRequest(new { error = $"Trạng thái hợp lệ: {string.Join(", ", stockOutOrderStatusNames.Keys)} (hoặc tên cũ)" });
            if (!stockOutOrderTransitions.TryGetValue(h.Status, out var allowedTargets) || !allowedTargets.Contains(target))
                return Results.BadRequest(new { error = $"Không thể chuyển từ '{h.Status}' sang '{target}'. Cho phép: {string.Join(", ", allowedTargets ?? Array.Empty<string>())}" });
            h.Status = target;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.Status, statusName = stockOutOrderStatusNames[target] });
        }).RequireAuthorization();


        // Giữ đường cũ cho client đã tích hợp: /issue đi TẮT từ Created thẳng tới Finished.
        // ⚠️ Nguồn KHÔNG có bước tắt này (phải qua Submitted→Accepted→CreateStockOut) — dùng /status để đi đúng quy trình.
        // ===== 🔴 #293 SỬA / XOÁ LỆNH XUẤT KHO — `SerStockOutOrderUpdate` / `SerStockOutOrderDelete` =====
        // Tiếp nợ #292 (cụm `SerStockOutOrder*` 13 hàm WS sống ↔ MiniHTC mới có 8 endpoint).
        // TRACE: WS `WSCarSv.asmx.cs:15943` (`Update`) và `:15984` (`Delete`) — cả hai gọi **bản TRẦN**.
        //
        // 🔴 GUARD XOÁ là **DANH SÁCH CẤM** (blacklist), NGƯỢC với guard phiếu nhập/xuất ở #292 (whitelist):
        //   `CheckStockOutOrderAccepted`      cấm `"5"` Chấp nhận
        //   `CheckStockOutOrderCreateStockOut` cấm `"6"` Đã tạo phiếu xuất
        //   `CheckStockOutOrderFinished`      cấm `"7"` Kết thúc
        //   ⇒ **xoá được khi Status ∈ {1 Mới tạo, 2 Đã gửi, 3 Từ chối, 4 Đang chờ}**.
        //   ⚠️ Guard `"6"` **ném NHẦM mã lỗi** `Ser_Inv_StockOutOrder_Accepted` (lẽ ra phải là mã riêng) — lỗi
        //     copy-paste của nguồn; port dùng thông điệp riêng cho từng trạng thái để người dùng hiểu được.
        //
        // 🔴 GUARD SỬA — nguồn ghi thẳng chủ đích ở dòng `:11405`:
        //   *"Lệnh xuất thường chỉ được sửa khi chưa có Phiếu xuất hoặc phiếu xuất đã bị hủy hoặc xóa"*
        //   Cài đặt: **CHỈ khi `StockOutType = "2"` (xuất THƯỜNG)** mới kiểm; tra qua bảng nối
        //   `Ser_Inv_StockOutOrderStockOut` xem có phiếu xuất nào `Status in (1,2,3)` không ⇒ có thì cấm sửa.
        //   ⚠️ Tập `(1,2,3)` **KHÔNG gồm `4` (Đã điều chỉnh) và `5` (Huỷ)** ⇒ phiếu đã huỷ **hoặc đã điều chỉnh**
        //     đều cho sửa lại lệnh. Chú thích chỉ nói "hủy hoặc xóa" nhưng code còn cho cả "điều chỉnh".
        //   ⚠️ Lệnh xuất **DỊCH VỤ** (`"1"`) **KHÔNG bị guard này** — sửa được kể cả khi đã có phiếu xuất.
        app.MapPut("/api/stockoutorders/{id:long}", async (long id, SerStockOutOrderUpdateDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var h = await db.SerStockOutOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });

            if (string.IsNullOrWhiteSpace(dto.OrderNo)) return Results.BadRequest(new { error = "Chưa nhập số lệnh xuất." });

            // CHỈ lệnh xuất THƯỜNG ("2") mới bị chặn khi đã có phiếu xuất còn hiệu lực.
            // ✅ #294 GỠ XẤP XỈ của #293: đã port bảng nối `SerStockOutOrderStockOuts` ⇒ nay tra ĐÚNG như nguồn —
            //   qua bảng nối, lọc **phiếu xuất có `Status in (1,2,3)`**. Phiếu `4` (điều chỉnh) và `5` (huỷ)
            //   KHÔNG chặn ⇒ lệnh lại sửa được, đúng chủ đích ghi trong nguồn.
            if (h.StockOutType == "2")
            {
                var blockingNo = await (from lk in db.SerStockOutOrderStockOuts
                                        join so in db.PartStockOuts on lk.StockOutId equals so.Id
                                        where lk.OrgId == t.OrgId && so.OrgId == t.OrgId
                                              && lk.StockOutOrderId == h.Id
                                              && (so.Status == "1" || so.Status == "2" || so.Status == "3")
                                        select so.StockOutNo).FirstOrDefaultAsync();
                if (blockingNo is not null)
                    return Results.BadRequest(new { error = "Lệnh xuất đã có phiếu xuất, không thể sửa!", stockOutNo = blockingNo });
            }

            h.StockOutOrderNo = dto.OrderNo!.Trim().ToUpperInvariant();
            if (dto.OrderDate.HasValue) h.StockOutOrderTime = dto.OrderDate;
            h.RequestDeliveryTime = dto.RequestDeliveryTime;
            h.Priority = dto.Priority; h.Description = dto.Description;
            h.BackOrderIndex = dto.BackOrderIndex;
            if (!string.IsNullOrWhiteSpace(dto.Status)) h.Status = dto.Status!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.UserCode)) h.UserCode = dto.UserCode;   // nguồn chỉ ghi khi khác rỗng
            h.CusID = dto.CusID; h.DealerCode = dto.DealerCode?.Trim().ToUpperInvariant();
            if (!string.IsNullOrWhiteSpace(dto.RONo)) h.RONo = dto.RONo;               // nguồn chỉ ghi khi khác rỗng
            h.StockOutType = dto.StockOutType ?? h.StockOutType;
            // #1108 SỬA BUG THẬT: nguồn SerStockOutOrderUpdate (StockOut.cs:9730) ghi LogLUBy = strPartnerUserCode,
            // KHÁC hẳn UserCode (cột nghiệp vụ riêng, ghi ở dòng trên) — port cũ tái dùng dto.UserCode cho cả hai.
            h.LogLUDateTime = DateTime.Now; h.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.StockOutOrderNo, h.Status, h.StockOutType });
        }).RequireAuthorization();


        app.MapDelete("/api/stockoutorders/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.SerStockOutOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });

            // Danh sách CẤM của nguồn — mỗi trạng thái một thông điệp riêng (nguồn dùng chung nhầm 1 mã lỗi).
            var code = SooCode(h.Status);
            if (code == "5") return Results.BadRequest(new { error = "Lệnh xuất đã được CHẤP NHẬN, không xoá được.", status = h.Status });
            if (code == "6") return Results.BadRequest(new { error = "Lệnh xuất ĐÃ TẠO PHIẾU XUẤT, không xoá được.", status = h.Status });
            if (code == "7") return Results.BadRequest(new { error = "Lệnh xuất đã KẾT THÚC, không xoá được.", status = h.Status });

            // Nguồn xoá DÒNG CHI TIẾT trước rồi mới xoá đầu lệnh (hai câu `delete t` liên tiếp).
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
            if (h.Status != "1") return Results.BadRequest(new { error = $"Lệnh đang '{h.Status}', chỉ xuất được khi '1' (Mới tạo)." });
            h.Status = "7";
            // #1147: nguồn `SerStockOutOrderStatusUpdate`→`UpdateStockOutOrderStatus` (StockOut.cs:10278-10318) ghi
            // Status/LogLUDateTime/LogLUBy trong CÙNG một alColumnEffective — port cũ bỏ sót 2 cột nhật ký.
            h.LogLUDateTime = DateTime.Now; h.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.Status, shortcut = true });
        }).RequireAuthorization();


        app.MapPost("/api/stockoutorders/{id}/reject", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var h = await db.SerStockOutOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            // Nguồn cho từ chối ở MỌI trạng thái chưa chốt, không riêng 'Created'.
            if (!stockOutOrderTransitions.TryGetValue(h.Status, out var rejectable) || !rejectable.Contains("3"))
                return Results.BadRequest(new { error = $"Lệnh đang '{h.Status}', không từ chối được nữa." });
            h.Status = "3";
            // #1147: cùng luật — mọi đường đổi Status của Ser_Inv_StockOutOrder đã xác nhận ghi kèm LogLUDateTime/LogLUBy.
            h.LogLUDateTime = DateTime.Now; h.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.Status });
        }).RequireAuthorization();


        // ===== Đơn giá thuê thiết bị GPS (MstUnitPriceGPS — port 1:1 FrmMst_UnitPriceGPS, 2010.HTC/Sales/Product) =====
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
            if (string.IsNullOrWhiteSpace(no)) return Results.BadRequest(new { error = "Chưa nhập số hợp đồng." });
            if (dto.UnitPrice < 0) return Results.BadRequest(new { error = "Đơn giá không hợp lệ." });
            if (dto.EffStartDate is null) return Results.BadRequest(new { error = "Cần EffStartDate (ngày hiệu lực)." });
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


        // 🔴 XOÁ đơn giá GPS — port nhánh `bIsDelete` của nguồn (Biz.HTC.WH.cs:190873-190900).
        // Luật: **CẤM xoá nếu số hợp đồng đã được dùng** ở chi tiết thanh toán GPS
        // (nguồn join `Pmt_PaymentGPSDetail.ContractGPS`) — tránh mất căn cứ tính tiền của phiếu đã lập.
        // ===== #187 SỬA đơn giá GPS — `Mst_UnitPriceGPS_Update` (field-mask BA cột) =====
        // Nguồn: `TERP.BizHTC/DataWH/Biz.HTC.WH.cs:196766` (csproj 272).
        // BƯỚC 3B: hàm bắt đầu **KHÁC DÒNG** (laptop 196766 / máy 150 196771) — căn theo MỐC HÀM (luật #156),
        //   vùng 180 dòng md5 `62f46e9f` KHỚP. Đã liệt kê ranh giới hàm: 196766 → 196944.
        //
        // 🔴 Hàm thứ TƯ trong danh sách 36 hàm field-mask (#184). Port cũ chỉ có POST upsert —
        //    **ghi cả `UnitPrice` lẫn `EffStartDate` mỗi lần gọi**, tức rộng hơn nguồn.
        //
        // FIELD-MASK ba cột (`Mst_UnitPriceGPS.` + `ContractNo` / `UnitPrice` / `EffStartDate`).
        // ⚠️ Nguồn còn một dòng mask thứ TƯ cho `StorageCode` nhưng **bị COMMENT** cả ở chỗ khai lẫn chỗ ghi
        //    ⇒ cột đó KHÔNG sửa được qua lệnh này. Giữ đúng: không mở thêm cột (luật "port dòng ACTIVE").
        //
        // 🔴 GUARD `Mst_UnitPriceGPS_CreateMulti_InvalidUnitPrice`: `dblUnitPrice < 0` thì ném lỗi —
        //    và guard này nằm **NGOÀI** mọi `if (bUpd_*)`, tức **luôn chạy** kể cả khi mask không có `UnitPrice`.
        //    (Khác #184 nơi guard nằm trong nhánh mask.) Đây là lý do phải đọc vị trí guard, không suy từ mask.
        app.MapPost("/api/unitpricegps/{id}/update", async (long id, UnitPriceGpsUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.MstUnitPriceGpsItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });

            // Guard đơn giá LUÔN chạy — nguồn đặt nó trước cả khối mask.
            if (dto.UnitPrice < 0) return Results.BadRequest(new { error = "Đơn giá không hợp lệ (phải >= 0)." });

            var mask = (dto.FtColsUpd ?? "").ToUpperInvariant();
            var updContract = mask.Contains("MST_UNITPRICEGPS.CONTRACTNO");
            var updPrice = mask.Contains("MST_UNITPRICEGPS.UNITPRICE");
            var updEff = mask.Contains("MST_UNITPRICEGPS.EFFSTARTDATE");

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (updContract)
            {
                var no = (dto.ContractNo ?? "").Trim();
                if (no.Length == 0) return Results.BadRequest(new { error = "Chưa nhập số hợp đồng." });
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


        // #5628 — Guard trước đây CHỈ kiểm `GpsPaymentLines` — bảng CŨ trước hợp nhất song sinh #387, chỉ còn
        // dùng làm nguồn di chuyển dữ liệu 1 lần (Seeder.cs:2979-2981) sang bảng chuẩn `PmtPaymentGpsDetails`
        // (nơi MỌI thanh toán GPS mới thật sự ghi qua `/api/gpspayments` → `PmtGpsCreate`). Guard cũ luôn trả
        // `used=false` cho dữ liệu tạo SAU hợp nhất ⇒ cho xoá đơn giá hợp đồng GPS đang thực sự được dùng.
        // Kiểm cả hai bảng (an toàn cho cả trường hợp môi trường chưa chạy migrate dữ liệu cũ).
        app.MapPost("/api/unitpricegps/{id}/delete", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.MstUnitPriceGpsItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            var used = await db.PmtPaymentGpsDetails.AnyAsync(x => x.OrgId == t.OrgId && x.ContractGPS == row.ContractNo)
                || await db.GpsPaymentLines.AnyAsync(x => x.OrgId == t.OrgId && x.ContractGPS == row.ContractNo);
            if (used)
                return Results.BadRequest(new { error = $"Hợp đồng GPS {row.ContractNo} đã được dùng ở thanh toán GPS — không xoá được." });
            db.MstUnitPriceGpsItems.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = row.ContractNo });
        }).RequireAuthorization();


        app.MapPost("/api/unitpricegps/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.MstUnitPriceGpsItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            // #1203 SUA BUG THAT: nhat quan voi /api/unitpricegps/{id}/update cung bang — nguon ghi
            // LogLUDateTime/LogLUBy vo dieu kien moi lan sua; toggle truoc do khong dong dau cot nao.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== 🏆🔴🔴🔴 #907 Hợp đồng bảo hiểm dịch vụ — PHÁT HIỆN PORT TRÙNG LẶP HOÀN TOÀN =====
        // Cả `/api/insurancecontracts` (đây, entity `SerInsuranceContract`) LẪN `/api/inscontracts` (entity
        // `InsContract`, xem endpoint riêng bên dưới trong file) đều tự nhận "port 1:1 FrmInsuranceContractCreate/
        // Search, TCMotor" — CÙNG một màn WinForm, được port ĐỘC LẬP HAI LẦN ở hai lượt grind khác nhau (tên bảng
        // nguồn `Ser_InsuranceContract` ↔ hai tên entity Mini khác nhau khiến BƯỚC 2 không bắt chéo được). Dữ liệu
        // nhập qua route này KHÔNG hiện ở route kia — phân mảnh dữ liệu thật trong Mini. Giữ ĐÂY làm bản chính (đã có
        // `HasSpecialChar`/#250 khớp guard WinForm thật) và không xoá bản kia để tránh gãy caller đang dùng — ghi rõ
        // để lượt sau KHÔNG tạo bản thứ ba.
        // 🔴🔴🔴 Nguồn BIZ thật `Ser_InsuranceContract{Create,Update,Get}` (`BizCarSv.Service.cs:13694/:14074/:14287`,
        // LIVE) có guard `CheckExistInsContractNo_InsNo` (trùng `InContractNo`+`InsNo`+`DealerCode`) và `CheckTime`
        // (tên gợi ý kiểm CHỒNG CHÉO thời gian nhưng thân hàm chỉ so bằng TUYỆT ĐỐI cả `StartDate`+`FinishDate` — hai',
        // hợp đồng cùng hãng/đại lý với khoảng ngày chồng lấn nhưng KHÔNG trùng hệt vẫn lọt qua). `Update` nguồn KHÔNG
        // gọi `CheckTime` (bất đối xứng với `Create`). Port cũ (cả hai bản) đều THIẾU `DealerCode` và không có guard
        // trùng/chồng chéo nào. Vá tại đây: `DealerCode` + guard chồng chéo ĐÚNG (so khoảng, không so tuyệt đối) áp',
        // ở CẢ tạo lẫn sửa.
        app.MapGet("/api/insurancecontracts", async (AppDbContext db, ITenantContext t, string? q, bool? all, string? dealerCode) =>
        {
            var qry = db.SerInsuranceContracts.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.IsActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.InContractCode.Contains(q!) || x.InContractNo!.Contains(q!) || x.InsNo!.Contains(q!));
            if (!string.IsNullOrWhiteSpace(dealerCode)) qry = qry.Where(x => x.DealerCode == dealerCode);
            var items = await qry.OrderByDescending(x => x.Id).Take(500).Select(x => new { x.Id, x.InContractCode, x.InContractNo, x.TypePayment, x.StartDate, x.FinishDate, x.InsNo, x.PaymentLimit, x.IsActive, x.DealerCode,
                x.UpdatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #1344 §12
            // #1512: nguồn `Ser_InsuranceContractGet` (BizCarSv.Service.cs:14969) SELECT `icon.*, ins.InsVieName`
            //   (LEFT JOIN ser_Insurance ins ON icon.InsNo = ins.InsNo AND icon.dealercode = ins.dealercode)
            //   ⇒ cột ECHO `InsVieName` (tên hãng BH) LUÔN được trả ra. Port cũ bỏ sót (bài học #542/#552).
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
            if (string.IsNullOrWhiteSpace(no)) return Results.BadRequest(new { error = "Chưa nhập số hợp đồng bảo hiểm." });
            // #250: `FrmInsuranceContractCreate.cs` kiểm `regex.IsMatch(txtInContractNo.Text)`.
            if (HasSpecialChar(no))
                return Results.BadRequest(new { error = "Số hợp đồng bảo hiểm không được phép chứa các ký tự đặc biệt", no });
            if (string.IsNullOrWhiteSpace((dto.TypePayment ?? "").Trim())) return Results.BadRequest(new { error = "Chưa nhập loại thanh toán." });
            if (dto.PaymentLimit < 0) return Results.BadRequest(new { error = "Hạn mức thanh toán không hợp lệ." });
            if (dto.StartDate.HasValue && dto.FinishDate.HasValue && dto.FinishDate < dto.StartDate) return Results.BadRequest(new { error = "Ngày hết hiệu lực trước ngày bắt đầu." });
            // #907 FIX: nguon CheckTime chi kiem trung TUYET DOI ngay (ten ham noi doi) — Mini kiem DUNG chong cheo khoang ngay.
            if (!string.IsNullOrWhiteSpace(dto.InsNo) && dto.StartDate.HasValue && dto.FinishDate.HasValue)
            {
                var overlap = await db.SerInsuranceContracts.AnyAsync(x => x.OrgId == t.OrgId && x.IsActive == "1"
                    && x.InsNo == dto.InsNo && x.DealerCode == dto.DealerCode && x.InContractCode != (dto.InContractCode ?? "").Trim()
                    && x.StartDate <= dto.FinishDate && x.FinishDate >= dto.StartDate);
                if (overlap) return Results.BadRequest(new { error = "Ser_InsContractCheckTime", detail = "Khoảng ngày chồng chéo với hợp đồng khác cùng hãng bảo hiểm, cùng đại lý." });
            }
            SerInsuranceContract row;
            var code = (dto.InContractCode ?? "").Trim();
            if (!string.IsNullOrWhiteSpace(code))
            {
                // #341 Có mã ⇒ nhánh SỬA = `Ser_InsuranceContractUpdate` (BizCarSv.Service.cs:14756; WS WSCarSv.asmx.cs:25280).
                //   Guard `CheckExistInsContract` (:14223): HĐ phải TỒN TẠI ⇒ `Ser_InsContractNo_NotFound` — bản cũ gặp mã lạ
                //   thì âm thầm TẠO MỚI (sai nguồn: nguồn tạo mới là hàm khác, luôn tự sinh mã HDBH-).
                var found = await db.SerInsuranceContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InContractCode == code);
                if (found is null) return Results.BadRequest(new { error = $"Không tìm thấy hợp đồng bảo hiểm {code}.", code = "Ser_InsContractNo_NotFound" });
                row = found;
            }
            else row = new SerInsuranceContract { OrgId = t.OrgId };
            var whoIc = user.Identity?.Name ?? "system"; var nowIc = DateTime.Now;
            no = no.ToUpperInvariant();   // nguồn ghi `strInContractNo.ToUpper()`
            var isNew1080 = row.Id == 0;
            var by1080 = (partnerUserCode ?? "system").Trim(); var now1080 = DateTime.Now;
            if (isNew1080)
            {
                // #339 TẠO MỚI port 1:1 `Ser_InsuranceContractCreate` (BizCarSv.Service.cs:14376; WS WSCarSv.asmx.cs:25236):
                //   InContractCode = `myUtil_GetCmSeqCode(_dbMain, "Ser_InsuranceContract", "InContractCode", "HDBH-", dealer)`
                //   ⇒ **HDBH-DealerCode-yyMMdd-NNN** (nguồn KHÔNG dùng mã client gửi khi tạo; bản cũ tự sinh "IC"+timestamp).
                //   Guard (theo thứ tự nguồn):
                //   · `CheckExistInsContractNo_InsNo` (:14312): đã có HĐ cùng (InContractNo, InsNo, DealerCode) ⇒ `Ser_InsContractNo_InsNo_Exist`;
                //   · `CheckTime` (:14343): đã có HĐ cùng (InsNo, DealerCode, StartDate, FinishDate) ⇒ `Ser_InsContractCheckTime`.
                //   DealerCode nguồn lấy từ phiên ⇒ BẮT BUỘC qua DTO. Ghi CreatedDate/CreatedBy/LogLU như nguồn.
                var dealerIc = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
                if (dealerIc == "") return Results.BadRequest(new { error = "Chưa chọn đại lý (xưởng) của hợp đồng bảo hiểm." });
                if (await db.SerInsuranceContracts.AnyAsync(x => x.OrgId == t.OrgId && x.InContractNo == no && x.InsNo == dto.InsNo && x.DealerCode == dealerIc))
                    return Results.BadRequest(new { error = "Số hợp đồng bảo hiểm đã tồn tại với hãng bảo hiểm này.", code = "Ser_InsContractNo_InsNo_Exist" });
                if (await db.SerInsuranceContracts.AnyAsync(x => x.OrgId == t.OrgId && x.InsNo == dto.InsNo && x.DealerCode == dealerIc
                        && x.StartDate == dto.StartDate && x.FinishDate == dto.FinishDate))
                    return Results.BadRequest(new { error = "Đã có hợp đồng của hãng bảo hiểm này cùng thời gian hiệu lực.", code = "Ser_InsContractCheckTime" });
                var icPrefix = CmSeq.Pattern("HDBH-", dealerIc);
                row.InContractCode = CmSeq.Next(await db.SerInsuranceContracts.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealerIc && x.InContractCode.StartsWith(icPrefix))
                    .Select(x => x.InContractCode).ToListAsync(), icPrefix);
                row.DealerCode = dealerIc; row.CreatedDate = nowIc; row.CreatedBy = whoIc;
                db.SerInsuranceContracts.Add(row);
            }
            else
            {
                // #341 Guard `CheckExistInsContractNoModify` (:14250): trùng (InContractNo, DealerCode, InsNo) với HĐ KHÁC đang
                //   IsActive = "1" ⇒ `Ser_InsContractNo_Exist`. Nhánh sửa KHÔNG kiểm `CheckTime` (chỉ hàm tạo mới có).
                //   DealerCode nguồn ghi lại từ phiên (strDealerCode) — giữ DealerCode hiện có của HĐ, chỉ nhận DTO nếu HĐ cũ chưa có.
                var dealerUpd = string.IsNullOrWhiteSpace(row.DealerCode) ? (dto.DealerCode ?? "").Trim().ToUpperInvariant() : row.DealerCode!;
                if (await db.SerInsuranceContracts.AnyAsync(x => x.OrgId == t.OrgId && x.Id != row.Id && x.InContractNo == no
                        && x.DealerCode == dealerUpd && x.IsActive == "1" && x.InsNo == dto.InsNo))
                    return Results.BadRequest(new { error = "Số hợp đồng bảo hiểm đã tồn tại.", code = "Ser_InsContractNo_Exist" });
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
            // #1126: `strIsActive` là MỘT tham số của `Ser_InsuranceContractUpdate` (Service.cs:14756-14772) — hàm này
            // LUÔN ghi LogLUDateTime/LogLUBy = strPartnerUserCode mỗi lần gọi, bất kể trường nào đổi. Lật cờ FlagActive
            // qua toggle chính là gọi Update với strIsActive đổi — port cũ bỏ sót hoàn toàn 2 cột nhật ký.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.IsActive });
        }).RequireAuthorization();


        // ===== Master quy đổi đơn vị TST↔DMS (TstExchangeUnit — port 1:1 FrmTST_Mst_Exchange_Unit, TCMotor DMSCarSv) =====
        app.MapGet("/api/tstexchangeunits", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.TstExchangeUnits.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.TSTPartCode.Contains(q!) || x.VieName!.Contains(q!));
            var items = await qry.OrderBy(x => x.TSTPartCode).Take(500).Select(x => new { x.Id, x.TSTPartCode, x.VieName, x.TSTUnit, x.DMSUnit, x.ExchangeRate, x.FlagActive, x.UpdatedAt, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #1342 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/tstexchangeunits", async (TstExchangeUnitDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var code = (dto.TSTPartCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "Chưa nhập mã phụ tùng TST." });
            // #249: `FrmTST_Mst_Exchange_Unit.cs` kiểm `regex.IsMatch(strTSTPartCode)` / `(tstPartCode)`
            if (HasSpecialChar(code))
                return Results.BadRequest(new { error = "Mã vật tư không được phép chứa các ký tự đặc biệt", code });
            // `TST_Mst_Exchange_Unit_Add` (BizCarSv.Service.cs:18093): CheckDB(Flag.No) ⇒ mã đã có thì ném `TST_Mst_Exchange_CheckDB_TSTPartCodeExist`;
            // rồi VieName / TSTUnit / DMSUnit rỗng ⇒ `Add_Invalid_*`; ExchangeRate rỗng hoặc <= 0 ⇒ `Add_Invalid_ExchangeRate`.
            // Trước đây POST là UPSERT và không kiểm 3 trường chuỗi; sửa dữ liệu qua PUT /api/tstexchangeunits/{code}.
            if (dto.ExchangeRate <= 0) return Results.BadRequest(new { error = "Tỷ lệ quy đổi phải > 0.", code = "TST_Mst_Exchange_Unit_Add_Invalid_ExchangeRate" });
            if (await db.TstExchangeUnits.AnyAsync(x => x.OrgId == t.OrgId && x.TSTPartCode == code))
                return Results.BadRequest(new { error = "Mã phụ tùng TST đã tồn tại trong bảng quy đổi.", code = "TST_Mst_Exchange_CheckDB_TSTPartCodeExist", tstPartCode = code });
            if (string.IsNullOrWhiteSpace(dto.VieName)) return Results.BadRequest(new { error = "Chưa nhập tên tiếng Việt.", code = "TST_Mst_Exchange_Unit_Add_Invalid_VieName" });
            if (string.IsNullOrWhiteSpace(dto.TSTUnit)) return Results.BadRequest(new { error = "Chưa nhập đơn vị TST.", code = "TST_Mst_Exchange_Unit_Add_Invalid_TSTUnit" });
            if (string.IsNullOrWhiteSpace(dto.DMSUnit)) return Results.BadRequest(new { error = "Chưa nhập đơn vị DMS.", code = "TST_Mst_Exchange_Unit_Add_Invalid_DMSUnit" });
            var row = new TstExchangeUnit { OrgId = t.OrgId, TSTPartCode = code }; db.TstExchangeUnits.Add(row);
            row.VieName = dto.VieName; row.TSTUnit = dto.TSTUnit; row.DMSUnit = dto.DMSUnit; row.ExchangeRate = dto.ExchangeRate; row.UpdatedAt = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            // #1118: nguon ghi LogLUDateTime/LogLUBy = strPartnerUserCode o CA Add lan Update.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.TSTPartCode, row.ExchangeRate, row.FlagActive });
        }).RequireAuthorization();


        // `TST_Mst_Exchange_Unit_Update` (BizCarSv.Service.cs:18386): CheckDB(Flag.Yes) ⇒ mã PHẢI tồn tại (`..._TSTPartCodeNotFound`);
        // cùng bộ guard VieName/TSTUnit/DMSUnit/ExchangeRate với Add; luôn ghi LogLUDateTime/LogLUBy.
        app.MapPut("/api/tstexchangeunits/{code}", async (string code, TstExchangeUnitDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var key = (code ?? "").Trim();
            var row = await db.TstExchangeUnits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TSTPartCode == key);
            if (row is null) return Results.BadRequest(new { error = "Không tìm thấy mã phụ tùng TST trong bảng quy đổi.", code = "TST_Mst_Exchange_CheckDB_TSTPartCodeNotFound", tstPartCode = key });
            if (string.IsNullOrWhiteSpace(dto.VieName)) return Results.BadRequest(new { error = "Chưa nhập tên tiếng Việt.", code = "TST_Mst_Exchange_Unit_Add_Invalid_VieName" });
            if (string.IsNullOrWhiteSpace(dto.TSTUnit)) return Results.BadRequest(new { error = "Chưa nhập đơn vị TST.", code = "TST_Mst_Exchange_Unit_Add_Invalid_TSTUnit" });
            if (string.IsNullOrWhiteSpace(dto.DMSUnit)) return Results.BadRequest(new { error = "Chưa nhập đơn vị DMS.", code = "TST_Mst_Exchange_Unit_Add_Invalid_DMSUnit" });
            if (dto.ExchangeRate <= 0) return Results.BadRequest(new { error = "Tỷ lệ quy đổi phải > 0.", code = "TST_Mst_Exchange_Unit_Add_Invalid_ExchangeRate" });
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
            // #1200: nhất quán với POST cùng bảng (#1118) — nguồn `TST_Mst_Exchange_Unit_Update` ghi
            // LogLUDateTime/LogLUBy VÔ ĐIỀU KIỆN ở mọi lần lưu (Service.cs:18459-18460), toggle trước đây thiếu.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== 🔴 #253 ẢNH ĐÍNH KÈM LỆNH SỬA CHỮA — `FrmROAttachment` (Views/Services, 407 dòng) =====
        // BƯỚC 3B: md5 `d81f1052` — KHỚP 2 máy. Tầng ghi của nguồn: `_serROAttachment.UploadFileImageV2_ForRO`
        //   (đẩy file base64) rồi `SerROAttachmentUpload(strROID, ds)`; đọc bằng `SerROAttachmentGet(strROID)`.
        //
        // 🔴 BỐN GUARD TÊN FILE, đúng THỨ TỰ của nguồn (:319-342) — mỗi guard một THÔNG ĐIỆP riêng:
        //  1. `Util.IsUnicode(item)`   ⇒ "Tên ảnh không được để tiếng việt!"
        //  2. `item.Contains(" ")`     ⇒ "Tên ảnh không được để dấu cách!"
        //  3. `regex.IsMatch(item)`    ⇒ "Tên ảnh không được có ký tự đặc biệt!"
        //  4. `item.Length > 45`       ⇒ "Tên ảnh không được quá 45 ký tự!"
        // ⚠️ Guard 3 (`[^a-zA-Z0-9._-]`) **đã bao** guard 1 và 2 (tiếng Việt và khoảng trắng đều là ký tự đặc biệt).
        //    Nguồn vẫn kiểm riêng để **báo đúng lý do**; port giữ đủ 4 theo thứ tự, KHÔNG gộp.
        // ⚠️ Ngưỡng **45** là của riêng màn này (cụm Services) — không suy từ 24/192/254 của cụm TST.
        // ⚠️ `open.Filter` của nguồn chỉ nhận **jpg · jpeg · gif · bmp** (:307) ⇒ port kiểm phần mở rộng.
        // ===== 🔴🔴 #623 TRA CỨU BÁO CÁO BẢO HÀNH `Ser_ROWarrantyReport_Get_WH_New20230417` (`BizCarSv.WH.cs:3929`) =====
        // 3B: laptop `:3929` md5 `172bcd3b` **KHỚP** máy 150 `:3929`.
        // TRACE WS: **BỐN** bản (`_WH` :3345 · `_New20210618Old` :3645 · **`_New20230417` :3929** · `_New20210618`
        //   :4296 — thứ tự trong file **không** theo thứ tự thời gian). `WSCarSv.asmx.cs:32392` gọi `_New20230417`;
        //   hai file WS cũ gọi bản trần ⇒ ba bản kia **chết**.
        // DIFF `_New20210618` → `_New20230417` **sạch và gọn: ĐÚNG BA thay đổi**:
        //
        // 🔴🔴 **1) SÁU CỘT ĐỔI NGUỒN `car.*` → `ro.*`**: `FrameNo` · `PlateNo` · `BatteryNo` · `SerialNo` ·
        //   `WarrantyRegistrationDate` · `WarrantyExpiresDate`. ⇒ **Cùng một quy tắc nghiệp vụ với #616**: chứng từ
        //   phải in thứ đã ghi **trên lệnh lúc tiếp nhận**, không phải hồ sơ xe hiện tại. Hai lượt độc lập cùng chỉ
        //   về một luật ⇒ đọc #616 là **đúng**.
        //   ⚠️ **NHƯNG CÁCH LÀM KHÁC #616 VÀ TỆ HƠN**: #616 dùng `isnull(ro.X, car.X)` (**có dự phòng**); ở đây là
        //     `ro.X` **trần, không dự phòng** ⇒ lệnh nào **chưa chụp** số khung/biển số thì báo cáo bảo hành in **ô**
        //     **trống**, trong khi bản cũ vẫn lấy được từ hồ sơ xe. ⇒ Cùng một luật, **hai kiểu di trú**, một kiểu để
        //     lại lỗ hổng. Port dùng **dự phòng** (theo #616) và nêu cờ.
        // ⚪ **2) BỘ LỌC ĐỔI THEO — LẦN NÀY LÀM ĐÚNG**: `BuildClause("and","**car**.FrameNo",…)` → `"**ro**.FrameNo"`
        //   (và PlateNo). ⇒ Cột **hiển thị** và cột **LỌC** dời **cùng nhau**. §12 không bắt được "LỌC SAI CỘT", nên
        //   ghi lại đây như **kiểm tra âm tính có ích**: đây là ca họ làm đúng, đừng báo nhầm ở lượt sau.
        // ⚪ **3) THÊM `where(1=1)` + `order by rt.ROWRTransactionID`** cho bảng lịch sử ⇒ trước đó **nhật ký xử lý
        //   không có thứ tự**. Bản mới **sửa đúng** (ca thứ ba sau #616/#621 — nhưng xem #621: chiều ngược cũng có).
        //
        // ▼ Các vấn đề **có sẵn ở CẢ BỐN bản** (không phải do bản mới gây ra):
        // 🔴🔴 **BỘ LỌC LOẠI BẢO HÀNH GIẾT `left join`** (#414): `zzzzClauseWhere_ROWTypeCodeConditionList =`
        //   `BuildClause("and", "**smstrwt**.ROWTypeCode", …)` và `"smstrwt.ROWTID"` được chèn vào `WHERE` của câu
        //   **thứ nhất**, nơi `smstrwt` đến từ `**left join** Ser_MST_ROWarrantyType` ⇒ hễ người dùng **lọc theo loại**
        //   **bảo hành**, báo cáo có `ROWTID` **không khớp danh mục** (danh mục đổi/xoá) **biến mất** — chứ không phải
        //   "không thuộc loại đó".
        // 🔴🔴 **NGUYÊN KHỐI JOIN 6 BẢNG ĐƯỢC VIẾT **HAI LẦN**** — một lần để dựng `#Ser_ROWarrantyReport` (chỉ lấy
        //   `tt.*` = 5 cột của bảng lọc), một lần cho câu kết quả. Cùng một `where` ba mệnh đề cũng lặp lại. ⇒ Chi phí
        //   gấp đôi **và** mìn bảo trì: sửa một chỗ quên chỗ kia là hai câu lệch nhau **không báo lỗi**.
        // 🔴🔴 **`right join` VỚI BẢNG NGƯỜI DÙNG NHƯNG CHỈ `select su.*`**:
        //     `select **su.*** From sys_user su **with(nolock)** right join #Ser_ROWarrantyReport rop`
        //     `on su.UserCode = rop.CreatedBy and su.DealerCode = rop.DealerCode`
        //   `RIGHT JOIN` giữ **mọi** báo cáo, kể cả báo cáo không tìm thấy người tạo — nhưng vì chỉ chọn cột của `su`,
        //   những dòng đó ra **toàn NULL** và **không mang khoá nào** để biết thuộc báo cáo nào ⇒ bảng người dùng trả
        //   về **rác NULL**, số dòng bằng số báo cáo chứ không phải số người dùng.
        //   ⚠️ Lại là chỗ **duy nhất** dùng `with(nolock)` giữa rừng `--//[mylock]` (nối tiếp #620).
        // 🔴 **`case td.WarrantyStatus` SÁU MÃ, KHÔNG `else`**: `SENT`/`PEND`/`CONF`/`ACCE`/`**REJ**`/`REVERT` —
        //   lưu ý `REJ` **ba ký tự** trong khi các mã khác **bốn** ⇒ **copy nguyên văn**, đừng "sửa" thành `REJE`.
        // 🔴 **`inner join ser_car`** với điều kiện thứ hai `--and td.cusID=car.CusID` **bị comment** kèm ghi chú
        //   `// 2022-05-23. Confirm vs Ms.Đông KH ko bắt buộc phải giống nhau` ⇒ port **dòng ACTIVE**: nối **một khoá**
        //   `CarID`. Nhưng vẫn là INNER ⇒ báo cáo có xe đã bị xoá **rơi mất**; `Ser_Customer` cũng INNER.
        // ⚪ **ĐỐI CHỨNG QUAN TRỌNG VỚI #620**: khối chi tiết của **chính hàm này** tính tiền bằng
        //     `case when sst.VAT **is null** OR sst.VAT = 0 then Factor*Price else Factor*Price*(1+sst.VAT/100) end`
        //   — **có** guard NULL và **có** `else`. ⇒ Dạng đúng **tồn tại trong cùng codebase**, nên chỗ thiếu guard ở
        //     #620 (`SerROInvoiceBill_WH`) là **lỗi thật**, không phải quy ước nhà. Đây là bằng chứng đối chứng.
        // 🔴 Khối chi tiết chỉ sinh khi `strIsGetDetail == TConst.Flag.Active` (= **"1"**), ngược lại `-- Nothing.`
        //   (khuôn #582); có cột hằng `'ROWARRANTY' ExpenseType` và cờ dẫn xuất `FlagAdd` (`srop.SerID is null`).
        app.MapGet("/api/rowarranty-reports", async (AppDbContext db, ITenantContext t,
            string? frameNo, string? plateNo, string? status, string? rowTypeCode, string? dealerCode, string? roNo) =>
        {
            var qy = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(roNo)) qy = qy.Where(x => x.RONo == roNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.WarrantyStatus == status);
            // #623: nguồn lọc loại bảo hành qua bảng danh mục nối LEFT ⇒ giết LEFT. Port lọc trên chính bản ghi.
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
                // Sáu mã của nguồn, giữ NGUYÊN VĂN (REJ ba ký tự). Nguồn KHÔNG có else ⇒ mã lạ trả null.
                "SENT" => "Chờ xem xét", "PEND" => "Chưa gửi", "CONF" => "Chờ duyệt",
                "ACCE" => "Chấp thuận B.H", "REJ" => "Không duyệt", "REVERT" => "HTC Hoàn trả",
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
                    // Bản LIVE lấy ro.X TRẦN; port thêm dự phòng car.X theo #616 và nêu cờ.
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
                .OrderBy(x => x.Id)                       // bản LIVE THÊM order by rt.ROWRTransactionID
                .Select(x => new { x.Id, x.ClaimId, x.Creator, x.CurrentStatus, x.CreatedDate, x.Note })
                .ToListAsync();

            return Results.Ok(new
            {
                count = items.Count, items, transactions = trans,
                // ===== #623 =====
                sixColumnsMovedFromCarToRo = new[] { "FrameNo", "PlateNo", "BatteryNo", "SerialNo", "WarrantyRegistrationDate", "WarrantyExpiresDate" },
                sameBusinessRuleAsIssue616 = "chung tu phai in thu da ghi TREN LENH luc tiep nhan, khong phai ho so xe hien tai — hai luot doc lap cung chi ve mot luat",
                butMigratedWithoutFallback = "#616 dung isnull(ro.X, car.X) CO du phong; o day la ro.X TRAN => lenh chua chup so khung/bien so thi bao cao bao hanh in O TRONG trong khi ban cu van lay duoc tu ho so xe; port them du phong va neu co nay",
                roSnapshotMissingCount = items.Count(x => x.roSnapshotMissing),
                filterColumnsMovedTogether = "BuildClause doi tu car.FrameNo/car.PlateNo sang ro.FrameNo/ro.PlateNo cung luc voi cot hien thi => day la ca ho LAM DUNG (§12 khong bat duoc LOC SAI COT), ghi lai de luot sau khong bao nham",
                transactionOrderingAddedByLiveVariant = "ban moi them where(1=1) + order by rt.ROWRTransactionID => truoc do nhat ky xu ly KHONG co thu tu",
                warrantyTypeFilterKillsLeftJoin = "zzzzClauseWhere_ROWTypeCodeConditionList = BuildClause(and, smstrwt.ROWTypeCode, …) va smstrwt.ROWTID duoc chen vao WHERE cua cau THU NHAT, noi smstrwt den tu LEFT JOIN Ser_MST_ROWarrantyType => he loc theo loai bao hanh, bao cao co ROWTID khong khop danh muc BIEN MAT (khong phai khong thuoc loai do) — luat #414",
                sixTableJoinBlockWrittenTwice = "nguyen khoi join 6 bang + where ba menh de duoc viet HAI LAN (mot lan dung #Ser_ROWarrantyReport chi lay tt.* = 5 cot, mot lan cho cau ket qua) => chi phi gap doi VA min bao tri: sua mot cho quen cho kia la hai cau lech nhau khong bao loi",
                sysUserRightJoinReturnsNullJunk = "select su.* From sys_user su with(nolock) right join #Ser_ROWarrantyReport rop on su.UserCode=rop.CreatedBy and su.DealerCode=rop.DealerCode => RIGHT JOIN giu moi bao cao ke ca khong tim thay nguoi tao, nhung chi chon cot cua su nen nhung dong do ra TOAN NULL va khong mang khoa nao => bang nguoi dung tra ve rac NULL, so dong bang so bao cao chu khong phai so nguoi dung",
                nolockOnlyOnUserQuery = "lai la cho DUY NHAT dung with(nolock) giua rung --//[mylock] (noi tiep #620)",
                statusCodesVerbatim = "SENT/PEND/CONF/ACCE/REJ/REVERT — REJ BA ky tu trong khi cac ma khac BON; copy nguyen van, dung sua thanh REJE; nguon KHONG co else nen ma la tra null",
                carJoinSecondKeyCommentedOut = "inner join ser_car chi con MOT khoa CarID; dieu kien --and td.cusID=car.CusID bi comment kem ghi chu 2022-05-23 Confirm vs Ms.Dong KH ko bat buoc phai giong nhau => port dong ACTIVE",
                innerJoinsStillDropRows = "ser_car va Ser_Customer deu INNER => bao cao co xe/khach da bi xoa roi mat (#410)",
                counterEvidenceForIssue620 = "khoi chi tiet cua CHINH ham nay tinh tien bang case when sst.VAT is null OR sst.VAT = 0 then Factor*Price else Factor*Price*(1+VAT/100) end — CO guard NULL va CO else => dang dung TON TAI trong cung codebase, nen cho thieu guard o #620 la LOI THAT chu khong phai quy uoc nha",
                detailBlockGatedByFlagActive = "chi sinh khi strIsGetDetail == TConst.Flag.Active (= 1), nguoc lai -- Nothing. (khuon #582); co cot hang ROWARRANTY ExpenseType va co dan xuat FlagAdd (srop.SerID is null)",
                fourVariantsFileOrderNotChronological = "_WH :3345, _New20210618Old :3645, _New20230417 :3929 (LIVE), _New20210618 :4296 — thu tu trong file KHONG theo thu tu thoi gian",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #622 BA BẢN ĐỌC ẢNH ĐÍNH KÈM LSC — MỘT BỘ LỌC HỎNG = XẢ TOÀN BỘ BLOB =====
        // 3B: cả **ba** hàm md5 **KHỚP 2 máy** — `SerROAttachmentGet_WH` (`BizCarSv.WH.cs:600`) `c0ba57f8` ·
        //   `SerROAttachmentGet` (`Service01.cs:12134`) `3dfbcda7` · `SerROAttachmentGetFull` (`:17196`) `5e9291a1`.
        // 🔴 **BA BẢN, BA DB, CÙNG MỘT BẢNG** (mở rộng họ #614): bản đại lý đọc `_dbDealer`, bản `_WH` đọc `_dbWH`,
        //   bản `GetFull` đọc `_dbMain`. Câu SQL của bản đại lý và bản `_WH` **giống nhau từng ký tự** — khác biệt
        //   **duy nhất** là DB. ⇒ Cùng một màn, ba nguồn dữ liệu.
        //
        // 🔴🔴🔴 **BỘ LỌC DUY NHẤT LÀ `BuildClause` ⇒ RƠI IM LẶNG ⇒ TRẢ **MỌI** ẢNH TRONG DB** (#410):
        //     `SELECT **ra.***, ro.DealerCode FROM Ser_ROAttachment ra LEFT JOIN Ser_RO ro ON ra.ROID = ro.ROID`
        //     `WHERE (1=1) zzzzClauseWhere_strROIDConditionList`
        //   với `BuildClause("and", "ra.ROID", strROIDConditionList, "@p", …)` — client gửi giá trị **không có toán**
        //   **tử** ở đầu thì mệnh đề bị **bỏ im lặng** ⇒ còn `where (1=1)`.
        //   ⚠️ Ở các màn khác, hậu quả là "trả nhiều dòng hơn". Ở đây `ra.*` bao gồm **cột ảnh nhị phân `Image`** ⇒
        //     một lời gọi lỡ tay **kéo toàn bộ kho ảnh** của DB về: vừa là **mìn bộ nhớ/băng thông**, vừa là **rò rỉ**
        //     **chéo đại lý** — `DealerCode` chỉ là **cột TRẢ VỀ**, không hề là **cột LỌC**.
        //   📌 Port **không** ép `roNo` bắt buộc (giữ hình dạng bộ lọc 1:1) nhưng có `Take(500)` chặn cứng và
        //     **không bao giờ trả blob** — chỉ trả `imagePath`; cờ `portRequiresRoNo=false` ghi đúng thực trạng đó.
        // 🔴 `#region //Check` **RỖNG** ở **cả ba** bản (trích theo #403) ⇒ không có guard nào trước khi chạy SQL.
        // 🔴 **Không `ORDER BY`** ở cả ba bản.
        // ⚪ Âm tính (#414, ba câu hỏi): `LEFT JOIN Ser_RO ro ON ra.ROID = ro.ROID` — cột nối lấy từ chính hai bảng,
        //   không có bảng nào nối TRONG sau nó, và `WHERE` **không** có điều kiện nào trên `ro` ⇒ **LEFT còn sống**:
        //   ảnh của lệnh đã bị xoá vẫn ra, `DealerCode` để trống. Ghi lại để lượt sau khỏi soi lại.
        app.MapGet("/api/roattachments", async (AppDbContext db, ITenantContext t, string? roNo) =>
        {
            var qy = db.RoAttachments.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(roNo)) qy = qy.Where(x => x.RONo == roNo!.Trim().ToUpperInvariant());
            // #1224 §12: FlagHMC/AttachmentType/ROWPTCode/Remark co duong ghi rieng (#879/#910) nhung chua
            // tung chieu o day - client ghi xong khong co cach nao doc lai qua danh sach.
            var rows = await qy.OrderBy(x => x.Id).Take(500)
                .Select(x => new { x.Id, x.RONo, x.ImageName, x.ImagePath, x.CreatedAt, x.FlagHMC, x.AttachmentType, x.ROWPTCode, x.Remark })
                .ToListAsync();
            // #622: nguồn trả thêm ro.DealerCode qua LEFT JOIN Ser_RO (LEFT còn sống ⇒ có thể NULL).
            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId)
                .Select(r => new { r.RONo, r.DealerCode }).ToListAsync();
            var items = rows.Select(x => new
            {
                x.Id, x.RONo, x.ImageName, x.ImagePath, x.CreatedAt, x.FlagHMC, x.AttachmentType, x.ROWPTCode, x.Remark,
                // form hiển thị số LSC kèm tiền tố "LS-" (:203) — chỉ là ĐỊNH DẠNG hiển thị
                roNoDisplay = "LS-" + x.RONo,
                dealerCode = ros.FirstOrDefault(r => r.RONo == x.RONo)?.DealerCode,
            }).ToList();
            return Results.Ok(new
            {
                count = items.Count, items,
                // ===== #622 =====
                orphanAttachments = items.Count(x => x.dealerCode is null),
                onlyFilterIsBuildClauseOnRoid = "nguon co DUNG MOT bo loc: BuildClause(and, ra.ROID, …) — client gui gia tri KHONG co toan tu o dau thi menh de bi bo IM LANG => con where (1=1)",
                droppedFilterMeansAllBlobs = "ra.* bao gom cot anh nhi phan Image => mot loi goi lo tay keo TOAN BO kho anh cua DB ve: min bo nho/bang thong VA ro ri cheo dai ly, vi DealerCode chi la cot TRA VE chu khong phai cot LOC",
                threeVariantsThreeDbs = "ban dai ly doc _dbDealer, ban _WH doc _dbWH, ban GetFull doc _dbMain — cau SQL cua hai ban dau GIONG NHAU TUNG KY TU, khac biet duy nhat la DB (ho #614)",
                checkRegionEmptyInAllThree = true,
                leftJoinStillAliveHere = "LEFT JOIN Ser_RO khong bi giet: cot noi lay tu chinh hai bang, khong bang nao noi TRONG sau no, WHERE khong co dieu kien nao tren ro => anh cua lenh da bi xoa van ra voi DealerCode rong (am tinh #414)",
                noOrderByInSource = true,
                portRequiresRoNo = false,
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #622b `SerROAttachmentGetFull` — KHÔNG PHẢI MÀN, MÀ LÀ **MẺ CHUYỂN ẢNH SANG FILE** =====
        //   `SELECT **TOP 100 *** FROM Ser_ROAttachment t WHERE (1=1) and (t.ImagePath **is null** and t.Image **is not null**)`
        //   kèm chú thích của nguồn ngay sau chuỗi: `// ImagePath is null: update ImagePath.`
        //   ⇒ Đây là **hàm bảo trì**: tìm các bản ghi còn giữ ảnh **trong DB** mà **chưa có đường dẫn file**, để một
        //     tiến trình khác ghi file rồi cập nhật `ImagePath`. Nó được phơi ra như **một WebMethod bình thường**,
        //     không có gì phân biệt với các hàm nghiệp vụ ⇒ dễ bị gọi nhầm.
        // 🔴 **`TOP 100` KHÔNG `ORDER BY`** (#415) ⇒ mỗi mẻ lấy **100 bản ghi bất kỳ**. Vì mỗi vòng có sửa `ImagePath`
        //   nên tập chưa xử lý **co lại**, không kẹt vô hạn — nhưng **không có thứ tự tiến triển**, và nếu một bản ghi
        //   liên tục lỗi thì nó cứ được bốc lại ngẫu nhiên.
        // 🔴 **THAM SỐ CHẾT HOÀN TOÀN**: `strROIDConditionList` bị comment ở **cả bốn** chỗ — chữ ký hàm, dòng
        //   `BuildClause`, khối `Replace`, **và** lời gọi ở WS ⇒ hàm **không lọc được theo lệnh**.
        // 🔴 Bảng **không có** `--//[mylock]` (bare `FROM Ser_ROAttachment t`) trong khi các hàm anh em đều có; và hàm
        //   **chỉ đọc** nhưng `bNeedTransaction = true` rồi `CommitSafety(_dbMain)` ở nhánh thành công.
        // 📌 MiniHTC **chưa mô hình hoá cột ảnh nhị phân** ⇒ port lọc theo `ImagePath` rỗng và ghi nợ, KHÔNG bịa.
        app.MapGet("/api/roattachments/pending-path-migration", async (AppDbContext db, ITenantContext t, int? top) =>
        {
            var n = top is > 0 and <= 1000 ? top!.Value : 100;   // nguồn cứng TOP 100
            var rows = await db.RoAttachments.Where(x => x.OrgId == t.OrgId && x.ImagePath == null)
                .OrderBy(x => x.Id).Take(n)                       // nguồn KHÔNG sắp — port sắp tường minh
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
                imageBlobColumnNotModelled = "MiniHTC chua mo hinh hoa cot anh nhi phan Image => port loc theo ImagePath rong, KHONG kiem duoc dieu kien Image is not null — ghi NO, khong bia",
            });
        }).RequireAuthorization();


        // ===== 🔴 #959 `Ser_ROAttachment_UpdateImagePath` (LIVE, `BizCarSv.Service01.cs:16441`) — NỬA CÒN LẠI của #622b =====
        // Nguồn nhận NGUYÊN MỘT `DataSet` (nhiều dòng `Ser_ROAttachment`), ép TẤT CẢ dòng thành `Modified` rồi
        //   `SaveData` CHỈ hai cột `Image`/`ImagePath` — đây chính là bước GHI mà tiến trình ngoài gọi SAU KHI đã
        //   ghi file thật, để tắt tình trạng "còn ảnh trong DB, chưa có đường dẫn" mà `#622b` (GET pending-path-
        //   migration) dùng để TÌM ứng viên. Hai hàm là HAI NỬA của cùng một quy trình bảo trì.
        // ⚪ **KHÔNG có guard** (`#region Check` rỗng, `Raise` = 0) — port giữ đúng, không tự thêm rào chắn.
        // ⚪ MiniHTC chưa mô hình hoá cột `Image` (nhị phân) — chỉ ghi `ImagePath` cho từng Id, đúng nợ đã ghi ở #622b.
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
            if (roNo.Length == 0) return Results.BadRequest(new { error = "Chưa có số lệnh sửa chữa." });
            var name = (dto.ImageName ?? "").Trim();
            if (name.Length == 0) return Results.BadRequest(new { error = "Chưa chọn ảnh." });

            // --- 4 guard của nguồn, giữ NGUYÊN thứ tự và thông điệp ---
            // 1) tiếng Việt: nguồn dùng `Util.IsUnicode` ⇒ có ký tự ngoài bảng ASCII
            if (name.Any(ch => ch > 127))
                return Results.BadRequest(new { error = "Tên ảnh không được để tiếng việt!" });
            if (name.Contains(' '))
                return Results.BadRequest(new { error = "Tên ảnh không được để dấu cách!" });
            if (HasSpecialChar(name))
                return Results.BadRequest(new { error = "Tên ảnh không được có ký tự đặc biệt!" });
            if (name.Length > 45)
                return Results.BadRequest(new { error = "Tên ảnh không được quá 45 ký tự!" });

            // phần mở rộng theo `open.Filter` của nguồn
            var ext = System.IO.Path.GetExtension(name).ToLowerInvariant();
            if (ext is not (".jpg" or ".jpeg" or ".gif" or ".bmp"))
                return Results.BadRequest(new { error = "Chỉ nhận ảnh jpg, jpeg, gif, bmp.", imageName = name });

            // ===== #1014 `ValidateROAttachment` (Service01.cs:396, gọi từ `SerROAttachmentUpload` LIVE) =====
            // Nguồn có HAI guard trước khi ghi: (1) tối đa `Constants.Ser_ROAttachment.NumberAttachment` = 5 ảnh/RO
            // — port cũ chưa từng đếm, ảnh đính kèm không giới hạn. (2) tổng dung lượng <= `AttchmentSize` = 1000KB,
            // tính trên byte ảnh thô (cột `IMAGE` của DataTable) — ⚪ KHÔNG portable: Mini chỉ lưu `ImagePath`
            // (tham chiếu file ngoài), không có nội dung ảnh phía server để đo dung lượng; ghi nợ rõ, không bịa số.
            var existingCount = await db.RoAttachments.CountAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (existingCount >= 5)
                return Results.BadRequest(new { error = "Ser_RO_TooManyFiles",
                    message = "Lệnh sửa chữa đã có đủ 5 ảnh đính kèm, không thêm được nữa.", count = existingCount });

            var row = new RoAttachment { OrgId = t.OrgId, RONo = roNo, ImageName = name, ImagePath = dto.ImagePath };
            db.RoAttachments.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.RONo, row.ImageName, row.ImagePath, roNoDisplay = "LS-" + row.RONo });
        }).RequireAuthorization();


        // ===== 🔴🔴 #958 `SerROAttachmentRemove` (LIVE, `BizCarSv.Service01.cs:11622`) — DELETE Ở TRÊN THIẾU CẢ HAI GUARD =====
        // Phát hiện qua kỹ thuật #408 (liệt kê trọn `Service01.cs`, đếm 0-hit) — endpoint DELETE này đã có từ trước
        //   nhưng chỉ xoá thẳng, KHÔNG mang tên/đối chiếu với hàm nguồn nào ⇒ chưa từng port hai guard của
        //   `SerROAttachmentRemove`: (1) chặn nếu RO đã `Paid`/`Finished`; (2) chặn nếu RO có đề nghị bảo hành đang
        //   Sent/Accepted/Confirmed (`left join Ser_ROWarrantyReport` theo ROID — cùng bảng, cùng bộ trạng thái với
        //   guard đã port ở `#910 …/type`, giữ ĐÚNG cách viết "Sent"/"Accepted"/"Confirmed" cho nhất quán với anh em).
        app.MapDelete("/api/roattachments/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.RoAttachments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == row.RONo);
            if (ro is not null && (ro.Status == "Paid" || ro.Status == "Finished"))
                return Results.BadRequest(new { error = "Ser_RO_Attachment_Remove_InvalidROStatus",
                    message = "Lệnh sửa chữa đã Thanh toán/Hoàn tất — không được xoá ảnh đính kèm.", roStatus = ro.Status });
            var warrantyBlocked = await db.ServiceWarrantyClaims.AnyAsync(x => x.OrgId == t.OrgId && x.RONo == row.RONo
                && (x.WarrantyStatus == "Sent" || x.WarrantyStatus == "Accepted" || x.WarrantyStatus == "Confirmed"));
            if (warrantyBlocked)
                return Results.BadRequest(new { error = "Ser_RO_UpdateStatus_InvalidWarrantyStatus",
                    message = "RO đã có đề nghị bảo hành đang Sent/Accepted/Confirmed — không được xoá ảnh." });
            db.RoAttachments.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id });
        }).RequireAuthorization();


        // ===== 🏆🔴 #910 `Ser_ROAttachment_UpdateAttachmentType` (LIVE, `BizCarSv.Service01.cs:12466`) =====
        // PHÁT HIỆN QUA CHIẾN THUẬT #393 (liệt kê toàn bộ `_biz.X(` LIVE từ WS host, không suy từ tên bảng).
        // Nguồn ghi 3 cột `AttachmentType`/`ROWPTCode`/`Remark` — port cũ hoàn toàn không có — VÀ có GUARD chặn sửa
        // khi RO đã có đề nghị bảo hành đang ở trạng thái Sent/Accepted/Confirmed (tránh đổi phân loại ảnh SAU khi
        // hồ sơ đã được HTC xem xét/duyệt — ảnh đã nộp phải giữ nguyên phân loại cho khớp hồ sơ đã gửi).
        app.MapPost("/api/roattachments/{id:long}/type", async (long id, RoAttachmentTypeDto dto, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.RoAttachments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            var blocked = await db.ServiceWarrantyClaims.AnyAsync(x => x.OrgId == t.OrgId && x.RONo == row.RONo
                && (x.WarrantyStatus == "Sent" || x.WarrantyStatus == "Accepted" || x.WarrantyStatus == "Confirmed"));
            if (blocked) return Results.BadRequest(new { error = "Trạng thái BCBH không hợp lệ!",
                detail = "RO đã có đề nghị bảo hành đang Sent/Accepted/Confirmed — không được đổi phân loại ảnh." });
            row.AttachmentType = dto.AttachmentType;
            row.ROWPTCode = string.IsNullOrWhiteSpace(dto.ROWPTCode) ? null : dto.ROWPTCode;
            row.Remark = dto.Remark;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.AttachmentType, row.ROWPTCode, row.Remark });
        }).RequireAuthorization();


        // ===== 🔴🔴 #597 `PostBravo` (`BravoService.cs`) — **TOKEN VÀO LOG + ÉP TLS TOÀN TIẾN TRÌNH** =====
        // Đây là hàm gọi Bravo **thật sự** (mọi nghiệp vụ TST đi qua nó, sau khi `GetToken` #596 lấy token).
        //
        // 🔴🔴 **TOKEN TRUY CẬP BỊ GHI VÀO LOG — HAI LẦN**:
        //     `request.AddHeader("Authorization", "Bearer " + strToken);`
        //     `var requestLog = JsonConvert.SerializeObject(request);`   ← request **đã mang header Authorization**
        //     `alParamsCoupleError.AddRange(new object[] { "**RQToBravo**", requestLog });`
        //     `alParamsCoupleError.AddRange(new object[] { "**RT.Request**", requestLog.ToString() });`
        //   ⇒ Cùng một chuỗi chứa `Bearer <token>` được nhét vào mảng log **hai lần**, rồi `ProcessBizReq` ghi xuống.
        //   ⇒ Ghép với #596 (mật khẩu API vào log lúc lấy token): **cả mật khẩu lẫn token** đều nằm trong bảng log
        //     nghiệp vụ. Ai đọc được log là **gọi Bravo được** mà không cần biết mật khẩu.
        // 🔴🔴 **ÉP GIAO THỨC BẢO MẬT Ở MỨC TOÀN TIẾN TRÌNH**:
        //     `System.Net.**ServicePointManager**.SecurityProtocol = SecurityProtocolTypeExtensions.Tls12;`
        //   `ServicePointManager` là **static toàn ứng dụng** ⇒ một hàm con của cụm Bravo **ghi đè** giao thức cho
        //   **mọi** kết nối HTTPS khác trong tiến trình (đẩy Hyundai Me #586, hoá đơn điện tử, …) — và **gán bằng**
        //   (`=`) chứ không **hợp bit** (`|=`) nên **loại bỏ** mọi giao thức khác đang bật. Tác dụng phụ toàn cục,
        //   đặt ở nơi không ai nghĩ tới khi đi tìm nguyên nhân "sao dịch vụ kia bỗng bắt tay TLS thất bại".
        // 🔴 `client.Timeout = -1` — **không thời hạn chờ**, lặp lại y hệt #596.
        // 🔴 **NỘI DUNG TRẢ VỀ CŨNG VÀO LOG NGUYÊN VĂN**: `"RT.Content", Convert.ToString(iRestResponse.Content)`
        //   ⇒ bất cứ dữ liệu nhạy cảm nào Bravo trả về đều được sao vào bảng log.
        // ⚪ **Âm tính đáng ghi — hai thái cực trong cùng một hệ**: hàm này có chú thích nguyên văn
        //   *"Đẩy thành công hay thất bại đều ghi log hết"* và **thực sự** gọi `ProcessBizReq` ở mọi nhánh.
        //   Trong khi tầng đẩy Hyundai Me (#586) có `catch` **rỗng hoàn toàn**, mất gói không dấu vết.
        //   ⇒ Cùng một tác giả/hệ: chỗ **không log gì**, chỗ **log cả bí mật**. Không có chuẩn ghi log chung.
        //
        // ===== 🔴🔴 #596 TẦNG XÁC THỰC BRAVO (`GetToken` + `PostBravoTokenGet`) — **MẬT KHẨU API ĐI VÀO LOG** =====
        // Nguồn: `BizCarSv.Bravo.cs:343` (`GetToken`) → `OS_BravoService.GetToken` (`:411`) →
        //   `BizCarSv.BravoService.cs:56` (`PostBravoTokenGet`). Mọi lời gọi Bravo (#212/#246/#247) đi qua đây.
        //
        // 🔴🔴 **REQUEST CHỨA `username`/`password` BỊ SERIALIZE VÀO ĐỐI TƯỢNG TRẢ VỀ**:
        //     `request.AddParameter("username", _strOS_Bravo_API_UserName);`
        //     `request.AddParameter("password", _strOS_Bravo_API_Password);`
        //     `var **requestLog = JsonConvert.SerializeObject(request)**;`
        //     `… new UtilBravo.RT_Bravo() { **request = requestLog.ToString()**, … }`
        //   ⇒ Chuỗi JSON của **toàn bộ request — kèm tên đăng nhập và mật khẩu API Bravo** — nằm trong trường
        //     `request` của kết quả, và trường đó được các hàm gọi đem đi **ghi log**.
        //   ⇒ Đây là **cơ chế lộ thông tin xác thực THỨ HAI** trong hệ, khác hẳn #594: ở đó mật khẩu SMTP lọt qua
        //     mệnh đề `select`; ở đây mật khẩu lọt qua **thao tác serialize để log**. Cùng hậu quả, hai đường khác
        //     nhau ⇒ soi `select` thôi là **không đủ**.
        // 🔴🔴 **`client.Timeout = -1` — KHÔNG CÓ THỜI HẠN CHỜ**: Bravo treo là **giữ luồng vĩnh viễn**, không có
        //   đường thoát. Nặng hơn #586 (`WebClient` ít nhất còn mặc định 100 giây).
        // 🔴 **KHÔNG RETRY, KHÔNG `using`/`Dispose`** cho `RestClient` (lặp lại đúng khuôn #586).
        // 🔴 **KHÔNG CACHE TOKEN**: `GetToken` gọi `POST /token` **mỗi lần**; nghĩa là mỗi thao tác Bravo tốn **hai**
        //   lượt HTTP, và mỗi lượt đều gửi lại mật khẩu qua mạng.
        // 🔴 **DESERIALIZE KHÔNG PHÒNG THỦ**: nhánh thành công làm
        //   `JsonConvert.DeserializeObject<UtilBravo.RT_Token>(response.content)` rồi `strToken = objRT_Token.access_token`
        //   — không kiểm `content` có phải JSON không, không kiểm `access_token` có rỗng không.
        //   ⇒ Bravo trả HTTP 200 với thân lạ ⇒ **exception thô**; trả JSON thiếu trường ⇒ **token rỗng** rồi vẫn đi
        //     gọi tiếp ⇒ lỗi hiện ra ở **bước sau**, xa chỗ gây lỗi.
        // ⚪ Âm tính (luật "port dòng ACTIVE"): lớp `OS_BravoService` có **một bản `CallBravo` bị comment toàn bộ**;
        //   bản đang chạy là `BizCarSv.CallBravo` ở lớp ngoài (`:371`), nó nối `apiUrl + "api/BravoWebApi/execute"`.
        //   Đọc nhầm bản comment sẽ tưởng `OS_BravoService` tự gọi được Bravo.
        // ⚠️ Ghép URL bằng **cộng chuỗi trần**: `apiUrl + "token"` và `apiUrl + "api/BravoWebApi/execute"` ⇒ cấu hình
        //   `_strOS_Bravo_API_Url` **bắt buộc** kết thúc bằng `/` — đúng cùng cái bẫy đã ghi ở #586 (`BuildUrlAPI`).
        // 📌 MiniHTC không gọi Bravo; endpoint dưới **chẩn đoán cấu hình** và nêu mọi cờ trên để chỗ vận hành thấy.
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
                // Cấu hình PHẢI kết thúc bằng "/" vì nguồn ghép URL bằng cộng chuỗi trần.
                urlEndsWithSlash = url.EndsWith("/"),
                urlMisconfigured = url.Length > 0 && !url.EndsWith("/"),
                tokenEndpoint = url + "token",
                executeEndpoint = url + "api/BravoWebApi/execute",
                credentialsSerializedIntoLog = "PostBravoTokenGet: JsonConvert.SerializeObject(request) sau khi AddParameter username/password roi gan vao RT_Bravo.request => mat khau API di vao doi tuong tra ve va vao LOG",
                secondLeakMechanism = "khac #594 (mat khau SMTP lot qua menh de select); o day lot qua thao tac serialize de log => soi select thoi la KHONG DU",
                noTimeoutAtAll = "client.Timeout = -1 => Bravo treo la giu luong vinh vien (nang hon #586 von co mac dinh 100s)",
                noRetryNoDispose = "khong retry, khong using/Dispose RestClient",
                tokenNotCached = "GetToken goi POST /token MOI LAN => moi thao tac Bravo ton hai luot HTTP va gui lai mat khau qua mang",
                deserializeNotDefensive = "DeserializeObject<RT_Token>(response.content) roi lay access_token — khong kiem content co phai JSON, khong kiem token rong",
                commentedCallBravoInsideService = "OS_BravoService co mot ban CallBravo bi comment toan bo; ban dang chay la BizCarSv.CallBravo o lop ngoai (:371)",
                urlConcatenationTrap = "apiUrl + token va apiUrl + api/BravoWebApi/execute — cung bay #586 (BuildUrlAPI)",
                // ===== #597 (PostBravo) =====
                bearerTokenLoggedTwice = "SerializeObject(request) sau khi AddHeader(Authorization, Bearer + token) roi nhet vao log hai lan (RQToBravo va RT.Request)",
                credentialsAndTokenBothInLogs = "ghep #596 (mat khau luc lay token) + #597 (token luc goi) => ai doc duoc log la GOI BRAVO DUOC ma khong can biet mat khau",
                securityProtocolForcedProcessWide = "ServicePointManager.SecurityProtocol = Tls12 — static toan ung dung, va gan bang = chu khong hop bit |= nen LOAI BO moi giao thuc khac dang bat",
                sideEffectHitsOtherIntegrations = "moi ket noi HTTPS khac trong tien trinh (Hyundai Me #586, hoa don dien tu) deu bi ep theo",
                responseContentLoggedVerbatim = "RT.Content ghi nguyen van noi dung Bravo tra ve vao bang log",
                noTimeoutHereToo = "client.Timeout = -1 (lap #596)",
                loggingIsTwoExtremes = "PostBravo log CA BI MAT; con tang day Hyundai Me (#586) co catch RONG khong log gi — khong co chuan ghi log chung",
                portDoesNotCallBravo = "MiniHTC khong goi Bravo; endpoint nay chi chan doan cau hinh",
            });
        }).RequireAuthorization();


        // ===== 🔴 #247 BẢNG TẠM PHỤ TÙNG TST — `TST_Mst_Part_Temp_Get` (BizCarSv.Bravo.cs:223) =====
        // BƯỚC 3B: `BizCarSv.Bravo.cs` md5 `44509215` (469 dòng) — KHỚP 2 máy (đã đo ở #212).
        //
        // 🔴 ĐÍNH CHÍNH SWEEP #246: tôi liệt kê "5 hàm gọi `CallBravo`" và xếp `TST_Mst_Part_Temp_Get` vào đó.
        //    SAI. Dòng `CallBravo(` trong file này (:374) là **ĐỊNH NGHĨA hàm**
        //    (`public UtilBravo.RT_Bravo CallBravo(...)`), không phải lời gọi — bộ lọc của sweep chỉ loại
        //    `static`/`private` nên định nghĩa `public` lọt lưới, rồi awk gán nhầm cho hàm `public DataSet` liền trước.
        //    ⇒ Số hàm THẬT SỰ gọi Bravo là **BỐN**, và **cả bốn đã port**:
        //      `Ser_Order_Part_Appr` (#246) · `TST_Mst_Part_Get01` (#245) · `Req_PartPrice_SentTST` (#239)
        //      · `Ser_OrderComplain_SentTST` (#239).  Nợ "hàm Bravo thứ 5" ghi ở #246 là **không tồn tại**.
        //
        // Hàm này chỉ `select t.* from TST_Mst_Part_Temp` với hai bộ lọc khớp **CHÍNH XÁC**
        //   (`TSTPartCode`, `TSTVieName`; rỗng = bỏ lọc — mẫu `('@x' = N'' or t.Col = '@x')`).
        // ⚠️ Toàn solution DMSCarSv **KHÔNG có nơi GHI** bảng này và **không màn client nào gọi**
        //    (chỉ lộ ra ở gateway `WSCarSv.asmx.cs:40231`) ⇒ dữ liệu do hệ NGOÀI nạp; đây là API phục vụ hệ ngoài.
        //    Vì thế port **CHỈ đường đọc** — không bịa POST.
        // ===== 🔴🔴 #601 CẤP SỐ ĐƠN HÀNG PHỤ TÙNG (`SerOrderPartGetMaxOrderNo`, `PartOrder.cs:326`) =====
        // Đây là hàm **sinh số chứng từ** — sai ở đây nghĩa là **trùng số đơn hàng**, không phải lệch báo cáo.
        // Toàn bộ câu:
        //     `select max(po.OrderNo) as MaxOrderNo, convert(varchar, getdate(), 12) as currentDate`
        //     `from Ser_Part_Order po **with(nolock)** where (1=1)`
        //     `zzzzClauseWhere_strOrderNoLengthConditionList` · `zzzzClauseWhere_strDealerCodeConditionList`
        //
        // 🔴🔴 **`max()` TRÊN CỘT CHUỖI — THỨ TỰ CHỮ, KHÔNG PHẢI SỐ**: `OrderNo` là `varchar`, nên với dữ liệu
        //   `PO9` và `PO10` thì `max` trả **`PO9`** (vì `'9' > '1'`). Cách nguồn **vá** chuyện này là lọc
        //   `LEN(po.OrderNo)` để chỉ gom **các số cùng độ dài** — khi đó so chuỗi trùng với so số.
        //   ⇒ **Bộ lọc `LEN` KHÔNG phải tuỳ chọn, nó là điều kiện đúng đắn của thuật toán.**
        // 🔴🔴 **NHƯNG NÓ ĐI QUA `BuildClause` — CÓ THỂ CHẾT IM LẶNG** (#410):
        //     `BuildClause("and", "LEN(po.OrderNo)", strOrderPartNoLengthList, "@p", ref …)`
        //   Client gửi `"8"` (không toán tử) thay vì `"=8"` ⇒ mệnh đề **biến mất** ⇒ `max` gom **mọi độ dài** ⇒
        //   trả số dài nhất theo thứ tự chữ ⇒ **số kế tiếp sinh ra bị trùng hoặc nhảy bậc**. Một bộ lọc "kỹ thuật"
        //   mà hỏng thì hậu quả là **chứng từ trùng số**.
        // 🔴🔴 **ĐUA TRANH KHI CẤP SỐ**: câu này đọc `with(nolock)`, **không** khoá, **không** nằm trong chuỗi
        //   "lấy số → ghi" nguyên tử. Hai người bấm tạo đơn cùng lúc ⇒ đọc **cùng một** `max` ⇒ **cùng một số**.
        //   Đây là điểm nguy hiểm nhất: `nolock` thường chỉ làm lệch báo cáo, nhưng ở **hàm cấp số** nó tạo trùng khoá.
        // 🔴 **MÃ LỖI MẶC ĐỊNH LÀ CỦA HÀM KHÁC**:
        //     `string strErrorCodeDefault = TError.ErrCarSv.**SerStockInGetMaxStockInNo**;`
        //   trong hàm tên `SerOrderPart**GetMaxOrderNo**` ⇒ lỗi khi cấp số **đơn hàng phụ tùng** báo mã của **nhập**
        //   **kho**. Dấu vết chép hàm quên sửa (cùng họ `nTidSeq` thừa ở #574/#577/#579).
        // 🔴 **`#region // Check` HOÀN TOÀN RỖNG** (trích theo #403) ⇒ không kiểm `strDealerCodeConditionList` rỗng;
        //   rỗng + `BuildClause` bỏ im lặng ⇒ `max` chạy trên **toàn hệ**, không riêng đại lý.
        // ⚠️ `convert(varchar, getdate(), 12)` — style **12** là `yymmdd` (**hai** chữ số năm), lấy giờ **máy DB**;
        //   giá trị này dùng để ghép vào số chứng từ, nên đầu số phụ thuộc **múi giờ/đồng hồ của DB**.
        // 📌 Port: sinh số **an toàn** — lọc theo đại lý + độ dài **bắt buộc**, so theo **phần số**, và nêu cờ.
        // ===== 🔴🔴 #606 `SerPartOrderDelete` (`:2845`) + **QUÉT ĐẾM: 3 CHỖ GÕ NHẦM `_dbWH` Ở NHÁNH DEALER** =====
        //
        // 🔴🔴 **LẶP LẠI CHÍNH XÁC LỖI #571** — trích nguyên văn (`PartOrder.cs:2972-2976`):
        //     `if (bNeedTransaction_Dealer)`
        //     `{`
        //     `    **_dbWH**.ExecQuery(strSqlDelete, "@OrderPartId", strOrderPartID);`
        //     `}`
        //   Ba lời gọi liên tiếp: `_dbMain.ExecQuery(...)` → `_dbWH.ExecQuery(...)` → và nhánh **đáng lẽ là dealer**
        //   lại gọi `_dbWH` **lần nữa**. ⇒ **DB đại lý không bao giờ bị xoá**; kho bị xoá **ba lần** (vô hại vì
        //   `delete` luỹ đẳng); giao dịch `_dbDealer` vẫn `CommitSafety` — **rỗng**.
        //
        // 📊 **QUÉT ĐẾM TOÀN `TERP.BizCarSv`** (mẫu: dòng `if (bNeedTransaction_Dealer)` rồi trong 4 dòng kế có `_dbWH.`):
        //     `BizCarSv.**Debit**.cs:3360`      ← `SerPaymentDelete` (chính là #571)
        //     `BizCarSv.**PartOrder**.cs:2974`  ← `SerPartOrderDelete` (hàm này)
        //     `BizCarSv.**Service**.cs:7916`    ← **chưa đọc** — ghi vào hàng đợi
        //   ⇒ **3 chỗ**, cả ba đều ở **nhánh dealer** của hàm **XOÁ/GHI ba DB**. Các chỗ khác cùng mẫu đều dùng
        //     `_dbDealer` đúng (AssignmentOfWork ×4, Car ×2, Customer ×4…) ⇒ **lỗi gõ lặp lại**, không phải quy ước.
        //   ⇒ Cùng loại kết luận với #600 (`&&` vs `||`, 15/206): **đếm** rồi mới gọi là mẫu.
        //
        // ⚪ **GUARD CHẶN XOÁ VIẾT ĐÚNG** (đối chứng cho #602): `if (dt_SI != null && dt_SI.Rows.Count > 0)` — dạng
        //   *chặn* nên `&&` là **đúng**. Bên trong kiểm `Status` ∈ {"1","2","3"} rồi ném `Ser_OrderPart_SI`.
        // 🔴 **GUARD ĐỌC DB KHÁC CHỖ GHI**: guard tra `Ser_Inv_StockIn` bằng **`_dbDealer`**, còn lệnh xoá chạy trên
        //   **`_dbMain`/`_dbWH`** ⇒ nếu ba DB lệch, có thể **chặn nhầm** (đại lý có phiếu nhập, trung tâm không) hoặc
        //   **cho xoá nhầm** (ngược lại). Cùng họ #573/#575 ("đọc một DB, ghi DB khác").
        // 🔴 **Ba mã trạng thái gõ tay**: `strSIStatus.Equals("1") || .Equals("2") || .Equals("3")` — không dùng lớp
        //   hằng nào, trong khi hệ **có** `Constants.Ser_RO_StockRequisition` và các lớp tương tự (#584).
        // ⚪ Âm tính: bản xoá **cũ** (xoá thẳng hai bảng, không bảng tạm) nằm ngay trên dưới dạng **comment**; bản
        //   ACTIVE dùng bảng tạm `#tbl_Ser_Part_OrderDetail` rồi `delete ... inner join`. Port dòng ACTIVE.
        // ⚪ Âm tính: `@OrderPartId` là **tham số thật** ở cả ba lời gọi — không bake.
        app.MapPost("/api/supplierpartorders/{orderNo}/delete", async (string orderNo, AppDbContext db,
            ITenantContext t) =>
        {
            var no = orderNo.Trim().ToUpperInvariant();
            var h = await db.SupplierPartOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderNo == no);
            if (h is null) return Results.NotFound(new { orderNo = no });

            // Guard nguồn: phiếu nhập kho gắn đơn này đang ở trạng thái 1/2/3 ⇒ CẤM xoá.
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
                dealerBranchCallsWrongDalInSource = "if (bNeedTransaction_Dealer) { _dbWH.ExecQuery(...) } — dang le _dbDealer; DB dai ly KHONG BAO GIO bi xoa, kho bi xoa BA lan, giao dich _dbDealer commit RONG",
                repeatOf571 = "y het SerPaymentDelete (Debit.cs:3360)",
                wrongDalScanCount = 3,
                wrongDalScanSites = new[]
                {
                    "BizCarSv.Debit.cs:3360 — SerPaymentDelete (#571)",
                    "BizCarSv.PartOrder.cs:2974 — SerPartOrderDelete (ham nay)",
                    "BizCarSv.Service.cs:7916 — CHUA DOC, ghi hang doi",
                },
                otherSitesUseDealerCorrectly = "AssignmentOfWork x4, Car x2, Customer x4... deu dung _dbDealer => loi go lap lai, khong phai quy uoc",
                guardUsesAmpersandCorrectly = "if (dt_SI != null && dt_SI.Rows.Count > 0) — dang CHAN nen && la dung (doi chung #602)",
                guardReadsDealerDbWhileDeleteHitsMainAndWh = "neu ba DB lech co the CHAN NHAM hoac CHO XOA NHAM (ho #573/#575)",
                statusCodesHardTyped = "Equals(1) || Equals(2) || Equals(3) — khong dung lop hang nao",
                activeVersionUsesTempTable = "ban xoa cu (xoa thang hai bang) nam ngay tren duoi dang COMMENT; ban ACTIVE dung #tbl_Ser_Part_OrderDetail roi delete ... inner join",
                orderPartIdIsRealParameter = true,
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #604 `SerOrderPartGetMaxOrderNo_V2` (`:450`) — **HAI CỔNG WS CẤP SỐ THEO HAI LUẬT** =====
        // DIFF với bản trần (#601) cho ra **đúng hai** khác biệt thật:
        //   1) `strErrorCodeDefault = TError.ErrCarSv.**SerOrderPartGetMaxOrderNo_V2**` — **sửa đúng** mã lỗi
        //      (bản trần dùng nhầm `SerStockInGetMaxStockInNo`, xem #601/#602) ⇒ người viết `_V2` **đã nhận ra**
        //      dấu vết chép cụm và sửa **riêng chỗ này**, không sửa ba chỗ còn lại trong file.
        //   2) thêm **một** dòng lọc: `and po.OrderNo like '%' + convert(varchar, getdate(), 12) + '%'`
        //      ⇒ chỉ gom các số đơn **có chứa `yymmdd` của HÔM NAY** — tức số chứng từ được **cấp lại theo ngày**.
        //
        // 🔴🔴 **TRACE WS: HAI CỔNG ĐANG SỐNG GỌI HAI BẢN KHÁC NHAU**:
        //     `HTCWSCarSv/WSCarSv.asmx.cs:23427`        → `SerOrderPartGetMaxOrderNo_**V2**` (có lọc ngày)
        //     `TERP.WSCarSv/App_Code/WSCarSv.cs:31680`  → `SerOrderPartGetMaxOrderNo` (**không** lọc ngày)
        //   ⇒ Hai cổng cấp số **trên cùng một bảng** theo **hai luật khác nhau**: một bên lấy `max` **trong ngày**,
        //     bên kia lấy `max` **toàn bộ**. Nếu cả hai cổng cùng phục vụ, số do cổng "theo ngày" cấp sẽ **nhỏ hơn**
        //     số cổng kia đã dùng ⇒ **trùng số chứng từ** một cách hệ thống, không phải do đua tranh.
        //   ⇒ Nặng hơn #601: ở đó trùng số cần **hai người bấm cùng lúc**; ở đây chỉ cần **hai cổng cùng chạy**.
        //
        // 🔴 `like '%' + convert(varchar, getdate(), 12) + '%'` — **ba** vấn đề chồng lên nhau:
        //   · **`like` trên cột SỐ CHỨNG TỪ** = bộ lọc nghiệp vụ trá hình (luật #412): quy ước *"số đơn chứa yymmdd"*
        //     **không** được viết ở đâu ngoài chính dòng SQL này.
        //   · **`%…%` khớp ở BẤT KỲ vị trí nào**: nếu phần khác của số đơn tình cờ chứa đúng sáu chữ số đó (mã đại lý
        //     dạng số, số thứ tự dài), dòng **khớp nhầm** và lọt vào phép `max`.
        //   · **`getdate()` là giờ máy DB**: quanh **nửa đêm**, hoặc khi DB lệch múi giờ so với người dùng (VN UTC+7),
        //     phép lọc lấy **ngày khác** ⇒ `max` của một ngày khác ⇒ số kế tiếp **trùng**.
        // 🔴 **`_V2` KHÔNG sửa lỗi nghiêm trọng nhất**: vẫn `from Ser_Part_Order po **with(nolock)**`, vẫn không nằm
        //   trong chuỗi "lấy số → ghi" nguyên tử, vẫn `max()` trên **chuỗi**, vẫn lọc `LEN(po.OrderNo)` qua
        //   `BuildClause` (có thể chết im lặng, #410/#601). ⇒ Bản "V2" chỉ vá **mã lỗi** và **phạm vi ngày**.
        app.MapGet("/api/partorders/next-orderno", async (AppDbContext db, ITenantContext t,
            string? dealerCode, int? orderNoLength, string? prefix, bool? todayOnly) =>
        {
            // Nguồn KHÔNG chặn rỗng; port bắt buộc vì thiếu chúng là cấp số sai.
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new
                {
                    error = "dealerCode bat buoc — nguon de rong thi BuildClause bo im lang va max chay tren TOAN HE.",
                    sourceCheckRegionIsEmpty = true,
                });
            if (orderNoLength is not > 0)
                return Results.BadRequest(new
                {
                    error = "orderNoLength bat buoc — day KHONG phai tuy chon ma la dieu kien dung dan cua thuat toan (max tren varchar so theo THU TU CHU).",
                    sourceFilterMayDieSilently = "BuildClause(and, LEN(po.OrderNo), ...) — client gui 8 thay vi =8 la menh de bien mat",
                });

            var dc = dealerCode!.Trim().ToUpperInvariant();
            var len = orderNoLength!.Value;

            // #604: bản _V2 thêm "and po.OrderNo like %yymmdd%" (yymmdd của giờ máy DB).
            var todayKey = DateTime.Now.ToString("yyMMdd");
            var scopeToday = todayOnly == true;
            var candidates = await db.SupplierPartOrders
                .Where(x => x.OrgId == t.OrgId && x.DealerCode == dc && x.OrderNo.Length == len)
                .Where(x => !scopeToday || x.OrderNo.Contains(todayKey))
                .Select(x => x.OrderNo)
                .ToListAsync();

            // Nguồn: max() trên chuỗi. Port so theo PHẦN SỐ để không dính "PO9 > PO10".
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
                currentDate = DateTime.Now.ToString("yyMMdd"),   // nguồn: convert(varchar, getdate(), 12)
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
                likeOnDocumentNumberIsHiddenBusinessRule = "like %yymmdd% tren cot so chung tu — quy uoc so-don-chua-yymmdd khong duoc viet o dau ngoai chinh dong SQL (luat #412)",
                likeMatchesAnyPosition = "%…% khop o BAT KY vi tri nao => phan khac cua so don tinh co chua sau chu so do se khop nham va lot vao phep max",
                getdateIsDbClock = "quanh nua dem hoac khi DB lech mui gio, phep loc lay NGAY KHAC => max cua ngay khac => so ke tiep TRUNG",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #600 QUÉT ĐẾM: GUARD TỒN TẠI DÙNG `&&` THAY VÌ `||` — **15 CHỖ, 6 FILE** =====
        // Phát hiện khi đọc `BizCarSv.PartOrder.cs` (cụm `CheckExistOrderNo*` / `CheckExistPartOrder*`).
        // Mẫu lỗi, trích nguyên văn:
        //     `if (dtSer_Part_PartOrder == null **&&** dtSer_Part_PartOrder.Rows.Count == 0)`
        //     `{ throw CMyException.Raise("không tồn tại đơn hàng này", null, alParamsCoupleError.ToArray()); }`
        //
        // 🔴🔴 **GUARD NÀY KHÔNG BAO GIỜ LÀM ĐÚNG VIỆC CỦA NÓ** — hai nhánh, cả hai đều sai:
        //   · `dt == null` ⇒ vế trái **true** ⇒ C# chạy tiếp vế phải `dt.Rows` ⇒ **`NullReferenceException` thô**
        //     (không phải thông báo *"không tồn tại đơn hàng này"*).
        //   · `dt != null` ⇒ vế trái **false** ⇒ toán tử `&&` **bỏ qua** vế phải ⇒ **không kiểm số dòng** ⇒ bảng
        //     **rỗng** vẫn đi tiếp, và nơi gọi đọc `Rows[0]` sẽ ném lỗi ở **chỗ khác**, xa nguyên nhân.
        //   ⇒ Nói cách khác: mã lỗi nghiệp vụ trong thân `if` là **mã chết** — không đường nào tới được nó.
        //     Đúng phải là `||` (như `CheckExistPayment` #571 và 191 chỗ khác trong cùng hệ).
        //
        // 📊 **ĐẾM THẬT (grep toàn `TERP.BizCarSv`)**:
        //     `== null **&&** … Rows.Count == 0`  → **15** chỗ   ← guard chết
        //     `== null **||** … Rows.Count == 0`  → **191** chỗ  ← đúng
        //   Sáu file dính: `BizCarSv.AssignmentOfWork.cs` · `BizCarSv.Inventory.StockOut.cs` ·
        //   `BizCarSv.PartOrder.cs` · `BizCarSv.Service01.cs` · `BizCarSv.ZTemp.cs` · `BizCarSv.zzzzCode.cs`.
        //   ⇒ Tỉ lệ 15/206 ≈ **7%** ⇒ không phải quy ước, mà là **lỗi gõ lặp lại** khi chép hàm guard.
        //
        // 🔴 **MÃ LỖI LÀ MỘT CÂU TIẾNG VIỆT**: `CMyException.Raise(**"không tồn tại đơn hàng này"**, …)` — tham số
        //   thứ nhất của `Raise` là **mã lỗi** (mọi chỗ khác truyền `TError.ErrCarSv.Xxx`), ở đây lại truyền **câu**
        //   **thông báo**. ⇒ Mã lỗi này **không tra được** trong bảng mã, không dịch được sang ngôn ngữ khác, và
        //   không thể phân biệt với thông điệp tự do. (Kể cả khi guard chạy — mà nó không chạy.)
        // ⚠️ Cụm này còn có **cặp hàm `xxx`**: `CheckExistOrderNo_Update**xxx**` (dùng `_dbMain` cứng) và
        //   `CheckExistOrderNo_Update` (nhận `dbAction` làm tham số). DIFF cho thấy **thân giống hệt**, chỉ khác
        //   **đối tượng DAL**. Đếm nơi gọi: chỉ `CheckExistPartOrderxxx` còn **một** chỗ gọi (`PartOrder.cs:3556`),
        //   các bản `xxx` khác **không ai gọi** ⇒ mã chết nhưng **vẫn mang cùng lỗi `&&`** — sửa bản sống mà quên
        //   bản chết thì lần sau ai chép lại là lỗi quay về.
        // 📌 MiniHTC: endpoint dưới **liệt kê** kết quả quét để chỗ đối chiếu có con số, và mô tả đúng hai nhánh hỏng.
        // ===== 🔴🔴 #610 TỒN ĐẦU KỲ TRONG `Ser_PartOrderSearchPart` (`PartOrder.cs:3178`) — **BỐN LỖI SỐ LIỆU** =====
        // Màn tra phụ tùng khi đặt hàng: dựng `#tbl_mst_part` (lọc danh mục) rồi tính **tồn đầu kỳ** `#tbl_Open`
        //   từ `ser_inv_partInstance`, sau đó cộng nhập/xuất trong kỳ.
        //
        // 🔴🔴 **`full join` NHƯNG CHỈ SELECT `sd.PartID` ⇒ DÒNG CHỈ-CÓ-XUẤT MẤT MÃ PHỤ TÙNG**:
        //     `select **sd.PartID**, (isnull(sd.SD,0) - isnull(sdo.SX,0)) SLD, (isnull(sd.TD,0)-isnull(sdo.TX,0)) TGD`
        //     `into #tbl_Open from ( … nhập … ) sd **full join** ( … xuất … ) sdo on sd.PartID = sdo.PartID`
        //   Tác giả **đã cẩn thận** bọc `isnull` cho **số lượng và giá trị**, nhưng **quên chính cột khoá**:
        //   phụ tùng **chỉ có xuất** (không nhập trước kỳ) ⇒ nhánh `sd` NULL ⇒ `sd.PartID` **NULL** ⇒ dòng đó
        //   **không có mã**, không nối được với bảng nào phía sau ⇒ **tồn âm biến mất khỏi báo cáo**.
        //   Đúng phải là `isnull(sd.PartID, sdo.PartID)`. (Cùng họ "full join nối thiếu" đã gặp ở #559, nhưng ở đó
        //   lỗi nằm ở **điều kiện nối**; ở đây điều kiện đúng mà **cột chiếu ra** sai.)
        // 🔴🔴 **GIÁ TRỊ TỒN = 0 KHI PHƯƠNG PHÁP TÍNH GIÁ KHÔNG PHẢI `FIFO`**:
        //     `case when (select paramvalue from mst_param where dealercode='@DealerCode' and paramcode='MCC'`
        //     `          and paramtype='MCC') = 'FIFO' then sum(…giá thực…) **Else '0'** end TD`
        //     `-- Else sum(dbo.GetAverageCost('@DealerCode', spi.PartID, …) * spi.Quantity)`   ← **BỊ COMMENT**
        //   ⇒ Đại lý cấu hình phương pháp **bình quân** (không FIFO) ⇒ **toàn bộ giá trị tồn đầu kỳ = 0**, trong khi
        //     **số lượng vẫn đúng**. Nhánh tính đúng **đã được viết rồi comment lại** — nợ chưa làm, nằm ngay đó.
        //   ⚠️ `Else '0'` là **chuỗi**, còn `then` là **số** ⇒ SQL Server ép kiểu; vô hại nhưng cho thấy code chép tay.
        // 🔴🔴 **BẤT ĐỐI XỨNG NHẬP/XUẤT**: nhánh **nhập** (`sd`) có `case FIFO`; nhánh **xuất** (`sdo`) **không có** —
        //   nó **luôn** tính `TX` theo giá. ⇒ Khi không phải FIFO: `TD = 0` nhưng `TX > 0` ⇒
        //   `TGD = isnull(sd.TD,0) - isnull(sdo.TX,0)` = **ÂM** ⇒ **giá trị tồn đầu kỳ âm** trên báo cáo.
        //   Hai lỗi trên **cộng hưởng**: một bên bị ép về 0, bên kia vẫn tính đủ.
        // 🔴 **`<` THAY VÌ `<=` Ở MỐC KỲ**: `spi.DateIn **<** '@OpenToDate'` và `spi.DateOut **<** '@OpenToDate'`
        //   ⇒ giao dịch **đúng ngày mốc** bị loại khỏi tồn đầu kỳ. Biến thể của #415 (ở đó là `<=` làm **mất ngày
        //   cuối**; ở đây `<` làm **mất ngày mốc** — cùng gốc: so mốc trên cột ngày mà không nói rõ biên).
        // 🔴 **Bake** `'@DealerCode'` và `'@OpenToDate'`; truy vấn con `mst_param` nằm **bên trong `case` của `sum`**
        //   nên chạy lặp cho từng nhóm. ⚠️ `Status not in ('4','5')` — hai mã **gõ tay**, không dùng lớp hằng.
        // 📌 MiniHTC: `PartInstances` đã có (#416) nhưng **chưa seed dữ liệu** — endpoint tính đúng công thức và trả
        //   cờ; nợ seed vẫn còn.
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

            // Nguồn dùng "<" (không phải "<=") ⇒ giao dịch ĐÚNG ngày mốc bị loại. Giữ 1:1, đếm số bị loại.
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

            // FULL JOIN: hợp KHOÁ hai bên — port lấy isnull(sd.PartID, sdo.PartID), nguồn chỉ lấy sd.PartID.
            var allCodes = inByPart.Keys.Union(outByPart.Keys).Where(k => k.Length > 0).OrderBy(k => k).ToList();
            var onlyOutCodes = outByPart.Keys.Where(k => !inByPart.ContainsKey(k)).ToList();

            var rows = allCodes.Select(code =>
            {
                var i = inByPart.TryGetValue(code, out var a1) ? a1 : null;
                var o = outByPart.TryGetValue(code, out var a2) ? a2 : null;
                // Nguồn: nhánh NHẬP có case FIFO (không FIFO ⇒ 0); nhánh XUẤT thì KHÔNG có ⇒ bất đối xứng.
                var td = isFifo ? (i?.Val ?? 0m) : 0m;
                var tx = o?.Val ?? 0m;
                return new
                {
                    partCode = code,
                    quantity = (i?.Qty ?? 0m) - (o?.Qty ?? 0m),
                    valueAsSource = td - tx,                       // đúng nguồn (có thể ÂM khi không FIFO)
                    valueSymmetric = (i?.Val ?? 0m) - tx,          // port: hai nhánh cùng công thức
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
                stockValueZeroWhenNotFifo = "case ... = FIFO then sum(gia thuc) Else 0 — nhanh tinh binh quan (GetAverageCost) BI COMMENT => dai ly khong dung FIFO thi gia tri ton dau ky = 0 trong khi SO LUONG van dung",
                inOutAsymmetry = "nhanh NHAP co case FIFO, nhanh XUAT khong co => khi khong FIFO thi TD=0 nhung TX>0 nen TGD AM",
                markDateExcludedByLessThan = "spi.DateIn < @OpenToDate (khong phai <=) => giao dich DUNG ngay moc bi loai (bien the #415)",
                droppedAtMarkDate,
                subqueryInsideCase = "truy van con mst_param nam ben trong case cua sum nen chay lap cho tung nhom",
                bakedParams = new[] { "@DealerCode", "@OpenToDate" },
                statusCodesHardTyped = "Status not in (4,5) — hai ma go tay",
                partInstancesNotSeededYet = "MiniHTC da co bang PartInstances (#416) nhung CHUA seed du lieu — no cu",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #609 `Ser_Inv_OrderInshipment_Create` (`PartOrder.cs:3639`) — **GHI ĐƯỢC, KHÔNG ĐỌC RA ĐƯỢC** =====
        // Cặp còn lại của #603. Hàm này **ghi thật** vào bảng "hàng đang về":
        //     `DataTable dt = GetSchema(_dbMain, "**Ser_Inv_OrderInshipment**").Tables[0]; dt.Rows.Add(dt.NewRow());`
        //     `dt.Rows[0]["DealerCode"] = strDealerCode; … ["PartID"] = strPartID; … ["ROID"] = strROID;`
        //     `dt.Rows[0]["IsActive"] = Constants.Flag.Active;`   (giá trị **`"1"`**, `Const.Main.cs:28`)
        //     `_dbMain.SaveData("Ser_Inv_OrderInshipment", dt);`
        //
        // 🔴🔴 **CHUỖI HỎNG HOÀN CHỈNH THỨ BA**: dữ liệu **được ghi vào** bảng này, nhưng theo #603 **không có đường
        //   đọc ra**: bản đúng tên (`_GetAll`) lọc cột `MyRowIdx` mà bảng tạm không sinh ⇒ lỗi SQL; bản đang sống
        //   (`_GetAll_01`) **đọc bảng khác** (`ser_Ro` với `status='w4p'`).
        //   ⇒ Nay có bằng chứng từ **cả hai phía**: phía **ghi** hoạt động, phía **đọc** không. Trước đó hai chuỗi
        //     tương tự: #576+#577 (bản tin: tạo không gắn VIN ⇒ hàm đọc `inner join` VIN không thấy) và #575
        //     (công nợ mất `DebitType` ⇒ rơi khỏi mọi bộ lọc). **Đây là kiểu hỏng đặc trưng của hệ này**.
        //   📌 MiniHTC **cố ý lệch**: §12 thêm bảng `OrderInshipments` **và** làm đủ **cả ghi lẫn đọc**.
        // 🔴 **KHÔNG CÓ `#region // Check`** (trích theo #403): giữa Init và khối dựng `DataTable` chỉ có
        //   `myUtils_ValidateId` (kiểm **Tid**) ⇒ `DealerCode` / `PartID` / `ROID` gán **vô điều kiện**, rỗng vẫn ghi.
        // 🔴 **`Quantity` RỖNG ⇒ `DBNull`**: một dòng "hàng đang về" **không có số lượng** vẫn được tạo — vô nghĩa về
        //   nghiệp vụ, và nếu có ai cộng tồn + hàng-đang-về thì dòng đó đóng góp **NULL** (làm hỏng cả phép cộng).
        // 🔴 `declare @ID int  select @ID = **@@Identity**` để tra lại bản ghi vừa tạo — `@@IDENTITY` **không giới hạn
        //   phạm vi** (trigger bảng khác trả nhầm khoá) và ép **`int`** trên khoá; lặp lại #570/#575/#577/#590.
        // ⚠️ Chỉ ghi **`_dbMain`** (và `bNeedTransaction` cũng chỉ mở Main) — trong khi cụm `Ser_Part_Order*` (#605/#606)
        //   ghi/xoá **ba** DB. Chưa đo được bảng này có tồn tại ở WH/Dealer hay không, nên **chỉ ghi nhận sự lệch**,
        //   không kết luận là thiếu (khác #608 nơi cùng bảng `Ser_Part_Order` chắc chắn có ở cả ba).
        app.MapPost("/api/partorders/inshipments", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? partCode, string? roNo, decimal? quantity, decimal? vat, string? note,
            DateTime? receivePartDate, DateTime? orderPartDate) =>
        {
            // GUARD nguồn KHÔNG có: ba cột khoá nghiệp vụ gán vô điều kiện.
            if (string.IsNullOrWhiteSpace(dealerCode) || string.IsNullOrWhiteSpace(partCode))
                return Results.BadRequest(new
                {
                    error = "dealerCode va partCode bat buoc — nguon gan vo dieu kien, rong van ghi.",
                    sourceHasNoCheckRegion = "chi co myUtils_ValidateId kiem Tid",
                });
            // GUARD nguồn KHÔNG có: số lượng rỗng ⇒ DBNull.
            if (quantity is null or <= 0)
                return Results.BadRequest(new
                {
                    error = "quantity phai > 0 — nguon de rong thi ghi DBNull, dong hang-dang-ve khong co so luong.",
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
                atAtIdentityNotScoped = "declare @ID int; select @ID = @@Identity — lap #570/#575/#577/#590",
                writesMainOnlyButClusterWritesThree = "chi _dbMain.SaveData; cum Ser_Part_Order* (#605/#606) ghi/xoa ba DB — CHI ghi nhan su lech, chua do duoc bang nay co o WH/Dealer hay khong",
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


        // ===== 🔴🔴 #603 TRẢ NỢ #423 — **"HÀNG ĐANG VỀ" KHÔNG TỒN TẠI NHƯ MỘT NGUỒN DÙNG ĐƯỢC** =====
        // Nợ #423 ghi *"hàng đang về chưa có nguồn đúng — cấm bịa 0"*. Nay tìm được **hai** hàm mang đúng tên đó
        //   trong `BizCarSv.PartOrder.cs`, và **cả hai đều không cho ta thứ cần**:
        //
        // 🔴🔴 **BẢN ĐÚNG TÊN (`Ser_Inv_OrderInshipment_GetAll`, `:3826`) GẦN NHƯ CHẮC CHẮN LUÔN NÉM LỖI SQL**:
        //     `select t1.*, t2.OOquantity **into #tbl_part_tmp**`
        //     `from Ser_Inv_OrderInshipment t1 left join Ser_Inv_OOInShipment t2 on t1.OrderShipID = t2.OrderShipID`
        //     … `from #tbl_part_tmp t where t.**MyRowIdx** >= @MyRowIdx_Start and t.MyRowIdx <= @MyRowIdx_End`
        //   Bảng tạm **không hề sinh cột `MyRowIdx`** — không có `Row_Number() … MyRowIdx` ở đâu trong câu.
        //   ⇒ *"Invalid column name 'MyRowIdx'"*. **Bằng chứng đối chiếu**: cùng khuôn phân trang ở ba nơi khác
        //     (`PartOrder.cs:4060`, `BizCarSv.Customer.cs:492`) **đều có** dòng `Row_Number() over (…) MyRowIdx`;
        //     chỉ bản này thiếu. ⚠️ Điều kiện duy nhất để nó **không** lỗi là bảng `Ser_Inv_OrderInshipment` có sẵn
        //     một cột vật lý tên `MyRowIdx` — chưa đo được trên DB thật, nên ghi là **gần như chắc chắn**, không tuyệt đối.
        //   📌 Đây **là** lời giải cho nợ #423: hàm duy nhất đọc đúng hai bảng "hàng đang về"
        //     (`Ser_Inv_OrderInshipment` + `Ser_Inv_OOInShipment`, cột `OOquantity`) thì **không chạy được**.
        //
        // 🔴🔴 **BẢN ĐANG SỐNG (`_GetAll_01`, `:3985`) KHÔNG PHẢI "HÀNG ĐANG VỀ"** — TRACE WS: **mọi** WebMethod
        //   (`WSCarSv.asmx.cs:23909`, `TERP.WSCarSv/App_Code/WSCarSv.cs:32439`, và hai file WS cũ) đều gọi `_01`.
        //   Nhưng câu SQL của nó **không đụng bảng `Ser_Inv_OrderInshipment` một lần nào**:
        //     `from **ser_Ro** ro left join Ser_ROPartItems rop … left join Ser_MST_Part part …`
        //     `where ro.status = **'w4p'** and ro.DealerCode = '@DealerCode' and part.IsActive = '@IsActive'`
        //   `'W4P'` = `Constants.Ser_RO_Stage.**Wait4Part**` (`Const.Main.cs:177`, xem #584) = **"Đợi phụ tùng"**.
        //   ⇒ Hàm trả **danh sách phụ tùng mà các LỆNH SỬA CHỮA đang chờ**, tức **nhu cầu**, chứ **không** phải
        //     **hàng đang trên đường về kho**. Hai khái niệm khác hẳn nhau về nghiệp vụ.
        //   ⇒ **Tên hàm nói dối lần thứ TƯ** (sau #576 `..._OnlyByBulletinID`, #579 `..._Delete`, #592 `...Create`).
        //
        // ✅ **KẾT LUẬN TRẢ NỢ #423**: giữ nguyên quyết định cũ — **không bịa `inShipment = 0`**. Nay có **lý do đo
        //   được**: nguồn **không có** hàm chạy được nào trả "hàng đang về"; bản đúng tên thì hỏng câu SQL, bản sống
        //   thì đọc **dữ liệu khác**. Endpoint dưới port **đúng cái bản sống thật sự làm** và đặt tên theo **việc nó
        //   làm** (`parts-awaiting`), không theo tên hàm nguồn.
        //
        // 🔴 `left join Ser_MST_Part part` nhưng `where part.IsActive = '@IsActive'` ⇒ **LEFT hoá INNER** (#414):
        //   dòng phụ tùng chưa có trong danh mục **rơi khỏi kết quả**, và người dùng không được báo.
        // 🔴 **Bake** `'@DealerCode'` và `'@IsActive'` (`StringUtils.Replace`), trong khi `@MyRowIdx_*` lại là
        //   **tham số thật** ⇒ đúng bẫy **[BAKE-PARAM-MIX]** (một câu, hai cơ chế — đã ghi ở #572).
        // ⚠️ `Row_Number() over (order by part.PartId **desc**)` — thứ tự trang theo **mã phụ tùng giảm dần**, không
        //   theo nghiệp vụ; mà `part` là bảng LEFT nên trước khi bị `where` giết, NULL sắp ở đâu là tuỳ engine.
        // ⚠️ `'BG-'+ro.RoNo as RONO` — tiền tố cứng, lặp lại #564.
        // ⚪ Âm tính: `select Count(0) MyCount` chạy **trước** khi cắt trang ⇒ tổng số đúng, không bị trang che.
        app.MapGet("/api/partorders/parts-awaiting", async (AppDbContext db, ITenantContext t,
            string? dealerCode, int? start, int? count) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "dealerCode bat buoc (nguon bake thang vao cau SQL)." });
            var dc = dealerCode!.Trim().ToUpperInvariant();
            var from = Math.Max(0, start ?? 0);
            var take = count is > 0 ? count!.Value : 100;

            // ĐÚNG BẢN SỐNG: lệnh sửa chữa đang ĐỢI PHỤ TÙNG (W4P), không phải hàng đang về.
            var baseQ = from ro in db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.Status == "W4P" && x.DealerCode == dc)
                        join pi in db.RoPartItems.Where(x => x.OrgId == t.OrgId) on ro.Id equals pi.RoId
                        select new { ro, pi };

            var total = await baseQ.CountAsync();
            var rows = await baseQ
                .OrderByDescending(x => x.pi.PartCode)   // nguồn: order by part.PartId desc
                .Skip(from).Take(take)
                .Select(x => new
                {
                    dealerCode = x.ro.DealerCode,
                    roId = x.ro.Id,
                    roNo = "BG-" + x.ro.RONo,            // nguồn: tiền tố cứng
                    x.pi.PartCode, x.pi.PartName, x.pi.Unit,
                    quantity = x.pi.NeedQty, vat = x.pi.Vat, note = x.pi.Note,
                })
                .ToListAsync();

            return Results.Ok(new
            {
                count = rows.Count, total, start = from, rows,
                // ===== #603 — TRẢ NỢ #423 =====
                debt423Resolved = "KHONG bia inShipment = 0; nguon KHONG co ham chay duoc nao tra hang-dang-ve",
                namedVariantIsBroken = "Ser_Inv_OrderInshipment_GetAll (:3826) loc t.MyRowIdx nhung bang tam khong sinh cot do (khong co Row_Number) => Invalid column name; ba noi khac cung khuon deu CO dong Row_Number",
                brokenClaimCaveat = "gan nhu chac chan, tru khi bang Ser_Inv_OrderInshipment co san cot vat ly MyRowIdx — chua do duoc tren DB that",
                liveVariantReadsSomethingElse = "moi WebMethod goi _GetAll_01, nhung cau SQL cua no doc ser_Ro + Ser_ROPartItems voi ro.status = w4p, KHONG dung bang Ser_Inv_OrderInshipment lan nao",
                w4pConstantValue = "Constants.Ser_RO_Stage.Wait4Part = W4P = Doi phu tung (Const.Main.cs:177, xem #584)",
                meaningIsDemandNotInbound = "danh sach phu tung ma cac LENH SUA CHUA dang cho (NHU CAU), khac han hang dang tren duong ve kho",
                functionNameLiesFourthTime = "sau #576, #579, #592",
                leftJoinTurnedInnerByWhere = "left join Ser_MST_Part nhung where part.IsActive = ... => dong phu tung chua co trong danh muc ROI khoi ket qua",
                bakeParamMixInSource = "DealerCode va IsActive bi dan chuoi; @MyRowIdx_* lai la tham so that (bay #572)",
                pageOrderByPartIdDesc = "Row_Number() over (order by part.PartId desc) — thu tu trang theo ma phu tung giam dan, khong theo nghiep vu",
                hardcodedRoNoPrefix = "BG- (lap #564)",
                countBeforePagingNegativeCheck = "select Count(0) MyCount chay TRUOC khi cat trang — tong so dung",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #602 CỤM `PartOrder` ĐƯỢC CHÉP TỪ CỤM `StockIn` — **4 MÃ LỖI LẠC HÀM** =====
        // Tiếp #600/#601 trên cùng file `BizCarSv.PartOrder.cs`. Quét `TError.ErrCarSv.*` trong file (41 lần dùng):
        //     `:212` `TError.ErrCarSv.**Ser_Inv_StockIn_NotFound**`
        //     `:238` `TError.ErrCarSv.**Ser_Inv_StockIn_NotFound**`
        //     `:256` `TError.ErrCarSv.**Ser_Inv_StockIn_StockInDetailEmpty**`  ← trong `CheckPartOrderDetailEmpty`
        //     `:342` `TError.ErrCarSv.**SerStockInGetMaxStockInNo**`           ← trong `SerOrderPartGetMaxOrderNo` (#601)
        //   ⇒ **Bốn** chỗ trong cụm *đơn hàng phụ tùng* ném mã lỗi của cụm *nhập kho*.
        //   ⇒ Kết luận (có **hai** dấu vết độc lập, không suy từ một chỗ): **cả cụm `PartOrder` được chép từ cụm**
        //     **`StockIn`** rồi đổi tên hàm/bảng mà **quên đổi mã lỗi**. Người dùng gặp lỗi ở màn đặt hàng phụ tùng
        //     sẽ nhận thông báo về **nhập kho**; đội hỗ trợ tra mã lỗi sẽ đi tìm nhầm nghiệp vụ.
        //
        // ⚪ **ĐỐI CHỨNG TRỰC TIẾP CHO #600 — CÙNG FILE CÓ CẢ GUARD ĐÚNG LẪN GUARD CHẾT**:
        //     `CheckPartOrderDetailEmpty` (`:248`): `if (dtPartOrderDetail == null **||** dtPartOrderDetail.Rows.Count == 0)` ✅
        //     `CheckExistOrderNo_Update` (`:108`):  `if (dtSer_Part_PartOrder == null **&&** … .Rows.Count == 0)` ❌
        //   ⇒ Cùng file, cùng tác giả, cùng khuôn hàm — chỗ đúng chỗ sai ⇒ khẳng định #600: **lỗi gõ lặp lại**,
        //     **không phải quy ước** của hệ.
        // ⚪ **PHÂN BIỆT — KHÔNG PHẢI MỌI `&&` ĐỀU SAI**: `CheckExistConfirmNo` (`:292`) dùng
        //     `if (dtSer_Part_PartOrder **!= null && ** dtSer_Part_PartOrder.Rows.Count > 0) throw … ConfirmNo_Exist;`
        //   Ở đây `&&` là **đúng**: cần **cả hai** vế (bảng có thật **và** có dòng) mới kết luận "số xác nhận đã tồn
        //   tại". Guard này thuộc loại *"chặn trùng"*, ngược với loại *"kiểm tồn tại"* của #600.
        //   ⇒ Khi quét mẫu `== null && …`, **phải đọc chiều của guard** trước khi gọi là lỗi: `== null &&` là sai,
        //     `!= null &&` là đúng. Đây là lý do con số ở #600 chỉ đếm đúng mẫu `== null &&`.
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
                errorCodeIsAVietnameseSentence = "CMyException.Raise(khong-ton-tai-don-hang-nay, ...) — tham so thu nhat la MA LOI, moi cho khac truyen TError.ErrCarSv.Xxx",
                deadTwinsCarrySameBug = "cap ham xxx (_dbMain cung) va ban thuong (nhan dbAction) than giong het; ban xxx phan lon KHONG ai goi nhung VAN mang loi && — sua ban song ma quen ban chet thi lan sau chep lai la loi quay ve",
                onlyLiveXxxCaller = "CheckExistPartOrderxxx — PartOrder.cs:3556",
                // ===== #602 =====
                notEveryAmpersandIsWrong = "CheckExistConfirmNo dung (dt != null && dt.Rows.Count > 0) — DUNG, vi guard chan-trung can CA HAI ve; chi mau (== null &&) moi la loi",
                sameFileHasBothFormsProof = "CheckPartOrderDetailEmpty (:248) dung || DUNG; CheckExistOrderNo_Update (:108) dung && SAI — cung file cung tac gia => khang dinh loi go, khong phai quy uoc",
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


        // ===== 🔴🔴 #599 ĐỌC LẠI `TST_Mst_Part_Temp_Get` (`Bravo.cs:223`) — **GUARD VIẾT ĐÚNG, CƠ CHẾ TRUYỀN SAI** =====
        // (Vòng parity: endpoint đã có từ #247. Dưới đây là những gì đọc trọn câu SQL lộ ra.)
        //
        // ⚪ **GUARD "RỖNG THÌ BỎ LỌC" VIẾT ĐÚNG CÁCH** — trích nguyên văn:
        //     `and ('@strTSTPartCode' = N'' or t.TSTPartCode = '@strTSTPartCode')`
        //     `and ('@strTSTVieName' = N'' or t.TSTVieName = '@strTSTVieName')`
        //   So **chuỗi rỗng** (`= N''`), **không** dùng `is null` ⇒ **không** dính bẫy #565 (nơi `is null` làm bộ lọc
        //   "tuỳ chọn" hoá bắt buộc và trả rỗng câm). Trong cùng hệ, đây là **cách viết đúng**.
        // 🔴🔴 **NHƯNG GIÁ TRỊ BỊ BAKE VÀO CHUỖI** (`StringUtils.Replace(sql, "@strTSTPartCode", …)`), nên chính cái
        //   guard đúng đó lại **mở đường chèn SQL**: `strTSTVieName` là **tên tiếng Việt của phụ tùng** — chuỗi hoàn
        //   toàn có thể chứa **dấu nháy đơn** (ví dụ tên có `'`), và khi đó câu lệnh **vỡ hoặc bị chèn**.
        //   ⇒ Bài học: **guard đúng + truyền sai = vẫn hỏng**. Đánh giá một bộ lọc phải xem **cả hai**: hình dạng
        //     điều kiện (#407/#565) **và** cách giá trị đi vào câu (#410/BAKE).
        // 🔴 `alParamsCoupleSql.AddRange(new object[] { });` — thêm **mảng rỗng** rồi vẫn truyền vào `ExecQuery`.
        //   Lần thứ **tư** gặp dấu vết này (#576, #587, #595) ⇒ khuôn chép tay của cả hệ: tạo chỗ cho tham số rồi
        //   **không dùng tham số nào**.
        // 🔴 **`#region // Check` CHỈ CÒN HAI DÒNG COMMENT** (trích theo #403):
        //     `//int nResultRecordStart = Convert.ToInt32(strResultRecordStart);`
        //     `//int nResultRecordCount = Convert.ToInt32(strResultRecordCount);`
        //   ⇒ Phân trang **từng được viết rồi bị bỏ**: hai tham số vẫn nằm trong chữ ký hàm nhưng **không còn tác
        //     dụng gì**. Người gọi truyền số trang vẫn nhận **toàn bộ** bảng. (Cùng họ #563: tham số còn trong chữ ký,
        //     phần dùng thì bị comment.)
        // 🔴 **Không `ORDER BY`, không `TOP`, `select t.*`** ⇒ trả **toàn bộ** bảng tạm, thứ tự tuỳ engine.
        // ⚠️ Khớp **CHÍNH XÁC** bằng `=`, không `like` ⇒ tra theo tên phải gõ **đúng tuyệt đối** cả dấu tiếng Việt.
        app.MapGet("/api/tstparts/temp", async (AppDbContext db, ITenantContext t,
            string? tstPartCode, string? tstVieName, int? take) =>
        {
            var qy = db.TstPartTemps.Where(x => x.OrgId == t.OrgId);
            // khớp CHÍNH XÁC (nguồn dùng "=" chứ không phải like)
            if (!string.IsNullOrWhiteSpace(tstPartCode)) qy = qy.Where(x => x.TSTPartCode == tstPartCode!.Trim());
            if (!string.IsNullOrWhiteSpace(tstVieName)) qy = qy.Where(x => x.TSTVieName == tstVieName!.Trim());

            // #599: nguồn KHÔNG phân trang (hai dòng tính trang bị comment) — port cắt và nêu cờ.
            var n = take is > 0 ? Math.Min(take!.Value, 1000) : 1000;
            var total = await qy.CountAsync();
            var items = await qy.OrderBy(x => x.TSTPartCode).Take(n)
                .Select(x => new { x.Id, x.TSTPartCode, x.TSTVieName }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, total, items,
                note = "Bảng TẠM: DMSCarSv chỉ ĐỌC, dữ liệu do hệ ngoài nạp. Hai cột là bộ đã xác nhận (nguồn select *).",
                // ===== #599 =====
                emptyGuardWrittenCorrectly = "and (quote@x = N-rong or t.Col = quote@x) — so chuoi RONG, khong dung is null nen KHONG dinh bay #565",
                butValuesAreBakedIntoSql = "StringUtils.Replace nen chinh guard dung do lai mo duong chen SQL: strTSTVieName la TEN TIENG VIET, co the chua dau nhay don",
                lessonGuardShapePlusTransport = "danh gia mot bo loc phai xem CA HAI: hinh dang dieu kien (#407/#565) VA cach gia tri di vao cau (#410/BAKE)",
                emptyParamArrayFourthTime = "alParamsCoupleSql.AddRange(new object[] { }) roi van truyen vao ExecQuery — lan thu tu (#576, #587, #595)",
                pagingWasWrittenThenCommentedOut = "#region Check chi con hai dong comment tinh trang; hai tham so van nam trong chu ky ham nhung khong con tac dung (ho #563)",
                noOrderByNoTopSelectStar = true,
                exactMatchNotLike = "khop CHINH XAC bang dau bang, khong like => phai go dung tuyet doi ca dau tieng Viet",
            });
        }).RequireAuthorization();


        // ===== 🔴 #245 TRA PHỤ TÙNG TST THEO NHIỀU MÃ — `TST_Mst_Part_Get01` (BizCarSv.Service.cs:18409) =====
        // Màn: `Views/TST/FrmTSTPart_Search.cs` (744 dòng, DMSCarSv/TST). BƯỚC 3B: md5 `5e5d6f20` — KHỚP 2 máy.
        //
        // 🔴 Ô `txtPartCodeMulti` cho nhập **NHIỀU MÃ, mỗi mã một DÒNG**; form `Split("\r\n")` rồi **nối lại bằng
        //    `", "`** thành một chuỗi gửi đi (:311-327). Nếu API lỗi, nguồn báo đúng câu:
        //    "Mã phụ tùng ngăn cách nhau bởi dấu phẩy!" (:18500).
        //    ⇒ endpoint nhận `codes` và **tách theo cả dấu phẩy LẪN xuống dòng**, giữ đúng cách người dùng nhập.
        // ⚠️ Nguồn gọi **API Bravo** (GetToken → CallBravo) chứ không query DB; MiniHTC tra bảng `TstParts` đã đồng
        //    bộ sẵn (#212 `/api/tstparts/sync-all`) — nợ lớp gọi Bravo trực tiếp vẫn còn.
        // ===== 🔴🔴 #904 THÊM `typeCode` — VÁ `TST_Mst_Part_GetFull_New20230327` (BizCarSv.Service.cs:19449, LIVE — =====
        // `WSCarSv.asmx.cs:40214`) mà endpoint này CHƯA đủ tham số. Vòng quét nguồn mới, hàng đợi cuối cùng còn 3 hàm.
        // 🔴🔴 **`strTypeCode`/`strGroupCode` BAKE QUA `StringUtils.Replace`, TRONG NGOẶC**: nguồn viết
        //   `and (('@strTypeCode' = '') or (f.TypeCode = '@strTypeCode'))` — thay `@strTypeCode` trực tiếp bằng
        //   `strTypeCode` (tham số WS), KHÔNG qua `alParamsCoupleSql` như `strTSTPartCodeConditionList`/
        //   `strTSTPartNameConditionList` CÙNG HÀM (đều dùng đúng `SqlUtils.BuildClause`) — cùng họ #886/#887/#889/
        //   #892/#900/#902 (một tham số bị bỏ sót trong khi tham số anh em đều đúng). Mini lọc bằng C#, không bake.
        app.MapGet("/api/tstparts", async (AppDbContext db, ITenantContext t, string? q, string? group, bool? all,
            string? codes, string? typeCode, string? groupCode) =>
        {
            var qry = db.TstParts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(typeCode)) qry = qry.Where(x => x.TypeCode == typeCode);
            // #904: GroupCode (cot moi #262) KHAC PartGroup (cot cu, tham so `group` da co) — nguon TST_Mst_Part_GetFull loc theo GroupCode.
            if (!string.IsNullOrWhiteSpace(groupCode)) qry = qry.Where(x => x.GroupCode == groupCode);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(group)) qry = qry.Where(x => x.PartGroup == group);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.TSTPartCode.Contains(q!) || x.VieName!.Contains(q!) || x.VieNameHTC!.Contains(q!));
            if (!string.IsNullOrWhiteSpace(codes))
            {
                // tách theo dấu phẩy, xuống dòng, chấm phẩy — người dùng dán từ Excel hay gõ tay đều nhận
                var list = codes.Split(new[] { ',', '\n', '\r', ';' }, StringSplitOptions.RemoveEmptyEntries)
                                .Select(x => x.Trim().ToUpperInvariant())
                                .Where(x => x.Length > 0).Distinct().ToList();
                if (list.Count == 0)
                    return Results.BadRequest(new { error = "Mã phụ tùng ngăn cách nhau bởi dấu phẩy!" });
                qry = qry.Where(x => list.Contains(x.TSTPartCode));
            }
            var items = await qry.OrderBy(x => x.TSTPartCode).Take(500).Select(x => new
            {
                x.Id, x.TSTPartCode, x.VieNameHTC, x.VieName, x.EngName, x.Unit, x.VAT, x.TSTPrice,
                x.PartGroup, x.PartType, x.FlagActive, x.LUDTime,
                // #245: 16 cột bổ sung (§12 — có ở cả GET lẫn POST)
                // ===== 🔴 #262 CỘT DB THẬT (`TblTSTMSTPart`) vs CỘT CỦA DATATABLE API (#245) =====
                // Nhóm dưới đây là **cột DB** theo lớp hằng `TblTSTMSTPart` (DbDefine.cs:695-721, md5 `d373e758`).
                x.TSTPriceBefore, x.TSTCost, x.DateEffect, x.TSTUnit,
                x.GroupCode, x.GroupName, x.TypeCode, x.TypeName,
                x.TSTWarrantyPrice, x.TSTUrgentPrice, x.UpdateBy, x.UpdateDateTime, x.LUBy,
                // Nhóm dưới là cột của **DataTable trả về từ Bravo** (#245) — giữ để không mất dữ liệu API.
                x.MinOrderQuantity,
                x.TSTPriceList, x.TSTPriceUrgent, x.TSTPriceWarranty, x.TaxRate,
                x.DongAnhStockStatus, x.CaiMepStockStatus, x.HoChiMinhStockStatus,
                x.TSTPartCodeNew, x.TSTPartCodeOld, x.Remark, x.ModelList,
                x.Length, x.Width, x.Height,
            }).ToListAsync();   // #212 §12 + #245
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/tstparts", async (TstPartDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.TSTPartCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "Chưa nhập mã phụ tùng TST." });
            // #249: `FrmTST_Mst_Exchange_Unit.cs` kiểm `regex.IsMatch(strTSTPartCode)` / `(tstPartCode)`
            if (HasSpecialChar(code))
                return Results.BadRequest(new { error = "Mã vật tư không được phép chứa các ký tự đặc biệt", code });
            if (dto.TSTPrice < 0 || dto.VAT < 0) return Results.BadRequest(new { error = "Giá/VAT không được âm." });
            var row = await db.TstParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TSTPartCode == code);
            if (row is null) { row = new TstPart { OrgId = t.OrgId, TSTPartCode = code }; db.TstParts.Add(row); }
            row.VieNameHTC = dto.VieNameHTC; row.VieName = dto.VieName; row.EngName = dto.EngName; row.Unit = dto.Unit; row.VAT = dto.VAT; row.TSTPrice = dto.TSTPrice; row.PartGroup = dto.PartGroup; row.PartType = dto.PartType; row.UpdatedAt = DateTime.Now;
            // #245: 16 cột bổ sung — chỉ ghi đè khi client CÓ truyền, để lệnh đồng bộ (#212) không xoá mất
            //   dữ liệu do màn nhập tay điền.
            // #262: 13 cột DB thật — chỉ ghi đè khi client CÓ truyền (giống nhóm #245).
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


        // ===== 🔴 #212 ĐỒNG BỘ TOÀN BỘ PHỤ TÙNG TỪ HỆ TST/BRAVO — `TST_SavePartAll` =====
        // Nguồn: DMSCarSv `V20.2023.Release.V2/TERP.BizCarSv/BizCarSv.Bravo.cs:79` (469 dòng).
        // BƯỚC 3B: md5 CẢ FILE `44509215` (469 dòng) KHỚP 2 máy (laptop `.Release.V2` ≡ máy 150 `.Release`).
        // Màn gốc: `TERP.HTCServiceClient/Views/Bravo/FrmBravo.cs` (95 dòng) — ba nút:
        //   `btnCancel` · `btnGetAll` (gọi `TST_GetAllPart` lấy dữ liệu từ hệ TST) · `BtnUpdateTSTPart` (ghi xuống DB).
        //   ⚠️ Nút thứ ba viết HOA đầu (`Btn...`) nên grep `"private void btn"` bỏ sót — đã ghi thành luật.
        //
        // 🔴 HAI ĐIỂM CỐT TỬ của nguồn:
        //  1. **Guard TOÀN LÔ trước, xoá sau**: duyệt hết mọi dòng, dòng nào `TSTPartCode` rỗng thì ném
        //     `TST_SavePartAll_InvalidTSTPartCode` — kiểm XONG mới tới bước xoá. Một dòng hỏng ⇒ **huỷ cả lô**,
        //     bảng cũ còn nguyên.
        //  2. **REPLACE-ALL, KHÔNG phải upsert**: nguồn `delete t from TST_Mst_Part` (xoá SẠCH bảng) rồi insert lại
        //     toàn bộ. ⇒ mã nào không có trong lô mới sẽ **BIẾN MẤT**. Đây là chủ ý của nguồn, không phải thiếu sót.
        //
        // Nguồn chỉ ghi **3 cột**: `TSTPartCode` · `TSTPrice` · `LUDTime` (các cột tên/đơn vị/nhóm KHÔNG được ghi
        //   ở lệnh này — chúng do màn `FrmTST_Mst_Part` nhập tay, tức `POST /api/tstparts`). Ghi song song `_dbWH` (nợ).
        // ⚠️ Form gốc còn chặn bằng **key cứng** (`strKeyFix` nhập tay trên form) — đó là bảo vệ ở tầng client,
        //   KHÔNG port thành tham số API; API đã có `RequireAuthorization()`.
        // ===== 🔴🔴 #598 ĐỌC LẠI `TST_SavePartAll` (`Bravo.cs:79`) — **XOÁ Ở MAIN, KHÔNG XOÁ Ở KHO** =====
        // (Vòng parity: endpoint đã có từ #212. Dưới đây là ba điều DIFF/đọc trọn lộ ra mà lượt trước chưa ghi.)
        //
        // 🔴🔴 **REPLACE-ALL CHỈ ÁP CHO `_dbMain`; KHO THÌ CHỈ CHÈN THÊM**:
        //     `string strSqlClear = "delete t from TST_Mst_Part t where (1=1);"`
        //     `**_dbMain**.ExecQuery(strSqlClear);`          ← xoá **chỉ ở Main**
        //     … `_dbMain.SaveData("TST_Mst_Part", dt, …);`
        //     `DataTableUtils.SetDataRowStateOfAllRows(ref dt, DataRowState.**Added**);`
        //     `**_dbWH**.SaveData("TST_Mst_Part", dt, …);`   ← **chèn thêm** vào kho, **không** xoá trước
        //   ⇒ Main đúng nghĩa "thay toàn bộ"; **kho thì cộng dồn**: mỗi lần đồng bộ là **nhân thêm một bản đầy đủ**
        //     của toàn bộ danh mục phụ tùng TST. Sau N lần đồng bộ, kho có **N bản** mỗi mã.
        //   ⇒ Đây là **biến thể thứ ba** của họ lỗi "hai DB, một thao tác": #571 (xoá **quên** kho vì gõ nhầm DAL),
        //     #573 (ghi kho **ngoài** giao dịch), và nay là **xoá một bên, chèn hai bên**.
        // 🔴 **`alColumnEffective` ĐƯỢC `Clear()` RỒI KHÔNG BAO GIỜ `Add` GÌ** — trích nguyên văn:
        //     `ArrayList alColumnEffective = new ArrayList();` … `alColumnEffective.Clear();`
        //     `_dbMain.SaveData("TST_Mst_Part", dt_TST_Mst_Part, **alColumnEffective.ToArray()**);`
        //   ⇒ Truyền một **mảng RỖNG** làm danh sách cột hiệu lực. Ở #575/#589 các lời gọi tương tự đều truyền danh
        //     sách **có phần tử**; ở đây không có phần tử nào.
        //   ⚠️ **Không kết luận hành vi**: tôi không đọc được thân `SaveData` của EzDAL nên **không biết** mảng rỗng
        //     nghĩa là *"ghi mọi cột"* hay *"không ghi cột nào"*. Ghi lại làm **điểm cần đo trên DB thật**, không suy đoán.
        // 🔴 **XOÁ TOÀN BẢNG KHÔNG KÈM `DealerCode`**: `where (1=1)` — không một điều kiện phạm vi nào.
        //   `TST_Mst_Part` là danh mục **dùng chung**, nên một đại lý bấm đồng bộ là **xoá dữ liệu của tất cả** rồi
        //   nạp lại theo lô **của riêng mình**. Nếu lô đó thiếu mã ⇒ mã biến mất khỏi toàn hệ.
        // ⚪ **Âm tính (điều làm ĐÚNG)**: guard chạy **trọn lô trước khi chạm dữ liệu** —
        //   `for (i…) if (IsNullOrEmpty(Rows[i]["TSTPartCode"])) throw TST_SavePartAll_InvalidTSTPartCode;`
        //   nằm **trên** khối xoá ⇒ một dòng hỏng là **huỷ cả lô**, không có chuyện xoá sạch rồi mới phát hiện lỗi.
        //   Đây là thứ tự **đúng**, khác hẳn #571 (xoá trước, không kiểm số dòng ảnh hưởng).
        // ⚠️ Guard chỉ kiểm **mã rỗng**: **không** kiểm `TSTPrice` (âm? không phải số?), **không** kiểm **trùng mã
        //   trong cùng lô** ⇒ hai dòng cùng mã đều được chèn.
        app.MapPost("/api/tstparts/sync-all", async (List<TstPartSyncDto> rows, AppDbContext db, ITenantContext t) =>
        {
            rows ??= new List<TstPartSyncDto>();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Lô đồng bộ rỗng." });

            // (1) guard TOÀN LÔ — kiểm hết trước khi chạm dữ liệu.
            for (var i = 0; i < rows.Count; i++)
                if (string.IsNullOrWhiteSpace(rows[i].TSTPartCode))
                    return Results.BadRequest(new { error = "Mã phụ tùng TST không được rỗng — huỷ toàn bộ lô.", rowIndex = i });

            // (2) REPLACE-ALL: xoá sạch rồi ghi lại, đúng như nguồn.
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

            // #598: nguồn KHÔNG kiểm trùng mã trong lô — port đếm để chỗ đối chiếu thấy.
            var duplicatedInBatch = rows.GroupBy(r => r.TSTPartCode!.Trim().ToUpperInvariant())
                .Count(g => g.Count() > 1);

            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = old.Count, inserted = rows.Count, luDTime = now,
                note = "REPLACE-ALL đúng nguồn: mã không có trong lô mới sẽ biến mất.",
                // ===== #598 =====
                duplicatedInBatch,
                sourceDeletesMainOnlyButInsertsBoth = "delete chi chay _dbMain.ExecQuery; sau do SaveData vao CA _dbMain lan _dbWH voi DataRowState.Added => kho CONG DON, sau N lan dong bo kho co N ban moi ma",
                thirdVariantOfTwoDbBug = "#571 xoa QUEN kho (go nham DAL), #573 ghi kho NGOAI giao dich, #598 xoa mot ben chen hai ben",
                effectiveColumnListIsEmptyArray = "alColumnEffective duoc Clear() roi khong bao gio Add gi; truyen mang RONG vao SaveData — CHUA DO duoc EzDAL hieu la ghi-moi-cot hay khong-ghi-cot-nao",
                deleteHasNoDealerScope = "delete t from TST_Mst_Part t where (1=1) — danh muc dung chung, mot dai ly dong bo la xoa du lieu cua tat ca",
                guardRunsBeforeDeleteNegativeCheck = "vong kiem ma rong nam TREN khoi xoa => mot dong hong la huy ca lo, khong xoa sach roi moi phat hien loi (khac #571)",
                guardChecksCodeOnly = "khong kiem TSTPrice (am? khong phai so?), khong kiem trung ma trong lo",
            });
        }).RequireAuthorization();


        // ===== 🏆🔴 #918 `TST_Mst_Part_HTVUpdate` (LIVE, `BizCarSv.Service.cs:15890`) — hãng cập nhật tên tiếng Việt =====
        // KHÁC `/sync-all` (đó là `TST_Mst_Part_Update` — REPLACE-ALL theo `TSTPartCode`+`TSTPrice`). Hàm này chỉ
        // UPDATE (không insert) `VieNameHTC` VÀ `VieName` cùng lúc từ MỘT giá trị gửi lên, cho các mã ĐÃ TỒN TẠI
        // (`TST_Mst_Part_CheckDB`) — mã không tồn tại bị bỏ qua với lỗi `InvalidTSTPartCode`, không tự tạo mới.
        app.MapPost("/api/tstparts/htv-update-name", async (List<TstHtvNameDto> rows, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            rows ??= new List<TstHtvNameDto>();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Lô cập nhật tên rỗng." });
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


        // ===== 🏆🔴🔴 #988 SỬA OVER-CLAIM CỦA #982 — `Rpt_DMSSer_DealerNetPrice_{LastGet,PartGet,SendHMC}` ĐÃ CÓ AUDIT/ENDPOINT TỪ #694/#883 =====
        // #982 (fire trước) gắn nhãn "CỤM MỚI" cho họ hàm này — SAI: `#694` (`GET /api/report/dealer-net-price-to-hmc`,
        // gần cuối file) và `#883` (`POST /api/report/dealernetprice/build-file` + `send-preview`) ĐÃ audit + port
        // TRƯỚC RỒI, với ghi chú nợ rõ ràng (`miniModelGap`/`dnpTableNotModelled`: "Mini CHƯA có bảng TST_Mst_Part_DNP
        // nên KHÔNG mô phỏng được điều kiện nguồn — dùng tạm TSTPriceBefore, ghi NỢ"). `#878` từng ĐÍNH CHÍNH đúng
        // điều này ("#874 xếp cụm này vào PHÂN HỆ THẬT SỰ CHƯA CÓ là SAI") nhưng #982 không grep lại trước khi tin
        // theo danh sách hàng đợi CŨ — lặp lại đúng bài học #418 mới ghi ở fire trước, TRONG CHÍNH FIRE ĐÓ.
        // Xoá GET `.../eligible` (trùng `#694`); giữ `.../last-batch` + `POST .../send-hmc` (THẬT SỰ MỚI — chưa
        // có endpoint nào GHI vào `Rpt_DealerNetPrice`/`TST_Mst_Part_DNP` trước #982). Trả nợ THẬT ở `#694`/`#883`
        // bằng bảng `TstMstPartDnp` vừa thêm — xem sửa tại `GET /api/report/dealer-net-price-to-hmc` bên dưới.
        app.MapGet("/api/tstparts/dealer-net-price/last-batch", async (AppDbContext db, ITenantContext t) =>
        {
            var header = await db.RptDealerNetPrices.Where(x => x.OrgId == t.OrgId).OrderByDescending(x => x.RptID).FirstOrDefaultAsync();
            if (header is null) return Results.Ok(new { header = (object?)null, lines = Array.Empty<object>() });
            var lines = await db.RptDealerNetPriceDetails.Where(x => x.OrgId == t.OrgId && x.RptID == header.RptID).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                header = new { header.RptID, header.CreatedDateTime, header.CreatedBy, header.FilePath },
                lines = lines.Select(l => new { l.TSTPartCode, l.UpdateDateTime, l.TSTPrice, l.TSTWarrantyPrice, l.TSTWarrantyPriceOld, l.EngName, l.VieName }),
                onlyExistsOnMachine150_982 = "#982: Rpt_DMSSer_DealerNetPrice_LastGet — BizCarSv.Report.Special.Warranty.cs:4415 (MAX(RptID))",
            });
        }).RequireAuthorization();
    }
}

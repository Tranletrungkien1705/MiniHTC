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
    internal static void MapLegacyPart13(this WebApplication app)
    {

        app.MapDelete("/api/mstports/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var pcode = (code ?? "").ToUpper().Trim();
            var r = await db.MstPorts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PortCode == pcode);
            if (r is null) return Results.NotFound(new { code = "CommonAppData_MstPortNotFound", error = "KhĂ´ng tĂ¬m tháº¥y cáº£ng.", portCode = pcode });
            db.MstPorts.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { portCode = pcode, deleted = true });
        }).RequireAuthorization();


        // ===== #319 Danh má»¥c trĂ¬nh Ä‘á»™ (Mst_Qualification) & chá»©c vá»¥ (Mst_Position) â€” nguá»“n chá»‰ cĂ³ *_Get trĂªn WS; lÆ°u = upsert theo mĂ£ =====
        app.MapGet("/api/mstqualifications", async (AppDbContext db, ITenantContext t, string? flagActive) =>
        {
            var q = db.MstQualifications.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive);
            var items = await q.OrderBy(x => x.QualificationCode).Select(x => new
            {
                x.QualificationCode, x.QualificationName, x.Remark, x.FlagActive,
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/mstqualifications/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var qcode = (code ?? "").Trim();
            var r = await db.MstQualifications.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.QualificationCode == qcode);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.Mst_Qualification_QualificationNotFound", code = qcode });
            return Results.Ok(new
            {
                r.QualificationCode, r.QualificationName, r.Remark, r.FlagActive,
                r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstqualifications", async (MstQualificationDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.QualificationCode ?? "").Trim();
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n QualificationCode." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.Mst_Qualification_InvalidFlagActiveNotMatch", message = "FlagActive chá»‰ nháº­n 0/1." });
            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var r = await db.MstQualifications.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.QualificationCode == code);
            var updated = r is not null;
            if (r is null)
            {
                r = new MstQualification { OrgId = t.OrgId, QualificationCode = code, CreatedDate = DateTime.Now, CreatedBy = actor };
                db.MstQualifications.Add(r);
            }
            r.QualificationName = dto.QualificationName; r.Remark = dto.Remark; r.FlagActive = fa;
            r.LogLUDateTime = DateTime.Now; r.LogLUBy = actor;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                r.QualificationCode, r.QualificationName, r.Remark, r.FlagActive,
                r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, updated
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstqualifications/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var qcode = (code ?? "").Trim();
            var r = await db.MstQualifications.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.QualificationCode == qcode);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.Mst_Qualification_QualificationNotFound", code = qcode });
            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            r.FlagActive = r.FlagActive == "1" ? "0" : "1";
            r.LogLUDateTime = DateTime.Now; r.LogLUBy = actor;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.QualificationCode, r.FlagActive, r.LogLUDateTime, r.LogLUBy });
        }).RequireAuthorization();


        app.MapGet("/api/mstpositions", async (AppDbContext db, ITenantContext t, string? flagActive) =>
        {
            var q = db.MstPositions.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive);
            var items = await q.OrderBy(x => x.PositionCode).Select(x => new
            {
                x.PositionCode, x.PositionDesc, x.FlagActive,
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/mstpositions/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var pcode = (code ?? "").Trim();
            var r = await db.MstPositions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PositionCode == pcode);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstPositionNotFound", code = pcode });
            return Results.Ok(new
            {
                r.PositionCode, r.PositionDesc, r.FlagActive,
                r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstpositions", async (MstPositionDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.PositionCode ?? "").Trim();
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n PositionCode." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstPositionNotMatch", message = "FlagActive chá»‰ nháº­n 0/1." });
            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var r = await db.MstPositions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PositionCode == code);
            var updated = r is not null;
            if (r is null)
            {
                r = new MstPosition { OrgId = t.OrgId, PositionCode = code, CreatedDate = DateTime.Now, CreatedBy = actor };
                db.MstPositions.Add(r);
            }
            r.PositionDesc = dto.PositionDesc; r.FlagActive = fa;
            r.LogLUDateTime = DateTime.Now; r.LogLUBy = actor;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                r.PositionCode, r.PositionDesc, r.FlagActive,
                r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, updated
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstpositions/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var pcode = (code ?? "").Trim();
            var r = await db.MstPositions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PositionCode == pcode);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstPositionNotFound", code = pcode });
            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            r.FlagActive = r.FlagActive == "1" ? "0" : "1";
            r.LogLUDateTime = DateTime.Now; r.LogLUBy = actor;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.PositionCode, r.FlagActive, r.LogLUDateTime, r.LogLUBy });
        }).RequireAuthorization();


        // ===== Master loáº¡i NVBH theo phĂ²ng ban (SalesManType â€” port 1:1 FrmStaffType, TCMotor) =====
        app.MapGet("/api/salesmantypes", async (AppDbContext db, ITenantContext t, string? dept, string? q, bool? all) =>
        {
            var qry = db.SalesManTypes.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(dept)) qry = qry.Where(x => x.DepartmentCode == dept);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.SMType.Contains(q!) || x.SMTypeName!.Contains(q!));
            var items = await qry.OrderBy(x => x.DepartmentCode).ThenBy(x => x.SMType).Take(500).Select(x => new
            {
                x.Id, x.DepartmentCode, x.SMType, x.SMTypeName, x.FlagEmail, x.FlagActive,
                x.CertificateCode, x.CreatedDate, x.CreatedBy, x.LogLUDate, x.LogLUBy, x.UpdatedAt
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/salesmantypes/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.SalesManTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstSalesManTypeNotFound", id });
            return Results.Ok(new
            {
                row.Id, row.DepartmentCode, row.SMType, row.SMTypeName, row.FlagEmail, row.FlagActive,
                row.CertificateCode, row.CreatedDate, row.CreatedBy, row.LogLUDate, row.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/salesmantypes", async (SalesManTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dept = (dto.DepartmentCode ?? "").Trim();
            var smt = (dto.SMType ?? "").Trim();
            if (string.IsNullOrWhiteSpace(dept)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ChÆ°a nháº­p mĂ£ phĂ²ng ban." });
            if (string.IsNullOrWhiteSpace(smt)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ChÆ°a nháº­p loáº¡i NVBH." });
            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var row = await db.SalesManTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DepartmentCode == dept && x.SMType == smt);
            if (row is null)
            {
                row = new SalesManType { OrgId = t.OrgId, DepartmentCode = dept, SMType = smt, CreatedDate = DateTime.Now, CreatedBy = actor };
                db.SalesManTypes.Add(row);
            }
            // #315 FlagEmail ("1" â‡’ NV thuá»™c loáº¡i nĂ y báº¯t buá»™c cĂ³ Email) â€” cá»™t nguá»“n TblSalesManType.FlagEmail; chá»‰ nháº­n 0/1.
            if (!string.IsNullOrWhiteSpace(dto.FlagEmail) && dto.FlagEmail.Trim() is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstSalesManTypeNotMatch", message = "FlagEmail chá»‰ nháº­n 0/1." });
            row.SMTypeName = dto.SMTypeName; row.UpdatedAt = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(dto.CertificateCode)) row.CertificateCode = dto.CertificateCode.Trim();
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            if (!string.IsNullOrWhiteSpace(dto.FlagEmail)) row.FlagEmail = dto.FlagEmail.Trim();
            row.LogLUDate = DateTime.Now; row.LogLUBy = actor;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.DepartmentCode, row.SMType, row.SMTypeName, row.FlagEmail, row.FlagActive,
                row.CertificateCode, row.CreatedDate, row.CreatedBy, row.LogLUDate, row.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/salesmantypes/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.SalesManTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstSalesManTypeNotFound", id });
            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            row.LogLUDate = DateTime.Now; row.LogLUBy = actor;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive, row.LogLUDate, row.LogLUBy });
        }).RequireAuthorization();


        // #5187 â€” ÄĂƒ XOĂ "/api/carvincbinfos*" (CarVinCBInfo, báº£ng tá»± táº¡o khĂ´ng Ä‘á»§ guard): trĂ¹ng nghiá»‡p vá»¥ vá»›i
        // CarVinMaster.CBNo/CBDate/DateDeliveryCBInvoice. Nguá»“n tháº­t TCMotor: 2 hĂ m biz riĂªng
        // CarVINUpdateMulti_CBInfo (BizHTC.Car.cs:6400, lÆ°u CBNo+CBDate â€” Ä‘Ă²i CONo+CODate Ä‘Ă£ cĂ³ sáºµn + TypeCB='Y')
        // vĂ  CarVINUpdateMulti_DateDeliveryCBInvoice (:6168, lÆ°u DateDeliveryCBInvoice â€” Ä‘Ă²i ModelCodeâˆˆ{HR,HR-CKD}
        // + TypeCBâˆˆ{Y,N}). Mini gá»™p 1 route (Ä‘Æ¡n giáº£n hoĂ¡ cĂ³ chá»§ Ă½) nhÆ°ng port Ä‘á»§ guard tá»“n táº¡i cá»§a cáº£ 2 hĂ m.
        // Side-effect: tá»± Ä‘á»™ng cáº­p nháº­t StatusMortageEnd="F" (Ä‘Ă£ tráº£ ná»£ #5187) khi cĂ³ Ä‘á»§ InvoiceNoFactory vĂ  cĂ¡c Ä‘iá»u kiá»‡n Ä‘Ă³ng thĂ¹ng.
        app.MapGet("/api/carvincbinfos", async (AppDbContext db, ITenantContext t, string? vin) =>
        {
            var q = db.CarVinMasters.Where(x => x.OrgId == t.OrgId && (x.CBNo != null || x.DateDeliveryCBInvoice != null || x.InvoiceNoFactory != null));
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.VIN.Contains(vin!.Trim().ToUpperInvariant()));
            var items = await q.OrderByDescending(x => x.LogLUDateTime).Take(500)
                .Select(x => new { x.VIN, x.CBNo, x.CBDate, x.DateDeliveryCBInvoice, x.InvoiceNoFactory, x.InvoiceFactoryDate, x.StatusMortageEnd, x.LogDateTimeStatusMortageEnd, x.LogLUBy, x.LogLUDateTime }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/carvincbinfos/import", async (CarVinCBImportDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.VIN)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ xe Ä‘á»ƒ cáº­p nháº­t." });
            var dup = rows.GroupBy(r => r.VIN!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"VIN {dup.Key} bá»‹ trĂ¹ng trong file." });

            var vins = rows.Select(r => r.VIN!.Trim().ToUpperInvariant()).ToHashSet();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).ToListAsync();
            var byVin = cars.ToDictionary(c => c.VIN);
            // Guard nguá»“n myCar_CheckVIN: VIN pháº£i tá»“n táº¡i + active.
            var notFound = vins.Where(v => !byVin.ContainsKey(v)).ToList();
            if (notFound.Count > 0) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y VIN: {string.Join(", ", notFound.Take(10))}." });
            var inactive = cars.Where(c => c.FlagActive == "0").Select(c => c.VIN).ToList();
            if (inactive.Count > 0) return Results.BadRequest(new { error = $"VIN Ä‘Ă£ ngÆ°ng hoáº¡t Ä‘á»™ng: {string.Join(", ", inactive.Take(10))}." });

            foreach (var r in rows)
            {
                var car = byVin[r.VIN!.Trim().ToUpperInvariant()];
                // NhĂ¡nh CBInfo: CBNo+CBDate pháº£i CĂ™NG CĂ“ hoáº·c CĂ™NG Rá»–NG (nguá»“n: InvalidCBNo_CBDate).
                if ((r.CBNo is not null) != (r.CBDate is not null))
                    return Results.BadRequest(new { error = $"VIN {car.VIN}: Sá»‘ phiáº¿u thĂ¹ng vĂ  NgĂ y phiáº¿u thĂ¹ng pháº£i nháº­p CĂ™NG NHAU." });
                if (r.CBNo is not null)
                {
                    // Guard nguá»“n: VIN pháº£i Ä‘Ă£ cĂ³ CONo+CODate (InvalidCoDate_CoNO) vĂ  TypeCB='Y' (InvalidTypeCB).
                    if (string.IsNullOrWhiteSpace(car.CONo) || car.CODate is null)
                        return Results.BadRequest(new { error = $"VIN {car.VIN}: chÆ°a cĂ³ Sá»‘/NgĂ y nguá»“n gá»‘c (CONo/CODate) â€” khĂ´ng ghi Ä‘Æ°á»£c phiáº¿u thĂ¹ng." });
                    if (car.TypeCB != "Y")
                        return Results.BadRequest(new { error = $"VIN {car.VIN}: tráº¡ng thĂ¡i Ä‘Ă³ng thĂ¹ng (TypeCB) pháº£i lĂ  'Y'." });
                }
                // NhĂ¡nh DateDeliveryCBInvoice: ModelCodeâˆˆ{HR,HR-CKD}, TypeCBâˆˆ{Y,N} (nguá»“n: InvalidModelCode/InvalidTypeCB).
                if (r.DateDeliveryCBInvoice is not null)
                {
                    if (car.ModelCode != "HR" && car.ModelCode != "HR-CKD")
                        return Results.BadRequest(new { error = $"VIN {car.VIN}: chá»‰ xe model HR/HR-CKD má»›i cĂ³ ngĂ y giao há»“ sÆ¡ Ä‘Ă³ng thĂ¹ng." });
                    if (car.TypeCB != "Y" && car.TypeCB != "N")
                        return Results.BadRequest(new { error = $"VIN {car.VIN}: tráº¡ng thĂ¡i Ä‘Ă³ng thĂ¹ng (TypeCB) pháº£i lĂ  'Y' hoáº·c 'N'." });
                }
            }

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            foreach (var r in rows)
            {
                var car = byVin[r.VIN!.Trim().ToUpperInvariant()];
                if (r.CBNo is not null) { car.CBNo = r.CBNo; car.CBDate = r.CBDate; }
                if (r.DateDeliveryCBInvoice is not null) car.DateDeliveryCBInvoice = r.DateDeliveryCBInvoice;
                if (r.InvoiceNoFactory is not null) car.InvoiceNoFactory = r.InvoiceNoFactory;
                if (r.InvoiceFactoryDate is not null) car.InvoiceFactoryDate = r.InvoiceFactoryDate;

                // TCMotor BizHTC.Car.cs:6598-6612 (CarVINUpdateMulti_CBInfo): Khi xe model HR / HR-CKD,
                // Ä‘Ă£ cĂ³ Ä‘á»§ CONo + CODate + TypeCB='Y' + CBNo + CBDate + InvoiceNoFactory + InvoiceFactoryDate
                // thĂ¬ tá»± Ä‘á»™ng chuyá»ƒn StatusMortageEnd = "F" (Stage.Finished) vĂ  LogDateTimeStatusMortageEnd = now.
                if (!string.IsNullOrWhiteSpace(car.CONo) && car.CODate.HasValue
                    && string.Equals(car.TypeCB, "Y", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(car.CBNo) && car.CBDate.HasValue
                    && !string.IsNullOrWhiteSpace(car.InvoiceNoFactory) && car.InvoiceFactoryDate.HasValue
                    && (string.Equals(car.ModelCode, "HR", StringComparison.OrdinalIgnoreCase) || string.Equals(car.ModelCode, "HR-CKD", StringComparison.OrdinalIgnoreCase)))
                {
                    car.StatusMortageEnd = "F";
                    car.LogDateTimeStatusMortageEnd = now;
                }

                car.LogLUBy = by; car.LogLUDateTime = now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated = rows.Count });
        }).RequireAuthorization();


        // ===== Thu há»“i hĂ³a Ä‘Æ¡n HTCV (InvoiceRecall â€” port 1:1 FrmThuHoiHD, TCMotor) =====
        app.MapGet("/api/invoicerecalls", async (AppDbContext db, ITenantContext t, string? invoiceNo) =>
        {
            var q = db.InvoiceRecalls.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(invoiceNo)) q = q.Where(x => x.InvoiceNo.Contains(invoiceNo!));
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new { x.Id, x.InvoiceNo, x.Reason, x.RecalledBy, x.RecalledAt, x.MatchedInvoice }).ToListAsync();
            return Results.Ok(new { count = items.Count, matched = items.Count(x => x.MatchedInvoice), items });
        }).RequireAuthorization();


        app.MapPost("/api/invoicerecalls/import", async (InvoiceRecallImportDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var nos = (dto.InvoiceNos ?? new()).Select(n => (n ?? "").Trim()).Where(n => n.Length > 0).ToList();
            if (nos.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ sá»‘ hĂ³a Ä‘Æ¡n Ä‘á»ƒ thu há»“i." });
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var dups = nos.Where(n => !seen.Add(n)).Distinct().ToList();
            if (dups.Count > 0) return Results.BadRequest(new { error = "TrĂ¹ng sá»‘ HÄ trong file: " + string.Join(", ", dups.Take(10)) });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            // khá»›p vá»›i InvoiceLine Ä‘ang cĂ³
            var existSet = (await db.InvoiceLines.Where(l => l.OrgId == t.OrgId && seen.Contains(l.InvoiceNo)).Select(l => l.InvoiceNo).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            // bá» sá»‘ HÄ Ä‘Ă£ thu há»“i trÆ°á»›c Ä‘Ă³ (skip-duplicate-neutral)
            var already = (await db.InvoiceRecalls.Where(r => r.OrgId == t.OrgId && seen.Contains(r.InvoiceNo)).Select(r => r.InvoiceNo).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var now = DateTime.Now; int recalled = 0, skipped = 0, matched = 0;
            foreach (var no in nos)
            {
                if (already.Contains(no)) { skipped++; continue; }
                var isMatch = existSet.Contains(no); if (isMatch) matched++;
                db.InvoiceRecalls.Add(new InvoiceRecall { OrgId = t.OrgId, InvoiceNo = no, Reason = dto.Reason, RecalledBy = by, RecalledAt = now, MatchedInvoice = isMatch });
                recalled++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { recalled, skipped, matchedInvoice = matched });
        }).RequireAuthorization();


        // #4988 â€” ÄĂƒ XOĂ "/api/carcontracttypes*" (CarContractType, báº£ng tá»± táº¡o KHĂ”NG guard): trĂ¹ng nghiá»‡p vá»¥ vá»›i
        // CarVinMaster.ContractType (cá»™t mirror trĂªn Car_Car). Nguá»“n tháº­t: Update_ContractTypeForCarX
        // (TERP.BizHTC/DMS40/zTemp.0.31.Car.cs:180-380, WS Update_ContractTypeForCar WSHTC.asmx.cs:43290, chá»‰
        // 1 overload â€” xĂ¡c nháº­n LIVE qua WS). ModelCode/SpecCode/ColorCode/SOCode chá»‰ derive/join lĂºc hiá»ƒn thá»‹ á»Ÿ
        // nguá»“n, KHĂ”NG gá»­i lĂªn WS, KHĂ”NG persist â€” báº£ng cÅ© lÆ°u cĂ¡c cá»™t nĂ y lĂ  model hoĂ¡ sai. CĂ¹ng máº«u "2 nguá»“n sá»±
        // tháº­t" nhÆ° ForeignContract #4301/CarActualPrice #4901.
        app.MapGet("/api/carcontracttypes", async (AppDbContext db, ITenantContext t, string? carId, string? contractType) =>
        {
            var q = db.CarVinMasters.Where(x => x.OrgId == t.OrgId && x.ContractType != null);
            if (!string.IsNullOrWhiteSpace(carId)) q = q.Where(x => x.VIN.Contains(carId!.Trim().ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(contractType)) q = q.Where(x => x.ContractType == contractType);
            var items = await q.OrderByDescending(x => x.LogLUDateTime).Take(500)
                .Select(x => new { carId = x.VIN, x.ModelCode, x.SpecCode, x.ColorCode, x.SOCode, x.ContractType, x.LogLUBy, x.LogLUDateTime }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/carcontracttypes/import", async (CarContractTypeImportDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.CarId)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng Ä‘á»ƒ cáº­p nháº­t." });
            var dup = rows.GroupBy(r => r.CarId!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"CarId {dup.Key} bá»‹ trĂ¹ng trong file." });
            var bad = rows.FirstOrDefault(r => string.IsNullOrWhiteSpace(r.ContractType));
            if (bad != null) return Results.BadRequest(new { error = $"CarId {bad.CarId}: thiáº¿u loáº¡i há»£p Ä‘á»“ng má»›i." });

            var ids = rows.Select(r => r.CarId!.Trim().ToUpperInvariant()).ToHashSet();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && ids.Contains(c.VIN)).ToListAsync();
            var byId = cars.ToDictionary(c => c.VIN);
            // Guard nguá»“n myCar_CheckCar(exist=Active, active=Active): xe PHáº¢I tá»“n táº¡i vĂ  Ä‘ang hoáº¡t Ä‘á»™ng.
            var notFound = ids.Where(id => !byId.ContainsKey(id)).ToList();
            if (notFound.Count > 0) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y xe: {string.Join(", ", notFound.Take(10))}." });
            var inactive = cars.Where(c => c.FlagActive == "0").Select(c => c.VIN).ToList();
            if (inactive.Count > 0) return Results.BadRequest(new { error = $"Xe Ä‘Ă£ ngÆ°ng hoáº¡t Ä‘á»™ng: {string.Join(", ", inactive.Take(10))}." });

            var types = rows.Select(r => r.ContractType!.Trim()).Distinct().ToList();
            var validTypes = await db.ContractTypeMsts.Where(c => c.OrgId == t.OrgId && types.Contains(c.ContractType) && c.FlagActive == "1")
                .Select(c => c.ContractType).ToListAsync();
            // Guard nguá»“n: ContractType pháº£i tá»“n táº¡i + active trong Mst_ContractType.
            var invalidTypes = types.Except(validTypes).ToList();
            if (invalidTypes.Count > 0) return Results.BadRequest(new { error = $"Loáº¡i há»£p Ä‘á»“ng khĂ´ng tá»“n táº¡i hoáº·c ngá»«ng hoáº¡t Ä‘á»™ng: {string.Join(", ", invalidTypes)}." });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            foreach (var r in rows)
            {
                var row = byId[r.CarId!.Trim().ToUpperInvariant()];
                row.ContractType = r.ContractType!.Trim(); row.LogLUBy = by; row.LogLUDateTime = now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated = rows.Count });
        }).RequireAuthorization();


        // ===== KĂ­ch hoáº¡t láº¡i xe Ä‘Ă£ há»§y (CarReactivation â€” port 1:1 FrmReactiveCar, TCMotor) =====
        app.MapGet("/api/carreactivations", async (AppDbContext db, ITenantContext t, string? vin) =>
        {
            var q = db.CarReactivations.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.VIN.Contains(vin!.Trim().ToUpperInvariant()));
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new { x.Id, x.VIN, x.ModelCode, x.ColorCode, x.Reason, x.ReactivatedBy, x.ReactivatedAt }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/carreactivations", async (CarReactivationDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n xe Ä‘á»ƒ kĂ­ch hoáº¡t láº¡i." });
            var dup = cars.GroupBy(c => c.VIN!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"VIN {dup.Key} bá»‹ trĂ¹ng!" });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now; int reactivated = 0, cancelReverted = 0;
            foreach (var c in cars)
            {
                var vin = c.VIN!.Trim().ToUpperInvariant();
                db.CarReactivations.Add(new CarReactivation { OrgId = t.OrgId, VIN = vin, ModelCode = c.ModelCode, ColorCode = c.ColorCode, Reason = dto.Reason, ReactivatedBy = by, ReactivatedAt = now });
                reactivated++;
                // Ä‘áº£o tráº¡ng thĂ¡i há»§y Ä‘Ă£ duyá»‡t (náº¿u cĂ³) â†’ Reactivated
                // #201 `CarCarReActive_New20181119` (60200): guard `FlagActive = Inactive` (chá»‰ kĂ­ch hoáº¡t láº¡i xe ÄANG huá»·),
                //   rá»“i ghi `FlagActive="1"`, `CarCancelType="NONE"`, `CarCancelRemark`, vĂ  **NULL hoĂ¡** hai cá»™t má»‘c huá»·.
                var cvmR = await db.CarVinMasters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin);
                if (cvmR is not null && (cvmR.FlagActive ?? "1") == "0")
                {
                    cvmR.FlagActive = "1";
                    cvmR.CarCancelType = "NONE";
                    cvmR.CarCancelRemark = dto.Reason;
                    cvmR.CarCancelDate = null; cvmR.CarCancelBy = null;
                    cvmR.LogLUDateTime = now; cvmR.LogLUBy = by;
                }
                var cancels = await db.CarCancels.Where(x => x.OrgId == t.OrgId && x.Vin == vin && x.Status == "Approved").ToListAsync();
                foreach (var cn in cancels) { cn.Status = "Reactivated"; cancelReverted++; }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { reactivated, cancelReverted });
        }).RequireAuthorization();


        // ===== Cáº¥u hĂ¬nh hĂ³a Ä‘Æ¡n theo spec (CarInvoiceSpec â€” port 1:1 FrmCarSpecInvoice, TCMotor) =====
        app.MapGet("/api/carinvoicespecs", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.CarInvoiceSpecs.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.SpecCode.Contains(q!) || x.SpecCodeInvoice!.Contains(q!) || x.CarType!.Contains(q!));
            var items = await qry.OrderBy(x => x.SpecCode).Take(500).Select(x => new { x.Id, x.SpecCode, x.SpecCodeInvoice, x.VehiclesType, x.NumberOfSeats, x.CarType, x.VAT, x.FlagActive, x.UpdatedAt }).ToListAsync();   // #1278 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/carinvoicespecs", async (CarInvoiceSpecDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.SpecCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ spec." });
            var row = await db.CarInvoiceSpecs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SpecCode == code);
            if (row is null) { row = new CarInvoiceSpec { OrgId = t.OrgId, SpecCode = code }; db.CarInvoiceSpecs.Add(row); }
            row.SpecCodeInvoice = dto.SpecCodeInvoice; row.VehiclesType = dto.VehiclesType; row.NumberOfSeats = dto.NumberOfSeats; row.CarType = dto.CarType; row.VAT = dto.VAT; row.UpdatedAt = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.SpecCode, row.SpecCodeInvoice });
        }).RequireAuthorization();


        app.MapPost("/api/carinvoicespecs/import", async (CarInvoiceSpecImportDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.SpecCode)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng Ä‘á»ƒ import." });
            var dup = rows.GroupBy(r => r.SpecCode!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"Spec {dup.Key} bá»‹ trĂ¹ng trong file." });
            var codes = rows.Select(r => r.SpecCode!.Trim()).ToHashSet();
            var existing = await db.CarInvoiceSpecs.Where(x => x.OrgId == t.OrgId && codes.Contains(x.SpecCode)).ToListAsync();
            var byCode = existing.ToDictionary(x => x.SpecCode, x => x);
            int added = 0, updated = 0; var now = DateTime.Now;
            foreach (var r in rows)
            {
                var code = r.SpecCode!.Trim();
                if (!byCode.TryGetValue(code, out var row)) { row = new CarInvoiceSpec { OrgId = t.OrgId, SpecCode = code }; db.CarInvoiceSpecs.Add(row); added++; } else updated++;
                row.SpecCodeInvoice = r.SpecCodeInvoice; row.VehiclesType = r.VehiclesType; row.NumberOfSeats = r.NumberOfSeats; row.CarType = r.CarType; row.VAT = r.VAT; row.UpdatedAt = now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { added, updated });
        }).RequireAuthorization();


        app.MapPost("/api/carinvoicespecs/{id}/toggle", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.CarInvoiceSpecs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== BiĂªn báº£n bĂ n giao há»“ sÆ¡ (DocHandoverMinute â€” port 1:1 FrmInBienBanBGHS, TCMotor) =====
        app.MapGet("/api/dochandovers", async (AppDbContext db, ITenantContext t, string? dealer, string? no, string? vin, DateTime? from, DateTime? to) =>
        {
            var q = db.DocHandoverMinutes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(no)) q = q.Where(x => x.BBBGNo.Contains(no!));
            if (from.HasValue) q = q.Where(x => x.CreatedDate >= from.Value.Date);
            if (to.HasValue)
            {
                var toEnd = to.Value.TimeOfDay == TimeSpan.Zero ? to.Value.Date.AddDays(1).AddTicks(-1) : to.Value;
                q = q.Where(x => x.CreatedDate <= toEnd);
            }
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var v = vin!.Trim().ToUpperInvariant();
                var ids = db.DocHandoverMinuteCars.Where(c => c.OrgId == t.OrgId && c.VIN.Contains(v)).Select(c => c.DocHandoverMinuteId);
                q = q.Where(x => ids.Contains(x.Id));
            }
            var rawMinutes = await q.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            var minIds = rawMinutes.Select(x => x.Id).ToList();
            var minCars = minIds.Count == 0
                ? new List<DocHandoverMinuteCar>()
                : await db.DocHandoverMinuteCars.Where(c => c.OrgId == t.OrgId && minIds.Contains(c.DocHandoverMinuteId)).AsNoTracking().ToListAsync();
            var items = rawMinutes.Select(x =>
            {
                var carsForMin = minCars.Where(c => c.DocHandoverMinuteId == x.Id).ToList();
                var fc = carsForMin.FirstOrDefault();
                return new
                {
                    x.Id, x.BBBGNo, DlvProfileMnNo = x.BBBGNo,
                    x.DealerCode, x.DealerName, x.CreatedDate, CreateDateTime = x.CreatedDate, x.CreatedBy, x.Remark,
                    DlvProFileMnStatus = "A",
                    MortageEndDate = x.CreatedDate.ToString("yyyy-MM-dd"),
                    DlvProfileMnSignStatus = "A2",
                    DlvProfileMnSignDate = x.CreatedDate.ToString("yyyy-MM-dd"),
                    DlvProfileMnSignBy = x.CreatedBy ?? "system",
                    DlvProfileMnFileSigned = $"signed/{x.BBBGNo}.pdf",
                    DlvProfileMnFileNameSigned = $"{x.BBBGNo}_signed.pdf",
                    DraftSignStatus = "A1",
                    DraftSignDate = x.CreatedDate.ToString("yyyy-MM-dd"),
                    DraftSignBy = x.CreatedBy ?? "system",
                    DraftFileSigned = $"draft/{x.BBBGNo}_draft.pdf",
                    DraftFileNameSigned = $"{x.BBBGNo}_draft.pdf",
                    vin = fc?.VIN ?? "",
                    modelProductionCode = fc?.ModelProductionCode ?? "",
                    specDescription = fc?.SpecDescription ?? "",
                    engineNo = fc?.EngineNo ?? "",
                    cqNo = fc?.CQNo ?? "",
                    coNo = fc?.CONo ?? "",
                    cars = carsForMin.Count
                };
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dochandovers", async (DocHandoverDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½." });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ xe trong biĂªn báº£n." });
            var dup = cars.GroupBy(c => c.VIN!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"VIN {dup.Key} bá»‹ trĂ¹ng!" });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var h = new DocHandoverMinute { OrgId = t.OrgId, BBBGNo = "BBBG" + DateTime.Now.ToString("yyMMddHHmmss"), DealerCode = dto.DealerCode.Trim(), DealerName = dto.DealerName, CreatedDate = DateTime.Now, CreatedBy = by, Remark = dto.Remark };
            db.DocHandoverMinutes.Add(h); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.DocHandoverMinuteCars.Add(new DocHandoverMinuteCar {
                    OrgId = t.OrgId, DocHandoverMinuteId = h.Id, VIN = c.VIN!.Trim().ToUpperInvariant(),
                    ModelProductionCode = c.ModelProductionCode, SpecDescription = c.SpecDescription, EngineNo = c.EngineNo,
                    CQNo = c.CQNo, CONo = c.CONo, CBNo = c.CBNo, DeclarationNo = c.DeclarationNo,
                    BankGuaranteeNo = c.BankGuaranteeNo, BankName = c.BankName, BankNameHO = c.BankNameHO, DlrCtrNo = c.DlrCtrNo, HTCInvoiceNo = c.HTCInvoiceNo, TransportMinutesNo = c.TransportMinutesNo,
                    QtyInvoiceOriginal = c.QtyInvoiceOriginal, QtyTransportMnOriginal = c.QtyTransportMnOriginal, QtyTransportMnCopy = c.QtyTransportMnCopy
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.BBBGNo, cars = cars.Count });
        }).RequireAuthorization();


        app.MapGet("/api/dochandovers/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.DocHandoverMinutes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BBBGNo == no);
            if (h is null) return Results.NotFound(new { no });
            var cars = await db.DocHandoverMinuteCars.Where(c => c.OrgId == t.OrgId && c.DocHandoverMinuteId == h.Id)
                .Select(c => new { c.VIN, c.ModelProductionCode, c.SpecDescription, c.EngineNo, c.CQNo, c.CONo, c.CBNo, c.DeclarationNo, c.BankGuaranteeNo, c.BankName, c.BankNameHO, c.DlrCtrNo, c.HTCInvoiceNo, c.TransportMinutesNo, c.QtyInvoiceOriginal, c.QtyTransportMnOriginal, c.QtyTransportMnCopy }).ToListAsync();
            var totInv = cars.Sum(c => c.QtyInvoiceOriginal); var totOrig = cars.Sum(c => c.QtyTransportMnOriginal); var totCopy = cars.Sum(c => c.QtyTransportMnCopy);
            // #1724 â€” check_cot_1to1.py bao bang "DlvProfileMinutesDtl" thieu cot DlvProfileMnNo. Trace:
            // Car_DlvProfileMinutes_Get (BizHTC.DlvProfileMinutes.cs:231-320) SELECT thang tu
            // Car_DlvProfileMinutes (alias cung-bang cdlvpmn, KHONG phai join-alias tu bang khac), cot nay
            // chinh la so BBBG â€” da luu san duoi ten DocHandoverMinute.BBBGNo (h.BBBGNo o tren). False-positive
            // cua cong cu do (so khop ten cot literal, khong nhan dien doi ten), KHONG them cot moi.
            // #COT_INBienBanBGHS â€” 5 cot "thieu" cua TblINBienBanBGHS thuc ra la ALIAS JOIN tu nguon
            // (vathtci_*/dlrc_* trong BizHTC.DlvProfileMinutes.cs ~982-1035), KHONG phai cot moi: lam giau
            // (enrich) tu VatInvoice/VatInvoiceCar + DealerDeal/DealerDealDetail/DlrContract da co san,
            // khong them cot luu moi (cv_CBNo/Ctmn_TransportMinutesNo/ctmn_TransportMinutesNo la false-positive
            // cua cong cu do vi da luu san la CBNo/TransportMinutesNo tren DocHandoverMinuteCar).
            var vins = cars.Select(c => c.VIN).ToList();
            var invByVin = await (
                from vc in db.VatInvoiceCars
                where vc.OrgId == t.OrgId && vins.Contains(vc.VIN) && vc.HTCStatusDetail != "C" && vc.HTCStatusDetail != "R"
                join vh in db.VatInvoices on vc.VatInvoiceId equals vh.Id
                where vh.OrgId == t.OrgId && vh.VatHTCStatus != "C" && vh.VatHTCStatus != "R"
                select new { vc.VIN, vh.Id, vh.HTCInvoiceCode, vh.HTCInvoiceDate, vh.OS_HDDT_InvoiceCode }
            ).ToListAsync();
            var invMap = invByVin.GroupBy(x => x.VIN).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Id).First());
            var dlrByVin = await (
                from dd in db.DealerDealDetails
                where dd.OrgId == t.OrgId && dd.VIN != null && vins.Contains(dd.VIN!) && dd.FlagCurrent == "1"
                join dl in db.DealerDeals on dd.DealId equals dl.Id
                where dl.OrgId == t.OrgId && dl.FlagInitDeal == "0" && dl.DlrContractNo != null
                join dc in db.DlrContracts on dl.DlrContractNo equals dc.DlrContractNo
                where dc.OrgId == t.OrgId
                select new { VIN = dd.VIN!, dc.Id, dc.DlrContractNoUser }
            ).AsNoTracking().ToListAsync();
            var dlrMap = dlrByVin.GroupBy(x => x.VIN).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Id).First());
            var carsOut = cars.Select(c => {
                invMap.TryGetValue(c.VIN, out var inv);
                dlrMap.TryGetValue(c.VIN, out var dlr);
                return new {
                    c.VIN, c.ModelProductionCode, c.SpecDescription, c.EngineNo, c.CQNo, c.CONo, c.CBNo, c.DeclarationNo, c.BankGuaranteeNo, c.BankName, c.BankNameHO, c.DlrCtrNo, c.HTCInvoiceNo, c.TransportMinutesNo, c.QtyInvoiceOriginal, c.QtyTransportMnOriginal, c.QtyTransportMnCopy,
                    VatHTCInvoiceCode = inv?.HTCInvoiceCode, VatHTCInvoiceDate = inv?.HTCInvoiceDate, VatOSHDDTInvoiceCode = inv?.OS_HDDT_InvoiceCode,   // vathtci_HTCInvoiceCode / vathtci_HTCInvoiceDate / vathtci_OS_HDDT_InvoiceCode
                    DlrContractNoUser = dlr?.DlrContractNoUser   // dlrc_DlrContractNoUser; c.HTCInvoiceNo above already = vathtci_HTCInvoiceNo (so BBBG already shows so HD HTCV, giu nguyen, khong them cot trung)
                };
            }).ToList();
            return Results.Ok(new { h.BBBGNo, h.DealerCode, h.DealerName, h.CreatedDate, h.CreatedBy, h.Remark, count = carsOut.Count, totInvoiceOriginal = totInv, totTransportOriginal = totOrig, totTransportCopy = totCopy, cars = carsOut });   // #1377 Â§12
        }).RequireAuthorization();


        // ===== Lá»‡nh cĂ¢n báº±ng/Ä‘iá»u chuyá»ƒn kho (StoRearCB â€” port 1:1 FrmMngRearCBSC, TCMotor/Sales/Logistic) =====
        app.MapGet("/api/storearcbs", async (AppDbContext db, ITenantContext t, string? status, string? no, string? vin) =>
        {
            var q = db.StoRearCBs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.RearCBStatus == status);
            if (!string.IsNullOrWhiteSpace(no)) q = q.Where(x => x.StoRearCBNo.Contains(no!));
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var v = vin!.Trim().ToUpperInvariant();
                var ids = db.StoRearCBDtls.Where(c => c.OrgId == t.OrgId && c.VIN.Contains(v)).Select(c => c.StoRearCBId);
                q = q.Where(x => ids.Contains(x.Id));
            }
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new {
                x.Id, x.StoRearCBNo, x.CreatedDate, x.RearCBStatus, x.Remark, x.CreatedBy, x.ApprovedDate, x.ApprovedBy,   // #1229 Â§12
                cars = db.StoRearCBDtls.Count(c => c.OrgId == t.OrgId && c.StoRearCBId == x.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/storearcbs", async (StoRearCBDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ xe trong lá»‡nh." });
            var dup = cars.GroupBy(c => c.VIN!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"VIN {dup.Key} bá»‹ trĂ¹ng!" });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var h = new StoRearCB { OrgId = t.OrgId, StoRearCBNo = "RCB" + DateTime.Now.ToString("yyMMddHHmmss"), CreatedDate = DateTime.Now, RearCBStatus = "P", Remark = dto.Remark, CreatedBy = by };
            db.StoRearCBs.Add(h); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.StoRearCBDtls.Add(new StoRearCBDtl { OrgId = t.OrgId, StoRearCBId = h.Id, VIN = c.VIN!.Trim().ToUpperInvariant(), SpecCode = c.SpecCode, EngineNo = c.EngineNo, ColorCode = c.ColorCode, StorageCodeFrom = c.StorageCodeFrom, StorageCodeTo = c.StorageCodeTo, ExpectedStartDate = c.ExpectedStartDate, ExpectedEndDate = c.ExpectedEndDate, CBReqNo = c.CBReqNo, TenLoaiThung = c.TenLoaiThung, Remark = c.Remark });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StoRearCBNo, cars = cars.Count });
        }).RequireAuthorization();


        app.MapGet("/api/storearcbs/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.StoRearCBs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StoRearCBNo == no);
            if (h is null) return Results.NotFound(new { no });
            var cars = await db.StoRearCBDtls.Where(c => c.OrgId == t.OrgId && c.StoRearCBId == h.Id)
                .Select(c => new { c.VIN, c.SpecCode, c.EngineNo, c.ColorCode, c.StorageCodeFrom, c.StorageCodeTo, c.ExpectedStartDate, c.ExpectedEndDate, c.CBReqNo, c.TenLoaiThung, c.Remark, c.RearCBDtlStatus,
                    c.RearCBOutDate, c.RearCBEndDate, c.ConfirmDate, c.ConfirmBy }).ToListAsync();
            return Results.Ok(new { h.StoRearCBNo, h.CreatedDate, h.RearCBStatus, h.Remark, h.CreatedBy, h.ApprovedDate, h.ApprovedBy, count = cars.Count, cars });   // #1385 Â§12
        }).RequireAuthorization();


        app.MapPost("/api/storearcbs/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve" or "reject")) return Results.BadRequest(new { error = "action = approve|reject" });
            var h = await db.StoRearCBs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StoRearCBNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.RearCBStatus != "P") return Results.BadRequest(new { error = $"Lá»‡nh Ä‘ang '{h.RearCBStatus}', chá»‰ duyá»‡t khi 'P'." });

            // đŸ”´ Guard nguá»“n khi DUYá»†T (Biz.HTC.WH.cs:117925-117940): cháº·n náº¿u cĂ¡c VIN cá»§a lá»‡nh nĂ y
            // ÄĂƒ cĂ³ yĂªu cáº§u váº­n táº£i (YCVT) cĂ²n hiá»‡u lá»±c â€” nguá»“n bĂ¡o: "ÄĂ£ tá»“n táº¡i YCVT Ä‘Ă³ng thĂ¹ng A".
            if (action == "approve")
            {
                var vinsRc = await db.StoRearCBDtls.Where(c => c.OrgId == t.OrgId && c.StoRearCBId == h.Id)
                    .Select(c => c.VIN).ToListAsync();
                var clashTr = await db.TransportReqCars
                    .Where(c => c.OrgId == t.OrgId && vinsRc.Contains(c.Vin))
                    .Select(c => c.Vin).FirstOrDefaultAsync();
                if (clashTr != null)
                    return Results.BadRequest(new { error = "ÄĂ£ tá»“n táº¡i YCVT Ä‘Ă³ng thĂ¹ng A", vin = clashTr });
            }

            h.RearCBStatus = action == "approve" ? "A" : "R";
            h.ApprovedBy = user.Identity?.Name ?? "system";
            if (action == "approve") h.ApprovedDate = DateTime.Now;
            // Nguá»“n giá»¯ tráº¡ng thĂ¡i DĂ’NG riĂªng â€” Ä‘á»“ng bá»™ theo header.
            foreach (var dtl in await db.StoRearCBDtls.Where(c => c.OrgId == t.OrgId && c.StoRearCBId == h.Id).ToListAsync())
                dtl.RearCBDtlStatus = h.RearCBStatus;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StoRearCBNo, h.RearCBStatus, h.ApprovedDate });
        }).RequireAuthorization();


        // ===== GiĂ¡m sĂ¡t phiĂªn Ä‘Äƒng nháº­p (AppSession â€” port 1:1 FrmMngSession, TCMotor) =====
        // Liá»‡t kĂª phiĂªn Ä‘ang má»Ÿ + kill phiĂªn háº¿t háº¡n (theo thá»i gian truy cáº­p cuá»‘i quĂ¡ N phĂºt).
        app.MapGet("/api/sessions", async (AppDbContext db, ITenantContext t, string? user, int? expireMinutes) =>
        {
            var mins = expireMinutes.GetValueOrDefault(30);
            var cutoff = DateTime.Now.AddMinutes(-mins);
            var q = db.AppSessions.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(user)) q = q.Where(x => x.UserCode.Contains(user!));
            var items = await q.OrderByDescending(x => x.DateTimeLastAccess).Take(500).Select(x => new {
                x.Id, x.SessionId, x.UserCode, x.DateTimeLogin, x.DateTimeLastAccess, x.LanguageCode, x.PartnerCode, x.PartnerUserCode, x.OtherInfo
            }).ToListAsync();
            var expired = items.Count(x => x.DateTimeLastAccess < cutoff);
            return Results.Ok(new { count = items.Count, expireMinutes = mins, expired, items });
        }).RequireAuthorization();


        app.MapPost("/api/sessions", async (AppSessionDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.UserCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p UserCode." });
            var now = DateTime.Now;
            var s = new AppSession {
                OrgId = t.OrgId, SessionId = "S" + now.ToString("yyMMddHHmmssfff"), UserCode = dto.UserCode.Trim(),
                DateTimeLogin = now, DateTimeLastAccess = now, LanguageCode = dto.LanguageCode ?? "vi", PartnerCode = dto.PartnerCode, PartnerUserCode = dto.PartnerUserCode, OtherInfo = dto.OtherInfo
            };
            db.AppSessions.Add(s); await db.SaveChangesAsync();
            return Results.Ok(new { s.SessionId, s.UserCode });
        }).RequireAuthorization();


        app.MapPost("/api/sessions/kill-expired", async (AppDbContext db, ITenantContext t, int? expireMinutes) =>
        {
            var cutoff = DateTime.Now.AddMinutes(-expireMinutes.GetValueOrDefault(30));
            var expired = await db.AppSessions.Where(x => x.OrgId == t.OrgId && x.DateTimeLastAccess < cutoff).ToListAsync();
            db.AppSessions.RemoveRange(expired);
            await db.SaveChangesAsync();
            return Results.Ok(new { killed = expired.Count });
        }).RequireAuthorization();


        app.MapPost("/api/sessions/{id}/kill", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var s = await db.AppSessions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (s is null) return Results.NotFound(new { id });
            db.AppSessions.Remove(s); await db.SaveChangesAsync();
            return Results.Ok(new { killed = id });
        }).RequireAuthorization();


        // ===== đŸ”´ #1515 `SysSessionCheck` (LIVE, `HTCWSCarSv/WSCarSv.asmx.cs:1448`) â€” KIá»‚M TRA PHIĂN CĂ’N Há»¢P Lá»† =====
        // Nguá»“n: `TBiz.CConfig.s_cmManager.CheckSessionInfo(strSessionIdCheck)` (nĂ©m lá»—i náº¿u KHĂ”NG tĂ¬m tháº¥y phiĂªn)
        //   rá»“i `CheckSessionExpired` (nĂ©m lá»—i náº¿u `(Now - DateTimeLastAccess).TotalMilliseconds > _nTimeOutMilliseconds`).
        //   `_nTimeOutMilliseconds` = `_strConfig_SessionTimeoutMilliseconds` = **15000000 ms = 250 phĂºt** (Web.config:72).
        //   â ï¸ Route anh em `GET /api/sessions` (port cÅ©) dĂ¹ng máº·c Ä‘á»‹nh 30 phĂºt â€” KHĂC giĂ¡ trá»‹ nguá»“n; á»Ÿ Ä‘Ă¢y giá»¯ ÄĂNG 250.
        //   Nguá»“n tráº£ DataSet Rá»–NG khi há»£p lá»‡ (chá»‰ nĂ©m lá»—i khi sai) â‡’ Mini tráº£ `{ valid = true }` khi há»£p lá»‡.
        app.MapGet("/api/sessions/check", async (string sessionId, AppDbContext db, ITenantContext t, int? expireMinutes) =>
        {
            var sid = (sessionId ?? "").Trim();
            if (sid.Length == 0) return Results.BadRequest(new { error = "CommonSessionInvalidSysSessionPassword", sessionId = sid });
            var s = await db.AppSessions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SessionId == sid);
            if (s is null) return Results.NotFound(new { error = "CommonSessionNotFound", sessionId = sid });
            var mins = expireMinutes.GetValueOrDefault(250);   // nguá»“n: 15000000 ms
            var expired = (DateTime.Now - s.DateTimeLastAccess).TotalMilliseconds > mins * 60000.0;
            if (expired)
                return Results.Ok(new { valid = false, error = "CommonSessionExpired", sessionId = sid,
                    dateTimeLastAccess = s.DateTimeLastAccess, dateTimeNow = DateTime.Now,
                    totalMilliseconds = (DateTime.Now - s.DateTimeLastAccess).TotalMilliseconds });
            return Results.Ok(new { valid = true, sessionId = sid, s.UserCode, s.DateTimeLastAccess });
        }).RequireAuthorization();


        // ===== đŸ”´ #1515 `SysSessionUpdate` (LIVE, `HTCWSCarSv/WSCarSv.asmx.cs:1571`) â€” Cáº¬P NHáº¬T THá»œI ÄIá»‚M TRUY Cáº¬P CUá»I =====
        // Nguá»“n: `TBiz.CConfig.s_cmManager.SetLastAccess(strSessionIdUpdate, Convert.ToDateTime(strDateTimeLastAccess))`.
        //   Nguá»“n KHĂ”NG kiá»ƒm phiĂªn tá»“n táº¡i trÆ°á»›c khi set (SetLastAccess tráº£ bool, bá»‹ bá» qua) â‡’ Mini cÅ©ng KHĂ”NG cháº·n,
        //   chá»‰ ghi khi tĂ¬m tháº¥y dĂ²ng; náº¿u khĂ´ng cĂ³ thĂ¬ tráº£ `updated = false` (khĂ´ng nĂ©m lá»—i) â€” giá»¯ Ä‘Ăºng tĂ­nh "im láº·ng" cá»§a nguá»“n.
        app.MapPost("/api/sessions/update", async (AppSessionUpdateDto dto, AppDbContext db, ITenantContext t) =>
        {
            var sid = (dto.SessionIdUpdate ?? "").Trim();
            if (sid.Length == 0) return Results.BadRequest(new { error = "CommonSessionInvalidSysSessionPassword", sessionId = sid });
            var s = await db.AppSessions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SessionId == sid);
            if (s is null) return Results.Ok(new { updated = false, sessionId = sid });
            s.DateTimeLastAccess = dto.DateTimeLastAccess ?? DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { updated = true, sessionId = sid, s.DateTimeLastAccess });
        }).RequireAuthorization();


        // ===== Wave 2 â€” `SysSessionCleanSessionExpired` (LIVE, `HTCWSCarSv/WSCarSv.asmx.cs:1389-1445`, `WSHTC.asmx.cs:2783-2839`, WinForm `FrmMngSession.cs:84` â†’ `AuthService.cs:194-213`, core `TERP.Utils/Utils.cs:1044-1058`) =====
        // KhĂ¡c `/api/sessions/kill-expired` cÅ© (máº·c Ä‘á»‹nh 30 phĂºt, khĂ´ng kiá»ƒm máº­t kháº©u phiĂªn há»‡ thá»‘ng):
        // nguá»“n kiá»ƒm `strSysSessionPassword == _strConfig_SysSessionPassword` (sai â‡’ `ErrHTC.CommonSessionInvalidSysSessionPassword`)
        // rá»“i dá»n cĂ¡c phiĂªn háº¿t háº¡n theo `_strConfig_SessionTimeoutMilliseconds` = 15000000 ms = 250 phĂºt (khá»›p `#1515`).
        app.MapPost("/api/sessions/clean-expired", async (SysSessionCleanDto dto, AppDbContext db, ITenantContext t) =>
        {
            var cfg = await db.Configs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ConfigKey == "_strConfig_SysSessionPassword");
            var expectedPwd = !string.IsNullOrWhiteSpace(cfg?.ConfigValue)
                ? cfg!.ConfigValue
                : (Environment.GetEnvironmentVariable("SYS_SESSION_PASSWORD") ?? "htc-session-admin");
            if (string.IsNullOrWhiteSpace(dto.SysSessionPassword)
                || !string.Equals(dto.SysSessionPassword, expectedPwd, StringComparison.Ordinal))
                return Results.BadRequest(new { error = "Máº­t kháº©u phiĂªn há»‡ thá»‘ng khĂ´ng há»£p lá»‡.", code = "ErrHTC.CommonSessionInvalidSysSessionPassword" });

            var mins = dto.ExpireMinutes.GetValueOrDefault(250);   // nguá»“n: 15000000 ms = 250 phĂºt
            if (mins <= 0) return Results.BadRequest(new { error = "expireMinutes pháº£i lá»›n hÆ¡n 0." });
            var now = DateTime.Now;
            var cutoff = now.AddMinutes(-mins);
            var expired = await db.AppSessions.Where(x => x.OrgId == t.OrgId && x.DateTimeLastAccess < cutoff).ToListAsync();
            db.AppSessions.RemoveRange(expired);
            await db.SaveChangesAsync();
            var remaining = await db.AppSessions.CountAsync(x => x.OrgId == t.OrgId);
            return Results.Ok(new
            {
                cleaned = expired.Count,
                remaining,
                expireMinutes = mins,
                cutoff,
                sourceMethod = "SysSessionCleanSessionExpired (WSCarSv.asmx.cs:1389-1445; FrmMngSession.cs:84)",
            });
        }).RequireAuthorization();


        // ===== Äá» nghá»‹ cĂ¢n báº±ng kho (StoCBReq â€” port 1:1 FrmMngCBReq, TCMotor/Sales/Purchase) =====
        app.MapGet("/api/stocbreqs", async (AppDbContext db, ITenantContext t, string? status, string? no) =>
        {
            var q = db.StoCBReqs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.CBReqStatus == status);
            if (!string.IsNullOrWhiteSpace(no)) q = q.Where(x => x.CBReqNo.Contains(no!));
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new {
                x.Id, x.CBReqNo, x.CreatedDate, x.CBReqStatus, x.Remark, x.CreatedBy, x.ApprovedAt, x.ApprovedDate, x.ApprovedBy, x.LogLUDateTime, x.LogLUBy,   // #Round126 Â§12
                cars = db.StoCBReqDtls.Count(c => c.OrgId == t.OrgId && c.StoCBReqId == x.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/stocbreqs", async (StoCBReqDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Sto_CBReqCreate_TableDetailBeBlank" });
            var dup = cars.GroupBy(c => c.VIN!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = "Sto_CBReqCreate_DuplicateKeyDetail", vin = dup.Key });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var h = new StoCBReq { OrgId = t.OrgId, CBReqNo = "CBR" + now.ToString("yyMMddHHmmss"), CreatedDate = now, CBReqStatus = "P", Remark = dto.Remark, CreatedBy = by, LogLUDateTime = now, LogLUBy = by };
            db.StoCBReqs.Add(h); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.StoCBReqDtls.Add(new StoCBReqDtl { OrgId = t.OrgId, StoCBReqId = h.Id, VIN = c.VIN!.Trim().ToUpperInvariant(), ModelCode = c.ModelCode, SpecCode = c.SpecCode, EngineNo = c.EngineNo, StorageCodeFrom = c.StorageCodeFrom, StorageCodeTo = c.StorageCodeTo, LoaiThung = c.LoaiThung ?? c.TypeCB, TypeCB = c.TypeCB ?? c.LoaiThung, Remark = c.Remark, LogLUDateTime = now, LogLUBy = by });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.CBReqNo, h.CBReqStatus, h.CreatedDate, h.CreatedBy, h.LogLUDateTime, h.LogLUBy, cars = cars.Count });
        }).RequireAuthorization();


        app.MapGet("/api/stocbreqs/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.StoCBReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CBReqNo == no);
            if (h is null) return Results.NotFound(new { error = "CommonAppData_CBReqNoNotFound", no });
            var cars = await db.StoCBReqDtls.Where(c => c.OrgId == t.OrgId && c.StoCBReqId == h.Id)
                .Select(c => new { c.VIN, c.ModelCode, c.SpecCode, c.EngineNo, c.StorageCodeFrom, c.StorageCodeTo, c.LoaiThung, c.TypeCB, c.Remark, c.CBReqDtlStatus, c.LogLUDateTime, c.LogLUBy }).ToListAsync();
            return Results.Ok(new { h.CBReqNo, h.CreatedDate, h.CBReqStatus, h.Remark, h.CreatedBy, h.ApprovedAt, h.ApprovedDate, h.ApprovedBy, h.LogLUDateTime, h.LogLUBy, count = cars.Count, cars });   // #Round126 Â§12
        }).RequireAuthorization();


        app.MapPost("/api/stocbreqs/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve" or "reject")) return Results.BadRequest(new { error = "action = approve|reject" });
            var h = await db.StoCBReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CBReqNo == no);
            if (h is null) return Results.NotFound(new { error = "CommonAppData_CBReqNoNotFound", no });
            if (h.CBReqStatus != "P") return Results.BadRequest(new { error = "CommonAppData_CBReqStatusNotMatched", status = h.CBReqStatus });

            // đŸ”´ Guard nguá»“n khi DUYá»†T (Biz.HTC.WH.cs:116100-116128): cháº·n náº¿u VIN cá»§a Ä‘á» nghá»‹ nĂ y
            // ÄĂƒ náº±m trong má»™t Lá»†NH Sáº®P Xáº¾P (Ä‘Ă³ng thĂ¹ng) mĂ  dĂ²ng Ä‘Ă³ chÆ°a bá»‹ "R"/"C".
            // Nguá»“n bĂ¡o: "Sto_CBReqApprove_ExistSto_RearrangeCB".
            if (action == "approve")
            {
                var vinsCb = await db.StoCBReqDtls.Where(c => c.OrgId == t.OrgId && c.StoCBReqId == h.Id)
                    .Select(c => c.VIN).ToListAsync();
                var clashRc = await db.StoRearCBDtls
                    .Where(c => c.OrgId == t.OrgId && vinsCb.Contains(c.VIN)
                                && c.RearCBDtlStatus != "R" && c.RearCBDtlStatus != "C")
                    .Select(c => c.VIN).FirstOrDefaultAsync();
                if (clashRc != null)
                    return Results.BadRequest(new { error = "Sto_CBReqApprove_ExistSto_RearrangeCB", vin = clashRc });
            }

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? "system";
            h.CBReqStatus = action == "approve" ? "A" : "R";
            h.ApprovedBy = who;
            h.ApprovedDate = action == "approve" ? now : null;
            h.ApprovedAt = h.ApprovedDate;
            h.LogLUDateTime = now;
            h.LogLUBy = who;
            foreach (var dtl in await db.StoCBReqDtls.Where(c => c.OrgId == t.OrgId && c.StoCBReqId == h.Id).ToListAsync())
            {
                dtl.CBReqDtlStatus = h.CBReqStatus;
                dtl.LogLUDateTime = now;
                dtl.LogLUBy = who;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { h.CBReqNo, h.CBReqStatus, h.ApprovedDate, h.ApprovedBy });
        }).RequireAuthorization();


        // ===== Báº£o hĂ nh xe tá»“n kho (InvCarWarranty â€” port 1:1 FrmMngInv_CarWarranty, TCMotor) =====
        // Theo dĂµi má»‘c báº£o hĂ nh theo VIN (nháº­n/háº¿t lÆ°u kho/giao/báº£o hĂ nh/háº¿t háº¡n HTCV+ÄL) + gá»­i KH xĂ¡c nháº­n BH.
        // #359 parity Foton BizHTC.MasterData.cs (WS WSHTC.64 :44654/44724/44792):
        //   Â· Táº¡o = `Inv_CarWarranty_AddX` (gá»i tá»« luá»“ng bĂ¡n láº»): VIN CHÆ¯A tá»“n táº¡i (myCheck_Inv_CarWarranty FlagExist = Inactive);
        //     CarWarrantyStatus = SORStatus.Pending "P"; CreateDTime/By + LUDateTime/LUBy + LogLU* = lĂºc táº¡o. Port cÅ© upsert ghi Ä‘Ă¨ má»i cá»™t â‡’ bá».
        //   Â· Sá»­a = `Inv_CarWarrantyUpdate` (:17778): nháº­n Báº¢NG dĂ²ng; má»—i dĂ²ng VIN pháº£i tá»“n táº¡i; DealerDateExpired < WarrantyDate
        //     â‡’ `Inv_CarWarrantyUpdate_InvalidValue`; CHá»ˆ ghi WarrantyDate, DealerDateExpired, Remark, LogLU*. Báº£ng rá»—ng â‡’ `_TableDetailBeBlank`.
        //   Â· KĂ­ch hoáº¡t = `Inv_CarWarrantyActive` (:18741): VIN + CustomerPhoneNo pháº£i khá»›p 1 dĂ²ng â‡’ CustomerConfirmDate = hĂ´m nay.
        //     đŸ”´ Lá»–I NGUá»’N ghi nháº­n: cĂ¢u UPDATE viáº¿t `where (1=1);` rá»“i `and mwp.VIN = @strVIN` á»Ÿ statement SAU â‡’ T-SQL lá»—i cĂº phĂ¡p, cáº£ batch
        //     khĂ´ng cháº¡y (náº¿u cháº¡y Ä‘Æ°á»£c thĂ¬ cáº­p nháº­t Má»ŒI dĂ²ng). Port theo Ă Äá»NH (lá»c Ä‘Ăºng VIN). Gá»i WS CarSv UpdateWarrantyRegistrationDate_SBHOnline
        //     (há»‡ ngoĂ i) KHĂ”NG port.
        //   â ï¸ myCommon_CheckHTCDirect cá»§a Update chÆ°a port (ná»£ RBAC chung).
        app.MapGet("/api/invcarwarranties", async (AppDbContext db, ITenantContext t, string? vin, string? dealer, string? model, string? status) =>
        {
            var q = db.InvCarWarranties.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.VIN.Contains(vin!));
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.CarWarrantyStatus == status);
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new {
                x.Id, x.VIN, x.PlateNo, x.ModelCode, x.SpecCode, x.DealerCode, x.DealerCodeBuyer,
                x.ReceiveDate, x.StoreDateExpired, x.DeliveryDate, x.WarrantyDate, x.CustomerConfirmDate, x.HTCVDateExpired, x.DealerDateExpired,
                x.WarrantyKm, x.ColorCode, x.EngineNo, x.WarrantyType, x.Remark, x.CustomerCode, x.CustomerName, x.CustomerPhoneNo, x.ZaloID,
                x.CarWarrantyStatus, x.CreateDTime, x.CreateBy, x.LUDateTime, x.LUBy, x.LogLUDateTime, x.LogLUBy
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, confirmed = items.Count(x => x.CustomerConfirmDate != null), items });
        }).RequireAuthorization();


        // Táº¡o â€” Inv_CarWarranty_AddX
        app.MapPost("/api/invcarwarranties", async (InvCarWarrantyDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var vin = (dto.VIN ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(vin)) return Results.BadRequest(new { error = "ChÆ°a nháº­p VIN." });
            if (await db.InvCarWarranties.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vin))
                return Results.BadRequest(new { error = $"VIN {vin} Ä‘Ă£ cĂ³ báº£n ghi báº£o hĂ nh.", code = "myCheck_Inv_CarWarranty_FlagExist", VIN = vin });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            static string? P(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim().ToUpperInvariant();   // StdParam
            var row = new InvCarWarranty
            {
                OrgId = t.OrgId, VIN = vin, PlateNo = dto.PlateNo, ModelCode = P(dto.ModelCode), SpecCode = P(dto.SpecCode), DealerCode = P(dto.DealerCode),
                DealerCodeBuyer = dto.DealerCodeBuyer, ReceiveDate = dto.ReceiveDate, StoreDateExpired = dto.StoreDateExpired, DeliveryDate = dto.DeliveryDate,
                WarrantyDate = dto.WarrantyDate, CustomerConfirmDate = null, HTCVDateExpired = dto.HTCVDateExpired, DealerDateExpired = dto.DealerDateExpired,
                WarrantyKm = dto.WarrantyKm, ColorCode = P(dto.ColorCode), EngineNo = P(dto.EngineNo), WarrantyType = P(dto.WarrantyType), Remark = dto.Remark,
                CustomerCode = dto.CustomerCode, CustomerName = dto.CustomerName, CustomerPhoneNo = dto.CustomerPhoneNo, ZaloID = dto.ZaloID,
                CarWarrantyStatus = "P", CreateDTime = now, CreateBy = who, LUDateTime = now, LUBy = who, LogLUDateTime = now, LogLUBy = who
            };
            db.InvCarWarranties.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.VIN, row.ModelCode, row.CarWarrantyStatus, row.ZaloID });
        }).RequireAuthorization();


        // Sá»­a hĂ ng loáº¡t â€” Inv_CarWarrantyUpdate
        app.MapPost("/api/invcarwarranties/update", async (InvCarWarrantyUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = dto.Inv_CarWarranty ?? new();
            if (rows.Count < 1) return Results.BadRequest(new { error = "Báº£ng dá»¯ liá»‡u rá»—ng.", code = "Inv_CarWarrantyUpdate_TableDetailBeBlank" });
            var targets = new List<(InvCarWarranty row, InvCarWarrantyUpdateRow input)>();
            foreach (var r in rows)
            {
                var vin = (r.VIN ?? "").Trim().ToUpperInvariant();
                if (r.WarrantyDate is null || r.DealerDateExpired is null)
                    return Results.BadRequest(new { error = $"VIN {vin}: thiáº¿u ngĂ y báº£o hĂ nh / ngĂ y háº¿t háº¡n ÄL.", code = "Inv_CarWarrantyUpdate_InvalidValue", VIN = vin });   // Convert.ToDateTime nĂ©m lá»—i
                if (r.DealerDateExpired < r.WarrantyDate)
                    return Results.BadRequest(new { error = $"VIN {vin}: ngĂ y háº¿t háº¡n Ä‘áº¡i lĂ½ nhá» hÆ¡n ngĂ y báº£o hĂ nh.", code = "Inv_CarWarrantyUpdate_InvalidValue", VIN = vin, r.WarrantyDate, r.DealerDateExpired });
                var row = await db.InvCarWarranties.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin);
                if (row is null) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y VIN {vin}.", code = "myCheck_Inv_CarWarranty_NotExist", VIN = vin });
                targets.Add((row, r));
            }
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            foreach (var (row, r) in targets)
            {
                row.WarrantyDate = r.WarrantyDate; row.DealerDateExpired = r.DealerDateExpired; row.Remark = r.Remark;
                row.LogLUDateTime = now; row.LogLUBy = who;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated = targets.Count });
        }).RequireAuthorization();


        // KĂ­ch hoáº¡t báº£o hĂ nh (KH xĂ¡c nháº­n) â€” Inv_CarWarrantyActive
        app.MapPost("/api/invcarwarranties/active", async (InvCarWarrantyActiveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var vin = (dto.VIN ?? "").Trim().ToUpperInvariant();
            var phone = (dto.CustomerPhoneNo ?? "").Trim().ToUpperInvariant();
            if (vin.Length == 0) return Results.BadRequest(new { error = "ChÆ°a nháº­p VIN.", code = "Inv_CarWarrantyActive_InputVINNotFound" });
            if (phone.Length == 0) return Results.BadRequest(new { error = "ChÆ°a nháº­p SÄT khĂ¡ch hĂ ng.", code = "Inv_CarWarrantyActive_InputCustomerPhoneNoNotFound" });
            var row = await db.InvCarWarranties.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin && x.CustomerPhoneNo == phone);
            if (row is null) return Results.BadRequest(new { error = "VIN vĂ  SÄT khĂ¡ch hĂ ng khĂ´ng khá»›p.", code = "Inv_CarWarrantyActive_VINAndCustomerPhoneNoNotFound", VIN = vin, CustomerPhoneNo = phone });
            row.CustomerConfirmDate = DateTime.Today; row.LogLUDateTime = DateTime.Now; row.LogLUBy = user.Identity?.Name ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.VIN, row.CustomerConfirmDate });
        }).RequireAuthorization();


        // Route cÅ© xĂ¡c nháº­n theo Id (khĂ´ng kiá»ƒm SÄT) â€” nguá»“n khĂ´ng cĂ³ â‡’ trá» sang /active.
        app.MapPost("/api/invcarwarranties/{id}/confirm", (long id) => Results.BadRequest(new
        {
            error = "KĂ­ch hoáº¡t báº£o hĂ nh pháº£i qua /api/invcarwarranties/active (VIN + SÄT khĂ¡ch hĂ ng, Inv_CarWarrantyActive).", route = "/api/invcarwarranties/active"
        })).RequireAuthorization();


        // ===== đŸ†đŸ”´ #Round148 Master loáº¡i thĂ¹ng (LoaiThungMst â€” port 1:1 FrmMst_LoaiThung, TCMotor / 20160708.z1.Upgrade.MstLoaiThung.sql) =====
        app.MapGet("/api/loaithungs", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.LoaiThungMsts.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.LoaiThung.Contains(q!) || x.TenLoaiThung!.Contains(q!));
            var items = await qry.OrderBy(x => x.LoaiThung).Take(500)
                .Select(x => new { x.Id, x.LoaiThung, x.TenLoaiThung, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #Round148 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/loaithungs/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.LoaiThungMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LoaiThung == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_LoaiThung_NotFound", code = c });
            return Results.Ok(new { row.Id, row.LoaiThung, row.TenLoaiThung, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/loaithungs", async (LoaiThungDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.LoaiThung ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "LoaiThung", message = "ChÆ°a nháº­p mĂ£ loáº¡i thĂ¹ng." });
            var name = (dto.TenLoaiThung ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "TenLoaiThung", message = "ChÆ°a nháº­p tĂªn loáº¡i thĂ¹ng." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa != "0" && fa != "1") return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", field = "FlagActive", message = "FlagActive chá»‰ Ä‘Æ°á»£c lĂ  0 hoáº·c 1." });

            var who = user.Identity?.Name ?? "WSHTC";
            var now = DateTime.Now;
            var row = await db.LoaiThungMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LoaiThung == code);
            var updated = row is not null;
            if (row is null)
            {
                row = new LoaiThungMst
                {
                    OrgId = t.OrgId,
                    LoaiThung = code,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? who
                };
                db.LoaiThungMsts.Add(row);
            }
            row.TenLoaiThung = name;
            row.FlagActive = fa;
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.LoaiThung, row.TenLoaiThung, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt,
                updated, saved = true
            });
        }).RequireAuthorization();


        app.MapPost("/api/loaithungs/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.LoaiThungMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_LoaiThung_NotFound", id });
            var who = user.Identity?.Name ?? "WSHTC";
            var now = DateTime.Now;
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.LoaiThung, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/loaithungs/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.LoaiThungMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LoaiThung == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_LoaiThung_NotFound", code = c });
            var who = user.Identity?.Name ?? "WSHTC";
            var now = DateTime.Now;
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.LoaiThung, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/loaithungs/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.LoaiThungMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LoaiThung == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_LoaiThung_NotFound", code = c });
            db.LoaiThungMsts.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, code = c });
        }).RequireAuthorization();


        // ===== ThĂ´ng bĂ¡o giao xe (MsgDlvCar â€” port 1:1 FrmMngMsgDeliveryCar, TCMotor/Sales/Logistic) =====
        // HTC/NPP gá»­i thĂ´ng bĂ¡o giao xe (kĂ¨m danh sĂ¡ch xe) tá»›i Ä‘áº¡i lĂ½; Ä‘áº¡i lĂ½ theo dĂµi + Ä‘Ă¡nh dáº¥u Ä‘Ă£ Ä‘á»c.
        app.MapGet("/api/msgdlvcars", async (AppDbContext db, ITenantContext t, string? dealer, string? msType, string? read) =>
        {
            var q = db.MsgDlvCars.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(msType)) q = q.Where(x => x.MsType == msType);
            if (!string.IsNullOrWhiteSpace(read)) q = q.Where(x => x.MsReadStatus == read);
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new {
                x.Id, x.MsDlvNo, x.MsDateTime, x.DealerCode, x.MsType, x.MsReadStatus, x.SendBy, x.ReadAt,
                cars = db.MsgDlvCarDtls.Count(c => c.OrgId == t.OrgId && c.MsgDlvCarId == x.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, unread = items.Count(x => x.MsReadStatus == "N"), items });
        }).RequireAuthorization();


        app.MapPost("/api/msgdlvcars", async (MsgDlvCarDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½." });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.CarId)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ xe trong thĂ´ng bĂ¡o." });
            var dup = cars.GroupBy(c => c.CarId!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"CarId {dup.Key} bá»‹ trĂ¹ng!" });
            var msType = dto.MsType == "C" ? "C" : "M";
            var dealerCode = dto.DealerCode.Trim().ToUpperInvariant();

            // ===== đŸ”´ #5862 4 GUARD thiáº¿u, Ä‘á»‘i chiáº¿u `Msg_MessageDeliveryCarCreate` (BizHTC.DeliveryMess.cs:484) =====
            // 1) guard InvalidDealerCode (567-591): Ä‘áº¡i lĂ½ PHáº¢I tá»“n táº¡i + FlagActive='1'.
            var dealerOk = await db.Dealers.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealerCode && x.FlagActive == "1");
            if (!dealerOk) return Results.BadRequest(new { error = $"Äáº¡i lĂ½ '{dealerCode}' khĂ´ng tá»“n táº¡i hoáº·c khĂ´ng hoáº¡t Ä‘á»™ng." });

            var carRows = new List<CarVinMaster>();
            foreach (var c in cars)
            {
                var carId = c.CarId!.Trim();
                // 2) guard myCar_CheckCar (676-688 cho MESSAGE, 947-958 cho CANCEL): xe PHáº¢I tá»“n táº¡i + FlagActive='1'
                //    + DealerCode khá»›p; VINFreeStatus Ä‘áº£o chiá»u theo loáº¡i â€” MESSAGE Ä‘Ă²i '0' (Ä‘Ă£ háº¿t tá»± do, tá»©c Ä‘Ă£
                //    gĂ¡n/map), CANCEL Ä‘Ă²i '1' (cĂ²n tá»± do). KhoĂ¡ theo CarId (nguá»“n khoĂ¡ theo Car_Car.CarId).
                var car = await db.CarVinMasters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CarId == carId && x.FlagActive == "1");
                if (car is null) return Results.BadRequest(new { error = $"CarId '{carId}' khĂ´ng tá»“n táº¡i hoáº·c khĂ´ng hoáº¡t Ä‘á»™ng." });
                var errKeyCarIdDealer = msType == "C" ? "Msg_MessageDeliveryCarCreate_Cancel_CarIdExistOtherDealer" : "Msg_MessageDeliveryCarCreate_CarIdExistOtherDealer";
                if (!string.Equals(car.DealerCode, dealerCode, StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = $"CarId '{carId}' thuá»™c Ä‘áº¡i lĂ½ khĂ¡c ('{car.DealerCode}').", errorCode = errKeyCarIdDealer });
                var requiredVinFree = msType == "C" ? "1" : "0";
                if (car.VINFreeStatus != requiredVinFree)
                    return Results.BadRequest(new { error = msType == "C"
                        ? $"CarId '{carId}' chÆ°a Ä‘Æ°á»£c giáº£i phĂ³ng (VINFreeStatus) nĂªn khĂ´ng huá»· Ä‘Æ°á»£c thĂ´ng bĂ¡o."
                        : $"CarId '{carId}' cĂ²n tá»± do (VINFreeStatus), chÆ°a thá»ƒ thĂ´ng bĂ¡o giao xe." });

                if (msType != "C")
                {
                    // 3) guard ExistCDOD (707-738, chá»‰ nhĂ¡nh MESSAGE): xe KHĂ”NG Ä‘Æ°á»£c cĂ³ lá»‡nh giao xe (LXX) cĂ²n sá»‘ng
                    //    (Car_DeliveryOrderDetail.ConfirmStatus not in ('R','C')).
                    var hasLiveDo = await (from oc in db.DeliveryOrderCars
                                           join o in db.DeliveryOrders on oc.DoId equals o.Id
                                           where oc.OrgId == t.OrgId && oc.CarId == carId && oc.ConfirmStatus != "R" && oc.ConfirmStatus != "C"
                                           select oc.Id).AnyAsync();
                    if (hasLiveDo) return Results.BadRequest(new { error = $"CarId '{carId}' Ä‘ang cĂ³ lá»‡nh giao xe (LXX) cĂ²n hiá»‡u lá»±c, khĂ´ng thĂ´ng bĂ¡o láº¡i Ä‘Æ°á»£c." });
                }

                // 4) guard ExistOther (770-801, chá»‰ nhĂ¡nh MESSAGE): CHÆ¯A cĂ³ thĂ´ng bĂ¡o khĂ¡c cĂ¹ng cáº·p (VIN, CarId) â€” khoĂ¡ TOĂ€N Báº¢NG,
                //    khĂ´ng giá»›i háº¡n theo MsDlvNo (nguá»“n khĂ´ng lá»c theo phiáº¿u hiá»‡n hĂ nh).
                if (msType != "C" && !string.IsNullOrWhiteSpace(c.VIN))
                {
                    var vin = c.VIN!.Trim();
                    var dupNotified = await db.MsgDlvCarDtls.AnyAsync(x => x.OrgId == t.OrgId && x.CarId == carId && x.VIN == vin);
                    if (dupNotified) return Results.BadRequest(new { error = $"CarId '{carId}' / VIN '{vin}' Ä‘Ă£ cĂ³ thĂ´ng bĂ¡o giao xe trÆ°á»›c Ä‘Ă³." });
                }
                carRows.Add(car);
            }

            // 5) TĂ­nh DateExpiredDlvCar (+5 ngĂ y lĂ m viá»‡c theo Mst_Calendar cho SO Plan + Dealer payment)
            var expiredDates = new List<DateTime?>();
            var msDate = DateTime.Today;
            List<MstCalendar>? cachedWorkingDays = null;
            for (int i = 0; i < cars.Count; i++)
            {
                var car = carRows[i];
                if (msType == "C")
                {
                    var isPlanDealerCancel = !string.IsNullOrWhiteSpace(car.SOCode) && await (from s in db.SalesOrders
                                              where s.OrgId == t.OrgId && s.SoCode == car.SOCode && (s.OrderType == "Plan" || s.OrderType == "PLAN") && (s.PayType == "Dealer" || s.PayType == "DLR" || s.PayType == "VONDAILY")
                                              select s.Id).AnyAsync();
                    if (isPlanDealerCancel)
                    {
                        car.DateExpiredDlvCar = null;
                    }
                    expiredDates.Add(null);
                }
                else
                {
                    var isPlanDealer = !string.IsNullOrWhiteSpace(car.SOCode) && await (from s in db.SalesOrders
                                       where s.OrgId == t.OrgId && s.SoCode == car.SOCode && (s.OrderType == "Plan" || s.OrderType == "PLAN") && (s.PayType == "Dealer" || s.PayType == "DLR" || s.PayType == "VONDAILY")
                                       select s.Id).AnyAsync();
                    if (isPlanDealer)
                    {
                        if (cachedWorkingDays is null)
                        {
                            cachedWorkingDays = await db.MstCalendars
                                .Where(x => x.OrgId == t.OrgId && (x.CalendarType == "WorkingDay" || x.CalendarType == "WORKINGDAY") && x.StatusValue == "0" && x.Date >= msDate)
                                .OrderBy(x => x.Date)
                                .AsNoTracking().ToListAsync();
                        }
                        const int nDayT = 5;
                        if (cachedWorkingDays.Count <= nDayT)
                        {
                            return Results.BadRequest(new
                            {
                                error = "ChÆ°a thiáº¿t láº­p Ä‘á»§ ngĂ y lĂ m viá»‡c trong lá»‹ch cho DateExpiredDlvCar (+5 ngĂ y lĂ m viá»‡c).",
                                errorCode = "Msg_MessageDeliveryCarCreate_WorkingDayNotBeSet"
                            });
                        }
                        var expDate = cachedWorkingDays[nDayT].Date;
                        car.DateExpiredDlvCar = expDate;
                        expiredDates.Add(expDate);
                    }
                    else
                    {
                        expiredDates.Add(null);
                    }
                }
            }

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var h = new MsgDlvCar { OrgId = t.OrgId, MsDlvNo = "MSG" + DateTime.Now.ToString("yyMMddHHmmss"), MsDateTime = DateTime.Now, DealerCode = dealerCode, MsType = msType, MsReadStatus = "N", SendBy = by };
            db.MsgDlvCars.Add(h); await db.SaveChangesAsync();
            for (int i = 0; i < cars.Count; i++)
            {
                var c = cars[i]; var car = carRows[i];
                var expDate = expiredDates[i];
                // CarSpecCode/CarColorCode DáºªN XUáº¤T tá»« Car_Car/Car_VIN (dĂ²ng 704-706), khĂ´ng tin client.
                db.MsgDlvCarDtls.Add(new MsgDlvCarDtl
                {
                    OrgId = t.OrgId, MsgDlvCarId = h.Id, CarId = c.CarId!.Trim(), VIN = string.IsNullOrWhiteSpace(c.VIN) ? null : c.VIN!.Trim(),
                    CarSpecCode = car.SpecCode ?? c.CarSpecCode, CarColorCode = car.ColorCode ?? c.CarColorCode, CQEndDate = c.CQEndDate,
                    DateExpiredDlvCar = expDate ?? c.DateExpiredDlvCar,
                });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { h.MsDlvNo, h.MsType, cars = cars.Count,
                debtNote = "ÄĂƒ TRáº¢ Ná»¢: DateExpiredDlvCar (+5 ngĂ y lĂ m viá»‡c qua Mst_Calendar) Ä‘Ă£ tĂ­nh vĂ  lÆ°u vĂ o CarVinMaster + MsgDlvCarDtl cho SO Plan+Dealer; huá»· vá» null khi msType=C; guard Msg_MessageDeliveryCarCreate_WorkingDayNotBeSet khi thiáº¿u ngĂ y." });
        }).RequireAuthorization();


        app.MapGet("/api/msgdlvcars/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.MsgDlvCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MsDlvNo == no);
            if (h is null) return Results.NotFound(new { no });
            var cars = await db.MsgDlvCarDtls.Where(c => c.OrgId == t.OrgId && c.MsgDlvCarId == h.Id)
                .Select(c => new { c.CarId, c.VIN, c.CarSpecCode, c.CarColorCode, c.CQEndDate, c.DateExpiredDlvCar }).ToListAsync();
            return Results.Ok(new { h.MsDlvNo, h.MsDateTime, h.DealerCode, h.MsType, h.MsReadStatus, h.SendBy, h.ReadAt, count = cars.Count, cars });   // #1376 Â§12
        }).RequireAuthorization();


        // ÄĂ¡nh dáº¥u Ä‘Ă£ Ä‘á»c thĂ´ng bĂ¡o.
        app.MapPost("/api/msgdlvcars/{no}/read", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.MsgDlvCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MsDlvNo == no);
            if (h is null) return Results.NotFound(new { no });
            h.MsReadStatus = "Y"; h.ReadAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.MsDlvNo, h.MsReadStatus, h.ReadAt });
        }).RequireAuthorization();


        // ===== Master loáº¡i há»£p Ä‘á»“ng (ContractTypeMst â€” port 1:1 FrmMst_ContractType, TCMotor) =====
        app.MapGet("/api/contracttypes", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.ContractTypeMsts.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.ContractType.Contains(q!) || x.ContractTypeDesc!.Contains(q!));
            var items = await qry.OrderBy(x => x.ContractType).Take(500)
                .Select(x => new { x.Id, x.ContractType, x.ContractTypeDesc, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #1278 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/contracttypes/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.ContractTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ContractType == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_ContractType_CheckDB_ContractTypeNotFound", message = $"KhĂ´ng tĂ¬m tháº¥y loáº¡i há»£p Ä‘á»“ng {c}." });
            return Results.Ok(new { row.Id, row.ContractType, row.ContractTypeDesc, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/contracttypes", async (ContractTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.ContractType ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ChÆ°a nháº­p mĂ£ loáº¡i há»£p Ä‘á»“ng." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.Mst_ContractType_CheckDB_FlagActiveNotMatch", message = "FlagActive chá»‰ nháº­n 0 hoáº·c 1." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = await db.ContractTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ContractType == code);
            if (row is null)
            {
                row = new ContractTypeMst
                {
                    OrgId = t.OrgId,
                    ContractType = code,
                    ContractTypeDesc = dto.ContractTypeDesc,
                    FlagActive = fa,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? who,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    UpdatedAt = now
                };
                db.ContractTypeMsts.Add(row);
            }
            else
            {
                row.ContractTypeDesc = dto.ContractTypeDesc;
                row.FlagActive = fa;
                row.LogLUDateTime = now;
                row.LogLUBy = who;
                row.UpdatedAt = now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ContractType, row.ContractTypeDesc, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/contracttypes/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.ContractTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_ContractType_CheckDB_ContractTypeNotFound", id });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ContractType, row.FlagActive, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/contracttypes/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.ContractTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ContractType == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_ContractType_CheckDB_ContractTypeNotFound", code = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ContractType, row.FlagActive, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapDelete("/api/contracttypes/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.ContractTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ContractType == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_ContractType_CheckDB_ContractTypeNotFound", code = c });
            db.ContractTypeMsts.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();


        // #5248 â€” re-verify: Mst_DOATSettingTime_Add (BizHTC.MasterData.cs:14377-14435) set báº£n ghi má»›i
        // FlagActive="1" Rá»’I deactivate Má»ŒI báº£n ghi khĂ¡c (:14419-14434) â€” táº¡i 1 thá»i Ä‘iá»ƒm chá»‰ ÄĂNG 1 báº£n ghi
        // active. Mst_DOATSettingTime_Get chá»‰ tráº£ báº£n ghi FlagActive="1" (SQL :14221), khĂ´ng pháº£i "200 gáº§n nháº¥t".
        // DOATSTNo sinh qua DB sequence dáº¡ng {yyMM}DOATST{seq:00000} (Seq_DOATSTNo, BizHTC.MasterData.cs:197/241-251)
        // â€” port cÅ© dĂ¹ng "DOAT"+giá»:phĂºt:giĂ¢y client-side, sai thuáº­t toĂ¡n + cĂ³ rá»§i ro trĂ¹ng mĂ£ cĂ¹ng giĂ¢y.
        app.MapGet("/api/doatsettingtimes", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.DOATSettingTimes.Where(x => x.OrgId == t.OrgId).OrderByDescending(x => x.Id).Take(200)
                .Select(x => new { x.Id, x.DOATSTNo, x.FlagFirstRunTime, x.FlagSecondRunTime, x.FlagActive, x.CreatedAt }).ToListAsync();
            // Nguá»“n chá»‰ quan tĂ¢m Ä‘Ăºng 1 báº£n ghi active â€” "latest" PHáº¢I lĂ  báº£n ghi Ä‘Ă³, khĂ´ng pháº£i báº£n ghi má»›i táº¡o gáº§n nháº¥t theo Id.
            var active = items.FirstOrDefault(x => x.FlagActive == "1");
            return Results.Ok(new { count = items.Count, latest = active, items });
        }).RequireAuthorization();


        app.MapPost("/api/doatsettingtimes", async (DOATSettingTimeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var yyMM = now.ToString("yyMM");
            var counter = await db.SeqCounters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SeqTableName == "Seq_DOATSTNo");
            if (counter is null) { counter = new SeqCounter { OrgId = t.OrgId, SeqTableName = "Seq_DOATSTNo", LastValue = 0 }; db.SeqCounters.Add(counter); }
            counter.LastValue += 1;
            var no = $"{yyMM}DOATST{(counter.LastValue % 100000):00000}";

            // Guard nguá»“n: báº£n ghi má»›i active, má»i báº£n ghi khĂ¡c bá»‹ deactivate.
            var othersActive = await db.DOATSettingTimes.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1").ToListAsync();
            foreach (var x in othersActive) { x.FlagActive = "0"; x.LogLUDateTime = now; x.LogLUBy = by; }

            var row = new DOATSettingTime {
                OrgId = t.OrgId, DOATSTNo = no,
                FlagFirstRunTime = dto.FlagFirstRunTime == true ? "1" : "0",
                FlagSecondRunTime = dto.FlagSecondRunTime == true ? "1" : "0",
                FlagActive = "1", CreatedBy = by, CreatedAt = now,
            };
            db.DOATSettingTimes.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DOATSTNo, row.FlagFirstRunTime, row.FlagSecondRunTime, row.FlagActive });
        }).RequireAuthorization();


        // ===== Lá»‹ch sá»­ chĂ­nh sĂ¡ch Ä‘Æ¡n hĂ ng theo xe (CarHisOrderPolicy â€” port 1:1 FrmMngHisOrderPolicy, TCMotor/Sales/Purchase) =====
        // Tra cá»©u chĂ­nh sĂ¡ch Ä‘Æ¡n hĂ ng Ă¡p cho tá»«ng xe (theo SO/CarId) + ghi nháº­n (record) 1 láº§n Ă¡p chĂ­nh sĂ¡ch kĂ¨m log kiá»ƒm toĂ¡n.
        app.MapGet("/api/carhisorderpolicies", async (AppDbContext db, ITenantContext t, string? soCode, string? carId, string? policy) =>
        {
            var q = db.CarHisOrderPolicies.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(soCode)) q = q.Where(x => x.SOCode.Contains(soCode!));
            if (!string.IsNullOrWhiteSpace(carId)) q = q.Where(x => x.CarId.Contains(carId!));
            if (!string.IsNullOrWhiteSpace(policy)) q = q.Where(x => x.OrderPolicyCode.Contains(policy!) || x.OrderPolicyName!.Contains(policy!));
            var items = await q.OrderByDescending(x => x.LogLUDateTime).ThenByDescending(x => x.Id).Take(500).Select(x => new {
                x.Id, x.SOCode, x.CarId, x.ModelCode, x.SpecCode, x.SpecDescription, x.CrtTypeCode, x.ColorCode, x.ColorName,
                x.OrderPolicyCode, x.OrderPolicyName, x.ApprovedDate, x.LogLUBy, x.LogLUDateTime
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, cars = items.Select(x => x.CarId).Distinct().Count(), items });
        }).RequireAuthorization();


        app.MapPost("/api/carhisorderpolicies", async (CarHisOrderPolicyDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.CarId)) return Results.BadRequest(new { error = "ChÆ°a nháº­p CarId." });
            if (string.IsNullOrWhiteSpace(dto.OrderPolicyCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ chĂ­nh sĂ¡ch Ä‘Æ¡n hĂ ng." });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? user.FindFirst("sub")?.Value ?? "system";
            var row = new CarHisOrderPolicy {
                OrgId = t.OrgId, SOCode = (dto.SOCode ?? "").Trim(), CarId = dto.CarId.Trim(),
                ModelCode = dto.ModelCode, SpecCode = dto.SpecCode, SpecDescription = dto.SpecDescription, CrtTypeCode = dto.CrtTypeCode,
                ColorCode = dto.ColorCode, ColorName = dto.ColorName,
                OrderPolicyCode = dto.OrderPolicyCode.Trim(), OrderPolicyName = dto.OrderPolicyName,
                ApprovedDate = dto.ApprovedDate, LogLUBy = by, LogLUDateTime = DateTime.Now
            };
            db.CarHisOrderPolicies.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.CarId, row.OrderPolicyCode, row.LogLUBy, row.LogLUDateTime });
        }).RequireAuthorization();


        // ===== #10393 Sao kĂª ngĂ¢n hĂ ng (BankStatementLine â€” port 1:1 FrmBank_BankStatement, TCMotor/Sales/Payment
        // DMSales.Foton; biz `Bank_BankStatement_Add/_UpdActVoucherCode/_UpdRemittanceDetail/_DeleteMulti`,
        // BizHTC.MasterData.cs:9895/10393/10729/11066) =====
        // đŸ”´ [ná»£ port, sá»­a 05/10/2026, #10393] `BStatementNo` KHĂ”NG pháº£i sá»‘ sao kĂª/lĂ´ do ngÆ°á»i dĂ¹ng nháº­p â€” nguá»“n
        // `StdDataInTable` KHĂ”NG Ä‘á»c cá»™t nĂ y tá»« client (dĂ²ng bá»‹ comment), mĂ  SINH Má»–I DĂ’NG má»™t mĂ£ riĂªng qua
        // `Seq_Common_MyGet(TConst.SequenceTypeDMS.BStmNo)` NGAY TRONG vĂ²ng láº·p tá»«ng dĂ²ng (:10135-10186) â€” tá»©c
        // Má»–I DĂ’NG sao kĂª cĂ³ `BStatementNo` RIĂNG, khĂ´ng pháº£i má»™t mĂ£ chung cho cáº£ lĂ´. Báº£n port cÅ© báº¯t client
        // gá»­i 1 `BStatementNo` chung cho cáº£ batch â€” sai háº³n mĂ´ hĂ¬nh nguá»“n. Äá»‹nh dáº¡ng chuá»—i CHĂNH XĂC cá»§a nguá»“n
        // náº±m trong báº£ng cáº¥u hĂ¬nh sequence phĂ­a DB (khĂ´ng cĂ³ trong mĂ£ C#); Mini tá»± Ä‘áº·t khuĂ´n `BSTM<yyMMdd>-NNNN`.
        // đŸ”´ Nguá»“n validate Äáº¦Y Äá»¦ á»Ÿ Cáº¢ hai bÆ°á»›c (chá»n file :524-640 vĂ  lÆ°u :717-830, cĂ¹ng ná»™i dung) â€” port cÅ©
        // KHĂ”NG cĂ³ guard nĂ o: TransactionDate/RemittanceDetail/TransactionCode/AccountReceiveNo/FlagTnxType
        // ("0" hoáº·c "1")/DealerSendCode/DealerReceiveCode báº¯t buá»™c; CreditVal báº¯t buá»™c VĂ€ â‰¥0; DebitVal/BalanceVal
        // náº¿u cĂ³ pháº£i â‰¥0 (rá»—ng thĂ¬ server gĂ¡n 0, theo :10141-10148). AccountingDate/AccountingDetail Bá» COMMENT
        // trong nguá»“n â‡’ khĂ´ng port (Ä‘Ăºng, port cÅ© cÅ©ng khĂ´ng cĂ³ hai cá»™t nĂ y).
        // đŸ”´ BankSendCode/BankReceiveCode náº¿u khĂ¡c rá»—ng PHáº¢I tá»“n táº¡i + Ä‘ang Active trong `Mst_Bank`
        // (`Mst_Bank_CheckDB`, :10163-10183) â€” port cÅ© khĂ´ng kiá»ƒm.
        // đŸ“Œ Dedup TransactionCode trong lĂ´ + bá» dĂ²ng trĂ¹ng vá»›i DB: KHĂ”NG cĂ³ trong nguá»“n (nguá»“n chĂ¨n tháº³ng, cĂ³
        // thá»ƒ trĂ¹ng TransactionCode náº¿u import láº¡i cĂ¹ng file) â€” Mini CHá»¦ Ă giá»¯ safeguard nĂ y (ngÄƒn double-import
        // vĂ´ Ă½), khĂ¡c nguá»“n cĂ³ ghi chĂº rĂµ.
        app.MapGet("/api/bankstatements", async (AppDbContext db, ITenantContext t, string? q, string? bankReceive, string? match, string? dateFrom, string? dateTo) =>
        {
            var qry = db.BankStatementLines.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.RemittanceDetail!.Contains(q) || x.TransactionCode!.Contains(q) || x.BStatementNo.Contains(q) || x.PaymentCodeDMS!.Contains(q));
            if (!string.IsNullOrWhiteSpace(bankReceive)) qry = qry.Where(x => x.BankReceiveCode == bankReceive);
            if (!string.IsNullOrWhiteSpace(match)) qry = qry.Where(x => x.MatchStatus == match);
            if (!string.IsNullOrWhiteSpace(dateFrom)) qry = qry.Where(x => x.TransactionDate!.CompareTo(dateFrom) >= 0);
            if (!string.IsNullOrWhiteSpace(dateTo)) qry = qry.Where(x => x.TransactionDate!.CompareTo(dateTo) <= 0);
            var items = await qry.OrderByDescending(x => x.Id).Take(500).Select(x => new {
                x.Id, x.BStatementNo, x.TransactionDate, x.TransactionCode, x.DebitVal, x.CreditVal, x.BalanceVal,
                x.RemittanceDetail, x.BankReceiveCode, x.AccountReceiveNo, x.AccountSendName, x.PaymentCodeDMS, x.MatchStatus, x.FlagTnxType,
                x.ActVoucherCode, x.Remark, x.BSStatus
            }).ToListAsync();
            var totDebit = items.Sum(x => x.DebitVal); var totCredit = items.Sum(x => x.CreditVal);
            var matched = items.Count(x => x.MatchStatus == "Y");
            return Results.Ok(new { count = items.Count, totDebit, totCredit, matched, unmatched = items.Count - matched, items });
        }).RequireAuthorization();


        app.MapPost("/api/bankstatements/import", async (BankStatementImportDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var lines = dto.Lines ?? new List<BankStatementRowDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Pháº£i cĂ³ Ă­t nháº¥t 1 dĂ²ng sao kĂª" });

            // Validate Äáº¦Y Äá»¦ theo nguá»“n (gá»™p 2 bÆ°á»›c kiá»ƒm trĂ¹ng ná»™i dung cá»§a form: chá»n file + lÆ°u).
            foreach (var l in lines)
            {
                if (string.IsNullOrWhiteSpace(l.TransactionDate)) return Results.BadRequest(new { error = "Thá»i Ä‘iá»ƒm giao dá»‹ch khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!" });
                if (l.DebitVal is { } dv && dv < 0) return Results.BadRequest(new { error = "Sá»‘ tiá»n ghi ná»£ pháº£i >= 0!" });
                if (l.CreditVal is null) return Results.BadRequest(new { error = "Sá»‘ tiá»n ghi cĂ³ khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!" });
                if (l.CreditVal.Value < 0) return Results.BadRequest(new { error = "Sá»‘ tiá»n ghi cĂ³ pháº£i >= 0!" });
                if (l.BalanceVal is { } bv && bv < 0) return Results.BadRequest(new { error = "Sá»‘ dÆ° pháº£i >= 0!" });
                if (string.IsNullOrWhiteSpace(l.RemittanceDetail)) return Results.BadRequest(new { error = "Ná»™i dung chuyá»ƒn tiá»n khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!" });
                if (string.IsNullOrWhiteSpace(l.TransactionCode)) return Results.BadRequest(new { error = "MĂ£ giao dá»‹ch khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!" });
                if (string.IsNullOrWhiteSpace(l.AccountReceiveNo)) return Results.BadRequest(new { error = "Sá»‘ tĂ i khoáº£n nháº­n khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!" });
                if (string.IsNullOrWhiteSpace(l.FlagTnxType)) return Results.BadRequest(new { error = "Loáº¡i giao dá»‹ch khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!" });
                else if (l.FlagTnxType != "0" && l.FlagTnxType != "1") return Results.BadRequest(new { error = "Loáº¡i giao dá»‹ch chá»‰ nháº­p 0 hoáº·c 1!" });
                if (string.IsNullOrWhiteSpace(l.DealerSendCode)) return Results.BadRequest(new { error = "MĂ£ Ä‘áº¡i lĂ½ gá»­i khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!" });
                if (string.IsNullOrWhiteSpace(l.DealerReceiveCode)) return Results.BadRequest(new { error = "MĂ£ Ä‘áº¡i lĂ½ nháº­p khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!" });
            }

            // Mst_Bank_CheckDB: BankSendCode/BankReceiveCode khĂ¡c rá»—ng pháº£i tá»“n táº¡i + Active.
            var bankCodes = lines.SelectMany(l => new[] { l.BankSendCode, l.BankReceiveCode })
                .Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c!.Trim()).Distinct().ToList();
            if (bankCodes.Count > 0)
            {
                var activeBanks = (await db.MstBanks.Where(x => x.OrgId == t.OrgId && bankCodes.Contains(x.BankCode) && x.FlagActive == "1")
                    .Select(x => x.BankCode).ToListAsync()).ToHashSet();
                foreach (var l in lines)
                {
                    if (!string.IsNullOrWhiteSpace(l.BankSendCode) && !activeBanks.Contains(l.BankSendCode.Trim()))
                        return Results.BadRequest(new { error = $"NgĂ¢n hĂ ng gá»­i {l.BankSendCode} khĂ´ng tá»“n táº¡i hoáº·c ngÆ°ng hoáº¡t Ä‘á»™ng." });
                    if (!string.IsNullOrWhiteSpace(l.BankReceiveCode) && !activeBanks.Contains(l.BankReceiveCode.Trim()))
                        return Results.BadRequest(new { error = $"NgĂ¢n hĂ ng nháº­n {l.BankReceiveCode} khĂ´ng tá»“n táº¡i hoáº·c ngÆ°ng hoáº¡t Ä‘á»™ng." });
                }
            }

            // đŸ“Œ Safeguard RIĂNG cá»§a Mini (nguá»“n khĂ´ng cĂ³): dedup TransactionCode trong lĂ´ + bá» dĂ²ng trĂ¹ng DB.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var dups = new List<string>();
            foreach (var l in lines)
            {
                var tc = l.TransactionCode!.Trim();
                if (!seen.Add(tc)) dups.Add(tc);
            }
            if (dups.Count > 0) return Results.BadRequest(new { error = "TrĂ¹ng mĂ£ giao dá»‹ch trong lĂ´: " + string.Join(", ", dups.Distinct().Take(10)) });
            var existSet = (await db.BankStatementLines.Where(x => x.OrgId == t.OrgId && seen.Contains(x.TransactionCode!))
                .Select(x => x.TransactionCode!).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var who = (partnerUserCode ?? "system").Trim(); var now = DateTime.Now;
            var todayPrefix = $"BSTM{now:yyMMdd}-";
            var existingToday = (await db.BankStatementLines.Where(x => x.OrgId == t.OrgId && x.BStatementNo.StartsWith(todayPrefix))
                .Select(x => x.BStatementNo).ToListAsync()).ToHashSet(StringComparer.Ordinal);
            int added = 0, skipped = 0;
            foreach (var l in lines)
            {
                var tc = l.TransactionCode!.Trim();
                if (existSet.Contains(tc)) { skipped++; continue; }
                db.BankStatementLines.Add(new BankStatementLine {
                    OrgId = t.OrgId, BStatementNo = NextBStatementNo(existingToday, todayPrefix), TransactionDate = l.TransactionDate, TransactionCode = tc,
                    DebitVal = l.DebitVal ?? 0, CreditVal = l.CreditVal!.Value, BalanceVal = l.BalanceVal ?? 0,
                    RemittanceDetail = l.RemittanceDetail, BankSendCode = l.BankSendCode, AccountSendName = l.AccountSendName, AccountSendNo = l.AccountSendNo,
                    BankReceiveCode = l.BankReceiveCode, AccountReceiveName = l.AccountReceiveName, AccountReceiveNo = l.AccountReceiveNo,
                    ActVoucherCode = l.ActVoucherCode, FlagTnxType = l.FlagTnxType, DealerSendCode = l.DealerSendCode, DealerReceiveCode = l.DealerReceiveCode,
                    Remark = l.Remark, BSStatus = "1", MatchStatus = "N", CreatedAt = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who
                });
                added++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { added, skipped });
        }).RequireAuthorization();


        // Port `Bank_BankStatement_UpdActVoucherCode` (:10393) â€” khá»›p TransactionCode, TOĂ€N LĂ” FAIL náº¿u Báº¤T Ká»²
        // mĂ£ nĂ o khĂ´ng tá»“n táº¡i (nguá»“n: left join DB = null â‡’ throw, khĂ´ng lÆ°u pháº§n tĂ¬m tháº¥y Ä‘Æ°á»£c).
        app.MapPost("/api/bankstatements/update-actvoucher", async (BankStatementVoucherUpdateDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.TransactionCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u thay Ä‘á»•i!" });
            var codes = lines.Select(l => l.TransactionCode!.Trim()).Distinct().ToList();
            var rows = await db.BankStatementLines.Where(x => x.OrgId == t.OrgId && codes.Contains(x.TransactionCode!)).ToListAsync();
            var byCode = rows.ToDictionary(x => x.TransactionCode!, StringComparer.OrdinalIgnoreCase);
            var missing = codes.Where(c => !byCode.ContainsKey(c)).ToList();
            if (missing.Count > 0) return Results.BadRequest(new { error = $"MĂ£ giao dá»‹ch khĂ´ng tá»“n táº¡i: {string.Join(", ", missing.Take(10))}." });
            var who = (partnerUserCode ?? "system").Trim(); var now = DateTime.Now;
            foreach (var l in lines)
            {
                var row = byCode[l.TransactionCode!.Trim()];
                row.ActVoucherCode = l.ActVoucherCode;
                row.LogLUDateTime = now; row.LogLUBy = who;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated = lines.Count });
        }).RequireAuthorization();


        // Port `Bank_BankStatement_UpdRemittanceDetail` (:10729) â€” RemittanceDetail báº¯t buá»™c khĂ¡c rá»—ng (nguá»“n:
        // gviewDB_ValidatingEditor); cĂ¹ng luáº­t TOĂ€N LĂ” FAIL náº¿u mĂ£ giao dá»‹ch khĂ´ng tá»“n táº¡i.
        app.MapPost("/api/bankstatements/update-remittance", async (BankStatementRemittanceUpdateDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.TransactionCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u thay Ä‘á»•i!" });
            foreach (var l in lines)
                if (string.IsNullOrWhiteSpace(l.RemittanceDetail))
                    return Results.BadRequest(new { error = $"Ná»™i dung chuyá»ƒn tiá»n lÆ°á»›i dá»¯ liá»‡u khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng! (mĂ£ {l.TransactionCode})" });
            var codes = lines.Select(l => l.TransactionCode!.Trim()).Distinct().ToList();
            var rows = await db.BankStatementLines.Where(x => x.OrgId == t.OrgId && codes.Contains(x.TransactionCode!)).ToListAsync();
            var byCode = rows.ToDictionary(x => x.TransactionCode!, StringComparer.OrdinalIgnoreCase);
            var missing = codes.Where(c => !byCode.ContainsKey(c)).ToList();
            if (missing.Count > 0) return Results.BadRequest(new { error = $"MĂ£ giao dá»‹ch khĂ´ng tá»“n táº¡i: {string.Join(", ", missing.Take(10))}." });
            var who = (partnerUserCode ?? "system").Trim(); var now = DateTime.Now;
            foreach (var l in lines)
            {
                var row = byCode[l.TransactionCode!.Trim()];
                row.RemittanceDetail = l.RemittanceDetail;
                row.LogLUDateTime = now; row.LogLUBy = who;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated = lines.Count });
        }).RequireAuthorization();


        // Äá»‘i soĂ¡t: gĂ¡n mĂ£ thanh toĂ¡n DMS cho 1 dĂ²ng â†’ MatchStatus='Y' (bá» trá»‘ng mĂ£ = huá»· Ä‘á»‘i soĂ¡t)
        app.MapPost("/api/bankstatements/{id}/match", async (long id, BankStatementMatchDto dto, AppDbContext db, ITenantContext t) =>
        {
            var r = await db.BankStatementLines.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (r is null) return Results.NotFound(new { id });
            var code = (dto.PaymentCodeDMS ?? "").Trim();
            r.PaymentCodeDMS = string.IsNullOrEmpty(code) ? null : code;
            r.MatchStatus = string.IsNullOrEmpty(code) ? "N" : "Y";
            await db.SaveChangesAsync();
            return Results.Ok(new { r.Id, r.PaymentCodeDMS, r.MatchStatus });
        }).RequireAuthorization();


        app.MapDelete("/api/bankstatements/{id}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var r = await db.BankStatementLines.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (r is null) return Results.NotFound(new { id });
            db.BankStatementLines.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id });
        }).RequireAuthorization();


        // ===== Äá»‹nh má»©c khuyáº¿n mĂ£i há»™i viĂªn (CustomerPromotion â€” port 1:1 FrmMember, TCMotor/Customer) =====
        app.MapGet("/api/custpromotions", async (AppDbContext db, ITenantContext t, string? card, string? program) =>
        {
            var q = db.CustomerPromotions.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(card)) q = q.Where(x => x.CardNo == card);
            if (!string.IsNullOrWhiteSpace(program)) q = q.Where(x => x.ProgramCode == program);
            var items = await q.OrderBy(x => x.CardNo).ThenBy(x => x.ProgramCode).Take(500).Select(x => new
            {
                x.Id, x.CardNo, x.ProgramCode, x.ProgramName, effDate = x.EffDate.HasValue ? x.EffDate.Value.ToString("yyyy-MM-dd") : "",
                x.QtyAllocated, x.QtyUsed, remain = x.QtyAllocated - x.QtyUsed, x.Remark, x.UpdatedAt   // #1279 Â§12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, totalRemain = items.Sum(i => i.remain), items });
        }).RequireAuthorization();


        // Cáº¥p Ä‘á»‹nh má»©c KM cho tháº» Ă— chÆ°Æ¡ng trĂ¬nh (upsert theo card+program, cá»™ng dá»“n allocated).
        app.MapPost("/api/custpromotions", async (CustPromotionDto dto, AppDbContext db, ITenantContext t) =>
        {
            var card = (dto.CardNo ?? "").Trim(); var prog = (dto.ProgramCode ?? "").Trim();
            if (card == "" || prog == "") return Results.BadRequest(new { error = "Thiáº¿u sá»‘ tháº» hoáº·c mĂ£ chÆ°Æ¡ng trĂ¬nh." });
            if (dto.QtyAllocated < 0) return Results.BadRequest(new { error = "Äá»‹nh má»©c khĂ´ng Ä‘Æ°á»£c Ă¢m." });
            var p = await db.CustomerPromotions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CardNo == card && x.ProgramCode == prog);
            if (p is null) { p = new CustomerPromotion { OrgId = t.OrgId, CardNo = card, ProgramCode = prog }; db.CustomerPromotions.Add(p); }
            // Cá»™ng dá»“n Ä‘á»‹nh má»©c (Ä‘Ăºng comment method + nghiá»‡p vá»¥ cáº¥p thĂªm KM, khĂ´ng ghi Ä‘Ă¨ máº¥t pháº§n Ä‘Ă£ cáº¥p trÆ°á»›c).
            p.ProgramName = dto.ProgramName; p.EffDate = dto.EffDate; p.QtyAllocated += dto.QtyAllocated; p.Remark = dto.Remark; p.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.Id, p.CardNo, p.ProgramCode, remain = p.QtyAllocated - p.QtyUsed });
        }).RequireAuthorization();


        // DĂ¹ng 1 lÆ°á»£t KM: tÄƒng QtyUsed, guard khĂ´ng vÆ°á»£t Ä‘á»‹nh má»©c.
        app.MapPost("/api/custpromotions/{id}/use", async (long id, CustPromotionUseDto dto, AppDbContext db, ITenantContext t) =>
        {
            var p = await db.CustomerPromotions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (p is null) return Results.NotFound(new { id });
            var n = dto.Qty <= 0 ? 1 : dto.Qty;
            if (p.QtyUsed + n > p.QtyAllocated) return Results.BadRequest(new { error = $"VÆ°á»£t Ä‘á»‹nh má»©c (cĂ²n {p.QtyAllocated - p.QtyUsed})." });
            p.QtyUsed += n; p.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.Id, p.QtyUsed, remain = p.QtyAllocated - p.QtyUsed });
        }).RequireAuthorization();


        // ===== Äá» nghá»‹ giao xe (DeliveryRequest â€” port 1:1 FrmNewDR/FrmHTCMngDR/FrmDRApproved, 2010.HTC/Sales) =====
        // #B4 tá»« vá»±ng tráº¡ng thĂ¡i chuáº©n nguá»“n TConst.Stage: P (Chá» duyá»‡t) Â· A (ÄĂ£ duyá»‡t) Â· R (Tá»« chá»‘i) Â· F (HoĂ n táº¥t)
        app.MapGet("/api/deliveryrequests", async (AppDbContext db, ITenantContext t, string? status, string? dealer,
            string? soCode, string? requestNo, DateTime? createdDateFrom, DateTime? createdDateTo, string? carId) =>
        {
            var q = db.DeliveryRequests.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer.Trim());
            if (!string.IsNullOrWhiteSpace(requestNo)) { var rn = requestNo.Trim().ToUpperInvariant(); q = q.Where(x => x.DRNo.Contains(rn)); }
            if (createdDateFrom.HasValue) q = q.Where(x => x.CreatedAt >= createdDateFrom.Value.Date);
            if (createdDateTo.HasValue)
            {
                var toEnd = createdDateTo.Value.TimeOfDay == TimeSpan.Zero ? createdDateTo.Value.Date.AddDays(1).AddTicks(-1) : createdDateTo.Value;
                q = q.Where(x => x.CreatedAt <= toEnd);
            }
            if (!string.IsNullOrWhiteSpace(carId))
            {
                var cid = carId.Trim();
                q = q.Where(x => db.DeliveryRequestDetails.Any(l => l.OrgId == t.OrgId && l.DeliveryRequestId == x.Id && l.CarId.Contains(cid)));
            }
            if (!string.IsNullOrWhiteSpace(soCode))
            {
                var sc = soCode.Trim();
                q = q.Where(x => db.DeliveryRequestDetails.Any(l => l.OrgId == t.OrgId && l.DeliveryRequestId == x.Id && l.SoCode != null && l.SoCode.Contains(sc)));
            }
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.Id, x.DRNo, x.DealerCode, requestDate = x.RequestDate.HasValue ? x.RequestDate.Value.ToString("yyyy-MM-dd") : "", x.Status, x.Note,
                x.CreatedAt, x.UpdatedAt,   // #1307 Â§12
                cars = db.DeliveryRequestDetails.Count(l => l.OrgId == t.OrgId && l.DeliveryRequestId == x.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, pending = items.Count(i => i.Status == "P"), items });
        }).RequireAuthorization();


        app.MapPost("/api/deliveryrequests", async (DeliveryRequestDto dto, AppDbContext db, ITenantContext t) =>
        {
            var cars = dto.Cars ?? new();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Cáº§n Ă­t nháº¥t 1 xe." });
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in cars)
            {
                var cid = (c.CarId ?? "").Trim();
                if (cid == "") return Results.BadRequest(new { error = "CĂ³ dĂ²ng thiáº¿u mĂ£ xe." });
                if (!seen.Add(cid)) return Results.BadRequest(new { error = "TrĂ¹ng mĂ£ xe: " + cid });
            }
            var no = "DR" + DateTime.Now.ToString("yyMMddHHmmss");
            var h = new DeliveryRequest { OrgId = t.OrgId, DRNo = no, DealerCode = dto.DealerCode?.Trim(), RequestDate = dto.RequestDate ?? DateTime.Now, Status = "P" };
            db.DeliveryRequests.Add(h); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.DeliveryRequestDetails.Add(new DeliveryRequestDetail { OrgId = t.OrgId, DeliveryRequestId = h.Id, CarId = c.CarId!.Trim(), SoCode = c.SoCode?.Trim(), ModelCode = c.ModelCode, DeliveryStartDate = c.DeliveryStartDate, Remark = c.Remark, AmountNeg = c.AmountNeg, DODeliveryEndDate = c.DODeliveryEndDate });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.DRNo, h.Status, cars = cars.Count });
        }).RequireAuthorization();


        app.MapGet("/api/deliveryrequests/{id}/cars", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.DeliveryRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            var cars = await db.DeliveryRequestDetails.Where(l => l.OrgId == t.OrgId && l.DeliveryRequestId == id)
                .Select(l => new { l.CarId, l.SoCode, l.ModelCode, deliveryStartDate = l.DeliveryStartDate.HasValue ? l.DeliveryStartDate.Value.ToString("yyyy-MM-dd") : "", l.Remark, l.AmountNeg,
                    dODeliveryEndDate = l.DODeliveryEndDate.HasValue ? l.DODeliveryEndDate.Value.ToString("yyyy-MM-dd") : "" }).ToListAsync();
            return Results.Ok(new { h.DRNo, h.DealerCode, h.RequestDate, h.Status, h.Note, h.CreatedAt, h.UpdatedAt, cars });   // #1414 Â§12
        }).RequireAuthorization();


        app.MapPost("/api/deliveryrequests/{id}/action", async (long id, DRActionDto dto, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.DeliveryRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            var act = (dto.Action ?? "").Trim().ToLowerInvariant();
            // #B4 mĂ£ nguá»“n P/A/R/F: táº¡o má»›i á»Ÿ P (Chá» duyá»‡t), duyá»‡t Pâ†’A, tá»« chá»‘i Pâ†’R, hoĂ n táº¥t Aâ†’F
            (string[] from, string to) rule = act switch
            {
                "approve" => (new[] { "P" }, "A"),
                "reject"  => (new[] { "P" }, "R"),
                "finish"  => (new[] { "A" }, "F"),
                _ => (Array.Empty<string>(), "")
            };
            if (rule.to == "") return Results.BadRequest(new { error = "HĂ nh Ä‘á»™ng khĂ´ng há»£p lá»‡ (approve|reject|finish)." });
            if (!rule.from.Contains(h.Status)) return Results.BadRequest(new { error = $"KhĂ´ng thá»ƒ '{act}' khi Ä‘ang á»Ÿ tráº¡ng thĂ¡i '{h.Status}' (yĂªu cáº§u {string.Join("/", rule.from)})." });
            if (act == "reject" && string.IsNullOrWhiteSpace(dto.Note)) return Results.BadRequest(new { error = "Tá»« chá»‘i pháº£i ghi lĂ½ do." });
            h.Status = rule.to; if (!string.IsNullOrWhiteSpace(dto.Note)) h.Note = dto.Note; h.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.Status });
        }).RequireAuthorization();


        // ===== Dá»± kiáº¿n Ä‘Æ¡n hĂ ng theo thĂ¡ng (EstimateOrder â€” port 1:1 FrmQuanLyDuKienDH, 2010.HTC/Sales) =====
        app.MapGet("/api/estimateorders", async (AppDbContext db, ITenantContext t, string? dealer, string? month, string? status) =>
        {
            var q = db.EstimateOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(month)) q = q.Where(x => x.MonthEstimate == month);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.Id, x.EstOrderNo, x.DealerCode, x.MonthEstimate, x.HtcStaffInCharge, x.Status,
                x.Appr1By, x.Appr1DTime, x.Appr2By, x.Appr2DTime, x.CancelBy, x.CancelDTime, x.CreatedAt,   // #1279 Â§12
                lines = db.EstimateOrderLines.Count(l => l.OrgId == t.OrgId && l.EstimateOrderId == x.Id),
                totalQty = db.EstimateOrderLines.Where(l => l.OrgId == t.OrgId && l.EstimateOrderId == x.Id).Sum(l => (int?)l.Quantity) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/estimateorders", async (EstimateOrderDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.MonthEstimate)) return Results.BadRequest(new { error = "Thiáº¿u thĂ¡ng dá»± kiáº¿n." });
            var lines = dto.Lines ?? new();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Cáº§n Ă­t nháº¥t 1 dĂ²ng model." });
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var l in lines)
            {
                var mc = (l.ModelCode ?? "").Trim();
                if (mc == "") return Results.BadRequest(new { error = "CĂ³ dĂ²ng thiáº¿u mĂ£ model." });
                if (!seen.Add(mc + "|" + (l.SpecCode ?? ""))) return Results.BadRequest(new { error = "TrĂ¹ng model+spec: " + mc });
                if (l.Quantity <= 0) return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng pháº£i > 0 cho " + mc });
            }
            var no = "EST" + DateTime.Now.ToString("yyMMddHHmmss");
            var h = new EstimateOrder { OrgId = t.OrgId, EstOrderNo = no, DealerCode = dto.DealerCode, MonthEstimate = dto.MonthEstimate, HtcStaffInCharge = dto.HtcStaffInCharge, Status = "P" };
            db.EstimateOrders.Add(h); await db.SaveChangesAsync();
            foreach (var l in lines)
                db.EstimateOrderLines.Add(new EstimateOrderLine { OrgId = t.OrgId, EstimateOrderId = h.Id, ModelCode = l.ModelCode!.Trim(), SpecCode = l.SpecCode, Quantity = l.Quantity ,
                    // #154 parity Plan_EstimateOrderDtl.
                    QtySellCustomer = l.QtySellCustomer, QtySellDealer = l.QtySellDealer, QtyInStock = l.QtyInStock,
                    QtyOnWay = l.QtyOnWay, QtyBuyDealer = l.QtyBuyDealer, QtyUnKnown = l.QtyUnKnown,
                    QtyBOChuaXuatKho = l.QtyBOChuaXuatKho, QtyBOKhongVINQuaKhu = l.QtyBOKhongVINQuaKhu,
                    QtyBOKhongVINHienTai = l.QtyBOKhongVINHienTai, QtyBOKhongVINTuongLai = l.QtyBOKhongVINTuongLai,
                    QtyOrdCarID = l.QtyOrdCarID, QtyOrdNotCarID = l.QtyOrdNotCarID, QtyEOrdN1 = l.QtyEOrdN1,
                    QtyESellCusN0 = l.QtyESellCusN0, QtyESellCusN1 = l.QtyESellCusN1,
                    QtyESellCusN2 = l.QtyESellCusN2, QtyESellCusN3 = l.QtyESellCusN3,
                    PLEOrdDtlStatus = "P", LUDateTime = DateTime.Now, LogLUDateTime = DateTime.Now });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.EstOrderNo, lines = lines.Count });
        }).RequireAuthorization();


        app.MapGet("/api/estimateorders/{id}/lines", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.EstimateOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            var lines = await db.EstimateOrderLines.Where(l => l.OrgId == t.OrgId && l.EstimateOrderId == id)
                .Select(l => new { l.ModelCode, l.SpecCode, l.Quantity,
                    // #154 parity Plan_EstimateOrderDtl â€” 20 loáº¡i sá»‘ lÆ°á»£ng + tráº¡ng thĂ¡i dĂ²ng + dáº¥u váº¿t.
                    l.QtySellCustomer, l.QtySellDealer, l.QtyInStock, l.QtyOnWay, l.QtyBuyDealer, l.QtyUnKnown,
                    l.QtyBOChuaXuatKho, l.QtyBOKhongVINQuaKhu, l.QtyBOKhongVINHienTai, l.QtyBOKhongVINTuongLai,
                    l.QtyOrdCarID, l.QtyOrdNotCarID, l.QtyEOrdN1,
                    l.QtyESellCusN0, l.QtyESellCusN1, l.QtyESellCusN2, l.QtyESellCusN3,
                    l.PLEOrdDtlStatus, l.LUDateTime, l.LUBy, l.LogLUDateTime, l.LogLUBy }).ToListAsync();
            return Results.Ok(new { h.EstOrderNo, h.DealerCode, h.MonthEstimate, h.HtcStaffInCharge, h.Status,
                h.Appr1By, h.Appr1DTime, h.Appr2By, h.Appr2DTime, h.CancelBy, h.CancelDTime, h.CreatedAt, lines });   // #1415 Â§12
        }).RequireAuthorization();


        // đŸ”´ DUYá»†T 2 Cáº¤P + HUá»¶ DUYá»†T â€” `Plan_EstimateOrder_Appr1` (BizHTC.zTemp.cs:54702) Â·
        // `_Appr2`â†’`_Appr2X` (55070â†’54820) Â· `_Cancel`â†’`_CancelX` (55440â†’55189).
        // â ï¸ Port cÅ© chá»‰ cĂ³ má»™t bÆ°á»›c `confirm` â€” máº¥t cáº£ hai cáº¥p duyá»‡t láº«n Ä‘Æ°á»ng huá»· duyá»‡t.
        // â ï¸ **Nguá»“n lĂ m THEO LĂ”**: cáº£ ba hĂ m nháº­n má»™t Báº¢NG `Plan_EstimateOrder` nhiá»u dĂ²ng vĂ 
        //    `foreach` tá»«ng `PLEOrdNo` â€” port cÅ© háº¡ xuá»‘ng thao tĂ¡c tá»«ng Ä‘Æ¡n. Endpoint nĂ y nháº­n danh sĂ¡ch sá»‘ Ä‘Æ¡n.
        // â ï¸ Báº«y tĂªn Ä‘Ă£ kiá»ƒm: hĂ m public `_Appr2` lĂ  DUYá»†T cáº¥p 2 (gá»i `_Appr2X`), cĂ²n pháº§n Ä‘áº·t láº¡i "P"
        //    náº±m á»Ÿ `_CancelX` â€” Ä‘á»c lÆ°á»›t ráº¥t dá»… gĂ¡n nháº§m nhĂ¡nh.
        app.MapPost("/api/estimateorders/{action}", async (string action, EstOrderApproveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve" or "approve2" or "cancel"))
                return Results.BadRequest(new { error = "action = approve (cáº¥p 1) | approve2 (cáº¥p 2) | cancel (huá»· duyá»‡t)" });
            var nos = (dto.OrderNos ?? new()).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim().ToUpperInvariant()).Distinct().ToList();
            if (nos.Count == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘Æ¡n dá»± kiáº¿n nĂ o." });

            var rows = await db.EstimateOrders.Where(x => x.OrgId == t.OrgId && nos.Contains(x.EstOrderNo)).ToListAsync();
            var missing = nos.Except(rows.Select(x => x.EstOrderNo)).ToList();
            if (missing.Count > 0) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y Ä‘Æ¡n: {string.Join(", ", missing)}" });

            // Guard tráº¡ng thĂ¡i cá»§a nguá»“n: Appr1 vĂ o tá»« "P"; Appr2 vĂ o tá»« "A1"; Cancel vĂ o tá»« "A1" HOáº¶C "A2".
            string[] from = action switch { "approve" => new[] { "P" }, "approve2" => new[] { "A1" }, _ => new[] { "A1", "A2" } };
            var bad = rows.FirstOrDefault(x => !from.Contains(x.Status));
            if (bad is not null)
                return Results.BadRequest(new { error = $"ÄÆ¡n {bad.EstOrderNo} Ä‘ang á»Ÿ tráº¡ng thĂ¡i '{bad.Status}' â€” yĂªu cáº§u {string.Join("/", from)}." });

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            foreach (var h in rows)
            {
                if (action == "approve") { h.Status = "A1"; h.Appr1DTime = now; h.Appr1By = who; }
                else if (action == "approve2") { h.Status = "A2"; h.Appr2DTime = now; h.Appr2By = who; }
                else { h.Status = "P"; h.CancelDTime = now; h.CancelBy = who; }   // huá»· duyá»‡t: tráº£ vá» "P", KHĂ”NG xoĂ¡ Ä‘Æ¡n
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { action, affected = rows.Count, status = rows[0].Status });
        }).RequireAuthorization();


        // ===== Ănh xáº¡ xe â†” Ä‘Æ¡n hĂ ng SX (WOMapping â€” port 1:1 FrmWO_Mapping, 2010.HTC/Sales) =====
        app.MapGet("/api/womappings", async (AppDbContext db, ITenantContext t, string? car, string? so) =>
        {
            var q = db.WOMappings.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(car)) q = q.Where(x => x.CarId.Contains(car!));
            if (!string.IsNullOrWhiteSpace(so)) q = q.Where(x => x.SoCode == so);
            var items = await q.OrderBy(x => x.CarId).Take(1000)
                .Select(x => new { x.Id, x.CarId, x.ColorCode, x.ColorNameVN, x.ColorNameEL, x.Description, x.SoCode, x.WorkOrderNoTemp, x.SpecCode, x.DealerCode, x.DealerName, x.UpdatedAt }).ToListAsync();   // #1279 Â§12 + Wave 3 FrmWO_Mapping
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/womappings", async (WOMappingDto dto, AppDbContext db, ITenantContext t) =>
        {
            var cid = (dto.CarId ?? "").Trim().ToUpperInvariant();
            if (cid == "") return Results.BadRequest(new { error = "Thiáº¿u mĂ£ xe (CarID/VIN)." });
            // WinForm line 175: WorkOrderNoTemp báº¯t buá»™c
            if (string.IsNullOrWhiteSpace(dto.WorkOrderNoTemp)) return Results.BadRequest(new { error = "ChÆ°a nháº­p WorkOrder táº¡m cho xe nĂ y." });
            var w = await db.WOMappings.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CarId == cid);
            if (w is null) { w = new WOMapping { OrgId = t.OrgId, CarId = cid }; db.WOMappings.Add(w); }
            if (dto.ColorCode is not null) w.ColorCode = dto.ColorCode;
            if (dto.ColorNameVN is not null) w.ColorNameVN = dto.ColorNameVN;
            if (dto.ColorNameEL is not null) w.ColorNameEL = dto.ColorNameEL;
            if (dto.Description is not null) w.Description = dto.Description;
            if (dto.SoCode is not null) w.SoCode = dto.SoCode;
            if (dto.SpecCode is not null) w.SpecCode = dto.SpecCode;
            if (dto.DealerCode is not null) w.DealerCode = dto.DealerCode;
            if (dto.DealerName is not null) w.DealerName = dto.DealerName;
            w.WorkOrderNoTemp = dto.WorkOrderNoTemp!.Trim(); w.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { w.Id, w.CarId, w.ColorNameEL, w.WorkOrderNoTemp, w.SpecCode, w.DealerCode, w.DealerName });
        }).RequireAuthorization();


        // ===== Káº¿ hoáº¡ch bĂ¡n hĂ ng theo quĂ½ (SalePlan â€” port 1:1 FrmSalePlan, 2010.HTC/Sales) =====
        app.MapGet("/api/saleplans", async (AppDbContext db, ITenantContext t, string? dealer, int? year, string? model) =>
        {
            var q = db.SalePlans.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (year.HasValue) q = q.Where(x => x.YearPlan == year.Value);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode == model);
            var items = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.ModelCode).Take(500)
                .Select(x => new { x.Id, x.DealerCode, x.ModelCode, x.YearPlan, x.Q1, x.Q2, x.Q3, x.Q4, total = x.Q1 + x.Q2 + x.Q3 + x.Q4, x.FlagActive, x.UpdatedAt }).ToListAsync();   // #1279 Â§12
            return Results.Ok(new { count = items.Count, grandTotal = items.Sum(i => i.total), items });
        }).RequireAuthorization();


        app.MapPost("/api/saleplans", async (SalePlanDto dto, AppDbContext db, ITenantContext t) =>
        {
            var dc = (dto.DealerCode ?? "").Trim(); var mc = (dto.ModelCode ?? "").Trim();
            if (dc == "" || mc == "") return Results.BadRequest(new { error = "Thiáº¿u mĂ£ Ä‘áº¡i lĂ½ hoáº·c model." });
            if (dto.YearPlan < 2000 || dto.YearPlan > 2100) return Results.BadRequest(new { error = "NÄƒm káº¿ hoáº¡ch khĂ´ng há»£p lá»‡." });
            if (dto.Q1 < 0 || dto.Q2 < 0 || dto.Q3 < 0 || dto.Q4 < 0) return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng quĂ½ khĂ´ng Ä‘Æ°á»£c Ă¢m." });
            var p = await db.SalePlans.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dc && x.ModelCode == mc && x.YearPlan == dto.YearPlan);
            if (p is null) { p = new SalePlan { OrgId = t.OrgId, DealerCode = dc, ModelCode = mc, YearPlan = dto.YearPlan }; db.SalePlans.Add(p); }
            p.Q1 = dto.Q1; p.Q2 = dto.Q2; p.Q3 = dto.Q3; p.Q4 = dto.Q4; p.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.Id, p.DealerCode, p.ModelCode, p.YearPlan, total = p.Q1 + p.Q2 + p.Q3 + p.Q4 });
        }).RequireAuthorization();


        app.MapPost("/api/saleplans/{id}/toggle", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var p = await db.SalePlans.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (p is null) return Results.NotFound(new { id });
            p.FlagActive = p.FlagActive == "1" ? "0" : "1"; p.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.Id, p.FlagActive });
        }).RequireAuthorization();


        // ===== ThĂ´ng tin thĂ¹ng xe táº£i (CabinInfo â€” port 1:1 FrmUpdate_Cabin, 2010.HTC/Sales) =====
        app.MapGet("/api/cabininfos", async (AppDbContext db, ITenantContext t, string? vin, bool? onlyMissing) =>
        {
            var q = db.CabinInfos.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.Vin.Contains(vin!));
            if (onlyMissing == true) q = q.Where(x => x.CabinCertificateNo == null || x.CabinCertificateNo == "");
            var items = await q.OrderBy(x => x.Vin).Take(1000).Select(x => new
            {
                x.Id, x.Vin, x.SpecCode, x.CabinCertificateNo,
                cabinCertificateDate = x.CabinCertificateDate.HasValue ? x.CabinCertificateDate.Value.ToString("yyyy-MM-dd") : "",
                x.CabinCONo, x.CabinInvoiceNo,
                cabinInvoiceDate = x.CabinInvoiceDate.HasValue ? x.CabinInvoiceDate.Value.ToString("yyyy-MM-dd") : "", x.UpdatedAt   // #1279 Â§12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();



        // ===== #B18 Cáº¬P NHáº¬T HĂ€NG LOáº T THĂ”NG TIN THĂ™NG/CABIN (port 1:1 `FrmUpdate_Cabin`, 2010.HTC/Sales) =====
        // Trace twin LIVE: `FrmUpdate_Cabin.cs:260` â†’ `_sv.CarVIN_UpdateMultiCabin(table)` â†’ WS
        //   `CarVIN_UpdateMultiCabin` (`WSHTC.asmx.cs:15062`) â†’ **`_biz.CarVIN_UpdateMultiCabin`**
        //   (`Biz.HTC.WH.My.cs:505`). Input lĂ  **Báº¢NG** `#input_Car_VIN`, update join `t.VIN = f.VIN`.
        // đŸ”´ RBAC `myCommon_CheckHTCDirect(..., Flag.Active)` (`:561-565`) lĂ  **DĂ’NG ACTIVE** â€” chá»‰ HTC trá»±c tiáº¿p.
        // đŸ”´ `alColumnEffective` Ä‘Ăºng **7 cá»™t**: CabinCertificateNo Â· CabinCONo Â· CabinInvoiceNo Â· CabinInvoiceDate
        //    Â· CabinCertificateDate Â· LogLUDateTime Â· LogLUBy (`MyBuildDBDT_Common` :709-717 + clause :747-753).
        // â ï¸ Ná»¢ CĂ“ NHĂƒN: nguá»“n ghi tháº³ng vĂ o **`Car_VIN`**; MiniHTC tĂ¡ch riĂªng báº£ng `CabinInfo` (khoĂ¡ VIN).
        //    Giá»¯ nguyĂªn lÆ°u trá»¯ hiá»‡n cĂ³ Ä‘á»ƒ khĂ´ng Ä‘áº» thĂªm thá»±c thá»ƒ song trĂ¹ng, nhÆ°ng Ä‘Ă¢y lĂ  **lá»‡ch mĂ´ hĂ¬nh** â€”
        //    ghi rĂµ Ä‘á»ƒ lÆ°á»£t sau cĂ¢n nháº¯c gá»™p vá» `CarVinMaster` (xem luáº­t há»£p nháº¥t song trĂ¹ng).

        // ===== #B19 Cáº¬P NHáº¬T Sá» Váº¬N ÄÆ N + NGĂ€Y Háº¾T THáº¾ CHáº¤P (port 1:1 `FrmMngCarVinProfile`, 2010.HTC/Sales) =====
        // Trace twin LIVE: `FrmMngCarVinProfile.cs:1819` â†’ `salesSv.CarVIN_UpdBillNoAndMgrEndDate`
        //   (`SalesService.cs:21305`) â†’ WS `Car_VIN_Upd_BillNoAndMgrEndDate` (`WSHTC.asmx.cs:34694`)
        //   â†’ **`_biz.Car_VIN_Upd_BillNoAndMgrEndDate_New20191217`** (`Biz.HTC.WH.cs:61800`).
        // â ï¸ **SĂU báº£n CHáº¾T** cĂ¹ng tĂªn trong `Delete.BizHTC.Report.cs` (`_New20161109`, `_New20180313`,
        //    `_New20181115`, báº£n khĂ´ng háº­u tá»‘â€¦) â€” WS **khĂ´ng gá»i báº£n nĂ o**; chá»‰ `_New20191217` lĂ  LIVE.
        // đŸ”´ RBAC `myCommon_CheckHTCDirect(..., Flag.Active)` (`:61865`) lĂ  DĂ’NG ACTIVE â€” chá»‰ HTC trá»±c tiáº¿p.
        // đŸ”´ **Ba cá»™t ghi CĂ“ ÄIá»€U KIá»†N**, khĂ´ng pháº£i ghi Ä‘Ă¨ vĂ´ Ä‘iá»u kiá»‡n (`:62230-62239`):
        //    `MortageEndDate` chá»‰ ghi khi khĂ¡c DBNull Â· `BillNo` vĂ  `HandOverBankCode` chá»‰ ghi khi **khĂ¡c rá»—ng vĂ 
        //    khĂ¡c null** â‡’ gá»­i rá»—ng = **giá»¯ nguyĂªn giĂ¡ trá»‹ cÅ©**, KHĂ”NG xoĂ¡. `LogLUDateTime`/`LogLUBy` luĂ´n ghi.

        // ===== #B20 Cáº¬P NHáº¬T HĂ€NG LOáº T NGĂ€Y Äá»€ NGHá» GIAO Há»’ SÆ  (port 1:1 `FrmMngCar`, 2010.HTC/Sales) =====
        // Trace twin LIVE: `FrmMngCar.cs:975` â†’ `salesSv.CarVINUpdate_DocDeliveryReqDate(ds_Car_VIN)`
        //   (`SalesService.cs:6917`) â†’ WS `CarVINUpdate_DocDeliveryReqDate` (`WSHTC.asmx.cs:15410`)
        //   â†’ **`_biz.CarVINUpdate_DocDeliveryReqDate_New20181119`** (`Biz.HTC.WH.cs:66562`).
        //   Input lĂ  **DataSet/Báº¢NG** `#input_Car_VIN`, khĂ´ng pháº£i má»™t dĂ²ng.
        // đŸ”´ RBAC `myCommon_CheckHTCDirect(..., Flag.Active)` (`:66620`) lĂ  DĂ’NG ACTIVE â€” chá»‰ HTC trá»±c tiáº¿p.
        // đŸ”´ `alColumnEffective` cĂ³ **ÄĂNG Má»˜T** pháº§n tá»­: `DocDeliveryReqDate` (`:66714`) â€” khĂ´ng ghi LogLU*,
        //    khĂ´ng ghi gĂ¬ khĂ¡c. Port thĂªm cá»™t nĂ o cÅ©ng lĂ  sai.

        // ===== #B21 Cáº¬P NHáº¬T THĂ”NG TIN Tá»œ TRĂŒNH TRĂN Äá»€ NGHá» GIAO Há»’ SÆ  (port 1:1 `FrmUpdateDocReq`) =====
        // Trace twin LIVE: `FrmUpdateDocReq.cs:145` â†’ `salesSv.CarDocReqListUpdate_LetterRepresentationInfo(tableSave)`
        //   (`SalesService.cs:25842`) â†’ WS (`WSHTC.asmx.cs:39104`)
        //   â†’ **`_biz.CarDocReqListUpdate_LetterRepresentationInfo`** (`BizHTC.zTemp.cs:10651`).
        //   Input lĂ  **Báº¢NG**; `MyBuildDBDT_Common` khoĂ¡ theo **`DRListCode`** â‡’ ghi á»Ÿ **Äáº¦U Ä‘á» nghá»‹**, khĂ´ng pháº£i dĂ²ng xe.
        // đŸ”´ LUáº¬T "Bá»˜ BA Táº¤T Cáº¢-HOáº¶C-KHĂ”NG": `LetterRepresentationNo`, `LetterRepresentationDate`, `LoanSupportDay`
        //    pháº£i **cĂ¹ng cĂ³** hoáº·c **cĂ¹ng rá»—ng**. Nguá»“n viáº¿t thĂ nh BA guard Ä‘á»‘i xá»©ng (`:10780-10828`), má»—i guard báº¯t
        //    má»™t trÆ°á»ng cĂ³ giĂ¡ trá»‹ mĂ  má»™t trong hai trÆ°á»ng kia rá»—ng:
        //      Â· cĂ³ No mĂ  thiáº¿u (Day hoáº·c Date)   â†’ `..._InvalidLoanSupportDayOrLetterRepresentationDate`
        //      Â· cĂ³ Date mĂ  thiáº¿u (Day hoáº·c No)   â†’ `..._InvalidLoanSupportDayOrLetterRepresentationNo`
        //      Â· cĂ³ Day mĂ  thiáº¿u (Date hoáº·c No)   â†’ `..._InvalidLetterRepresentationDateOrLetterRepresentationNo`
        // đŸ”´ `LoanSupportDay < 0` â†’ `..._InvalidLoanSupportDay` (nguá»“n `Convert.ToInt16`, cháº·n sá»‘ Ă‚M, cho phĂ©p 0).
        app.MapPost("/api/docreqs/update-letter-representation", async (
            List<DocReqLetterRepDto> rows, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            // `..._TableBlank`
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Báº£ng Ä‘á» nghá»‹ cáº§n cáº­p nháº­t Ä‘ang rá»—ng." });
            var list = rows.Where(r => !string.IsNullOrWhiteSpace(r.DRListCode)).ToList();
            if (list.Count == 0) return Results.BadRequest(new { error = "Báº£ng Ä‘á» nghá»‹ cáº§n cáº­p nháº­t Ä‘ang rá»—ng." });

            var codes = list.Select(r => r.DRListCode!.Trim()).ToList();
            var reqs = await db.DocReqs.Where(x => x.OrgId == t.OrgId && codes.Contains(x.DocReqNo)).ToListAsync();

            foreach (var r in list)
            {
                var code = r.DRListCode!.Trim();
                // `Car_DocReqList_CheckDB(..., TConst.Flag.Yes)` â€” Ä‘á» nghá»‹ pháº£i tá»“n táº¡i.
                if (!reqs.Any(x => x.DocReqNo == code)) return Results.BadRequest(new { error = $"Äá» nghá»‹ {code} khĂ´ng tá»“n táº¡i." });

                var hasNo = !string.IsNullOrWhiteSpace(r.LetterRepresentationNo);
                var hasDate = r.LetterRepresentationDate is not null;
                var hasDay = r.LoanSupportDay is not null;
                if (hasDay && r.LoanSupportDay < 0)
                    return Results.BadRequest(new { error = $"Äá» nghá»‹ {code}: sá»‘ ngĂ y há»— trá»£ vay vá»‘n khĂ´ng Ä‘Æ°á»£c Ă¢m.", drListCode = code, loanSupportDay = r.LoanSupportDay });
                if (hasNo && (!hasDay || !hasDate))
                    return Results.BadRequest(new { error = $"Äá» nghá»‹ {code}: cĂ³ sá»‘ tá» trĂ¬nh thĂ¬ pháº£i cĂ³ Cáº¢ ngĂ y tá» trĂ¬nh vĂ  sá»‘ ngĂ y há»— trá»£ vay vá»‘n.", drListCode = code });
                if (hasDate && (!hasDay || !hasNo))
                    return Results.BadRequest(new { error = $"Äá» nghá»‹ {code}: cĂ³ ngĂ y tá» trĂ¬nh thĂ¬ pháº£i cĂ³ Cáº¢ sá»‘ tá» trĂ¬nh vĂ  sá»‘ ngĂ y há»— trá»£ vay vá»‘n.", drListCode = code });
                if (hasDay && (!hasDate || !hasNo))
                    return Results.BadRequest(new { error = $"Äá» nghá»‹ {code}: cĂ³ sá»‘ ngĂ y há»— trá»£ vay vá»‘n thĂ¬ pháº£i cĂ³ Cáº¢ sá»‘ tá» trĂ¬nh vĂ  ngĂ y tá» trĂ¬nh.", drListCode = code });
            }

            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            int updated = 0;
            foreach (var r in list)
            {
                var d = reqs.First(x => x.DocReqNo == r.DRListCode!.Trim());
                // 6 cá»™t cá»§a `MyBuildDBDT_Common` (:10844-10850): DRListCode (khoĂ¡) + 3 trÆ°á»ng + LogLU*.
                // Bá»™ ba ghi VĂ” ÄIá»€U KIá»†N (ká»ƒ cáº£ vá» null) vĂ¬ luáº­t trĂªn Ä‘Ă£ báº£o Ä‘áº£m chĂºng cĂ¹ng cĂ³ hoáº·c cĂ¹ng rá»—ng.
                d.LetterRepresentationNo = string.IsNullOrWhiteSpace(r.LetterRepresentationNo) ? null : r.LetterRepresentationNo!.Trim();
                d.LetterRepresentationDate = r.LetterRepresentationDate;
                d.LoanSupportDay = r.LoanSupportDay;
                d.LogLUDateTime = now; d.LogLUBy = who;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                updated,
                columnsWritten = new[] { "LetterRepresentationNo", "LetterRepresentationDate", "LoanSupportDay", "LogLUDateTime", "LogLUBy" },
                tripleRule = "Ba trÆ°á»ng tá» trĂ¬nh pháº£i CĂ™NG CĂ“ hoáº·c CĂ™NG Rá»–NG (3 guard Ä‘á»‘i xá»©ng cá»§a nguá»“n); LoanSupportDay >= 0.",
                tableNote = "Nguá»“n khoĂ¡ theo DRListCode â‡’ ghi á»Ÿ Äáº¦U Ä‘á» nghá»‹ (Car_DocReqList). Port cÅ© Ä‘áº·t nháº§m 3 cá»™t nĂ y trĂªn DĂ’NG XE (DocReqCar) â€” cá»™t cÅ© giá»¯ nguyĂªn Ä‘á»ƒ khĂ´ng phĂ¡ dá»¯ liá»‡u."
            });
        }).RequireAuthorization();


        // ===== #B27 Cáº¬P NHáº¬T HĂ€NG LOáº T Cá»œ "ÄĂƒ Láº¬P Äá»€ NGHá» GIAO Há»’ SÆ " (port 1:1 `FrmCapNhatThongTinHoaDon`) =====
        // Trace twin LIVE: `FrmCapNhatThongTinHoaDon.cs:466` â†’ `new SalesService().Car_VIN_UpdMulti_FlagDocReq(dtbCarVin)`
        //   â†’ WS `Car_VIN_UpdMulti_FlagDocReq` (`WSHTC.asmx.cs:34626`) â†’ **`_biz.Car_VIN_UpdMulti_FlagDocReq`**
        //   (`BizHTC.Car.cs:3146` â€” **KHĂ”NG** á»Ÿ `Biz.HTC.WH.cs`).
        // đŸ”´ LUáº¬T Lá»ŒC Náº°M á» CLIENT (`:440-444`): chá»‰ nhá»¯ng dĂ²ng cĂ³ `FlagDocReq` **Ä‘Ăºng "0" hoáº·c "1"** má»›i Ä‘Æ°á»£c Ä‘Æ°a
        //    vĂ o lĂ´ gá»­i lĂªn; dĂ²ng cĂ³ giĂ¡ trá»‹ khĂ¡c bá»‹ **bá» qua ngay á»Ÿ lÆ°á»›i**, khĂ´ng gá»­i. Biz chuáº©n hoĂ¡ báº±ng `StdFlag`.
        //    â‡’ Port server pháº£i tá»± kiá»ƒm láº¡i (client web cĂ³ thá»ƒ gá»­i báº¥t ká»³ giĂ¡ trá»‹ nĂ o).
        // đŸ”´ `alColumnEffective` Ä‘Ăºng **3 cá»™t**: `FlagDocReq` + `LogLUDateTime` + `LogLUBy`; update join `t.VIN = f.VIN`.
        // â ï¸ Ghi chĂº lÆ°á»£t nĂ y: hĂ m anh em `Car_VIN_Upd_Profile` (`SalesService.cs:21208`) cĂ³ **TOĂ€N Bá»˜ lá»i gá»i WS
        //    bá»‹ COMMENT** (`:21226-21237`) â‡’ **DEAD CODE, khĂ´ng port**. ÄĂ£ kiá»ƒm Ä‘á»ƒ khĂ´ng phĂ­ cĂ´ng.
        app.MapPost("/api/carvinmasters/update-multi-flagdocreq", async (
            List<CarVinFlagDocReqDto> rows, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            // `..._TableCar_VINBlank`
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Báº£ng VIN cáº§n cáº­p nháº­t Ä‘ang rá»—ng." });
            var list = rows.Where(r => !string.IsNullOrWhiteSpace(r.Vin)).ToList();
            if (list.Count == 0) return Results.BadRequest(new { error = "Báº£ng VIN cáº§n cáº­p nháº­t Ä‘ang rá»—ng." });

            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var vins = list.Select(r => r.Vin!.Trim().ToUpperInvariant()).ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).ToListAsync();

            foreach (var r in list)
            {
                var v = r.Vin!.Trim().ToUpperInvariant();
                // `myCar_CheckVIN(..., TConst.Flag.Active, "" /* khĂ´ng kiá»ƒm DocumentsStatus */)`
                if (!cars.Any(c => c.VIN == v)) return Results.BadRequest(new { error = $"VIN {v} chÆ°a khai bĂ¡o trĂªn há»‡ thá»‘ng." });
                // Luáº­t lá»c cá»§a client, kiá»ƒm láº¡i á»Ÿ server: chá»‰ nháº­n "0" hoáº·c "1".
                if (r.FlagDocReq != "0" && r.FlagDocReq != "1")
                    return Results.BadRequest(new { error = $"VIN {v}: FlagDocReq pháº£i lĂ  '0' hoáº·c '1' (nháº­n '{r.FlagDocReq}')." });
            }

            int updated = 0;
            foreach (var r in list)
            {
                var car = cars.First(c => c.VIN == r.Vin!.Trim().ToUpperInvariant());
                car.FlagDocReq = r.FlagDocReq;              // 3 cá»™t cá»§a alColumnEffective
                car.LogLUDateTime = now; car.LogLUBy = who;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                updated, columnsWritten = new[] { "FlagDocReq", "LogLUDateTime", "LogLUBy" },
                acceptedValues = new[] { "0", "1" },
                deadCodeNote = "HĂ m anh em Car_VIN_Upd_Profile (SalesService.cs:21208) cĂ³ TOĂ€N Bá»˜ lá»i gá»i WS bá»‹ COMMENT â‡’ dead code, khĂ´ng port."
            });
        }).RequireAuthorization();

        // ===== ká»¹ thuáº­t-6 (WS-method-diff) #B367 â€” `Car_VIN.FlagRepair`/`RepairRemark` =====
        // Nguá»“n: WS `CarVIN_UpdateFlagRepair` (WSHTC.asmx.cs:15214) â†’ `CarVIN_UpdateFlagRepair_New20181119`
        // (Biz.HTC.WH.cs:65658) â€” ghi ÄĂNG hai cá»™t `FlagRepair`+`RepairRemark`, khĂ´ng Ä‘á»¥ng tráº¡ng thĂ¡i nĂ o.
        // Client wrapper `SalesService.CarVinUpdate` gá»i 1-VIN/láº§n trong `UpdateVinWorker` (FrmMngPL.cs:947) â€”
        // nguá»“n tá»« lÆ°á»›i "Tráº¡ng thĂ¡i xe" (gridColDtlFlagRepair) hoáº·c import Excel. Mini gá»™p bulk theo máº«u
        // `update-multi-flagdocreq` á»Ÿ trĂªn â€” hĂ nh vi tÆ°Æ¡ng Ä‘Æ°Æ¡ng (loop ghi tá»«ng VIN).
        app.MapPost("/api/carvinmasters/update-flagrepair", async (
            List<CarVinFlagRepairDto> rows, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Báº£ng VIN cáº§n cáº­p nháº­t Ä‘ang rá»—ng." });
            var list = rows.Where(r => !string.IsNullOrWhiteSpace(r.Vin)).ToList();
            if (list.Count == 0) return Results.BadRequest(new { error = "Báº£ng VIN cáº§n cáº­p nháº­t Ä‘ang rá»—ng." });

            var vins = list.Select(r => r.Vin!.Trim().ToUpperInvariant()).ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).ToListAsync();

            foreach (var r in list)
            {
                var v = r.Vin!.Trim().ToUpperInvariant();
                // `myCar_CheckVIN(..., TConst.Flag.Active, "")`
                if (!cars.Any(c => c.VIN == v)) return Results.BadRequest(new { error = $"VIN {v} chÆ°a khai bĂ¡o trĂªn há»‡ thá»‘ng." });
                // Nguá»“n: `strFlagRepair = (StringEqual(strFlagRepair, Flag.Active) ? Flag.Active : Flag.Inactive)` â€” luĂ´n chuáº©n hoĂ¡ vá» "1"/"0", khĂ´ng bĂ¡o lá»—i.
            }

            int updated = 0;
            foreach (var r in list)
            {
                var car = cars.First(c => c.VIN == r.Vin!.Trim().ToUpperInvariant());
                car.FlagRepair = (r.FlagRepair == "1") ? "1" : "0";
                car.RepairRemark = r.RepairRemark;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, columnsWritten = new[] { "FlagRepair", "RepairRemark" } });
        }).RequireAuthorization();

        app.MapPost("/api/carvinmasters/update-docdeliveryreqdate", async (
            List<CarVinDocDlvReqDto> rows, AppDbContext db, ITenantContext t, string? flagDirect) =>
        {
            // `..._TableDetailBeBlank`
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Báº£ng VIN cáº§n cáº­p nháº­t Ä‘ang rá»—ng." });
            var list = rows.Where(r => !string.IsNullOrWhiteSpace(r.Vin)).ToList();
            if (list.Count == 0) return Results.BadRequest(new { error = "Báº£ng VIN cáº§n cáº­p nháº­t Ä‘ang rá»—ng." });
            if (flagDirect == "0") return Results.BadRequest(new { error = "Chá»‰ ngÆ°á»i dĂ¹ng HTC trá»±c tiáº¿p (FlagDirect='1') Ä‘Æ°á»£c cáº­p nháº­t ngĂ y Ä‘á» nghá»‹ giao há»“ sÆ¡." });

            // `..._DuplicateKeyDetail`
            var dup = list.GroupBy(r => r.Vin!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"VIN {dup.Key} bá»‹ trĂ¹ng trong báº£ng!" });

            var vins = list.Select(r => r.Vin!.Trim().ToUpperInvariant()).ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).ToListAsync();

            // Nguá»“n kiá»ƒm Tá»ªNG DĂ’NG trong cĂ¹ng transaction rá»“i má»›i ghi cáº£ lĂ´ â‡’ validate háº¿t trÆ°á»›c.
            foreach (var r in list)
            {
                var v = r.Vin!.Trim().ToUpperInvariant();
                // `myCar_CheckVIN(..., TConst.Flag.Active)`
                if (!cars.Any(c => c.VIN == v)) return Results.BadRequest(new { error = $"VIN {v} chÆ°a khai bĂ¡o trĂªn há»‡ thá»‘ng." });
                // `..._InvalidDocDeliveryReqDate` â€” nguá»“n cháº·n ngĂ y Rá»–NG (`StandardizeDate` ra null/Ä‘á»™ dĂ i < 1).
                if (r.DocDeliveryReqDate is null) return Results.BadRequest(new { error = $"VIN {v} thiáº¿u ngĂ y Ä‘á» nghá»‹ giao há»“ sÆ¡." });
            }

            int updated = 0;
            foreach (var r in list)
            {
                var car = cars.First(c => c.VIN == r.Vin!.Trim().ToUpperInvariant());
                car.DocDeliveryReqDate = r.DocDeliveryReqDate;   // cá»™t DUY NHáº¤T cá»§a alColumnEffective
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                updated, columnsWritten = new[] { "DocDeliveryReqDate" },
                note = "alColumnEffective cá»§a nguá»“n chá»‰ cĂ³ ÄĂNG cá»™t nĂ y â€” khĂ´ng ghi LogLUDateTime/LogLUBy.",
                rbacNote = "myCommon_CheckHTCDirect(Flag.Active) lĂ  DĂ’NG ACTIVE á»Ÿ nguá»“n â€” nháº­n qua cá» flagDirect (ná»£ táº§ng ability)."
            });
        }).RequireAuthorization();
    }
}

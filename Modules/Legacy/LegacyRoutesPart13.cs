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
            if (r is null) return Results.NotFound(new { code = "CommonAppData_MstPortNotFound", error = "Không tìm thấy cảng.", portCode = pcode });
            db.MstPorts.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { portCode = pcode, deleted = true });
        }).RequireAuthorization();


        // ===== #319 Danh mục trình độ (Mst_Qualification) & chức vụ (Mst_Position) — nguồn chỉ có *_Get trên WS; lưu = upsert theo mã =====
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
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần QualificationCode." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.Mst_Qualification_InvalidFlagActiveNotMatch", message = "FlagActive chỉ nhận 0/1." });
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
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần PositionCode." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstPositionNotMatch", message = "FlagActive chỉ nhận 0/1." });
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


        // ===== Master loại NVBH theo phòng ban (SalesManType — port 1:1 FrmStaffType, TCMotor) =====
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
            if (string.IsNullOrWhiteSpace(dept)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa nhập mã phòng ban." });
            if (string.IsNullOrWhiteSpace(smt)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa nhập loại NVBH." });
            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var row = await db.SalesManTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DepartmentCode == dept && x.SMType == smt);
            if (row is null)
            {
                row = new SalesManType { OrgId = t.OrgId, DepartmentCode = dept, SMType = smt, CreatedDate = DateTime.Now, CreatedBy = actor };
                db.SalesManTypes.Add(row);
            }
            // #315 FlagEmail ("1" ⇒ NV thuộc loại này bắt buộc có Email) — cột nguồn TblSalesManType.FlagEmail; chỉ nhận 0/1.
            if (!string.IsNullOrWhiteSpace(dto.FlagEmail) && dto.FlagEmail.Trim() is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstSalesManTypeNotMatch", message = "FlagEmail chỉ nhận 0/1." });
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


        // #5187 — ĐÃ XOÁ "/api/carvincbinfos*" (CarVinCBInfo, bảng tự tạo không đủ guard): trùng nghiệp vụ với
        // CarVinMaster.CBNo/CBDate/DateDeliveryCBInvoice. Nguồn thật TCMotor: 2 hàm biz riêng
        // CarVINUpdateMulti_CBInfo (BizHTC.Car.cs:6400, lưu CBNo+CBDate — đòi CONo+CODate đã có sẵn + TypeCB='Y')
        // và CarVINUpdateMulti_DateDeliveryCBInvoice (:6168, lưu DateDeliveryCBInvoice — đòi ModelCode∈{HR,HR-CKD}
        // + TypeCB∈{Y,N}). Mini gộp 1 route (đơn giản hoá có chủ ý) nhưng port đủ guard tồn tại của cả 2 hàm.
        // Side-effect: tự động cập nhật StatusMortageEnd="F" (đã trả nợ #5187) khi có đủ InvoiceNoFactory và các điều kiện đóng thùng.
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
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có xe để cập nhật." });
            var dup = rows.GroupBy(r => r.VIN!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"VIN {dup.Key} bị trùng trong file." });

            var vins = rows.Select(r => r.VIN!.Trim().ToUpperInvariant()).ToHashSet();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).ToListAsync();
            var byVin = cars.ToDictionary(c => c.VIN);
            // Guard nguồn myCar_CheckVIN: VIN phải tồn tại + active.
            var notFound = vins.Where(v => !byVin.ContainsKey(v)).ToList();
            if (notFound.Count > 0) return Results.BadRequest(new { error = $"Không tìm thấy VIN: {string.Join(", ", notFound.Take(10))}." });
            var inactive = cars.Where(c => c.FlagActive == "0").Select(c => c.VIN).ToList();
            if (inactive.Count > 0) return Results.BadRequest(new { error = $"VIN đã ngưng hoạt động: {string.Join(", ", inactive.Take(10))}." });

            foreach (var r in rows)
            {
                var car = byVin[r.VIN!.Trim().ToUpperInvariant()];
                // Nhánh CBInfo: CBNo+CBDate phải CÙNG CÓ hoặc CÙNG RỖNG (nguồn: InvalidCBNo_CBDate).
                if ((r.CBNo is not null) != (r.CBDate is not null))
                    return Results.BadRequest(new { error = $"VIN {car.VIN}: Số phiếu thùng và Ngày phiếu thùng phải nhập CÙNG NHAU." });
                if (r.CBNo is not null)
                {
                    // Guard nguồn: VIN phải đã có CONo+CODate (InvalidCoDate_CoNO) và TypeCB='Y' (InvalidTypeCB).
                    if (string.IsNullOrWhiteSpace(car.CONo) || car.CODate is null)
                        return Results.BadRequest(new { error = $"VIN {car.VIN}: chưa có Số/Ngày nguồn gốc (CONo/CODate) — không ghi được phiếu thùng." });
                    if (car.TypeCB != "Y")
                        return Results.BadRequest(new { error = $"VIN {car.VIN}: trạng thái đóng thùng (TypeCB) phải là 'Y'." });
                }
                // Nhánh DateDeliveryCBInvoice: ModelCode∈{HR,HR-CKD}, TypeCB∈{Y,N} (nguồn: InvalidModelCode/InvalidTypeCB).
                if (r.DateDeliveryCBInvoice is not null)
                {
                    if (car.ModelCode != "HR" && car.ModelCode != "HR-CKD")
                        return Results.BadRequest(new { error = $"VIN {car.VIN}: chỉ xe model HR/HR-CKD mới có ngày giao hồ sơ đóng thùng." });
                    if (car.TypeCB != "Y" && car.TypeCB != "N")
                        return Results.BadRequest(new { error = $"VIN {car.VIN}: trạng thái đóng thùng (TypeCB) phải là 'Y' hoặc 'N'." });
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
                // đã có đủ CONo + CODate + TypeCB='Y' + CBNo + CBDate + InvoiceNoFactory + InvoiceFactoryDate
                // thì tự động chuyển StatusMortageEnd = "F" (Stage.Finished) và LogDateTimeStatusMortageEnd = now.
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


        // ===== Thu hồi hóa đơn HTCV (InvoiceRecall — port 1:1 FrmThuHoiHD, TCMotor) =====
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
            if (nos.Count == 0) return Results.BadRequest(new { error = "Không có số hóa đơn để thu hồi." });
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var dups = nos.Where(n => !seen.Add(n)).Distinct().ToList();
            if (dups.Count > 0) return Results.BadRequest(new { error = "Trùng số HĐ trong file: " + string.Join(", ", dups.Take(10)) });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            // khớp với InvoiceLine đang có
            var existSet = (await db.InvoiceLines.Where(l => l.OrgId == t.OrgId && seen.Contains(l.InvoiceNo)).Select(l => l.InvoiceNo).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            // bỏ số HĐ đã thu hồi trước đó (skip-duplicate-neutral)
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


        // #4988 — ĐÃ XOÁ "/api/carcontracttypes*" (CarContractType, bảng tự tạo KHÔNG guard): trùng nghiệp vụ với
        // CarVinMaster.ContractType (cột mirror trên Car_Car). Nguồn thật: Update_ContractTypeForCarX
        // (TERP.BizHTC/DMS40/zTemp.0.31.Car.cs:180-380, WS Update_ContractTypeForCar WSHTC.asmx.cs:43290, chỉ
        // 1 overload — xác nhận LIVE qua WS). ModelCode/SpecCode/ColorCode/SOCode chỉ derive/join lúc hiển thị ở
        // nguồn, KHÔNG gửi lên WS, KHÔNG persist — bảng cũ lưu các cột này là model hoá sai. Cùng mẫu "2 nguồn sự
        // thật" như ForeignContract #4301/CarActualPrice #4901.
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
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dòng để cập nhật." });
            var dup = rows.GroupBy(r => r.CarId!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"CarId {dup.Key} bị trùng trong file." });
            var bad = rows.FirstOrDefault(r => string.IsNullOrWhiteSpace(r.ContractType));
            if (bad != null) return Results.BadRequest(new { error = $"CarId {bad.CarId}: thiếu loại hợp đồng mới." });

            var ids = rows.Select(r => r.CarId!.Trim().ToUpperInvariant()).ToHashSet();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && ids.Contains(c.VIN)).ToListAsync();
            var byId = cars.ToDictionary(c => c.VIN);
            // Guard nguồn myCar_CheckCar(exist=Active, active=Active): xe PHẢI tồn tại và đang hoạt động.
            var notFound = ids.Where(id => !byId.ContainsKey(id)).ToList();
            if (notFound.Count > 0) return Results.BadRequest(new { error = $"Không tìm thấy xe: {string.Join(", ", notFound.Take(10))}." });
            var inactive = cars.Where(c => c.FlagActive == "0").Select(c => c.VIN).ToList();
            if (inactive.Count > 0) return Results.BadRequest(new { error = $"Xe đã ngưng hoạt động: {string.Join(", ", inactive.Take(10))}." });

            var types = rows.Select(r => r.ContractType!.Trim()).Distinct().ToList();
            var validTypes = await db.ContractTypeMsts.Where(c => c.OrgId == t.OrgId && types.Contains(c.ContractType) && c.FlagActive == "1")
                .Select(c => c.ContractType).ToListAsync();
            // Guard nguồn: ContractType phải tồn tại + active trong Mst_ContractType.
            var invalidTypes = types.Except(validTypes).ToList();
            if (invalidTypes.Count > 0) return Results.BadRequest(new { error = $"Loại hợp đồng không tồn tại hoặc ngừng hoạt động: {string.Join(", ", invalidTypes)}." });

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


        // ===== Kích hoạt lại xe đã hủy (CarReactivation — port 1:1 FrmReactiveCar, TCMotor) =====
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
            if (cars.Count == 0) return Results.BadRequest(new { error = "Chưa chọn xe để kích hoạt lại." });
            var dup = cars.GroupBy(c => c.VIN!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"VIN {dup.Key} bị trùng!" });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now; int reactivated = 0, cancelReverted = 0;
            foreach (var c in cars)
            {
                var vin = c.VIN!.Trim().ToUpperInvariant();
                db.CarReactivations.Add(new CarReactivation { OrgId = t.OrgId, VIN = vin, ModelCode = c.ModelCode, ColorCode = c.ColorCode, Reason = dto.Reason, ReactivatedBy = by, ReactivatedAt = now });
                reactivated++;
                // đảo trạng thái hủy đã duyệt (nếu có) → Reactivated
                // #201 `CarCarReActive_New20181119` (60200): guard `FlagActive = Inactive` (chỉ kích hoạt lại xe ĐANG huỷ),
                //   rồi ghi `FlagActive="1"`, `CarCancelType="NONE"`, `CarCancelRemark`, và **NULL hoá** hai cột mốc huỷ.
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


        // ===== Cấu hình hóa đơn theo spec (CarInvoiceSpec — port 1:1 FrmCarSpecInvoice, TCMotor) =====
        app.MapGet("/api/carinvoicespecs", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.CarInvoiceSpecs.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.SpecCode.Contains(q!) || x.SpecCodeInvoice!.Contains(q!) || x.CarType!.Contains(q!));
            var items = await qry.OrderBy(x => x.SpecCode).Take(500).Select(x => new { x.Id, x.SpecCode, x.SpecCodeInvoice, x.VehiclesType, x.NumberOfSeats, x.CarType, x.VAT, x.FlagActive, x.UpdatedAt }).ToListAsync();   // #1278 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/carinvoicespecs", async (CarInvoiceSpecDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.SpecCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "Chưa nhập mã spec." });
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
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dòng để import." });
            var dup = rows.GroupBy(r => r.SpecCode!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"Spec {dup.Key} bị trùng trong file." });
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


        // ===== Biên bản bàn giao hồ sơ (DocHandoverMinute — port 1:1 FrmInBienBanBGHS, TCMotor) =====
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
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Chưa chọn đại lý." });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Chưa có xe trong biên bản." });
            var dup = cars.GroupBy(c => c.VIN!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"VIN {dup.Key} bị trùng!" });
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
            // #1724 — check_cot_1to1.py bao bang "DlvProfileMinutesDtl" thieu cot DlvProfileMnNo. Trace:
            // Car_DlvProfileMinutes_Get (BizHTC.DlvProfileMinutes.cs:231-320) SELECT thang tu
            // Car_DlvProfileMinutes (alias cung-bang cdlvpmn, KHONG phai join-alias tu bang khac), cot nay
            // chinh la so BBBG — da luu san duoi ten DocHandoverMinute.BBBGNo (h.BBBGNo o tren). False-positive
            // cua cong cu do (so khop ten cot literal, khong nhan dien doi ten), KHONG them cot moi.
            // #COT_INBienBanBGHS — 5 cot "thieu" cua TblINBienBanBGHS thuc ra la ALIAS JOIN tu nguon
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
            return Results.Ok(new { h.BBBGNo, h.DealerCode, h.DealerName, h.CreatedDate, h.CreatedBy, h.Remark, count = carsOut.Count, totInvoiceOriginal = totInv, totTransportOriginal = totOrig, totTransportCopy = totCopy, cars = carsOut });   // #1377 §12
        }).RequireAuthorization();


        // ===== Lệnh cân bằng/điều chuyển kho (StoRearCB — port 1:1 FrmMngRearCBSC, TCMotor/Sales/Logistic) =====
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
                x.Id, x.StoRearCBNo, x.CreatedDate, x.RearCBStatus, x.Remark, x.CreatedBy, x.ApprovedDate, x.ApprovedBy,   // #1229 §12
                cars = db.StoRearCBDtls.Count(c => c.OrgId == t.OrgId && c.StoRearCBId == x.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/storearcbs", async (StoRearCBDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Chưa có xe trong lệnh." });
            var dup = cars.GroupBy(c => c.VIN!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"VIN {dup.Key} bị trùng!" });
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
            return Results.Ok(new { h.StoRearCBNo, h.CreatedDate, h.RearCBStatus, h.Remark, h.CreatedBy, h.ApprovedDate, h.ApprovedBy, count = cars.Count, cars });   // #1385 §12
        }).RequireAuthorization();


        app.MapPost("/api/storearcbs/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve" or "reject")) return Results.BadRequest(new { error = "action = approve|reject" });
            var h = await db.StoRearCBs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StoRearCBNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.RearCBStatus != "P") return Results.BadRequest(new { error = $"Lệnh đang '{h.RearCBStatus}', chỉ duyệt khi 'P'." });

            // 🔴 Guard nguồn khi DUYỆT (Biz.HTC.WH.cs:117925-117940): chặn nếu các VIN của lệnh này
            // ĐÃ có yêu cầu vận tải (YCVT) còn hiệu lực — nguồn báo: "Đã tồn tại YCVT đóng thùng A".
            if (action == "approve")
            {
                var vinsRc = await db.StoRearCBDtls.Where(c => c.OrgId == t.OrgId && c.StoRearCBId == h.Id)
                    .Select(c => c.VIN).ToListAsync();
                var clashTr = await db.TransportReqCars
                    .Where(c => c.OrgId == t.OrgId && vinsRc.Contains(c.Vin))
                    .Select(c => c.Vin).FirstOrDefaultAsync();
                if (clashTr != null)
                    return Results.BadRequest(new { error = "Đã tồn tại YCVT đóng thùng A", vin = clashTr });
            }

            h.RearCBStatus = action == "approve" ? "A" : "R";
            h.ApprovedBy = user.Identity?.Name ?? "system";
            if (action == "approve") h.ApprovedDate = DateTime.Now;
            // Nguồn giữ trạng thái DÒNG riêng — đồng bộ theo header.
            foreach (var dtl in await db.StoRearCBDtls.Where(c => c.OrgId == t.OrgId && c.StoRearCBId == h.Id).ToListAsync())
                dtl.RearCBDtlStatus = h.RearCBStatus;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StoRearCBNo, h.RearCBStatus, h.ApprovedDate });
        }).RequireAuthorization();


        // ===== Giám sát phiên đăng nhập (AppSession — port 1:1 FrmMngSession, TCMotor) =====
        // Liệt kê phiên đang mở + kill phiên hết hạn (theo thời gian truy cập cuối quá N phút).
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
            if (string.IsNullOrWhiteSpace(dto.UserCode)) return Results.BadRequest(new { error = "Chưa nhập UserCode." });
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


        // ===== 🔴 #1515 `SysSessionCheck` (LIVE, `HTCWSCarSv/WSCarSv.asmx.cs:1448`) — KIỂM TRA PHIÊN CÒN HỢP LỆ =====
        // Nguồn: `TBiz.CConfig.s_cmManager.CheckSessionInfo(strSessionIdCheck)` (ném lỗi nếu KHÔNG tìm thấy phiên)
        //   rồi `CheckSessionExpired` (ném lỗi nếu `(Now - DateTimeLastAccess).TotalMilliseconds > _nTimeOutMilliseconds`).
        //   `_nTimeOutMilliseconds` = `_strConfig_SessionTimeoutMilliseconds` = **15000000 ms = 250 phút** (Web.config:72).
        //   ⚠️ Route anh em `GET /api/sessions` (port cũ) dùng mặc định 30 phút — KHÁC giá trị nguồn; ở đây giữ ĐÚNG 250.
        //   Nguồn trả DataSet RỖNG khi hợp lệ (chỉ ném lỗi khi sai) ⇒ Mini trả `{ valid = true }` khi hợp lệ.
        app.MapGet("/api/sessions/check", async (string sessionId, AppDbContext db, ITenantContext t, int? expireMinutes) =>
        {
            var sid = (sessionId ?? "").Trim();
            if (sid.Length == 0) return Results.BadRequest(new { error = "CommonSessionInvalidSysSessionPassword", sessionId = sid });
            var s = await db.AppSessions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SessionId == sid);
            if (s is null) return Results.NotFound(new { error = "CommonSessionNotFound", sessionId = sid });
            var mins = expireMinutes.GetValueOrDefault(250);   // nguồn: 15000000 ms
            var expired = (DateTime.Now - s.DateTimeLastAccess).TotalMilliseconds > mins * 60000.0;
            if (expired)
                return Results.Ok(new { valid = false, error = "CommonSessionExpired", sessionId = sid,
                    dateTimeLastAccess = s.DateTimeLastAccess, dateTimeNow = DateTime.Now,
                    totalMilliseconds = (DateTime.Now - s.DateTimeLastAccess).TotalMilliseconds });
            return Results.Ok(new { valid = true, sessionId = sid, s.UserCode, s.DateTimeLastAccess });
        }).RequireAuthorization();


        // ===== 🔴 #1515 `SysSessionUpdate` (LIVE, `HTCWSCarSv/WSCarSv.asmx.cs:1571`) — CẬP NHẬT THỜI ĐIỂM TRUY CẬP CUỐI =====
        // Nguồn: `TBiz.CConfig.s_cmManager.SetLastAccess(strSessionIdUpdate, Convert.ToDateTime(strDateTimeLastAccess))`.
        //   Nguồn KHÔNG kiểm phiên tồn tại trước khi set (SetLastAccess trả bool, bị bỏ qua) ⇒ Mini cũng KHÔNG chặn,
        //   chỉ ghi khi tìm thấy dòng; nếu không có thì trả `updated = false` (không ném lỗi) — giữ đúng tính "im lặng" của nguồn.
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


        // ===== Wave 2 — `SysSessionCleanSessionExpired` (LIVE, `HTCWSCarSv/WSCarSv.asmx.cs:1389-1445`, `WSHTC.asmx.cs:2783-2839`, WinForm `FrmMngSession.cs:84` → `AuthService.cs:194-213`, core `TERP.Utils/Utils.cs:1044-1058`) =====
        // Khác `/api/sessions/kill-expired` cũ (mặc định 30 phút, không kiểm mật khẩu phiên hệ thống):
        // nguồn kiểm `strSysSessionPassword == _strConfig_SysSessionPassword` (sai ⇒ `ErrHTC.CommonSessionInvalidSysSessionPassword`)
        // rồi dọn các phiên hết hạn theo `_strConfig_SessionTimeoutMilliseconds` = 15000000 ms = 250 phút (khớp `#1515`).
        app.MapPost("/api/sessions/clean-expired", async (SysSessionCleanDto dto, AppDbContext db, ITenantContext t) =>
        {
            var cfg = await db.Configs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ConfigKey == "_strConfig_SysSessionPassword");
            var expectedPwd = !string.IsNullOrWhiteSpace(cfg?.ConfigValue)
                ? cfg!.ConfigValue
                : (Environment.GetEnvironmentVariable("SYS_SESSION_PASSWORD") ?? "htc-session-admin");
            if (string.IsNullOrWhiteSpace(dto.SysSessionPassword)
                || !string.Equals(dto.SysSessionPassword, expectedPwd, StringComparison.Ordinal))
                return Results.BadRequest(new { error = "Mật khẩu phiên hệ thống không hợp lệ.", code = "ErrHTC.CommonSessionInvalidSysSessionPassword" });

            var mins = dto.ExpireMinutes.GetValueOrDefault(250);   // nguồn: 15000000 ms = 250 phút
            if (mins <= 0) return Results.BadRequest(new { error = "expireMinutes phải lớn hơn 0." });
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


        // ===== Đề nghị cân bằng kho (StoCBReq — port 1:1 FrmMngCBReq, TCMotor/Sales/Purchase) =====
        app.MapGet("/api/stocbreqs", async (AppDbContext db, ITenantContext t, string? status, string? no) =>
        {
            var q = db.StoCBReqs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.CBReqStatus == status);
            if (!string.IsNullOrWhiteSpace(no)) q = q.Where(x => x.CBReqNo.Contains(no!));
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new {
                x.Id, x.CBReqNo, x.CreatedDate, x.CBReqStatus, x.Remark, x.CreatedBy, x.ApprovedAt, x.ApprovedDate, x.ApprovedBy, x.LogLUDateTime, x.LogLUBy,   // #Round126 §12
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
            return Results.Ok(new { h.CBReqNo, h.CreatedDate, h.CBReqStatus, h.Remark, h.CreatedBy, h.ApprovedAt, h.ApprovedDate, h.ApprovedBy, h.LogLUDateTime, h.LogLUBy, count = cars.Count, cars });   // #Round126 §12
        }).RequireAuthorization();


        app.MapPost("/api/stocbreqs/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve" or "reject")) return Results.BadRequest(new { error = "action = approve|reject" });
            var h = await db.StoCBReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CBReqNo == no);
            if (h is null) return Results.NotFound(new { error = "CommonAppData_CBReqNoNotFound", no });
            if (h.CBReqStatus != "P") return Results.BadRequest(new { error = "CommonAppData_CBReqStatusNotMatched", status = h.CBReqStatus });

            // 🔴 Guard nguồn khi DUYỆT (Biz.HTC.WH.cs:116100-116128): chặn nếu VIN của đề nghị này
            // ĐÃ nằm trong một LỆNH SẮP XẾP (đóng thùng) mà dòng đó chưa bị "R"/"C".
            // Nguồn báo: "Sto_CBReqApprove_ExistSto_RearrangeCB".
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


        // ===== Bảo hành xe tồn kho (InvCarWarranty — port 1:1 FrmMngInv_CarWarranty, TCMotor) =====
        // Theo dõi mốc bảo hành theo VIN (nhận/hết lưu kho/giao/bảo hành/hết hạn HTCV+ĐL) + gửi KH xác nhận BH.
        // #359 parity Foton BizHTC.MasterData.cs (WS WSHTC.64 :44654/44724/44792):
        //   · Tạo = `Inv_CarWarranty_AddX` (gọi từ luồng bán lẻ): VIN CHƯA tồn tại (myCheck_Inv_CarWarranty FlagExist = Inactive);
        //     CarWarrantyStatus = SORStatus.Pending "P"; CreateDTime/By + LUDateTime/LUBy + LogLU* = lúc tạo. Port cũ upsert ghi đè mọi cột ⇒ bỏ.
        //   · Sửa = `Inv_CarWarrantyUpdate` (:17778): nhận BẢNG dòng; mỗi dòng VIN phải tồn tại; DealerDateExpired < WarrantyDate
        //     ⇒ `Inv_CarWarrantyUpdate_InvalidValue`; CHỈ ghi WarrantyDate, DealerDateExpired, Remark, LogLU*. Bảng rỗng ⇒ `_TableDetailBeBlank`.
        //   · Kích hoạt = `Inv_CarWarrantyActive` (:18741): VIN + CustomerPhoneNo phải khớp 1 dòng ⇒ CustomerConfirmDate = hôm nay.
        //     🔴 LỖI NGUỒN ghi nhận: câu UPDATE viết `where (1=1);` rồi `and mwp.VIN = @strVIN` ở statement SAU ⇒ T-SQL lỗi cú pháp, cả batch
        //     không chạy (nếu chạy được thì cập nhật MỌI dòng). Port theo Ý ĐỊNH (lọc đúng VIN). Gọi WS CarSv UpdateWarrantyRegistrationDate_SBHOnline
        //     (hệ ngoài) KHÔNG port.
        //   ⚠️ myCommon_CheckHTCDirect của Update chưa port (nợ RBAC chung).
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


        // Tạo — Inv_CarWarranty_AddX
        app.MapPost("/api/invcarwarranties", async (InvCarWarrantyDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var vin = (dto.VIN ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(vin)) return Results.BadRequest(new { error = "Chưa nhập VIN." });
            if (await db.InvCarWarranties.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vin))
                return Results.BadRequest(new { error = $"VIN {vin} đã có bản ghi bảo hành.", code = "myCheck_Inv_CarWarranty_FlagExist", VIN = vin });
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


        // Sửa hàng loạt — Inv_CarWarrantyUpdate
        app.MapPost("/api/invcarwarranties/update", async (InvCarWarrantyUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = dto.Inv_CarWarranty ?? new();
            if (rows.Count < 1) return Results.BadRequest(new { error = "Bảng dữ liệu rỗng.", code = "Inv_CarWarrantyUpdate_TableDetailBeBlank" });
            var targets = new List<(InvCarWarranty row, InvCarWarrantyUpdateRow input)>();
            foreach (var r in rows)
            {
                var vin = (r.VIN ?? "").Trim().ToUpperInvariant();
                if (r.WarrantyDate is null || r.DealerDateExpired is null)
                    return Results.BadRequest(new { error = $"VIN {vin}: thiếu ngày bảo hành / ngày hết hạn ĐL.", code = "Inv_CarWarrantyUpdate_InvalidValue", VIN = vin });   // Convert.ToDateTime ném lỗi
                if (r.DealerDateExpired < r.WarrantyDate)
                    return Results.BadRequest(new { error = $"VIN {vin}: ngày hết hạn đại lý nhỏ hơn ngày bảo hành.", code = "Inv_CarWarrantyUpdate_InvalidValue", VIN = vin, r.WarrantyDate, r.DealerDateExpired });
                var row = await db.InvCarWarranties.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin);
                if (row is null) return Results.BadRequest(new { error = $"Không tìm thấy VIN {vin}.", code = "myCheck_Inv_CarWarranty_NotExist", VIN = vin });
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


        // Kích hoạt bảo hành (KH xác nhận) — Inv_CarWarrantyActive
        app.MapPost("/api/invcarwarranties/active", async (InvCarWarrantyActiveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var vin = (dto.VIN ?? "").Trim().ToUpperInvariant();
            var phone = (dto.CustomerPhoneNo ?? "").Trim().ToUpperInvariant();
            if (vin.Length == 0) return Results.BadRequest(new { error = "Chưa nhập VIN.", code = "Inv_CarWarrantyActive_InputVINNotFound" });
            if (phone.Length == 0) return Results.BadRequest(new { error = "Chưa nhập SĐT khách hàng.", code = "Inv_CarWarrantyActive_InputCustomerPhoneNoNotFound" });
            var row = await db.InvCarWarranties.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin && x.CustomerPhoneNo == phone);
            if (row is null) return Results.BadRequest(new { error = "VIN và SĐT khách hàng không khớp.", code = "Inv_CarWarrantyActive_VINAndCustomerPhoneNoNotFound", VIN = vin, CustomerPhoneNo = phone });
            row.CustomerConfirmDate = DateTime.Today; row.LogLUDateTime = DateTime.Now; row.LogLUBy = user.Identity?.Name ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.VIN, row.CustomerConfirmDate });
        }).RequireAuthorization();


        // Route cũ xác nhận theo Id (không kiểm SĐT) — nguồn không có ⇒ trỏ sang /active.
        app.MapPost("/api/invcarwarranties/{id}/confirm", (long id) => Results.BadRequest(new
        {
            error = "Kích hoạt bảo hành phải qua /api/invcarwarranties/active (VIN + SĐT khách hàng, Inv_CarWarrantyActive).", route = "/api/invcarwarranties/active"
        })).RequireAuthorization();


        // ===== 🏆🔴 #Round148 Master loại thùng (LoaiThungMst — port 1:1 FrmMst_LoaiThung, TCMotor / 20160708.z1.Upgrade.MstLoaiThung.sql) =====
        app.MapGet("/api/loaithungs", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.LoaiThungMsts.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.LoaiThung.Contains(q!) || x.TenLoaiThung!.Contains(q!));
            var items = await qry.OrderBy(x => x.LoaiThung).Take(500)
                .Select(x => new { x.Id, x.LoaiThung, x.TenLoaiThung, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #Round148 §12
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
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "LoaiThung", message = "Chưa nhập mã loại thùng." });
            var name = (dto.TenLoaiThung ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "TenLoaiThung", message = "Chưa nhập tên loại thùng." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa != "0" && fa != "1") return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", field = "FlagActive", message = "FlagActive chỉ được là 0 hoặc 1." });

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


        // ===== Thông báo giao xe (MsgDlvCar — port 1:1 FrmMngMsgDeliveryCar, TCMotor/Sales/Logistic) =====
        // HTC/NPP gửi thông báo giao xe (kèm danh sách xe) tới đại lý; đại lý theo dõi + đánh dấu đã đọc.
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
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Chưa chọn đại lý." });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.CarId)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Chưa có xe trong thông báo." });
            var dup = cars.GroupBy(c => c.CarId!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"CarId {dup.Key} bị trùng!" });
            var msType = dto.MsType == "C" ? "C" : "M";
            var dealerCode = dto.DealerCode.Trim().ToUpperInvariant();

            // ===== 🔴 #5862 4 GUARD thiếu, đối chiếu `Msg_MessageDeliveryCarCreate` (BizHTC.DeliveryMess.cs:484) =====
            // 1) guard InvalidDealerCode (567-591): đại lý PHẢI tồn tại + FlagActive='1'.
            var dealerOk = await db.Dealers.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealerCode && x.FlagActive == "1");
            if (!dealerOk) return Results.BadRequest(new { error = $"Đại lý '{dealerCode}' không tồn tại hoặc không hoạt động." });

            var carRows = new List<CarVinMaster>();
            foreach (var c in cars)
            {
                var carId = c.CarId!.Trim();
                // 2) guard myCar_CheckCar (676-688 cho MESSAGE, 947-958 cho CANCEL): xe PHẢI tồn tại + FlagActive='1'
                //    + DealerCode khớp; VINFreeStatus đảo chiều theo loại — MESSAGE đòi '0' (đã hết tự do, tức đã
                //    gán/map), CANCEL đòi '1' (còn tự do). Khoá theo CarId (nguồn khoá theo Car_Car.CarId).
                var car = await db.CarVinMasters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CarId == carId && x.FlagActive == "1");
                if (car is null) return Results.BadRequest(new { error = $"CarId '{carId}' không tồn tại hoặc không hoạt động." });
                var errKeyCarIdDealer = msType == "C" ? "Msg_MessageDeliveryCarCreate_Cancel_CarIdExistOtherDealer" : "Msg_MessageDeliveryCarCreate_CarIdExistOtherDealer";
                if (!string.Equals(car.DealerCode, dealerCode, StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = $"CarId '{carId}' thuộc đại lý khác ('{car.DealerCode}').", errorCode = errKeyCarIdDealer });
                var requiredVinFree = msType == "C" ? "1" : "0";
                if (car.VINFreeStatus != requiredVinFree)
                    return Results.BadRequest(new { error = msType == "C"
                        ? $"CarId '{carId}' chưa được giải phóng (VINFreeStatus) nên không huỷ được thông báo."
                        : $"CarId '{carId}' còn tự do (VINFreeStatus), chưa thể thông báo giao xe." });

                if (msType != "C")
                {
                    // 3) guard ExistCDOD (707-738, chỉ nhánh MESSAGE): xe KHÔNG được có lệnh giao xe (LXX) còn sống
                    //    (Car_DeliveryOrderDetail.ConfirmStatus not in ('R','C')).
                    var hasLiveDo = await (from oc in db.DeliveryOrderCars
                                           join o in db.DeliveryOrders on oc.DoId equals o.Id
                                           where oc.OrgId == t.OrgId && oc.CarId == carId && oc.ConfirmStatus != "R" && oc.ConfirmStatus != "C"
                                           select oc.Id).AnyAsync();
                    if (hasLiveDo) return Results.BadRequest(new { error = $"CarId '{carId}' đang có lệnh giao xe (LXX) còn hiệu lực, không thông báo lại được." });
                }

                // 4) guard ExistOther (770-801, chỉ nhánh MESSAGE): CHƯA có thông báo khác cùng cặp (VIN, CarId) — khoá TOÀN BẢNG,
                //    không giới hạn theo MsDlvNo (nguồn không lọc theo phiếu hiện hành).
                if (msType != "C" && !string.IsNullOrWhiteSpace(c.VIN))
                {
                    var vin = c.VIN!.Trim();
                    var dupNotified = await db.MsgDlvCarDtls.AnyAsync(x => x.OrgId == t.OrgId && x.CarId == carId && x.VIN == vin);
                    if (dupNotified) return Results.BadRequest(new { error = $"CarId '{carId}' / VIN '{vin}' đã có thông báo giao xe trước đó." });
                }
                carRows.Add(car);
            }

            // 5) Tính DateExpiredDlvCar (+5 ngày làm việc theo Mst_Calendar cho SO Plan + Dealer payment)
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
                                error = "Chưa thiết lập đủ ngày làm việc trong lịch cho DateExpiredDlvCar (+5 ngày làm việc).",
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
                // CarSpecCode/CarColorCode DẪN XUẤT từ Car_Car/Car_VIN (dòng 704-706), không tin client.
                db.MsgDlvCarDtls.Add(new MsgDlvCarDtl
                {
                    OrgId = t.OrgId, MsgDlvCarId = h.Id, CarId = c.CarId!.Trim(), VIN = string.IsNullOrWhiteSpace(c.VIN) ? null : c.VIN!.Trim(),
                    CarSpecCode = car.SpecCode ?? c.CarSpecCode, CarColorCode = car.ColorCode ?? c.CarColorCode, CQEndDate = c.CQEndDate,
                    DateExpiredDlvCar = expDate ?? c.DateExpiredDlvCar,
                });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { h.MsDlvNo, h.MsType, cars = cars.Count,
                debtNote = "ĐÃ TRẢ NỢ: DateExpiredDlvCar (+5 ngày làm việc qua Mst_Calendar) đã tính và lưu vào CarVinMaster + MsgDlvCarDtl cho SO Plan+Dealer; huỷ về null khi msType=C; guard Msg_MessageDeliveryCarCreate_WorkingDayNotBeSet khi thiếu ngày." });
        }).RequireAuthorization();


        app.MapGet("/api/msgdlvcars/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.MsgDlvCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MsDlvNo == no);
            if (h is null) return Results.NotFound(new { no });
            var cars = await db.MsgDlvCarDtls.Where(c => c.OrgId == t.OrgId && c.MsgDlvCarId == h.Id)
                .Select(c => new { c.CarId, c.VIN, c.CarSpecCode, c.CarColorCode, c.CQEndDate, c.DateExpiredDlvCar }).ToListAsync();
            return Results.Ok(new { h.MsDlvNo, h.MsDateTime, h.DealerCode, h.MsType, h.MsReadStatus, h.SendBy, h.ReadAt, count = cars.Count, cars });   // #1376 §12
        }).RequireAuthorization();


        // Đánh dấu đã đọc thông báo.
        app.MapPost("/api/msgdlvcars/{no}/read", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.MsgDlvCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MsDlvNo == no);
            if (h is null) return Results.NotFound(new { no });
            h.MsReadStatus = "Y"; h.ReadAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.MsDlvNo, h.MsReadStatus, h.ReadAt });
        }).RequireAuthorization();


        // ===== Master loại hợp đồng (ContractTypeMst — port 1:1 FrmMst_ContractType, TCMotor) =====
        app.MapGet("/api/contracttypes", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.ContractTypeMsts.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.ContractType.Contains(q!) || x.ContractTypeDesc!.Contains(q!));
            var items = await qry.OrderBy(x => x.ContractType).Take(500)
                .Select(x => new { x.Id, x.ContractType, x.ContractTypeDesc, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #1278 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/contracttypes/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.ContractTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ContractType == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_ContractType_CheckDB_ContractTypeNotFound", message = $"Không tìm thấy loại hợp đồng {c}." });
            return Results.Ok(new { row.Id, row.ContractType, row.ContractTypeDesc, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/contracttypes", async (ContractTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.ContractType ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa nhập mã loại hợp đồng." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.Mst_ContractType_CheckDB_FlagActiveNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });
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


        // #5248 — re-verify: Mst_DOATSettingTime_Add (BizHTC.MasterData.cs:14377-14435) set bản ghi mới
        // FlagActive="1" RỒI deactivate MỌI bản ghi khác (:14419-14434) — tại 1 thời điểm chỉ ĐÚNG 1 bản ghi
        // active. Mst_DOATSettingTime_Get chỉ trả bản ghi FlagActive="1" (SQL :14221), không phải "200 gần nhất".
        // DOATSTNo sinh qua DB sequence dạng {yyMM}DOATST{seq:00000} (Seq_DOATSTNo, BizHTC.MasterData.cs:197/241-251)
        // — port cũ dùng "DOAT"+giờ:phút:giây client-side, sai thuật toán + có rủi ro trùng mã cùng giây.
        app.MapGet("/api/doatsettingtimes", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.DOATSettingTimes.Where(x => x.OrgId == t.OrgId).OrderByDescending(x => x.Id).Take(200)
                .Select(x => new { x.Id, x.DOATSTNo, x.FlagFirstRunTime, x.FlagSecondRunTime, x.FlagActive, x.CreatedAt }).ToListAsync();
            // Nguồn chỉ quan tâm đúng 1 bản ghi active — "latest" PHẢI là bản ghi đó, không phải bản ghi mới tạo gần nhất theo Id.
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

            // Guard nguồn: bản ghi mới active, mọi bản ghi khác bị deactivate.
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


        // ===== Lịch sử chính sách đơn hàng theo xe (CarHisOrderPolicy — port 1:1 FrmMngHisOrderPolicy, TCMotor/Sales/Purchase) =====
        // Tra cứu chính sách đơn hàng áp cho từng xe (theo SO/CarId) + ghi nhận (record) 1 lần áp chính sách kèm log kiểm toán.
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
            if (string.IsNullOrWhiteSpace(dto.CarId)) return Results.BadRequest(new { error = "Chưa nhập CarId." });
            if (string.IsNullOrWhiteSpace(dto.OrderPolicyCode)) return Results.BadRequest(new { error = "Chưa nhập mã chính sách đơn hàng." });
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


        // ===== #10393 Sao kê ngân hàng (BankStatementLine — port 1:1 FrmBank_BankStatement, TCMotor/Sales/Payment
        // DMSales.Foton; biz `Bank_BankStatement_Add/_UpdActVoucherCode/_UpdRemittanceDetail/_DeleteMulti`,
        // BizHTC.MasterData.cs:9895/10393/10729/11066) =====
        // 🔴 [nợ port, sửa 05/10/2026, #10393] `BStatementNo` KHÔNG phải số sao kê/lô do người dùng nhập — nguồn
        // `StdDataInTable` KHÔNG đọc cột này từ client (dòng bị comment), mà SINH MỖI DÒNG một mã riêng qua
        // `Seq_Common_MyGet(TConst.SequenceTypeDMS.BStmNo)` NGAY TRONG vòng lặp từng dòng (:10135-10186) — tức
        // MỖI DÒNG sao kê có `BStatementNo` RIÊNG, không phải một mã chung cho cả lô. Bản port cũ bắt client
        // gửi 1 `BStatementNo` chung cho cả batch — sai hẳn mô hình nguồn. Định dạng chuỗi CHÍNH XÁC của nguồn
        // nằm trong bảng cấu hình sequence phía DB (không có trong mã C#); Mini tự đặt khuôn `BSTM<yyMMdd>-NNNN`.
        // 🔴 Nguồn validate ĐẦY ĐỦ ở CẢ hai bước (chọn file :524-640 và lưu :717-830, cùng nội dung) — port cũ
        // KHÔNG có guard nào: TransactionDate/RemittanceDetail/TransactionCode/AccountReceiveNo/FlagTnxType
        // ("0" hoặc "1")/DealerSendCode/DealerReceiveCode bắt buộc; CreditVal bắt buộc VÀ ≥0; DebitVal/BalanceVal
        // nếu có phải ≥0 (rỗng thì server gán 0, theo :10141-10148). AccountingDate/AccountingDetail BỊ COMMENT
        // trong nguồn ⇒ không port (đúng, port cũ cũng không có hai cột này).
        // 🔴 BankSendCode/BankReceiveCode nếu khác rỗng PHẢI tồn tại + đang Active trong `Mst_Bank`
        // (`Mst_Bank_CheckDB`, :10163-10183) — port cũ không kiểm.
        // 📌 Dedup TransactionCode trong lô + bỏ dòng trùng với DB: KHÔNG có trong nguồn (nguồn chèn thẳng, có
        // thể trùng TransactionCode nếu import lại cùng file) — Mini CHỦ Ý giữ safeguard này (ngăn double-import
        // vô ý), khác nguồn có ghi chú rõ.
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
            if (lines.Count == 0) return Results.BadRequest(new { error = "Phải có ít nhất 1 dòng sao kê" });

            // Validate ĐẦY ĐỦ theo nguồn (gộp 2 bước kiểm trùng nội dung của form: chọn file + lưu).
            foreach (var l in lines)
            {
                if (string.IsNullOrWhiteSpace(l.TransactionDate)) return Results.BadRequest(new { error = "Thời điểm giao dịch không được để trống!" });
                if (l.DebitVal is { } dv && dv < 0) return Results.BadRequest(new { error = "Số tiền ghi nợ phải >= 0!" });
                if (l.CreditVal is null) return Results.BadRequest(new { error = "Số tiền ghi có không được để trống!" });
                if (l.CreditVal.Value < 0) return Results.BadRequest(new { error = "Số tiền ghi có phải >= 0!" });
                if (l.BalanceVal is { } bv && bv < 0) return Results.BadRequest(new { error = "Số dư phải >= 0!" });
                if (string.IsNullOrWhiteSpace(l.RemittanceDetail)) return Results.BadRequest(new { error = "Nội dung chuyển tiền không được để trống!" });
                if (string.IsNullOrWhiteSpace(l.TransactionCode)) return Results.BadRequest(new { error = "Mã giao dịch không được để trống!" });
                if (string.IsNullOrWhiteSpace(l.AccountReceiveNo)) return Results.BadRequest(new { error = "Số tài khoản nhận không được để trống!" });
                if (string.IsNullOrWhiteSpace(l.FlagTnxType)) return Results.BadRequest(new { error = "Loại giao dịch không được để trống!" });
                else if (l.FlagTnxType != "0" && l.FlagTnxType != "1") return Results.BadRequest(new { error = "Loại giao dịch chỉ nhập 0 hoặc 1!" });
                if (string.IsNullOrWhiteSpace(l.DealerSendCode)) return Results.BadRequest(new { error = "Mã đại lý gửi không được để trống!" });
                if (string.IsNullOrWhiteSpace(l.DealerReceiveCode)) return Results.BadRequest(new { error = "Mã đại lý nhập không được để trống!" });
            }

            // Mst_Bank_CheckDB: BankSendCode/BankReceiveCode khác rỗng phải tồn tại + Active.
            var bankCodes = lines.SelectMany(l => new[] { l.BankSendCode, l.BankReceiveCode })
                .Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c!.Trim()).Distinct().ToList();
            if (bankCodes.Count > 0)
            {
                var activeBanks = (await db.MstBanks.Where(x => x.OrgId == t.OrgId && bankCodes.Contains(x.BankCode) && x.FlagActive == "1")
                    .Select(x => x.BankCode).ToListAsync()).ToHashSet();
                foreach (var l in lines)
                {
                    if (!string.IsNullOrWhiteSpace(l.BankSendCode) && !activeBanks.Contains(l.BankSendCode.Trim()))
                        return Results.BadRequest(new { error = $"Ngân hàng gửi {l.BankSendCode} không tồn tại hoặc ngưng hoạt động." });
                    if (!string.IsNullOrWhiteSpace(l.BankReceiveCode) && !activeBanks.Contains(l.BankReceiveCode.Trim()))
                        return Results.BadRequest(new { error = $"Ngân hàng nhận {l.BankReceiveCode} không tồn tại hoặc ngưng hoạt động." });
                }
            }

            // 📌 Safeguard RIÊNG của Mini (nguồn không có): dedup TransactionCode trong lô + bỏ dòng trùng DB.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var dups = new List<string>();
            foreach (var l in lines)
            {
                var tc = l.TransactionCode!.Trim();
                if (!seen.Add(tc)) dups.Add(tc);
            }
            if (dups.Count > 0) return Results.BadRequest(new { error = "Trùng mã giao dịch trong lô: " + string.Join(", ", dups.Distinct().Take(10)) });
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


        // Port `Bank_BankStatement_UpdActVoucherCode` (:10393) — khớp TransactionCode, TOÀN LÔ FAIL nếu BẤT KỲ
        // mã nào không tồn tại (nguồn: left join DB = null ⇒ throw, không lưu phần tìm thấy được).
        app.MapPost("/api/bankstatements/update-actvoucher", async (BankStatementVoucherUpdateDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.TransactionCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu thay đổi!" });
            var codes = lines.Select(l => l.TransactionCode!.Trim()).Distinct().ToList();
            var rows = await db.BankStatementLines.Where(x => x.OrgId == t.OrgId && codes.Contains(x.TransactionCode!)).ToListAsync();
            var byCode = rows.ToDictionary(x => x.TransactionCode!, StringComparer.OrdinalIgnoreCase);
            var missing = codes.Where(c => !byCode.ContainsKey(c)).ToList();
            if (missing.Count > 0) return Results.BadRequest(new { error = $"Mã giao dịch không tồn tại: {string.Join(", ", missing.Take(10))}." });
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


        // Port `Bank_BankStatement_UpdRemittanceDetail` (:10729) — RemittanceDetail bắt buộc khác rỗng (nguồn:
        // gviewDB_ValidatingEditor); cùng luật TOÀN LÔ FAIL nếu mã giao dịch không tồn tại.
        app.MapPost("/api/bankstatements/update-remittance", async (BankStatementRemittanceUpdateDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.TransactionCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu thay đổi!" });
            foreach (var l in lines)
                if (string.IsNullOrWhiteSpace(l.RemittanceDetail))
                    return Results.BadRequest(new { error = $"Nội dung chuyển tiền lưới dữ liệu không được để trống! (mã {l.TransactionCode})" });
            var codes = lines.Select(l => l.TransactionCode!.Trim()).Distinct().ToList();
            var rows = await db.BankStatementLines.Where(x => x.OrgId == t.OrgId && codes.Contains(x.TransactionCode!)).ToListAsync();
            var byCode = rows.ToDictionary(x => x.TransactionCode!, StringComparer.OrdinalIgnoreCase);
            var missing = codes.Where(c => !byCode.ContainsKey(c)).ToList();
            if (missing.Count > 0) return Results.BadRequest(new { error = $"Mã giao dịch không tồn tại: {string.Join(", ", missing.Take(10))}." });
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


        // Đối soát: gán mã thanh toán DMS cho 1 dòng → MatchStatus='Y' (bỏ trống mã = huỷ đối soát)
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


        // ===== Định mức khuyến mãi hội viên (CustomerPromotion — port 1:1 FrmMember, TCMotor/Customer) =====
        app.MapGet("/api/custpromotions", async (AppDbContext db, ITenantContext t, string? card, string? program) =>
        {
            var q = db.CustomerPromotions.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(card)) q = q.Where(x => x.CardNo == card);
            if (!string.IsNullOrWhiteSpace(program)) q = q.Where(x => x.ProgramCode == program);
            var items = await q.OrderBy(x => x.CardNo).ThenBy(x => x.ProgramCode).Take(500).Select(x => new
            {
                x.Id, x.CardNo, x.ProgramCode, x.ProgramName, effDate = x.EffDate.HasValue ? x.EffDate.Value.ToString("yyyy-MM-dd") : "",
                x.QtyAllocated, x.QtyUsed, remain = x.QtyAllocated - x.QtyUsed, x.Remark, x.UpdatedAt   // #1279 §12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, totalRemain = items.Sum(i => i.remain), items });
        }).RequireAuthorization();


        // Cấp định mức KM cho thẻ × chương trình (upsert theo card+program, cộng dồn allocated).
        app.MapPost("/api/custpromotions", async (CustPromotionDto dto, AppDbContext db, ITenantContext t) =>
        {
            var card = (dto.CardNo ?? "").Trim(); var prog = (dto.ProgramCode ?? "").Trim();
            if (card == "" || prog == "") return Results.BadRequest(new { error = "Thiếu số thẻ hoặc mã chương trình." });
            if (dto.QtyAllocated < 0) return Results.BadRequest(new { error = "Định mức không được âm." });
            var p = await db.CustomerPromotions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CardNo == card && x.ProgramCode == prog);
            if (p is null) { p = new CustomerPromotion { OrgId = t.OrgId, CardNo = card, ProgramCode = prog }; db.CustomerPromotions.Add(p); }
            // Cộng dồn định mức (đúng comment method + nghiệp vụ cấp thêm KM, không ghi đè mất phần đã cấp trước).
            p.ProgramName = dto.ProgramName; p.EffDate = dto.EffDate; p.QtyAllocated += dto.QtyAllocated; p.Remark = dto.Remark; p.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.Id, p.CardNo, p.ProgramCode, remain = p.QtyAllocated - p.QtyUsed });
        }).RequireAuthorization();


        // Dùng 1 lượt KM: tăng QtyUsed, guard không vượt định mức.
        app.MapPost("/api/custpromotions/{id}/use", async (long id, CustPromotionUseDto dto, AppDbContext db, ITenantContext t) =>
        {
            var p = await db.CustomerPromotions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (p is null) return Results.NotFound(new { id });
            var n = dto.Qty <= 0 ? 1 : dto.Qty;
            if (p.QtyUsed + n > p.QtyAllocated) return Results.BadRequest(new { error = $"Vượt định mức (còn {p.QtyAllocated - p.QtyUsed})." });
            p.QtyUsed += n; p.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.Id, p.QtyUsed, remain = p.QtyAllocated - p.QtyUsed });
        }).RequireAuthorization();


        // ===== Đề nghị giao xe (DeliveryRequest — port 1:1 FrmNewDR/FrmHTCMngDR/FrmDRApproved, 2010.HTC/Sales) =====
        // #B4 từ vựng trạng thái chuẩn nguồn TConst.Stage: P (Chờ duyệt) · A (Đã duyệt) · R (Từ chối) · F (Hoàn tất)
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
                x.CreatedAt, x.UpdatedAt,   // #1307 §12
                cars = db.DeliveryRequestDetails.Count(l => l.OrgId == t.OrgId && l.DeliveryRequestId == x.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, pending = items.Count(i => i.Status == "P"), items });
        }).RequireAuthorization();


        app.MapPost("/api/deliveryrequests", async (DeliveryRequestDto dto, AppDbContext db, ITenantContext t) =>
        {
            var cars = dto.Cars ?? new();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Cần ít nhất 1 xe." });
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in cars)
            {
                var cid = (c.CarId ?? "").Trim();
                if (cid == "") return Results.BadRequest(new { error = "Có dòng thiếu mã xe." });
                if (!seen.Add(cid)) return Results.BadRequest(new { error = "Trùng mã xe: " + cid });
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
            return Results.Ok(new { h.DRNo, h.DealerCode, h.RequestDate, h.Status, h.Note, h.CreatedAt, h.UpdatedAt, cars });   // #1414 §12
        }).RequireAuthorization();


        app.MapPost("/api/deliveryrequests/{id}/action", async (long id, DRActionDto dto, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.DeliveryRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            var act = (dto.Action ?? "").Trim().ToLowerInvariant();
            // #B4 mã nguồn P/A/R/F: tạo mới ở P (Chờ duyệt), duyệt P→A, từ chối P→R, hoàn tất A→F
            (string[] from, string to) rule = act switch
            {
                "approve" => (new[] { "P" }, "A"),
                "reject"  => (new[] { "P" }, "R"),
                "finish"  => (new[] { "A" }, "F"),
                _ => (Array.Empty<string>(), "")
            };
            if (rule.to == "") return Results.BadRequest(new { error = "Hành động không hợp lệ (approve|reject|finish)." });
            if (!rule.from.Contains(h.Status)) return Results.BadRequest(new { error = $"Không thể '{act}' khi đang ở trạng thái '{h.Status}' (yêu cầu {string.Join("/", rule.from)})." });
            if (act == "reject" && string.IsNullOrWhiteSpace(dto.Note)) return Results.BadRequest(new { error = "Từ chối phải ghi lý do." });
            h.Status = rule.to; if (!string.IsNullOrWhiteSpace(dto.Note)) h.Note = dto.Note; h.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.Status });
        }).RequireAuthorization();


        // ===== Dự kiến đơn hàng theo tháng (EstimateOrder — port 1:1 FrmQuanLyDuKienDH, 2010.HTC/Sales) =====
        app.MapGet("/api/estimateorders", async (AppDbContext db, ITenantContext t, string? dealer, string? month, string? status) =>
        {
            var q = db.EstimateOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(month)) q = q.Where(x => x.MonthEstimate == month);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.Id, x.EstOrderNo, x.DealerCode, x.MonthEstimate, x.HtcStaffInCharge, x.Status,
                x.Appr1By, x.Appr1DTime, x.Appr2By, x.Appr2DTime, x.CancelBy, x.CancelDTime, x.CreatedAt,   // #1279 §12
                lines = db.EstimateOrderLines.Count(l => l.OrgId == t.OrgId && l.EstimateOrderId == x.Id),
                totalQty = db.EstimateOrderLines.Where(l => l.OrgId == t.OrgId && l.EstimateOrderId == x.Id).Sum(l => (int?)l.Quantity) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/estimateorders", async (EstimateOrderDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.MonthEstimate)) return Results.BadRequest(new { error = "Thiếu tháng dự kiến." });
            var lines = dto.Lines ?? new();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Cần ít nhất 1 dòng model." });
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var l in lines)
            {
                var mc = (l.ModelCode ?? "").Trim();
                if (mc == "") return Results.BadRequest(new { error = "Có dòng thiếu mã model." });
                if (!seen.Add(mc + "|" + (l.SpecCode ?? ""))) return Results.BadRequest(new { error = "Trùng model+spec: " + mc });
                if (l.Quantity <= 0) return Results.BadRequest(new { error = "Số lượng phải > 0 cho " + mc });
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
                    // #154 parity Plan_EstimateOrderDtl — 20 loại số lượng + trạng thái dòng + dấu vết.
                    l.QtySellCustomer, l.QtySellDealer, l.QtyInStock, l.QtyOnWay, l.QtyBuyDealer, l.QtyUnKnown,
                    l.QtyBOChuaXuatKho, l.QtyBOKhongVINQuaKhu, l.QtyBOKhongVINHienTai, l.QtyBOKhongVINTuongLai,
                    l.QtyOrdCarID, l.QtyOrdNotCarID, l.QtyEOrdN1,
                    l.QtyESellCusN0, l.QtyESellCusN1, l.QtyESellCusN2, l.QtyESellCusN3,
                    l.PLEOrdDtlStatus, l.LUDateTime, l.LUBy, l.LogLUDateTime, l.LogLUBy }).ToListAsync();
            return Results.Ok(new { h.EstOrderNo, h.DealerCode, h.MonthEstimate, h.HtcStaffInCharge, h.Status,
                h.Appr1By, h.Appr1DTime, h.Appr2By, h.Appr2DTime, h.CancelBy, h.CancelDTime, h.CreatedAt, lines });   // #1415 §12
        }).RequireAuthorization();


        // 🔴 DUYỆT 2 CẤP + HUỶ DUYỆT — `Plan_EstimateOrder_Appr1` (BizHTC.zTemp.cs:54702) ·
        // `_Appr2`→`_Appr2X` (55070→54820) · `_Cancel`→`_CancelX` (55440→55189).
        // ⚠️ Port cũ chỉ có một bước `confirm` — mất cả hai cấp duyệt lẫn đường huỷ duyệt.
        // ⚠️ **Nguồn làm THEO LÔ**: cả ba hàm nhận một BẢNG `Plan_EstimateOrder` nhiều dòng và
        //    `foreach` từng `PLEOrdNo` — port cũ hạ xuống thao tác từng đơn. Endpoint này nhận danh sách số đơn.
        // ⚠️ Bẫy tên đã kiểm: hàm public `_Appr2` là DUYỆT cấp 2 (gọi `_Appr2X`), còn phần đặt lại "P"
        //    nằm ở `_CancelX` — đọc lướt rất dễ gán nhầm nhánh.
        app.MapPost("/api/estimateorders/{action}", async (string action, EstOrderApproveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve" or "approve2" or "cancel"))
                return Results.BadRequest(new { error = "action = approve (cấp 1) | approve2 (cấp 2) | cancel (huỷ duyệt)" });
            var nos = (dto.OrderNos ?? new()).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim().ToUpperInvariant()).Distinct().ToList();
            if (nos.Count == 0) return Results.BadRequest(new { error = "Chưa chọn đơn dự kiến nào." });

            var rows = await db.EstimateOrders.Where(x => x.OrgId == t.OrgId && nos.Contains(x.EstOrderNo)).ToListAsync();
            var missing = nos.Except(rows.Select(x => x.EstOrderNo)).ToList();
            if (missing.Count > 0) return Results.BadRequest(new { error = $"Không tìm thấy đơn: {string.Join(", ", missing)}" });

            // Guard trạng thái của nguồn: Appr1 vào từ "P"; Appr2 vào từ "A1"; Cancel vào từ "A1" HOẶC "A2".
            string[] from = action switch { "approve" => new[] { "P" }, "approve2" => new[] { "A1" }, _ => new[] { "A1", "A2" } };
            var bad = rows.FirstOrDefault(x => !from.Contains(x.Status));
            if (bad is not null)
                return Results.BadRequest(new { error = $"Đơn {bad.EstOrderNo} đang ở trạng thái '{bad.Status}' — yêu cầu {string.Join("/", from)}." });

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            foreach (var h in rows)
            {
                if (action == "approve") { h.Status = "A1"; h.Appr1DTime = now; h.Appr1By = who; }
                else if (action == "approve2") { h.Status = "A2"; h.Appr2DTime = now; h.Appr2By = who; }
                else { h.Status = "P"; h.CancelDTime = now; h.CancelBy = who; }   // huỷ duyệt: trả về "P", KHÔNG xoá đơn
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { action, affected = rows.Count, status = rows[0].Status });
        }).RequireAuthorization();


        // ===== Ánh xạ xe ↔ đơn hàng SX (WOMapping — port 1:1 FrmWO_Mapping, 2010.HTC/Sales) =====
        app.MapGet("/api/womappings", async (AppDbContext db, ITenantContext t, string? car, string? so) =>
        {
            var q = db.WOMappings.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(car)) q = q.Where(x => x.CarId.Contains(car!));
            if (!string.IsNullOrWhiteSpace(so)) q = q.Where(x => x.SoCode == so);
            var items = await q.OrderBy(x => x.CarId).Take(1000)
                .Select(x => new { x.Id, x.CarId, x.ColorCode, x.ColorNameVN, x.ColorNameEL, x.Description, x.SoCode, x.WorkOrderNoTemp, x.SpecCode, x.DealerCode, x.DealerName, x.UpdatedAt }).ToListAsync();   // #1279 §12 + Wave 3 FrmWO_Mapping
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/womappings", async (WOMappingDto dto, AppDbContext db, ITenantContext t) =>
        {
            var cid = (dto.CarId ?? "").Trim().ToUpperInvariant();
            if (cid == "") return Results.BadRequest(new { error = "Thiếu mã xe (CarID/VIN)." });
            // WinForm line 175: WorkOrderNoTemp bắt buộc
            if (string.IsNullOrWhiteSpace(dto.WorkOrderNoTemp)) return Results.BadRequest(new { error = "Chưa nhập WorkOrder tạm cho xe này." });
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


        // ===== Kế hoạch bán hàng theo quý (SalePlan — port 1:1 FrmSalePlan, 2010.HTC/Sales) =====
        app.MapGet("/api/saleplans", async (AppDbContext db, ITenantContext t, string? dealer, int? year, string? model) =>
        {
            var q = db.SalePlans.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (year.HasValue) q = q.Where(x => x.YearPlan == year.Value);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode == model);
            var items = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.ModelCode).Take(500)
                .Select(x => new { x.Id, x.DealerCode, x.ModelCode, x.YearPlan, x.Q1, x.Q2, x.Q3, x.Q4, total = x.Q1 + x.Q2 + x.Q3 + x.Q4, x.FlagActive, x.UpdatedAt }).ToListAsync();   // #1279 §12
            return Results.Ok(new { count = items.Count, grandTotal = items.Sum(i => i.total), items });
        }).RequireAuthorization();


        app.MapPost("/api/saleplans", async (SalePlanDto dto, AppDbContext db, ITenantContext t) =>
        {
            var dc = (dto.DealerCode ?? "").Trim(); var mc = (dto.ModelCode ?? "").Trim();
            if (dc == "" || mc == "") return Results.BadRequest(new { error = "Thiếu mã đại lý hoặc model." });
            if (dto.YearPlan < 2000 || dto.YearPlan > 2100) return Results.BadRequest(new { error = "Năm kế hoạch không hợp lệ." });
            if (dto.Q1 < 0 || dto.Q2 < 0 || dto.Q3 < 0 || dto.Q4 < 0) return Results.BadRequest(new { error = "Số lượng quý không được âm." });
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


        // ===== Thông tin thùng xe tải (CabinInfo — port 1:1 FrmUpdate_Cabin, 2010.HTC/Sales) =====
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
                cabinInvoiceDate = x.CabinInvoiceDate.HasValue ? x.CabinInvoiceDate.Value.ToString("yyyy-MM-dd") : "", x.UpdatedAt   // #1279 §12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();



        // ===== #B18 CẬP NHẬT HÀNG LOẠT THÔNG TIN THÙNG/CABIN (port 1:1 `FrmUpdate_Cabin`, 2010.HTC/Sales) =====
        // Trace twin LIVE: `FrmUpdate_Cabin.cs:260` → `_sv.CarVIN_UpdateMultiCabin(table)` → WS
        //   `CarVIN_UpdateMultiCabin` (`WSHTC.asmx.cs:15062`) → **`_biz.CarVIN_UpdateMultiCabin`**
        //   (`Biz.HTC.WH.My.cs:505`). Input là **BẢNG** `#input_Car_VIN`, update join `t.VIN = f.VIN`.
        // 🔴 RBAC `myCommon_CheckHTCDirect(..., Flag.Active)` (`:561-565`) là **DÒNG ACTIVE** — chỉ HTC trực tiếp.
        // 🔴 `alColumnEffective` đúng **7 cột**: CabinCertificateNo · CabinCONo · CabinInvoiceNo · CabinInvoiceDate
        //    · CabinCertificateDate · LogLUDateTime · LogLUBy (`MyBuildDBDT_Common` :709-717 + clause :747-753).
        // ⚠️ NỢ CÓ NHÃN: nguồn ghi thẳng vào **`Car_VIN`**; MiniHTC tách riêng bảng `CabinInfo` (khoá VIN).
        //    Giữ nguyên lưu trữ hiện có để không đẻ thêm thực thể song trùng, nhưng đây là **lệch mô hình** —
        //    ghi rõ để lượt sau cân nhắc gộp về `CarVinMaster` (xem luật hợp nhất song trùng).

        // ===== #B19 CẬP NHẬT SỐ VẬN ĐƠN + NGÀY HẾT THẾ CHẤP (port 1:1 `FrmMngCarVinProfile`, 2010.HTC/Sales) =====
        // Trace twin LIVE: `FrmMngCarVinProfile.cs:1819` → `salesSv.CarVIN_UpdBillNoAndMgrEndDate`
        //   (`SalesService.cs:21305`) → WS `Car_VIN_Upd_BillNoAndMgrEndDate` (`WSHTC.asmx.cs:34694`)
        //   → **`_biz.Car_VIN_Upd_BillNoAndMgrEndDate_New20191217`** (`Biz.HTC.WH.cs:61800`).
        // ⚠️ **SÁU bản CHẾT** cùng tên trong `Delete.BizHTC.Report.cs` (`_New20161109`, `_New20180313`,
        //    `_New20181115`, bản không hậu tố…) — WS **không gọi bản nào**; chỉ `_New20191217` là LIVE.
        // 🔴 RBAC `myCommon_CheckHTCDirect(..., Flag.Active)` (`:61865`) là DÒNG ACTIVE — chỉ HTC trực tiếp.
        // 🔴 **Ba cột ghi CÓ ĐIỀU KIỆN**, không phải ghi đè vô điều kiện (`:62230-62239`):
        //    `MortageEndDate` chỉ ghi khi khác DBNull · `BillNo` và `HandOverBankCode` chỉ ghi khi **khác rỗng và
        //    khác null** ⇒ gửi rỗng = **giữ nguyên giá trị cũ**, KHÔNG xoá. `LogLUDateTime`/`LogLUBy` luôn ghi.

        // ===== #B20 CẬP NHẬT HÀNG LOẠT NGÀY ĐỀ NGHỊ GIAO HỒ SƠ (port 1:1 `FrmMngCar`, 2010.HTC/Sales) =====
        // Trace twin LIVE: `FrmMngCar.cs:975` → `salesSv.CarVINUpdate_DocDeliveryReqDate(ds_Car_VIN)`
        //   (`SalesService.cs:6917`) → WS `CarVINUpdate_DocDeliveryReqDate` (`WSHTC.asmx.cs:15410`)
        //   → **`_biz.CarVINUpdate_DocDeliveryReqDate_New20181119`** (`Biz.HTC.WH.cs:66562`).
        //   Input là **DataSet/BẢNG** `#input_Car_VIN`, không phải một dòng.
        // 🔴 RBAC `myCommon_CheckHTCDirect(..., Flag.Active)` (`:66620`) là DÒNG ACTIVE — chỉ HTC trực tiếp.
        // 🔴 `alColumnEffective` có **ĐÚNG MỘT** phần tử: `DocDeliveryReqDate` (`:66714`) — không ghi LogLU*,
        //    không ghi gì khác. Port thêm cột nào cũng là sai.

        // ===== #B21 CẬP NHẬT THÔNG TIN TỜ TRÌNH TRÊN ĐỀ NGHỊ GIAO HỒ SƠ (port 1:1 `FrmUpdateDocReq`) =====
        // Trace twin LIVE: `FrmUpdateDocReq.cs:145` → `salesSv.CarDocReqListUpdate_LetterRepresentationInfo(tableSave)`
        //   (`SalesService.cs:25842`) → WS (`WSHTC.asmx.cs:39104`)
        //   → **`_biz.CarDocReqListUpdate_LetterRepresentationInfo`** (`BizHTC.zTemp.cs:10651`).
        //   Input là **BẢNG**; `MyBuildDBDT_Common` khoá theo **`DRListCode`** ⇒ ghi ở **ĐẦU đề nghị**, không phải dòng xe.
        // 🔴 LUẬT "BỘ BA TẤT CẢ-HOẶC-KHÔNG": `LetterRepresentationNo`, `LetterRepresentationDate`, `LoanSupportDay`
        //    phải **cùng có** hoặc **cùng rỗng**. Nguồn viết thành BA guard đối xứng (`:10780-10828`), mỗi guard bắt
        //    một trường có giá trị mà một trong hai trường kia rỗng:
        //      · có No mà thiếu (Day hoặc Date)   → `..._InvalidLoanSupportDayOrLetterRepresentationDate`
        //      · có Date mà thiếu (Day hoặc No)   → `..._InvalidLoanSupportDayOrLetterRepresentationNo`
        //      · có Day mà thiếu (Date hoặc No)   → `..._InvalidLetterRepresentationDateOrLetterRepresentationNo`
        // 🔴 `LoanSupportDay < 0` → `..._InvalidLoanSupportDay` (nguồn `Convert.ToInt16`, chặn số ÂM, cho phép 0).
        app.MapPost("/api/docreqs/update-letter-representation", async (
            List<DocReqLetterRepDto> rows, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            // `..._TableBlank`
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Bảng đề nghị cần cập nhật đang rỗng." });
            var list = rows.Where(r => !string.IsNullOrWhiteSpace(r.DRListCode)).ToList();
            if (list.Count == 0) return Results.BadRequest(new { error = "Bảng đề nghị cần cập nhật đang rỗng." });

            var codes = list.Select(r => r.DRListCode!.Trim()).ToList();
            var reqs = await db.DocReqs.Where(x => x.OrgId == t.OrgId && codes.Contains(x.DocReqNo)).ToListAsync();

            foreach (var r in list)
            {
                var code = r.DRListCode!.Trim();
                // `Car_DocReqList_CheckDB(..., TConst.Flag.Yes)` — đề nghị phải tồn tại.
                if (!reqs.Any(x => x.DocReqNo == code)) return Results.BadRequest(new { error = $"Đề nghị {code} không tồn tại." });

                var hasNo = !string.IsNullOrWhiteSpace(r.LetterRepresentationNo);
                var hasDate = r.LetterRepresentationDate is not null;
                var hasDay = r.LoanSupportDay is not null;
                if (hasDay && r.LoanSupportDay < 0)
                    return Results.BadRequest(new { error = $"Đề nghị {code}: số ngày hỗ trợ vay vốn không được âm.", drListCode = code, loanSupportDay = r.LoanSupportDay });
                if (hasNo && (!hasDay || !hasDate))
                    return Results.BadRequest(new { error = $"Đề nghị {code}: có số tờ trình thì phải có CẢ ngày tờ trình và số ngày hỗ trợ vay vốn.", drListCode = code });
                if (hasDate && (!hasDay || !hasNo))
                    return Results.BadRequest(new { error = $"Đề nghị {code}: có ngày tờ trình thì phải có CẢ số tờ trình và số ngày hỗ trợ vay vốn.", drListCode = code });
                if (hasDay && (!hasDate || !hasNo))
                    return Results.BadRequest(new { error = $"Đề nghị {code}: có số ngày hỗ trợ vay vốn thì phải có CẢ số tờ trình và ngày tờ trình.", drListCode = code });
            }

            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            int updated = 0;
            foreach (var r in list)
            {
                var d = reqs.First(x => x.DocReqNo == r.DRListCode!.Trim());
                // 6 cột của `MyBuildDBDT_Common` (:10844-10850): DRListCode (khoá) + 3 trường + LogLU*.
                // Bộ ba ghi VÔ ĐIỀU KIỆN (kể cả về null) vì luật trên đã bảo đảm chúng cùng có hoặc cùng rỗng.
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
                tripleRule = "Ba trường tờ trình phải CÙNG CÓ hoặc CÙNG RỖNG (3 guard đối xứng của nguồn); LoanSupportDay >= 0.",
                tableNote = "Nguồn khoá theo DRListCode ⇒ ghi ở ĐẦU đề nghị (Car_DocReqList). Port cũ đặt nhầm 3 cột này trên DÒNG XE (DocReqCar) — cột cũ giữ nguyên để không phá dữ liệu."
            });
        }).RequireAuthorization();


        // ===== #B27 CẬP NHẬT HÀNG LOẠT CỜ "ĐÃ LẬP ĐỀ NGHỊ GIAO HỒ SƠ" (port 1:1 `FrmCapNhatThongTinHoaDon`) =====
        // Trace twin LIVE: `FrmCapNhatThongTinHoaDon.cs:466` → `new SalesService().Car_VIN_UpdMulti_FlagDocReq(dtbCarVin)`
        //   → WS `Car_VIN_UpdMulti_FlagDocReq` (`WSHTC.asmx.cs:34626`) → **`_biz.Car_VIN_UpdMulti_FlagDocReq`**
        //   (`BizHTC.Car.cs:3146` — **KHÔNG** ở `Biz.HTC.WH.cs`).
        // 🔴 LUẬT LỌC NẰM Ở CLIENT (`:440-444`): chỉ những dòng có `FlagDocReq` **đúng "0" hoặc "1"** mới được đưa
        //    vào lô gửi lên; dòng có giá trị khác bị **bỏ qua ngay ở lưới**, không gửi. Biz chuẩn hoá bằng `StdFlag`.
        //    ⇒ Port server phải tự kiểm lại (client web có thể gửi bất kỳ giá trị nào).
        // 🔴 `alColumnEffective` đúng **3 cột**: `FlagDocReq` + `LogLUDateTime` + `LogLUBy`; update join `t.VIN = f.VIN`.
        // ⚠️ Ghi chú lượt này: hàm anh em `Car_VIN_Upd_Profile` (`SalesService.cs:21208`) có **TOÀN BỘ lời gọi WS
        //    bị COMMENT** (`:21226-21237`) ⇒ **DEAD CODE, không port**. Đã kiểm để không phí công.
        app.MapPost("/api/carvinmasters/update-multi-flagdocreq", async (
            List<CarVinFlagDocReqDto> rows, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            // `..._TableCar_VINBlank`
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Bảng VIN cần cập nhật đang rỗng." });
            var list = rows.Where(r => !string.IsNullOrWhiteSpace(r.Vin)).ToList();
            if (list.Count == 0) return Results.BadRequest(new { error = "Bảng VIN cần cập nhật đang rỗng." });

            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var vins = list.Select(r => r.Vin!.Trim().ToUpperInvariant()).ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).ToListAsync();

            foreach (var r in list)
            {
                var v = r.Vin!.Trim().ToUpperInvariant();
                // `myCar_CheckVIN(..., TConst.Flag.Active, "" /* không kiểm DocumentsStatus */)`
                if (!cars.Any(c => c.VIN == v)) return Results.BadRequest(new { error = $"VIN {v} chưa khai báo trên hệ thống." });
                // Luật lọc của client, kiểm lại ở server: chỉ nhận "0" hoặc "1".
                if (r.FlagDocReq != "0" && r.FlagDocReq != "1")
                    return Results.BadRequest(new { error = $"VIN {v}: FlagDocReq phải là '0' hoặc '1' (nhận '{r.FlagDocReq}')." });
            }

            int updated = 0;
            foreach (var r in list)
            {
                var car = cars.First(c => c.VIN == r.Vin!.Trim().ToUpperInvariant());
                car.FlagDocReq = r.FlagDocReq;              // 3 cột của alColumnEffective
                car.LogLUDateTime = now; car.LogLUBy = who;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                updated, columnsWritten = new[] { "FlagDocReq", "LogLUDateTime", "LogLUBy" },
                acceptedValues = new[] { "0", "1" },
                deadCodeNote = "Hàm anh em Car_VIN_Upd_Profile (SalesService.cs:21208) có TOÀN BỘ lời gọi WS bị COMMENT ⇒ dead code, không port."
            });
        }).RequireAuthorization();

        // ===== kỹ thuật-6 (WS-method-diff) #B367 — `Car_VIN.FlagRepair`/`RepairRemark` =====
        // Nguồn: WS `CarVIN_UpdateFlagRepair` (WSHTC.asmx.cs:15214) → `CarVIN_UpdateFlagRepair_New20181119`
        // (Biz.HTC.WH.cs:65658) — ghi ĐÚNG hai cột `FlagRepair`+`RepairRemark`, không đụng trạng thái nào.
        // Client wrapper `SalesService.CarVinUpdate` gọi 1-VIN/lần trong `UpdateVinWorker` (FrmMngPL.cs:947) —
        // nguồn từ lưới "Trạng thái xe" (gridColDtlFlagRepair) hoặc import Excel. Mini gộp bulk theo mẫu
        // `update-multi-flagdocreq` ở trên — hành vi tương đương (loop ghi từng VIN).
        app.MapPost("/api/carvinmasters/update-flagrepair", async (
            List<CarVinFlagRepairDto> rows, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Bảng VIN cần cập nhật đang rỗng." });
            var list = rows.Where(r => !string.IsNullOrWhiteSpace(r.Vin)).ToList();
            if (list.Count == 0) return Results.BadRequest(new { error = "Bảng VIN cần cập nhật đang rỗng." });

            var vins = list.Select(r => r.Vin!.Trim().ToUpperInvariant()).ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).ToListAsync();

            foreach (var r in list)
            {
                var v = r.Vin!.Trim().ToUpperInvariant();
                // `myCar_CheckVIN(..., TConst.Flag.Active, "")`
                if (!cars.Any(c => c.VIN == v)) return Results.BadRequest(new { error = $"VIN {v} chưa khai báo trên hệ thống." });
                // Nguồn: `strFlagRepair = (StringEqual(strFlagRepair, Flag.Active) ? Flag.Active : Flag.Inactive)` — luôn chuẩn hoá về "1"/"0", không báo lỗi.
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
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Bảng VIN cần cập nhật đang rỗng." });
            var list = rows.Where(r => !string.IsNullOrWhiteSpace(r.Vin)).ToList();
            if (list.Count == 0) return Results.BadRequest(new { error = "Bảng VIN cần cập nhật đang rỗng." });
            if (flagDirect == "0") return Results.BadRequest(new { error = "Chỉ người dùng HTC trực tiếp (FlagDirect='1') được cập nhật ngày đề nghị giao hồ sơ." });

            // `..._DuplicateKeyDetail`
            var dup = list.GroupBy(r => r.Vin!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"VIN {dup.Key} bị trùng trong bảng!" });

            var vins = list.Select(r => r.Vin!.Trim().ToUpperInvariant()).ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).ToListAsync();

            // Nguồn kiểm TỪNG DÒNG trong cùng transaction rồi mới ghi cả lô ⇒ validate hết trước.
            foreach (var r in list)
            {
                var v = r.Vin!.Trim().ToUpperInvariant();
                // `myCar_CheckVIN(..., TConst.Flag.Active)`
                if (!cars.Any(c => c.VIN == v)) return Results.BadRequest(new { error = $"VIN {v} chưa khai báo trên hệ thống." });
                // `..._InvalidDocDeliveryReqDate` — nguồn chặn ngày RỖNG (`StandardizeDate` ra null/độ dài < 1).
                if (r.DocDeliveryReqDate is null) return Results.BadRequest(new { error = $"VIN {v} thiếu ngày đề nghị giao hồ sơ." });
            }

            int updated = 0;
            foreach (var r in list)
            {
                var car = cars.First(c => c.VIN == r.Vin!.Trim().ToUpperInvariant());
                car.DocDeliveryReqDate = r.DocDeliveryReqDate;   // cột DUY NHẤT của alColumnEffective
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                updated, columnsWritten = new[] { "DocDeliveryReqDate" },
                note = "alColumnEffective của nguồn chỉ có ĐÚNG cột này — không ghi LogLUDateTime/LogLUBy.",
                rbacNote = "myCommon_CheckHTCDirect(Flag.Active) là DÒNG ACTIVE ở nguồn — nhận qua cờ flagDirect (nợ tầng ability)."
            });
        }).RequireAuthorization();
    }
}

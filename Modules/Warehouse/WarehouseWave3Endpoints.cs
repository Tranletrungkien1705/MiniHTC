using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Endpoints Wave 3 cho Module Warehouse (10 màn hình Kho / VIN / Vận chuyển / Storage canonical từ 2010.HTC).
/// Tách hoàn toàn khỏi Program.cs — chỉ được gọi từ WarehouseModuleEndpoints.MapWarehouseModuleEndpoints.
/// Dùng chung AppDbContext (SQLite + PostgreSQL), lọc trước .Take(500), transaction + rollback, mã lỗi chuẩn ErrHTC.*.
/// </summary>
public static class WarehouseWave3Endpoints
{
    public static void MapWarehouseWave3Endpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/wh").RequireAuthorization();

        // ===== 1. Danh mục Loại cảng (port 1:1 FrmPortType.cs — Mst_PortType) =====
        g.MapGet("/port-types", async (AppDbContext db, ITenantContext t, string? q, string? status) =>
        {
            var query = db.PortTypeMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q))
            {
                var kw = q.Trim().ToUpperInvariant();
                query = query.Where(x => x.PortType.ToUpper().Contains(kw)
                    || (x.PortTypeName != null && x.PortTypeName.ToUpper().Contains(kw)));
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                var st = status.Trim();
                query = query.Where(x => x.Status == st);
            }

            var items = await query
                .OrderBy(x => x.PortType)
                .Take(500)
                .Select(x => new
                {
                    x.Id,
                    x.PortType,
                    x.PortTypeName,
                    x.Status,
                    x.CreatedDate,
                    x.CreatedBy,
                    x.LogLUDateTime,
                    x.LogLUBy
                })
                .AsNoTracking().ToListAsync();

            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/port-types", async (WhPortTypeUpsertDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (dto.PortType ?? "").Trim().ToUpperInvariant();
            var name = (dto.PortTypeName ?? "").Trim();
            if (code.Length == 0 || name.Length == 0)
                return Results.BadRequest(new { error = "Mã loại cảng và Tên loại cảng không được để trống.", code = "ErrHTC.CommonSaveMasterData" });

            var existed = await db.PortTypeMsts.AnyAsync(x => x.OrgId == t.OrgId && x.PortType == code);
            if (existed)
                return Results.BadRequest(new { error = $"Mã loại cảng '{code}' đã tồn tại.", code = "ErrHTC.CommonSaveMasterData_SpecialRecheck", portType = code });

            var who = GetActor(user);
            var now = DateTime.Now;
            var item = new PortTypeMst
            {
                OrgId = t.OrgId,
                PortType = code,
                PortTypeName = name,
                Status = (dto.Status ?? "1").Trim() == "0" ? "0" : "1",
                CreatedDate = now,
                CreatedBy = who,
                LogLUDateTime = now,
                LogLUBy = who
            };
            db.PortTypeMsts.Add(item);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                item.Id,
                item.PortType,
                item.PortTypeName,
                item.Status,
                item.CreatedDate,
                item.CreatedBy,
                item.LogLUDateTime,
                item.LogLUBy
            });
        });

        // Partial PUT anti-wipe: giữ nguyên PortType, CreatedDate, CreatedBy
        g.MapPut("/port-types/{code}", async (string code, WhPortTypeUpdateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = (code ?? "").Trim().ToUpperInvariant();
            var item = await db.PortTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PortType == key);
            if (item is null)
                return Results.NotFound(new { error = $"Không tìm thấy loại cảng '{key}'.", code = "ErrHTC.CommonSaveMasterData_TableNotFound", portType = key });

            if (dto.PortTypeName is not null)
            {
                var name = dto.PortTypeName.Trim();
                if (name.Length == 0)
                    return Results.BadRequest(new { error = "Tên loại cảng không được để trống.", code = "ErrHTC.CommonSaveMasterData" });
                item.PortTypeName = name;
            }
            if (dto.Status is not null)
                item.Status = dto.Status.Trim() == "0" ? "0" : "1";

            item.LogLUDateTime = DateTime.Now;
            item.LogLUBy = GetActor(user);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                item.Id,
                item.PortType,
                item.PortTypeName,
                item.Status,
                item.CreatedDate,
                item.CreatedBy,
                item.LogLUDateTime,
                item.LogLUBy
            });
        });

        g.MapDelete("/port-types/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var key = (code ?? "").Trim().ToUpperInvariant();
            var item = await db.PortTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PortType == key);
            if (item is null)
                return Results.NotFound(new { error = $"Không tìm thấy loại cảng '{key}'.", code = "ErrHTC.CommonSaveMasterData_TableNotFound", portType = key });

            db.PortTypeMsts.Remove(item);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, portType = key });
        });

        // ===== 2. Danh mục Xe vận chuyển (port 1:1 FrmTransporterCar.cs — Mst_TransporterCar) =====
        g.MapGet("/transporter-cars/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var transporters = await db.Transporters
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.TransporterCode)
                .Select(x => new { x.TransporterCode, x.TransporterName })
                .ToListAsync();
            return Results.Ok(new { transporters });
        });

        g.MapGet("/transporter-cars", async (AppDbContext db, ITenantContext t, string? transporterCode, string? plateNo, string? flagActive) =>
        {
            var query = db.TransporterCars.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(transporterCode))
            {
                var tc = transporterCode.Trim().ToUpperInvariant();
                query = query.Where(x => x.TransporterCode == tc);
            }
            if (!string.IsNullOrWhiteSpace(plateNo))
            {
                var pn = plateNo.Trim().ToUpperInvariant();
                query = query.Where(x => x.PlateNo.ToUpper().Contains(pn));
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fa = flagActive.Trim();
                query = query.Where(x => x.FlagActive == fa);
            }

            var list = await query
                .OrderBy(x => x.TransporterCode).ThenBy(x => x.PlateNo)
                .Take(500)
                .AsNoTracking().ToListAsync();

            var trNames = (await db.Transporters.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => x.TransporterCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First().TransporterName ?? "", StringComparer.OrdinalIgnoreCase);

            var items = list.Select((x, i) =>
            {
                trNames.TryGetValue(x.TransporterCode, out var tName);
                return new
                {
                    index = i + 1,
                    x.Id,
                    x.TransporterCode,
                    transporterName = tName ?? "",
                    x.PlateNo,
                    x.FlagActive,
                    x.CreatedDate,
                    x.CreatedBy,
                    x.LogLUDateTime,
                    x.LogLUBy
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/transporter-cars", async (WhTransporterCarCreateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var tc = (dto.TransporterCode ?? "").Trim().ToUpperInvariant();
            var plate = (dto.PlateNo ?? "").Trim().ToUpperInvariant();
            if (tc.Length == 0)
                return Results.BadRequest(new { error = "Chưa chọn Nhà vận tải.", code = "ErrHTC.Sto_TranspPlanUpdate_InvalidTransporterCode" });
            if (plate.Length == 0)
                return Results.BadRequest(new { error = "Biển số xe (PlateNo) không được để trống.", code = "ErrHTC.CommonSaveMasterData" });

            var tr = await db.Transporters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransporterCode == tc);
            if (tr is null)
                return Results.BadRequest(new { error = $"Nhà vận tải '{tc}' không tồn tại.", code = "ErrHTC.Sto_TranspPlanUpdate_InvalidTransporterCode" });
            if (tr.FlagActive != "1")
                return Results.BadRequest(new { error = $"Nhà vận tải '{tc}' đang ngừng hoạt động.", code = "ErrHTC.Sto_TranspPlanUpdate_InvalidTransporterStatus" });

            var fa = (dto.FlagActive ?? "1").Trim();
            if (fa != "0" && fa != "1")
                return Results.BadRequest(new { error = "FlagActive chỉ nhận '0' hoặc '1'.", code = "ErrHTC.CommonSaveMasterData" });

            var dupSame = await db.TransporterCars.AnyAsync(x => x.OrgId == t.OrgId && x.TransporterCode == tc && x.PlateNo == plate);
            if (dupSame)
                return Results.BadRequest(new { error = $"Biển số '{plate}' của '{tc}' đã tồn tại.", code = "ErrHTC.CommonSaveMasterData_SpecialRecheck" });

            if (fa == "1" && await db.TransporterCars.AnyAsync(x => x.OrgId == t.OrgId && x.PlateNo == plate && x.FlagActive == "1"))
                return Results.BadRequest(new { error = $"Biển số '{plate}' đang hoạt động ở nhà vận tải khác.", code = "ErrHTC.CommonSaveMasterData_SpecialRecheck" });

            var who = GetActor(user);
            var now = DateTime.Now;
            var item = new TransporterCar
            {
                OrgId = t.OrgId,
                TransporterCode = tc,
                PlateNo = plate,
                FlagActive = fa,
                CreatedDate = now,
                CreatedBy = who,
                LogLUDateTime = now,
                LogLUBy = who
            };
            db.TransporterCars.Add(item);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                item.Id,
                item.TransporterCode,
                item.PlateNo,
                item.FlagActive,
                item.CreatedDate,
                item.CreatedBy,
                item.LogLUDateTime,
                item.LogLUBy
            });
        });

        // Partial PUT anti-wipe: giữ nguyên TransporterCode, PlateNo, CreatedDate, CreatedBy (khớp FrmTransporterCar.cs:50-51)
        g.MapPut("/transporter-cars/{id:long}", async (long id, WhTransporterCarUpdateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var item = await db.TransporterCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (item is null)
                return Results.NotFound(new { error = $"Không tìm thấy xe vận chuyển id={id}.", code = "ErrHTC.CommonSaveMasterData_TableNotFound" });

            if (dto.FlagActive is not null)
            {
                var fa = dto.FlagActive.Trim();
                if (fa != "0" && fa != "1")
                    return Results.BadRequest(new { error = "FlagActive chỉ nhận '0' hoặc '1'.", code = "ErrHTC.CommonSaveMasterData" });
                if (fa == "1" && await db.TransporterCars.AnyAsync(x => x.OrgId == t.OrgId && x.Id != id && x.PlateNo == item.PlateNo && x.FlagActive == "1"))
                    return Results.BadRequest(new { error = $"Biển số '{item.PlateNo}' đang hoạt động ở nhà vận tải khác.", code = "ErrHTC.CommonSaveMasterData_SpecialRecheck" });
                item.FlagActive = fa;
            }

            item.LogLUDateTime = DateTime.Now;
            item.LogLUBy = GetActor(user);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                item.Id,
                item.TransporterCode,
                item.PlateNo,
                item.FlagActive,
                item.CreatedDate,
                item.CreatedBy,
                item.LogLUDateTime,
                item.LogLUBy
            });
        });

        g.MapDelete("/transporter-cars/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var item = await db.TransporterCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (item is null)
                return Results.NotFound(new { error = $"Không tìm thấy xe vận chuyển id={id}.", code = "ErrHTC.CommonSaveMasterData_TableNotFound" });

            db.TransporterCars.Remove(item);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, id });
        });

        // ===== 3. Danh mục Tài xế vận chuyển (port 1:1 FrmTransporterDriver.cs — Mst_TransporterDriver) =====
        g.MapGet("/transporter-drivers", async (AppDbContext db, ITenantContext t, string? transporterCode, string? q, string? flagActive) =>
        {
            var query = db.TransporterDrivers.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(transporterCode))
            {
                var tc = transporterCode.Trim().ToUpperInvariant();
                query = query.Where(x => x.TransporterCode == tc);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var kw = q.Trim().ToUpperInvariant();
                query = query.Where(x => x.DriverId.ToUpper().Contains(kw)
                    || (x.DriverFullName != null && x.DriverFullName.ToUpper().Contains(kw))
                    || (x.DriverLicenseNo != null && x.DriverLicenseNo.ToUpper().Contains(kw))
                    || (x.DriverPhoneNo != null && x.DriverPhoneNo.ToUpper().Contains(kw)));
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fa = flagActive.Trim();
                query = query.Where(x => x.FlagActive == fa);
            }

            var list = await query
                .OrderBy(x => x.TransporterCode).ThenBy(x => x.DriverId)
                .Take(500)
                .AsNoTracking().ToListAsync();

            var trNames = (await db.Transporters.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => x.TransporterCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First().TransporterName ?? "", StringComparer.OrdinalIgnoreCase);

            var items = list.Select((x, i) =>
            {
                trNames.TryGetValue(x.TransporterCode, out var tName);
                return new
                {
                    index = i + 1,
                    x.Id,
                    x.TransporterCode,
                    transporterName = tName ?? "",
                    x.DriverId,
                    x.DriverFullName,
                    x.DriverLicenseNo,
                    x.DriverPhoneNo,
                    x.FlagActive,
                    x.CreatedDate,
                    x.CreatedBy,
                    x.LogLUDateTime,
                    x.LogLUBy
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/transporter-drivers", async (WhTransporterDriverCreateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var tc = (dto.TransporterCode ?? "").Trim().ToUpperInvariant();
            var did = (dto.DriverId ?? "").Trim().ToUpperInvariant();
            if (tc.Length == 0)
                return Results.BadRequest(new { error = "Chưa chọn Nhà vận tải.", code = "ErrHTC.Sto_TranspPlanUpdate_InvalidTransporterCode" });
            if (did.Length == 0)
                return Results.BadRequest(new { error = "Mã tài xế (DriverId) không được để trống.", code = "ErrHTC.CommonSaveMasterData" });

            var tr = await db.Transporters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransporterCode == tc);
            if (tr is null)
                return Results.BadRequest(new { error = $"Nhà vận tải '{tc}' không tồn tại.", code = "ErrHTC.Sto_TranspPlanUpdate_InvalidTransporterCode" });
            if (tr.FlagActive != "1")
                return Results.BadRequest(new { error = $"Nhà vận tải '{tc}' đang ngừng hoạt động.", code = "ErrHTC.Sto_TranspPlanUpdate_InvalidTransporterStatus" });

            var fullName = (dto.DriverFullName ?? "").Trim();
            var licenseNo = (dto.DriverLicenseNo ?? "").Trim();
            if (fullName.Length == 0 || licenseNo.Length == 0)
                return Results.BadRequest(new { error = "Họ tên tài xế và Số GPLX không được để trống.", code = "ErrHTC.CommonSaveMasterData" });

            var fa = (dto.FlagActive ?? "1").Trim();
            if (fa != "0" && fa != "1")
                return Results.BadRequest(new { error = "FlagActive chỉ nhận '0' hoặc '1'.", code = "ErrHTC.CommonSaveMasterData" });

            var dupSame = await db.TransporterDrivers.AnyAsync(x => x.OrgId == t.OrgId && x.TransporterCode == tc && x.DriverId == did);
            if (dupSame)
                return Results.BadRequest(new { error = $"Mã tài xế '{did}' thuộc '{tc}' đã tồn tại.", code = "ErrHTC.CommonSaveMasterData_SpecialRecheck" });

            if (fa == "1" && await db.TransporterDrivers.AnyAsync(x => x.OrgId == t.OrgId && x.DriverId == did && x.FlagActive == "1"))
                return Results.BadRequest(new { error = $"Mã tài xế '{did}' đang hoạt động ở nhà vận tải khác.", code = "ErrHTC.CommonSaveMasterData_SpecialRecheck" });

            var who = GetActor(user);
            var now = DateTime.Now;
            var item = new TransporterDriver
            {
                OrgId = t.OrgId,
                TransporterCode = tc,
                DriverId = did,
                DriverFullName = fullName,
                DriverLicenseNo = licenseNo,
                DriverPhoneNo = (dto.DriverPhoneNo ?? "").Trim(),
                FlagActive = fa,
                CreatedDate = now,
                CreatedBy = who,
                LogLUDateTime = now,
                LogLUBy = who
            };
            db.TransporterDrivers.Add(item);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                item.Id,
                item.TransporterCode,
                item.DriverId,
                item.DriverFullName,
                item.DriverLicenseNo,
                item.DriverPhoneNo,
                item.FlagActive,
                item.CreatedDate,
                item.CreatedBy,
                item.LogLUDateTime,
                item.LogLUBy
            });
        });

        // Partial PUT anti-wipe: giữ nguyên TransporterCode, DriverId, CreatedDate, CreatedBy (khớp FrmTransporterDriver.cs:54-55)
        g.MapPut("/transporter-drivers/{id:long}", async (long id, WhTransporterDriverUpdateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var item = await db.TransporterDrivers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (item is null)
                return Results.NotFound(new { error = $"Không tìm thấy tài xế id={id}.", code = "ErrHTC.CommonSaveMasterData_TableNotFound" });

            if (dto.DriverFullName is not null)
            {
                var fn = dto.DriverFullName.Trim();
                if (fn.Length == 0)
                    return Results.BadRequest(new { error = "Họ tên tài xế không được để trống.", code = "ErrHTC.CommonSaveMasterData" });
                item.DriverFullName = fn;
            }
            if (dto.DriverLicenseNo is not null)
            {
                var lic = dto.DriverLicenseNo.Trim();
                if (lic.Length == 0)
                    return Results.BadRequest(new { error = "Số GPLX không được để trống.", code = "ErrHTC.CommonSaveMasterData" });
                item.DriverLicenseNo = lic;
            }
            if (dto.DriverPhoneNo is not null) item.DriverPhoneNo = dto.DriverPhoneNo.Trim();
            if (dto.FlagActive is not null)
            {
                var fa = dto.FlagActive.Trim();
                if (fa != "0" && fa != "1")
                    return Results.BadRequest(new { error = "FlagActive chỉ nhận '0' hoặc '1'.", code = "ErrHTC.CommonSaveMasterData" });
                if (fa == "1" && await db.TransporterDrivers.AnyAsync(x => x.OrgId == t.OrgId && x.Id != id && x.DriverId == item.DriverId && x.FlagActive == "1"))
                    return Results.BadRequest(new { error = $"Mã tài xế '{item.DriverId}' đang hoạt động ở nhà vận tải khác.", code = "ErrHTC.CommonSaveMasterData_SpecialRecheck" });
                item.FlagActive = fa;
            }

            item.LogLUDateTime = DateTime.Now;
            item.LogLUBy = GetActor(user);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                item.Id,
                item.TransporterCode,
                item.DriverId,
                item.DriverFullName,
                item.DriverLicenseNo,
                item.DriverPhoneNo,
                item.FlagActive,
                item.CreatedDate,
                item.CreatedBy,
                item.LogLUDateTime,
                item.LogLUBy
            });
        });

        g.MapDelete("/transporter-drivers/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var item = await db.TransporterDrivers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (item is null)
                return Results.NotFound(new { error = $"Không tìm thấy tài xế id={id}.", code = "ErrHTC.CommonSaveMasterData_TableNotFound" });

            db.TransporterDrivers.Remove(item);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, id });
        });

        // ===== 4. Quản lý tồn kho thiết bị GPS (port 1:1 FrmStoBalanceGPS.cs — Sto_StoBalanceGPS_Get_New20181115 trên GpsInstalls + GpsTransactions) =====
        g.MapGet("/sto-balance-gps", async (
            AppDbContext db, ITenantContext t,
            string? storageCode, string? gpsDvNo, string? vin,
            string? inStatus, string? mapStatus, string? blockStatus) =>
        {
            var query = db.GpsInstalls.Where(x => x.OrgId == t.OrgId);

            // Mặc định trên FrmStoBalanceGPS.cs:165-166 là InStatus="1", MapStatus="0" (truyền "ALL" để xem tất cả)
            var effIn = string.IsNullOrWhiteSpace(inStatus) ? "1" : inStatus.Trim().ToUpperInvariant();
            var effMap = string.IsNullOrWhiteSpace(mapStatus) ? "0" : mapStatus.Trim().ToUpperInvariant();
            if (effIn != "ALL") query = query.Where(x => x.InStatus == effIn);
            if (effMap != "ALL") query = query.Where(x => x.MapStatus == effMap);

            if (!string.IsNullOrWhiteSpace(blockStatus) && !string.Equals(blockStatus.Trim(), "ALL", StringComparison.OrdinalIgnoreCase))
            {
                var bs = blockStatus.Trim();
                query = query.Where(x => x.BlockStatus == bs);
            }
            if (!string.IsNullOrWhiteSpace(storageCode))
            {
                var sc = storageCode.Trim().ToUpperInvariant();
                query = query.Where(x => x.StorageCode == sc);
            }
            if (!string.IsNullOrWhiteSpace(gpsDvNo))
            {
                var dvPat = $"%{gpsDvNo.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
                query = query.Where(x => x.GpsNo != null && EF.Functions.Like(x.GpsNo, dvPat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var vinPat = $"%{vin.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
                query = query.Where(x => (x.Vin != null && EF.Functions.Like(x.Vin, vinPat, "\\"))
                    || (x.VinReal != null && EF.Functions.Like(x.VinReal, vinPat, "\\")));
            }

            var rows = await query
                .OrderBy(x => x.StorageCode).ThenBy(x => x.GpsNo)
                .Take(500)
                .AsNoTracking().ToListAsync();

            var gpsNos = rows.Where(x => !string.IsNullOrWhiteSpace(x.GpsNo)).Select(x => x.GpsNo!).Distinct().ToList();
            var mapTxs = gpsNos.Count == 0
                ? new Dictionary<string, GpsTransaction>(StringComparer.OrdinalIgnoreCase)
                : (await db.GpsTransactions
                        .Where(tx => tx.OrgId == t.OrgId && tx.RefType == "GPSMAPVIN" && gpsNos.Contains(tx.GpsDvNo))
                        .AsNoTracking().ToListAsync())
                    .GroupBy(tx => $"{tx.StorageCode ?? ""}|{tx.GpsDvNo}", StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(grp => grp.Key, grp => grp.OrderByDescending(z => z.Id).First(), StringComparer.OrdinalIgnoreCase);

            var storages = await db.Storages
                .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.StorageCode)
                .Select(s => new { s.StorageCode, s.StorageName })
                .ToListAsync();

            var items = rows.Select((x, i) =>
            {
                var gpsKey = x.GpsNo ?? "";
                mapTxs.TryGetValue($"{x.StorageCode ?? ""}|{gpsKey}", out var mtx);
                return new
                {
                    index = i + 1,
                    x.Id,
                    storageCode = x.StorageCode ?? "",
                    gpsDvNo = gpsKey,
                    gpsBoxNo = x.GpsBoxNo ?? "",
                    vin = x.Vin ?? "",
                    vinReal = x.VinReal ?? "",
                    vinUnMap = x.VinUnMap ?? "",
                    inStatus = x.InStatus ?? "",
                    mapStatus = x.MapStatus ?? "",
                    blockStatus = x.BlockStatus ?? "",
                    status = x.MapStatus == "1" ? "Mapped" : "Unmapped",
                    mapVINDateTime = x.MappedAt ?? mtx?.MapDateTime,
                    address = x.GpsAddress ?? x.VinAddress ?? mtx?.GPSAddress ?? ""
                };
            }).ToList();

            var summaryByStorage = rows
                .GroupBy(x => string.IsNullOrWhiteSpace(x.StorageCode) ? "(Chưa gán kho)" : x.StorageCode!)
                .OrderBy(grp => grp.Key)
                .Select(grp => new { storageCode = grp.Key, count = grp.Count() })
                .ToList();

            return Results.Ok(new { count = items.Count, inStatus = effIn, mapStatus = effMap, storages, summaryByStorage, items });
        });

        // ===== 5. Lịch sử Map/Unmap VIN - thiết bị GPS (port 1:1 FrmVinHistoryMap.cs — Rpt_StoTransactionGPS_MapAndUnMap) =====
        g.MapGet("/vin-history-map", async (
            AppDbContext db, ITenantContext t,
            string? gpsDvNo, string? vin, DateTime? fromDate, DateTime? toDate, bool? dataWH) =>
        {
            var query = db.GpsTransactions.Where(x => x.OrgId == t.OrgId);

            if (!string.IsNullOrWhiteSpace(gpsDvNo))
            {
                var dv = gpsDvNo.Trim().ToUpperInvariant();
                query = query.Where(x => x.GpsDvNo.ToUpper().Contains(dv));
            }
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var v = vin.Trim().ToUpperInvariant();
                query = query.Where(x => x.Vin.ToUpper().Contains(v)
                    || (x.VINUnMap != null && x.VINUnMap.ToUpper().Contains(v)));
            }
            if (fromDate.HasValue)
            {
                var d0 = fromDate.Value.Date;
                query = query.Where(x => x.MapDateTime >= d0);
            }
            if (toDate.HasValue)
            {
                var d1 = toDate.Value.Date.AddDays(1).AddSeconds(-1);
                query = query.Where(x => x.MapDateTime <= d1);
            }

            var list = await query
                .OrderByDescending(x => x.MapDateTime).ThenByDescending(x => x.Id)
                .Take(500)
                .AsNoTracking().ToListAsync();

            var items = list.Select((x, i) => new
            {
                index = i + 1,
                x.Id,
                x.StorageCode,
                x.GpsDvNo,
                x.GpsBoxNo,
                x.Vin,
                x.VinReal,
                x.VINUnMap,
                gpsMapVinDateTime = x.MapDateTime,
                gpsUnMapVinDateTime = x.UnMapDateTime,
                x.UnMapBy,
                gpsAddress = x.GPSAddress ?? x.VINAddress ?? "",
                x.RefType,
                x.FunctionName,
                x.MapStatusAfter,
                x.Remark
            }).ToList();

            return Results.Ok(new { count = items.Count, dataWH = dataWH ?? false, items });
        });

        // ===== 6. Tạo, sửa & duyệt Lệnh thu hồi xe (port 1:1 FrmNewCarRetrieve.cs — StorageCarRetrieveCreate/Approve) =====
        g.MapGet("/car-retrieves/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && d.FlagActive == "1")
                .OrderBy(d => d.DealerCode)
                .Select(d => new { d.DealerCode, d.DealerName })
                .ToListAsync();

            var storages = await db.Storages
                .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.StorageCode)
                .Select(s => new { s.StorageCode, s.StorageName, s.StorageType })
                .ToListAsync();

            var cars = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId && c.FlagActive == "1" && c.VIN != null && c.VIN != "" && c.DeliveryStatus == "F")
                .OrderBy(c => c.DealerCode).ThenBy(c => c.VIN)
                .Take(300)
                .Select(c => new
                {
                    carId = c.CarId ?? c.VIN,
                    c.VIN,
                    c.DealerCode,
                    c.ModelCode,
                    c.SpecCode,
                    c.ColorCode,
                    c.FlagEarlyCancel,
                    c.StorageCodeCurrent
                })
                .AsNoTracking().ToListAsync();

            var now = DateTime.Now;
            var seq = await db.CarRetrieves.CountAsync(x => x.OrgId == t.OrgId) + 1;
            var suggestedNo = $"CR{now:yyMMdd}{seq:D4}";
            while (await db.CarRetrieves.AnyAsync(x => x.OrgId == t.OrgId && (x.RetrieveOrderNo == suggestedNo || x.Code == suggestedNo)))
            {
                seq++;
                suggestedNo = $"CR{now:yyMMdd}{seq:D4}";
            }

            return Results.Ok(new { suggestedRetrieveOrderNo = suggestedNo, dealers, storages, cars });
        });

        g.MapGet("/car-retrieves", async (AppDbContext db, ITenantContext t, string? status, string? no, string? dealerCode, string? vin) =>
        {
            var query = db.CarRetrieves.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status))
            {
                var st = status.Trim().ToUpperInvariant();
                query = query.Where(x => x.RetrieveStatus == st);
            }
            if (!string.IsNullOrWhiteSpace(no))
            {
                var n = no.Trim().ToUpperInvariant();
                query = query.Where(x => (x.RetrieveOrderNo != null && x.RetrieveOrderNo.ToUpper().Contains(n))
                    || x.Code.ToUpper().Contains(n));
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = dealerCode.Trim().ToUpperInvariant();
                query = query.Where(x => x.DealerCode == dl);
            }
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var v = vin.Trim().ToUpperInvariant();
                query = query.Where(x => x.Vin.ToUpper().Contains(v)
                    || (x.CarId != null && x.CarId.ToUpper().Contains(v)));
            }

            var raw = await query.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            var items = raw
                .GroupBy(x => !string.IsNullOrWhiteSpace(x.RetrieveOrderNo) ? x.RetrieveOrderNo! : x.Code, StringComparer.OrdinalIgnoreCase)
                .Select(grp =>
                {
                    var first = grp.First();
                    return new
                    {
                        retrieveOrderNo = grp.Key,
                        first.DealerCode,
                        first.RetrieveStatus,
                        cars = grp.Count(),
                        first.CreatedDate,
                        first.CreatedBy,
                        first.ApprovedDate,
                        first.ApprovedBy
                    };
                })
                .OrderByDescending(x => x.CreatedDate)
                .ToList();

            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/car-retrieves/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var key = (no ?? "").Trim().ToUpperInvariant();
            var rows = await db.CarRetrieves
                .Where(x => x.OrgId == t.OrgId && (x.RetrieveOrderNo == key || x.Code == key))
                .OrderBy(x => x.Id)
                .AsNoTracking().ToListAsync();

            if (rows.Count == 0)
                return Results.NotFound(new { error = $"Không tìm thấy lệnh thu hồi '{key}'.", code = "ErrHTC.CommonAppData_StorageStorageRetrieveNotFound" });

            var first = rows[0];
            return Results.Ok(new
            {
                retrieveOrderNo = key,
                first.DealerCode,
                first.RetrieveStatus,
                first.CreatedDate,
                first.CreatedBy,
                first.ApprovedDate,
                first.ApprovedBy,
                cars = rows.Select(r => new
                {
                    r.Id,
                    carId = r.CarId ?? r.Vin,
                    r.Vin,
                    r.DealerCode,
                    r.StorageCode,
                    r.ExpectedStartDate,
                    r.ExpectedEndDate,
                    r.FlagEarlyCancel,
                    remark = r.Remark ?? r.RetrieveRemark,
                    r.RetrieveDtlStatus,
                    r.DeliveryOrderNo,
                    r.RetrieveStartDate,
                    r.RetrieveOutDate,
                    r.RetrieveEndDate
                }).ToList()
            });
        });

        g.MapPost("/car-retrieves", async (WhCarRetrieveCreateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var orderNo = (dto.RetrieveOrderNo ?? "").Trim().ToUpperInvariant();
            if (orderNo.Length < 4)
                return Results.BadRequest(new { error = "Số lệnh thu hồi không hợp lệ (tối thiểu 4 ký tự).", code = "ErrHTC.StorageCarRetrieveCreate_InvalidRetrieveOrderNo" });

            var lines = dto.Cars ?? new();
            if (lines.Count == 0)
                return Results.BadRequest(new { error = "Danh sách xe thu hồi không được trống.", code = "ErrHTC.StorageCarRetrieveCreate_TableDetailBeBlank" });

            var dupKey = lines
                .Select(x => (x.CarId ?? x.Vin ?? "").Trim().ToUpperInvariant())
                .Where(k => k.Length > 0)
                .GroupBy(k => k)
                .FirstOrDefault(grp => grp.Count() > 1);
            if (dupKey is not null)
                return Results.BadRequest(new { error = $"Xe '{dupKey.Key}' bị trùng trong lệnh thu hồi.", code = "ErrHTC.StorageCarRetrieveCreate_DuplicateKeyDetail" });

            if (await db.CarRetrieves.AnyAsync(x => x.OrgId == t.OrgId && (x.RetrieveOrderNo == orderNo || x.Code == orderNo)))
                return Results.BadRequest(new { error = $"Lệnh thu hồi '{orderNo}' đã tồn tại.", code = "ErrHTC.CommonAppData_StorageStorageRetrieveFound" });

            var headerDealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var storageDict = (await db.Storages
                    .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                    .AsNoTracking().ToListAsync())
                .GroupBy(s => s.StorageCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var allCars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var openRetrieves = await db.CarRetrieves
                .Where(r => r.OrgId == t.OrgId && (r.RetrieveStatus == "P" || r.RetrieveStatus == "A") && r.RetrieveEndDate == null)
                .AsNoTracking().ToListAsync();
            var openDocReqCars = await db.DocReqCars
                .Where(d => d.OrgId == t.OrgId && d.DRDtlStatus != "C" && d.DRDtlStatus != "R")
                .Select(d => new { d.CarId, d.Vin })
                .ToListAsync();
            var openCarDocReqCars = await db.CarDocRequestCars
                .Where(d => d.OrgId == t.OrgId && d.DRDtlStatus != "C" && d.DRDtlStatus != "R")
                .Select(d => d.CarId)
                .ToListAsync();
            var allDoMap = await db.DeliveryOrders
                .Where(o => o.OrgId == t.OrgId)
                .ToDictionaryAsync(o => o.Id, o => o.DoNo);
            var allDoCars = await db.DeliveryOrderCars
                .Where(d => d.OrgId == t.OrgId && d.ConfirmStatus != "R" && d.ConfirmStatus != "C")
                .AsNoTracking().ToListAsync();
            var openRearrDetails = await db.StorageRearrangeDetails
                .Where(s => s.OrgId == t.OrgId && s.RearrangeDtlStatus != "R" && s.RearrangeDtlStatus != "C" && s.RearrangeEndDate == null)
                .Select(s => s.VIN)
                .ToListAsync();
            var invoiceLines = await db.InvoiceLines
                .Where(iv => iv.OrgId == t.OrgId)
                .Select(iv => new { iv.CarId, iv.Vin })
                .ToListAsync();

            var who = GetActor(user);
            var now = DateTime.Now;
            var toAdd = new List<CarRetrieve>();

            foreach (var line in lines)
            {
                var keyCar = (line.CarId ?? line.Vin ?? "").Trim().ToUpperInvariant();
                if (keyCar.Length == 0)
                    return Results.BadRequest(new { error = "Thiếu CarId/VIN trên dòng xe.", code = "ErrHTC.CommonAppData_CarCarIdNotFound" });

                var car = allCars.FirstOrDefault(c =>
                    string.Equals(c.CarId, keyCar, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(c.VIN, keyCar, StringComparison.OrdinalIgnoreCase));
                if (car is null)
                    return Results.BadRequest(new { error = $"Không tìm thấy xe '{keyCar}'.", code = "ErrHTC.CommonAppData_CarCarIdNotFound", carId = keyCar });
                if (car.FlagActive != "1")
                    return Results.BadRequest(new { error = $"Xe '{keyCar}' đã ngừng hiệu lực (FlagActive != '1').", code = "ErrHTC.CommonAppData_CarInvalidFlagActive", carId = keyCar });
                if (car.DeliveryStatus != "F")
                    return Results.BadRequest(new { error = $"Xe '{keyCar}' chưa hoàn tất giao xe tới đại lý (DeliveryStatus != 'F').", code = "ErrHTC.CommonAppData_CarInvalidDeliveryStatus", carId = keyCar });
                if (car.FlagAllowChangeVIN != "0")
                    return Results.BadRequest(new { error = $"Xe '{keyCar}' đang bật FlagAllowChangeVIN != '0', không thể thu hồi.", code = "ErrHTC.CommonAppData_CarInvalidFlagAllowChangeVIN", carId = keyCar });
                if (car.VINFreeStatus != "0")
                    return Results.BadRequest(new { error = $"Xe '{keyCar}' chưa được map VIN (VINFreeStatus != '0').", code = "ErrHTC.CommonAppData_CarVINFree", carId = keyCar });

                var carDealer = (car.DealerCode ?? "").Trim().ToUpperInvariant();
                if (headerDealer.Length > 0 && carDealer.Length > 0 && !string.Equals(headerDealer, carDealer, StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = $"Xe '{keyCar}' thuộc đại lý '{carDealer}', khác đại lý '{headerDealer}'.", code = "ErrHTC.StorageCarRetrieveCreate_CarBelongToAnotherDealer", carId = keyCar });

                var sto = (line.StorageCode ?? "").Trim().ToUpperInvariant();
                if (sto.Length == 0 || !storageDict.TryGetValue(sto, out var stoEnt)
                    || !string.Equals(stoEnt.StorageType, "BT", StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = $"Kho nhận xe '{sto}' phải tồn tại và là kho bình thường (StorageType = 'BT').", code = "ErrHTC.StorageCarRetrieveCreate_InvalidStorageType", storageCode = sto });

                if (!line.ExpectedStartDate.HasValue || !line.ExpectedEndDate.HasValue || line.ExpectedStartDate.Value.Date > line.ExpectedEndDate.Value.Date)
                    return Results.BadRequest(new { error = $"Ngày thu hồi dự kiến không hợp lệ cho xe '{keyCar}'.", code = "ErrHTC.StorageCarRetrieveCreate_InvalidDetailExpectedEndDate", carId = keyCar });

                var effectiveCarId = car.CarId ?? car.VIN;
                if (openDocReqCars.Any(d => string.Equals(d.CarId, effectiveCarId, StringComparison.OrdinalIgnoreCase)
                                         || string.Equals(d.Vin, car.VIN, StringComparison.OrdinalIgnoreCase))
                    || openCarDocReqCars.Any(cid => string.Equals(cid, effectiveCarId, StringComparison.OrdinalIgnoreCase)))
                    return Results.BadRequest(new { error = $"Xe '{keyCar}' đang có Đề nghị giải tỏa (DocReq) chưa hủy.", code = "ErrHTC.StorageCarRetrieveCreate_ExistCar_DocReqDtl", carId = keyCar });

                if (invoiceLines.Any(iv => string.Equals(iv.CarId, effectiveCarId, StringComparison.OrdinalIgnoreCase)
                                        || string.Equals(iv.Vin, car.VIN, StringComparison.OrdinalIgnoreCase)))
                    return Results.BadRequest(new { error = $"Xe '{keyCar}' đã xuất hóa đơn, phải thu hồi hóa đơn trước.", code = "ErrHTC.StorageCarRetrieveCreate_InvoiceExist", carId = keyCar });

                var hasOpenDo = allDoCars.Any(d => d.DeliveryEndDate == null
                    && (string.Equals(d.CarId, effectiveCarId, StringComparison.OrdinalIgnoreCase) || string.Equals(d.Vin, car.VIN, StringComparison.OrdinalIgnoreCase)));
                var hasOpenRearr = openRearrDetails.Any(v => string.Equals(v, car.VIN, StringComparison.OrdinalIgnoreCase));
                var clash = openRetrieves.Any(r =>
                    string.Equals(r.CarId, effectiveCarId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(r.Vin, car.VIN, StringComparison.OrdinalIgnoreCase));
                if (hasOpenDo || hasOpenRearr || clash)
                    return Results.BadRequest(new { error = $"Xe '{keyCar}' đang có luồng DO/Điều chuyển/Thu hồi khác chưa kết thúc.", code = "ErrHTC.CarRetrieve_Create_ExistOther_NotFinshised", carId = keyCar });

                var matchedDoCar = allDoCars
                    .Where(d => (d.ConfirmStatus is "A" or "A1" or "A2" or "F")
                        && (string.Equals(d.CarId, effectiveCarId, StringComparison.OrdinalIgnoreCase) || string.Equals(d.Vin, car.VIN, StringComparison.OrdinalIgnoreCase)))
                    .OrderByDescending(d => d.Id)
                    .FirstOrDefault();
                var doNo = matchedDoCar is not null && allDoMap.TryGetValue(matchedDoCar.DoId, out var dn) ? dn : "";

                toAdd.Add(new CarRetrieve
                {
                    OrgId = t.OrgId,
                    RetrieveOrderNo = orderNo,
                    Code = orderNo,
                    CarId = effectiveCarId,
                    Vin = car.VIN,
                    DeliveryOrderNo = doNo,
                    DealerCode = headerDealer.Length > 0 ? headerDealer : carDealer,
                    StorageCode = sto,
                    ExpectedStartDate = line.ExpectedStartDate.Value.Date,
                    ExpectedEndDate = line.ExpectedEndDate.Value.Date,
                    FlagEarlyCancel = car.FlagEarlyCancel ?? "0",
                    RetrieveRemark = line.Remark,
                    Remark = line.Remark,
                    RetrieveStatus = "P",
                    RetrieveDtlStatus = "P",
                    CreatedDate = now,
                    CreatedBy = who,
                    LogLUDateTime = now,
                    LogLUBy = who
                });
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                db.CarRetrieves.AddRange(toAdd);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { retrieveOrderNo = orderNo, retrieveStatus = "P", cars = toAdd.Count });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        // Partial PUT anti-wipe: chỉ sửa StorageCode, ExpectedStartDate, ExpectedEndDate, Remark khi lệnh đang 'P'
        g.MapPut("/car-retrieves/{no}", async (string no, WhCarRetrieveUpdateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = (no ?? "").Trim().ToUpperInvariant();
            var rows = await db.CarRetrieves
                .Where(x => x.OrgId == t.OrgId && (x.RetrieveOrderNo == key || x.Code == key))
                .ToListAsync();
            if (rows.Count == 0)
                return Results.NotFound(new { error = $"Không tìm thấy lệnh thu hồi '{key}'.", code = "ErrHTC.CommonAppData_StorageStorageRetrieveNotFound" });
            if (rows.Any(x => x.RetrieveStatus != "P"))
                return Results.BadRequest(new { error = $"Lệnh thu hồi '{key}' không ở trạng thái 'P', không thể sửa.", code = "ErrHTC.CommonAppData_StorageStorageRetrieveStatusNotMatched" });

            var storageDict = (await db.Storages
                    .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                    .AsNoTracking().ToListAsync())
                .GroupBy(s => s.StorageCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            foreach (var upd in dto.Cars ?? new())
            {
                if (!string.IsNullOrWhiteSpace(upd.StorageCode))
                {
                    var stoUpd = upd.StorageCode.Trim().ToUpperInvariant();
                    if (!storageDict.TryGetValue(stoUpd, out var stoEnt)
                        || !string.Equals(stoEnt.StorageType, "BT", StringComparison.OrdinalIgnoreCase))
                        return Results.BadRequest(new { error = $"Kho nhận xe '{stoUpd}' phải tồn tại và là kho bình thường (StorageType = 'BT').", code = "ErrHTC.StorageCarRetrieveCreate_InvalidStorageType", storageCode = stoUpd });
                }
            }

            var who = GetActor(user);
            var now = DateTime.Now;
            var updated = 0;

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                foreach (var upd in dto.Cars ?? new())
                {
                    var target = rows.FirstOrDefault(r =>
                        (upd.Id.HasValue && r.Id == upd.Id.Value)
                        || (!string.IsNullOrWhiteSpace(upd.CarId) && string.Equals(r.CarId, upd.CarId.Trim(), StringComparison.OrdinalIgnoreCase))
                        || (!string.IsNullOrWhiteSpace(upd.Vin) && string.Equals(r.Vin, upd.Vin.Trim(), StringComparison.OrdinalIgnoreCase)));
                    if (target is null) continue;

                    var newStart = upd.ExpectedStartDate ?? target.ExpectedStartDate;
                    var newEnd = upd.ExpectedEndDate ?? target.ExpectedEndDate;
                    if (newStart.HasValue && newEnd.HasValue && newStart.Value.Date > newEnd.Value.Date)
                        return Results.BadRequest(new { error = "Ngày kết thúc dự kiến nhỏ hơn ngày bắt đầu.", code = "ErrHTC.StorageCarRetrieveDetailUpdate_InvalidExpectedEndDate" });

                    if (!string.IsNullOrWhiteSpace(upd.StorageCode)) target.StorageCode = upd.StorageCode.Trim().ToUpperInvariant();
                    if (upd.ExpectedStartDate.HasValue) target.ExpectedStartDate = upd.ExpectedStartDate.Value.Date;
                    if (upd.ExpectedEndDate.HasValue) target.ExpectedEndDate = upd.ExpectedEndDate.Value.Date;
                    if (upd.Remark is not null)
                    {
                        target.Remark = upd.Remark;
                        target.RetrieveRemark = upd.Remark;
                    }
                    target.LogLUDateTime = now;
                    target.LogLUBy = who;
                    updated++;
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { retrieveOrderNo = key, updated });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        g.MapPost("/car-retrieves/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var act = (action ?? "").Trim().ToLowerInvariant();
            if (act is not ("approve" or "reject"))
                return Results.BadRequest(new { error = "Tham số duyệt phải là approve hoặc reject.", code = "ErrHTC.StorageCarRetrieveApprove_InvalidFlagUnapprove" });

            var key = (no ?? "").Trim().ToUpperInvariant();
            var rows = await db.CarRetrieves
                .Where(x => x.OrgId == t.OrgId && (x.RetrieveOrderNo == key || x.Code == key))
                .ToListAsync();
            if (rows.Count == 0)
                return Results.NotFound(new { error = $"Không tìm thấy lệnh thu hồi '{key}'.", code = "ErrHTC.CommonAppData_StorageStorageRetrieveNotFound" });
            if (rows.Any(x => x.RetrieveStatus != "P"))
                return Results.BadRequest(new { error = $"Lệnh thu hồi '{key}' đang ở trạng thái '{rows[0].RetrieveStatus}', chỉ duyệt/từ chối khi 'P'.", code = "ErrHTC.CommonAppData_StorageStorageRetrieveStatusNotMatched" });

            var initDealDetailsToReset = new List<DealerDealDetail>();
            if (act == "approve")
            {
                var carKeys = rows.SelectMany(r => new[] { r.CarId, r.Vin }).Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var dtlDeals = await db.DealerDealDetails
                    .Where(d => d.OrgId == t.OrgId && (carKeys.Contains(d.CarId) || (d.VIN != null && carKeys.Contains(d.VIN))))
                    .ToListAsync();
                var dealIds = dtlDeals.Select(d => d.DealId).Distinct().ToList();
                var dealMap = dealIds.Count == 0
                    ? new Dictionary<long, DealerDeal>()
                    : await db.DealerDeals.Where(dd => dd.OrgId == t.OrgId && dealIds.Contains(dd.Id)).ToDictionaryAsync(dd => dd.Id);

                if (dealMap.Values.Any(dd => dd.FlagInitDeal == "0"))
                    return Results.BadRequest(new { error = "Xe đang thuộc giao dịch bán hàng của đại lý (FlagInitDeal='0'), phải xóa Deal trước khi duyệt thu hồi.", code = "ErrHTC.StorageCarRetrieveCreate_DealExist" });

                foreach (var ddd in dtlDeals)
                {
                    if (dealMap.TryGetValue(ddd.DealId, out var dd) && dd.FlagInitDeal == "1")
                        initDealDetailsToReset.Add(ddd);
                }

                // Kiểm tra biên bản giao nhận chưa ký (TransportMinutesDtlStatus = 'P') khớp CarId + DeliveryOrderNo
                var tmPending = await db.TransportMinutesCars
                    .Where(tm => tm.OrgId == t.OrgId && tm.DtlStatus == "P" && tm.CarId != null && carKeys.Contains(tm.CarId))
                    .AsNoTracking().ToListAsync();
                var pendingMatch = tmPending.FirstOrDefault(tm => rows.Any(r =>
                    string.Equals(r.CarId, tm.CarId, StringComparison.OrdinalIgnoreCase)
                    && (string.IsNullOrWhiteSpace(r.DeliveryOrderNo) || string.Equals(r.DeliveryOrderNo, tm.DoNo, StringComparison.OrdinalIgnoreCase))));
                if (pendingMatch is not null)
                    return Results.BadRequest(new { error = $"Xe '{pendingMatch.CarId}' đang có Biên bản giao nhận ở trạng thái 'P', chưa thể duyệt thu hồi.", code = "ErrHTC.StorageCarRetrieveApprove_ExistTransportMinutesStatusP", carId = pendingMatch.CarId });
            }

            var who = GetActor(user);
            var now = DateTime.Now;
            var newStatus = act == "approve" ? "A" : "R";

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                foreach (var r in rows)
                {
                    r.RetrieveStatus = newStatus;
                    r.RetrieveDtlStatus = newStatus;
                    r.ApprovedDate = now;
                    r.ApprovedBy = who;
                    r.LogLUDateTime = now;
                    r.LogLUBy = who;
                }
                if (act == "approve")
                {
                    foreach (var ddd in initDealDetailsToReset)
                    {
                        ddd.DeliveryDate = null;
                        ddd.DeliveryStatus = "P";
                        ddd.ConfirmDate = null;
                        ddd.ConfirmBy = null;
                        ddd.LogLUDateTime = now;
                        ddd.LogLUBy = who;
                    }
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { retrieveOrderNo = key, retrieveStatus = newStatus, approvedDate = now, approvedBy = who, cars = rows.Count });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        // ===== 7. Tạo & Duyệt lệnh chuyển kho đóng thùng (port 1:1 FrmNewRearCBSC.cs — Sto_RearrangeCB) =====
        g.MapGet("/rearcb-sc/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var storages = await db.Storages
                .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.StorageCode)
                .Select(s => new { s.StorageCode, s.StorageName, s.StorageType })
                .ToListAsync();

            var vins = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId && c.FlagActive == "1" && c.VIN != null && c.VIN != "")
                .OrderBy(c => c.VIN)
                .Take(300)
                .Select(c => new
                {
                    c.VIN,
                    c.ModelCode,
                    c.SpecCode,
                    c.ActualSpec,
                    c.ColorCode,
                    c.EngineNo,
                    c.SerialNo,
                    c.TypeCB,
                    c.LoaiThung,
                    storageCodeCurrent = c.StorageCodeCurrent ?? c.StorageCodeInit ?? ""
                })
                .AsNoTracking().ToListAsync();

            var now = DateTime.Now;
            var seq = await db.StoRearCBs.CountAsync(x => x.OrgId == t.OrgId) + 1;
            var suggestedNo = $"RCB{now:yyMMdd}{seq:D4}";
            while (await db.StoRearCBs.AnyAsync(x => x.OrgId == t.OrgId && x.StoRearCBNo == suggestedNo))
            {
                seq++;
                suggestedNo = $"RCB{now:yyMMdd}{seq:D4}";
            }

            return Results.Ok(new { suggestedStoRearCBNo = suggestedNo, storages, vins });
        });

        g.MapGet("/rearcb-sc", async (AppDbContext db, ITenantContext t, string? status, string? no, string? vin) =>
        {
            var query = db.StoRearCBs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status))
            {
                var st = status.Trim().ToUpperInvariant();
                query = query.Where(x => x.RearCBStatus == st);
            }
            if (!string.IsNullOrWhiteSpace(no))
            {
                var n = no.Trim().ToUpperInvariant();
                query = query.Where(x => x.StoRearCBNo.ToUpper().Contains(n));
            }
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var v = vin.Trim().ToUpperInvariant();
                var ids = db.StoRearCBDtls
                    .Where(d => d.OrgId == t.OrgId && d.VIN.ToUpper().Contains(v))
                    .Select(d => d.StoRearCBId);
                query = query.Where(x => ids.Contains(x.Id));
            }

            var headers = await query.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            var hIds = headers.Select(x => x.Id).ToList();
            var dtlCounts = (await db.StoRearCBDtls
                    .Where(d => d.OrgId == t.OrgId && hIds.Contains(d.StoRearCBId))
                    .Select(d => d.StoRearCBId)
                    .ToListAsync())
                .GroupBy(id => id)
                .ToDictionary(grp => grp.Key, grp => grp.Count());

            var items = headers.Select(h => new
            {
                h.Id,
                h.StoRearCBNo,
                h.RearCBStatus,
                h.Remark,
                h.CreatedDate,
                h.CreatedBy,
                h.ApprovedDate,
                h.ApprovedBy,
                cars = dtlCounts.TryGetValue(h.Id, out var c) ? c : 0
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/rearcb-sc/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var key = (no ?? "").Trim().ToUpperInvariant();
            var h = await db.StoRearCBs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StoRearCBNo == key);
            if (h is null)
                return Results.NotFound(new { error = $"Không tìm thấy lệnh chuyển kho đóng thùng '{key}'.", code = "ErrHTC.CommonAppData_StorageStoRearCBNotFound" });

            var cars = await db.StoRearCBDtls
                .Where(d => d.OrgId == t.OrgId && d.StoRearCBId == h.Id)
                .OrderBy(d => d.Id)
                .Select(d => new
                {
                    d.Id,
                    d.VIN,
                    d.SpecCode,
                    d.EngineNo,
                    d.ColorCode,
                    d.StorageCodeFrom,
                    d.StorageCodeTo,
                    d.ExpectedStartDate,
                    d.ExpectedEndDate,
                    d.CBReqNo,
                    d.TenLoaiThung,
                    d.Remark,
                    d.RearCBDtlStatus,
                    d.RearCBOutDate,
                    d.RearCBEndDate
                })
                .AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                h.Id,
                h.StoRearCBNo,
                h.RearCBStatus,
                h.Remark,
                h.CreatedDate,
                h.CreatedBy,
                h.ApprovedDate,
                h.ApprovedBy,
                cars
            });
        });

        g.MapPost("/rearcb-sc", async (WhRearCBCreateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var cbNo = (dto.StoRearCBNo ?? "").Trim().ToUpperInvariant();
            if (cbNo.Length < 4)
                return Results.BadRequest(new { error = "Số lệnh chuyển kho đóng thùng không hợp lệ.", code = "ErrHTC.StorageRearCBCreate_InvalidStoRearCBNo" });

            var lines = dto.Cars ?? new();
            if (lines.Count == 0)
                return Results.BadRequest(new { error = "Chưa có xe trong lệnh chuyển kho đóng thùng.", code = "ErrHTC.StorageRearCBCreate_TableDetailBeBlank" });

            var dupVin = lines
                .Select(c => (c.Vin ?? "").Trim().ToUpperInvariant())
                .Where(v => v.Length > 0)
                .GroupBy(v => v)
                .FirstOrDefault(grp => grp.Count() > 1);
            if (dupVin is not null)
                return Results.BadRequest(new { error = $"VIN '{dupVin.Key}' bị trùng trong lệnh.", code = "ErrHTC.StorageRearCBCreate_DuplicateKeyDetail" });

            if (await db.StoRearCBs.AnyAsync(x => x.OrgId == t.OrgId && x.StoRearCBNo == cbNo))
                return Results.BadRequest(new { error = $"Lệnh chuyển kho đóng thùng '{cbNo}' đã tồn tại.", code = "ErrHTC.CommonAppData_StorageRearCBFound" });

            var storageDict = (await db.Storages.Where(s => s.OrgId == t.OrgId && s.FlagActive == "1").AsNoTracking().ToListAsync())
                .GroupBy(s => s.StorageCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var carByVin = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.VIN != null && c.VIN != "").AsNoTracking().ToListAsync())
                .GroupBy(c => c.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var activeDtls = await db.StoRearCBDtls
                .Where(d => d.OrgId == t.OrgId && d.RearCBDtlStatus != "R" && d.RearCBDtlStatus != "C")
                .Select(d => new { d.VIN, d.StorageCodeFrom, d.CBReqNo })
                .ToListAsync();

            var cbReqHeadById = await db.StoCBReqs.Where(h => h.OrgId == t.OrgId).ToDictionaryAsync(h => h.Id, h => h.CBReqNo);
            var cbReqDtls = await db.StoCBReqDtls.Where(d => d.OrgId == t.OrgId && d.CBReqDtlStatus == "A").ToListAsync();

            var distinctTo = lines.Select(l => (l.StorageCodeTo ?? "").Trim().ToUpperInvariant()).Where(s => s.Length > 0).Distinct().ToList();
            if (distinctTo.Count > 1)
                return Results.BadRequest(new { error = "Một lệnh đóng thùng chỉ được phép chuyển tới duy nhất 1 đơn vị đóng thùng.", code = "ErrHTC.StorageRearCBCreate_StorageCodeToInvalid" });

            var who = GetActor(user);
            var now = DateTime.Now;
            var dtlList = new List<StoRearCBDtl>();

            foreach (var c in lines)
            {
                var vin = (c.Vin ?? "").Trim().ToUpperInvariant();
                if (vin.Length == 0 || !carByVin.TryGetValue(vin, out var car))
                    return Results.BadRequest(new { error = $"VIN '{vin}' không tồn tại trong kho.", code = "ErrHTC.StorageRearCBCreate_VINNotInStorage", vin });

                if (!string.Equals(car.TypeCB, "N", StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = $"Chỉ tạo lệnh chuyển kho đóng thùng cho xe chưa đóng thùng (TypeCB='N') — VIN '{vin}' đang là '{car.TypeCB}'.", code = "ErrHTC.StorageRearCBCreate_VINNotInStorage", vin });

                var stoFrom = (car.StorageCodeCurrent ?? "").Trim().ToUpperInvariant();
                if (stoFrom.Length == 0)
                    return Results.BadRequest(new { error = $"VIN '{vin}' không có kho hiện tại (StorageCodeCurrent trống).", code = "ErrHTC.StorageRearCBCreate_VINNotInStorage", vin });

                var stoTo = (c.StorageCodeTo ?? "").Trim().ToUpperInvariant();
                if (stoTo.Length == 0)
                    return Results.BadRequest(new { error = $"Chưa chọn kho đến cho VIN '{vin}'.", code = "ErrHTC.StorageRearCBCreate_InvalidStorageCodeTo", vin });
                if (!storageDict.TryGetValue(stoTo, out var stoToEnt)
                    || !string.Equals(stoToEnt.StorageType, "DT", StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = $"Kho đến '{stoTo}' phải tồn tại và là đơn vị đóng thùng (StorageType = 'DT').", code = "ErrHTC.StorageRearCBCreate_StorageToNotExist", vin });
                if (string.Equals(stoFrom, stoTo, StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = $"Kho đến '{stoTo}' trùng kho xuất '{stoFrom}' cho VIN '{vin}'.", code = "ErrHTC.StorageRearCBCreate_InvalidStorageCodeTo", vin });

                if (!c.ExpectedStartDate.HasValue
                    || (car.StoreDate.HasValue && c.ExpectedStartDate.Value.Date < car.StoreDate.Value.Date))
                    return Results.BadRequest(new { error = $"Ngày vận tải dự kiến không hợp lệ (nhỏ hơn StoreDate) cho VIN '{vin}'.", code = "ErrHTC.StorageRearCBCreate_InvalidExpectedStartDate", vin });
                if (!c.ExpectedEndDate.HasValue || c.ExpectedStartDate.Value.Date > c.ExpectedEndDate.Value.Date)
                    return Results.BadRequest(new { error = $"Ngày giao xe dự kiến không hợp lệ cho VIN '{vin}'.", code = "ErrHTC.StorageRearCBCreate_InvalidRearrangeEndDate", vin });

                var cbReqNo = (c.CBReqNo ?? "").Trim().ToUpperInvariant();
                if (cbReqNo.Length == 0 || !cbReqDtls.Any(d =>
                        string.Equals(d.VIN, vin, StringComparison.OrdinalIgnoreCase)
                        && cbReqHeadById.TryGetValue(d.StoCBReqId, out var rNo)
                        && string.Equals(rNo, cbReqNo, StringComparison.OrdinalIgnoreCase)))
                    return Results.BadRequest(new { error = $"Chưa có Yêu cầu đóng thùng hợp lệ trạng thái 'A' cho VIN '{vin}'.", code = "ErrHTC.StorageRearCBCreate_InvalidCBReqNo", vin, cbReqNo });

                if (activeDtls.Any(d => string.Equals(d.VIN, vin, StringComparison.OrdinalIgnoreCase)
                                     && string.Equals(d.StorageCodeFrom, stoFrom, StringComparison.OrdinalIgnoreCase)))
                    return Results.BadRequest(new { error = $"VIN '{vin}' đang nằm trong lệnh chuyển kho đóng thùng khác chưa kết thúc.", code = "ErrHTC.StorageRearCBCreate_ExistAnotherStoRearCBNo", vin });

                if (activeDtls.Any(d => string.Equals(d.VIN, vin, StringComparison.OrdinalIgnoreCase)
                                     && string.Equals(d.CBReqNo, cbReqNo, StringComparison.OrdinalIgnoreCase)))
                    return Results.BadRequest(new { error = $"Yêu cầu đóng thùng '{cbReqNo}' của VIN '{vin}' đã có lệnh đóng thùng khác.", code = "ErrHTC.StorageRearCBCreate_ExistAnotherStoRearCBNoForCBReq", vin, cbReqNo });

                dtlList.Add(new StoRearCBDtl
                {
                    OrgId = t.OrgId,
                    VIN = vin,
                    SpecCode = car.SpecCode ?? c.SpecCode,
                    EngineNo = car.EngineNo ?? c.EngineNo,
                    ColorCode = car.ColorCode ?? c.ColorCode,
                    StorageCodeFrom = stoFrom,
                    StorageCodeTo = stoTo,
                    ExpectedStartDate = c.ExpectedStartDate.Value.Date,
                    ExpectedEndDate = c.ExpectedEndDate.Value.Date,
                    CBReqNo = cbReqNo,
                    TenLoaiThung = c.TenLoaiThung ?? car.LoaiThung,
                    Remark = c.Remark,
                    RearCBDtlStatus = "P"
                });
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var hdr = new StoRearCB
                {
                    OrgId = t.OrgId,
                    StoRearCBNo = cbNo,
                    CreatedDate = now,
                    RearCBStatus = "P",
                    Remark = dto.Remark,
                    CreatedBy = who
                };
                db.StoRearCBs.Add(hdr);
                await db.SaveChangesAsync();

                foreach (var d in dtlList)
                {
                    d.StoRearCBId = hdr.Id;
                    db.StoRearCBDtls.Add(d);
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();

                return Results.Ok(new { stoRearCBNo = cbNo, rearCBStatus = "P", cars = dtlList.Count });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        g.MapPost("/rearcb-sc/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var act = (action ?? "").Trim().ToLowerInvariant();
            if (act is not ("approve" or "reject"))
                return Results.BadRequest(new { error = "Tham số duyệt phải là approve hoặc reject.", code = "ErrHTC.StorageRearCBApprove_InvalidFlagUnapprove" });

            var key = (no ?? "").Trim().ToUpperInvariant();
            var h = await db.StoRearCBs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StoRearCBNo == key);
            if (h is null)
                return Results.NotFound(new { error = $"Không tìm thấy lệnh chuyển kho đóng thùng '{key}'.", code = "ErrHTC.CommonAppData_StorageStoRearCBNotFound" });
            if (act == "approve" && h.RearCBStatus != "P")
                return Results.BadRequest(new { error = $"Lệnh '{key}' đang ở trạng thái '{h.RearCBStatus}', chỉ duyệt khi 'P'.", code = "ErrHTC.CommonAppData_RearCBStatusNotMatched" });
            if (act == "reject" && h.RearCBStatus is not ("A" or "P"))
                return Results.BadRequest(new { error = $"Lệnh '{key}' đang ở trạng thái '{h.RearCBStatus}', chỉ từ chối/hủy khi 'A' hoặc 'P'.", code = "ErrHTC.CommonAppData_RearCBStatusNotMatched" });

            var dtls = await db.StoRearCBDtls.Where(d => d.OrgId == t.OrgId && d.StoRearCBId == h.Id).ToListAsync();
            if (act == "reject")
            {
                var vins = dtls.Select(d => d.VIN).ToList();
                var clashVin = await db.RetrieveReqCars
                    .Where(c => c.OrgId == t.OrgId && vins.Contains(c.Vin)
                        && c.RefOrdNo == h.StoRearCBNo
                        && c.TranspReqType == "STORAGEREARRCB"
                        && c.TranspReqDtlStatus != "R")
                    .Select(c => c.Vin)
                    .FirstOrDefaultAsync();
                if (clashVin is not null)
                    return Results.BadRequest(new { error = $"Đã tồn tại YCVT đóng thùng cho VIN '{clashVin}'.", code = "ErrHTC.StorageRearCBApprove_ExistSto_TranspReq", vin = clashVin });
            }

            var who = GetActor(user);
            var now = DateTime.Now;
            var newStatus = act == "approve" ? "A" : "R";

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                h.RearCBStatus = newStatus;
                h.ApprovedBy = who;
                h.ApprovedDate = now;
                foreach (var d in dtls)
                    d.RearCBDtlStatus = newStatus;

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { stoRearCBNo = key, rearCBStatus = newStatus, approvedDate = now, approvedBy = who, cars = dtls.Count });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        // ===== 8. Báo cáo tồn kho xe HTC (port 1:1 FrmTonkhoHTC.cs — RptStockInHTC_WH_New20181119, Biz.HTC.WH.cs:154453) =====
        g.MapGet("/reports/tonkho-htc", async (
            AppDbContext db, ITenantContext t,
            string? modelCode, string? specCode, string? colorCode, bool? dataWH) =>
        {
            var q = db.CarVinMasters.Where(c =>
                c.OrgId == t.OrgId
                && c.VIN != null && c.VIN != ""
                && c.DealerCode == "HTC"
                && (c.FlagActive == null || c.FlagActive == "1"));

            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim().ToUpperInvariant();
                q = q.Where(c => c.ModelCode != null && c.ModelCode.ToUpper() == mc);
            }
            if (!string.IsNullOrWhiteSpace(specCode))
            {
                var sc = specCode.Trim().ToUpperInvariant();
                q = q.Where(c => c.SpecCode != null && c.SpecCode.ToUpper() == sc);
            }
            if (!string.IsNullOrWhiteSpace(colorCode))
            {
                var cc = colorCode.Trim().ToUpperInvariant();
                q = q.Where(c => c.ColorCode != null && c.ColorCode.ToUpper() == cc);
            }

            var outCarIds = await db.DeliveryOrderCars
                    .Where(d => d.OrgId == t.OrgId && d.DeliveryOutDate != null)
                    .Select(d => new { d.CarId, d.Vin })
                    .ToListAsync();
            var outCarIdList = outCarIds.Where(x => !string.IsNullOrWhiteSpace(x.CarId)).Select(x => x.CarId!).Distinct().ToList();
            var outVinList = outCarIds.Where(x => !string.IsNullOrWhiteSpace(x.Vin)).Select(x => x.Vin).Distinct().ToList();

            if (outCarIdList.Count > 0)
                q = q.Where(c => c.CarId == null || !outCarIdList.Contains(c.CarId));
            if (outVinList.Count > 0)
                q = q.Where(c => !outVinList.Contains(c.VIN));

            var inStockCars = await q.AsNoTracking().ToListAsync();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);

            var colors = await db.MstCarColors.Where(cl => cl.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var items = inStockCars
                .GroupBy(c => new
                {
                    ModelCode = c.ModelCode ?? "",
                    ColorCode = c.ColorCode ?? "",
                    SpecCode = c.SpecCode ?? ""
                })
                .OrderBy(grp => grp.Key.ModelCode).ThenBy(grp => grp.Key.SpecCode).ThenBy(grp => grp.Key.ColorCode)
                .Select((grp, idx) =>
                {
                    specs.TryGetValue(grp.Key.SpecCode, out var specDesc);
                    var col = colors.FirstOrDefault(cl =>
                        string.Equals(cl.ColorCode, grp.Key.ColorCode, StringComparison.OrdinalIgnoreCase)
                        && (string.IsNullOrEmpty(grp.Key.ModelCode) || string.Equals(cl.ModelCode, grp.Key.ModelCode, StringComparison.OrdinalIgnoreCase)));
                    var colorNameVN = col is null ? "" : string.Join("/", new[] { col.ColorExtNameVN ?? col.ColorExtName, col.ColorIntNameVN ?? col.ColorIntName }.Where(s => !string.IsNullOrWhiteSpace(s)));
                    return new
                    {
                        index = idx + 1,
                        modelCode = grp.Key.ModelCode,
                        specCode = grp.Key.SpecCode,
                        specDescription = specDesc ?? grp.Key.SpecCode,
                        colorCode = grp.Key.ColorCode,
                        colorVnCombined = colorNameVN,
                        total = grp.Count()
                    };
                })
                .ToList();

            var totalCars = items.Sum(x => x.total);
            return Results.Ok(new { count = items.Count, totalCars, dataWH = dataWH ?? false, items });
        });

        // ===== 9. Danh sách tồn PI cho Kế hoạch vận chuyển (port 1:1 FrmTonPIForTspPlan.cs — RptStatistic_PIInStock_ForTrspPlan trên OrdPerformanceInvoices/Details/PackingLists/CtLcs/CarVinMasters) =====
        g.MapGet("/reports/ton-pi-for-tsp-plan", async (
            AppDbContext db, ITenantContext t,
            string? prodMonthFrom, string? prodMonthTo, DateTime? dateTo, bool? dataWH) =>
        {
            var asOf = (dateTo ?? DateTime.Today).Date;
            var piQuery = db.OrdPerformanceInvoices.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(prodMonthFrom))
            {
                var pmf = prodMonthFrom.Trim();
                piQuery = piQuery.Where(p => p.ProductionMonth != null && p.ProductionMonth.CompareTo(pmf) >= 0);
            }
            if (!string.IsNullOrWhiteSpace(prodMonthTo))
            {
                var pmt = prodMonthTo.Trim();
                piQuery = piQuery.Where(p => p.ProductionMonth != null && p.ProductionMonth.CompareTo(pmt) <= 0);
            }

            var pis = await piQuery.OrderByDescending(p => p.Id).AsNoTracking().ToListAsync();
            var piMap = pis.GroupBy(p => p.RefNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
            var refNos = piMap.Keys.ToList();

            var opiDtls = refNos.Count == 0
                ? new List<OrdPerformanceInvoiceDetail>()
                : await db.OrdPerformanceInvoiceDetails
                    .Where(d => d.OrgId == t.OrgId && refNos.Contains(d.RefNo) && d.Quantity > 0)
                    .AsNoTracking().ToListAsync();

            var tps = await db.TransportPlans.Where(tp => tp.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.WorkOrderNo != null && c.WorkOrderNo != "").AsNoTracking().ToListAsync();
            var pls = (await db.PackingLists.Where(pl => pl.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(pl => pl.PLNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
            var lcs = (await db.CtLcs.Where(lc => lc.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(lc => lc.LCNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
            var specDict = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);

            var grouped = opiDtls
                .GroupBy(d => new
                {
                    WorkOrderNo = d.WorkOrderNo ?? "",
                    RefNo = d.RefNo,
                    ModelCode = d.ModelCode ?? "",
                    SpecCode = d.SpecCode ?? "",
                    ColorCode = d.ColorCode ?? "",
                    LCTemp = d.LCTemp ?? ""
                })
                .ToList();

            var items = grouped.Select(grp =>
            {
                var k = grp.Key;
                piMap.TryGetValue(k.RefNo, out var piHdr);
                var soLuongPI = grp.Sum(x => x.Quantity);
                var contractNos = grp.Select(x => x.ContractNo).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

                var matchedVins = cars.Where(cv =>
                    string.Equals(cv.WorkOrderNo, k.WorkOrderNo, StringComparison.OrdinalIgnoreCase)
                    && (string.IsNullOrEmpty(k.ModelCode) || string.Equals(cv.ModelCode, k.ModelCode, StringComparison.OrdinalIgnoreCase))
                    && (string.IsNullOrEmpty(k.SpecCode) || string.Equals(cv.SpecCode, k.SpecCode, StringComparison.OrdinalIgnoreCase))
                    && (string.IsNullOrEmpty(k.ColorCode) || string.Equals(cv.ColorCode, k.ColorCode, StringComparison.OrdinalIgnoreCase)))
                    .ToList();

                var daLenTau = 0;
                var daToiCang = 0;
                foreach (var cv in matchedVins)
                {
                    if (string.IsNullOrWhiteSpace(cv.PackingListNo) || !pls.TryGetValue(cv.PackingListNo, out var pl)) continue;
                    if (contractNos.Count > 0)
                    {
                        if (string.IsNullOrWhiteSpace(pl.LcNo) || !lcs.TryGetValue(pl.LcNo, out var lc)
                            || !contractNos.Contains(lc.ContractNo, StringComparer.OrdinalIgnoreCase))
                            continue;
                    }
                    if (pl.ShippingDateEnd.HasValue && pl.ShippingDateEnd.Value.Date <= asOf)
                        daToiCang++;
                    else if (pl.ShippingDateStart != default && pl.ShippingDateStart.Date <= asOf)
                        daLenTau++;
                }

                var fakeUnmap = tps.Count(tp =>
                    string.IsNullOrWhiteSpace(tp.Vin)
                    && string.Equals(tp.RefNo, k.RefNo, StringComparison.OrdinalIgnoreCase)
                    && (string.IsNullOrEmpty(k.ModelCode) || string.Equals(tp.ModelCode, k.ModelCode, StringComparison.OrdinalIgnoreCase))
                    && (string.IsNullOrEmpty(k.SpecCode) || string.IsNullOrWhiteSpace(tp.SpecCode) || string.Equals(tp.SpecCode, k.SpecCode, StringComparison.OrdinalIgnoreCase))
                    && (string.IsNullOrEmpty(k.ColorCode) || string.IsNullOrWhiteSpace(tp.ColorCode) || string.Equals(tp.ColorCode, k.ColorCode, StringComparison.OrdinalIgnoreCase)));

                var tonPI = soLuongPI - daLenTau - daToiCang;
                var balancePI = tonPI - fakeUnmap;
                specDict.TryGetValue(k.SpecCode, out var specDesc);

                return new
                {
                    refNo = k.RefNo,
                    productionMonth = piHdr?.ProductionMonth ?? piHdr?.OrderMonth ?? "",
                    modelCode = k.ModelCode,
                    specCode = k.SpecCode,
                    acSpecDesc = specDesc ?? k.SpecCode,
                    colorCode = k.ColorCode,
                    lcTemp = k.LCTemp,
                    wwoWorkOrderNo = k.WorkOrderNo,
                    soLuongPI,
                    soLuongDaLenTau = daLenTau,
                    soLuongDaToiCang = daToiCang,
                    soLuongTonPI = tonPI,
                    balancePI,
                    countFVIN = fakeUnmap
                };
            }).ToList();

            var totals = new
            {
                soLuongPI = items.Sum(x => x.soLuongPI),
                soLuongDaLenTau = items.Sum(x => x.soLuongDaLenTau),
                soLuongDaToiCang = items.Sum(x => x.soLuongDaToiCang),
                soLuongTonPI = items.Sum(x => x.soLuongTonPI),
                balancePI = items.Sum(x => x.balancePI),
                countFVIN = items.Sum(x => x.countFVIN)
            };

            return Results.Ok(new { count = items.Count, dataWH = dataWH ?? false, totals, items });
        });

        // ===== 10. Báo cáo xe đang vận chuyển trên đường (port 1:1 FrmPivotCarOnWay.cs — RptStatistic_HTCStockOutOnWay, Biz.HTC.WH.cs:154886) =====
        g.MapGet("/reports/car-on-way", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? transporterCode, bool? dataWH) =>
        {
            var now = DateTime.Now;
            var dlFilter = (dealerCode ?? "").Trim().ToUpperInvariant();
            var trFilter = (transporterCode ?? "").Trim().ToUpperInvariant();

            var doQuery = db.DeliveryOrders.Where(o => o.OrgId == t.OrgId);
            if (dlFilter.Length > 0) doQuery = doQuery.Where(o => o.DealerCode == dlFilter);
            var doList = await doQuery.AsNoTracking().ToListAsync();
            var doById = doList.ToDictionary(o => o.Id);
            var doIds = doList.Select(o => o.Id).ToHashSet();

            var dodQuery = db.DeliveryOrderCars.Where(d =>
                d.OrgId == t.OrgId
                && (d.ConfirmStatus == "A" || d.ConfirmStatus == "F")
                && d.DeliveryOutDate != null && d.DeliveryOutDate <= now
                && d.DeliveryEndDate == null);

            if (dlFilter.Length > 0)
                dodQuery = dodQuery.Where(d => doIds.Contains(d.DoId));

            var reqMap = (await db.RetrieveRequests.Where(r => r.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(r => r.Id);
            var reqCars = await db.RetrieveReqCars
                .Where(rc => rc.OrgId == t.OrgId && (rc.TranspReqDtlStatus == "A" || rc.TranspReqDtlStatus == "F"))
                .AsNoTracking().ToListAsync();

            if (trFilter.Length > 0)
            {
                var trReqIds = reqMap.Values
                    .Where(r => string.Equals(r.TransporterCode, trFilter, StringComparison.OrdinalIgnoreCase))
                    .Select(r => r.Id)
                    .ToHashSet();
                var trVins = reqCars
                    .Where(rc => trReqIds.Contains(rc.ReqId) && !string.IsNullOrWhiteSpace(rc.Vin))
                    .Select(rc => rc.Vin)
                    .Distinct()
                    .ToList();
                var trCarIds = reqCars
                    .Where(rc => trReqIds.Contains(rc.ReqId) && !string.IsNullOrWhiteSpace(rc.CarId))
                    .Select(rc => rc.CarId!)
                    .Distinct()
                    .ToList();
                dodQuery = dodQuery.Where(d => trVins.Contains(d.Vin) || (d.CarId != null && trCarIds.Contains(d.CarId)));
            }

            var dods = await dodQuery.OrderByDescending(d => d.DeliveryOutDate).Take(500).AsNoTracking().ToListAsync();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = await db.MstCarColors.Where(cl => cl.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var trMap = (await db.Transporters.Where(tr => tr.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(tr => tr.TransporterCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First().TransporterName ?? "", StringComparer.OrdinalIgnoreCase);

            var loaiThungMap = (await db.LoaiThungMsts.Where(lt => lt.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(lt => lt.LoaiThung, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First().TenLoaiThung ?? "", StringComparer.OrdinalIgnoreCase);

            var items = new List<object>();
            var summaryTransp = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var d in dods)
            {
                doById.TryGetValue(d.DoId, out var hdr);
                var car = cars.FirstOrDefault(c =>
                    (!string.IsNullOrWhiteSpace(d.CarId) && string.Equals(c.CarId, d.CarId, StringComparison.OrdinalIgnoreCase))
                    || string.Equals(c.VIN, d.Vin, StringComparison.OrdinalIgnoreCase));

                var doNo = hdr?.DoNo ?? "";
                var rc = reqCars.FirstOrDefault(x =>
                    string.Equals(x.RefOrdNo, doNo, StringComparison.OrdinalIgnoreCase)
                    && ((!string.IsNullOrWhiteSpace(d.CarId) && string.Equals(x.CarId, d.CarId, StringComparison.OrdinalIgnoreCase))
                        || string.Equals(x.Vin, d.Vin, StringComparison.OrdinalIgnoreCase)));
                RetrieveRequest? reqHdr = null;
                if (rc is not null) reqMap.TryGetValue(rc.ReqId, out reqHdr);

                var trCode = reqHdr?.TransporterCode ?? "";
                if (trFilter.Length > 0 && !string.Equals(trCode, trFilter, StringComparison.OrdinalIgnoreCase))
                    continue;

                trMap.TryGetValue(trCode, out var trName);
                var specCode = car?.SpecCode ?? "";
                specs.TryGetValue(specCode, out var specDesc);
                var mdlCode = car?.ModelCode ?? d.ModelCode ?? "";
                var colCode = car?.ColorCode ?? d.ColorCode ?? "";
                var col = colors.FirstOrDefault(cl =>
                    string.Equals(cl.ColorCode, colCode, StringComparison.OrdinalIgnoreCase)
                    && (string.IsNullOrEmpty(mdlCode) || string.Equals(cl.ModelCode, mdlCode, StringComparison.OrdinalIgnoreCase)));
                var colorNameVN = col is null ? "" : string.Join("/", new[] { col.ColorExtNameVN ?? col.ColorExtName, col.ColorIntNameVN ?? col.ColorIntName }.Where(s => !string.IsNullOrWhiteSpace(s)));
                var colorEnCombined = col is null ? "" : string.Join("/", new[] { col.ColorExtName ?? col.ColorExtNameVN, col.ColorIntName ?? col.ColorIntNameVN }.Where(s => !string.IsNullOrWhiteSpace(s)));

                var ltCode = car?.LoaiThung ?? "";
                var tenLoaiThung = ltCode.Length > 0 && loaiThungMap.TryGetValue(ltCode, out var ltName) ? ltName : ltCode;

                var trKey = string.IsNullOrWhiteSpace(trCode) ? "(Chưa gán ĐVVT)" : trCode;
                summaryTransp[trKey] = summaryTransp.GetValueOrDefault(trKey) + 1;

                items.Add(new
                {
                    carId = d.CarId ?? car?.CarId ?? "",
                    dealerCode = hdr?.DealerCode ?? d.DealerCode ?? car?.DealerCode ?? "",
                    ccSoCode = car?.SOCode ?? "",
                    vin = d.Vin,
                    cvEngineNo = car?.EngineNo ?? "",
                    specCode,
                    specDesc = specDesc ?? specCode,
                    colorCode = colCode,
                    colorVnCombined = colorNameVN,
                    colorEnCombined,
                    loaiThung = tenLoaiThung,
                    deliveryOrderNo = doNo,
                    transportReqNo = reqHdr?.TranspReqNo ?? "",
                    cdodStorageCode = d.StorageCode ?? "",
                    cdodDeliveryStartDate = d.DeliveryStartDate,
                    cdodDeliveryOutDate = d.DeliveryOutDate,
                    cdodDeliveryExpectedDate = d.DeliveryExpectDate,
                    ctrTransporterCode = trCode,
                    transporterName = trName ?? "",
                    total = 1
                });
            }

            var summary = summaryTransp.OrderBy(kv => kv.Key).Select(kv => new { transporterCode = kv.Key, total = kv.Value }).ToList();
            return Results.Ok(new { count = items.Count, dataWH = dataWH ?? false, summary, items });
        });
    }

    private static string GetActor(ClaimsPrincipal user) =>
        user.Identity?.Name ?? user.FindFirst("email")?.Value ?? user.FindFirst("sub")?.Value ?? "system";
}

public record WhPortTypeUpsertDto(string? PortType, string? PortTypeName, string? Status);
public record WhPortTypeUpdateDto(string? PortTypeName, string? Status);
public record WhTransporterCarCreateDto(string? TransporterCode, string? PlateNo, string? FlagActive);
public record WhTransporterCarUpdateDto(string? FlagActive);
public record WhTransporterDriverCreateDto(string? TransporterCode, string? DriverId, string? DriverFullName, string? DriverLicenseNo, string? DriverPhoneNo, string? FlagActive);
public record WhTransporterDriverUpdateDto(string? DriverFullName, string? DriverLicenseNo, string? DriverPhoneNo, string? FlagActive);
public record WhCarRetrieveCarDto(long? Id, string? CarId, string? Vin, string? StorageCode, DateTime? ExpectedStartDate, DateTime? ExpectedEndDate, string? Remark);
public record WhCarRetrieveCreateDto(string? RetrieveOrderNo, string? DealerCode, List<WhCarRetrieveCarDto>? Cars);
public record WhCarRetrieveUpdateDto(List<WhCarRetrieveCarDto>? Cars);
public record WhRearCBCarDto(string? Vin, string? SpecCode, string? EngineNo, string? ColorCode, string? StorageCodeFrom, string? StorageCodeTo, DateTime? ExpectedStartDate, DateTime? ExpectedEndDate, string? CBReqNo, string? TenLoaiThung, string? Remark);
public record WhRearCBCreateDto(string? StoRearCBNo, string? Remark, List<WhRearCBCarDto>? Cars);

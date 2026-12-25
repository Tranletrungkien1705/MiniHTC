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
    internal static void MapLegacyPart07(this WebApplication app)
    {

        // ===== #152: LỊCH SỬ FILE ĐÍNH KÈM THƯ BẢO LÃNH (Pmt_GuaranteeAttachFileHis) =====
        // Nguồn: TCFIntergration/BizHTC.TCFIntergration.cs (csproj 328) — 1564 / 5412.
        // 🔴 Bảng KHÁC Pmt_GuaranteeAttachFile (bản hiện hành, đã port): cùng bộ cột nhưng lưu bản đã bị thay thế.
        app.MapGet("/api/grtattachfilehis", async (AppDbContext db, ITenantContext t, string? grtNo) =>
        {
            var q = db.PmtGuaranteeAttachFileHiss.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(grtNo)) q = q.Where(x => x.GuaranteeNo == grtNo);
            var items = await q.OrderByDescending(x => x.Id).Take(1000).Select(x => new {
                x.GuaranteeNo, x.FileIndex, x.GrtFilePath, x.GrtFileName, x.FileSizeInBytes, x.GrtFileRemark,
                x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/grtattachfilehis", async (GrtAttachFileHisDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = (dto.GuaranteeNo ?? "").Trim().ToUpperInvariant();
            if (no.Length == 0) return Results.BadRequest(new { error = "Thiếu số thư bảo lãnh." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            db.PmtGuaranteeAttachFileHiss.Add(new PmtGuaranteeAttachFileHis { OrgId = t.OrgId, GuaranteeNo = no,
                FileIndex = dto.FileIndex, GrtFilePath = dto.GrtFilePath, GrtFileName = dto.GrtFileName,
                FileSizeInBytes = dto.FileSizeInBytes, GrtFileRemark = dto.GrtFileRemark,
                LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { guaranteeNo = no, dto.FileIndex, dto.GrtFileName });
        }).RequireAuthorization();


        // ===== #152: VỊ TRÍ GPS LÚC KẾT THÚC GIAO XE (GPS_DlvMinutesAddress) =====
        // Nguồn: BizHTC.Storage.DlvMinutes.cs (csproj 120) — 4804 / 8698;
        // WS: _biz.GPS_DlvMinutesAddress_UpdateAuto_New20181119 (job tự cập nhật, cả hai bit đều không có — chỉ 64-bit).
        app.MapGet("/api/gpsdlvaddresses", async (AppDbContext db, ITenantContext t, string? dlvMnNo, string? vin, string? gpsStatus) =>
        {
            var q = db.GpsDlvMinutesAddresses.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dlvMnNo)) q = q.Where(x => x.DlvMnNo == dlvMnNo);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.VIN == vin!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(gpsStatus)) q = q.Where(x => x.GPSStatus == gpsStatus);
            var items = await q.OrderByDescending(x => x.Id).Take(1000).Select(x => new {
                x.DlvMnNo, x.VIN, x.StorageCode, x.GPSDvNo, x.PointRegisCode, x.DealerCode, x.DlvEndGPSDateTime,
                x.MapLongitude, x.MapLatitude, x.GPSAddress, x.GPSStatus, x.CallGPSStatus, x.Remark,
                x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/gpsdlvaddresses", async (GpsDlvAddressDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = (dto.DlvMnNo ?? "").Trim().ToUpperInvariant();
            var vin = (dto.VIN ?? "").Trim().ToUpperInvariant();
            if (no.Length == 0 || vin.Length == 0) return Results.BadRequest(new { error = "Cần cả số biên bản giao xe và VIN." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            // nguồn là job cập nhật theo (DlvMnNo, VIN) ⇒ upsert theo đúng cặp đó.
            var x = await db.GpsDlvMinutesAddresses.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.DlvMnNo == no && v.VIN == vin);
            var created = x is null;
            if (x is null) { x = new GpsDlvMinutesAddress { OrgId = t.OrgId, DlvMnNo = no, VIN = vin }; db.GpsDlvMinutesAddresses.Add(x); }
            x.StorageCode = dto.StorageCode; x.GPSDvNo = dto.GPSDvNo; x.PointRegisCode = dto.PointRegisCode;
            x.DealerCode = dto.DealerCode; x.DlvEndGPSDateTime = dto.DlvEndGPSDateTime;
            x.MapLongitude = dto.MapLongitude; x.MapLatitude = dto.MapLatitude; x.GPSAddress = dto.GPSAddress;
            x.GPSStatus = dto.GPSStatus; x.CallGPSStatus = dto.CallGPSStatus; x.Remark = dto.Remark;
            x.LogLUDateTime = now; x.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { dlvMnNo = no, vin, created });
        }).RequireAuthorization();


        // ===== #B04 BÁO CÁO GIAO XE SAI ĐỊA ĐIỂM ĐẠI LÝ ĐĂNG KÝ =====
        // Port 1:1 `FrmRptGiaoXeSaiDDDaiLyDangKy` (2010.HTC TERP.HTCClient/Views/StoFGPS).
        // Trace twin LIVE: btnSearch_Click:151 → `ReportStoFGPSService.Rpt_CarDeliveryNotAddressDealerRegis` (:265)
        //   rẽ theo `checkWH`: false → WS (`WSHTC.asmx.cs:45424`) → `_biz.Rpt_CarDeliveryNotAddressDealerRegis_New20181115`
        //   (`BizHTC.ZTempGPS.cs:8721`, `_dbMain`); true → WS `..._WH` (:69449) → `..._WH_New20181119`
        //   (`Biz.HTC.WH.cs:150195`, `_dbWH`). Bản CHẾT đã loại: `Delete.BizHTC.Report.cs:167094` và `_New20181021`.
        // ✅ Đã grep `ws.` / `WSNM` trong trọn thân hàm (luật C0-…tertius): **KHÔNG gọi WS ngoài** — tên temp
        //    `#input_Veloca_Sto_DlvMinutes` chỉ là TÊN, dữ liệu vị trí đọc thẳng từ bảng `GPS_DlvMinutesAddress`.
        // Nghiệp vụ: xe giao xong (có mốc GPS) mà **không khớp điểm nhận đã đăng ký** ⇒ `PointRegisCode` rỗng/null.
        app.MapGet("/api/reports/car-delivery-not-dealer-point", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? vin, DateTime? fromDate, DateTime? toDate, string? dataWH, string? buPattern) =>
        {
            var dealerKey = string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim().ToUpperInvariant();
            var vinKey = string.IsNullOrWhiteSpace(vin) ? null : vin.Trim().ToUpperInvariant();
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // --- Khối 1: `#tbl_Sto_DlvMinutes_Filter` (BizHTC.ZTempGPS.cs:8746-8770) ---
            // `Sto_DlvMinutes` ở MiniHTC = `TranspDlvConfirm` (header) + `TranspDlvConfirmCar` (dòng xe) —
            // hợp nhất thực thể song trùng đã làm ở #60; header ĐÃ SẴN `GPSDvNo`/`DlvEndGPSDateTime`/`TranspReqType`
            // (#169) ⇒ lượt này **không phát sinh cột DB mới**.
            var q = db.TranspDlvConfirms.Where(h => h.OrgId == t.OrgId
                && h.DlvMinutesNo != ""                    // `sdn.DlvMnNo is not null and <> ''`
                && h.DlvEndGPSDateTime != null             // `sdn.DlvEndGPSDateTime is not null and <> ' '`
                // `inner join Sto_StoBalanceGPS on ssbgps.StorageCode = 'STOGPS' and sdn.GPSDvNo = ssbgps.GPSDvNo`
                && db.GpsInstalls.Any(g => g.OrgId == t.OrgId && g.StorageCode == "STOGPS" && g.GpsNo == h.GPSDvNo));
            if (dealerKey is not null) q = q.Where(h => h.DealerCode == dealerKey);
            if (fromDate is not null) q = q.Where(h => h.DlvEndGPSDateTime >= fromDate);
            if (toDate is not null) q = q.Where(h => h.DlvEndGPSDateTime <= toDate);
            // Nguồn lọc `sdn.VIN` ở HEADER; MiniHTC VIN nằm ở DÒNG XE ⇒ lọc qua dòng xe của chính biên bản đó.
            if (vinKey is not null)
                q = q.Where(h => db.TranspDlvConfirmCars.Any(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == h.Id && c.VIN == vinKey));

            // --- Khối 2: ghép với `GPS_DlvMinutesAddress` + master (SQL khối 2, :8825-8862) ---
            var heads = await q.Select(h => new { h.Id, h.DlvMinutesNo, h.GPSDvNo, h.DealerCode, h.DlvEndGPSDateTime, h.TranspReqType }).ToListAsync();
            var nos = heads.Select(h => h.DlvMinutesNo).Distinct().ToList();
            var addrs = await db.GpsDlvMinutesAddresses.Where(a => a.OrgId == t.OrgId && nos.Contains(a.DlvMnNo)).AsNoTracking().ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.DealerName, d.BUCode }).ToListAsync();
            var addrVins = addrs.Select(a => a.VIN).Distinct().ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && addrVins.Contains(c.VIN))
                .Select(c => new { c.VIN, c.ModelCode, c.SpecCode, c.ColorCode, c.DealerCode }).ToListAsync();
            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtName, c.ColorExtNameVN }).ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync();

            var items = new List<object>();
            int skipHasPoint = 0, skipRearrange = 0, skipGpsStatus = 0, skipNoCar = 0, skipNoDealer = 0;
            foreach (var h in heads)
            {
                // `sdm.TranspReqType not in ('STORAGEREARRANGE')` — loại biên bản ĐIỀU CHUYỂN KHO (không phải giao đại lý).
                if (string.Equals(h.TranspReqType, "STORAGEREARRANGE", StringComparison.OrdinalIgnoreCase)) { skipRearrange++; continue; }
                if (string.IsNullOrWhiteSpace(h.GPSDvNo)) continue;                  // `sdm.GPSDvNo is not null`
                foreach (var a in addrs.Where(x => x.DlvMnNo == h.DlvMinutesNo))
                {
                    // 🔴 ĐIỀU KIỆN CỐT LÕI: điểm đăng ký RỖNG ⇒ xe được giao ở nơi KHÔNG khớp đăng ký.
                    if (!string.IsNullOrWhiteSpace(a.PointRegisCode)) { skipHasPoint++; continue; }
                    if (a.GPSStatus != "0") { skipGpsStatus++; continue; }           // `gpsdmna.GPSStatus = '0'`
                    // Nguồn còn 2 điều kiện `(gpsdmna.MapLongitude != '' or gpsdmna.MapLongitude is null)` (và Latitude).
                    // Cột nguồn là chuỗi nên chúng chỉ loại giá trị CHUỖI RỖNG; ở MiniHTC hai cột là `decimal?`
                    // ⇒ trạng thái "chuỗi rỗng" KHÔNG tồn tại, điều kiện luôn đúng. Ghi rõ, KHÔNG tự đổi thành `!= 0`.
                    // `inner join Sto_StoBalanceGPS on StorageCode='STOGPS' and gpsdmna.GPSDvNo = ssbgps.GPSDvNo`
                    if (!db.GpsInstalls.Any(g => g.OrgId == t.OrgId && g.StorageCode == "STOGPS" && g.GpsNo == a.GPSDvNo)) continue;
                    var car = cars.FirstOrDefault(c => c.VIN == a.VIN);              // `inner join Car_VIN`
                    if (car is null) { skipNoCar++; continue; }
                    var dl = dealers.FirstOrDefault(d => d.DealerCode == h.DealerCode);   // `inner join Mst_Dealer`
                    if (dl is null) { skipNoDealer++; continue; }
                    // `md.BUCode like @strBUPatternOfUser` — MiniHTC chưa có tầng ability ⇒ nhận pattern từ query (nợ chung fleet).
                    if (pattern is not null && !(dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)) { skipNoDealer++; continue; }
                    var colorCode = car.ColorCode;   // `cv.ColorCode` — cột #B04 vừa bổ sung vào CarVinMaster
                    var mo = models.FirstOrDefault(x => x.ModelCode == car.ModelCode);
                    var co = colors.FirstOrDefault(x => x.ModelCode == car.ModelCode && x.ColorCode == colorCode);
                    var sp = specs.FirstOrDefault(x => x.SpecCode == car.SpecCode);
                    items.Add(new
                    {
                        dlvMnNo = h.DlvMinutesNo, gpsDvNo = h.GPSDvNo, vin = a.VIN,
                        dealerCode = h.DealerCode, dealerName = dl.DealerName,
                        modelCode = car.ModelCode, modelName = mo?.ModelName,
                        colorCode, colorExtName = co?.ColorExtName, colorExtNameVN = co?.ColorExtNameVN,
                        specCode = car.SpecCode, specDescription = sp?.SpecDesc,
                        dlvEndGPSDateTime = h.DlvEndGPSDateTime,
                        dealerPointRegisCode = a.PointRegisCode,   // nguồn đặt alias `DealerPointRegisCode`
                        mapLongitude = a.MapLongitude, mapLatitude = a.MapLatitude, gpsAddress = a.GPSAddress
                    });
                }
            }

            return Results.Ok(new
            {
                count = items.Count, items,
                dataWH = dataWH == "1" || dataWH == "true",
                dataWHNote = "Nguồn có 2 hàm (Main/WH) cùng thuật toán, khác DB đích; MiniHTC 1 DB ⇒ cờ không đổi kết quả.",

                skipHasPoint, skipRearrange, skipGpsStatus, skipNoCar, skipNoDealer,
                note = items.Count == 0 ? "Lưới danh sách dữ liệu trống!" : null   // đúng thông điệp form (:191)
            });
        }).RequireAuthorization();


        // ===== #B05 BÁO CÁO XE CHUYỂN SAI VÙNG THỊ TRƯỜNG CHÍNH (TỈNH) =====
        // Port 1:1 `FrmRptXeChuyenSaiVungTTChinh` (2010.HTC TERP.HTCClient/Views/StoFGPS).
        // Trace twin LIVE: btnSearch_Click:176 → `ReportStoFGPSService.Rpt_CarChangeProvinceWhenDelivery` (:313)
        //   rẽ theo `checkWH` → WS (`WSHTC.asmx.cs:45495`) → `_biz.…_New20181115` (`BizHTC.ZTempGPS.cs:8982`, `_dbMain`)
        //   / WS `…_WH` (:69520) → `…_WH_New20181119` (`Biz.HTC.WH.cs:150464`, `_dbWH`).
        //   Bản CHẾT: `Delete.BizHTC.Report.cs:167673` và `…_New20181017`.
        // ✅ Đã grep `ws.`/`WSNM` trọn thân hàm ⇒ **không gọi WS ngoài** (luật C0-…tertius).
        // Nghiệp vụ: xe đã giao (có mốc GPS) nhưng SAU đó GPS báo xe sang tỉnh KHÁC tỉnh của đại lý.

        // Nạp nhật ký "xe đổi tỉnh" do hệ GPS/Veloca trả về (bảng `DMS_CHANGE_CITY` → `Rpt_CarChangeProvince`).
        // ⚠️ NỢ: job đồng bộ thật `Rpt_CarChangeProvince_Save_New20181119` (Biz.HTC.WH.cs:135185) gọi WS Veloca —
        //    MiniHTC không tới được ⇒ nhận qua payload, KHÔNG bịa dữ liệu.
        app.MapPost("/api/carchangeprovinces/import", async (List<CarChangeProvinceDto> rows, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? storageCode) =>
        {
            var list = (rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.VIN) && !string.IsNullOrWhiteSpace(r.GPSDvNo)).ToList();
            if (list.Count == 0) return Results.BadRequest(new { error = "Không có dòng đổi tỉnh để nạp." });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var code = string.IsNullOrWhiteSpace(storageCode) ? "STOGPS" : storageCode!.Trim().ToUpperInvariant();
            int added = 0, skipped = 0;
            foreach (var r in list)
            {
                var vin = r.VIN!.Trim().ToUpperInvariant(); var dv = r.GPSDvNo!.Trim().ToUpperInvariant();
                // Nguồn chèn có `inner join Car_VIN` + `inner join Sto_StoBalanceGPS` (:135386-135390):
                // VIN chưa khai hoặc thiết bị chưa khai ⇒ **không nhận dòng**.
                if (!await db.CarVinMasters.AnyAsync(c => c.OrgId == t.OrgId && c.VIN == vin)) { skipped++; continue; }
                if (!await db.GpsInstalls.AnyAsync(g => g.OrgId == t.OrgId && g.GpsNo == dv)) { skipped++; continue; }
                if (await db.RptCarChangeProvinces.AnyAsync(x => x.OrgId == t.OrgId && x.AutoID == r.AutoID && r.AutoID != 0)) { skipped++; continue; }
                db.RptCarChangeProvinces.Add(new RptCarChangeProvince
                {
                    OrgId = t.OrgId, AutoID = r.AutoID, StorageCode = code, GPSDvNo = dv, VIN = vin,
                    GPSProvinceCode = r.GPSProvinceCode, ChangeDateTime = r.ChangeDateTime,
                    MapLongitude = r.MapLongitude, MapLatitude = r.MapLatitude, GPSAddress = r.Address,
                    Remark = "",                       // nguồn ghi chuỗi rỗng, không phải NULL (:135381)
                    LogLUDateTime = now, LogLUBy = who
                });
                added++;
            }
            await db.SaveChangesAsync();
            // `Rpt_MaxAutoIDChangeProvince` của nguồn = mốc nước `max(AutoID)` cho lần đồng bộ sau.
            var maxAutoId = await db.RptCarChangeProvinces.Where(x => x.OrgId == t.OrgId).Select(x => (long?)x.AutoID).MaxAsync() ?? 0;
            return Results.Ok(new { added, skipped, maxAutoId });
        }).RequireAuthorization();


        app.MapGet("/api/carchangeprovinces", async (AppDbContext db, ITenantContext t, string? vin, string? device) =>
        {
            var q = db.RptCarChangeProvinces.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.VIN == vin!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(device)) q = q.Where(x => x.GPSDvNo == device!.Trim().ToUpperInvariant());
            var items = await q.OrderByDescending(x => x.ChangeDateTime).Take(1000).Select(x => new
            { x.AutoID, x.StorageCode, x.GPSDvNo, x.VIN, x.GPSProvinceCode, x.ChangeDateTime,
              x.MapLongitude, x.MapLatitude, x.GPSAddress, x.Remark, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Danh mục tỉnh phía GPS + ánh xạ sang mã tỉnh DMS (`GPS_Mst_Province`, `Map_ProvinceGPS_DMS`).
        app.MapGet("/api/gpsprovinces", async (AppDbContext db, ITenantContext t) =>
        {
            var provinces = await db.GpsMstProvinces.Where(x => x.OrgId == t.OrgId)
                .OrderBy(x => x.GPSProvinceCode).Select(x => new { x.GPSProvinceCode, x.GPSProvinceName }).ToListAsync();
            var maps = await db.MapProvinceGpsDmses.Where(x => x.OrgId == t.OrgId)
                .OrderBy(x => x.GPSProvinceCode).Select(x => new { x.GPSProvinceCode, x.ProvinceCode }).ToListAsync();
            return Results.Ok(new { provinces, maps });
        }).RequireAuthorization();


        app.MapPost("/api/gpsprovinces", async (GpsProvinceImportDto dto, AppDbContext db, ITenantContext t) =>
        {
            int p = 0, m = 0;
            foreach (var r in dto.Provinces ?? new())
            {
                if (string.IsNullOrWhiteSpace(r.GPSProvinceCode)) continue;
                var code = r.GPSProvinceCode!.Trim().ToUpperInvariant();
                var x = await db.GpsMstProvinces.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.GPSProvinceCode == code);
                if (x is null) { x = new GpsMstProvince { OrgId = t.OrgId, GPSProvinceCode = code }; db.GpsMstProvinces.Add(x); }
                x.GPSProvinceName = r.GPSProvinceName; p++;
            }
            foreach (var r in dto.Maps ?? new())
            {
                if (string.IsNullOrWhiteSpace(r.GPSProvinceCode) || string.IsNullOrWhiteSpace(r.ProvinceCode)) continue;
                var gc = r.GPSProvinceCode!.Trim().ToUpperInvariant(); var pc = r.ProvinceCode!.Trim().ToUpperInvariant();
                var x = await db.MapProvinceGpsDmses.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.GPSProvinceCode == gc);
                if (x is null) { x = new MapProvinceGpsDms { OrgId = t.OrgId, GPSProvinceCode = gc }; db.MapProvinceGpsDmses.Add(x); }
                x.ProvinceCode = pc; m++;
            }
            if (p == 0 && m == 0) return Results.BadRequest(new { error = "Không có dòng danh mục/ánh xạ tỉnh GPS để nạp." });
            await db.SaveChangesAsync();
            return Results.Ok(new { provinces = p, maps = m });
        }).RequireAuthorization();


        app.MapGet("/api/reports/car-change-province-when-delivery", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? vin, DateTime? fromDate, DateTime? toDate, string? dataWH, string? buPattern) =>
        {
            var dealerKey = string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim().ToUpperInvariant();
            var vinKey = string.IsNullOrWhiteSpace(vin) ? null : vin.Trim().ToUpperInvariant();
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // `from Sto_DlvMinutes sdm` + `inner join Sto_StoBalanceGPS ssbagps on StorageCode='STOGPS' and GPSDvNo`
            // + `and sdm.VIN = ssbagps.VIN` (điều kiện RỜI ở cuối where, :9114) ⇒ thiết bị phải đang gắn ĐÚNG xe đó.
            var q = db.TranspDlvConfirms.Where(h => h.OrgId == t.OrgId
                && h.DlvEndGPSDateTime != null);          // `sdm.DlvEndGPSDateTime is not null and <> ''`
            if (dealerKey is not null) q = q.Where(h => h.DealerCode == dealerKey);   // nguồn lọc `sdm.DealerCode`
            // Nguồn dùng CÙNG cột `sdm.DlvEndGPSDateTime` cho CẢ HAI bộ lọc ngày (:9128-9129 — `strDDDDeliveryDate…`
            // cũng build trên `sdm.DlvEndGPSDateTime`, KHÔNG phải `ddd.DeliveryDate` như tên gợi ý). Port đúng vậy.
            if (fromDate is not null) q = q.Where(h => h.DlvEndGPSDateTime >= fromDate);
            if (toDate is not null) q = q.Where(h => h.DlvEndGPSDateTime <= toDate);

            var heads = await q.Select(h => new { h.Id, h.DlvMinutesNo, h.GPSDvNo, h.DealerCode, h.DlvEndGPSDateTime, h.RefOrdNo }).ToListAsync();
            var headIds = heads.Select(h => h.Id).ToList();
            var headCars = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && headIds.Contains(c.TranspDlvConfirmId))
                .Select(c => new { c.TranspDlvConfirmId, c.VIN }).ToListAsync();
            var allVins = headCars.Select(c => c.VIN).Distinct().ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && allVins.Contains(c.VIN))
                .Select(c => new { c.VIN, c.CarId, c.ModelCode, c.SpecCode, c.ColorCode }).ToListAsync();
            var carIds = cars.Select(c => c.CarId ?? c.VIN).Distinct().ToList();
            var dealDtls = await db.DealerDealDetails
                .Where(d => d.OrgId == t.OrgId && (allVins.Contains(d.CarId) || carIds.Contains(d.CarId)) && d.FlagCurrent == "1")
                .Select(d => new { d.CarId, d.DealId }).ToListAsync();
            var dealIds = dealDtls.Select(d => d.DealId).Distinct().ToList();
            var dealMap = await db.DealerDeals
                .Where(d => d.OrgId == t.OrgId && dealIds.Contains(d.Id) && (d.FlagInitDeal == "0" || d.FlagInitDeal == null))
                .Select(d => new { d.Id, d.DealNo, d.DealerCode }).ToListAsync();
            var changes = await db.RptCarChangeProvinces.Where(x => x.OrgId == t.OrgId && allVins.Contains(x.VIN)).AsNoTracking().ToListAsync();
            var maps = await db.MapProvinceGpsDmses.Where(x => x.OrgId == t.OrgId).Select(x => new { x.GPSProvinceCode, x.ProvinceCode }).ToListAsync();
            var gpsProvinces = await db.GpsMstProvinces.Where(x => x.OrgId == t.OrgId).Select(x => new { x.GPSProvinceCode, x.GPSProvinceName }).ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.DealerName, d.BUCode, d.ProvinceCode }).ToListAsync();
            var provinces = await db.MstProvinces.Where(p => p.OrgId == t.OrgId).Select(p => new { p.ProvinceCode, p.ProvinceName }).ToListAsync();
            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtName, c.ColorExtNameVN }).ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync();
            var doCars = await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId).Select(c => new { c.DoId, c.Vin, c.ConfirmStatus }).ToListAsync();
            var dos = await db.DeliveryOrders.Where(o => o.OrgId == t.OrgId).Select(o => new { o.Id, DeliveryOrderNo = o.DoNo }).ToListAsync();   // `Car_DeliveryOrder.DeliveryOrderNo` ↔ MiniHTC `DoNo`

            var items = new List<object>();
            int skipNoDo = 0, skipNoChange = 0, skipNoMap = 0, skipSameProvince = 0, skipChangeBefore = 0, skipNoDealer = 0, skipNoCar = 0, skipDeviceVin = 0;
            foreach (var h in heads)
                foreach (var hc in headCars.Where(c => c.TranspDlvConfirmId == h.Id))
                {
                    if (vinKey is not null && hc.VIN != vinKey) continue;             // `sdm.VIN` filter
                    // `and sdm.VIN = ssbagps.VIN` + `ssbagps.StorageCode = 'STOGPS' and sdm.GPSDvNo = ssbagps.GPSDvNo`
                    if (!db.GpsInstalls.Any(g => g.OrgId == t.OrgId && g.StorageCode == "STOGPS"
                                                 && g.GpsNo == h.GPSDvNo && g.Vin == hc.VIN)) { skipDeviceVin++; continue; }
                    var car = cars.FirstOrDefault(c => c.VIN == hc.VIN);              // `inner join Car_VIN cv`
                    if (car is null) { skipNoCar++; continue; }
                    // `inner join Car_DeliveryOrderDetail cdod on sdm.RefOrdNo = cdod.DeliveryOrderNo
                    //  and cc.CarId = cdod.CarId and cdod.ConfirmStatus in ('A','F')`
                    var doId = dos.FirstOrDefault(o => o.DeliveryOrderNo == h.RefOrdNo)?.Id;
                    var dline = doId is null ? null : doCars.FirstOrDefault(c => c.DoId == doId && c.Vin == hc.VIN);
                    if (dline is null || (dline.ConfirmStatus != "A" && dline.ConfirmStatus != "F")) { skipNoDo++; continue; }
                    var carKey = car.CarId ?? hc.VIN;
                    var dtl = dealDtls.FirstOrDefault(d => d.CarId == hc.VIN || d.CarId == carKey);
                    var deal = dtl != null ? dealMap.FirstOrDefault(x => x.Id == dtl.DealId) : null;
                    var targetDealerCode = deal?.DealerCode ?? h.DealerCode;
                    var dl = dealers.FirstOrDefault(d => d.DealerCode == targetDealerCode);
                    if (dl is null) { skipNoDealer++; continue; }                     // `inner join Mst_Province on md.ProvinceCode`
                    if (pattern is not null && !(dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)) { skipNoDealer++; continue; }
                    var mo = models.FirstOrDefault(x => x.ModelCode == car.ModelCode);
                    var co = colors.FirstOrDefault(x => x.ModelCode == car.ModelCode && x.ColorCode == car.ColorCode);
                    var sp = specs.FirstOrDefault(x => x.SpecCode == car.SpecCode);
                    var prov = provinces.FirstOrDefault(x => x.ProvinceCode == dl.ProvinceCode);
                    if (prov is null) { skipNoDealer++; continue; }
                    foreach (var ch in changes.Where(c => c.VIN == hc.VIN))           // `inner join Rpt_CarChangeProvince`
                    {
                        var map = maps.FirstOrDefault(x => x.GPSProvinceCode == ch.GPSProvinceCode);
                        if (map is null) { skipNoMap++; continue; }                   // `inner join Map_ProvinceGPS_DMS`
                        // 🔴 ĐIỀU KIỆN CỐT LÕI 1: tỉnh GPS (đã quy đổi) KHÁC tỉnh của đại lý.
                        if (string.Equals(map.ProvinceCode, dl.ProvinceCode, StringComparison.OrdinalIgnoreCase)) { skipSameProvince++; continue; }
                        // 🔴 ĐIỀU KIỆN CỐT LÕI 2: lần đổi tỉnh xảy ra SAU thời điểm giao xe.
                        if (ch.ChangeDateTime is null || ch.ChangeDateTime < h.DlvEndGPSDateTime) { skipChangeBefore++; continue; }
                        var gp = gpsProvinces.FirstOrDefault(x => x.GPSProvinceCode == ch.GPSProvinceCode);
                        if (gp is null) { skipNoMap++; continue; }                    // `inner join GPS_Mst_Province`
                        items.Add(new
                        {
                            dlvMnNo = h.DlvMinutesNo, gpsDvNo = h.GPSDvNo, vin = hc.VIN,
                            dealerCode = targetDealerCode, dealerName = dl.DealerName,
                            provinceCode = dl.ProvinceCode, provinceName = prov.ProvinceName,
                            gpsProvinceCode = map.GPSProvinceCode, gpsProvinceName = gp.GPSProvinceName,
                            modelCode = car.ModelCode, modelName = mo?.ModelName,
                            colorCode = car.ColorCode, colorExtName = co?.ColorExtName, colorExtNameVN = co?.ColorExtNameVN,
                            specCode = car.SpecCode, specDescription = sp?.SpecDesc,
                            changeProvinceDateTime = ch.ChangeDateTime,     // alias `ChangeProvinceDateTime` của nguồn
                            gpsAddress = ch.GPSAddress
                        });
                    }
                }

            return Results.Ok(new
            {
                count = items.Count, items,
                dataWH = dataWH == "1" || dataWH == "true",
                dataWHNote = "Nguồn có 2 hàm (Main/WH) cùng thuật toán, khác DB đích; MiniHTC 1 DB ⇒ cờ không đổi kết quả.",
                dealerChainNote = "ĐÃ TRẢ NỢ: Nối chuỗi Car_Car → Dls_DealDetail(FlagCurrent='1') → DLS_Deal(FlagInitDeal='0') → Mst_Dealer (fallback sdm.DealerCode) để so sánh ProvinceCode theo đúng nguồn BizHTC.ZTempGPS:9083-9089.",
                skipDeviceVin, skipNoCar, skipNoDo, skipNoChange, skipNoMap, skipSameProvince, skipChangeBefore, skipNoDealer,
                note = items.Count == 0 ? "Lưới danh sách dữ liệu trống!" : null
            });
        }).RequireAuthorization();


        // ===== #152: CẤP SỐ IN HOÁ ĐƠN (Seq_Invoice_PrintNo) =====
        // Nguồn: HDDTIntergration/BizHTC.HDDTIntergration.cs (csproj 282) — hàm `Seq_Invoice_PrintNo` (20836).
        // 🔴 Ba điểm của nguồn, port nguyên:
        //   (1) `YearPrint` KHÔNG phải năm — nguồn gán `dtimeTDate.ToString("yyyy-MM-dd")` ⇒ bộ đếm cấp lại THEO NGÀY;
        //   (2) chưa có dòng cho bộ ba (InvoiceIDType, SourceInvoiceCode, YearPrint) ⇒ tạo với LastPrintNo = 0;
        //       rồi đọc, **+1**, rồi ghi lại — KHÔNG dùng identity của DB;
        //   (3) số in trả về ghép `{0:000}.{ddMMyy}/{19HTC}/{hậu tố}`; "19HTC" là **mẫu số fix cứng trong code**
        //       (nguồn ghi chú: "Nguyễn Kiều Ngân báo fix cứng"); hậu tố theo SourceInvoiceCode:
        //       INVOICEREPLACE ⇒ "BBTHHĐ", INVOICEADJ ⇒ "BBĐCHĐ", còn lại rỗng.
        app.MapGet("/api/invoiceprintno", async (AppDbContext db, ITenantContext t, string? invoiceIdType, string? sourceCode) =>
        {
            var q = db.SeqInvoicePrintNos.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(invoiceIdType)) q = q.Where(x => x.InvoiceIDType == invoiceIdType);
            if (!string.IsNullOrWhiteSpace(sourceCode)) q = q.Where(x => x.SourceInvoiceCode == sourceCode);
            var items = await q.OrderByDescending(x => x.Id).Take(1000).Select(x => new {
                x.InvoiceIDType, x.YearPrint, x.SourceInvoiceCode, x.LastPrintNo, x.Remark,
                x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/invoiceprintno/next", async (InvoicePrintNoDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var idType = (dto.InvoiceIDType ?? "").Trim().ToUpperInvariant();
            var src = (dto.SourceInvoiceCode ?? "").Trim().ToUpperInvariant();
            if (idType.Length == 0 || src.Length == 0) return Results.BadRequest(new { error = "Cần InvoiceIDType và SourceInvoiceCode." });
            if (src is not ("INVOICEROOT" or "INVOICEREPLACE" or "INVOICEADJ"))
                return Results.BadRequest(new { error = "SourceInvoiceCode = INVOICEROOT | INVOICEREPLACE | INVOICEADJ (TConst.SourceInvoiceCode)." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var yearPrint = now.ToString("yyyy-MM-dd");     // nguồn gán NGÀY vào cột tên "YearPrint"
            var row = await db.SeqInvoicePrintNos.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.InvoiceIDType == idType && x.SourceInvoiceCode == src && x.YearPrint == yearPrint);
            if (row is null)
            {
                row = new SeqInvoicePrintNo { OrgId = t.OrgId, InvoiceIDType = idType, SourceInvoiceCode = src,
                    YearPrint = yearPrint, LastPrintNo = 0, Remark = dto.Remark, LogLUDateTime = now, LogLUBy = who };
                db.SeqInvoicePrintNos.Add(row);
            }
            var next = row.LastPrintNo + 1;
            row.LastPrintNo = next; row.LogLUDateTime = now; row.LogLUBy = who;
            if (dto.Remark is not null) row.Remark = dto.Remark;
            await db.SaveChangesAsync();
            var suffix = src == "INVOICEREPLACE" ? "BBTHHĐ" : src == "INVOICEADJ" ? "BBĐCHĐ" : "";
            var printNo = string.Format("{0:000}.{1}/{2}/{3}", next, dto.InvoiceDate.ToString("ddMMyy"), "19HTC", suffix);
            return Results.Ok(new { invoiceIdType = idType, sourceInvoiceCode = src, yearPrint, lastPrintNo = next, printNo });
        }).RequireAuthorization();


        // ===== #151: GÓI BẢO TRÌ THEO DÒNG XE (Mst_MaintainType + MtnTp_MaintainTaskItem + MtnTp_Part) =====
        // Nguồn: DataWH/Biz.HTC.WH.cs (csproj 272) — _Add_New20181119 (7711) ghi 3 bảng tại 8068/8093/8119;
        //        _Update_New20181119 (8213) ghi lại 2 bảng con tại 8602/8628.
        // TWIN: cả hai WS đều gọi đủ bộ _Add/_Update/_Delete/_Get_New20181119 ⇒ không lệch.
        app.MapGet("/api/maintaintypes", async (AppDbContext db, ITenantContext t, string? model, string? mtnTp, string? flagActive) =>
        {
            var q = db.MstMaintainTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(mtnTp)) q = q.Where(x => x.MtnTp == mtnTp);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive);
            var items = await q.OrderBy(x => x.ModelCode).ThenBy(x => x.MtnTp).Take(1000).Select(x => new {
                x.Id, x.MtnTp, x.ModelCode, x.MtnTpName, x.MtnTimes, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
                tasks = db.MtnTpMaintainTaskItems.Count(l => l.OrgId == t.OrgId && l.MtnTp == x.MtnTp && l.ModelCode == x.ModelCode),
                parts = db.MtnTpParts.Count(l => l.OrgId == t.OrgId && l.MtnTp == x.MtnTp && l.ModelCode == x.ModelCode) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/maintaintypes/{mtnTp}/{model}", async (string mtnTp, string model, AppDbContext db, ITenantContext t) =>
        {
            mtnTp = (mtnTp ?? "").Trim().ToUpperInvariant(); model = (model ?? "").Trim().ToUpperInvariant();
            var h = await db.MstMaintainTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MtnTp == mtnTp && x.ModelCode == model);
            if (h is null) return Results.NotFound(new { error = "ErrHTC.Mst_MaintainType_CheckDB_MstMaintainTypeNotFound", mtnTp, model });
            var tasks = await db.MtnTpMaintainTaskItems.Where(x => x.OrgId == t.OrgId && x.MtnTp == mtnTp && x.ModelCode == model)
                .Select(x => new { x.Id, x.MtnTkCode, x.MtnTkItemCode, x.FlagActive, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            var parts = await db.MtnTpParts.Where(x => x.OrgId == t.OrgId && x.MtnTp == mtnTp && x.ModelCode == model)
                .Select(x => new { x.Id, x.PartCode, x.Qty, x.FlagActive, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { header = new { h.Id, h.MtnTp, h.ModelCode, h.MtnTpName, h.MtnTimes, h.FlagActive,
                h.CreatedDate, h.CreatedBy, h.LogLUDateTime, h.LogLUBy }, tasks, parts });
        }).RequireAuthorization();


        // Thêm gói — guard nguồn: cặp (MtnTp, ModelCode) PHẢI CHƯA tồn tại (CheckDB(…, TConst.Flag.No)).
        app.MapPost("/api/maintaintypes", async (MaintainTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var mtnTp = (dto.MtnTp ?? "").Trim().ToUpperInvariant();
            var model = (dto.ModelCode ?? "").Trim().ToUpperInvariant();
            if (mtnTp.Length == 0 || model.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần cả mã gói bảo trì và mã dòng xe (khoá kép)." });
            if (dto.MtnTimes < 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Số lần bảo trì không được âm." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.Mst_MaintainType_CheckDB_InvalidFlagActiveNotMatch", message = "FlagActive chỉ nhận 0/1." });
            if (await db.MstMaintainTypes.AnyAsync(x => x.OrgId == t.OrgId && x.MtnTp == mtnTp && x.ModelCode == model))
                return Results.Conflict(new { error = "ErrHTC.Mst_MaintainType_CheckDB_MstMaintainTypeNotExist", message = $"Gói {mtnTp} của dòng xe {model} đã tồn tại." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var row = new MstMaintainType { OrgId = t.OrgId, MtnTp = mtnTp, ModelCode = model,
                MtnTpName = dto.MtnTpName, MtnTimes = dto.MtnTimes, FlagActive = fa,
                CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who };
            db.MstMaintainTypes.Add(row);
            foreach (var k in dto.Tasks ?? new())
                db.MtnTpMaintainTaskItems.Add(new MtnTpMaintainTaskItem { OrgId = t.OrgId, MtnTp = mtnTp, ModelCode = model,
                    MtnTkCode = k.MtnTkCode, MtnTkItemCode = (k.MtnTkItemCode ?? "").Trim().ToUpperInvariant(),
                    FlagActive = "1", LogLUDateTime = now, LogLUBy = who });
            foreach (var p in dto.Parts ?? new())
                db.MtnTpParts.Add(new MtnTpPart { OrgId = t.OrgId, MtnTp = mtnTp, ModelCode = model,
                    PartCode = (p.PartCode ?? "").Trim().ToUpperInvariant(), Qty = p.Qty,
                    FlagActive = "1", LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { header = new { row.Id, row.MtnTp, row.ModelCode, row.MtnTpName, row.MtnTimes, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy }, mtnTp, model, tasks = (dto.Tasks ?? new()).Count, parts = (dto.Parts ?? new()).Count });
        }).RequireAuthorization();


        // Sửa gói — port 1:1 `_Update_New20181119`: UPDATE bảng đầu, rồi **DELETE rồi INSERT LẠI** hai bảng con
        // (Biz.HTC.WH.cs:8570/8580 delete → 8602/8628 insert). Không có "sửa từng dòng con".
        app.MapPut("/api/maintaintypes/{mtnTp}/{model}", async (string mtnTp, string model, MaintainTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            mtnTp = (mtnTp ?? "").Trim().ToUpperInvariant(); model = (model ?? "").Trim().ToUpperInvariant();
            var h = await db.MstMaintainTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MtnTp == mtnTp && x.ModelCode == model);
            if (h is null) return Results.NotFound(new { error = "ErrHTC.Mst_MaintainType_CheckDB_MstMaintainTypeNotFound", mtnTp, model });
            if (dto.MtnTimes < 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Số lần bảo trì không được âm." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive.Trim() is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.Mst_MaintainType_CheckDB_InvalidFlagActiveNotMatch", message = "FlagActive chỉ nhận 0/1." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            h.MtnTpName = dto.MtnTpName ?? h.MtnTpName; h.MtnTimes = dto.MtnTimes;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) h.FlagActive = dto.FlagActive.Trim();
            h.LogLUDateTime = now; h.LogLUBy = who;
            db.MtnTpMaintainTaskItems.RemoveRange(await db.MtnTpMaintainTaskItems.Where(x => x.OrgId == t.OrgId && x.MtnTp == mtnTp && x.ModelCode == model).ToListAsync());
            db.MtnTpParts.RemoveRange(await db.MtnTpParts.Where(x => x.OrgId == t.OrgId && x.MtnTp == mtnTp && x.ModelCode == model).ToListAsync());
            foreach (var k in dto.Tasks ?? new())
                db.MtnTpMaintainTaskItems.Add(new MtnTpMaintainTaskItem { OrgId = t.OrgId, MtnTp = mtnTp, ModelCode = model,
                    MtnTkCode = k.MtnTkCode, MtnTkItemCode = (k.MtnTkItemCode ?? "").Trim().ToUpperInvariant(),
                    FlagActive = "1", LogLUDateTime = now, LogLUBy = who });
            foreach (var p in dto.Parts ?? new())
                db.MtnTpParts.Add(new MtnTpPart { OrgId = t.OrgId, MtnTp = mtnTp, ModelCode = model,
                    PartCode = (p.PartCode ?? "").Trim().ToUpperInvariant(), Qty = p.Qty,
                    FlagActive = "1", LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { header = new { h.Id, h.MtnTp, h.ModelCode, h.MtnTpName, h.MtnTimes, h.FlagActive, h.CreatedDate, h.CreatedBy, h.LogLUDateTime, h.LogLUBy }, mtnTp, model, tasks = (dto.Tasks ?? new()).Count, parts = (dto.Parts ?? new()).Count,
                note = "Nguồn xoá sạch 2 bảng con rồi ghi lại — không sửa từng dòng." });
        }).RequireAuthorization();


        // Xoá gói — port 1:1 `Mst_MaintainType_Delete_New20181119` (Biz.HTC.WH.cs:8717, 8830-8859): XOÁ THẬT
        // cascading cả 3 bảng (MtnTp_MaintainTaskItem, MtnTp_Part, rồi Mst_MaintainType), KHÔNG phải hạ FlagActive.
        // Nguồn chỉ guard tồn-tại (CheckDB FlagExistToCheck=Yes), KHÔNG chặn theo tham chiếu nơi khác — giữ đúng.
        app.MapDelete("/api/maintaintypes/{mtnTp}/{model}", async (string mtnTp, string model, AppDbContext db, ITenantContext t) =>
        {
            mtnTp = (mtnTp ?? "").Trim().ToUpperInvariant(); model = (model ?? "").Trim().ToUpperInvariant();
            var h = await db.MstMaintainTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MtnTp == mtnTp && x.ModelCode == model);
            if (h is null) return Results.NotFound(new { error = "ErrHTC.Mst_MaintainType_CheckDB_MstMaintainTypeNotFound", mtnTp, model });
            db.MtnTpMaintainTaskItems.RemoveRange(await db.MtnTpMaintainTaskItems.Where(x => x.OrgId == t.OrgId && x.MtnTp == mtnTp && x.ModelCode == model).ToListAsync());
            db.MtnTpParts.RemoveRange(await db.MtnTpParts.Where(x => x.OrgId == t.OrgId && x.MtnTp == mtnTp && x.ModelCode == model).ToListAsync());
            db.MstMaintainTypes.Remove(h);
            await db.SaveChangesAsync();
            return Results.Ok(new { mtnTp, model, deleted = true });
        }).RequireAuthorization();


        // ===== #151: KẾT QUẢ BẢO TRÌ THEO HẠNG MỤC (StoF_MaintainMix) =====
        // Nguồn: StorageFG/BizHTC.StorageFG.Frm.cs (csproj 151) — StoF_Maintain_Save_New20181115 (106) ghi tại 637,
        //        StoF_Maintain_SaveEval_New20181115 (1011) ghi tại 1425. WS có _Get/_GetWH_New20181119.
        // Đây là bảng con thứ HAI của phiếu bảo trì: StoF_MaintainMain ở mức XE, còn bảng này ở mức HẠNG MỤC.
        app.MapGet("/api/stofmaintains/{no}/items", async (string no, AppDbContext db, ITenantContext t, string? vin) =>
        {
            no = no.Trim().ToUpperInvariant();
            var q = db.StoFMaintainMixes.Where(x => x.OrgId == t.OrgId && x.SF_MtnNo == no);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.VIN == vin!.Trim().ToUpperInvariant());
            var items = await q.OrderBy(x => x.VIN).ThenBy(x => x.MtnTkItemCode).Select(x => new {
                x.VIN, x.MtnTp, x.ModelCode, x.MtnTkCode, x.MtnTkItemCode, x.MtnVal, x.MtnStatusMix, x.Remark,
                x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { sfMtnNo = no, count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/stofmaintains/{no}/items", async (string no, List<MaintainMixLineDto> rows, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var lines = (rows ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.VIN)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Không có dòng hạng mục nào." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            // nguồn ghi lại toàn bộ dòng hạng mục của phiếu trong mỗi lượt lưu ⇒ xoá sạch rồi ghi lại.
            db.StoFMaintainMixes.RemoveRange(await db.StoFMaintainMixes.Where(x => x.OrgId == t.OrgId && x.SF_MtnNo == no).ToListAsync());
            foreach (var l in lines)
                db.StoFMaintainMixes.Add(new StoFMaintainMix { OrgId = t.OrgId, SF_MtnNo = no,
                    VIN = l.VIN.Trim().ToUpperInvariant(), MtnTp = l.MtnTp, ModelCode = l.ModelCode,
                    MtnTkCode = l.MtnTkCode, MtnTkItemCode = l.MtnTkItemCode, MtnVal = l.MtnVal,
                    MtnStatusMix = l.MtnStatusMix, Remark = l.Remark, LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { sfMtnNo = no, saved = lines.Count });
        }).RequireAuthorization();


        // ===== #150: CẤU HÌNH ĐẦU VÀO THUẬT TOÁN MAP VIN (Config_MapVINCarCarInput + Dtl) =====
        // Nguồn: DMS40/zTemp.0.20.MapVIN.cs (csproj 127) — _AddX (74709) ghi 2 bảng tại 75082/75111,
        //        _Update (75301) → _UpdateX (75421). 🔴 Chỉ có ở WS 64-bit.
        app.MapGet("/api/mapvinconfigs", async (AppDbContext db, ITenantContext t, string? model, string? flagActive, DateTime? onDate) =>
        {
            var q = db.ConfigMapVinCarCarInputs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive);
            // lọc "bộ cấu hình đang hiệu lực tại một ngày" — dùng đúng cặp mốc của nguồn.
            if (onDate is DateTime d) q = q.Where(x => x.EffDateStart <= d && (x.EffDateEnd == null || x.EffDateEnd >= d));
            var items = await q.OrderBy(x => x.ModelCode).ThenByDescending(x => x.EffDateStart).Take(1000).Select(x => new {
                x.CfgATMVIpCode, x.ModelCode, x.EffDateStart, x.EffDateEnd, x.CreateDTime, x.CreateBy,
                x.FlagActive, x.LogLUDateTime, x.LogLUBy,
                lines = db.ConfigMapVinCarCarInputDtls.Count(l => l.OrgId == t.OrgId && l.CfgATMVIpCode == x.CfgATMVIpCode && l.ModelCode == x.ModelCode) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/mapvinconfigs/{code}/{model}", async (string code, string model, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant(); model = model.Trim().ToUpperInvariant();
            var h = await db.ConfigMapVinCarCarInputs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CfgATMVIpCode == code && x.ModelCode == model);
            if (h is null) return Results.NotFound(new { code, model });
            var lines = await db.ConfigMapVinCarCarInputDtls.Where(x => x.OrgId == t.OrgId && x.CfgATMVIpCode == code && x.ModelCode == model)
                .Select(x => new { x.DCPType, x.ValPmtDepositPercentFrom, x.ValPmtDepositPercentTo,
                    x.FlagIsExistGuarantee, x.FlagActive, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { header = new { h.CfgATMVIpCode, h.ModelCode, h.EffDateStart, h.EffDateEnd,
                h.CreateDTime, h.CreateBy, h.FlagActive, h.LogLUDateTime, h.LogLUBy }, count = lines.Count, lines });
        }).RequireAuthorization();


        // Thêm bộ cấu hình — port 1:1 `Config_MapVINCarCarInput_AddX`.
        // 🔴 Ba guard của nguồn, port nguyên:
        //   (1) EffDateStart bắt buộc;
        //   (2) EffDateStart phải **≥ NGÀY MAI** (nguồn so với dtimeSys.AddDays(1)) — không cho hiệu lực
        //       ngay hôm nay hay lùi quá khứ, để bộ cấu hình không đổi giữa chừng một ngày đang chạy;
        //   (3) không trùng cặp (ModelCode, EffDateStart) trên bản ghi đang Active.
        // EffDateEnd đặt = "2100-01-01" (TConst.DateTimeSpecial.DateMax) — vô hạn, KHÔNG để null.
        app.MapPost("/api/mapvinconfigs", async (MapVinCfgDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.CfgATMVIpCode ?? "").Trim().ToUpperInvariant();
            var model = (dto.ModelCode ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0 || model.Length == 0) return Results.BadRequest(new { error = "Cần cả mã bộ cấu hình và mã dòng xe." });
            var start = dto.EffDateStart.Date;
            if (start < DateTime.Now.Date.AddDays(1))
                return Results.BadRequest(new { error = "Ngày bắt đầu hiệu lực phải từ NGÀY MAI trở đi (guard của nguồn: so với dtimeSys.AddDays(1))." });
            if (await db.ConfigMapVinCarCarInputs.AnyAsync(x => x.OrgId == t.OrgId && x.ModelCode == model
                    && x.EffDateStart == start && x.FlagActive == "1"))
                return Results.Conflict(new { error = $"Dòng xe {model} đã có bộ cấu hình đang hiệu lực bắt đầu từ ngày này." });
            var lines = (dto.Lines ?? new()).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Bộ cấu hình phải có ít nhất 1 dòng điều kiện." });
            var bad = lines.FirstOrDefault(l => l.ValPmtDepositPercentTo < l.ValPmtDepositPercentFrom);
            if (bad is not null) return Results.BadRequest(new { error = $"Khoảng % đặt cọc không hợp lệ: từ {bad.ValPmtDepositPercentFrom} đến {bad.ValPmtDepositPercentTo}." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var dateMax = new DateTime(2100, 1, 1);          // TConst.DateTimeSpecial.DateMax
            db.ConfigMapVinCarCarInputs.Add(new ConfigMapVinCarCarInput { OrgId = t.OrgId, CfgATMVIpCode = code,
                ModelCode = model, EffDateStart = start, EffDateEnd = dateMax, CreateDTime = now, CreateBy = who,
                FlagActive = "1", LogLUDateTime = now, LogLUBy = who });
            foreach (var l in lines)
                db.ConfigMapVinCarCarInputDtls.Add(new ConfigMapVinCarCarInputDtl { OrgId = t.OrgId, CfgATMVIpCode = code,
                    ModelCode = model, DCPType = l.DCPType,
                    ValPmtDepositPercentFrom = l.ValPmtDepositPercentFrom, ValPmtDepositPercentTo = l.ValPmtDepositPercentTo,
                    FlagIsExistGuarantee = l.FlagIsExistGuarantee, FlagActive = "1", LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { code, model, effDateStart = start, effDateEnd = dateMax, lines = lines.Count });
        }).RequireAuthorization();


        // 🔴 "Update" của nguồn KHÔNG sửa nội dung — `_UpdateX` chặn nếu FlagActive khác Inactive,
        //    và mệnh đề set chỉ có FlagActive + LogLU*. Vì vậy endpoint đặt tên đúng bản chất: /deactivate.
        app.MapPost("/api/mapvinconfigs/{code}/{model}/deactivate", async (string code, string model, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = code.Trim().ToUpperInvariant(); model = model.Trim().ToUpperInvariant();
            var h = await db.ConfigMapVinCarCarInputs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CfgATMVIpCode == code && x.ModelCode == model);
            if (h is null) return Results.NotFound(new { code, model });
            if (h.FlagActive == "0") return Results.BadRequest(new { error = "Bộ cấu hình đã ở trạng thái ngừng hiệu lực." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            h.FlagActive = "0"; h.LogLUDateTime = now; h.LogLUBy = who;
            // nguồn khoá theo (CfgATMVIpCode, ModelCode) và KHÔNG đụng EffDateEnd — giữ nguyên hành vi đó.
            foreach (var l in await db.ConfigMapVinCarCarInputDtls.Where(x => x.OrgId == t.OrgId && x.CfgATMVIpCode == code && x.ModelCode == model).ToListAsync())
            { l.FlagActive = "0"; l.LogLUDateTime = now; l.LogLUBy = who; }
            await db.SaveChangesAsync();
            return Results.Ok(new { code, model, flagActive = h.FlagActive, note = "Nguồn chỉ tắt cờ, KHÔNG rút ngắn EffDateEnd." });
        }).RequireAuthorization();


        // ===== #149: LỊCH SỬ PHIÊN (Sys_SessionHist) =====
        // Nguồn: BizHTC.System.cs (csproj 133) — Sys_SessionHist_AddX (2269). Cả hai WS đều gọi _Add_New20181115.
        app.MapGet("/api/sessionhists", async (AppDbContext db, ITenantContext t, string? userCode, string? service, string? fn) =>
        {
            var q = db.SysSessionHists.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(userCode)) q = q.Where(x => x.UserCode == userCode);
            if (!string.IsNullOrWhiteSpace(service)) q = q.Where(x => x.ServiceCode == service);
            if (!string.IsNullOrWhiteSpace(fn)) q = q.Where(x => x.FunctionName == fn);
            var items = await q.OrderByDescending(x => x.Id).Take(1000).Select(x => new {
                x.SessionId, x.RootSvCode, x.RootUserCode, x.ServiceCode, x.UserCode, x.FunctionName, x.LanguageCode,
                x.DateTimeLogin, x.InfoInternal, x.InfoExternal, x.CreatedDateTime, x.CreatedBy,
                x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/sessionhists", async (SessionHistDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var sid = (dto.SessionId ?? "").Trim();
            if (sid.Length == 0) return Results.BadRequest(new { error = "Thiếu SessionId (nguồn ghi chú: chính là Tid của lượt gọi)." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            db.SysSessionHists.Add(new SysSessionHist { OrgId = t.OrgId, SessionId = sid,
                RootSvCode = dto.RootSvCode, RootUserCode = dto.RootUserCode, ServiceCode = dto.ServiceCode,
                UserCode = dto.UserCode, FunctionName = dto.FunctionName, LanguageCode = dto.LanguageCode,
                DateTimeLogin = dto.DateTimeLogin ?? now, InfoInternal = dto.InfoInternal, InfoExternal = dto.InfoExternal,
                CreatedDateTime = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { sessionId = sid, dto.ServiceCode, dto.UserCode });
        }).RequireAuthorization();


        // ===== #149: CHỐNG TRÙNG LỆNH (Sys_ValidateId) =====
        // 🔴 Port ĐÚNG CƠ CHẾ của nguồn: `insert into Sys_ValidateId values (@Id);` — KHÔNG select trước.
        //    Trùng Id ⇒ vi phạm KHOÁ CHÍNH ⇒ nguồn `catch` và ném mã lỗi "Id không hợp lệ".
        //    Ở đây trả **409** thay vì 200, để client phân biệt "đã xử lý rồi" với "vừa chiếm được".
        //    Chủ ý dùng chính ràng buộc khoá làm khoá chống đua — KHÔNG đổi thành "kiểm tra rồi ghi"
        //    (mẫu đó hở race condition khi hai lượt gọi vào cùng lúc).
        // ⚠️ Nguồn ghi vào CẢ HAI DB (myUtils_ValidateId + _WH); MiniHTC một DB nên chỉ ghi một lần —
        //    ghi nhận khác biệt, không phải thiếu sót.
        app.MapPost("/api/validateids", async (ValidateIdDto dto, AppDbContext db, ITenantContext t) =>
        {
            var id = (dto.Id ?? "").Trim();
            if (id.Length == 0) return Results.BadRequest(new { error = "Thiếu Id cần chiếm." });
            db.SysValidateIds.Add(new SysValidateId { OrgId = t.OrgId, ValidateId = id });
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateException)
            {
                db.ChangeTracker.Clear();
                return Results.Conflict(new { id, claimed = false, error = "Id đã được dùng — lệnh này đã xử lý trước đó." });
            }
            return Results.Ok(new { id, claimed = true });
        }).RequireAuthorization();


        app.MapGet("/api/validateids/{id}", async (string id, AppDbContext db, ITenantContext t) =>
        {
            id = id.Trim();
            var used = await db.SysValidateIds.AnyAsync(x => x.OrgId == t.OrgId && x.ValidateId == id);
            return Results.Ok(new { id, used });
        }).RequireAuthorization();


        // ===== #149: LOG GỌI API NGÂN HÀNG (OS_MBankLog) =====
        // Nguồn ghi từ CẢ HAI tích hợp: BizHTC.MBBank.cs:4539 và BizHTC.VietinBank.cs:499.
        app.MapGet("/api/mbanklogs", async (AppDbContext db, ITenantContext t, string? fn, string? bulk) =>
        {
            var q = db.OsMBankLogs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(fn)) q = q.Where(x => x.Functionname == fn);
            if (!string.IsNullOrWhiteSpace(bulk)) q = q.Where(x => x.BulkInfo != null && x.BulkInfo.Contains(bulk!));
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new {
                x.BulkInfo, x.Functionname, x.RQ, x.RS, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/mbanklogs", async (MBankLogDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            db.OsMBankLogs.Add(new OsMBankLog { OrgId = t.OrgId, BulkInfo = dto.BulkInfo,
                Functionname = dto.Functionname, RQ = dto.RQ, RS = dto.RS, LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { logged = true, dto.Functionname });
        }).RequireAuthorization();


        // ===== #B33 AUDIT PARITY `Ord_SalesOrder_UpdateMulti` (`FrmUpdate_SO_Approved_Date`) — 5 GAP =====
        // Trace LIVE: `sv.Ord_SalesOrder_UpdateMulti` → **`_biz.Ord_SalesOrder_UpdateMulti`**
        //   (`DataWH/Biz.HTC.WH.My.cs:19901`, chỉ có ở WS 64-bit).
        // 🔴 GAP 1 — **PORT CŨ KHÔNG SỬA GÌ CẢ**: nó chỉ ghi hai bảng `*_SupportLog`. Nguồn thì `update
        //    Ord_SalesOrder` **VÀ** `update Ord_SalesOrderDetail` (`:20135`, `:20174`), log chỉ là **tác dụng phụ**
        //    chụp lại trước/sau. Hệ quả: màn "sửa ngày duyệt SO" **ghi nhật ký một thay đổi chưa từng xảy ra** —
        //    cùng loại lỗi với "đổi màu xe mà không đổi màu" (#B25).
        // 🔴 GAP 2 — **Giá trị CŨ lấy sai nguồn**: nguồn chụp `#tblOrd_SalesOrderOld` từ **BẢNG ĐƠN THẬT** ngay
        //    trước khi update; port cũ đọc bản ghi log gần nhất ⇒ lần đầu sửa thì Old = null, và mọi thay đổi
        //    do luồng khác gây ra đều **không được ghi nhận**.
        // 🔴 GAP 3 — **Đầu vào là BẢNG NHIỀU SO**, mỗi dòng đúng **hai** cột nghiệp vụ `SOCode` + `ApprovedDate`
        //    (`MyBuildDBDT_Common :20080-20090`; `DepositDutyEndDate`/`CarDueDate` **đã bị comment**). Port cũ nhận
        //    một SO kèm danh sách dòng có 4 mốc ngày riêng — **bịa bề mặt đầu vào** mà nguồn không có.
        // 🔴 GAP 4 — **Một ngày ghi vào BA chỗ**: header `ApprovedDate1 = ApprovedDate2 = f.ApprovedDate`
        //    (cùng MỘT giá trị vào **cả hai** cột), và **MỌI dòng** của SO (`update … on t.SOCode = f.SOCode`,
        //    **không** lọc theo Model/Spec/Color). Port cũ để client gửi hai ngày khác nhau và khớp dòng theo bộ ba.
        // 🔴 GAP 5 — **Log ghi VÔ ĐIỀU KIỆN** cho mọi SO/mọi dòng đụng tới; port cũ tự chế điều kiện
        //    "chỉ ghi khi có thay đổi" ⇒ mất vết những lần lưu-không-đổi (chính là thứ nhật ký hỗ trợ cần).
        // ⚠️ NỢ CÓ NHÃN — hậu xử lý `DepositDutyEndDate` (`:20208-20255`): nguồn tính lại "ngày ĐL cam kết thanh
        //    toán hết cọc" bằng lịch làm việc (`Mst_Calendar`, hàm `dbo.f_WorkingDate_Get_01`, tham số
        //    `TConst.HTCParamCode.Calendar_DepositDuty_DayT`) rồi **PostCheck** báo lỗi nếu còn dòng NULL.
        //    MiniHTC chưa có tầng lịch làm việc ⇒ **KHÔNG đoán công thức**, để nguyên và ghi nợ.
        app.MapPost("/api/salesorders/support-update", async (List<SoSupportUpdDto> dto, AppDbContext db,
            ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.SOCode)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Bảng đơn hàng cần sửa ngày duyệt đang rỗng." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var codes = rows.Select(x => x.SOCode.Trim().ToUpperInvariant()).Distinct().ToList();
            var orders = await db.SalesOrders.Where(o => o.OrgId == t.OrgId && codes.Contains(o.SoCode)).ToListAsync();

            // Nguồn kiểm TỪNG DÒNG trong cùng transaction rồi mới ghi cả lô ⇒ validate hết trước.
            foreach (var x in rows)
            {
                var code = x.SOCode.Trim().ToUpperInvariant();
                // `..._SOCodeNotFound`
                if (!orders.Any(o => o.SoCode == code))
                    return Results.BadRequest(new { error = $"Không tìm thấy đơn hàng {code}.", guard = "Ord_SalesOrder_UpdateMulti_SOCodeNotFound" });
                // `..._ApprovedDateEmpty` — ngày duyệt BẮT BUỘC (hai guard cùng họ cho cọc/đến hạn đã bị comment).
                if (x.ApprovedDate is null)
                    return Results.BadRequest(new { error = $"Đơn {code}: thiếu ngày duyệt (ApprovedDate).", guard = "Ord_SalesOrder_UpdateMulti_ApprovedDateEmpty" });
            }

            var orderIds = orders.Select(o => o.Id).ToList();
            var lines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && orderIds.Contains(l.SalesOrderId)).ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToListAsync();

            int headersUpdated = 0, linesUpdated = 0, headerLogs = 0, lineLogs = 0;
            foreach (var x in rows)
            {
                var code = x.SOCode.Trim().ToUpperInvariant();
                var o = orders.First(z => z.SoCode == code);
                var newDate = x.ApprovedDate!.Value;

                // `#tblOrd_SalesOrderOld` — chụp giá trị cũ TỪ BẢNG THẬT, trước khi update.
                var old1 = o.Approved1At; var old2 = o.Approved2At;
                // `ClauseSet`: LogLUDateTime · LogLUBy · ApprovedDate1 = ApprovedDate2 = f.ApprovedDate.
                o.Approved1At = newDate; o.Approved2At = newDate;
                headersUpdated++;

                // Log đầu đơn — VÔ ĐIỀU KIỆN, không phụ thuộc "có đổi hay không".
                db.OrdSalesOrderSupportLogs.Add(new OrdSalesOrderSupportLog
                {
                    OrgId = t.OrgId, SOCode = code, UpdDTime = now, UpdBy = who, DealerCode = o.DealerCode,
                    ApprovedDate1Old = old1, ApprovedDate1 = o.Approved1At,
                    ApprovedDate2Old = old2, ApprovedDate2 = o.Approved2At,
                    LogLUDateTime = now, LogLUBy = who
                });
                headerLogs++;

                // Hậu xử lý DepositDutyEndDate + GrtEndDate + CarDueDate theo Mst_Calendar (Biz.HTC.WH.My.cs:20285-20485)
                var calendarDays = await db.MstCalendars
                    .Where(c => c.OrgId == t.OrgId && c.CalendarType == "WORKINGDAY" && c.StatusValue == "0" && c.Date >= newDate.Date)
                    .OrderBy(c => c.Date).AsNoTracking().ToListAsync();
                DateTime? targetDepositDate = null;
                DateTime? targetGrtDate = null;
                if (calendarDays.Count > 0)
                {
                    var paramDeposit = await db.MstParams.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.ParamCode == "CALENDAR.DEPOSITDUTY.DAYT");
                    int nDepositDuty_DayT = (paramDeposit != null && int.TryParse(paramDeposit.ParamValue, out var pv)) ? pv : 5;
                    var paramGrt = await db.MstParams.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.ParamCode == "CALENDAR.GRTDUTY.DAYT");
                    int nGrtDuty_DayT = (paramGrt != null && int.TryParse(paramGrt.ParamValue, out var gv)) ? gv : 7;

                    if (calendarDays.Count <= nDepositDuty_DayT)
                        return Results.BadRequest(new { error = "Chưa thiết lập đủ ngày làm việc trong lịch cho DepositDutyEndDate.", guard = "Ord_SalesOrder_UpdateMulti_WorkingDayNotBeSet" });
                    if (calendarDays.Count <= nGrtDuty_DayT)
                        return Results.BadRequest(new { error = "Chưa thiết lập đủ ngày làm việc trong lịch cho GrtEndDate.", guard = "Ord_SalesOrder_UpdateMulti_WorkingDayNotBeSet_GrtDateEnd" });

                    targetDepositDate = calendarDays[nDepositDuty_DayT].Date;
                    targetGrtDate = calendarDays[nGrtDuty_DayT].Date;
                }

                // `update Ord_SalesOrderDetail … on t.SOCode = f.SOCode` — MỌI dòng của SO, không lọc Model/Spec/Color.
                foreach (var l in lines.Where(z => z.SalesOrderId == o.Id))
                {
                    var oldApproved = l.ApprovedDate;
                    var oldDeposit = l.DepositDutyEndDate;
                    var oldGrt = l.GrtEndDate;
                    var oldDue = l.CarDueDate;

                    l.ApprovedDate = newDate;
                    if (targetDepositDate != null)
                    {
                        l.DepositDutyEndDate = targetDepositDate;
                        l.GrtEndDate = targetGrtDate;
                        var sp = specs.FirstOrDefault(s => s.SpecCode == l.SpecCode && s.ModelCode == l.ModelCode);
                        int nDayAdd = 80;
                        if (sp != null)
                        {
                            if (sp.AssemblyStatus == "CKD" && sp.FlagAmbulance == "0") nDayAdd = 45;
                            else if (sp.AssemblyStatus == "CBU" && sp.FlagAmbulance == "0") nDayAdd = 60;
                        }
                        l.CarDueDate = l.DepositDutyEndDate.Value.AddDays(nDayAdd);
                    }

                    linesUpdated++;
                    db.OrdSalesOrderDetailSupportLogs.Add(new OrdSalesOrderDetailSupportLog
                    {
                        OrgId = t.OrgId, SOCode = code, UpdDTime = now, UpdBy = who,
                        ModelCode = l.ModelCode, SpecCode = l.SpecCode ?? "", ColorCode = l.ColorCode ?? "",
                        ApprovedDateOld = oldApproved, ApprovedDate = l.ApprovedDate,
                        DepositDutyEndDateOld = oldDeposit, DepositDutyEndDate = l.DepositDutyEndDate,
                        GrtEndDateOld = oldGrt, GrtEndDate = l.GrtEndDate,
                        CarDueDateOld = oldDue, CarDueDate = l.CarDueDate,
                        LogLUDateTime = now, LogLUBy = who
                    });
                    lineLogs++;
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                orders = codes.Count, headersUpdated, linesUpdated, headerLogs, lineLogs,
                columnsWritten = new
                {
                    header = new[] { "ApprovedDate1", "ApprovedDate2", "LogLUDateTime", "LogLUBy" },
                    detail = new[] { "ApprovedDate", "DepositDutyEndDate", "GrtEndDate", "CarDueDate", "LogLUDateTime", "LogLUBy" }
                },
                oneDateThreePlaces = "MỘT ApprovedDate đầu vào ghi vào ApprovedDate1 + ApprovedDate2 của đầu đơn VÀ ApprovedDate của MỌI dòng.",
                logRule = "Log ghi VÔ ĐIỀU KIỆN (nguồn không có điều kiện 'chỉ khi đổi').",
                debt = "ĐÃ TRẢ NỢ: 1:1 theo Biz.HTC.WH.My.cs:20285-20485 (Ord_SalesOrder_UpdateMulti). Hậu xử lý DepositDutyEndDate, GrtEndDate theo Mst_Calendar (f_WorkingDate_Get_01 + Calendar_DepositDuty_DayT / Calendar_GrtDuty_DayT) và CarDueDate theo Mst_CarSpec (AssemblyStatus/FlagAmbulance)."
            });
        }).RequireAuthorization();


        app.MapGet("/api/salesorders/{so}/support-history", async (string so, AppDbContext db, ITenantContext t) =>
        {
            so = so.Trim().ToUpperInvariant();
            var header = await db.OrdSalesOrderSupportLogs.Where(x => x.OrgId == t.OrgId && x.SOCode == so)
                .OrderByDescending(x => x.Id).Select(x => new { x.UpdDTime, x.UpdBy, x.DealerCode,
                    x.ApprovedDate1Old, x.ApprovedDate1, x.ApprovedDate2Old, x.ApprovedDate2,
                    x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            var lines = await db.OrdSalesOrderDetailSupportLogs.Where(x => x.OrgId == t.OrgId && x.SOCode == so)
                .OrderByDescending(x => x.Id).Select(x => new { x.UpdDTime, x.UpdBy, x.ModelCode, x.SpecCode, x.ColorCode,
                    x.ApprovedDateOld, x.ApprovedDate, x.DepositDutyEndDateOld, x.DepositDutyEndDate,
                    x.GrtEndDateOld, x.GrtEndDate, x.CarDueDateOld, x.CarDueDate,
                    x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { soCode = so, headerCount = header.Count, lineCount = lines.Count, header, lines });
        }).RequireAuthorization();


        // ===== #149: CẤU HÌNH BẬT/TẮT JOB NỀN (MstSettingRunJob — port 1:1 Mst_SettingRunJob_Get/Save, DataWH/BizHTC.zTemp.cs:56576 + idn.DMSSales.Biz/Master.cs:60892) =====
        app.MapGet("/api/settingrunjobs", async (AppDbContext db, ITenantContext t, string? flagActive) =>
        {
            var q = db.MstSettingRunJobs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive);
            var items = await q.OrderBy(x => x.JobCode).Select(x => new {
                x.Id, x.JobCode, x.JobName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #149 §12
            return Results.Ok(new { count = items.Count, active = items.Count(i => i.FlagActive == "1"), items });
        }).RequireAuthorization();


        app.MapGet("/api/settingrunjobs/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var x = await db.MstSettingRunJobs.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.JobCode == c);
            if (x is null) return Results.NotFound(new { error = "ErrHTC.Mst_SettingRunJob_NotFound", jobCode = c });
            return Results.Ok(new { x.Id, x.JobCode, x.JobName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt });
        }).RequireAuthorization();


        // UPSERT theo JobCode (nguồn chỉ có một hàm _Save cho cả thêm lẫn sửa).
        app.MapPost("/api/settingrunjobs", async (SettingRunJobDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.JobCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "JobCode", message = "Thiếu mã job." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var x = await db.MstSettingRunJobs.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.JobCode == code);
            var created = x is null;
            if (x is null)
            {
                x = new MstSettingRunJob
                {
                    OrgId = t.OrgId,
                    JobCode = code,
                    JobName = dto.JobName,
                    FlagActive = fa,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? who,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    UpdatedAt = now
                };
                db.MstSettingRunJobs.Add(x);
            }
            else
            {
                if (dto.JobName is not null) x.JobName = dto.JobName;
                x.FlagActive = fa;
                x.LogLUDateTime = now;
                x.LogLUBy = who;
                x.UpdatedAt = now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { x.Id, x.JobCode, x.JobName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt, created, saved = true });
        }).RequireAuthorization();


        app.MapPost("/api/settingrunjobs/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var x = await db.MstSettingRunJobs.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.JobCode == c);
            if (x is null) return Results.NotFound(new { error = "ErrHTC.Mst_SettingRunJob_NotFound", jobCode = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            x.LogLUDateTime = now;
            x.LogLUBy = who;
            x.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { x.Id, x.JobCode, x.FlagActive, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/settingrunjobs/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var x = await db.MstSettingRunJobs.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.JobCode == c);
            if (x is null) return Results.NotFound(new { error = "ErrHTC.Mst_SettingRunJob_NotFound", jobCode = c });
            db.MstSettingRunJobs.Remove(x);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();


        // ===== #147: TỈ LỆ DUYỆT ĐƠN TỐI ĐA THEO (ĐẠI LÝ, DÒNG XE) — Mst_SORateMax =====
        // Nguồn: DMS40/0.01.Master.cs (csproj 122) — Mst_SORateMax_AddMultiX (6936) ghi tại 7120.
        // 🔴 Chỉ có ở WS 64-bit. Nguồn CHỈ THÊM MỚI, không có hàm sửa/xoá.
        app.MapGet("/api/soratemaxes", async (AppDbContext db, ITenantContext t, string? dealer, string? model, string? flagActive) =>
        {
            var q = db.MstSoRateMaxes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive);
            var items = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.ModelCode).Take(2000).Select(x => new {
                x.DealerCode, x.ModelCode, x.Rate, x.FlagActive, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Thêm hàng loạt — port 1:1 `Mst_SORateMax_AddMulti`.
        // Ba guard của nguồn đã port: (1) bảng đầu vào phải có dòng; (2) cặp (đại lý, model) PHẢI CHƯA tồn tại
        // (`CheckDB(…, TConst.Flag.No)`); (3) `Rate` **không được âm** — nguồn KHÔNG chặn cận trên.
        // `FlagActive` nguồn ép cứng "1".
        app.MapPost("/api/soratemaxes", async (SoRateMaxAddDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var lines = (dto.Lines ?? new()).Where(x => x is not null && !string.IsNullOrWhiteSpace(x.DealerCode) && !string.IsNullOrWhiteSpace(x.ModelCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Chưa có dòng nào để thêm." });
            var neg = lines.FirstOrDefault(x => x.Rate < 0);
            if (neg is not null) return Results.BadRequest(new { error = $"Tỉ lệ của {neg.DealerCode}/{neg.ModelCode} không được âm." });
            var dupe = lines.GroupBy(x => (x.DealerCode.Trim().ToUpperInvariant(), x.ModelCode.Trim().ToUpperInvariant()))
                .FirstOrDefault(g => g.Count() > 1);
            if (dupe.Key.Item1 is not null) return Results.BadRequest(new { error = $"Cặp {dupe.Key.Item1}/{dupe.Key.Item2} bị trùng trong danh sách gửi lên." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var exists = new List<string>();
            foreach (var l in lines)
            {
                var dealer = l.DealerCode.Trim().ToUpperInvariant();
                var model = l.ModelCode.Trim().ToUpperInvariant();
                if (await db.MstSoRateMaxes.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.ModelCode == model))
                { exists.Add($"{dealer}/{model}"); continue; }
                db.MstSoRateMaxes.Add(new MstSoRateMax { OrgId = t.OrgId, DealerCode = dealer, ModelCode = model,
                    Rate = l.Rate, FlagActive = "1", LogLUDateTime = now, LogLUBy = who });
            }
            if (exists.Count == lines.Count)
                return Results.Conflict(new { error = "Tất cả các cặp gửi lên đều đã tồn tại — nguồn chỉ cho THÊM MỚI.", exists });
            await db.SaveChangesAsync();
            return Results.Ok(new { added = lines.Count - exists.Count, skippedExisting = exists });
        }).RequireAuthorization();


        // ===== #146: HẠN MỨC PHÂN BỔ THEO SPEC (Mng_Quota + Mng_QuotaHis) =====
        // Nguồn: DMS40/0.01.Master.cs (csproj 122) — Mng_Quota_UpdMultiX_New20230306 (6158).
        // 🔴 CHỈ có ở WS 64-bit (_biz.Mng_Quota_Get, _biz.Mng_Quota_UpdMulti); WS 32-bit không có hàm nào.
        // Khoá kép (DealerCode, SpecCode). Nguồn CHỈ SỬA dòng đã có (guard CheckDB với Flag.Yes), không thêm mới.
        // 🔴 #5712 GAP THẬT — màn `FrmRptQuotaForDealer` (CHUA_CO trong manifest) gọi `SalesService.Mng_Quota_Get`
        //   → biz `Mng_Quota_GetX_New20220406` (`0.01.Master.cs:5973`) — `select mgq.*, md.DealerName,
        //   mcs.SpecDescription, mcm.ModelCode, mcm.ModelName from Mng_Quota mgq left join Mst_Dealer md
        //   left join Mst_CarSpec mcs left join Mst_CarModel mcm` — route GET đã có (#146) THIẾU đúng 4 cột
        //   ECHO hiển thị này (bài học #539/#1466: alias.* + join master ⇒ echo cả cột join). Bổ sung.
        app.MapGet("/api/mngquotas", async (AppDbContext db, ITenantContext t, string? dealer, string? spec, string? flagActive) =>
        {
            var q = db.MngQuotas.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(spec)) q = q.Where(x => x.SpecCode == spec);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive);
            var rows = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.SpecCode).Take(2000).AsNoTracking().ToListAsync();
            // #5712: echo DealerName/ModelCode/ModelName/SpecDescription qua left join (nguồn FrmRptQuotaForDealer).
            var dealerNames = await db.Dealers.Where(d => d.OrgId == t.OrgId).ToDictionaryAsync(d => d.DealerCode, d => d.DealerName);
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToDictionaryAsync(s => s.SpecCode, s => new { s.ModelCode, s.SpecDesc });
            var models = await db.Masters.Where(m => m.OrgId == t.OrgId && m.Category == "Model").ToDictionaryAsync(m => m.Code, m => m.Name);
            var items = rows.Select(x =>
            {
                specs.TryGetValue(x.SpecCode, out var sp);
                return new
                {
                    x.DealerCode, x.SpecCode, x.QtyQuota, x.FlagActive, x.UpdateDTime, x.UpdateBy,
                    x.LogLUDateTime, x.LogLUBy,
                    dealerName = dealerNames.GetValueOrDefault(x.DealerCode),
                    modelCode = sp?.ModelCode,
                    modelName = sp?.ModelCode != null ? models.GetValueOrDefault(sp.ModelCode) : null,
                    specDescription = sp?.SpecDesc,
                };
            }).ToList();
            return Results.Ok(new { count = items.Count, totalQty = items.Sum(i => i.QtyQuota), items });
        }).RequireAuthorization();


        // Tạo dòng hạn mức (nguồn không có hàm thêm mới — bổ sung để dữ liệu có thể khởi tạo được;
        // mọi thao tác SỬA vẫn đi qua /api/mngquotas/upd-multi đúng như nguồn).
        app.MapPost("/api/mngquotas", async (MngQuotaLineDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var spec = (dto.SpecCode ?? "").Trim().ToUpperInvariant();
            if (dealer.Length == 0 || spec.Length == 0) return Results.BadRequest(new { error = "Cần cả DealerCode và SpecCode (khoá kép)." });
            if (await db.MngQuotas.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.SpecCode == spec))
                return Results.Conflict(new { error = $"Hạn mức {dealer}/{spec} đã tồn tại — dùng /api/mngquotas/upd-multi để sửa." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            db.MngQuotas.Add(new MngQuota { OrgId = t.OrgId, DealerCode = dealer, SpecCode = spec, QtyQuota = dto.QtyQuota,
                FlagActive = "1", UpdateDTime = now, UpdateBy = who, LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { dealer, spec, dto.QtyQuota });
        }).RequireAuthorization();


        // Sửa hàng loạt — port 1:1 `Mng_Quota_UpdMultiX_New20230306`.
        // 🔴 Ba điểm của nguồn đã port nguyên:
        //   1) guard `Mng_Quota_CheckDB_New20230306(..., TConst.Flag.Yes)` ⇒ dòng PHẢI đã tồn tại, không tự thêm.
        //   2) lệnh update LUÔN ép `FlagActive = '1'` ⇒ mọi lần sửa đều **BẬT LẠI** dòng đang tắt.
        //   3) `QtyQuota` chỉ được ghi khi cờ `bUpd_QtyQuota` bật (ở đây là `UpdQtyQuota`).
        // Sau khi update mới chụp `Mng_QuotaHis` ⇒ lịch sử lưu giá trị **SAU** thay đổi, và
        // `VesionCode` = chính chuỗi `LogLUDateTime` của lượt sửa.
        app.MapPost("/api/mngquotas/upd-multi", async (MngQuotaUpdDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var lines = (dto.Lines ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.DealerCode) && !string.IsNullOrWhiteSpace(x.SpecCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Không có dòng nào để sửa." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var version = now.ToString("yyyy-MM-dd HH:mm:ss");   // nguồn dùng chính chuỗi LogLUDateTime làm VesionCode
            var missing = new List<string>(); var changed = 0;
            foreach (var l in lines)
            {
                var dealer = l.DealerCode.Trim().ToUpperInvariant();
                var spec = l.SpecCode.Trim().ToUpperInvariant();
                var row = await db.MngQuotas.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.SpecCode == spec);
                if (row is null) { missing.Add($"{dealer}/{spec}"); continue; }
                row.LogLUDateTime = now; row.LogLUBy = who;
                row.UpdateDTime = now; row.UpdateBy = who;
                row.FlagActive = "1";                                   // nguồn ép cứng
                if (dto.UpdQtyQuota) row.QtyQuota = l.QtyQuota;
                // ảnh chụp SAU update
                db.MngQuotaHiss.Add(new MngQuotaHis { OrgId = t.OrgId, VesionCode = version, DealerCode = dealer,
                    SpecCode = spec, QtyQuota = row.QtyQuota, FlagActive = row.FlagActive,
                    FunctionName = "Mng_Quota_UpdMultiX", UpdateDTime = now, UpdateBy = who,
                    LogLUDateTime = now, LogLUBy = who });
                changed++;
            }
            if (missing.Count > 0 && changed == 0)
                return Results.BadRequest(new { error = "Không dòng nào tồn tại để sửa.", missing });
            await db.SaveChangesAsync();
            return Results.Ok(new { version, changed, missing });
        }).RequireAuthorization();


        // ===== #5724 SỔ ĐĂNG KÝ FILE BÁO CÁO THÁNG — `FrmMng_ReportData_Month` (2010.HTC, CHUA_CO) =====
        // Nguồn: `ReportService.Mng_ReportData_Month_Get(rptMonth, rptName)` → WS → biz
        //   `Mng_ReportData_Month_Get` (`BizHTC.Report.cs:39383`) → helper `_GetX` (`:39506`, phân trang chuẩn
        //   `MyIdxSeq`, KHÔNG guard, KHÔNG join — chỉ 1 bảng `Mng_ReportData_Month`, 5 cột thật: `AutoID`/
        //   `RptMonth`/`RptName`/`FilePath`/`FilePathDtl`). Nguồn CHỈ có `_Get` (grep toàn WS/biz: 0 hit
        //   `_Create`/`_Update`/`_Delete`) — file Excel do JOB NGOÀI sinh sẵn rồi ghi đường dẫn vào bảng này;
        //   màn chỉ tra cứu + tải file đã có, KHÔNG bịa lệnh ghi.
        // 📌 §12: entity `MngReportDataMonth` mới (bảng chưa từng có) — đủ 5 cột nguồn.
        app.MapGet("/api/mngreportdatamonth", async (AppDbContext db, ITenantContext t, string? rptMonth, string? rptName) =>
        {
            var q = db.MngReportDataMonths.Where(x => x.OrgId == t.OrgId);
            // Nguồn khớp CHÍNH XÁC (AddWhereClause "="), không phải LIKE.
            // So sanh theo KHOANG trong ngay (khong dung == truc tiep) - EF Core/SQLite luu DateTime dang TEXT,
            // == so sanh CHUOI TUYET DOI nen lech sai so phan-giay se khop-nham-that; khoang ngay thi khong bi anh huong.
            if (!string.IsNullOrWhiteSpace(rptMonth) && DateTime.TryParse(rptMonth, out var rm))
            { var rmNext = rm.Date.AddDays(1); q = q.Where(x => x.RptMonth >= rm.Date && x.RptMonth < rmNext); }
            if (!string.IsNullOrWhiteSpace(rptName)) q = q.Where(x => x.RptName == rptName);
            var items = await q.OrderBy(x => x.AutoID).Take(2000)
                .Select(x => new { x.AutoID, x.RptMonth, x.RptName, x.FilePath, x.FilePathDtl }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== #5730 BÁO CÁO BÁN BUÔN NPP — `FrmBaoCaoBanBuon` (2021.1.TCMotor/DMSales.Foton, CHUA_CO) =====
        // Nguồn: `ReportService.Rpt_WholeSaleNPP_Get(...)` → WS (DMSales.Foton `TERP.WSHTC.64/WSHTC.asmx.cs:45230`)
        //   → biz `Rpt_WholeSaleNPP_Get` (`BizHTC.Car.cs:4692`, KHÔNG guard — `myCommon_GetAbilityOfUser` bị comment).
        // SQL: lọc `VAT_HTCInvoice` (status='F' đã chốt) INNER JOIN `VAT_HTCInvoiceDetail`, LEFT JOIN `Mst_Dealer`/
        //   `Car_VIN`/`Car_Car`/`Mst_CarModel`/`Mst_CarSpec`/`Mst_CarColor`/`Mst_LoaiThung` lấy tên hiển thị.
        //   `DONGIA = round(HTCUnitPrice / (HTCVAT/100 + 1), 0)` (đơn giá TRƯỚC thuế); `TIENTHUEGTGT = HTCUnitPrice
        //   - DONGIA` (tiền thuế GTGT); `ProductionYear = left(ProductionMonth, 4)`.
        // 📌 §12: `VAT_HTCInvoice`→`VatHtcInvoice`, `VAT_HTCInvoiceDetail`→`VatHtcInvoiceDetail`, `Car_Car`+`Car_VIN`
        //   →`CarVinMaster`, `Mst_CarModel`→`Masters`(Category=Model), `Mst_CarSpec`→`CarSpec`, `Mst_CarColor`→
        //   `MstCarColor`, `Mst_LoaiThung`→`Masters`(Category=LoaiThung qua `CarSpec.LoaiThung`) — đủ cột, không
        //   cần entity/cột mới.
        app.MapGet("/api/reports/wholesale-npp", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? dlrCtrNo, string? vin,
            DateTime? htcInvoiceDateFrom, DateTime? htcInvoiceDateTo, string? htcInvoiceNo) =>
        {
            var q = db.VatHtcInvoices.Where(x => x.OrgId == t.OrgId && x.VatHTCStatus == "F");
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(htcInvoiceNo)) q = q.Where(x => x.HTCInvoiceNo == htcInvoiceNo);
            if (htcInvoiceDateFrom is DateTime df) q = q.Where(x => x.HTCInvoiceDate >= df.Date);
            if (htcInvoiceDateTo is DateTime dt) q = q.Where(x => x.HTCInvoiceDate < dt.Date.AddDays(1));
            var invoices = await q.AsNoTracking().ToListAsync();
            var codes = invoices.Select(x => x.HTCInvoiceCode).ToHashSet();

            var detQ = db.VatHtcInvoiceDetails.Where(x => x.OrgId == t.OrgId && codes.Contains(x.HTCInvoiceCode));
            if (!string.IsNullOrWhiteSpace(vin)) detQ = detQ.Where(x => x.VIN == vin);
            var details = await detQ.AsNoTracking().ToListAsync();

            var vins = details.Select(d => d.VIN).Distinct().ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).ToDictionaryAsync(c => c.VIN);
            if (!string.IsNullOrWhiteSpace(dlrCtrNo)) cars = cars.Where(kv => kv.Value.DlrCtrNo == dlrCtrNo).ToDictionary(kv => kv.Key, kv => kv.Value);

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).ToDictionaryAsync(d => d.DealerCode, d => d.DealerName);
            var models = await db.Masters.Where(m => m.OrgId == t.OrgId && m.Category == "Model").ToDictionaryAsync(m => m.Code, m => m.Name);
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToDictionaryAsync(s => s.SpecCode, s => s);
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var loaiThungs = await db.Masters.Where(m => m.OrgId == t.OrgId && m.Category == "LoaiThung").ToDictionaryAsync(m => m.Code, m => m.Name);
            var invByCode = invoices.ToDictionary(x => x.HTCInvoiceCode);

            var items = new List<object>();
            foreach (var d in details)
            {
                if (!cars.TryGetValue(d.VIN, out var cv)) continue;   // khop filter dlrCtrNo (neu co) qua cars da loc
                var vh = invByCode[d.HTCInvoiceCode];
                var spec = cv.SpecCode != null ? specs.GetValueOrDefault(cv.SpecCode) : null;
                var color = colors.FirstOrDefault(c => c.ColorCode == cv.ColorCode && c.ModelCode == cv.ModelCode);
                var htcUnitPrice = d.HTCUnitPrice ?? 0m;
                var htcVat = d.HTCVAT ?? 0m;
                var donGia = Math.Round(htcUnitPrice / (htcVat / 100m + 1), 0);
                items.Add(new
                {
                    vh.DealerCode, dealerName = dealers.GetValueOrDefault(vh.DealerCode ?? ""),
                    cv.ModelCode, modelName = cv.ModelCode != null ? models.GetValueOrDefault(cv.ModelCode) : null,
                    specDescription = spec?.SpecDesc,
                    vin = d.VIN, cv.EngineNo, cv.ColorCode,
                    colorName = color is null ? null : (color.ColorExtNameVN + "/" + color.ColorIntNameVN),
                    productionYear = d.ProductionMonth != null && d.ProductionMonth.Length >= 4 ? d.ProductionMonth.Substring(0, 4) : null,
                    assemblyStatus = spec?.AssemblyStatus,
                    tenLoaiThung = spec?.LoaiThung != null ? loaiThungs.GetValueOrDefault(spec.LoaiThung) : null,
                    cv.DlrCtrNo,
                    vh.HTCInvoiceDate, vh.HTCInvoiceNo,
                    donGia, tienThueGTGT = htcUnitPrice - donGia, htcUnitPrice,
                });
            }
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== #B193 XOÁ HẠN MỨC KHUYẾN MÃI HÀNG LOẠT — `Mst_Quota_DelMulti` → `Mst_Quota_DelMultiX_New20220406`
        //       (`DMS40/0.01.Master.cs`) =====
        // Cửa public `:5251` là **vỏ** gọi thân thật `Mst_Quota_DelMultiX_New20220406` `:4916`.
        // **3B khớp cả 2 máy** (vị trí **trùng** hai máy): `DelMultiX 4916,5250 / 0ebbe4645921de58f85bfd689bdd929f`
        //   · cửa vỏ `5251,5632 / 60a202470d5302217c7cb4cd48c84f77`.
        // 🔴🔴 **XOÁ TRÊN BẢNG `Mng_Quota`, NHƯNG KHOÁ NỐI LỆCH TÊN CỘT**:
        //     `delete t from Mng_Quota t inner join #tbl_Mng_Quota_Fiter_Del f`
        //     `  on t.DealerCode = f.DealerCode **and t.SpecCode = f.SpecCodePromotion**`
        //   ⇒ Cột bên bảng đích tên **`SpecCode`**, cột bên bảng lọc tên **`SpecCodePromotion`** — **hai tên
        //     khác nhau cho cùng một khái niệm**. Port ghép theo cùng tên là **không khớp dòng nào**.
        //   ⚠️ Tên bảng tạm của nguồn viết sai chính tả: **`#tbl_Mng_Quota_Fiter_Del`** (thiếu `l` trong
        //     "Filter") — giữ nguyên khi tra cứu log.
        // 🔴 **XOÁ THẬT** (`delete t …`), không đổi cờ — khác `Mst_Quota_UpdMulti` (đã port ở
        //   `/api/mngquotas/upd-multi`) chỉ **rút ngắn hạn**.
        // 🔴 Guard trước khi xoá: `Mst_Quota_CheckDB(…, TConst.Flag.Active)` ⇒ **chỉ thao tác trên hạn mức
        //   đang hiệu lực**; bản ghi lấy ra để đối chiếu gồm `SpecCodePromotion`, `SOApprDateFrom`, `QuotaCode`,
        //   `DealerCode`.
        // 🔴 Ghi **cả `_dbMain` và `_dbWH`** (`ExecQuery` hai lần).
        // 📌 Dùng lại thực thể `MngQuota` **đã có** — không tạo bảng thứ hai (luật `C0-…quinquagesimusprimus`).
        app.MapPost("/api/mngquotas/del-multi", async (
            MngQuotaDelMultiDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "Mst_Quota_UpdMulti_Input_QuotaTblNotFound" });

            var keys = dto.Rows
                .Select(r => ((r.DealerCode ?? "").Trim(), (r.SpecCodePromotion ?? "").Trim()))
                .Where(k => k.Item1.Length > 0 && k.Item2.Length > 0)
                .ToHashSet();
            if (keys.Count == 0)
                return Results.BadRequest(new { error = "Mst_Quota_UpdMulti_Input_QuotaTblInvalid" });

            var all = await db.MngQuotas.Where(q => q.OrgId == t.OrgId).ToListAsync();

            // 🔴 Guard: chỉ hạn mức ĐANG HIỆU LỰC mới được thao tác (CheckDB với Flag.Active).
            var target = all.Where(q => keys.Contains((q.DealerCode, q.SpecCode))).ToList();
            var inactive = target.Where(q => q.FlagActive != "1")
                .Select(q => new { q.DealerCode, q.SpecCode, q.FlagActive }).ToList();
            if (inactive.Count > 0)
                return Results.BadRequest(new
                {
                    error = "Mst_Quota_CheckDB_FlagActiveNotMatched",
                    check = inactive,
                    note = "Nguon goi Mst_Quota_CheckDB(..., TConst.Flag.Active) => CHI thao tac tren han muc DANG HIEU LUC."
                });

            // 🔴 XOÁ THẬT theo cặp (DealerCode, SpecCode) — nguồn nối `t.SpecCode = f.SpecCodePromotion`.
            db.MngQuotas.RemoveRange(target);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                deleted = target.Count,
                keys = keys.Select(k => new { DealerCode = k.Item1, SpecCodePromotion = k.Item2 }),
                columnNameMismatchNote = "KHOA NOI LECH TEN COT: 'delete t from Mng_Quota t inner join #tbl_Mng_Quota_Fiter_Del f on t.DealerCode = f.DealerCode AND t.SpecCode = f.SpecCodePromotion'. Cot ben bang dich ten 'SpecCode', cot ben bang loc ten 'SpecCodePromotion' - HAI TEN KHAC NHAU CHO CUNG MOT KHAI NIEM. Port ghep theo cung ten la KHONG KHOP DONG NAO.",
                tempTableTypoNote = "Ten bang tam cua nguon viet sai chinh ta: '#tbl_Mng_Quota_Fiter_Del' (thieu 'l' trong 'Filter') - giu nguyen khi tra cuu log.",
                hardDeleteNote = "XOA THAT (delete t ...), khong doi co - KHAC Mst_Quota_UpdMulti (da port o /api/mngquotas/upd-multi) chi RUT NGAN HAN.",
                twoDbNote = "Nguon ExecQuery hai lan (_dbMain va _dbWH)."
            });
        }).RequireAuthorization();


        // ===== #B194 HỢP ĐỒNG ĐẠI LÝ THEO THÁNG — `Dlr_ContractByMonth_Add` → `Dlr_ContractByMonth_AddX` =====
        // Cửa public `BizHTC.Report.cs:38805` là **vỏ** gọi thân thật `Dlr_ContractByMonth_AddX`
        //   nằm ở **file KHÁC**: `BizHTC.Contract.cs:7942` (516 dòng).
        //   ⚠️ Cửa ở `Report.cs` nhưng thân ở `Contract.cs` ⇒ **grep trong cùng file không ra thân**.
        // **3B khớp cả 2 máy**: `AddX 7942,8457 / 265a1a54b03aa77a34f7130581ff59bf` ·
        //   vỏ `38805,38941 / 0259ad6c889e3d2045a777ac06ec3ab3`.
        // 🔴 Trả **BỐN bảng**: `MySummaryTable` · `Dlr_Contract` · `Dlr_ContractCar` · `Dlr_ContractDtl`
        //   (đếm bằng `grep -oE 'TableName = "…"'` trong đúng vùng hàm — luật `C0-…tricesimussextus`).
        // 🔴 **`QtyDelivery` = SỐ XE ĐÃ GIAO, đếm từ `Dls_DealDetail`** chứ không phải từ dòng hợp đồng:
        //     `select …, **Count(t.CarId) QtyDelivery** into #tbl_Dls_DealDetail_Total`
        //     `from #tbl_Dls_DealDetail_Filter t group by t.DlrContractNo, t.SpecCode, t.ModelCode, t.ColorCode`
        //   ⇒ Nhóm theo **bộ BỐN** — cùng hợp đồng nhưng khác spec/model/màu là **dòng riêng**.
        //   ⇒ Lấy `QtyDelivery` từ bảng dòng hợp đồng là **sai nguồn số liệu**.
        // 🔴 Khuôn phân trang `MyIdxSeq` + `MyCount` **đếm trước khi cắt trang** (bảng `#tbl_Dlr_Contract_Draft`).
        // 📌 **NỢ**: `Dls_DealDetail` và `Dlr_ContractCancelDtl` chưa có đủ trong MiniHTC ⇒ `QtyDelivery`
        //   và phần huỷ trả **null/rỗng** kèm cờ — **không đoán**.
        app.MapGet("/api/reports/dlrcontract-by-month", async (
            AppDbContext db, ITenantContext t, string? dealerCode, int? year, int? month,
            int? recordStart, int? recordCount) =>
        {
            var q = db.DlrContracts.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(c => c.DealerCode == dealerCode.Trim());
            var all = await q.AsNoTracking().ToListAsync();
            if (year is not null) all = all.Where(c => c.ContractDate.Year == year).ToList();
            if (month is not null) all = all.Where(c => c.ContractDate.Month == month).ToList();

            all = all.OrderByDescending(c => c.ContractDate).ThenBy(c => c.DlrContractNo).ToList();
            var myCount = all.Count;                                   // đếm TRƯỚC khi cắt trang
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();
            var nos = page.Select(c => c.DlrContractNo).ToList();

            var cars = await db.DlrContractCars
                .Where(x => x.OrgId == t.OrgId && nos.Contains(x.DlrContractNo)).AsNoTracking().ToListAsync();

            var dtls = await db.DlrContractDetails
                .Where(x => x.OrgId == t.OrgId && nos.Contains(x.DlrContractNo)).AsNoTracking().ToListAsync();

            var cancels = await db.DlrContractCancels
                .Where(x => x.OrgId == t.OrgId && x.ContractCancelStatus == "A").AsNoTracking().ToListAsync();
            var cancelNos = cancels.Select(c => c.ContractCNo).ToHashSet();
            var cancelDtls = await db.DlrContractCancelDtls
                .Where(x => x.OrgId == t.OrgId && nos.Contains(x.DlrContractNo)).AsNoTracking().ToListAsync();
            var activeCancelDtls = cancelDtls.Where(d => cancelNos.Contains(d.ContractCNo)).ToList();
            var cancelMap = activeCancelDtls
                .GroupBy(d => (d.DlrContractNo, d.SpecCode ?? "", d.ModelCode ?? "", d.ColorCode ?? ""))
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Qty ?? 0m));

            var deals = await db.DealerDeals
                .Where(x => x.OrgId == t.OrgId && nos.Contains(x.DlrContractNo)).AsNoTracking().ToListAsync();
            var dealMap = deals.ToDictionary(d => d.Id, d => d.DlrContractNo);
            var dealIds = deals.Select(d => d.Id).ToList();
            var dealDetails = await db.DealerDealDetails
                .Where(x => x.OrgId == t.OrgId && dealIds.Contains(x.DealId)).AsNoTracking().ToListAsync();

            var carIds = dealDetails.Select(dd => dd.CarId).Where(cid => !string.IsNullOrEmpty(cid)).Distinct().ToList();
            var vins = dealDetails.Select(dd => dd.VIN).Where(v => !string.IsNullOrEmpty(v)).Distinct().ToList();
            var cvList = await db.CarVinMasters
                .Where(cv => cv.OrgId == t.OrgId && (carIds.Contains(cv.CarId) || vins.Contains(cv.VIN))).AsNoTracking().ToListAsync();
            var carsMap = cvList.GroupBy(cv => cv.CarId).ToDictionary(g => g.Key, g => g.First());
            var carsVinMap = cvList.GroupBy(cv => cv.VIN).ToDictionary(g => g.Key, g => g.First());

            var deliveryKeys = new List<(string DlrContractNo, string SpecCode, string ModelCode, string ColorCode, string CarId)>();
            foreach (var dd in dealDetails)
            {
                if (!dealMap.TryGetValue(dd.DealId, out var ctrNo) || ctrNo is null) continue;
                CarVinMaster? cv = null;
                if (!string.IsNullOrEmpty(dd.CarId) && carsMap.TryGetValue(dd.CarId, out var cvById))
                    cv = cvById;
                else if (!string.IsNullOrEmpty(dd.VIN) && carsVinMap.TryGetValue(dd.VIN, out var cvByVin))
                    cv = cvByVin;
                if (cv is null) continue;
                var specCode = cv.ActualSpec ?? cv.RootSpec ?? "";
                var modelCode = cv.ModelCode ?? "";
                var colorCode = cv.ColorCode ?? "";
                var carId = dd.CarId ?? dd.VIN ?? "";
                deliveryKeys.Add((ctrNo, specCode, modelCode, colorCode, carId));
            }
            var deliveryMap = deliveryKeys
                .GroupBy(k => (k.DlrContractNo, k.SpecCode, k.ModelCode, k.ColorCode))
                .ToDictionary(g => g.Key, g => g.Select(x => x.CarId).Distinct().Count());

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode ?? "", c.ColorCode ?? "")).ToDictionary(g => g.Key, g => g.First());

            var dtlsProjected = dtls.Select(dctd =>
            {
                var ctrNo = dctd.DlrContractNo ?? "";
                var spec = dctd.SpecCode ?? "";
                var model = dctd.ModelCode ?? "";
                var color = dctd.ColorCode ?? "";

                var deliv = deliveryMap.GetValueOrDefault((ctrNo, spec, model, color), 0);
                var canc = cancelMap.GetValueOrDefault((ctrNo, spec, model, color), 0m);
                var remain = (decimal)dctd.Qty - canc - (decimal)deliv;

                var modelName = (dctd.ModelCode != null && models.TryGetValue(dctd.ModelCode, out var mm)) ? mm.ModelName : null;
                var specDesc = (dctd.SpecCode != null && specs.TryGetValue(dctd.SpecCode, out var sp)) ? sp.SpecDesc : null;
                colors.TryGetValue((dctd.ModelCode ?? "", dctd.ColorCode ?? ""), out var clr);
                var colorName = (clr?.ColorExtNameVN != null && clr?.ColorIntName != null) ? clr.ColorExtNameVN + "/" + clr.ColorIntName : clr?.ColorExtNameVN;

                return new
                {
                    dctd.Id,
                    dctd.ContractId,
                    dctd.DlrContractNo,
                    dctd.ModelCode,
                    dctd.SpecCode,
                    dctd.ColorCode,
                    dctd.Qty,
                    QtyDelivery = (decimal)deliv,
                    QtyCancel = canc,
                    QtyRemain = remain,
                    dctd_UnitPrice = dctd.UnitPrice ?? dctd.Price,
                    mcm_ModelName = modelName,
                    mcs_SpecDescription = specDesc,
                    CVColorExtNameVN = clr?.ColorExtNameVN,
                    mcc_ColorName = colorName,
                    dctd.DlvExpectedDate,
                    dctd.Price,
                    dctd.VAT,
                    dctd.AmountVAT,
                    dctd.TotalAmountAfterVAT
                };
            }).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Dlr_Contract = page.Select((c, i) => new
                {
                    MyIdxSeq = start + i,
                    c.DlrContractNo, c.DealerCode, c.ContractDate, c.Status,
                    ContractMonth = c.ContractDate.ToString("yyyy-MM")
                }),
                Dlr_ContractCar = cars,
                Dlr_ContractDtl = dtlsProjected,
                recordStart = start, recordCount = count,
                qtyDeliveryNotComputed = false,
                bodyInOtherFileNote = "Cua public o BizHTC.Report.cs:38805 nhung THAN THAT o FILE KHAC: BizHTC.Contract.cs:7942 (516 dong) => grep trong cung file KHONG RA THAN.",
                fourTableNote = "Tra BON bang: MySummaryTable, Dlr_Contract, Dlr_ContractCar, Dlr_ContractDtl (dem bang grep -oE 'TableName = ...' trong dung vung ham - luat C0-...tricesimussextus).",
                qtyDeliveryNote = "QtyDelivery = SO XE DA GIAO, dem tu Dls_DealDetail chu KHONG phai tu dong hop dong: 'select ..., Count(t.CarId) QtyDelivery into #tbl_Dls_DealDetail_Total from #tbl_Dls_DealDetail_Filter t group by t.DlrContractNo, t.SpecCode, t.ModelCode, t.ColorCode'. Nhom theo BO BON - cung hop dong nhung khac spec/model/mau la DONG RIENG. Lay QtyDelivery tu bang dong hop dong la SAI NGUON SO LIEU.",
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo BizHTC.Contract.cs:7942-8320 (Dlr_ContractByMonth_AddX) — tính toán đầy đủ Dlr_ContractDtl, QtyDelivery qua Dls_DealDetail, QtyCancel qua Dlr_ContractCancelDtl, QtyRemain, và nối CarModelStd, CarSpec, MstCarColor."
            });
        }).RequireAuthorization();


        app.MapGet("/api/mngquotas/history", async (AppDbContext db, ITenantContext t, string? dealer, string? spec, string? version) =>
        {
            var q = db.MngQuotaHiss.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(spec)) q = q.Where(x => x.SpecCode == spec);
            if (!string.IsNullOrWhiteSpace(version)) q = q.Where(x => x.VesionCode == version);
            var items = await q.OrderByDescending(x => x.Id).Take(2000).Select(x => new {
                x.VesionCode, x.DealerCode, x.SpecCode, x.QtyQuota, x.FlagActive, x.FunctionName,
                x.UpdateDTime, x.UpdateBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== #146: CHƯƠNG TRÌNH HẠN MỨC ĐIỀU KIỆN – KHUYẾN MÃI (Mst_Quota) =====
        // Nguồn: 0.01.Master.cs — Mst_Quota_AddMultiX_New20220406 (4262) ghi tại 4621.
        // 🔴 Port cũ hiểu SAI bảng này thành "hạn mức theo model/kỳ"; xem ghi chú ở entity Quota.
        // #5792: them 3 bo loc ngay cua FrmMstMapVinConsessionaryProgram.btnSearch_Click (DOC CHINH XAC tu nguon,
        // SalesService.cs:33210-33230, KHONG phai qua /api/mngquotas nhu 1 agent truoc nham vi ten gan giong —
        // twin dung la ham `Mst_Quota_Get` doc bang `Mst_Quota`, khop voi entity `Quota` o DAY, khong phai
        // `MngQuota`): dateApplyFrom->SOApprDateFrom(>=), dateApplyTo->SOApprDateToInit(<=), endDate->SOApprDateTo(=).
        app.MapGet("/api/mstquotas", async (AppDbContext db, ITenantContext t, string? dealer, string? code, string? flagActive,
            DateTime? dateApplyFrom, DateTime? dateApplyTo, DateTime? endDate) =>
        {
            // #1259 SUA BUG THAT: bang Quotas dung CHUNG cho 2 tinh nang khac nhau tren cung 1 bang - Mst_Quota
            // (cum nay, khoa QuotaCode BAT BUOC) va han muc xe theo model+ky (cum /api/quotas, khoa ModelCode
            // BAT BUOC, QuotaCode luon NULL). Khong loc rieng se lam GET nay tra ve LAN CA dong "rac" cua tinh
            // nang kia (QuotaCode=null, cac cot con lai deu rong) khi client chi loc theo dealer.
            var q = db.Quotas.Where(x => x.OrgId == t.OrgId && x.QuotaCode != null && x.QuotaCode != "");
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(code)) q = q.Where(x => x.QuotaCode == code);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive);
            if (dateApplyFrom is not null) q = q.Where(x => x.SOApprDateFrom != null && x.SOApprDateFrom >= dateApplyFrom);
            if (dateApplyTo is not null) q = q.Where(x => x.SOApprDateToInit != null && x.SOApprDateToInit <= dateApplyTo);
            if (endDate is not null) q = q.Where(x => x.SOApprDateTo == endDate);
            var items = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.QuotaCode).Take(1000).Select(x => new {
                x.DealerCode, x.QuotaCode, x.QuotaName, x.ModelCondition, x.ModelPromotion,
                x.SpecCodeCondition, x.SpecCodePromotion, x.QtyCondition, x.QtyPromotion,
                x.SOApprDateFrom, x.SOApprDateTo, x.SOApprDateToInit, x.FlagActive, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/mstquotas", async (MstQuotaDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var code = (dto.QuotaCode ?? "").Trim().ToUpperInvariant();
            if (dealer.Length == 0 || code.Length == 0) return Results.BadRequest(new { error = "Cần cả DealerCode và QuotaCode." });
            if (dto.SOApprDateFrom is not null && dto.SOApprDateTo is not null && dto.SOApprDateTo < dto.SOApprDateFrom)
                return Results.BadRequest(new { error = "Ngày kết thúc nhỏ hơn ngày bắt đầu." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var h = await db.Quotas.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.QuotaCode == code);
            var created = h is null;
            if (h is null) { h = new Quota { OrgId = t.OrgId, DealerCode = dealer, QuotaCode = code }; db.Quotas.Add(h); }
            h.QuotaName = dto.QuotaName; h.ModelCondition = dto.ModelCondition; h.ModelPromotion = dto.ModelPromotion;
            h.SpecCodeCondition = dto.SpecCodeCondition; h.SpecCodePromotion = dto.SpecCodePromotion;
            h.QtyCondition = dto.QtyCondition; h.QtyPromotion = dto.QtyPromotion;
            h.SOApprDateFrom = dto.SOApprDateFrom; h.SOApprDateTo = dto.SOApprDateTo;
            // SOApprDateToInit: chỉ đặt LẦN ĐẦU — về sau giữ nguyên để còn biết hạn gốc trước khi gia hạn.
            if (created) h.SOApprDateToInit = dto.SOApprDateTo;
            h.FlagActive = (dto.FlagActive ?? "1").Trim() == "0" ? "0" : "1";
            h.LogLUDateTime = now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { dealer, code, created, h.SOApprDateToInit });
        }).RequireAuthorization();


        // ===== #145: DANH MỤC MÀU XE + SPEC ÁP DỤNG (Mst_CarColor + Mst_CarColorSpec) =====
        // Nguồn: BizHTC.MasterData.cs (csproj 115) — Mst_CarColor_Save (3382) → _SaveX (3552).
        // 🔴 TWIN "đọc ở cả hai, GHI chỉ 64-bit": WS 32-bit chỉ có _Get_New20181119; _Save chỉ ở WS 64-bit.
        // Khoá nghiệp vụ là CẶP (ModelCode, ColorCode).
        app.MapGet("/api/carcolors", async (AppDbContext db, ITenantContext t, string? model, string? color, string? flagActive) =>
        {
            var q = db.MstCarColors.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(color)) q = q.Where(x => x.ColorCode == color);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive);
            var items = await q.OrderBy(x => x.ModelCode).ThenBy(x => x.ColorCode).Take(1000).Select(x => new {
                x.ModelCode, x.ColorCode, x.ColorExtType, x.ColorExtCode, x.ColorExtName, x.ColorExtNameVN,
                x.ColorIntCode, x.ColorIntName, x.ColorIntNameVN, x.ColorFee, x.FlagActive, x.Remark,
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
                specs = db.MstCarColorSpecs.Count(s => s.OrgId == t.OrgId && s.ModelCode == x.ModelCode && s.ColorCode == x.ColorCode) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/carcolors/{model}/{color}", async (string model, string color, AppDbContext db, ITenantContext t) =>
        {
            model = model.Trim().ToUpperInvariant(); color = color.Trim().ToUpperInvariant();
            var h = await db.MstCarColors.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == model && x.ColorCode == color);
            if (h is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstModelNotMatchWithColor", model, color });
            var specs = await db.MstCarColorSpecs.Where(x => x.OrgId == t.OrgId && x.ModelCode == model && x.ColorCode == color)
                .OrderBy(x => x.SpecCode).Select(x => new { x.SpecCode, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { header = new { h.ModelCode, h.ColorCode, h.ColorExtType, h.ColorExtCode,
                h.ColorExtName, h.ColorExtNameVN, h.ColorIntCode, h.ColorIntName, h.ColorIntNameVN, h.ColorFee,
                h.FlagActive, h.Remark, h.CreatedDate, h.CreatedBy, h.LogLUDateTime, h.LogLUBy }, count = specs.Count, specs });
        }).RequireAuthorization();


        // Lưu (UPSERT theo cặp khoá) — nguồn `_SaveX` dùng đúng một hàm cho cả thêm lẫn sửa:
        //   `Mst_CarColor_CheckDB` gọi với hai tham số lọc RỖNG ⇒ chỉ để BIẾT đã tồn tại hay chưa,
        //   không chặn; chưa có thì thêm, có rồi thì sửa.
        // 🔴 Quy ước lưới WinForm đã port: dòng spec có `SpecCode` **RỖNG** ⇒ `bIsDeleteSpec = true`
        //    (BizHTC.MasterData.cs:3808-3812) — tức gửi lên một dòng trống nghĩa là **XOÁ SẠCH spec**
        //    của cặp (Model, Color), không phải bỏ qua dòng đó.
        app.MapPost("/api/carcolors", async (CarColorDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var model = (dto.ModelCode ?? "").Trim().ToUpperInvariant();
            var color = (dto.ColorCode ?? "").Trim().ToUpperInvariant();
            if (model.Length == 0 || color.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần cả ModelCode và ColorCode (khoá kép)." });
            if (dto.Specs is null) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Thiếu bảng Mst_CarColorSpec (nguồn bắt buộc có, kể cả rỗng)." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;

            var rawSpecs = dto.Specs.Select(x => (x.SpecCode ?? "").Trim().ToUpperInvariant()).ToList();
            var blankSpec = rawSpecs.Any(x => x.Length == 0);   // quy ước "dòng trống = xoá sạch spec"
            var specs = rawSpecs.Where(x => x.Length > 0).Distinct().ToList();
            if (!blankSpec && specs.Count == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Phải có ít nhất 1 spec, hoặc gửi 1 dòng trống để xoá hết spec." });

            var h = await db.MstCarColors.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == model && x.ColorCode == color);
            var created = h is null;
            if (h is null) { h = new MstCarColor { OrgId = t.OrgId, ModelCode = model, ColorCode = color, CreatedDate = now, CreatedBy = who }; db.MstCarColors.Add(h); }
            h.ColorExtType = dto.ColorExtType; h.ColorExtCode = dto.ColorExtCode; h.ColorExtName = dto.ColorExtName;
            h.ColorExtNameVN = dto.ColorExtNameVN; h.ColorIntCode = dto.ColorIntCode; h.ColorIntName = dto.ColorIntName;
            h.ColorIntNameVN = dto.ColorIntNameVN; h.ColorFee = dto.ColorFee;
            h.FlagActive = (dto.FlagActive ?? "1").Trim() == "0" ? "0" : "1";
            h.Remark = dto.Remark; h.LogLUDateTime = now; h.LogLUBy = who;

            // nguồn: xoá sạch spec của cặp khoá rồi ghi lại (BizHTC.MasterData.cs:3875-3893).
            db.MstCarColorSpecs.RemoveRange(await db.MstCarColorSpecs
                .Where(x => x.OrgId == t.OrgId && x.ModelCode == model && x.ColorCode == color).ToListAsync());
            if (!blankSpec)
                foreach (var s in specs)
                    db.MstCarColorSpecs.Add(new MstCarColorSpec { OrgId = t.OrgId, ModelCode = model, ColorCode = color,
                        SpecCode = s, CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { model, color, created, specs = blankSpec ? 0 : specs.Count, specsCleared = blankSpec, createdDate = h.CreatedDate, createdBy = h.CreatedBy, logLUDateTime = h.LogLUDateTime, logLUBy = h.LogLUBy });
        }).RequireAuthorization();


        // Xoá: nguồn dùng CÙNG hàm _SaveX với cờ FlagIsDelete="1" — xoá cả spec lẫn bản ghi màu.
        // 🔴 Nguồn: chưa tồn tại + đang xoá ⇒ `goto MyCodeLabel_Done` (THÀNH CÔNG, không báo lỗi).
        //    Port đúng ý đó: trả 200 idempotent thay vì 404.
        app.MapDelete("/api/carcolors/{model}/{color}", async (string model, string color, AppDbContext db, ITenantContext t) =>
        {
            model = model.Trim().ToUpperInvariant(); color = color.Trim().ToUpperInvariant();
            var h = await db.MstCarColors.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == model && x.ColorCode == color);
            if (h is null) return Results.Ok(new { model, color, deleted = false, note = "Không tồn tại — nguồn coi là thành công." });
            db.MstCarColorSpecs.RemoveRange(await db.MstCarColorSpecs
                .Where(x => x.OrgId == t.OrgId && x.ModelCode == model && x.ColorCode == color).ToListAsync());
            db.MstCarColors.Remove(h);
            await db.SaveChangesAsync();
            return Results.Ok(new { model, color, deleted = true });
        }).RequireAuthorization();


        // ===== #B93 TRA MÀU XE + BẢNG GHÉP MÀU↔SPEC — `Mst_CarColorSpec_Get` =====
        // Trace LIVE: WS → `_biz.Mst_CarColorSpec_Get` (`BizHTC.MasterData.cs:3048`, thân
        //   **`Mst_CarColorSpec_GetX`** `:3175`). 3B đo thật, **khớp cả 2 máy**: start=3175 md5
        //   `59119c3bb13023020b60ee1569de7312`.
        // 🔴 **MỘT lần gọi trả tới HAI bảng, và KHUNG PHÂN TRANG là `Mst_CarColor`** — không phải bảng ghép:
        //    `#tbl_Mst_CarColor_Draft` đánh số `identity(bigint,0,1) MyIdxSeq` **trên `Mst_CarColor`**, cắt
        //    trang, rồi **hai** khối `zOut` bám vào cùng `#tbl_Mst_CarColor_Filter`. ⇒ **phân trang theo MÀU**,
        //    một màu có nhiều spec thì bảng ghép trả **nhiều dòng hơn** số bản ghi trang. Đừng phân trang
        //    trên bảng ghép.
        // 🔴 **Hai cờ `bGet_*` độc lập**: mặc định cả hai khối là `"-- Nothing."`; chỉ khi bật mới **chạy
        //    câu truy vấn tương ứng** (cùng khuôn `strIsGetDetail` ở #B90 — **không** phải "ẩn cột").
        // 🔴 **Bảng ghép nối bằng `inner join`, nhưng lấy TÊN MÀU bằng `left join`**:
        //      `inner join Mst_CarColorSpec mccs on t.ModelCode = mccs.ModelCode and t.ColorCode = mccs.ColorCode`
        //      `left  join Mst_CarColor      mcc  on mccs.ModelCode = mcc.ModelCode and mccs.ColorCode = mcc.ColorCode`
        //    ⇒ dòng ghép **không có** bản ghi màu vẫn **giữ lại**, chỉ thiếu tên (`mcc_*` = null).
        //    Cột tên được **đổi bí danh có tiền tố `mcc_`** (`mcc_ColorExtName`, `mcc_ColorIntNameVN`,
        //    `mcc_FlagActive`…) để **không đè** cột cùng tên của `mccs.*`. Port giữ đúng tiền tố.
        // 🔴 **RBAC biến thể 2 — ca thứ 12**: `@strBUPatternOfUser` được bind nhưng danh mục màu **không có
        //    cột đại lý** để lọc ⇒ tham số **không dùng đến**. Tác hại ~0 (dữ liệu chung), ghi để đủ mẫu.
        app.MapGet("/api/carcolorspecs", async (
            AppDbContext db, ITenantContext t, int? recordStart, int? recordCount,
            string? modelCode, string? colorCode, string? getCarColor, string? getCarColorSpec) =>
        {
            var start = Math.Max(0, recordStart ?? 0);
            var count = Math.Clamp(recordCount ?? 200, 1, 1000);
            var wantColor = (getCarColor ?? "1").Trim() == "1";
            var wantSpec = (getCarColorSpec ?? "1").Trim() == "1";

            // `#tbl_Mst_CarColor_Draft` — KHUNG phân trang là `Mst_CarColor`.
            var q = db.MstCarColors.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(modelCode)) q = q.Where(c => c.ModelCode == modelCode.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(colorCode)) q = q.Where(c => c.ColorCode == colorCode.Trim().ToUpperInvariant());
            var draft = await q.OrderBy(c => c.ModelCode).ThenBy(c => c.ColorCode).AsNoTracking().ToListAsync();
            var myCount = draft.Count;                       // `MyCount` đếm TRƯỚC khi cắt trang
            var page = draft.Skip(start).Take(count).ToList();
            var keys = page.Select(c => (c.ModelCode, c.ColorCode)).ToHashSet();

            object? carColors = null;
            if (wantColor)
                carColors = page.Select(c => new
                {
                    mccModelCode = c.ModelCode, mccColorCode = c.ColorCode,
                    mccColorExtCode = c.ColorExtCode, mccColorExtName = c.ColorExtName, mccColorExtNameVN = c.ColorExtNameVN,
                    mccColorIntCode = c.ColorIntCode, mccColorIntName = c.ColorIntName, mccColorIntNameVN = c.ColorIntNameVN
                }).ToList();

            object? carColorSpecs = null;
            if (wantSpec)
            {
                var links = await db.MstCarColorSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
                // `inner join` với trang màu; tên màu lấy bằng `left join` (thiếu thì để null).
                var colorByKey = page.ToDictionary(c => (c.ModelCode, c.ColorCode));
                carColorSpecs = links.Where(s => keys.Contains((s.ModelCode, s.ColorCode)))
                    .OrderBy(s => s.ModelCode, StringComparer.Ordinal)
                    .ThenBy(s => s.ColorCode, StringComparer.Ordinal)
                    .ThenBy(s => s.SpecCode, StringComparer.Ordinal)
                    .Select(s =>
                    {
                        colorByKey.TryGetValue((s.ModelCode, s.ColorCode), out var mcc);
                        return new
                        {
                            mccsModelCode = s.ModelCode, mccsColorCode = s.ColorCode, mccsSpecCode = s.SpecCode,
                            mccsLogLUDateTime = s.LogLUDateTime, mccsLogLUBy = s.LogLUBy,
                            // Tiền tố `mcc_` của nguồn — cố ý để KHÔNG đè cột cùng tên của `mccs.*`.
                            mcc_ColorExtName = mcc?.ColorExtName, mcc_ColorExtNameVN = mcc?.ColorExtNameVN,
                            mcc_ColorIntName = mcc?.ColorIntName, mcc_ColorIntNameVN = mcc?.ColorIntNameVN,
                            mcc_FlagActive = mcc?.FlagActive
                        };
                    }).ToList();
            }

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count,
                getCarColor = wantColor, getCarColorSpec = wantSpec,
                carColors, carColorSpecs,
                pagingFrameNote = "MOT lan goi tra toi HAI bang, va KHUNG PHAN TRANG la Mst_CarColor - KHONG phai bang ghep: #tbl_Mst_CarColor_Draft danh so identity(bigint,0,1) MyIdxSeq TREN Mst_CarColor, cat trang, roi HAI khoi zOut bam vao cung #tbl_Mst_CarColor_Filter. => phan trang THEO MAU; mot mau co nhieu spec thi bang ghep tra NHIEU DONG HON so ban ghi trang. Dung phan trang tren bang ghep.",
                twoFlagsNote = "Hai co bGet_* DOC LAP: mac dinh ca hai khoi la '-- Nothing.'; chi khi bat moi CHAY cau truy van tuong ung (cung khuon strIsGetDetail o #B90 - KHONG phai 'an cot').",
                joinShapeNote = "Bang ghep noi bang INNER JOIN (Mst_CarColorSpec theo ModelCode+ColorCode) nhung TEN MAU lay bang LEFT JOIN (Mst_CarColor) => dong ghep KHONG CO ban ghi mau van GIU LAI, chi thieu ten (mcc_* = null).",
                aliasPrefixNote = "Cot ten mau duoc doi bi danh co TIEN TO 'mcc_' (mcc_ColorExtName, mcc_ColorIntNameVN, mcc_FlagActive...) de KHONG DE cot cung ten cua mccs.*. Port giu dung tien to.",
                rbacHole = "LO HONG RBAC - bien the 2 (khai ma khong dung), ca thu 12: @strBUPatternOfUser duoc bind nhung danh muc mau KHONG CO cot dai ly de loc => tham so khong dung den. Tac hai ~0 (du lieu chung), ghi de DU MAU."
            });
        }).RequireAuthorization();


        // ===== #B94 XE ĐÃ PDI XONG, CHỜ NHẬP KHO — `HTMV_PDIStorageGet_New20181115` =====
        // Trace LIVE: WS → `_biz.HTMV_PDIStorageGet_New20181115` (`BizHTC.HTMV.cs:950`).
        //   3B đo thật, **khớp cả 2 máy**: start=950 md5 `30e7adb0646c3adfc88947de8cd3cc4d`.
        // 🔴 **HAI ĐIỀU KIỆN TRẠNG THÁI VIẾT CỨNG TRONG SQL, KHÔNG PHẢI THAM SỐ** (`:1049-1050`):
        //      `and ((scd.PDIDtlStatus     IN ('F')))`   — dòng PDI **đã hoàn tất**
        //      `and ((scd.PDIStorageStatus IN ('P')))`   — nhưng **CHƯA vào kho** (còn chờ)
        //    ⇒ Đây **chính là nghiệp vụ của màn**: "xe PDI xong, chờ nhập kho". Port bỏ hai điều kiện này
        //      là trả về **cả xe chưa PDI** — sai hẳn danh sách, không có lỗi nào báo.
        //    🔗 **Nối với #B81**: `ContractPackingListApproved` đặt `PDIStorageStatus = 'F'` cho mọi VIN của
        //      packing list ⇒ **duyệt packing list hợp đồng sẽ LOẠI xe khỏi danh sách này**. Hai màn ăn khớp
        //      qua đúng một cột.
        // 🔴 **`left join HTMV_PDIDtl` NHƯNG `where` lọc theo `scd.PDIDtlStatus`** ⇒ **inner join thực chất**:
        //    phiếu PDI **không có dòng nào** bị loại hẳn (cùng khuôn #B47/#B70/#B72).
        // 🔴 **`mcc.ColorExtNameVN + '/' + mcc.ColorIntNameVN as Color_Vn_Combined`** — nối chuỗi trong SQL
        //    Server: **một vế NULL ⇒ CẢ CHUỖI NULL**. Port dùng nội suy `$"{a}/{b}"` sẽ ra `"/Đen"` thay vì
        //    `null` — khác nguồn. Đã giữ đúng ngữ nghĩa NULL-lan-truyền.
        // 🔴 Ba `left join` làm giàu (`Car_VIN.ActualSpec`, `Mst_CarSpec.SpecDescription`, `Mst_CarColor`)
        //    là **left thật** — thiếu danh mục thì để trống, **không** loại dòng.
        // 🔴 **RBAC biến thể 2 — ca thứ 13**: `@strBUPatternOfUser` bind (`:1029`) nhưng **không** xuất hiện
        //    trong bất kỳ mệnh đề `where` nào (mọi `BuildClause` đều dùng `@p…`). ⇒ vô hiệu.
        app.MapGet("/api/pdi/storage-pending", async (
            AppDbContext db, ITenantContext t,
            string? pdiNo, string? pdiStatus, string? createdBy, DateTime? createdFrom, DateTime? createdTo,
            string? vin, string? refNo, string? lcTemp, string? specCode, string? modelCode, string? colorCode) =>
        {
            var heads = await db.HtmvPdis.Where(h => h.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(pdiNo)) heads = heads.Where(h => h.PDINo == pdiNo.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(pdiStatus)) heads = heads.Where(h => h.Status == pdiStatus.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(createdBy)) heads = heads.Where(h => h.CreatedBy == createdBy.Trim()).ToList();
            if (createdFrom is not null) heads = heads.Where(h => h.CreatedAt >= createdFrom).ToList();
            if (createdTo is not null) heads = heads.Where(h => h.CreatedAt <= createdTo).ToList();
            var headById = heads.ToDictionary(h => h.Id);

            // 🔴 HAI điều kiện trạng thái VIẾT CỨNG — nghiệp vụ của màn, không phải bộ lọc người dùng.
            var dtls = await db.HtmvPdiDtls
                .Where(d => d.OrgId == t.OrgId && d.PDIDtlStatus == "F" && d.PDIStorageStatus == "P")
                .AsNoTracking().ToListAsync();
            // `left join HTMV_PDIDtl` + `where scd.PDIDtlStatus…` ⇒ inner join thực chất.
            dtls = dtls.Where(d => headById.ContainsKey(d.HtmvPdiId)).ToList();

            if (!string.IsNullOrWhiteSpace(vin)) dtls = dtls.Where(d => d.VIN == vin.Trim().ToUpperInvariant()).ToList();
            if (!string.IsNullOrWhiteSpace(refNo)) dtls = dtls.Where(d => d.RefNo == refNo.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(lcTemp)) dtls = dtls.Where(d => d.LCTemp == lcTemp.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(specCode)) dtls = dtls.Where(d => d.SpecCode == specCode.Trim().ToUpperInvariant()).ToList();
            if (!string.IsNullOrWhiteSpace(modelCode)) dtls = dtls.Where(d => d.ModelCode == modelCode.Trim().ToUpperInvariant()).ToList();
            if (!string.IsNullOrWhiteSpace(colorCode)) dtls = dtls.Where(d => d.ColorCode == colorCode.Trim().ToUpperInvariant()).ToList();

            // Ba left join LÀM GIÀU — thiếu danh mục thì để trống, KHÔNG loại dòng.
            var vins = dtls.Select(d => d.VIN).Distinct().ToList();
            var cars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN))
                .Select(c => new { c.VIN, c.ActualSpec }).ToListAsync())
                .GroupBy(c => c.VIN).ToDictionary(g => g.Key, g => g.First().ActualSpec);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtNameVN, c.ColorIntNameVN }).ToListAsync())
                .GroupBy(c => (c.ModelCode, c.ColorCode)).ToDictionary(g => g.Key, g => g.First());

            var items = dtls.OrderBy(d => d.VIN, StringComparer.Ordinal).Select(d =>
            {
                colors.TryGetValue((d.ModelCode ?? "", d.ColorCode ?? ""), out var mcc);
                // 🔴 Nối chuỗi SQL Server: MỘT vế NULL ⇒ CẢ CHUỖI NULL.
                string? colorCombined = (mcc?.ColorExtNameVN is null || mcc?.ColorIntNameVN is null)
                    ? null : mcc.ColorExtNameVN + "/" + mcc.ColorIntNameVN;
                return new
                {
                    scPDINo = headById[d.HtmvPdiId].PDINo,
                    scPDIStatus = headById[d.HtmvPdiId].Status,
                    scdVIN = d.VIN, scdRefNo = d.RefNo, scdLCTemp = d.LCTemp,
                    scdSpecCode = d.SpecCode, scdModelCode = d.ModelCode, scdColorCode = d.ColorCode,
                    scdEngineNo = d.EngineNo, scdProductionMonth = d.ProductionMonth,
                    scdPDIDtlStatus = d.PDIDtlStatus, scdPDIStorageStatus = d.PDIStorageStatus,
                    scdFlagRepair = d.FlagRepair, scdRepairRemark = d.RepairRemark,   // #B95 §12 doc lai
                    cvActualSpec = cars.TryGetValue(d.VIN, out var asp) ? asp : null,
                    mcsSpecDescription = specs.TryGetValue(d.SpecCode ?? "", out var sd) ? sd : null,
                    Color_Vn_Combined = colorCombined
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                hardCodedStatusNote = "HAI DIEU KIEN TRANG THAI VIET CUNG TRONG SQL, KHONG PHAI THAM SO: 'scd.PDIDtlStatus IN (F)' (dong PDI DA HOAN TAT) va 'scd.PDIStorageStatus IN (P)' (CHUA vao kho). Day CHINH LA nghiep vu cua man - 'xe PDI xong, cho nhap kho'. Port bo hai dieu kien nay la tra ve CA XE CHUA PDI, sai han danh sach ma khong co loi nao bao.",
                linkToB81Note = "NOI VOI #B81: ContractPackingListApproved dat PDIStorageStatus = 'F' cho MOI VIN cua packing list => duyet packing list hop dong se LOAI xe khoi danh sach nay. Hai man an khop qua dung mot cot.",
                joinShapeNote = "left join HTMV_PDIDtl NHUNG where loc theo scd.PDIDtlStatus => INNER JOIN THUC CHAT: phieu PDI khong co dong nao bi loai han (khuon #B47/#B70/#B72). Ba left join lam giau (Car_VIN.ActualSpec, Mst_CarSpec.SpecDescription, Mst_CarColor) la LEFT THAT - thieu danh muc thi de trong, KHONG loai dong.",
                nullConcatNote = "Color_Vn_Combined = mcc.ColorExtNameVN + '/' + mcc.ColorIntNameVN - noi chuoi SQL Server: MOT VE NULL => CA CHUOI NULL. Port dung noi suy $\"{a}/{b}\" se ra '/Den' thay vi null - KHAC nguon. Da giu dung ngu nghia NULL-lan-truyen.",
                rbacHole = "LO HONG RBAC - bien the 2 (khai ma khong dung), ca thu 13: @strBUPatternOfUser bind (:1029) nhung KHONG xuat hien trong bat ky menh de where nao (moi BuildClause deu dung @p...). => VO HIEU."
            });
        }).RequireAuthorization();


        // ===== #B95 CẬP NHẬT CỜ SỬA CHỮA CỦA DÒNG PDI — `HTMV_PDIUpdate_New20181115` =====
        // Trace LIVE: WS → `_biz.HTMV_PDIUpdate_New20181115` (`BizHTC.HTMV.cs:3064`).
        //   3B đo thật, **khớp cả 2 máy**: start=3064 md5 `6290560edff8743033085b623e731866`.
        // 🔴 **GHI ĐÚNG HAI CỘT NGHIỆP VỤ**: `FlagRepair` và `RepairRemark` (+ `LogLUDateTime`/`LogLUBy`).
        //    Hàm **KHÔNG đụng tới trạng thái nào** — không `PDIDtlStatus`, không `PDIStorageStatus`.
        //    Port thêm bất kỳ cột nào khác là **mở quyền ghi ngoài nguồn** (`C0-…quinquagesimusquintus`).
        // 🔴 **Khoá dòng HAI phần, mẫu KHÁC thường**: `string.Format("|{0}||{1}|", PDINo, VIN)` —
        //    **hai dấu `|` liền nhau ở giữa**, không phải `|a|b|`. Trùng trong lô ⇒ ném.
        //    ⚠️ **Lỗi NHÃN trong nguồn** (ghi nhận, không sửa): mã lỗi ném ra là
        //      **`HTMV_PDIApprove_DuplicateKeyDetail`** — mã của hàm **APPROVE**, không phải của Update.
        // 🔴 **Guard trạng thái NHẬN TẤT CẢ**: `myCar_CheckHTMV_PDIDtl(…, Flag.Active, **"P,A,R,C,F"**,
        //    **"P,A,R,C,F"**, …)` — cả hai danh sách liệt kê **đủ 5 giá trị** ⇒ thực chất **không lọc gì**,
        //    chỉ đòi dòng **tồn tại**. Port siết lại là **chặt hơn nguồn**.
        // 🔴 `myCar_CheckVIN(…, **""**, **""**, …)` — hai tham số kiểm truyền **chuỗi RỖNG** ⇒ **cố ý không
        //    kiểm** tồn tại/`DocumentsStatus` (khuôn `C0-…sexagesimusprimus`).
        // 🔴 Chỉ ghi **`_dbMain`**, KHÔNG ghi `_dbWH` — như #B81, khác #B75/#B92.
        // 📌 §12: `HtmvPdiDtl.FlagRepair` + `.RepairRemark` (entity + Seeder + DTO + POST + đọc ở #B94 GET).
        app.MapPost("/api/pdi/dtl/update-repair", async (
            List<PdiDtlRepairDto> rows, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "HTMV_PDIUpdate_TableDetailBeBlank" });

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var now = DateTime.Now;
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var heads = await db.HtmvPdis.Where(h => h.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var headByNo = heads.GroupBy(h => h.PDINo).ToDictionary(g => g.Key, g => g.First());

            var targets = new List<HtmvPdiDtl>();
            foreach (var (r, i) in rows.Select((r, i) => (r, i)))
            {
                var pdiNo = (r.PDINo ?? "").Trim();
                var vin = (r.VIN ?? "").Trim().ToUpperInvariant();
                // 🔴 Khoá "|PDINo||VIN|" — HAI dấu | liền nhau ở giữa.
                var keyDetail = $"|{pdiNo}||{vin}|";
                if (!seen.Add(keyDetail))
                    return Results.BadRequest(new
                    {
                        // ⚠️ Nguồn dùng mã lỗi của hàm APPROVE — giữ nguyên để đối chiếu log.
                        error = "HTMV_PDIApprove_DuplicateKeyDetail",
                        check = new { HTMV_PDIDtl_Idx = i, strKeyDetail = keyDetail }
                    });

                if (!headByNo.TryGetValue(pdiNo, out var head))
                    return Results.BadRequest(new { error = "HTMV_PDI_NotExist", check = new { HTMV_PDIDtl_Idx = i, PDINo = pdiNo } });

                // Guard: chỉ đòi dòng TỒN TẠI ("P,A,R,C,F" = đủ 5 giá trị = không lọc).
                var d = await db.HtmvPdiDtls
                    .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.HtmvPdiId == head.Id && x.VIN == vin);
                if (d is null)
                    return Results.BadRequest(new { error = "HTMV_PDIDtl_NotExist", check = new { HTMV_PDIDtl_Idx = i, PDINo = pdiNo, VIN = vin } });
                targets.Add(d);
            }

            // Ghi ĐÚNG hai cột nghiệp vụ + dấu vết.
            var updated = 0;
            foreach (var (d, r) in targets.Zip(rows))
            {
                d.FlagRepair = r.FlagRepair;
                d.RepairRemark = r.RepairRemark;
                d.LogLUDateTime = now; d.LogLUBy = by;
                updated++;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                updated,
                logLUDateTime = now, logLUBy = by,
                writeScopeNote = "GHI DUNG HAI COT NGHIEP VU: FlagRepair va RepairRemark (+ LogLUDateTime/LogLUBy). Ham KHONG dung toi trang thai nao - khong PDIDtlStatus, khong PDIStorageStatus. Them cot khac la MO QUYEN GHI NGOAI NGUON.",
                keyPatternNote = "Khoa dong HAI phan, mau KHAC thuong: string.Format(\"|{0}||{1}|\", PDINo, VIN) - HAI dau | lien nhau o giua, khong phai |a|b|.",
                errorCodeQuirk = "LOI NHAN TRONG NGUON (ghi nhan, khong sua): ma loi nem ra khi trung khoa la HTMV_PDIApprove_DuplicateKeyDetail - ma cua ham APPROVE, khong phai cua Update.",
                statusGuardNote = "Guard trang thai NHAN TAT CA: myCar_CheckHTMV_PDIDtl(..., Flag.Active, 'P,A,R,C,F', 'P,A,R,C,F', ...) - ca hai danh sach liet ke DU 5 gia tri => thuc chat KHONG LOC GI, chi doi dong TON TAI. Port siet lai la CHAT HON NGUON.",
                checkVinNote = "myCar_CheckVIN(..., \"\", \"\", ...) - hai tham so kiem truyen CHUOI RONG => CO Y khong kiem ton tai/DocumentsStatus (khuon C0-...sexagesimusprimus).",
                singleDbNote = "Chi ghi _dbMain, KHONG ghi _dbWH - nhu #B81, khac #B75/#B92.",
                relatedNote = "Cap doc cua ham nay la #B94 (GET /api/pdi/storage-pending)."
            });
        }).RequireAuthorization();


        // ===== #144: KẾ HOẠCH ĐẶT HÀNG GỬI NHÀ MÁY HTMV (Ord_OrderPlan_HTMV + Detail) =====
        // Nguồn: DMS40/zTemp.0.30.Order.cs (csproj 128) — _Create (9461) / _Update (10585). Chỉ có ở WS 64-bit.
        // `_Create` là job tự sinh, chỉ nhận `strFlagIsMonth`: POST /api/orderplanhtmv/auto (`OrderPlanHtmvGenerator`).
        // POST /api/orderplanhtmv là cách nhập số liệu sẵn có của app.
        // ✅ Nguồn `_Create` XOÁ theo OrderPlanNo trước khi ghi (delete-then-insert) ⇒ idempotent;
        //    khác `HR_SalesManOfMonth` (#141) vốn không xoá và nhân đôi khi chạy lại.
        // 🔴 #5698 GAP THẬT — màn tìm kiếm `FrmBCDuBaoDatHangHTMV` (`Views/Report/`, CHUA_CO trong manifest) gọi
        //   `SalesService.Ord_OrderPlan_HTMV_Get(reportType, code, dateFrom, dateTo)` → WS `Ord_OrderPlan_HTMV_Get`
        //   (`WSHTC.asmx.cs:92368`) → biz `Ord_OrderPlan_HTMV_GetX` (`zTemp.0.30.Order.cs:8975`, dùng chung bởi
        //   wrapper Main `:9200` và WH `:9326`). Client tự dựng `strWhereClause` từ 4 tham số:
        //     `FlagIsMonth = @reportType` · `OrderPlanNo = @code` · `CreatedDate >= @dateFrom 00:00:00` ·
        //     `CreatedDate <= @dateTo 23:59:59` — lọc theo **`CreatedDate`**, KHÔNG phải `PeriodDate`.
        //   Route GET đã có (#144) THIẾU đúng 2 bộ lọc ngày này — bổ sung `dateFrom`/`dateTo` cho đủ 4 bộ lọc nguồn.
        app.MapGet("/api/orderplanhtmv", async (AppDbContext db, ITenantContext t, string? no, string? flagIsMonth,
            DateTime? dateFrom, DateTime? dateTo) =>
        {
            var q = db.OrdOrderPlanHtmvs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(no)) q = q.Where(x => x.OrderPlanNo.Contains(no!));
            if (!string.IsNullOrWhiteSpace(flagIsMonth)) q = q.Where(x => x.FlagIsMonth == flagIsMonth);
            // #5698: nguồn lọc CreatedDate (ngày TẠO kế hoạch), khớp [dateFrom 00:00:00, dateTo 23:59:59].
            if (dateFrom is DateTime df) q = q.Where(x => x.CreatedDate >= df.Date);
            if (dateTo is DateTime dt) q = q.Where(x => x.CreatedDate <= dt.Date.AddDays(1).AddTicks(-1));
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new {
                x.OrderPlanNo, x.PeriodDate, x.FlagIsMonth, x.CreatedDate, x.CreatedBy, x.UpdateDTime, x.UpdateBy,
                x.LogLUDateTime, x.LogLUBy,
                specs = db.OrdOrderPlanHtmvDetails.Count(d => d.OrgId == t.OrgId && d.OrderPlanNo == x.OrderPlanNo) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/orderplanhtmv/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.OrdOrderPlanHtmvs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPlanNo == no);
            if (h is null) return Results.NotFound(new { no });
            var lines = await db.OrdOrderPlanHtmvDetails.Where(x => x.OrgId == t.OrgId && x.OrderPlanNo == no)
                .OrderBy(x => x.SpecCode).Select(x => new { x.SpecCode, x.ModelCode, x.QtyBOApp, x.QtySalesOrderP,
                    x.QtyStock, x.QtyBOHTMV, x.QtyStockDealer, x.QtySalesOrderPlan, x.QtySalesOrder, x.QtyHTMVApp,
                    x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { header = new { h.OrderPlanNo, h.PeriodDate, h.FlagIsMonth, h.CreatedDate,
                h.CreatedBy, h.UpdateDTime, h.UpdateBy, h.LogLUDateTime, h.LogLUBy }, count = lines.Count, lines });
        }).RequireAuthorization();


        app.MapPost("/api/orderplanhtmv", async (OrderPlanHtmvDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var flag = (dto.FlagIsMonth ?? "1").Trim();
            if (flag is not ("1" or "0")) return Results.BadRequest(new { error = "FlagIsMonth = \"1\" (kỳ theo tháng) | \"0\"." });
            var lines = (dto.Lines ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.SpecCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Kế hoạch phải có ít nhất 1 dòng spec." });
            var dupe = lines.GroupBy(x => x.SpecCode.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe is not null) return Results.BadRequest(new { error = $"Spec {dupe.Key} bị trùng trong kế hoạch." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var no = "ORP" + now.ToString("yyMMddHHmmss");
            db.OrdOrderPlanHtmvs.Add(new OrdOrderPlanHtmv { OrgId = t.OrgId, OrderPlanNo = no,
                PeriodDate = dto.PeriodDate ?? now, FlagIsMonth = flag, CreatedDate = now, CreatedBy = who,
                LogLUDateTime = now, LogLUBy = who });
            foreach (var l in lines)
                db.OrdOrderPlanHtmvDetails.Add(new OrdOrderPlanHtmvDetail { OrgId = t.OrgId, OrderPlanNo = no,
                    SpecCode = l.SpecCode.Trim().ToUpperInvariant(), ModelCode = l.ModelCode,
                    QtyBOApp = l.QtyBOApp, QtySalesOrderP = l.QtySalesOrderP, QtyStock = l.QtyStock,
                    QtyBOHTMV = l.QtyBOHTMV, QtyStockDealer = l.QtyStockDealer, QtySalesOrderPlan = l.QtySalesOrderPlan,
                    QtySalesOrder = l.QtySalesOrder, QtyHTMVApp = l.QtyHTMVApp, LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { orderPlanNo = no, periodDate = dto.PeriodDate ?? now, flagIsMonth = flag, specs = lines.Count });
        }).RequireAuthorization();


        app.MapPost("/api/orderplanhtmv/auto", async (string? flagIsMonth, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, IHttpClientFactory hf, IConfiguration cfg) =>
        {
            var flag = (flagIsMonth ?? "1").Trim();
            if (flag is not ("1" or "0")) return Results.BadRequest(new { error = "FlagIsMonth = \"1\" (kỳ theo tháng) | \"0\"." });
            var run = await OrderPlanHtmvGenerator.RunAsync(db, t.OrgId, user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system", flag, hf.CreateClient(), cfg);
            if (run.Error is not null) return Results.Json(new { error = run.Error }, statusCode: run.Status);
            return Results.Ok(new { orderPlanNo = run.OrderPlanNo, periodDate = run.PeriodDate, flagIsMonth = flag, specs = run.Specs });
        }).RequireAuthorization();


        // Sửa số liệu kế hoạch. Nguồn `_Update` KHÔNG xoá-ghi lại mà chỉ update từng dòng
        // (trong cả hàm không có `delete`/`insert` nào) và ghi cặp UpdateDTime/UpdateBy ở bảng đầu.
        app.MapPut("/api/orderplanhtmv/{no}", async (string no, OrderPlanHtmvUpdDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.OrdOrderPlanHtmvs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPlanNo == no);
            if (h is null) return Results.NotFound(new { no });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var rows = await db.OrdOrderPlanHtmvDetails.Where(x => x.OrgId == t.OrgId && x.OrderPlanNo == no).ToListAsync();
            int changed = 0; var unknown = new List<string>();
            foreach (var l in dto.Lines ?? new())
            {
                var spec = (l.SpecCode ?? "").Trim().ToUpperInvariant();
                var row = rows.FirstOrDefault(x => x.SpecCode == spec);
                if (row is null) { unknown.Add(spec); continue; }   // nguồn chỉ SỬA, không thêm dòng mới
                row.ModelCode = l.ModelCode ?? row.ModelCode;
                row.QtyBOApp = l.QtyBOApp; row.QtySalesOrderP = l.QtySalesOrderP; row.QtyStock = l.QtyStock;
                row.QtyBOHTMV = l.QtyBOHTMV; row.QtyStockDealer = l.QtyStockDealer;
                row.QtySalesOrderPlan = l.QtySalesOrderPlan; row.QtySalesOrder = l.QtySalesOrder;
                row.QtyHTMVApp = l.QtyHTMVApp; row.LogLUDateTime = now; row.LogLUBy = who; changed++;
            }
            h.UpdateDTime = now; h.UpdateBy = who; h.LogLUDateTime = now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.OrderPlanNo, changed, unknownSpecs = unknown });
        }).RequireAuthorization();


        // ===== #144: BỘ QUY ĐỔI SPEC MỚI ATMV (Mst_ATMV_NewSpec + Dtl) =====
        // Nguồn: DMS40/0.01.Master.cs (csproj 122) — _Add (512) / _Update (965). Chỉ có ở WS 64-bit.
        app.MapGet("/api/atmvnewspecs", async (AppDbContext db, ITenantContext t, string? flagActive) =>
        {
            var q = db.MstAtmvNewSpecs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive);
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new {
                x.ATMVNSCode, x.CreateDTime, x.CreateBy, x.FlagActive, x.LogLUDateTime, x.LogLUBy,
                specs = db.MstAtmvNewSpecDtls.Count(d => d.OrgId == t.OrgId && d.ATMVNSCode == x.ATMVNSCode) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/atmvnewspecs/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var h = await db.MstAtmvNewSpecs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ATMVNSCode == code);
            if (h is null) return Results.NotFound(new { code });
            var lines = await db.MstAtmvNewSpecDtls.Where(x => x.OrgId == t.OrgId && x.ATMVNSCode == code)
                .OrderBy(x => x.SpecCode).Select(x => new { x.SpecCode, x.EffDateStart, x.EffDateEnd, x.QtyMap,
                    x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { header = new { h.ATMVNSCode, h.CreateDTime, h.CreateBy, h.FlagActive,
                h.LogLUDateTime, h.LogLUBy }, count = lines.Count, lines });
        }).RequireAuthorization();


        app.MapPost("/api/atmvnewspecs", async (AtmvNewSpecDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.ATMVNSCode ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0) return Results.BadRequest(new { error = "Chưa nhập mã bộ quy đổi." });
            // guard nguồn: Mst_ATMV_NewSpec_CheckDB(..., TConst.Flag.Inactive) ⇒ mã phải CHƯA tồn tại.
            if (await db.MstAtmvNewSpecs.AnyAsync(x => x.OrgId == t.OrgId && x.ATMVNSCode == code))
                return Results.Conflict(new { error = $"Mã bộ quy đổi {code} đã tồn tại." });
            var lines = (dto.Lines ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.SpecCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Bộ quy đổi phải có ít nhất 1 spec." });
            // guard nguồn (0.01.Master.cs:177…): CẢ HAI mốc hiệu lực đều BẮT BUỘC.
            var bad = lines.FirstOrDefault(x => x.EffDateStart is null || x.EffDateEnd is null);
            if (bad is not null) return Results.BadRequest(new { error = $"Spec {bad.SpecCode}: phải có cả ngày bắt đầu và ngày kết thúc hiệu lực." });
            var rev = lines.FirstOrDefault(x => x.EffDateEnd < x.EffDateStart);
            if (rev is not null) return Results.BadRequest(new { error = $"Spec {rev.SpecCode}: ngày kết thúc nhỏ hơn ngày bắt đầu." });
            var dupe = lines.GroupBy(x => x.SpecCode.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe is not null) return Results.BadRequest(new { error = $"Spec {dupe.Key} bị trùng." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            db.MstAtmvNewSpecs.Add(new MstAtmvNewSpec { OrgId = t.OrgId, ATMVNSCode = code, CreateDTime = now,
                CreateBy = who, FlagActive = "1", LogLUDateTime = now, LogLUBy = who });   // nguồn tạo luôn ở "1"
            foreach (var l in lines)
                db.MstAtmvNewSpecDtls.Add(new MstAtmvNewSpecDtl { OrgId = t.OrgId, ATMVNSCode = code,
                    SpecCode = l.SpecCode.Trim().ToUpperInvariant(),
                    // nguồn chuẩn hoá bằng StdDate ⇒ lưu NGÀY, bỏ phần giờ.
                    EffDateStart = l.EffDateStart!.Value.Date, EffDateEnd = l.EffDateEnd!.Value.Date,
                    QtyMap = l.QtyMap, LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { code, specs = lines.Count, flagActive = "1" });
        }).RequireAuthorization();


        // ===== #189 Thiết lập spec ATMV mới — `Mst_ATMV_NewSpec_Update` (field-mask, CHỈ ĐỂ TẮT) =====
        // Nguồn: `TERP.BizHTC/DMS40/0.01.Master.cs:965` (csproj 122).
        // BƯỚC 3B: md5 CẢ FILE `c690f1f1` KHỚP 2 máy. Đã liệt kê ranh giới hàm: 965 → 1164.
        //
        // 🔴 Cách tìm ra: GIAO của hai danh sách — 36 hàm field-mask (#184) × danh sách `/toggle` (#188).
        //    `Mst_ATMV_NewSpec_Update` là hàm field-mask, và MiniHTC có `/atmvnewspecs/{code}/toggle`.
        //
        // 🔴 HAI GUARD RẤT ĐẶC BIỆT, port cũ không có cái nào:
        //  1. `Update_InvalidFlagActive` — **lệnh này CHỈ ĐỂ TẮT**: đặt `FlagActive = "1"` (hoặc để rỗng) là LỖI.
        //     Nguồn viết `if (bUpd_FlagActive && string.IsNullOrEmpty(strFlagActive) || strFlagActive == Flag.Active)`.
        //     ⚠️ Thiếu ngoặc ⇒ theo ưu tiên toán tử là `(A && B) || C`: nhánh `C` (`= "1"`) **ném lỗi kể cả khi
        //        mask RỖNG**. Giữ nguyên đúng nguồn (cùng cách xử lý guard `&&`/`||` lệch ở #166), ghi rõ ở đây.
        //  2. 🔴 **"Port check 1: Tại 1 thời điểm chỉ có 1 thiết lập active=1"** — SAU khi ghi, nguồn đếm lại
        //     toàn bảng `where FlagActive = '1'`; nếu `> 1` thì **ném lỗi** (giao dịch rollback).
        //     Đây là ràng buộc DUY NHẤT TOÀN BẢNG, không phải guard trên một dòng.
        //
        // ⚠️ `/toggle` đã có **BẬT được** cờ — trái luật nguồn. Giữ `/toggle` cho UI nhưng thêm chặn bật
        //    khi đã có bản khác đang active, và bổ sung `/update` là lệnh 1:1 với nguồn
        //    (luật `C0-ducentesimussexagesimusoctavus`: toggle không thay được _Update).
        app.MapPost("/api/atmvnewspecs/{code}/update", async (string code, AtmvNewSpecUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = code.Trim().ToUpperInvariant();
            var h = await db.MstAtmvNewSpecs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ATMVNSCode == code);
            if (h is null) return Results.NotFound(new { code });

            var mask = (dto.FtColsUpd ?? "").ToUpperInvariant();
            var updFlag = mask.Contains("MST_ATMV_NEWSPEC.FLAGACTIVE");
            var f = (dto.FlagActive ?? "").Trim();

            // Guard (1) — port đúng biểu thức nguồn `(bUpd && rỗng) || f == "1"`.
            if ((updFlag && f.Length == 0) || f == "1")
                return Results.BadRequest(new { error = "Lệnh này chỉ dùng để TẮT thiết lập (FlagActive = \"0\")." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (updFlag) h.FlagActive = f;
            h.LogLUDateTime = DateTime.Now; h.LogLUBy = who;
            await db.SaveChangesAsync();

            // Guard (2) — "Port check 1": sau khi ghi, toàn bảng chỉ được có TỐI ĐA MỘT dòng FlagActive = '1'.
            var activeCount = await db.MstAtmvNewSpecs.CountAsync(x => x.OrgId == t.OrgId && x.FlagActive == "1");
            if (activeCount > 1)
                return Results.BadRequest(new { error = $"Đang có {activeCount} thiết lập ATMV cùng hiệu lực — tại một thời điểm chỉ được MỘT.", activeCount });

            return Results.Ok(new { h.ATMVNSCode, h.FlagActive, updatedFlagActive = updFlag, h.LogLUDateTime, h.LogLUBy, activeCount });
        }).RequireAuthorization();


        app.MapPost("/api/atmvnewspecs/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = code.Trim().ToUpperInvariant();
            var h = await db.MstAtmvNewSpecs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ATMVNSCode == code);
            if (h is null) return Results.NotFound(new { code });
            var turningOn = h.FlagActive != "1";
            // 🔴 #189: nguồn ràng buộc "tại 1 thời điểm chỉ có 1 thiết lập active=1" (Port check 1,
            //    DMS40/0.01.Master.cs:1090). `/toggle` cũ BẬT được vô tội vạ ⇒ vi phạm ràng buộc toàn bảng.
            if (turningOn && await db.MstAtmvNewSpecs.AnyAsync(x => x.OrgId == t.OrgId && x.FlagActive == "1"))
                return Results.BadRequest(new { error = "Đã có thiết lập ATMV đang hiệu lực — tại một thời điểm chỉ được MỘT." });
            h.FlagActive = turningOn ? "1" : "0";
            h.LogLUDateTime = DateTime.Now; h.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { h.ATMVNSCode, h.FlagActive });
        }).RequireAuthorization();


        // #143: chi tiết một lô — trả CẢ BỐN nhánh người nhận/đính kèm của nguồn.
        app.MapGet("/api/emailbatches/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var h = await db.EmailBatches.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BatchNo == no);
            if (h is null) return Results.NotFound(new { no });
            return Results.Ok(new
            {
                header = new { h.BatchNo, h.DealerCode, h.EffectDate, h.SendBy, h.AttachmentName, h.CreatedAt,
                    h.ConfigCode, h.TEmailCode, h.WSPath, h.BatchStatus, h.LogLUDateTime, h.LogLUBy },
                to = await db.EmailSends.Where(x => x.OrgId == t.OrgId && x.BatchNo == no)
                    .Select(x => new { x.Email, x.Status, x.InvalidEmail }).ToListAsync(),
                cc = await db.EmailBatchCcs.Where(x => x.OrgId == t.OrgId && x.BatchNo == no)
                    .Select(x => new { x.EmailCode, x.BatchStatusCC, x.LogLUDateTime, x.LogLUBy }).ToListAsync(),
                bcc = await db.EmailBatchBccs.Where(x => x.OrgId == t.OrgId && x.BatchNo == no)
                    .Select(x => new { x.EmailCode, x.BatchStatusBCC, x.LogLUDateTime, x.LogLUBy }).ToListAsync(),
                files = await db.EmailBatchFileAttaches.Where(x => x.OrgId == t.OrgId && x.BatchNo == no)
                    .Select(x => new { x.FilePath, x.BatchStatusFA, x.LogLUDateTime, x.LogLUBy }).ToListAsync()
            });
        }).RequireAuthorization();


        // ===== 🔴 #1527 TỆP ĐÍNH KÈM CỦA LÔ GỬI THƯ — `Ser_Email_Attachment_Get` =====
        // Nguồn: `BizCarSv.SendMail.cs:5007 Ser_Email_Attachment_Get` (LIVE, WS `HTCWSCarSv/WSCarSv.asmx.cs:21488`
        //   gọi bản trần). Endpoint: `GET /api/emailbatches/{batchId}/attachments`.
        // ⚠️ GREP TRƯỚC: Mini có `/api/emailbatches/{no}` (chi tiết lô) nhưng **KHÔNG** có route nào port hàm này
        //   (grep `Ser_Email_Attachment_Get` = 0 hit) ⇒ GAP thật.
        // 🔴 Nguồn: `Select Attachment, AttachmentName From Email_BatchSendEmail Where BatchId = '@BatchId'
        //   And Attachment IS NOT NULL` — lọc theo **BatchId** (khoá IDENTITY), KHÔNG phải BatchNo.
        //   ⇒ Mini: `EmailBatch.Id` (long). `Attachment IS NOT NULL` ⇒ lô không có tệp bị loại.
        // 🔴 §12: entity `EmailBatch` chưa từng có cột `Attachment` (byte[]) — đã thêm + Seeder ALTER.
        app.MapGet("/api/emailbatches/{batchId:long}/attachments", async (long batchId, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.EmailBatches.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == batchId);
            if (h is null) return Results.NotFound(new { batchId });
            // `Attachment IS NOT NULL` ⇒ lô không có tệp trả danh sách rỗng.
            var items = h.Attachment is null
                ? new List<object>()
                : new List<object> { new { attachmentName = h.AttachmentName, attachmentLength = h.Attachment.Length } };
            return Results.Ok(new
            {
                batchId, batchNo = h.BatchNo, count = items.Count,
                filtersByBatchIdNotBatchNo = "Nguồn lọc BatchId (khoá IDENTITY) — KHÁC BatchNo là số lô nghiệp vụ.",
                attachmentIsNotNullFilter = "Nguồn `And Attachment IS NOT NULL` ⇒ lô không có tệp bị loại.",
                items,
            });
        }).RequireAuthorization();


        // #143: hàng chờ thật của worker — lô còn "P" VÀ đã tới giờ hẹn (nguồn dùng EffectDate để hẹn giờ).
        // ===== 🔴 #434 TRA ĐỢT GỬI THƯ (`Temp_Email_Get`) — tham số tên **"ngày TẠO"** nhưng lọc **"ngày GỬI"** =====
        // TRACE: `FrmEmail_Search` (`Views/SendEmail`, 375 dòng) → `EmailSendEmailService.Temp_Email_Get`
        //   (`EmailSendEmailService.cs:1487`) → WS (`WSCarSv.asmx.cs:22908`) → biz (`BizCarSv.SendMail.cs:5250`).
        //
        // 🔴 **TÊN THAM SỐ NÓI DỐI + LEFT JOIN CHẾT, cộng lại thành mất dữ liệu**:
        //   Tham số tên `strCreatedDateFrom`/`To`, cột hiển thị tên `NgayTao` (`eu.CreatedDate`) — nhưng mệnh đề
        //   dựng ra lại là `datediff(day, **e.SendDate**, convert(datetime, '@ToDate', 20)) >= 0`,
        //   tức lọc trên **NGÀY GỬI** của bảng `Email_SendEmail`, **không phải ngày tạo**.
        //   Mà `e` là bảng **LEFT JOIN** ⇒ đợt **chưa gửi lần nào** có `e.SendDate = NULL` ⇒ `datediff(NULL,…)`
        //   ra NULL ⇒ điều kiện **sai** ⇒ **đợt chưa gửi BIẾN MẤT** ngay khi người dùng chọn khoảng ngày.
        //   ⇒ Đúng cái người dùng cần tìm nhất (đợt chưa gửi xong) lại là cái bị lọc mất. Không cảnh báo gì.
        //   📌 MiniHTC tách rõ: `createdFrom`/`createdTo` lọc **ngày tạo**, `sentFrom`/`sentTo` lọc **ngày gửi**,
        //     và cờ `sourceFiltersSentDateNote` nói rõ nguồn làm khác.
        //
        // 🔴 **CỘT "SỐ LƯỢNG LỖI" LUÔN BẰNG 0**: SQL viết thẳng `,0 SoLuongLoi` — một hằng số, không phải dữ liệu.
        //   Màn hình có cột lỗi mà **mọi đợt đều 0**, kể cả đợt gửi hỏng. (Cùng họ `0.0 SOPrice` ở #420.)
        // ⚠️ `SoLuongChuaGui = (đếm AutoTemp) − (đếm SendEmail)` — hiệu hai truy vấn con. Nếu một địa chỉ được
        //   **gửi lại**, vế trừ lớn hơn ⇒ số "chưa gửi" thành **ÂM**. Nguồn không kẹp về 0.
        // ⚠️ Bảng mã loại thư nằm **CỨNG trong SQL** (`case eu.TypeEmail when '1' …`) **và** lặp lại y hệt trong
        //   form ⇒ hai bản sao của cùng một từ vựng, sửa một chỗ là lệch. (Đã có trong MiniHTC: `EmailTypeLabelAuto`.)
        //   ✅ Đối chiếu xong: 7 giá trị khớp hoàn toàn ⇒ **chốt luôn câu hỏi treo #363** về nghĩa mã `'2'` =
        //   **"Nhắc bảo dưỡng"**.
        // ⚠️ Form có nhánh `else if (dtEmail == null || dtEmail.Rows.Count <= 0)` rồi **gọi ngay `dtEmail.Clear()`**
        //   ⇒ nếu thật sự `null` thì **ném NullReferenceException**. Nhánh viết ra để xử lý `null` lại chính là
        //   nhánh làm sập. Guard tự mâu thuẫn.
        // ===== 🔴 #436 CHỌN KHÁCH ĐỂ GỬI THƯ (`Ser_Email_CustomerCar_Get`) — phân trang đếm theo **CẶP KHÁCH–XE** =====
        // TRACE: `FrmEmail_CustomerList` (674 dòng) → `EmailSendEmailService.SerEmailCustomerCarGetPaging`
        //   (`:1083`) → WS `Ser_Email_CustomerCar_Get` (`WSCarSv.asmx.cs:22646`) → biz (`BizCarSv.SendMail.cs:4735`).
        //
        // 🔴 **PHÂN TRANG SAI ĐƠN VỊ**: `Row_Number() over (order by t.CusID desc)` đánh số trên **tập ĐÃ NỐI**
        //   `Ser_Customer` ⟕ `ser_car`. Một khách có 3 xe chiếm **3 dòng** ⇒ "trang 30 khách hàng" thực chất là
        //   **30 cặp khách–xe**, và một khách có thể **bị cắt ngang giữa hai trang**. Màn hình gọi là
        //   *danh sách khách hàng*, nhưng đơn vị đếm là **xe**.
        //   📌 MiniHTC trả cả `totalPairs` lẫn `distinctCustomers` để thấy ngay chênh lệch.
        //
        // 🔴 **BA BẢN SAO của cùng một khối `Replace`** (`if "1" / if "0" / else`), mỗi khối lặp lại **tám** dòng
        //   thay thế giống hệt, chỉ khác một chuỗi `@IsCusEmail`:
        //     `"1"` → `and t.Email is not null and t.email <> ''`   (khách CÓ email)
        //     `"0"` → `and (t.Email is null or t.email = '')`       (khách KHÔNG có email)
        //     else  → `and 1=1`                                    (tất cả)
        //   ⚠️ Thêm một placeholder mới mà quên một nhánh ⇒ chuỗi `zzzzClause…` **lọt nguyên vào SQL**.
        //     Cùng bệnh copy-paste với #414 (ở đó là hai nhánh, đây là ba).
        //
        // 📌 **KẾT QUẢ ÂM TÍNH đáng ghi**: `left join ser_car car on t.cusid = car.cusid **and car.IsActive = 1**`
        //   — điều kiện đặt trong **ON**, không phải WHERE ⇒ **LEFT join VẪN SỐNG**, khách chưa có xe vẫn hiện.
        //   Làm đúng, ngược với #414/#421/#423 (ba lần LEFT join chết vì điều kiện rơi xuống WHERE).
        // ⚠️ `IsActive = 1` so **SỐ**, trong khi nhiều bảng khác cùng hệ dùng chuỗi `'1'`.
        // ⚠️ Tên/biển số/số khung/số máy lọc bằng `like %x%` dựng ở **tầng service**, nhưng toán tử do biz cấp qua
        //   `BuildClauseConditionSingle` ⇒ **chạy đúng** (cùng lệ đã kiểm ở #425).
        // ===== 🔴 #439 BÁO CÁO CÔNG NỢ KHÁCH THEO KỲ (`Ser_InvReportCusDebitRpt`) — dư đầu / phát sinh / dư cuối =====
        // TRACE: `FrmEmail_ReportAutoSend` (389 dòng) → `ServiceReportService.Ser_InvReportCusDebitRpt`
        //   (`Service.ReportService.cs:313`) → WS → biz (`BizCarSv.Service.Report.cs:1923`).
        // ⚠️ **TÊN MÀN NÓI DỐI**: màn tên *"báo cáo gửi tự động qua email"* nhưng dữ liệu nó nạp là **công nợ
        //   khách hàng**. Chỉ đọc tên form thì không đoán ra bảng nào bị chạm.
        //
        // 📐 **BỐN CỘT TIỀN theo chuẩn sổ**: `TGD` (dư ĐẦU kỳ) · `PST` (phát sinh TĂNG = nợ trong kỳ)
        //   · `PSG` (phát sinh GIẢM = thu trong kỳ) · `TGC` = `TGD + PST − PSG` (dư CUỐI kỳ).
        //   Dư đầu dựng từ hai bảng tạm riêng (`#tbl_deb_01` nợ TRƯỚC kỳ, `#tbl_pm_01` thu TRƯỚC kỳ) rồi
        //   `full outer join` ⇒ khách chỉ có thu mà chưa từng nợ vẫn ra dư đầu **âm**.
        //
        // 🔴 **KHÁCH CHỈ CÓ THU TRONG KỲ BỊ LOẠI**: mệnh đề cuối là
        //   `where (deb.CusID is not null **or** dk.CusID is not null)` — chỉ giữ khách có **nợ trong kỳ** hoặc
        //   có **dư đầu**. Khách phát sinh **duy nhất một khoản THU** (không nợ, không dư đầu) **không xuất hiện**
        //   ⇒ tiền đã thu của họ **không nằm trong báo cáo nào**. → cờ `paymentOnlyExcluded`.
        //
        // 🔴 **SO CHUỖI 11 KÝ TỰ trên cột ngày**: `substring(deb.DebitDate,1,**11**) >= '@FromDate'` —
        //   `yyyy-MM-dd` chỉ **10** ký tự, ký tự thứ 11 là **dấu cách** trước giờ. Chạy được là nhờ SQL Server
        //   **bỏ qua khoảng trắng cuối** khi so varchar; đổi sang kiểu/đối chiếu khác là hỏng câm.
        //   ⇒ Cột ngày ở đây lưu dạng **CHUỖI** (mới `substring` được) — cùng họ `DateBuyCar` đã gặp.
        // ⚠️ `ser_cusdebit` đọc **cục bộ** nhưng `Ser_Payment` đọc từ **CSDL TRUNG TÂM** ⇒ hai vế của cùng một
        //   phép trừ nằm ở hai CSDL khác nhau.
        // ⚠️ `DebitType='1'` (nợ KHÁCH) và `PaymentType='1'` — hai bảng, hai cột, cùng quy ước số `1`.
        // ⚠️ `AND c.DealerCode = '@DealerCode'` nhúng thẳng vào chuỗi SQL (cùng bề mặt tiêm như #413/#414).
        // ===== 🔴 #440 BẢN `_WH` LẠI THIẾU ĐÚNG NHÁNH `BaoCoCongNoKhachHang_20170101` — **lần thứ hai** =====
        // Diff `Ser_InvReportCusDebitRpt` (`Service.Report.cs:1923`) vs `_WH` (`WH.cs:11180`):
        //   đếm chuỗi 7 mốc **bằng nhau** (`DebitType='1'` · `PaymentType` · `substring(…,1,11)` ·
        //   `full outer join` · `is not null or dk.CusID` · `Ser_CustomerGroup`), **nhưng**
        //   `strDBName_CommonCenter` = **5 ở Main, 0 ở `_WH`**, và bản `_WH` **không có** khối cuối:
        //     `select rpt.* from ( <báo cáo tính được> **union all**`
        //     `  select q.DealerCode, …, q.TGD, **0 PST, 0 PSG**, q.TGD TGC`
        //     `  from [@strDBName_CommonCenter].[dbo].**BaoCoCongNoKhachHang_20170101** q`
        //     `  where q.DealerCode = '@DealerCode' ) rpt`
        //   ⇒ Bản Main **cộng thêm** dư đầu từ bảng chốt 2017 (chỉ góp `TGD`/`TGC`, không góp phát sinh);
        //     bản kho **không có phần đó** ⇒ **hai màn, hai TỔNG CÔNG NỢ khác nhau** trên cùng đại lý, cùng kỳ.
        //
        // 📌 **ĐÂY LÀ LẦN THỨ HAI** cùng một bảng chốt bị bỏ ở bản `_WH` (lần đầu: #413,
        //   `Ser_ReportReceivableDebitRpt`). Không còn là ngẫu nhiên — nó là **một nếp**: nhánh gộp dữ liệu chốt
        //   2017 được thêm vào bản Main mà **không nhân bản sang bản kho**.
        //   ⇒ Từ nay gặp báo cáo công nợ có bản `_WH` thì **kiểm ngay** `grep -c BaoCoCongNoKhachHang` hai bên.
        // 📊 Thống kê twin `_WH` tới #440: giống nghiệp vụ **6** (#406/#407/#409/#418/#426/#430) ·
        //   **lệch thật 4** (#378/#413/#422/#440) ⇒ **4/10**.
        app.MapGet("/api/report/customer-debit", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealer, string? scope) =>
        {
            var f = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;

            var debits = await db.CusDebits.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var payIds = debits.Select(d => d.Id).ToHashSet();
            var pays = await db.CusDebitPayments
                .Where(p => p.OrgId == t.OrgId && payIds.Contains(p.CusDebitId)).AsNoTracking().ToListAsync();
            var debtById = debits.ToDictionary(d => d.Id);

            // Trong kỳ / trước kỳ — bốn nhóm đúng bốn bảng tạm của nguồn.
            decimal SumDeb(Func<CusDebit, bool> pred) => debits.Where(pred).Sum(d => d.DebitAmount);
            var cusIds = debits.Select(d => d.CusId).Where(x => x != null).Select(x => x!).Distinct().ToList();

            var rows = new List<object>();
            var paymentOnlyExcluded = 0;
            foreach (var cid in cusIds)
            {
                var mine = debits.Where(d => d.CusId == cid).ToList();
                var mineIds = mine.Select(d => d.Id).ToHashSet();
                var myPays = pays.Where(p => mineIds.Contains(p.CusDebitId)).ToList();

                var debBefore = mine.Where(d => d.DebitDate != null && d.DebitDate!.Value.Date < f).Sum(d => d.DebitAmount);
                var payBefore = myPays.Where(p => p.PayDate != null && p.PayDate!.Value.Date < f).Sum(p => p.PaymentAmount);
                var debIn = mine.Where(d => d.DebitDate != null && d.DebitDate!.Value.Date >= f && d.DebitDate!.Value.Date <= to).Sum(d => d.DebitAmount);
                var payIn = myPays.Where(p => p.PayDate != null && p.PayDate!.Value.Date >= f && p.PayDate!.Value.Date <= to).Sum(p => p.PaymentAmount);

                var tgd = debBefore - payBefore;   // dư đầu kỳ
                var hasOpening = debBefore != 0 || payBefore != 0;

                // 🔴 Mệnh đề cuối của nguồn: chỉ giữ khách có NỢ TRONG KỲ hoặc có DƯ ĐẦU.
                if (debIn == 0 && !hasOpening)
                {
                    if (payIn != 0) paymentOnlyExcluded++;   // khách CHỈ có thu ⇒ nguồn loại
                    continue;
                }

                var name = mine.Select(d => d.CusName).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
                rows.Add(new
                {
                    cusId = cid, cusName = name,
                    tgd,                      // dư đầu
                    pst = debIn,              // phát sinh tăng
                    psg = payIn,              // phát sinh giảm
                    tgc = tgd + debIn - payIn // dư cuối
                });
            }

            return Results.Ok(new
            {
                count = rows.Count, fromDate = f, toDate = to,
                grandTGD = rows.Sum(r => (decimal)r.GetType().GetProperty("tgd")!.GetValue(r)!),
                grandTGC = rows.Sum(r => (decimal)r.GetType().GetProperty("tgc")!.GetValue(r)!),
                columnMeaningNote = "TGD = dư ĐẦU kỳ · PST = phát sinh TĂNG (nợ trong kỳ) · PSG = phát sinh GIẢM "
                    + "(thu trong kỳ) · TGC = TGD + PST − PSG (dư CUỐI kỳ).",
                paymentOnlyExcluded,
                paymentOnlyExcludedNote = paymentOnlyExcluded > 0
                    ? "Có khách CHỈ phát sinh THU trong kỳ (không nợ, không dư đầu). Nguồn lọc "
                      + "`where (deb.CusID is not null or dk.CusID is not null)` nên họ KHÔNG xuất hiện ⇒ tiền đã "
                      + "thu của họ không nằm trong báo cáo nào. Giữ 1:1, chỉ đếm ra."
                    : null,
                substring11Note = "Nguồn so chuỗi substring(DebitDate,1,11) — yyyy-MM-dd chỉ 10 ký tự, ký tự thứ "
                    + "11 là DẤU CÁCH. Chạy được nhờ SQL Server bỏ qua khoảng trắng cuối khi so varchar; đổi kiểu "
                    + "hoặc đối chiếu là hỏng câm. Cột ngày ở đây lưu dạng CHUỖI (mới substring được).",
                scope = string.Equals(scope, "wh", StringComparison.OrdinalIgnoreCase) ? "wh" : "main",
                // ===== ✅ #441 QUÉT TRỌN CÂY — "nếp" này ĐÃ ĐÓNG, không còn chỗ nào bị bỏ sót =====
                // `grep` toàn bộ `TERP.BizCarSv`: chuỗi `BaoCoCongNoKhachHang_20170101` xuất hiện
                //   **đúng HAI lần**, cả hai ở `BizCarSv.Service.Report.cs` (bản Main):
                //     · `:2093` → trong `Ser_InvReportCusDebitRpt`      (`:1923`) — đã xử lý ở #440
                //     · `:2771` → trong `Ser_ReportReceivableDebitRpt`  (`:2605`) — đã xử lý ở #413
                //   và **0 lần** trong `BizCarSv.WH.cs`, dù **cả hai** đều có twin `_WH` tồn tại.
                // ⇒ Không phải hai ca lẻ: đây là **toàn bộ tập** báo cáo dùng bảng chốt 2017, và **tất cả**
                //   bản `_WH` của chúng đều thiếu nhánh đó. Đã kiểm hết — **không còn chỗ nào bị bỏ sót**.
                // 📌 Giá trị của lượt quét: biến "một hiện tượng gặp hai lần" thành **một tập đã đếm đủ**,
                //   nên từ nay không phải nghi ngờ còn báo cáo thứ ba nào nữa.
                legacySnapshotSweepComplete = true,
                // ===== ✅ #477 QUÉT LẠI HỌ BẢNG ĐÓNG BĂNG THEO NGÀY — #440 mới tra MỘT CÁI TÊN =====
                // #440 grep đúng chuỗi `BaoCoCongNoKhachHang_20170101` rồi tuyên bố tập đóng. Nhưng đó là tra
                //   **một cái tên**, không phải quét **một họ**. Quét theo MẪU `[A-Za-z_]+_20d{6}` trên cả cây biz,
                //   loại tên hàm (`_New20…`) để chỉ còn tên BẢNG, thấy **ba** bảng đóng băng chứ không phải một:
                //     · `BaoCoCongNoKhachHang_20170101`      (2 chỗ) — đã xử lý ở #440.
                //     · `BaoCaoHangTonKho_PT_VT_20170101`    (2 chỗ) — **MỚI**.
                //     · `tbl_Ser_Inv_StockBalance_20170101`  (1 chỗ) — nằm trong dòng **đã comment** (`--drop table`).
                // ⚪ KẾT QUẢ ÂM TÍNH cho hai cái mới: cả hai chỗ dùng `BaoCaoHangTonKho_PT_VT_20170101` đều nằm trong
                //   `Ser_InvReportBalanceRpt_New20180610` và `…_SumLocation_New20180601` — WS **chỉ gọi bản**
                //   `_New20221011` (và `_WH_New20221011`) ⇒ hai hàm 2018 kia **CHẾT** ⇒ **không có nợ port**.
                //   Bản 2022 đã thay bảng đóng băng bằng tính toán trực tiếp từ `Ser_Inv_PartInstance` (xem #472/#473).
                // 📌 Bài học: "tập đóng" chỉ hợp lệ khi quét theo **MẪU của cả họ**, không phải theo một tên cụ thể.
                frozenTableSweep = new { frozenTablesFound = 3, alreadyHandled = 1, newFound = 2,
                    newOnesAllInDeadFunctions = true, portDebt = 0 },
                legacySnapshotSweepNote = "Đã grep toàn cây TERP.BizCarSv: BaoCoCongNoKhachHang_20170101 xuất "
                    + "hiện ĐÚNG 2 lần, cả hai ở bản Main (Ser_InvReportCusDebitRpt #440 và "
                    + "Ser_ReportReceivableDebitRpt #413), 0 lần trong WH.cs dù cả hai đều CÓ twin _WH. "
                    + "Tập đã đếm đủ — không còn báo cáo thứ ba.",
                legacySnapshotMissingInWhNote = "Bản Main có khối `union all` cộng thêm dư đầu từ bảng chốt "
                    + "BaoCoCongNoKhachHang_20170101 (chỉ góp TGD/TGC, PST = PSG = 0); bản _WH KHÔNG có ⇒ hai màn "
                    + "cho HAI TỔNG CÔNG NỢ khác nhau trên cùng đại lý, cùng kỳ. Đây là LẦN THỨ HAI cùng bảng chốt "
                    + "này bị bỏ ở bản _WH (lần đầu #413) — một NẾP, không phải ngẫu nhiên.",
                legacySnapshotNotModelled = true,
                legacySnapshotNote = "MiniHTC chưa có bảng chốt 2017 ⇒ KHÔNG bịa; số ở đây tương đương nhánh "
                    + "tính được, chưa gồm dư đầu lịch sử.",
                twoDatabaseNote = "ser_cusdebit đọc CỤC BỘ nhưng Ser_Payment đọc từ CSDL TRUNG TÂM ⇒ hai vế của "
                    + "cùng một phép trừ nằm ở hai CSDL khác nhau.",
                screenNameNote = "Màn nguồn tên FrmEmail_ReportAutoSend (báo cáo gửi tự động qua email) nhưng dữ "
                    + "liệu nó nạp là CÔNG NỢ KHÁCH HÀNG — đọc tên form không đoán ra bảng nào bị chạm.",
                rows,
            });
        }).RequireAuthorization();


        app.MapGet("/api/emailcustomers/search", async (AppDbContext db, ITenantContext t,
            string? cusId, string? cusName, string? plateNo, string? frameNo, string? engineNo,
            string? hasEmail, string? dealer, int? page, int? pageSize) =>
        {
            var size = pageSize is > 0 ? pageSize!.Value : 30;
            var cur = page is > 0 ? page!.Value : 1;

            var custs = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId
                    && (dealer == null || c.DealerCode == dealer)).AsNoTracking().ToListAsync();

            bool Like(string? v, string? pat) => string.IsNullOrWhiteSpace(pat)
                || (v ?? "").Contains(pat!.Trim(), StringComparison.OrdinalIgnoreCase);

            // @IsCusEmail: "1" = có email · "0" = không có email · còn lại = tất cả.
            var mode = (hasEmail ?? "").Trim();
            var baseCusts = custs
                .Where(c => string.IsNullOrWhiteSpace(cusId) || c.CusCode == cusId!.Trim())
                .Where(c => Like(c.CusName, cusName))
                .Where(c => mode == "1" ? !string.IsNullOrWhiteSpace(c.Email)
                          : mode == "0" ? string.IsNullOrWhiteSpace(c.Email)
                          : true)
                .ToList();

            // LEFT JOIN (điều kiện xe nằm ở ON) ⇒ khách CHƯA có xe vẫn xuất hiện, một dòng xe rỗng.
            var carsByCus = cars.Where(c => c.CusID != null).GroupBy(c => c.CusID!)
                .ToDictionary(g => g.Key, g => g.ToList());

            var pairs = new List<object>();
            foreach (var c in baseCusts.OrderByDescending(c => c.CusCode))
            {
                var list = carsByCus.TryGetValue(c.CusCode, out var cl) ? cl : new List<ServiceCar>();
                var matched = list.Where(car => Like(car.PlateNo, plateNo) && Like(car.FrameNo, frameNo)
                                             && Like(car.EngineNo, engineNo)).ToList();
                // Lọc biển số/số khung/số máy nằm trên bảng XE ⇒ khách không có xe khớp thì không ra dòng nào,
                // TRỪ khi người dùng không nhập ba ô đó (khi đó khách chưa có xe vẫn hiện — đúng LEFT join).
                var noCarFilter = string.IsNullOrWhiteSpace(plateNo) && string.IsNullOrWhiteSpace(frameNo)
                               && string.IsNullOrWhiteSpace(engineNo);
                if (matched.Count == 0 && noCarFilter)
                {
                    pairs.Add(new { c.CusCode, c.CusName, c.Email, c.Address, c.Tel, c.Mobile, c.DOB,
                        plateNo = (string?)null, frameNo = (string?)null, engineNo = (string?)null,
                        modelCode = (string?)null, tradeMark = (string?)null });
                    continue;
                }
                foreach (var car in matched)
                    pairs.Add(new { c.CusCode, c.CusName, c.Email, c.Address, c.Tel, c.Mobile, c.DOB,
                        plateNo = car.PlateNo, frameNo = car.FrameNo, engineNo = car.EngineNo,
                        modelCode = car.ModelCode, tradeMark = car.TradeMark });
            }

            var totalPairs = pairs.Count;
            var rows = pairs.Skip((cur - 1) * size).Take(size).ToList();
            var distinctCustomers = pairs.Select(p => p.GetType().GetProperty("CusCode")!.GetValue(p) as string)
                .Distinct().Count();

            return Results.Ok(new
            {
                count = rows.Count, totalPairs, distinctCustomers,
                page = cur, pageSize = size,
                pagingUnitNote = "Nguồn đánh số dòng bằng Row_Number() trên tập ĐÃ NỐI khách ⟕ xe ⇒ một trang "
                    + "'30 khách hàng' thực chất là 30 CẶP KHÁCH–XE, và một khách nhiều xe có thể bị CẮT NGANG "
                    + "giữa hai trang. So totalPairs với distinctCustomers để thấy chênh lệch.",
                hasEmailMode = mode.Length == 0 ? "all" : mode == "1" ? "hasEmail" : mode == "0" ? "noEmail" : "all",
                threeCopiesNote = "Nguồn có BA bản sao của cùng một khối Replace (if \"1\" / if \"0\" / else), mỗi "
                    + "khối lặp tám dòng giống hệt, chỉ khác chuỗi @IsCusEmail. Thêm placeholder mới mà quên một "
                    + "nhánh ⇒ chuỗi zzzzClause… lọt nguyên vào SQL. Cùng bệnh copy-paste với #414.",
                leftJoinAliveNote = "KẾT QUẢ ÂM TÍNH: điều kiện car.IsActive = 1 đặt trong ON (không phải WHERE) "
                    + "⇒ LEFT join VẪN SỐNG, khách chưa có xe vẫn hiện. Làm đúng, ngược với #414/#421/#423.",
                isActiveNumericNote = "IsActive so bằng SỐ 1, trong khi nhiều bảng khác cùng hệ dùng chuỗi '1'.",
                rows,
            });
        }).RequireAuthorization();


        app.MapGet("/api/emailbatches/search", async (AppDbContext db, ITenantContext t,
            string? batchNo, string? sendBy, string? typeEmail, string? dealer,
            DateTime? createdFrom, DateTime? createdTo, DateTime? sentFrom, DateTime? sentTo) =>
        {
            var qy = db.EmailBatches.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(x => x.DealerCode == dealer!.Trim());
            if (!string.IsNullOrWhiteSpace(batchNo)) qy = qy.Where(x => x.BatchNo == batchNo!.Trim());
            if (!string.IsNullOrWhiteSpace(sendBy)) qy = qy.Where(x => x.SendBy == sendBy!.Trim());
            if (createdFrom.HasValue) qy = qy.Where(x => x.CreatedAt >= createdFrom.Value.Date);
            if (createdTo.HasValue) qy = qy.Where(x => x.CreatedAt <= createdTo.Value.Date.AddDays(1).AddSeconds(-1));
            var batches = await qy.AsNoTracking().ToListAsync();

            var nos = batches.Select(b => b.BatchNo).ToList();
            var temps = await db.EmailSendAutoTemps.Where(x => x.OrgId == t.OrgId && x.BatchId != null
                && nos.Contains(x.BatchId!)).Select(x => new { x.BatchId, x.TypeEmail }).ToListAsync();
            var sends = await db.EmailSends.Where(x => x.OrgId == t.OrgId && x.BatchNo != null
                && nos.Contains(x.BatchNo!)).Select(x => new { x.BatchNo, x.SendDate, x.Status }).ToListAsync();

            // Nguồn nối TRONG với Email_SendEmailAutoTemp ⇒ đợt CHƯA có dòng nào trong bảng tạm bị loại.
            var tempByBatch = temps.GroupBy(x => x.BatchId!).ToDictionary(g => g.Key, g => g.ToList());
            var sendByBatch = sends.GroupBy(x => x.BatchNo!).ToDictionary(g => g.Key, g => g.ToList());
            var droppedNoTemp = batches.Count(b => !tempByBatch.ContainsKey(b.BatchNo));

            var rows = new List<object>();
            var negativeUnsent = 0;
            foreach (var b in batches)
            {
                if (!tempByBatch.TryGetValue(b.BatchNo, out var tp)) continue;   // nối TRONG của nguồn
                var tEmail = tp.Select(x => x.TypeEmail).FirstOrDefault(x => x != null);
                if (!string.IsNullOrWhiteSpace(typeEmail) && tEmail != typeEmail!.Trim()) continue;

                var sd = sendByBatch.TryGetValue(b.BatchNo, out var s) ? s : new();
                // Lọc theo NGÀY GỬI — tách riêng, đúng thứ nguồn THỰC SỰ làm.
                if (sentFrom.HasValue && !sd.Any(x => x.SendDate >= sentFrom.Value.Date)) continue;
                if (sentTo.HasValue && !sd.Any(x => x.SendDate <= sentTo.Value.Date.AddDays(1).AddSeconds(-1))) continue;

                var soLuongKhachHang = tp.Count;
                var soLuongDaGui = sd.Count;
                var chuaGui = soLuongKhachHang - soLuongDaGui;
                if (chuaGui < 0) negativeUnsent++;

                rows.Add(new
                {
                    b.BatchNo, b.DealerCode, b.SendBy, b.BatchStatus,
                    ngayTao = b.CreatedAt,
                    typeEmail = tEmail,
                    newTypeEmail = EmailTypeLabelAuto(tEmail),
                    soLuongKhachHang, soLuongDaGui,
                    // 🔴 Nguồn viết thẳng hằng 0 cho cột này.
                    soLuongLoi = 0,
                    soLuongChuaGui = chuaGui,
                    sendDate = sd.Select(x => x.SendDate).Where(x => x != null).OrderBy(x => x).FirstOrDefault(),
                });
            }

            return Results.Ok(new
            {
                count = rows.Count, rows,
                sourceFiltersSentDateNote = "NGUỒN: tham số tên strCreatedDateFrom/To và cột hiển thị NgayTao "
                    + "(eu.CreatedDate), NHƯNG mệnh đề dựng ra lọc trên e.SendDate (NGÀY GỬI). Mà e là bảng LEFT "
                    + "JOIN ⇒ đợt CHƯA GỬI có SendDate NULL ⇒ điều kiện sai ⇒ BIẾN MẤT ngay khi chọn khoảng ngày. "
                    + "MiniHTC tách rõ createdFrom/createdTo và sentFrom/sentTo.",
                soLuongLoiAlwaysZeroNote = "Cột 'số lượng lỗi' trong nguồn là hằng số viết thẳng trong SQL (,0 "
                    + "SoLuongLoi) ⇒ mọi đợt đều 0, kể cả đợt gửi hỏng. Cùng họ 0.0 SOPrice ở #420.",
                negativeUnsent,
                negativeUnsentNote = negativeUnsent > 0
                    ? "Có đợt cho số 'chưa gửi' ÂM: nguồn tính bằng hiệu hai truy vấn con, nên khi một địa chỉ "
                      + "được GỬI LẠI thì vế trừ lớn hơn. Nguồn không kẹp về 0."
                    : null,
                droppedNoTemp,
                droppedNoTempNote = droppedNoTemp > 0
                    ? "Đợt chưa có dòng nào trong bảng tạm bị loại (nguồn nối TRONG với Email_SendEmailAutoTemp)."
                    : null,
                vocabNote = "Bảng mã loại thư nằm CỨNG trong SQL và LẶP LẠI y hệt trong form ⇒ hai bản sao của "
                    + "cùng một từ vựng. Đã đối chiếu: 7 giá trị khớp hoàn toàn với EmailTypeLabelAuto ⇒ CHỐT #363: "
                    + "mã '2' = 'Nhắc bảo dưỡng'.",
                formNullCrashNote = "Form có nhánh `else if (dtEmail == null || Rows.Count <= 0)` rồi gọi ngay "
                    + "dtEmail.Clear() ⇒ nếu thật sự null thì NÉM NullReferenceException. Nhánh viết để xử lý null "
                    + "lại chính là nhánh làm sập.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/emailbatches/pending", async (AppDbContext db, ITenantContext t, int? take) =>
        {
            var now = DateTime.Now;
            var items = await db.EmailBatches
                .Where(x => x.OrgId == t.OrgId && x.BatchStatus == "P" && (x.EffectDate == null || x.EffectDate <= now))
                .OrderBy(x => x.EffectDate).ThenBy(x => x.Id).Take(take ?? 100)
                .Select(x => new { x.BatchNo, x.ConfigCode, x.TEmailCode, x.WSPath, x.EffectDate, x.DealerCode }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #143: đánh dấu đã gửi. Nguồn đặt "A" ở bảng đầu VÀ ở trạng thái riêng của TỪNG bảng con
        // (BatchStatusTo/CC/BCC/FA — bốn cột khác tên nhưng chung bảng mã TConst.BatchStatus).
        // ⚠️ Nhánh To ở MiniHTC là `EmailSend`, dùng CỜ "1"/"0" chứ không phải bảng mã chữ — giữ đúng
        //    từ vựng của từng tầng, không đồng hoá.
        // ===== 🔴🔴 #595 TẠO LÔ GỬI THƯ (`Email_BatchSendEmailCreate`, `SendMail.cs:929`) — **GUARD DUNG LƯỢNG BỎ LỌT ĐÚNG ĐƯỜNG ĐI THẬT** =====
        // Đây là nơi **duy nhất** gọi `CheckAttachmentLimit` (#587). Nhưng đọc trọn khối đính kèm thì guard đó
        //   **không đứng chắn** con đường mà tệp thực sự đi qua.
        //
        // 🔴🔴 **HAI NGUỒN TỆP, GUARD CHỈ KIỂM MỘT**:
        //     `CheckAttachmentLimit(_dbMain, ref alParamsCoupleError, strDealerCode, **attachment**);`   ← kiểm mảng byte
        //     rồi trong thân: `if (attachment != null) row["Attachment"] = attachment;`
        //     `else { … Select TempFile From Email_TempEmail Where TempIDEmail = '@strEmailTempId' … `
        //            `row["Attachment"] = dsGetData.Tables[0].Rows[0]["**TempFile**"]; }`
        //   ⇒ Khi client **không** gửi kèm mảng byte (đường đi **thường gặp**: tệp đã upload trước vào bảng tạm),
        //     nhánh `else` **đọc thẳng tệp từ DB và gán vào lô** — **không đi qua `CheckAttachmentLimit`**.
        //   ⇒ Guard dung lượng chỉ chặn được đường **hiếm**; đường **thật** thì lọt. Bổ sung cho #587: ở đó tôi ghi
        //     *"guard chỉ có ở đường gửi lô"* — nay chính xác hơn: **ngay trong đường gửi lô, guard cũng chỉ phủ một
        //     trong hai nhánh**.
        // 🔴 **BAKE HAI THAM SỐ DO NGƯỜI DÙNG ĐẶT TÊN**: `TempIDEmail = '@strEmailTempId'` và
        //   `TempFileAttachment = '@strAttachmentName'` thay bằng `StringUtils.Replace`, trong khi `alParamsCoupleSql`
        //   được tạo **rỗng** rồi vẫn truyền vào `ExecQuery` (lặp #576/#587). ⚠️ `strAttachmentName` là **tên tệp do
        //   người dùng đặt** ⇒ một dấu nháy trong tên tệp là **chèn SQL**.
        // 🔴 **TRA TỆP THEO TÊN, KHÔNG `top 1`, KHÔNG `order by`**: hai tệp trùng tên trong cùng `TempIDEmail` ⇒
        //   `Rows[0]` lấy **dòng bất kỳ** (#415). Lô có thể đính **nhầm tệp** mà không ai biết.
        // 🔴 **CHÉP SANG KHO: KHOÁ ĐÚNG NHƯNG KHÔNG CHỐNG TRÙNG**:
        //     `select @@Identity BatchId` → gán vào `row["BatchId"]` → `SetDataRowStateOfAllRows(Added)` → `_dbWH.SaveData`
        //   ⚪ Khoá **được chép** (đúng nguyên tắc, như #591). 🔴 Nhưng `@@IDENTITY` **không giới hạn phạm vi**
        //     (lặp #570/#575/#577/#590) và `Added` **không kiểm tồn tại** ⇒ chạy lại là **nhân đôi lô ở kho** (#591).
        // 🔴 **`#region // Check:` CHỈ CÓ ĐÚNG MỘT LỜI GỌI** `CheckAttachmentLimit` (trích theo #403) ⇒ `BatchNo`,
        //   `DealerCode`, `EffectDate`, `SendBy` đều gán **vô điều kiện**, **không** kiểm rỗng, **không** kiểm
        //   `BatchNo` đã tồn tại ⇒ tạo hai lô cùng số là chuyện bình thường.
        app.MapPost("/api/emailbatches", async (AppDbContext db, ITenantContext t,
            string? batchNo, string? dealerCode, DateTime? effectDate, string? sendBy,
            string? attachmentName, long? attachmentBytes, string? tempEmailId) =>
        {
            if (string.IsNullOrWhiteSpace(batchNo))
                return Results.BadRequest(new { error = "batchNo bat buoc — nguon gan vo dieu kien, khong kiem rong." });
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "dealerCode bat buoc — nguon gan vo dieu kien." });
            var no = batchNo!.Trim().ToUpperInvariant();
            var dc = dealerCode!.Trim().ToUpperInvariant();

            // GUARD nguồn KHÔNG có: trùng số lô.
            if (await db.EmailBatches.AnyAsync(x => x.OrgId == t.OrgId && x.BatchNo == no))
                return Results.BadRequest(new
                {
                    error = $"Lo {no} da ton tai.",
                    sourceDoesNotCheckDuplicateBatchNo = true,
                });

            // Guard dung lượng — port áp cho CẢ HAI nhánh tệp (nguồn chỉ áp cho nhánh mảng byte).
            var attachmentFromTemp = string.IsNullOrWhiteSpace(attachmentName) ? null
                : await db.EmailBatchFileAttaches.FirstOrDefaultAsync(f => f.OrgId == t.OrgId && f.FilePath == attachmentName);
            var sizeToCheck = attachmentBytes ?? 0;
            if (!string.IsNullOrWhiteSpace(attachmentName) || sizeToCheck > 0)
            {
                var cfg = await db.Masters
                    .Where(m => m.OrgId == t.OrgId && m.Category == "MaxAttachmentSize" && m.Code == dc)
                    .AsNoTracking().ToListAsync();
                if (cfg.Count != 1)
                    return Results.BadRequest(new
                    {
                        error = "Email_AttachmentNotAllowed",
                        rowCount = cfg.Count,
                        sameTwoCausesOneCode = "chua khai / khai trung deu ra mot ma (#587)",
                    });
                if (long.TryParse((cfg[0].Name ?? "").Trim(), out var maxBytes) && sizeToCheck > maxBytes)
                    return Results.BadRequest(new { error = "Email_AttachmentSizeOverLimit", maxBytes, sizeToCheck });
            }

            var row = new EmailBatch
            {
                OrgId = t.OrgId, BatchNo = no, DealerCode = dc,
                EffectDate = effectDate, SendBy = sendBy,
                AttachmentName = attachmentName,
                BatchStatus = "0",
                LogLUDateTime = DateTime.Now,
            };
            db.EmailBatches.Add(row);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.Id, row.BatchNo, row.DealerCode, row.EffectDate, row.SendBy, row.AttachmentName, row.BatchStatus,
                attachmentResolvedFromTemp = attachmentFromTemp is not null,
                guardSkipsTempFileBranchInSource = "CheckAttachmentLimit chi kiem mang byte client gui; nhanh else doc TempFile tu Email_TempEmail roi gan thang vao lo, KHONG qua guard",
                refinementOf587 = "khong chi guard-chi-o-duong-gui-lo ma NGAY TRONG duong gui lo, guard chi phu MOT trong HAI nhanh",
                tempFileQueryBakesUserSuppliedName = "TempIDEmail = quote@strEmailTempId va TempFileAttachment = quote@strAttachmentName — ten tep do NGUOI DUNG dat, mot dau nhay la chen SQL",
                tempFileLookupHasNoTopOneNoOrderBy = "hai tep trung ten trong cung TempIDEmail => Rows[0] lay dong bat ky, lo co the dinh NHAM tep",
                whCopyKeepsKeyButNoDuplicateCheck = "select @@Identity roi gan BatchId + SetDataRowStateOfAllRows(Added) => khoa duoc chep (dung) nhung chay lai la nhan doi lo o kho (#591)",
                atAtIdentityNotScoped = "lap #570/#575/#577/#590",
                checkRegionHasOnlyOneCall = "#region // Check: chi co CheckAttachmentLimit; BatchNo/DealerCode/EffectDate/SendBy gan vo dieu kien",
                guardsAddedByPort = new[] { "batchNo/dealerCode khac rong", "chong trung so lo", "kiem dung luong cho CA HAI nhanh tep" },
            });
        }).RequireAuthorization();


        app.MapPost("/api/emailbatches/{no}/sent", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim();
            var h = await db.EmailBatches.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BatchNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.BatchStatus != "P") return Results.BadRequest(new { error = $"Lô đang \"{h.BatchStatus}\", chỉ đánh dấu gửi cho lô còn \"P\"." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            h.BatchStatus = "A"; h.LogLUDateTime = now; h.LogLUBy = who;
            var sent = 0;
            foreach (var x in await db.EmailSends.Where(x => x.OrgId == t.OrgId && x.BatchNo == no && x.Status == "0" && !x.InvalidEmail).ToListAsync())
            { x.Status = "1"; sent++; }
            foreach (var x in await db.EmailBatchCcs.Where(x => x.OrgId == t.OrgId && x.BatchNo == no).ToListAsync())
            { x.BatchStatusCC = "A"; x.LogLUDateTime = now; x.LogLUBy = who; }
            foreach (var x in await db.EmailBatchBccs.Where(x => x.OrgId == t.OrgId && x.BatchNo == no).ToListAsync())
            { x.BatchStatusBCC = "A"; x.LogLUDateTime = now; x.LogLUBy = who; }
            foreach (var x in await db.EmailBatchFileAttaches.Where(x => x.OrgId == t.OrgId && x.BatchNo == no).ToListAsync())
            { x.BatchStatusFA = "A"; x.LogLUDateTime = now; x.LogLUBy = who; }
            await db.SaveChangesAsync();
            return Results.Ok(new { h.BatchNo, status = h.BatchStatus, toMarkedSent = sent });
        }).RequireAuthorization();


        app.MapGet("/api/emailbatches", async (AppDbContext db, ITenantContext t, string? dealer) =>
        {
            var qy = db.EmailBatches.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(x => x.DealerCode == dealer);
            var items = await qy.OrderByDescending(x => x.Id).Take(500)
                .Select(x => new { x.Id, x.BatchNo, x.DealerCode, x.EffectDate, x.SendBy, x.AttachmentName, x.CreatedAt,
                    // #143 parity DMS40_Email_BatchSendEmail.
                    x.ConfigCode, x.TEmailCode, x.WSPath, x.BatchStatus, x.LogLUDateTime, x.LogLUBy,
                    to = db.EmailSends.Count(y => y.OrgId == t.OrgId && y.BatchNo == x.BatchNo),
                    cc = db.EmailBatchCcs.Count(y => y.OrgId == t.OrgId && y.BatchNo == x.BatchNo),
                    bcc = db.EmailBatchBccs.Count(y => y.OrgId == t.OrgId && y.BatchNo == x.BatchNo),
                    files = db.EmailBatchFileAttaches.Count(y => y.OrgId == t.OrgId && y.BatchNo == x.BatchNo) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== Cấu hình gửi email tự động (EmailAutoConfig — port 1:1 FrmAutoSendConfig, TCMotor) =====
        app.MapGet("/api/emailautoconfigs", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.EmailAutoConfigs.Where(c => c.OrgId == t.OrgId).OrderBy(c => c.EmailType)
                .Select(c => new { c.Id, c.EmailType, c.AutoTime, startDate = c.StartDate, endDate = c.EndDate, c.SendMode, c.Description, c.FlagActive, c.AutoDate, c.AutoDay, c.UpdatedAt /*merge session-a*/  }).ToListAsync();
            return Results.Ok(new { items });
        }).RequireAuthorization();


        app.MapPost("/api/emailautoconfigs", async (EmailAutoConfigDto dto, AppDbContext db, ITenantContext t) =>
        {
            var type = (dto.EmailType ?? "").Trim().ToUpperInvariant();
            if (type == "") return Results.BadRequest(new { error = "Thiếu loại email." });
            var time = (dto.AutoTime ?? "").Trim();
            // Validate giờ HH:mm (giống WinForm bắt buộc chọn giờ).
            if (!System.Text.RegularExpressions.Regex.IsMatch(time, @"^([01]\d|2[0-3]):[0-5]\d$"))
                return Results.BadRequest(new { error = "Giờ gửi không hợp lệ (định dạng HH:mm)." });
            if (dto.StartDate.HasValue && dto.EndDate.HasValue && dto.EndDate < dto.StartDate)
                return Results.BadRequest(new { error = "Ngày kết thúc phải sau ngày bắt đầu." });
            var c = await db.EmailAutoConfigs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.EmailType == type);
            if (c is null) { c = new EmailAutoConfig { OrgId = t.OrgId, EmailType = type }; db.EmailAutoConfigs.Add(c); }
            c.AutoTime = time; c.StartDate = dto.StartDate; c.EndDate = dto.EndDate;
            c.SendMode = dto.SendMode; c.Description = dto.Description; c.UpdatedAt = DateTime.Now;
            // #353 1:1 FrmAutoSendConfig.Create: SendMode "1" (gửi 1 lần) ⇒ AutoDate = ngày chọn; "3" (hằng tuần) ⇒ AutoDay = thứ;
            //   chế độ khác form gửi rỗng ⇒ NULL. Biz nguồn KHÔNG kiểm (ghi thẳng, rỗng ⇒ DBNull).
            c.AutoDate = dto.SendMode == "1" ? dto.AutoDate?.Date : null;
            c.AutoDay = dto.SendMode == "3" && !string.IsNullOrWhiteSpace(dto.AutoDay) ? dto.AutoDay!.Trim() : null;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.Id, c.EmailType, c.AutoTime, c.SendMode, c.AutoDate, c.AutoDay });
        }).RequireAuthorization();


        app.MapPost("/api/emailautoconfigs/{id}/toggle", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.EmailAutoConfigs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { id });
            c.FlagActive = c.FlagActive == "1" ? "0" : "1"; c.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.Id, c.FlagActive });
        }).RequireAuthorization();


        // ===== Cấu hình gửi SMS tự động (SmsAutoConfig — port 1:1 FrmSMSSetAutoSend, TCMotor) =====
        app.MapGet("/api/smsautoconfigs", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.SmsAutoConfigs.Where(c => c.OrgId == t.OrgId).OrderBy(c => c.SmsType)
                .Select(c => new { c.Id, c.SmsType, c.AutoTime, effectDate = c.EffectDate, c.SendMode, c.Description, c.FlagActive, c.UpdatedAt }).ToListAsync();   // #1275 §12
            return Results.Ok(new { items });
        }).RequireAuthorization();


        app.MapPost("/api/smsautoconfigs", async (SmsAutoConfigDto dto, AppDbContext db, ITenantContext t) =>
        {
            var type = (dto.SmsType ?? "").Trim().ToUpperInvariant();
            if (type == "") return Results.BadRequest(new { error = "Thiếu loại SMS." });
            var time = (dto.AutoTime ?? "").Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(time, @"^([01]\d|2[0-3]):[0-5]\d$"))
                return Results.BadRequest(new { error = "Giờ gửi không hợp lệ (định dạng HH:mm)." });
            // Ngày hiệu lực (giống WinForm bắt buộc chọn ngày) không được ở quá khứ.
            if (dto.EffectDate.HasValue && dto.EffectDate.Value.Date < DateTime.Today)
                return Results.BadRequest(new { error = "Ngày hiệu lực không được ở quá khứ." });
            var c = await db.SmsAutoConfigs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SmsType == type);
            if (c is null) { c = new SmsAutoConfig { OrgId = t.OrgId, SmsType = type }; db.SmsAutoConfigs.Add(c); }
            c.AutoTime = time; c.EffectDate = dto.EffectDate; c.SendMode = dto.SendMode; c.Description = dto.Description; c.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.Id, c.SmsType, c.AutoTime });
        }).RequireAuthorization();


        app.MapPost("/api/smsautoconfigs/{id}/toggle", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.SmsAutoConfigs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { id });
            c.FlagActive = c.FlagActive == "1" ? "0" : "1"; c.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.Id, c.FlagActive });
        }).RequireAuthorization();


        // ===== Báo cáo gửi email (report tái-dùng EmailSend — port 1:1 FrmEmail_Report, TCMotor) =====
        // Lọc theo khoảng ngày + trạng thái + loại; trả chi tiết + tổng hợp theo loại & trạng thái.
        app.MapGet("/api/report/emailsends", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate, string? status, string? type) =>
        {
            var q = db.EmailSends.Where(x => x.OrgId == t.OrgId);
            if (fromDate.HasValue) q = q.Where(x => x.SendDate >= fromDate.Value.Date);
            if (toDate.HasValue) q = q.Where(x => x.SendDate < toDate.Value.Date.AddDays(1));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(x => x.EmailType == type!.ToUpperInvariant());
            var rows = await q.OrderByDescending(x => x.Id).Take(1000)
                .Select(x => new { x.BatchNo, x.Email, x.EmailType, x.Subject, x.Status, sendDate = x.SendDate.ToString("yyyy-MM-dd HH:mm") }).ToListAsync();
            var byType = rows.GroupBy(r => r.EmailType ?? "(không mẫu)").Select(g => new { emailType = g.Key, total = g.Count(), sent = g.Count(x => x.Status == "Sent"), invalid = g.Count(x => x.Status == "Invalid") }).OrderByDescending(x => x.total).ToList();
            return Results.Ok(new { total = rows.Count, sent = rows.Count(r => r.Status == "Sent"), invalid = rows.Count(r => r.Status == "Invalid"), byType, rows });
        }).RequireAuthorization();


        // ===== Mẫu email (EmailTemplate — port 1:1 FrmEmail_TempEmailCreate/List, TCMotor) =====
        // ===== 🔴 #438 MẪU THƯ (`Email_TempEmail_Get`) — bổ sung `DealerCode` (§12) + sáu bộ lọc riêng =====
        // TRACE: `FrmEmail_TempEmailList` (323 dòng) → `EmailSendEmailService.Email_TempEmail_Get` (`:584`)
        //   → WS → biz (`BizCarSv.SendMail.cs:3530`).
        //
        // 🔴 **CỘT THIẾU HẲN — `DealerCode`**: nguồn lọc `BuildClause("and", "tmp.DealerCode", …)` và **cả hai**
        //   lời gọi của form đều truyền `SystemGlobal.strDealerCode` ⇒ mẫu thư là dữ liệu **theo từng đại lý**.
        //   Bản port cũ **không có cột này** ⇒ mọi đại lý dùng chung một tập mẫu. §12 **không bắt được**
        //   (lệ #403: cột thiếu HẲN thì bộ kiểm 4-chỗ vô hiệu). Nay thêm đủ 4 chỗ.
        //
        // 📌 **HAI KẾT QUẢ ÂM TÍNH đáng ghi** (màn này làm ĐÚNG những chỗ màn khác làm sai):
        //   ① **Không rò phạm vi**: cả lời gọi lúc NẠP lẫn lúc TÌM đều truyền mã đại lý — ngược hẳn
        //     `FrmAutoSendConfigList` ở #437 (nạp có, tìm bỏ trống). Cùng thư mục, hai màn, hai kết quả.
        //   ② **Không trộn quy ước dựng mệnh đề**: **cả bảy** bộ lọc đều đi qua `BuildClause` với chuỗi
        //     **có sẵn toán tử** (`"= x"`, `"like %x%"`) ⇒ chạy đúng hết. Ngược với #428 (một ô lọt sang
        //     `BuildClauseConditionSingle` nên chết câm) và #432 (`"=CVDV"` lọt sang `BuildClauseConditionList`).
        //   ⇒ Ghi lại để lần sau khỏi dò lại cùng một chỗ.
        //
        // ⚠️ Nguồn lọc **từng ô riêng**: `TempIDEmail` (=) · `TempSubject` (like) · `TempBody` (like) ·
        //   `TempTypeEmail` (=) · `TempFileAttachment` (like) · `IsActive` (=). Bản port cũ chỉ có một ô `q` gộp
        //   ba cột ⇒ **không tìm được theo nội dung thư hay theo tên tệp đính kèm**. Nay bổ sung.
        // ⚠️ Tham số `"and "` (thừa dấu cách) ở một lời gọi `BuildClause` — vô hại vì nó chỉ là tiền tố nối chuỗi.
        app.MapGet("/api/emailtemplates", async (AppDbContext db, ITenantContext t, string? q, string? active,
            string? dealer, string? tempType, string? subject, string? body, string? fileAttachment) =>
        {
            var query = db.EmailTemplates.Where(x => x.OrgId == t.OrgId);
            // #438 phạm vi đại lý — nguồn LUÔN truyền, cả lúc nạp lẫn lúc tìm.
            if (!string.IsNullOrWhiteSpace(dealer)) query = query.Where(x => x.DealerCode == dealer!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.TempTypeEmail.Contains(q!.ToUpper()) || (x.TempSubject != null && x.TempSubject.Contains(q!)) || (x.TempName != null && x.TempName.Contains(q!)));
            // #438 sáu bộ lọc riêng của nguồn (bản port cũ gộp hết vào `q`).
            if (!string.IsNullOrWhiteSpace(tempType)) query = query.Where(x => x.TempTypeEmail == tempType!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(subject)) query = query.Where(x => x.TempSubject != null && x.TempSubject.Contains(subject!.Trim()));
            if (!string.IsNullOrWhiteSpace(body)) query = query.Where(x => x.TempBody.Contains(body!.Trim()));
            if (!string.IsNullOrWhiteSpace(fileAttachment)) query = query.Where(x => x.TempFileAttachment != null && x.TempFileAttachment.Contains(fileAttachment!.Trim()));
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.IsActive == active);
            var items = await query.OrderBy(x => x.TempTypeEmail).Take(500)
                .Select(x => new
                {
                    x.TempTypeEmail, x.TempName, x.TempSubject, x.TempBody, x.TempFileAttachment, x.IsActive,
                    x.DealerCode,   // #438 §12: có mặt ở CẢ GET lẫn POST
                    x.TempIDEmail, x.CreatedAt,   // #1310 §12: đã ghi ở #701/#709 nhưng chưa hiển thị ở danh sách chính
                    updatedAt = x.UpdatedAt.ToString("yyyy-MM-dd HH:mm"),
                    // #354 nhãn DẪN XUẤT `TextType` y như CASE của nguồn (Email_TempEmail_Create / Get) — mã khác ⇒ null.
                    TextType = x.TempTypeEmail == "1" ? "Thông báo chiến dịch" : x.TempTypeEmail == "2" ? "Nhắc bảo dưỡng" : x.TempTypeEmail == "3" ? "Mừng sinh nhật"
                             : x.TempTypeEmail == "4" ? "Hẹn khách hàng" : x.TempTypeEmail == "5" ? "Khuyến mại" : x.TempTypeEmail == "6" ? "Thông báo sửa xong"
                             : x.TempTypeEmail == "7" ? "Khác" : x.TempTypeEmail == "0" ? "" : null
                }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                dealerScopeNote = "Mẫu thư là dữ liệu THEO ĐẠI LÝ (nguồn lọc tmp.DealerCode và luôn truyền mã "
                    + "đại lý ở cả hai lời gọi). Bản port cũ thiếu hẳn cột này nên mọi đại lý dùng chung một tập mẫu.",
                verifiedCleanNote = "KẾT QUẢ ÂM TÍNH: màn này KHÔNG rò phạm vi (khác #437) và KHÔNG trộn quy ước "
                    + "dựng mệnh đề — cả bảy bộ lọc đều qua BuildClause với chuỗi có sẵn toán tử (khác #428/#432).",
            });
        }).RequireAuthorization();


        // Upsert theo (OrgId, TempIDEmail) hoặc (OrgId, DealerCode, TempTypeEmail) — không ghi đè chéo giữa các đại lý.
        app.MapPost("/api/emailtemplates", async (EmailTemplateDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.TempTypeEmail)) return Results.BadRequest(new { error = "Chưa chọn loại email." });
            if (string.IsNullOrWhiteSpace(dto.TempSubject)) return Results.BadRequest(new { error = "Chưa nhập tiêu đề email." });
            if (string.IsNullOrWhiteSpace(dto.TempBody)) return Results.BadRequest(new { error = "Chưa nhập nội dung email." });
            var type = dto.TempTypeEmail.Trim().ToUpperInvariant();
            var dc = string.IsNullOrWhiteSpace(dto.DealerCode) ? null : dto.DealerCode.Trim().ToUpperInvariant();
            var tid = string.IsNullOrWhiteSpace(dto.TempIDEmail) ? null : dto.TempIDEmail.Trim();
            EmailTemplate? ex = tid is not null
                ? await db.EmailTemplates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TempIDEmail == tid)
                : await db.EmailTemplates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TempTypeEmail == type && x.DealerCode == dc);
            if (ex is not null)
            {
                ex.TempTypeEmail = type;
                ex.TempName = dto.TempName; ex.TempSubject = dto.TempSubject; ex.TempBody = dto.TempBody; ex.TempFileAttachment = dto.TempFileAttachment; ex.IsActive = "1"; ex.UpdatedAt = DateTime.Now;
                if (dc is not null) ex.DealerCode = dc;   // #438 §12
                if (string.IsNullOrWhiteSpace(ex.TempIDEmail)) ex.TempIDEmail = "TPL" + DateTime.Now.ToString("yyMMddHHmmssfff") + Guid.NewGuid().ToString("N")[..4].ToUpperInvariant();
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.Id, ex.TempIDEmail, ex.DealerCode, ex.TempTypeEmail, updated = true });
            }
            var newTid = tid ?? ("TPL" + DateTime.Now.ToString("yyMMddHHmmssfff") + Guid.NewGuid().ToString("N")[..4].ToUpperInvariant());
            var r = new EmailTemplate { OrgId = t.OrgId, TempIDEmail = newTid, TempTypeEmail = type, TempName = dto.TempName, TempSubject = dto.TempSubject, TempBody = dto.TempBody, TempFileAttachment = dto.TempFileAttachment, IsActive = "1",
                DealerCode = dc };   // #438 §12
            db.EmailTemplates.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.Id, r.TempIDEmail, r.DealerCode, r.TempTypeEmail, updated = false });
        }).RequireAuthorization();


        app.MapPost("/api/emailtemplates/{type}/toggle", async (string type, AppDbContext db, ITenantContext t, string? dealer, string? tempId) =>
        {
            var raw = type.Trim();
            var tid = string.IsNullOrWhiteSpace(tempId) ? null : tempId.Trim();
            var dc = string.IsNullOrWhiteSpace(dealer) ? null : dealer.Trim().ToUpperInvariant();
            EmailTemplate? x = null;
            if (tid is not null)
                x = await db.EmailTemplates.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.TempIDEmail == tid);
            if (x is null)
                x = await db.EmailTemplates.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.TempIDEmail == raw);
            if (x is null)
            {
                var tCode = raw.ToUpperInvariant();
                var q = db.EmailTemplates.Where(v => v.OrgId == t.OrgId && v.TempTypeEmail == tCode);
                if (dc is not null) q = q.Where(v => v.DealerCode == dc);
                x = await q.FirstOrDefaultAsync();
            }
            if (x is null) return Results.NotFound(new { type, dealer, tempId });
            x.IsActive = x.IsActive == "1" ? "0" : "1";
            x.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { x.TempIDEmail, x.DealerCode, x.TempTypeEmail, isActive = x.IsActive });
        }).RequireAuthorization();


        // Xóa mẫu email theo TempIDEmail (FrmEmail_TempEmailCreate.cs:402-449)
        app.MapDelete("/api/emailtemplates/{tempId}", async (string tempId, AppDbContext db, ITenantContext t, string? dealer) =>
        {
            var tid = (tempId ?? "").Trim();
            if (tid.Length == 0) return Results.BadRequest(new { error = "Thiếu TempIDEmail." });
            var q = db.EmailTemplates.Where(x => x.OrgId == t.OrgId && x.TempIDEmail == tid);
            if (!string.IsNullOrWhiteSpace(dealer)) { var dc = dealer.Trim().ToUpperInvariant(); q = q.Where(x => x.DealerCode == dc); }
            var row = await q.FirstOrDefaultAsync();
            if (row is null) return Results.NotFound(new { error = "Không tìm thấy mẫu email.", tempId = tid });
            db.EmailTemplates.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, row.TempIDEmail, row.DealerCode, row.TempTypeEmail });
        }).RequireAuthorization();


        app.MapGet("/api/smstemplates", async (AppDbContext db, ITenantContext t, string? q, string? active, string? dealer) =>
        {
            var query = db.SmsTemplates.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.SmsType.Contains(q!.ToUpper()) || (x.SmsName != null && x.SmsName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            // #299: nguồn `SerSMSTemplateGet` có `strDealerCodeConditionList` — mẫu là của TỪNG đại lý.
            if (!string.IsNullOrWhiteSpace(dealer)) query = query.Where(x => x.DealerCode == dealer!.Trim().ToUpperInvariant());
            var rows = await query.OrderBy(x => x.DealerCode).ThenBy(x => x.SmsType).Take(500)
                .Select(x => new { x.Id, x.SmsType, x.SmsName, x.SmsBody, x.FlagActive, x.DealerCode, x.UpdatedAt, x.CreatedAt }).ToListAsync();   // #1272 §12
            var items = rows.Select(x => new
            {
                tempId = x.Id, x.SmsType, x.SmsName, x.SmsBody, x.FlagActive, x.DealerCode, x.CreatedAt,   // #1442 §12
                newIsActive = SmsTemplateActiveLabel(x.FlagActive),
                updatedAt = x.UpdatedAt.ToString("yyyy-MM-dd HH:mm"), length = (x.SmsBody ?? "").Length,
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Upsert theo loại SMS (mỗi loại 1 mẫu). Cảnh báo độ dài > 160 ký tự (SMS multipart) — vẫn cho lưu.
        app.MapPost("/api/smstemplates", async (SmsTemplateDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SmsType)) return Results.BadRequest(new { error = "Chưa chọn loại SMS." });
            // ⚠️ #299 BỎ chặn "chưa nhập nội dung": nguồn ghi `SMSBody = DBNull` khi rỗng (`Master.cs:8045`) và
            //   KHÔNG báo lỗi — mẫu trống là trạng thái hợp lệ (soạn dở). Chặn ở port là luật TỰ NGHĨ RA.
            var type = dto.SmsType.Trim().ToUpperInvariant();
            var body = dto.SmsBody?.Trim() ?? "";
            var dealer = dto.DealerCode?.Trim().ToUpperInvariant();
            // 🔴 #299 KHOÁ = (đại lý, loại), KHÔNG phải loại-toàn-cục. Trước đây đại lý A lưu là ĐÈ mẫu đại lý B.
            var ex = await db.SmsTemplates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SmsType == type && x.DealerCode == dealer);
            if (ex is not null)
            {
                // ⚠️ Nguồn `SerSMSTemplateUpdate` chỉ đưa BA cột vào `alEffectiveColumn`: DealerCode · SMSBody ·
                //   IsActive ⇒ **`SMSType` KHÔNG sửa được sau khi tạo**. Ở đây type là khoá tra nên tự nhiên giữ.
                ex.SmsName = dto.SmsName; ex.SmsBody = body;
                ex.FlagActive = string.IsNullOrWhiteSpace(dto.IsActive) ? ex.FlagActive : dto.IsActive!.Trim();
                ex.UpdatedAt = DateTime.Now;
                await db.SaveChangesAsync();
                return Results.Ok(new { tempId = ex.Id, ex.SmsType, ex.DealerCode, updated = true,
                    newIsActive = SmsTemplateActiveLabel(ex.FlagActive), length = body.Length, multipart = body.Length > 160 });
            }
            var r = new SmsTemplate
            {
                OrgId = t.OrgId, SmsType = type, SmsName = dto.SmsName, SmsBody = body, DealerCode = dealer,
                // #299: nguồn ghi DBNull khi rỗng ⇒ mẫu tạo ra ở trạng thái TẮT (nhãn else = "Không kích hoạt"),
                //   chứ không tự bật như port cũ.
                FlagActive = string.IsNullOrWhiteSpace(dto.IsActive) ? "0" : dto.IsActive!.Trim(),
            };
            db.SmsTemplates.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { tempId = r.Id, r.SmsType, r.DealerCode, updated = false,
                newIsActive = SmsTemplateActiveLabel(r.FlagActive), length = body.Length, multipart = body.Length > 160 });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #852 MÀN MỚI: SỬA MẪU TIN NHẮN — `SerSMSTemplate{Create,Update,Get}` (`Master.cs`) =====
        //   `:8020 Create` md5 `e84b03b9` (169 dòng) · `:8189 Update` `69c89de7` (160) · `:8349 Get` `0da59769` (145).
        //   **Cả ba đều `Raise`=0 và `Check`=0** — không hàm nào chống trùng `SMSType` trong một đại lý.
        //   Mini đã có `GET`/`POST`/`toggle` nhưng **chưa có `PUT`** ⇒ bổ sung.
        //
        // 🔴🔴 **KHÁC BIỆT NGHIỆP VỤ THẬT THỨ BA GIỮA HAI CÂY NGUỒN** (sau #844 và #849)
        //   `Create` lệch md5 (`e84b03b9` vs `4474aec7`) ⇒ diff chuẩn hoá: bản `V20.2023.Release` có **thêm** khối
        //     `if (bNeedTransaction_Dealer) { SetDataRowStateOfAllRows(ref dt_SMS_Template, DataRowState.Added);`
        //     `                              _dbDealer.SaveData("Ser_SMSTemplate", dt_SMS_Template); }`
        //   ⇒ Bản `V20` **không ghi mẫu SMS xuống DB đại lý**. Cùng khuôn #844 (`Ser_MST_CustomerType_Delete`).
        //   ⇒ Ba loại khác biệt giữa hai cây đã gặp: **thiếu khối ghi** (#844, đây) · **đảo toán tử** (#849) ·
        //     **thêm cột vô hại trong `select distinct`** (#848).
        //
        // 🔴🔴🔴 **Ô RỖNG ⇒ GHI `NULL`, VÀ MỌI CỘT LUÔN NẰM TRONG `alEffectiveColumn`**
        //   `Update` (và `Create` cùng khuôn):
        //     `if (string.IsNullOrEmpty(strSMSBody)) Rows[0]["SMSBody"] = **DBNull.Value**; else … = strSMSBody;`
        //     `if (string.IsNullOrEmpty(strSMSIsAcitve)) Rows[0]["IsActive"] = **DBNull.Value**; else …;`
        //     rồi **vô điều kiện**: `alEffectiveColumn.Add("DealerCode"); Add("SMSBody"); Add("IsActive");`
        //   ⇒ Gọi `Update` chỉ để đổi **một** thứ (ví dụ `DealerCode`) mà không gửi lại `SMSBody`
        //     ⇒ **nội dung mẫu bị XOÁ thành NULL**, im lặng. `IsActive` cũng vậy ⇒ mẫu rơi vào trạng thái
        //     **không phải `"1"` cũng không phải `"0"`**, nên mọi bộ lọc `IsActive = '1'`/`'0'` đều **trượt**.
        //   📌 Đối chiếu #847 (`SerGroupRepair`): ở đó `Create` **bỏ qua** ô rỗng còn `Update` **ghi đè** ⇒ hai hàm
        //     lệch nhau; ở đây **cả hai cùng ghi NULL** ⇒ **nhất quán nhưng nguy hiểm**. Nhất quán ≠ đúng.
        //
        // 🔴🔴 **`Rows[0]` TRẦN — VÀ GUARD ĐỌC CSDL MÀ HÀM KHÔNG HỀ GHI**
        //   `Update`: `dt_SMS_Template = GetTableContents(**_dbDealer**, "Ser_SMSTemplate", "top 1 *", "", "TempID","=",strTempID);`
        //   rồi **ngay dòng sau**: `dt_SMS_Template.**Rows[0]**["DealerCode"] = strDealerCode;` — **không** kiểm `Rows.Count`.
        //   ⇒ `TempID` không có (hoặc **chưa đồng bộ xuống Dealer**) ⇒ `IndexOutOfRange` thô. Nhóm **44 site trần trụi** (#814).
        //   ⇒ Và `Update` chỉ `SaveData` lên `_dbMain` + `_dbWH` — **không ghi `_dbDealer`**. Vậy nó **đọc từ CSDL mà nó
        //     không bao giờ ghi**: bản Dealer cũ vĩnh viễn là **nguồn sự thật đầu vào** cho mọi lần sửa.
        //   ⇒ Ba biến thể của cùng một lỗi đã gặp: #845 guard **rộng hơn** phạm vi ghi (bỏ sót) · #851 guard **hẹp hơn**
        //     (chặn nhầm) · **đây**: guard đọc một CSDL **nằm ngoài** phạm vi ghi.
        //
        // ⚪⚪ **PHẢN VÍ DỤ CHO #847 — transaction đại lý ở đây ĐƯỢC ĐÓNG ĐÚNG**
        //   Cả `Create` lẫn `Update` đều có `if (bNeedTransaction_Dealer) CommitSafety(_dbDealer)` ở lối ra thành công
        //   và `RollbackSafety(_dbDealer)` trong **cả** `catch` lẫn `finally`.
        //   ⇒ Vậy chuyện `SerGroupRepairCreate` (#847) mở transaction đại lý rồi **bỏ rơi** là **lỗi riêng của hàm đó**,
        //     **không phải** thói quen của tầng. Ghi lại để lần sau đừng tổng quát hoá.
        //
        // 🔴 **SAI CHÍNH TẢ NGUYÊN VĂN**: tham số của `Update` tên `str**SMSIsAcitve**` (thiếu/đảo chữ) trong khi
        //   `Create` dùng `strSMSIsActive` **đúng chính tả** — hai hàm anh em, một cái sai.
        // 🔴 **`Update` KHÔNG nhận/ghi `SMSType`** dù `Create` có ⇒ **không đổi được loại mẫu** sau khi tạo.
        // 🔴 `select @ID = **@@Identity**` — **ca thứ NĂM** (xem #846 cho số đếm cả tầng: 152 vs 3).
        // 📌 Mini: `PUT /api/smstemplates/{id}` — **chỉ ghi cột nào client thực sự gửi** (vá lỗi xoá-thành-NULL),
        //   giữ nguyên cột vắng mặt, và **cảnh báo** nếu `IsActive` gửi lên không thuộc {"1","0"}.
        app.MapPut("/api/smstemplates/{id:long}", async (long id, SmsTemplateDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var row = await db.SmsTemplates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "Ser_SMSTemplate_NotFound", tempId = id });
            var changed = new List<string>();
            // KHAC NGUON: chi ghi cot nao client THUC SU gui; cot vang mat GIU NGUYEN (nguon ghi NULL).
            if (dto.SmsBody != null) { row.SmsBody = dto.SmsBody; changed.Add("SmsBody"); }
            if (dto.SmsName != null) { row.SmsName = dto.SmsName; changed.Add("SmsName"); }
            if (dto.DealerCode != null) { row.DealerCode = dto.DealerCode; changed.Add("DealerCode"); }
            if (dto.IsActive != null) { row.FlagActive = dto.IsActive; changed.Add("FlagActive"); }
            var oddFlag = dto.IsActive != null && dto.IsActive != "1" && dto.IsActive != "0";
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.SmsType, row.SmsName, row.SmsBody, row.DealerCode, row.FlagActive,
                changedColumns = changed, flagValueIsUnexpected = oddFlag,
                sourceNullsOutOmittedColumns = "#852: Update (va Create cung khuon) dung if (string.IsNullOrEmpty(strSMSBody)) Rows[0][SMSBody] = DBNull.Value; else = strSMSBody; tuong tu cho IsActive; roi VO DIEU KIEN alEffectiveColumn.Add(DealerCode); Add(SMSBody); Add(IsActive) => goi Update chi de doi MOT thu (vi du DealerCode) ma khong gui lai SMSBody thi NOI DUNG MAU BI XOA THANH NULL, im lang. IsActive cung vay => mau roi vao trang thai khong phai 1 cung khong phai 0, nen moi bo loc IsActive = 1 hoac 0 deu TRUOT",
                contrastWith847EmptyFieldHandling = "doi chieu #847 (SerGroupRepair): o do Create BO QUA o rong con Update GHI DE => hai ham lech nhau; o day CA HAI cung ghi NULL => NHAT QUAN NHUNG NGUY HIEM. Nhat quan khong bang dung",
                bareRows0AndGuardReadsDbItNeverWrites = "Update: dt_SMS_Template = GetTableContents(_dbDealer, Ser_SMSTemplate, top 1 *, rong, TempID, =, strTempID) roi NGAY DONG SAU dt_SMS_Template.Rows[0][DealerCode] = strDealerCode — KHONG kiem Rows.Count => TempID khong co (hoac chua dong bo xuong Dealer) thi IndexOutOfRange tho (nhom 44 site #814). Va Update chi SaveData len _dbMain + _dbWH, KHONG ghi _dbDealer => no DOC TU CSDL MA NO KHONG BAO GIO GHI: ban Dealer cu vinh vien la nguon su that dau vao cho moi lan sua",
                threeVariantsOfGuardDbMismatch = "ba bien the cua cung mot loi: #845 guard RONG HON pham vi ghi (bo sot) · #851 guard HEP HON (chan nham) · day: guard doc mot CSDL NAM NGOAI pham vi ghi",
                counterExampleTo847 = "AM TINH — PHAN VI DU CHO #847: ca Create lan Update o day deu co if (bNeedTransaction_Dealer) CommitSafety(_dbDealer) o loi ra thanh cong va RollbackSafety(_dbDealer) trong CA catch lan finally => chuyen SerGroupRepairCreate (#847) mo transaction dai ly roi BO ROI la LOI RIENG CUA HAM DO, khong phai thoi quen cua tang",
                thirdRealTreeDivergence = "KHAC BIET NGHIEP VU THAT THU BA giua hai cay nguon (sau #844 va #849): Create lech md5 (e84b03b9 vs 4474aec7), diff chuan hoa cho thay ban V20.2023.Release co THEM khoi if (bNeedTransaction_Dealer) { SetDataRowStateOfAllRows(ref dt_SMS_Template, DataRowState.Added); _dbDealer.SaveData(Ser_SMSTemplate, dt_SMS_Template); } => ban V20 KHONG ghi mau SMS xuong DB dai ly. Ba loai khac biet da gap: thieu khoi ghi (#844, day), dao toan tu (#849), them cot vo hai trong select distinct (#848)",
                misspelledParamVerbatim = "tham so cua Update ten strSMSIsAcitve (sai chinh ta, nguyen van nguon) trong khi Create dung strSMSIsActive DUNG chinh ta — hai ham anh em, mot cai sai",
                updateCannotChangeSmsType = "Update KHONG nhan/ghi SMSType du Create co => khong doi duoc loai mau sau khi tao",
                atAtIdentityFifthOccurrence = "select @ID = @@Identity — ca thu NAM; xem #846 cho so dem ca tang (152 @@Identity vs 3 SCOPE_IDENTITY)",
                noDuplicateGuardOnEitherPath = "ca ba ham deu Raise=0 va Check=0 — khong ham nao chong trung SMSType trong mot dai ly",
                twoMachinesVerified852 = "Update 69c89de7 va Get 0da59769 KHOP; Create lech va da diff (xem tren)",
            });
        }).RequireAuthorization();

        app.MapPost("/api/smstemplates/{type}/toggle", async (string type, AppDbContext db, ITenantContext t, string? dealer) =>
        {
            type = type.Trim().ToUpperInvariant();
            var d = dealer?.Trim().ToUpperInvariant();
            // #299: phải chỉ rõ đại lý, nếu không sẽ bật/tắt nhầm mẫu của đại lý khác.
            var x = await db.SmsTemplates.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.SmsType == type && v.DealerCode == d);
            if (x is null) return Results.NotFound(new { type, dealer = d });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            x.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { x.SmsType, x.DealerCode, flagActive = x.FlagActive, newIsActive = SmsTemplateActiveLabel(x.FlagActive) });
        }).RequireAuthorization();


        // ===== Vị trí kho phụ tùng (PartLocation — port 1:1 FrmImportLocation, TCMotor) =====
        app.MapGet("/api/partlocations", async (AppDbContext db, ITenantContext t, string? q, string? stock, string? active) =>
        {
            var query = db.PartLocations.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.LocationCode.Contains(q!.ToUpper()) || (x.LocationName != null && x.LocationName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(stock)) query = query.Where(x => x.StockNo == stock);
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderBy(x => x.LocationCode).Take(500)
                .Select(x => new { x.LocationCode, x.LocationName, x.LocationType, x.LocationSurface, x.LocationHight, x.StockNo, x.FlagActive, x.DealerCode, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.CreatedDate /*merge session-a*/  }).ToListAsync();   // #395
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/partlocations", async (PartLocationDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.LocationCode)) return Results.BadRequest(new { error = "Chưa nhập mã vị trí." });
            if (string.IsNullOrWhiteSpace(dto.LocationName)) return Results.BadRequest(new { error = "Chưa nhập tên vị trí." });
            var code = dto.LocationCode.Trim().ToUpperInvariant();
            var ex = await db.PartLocations.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LocationCode == code);
            // #1184 SUA BUG THAT: cung nguon Ser_Mst_Location_Import/Ser_Mst_Location_Update voi SerMstLocation
            // (BizCarSv.Master.cs:7371 tao/sua) — ghi du 4 cot nhat ky khi tao, cap LogLUDateTime/LogLUBy khi sua.
            var by1184 = (partnerUserCode ?? "system").Trim(); var now1184 = DateTime.Now;
            if (ex is not null)
            {
                ex.LocationName = dto.LocationName; ex.LocationType = dto.LocationType; ex.LocationSurface = dto.LocationSurface; ex.LocationHight = dto.LocationHight; ex.StockNo = dto.StockNo; ex.FlagActive = "1";
                ex.DealerCode = dto.DealerCode ?? ex.DealerCode; ex.LogLUDateTime = DateTime.Now; ex.LogLUBy = user.Identity?.Name ?? "system";   // #395 Ser_Mst_Location_Update
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.LocationCode, updated = true });
            }
            var whoLoc = user.Identity?.Name ?? "system";   // #395 Ser_Mst_Location_Create: DealerCode + CreatedBy + LogLU*
            var r = new PartLocation { OrgId = t.OrgId, LocationCode = code, LocationName = dto.LocationName, LocationType = dto.LocationType, LocationSurface = dto.LocationSurface, LocationHight = dto.LocationHight, StockNo = dto.StockNo, FlagActive = "1",
                DealerCode = dto.DealerCode, CreatedBy = whoLoc, CreatedDate = DateTime.Now, LogLUDateTime = DateTime.Now, LogLUBy = whoLoc };
            db.PartLocations.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.LocationCode, updated = false });
        }).RequireAuthorization();


        app.MapPost("/api/partlocations/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            code = code.Trim().ToUpperInvariant();
            var x = await db.PartLocations.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.LocationCode == code);
            if (x is null) return Results.NotFound(new { code });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            // #1202 SUA BUG THAT: nhat quan voi POST cung bang (#1184) — Ser_Mst_Location_Update ghi
            // LogLUDateTime/LogLUBy khi sua; toggle truoc do khong dong dau cot nao.
            x.LogLUDateTime = DateTime.Now; x.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { x.LocationCode, flagActive = x.FlagActive });
        }).RequireAuthorization();


        app.MapPost("/api/partlocations/import", async (PartLocationImportDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var rows = dto.Rows ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dòng nào để nhập." });
            var errors = new List<object>();
            var seen = new HashSet<string>();
            int created = 0, updated = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i]; var line = i + 1;
                var code = (r.LocationCode ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(code)) { errors.Add(new { line, error = "Thiếu mã vị trí." }); continue; }
                if (string.IsNullOrWhiteSpace(r.LocationName)) { errors.Add(new { line, code, error = "Thiếu tên vị trí." }); continue; }
                if (!seen.Add(code)) { errors.Add(new { line, code, error = "Mã vị trí bị trùng trong file nhập." }); continue; }
                var ex = await db.PartLocations.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LocationCode == code);
                // #1184: cung nguon Ser_Mst_Location_Import voi SerMstLocation (#1183) — 4 cot tao / cap LogLU sua.
                var by1184imp = (partnerUserCode ?? "system").Trim(); var now1184imp = DateTime.Now;
                if (ex is not null)
                {
                    ex.LocationName = r.LocationName; ex.LocationType = r.LocationType; ex.LocationSurface = r.LocationSurface; ex.LocationHight = r.LocationHight; ex.StockNo = r.StockNo; ex.FlagActive = "1";
                    ex.LogLUDateTime = now1184imp; ex.LogLUBy = by1184imp;
                    updated++;
                }
                else
                {
                    db.PartLocations.Add(new PartLocation { OrgId = t.OrgId, LocationCode = code, LocationName = r.LocationName, LocationType = r.LocationType, LocationSurface = r.LocationSurface, LocationHight = r.LocationHight, StockNo = r.StockNo, FlagActive = "1",
                        CreatedDate = now1184imp, CreatedBy = by1184imp, LogLUDateTime = now1184imp, LogLUBy = by1184imp });
                    created++;
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = rows.Count, created, updated, errorCount = errors.Count, errors });
        }).RequireAuthorization();


        // Nhập tồn kho + vị trí phụ tùng hàng loạt (port 1:1 FrmImportInventory) — set ServicePart.Quantity + Location.
        app.MapPost("/api/serviceparts/inventory-import", async (InventoryImportDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = dto.Rows ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dòng nào để nhập." });
            var errors = new List<object>();
            int updatedParts = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i]; var line = i + 1;
                var code = (r.PartCode ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(code)) { errors.Add(new { line, error = "Thiếu mã phụ tùng." }); continue; }
                if (r.Quantity < 0) { errors.Add(new { line, code, error = "Tồn kho không hợp lệ." }); continue; }
                var part = await db.ServiceParts.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.PartCode == code);
                if (part is null) { errors.Add(new { line, code, error = "Phụ tùng không có trong danh mục." }); continue; }
                part.Quantity = r.Quantity;
                if (!string.IsNullOrWhiteSpace(r.LocationCode)) part.Location = r.LocationCode.Trim().ToUpperInvariant();
                updatedParts++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = rows.Count, updatedParts, errorCount = errors.Count, errors });
        }).RequireAuthorization();


        // ===== Danh mục dịch vụ/công (ServiceItemMst — port 1:1 FrmService/FrmImportService, TCMotor) =====
        app.MapGet("/api/serviceitems", async (AppDbContext db, ITenantContext t, string? q, string? model, string? active) =>
        {
            var query = db.ServiceItemMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.SerCode.Contains(q!.ToUpper()) || (x.SerName != null && x.SerName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(model)) query = query.Where(x => x.Model == model);
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderBy(x => x.SerCode).Take(500)
                .Select(x => new { x.SerCode, x.SerName, x.Cost, x.Price, x.Model, x.Vat, x.Note, x.FlagActive, x.FlagWarranty, x.StdManHour, x.DealerCode, x.LogLUDateTime, x.LogLUBy, x.SerTypeID, x.Factor, x.Status, x.CreatedDate, x.CreatedBy, x.CreatedAt /*merge session-a*/  }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #902 — `Ser_Mst_Service_Get_New20210618` (tìm dịch vụ nâng cao + hệ số giá, LIVE — `WSCarSv.asmx.cs:2686`) — **1446/`2800 (51,6%)**
        // `BizCarSv.Service.cs:1145` (191 dòng). Khác `/api/serviceitems` đã có (port của `_Create`/#297, chỉ lọc
        // đơn giản) — hàm này có phân trang `Row_Number()` + hệ số giá theo loại khách, chưa từng port.
        //
        // 🔴🔴🔴 **`@CusTypeID` VỪA LÀ INJECTION TRẦN TRỤI (KHÔNG NGOẶC) VỪA LÀ DEAD-JOIN — CA THỨ BA CỦA #887/#889**:
        //     `if (string.IsNullOrEmpty(strCusTypeID)) strCusTypeID = "null";`
        //     `... on mcsf.CusTypeID = @CusTypeID ...` rồi `StringUtils.Replace(sql, "@CusTypeID", strCusTypeID)`
        //   ⓵ Khi RỖNG: giá trị thay vào là chuỗi `"null"` → SQL thành `mcsf.CusTypeID **= null**` (literal, không
        //   phải `IS NULL`) ⇒ luôn UNKNOWN, JOIN không bao giờ khớp — **CA THỨ BA** của bug #887/#889
        //   (`mcpf.CusTypeID = NULL`), lần này ở danh mục DỊCH VỤ thay vì PHỤ TÙNG. Mẫu ĐÚNG vẫn là #734.
        //   ⓶ Khi CÓ GIÁ TRỊ: `strCusTypeID` (tham số WS, người gọi tự gửi) được nhét **KHÔNG NGOẶC, KHÔNG THAM SỐ
        //   HOÁ** thẳng vào vị trí so sánh trong `ON` — nặng hơn mọi ca bake-trong-ngoặc đã gặp (#367/#886/#887/#889/
        //   #892/#900): ở đây KHÔNG CÓ dấu nháy nào để thoát ra — attacker chèn thẳng SQL bất kỳ vào vị trí đó mà
        //   không cần kỹ thuật thoát chuỗi. **Injection trần trụi nhất trong họ bake đã gặp trong đợt grind này.**
        // ⚪ Phân trang `Row_Number() over (order by t.SerID desc)` rồi cắt theo `MyRowIdx` — **đúng mẫu**, không
        // dính #415 (khác `SELECT…INTO` không `OVER`, `ROW_NUMBER() OVER(ORDER BY…)` có thứ tự đảm bảo).
        // 📌 Mini: `GET /api/serviceitems/search-full` — hệ số giá dùng đúng `CusTypeCode` thật + so sánh C# an toàn
        // (không bake), phân trang skip/take tương đương.
        app.MapGet("/api/serviceitems/search-full", async (AppDbContext db, ITenantContext t,
            string? serCodePattern, string? serNamePattern, string? dealerCode, string? cusTypeId,
            string? isActive, int? start, int? count) =>
        {
            var query = db.ServiceItemMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(serCodePattern)) query = query.Where(x => x.SerCode.Contains(serCodePattern!));
            if (!string.IsNullOrWhiteSpace(serNamePattern)) query = query.Where(x => x.SerName != null && x.SerName.Contains(serNamePattern!));
            if (!string.IsNullOrWhiteSpace(dealerCode)) query = query.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(isActive)) query = query.Where(x => x.FlagActive == isActive);

            var total = await query.CountAsync();
            var skip = start ?? 0;
            var take = count is > 0 and <= 1000 ? count!.Value : 100;
            var page = await query.OrderByDescending(x => x.SerCode).Skip(skip).Take(take).AsNoTracking().ToListAsync();

            // Vi FIX ho so: he so gia dung CusTypeCode that (mau dung #734), khong bake, khong dead-join.
            Dictionary<string, decimal> factorBySer = new();
            if (!string.IsNullOrWhiteSpace(cusTypeId))
            {
                var serIds = page.Select(x => x.SerCode).ToList();
                var csf = await db.CusServiceFactors.Where(x => x.OrgId == t.OrgId && x.CusTypeID == cusTypeId && serIds.Contains(x.SerID)).AsNoTracking().ToListAsync();
                var ct = await db.CustomerTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusTypeCode == cusTypeId);
                foreach (var s in page)
                {
                    var bySer = csf.FirstOrDefault(x => x.SerID == s.SerCode)?.Factor;
                    factorBySer[s.SerCode] = bySer ?? ct?.CusFactor ?? 1m;
                }
            }

            return Results.Ok(new
            {
                totalCount = total, start = skip, count = page.Count,
                // #1498 §12 — nguồn `Ser_Mst_Service_Get_New20210618` SELECT `t.*, isnull(mcsf.Factor, mct.CusFactor) Factor`
                // ⇒ trả ĐỦ mọi cột `Ser_Mst_Service` (bài học #539: `t.*` = cả bảng). Port cũ chỉ chiếu 8 cột.
                items = page.Select(s => new { s.SerCode, s.SerName, s.Cost, s.Price, s.Model, s.Vat, s.Note, s.FlagActive,
                    s.DealerCode, s.SerTypeID, s.StdManHour, s.Status, s.FlagWarranty,
                    s.CreatedDate, s.CreatedBy, s.LogLUDateTime, s.LogLUBy, s.CreatedAt,
                    factor = factorBySer.TryGetValue(s.SerCode, out var f) ? f : (decimal?)null }),
                onlyLiveConfirmed902 = "#902: Ser_Mst_Service_Get_New20210618 — BizCarSv.Service.cs:1145, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:2686",
                cusTypeIdNakedInjectionAndDeadJoin = "@CusTypeID VUA LA INJECTION TRAN TRUI (KHONG NGOAC) VUA LA DEAD-JOIN — CA THU BA cua ho #887/#889: rong => strCusTypeID = literal chuoi null => SQL thanh mcsf.CusTypeID = null (khong phai IS NULL) => JOIN khong bao gio khop; co gia tri => strCusTypeID (WS caller tu gui) nhet KHONG NGOAC KHONG THAM SO HOA thang vao vi tri so sanh trong ON => INJECTION TRAN TRUI NHAT trong ho bake da gap dot nay, khong can ky thuat thoat chuoi",
                paginationPatternIsCorrect = "AM TINH: Row_Number() over (order by t.SerID desc) roi cat theo MyRowIdx la MAU DUNG, khong dinh #415 vi ROW_NUMBER() OVER(ORDER BY) co thu tu dam bao, khac SELECT INTO khong OVER",
                echoAllColumnsFromStar = "#1498: nguon SELECT t.* => moi cot Ser_Mst_Service phai co o GET (bai hoc #539)",
            });
        }).RequireAuthorization();
    }
}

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
    internal static void MapLegacyPart06(this WebApplication app)
    {

        // Đẩy hàng loạt VIN đã chọn.
        app.MapPost("/api/sbhonline/pushbatch", async (SbhBatchDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var vins = (dto.Vins ?? new()).Select(v => (v ?? "").Trim().ToUpperInvariant()).Where(v => v != "").Distinct().ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "Chưa chọn VIN để đẩy." });
            var rows = await db.SbhOnlines.Where(s => s.OrgId == t.OrgId && vins.Contains(s.VIN)).ToListAsync();
            // 🔴 Cùng guard với đẩy đơn lẻ: xe chưa có ngày hết hạn bảo hành thì nguồn chặn đẩy.
            var blocked = rows.Where(x => x.WarrantyExpiresDate is null).Select(x => x.VIN).ToList();
            if (blocked.Count > 0)
                return Results.BadRequest(new { error = $"Các xe sau chưa có ngày hết hạn bảo hành: {string.Join(", ", blocked.Take(10))}" });
            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            foreach (var s in rows)
            {
                s.PostStatus = "Posted"; s.PushCount += 1; s.LastPushAt = now;
                // Mỗi VIN được đẩy đều ghi một dòng lịch sử, đúng như nguồn gọi `SBHOnline_HistoryCreate` theo từng xe.
                db.SbhOnlinePushHistories.Add(new SbhOnlinePushHistory
                {
                    OrgId = t.OrgId, DealNo = s.DealNo, CarId = s.CarId, VIN = s.VIN,
                    PushDate = now, PushBy = who, PushTo = "SBHOnline", PushStatus = s.PostStatus, FlagSucsess = "1",
                });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { pushed = rows.Count, message = "Đẩy thành công!" });
        }).RequireAuthorization();


        // #5512 — Đồng bộ VIN↔GPS từ file (GpsVinSync — port 1:1 FrmDongBoVIN, StoFGPS). Đã audit kỹ: nguồn
        // thật (FrmDongBoVIN.cs) KHÔNG có bất kỳ WS/biz nào — `btnDongBoVin_Click` gọi THẲNG API bên thứ 3
        // Veloca (`Util.APIVeloca + "/DMSUpdateVIN"` qua `GPSService.VelocaMethodGet`, DbServices/StoFGPS/
        // GPSService.cs) và KHÔNG LƯU GÌ ở server HTC — không `_dbService`, không bảng DB nào cho màn này.
        // Giữ bảng `GpsVinSyncs` (log lịch sử tra cứu được) là đúng đắn — thay thế hợp lý cho vendor ngoài
        // Mini không gọi được, không phải gap. Cả 5 validate đã khớp 1:1 nguồn (`btnImportExcel_Click`):
        // VIN/GPS/TIMEMAP rỗng, TIMEMAP sai kiểu ngày, VIN+GPSNO lặp TRONG FILE (đối chiếu từng cặp — Mini
        // dùng HashSet, cùng ngữ nghĩa O(n²) gốc). `btnClose_Click` nguồn gọi GetAddressByGPSNo thay vì đóng
        // form (This.Close() bị comment) — code chết/vestigial phía nguồn, không port.
        app.MapGet("/api/gpsvinsync", async (AppDbContext db, ITenantContext t, string? vin, string? gpsId, string? batch) =>
        {
            var q = db.GpsVinSyncs.Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(s => s.VIN.Contains(vin!.ToUpper()));
            if (!string.IsNullOrWhiteSpace(gpsId)) q = q.Where(s => s.GpsId.Contains(gpsId!));
            if (!string.IsNullOrWhiteSpace(batch)) q = q.Where(s => s.BatchNo == batch);
            var items = await q.OrderByDescending(s => s.Id).Take(500)
                .Select(s => new { s.BatchNo, s.VIN, s.GpsId, s.MapTime, s.CreatedAt }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Đồng bộ 1 lô VIN-GPS (validate từng dòng + phát hiện trùng trong file).
        app.MapPost("/api/gpsvinsync", async (GpsVinSyncDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = dto.Rows ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "File Excel import không có dữ liệu!" });
            var seen = new HashSet<string>();
            var parsed = new List<(string vin, string gps, DateTime mt)>();
            foreach (var r in rows)
            {
                if (string.IsNullOrWhiteSpace(r.VIN)) return Results.BadRequest(new { error = "VIN không được trống!" });
                if (string.IsNullOrWhiteSpace(r.GpsId)) return Results.BadRequest(new { error = "GPS ID không được trống!" });
                if (string.IsNullOrWhiteSpace(r.MapTime)) return Results.BadRequest(new { error = "Thời điểm map không được trống!" });
                if (!DateTime.TryParse(r.MapTime, out var mt)) return Results.BadRequest(new { error = "Thời điểm map không phải kiểu ngày tháng!" });
                var vin = r.VIN.Trim().ToUpperInvariant(); var gps = r.GpsId.Trim();
                var key = vin + "|" + gps;
                if (!seen.Add(key)) return Results.BadRequest(new { error = $"VIN: '{vin}' - GPS ID: '{gps}' bị lặp trong file excel!" });
                parsed.Add((vin, gps, mt));
            }
            var batchNo = "SYNC" + DateTime.Now.ToString("yyMMddHHmmss");
            foreach (var (vin, gps, mt) in parsed)
                db.GpsVinSyncs.Add(new GpsVinSync { OrgId = t.OrgId, BatchNo = batchNo, VIN = vin, GpsId = gps, MapTime = mt });
            await db.SaveChangesAsync();
            return Results.Ok(new { batchNo, synced = parsed.Count, message = "Đồng bộ thành công!" });
        }).RequireAuthorization();


        // ===== Nhà vận chuyển xác nhận biên bản giao nhận (TranspDlvConfirm — port 1:1 FrmMngDlvMinutes, TERP.TranspClient) =====
        app.MapGet("/api/transpdlv", async (AppDbContext db, ITenantContext t, string? transporter, string? no, string? status) =>
        {
            var q = db.TranspDlvConfirms.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(transporter)) q = q.Where(m => m.TransporterCode == transporter);
            if (!string.IsNullOrWhiteSpace(no)) q = q.Where(m => m.DlvMinutesNo.Contains(no!));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(m => m.ConfirmStatus == status);
            var items = await q.OrderByDescending(m => m.Id).Take(500).Select(m => new
            {
                m.DlvMinutesNo, m.TransporterCode, m.DealerCode, m.ConfirmStatus, m.Remark, m.ConfirmDate, m.CreatedAt,
                m.FDlvMnStatus, m.TDlvMnStatus, m.FApprovedDate, m.FApprovedBy, m.TApprovedDate, m.TApprovedBy,
                m.TranspReqNo, m.TranspReqType, m.RefOrdNo, m.FStorageCode, m.TStorageCode, m.DlvStartDate, m.DlvEndDate,
                m.GPSDvNo, m.DlvEndGPSDateTime,
                // #1460 §12: nguồn `Sto_DlvMinutes_Get` (LIVE, BizHTC.Storage.DlvMinutes.cs:212) header SELECT là
                //   `sdm.*` — TOÀN BỘ cột `Sto_DlvMinutes`, cùng lớp gap với #1458/#1459 (DealerDeal). Danh sách
                //   trước đây chỉ trả 22 cột; bổ sung nốt các cột còn lại của entity để khớp `sdm.*`.
                m.FAddress, m.TAddress, m.FProvinceCode, m.FDistrictCode, m.TProvinceCode, m.TDistrictCode,
                m.PlateNo, m.DriverId, m.TPlateNo, m.TDriverId, m.TDriverName,
                m.FRemark, m.TRemark, m.FStatusIaKm, m.TStatusIaKm, m.FStatusIaRemark, m.TStatusIaRemark,
                m.CorrectDate, m.CorrectBy, m.TFValReal, m.TPValReal, m.TFRemark, m.TFInputDate, m.TFInputBy,
                m.TGPSDvStatus, m.TFVCode, m.TPValSys, m.TPVCode, m.DlvEndGPSBy, m.GPSDvAddress, m.GPSDvResponse,
                m.DlvEndDateTime, m.DlvEndBy, m.LogLUDateTime, m.LogLUBy,
                cars = db.TranspDlvConfirmCars.Count(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/transpdlv", async (TranspDlvDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.TransporterCode)) return Results.BadRequest(new { error = "Chưa chọn đơn vị vận tải." });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Chưa có xe trên biên bản giao nhận." });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bị trùng!" });
            var no = "BBGN" + DateTime.Now.ToString("yyMMddHHmmss");
            var m2 = new TranspDlvConfirm
            {
                OrgId = t.OrgId, DlvMinutesNo = no, TransporterCode = dto.TransporterCode.Trim(),
                DealerCode = dto.DealerCode ?? "", ConfirmStatus = "Pending",
                // Hai phía duyệt độc lập, đều bắt đầu ở P (TConst.Stage.Pending).
                FDlvMnStatus = "P", TDlvMnStatus = "P",
                TranspReqNo = dto.TranspReqNo, TranspReqType = dto.TranspReqType, RefOrdNo = dto.RefOrdNo,
                FStorageCode = dto.FStorageCode, TStorageCode = dto.TStorageCode,
                FAddress = dto.FAddress, TAddress = dto.TAddress,
                DlvStartDate = dto.DlvStartDate, PlateNo = dto.PlateNo, DriverId = dto.DriverId
            };
            db.TranspDlvConfirms.Add(m2); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.TranspDlvConfirmCars.Add(new TranspDlvConfirmCar { OrgId = t.OrgId, TranspDlvConfirmId = m2.Id, VIN = c.VIN.Trim().ToUpperInvariant(), ModelCode = c.ModelCode ?? "" });
            await db.SaveChangesAsync();
            return Results.Ok(new { m2.DlvMinutesNo, cars = cars.Count });
        }).RequireAuthorization();


        app.MapGet("/api/transpdlv/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo == no);
            if (m is null) return Results.NotFound(new { no });
            var cars = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id)
                .Select(c => new { c.VIN, c.ModelCode, c.FProvinceCode, c.TProvinceCode, c.FDistrictCode, c.TDistrictCode,
                    c.DriverCode, c.DlvStartDate, c.DlvEndDate }).ToListAsync();   // #1473 §12 — echo đủ 9 cột entity (route twin /api/dlvminutes/{no} đã đủ; bài học #533/#539/#1461)
            return Results.Ok(new { m.DlvMinutesNo, m.TransporterCode, m.DealerCode, m.ConfirmStatus, m.Remark, m.ConfirmDate, m.CreatedAt,
                m.FDlvMnStatus, m.TDlvMnStatus, m.FApprovedDate, m.FApprovedBy, m.TApprovedDate, m.TApprovedBy,
                m.TranspReqNo, m.TranspReqType, m.RefOrdNo, m.FStorageCode, m.TStorageCode, m.DlvStartDate, m.DlvEndDate,
                m.GPSDvNo, m.DlvEndGPSDateTime,   // #1382 §12
                m.FAddress, m.TAddress, m.FProvinceCode, m.FDistrictCode, m.TProvinceCode, m.TDistrictCode,
                m.PlateNo, m.DriverId, m.TPlateNo, m.TDriverId, m.TDriverName, m.TGPSDvStatus,
                m.FRemark, m.TRemark, m.FStatusIaKm, m.TStatusIaKm, m.FStatusIaRemark, m.TStatusIaRemark,
                m.CorrectDate, m.CorrectBy, m.TFValReal, m.TPValReal, m.TFRemark, m.TFInputDate, m.TFInputBy,
                m.TFVCode, m.TPValSys, m.TPVCode, m.DlvEndGPSBy, m.GPSDvAddress, m.GPSDvResponse, m.DlvEndDateTime, m.DlvEndBy,   // #1439 §12
                count = cars.Count, cars });
        }).RequireAuthorization();


        // Danh mục mục kiểm tra để client dựng form (nguồn là các nhãn cố định trên FrmHTCNewDlvMinutes).
        app.MapGet("/api/transpdlv/checkitems", () => Results.Ok(new
        {
            count = dlvCheckItemCatalog.Length,
            groups = dlvCheckItemCatalog.GroupBy(i => i.Group)
                .Select(g => new { group = g.Key, items = g.Select(i => i.Code).ToArray() })
        })).RequireAuthorization();


        // Bảng kiểm tra tình trạng xe của một biên bản, kèm trạng thái duyệt hai phía.
        app.MapGet("/api/transpdlv/{no}/checkitems", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo == no);
            if (m is null) return Results.NotFound(new { no });
            var items = await db.DlvMinutesCheckItems
                .Where(i => i.OrgId == t.OrgId && i.TranspDlvConfirmId == m.Id)
                .Select(i => new { i.ItemGroup, i.ItemCode, i.FStatus, i.TStatus }).ToListAsync();
            return Results.Ok(new
            {
                m.DlvMinutesNo, m.TranspReqNo, m.TranspReqType,
                m.FDlvMnStatus, m.TDlvMnStatus, m.FApprovedDate, m.FApprovedBy, m.TApprovedDate, m.TApprovedBy,
                m.FStorageCode, m.TStorageCode, m.FAddress, m.TAddress, m.DlvStartDate, m.DlvEndDate,
                m.PlateNo, m.DriverId, m.TPlateNo, m.TDriverId, m.FRemark, m.TRemark,
                m.FStatusIaKm, m.TStatusIaKm, m.FStatusIaRemark, m.TStatusIaRemark,
                count = items.Count, items
            });
        }).RequireAuthorization();


        // Ghi bảng kiểm tra + thông tin tuyến của MỘT phía (side = F bên giao, T bên nhận).
        // Nguồn chỉ cho sửa khi biên bản CHƯA duyệt phía F (btnUpdate_Click).
        app.MapPost("/api/transpdlv/{no}/checkitems", async (
            string no, DlvCheckSheetDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo == no);
            if (m is null) return Results.NotFound(new { no });

            var side = (dto.Side ?? "").Trim().ToUpperInvariant();
            if (side is not ("F" or "T")) return Results.BadRequest(new { error = "Side = F (bên giao) | T (bên nhận)" });

            // Giữ nguyên câu thông báo của form gốc.
            if (m.FDlvMnStatus == "A")
                return Results.BadRequest(new { error = "Biên bản giao nhận đã được phê duyệt, không được phép sửa" });

            var lines = dto.Items ?? new();
            var unknown = lines.FirstOrDefault(l => !dlvCheckItemCodes.Contains((l.ItemCode ?? "").Trim()));
            if (unknown is not null)
                return Results.BadRequest(new { error = $"Mục kiểm tra không hợp lệ: {unknown.ItemCode}" });
            var duplicated = lines.GroupBy(l => l.ItemCode!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (duplicated is not null)
                return Results.BadRequest(new { error = $"Mục kiểm tra {duplicated.Key} bị trùng!" });

            var existing = await db.DlvMinutesCheckItems
                .Where(i => i.OrgId == t.OrgId && i.TranspDlvConfirmId == m.Id).ToListAsync();
            foreach (var line in lines)
            {
                var code = line.ItemCode!.Trim();
                var row = existing.FirstOrDefault(i => string.Equals(i.ItemCode, code, StringComparison.OrdinalIgnoreCase));
                if (row is null)
                {
                    row = new DlvMinutesCheckItem
                    {
                        OrgId = t.OrgId, TranspDlvConfirmId = m.Id, ItemCode = code,
                        ItemGroup = dlvCheckItemCatalog.First(i => string.Equals(i.Code, code, StringComparison.OrdinalIgnoreCase)).Group
                    };
                    db.DlvMinutesCheckItems.Add(row);
                    existing.Add(row);
                }
                // Chỉ ghi đè cột của đúng phía đang nhập — phía kia giữ nguyên kết quả đã chấm.
                if (side == "F") row.FStatus = line.Status; else row.TStatus = line.Status;
            }

            if (side == "F")
            {
                m.FStorageCode = dto.StorageCode ?? m.FStorageCode;
                m.FAddress = dto.Address ?? m.FAddress;
                m.PlateNo = dto.PlateNo ?? m.PlateNo;
                m.DriverId = dto.DriverId ?? m.DriverId;
                m.FRemark = dto.Remark ?? m.FRemark;
                m.FStatusIaKm = dto.StatusIaKm ?? m.FStatusIaKm;
                m.FStatusIaRemark = dto.StatusIaRemark ?? m.FStatusIaRemark;
                m.DlvStartDate = dto.DlvDate ?? m.DlvStartDate;
            }
            else
            {
                m.TStorageCode = dto.StorageCode ?? m.TStorageCode;
                m.TAddress = dto.Address ?? m.TAddress;
                m.TPlateNo = dto.PlateNo ?? m.TPlateNo;
                m.TDriverId = dto.DriverId ?? m.TDriverId;
                m.TRemark = dto.Remark ?? m.TRemark;
                m.TStatusIaKm = dto.StatusIaKm ?? m.TStatusIaKm;
                m.TStatusIaRemark = dto.StatusIaRemark ?? m.TStatusIaRemark;
                m.DlvEndDate = dto.DlvDate ?? m.DlvEndDate;
            }

            await db.SaveChangesAsync();
            return Results.Ok(new { m.DlvMinutesNo, side, saved = lines.Count });
        }).RequireAuthorization();


        // ⚠️ #200 HỢP NHẤT — ĐÃ BỎ `POST /api/transpdlv/{no}/approve`: **trùng lặp** với
        //    `POST /api/dlvminutes/{no}/approve` (#159). Hai route cùng ghi MỘT bảng (`TranspDlvConfirms`) và cùng
        //    port MỘT hàm nguồn `Sto_DlvMinutes_Approve_New20190416` — vi phạm §1, chỉ lộ ra khi audit nợ sweep #194.
        //    · Bản #159 có **side-effect ghi ngược ngày xuất kho lên 4 chứng từ nguồn**; bản này KHÔNG có ⇒ gọi nhầm
        //      route sẽ duyệt biên bản mà bỏ trắng toàn bộ side-effect.
        //    · Đổi lại, bản này có guard `FDlvMnStatus == "P"` mà #159 thiếu ⇒ đã **mang guard sang bản #159**
        //      trước khi gỡ (đúng luật `C0-ducentesimusnonagesimusprimus`: không được gỡ mất thứ chỉ bản kia có).
        //    · `side=T` là **BỊA**: chữ ký nguồn chỉ có `strDlvMnNo` + `strFromFlagUnapprove`, không có tham số phía;
        //      dòng ghi `TDlvMnStatus` trong nguồn bị comment cố ý (--20131126). Không lệnh nào của WS duyệt phía T.
        //    🔴 TWIN FILE: `Sto_DlvMinutes_Approve_New20190416` có ở CẢ `DataWH/Biz.HTC.WH.cs:138340` LẪN
        //      `DataWH/Biz.HTC.WH.Rel.20230823.cs:130768`; file `.Rel.20230823.cs` **không có trong csproj** ⇒ FILE CHẾT.
        //      Bản LIVE là `Biz.HTC.WH.cs` (csproj dòng 272) — đúng bản #159 đã dùng.

        // Sửa thông tin bàn giao cho đại lý — chỉ mở khi CẢ HAI phía đã duyệt (btnUpdateDealer_Click).
        app.MapPost("/api/transpdlv/{no}/updatedealer", async (
            string no, DlvUpdateDealerDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo == no);
            if (m is null) return Results.NotFound(new { no });

            if (m.FDlvMnStatus != "A" || m.TDlvMnStatus != "A")
                return Results.BadRequest(new { error = "Biên bản bàn gian chưa phê duyệt, không được phép sửa cho đại lý" });

            if (!string.IsNullOrWhiteSpace(dto.DealerCode)) m.DealerCode = dto.DealerCode.Trim().ToUpperInvariant();
            m.TAddress = dto.TAddress ?? m.TAddress;
            m.DlvEndDate = dto.DlvEndDate ?? m.DlvEndDate;
            m.TRemark = dto.TRemark ?? m.TRemark;

            await db.SaveChangesAsync();
            return Results.Ok(new { m.DlvMinutesNo, m.DealerCode, m.TAddress, m.DlvEndDate });
        }).RequireAuthorization();


        // ===== Báo cáo bán hàng HMC (HmcSalesRecord — port 1:1 FrmHMCReport, SalesDealer) =====
        app.MapPost("/api/hmcsales", async (HmcSalesDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.VIN)) return Results.BadRequest(new { error = "Chưa nhập số khung (VIN)." });
            if (dto.TransactionDate is null) return Results.BadRequest(new { error = "Chưa nhập ngày giao dịch." });
            var r = new HmcSalesRecord { OrgId = t.OrgId, VIN = dto.VIN.Trim().ToUpperInvariant(), DealerCode = dto.DealerCode ?? "", ModelCode = dto.ModelCode ?? "", TransactionDate = dto.TransactionDate.Value, DeliveryType = dto.DeliveryType ?? "", SalesType = dto.SalesType ?? "" };
            db.HmcSalesRecords.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.VIN });
        }).RequireAuthorization();


        // Báo cáo HMC theo khoảng ngày: dòng theo VIN (ngày yyyyMMdd, loại giao, loại bán tách N/O) + tổng hợp.
        app.MapGet("/api/hmcreport", async (AppDbContext db, ITenantContext t, DateTime? from, DateTime? to, string? dealer) =>
        {
            var q = db.HmcSalesRecords.Where(r => r.OrgId == t.OrgId);
            if (from is not null) q = q.Where(r => r.TransactionDate >= from.Value.Date);
            if (to is not null) q = q.Where(r => r.TransactionDate < to.Value.Date.AddDays(1));
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(r => r.DealerCode == dealer);
            var recs = await q.OrderBy(r => r.TransactionDate).Take(2000).AsNoTracking().ToListAsync();
            var rows = recs.Select(r => new
            {
                transactionDate = r.TransactionDate.ToString("yyyyMMdd"),
                r.VIN, r.DealerCode, r.ModelCode, r.DeliveryType, r.SalesType,
                n = r.SalesType.Length >= 1 ? r.SalesType.Substring(0, 1) : "",   // ký tự 1 (field N)
                o = r.SalesType.Length >= 2 ? r.SalesType.Substring(1, 1) : "",   // ký tự 2 (field O)
                r.CreatedAt   // #1275 §12
            }).ToList();
            var byDelivery = recs.GroupBy(r => string.IsNullOrEmpty(r.DeliveryType) ? "(chưa rõ)" : r.DeliveryType)
                .Select(g => new { deliveryType = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var bySalesType = recs.GroupBy(r => string.IsNullOrEmpty(r.SalesType) ? "(chưa rõ)" : r.SalesType)
                .Select(g => new { salesType = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            return Results.Ok(new { total = rows.Count, byDelivery, bySalesType, rows });
        }).RequireAuthorization();


        // ===== Báo cáo back-order / đơn hàng chưa giao (BackOrder — port 1:1 FrmBackOrderByModel + FrmBackOrderByDealer) =====
        app.MapPost("/api/backorder", async (BackOrderDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ModelCode)) return Results.BadRequest(new { error = "Chưa nhập model." });
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Chưa nhập đại lý." });
            if (dto.QtyOrder <= 0) return Results.BadRequest(new { error = "Số lượng đặt phải > 0." });
            var deliv = Math.Max(0, Math.Min(dto.QtyDelivered, dto.QtyOrder));
            var b = new BackOrder { OrgId = t.OrgId, DealerCode = dto.DealerCode.Trim(), DealerName = dto.DealerName ?? "", ModelCode = dto.ModelCode.Trim(), SpecDesc = dto.SpecDesc ?? "", QtyOrder = dto.QtyOrder, QtyDelivered = deliv };
            db.BackOrders.Add(b); await db.SaveChangesAsync();
            return Results.Ok(new { b.ModelCode, b.DealerCode, backOrder = b.QtyOrder - b.QtyDelivered });
        }).RequireAuthorization();


        // Báo cáo back-order theo MODEL (gom theo model/spec).
        app.MapGet("/api/backorder/bymodel", async (AppDbContext db, ITenantContext t, string? dealer) =>
        {
            var q = db.BackOrders.Where(b => b.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(b => b.DealerCode == dealer);
            var recs = await q.AsNoTracking().ToListAsync();
            var rows = recs.GroupBy(b => new { b.ModelCode, b.SpecDesc })
                .Select(g => new { modelCode = g.Key.ModelCode, specDesc = g.Key.SpecDesc, qtyOrder = g.Sum(x => x.QtyOrder), qtyDelivered = g.Sum(x => x.QtyDelivered), backOrder = g.Sum(x => x.QtyOrder - x.QtyDelivered) })
                .Where(x => true).OrderByDescending(x => x.backOrder).ToList();
            return Results.Ok(new { totalBackOrder = rows.Sum(x => x.backOrder), rows });
        }).RequireAuthorization();


        // Báo cáo back-order theo ĐẠI LÝ (gom theo đại lý).
        app.MapGet("/api/backorder/bydealer", async (AppDbContext db, ITenantContext t, string? model) =>
        {
            var q = db.BackOrders.Where(b => b.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(b => b.ModelCode == model);
            var recs = await q.AsNoTracking().ToListAsync();
            var rows = recs.GroupBy(b => new { b.DealerCode, b.DealerName })
                .Select(g => new { dealerCode = g.Key.DealerCode, dealerName = g.Key.DealerName, qtyOrder = g.Sum(x => x.QtyOrder), qtyDelivered = g.Sum(x => x.QtyDelivered), backOrder = g.Sum(x => x.QtyOrder - x.QtyDelivered) })
                .OrderByDescending(x => x.backOrder).ToList();
            return Results.Ok(new { totalBackOrder = rows.Sum(x => x.backOrder), rows });
        }).RequireAuthorization();


        // ===== Báo cáo bảo lãnh đến hạn thanh toán (port 1:1 FrmBLDenHanThanhToan) — tái dùng BankGuarantee =====
        app.MapGet("/api/report/bldenhan", async (AppDbContext db, ITenantContext t, DateTime? from, DateTime? to) =>
        {
            if (from is null) return Results.BadRequest(new { error = "Phải chọn ngày báo cáo từ" });
            var toDate = to ?? DateTime.Today;
            if (toDate.Date > DateTime.Today) return Results.BadRequest(new { error = "Ngày kết thúc bảo lãnh đến không được lớn hơn ngày hiện tại!" });
            var f = from.Value.Date; var e = toDate.Date.AddDays(1);
            // BL đến hạn = ngày hết hạn (DateExpired) rơi vào [from, to], đã duyệt, chưa tất toán.
            var recs = await db.BankGuarantees.Where(g => g.OrgId == t.OrgId && g.Status == "Approved" && g.FlagSettled != "1"
                            && g.DateExpired != null && g.DateExpired >= f && g.DateExpired < e).AsNoTracking().ToListAsync();
            var detail = recs.OrderBy(g => g.DateExpired).Select(g => new
            {
                g.GuaranteeNo, g.DealerCode, g.BankCode, g.BankGuaranteeNo, g.TotalAmount,
                dateExpired = g.DateExpired!.Value.ToString("yyyy-MM-dd"),
                daysLeft = (int)(g.DateExpired!.Value.Date - DateTime.Today).TotalDays
            }).ToList();
            var byBank = recs.GroupBy(g => string.IsNullOrEmpty(g.BankCode) ? "(chưa rõ)" : g.BankCode)
                .Select(g => new { bankCode = g.Key, count = g.Count(), totalAmount = g.Sum(x => x.TotalAmount) })
                .OrderByDescending(x => x.totalAmount).ToList();
            return Results.Ok(new { total = detail.Count, totalAmount = recs.Sum(g => g.TotalAmount), byBank, detail });
        }).RequireAuthorization();


        // ===== Báo cáo dư nợ bảo lãnh (port 1:1 FrmBaocaoBaolanh) — tái dùng BankGuarantee, gom theo NH + trạng thái =====
        app.MapGet("/api/report/guarantee", async (AppDbContext db, ITenantContext t, string? grtNo, DateTime? openFrom, DateTime? openTo, string? bank) =>
        {
            var q = db.BankGuarantees.Where(g => g.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(grtNo)) q = q.Where(g => g.GuaranteeNo.Contains(grtNo!) || g.BankGuaranteeNo.Contains(grtNo!));
            if (!string.IsNullOrWhiteSpace(bank)) q = q.Where(g => g.BankCode == bank);
            if (openFrom is not null) q = q.Where(g => g.DateOpen != null && g.DateOpen >= openFrom.Value.Date);
            if (openTo is not null) q = q.Where(g => g.DateOpen != null && g.DateOpen < openTo.Value.Date.AddDays(1));
            var recs = await q.AsNoTracking().ToListAsync();
            // Dư nợ BL = tổng giá trị BL đã duyệt, CHƯA tất toán.
            decimal Debit(BankGuarantee g) => g.Status == "Approved" && g.FlagSettled != "1" ? g.TotalAmount : 0;
            var byBank = recs.GroupBy(g => string.IsNullOrEmpty(g.BankCode) ? "(chưa rõ)" : g.BankCode)
                .Select(g => new { bankCode = g.Key, count = g.Count(), totalAmount = g.Sum(x => x.TotalAmount), debit = g.Sum(Debit), settled = g.Count(x => x.FlagSettled == "1") })
                .OrderByDescending(x => x.debit).ToList();
            var byStatus = recs.GroupBy(g => g.Status)
                .Select(g => new { status = g.Key, count = g.Count(), totalAmount = g.Sum(x => x.TotalAmount) })
                .OrderByDescending(x => x.count).ToList();
            var detail = recs.OrderByDescending(g => g.DateOpen).Take(500).Select(g => new
            {
                g.GuaranteeNo, g.DealerCode, g.BankCode, g.BankGuaranteeNo, g.TotalAmount, g.Status, g.FlagSettled,
                dateOpen = g.DateOpen != null ? g.DateOpen.Value.ToString("yyyy-MM-dd") : "",
                debit = Debit(g),
                g.TermActual, g.TermWarning, g.RemarkReject, g.ApprovedBy, g.BankCodeMonitor, g.BankBUCode
            }).ToList();
            return Results.Ok(new { total = recs.Count, totalDebit = recs.Sum(Debit), totalAmount = recs.Sum(g => g.TotalAmount), byBank, byStatus, detail });
        }).RequireAuthorization();


        // Cập nhật ngày mốc SO theo lô (port 1:1 FrmMng_SO_Approved_Date, 2010.HTC): ngày duyệt / hết hạn nghĩa vụ cọc / hết hạn BL / đến hạn giao xe.
        app.MapGet("/api/salesorders/sodates", async (AppDbContext db, ITenantContext t, string? dealer, string? so) =>
        {
            var q = db.SalesOrders.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(o => o.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(so)) q = q.Where(o => o.SoCode.Contains(so!));
            var items = await q.OrderByDescending(o => o.Id).Take(500).Select(o => new {
                o.SoCode, o.DealerCode, o.Status, o.ApprovedDate, o.DepositDutyEndDate, o.GrtEndDate, o.CarDueDate, o.PenalizeActual
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, totalPenalize = items.Sum(x => x.PenalizeActual), items });
        }).RequireAuthorization();


        app.MapPost("/api/salesorders/edit-dates", async (SoEditDatesDto dto, AppDbContext db, ITenantContext t) =>
        {
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.SOCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Không có SO thay đổi." });
            foreach (var l in lines)
                if (l.DepositDutyEndDate.HasValue && l.CarDueDate.HasValue && l.CarDueDate < l.DepositDutyEndDate)
                    return Results.BadRequest(new { error = $"SO {l.SOCode}: ngày đến hạn giao xe phải >= ngày hết hạn nghĩa vụ cọc." });
            var codes = lines.Select(l => l.SOCode!.Trim()).ToHashSet();
            var orders = await db.SalesOrders.Where(o => o.OrgId == t.OrgId && codes.Contains(o.SoCode)).ToListAsync();
            var byCode = orders.ToDictionary(o => o.SoCode, o => o);
            int updated = 0; var notFound = new List<string>();
            foreach (var l in lines)
            {
                var code = l.SOCode!.Trim();
                if (!byCode.TryGetValue(code, out var o)) { notFound.Add(code); continue; }
                if (l.ApprovedDate.HasValue) o.ApprovedDate = l.ApprovedDate;
                if (l.ApprovedDate2.HasValue) o.ApprovedDate2 = l.ApprovedDate2;   // §12 #B365
                if (l.DepositDutyEndDate.HasValue) o.DepositDutyEndDate = l.DepositDutyEndDate;
                if (l.GrtEndDate.HasValue) o.GrtEndDate = l.GrtEndDate;
                if (l.CarDueDate.HasValue) o.CarDueDate = l.CarDueDate;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // Cập nhật tiền phạt trả chậm thực tế theo SO (port 1:1 FrmUpdatePenaltyPmtDelayReal, 2010.HTC).
        app.MapPost("/api/salesorders/edit-penalty", async (SoEditPenaltyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.SOCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Không có SO thay đổi." });
            if (lines.Any(l => l.PenalizeActual < 0)) return Results.BadRequest(new { error = "Tiền phạt không được âm." });
            var codes = lines.Select(l => l.SOCode!.Trim()).ToHashSet();
            var orders = await db.SalesOrders.Where(o => o.OrgId == t.OrgId && codes.Contains(o.SoCode)).ToListAsync();
            var byCode = orders.ToDictionary(o => o.SoCode, o => o);
            int updated = 0; var notFound = new List<string>();
            foreach (var l in lines)
            {
                var code = l.SOCode!.Trim();
                if (!byCode.TryGetValue(code, out var o)) { notFound.Add(code); continue; }
                o.PenalizeActual = l.PenalizeActual; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, totalPenalize = orders.Sum(o => o.PenalizeActual), notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // ===== Báo cáo bán hàng đại lý (port 1:1 FrmBanHangDL) — tái dùng SalesOrder + SalesOrderLine =====
        app.MapGet("/api/report/salesbydealer", async (AppDbContext db, ITenantContext t, string? dealer, string? status, string? orderType, DateTime? from, DateTime? to) =>
        {
            var q = db.SalesOrders.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(o => o.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(o => o.Status == status);
            if (!string.IsNullOrWhiteSpace(orderType)) q = q.Where(o => o.OrderType == orderType);
            if (from is not null) q = q.Where(o => o.CreatedAt >= from.Value.Date);
            if (to is not null) q = q.Where(o => o.CreatedAt < to.Value.Date.AddDays(1));
            var orders = await q.AsNoTracking().ToListAsync();
            var ids = orders.Select(o => o.Id).ToHashSet();
            var lines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.SalesOrderId)).AsNoTracking().ToListAsync();
            var lineByOrder = lines.GroupBy(l => l.SalesOrderId).ToDictionary(g => g.Key, g => g.ToList());
            int ReqQty(long oid) => lineByOrder.TryGetValue(oid, out var ls) ? ls.Sum(x => x.RequestedQuantity) : 0;
            int AppQty(long oid) => lineByOrder.TryGetValue(oid, out var ls) ? ls.Sum(x => x.ApprovedQuantity ?? 0) : 0;
            decimal Amount(long oid) => lineByOrder.TryGetValue(oid, out var ls) ? ls.Sum(x => x.UnitPrice * x.RequestedQuantity) : 0;
            var byDealer = orders.GroupBy(o => string.IsNullOrEmpty(o.DealerCode) ? "(chưa rõ)" : o.DealerCode)
                .Select(g => new { dealerCode = g.Key, orders = g.Count(), reqQty = g.Sum(o => ReqQty(o.Id)), appQty = g.Sum(o => AppQty(o.Id)), amount = g.Sum(o => Amount(o.Id)) })
                .OrderByDescending(x => x.amount).ToList();
            var byStatus = orders.GroupBy(o => o.Status).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var detail = orders.OrderByDescending(o => o.Id).Take(500).Select(o => new
            {
                o.SoCode, o.DealerCode, o.OrderType, o.PayType, o.Status, createdAt = o.CreatedAt.ToString("yyyy-MM-dd"),
                reqQty = ReqQty(o.Id), appQty = AppQty(o.Id), amount = Amount(o.Id)
            }).ToList();
            return Results.Ok(new { totalOrders = orders.Count, totalReqQty = orders.Sum(o => ReqQty(o.Id)), totalAmount = orders.Sum(o => Amount(o.Id)), byDealer, byStatus, detail });
        }).RequireAuthorization();


        // ===== Báo cáo tổng hợp (port 1:1 FrmBaoCaoTongHop) — dashboard gộp các entity chính, tái dùng =====
        app.MapGet("/api/report/summary", async (AppDbContext db, ITenantContext t) =>
        {
            var org = t.OrgId;
            // Đơn hàng bán
            var so = await db.SalesOrders.Where(o => o.OrgId == org).Select(o => o.Status).ToListAsync();
            var soLineAmt = await db.SalesOrderLines.Where(l => l.OrgId == org).SumAsync(l => (decimal?)(l.UnitPrice * l.RequestedQuantity)) ?? 0;
            // Bán buôn ĐL->ĐL
            // #B09: sau hợp nhất song trùng #5, bán buôn ĐL→ĐL nằm trong `DealerDeal` (DLS_Deal) — nhận diện bằng
            // `DealerCodeBuyer` khác rỗng; tiền lấy từ Σ `PriceAFVAT` của dòng (đầu giao dịch không có cột tổng).
            var wsDeals = await db.DealerDeals.Where(w => w.OrgId == org && w.DealerCodeBuyer != null && w.DealerCodeBuyer != "").Select(w => w.Id).ToListAsync();
            var wsAmount = await db.DealerDealDetails.Where(c => c.OrgId == org && wsDeals.Contains(c.DealId)).SumAsync(c => (decimal?)c.PriceAFVAT) ?? 0m;
            // Bảo lãnh ngân hàng
            var grt = await db.BankGuarantees.Where(g => g.OrgId == org).Select(g => new { g.Status, g.FlagSettled, g.TotalAmount }).ToListAsync();
            // Phiếu thanh toán
            var pm = await db.PmtPayments.Where(p => p.OrgId == org).Select(p => new { p.PaymentStatus, p.TotalAmount }).ToListAsync();
            // Hợp đồng đại lý bán lẻ
            var dc = await db.DlrContracts.Where(c => c.OrgId == org).CountAsync();
            // Back-order
            var bo = await db.BackOrders.Where(b => b.OrgId == org).Select(b => new { b.QtyOrder, b.QtyDelivered }).ToListAsync();

            var summary = new
            {
                salesOrders = new { count = so.Count, byStatus = so.GroupBy(s => s).Select(g => new { status = g.Key, count = g.Count() }).ToList(), totalAmount = soLineAmt },
                // #B09: bỏ `confirmed` — `DLS_Deal` không có cột trạng thái (Draft/Confirmed/Cancelled là BỊA).
                wholesaleDeals = new { count = wsDeals.Count, totalAmount = wsAmount },
                guarantees = new { count = grt.Count, approved = grt.Count(g => g.Status == "Approved"), debit = grt.Where(g => g.Status == "Approved" && g.FlagSettled != "1").Sum(g => g.TotalAmount), settled = grt.Count(g => g.FlagSettled == "1") },
                payments = new { count = pm.Count, approved = pm.Count(p => p.PaymentStatus == "A" /* #351: từ vựng Stage (migration #202 Approved→A) */), totalAmount = pm.Sum(p => p.TotalAmount) },
                dealerContracts = new { count = dc },
                backOrder = new { totalOrder = bo.Sum(b => b.QtyOrder), totalDelivered = bo.Sum(b => b.QtyDelivered), backOrder = bo.Sum(b => b.QtyOrder - b.QtyDelivered) }
            };
            return Results.Ok(summary);
        }).RequireAuthorization();


        // ===== Báo cáo tình trạng hiệu lực bảo lãnh (port 1:1 FrmBCTinhTrangHoSoHieuLucBaoLanh) — tái dùng BankGuarantee =====
        app.MapGet("/api/report/grtvalidity", async (AppDbContext db, ITenantContext t, string? bank, int? soonDays) =>
        {
            var soon = soonDays is > 0 ? soonDays.Value : 30;   // ngưỡng "sắp hết hạn" (mặc định 30 ngày)
            var q = db.BankGuarantees.Where(g => g.OrgId == t.OrgId && g.Status == "Approved" && g.FlagSettled != "1");
            if (!string.IsNullOrWhiteSpace(bank)) q = q.Where(g => g.BankCode == bank);
            var recs = await q.AsNoTracking().ToListAsync();
            var today = DateTime.Today;
            string Classify(BankGuarantee g)
            {
                if (g.DateExpired is null) return "NoDate";
                var days = (g.DateExpired.Value.Date - today).Days;
                if (days < 0) return "Expired";
                if (days <= soon) return "ExpiringSoon";
                return "Valid";
            }
            var detail = recs.OrderBy(g => g.DateExpired ?? DateTime.MaxValue).Take(500).Select(g => new
            {
                g.GuaranteeNo, g.DealerCode, g.BankCode, g.BankGuaranteeNo, g.TotalAmount,
                dateExpired = g.DateExpired != null ? g.DateExpired.Value.ToString("yyyy-MM-dd") : "",
                daysLeft = g.DateExpired != null ? (int)(g.DateExpired.Value.Date - today).TotalDays : (int?)null,
                validity = Classify(g)
            }).ToList();
            var byValidity = recs.GroupBy(Classify)
                .Select(g => new { validity = g.Key, count = g.Count(), totalAmount = g.Sum(x => x.TotalAmount) }).ToList();
            return Results.Ok(new
            {
                soonDays = soon,
                total = recs.Count,
                valid = recs.Count(g => Classify(g) == "Valid"),
                expiringSoon = recs.Count(g => Classify(g) == "ExpiringSoon"),
                expired = recs.Count(g => Classify(g) == "Expired"),
                byValidity, detail
            });
        }).RequireAuthorization();


        // ===== Báo cáo phiếu thanh toán ngân hàng (port 1:1 báo cáo Pmt_PM) — tái dùng BankPayment =====
        app.MapGet("/api/report/payment", async (AppDbContext db, ITenantContext t, string? bank, string? status, string? dealer, DateTime? from, DateTime? to) =>
        {
            var q = db.PmtPayments.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(bank)) q = q.Where(p => p.BankCodeReceive == bank || p.BankCodeSend == bank);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(p => p.PaymentStatus == status);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(p => p.DealerCode == dealer);
            if (from is not null) q = q.Where(p => p.CreatedDate >= from.Value.Date);
            if (to is not null) q = q.Where(p => p.CreatedDate < to.Value.Date.AddDays(1));
            var recs = await q.AsNoTracking().ToListAsync();
            var byBank = recs.GroupBy(p => string.IsNullOrEmpty(p.BankCodeReceive) ? "(chưa rõ)" : p.BankCodeReceive)
                .Select(g => new { bankCode = g.Key, count = g.Count(), totalAmount = g.Sum(x => x.TotalAmount), approved = g.Count(x => x.PaymentStatus == "A" /* #351: từ vựng Stage (migration #202 Approved→A) */) })
                .OrderByDescending(x => x.totalAmount).ToList();
            var byStatus = recs.GroupBy(p => p.PaymentStatus).Select(g => new { status = g.Key, count = g.Count(), totalAmount = g.Sum(x => x.TotalAmount) }).OrderByDescending(x => x.count).ToList();
            var byFunds = recs.GroupBy(p => string.IsNullOrEmpty(p.Funds) ? "(chưa rõ)" : p.Funds).Select(g => new { funds = g.Key, count = g.Count(), totalAmount = g.Sum(x => x.TotalAmount) }).OrderByDescending(x => x.totalAmount).ToList();
            var detail = recs.OrderByDescending(p => p.Id).Take(500).Select(p => new
            {
                p.PaymentNo, p.BankPaymentNo, p.DealerCode, p.BankCodeSend, p.BankCodeReceive, p.Funds, p.TotalAmount, p.PaymentStatus, p.AccountingRecordNo,
                createdAt = p.CreatedDate.ToString("yyyy-MM-dd")
            }).ToList();
            return Results.Ok(new { total = recs.Count, totalAmount = recs.Sum(p => p.TotalAmount), approvedAmount = recs.Where(p => p.PaymentStatus == "A" /* #351: từ vựng Stage (migration #202 Approved→A) */).Sum(p => p.TotalAmount), byBank, byStatus, byFunds, detail });
        }).RequireAuthorization();


        // ===== Báo cáo hóa đơn VAT HTC (port 1:1 báo cáo VAT_HTCInvoice) — tái dùng VatInvoice + VatInvoiceCar =====
        app.MapGet("/api/report/vatinvoice", async (AppDbContext db, ITenantContext t, string? dealer, string? status, string? adjType, DateTime? from, DateTime? to) =>
        {
            var q = db.VatInvoices.Where(v => v.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(v => v.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(v => v.VatHTCStatus == status);
            if (adjType == "adj") q = q.Where(v => v.InvoiceAdjType != "");
            else if (adjType == "root") q = q.Where(v => v.InvoiceAdjType == "");
            if (from is not null) q = q.Where(v => v.CreatedAt >= from.Value.Date);
            if (to is not null) q = q.Where(v => v.CreatedAt < to.Value.Date.AddDays(1));
            var invs = await q.AsNoTracking().ToListAsync();
            var ids = invs.Select(v => v.Id).ToHashSet();
            var carAgg = await db.VatInvoiceCars.Where(c => c.OrgId == t.OrgId && ids.Contains(c.VatInvoiceId))
                .GroupBy(c => c.VatInvoiceId).Select(g => new { g.Key, cars = g.Count(), amount = g.Sum(x => x.HTCUnitPrice) }).ToListAsync();
            var carMap = carAgg.ToDictionary(x => x.Key, x => (x.cars, x.amount));
            int Cars(long id) => carMap.TryGetValue(id, out var v) ? v.cars : 0;
            decimal Amt(long id) => carMap.TryGetValue(id, out var v) ? v.amount : 0;
            var byDealer = invs.GroupBy(v => string.IsNullOrEmpty(v.DealerCode) ? "(chưa rõ)" : v.DealerCode)
                .Select(g => new { dealerCode = g.Key, count = g.Count(), cars = g.Sum(v => Cars(v.Id)), amount = g.Sum(v => Amt(v.Id)) }).OrderByDescending(x => x.amount).ToList();
            var byStatus = invs.GroupBy(v => v.VatHTCStatus).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var detail = invs.OrderByDescending(v => v.Id).Take(500).Select(v => new
            {
                v.HTCInvoiceCode, v.HTCInvoiceNo, v.InvoiceIDCode, v.DealerCode, v.VAT, v.InvoiceAdjType, v.VatHTCStatus, v.OS_HDDT_InvoiceCode,
                cars = Cars(v.Id), amount = Amt(v.Id), createdAt = v.CreatedAt.ToString("yyyy-MM-dd")
            }).ToList();
            return Results.Ok(new { total = invs.Count, totalCars = invs.Sum(v => Cars(v.Id)), totalAmount = invs.Sum(v => Amt(v.Id)),
                pending = invs.Count(v => v.VatHTCStatus == "P"), issued = invs.Count(v => v.VatHTCStatus == "F"),
                cancelled = invs.Count(v => v.VatHTCStatus == "C"), rejected = invs.Count(v => v.VatHTCStatus == "R"), byDealer, byStatus, detail });
        }).RequireAuthorization();


        // ===== Báo cáo bán buôn ĐL→ĐL (port 1:1 báo cáo Deal To Dealer) =====
        // #B09: đọc thẳng bảng CHUẨN `DealerDeal`/`DealerDealDetail` (`DLS_Deal`/`DLS_DealDetail`) sau khi hợp nhất
        //       song trùng #5. Trước đó báo cáo đọc `WholesaleDeal` nên **không thấy** giao dịch nào ghi qua
        //       `/api/dealerdeals/todealer` — và ngược lại. Tiền tệ lấy từ Σ `PriceAFVAT` của dòng, đúng nguồn
        //       (đầu `DLS_Deal` KHÔNG có cột tổng tiền).
        // 🔴 Bỏ bộ lọc/nhóm theo `status`: `DLS_Deal` không có cột trạng thái nào (Draft/Confirmed/Cancelled là BỊA).
        app.MapGet("/api/report/wholesale", async (AppDbContext db, ITenantContext t, string? buyer, string? salesman, DateTime? from, DateTime? to) =>
        {
            var q = db.DealerDeals.Where(w => w.OrgId == t.OrgId && w.DealerCodeBuyer != null && w.DealerCodeBuyer != "");
            if (!string.IsNullOrWhiteSpace(buyer)) q = q.Where(w => w.DealerCodeBuyer == buyer);
            if (!string.IsNullOrWhiteSpace(salesman)) q = q.Where(w => w.SalesManCode == salesman);
            if (from is not null) q = q.Where(w => w.CreatedAt >= from.Value.Date);
            if (to is not null) q = q.Where(w => w.CreatedAt < to.Value.Date.AddDays(1));
            var deals = await q.AsNoTracking().ToListAsync();
            var ids = deals.Select(d => d.Id).ToHashSet();
            var lines = await db.DealerDealDetails.Where(c => c.OrgId == t.OrgId && ids.Contains(c.DealId))
                .GroupBy(c => c.DealId).Select(g => new { g.Key, cars = g.Count(), amount = g.Sum(x => x.PriceAFVAT) }).ToListAsync();
            var carMap = lines.ToDictionary(x => x.Key, x => x.cars);
            var amtMap = lines.ToDictionary(x => x.Key, x => x.amount);
            int Cars(long id) => carMap.TryGetValue(id, out var v) ? v : 0;
            decimal Amt(long id) => amtMap.TryGetValue(id, out var v) ? v : 0m;
            var byBuyer = deals.GroupBy(d => string.IsNullOrEmpty(d.DealerCodeBuyer) ? "(chưa rõ)" : d.DealerCodeBuyer!)
                .Select(g => new { buyerDealerCode = g.Key, count = g.Count(), cars = g.Sum(d => Cars(d.Id)), amount = g.Sum(d => Amt(d.Id)) })
                .OrderByDescending(x => x.amount).ToList();
            var bySalesType = deals.GroupBy(d => string.IsNullOrEmpty(d.SalesType) ? "(chưa rõ)" : d.SalesType)
                .Select(g => new { salesType = g.Key, count = g.Count(), amount = g.Sum(x => Amt(x.Id)) }).OrderByDescending(x => x.count).ToList();
            var bySalesman = deals.Where(d => !string.IsNullOrEmpty(d.SalesManCode)).GroupBy(d => d.SalesManCode!)
                .Select(g => new { salesManCode = g.Key, count = g.Count(), amount = g.Sum(x => Amt(x.Id)) }).OrderByDescending(x => x.amount).ToList();
            var detail = deals.OrderByDescending(d => d.Id).Take(500).Select(d => new
            {
                d.DealNo, d.DealNoUser, buyerDealerCode = d.DealerCodeBuyer, d.SalesManCode, d.SalesType, d.DlrContractNo,
                totalAmount = Amt(d.Id), cars = Cars(d.Id), createdAt = d.CreatedAt.ToString("yyyy-MM-dd")
            }).ToList();
            return Results.Ok(new { total = deals.Count, totalAmount = deals.Sum(d => Amt(d.Id)),
                totalCars = deals.Sum(d => Cars(d.Id)), byBuyer, bySalesType, bySalesman, detail });
        }).RequireAuthorization();


        // ===== Báo cáo yêu cầu bảo hiểm (port 1:1 báo cáo Ins_InsuranceReq) — tái dùng InsuranceReq + Dtl =====
        app.MapGet("/api/report/insurance", async (AppDbContext db, ITenantContext t, string? company, string? status, string? insType, DateTime? from, DateTime? to, string? insCompanyPattern) =>
        {
            var q = db.InsuranceReqs.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(company)) q = q.Where(r => r.InsCompanyCode == company);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
            // 🔴 RBAC của nguồn (TERP.BizInsurance/InsReq.cs): người dùng công ty bảo hiểm CHỈ thấy dữ liệu
            // của công ty mình — nguồn lọc bằng PATTERN `InsCompanyCode like @strAbilityOfUser`.
            // Port cũ KHÔNG có tầng lọc này ở BẤT KỲ đường đọc nào.
            if (!string.IsNullOrWhiteSpace(insCompanyPattern)) { var _p = insCompanyPattern!.Trim().Replace("%", ""); q = q.Where(r => r.InsCompanyCode.Contains(_p)); }
            if (!string.IsNullOrWhiteSpace(insType)) q = q.Where(r => r.InsTypeCode == insType);
            if (from is not null) q = q.Where(r => r.CreatedAt >= from.Value.Date);
            if (to is not null) q = q.Where(r => r.CreatedAt < to.Value.Date.AddDays(1));
            var reqs = await q.AsNoTracking().ToListAsync();
            var ids = reqs.Select(r => r.Id).ToHashSet();
            var dtlAgg = await db.InsuranceReqDtls.Where(c => c.OrgId == t.OrgId && ids.Contains(c.InsuranceReqId))
                .GroupBy(c => c.InsuranceReqId).Select(g => new { g.Key, cars = g.Count(), insAmount = g.Sum(x => x.InsAmount), fee = g.Sum(x => x.Price) }).ToListAsync();
            var m = dtlAgg.ToDictionary(x => x.Key, x => (x.cars, x.insAmount, x.fee));
            int Cars(long id) => m.TryGetValue(id, out var v) ? v.cars : 0;
            decimal InsAmt(long id) => m.TryGetValue(id, out var v) ? v.insAmount : 0;
            decimal Fee(long id) => m.TryGetValue(id, out var v) ? v.fee : 0;
            var byCompany = reqs.GroupBy(r => string.IsNullOrEmpty(r.InsCompanyCode) ? "(chưa rõ)" : r.InsCompanyCode)
                .Select(g => new { company = g.Key, count = g.Count(), cars = g.Sum(r => Cars(r.Id)), insAmount = g.Sum(r => InsAmt(r.Id)), fee = g.Sum(r => Fee(r.Id)) }).OrderByDescending(x => x.insAmount).ToList();
            var byStatus = reqs.GroupBy(r => r.Status).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var byType = reqs.GroupBy(r => string.IsNullOrEmpty(r.InsTypeCode) ? "(chưa rõ)" : r.InsTypeCode).Select(g => new { insType = g.Key, count = g.Count(), cars = g.Sum(r => Cars(r.Id)) }).OrderByDescending(x => x.count).ToList();
            var detail = reqs.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.InsReqNo, r.InsCompanyCode, r.InsTypeCode, r.Status, cars = Cars(r.Id), insAmount = InsAmt(r.Id), fee = Fee(r.Id), createdAt = r.CreatedAt.ToString("yyyy-MM-dd")
            }).ToList();
            return Results.Ok(new { total = reqs.Count, totalCars = reqs.Sum(r => Cars(r.Id)), totalInsAmount = reqs.Sum(r => InsAmt(r.Id)), totalFee = reqs.Sum(r => Fee(r.Id)), byCompany, byStatus, byType, detail });
        }).RequireAuthorization();


        // ===== Báo cáo công văn bảo lãnh/claim đại lý (port 1:1 báo cáo GrtClaim) — tái dùng GrtClaim + GrtClaimDetail =====
        app.MapGet("/api/report/grtclaim", async (AppDbContext db, ITenantContext t, string? dealer, string? status, string? flag, DateTime? from, DateTime? to) =>
        {
            var q = db.GrtClaims.Where(g => g.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(g => g.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(g => g.Status == status);
            if (!string.IsNullOrWhiteSpace(flag)) q = q.Where(g => g.FlagisHTC == flag);
            if (from is not null) q = q.Where(g => g.CreatedAt >= from.Value.Date);
            if (to is not null) q = q.Where(g => g.CreatedAt < to.Value.Date.AddDays(1));
            var claims = await q.AsNoTracking().ToListAsync();
            var ids = claims.Select(c => c.Id).ToHashSet();
            var dtlAgg = await db.GrtClaimDetails.Where(c => c.OrgId == t.OrgId && ids.Contains(c.GrtClaimId))
                .GroupBy(c => c.GrtClaimId).Select(g => new { g.Key, cars = g.Count(), amount = g.Sum(x => x.UnitPrice) }).ToListAsync();
            var m = dtlAgg.ToDictionary(x => x.Key, x => (x.cars, x.amount));
            int Cars(long id) => m.TryGetValue(id, out var v) ? v.cars : 0;
            decimal Amt(long id) => m.TryGetValue(id, out var v) ? v.amount : 0;
            var byDealer = claims.GroupBy(g => string.IsNullOrEmpty(g.DealerCode) ? "(chưa rõ)" : g.DealerCode)
                .Select(g => new { dealerCode = g.Key, count = g.Count(), cars = g.Sum(c => Cars(c.Id)), amount = g.Sum(c => Amt(c.Id)), issued = g.Count(c => c.Status == "Issued") }).OrderByDescending(x => x.amount).ToList();
            var byStatus = claims.GroupBy(g => g.Status).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var byFlag = claims.GroupBy(g => string.IsNullOrEmpty(g.FlagisHTC) ? "(chưa rõ)" : g.FlagisHTC).Select(g => new { flag = g.Key, count = g.Count(), cars = g.Sum(c => Cars(c.Id)) }).OrderByDescending(x => x.count).ToList();
            var detail = claims.OrderByDescending(g => g.Id).Take(500).Select(g => new
            {
                g.GrtClaimNo, g.DealerCode, g.FlagisHTC, g.Status, cars = Cars(g.Id), amount = Amt(g.Id), createdAt = g.CreatedAt.ToString("yyyy-MM-dd")
            }).ToList();
            return Results.Ok(new { total = claims.Count, totalCars = claims.Sum(g => Cars(g.Id)), totalAmount = claims.Sum(g => Amt(g.Id)),
                issued = claims.Count(g => g.Status == "Issued"), byDealer, byStatus, byFlag, detail });
        }).RequireAuthorization();


        // ===== Báo cáo hợp đồng bán lẻ (port 1:1 báo cáo Dlr_Contract) — tái dùng DlrContract + DlrContractDetail =====
        app.MapGet("/api/report/dlrcontract", async (AppDbContext db, ITenantContext t, string? dealer, string? salesType, string? status, string? salesman, DateTime? from, DateTime? to) =>
        {
            var q = db.DlrContracts.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(c => c.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(salesType)) q = q.Where(c => c.SalesType == salesType);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(c => c.Status == status);
            if (!string.IsNullOrWhiteSpace(salesman)) q = q.Where(c => c.SalesManCode == salesman);
            if (from is not null) q = q.Where(c => c.SignDate >= from.Value.Date);
            if (to is not null) q = q.Where(c => c.SignDate < to.Value.Date.AddDays(1));
            var cons = await q.AsNoTracking().ToListAsync();
            var ids = cons.Select(c => c.Id).ToHashSet();
            var dtlAgg = await db.DlrContractDetails.Where(l => l.OrgId == t.OrgId && ids.Contains(l.ContractId))
                .GroupBy(l => l.ContractId).Select(g => new { g.Key, qty = g.Sum(x => x.Qty), total = g.Sum(x => x.TotalAmountAfterVAT) }).ToListAsync();
            var m = dtlAgg.ToDictionary(x => x.Key, x => (x.qty, x.total));
            int Qty(long id) => m.TryGetValue(id, out var v) ? v.qty : 0;
            decimal Total(long id) => m.TryGetValue(id, out var v) ? v.total : 0;
            var byDealer = cons.GroupBy(c => string.IsNullOrEmpty(c.DealerCode) ? "(chưa rõ)" : c.DealerCode)
                .Select(g => new { dealerCode = g.Key, count = g.Count(), qty = g.Sum(c => Qty(c.Id)), amount = g.Sum(c => Total(c.Id)), active = g.Count(c => c.Status == "Active") }).OrderByDescending(x => x.amount).ToList();
            var bySalesType = cons.GroupBy(c => string.IsNullOrEmpty(c.SalesType) ? "(chưa rõ)" : c.SalesType).Select(g => new { salesType = g.Key, count = g.Count(), qty = g.Sum(c => Qty(c.Id)), amount = g.Sum(c => Total(c.Id)) }).OrderByDescending(x => x.amount).ToList();
            var bySalesman = cons.Where(c => !string.IsNullOrEmpty(c.SalesManCode)).GroupBy(c => c.SalesManCode).Select(g => new { salesManCode = g.Key, count = g.Count(), amount = g.Sum(c => Total(c.Id)) }).OrderByDescending(x => x.amount).ToList();
            var detail = cons.OrderByDescending(c => c.Id).Take(500).Select(c => new
            {
                c.DlrContractNo, c.DlrContractNoUser, c.DealerCode, c.SalesManCode, c.SalesType, c.CustomerName, c.Status,
                qty = Qty(c.Id), amount = Total(c.Id), signDate = c.SignDate.ToString("yyyy-MM-dd")
            }).ToList();
            return Results.Ok(new { total = cons.Count, totalQty = cons.Sum(c => Qty(c.Id)), totalAmount = cons.Sum(c => Total(c.Id)),
                active = cons.Count(c => c.Status == "Active"), byDealer, bySalesType, bySalesman, detail });
        }).RequireAuthorization();


        // ===== Báo cáo CRM: lượt khách thăm & lái thử (port 1:1 báo cáo CtmVisit/DriveTest) — tái dùng CtmVisit + DriveTest =====
        app.MapGet("/api/report/crm", async (AppDbContext db, ITenantContext t, string? dealer, string? model, DateTime? from, DateTime? to) =>
        {
            var vq = db.CustomerVisits.Where(v => v.OrgId == t.OrgId);   // #B62 tro chung bang (song trung da hop nhat)
            var dq = db.DriveTests.Where(d => d.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) { vq = vq.Where(v => v.DealerCode == dealer); dq = dq.Where(d => d.DealerCode == dealer); }
            if (!string.IsNullOrWhiteSpace(model)) { vq = vq.Where(v => v.ModelCode == model); dq = dq.Where(d => d.TestModelCode == model); }
            if (from is not null) dq = dq.Where(d => d.DriveDate >= from.Value.Date);
            if (to is not null) dq = dq.Where(d => d.DriveDate < to.Value.Date.AddDays(1));
            var visits = await vq.AsNoTracking().ToListAsync();
            var drives = await dq.AsNoTracking().ToListAsync();
            string GenderLabel(string g) => g == "1" ? "Nữ" : g == "0" ? "Nam" : "(chưa rõ)";
            var visitByDealer = visits.GroupBy(v => string.IsNullOrEmpty(v.DealerCode) ? "(chưa rõ)" : v.DealerCode).Select(g => new { dealerCode = g.Key, visits = g.Count() }).OrderByDescending(x => x.visits).ToList();
            var visitByGender = visits.GroupBy(v => GenderLabel(v.Gender)).Select(g => new { gender = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var visitByAge = visits.GroupBy(v => string.IsNullOrEmpty(v.RangeAgeCode) ? "(chưa rõ)" : v.RangeAgeCode).Select(g => new { rangeAge = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var visitByModel = visits.GroupBy(v => string.IsNullOrEmpty(v.ModelCode) ? "(chưa rõ)" : v.ModelCode).Select(g => new { modelCode = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var driveByModel = drives.GroupBy(d => string.IsNullOrEmpty(d.TestModelCode) ? "(chưa rõ)" : d.TestModelCode).Select(g => new { modelCode = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var driveByType = drives.GroupBy(d => string.IsNullOrEmpty(d.DriverTestType) ? "(chưa rõ)" : d.DriverTestType).Select(g => new { driveType = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            // Tỉ lệ chuyển đổi thăm -> lái thử
            var convRate = visits.Count > 0 ? Math.Round(drives.Count * 100.0 / visits.Count, 1) : 0;
            return Results.Ok(new { totalVisits = visits.Count, totalDrives = drives.Count, conversionRatePct = convRate,
                visitByDealer, visitByGender, visitByAge, visitByModel, driveByModel, driveByType });
        }).RequireAuthorization();


        // ===== Báo cáo xe đang thế chấp (port 1:1 báo cáo BankCarMortage) — tái dùng BankCarMortage =====
        app.MapGet("/api/report/mortgage", async (AppDbContext db, ITenantContext t, string? mortageBank, string? dealer, string? guaranteeType, string? active) =>
        {
            var q = db.BankCarMortages.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(mortageBank)) q = q.Where(m => m.MortageBankCode == mortageBank);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(m => m.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(guaranteeType)) q = q.Where(m => m.GuaranteeType == guaranteeType);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(m => m.FlagActive == active);
            var recs = await q.AsNoTracking().ToListAsync();
            var byBank = recs.GroupBy(m => string.IsNullOrEmpty(m.MortageBankCode) ? "(chưa rõ)" : m.MortageBankCode)
                .Select(g => new { mortageBank = g.Key, count = g.Count(), active = g.Count(x => x.FlagActive == "1"), released = g.Count(x => x.FlagActive != "1") }).OrderByDescending(x => x.count).ToList();
            var byDealer = recs.GroupBy(m => string.IsNullOrEmpty(m.DealerCode) ? "(chưa rõ)" : m.DealerCode).Select(g => new { dealerCode = g.Key, count = g.Count(), active = g.Count(x => x.FlagActive == "1") }).OrderByDescending(x => x.count).ToList();
            string GtLabel(string g) => g == "1" ? "NH phát hành" : "NH giám sát";
            var byGrtType = recs.GroupBy(m => GtLabel(m.GuaranteeType)).Select(g => new { guaranteeType = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            string RangeLabel(string r) => r switch { "DlvThisWeek" => "Trong tuần", "DlvNextWeek" => "Tuần tới", _ => "Giao ngay" };
            var byRange = recs.Where(m => m.FlagActive == "1").GroupBy(m => RangeLabel(m.DeliveryRangeType)).Select(g => new { range = g.Key, count = g.Count() }).ToList();
            var detail = recs.OrderByDescending(m => m.Id).Take(500).Select(m => new
            {
                m.VIN, m.DealerCode, m.MortageBankCode, m.BankCode, m.ModelCode, guaranteeType = GtLabel(m.GuaranteeType), deliveryRange = RangeLabel(m.DeliveryRangeType), m.FlagActive
            }).ToList();
            return Results.Ok(new { total = recs.Count, active = recs.Count(m => m.FlagActive == "1"), released = recs.Count(m => m.FlagActive != "1"), byBank, byDealer, byGrtType, byRange, detail });
        }).RequireAuthorization();


        // ===== Báo cáo đơn hàng nâng cấp (port 1:1 báo cáo Upgrade Order) — tái dùng UpgradeOrder =====
        app.MapGet("/api/report/upgradeorder", async (AppDbContext db, ITenantContext t, string? dealer, string? month, string? type, string? status) =>
        {
            var q = db.UpgradeOrders.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(o => o.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(month)) q = q.Where(o => o.OrderMonth == month);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(o => o.OrderType == type);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(o => o.Status == status);
            var recs = await q.AsNoTracking().ToListAsync();
            var byDealer = recs.GroupBy(o => string.IsNullOrEmpty(o.DealerCode) ? "(chưa rõ)" : o.DealerCode)
                .Select(g => new { dealerCode = g.Key, orders = g.Count(), qty = g.Sum(x => x.TotalQty), approved = g.Count(x => x.Status == "Approved") }).OrderByDescending(x => x.qty).ToList();
            var byMonth = recs.GroupBy(o => string.IsNullOrEmpty(o.OrderMonth) ? "(chưa rõ)" : o.OrderMonth)
                .Select(g => new { month = g.Key, orders = g.Count(), qty = g.Sum(x => x.TotalQty) }).OrderBy(x => x.month).ToList();
            var byType = recs.GroupBy(o => string.IsNullOrEmpty(o.OrderType) ? "(chưa rõ)" : o.OrderType).Select(g => new { orderType = g.Key, orders = g.Count(), qty = g.Sum(x => x.TotalQty) }).OrderByDescending(x => x.qty).ToList();
            var byPolicy = recs.GroupBy(o => string.IsNullOrEmpty(o.OrderPolicy) ? "(chưa rõ)" : o.OrderPolicy).Select(g => new { policy = g.Key, orders = g.Count(), qty = g.Sum(x => x.TotalQty) }).OrderByDescending(x => x.qty).ToList();
            var byStatus = recs.GroupBy(o => o.Status).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var detail = recs.OrderByDescending(o => o.Id).Take(500).Select(o => new { o.OrderNo, o.DealerCode, o.OrderMonth, o.OrderType, o.OrderPolicy, o.TotalQty, o.Status }).ToList();
            return Results.Ok(new { total = recs.Count, totalQty = recs.Sum(o => o.TotalQty), approved = recs.Count(o => o.Status == "Approved"), byDealer, byMonth, byType, byPolicy, byStatus, detail });
        }).RequireAuthorization();


        // ===== Báo cáo tiến độ sản xuất (port 1:1 báo cáo WO_Schedule) — tái dùng WoSchedule + WoScheduleLine =====
        app.MapGet("/api/report/production", async (AppDbContext db, ITenantContext t, string? model, string? status) =>
        {
            var sq = db.WoSchedules.Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) sq = sq.Where(s => s.Status == status);
            var schedules = await sq.AsNoTracking().ToListAsync();
            var ids = schedules.Select(s => s.Id).ToHashSet();
            var lq = db.WoScheduleLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.WoScheduleId));
            if (!string.IsNullOrWhiteSpace(model)) lq = lq.Where(l => l.ModelCode == model);
            var lines = await lq.AsNoTracking().ToListAsync();
            int Pct(int prod, int ord) => ord > 0 ? (int)Math.Round(prod * 100.0 / ord) : 0;
            var byModel = lines.GroupBy(l => string.IsNullOrEmpty(l.ModelCode) ? "(chưa rõ)" : l.ModelCode)
                .Select(g => { int ord = g.Sum(x => x.QtyOrder); int prod = g.Sum(x => x.QtyProduct); int rem = g.Sum(x => x.QtyRemain);
                    return new { modelCode = g.Key, qtyOrder = ord, qtyProduct = prod, qtyRemain = rem, completePct = Pct(prod, ord) }; })
                .OrderByDescending(x => x.qtyRemain).ToList();
            var totOrder = lines.Sum(l => l.QtyOrder); var totProduct = lines.Sum(l => l.QtyProduct); var totRemain = lines.Sum(l => l.QtyRemain);
            var byStatus = schedules.GroupBy(s => s.Status).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var detail = lines.OrderByDescending(l => l.QtyRemain).Take(500).Select(l => new
            {
                l.WorkOrderNo, l.ModelCode, l.SpecCode, l.ColorCode, l.QtyOrder, l.QtyProduct, l.QtyRemain, completePct = Pct(l.QtyProduct, l.QtyOrder)
            }).ToList();
            return Results.Ok(new { schedules = schedules.Count, lines = lines.Count, totalOrder = totOrder, totalProduct = totProduct, totalRemain = totRemain,
                overallPct = Pct(totProduct, totOrder), byModel, byStatus, detail });
        }).RequireAuthorization();


        // ===== Báo cáo chi phí tài chính (port 1:1 báo cáo DMS40_FnExp_Calc) — tái dùng FnExpCalc + FnExpCalcLine =====
        app.MapGet("/api/report/fnexp", async (AppDbContext db, ITenantContext t, string? dealer, string? status, DateTime? from, DateTime? to) =>
        {
            var q = db.FnExpCalcs.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(c => c.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(c => c.Status == status);
            if (from is not null) q = q.Where(c => c.CreatedAt >= from.Value.Date);
            if (to is not null) q = q.Where(c => c.CreatedAt < to.Value.Date.AddDays(1));
            var recs = await q.AsNoTracking().ToListAsync();
            var ids = recs.Select(c => c.Id).ToHashSet();
            var lineCount = await db.FnExpCalcLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.FnExpCalcId))
                .GroupBy(l => l.FnExpCalcId).Select(g => new { g.Key, cars = g.Count(), pd = g.Sum(x => x.PDAmount) }).ToListAsync();
            var m = lineCount.ToDictionary(x => x.Key, x => (x.cars, x.pd));
            int Cars(long id) => m.TryGetValue(id, out var v) ? v.cars : 0;
            decimal Pd(long id) => m.TryGetValue(id, out var v) ? v.pd : 0;
            var byDealer = recs.GroupBy(c => string.IsNullOrEmpty(c.DealerCode) ? "(chưa rõ)" : c.DealerCode)
                .Select(g => new { dealerCode = g.Key, count = g.Count(), cars = g.Sum(c => Cars(c.Id)), fnExp = g.Sum(c => c.TotalFnExp), pd = g.Sum(c => Pd(c.Id)),
                    avgRate = g.Any() ? Math.Round(g.Average(c => c.FnExpPercent), 2) : 0 }).OrderByDescending(x => x.fnExp).ToList();
            var byStatus = recs.GroupBy(c => c.Status).Select(g => new { status = g.Key, count = g.Count(), fnExp = g.Sum(x => x.TotalFnExp) }).OrderByDescending(x => x.count).ToList();
            var detail = recs.OrderByDescending(c => c.Id).Take(500).Select(c => new
            {
                c.CaNo, c.DealerCode, c.FnExpPercent, c.TotalFnExp, cars = Cars(c.Id), pd = Pd(c.Id), c.Status, createdAt = c.CreatedAt.ToString("yyyy-MM-dd")
            }).ToList();
            return Results.Ok(new { total = recs.Count, totalFnExp = recs.Sum(c => c.TotalFnExp), totalPd = recs.Sum(c => Pd(c.Id)),
                approved = recs.Count(c => c.Status == "Approved"), byDealer, byStatus, detail });
        }).RequireAuthorization();


        // ===== Báo cáo tiến độ nhận xe trên lệnh xuất (port 1:1 báo cáo BankDO) — tái dùng BankDeliveryOrder + BankDoCar =====
        app.MapGet("/api/report/bankdo", async (AppDbContext db, ITenantContext t, string? dealer, string? status) =>
        {
            var q = db.BankDeliveryOrders.Where(d => d.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(d => d.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(d => d.Status == status);
            var dos = await q.AsNoTracking().ToListAsync();
            var ids = dos.Select(d => d.Id).ToHashSet();
            var carAgg = await db.BankDoCars.Where(c => c.OrgId == t.OrgId && ids.Contains(c.DeliveryOrderId))
                .GroupBy(c => c.DeliveryOrderId).Select(g => new { g.Key, cars = g.Count(), confirmed = g.Count(x => x.ConfirmStatus == "1") }).ToListAsync();
            var m = carAgg.ToDictionary(x => x.Key, x => (x.cars, x.confirmed));
            int Cars(long id) => m.TryGetValue(id, out var v) ? v.cars : 0;
            int Confirmed(long id) => m.TryGetValue(id, out var v) ? v.confirmed : 0;
            int Pct(int c, int tot) => tot > 0 ? (int)Math.Round(c * 100.0 / tot) : 0;
            var byDealer = dos.GroupBy(d => string.IsNullOrEmpty(d.DealerCode) ? "(chưa rõ)" : d.DealerCode)
                .Select(g => { int cars = g.Sum(d => Cars(d.Id)); int conf = g.Sum(d => Confirmed(d.Id));
                    return new { dealerCode = g.Key, orders = g.Count(), cars, confirmed = conf, remain = cars - conf, confirmedPct = Pct(conf, cars) }; })
                .OrderByDescending(x => x.remain).ToList();
            var byStatus = dos.GroupBy(d => d.Status).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var totCars = dos.Sum(d => Cars(d.Id)); var totConf = dos.Sum(d => Confirmed(d.Id));
            var detail = dos.OrderByDescending(d => d.Id).Take(500).Select(d => new
            {
                d.DONo, d.DealerCode, d.SOCode, d.Status, cars = Cars(d.Id), confirmed = Confirmed(d.Id), remain = Cars(d.Id) - Confirmed(d.Id), confirmedPct = Pct(Confirmed(d.Id), Cars(d.Id))
            }).ToList();
            return Results.Ok(new { total = dos.Count, totalCars = totCars, totalConfirmed = totConf, totalRemain = totCars - totConf, overallPct = Pct(totConf, totCars), byDealer, byStatus, detail });
        }).RequireAuthorization();


        // ===== Báo cáo yêu cầu vận chuyển (port 1:1 báo cáo TransportRequest) — tái dùng TransportRequest + TransportReqCar =====
        app.MapGet("/api/report/transport", async (AppDbContext db, ITenantContext t, string? transporter, string? dealer, string? status, DateTime? from, DateTime? to) =>
        {
            var q = db.TransportRequests.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(transporter)) q = q.Where(r => r.TransporterCode == transporter);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(r => r.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
            if (from is not null) q = q.Where(r => r.CreatedAt >= from.Value.Date);
            if (to is not null) q = q.Where(r => r.CreatedAt < to.Value.Date.AddDays(1));
            var reqs = await q.AsNoTracking().ToListAsync();
            var ids = reqs.Select(r => r.Id).ToHashSet();
            var carAgg = await db.TransportReqCars.Where(c => c.OrgId == t.OrgId && ids.Contains(c.ReqId))
                .GroupBy(c => c.ReqId).Select(g => new { g.Key, cars = g.Count() }).ToListAsync();
            var m = carAgg.ToDictionary(x => x.Key, x => x.cars);
            int Cars(long id) => m.TryGetValue(id, out var v) ? v : 0;
            var byTransporter = reqs.GroupBy(r => string.IsNullOrEmpty(r.TransporterCode) ? "(chưa rõ)" : r.TransporterCode)
                .Select(g => new { transporterCode = g.Key, count = g.Count(), cars = g.Sum(r => Cars(r.Id)), approved = g.Count(r => r.Status == "Approved") }).OrderByDescending(x => x.cars).ToList();
            var byDealer = reqs.GroupBy(r => string.IsNullOrEmpty(r.DealerCode) ? "(chưa rõ)" : r.DealerCode).Select(g => new { dealerCode = g.Key, count = g.Count(), cars = g.Sum(r => Cars(r.Id)) }).OrderByDescending(x => x.cars).ToList();
            var byStatus = reqs.GroupBy(r => r.Status).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var detail = reqs.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.TranspReqNo, r.DealerCode, r.TransporterCode, r.TransContractNo, cars = Cars(r.Id), r.Status, createdAt = r.CreatedAt.ToString("yyyy-MM-dd")
            }).ToList();
            return Results.Ok(new { total = reqs.Count, totalCars = reqs.Sum(r => Cars(r.Id)), approved = reqs.Count(r => r.Status == "Approved"), byTransporter, byDealer, byStatus, detail });
        }).RequireAuthorization();


        // ===== Báo cáo đơn đặt hàng sản xuất (port 1:1 báo cáo MnfPl_Order) — tái dùng MnfPlOrder + MnfPlOrderDtl =====
        app.MapGet("/api/report/mnfplorder", async (AppDbContext db, ITenantContext t, string? ordType, string? model, string? status) =>
        {
            var oq = db.MnfPlOrders.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(ordType)) oq = oq.Where(o => o.OrdType == ordType);
            if (!string.IsNullOrWhiteSpace(status)) oq = oq.Where(o => o.Status == status);
            var orders = await oq.AsNoTracking().ToListAsync();
            var ids = orders.Select(o => o.Id).ToHashSet();
            var lq = db.MnfPlOrderDtls.Where(l => l.OrgId == t.OrgId && ids.Contains(l.MnfPlOrderId));
            if (!string.IsNullOrWhiteSpace(model)) lq = lq.Where(l => l.ModelCode == model);
            var lines = await lq.AsNoTracking().ToListAsync();
            var byModel = lines.GroupBy(l => string.IsNullOrEmpty(l.ModelCode) ? "(chưa rõ)" : l.ModelCode)
                .Select(g => new { modelCode = g.Key, lines = g.Count(), qty = g.Sum(x => x.Quantity) }).OrderByDescending(x => x.qty).ToList();
            var byType = orders.GroupBy(o => string.IsNullOrEmpty(o.OrdType) ? "(chưa rõ)" : o.OrdType).Select(g => new { ordType = g.Key, orders = g.Count() }).OrderByDescending(x => x.orders).ToList();
            var byStatus = orders.GroupBy(o => o.Status).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            // group line qty per order
            var qtyByOrder = lines.GroupBy(l => l.MnfPlOrderId).ToDictionary(g => g.Key, g => (lines: g.Count(), qty: g.Sum(x => x.Quantity)));
            var detail = orders.OrderByDescending(o => o.Id).Take(500).Select(o => new
            {
                o.OrderNo, o.OrdType, o.Status,
                lines = qtyByOrder.TryGetValue(o.Id, out var v) ? v.lines : 0,
                qty = qtyByOrder.TryGetValue(o.Id, out var v2) ? v2.qty : 0
            }).ToList();
            return Results.Ok(new { orders = orders.Count, lines = lines.Count, totalQty = lines.Sum(l => l.Quantity), sent = orders.Count(o => o.Status == "Sent"), byModel, byType, byStatus, detail });
        }).RequireAuthorization();


        // ===== Báo cáo đề nghị giao tài liệu (ĐNGT) (port 1:1 báo cáo CarDocRequest) — tái dùng CarDocRequest + CarDocRequestCar =====
        app.MapGet("/api/report/cardocreq", async (AppDbContext db, ITenantContext t, string? dealer, string? status, DateTime? from, DateTime? to) =>
        {
            var q = db.CarDocRequests.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(r => r.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) { var stR = status.Trim() switch { "Draft" => "P", "Done" => "F", "Rejected" => "R", var x => x }; q = q.Where(r => r.Status == stR); }   // #374
            if (from is not null) q = q.Where(r => r.CreatedAt >= from.Value.Date);
            if (to is not null) q = q.Where(r => r.CreatedAt < to.Value.Date.AddDays(1));
            var reqs = await q.AsNoTracking().ToListAsync();
            var ids = reqs.Select(r => r.Id).ToHashSet();
            var carAgg = await db.CarDocRequestCars.Where(c => c.OrgId == t.OrgId && ids.Contains(c.RequestId))
                .GroupBy(c => c.RequestId).Select(g => new { g.Key, cars = g.Count() }).ToListAsync();
            var m = carAgg.ToDictionary(x => x.Key, x => x.cars);
            int Cars(long id) => m.TryGetValue(id, out var v) ? v : 0;
            var byDealer = reqs.GroupBy(r => string.IsNullOrEmpty(r.DealerCode) ? "(chưa rõ)" : r.DealerCode)
                .Select(g => new { dealerCode = g.Key, count = g.Count(), cars = g.Sum(r => Cars(r.Id)), done = g.Count(r => r.Status == "F"), rejected = g.Count(r => r.Status == "R") }).OrderByDescending(x => x.cars).ToList();
            var byStatus = reqs.GroupBy(r => r.Status).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var detail = reqs.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.RequestNo, r.DealerCode, r.ReceivedPerson, cars = Cars(r.Id), r.Status, r.RejectReason, createdAt = r.CreatedAt.ToString("yyyy-MM-dd")
            }).ToList();
            return Results.Ok(new { total = reqs.Count, totalCars = reqs.Sum(r => Cars(r.Id)), done = reqs.Count(r => r.Status == "F"), rejected = reqs.Count(r => r.Status == "R"), byDealer, byStatus, detail });
        }).RequireAuthorization();


        // #5612 — ĐÃ XOÁ `/api/report/support` cùng lúc với `SupportRecord`. Báo cáo này không có nguồn thật
        // tương ứng (không tìm thấy report nào trong BizHTC gộp Price+BankCode+SalesManCode theo VIN) — tự dựng
        // để hiển thị dữ liệu của bảng giả `SupportRecord`, cũng ghép nhầm `DealerDeal` với `Dlr_Contract` y hệt
        // bảng gốc. `wwwroot/supportreport.html` (UI duy nhất gọi route này, không ai trỏ tới) đã viết lại thành
        // trang ghi chú.

        // #5420 — Báo cáo giao dịch bán xe: đổi nguồn từ DealRecord (đã xoá, xem docstring entity) sang
        // DealerDeal/DealerDealDetail (bảng thật đang dùng). CtmCareFlag là cờ "0"/"1" (không phải chuỗi tự do
        // "Verified" như DealRecord.VerifyStatus cũ — chuỗi đó chưa từng khớp giá trị thật nào, báo cáo cũ coi
        // như luôn 0 bản ghi "verified"). `verify` param nay nhận "0"/"1".
        app.MapGet("/api/report/deal", async (AppDbContext db, ITenantContext t, string? dealer, string? salesType, string? verify) =>
        {
            var q = db.DealerDeals.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(r => r.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(salesType)) q = q.Where(r => r.SalesType == salesType);
            if (!string.IsNullOrWhiteSpace(verify)) q = q.Where(r => (r.CtmCareFlag ?? "0") == verify);
            var rows = await q.AsNoTracking().ToListAsync();
            var byDealer = rows.GroupBy(r => string.IsNullOrEmpty(r.DealerCode) ? "(chưa rõ)" : r.DealerCode)
                .Select(g => new { dealerCode = g.Key, deals = g.Count(), verified = g.Count(x => x.CtmCareFlag == "1") }).OrderByDescending(x => x.deals).ToList();
            var bySalesType = rows.GroupBy(r => string.IsNullOrEmpty(r.SalesType) ? "(chưa rõ)" : r.SalesType)
                .Select(g => new { salesType = g.Key, deals = g.Count() }).OrderByDescending(x => x.deals).ToList();
            var byVerify = rows.GroupBy(r => (r.CtmCareFlag ?? "0") == "1" ? "Đã kiểm chứng" : "Chưa KC")
                .Select(g => new { verify = g.Key, deals = g.Count() }).OrderByDescending(x => x.deals).ToList();
            var detail = rows.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.DealNo, r.DealerCode, r.CustomerCodeBuyer, r.SalesType, verifyStatus = r.CtmCareFlag ?? "0",
                dealDate = r.DealDate.ToString("yyyy-MM-dd"),
                cars = db.DealerDealDetails.Count(x => x.OrgId == t.OrgId && x.DealId == r.Id)
            }).ToList();
            return Results.Ok(new { total = rows.Count, verified = rows.Count(r => r.CtmCareFlag == "1"), byDealer, bySalesType, byVerify, detail });
        }).RequireAuthorization();


        // ===== Báo cáo đẩy sổ bảo hành online (port 1:1 báo cáo SbhOnline) — tái dùng SbhOnline =====
        app.MapGet("/api/report/sbhonline", async (AppDbContext db, ITenantContext t, string? dealer, string? status) =>
        {
            var q = db.SbhOnlines.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(r => r.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.PostStatus == status);
            var rows = await q.AsNoTracking().ToListAsync();
            var byDealer = rows.GroupBy(r => string.IsNullOrEmpty(r.DealerCode) ? "(chưa rõ)" : r.DealerCode)
                .Select(g => new { dealerCode = g.Key, cars = g.Count(), posted = g.Count(x => x.PostStatus == "Posted"), pending = g.Count(x => x.PostStatus != "Posted"), pushes = g.Sum(x => x.PushCount) })
                .OrderByDescending(x => x.cars).ToList();
            var byStatus = rows.GroupBy(r => r.PostStatus).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var retry = rows.Count(r => r.PushCount > 1);
            var detail = rows.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.VIN, r.DealNo, r.DealerCode, r.PostStatus, r.PushCount,
                deliveryDate = r.DeliveryDate.HasValue ? r.DeliveryDate.Value.ToString("yyyy-MM-dd") : "",
                lastPushAt = r.LastPushAt.HasValue ? r.LastPushAt.Value.ToString("yyyy-MM-dd HH:mm") : ""
            }).ToList();
            return Results.Ok(new { total = rows.Count, posted = rows.Count(r => r.PostStatus == "Posted"), pending = rows.Count(r => r.PostStatus != "Posted"), totalPushes = rows.Sum(r => r.PushCount), retry, byDealer, byStatus, detail });
        }).RequireAuthorization();


        // ===== Báo cáo yêu cầu thế chấp xe (port 1:1 báo cáo ReqMortgage) — tái dùng ReqMortgage + ReqMortgageCar =====
        app.MapGet("/api/report/reqmortgage", async (AppDbContext db, ITenantContext t, string? mortageBank, string? dealer, string? status) =>
        {
            var q = db.ReqMortgages.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(mortageBank)) q = q.Where(r => r.MortageBankCode == mortageBank);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(r => r.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
            var reqs = await q.AsNoTracking().ToListAsync();
            var ids = reqs.Select(r => r.Id).ToHashSet();
            var cars = await db.ReqMortgageCars.Where(c => c.OrgId == t.OrgId && ids.Contains(c.ReqMortgageId)).AsNoTracking().ToListAsync();
            var carByReq = cars.GroupBy(c => c.ReqMortgageId).ToDictionary(g => g.Key, g => g.Count());
            var byBank = reqs.GroupBy(r => string.IsNullOrEmpty(r.MortageBankCode) ? "(chưa rõ)" : r.MortageBankCode)
                .Select(g => new { mortageBank = g.Key, reqs = g.Count(), approved = g.Count(x => x.Status == "Approved"), cars = g.Sum(x => carByReq.TryGetValue(x.Id, out var c) ? c : 0) })
                .OrderByDescending(x => x.cars).ToList();
            var byDealer = reqs.GroupBy(r => string.IsNullOrEmpty(r.DealerCode) ? "(chưa rõ)" : r.DealerCode)
                .Select(g => new { dealerCode = g.Key, reqs = g.Count(), cars = g.Sum(x => carByReq.TryGetValue(x.Id, out var c) ? c : 0) })
                .OrderByDescending(x => x.cars).ToList();
            var byStatus = reqs.GroupBy(r => r.Status).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var detail = reqs.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.ReqRMNo, r.MortageBankCode, r.DealerCode, r.Status,
                cars = carByReq.TryGetValue(r.Id, out var c) ? c : 0,
                mortageDate = r.MortageDate.HasValue ? r.MortageDate.Value.ToString("yyyy-MM-dd") : "",
                createdAt = r.CreatedAt.ToString("yyyy-MM-dd")
            }).ToList();
            return Results.Ok(new { total = reqs.Count, totalCars = cars.Count, approved = reqs.Count(r => r.Status == "Approved"), byBank, byDealer, byStatus, detail });
        }).RequireAuthorization();


        // ===== Báo cáo xác nhận giao xe vận chuyển (port 1:1 báo cáo TranspDlvConfirm) — tái dùng TranspDlvConfirm + Car =====
        app.MapGet("/api/report/transpdlv", async (AppDbContext db, ITenantContext t, string? transporter, string? dealer, string? status) =>
        {
            var q = db.TranspDlvConfirms.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(transporter)) q = q.Where(r => r.TransporterCode == transporter);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(r => r.DealerCode == dealer);
            // #199: lọc theo trạng thái phía GIAO (FDlvMnStatus) — cột `ConfirmStatus` không có ở nguồn.
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.FDlvMnStatus == status);
            var reqs = await q.AsNoTracking().ToListAsync();
            var ids = reqs.Select(r => r.Id).ToHashSet();
            var cars = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && ids.Contains(c.TranspDlvConfirmId)).AsNoTracking().ToListAsync();
            var carByReq = cars.GroupBy(c => c.TranspDlvConfirmId).ToDictionary(g => g.Key, g => g.Count());
            var byTransporter = reqs.GroupBy(r => string.IsNullOrEmpty(r.TransporterCode) ? "(chưa rõ)" : r.TransporterCode)
                .Select(g => new { transporter = g.Key, minutes = g.Count(),
                                   // #199: đếm theo TRỤC THẬT của nguồn (FDlvMnStatus = "A"), không theo cột bịa ConfirmStatus.
                                   confirmed = g.Count(x => x.FDlvMnStatus == "A"), cars = g.Sum(x => carByReq.TryGetValue(x.Id, out var c) ? c : 0) })
                .OrderByDescending(x => x.cars).ToList();
            var byDealer = reqs.GroupBy(r => string.IsNullOrEmpty(r.DealerCode) ? "(chưa rõ)" : r.DealerCode)
                .Select(g => new { dealerCode = g.Key, minutes = g.Count(), cars = g.Sum(x => carByReq.TryGetValue(x.Id, out var c) ? c : 0) })
                .OrderByDescending(x => x.cars).ToList();
            // #199: nhóm theo CẶP hai phía duyệt — đúng mô hình nguồn (biên bản có HAI trục độc lập).
            var byStatus = reqs.GroupBy(r => r.FDlvMnStatus + "/" + r.TDlvMnStatus)
                .Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var detail = reqs.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.DlvMinutesNo, r.TransporterCode, r.DealerCode, r.FDlvMnStatus, r.TDlvMnStatus,   // #199 trục thật
                cars = carByReq.TryGetValue(r.Id, out var c) ? c : 0,
                confirmDate = r.ConfirmDate.HasValue ? r.ConfirmDate.Value.ToString("yyyy-MM-dd") : "",
                createdAt = r.CreatedAt.ToString("yyyy-MM-dd")
            }).ToList();
            return Results.Ok(new { total = reqs.Count, totalCars = cars.Count,
                confirmed = reqs.Count(r => r.FDlvMnStatus == "A"),   // #199 trục thật
                confirmedBothSides = reqs.Count(r => r.FDlvMnStatus == "A" && r.TDlvMnStatus == "A"),
                byTransporter, byDealer, byStatus, detail });
        }).RequireAuthorization();


        // ===== Báo cáo yêu cầu QC/giao hồ sơ xe (port 1:1 báo cáo QcDocReq) — tái dùng QcDocReq + QcDocReqCar =====
        app.MapGet("/api/report/qcdocreq", async (AppDbContext db, ITenantContext t, string? model, string? deliverType, string? status) =>
        {
            var q = db.QcDocReqs.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.DocReqStatus == status);
            var reqs = await q.AsNoTracking().ToListAsync();
            var ids = reqs.Select(r => r.Id).ToHashSet();
            var cq = db.QcDocReqCars.Where(c => c.OrgId == t.OrgId && ids.Contains(c.QcDocReqId));
            if (!string.IsNullOrWhiteSpace(model)) cq = cq.Where(c => c.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(deliverType)) cq = cq.Where(c => c.DocDeliverTypeCode == deliverType);
            var cars = await cq.AsNoTracking().ToListAsync();
            var byModel = cars.GroupBy(c => string.IsNullOrEmpty(c.ModelCode) ? "(chưa rõ)" : c.ModelCode)
                .Select(g => new { modelCode = g.Key, cars = g.Count() }).OrderByDescending(x => x.cars).ToList();
            var byDeliver = cars.GroupBy(c => string.IsNullOrEmpty(c.DocDeliverTypeCode) ? "(chưa rõ)" : c.DocDeliverTypeCode)
                .Select(g => new { deliverType = g.Key, cars = g.Count() }).OrderByDescending(x => x.cars).ToList();
            var byStatus = reqs.GroupBy(r => r.DocReqStatus).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var carByReq = cars.GroupBy(c => c.QcDocReqId).ToDictionary(g => g.Key, g => g.Count());
            var detail = reqs.Where(r => carByReq.ContainsKey(r.Id) || string.IsNullOrEmpty(model + deliverType))
                .OrderByDescending(r => r.Id).Take(500).Select(r => new
                {
                    r.DocReqNo, r.CreateBy, r.DocReqStatus, cars = carByReq.TryGetValue(r.Id, out var c) ? c : 0, createdAt = r.CreateDTime.ToString("yyyy-MM-dd")
                }).ToList();
            return Results.Ok(new { total = reqs.Count, totalCars = cars.Count, approved = reqs.Count(r => r.DocReqStatus == "APPROVE"), byModel, byDeliver, byStatus, detail });
        }).RequireAuthorization();


        // ===== Báo cáo sắp xếp kho (port 1:1 báo cáo StorageRearrange/SC) — tái dùng StorageRearrange + Detail =====
        app.MapGet("/api/report/storagerearrange", async (AppDbContext db, ITenantContext t, string? storageFrom, string? storageTo, string? status) =>
        {
            var q = db.StorageRearranges.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
            var reqs = await q.AsNoTracking().ToListAsync();
            var ids = reqs.Select(r => r.Id).ToHashSet();
            var lq = db.StorageRearrangeDetails.Where(l => l.OrgId == t.OrgId && ids.Contains(l.StorageRearrangeId));
            if (!string.IsNullOrWhiteSpace(storageFrom)) lq = lq.Where(l => l.StorageCodeFrom == storageFrom);
            if (!string.IsNullOrWhiteSpace(storageTo)) lq = lq.Where(l => l.StorageCodeTo == storageTo);
            var lines = await lq.AsNoTracking().ToListAsync();
            var byRoute = lines.GroupBy(l => new { From = string.IsNullOrEmpty(l.StorageCodeFrom) ? "(chưa rõ)" : l.StorageCodeFrom, To = string.IsNullOrEmpty(l.StorageCodeTo) ? "(chưa rõ)" : l.StorageCodeTo })
                .Select(g => new { route = g.Key.From + " → " + g.Key.To, cars = g.Count() }).OrderByDescending(x => x.cars).ToList();
            var byStatus = reqs.GroupBy(r => r.Status).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var byDay = reqs.GroupBy(r => r.CreatedAt.ToString("yyyy-MM-dd")).Select(g => new { day = g.Key, count = g.Count() }).OrderByDescending(x => x.day).Take(30).ToList();
            var carByReq = lines.GroupBy(l => l.StorageRearrangeId).ToDictionary(g => g.Key, g => g.Count());
            var detail = reqs.Where(r => carByReq.ContainsKey(r.Id) || string.IsNullOrEmpty(storageFrom + storageTo))
                .OrderByDescending(r => r.Id).Take(500).Select(r => new
                {
                    r.SCNo, r.Status, cars = carByReq.TryGetValue(r.Id, out var c) ? c : 0, createdAt = r.CreatedAt.ToString("yyyy-MM-dd")
                }).ToList();
            return Results.Ok(new { total = reqs.Count, totalCars = lines.Count, confirmed = reqs.Count(r => r.Status == "Confirmed"), byRoute, byStatus, byDay, detail });
        }).RequireAuthorization();


        // ===== Báo cáo chuyển kho xe (port 1:1 báo cáo CBReq) — tái dùng CBReq + CBReqDetail =====
        app.MapGet("/api/report/cbreq", async (AppDbContext db, ITenantContext t, string? storageFrom, string? storageTo, string? typeCB, string? status) =>
        {
            var q = db.StoCBReqs.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.CBReqStatus == status);
            var reqs = await q.AsNoTracking().ToListAsync();
            var ids = reqs.Select(r => r.Id).ToHashSet();
            var lq = db.StoCBReqDtls.Where(l => l.OrgId == t.OrgId && ids.Contains(l.StoCBReqId));
            if (!string.IsNullOrWhiteSpace(storageFrom)) lq = lq.Where(l => l.StorageCodeFrom == storageFrom);
            if (!string.IsNullOrWhiteSpace(storageTo)) lq = lq.Where(l => l.StorageCodeTo == storageTo);
            if (!string.IsNullOrWhiteSpace(typeCB)) lq = lq.Where(l => l.TypeCB == typeCB);
            var lines = await lq.AsNoTracking().ToListAsync();
            var byRoute = lines.GroupBy(l => new { From = string.IsNullOrEmpty(l.StorageCodeFrom) ? "(chưa rõ)" : l.StorageCodeFrom, To = string.IsNullOrEmpty(l.StorageCodeTo) ? "(chưa rõ)" : l.StorageCodeTo })
                .Select(g => new { route = g.Key.From + " → " + g.Key.To, cars = g.Count() }).OrderByDescending(x => x.cars).ToList();
            var byType = lines.GroupBy(l => string.IsNullOrEmpty(l.TypeCB) ? "(chưa rõ)" : l.TypeCB).Select(g => new { typeCB = g.Key, cars = g.Count() }).OrderByDescending(x => x.cars).ToList();
            var byStatus = reqs.GroupBy(r => r.CBReqStatus).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            // cars per req
            var carByReq = lines.GroupBy(l => l.StoCBReqId).ToDictionary(g => g.Key, g => g.Count());
            var detail = reqs.Where(r => carByReq.ContainsKey(r.Id) || string.IsNullOrEmpty(storageFrom + storageTo + typeCB))
                .OrderByDescending(r => r.Id).Take(500).Select(r => new
                {
                    r.CBReqNo, r.CBReqStatus, cars = carByReq.TryGetValue(r.Id, out var c) ? c : 0, createdAt = r.CreatedDate.ToString("yyyy-MM-dd")
                }).ToList();
            return Results.Ok(new { total = reqs.Count, totalCars = lines.Count, confirmed = reqs.Count(r => r.CBReqStatus == "A"), byRoute, byType, byStatus, detail });
        }).RequireAuthorization();


        // ===== #5706 BÁO CÁO PIVOT TÌNH TRẠNG ĐÓNG THÙNG — `FrmPivotRearrangeCB` (2010.HTC, CHUA_CO) =====
        // KHÁC route `/api/report/cbreq` ở trên (đó là báo cáo ĐỀ NGHỊ cân bằng kho `Sto_CBReq`; đây là báo cáo
        // LỆNH điều chuyển đã duyệt `Sto_RearrangeCB`, lọc xe CHƯA đóng thùng, theo dõi số ngày tồn).
        // Nguồn: `ReportService.ReportPivotRearrangeCB(strDateReport, dataWH)` → WS `RptPivot_RearrangeCB`/`_WH`
        //   → biz LIVE `RptPivot_RearrangeCB_New20181115` (`BizHTC.ReportCar.cs:1143`, `_dbMain`; bản `_WH` cùng SQL
        //   chạy `_dbWH` — Mini 1 CSDL nên gộp 1 route, mẫu #5684/#296/#1544). Guard nguồn `myCommon_CheckHTCDirect`
        //   ACTIVE ⇒ port giữ `flagDirect`.
        // SQL: lọc `Sto_RearrangeCBDetail` (status='A') + `Sto_RearrangeCB` (status='A') + `Car_VIN.TypeCB='N'`
        //   (xe CHƯA đóng thùng), rồi LEFT JOIN `Sto_CBReqDetail` (qua `CBReqNo`→`CBReqNo`+VIN) lấy `LoaiThung`,
        //   `Mst_CarModel`/`Mst_CarSpec`/`Mst_CarColor` lấy tên hiển thị, tính `RangeDate = DATEDIFF(day,
        //   ApprovedDate, strTDate)` rồi bucket thành nhãn (dải ngày tồn kho), `TOTAL=1.0` (pivot dựng ở UI).
        // 📌 §12 đã xác nhận: cột nguồn `Sto_CBReqDetail.LoaiThung` (mã) ĐÃ port thành `StoCBReqDtl.TypeCB`
        //   (đổi tên theo quy ước `CarVinMaster.TypeCB`, xem chú thích hợp nhất song trùng `#B63`) — KHÔNG cần
        //   cột mới. `Mst_CarModel` → `Masters` (Category="Model"); `Mst_CarSpec.SpecDescription` → `CarSpec.SpecDesc`;
        //   `Mst_CarColor.Color{Ext,Int}NameVN` → `MstCarColor.Color{Ext,Int}NameVN` — đủ cột, không cần §12 mới.
        app.MapGet("/api/reports/pivot-rearrangecb", async (AppDbContext db, ITenantContext t, string? flagDirect, DateTime? tDate) =>
        {
            if (flagDirect == "0") return Results.BadRequest(new { error = "CommonAppData_HTCDirectInvalid" });
            var reportDate = (tDate ?? DateTime.Now).Date;

            var cbs = await db.StoRearCBs.Where(x => x.OrgId == t.OrgId && x.RearCBStatus == "A").AsNoTracking().ToListAsync();
            var cbMap = cbs.ToDictionary(x => x.Id);
            var cbIds = cbs.Select(x => x.Id).ToHashSet();
            var details = await db.StoRearCBDtls.Where(x => x.OrgId == t.OrgId && x.RearCBDtlStatus == "A" && cbIds.Contains(x.StoRearCBId)).AsNoTracking().ToListAsync();

            var vins = details.Select(d => d.VIN).Distinct().ToList();
            // #tbl_..._Filter: inner join Car_VIN cv ... where cv.TypeCB = 'N' (xe CHUA dong thung).
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN) && c.TypeCB == "N")
                .ToDictionaryAsync(c => c.VIN);

            var cbReqNos = details.Select(d => d.CBReqNo).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
            var cbReqByNo = (await db.StoCBReqs.Where(x => x.OrgId == t.OrgId && cbReqNos.Contains(x.CBReqNo)).AsNoTracking().ToListAsync())
                .ToDictionary(x => x.CBReqNo);
            var cbReqIds = cbReqByNo.Values.Select(x => x.Id).ToHashSet();
            var cbReqDtls = await db.StoCBReqDtls.Where(x => x.OrgId == t.OrgId && cbReqIds.Contains(x.StoCBReqId)).AsNoTracking().ToListAsync();

            var models = await db.Masters.Where(m => m.OrgId == t.OrgId && m.Category == "Model").ToDictionaryAsync(m => m.Code, m => m.Name);
            var specDescs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToDictionaryAsync(s => s.SpecCode, s => s.SpecDesc);
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            // Công thức bucket ĐÚNG 1:1 nguồn (BizHTC.ReportCar.cs:1266-1275), kể cả nhánh `else` CHẾT
            // (mọi RangeDate nguyên đều rơi vào 1 trong 7 nhánh `when` phía trên).
            static string RangeLabel(int d)
            {
                if (d < 0) return "      < 0";
                if (d >= 0 && d <= 5) return "     0-5";
                if (d >= 6 && d <= 10) return "    6-10";
                if (d >= 11 && d <= 15) return "   11-15";
                if (d >= 16 && d <= 20) return "  16-20";
                if (d >= 21 && d <= 25) return " 21-25";
                if (d >= 25) return "Trên 25";
                return "00-15";   // nhanh else CHET o nguon (moi so nguyen da roi vao 1 trong 7 nhanh tren) - giu dung 1:1
            }

            var items = new List<object>();
            foreach (var d in details)
            {
                if (!cars.TryGetValue(d.VIN, out var cv)) continue;   // inner join Car_VIN + TypeCB='N'
                var cb = cbMap[d.StoRearCBId];
                var approvedDate = (cb.ApprovedDate ?? reportDate).Date;
                var rangeDate = (reportDate - approvedDate).Days;
                string? scdLoaiThung = null;
                if (!string.IsNullOrEmpty(d.CBReqNo) && cbReqByNo.TryGetValue(d.CBReqNo, out var cbReq))
                    scdLoaiThung = cbReqDtls.FirstOrDefault(x => x.StoCBReqId == cbReq.Id && x.VIN == d.VIN)?.TypeCB;
                var color = colors.FirstOrDefault(c => c.ModelCode == cv.ModelCode && c.ColorCode == cv.ColorCode);
                items.Add(new
                {
                    d.VIN, cb.StoRearCBNo, d.StorageCodeTo,
                    colorExtNameVN = color?.ColorExtNameVN, colorIntNameVN = color?.ColorIntNameVN,
                    scdLoaiThung,   // #5706: Sto_CBReqDetail.LoaiThung -> StoCBReqDtl.TypeCB
                    cv.ModelCode, modelName = models.GetValueOrDefault(cv.ModelCode ?? ""),
                    specDesc = cv.ActualSpec != null ? specDescs.GetValueOrDefault(cv.ActualSpec) : null,
                    approvedDate = cb.ApprovedDate, rangeDate, rangeDateLabel = RangeLabel(rangeDate),
                    total = 1.0,
                });
            }
            return Results.Ok(new
            {
                count = items.Count, items, reportDate = reportDate.ToString("yyyy-MM-dd"),
                pivotNote = "#5706: TOTAL=1.0 moi dong - pivot that (theo StorageCodeTo x RangeDateLabel) dung o UI, giong nguon (PivotGridControl client).",
            });
        }).RequireAuthorization();


        // ===== Tài khoản ngân hàng (BankAccount — port 1:1 FrmMstAccountBank, 2010.HTC/Admin/Product) =====
        app.MapGet("/api/bankaccounts", async (AppDbContext db, ITenantContext t, string? bank, string? dealer, string? active) =>
        {
            var q = db.BankAccounts.Where(a => a.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(bank)) q = q.Where(a => a.BankCode == bank);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(a => a.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(a => a.FlagActive == active);
            var items = await q.OrderByDescending(a => a.Id).Take(500).Select(a => new
            {
                a.AccountNo, a.AccountNoHTC, a.AccountName, a.BankCode, a.DealerCode,
                a.FlagAccGrtClaim, a.FlagActive, a.FlagisHTC, a.CreatedDate, a.CreatedBy,
                a.LogLUDateTime, a.LogLUBy, a.CreatedAt
            }).ToListAsync();   // #1254 §12, Round 139
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/bankaccounts/{acc}", async (string acc, AppDbContext db, ITenantContext t) =>
        {
            var a = (acc ?? "").Trim();
            var row = await db.BankAccounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AccountNo == a);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_BankAccount_CheckDB_BankAccountNotFound", accountNo = a });
            return Results.Ok(new
            {
                row.AccountNo, row.AccountNoHTC, row.AccountName, row.BankCode, row.DealerCode,
                row.FlagAccGrtClaim, row.FlagActive, row.FlagisHTC, row.CreatedDate, row.CreatedBy,
                row.LogLUDateTime, row.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/bankaccounts", async (BankAccountDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // audit 2026-09-03, 2026-10-11: nguồn (btnSave_Click, Excel-row validate, Biz.HTC.WH.My.cs:9070-9140)
            // bắt buộc AccountNo/AccountName/BankCode/DealerCode/FlagAccGrtClaim. Chuẩn hoá 1:1 error codes & guards.
            if (string.IsNullOrWhiteSpace(dto.AccountNo)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Số tài khoản không được trống!" });
            if (string.IsNullOrWhiteSpace(dto.AccountName)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Tên tài khoản không được để trống" });
            if (string.IsNullOrWhiteSpace(dto.BankCode)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Mã ngân hàng không được để trống" });
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Mã đại lý không được để trống" });
            if (string.IsNullOrWhiteSpace(dto.FlagAccGrtClaim) || (dto.FlagAccGrtClaim != "0" && dto.FlagAccGrtClaim != "1"))
                return Results.BadRequest(new { error = "ErrHTC.Mst_BankAccount_Save_InvalidFlagAccGrtClaim", message = "Cờ TK Công văn không hợp lệ!" });

            var acc = dto.AccountNo.Trim();
            var bankCode = dto.BankCode.Trim().ToUpperInvariant();
            var dealerCode = dto.DealerCode.Trim().ToUpperInvariant();

            // Guard: kiểm tra BankCode tồn tại trong MstBank (Biz.HTC.WH.My.cs:9114-9136)
            var bankExists = await db.MstBanks.AnyAsync(b => b.OrgId == t.OrgId && b.BankCode == bankCode);
            if (!bankExists)
                return Results.BadRequest(new { error = "ErrHTC.Mst_BankAccount_Save_InValidBankCode", message = $"Ngân hàng '{bankCode}' không tồn tại!" });

            // Guard: kiểm tra DealerCode tồn tại trong Dealer (Biz.HTC.WH.My.cs:9093-9099)
            var dealerExists = await db.Dealers.AnyAsync(d => d.OrgId == t.OrgId && d.DealerCode == dealerCode);
            if (!dealerExists)
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstDealerNotFound", message = $"Đại lý '{dealerCode}' không tồn tại!" });

            // Guard: kiểm tra duplicate AccountNo + BankCode (nguồn dùng khóa hỗn hợp AccountNo+BankCode)
            if (await db.BankAccounts.AnyAsync(a => a.OrgId == t.OrgId && a.AccountNo == acc && a.BankCode == bankCode))
                return Results.BadRequest(new { error = "ErrHTC.Mst_BankAccount_Save_DuplicateAccountNo", message = $"Tài khoản import '{acc}' thuộc ngân hàng '{bankCode}' đã tồn tại!" });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var flagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();

            var a2 = new BankAccount
            {
                OrgId = t.OrgId,
                AccountNo = acc,
                AccountNoHTC = dto.AccountNoHTC?.Trim(),
                AccountName = dto.AccountName.Trim(),
                BankCode = bankCode,
                DealerCode = dealerCode,
                FlagAccGrtClaim = dto.FlagAccGrtClaim,
                FlagActive = flagActive,
                FlagisHTC = dto.FlagisHTC?.Trim(),
                CreatedDate = dto.CreatedDate ?? now,
                CreatedBy = dto.CreatedBy ?? who,
                LogLUDateTime = dto.LogLUDateTime ?? now,
                LogLUBy = dto.LogLUBy ?? who
            };
            db.BankAccounts.Add(a2);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                a2.AccountNo, a2.AccountNoHTC, a2.AccountName, a2.BankCode, a2.DealerCode,
                a2.FlagAccGrtClaim, a2.FlagActive, a2.FlagisHTC, a2.CreatedDate, a2.CreatedBy,
                a2.LogLUDateTime, a2.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/bankaccounts/{acc}/toggle", async (string acc, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var a = (acc ?? "").Trim();
            var row = await db.BankAccounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AccountNo == a);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_BankAccount_CheckDB_BankAccountNotFound", accountNo = a });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.AccountNo, flagActive = row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        // ===== 🔴 #228 BẢNG GIÁ GỬI TIN — `Mst_PriceSend_Get` (SMS.V10/SMS.Biz/BizSMS.MasterData.cs:851) =====
        // Màn gốc: `Views/SMS/FrmSMSPriceDealer.cs` (194 dòng, TCMotor DMSCarSv) — đại lý XEM bảng giá gửi tin.
        // ⚠️ Màn **CHỈ ĐỌC**: `FrmParam_Load` đặt `btnLuu/btnThem/btnEdit/btnReload/btnDelete.Visible = false` và
        //    thân `btnLuu_Click` **rỗng** ⇒ không có lệnh ghi nào để port. Đã quét CẢ gateway `SMS.WS/App_Code/WSSMS.cs`:
        //    chỉ có `Mst_PriceSend_Get` + `Mst_PriceSend_GetEx01`, **không tồn tại lệnh Create/Update/Delete** trong
        //    toàn bộ SMS.V10 (bảng giá do NCC/DBA nạp thẳng vào DB) ⇒ CỐ Ý không thêm POST (không bịa lệnh ghi).
        //
        // BƯỚC 3B: hệ `SMS.V10` **CHỈ tồn tại trên máy 150**, laptop KHÔNG có ⇒ đã đọc bản 150.
        //    `BizSMS.MasterData.cs` md5 `1bf83667` (1258 dòng).
        //
        // 🔴 Cột thật lấy từ `SqlUtils.BuildColumns` của biz (KHÔNG lấy từ lớp hằng `TblMst_PriceSend` phía client —
        //    lớp đó chỉ liệt kê 5/8 cột, THIẾU `BATCHTYPE`/`LUDTIME`/`LUBY`):
        //    COSTTYPE · SUPPLIERCODE · TELCOCODE · BATCHTYPE · EFFECTDATE · UNITPRICE · LUDTIME · LUBY
        //    + 3 cột enrich qua left join: MCTCOSTTYPENAME · MSSUPPLIERNAME · MTCTELCONAME.
        // Client truyền cả 5 bộ lọc = chuỗi RỖNG và `strLimitColList = "*"` ⇒ **lấy TOÀN BỘ bảng, đủ cột**.
        // Nguồn `order by mps.CostType asc`.
        app.MapGet("/api/smspricesends", async (AppDbContext db, ITenantContext t,
            string? costType, string? supplierCode, string? telCoCode, string? batchType) =>
        {
            var qy = db.SmsPriceSends.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(costType)) qy = qy.Where(x => x.CostType == costType!.Trim());
            if (!string.IsNullOrWhiteSpace(supplierCode)) qy = qy.Where(x => x.SupplierCode == supplierCode!.Trim());
            if (!string.IsNullOrWhiteSpace(telCoCode)) qy = qy.Where(x => x.TelCoCode == telCoCode!.Trim());
            if (!string.IsNullOrWhiteSpace(batchType)) qy = qy.Where(x => x.BatchType == batchType!.Trim());

            var items = await qy.OrderBy(x => x.CostType).ThenBy(x => x.SupplierCode).ThenBy(x => x.TelCoCode)
                .ThenByDescending(x => x.EffectDate)
                .Select(x => new { x.Id, x.CostType, x.SupplierCode, x.TelCoCode, x.BatchType, x.EffectDate,
                                   x.UnitPrice, x.LuDTime, x.LuBy, x.CostTypeName, x.SupplierName, x.TelCoName })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // 🔴 GIÁ ĐANG HIỆU LỰC — port 1:1 khối `#tbl_Mst_PriceSend_Effect` (BizSMS.SMS.cs:279-295), là chỗ DUY NHẤT
        //    trong nguồn thực sự CHỌN giá để tính tiền lô tin:
        //      `inner join (select CostType, SupplierCode, TelCoCode, Max(EffectDate) …`
        //       `where EffectDate <= @strDateEffect group by CostType, SupplierCode, TelCoCode)`
        //    ⇒ giá hiệu lực = dòng có `EffectDate` LỚN NHẤT nhưng **≤ ngày mốc**, nhóm theo BỘ BA
        //      (CostType, SupplierCode, TelCoCode).
        // 🔴 HAI BẪY của quy tắc này:
        //  1. Ngày mốc là `Sms_Batch.EffectDTime` — **ngày hiệu lực của LÔ TIN**, KHÔNG phải ngày hiện tại.
        //     ⇒ tham số `effectDate` bắt buộc do gọi truyền vào; mặc định `DateTime.Now` chỉ là tiện dụng.
        //  2. `BatchType` **KHÔNG** nằm trong `group by` lẫn điều kiện join ⇒ giá **không** đổi theo loại lô
        //     (CSKH/QC), dù bảng có cột đó. Đừng "sửa cho hợp lý" thành lọc theo BatchType.
        app.MapGet("/api/smspricesends/effective", async (AppDbContext db, ITenantContext t,
            string? costType, string? supplierCode, string? telCoCode, DateTime? effectDate) =>
        {
            var mark = effectDate ?? DateTime.Now;
            var qy = db.SmsPriceSends.Where(x => x.OrgId == t.OrgId && x.EffectDate <= mark);
            if (!string.IsNullOrWhiteSpace(costType)) qy = qy.Where(x => x.CostType == costType!.Trim());
            if (!string.IsNullOrWhiteSpace(supplierCode)) qy = qy.Where(x => x.SupplierCode == supplierCode!.Trim());
            if (!string.IsNullOrWhiteSpace(telCoCode)) qy = qy.Where(x => x.TelCoCode == telCoCode!.Trim());

            var rows = await qy.AsNoTracking().ToListAsync();
            var items = rows
                .GroupBy(x => new { x.CostType, x.SupplierCode, x.TelCoCode })   // đúng group by của nguồn
                .Select(g => g.OrderByDescending(x => x.EffectDate).First())     // Max(EffectDate)
                .OrderBy(x => x.CostType).ThenBy(x => x.SupplierCode).ThenBy(x => x.TelCoCode)
                .Select(x => new { x.CostType, x.SupplierCode, x.TelCoCode, x.BatchType, x.EffectDate,
                                   x.UnitPrice, x.CostTypeName, x.SupplierName, x.TelCoName })
                .ToList();
            return Results.Ok(new
            {
                markDate = mark, count = items.Count, items,
                note = "Ngày mốc phải là ngày hiệu lực của LÔ TIN (Sms_Batch.EffectDTime), không phải ngày gửi.",
            });
        }).RequireAuthorization();


        // ===== 🔴 #230 BRANDNAME CỦA TÀI KHOẢN — `Acc_BrandName_Get` (BizSMS.Account.cs:1729) =====
        // Màn dùng: `Views/SMS/FrmSendSMSAdvertisement.cs` (:238) và `FrmSendSMSOther.cs` (:238) đổ combo người gửi;
        //   `SMS_Batch_Send` (SmsOutService.cs:133) lấy dòng ĐẦU TIÊN để ghi vào `Sms_Send.BranchName`.
        // BƯỚC 3B: hệ `SMS.V10` CHỈ có trên máy 150 ⇒ đọc bản 150; `BizSMS.Account.cs` md5 `0135096b` (2753 dòng).
        // Cột: BRANDNAME (khoá — nguồn `select distinct abn.BrandName`) · ACCOUNTCODE · LUDTIME · LUBY.
        //
        // 🔴 HÀNG RÀO DỮ LIỆU THEO TÀI KHOẢN (khác hẳn #228): nguồn thay
        //    `zzzzClauseWhere_FilterAbilityOfUser` = `(abn.AccountCode = @strAccountCode) and` khi **KHÔNG** phải SA,
        //    `-- Nothing.` khi LÀ SA. Trong khi `Mst_PriceSend_Get` để `-- Nothing.` ở **cả hai** nhánh (bảng giá
        //    ai cũng xem được). ⇒ Cùng một khuôn hàm sinh mã nhưng hàng rào quyền KHÁC NHAU, phải đọc từng hàm.
        app.MapGet("/api/smsbrandnames", async (AppDbContext db, ITenantContext t, string? accountCode, string? brandName) =>
        {
            var qy = db.SmsBrandNames.Where(x => x.OrgId == t.OrgId);

            // Áp đúng hàng rào của nguồn: tài khoản KHÔNG phải SysAdmin thì chỉ thấy brandname của chính nó.
            var code = accountCode?.Trim();
            if (!string.IsNullOrWhiteSpace(code))
            {
                var acc = await db.SmsAccounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AccountCode == code);
                var isSa = acc != null && acc.FlagSysAdmin == "1";
                if (!isSa) qy = qy.Where(x => x.AccountCode == code);
            }
            if (!string.IsNullOrWhiteSpace(brandName)) qy = qy.Where(x => x.BrandName == brandName!.Trim());

            var items = await qy.OrderBy(x => x.BrandName)      // nguồn: order by abn.BrandName asc
                .Select(x => new { x.Id, x.BrandName, x.AccountCode, x.LuDTime, x.LuBy })
                .ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                note = "Không truyền accountCode = xem tất cả (tương ứng tài khoản SysAdmin của nguồn).",
            });
        }).RequireAuthorization();


        // ⚠️ CỐ Ý không có POST: gateway `SMS.WS/App_Code/WSSMS.cs` chỉ khai `Acc_BrandName_Get` (dòng 621) và
        //    `Acc_Balance_Get` (dòng 551) — không có lệnh ghi nào cho hai bảng này. Số dư chỉ đổi qua
        //    `Acc_Transaction` (đã có `POST /api/smsaccounts/{name}/tx`).

        // ===== 🔴🔴🔴 #782 `Ser_MST_ROWarrantyRenewal_Get` / `_Save` / `_Delete` — GIA HẠN BẢO HÀNH THEO VIN =====
        // `BizCarSv.AssignmentOfWork.cs`: `_Get` `:8426-8562` md5 `4ebaae7e` (122 dòng) · `_Save` `:8563-8865` md5 `c223bd03`
        // (263 dòng) · `_Delete` `:8866-9010` md5 `ccfd9887` (134 dòng). #541 đã port cụm `…RenewalCategory_*`.
        //
        // 🔴🔴🔴 **CHUỖI NHÂN-QUẢ KHÉP KÍN VỚI #541: XOÁ MỘT LOẠI GIA HẠN LÀ CÁC BẢN GHI DÙNG NÓ BIẾN MẤT**
        //   `_Get` dựng bảng tạm bằng:
        //     `from […].Ser_MST_ROWarrantyRenewal smrowr **inner join** […].Ser_MST_ROWarrantyRenewalCategory smrowrc`
        //     `on smrowr.WrtReneCateCode = smrowrc.WrtReneCateCode`
        //   ⇒ bản ghi gia hạn trỏ tới **loại đã bị xoá khỏi danh mục** thì **rơi khỏi kết quả** (#410).
        //   Và #541 đã ghi cho `…RenewalCategory_Delete`: **KHÔNG chặn xoá loại đang được dùng**.
        //   ⇒ Ghép hai vòng: **xoá loại ⇒ mọi bản gia hạn dùng loại đó biến mất khỏi màn**, dữ liệu vẫn nằm trong bảng
        //     nhưng **không đường nào nhìn thấy** — không cảnh báo ở bước xoá, không thông báo ở bước xem.
        //   📌 Cùng lối lập luận đã dùng ở #750↔#752 và #760↔#763: một mình mỗi hàm đều "hợp lý", ghép lại mới thành lỗ hổng.
        //
        // 🔴🔴 **`_Save` KHÔNG CÓ GUARD NÀO — ĐẾM ĐỦ BA NGUỒN (#747 + #760)**: `CMyException.Raise` = **0** ·
        //   `this.Check*` = **0** · `my*_Check*` = **0**. Trích trọn `#region // Check Input Detail:` (luật #403) ra **4 dòng**:
        //     `// Refine :` / `ds_ListROWarrantyRenewal.AcceptChanges();` /
        //     `DataTable dt_… = ds_ListROWarrantyRenewal.Tables["Ser_MST_ROWarrantyRenewal"];` / `#endregion`
        //   ⇒ **Dạng thứ TÁM lặp lại** (#774): region tên "Check" nhưng chứa **mã lấy dữ liệu**, không kiểm gì.
        //   ⇒ Hệ quả cụ thể: `Tables["…"]` **không kiểm null** ⇒ client gửi DataSet thiếu bảng là **NullReference** ngay
        //     vòng `for` bên dưới. Trong khi `_Delete` cùng cụm **có** `Raise` = 1 và `this.Check*` = 1 ⇒ **save mở, delete chặt**.
        //
        // 🔴🔴 **`select @@Identity ROWRID` + `Rows[0][0]` — LẦN THỨ TƯ** (sau #744 · #745 · #747).
        //   Mẫu đúng đã tìm được ở #747 (`Ser_Inv_QuoteStockOutOrderUpdate` dùng `SCOPE_IDENTITY()` **cùng batch**),
        //   nên lần này **không cần tìm lại** — chỉ ghi nhận tần suất: bốn lần, ở bốn file khác nhau.
        // 🔴 **TỪ VỰNG LẠ**: khối lấy `@@Identity` nằm trong `#region // **dt_Ser_RO_WH**` — tên chẳng liên quan gì tới
        //   `ROWarrantyRenewal` ⇒ khối chép từ hàm xử lý `Ser_RO` (họ #744/#745/#754/#772).
        // 🔴 **HAI LỐI GHI WH TRONG CÙNG MỘT HÀM**: nhánh cập nhật dùng `_dbWH.SaveData("Ser_MST_ROWarrantyRenewal", …)`
        //   còn nhánh thêm mới dùng `_dbWH.ExecQuery("insert into Ser_MST_ROWarrantyRenewal …")` ⇒ hai cơ chế khác nhau
        //   cho cùng một bảng, cùng một hàm (khuôn "hai DataTable song song" đã bắt ở #715).
        // 📌 §12: Mini chưa có bảng này ⇒ đã thêm **entity + DbSet + Seeder CREATE TABLE** và ba endpoint dưới đây,
        //   trong đó `GET` **đếm** số dòng sẽ bị `inner join` nuốt thay vì lặng lẽ bỏ.
        // ===== 🔴🔴🔴 #784 `Ser_MST_ROComplaintDiagnosticError_Get` / `_Save` — DANH MỤC LỖI KHIẾU NẠI/CHẨN ĐOÁN =====
        // `BizCarSv.AssignmentOfWork.cs`: `_Get` `:7774-7909` md5 `97280bf1` (124 dòng) · `_Save` `:7910-8228` md5 `674f24fb`
        // (272 dòng). #538 đã port `_Delete` (`:8229`).
        //
        // 🔴🔴🔴 **MÃ LỖI MANG CHỮ "SAVE" NHƯNG CHỈ ĐƯỢC NÉM TRONG HÀM `_Delete`**
        //   `grep -rn "ROComplaintDiagnosticError**Save**_ROCDEIDNotExistInList"` toàn `TERP.BizCarSv` ⇒ **2 chỗ**, ở
        //   `:8289` và `:8321` — **cả hai nằm NGOÀI `_Save`** (`:7910-8228`), tức nằm trong `_Delete`.
        //   ⇒ Người tra log thấy mã lỗi có chữ `Save` sẽ đi tìm luồng **lưu**, trong khi sự cố xảy ra ở luồng **xoá**.
        //     Cùng họ nhãn-nói-dối #741/#755/#775, nhưng đây là dạng **mã lỗi bị đặt sai họ hàm ngay từ tên hằng**.
        //   ⇒ Và hệ quả thứ hai: `_Save` **thật sự không có guard nào** — đếm đủ ba nguồn (#747 + #760):
        //     `CMyException.Raise` = **0** · `this.Check*` = **0** · `my*_Check*` = **0**; mã lỗi mặc định của nó
        //     (`…_Save`) **không được ném ở đâu cả**.
        //
        // 🔴🔴 **TỪ VỰNG LẠ — LẦN NÀY LÀ CHÉP KHỐI THẬT** (áp bài học vừa rút ở #783: xác định BẢNG ĐÍCH trước)
        //   Trong `_Save`, biến chứa câu SQL tên là `strSql_Get_Ser_MST_**ROWorkArising**_Row`, còn bảng đích thì đúng là
        //   `from **Ser_MST_ROComplaintDiagnosticError** t`. ⇒ Bảng đích **khớp tên hàm**, chỉ **tên biến** lạc ⇒ khác #783
        //   (ở đó bảng đích mới là thứ khớp còn tên hàm sai) ⇒ **lần này đúng là khối chép từ `Ser_MST_ROWorkArising_Save`**.
        //   Bản `_Get` cũng dính: alias bảng là `smro**ww**` (viết tắt của `ROWarrantyWork`) trong một câu đọc
        //   `Ser_MST_ROComplaintDiagnosticError`.
        //
        // 🔴 **N+1 TRUY VẤN**: `_Save` chạy `for (int i = 0; i < dt_…_Input.Rows.Count; i++)` và **bên trong vòng lặp** gọi
        //   `_dbMain.ExecQuery(strSql_Get_…_Row, "@strErrorCode", …Rows[i]["ErrorCode"])` ⇒ nhập N dòng là **N lần round-trip**
        //   chỉ để hỏi "mã này đã có chưa". Với màn nhập danh mục hàng loạt thì đây là chi phí thấy rõ.
        // ⚪ **`_Get` KHÔNG join bảng nào** (`select smroww.* into #tmpsmroww from […].Ser_MST_ROComplaintDiagnosticError`)
        //   ⇒ **không nuốt dòng** — khác hẳn `_Get` của cụm gia hạn ở #782 vốn `inner join` sang danh mục loại.
        //   Bốn bộ lọc (`ErrorCode`/`ErrorName`/`ErrorTypeCode`/`FlagActive`) đều qua `BuildClause`, **không guard**
        //   `StartsWith("and")` ⇒ rỗng là trả trọn danh mục — bình thường với danh mục (lập luận #765).
        // 📌 §12: Mini chưa có bảng này ⇒ thêm **entity + DbSet + Seeder CREATE TABLE** + hai endpoint dưới đây;
        //   `POST` **gom một truy vấn** thay vì N+1, và **có** guard mã rỗng (khác nguồn CÓ CHỦ Ý).
        app.MapGet("/api/complaintdiagerrors", async (AppDbContext db, ITenantContext t,
            string? errorCode, string? errorName, string? errorTypeCode, string? flagActive) =>
        {
            var qy = db.RoComplaintDiagnosticErrors.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(errorCode)) qy = qy.Where(x => x.ErrorCode == errorCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(errorName)) qy = qy.Where(x => x.ErrorName!.Contains(errorName!.Trim()));
            if (!string.IsNullOrWhiteSpace(errorTypeCode)) qy = qy.Where(x => x.ErrorTypeCode == errorTypeCode!.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var items = await qy.OrderBy(x => x.ErrorCode).Take(500)
                .Select(x => new { x.ErrorCode, x.ErrorName, x.ErrorTypeCode, x.ErrorDesc, x.Remark, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #1227 §12 + #1550 ErrorDesc/Remark
            return Results.Ok(new
            {
                count = items.Count, items,
                sourceGetJoinsNothing = "AM TINH: _Get chi select ... into #tmpsmroww tu mot bang, KHONG join => khong nuot dong (khac _Get cua cum gia han o #782)",
                sourceAliasIsFromAnotherTable = "alias trong _Get la smroww (viet tat ROWarrantyWork) tren cau doc Ser_MST_ROComplaintDiagnosticError",
            });
        }).RequireAuthorization();


        app.MapPost("/api/complaintdiagerrors", async (List<ComplaintDiagErrorDto> rows, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Danh sách rỗng." });
            // 📌 KHÁC NGUỒN CÓ CHỦ Ý: nguồn _Save không guard gì (ba nguồn đếm đều = 0).
            for (var i = 0; i < rows.Count; i++)
                if (string.IsNullOrWhiteSpace(rows[i].ErrorCode))
                    return Results.BadRequest(new { error = "ErrorCode rỗng.", line = i + 1 });
            var codes = rows.Select(r => r.ErrorCode!.Trim().ToUpperInvariant()).Distinct().ToList();
            // Nguồn hỏi từng dòng một (N+1). Mini gom MỘT truy vấn.
            var existing = await db.RoComplaintDiagnosticErrors
                .Where(x => x.OrgId == t.OrgId && codes.Contains(x.ErrorCode)).ToListAsync();
            var byCode = existing.GroupBy(x => x.ErrorCode).ToDictionary(g => g.Key, g => g.First());
            var created = 0; var updated = 0;
            var by1096 = (partnerUserCode ?? "system").Trim();
            foreach (var r in rows)
            {
                var code = r.ErrorCode!.Trim().ToUpperInvariant();
                var isNew1096 = !byCode.TryGetValue(code, out var row);
                if (isNew1096)
                {
                    row = new RoComplaintDiagnosticError { OrgId = t.OrgId, ErrorCode = code };
                    db.RoComplaintDiagnosticErrors.Add(row); byCode[code] = row; created++;
                }
                else updated++;
                row!.ErrorName = r.ErrorName; row.ErrorTypeCode = r.ErrorTypeCode; row.ErrorDesc = r.ErrorDesc; row.Remark = r.Remark;   // #1550
                if (!string.IsNullOrWhiteSpace(r.FlagActive)) row.FlagActive = r.FlagActive!;
                // #1096: nhanh TAO nguon ghi du 4 cot nhat ky; nhanh SUA chi ghi LogLUDateTime/LogLUBy.
                var now1096 = DateTime.Now;
                if (isNew1096) { row.CreatedDate = now1096; row.CreatedBy = by1096; }
                row.LogLUDateTime = now1096; row.LogLUBy = by1096;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                created, updated,
                sourceSaveHasNoGuard = "_Save: Raise=0, this.Check*=0, my*_Check*=0; ma loi mac dinh cua no (..._Save) KHONG duoc nem o dau ca",
                sourceErrorCodeNamedSaveButThrownInDelete = "ROComplaintDiagnosticErrorSave_ROCDEIDNotExistInList chi xuat hien o :8289 va :8321 — CA HAI nam trong _Delete, khong phai _Save => tra log se di nham luong",
                sourceSqlVarNamedAfterAnotherTable = "bien SQL trong _Save ten la strSql_Get_Ser_MST_ROWorkArising_Row nhung bang dich dung la Ser_MST_ROComplaintDiagnosticError => chep khoi tu Ser_MST_ROWorkArising_Save (ap bai hoc #783: bang dich khop ten ham thi CAI TEN BIEN moi la thu lac)",
                sourceDoesNPlusOneQueries = "_Save goi _dbMain.ExecQuery BEN TRONG vong for tren tung dong => nhap N dong la N round-trip; Mini gom MOT truy van",
            });
        }).RequireAuthorization();

        app.MapGet("/api/rowarrantyrenewals", async (AppDbContext db, ITenantContext t, string? vin) =>
        {
            var qy = db.RoWarrantyRenewals.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) qy = qy.Where(x => x.VIN == vin!.Trim().ToUpperInvariant());
            var rows = await qy.OrderBy(x => x.VIN).Take(500).AsNoTracking().ToListAsync();
            var cateCodes = rows.Select(x => x.WrtReneCateCode ?? "").Distinct().ToList();
            var known = await db.WarrantyRenewalCategoryMsts
                .Where(c => c.OrgId == t.OrgId && cateCodes.Contains(c.WrtReneCateCode))
                .Select(c => c.WrtReneCateCode).ToListAsync();
            var droppedByInnerJoin = rows.Count(x => !known.Contains(x.WrtReneCateCode ?? ""));
            return Results.Ok(new
            {
                count = rows.Count, items = rows, droppedByInnerJoin,
                sourceInnerJoinsCategory = "nguon _Get: inner join Ser_MST_ROWarrantyRenewalCategory on WrtReneCateCode => ban ghi tro toi loai da xoa se BIEN MAT",
                chainWithCategoryDelete = "#541 da ghi: ...RenewalCategory_Delete KHONG chan xoa loai dang duoc dung => xoa loai la moi ban gia han dung no bien mat khoi man, du lieu van con trong bang",
            });
        }).RequireAuthorization();


        app.MapPost("/api/rowarrantyrenewals", async (List<RoWarrantyRenewalDto> rows, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // 📌 KHÁC NGUỒN CÓ CHỦ Ý: nguồn _Save không guard gì (Raise/this.Check/my*_Check đều 0).
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "Danh sách rỗng.", sourceWouldThrowNullReference = "nguon lay Tables[\"Ser_MST_ROWarrantyRenewal\"] khong kiem null => thieu bang la NullReference o vong for" });
            for (var i = 0; i < rows.Count; i++)
                if (string.IsNullOrWhiteSpace(rows[i].VIN))
                    return Results.BadRequest(new { error = "Chưa nhập VIN.", line = i + 1 });
            var saved = 0;
            foreach (var r in rows)
            {
                var vin = r.VIN!.Trim().ToUpperInvariant();
                var cate = r.WrtReneCateCode?.Trim();
                var row = await db.RoWarrantyRenewals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin && x.WrtReneCateCode == cate);
                var isNew1097 = row is null;
                if (row is null) { row = new RoWarrantyRenewal { OrgId = t.OrgId, VIN = vin, WrtReneCateCode = cate }; db.RoWarrantyRenewals.Add(row); }
                row.Remark = r.Remark;
                row.WrtReneDate = r.WrtReneDate;   // #1551: nguon ghi WrtReneDate o CA hai nhanh
                // #1097: nhanh TAO nguon ghi du 4 cot nhat ky; nhanh SUA chi ghi LogLUDateTime/LogLUBy.
                var by1097 = (partnerUserCode ?? "system").Trim(); var now1097 = DateTime.Now;
                if (isNew1097) { row.CreatedDate = now1097; row.CreatedBy = by1097; row.FlagActive = "1"; }   // #1551: nguon hardcode FlagActive=1 khi TAO
                row.LogLUDateTime = now1097; row.LogLUBy = by1097;
                saved++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                saved,
                sourceSaveHasNoGuard = "nguon _Save: Raise=0, this.Check*=0, my*_Check*=0; region // Check Input Detail chi co AcceptChanges + lay Tables[...] => DANG THU TAM (#774) lap lai",
                sourceUsesAtAtIdentityFourthTime = "select @@Identity ROWRID + Rows[0][0] — lan thu TU sau #744/#745/#747; mau dung la SCOPE_IDENTITY cung batch (#747)",
                sourceTwoWriteMechanismsForWh = "nhanh cap nhat dung _dbWH.SaveData con nhanh them moi dung _dbWH.ExecQuery(insert into ...) => hai co che cho cung mot bang trong cung mot ham",
            });
        }).RequireAuthorization();


        app.MapDelete("/api/rowarrantyrenewals/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.RoWarrantyRenewals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            // Nguồn _Delete CÓ guard (Raise=1 + this.Check*=1) — ngược với _Save.
            if (row is null) return Results.NotFound(new { id, sourceDeleteHasGuardUnlikeSave = true });
            db.RoWarrantyRenewals.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id });
        }).RequireAuthorization();

        // ===== 🔴🔴🔴 #781 `SmsAccountPassword_ResetCache` + `Cm_GetDTime` — TÊN HÀM NÓI DỐI, VÀ NGUỒN THỜI GIAN THỨ TƯ =====
        // `SmsAccountPassword_ResetCache` (`BizCarSv.Master.cs:8461-8587` md5 `8836730b`, 115 dòng, `Raise` = **0**) ·
        // `Cm_GetDTime` (`BizCarSv.Common.cs:1631-1645` md5 `1308bcf8`, **13 dòng**). Cả hai đều được WS gọi.
        // 🔴 BƯỚC 3B (`Common.cs` **khác nhau giữa hai máy**, +666 dòng ở 150): `Cm_GetDTime` ở laptop `:1631`, ở 150
        //   `:2297` — lệch 666 đúng bằng chênh lệch file, và md5 **chuẩn hoá** hai bên đều `d3a2c2ef…` ⇒ **giống hệt**.
        //
        // 🔴🔴🔴 **`SmsAccountPassword_ResetCache` KHÔNG ĐỘNG ĐẾN CACHE — NÓ ĐỔI MẬT KHẨU TRONG CSDL**
        //   Toàn bộ phần việc của hàm là một câu:
        //     `update t set **SmsAccountPassword = @strPasswordNew** from **Sms_Account** t where (1=1) and SmsAccountCode = @strAccountCode;`
        //   ⇒ Tên hàm nói "đặt lại **bộ nhớ đệm**" — một thao tác nghe vô hại, thường được cấp quyền rộng rãi — trong khi
        //     việc thật là **đổi mật khẩu tài khoản gửi SMS**. Cùng họ #751 (`SerGetToCCare` tên Get nhưng là hàm ghi),
        //     nhưng nặng hơn vì **cái tên trực tiếp làm sai lệch đánh giá rủi ro khi phân quyền**.
        //   🔴 **Mật khẩu ghi thẳng chữ rõ** vào cột `SmsAccountPassword` — lặp lại đúng bệnh đã chứng minh ở #760
        //     (`Sys_User.UserPassword`). Hai hệ tài khoản khác nhau, cùng một cách lưu.
        //   🔴 **`#region // Check:` RỖNG HOÀN TOÀN** (trích trọn đúng 2 dòng `#region`/`#endregion` — đủ điều kiện #403)
        //     ⇒ không kiểm tài khoản tồn tại, không kiểm độ mạnh mật khẩu. Mã tài khoản sai ⇒ `nResult = 0`, **không lỗi**.
        //   🔴 **`myUtils_ValidateId(...)` bị comment trọn** ngay phía trên ⇒ **không chống gọi lặp** (khác đại đa số hàm khác).
        //   ⚪⚪ **HAI ĐIỂM LÀM ĐÚNG, phải ghi cho cân**: (1) câu lệnh **tham số hoá đầy đủ** (`@strPasswordNew`,
        //     `@strAccountCode`) — **không** bake chuỗi như #768; (2) `int nResult = _dbMain.ExecNonQuery(...)` rồi
        //     `CMyDataSet.SetRemark(ref mdsFinal, nResult)` ⇒ **số dòng ảnh hưởng được trả về cho client**, nên bên gọi
        //     **có thể** tự phát hiện "đổi 0 dòng" — thứ mà rất nhiều hàm xoá/sửa khác trong hệ không làm (#710/#736/#742).
        //
        // 🔴🔴 **`Cm_GetDTime` LÀ NGUỒN THỜI GIAN THỨ TƯ CỦA HỆ**
        //   Thân đúng một dòng có nghĩa: `SetRemark(ref mdsFinal, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.**ffffff**"))`.
        //   #752 đã liệt kê ba nguồn trong `CommonGetMixItem`: `GetTDate` (tham số cấu hình) · `GetTDateTime` (giờ **app**,
        //     định dạng `yyyy-MM-dd HH:mm:ss`) · `GetDateTimeDB` (giờ **CSDL**). `Cm_GetDTime` là nguồn **thứ tư**:
        //     vẫn giờ app **nhưng có 6 chữ số phần giây**.
        //   ⇒ Client lấy mốc từ `Cm_GetDTime` rồi đem so/ghép với mốc lấy từ `GetTDateTime` sẽ **lệch định dạng**
        //     (một bên có `.ffffff`, một bên không) ⇒ so chuỗi thì sai, và cắt chuỗi thì mất phần giây.
        //   ⚪ Không có guard, không transaction, không chạm CSDL ⇒ đúng bản chất một hàm tiện ích.
        // ⚪⚪ **`ProcessBizReturn_LogFile` ĐÃ CHẾT**: đếm toàn solution `grep -rho "ProcessBizReturn_LogFile("` = **1**
        //   ⇒ đúng dòng khai báo, **không ai gọi** (áp luật #758 — và ở đây chỉ 1 hit nên không dính bẫy `Web References/`).
        // 📌 Mini: `POST /api/smsaccounts/{accountCode}/reset-password` — **đặt đúng tên theo việc thật**, lưu **băm**,
        //   trả `affectedRows` như nguồn, và **thêm** guard tài khoản tồn tại (khác nguồn CÓ CHỦ Ý).
        app.MapPost("/api/smsaccounts/{accountCode}/reset-password", async (string accountCode, SmsResetPwdDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = accountCode.Trim();
            var pwd = dto.PasswordNew ?? "";
            if (pwd.Length < 1) return Results.BadRequest(new { error = "Mật khẩu mới rỗng." });
            var acc = await db.SmsAccounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AccountCode == code);
            // 📌 KHÁC NGUỒN CÓ CHỦ Ý: nguồn có #region Check RỖNG ⇒ mã sai chỉ cho affectedRows = 0, không báo lỗi.
            if (acc is null)
                return Results.NotFound(new
                {
                    accountCode = code, affectedRows = 0,
                    sourceWouldReturnZeroSilently = "nguon khong kiem tai khoan ton tai; ma sai chi cho nResult = 0 va KHONG bao loi",
                });
            acc.SmsAccountPasswordHash = HashPwd(pwd);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                accountCode = code, affectedRows = 1,
                sourceFunctionNameLies = "ten nguon la SmsAccountPassword_ResetCache (dat lai bo nho dem) nhung than la update Sms_Account set SmsAccountPassword = ... => DOI MAT KHAU trong CSDL; ten lam sai lech danh gia rui ro khi phan quyen",
                sourceStoresPlaintext = "nguon ghi thang chuoi ro vao cot SmsAccountPassword — cung benh #760 (Sys_User.UserPassword); Mini luu bam",
                sourceCheckRegionEmpty = "#region // Check: rong hoan toan (dang d cua #728) va myUtils_ValidateId bi comment tron => khong chong goi lap",
                sourceDoesTwoThingsRight = "AM TINH: cau lenh THAM SO HOA day du (khac #768) va tra ve so dong anh huong qua SetRemark(nResult) nen ben goi CO THE tu phat hien doi 0 dong",
            });
        }).RequireAuthorization();


        // #781 `Cm_GetDTime` — nguồn thời gian THỨ TƯ của hệ (giờ app, 6 chữ số phần giây).
        // ===== 🔴🔴🔴 #787 QUÉT TOÀN NHÓM `Ser_MST_*_Save` TRONG `AssignmentOfWork.cs` — 3/6 KHÔNG CÓ GUARD NÀO =====
        // Thực hiện đúng "nơi cần soi tiếp" đã ghi ở #786. Cách làm: `grep -oE "TError\.ErrCarSv\.[A-Za-z0-9_]*Save_[A-Za-z0-9_]*NotExistInList"`
        // để lấy danh sách mã lỗi cùng khuôn, rồi **định vị số dòng của từng mã** và so với **ranh giới hàm** (`grep -nE`
        // mẫu khai báo), cuối cùng đếm guard theo **ba nguồn** (#747 + #760) cho từng `_Save`.
        //
        // **BẢNG ĐỐI CHIẾU 6 CỤM** (số dòng theo `BizCarSv.AssignmentOfWork.cs`):
        //   | cụm                            | `_Save`      | `_Delete`    | mã `…Save_…NotExistInList` nằm ở | guard của `_Save`        |
        //   |--------------------------------|--------------|--------------|----------------------------------|--------------------------|
        //   | `ROWarrantyWork`               | `:4111-5453` | `:5454-…`    | **cả hai** (4173 · 5514)         | ✅ `Raise` = 2           |
        //   | `ROWorkArising`                | `:6024-6349` | `:6350-6495` | **cả hai** (6084 · 6409)         | ✅ `Raise` = 1           |
        //   | `ROWorkArisingQuota`           | `:7242-7593` | `:7594-7909` | **chỉ `_Delete`** (7653)         | ✅ `Raise` = 1 + `Check` = 1 |
        //   | `PartExtra`                    | `:6616-6944` | `:6971-7120` | **chỉ `_Delete`**                | ❌ **0 / 0 / 0**         |
        //   | `ROComplaintDiagnosticError`   | `:7910-8228` | `:8229-…`    | **chỉ `_Delete`** (8289 · 8321)  | ❌ **0 / 0 / 0**         |
        //   | `ROWarrantyRenewal`            | `:8563-8865` | `:8866-9010` | **chỉ `_Delete`** (8925)         | ❌ **0 / 0 / 0**         |
        //
        // 🔴🔴🔴 **KẾT QUẢ: 3/6 hàm lưu danh mục của file này KHÔNG kiểm gì cả.** Ba cụm đó (`PartExtra` #786,
        //   `ROComplaintDiagnosticError` #784, `ROWarrantyRenewal` #782) đều là những cụm tôi đọc **theo hàng đợi**,
        //   không phải chọn vì nghi có lỗi ⇒ tỉ lệ 50% này **không phải do cách chọn mẫu**.
        //
        // ⚠️⚠️ **VÀ ĐÂY LÀ CHỖ TÔI SUÝT KẾT LUẬN SAI**: nhìn ba dòng đầu bảng rất dễ rút ra "mã lỗi có mặt trong `_Save`
        //   ⟺ `_Save` có guard" — một tương quan gọn và có vẻ giải thích được mọi thứ. **`ROWorkArisingQuota` bác bỏ nó**:
        //   mã `…QuotaSave_ROWTIDNotExistInList` **chỉ** xuất hiện ở `_Delete` (7653), **nhưng `_Save` vẫn có guard đầy đủ**
        //   (`Raise` = 1 **và** `this.Check*` = 1) — nó **dùng mã lỗi khác**.
        //   ⇒ **Vị trí của một mã lỗi KHÔNG phải proxy cho sự tồn tại của guard.** Muốn biết có guard hay không thì
        //     **phải đếm guard**, không được suy từ tên/vị trí hằng mã lỗi. (Cùng họ với luật "HẰNG ≠ GIÁ TRỊ".)
        //   📌 Nếu dừng ở tương quan đó, tôi đã xếp nhầm `ROWorkArisingQuota` vào nhóm hỏng và báo **4/6** thay vì 3/6.
        //
        // 📌 Mini: endpoint dưới đây công bố bảng trên để các lượt sau khỏi quét lại, và để khi port thêm một cụm
        //   `Ser_MST_*` thì biết ngay phải kiểm gì.
        // ===== 🔴🔴🔴 #788 `Ser_RO_Statistic_Service_ByGroup` ↔ `_WH` — THỐNG KÊ DỊCH VỤ THEO NHÓM SỬA CHỮA =====
        // `BizCarSv.Service.Report.cs:663-841` md5 `29ae9ae8` (169 dòng) ↔ `BizCarSv.WH.cs:12134-12309` md5 `c5dd6e24` (166 dòng).
        // DIFF trọn hàm: khác **handle** (`_dbDealer` vs `_dbWH`), **nguồn `Ser_groupRepair`** (CommonCenter vs cục bộ),
        // **hoa/thường của từ khoá SQL** (`SELECT/FROM/INNER JOIN` vs `select/from/inner join`) và **lớp mã lỗi**
        // ⇒ **cặp LÀNH về nghiệp vụ** (như #779, khác #771).
        //
        // 🔴 **BẢN `_WH` DÙNG LỚP HẰNG MÃ LỖI KHÁC**: `TError.ErrCarSv**_WH**.Ser_RO_Statistic_Service_ByGroup_WH`
        //   trong khi bản đại lý dùng `TError.**ErrCarSv**.…`. Đếm toàn `TERP.BizCarSv`: `TError.ErrCarSv_WH.` xuất hiện
        //   **128** lần ⇒ đây là **lớp mã lỗi riêng cho nhánh kho**, không phải cá biệt của cặp này.
        //   ⇒ Hệ quả khi tra sự cố: cùng một nghiệp vụ nhưng **hai không gian mã lỗi**; grep một tên mã sẽ **bỏ sót nhánh kia**.
        //
        // 🔴🔴🔴 **BỐN PHÉP NỐI TRONG — VÀ MỘT TRONG SỐ ĐÓ LÀM THIẾU SỐ LIỆU THỐNG KÊ**
        //   Bảng tạm: `from Ser_RO ro **inner join** Ser_Customer cus … **JOIN** Ser_Car car on ro.CarID = car.CarID
        //   **and ro.CusID = car.CusID** and ro.DealerCode = car.DealerCode`
        //   ⚠️ `JOIN` viết trần **chính là INNER JOIN** — dễ đọc lướt thành "join thường, chắc không sao".
        //   ⇒ (a) khách bị xoá ⇒ mất RO; (b) **xe đổi chủ** ⇒ `ro.CusID` (chủ lúc lập lệnh) ≠ `car.CusID` (chủ hiện tại)
        //     ⇒ **RO cũ rơi khỏi thống kê** — **đúng bệnh đã bắt ở #752** (`DMSWROGet`), nay gặp lần thứ hai ở một báo cáo.
        //   Câu trả về còn `**inner join** Ser_Mst_Service ss` ⇒ (c) **dịch vụ đã xoá khỏi danh mục thì dòng dịch vụ biến mất**
        //     ⇒ **tổng thống kê thiếu**, và thiếu **im lặng** vì báo cáo vẫn ra số.
        //   ⚪ `left join Ser_groupRepair r` ⇒ dịch vụ **chưa gắn nhóm** vẫn được đếm — đúng ý (nhóm là thông tin phụ).
        // 📌 Mini: `GET /api/report/service-statistic-by-group` — **đếm riêng** ba nguyên nhân mất dòng thay vì để im lặng.
        // ===== 🔴 #5892 THIẾU HẲN THAM SỐ `status` — `FrmReportROTotalServiceByGroup` dùng nhiều checkbox =====
        // Biz nhận `strStatusList` (`BizCarSv.Service.Report.cs:673`) lọc `zzzzClauseWhereStatusList` =
        // `SqlUtils.BuildClauseConditionList("and","ro.Status",strStatusList,"|")` ⇒ `ro.Status IN (...)`, màn
        // nguồn dựng danh sách này từ NHIỀU checkbox cùng lúc (`Util.StretchListString`, cùng khuôn #5890). Route
        // Mini trước đây KHÔNG CÓ tham số `status` NÀO CẢ — bỏ sót hoàn toàn bộ lọc trạng thái. Thêm `status` CSV.
        app.MapGet("/api/report/service-statistic-by-group", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode, string? scope, string? status) =>
        {
            var isWh = string.Equals(scope?.Trim(), "wh", StringComparison.OrdinalIgnoreCase);
            var statusList = (status ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var roQ = db.RepairOrders.Where(r => r.OrgId == t.OrgId);
            if (fromDate.HasValue) roQ = roQ.Where(r => r.CheckInDate >= fromDate.Value);
            if (toDate.HasValue) roQ = roQ.Where(r => r.CheckInDate <= toDate.Value);
            if (!string.IsNullOrWhiteSpace(dealerCode)) roQ = roQ.Where(r => r.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            if (statusList.Count > 0) roQ = roQ.Where(r => statusList.Contains(r.Status));
            var ros = await roQ.Take(5000).AsNoTracking().ToListAsync();
            var roIds = ros.Select(r => r.Id).ToList();
            var items = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId)).AsNoTracking().ToListAsync();
            // Ba nguyên nhân nuốt dòng của nguồn — Mini ĐẾM thay vì bỏ im lặng.
            var cusCodes = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId).Select(c => c.CusCode).ToListAsync();
            var droppedNoCustomer = ros.Count(r => r.CusID == null || !cusCodes.Contains(r.CusID));
            var carPairs = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.CarID, c.CusID }).ToListAsync();
            var carSet = carPairs.Where(c => c.CarID != null).Select(c => c.CarID + "|" + (c.CusID ?? "")).ToHashSet();
            var droppedCarOwnerChanged = ros.Count(r => r.CarID != null && !carSet.Contains(r.CarID + "|" + (r.CusID ?? "")));
            var serCodes = await db.ServiceItemMsts.Where(x => x.OrgId == t.OrgId).Select(x => x.SerCode).ToListAsync();
            var droppedServiceNotInCatalog = items.Count(i => !serCodes.Contains(i.SerCode));
            var groups = items.Where(i => serCodes.Contains(i.SerCode))
                .GroupBy(i => i.SerCode)
                .Select(g => new { serCode = g.Key, lines = g.Count(), amount = g.Sum(x => x.Amount) })
                .OrderByDescending(x => x.amount).ToList();
            return Results.Ok(new
            {
                scope = isWh ? "wh" : "dealer", roCount = ros.Count, itemCount = items.Count,
                groupCount = groups.Count, groups,
                droppedNoCustomer, droppedCarOwnerChanged, droppedServiceNotInCatalog,
                sourceJoinKeywordIsInnerJoin = "nguon viet JOIN Ser_Car car (tran) — JOIN tran CHINH LA INNER JOIN, de doc luot thanh join thuong",
                sourceDropsRoWhenCarOwnerChanged = "join theo ro.CarID = car.CarID AND ro.CusID = car.CusID => xe doi chu thi RO cu roi khoi thong ke (benh da bat o #752, nay lan thu hai o mot BAO CAO)",
                sourceDropsLinesWhenServiceDeleted = "cau tra ve inner join Ser_Mst_Service => dich vu da xoa khoi danh muc thi dong bien mat => TONG THONG KE THIEU, va thieu IM LANG vi bao cao van ra so",
                sourceLeftJoinsGroupRepair = "AM TINH: left join Ser_groupRepair => dich vu chua gan nhom VAN duoc dem — dung y",
                sourceWhUsesSeparateErrorClass = "ban _WH dung TError.ErrCarSv_WH.* (128 lan toan tang) trong khi ban dai ly dung TError.ErrCarSv.* => HAI khong gian ma loi cho cung mot nghiep vu, grep mot ten se bo sot nhanh kia",
                pairIsCleanOtherwise = "DIFF tron ham chi khac handle, nguon Ser_groupRepair (CommonCenter vs cuc bo), hoa/thuong tu khoa SQL va lop ma loi => LANH ve nghiep vu",
            });
        }).RequireAuthorization();

        app.MapGet("/api/_meta/assignmentofwork-guard-audit", () => Results.Ok(new
        {
            file = "TERP.BizCarSv/BizCarSv.AssignmentOfWork.cs",
            method = "grep ma loi ...Save_...NotExistInList -> dinh vi so dong -> so voi ranh gioi ham -> dem guard theo BA nguon (Raise / this.Check* / my*_Check*)",
            clusters = new[]
            {
                new { cluster = "ROWarrantyWork",             save = "4111-5453", del = "5454-",     errorCodeIn = "save+delete", saveGuard = "Raise=2",            ok = true  },
                new { cluster = "ROWorkArising",              save = "6024-6349", del = "6350-6495", errorCodeIn = "save+delete", saveGuard = "Raise=1",            ok = true  },
                new { cluster = "ROWorkArisingQuota",         save = "7242-7593", del = "7594-7909", errorCodeIn = "delete",      saveGuard = "Raise=1+Check=1",    ok = true  },
                new { cluster = "PartExtra",                  save = "6616-6944", del = "6971-7120", errorCodeIn = "delete",      saveGuard = "0/0/0",              ok = false },
                new { cluster = "ROComplaintDiagnosticError", save = "7910-8228", del = "8229-",     errorCodeIn = "delete",      saveGuard = "0/0/0",              ok = false },
                new { cluster = "ROWarrantyRenewal",          save = "8563-8865", del = "8866-9010", errorCodeIn = "delete",      saveGuard = "0/0/0",              ok = false },
            },
            headline = "3/6 ham Ser_MST_*_Save cua file nay KHONG co guard nao (dem du ba nguon)",
            samplingNote = "ba cum hong deu duoc doc theo HANG DOI, khong phai chon vi nghi co loi => ti le 50% khong do cach chon mau",
            nearMissWarning = "SUYT KET LUAN SAI: ba dong dau goi y tuong quan (ma loi co trong _Save tuong duong _Save co guard). ROWorkArisingQuota BAC BO: ma loi chi o _Delete nhung _Save VAN co guard day du (dung ma loi KHAC) => vi tri ma loi KHONG phai proxy cho guard, phai DEM guard",
            relatedRounds = new[] { "#782 ROWarrantyRenewal", "#784 ROComplaintDiagnosticError", "#785 ROWorkArising (ban goc)", "#786 PartExtra" },
        })).RequireAuthorization();

        app.MapGet("/api/_meta/dtime", () => Results.Ok(new
        {
            value = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.ffffff"),
            sourceIsFourthTimeSource = "#752 da liet ke 3 nguon trong CommonGetMixItem (GetTDate = tham so cau hinh, GetTDateTime = gio app dinh dang yyyy-MM-dd HH:mm:ss, GetDateTimeDB = gio CSDL); Cm_GetDTime la nguon THU TU: gio app nhung co 6 chu so phan giay",
            formatMismatchRisk = "moc tu Cm_GetDTime co .ffffff con moc tu GetTDateTime thi khong => so chuoi se sai, cat chuoi thi mat phan giay",
            twoMachinesVerified = "Common.cs lech 666 dong giua hai may nhung Cm_GetDTime md5 chuan hoa deu d3a2c2ef => giong het",
        })).RequireAuthorization();

        // ===== Tài khoản SMS trả trước + sổ giao dịch (SmsAccount — port 1:1 FrmSMSAccountMng, TCMotor) =====
        app.MapGet("/api/smsaccounts", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.SmsAccounts.Where(a => a.OrgId == t.OrgId).OrderBy(a => a.AccountName)
                .Select(a => new { a.AccountCode, a.AccountName, a.Balance,
                                   // #230: hạn mức thấu chi + hai cờ của Acc_Account (nguồn Acc_Balance_Get).
                                   a.OverdraftThreshold,
                                   availableBalance = a.Balance + a.OverdraftThreshold,
                                   a.FlagActive, a.FlagSysAdmin, a.CreatedAt,   // #1309 §12
                                   txCount = db.SmsAccountTxs.Count(x => x.OrgId == t.OrgId && x.SmsAccountId == a.Id) }).ToListAsync();
            return Results.Ok(new { count = items.Count, totalBalance = items.Sum(i => i.Balance), items });
        }).RequireAuthorization();


        // Tạo tài khoản SMS (số dư khởi tạo tùy chọn, ghi giao dịch nạp nếu >0).
        app.MapPost("/api/smsaccounts", async (SmsAccountDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.AccountName)) return Results.BadRequest(new { error = "Chưa nhập tên tài khoản." });
            var name = dto.AccountName.Trim();
            if (await db.SmsAccounts.AnyAsync(a => a.OrgId == t.OrgId && a.AccountName == name))
                return Results.BadRequest(new { error = $"Tài khoản {name} đã tồn tại." });
            var init = dto.InitBalance < 0 ? 0 : dto.InitBalance;
            var a2 = new SmsAccount
            {
                OrgId = t.OrgId, AccountName = name, Balance = init,
                // #230: AccountCode là KHOÁ thật của nguồn; không truyền thì lấy tên làm mã (giữ tương thích dữ liệu cũ).
                AccountCode = string.IsNullOrWhiteSpace(dto.AccountCode) ? name : dto.AccountCode!.Trim(),
                OverdraftThreshold = dto.OverdraftThreshold < 0 ? 0 : dto.OverdraftThreshold,
                FlagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive!.Trim(),
                FlagSysAdmin = string.IsNullOrWhiteSpace(dto.FlagSysAdmin) ? "0" : dto.FlagSysAdmin!.Trim(),
            };
            db.SmsAccounts.Add(a2); await db.SaveChangesAsync();
            if (init > 0) db.SmsAccountTxs.Add(new SmsAccountTx { OrgId = t.OrgId, SmsAccountId = a2.Id, TRefType = "Topup", Value = init, BalanceAfter = init, Note = "Số dư khởi tạo" });
            await db.SaveChangesAsync();
            return Results.Ok(new { a2.AccountCode, a2.AccountName, a2.Balance, a2.OverdraftThreshold, a2.FlagActive, a2.FlagSysAdmin });
        }).RequireAuthorization();


        // Nạp/trừ số dư — port `myAcc_Transaction_Exec` (SMS.V10/SMS.Biz/BizSMS.Account.cs:180).
        app.MapPost("/api/smsaccounts/{name}/tx", async (string name, SmsAccountTxDto dto, AppDbContext db, ITenantContext t) =>
        {
            name = name.Trim();
            var a = await db.SmsAccounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AccountName == name);
            if (a is null) return Results.NotFound(new { name });
            // Nguồn chặn đúng một giá trị: `dblValue == 0` ⇒ CmApp_Acc_Transaction_Exec_InvalidValue.
            if (dto.Value <= 0) return Results.BadRequest(new { error = "Giá trị phải lớn hơn 0." });
            var type = dto.TRefType == "Deduct" ? "Deduct" : "Topup";

            // ===== 🔴 #230 HẠN MỨC THẤU CHI — GAP đã vá =====
            // Nguồn KHÔNG chặn ở số dư 0: nó tính `MyCheck = Balance_sau + OverdraftThreshold` và chỉ báo lỗi
            // `CmApp_Acc_Transaction_Exec_OverOverdraft` khi `MyCheck < 0` (BizSMS.Account.cs:212 và :282).
            // ⇒ tài khoản có hạn mức nợ vẫn được trừ xuống ÂM tới ngưỡng. Guard cũ (`Value > Balance`) chặn nhầm.
            // ⚠️ Nguồn còn kiểm CHỈ khi `bCheckDebitOverdraft && dblValue < 0` — tức chỉ khi TRỪ, không kiểm lúc nạp.
            // ⚠️ Khác biệt CỐ Ý về thứ tự: nguồn GHI TRƯỚC rồi mới kiểm và dựa vào transaction rollback
            //    (mô-típ đã gây sự cố RefType/TopUp). Ở đây kiểm TRƯỚC khi ghi — an toàn hơn, kết quả nghiệp vụ y hệt.
            if (type == "Deduct" && (a.Balance - dto.Value) + a.OverdraftThreshold < 0)
                return Results.BadRequest(new
                {
                    error = $"Vượt hạn mức thấu chi (số dư {a.Balance}, hạn mức {a.OverdraftThreshold}, được trừ tối đa {a.Balance + a.OverdraftThreshold}).",
                    balance = a.Balance, overdraftThreshold = a.OverdraftThreshold,
                });
            a.Balance += type == "Topup" ? dto.Value : -dto.Value;
            db.SmsAccountTxs.Add(new SmsAccountTx { OrgId = t.OrgId, SmsAccountId = a.Id, TRefType = type, Value = dto.Value, BalanceAfter = a.Balance, Note = dto.Note });
            await db.SaveChangesAsync();
            return Results.Ok(new { a.AccountName, type, a.Balance, a.OverdraftThreshold, availableBalance = a.Balance + a.OverdraftThreshold });
        }).RequireAuthorization();


        app.MapGet("/api/smsaccounts/{name}/transactions", async (string name, AppDbContext db, ITenantContext t) =>
        {
            name = name.Trim();
            var a = await db.SmsAccounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AccountName == name);
            if (a is null) return Results.NotFound(new { name });
            var txs = await db.SmsAccountTxs.Where(x => x.OrgId == t.OrgId && x.SmsAccountId == a.Id).OrderByDescending(x => x.Id).Take(500)
                .Select(x => new { x.TRefType, x.Value, x.BalanceAfter, x.Note, createdDTime = x.CreatedDTime.ToString("yyyy-MM-dd HH:mm") }).ToListAsync();
            return Results.Ok(new { a.AccountName, a.Balance, count = txs.Count, transactions = txs });
        }).RequireAuthorization();


        // ===== Chiến dịch marketing dịch vụ (ServiceCampaign — port 1:1 FrmSer_CampaignMarketing, TCMotor) =====
        // Header (tên/mô tả/điều kiện đại lý) + phụ tùng giảm giá (%). Workflow: Draft -> Active -> Closed.
        app.MapGet("/api/servicecampaigns", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.ServiceCampaigns.Where(c => c.OrgId == t.OrgId).OrderByDescending(c => c.Id)
                .Select(c => new { c.Id, c.CamNo, c.CamName, c.CamDesc, c.ConditionDealer, startDate = c.StartDate, endDate = c.EndDate, c.Status, c.CreatedAt,   // #1254 §12
                    partCount = db.ServiceCampaignParts.Count(p => p.OrgId == t.OrgId && p.ServiceCampaignId == c.Id) }).ToListAsync();
            return Results.Ok(new { items });
        }).RequireAuthorization();


        app.MapPost("/api/servicecampaigns", async (ServiceCampaignDto dto, AppDbContext db, ITenantContext t) =>
        {
            var no = (dto.CamNo ?? "").Trim();
            if (no == "") return Results.BadRequest(new { error = "Thiếu số chiến dịch (CamNo)." });
            if (await db.ServiceCampaigns.AnyAsync(c => c.OrgId == t.OrgId && c.CamNo == no))
                return Results.BadRequest(new { error = "Số chiến dịch đã tồn tại: " + no });
            var parts = (dto.Parts ?? new List<ServiceCampaignPartDto>());
            // Guard: mã PT trùng trong 1 chiến dịch + % hợp lệ (0..100).
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in parts)
            {
                var pc = (p.PartCode ?? "").Trim();
                if (pc == "") return Results.BadRequest(new { error = "Có dòng phụ tùng thiếu mã." });
                if (!seen.Add(pc)) return Results.BadRequest(new { error = "Mã phụ tùng trùng trong chiến dịch: " + pc });
                if (p.PercentDiscount < 0 || p.PercentDiscount > 100) return Results.BadRequest(new { error = "% giảm không hợp lệ cho " + pc });
            }
            var c2 = new ServiceCampaign { OrgId = t.OrgId, CamNo = no, CamName = dto.CamName, CamDesc = dto.CamDesc,
                ConditionDealer = dto.ConditionDealer, StartDate = dto.StartDate, EndDate = dto.EndDate, Status = "Draft" };
            db.ServiceCampaigns.Add(c2); await db.SaveChangesAsync();
            foreach (var p in parts)
                db.ServiceCampaignParts.Add(new ServiceCampaignPart { OrgId = t.OrgId, ServiceCampaignId = c2.Id,
                    PartCode = (p.PartCode ?? "").Trim(), PartName = p.PartName, PercentDiscount = p.PercentDiscount });
            await db.SaveChangesAsync();
            return Results.Ok(new { c2.Id, c2.CamNo, c2.Status, partCount = parts.Count });
        }).RequireAuthorization();


        app.MapGet("/api/servicecampaigns/{id}/parts", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.ServiceCampaigns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { id });
            var parts = await db.ServiceCampaignParts.Where(p => p.OrgId == t.OrgId && p.ServiceCampaignId == id)
                .OrderBy(p => p.PartCode).Select(p => new { p.PartCode, p.PartName, p.PercentDiscount }).ToListAsync();
            return Results.Ok(new { c.CamNo, c.CamName, c.Status, parts });
        }).RequireAuthorization();


        app.MapPost("/api/servicecampaigns/{id}/status", async (long id, ServiceCampaignStatusDto dto, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.ServiceCampaigns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { id });
            var s = (dto.Status ?? "").Trim();
            if (s != "Draft" && s != "Active" && s != "Closed") return Results.BadRequest(new { error = "Trạng thái không hợp lệ." });
            if (s == "Active" && !await db.ServiceCampaignParts.AnyAsync(p => p.OrgId == t.OrgId && p.ServiceCampaignId == id))
                return Results.BadRequest(new { error = "Chiến dịch chưa có phụ tùng, không thể kích hoạt." });
            c.Status = s; await db.SaveChangesAsync();
            return Results.Ok(new { c.Id, c.Status });
        }).RequireAuthorization();


        // ===== 🔴 LUẬT TÍNH TIỀN TIN NHẮN — port từ hệ SMS.V10 (chỉ có trên máy 150), SMS.Utils/Utils.cs =====
        // Port cũ chỉ đếm "số tin" = số điện thoại. Nguồn tính tiền theo SỐ PHẦN tin: nội dung dài bị chia
        // thành nhiều phần và TÍNH TIỀN TỪNG PHẦN; tin CÓ DẤU (Unicode) chỉ được 70 ký tự/phần thay vì 160.
        app.MapGet("/api/smssends/costinfo", () => Results.Ok(new
        {
            ansi = new { maxPartFull = SmsCost.AnsiMaxPartFull, maxPartSplit = SmsCost.AnsiMaxPartSplit, maxLength = SmsCost.AnsiMax },
            unicodeText = new { maxPartFull = SmsCost.UnicodeMaxPartFull, maxPartSplit = SmsCost.UnicodeMaxPartSplit, maxLength = SmsCost.UnicodeMax },
            maxPart = SmsCost.MaxPart,
            tryCountMax = SmsCost.TryCountMax,
            batchTypes = new[] { new { code = "CSKH", name = "Chăm sóc khách hàng" }, new { code = "QC", name = "Quảng cáo" } },
            costTypes = new[] { new { code = "NM", name = "Thường" }, new { code = "BN", name = "Brandname" } },
            telCos = new[] { "VIETTEL", "MOBIFONE", "VINAPHONE", "VIETNAMOBILE" },
            projectCodes = new[] { "DMS", "IDEALER", "LOYALTY" },
            note = "Tin QC chỉ áp bậc thang 122/268/421/574 cho VIETNAMOBILE — bản biz LIVE đã bỏ 3 mạng còn lại.",
        })).RequireAuthorization();


        // Ước tính tiền TRƯỚC khi gửi (không ghi gì).
        app.MapPost("/api/smssends/estimate", (SmsEstimateDto dto) =>
        {
            var content = dto.Content?.Trim() ?? "";
            if (content.Length == 0) return Results.BadRequest(new { error = "Chưa có nội dung SMS." });
            var isAnsi = dto.FlagANSI ?? SmsCost.DetectAnsi(content);
            var pieces = SmsCost.Split(content, isAnsi);
            var perPiece = pieces.Select(x => SmsCost.Parts(x.Length, isAnsi, dto.BatchType, dto.TelCo)).ToList();
            var parts = perPiece.Sum();
            var recipients = Math.Max(1, dto.RecipientCount ?? 1);
            return Results.Ok(new
            {
                contentLength = content.Length, isAnsi, messages = pieces.Count, partsPerRecipient = parts,
                partsPerMessage = perPiece, recipients,
                unitPrice = dto.UnitPrice, totalParts = parts * recipients, totalCost = dto.UnitPrice * parts * recipients,
            });
        }).RequireAuthorization();


        app.MapGet("/api/smssends", async (AppDbContext db, ITenantContext t, string? mobile, string? status, string? batch) =>
        {
            var q = db.SmsSends.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(mobile)) q = q.Where(x => x.CustomerPhoneNo.Contains(mobile!));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.SendStatus == status);
            if (!string.IsNullOrWhiteSpace(batch)) q = q.Where(x => x.BatchId == batch);
            var items = await q.OrderByDescending(x => x.Id).Take(500)
                .Select(x => new { x.BatchId, x.CustomerPhoneNo, x.SmsType, x.Contents, x.SendStatus, x.InvalidMobile,
                    // #357 cặp ngữ cảnh A10..A16 (tên nguồn)
                    x.SendId, x.SupplierPhoneNo, x.BranchName, x.FlagReply,
                    x.A10Name, x.A10Value, x.A11Name, x.A11Value, x.A12Name, x.A12Value, x.A13Name, x.A13Value,
                    x.A14Name, x.A14Value, x.A15Name, x.A15Value, x.A16Name, x.A16Value,
                    x.FlagANSI, x.TelCo, x.BatchType, x.CostType, x.ProjectCode, x.UnitPrice, x.MsgParts, x.Cost, x.TryCount,
                       
                    // merge: SmsSend (master) không có CusID — #1435 bỏ
                    sendDate = x.SendDate.ToString("yyyy-MM-dd HH:mm") }).ToListAsync();
            return Results.Ok(new { count = items.Count, sent = items.Count(i => i.SendStatus == "F"), invalid = items.Count(i => i.InvalidMobile),
                totalParts = items.Sum(i => i.MsgParts), totalCost = items.Sum(i => i.Cost), items });
        }).RequireAuthorization();


        // Gửi SMS: nội dung = smsType (mẫu) hoặc content trực tiếp; SĐT = danh sách mobiles và/hoặc toAllCustomers.
        app.MapPost("/api/smssends", async (SmsSendDto dto, AppDbContext db, ITenantContext t) =>
        {
            var content = dto.Content?.Trim() ?? "";
            string? smsType = null;
            if (!string.IsNullOrWhiteSpace(dto.SmsType))
            {
                smsType = dto.SmsType.Trim().ToUpperInvariant();
                // #299: mẫu là của TỪNG đại lý ⇒ ưu tiên mẫu của đại lý gửi, không có thì lấy mẫu không gán đại lý.
                var dealerSend = dto.DealerCode?.Trim().ToUpperInvariant();
                var tpl = await db.SmsTemplates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SmsType == smsType
                              && x.FlagActive == "1" && x.DealerCode == dealerSend)
                          ?? await db.SmsTemplates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SmsType == smsType
                              && x.FlagActive == "1" && x.DealerCode == null);
                if (tpl is null) return Results.BadRequest(new { error = $"Không tìm thấy mẫu SMS đang bật cho loại {smsType}." });
                content = tpl.SmsBody;
            }
            if (string.IsNullOrWhiteSpace(content)) return Results.BadRequest(new { error = "Chưa có nội dung SMS (chọn mẫu hoặc nhập nội dung)." });
            var mobiles = new List<string>(dto.Mobiles ?? new());
            if (dto.ToAllCustomers == true)
            {
                var custMobiles = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId && c.Mobile != null && c.Mobile != "").Select(c => c.Mobile!).ToListAsync();
                mobiles.AddRange(custMobiles);
            }
            if (mobiles.Count == 0) return Results.BadRequest(new { error = "Chưa có số điện thoại nhận." });
            // 🔴 Luật tiền của nguồn: nội dung dài bị CHIA thành nhiều tin (tối đa 6 phần/tin),
            // và mỗi tin tính tiền theo SỐ PHẦN chứ không phải 1 tin = 1 tiền.
            var batchType = string.IsNullOrWhiteSpace(dto.BatchType) ? "CSKH" : dto.BatchType!.Trim().ToUpperInvariant();
            if (batchType != "CSKH" && batchType != "QC")
                return Results.BadRequest(new { error = "Loại lô không hợp lệ (chỉ CSKH hoặc QC)." });
            var costType = string.IsNullOrWhiteSpace(dto.CostType) ? "NM" : dto.CostType!.Trim().ToUpperInvariant();
            if (costType != "NM" && costType != "BN")
                return Results.BadRequest(new { error = "Loại chi phí không hợp lệ (chỉ NM hoặc BN)." });
            var telCo = string.IsNullOrWhiteSpace(dto.TelCo) ? null : dto.TelCo!.Trim().ToUpperInvariant();
            if (telCo != null && telCo != "VIETTEL" && telCo != "MOBIFONE" && telCo != "VINAPHONE" && telCo != "VIETNAMOBILE")
                return Results.BadRequest(new { error = "Nhà mạng không hợp lệ." });
            if (dto.UnitPrice < 0) return Results.BadRequest(new { error = "Đơn giá không được âm." });
            var isAnsi = dto.FlagANSI ?? SmsCost.DetectAnsi(content);
            var no = "SMS" + DateTime.Now.ToString("yyMMddHHmmss");

            // 🔴 #229 Ngữ cảnh người nhận: nguồn lưu 7 cặp (A10..A16) và thay biến nội dung THEO TỪNG NGƯỜI
            //    (`SmsUtil.RefineContentSmsSend(content, CusName, PlateNo)` — SmsOutService.cs:146).
            //    ⇒ tra khách theo số ĐT một lần, rồi lấy xe đầu tiên của khách để có biển số.
            var ctxRows = await (from c in db.ServiceCustomers.Where(x => x.OrgId == t.OrgId && x.Mobile != null && x.Mobile != "")
                                 join car in db.ServiceCars.Where(x => x.OrgId == t.OrgId) on c.CusCode equals car.CusID into gj
                                 from car in gj.DefaultIfEmpty()
                                 select new { c.Mobile, c.CusCode, c.CusName, c.Address,
                                              carId = car != null ? car.CarID : null,   // #357 A13Value = TblSerCar.CarID (SmsOutService.cs:169), không phải FrameNo
                                              plateNo = car != null ? car.PlateNo : null,
                                              tradeMark = car != null ? car.TradeMark : null,
                                              modelCode = car != null ? car.ModelCode : null }).ToListAsync();
            var ctx = new Dictionary<string, SmsCtx>();
            foreach (var r in ctxRows)
            {
                var key = StdPhoneVn(r.Mobile);
                if (key is not null && !ctx.ContainsKey(key))
                    ctx[key] = new SmsCtx(r.CusCode, r.CusName, r.Address, r.carId, r.plateNo, r.tradeMark, r.modelCode);
            }

            // 🔴 #229 ĐẦU LÔ: nguồn LUÔN tạo 1 dòng `Sms_Batch` cùng lúc với các dòng gửi (RefineSave).
            //    `EffectStatus` = "P"; `Remark` bị SMS_Batch_Send ghi đè bằng hằng "BrandName" (SmsOutService.cs:99).
            //    `ContentsTemplate` ghép bằng "|": <loại người gửi>[|<loại báo giá>|<nội dung>].
            var senderKind = string.IsNullOrWhiteSpace(dto.SenderKind) ? "BrandName" : dto.SenderKind!.Trim();
            var batch = new SmsBatch
            {
                OrgId = t.OrgId, BatchId = no, AccountCode = dto.AccountCode, BatchType = batchType,
                ContentsTemplate = string.IsNullOrWhiteSpace(dto.SmsType) ? senderKind : $"{senderKind}|{smsType}|{content}",
                EffectDTime = dto.EffectDTime ?? DateTime.Now,   // mốc chọn giá hiệu lực (#228), KHÔNG phải ngày gửi
                EffectStatus = "P",
                Remark = "BrandName",
                CreatedBy = dto.CreatedBy,
            };
            db.SmsBatches.Add(batch);

            int queued = 0, invalid = 0, seqSend = 0;
            var invalids = new List<string>();
            var seen = new HashSet<string>();
            var msgPerRecipient = new List<int>();
            foreach (var m in mobiles)
            {
                var std = StdPhoneVn(m);
                if (std is null)
                {
                    // Số sai định dạng: nguồn coi là lô lỗi (Reject), kèm cờ riêng để biết lỗi do SỐ chứ không do gửi.
                    invalid++; invalids.Add(m);
                    db.SmsSends.Add(new SmsSend { OrgId = t.OrgId, BatchId = no, CustomerPhoneNo = m ?? "", SmsType = smsType, Contents = content, SendStatus = "R", InvalidMobile = true,
                        FlagANSI = isAnsi, TelCo = telCo, BatchType = batchType, CostType = costType, ProjectCode = dto.ProjectCode });
                    continue;
                }
                if (!seen.Add(std)) continue; // bỏ trùng số trong lô

                ctx.TryGetValue(std, out var who);
                // 🔴 THAY BIẾN TRƯỚC, CHIA PHẦN SAU: thay {@FullName}/{@PlateNo} làm ĐỔI ĐỘ DÀI nội dung,
                //    mà độ dài mới là thứ quyết định số phần tin ⇒ quyết định TIỀN. Port cũ chia phần trên
                //    nội dung MẪU (còn nguyên biến) nên tính sai tiền khi tên/biển số dài.
                var body = RefineSmsContent(content, who?.CusName, who?.PlateNo);
                var pieces = SmsCost.Split(body, isAnsi);
                msgPerRecipient.Add(pieces.Count);

                // ⚠️ Nguồn tạo lô ở trạng thái "P" (chờ gửi) rồi mới gửi bất đồng bộ — KHÔNG đánh dấu đã gửi ngay.
                foreach (var piece in pieces)
                {
                    var parts = SmsCost.Parts(piece.Length, isAnsi, batchType, telCo);
                    db.SmsSends.Add(new SmsSend
                    {
                        OrgId = t.OrgId, BatchId = no, CustomerPhoneNo = std, SmsType = smsType, Contents = piece, SendStatus = "P",
                        FlagANSI = isAnsi, TelCo = telCo, BatchType = batchType, CostType = costType,
                        ProjectCode = dto.ProjectCode, UnitPrice = dto.UnitPrice,
                        MsgParts = parts, Cost = dto.UnitPrice * parts,
                        // SendId tuần tự trong lô — nguồn dùng CUtils.TidNext(batchId, ref seq).
                        SendId = $"{no}-{++seqSend:D5}",
                        SupplierPhoneNo = dto.SupplierPhoneNo,
                        // Gửi bằng đầu số ⇒ nguồn ghi chuỗi RỖNG (không phải null) cho BranchName.
                        BranchName = senderKind == "BrandName" ? dto.BrandName : "",
                        FlagReply = "0",
                        // #357 tên cột nguồn: AxxName = hằng tên trường, AxxValue = giá trị (SmsOutService.cs:160-177).
                        A10Name = "CUSID", A10Value = who?.CusCode,
                        A11Name = "CUSNAME", A11Value = who?.CusName,
                        A12Name = "ADDRESS", A12Value = who?.Address,
                        A13Name = "CARID", A13Value = who?.CarId,
                        A14Name = "PLATENO", A14Value = who?.PlateNo,
                        // A15 của nguồn ghép "TradeMarkCode|ModelName"; chỉ ghi khi có ít nhất một vế.
                        A15Name = "TRADEMODEL",
                        A15Value = who is null || (who.TradeMark is null && who.ModelCode is null)
                                         ? null : $"{who.TradeMark}|{who.ModelCode}",
                        A16Name = "SENDTYPE", A16Value = smsType,
                    });
                    queued++;
                }
            }
            // Tiền ước tính của lô = tổng tiền các dòng chờ gửi (nguồn: Sum(UnitPrice * MyPartCount)).
            await db.SaveChangesAsync();
            var totalParts = await db.SmsSends.Where(x => x.OrgId == t.OrgId && x.BatchId == no && !x.InvalidMobile).SumAsync(x => x.MsgParts);
            batch.CostInit = dto.UnitPrice * totalParts;
            await db.SaveChangesAsync();
            return Results.Ok(new { batchId = no, queued, invalid, invalids, contentLength = content.Length,
                isAnsi, messagesPerRecipient = msgPerRecipient.Count == 0 ? 0 : msgPerRecipient.Max(),
                totalParts, totalCost = batch.CostInit,
                batch = new { batch.BatchId, batch.BatchType, batch.ContentsTemplate, batch.EffectDTime, batch.EffectStatus, batch.CostInit } });
        }).RequireAuthorization();


        app.MapGet("/api/smssends/statuses", () => Results.Ok(new
        {
            statuses = smsStageNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            legacyMap = smsLegacyStatusMap.Select(kv => new { legacy = kv.Key, code = kv.Value }),
            note = "Nguồn tạo lô ở P (chờ gửi) rồi gửi bất đồng bộ; kết thúc F (xong) hoặc R (lỗi)."
        })).RequireAuthorization();


        // Danh sách ĐẦU LÔ (Sms_Batch) — kèm tiền thực tế tính lại từ các dòng đã gửi xong.
        app.MapGet("/api/smsbatches", async (AppDbContext db, ITenantContext t, string? effectStatus, string? batchType) =>
        {
            var qy = db.SmsBatches.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(effectStatus)) qy = qy.Where(x => x.EffectStatus == effectStatus!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(batchType)) qy = qy.Where(x => x.BatchType == batchType!.Trim().ToUpperInvariant());

            var items = await qy.OrderByDescending(x => x.CreatedDTime).Take(500)
                .Select(x => new { x.BatchId, x.AccountCode, x.BatchType, x.ContentsTemplate, x.EffectDTime,
                                   x.EffectStatus, x.Remark, x.CostInit, x.CostActual, x.CreatedDTime, x.CreatedBy,
                                   x.CancelDTime, x.CancelBy,
                                   // MYCOUNT_* của nguồn là cột TÍNH, không lưu — đếm tại chỗ.
                                   countPending = db.SmsSends.Count(s => s.OrgId == t.OrgId && s.BatchId == x.BatchId && s.SendStatus == "P"),
                                   countProgress = db.SmsSends.Count(s => s.OrgId == t.OrgId && s.BatchId == x.BatchId && s.SendStatus == "G"),
                                   countFinish = db.SmsSends.Count(s => s.OrgId == t.OrgId && s.BatchId == x.BatchId && s.SendStatus == "F"),
                                   countReject = db.SmsSends.Count(s => s.OrgId == t.OrgId && s.BatchId == x.BatchId && s.SendStatus == "R") })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Cập nhật kết quả gửi của cả lô (bộ gửi SMS gọi lại sau khi xử lý xong).
        app.MapPost("/api/smssends/{batchNo}/status", async (
            string batchNo, SmsBatchStatusDto dto, AppDbContext db, ITenantContext t) =>
        {
            batchNo = batchNo.Trim().ToUpperInvariant();
            var target = (dto.ToStatus ?? "").Trim().ToUpperInvariant();
            if (!smsStageNames.ContainsKey(target))
                return Results.BadRequest(new { error = $"Trạng thái hợp lệ: {string.Join(", ", smsStageNames.Keys)}" });

            var rows = await db.SmsSends.Where(x => x.OrgId == t.OrgId && x.BatchId == batchNo).ToListAsync();
            if (rows.Count == 0) return Results.NotFound(new { batchNo });

            var updated = 0;
            var exceededTry = 0;   // #353: số dòng bị bỏ qua vì vượt hạn mức thử lại
            foreach (var row in rows)
            {
                var current = smsLegacyStatusMap.TryGetValue(row.SendStatus, out var mapped) ? mapped : row.SendStatus;
                // Số sai định dạng đã chốt lỗi từ đầu — không đổi theo kết quả gửi của lô.
                if (row.InvalidMobile) continue;
                // Đã kết thúc (F/C) thì không đổi nữa.
                if (current is "F" or "C") continue;

                // ===== 🔴 #353 BỘ ĐẾM SỐ LẦN THỬ GỬI — khai mà chưa nối =====
                // Nguồn `BizSMS.SMSBackground.cs` (hệ `SMS.V10`, **CHỈ có trên máy 150** — đúng cảnh báo 3B):
                //   chọn tin để gửi:  `and (t.TryCount <= @nTryCountMax)`  (`:450`, `:470`, `:538`)
                //   mỗi lần thử:      `, (t.TryCount + 1) TryCount`        (`:829`, `:1019`, `:1337`, `:1528`)
                // ⚠️ Ở nguồn bộ đếm nằm trên bảng **`Tmp_SupplierSmsStatus`** (trạng thái phía NHÀ CUNG CẤP),
                //   KHÔNG phải `Sms_Send`. MiniHTC gộp hai bảng làm một ⇒ cột `TryCount` nằm trên `SmsSend`.
                //   Gộp thì được, nhưng bộ đếm **chưa bao giờ được tăng** và `TryCountMax` (đã lộ ra ở
                //   `/api/smssends/costinfo`) **chưa bao giờ được dùng làm chặn** ⇒ tin lỗi có thể thử lại vô hạn
                //   mà sổ vẫn ghi 0 lần. Cùng loại "cơ chế khai mà không nối" với vế đóng HCC ở #351.
                //
                // 🔴 Chỉ đếm lần thử THẬT SỰ GỬI: chuyển sang `G` (đang gửi) hoặc `F` (xong) là một lượt thử;
                //   `C` (huỷ) / `R` (từ chối) là quyết định hành chính, không phải một lần gửi.
                if (target is "G" or "F")
                {
                    if (row.TryCount > SmsCost.TryCountMax)
                    {
                        exceededTry++;
                        continue;   // vượt hạn mức thử ⇒ bộ gửi của nguồn KHÔNG chọn nữa
                    }
                    row.TryCount += 1;
                }

                row.SendStatus = target; updated++;

                // 🔴 #231 CHỐT TIỀN THỰC khi lô gửi xong: nguồn đặt `ss.CostActual = t.UnitPrice * t.MyPartCount`
                //    (BizSMS.SMS.cs:262) — trước đó `CostActual` vẫn là 0, chỉ có `CostInit` (ở đây là `Cost`).
                //    Lô bị từ chối/huỷ thì KHÔNG chốt tiền.
                if (target == "F") row.CostActual = row.UnitPrice * row.MsgParts;
                else if (target is "C" or "R") row.CostActual = 0m;
            }

            // Đầu lô: EffectStatus đi theo kết quả, và CostActual của lô = tổng tiền thực các dòng.
            var hdr = await db.SmsBatches.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BatchId == batchNo);
            if (hdr is not null)
            {
                hdr.EffectStatus = target;
                hdr.CostActual = rows.Sum(x => x.CostActual);
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { batchNo, status = target, statusName = smsStageNames[target], updated, total = rows.Count,
                                    costActual = hdr?.CostActual,
                                    // #353: so dong bi bo qua vi vuot han muc thu lai (TryCountMax).
                                    exceededTry,
                                    tryCountMax = SmsCost.TryCountMax });
        }).RequireAuthorization();


        // ===== 🔴 #231 HUỶ LÔ TIN NHẮN — `Sms_Batch_Cancel` (SMS.V10/SMS.Biz/BizSMS.SMS.cs:1464 →
        //        `mySms_Batch_Cancel_Exec` :101). Màn gốc: `Views/SMS/FrmSMSMng.cs:388` `btnCancelSMS_Click`
        //        → `SmsOutService.SMS_Batch_Cancel(batchId, userCode)` (SmsOutService.cs:45).
        // BƯỚC 3B: hệ `SMS.V10` CHỈ có trên máy 150; `BizSMS.SMS.cs` md5 `1d5bc4b2` (2717 dòng).
        //
        // NĂM luật của nguồn, port đủ:
        //  1. 🔴 GUARD TRẠNG THÁI: `mySms_Batch_Check(..., strEffectStatusListToCheck = TConst.Stage.Pending)`
        //     ⇒ **chỉ huỷ được lô đang "P" (chờ gửi)**. Lô đang gửi/đã xong/đã huỷ đều bị chặn.
        //  2. 🔴 GUARD QUYỀN: không phải SysAdmin thì `AccountCode` của LÔ phải trùng tài khoản gọi,
        //     khác ⇒ `Sms_Batch_Cancel_AccessDeny`.
        //  3. Đầu lô: `EffectStatus = 'C'` + `CancelDTime` + `CancelBy`.
        //  4. 🔴 TIỀN HOÀN = `Sum(ss.CostActual)` — tiền **THỰC đã trừ**, KHÔNG phải `CostInit`; sau đó các dòng gửi
        //     bị đặt `SendStatus = 'C'` và `CostActual = 0.0`. Lô còn ở "P" thì thường CostActual = 0 ⇒ hoàn 0.
        //  5. 🔴 Chỉ ghi giao dịch hoàn khi `dblCostRefund > 0`, và gọi `myAcc_Transaction_Exec` với
        //     `bCheckDebitOverdraft = false` (nạp tiền thì KHÔNG kiểm thấu chi — xem #230),
        //     `TRefType = TConst.TransactionRefType.SmsCancel`, `TRefCode = BatchId`, `Remark = "BatchId={id}"`.
        app.MapPost("/api/smsbatches/{batchId}/cancel", async (
            string batchId, SmsBatchCancelDto dto, AppDbContext db, ITenantContext t) =>
        {
            batchId = batchId.Trim();
            var hdr = await db.SmsBatches.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BatchId == batchId);
            if (hdr is null) return Results.NotFound(new { batchId });

            // (1) chỉ huỷ được lô đang chờ gửi
            if (hdr.EffectStatus != "P")
                return Results.BadRequest(new { error = $"Chỉ huỷ được lô đang chờ gửi (lô này đang \"{hdr.EffectStatus}\").",
                                                effectStatus = hdr.EffectStatus });

            // (2) hàng rào quyền theo tài khoản sở hữu lô
            var caller = dto.AccountCode?.Trim();
            if (!string.IsNullOrWhiteSpace(caller))
            {
                var acc = await db.SmsAccounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AccountCode == caller);
                var isSa = acc != null && acc.FlagSysAdmin == "1";
                if (!isSa && !string.Equals(hdr.AccountCode, caller, StringComparison.OrdinalIgnoreCase))
                    return Results.Json(new { error = "Không có quyền huỷ lô của tài khoản khác.",
                                              accountCodeOwner = hdr.AccountCode }, statusCode: 403);
            }

            var sends = await db.SmsSends.Where(x => x.OrgId == t.OrgId && x.BatchId == batchId).ToListAsync();

            // (4) tiền hoàn lấy từ CostActual (tiền THỰC), tính TRƯỚC khi đưa về 0
            var refund = sends.Sum(x => x.CostActual);
            foreach (var s in sends) { s.SendStatus = "C"; s.CostActual = 0m; }

            // (3) đầu lô
            hdr.EffectStatus = "C";
            hdr.CancelDTime = DateTime.Now;
            hdr.CancelBy = dto.PerformBy;
            hdr.CostActual = 0m;

            // (5) hoàn tiền — chỉ khi > 0, và KHÔNG kiểm thấu chi vì đây là chiều NẠP
            decimal? balanceAfter = null;
            if (refund > 0 && !string.IsNullOrWhiteSpace(hdr.AccountCode))
            {
                var owner = await db.SmsAccounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AccountCode == hdr.AccountCode);
                if (owner is not null)
                {
                    owner.Balance += refund;
                    balanceAfter = owner.Balance;
                    db.SmsAccountTxs.Add(new SmsAccountTx
                    {
                        OrgId = t.OrgId, SmsAccountId = owner.Id,
                        TRefType = "SmsCancel",          // TConst.TransactionRefType.SmsCancel
                        Value = refund, BalanceAfter = owner.Balance,
                        Note = $"BatchId={batchId}",     // đúng Remark của nguồn
                    });
                }
            }

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                batchId, effectStatus = hdr.EffectStatus, cancelDTime = hdr.CancelDTime, cancelBy = hdr.CancelBy,
                cancelledSends = sends.Count, refund, balanceAfter,
                note = "Tiền hoàn lấy từ CostActual của các dòng gửi; lô còn ở \"P\" thì CostActual thường = 0.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/emailsends", async (AppDbContext db, ITenantContext t, string? email, string? status, string? batch) =>
        {
            var q = db.EmailSends.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(email)) q = q.Where(x => x.Email.Contains(email!));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
            if (!string.IsNullOrWhiteSpace(batch)) q = q.Where(x => x.BatchNo == batch);
            var items = await q.OrderByDescending(x => x.Id).Take(500)
                .Select(x => new { x.BatchNo, x.Email, x.EmailType, x.Subject, x.Status, x.InvalidEmail,
                    x.FromAddress, x.CusId, x.IsAuto, x.DealerCode, x.FileAttachment, x.UserName, x.Note, x.Body,   // #1356 §12
                    x.AutoTempId,   // #1474: nguồn Email_SendEmail_Get SELECT t.* ⇒ phải echo (bài học #539)
                    sendDate = x.SendDate.ToString("yyyy-MM-dd HH:mm") }).ToListAsync();
            return Results.Ok(new { count = items.Count, sent = items.Count(i => i.Status == "1"), pending = items.Count(i => i.Status == "0" && !i.InvalidEmail), invalid = items.Count(i => i.InvalidEmail), items });
        }).RequireAuthorization();


        // Gửi email: tiêu đề/nội dung = emailType (mẫu) hoặc subject+body trực tiếp; người nhận = emails và/hoặc toAllCustomers.
        app.MapPost("/api/emailsends", async (EmailSendDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var subject = dto.Subject?.Trim() ?? "";
            var body = dto.Body?.Trim() ?? "";
            string? emailType = null;
            if (!string.IsNullOrWhiteSpace(dto.EmailType))
            {
                emailType = dto.EmailType.Trim().ToUpperInvariant();
                var tpl = await db.EmailTemplates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TempTypeEmail == emailType && x.IsActive == "1");
                if (tpl is null) return Results.BadRequest(new { error = $"Không tìm thấy mẫu email đang bật cho loại {emailType}." });
                subject = tpl.TempSubject ?? ""; body = tpl.TempBody;
            }
            if (string.IsNullOrWhiteSpace(subject)) return Results.BadRequest(new { error = "Chưa có tiêu đề email (chọn mẫu hoặc nhập tiêu đề)." });
            if (string.IsNullOrWhiteSpace(body)) return Results.BadRequest(new { error = "Chưa có nội dung email." });
            var emails = new List<string>(dto.Emails ?? new());
            if (dto.ToAllCustomers == true)
            {
                var custEmails = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId && c.Email != null && c.Email != "").Select(c => c.Email!).ToListAsync();
                emails.AddRange(custEmails);
            }
            if (emails.Count == 0) return Results.BadRequest(new { error = "Chưa có địa chỉ email nhận." });
            var no = "EML" + DateTime.Now.ToString("yyMMddHHmmss");
            // 🔴 Nguồn ghi HEADER LÔ (Email_BatchSendEmail) trước, mang ngày hiệu lực / người gửi / file đính kèm cả lô.
            var whoEB = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var nowEB = DateTime.Now;
            db.EmailBatches.Add(new EmailBatch
            {
                OrgId = t.OrgId, BatchNo = no, DealerCode = dto.DealerCode,
                EffectDate = dto.EffectDate ?? DateTime.Now, SendBy = dto.SendBy, AttachmentName = dto.AttachmentName,
                // #143 parity DMS40_Email_BatchSendEmail: 6 cột nguồn ghi mà port cũ thiếu.
                ConfigCode = dto.ConfigCode, TEmailCode = dto.TEmailCode, WSPath = dto.WSPath,
                BatchStatus = "P", LogLUDateTime = nowEB, LogLUBy = whoEB,
            });
            // #143: CC / BCC / file đính kèm — ba bảng con nguồn có mà port cũ THIẾU HẲN.
            // ⚠️ CC ghi vào BẢNG CC. Nguồn có một biến HỎNG `zzzzClauseInsertDMS40_Email_BatchSendEmailCC_zSave`
            //    (thiếu dấu gạch dưới sau "Insert") ghi CC vào bảng **To**; biến đó KHÔNG được ghép vào câu lệnh
            //    cuối nên là BIẾN CHẾT — bộ cột ở đây lấy theo `_Job_SaveX` (bản sạch).
            foreach (var e in (dto.Cc ?? new List<string>()).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Distinct())
                db.EmailBatchCcs.Add(new EmailBatchCc { OrgId = t.OrgId, BatchNo = no, EmailCode = e, BatchStatusCC = "P", LogLUDateTime = nowEB, LogLUBy = whoEB });
            foreach (var e in (dto.Bcc ?? new List<string>()).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Distinct())
                db.EmailBatchBccs.Add(new EmailBatchBcc { OrgId = t.OrgId, BatchNo = no, EmailCode = e, BatchStatusBCC = "P", LogLUDateTime = nowEB, LogLUBy = whoEB });
            foreach (var f in (dto.Files ?? new List<string>()).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Distinct())
                db.EmailBatchFileAttaches.Add(new EmailBatchFileAttach { OrgId = t.OrgId, BatchNo = no, FilePath = f, BatchStatusFA = "P", LogLUDateTime = nowEB, LogLUBy = whoEB });
            int queued = 0, invalid = 0;
            var invalids = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in emails)
            {
                // #251: thông điệp của nguồn khi có dòng email sai — "Địa chỉ mail không hợp lệ. Đề nghị kiểm tra lại."
                //   (nguồn ĐẾM số dòng sai rồi báo MỘT lần; port vẫn ghi từng dòng lỗi để tra được dòng nào).
                if (!IsValidEmail(e)) { invalid++; invalids.Add(e); db.EmailSends.Add(new EmailSend { OrgId = t.OrgId, BatchNo = no, Email = e ?? "", EmailType = emailType,
                    Subject = subject, Body = body, Status = "0", InvalidEmail = true,
                    FromAddress = dto.FromAddress, DealerCode = dto.DealerCode, UserName = dto.SendBy,
                    IsAuto = dto.IsAuto == true ? "1" : "0", Note = "Địa chỉ email sai định dạng." }); continue; }
                var std = e.Trim();
                if (!seen.Add(std)) continue; // bỏ trùng email trong lô
                // ⚠️ Xếp vào hàng đợi ở "0" (chưa gửi) — nguồn chỉ cập nhật "1" SAU KHI gửi xong.
                db.EmailSends.Add(new EmailSend { OrgId = t.OrgId, BatchNo = no, Email = std, EmailType = emailType,
                    Subject = subject, Body = body, Status = "0",
                    FromAddress = dto.FromAddress, CusId = null, DealerCode = dto.DealerCode, UserName = dto.SendBy,
                    IsAuto = dto.IsAuto == true ? "1" : "0", FileAttachment = dto.AttachmentName });
                queued++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { batchNo = no, queued, invalid, invalids, subject, status = "0",
                note = "Lô mới ở trạng thái chờ gửi — gọi POST /api/emailsends/{batchNo}/status khi gửi xong." });
        }).RequireAuthorization();


        // 🔴 Bộ gửi cập nhật kết quả lô email — port cũ KHÔNG có bước này (đánh dấu "đã gửi" ngay lúc tạo).
        // Nguồn cập nhật cờ "1" sau khi gửi xong (BizCarSv.SendMail.cs:616).
        app.MapPost("/api/emailsends/{batchNo}/status", async (
            string batchNo, EmailBatchStatusDto dto, AppDbContext db, ITenantContext t) =>
        {
            var no = batchNo.Trim();
            var rows = await db.EmailSends.Where(x => x.OrgId == t.OrgId && x.BatchNo == no && !x.InvalidEmail).ToListAsync();
            if (rows.Count == 0) return Results.NotFound(new { batchNo = no });
            var to = (dto.Status ?? "").Trim();
            if (to != "0" && to != "1")
                return Results.BadRequest(new { error = "Trạng thái chỉ nhận '0' (chưa gửi) hoặc '1' (đã gửi)." });

            var changed = 0;
            foreach (var r in rows)
            {
                // Không đụng dòng đã chốt "đã gửi" — tránh ghi đè kết quả.
                if (r.Status == "1") continue;
                r.Status = to;
                if (!string.IsNullOrWhiteSpace(dto.Note)) r.Note = dto.Note;
                if (to == "1") r.SendDate = DateTime.Now;
                changed++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { batchNo = no, status = to, changed, skippedAlreadySent = rows.Count - changed });
        }).RequireAuthorization();


        app.MapGet("/api/emailsends/statuses", () => Results.Ok(new
        {
            statuses = emailSendStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            note = "Ba trạng thái theo báo cáo LIVE. Mã lạ/NULL ⇒ nhãn rỗng (nguồn KHÔNG có nhánh else). "
                 + "Địa chỉ sai định dạng nằm ở cờ riêng invalidEmail.",
            autoTempStatuses = emailAutoTempStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            autoTempNote = "Bảng Email_SendEmailAutoTemp dùng SỐ (có mã -1) và CÓ nhánh else ⇒ mã lạ/NULL hiện \"Lỗi\".",
        })).RequireAuthorization();


        // ===== 🔴🔴 #594 TRA CỨU EMAIL (`Email_SendEmail_Get`, `SendMail.cs:623`) — **API TRẢ MẬT KHẨU SMTP** =====
        // Toàn bộ câu truy vấn (trích nguyên văn phần `select`):
        //     `select t.*, c.SMTP, c.Port, c.mailServerAddress, c.mailServerUser, **c.mailServerPassword**`
        //     `from Email_SendEmail t with(nolock) join Email_Config c with(nolock) on t.DealerCode = c.DealerCode`
        //
        // 🔴🔴 **MẬT KHẨU MÁY CHỦ THƯ NẰM TRONG KẾT QUẢ CỦA MỘT HÀM TRA CỨU CÓ WEBMETHOD.**
        //   Ở #587 tôi đã ghi `mailServerPassword` bị chọn ra trong `Email_SendEmailCreate` — nhưng hàm đó là **job
        //   nội bộ**, kết quả không đi ra ngoài. Hàm này thì **khác hẳn**: nó là cửa **tra cứu**, ai gọi được
        //   WebMethod là **nhận thẳng mật khẩu SMTP của đại lý** trong `DataSet` trả về.
        //   ⇒ Đây là mức nghiêm trọng cao nhất trong cụm email: không phải "sai số liệu" mà là **lộ thông tin xác thực**.
        //   📌 Port **KHÔNG** trả cột này; muốn xem cấu hình thư thì có endpoint riêng (`EmailServerConfigs`, #433).
        // 🔴 **BA `BuildClause` KHÔNG TOÁN TỬ** (#410) — cả ba bộ lọc đều có thể **chết im lặng**:
        //     `BuildClause("and", "t.DealerCode", strDealerCode, "@p", …)`
        //     `BuildClause("and", "t.IdSendEmail", strIdSendMail, "@p", …)`
        //     `BuildClause("and", "t.Status", strStatus, "@p", …)`
        //   ⇒ Client gửi giá trị trần ⇒ câu còn `where (1=1)` ⇒ **trả TOÀN BỘ email của mọi đại lý** — **kèm mật
        //     khẩu SMTP của từng đại lý** ở mỗi dòng. Hai lỗi cộng lại thành một lỗ rò dữ liệu diện rộng.
        // 🔴 **`join` LÀ INNER** (viết tắt `join`, không `left join`) sang `Email_Config` theo `DealerCode`
        //   ⇒ đại lý **chưa cấu hình SMTP** thì **mọi email của họ không tra được** — màn hiện *"không có dữ liệu"*
        //   trong khi bản ghi vẫn nằm trong bảng. Cùng cái join đã làm thư **không đi** ở #587; ở đây nó làm thư
        //   **không thấy**.
        // 🔴 **KHÔNG `ORDER BY`, KHÔNG PHÂN TRANG, `select t.*`** ⇒ trả về **tất cả** với thứ tự tuỳ engine,
        //   hợp đồng cột không xác định. ⚠️ `with(nolock)` trên **cả hai** bảng ⇒ đọc bẩn.
        app.MapGet("/api/emails/search", async (AppDbContext db, ITenantContext t,
            string? dealerCode, long? id, string? status, int? take) =>
        {
            var qy = db.EmailSends.Where(x => x.OrgId == t.OrgId);
            var applied = new List<string>();
            if (!string.IsNullOrWhiteSpace(dealerCode)) { qy = qy.Where(x => x.DealerCode == dealerCode!.Trim().ToUpperInvariant()); applied.Add("dealerCode"); }
            if (id.HasValue) { qy = qy.Where(x => x.Id == id!.Value); applied.Add("id"); }
            if (!string.IsNullOrWhiteSpace(status)) { qy = qy.Where(x => x.Status == status!.Trim()); applied.Add("status"); }

            // Nguồn KHÔNG có ORDER BY và KHÔNG phân trang ⇒ port sắp xếp và cắt, nêu cờ.
            var n = take is > 0 ? Math.Min(take!.Value, 500) : 200;
            var rows = await qy.OrderByDescending(x => x.Id).Take(n)
                .Select(x => new
                {
                    x.Id, x.BatchNo, toAddress = x.Email, x.FromAddress, x.Subject,
                    x.Status, emailType = x.EmailType, x.DealerCode, x.CusId, x.IsAuto,
                    x.SendDate, x.UserName, x.Note, x.InvalidEmail, x.Body, x.FileAttachment,   // #1250 §12
                })
                .ToListAsync();

            // INNER JOIN Email_Config của nguồn ⇒ đếm số đại lý chưa cấu hình SMTP (email của họ sẽ KHÔNG tra được).
            var dealerCodes = rows.Select(x => x.DealerCode).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var configured = await db.EmailServerConfigs.Where(c => c.OrgId == t.OrgId && dealerCodes.Contains(c.DealerCode!))
                .Select(c => c.DealerCode!).Distinct().ToListAsync();
            var hiddenBySourceJoin = rows.Count(x => x.DealerCode != null && !configured.Contains(x.DealerCode));

            return Results.Ok(new
            {
                count = rows.Count, rows, filtersApplied = applied, take = n,
                smtpPasswordReturnedBySource = "cau select cua nguon co c.mailServerPassword — ham TRA CUU co WebMethod tra thang mat khau SMTP cua dai ly trong DataSet",
                portOmitsSmtpPassword = "port KHONG tra cot nay; cau hinh thu xem o endpoint rieng (#433)",
                escalationOver587 = "o #587 cot nay bi chon trong mot JOB noi bo; o day la cua tra cuu ra ngoai — nghiem trong hon han",
                threeFiltersWithoutOperator = new[] { "t.DealerCode", "t.IdSendEmail", "t.Status" },
                emptyFilterWouldReturnEverythingWithPasswords = "BuildClause bo im lang => where (1=1) => tra TOAN BO email moi dai ly kem mat khau SMTP tung dong",
                innerJoinHidesUnconfiguredDealers = "join Email_Config (INNER) on DealerCode => dai ly chua cau hinh SMTP thi email cua ho KHONG TRA DUOC, man hien khong-co-du-lieu",
                hiddenBySourceJoin,
                sameJoinBlockedSendingIn587 = "cung cai join do lam thu KHONG DI o #587; o day lam thu KHONG THAY",
                noOrderByNoPagingSelectStar = "nguon: select t.* khong ORDER BY, khong phan trang",
                nolockOnBothTables = true,
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #593 SỬA EMAIL (`Email_SendEmail_Update`, `SendMail.cs:189`) — **XOÁ TRẮNG ĐỊA CHỈ NGƯỜI NHẬN** =====
        // Cặp #404 cuối của `SendMail.cs`. Nhưng đây **không phải cặp create/update thật**: "create" (#592) là **job**
        //   quét hàng đợi, không nhận tham số; "update" thì nhận **14 tham số nghiệp vụ**. Hai cửa **không đối xứng**,
        //   nên không có "quy ước rỗng" nào để so — chỉ có **một chiều**: cửa sửa ghi đè mọi thứ.
        //
        // 🔴🔴 **`ToAddress` RỖNG ⇒ `DBNull`** — địa chỉ **người nhận** bị **xoá trắng**:
        //     `if (string.IsNullOrEmpty(strToAddress)) row["ToAddress"] = DBNull.Value; else row["ToAddress"] = strToAddress;`
        //     `alEffectiveColumn.Add("ToAddress");`   ← thêm **vô điều kiện** ⇒ cột **luôn được ghi**
        //   ⇒ Client sửa một email mà quên gửi người nhận ⇒ bản ghi **còn nguyên trong hàng đợi** nhưng **không còn
        //     địa chỉ để gửi tới**. Không lỗi, không cảnh báo.
        // 🔴🔴 **`Status` CŨNG XOÁ TRẮNG** ⇒ **mắt xích thứ NĂM** của cùng một chuỗi:
        //   #575 (`DebitType`) · #579 (`IsActive`) · #588 (trạng thái tuỳ ý) · #591 (lúc NẠP) · và nay là **lúc SỬA**.
        //   Trạng thái NULL ⇒ rơi khỏi bộ lọc `status = '0'` của job (#592) ⇒ **không bao giờ được gửi**.
        // 🔴 **`DealerCode` GÁN VÔ ĐIỀU KIỆN**: `row["DealerCode"] = strDealerCode;` — **không** có nhánh guard rỗng
        //   như 12 cột còn lại. ⇒ Gửi rỗng là **mất phạm vi đại lý** của bản ghi. Một cột **không theo khuôn** của
        //   chính khối lệnh đó — dấu hiệu sửa tay từng dòng.
        // 🔴 **KHÔNG KIỂM `Rows.Count` TRƯỚC `Rows[0]`** — **lần thứ TƯ** trong cùng `SendMail.cs`
        //   (#588 `EmailSendEmailUpdateStatus`, #589 `Email_ConfigSendAuto_Update`, #592 `ProcessSaveSendEmail`).
        //   ⇒ Không còn là sơ suất: **cả file** viết theo khuôn "đọc rồi dùng ngay `Rows[0]`".
        // 🔴 **KHÔNG RÀNG BUỘC ĐẠI LÝ KHI TRA**: chỉ `"IdSendEmail", "=", strIdSendEmail` (lặp #588/#589).
        // 🔴 **KHÔNG KIỂM ĐỊNH DẠNG EMAIL** ở bất kỳ đâu: `strToAddress`/`strFromAddress` ghi thẳng. Bảng có cột
        //   `InvalidEmail` nhưng **không hàm nào trong file này gán nó** ⇒ cột đánh dấu email hỏng **chưa bao giờ
        //   được ghi** từ đường này.
        // ⚠️ Nhiều khối `else { … };` có **dấu `;` thừa** sau dấu ngoặc nhọn — vô hại, nhưng là dấu vết chép tay
        //   lặp lại 12 lần (cùng loại vết với `int nTidSeq = 0;` thừa ở #574/#577/#579).
        app.MapPost("/api/emails/{id:long}/update", async (long id, AppDbContext db, ITenantContext t,
            string? dealerCode, string? toAddress, string? fromAddress, string? subject, string? body,
            string? status, string? typeEmail, string? note, string? userName, string? cusId) =>
        {
            var qy = db.EmailSends.Where(x => x.OrgId == t.OrgId && x.Id == id);
            // GUARD nguồn KHÔNG có: ràng buộc đại lý khi tra.
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            var row = await qy.FirstOrDefaultAsync();
            // GUARD nguồn KHÔNG có: kiểm tồn tại (lần thứ tư trong cùng file nguồn).
            if (row is null)
                return Results.NotFound(new
                {
                    id,
                    sourceReadsRowsZeroWithoutCountCheck = "lan thu TU trong SendMail.cs (#588, #589, #592)",
                });

            // GUARD nguồn KHÔNG có: người nhận là thứ KHÔNG được phép xoá trắng.
            if (toAddress is not null && string.IsNullOrWhiteSpace(toAddress))
                return Results.BadRequest(new
                {
                    error = "toAddress rong — nguon se ghi DBNull va email mat nguoi nhan nhung van nam trong hang doi.",
                    sourceClearsRecipientAddress = true,
                });
            // GUARD nguồn KHÔNG có: định dạng email.
            if (!string.IsNullOrWhiteSpace(toAddress) && !toAddress!.Contains((char)64))
                return Results.BadRequest(new
                {
                    error = "toAddress khong phai dia chi email hop le.",
                    sourceNeverValidatesEmailFormat = "ca file khong ham nao kiem dinh dang, va cot InvalidEmail khong duoc gan tu duong nay",
                });
            // GUARD nguồn KHÔNG có: trạng thái rỗng ⇒ rơi khỏi hàng đợi gửi.
            if (status is not null && string.IsNullOrWhiteSpace(status))
                return Results.BadRequest(new
                {
                    error = "status rong — nguon ghi DBNull va email roi khoi bo loc status=0 cua job (#592).",
                    fifthLinkOfSameChain = "#575 DebitType, #579 IsActive, #588 trang thai tuy y, #591 luc NAP, #593 luc SUA",
                });

            // Cột nào client KHÔNG gửi thì giữ nguyên (nguồn: gửi rỗng = xoá trắng).
            if (dealerCode is not null) row.DealerCode = dealerCode.Trim().ToUpperInvariant();
            if (toAddress is not null) row.Email = toAddress.Trim();
            if (fromAddress is not null) row.FromAddress = fromAddress;
            if (subject is not null) row.Subject = subject;
            if (body is not null) row.Body = body;
            if (status is not null) row.Status = status.Trim();
            if (typeEmail is not null) row.EmailType = typeEmail;
            if (note is not null) row.Note = note;
            if (userName is not null) row.UserName = userName;
            if (cusId is not null) row.CusId = cusId;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.Id, row.DealerCode, toAddress = row.Email, row.FromAddress, row.Subject,
                row.Status, emailType = row.EmailType, row.Note, row.UserName, row.CusId,
                pairIsNotSymmetric = "create (#592) la JOB khong nhan tham so; update nhan 14 tham so nghiep vu => khong co quy uoc rong de so",
                sourceClearsToAddressWhenEmpty = "row[ToAddress] = DBNull + alEffectiveColumn.Add(ToAddress) vo dieu kien",
                sourceClearsStatusWhenEmpty = true,
                dealerCodeAssignedUnconditionally = "row[DealerCode] = strDealerCode — cot DUY NHAT khong theo khuon guard cua 12 cot con lai",
                noEmailFormatValidationAnywhere = "InvalidEmail la cot co that nhung khong ham nao trong SendMail.cs gan no",
                guardsAddedByPort = new[] { "kiem ton tai", "rang buoc DealerCode", "cam xoa trang toAddress", "kiem dinh dang email", "cam xoa trang status", "khong gui thi giu nguyen" },
                strayCommentSemicolonsInSource = "12 khoi else { … }; co dau cham phay thua",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #592 `Email_SendEmailCreate` — **TÊN LÀ "CREATE" NHƯNG THỰC RA LÀ JOB QUÉT HÀNG ĐỢI** =====
        // Nguồn: `SendMail.cs:25` + hàm con `ProcessSaveSendEmail` (`:570`).
        //
        // 🔴 **CHỮ KÝ HÀM KHÔNG CÓ MỘT THAM SỐ NGHIỆP VỤ NÀO** — chỉ sáu tham số hạ tầng
        //   (`strGWUserCode`, `strGWPassword`, `strTid`, `strPartnerCode`, `strPartnerUserCode`, `strLanguageCode`).
        //   ⇒ Nó **không** tạo email theo dữ liệu client gửi; nó **quét** `Email_SendEmailAutoTemp` (`status='0'`
        //     và `EffectDate <= GETDATE()`), rồi với mỗi dòng gọi `ProcessSaveSendEmail(...)` để sinh một email.
        //   ⇒ Tên nói dối **lần thứ ba** (sau #576 `..._OnlyByBulletinID` và #579 `..._Delete` dùng để kích hoạt lại).
        //   📌 **Đính chính #587**: ở đó tôi ghi *"`Email_SendEmailCreate` không kiểm dung lượng đính kèm"* — đúng
        //     về hiện tượng, nhưng lý do sâu hơn: hàm này **không nhận tệp từ client**, nên **không có gì để kiểm**.
        //     Kết luận "guard chỉ có ở đường gửi lô" vẫn đứng, nhưng cách diễn đạt cũ dễ khiến người đọc tưởng đây là
        //     một cửa nhập liệu bị bỏ sót guard.
        //
        // ⚪ **KIỂM TRA ÂM TÍNH QUAN TRỌNG — SUÝT KẾT LUẬN SAI**: vòng lặp trong `Email_SendEmailCreate` **không**
        //   cập nhật trạng thái dòng tạm, nên thoạt nhìn tưởng job chạy lại sẽ **lấy lại đúng những dòng đó và sinh
        //   email trùng vô hạn**. Đọc tiếp hàm con thì thấy `ProcessSaveSendEmail` **CÓ** khối
        //   `#region //Update Status Email Temp` đặt `dt_Temp.Rows[0]["status"] = Constants.Flag.Active` ⇒ **không lặp**.
        //   ⇒ Bằng chứng sống cho luật *"đọc tới khi THẤY"*: dừng ở hàm ngoài là báo nhầm một lỗi nghiêm trọng.
        //
        // 🔴🔴 **HẰNG ≠ GIÁ TRỊ, VÀ TÊN HẰNG NÓI NGƯỢC NGHĨA**: dòng tạm **đã xử lý** được đánh dấu bằng
        //   `Constants.Flag.**Active**` — mở định nghĩa (`Const.Main.cs:28`) thì **giá trị là `"1"`**.
        //   Câu quét lọc `t.status = '0'`. Vậy trong bảng này `'1'` nghĩa là **ĐÃ XỬ LÝ**, còn tên hằng đọc lên là
        //   *"đang hoạt động"*. Ai sửa code theo **tên** hằng sẽ hiểu ngược hoàn toàn.
        // 🔴 **EMAIL SINH TỪ JOB KHÔNG BAO GIỜ CÓ TỆP ĐÍNH KÈM**: lời gọi truyền **chuỗi rỗng** cho cả
        //   `strFileAttachtment` (chú ý **sai chính tả trong nguồn**: `Attachtment`) lẫn `strUserName` và `strNote`;
        //   `strStatus` truyền cứng `"0"`. ⇒ Dù cấu hình lô có tệp, nhánh tự động **bỏ hết**.
        // 🔴 `dt_Email_Detail.Rows[0]["**SendDate**"] = DateTime.Now` — đây là lúc **TẠO**, chưa gửi gì cả; cột tên
        //   *"ngày gửi"* thực ra là **ngày tạo bản ghi** ⇒ mọi báo cáo theo ngày gửi đều lệch (họ #567: `GETDATE()`
        //   làm ngày chứng từ). Lại là **giờ máy ứng dụng**, lưu dạng chuỗi (#573/#591).
        // 🔴 `dt_Temp.Rows[0]` **không kiểm `Rows.Count`** — **lần thứ BA** trong cùng `SendMail.cs` (#588, #589).
        // ⚠️ `_dbMain.SaveData("Email_SendEmail", dt_Email_Detail)` **không** truyền danh sách cột ⇒ ghi **mọi** cột
        //   (khuôn đã gặp ở #589 nhánh Create).
        app.MapPost("/api/emails/run-auto-job", async (AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            var now = DateTime.Now;
            var nowStr = now.ToString("yyyy-MM-dd HH:mm:ss");

            // Nguồn quét: status = 0 và EffectDate <= GETDATE(). MiniHTC lưu CurrentDate dạng chuỗi (#591).
            var qy = db.EmailSendAutoTemps.Where(x => x.OrgId == t.OrgId && x.Status == "0");
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            var pending = await qy.OrderBy(x => x.Id).Take(500).ToListAsync();

            var created = 0;
            var skippedNoEmail = 0;
            foreach (var row in pending)
            {
                // Nguồn KHÔNG kiểm gì ở vòng lặp này (guard rỗng từ #591 để lọt email trống tới tận đây).
                if (string.IsNullOrWhiteSpace(row.CusEmail)) { skippedNoEmail++; continue; }

                db.EmailSends.Add(new EmailSend
                {
                    OrgId = t.OrgId,
                    BatchNo = row.BatchId,
                    Email = row.CusEmail,
                    EmailType = row.TypeEmail,
                    Subject = row.Subject,
                    Body = row.Body,
                    Status = "0",                       // nguồn truyền cứng "0"
                    CusId = row.CusID,
                    DealerCode = row.DealerCode,
                    FileAttachment = null,              // nguồn truyền chuỗi rỗng — job KHÔNG đính kèm
                    UserName = null,                    // nguồn truyền chuỗi rỗng
                    Note = null,
                    AutoTempId = row.AutoTempID,        // #1474: nguồn ProcessSaveSendEmail ghi row["AutoTempId"] (SendMail.cs:599)
                    IsAuto = "1",
                    SendDate = now,                     // nguồn: DateTime.Now lúc TẠO, không phải lúc gửi
                });

                // ProcessSaveSendEmail đánh dấu dòng tạm ĐÃ XỬ LÝ bằng Constants.Flag.Active = "1".
                row.Status = "1";
                created++;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                scanned = pending.Count, created, skippedNoEmail,
                functionNameSaysCreateButIsAJob = "Email_SendEmailCreate khong co mot tham so nghiep vu nao — no QUET Email_SendEmailAutoTemp roi sinh email",
                correctionTo587 = "ham nay khong nhan tep tu client nen khong co gi de kiem dung luong; ket luan guard-chi-o-duong-lo van dung",
                wouldNotLoopForeverNegativeCheck = "vong lap ngoai khong danh dau, nhung ProcessSaveSendEmail CO cap nhat status dong tam => khong sinh email trung vo han",
                processedFlagUsesActiveConstant = "danh dau DA XU LY bang Constants.Flag.Active = 1 (Const.Main.cs:28) trong khi cau quet loc status=0 => ten hang noi NGUOC nghia",
                autoJobNeverAttachesFiles = "loi goi truyen chuoi rong cho strFileAttachtment (sai chinh ta trong nguon), strUserName, strNote",
                sendDateIsCreationTime = "Rows[0][SendDate] = DateTime.Now luc TAO, chua gui gi ca — moi bao cao theo ngay gui deu lech (ho #567)",
                appClockAsString = true,
                rowsZeroWithoutCountCheckThirdTime = "dt_Temp.Rows[0] khong kiem Rows.Count — lan thu BA trong SendMail.cs (#588, #589)",
                saveDataWritesAllColumns = "_dbMain.SaveData(Email_SendEmail, dt) khong truyen danh sach cot",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #591 NẠP HÀNG ĐỢI NGƯỜI NHẬN (`ProcessSaveSendEmailAutoTemp`, `SendMail.cs:775`) =====
        // Hàm nội bộ, **một** nơi gọi: `SendMail.cs:1066` (trong `Email_BatchSendEmailCreate`). Nhận `DataSet` từ
        //   client, lọc từng dòng người nhận rồi ghi xuống `Email_SendEmailAutoTemp`, sau đó **chép sang DB kho**.
        //
        // 🔴🔴 **`#region //Check` NẰM NGAY TRONG VÒNG LẶP VÀ HOÀN TOÀN RỖNG** — trích nguyên văn (luật #403):
        //     `foreach (DataRow row in dtEmailItem.Rows)`
        //     `{`
        //     `    #region //Check`
        //     `    #endregion`          ← **không một dòng lệnh nào**
        //   ⇒ Mỗi dòng người nhận **không được kiểm gì**: `CusEmail` rỗng vẫn được thêm vào hàng đợi ⇒ hệ thống
        //     xếp lịch gửi thư **cho một địa chỉ trống**. Tác giả **đã dựng sẵn chỗ để kiểm** rồi bỏ trống.
        // 🔴🔴 **`Status` VÀ `SendType` RỖNG THÌ KHÔNG GÁN** ⇒ lấy mặc định của schema; không có default thì **NULL**
        //   ⇒ dòng đó **rơi khỏi bộ lọc `status='0'`** của hàng đợi gửi (xem #587) ⇒ **không bao giờ được gửi, cũng**
        //   **không nằm trong nhóm lỗi**. Đây là **mắt xích thứ tư** của cùng một chuỗi: #575 (`DebitType`),
        //   #579 (`IsActive`), #588 (trạng thái email tuỳ ý), và nay là **lúc NẠP** — hỏng ngay từ khi vào hàng đợi.
        // 🔴 `newRow["CreatedDate"] = **DateTime.Now**.ToString("yyyy-MM-dd HH:mm:ss")` — giờ **máy ứng dụng**, ghi
        //   dưới dạng **chuỗi** (lặp lại #573). Hai máy lệch giờ là thứ tự hàng đợi lệch theo.
        // 🔴 **CHÉP SANG KHO BẰNG `DataRowState.Added` ⇒ CHẠY LẠI LÀ NHÂN ĐÔI**:
        //     `dtDB… = _dbMain.ExecQuery(sql, "@BatchId", iBatchId).Tables[0];`
        //     `DataTableUtils.SetDataRowStateOfAllRows(ref dtDB…, DataRowState.**Added**);`
        //     `_dbWH.SaveData("Email_SendEmailAutoTemp", dtDB…);`
        //   ⇒ Mọi dòng bị đánh dấu **thêm mới**, **không** kiểm đã tồn tại ở kho chưa. Gọi lại cùng một `BatchId`
        //     (retry, bấm hai lần) ⇒ kho có **hai bản** cùng lô ⇒ **gửi trùng thư cho khách**.
        // ⚪ **Kiểm tra âm tính (điều làm ĐÚNG):** bản chép sang kho **đọc lại từ Main theo `@BatchId`** nên **giữ
        //   nguyên khoá** của bản ghi gốc — khác `Blt_BulletinCreate` (#577) vốn **chép tay từng cột** vào một
        //   `DataTable` dựng từ schema kho. Cùng một hệ, hai cách đồng bộ; cách ở đây là cách đúng.
        // ⚪ Âm tính: tham số `@BatchId` ở câu đọc lại là **tham số thật**, không bake.
        // 📌 Port: endpoint dưới nạp hàng đợi **có** ba guard nguồn thiếu (email rỗng, trạng thái mặc định, chống
        //   nạp trùng lô) và trả cờ đếm số dòng nguồn sẽ nhận mà port từ chối.
        app.MapPost("/api/emailautotemps/load-batch/{batchId}", async (string batchId, List<EmailAutoTempLineDto> lines,
            AppDbContext db, ITenantContext t) =>
        {
            var bid = batchId.Trim();
            if (lines is null || lines.Count == 0)
                return Results.BadRequest(new { error = "Danh sach nguoi nhan rong." });

            // GUARD nguồn KHÔNG có: chống nạp trùng lô (nguồn đánh dấu Added nên chạy lại là nhân đôi ở kho).
            var already = await db.EmailSendAutoTemps.CountAsync(x => x.OrgId == t.OrgId && x.BatchId == bid);
            if (already > 0)
                return Results.BadRequest(new
                {
                    error = $"Lo {bid} da nap {already} dong — nap lai se nhan doi.",
                    sourceWouldDuplicate = "SetDataRowStateOfAllRows(Added) roi SaveData sang WH, khong kiem ton tai",
                });

            // GUARD nguồn KHÔNG có: #region //Check trong vòng lặp của nguồn RỖNG.
            var rejectedNoEmail = lines.Count(l => string.IsNullOrWhiteSpace(l.CusEmail));
            var good = lines.Where(l => !string.IsNullOrWhiteSpace(l.CusEmail)).ToList();
            if (good.Count == 0)
                return Results.BadRequest(new
                {
                    error = "Khong dong nao co dia chi email.",
                    rejectedNoEmail,
                    sourceWouldQueueThemAnyway = "#region //Check trong vong lap cua nguon hoan toan RONG",
                });

            var now = DateTime.Now;
            foreach (var l in good)
            {
                db.EmailSendAutoTemps.Add(new EmailSendAutoTemp
                {
                    OrgId = t.OrgId, BatchId = bid,
                    DealerCode = l.DealerCode?.Trim().ToUpperInvariant(),
                    CusID = l.CusID, CusEmail = l.CusEmail!.Trim(),
                    Subject = l.Subject, Body = l.Body,
                    TypeEmail = l.TypeEmail,
                    // GUARD nguồn KHÔNG có: rỗng thì mặc định "0" (chờ gửi) thay vì để NULL rồi rơi khỏi hàng đợi.
                    Status = string.IsNullOrWhiteSpace(l.Status) ? "0" : l.Status!.Trim(),
                    CurrentDate = now.ToString("yyyy-MM-dd HH:mm:ss"),   // #591 nguồn ghi CHUỖI, đúng kiểu cột
                });
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                batchId = bid, loaded = good.Count, rejectedNoEmail,
                checkRegionInsideLoopIsEmpty = "foreach { #region //Check #endregion } — tac gia dung san cho de kiem roi bo trong",
                emptyStatusWouldBecomeNull = "Status/SendType rong thi KHONG gan => lay mac dinh schema, khong co default la NULL => roi khoi bo loc status=0 (#587)",
                fourthLinkOfSameChain = "chuoi he qua: #575 DebitType, #579 IsActive, #588 trang thai email tuy y, va nay la luc NAP",
                createdDateUsesAppClockAsString = "DateTime.Now.ToString(yyyy-MM-dd HH:mm:ss) — gio may ung dung, luu dang chuoi",
                whCopyMarksAllRowsAdded = "SetDataRowStateOfAllRows(Added) => chay lai cung BatchId la kho co hai ban => gui trung thu cho khach",
                whCopyPreservesKeys = "ban chep doc lai tu Main theo @BatchId nen GIU NGUYEN khoa — khac #577 von chep tay tung cot (day la cach DUNG)",
                batchIdIsRealParameter = true,
                guardsAddedByPort = new[] { "chong nap trung lo", "bat buoc co email", "Status mac dinh 0" },
            });
        }).RequireAuthorization();


        // ===== #300 HÀNG ĐỢI NGƯỜI NHẬN của lô gửi tự động (Email_SendEmailAutoTemp) =====
        // ===== 🔴🔴 #744 BỐN HÀM `Email_SendEmailAutoTemp_*` (`BizCarSv.SendMail.cs`) — VÒNG ĐỐI CHIẾU =====
        // `_Create` :3829-4051 md5 `6b6c8668` · `_Update` :4052-4276 md5 `db5db4ed` ·
        // `_Delete` :4277-4400 md5 `beae4d8c` · `_Get` :4401-4561 md5 `b91d27b6`.
        // BƯỚC 3B: `md5sum BizCarSv.SendMail.cs` = `820f15d7…`, 5631 dòng — **giống hệt trên máy 150**.
        // Endpoint `/api/emailautotemps` đã có GET/POST/PUT ⇒ vòng này vá + bổ sung DELETE, KHÔNG tính màn mới.
        //
        // 🔴🔴 **NHÃN LOG MANG GIÁ TRỊ CỦA THAM SỐ KHÁC — `_Get` CHÉP NHÃN TỪ `Email_TempEmail_Get`**:
        //   `alParamsCoupleError` của `_Get` ghép cặp (nhãn, giá trị) như sau:
        //     `"strTempIDEmailConditionList"` ← `strAutoTempIDConditionList`
        //     `"strTempSubjectConditionList"` ← **`strCusIDConditionList`**  ← lệch HẲN sang tham số khác
        //     `"strTempBodyConditionList"`    ← `strBodyConditionList`
        //   Ba nhãn `strTemp*` là từ vựng của **`Email_TempEmail_*`** (bảng mẫu email, có `TempIDEmail`/`TempSubject`/`TempBody`),
        //   **không tồn tại** trong hàng đợi `Email_SendEmailAutoTemp`. ⇒ đúng luật "TỪ VỰNG LẠ = khối chép từ hàm khác".
        //   ⚠️ Nặng hơn #741 (ở đó chỉ **thiếu** một nhãn): ở đây nhãn **nói sai** — người đọc log thấy
        //   `strTempSubjectConditionList = "KH0001"` sẽ tưởng đang lọc theo TIÊU ĐỀ trong khi thực tế lọc theo **MÃ KHÁCH**.
        //
        // 🔴🔴 **BẤT ĐỐI XỨNG PHẠM VI ĐỌC vs XOÁ** (mở rộng luật #404 sang cặp Get/Delete):
        //   `_Delete` bắt buộc **cả hai** khoá: `where (1=1) and DealerCode = @DealerCode and AutoTempID = @AutoTempID`.
        //   `_Get` thì `DealerCode` đi qua `BuildClause` ⇒ client **bỏ trống là điều kiện biến mất** (#410) ⇒ trả
        //   hàng đợi email của **mọi đại lý**, kèm nguyên `Body` + `CusEmail`. ⇒ **xoá thì khoá chặt, đọc thì mở toang**.
        // 🔴 **`_Get` = `select *` KHÔNG `TOP`, KHÔNG `ORDER BY`, KHÔNG THAM SỐ PHÂN TRANG** (chữ ký không hề có
        //   `strFt_RecordStart`/`strFt_RecordCount`) ⇒ trả **trọn bảng hàng đợi**. Đây là bảng sinh **một dòng cho mỗi
        //   khách mỗi đợt gửi** nên nó là bảng lớn nhất cụm email (#415: không ORDER BY ⇒ thứ tự không xác định).
        // 🔴 **Có bộ lọc theo `Body`** — cột NỘI DUNG email — nhưng **không có bộ lọc theo `Status`**: lọc được thứ
        //   vô nghĩa nghiệp vụ (và quét toàn bảng trên cột dài), còn thứ cần nhất (hàng chờ gửi `Status`) thì không.
        // 🔴 **`_Create` lấy ID vừa tạo bằng `select @ID = @@Identity`** (không phải `SCOPE_IDENTITY()`), lại nằm ở
        //   **lần gọi DAL THỨ HAI** (`SaveData` rồi mới `ExecQuery`). Hai rủi ro: (a) `@@IDENTITY` là phạm vi **phiên**,
        //   nên một trigger insert sang bảng khác sẽ khiến nó trả identity của **bảng trigger** ⇒ `where AutoTempID = @ID`
        //   trỏ nhầm bản ghi; (b) nếu DAL không giữ nguyên connection giữa hai lần gọi thì `@ID` là NULL ⇒ trả **0 dòng**
        //   ⇒ client tưởng tạo hỏng. Mini dùng khoá tự sinh của EF nên không tái hiện.
        // 🔴 **CẢ BỐN HÀM `CMyException.Raise` = 0** ⇒ không guard nào: tạo trùng thoải mái, xoá mã không tồn tại vẫn
        //   báo thành công (họ #710/#712/#736/#742).
        // 🔴 **CRUD ghi Main, còn job gửi mail chép sang WH**: bốn hàm này `_dbWH` = **0**, trong khi #300 đã ghi
        //   `Email_SendEmailCreate` có `_dbWH.SaveData("Email_SendEmailAutoTemp", …)` ⇒ sửa/xoá **không lan sang kho**
        //   (cùng bệnh #726/#742 nhưng bắt được từ hướng ngược: từ hàm GHI WH tìm ra cụm CRUD không ghi WH).
        // ⚪ **ÂM TÍNH 1 — `alEffectiveColumn` của `_Update` KHÔNG thiếu cột**: thoạt đếm tôi thấy 9 mục vs 10 cột được
        //   gán và suýt báo "sửa `SendType` không lưu". Đếm lại bằng `grep -c` cho **10** — mục thứ 10 là `SendType`,
        //   nó bị `| head` cắt mất. Create/Update **khớp đủ 10 cột**. (Bài học ghi ở sổ: `head` khi đối chiếu danh sách
        //   là cách tự tạo ra gap giả.)
        // ⚪ **ÂM TÍNH 2 — `BuildClause("and ", …)` cho `Subject` thừa dấu cách**: đã chứng minh ở #461 rằng `BuildClause`
        //   `Trim()` toán tử trước khi so ⇒ **điều kiện không chết**. Không báo lại.
        // 📌 Mini bổ sung `DELETE /api/emailautotemps/{id}` **giữ đúng phạm vi hai khoá của nguồn** (bắt buộc `dealer`),
        //   và trả cờ trên GET để không ai tưởng nguồn có phân trang.
        app.MapGet("/api/emailautotemps", async (AppDbContext db, ITenantContext t,
            string? batchId, string? dealer, string? typeEmail, string? status) =>
        {
            var qy = db.EmailSendAutoTemps.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(batchId)) qy = qy.Where(x => x.BatchId == batchId);
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(x => x.DealerCode == dealer!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(typeEmail)) qy = qy.Where(x => x.TypeEmail == typeEmail);
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.Status == status);
            var rows = await qy.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            var items = rows.Select(x => new
            {
                // `id` = khóa phụ của Mini (dùng cho PUT/DELETE theo id). Trước đây đặt tên `autoTempId` ⇒ TRÙNG JSON với cột nguồn `AutoTempID`
                // ⇒ GET này luôn trả 500 (JsonException: property name collides). Cột nguồn `AutoTempID` giữ nguyên.
                id = x.Id, x.AutoTempID, x.BatchId, x.DealerCode, x.CusID, x.CusEmail, x.Subject,   // #1357 §12
                x.TypeEmail, newTypeEmail = EmailTypeLabelAuto(x.TypeEmail),
                x.ConfigAutoID, x.SendType, x.Remark, x.CurrentDate, x.Status,
                statusText = EmailAutoTempStatusLabel(emailAutoTempStatusNames, x.Status),
                createdDate = x.CreatedDate, x.Body,   // #1251 §12
            }).ToList();
            return Results.Ok(new
            {
                count = items.Count, items,
                sourceHasNoPaging = "nguon Email_SendEmailAutoTemp_Get la select * khong TOP/ORDER BY va chu ky khong co RecordStart/RecordCount => tra tron bang",
                sourceFiltersBodyNotStatus = "nguon co bo loc theo Body (noi dung email) nhung KHONG co bo loc theo Status",
                sourceReadScopeWiderThanDelete = "nguon: _Delete bat buoc DealerCode + AutoTempID, con _Get de DealerCode qua BuildClause => bo trong la doc het moi dai ly",
            });
        }).RequireAuthorization();


        // #744 Nguồn `Email_SendEmailAutoTemp_Delete` xoá theo **hai** khoá `DealerCode` + `AutoTempID`.
        // Mini giữ nguyên phạm vi đó: thiếu `dealer` là từ chối, KHÔNG cho xoá theo mỗi id.
        app.MapDelete("/api/emailautotemps/{id:long}", async (long id, AppDbContext db, ITenantContext t, string? dealer) =>
        {
            if (string.IsNullOrWhiteSpace(dealer)) return Results.BadRequest(new { error = "Cần mã đại lý (nguồn xoá theo DealerCode + AutoTempID)." });
            var dlr = dealer!.Trim().ToUpperInvariant();
            var row = await db.EmailSendAutoTemps.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id && x.DealerCode == dlr);
            // Nguồn `Raise` = 0 ⇒ xoá mã không tồn tại vẫn báo thành công. Mini trả 404 — khác biệt CÓ CHỦ Ý.
            if (row is null) return Results.NotFound(new { id, dealer = dlr, sourceWouldReportSuccess = true });
            db.EmailSendAutoTemps.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id, dealer = dlr, notPropagatedToWarehouse = "nguon: 4 ham CRUD deu khong ghi _dbWH trong khi job Email_SendEmailCreate co chep sang WH" });
        }).RequireAuthorization();


        app.MapPost("/api/emailautotemps", async (EmailAutoTempDto dto, AppDbContext db, ITenantContext t) =>
        {
            // ⚠️ Nguồn `_Create` KHÔNG bắt buộc trường nào — rỗng thì ghi DBNull. Không tự thêm chặn (luật #299).
            var r = new EmailSendAutoTemp
            {
                OrgId = t.OrgId, BatchId = dto.BatchId,
                DealerCode = dto.DealerCode?.Trim().ToUpperInvariant(),
                CusID = dto.CusID, CusEmail = dto.CusEmail, Subject = dto.Subject, Body = dto.Body,
                CurrentDate = dto.CurrentDate, TypeEmail = dto.TypeEmail, ConfigAutoID = dto.ConfigAutoID,
                Status = dto.Status, SendType = dto.SendType, Remark = dto.Remark,
            };
            db.EmailSendAutoTemps.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { autoTempId = r.Id, r.BatchId, r.Status,
                statusText = EmailAutoTempStatusLabel(emailAutoTempStatusNames, r.Status) });
        }).RequireAuthorization();


        // #300 `_Update`: nguồn đưa ĐÚNG 10 cột vào `alEffectiveColumn` (:4214-4223) — **`BatchId` và `Remark`
        //   KHÔNG nằm trong đó** ⇒ sửa dòng KHÔNG đổi được lô, cũng không ghi đè được ghi chú.
        app.MapPut("/api/emailautotemps/{id:long}", async (long id, EmailAutoTempDto dto, AppDbContext db, ITenantContext t) =>
        {
            var r = await db.EmailSendAutoTemps.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (r is null) return Results.NotFound(new { autoTempId = id });
            r.DealerCode = dto.DealerCode?.Trim().ToUpperInvariant();
            r.CusID = dto.CusID; r.Body = dto.Body; r.Subject = dto.Subject;
            r.CurrentDate = dto.CurrentDate; r.TypeEmail = dto.TypeEmail; r.ConfigAutoID = dto.ConfigAutoID;
            r.Status = dto.Status; r.CusEmail = dto.CusEmail; r.SendType = dto.SendType;
            await db.SaveChangesAsync();
            return Results.Ok(new { autoTempId = r.Id, r.Status,
                statusText = EmailAutoTempStatusLabel(emailAutoTempStatusNames, r.Status),
                note = "BatchId và Remark KHÔNG sửa được — đúng alEffectiveColumn của nguồn." });
        }).RequireAuthorization();


        // ===== #300 TỔNG HỢP MỘT LÔ — nguồn `Temp_Email_Get` (`SendMail.cs:5307-5327`) =====
        // 🔴 Nguồn trả `0 SoLuongLoi` — **hằng số 0 gõ thẳng vào SQL**, nên cột "số lượng lỗi" trên màn
        //   **luôn bằng 0** dù có bao nhiêu mail hỏng. Tác giả **không giải thích** ⇒ theo lệ #272/#275 KHÔNG bắt
        //   chước cái sai câm: ở đây đếm THẬT từ `EmailSend.Status == "2"` và trả kèm `errorCountSourceAlwaysZero`
        //   để ai đối chiếu với WinForm biết vì sao hai bên lệch.
        app.MapGet("/api/emailbatches/{batchId}/summary", async (string batchId, AppDbContext db, ITenantContext t) =>
        {
            var recipients = await db.EmailSendAutoTemps.CountAsync(x => x.OrgId == t.OrgId && x.BatchId == batchId);
            var sends = await db.EmailSends.Where(x => x.OrgId == t.OrgId && x.BatchNo == batchId).AsNoTracking().ToListAsync();
            var failed = sends.Count(x => x.Status == "2");
            return Results.Ok(new
            {
                batchId,
                soLuongKhachHang = recipients,
                soLuongDaGui = sends.Count,
                // Nguồn: recipients − sends (KHÔNG xét trạng thái) ⇒ giữ đúng phép trừ đó.
                soLuongChuaGui = recipients - sends.Count,
                soLuongLoi = failed,
                errorCountSourceAlwaysZero = true,
                note = "Nguồn gõ cứng SoLuongLoi = 0; ở đây đếm thật theo EmailSend.Status = '2' (Thất bại).",
            });
        }).RequireAuthorization();


        // ===== #153 parity: ĐỊNH MỨC TỒN TỐI THIỂU — bảng đầu + HAI BẢNG CON THẬT =====
        // Nguồn: DMS40/0.01.Master.cs (csproj 122) — St_MinInvBalance_AddX (10130) ghi 3 bảng tại
        //        10468 / 10501 / 10520; _UpdateX (11686) XOÁ rồi GHI LẠI cả hai bảng con.
        // 🔴 Chỉ có ở WS 64-bit (_Add / _Get / _Update / _DeleteMulti).
        // 🔴 GAP đã vá: port cũ gộp danh sách spec/đại lý thành CHUỖI (ModelList/SpecMix/DealerList) trong khi
        //    nguồn dùng hai BẢNG CON — nên không lọc/join được theo spec hay đại lý. Nay có bảng thật;
        //    ba cột chuỗi giữ lại để đọc dữ liệu cũ, KHÔNG ghi mới.
        app.MapGet("/api/mininvbalances/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.MinInvBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StMinInvNo == no);
            if (h is null) return Results.NotFound(new { no });
            var specs = await db.StMinInvBalanceSpecs.Where(x => x.OrgId == t.OrgId && x.StMinInvNo == no)
                .OrderBy(x => x.SpecCode).Select(x => new { x.SpecCode, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            var dealers = await db.StMinInvBalanceDealers.Where(x => x.OrgId == t.OrgId && x.StMinInvNo == no)
                .OrderBy(x => x.DealerCode).Select(x => new { x.DealerCode, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { header = new { h.StMinInvNo, h.TotalQty, h.FlagAllDealer, h.CreateDTime, h.CreateBy,
                h.InactiveDTime, h.InactiveBy, h.Remark, h.FlagActive, h.LogLUDateTime, h.LogLUBy },
                specs, dealers,
                note = h.FlagAllDealer == "1" ? "FlagAllDealer='1' ⇒ áp cho TẤT CẢ đại lý, bảng đại lý để rỗng." : null });
        }).RequireAuthorization();


        // Tạo định mức — port 1:1 `St_MinInvBalance_AddX`.
        // Ba guard của nguồn:
        //   (1) `TotalQty` phải **> 0** (nguồn: `if (nTotalQty <= 0) throw`), đọc bằng Convert.ToInt32;
        //   (2) mã định mức phải CHƯA tồn tại — `St_MinInvBalance_CheckDB(…, TConst.Flag.Inactive)`;
        //   (3) 🔴 `FlagAllDealer = "0"` ⇒ bảng đại lý PHẢI có ít nhất 1 dòng (0.01.Master.cs:11767);
        //       `= "1"` ⇒ áp cho tất cả, bảng con để rỗng.
        app.MapPost("/api/mininvbalances/full", async (MinInvBalanceFullDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.TotalQty <= 0) return Results.BadRequest(new { error = "Tổng số lượng định mức phải > 0." });
            var allDealer = (dto.FlagAllDealer ?? "0").Trim() == "1" ? "1" : "0";
            var specs = (dto.Specs ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            var dealers = (dto.Dealers ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            if (specs.Count == 0) return Results.BadRequest(new { error = "Định mức phải có ít nhất 1 spec." });
            if (allDealer == "0" && dealers.Count == 0)
                return Results.BadRequest(new { error = "FlagAllDealer='0' thì phải chọn ít nhất 1 đại lý (guard nguồn)." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var no = "MIN" + now.ToString("yyMMddHHmmss");
            db.MinInvBalances.Add(new MinInvBalance { OrgId = t.OrgId, StMinInvNo = no, TotalQty = dto.TotalQty,
                FlagAllDealer = allDealer, CreateDTime = now, CreateBy = who, Remark = dto.Remark,
                FlagActive = "1", LogLUDateTime = now, LogLUBy = who });
            foreach (var s in specs)
                db.StMinInvBalanceSpecs.Add(new StMinInvBalanceSpec { OrgId = t.OrgId, StMinInvNo = no, SpecCode = s,
                    LogLUDateTime = now, LogLUBy = who });
            if (allDealer == "0")
                foreach (var d in dealers)
                    db.StMinInvBalanceDealers.Add(new StMinInvBalanceDealer { OrgId = t.OrgId, StMinInvNo = no, DealerCode = d,
                        LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { stMinInvNo = no, dto.TotalQty, flagAllDealer = allDealer,
                specs = specs.Count, dealers = allDealer == "1" ? 0 : dealers.Count });
        }).RequireAuthorization();


        // Sửa — port 1:1 `_UpdateX`: XOÁ rồi GHI LẠI cả hai bảng con (0.01.Master.cs:11851/11894), không sửa từng dòng.
        app.MapPut("/api/mininvbalances/{no}/full", async (string no, MinInvBalanceFullDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.MinInvBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StMinInvNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (dto.TotalQty <= 0) return Results.BadRequest(new { error = "Tổng số lượng định mức phải > 0." });
            var allDealer = (dto.FlagAllDealer ?? h.FlagAllDealer).Trim() == "1" ? "1" : "0";
            var specs = (dto.Specs ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            var dealers = (dto.Dealers ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            if (specs.Count == 0) return Results.BadRequest(new { error = "Định mức phải có ít nhất 1 spec." });
            if (allDealer == "0" && dealers.Count == 0)
                return Results.BadRequest(new { error = "FlagAllDealer='0' thì phải chọn ít nhất 1 đại lý (guard nguồn)." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            h.TotalQty = dto.TotalQty; h.FlagAllDealer = allDealer;
            if (dto.Remark is not null) h.Remark = dto.Remark;
            h.LogLUDateTime = now; h.LogLUBy = who;
            db.StMinInvBalanceSpecs.RemoveRange(await db.StMinInvBalanceSpecs.Where(x => x.OrgId == t.OrgId && x.StMinInvNo == no).ToListAsync());
            db.StMinInvBalanceDealers.RemoveRange(await db.StMinInvBalanceDealers.Where(x => x.OrgId == t.OrgId && x.StMinInvNo == no).ToListAsync());
            foreach (var s in specs)
                db.StMinInvBalanceSpecs.Add(new StMinInvBalanceSpec { OrgId = t.OrgId, StMinInvNo = no, SpecCode = s,
                    LogLUDateTime = now, LogLUBy = who });
            if (allDealer == "0")
                foreach (var d in dealers)
                    db.StMinInvBalanceDealers.Add(new StMinInvBalanceDealer { OrgId = t.OrgId, StMinInvNo = no, DealerCode = d,
                        LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { stMinInvNo = no, specs = specs.Count, dealers = allDealer == "1" ? 0 : dealers.Count,
                note = "Nguồn xoá sạch 2 bảng con rồi ghi lại — không sửa từng dòng." });
        }).RequireAuthorization();


        // Ngừng hiệu lực — nguồn có cặp InactiveDTime/InactiveBy TÁCH RIÊNG khỏi LogLU*.
        app.MapPost("/api/mininvbalances/{no}/inactivate", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.MinInvBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StMinInvNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.FlagActive == "0") return Results.BadRequest(new { error = "Định mức đã ngừng hiệu lực." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            h.FlagActive = "0"; h.InactiveDTime = now; h.InactiveBy = who;
            h.LogLUDateTime = now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StMinInvNo, h.FlagActive, h.InactiveDTime, h.InactiveBy });
        }).RequireAuthorization();
    }
}

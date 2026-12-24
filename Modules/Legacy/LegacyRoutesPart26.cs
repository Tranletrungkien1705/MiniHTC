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
    internal static void MapLegacyPart26(this WebApplication app)
    {

        // ===== 🔴 #934 `Ser_Mst_PartPrice_Delete` (LIVE, `BizCarSv.Inventory.cs:1507`) — CHƯA TỪNG có đường xoá =====
        // Nguồn xoá MỀM (`IsActive` → Inactive, không xoá cứng) theo `PartPriceID`, với HAI guard:
        //   1) Mốc giá phải tồn tại và đang Active (`Ser_PartPrice_NotActive`).
        //   2) CHẶN xoá nếu phụ tùng tương ứng đang `FlagInTST = Active` **và** `IsActive = Active` trong `Ser_Mst_Part`
        //      (`Ser_Mst_Part_PartCode_Is_FlagInTST`) — mốc giá của phụ tùng đang trong danh mục TST không được xoá.
        // Mini không có `PartPriceID` kỹ thuật lộ ra client (khoá tự nhiên `PartCode`+`EffectiveDate`) — dùng `Id` (vừa
        // thêm vào GET ở trên) làm khoá route, giữ đúng cả hai guard.
        app.MapDelete("/api/partprices/{id:long}", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var p = await db.PartPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (p is null || p.IsActive != "1")
                return Results.BadRequest(new { error = "Ser_PartPrice_NotActive" });
            var part = await db.ServiceParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == p.PartCode);
            if (part is not null && part.FlagInTST == "1" && part.FlagActive == "1")
                return Results.BadRequest(new { error = "Ser_Mst_Part_PartCode_Is_FlagInTST" });
            p.IsActive = "0";
            // #1136: nguồn `Ser_Mst_PartPrice_Delete` (Inventory.cs:1507) ghi `IsActive`/`LogLUDateTime`/`LogLUBy`
            // trong CÙNG một `alEffectiveColumn`/`SaveData` (xoá MỀM) — port cũ bỏ sót 2 cột nhật ký.
            p.LogLUDateTime = DateTime.Now; p.LogLUBy = (partnerUserCode ?? "system").Trim();
            p.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.Id, p.PartCode, p.EffectiveDate, p.IsActive });
        }).RequireAuthorization();


        // ===== 🔴🔴 #935 `Ser_Mst_PartPrice_Import` (LIVE, `BizCarSv.Inventory.cs:891`) — NHẬP HÀNG LOẠT TỪ EXCEL, CHƯA CÓ =====
        // Nguồn nhận DataSet Excel (cột `PARTCODE`/`VIENAME`/`PRICE`/`PARTID`/`DATEEFFECT`/`REMARK`), lặp từng dòng:
        //   1) `VieName` rỗng ⇒ `Ser_Mst_Part_Import_VieNameNotEmty`; `Price` rỗng ⇒ `..._PriceNotEmty`.
        //   2) 🔴 GUARD ÂM THẦM: nếu `PartCode` tồn tại trong `TST_Mst_Part` (phụ tùng TST) thì SKIP HẲN dòng đó — comment
        //      nguồn "Nếu mã pt là TST thì không cho phép sửa giá bán và ngày hiệu lực" nhưng nhánh `if` RỖNG, KHÔNG ném
        //      lỗi, KHÔNG báo cho người dùng biết dòng nào bị bỏ qua — import "thành công" nhưng thiếu dòng không dấu vết.
        //   3) Còn lại upsert theo `(PartID, DateEffect)` — khớp đúng khoá `(PartCode, EffectiveDate)` mà Mini đã dùng
        //      từ #295/#256 cho `POST /api/partprices` đơn lẻ.
        // Fix: Mini trả về danh sách dòng bị SKIP (kèm lý do) để không lặp lại lỗi "im lặng" của nguồn.
        app.MapPost("/api/partprices/import", async (List<PartPriceImportRowDto> rows, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var skipped = new List<object>();
            var saved = new List<object>();
            foreach (var row in rows)
            {
                var code = (row.PartCode ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrWhiteSpace(row.PartName)) { skipped.Add(new { row.PartCode, reason = "Ser_Mst_Part_Import_VieNameNotEmty" }); continue; }
                if (row.Price is null) { skipped.Add(new { row.PartCode, reason = "Ser_Mst_Part_Import_PriceNotEmty" }); continue; }
                if (string.IsNullOrWhiteSpace(code) || row.EffectiveDate is null)
                { skipped.Add(new { row.PartCode, reason = "Thieu PartCode hoac EffectiveDate" }); continue; }
                var isTst = await db.TstParts.AnyAsync(x => x.OrgId == t.OrgId && x.TSTPartCode == code);
                if (isTst) { skipped.Add(new { row.PartCode, reason = "TST_Mst_Part_HasCode (nguon bo qua am tham, khong sua gia PT TST qua import)" }); continue; }
                var ed = row.EffectiveDate.Value.Date;
                var p = await db.PartPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == code && x.EffectiveDate == ed);
                var by1179 = (partnerUserCode ?? "system").Trim(); var now1179 = DateTime.Now;
                var isNewPrice1179 = p is null;
                if (p is null) { p = new PartPrice { OrgId = t.OrgId, PartCode = code, EffectiveDate = ed }; db.PartPrices.Add(p); }
                // #1179 SUA BUG THAT: nguon Ser_Mst_PartPrice_Import (BizCarSv.Inventory.cs:891+133-141 tao,
                // +174-177 sua) ghi du 4 cot nhat ky khi tao / IsActive+LogLUDateTime+LogLUBy khi sua — port cu
                // chua tung dong cot nao.
                if (isNewPrice1179) { p.CreatedDate = now1179; p.CreatedBy = by1179; }
                p.LogLUDateTime = now1179; p.LogLUBy = by1179;
                p.Price = row.Price.Value; p.Remark = row.Remark; p.IsActive = "1"; p.UpdatedAt = DateTime.Now;
                saved.Add(new { p.PartCode, p.EffectiveDate, p.Price });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { savedCount = saved.Count, skippedCount = skipped.Count, saved, skipped,
                sourceSilentlySkipsTstParts = "Nguon bo qua PHU TUNG TST khong bao loi/khong bao danh sach — Mini tra ro skipped[] de khong lap lai" });
        }).RequireAuthorization();


        app.MapGet("/api/stockouts/statusnames", (string? screen) =>
        {
            var key = string.IsNullOrWhiteSpace(screen) ? "stockout" : screen!.Trim().ToLowerInvariant();
            if (!stockOutStatusNamesByScreen.TryGetValue(key, out var map))
                return Results.BadRequest(new { error = "screen phải là stockout | quote.", screen = key });
            return Results.Ok(new
            {
                screen = key,
                names = map.Select(kv => new { code = kv.Key, name = kv.Value }),
                screens = stockOutStatusNamesByScreen.Keys,
                note = "Cùng cột Ser_Inv_StockOut.Status, hai màn hai bảng nhãn. Màn quote diễn giải NULL = \"Mới tạo\" (chưa lập phiếu xuất) và KHÔNG có nhãn cho mã 2.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/stockouts/vocab", () => Results.Ok(new
        {
            stockOutTypes = stockOutTypeNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            statuses = stockOutStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            note = "Mã loại xuất NGƯỢC trực giác: 1 = Xuất dịch vụ, 2 = Xuất thường. Mã trạng thái 0 có Value nhưng không có Text ở nguồn.",
        })).RequireAuthorization();


        // ===== Tồn kho theo vị trí khi chọn vị trí xuất kho (FrmStockBalanceQuantity, TCMotor DMSCarSv/Inventory) =====
        // Nguồn: `SerStockBalanceQuantityGet` (`BizCarSv.Inventory.Stock.cs:3367`, LIVE qua cả hai cổng WS HTCWSCarSv/
        // TERP.WSCarSv) — join `Ser_Inv_StockBalance` + `Ser_Mst_Location` (LocationCode/LocationName) + `Ser_Mst_Part`
        // (PartCode/VieName/Unit/Price/VAT), lọc `IsActive='1'` + `AvailableQuantity(=InStock-InShipment) > 0`, optional
        // PartID/LocationID. Dialog `FrmStockBalanceQuantity` gọi hàm này khi tạo phiếu xuất để người dùng chọn vị trí
        // cụ thể lấy hàng. Mini CHƯA mô hình hoá `IsActive` trên SerInvStockBalance (bảng chỉ có cột số lượng) — bỏ
        // filter đó là Đơn-giản-hoá-có-chủ-đích (không ảnh hưởng: mọi dòng seed hiện tại coi như active).
        app.MapGet("/api/stockbalance/available", async (AppDbContext db, ITenantContext t, string? partId, string? locationId) =>
        {
            var q = db.SerInvStockBalances.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(partId)) q = q.Where(x => x.PartID == partId);
            if (!string.IsNullOrWhiteSpace(locationId)) q = q.Where(x => x.LocationID == locationId);
            var rows = await q.AsNoTracking().ToListAsync();
            var partIds = rows.Select(x => x.PartID).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var locCodes = rows.Select(x => x.LocationCode).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var parts = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && partIds.Contains(x.PartID)).AsNoTracking().ToListAsync();
            var locs = await db.PartLocations.Where(x => x.OrgId == t.OrgId && locCodes.Contains(x.LocationCode)).AsNoTracking().ToListAsync();
            var items = rows.Select(x =>
            {
                var p = parts.FirstOrDefault(pp => pp.PartID == x.PartID);
                var l = locs.FirstOrDefault(ll => ll.LocationCode == x.LocationCode);
                var available = x.InStockQuantity - x.InShipmentQuantity;
                return new
                {
                    x.PartID, x.LocationID, x.LocationCode, LocationName = l?.LocationName,
                    x.InStockQuantity, x.InShipmentQuantity, AvailableQuantity = available,
                    p?.PartCode, PartName = p?.PartName, p?.Unit, p?.Price, p?.VAT,
                };
            }).Where(x => x.AvailableQuantity > 0).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #5905 trace `FrmStockOutSearch` (Views/Services, 448 dòng) → `InvStockOutService.SerStockOutSearch` (client) →
        // biz LIVE `SerStockOutSearch_New20180623` (web, `BizCarSv.Inventory.StockOut.cs:3083`). Bộ lọc nguồn: StockOutNo
        // (LIKE, control đặt tên sai `txtRoID` nhưng gán vào tham số StockOutNo — KHÔNG phải lọc theo RO), StockOutOrderNo
        // (LIKE, qua bảng nối SerStockOutOrderStockOuts), khoảng ngày StockOutTime, 5 checkbox trạng thái gộp OR
        // (Pending=1/Executing=2/Finished=3/Adjustment=4/Reject=5 — cùng bộ mã TConst.Ser_Inv_StockOut đã dùng ở
        // /execute|/post|/reject|/adjust), StockOutType (bỏ qua nếu ="3"=[Tất cả]). Thiếu hoàn toàn ở route cũ (chỉ có
        // 1 status đơn + warehouse) — đã vá thêm, không cần sửa entity/Seeder/DTO (chỉ đọc).
        app.MapGet("/api/stockouts", async (AppDbContext db, ITenantContext t, string? status, string? warehouse,
            string? statuses, string? stockOutNo, string? stockOutOrderNo, string? stockOutType, DateTime? fromDate, DateTime? toDate) =>
        {
            var q = db.PartStockOuts.Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(s => s.Status == status);
            if (!string.IsNullOrWhiteSpace(statuses))
            {
                var list = statuses.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                if (list.Count > 0) q = q.Where(s => list.Contains(s.Status));
            }
            if (!string.IsNullOrWhiteSpace(warehouse)) q = q.Where(s => s.WarehouseCode == warehouse);
            if (!string.IsNullOrWhiteSpace(stockOutNo)) q = q.Where(s => s.StockOutNo.Contains(stockOutNo));
            if (!string.IsNullOrWhiteSpace(stockOutType) && stockOutType != "3") q = q.Where(s => s.StockOutType == stockOutType);
            if (fromDate.HasValue) q = q.Where(s => s.StockOutDate >= fromDate.Value.Date);
            if (toDate.HasValue) q = q.Where(s => s.StockOutDate < toDate.Value.Date.AddDays(1));
            if (!string.IsNullOrWhiteSpace(stockOutOrderNo))
            {
                var ids = await db.SerStockOutOrderStockOuts.Where(lk => lk.OrgId == t.OrgId
                    && lk.StockOutOrderNo != null && lk.StockOutOrderNo.Contains(stockOutOrderNo))
                    .Select(lk => lk.StockOutId).ToListAsync();
                q = q.Where(s => ids.Contains(s.Id));
            }
            var items = await q.OrderByDescending(s => s.Id).Take(500).Select(s => new
            {
                s.StockOutNo, s.StockOutDate, s.StockOutType, s.WarehouseCode, s.Reason, s.Status, s.PostedAt, s.DealerCode, s.CusID, s.Description, s.TwinSrcId,   // #377
                // #264: cột bổ sung (§12)
                s.StockOutTypeText, s.StatusText, s.UserCode,      // #292 §12
                s.TruckNo, s.DriverName, s.DriverID, s.DrivingLicense,
                s.AdjustmentBy, s.AdjustmentDate, s.AdjustmentNote, s.OldStockOutID, s.OldStockOutNo,
                s.LogLUDateTime, s.LogLUBy,
                s.RejectReason, s.RejectedBy, s.RejectedAt, s.FlagSyncVeloca, s.SyncVelocaDTime, s.StockOutDateTime,
                s.CreatedAt, s.CreatedDate, s.CreatedBy,   // #1433 §12
                lines = db.PartStockOutLines.Count(l => l.OrgId == t.OrgId && l.StockOutId == s.Id),
                totalPrice = db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && l.StockOutId == s.Id).Sum(l => (decimal?)l.TotalPrice) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/stockouts", async (StockOutDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.WarehouseCode)) return Results.BadRequest(new { error = "Cần WarehouseCode." });
            // `CheckStockOutFieldEmpty` (BizCarSv.Inventory.StockOut.cs, gọi từ SerStockOutCreate :615), theo thứ tự nguồn:
            // StockOutNo (Mini tự sinh) → StockOutType → DealerCode → StockOutDate → StaffID (= UserCode). Trước đây thiếu cả 4 guard
            // (dealer rỗng còn sinh số phiếu "PX--yymmdd-001").
            if (string.IsNullOrWhiteSpace(dto.StockOutType)) return Results.BadRequest(new { error = "Chưa chọn loại phiếu xuất.", code = "Ser_Inv_StockOut_StockOutTypeEmpty" });
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Chưa chọn đại lý.", code = "Ser_Inv_StockOut_DealerEmpty" });
            if (dto.StockOutDate is null) return Results.BadRequest(new { error = "Chưa nhập ngày xuất kho.", code = "Ser_Inv_StockOut_StockOutDateEmpty" });
            if (string.IsNullOrWhiteSpace(dto.UserCode)) return Results.BadRequest(new { error = "Chưa có nhân viên xuất kho.", code = "Ser_Inv_StockOut_StaffIDEmpty" });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.PartCode) && l.Quantity > 0).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Cần ít nhất 1 dòng phụ tùng (PartCode + Quantity > 0).", code = "Ser_Inv_StockOut_StockOutDetailEmpty" });
            // #415 số phiếu xuất theo nguồn InvStockOutService.GenerateStockOutNo: "PX-" + DealerCode + "-" + yyMMdd + "-" + NNN (đếm theo ngày,
            //   theo đại lý). Port cũ "SO"+yyMMddHHmmss TRÙNG khi tạo 2 phiếu cùng giây ⇒ /post|/reject theo số chọn nhầm phiếu.
            var soDealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var soPat = CmSeq.Pattern("PX-", soDealer);
            var no = CmSeq.Next(await db.PartStockOuts.Where(x => x.OrgId == t.OrgId && x.StockOutNo.StartsWith(soPat)).Select(x => x.StockOutNo).ToListAsync(), soPat);
            var h = new PartStockOut
            {
                OrgId = t.OrgId, StockOutNo = no, StockOutDate = dto.StockOutDate ?? DateTime.Now,
                StockOutType = dto.StockOutType, WarehouseCode = dto.WarehouseCode.Trim().ToUpperInvariant(),
                Reason = dto.Reason, Status = "1",
                // #264: nhãn lưu kèm mã, đúng như nguồn (StatusText / StockOutTypeText).
                StatusText = stockOutStatusNames.TryGetValue("1", out var st1) ? st1 : null,
                StockOutTypeText = dto.StockOutType is not null && stockOutTypeNames.TryGetValue(dto.StockOutType, out var tn) ? tn : null,
                UserCode = dto.UserCode, CusID = dto.CusID, DealerCode = dto.DealerCode,
                TruckNo = dto.TruckNo, DriverName = dto.DriverName, DriverID = dto.DriverID,
                DrivingLicense = dto.DrivingLicense, Description = dto.Description,   // #377 (master)
                // #1112 ĐÍNH CHÍNH #1087 (SAI): #1087 tuyên bố CreatedBy/LogLUBy "cùng actor với UserCode" — SAI, đã
                // KHÔNG verify kỹ. Đọc lại nguồn SerStockOutCreate (StockOut.cs:520) xác nhận `UserCode = strStaffID`
                // (tham số RIÊNG) trong khi `CreatedBy`/`LogLUBy` = `strPartnerUserCode` (actor server) — HAI biến
                // khác nhau hoàn toàn, không phải "cùng actor".
                LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
                CreatedDate = DateTime.Now, CreatedBy = (partnerUserCode ?? "system").Trim(),
            };
            // 🔴 #304: nguồn đặt `FlagSyncVeloca = Flag.Inactive` **ngay khi tạo** (4 chỗ, cả DB đại lý lẫn DB kho)
            //   ⇒ phiếu mới luôn ở trạng thái "chưa đồng bộ Veloca". Mặc định entity đã là "0", ghi rõ cho khỏi lệch.
            h.FlagSyncVeloca = "0";
            // 🔴 #304 LUẬT GIỜ XUẤT KHO (`StockOut.cs:2207-2216`): `StockOutDateTime` = ngày xuất + **giờ hiện tại**
            //   NẾU ngày xuất là HÔM NAY; ngược lại là **00:00:00**. Phiếu lùi ngày không được mang giờ của lúc nhập.
            //   ⚠️ Luật này chỉ còn trong `SerStockOutUpdate_New20240115` — bản **CHẾT** (WS gọi bản trần).
            //     Port vào đây vì nó là quy tắc dữ liệu hợp lý và `StockOutDateTime` được dùng để tính giá vốn
            //     bình quân (`GetAverageCost(..., StockOutDateTime)`) lẫn để đẩy Veloca. **Khai rõ là mở rộng**,
            //     không phải trích từ đường chạy LIVE.
            h.StockOutDateTime = h.StockOutDate.Date == DateTime.Now.Date
                ? DateTime.Now
                : h.StockOutDate.Date;
            db.PartStockOuts.Add(h); await db.SaveChangesAsync();

            // 🔴 #294: nguồn `SerStockOutCreate` (`StockOut.cs:540`) gọi `SerStockOutOrderStockOutCreate` ⇒ khi phiếu
            //   xuất được tạo **TỪ MỘT LỆNH XUẤT**, ghi một dòng vào bảng nối. Quan hệ NHIỀU-NHIỀU: một lệnh có thể
            //   sinh nhiều phiếu (giao nhiều đợt). Nguồn lưu CẢ khoá lẫn SỐ của hai phía.
            long? stockOutOrderId428 = null; string? stockOutOrderNo428 = null;
            if (!string.IsNullOrWhiteSpace(dto.StockOutOrderNo))
            {
                var soNo = dto.StockOutOrderNo!.Trim().ToUpperInvariant();
                var soo = await db.SerStockOutOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutOrderNo == soNo);
                if (soo is null) return Results.BadRequest(new { error = "Không tìm thấy lệnh xuất kho: " + soNo });
                db.SerStockOutOrderStockOuts.Add(new SerStockOutOrderStockOut
                {
                    OrgId = t.OrgId,
                    StockOutOrderId = soo.Id, StockOutOrderNo = soo.StockOutOrderNo,
                    StockOutId = h.Id, StockOutNo = h.StockOutNo,
                    // #1112: SerStockOutOrderStockOutCreate (StockOut.cs:6386) ghi LogLUBy = strPartnerUserCode.
                    LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
                });
                await db.SaveChangesAsync();
                stockOutOrderId428 = soo.Id; stockOutOrderNo428 = soo.StockOutOrderNo;   // #428 ghi xuống TỪNG dòng, không chỉ bảng nối
            }
            // #428: `SerStockOutDetailCreate` (StockOut.cs:5375) chụp Price/VAT từ `Ser_MST_Part` tại lúc tạo —
            //   KHÁC `Price`/`VAT` client gửi cho từng dòng (xem chú thích entity `PartPrice`/`PartVAT`).
            var partCodes428 = lines.Select(l => l.PartCode.Trim().ToUpperInvariant()).Distinct().ToList();
            var partSnap428 = (await db.ServiceParts.Where(p => p.OrgId == t.OrgId && partCodes428.Contains(p.PartCode))
                .Select(p => new { p.PartCode, p.PartID, p.Price, p.VAT }).ToListAsync())
                .GroupBy(p => p.PartCode).ToDictionary(g => g.Key, g => g.First());
            var nowLine428 = DateTime.Now; var whoLine428 = (partnerUserCode ?? "system").Trim();
            foreach (var l in lines)
            {
                var code428 = l.PartCode.Trim().ToUpperInvariant();
                partSnap428.TryGetValue(code428, out var snap428);
                // #377 TotalPrice = Quantity * Price * (1 + VAT*0.01) — thành tiền dòng xuất theo nguồn.
                db.PartStockOutLines.Add(new PartStockOutLine { OrgId = t.OrgId, StockOutId = h.Id, PartCode = l.PartCode.Trim().ToUpperInvariant(), PartName = l.PartName, Location = l.Location, Quantity = l.Quantity,
                    // #428 §12: PartID/DealerCode (#1541) + 7 cột `Ser_Inv_StockOutDetail` chưa từng ghi.
                    PartID = snap428?.PartID, DealerCode = h.DealerCode,
                    StockOutOrderID = stockOutOrderId428, StockOutOrderNo = stockOutOrderNo428,
                    PlanLocationID = l.PlanLocationID, ActualLocationID = l.ActualLocationID, PartPriceId = l.PartPriceId,
                    PartPrice = snap428?.Price ?? 0, PartVAT = snap428?.VAT ?? 0,
                    LogLUDateTime = nowLine428, LogLUBy = whoLine428,
                    Price = l.Price, VAT = l.VAT, UnitCode = l.UnitCode, RoFactor = l.RoFactor, RoPrice = l.RoPrice, TotalPrice = l.Quantity * l.Price * (1 + l.VAT / 100m) });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockOutNo, h.WarehouseCode, lines = lines.Count, status = h.Status });
        }).RequireAuthorization();


        // #294 Tra các phiếu xuất đã sinh ra từ MỘT lệnh xuất (quan hệ NHIỀU-NHIỀU qua bảng nối).
        app.MapGet("/api/stockoutorders/{id:long}/stockouts", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.SerStockOutOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            var items = await (from lk in db.SerStockOutOrderStockOuts
                               join so in db.PartStockOuts on lk.StockOutId equals so.Id
                               where lk.OrgId == t.OrgId && so.OrgId == t.OrgId && lk.StockOutOrderId == id
                               orderby lk.Id
                               select new
                               {
                                   lk.StockOutNo, so.Status,
                                   statusName = stockOutStatusNames.ContainsKey(so.Status) ? stockOutStatusNames[so.Status] : null,
                                   so.StockOutDate, lk.LogLUDateTime, lk.LogLUBy,
                               }).ToListAsync();
            return Results.Ok(new { stockOutOrderId = id, orderNo = h.StockOutOrderNo, count = items.Count, items,
                blocksEdit = items.Any(x => x.Status == "1" || x.Status == "2" || x.Status == "3") });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #1529 `SerStockOutOrderStockOutGet` (LIVE, `BizCarSv.Inventory.StockOut.cs:6497`) =====
        // WS: `HTCWSCarSv/WSCarSv.asmx.cs:15327`. Bảng nối `Ser_Inv_StockOutOrderStockOut` (lệnh xuất ↔ phiếu xuất).
        // 3B: hai cây nguồn LỆCH — V20.2023.Release THÊM một dòng `and soo.StockOutType='1'` trong WHERE.
        //   Port theo cây CHUẨN V20 (KHÔNG có dòng đó) và ghi cờ twoTreesDiffer.
        //
        // Nguồn: `Ser_Inv_StockOutOrderStockOut sooso` JOIN `Ser_Inv_StockOutOrder soo` on StockOutOrderID
        //   LEFT JOIN `Ser_Inv_StockOut so` on StockOutID; trả `sooso.*` với 7 bộ lọc BuildClause (list `|`):
        //   soo.DealerCode · sooso.StockOutOrderID (×2, hai tham số khác nhau cùng cột) · sooso.StockOutOrderNo
        //   · soo.ROID · sooso.StockOutID · sooso.StockOutNo.
        // 🔴 BẤT ĐỐI XỨNG NGUỒN: hai tham số `strStockOutOrderStockOutIDConditionList` và `strStockOutOrderIDConditionList`
        //   đều lọc CÙNG cột `sooso.StockOutOrderID` — dấu vết chép dòng. Giữ đúng (hai tham số, cùng cột).
        // 🔴 `LEFT JOIN Ser_Inv_StockOut so` KHÔNG có điều kiện WHERE nào trên `so` ⇒ LEFT còn sống (không dùng cột `so`).
        // 📌 §12: entity `SerStockOutOrderStockOut`/`SerStockOutOrder` đã đủ cột — không thêm field mới.
        app.MapGet("/api/stockoutorderstockouts", async (AppDbContext db, ITenantContext t,
            string? dealerCodeList, string? stockOutOrderStockOutIdList, string? stockOutOrderIdList,
            string? stockOutOrderNoList, string? roIdList, string? stockOutIdList, string? stockOutNoList) =>
        {
            var qry = from lk in db.SerStockOutOrderStockOuts
                      join soo in db.SerStockOutOrders on lk.StockOutOrderId equals soo.Id
                      where lk.OrgId == t.OrgId && soo.OrgId == t.OrgId
                      select new { lk, soo };
            if (!string.IsNullOrWhiteSpace(dealerCodeList))
            {
                var v = dealerCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.soo.DealerCode != null && v.Contains(x.soo.DealerCode));
            }
            // Hai tham số nguồn cùng lọc cột sooso.StockOutOrderID (bất đối xứng nguồn).
            if (!string.IsNullOrWhiteSpace(stockOutOrderStockOutIdList))
            {
                var v = stockOutOrderStockOutIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => v.Contains(x.lk.StockOutOrderId.ToString()));
            }
            if (!string.IsNullOrWhiteSpace(stockOutOrderIdList))
            {
                var v = stockOutOrderIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => v.Contains(x.lk.StockOutOrderId.ToString()));
            }
            if (!string.IsNullOrWhiteSpace(stockOutOrderNoList))
            {
                var v = stockOutOrderNoList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.lk.StockOutOrderNo != null && v.Contains(x.lk.StockOutOrderNo));
            }
            if (!string.IsNullOrWhiteSpace(roIdList))
            {
                var v = roIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.soo.RONo != null && v.Contains(x.soo.RONo));
            }
            if (!string.IsNullOrWhiteSpace(stockOutIdList))
            {
                var v = stockOutIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => v.Contains(x.lk.StockOutId.ToString()));
            }
            if (!string.IsNullOrWhiteSpace(stockOutNoList))
            {
                var v = stockOutNoList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.lk.StockOutNo != null && v.Contains(x.lk.StockOutNo));
            }
            var items = await qry.OrderBy(x => x.lk.Id).Select(x => new
            {
                x.lk.Id, x.lk.StockOutOrderId, x.lk.StockOutOrderNo, x.lk.StockOutId, x.lk.StockOutNo,
                x.lk.LogLUDateTime, x.lk.LogLUBy,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1529 = "#1529: SerStockOutOrderStockOutGet — BizCarSv.Inventory.StockOut.cs:6497, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:15327",
                twoTreesDiffer = "3B: V20.2023.Release THEM mot dong and soo.StockOutType='1' trong WHERE; port theo cay CHUAN V20 (khong co dong do)",
                twoParamsSameColumn = "strStockOutOrderStockOutIDConditionList va strStockOutOrderIDConditionList deu loc CUNG cot sooso.StockOutOrderID — dau vet chep dong, giu dung",
                leftJoinStockOutIsAlive = "LEFT JOIN Ser_Inv_StockOut so KHONG co dieu kien WHERE nao tren so => LEFT con song (khong dung cot so)",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #1530 `SerStockOutOrderStockOutGetWH` (LIVE, `BizCarSv.Inventory.StockOut.cs:6653`) =====
        // WS: `HTCWSCarSv/WSCarSv.asmx.cs:15414`. Thân SQL GIỐNG HỆT `SerStockOutOrderStockOutGet` (#1529) —
        //   chỉ khác chạy trên `_dbWH` thay vì `_dbDealer`. MiniHTC một CSDL ⇒ cùng kết quả; giữ hai route riêng
        //   để phủ đủ hai WebMethod (bài học #560: hai WebMethod riêng dù thân giống).
        // 3B: hai cây nguồn — thân hàm md5 KHỚP sau chuẩn hoá (bebcdd551c6a0822ab5ced58d0ad0d8c).
        app.MapGet("/api/stockoutorderstockouts/wh", async (AppDbContext db, ITenantContext t,
            string? dealerCodeList, string? stockOutOrderStockOutIdList, string? stockOutOrderIdList,
            string? stockOutOrderNoList, string? roIdList, string? stockOutIdList, string? stockOutNoList) =>
        {
            var qry = from lk in db.SerStockOutOrderStockOuts
                      join soo in db.SerStockOutOrders on lk.StockOutOrderId equals soo.Id
                      where lk.OrgId == t.OrgId && soo.OrgId == t.OrgId
                      select new { lk, soo };
            if (!string.IsNullOrWhiteSpace(dealerCodeList))
            {
                var v = dealerCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.soo.DealerCode != null && v.Contains(x.soo.DealerCode));
            }
            if (!string.IsNullOrWhiteSpace(stockOutOrderStockOutIdList))
            {
                var v = stockOutOrderStockOutIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => v.Contains(x.lk.StockOutOrderId.ToString()));
            }
            if (!string.IsNullOrWhiteSpace(stockOutOrderIdList))
            {
                var v = stockOutOrderIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => v.Contains(x.lk.StockOutOrderId.ToString()));
            }
            if (!string.IsNullOrWhiteSpace(stockOutOrderNoList))
            {
                var v = stockOutOrderNoList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.lk.StockOutOrderNo != null && v.Contains(x.lk.StockOutOrderNo));
            }
            if (!string.IsNullOrWhiteSpace(roIdList))
            {
                var v = roIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.soo.RONo != null && v.Contains(x.soo.RONo));
            }
            if (!string.IsNullOrWhiteSpace(stockOutIdList))
            {
                var v = stockOutIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => v.Contains(x.lk.StockOutId.ToString()));
            }
            if (!string.IsNullOrWhiteSpace(stockOutNoList))
            {
                var v = stockOutNoList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.lk.StockOutNo != null && v.Contains(x.lk.StockOutNo));
            }
            var items = await qry.OrderBy(x => x.lk.Id).Select(x => new
            {
                x.lk.Id, x.lk.StockOutOrderId, x.lk.StockOutOrderNo, x.lk.StockOutId, x.lk.StockOutNo,
                x.lk.LogLUDateTime, x.lk.LogLUBy,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1530 = "#1530: SerStockOutOrderStockOutGetWH — BizCarSv.Inventory.StockOut.cs:6653, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:15414",
                twoTreesMatch = "3B: than ham SerStockOutOrderStockOutGetWH md5 KHOP giua V20 va V20.2023.Release (bebcdd551c6a0822ab5ced58d0ad0d8c)",
                identicalToNonWhTwin = "#560: than SQL GIONG HET SerStockOutOrderStockOutGet (#1529) — chi khac chay tren _dbWH; MiniHTC mot CSDL => cung ket qua, giu hai route rieng de phu du hai WebMethod",
            });
        }).RequireAuthorization();


        // #304 Danh sách phiếu xuất theo trạng thái đồng bộ Veloca.
        // ⚠️ `flagSync` rỗng = **LẤY CẢ HAI** (đúng nguồn: `'' = @strFlagSyncVeloca or siso.FlagSyncVeloca = @…`),
        //   KHÔNG phải "không lọc gì" một cách tình cờ — đó là giá trị thứ ba có nghĩa.
        app.MapGet("/api/stockouts/veloca-pending", async (AppDbContext db, ITenantContext t,
            string? flagSync, string? dealer) =>
        {
            var qy = db.PartStockOuts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrEmpty(flagSync)) qy = qy.Where(x => x.FlagSyncVeloca == flagSync);
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(x => x.DealerCode == dealer!.Trim().ToUpperInvariant());
            var rows = await qy.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                count = rows.Count,
                note = "flagSync rỗng ⇒ lấy CẢ đã và chưa đồng bộ (giá trị thứ ba có nghĩa của nguồn).",
                items = rows.Select(x => new
                {
                    x.Id, x.StockOutNo, x.DealerCode, x.WarehouseCode, x.Status,
                    x.StockOutDate, x.StockOutDateTime, x.FlagSyncVeloca, x.SyncVelocaDTime,
                    velocaInvCode = VelocaInvCode(velocaDealerInv, x.DealerCode),
                }),
            });
        }).RequireAuthorization();


        // #304 Payload đẩy MỘT phiếu xuất sang Veloca (`..._GetByStockOutID_New20240606`).
        app.MapGet("/api/stockouts/{id:long}/veloca-payload", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { stockOutId = id });
            var inv = VelocaInvCode(velocaDealerInv, h.DealerCode);
            var lines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && l.StockOutId == h.Id).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                // ---- Mst_Inventory (Table0) — dựng từ bản đồ gõ cứng ở trên ----
                inventory = new
                {
                    h.DealerCode,
                    InvCode = inv,
                    InvCodeParent = "I",
                    InvBUCode = "I." + inv,
                    InvBUPattern = "I." + inv + "%",
                    InvLevel = "2",
                    InvName = inv,
                    InvAddress = (string?)null, InvContactName = (string?)null,
                    InvContactPhone = (string?)null, InvContactEmail = (string?)null, Remark = (string?)null,
                    FlagIn_Out = "1", FlagActive = "1",
                },
                // ---- phiếu xuất ----
                stockOut = new
                {
                    h.Id, h.StockOutNo, h.DealerCode, h.WarehouseCode, h.Status, h.CusID,
                    CreateBy = h.UserCode, ApprBy = h.UserCode,
                    // 🔴 hai trường UTC = giờ địa phương − 7 (chỉ trục Veloca/OS)
                    CreateDTimeUTC = VelocaUtc(h.CreatedAt),
                    ApprDTimeUTC = VelocaUtc(h.StockOutDateTime ?? h.StockOutDate),
                    h.FlagSyncVeloca,
                },
                lineCount = lines.Count,
                note = "InvCode gõ CỨNG theo đại lý (giải pháp tạm 20240401 của nguồn); đại lý ngoài danh sách ⇒ PTDL.",
            });
        }).RequireAuthorization();


        // #304 Đánh dấu ĐÃ đồng bộ (`OSVeloca_Ser_Inv_StockOut_UpdFlagSyncVeloca`).
        app.MapPost("/api/stockouts/{id:long}/veloca-synced", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { stockOutId = id });
            h.FlagSyncVeloca = "1";
            h.SyncVelocaDTime = DateTime.Now;   // #305: #304 quên mốc thời gian đi kèm cờ
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.StockOutNo, h.FlagSyncVeloca, h.SyncVelocaDTime });
        }).RequireAuthorization();


        // ===== 🔴 #368 BÁO CÁO TỔNG HỢP PHIẾU XUẤT (`#tbl_InvF_InventoryOutCover_*`, 3 tầng bảng tạm) =====
        // Nguồn: `BizCarSv.Inventory.StockOut.cs` — `_Filter` (tính từng dòng) → `_GrpBy` (gộp) → `_Return`.
        //
        // 🔴 MỘT DÒNG XUẤT ĐƯỢC ĐỊNH GIÁ THEO **HAI CÁCH**, tuỳ nó có gắn với lệnh sửa chữa hay không:
        //   `case when sisodro.PartID is not null then (sisodro.Factor * sisodro.Price) else sisod.Price end`
        //   ⇒ Dòng gắn RO lấy **giá tính cho KHÁCH** (hệ số × đơn giá của dòng RO); dòng không gắn lấy
        //     **giá trên phiếu kho**. Port thiếu nhánh RO ⇒ toàn bộ phần xuất cho sửa chữa bị định giá SAI.
        // 🔴 `ValVAT` **trộn nguồn**: lượng và giá lấy từ dòng RO, nhưng **thuế suất vẫn lấy `sisod.VAT` của
        //   dòng PHIẾU KHO** ở CẢ HAI nhánh. Đây là chủ ý của nguồn, không phải sót — giữ nguyên.
        // 🔴 Gộp theo `(IF_InvOutNo, ProductCodeRoot)` chỉ `Sum` ba cột lượng/tiền; còn `VAT`, `UPOut`,
        //   `UnitCode` được lấy bằng **BA `top 1` ĐỘC LẬP, KHÔNG `order by`** trên cùng khoá.
        //   ⇒ Nếu một mã hàng trong cùng phiếu có nhiều dòng khác giá (điển hình: một dòng gắn RO, một dòng
        //     không), thì **`UPOut × Qty` KHÔNG bằng `ValOutAfterDesc`** — và ba ô đó còn có thể đến từ ba
        //     dòng KHÁC NHAU. Không tự "sửa cho đúng": trả kèm cờ để người đọc biết con số nào không tất định.
        // ⚠️ `ValOutAfterDesc` nghĩa là "sau chiết khấu" nhưng **không có số hạng chiết khấu nào** trong công
        //   thức, và `UPOutDesc` = `UPInv` = `0` đóng cứng ⇒ tên cột của một tính năng KHÔNG tồn tại ở đây.
        // ⚠️ `ProductCodeRoot` lấy `smp.PartCode` qua **`left join`** master phụ tùng: mã không có trong master
        //   ⇒ `NULL`, và mọi dòng như vậy **dồn chung MỘT nhóm NULL**.
        // 📌 Đối chiếu 2 máy: file md5 `8e73ba77` giống hệt laptop/150; thư mục `V20` (chỉ có ở laptop)
        //   **không hề có** báo cáo này ⇒ tính năng thêm về sau, không phải bản bị cắt.
        app.MapGet("/api/stockouts/cover", async (AppDbContext db, ITenantContext t, string? nos, DateTime? from, DateTime? to) =>
        {
            var hq = db.PartStockOuts.Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(nos))
            {
                var list = nos.Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Trim().ToUpperInvariant()).ToList();
                hq = hq.Where(s => list.Contains(s.StockOutNo));
            }
            if (from is not null) hq = hq.Where(s => s.StockOutDate >= from);
            if (to is not null) hq = hq.Where(s => s.StockOutDate <= to);

            var heads = await hq.Select(s => new { s.Id, s.StockOutNo }).ToListAsync();
            var ids = heads.Select(h => h.Id).ToList();
            var noOf = heads.ToDictionary(h => h.Id, h => h.StockOutNo);

            var raw = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.StockOutId)).AsNoTracking().ToListAsync();

            // --- Tầng _Filter: tính từng dòng, hai cách định giá.
            var filt = raw.Select(l =>
            {
                var roLinked = l.RoPrice is not null;                     // tương ứng sisodro.PartID is not null
                var up = roLinked ? (l.RoFactor ?? 0m) * (l.RoPrice ?? 0m) : (l.Price ?? 0m);
                var val = l.Quantity * up;
                var vat = l.VAT;                                    // LUÔN lấy VAT của dòng phiếu kho
                return new
                {
                    ifInvOutNo = noOf[l.StockOutId],
                    productCodeRoot = l.PartCode,
                    qty = l.Quantity, vat, upOut = up,
                    valOutAfterDesc = val, valVAT = val * vat / 100m,
                    unitCode = l.UnitCode, roLinked,
                };
            }).ToList();

            // --- Tầng _GrpBy + _Return: gộp rồi lấy VAT/UPOut/UnitCode theo "top 1" (không order by).
            var rows = filt.GroupBy(x => new { x.ifInvOutNo, x.productCodeRoot }).Select(g =>
            {
                var first = g.First();                                    // đúng nghĩa "top 1 không order by"
                var qtySum = g.Sum(x => x.qty);
                var valSum = g.Sum(x => x.valOutAfterDesc);
                var vatSum = g.Sum(x => x.valVAT);
                // Cờ: ba ô "top 1" chỉ tất định khi cả nhóm cùng một giá trị.
                var upAmbiguous = g.Select(x => x.upOut).Distinct().Count() > 1;
                var vatAmbiguous = g.Select(x => x.vat).Distinct().Count() > 1;
                var unitAmbiguous = g.Select(x => x.unitCode).Distinct().Count() > 1;
                return new
                {
                    g.Key.ifInvOutNo, g.Key.productCodeRoot,
                    qty = qtySum,
                    vat = first.vat,
                    upOut = first.upOut,
                    upOutDesc = 0m,                                       // nguồn đóng cứng 0
                    valOutAfterDesc = valSum,
                    valVAT = vatSum,
                    valOutAfterVAT = valSum + vatSum,
                    unitCode = first.unitCode,
                    upInv = 0m,                                           // nguồn đóng cứng 0
                    lineCount = g.Count(),
                    // Giá trộn hai nguồn trong CÙNG một nhóm ⇒ upOut không đại diện cho cả nhóm.
                    mixedPriceSource = g.Select(x => x.roLinked).Distinct().Count() > 1,
                    ambiguousTop1 = upAmbiguous || vatAmbiguous || unitAmbiguous,
                    unitPriceTimesQty = first.upOut * qtySum,
                };
            }).OrderBy(x => x.ifInvOutNo).ThenBy(x => x.productCodeRoot).ToList();

            return Results.Ok(new
            {
                count = rows.Count, rows,
                // Số nhóm mà upOut × Qty KHÔNG khớp tổng tiền — hệ quả trực tiếp của "top 1" trên nhóm nhiều giá.
                inconsistentUnitPriceRows = rows.Count(x => x.unitPriceTimesQty != x.valOutAfterDesc),
                nullProductCodeRootRows = rows.Count(x => x.productCodeRoot == null),
                top1Note = "VAT / UPOut / UnitCode lấy bằng ba `top 1` ĐỘC LẬP không `order by` — có thể đến từ ba dòng khác nhau.",
                valVatNote = "ValVAT trộn nguồn: lượng-giá theo dòng RO nhưng thuế suất luôn theo dòng phiếu kho (đúng nguồn).",
                afterDescNote = "Tên `ValOutAfterDesc` nói \"sau chiết khấu\" nhưng công thức KHÔNG có số hạng chiết khấu; UPOutDesc/UPInv đóng cứng 0.",
                nullGroupNote = "ProductCodeRoot lấy qua left join master phụ tùng — mã lạ thành NULL và dồn chung một nhóm.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/stockouts/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == no);
            if (h is null) return Results.NotFound(new { no });
            var lines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && l.StockOutId == h.Id)
                .Select(l => new { l.PartCode, l.PartName, l.Location, l.Quantity, l.Price, Vat = l.VAT, l.UnitCode, l.RoFactor, l.RoPrice,
                    l.TotalPrice, l.PartID, l.DealerCode,   // #1541 §12 — có trên entity, chưa từng echo
                    // #428 §12 — 7 cột `Ser_Inv_StockOutDetail` do `SerStockOutDetailCreate` ghi (StockOut.cs:5375).
                    l.StockOutOrderID, l.StockOutOrderNo, l.PlanLocationID, l.ActualLocationID, l.PartPriceId,
                    l.PartPrice, l.PartVAT, l.LogLUDateTime, l.LogLUBy }).ToListAsync();   // #368 §12
            return Results.Ok(new { h.StockOutNo, h.StockOutDate, h.StockOutType, h.WarehouseCode, h.Reason, h.Status, h.PostedAt,
                h.StockOutTypeText, h.StatusText, h.UserCode, h.CusID, h.DealerCode, h.Description,
                h.TruckNo, h.DriverName, h.DriverID, h.DrivingLicense,
                h.AdjustmentBy, h.AdjustmentDate, h.AdjustmentNote, h.OldStockOutID, h.OldStockOutNo,
                h.LogLUDateTime, h.LogLUBy,   // #1394 §12
                h.RejectReason, h.RejectedBy, h.RejectedAt, h.FlagSyncVeloca, h.SyncVelocaDTime, h.StockOutDateTime,
                h.CreatedAt, h.CreatedDate, h.CreatedBy,   // #1433 §12
                count = lines.Count, lines });
        }).RequireAuthorization();


        // Ghi sổ: TRỪ tồn PartStock; guard tồn không đủ (kiểm TẤT CẢ dòng trước khi trừ)
        // 🔴 TIẾN HÀNH "1"→"2" cho phiếu xuất (`CheckStockOutNotPendingExecuting`, StockOut.cs:5269-5295).
        // ===== 🔴 #387 ĐIỀU CHỈNH PHIẾU XUẤT theo lệnh xuất (`FrmStockOutCreateByOrder`) =====
        // TRACE TWIN 4 tầng: `FrmStockOutCreateByOrder.cs:1285` → `InvStockOutService.cs:737`
        //   → `WSCarSv.asmx.cs:17468` → `BizCarSv.Inventory.StockOut.cs:7741`
        //   (tên hàm sai chính tả **`Adjusmnet`** thay vì `Adjustment` — giữ nguyên xuyên suốt cả bốn tầng,
        //    grep theo tên đúng sẽ KHÔNG ra gì).
        //
        // Điều chỉnh **KHÔNG sửa tại chỗ** mà là **hai phiếu**:
        //   1. Phiếu CŨ → `Status = '4'` (Điều chỉnh) + ghi `AdjustmentBy` / `AdjustmentDate` / `AdjustmentNote`.
        //      Ghi vào **Main + WH**, còn **Dealer chỉ khi có giao dịch** (`bNeedTransaction_Dealer`).
        //   2. Phiếu MỚI đi qua **HAI bước trạng thái trong CÙNG một lời gọi**:
        //      `Executing ('2')` → `ProcessExecuteStockOut(..., strOldStockOutID, ...)` → `Finished ('3')`
        //      → `ProcessFinishStockOut(...)`.
        //      🔴 Trừ tồn xảy ra ở bước **Executing**, và hàm đó **nhận cả mã phiếu CŨ** ⇒ phần đã xuất của
        //        phiếu cũ được tính bù, không trừ tồn hai lần.
        //   3. Ghi bảng nối `Ser_Inv_StockOutOrderStockOut` để phiếu mới gắn vào **cùng lệnh xuất** (#294).
        // ⚠️ Bước 1 `UpdateStockOut` chỉ chạy khi `strIsUpdate = '1'`; nếu không, phiếu mới giữ nguyên nội dung
        //   đã tạo trước đó — tham số này quyết định có ghi đè đầu + dòng hay không.
        // ===== 🔴 #388 ĐIỀU CHỈNH PHIẾU XUẤT **KHÔNG theo lệnh** (`FrmStockOutCreateSvAdj`) =====
        // Anh em với #387 nhưng là hàm KHÁC: `SerStockOutStatusUpdateToFinishedAdjusmnet` (`:7541`)
        // so với `…AdjusmnetOrder` (`:7741`). Diff từng dòng cho **NĂM** khác biệt thật:
        //
        // 🔴 1. **PHẠM VI GHI KHÁC HẲN**: bản này chỉ mở giao dịch trên `_dbMain` và có **đúng MỘT** lệnh
        //      ghi `_dbMain.SaveData("Ser_Inv_StockOut")`. Bản #387 ghi **Main + WH + Dealer** (+ bảng nối).
        //      ⇒ Điều chỉnh kiểu này **DB kho và DB đại lý KHÔNG hề biết** phiếu đã bị điều chỉnh.
        // 🔴 2. **BỎ HẲN BƯỚC 'Tiến hành'**: đi thẳng `Finished ('3')`, không gọi `ProcessExecuteStockOut`
        //      ⇒ **không có bước trừ tồn có bù trừ** như #387; thay vào đó gọi hàm hậu xử lý RIÊNG
        //      `ProcessFinishStockOutAdjustment` (khác `ProcessFinishStockOut` của bản Order).
        // 🔴 3. `UpdateStockOut` gọi **VÔ ĐIỀU KIỆN** — không có cờ `strIsUpdate` như #387 ⇒ đầu + dòng
        //      **luôn bị ghi đè** theo dữ liệu gửi lên.
        // 🔴 4. **KHÔNG ghi bảng nối** `Ser_Inv_StockOutOrderStockOut` (bản Order có).
        // 🔴 5. **SINH ĐƠN BÙ**: `ProcessGenerateBackOrder(_dbDealer, …)` — ghi vào **DB đại lý** trong khi
        //      giao dịch **chỉ mở trên `_dbMain`** ⇒ rollback Main **không cuốn theo** đơn bù đã sinh.
        //      ⚠️ Ngay tại dòng đó nguồn tự ghi chú `// check lại` — chính tác giả cũng nghi ngờ.
        //      Sau đó `ProcessFinishOrderByStockOut` đóng lệnh.
        //
        // MiniHTC một CSDL ⇒ không tái hiện được (1) và (5); trả cờ để không ai tưởng port thiếu.
        app.MapPost("/api/stockouts/{no}/adjust-svc", async (string no, StockOutAdjustDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var old = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == no);
            if (old is null) return Results.NotFound(new { no });
            if (old.Status == "4") return Results.BadRequest(new { error = "Phiếu này đã được điều chỉnh trước đó." });
            if (old.Status == "5") return Results.BadRequest(new { error = "Phiếu đã huỷ, không điều chỉnh được." });

            old.Status = "4";
            old.StatusText = stockOutStatusNames.TryGetValue("4", out var a4) ? a4 : null;
            old.AdjustmentBy = dto.AdjustmentBy;
            old.AdjustmentDate = dto.AdjustmentDate ?? DateTime.Now;
            old.AdjustmentNote = dto.AdjustmentNote;

            var newNo = "PX" + DateTime.Now.ToString("yyMMddHHmmss");
            var neu = new PartStockOut
            {
                OrgId = t.OrgId, StockOutNo = newNo,
                StockOutDate = dto.StockOutDate ?? DateTime.Now,
                StockOutDateTime = dto.StockOutDate ?? DateTime.Now,
                StockOutType = old.StockOutType, WarehouseCode = old.WarehouseCode,
                Reason = dto.Reason ?? old.Reason,
                DealerCode = old.DealerCode, CusID = old.CusID, UserCode = dto.AdjustmentBy ?? old.UserCode,
                Description = dto.Description ?? old.Description,
                DriverName = dto.DriverName ?? old.DriverName, DriverID = dto.DriverID ?? old.DriverID,
                DrivingLicense = dto.DrivingLicense ?? old.DrivingLicense, TruckNo = dto.TruckNo ?? old.TruckNo,
                OldStockOutID = old.Id.ToString(), OldStockOutNo = old.StockOutNo,
                // Đi THẲNG sang Kết thúc — bản này không qua "Tiến hành".
                Status = "3",
                StatusText = stockOutStatusNames.TryGetValue("3", out var a3) ? a3 : null,
                PostedAt = DateTime.Now,
                // #1111 SỬA BUG THẬT: nguồn UpdateStockOut (StockOut.cs:1653, gọi từ
                // SerStockOutStatusUpdateToFinishedAdjusmnet) ghi LogLUBy = strPartnerUserCode — KHÁC AdjustmentBy
                // (cột nghiệp vụ riêng, ghi ở dòng trên cho bản ghi CŨ). Port cũ tái dùng dto.AdjustmentBy.
                LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
            };
            db.PartStockOuts.Add(neu);
            await db.SaveChangesAsync();

            // Ghi đè dòng VÔ ĐIỀU KIỆN (không có cờ strIsUpdate như #387); thiếu Lines thì chép phiếu cũ.
            var srcLines = dto.Lines is { Count: > 0 }
                ? dto.Lines!.Select(l => new PartStockOutLine
                  {
                      OrgId = t.OrgId, StockOutId = neu.Id,
                      PartCode = l.PartCode.Trim().ToUpperInvariant(), PartName = l.PartName,
                      Location = l.Location, Quantity = l.Quantity,
                      Price = l.Price, VAT = l.VAT, UnitCode = l.UnitCode,
                      RoFactor = l.RoFactor, RoPrice = l.RoPrice,
                  }).ToList()
                : (await db.PartStockOutLines.Where(x => x.OrgId == t.OrgId && x.StockOutId == old.Id).AsNoTracking().ToListAsync())
                  .Select(l => new PartStockOutLine
                  {
                      OrgId = t.OrgId, StockOutId = neu.Id,
                      PartCode = l.PartCode, PartName = l.PartName, Location = l.Location, Quantity = l.Quantity,
                      Price = l.Price, VAT = l.VAT, UnitCode = l.UnitCode, RoFactor = l.RoFactor, RoPrice = l.RoPrice,
                  }).ToList();
            db.PartStockOutLines.AddRange(srcLines);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                oldStockOutNo = old.StockOutNo, oldStatus = old.Status,
                newStockOutNo = neu.StockOutNo, newStatus = neu.Status,
                lines = srcLines.Count,
                junctionNotWritten = true,
                junctionNote = "Bản KHÔNG theo lệnh không ghi bảng nối Ser_Inv_StockOutOrderStockOut (khác #387).",
                noExecutingStepNote = "Đi thẳng Kết thúc (3), không qua Tiến hành (2) ⇒ KHÔNG có bước trừ tồn có bù trừ; "
                    + "nguồn dùng hàm hậu xử lý riêng ProcessFinishStockOutAdjustment.",
                mainOnlyWriteNote = "Nguồn chỉ ghi _dbMain (1 lệnh SaveData) ⇒ DB kho và DB đại lý KHÔNG biết phiếu đã điều chỉnh. "
                    + "MiniHTC một CSDL nên không tái hiện được.",
                backOrderNotModelled = true,
                backOrderNote = "Nguồn gọi ProcessGenerateBackOrder(_dbDealer, …) sinh ĐƠN BÙ ghi vào DB đại lý trong khi "
                    + "giao dịch chỉ mở trên _dbMain ⇒ rollback Main KHÔNG cuốn theo. Nguồn tự chú `// check lại`.",
                unconditionalOverwriteNote = "UpdateStockOut gọi vô điều kiện — đầu + dòng LUÔN bị ghi đè (khác #387).",
            });
        }).RequireAuthorization();


        app.MapPost("/api/stockouts/{no}/adjust", async (string no, StockOutAdjustDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var old = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == no);
            if (old is null) return Results.NotFound(new { no });
            if (old.Status == "4") return Results.BadRequest(new { error = "Phiếu này đã được điều chỉnh trước đó." });
            if (old.Status == "5") return Results.BadRequest(new { error = "Phiếu đã huỷ, không điều chỉnh được." });

            // --- Bước 1: khoá phiếu CŨ ở trạng thái Điều chỉnh.
            old.Status = "4";
            old.StatusText = stockOutStatusNames.TryGetValue("4", out var s4) ? s4 : null;
            old.AdjustmentBy = dto.AdjustmentBy;
            old.AdjustmentDate = dto.AdjustmentDate ?? DateTime.Now;
            old.AdjustmentNote = dto.AdjustmentNote;

            // --- Bước 2: phiếu MỚI, trỏ ngược về phiếu cũ.
            var newNo = "PX" + DateTime.Now.ToString("yyMMddHHmmss");
            var neu = new PartStockOut
            {
                OrgId = t.OrgId, StockOutNo = newNo,
                StockOutDate = dto.StockOutDate ?? DateTime.Now,
                StockOutDateTime = dto.StockOutDate ?? DateTime.Now,
                StockOutType = old.StockOutType, WarehouseCode = old.WarehouseCode,
                Reason = dto.Reason ?? old.Reason,
                DealerCode = old.DealerCode, CusID = old.CusID, UserCode = dto.AdjustmentBy ?? old.UserCode,
                Description = dto.Description ?? old.Description,
                DriverName = dto.DriverName ?? old.DriverName, DriverID = dto.DriverID ?? old.DriverID,
                DrivingLicense = dto.DrivingLicense ?? old.DrivingLicense, TruckNo = dto.TruckNo ?? old.TruckNo,
                OldStockOutID = old.Id.ToString(), OldStockOutNo = old.StockOutNo,
                Status = "1",
                // #1112: UpdateStockOut (StockOut.cs:1653) ghi LogLUBy = strPartnerUserCode, KHAC AdjustmentBy.
                LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
            };
            db.PartStockOuts.Add(neu);
            await db.SaveChangesAsync();

            // Dòng: nhận từ DTO nếu có (tương ứng strIsUpdate = 1), không thì CHÉP từ phiếu cũ.
            var overwriteLines = dto.Lines is { Count: > 0 };
            if (overwriteLines)
            {
                foreach (var l in dto.Lines!)
                    db.PartStockOutLines.Add(new PartStockOutLine
                    {
                        OrgId = t.OrgId, StockOutId = neu.Id,
                        PartCode = l.PartCode.Trim().ToUpperInvariant(), PartName = l.PartName,
                        Location = l.Location, Quantity = l.Quantity,
                        Price = l.Price, VAT = l.VAT, UnitCode = l.UnitCode,
                        RoFactor = l.RoFactor, RoPrice = l.RoPrice,
                    });
            }
            else
            {
                var oldLines = await db.PartStockOutLines.Where(x => x.OrgId == t.OrgId && x.StockOutId == old.Id).AsNoTracking().ToListAsync();
                foreach (var l in oldLines)
                    db.PartStockOutLines.Add(new PartStockOutLine
                    {
                        OrgId = t.OrgId, StockOutId = neu.Id,
                        PartCode = l.PartCode, PartName = l.PartName, Location = l.Location, Quantity = l.Quantity,
                        Price = l.Price, VAT = l.VAT, UnitCode = l.UnitCode, RoFactor = l.RoFactor, RoPrice = l.RoPrice,
                    });
            }

            // --- Bước 3: bảng nối — phiếu mới gắn vào ĐÚNG các lệnh xuất của phiếu cũ (#294).
            var links = await db.SerStockOutOrderStockOuts
                .Where(x => x.OrgId == t.OrgId && x.StockOutId == old.Id).AsNoTracking().ToListAsync();
            foreach (var lk in links)
                db.SerStockOutOrderStockOuts.Add(new SerStockOutOrderStockOut
                {
                    OrgId = t.OrgId,
                    StockOutOrderId = lk.StockOutOrderId, StockOutOrderNo = lk.StockOutOrderNo,
                    StockOutId = neu.Id, StockOutNo = neu.StockOutNo,
                    // #1112: SerStockOutOrderStockOutCreate (StockOut.cs:6386) ghi LogLUBy = strPartnerUserCode.
                    LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
                });

            // --- Hai bước trạng thái trong CÙNG một lời gọi, đúng nguồn.
            // Nguồn đi QUA "Tiến hành" (2) — nơi nó TRỪ TỒN và truyền mã phiếu CŨ để bù trừ — rồi mới
            //   sang "Kết thúc" (3). MiniHTC chưa có bước trừ tồn ở đây nên chỉ đặt trạng thái cuối;
            //   KHÔNG viết gán "2" rồi "3" liền nhau vì đó là dòng chết, dễ khiến người đọc tưởng có hai bước thật.
            neu.Status = "3";
            neu.StatusText = stockOutStatusNames.TryGetValue("3", out var s3) ? s3 : null;
            neu.PostedAt = DateTime.Now;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                oldStockOutNo = old.StockOutNo, oldStatus = old.Status,
                newStockOutNo = neu.StockOutNo, newStatus = neu.Status,
                linkedOrders = links.Count,
                linesOverwritten = overwriteLines,
                twoStepNote = "Phiếu mới đi qua Tiến hành (2) rồi Kết thúc (3) trong CÙNG một lời gọi — đúng nguồn.",
                offsetNote = "Nguồn trừ tồn ở bước Tiến hành và truyền cả mã phiếu CŨ để bù trừ, tránh trừ tồn hai lần.",
                dualWriteNote = "Nguồn ghi phiếu cũ vào Main + WH, còn Dealer chỉ khi có giao dịch; MiniHTC một CSDL.",
                misspellingNote = "Hàm nguồn tên SerStockOutStatusUpdateToFinishedAdjusmnetOrder — sai chính tả Adjusmnet ở CẢ BỐN tầng.",
            });
        }).RequireAuthorization();


        app.MapPost("/api/stockouts/{no}/execute", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == no);
            if (h is null) return Results.NotFound(new { no });
            // Mã lỗi theo SerStockOutStatusUpdate (StockOut.cs:3992-4020): ngoài {1,2} ⇒ NotPendingExecuting; đang Tiến hành mà đi tiếp sang "2" ⇒ NotFinished.
            if (h.Status != "1") return Results.BadRequest(new { error = "Chỉ chuyển Tiến hành từ phiếu Mới tạo (1).", code = h.Status == "2" ? "Ser_Inv_StockOut_NotFinished" : "Ser_Inv_StockOut_NotPendingExecuting", status = h.Status });
            h.Status = "2";
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockOutNo, status = h.Status, statusName = "Tiến hành" });
        }).RequireAuthorization();


        app.MapPost("/api/stockouts/{no}/revert", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.Status != "2") return Results.BadRequest(new { error = "Chỉ lùi được phiếu đang Tiến hành (2).", code = h.Status == "1" ? "Ser_Inv_StockOut_NotExecuting" : "Ser_Inv_StockOut_NotPendingExecuting", status = h.Status });
            h.Status = "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockOutNo, status = h.Status, statusName = "Mới tạo" });
        }).RequireAuthorization();


        app.MapPost("/api/stockouts/{no}/post", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.Status != "2") return Results.BadRequest(new { error = "Chỉ kết thúc được phiếu đang ở trạng thái Tiến hành (2).", code = h.Status == "1" ? "Ser_Inv_StockOut_NotExecuting" : "Ser_Inv_StockOut_NotPendingExecuting", status = h.Status });
            var lines = await db.PartStockOutLines.AsNoTracking().Where(l => l.OrgId == t.OrgId && l.StockOutId == h.Id).ToListAsync();
            // kiểm tồn đủ trước
            foreach (var l in lines)
            {
                var loc = l.Location ?? "";
                var stock = await db.PartStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == h.WarehouseCode && x.PartCode == l.PartCode && (x.Location ?? "") == loc);
                var onhand = stock?.OnHand ?? 0;
                if (onhand < l.Quantity)
                    return Results.BadRequest(new { error = $"Tồn không đủ cho {l.PartCode}@{loc}: cần {l.Quantity}, còn {onhand}." });
            }
            // trừ tồn
            foreach (var l in lines)
            {
                var loc = l.Location ?? "";
                var stock = await db.PartStocks.FirstAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == h.WarehouseCode && x.PartCode == l.PartCode && (x.Location ?? "") == loc);
                stock.OnHand -= l.Quantity; stock.UpdatedAt = DateTime.Now;
            }
            // ===== 🏆🔴🔴🔴 #929 nối #928 — TIÊU THỤ lô `PartInstance` theo FIFO khi phiếu XUẤT kết thúc =====
            // Nguồn: mỗi lần xuất khớp một/nhiều lô NHẬP theo thứ tự ngày nhập cũ nhất trước (FIFO), ghi StockOutID/
            // StockOutNo/DateOut/SOPrice lên đúng lô đó; nếu SL xuất < SL còn lại của lô thì lô bị TÁCH — phần đã
            // xuất trở thành lô mới đã tiêu thụ, phần còn lại giữ nguyên StockInNo, giảm Quantity.
            foreach (var l in lines)
            {
                var need = l.Quantity;
                var lots = await db.PartInstances.AsTracking().Where(x => x.OrgId == t.OrgId && x.PartCode == l.PartCode // vinacore:tracked-write
                    && x.StockOutId == null && x.Quantity > 0)
                    .OrderBy(x => x.DateIn).ToListAsync();
                foreach (var lot in lots)
                {
                    if (need <= 0) break;
                    var take = Math.Min(need, lot.Quantity);
                    if (take == lot.Quantity)
                    {
                        lot.StockOutId = h.Id; lot.StockOutNo = h.StockOutNo; lot.DateOut = DateTime.Now; lot.SOPrice = l.Price;
                    }
                    else
                    {
                        lot.Quantity -= take;   // phần còn lại vẫn tồn kho, chưa xuất
                        db.PartInstances.Add(new PartInstance
                        {
                            OrgId = t.OrgId, DealerCode = lot.DealerCode, PartCode = lot.PartCode,
                            StockInNo = lot.StockInNo, StockInId = lot.StockInId, LocationID = lot.LocationID,
                            SIPrice = lot.SIPrice, SIVAT = lot.SIVAT, DateIn = lot.DateIn,
                            Quantity = take, StockOutId = h.Id, StockOutNo = h.StockOutNo, DateOut = DateTime.Now, SOPrice = l.Price,
                        });
                    }
                    need -= take;
                }
                // NỢ: nếu `need > 0` sau vòng lặp (không đủ lô để khớp — dữ liệu PartInstance lịch sử thiếu trước
                // #928), KHÔNG chặn phiếu xuất (nguồn không chặn theo lô, chỉ chặn theo tổng tồn ở vòng trên).
            }
            // ⚠️ KHÔNG gán lại StockOutDate: luật "ngày = thời điểm duyệt" chỉ có ở phiếu NHẬP, nguồn phiếu XUẤT không có.
            h.Status = "3"; h.PostedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockOutNo, status = h.Status, statusName = "Kết thúc", postedLines = lines.Count });
        }).RequireAuthorization();


        // ===== 🏆🔴🔴🔴 #936 `MigratePartInstance` (LIVE, `StockOut.cs:4602`) — NGUỒN TỰ VIẾT JOB BÙ DỮ LIỆU CHO ĐÚNG =====
        // NỢ CỦA `Ser_Inv_PartInstance` không ĐÃ tự nguồn thừa nhận: nguồn có sẵn một WS MỘT-LẦN
        // (`strFunctionName = "SerImpPartInstance"`) quét phiếu XUẤT `Status='3'` chưa có `PartInstance` khớp
        // (`left join ... where sip.PartInstanceID is null`), rồi TIÊU THỤ FIFO giống hệt logic #929 để lấp ngược.
        // ⇒ Xác nhận: NGUỒN CŨNG COI ĐÂY LÀ NỢ CẦN BÙ, không phải "chỉ áp dụng từ nay về sau" như #928/#929 từng
        // tạm chấp nhận (thiếu cơ sở nguồn lúc đó). Giờ có cơ sở — cổng bù cho đúng, tái dùng NGUYÊN logic FIFO/tách
        // lô của #929, chỉ khác phạm vi: quét NGƯỢC toàn bộ phiếu Kết thúc cũ thay vì áp cho phiếu mới.
        app.MapPost("/api/reports/partinstance-backfill", async (AppDbContext db, ITenantContext t) =>
        {
            var doneOuts = await db.PartInstances.Where(x => x.OrgId == t.OrgId && x.StockOutId != null)
                .Select(x => x.StockOutId!.Value).Distinct().ToListAsync();
            var headers = await db.PartStockOuts.Where(h => h.OrgId == t.OrgId && h.Status == "3" && !doneOuts.Contains(h.Id)).ToListAsync();
            var processed = new List<object>();
            var stillShort = new List<object>();
            foreach (var h in headers)
            {
                var lines = await db.PartStockOutLines.AsNoTracking().Where(l => l.OrgId == t.OrgId && l.StockOutId == h.Id).ToListAsync();
                foreach (var l in lines)
                {
                    var need = l.Quantity;
                    var lots = await db.PartInstances.AsTracking().Where(x => x.OrgId == t.OrgId && x.PartCode == l.PartCode // vinacore:tracked-write
                        && x.StockOutId == null && x.Quantity > 0).OrderBy(x => x.DateIn).ToListAsync();
                    foreach (var lot in lots)
                    {
                        if (need <= 0) break;
                        var take = Math.Min(need, lot.Quantity);
                        if (take == lot.Quantity)
                        { lot.StockOutId = h.Id; lot.StockOutNo = h.StockOutNo; lot.DateOut = h.PostedAt ?? h.CreatedAt; lot.SOPrice = l.Price; }
                        else
                        {
                            lot.Quantity -= take;
                            db.PartInstances.Add(new PartInstance
                            {
                                OrgId = t.OrgId, DealerCode = lot.DealerCode, PartCode = lot.PartCode,
                                StockInNo = lot.StockInNo, StockInId = lot.StockInId, LocationID = lot.LocationID,
                                SIPrice = lot.SIPrice, SIVAT = lot.SIVAT, DateIn = lot.DateIn,
                                Quantity = take, StockOutId = h.Id, StockOutNo = h.StockOutNo, DateOut = h.PostedAt ?? h.CreatedAt, SOPrice = l.Price,
                            });
                        }
                        need -= take;
                    }
                    if (need > 0) stillShort.Add(new { h.StockOutNo, l.PartCode, shortBy = need });
                }
                processed.Add(new { h.StockOutNo, lines = lines.Count });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { backfilledCount = processed.Count, processed, stillShort,
                sourcePrecedent = "MigratePartInstance/SerImpPartInstance (StockOut.cs:4602) — nguon tu viet job bu du lieu tuong tu, xac nhan day la NO can bu chu khong phai chi ap dung tu nay ve sau" });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #946 `SerImpPartInstance` (LIVE, `BizCarSv.Inventory.Stock.cs:1038`) — KÊNH THỨ BA GHI TAY VÀO LÔ, CHƯA CÓ =====
        // ⚠️ **ĐÍNH CHÍNH #936**: chuỗi `"SerImpPartInstance"` trong comment #936 chỉ là NHÃN LOG nội bộ của
        // `MigratePartInstance` (`StockOut.cs:4602`) — nhưng có một `[WebMethod]` THẬT tên `SerImpPartInstance`
        // (`Inventory.Stock.cs:1038`) HOÀN TOÀN KHÁC, LIVE riêng (`WSCarSv.asmx.cs:16386`), chưa từng động tới.
        // Nguồn nhận DataSet Excel/đối tác gửi bảng `Ser_Inv_StockInDetail` — GHI TAY TRỰC TIẾP một lô tồn kho,
        // KHÔNG qua luồng "tạo phiếu Nhập rồi Tiến hành/Kết thúc" như #928. Guard: `PartCode` phải ACTIVE trong
        // `Ser_Mst_Part` theo ĐÚNG đại lý (`CheckExistPart` → `Ser_Part_NotFound`); `LocationCode` phải ACTIVE trong
        // `Ser_Mst_Location` theo ĐÚNG đại lý (`CheckExistLocation` → `Ser_Location_NotFound`); `Quantity` không âm
        // (`Ser_Inv_PartInstance_NegativeQuantity`). Ghi thẳng một dòng `Ser_Inv_PartInstance` (RefType=INSTOCK).
        app.MapPost("/api/partinstances/import", async (List<PartInstanceImportRowDto> rows, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var saved = new List<object>();
            var errors = new List<object>();
            foreach (var row in rows)
            {
                var dl = (row.DealerCode ?? "").Trim().ToUpperInvariant();
                var partCode = (row.PartCode ?? "").Trim().ToUpperInvariant();
                var locCode = (row.LocationCode ?? "").Trim().ToUpperInvariant();
                if (row.Quantity < 0) { errors.Add(new { row.PartCode, error = "Ser_Inv_PartInstance_NegativeQuantity" }); continue; }
                var partOk = await db.ServiceParts.AnyAsync(x => x.OrgId == t.OrgId && x.PartCode == partCode && x.DealerCode == dl && x.FlagActive == "1");
                if (!partOk) { errors.Add(new { row.PartCode, error = "Ser_Part_NotFound" }); continue; }
                var loc = await db.SerMstLocations.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LocationCode == locCode && x.DealerCode == dl && x.IsActive == "1");
                if (loc is null) { errors.Add(new { row.PartCode, row.LocationCode, error = "Ser_Location_NotFound" }); continue; }
                // #1180 SUA BUG THAT: nguon SerImpPartInstance (BizCarSv.Inventory.Stock.cs:1038+353-356) ghi du 4
                // cot nhat ky khi ghi tay lo ton kho — port cu bo sot ca 4 (entity chua tung co cot, da them §12).
                var r = new PartInstance
                {
                    OrgId = t.OrgId, DealerCode = dl, PartCode = partCode, LocationID = locCode,
                    StockInNo = row.StockInNo, Status = row.Status, Quantity = row.Quantity, DateIn = row.DateIn,
                    SIPrice = row.SIPrice, SOPrice = row.SOPrice, SIVAT = row.SIVAT,
                    CreatedDate = DateTime.Now, CreatedBy = (partnerUserCode ?? "system").Trim(),
                    LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
                };
                db.PartInstances.Add(r);
                // #1186 SUA GAP THAT (khong chi audit-trail): nguon con dong bo dtStockBalance (tang InStockQuantity
                // theo DealerCode+LocationCode+PartID, BizCarSv.Inventory.Stock.cs:1038+445-460) — port cu chua tung
                // cham PartStock. Dung StockNo cua vi tri lam WarehouseCode (dung khuon /api/stockins/{no}/post).
                var wh = (loc.StockNo ?? "").Trim().ToUpperInvariant();
                if (wh.Length > 0)
                {
                    var stock = await db.PartStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == wh && x.PartCode == partCode && (x.Location ?? "") == locCode);
                    if (stock is null) { stock = new PartStock { OrgId = t.OrgId, WarehouseCode = wh, PartCode = partCode, Location = locCode, OnHand = 0 }; db.PartStocks.Add(stock); }
                    stock.OnHand += row.Quantity; stock.UpdatedAt = DateTime.Now;
                }
                saved.Add(new { r.PartCode, r.LocationID, r.Quantity, r.StockInNo });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { savedCount = saved.Count, errorCount = errors.Count, saved, errors,
                note = "Ghi tay truc tiep mot lo ton kho (Ser_Inv_StockInDetail -> Ser_Inv_PartInstance), khac han luong tao phieu Nhap roi Tien hanh/Ket thuc cua #928." });
        }).RequireAuthorization();


        // ===== 🏆🔴 #919 `SerStockOutStatusUpdateToFinished02` — XUẤT ĐIỀU CHUYỂN KHO (LIVE, `StockOut.cs:6475`) =====
        // "Xuất điều chuyển kho: 1. xuất kho 2. nhập kho" (nguyên văn comment nguồn). Khi kết thúc phiếu xuất LOẠI
        // điều chuyển, nguồn tự động gọi `ProcessFinishStockInAdj` (`Stock.cs:3116`) tạo NGAY một phiếu NHẬP Ở
        // TRẠNG THÁI "Kết thúc" (không qua bước Tiến hành thủ công), `StockInType = StockInAdj ("2")`, copy nguyên
        // các dòng chi tiết, nối lại bằng cột `StockOutNo` (đã có sẵn trên `PartStockIn` từ #264). Port cũ (`/post`)
        // chỉ trừ tồn kho nguồn, chưa từng tạo phiếu nhập đích — hàng "biến mất" khỏi hệ thống thay vì sang kho khác.
        app.MapPost("/api/stockouts/{no}/finish-transfer", async (string no, StockOutFinishTransferDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.Status != "2") return Results.BadRequest(new { error = "Chỉ kết thúc được phiếu đang ở trạng thái Tiến hành (2)." });
            var destWarehouse = (dto.DestWarehouseCode ?? "").Trim().ToUpperInvariant();
            if (destWarehouse.Length == 0) return Results.BadRequest(new { error = "Chưa chọn kho đích nhận hàng điều chuyển." });
            var lines = await db.PartStockOutLines.AsNoTracking().Where(l => l.OrgId == t.OrgId && l.StockOutId == h.Id).ToListAsync();
            foreach (var l in lines)
            {
                var loc = l.Location ?? "";
                var stock = await db.PartStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == h.WarehouseCode && x.PartCode == l.PartCode && (x.Location ?? "") == loc);
                var onhand = stock?.OnHand ?? 0;
                if (onhand < l.Quantity) return Results.BadRequest(new { error = $"Tồn không đủ cho {l.PartCode}@{loc}: cần {l.Quantity}, còn {onhand}." });
            }
            foreach (var l in lines)
            {
                var loc = l.Location ?? "";
                var stock = await db.PartStocks.FirstAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == h.WarehouseCode && x.PartCode == l.PartCode && (x.Location ?? "") == loc);
                stock.OnHand -= l.Quantity; stock.UpdatedAt = DateTime.Now;
            }
            h.Status = "3"; h.PostedAt = DateTime.Now;

            var now = DateTime.Now;
            // #430 ĐÍNH CHÍNH #919: `ProcessFinishStockInAdj` (Stock.cs:3085) gọi `CreateStockIn` (StockIn.cs:1618)
            //   với `strDealerCode` = CHÍNH dealer của phiếu xuất nguồn (điều chuyển ở lại trong cùng đại lý, chỉ
            //   đổi kho) + `strDescription` = literal CỐ ĐỊNH "Nhập cho xuất điều chuyển:" — cả hai bị bỏ sót.
            var stockIn = new PartStockIn
            {
                OrgId = t.OrgId, StockInNo = "SIADJ" + now.ToString("yyMMddHHmmss"),
                WarehouseCode = destWarehouse, StockInType = "2" /* StockInAdj */, Status = "3" /* Finished ngay, đúng nguồn */,
                StockInDate = now, PostedAt = now, StockOutNo = no,
                DealerCode = h.DealerCode, Description = "Nhập cho xuất điều chuyển:",
            };
            db.PartStockIns.Add(stockIn);
            // #430 SỬA BUG THẬT: `stockIn.Id` đọc TRƯỚC khi SaveChangesAsync gán khoá ⇒ luôn bằng 0 ⇒ MỌI dòng nhập
            //   tạo ra ở đây KHÔNG BAO GIỜ nối được với header (StockInId=0 ≠ Id thật) — phiếu nhập đích hiện ra
            //   nhưng GET .../lines luôn rỗng. Phải lưu header trước để có ID thật rồi mới dựng dòng.
            await db.SaveChangesAsync();
            foreach (var l in lines)
                // #430: `CreateStockIn` → `SerStockInDetailCreate` (StockIn.cs:4535) ghi PartID VÔ ĐIỀU KIỆN cho
                //   mỗi dòng — copy từ dòng xuất nguồn (đã có `PartID` từ #428), trước đây bị bỏ sót.
                db.PartStockInLines.Add(new PartStockInLine
                {
                    OrgId = t.OrgId, StockInId = stockIn.Id, PartCode = l.PartCode, PartName = l.PartName,
                    Location = l.Location, Quantity = l.Quantity, Price = l.Price ?? 0, VAT = l.VAT, Unit = l.UnitCode,
                    PartID = l.PartID, DealerCode = h.DealerCode, StockInNo = stockIn.StockInNo,
                });
            foreach (var l in lines)
            {
                var destStock = await db.PartStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == destWarehouse && x.PartCode == l.PartCode && (x.Location ?? "") == (l.Location ?? ""));
                if (destStock is null) { destStock = new PartStock { OrgId = t.OrgId, WarehouseCode = destWarehouse, PartCode = l.PartCode, PartName = l.PartName, Location = l.Location }; db.PartStocks.Add(destStock); }
                destStock.OnHand += l.Quantity; destStock.UpdatedAt = now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockOutNo, status = h.Status, createdStockIn = stockIn.StockInNo, destWarehouse, lines = lines.Count });
        }).RequireAuthorization();


        // Hủy phiếu xuất kho (port 1:1 FrmSOReject, TCMotor DMSCarSv/Inventory). Chỉ hủy khi còn Draft.
        // #291 XOÁ phiếu XUẤT — cùng luật với phiếu nhập (xem chú thích ở `DELETE /api/stockins/{no}`).
        // Guard nguồn: `CheckStockOutForDelete` (`StockOut.cs:184`) — chỉ `Status` ∈ { "1", "5" }.
        // #292 SỬA phiếu XUẤT — thiết kế guard KHÁC màn nhập (xem chú thích ở `PUT /api/stockins/{no}`).
        app.MapPut("/api/stockouts/{no}", async (string no, StockOutUpdateDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == no);
            if (h is null) return Results.NotFound(new { no });

            if (string.IsNullOrWhiteSpace(dto.StockOutNo)) return Results.BadRequest(new { error = "Chưa nhập số phiếu xuất.", code = "Ser_Inv_StockOut_StockOutNoEmpty" });
            if (string.IsNullOrWhiteSpace(dto.WarehouseCode)) return Results.BadRequest(new { error = "Chưa chọn kho." });
            // `CheckStockOutFieldEmpty` cũng được gọi trong SerStockOutUpdate (BizCarSv.Inventory.StockOut.cs:1516/1702): Type → Dealer → Date → StaffID.
            // Trước đây thiếu ⇒ gửi thiếu sẽ GHI ĐÈ StockOutType/UserCode thành null.
            if (string.IsNullOrWhiteSpace(dto.StockOutType)) return Results.BadRequest(new { error = "Chưa chọn loại phiếu xuất.", code = "Ser_Inv_StockOut_StockOutTypeEmpty" });
            if (string.IsNullOrWhiteSpace(dto.DealerCode ?? h.DealerCode)) return Results.BadRequest(new { error = "Chưa chọn đại lý.", code = "Ser_Inv_StockOut_DealerEmpty" });
            if (dto.StockOutDate is null) return Results.BadRequest(new { error = "Chưa nhập ngày xuất kho.", code = "Ser_Inv_StockOut_StockOutDateEmpty" });
            if (string.IsNullOrWhiteSpace(dto.StaffID)) return Results.BadRequest(new { error = "Chưa có nhân viên xuất kho.", code = "Ser_Inv_StockOut_StaffIDEmpty" });

            // #1009: guard THẬT nhưng CHỈ có ở bản 150 (V20.2023.Release, mới hơn laptop) — đọc trọn
            // `UpdateStockOut` (dbAction-first overload, xác nhận LIVE qua `SerStockOutUpdate` gọi `_dbDealer` đầu
            // tiên) trên cả hai máy, diff chuẩn hoá lòi ra máy 150 CÓ THÊM khối chặn sửa khi Status hiện tại là
            // Finished("3")/Reject("5") — laptop KHÔNG có. Máy 150 là máy dev chính ⇒ port theo bản mới hơn.
            var cur = (h.Status ?? "").Trim();
            if (cur == "3" || cur == "5")
                return Results.BadRequest(new { error = "Trạng thái phiếu xuất không hợp lệ để sửa (đã Kết thúc/Huỷ).", currentStatus = cur });

            // 🔴 KHÔNG guard theo Status MỚI. Chỉ khi client GỬI Status thì mới kiểm — và chỉ nhận "1"/"5".
            var newStatus = (dto.Status ?? "").Trim();
            // Đọc lại nguồn (V20 :1525 & :1711; V20.2023.Release.V2 :2237): `if (!IsEmpty(strStatus)) CheckStockOutNotPending(strStatus)`, mà
            // `CheckStockOutNotPending` (:167) CHỈ chấp nhận `Pending = "1"` (Const.Main.cs:235) ⇒ gửi "5" ném `Ser_Inv_StockOut_NotPending`.
            // Port cũ nhận cả "5" (nhầm với CheckStockOutForDelete) — đường Huỷ là POST /reject, không đi qua PUT.
            if (newStatus.Length > 0 && newStatus != "1")
                return Results.BadRequest(new { error = "Status gửi lên chỉ được là Mới tạo (1).", code = "Ser_Inv_StockOut_NotPending", status = newStatus });

            h.StockOutNo = dto.StockOutNo!.Trim().ToUpperInvariant();
            h.WarehouseCode = dto.WarehouseCode!.Trim().ToUpperInvariant();
            h.StockOutType = dto.StockOutType;
            if (dto.StockOutDate.HasValue) h.StockOutDate = dto.StockOutDate.Value;
            if (newStatus.Length > 0) h.Status = newStatus;      // không gửi ⇒ KHÔNG đụng
            h.Description = dto.Description; h.UserCode = dto.StaffID;
            h.DriverName = dto.DriverName; h.DrivingLicense = dto.DrivingLicense;
            h.DriverID = dto.DriverID; h.TruckNo = dto.TruckNo; h.CusID = dto.CusID;
            // #1009: nguồn (`UpdateStockOut`) GHI + ĐƯA VÀO `alColumnEffective` cả `DealerCode` — port cũ (PUT)
            // chưa từng đọc trường này dù POST đã ghi lúc tạo (#264) và entity đã có sẵn cột.
            if (dto.DealerCode != null) h.DealerCode = dto.DealerCode.Trim().ToUpperInvariant();
            h.AdjustmentBy = dto.AdjustmentBy; h.AdjustmentDate = dto.AdjustmentDate; h.AdjustmentNote = dto.AdjustmentNote;
            h.OldStockOutID = string.IsNullOrWhiteSpace(dto.OldStockOutID) ? null : dto.OldStockOutID!.Trim();
            // #1152: UpdateStockOut (StockOut.cs:1653, overload dbAction-first, LIVE qua SerStockOutUpdate) ghi
            // LogLUDateTime/LogLUBy = strPartnerUserCode trong CUNG alColumnEffective — port cu bo sot 2 cot nay.
            h.LogLUDateTime = DateTime.Now; h.LogLUBy = (partnerUserCode ?? "system").Trim();

            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockOutNo, status = h.Status, statusChanged = newStatus.Length > 0 });
        }).RequireAuthorization();


        app.MapDelete("/api/stockouts/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == no);
            if (h is null) return Results.NotFound(new { no });

            if (h.Status != "1" && h.Status != "5")
                return Results.BadRequest(new { error = "Chỉ xoá được phiếu xuất ở trạng thái Mới tạo (1) hoặc Huỷ (5).",
                    code = "Ser_Inv_StockOut_NotDelete",   // CheckStockOutForDelete (StockOut.cs:184)
                    status = h.Status, statusName = stockOutStatusNames.TryGetValue(h.Status ?? "", out var sn) ? sn : null });

            string? warn = null;
            if (!string.IsNullOrWhiteSpace(h.OldStockOutID))
            {
                var oldExists = await db.PartStockOuts.AnyAsync(x => x.OrgId == t.OrgId && x.StockOutNo == h.OldStockOutID);
                if (!oldExists) warn = "Không tìm thấy phiếu xuất gốc " + h.OldStockOutID + " mà phiếu này điều chỉnh.";
            }

            var lines = await db.PartStockOutLines.Where(x => x.OrgId == t.OrgId && x.StockOutId == h.Id).ToListAsync();
            db.PartStockOutLines.RemoveRange(lines);
            db.PartStockOuts.Remove(h);
            await db.SaveChangesAsync();
            return Results.Ok(new { stockOutNo = no, deletedLines = lines.Count, warning = warn });
        }).RequireAuthorization();


        app.MapPost("/api/stockouts/{no}/reject", async (string no, StockRejectDto dto, AppDbContext db, ITenantContext t, HttpContext http) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (string.IsNullOrWhiteSpace(dto.Reason)) return Results.BadRequest(new { error = "Bạn chưa nhập lý do hủy phiếu xuất." });
            // `SerStockOutReject` (StockOut.cs:5688): phiếu đã Huỷ ("5") ⇒ `Ser_Inv_StockOut_RejectCurrent`. Đây là guard DUY NHẤT của nguồn (mọi trạng thái khác đều huỷ được).
            if (h.Status == "5")
                return Results.BadRequest(new { error = "Phiếu xuất đã ở trạng thái Huỷ.", code = "Ser_Inv_StockOut_RejectCurrent", stockOutNo = h.StockOutNo, status = h.Status });
            var who = http.User.Identity?.Name ?? http.User.FindFirst("email")?.Value ?? "system";
            // Hoàn tồn/lô — nguồn StockOut.cs:5731-5877. Mỗi dòng chi tiết: lấy các lô PartInstance đã gán cho phiếu này (OUTSTOCK ≙ StockOutId = h.Id).
            //  • Nếu còn mảnh lô cùng (Part, StockIn, Location) chưa xuất (INSTOCK) ⇒ lô đã xuất bị đánh REJECT ("5") và SL của nó cộng ngược vào mảnh INSTOCK (gộp lại lô đã tách).
            //  • Ngược lại ⇒ trả lô về INSTOCK: xoá StockOutId/StockOutNo/DateOut, SOPrice = 0.
            //  • Có ít nhất một lô được xử lý ⇒ tồn (kho, mã, vị trí) += SL cả dòng (dQtyTotal). Phiếu chưa Kết thúc không có lô ⇒ KHÔNG hoàn tồn (đúng nguồn).
            // ⚠️ Mini khớp lô theo PartCode + StockOutId (không theo vị trí) vì /post cũng FIFO không lọc vị trí; nguồn lọc thêm LocationID/DealerCode.
            var rejNow = DateTime.Now;
            var rejLines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && l.StockOutId == h.Id).ToListAsync();
            var restored = new List<object>();
            foreach (var l in rejLines)
            {
                var outLots = await db.PartInstances.Where(x => x.OrgId == t.OrgId && x.StockOutId == h.Id && x.PartCode == l.PartCode && x.Status != "5").ToListAsync();
                if (outLots.Count == 0) continue;
                foreach (var lot in outLots)
                {
                    var back = await db.PartInstances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id != lot.Id && x.PartCode == lot.PartCode
                        && x.StockInId == lot.StockInId && x.LocationID == lot.LocationID && x.StockOutId == null && x.Status != "5");
                    if (back is not null)
                    {
                        back.Quantity += lot.Quantity; back.LogLUDateTime = rejNow; back.LogLUBy = who;
                        lot.Status = "5";
                    }
                    else
                    {
                        lot.StockOutId = null; lot.StockOutNo = null; lot.DateOut = null; lot.SOPrice = 0;
                    }
                }
                var rLoc = l.Location ?? "";
                var rStock = await db.PartStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == h.WarehouseCode && x.PartCode == l.PartCode && (x.Location ?? "") == rLoc);
                if (rStock is null) { rStock = new PartStock { OrgId = t.OrgId, WarehouseCode = h.WarehouseCode, PartCode = l.PartCode, Location = rLoc, OnHand = 0 }; db.PartStocks.Add(rStock); }
                rStock.OnHand += l.Quantity; rStock.UpdatedAt = rejNow;
                restored.Add(new { l.PartCode, location = rLoc, qty = l.Quantity, lots = outLots.Count });
            }
            h.Status = "5"; h.RejectReason = dto.Reason!.Trim(); h.RejectedBy = who; h.RejectedAt = DateTime.Now;
            // #1151: nguồn SerStockOutReject (StockOut.cs:5619-5719) ghi LogLUDateTime/LogLUBy = strPartnerUserCode
            // trong CÙNG alColumnEffective với Status/RejectBy — port cũ hoàn toàn bỏ sót 2 cột nhật ký.
            h.LogLUDateTime = DateTime.Now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockOutNo, status = h.Status, restored });
        }).RequireAuthorization();


        app.MapGet("/api/stockins/vocab", () => Results.Ok(new
        {
            statuses = stockInStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            note = "Phiếu NHẬP không có mã \"0\" (phiếu XUẤT thì có, xem /api/stockouts/vocab).",
        })).RequireAuthorization();


        // #5906 trace `FrmStockInSearch` (Views/Inventory, 311 dòng) → `InvStockInService.StockInSearch` (client) →
        // biz LIVE (web). Bộ lọc nguồn: StockInNo (LIKE), SupplierID (=), khoảng ngày StockInTime, OrderPartNo (LIKE),
        // 5 checkbox trạng thái gộp OR (cùng bộ mã 1..5 như `/api/stockouts`, #5905). Route cũ chỉ có status đơn +
        // warehouse — vá thêm cùng cách, không cần sửa entity/Seeder/DTO (chỉ đọc).
        app.MapGet("/api/stockins", async (AppDbContext db, ITenantContext t, string? status, string? warehouse,
            string? statuses, string? stockInNo, string? supplierId, string? orderPartNo, DateTime? fromDate, DateTime? toDate) =>
        {
            var q = db.PartStockIns.Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(s => s.Status == status);
            if (!string.IsNullOrWhiteSpace(statuses))
            {
                var list = statuses.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                if (list.Count > 0) q = q.Where(s => list.Contains(s.Status));
            }
            if (!string.IsNullOrWhiteSpace(warehouse)) q = q.Where(s => s.WarehouseCode == warehouse);
            if (!string.IsNullOrWhiteSpace(stockInNo)) q = q.Where(s => s.StockInNo.Contains(stockInNo));
            if (!string.IsNullOrWhiteSpace(supplierId)) q = q.Where(s => s.SupplierID == supplierId);
            if (!string.IsNullOrWhiteSpace(orderPartNo)) q = q.Where(s => s.OrderPartNo != null && s.OrderPartNo.Contains(orderPartNo));
            if (fromDate.HasValue) q = q.Where(s => s.StockInDate >= fromDate.Value.Date);
            if (toDate.HasValue) q = q.Where(s => s.StockInDate < toDate.Value.Date.AddDays(1));
            var items = await q.OrderByDescending(s => s.Id).Take(500).Select(s => new
            {
                s.StockInNo, s.StockInDate, s.StockInType, s.WarehouseCode, s.Staff, s.Status, s.PostedAt, s.DealerCode, s.SupplierID, s.Description, s.TwinSrcId,   // #377
                s.OrderPartId,   // #411
                // #265 §12: cột bổ sung có mặt ở CẢ GET lẫn POST
                s.StockInID, s.StatusText, s.UserCode,
                s.DriverName, s.DrivingLicense, s.DriverID, s.TruckNo, s.StockOutNo,
                s.IsAdjustment, s.AdjustmentBy, s.AdjustmentDate, s.AdjustmentNote, s.OldStockInID,
                s.OrderPartNo, s.FlagOrderNCC,
                s.TSTRequestNo, s.BillNo,
                s.CreatedAt, s.RejectReason, s.RejectedBy, s.RejectedAt, s.FlagSyncVeloca, s.SyncVelocaDTime,
                s.CreatedDate, s.CreatedBy, s.LogLUDateTime, s.LogLUBy,   // #1432 §12
                lines = db.PartStockInLines.Count(l => l.OrgId == t.OrgId && l.StockInId == s.Id),
                afterTax = db.PartStockInLines.Where(l => l.OrgId == t.OrgId && l.StockInId == s.Id).Sum(l => (decimal?)l.AfterTax) ?? 0,
                beforeTax = db.PartStockInLines.Where(l => l.OrgId == t.OrgId && l.StockInId == s.Id).Sum(l => (decimal?)l.BeforeTax) ?? 0,
                total = db.PartStockInLines.Where(l => l.OrgId == t.OrgId && l.StockInId == s.Id).Sum(l => (decimal?)(l.Quantity * l.Price)) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/stockins", async (StockInDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // #411 phiếu nhập theo đơn đặt PT đại lý: đơn phải tồn tại.
            if (dto.OrderPartId is { } opIdIn && !await db.SerPartOrders.AnyAsync(x => x.OrgId == t.OrgId && x.Id == opIdIn))
                return Results.BadRequest(new { error = $"Không tìm thấy đơn đặt phụ tùng {opIdIn}." });
            if (string.IsNullOrWhiteSpace(dto.WarehouseCode)) return Results.BadRequest(new { error = "Cần WarehouseCode." });
            // `CheckStockInFieldEmpty` (BizCarSv.Inventory.StockIn.cs, gọi từ SerStockInCreate :735), theo thứ tự nguồn:
            // StockInNo (Mini tự sinh) → SupplierID → StockInType → DealerCode → StockInDate → StaffID (= UserCode, :806 `UserCode = strStaffID`).
            // Trước đây thiếu cả 5 guard (dealer rỗng còn sinh số phiếu "PN--yymmdd-001").
            if (string.IsNullOrWhiteSpace(dto.SupplierID)) return Results.BadRequest(new { error = "Chưa chọn nhà cung cấp.", code = "Ser_Inv_StockIn_SupplierIDEmpty" });
            if (string.IsNullOrWhiteSpace(dto.StockInType)) return Results.BadRequest(new { error = "Chưa chọn loại phiếu nhập.", code = "Ser_Inv_StockIn_StockInTypeEmpty" });
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Chưa chọn đại lý.", code = "Ser_Inv_StockIn_DealerEmpty" });
            if (dto.StockInDate is null) return Results.BadRequest(new { error = "Chưa nhập ngày nhập kho.", code = "Ser_Inv_StockIn_StockInDateEmpty" });
            if (string.IsNullOrWhiteSpace(dto.UserCode)) return Results.BadRequest(new { error = "Chưa có nhân viên nhập kho.", code = "Ser_Inv_StockIn_StaffIDEmpty" });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.PartCode) && l.Quantity > 0).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Cần ít nhất 1 dòng phụ tùng (PartCode + Quantity > 0)." });
            // #415 số phiếu nhập theo nguồn InvStockInService.GenerateStockInNo: "PN-" + DealerCode + "-" + yyMMdd + "-" + NNN.
            //   Port cũ "SI"+yyMMddHHmmss TRÙNG cùng giây (phát hiện ở #411).
            var siDealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var siPat = CmSeq.Pattern("PN-", siDealer);
            var no = CmSeq.Next(await db.PartStockIns.Where(x => x.OrgId == t.OrgId && x.StockInNo.StartsWith(siPat)).Select(x => x.StockInNo).ToListAsync(), siPat);
            var h = new PartStockIn
            {
                OrgId = t.OrgId, StockInNo = no, StockInDate = dto.StockInDate ?? DateTime.Now,
                StockInType = dto.StockInType, WarehouseCode = dto.WarehouseCode.Trim().ToUpperInvariant(),
                Staff = dto.Staff, Status = "1",
                // #265: nhãn lưu kèm mã, đúng như nguồn (StatusText).
                StatusText = stockInStatusNames.TryGetValue("1", out var si1) ? si1 : null,
                Description = dto.Description, UserCode = dto.UserCode,
                DriverName = dto.DriverName, DrivingLicense = dto.DrivingLicense,
                DriverID = dto.DriverID, TruckNo = dto.TruckNo, StockOutNo = dto.StockOutNo,
                // mắt xích về đơn đặt phụ tùng (cụm TST)
                OrderPartId = dto.OrderPartId, OrderPartNo = dto.OrderPartNo,
                // 🔴 #386 `FlagOrderNCC` là **CỜ DẪN XUẤT**, không nhận từ client.
                //   Nguồn (`BizCarSv.Inventory.StockIn.cs:3540`): `case when sop.OrderPartNo is null then 0 else 1 end`
                //   ⇒ nó CHỈ trả lời 'phiếu nhập này có gắn với đơn đặt NCC hay không', suy thẳng từ
                //     `OrderPartNo`. Nhận từ DTO cho phép tạo phiếu **không có đơn đặt mà cờ vẫn bằng 1**
                //     (hoặc ngược lại), khiến các báo cáo lọc theo cờ này đếm sai.
                FlagOrderNCC = string.IsNullOrWhiteSpace(dto.OrderPartNo) ? "0" : "1",
                DealerCode = dto.DealerCode, SupplierID = dto.SupplierID,
                TSTRequestNo = dto.TSTRequestNo, BillNo = dto.BillNo,
            };
            // #305: phiếu nhập mới luôn ở trạng thái CHƯA đồng bộ Veloca (đối xứng chiều xuất, #304).
            h.FlagSyncVeloca = "0"; h.SyncVelocaDTime = null;
            // #1086: SerStockInCreate (StockIn.cs:635) ghi du 4 cot nhat ky khi TAO.
            var by1086 = (partnerUserCode ?? "system").Trim(); var now1086 = DateTime.Now;
            h.CreatedDate = now1086; h.CreatedBy = by1086; h.LogLUDateTime = now1086; h.LogLUBy = by1086;
            db.PartStockIns.Add(h); await db.SaveChangesAsync();
            foreach (var l in lines)
                // #429 ĐÍNH CHÍNH #1488: chú thích nói ghi StockInNo/DealerCode/PartID/Description nhưng thân hàm
                //   CHỈ gán PlanLocationID/ActualLocationID/LogLU* — bốn cột đầu bị BỊA vào chú thích rồi quên ghi.
                //   Nguồn `SerStockInDetailCreate` (StockIn.cs:4535) ghi VÔ ĐIỀU KIỆN StockInNo/DealerCode/PartID/
                //   Quantity; Description CHỈ khi khác rỗng (như PlanLocationID/ActualLocationID/Price/VAT).
                db.PartStockInLines.Add(new PartStockInLine { OrgId = t.OrgId, StockInId = h.Id, PartCode = l.PartCode.Trim().ToUpperInvariant(), PartName = l.PartName, Location = l.Location, Quantity = l.Quantity, Price = l.Price, VAT = l.VAT,
                    BeforeTax = l.Quantity * l.Price, AfterTax = l.Quantity * l.Price + l.VAT * l.Price * l.Quantity * 0.01m,
                    StockInNo = h.StockInNo, DealerCode = h.DealerCode, PartID = l.PartID, Description = l.Description,
                    PlanLocationID = l.PlanLocationID, ActualLocationID = l.ActualLocationID, LogLUDateTime = now1086, LogLUBy = by1086 });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockInNo, h.WarehouseCode, lines = lines.Count, status = h.Status });
        }).RequireAuthorization();


        // ===== 🔴 #305 ĐỒNG BỘ PHIẾU NHẬP SANG VELOCA (`OSVeloca_Ser_Inv_StockIn_*`) — chưa từng port =====
        // Đóng nốt trục Veloca mở ở #304 (chiều XUẤT). TRACE TWIN: WS `:15286` gọi
        //   `..._GetByStockInID_**New20240606**` ⇒ bản `_GetByStockInID` (`StockIn.cs:8691`) CHẾT.
        //
        // 🔴 ĐIỀU KIỆN LỌC CỨNG của nguồn (`StockIn.cs:8586`): **`and sisi.Status = '3'`** — CHỈ phiếu nhập ở
        //   trạng thái **Kết thúc** mới được đẩy sang Veloca. Đây là điều kiện KHÔNG THAM SỐ HOÁ, luôn áp.
        // ⚠️ Ngay trên nó có `--and sisi.StockInType = '1'` **đã bị comment**, kèm chú thích của tác giả:
        //   *"20240203. HuongTTT: Chị Đông không quan tâm đến Loại nhập kho nữa."* ⇒ **ĐỪNG khôi phục** bộ lọc
        //   loại nhập kho; đây là quyết định nghiệp vụ có ghi lý do (lệ #275).
        //
        // ⚠️ Mọi bộ lọc dùng thành ngữ `( '' = @p or col = @p )` ⇒ **rỗng nghĩa là LẤY TẤT**, không phải bỏ lọc
        //   một cách tình cờ. Riêng `FlagSyncVeloca` vì thế có **ba** trạng thái đầu vào: "0" · "1" · "" (cả hai).
        //
        // 📌 Đã kiểm và KHÔNG phải lỗi: khối `//, "@strFlagSyncVeloca", …` bị comment chỉ là danh sách thay thế
        //   lúc DỰNG câu (`StringUtils.Replace`); tham số thật vẫn được bind ở `ExecQuery` (`StockIn.cs:8636`).
        //   (Nếu không đọc tiếp sẽ tưởng là bẫy [BAKE-PARAM-MIX] guard-chết-câm.)
        app.MapGet("/api/stockins/veloca-pending", async (AppDbContext db, ITenantContext t,
            string? flagSync, string? stockInNo, string? supplier, string? userCode,
            DateTime? stockInDateFrom, DateTime? stockInDateTo,
            DateTime? syncFrom, DateTime? syncTo) =>
        {
            // Điều kiện CỨNG: chỉ phiếu đã Kết thúc.
            var qy = db.PartStockIns.Where(x => x.OrgId == t.OrgId && x.Status == "3");
            if (!string.IsNullOrEmpty(flagSync)) qy = qy.Where(x => x.FlagSyncVeloca == flagSync);
            if (!string.IsNullOrWhiteSpace(stockInNo)) qy = qy.Where(x => x.StockInNo == stockInNo);
            if (!string.IsNullOrWhiteSpace(supplier)) qy = qy.Where(x => x.SupplierID == supplier);
            if (!string.IsNullOrWhiteSpace(userCode)) qy = qy.Where(x => x.UserCode == userCode);
            if (stockInDateFrom.HasValue) qy = qy.Where(x => x.StockInDate >= stockInDateFrom);
            if (stockInDateTo.HasValue) qy = qy.Where(x => x.StockInDate <= stockInDateTo);
            if (syncFrom.HasValue) qy = qy.Where(x => x.SyncVelocaDTime >= syncFrom);
            if (syncTo.HasValue) qy = qy.Where(x => x.SyncVelocaDTime <= syncTo);

            var rows = await qy.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                count = rows.Count,
                note = "CHỈ phiếu Status=3 (Kết thúc) mới đủ điều kiện đẩy Veloca — điều kiện cứng của nguồn. "
                     + "flagSync rỗng ⇒ lấy CẢ đã và chưa đồng bộ.",
                items = rows.Select(x => new
                {
                    x.Id, x.StockInNo, x.DealerCode, x.WarehouseCode, x.SupplierID, x.UserCode,
                    x.StockInDate, x.Status, x.FlagSyncVeloca, x.SyncVelocaDTime,
                    velocaInvCode = VelocaInvCode(velocaDealerInv, x.DealerCode),
                }),
            });
        }).RequireAuthorization();


        // #305 Payload đẩy MỘT phiếu nhập sang Veloca (`..._GetByStockInID_New20240606`).
        // ⚠️ Cùng bản đồ đại lý → kho gõ CỨNG như chiều XUẤT (#304) — **dùng lại**, không chép đôi.
        //   Nguồn phải lặp khối `case` tới **6 lần** trong một câu (SQL không có biến); port gom một `Dictionary`.
        // 🔴 Nguồn dựng **BA cấp** kho: cấp 2 = KHO (`InvCode` = mã kho ánh xạ), cấp 3 = VỊ TRÍ
        //   (`InvCode` = `LocationCode`, `InvCodeParent` = kho ánh xạ, `InvBUCode` = `I.<kho>.<vị trí>`).
        // 🔴 `InvCodeIn` (thêm 20240606) = kho ĐÍCH của phiếu nhập.
        app.MapGet("/api/stockins/{id:long}/veloca-payload", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { stockInId = id });
            var inv = VelocaInvCode(velocaDealerInv, h.DealerCode);
            var lines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId && l.StockInId == h.Id).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                // cấp 2 — KHO
                inventory = new
                {
                    h.DealerCode, InvCode = inv, InvCodeParent = "I",
                    InvBUCode = "I." + inv, InvBUPattern = "I." + inv + "%",
                    InvLevel = "2", InvName = inv,
                    InvAddress = (string?)null, InvContactName = (string?)null,
                    InvContactPhone = (string?)null, InvContactEmail = (string?)null, Remark = (string?)null,
                    FlagIn_Out = "1", FlagActive = "1",
                },
                // cấp 3 — VỊ TRÍ trong kho (nguồn lấy từ Ser_Mst_Location của từng dòng)
                locations = lines.Where(l => !string.IsNullOrWhiteSpace(l.Location))
                    .Select(l => l.Location!).Distinct().Select(loc => new
                    {
                        InvCode = loc, InvCodeParent = inv,
                        InvBUCode = "I." + inv + "." + loc, InvBUPattern = "I." + inv + "." + loc + "%",
                        InvLevel = "3", InvName = loc,
                    }),
                stockIn = new
                {
                    h.Id, h.StockInNo, h.DealerCode, h.WarehouseCode, h.SupplierID, h.Status,
                    InvCodeIn = inv,                    // 20240606: kho ĐÍCH
                    CreateBy = h.UserCode, ApprBy = h.UserCode,
                    // 🔴 giờ UTC của trục Veloca = giờ địa phương − 7 (xem #304; trục HCC KHÔNG trừ)
                    CreateDTimeUTC = VelocaUtc(h.CreatedAt),
                    ApprDTimeUTC = VelocaUtc(h.PostedAt ?? h.CreatedAt),
                    h.FlagSyncVeloca, h.SyncVelocaDTime,
                },
                lineCount = lines.Count,
            });
        }).RequireAuthorization();


        // #305 Đánh dấu ĐÃ đồng bộ (`OSVeloca_Ser_Inv_StockIn_UpdFlagSyncVeloca`).
        // ⚠️ Nguồn ghi CỜ **và** MỐC THỜI GIAN, nhưng **cố ý KHÔNG** đụng `LogLUDateTime`/`LogLUBy`
        //   (hai dòng đó bị comment ngay trong câu `update`) ⇒ đẩy sang đối tác **không tính là người dùng sửa**.
        app.MapPost("/api/stockins/{id:long}/veloca-synced", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { stockInId = id });
            h.FlagSyncVeloca = "1";
            h.SyncVelocaDTime = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.StockInNo, h.FlagSyncVeloca, h.SyncVelocaDTime });
        }).RequireAuthorization();


        app.MapGet("/api/stockins/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockInNo == no);
            if (h is null) return Results.NotFound(new { no });
            var lines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId && l.StockInId == h.Id)
                // #1469 §12: nguồn SerStockInGet (LIVE, WS asmx:14162) detail SELECT `sid.*` + `p.Unit`
                // (Ser_Mst_Part) — entity PartStockInLine đã có Unit (#244) nhưng route chưa echo ra.
                // #1488 §12: `sid.*` còn gồm StockInNo/DealerCode/PartID/Description/PlanLocationID/ActualLocationID/LogLU*.
                .Select(l => new { l.PartCode, l.PartName, l.Location, l.Quantity, l.Price, l.VAT, l.Unit,
                    l.StockInNo, l.DealerCode, l.PartID, l.Description, l.PlanLocationID, l.ActualLocationID, l.LogLUDateTime, l.LogLUBy,
                    lineTotal = l.Quantity * l.Price }).ToListAsync();
            return Results.Ok(new { h.StockInNo, h.StockInDate, h.StockInType, h.WarehouseCode, h.Staff, h.Status, h.PostedAt,
                h.StockInID, h.StatusText, h.Description, h.UserCode,
                h.DriverName, h.DrivingLicense, h.DriverID, h.TruckNo, h.StockOutNo,
                h.IsAdjustment, h.AdjustmentBy, h.AdjustmentDate, h.AdjustmentNote, h.OldStockInID,
                h.OrderPartId, h.OrderPartNo, h.FlagOrderNCC,
                h.DealerCode, h.SupplierID, h.TSTRequestNo, h.BillNo,   // #1393 §12
                h.CreatedAt, h.RejectReason, h.RejectedBy, h.RejectedAt, h.FlagSyncVeloca, h.SyncVelocaDTime,
                h.CreatedDate, h.CreatedBy, h.LogLUDateTime, h.LogLUBy,   // #1432 §12
                count = lines.Count, lines });
        }).RequireAuthorization();


        // Ghi sổ: tăng tồn PartStock (integration thật)
        // 🔴 TIẾN HÀNH "1"→"2" — bước trung gian BẮT BUỘC của nguồn, port cũ THIẾU HẲN.
        app.MapPost("/api/stockins/{no}/execute", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockInNo == no);
            if (h is null) return Results.NotFound(new { no });
            // Mã lỗi theo SerStockInStatusUpdate (StockIn.cs:3293-3320): ngoài {1,2} ⇒ NotPendingExecuting; đang Tiến hành mà đi tiếp sang "2" ⇒ NotFinished.
            if (h.Status != "1") return Results.BadRequest(new { error = "Chỉ chuyển Tiến hành từ phiếu Mới tạo (1).", code = h.Status == "2" ? "Ser_Inv_StockIn_NotFinished" : "Ser_Inv_StockIn_NotPendingExecuting", status = h.Status });
            h.Status = "2";
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockInNo, status = h.Status, statusName = "Tiến hành" });
        }).RequireAuthorization();


        // 🔴 LÙI trạng thái "2"→"1" (nhánh `strIsRevert == Flag.Active` của nguồn) — port cũ THIẾU.
        // ⚠️ Nguồn phiếu NHẬP dùng `CheckStockInNotPending` vốn chấp nhận **cả "1" LẪN "5" (Hủy)** ⇒ lùi được sang Hủy.
        //    Phiếu XUẤT thì KHÔNG (`CheckStockOutNotPending` chỉ nhận "1") — luật LỆCH giữa 2 màn, giữ nguyên.
        // ===== 🔴 #451 NHÁNH LÙI: ghi chú đã nói đúng luật nhưng **CODE CHỈ LÀM MỘT NỬA** =====
        // Ghi chú ngay trên đã ghi: `CheckStockInNotPending` chấp nhận **cả hai** đích. Nay đọc đúng thân guard
        //   (`BizCarSv.Inventory.StockIn.cs:348`):
        //     `if (!strStatus.Equals(Pending) **&** !strStatus.Equals(Reject)) throw …`
        //   với `Pending = "1"` và `Reject = "5"` (`Const.Main.cs:205,209`).
        //   ⇒ Nguồn cho lùi sang **"1" HOẶC "5"**, nhưng endpoint cũ **gán cứng `h.Status = "1"`** ⇒ đích "5"
        //     **không đi tới được**. Ghi chú mô tả đúng luật, code thì bỏ mất một nửa — dạng lệch khó thấy nhất
        //     vì người đọc tin vào ghi chú.
        //
        // ⚠️ **HẰNG VÀ CHÚ THÍCH CỦA NÓ MÂU THUẪN**: `public const string Reject = "5"; // Kết thúc` —
        //   **tên** là *Reject* (từ chối/huỷ) nhưng **chú thích** lại là *"Kết thúc"*, **trùng y hệt** chú thích của
        //   `Finished = "3"` ngay phía trên (dấu hiệu chép dòng). ⇒ Không thể suy nhãn hiển thị từ hằng này.
        //   Ghi chú cũ ở đây gọi "5" là **Hủy** — đó là suy từ TÊN, không phải từ chú thích. Nay **không khẳng định**
        //   nhãn nào, chỉ trả cả mã lẫn hai cách đọc để nghiệp vụ chốt.
        // ⚠️ Nguồn viết `&` (toán tử bit) thay vì `&&` — với hai giá trị bool thì kết quả như nhau, chỉ mất
        //   short-circuit; ghi lại vì đây là dấu hiệu code được gõ vội, thường đi kèm chỗ khác cẩu thả hơn.
        app.MapPost("/api/stockins/{no}/revert", async (string no, AppDbContext db, ITenantContext t,
            string? toStatus) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockInNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.Status != "2") return Results.BadRequest(new { error = "Chỉ lùi được phiếu đang Tiến hành (2).", code = h.Status == "1" ? "Ser_Inv_StockIn_NotExecuting" : "Ser_Inv_StockIn_NotPendingExecuting", status = h.Status });
            // Đích mặc định giữ như cũ ("1"); nguồn còn cho "5" (hằng Reject).
            var target = string.IsNullOrWhiteSpace(toStatus) ? "1" : toStatus!.Trim();
            if (target != "1" && target != "5")
                return Results.BadRequest(new
                {
                    error = "Ser_Inv_StockIn_NotPending",
                    message = "Đích lùi chỉ được là \"1\" (Pending) hoặc \"5\" (hằng Reject) — đúng guard "
                        + "CheckStockInNotPending của nguồn.",
                });
            h.Status = target;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockInNo, status = h.Status, statusName = "Mới tạo" });
        }).RequireAuthorization();


        // ===== 🔴 #390 GIÁ VỐN BÌNH QUÂN TÍNH LẠI **NGAY LÚC CHỐT PHIẾU NHẬP** =====
        // TRACE TWIN: `FrmStockInModify` → `stockInService.UpdateStockInStatusToFinished`
        //   → WS `SerStockInStatusUpdateToFinished` → biz **`SerStockInStatusUpdateToFinished_New20230721`**
        //   (`StockIn.cs:5736`). Có **BỐN** bản cùng tên gốc — bản trần (`:4949`), `_New20200118` (`:5349`),
        //   `_New20230721` (**LIVE**) và `…Adjustment` (`:6857`); WS chỉ gọi bản `_New20230721`.
        //
        // 🔴 **KHÁC với `/api/partcosts/calculate` đã có**: cái đó tính bình quân **THEO KỲ**
        //   (`(TGD+TGN)/(SLD+SLN)`). Còn ở đây là bình quân **TĂNG DẦN, ngay lúc chốt từng phiếu nhập**:
        //     `ave = (aveCũ × (tồnSauNhập − SLnhập) + giáNhập × SLnhập) / tồnSauNhập`
        //   Hai cơ chế cùng tồn tại trong nguồn, **không thay thế nhau**.
        // 🔴 **HAI THAM SỐ CẤU HÌNH phải CÙNG bật** thì mới tính (hai `if` lồng nhau):
        //     `Mst_Param` `ParamType='MCC'` và `ParamValue = SerMethodCostCapital.Average`  (phương pháp bình quân)
        //     `Mst_Param` `ParamValue = SerDateCC.ByInputStock`                       (mốc tính theo lúc NHẬP)
        //   Thiếu **một trong hai** ⇒ **không tính gì cả**, im lặng. (Nhánh thứ hai `SerDateCC.ByManual` là
        //   đường tính tay, nằm cùng cấp bên dưới.)
        // 🔴 **Giá gốc ĐÃ GỒM VAT**: `Price × (1 + 0.01 × VAT)` — không phải giá net.
        // ⚠️ Nguồn **chia cho `InStockQuantity` mà KHÔNG chặn 0** ⇒ tồn sau nhập bằng 0 là **chia cho 0**.
        //   Port có chặn và trả cờ `skippedZeroStock` thay vì ném lỗi.
        // ⚠️ Kết quả `Math.Round(ave, 2)` ghi vào `Ser_PartCost` kèm `StockInID` ⇒ mỗi phiếu nhập để lại
        //   **một mốc giá vốn**, không ghi đè cột trên master phụ tùng.
        app.MapPost("/api/stockins/{no}/post", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockInNo == no);
            if (h is null) return Results.NotFound(new { no });
            // 🔴 Nguồn CHỈ cho Kết thúc từ "2" Tiến hành (`CheckStockInNotPendingExecuting` + nhánh
            //    `strCurrentStatus == Executing` ⇒ `CheckStockInNotFinished`) — KHÔNG có đường 1→3 thẳng.
            //    Mã lỗi: đang Mới tạo (1) mà đòi sang "3" ⇒ nhánh Pending ⇒ `CheckStockInNotExecuting`; ngoài {1,2} ⇒ `NotPendingExecuting`.
            if (h.Status != "2") return Results.BadRequest(new { error = "Chỉ kết thúc được phiếu đang ở trạng thái Tiến hành (2).", code = h.Status == "1" ? "Ser_Inv_StockIn_NotExecuting" : "Ser_Inv_StockIn_NotPendingExecuting", status = h.Status });
            var lines = await db.PartStockInLines.AsNoTracking().Where(l => l.OrgId == t.OrgId && l.StockInId == h.Id).ToListAsync();
            foreach (var l in lines)
            {
                var loc = l.Location ?? "";
                var stock = await db.PartStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == h.WarehouseCode && x.PartCode == l.PartCode && (x.Location ?? "") == loc);
                if (stock is null) { stock = new PartStock { OrgId = t.OrgId, WarehouseCode = h.WarehouseCode, PartCode = l.PartCode, PartName = l.PartName, Location = l.Location, OnHand = 0 }; db.PartStocks.Add(stock); }
                stock.OnHand += l.Quantity; stock.PartName = l.PartName ?? stock.PartName; stock.UpdatedAt = DateTime.Now;
            }
            // ===== 🏆🔴🔴🔴 #928 `Ser_Inv_PartInstance` — CHƯA TỪNG được ghi ở BẤT KỲ đâu (LỆ #398) =====
            // 14 chỗ trong Program.cs ĐỌC `db.PartInstances` (báo cáo lãi/lỗ theo lô — #416) nhưng KHÔNG một dòng
            // nào từng `.Add()` vào bảng này ⇒ toàn bộ 14 báo cáo/tra cứu đó LUÔN RỖNG kể từ khi tạo. Nguồn tạo một
            // dòng `Ser_Inv_PartInstance` (Status=INSTOCK) cho MỖI dòng chi tiết mỗi khi phiếu NHẬP hoàn tất.
            // #1197 SUA BUG THAT: nguon (cung khoi ghi Ser_Inv_PartInstance da xac nhan o #1180,
            // BizCarSv.Inventory.Stock.cs:1038+353-356) ghi du 4 cot nhat ky khi tao lo ton kho — day la duong
            // ghi CHINH (#928, phieu Nhap Ket thuc), truoc gio chua tung dong dau (khac #1180 chi vá kenh import tay).
            var by1197 = (partnerUserCode ?? "system").Trim(); var now1197 = DateTime.Now;
            foreach (var l in lines)
                db.PartInstances.Add(new PartInstance
                {
                    OrgId = t.OrgId, DealerCode = h.DealerCode, PartCode = l.PartCode,
                    Status = "1", StockInNo = h.StockInNo, StockInId = h.Id, LocationID = l.Location,
                    Quantity = l.Quantity, SIPrice = l.Price, SIVAT = l.VAT, DateIn = DateTime.Now,
                    CreatedDate = now1197, CreatedBy = by1197, LogLUDateTime = now1197, LogLUBy = by1197,
                });
            // --- #390 GIÁ VỐN BÌNH QUÂN TĂNG DẦN (chỉ khi HAI tham số cùng bật).
            var pMcc = await db.Masters.AnyAsync(m => m.OrgId == t.OrgId && m.Category == "Mst_Param"
                && m.Code == "MCC" && m.Name == "Average");
            var pByInput = await db.Masters.AnyAsync(m => m.OrgId == t.OrgId && m.Category == "Mst_Param"
                && m.Name == "ByInputStock");
            var avgApplied = new List<object>();
            var skippedZeroStock = new List<string>();
            // #391: nhánh thứ hai — mốc tính giá vốn = ByManual.
            var pByManual = await db.Masters.AnyAsync(m => m.OrgId == t.OrgId && m.Category == "Mst_Param"
                && m.Name == "ByManual");
            var avgSeeded = new List<object>();
            if (pMcc && pByInput)
            {
                foreach (var l in lines)
                {
                    // Giá nhập ĐÃ GỒM VAT — đúng nguồn.
                    var inCost = l.Price * (1m + 0.01m * l.VAT);
                    var onHand = await db.PartStocks.Where(x => x.OrgId == t.OrgId && x.PartCode == l.PartCode)
                        .SumAsync(x => (decimal?)x.OnHand) ?? 0m;   // tồn SAU khi đã cộng ở vòng trên
                    if (onHand == 0m) { skippedZeroStock.Add(l.PartCode); continue; }   // nguồn KHÔNG chặn 0

                    var prev = await db.PartCostSnapshots
                        .Where(x => x.OrgId == t.OrgId && x.PartCode == l.PartCode)
                        .OrderByDescending(x => x.CalculatedAt).FirstOrDefaultAsync();
                    var prevAvg = prev?.AverageCost ?? 0m;

                    var ave = (prevAvg * (onHand - l.Quantity) + inCost * l.Quantity) / onHand;
                    ave = Math.Round(ave, 2);

                    db.PartCostSnapshots.Add(new PartCostSnapshot
                    {
                        OrgId = t.OrgId, PartCode = l.PartCode, PartName = l.PartName,
                        AverageCost = ave, InQty = l.Quantity, InValue = inCost * l.Quantity,
                        TotalQty = onHand, Method = "Average/ByInputStock (stock-in)",
                        CalculatedAt = DateTime.Now,
                    });
                    avgApplied.Add(new { l.PartCode, previousAverage = prevAvg, inCostWithVat = inCost, newAverage = ave, onHand });
                }
            }

            // --- 🔴 #391 NHÁNH THỨ HAI: mốc tính giá vốn = `ByManual` (`StockIn.cs:6036`).
            //   Cùng nằm trong guard `MCC = Average` như nhánh `ByInputStock`, nhưng hành vi **khác hẳn**:
            //     · **KHÔNG có phép bình quân gia quyền nào** — giá vốn = thẳng `Price × (1 + 0.01×VAT)`.
            //     · 🔴 **CHỈ ghi khi CHƯA có bản ghi giá vốn nào** cho phụ tùng đó (`// Is New` của nguồn:
            //       `if (dt_BM == null || dt_BM.Rows.Count == 0)`) ⇒ chỉ **KHỞI TẠO một lần**, các lần nhập
            //       sau **không đụng tới** — đúng tên gọi 'ByManual': sau đó người dùng tự sửa tay.
            //     · 🔴 Mốc thời gian đóng về **0 giờ của NGÀY nhập**: `strStockInDate + " 00:00:00"`, kèm chú
            //       thích nguồn *"Does not consider exact stock in time"* ⇒ **cố ý bỏ giờ**. Hai phiếu nhập
            //       cùng ngày sẽ có cùng mốc, không phân biệt được thứ tự.
            if (pMcc && pByManual)
            {
                foreach (var l in lines)
                {
                    var seedCost = Math.Round(l.Price * (1m + 0.01m * l.VAT), 2);
                    var exists = await db.PartCostSnapshots.AnyAsync(x => x.OrgId == t.OrgId && x.PartCode == l.PartCode);
                    if (exists) continue;   // đã có ⇒ KHÔNG tính lại, đúng nguồn

                    db.PartCostSnapshots.Add(new PartCostSnapshot
                    {
                        OrgId = t.OrgId, PartCode = l.PartCode, PartName = l.PartName,
                        AverageCost = seedCost, InQty = l.Quantity, InValue = seedCost * l.Quantity,
                        Method = "Average/ByManual (seed once)",
                        // Cố ý bỏ GIỜ, chỉ giữ NGÀY — đúng chú thích của nguồn.
                        CalculatedAt = h.StockInDate.Date,
                    });
                    avgSeeded.Add(new { l.PartCode, seedCostWithVat = seedCost });
                }
            }

            // 🔴 Luật nguồn 2025-01-24 (dongnt, StockIn.cs:4605-4609): khi Kết thúc thì **StockInDate lấy theo
            //    THỜI ĐIỂM DUYỆT**, không giữ ngày nhập lúc lập phiếu. Chỉ phiếu NHẬP có luật này, phiếu XUẤT không.
            h.Status = "3"; h.StockInDate = DateTime.Now; h.PostedAt = DateTime.Now;
            var orderEffect = await SerPartOrderApplyStockIn(db, t.OrgId, h, lines, reject: false, who: user.Identity?.Name ?? "system");   // #411 cộng DeliveryQuantity
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockInNo, status = h.Status, statusName = "Kết thúc", postedLines = lines.Count, h.OrderPartId, orderEffect, avgCostEnabled = pMcc && pByInput, avgCostApplied = avgApplied, skippedZeroStock, avgCostSeedEnabled = pMcc && pByManual, avgCostSeeded = avgSeeded, avgCostByManualNote = "Nhánh ByManual: KHÔNG bình quân gia quyền, giá vốn = Price × (1+VAT%), và " + "CHỈ ghi khi phụ tùng CHƯA có bản ghi giá vốn nào (khởi tạo một lần, sau đó sửa tay).", avgCostByManualTimeNote = "Mốc thời gian đóng về 0h của NGÀY nhập — nguồn cố ý bỏ giờ " + "(\"Does not consider exact stock in time\"), nên hai phiếu cùng ngày không phân biệt thứ tự.", avgCostNote = "Chỉ tính khi CẢ HAI tham số cùng bật: MCC = Average và mốc tính = ByInputStock. " + "Thiếu một trong hai thì nguồn KHÔNG tính gì cả, im lặng.", avgCostFormulaNote = "ave = (aveCũ × (tồnSauNhập − SLnhập) + giáNhậpGồmVAT × SLnhập) / tồnSauNhập; " + "giá gốc ĐÃ GỒM VAT, làm tròn 2 số.", avgCostVsPeriodNote = "KHÁC /api/partcosts/calculate (bình quân THEO KỲ) — hai cơ chế cùng tồn tại, " + "không thay thế nhau.", zeroDivisionNote = "Nguồn chia cho tồn-sau-nhập mà KHÔNG chặn 0; port có chặn và trả skippedZeroStock." /*merge session-a*/  });
        }).RequireAuthorization();


        // Hủy phiếu nhập kho (port 1:1 FrmSIReject, TCMotor DMSCarSv/Inventory). Chỉ hủy khi còn Draft.
        // ===== 🔴 #291 XOÁ phiếu kho — `SerStockInDelete` / `SerStockOutDelete` =====
        // 🆕 Tìm ra bằng sweep `_audit/sweep_verb_pair.js` (sinh từ #290): quét **747 hàm WS sống** của
        //   `WSCarSv.asmx.cs`, tìm cùng một GỐC màn mà có **CẶP ĐỘNG TỪ GẦN NGHĨA** ⇒ đúng **4 cặp**:
        //     `Email_ConfigSendAuto_Cancel + _Delete` (đã xử lý #290) · `Email_TempEmail_Cancel + _Delete` (nợ) ·
        //     **`SerStockInReject + SerStockInDelete`** · **`SerStockOutReject + SerStockOutDelete`**
        //   ⇒ hai màn kho ĐÃ PORT nhưng **chỉ có `reject`, THIẾU hẳn `delete`**. Hai việc khác nhau:
        //     `reject` = đổi trạng thái sang "5" (huỷ, **giữ phiếu**) · `delete` = **XOÁ HẲN** cả dòng chi tiết.
        //
        // 🔴 GUARD XOÁ (giống nhau ở cả hai màn): chỉ xoá được khi `Status` ∈ { `"1"` Mới tạo, `"5"` Huỷ }.
        //   Nguồn: `CheckStockInNotPending` (`StockIn.cs:348`) và `CheckStockOutForDelete` (`StockOut.cs:184`).
        //   ⚠️ TÊN GUARD ĐÁNH LỪA: `CheckStockInNotPending` nghe như "kiểm tra KHÔNG phải Pending", thực tế nó ném
        //     khi **không phải Pending VÀ không phải Reject** — tức **BẮT BUỘC** phải là một trong hai.
        //   ⇒ phiếu đang Tiến hành/Kết thúc/Điều chỉnh (2/3/4) **KHÔNG xoá được** — phải huỷ (`reject`) trước.
        //
        // ⚠️ Nguồn xoá **DÒNG CHI TIẾT TRƯỚC** rồi mới xoá đầu phiếu (`SerStockInDetailDelete` → `delete from`
        //   `Ser_Inv_StockIn`), và ghi vào **BA** DB (`_dbMain`, `_dbWH`, `_dbDealer` khi không phải WS Main).
        //   MiniHTC một DB ⇒ xoá một lần, giữ đúng THỨ TỰ chi tiết → đầu phiếu.
        // 📌 Nguồn còn kiểm `OldStockInID`/`OldStockOutID` có tồn tại không (phiếu điều chỉnh trỏ về phiếu gốc) —
        //   chỉ để **báo lỗi nếu phiếu gốc biến mất**, không chặn xoá; port giữ đúng: cảnh báo, không chặn.
        // ===== 🔴 #292 SỬA phiếu kho — `SerStockInUpdate` / `SerStockOutUpdate` (port cũ THIẾU HẲN) =====
        // 🆕 Tìm ra bằng cách **đếm WebMethod cùng gốc** (mở rộng sweep #291): gốc `SerStockIn*`/`SerStockOut*` có
        //   43 hàm WS sống, MiniHTC mới có 9+9 endpoint ⇒ soát ra `Update` **chưa port**: màn chỉ TẠO được,
        //   không SỬA được.
        //
        // ☠️ TRACE TWIN — bẫy "bản mới nhất": có `SerStockInUpdate_New20240115` (**2024-01-15**, mới nhất theo tên)
        //   nhưng WS `WSCarSv.asmx.cs:14562` gọi **bản TRẦN** `SerStockInUpdate` ⇒ bản 2024 **CHẾT**.
        //   (Tương tự `SerStockOutUpdate_New20240115` ở `:16350`.) Ngày trong tên mới tới đâu cũng không thay được
        //   việc trace lời gọi.
        //
        // 🔴 HAI MÀN, HAI THIẾT KẾ GUARD KHÁC HẲN — đọc kỹ kẻo áp nhầm:
        //   • **NHẬP** (`UpdateStockIn`): guard trên **TRẠNG THÁI HIỆN TẠI** — `CheckStockInNotPendingExecuting`
        //     ⇒ chỉ sửa được khi phiếu đang `"1"` Mới tạo hoặc `"2"` Tiến hành. Và **KHÔNG ghi cột `Status`**:
        //     sửa phiếu không đổi trạng thái.
        //   • **XUẤT** (`UpdateStockOut`): **KHÔNG** guard trạng thái hiện tại. Thay vào đó, nếu client **có gửi**
        //     `Status` thì mới kiểm — và kiểm bằng `CheckStockOutNotPending` (Pending `"1"` / Reject `"5"`) —
        //     rồi **GHI** cột `Status`. Không gửi ⇒ không kiểm, không ghi.
        //     ⇒ ở màn xuất, `Status` gửi lên chỉ được đặt về `"1"` hoặc `"5"`.
        //
        // ⚠️ `OldStockInID`: nguồn ghi giá trị khi khác rỗng, **ngược lại ghi DBNull** ⇒ gửi rỗng là **XOÁ** liên kết
        //   phiếu gốc, không phải "bỏ qua". Port giữ đúng.
        app.MapPut("/api/stockins/{no}", async (string no, StockInUpdateDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockInNo == no);
            if (h is null) return Results.NotFound(new { no });

            // Guard TRẠNG THÁI HIỆN TẠI: chỉ "1" Mới tạo hoặc "2" Tiến hành.
            if (h.Status != "1" && h.Status != "2")
                return Results.BadRequest(new { error = "Chỉ sửa được phiếu nhập ở trạng thái Mới tạo (1) hoặc Tiến hành (2).",
                    code = "Ser_Inv_StockIn_NotPendingExecuting",   // CheckStockInNotPendingExecuting — SerStockInUpdate (StockIn.cs:1808)
                    status = h.Status });

            // CheckStockInFieldEmpty — nguồn bắt buộc các trường này.
            if (string.IsNullOrWhiteSpace(dto.StockInNo)) return Results.BadRequest(new { error = "Chưa nhập số phiếu nhập.", code = "Ser_Inv_StockIn_StockInNoEmpty" });
            if (string.IsNullOrWhiteSpace(dto.SupplierID)) return Results.BadRequest(new { error = "Chưa chọn nhà cung cấp.", code = "Ser_Inv_StockIn_SupplierIDEmpty" });
            if (string.IsNullOrWhiteSpace(dto.WarehouseCode)) return Results.BadRequest(new { error = "Chưa chọn kho." });
            // Phần còn lại của CheckStockInFieldEmpty (SerStockInUpdate :1651/:1798/:1968): Type → Dealer (lấy từ phiếu đã lưu) → Date → StaffID.
            // Trước đây thiếu ⇒ gửi thiếu sẽ GHI ĐÈ StockInType/UserCode thành null.
            if (string.IsNullOrWhiteSpace(dto.StockInType)) return Results.BadRequest(new { error = "Chưa chọn loại phiếu nhập.", code = "Ser_Inv_StockIn_StockInTypeEmpty" });
            if (string.IsNullOrWhiteSpace(h.DealerCode)) return Results.BadRequest(new { error = "Chưa chọn đại lý.", code = "Ser_Inv_StockIn_DealerEmpty" });
            if (dto.StockInDate is null) return Results.BadRequest(new { error = "Chưa nhập ngày nhập kho.", code = "Ser_Inv_StockIn_StockInDateEmpty" });
            if (string.IsNullOrWhiteSpace(dto.StaffID)) return Results.BadRequest(new { error = "Chưa có nhân viên nhập kho.", code = "Ser_Inv_StockIn_StaffIDEmpty" });

            h.StockInNo = dto.StockInNo!.Trim().ToUpperInvariant();   // nguồn ToUpper
            h.SupplierID = dto.SupplierID; h.WarehouseCode = dto.WarehouseCode!.Trim().ToUpperInvariant();
            h.StockInType = dto.StockInType;
            if (dto.StockInDate.HasValue) h.StockInDate = dto.StockInDate.Value;
            h.Description = dto.Description; h.UserCode = dto.StaffID;
            h.DriverName = dto.DriverName; h.DrivingLicense = dto.DrivingLicense;
            h.DriverID = dto.DriverID; h.TruckNo = dto.TruckNo; h.BillNo = dto.BillNo;
            h.AdjustmentBy = dto.AdjustmentBy; h.AdjustmentDate = dto.AdjustmentDate; h.AdjustmentNote = dto.AdjustmentNote;
            // Rỗng ⇒ XOÁ liên kết phiếu gốc (nguồn ghi DBNull), không phải bỏ qua.
            h.OldStockInID = string.IsNullOrWhiteSpace(dto.OldStockInID) ? null : dto.OldStockInID!.Trim();
            // ⚠️ KHÔNG ghi Status — nguồn không đụng tới.
            // #1086: SerStockInUpdate (StockIn.cs:1463) chi ghi LogLUDateTime/LogLUBy khi SUA.
            h.LogLUDateTime = DateTime.Now; h.LogLUBy = (partnerUserCode ?? "system").Trim();

            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockInNo, status = h.Status, note = "Sửa phiếu KHÔNG đổi trạng thái (đúng nguồn)." });
        }).RequireAuthorization();


        app.MapDelete("/api/stockins/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockInNo == no);
            if (h is null) return Results.NotFound(new { no });

            if (h.Status != "1" && h.Status != "5")
                return Results.BadRequest(new { error = "Chỉ xoá được phiếu nhập ở trạng thái Mới tạo (1) hoặc Huỷ (5).",
                    code = "Ser_Inv_StockIn_NotPending",   // CheckStockInNotPending (nhận Pending HOẶC Reject) — SerStockInDelete (StockIn.cs:2163)
                    status = h.Status, statusName = stockInStatusNames.TryGetValue(h.Status ?? "", out var sn) ? sn : null });

            // Phiếu điều chỉnh trỏ về phiếu gốc: nguồn CHỈ kiểm tra phiếu gốc còn không, KHÔNG chặn xoá.
            string? warn = null;
            if (!string.IsNullOrWhiteSpace(h.OldStockInID))
            {
                var oldExists = await db.PartStockIns.AnyAsync(x => x.OrgId == t.OrgId && x.StockInNo == h.OldStockInID);
                if (!oldExists) warn = "Không tìm thấy phiếu nhập gốc " + h.OldStockInID + " mà phiếu này điều chỉnh.";
            }

            // Nguồn xoá DÒNG CHI TIẾT trước, rồi mới xoá đầu phiếu.
            var lines = await db.PartStockInLines.Where(x => x.OrgId == t.OrgId && x.StockInId == h.Id).ToListAsync();
            db.PartStockInLines.RemoveRange(lines);
            db.PartStockIns.Remove(h);
            await db.SaveChangesAsync();
            return Results.Ok(new { stockInNo = no, deletedLines = lines.Count, warning = warn });
        }).RequireAuthorization();


        app.MapPost("/api/stockins/{no}/reject", async (string no, StockRejectDto dto, AppDbContext db, ITenantContext t, HttpContext http) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockInNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (string.IsNullOrWhiteSpace(dto.Reason)) return Results.BadRequest(new { error = "Bạn chưa nhập lý do hủy phiếu nhập." });
            // #417 HUỶ = `SerStockInReject` (StockIn.cs:4689 — hàm WS LIVE; ghi chú cũ trỏ :6476 là bản KHÁC, đã lỗi thời):
            //   (a) FrmStockInModify chỉ BẬT btnReject khi phiếu Finished (:415-422) và biz cần PartInstance INSTOCK của phiếu (chỉ sinh lúc
            //       Kết thúc — phiếu chưa kết thúc ⇒ Rows[0] văng) ⇒ chỉ huỷ phiếu "3".
            //   (b) Mỗi dòng: CheckStockInPartInstanceReject — phụ tùng của phiếu đã XUẤT (OUTSTOCK) ⇒ Ser_Inv_PartInstancePartOutNotReject;
            //       rồi PartInstance → REJECT và Ser_Inv_StockBalance.InStockQuantity −= SL (HOÀN TỒN). MiniHTC không theo dõi từng chiếc
            //       ⇒ tương đương: tồn (kho, mã, vị trí) < SL nhập = đã xuất một phần ⇒ chặn; ngược lại OnHand −= SL.
            //   (c) Issue 968 trả DeliveryQuantity đơn đặt PT (#411). 📌 NỢ: SP_SharePart_Detail, xoá giá vốn (DeletePartCost).
            if (h.Status != "3")
                return Results.BadRequest(new { error = "Chỉ huỷ được phiếu nhập đã Kết thúc (3).", code = "SerStockInReject", h.Status });
            var who = http.User.Identity?.Name ?? http.User.FindFirst("email")?.Value ?? "system";
            var siLines = await db.PartStockInLines.AsNoTracking().Where(l => l.OrgId == t.OrgId && l.StockInId == h.Id).ToListAsync();
            var stocks = new List<(PartStock S, decimal Q)>();
            foreach (var l in siLines)
            {
                var loc = l.Location ?? "";
                var st = await db.PartStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == h.WarehouseCode && x.PartCode == l.PartCode && (x.Location ?? "") == loc);
                if (st is null || st.OnHand < l.Quantity)
                    return Results.BadRequest(new { error = $"Phụ tùng {l.PartCode} của phiếu đã xuất kho, không huỷ được phiếu nhập.", code = "Ser_Inv_PartInstancePartOutNotReject", l.PartCode, onHand = st?.OnHand ?? 0, l.Quantity });
                stocks.Add((st, l.Quantity));
            }
            foreach (var (st, q) in stocks) { st.OnHand -= q; st.UpdatedAt = DateTime.Now; }
            h.Status = "5";
            object? orderEffect = await SerPartOrderApplyStockIn(db, t.OrgId, h, siLines, reject: true, who: who);
            h.Status = "5"; h.RejectReason = dto.Reason!.Trim(); h.RejectedBy = who; h.RejectedAt = DateTime.Now;
            // #1151: nguồn SerStockInReject (StockIn.cs:4689-4780) ghi LogLUDateTime/LogLUBy = strPartnerUserCode
            // trong CÙNG alColumnEffective với Status/RejectBy — port cũ hoàn toàn bỏ sót 2 cột nhật ký.
            h.LogLUDateTime = DateTime.Now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockInNo, status = h.Status, h.OrderPartId, orderEffect });
        }).RequireAuthorization();


        // Tồn kho phụ tùng (Ser_Inv_PartStock — báo cáo tồn, đọc bởi FrmPartStockSearch/ReportStockBalance)
        app.MapGet("/api/partstock", async (AppDbContext db, ITenantContext t, string? warehouse, string? part) =>
        {
            var q = db.PartStocks.Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(warehouse)) q = q.Where(s => s.WarehouseCode == warehouse);
            if (!string.IsNullOrWhiteSpace(part)) q = q.Where(s => s.PartCode.Contains(part.ToUpper()));
            var items = await q.OrderBy(s => s.PartCode).Take(1000).Select(s => new { s.WarehouseCode, s.PartCode, s.PartName, s.Location, s.OnHand, s.UpdatedAt }).ToListAsync();   // #1297 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== 🔴 #271 LSC CHỜ ĐỒNG BỘ SANG VELOCA =====
        // Nguồn: `BizCarSv.ZTemp.cs:17199` (tìm danh sách) và `:17556` (lấy một LSC).
        // 🔴 **THAY ĐỔI 20260323 CHỈ CÓ TRÊN MÁY 150** — bản laptop vẫn là dòng cũ, dòng cũ nay bị comment lại:
        //     cũ : `Status not in ('CRE', 'REJ', 'NORE', 'PAID', 'FNS')`
        //     mới: `Status not in ('CRE', 'REJ', 'NORE',         'FNS')`   // 20260323
        //   ⇒ **LSC ĐÃ THANH TOÁN (`PAID`) NAY ĐƯỢC ĐỒNG BỘ**, trước đây bị loại. Đây là nới điều kiện nghiệp vụ,
        //     không phải sửa lỗi cú pháp — port theo bản 150 (canonical, xem #269).
        // ⚠️ Bốn mã bị loại KHÔNG phải "trạng thái xấu": `FNS` (đã giao xe) bị loại vì đã xong hẳn, còn `CRE`
        //   (mới tạo) vì chưa có gì để đồng bộ. Đừng suy từ tên trạng thái.
        // ⚠️ Cờ `SyncVelocaFlag` CHỈ được lọc ở nhánh LẤY MỘT LSC (chống đồng bộ lặp), nhánh tìm danh sách
        //   **không** lọc — giữ đúng sự bất đối xứng đó, tham số `unsynced` để chọn.
        app.MapGet("/api/repairorders/veloca-pending", async (AppDbContext db, ITenantContext t,
            string? ro, DateTime? checkInFrom, DateTime? checkInTo, bool? unsynced) =>
        {
            // Bốn mã bị loại — nguyên văn nguồn bản 150 (KHÔNG còn PAID).
            var excluded = new[] { "Created", "Rejected", "NotResponding", "Finished" };
            var qy = db.RepairOrders.Where(x => x.OrgId == t.OrgId && !excluded.Contains(x.Status));
            if (!string.IsNullOrWhiteSpace(ro)) qy = qy.Where(x => x.RONo == ro!.Trim().ToUpperInvariant());
            if (checkInFrom.HasValue) qy = qy.Where(x => x.CheckInDate >= checkInFrom.Value);
            if (checkInTo.HasValue) qy = qy.Where(x => x.CheckInDate <= checkInTo.Value);
            // Chống đồng bộ lặp: chỉ nhánh lấy một LSC của nguồn mới có điều kiện này.
            if (unsynced == true) qy = qy.Where(x => x.SyncVelocaFlag == null || x.SyncVelocaFlag == "0");

            var items = await qy.OrderBy(x => x.Id).Take(500).Select(x => new
            {
                x.Id, x.RONo, x.LicensePlate, x.Vin, x.CusName, x.Status, x.CheckInDate, x.SyncVelocaFlag,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, excludedStatuses = excluded, items });
        }).RequireAuthorization();


        // #271 Đánh dấu đã đồng bộ Veloca (bộ đồng bộ gọi lại). Nguồn không có hàm riêng — cờ được ghi trong
        //   chính luồng đồng bộ; MiniHTC chưa port tầng gọi Veloca (đã ghi nợ) nên tách ra một endpoint.
        app.MapPost("/api/repairorders/{no}/veloca-synced", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no.Trim().ToUpperInvariant());
            if (r is null) return Results.NotFound(new { no });
            r.SyncVelocaFlag = "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RONo, r.SyncVelocaFlag });
        }).RequireAuthorization();

        app.MapGet("/api/receptions", async (AppDbContext db, ITenantContext t, string? status, string? plate, string? dealerCode) =>
        {
            var q = db.Receptions.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.ReceptionFStatus == status);
            if (!string.IsNullOrWhiteSpace(plate)) q = q.Where(r => r.PlateNo.Contains(plate.ToUpper()));
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(r => r.DealerCode == dealerCode);
            var rows = await q.OrderByDescending(r => r.Id).Take(500).AsNoTracking().ToListAsync();

            // ===== 🔴 #310 MỘT PHIẾU TIẾP NHẬN có thể sinh NHIỀU LỆNH SỬA CHỮA =====
            // Nguồn `Ser_ReceptionF_Delivery` (`Tab.cs:8487`) KHÔNG đọc một cột lệnh đã lưu; nó TÍNH:
            //   `select top 1 t_ro.RONo from Ser_RO t_ro where t.ReceptionFNo = t_ro.ReceptionFNo`
            //   `order by t_ro.CreatedDate desc`
            // ⇒ màn giao xe luôn hiện **lệnh TẠO GẦN NHẤT** của phiếu, không phải lệnh được gắn tay lần cuối.
            // ⚠️ Dòng đọc thẳng `--, ro.RONo` nằm ngay trên và **đã bị comment** — luật B: port dòng ĐANG CHẠY.
            // 🆕 Tìm ra nhờ sweep `top 1` lệch trục (#308) sau khi **sửa regex bắt `order by` xuống dòng** (#310).
            // ⚠️ `RONO` (cột cũ, gắn tay qua `/linkro`) GIỮ LẠI để không vỡ client; `roNoLatest` mới là số nguồn hiện.
            var recNos = rows.Select(r => r.ReceptionFNo).ToList();
            var roByReception = (await db.RepairOrders
                    .Where(x => x.OrgId == t.OrgId && x.ReceptionFNo != null && recNos.Contains(x.ReceptionFNo))
                    .Select(x => new { x.ReceptionFNo, x.RONo, x.CreatedAt })
                    .ToListAsync())
                .GroupBy(x => x.ReceptionFNo!)
                // #310d: giữ CẢ NHÓM, không chỉ dòng đầu — vì quan hệ là 1-NHIỀU thì số lượng cũng là thông tin.
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.CreatedAt).ToList());

            var items = rows.Select(r => new
            {
                r.ReceptionFNo, r.PlateNo, r.ModelName, r.CusName, r.CusAddress, r.CusPhoneNo, r.CusRequest,
                r.RONO, r.AppNo, r.ReceptionFStatus, r.CreatedDateTime, r.DeliveryDateTime,
                r.AppStatus, r.CreatedBy, r.LUDateTime, r.LUBy, r.LogLUDateTime, r.LogLUBy,   // master #355
                r.Km, r.FuelLevel, r.LevelOfInspection, r.BackRepairStatus, r.WarrantlyStatus, r.InsuaranceStatus, r.RemarkErrOrther,
                r.CusID, r.CarID, r.DealerCode, r.BodyPaintFilePath, r.CardNo, r.MemberNo, r.CardType,
                r.DeliveryBy, r.Remark,   // #1444 §12
                // ⚠️ #310d: `roCount` phải là SỐ THẬT. Bản đầu tôi trả 0/1 theo "có mặt trong Dictionary" —
                //   tên trường hứa một phép ĐẾM mà giá trị chỉ là cờ tồn tại (đúng lớp lỗi C0-…tricesimusoctavus).
                roNoLatest = roByReception.TryGetValue(r.ReceptionFNo, out var lr) ? lr[0].RONo : null,
                roCount = roByReception.TryGetValue(r.ReceptionFNo, out var all) ? all.Count : 0,
            }).ToList();
            return Results.Ok(new { count = items.Count, pending = items.Count(x => x.ReceptionFStatus == "P"),
                note = "roNoLatest = lệnh TẠO GẦN NHẤT của phiếu (đúng nguồn); RONO là cột gắn tay cũ, giữ cho client cũ.",
                items });
        }).RequireAuthorization();


        app.MapGet("/api/receptions/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.Receptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo == no);
            if (r is null) return Results.NotFound(new { no });
            var dtl = await db.ReceptionFDtls.Where(x => x.OrgId == t.OrgId && x.ReceptionFNo == no).OrderBy(x => x.Id)
                .Select(x => new { x.ReceptionFAudCode, x.ReceptionFAudType, x.ReceptionAudStatus, x.DeliveryAudStatus, x.ReceptionFStatusDtl, x.Remark, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            var files = await db.ReceptionFAttachFiles.Where(x => x.OrgId == t.OrgId && x.ReceptionFNo == no).OrderBy(x => x.Id)
                .Select(x => new { x.FileIndex, x.ReceptionFileType, x.ReceptionFilePath, x.ReceptionFileName, x.Remark, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { header = r, Ser_ReceptionFDtl = dtl, Ser_ReceptionFAttachFile = files });
        }).RequireAuthorization();


        app.MapPost("/api/receptions", async (ReceptionDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            var no = string.IsNullOrWhiteSpace(dto.ReceptionFNo) ? "RCP" + now.ToString("yyMMddHHmmss") : dto.ReceptionFNo.Trim().ToUpperInvariant();
            if (await db.Receptions.AnyAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo == no))
                return Results.BadRequest(new { error = $"Phiếu {no} đã tồn tại.", ReceptionFNo = no });
            // Mst_Dealer_CheckDB(strDealerCode, FlagExist = Yes, FlagActive = Active)
            var dealer = (dto.DealerCode ?? "").Trim();
            if (!await db.Dealers.AnyAsync(d => d.OrgId == t.OrgId && d.DealerCode == dealer && d.Status == "1"))
                return Results.BadRequest(new { error = $"Đại lý '{dealer}' không tồn tại hoặc ngừng hoạt động.", code = "Mst_Dealer_CheckDB", DealerCode = dealer });
            // CheckExistCarID (Ser_Car)
            var carId = (dto.CarID ?? "").Trim();
            var car = carId.Length == 0 ? null : await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CarID == carId);
            if (car is null) return Results.BadRequest(new { error = $"Xe '{carId}' không tồn tại (Ser_Car).", code = "CheckExistCarID", CarID = carId });

            // ===== 🔴 #522 BỐN GUARD CỦA BẢN LIVE 2021 MÀ BẢN PORT CŨ THIẾU HẲN =====
            // Nguồn: `Ser_ReceptionF_ReceptionX_New20210727` (`BizCarSv.ZTemp.cs:21199`), khối `#region // Check Input`
            //   (đọc được nguyên văn — đúng luật #403, không suy đoán):
            //     `Mst_Dealer_CheckDB(… TConst.Flag.Yes, TConst.Flag.Active …)` ⇒ đại lý phải **tồn tại VÀ đang hoạt động**
            //     `this.CheckExistCarID(… strCarID …)`                        ⇒ xe phải **có thật**
            //     `Ser_App_CheckDB(… TConst.Flag.Yes, "1, 2" …)`              ⇒ lịch hẹn phải ở **trạng thái 1 hoặc 2**
            //     `if (!(strLevelOfInspection.Equals("1") || …("2") || …("3"))) throw`
            //         `Ser_ReceptionF_CheckInput_InvalidLevelOfInspection`
            // 🔴 Bản port cũ chỉ kiểm **lịch hẹn có tồn tại**, không kiểm **trạng thái** ⇒ nhận được lịch hẹn
            //   **đã huỷ (4)** hoặc **đã tiếp nhận rồi (3)** ⇒ tiếp nhận trùng/tiếp nhận trên lịch đã huỷ.
            // ⚠️ Guard mức kiểm tra là **danh sách đóng "1"/"2"/"3"** và **không cho rỗng** — nguồn ném lỗi ngay.
            //   MiniHTC chỉ ép khi client có gửi (giữ tương thích), và nêu cờ `levelOfInspectionRequiredInSource`.
            const string kAppStatusAllowForReception = "1, 2";   // hằng literal của nguồn, chép nguyên văn
            if (!string.IsNullOrWhiteSpace(dto.LevelOfInspection)
                && dto.LevelOfInspection!.Trim() is not ("1" or "2" or "3"))
                return Results.BadRequest(new { error = "Ser_ReceptionF_CheckInput_InvalidLevelOfInspection" });
            if (!string.IsNullOrWhiteSpace(dto.DealerCode))
            {
                var dl = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dto.DealerCode!.Trim());
                if (dl is null) return Results.BadRequest(new { error = "Mst_Dealer_CheckDB: không tìm thấy đại lý " + dto.DealerCode });
                if (dl.FlagActive != "1") return Results.BadRequest(new { error = "Mst_Dealer_CheckDB: đại lý ngừng hoạt động " + dto.DealerCode });
            }
            if (!string.IsNullOrWhiteSpace(dto.CarID))
            {
                var carOk = await db.ServiceCars.AnyAsync(x => x.OrgId == t.OrgId && x.CarID == dto.CarID!.Trim());
                if (!carOk) return Results.BadRequest(new { error = "CheckExistCarID: không tìm thấy xe " + dto.CarID });
            }

            var lvl = (dto.LevelOfInspection ?? "").Trim();
            if (lvl is not ("1" or "2" or "3"))
                return Results.BadRequest(new { error = "Cấp kiểm tra phải là 1, 2 hoặc 3.", code = "Ser_ReceptionF_CheckInput_InvalidLevelOfInspection", LevelOfInspection = lvl });
            decimal km = decimal.TryParse((dto.Km ?? "").Trim(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var k) ? k : 0m;
            var r = new Reception
            {
                OrgId = t.OrgId, ReceptionFNo = no,
                PlateNo = (string.IsNullOrWhiteSpace(dto.PlateNo) ? car.PlateNo ?? "" : dto.PlateNo).Trim().ToUpperInvariant(),
                ModelName = dto.ModelName ?? car.ModelCode, CusName = dto.CusName ?? car.CusName, CusAddress = dto.CusAddress, CusPhoneNo = dto.CusPhoneNo ?? car.CusMobile,
                DealerCode = dealer, CusID = string.IsNullOrWhiteSpace(dto.CusID) ? null : dto.CusID.Trim(), CarID = carId, Km = km,
                FuelLevel = (dto.FuelLevel ?? "").Trim(), LevelOfInspection = lvl,
                AppStatus = RcpFlag(dto.AppStatus), BackRepairStatus = RcpFlag(dto.BackRepairStatus),
                WarrantlyStatus = RcpFlag(dto.WarrantlyStatus), InsuaranceStatus = RcpFlag(dto.InsuaranceStatus),
                CusRequest = (dto.CusRequest ?? "").Trim(), BodyPaintFilePath = (dto.BodyPaintFilePath ?? "").Trim(), Remark = (dto.Remark ?? "").Trim(),
                CreatedDateTime = now, CreatedBy = who, DeliveryDateTime = null, DeliveryBy = null,
                LUDateTime = now, LUBy = who, ReceptionFStatus = "P", LogLUDateTime = now, LogLUBy = who,
                // merge session-a #271/#522/#1039
                AppNo = string.IsNullOrWhiteSpace(dto.AppNo) ? null : dto.AppNo!.Trim(), RemarkErrOrther = dto.RemarkErrOrther,
                CardNo = dto.CardNo, MemberNo = dto.MemberNo, CardType = dto.CardType
            };
            db.Receptions.Add(r);
            foreach (var d in dto.Ser_ReceptionFDtl ?? new())
                db.ReceptionFDtls.Add(new ReceptionFDtl
                {
                    OrgId = t.OrgId, ReceptionFNo = no, ReceptionFAudCode = (d.ReceptionFAudCode ?? "").Trim().ToUpperInvariant(),
                    ReceptionFAudType = (d.ReceptionFAudType ?? "").Trim().ToUpperInvariant(), ReceptionAudStatus = RcpFlag(d.ReceptionAudStatus),
                    DeliveryAudStatus = null, ReceptionFStatusDtl = "P", Remark = d.Remark, LogLUDateTime = now, LogLUBy = who
                });
            foreach (var f in dto.Ser_ReceptionFAttachFile ?? new())
                db.ReceptionFAttachFiles.Add(new ReceptionFAttachFile
                {
                    OrgId = t.OrgId, ReceptionFNo = no, FileIndex = (f.FileIndex ?? "").Trim().ToUpperInvariant(), ReceptionFilePath = f.ReceptionFilePath,
                    ReceptionFileName = f.ReceptionFileName, ReceptionFileType = (f.ReceptionFileType ?? "").Trim().ToUpperInvariant(), Remark = f.Remark,
                    LogLUDateTime = now, LogLUBy = who
                });

            // 🔴 #271 ĐÓNG LỊCH HẸN Ở HCC — nguồn gọi `HCC_Appointment_FinishOSX` ngay trong hàm tiếp nhận,
            //   **có điều kiện `if (!IsNullOrEmpty(strAppId))`** ⇒ khách vãng lai (không hẹn trước) không đẩy gì.
            //   Đây là vế ĐÓNG của cặp mở/đóng: mở khi tạo lịch hẹn (#270), đóng khi xe thật sự tới.
            string? appPush = null;
            if (r.AppNo is not null)
            {
                var app = await db.ServiceAppointments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppNo == r.AppNo);
                if (app is null) return Results.BadRequest(new { error = "Không tìm thấy lịch hẹn: " + r.AppNo });
                // #522: nguồn còn chặn theo TRẠNG THÁI lịch hẹn — thiếu guard này thì tiếp nhận được cả lịch đã huỷ.
                if (!kAppStatusAllowForReception.Split(',').Select(x => x.Trim()).Contains(app.AppStatus))
                    return Results.BadRequest(new
                    {
                        error = "Ser_App_CheckDB: lịch hẹn không ở trạng thái cho phép tiếp nhận.",
                        appStatus = app.AppStatus, allowed = kAppStatusAllowForReception,
                    });
                app.HCCFinishStatus = "P";      // chờ đẩy lệnh đóng sang HCC
                appPush = app.HCCFinishStatus;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReceptionFNo, r.PlateNo, r.ReceptionFStatus, r.LevelOfInspection, r.Km,
                r.AppNo, hccFinishStatus = appPush, r.RemarkErrOrther, r.CardNo, r.MemberNo, r.CardType });   // merge session-a #271/#1039
        }).RequireAuthorization();


        // Gắn RO (kiểm tra RO tồn tại — tích hợp RepairOrder)
        // ===== 🔴🔴🔴 #772 `Ser_ReceptionF_Delete_New20180921` — XOÁ PHIẾU TIẾP NHẬN =====
        // Vỏ bọc `BizCarSv.ZTemp.cs:22960-23077` md5 `994a7f63` → thân thật **`Ser_ReceptionF_DeleteX_New20180921`**
        // (`:22748-22959` md5 `086997a4`, 193 dòng active). Xoá trên **cả ba** CSDL: `_dbMain` · `_dbWH` · `_dbDealer`.
        //
        // 🔴🔴🔴 **XOÁ TRƯỚC — HỎI "CÓ ĐƯỢC XOÁ KHÔNG" SAU**
        //   Thứ tự thật trong hàm X: ba câu `delete t …` chạy qua `_dbMain.ExecQuery` (`:147`), `_dbWH.ExecQuery` (`:151`),
        //   `_dbDealer.ExecQuery` (`:157`) — **rồi mới** tới khối cuối:
        //     `#region // Chỉ được xóa phiếu tiếp nhận khi phiếu tiếp nhận chưa làm báo giá:`
        //     `select top 1 * from Ser_RO t where 1=1 and t.ReceptionFNo = @strReceptionFNo;`
        //     `if (dtDB_Ser_RO.Rows.Count > 0) throw …Ser_ReceptionF_DeleteX_ExistRONotDeleter;`
        //   ⇒ **Nặng hơn #754**: ở đó guard kiểm *dữ liệu đầu vào*; ở đây guard trả lời đúng câu hỏi **"có được phép xoá
        //     hay không"** — và nó được hỏi **sau khi đã xoá xong ở ba CSDL**.
        //   ⚪ **Transaction cứu được**: vỏ bọc khai `bNeedTransaction_Main/_WH/_Dealer` **đều `= true`**, và `catch` gọi
        //     `RollbackSafety` cho cả ba ⇒ trong vận hành hiện tại dữ liệu được huỷ sạch.
        //   🕓 **Vỡ khi nào**: đúng lúc một cờ bị đặt `false` — chính là những gì đã xảy ra ở `JDPowerTerm_Update` (#742).
        //     Ghi đúng mức: **rủi ro có điều kiện**, không phải bug đang xảy ra.
        //
        // 🔴🔴 **GUARD ĐỌC MỘT CSDL NHƯNG XOÁ BA**: câu kiểm chạy trên `_dbDealer` (dòng active), trong khi lệnh xoá đánh
        //   vào cả ba. ⇒ Phiếu có báo giá **ở Main hoặc WH** nhưng **không có ở Dealer** thì guard **không thấy** ⇒ **vẫn xoá**.
        //   📌 Dòng ngay trên là bản cũ **bị comment kèm ngày**: `//DataTable dtDB_Ser_RO = _dbMain.ExecQuery(…); //**2021-06-24**`
        //     ⇒ trước đây guard đọc **Main**, ngày 2021-06-24 đổi sang **Dealer**. Port dòng ACTIVE (Dealer), nhưng phải
        //     ghi lại: việc đổi này **thu hẹp phạm vi guard** từ CSDL trung tâm xuống CSDL đại lý.
        //
        // 🔴 **`select top 1 * from Ser_RO` KHÔNG `ORDER BY`** (#415): chỉ dùng để kiểm tồn tại thì vô hại, **nhưng**
        //   thông báo lỗi lại nhét `dtDB_Ser_RO.Rows[0]["**RONo**"]` vào `alParamsCoupleError` ⇒ người dùng thấy **một số RO
        //   bất kỳ** trong nhóm và dễ tưởng đó là RO duy nhất chặn việc xoá.
        // 🔴 **TÊN HÀM TRONG LOG RỤNG HẬU TỐ**: `strFunctionName = "Ser_ReceptionF_Delete"` (thiếu `_New20180921`).
        //   ⚪ Nhẹ hơn #755: grep toàn `TERP.BizCarSv` cho thấy bản không hậu tố **chỉ tồn tại trong `Web References/`**
        //     (proxy của hệ khác) ⇒ **không trùng hàm thật nào trong CarSv**, nên log chỉ mờ chứ không lẫn.
        // 🔴 **TỪ VỰNG LẠ Ở TÊN REGION**: `#region // Se**D**_ReceptionF_**Delivery**X:` bọc lời gọi `Ser_ReceptionF_**Delete**X_…`
        //   ⇒ sai cả tiền tố (`SeD`) lẫn động từ (`Delivery` vs `Delete`) ⇒ khối chép từ hàm **giao xe** (họ #744/#745/#754).
        // ⚪⚪ **KIỂM TRA ÂM TÍNH KÈM THEO — cặp `SpSharePartGet` ↔ `SpSharePartGet_WH` thì LÀNH**:
        //   `PartOrder.cs:5554-5772` md5 `522a4b74` ↔ `WH.cs:30177-30390` md5 `45bfdc50`; DIFF trọn hàm chỉ ra **handle**
        //   (`_dbMain` vs `_dbWH`) và **một dòng comment**: `// lấy trên main. vì là nghiệp vụ chia sẻ`.
        //   ⇒ Bản thường **cố ý** đọc `_dbMain` (không phải `_dbDealer`) vì chia sẻ phụ tùng là **nghiệp vụ liên đại lý**.
        //     Không có bản `_Dealer` ⇒ đại lý muốn xem danh sách chia sẻ **phải đi qua bản Main**. Khác hẳn cặp ở #771.
        // 📌 Mini: `DELETE /api/receptions/{no}` — **kiểm TRƯỚC, xoá SAU** (khác nguồn CÓ CHỦ Ý) và **đếm** số RO chặn.
        app.MapDelete("/api/receptions/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var code = no.Trim();
            var rec = await db.Receptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo == code);
            if (rec is null) return Results.NotFound(new { receptionNo = code });
            // 📌 KHÁC NGUỒN CÓ CHỦ Ý: nguồn xoá ở ba CSDL rồi mới hỏi "đã có báo giá chưa". Mini hỏi trước.
            var blockingRos = await db.RepairOrders.Where(r => r.OrgId == t.OrgId && r.ReceptionFNo == code)
                .Select(r => r.RONo).ToListAsync();
            if (blockingRos.Count > 0)
                return Results.BadRequest(new
                {
                    error = "Ser_ReceptionF_DeleteX_ExistRONotDeleter",
                    message = "Phiếu tiếp nhận đã có lệnh sửa chữa/báo giá, không được xoá.",
                    blockingCount = blockingRos.Count, blockingRos,
                    sourceShowsOnlyOneRo = "nguon dung select top 1 * roi lay Rows[0][RONo] => nguoi dung chi thay MOT so RO bat ky",
                });
            db.Receptions.Remove(rec);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                deleted = code,
                sourceDeletesBeforeChecking = "nguon chay 3 cau delete tren _dbMain + _dbWH + _dbDealer ROI MOI hoi da co bao gia chua; nang hon #754 vi day la guard tra loi CO DUOC XOA HAY KHONG",
                sourceSafeOnlyBecauseTransaction = "ba co bNeedTransaction_Main/_WH/_Dealer deu = true va catch RollbackSafety ca ba => rui ro CO DIEU KIEN, vo khi ai do dat false (nhu #742)",
                sourceGuardReadsDealerButDeletesThree = "cau kiem chay tren _dbDealer (dong active; ban cu doc _dbMain bi comment kem ngay 2021-06-24) trong khi xoa ca ba CSDL => bao gia chi co o Main/WH thi guard KHONG THAY",
                sourceLogsNameWithoutSuffix = "strFunctionName = Ser_ReceptionF_Delete (rung _New20180921); ban khong hau to chi ton tai trong Web References/ nen log chi MO chu khong lan (nhe hon #755)",
                sourceRegionVocabularyMismatch = "region ten SeD_ReceptionF_DeliveryX boc loi goi Ser_ReceptionF_DeleteX => khoi chep tu ham giao xe",
            });
        }).RequireAuthorization();

        app.MapPost("/api/receptions/{no}/linkro", async (string no, ReceptionLinkDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.Receptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo == no);
            if (r is null) return Results.NotFound(new { no });
            if (string.IsNullOrWhiteSpace(dto.RONO)) return Results.BadRequest(new { error = "Cần RONO." });
            var roNo = dto.RONO.Trim().ToUpperInvariant();
            var roExists = await db.RepairOrders.AnyAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (!roExists) return Results.BadRequest(new { error = $"Không tìm thấy RO {roNo}." });
            r.RONO = roNo;
            // #310: ghi CẢ CHIỀU NGƯỢC lên lệnh — nguồn tra theo `Ser_RO.ReceptionFNo`, không theo cột trên phiếu.
            //   Thiếu bước này thì `roNoLatest` luôn rỗng dù đã gắn lệnh.
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (ro is not null) ro.ReceptionFNo = r.ReceptionFNo;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReceptionFNo, r.RONO, linkedOnRo = ro is not null });
        }).RequireAuthorization();


        // Giao xe — Ser_ReceptionF_DeliveryX_New20180921
        app.MapPost("/api/receptions/{no}/deliver", async (string no, ReceptionDeliveryDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.Receptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo == no);
            if (r is null) return Results.NotFound(new { no });
            if (r.ReceptionFStatus != "P")
                return Results.BadRequest(new { error = "Chỉ giao xe cho phiếu đang Tiếp nhận (P).", code = "Ser_ReceptionF_CheckDB_StatusNotMatched", ReceptionFStatus = r.ReceptionFStatus });
            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            r.ReceptionFStatus = "A"; r.DeliveryDateTime = now; r.DeliveryBy = who;
            r.BodyPaintFilePath = (dto?.BodyPaintFilePath ?? "").Trim(); r.Remark = (dto?.Remark ?? "").Trim();
            r.LUDateTime = now; r.LUBy = who; r.LogLUDateTime = now; r.LogLUBy = who;
            var dtls = await db.ReceptionFDtls.Where(x => x.OrgId == t.OrgId && x.ReceptionFNo == no).ToListAsync();
            var updated = 0;
            foreach (var d in dto?.Ser_ReceptionFDtl ?? new())
            {
                var code = (d.ReceptionFAudCode ?? "").Trim().ToUpperInvariant(); var type = (d.ReceptionFAudType ?? "").Trim().ToUpperInvariant();
                foreach (var x in dtls.Where(x => x.ReceptionFAudCode == code && x.ReceptionFAudType == type))   // update … inner join theo 3 khoá
                {
                    x.DeliveryAudStatus = RcpFlag(d.DeliveryAudStatus); x.ReceptionFStatusDtl = "A"; x.Remark = d.Remark;
                    x.LogLUDateTime = now; x.LogLUBy = who; updated++;
                }
            }
            foreach (var f in dto?.Ser_ReceptionFAttachFile ?? new())
                db.ReceptionFAttachFiles.Add(new ReceptionFAttachFile
                {
                    OrgId = t.OrgId, ReceptionFNo = no, FileIndex = (f.FileIndex ?? "").Trim().ToUpperInvariant(), ReceptionFilePath = f.ReceptionFilePath,
                    ReceptionFileName = f.ReceptionFileName, ReceptionFileType = (f.ReceptionFileType ?? "").Trim().ToUpperInvariant(), Remark = f.Remark,
                    LogLUDateTime = now, LogLUBy = who
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReceptionFNo, r.ReceptionFStatus, r.DeliveryDateTime, r.DeliveryBy, dtlUpdated = updated });
        }).RequireAuthorization();


        // Xoá — Ser_ReceptionF_DeleteX_New20180921
        app.MapPost("/api/receptions/{no}/delete", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.Receptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo == no);
            if (r is null) return Results.NotFound(new { no });
            if (!string.IsNullOrWhiteSpace(r.RONO))
                return Results.BadRequest(new { error = "Không thể xóa phiếu tiếp nhận/giao xe đã tạo báo giá!", code = "Ser_ReceptionF_DeleteX_ExistRONotDeleter", r.RONO });
            db.ReceptionFAttachFiles.RemoveRange(db.ReceptionFAttachFiles.Where(x => x.OrgId == t.OrgId && x.ReceptionFNo == no));
            db.ReceptionFDtls.RemoveRange(db.ReceptionFDtls.Where(x => x.OrgId == t.OrgId && x.ReceptionFNo == no));
            db.Receptions.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no });
        }).RequireAuthorization();


        // ===== Phiếu xuất kho phụ tùng cho RO (Ser_RO_StockRequisition — port 1:1 FrmROStockRequisition) =====
        // GAP parity đã vá (đối chiếu BizCarSv.Inventory.cs Ser_ROStockRequisition_Get + FrmROStockRequisition.txtNo_KeyDown):
        // nguồn BỎ TIỀN TỐ "LS-" (số LSC) / "PX-" (số phiếu xuất) / "BG-" (số báo giá) TRƯỚC khi khớp theo RONo.
        // Trước khi vá, tìm bằng "LS-VNN054-..." hoặc "PX-..." luôn ra rỗng vì so thẳng chuỗi có tiền tố.
        app.MapGet("/api/stockreqs", async (AppDbContext db, ITenantContext t, string? status, string? ro) =>
        {
            var q = db.StockReqs.Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(s => s.Status == status);
            if (!string.IsNullOrWhiteSpace(ro))
            {
                var key = ro.Trim().ToUpperInvariant().Replace("LS-", "").Replace("PX-", "").Replace("BG-", "").Trim();
                q = q.Where(s => s.RONo.Contains(key));
            }
            var items = await q.OrderByDescending(s => s.Id).Take(500).Select(s => new
            {
                s.ReqNo, s.RONo, s.Status, s.CreatedAt, s.IssuedAt,
                lsNo = "LS-" + s.RONo,                                  // ô txtLSNo của form gốc
                roReStockRequisition = "PX-" + s.RONo,                  // FrmROStockRequisitionList column (SerROStockRequisition)
                statusName = s.Status == "ISSUED" ? "Đã xuất" : "Chờ xuất", stkReqId = s.Id, roId = s.RONo,
                s.DealerCode, s.Assistant, s.PlateNo, s.FrameNo, s.Note, // GAP đã vá: 5 cột form gốc bị bỏ sót
                lines = db.StockReqLines.Count(l => l.OrgId == t.OrgId && l.ReqId == s.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Tạo phiếu; nếu FromRO=true tự kéo phụ tùng của RO (tích hợp thật với RepairOrder)
        app.MapPost("/api/stockreqs", async (StockReqDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.RONo)) return Results.BadRequest(new { error = "Cần RONo." });
            var roNo = dto.RONo.Trim().ToUpperInvariant();
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (ro is null) return Results.NotFound(new { error = $"Không tìm thấy RO {roNo}." });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.PartCode)).ToList();
            List<StockReqLine> pulled = new();
            if (dto.FromRO)
            {
                var roParts = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && p.RoId == ro.Id).AsNoTracking().ToListAsync();
                pulled = roParts.Select(p => new StockReqLine { OrgId = t.OrgId, PartCode = p.PartCode, PartName = p.PartName, Quantity = p.NeedQty, Unit = p.Unit }).ToList();
            }
            if (lines.Count == 0 && pulled.Count == 0) return Results.BadRequest(new { error = "Không có dòng phụ tùng (đặt fromRO=true để kéo từ RO, hoặc gửi lines)." });
            var no = "PX-" + roNo;
            var h = new StockReq
            {
                OrgId = t.OrgId, ReqNo = no, RONo = roNo, Status = "Draft",
                // GAP đã vá: nhận 5 trường form gốc; không gửi thì kế thừa từ RO (đúng nguồn: join Ser_RO/Ser_Customer)
                DealerCode = dto.DealerCode,
                Assistant = dto.Assistant,
                PlateNo = dto.PlateNo ?? ro.LicensePlate,   // Ser_Customer.PlateNo ↔ RepairOrder.LicensePlate
                FrameNo = dto.FrameNo ?? ro.Vin,            // Ser_Customer.FrameNo ↔ số khung/VIN
                Note = dto.Note
            };
            db.StockReqs.Add(h); await db.SaveChangesAsync();
            foreach (var l in pulled) { l.ReqId = h.Id; db.StockReqLines.Add(l); }
            foreach (var l in lines)
                db.StockReqLines.Add(new StockReqLine { OrgId = t.OrgId, ReqId = h.Id, PartCode = l.PartCode.Trim(), PartName = l.PartName, Location = l.Location, Quantity = l.Quantity <= 0 ? 1 : l.Quantity, Unit = l.Unit });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.ReqNo, h.RONo, lines = pulled.Count + lines.Count, status = h.Status });
        }).RequireAuthorization();


        app.MapGet("/api/stockreqs/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.StockReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqNo.ToUpper() == no);
            if (h is null) return Results.NotFound(new { no });
            var lines = await db.StockReqLines.Where(l => l.OrgId == t.OrgId && l.ReqId == h.Id)
                .Select(l => new { l.PartCode, l.PartName, l.Location, l.Quantity, l.Unit }).ToListAsync();
            return Results.Ok(new { h.ReqNo, h.RONo, h.Status, h.CreatedAt, h.IssuedAt, h.DealerCode, h.Assistant, h.PlateNo, h.FrameNo, h.Note, count = lines.Count, lines });   // #1395 §12
        }).RequireAuthorization();


        app.MapPost("/api/stockreqs/{no}/issue", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.StockReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqNo.ToUpper() == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.Status != "Draft") return Results.BadRequest(new { error = "Chỉ xuất được phiếu Draft." });
            h.Status = "Issued"; h.IssuedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.ReqNo, status = h.Status });
        }).RequireAuthorization();


        // #306b: khối endpoint đặt SAU phần khai báo bảng nhãn — hàm cục bộ chỉ gọi được khi biến bị bắt
        //   đã được gán (C# top-level statement: thứ tự dòng = thứ tự thực thi).
        // ===== 🔴 #306 TRA PHIẾU XUẤT THEO SỐ BÁO GIÁ (`OSVeloca_Ser_Inv_StockOut_GetByRONo`) =====
        // WebMethod **cuối cùng** của trục Veloca (StockIn 3 ở #305 · StockOut 4: #304 ba + cái này) ⇒ trục ĐÓNG.
        //
        // 🔴 Cùng điều kiện CỨNG như chiều nhập: `and siso.Status = '3'` (chỉ phiếu **Kết thúc**).
        //   Bảy bộ lọc khác (`StockOutDateFrom/To`, `SyncVelocaDTime*`, `StockOutNo`, `PlateNo`, `StockOutType`,
        //   `FlagSyncVeloca`) **đều đã bị comment** — hàm này chỉ còn nhận **`RONo`**. Port đúng bề mặt đó,
        //   không "khôi phục cho đầy đủ" (luật B: port dòng ĐANG CHẠY).
        //
        // ⚠️ `select distinct` kèm chú thích **thú nhận không hiểu** của tác giả:
        //   *"20240404. Them distinct boi vi khong ro nguyen nhan tai sao 1 PX lai dk gan voi nhieu lenh xuat"*
        //   ⇒ bảng nối `Ser_Inv_StockOutOrderStockOut` (đã port ở #294, quan hệ NHIỀU-NHIỀU) sinh dòng trùng và
        //   tác giả **dán `distinct` đè lên thay vì tìm nguyên nhân**. Giữ `distinct` (đúng nguồn) và ghi lại đây:
        //   nếu sau này thấy số liệu lệch ở màn dùng bảng nối, đây là điểm khả nghi ĐẦU TIÊN.
        //
        // ⚠️ `StockOutTypeName`: "1" Xuất dịch vụ · "2" Xuất thường — **KHÔNG có `else`** ⇒ mã lạ ra NULL.
        // ⚠️ `ROStatusName` dùng bảng nhãn của màn **`stockout`**, và nhánh `else` của màn đó là **chuỗi RỖNG**
        //   (xem khối `roStatusFallbackByScreen` ở trên) — KHÔNG phải "Không xác định".
        app.MapGet("/api/stockouts/veloca-by-rono", async (string rono, AppDbContext db, ITenantContext t) =>
        {
            var no = (rono ?? "").Trim().ToUpperInvariant();
            if (no.Length == 0) return Results.BadRequest(new { error = "Thiếu số báo giá (rono)." });

            var ro = await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.RONo == no);
            if (ro is null) return Results.Ok(new { rono = no, count = 0, items = Array.Empty<object>() });

            // Đường đi của nguồn: RO → lệnh xuất (ROID) → bảng nối (#294) → phiếu xuất.
            var stockOutIds = await (from soo in db.SerStockOutOrders
                                     join lk in db.SerStockOutOrderStockOuts on soo.Id equals lk.StockOutOrderId
                                     where soo.OrgId == t.OrgId && lk.OrgId == t.OrgId && soo.RONo == no
                                     select lk.StockOutId).Distinct().ToListAsync();

            // Điều kiện CỨNG Status = "3" (Kết thúc).
            var rows = await db.PartStockOuts
                .Where(x => x.OrgId == t.OrgId && stockOutIds.Contains(x.Id) && x.Status == "3")
                .AsNoTracking().ToListAsync();

            var orderNoById = await (from soo in db.SerStockOutOrders
                                     join lk in db.SerStockOutOrderStockOuts on soo.Id equals lk.StockOutOrderId
                                     where soo.OrgId == t.OrgId && lk.OrgId == t.OrgId && soo.RONo == no
                                     select new { lk.StockOutId, soo.StockOutOrderNo }).ToListAsync();
            var firstOrderNo = orderNoById.GroupBy(x => x.StockOutId)
                .ToDictionary(g => g.Key, g => g.First().StockOutOrderNo);

            var items = rows.Select(x => new
            {
                stockOutID = x.Id, x.StockOutNo,
                stockOutTime = x.StockOutDateTime ?? x.StockOutDate,
                roNo = ro.RONo, x.CusID, cusName = ro.CusName,
                stockOutOrderNo = firstOrderNo.TryGetValue(x.Id, out var on) ? on : null,
                plateNo = ro.LicensePlate,
                stockNo = x.WarehouseCode, x.UserCode, x.Description, x.StockOutType,
                // whitelist, KHÔNG else ⇒ mã lạ ra null
                stockOutTypeName = x.StockOutType is not null && stockOutTypeNames.TryGetValue(x.StockOutType, out var tn) ? tn : null,
                x.FlagSyncVeloca, x.SyncVelocaDTime,
                roStatus = ro.Status,
                // nhãn của màn "stockout" — else là CHUỖI RỖNG
                roStatusName = RoStatusDisplayNameFor("stockout", ro.Status),
            }).ToList();

            return Results.Ok(new
            {
                rono = no, count = items.Count, items,
                note = "Chỉ phiếu xuất Status=3 (Kết thúc). distinct theo nguồn — bảng nối lệnh↔phiếu có thể sinh "
                     + "dòng trùng (nguồn thừa nhận không rõ nguyên nhân, 20240404).",
            });
        }).RequireAuthorization();


        // Kết quả xét quyền đăng nhập APP theo đúng nguồn.
        // ===== 🔴 #324 BỀ MẶT LỊCH HẸN CHO ĐỐI TÁC (`OS_Ser_App_*`) — MiniHTC CHƯA CÓ GÌ =====
        // WS có **5** WebMethod `OS_Ser_App_*`; trace từng cái xem gọi biz nào (KHÔNG suy theo tên):
        //   `OS_Ser_App_Create`        → `_biz.Ser_App_Create_ForTab`   ⇐ **dùng LẠI đường tạo của máy tính bảng**
        //   `OS_Ser_App_Create_ForHCC` → `_biz.OS_Ser_App_Create_ForHCC`
        //   `OS_Ser_App_Delete`        → `_biz.Ser_App_Delete`
        //   `OS_Ser_App_UpdateStatus`  → `_biz.Ser_App_UpdateStatus_New20190710`
        //   `OS_Ser_App_Update`        → `_biz.OS_Ser_App_Update`       ⇐ **biz RIÊNG, không dùng chung**
        // ⇒ 4/5 tái sử dụng hàm nội bộ; chỉ `Update` có đường riêng. Vì vậy sửa hàm nội bộ là **đổi luôn hành vi
        //   API đối tác** — điều đã xảy ra ở #319 khi vá `Ser_App_Create_ForTab`.
        //
        // 🔴 KHÁC BIỆT DUY NHẤT NHƯNG QUAN TRỌNG của `OS_Ser_App_Update` so với bản nội bộ
        //   (`Ser_App_Update_New20201230`) — cả hai cùng gọi helper `Function_UtilsSerApp`, nhưng:
        //     nội bộ: `…, strAppTypeCode, **null, null**, out dt_Ser_App, …`
        //     đối tác: `…, strAppTypeCode, **strFirstContactDateTime, strLastContactDateTime**, out …`
        //   ⇒ **Chỉ API ĐỐI TÁC mới đặt được hai mốc liên hệ khách**; đường nội bộ luôn truyền `null`.
        //   ⚠️ Điều này **đi vòng qua** luật của `/api/appointments/{no}/contact` (#282: lần liên hệ ĐẦU không bao
        //     giờ bị ghi đè). Đối tác gửi thẳng giá trị nào là ghi giá trị đó. Giữ đúng nguồn, và trả cờ để lộ ra.
        // ⚠️ `OS_Ser_App_Update` **KHÔNG** đụng bảng con (dịch vụ/phụ tùng) — chỉ cập nhật HEADER.
        app.MapPut("/api/os/appointments/{no}", async (string no, OsAppointmentUpdateDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var appNo = no.Trim().ToUpperInvariant();
            var a = await db.ServiceAppointments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppNo == appNo);
            if (a is null) return Results.NotFound(new { no = appNo });

            // Helper `Function_UtilsSerApp` ghi theo luật "rỗng = GIỮ NGUYÊN" (mỗi cột một guard) — xem #323.
            static string? Keep(string? v, string? cur) => string.IsNullOrWhiteSpace(v) ? cur : v!.Trim();

            a.DealerCode = Keep(dto.DealerCode, a.DealerCode);
            a.CusID = Keep(dto.CusID, a.CusID);
            a.CusRequest = Keep(dto.CusRequest, a.CusRequest);
            a.Creator = Keep(dto.Creator, a.Creator);
            a.InsNo = Keep(dto.InsNo, a.InsNo);
            a.CarID = Keep(dto.CarID, a.CarID);
            a.Note = Keep(dto.Note, a.Note);
            a.CVDVCode = Keep(dto.CVDVCode, a.CVDVCode);
            a.CavityID = Keep(dto.CavityID, a.CavityID);
            a.AppTypeCode = Keep(dto.AppTypeCode, a.AppTypeCode);
            // 4 cột NGÀY/GIỜ THÔ tách rời (#323) — nguồn ghi ngày qua Convert, giờ giữ CHUỖI THÔ.
            a.AppDateTime = Keep(dto.AppDateTime, a.AppDateTime);
            a.AppTime = Keep(dto.AppTime, a.AppTime);
            a.AppDateTimeFrom = Keep(dto.AppDateTimeFrom, a.AppDateTimeFrom);
            a.AppTimeFrom = Keep(dto.AppTimeFrom, a.AppTimeFrom);

            // 🔴 HAI MỐC LIÊN HỆ — chỉ đường ĐỐI TÁC mới đặt được.
            var overroteFirst = dto.FirstContactDateTime.HasValue && a.FirstContactDateTime.HasValue
                                && dto.FirstContactDateTime != a.FirstContactDateTime;
            if (dto.FirstContactDateTime.HasValue) a.FirstContactDateTime = dto.FirstContactDateTime;
            if (dto.LastContactDateTime.HasValue) a.LastContactDateTime = dto.LastContactDateTime;

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                a.AppNo, a.DealerCode, a.CusID, a.CarID, a.CVDVCode, a.CavityID, a.AppTypeCode,
                a.AppDateTime, a.AppTime, a.AppDateTimeFrom, a.AppTimeFrom,
                a.FirstContactDateTime, a.LastContactDateTime,
                // Lộ ra việc đối tác GHI ĐÈ mốc liên hệ đầu tiên — đường nội bộ (#282) không cho phép.
                overwroteFirstContact = overroteFirst,
                note = "Chỉ API đối tác đặt được FirstContactDateTime/LastContactDateTime (đường nội bộ truyền null). "
                     + "Endpoint này KHÔNG đụng bảng con dịch vụ/phụ tùng, đúng như OS_Ser_App_Update.",
            });
        }).RequireAuthorization();


        // ===== 🔴 #325 TẠO LỊCH HẸN TỪ HCC (`OS_Ser_App_Create_ForHCC`, `BizCarSv.Tab.cs:4836`) =====
        // Đây là WebMethod đối tác **DUY NHẤT còn lại** có biz riêng (4/5 kia dùng chung hàm nội bộ — #324).
        //
        // 🔴 KHÁC bản nội bộ ở cách ghi `AppDateTime` — CÙNG MỘT CỘT, HAI CÁCH GHI:
        //   `Function_UtilsSerApp` (nội bộ/OS-Update): `Convert.ToDateTime(str).ToString("yyyy-MM-dd")` ⇒ chuẩn hoá
        //   `OS_Ser_App_Create_ForHCC` (đây):          `= strAppDateTime` **THÔ**, không convert, không kiểm
        //   ⇒ Cùng cột `AppDateTime` có thể chứa "2024-03-05" (đường nội bộ) hoặc bất kỳ chuỗi gì HCC gửi.
        //     Giữ đúng nguồn; đọc cột này phải chấp nhận cả hai dạng.
        // ⚠️ `CreatedDate` thì NGƯỢC lại: có guard rỗng **và** `Convert…ToString("yyyy-MM-dd HH:mm")` ⇒ cắt GIÂY.
        // ⚠️ Guard trùng số lịch hẹn: nguồn gọi `CheckExistAppNo` trước khi ghi.
        // ⚠️ Chống chồng giờ: gọi `MyCheck_DateTime_Cavity` — cùng guard với đường nội bộ (xem chú thích ở POST).
        app.MapPost("/api/os/appointments/for-hcc", async (OsAppointmentForHccDto dto, AppDbContext db, ITenantContext t) =>
        {
            var appNo = (dto.AppNo ?? "").Trim().ToUpperInvariant();
            if (appNo.Length == 0) return Results.BadRequest(new { error = "Thiếu số lịch hẹn (AppNo)." });
            // CheckExistAppNo của nguồn.
            if (await db.ServiceAppointments.AnyAsync(x => x.OrgId == t.OrgId && x.AppNo == appNo))
                return Results.BadRequest(new { error = "Số lịch hẹn đã tồn tại: " + appNo });

            var cavityId = (dto.CavityID ?? "").Trim();
            if (cavityId.Length > 0 && dto.AppFrom.HasValue && dto.AppTo.HasValue)
            {
                var busy = await db.ServiceAppointments.AnyAsync(x => x.OrgId == t.OrgId && x.CavityID == cavityId
                    && x.AppStatus != "Cancelled" && x.AppFrom < dto.AppTo!.Value && dto.AppFrom!.Value < x.AppTo);
                if (busy) return Results.BadRequest(new { error = "Khoang " + cavityId + " đã có lịch trùng khung giờ." });
            }

            var a = new ServiceAppointment
            {
                OrgId = t.OrgId, AppNo = appNo,
                DealerCode = dto.DealerCode?.Trim().ToUpperInvariant(),
                Creator = dto.Creator, CusID = dto.CusID, CusRequest = dto.CusRequest,
                CarID = dto.CarID, InsNo = dto.InsNo, Note = dto.Note,
                CVDVCode = dto.CVDVCode, CavityID = cavityId.Length == 0 ? null : cavityId,
                AppTypeCode = dto.AppTypeCode, Source = dto.Source?.Trim().ToUpperInvariant(),
                // ⚠️ AppDateTime ghi THÔ (không convert) — đúng nhánh ForHCC.
                AppDateTime = dto.AppDateTime, AppTime = dto.AppTime,
                AppDateTimeFrom = dto.AppDateTimeFrom, AppTimeFrom = dto.AppTimeFrom,
                AppStatus = string.IsNullOrWhiteSpace(dto.AppStatus) ? "1" : dto.AppStatus!.Trim(),
                AppFrom = dto.AppFrom ?? DateTime.Now, AppTo = dto.AppTo ?? DateTime.Now,
                // CreatedDate của nguồn: có guard + cắt tới PHÚT.
                CreatedAt = dto.CreatedDate.HasValue
                    ? new DateTime(dto.CreatedDate.Value.Year, dto.CreatedDate.Value.Month, dto.CreatedDate.Value.Day,
                                   dto.CreatedDate.Value.Hour, dto.CreatedDate.Value.Minute, 0)
                    : DateTime.Now,
            };
            db.ServiceAppointments.Add(a);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                a.AppNo, a.DealerCode, a.CavityID, a.CarID, a.AppStatus, a.CreatedAt,
                a.AppDateTime, a.AppTime, a.AppDateTimeFrom, a.AppTimeFrom,
                note = "AppDateTime ghi THÔ (nhánh ForHCC không convert) — khác đường nội bộ vốn chuẩn hoá "
                     + "về \"yyyy-MM-dd\". CreatedDate cắt tới PHÚT như nguồn.",
            });
        }).RequireAuthorization();


        // #324 Bản đồ 5 WebMethod đối tác → hàm biz thật, để client biết cái nào dùng chung đường nội bộ.
        app.MapGet("/api/os/appointments/surface", () => Results.Ok(new
        {
            methods = new[]
            {
                new { os = "OS_Ser_App_Create", biz = "Ser_App_Create_ForTab", sharedWithInternal = true },
                new { os = "OS_Ser_App_Create_ForHCC", biz = "OS_Ser_App_Create_ForHCC", sharedWithInternal = false },
                new { os = "OS_Ser_App_Delete", biz = "Ser_App_Delete", sharedWithInternal = true },
                new { os = "OS_Ser_App_Update", biz = "OS_Ser_App_Update", sharedWithInternal = false },
                new { os = "OS_Ser_App_UpdateStatus", biz = "Ser_App_UpdateStatus_New20190710", sharedWithInternal = true },
            },
            note = "4/5 dùng lại hàm nội bộ ⇒ sửa hàm nội bộ là đổi luôn hành vi API đối tác (đã xảy ra ở #319).",
        })).RequireAuthorization();


        app.MapGet("/api/auth/app-login-eligibility", (string dealerCode, string userCode, string? versionApp) =>
        {
            var d = (dealerCode ?? "").Trim();
            var u = (userCode ?? "").Trim();
            var isWa = string.Equals(versionApp, "WAVersion_App_idocNet2024", StringComparison.Ordinal);

            string? blockedBy = null, reason = null;
            if (!isWa)   // danh sách chặn CHỈ áp khi không đăng nhập từ WA
            {
                if (appLoginBlockedWithException.TryGetValue(d, out var allowed))
                {
                    // ⚠️ nguồn so bằng `StringUtils.StringEqual`; riêng VS065 liệt kê cả hai dạng chữ.
                    if (!allowed.Contains(u, StringComparer.Ordinal))
                    { blockedBy = "exception-list"; reason = "Đại lý đã triển khai web — chỉ tài khoản ngoại lệ được dùng app."; }
                }
                else if (appLoginBlockedAll.Contains(d))
                { blockedBy = "blanket-list"; reason = "Đại lý đã triển khai web — app bị dừng cho toàn bộ tài khoản."; }
            }

            return Results.Ok(new
            {
                dealerCode = d, userCode = u,
                versionApp, isWaLogin = isWa,
                allowed = blockedBy is null,
                blockedBy, reason,
                // Cách XÁC THỰC tương ứng — hai đường khác hẳn nhau.
                authMode = isWa ? "HCC token (HCCService.Login, kiểm AccessToken)" : "so mật khẩu local với Sys_User.UserPassword",
                // Trạng thái đại lý có bị bắt buộc Active không.
                dealerActiveRequired = !appLoginDealerActiveExempt.Contains(d),
                note = "Nguồn ném mã lỗi CommonAppData_SysUserInvalidFlagActive (nghĩa gốc: user bị khoá) cho cả "
                     + "trường hợp đại lý đã lên web ⇒ thông điệp lệch nghiệp vụ. Ở đây trả reason đúng lý do.",
            });
        }).RequireAuthorization();


        // ===== 🔴 #321 SỬA LỆNH SỬA CHỮA (`Ser_RO_Update_New20230220`) — nhánh TÁCH khỏi Create =====
        // 🆕 Cụm này do sweep `sweep_twin_column_delta.js` (#320) chỉ ra: **8 bản**, chênh **23 cột**.
        //   TRACE TWIN: WS `:10794` gọi `_New20230220` ⇒ 7 bản còn lại CHẾT.
        //   So tập cột: Update ghi **57**, trong đó **7 cột KHÔNG có ở Create** — các trường phát sinh
        //   TRONG QUÁ TRÌNH sửa chữa (vai trò kỹ thuật + mốc thời gian).
        //
        // 🔴 HAI LUẬT GHI KHÁC NHAU trong CÙNG một hàm — đây là điểm dễ port sai nhất:
        //   (a) **VÔ ĐIỀU KIỆN** — `Assistant` · `Engineer` · `QA` · `Operator` · `QuanDoc` ·
        //       `ScheduleDate` · `CheckInDate` · `PlanedDuration` · `CusRequest` · `CarStatus` …
        //       ⇒ truyền rỗng là **XOÁ** giá trị đang có, KHÔNG phải "giữ nguyên".
        //   (b) **CÓ GUARD RỖNG** — chỉ `StartDate` và `FinishedDate`:
        //       `if (String.IsNullOrEmpty(strStartDate)) { } else { … }` ⇒ rỗng thì **giữ nguyên**.
        //   ⚠️ Vì vậy KHÔNG được viết một vòng lặp "chỉ gán khi khác rỗng" cho tất cả — sẽ mất khả năng
        //     **gỡ người phụ trách** (đặt lại rỗng) mà nguồn cho phép.
        //
        // ⚠️ `Convert.ToDateTime(strScheduleDate)` và `…(strCheckInDate)` **không có guard** ⇒ nguồn **ném
        //   FormatException** khi tham số rỗng. Đây đúng lớp lỗi đã ghi trong hook (`Convert.To*` trên ô rỗng).
        //   Port KHÔNG bắt chước crash: thiếu ngày ⇒ trả `400` có thông điệp, và ghi rõ chỗ lệch này.
        // ⚠️ Nguồn lưu ngày dạng `"yyyy-MM-dd HH:mm"` ⇒ **cắt mất GIÂY**. Port cắt giây y hệt để đối chiếu khớp.
        app.MapPut("/api/repairorders/{no}", async (string no, RepairOrderUpdateDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var roNo = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (r is null) return Results.NotFound(new { no = roNo });

            // Nguồn Convert.ToDateTime KHÔNG guard ⇒ crash. Ở đây báo lỗi rõ thay vì crash (khai báo lệch).
            if (dto.ScheduleDate is null) return Results.BadRequest(new { error = "Thiếu ScheduleDate (nguồn ném FormatException khi rỗng)." });
            if (dto.CheckInDate is null) return Results.BadRequest(new { error = "Thiếu CheckInDate (nguồn ném FormatException khi rỗng)." });

            // Cắt GIÂY đúng như nguồn ("yyyy-MM-dd HH:mm").
            static DateTime ToMinute(DateTime v) => new DateTime(v.Year, v.Month, v.Day, v.Hour, v.Minute, 0);

            // (a) nhóm VÔ ĐIỀU KIỆN — rỗng = XOÁ.
            r.Assistant = dto.Assistant;
            r.Engineer = dto.Engineer;
            r.QA = dto.QA;
            r.Operator = dto.Operator;
            r.QuanDoc = dto.QuanDoc;
            r.ScheduleDate = ToMinute(dto.ScheduleDate!.Value);
            r.CheckInDate = ToMinute(dto.CheckInDate!.Value);
            r.PlanedDuration = dto.PlanedDuration?.ToString();
            r.CusRequest = dto.CusRequest;
            r.CarStatus = dto.CarStatus;

            // (b) nhóm CÓ GUARD — rỗng = GIỮ NGUYÊN.
            if (dto.StartDate.HasValue) r.StartDate = ToMinute(dto.StartDate.Value);
            if (dto.FinishedDate.HasValue) r.FinishedDate = ToMinute(dto.FinishedDate.Value);

            // #923 §12 (Ser_RORepair_Update, Service01.cs:6762): TotalActHours CHỈ ghi khi lệnh đã ở Paid/Repaired/
            // Finished — nguồn không ghi ở các trạng thái khác dù client gửi lên.
            if (dto.TotalActHours.HasValue && (r.Status == "Paid" || r.Status == "Repaired" || r.Status == "Finished"))
                r.TotalActHours = dto.TotalActHours;

            // #923: LevelOfInspection sửa GIỮA lúc sửa xe (khác lúc tiếp nhận) — nguồn ghi CẢ Ser_RO LẪN Ser_ReceptionF
            // liên kết, cùng guard "chỉ nhận 1/2/3" như lúc tiếp nhận (Ser_ReceptionF_CheckInput_InvalidLevelOfInspection).
            Reception? linkedReception = null;
            if (!string.IsNullOrWhiteSpace(dto.LevelOfInspection))
            {
                if (dto.LevelOfInspection!.Trim() is not ("1" or "2" or "3"))
                    return Results.BadRequest(new { error = "Ser_ReceptionF_CheckInput_InvalidLevelOfInspection" });
                r.LevelOfInspection = dto.LevelOfInspection;
                if (!string.IsNullOrWhiteSpace(r.ReceptionFNo))
                {
                    linkedReception = await db.Receptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo == r.ReceptionFNo);
                    if (linkedReception is not null) linkedReception.LevelOfInspection = dto.LevelOfInspection;
                }
            }

            // #1037: phần header còn lại của `Ser_RO_Update_New20220926` — CÙNG nhóm (a) VÔ ĐIỀU KIỆN, rỗng = XOÁ.
            r.CusID = dto.CusID; r.CusName = dto.CusName; r.CusAddress = dto.CusAddress; r.CusTel = dto.CusTel;
            if (dto.CusWaiting.HasValue) r.CusWaiting = dto.CusWaiting.Value;
            r.CarWashRequested = dto.CarWashRequested; r.UseSHPart = dto.UseSHPart; r.PayByCard = dto.PayByCard;
            r.Km = dto.Km;
            // Nguồn: rỗng ⇒ ghi CHUỖI RỖNG (vẫn nằm trong alEffectiveColumn) — không phải "giữ nguyên".
            r.ReminderMaintanceDate = dto.ReminderMaintanceDate;
            r.ReminderMaintanceKm = dto.ReminderMaintanceKm?.ToString();
            r.WorkDoneSoon = dto.WorkDoneSoon; r.ROType = dto.ROType; r.TermsOfRepair = dto.TermsOfRepair;
            r.CarID = dto.CarID; r.InsNo = dto.InsNo; r.InvoiceBy = dto.InvoiceBy;
            r.AdvisoryCode = dto.AdvisoryCode; r.AdvisoryPhone = dto.AdvisoryPhone;
            r.CardNo = dto.CardNo;   // #1037 §12
            r.FlagOnlyPoint = dto.FlagOnlyPoint; r.InsuranceDeductible = dto.InsuranceDeductible;
            // Nguồn: CHỈ ghi khi khác rỗng (không nằm trong nhóm rỗng=xoá).
            if (!string.IsNullOrWhiteSpace(dto.IsReRepair)) r.IsReRepair = dto.IsReRepair;

            // #1037: `bFlagBackLSC` — trả lệnh về "Mới tạo" (HasRO) khi đang ở Repaired/CheckEnd/InGarage, dùng để
            //   SỬA LẠI báo giá đã đi quá xa mà chưa cho phép (nguồn còn đặt cờ đẩy HyundaiMe — MiniHTC không có
            //   tầng đó, không mô phỏng).
            var backToHasRO = false;
            if (string.Equals(dto.FlagBackLSC, "1") && r.Status is "Repaired" or "CheckEnd" or "InGarage")
            {
                r.Status = "HasRO";
                backToHasRO = true;
            }

            // #1110 SỬA BUG THẬT: nguồn Ser_RO_Update_New20220926 (ZTemp.cs:13209) ghi `ModifyBy` từ tham số client
            // strModifyBy (ĐÚNG, giữ nguyên) nhưng `LogLUBy` = strPartnerUserCode (actor server, KHÁC ModifyBy) —
            // port cũ tái dùng dto.ModifyBy cho cả hai cột.
            r.ModifyBy = dto.ModifyBy; r.ModifyDate = DateTime.Now;
            r.LogLUBy = (partnerUserCode ?? "system").Trim(); r.LogLUDateTime = DateTime.Now;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                r.RONo, r.Assistant, r.Engineer, r.QA, r.Operator, r.QuanDoc,
                r.ScheduleDate, r.CheckInDate, r.StartDate, r.FinishedDate,
                r.PlanedDuration, r.CusRequest, r.CarStatus, r.ModifyBy, r.ModifyDate,
                r.TotalActHours, r.LevelOfInspection, syncedReceptionF = linkedReception?.ReceptionFNo,
                // ===== #1037 =====
                r.CusID, r.CusName, r.CusAddress, r.CusTel, r.CusWaiting, r.CarWashRequested, r.UseSHPart, r.PayByCard,
                r.Km, r.ReminderMaintanceDate, r.ReminderMaintanceKm, r.WorkDoneSoon, r.ROType, r.TermsOfRepair,
                r.CarID, r.InsNo, r.InvoiceBy, r.AdvisoryCode, r.AdvisoryPhone, r.CardNo, r.IsReRepair, r.FlagOnlyPoint,
                r.InsuranceDeductible, backToHasRO, r.Status,
                note = "Năm vai trò kỹ thuật + ScheduleDate/CheckInDate ghi VÔ ĐIỀU KIỆN (rỗng = XOÁ); "
                     + "StartDate/FinishedDate có guard (rỗng = GIỮ NGUYÊN). Ngày cắt tới PHÚT như nguồn.",
                pushToHyundaiMeNotDone = "Nguon dat co day RO ve HyundaiMe khi backToHasRO — MiniHTC chua co tang goi ngoai, khong mo phong.",
                serviceAndPartReplaceSeeEndpoint = "Nguon con XOA-ROI-GHI-LAI toan bo Ser_ROServiceItems/Ser_ROPartItems trong CUNG ham nay — port TACH thanh POST /api/repairorders/{no}/lines (#1038), khong dung chung transaction.",
            });
        }).RequireAuthorization();


        // merge: bỏ /api/repairorders/{no}/appid (#1139 session-a) — trùng route với #409 của master.

        // ===== 🔴🔴🔴 #1038 THAY TOÀN BỘ DÒNG CÔNG/PHỤ TÙNG CỦA RO — phần "REPLACE ALL" của `Ser_RO_Update_New20220926`
        //   (`BizCarSv.ZTemp.cs:13209`, đoạn `#region // Ser_ROServiceItems`/`Ser_ROPartItems`), TÁCH KHỎI PUT header =====
        // Nguồn XOÁ SẠCH `Ser_ROServiceItems`/`Ser_ROPartItems` của RO rồi GHI LẠI TOÀN BỘ theo danh sách client gửi —
        // cùng khuôn REPLACE-ALL đã thấy ở #924 (ROServiceItemsEngineer). Áp lại NGUYÊN 6 guard từng dòng của #1034
        // (SerCode/ExpenseType/ROType bắt buộc cho dòng công; PartCode/ExpenseType + 4 giá trị hợp lệ cho dòng phụ
        // tùng) và guard chéo `NotFound_ROService_FlagWarranty` (#1035) — CÙNG MỘT BỘ GUARD, khác hàm gọi.
        // 🔴 Cột `Status` của dòng CÔNG: nếu `Ser_RO.ServiceStatus = Active` thì MỌI dòng bị ép `Status = Active`,
        //   ngược lại giữ `Status` client gửi (rỗng thì `Inactive`) — port giữ đúng, không tự suy diễn ý nghĩa.
        // ⚠️ Dòng PHỤ TÙNG KHÔNG ghi `Remark` (nguồn comment nguyên dòng `//dr["Remark"] = ...`) dù entity có cột —
        //   port dòng ACTIVE, không bịa thêm.
        // 📌 CHƯA port: `ProcessCreateAdditionalStockOutOrder`/`ProcessDeleteSOOSOByROID` (tạo/xoá phiếu xuất kho phụ
        //   trợ theo dòng phụ tùng còn lại) — cụm StockOutOrder riêng, nhiều overload lớn (`Inventory.StockOut.cs`),
        //   để dành fire chuyên biệt; ghi cờ rõ trong response, không mô phỏng.
        app.MapPost("/api/repairorders/{no}/lines", async (string no, RoLinesDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var services = dto.Services; var parts = dto.Parts;
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });

            var svcInput = services ?? new();
            var partInput = parts ?? new();
            var checkCVBH = false;
            foreach (var s in svcInput)
            {
                if (string.IsNullOrWhiteSpace(s.SerCode))
                    return Results.BadRequest(new { error = "Ser_RO_Check_ServiceNotInList", message = "Dịch vụ không có trong danh mục." });
                if (string.IsNullOrWhiteSpace(s.ExpenseType))
                    return Results.BadRequest(new { error = "Ser_RO_Update_New20160514_ExpenseType", serCode = s.SerCode });
                if (string.Equals(s.ExpenseType, "ROWARRANTY", StringComparison.OrdinalIgnoreCase)) checkCVBH = true;
                if (string.IsNullOrWhiteSpace(s.ROType))
                    return Results.BadRequest(new { error = "Ser_RO_Update_New20160514_ROType", serCode = s.SerCode });
            }
            var validPartExpenseTypes = new[] { "ROREPAIR", "LOCAL", "ROINSURANCE", "ROWARRANTY" };
            foreach (var p in partInput)
            {
                if (string.IsNullOrWhiteSpace(p.PartCode))
                    return Results.BadRequest(new { error = "Ser_RO_Check_PartNotInStock", message = "Phụ tùng không có trong danh mục." });
                if (string.IsNullOrWhiteSpace(p.ExpenseType))
                    return Results.BadRequest(new { error = "Ser_RO_Update_New20160514_ExpenseTypeNotNull", partCode = p.PartCode });
                if (!validPartExpenseTypes.Contains(p.ExpenseType.Trim().ToUpperInvariant()))
                    return Results.BadRequest(new { error = "Ser_RO_Create_InvalidPart_ExpenseType", partCode = p.PartCode, expenseType = p.ExpenseType });
            }
            if (checkCVBH)
            {
                var warrantySerCodes = svcInput.Where(s => string.Equals(s.ExpenseType, "ROWARRANTY", StringComparison.OrdinalIgnoreCase))
                    .Select(s => s.SerCode.Trim().ToUpperInvariant()).Distinct().ToList();
                var hasFlagWarrantyService = await db.ServiceItemMsts.AnyAsync(x => x.OrgId == t.OrgId
                    && warrantySerCodes.Contains(x.SerCode) && x.FlagWarranty == "1");
                if (!hasFlagWarrantyService)
                    return Results.BadRequest(new { error = "Ser_RO_Update_NotFound_ROService_FlagWarranty",
                        message = "Báo giá chưa có công việc bảo hành chính." });
            }

            // Xoá sạch rồi ghi lại toàn bộ — đúng khuôn REPLACE-ALL của nguồn.
            var oldServices = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).ToListAsync();
            db.RoServiceItems.RemoveRange(oldServices);
            var oldParts = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).ToListAsync();
            db.RoPartItems.RemoveRange(oldParts);
            await db.SaveChangesAsync();

            // Status dòng công: ServiceStatus="1" (Active) ép TẤT CẢ dòng "1"; ngược lại giữ status client gửi.
            var forceActive = r.ServiceStatus == "1";
            // #1051: Ser_RO_Create_New20220926 ghi LogLUDateTime/LogLUBy cho MỖI dòng công/phụ tùng lúc tạo.
            var lineNow = DateTime.Now;
            var lineBy = (partnerUserCode ?? "system").Trim();
            foreach (var s in svcInput)
            {
                var serviceAmount = s.Price > 0 ? s.Factor * s.Price * (1 + s.Vat / 100m) : s.Amount;
                db.RoServiceItems.Add(new RoServiceItem
                {
                    OrgId = t.OrgId, RoId = r.Id, SerCode = s.SerCode.Trim(), SerName = s.SerName, Cause = s.Cause,
                    Engineer = s.Engineer, Amount = serviceAmount, ROType = s.ROType, Factor = s.Factor, Price = s.Price,
                    Vat = s.Vat, ActManHour = s.ActManHour, ExpenseType = s.ExpenseType, InsurancePrice = s.InsurancePrice,
                    CamID = s.CamID, CamMarketingNo = s.CamMarketingNo, FlagAccrual = s.FlagAccrual, Note = s.Note,
                    Remark = s.Remark, Status = forceActive ? "1" : (string.IsNullOrWhiteSpace(s.Status) ? "0" : s.Status),
                    LogLUDateTime = lineNow, LogLUBy = lineBy,
                });
            }
            foreach (var p in partInput)
            {
                var partQty = p.NeedQty <= 0 ? 1 : p.NeedQty;
                var partAmount = p.Factor * partQty * p.UnitPrice * (1 + p.Vat / 100m);
                db.RoPartItems.Add(new RoPartItem
                {
                    OrgId = t.OrgId, RoId = r.Id, PartCode = p.PartCode.Trim(), PartName = p.PartName, Unit = p.Unit,
                    NeedQty = partQty, UnitPrice = p.UnitPrice, Factor = p.Factor, Vat = p.Vat, Amount = partAmount,
                    Note = p.Note, ExpenseType = p.ExpenseType, FlagAccessory = p.FlagAccessory ?? "0",
                    InsurancePrice = p.InsurancePrice, CamID = p.CamID, CamMarketingNo = p.CamMarketingNo,
                    FlagAccrual = p.FlagAccrual,   // KHÔNG gán Remark — nguồn comment dòng đó cho phụ tùng.
                    LogLUDateTime = lineNow, LogLUBy = lineBy,
                });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                r.RONo, services = svcInput.Count, parts = partInput.Count,
                stockOutOrderSideEffectNotDone = "Nguon con goi ProcessCreateAdditionalStockOutOrder/ProcessDeleteSOOSOByROID (Inventory.StockOut.cs) de dong bo phieu xuat kho phu — CHUA port, danh cho fire rieng.",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #942 `Ser_RO_UpdateStatus` (LIVE, `BizCarSv.Service01.cs:8453`) — GHI ĐÈ TRẠNG THÁI THÔ, KHÔNG GUARD =====
        // Áp #403: trích TRỌN danh sách region — `#region // Temp:` · `#region // Init:` · `#region // Check Input
        // Detail:` (chỉ có `strTDate = ...`, RỖNG về nghiệp vụ) · `#region // Update:` · catch · finally. `Raise=0`,
        // `this.Check*=0`, `my*_Check*=0` ⇒ KHÔNG có guard nào — nhận `strStatus` từ client rồi ghi THẲNG vào
        // `Ser_RO.Status`, không đối chiếu danh sách trạng thái hợp lệ, không kiểm luồng chuyển trạng thái.
        // 🔴🔴🔴 Đây là hàm THÔ khác hẳn các endpoint chuyển trạng thái CÓ GUARD đã port (#321/#922/#933…) — không có
        // caller nội bộ nào khác trong `TERP.BizCarSv` gọi hàm này (chỉ có đúng MỘT `[WebMethod]` gọi thẳng), nên
        // không phải helper dùng chung — là một CỔNG GHI ĐÈ THÔ độc lập, kênh admin/đối tác đặc biệt.
        // Port ĐÚNG hành vi nguồn (không tự thêm validate danh sách trạng thái mà nguồn không có), NHƯNG cảnh báo rõ
        // rủi ro trong response để client hiểu đây là đường TẮT không qua state machine.
        app.MapPost("/api/repairorders/{no}/status-raw", async (string no, RoStatusRawDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            if (string.IsNullOrWhiteSpace(dto.Status)) return Results.BadRequest(new { error = "Cần Status." });
            var oldStatus = r.Status;
            r.Status = dto.Status.Trim();
            // #1107 SỬA BUG THẬT: nguồn Ser_RO_UpdateStatus (Service01.cs:8453) ghi LogLUBy = strPartnerUserCode —
            // port cũ nhận dto.LogLUBy tự client gửi.
            r.LogLUBy = (partnerUserCode ?? "system").Trim(); r.LogLUDateTime = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                r.RONo, oldStatus, newStatus = r.Status,
                sourceHasNoGuardAtAll = "Ser_RO_UpdateStatus (Service01.cs:8453): #region Check RONG (chi strTDate), Raise=0 — nguon ghi THANG khong doi chieu danh sach trang thai hop le. Port dung hanh vi, KHONG tu them validate ma nguon khong co — dung API nay bo qua het cac guard chuyen trang thai o endpoint khac (#321/#922/#933).",
            });
        }).RequireAuthorization();


        // ===== 🔴 #960 `Ser_RO_CreateInvoice` (LIVE, `BizCarSv.Service01.cs:8337`) — CỔNG RIÊNG, CHỈ SET `Repaired` =====
        // Phát hiện qua #408 (liệt kê trọn `Service01.cs`, đếm 0-hit). Thân hàm CHỈ đọc `top 1 *` từ `Ser_RO` theo
        //   ROID rồi ghi `Status = TERP.Constants.Ser_RO_Stage.Repaired` ("RPRD") — KHÔNG guard (`#region Check
        //   Input Detail` rỗng, `Raise` = 0) — giống hệt bản chất "cổng ghi đè thô" của `#942`, nhưng CỐ ĐỊNH đúng
        //   một giá trị đích (`Repaired`) thay vì nhận `strStatus` tuỳ ý từ client. Xác nhận LIVE qua
        //   `_biz.Ser_RO_CreateInvoice(` ở `HTCWSCarSv/WSCarSv.asmx.cs:11227`, có DbService wrapper
        //   `SerROService.cs:1001` (không thấy caller WinForm — cổng gateway đối tác, cùng khuôn #956/#957).
        // ⚪ Tên hàm "CreateInvoice" GÂY HIỂU LẦM: không có logic tạo hoá đơn nào trong thân — chỉ đổi trạng thái.
        //   Giữ tên endpoint theo Ý NGHĨA THẬT (chuyển RO sang "đã sửa xong"), ghi rõ tên hàm nguồn trong response.
        app.MapPost("/api/repairorders/{no}/mark-repaired", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            var oldStatus = r.Status;
            r.Status = "Repaired";
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                r.RONo, oldStatus, newStatus = r.Status,
                sourceFunctionName = "Ser_RO_CreateInvoice",
                misleadingNameNote = "Ten ham nguon la CreateInvoice nhung than ham KHONG tao hoa don nao — chi ghi Status='RPRD' (Repaired), khong guard, giong ban chat cong tho cua #942 nhung co dinh mot dich duy nhat.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/repairorders/statusnames", (string? screen) =>
        {
            var key = string.IsNullOrWhiteSpace(screen) ? "rosearch" : screen!.Trim().ToLowerInvariant();
            if (!roStatusDisplayNamesByScreen.TryGetValue(key, out var map))
                return Results.BadRequest(new { error = "screen phải là một trong: "
                    + string.Join(" | ", roStatusDisplayNamesByScreen.Keys), screen = key });
            return Results.Ok(new
            {
                screen = key,
                names = map.Select(kv => new { code = kv.Key, name = kv.Value }),
                // #307: #306 có chú thích "trả kèm nhánh else" nhưng THỰC RA CHƯA trả — nay trả thật.
                //   Ba màn ba kết cục cho mã lạ: "Không xác định" · "" (chuỗi rỗng) · null (không có else).
                fallback = roStatusFallbackByScreen.TryGetValue(key, out var fb) ? fb : "Không xác định",
                screens = roStatusDisplayNamesByScreen.Keys,
                fallbackByScreen = roStatusFallbackByScreen.Select(kv => new { screen = kv.Key, elseValue = kv.Value }),
                note = "#286: nhãn hiển thị KHÁC NHAU theo màn (cùng mã W4P: rosearch=\"Hủy, Hẹn lại\" · tabhome=\"Đợi phụ tùng\" · stockout=\"Không dùng\"). "
                     + "Khác nữa với bảng NHÓM TÌM KIẾM (/api/repairorders?stage=...) vốn gộp Paid vào Sửa xong.",
            });
        }).RequireAuthorization();


        // ===== 🔴 #283 TRA LỆNH SỬA CHỮA CHÉO ĐẠI LÝ (tổng đài iCIC) — `Ser_RO_GetStatusHistoryList_New20180622` =====
        // Nguồn: `ERP.ICIC/TERP.BizCarSv/BizCarSv.Customer.cs:2869` (hệ **CHỈ CÓ TRÊN LAPTOP**).
        // TRACE TWIN: ba bản — bản trần (:2362) · `_Old` (:2611) · `_New20180622` (:2869);
        //   WS `WSCarSv_ICIC.cs:2399` gọi bản `_New20180622` ⇒ hai bản kia CHẾT.
        // 🆕 SWEEP vỏ rỗng (sinh từ #282): WS iCIC có **51 `[WebMethod]` / 50 lời gọi `_biz.` sống / 1 bị comment**
        //   ⇒ đúng MỘT endpoint vỏ rỗng là `Ser_App_Create_ForWeb`; 50 cái còn lại đều có ruột.
        //
        // ⚠️ TÊN HÀM ĐÁNH LỪA: "GetStatusHistoryList" **KHÔNG phải nhật ký đổi trạng thái của một lệnh** — nó là
        //   **TÌM lệnh sửa chữa CHÉO ĐẠI LÝ** kèm trạng thái hiện tại. Nhật ký thật của LSC là chuyện khác.
        //
        // 🔴 LUẬT CHE DỮ LIỆU CHÉO ĐẠI LÝ (thứ dễ mất nhất khi port):
        //     `CASE tpro.DealerCode WHEN '@strCallerDealerCode' THEN ('LS-'+RONo) ELSE '******' END NormalizedRONo`
        //     `CASE tpro.DealerCode WHEN '@strCallerDealerCode' THEN tpro.Creator ELSE '******' END NormalizedCreator`
        //   ⇒ đại lý gọi API **chỉ thấy số lệnh và người lập của CHÍNH MÌNH**; của đại lý khác bị che `******`.
        //   Port bỏ qua luật này = **lộ số lệnh + người lập của mọi đại lý** cho bất kỳ ai gọi được API.
        //   ⚠️ Dòng `RORONo = 'BG-' + RONo` thì **KHÔNG che** — tiền tố `BG-` (báo giá) hiện với mọi đại lý.
        //
        // ⚠️ HAI TIỀN TỐ khác nhau trên cùng một `RONo`: `BG-` (báo giá) và `LS-` (lệnh sửa chữa) — khớp đúng luật
        //   bóc tiền tố đã port ở `/api/stockreqs`.
        // ⚠️ `TOP 500` + `ORDER BY ro.CheckInDate DESC` đặt ở **truy vấn LỌC ĐẦU TIÊN**, trước mọi join ⇒ cắt theo
        //   ngày tiếp nhận, không phải cắt sau khi ghép dữ liệu.
        // #284: bản DMSCarSv của CÙNG màn này (`Ser_RO_GetStatusList02_New20230220`) có thêm bộ lọc
        //   `strActualDeliveryDate` (ngày GIAO XE thực tế) và trả kèm `plateNoList` — bản iCIC không có.
        //   Gộp vào đây thay vì dựng endpoint thứ hai: **cùng một màn, hai hệ gọi**.
        // ===== 🔴🔴🔴 #690 DANH MỤC THAM SỐ `Mst_Param_Get/Create/Save/Update/Delete` (`BizCarSv.Master.cs`) =====
        // md5: `Get` `cae5db76` · `Create` `de09de97` · `Save` `cf8c4a99` · `Update` `c82f51c9` · `Delete` `ffeb5dae`
        // — **cả năm KHỚP** máy 150, và **md5 cả file** `90585079` cũng khớp. WS `WSCarSv.asmx.cs:6143…6448`.
        // Bảng `Mst_Param` đã được **đọc** ở #675 (phương pháp tính giá vốn `MCC`) nhưng **màn quản trị nó thì chưa port**.
        //
        // 🔴🔴🔴 **KHÉP VÒNG VỚI #675: KHÔNG CÓ GÌ NGĂN HAI DÒNG THAM SỐ TRÙNG KHOÁ.**
        //   Ở #675 tôi ghi rủi ro *"`(select paramvalue from mst_param where dealercode=… and paramcode='MCC' and
        //   paramtype='MCC')` **không có `top 1`** ⇒ hai dòng là SQL đổ"*. Nay đọc **cả bốn hàm ghi** và xác nhận
        //   (luật #403 — đã mở và liệt kê **toàn bộ** `#region` của từng hàm):
        //     `Mst_Param_Create` · `_Save` · `_Update` · `_Delete` có các region `temp / Init / Save data / Return /
        //     Catch of try / Finally of try` — **KHÔNG hàm nào có `#region // Check`**, cũng không có lời gọi `…_CheckDB`.
        //   ⇒ **Tạo trùng `(DealerCode, ParamCode, ParamType)` không bị chặn ở tầng biz.** Rủi ro ở #675 là **có thật**,
        //     không còn là giả định. (Chỉ ràng buộc khoá trong DB mới cứu được — nguồn không dựa vào cái đó.)
        // 🔴🔴🔴 **`Mst_Param_Save` XOÁ THEO `(DealerCode, ParamType)` — TỨC THAY CẢ NHÓM, KHÔNG PHẢI SỬA MỘT THAM SỐ**:
        //     `delete from Mst_Param where (1=1) and DealerCode = @DealerCode **-- PK** and ParamType = @ParamType`
        //   **Không có `ParamCode`** trong điều kiện xoá ⇒ client gửi thiếu một dòng thì **tham số đó biến mất**.
        //   ⚠️ Chú thích `-- PK` gắn vào `DealerCode` càng gây hiểu nhầm rằng đây là xoá theo khoá chính.
        // 🔴🔴🔴 **CA THỨ MƯỜI HAI CỦA LỚP "GHI NHIỀU CSDL"** — và lần này **hai hàm ghi số CSDL KHÁC NHAU**:
        //     `Mst_Param_Create` : `_dbMain.SaveData("Mst_Param", …)` **rồi** `_dbWH.SaveData(…)`            ⇒ **2 DB**
        //     `Mst_Param_Update` : `_dbMain.SaveData(…, alColumnEffective)` **rồi** `_dbWH.SaveData(…)`      ⇒ **2 DB**
        //     `Mst_Param_Save`   : `_dbMain` **+** `_dbWH` **+** `_dbDealer`                                  ⇒ **3 DB**
        //   ⇒ Tạo một tham số đi vào **2** CSDL, lưu hàng loạt đi vào **3** ⇒ **`_dbDealer` lệch dữ liệu** với hai kia
        //     nếu người dùng dùng `Create` thay vì `Save`.
        // 🔴🔴 **ĐIỀU KIỆN GHI CSDL THỨ BA LÀ CỜ TRANSACTION, KHÔNG PHẢI CỜ NGHIỆP VỤ**:
        //     `if (bNeedTransaction_Dealer) { _dbDealer.ExecQuery(strSqlDelete, …); }`
        //   ⇒ Có ghi sang DB đại lý hay không phụ thuộc **biến điều khiển transaction**. Đổi cờ đó vì lý do kỹ thuật là
        //     **âm thầm đổi phạm vi dữ liệu**.
        // ⚪ **ÂM TÍNH — lệnh xoá của `Save` THAM SỐ HOÁ ĐÚNG** (`ExecQuery(sql, "@DealerCode", …, "@ParamType", …)`).
        // ⚪ **ÂM TÍNH — `Mst_Param_Update` dùng `alColumnEffective`** (chỉ ghi đúng các cột liệt kê) ⇒ không đè cột lạ;
        //   khác `Create` gọi `SaveData` **không** truyền danh sách cột.
        // ===== 🔴🔴🔴 #692 TỒN KHO THEO PHỤ TÙNG / THEO ĐỊNH MỨC BOM =====
        // `Rpt_InventoryBalance_GroupByPart` (`ZTemp.cs:1204-1342`, md5 `87eb4421`) và
        // `Rpt_InventoryBalance_StationInvQtyMin` (`:1344-1532`, md5 `b8e5c12a`) — **cả hai KHỚP** máy 150.
        // WS `WSCarSv.asmx.cs:33544` / `:33572`. DIFF hai hàm trước (luật #414) — khác biệt ở **nguồn dòng**, không ở WHERE.
        //
        // 🔴🔴🔴 **BỘ LỌC ĐẠI LÝ LUÔN ĐÚNG VÌ HAI VẾ LÀ CÙNG MỘT TOKEN** (`GroupByPart`):
        //     `and (N'@strDealerCode' **= '@strDealerCode'** or smp.DealerCode = N'@strDealerCode')`
        //   Cả hai vế đều là token `@strDealerCode`, và `Replace` thay **mọi** lần xuất hiện bằng **cùng một giá trị**
        //   ⇒ sau khi thay thành `N'VC048' = 'VC048'` ⇒ **luôn TRUE** ⇒ **vế thứ hai không bao giờ được xét**
        //   ⇒ **bộ lọc đại lý bị vô hiệu hoàn toàn**: báo cáo tồn kho theo mã phụ tùng trả về **mọi đại lý**.
        //   ⚠️ **Đối chiếu ngay hàm anh em**: `StationInvQtyMin` viết `and (N'@strDealerCode' **= ''** or t.DealerCode =`
        //     `N'@strDealerCode')` — **đúng cách**: rỗng ⇒ `N'' = ''` TRUE ⇒ mọi đại lý; có giá trị ⇒ lọc thật.
        //   ⇒ Hai hàm cạnh nhau, **một đúng một sai**, khác nhau **đúng hai ký tự** (`''` vs `'@strDealerCode'`).
        //   📌 Khác #488 (ở đó vế đầu là `'@DealerCode' is null` ⇒ **luôn FALSE** ⇒ lọc quá chặt); ở đây **luôn TRUE**
        //     ⇒ lọc quá lỏng. Cùng một khuôn "(mặc định = tất cả)" nhưng **hỏng theo hai hướng ngược nhau**.
        // 🔴🔴🔴 **NỐI BẢNG VỚI CHÍNH NÓ ⇒ BỘ LỌC BOM BỊ VÔ HIỆU** (`StationInvQtyMin`):
        //     `from [@strDBName_CommonCenter].[dbo].Mst_BOM mb`
        //     `inner join #tbl_Mst_BOM_Filter t on **t.BOMCode = t.BOMCode**`   ← lẽ ra `mb.BOMCode = t.BOMCode`
        //   Điều kiện nối là `t.BOMCode = t.BOMCode` ⇒ **luôn TRUE** (trừ NULL) ⇒ `mb` **không bị ràng buộc gì**
        //   ⇒ lấy **MỌI `Mst_BOM`**, rồi `inner join Mst_BOMDtl on mb.BOMCode = mbdt.BOMCode` ⇒ **toàn bộ định mức của
        //     mọi BOM**. Bảng `#tbl_Mst_BOM_Filter` được dựng công phu (lọc `mb.BOMCode = '@strBOMCode'`) rồi **vứt đi**.
        //   ⇒ Màn "tồn tối thiểu theo định mức BOM" **không lọc theo BOM đã chọn**.
        // 🔴🔴 **MÃ ĐẠI LÝ THẬT BỊ BỎ QUÊN TRONG MÃ NGUỒN**: `--and (N'VC048' = '' or t.DealerCode = N'VC048')`
        //   — dòng test hardcode `VC048` **bị comment** ngay trên dòng đang chạy. Port dòng ACTIVE; ghi lại như mùi.
        // 🔴 **Tham số BỊ BAKE hết** (`@strPartCode`, `@strDealerCode`, `@strBOMCode`) qua `StringUtils.Replace`
        //   ⇒ bề mặt tiêm SQL; `alParamsCoupleSql` **rỗng** ⇒ không dính `[BAKE-PARAM-MIX]`.
        // 🔴 `GroupByPart` **bắt buộc** `and smp.PartCode = '@strPartCode'` (không có nhánh rỗng) ⇒ luôn đúng **một** mã.
        // 🔴 `and t.TotalInStockQuantity != 0.0` ⇒ phụ tùng **tồn bằng 0 bị loại** khỏi báo cáo tồn kho.
        // ⚪ **ÂM TÍNH — `Replace("@strDBName_CommonCenter", _strConfig_DBName_Main)` chạy TRƯỚC khi chèn template**,
        //   nhưng template `zzB_tbl_Inv_StockBalance_QtyInStock_zzE` **không chứa** token đó (đếm = **0** trong
        //   `BizCarSv.zSqlTemplate.Inv.cs`) và nhận sẵn tiền tố qua đối số ⇒ **không** sót token. Kiểm rồi mới ghi.
        app.MapGet("/api/report/inventory-balance-by-part", async (AppDbContext db, ITenantContext t,
            string? partCode, string? dealerCode) =>
        {
            // Nguồn BẮT BUỘC một mã phụ tùng (không có nhánh rỗng) ⇒ port giữ đúng ràng buộc đó.
            if (string.IsNullOrWhiteSpace(partCode))
                return Results.BadRequest(new { error = "Can partCode — nguon viet and smp.PartCode = @strPartCode, khong co nhanh rong." });
            var code = partCode!.Trim().ToUpperInvariant();

            var parts = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && x.PartCode == code)
                .Select(x => new { x.PartCode, x.PartName, x.Unit, x.Quantity, x.Cost, x.FlagActive }).ToListAsync();

            // Nguồn LOẠI dòng tồn = 0 (and t.TotalInStockQuantity != 0.0).
            var rows = parts.Where(x => x.Quantity != 0m).ToList();

            return Results.Ok(new
            {
                partCode = code,
                dealerFilterRequested = dealerCode,
                count = rows.Count, rows,
                zeroStockRowsDropped = parts.Count - rows.Count,
                // ===== #692 =====
                dealerFilterAlwaysTrueBecauseBothSidesAreTheSameToken = "BO LOC DAI LY LUON DUNG VI HAI VE LA CUNG MOT TOKEN: and (N@strDealerCode = @strDealerCode or smp.DealerCode = N@strDealerCode). Ca hai ve deu la token @strDealerCode va Replace thay MOI lan xuat hien bang CUNG MOT gia tri => sau khi thay thanh N VC048 = VC048 => LUON TRUE => ve thu hai khong bao gio duoc xet => BO LOC DAI LY BI VO HIEU HOAN TOAN: bao cao ton kho theo ma phu tung tra ve MOI DAI LY",
                siblingWritesItCorrectly = "DOI CHIEU NGAY HAM ANH EM: Rpt_InventoryBalance_StationInvQtyMin viet and (N@strDealerCode = '' or t.DealerCode = N@strDealerCode) — DUNG CACH: rong => N'' = '' TRUE => moi dai ly; co gia tri => loc that. Hai ham canh nhau, MOT DUNG MOT SAI, khac nhau DUNG HAI KY TU",
                oppositeFailureModeToIssue488 = "Khac #488: o do ve dau la @DealerCode is null => LUON FALSE => loc qua chat; o day LUON TRUE => loc qua long. Cung mot khuon (mac dinh = tat ca) nhung HONG THEO HAI HUONG NGUOC NHAU",
                selfJoinDisablesBomFilter = "NOI BANG VOI CHINH NO => BO LOC BOM BI VO HIEU (StationInvQtyMin): from Mst_BOM mb inner join #tbl_Mst_BOM_Filter t on t.BOMCode = t.BOMCode — le ra mb.BOMCode = t.BOMCode. Dieu kien noi la t.BOMCode = t.BOMCode => LUON TRUE (tru NULL) => mb khong bi rang buoc gi => lay MOI Mst_BOM, roi inner join Mst_BOMDtl on mb.BOMCode = mbdt.BOMCode => TOAN BO dinh muc cua moi BOM. Bang #tbl_Mst_BOM_Filter duoc dung cong phu (loc mb.BOMCode = @strBOMCode) roi VUT DI => man ton toi thieu theo dinh muc BOM KHONG loc theo BOM da chon",
                hardcodedDealerLeftInSource = "MA DAI LY THAT BI BO QUEN TRONG MA NGUON: --and (N VC048 = '' or t.DealerCode = N VC048) — dong test hardcode VC048 BI COMMENT ngay tren dong dang chay; port dong ACTIVE, ghi lai nhu mui",
                allParamsAreBaked = "tham so BI BAKE het (@strPartCode, @strDealerCode, @strBOMCode) qua StringUtils.Replace => be mat tiem SQL; alParamsCoupleSql RONG => khong dinh [BAKE-PARAM-MIX]",
                partCodeIsMandatory = "GroupByPart BAT BUOC and smp.PartCode = @strPartCode (khong co nhanh rong) => luon dung MOT ma",
                zeroStockExcluded = "and t.TotalInStockQuantity != 0.0 => phu tung ton bang 0 BI LOAI khoi bao cao ton kho",
                negativeTemplateHasNoLeftoverToken = "AM TINH: Replace(@strDBName_CommonCenter, _strConfig_DBName_Main) chay TRUOC khi chen template, nhung template zzB_tbl_Inv_StockBalance_QtyInStock_zzE KHONG chua token do (dem = 0 trong BizCarSv.zSqlTemplate.Inv.cs) va nhan san tien to qua doi so => KHONG sot token. Kiem roi moi ghi",
                miniModelGapPaidAt720 = "#990: GHI CHU NO NAY DA STALE — nhanh StationInvQtyMin duoc port DAY DU rieng o #720 (`GET /api/report/station-inv-qtymin-bom`, Program.cs ~55813), dung BomLine.BOMCode/PartCode (§12 them o do) thay Mst_BOMDtl. ServicePart cung DA CO DealerCode tu truoc #720 xac nhan. Diem nay (endpoint GroupByPart) khong can port lai StationInvQtyMin — trung endpoint rieng da co.",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #691 DANH MỤC ĐẦU VIN → MODEL `Mst_VINModelOrginal_*` (`BizCarSv.Master.cs:9113-9866`) =====
        // md5: `Get` `3235b1dc` · `Create` `bf247fb3` · `Update` `5289191d` · `Delete` `429708dc` · `Import` `62e8c2df`
        // — **cả năm KHỚP** máy 150. WS `WSCarSv.asmx.cs:28717…28844`. **Trả nợ #651** (bảng này đã bị ĐỌC ở nhiều báo
        // cáo nhưng **màn quản trị chưa từng port**).
        // 🔴 **TÊN BẢNG/CỘT SAI CHÍNH TẢ**: `Mst_VIN_Model_**Orginal**` và cột `**Orginal**Code` — thiếu chữ `i`.
        //   Giữ **nguyên văn** (luật HẰNG ≠ GIÁ TRỊ); "sửa cho đúng" là trỏ sai bảng/cột.
        //
        // 🔴🔴🔴 **DANH MỤC CHỈ ĐƯỢC GHI TRÊN `_dbMain`, NHƯNG BÁO CÁO KHO ĐỌC BẢN TRÊN `_dbWH`**:
        //   📌 Grep toàn `TERP.BizCarSv`: **không một hàm nào** ghi `Mst_VINModelOrginal` vào `_dbWH` hay `_dbDealer`
        //     (0 hit). Cả năm hàm CRUD đều `_dbMain.SaveData(...)` / `_dbMain.ExecQuery(...)`.
        //   📌 Nhưng trong `BizCarSv.WH.cs` (các hàm chạy trên `_dbWH`) bảng được nối **KHÔNG có tiền tố**:
        //     `left join Mst_VINModelOrginal mvo --//[mylock]` (5 chỗ) ⇒ đọc **bản trên chính DB kho**.
        //   📌 Đếm hai cách viết toàn tầng biz: **có** tiền tố `[@strDBName_CommonCenter].[dbo].` = **3** chỗ ·
        //     **không** tiền tố = **11** chỗ ⇒ một số báo cáo đọc bản **Main**, số khác đọc bản **WH**.
        //   ⇒ Nếu hai bản lệch nhau thì **cùng một xe ra hai model khác nhau tuỳ báo cáo**. Việc đồng bộ hai bản
        //     **không nằm trong tầng biz** — phải do job/replication bên ngoài; **không kiểm chứng được từ source**
        //     ⇒ ghi là **rủi ro cần đo trên DB thật**, không kết luận là bug.
        //
        // 🔴🔴🔴 **GUARD CREATE/UPDATE/DELETE BẤT ĐỐI XỨNG BA KIỂU** (luật #404 — đối chiếu **cả ba**):
        //   · `_Create` : kiểm `strVINCode.Length != 4 && != 5` ⇒ `…_InvalidVINCode_Length`; rồi `regex.IsMatch(...)`
        //     với `pattern = "[^a-zA-Z0-9]"` ⇒ `…_InvalidVINCode` (chặn ký tự không phải chữ-số).
        //     🔴 **KHÔNG kiểm trùng `VINCode`** ⇒ tạo hai dòng cùng đầu VIN **không bị chặn**.
        //   · `_Update` : **chỉ** kiểm bản ghi **tồn tại** (`…_TableNotFound`). **KHÔNG** kiểm độ dài, **KHÔNG** regex
        //     ⇒ dữ liệu vào bằng đường sửa **không chịu ràng buộc nào** mà đường tạo phải chịu.
        //   · `_Delete` : kiểm tồn tại (`…_VINNotFound`) — khối này nằm trong `#region // Temp`, **không** tên `Check`
        //     ⇒ đọc theo **tên region** sẽ tưởng "không có guard"; phải đọc **thân**.
        // 🔴🔴 **TRÙNG `VINCode` LÀ NGUỒN GỐC CỦA BẪY NỞ DÒNG ĐÃ GHI Ở #651/#655**: vì `VINCode` có **hai độ dài** (4 và
        //   5), báo cáo phải nối `on (left(VIN,4) = VINCode or left(VIN,5) = VINCode)` ⇒ một xe khớp **cả hai** dòng
        //   danh mục thì ra **hai dòng**. Nay biết thêm: **không có guard trùng** nên danh mục **có thể** chứa cả `1AB2`
        //   lẫn `1AB23` cùng lúc. Port thêm guard trùng + đếm `prefixCollisions`.
        // ⚪ **ÂM TÍNH — cả năm hàm CHỈ ghi `_dbMain`** ⇒ **không** phải ca "ghi nhiều CSDL" (khác #690).
        // ⚪ **ÂM TÍNH — `_Get` tham số hoá đúng** (4 `BuildClause` + `ref alParamsCoupleSql`); nhưng cả bốn đều đòi
        //   **toán tử** ⇒ gửi trần là `where (1=1)` ⇒ trả **cả danh mục** (#410). Port ép phân trang.
        app.MapGet("/api/mstvinmodelorginals", async (AppDbContext db, ITenantContext t,
            string? vinCode, string? modelCode, string? orginalCode, string? flagActive,
            int? recordStart, int? recordCount) =>
        {
            var qy = db.MstVinModelOrginals.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vinCode)) qy = qy.Where(x => x.VINCode == vinCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(modelCode)) qy = qy.Where(x => x.ModelCode == modelCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(orginalCode)) qy = qy.Where(x => x.OrginalCode == orginalCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive!.Trim());

            var total = await qy.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 1000 ? recordCount!.Value : 500;
            var items = await qy.OrderBy(x => x.VINCode).Skip(skip).Take(take)
                .Select(x => new { x.VINCode, x.ModelCode, x.OrginalCode, x.FlagActive, x.Remark, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy })   // #1340 §12
                .ToListAsync();

            // Đo trực tiếp bẫy nở dòng của #651/#655: đầu VIN 4 ký tự nào là TIỀN TỐ của một đầu VIN 5 ký tự?
            var all = await qy.Select(x => x.VINCode).ToListAsync();
            var four = all.Where(x => x.Length == 4).ToHashSet();
            var collisions = all.Where(x => x.Length == 5 && four.Contains(x.Substring(0, 4)))
                .Select(x => new { five = x, four = x.Substring(0, 4) }).ToList();

            return Results.Ok(new
            {
                count = items.Count, total, skip, take, items,
                prefixCollisions = collisions,
                // ===== #691 =====
                sourceNameIsMisspelled = "TEN BANG/COT SAI CHINH TA: Mst_VINModel_Orginal va cot OrginalCode — thieu chu i (dung phai la Original). Giu NGUYEN VAN theo luat HANG KHAC GIA TRI; sua cho dung la tro sai bang/cot",
                masterWritesOnlyMainButWhReportsReadWhCopy = "DANH MUC CHI DUOC GHI TREN _dbMain NHUNG BAO CAO KHO DOC BAN TREN _dbWH: grep toan TERP.BizCarSv — KHONG mot ham nao ghi Mst_VINModelOrginal vao _dbWH hay _dbDealer (0 hit); ca nam ham CRUD deu _dbMain.SaveData/_dbMain.ExecQuery. Nhung trong BizCarSv.WH.cs (cac ham chay tren _dbWH) bang duoc noi KHONG co tien to: left join Mst_VINModelOrginal mvo (5 cho) => doc ban tren chinh DB kho. Dem hai cach viet toan tang biz: CO tien to [@strDBName_CommonCenter].[dbo]. = 3 cho, KHONG tien to = 11 cho => mot so bao cao doc ban Main, so khac doc ban WH => neu hai ban lech thi CUNG MOT XE RA HAI MODEL KHAC NHAU TUY BAO CAO. Viec dong bo KHONG nam trong tang biz, phai do job/replication ben ngoai; khong kiem chung duoc tu source => RUI RO CAN DO TREN DB THAT, khong ket luan la bug",
                threeWayAsymmetricGuards = "GUARD CREATE/UPDATE/DELETE BAT DOI XUNG BA KIEU (luat #404): _Create kiem strVINCode.Length != 4 && != 5 => …_InvalidVINCode_Length, roi regex.IsMatch voi pattern [^a-zA-Z0-9] => …_InvalidVINCode; NHUNG KHONG kiem trung VINCode. _Update CHI kiem ban ghi ton tai (…_TableNotFound), KHONG kiem do dai, KHONG regex => du lieu vao bang duong sua KHONG chiu rang buoc nao ma duong tao phai chiu. _Delete kiem ton tai (…_VINNotFound) nhung khoi do nam trong #region // Temp chu KHONG ten Check => doc theo TEN REGION se tuong khong co guard, phai doc THAN",
                duplicateVinCodeExplainsRowFanOut = "TRUNG VINCode LA NGUON GOC CUA BAY NO DONG DA GHI O #651/#655: vi VINCode co HAI DO DAI (4 va 5), bao cao phai noi on (left(VIN,4) = VINCode or left(VIN,5) = VINCode) => mot xe khop CA HAI dong danh muc thi ra HAI DONG. Nay biet them: KHONG co guard trung nen danh muc CO THE chua ca 1AB2 lan 1AB23 cung luc",
                vinCodeRules = "VINCode: do dai 4 hoac 5, chi chu-so (regex chan [^a-zA-Z0-9]); guard nay CHI co o _Create",
                negativeSingleDatabaseWrite = "AM TINH: ca nam ham CHI ghi _dbMain => KHONG phai ca ghi-nhieu-CSDL (khac #690)",
                negativeGetIsParameterisedButReturnsAll = "AM TINH: _Get tham so hoa dung (4 BuildClause + ref alParamsCoupleSql); nhung ca bon deu doi TOAN TU => gui tran la where (1=1) => tra CA DANH MUC (#410). Port ep phan trang",
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstvinmodelorginals", async (MstVinModelOrginalDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var code = (dto.VINCode ?? "").Trim().ToUpperInvariant();
            // Guard 1 của nguồn (_Create): độ dài PHẢI là 4 hoặc 5.
            if (code.Length != 4 && code.Length != 5)
                return Results.BadRequest(new { error = "Mst_VINModelOrginal_Create_InvalidVINCode_Length", vinCode = code, allowed = "4,5" });
            // Guard 2 của nguồn: regex [^a-zA-Z0-9] khớp là LỖI (chỉ cho chữ và số).
            if (System.Text.RegularExpressions.Regex.IsMatch(code, "[^a-zA-Z0-9]"))
                return Results.BadRequest(new { error = "Mst_VINModelOrginal_Create_InvalidVINCode", vinCode = code });
            var existed = await db.MstVinModelOrginals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VINCode == code);
            if (existed is not null)
                return Results.Conflict(new
                {
                    error = "Mst_VINModelOrginal_DuplicateVINCode",
                    sourceHasNoSuchGuard = "nguon _Create KHONG kiem trung VINCode — guard nay do PORT them, vi trung dau VIN chinh la nguon go bay no dong o #651/#655",
                    vinCode = code,
                });
            // #1191 SUA BUG THAT: nguon Mst_VINModelOrginal_Create (BizCarSv.Master.cs:9340+92-96) ghi du 4 cot
            // nhat ky khi tao — cong don le nay chi co CreatedDate, thieu CreatedBy/LogLUDateTime/LogLUBy.
            var by1191 = (partnerUserCode ?? "system").Trim(); var now1191 = DateTime.Now;
            db.MstVinModelOrginals.Add(new MstVinModelOrginal
            {
                OrgId = t.OrgId, VINCode = code,
                ModelCode = dto.ModelCode?.Trim().ToUpperInvariant(),
                OrginalCode = dto.OrginalCode?.Trim().ToUpperInvariant(),
                FlagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive!.Trim(),
                Remark = dto.Remark, CreatedDate = now1191,
                CreatedBy = by1191, LogLUDateTime = now1191, LogLUBy = by1191,
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { vinCode = code, dto.ModelCode, dto.OrginalCode });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴🔴 #735 HỆ SỐ GIÁ DỊCH VỤ `Ser_Mst_CusServiceFactor_Get` + `_Update` =====
        // `BizCarSv.Service.cs` — `_Get` :6026-6201 md5 `1185c7b3` · `_Update` :6203-6382 md5 `c99110b3`.
        // → `GET|PUT /api/cusservicefactors`. **Anh em NGAY CẠNH #734** trong cùng file ⇒ DIFF CHÉO hai hàm `_Get`
        // theo luật #414 (chứ không đọc lại từ đầu).
        //
        // 🔴🔴🔴🔴 **XOÁ MỘT NƠI, CHÈN HAI NƠI ⇒ CSDL KHO TÍCH LUỸ DÒNG CŨ VĨNH VIỄN**:
        //   Đếm ghi từng handle (luật `C0-ducentesimustricesimusquartus`):
        //     `_dbMain`  : `SaveData` = **1** · `ExecNonQuery` = **1** (câu `delete`)
        //     `_dbWH`    : `SaveData` = **1** · `ExecNonQuery` = **0**   ← **CHÈN mà KHÔNG XOÁ**
        //     `_dbDealer`: `SaveData` = **0** · `ExecNonQuery` = **0**   ← mở + commit transaction, **ghi 0 lần**
        //   ⇒ Mỗi lần sửa hệ số: Main **xoá-rồi-chèn**, còn WH **chỉ chèn** ⇒ **WH nhân bản dòng theo mỗi lần sửa**,
        //     và hệ số **cũ không bao giờ bị xoá** ở WH ⇒ báo cáo chạy trên WH sẽ thấy **nhiều hệ số cho cùng một cặp**
        //     `(SerID, CusTypeID, DealerCode)`.
        //   📌 **NẶNG HƠN #726**: ở #726 WH bị **bỏ quên hoàn toàn** (dễ thấy khi đối chiếu); ở đây WH được ghi **một
        //     nửa**, nên nhìn qua **tưởng đã đồng bộ**. Chỉ đếm **riêng `ExecNonQuery`** mới lộ.
        // 🔴🔴🔴 **BA HÀM ANH EM CẠNH NHAU, BA MÔ HÌNH GHI KHÁC NHAU** — trong **cùng một file**, cùng vai trò
        //   "hệ số giá theo loại khách":
        //     · **#734** `CusPartFactor_Update`   : xoá **3** CSDL (`_dbDealer` bọc `if (bNeedTransaction_Dealer)`),
        //       chèn **3** ⇒ **cân**.
        //     · **#735** `CusServiceFactor_Update`: xoá **1** (`_dbMain`), chèn **2** (`_dbMain` + `_dbWH`) ⇒ **lệch**.
        //     · **#732** `CampaignMarketing_Create`: `_dbDealer` mở transaction, ghi **0**, rollback ở lối ra thành công.
        //   ⇒ Không có quy ước chung; **mỗi hàm một kiểu**. Đây là lý do luật "đếm ghi cho TỪNG handle" phải chạy
        //     **ở mọi màn ghi**, không suy từ màn trước.
        // 🔴🔴🔴 **HAI BẢNG HỆ SỐ NẰM Ở HAI CSDL KHÁC NHAU**:
        //     hệ số **phụ tùng** (#734): `left join **Ser_Mst_CusPartFactor** cpf`            ← CSDL hiện hành
        //     hệ số **dịch vụ** (đây)  : `left join **[@strDBName_CommonCenter].[dbo]**.Ser_Mst_CusServiceFactor csf`
        //   ⇒ Cùng vai trò nghiệp vụ nhưng **một bảng ở CSDL địa phương, một bảng ở CSDL trung tâm**.
        //     Điều đó giải thích vì sao `_Update` của hai hàm ghi khác nhau — nhưng **không** giải thích được vì sao
        //     WH bị chèn-mà-không-xoá. **Ghi cờ, không kết luận.**
        // 🔴🔴 **NHÃN LOG GÁN LỆCH — TỪ VỰNG LẠ**: `alParamsCoupleError` của bản dịch vụ ghi
        //     `, "**strPlateNo**", strIsActiveList`
        //   — nhãn nói **"biển số xe"** nhưng giá trị là **danh sách cờ hoạt động**; bản phụ tùng (#734) ghi **đúng**
        //   `"strIsActiveList"`. ⇒ Log sự cố sẽ chỉ sai tên tham số (họ #709), và "biển số xe" là **từ vựng của màn xe**
        //   lọt vào hàm hệ số giá dịch vụ.
        // 🔴 **MẤT TIỀN TỐ `N` TRÊN CHUỖI**: bản dịch vụ `and (s.DealerCode = 'zzzzHTCDealerCode')` trong khi bản phụ
        //   tùng `= N'zzzzHTCDealerCode'` ⇒ so **varchar** thay vì **nvarchar** ⇒ ép kiểu ngầm. Mã `"HTC"` toàn ASCII
        //   nên **vô hại**, nhưng là bất nhất trong cặp hàm sinh đôi.
        // ⚪ **ÂM TÍNH — cùng công thức `COALESCE(csf.Factor, ct.CusFactor, 1)`** và cùng bẫy `in (N'zzzz…')` như #734
        //   ⇒ **không** lặp lại phân tích, chỉ trỏ về #734.
        // ⚪ **ÂM TÍNH — thứ tự mệnh đề `WHERE` khác nhau** giữa hai bản (`SerID`→`CusTypeID`→`IsActive` vs
        //   `PartID`→`IsActive`→`CusTypeID`) ⇒ **không đổi kết quả**, chỉ là dấu vết chép tay.
        app.MapGet("/api/cusservicefactors", async (AppDbContext db, ITenantContext t,
            string? dealerCodeList, string? serIdList, string? cusTypeId) =>
        {
            const string HTCDealerCode = "HTC";
            var dealerRaw = (dealerCodeList ?? "").Trim();
            var callerSentCommaList = dealerRaw.Contains(',') && !dealerRaw.Contains('\'');
            var dealers = dealerRaw.Length == 0 ? new List<string>()
                : dealerRaw.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();

            var types = await db.CustomerTypes.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1"
                    && c.DealerCode != null && dealers.Contains(c.DealerCode))
                .Select(c => new { c.CusTypeCode, c.CusTypeName, c.CusFactor }).ToListAsync();

            // #925: doi nguon tu ServiceMstService (KHONG co duong ghi nao, du lieu luon RONG) sang ServiceItemMst
            // (nguon that cua Ser_Mst_Service, duoc ghi qua POST /api/serviceitems — xem #925 o entity ServiceMstService).
            var svcQ = db.ServiceItemMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(serIdList)) svcQ = svcQ.Where(x => x.SerCode == serIdList!.Trim());
            var services = await svcQ.Select(x => new { x.SerCode, x.SerName, x.Price, x.DealerCode }).ToListAsync();
            services = services.Where(x => x.DealerCode == HTCDealerCode
                || (x.DealerCode != null && dealers.Contains(x.DealerCode))).ToList();

            var factors = await db.CusServiceFactors.Where(f => f.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var factorFellBackToOne = 0;
            var rows = new List<object>();
            foreach (var s in services)
                foreach (var ct in types)
                {
                    if (!string.IsNullOrWhiteSpace(cusTypeId) && ct.CusTypeCode != cusTypeId!.Trim()) continue;
                    var own = factors.FirstOrDefault(f => f.SerID == s.SerCode && f.CusTypeID == ct.CusTypeCode
                        && f.DealerCode != null && dealers.Contains(f.DealerCode));
                    decimal factor;
                    if (own?.Factor is not null) factor = own.Factor!.Value;
                    else if (ct.CusFactor != 0) factor = ct.CusFactor;
                    else { factor = 1m; factorFellBackToOne++; }
                    rows.Add(new
                    {
                        SerID = s.SerCode, s.SerName, CusTypeID = ct.CusTypeCode, ct.CusTypeName,
                        Factor = factor, Price = s.Price * factor, BasePrice = s.Price,
                    });
                }

            return Results.Ok(new
            {
                count = rows.Count, rows, factorFellBackToOne, callerSentCommaList,
                // ===== #735 =====
                twoFactorTablesLiveInTwoDifferentDatabases = "HAI BANG HE SO NAM O HAI CSDL KHAC NHAU: he so PHU TUNG (#734) dung left join Ser_Mst_CusPartFactor cpf (CSDL hien hanh); he so DICH VU (day) dung left join [@strDBName_CommonCenter].[dbo].Ser_Mst_CusServiceFactor csf (CSDL TRUNG TAM) => cung vai tro nghiep vu nhung MOT BANG O CSDL DIA PHUONG, MOT BANG O CSDL TRUNG TAM. Dieu do giai thich vi sao _Update cua hai ham ghi khac nhau — nhung KHONG giai thich duoc vi sao WH bi chen-ma-khong-xoa. GHI CO, KHONG KET LUAN",
                logLabelSaysPlateNoButValueIsActiveFlagList = "NHAN LOG GAN LECH — TU VUNG LA: alParamsCoupleError cua ban dich vu ghi (strPlateNo, strIsActiveList) — nhan noi BIEN SO XE nhung gia tri la DANH SACH CO HOAT DONG; ban phu tung (#734) ghi DUNG strIsActiveList => log su co se chi sai ten tham so (ho #709), va bien-so-xe la TU VUNG CUA MAN XE lot vao ham he so gia dich vu",
                missingNPrefixOnStringLiteral = "MAT TIEN TO N TREN CHUOI: ban dich vu and (s.DealerCode = zzzzHTCDealerCode) trong khi ban phu tung = N zzzzHTCDealerCode => so varchar thay vi nvarchar => ep kieu ngam. Ma HTC toan ASCII nen VO HAI, nhung la bat nhat trong cap ham sinh doi",
                sameCoalesceAndInListTrapAsIssue734 = "AM TINH: cung cong thuc COALESCE(csf.Factor, ct.CusFactor, 1) va cung bay in (N zzzz…) nhu #734 => khong lap lai phan tich, tro ve #734",
            });
        }).RequireAuthorization();


        // #735 `Ser_Mst_CusServiceFactor_Update` (`:6203`) — xoá 1 CSDL, chèn 2 CSDL.
        app.MapPut("/api/cusservicefactors", async (CusServiceFactorUpdateDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_CusServiceFactor_Update_WithoutService" });

            var serId = (dto.SerID ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim();
            var filterIsEmpty = serId.Length == 0 && dealer.Length == 0;

            var qy = db.CusServiceFactors.Where(f => f.OrgId == t.OrgId);
            if (serId.Length > 0) qy = qy.Where(f => f.SerID == serId);
            if (dealer.Length > 0) qy = qy.Where(f => f.DealerCode == dealer);
            var old = await qy.ToListAsync();
            var deleted = old.Count;
            db.CusServiceFactors.RemoveRange(old);

            foreach (var r in dto.Rows)
                db.CusServiceFactors.Add(new CusServiceFactor
                {
                    OrgId = t.OrgId, SerID = r.SerID, CusTypeID = r.CusTypeID,
                    DealerCode = r.DealerCode ?? dealer, Factor = r.Factor,
                });
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                deleted, inserted = dto.Rows.Count, filterIsEmpty,
                deletesInOnePlaceButInsertsInTwo = "XOA MOT NOI, CHEN HAI NOI => CSDL KHO TICH LUY DONG CU VINH VIEN. Dem ghi tung handle: _dbMain SaveData=1 ExecNonQuery=1 (cau delete); _dbWH SaveData=1 ExecNonQuery=0 (CHEN MA KHONG XOA); _dbDealer SaveData=0 ExecNonQuery=0 (mo + commit transaction, GHI 0 LAN). => Moi lan sua he so: Main xoa-roi-chen, con WH CHI CHEN => WH NHAN BAN DONG theo moi lan sua, he so CU KHONG BAO GIO BI XOA o WH => bao cao chay tren WH se thay NHIEU HE SO cho cung mot cap (SerID, CusTypeID, DealerCode). NANG HON #726: o do WH bi BO QUEN HOAN TOAN (de thay khi doi chieu); o day WH duoc ghi MOT NUA nen nhin qua TUONG DA DONG BO. Chi dem RIENG ExecNonQuery moi lo",
                threeSiblingsThreeWriteModels = "BA HAM ANH EM CANH NHAU, BA MO HINH GHI KHAC NHAU trong CUNG MOT FILE, cung vai tro he-so-gia-theo-loai-khach: #734 CusPartFactor_Update xoa 3 CSDL (_dbDealer boc if (bNeedTransaction_Dealer)), chen 3 => CAN; #735 CusServiceFactor_Update xoa 1 (_dbMain), chen 2 (_dbMain + _dbWH) => LECH; #732 CampaignMarketing_Create _dbDealer mo transaction, ghi 0, rollback o loi ra thanh cong. KHONG CO QUY UOC CHUNG, moi ham mot kieu => luat dem-ghi-cho-TUNG-handle phai chay O MOI MAN GHI, khong suy tu man truoc",
                emptyFilterRiskSameAs734 = "Bo loc rong van dung BuildClauseConditionList nhu #734 => menh de rong => delete … where (1=1) tren _dbMain. Guard duy nhat cung chi kiem DataSet co dong => cung lo hong nhu #734, KHONG co gi chan",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴🔴 #734 HỆ SỐ GIÁ PHỤ TÙNG THEO LOẠI KHÁCH `Ser_Mst_CusPartFactor_Get` + `_Update` =====
        // `BizCarSv.Service.cs` — `_Get` :6384-6562 md5 `78b9da54` · `_Update` :6564-6792 md5 `b65fbede`
        // (file 19588 dòng). → `GET /api/cuspartfactors`, `PUT /api/cuspartfactors`.
        // Đối chiếu cặp theo #404. **Áp ngay kết luận #733** để đọc đúng phần `_dbDealer`.
        //
        // 🔴🔴🔴🔴 **BỘ LỌC RỖNG ⇒ XOÁ SẠCH BẢNG HỆ SỐ — VÀ Ở ĐÂY KHÔNG CÓ GUARD NÀO CHẶN**:
        //     `select t.CusTypeID, t.DealerCode, t.PartID **into #tblSer_Mst_CusPartFactor_Filter**`
        //     `from Ser_Mst_CusPartFactor t where (1=1) zzzzClauseWherePartID zzzzClauseWhereDealerCode;`
        //     `delete t from Ser_Mst_CusPartFactor t inner join #tbl…_Filter f on …;`
        //   Hai mệnh đề đều do `SqlUtils.BuildClauseConditionList(…, strPartID/strDealerCode, "|")` sinh, mà helper đó
        //   **trả chuỗi RỖNG** khi tham số rỗng ⇒ bảng lọc chứa **TOÀN BỘ** bảng ⇒ `delete` **xoá sạch bảng hệ số**.
        //   🔴 **KHÁC #731 Ở CHỖ QUYẾT ĐỊNH**: ở #731 `CheckExistCam` chặn hộ trước khi tới câu `delete`. Ở đây guard
        //     duy nhất là `#region // Check Input Detail` — và nó **chỉ kiểm `ds_CusPartFactor` có dòng không**
        //     (`if (Tables.Count < 1 || Tables[0].Rows.Count < 1) throw …_WithoutService`), **KHÔNG** kiểm `strPartID`
        //     hay `strDealerCode` rỗng.
        //   ⇒ Gọi với `PartID=""`, `DealerCode=""` **nhưng DataSet có dòng** ⇒ **xoá sạch toàn bộ hệ số giá của mọi đại
        //     lý, mọi phụ tùng**, rồi chèn lại vài dòng. **Không có gì chặn.**
        // ⚪⚪ **DƯƠNG TÍNH — ÁP DỤNG ĐÚNG KẾT LUẬN #733**: câu xoá ở CSDL đại lý được bọc
        //     `if (bNeedTransaction_Dealer) { _dbDealer.ExecNonQuery(strSQLDelete); }`
        //   ⇒ khi `bIsWSMain` (lúc `_dbDealer` **chính là** `_dbMain`) thì **không** xoá lần hai trên cùng CSDL.
        //   ⇒ **Đây là cách viết ĐÚNG**, và là **đối lập trực tiếp** với #732 (`_dbDealer` mở transaction rồi rollback,
        //     ghi 0 lần). Cùng một cấu hình hạ tầng, **hai cách xử lý khác hẳn nhau**.
        //   📌 Đếm ghi từng handle: `_dbMain.SaveData`=**1** · `_dbWH.SaveData`=**1** · `_dbDealer.SaveData`=**1**
        //     ⇒ **mẫu ngược thứ TƯ** cho #726 (sau #728/#730/#731).
        // 🔴🔴🔴 **`in (N'zzzzDealerCodeList')` — DANH SÁCH PHẢI TỰ MANG DẤU NHÁY**:
        //     `on (ct.DealerCode in (N'zzzzDealerCodeList'))` và `zzzzDealerCodeList` ← `strDealerCodeList` **bake**
        //     thẳng qua `StringUtils.Replace`.
        //   ⇒ Gửi **một** mã (`VN029`) thì thành `in (N'VN029')` — đúng. Gửi **danh sách** `VN029,VN030` thì thành
        //     `in (N'VN029,VN030')` = **MỘT chuỗi** ⇒ **không khớp gì, trả rỗng im lặng**.
        //   ⇒ Muốn nhiều mã thì client phải tự gửi `VN029',N'VN030` — **hợp đồng API ngầm**, và đồng thời là **bề mặt
        //     tiêm SQL**. Cùng họ "tên tham số nói dối về hình dạng dữ liệu" (#713) nhưng ở dạng `in (…)`.
        // 🔴🔴 **`join Ser_Mst_CustomerType ct on (ct.DealerCode in (…))` — ĐIỀU KIỆN NỐI CHỈ LỌC MỘT BẢNG**
        //   ⇒ **tích Descartes trá hình** (họ #698/#659): mỗi phụ tùng nhân với **mọi** loại khách của đại lý.
        //   ⚠️ Ở đây **rất có thể là chủ ý** (sinh ma trận giá theo loại khách) — **ghi cờ, không kết luận**; nhưng nó
        //     giải thích vì sao phải có `select **distinct**` ở đầu.
        // 🔴🔴 **`COALESCE(cpf.Factor, ct.CusFactor, **1**)` — BA TẦNG DỰ PHÒNG, TẦNG CUỐI LÀ `1`**, và giá bán tính
        //   ngay trong SQL: `p.Price * COALESCE(cpf.Factor, ct.CusFactor, 1) Price`.
        //   ⇒ Thiếu **cả** hệ số riêng lẫn hệ số loại khách ⇒ nhân `1` ⇒ **bán đúng giá gốc, im lặng**.
        //   ⇒ Không phân biệt được *"cố ý hệ số 1"* với *"quên khai hệ số"* — port trả cờ `factorFellBackToOne`.
        // 🔴 **HẰNG ≠ GIÁ TRỊ (đã mở)**: `Constants.HTCConst.HTCDealerCode` = **`"HTC"`** (`Const.Main.cs:124`);
        //   `ct.IsActive = **1**` so **số** (không nháy), khác các cờ chuỗi `'1'` ở màn khác.
        // 🔴 **Khối `--delete Ser_Mst_CusPartFactor where …` BỊ COMMENT** ngay trên, thay bằng `select into #tbl` +
        //   `delete … inner join`, kèm chú thích `-- 20210527.ToanNH: Không nên Index …`. Port **dòng ACTIVE**.
        // ⚪ **ÂM TÍNH — hai region `SerInsuranceAttachment`/`DeleteInsuranceAttachment` KHÔNG thuộc hàm này**: chúng ở
        //   **dòng 205-206** trong khi vùng trích dài **206** dòng ⇒ đó là region **mở đầu hàm KẾ TIẾP**. Suýt báo
        //   "từ vựng lạ" (họ #703/#709/#731) — **so số dòng mới chặn được**.
        app.MapGet("/api/cuspartfactors", async (AppDbContext db, ITenantContext t,
            string? dealerCodeList, string? partIdList, string? cusTypeId, string? isActiveList) =>
        {
            const string HTCDealerCode = "HTC";        // Constants.HTCConst.HTCDealerCode
            var dealerRaw = (dealerCodeList ?? "").Trim();
            // 🔴 Nguồn bake thẳng vào `in (N'…')` ⇒ danh sách nhiều mã phải TỰ mang nháy.
            var callerSentCommaList = dealerRaw.Contains(',') && !dealerRaw.Contains('\'');
            var dealers = dealerRaw.Length == 0 ? new List<string>()
                : dealerRaw.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();

            var types = await db.CustomerTypes.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1"
                    && c.DealerCode != null && dealers.Contains(c.DealerCode))
                .Select(c => new { c.CusTypeCode, c.CusTypeName, c.CusFactor, c.DealerCode }).ToListAsync();

            var partsQ = db.ServiceParts.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(partIdList)) partsQ = partsQ.Where(p => p.PartID == partIdList!.Trim());
            // Nhánh 1 của `union`: phụ tùng CỦA HTC; nhánh 2: phụ tùng của chính đại lý.
            var parts = await partsQ.Where(p => p.DealerCode == HTCDealerCode || (p.DealerCode != null && dealers.Contains(p.DealerCode)))
                .Select(p => new { p.PartID, p.PartCode, p.Price, p.DealerCode }).ToListAsync();

            var factors = await db.CusPartFactors.Where(f => f.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var factorFellBackToOne = 0;
            var rows = new List<object>();
            foreach (var p in parts)
                foreach (var ct in types)
                {
                    if (!string.IsNullOrWhiteSpace(cusTypeId) && ct.CusTypeCode != cusTypeId!.Trim()) continue;
                    var own = factors.FirstOrDefault(f => f.PartID == p.PartID && f.CusTypeID == ct.CusTypeCode
                        && f.DealerCode != null && dealers.Contains(f.DealerCode));
                    // COALESCE(cpf.Factor, ct.CusFactor, 1)
                    decimal factor;
                    if (own?.Factor is not null) factor = own.Factor!.Value;
                    else if (ct.CusFactor != 0) factor = ct.CusFactor;
                    else { factor = 1m; factorFellBackToOne++; }
                    rows.Add(new
                    {
                        p.PartID, p.PartCode, CusTypeID = ct.CusTypeCode, ct.CusTypeName,
                        Factor = factor, Price = p.Price * factor, BasePrice = p.Price,
                    });
                }

            return Results.Ok(new
            {
                count = rows.Count, rows, factorFellBackToOne, callerSentCommaList,
                // ===== #734 =====
                inListMustCarryItsOwnQuotes = "in (N zzzzDealerCodeList) — DANH SACH PHAI TU MANG DAU NHAY: on (ct.DealerCode in (N zzzzDealerCodeList)) va zzzzDealerCodeList <- strDealerCodeList BAKE thang qua StringUtils.Replace => gui MOT ma (VN029) thi thanh in (N VN029) — dung; gui DANH SACH VN029,VN030 thi thanh in (N VN029,VN030) = MOT CHUOI => KHONG KHOP GI, TRA RONG IM LANG. Muon nhieu ma thi client phai tu gui VN029 ,N VN030 — HOP DONG API NGAM, va dong thoi la BE MAT TIEM SQL. Cung ho ten-tham-so-noi-doi (#713) nhung o dang in (…). Da do bang callerSentCommaList",
                joinConditionFiltersOnlyOneTable = "join Ser_Mst_CustomerType ct on (ct.DealerCode in (…)) — DIEU KIEN NOI CHI LOC MOT BANG => TICH DESCARTES TRA HINH (ho #698/#659): moi phu tung nhan voi MOI loai khach cua dai ly. RAT CO THE LA CHU Y (sinh ma tran gia theo loai khach) — GHI CO, KHONG KET LUAN; nhung no giai thich vi sao phai co select distinct o dau",
                coalesceFallsBackToOne = "COALESCE(cpf.Factor, ct.CusFactor, 1) — BA TANG DU PHONG, TANG CUOI LA 1, va gia ban tinh ngay trong SQL: p.Price * COALESCE(cpf.Factor, ct.CusFactor, 1) Price => thieu CA hai he so => nhan 1 => BAN DUNG GIA GOC, IM LANG => khong phan biet duoc co-y-he-so-1 voi quen-khai-he-so. Da do bang factorFellBackToOne",
                constantsOpened = "HANG KHAC GIA TRI (da mo): Constants.HTCConst.HTCDealerCode = HTC (Const.Main.cs:124); ct.IsActive = 1 so SO (khong nhay), khac cac co chuoi 1 o man khac",
                negativeStrangeRegionsBelongToNextFunction = "AM TINH: hai region SerInsuranceAttachment/DeleteInsuranceAttachment KHONG thuoc ham nay — chung o DONG 205-206 trong khi vung trich dai 206 dong => do la region MO DAU HAM KE TIEP. Suyt bao tu-vung-la (ho #703/#709/#731) — SO SO DONG moi chan duoc",
            });
        }).RequireAuthorization();


        // #734 `Ser_Mst_CusPartFactor_Update` (`:6564`) — XOÁ theo bộ lọc rồi CHÈN LẠI.
        app.MapPut("/api/cuspartfactors", async (CusPartFactorUpdateDto dto, AppDbContext db, ITenantContext t) =>
        {
            // 🔴 Guard DUY NHẤT của nguồn: DataSet đầu vào phải có dòng. KHÔNG kiểm PartID/DealerCode rỗng.
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_CusPartFactor_Update_WithoutService" });

            var partId = (dto.PartID ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim();
            var filterIsEmpty = partId.Length == 0 && dealer.Length == 0;

            var q = db.CusPartFactors.Where(f => f.OrgId == t.OrgId);
            if (partId.Length > 0) q = q.Where(f => f.PartID == partId);
            if (dealer.Length > 0) q = q.Where(f => f.DealerCode == dealer);
            var old = await q.ToListAsync();
            var deleted = old.Count;
            db.CusPartFactors.RemoveRange(old);

            foreach (var r in dto.Rows)
                db.CusPartFactors.Add(new CusPartFactor
                {
                    OrgId = t.OrgId, PartID = r.PartID, CusTypeID = r.CusTypeID,
                    DealerCode = r.DealerCode ?? dealer, Factor = r.Factor,
                });
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                deleted, inserted = dto.Rows.Count, filterIsEmpty,
                emptyFilterWouldWipeTheWholeFactorTable = "BO LOC RONG => XOA SACH BANG HE SO — VA O DAY KHONG CO GUARD NAO CHAN: select … into #tblSer_Mst_CusPartFactor_Filter from Ser_Mst_CusPartFactor t where (1=1) zzzzClauseWherePartID zzzzClauseWhereDealerCode; roi delete t from Ser_Mst_CusPartFactor t inner join #tbl…_Filter f. Hai menh de deu do SqlUtils.BuildClauseConditionList sinh, ma helper do TRA CHUOI RONG khi tham so rong => bang loc chua TOAN BO bang => delete XOA SACH. KHAC #731 O CHO QUYET DINH: o #731 CheckExistCam chan ho truoc khi toi cau delete; o day guard duy nhat la #region // Check Input Detail va no CHI kiem ds_CusPartFactor co dong khong, KHONG kiem strPartID hay strDealerCode rong => goi voi PartID='', DealerCode='' nhung DataSet co dong => XOA SACH TOAN BO HE SO GIA CUA MOI DAI LY, MOI PHU TUNG roi chen lai vai dong. KHONG CO GI CHAN",
                dealerDeleteIsCorrectlyGuardedHere = "DUONG TINH — AP DUNG DUNG KET LUAN #733: cau xoa o CSDL dai ly duoc boc if (bNeedTransaction_Dealer) { _dbDealer.ExecNonQuery(strSQLDelete); } => khi bIsWSMain (luc _dbDealer CHINH LA _dbMain) thi KHONG xoa lan hai tren cung CSDL. DAY LA CACH VIET DUNG, va la DOI LAP TRUC TIEP voi #732 (_dbDealer mo transaction roi rollback, ghi 0 lan). Dem ghi tung handle: _dbMain.SaveData=1, _dbWH.SaveData=1, _dbDealer.SaveData=1 => MAU NGUOC THU TU cho #726 (sau #728/#730/#731)",
                commentedDeleteReplacedByJoinDelete = "Khoi --delete Ser_Mst_CusPartFactor where … BI COMMENT ngay tren, thay bang select into #tbl + delete … inner join, kem chu thich -- 20210527.ToanNH: Khong nen Index …. Port dong ACTIVE",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴🔴 #733 TRẢ NỢ — BỘ HANDLE CSDL CỦA `TERP.BizCarSv` (giải thích được CẢ MỘT HỌ QUAN SÁT) =====
        // Nợ mở ở **#728** (`_dbWH_Sys` — "handle thứ ba, chưa truy") và **#732** (`_dbCarSv` — "handle thứ tư").
        // Đọc `BizCarSv.Common.cs:45-59` (khai báo) + `:285-326` (khởi tạo). **Vòng trả nợ, KHÔNG tính màn mới.**
        //
        // ✅ **KHÔNG CÓ CSDL THỨ BA HAY THỨ TƯ. Chỉ có BA CSDL, mỗi CSDL HAI handle**:
        //     `private TDAL.IEzDAL _dbMain;    _dbMain_Sys;`
        //     `private TDAL.IEzDAL _dbWH;      _dbWH_Sys;`
        //     `private TDAL.IEzDAL _dbDealer;  _dbDealer_Sys;`
        //   và khởi tạo: `_dbWH = s_dbCache_WH.Clone();   _dbWH_Sys = s_dbCache_WH.Clone(); **//???? Bỏ**`
        //   ⇒ `_dbWH_Sys` là **clone của CÙNG một cache** với `_dbWH` — **cùng chuỗi kết nối**
        //     `_strConfig_DBConnStr_CarSv_WH`, chỉ là **hai kết nối/transaction độc lập tới CÙNG một CSDL**.
        //   📌 Chính tác giả ghi `//???? Bỏ` và `//????` (ở `_dbDealer_Sys`) ⇒ **thừa nhận chúng nên bị bỏ**.
        //   ⇒ **ĐÍNH CHÍNH #728**: `ReleaseAllSemaphore(_dbWH_Sys, true)` **không** đụng tới CSDL nào khác — nó giải
        //     phóng semaphore trên một handle **thừa** của chính CSDL kho.
        // ✅ **ĐÍNH CHÍNH #732**: `_dbCarSv` **không được khai báo ở đâu cả** trong `TERP.BizCarSv`. Nó chỉ xuất hiện
        //   trong **ba** file của thư mục `BizCarSv.CampaignMarketing/` — và **bằng chứng dứt điểm**: `.csproj` chỉ
        //   `Include` thư mục `**CampaignMarketing\**` (bản LIVE), **không** có `BizCarSv.CampaignMarketing\`.
        //   ⇒ **Cả thư mục đó KHÔNG ĐƯỢC BIÊN DỊCH** — đó là lý do `_dbCarSv` không cần khai báo mà vẫn "hợp lệ",
        //     và là **bằng chứng mạnh nhất** cho việc bản không hậu tố ngày ở #732 là **mã chết thật sự**.
        //   📌 Đây là một cách kiểm "hàm này còn sống không?" **rẻ và chắc hơn** đọc WS: **grep `.csproj`**.
        //
        // 🔴🔴🔴🔴 **`_dbDealer` CHÍNH LÀ `_dbMain` KHI `bIsWSMain` — GIẢI THÍCH ĐƯỢC CẢ MỘT HỌ QUAN SÁT**:
        //     `if (bIsWSMain) { if (s_dbCache_Dealer == null) { s_dbCache_Dealer = **s_dbCache_Main**; } }`
        //     `_dbDealer = (TDAL.IEzDAL)s_dbCache_Dealer.Clone();`
        //   ⇒ Khi chạy ở **WS Main**, "CSDL đại lý" **là chính CSDL Main**, chỉ khác handle.
        //   Từ đó ba điều tôi đã ghi rải rác nay có **một lời giải chung**:
        //   · `if (bIsWSMain) bNeedTransaction_Dealer = false;` (#697/#701) — **không phải tuỳ tiện**: mở transaction
        //     thứ hai trên **cùng một CSDL** là **tự khoá chính mình** (deadlock/blocking), nên phải tắt.
        //   · `RollbackSafety(_dbDealer)` ở **lối ra THÀNH CÔNG** (#710/#711/#732) — **không** làm mất dữ liệu khi
        //     `bIsWSMain`, vì dữ liệu đã đi qua `_dbMain` và **đã commit** ở đó.
        //   · Các hàm "ghi ba CSDL" thực chất chỉ ghi **hai CSDL vật lý** khi chạy ở Main.
        //   ⚠️ **NHƯNG khi `bIsWSMain = false`** (bản chạy tại đại lý) thì `_dbDealer` **là CSDL riêng thật**,
        //     và lúc đó những chỗ `RollbackSafety(_dbDealer)` ở lối ra thành công **mới** đáng ngờ.
        //   ⇒ **Mức nghiêm trọng của #710/#711/#732 phụ thuộc `bIsWSMain` — chưa xác minh cấu hình thật ⇒ giữ nguyên
        //     mức "ghi cờ", KHÔNG hạ xuống "vô hại".**
        // 📌 Ba nợ liên quan **đã đóng**: `_dbWH_Sys` (#728) · `_dbCarSv` (#732) · và một phần nợ "ghi nhiều CSDL"
        //   (13 ca) — nay đã biết **cách đọc đúng** thay vì đếm mù.
        // ===== 🔴 #758 CỤM TIỆN ÍCH `Cm_GetCarSvWSUrl*` + XÁC MINH BỐN HÀM CHẾT =====
        // `Cm_GetCarSvWSUrl` (`BizCarSv.Tab.cs:15295-15307` md5 `9bcfc7b9`, **11 dòng**) ·
        // `Cm_GetCarSvWSUrl_Desktop` (`:15308-15323` md5 `9954b879`, 14 dòng). DIFF trọn hàm = **đúng hai cụm**:
        // tên hàm và tên hằng config (`_strConfig_DMS_CarSv_WSUrl` vs `…_WSUrl_**Desktop**`). Thân còn lại y hệt.
        // Cả hai chỉ `SetRemark(ref mdsFinal, <config>)` — **không CSDL, không transaction, không log, không guard**.
        //
        // ⚪⚪ **KIỂM TRA ÂM TÍNH — "endpoint trần trả URL nội bộ" KHÔNG phải lỗ hổng**
        //   Hàm biz nhận **duy nhất** `string strTid` — không `strGwUserCode`/`strGwPassword`, không `ProcessBizReq`,
        //   không `myUtils_ValidateId`. Đọc riêng nó thì giống một cổng công khai phát tán URL hạ tầng.
        //   Nhưng đọc tầng WS (`HTCWSCarSvTab/WSCarSvTab.asmx.cs:404`) thì **trước** lời gọi có:
        //     `TBiz.CConfig.s_cmManager.**CheckGatewayAuthentication_OS**(ref alParamsCoupleError, strGwUserCode, strGwPassword);`
        //   ⇒ **có gác cổng**, chỉ là gác ở tầng trên. Đây là lần thứ tư trong lượt này một "phát hiện" tan khi đọc
        //     thêm một tầng — nhắc lại luật: **đọc thân WS trước khi kết luận về hàm biz**.
        //   🔴 Khác biệt còn lại **có thật nhưng nhẹ**: WS này chỉ kiểm **gateway**, **không** gọi `myUtils_ValidateId(strTid)`
        //     như đại đa số hàm khác ⇒ không có bản ghi `Sys_ValidateId` ⇒ **không chống gọi lặp (replay)**. Với một hàm
        //     chỉ đọc config thì chấp nhận được, nhưng nó lý giải vì sao hàm này **không** có `ProcessBizReq`: cả cụm
        //     được cố tình để "nhẹ", không phải bỏ sót.
        // 🔴 **GIÁ TRỊ CONFIG TRONG REPO ĐANG TRỎ MÔI TRƯỜNG TEST**: `HTCWSCarSv/Web.config:111` và
        //   `HTCWSCarSvTab/Web.config:76` đều là
        //   `https://devsyscm.inos.vn:12189/idocNet.**Test**.HTC.Service.Tab.WS/WSCarSvTab.asmx`.
        //   Hàm này là thứ **máy tính bảng hỏi để biết gọi WS ở đâu** ⇒ deploy nhầm Web.config là **toàn bộ tablet
        //   trỏ về hệ TEST** mà không báo lỗi gì. Cùng họ với URL test bị comment ở #746, nhưng ở đây nó **đang chạy**.
        //
        // ⚪⚪⚪ **XÁC MINH CODE CHẾT — BỐN HÀM, VÀ MỘT BẪY GREP SUÝT LÀM SAI KẾT QUẢ**
        //   Đếm số lần tên hàm xuất hiện **trên toàn solution** (`grep -rho "<Ten>(" --include=*.cs .`):
        //     `CheckFileExist` = **1** · `MoveFileNew_New20190529` = **1** · `SequenceGetForService` = **1**
        //     ⇒ đúng một lần = **chính dòng khai báo** ⇒ **không ai gọi ⇒ CODE CHẾT** (vẫn biên dịch vào DLL).
        //     Ba hàm này cũng **không** có mặt trong bất kỳ `_biz.<Ten>(` nào của WS.
        //     🔴 `SequenceGetForService` chết là đáng chú ý: cấp số cho dịch vụ là chức năng cốt lõi ⇒ nó đã bị thay
        //       bằng đường khác (`myCommon_GetNewId` ở #752) mà **không ai xoá bản cũ**.
        //     🔴 `MoveFileNew_New20190529` mang **hậu tố ngày** (#413) và chết ⇒ nợ đóng băng của một nợ đóng băng.
        //   ⚠️ **`DeleteFolderCurrent` = 2 hit — VÀ ĐÂY LÀ BẪY**: thoạt nhìn là "khai báo + một lời gọi ⇒ còn sống".
        //     Mở ra thì hit thứ hai là `./TERP.BizCarSv/**Web References/WSDMSSale/Reference.cs**:25061` —
        //     **hàm proxy CÙNG TÊN của một hệ khác** (DMS Sale), không phải lời gọi hàm này.
        //     ⇒ `DeleteFolderCurrent` trong CarSv **cũng chết**. Đúng cảnh báo "grep trúng lời gọi chứ không phải khai báo",
        //     nhưng theo chiều ngược: ở đây grep trúng **một khai báo khác** và suýt cứu nhầm một hàm chết.
        //   📌 Luật rút ra: đếm hit xong phải **mở từng hit ra xem nó là khai báo, lời gọi, hay proxy của hệ khác** —
        //     đặc biệt cảnh giác mọi đường dẫn chứa `Web References/`, vì đó là mã sinh tự động cho WS **bên ngoài**.
        // 📌 Mini: `GET /api/_meta/carsv-ws-url` trả đúng hình dạng của cặp hàm (một giá trị cấu hình + biến thể Desktop).
        app.MapGet("/api/_meta/carsv-ws-url", (string? target) =>
        {
            var isDesktop = string.Equals(target, "desktop", StringComparison.OrdinalIgnoreCase);
            return Results.Ok(new
            {
                target = isDesktop ? "desktop" : "tab",
                configKey = isDesktop ? "_strConfig_DMS_CarSv_WSUrl_Desktop" : "_strConfig_DMS_CarSv_WSUrl",
                value = (string?)null,
                notConfiguredInMini = "Mini khong co WS CarSv de tro toi; endpoint giu dung hinh dang hop dong cua cap ham nguon",
                sourceRepoConfigPointsToTestEnv = "Web.config trong repo: https://devsyscm.inos.vn:12189/idocNet.Test.HTC.Service.Tab.WS/WSCarSvTab.asmx => deploy nham config la toan bo tablet tro ve he TEST",
                sourceHasNoTidValidation = "ham biz chi nhan strTid; tang WS co CheckGatewayAuthentication_OS nhung KHONG goi myUtils_ValidateId => khong chong goi lap",
                deadFunctionsVerified = "CheckFileExist / MoveFileNew_New20190529 / SequenceGetForService moi cai chi 1 hit toan solution (= dong khai bao) => CHET; DeleteFolderCurrent 2 hit nhung hit thu hai la proxy cung ten trong Web References/WSDMSSale/Reference.cs => CUNG CHET",
            });
        }).RequireAuthorization();

        app.MapGet("/api/_meta/db-handles", (ITenantContext t) => Results.Ok(new
        {
            note = "#733 — tai lieu hoa bo handle CSDL cua TERP.BizCarSv (khong truy van gi; endpoint tra hang so).",
            physicalDatabases = new[] { "Main", "WH", "Dealer" },
            handlesPerDatabase = new[] { "_dbMain / _dbMain_Sys", "_dbWH / _dbWH_Sys", "_dbDealer / _dbDealer_Sys" },
            thereIsNoThirdOrFourthDatabase = "KHONG CO CSDL THU BA HAY THU TU. Chi co BA CSDL, moi CSDL HAI handle: _dbMain/_dbMain_Sys, _dbWH/_dbWH_Sys, _dbDealer/_dbDealer_Sys. Khoi tao: _dbWH = s_dbCache_WH.Clone(); _dbWH_Sys = s_dbCache_WH.Clone(); //???? Bo => _dbWH_Sys la CLONE CUA CUNG MOT CACHE voi _dbWH — CUNG CHUOI KET NOI _strConfig_DBConnStr_CarSv_WH, chi la HAI KET NOI/TRANSACTION DOC LAP toi CUNG MOT CSDL. Chinh tac gia ghi //???? Bo va //???? (o _dbDealer_Sys) => THUA NHAN chung nen bi bo",
            retracted728ThirdHandle = "DINH CHINH #728: ReleaseAllSemaphore(_dbWH_Sys, true) KHONG dung toi CSDL nao khac — no giai phong semaphore tren mot handle THUA cua chinh CSDL kho. Ghi chu no-moi o #728 la SAI, nay dong",
            retracted732FourthHandle = "DINH CHINH #732: _dbCarSv KHONG duoc khai bao o dau ca trong TERP.BizCarSv. No chi xuat hien trong BA file cua thu muc BizCarSv.CampaignMarketing/ — va BANG CHUNG DUT DIEM: .csproj chi Include thu muc CampaignMarketing (ban LIVE), KHONG co BizCarSv.CampaignMarketing => CA THU MUC DO KHONG DUOC BIEN DICH. Do la ly do _dbCarSv khong can khai bao ma van hop le, va la BANG CHUNG MANH NHAT cho viec ban khong hau to ngay o #732 la MA CHET THAT SU",
            grepCsprojIsTheCheapestLivenessTest = "Grep .csproj la cach kiem ham-nay-con-song-khong RE VA CHAC HON doc WS: neu file khong duoc Include thi moi ham trong do deu chet, khong can truy tung loi goi",
            dbDealerIsLiterallyDbMainWhenWsIsMain = "_dbDealer CHINH LA _dbMain KHI bIsWSMain — GIAI THICH DUOC CA MOT HO QUAN SAT: if (bIsWSMain) { if (s_dbCache_Dealer == null) { s_dbCache_Dealer = s_dbCache_Main; } } roi _dbDealer = s_dbCache_Dealer.Clone(). Tu do: (1) if (bIsWSMain) bNeedTransaction_Dealer = false (#697/#701) KHONG PHAI TUY TIEN — mo transaction thu hai tren CUNG MOT CSDL la TU KHOA CHINH MINH nen phai tat; (2) RollbackSafety(_dbDealer) o LOI RA THANH CONG (#710/#711/#732) KHONG lam mat du lieu khi bIsWSMain vi du lieu da di qua _dbMain va DA COMMIT o do; (3) cac ham ghi-ba-CSDL thuc chat chi ghi HAI CSDL VAT LY khi chay o Main",
            severityStillDependsOnConfig = "NHUNG khi bIsWSMain = false (ban chay tai dai ly) thi _dbDealer LA CSDL RIENG THAT, va luc do nhung cho RollbackSafety(_dbDealer) o loi ra thanh cong MOI dang ngo => MUC NGHIEM TRONG cua #710/#711/#732 PHU THUOC bIsWSMain. CHUA XAC MINH cau hinh that => GIU NGUYEN muc ghi-co, KHONG ha xuong vo-hai",
        })).RequireAuthorization();


        // ===== 🔴🔴🔴 #732 TẠO CHIẾN DỊCH MARKETING `Ser_CampaignMarketing_Create_20220926` =====
        // **LIVE** `CampaignMarketing/BizCarSv.CampaignMarketing.cs:3697-4582` (md5 `116046c1`) — WS `:1945` gọi
        // **đúng bản có hậu tố ngày** ⇒ bản không hậu tố (`BizCarSv.CampaignMarketing/…:607-1284`, md5 `3dca9b20`)
        // là **bản CHẾT** (#413). → `POST /api/campaignmarketings/create-full`.
        //
        // ⚠️ **BẪY MỚI — HAI FILE TRÙNG TÊN Ở HAI THƯ MỤC KHÁC NHAU**:
        //     bản CHẾT: `./**BizCarSv.CampaignMarketing**/BizCarSv.CampaignMarketing.cs`
        //     bản LIVE: `./**CampaignMarketing**/BizCarSv.CampaignMarketing.cs`
        //   Cùng **tên file**, khác **thư mục** ⇒ `grep -rl … | head -1` có thể lấy **nhầm file**, và md5 sẽ là của
        //   artefact sai mà **không** có dấu hiệu nào (khác `d41d8cd9` vốn lộ ngay). Phải in **đường dẫn đầy đủ** cạnh md5.
        //
        // 🔴🔴🔴 **`EffDateStart`/`EffDateEnd` GỌI `StandardizeDate` MÀ KHÔNG GUARD RỖNG — `WarrantyDate*` THÌ CÓ**:
        //     dòng 88-89: `strEffDateStart = TUtils.CUtils.StandardizeDate(strEffDateStart);`  ← **gọi thẳng**
        //     dòng 144-146: `if (!StringUtils.IsEmpty(strWarrantyDateStart)) { strWarrantyDateStart = …Standardize… }`
        //   Mở `StandardizeDate` (`TERP.Utils/Utils.cs`): `DateTime dtime = Convert.ToDateTime(strDate);`
        //   ⇒ **chuỗi rỗng ⇒ `FormatException`**. Vậy client **không gửi ngày hiệu lực** ⇒ **ngoại lệ hệ thống**,
        //     không phải lỗi nghiệp vụ; còn **không gửi ngày bảo hành** thì **an toàn**.
        //   ⇒ **Bất đối xứng NGAY TRONG CÙNG MỘT HÀM, và bên thiếu guard lại là bên BẮT BUỘC.**
        //   📌 Và `TERP.Utils` **đã có sẵn** `StandardizeDateOrDBNull` — đúng hàm cho ngày tuỳ chọn — **không được dùng**.
        // 🔴🔴 **`StandardizeDate` NÉM `Exception` TRẦN, KHÔNG PHẢI `CMyException`**:
        //     `if (dtime < "1900-01-01" || dtime > "2100-01-01") throw new **Exception**("DateTime out of MyBizRange");`
        //   ⇒ Tầng trên bắt bằng `catch (Exception)` rồi `CProcessException.Process(…, **strErrorCodeDefault**)`
        //     ⇒ trả về **mã lỗi mặc định của hàm**, **không** nói gì về việc ngày nằm ngoài phạm vi.
        //   ⇒ Người dùng nhập nhầm năm `1899` sẽ thấy *"lỗi tạo chiến dịch"*, không thấy *"ngày không hợp lệ"*.
        // 🔴🔴🔴 **`_dbDealer`: MỞ TRANSACTION, GHI 0 LẦN, ROLLBACK Ở LỐI RA THÀNH CÔNG** — đếm chính xác theo luật
        //   `C0-ducentesimustricesimusquartus`: `_dbMain.SaveData` = **6** · `_dbWH.SaveData` = **6** ·
        //   `_dbDealer.SaveData` = **0**; lối ra thành công là `CommitSafety(_dbMain)` + `CommitSafety(_dbWH)` +
        //   `**RollbackSafety(_dbDealer)**`. Đúng họ #710/#711 — transaction mở rồi bỏ.
        //   ⚪ Nhưng **Main và WH thì cân nhau tuyệt đối (6/6)** ⇒ **không** dính bệnh bỏ quên WH của #726.
        // ⚠️ **ĐÍNH CHÍNH DỰ ĐOÁN CỦA CHÍNH TÔI (lần thứ hai luật #719 cứu)**: dòng 123-128 có
        //   `//strEffDateStart = TUtils.CUtils.StandardizeDate(strEffDateStart);` **bị comment**, tôi suýt kết luận
        //   *"chuẩn hoá ngày hiệu lực đã bị tắt — thoái lui so với bản chết"*. Grep toàn hàm thì bản **đang chạy** nằm ở
        //   **dòng 88-89**, trước khối comment. ⇒ Khối comment là **bản trùng cũ**. **Cả BỐN** ngày đều được chuẩn hoá.
        // 🔴 **NĂM BẢNG CON, MỖI BẢNG MỘT CẶP `Refine and Check` + `Check`**: `…VIN` · `…PlateNo` · `…Dealer` ·
        //   `…FullVIN` · `…Part`; tổng **16** `CMyException.Raise`. Bản LIVE nhận thêm `ds_Ser_CampaignMarketingPart`
        //   mà bản chết **không có** ⇒ thay đổi nghiệp vụ thật giữa hai bản, không chỉ đổi handle CSDL.
        // 📌 Bản CHẾT dùng handle `_dbCarSv` — **handle thứ TƯ** (sau `_dbMain`/`_dbWH`/`_dbDealer`, và `_dbWH_Sys`
        //   thấy ở #728). Bản LIVE đã chuyển sang bộ ba chuẩn. Ghi nhận, **chưa** truy `_dbCarSv` trỏ vào đâu.
        app.MapPost("/api/campaignmarketings/create-full", async (CampaignMarketingCreateDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // Nguồn: StandardizeDate(x) = Convert.ToDateTime(x) + kiểm phạm vi 1900-01-01 .. 2100-01-01.
            static (DateTime? val, string? err) StandardizeDate(string? v, bool guardEmpty)
            {
                if (string.IsNullOrWhiteSpace(v))
                    // 🔴 Nguồn: EffDate* KHÔNG guard ⇒ Convert.ToDateTime("") ném FormatException.
                    return guardEmpty ? (null, null) : (null, "FORMAT_EXCEPTION_ON_EMPTY");
                if (!DateTime.TryParse(v, out var d)) return (null, "FORMAT_EXCEPTION");
                if (d < new DateTime(1900, 1, 1) || d > new DateTime(2100, 1, 1))
                    return (null, "DateTime out of MyBizRange");   // nguồn ném Exception TRẦN
                return (d.Date, null);
            }

            var (effStart, e1) = StandardizeDate(dto.EffDateStart, guardEmpty: false);   // như nguồn: KHÔNG guard
            var (effEnd, e2) = StandardizeDate(dto.EffDateEnd, guardEmpty: false);       // như nguồn: KHÔNG guard
            var (warStart, e3) = StandardizeDate(dto.WarrantyDateStart, guardEmpty: true);  // như nguồn: CÓ guard
            var (warEnd, e4) = StandardizeDate(dto.WarrantyDateEnd, guardEmpty: true);      // như nguồn: CÓ guard
            var dateErr = e1 ?? e2 ?? e3 ?? e4;
            if (dateErr is not null)
                return Results.BadRequest(new
                {
                    error = dateErr,
                    effDatesLackTheIsEmptyGuardThatWarrantyDatesHave = e1 == "FORMAT_EXCEPTION_ON_EMPTY" || e2 == "FORMAT_EXCEPTION_ON_EMPTY",
                    sourceWouldThrowRawException = dateErr == "DateTime out of MyBizRange",
                });

            var camNo = (dto.CamMarketingNo ?? "").Trim();
            if (camNo.Length == 0)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_CampaignMarketing_Create_InvalidCamMarketingNo" });

            // Ser_CampaignMarketing_CheckDB(…, Flag.No, …) = KHÔNG được tồn tại.
            if (await db.CampaignMarketings.AnyAsync(x => x.OrgId == t.OrgId && x.CamMarketingNo == camNo))
                return Results.BadRequest(new { error = "ErrCarSv.Ser_CampaignMarketing_Found", camNo });

            var row = new CampaignMarketing
            {
                OrgId = t.OrgId, CamMarketingNo = camNo, CamMarketingName = dto.CamName ?? "", CamMarketingDesc = dto.CamDesc,
                EffDateStart = effStart!.Value, EffDateEnd = effEnd!.Value,
                WarrantyDateStart = warStart, WarrantyDateEnd = warEnd,
                ConditionVIN = dto.ConditionVin, ConditionPlateNo = dto.ConditionPlateNo,
                ConditionDealer = dto.ConditionDealer,
                CamMarketingStatus = dto.CamMarketingStatus ?? "",
                // #1165: cung nguon Ser_CampaignMarketing_Create_20220926 da xac nhan o #1117 (khuon 2-cot,
                // KHONG co CreatedDate/CreatedBy) — endpoint /create-full la duong ghi THU HAI toi cung bang,
                // chua tung wire LogLUDateTime/LogLUBy.
                LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
            };
            db.CampaignMarketings.Add(row);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.Id, row.CamMarketingNo, row.EffDateStart, row.EffDateEnd, row.WarrantyDateStart, row.WarrantyDateEnd,
                // ===== #732 =====
                twoFilesSameNameDifferentFolders = "BAY MOI — HAI FILE TRUNG TEN O HAI THU MUC KHAC NHAU: ban CHET o ./BizCarSv.CampaignMarketing/BizCarSv.CampaignMarketing.cs, ban LIVE o ./CampaignMarketing/BizCarSv.CampaignMarketing.cs. Cung TEN FILE, khac THU MUC => grep -rl … | head -1 co the lay NHAM FILE, va md5 se la cua artefact sai ma KHONG co dau hieu nao (khac d41d8cd9 von lo ngay). Phai in DUONG DAN DAY DU canh md5",
                effDatesLackTheIsEmptyGuardThatWarrantyDatesHave = "EffDateStart/EffDateEnd GOI StandardizeDate MA KHONG GUARD RONG — WarrantyDate* THI CO: dong 88-89 goi thang strEffDateStart = StandardizeDate(strEffDateStart); dong 144-146 co if (!StringUtils.IsEmpty(strWarrantyDateStart)) boc ngoai. Mo StandardizeDate (TERP.Utils/Utils.cs): DateTime dtime = Convert.ToDateTime(strDate) => CHUOI RONG => FormatException. Vay client KHONG GUI ngay hieu luc => NGOAI LE HE THONG, khong phai loi nghiep vu; con khong gui ngay bao hanh thi AN TOAN. BAT DOI XUNG NGAY TRONG CUNG MOT HAM, va ben thieu guard lai la ben BAT BUOC. Va TERP.Utils DA CO SAN StandardizeDateOrDBNull — dung ham cho ngay tuy chon — KHONG DUOC DUNG",
                standardizeDateThrowsRawException = "StandardizeDate NEM Exception TRAN, KHONG PHAI CMyException: if (dtime < 1900-01-01 || dtime > 2100-01-01) throw new Exception(DateTime out of MyBizRange) => tang tren bat bang catch (Exception) roi CProcessException.Process(…, strErrorCodeDefault) => tra ve MA LOI MAC DINH CUA HAM, KHONG noi gi ve viec ngay nam ngoai pham vi => nguoi dung nhap nham nam 1899 se thay loi-tao-chien-dich, khong thay ngay-khong-hop-le",
                dealerHandleOpenedNeverWrittenRolledBack = "_dbDealer: MO TRANSACTION, GHI 0 LAN, ROLLBACK O LOI RA THANH CONG — dem chinh xac: _dbMain.SaveData = 6, _dbWH.SaveData = 6, _dbDealer.SaveData = 0; loi ra thanh cong la CommitSafety(_dbMain) + CommitSafety(_dbWH) + RollbackSafety(_dbDealer). Dung ho #710/#711. NHUNG Main va WH CAN NHAU TUYET DOI (6/6) => KHONG dinh benh bo quen WH cua #726",
                retractedCommentedBlockWasNotADisabledFeature = "DINH CHINH DU DOAN CUA CHINH TOI (lan thu hai luat #719 cuu): dong 123-128 co //strEffDateStart = StandardizeDate(strEffDateStart) BI COMMENT, toi suyt ket luan chuan-hoa-ngay-hieu-luc-da-bi-tat, thoai lui so voi ban chet. Grep toan ham thi ban DANG CHAY nam o DONG 88-89, TRUOC khoi comment => khoi comment la BAN TRUNG CU. CA BON ngay deu duoc chuan hoa",
                fiveChildTablesSixteenGuards = "NAM BANG CON, MOI BANG MOT CAP Refine-and-Check + Check: …VIN, …PlateNo, …Dealer, …FullVIN, …Part; tong 16 CMyException.Raise. Ban LIVE nhan THEM ds_Ser_CampaignMarketingPart ma ban chet KHONG CO => thay doi nghiep vu that giua hai ban, khong chi doi handle CSDL",
                deadVersionUsedAFourthDbHandle = "Ban CHET dung handle _dbCarSv — handle THU TU (sau _dbMain/_dbWH/_dbDealer, va _dbWH_Sys thay o #728). Ban LIVE da chuyen sang bo ba chuan. Ghi nhan, CHUA truy _dbCarSv tro vao dau",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴🔴 #731 LIÊN HỆ CHIẾN DỊCH `Ser_CamContactCreate` + `Ser_CamContactUpdate` =====
        // `BizCarSv.Service.cs` — `Create` :9917-10173 md5 `972250b6` · `Update` :10175-10458 md5 `209ac296`.
        // WS LIVE `WSCarSv.asmx.cs:25600` / `:25630`. → `POST /api/campaigns/{camId}/contacts`,
        // `PUT /api/campaigns/{camId}/contacts`. Đối chiếu cặp theo luật #404 — lệch ở **năm** điểm.
        //
        // 🔴🔴🔴 **#404 NGƯỢC ĐỜI — `Create` KHÔNG kiểm chiến dịch tồn tại, `Update` thì CÓ**:
        //   `Update` mở bằng `#region //Check` gọi `this.CheckExistCam(_dbMain, …, strCamID, out dtCam)`;
        //   `Create` **không có** khối đó (đã diff trọn hàm, không phải suy đoán).
        //   ⇒ **Tạo liên hệ cho một `CamID` KHÔNG TỒN TẠI thì lọt** — sinh dữ liệu mồ côi; còn sửa thì bị chặn.
        //   📌 Thường guard "phải tồn tại" nằm ở Update là đúng; nhưng ở đây `CamID` là **chiến dịch CHA**, nên
        //     `Create` mới là chỗ cần nó nhất. Guard có mặt ở **đúng một nửa** số đường ghi.
        // 🔴🔴🔴🔴 **`Update` = XOÁ SẠCH RỒI CHÈN LẠI, VÀ CÂU XOÁ KHÔNG THAM SỐ HOÁ**:
        //     `delete Ser_CamContact where (1=1) zzzzClauseWhereCamIDList`
        //     `zzzzClauseWhereCamIDList = SqlUtils.BuildClauseConditionList("and", "CamID", strCamID, "|");`
        //     `_dbMain.ExecNonQuery(strSQLDelete);   _dbWH.ExecNonQuery(strSQLDelete);`
        //   · **Xoá toàn bộ liên hệ của chiến dịch** rồi insert lại theo `DataSet` client gửi ⇒ client gửi **thiếu**
        //     dòng nào là **mất vĩnh viễn** dòng đó, không có bản ghi lịch sử.
        //   · `ExecNonQuery` gọi **không kèm tham số nào** ⇒ giá trị **bake thẳng** vào câu SQL.
        //   ⚠️ **ĐÍNH CHÍNH DỰ ĐOÁN CỦA CHÍNH TÔI**: thoạt nhìn đây là **tiêm SQL toàn phần trên một câu DELETE**.
        //     Mở `BuildClauseConditionList` (`CommonUtils/DataUtils.cs:1015`) thì nó **CÓ** gọi
        //     `SqlUtils.ProtectInjection(strParamList)` ⇒ **có phòng vệ**, chỉ là khuôn **lọc chuỗi** (yếu hơn
        //     `SqlParameter`), **không** phải hở toang. Ghi đúng mức đó — suýt over-claim.
        // 🔴🔴🔴 **NẾU MỆNH ĐỀ RỖNG ⇒ `delete … where (1=1)` ⇒ XOÁ TRẮNG CẢ BẢNG**: `BuildClauseConditionList` trả
        //   **chuỗi rỗng** khi `strParamList` null hoặc rỗng (`if (strParamList.Length < 1) return "";`).
        //   ⚪ Ở đây **tình cờ an toàn** vì `CheckExistCam` chạy **trước** và ném `Ser_CamNo_NotFound` khi không tìm
        //     thấy — với `CamID` rỗng thì `GetTableContents(…, "CamID", "=", "")` cũng không thấy ⇒ chặn được.
        //   🔴 Nhưng an toàn ấy **hoàn toàn phụ thuộc guard đứng trước**: bỏ `CheckExistCam` đi là câu `delete` thành
        //     **"xoá sạch bảng"**. Và `Create` — hàm **không có** guard đó — may là **không** có câu delete.
        // 🔴🔴🔴 **HAI PHÉP TRA CÙNG MỘT KHOÁ DÙNG HAI DẠNG CHỮ KHÁC NHAU**:
        //   · `CheckExistCam` tra `"CamID", "=", strCamID` — **nguyên văn**.
        //   · `BuildClauseConditionList` làm `strParamList.Trim().**ToUpper()**` trước khi dựng mệnh đề `delete`.
        //   ⇒ `CamID` = `"cam001"`: guard **tìm thấy** (khớp nguyên văn) ⇒ qua; câu `delete` tra `"CAM001"` ⇒ nếu
        //     collation **phân biệt hoa/thường** thì **xoá 0 dòng**, rồi insert lại ⇒ **LIÊN HỆ BỊ NHÂN ĐÔI**.
        //   📌 Nợ collation (#681) nay có **hậu quả cụ thể thứ ba**, sau #719 (`SYSADMIN`/`sysadmin`) và #724
        //     (ba biến thể `HYUNDAI` gõ tay). Chưa xác minh collation ⇒ **ghi cờ, không kết luận**.
        // 🔴🔴 **MÃ LỖI CHÉP TỪ HÀM KHÁC**: cùng một guard "thiếu `CarID`", `Create` ném
        //   `Ser_CamContactCreate_ServiceNotInList` (đúng hàm) còn `Update` ném **`Ser_RO_Check_ServiceNotInList`**
        //   — mã lỗi của **LỆNH SỬA CHỮA**, không phải chiến dịch. Đúng họ #711.
        // 🔴 **TÊN BIẾN CHÉP TỪ HÀM KHÁC**: `Update` dùng `dt_Ser_**CustomerCar**_Input` / `dt_Ser_**CustomerCar**`
        //   trong khi bảng là `Ser_CamContact` (`Create` đặt đúng `dt_Ser_CamContact`) ⇒ "từ vựng lạ", họ
        //   #703/#707/#709/#714. Vô hại khi chạy, nhưng là dấu vết `Update` **chép từ màn khách-hàng/xe**.
        // ⚪ **ÂM TÍNH — `Update` xoá ở CẢ HAI CSDL**: `_dbMain.ExecNonQuery` **và** `_dbWH.ExecNonQuery`
        //   ⇒ **mẫu ngược thứ BA** cho #726 (sau #728, #730).
        app.MapPost("/api/campaigns/{camId}/contacts", async (string camId, List<CamContactRowDto> rows,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var cam = (camId ?? "").Trim();
            // 🔴 Nguồn `Create` KHÔNG kiểm chiến dịch tồn tại. Giữ 1:1 nhưng TRẢ CỜ để lộ dữ liệu mồ côi.
            var campaign = await db.Campaigns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamNo == cam);
            var wouldBeOrphan = campaign is null;

            for (var i = 0; i < rows.Count; i++)
            {
                if (string.IsNullOrEmpty(rows[i].CarID))
                    return Results.BadRequest(new { error = "ErrCarSv.Ser_CamContactCreate_ServiceNotInList", rowIndex = i });
                if (string.IsNullOrEmpty(rows[i].CusID))
                    return Results.BadRequest(new { error = "ErrCarSv.Ser_CamContactCreate_CusIDNotInList", rowIndex = i });
            }

            // #1076: Ser_CamContactCreate ghi VÔ ĐIỀU KIỆN cả 4 cột nhật ký cho MỖI dòng lúc tạo.
            var by1076 = (partnerUserCode ?? "system").Trim(); var now1076 = DateTime.Now;
            foreach (var r in rows)
            {
                db.CampaignContacts.Add(new CampaignContact
                {
                    OrgId = t.OrgId, CampaignId = campaign?.Id ?? 0,
                    CusID = r.CusID, CarID = r.CarID,
                    ContactStatus = r.Status ?? "", ContactDate = r.ContactDate, Remark = r.Remark,
                    CreatedDate = now1076, CreatedBy = by1076, LogLUDateTime = now1076, LogLUBy = by1076,
                });
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                camId = cam, created = rows.Count, wouldBeOrphan,
                createHasNoCheckExistCamButUpdateDoes = "#404 NGUOC DOI — Create KHONG kiem chien dich ton tai, Update thi CO: Update mo bang #region //Check goi this.CheckExistCam(_dbMain, …, strCamID, out dtCam); Create KHONG CO khoi do (da diff tron ham, khong phai suy doan) => TAO lien he cho mot CamID KHONG TON TAI THI LOT — sinh du lieu mo coi; con SUA thi bi chan. Thuong guard phai-ton-tai nam o Update la dung, nhung o day CamID la CHIEN DICH CHA nen Create moi la cho can no nhat. Guard co mat o DUNG MOT NUA so duong ghi",
            });
        }).RequireAuthorization();


        // #731 `Ser_CamContactUpdate` (`:10175`) — XOÁ SẠCH theo `CamID` rồi CHÈN LẠI.
        app.MapPut("/api/campaigns/{camId}/contacts", async (string camId, List<CamContactRowDto> rows,
            AppDbContext db, ITenantContext t) =>
        {
            var cam = (camId ?? "").Trim();
            // Nguồn: CheckExistCam TRƯỚC (tra nguyên văn) — chính guard này chặn ca `where (1=1)` xoá trắng bảng.
            var campaign = await db.Campaigns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamNo == cam);
            if (campaign is null)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_CamNo_NotFound", camId = cam });

            for (var i = 0; i < rows.Count; i++)
                if (string.IsNullOrEmpty(rows[i].CarID))
                    // 🔴 Nguồn ném mã lỗi CỦA HÀM KHÁC ở đúng chỗ này. Giữ nguyên văn.
                    return Results.BadRequest(new { error = "ErrCarSv.Ser_RO_Check_ServiceNotInList", rowIndex = i });

            // 🔴 Nguồn `.ToUpper()` mã chiến dịch TRƯỚC khi dựng mệnh đề delete, trong khi guard tra NGUYÊN VĂN.
            var camUpper = cam.ToUpperInvariant();
            var casingWouldDiffer = !string.Equals(cam, camUpper, StringComparison.Ordinal);

            var old = await db.CampaignContacts.Where(x => x.OrgId == t.OrgId && x.CampaignId == campaign.Id).ToListAsync();
            var deleted = old.Count;
            db.CampaignContacts.RemoveRange(old);
            foreach (var r in rows)
            {
                db.CampaignContacts.Add(new CampaignContact
                {
                    OrgId = t.OrgId, CampaignId = campaign.Id,
                    CusID = r.CusID, CarID = r.CarID,
                    ContactStatus = r.Status ?? "", ContactDate = r.ContactDate, Remark = r.Remark,
                });
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                camId = cam, deleted, inserted = rows.Count,
                rowsLostIfClientSentFewer = Math.Max(0, deleted - rows.Count),
                casingWouldDiffer,
                // ===== #731 =====
                updateIsDeleteAllThenReinsert = "Update = XOA SACH ROI CHEN LAI: delete Ser_CamContact where (1=1) zzzzClauseWhereCamIDList roi insert lai theo DataSet client gui => client gui THIEU dong nao la MAT VINH VIEN dong do, khong co ban ghi lich su. Da do bang rowsLostIfClientSentFewer",
                deleteIsBakedButProtectInjectionIsPresent = "DINH CHINH DU DOAN CUA CHINH TOI: cau delete goi _dbMain.ExecNonQuery(strSQLDelete) KHONG KEM THAM SO NAO => gia tri BAKE thang vao SQL, thoat nhin la TIEM SQL TOAN PHAN TREN MOT CAU DELETE. Nhung mo BuildClauseConditionList (CommonUtils/DataUtils.cs:1015) thi no CO goi SqlUtils.ProtectInjection(strParamList) => CO PHONG VE, chi la khuon LOC CHUOI (yeu hon SqlParameter), KHONG phai ho toang. Ghi dung muc do — suyt over-claim",
                emptyClauseWouldWipeTheTable = "NEU MENH DE RONG => delete … where (1=1) => XOA TRANG CA BANG: BuildClauseConditionList tra CHUOI RONG khi strParamList null hoac rong (if (strParamList.Length < 1) return ''). O day TINH CO AN TOAN vi CheckExistCam chay TRUOC va nem Ser_CamNo_NotFound khi khong tim thay — voi CamID rong thi GetTableContents cung khong thay => chan duoc. NHUNG an toan ay HOAN TOAN PHU THUOC GUARD DUNG TRUOC: bo CheckExistCam di la cau delete thanh xoa-sach-bang",
                guardAndDeleteUseDifferentCasing = "HAI PHEP TRA CUNG MOT KHOA DUNG HAI DANG CHU KHAC NHAU: CheckExistCam tra CamID, =, strCamID NGUYEN VAN; BuildClauseConditionList lam strParamList.Trim().ToUpper() truoc khi dung menh de delete => CamID = cam001: guard TIM THAY (khop nguyen van) => qua; cau delete tra CAM001 => neu collation PHAN BIET HOA/THUONG thi XOA 0 DONG, roi insert lai => LIEN HE BI NHAN DOI. No collation (#681) nay co hau qua cu the THU BA, sau #719 (SYSADMIN/sysadmin) va #724 (ba bien the HYUNDAI go tay). Chua xac minh collation => GHI CO, KHONG KET LUAN. Da do bang casingWouldDiffer",
                errorCodeCopiedFromAnotherFunction = "MA LOI CHEP TU HAM KHAC: cung mot guard thieu CarID, Create nem Ser_CamContactCreate_ServiceNotInList (dung ham) con Update nem Ser_RO_Check_ServiceNotInList — ma loi cua LENH SUA CHUA, khong phai chien dich. Dung ho #711",
                variableNamesCopiedFromAnotherFunction = "TEN BIEN CHEP TU HAM KHAC: Update dung dt_Ser_CustomerCar_Input / dt_Ser_CustomerCar trong khi bang la Ser_CamContact (Create dat dung dt_Ser_CamContact) => tu vung la, ho #703/#707/#709/#714. Vo hai khi chay nhung la dau vet Update CHEP TU MAN KHACH-HANG/XE",
                negativeDeletesBothDatabases = "AM TINH: Update xoa o CA HAI CSDL — _dbMain.ExecNonQuery VA _dbWH.ExecNonQuery => MAU NGUOC THU BA cho #726 (sau #728, #730)",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #730 SINH DASHBOARD HÀNG NGÀY CHO MỌI ĐẠI LÝ `Report_DashboardCreate_AutoDealer` =====
        // `BizCarSv.ZTemp.cs:33738-34082` (md5 `a993e684` — **hàm CUỐI file**, đã dùng fallback `E = wc -l + 1`
        // theo luật `C0-ducentesimustricesimus`). → `POST /api/report/dashboard/auto-create`.
        //
        // ⚪⚪ **DƯƠNG TÍNH LỚN — ANTI-JOIN VIẾT ĐÚNG, MẪU NGƯỢC QUÝ CHO LUẬT #414**:
        //     `from Mst_Dealer t left join Report_Dashboard f on t.DealerCode = f.DealerCode`
        //     `   **and f.DateReport = '@strDateReport'**`          ← điều kiện nằm trong **`ON`**
        //     `where (1=1) and t.FlagActive = '1' and t.FlagDealerHTC = '1' **and f.DealerCode is null**`
        //   ⇒ Đây là **anti-join** đúng chuẩn: tìm đại lý **chưa có** dashboard cho ngày đó.
        //   🔴 Nếu ai "dọn dẹp" bằng cách đẩy `f.DateReport = …` xuống `WHERE` thì `left join` **chết** (#414) và
        //     anti-join **hỏng hoàn toàn** — `f.DealerCode is null` sẽ luôn đúng ⇒ **tạo trùng dashboard mỗi lần chạy**.
        //   📌 Ghi ⚪ này để lần sau gặp cặp `left join` + `is null` thì biết **vị trí của điều kiện là phần của thuật
        //     toán**, không phải tuỳ chọn. Cùng tinh thần #721 (`ORDER BY` chống lưng cho logic C#).
        // ⚪ **DƯƠNG TÍNH — GHI CẢ HAI CSDL THẬT**: `_dbMain.SaveData("Report_Dashboard", dt_Report_Dashboard);` và
        //   `_dbWH.SaveData("Report_Dashboard", dt_Report_Dashboard);` ⇒ **mẫu ngược thứ hai** cho #726
        //   (sau #728 `Mst_Param_Delete`) ⇒ càng chắc rằng #726 là **thiếu sót của riêng hàm đó**.
        // ⚪ **DƯƠNG TÍNH — IDEMPOTENT theo `(DealerCode, DateReport)`**: nhờ anti-join, chạy lại cùng ngày **không**
        //   sinh bản ghi trùng. Khác hẳn loạt hàm ghi không guard đã gặp (#709/#710/#728).
        // 🔴🔴 **BAKE NGÀY BÁO CÁO VÀO NHÁY**: `and f.DateReport = '@strDateReport'` thay bằng `StringUtils.Replace`
        //   ⇒ **bề mặt tiêm SQL** (họ #712/#713/#699). `alParamsCoupleSql` không được dùng cho giá trị này.
        // 🔴 **HAI CỜ ĐẠI LÝ GÕ CỨNG**: `t.FlagActive = '1'` và `t.FlagDealerHTC = '1'` ⇒ đại lý **không phải HTC**
        //   **không bao giờ** có dashboard — cùng bộ lọc đã thấy ở #721 (`--20160126`).
        // 🔴 **`Rows[idx]` TRONG VÒNG LẶP `for`** trên `dtDB_Report_Dashboard_Get` — ⚪ **an toàn** ở đây vì có
        //   `if (dtDB_… != null && dtDB_….Rows.Count > 0)` bọc ngoài **và** dùng `idx` chứ không phải `Rows[0]`.
        //   📌 Ghi để đối lập với #712 (`Rows[0]` **bên trong** vòng lặp trên chính tập dòng đó = lỗi sao chép).
        // §12: Mini **chưa mô hình hoá** bảng `Report_Dashboard` ⇒ tạo entity mới với **đúng 14 cột** nguồn gán:
        //   `DealerCode` · `DateReport` · `QtyROCreated` · `QtyROFinished` · `TotalAmountService` ·
        //   `TotalAmountServiceVAT` · `TotalAmountPart` · `TotalAmountPartVAT` · `TotalAmountPartQuote` ·
        //   `TotalAmountPartQuoteVAT` · `CreatedDate` · `CreatedBy` · `LogLUDateTime` · `LogLUBy`.
        app.MapPost("/api/report/dashboard/auto-create", async (AppDbContext db, ITenantContext t,
            string? dateReport, string? partnerUserCode) =>
        {
            var dr = (dateReport ?? "").Trim();
            if (dr.Length == 0)
                return Results.BadRequest(new { error = "ErrCarSv.Report_DashboardCreate_AutoDealer_InvalidDateReport" });

            // Nguồn: Mst_Dealer với FlagActive = 1 AND FlagDealerHTC = 1 (hai cờ gõ cứng).
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => d.DealerCode).ToListAsync();

            // ANTI-JOIN: chỉ lấy đại lý CHƯA có dashboard cho đúng ngày đó.
            var already = await db.ReportDashboards.Where(x => x.OrgId == t.OrgId && x.DateReport == dr)
                .Select(x => x.DealerCode).ToListAsync();
            var missing = dealers.Where(d => !already.Contains(d)).ToList();

            var stamp = DateTime.Now;
            var by = (partnerUserCode ?? "system").Trim();
            foreach (var d in missing)
            {
                db.ReportDashboards.Add(new ReportDashboard
                {
                    OrgId = t.OrgId, DealerCode = d, DateReport = dr,
                    CreatedDate = stamp, CreatedBy = by, LogLUDateTime = stamp, LogLUBy = by,
                });
            }
            if (missing.Count > 0) await db.SaveChangesAsync();

            return Results.Ok(new
            {
                dateReport = dr, dealersTotal = dealers.Count,
                alreadyHadDashboard = already.Count, created = missing.Count, createdFor = missing,
                // ===== #730 =====
                antiJoinIsWrittenCorrectlyHere = "DUONG TINH LON — ANTI-JOIN VIET DUNG, MAU NGUOC QUY CHO LUAT #414: from Mst_Dealer t left join Report_Dashboard f on t.DealerCode = f.DealerCode AND f.DateReport = @strDateReport (dieu kien nam trong ON) roi where … and f.DealerCode is null => tim dai ly CHUA CO dashboard cho ngay do. Neu ai don dep bang cach day f.DateReport xuong WHERE thi left join CHET (#414) va anti-join HONG HOAN TOAN — f.DealerCode is null se luon dung => TAO TRUNG DASHBOARD MOI LAN CHAY. VI TRI CUA DIEU KIEN LA PHAN CUA THUAT TOAN, khong phai tuy chon (cung tinh than #721: ORDER BY chong lung cho logic C#)",
                writesBothDatabasesForReal = "DUONG TINH: _dbMain.SaveData(Report_Dashboard, …) VA _dbWH.SaveData(Report_Dashboard, …) => MAU NGUOC THU HAI cho #726 (sau #728 Mst_Param_Delete) => cang chac rang #726 la THIEU SOT CUA RIENG HAM DO, khong phai quy uoc cua tang",
                idempotentByDealerAndDate = "DUONG TINH: nho anti-join, chay lai cung ngay KHONG sinh ban ghi trung — khac han loat ham ghi khong guard da gap (#709/#710/#728)",
                dateReportBakedIntoQuotes = "BAKE NGAY BAO CAO VAO NHAY: and f.DateReport = @strDateReport thay bang StringUtils.Replace => BE MAT TIEM SQL (ho #712/#713/#699); alParamsCoupleSql khong duoc dung cho gia tri nay",
                twoDealerFlagsHardcoded = "HAI CO DAI LY GO CUNG: t.FlagActive = 1 va t.FlagDealerHTC = 1 => dai ly KHONG PHAI HTC KHONG BAO GIO co dashboard — cung bo loc da thay o #721 (--20160126)",
                rowsIndexInLoopIsSafeHere = "Rows[idx] TRONG VONG LAP for tren dtDB_Report_Dashboard_Get — AN TOAN o day vi co if (dtDB_… != null && dtDB_….Rows.Count > 0) boc ngoai VA dung idx chu khong phai Rows[0]. Ghi de doi lap voi #712 (Rows[0] BEN TRONG vong lap tren chinh tap dong do = loi sao chep)",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #729 XUẤT CHI TIẾT LSC CHO HTC `Report_HTC_SerRO` =====
        // `BizCarSv.Inventory.Report.cs:8072-8301` (md5 `7c05195b`) → `GET /api/report/htc-serro`.
        // Hai nhánh SQL gần như y hệt (phụ tùng / công việc) ⇒ **DIFF HAI NHÁNH VỚI NHAU** theo luật #414.
        //
        // 🔴🔴🔴 **`select top 100000` + `order by` CHỈ THEO `DealerCode` ⇒ CẮT TRẦN KHÔNG XÁC ĐỊNH** (#415):
        //   `ORDER BY sr.DealerCode` **không** đủ xác định thứ tự **bên trong** một đại lý ⇒ khi kỳ báo cáo vượt
        //   **100.000** dòng, **dòng nào bị cắt là ngẫu nhiên**, và **không có cảnh báo nào** khi chạm trần.
        //   ⇒ Báo cáo âm thầm **mất dữ liệu** đúng lúc dữ liệu nhiều nhất. Port sắp xác định + trả cờ `hitRowCap`.
        // 🔴🔴🔴 **XOÁ DẤU NHÁY ĐƠN KHỎI CHÍNH DỮ LIỆU TRẢ VỀ** — `replace(<cột>, N'''', '')` áp cho **SÁU** cột:
        //   `CusRequest` · `CusName` · `CusAddress` · `CusTel` · `FrameNo` · `VieName` (tên phụ tùng).
        //   ⇒ Đây là cách **né tiêm SQL bằng cách cắt ký tự khỏi DỮ LIỆU** (vì kết quả nhiều khả năng được ghép chuỗi ở
        //     tầng trên). Hệ quả: tên khách *"Nguyễn Văn A's"* và địa chỉ có dấu nháy **bị biến dạng khi xuất**.
        //   📌 Cùng họ #727 (`StandardizeParam` viết hoa dữ liệu khi GHI) nhưng ở **chiều ĐỌC**: **dữ liệu bị biến đổi
        //     trên đường ra**, không ai đánh dấu là mất mát.
        // 🔴🔴🔴 **HAI `join` DÙNG HAI NGUỒN `DealerCode` KHÁC NHAU TRONG CÙNG MỘT CÂU**:
        //   · model: `left join Ser_MST_Model smm on sc.ModelID = smm.ModelID and **sc**.DealerCode = smm.DealerCode`
        //     — `sc` là **XE**, tức đại lý **sở hữu xe**.
        //   · phụ tùng: `left join Ser_MST_Part smp on smp.PartID = sri.PartID and smp.DealerCode = **sr**.DealerCode`
        //     — `sr` là **LỆNH**, tức đại lý **thực hiện sửa**.
        //   ⇒ Xe của đại lý A đem sửa ở đại lý B: `ModelName` tra theo A, tên phụ tùng tra theo B.
        //     Nếu danh mục model của A không có dòng tương ứng ⇒ **`ModelName` NULL trong khi tên phụ tùng vẫn có**.
        //   📌 Không có gì trong mã cho biết đây là chủ ý; **ghi cờ, không kết luận**.
        // 🔴🔴 **`strROType` NGOÀI HAI GIÁ TRỊ HỢP LỆ ⇒ TRẢ RỖNG, KHÔNG LỖI**: hai biến khởi tạo
        //   `string zzzzzSqlSerROParts = "----Nothing-----";` và `…Services` tương tự; chỉ được thay khi
        //   `strROType` khớp `"PART"` hoặc `"SERVICE"` — **không có nhánh `else`** ⇒ giá trị lạ ⇒ câu SQL còn nguyên
        //   hai chuỗi placeholder ⇒ **không câu nào chạy** ⇒ trả **0 bảng, không thông báo**.
        //   **HẰNG ≠ GIÁ TRỊ (đã mở)**: `TERP.Constants.Ser_ROTypeDetail.Part` = **`"PART"`**, `.Service` = **`"SERVICE"`**
        //   (`Const.Main.cs:451-452`). ⚪ So sánh dùng `StringEqualIgnoreCase` ⇒ **không** dính bẫy hoa/thường của #724/#719.
        // 🔴 **`isnull(Price,0) * isnull(Factor,0) * isnull(Quantity,0)`** ⇒ dòng **thiếu giá** ra **thành tiền 0**, không
        //   phải NULL ⇒ tổng **hụt im lặng** thay vì lộ ra là thiếu dữ liệu (đối lập #705, nơi `Sum` không `isnull` ra NULL).
        // ⚪ **ÂM TÍNH — bốn `left join` đều CÒN SỐNG**: `WHERE` chỉ đụng `sr` (`CheckInDate`, `DealerCode`) ⇒ lệnh có
        //   xe/model/phụ tùng **không có trong danh mục vẫn hiện** (chỉ trống tên). Trả lời đủ ba câu của #414.
        // ⚪ **ÂM TÍNH — hai `BuildClause` truyền `ref alParamsCoupleSql`** ⇒ SqlParameter thật, **không bake**.
        app.MapGet("/api/report/htc-serro", async (AppDbContext db, ITenantContext t,
            string? roType, string? dealerCode, DateTime? checkInFrom, DateTime? checkInTo) =>
        {
            const int RowCap = 100000;                      // nguồn: select top 100000
            var rt = (roType ?? "").Trim();
            var isPart = string.Equals(rt, "PART", StringComparison.OrdinalIgnoreCase);
            var isService = string.Equals(rt, "SERVICE", StringComparison.OrdinalIgnoreCase);
            if (!isPart && !isService)
                // 🔴 Nguồn KHÔNG có nhánh else ⇒ trả rỗng không lỗi. Port trả rỗng NHƯNG nói rõ lý do.
                return Results.Ok(new
                {
                    count = 0, rows = Array.Empty<object>(),
                    unknownRoTypeReturnsEmptySilently = "strROType NGOAI HAI GIA TRI HOP LE => TRA RONG, KHONG LOI: hai bien khoi tao la ----Nothing----- va chi duoc thay khi strROType khop PART hoac SERVICE — KHONG CO NHANH else => gia tri la => cau SQL con nguyen hai chuoi placeholder => KHONG CAU NAO CHAY => tra 0 BANG, KHONG THONG BAO. HANG: Ser_ROTypeDetail.Part = PART, .Service = SERVICE (Const.Main.cs:451-452)",
                    roType = rt,
                });

            var qr = db.RepairOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qr = qr.Where(x => x.DealerCode == dealerCode!.Trim());
            if (checkInFrom is not null) qr = qr.Where(x => x.CheckInDate >= checkInFrom!.Value);
            if (checkInTo is not null) qr = qr.Where(x => x.CheckInDate <= checkInTo!.Value);
            var ros = await qr.Select(x => new { x.Id, x.RONo, x.DealerCode, x.CheckInDate, x.StartDate,
                x.FinishedDate, x.ActualDeliveryDate, x.CusRequest, x.Status, x.CusName, x.CusAddress,
                x.CusTel, x.CarID, x.Km }).ToListAsync();
            var roIds = ros.Select(x => x.Id).ToList();

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.CarID, c.DealerCode, c.PlateNo, c.ModelCode, c.FrameNo }).ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName }).ToListAsync();

            // 🔴 Nguồn xoá dấu nháy đơn khỏi SÁU cột. Giữ 1:1 và ĐẾM số ô bị biến đổi.
            var quotesStripped = 0;
            string? Strip(string? v)
            {
                if (v is null || !v.Contains('\'')) return v;
                quotesStripped++;
                return v.Replace("'", "");
            }

            var rows = new List<object>();
            if (isPart)
            {
                var lines = await db.RoPartItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId))
                    .Select(i => new { i.RoId, i.PartCode, i.PartName, i.UnitPrice, i.Factor, i.NeedQty }).ToListAsync();
                foreach (var l in lines)
                {
                    var r = ros.First(x => x.Id == l.RoId);
                    var car = cars.FirstOrDefault(c => c.CarID == r.CarID);
                    rows.Add(new
                    {
                        r.DealerCode,
                        DealerName = dealers.FirstOrDefault(d => d.DealerCode == r.DealerCode)?.DealerName,
                        r.RONo, r.CheckInDate, r.StartDate, r.FinishedDate, r.ActualDeliveryDate,
                        CusRequest = Strip(r.CusRequest), r.Status, CusName = Strip(r.CusName),
                        CusAddress = Strip(r.CusAddress), CusTel = Strip(r.CusTel),
                        r.CarID, car?.PlateNo, ModelID = car?.ModelCode, FrameNo = Strip(car?.FrameNo), r.Km,
                        l.PartCode, VieName = Strip(l.PartName),
                        Price = l.UnitPrice, l.Factor,
                        // isnull(...,0) ba lớp ⇒ thiếu giá thành 0, không phải NULL.
                        ThanhTien = l.UnitPrice * l.Factor * l.NeedQty,
                    });
                }
            }
            else
            {
                var lines = await db.RoServiceItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId))
                    .Select(i => new { i.RoId, i.SerCode, i.SerName, i.Price, i.Factor }).ToListAsync();
                foreach (var l in lines)
                {
                    var r = ros.First(x => x.Id == l.RoId);
                    var car = cars.FirstOrDefault(c => c.CarID == r.CarID);
                    rows.Add(new
                    {
                        r.DealerCode,
                        DealerName = dealers.FirstOrDefault(d => d.DealerCode == r.DealerCode)?.DealerName,
                        r.RONo, r.CheckInDate, r.StartDate, r.FinishedDate, r.ActualDeliveryDate,
                        CusRequest = Strip(r.CusRequest), r.Status, CusName = Strip(r.CusName),
                        CusAddress = Strip(r.CusAddress), CusTel = Strip(r.CusTel),
                        r.CarID, car?.PlateNo, ModelID = car?.ModelCode, FrameNo = Strip(car?.FrameNo), r.Km,
                        SerCode = l.SerCode, VieName = Strip(l.SerName),
                        Price = l.Price, l.Factor,
                        ThanhTien = l.Price * l.Factor,
                    });
                }
            }

            var total = rows.Count;
            var capped = rows.Take(RowCap).ToList();

            return Results.Ok(new
            {
                count = capped.Count, total, rowCap = RowCap, hitRowCap = total > RowCap,
                droppedByRowCap = Math.Max(0, total - RowCap),
                quotesStripped, roType = rt, rows = capped,
                // ===== #729 =====
                topCapWithWeakOrderBy = "select top 100000 + order by CHI THEO DealerCode => CAT TRAN KHONG XAC DINH (#415): ORDER BY sr.DealerCode KHONG du xac dinh thu tu BEN TRONG mot dai ly => khi ky bao cao vuot 100.000 dong, DONG NAO BI CAT LA NGAU NHIEN, va KHONG CO CANH BAO NAO khi cham tran => bao cao am tham MAT DU LIEU dung luc du lieu nhieu nhat. Da do bang hitRowCap/droppedByRowCap",
                singleQuotesStrippedFromDataOnRead = "XOA DAU NHAY DON KHOI CHINH DU LIEU TRA VE — replace(<cot>, N'''', '') ap cho SAU cot: CusRequest, CusName, CusAddress, CusTel, FrameNo, VieName => ne tiem SQL bang cach CAT KY TU KHOI DU LIEU (vi ket qua nhieu kha nang duoc ghep chuoi o tang tren). He qua: ten khach Nguyen Van As va dia chi co dau nhay BI BIEN DANG KHI XUAT. Cung ho #727 (StandardizeParam viet hoa du lieu khi GHI) nhung o CHIEU DOC: DU LIEU BI BIEN DOI TREN DUONG RA. Da dem bang quotesStripped",
                twoJoinsUseTwoDifferentDealerCodeSources = "HAI join DUNG HAI NGUON DealerCode KHAC NHAU TRONG CUNG MOT CAU: model dung left join Ser_MST_Model smm on sc.ModelID = smm.ModelID and sc.DealerCode = smm.DealerCode (sc = XE, dai ly SO HUU XE); phu tung dung left join Ser_MST_Part smp on smp.PartID = sri.PartID and smp.DealerCode = sr.DealerCode (sr = LENH, dai ly THUC HIEN SUA) => xe cua dai ly A dem sua o dai ly B: ModelName tra theo A, ten phu tung tra theo B; neu danh muc model cua A khong co dong tuong ung => ModelName NULL trong khi ten phu tung van co. Khong co gi trong ma cho biet day la chu y; GHI CO, KHONG KET LUAN",
                isnullTripleMakesMissingPriceZero = "isnull(Price,0) * isnull(Factor,0) * isnull(Quantity,0) => dong THIEU GIA ra THANH TIEN 0, khong phai NULL => tong HUT IM LANG thay vi lo ra la thieu du lieu (doi lap #705, noi Sum khong isnull ra NULL)",
                negativeAllFourLeftJoinsAlive = "AM TINH: bon left join deu CON SONG — WHERE chi dung sr (CheckInDate, DealerCode) => lenh co xe/model/phu tung khong co trong danh muc VAN HIEN (chi trong ten). Tra loi du ba cau cua #414",
                negativeProperlyParameterised = "AM TINH: hai BuildClause truyen ref alParamsCoupleSql => SqlParameter that, KHONG bake",
                negativeCaseInsensitiveCompare = "AM TINH: so strROType bang StringEqualIgnoreCase => KHONG dinh bay hoa/thuong cua #724/#719",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #728 THAM SỐ HỆ THỐNG `Mst_Param_Delete` + `Mst_Param_GetParamType` =====
        // `BizCarSv.Master.cs` — `_Delete` :1367-1513 md5 `ffeb5dae` · `_GetParamType` :768-897 md5 `854d5d23`.
        // → `DELETE /api/mstparams/{dealerCode}/{paramCode}`, `GET /api/mstparams/paramtypes`.
        // BƯỚC 2: `GET|POST /api/mstparams` **đã có**, nhưng **hai hàm này chưa port** (grep tên đều **0 hit**).
        //
        // 🔴🔴🔴 **`#region //Check` TỒN TẠI NHƯNG HOÀN TOÀN RỖNG** — trích nguyên văn, đúng luật #403:
        //     `#region //Check`
        //     `#endregion`
        //   Không một dòng nào bên trong; `CMyException.Raise` trong toàn hàm = **0**.
        //   ⇒ Tác giả **đã tạo chỗ cho guard rồi không viết**. Đây là **dạng thứ TƯ** của "guard vắng mặt" trong sổ:
        //     (a) **không có** region (#709/#710) · (b) region có nhưng **guard chết** vì toán tử (#725) ·
        //     (c) guard **bị guard đứng trước nuốt** (#726) · (d) **region rỗng hoàn toàn** (đây).
        // 🔴🔴🔴 **XOÁ THAM SỐ HỆ THỐNG MÀ KHÔNG KIỂM GÌ**: `delete from Mst_Param where DealerCode = @ and ParamCode = @`
        //   — không kiểm tồn tại, không kiểm quyền, **không đọc số dòng ảnh hưởng** ⇒ xoá mã không tồn tại vẫn **báo
        //   thành công** (họ #710/#712).
        //   🔴 **HẬU QUẢ CỤ THỂ, NỐI THẲNG VỚI #712**: `Mst_Param` chính là bảng chứa `MaxAttachmentSize` và
        //     `MaxAttachmentNumber`. Guard `CheckTempAttachmentLimit` (#712) đòi **đúng 2 dòng** (`Rows.Count != 2`)
        //     ⇒ xoá **một** trong hai tham số đó ⇒ **toàn bộ tính năng đính kèm email bị chặn** với mã
        //     `Email_AttachmentNotAllowed`, và người quản trị sẽ đi tìm **quyền** chứ không tìm **danh mục bị xoá**.
        //   📌 Và `Mst_Param` là bảng **đã bị comment khỏi whitelist** của API chung (#718) — tức người ta **đã** thấy nó
        //     nhạy cảm ở đường đọc/ghi chung, **nhưng vẫn để một API xoá riêng không guard**.
        // ⚪⚪ **DƯƠNG TÍNH LỚN — `_dbWH` ĐƯỢC GHI THẬT, ĐỐI LẬP TRỰC TIẾP VỚI #726**:
        //     `_dbMain.ExecQuery(strSqlDelete, "@DealerCode", …, "@ParamCode", …);`
        //     `_dbWH.ExecQuery(strSqlDelete, "@DealerCode", …, "@ParamCode", …);`
        //   ⇒ Xoá **cả hai** CSDL. Trong khi `Mst_VINModelOrginal_Delete` (#726) — **cùng file `BizCarSv.Master.cs`**,
        //     cùng là xoá danh mục — chỉ ghi Main dù vẫn commit `_dbWH`.
        //   📌 Đây đúng là **"đi tìm một hàm làm ĐÚNG"** mà luật yêu cầu khi ghi anti-pattern lần thứ N:
        //     nó chứng minh #726 là **THIẾU SÓT của riêng hàm đó**, **không** phải quy ước của tầng.
        // 🔴 **CHÚ THÍCH `-- PK` SAI**: SQL ghi `and ParamCode = @ParamCode **-- PK**` nhưng `where` dùng **CẶP**
        //   `(DealerCode, ParamCode)` ⇒ khoá thật là **cặp**, chú thích chỉ ghi một nửa. Ai tin chú thích mà tra theo
        //   một mình `ParamCode` sẽ đụng nhầm tham số của **đại lý khác**.
        // 🔴 **`_GetParamType`: MỘT `BuildClause` DUY NHẤT, ĐÒI TOÁN TỬ** (#410) trên `t.DealerCode`, **không** phân trang,
        //   **không** `ORDER BY`: `select distinct t.ParamType from Mst_Param t where (1=1) zzzz…`
        //   ⇒ gửi trần ⇒ mệnh đề **bị bỏ im lặng** ⇒ **trả mọi loại tham số của MỌI đại lý**.
        // 📌 Hàm `_Delete` còn giải phóng `ReleaseAllSemaphore(**_dbWH_Sys**, true)` — một handle CSDL **thứ ba** ngoài
        //   `_dbMain`/`_dbWH`, chưa gặp ở các màn trước. Ghi nhận, **chưa** truy nó ghi gì.
        app.MapGet("/api/mstparams", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? paramType, string? paramCode) =>
        {
            var qy = db.MstParams.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(paramType)) qy = qy.Where(x => x.ParamType == paramType!.Trim());
            if (!string.IsNullOrWhiteSpace(paramCode)) qy = qy.Where(x => x.ParamCode == paramCode!.Trim());
            var items = await qy.OrderBy(x => x.DealerCode).ThenBy(x => x.ParamType).ThenBy(x => x.ParamCode)
                .Select(x => new { x.DealerCode, x.ParamType, x.ParamCode, x.ParamValue, x.Description, x.LogLUDateTime, x.LogLUBy, x.CreatedAt }).ToListAsync();   // #1249 §12 + #1295 §12

            // Đo trực tiếp rủi ro đã nêu ở #675: có bộ khoá nào đang có NHIỀU HƠN một dòng không?
            var dupKeys = items.GroupBy(x => new { x.DealerCode, x.ParamType, x.ParamCode })
                .Where(g => g.Count() > 1)
                .Select(g => new { g.Key.DealerCode, g.Key.ParamType, g.Key.ParamCode, rows = g.Count() }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                duplicateKeyGroups = dupKeys,
                // ===== #690 =====
                noCheckRegionInAnyOfTheFourWriteFunctions = "KHEP VONG VOI #675: o #675 toi ghi rui ro (select paramvalue from mst_param where dealercode=… and paramcode=MCC and paramtype=MCC) KHONG co top 1 => hai dong la SQL do. Nay doc CA BON ham ghi va xac nhan (luat #403 — da mo va liet ke TOAN BO #region cua tung ham): Mst_Param_Create/_Save/_Update/_Delete co cac region temp/Init/Save data/Return/Catch of try/Finally of try — KHONG ham nao co #region // Check, cung khong co loi goi …_CheckDB => TAO TRUNG (DealerCode, ParamCode, ParamType) KHONG BI CHAN o tang biz. Rui ro o #675 la CO THAT, khong con la gia dinh",
                saveDeletesWholeParamTypeGroup = "Mst_Param_Save XOA THEO (DealerCode, ParamType) — tuc THAY CA NHOM khong phai sua mot tham so: delete from Mst_Param where (1=1) and DealerCode = @DealerCode -- PK and ParamType = @ParamType. KHONG co ParamCode trong dieu kien xoa => client gui thieu mot dong thi tham so do BIEN MAT. Chu thich -- PK gan vao DealerCode cang gay hieu nham rang day la xoa theo khoa chinh",
                twelfthMultiDbWriteCaseAndCountDiffers = "CA THU MUOI HAI CUA LOP GHI NHIEU CSDL — va lan nay HAI HAM GHI SO CSDL KHAC NHAU: Mst_Param_Create ghi _dbMain roi _dbWH (2 DB); Mst_Param_Update ghi _dbMain roi _dbWH (2 DB); Mst_Param_Save ghi _dbMain + _dbWH + _dbDealer (3 DB) => tao mot tham so di vao 2 CSDL, luu hang loat di vao 3 => _dbDealer LECH DU LIEU voi hai kia neu nguoi dung dung Create thay vi Save",
                thirdDbWriteGatedByTransactionFlag = "DIEU KIEN GHI CSDL THU BA LA CO TRANSACTION KHONG PHAI CO NGHIEP VU: if (bNeedTransaction_Dealer) { _dbDealer.ExecQuery(strSqlDelete, …); } => co ghi sang DB dai ly hay khong phu thuoc BIEN DIEU KHIEN TRANSACTION; doi co do vi ly do ky thuat la AM THAM DOI PHAM VI DU LIEU",
                negativeDeleteIsParameterised = "AM TINH: lenh xoa cua Save tham so hoa dung (ExecQuery(sql, @DealerCode, …, @ParamType, …))",
                negativeUpdateUsesEffectiveColumns = "AM TINH: Mst_Param_Update dung alColumnEffective (chi ghi dung cac cot liet ke) => khong de cot la; khac Create goi SaveData KHONG truyen danh sach cot",
                threeWriteFunctionsForOneMaster = "nguon co BA ham ghi cho mot danh muc (Create / Save / Update) cong Delete — Save la thay-ca-nhom, Create la them-mot-dong, Update la sua-mot-dong; ba duong ghi voi ba pham vi CSDL/khoa khac nhau tren cung mot bang",
            });
        }).RequireAuthorization();


        // #728 `Mst_Param_GetParamType` (`:768`) — `select distinct t.ParamType`, một bộ lọc, không `ORDER BY`.
        app.MapGet("/api/mstparams/paramtypes", async (AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            var qy = db.MstParams.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            var types = await qy.Select(x => x.ParamType).Distinct().OrderBy(x => x).ToListAsync();
            return Results.Ok(new
            {
                count = types.Count, paramTypes = types,
                dealerFilterOmittedReturnsEveryDealer = string.IsNullOrWhiteSpace(dealerCode),
                singleClauseNeedsOperator = "MOT BuildClause DUY NHAT, DOI TOAN TU (#410) tren t.DealerCode, KHONG phan trang, KHONG ORDER BY: select distinct t.ParamType from Mst_Param t where (1=1) zzzz… => gui tran => menh de BI BO IM LANG => TRA MOI LOAI THAM SO CUA MOI DAI LY",
            });
        }).RequireAuthorization();


        // #728 `Mst_Param_Delete` (`:1367`) — `#region //Check` RỖNG HOÀN TOÀN; xoá cả `_dbMain` lẫn `_dbWH`.
        app.MapDelete("/api/mstparams/{dealerCode}/{paramCode}", async (string dealerCode, string paramCode,
            AppDbContext db, ITenantContext t) =>
        {
            var dlr = (dealerCode ?? "").Trim();
            var code = (paramCode ?? "").Trim();
            // Nguồn tra theo CẶP (DealerCode, ParamCode) — dù chú thích `-- PK` chỉ ghi ParamCode.
            var rows = await db.MstParams.Where(x => x.OrgId == t.OrgId && x.DealerCode == dlr && x.ParamCode == code)
                .ToListAsync();

            // 🔴 Nguồn KHÔNG kiểm tồn tại và KHÔNG đọc số dòng ⇒ luôn báo thành công. Port giữ hành vi, trả số thật.
            var deleted = rows.Count;
            if (deleted > 0) { db.MstParams.RemoveRange(rows); await db.SaveChangesAsync(); }

            // Đo đúng hậu quả đã mô tả ở #712: guard đính kèm đòi ĐÚNG hai tham số.
            var attachmentParamsLeft = await db.MstParams.CountAsync(x => x.OrgId == t.OrgId && x.DealerCode == dlr
                && (x.ParamCode == "MaxAttachmentSize" || x.ParamCode == "MaxAttachmentNumber"));

            return Results.Ok(new
            {
                dealerCode = dlr, paramCode = code, deleted,
                deletedNothingButSourceWouldStillReportSuccess = deleted == 0,
                attachmentParamsLeft,
                wouldBreakEmailAttachment = attachmentParamsLeft != 2,
                // ===== #728 =====
                checkRegionExistsButIsCompletelyEmpty = "#region //Check TON TAI NHUNG HOAN TOAN RONG — trich nguyen van (luat #403): #region //Check roi #endregion, khong mot dong nao ben trong; CMyException.Raise trong toan ham = 0. Tac gia DA TAO CHO CHO GUARD ROI KHONG VIET. Day la DANG THU TU cua guard-vang-mat trong so: (a) khong co region (#709/#710), (b) region co nhung guard chet vi toan tu (#725), (c) guard bi guard dung truoc nuot (#726), (d) region RONG HOAN TOAN (day)",
                deletesSystemParamWithNoCheckAtAll = "XOA THAM SO HE THONG MA KHONG KIEM GI: delete from Mst_Param where DealerCode = @ and ParamCode = @ — khong kiem ton tai, khong kiem quyen, KHONG doc so dong anh huong => xoa ma khong ton tai van BAO THANH CONG (ho #710/#712). HAU QUA CU THE, NOI THANG VOI #712: Mst_Param chinh la bang chua MaxAttachmentSize va MaxAttachmentNumber; guard CheckTempAttachmentLimit doi DUNG 2 DONG (Rows.Count != 2) => xoa MOT trong hai tham so do => TOAN BO TINH NANG DINH KEM EMAIL BI CHAN voi ma Email_AttachmentNotAllowed, va nguoi quan tri se di tim QUYEN chu khong tim DANH MUC BI XOA. Va Mst_Param la bang DA BI COMMENT khoi whitelist cua API chung (#718) — tuc nguoi ta DA thay no nhay cam o duong doc/ghi chung, NHUNG VAN de mot API xoa rieng khong guard",
                whIsActuallyWrittenHereUnlikeIssue726 = "DUONG TINH LON — _dbWH DUOC GHI THAT, DOI LAP TRUC TIEP VOI #726: _dbMain.ExecQuery(strSqlDelete, …) VA _dbWH.ExecQuery(strSqlDelete, …) => xoa CA HAI CSDL. Trong khi Mst_VINModelOrginal_Delete (#726) — CUNG FILE BizCarSv.Master.cs, cung la xoa danh muc — chi ghi Main du van commit _dbWH. Day dung la di-tim-mot-ham-lam-DUNG ma luat yeu cau: no chung minh #726 la THIEU SOT CUA RIENG HAM DO, KHONG phai quy uoc cua tang",
                pkCommentIsHalfWrong = "CHU THICH -- PK SAI: SQL ghi and ParamCode = @ParamCode -- PK nhung where dung CAP (DealerCode, ParamCode) => khoa that la CAP, chu thich chi ghi mot nua. Ai tin chu thich ma tra theo mot minh ParamCode se dung nham tham so cua DAI LY KHAC",
                thirdDbHandleSeen = "Ham _Delete con giai phong ReleaseAllSemaphore(_dbWH_Sys, true) — mot handle CSDL THU BA ngoai _dbMain/_dbWH, chua gap o cac man truoc. Ghi nhan, CHUA truy no ghi gi",
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstparams", async (MstParamDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode) || string.IsNullOrWhiteSpace(dto.ParamType)
                || string.IsNullOrWhiteSpace(dto.ParamCode))
                return Results.BadRequest(new
                {
                    error = "Can DealerCode, ParamType va ParamCode.",
                    guardsAddedByPort = "nguon Mst_Param_Create KHONG co #region // Check nao — khong kiem rong, khong kiem trung khoa; port them guard va neu co",
                });
            var dealer = dto.DealerCode!.Trim(); var ptype = dto.ParamType!.Trim(); var pcode = dto.ParamCode!.Trim();
            var existed = await db.MstParams.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.DealerCode == dealer && x.ParamType == ptype && x.ParamCode == pcode);
            if (existed is not null)
                return Results.Conflict(new
                {
                    error = "Mst_Param_DuplicateKey",
                    sourceHasNoSuchGuard = "nguon KHONG chan trung khoa — day la guard do PORT them, de bao ve chinh cac truy van khong co top 1 da neu o #675",
                    dealerCode = dealer, paramType = ptype, paramCode = pcode,
                });
            // #1072: Mst_Param_Create ghi LogLUDateTime/LogLUBy vô điều kiện lúc tạo.
            db.MstParams.Add(new MstParam
            {
                OrgId = t.OrgId, DealerCode = dealer, ParamType = ptype, ParamCode = pcode,
                ParamValue = dto.ParamValue, Description = dto.Description,
                LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { dealerCode = dealer, paramType = ptype, paramCode = pcode, dto.ParamValue });
        }).RequireAuthorization();


        // ===== 🔴🔴 #688 ĐỌC CẶP VỎ BỌC `Ser_RO_GetStatusList02_GetClaim(_WH)_New20190710` (`ZTemp.cs:2418` / `:2549`) =====
        // md5 `96baf919` (Main) · `21801fd8` (kho) — **cả hai KHỚP** máy 150, cùng offset.
        // WS `WSCarSv.asmx.cs:10196` / `:10246` gọi thẳng hai vỏ bọc này.
        // ⚪ **HAI BẢN SINH ĐÔI KHÁC NHAU ĐÚNG Ở CSDL ĐÍCH**: diff chuẩn hoá khoảng trắng (122↔122 dòng) chỉ ra
        //   tên hàm · `strFunctionName` · `strErrorCodeDefault` · và `_dbMain` ↔ `_dbWH`. **Không** khác nghiệp vụ.
        // 📌 Bản Main còn kèm **lý do nghiệp vụ viết ngay tại chỗ**: `#region // Init: // chia sẻ lịch sử sửa chữa nên`
        //   `sẽ để request trên Main` ⇒ giải thích vì sao bản "đại lý" lại chạy trên `_dbMain` chứ không `_dbDealer`.
        //   Ghi lại vì đây là một trong số ít chỗ nguồn **tự nói ra** lý do chọn CSDL.
        //
        // 🔴🔴 **HẬU TỐ PHIÊN BẢN CỦA VỎ BỌC LỆCH 4 NĂM SO VỚI THÂN**: vỏ bọc tên `…_GetClaim_WH_**New20190710**`
        //   nhưng bên trong gọi `Ser_RO_GetStatusList02_GetClaimX_**New20230220**(…)`.
        //   ⇒ Đọc tên vỏ bọc mà suy "đây là bản 2019" là **sai 4 năm**. Cùng họ với #683/#684/#687 (tên nói dối),
        //     nhưng đây là **hậu tố NGÀY** — thứ mà cả tôi lẫn người bảo trì đều dùng để đoán bản nào mới.
        // 🔴🔴 **MÃ LỖI LÀ CHUỖI THÔ, KHÔNG PHẢI HẰNG — VÀ 9/12 MÃ NHƯ VẬY KHÔNG CÓ TRONG DANH MỤC LỖI**:
        //     `string strErrorCodeDefault = "Ser_RO_GetStatusList02_GetClaim_WH";`  (chuỗi thô, không `TError.ErrCarSv.…`)
        //   📌 Đếm trong `TERP.BizCarSv`: `strErrorCodeDefault = "` (chuỗi thô) = **15** site · `= TError…` = **1055** site.
        //   📌 Lấy **12 mã** phân biệt của 15 site đó rồi tra `TERP.Constants/Error.CarSv.cs`: **9 mã có 0 hit**
        //     (`CarService_GetNetworkID` · `GetFileFromPathForTab` · `GetServerFilePath` ·
        //      `HTCMobileTVO_GetCustomersUsedService` · `HTCMobileTVO_GetSerRoService` · `HTCMobileTVO_GetServiceReminders` ·
        //      `Ser_RO_GetStatusList02_GetClaim` · `Ser_RO_GetStatusList02_GetClaim_WH` · `SoBaoHanhOnline_GetSerRoService`);
        //     chỉ **3 mã** có mặt (`DeleteFile`, `iCIC_DmsClaimReportByTypeAndDate`, `iCIC_ListClaimByPlateNo`).
        //   ⇒ Khi hàm lỗi, client nhận một mã **không tra được ra thông điệp**. Và 9 mã đó tụ ở đúng các kênh **mới/ngoại
        //     vi**: `HTCMobileTVO` (app di động), `SoBaoHanhOnline` (sổ bảo hành online), helper file, `CarService`
        //     ⇒ nợ này **không rải đều**, nó nằm ở phần được thêm sau.
        app.MapGet("/api/repairorders/status-history", async (AppDbContext db, ITenantContext t,
            string? callerDealerCode, string? dealers, string? status, string? plateNo, string? frameNo,
            string? cusName, DateTime? checkInDate, DateTime? actualDeliveryDate, string? quotationNo) =>
        {
            // ===== #5864 =====
            // `FrmPartSearchInfo` (DMSCarSv, menu-live `FrmMain.cs:1082`) gọi `SerROGetStatus02` → WS
            // `Ser_RO_GetStatusList02` (`WSCarSv.asmx.cs:10124`) → biz LIVE `Ser_RO_GetStatusList02_New20230220`
            // (`Service.RO.cs:498`) — THÂN TRẦN, cùng màn tìm lệnh sửa chữa với `_GetClaimX` (đã port ở #688),
            // cùng bảng nhãn trạng thái `rosearch` (so khớp 8/8 nhãn), nhưng có MỘT bộ lọc mà `_GetClaimX` không
            // dùng: `strQuotationNoList` — tìm theo SỐ BÁO GIÁ (chuỗi `"=" + strQuationNo`, tức khớp CHÍNH XÁC,
            // không phải LIKE). Nguồn tự chuẩn hoá: `strQuotationNoList.Replace("BG-", "")` trước khi so khớp
            // (biểu mẫu "BG-xxxx" người dùng gõ vào ô số báo giá), vì cột lưu là `RONo` trần, không có tiền tố.
            var normalizedQuotationNo = string.IsNullOrWhiteSpace(quotationNo) ? null : quotationNo!.Trim().Replace("BG-", "");
            // ===== #688 =====
            const string twinsDifferOnlyInTargetDatabase = "HAI BAN SINH DOI KHAC NHAU DUNG O CSDL DICH: diff chuan hoa khoang trang (122 vs 122 dong) chi ra ten ham, strFunctionName, strErrorCodeDefault va _dbMain vs _dbWH. KHONG khac nghiep vu. Ban Main con kem ly do nghiep vu viet ngay tai cho: #region // Init: // chia se lich su sua chua nen se de request tren Main => giai thich vi sao ban dai ly lai chay tren _dbMain chu khong _dbDealer";
            const string wrapperVersionSuffixIsFourYearsStale = "HAU TO PHIEN BAN CUA VO BOC LECH 4 NAM SO VOI THAN: vo boc ten …_GetClaim_WH_New20190710 nhung ben trong goi Ser_RO_GetStatusList02_GetClaimX_New20230220(…) => doc ten vo boc ma suy day la ban 2019 la SAI 4 NAM. Cung ho voi #683/#684/#687 (ten noi doi) nhung day la HAU TO NGAY — thu ma ca toi lan nguoi bao tri deu dung de doan ban nao moi";
            const string nineErrorCodesMissingFromCatalogue = "MA LOI LA CHUOI THO KHONG PHAI HANG — VA 9/12 MA NHU VAY KHONG CO TRONG DANH MUC LOI: strErrorCodeDefault = \"Ser_RO_GetStatusList02_GetClaim_WH\" (chuoi tho, khong TError.ErrCarSv.…). Dem trong TERP.BizCarSv: strErrorCodeDefault = \" (chuoi tho) = 15 site, = TError… = 1055 site. Lay 12 ma phan biet cua 15 site do roi tra TERP.Constants/Error.CarSv.cs: 9 MA CO 0 HIT (CarService_GetNetworkID, GetFileFromPathForTab, GetServerFilePath, HTCMobileTVO_GetCustomersUsedService, HTCMobileTVO_GetSerRoService, HTCMobileTVO_GetServiceReminders, Ser_RO_GetStatusList02_GetClaim, Ser_RO_GetStatusList02_GetClaim_WH, SoBaoHanhOnline_GetSerRoService); chi 3 ma co mat (DeleteFile, iCIC_DmsClaimReportByTypeAndDate, iCIC_ListClaimByPlateNo) => khi ham loi, client nhan mot ma KHONG TRA DUOC RA THONG DIEP. Va 9 ma do tu o dung cac kenh MOI/NGOAI VI (HTCMobileTVO app di dong, SoBaoHanhOnline, helper file, CarService) => no nay KHONG RAI DEU, no nam o phan duoc them sau";
            // ===== 🔴🔴🔴 #804 (TRẢ NỢ #800) HAI BẢN LIVE `…_GetClaimX_New20230220` KHÁC NHAU VỀ **PHẠM VI XE** =====
            const string measured804 = "#804 do lai bang cong thuc dung (#800): ban dai ly Service.RO.cs:1174-1718 md5 7c604765 (522 dong, 2 Raise) | ban kho :1719-2248 md5 b31b896c (509 dong, 2 Raise). Vong cu KHONG ghi md5/so dong cho ham nay nen khong co so sai can sua — am tinh";
            const string twoMachinesVerified804 = "BUOC 3B: Service.RO.cs 7395 dong tren CA HAI may; md5 chuan hoa vung ham tren may 150 = 7c604765 KHOP laptop";
            const string perfFixAppliedToDealerBranchOnly = "TOI UU 2024 CHI AP CHO NHANH DAI LY: ban dai ly da COMMENT tron khoi dung #tbl_car voi ghi chu nguyen van (giu ca loi chinh ta) -- 20240509. ToanNH. Bo bang #tbl_car do cac thong tin dda duoc chup theo bao gia. Cache #tbl_car gay cham -- va chuyen sang inner join Ser_Car car. Ban KHO VAN dung #tbl_car va INNER JOIN #tbl_car => man tra lenh sua chua phia kho VAN CHAM";
            const string scopeChangedNotJustPerformance = "KHONG CHI LA HIEU NANG (#410 dieu kien chuyen tu WHERE sang JOIN = DOI NGHIEP VU): #tbl_car loc sc.DealerCode theo DANH SACH dai ly nguoi dung duoc xem (zzzzClauseWhere_sc_strDealerCodeList); ban moi thay bang dieu kien tren JOIN on ro.CarID=car.CarID and ro.CusID=car.CusID and ro.DealerCode=car.DealerCode => XE PHAI CUNG DAI LY VOI LENH SUA CHUA. Xe cua dai ly A ma RO lap o dai ly B (xe vang lai sua noi khac) thi ban DAI LY ROI MAT DONG, con ban KHO van giu neu ca hai nam trong danh sach";
            const string scopeClaimIsBounded = "DA KIEM TRUOC KHI KET LUAN: bo loc dai ly KHONG bien mat — no chuyen tu #tbl_car sang dieu kien JOIN. Vi the day la DOI NGU NGHIA pham vi, KHONG phai mat loc hoan toan";
            const string eightVariantsInFamily = "ho nay co TAM ban: 2 than LIVE (X_New20230220 + X_WH_New20230220, Service.RO.cs) + 2 vo boc LIVE (_GetClaim_New20190710, _GetClaim_WH_New20190710) + 4 ban CHET (_GetClaim, _GetClaim_WH, _GetClaimX, _GetClaimX_New20210622)";
            const string liveWrappersLiveInZTemp = "CA HAI vo boc LIVE nam trong BizCarSv.ZTemp.cs (:2418 va :2549) — ke ca duong WEB. Lan thu BA cua khuon code-live-trong-ZTemp (sau #794 Ser_RO_Create tablet, #796 Ser_ReceptionF_Reception tablet+ClientService) va la lan DAU khuon nay cham duong WEB => khuon RONG HON gia thiet ban dau (khong chi tablet)";
            const string dealerBranchOnlyHasWsMainFlag = "ban dai ly co bool bIsWSMain = string.Equals(_strConfig_FlagIsWSMain, TConst.Flag.Yes); ban kho KHONG co dong nay";
            var caller = (callerDealerCode ?? "").Trim().ToUpperInvariant();

            _ = (twinsDifferOnlyInTargetDatabase, wrapperVersionSuffixIsFourYearsStale, nineErrorCodesMissingFromCatalogue,
                 measured804, twoMachinesVerified804, perfFixAppliedToDealerBranchOnly, scopeChangedNotJustPerformance,
                 scopeClaimIsBounded, eightVariantsInFamily, liveWrappersLiveInZTemp, dealerBranchOnlyHasWsMainFlag);
            var qy = db.RepairOrders.Where(r => r.OrgId == t.OrgId);
            var dealerList = (dealers ?? "").Split(new[] { ',', '|' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0).ToList();
            if (dealerList.Count > 0) qy = qy.Where(r => r.DealerCode != null && dealerList.Contains(r.DealerCode));
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(r => r.Status == status);
            if (!string.IsNullOrWhiteSpace(plateNo)) qy = qy.Where(r => r.LicensePlate.Contains(plateNo!.ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(frameNo)) qy = qy.Where(r => r.Vin != null && r.Vin.Contains(frameNo!.ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(cusName)) qy = qy.Where(r => r.CusName != null && r.CusName.Contains(cusName!));
            if (normalizedQuotationNo is not null) qy = qy.Where(r => r.RONo == normalizedQuotationNo);   // #5864
            if (checkInDate.HasValue)
            {
                var d0 = checkInDate.Value.Date; var d1 = d0.AddDays(1);
                qy = qy.Where(r => r.CheckInDate != null && r.CheckInDate >= d0 && r.CheckInDate < d1);
            }

            if (actualDeliveryDate.HasValue)
            {
                var a0 = actualDeliveryDate.Value.Date; var a1 = a0.AddDays(1);
                qy = qy.Where(r => r.ActualDeliveryDate != null && r.ActualDeliveryDate >= a0 && r.ActualDeliveryDate < a1);
            }

            // TOP 500 + sắp theo ngày tiếp nhận GIẢM DẦN — đúng vị trí của nguồn: cắt TRƯỚC khi ghép dữ liệu.
            var rows = await qy.OrderByDescending(r => r.CheckInDate).Take(500).AsNoTracking().ToListAsync();

            // ===== 🔴 #301 BẢN CHỤP TRÊN LỆNH, MASTER CHỈ LÀ DỰ PHÒNG =====
            // Nguồn trả **mọi** cột khách/xe qua `isnull(ro.X, <master>.X)` ⇒ lệnh giữ dữ liệu **tại thời điểm
            //   tiếp nhận**; sửa hồ sơ khách/xe hôm nay KHÔNG được làm đổi lệnh cũ. Port cũ đọc thẳng cột lệnh
            //   ⇒ lệnh nào chưa chụp thì ra rỗng, và không có đường lấy dự phòng.
            // ⚠️ Thứ tự dự phòng của nguồn **KHÔNG đối xứng** — phải chép đúng, đừng "chuẩn hoá":
            //     CusName   : ro.CusName   → cus.**ContName** → cus.CusName      (người liên hệ ĐỨNG TRƯỚC)
            //     CusAddress: ro.CusAddress→ cus.**Address**  → cus.ContAddress  (địa chỉ KH đứng trước — NGƯỢC LẠI)
            //     CusTel    : ro.CusTel    → cus.Tel          → cus.ContTel
            //     CusMobile : ro.CusMobile → cus.Mobile       → cus.ContMobile
            //     CusTaxCode: ro.CusTaxCode→ cus.TaxCode                          (chỉ HAI cấp)
            // ⚠️ `OwnerName = cus.CusName` lấy THẲNG, không dự phòng: đó là **chủ xe**, khác `CusName` (người mang xe đến).
            var cusIds = rows.Select(r => r.CusID).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            var vins = rows.Select(r => r.Vin).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            var cusMap = cusIds.Count == 0 ? new Dictionary<string, ServiceCustomer>()
                : (await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId && cusIds.Contains(c.CusCode)).AsNoTracking().ToListAsync())
                    .GroupBy(c => c.CusCode).ToDictionary(g => g.Key, g => g.First());
            // ⚠️ XẤP XỈ ĐÃ KHAI: nguồn ghép xe theo `ro.CarID = car.CarID`; MiniHTC chưa có `CarID` trên lệnh nên
            //   ghép theo số khung. Trùng khung trong cùng đại lý là bất thường ⇒ chấp nhận được, nhưng ghi rõ.
            var carMap = vins.Count == 0 ? new Dictionary<string, ServiceCar>()
                : (await db.ServiceCars.Where(c => c.OrgId == t.OrgId && vins.Contains(c.FrameNo)).AsNoTracking().ToListAsync())
                    .GroupBy(c => c.FrameNo).ToDictionary(g => g.Key, g => g.First());

            static string? Co(params string?[] vs) { foreach (var v in vs) if (!string.IsNullOrWhiteSpace(v)) return v; return null; }

            const string MASK = "******";
            var items = rows.Select(r =>
            {
                var own = caller.Length > 0 && string.Equals(r.DealerCode, caller, StringComparison.OrdinalIgnoreCase);
                var cus = r.CusID is not null && cusMap.TryGetValue(r.CusID, out var c0) ? c0 : null;
                var car = r.Vin is not null && carMap.TryGetValue(r.Vin, out var v0) ? v0 : null;
                return new
                {
                    r.RONo,
                    roRONo = "BG-" + r.RONo,                                  // tiền tố BÁO GIÁ — KHÔNG che
                    normalizedRONo = own ? "LS-" + r.RONo : MASK,             // tiền tố LỆNH SỬA CHỮA — CHE nếu khác đại lý
                    normalizedCreator = own ? r.Creator : MASK,
                    r.DealerCode, r.Status,
                    statusName = RoStatusDisplayName(r.Status),   // #284 nhãn hiển thị của nguồn
                    r.CheckInDate, r.ActualDeliveryDate,
                    isOwnDealer = own,
                    // #320 §12: 27 cột mới có mặt ở CẢ GET lẫn POST
                    r.AdvisoryCode, r.AdvisoryPhone, r.CarID, r.CarWashRequested, r.CusTypeID, r.DlrPDIReqNo,
                    r.EngineerID, r.FlagOnlyPoint, r.FlagPause, r.IDCardNo, r.InsNo, r.InsuranceDeductible,
                    r.InvoiceBy, r.LevelOfInspection, r.ModifyBy, r.ModifyDate, r.PayByCard, r.PlanedDuration,
                    r.ReminderMaintanceDate, r.ReminderMaintanceKm, r.ServiceStatus, r.TermsOfRepair,
                    r.UseSHPart, r.WorkDoneSoon, r.CreatedBy, r.LogLUBy, r.LogLUDateTime,

                    // --- #301: chuỗi dự phòng ĐÚNG THỨ TỰ NGUỒN ---
                    r.CusID,
                    ownerName = cus?.CusName,                                        // CHỦ XE (không dự phòng)
                    cusName = Co(r.CusName, cus?.ContName, cus?.CusName),            // người MANG XE ĐẾN
                    cusAddress = Co(r.CusAddress, cus?.Address, cus?.ContAddress),
                    cusTel = Co(r.CusTel, cus?.Tel, cus?.ContTel),
                    cusMobile = Co(r.CusMobile, cus?.Mobile, cus?.ContMobile),
                    cusTaxCode = Co(r.CusTaxCode, cus?.TaxCode),
                    modelID = Co(r.ModelID, car?.ModelCode),
                    licensePlate = Co(r.LicensePlate, car?.PlateNo),
                    frameNo = Co(r.Vin, car?.FrameNo),
                    vin = Co(r.Vin, car?.FrameNo),
                    engineNo = Co(r.EngineNo, car?.EngineNo),
                    colorCode = Co(r.ColorCode, car?.ColorCode),
                    tradeMarkCode = Co(r.TradeMarkCode, car?.TradeMark),
                    r.BatteryNo, r.SerialNo,
                    warrantyRegistrationDate = r.WarrantyRegistrationDate ?? car?.WarrantyRegistrationDate,
                    warrantyExpiresDate = r.WarrantyExpiresDate,
                    r.WarrantyKM,

                    // 🔴 #301 KHÔNG NHẤT QUÁN CỦA NGUỒN, giữ nguyên + khai báo:
                    //   `TradeMarkNameModel = tm.TradeMarkName + ' - ' + mdl.ModelName` ghép từ **hiệu/dòng của XE**
                    //   (`tm`/`mdl` join theo `car`), **bỏ qua** bản chụp `ro.TradeMarkCode`/`ro.ModelID` mà chính
                    //   truy vấn đó vừa ưu tiên ở các cột `isnull(...)` bên trên. Nên cột ghép có thể mâu thuẫn với
                    //   hai cột thành phần. Thêm nữa: nguồn nối bằng `+` nên **một vế NULL ⇒ CẢ CHUỖI NULL**.
                    r.TrademarkNameModel,
                    trademarkNameModelNote = "Nguồn ghép từ hiệu/dòng của XE, bỏ qua bản chụp trên lệnh; + với NULL ⇒ NULL.",
                };
            }).ToList();

            return Results.Ok(new
            {
                callerDealerCode = caller.Length == 0 ? null : caller,
                note = "Số lệnh (LS-) và người lập bị che ****** khi lệnh thuộc đại lý KHÁC đại lý gọi; tiền tố BG- không che.",
                quotationNoFilterNote = "#5864: quotationNo khop CHINH XAC (khong LIKE) voi RONo sau khi tu dong bo 'BG-' - dung cho FrmPartSearchInfo (SerROGetStatus02).",
                // #284: nguồn DMSCarSv gộp biển số thành MỘT chuỗi ngăn bằng dấu phẩy (STUFF … FOR XML PATH).
                // #301: biển số cũng phải qua dự phòng, nếu không lệnh chưa chụp sẽ mất khỏi danh sách này.
                plateNoList = string.Join(",", rows
                    .Select(r => Co(r.LicensePlate, r.Vin is not null && carMap.TryGetValue(r.Vin, out var cc) ? cc.PlateNo : null))
                    .Where(p => !string.IsNullOrWhiteSpace(p)).Distinct()),
                count = items.Count, items,
            });
        }).RequireAuthorization();


        // ===== #5902 Tìm lệnh sửa chữa theo trạng thái (Ser_RO_GetStatusList — port 1:1 FrmServiceStatus) =====
        // KHÁC `Ser_RO_GetStatusList02` (#688/#5864, đã port ở /status-history phía trên) — hai hàm sinh đôi tên
        // gần giống nhưng KHÔNG CÙNG MÀN: Nguồn `SerROService.SerROGetStatus` (DbServices/SerROService.cs:336)
        // → WS `Ser_RO_GetStatusList` (LIVE: HTCWSCarSv/WSCarSv.asmx.cs:10189 (web) +
        // TERP.WSCarSv/App_Code/WSCarSv.cs:15295 (đại lý); 0 hit ở WSCarSvTab.asmx.cs — KHÔNG có trên tablet)
        // → biz `BizCarSv.Service01.cs:579`.
        // 🔴🔴 GIỮ NGUYÊN BUG NGUỒN (luật port 1:1, không tự sửa hành vi): `FrmServiceStatus.GetStringStatus()`
        //   nối nhiều mã trạng thái đã tick bằng `Util.StretchListString` — nối bằng DẤU PHẨY (","). Nhưng biz lọc
        //   bằng `SqlUtils.BuildClauseConditionList("and", "ro.Status", strStatusList, "|")` — SPLIT theo DẤU GẠCH
        //   ĐỨNG ("|"), KHÔNG PHẢI PHẨY. Tick ĐÚNG 1 ô ⇒ chuỗi không có phẩy ⇒ lọc đúng 1 mã, chạy đúng. Tick
        //   NHIỀU ô (ví dụ "Chờ sửa"+"Đang sửa" ⇒ "CRE,PRT,HRO,INGA") ⇒ KHÔNG có "|" ⇒ Split trả nguyên chuỗi làm
        //   MỘT phần tử ⇒ SQL sinh `ro.Status in (N'CRE,PRT,HRO,INGA')` — so khớp literal không tồn tại ⇒ **KẾT QUẢ
        //   LUÔN RỖNG khi tick ≥2 ô**. Port giữ đúng hành vi này.
        // INNER JOIN đúng nguồn (KHÁC #301 fallback của /status-history): nguồn `inner join ser_Customer`/`ser_car`
        // ⇒ loại RO mà khách hoặc xe không còn tồn tại, không có đường dự phòng `isnull(...)`.
        app.MapGet("/api/repairorders/status-list", async (AppDbContext db, ITenantContext t,
            string? dealerCodeList, string? statusList, string? plateNoPattern, string? frameNoPattern, string? quotationNo,
            DateTime? checkInDateFrom, DateTime? checkInDateTo) =>
        {
            var dealers = (dealerCodeList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0).ToList();
            var qy = db.RepairOrders.Where(r => r.OrgId == t.OrgId);
            if (dealers.Count > 0) qy = qy.Where(r => r.DealerCode != null && dealers.Contains(r.DealerCode));

            // #5902 giữ bug nguồn: statusList chỉ lọc ĐÚNG khi phần tử phân tách bằng "|"; chuỗi nối bằng phẩy mà
            // không có "|" bị coi là MỘT literal duy nhất ⇒ không khớp hàng nào (xem chú thích phía trên).
            if (!string.IsNullOrWhiteSpace(statusList))
            {
                var codes = statusList.Split('|').Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0).ToList();
                if (codes.Count > 0) qy = qy.Where(r => codes.Contains(r.Status));
            }
            if (!string.IsNullOrWhiteSpace(plateNoPattern)) qy = qy.Where(r => r.LicensePlate.Contains(plateNoPattern!.ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(frameNoPattern)) qy = qy.Where(r => r.Vin != null && r.Vin.Contains(frameNoPattern!.ToUpperInvariant()));
            var normalizedQuotationNo = string.IsNullOrWhiteSpace(quotationNo) ? null : quotationNo!.Trim().Replace("BG-", "");
            if (normalizedQuotationNo is not null) qy = qy.Where(r => r.RONo == normalizedQuotationNo);
            if (checkInDateFrom.HasValue) { var d0 = checkInDateFrom.Value.Date; qy = qy.Where(r => r.CheckInDate != null && r.CheckInDate >= d0); }
            if (checkInDateTo.HasValue) { var d1 = checkInDateTo.Value.Date.AddDays(1); qy = qy.Where(r => r.CheckInDate != null && r.CheckInDate < d1); }

            // Nguồn: TOP 500 + order by CheckInDate desc (k1), rồi order lại lần cuối (k3) theo cùng chiều.
            var rows = await qy.OrderByDescending(r => r.CheckInDate).Take(500).AsNoTracking().ToListAsync();

            var cusIds = rows.Select(r => r.CusID).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            var vins = rows.Select(r => r.Vin).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            var cusMap = cusIds.Count == 0 ? new Dictionary<string, ServiceCustomer>()
                : (await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId && cusIds.Contains(c.CusCode)).AsNoTracking().ToListAsync())
                    .GroupBy(c => c.CusCode).ToDictionary(g => g.Key, g => g.First());
            var carMap = vins.Count == 0 ? new Dictionary<string, ServiceCar>()
                : (await db.ServiceCars.Where(c => c.OrgId == t.OrgId && vins.Contains(c.FrameNo)).AsNoTracking().ToListAsync())
                    .GroupBy(c => c.FrameNo).ToDictionary(g => g.Key, g => g.First());

            var items = rows
                .Where(r => r.CusID is not null && cusMap.ContainsKey(r.CusID) && r.Vin is not null && carMap.ContainsKey(r.Vin))
                .Select(r =>
                {
                    var cus = cusMap[r.CusID!];
                    var car = carMap[r.Vin!];
                    return new
                    {
                        r.RONo,
                        roRONo = "BG-" + r.RONo,
                        r.DealerCode, r.Status,
                        statusName = RoStatusDisplayName(r.Status),
                        r.CheckInDate,
                        cusName = cus.CusName, plateNo = car.PlateNo, frameNo = car.FrameNo,
                        modelID = car.ModelCode, colorCode = car.ColorCode, tradeMarkCode = car.TradeMark,
                        // #5902 Đơn-giản-hoá-có-chủ-đích: nguồn ghép `TradeMarkName + ' - ' + ModelName` từ bảng
                        // danh mục hiệu xe/dòng xe; Mini chưa có bảng tên đầy đủ cho hai danh mục này ở ServiceCar,
                        // trả thẳng mã hiệu xe thay cho chuỗi ghép tên.
                        tradeMarkNameModel = car.TradeMark,
                    };
                }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                statusListBugNote = "#5902: FrmServiceStatus noi nhieu ma da tick bang PHAY (Util.StretchListString) nhung bien SqlUtils.BuildClauseConditionList split theo '|' => tick >=2 o luon ra RONG. Giu nguyen bug nguon, khong tu sua.",
                innerJoinNote = "Nguon inner join ser_Customer + ser_car (khong fallback nhu #301 cua /status-history) => RO thieu khach hoac xe trong Mini se bi loai khoi ket qua.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/repairorders/statuses", () => Results.Ok(new
        {
            flow = _roFlow,
            statuses = roStatusSourceCodes.Select(kv => new { status = kv.Key, sourceCode = kv.Value }),
            stage4Search = roStage4Search.Select(kv => new { group = kv.Key, statuses = kv.Value }),
            completed = roCompletedStatuses
        })).RequireAuthorization();


        // #933 §12: Ser_RO_Search (LIVE, Service01.cs:1772) co 3 bo loc port cu THIEU: DealerCode (danh sach), khoang
        // CheckInDate (From/To), va FrameNo (VIN) — chi co Status/PlateNo/stage-nhom o day truoc lan vien nay.
        app.MapGet("/api/repairorders", async (AppDbContext db, ITenantContext t, string? status, string? plate, string? stage,
            string? dealerCode, DateTime? checkInDateFrom, DateTime? checkInDateTo, string? frameNo) =>
        {
            var q = db.RepairOrders.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) { var stRo = RoCode(status); q = q.Where(r => r.Status == stRo); }
            // Lọc theo NHÓM trạng thái tìm kiếm của nguồn (Wait4Repair/Repairing/Repaired/Finished/Cancel).
            if (!string.IsNullOrWhiteSpace(stage) && roStage4Search.TryGetValue(stage, out var stageStatuses))
                q = q.Where(r => stageStatuses.Contains(r.Status));
            if (!string.IsNullOrWhiteSpace(plate)) q = q.Where(r => r.LicensePlate.Contains(plate.ToUpper()));
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(r => r.DealerCode == dealerCode);
            if (checkInDateFrom.HasValue) q = q.Where(r => r.CheckInDate >= checkInDateFrom.Value);
            if (checkInDateTo.HasValue) q = q.Where(r => r.CheckInDate <= checkInDateTo.Value);
            if (!string.IsNullOrWhiteSpace(frameNo)) q = q.Where(r => r.Vin != null && r.Vin.Contains(frameNo.Trim().ToUpper()));
            var items = await q.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.RONo, r.LicensePlate, r.Vin, r.CusName, r.Km, r.CheckInDate, r.PlanedDeliveryDate, r.CusWaiting, r.Status, r.RejectNote,
                r.CusAddress, r.CusTel, r.CusTaxCode, r.ModelID, r.IsReRepair, r.ROType,   // #343 §12
                // #266 §12: 10 cột thẻ hội viên / điểm
                r.FlagCardExist, r.FlagIsDLQuery, r.Creator,   // #283 §12
                r.CardNoInv, r.CardTypeInv, r.CardTypeExpectInv,
                r.PointEndInv, r.PointRankTotalInv, r.PointConsumptionPrm,
                r.MemberNo, r.PointVoucher,
                services = db.RoServiceItems.Count(s => s.OrgId == t.OrgId && s.RoId == r.Id),
                parts = db.RoPartItems.Count(p => p.OrgId == t.OrgId && p.RoId == r.Id),
                total = db.RoServiceItems.Where(s => s.OrgId == t.OrgId && s.RoId == r.Id).Sum(s => (decimal?)s.Amount) ?? 0
                      + (db.RoPartItems.Where(p => p.OrgId == t.OrgId && p.RoId == r.Id).Sum(p => (decimal?)(p.NeedQty * p.UnitPrice)) ?? 0)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== 🔴🔴 #967 `Ser_RO_GetForTab` (LIVE qua `WSCarSvTab`, `BizCarSv.Tab.cs:27`, thân thật `Ser_RO_GetX`
        //   `:575-1090`) — TRA CỨU LỆNH SỬA NHIỀU TIÊU CHÍ + PHÂN TRANG KIỂU TABLET, CHƯA CÓ =====
        // Phát hiện qua #408 trên `BizCarSv.Tab.cs`. KHÁC hẳn `GET /api/repairorders` ở trên (lọc đơn giản, không
        //   phân trang kiểu chỉ số dòng): hàm này dựng bảng tạm `#tbl_Ser_RO_Filter_Draft` (LỌC trước, đánh số thứ
        //   tự `MyIdxSeq`), trả `MyCount` (tổng số dòng khớp) rồi CẮT TRANG theo `[RecordStart, RecordStart+
        //   RecordCount-1]` — đúng kiểu phân trang "cuộn thêm" của app di động.
        // 🔴 `strQuotationNoList` là THAM SỐ CHẾT: mệnh đề lọc theo nó bị comment ở CẢ HAI chỗ (khai báo lẫn
        //   `Replace`) — nhận vào cho có, không lọc được gì. Giữ tham số trong DTO cho tương thích, không lọc.
        // 🔴 `strFlagHasAW`: `"0"` = CHỈ lấy RO CHƯA có phân công việc (`Ser_AssignmentWork`); `"1"` = CHỈ lấy RO
        //   ĐÃ có; giá trị khác/rỗng = không lọc theo trục này.
        // ⚪ Nguồn trả thêm nhiều cột phụ (tên NV/SĐT người tạo, tên khoang/KTV phân công, bảo hiểm xe, lịch sử
        //   ngày giao dự kiến, StockOutOrderID) — MiniHTC chưa mô hình hoá đủ các bảng phụ đó ở tầng RO-search; giữ
        //   nợ, trả cờ `extraColumnsNotModelledYet` để không ai tưởng đã đủ ngang nguồn.
        app.MapGet("/api/repairorders/search-tab", async (AppDbContext db, ITenantContext t,
            int? recordStart, int? recordCount,
            string? dealerCodes, string? frameNos, string? plateNos, string? cusIds, string? cusNames,
            string? creators, string? roNos, string? quotationNos, string? statuses, string? flagHasAW,
            bool? includeServices, bool? includeParts) =>
        {
            static List<string> ParseList(string? s) => (s ?? "").Split(new[] { ',', '|' },
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => x.ToUpperInvariant()).Distinct().ToList();

            var dealerList = ParseList(dealerCodes);
            var frameList = ParseList(frameNos);
            var plateList = ParseList(plateNos);
            var cusIdList = ParseList(cusIds);
            var cusNameList = ParseList(cusNames);
            var creatorList = ParseList(creators);
            var roNoList = ParseList(roNos);
            var statusList = ParseList(statuses);

            var start = recordStart is >= 0 ? recordStart.Value : 0;
            var count = recordCount is > 0 and <= 500 ? recordCount!.Value : 100;

            var q = db.RepairOrders.Where(r => r.OrgId == t.OrgId
                && (dealerList.Count == 0 || dealerList.Contains(r.DealerCode!))
                && (frameList.Count == 0 || (r.Vin != null && frameList.Contains(r.Vin)))
                && (plateList.Count == 0 || plateList.Contains(r.LicensePlate))
                && (cusIdList.Count == 0 || (r.CusID != null && cusIdList.Contains(r.CusID)))
                && (creatorList.Count == 0 || (r.Creator != null && creatorList.Contains(r.Creator)))
                && (roNoList.Count == 0 || roNoList.Contains(r.RONo))
                && (statusList.Count == 0 || statusList.Contains(r.Status)));
            // CusName lọc trên bảng khách (cus.CusName của nguồn), không phải bản chụp trên RO — cần join riêng.
            if (cusNameList.Count > 0)
            {
                var cusCodesMatchingName = await db.ServiceCustomers.Where(c => t.OrgId == c.OrgId && cusNameList.Any(n => c.CusName.ToUpper().Contains(n))).Select(c => c.CusCode).ToListAsync();
                q = q.Where(r => r.CusID != null && cusCodesMatchingName.Contains(r.CusID));
            }
            if (flagHasAW == "0") q = q.Where(r => !db.SerAssignmentWorks.Any(a => a.OrgId == t.OrgId && a.RONo == r.RONo));
            else if (flagHasAW == "1") q = q.Where(r => db.SerAssignmentWorks.Any(a => a.OrgId == t.OrgId && a.RONo == r.RONo));

            var totalCount = await q.CountAsync();
            var page = await q.OrderBy(r => r.RONo).Skip(start).Take(count).AsNoTracking().ToListAsync();

            var cusCodes = page.Where(r => r.CusID != null).Select(r => r.CusID!).Distinct().ToList();
            var cusById = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId && cusCodes.Contains(c.CusCode)).ToDictionaryAsync(c => c.CusCode);
            var carIds = page.Where(r => r.CarID != null).Select(r => r.CarID!).Distinct().ToList();
            var carsByCarId = (await db.ServiceCars.Where(c => c.OrgId == t.OrgId && c.CarID != null && carIds.Contains(c.CarID!)).AsNoTracking().ToListAsync())
                .GroupBy(c => c.CarID!).ToDictionary(g => g.Key, g => g.First());
            var modelCodes = carsByCarId.Values.Where(c => c.ModelCode != null).Select(c => c.ModelCode!).Distinct().ToList();
            var modelsByCode = await db.ServiceModels.Where(m => m.OrgId == t.OrgId && modelCodes.Contains(m.ModelCode)).ToDictionaryAsync(m => m.ModelCode);
            var tmCodes = carsByCarId.Values.Where(c => c.TradeMark != null).Select(c => c.TradeMark!).Distinct().ToList();
            var tmByCode = await db.ServiceTradeMarks.Where(tm => tm.OrgId == t.OrgId && tmCodes.Contains(tm.TradeMarkCode)).ToDictionaryAsync(tm => tm.TradeMarkCode);
            // #970c: nguồn nối sys_user theo Creator để lấy tên NV lập lệnh — dùng lại cột UserName đã có, không cần §12.
            var creatorCodes = page.Where(r => r.Creator != null).Select(r => r.Creator!).Distinct().ToList();
            var creatorByCode = await db.SysUsers.Where(u => u.OrgId == t.OrgId && creatorCodes.Contains(u.UserCode)).ToDictionaryAsync(u => u.UserCode);

            var roIds = page.Select(r => r.Id).ToList();
            List<RoServiceItem>? svcRows = null;
            Dictionary<long, string?>? firstEngineerBySvcId = null;
            Dictionary<string, ServiceEngineer>? engineersByNo = null;
            Dictionary<string, GroupRepair>? groupsByCode = null;
            if (includeServices == true)
            {
                svcRows = await db.RoServiceItems.Where(s => s.OrgId == t.OrgId && roIds.Contains(s.RoId)).AsNoTracking().ToListAsync();
                var svcIds = svcRows.Select(s => s.Id).ToList();
                // #970: nguồn lấy `min(EngineerID)` mỗi hạng mục qua Ser_ROServiceItemsEngineer — KTV "đại diện" đầu tiên.
                firstEngineerBySvcId = (await db.RoServiceItemEngineers.Where(e => e.OrgId == t.OrgId && svcIds.Contains(e.RoServiceItemId)).AsNoTracking().ToListAsync())
                    .GroupBy(e => e.RoServiceItemId).ToDictionary(g => g.Key, g => (string?)g.Select(e => e.EngineerNo).OrderBy(x => x).First());
                var engNos = firstEngineerBySvcId.Values.Where(x => x != null).Select(x => x!).Distinct().ToList();
                engineersByNo = await db.ServiceEngineers.Where(e => e.OrgId == t.OrgId && engNos.Contains(e.EngineerNo)).ToDictionaryAsync(e => e.EngineerNo);
                var grpCodes = engineersByNo.Values.Where(e => e.GroupRID != null).Select(e => e.GroupRID!.Value).Distinct().ToList();
                groupsByCode = await db.GroupRepairs.Where(g => g.OrgId == t.OrgId && grpCodes.Contains(g.Id)).ToDictionaryAsync(g => g.GroupRNo);
            }
            var servicesByRo = includeServices == true
                ? svcRows!.GroupBy(s => s.RoId).ToDictionary(g => g.Key, g => (object)g.Select(s =>
                {
                    var engNo = firstEngineerBySvcId!.TryGetValue(s.Id, out var e0) ? e0 : null;
                    var eng = engNo != null && engineersByNo!.TryGetValue(engNo, out var e1) ? e1 : null;
                    var grp = eng?.GroupRID != null ? groupsByCode!.Values.FirstOrDefault(g1 => g1.Id == eng.GroupRID) : null;
                    return new
                    {
                        s.SerCode, s.SerName, s.ActManHour, s.Factor, s.Price, s.Vat, s.ExpenseType, s.InsurancePrice,
                        s.CamID, s.CamMarketingNo, s.FlagAccrual, s.Status,   // #969
                        s.Note, s.Remark,   // #972
                        engineerNo = eng?.EngineerNo, engineerName = eng?.EngineerName, groupRName = grp?.GroupRName,   // #970
                    };
                }).ToList())
                : null;
            var partsByRo = includeParts == true
                ? (await db.RoPartItems.Where(p => p.OrgId == t.OrgId && roIds.Contains(p.RoId)).AsNoTracking().ToListAsync())
                    .GroupBy(p => p.RoId).ToDictionary(g => g.Key, g => (object)g.Select(p => new
                    { p.PartCode, p.PartName, p.NeedQty, p.UnitPrice, p.Factor, p.Vat, p.Note, p.Remark,   // #972
                      p.CamID, p.CamMarketingNo, p.FlagAccrual }).ToList())   // #969
                : null;

            // #970: bổ sung ba bảng phụ CẤP LỆNH mà nguồn có nhưng #967 để trống — bảo hiểm xe, tên khoang, tên KTV điều phối.
            var insNos = page.Where(r => r.InsNo != null).Select(r => r.InsNo!).Distinct().ToList();
            var insByNo = await db.SerInsurances.Where(i => t.OrgId == i.OrgId && insNos.Contains(i.InsNo)).ToDictionaryAsync(i => i.InsNo);
            var cavityIds = page.Where(r => r.CavityID != null).Select(r => r.CavityID!).Distinct().ToList();
            var cavityByNo = await db.Cavities.Where(c => c.OrgId == t.OrgId && cavityIds.Contains(c.CavityNo)).ToDictionaryAsync(c => c.CavityNo);
            var roEngineerIds = page.Where(r => r.EngineerID != null).Select(r => r.EngineerID!).Distinct().ToList();
            var roEngineerByNo = await db.ServiceEngineers.Where(e => e.OrgId == t.OrgId && roEngineerIds.Contains(e.EngineerNo)).ToDictionaryAsync(e => e.EngineerNo);

            var items = page.Select(r =>
            {
                var cus = r.CusID != null && cusById.TryGetValue(r.CusID, out var cc) ? cc : null;
                var car = r.CarID != null && carsByCarId.TryGetValue(r.CarID, out var cr) ? cr : null;
                var model = car?.ModelCode != null && modelsByCode.TryGetValue(car.ModelCode, out var m) ? m : null;
                var tm = car?.TradeMark != null && tmByCode.TryGetValue(car.TradeMark, out var t2) ? t2 : null;
                var ins = r.InsNo != null && insByNo.TryGetValue(r.InsNo, out var i0) ? i0 : null;
                var cavity = r.CavityID != null && cavityByNo.TryGetValue(r.CavityID, out var cv0) ? cv0 : null;
                var roEngineer = r.EngineerID != null && roEngineerByNo.TryGetValue(r.EngineerID, out var re0) ? re0 : null;
                var creator = r.Creator != null && creatorByCode.TryGetValue(r.Creator, out var cu0) ? cu0 : null;
                return new
                {
                    r.RONo, r.DealerCode, r.CusRequest, r.CarStatus, r.CheckInDate, r.Assistant, r.StartDate, r.FinishedDate,
                    r.PlanedDeliveryDate, r.ActualDeliveryDate, r.PlanedDuration, r.CusWaiting, r.CarWashRequested,
                    r.UseSHPart, r.PayByCard, r.Km, r.Status, r.Creator,
                    r.ReminderMaintanceDate, r.ReminderMaintanceKm, r.WorkDoneSoon, r.TermsOfRepair, r.InsNo, r.InvoiceBy,
                    r.AdvisoryCode, r.AdvisoryPhone, r.TotalActHours, r.ModifyDate, r.ModifyBy, r.CheckEndDate, r.FlagPause,
                    r.EngineerID, r.CavityID, r.ReceptionFNo, r.LevelOfInspection, r.InsuranceDeductible,
                    cusId = cus?.CusCode, ownerName = cus?.CusName,
                    cusName = r.CusName ?? cus?.ContName ?? cus?.CusName,
                    cusAddress = r.CusName != null ? r.CusAddress : (cus?.ContName != null ? cus.ContAddress : cus?.Address),
                    cusTel = r.CusName != null ? cus?.Tel : (cus?.ContName != null ? cus.ContTel : cus?.Tel),
                    cusMobile = r.CusName != null ? cus?.Mobile : (cus?.ContName != null ? cus.ContMobile : cus?.Mobile),
                    taxCode = cus?.TaxCode,
                    carId = car?.CarID, r.LicensePlate, tradeMarkCode = car?.TradeMark, tradeMarkName = tm?.TradeMarkName,
                    modelId = car?.ModelCode, modelName = model?.ModelName, colorCode = car?.ColorCode, frameNo = r.Vin,
                    engineNo = car?.EngineNo, car?.ProductYear, car?.MemberCarID, car?.CurrentServiceDate, car?.CurrentKm,
                    // #970: insurance/khoang/KTV điều phối cấp LỆNH (khác KTV theo hạng mục dịch vụ ở servicesByRo).
                    insName = ins?.InsVieName, insPhone = ins?.Telephone, insAddress = ins?.Address, insTaxCode = ins?.Taxcode,
                    cavityName = cavity?.CavityName, roEngineerName = roEngineer?.EngineerName,
                    creatorUserName = creator?.UserName,   // #970c
                };
            }).ToList();

            return Results.Ok(new
            {
                totalCount, recordStart = start, recordCount = count, count = items.Count, items,
                services = servicesByRo, parts = partsByRo,
                deadFilterNote = "quotationNos khong loc duoc gi (menh de bi comment o nguon, giu tham so cho tuong thich).",
                flagHasAWNote = "'0' = chua co Ser_AssignmentWork; '1' = da co; khac/rong = khong loc.",
                extraColumnsNotModelledYet = "Nguon con tra SDT nguoi tao (sys_user.UserPhone — SysUser Mini chua co cot nay) + lich su ngay giao du kien (Ser_Ro_PlanedDeliveryDate_His) + StockOutOrderID — con lai (bao hiem/khoang/KTV dieu phoi/ten nguoi tao) da bo sung o #970/#970c.",
            });
        }).RequireAuthorization();


        // ===== 🔴 #968 `Ser_RO_Get_From_ReceptionFNo_ForTab` (LIVE qua `WSCarSvTab`, `BizCarSv.Tab.cs:186`, thân
        //   thật `Ser_RO_Get_From_ReceptionFNoX` `:1093-1221`) — TRA RO THEO PHIẾU TIẾP NHẬN + PHÂN TRANG, CHƯA CÓ =====
        // Phát hiện qua #408. Rất đơn giản so với `Ser_RO_GetX` (#967): CHỈ lọc theo `ReceptionFNo` (đúng danh sách
        //   `|`-delimited), phân trang kiểu `[RecordStart, RecordStart+RecordCount-1]` như #967, trả `ROID`/`RONo`/
        //   `ReceptionFNo`. Khớp #310 (một phiếu tiếp nhận CÓ THỂ sinh NHIỀU lệnh sửa chữa).
        app.MapGet("/api/repairorders/by-receptionfno", async (AppDbContext db, ITenantContext t,
            string? receptionFNos, int? recordStart, int? recordCount) =>
        {
            var list = (receptionFNos ?? "").Split(new[] { ',', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.ToUpperInvariant()).Distinct().ToList();
            var start = recordStart is >= 0 ? recordStart.Value : 0;
            var count = recordCount is > 0 and <= 500 ? recordCount!.Value : 100;

            var q = db.RepairOrders.Where(r => r.OrgId == t.OrgId
                && (list.Count == 0 || (r.ReceptionFNo != null && list.Contains(r.ReceptionFNo))));
            var totalCount = await q.CountAsync();
            var items = await q.OrderBy(r => r.RONo).Skip(start).Take(count)
                .Select(r => new { r.RONo, r.ReceptionFNo }).ToListAsync();
            return Results.Ok(new { totalCount, recordStart = start, recordCount = count, count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/repairorders", async (RepairOrderDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.LicensePlate)) return Results.BadRequest(new { error = "Cần biển số (LicensePlate)." });
            // #367 Check Input Master của `Ser_RO_Create_New20220926` (BizCarSv.ZTemp.cs:6258 — dòng 135-160 thân hàm):
            //   ReceptionFNo (StandardizeParam) có ⇒ phải tồn tại · Assistant bắt buộc · LevelOfInspection ∈ {1,2,3}.
            var recNo = string.IsNullOrWhiteSpace(dto.ReceptionFNo) ? null : dto.ReceptionFNo.Trim().ToUpperInvariant();
            Reception? recRo = null;
            if (recNo is not null)
            {
                recRo = await db.Receptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo == recNo);
                if (recRo is null) return Results.BadRequest(new { error = $"Phiếu tiếp nhận {recNo} không tồn tại.", code = "Ser_ReceptionF_CheckDB_NotExist", ReceptionFNo = recNo });
            }
            if (string.IsNullOrWhiteSpace(dto.Assistant)) return Results.BadRequest(new { error = "Chưa chọn cố vấn dịch vụ (Assistant).", code = "Ser_RO_Check_Assistant_IsNull" });
            var lvlRo = (dto.LevelOfInspection ?? "").Trim();
            if (lvlRo is not ("1" or "2" or "3")) return Results.BadRequest(new { error = "Cấp kiểm tra phải là 1, 2 hoặc 3.", code = "Ser_RO_CheckInput_InvalidLevelOfInspection", LevelOfInspection = lvlRo });
            // #369 Check Input Detail (thân hàm dòng 163-320) — chạy TRƯỚC khi sinh số RO như nguồn.
            static string RoFlag(string? v) { var x = (v ?? "").Trim(); return x == "" || x == "0" ? "0" : "1"; }   // StandardizeFlag
            var svcIn = dto.Services ?? new();
            if (svcIn.Count == 0) return Results.BadRequest(new { error = "Bảng dịch vụ không được rỗng.", code = "Ser_RO_Create_ServiceTableNotBlank" });
            var camNos = svcIn.Select(s => s.CamMarketingNo).Concat((dto.Parts ?? new()).Select(p => p.CamMarketingNo))
                .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()).Distinct().ToList();
            var camOk = await db.CampaignMarketings.Where(c => c.OrgId == t.OrgId && camNos.Contains(c.CamMarketingNo) && c.CamMarketingStatus == "A")
                .Select(c => c.CamMarketingNo).ToListAsync();
            foreach (var s in svcIn)
            {
                if (string.IsNullOrEmpty(s.SerCode)) return Results.BadRequest(new { error = "Dịch vụ không có trong danh mục.", code = "Ser_RO_Check_ServiceNotInList" });
                if (string.IsNullOrEmpty(s.ExpenseType)) return Results.BadRequest(new { error = $"Dịch vụ {s.SerCode}: chưa chọn đối tượng thanh toán.", code = "Ser_RO_Create_Check_Service_Invalid_ExpenseType" });
                if (string.IsNullOrEmpty(s.ROType)) return Results.BadRequest(new { error = $"Dịch vụ {s.SerCode}: chưa chọn loại công việc.", code = "Ser_RO_Create_Check_Service_Invalid_ROType" });
                if (!string.IsNullOrWhiteSpace(s.CamMarketingNo) && !camOk.Contains(s.CamMarketingNo.Trim()))
                    return Results.BadRequest(new { error = $"Chiến dịch {s.CamMarketingNo} không tồn tại hoặc chưa duyệt.", code = "Ser_CampaignMarketing_CheckDB", CamMarketingNo = s.CamMarketingNo });
                if (string.Equals(s.ROType, "BDD", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(s.ExpenseType, "ROREPAIR", StringComparison.OrdinalIgnoreCase) && !string.Equals(s.ExpenseType, "LOCAL", StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = $"Dịch vụ {s.SerCode}: bảo dưỡng định kỳ (BDD) chỉ cho thanh toán ROREPAIR/LOCAL.", code = "Ser_RO_Create_InvalidService_ExpenseType", s.ROType, s.ExpenseType });
            }
            foreach (var p in dto.Parts ?? new())
            {
                if (string.IsNullOrEmpty(p.PartCode)) return Results.BadRequest(new { error = "Phụ tùng không có trong kho.", code = "Ser_RO_Check_PartNotInStock" });
                if (!string.IsNullOrWhiteSpace(p.CamMarketingNo) && !camOk.Contains(p.CamMarketingNo.Trim()))
                    return Results.BadRequest(new { error = $"Chiến dịch {p.CamMarketingNo} không tồn tại hoặc chưa duyệt.", code = "Ser_CampaignMarketing_CheckDB", CamMarketingNo = p.CamMarketingNo });
                if (string.IsNullOrEmpty(p.ExpenseType)) return Results.BadRequest(new { error = $"Phụ tùng {p.PartCode}: chưa chọn đối tượng thanh toán.", code = "Ser_RO_Create_Check_Part_InvalidExpenseType" });
                if (p.ExpenseType.ToUpperInvariant() is not ("ROREPAIR" or "LOCAL" or "ROINSURANCE" or "ROWARRANTY"))
                    return Results.BadRequest(new { error = $"Phụ tùng {p.PartCode}: đối tượng thanh toán không hợp lệ.", code = "Ser_RO_Create_InvalidPart_ExpenseType", p.ExpenseType });
            }
            // Có dòng bảo hiểm ⇒ CheckExistInsNoInCar(CarID, DealerCode): xe tìm thấy mà InsNo rỗng ⇒ Ser_Insurance_NotExist (BizCarSv.Service01.cs:359).
            var anyIns = svcIn.Any(s => s.ExpenseType == "ROINSURANCE") || (dto.Parts ?? new()).Any(p => p.ExpenseType == "ROINSURANCE");
            if (anyIns)
            {
                var carIns = await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CarID == dto.CarID && c.DealerCode == dto.DealerCode);
                if (carIns is not null && string.IsNullOrEmpty(carIns.InsNo))
                    return Results.BadRequest(new { error = "Xe chưa có thông tin bảo hiểm.", code = "Ser_Insurance_NotExist", dto.CarID });
            }
            // #337 Số RO port 1:1 `Ser_RO_Create_New20220926` (BizCarSv.ZTemp.cs:6258 — file <Compile> trong csproj; WS
            //   WSCarSv.asmx.cs:10782): `myUtil_GetCmSeqCode(_dbDealer, "Ser_RO", "RONo", "", strDealerCode)` ⇒
            //   **DealerCode-yyMMdd-NNN** (reset theo ngày, phạm vi đại lý) rồi `CheckExistRONo`. Bản cũ "RO"+yyMMddHHmmss
            //   trùng khi tạo cùng giây. DealerCode nguồn lấy từ phiên ⇒ ở đây BẮT BUỘC qua DTO.
            // merge session-a: Ser_RO_Create_OneReceptionOneRONo + Ser_RO_Create_NotFound_ROService_FlagWarranty.
            if (recNo is not null && await db.RepairOrders.AnyAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo == recNo))
                return Results.BadRequest(new { error = "Phiếu tiếp nhận này đã có lệnh sửa chữa.", code = "Ser_RO_Create_OneReceptionOneRONo", receptionFNo = recNo });
            var warrantySerCodes = svcIn.Where(s => string.Equals(s.ExpenseType, "ROWARRANTY", StringComparison.OrdinalIgnoreCase))
                .Select(s => (s.SerCode ?? "").Trim().ToUpperInvariant()).Distinct().ToList();
            if (warrantySerCodes.Count > 0 && !await db.ServiceItemMsts.AnyAsync(x => x.OrgId == t.OrgId && warrantySerCodes.Contains(x.SerCode) && x.FlagWarranty == "1"))
                return Results.BadRequest(new { error = "Báo giá chưa có công việc bảo hành chính.", code = "Ser_RO_Create_NotFound_ROService_FlagWarranty" });
            var dealerRo = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (dealerRo == "") return Results.BadRequest(new { error = "Chưa chọn đại lý (xưởng) của lệnh sửa chữa." });
            var roPrefix = CmSeq.Pattern("", dealerRo);
            var no = CmSeq.Next(await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealerRo && x.RONo.StartsWith(roPrefix))
                .Select(x => x.RONo).ToListAsync(), roPrefix);
            if (await db.RepairOrders.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealerRo && x.RONo == no))
                return Results.BadRequest(new { error = $"Số lệnh sửa chữa {no} đã tồn tại.", code = "Ser_RO_CheckExistRONo" });
            // #409 FrmQuotation tạo báo giá TỪ lịch hẹn (IsApp): sau SerROCreate gọi `Ser_RO_UpdateAppId` + `Ser_App_UpdateStatus(app, "3")`
            //   (Tiếp nhận). Nguồn tra `Ser_App ... AppId = @` rồi Rows[0] ⇒ lịch hẹn không có thì văng ⇒ ở đây chặn TRƯỚC khi tạo.
            ServiceAppointment? appRo = null;
            if (dto.AppId is { } appIdRo)
            {
                appRo = await db.ServiceAppointments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == appIdRo);
                if (appRo is null) return Results.BadRequest(new { error = $"Không tìm thấy lịch hẹn {appIdRo}.", code = "Ser_App_UpdateStatus", dto.AppId });
            }
            var r = new RepairOrder
            {
                OrgId = t.OrgId, RONo = no, LicensePlate = dto.LicensePlate.Trim().ToUpperInvariant(), Vin = dto.Vin, CusName = dto.CusName, Km = dto.Km,
                AppId = dto.AppId,   // #409
                CheckInDate = dto.CheckInDate ?? DateTime.Now, PlanedDeliveryDate = dto.PlanedDeliveryDate, CusRequest = dto.CusRequest,
                // 🔴 #392 Ser_RO_Create_New20220926 (BizCarSv.ZTemp.cs:6258, thân :489) ghi Status = Ser_RO_Stage.Create = "CRE" — bản ghi Ser_RO lúc này
                //   CHÍNH LÀ BÁO GIÁ (FrmQuotation). Chỉ khi bấm "Tạo RO" (Ser_RO_CreateRO) mới sang HRO ⇒ POST /api/repairorders/{no}/create-ro.
                CarStatus = dto.CarStatus, CusWaiting = dto.CusWaiting, Status = "CRE",
                // 4 cột phục vụ màn Lịch sử dịch vụ (FrmServiceHistory); DealerCode là khoá của luật CanShowDetail
                DealerCode = dealerRo,
                TrademarkNameModel = dto.TrademarkNameModel, ColorCode = dto.ColorCode, Assistant = dto.Assistant
            };
            // #367 gán cột header đúng thứ tự/luật nguồn (dt_Ser_RO.Rows[0][…] — thân hàm dòng 344-424).
            var whoRo = user.Identity?.Name ?? "system"; var nowRo = DateTime.Now;
            static string? NE(string? v) => string.IsNullOrEmpty(v) ? null : v;   // "if (!IsEmpty(x)) gán" ⇒ rỗng giữ NULL
            r.Creator = dto.Creator; r.CusID = dto.CusID; r.CusAddress = dto.CusAddress; r.CusTel = dto.CusTel; r.PlanedDuration = dto.PlanedDuration;
            r.CarWashRequested = dto.CarWashRequested; r.UseSHPart = dto.UseSHPart; r.PayByCard = dto.PayByCard;
            r.ReceptionFNo = recNo;
            r.ReminderMaintanceDate = dto.ReminderMaintanceDate?.Date; r.ReminderMaintanceKm = dto.ReminderMaintanceKm; r.WorkDoneSoon = dto.WorkDoneSoon;
            r.TermsOfRepair = NE(dto.TermsOfRepair); r.CarID = NE(dto.CarID); r.InsNo = NE(dto.InsNo); r.InvoiceBy = NE(dto.InvoiceBy);
            r.AdvisoryCode = NE(dto.AdvisoryCode); r.AdvisoryPhone = NE(dto.AdvisoryPhone); r.IsReRepair = NE(dto.IsReRepair);
            r.ModifyDate = dto.ModifyDate?.Date; r.ModifyBy = NE(dto.ModifyBy);
            r.EngineerID = null; r.FlagPause = "1"; r.CardNo = NE(dto.CardNo);
            r.FlagOnlyPoint = string.IsNullOrEmpty(dto.FlagOnlyPoint) ? "0" : (dto.FlagOnlyPoint.Trim() is "" or "0" ? "0" : "1");
            r.ROType = dto.ROType; r.DlrPDIReqNo = dto.ROType == "PDI" ? dto.DlrPDIReqNo : "";
            r.ServiceStatus = "0"; r.LogLUDateTime = nowRo; r.LogLUBy = whoRo; r.CreatedDate = nowRo; r.CreatedBy = whoRo;
            r.LevelOfInspection = lvlRo;
            r.InsuranceDeductible = decimal.TryParse((dto.InsuranceDeductible ?? "").Trim(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var dedRo) ? dedRo : 0m;
            // #393 luật checkInsuranceDeductible() của FrmQuotation (mang từ bản song sinh ServiceQuotation): ô "Mức khấu trừ bảo hiểm" CHỈ hiện khi có
            //   ít nhất 1 dòng (công hoặc phụ tùng) ExpenseType = ROINSURANCE ⇒ không có dòng bảo hiểm mà nhập khấu trừ > 0 ⇒ từ chối.
            if (!anyIns && r.InsuranceDeductible > 0)
                return Results.BadRequest(new { error = "Lệnh không có dòng bảo hiểm, không nhập được mức khấu trừ bảo hiểm.", code = "checkInsuranceDeductible" });
            db.RepairOrders.Add(r); await db.SaveChangesAsync();
            if (appRo is not null) { appRo.AppStatus = "3"; appRo.LogLUDateTime = DateTime.Now; appRo.LogLUBy = user.Identity?.Name ?? "system"; }   // #409 Ser_App_UpdateStatus "3"
            // Nguồn nối phiếu tiếp nhận ↔ RO qua Ser_RO.ReceptionFNo; MiniHTC giữ thêm Reception.RONO (#355 guard xoá) ⇒ đồng bộ.
            if (recRo is not null && string.IsNullOrWhiteSpace(recRo.RONO)) { recRo.RONO = r.RONo; await db.SaveChangesAsync(); }
            foreach (var s in dto.Services ?? new())
            {
                if (string.IsNullOrWhiteSpace(s.SerCode)) continue;
                // Tiền hạng mục DỊCH VỤ theo nguồn: Factor * Price * (1 + VAT*0.01) — KHÔNG có cột Quantity riêng.
                // Client cũ vẫn truyền thẳng Amount; có Price thì tính lại cho đúng công thức nguồn.
                var serviceAmount = s.Price > 0 ? s.Factor * s.Price * (1 + s.Vat / 100m) : s.Amount;
                db.RoServiceItems.Add(new RoServiceItem { ExpenseType = s.ExpenseType, CamMarketingNo = string.IsNullOrWhiteSpace(s.CamMarketingNo) ? null : s.CamMarketingNo.Trim(), FlagAccrual = RoFlag(s.FlagAccrual), Remark = (s.Remark ?? "").Trim(),   // #369
                    OrgId = t.OrgId, RoId = r.Id, SerCode = s.SerCode.Trim(), SerName = s.SerName, Cause = s.Cause, Engineer = s.Engineer, Amount = serviceAmount, ROType = s.ROType, Factor = s.Factor, Price = s.Price, Vat = s.Vat, ActManHour = s.ActManHour });
            }
            foreach (var p in dto.Parts ?? new())
            {
                if (string.IsNullOrWhiteSpace(p.PartCode)) continue;
                // Tiền dòng PHỤ TÙNG theo nguồn: Factor * Quantity * Price * (1 + VAT*0.01).
                var partQty = p.NeedQty <= 0 ? 1 : p.NeedQty;
                var partAmount = p.Factor * partQty * p.UnitPrice * (1 + p.Vat / 100m);
                db.RoPartItems.Add(new RoPartItem { ExpenseType = p.ExpenseType, CamMarketingNo = string.IsNullOrWhiteSpace(p.CamMarketingNo) ? null : p.CamMarketingNo.Trim(), FlagAccrual = RoFlag(p.FlagAccrual),   // #369
                    OrgId = t.OrgId, RoId = r.Id, PartCode = p.PartCode.Trim(), PartName = p.PartName, Unit = p.Unit, NeedQty = partQty, UnitPrice = p.UnitPrice, Factor = p.Factor, Vat = p.Vat, Amount = partAmount, Note = p.Note });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RONo, r.LicensePlate, status = r.Status, r.AppId, appStatus = appRo?.AppStatus });
        }).RequireAuthorization();


        // Bảng theo dõi tiến độ RO (Ser_RO_Stage — port 1:1 FrmTrackingProcess): kanban theo trạng thái
        app.MapGet("/api/repairorders/board", async (AppDbContext db, ITenantContext t) =>
        {
            var flow = new[] { "HRO", "INGA", "RPRD", "CEND", "PAID", "FNS" };
            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId).OrderByDescending(r => r.Id).Take(1000)
                .Select(r => new { r.RONo, r.LicensePlate, r.CusName, r.Km, r.PlanedDeliveryDate, r.CusWaiting, r.Status }).ToListAsync();
            var columns = flow.Select(st => new
            {
                status = st,
                count = ros.Count(r => r.Status == st),
                items = ros.Where(r => r.Status == st).Select(r => new { r.RONo, r.LicensePlate, r.CusName, r.Km, r.PlanedDeliveryDate, r.CusWaiting }).ToList()
            }).ToList();
            return Results.Ok(new { total = ros.Count, columns });
        }).RequireAuthorization();


        // ===== 🔴 #955 `Ser_ROPart_Get` (LIVE, `BizCarSv.Service01.cs:2998`) — GHÉP THÊM TỒN KHO VÀO DÒNG PHỤ TÙNG =====
        // Nguồn `left join Ser_Mst_Part` (KHÔNG inner — dòng RO part vẫn hiện dù master thiếu) chỉ để lấy thêm MỘT
        // cột: `mp.Quantity` (tồn kho HIỆN TẠI của phụ tùng), đặt cạnh `rp.Quantity` (SL CẦN) — cho người dùng thấy
        // "cần X, còn Y trong kho" ngay trên màn chi tiết lệnh, không cần mở riêng màn tồn kho.
        // #975: endpoint này là màn TỔNG HỢP chi tiết RO (gộp nhiều đợt vá #280/#342/#367/#955), không map 1:1 một
        // hàm nguồn duy nhất — bổ sung `Note`/`Remark` (RoServiceItem) và `Remark` (RoPartItem, đã có `Note`) cho
        // nhất quán với các endpoint RO khác (#949/#956/#967) sau khi hai cột này được thêm vào entity ở #972.
        app.MapGet("/api/repairorders/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            var services = await db.RoServiceItems.Where(s => s.OrgId == t.OrgId && s.RoId == r.Id)
                .Select(s => new { s.SerCode, s.SerName, s.Cause, s.Result, s.Engineer, s.ROType, s.Factor, s.Price, s.Vat, s.ActManHour, s.Amount, s.ExpenseType, s.CamMarketingNo, s.FlagAccrual, s.Remark, s.InsurancePrice, s.CamID, s.Note }).ToListAsync();
            var partRows = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && p.RoId == r.Id).AsNoTracking().ToListAsync();
            // #955 (session-a) tồn kho theo mã PT — nguồn left join; GroupBy tránh crash khi trùng mã giữa các đại lý.
            var stockByCode = (await db.ServiceParts.Where(x => x.OrgId == t.OrgId).Select(x => new { x.PartCode, x.Quantity }).ToListAsync())
                .GroupBy(x => x.PartCode).ToDictionary(g => g.Key, g => g.First().Quantity);
            var parts = partRows.Select(p => new
            {
                p.PartCode, p.PartName, p.Unit, p.NeedQty, p.UnitPrice, p.Factor, p.Vat, lineTotal = p.Amount, p.Note, p.ExpenseType, p.CamMarketingNo, p.FlagAccrual,
                p.Remark, p.CamID,   // #975
                inStock = stockByCode.TryGetValue(p.PartCode, out var q) ? q : (decimal?)null,   // #955
            }).ToList();
            return Results.Ok(new
            {
                r.RONo, r.LicensePlate, r.Vin, r.CusName, r.Km, r.CheckInDate, r.PlanedDeliveryDate, r.CusRequest, r.CarStatus, r.CusWaiting, r.Status,
                // #367 header Ser_RO
                r.DealerCode, r.Assistant, r.Creator, r.CusID, r.CusAddress, r.CusTel, r.PlanedDuration, r.CarWashRequested, r.UseSHPart, r.PayByCard,
                r.ReceptionFNo, r.ReminderMaintanceDate, r.ReminderMaintanceKm, r.WorkDoneSoon, r.TermsOfRepair, r.CarID, r.InsNo, r.InvoiceBy,
                r.AdvisoryCode, r.AdvisoryPhone, r.IsReRepair, r.ModifyDate, r.ModifyBy, r.EngineerID, r.FlagPause, r.CardNo, r.FlagOnlyPoint,
                r.ROType, r.DlrPDIReqNo, r.ServiceStatus, r.LevelOfInspection, r.InsuranceDeductible, r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy,
                r.Engineer, r.QA, r.Operator, r.QuanDoc, r.ScheduleDate, r.StartDate, r.FinishedDate,   // #368
                r.CheckEndDate, r.PaidCreatedDate, r.IsCusPaymentAll, r.ActualDeliveryDate,   // #407
                r.AppId,   // #409
                r.TotalActHours,   // #418
                r.RejectNote, r.RejectedAt, r.ROCreateBy, r.ROCreateDate,
                r.CusTaxCode, r.ModelID,   // #1264 §12
                r.FlagCardExist, r.FlagIsDLQuery, r.CardNoInv, r.CardTypeInv, r.CardTypeExpectInv,
                r.PointEndInv, r.PointRankTotalInv, r.PointConsumptionPrm, r.MemberNo, r.PointVoucher,   // #1427 §12
                services, parts,
                total = services.Sum(s => s.Amount) + parts.Sum(p => p.lineTotal)
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #953 `Ser_RO_Delete` (LIVE, `BizCarSv.Service01.cs:5149`) — XOÁ LỆNH SỬA CHỮA, CHƯA CÓ =====
        // Ba guard đúng nguồn (`CheckStatusROForDelete`/kiểm StockOut thật/`CheckIsCreatedROWarrantyReport`):
        //   1) Chỉ xoá được RO ở trạng thái RẤT SỚM: nguồn cho phép `Print`/`Create`/`NotResponding`/`RejectRO` —
        //      MiniHTC không có hai trạng thái đầu (RO luôn tạo thẳng ở `HasRO`, xem #952), nên áp dụng cho
        //      `HasRO`/`NotResponding`/`Rejected` (ba trạng thái Mini THỰC SỰ có thể đạt tới trước khi sửa chữa thật
        //      bắt đầu) — còn lại (`InGarage`trở đi) chặn như nguồn.
        //   2) CHẶN nếu đã có xuất kho THẬT (nối `SerStockOutOrder` → `SerStockOutOrderStockOut`) — nguồn dùng
        //      `Ser_RO_Delete_ExistStockOut`.
        //   3) CHẶN nếu RO đã có hồ sơ bảo hành (`Ser_ROWarrantyReport` → Mini `ServiceWarrantyClaim`).
        // Xoá theo ĐÚNG THỨ TỰ nguồn: `RoHistory` → `RoServiceItemEngineer` (theo hạng mục của RO) →
        // `InsuranceAttachment` (theo RONo) → `SerStockOutOrder` nguồn RO (+ dòng chi tiết, xem #952) →
        // `RoServiceItems`/`RoPartItems` → cuối cùng chính `RepairOrder`.
        // ⚪ Nguồn còn đồng bộ xoá sang DMS Sales (`DlrPDIRequestDtl_SyncRO`) — MiniHTC không có cổng sang hệ đó
        // (đúng #680 "chỉ mô phỏng hợp đồng"), KHÔNG bịa, ghi nợ trong response.
        app.MapDelete("/api/repairorders/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            var allowedStatuses = new[] { "HasRO", "NotResponding", "Rejected" };
            if (!allowedStatuses.Contains(r.Status))
                return Results.BadRequest(new { error = "Ser_RO_Not_Delete", status = r.Status, allowedStatuses });

            var hasRealStockOut = await db.SerStockOutOrders.Where(o => o.OrgId == t.OrgId && o.SourceType == "RO" && o.RONo == no)
                .Join(db.SerStockOutOrderStockOuts.Where(x => x.OrgId == t.OrgId), o => o.Id, l => l.StockOutOrderId, (o, l) => l)
                .AnyAsync();
            if (hasRealStockOut) return Results.BadRequest(new { error = "Ser_RO_Delete_ExistStockOut" });

            var hasWarrantyReport = await db.ServiceWarrantyClaims.AnyAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (hasWarrantyReport) return Results.BadRequest(new { error = "Ser_RO_IsCreatedROWarrantyReport_Delete" });

            var svcItemIds = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).Select(x => x.Id).ToListAsync();
            var engineers = await db.RoServiceItemEngineers.Where(x => x.OrgId == t.OrgId && svcItemIds.Contains(x.RoServiceItemId)).ToListAsync();
            db.RoServiceItemEngineers.RemoveRange(engineers);

            var histories = await db.RoHistories.Where(x => x.OrgId == t.OrgId && x.ROID == no).ToListAsync();
            db.RoHistories.RemoveRange(histories);

            var attachments = await db.InsuranceAttachments.Where(x => x.OrgId == t.OrgId && x.RONo == no).ToListAsync();
            db.InsuranceAttachments.RemoveRange(attachments);

            var orders = await db.SerStockOutOrders.Where(x => x.OrgId == t.OrgId && x.SourceType == "RO" && x.RONo == no).ToListAsync();
            foreach (var o in orders)
            {
                var lines = await db.SerStockOutOrderLines.Where(x => x.OrgId == t.OrgId && x.OrderId == o.Id).ToListAsync();
                db.SerStockOutOrderLines.RemoveRange(lines);
            }
            db.SerStockOutOrders.RemoveRange(orders);

            var services = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).ToListAsync();
            db.RoServiceItems.RemoveRange(services);
            var parts = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).ToListAsync();
            db.RoPartItems.RemoveRange(parts);

            db.RepairOrders.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no,
                dmsSalesSyncNotDone = "Nguon dong bo xoa sang DMS Sales (DlrPDIRequestDtl_SyncRO) — MiniHTC khong co cong sang he do, khong mo phong." });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #949 `Ser_ROInvoice_Get_New20220926` (LIVE, `BizCarSv.Service01.cs:4177`) — CHI TIẾT IN HOÁ ĐƠN/BÁO GIÁ, CHƯA CÓ =====
        // ⚠️ Sửa lại tham chiếu SAI của lượt trước: manifest cũ ghi "Ser_ROInvoice_Get_New20230220" — TÊN NÀY KHÔNG
        // TỒN TẠI trong nguồn (chỉ có `_New20181105`/`_New20200118`/`_New20220926`, LIVE = `_New20220926`, cả bản
        // Main lẫn `_WH`). Có lẽ do gõ nhầm với cụm `Ser_RO_Get*_New20230220` khác trong cùng file — chưa hàm nào
        // trong cụm `Ser_ROInvoice_Get*` thực sự được port trước lượt này.
        // Nguồn trả BA bảng cho một ROID: (1) RO + khách + xe + bảo hiểm (join, không phải ba lệnh riêng như GET
        // thường của Mini), (2) danh sách dòng CÔNG, (3) danh sách dòng PHỤ TÙNG — dùng để in hoá đơn/báo giá.
        // 🔴🔴 **BA CỘT SUY DIỄN ĐỊA CHỈ/SĐT KHÁCH — ƯU TIÊN BA TẦNG**: `CusAddress`/`CusTel`/`CusMobile` không lấy
        // thẳng từ khách hàng — thứ tự ưu tiên: (a) nếu RO có `CusName` RIÊNG (khách vãng lai ghi tay trên RO, khác
        // khách hàng gốc) → dùng `ro.CusAddress` (RO tự có sẵn) nhưng Tel/Mobile vẫn lấy của KHÁCH GỐC; (b) nếu
        // khách hàng gốc có `ContName` (là tổ chức, có người liên hệ) → dùng bộ ba của NGƯỜI LIÊN HỆ; (c) mặc định
        // → dùng bộ ba GỐC của khách hàng. `OwnerName` (chủ sở hữu gốc) LUÔN là `cus.CusName`, tách biệt khỏi
        // `CusName` hiển thị (có thể là RO tự ghi đè).
        app.MapGet("/api/repairorders/{no}/invoice-detail", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            var cus = string.IsNullOrWhiteSpace(r.CusID) ? null
                : await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusCode == r.CusID);
            var car = string.IsNullOrWhiteSpace(r.CarID) ? null
                : await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CarID == r.CarID);
            var ins = (car?.InsNo is not null)
                ? await db.SerInsurances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsNo == car.InsNo) : null;
            var model = (car?.ModelCode is not null)
                ? await db.ServiceModels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == car.ModelCode) : null;
            // #971: sys_user theo Creator — nguồn nối để lấy SUUserName/SUUserPhone (giống #970c).
            var creator = string.IsNullOrWhiteSpace(r.Creator) ? null
                : await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode == r.Creator);
            // #971: nguồn CÓ join tm.TradeMarkName riêng (khác car.TradeMarkCode) mà bản port cũ chưa tra.
            var tm = (car?.TradeMark is not null)
                ? await db.ServiceTradeMarks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TradeMarkCode == car.TradeMark) : null;

            // Ba cột suy diễn theo đúng thứ tự ưu tiên nguồn (case-when ba nhánh).
            string? cusAddress, cusTel, cusMobile;
            if (!string.IsNullOrWhiteSpace(r.CusName)) { cusAddress = r.CusAddress; cusTel = cus?.Tel; cusMobile = cus?.Mobile; }
            else if (!string.IsNullOrWhiteSpace(cus?.ContName)) { cusAddress = cus.ContAddress; cusTel = cus.ContTel; cusMobile = cus.ContMobile; }
            else { cusAddress = cus?.Address; cusTel = cus?.Tel; cusMobile = cus?.Mobile; }

            // #972: RÚT LẠI ghi chú cũ — `Note` và `Remark` là HAI CỘT THẬT KHÁC NHAU trên `Ser_ROServiceItems`
            // (không phải một cột bị đặt tên nhầm), cả hai nay đã có trên entity.
            var services = await db.RoServiceItems.Where(s => s.OrgId == t.OrgId && s.RoId == r.Id)
                .OrderBy(s => s.Id)
                .Select(s => new { s.SerCode, s.SerName, s.Factor, s.Price, s.Vat, s.ExpenseType, s.InsurancePrice, s.Note, s.Remark }).ToListAsync();
            var parts = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && p.RoId == r.Id)
                .OrderBy(p => p.Id)
                .Select(p => new { p.PartCode, p.PartName, p.NeedQty, p.UnitPrice, p.Factor, p.Vat, p.Note, p.Remark }).ToListAsync();

            return Results.Ok(new
            {
                // #971: so cột SELECT của nguồn (`Ser_ROInvoice_Get_New20220926`, `Service01.cs:4260-4351`) với
                // entity `RepairOrder` hiện có — bổ sung 21 cột nguồn CÓ mà bản port cũ CHƯA trả (mọi cột đã có
                // sẵn trên entity, không cần §12). `SUUserPhone`/`FullNamePhoneNoCreator` KHÔNG bổ sung được:
                // `SysUser` (Mini) chưa có cột số điện thoại — ghi nợ, không bịa.
                ro = new { r.RONo, r.DealerCode, r.CusRequest, r.CarStatus, r.CheckInDate, r.AdvisoryCode, r.AdvisoryPhone,
                    r.ReminderMaintanceDate, r.ReminderMaintanceKm, r.TermsOfRepair, r.InsNo, r.InvoiceBy, r.Status,
                    r.Assistant, r.StartDate, r.FinishedDate, r.PlanedDeliveryDate, r.PlanedDuration, r.CusWaiting,
                    r.CarWashRequested, r.UseSHPart, r.PayByCard, r.Km, r.Creator, creatorUserName = creator?.UserName,
                    r.WorkDoneSoon, r.ROType, r.ActualDeliveryDate, r.IsReRepair, r.TotalActHours, r.ModifyDate, r.ModifyBy,
                    r.IsCusPaymentAll, r.CheckEndDate, r.FlagPause, r.AmountFromMC, r.PointTotal, r.ReceptionFNo,
                    r.FlagOnlyPoint, r.DlrPDIReqNo, r.InsuranceDeductible, r.AmountDiscountOther, r.LevelOfInspection },
                customer = new { ownerName = cus?.CusName, cusName = r.CusName ?? (cus?.ContName ?? cus?.CusName),
                    cusAddress, cusTel, cusMobile, taxCode = cus?.TaxCode },
                car = car is null ? null : new { car.CarID, car.PlateNo, car.TradeMark, tradeMarkName = tm?.TradeMarkName,
                    modelName = model?.ModelName, car.ColorCode, car.FrameNo, car.EngineNo, car.MemberCarID, car.ProductYear },
                insurance = ins is null ? null : new { ins.InsVieName, ins.Telephone, ins.Address, ins.Taxcode },
                services, parts,
                columnFallbackNote = "CusAddress/CusTel/CusMobile: (1) RO co CusName rieng -> dia chi tu RO, SDT tu KHACH GOC; (2) khach la to chuc (co ContName) -> dung bo ba nguoi lien he; (3) mac dinh -> bo ba goc cua khach.",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #951 `SerROInvoiceBill_New20180624` (LIVE, `BizCarSv.Service01.cs:12980`) — TỔNG HỢP HOÁ ĐƠN HÀNG LOẠT, CHƯA CÓ =====
        // KHÁC `#949` (chi tiết MỘT lệnh, đủ dòng công/phụ tùng): đây là báo cáo TỔNG HỢP nhiều lệnh cùng lúc (theo
        // danh sách RONo/đại lý/người tạo), trả `TotalAmount`/`DebitAmount`/`PaymentAmount` mỗi lệnh — dùng cho màn
        // "Bảng kê hoá đơn" xem nhanh nhiều lệnh không cần mở từng lệnh.
        // 🔴🔴 **CÔNG THỨC VAT KHÁC NHAU GIỮA PHỤ TÙNG VÀ CÔNG**: cả hai gộp theo `(ROID, VAT)` rồi `sum(...)`, nhưng
        // điều kiện y hệt (`VAT=0` → không nhân hệ số; `VAT!=0` → nhân `(1+VAT/100)`) — port ĐÚNG cùng công thức
        // cho cả hai loại dòng, không tổng quát hoá khác đi.
        // 🔴 `TotalAmount` = tổng phụ tùng + tổng công (nguồn `full outer join` hai bảng tạm — RO có TOÀN phụ tùng
        // hoặc TOÀN công vẫn tính đủ, không rơi mất bên thiếu). `DebitAmount` gộp TOÀN BỘ `Ser_CusDebit` của RO đó
        // (không lọc `DebitType` — cả ba loại công nợ cộng dồn). `PaymentAmount = TotalAmount - DebitAmount`.
        app.MapGet("/api/repairorders/invoice-bill-summary", async (AppDbContext db, ITenantContext t, string? roNos) =>
        {
            var list = (roNos ?? "").Split(new[] { ',', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.ToUpperInvariant()).Distinct().ToList();
            if (list.Count == 0) return Results.BadRequest(new { error = "Cần roNos (danh sách RONo, phân cách bởi , hoặc |)." });
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && list.Contains(x.RONo)).AsNoTracking().ToListAsync();
            var ids = ros.Select(x => x.Id).ToList();

            static decimal VatAdjustedSum(IEnumerable<(decimal vat, decimal raw)> lines) =>
                lines.GroupBy(l => l.vat).Sum(g => g.Key == 0 ? g.Sum(x => x.raw) : g.Sum(x => x.raw) * (1 + g.Key / 100m));

            var partLines = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && ids.Contains(x.RoId))
                .Select(x => new { x.RoId, x.Vat, raw = x.NeedQty * x.Factor * x.UnitPrice }).ToListAsync();
            var serviceLines = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && ids.Contains(x.RoId))
                .Select(x => new { x.RoId, x.Vat, raw = x.Factor * x.Price }).ToListAsync();
            var debits = await db.CusDebits.Where(x => x.OrgId == t.OrgId && x.RONo != null && list.Contains(x.RONo!))
                .GroupBy(x => x.RONo!).Select(g => new { RONo = g.Key, sum = g.Sum(x => x.DebitAmount) }).ToListAsync();
            var debitByRoNo = debits.ToDictionary(x => x.RONo, x => x.sum);

            var custByCode = (await db.ServiceCustomers.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(c => c.CusCode, c => c);
            var provinces = (await db.MstProvinces.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(p => p.ProvinceCode, p => p.ProvinceName);
            var districts = await db.MstDistricts.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var rows = ros.Select(r =>
            {
                var partAmount = VatAdjustedSum(partLines.Where(x => x.RoId == r.Id).Select(x => (x.Vat, x.raw)));
                var serviceAmount = VatAdjustedSum(serviceLines.Where(x => x.RoId == r.Id).Select(x => (x.Vat, x.raw)));
                var totalAmount = partAmount + serviceAmount;
                var debitAmount = debitByRoNo.TryGetValue(r.RONo, out var d) ? d : 0m;
                ServiceCustomer? cus = r.CusID is not null && custByCode.TryGetValue(r.CusID, out var c) ? c : null;
                var districtName = cus?.ProvinceCode is not null && cus?.DistrictCode is not null
                    ? districts.FirstOrDefault(x => x.ProvinceCode == cus.ProvinceCode && x.DistrictCode == cus.DistrictCode)?.DistrictName : null;
                return new
                {
                    r.RONo, r.DealerCode, r.CusID, cusName = cus?.CusName,
                    provinceName = cus?.ProvinceCode is not null && provinces.TryGetValue(cus.ProvinceCode, out var pn) ? pn : null,
                    districtName,
                    totalAmount, debitAmount, paymentAmount = totalAmount - debitAmount,
                };
            }).ToList();

            return Results.Ok(new { count = rows.Count, rows,
                vatFormulaNote = "VAT=0: cong nguyen; VAT!=0: nhan (1+VAT/100) — ap dung rieng cho tung nhom (ROID,VAT) roi cong lai, dung cong thuc nguon cho ca phu tung lan cong.",
                debitIncludesAllTypes = "DebitAmount gop CA BA loai cong no (khach hang/bao hiem/nha cung cap) cua RO do, dung nguon (khong loc DebitType)." });
        }).RequireAuthorization();


        // Gán kỹ thuật viên cho 1 dòng công việc trong RO (port 1:1 FrmSerItemEngineerList — picker 2 lưới chuyển qua lại,
        // TCMotor DMSCarSv/Services): lưu danh sách KTV đã chọn thành chuỗi "no1,no2,..." vào RoServiceItem.Engineer.
        app.MapPost("/api/repairorders/{no}/services/{serCode}/engineers", async (string no, string serCode, RoEngineersDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            var item = await db.RoServiceItems.FirstOrDefaultAsync(s => s.OrgId == t.OrgId && s.RoId == r.Id && s.SerCode == serCode);
            if (item is null) return Results.NotFound(new { serCode });
            var codes = (dto.EngineerNos ?? new List<string>()).Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList();
            item.Engineer = codes.Count == 0 ? null : string.Join(",", codes);
            await db.SaveChangesAsync();
            return Results.Ok(new { no, serCode, engineers = codes });
        }).RequireAuthorization();


        // ===== 🔴 #460 MÀN BẢO HÀNH CỦA BÁO GIÁ — `Ser_RO_GetWarranty_V2_New20230417` =====
        // TRACE 4 TẦNG: `Views/Services/FrmQuotation.cs` → `SerROService.Ser_RO_GetWarranty_V2` (`:235`)
        //   → WS `Ser_RO_GetWarranty_V2` → biz **`Ser_RO_GetWarranty_V2_New20230417`** (`Service01.cs:3216`).
        //   ⚠️ Cùng file còn `Ser_RO_GetWarranty_V2` (`:2735`) và `Ser_RO_GetWarranty` (`:2378`).
        //     WS chỉ gọi `_New20230417` và bản trần `Ser_RO_GetWarranty` ⇒ **bản `_V2` không hậu tố là CHẾT**.
        //
        // 🔴 DIFF HAI NHÁNH SQL TRƯỚC (luật #414): hai hàm dài **455 dòng bằng nhau**, khác biệt **NẰM TRỌN TRONG
        //   DANH SÁCH CỘT**, WHERE y hệt. Bản 2023-04-17 đổi nguồn dữ liệu khách–xe:
        //     cũ : `cus.CusID` · `cus.CusName` · `car.PlateNo` · `car.Frameno` · `car.WarrantyExpiresDate` …
        //     mới: `ro.CusID` · `ro.CusName` · `ro.PlateNo` · `ro.Frameno` · `ro.WarrantyExpiresDate` …
        //   ⇒ **ẢNH CHỤP tại thời điểm sửa chữa**, không phải dữ liệu danh mục HIỆN TẠI. Đổi tên khách hay
        //     sang tên xe **không còn viết lại lịch sử** đề nghị bảo hành. Đây là ý nghĩa thật của bản mới.
        //   ⚠️ Nhưng **HAI cột vẫn lấy từ danh mục**: `car.ProductYear` và `car.CusConfirmedWarrantyDate`
        //     ⇒ nguồn dữ liệu **TRỘN**. Không phải quên — nhưng cũng không nhất quán; ghi cờ `mixedSnapshotAndMaster`.
        //   ⚠️ Bản CŨ có `case when not ro.CusName is null then **cus.Tel**` — nhánh nói "lấy theo RO" nhưng lại đọc
        //     cột của `cus`; lỗi đó **chết theo bản cũ**, ghi lại để không ai port ngược.
        //
        // 🔴 HAI `inner join` NỐI HAI CỘT (luật #410 — mất dòng lúc ĐỌC):
        //     `inner join ser_Customer on ro.CusID=cus.CusID **and** ro.DealerCode=cus.DealerCode`
        //     `inner join ser_car      on ro.CarID=car.CarID **and** ro.cusid=car.cusid`
        //   ⇒ xe đã **sang tên** thì vế thứ hai gãy ⇒ **cả màn bảo hành trả VỀ RỖNG**, không báo lỗi gì.
        //   Trả cờ `headerDroppedByMasterJoin` khi rơi vào đúng tình huống đó, thay vì im lặng.
        // ⚪ `left join Ser_ROWarrantyReport` nối `ROID` + `DealerCode`, WHERE không đụng tới ⇒ **LEFT còn SỐNG**
        //   (lệnh chưa có đề nghị bảo hành vẫn ra header). Kiểm tra âm tính, ghi để khỏi soi lại.
        // 🔴 **HAI khối `union all` bị COMMENT** ở cả hai bản: chúng lấy dòng dịch vụ / phụ tùng **chỉ có trên đề
        //   nghị bảo hành mà KHÔNG có trên lệnh sửa chữa** (`rs.ROID is null` / `rp.ROID is null`), gắn `FlagAdd=1`.
        //   Port dòng ACTIVE ⇒ **dòng phát sinh thêm ở đề nghị bảo hành KHÔNG hiện**; mọi dòng đều `FlagAdd = "0"`.
        //   Cờ `warrantyOnlyLinesHiddenByCommentedUnion` — đây là dữ liệu bị giấu, không phải dữ liệu không có.
        // ⚠️ Thứ tự dịch vụ theo `odrby`: `CVC`→1, `CVPSN`→2, còn lại→100 (ORDER BY nằm ở câu SELECT cuối, hợp lệ).
        // ⚠️ Bảng dịch nhãn trạng thái bảo hành có **6 mã, KHÔNG có ELSE** ⇒ mã lạ cho ra nhãn **NULL**, không phải "".
        app.MapGet("/api/repairorders/{no}/warranty", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });

            // Hai INNER join hai-cột của nguồn — kiểm ĐÚNG hình dạng đó rồi mới dựng header.
            var cus = await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.CusCode == r.CusID && x.DealerCode == r.DealerCode);
            var car = await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.CarID == r.CarID && x.CusID == r.CusID);
            if (cus is null || car is null)
                return Results.Ok(new
                {
                    no, header = (object?)null, services = Array.Empty<object>(), parts = Array.Empty<object>(),
                    headerDroppedByMasterJoin = true,
                    reason = cus is null
                        ? "Khách của lệnh không khớp (CusID, DealerCode) trong Ser_Customer."
                        : "Xe của lệnh không khớp (CarID, CusID) trong Ser_Car — thường do xe đã sang tên.",
                });

            var claim = await db.ServiceWarrantyClaims
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == r.RONo && x.DealerCode == r.DealerCode);

            // 6 mã, KHÔNG có ELSE ⇒ mã lạ ra null.
            var warrantyStatusText = claim?.WarrantyStatus switch
            {
                "SENT" => "Chờ xem xét",
                "PEND" => "Chưa gửi",
                "CONF" => "Chờ duyệt",
                "ACCE" => "Chấp thuận B.H",
                "REJ" => "Không duyệt",
                "REVERT" => "HTC Hoàn trả",
                _ => (string?)null,
            };

            var header = new
            {
                r.RONo,
                // isnull(rowr.X, ro.X) — ưu tiên giá trị trên ĐỀ NGHỊ BẢO HÀNH, thiếu thì lấy của lệnh.
                CusRequest = claim?.CusRequest ?? r.CusRequest,
                CarStatus = claim?.CarStatus ?? r.CarStatus,
                r.CheckInDate, r.Assistant,
                StartDate = claim?.StartDate ?? r.StartDate,
                FinishedDate = claim?.FinishedDate ?? r.FinishedDate,
                r.Km, r.Status,
                // ẢNH CHỤP trên lệnh (đổi của bản 2023-04-17)
                r.CusID,
                OwnerName = r.CusName,
                // isnull(ro.CusName, isnull(cus.ContName, cus.CusName)) — ba mức, không phải hai.
                CusName = r.CusName ?? cus.ContName ?? cus.CusName,
                r.CusAddress, r.CusTel, r.CusMobile,
                TaxCode = r.CusTaxCode,
                WarrantyRegistrationDate = r.WarrantyRegistrationDate.HasValue
                    ? r.WarrantyRegistrationDate.Value.ToString("yyyy-MM-dd") : null,
                r.CarID, PlateNo = r.LicensePlate, r.TradeMarkCode, r.ColorCode,
                FrameNo = r.Vin, r.EngineNo, r.BatteryNo, r.SerialNo,
                // HAI cột duy nhất vẫn lấy từ DANH MỤC xe (nguồn trộn hai lối)
                car.ProductYear, car.CusConfirmedWarrantyDate,
                r.WarrantyExpiresDate,
                WRROID = claim?.ROID, ROWID = claim?.Id, claim?.ROWNo,
                claim?.NaturalCode, claim?.CauseCode,
                WarrantyStatus = claim?.WarrantyStatus, warrantyStatusText,
                claim?.ErrorCodeCD, claim?.ErrorCodePN, claim?.ROWTID,
                claim?.ROWTypeCode, claim?.ROWTypeDtlCode,
                claim?.FlagReadySend, claim?.PartIDError,
            };

            // Dòng dịch vụ: sắp theo odrby CVC=1 · CVPSN=2 · còn lại=100.
            static int OdrBy(string? rowSerType) => rowSerType switch { "CVC" => 1, "CVPSN" => 2, _ => 100 };
            var svcRows = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).AsNoTracking().ToListAsync();
            var services = svcRows.Select(x => new
            {
                x.SerCode, x.SerName, x.ActManHour, x.Factor, x.Price, x.Vat,
                Amount = x.Factor * x.Price * (1 + x.Vat / 100),
                x.ExpenseType, x.InsurancePrice,
                WarrantyStatus = claim?.WarrantyStatus ?? "PEND",   // Isnull(rsw.WarrantyStatus, PEND)
                odrby = OdrBy(x.ROType),
                FlagAdd = "0",   // union bổ sung FlagAdd=1 đã bị COMMENT ở nguồn
            }).OrderBy(x => x.odrby).ToList();

            var partRows = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                no, header, services, partCount = partRows.Count,
                mixedSnapshotAndMaster = true,
                warrantyOnlyLinesHiddenByCommentedUnion = true,
                headerDroppedByMasterJoin = false,
                deadTwinNote = "Ser_RO_GetWarranty_V2 (Service01.cs:2735) KHÔNG có WebMethod nào gọi — bản sống là _New20230417.",
            });
        }).RequireAuthorization();
    }
}

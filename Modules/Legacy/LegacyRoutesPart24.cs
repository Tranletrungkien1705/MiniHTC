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
    internal static void MapLegacyPart24(this WebApplication app)
    {

        // 🔴 Sửa dòng xe trong lệnh — `CarDeliveryOrderDetailUpdate_New20181119` (50893-51010): sửa ngày xuất kho
        //    + ghi chú giao xe của MỘT xe. Guard theo `ConfirmStatus` của DÒNG (`"P,A"`), KHÔNG theo trạng thái lệnh.
        app.MapPost("/api/deliveryorders/{no}/cars/{vin}", async (string no, string vin, DoCarUpdateDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant(); vin = vin.Trim().ToUpperInvariant();
            var o = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderNotFound", no });
            var c = await db.DeliveryOrderCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoId == o.Id && x.Vin == vin);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderDetailNotFound", no, vin });
            if (c.ConfirmStatus is not ("P" or "A"))
                return Results.BadRequest(new { error = "CommonAppData_CarDeliveryOrderDetailConfirmStatusNotMatched", confirmStatus = c.ConfirmStatus });
            c.DeliveryOutDate = dto.DeliveryOutDate; c.DeliveryRemark = dto.DeliveryRemark;
            await db.SaveChangesAsync();
            return Results.Ok(new { o.DoNo, c.Vin, c.DeliveryOutDate, c.DeliveryRemark });
        }).RequireAuthorization();


        // 🔴 Xoá dòng xe khỏi lệnh — `CarDeliveryOrderDetailDelete_New20181119` (51059-51400).
        //    Nguồn chặn xoá bằng **4 ràng buộc hạ nguồn** rồi mới xoá; xoá xong nếu lệnh KHÔNG còn dòng nào
        //    thì **xoá luôn header** (kỹ thuật lọc ngược trong SQL), và trả xe về cho phép đổi VIN.
        app.MapDelete("/api/deliveryorders/{no}/cars/{vin}", async (string no, string vin, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant(); vin = vin.Trim().ToUpperInvariant();
            var o = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderNotFound", no });
            var c = await db.DeliveryOrderCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoId == o.Id && x.Vin == vin);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderDetailNotFound", no, vin });

            // (1) Đã có yêu cầu vận chuyển tham chiếu chính lệnh này (nguồn: `Sto_TranspReqDtl.RefOrdNo = DO`,
            //     loại CARTRANSPORT, trạng thái dòng không thuộc R/C).
            //     ⚠️ `TransportReqCar` của MiniHTC CHƯA có cột trạng thái dòng ⇒ tạm lọc theo VIN + số lệnh; đã ghi nợ.
            if (await db.TransportReqCars.AnyAsync(x => x.OrgId == t.OrgId && x.Vin == vin && x.DoNo == no))
                return Results.BadRequest(new { error = "CarDeliveryOrderDetailDelete_ExistTranspReqNo" });
            // (2) Đã lên bảng kê hoá đơn (nguồn kiểm `InvoiceListCode`).
            if (await db.InvoiceLines.AnyAsync(x => x.OrgId == t.OrgId && x.Vin == vin))
                return Results.BadRequest(new { error = "CarDeliveryOrderDetailDelete_ExistInvoiceListCode" });
            // (3) Dòng đã xác nhận (A) hoặc hoàn tất (F) thì còn phải sạch hồ sơ đăng ký xe (`Car_DocReqDtl`).
            if (c.ConfirmStatus is "A" or "F" && await db.DocReqCars.AnyAsync(x => x.OrgId == t.OrgId && x.Vin == vin))
                return Results.BadRequest(new { error = "CarDeliveryOrderDetailDelete_ExistCar_DocReqDtl" });
            // (4) Đã có yêu cầu bảo hiểm (`Ins_InsuranceReqDtl`).
            if (await db.InsuranceReqDtls.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vin))
                return Results.BadRequest(new { error = "CarDeliveryOrderDetailDelete_ExistIns_InsuranceReqDtl" });

            db.DeliveryOrderCars.Remove(c);
            await db.SaveChangesAsync();
            // Nguồn xoá luôn header khi lệnh không còn dòng nào.
            var left = await db.DeliveryOrderCars.CountAsync(x => x.OrgId == t.OrgId && x.DoId == o.Id);
            var headerRemoved = false;
            if (left == 0) { db.DeliveryOrders.Remove(o); headerRemoved = true; await db.SaveChangesAsync(); }
            // ✅ #197 TRẢ NỢ: nguồn còn `update Car_Car set FlagAllowChangeVIN = '1'` (trả xe về cho phép đổi VIN).
            //    Cột đã có ở `CarVinMaster` từ lượt này ⇒ ghi thật thay vì để nợ.
            var freed = false;
            foreach (var cvm in await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && (x.VIN == vin || x.MappedVin == vin)).ToListAsync())
            {
                cvm.FlagAllowChangeVIN = "1";
                cvm.LogLUDateTime = DateTime.Now;
                cvm.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
                freed = true;
                await db.SaveChangesAsync();
            }
            return Results.Ok(new { no, vin, carsLeft = left, headerRemoved, flagAllowChangeVinSet = freed });
        }).RequireAuthorization();

        // ===== #B64 HỢP NHẤT SONG TRÙNG `Tkhq`/`CtTkhq` (ca thứ 8) — cụm `/api/tkhqs` trỏ về `CtTkhq*` =====
        // Hai thực thể cùng ánh xạ **`CT_TKHQ`** và **cùng khoá nghiệp vụ `DeclarationNo`**; cả hai đều đang
        // được ghi (`db.Tkhqs.Add` `:32471`, `db.CtTkhqs.Add` `:31176`) ⇒ tờ khai vào **hai bảng khác nhau**.
        // 🔴 **`Tkhq` là thực thể BỊA**, đối chiếu writer thật của nguồn (`Biz.HTC.WH.cs:37860-37917`,
        //    `SaveData("CT_TKHQ", …)`) — cột nguồn đúng **6**: `DeclarationNo` · `OpenDate` · `PortCode` ·
        //    `Remark` · `CreatedDate` · `CreatedBy`; bảng con là **VIN** (`dr["VIN"]`).
        //    ⇒ `CT_TKHQ` **KHÔNG có `Status`** và **KHÔNG có `ContractNo`**. Vậy:
        //      · `Status = "Open" → "Cleared"` là **từ vựng BỊA** ⇒ endpoint `POST /api/tkhqs/{no}/clear`
        //        (thông quan) **không có ở nguồn** ⇒ **ĐÃ GỠ** (cùng loại vi phạm đã gỡ ở #B31, #B35).
        //      · `ContractNo` là **cột ngoài nguồn** ⇒ bỏ khỏi guard bắt buộc.
        //      · Bảng con `TkhqPL` (packing list) **không phải quan hệ của `CT_TKHQ`** ở nguồn — quan hệ thật là
        //        **VIN** (`CtTkhqVin`, đã có). `TkhqPL` giữ lại, **ngừng ghi**.
        // ⇒ Cụm `/api/tkhqs` nay đọc/ghi **`CtTkhqs` + `CtTkhqVins`**, giữ nguyên đường dẫn để không vỡ lời gọi cũ.
        //    `Tkhq`/`TkhqPL` giữ lại nhưng không còn được ghi (tiền lệ `WholesaleDeal` #B09, `CtmVisit` #B62,
        //    `CBReq` #B63) — xoá sẽ mất dữ liệu đã nhập.
        app.MapGet("/api/tkhqs", async (AppDbContext db, ITenantContext t, string? contract, string? declarationNo) =>
        {
            var q = db.CtTkhqs.Where(k => k.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(declarationNo))
            { var kk = declarationNo.Trim().ToUpperInvariant(); q = q.Where(k => k.DeclarationNo.Contains(kk)); }
            var items = await q.OrderByDescending(k => k.Id).Take(500).Select(k => new
            {
                k.DeclarationNo, k.PortCode, k.OpenDate, k.Remark, k.TaxPaymentDate, k.CreatedAt,    // #1257 §12
                vins = db.CtTkhqVins.Count(v => v.OrgId == t.OrgId && v.CtTkhqId == k.Id)
            }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                droppedFilter = string.IsNullOrWhiteSpace(contract) ? null
                    : "Bo loc 'contract' KHONG dung duoc: CT_TKHQ cua nguon khong co cot ContractNo (writer Biz.HTC.WH.cs:37860-37917).",
                mergeNote = "#B64 hop nhat song trung ca 8: cum /api/tkhqs nay doc CtTkhqs (bang dung theo nguon CT_TKHQ). Tkhq/TkhqPL ngung ghi."
            });
        }).RequireAuthorization();


        app.MapPost("/api/tkhqs", async (TkhqDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DeclarationNo)) return Results.BadRequest(new { error = "Cần số TKHQ (DeclarationNo)." });
            var no = dto.DeclarationNo.Trim().ToUpperInvariant();
            if (await db.CtTkhqs.AnyAsync(x => x.OrgId == t.OrgId && x.DeclarationNo == no))
                return Results.BadRequest(new { error = $"Số TKHQ {no} đã tồn tại." });
            // Sáu cột của writer nguồn; `ContractNo` KHÔNG có ở `CT_TKHQ` nên không nhận làm guard bắt buộc.
            var k = new CtTkhq
            {
                OrgId = t.OrgId, DeclarationNo = no, PortCode = dto.PortCode,
                OpenDate = dto.OpenDate ?? DateTime.Now, Remark = dto.Remark, CreatedAt = DateTime.Now
            };
            db.CtTkhqs.Add(k); await db.SaveChangesAsync();
            return Results.Ok(new
            {
                k.DeclarationNo, k.PortCode, k.OpenDate, k.Remark,
                columnsWritten = new[] { "DeclarationNo", "OpenDate", "PortCode", "Remark", "CreatedDate" },
                notPorted = "ContractNo va Status/ClearedAt KHONG co trong CT_TKHQ cua nguon - da bo. Quan he con cua CT_TKHQ la VIN (dung POST /api/cttkhqs de gan VIN), khong phai packing list."
            });
        }).RequireAuthorization();


        app.MapGet("/api/tkhqs/{no}/vins", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var k = await db.CtTkhqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DeclarationNo == no);
            if (k is null) return Results.NotFound(new { no });
            var vins = await db.CtTkhqVins.Where(v => v.OrgId == t.OrgId && v.CtTkhqId == k.Id)
                .Select(v => v.Vin).ToListAsync();
            return Results.Ok(new
            {
                k.DeclarationNo, k.OpenDate, k.TaxPaymentDate, count = vins.Count, vins,
                replacesNote = "Thay cho GET /api/tkhqs/{no}/pls cu: quan he that cua CT_TKHQ la VIN, khong phai packing list."
            });
        }).RequireAuthorization();

        // ===== Thư tín dụng (LC — port 1:1 FrmNewLC/FrmMngLC, DMSales.Foton) =====
        app.MapGet("/api/lcs", async (AppDbContext db, ITenantContext t, string? status, string? contract) =>
        {
            var q = db.LettersOfCredit.Where(l => l.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(l => l.Status == status);
            if (!string.IsNullOrWhiteSpace(contract)) q = q.Where(l => l.ContractNo.Contains(contract.ToUpper()));
            var now = DateTime.Now;
            var items = await q.OrderByDescending(l => l.Id).Take(500).Select(l => new
            { l.LCNo, l.ContractNo, l.BankName, l.Amount, l.OpenDate, l.ExpiryDate, l.Status, expired = l.ExpiryDate != null && l.ExpiryDate < now && l.Status == "Open" }).ToListAsync();
            return Results.Ok(new { count = items.Count, totalAmount = items.Sum(x => x.Amount), items });
        }).RequireAuthorization();


        app.MapPost("/api/lcs", async (LcDto dto, AppDbContext db, ITenantContext t) =>
        {
            // guard đúng FrmNewLC: cần ContractNo, LCNo, BankName
            if (string.IsNullOrWhiteSpace(dto.ContractNo)) return Results.BadRequest(new { error = "Cần số hợp đồng (ContractNo)." });
            if (string.IsNullOrWhiteSpace(dto.LCNo)) return Results.BadRequest(new { error = "Cần số LC (LCNo)." });
            if (string.IsNullOrWhiteSpace(dto.BankName)) return Results.BadRequest(new { error = "Cần ngân hàng (BankName)." });
            if (dto.ExpiryDate is DateTime ed && dto.OpenDate is DateTime od && ed < od)
                return Results.BadRequest(new { error = "Ngày hết hạn phải ≥ ngày mở." });
            var no = dto.LCNo.Trim().ToUpperInvariant();
            var l = await db.LettersOfCredit.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LCNo == no);
            if (l is null) { l = new LetterOfCredit { OrgId = t.OrgId, LCNo = no }; db.LettersOfCredit.Add(l); }
            l.ContractNo = dto.ContractNo.Trim().ToUpperInvariant(); l.BankName = dto.BankName; l.Amount = dto.Amount;
            l.OpenDate = dto.OpenDate; l.ExpiryDate = dto.ExpiryDate; l.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { l.LCNo, l.ContractNo, l.BankName, l.Amount });
        }).RequireAuthorization();


        app.MapPost("/api/lcs/{no}/close", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var l = await db.LettersOfCredit.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LCNo == no);
            if (l is null) return Results.NotFound(new { no });
            if (l.Status != "Open") return Results.BadRequest(new { error = "LC đã tất toán." });
            l.Status = "Closed"; l.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { l.LCNo, status = l.Status });
        }).RequireAuthorization();


        // ===== Proforma Invoice nhập xe (Pi — port 1:1 FrmNewPI/FrmMngPI, DMSales.Foton) =====
        app.MapGet("/api/pis", async (AppDbContext db, ITenantContext t, string? status, string? flagAutoPL) =>
        {
            var q = db.Pis.Where(p => p.OrgId == t.OrgId);
            // ⚠️ #B35 — `status` là TỪ VỰNG BỊA của port cũ (`Ord_PerformanceInvoice` không có cột trạng thái).
            //    Giữ tham số để không vỡ lời gọi cũ, nhưng cờ THẬT của nguồn là `FlagAutoPL`.
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(p => p.Status == status);
            if (!string.IsNullOrWhiteSpace(flagAutoPL)) q = q.Where(p => p.FlagAutoPL == flagAutoPL);
            var items = await q.OrderByDescending(p => p.Id).Take(500).Select(p => new
            {
                p.PiNo, p.RefNo, p.ProductionMonth, p.OrderMonth, p.ExpectedMonth, p.Status,
                p.FlagAutoPL, p.CreatedBy, p.CreatedAt,
                lines = db.PiLines.Count(l => l.OrgId == t.OrgId && l.PiId == p.Id),
                totalQty = db.PiLines.Where(l => l.OrgId == t.OrgId && l.PiId == p.Id).Sum(l => (int?)l.Quantity) ?? 0,
                totalAmount = db.PiLines.Where(l => l.OrgId == t.OrgId && l.PiId == p.Id).Sum(l => (decimal?)(l.Quantity * l.UnitPrice)) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== #B35 PORT LẠI 1:1 `OrderPICreate` (`FrmNewPIHMC`, 2010.HTC/Sales) — 8 GAP =====
        // Trace LIVE: `FrmNewPIHMC` → `salesSv.InsertPi` (`SalesService.cs:7354`) → WS `OrderPICreate`
        //   (`WSHTC.asmx.cs:7366`) → `_biz.OrderPICreate_New20181119` (`Biz.HTC.WH.cs:29473`, **VỎ BỌC**)
        //   → **`OrderPICreateX_New20181119`** (`:29242`) — guard và SQL thật ở đây.
        //   ⚠️ **5 bản CHẾT** cùng họ trong `Delete.BizHTC.Report.cs` (`:69871`, `:170758`, `:170887`,
        //      `:171005`, `:171134`) + bản trong `Biz.HTC.WH.Rel.20230823.cs` (**ngoài `TERP.BizHTC.csproj`**).
        // Bảng nguồn: **`Ord_PerformanceInvoice`** / **`Ord_PerformanceInvoiceDetail`**.
        // 🔴 GAP 1 — **KHOÁ LÀ `RefNo` DO NGƯỜI DÙNG NHẬP**, guard `Length >= TConst.HTCConst.MinLengthCode` (=5).
        //    Port cũ tự sinh `PiNo = "PI"+timestamp` và coi `RefNo` là cột phụ ⇒ mã không tra được ở hệ nguồn.
        // 🔴 GAP 2 — **TỪ VỰNG TRẠNG THÁI BỊA**: `Ord_PerformanceInvoice` **không có cột trạng thái**; cờ duy nhất
        //    nguồn ghi là `FlagAutoPL = Flag.Active`. Port cũ đẻ `Draft → Confirmed` **và một nút `/confirm`** —
        //    đúng loại vi phạm "cấm tự chế nút hoàn tất / đẻ trạng thái ngoài từ vựng nguồn". Nút đã bị **GỠ**.
        // 🔴 GAP 3 — **`LCTemp` BẮT BUỘC** (`_InvalidDetailLCTemp`) và nằm trong **khoá dòng 5 thành phần**
        //    `|RefNo||LCTemp||SpecCode||ModelCode||ColorCode|`. Port cũ thiếu hẳn cột này.
        // 🔴 GAP 4 — **`WorkOrderNo` BẮT BUỘC**, `Length >= 5` (`_InvalidDetailWorkOrderNo`); port cũ để tuỳ chọn.
        // 🔴 GAP 5 — **`ModelCode` SUY RA từ `SpecCode`** (`dr["ModelCode"] = dt_Mst_CarSpec.Rows[0]["ModelCode"]`),
        //    KHÔNG lấy input; rồi cặp model–màu phải khớp master (`myCommon_CheckMatchingModelAndColor`).
        // 🔴 GAP 6 — nguồn chỉ chặn `Quantity < 0` ⇒ **dòng 0 xe HỢP LỆ**; port cũ lọc `> 0` ⇒ vứt âm thầm.
        // 🔴 GAP 7 — **ba mốc tháng do CLIENT gửi** (service truyền cả `OrderMonth`/`ProductionMonth`/
        //    `ExpectedMonth`, `SalesService.cs:7364-7372`); port cũ tự chế `ExpectedMonth = ProductionMonth + 1`.
        // 🔴 GAP 8 — **RBAC** `myCommon_CheckHTCDirect(…, TConst.Flag.Active)` (`:29268`) là **DÒNG ACTIVE**.
        // ⚠️ NỢ CÓ NHÃN: nguồn **KHÔNG ghi `UnitPrice`** ở dòng PI (không có trong khối gán). Giữ cột để không mất
        //    dữ liệu port cũ, nhưng ghi rõ là **cột ngoài nguồn**. Và `ContractNo` nguồn để `DBNull` lúc tạo.
        app.MapPost("/api/pis", async (PiDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? flagDirect) =>
        {
            // `myCommon_CheckHTCDirect(Flag.Active)` — dòng ACTIVE.
            if (flagDirect == "0")
                return Results.BadRequest(new { error = "Chỉ người dùng HTC trực tiếp (FlagDirect='1') được tạo PI.", guard = "myCommon_CheckHTCDirect(Flag.Active)" });

            // `OrderPICreate_InvalidPIRefNo` — RefNo do NGƯỜI DÙNG nhập, tối thiểu `HTCConst.MinLengthCode` = 5.
            var refNo = (dto.RefNo ?? "").Trim().ToUpperInvariant();
            if (refNo.Length < 5)
                return Results.BadRequest(new { error = "Số PI (RefNo) phải có ít nhất 5 ký tự.", guard = "OrderPICreate_InvalidPIRefNo" });
            if (await db.Pis.AnyAsync(x => x.OrgId == t.OrgId && x.PiNo == refNo))
                return Results.BadRequest(new { error = $"PI {refNo} đã tồn tại!" });

            // `OrderPICreate_TableDetailBeBlank`
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.SpecCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Chưa có dòng chi tiết nào.", guard = "OrderPICreate_TableDetailBeBlank" });
            if (dto.ProductionMonth is null) return Results.BadRequest(new { error = "Cần ProductionMonth." });

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";

            var seen = new HashSet<string>();
            var built = new List<PiLine>();
            foreach (var l in lines)
            {
                var spec = l.SpecCode.Trim().ToUpperInvariant();
                var color = (l.ColorCode ?? "").Trim().ToUpperInvariant();
                var lcTemp = (l.LCTemp ?? "").Trim();
                var wo = (l.WorkOrderNo ?? "").Trim();

                // `OrderPICreate_InvalidDetailLCTemp` — `Convert.ToString(dr["LCTemp"]).Trim().Length < 1`.
                if (lcTemp.Length < 1)
                    return Results.BadRequest(new { error = $"Spec {spec}: thiếu LC tạm (LCTemp).", guard = "OrderPICreate_InvalidDetailLCTemp" });
                // `OrderPICreate_InvalidDetailQuantity` — chặn ÂM, **0 hợp lệ**.
                if (l.Quantity < 0)
                    return Results.BadRequest(new { error = $"Spec {spec}: số lượng không hợp lệ.", guard = "OrderPICreate_InvalidDetailQuantity" });
                // `OrderPICreate_InvalidDetailWorkOrderNo` — bắt buộc, tối thiểu 5 ký tự.
                if (wo.Length < 5)
                    return Results.BadRequest(new { error = $"Spec {spec}: số lệnh sản xuất (WorkOrderNo) phải có ít nhất 5 ký tự.", guard = "OrderPICreate_InvalidDetailWorkOrderNo" });

                // `myCommon_CheckSpecCode(…, Flag.Active)` rồi **SUY RA** ModelCode từ spec.
                var sp = await db.CarSpecs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SpecCode == spec && x.FlagActive == "1");
                if (sp is null) return Results.BadRequest(new { error = $"Spec {spec} không tồn tại hoặc đã ngừng hoạt động." });
                var model = sp.ModelCode;   // KHÔNG lấy từ input

                // `myCommon_CheckMatchingModelAndColor`
                if (color.Length > 0)
                {
                    var okColor = await db.MstCarColors.AnyAsync(x => x.OrgId == t.OrgId && x.ModelCode == model && x.ColorCode == color && x.FlagActive == "1");
                    if (!okColor) return Results.BadRequest(new { error = $"Màu {color} không thuộc model {model}.", specCode = spec });
                }

                // `OrderPICreate_DuplicateKeyDetail` — khoá NĂM thành phần, có `LCTemp`.
                var key = $"|{refNo}||{lcTemp}||{spec}||{model}||{color}|";
                if (!seen.Add(key))
                    return Results.BadRequest(new { error = $"Dòng trùng khoá (LCTemp/Spec/Model/Màu): {lcTemp}/{spec}/{model}/{color}.", key });

                built.Add(new PiLine
                {
                    OrgId = t.OrgId, LCTemp = lcTemp, SpecCode = spec, ModelCode = model, ColorCode = color,
                    WorkOrderNo = wo, PortCode = l.PortCode, PlantCode = l.PlantCode,
                    Quantity = l.Quantity, UnitPrice = l.UnitPrice,
                    ContractNo = null   // nguồn gán DBNull lúc tạo
                });
            }

            var p = new Pi
            {
                OrgId = t.OrgId,
                PiNo = refNo, RefNo = refNo,          // khoá của nguồn CHÍNH LÀ RefNo
                OrderMonth = dto.OrderMonth,
                ProductionMonth = dto.ProductionMonth.Value,
                ExpectedMonth = dto.ExpectedMonth ?? dto.ProductionMonth.Value,   // client gửi; không tự chế +1
                FlagAutoPL = "1",                     // `Flag.Active` — cờ DUY NHẤT của đầu PI
                CreatedAt = now, CreatedBy = who
            };
            db.Pis.Add(p); await db.SaveChangesAsync();
            foreach (var b in built) { b.PiId = p.Id; db.PiLines.Add(b); }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                refNo = p.PiNo, p.OrderMonth, p.ProductionMonth, p.ExpectedMonth, p.FlagAutoPL, p.CreatedBy,
                lines = built.Count, totalQty = built.Sum(l => l.Quantity),
                rowKey = "|RefNo||LCTemp||SpecCode||ModelCode||ColorCode| — khoá NĂM thành phần của nguồn",
                noStatusNote = "Ord_PerformanceInvoice KHÔNG có cột trạng thái; luồng tạo không ghi Status và lệnh /confirm đã bị gỡ.",
                debt = "NỢ: UnitPrice là cột NGOÀI nguồn (nguồn không ghi đơn giá ở dòng PI); ContractNo để NULL, điền khi gắn hợp đồng ngoại."
            });
        }).RequireAuthorization();

        app.MapGet("/api/pis/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.Pis.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PiNo == no);
            if (p is null) return Results.NotFound(new { no });
            var lines = await db.PiLines.Where(l => l.OrgId == t.OrgId && l.PiId == p.Id)
                // #B35 — `LCTemp` (thành phần khoá dòng) + `ContractNo` phải ĐỌC RA ĐƯỢC, không chỉ ghi vào.
                .Select(l => new { l.LCTemp, l.SpecCode, l.ModelCode, l.ColorCode, l.PortCode, l.PlantCode, l.WorkOrderNo, l.ContractNo, l.Quantity, l.UnitPrice, lineTotal = l.Quantity * l.UnitPrice }).ToListAsync();
            return Results.Ok(new { p.PiNo, p.RefNo, p.FlagAutoPL, p.CreatedBy, p.Status, count = lines.Count, lines, totalQty = lines.Sum(x => x.Quantity), totalAmount = lines.Sum(x => x.lineTotal), p.ProductionMonth, p.OrderMonth, p.ExpectedMonth, p.CreatedAt /*merge session-a*/  });
        }).RequireAuthorization();


        // #B35 GO endpoint BIA: POST /api/pis/{no}/confirm (Draft->Confirmed).
        // Bang nguon Ord_PerformanceInvoice KHONG co cot trang thai; khong co lenh "xac nhan PI" o nguon.
        // ===== #B76 LƯU NHIỀU DÒNG PI — `OrderPIDetailSaveMulti_New20181119` =====
        // Trace LIVE: WS → **`_biz.OrderPIDetailSaveMulti_New20181119`** (`Biz.HTC.WH.cs:29847`).
        //   3B đo thật, **khớp cả 2 máy**: start=29847 md5 `dcb41693c28d5ca9bac96a52c9bbde91`.
        // 🔴 **PORT CŨ SAI HẲN MÔ HÌNH**: bản cũ **xoá sạch rồi chèn lại** toàn bộ dòng. Nguồn là
        //    **upsert TỪNG DÒNG** theo cờ `FlagDelete` của chính dòng đó — ba nhánh Xoá / Sửa / Thêm.
        //    Hệ quả của bản cũ: `ContractNo` (chỉ nguồn mới biết cách gán) **bị thổi bay** mỗi lần lưu.
        // 🔴 **KHI SỬA, NGUỒN CHỈ GHI ĐÚNG MỘT CỘT**: `alColumnEffective` của nhánh Update chỉ có
        //    **`"Quantity"`** (`:30049`). `WorkOrderNo`/`ContractNo` được **ĐỌC NGƯỢC ra từ dòng đang có**
        //    (`:30047-30048`), **không** lấy từ đầu vào. ⇒ Sửa `PortCode`/`PlantCode`/`WorkOrderNo` qua màn
        //    này **không có tác dụng** — đó là hành vi THẬT. Port ghi đúng một cột `Quantity`.
        // 🔴 **Kiểm tra bất đối xứng theo cờ xoá**:
        //      `LCTemp` rỗng ⇒ ném `OrderPIDetailSave_InvalidLCTemp` — **kiểm LUÔN LUÔN**, kể cả khi xoá.
        //      `WorkOrderNo.Length < TConst.HTCConst.MinLengthCode` (**= 5**) và `Quantity < 0`
        //        ⇒ chỉ kiểm **khi KHÔNG xoá** (`if (!bFlagDelete)`).
        //    ⚠️ Điều kiện là `Quantity < 0`, **không phải `<= 0`** ⇒ **dòng số lượng 0 là HỢP LỆ**.
        //      (Port cũ chặn `Quantity <= 0` — chặt hơn nguồn, sai.)
        // 🔴 **Nhánh Xoá**: chặn nếu `Rows[0]["ContractNo"] != DBNull.Value` ⇒
        //    `OrderPIDetailSave_CannotDelRefToContract`. Lưu ý phép so là **`!= DBNull.Value`** nên
        //    **chuỗi RỖNG vẫn xoá được** — không phải `string.IsNullOrWhiteSpace`.
        // 🔴 **Nhánh Thêm — `ContractNo` KHÔNG lấy từ đầu vào mà KẾ THỪA từ dòng anh em cùng `(RefNo, LCTemp)`**:
        //      `select top 1 t.ContractNo from Ord_PerformanceInvoiceDetail where RefNo=@RefNo and LCTemp=@LCTemp`
        //    ⇒ `ContractNo` thực chất là thuộc tính của **nhóm LC tạm**, không phải của dòng.
        //    ⚠️ `top 1` **KHÔNG có `order by`** ⇒ nếu nhóm có nhiều `ContractNo` khác nhau thì kết quả
        //      **không tất định**. Port lấy dòng đầu và ghi rõ khác biệt này.
        //    Dòng mới luôn khởi tạo `ContractNo = DBNull` trước, rồi mới kế thừa nếu tìm thấy.
        // 🔴 **Nhánh Thêm còn hai kiểm chéo danh mục**: `Mst_CarSpec.ModelCode` phải **trùng** `ModelCode` đầu vào
        //    (`OrderPIDetailSave_InvalidModelCode`) và `myCommon_CheckMatchingModelAndColor(Model, Color)`.
        // 🔴 **Đầu PI (`FlagAutoPL`) chỉ ghi KHI GIÁ TRỊ THAY ĐỔI** (`if (!…Equals(strFlagAutoPL))`, `:30140`)
        //    — ghi có canh, không phải ghi vô điều kiện.
        // 🔴 **BỐN hậu kiểm sau khi lưu** (`:30154-30176`), chạy **sau** `SaveData`, trong cùng transaction:
        //      `WO_WorkOrder_DelSmart_New20181119` ← **cùng guard PHẠM VI TOÀN CỤC của #B75**: một VIN mồ côi
        //        WO **ở bất kỳ đâu** trong hệ thống cũng làm **hỏng cả lệnh LƯU này**, không riêng lệnh xoá.
        //      `OrderPICheck_01` · `OrderPICheck_QtyPLOverPIByWorkOrder("RefNo", …)`
        //      · `OrderPICheck_QtyPLOverPIByContractOversea("RefNo", …)`.
        // 🔴 Nguồn ghi **cả `_dbMain` và `_dbWH`** (`SaveData` hai lần), không phải 2-phase commit (như #B75).
        // ⚠️ Kiểm "bảng chi tiết rỗng" (`OrderPIDetailSaveMulti_TableDetailBeBlank`) **ĐÃ BỊ COMMENT**
        //    (`:29920-29928`) ⇒ nguồn **CHẤP NHẬN danh sách rỗng** (không làm gì). Port cũ bắt buộc ≥1 dòng —
        //    chặt hơn nguồn. Port theo dòng ACTIVE: rỗng ⇒ trả về không lỗi.
        // ✅ RBAC: `myCommon_CheckHTCDirect(…, TConst.Flag.Active)`; `myOrder_CheckPI(…, Flag.Active, …)`.
        // 📌 NỢ: `WO_WorkOrder_AddSmart_New20181119` (tự tạo WO khi thêm dòng) và ba hàm `OrderPICheck_*`
        //    cần bảng `WO_WorkOrder` / `CT_PackingList` ở mức chưa có ⇒ **không dựng**, cờ
        //    `postChecksSkipped` liệt kê đúng tên bốn hậu kiểm. Không bịa.
        app.MapPost("/api/pis/{no}/detail", async (string no, List<PiLineDto> lines, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            // `myOrder_CheckPI(…, Flag.Active, …)` — PI phải tồn tại. (Nguồn KHÔNG gác theo trạng thái:
            //  bảng `Ord_PerformanceInvoice` không có cột trạng thái nào — xem #B35.)
            var p = await db.Pis.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PiNo == no);
            if (p is null) return Results.NotFound(new { no, error = "OrderPIDetailSaveMulti_PINotExist" });

            var rows = lines ?? new();
            // Kiểm "bảng rỗng" đã BỊ COMMENT ở nguồn ⇒ chấp nhận danh sách rỗng.
            if (rows.Count == 0)
                return Results.Ok(new { p.PiNo, inserted = 0, updated = 0, deleted = 0, emptyInputAccepted = true });

            var existing = await db.PiLines.Where(l => l.OrgId == t.OrgId && l.PiId == p.Id).ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId)
                .Select(s => new { s.SpecCode, s.ModelCode }).ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.ModelCode, c.ColorCode }).ToListAsync();

            int nIns = 0, nUpd = 0, nDel = 0;
            var inheritedContract = new List<object>();

            foreach (var d in rows)
            {
                var flagDelete = (d.FlagDelete ?? "").Trim() == "1";
                var lcTemp = (d.LCTemp ?? "").Trim();
                // `LCTemp` kiểm LUÔN LUÔN — kể cả khi xoá.
                if (lcTemp.Length < 1)
                    return Results.BadRequest(new { error = "OrderPIDetailSave_InvalidLCTemp", check = new { LCTemp = lcTemp } });

                var specCode = (d.SpecCode ?? "").Trim();
                var modelCode = (d.ModelCode ?? "").Trim();
                var colorCode = (d.ColorCode ?? "").Trim();
                var workOrderNo = (d.WorkOrderNo ?? "").Trim();

                if (!flagDelete)
                {
                    // `TConst.HTCConst.MinLengthCode` = 5.
                    if (workOrderNo.Length < 5)
                        return Results.BadRequest(new { error = "OrderPIDetailSave_InvalidWorkOrderNo", check = new { WorkOrderNo = workOrderNo } });
                    // 🔴 `< 0`, KHÔNG phải `<= 0` — dòng số lượng 0 là HỢP LỆ.
                    if (d.Quantity < 0)
                        return Results.BadRequest(new { error = "OrderPIDetailSave_InvalidQuantity", check = new { d.Quantity } });
                }

                // `myOrder_CheckPIDetail` — khoá dòng 5 phần: RefNo|LCTemp|SpecCode|ModelCode|ColorCode.
                var cur = existing.FirstOrDefault(l =>
                    (l.LCTemp ?? "") == lcTemp && l.SpecCode == specCode
                    && (l.ModelCode ?? "") == modelCode && (l.ColorCode ?? "") == colorCode);

                if (flagDelete)
                {
                    if (cur is null) continue;
                    // 🔴 `!= DBNull.Value` — chuỗi RỖNG vẫn xoá được.
                    if (cur.ContractNo is not null)
                        return Results.BadRequest(new
                        {
                            error = "OrderPIDetailSave_CannotDelRefToContract",
                            check = new { cur.ContractNo, cur.LCTemp, cur.SpecCode, cur.ModelCode, cur.ColorCode }
                        });
                    db.PiLines.Remove(cur); existing.Remove(cur); nDel++;
                    continue;
                }

                if (cur is not null)
                {
                    // 🔴 alColumnEffective = { "Quantity" } — CHỈ ghi số lượng. Các cột khác giữ nguyên.
                    cur.Quantity = d.Quantity; nUpd++;
                    continue;
                }

                // ---- Nhánh Thêm: hai kiểm chéo danh mục.
                var sp = specs.FirstOrDefault(s => s.SpecCode == specCode);
                if (sp is null)
                    return Results.BadRequest(new { error = "Common_InvalidSpecCode", check = new { SpecCode = specCode } });
                if (!string.Equals(sp.ModelCode ?? "", modelCode, StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new
                    {
                        error = "OrderPIDetailSave_InvalidModelCode",
                        check = new { SpecCode = specCode, ModelCodeOfSpec = sp.ModelCode, ModelCodeInput = modelCode }
                    });
                if (!colors.Any(c => c.ModelCode == modelCode && c.ColorCode == colorCode))
                    return Results.BadRequest(new
                    {
                        error = "Common_InvalidMatchingModelAndColor",
                        check = new { ModelCode = modelCode, ColorCode = colorCode }
                    });

                // 🔴 `ContractNo` KHÔNG lấy từ đầu vào: khởi tạo NULL rồi KẾ THỪA từ dòng anh em cùng (RefNo, LCTemp).
                string? contractNo = null;
                var sibling = existing.FirstOrDefault(l => (l.LCTemp ?? "") == lcTemp && l.ContractNo != null);
                if (sibling is not null) { contractNo = sibling.ContractNo; inheritedContract.Add(new { lcTemp, contractNo }); }

                var row = new PiLine
                {
                    OrgId = t.OrgId, PiId = p.Id, LCTemp = lcTemp, SpecCode = specCode,
                    ModelCode = modelCode, ColorCode = colorCode,
                    PortCode = d.PortCode, PlantCode = d.PlantCode, WorkOrderNo = workOrderNo,
                    Quantity = d.Quantity, UnitPrice = d.UnitPrice, ContractNo = contractNo
                };
                db.PiLines.Add(row); existing.Add(row); nIns++;
            }

            // Đầu PI: `FlagAutoPL` chỉ ghi KHI THAY ĐỔI.
            var flagAutoPlChanged = false;
            var flagAutoPlIn = (rows.FirstOrDefault()?.FlagAutoPL ?? "").Trim();
            if (flagAutoPlIn.Length > 0 && p.FlagAutoPL != flagAutoPlIn) { p.FlagAutoPL = flagAutoPlIn; flagAutoPlChanged = true; }

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                p.PiNo, p.RefNo,
                inserted = nIns, updated = nUpd, deleted = nDel,
                flagAutoPlChanged,
                inheritedContract,
                modelNote = "Nguon la UPSERT TUNG DONG theo co FlagDelete cua chinh dong do (Xoa/Sua/Them), KHONG phai xoa-sach-chen-lai nhu port cu. Port cu lam ContractNo bi thoi bay moi lan luu.",
                updateOnlyQuantityNote = "alColumnEffective cua nhanh Update CHI CO 'Quantity'. WorkOrderNo/ContractNo duoc DOC NGUOC ra tu dong dang co, KHONG lay tu dau vao => sua PortCode/PlantCode/WorkOrderNo qua man nay KHONG CO TAC DUNG. Day la hanh vi THAT cua nguon.",
                validationAsymmetryNote = "LCTemp rong => InvalidLCTemp, kiem LUON LUON ke ca khi xoa. WorkOrderNo (min 5 = TConst.HTCConst.MinLengthCode) va Quantity chi kiem KHI KHONG XOA. Dieu kien la 'Quantity < 0' KHONG phai '<= 0' => dong so luong 0 la HOP LE (port cu chan <= 0, chat hon nguon).",
                deleteGuardNote = "Chan xoa neu Rows[0]['ContractNo'] != DBNull.Value => CannotDelRefToContract. Phep so la '!= DBNull.Value' nen CHUOI RONG VAN XOA DUOC, khong phai IsNullOrWhiteSpace.",
                contractInheritNote = "Nhanh Them: ContractNo KHONG lay tu dau vao ma KE THUA tu dong anh em cung (RefNo, LCTemp) qua 'select top 1 t.ContractNo ... where RefNo=@RefNo and LCTemp=@LCTemp'. => ContractNo la thuoc tinh cua NHOM LC TAM, khong phai cua dong. CANH BAO: 'top 1' KHONG CO order by => neu nhom co nhieu ContractNo khac nhau thi ket qua KHONG TAT DINH.",
                emptyInputNote = "Kiem 'bang chi tiet rong' (OrderPIDetailSaveMulti_TableDetailBeBlank) DA BI COMMENT (:29920-29928) => nguon CHAP NHAN danh sach rong. Port cu bat buoc >=1 dong - chat hon nguon.",
                twoDbNote = "Nguon goi SaveData HAI LAN (_dbMain va _dbWH), khong phai 2-phase commit - cung khuon #B75.",
                postChecksSkipped = new[] { "WO_WorkOrder_DelSmart_New20181119", "OrderPICheck_01", "OrderPICheck_QtyPLOverPIByWorkOrder", "OrderPICheck_QtyPLOverPIByContractOversea" },
                postChecksDebt = "NO: bon hau kiem chay SAU SaveData trong cung transaction. Dac biet WO_WorkOrder_DelSmart mang GUARD PHAM VI TOAN CUC cua #B75 - mot VIN mo coi WO o BAT KY DAU cung lam HONG CA LENH LUU nay, khong rieng lenh xoa. Chua dung duoc vi thieu bang WO_WorkOrder / CT_PackingList o muc can. Khong bia.",
                rbacNote = "myCommon_CheckHTCDirect(..., TConst.Flag.Active) + myOrder_CheckPI(..., Flag.Active)."
            });
        }).RequireAuthorization();


        // ===== #B75 XOÁ PI (Performance Invoice) — `OrderPIDelete_New20181119` =====
        // Trace LIVE: WS `OrderPIDelete` (`WSHTC.asmx.cs:7438`) → **`_biz.OrderPIDelete_New20181119`**
        //   (`Biz.HTC.WH.cs:29601`), kèm hàm con **`WO_WorkOrder_DelSmart_New20181119`** (`:29790`).
        //   ⚠️ Ba file khác cũng chứa tên này đều là RÁC: `BK.WSHTC/WSHTC.asmx.20210208.cs`,
        //     `WSHTC.asmx - Copy.cs`, `Web References/…/Reference.cs` (proxy sinh tự động). Đã bỏ qua.
        //   3B đo thật, **khớp cả 2 máy**: `OrderPIDelete_New20181119` start=29601 md5
        //   `cb0c3efae8634aa4c66ed7c4dc8b2281` · `WO_WorkOrder_DelSmart_New20181119` start=29790 md5
        //   `03ba60852eb47f10a774b1510081bc27`.
        // 🔴 **KHOÁ LÀ `RefNo`, KHÔNG PHẢI `PiNo`** — mọi mệnh đề của nguồn (`opid.RefNo = @RefNo`,
        //    `delete … where t.RefNo = @RefNo`) đều theo `RefNo`. Endpoint này vì thế nhận `refNo`.
        // 🔴 **GHI VÀO HAI CƠ SỞ DỮ LIỆU**: cùng một câu delete chạy trên **`_dbMain` VÀ `_dbWH`**, mỗi bên một
        //    transaction riêng (`bNeedTransaction` / `bNeedTransaction_WH`), rồi `CommitSafety` **lần lượt**.
        //    ⚠️ Đây **KHÔNG phải 2-phase commit**: nếu `_dbWH` hỏng **sau khi** `_dbMain` đã commit thì hai DB
        //    **lệch vĩnh viễn**. MiniHTC chỉ có một DB nên port ghi một lần — ghi nhận khác biệt, không mô phỏng.
        // 🔴 **GUARD 1 — từ chối xoá nếu PI đã gắn HỢP ĐỒNG NGOẠI**: `select top 1 … where opid.RefNo = @RefNo
        //    and opid.ContractNo is not null` ⇒ ném `OrderPIDelete_ExistRefToContract`, kèm **6 tham số chẩn
        //    đoán** (`RefNo, LCTemp, SpecCode, ModelCode, ColorCode, ContractNo`) lấy từ **`Rows[0]`**.
        // 🔴 **GUARD 2 — `WO_WorkOrder_DelSmart`: PHẠM VI TOÀN CỤC, KHÔNG giới hạn theo PI đang xoá.**
        //    Câu kiểm là `select t.* from Car_VIN t left join Ord_PerformanceInvoiceDetail opid
        //    on t.WorkOrderNo = opid.WorkOrderNo where opid.RefNo is null` — **không có `@RefNo`**, không có
        //    mệnh đề nào buộc về PI vừa xoá. ⇒ **Xoá BẤT KỲ PI nào cũng thất bại nếu TRONG TOÀN HỆ THỐNG còn
        //    một VIN trỏ tới WO không còn dòng PI nào**, kể cả VIN chẳng liên quan gì tới PI này.
        //    Lỗi: `WO_WorkOrder_DelSmart_PIBlankButVINExist`. Đây là hành vi THẬT của nguồn, port giữ nguyên
        //    và trả `orphanVinScope = "GLOBAL"` để người dùng hiểu vì sao bị chặn.
        // 🔴 **DÒNG ACTIVE vs DÒNG COMMENT — lệch Main/WH CÓ THẬT**: lệnh dọn `WO_WorkOrder` chỉ chạy trên
        //    `_dbWH`; lời gọi `_dbMain.ExecQuery(strSqlSave)` **bị comment** (`:29838-29840`).
        //    ⇒ `WO_WorkOrder` bên **DB Main giữ lại dòng mồ côi vĩnh viễn**. Port theo dòng ACTIVE (chỉ WH).
        // 🔴 Thứ tự xoá: **DÒNG trước, ĐẦU sau** (`Ord_PerformanceInvoiceDetail` → `Ord_PerformanceInvoice`).
        // ✅ RBAC: `myCommon_CheckHTCDirect(…, TConst.Flag.Active)` — **bắt buộc FlagDirect**.
        // ✅ `myOrder_CheckPI(…, TConst.Flag.Active, …)` — PI **phải tồn tại** trước khi xoá.
        // 📌 NỢ: bảng `WO_WorkOrder` chưa có trong MiniHTC ⇒ **GUARD 2 port được** (chỉ cần `Car_VIN.WorkOrderNo`
        //    — đã thêm ở #B74 — và `PiLine.WorkOrderNo`), nhưng **lệnh DỌN `WO_WorkOrder` thì không**;
        //    cờ `woWorkOrderCleanupSkipped` báo rõ, không bịa.
        app.MapDelete("/api/pis/by-ref/{refNo}", async (string refNo, AppDbContext db, ITenantContext t) =>
        {
            refNo = refNo.Trim().ToUpperInvariant();

            // `myOrder_CheckPI(…, Flag.Active, …)` — PI phải tồn tại.
            var heads = await db.Pis.Where(p => p.OrgId == t.OrgId && p.RefNo != null
                                                && p.RefNo.ToUpper() == refNo).ToListAsync();
            if (heads.Count == 0) return Results.NotFound(new { refNo, error = "OrderPIDelete_PINotExist" });
            var headIds = heads.Select(h => h.Id).ToHashSet();
            var lines = await db.PiLines.Where(l => l.OrgId == t.OrgId && headIds.Contains(l.PiId)).ToListAsync();

            // ---- GUARD 1: có dòng nào đã gắn hợp đồng ngoại ⇒ TỪ CHỐI.
            var hit = lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l.ContractNo));   // `Rows[0]` của nguồn
            if (hit is not null)
                return Results.BadRequest(new
                {
                    error = "OrderPIDelete_ExistRefToContract",
                    check = new
                    {
                        RefNo = refNo, hit.LCTemp, hit.SpecCode, hit.ModelCode, hit.ColorCode, hit.ContractNo
                    },
                    note = "Nguon tu choi xoa PI khi con dong tro toi HOP DONG NGOAI (opid.ContractNo is not null), kem 6 tham so chan doan lay tu Rows[0]."
                });

            // ---- GUARD 2: VIN mồ côi WO — PHẠM VI TOÀN CỤC (nguồn KHÔNG lọc theo @RefNo).
            var woWithPi = (await db.PiLines.Where(l => l.OrgId == t.OrgId && l.WorkOrderNo != null)
                .Select(l => l.WorkOrderNo!).ToListAsync()).ToHashSet();
            var orphanVin = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId && c.WorkOrderNo != null)
                .Select(c => new { c.VIN, c.WorkOrderNo }).ToListAsync();
            var orphan = orphanVin.FirstOrDefault(v => !woWithPi.Contains(v.WorkOrderNo!));
            if (orphan is not null)
                return Results.BadRequest(new
                {
                    error = "WO_WorkOrder_DelSmart_PIBlankButVINExist",
                    check = new { orphan.WorkOrderNo, orphan.VIN },
                    orphanVinScope = "GLOBAL",
                    note = "Cau kiem cua nguon KHONG co @RefNo: 'select t.* from Car_VIN t left join Ord_PerformanceInvoiceDetail opid on t.WorkOrderNo = opid.WorkOrderNo where opid.RefNo is null'. => xoa BAT KY PI nao cung that bai neu TRONG TOAN HE THONG con mot VIN tro toi WO khong con dong PI nao, ke ca VIN chang lien quan gi toi PI nay. Day la hanh vi THAT cua nguon."
                });

            // ---- Xoá: DÒNG trước, ĐẦU sau.
            db.PiLines.RemoveRange(lines);
            db.Pis.RemoveRange(heads);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                refNo,
                deletedHeads = heads.Count,
                deletedLines = lines.Count,
                keyNote = "KHOA LA RefNo, KHONG PHAI PiNo - moi menh de cua nguon deu theo RefNo.",
                deleteOrderNote = "Xoa DONG truoc (Ord_PerformanceInvoiceDetail), DAU sau (Ord_PerformanceInvoice), trong cung mot batch.",
                twoDbNote = "Nguon chay CUNG cau delete tren CA _dbMain VA _dbWH, moi ben mot transaction rieng roi CommitSafety LAN LUOT - KHONG phai 2-phase commit: neu _dbWH hong SAU KHI _dbMain da commit thi hai DB lech vinh vien. MiniHTC chi co mot DB nen ghi mot lan.",
                activeVsCommentNote = "Lenh don WO_WorkOrder chi chay tren _dbWH; loi goi _dbMain.ExecQuery(strSqlSave) BI COMMENT (Biz.HTC.WH.cs:29838-29840) => WO_WorkOrder ben DB Main giu lai dong mo coi VINH VIEN. Port theo dong ACTIVE.",
                woWorkOrderCleanupSkipped = true,
                woDebt = "NO: bang WO_WorkOrder chua co trong MiniHTC => GUARD 2 port duoc (chi can Car_VIN.WorkOrderNo - them o #B74 - va PiLine.WorkOrderNo) nhung LENH DON WO_WorkOrder thi khong. Khong bia.",
                rbacNote = "Nguon goi myCommon_CheckHTCDirect(..., TConst.Flag.Active) - BAT BUOC FlagDirect."
            });
        }).RequireAuthorization();


        // ===== #B79 DỰNG NỘI DUNG UỶ NHIỆM CHI (UNC) — `Pmt_Payment_GetUNCContent_New20221111` =====
        // Trace LIVE: WS `Pmt_Payment_GetUNCContent` (`WSHTC.asmx.cs:11049`) →
        //   **`_biz.Pmt_Payment_GetUNCContent_New20221111`** (`DataWH/Biz.HTC.WH.My.cs:26601`).
        // 🔴 **BẪY SINH ĐÔI — đã TRACE**: cùng file còn `Pmt_Payment_GetUNCContent_New20200327` (`:25895`).
        //    WS **chỉ gọi bản `_New20221111`** ⇒ bản 2020 **CHẾT**. Không đoán theo tên/hậu tố lớn hơn.
        //   3B đo thật, **khớp cả 2 máy**: start=26601 md5 `5bf8e8859096fbbccf1bbf28d00d0c81`.
        // 🔴 **Đầu vào là BẢNG `Input_CarId`**, không phải danh sách phẳng: thiếu bảng ⇒ ném
        //    `Pmt_Payment_GetUNCContent_InputVinTblNotFound`.
        // ⚠️ **LỖI MÃ LỖI TRONG NGUỒN (ghi nhận, KHÔNG tự sửa)**: `if (String.IsNullOrEmpty(strDealerCode))`
        //    ném **`…_InvalidPaymentType`** (`:26684`) — đáng lẽ phải là mã lỗi của mã đại lý. Hơn nữa phép
        //    kiểm này đứng **SAU** `myCommon_CheckDealer(strDealerCode, …)` vốn đã ném khi rỗng ⇒ nhánh này
        //    **không bao giờ chạy tới**. Port giữ đúng thứ tự và mã của nguồn, ghi rõ ở `sourceQuirks`.
        // 🔴 **NHÁNH `TTC` — dựng mã đơn nhiều tầng, KHÔNG phải nối chuỗi đơn giản**:
        //    Chuỗi join: `Input_CarId → Car_Car.SOCode → Ord_SalesOrder.SOCode`, rồi
        //    `Ord_SalesOrder.SORCode → DMS40_Ord_SalesOrderRoot.SORCode`.
        //    Với **mỗi `SORCode`**: lấy phần **trước dấu `.` ĐẦU TIÊN** làm gốc, rồi lọc lại các `SOCode`
        //    bằng **`like '<gốc>%'`** (⚠️ `SOCode` **mang `SORCode` làm TIỀN TỐ**), lấy phần **sau dấu `.`**
        //    của từng `SOCode` và nối:
        //      · phần tử **ĐẦU TIÊN** nối bằng **`.`**  → `GOC.suffix1`
        //      · các phần tử **SAU** nối bằng **`-`**   → `GOC.suffix1-suffix2-…`
        //    Nhiều `SORCode` thì nối tiếp bằng **`-`**.
        //    ⚠️ **Bộ lọc ký tự**: chỉ nhận `suffix` mà **KÝ TỰ ĐẦU là chữ số 0-9** (nguồn viết hẳn 10 phép
        //      `StringEqualIgnoreCase` liệt kê "0".."9"); suffix bắt đầu bằng chữ **bị BỎ IM LẶNG**.
        //    Không có `SORCode` nào ⇒ ném `…_SOCodeNotFound`.
        //    Kết quả: **`DealerCode-PaymentType-PaymentNo-<multiSOCode>`**, `.Trim()`.
        // 🔴 **NHÁNH `TTBL` — rẽ theo `Mst_Dealer.FlagTCG`** (`:26940` / `:27005`):
        //    · `FlagTCG = '1'` ⇒ nối **6 KÝ TỰ CUỐI của VIN** (`Right(cv.VIN, 6)`), ngăn bằng `-`.
        //    · `FlagTCG = '0'` ⇒ nối theo **`BankGuaranteeNo`** của bảo lãnh, kèm danh sách VIN mỗi bảo lãnh
        //      (`'-' + BankGuaranteeNo + '-' + MultiVIN`), và **lọc `BankGuaranteeNo is not null`**.
        //    Không tìm được bảo lãnh ⇒ ném `…_GuaranteeNoNotFound`.
        //    ⚠️ Nguồn nối chuỗi bằng `STUFF(( … FOR XML PATH('') ), 1, 1, '')` — kỹ thuật SQL Server thuần;
        //      port dùng `string.Join`, **thứ tự do `order by` của nguồn quyết định** (nguồn KHÔNG có
        //      `order by` ⇒ thứ tự **không tất định**; port sắp theo VIN/số bảo lãnh để tái lập được).
        // ✅ RBAC/validate: `myCommon_CheckDealer(…, Active, Active, …)` (đại lý phải tồn tại **và** đang hoạt
        //    động) và `myCar_CheckCar(…, Active, Active, …)` cho **TỪNG** `CarId` trong bảng đầu vào.
        // 📌 §12: `SalesOrder.SORCode` (entity + Seeder + DTO + POST + GET) — không có thì nhánh `TTC` không dựng được.
        app.MapPost("/api/payments/unc-content", async (
            UncContentDto dto, AppDbContext db, ITenantContext t) =>
        {
            var dealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var paymentType = (dto.PaymentType ?? "").Trim().ToUpperInvariant();
            var paymentNo = (dto.PaymentNo ?? "").Trim();
            var carIds = (dto.CarIds ?? new()).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).ToList();

            // Thứ tự kiểm ĐÚNG như nguồn: đại lý trước (tồn tại + đang hoạt động).
            var dealer = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId
                            && d.DealerCode != null && d.DealerCode.ToUpper() == dealerCode);
            if (dealer is null || dealer.FlagActive != "1")
                return Results.BadRequest(new { error = "Common_InvalidDealerCode", check = new { DealerCode = dealerCode } });
            // ⚠️ Nhánh của nguồn dùng SAI mã lỗi và không bao giờ chạy tới — giữ nguyên để đối chiếu.
            if (dealerCode.Length < 1)
                return Results.BadRequest(new { error = "Pmt_Payment_GetUNCContent_InvalidPaymentType" });
            if (paymentType.Length < 1)
                return Results.BadRequest(new { error = "Pmt_Payment_GetUNCContent_InvalidPaymentType" });
            if (paymentNo.Length < 1)
                return Results.BadRequest(new { error = "Pmt_Payment_GetUNCContent_InvalidPaymentNo" });
            if (dto.CarIds is null)
                return Results.BadRequest(new { error = "Pmt_Payment_GetUNCContent_InputVinTblNotFound" });

            // `myCar_CheckCar(…, Active, Active, …)` cho TỪNG CarId.
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && carIds.Contains(c.VIN)).AsNoTracking().ToListAsync();
            var missing = carIds.Where(id => !cars.Any(c => c.VIN == id)).ToList();
            if (missing.Count > 0)
                return Results.BadRequest(new { error = "Common_InvalidCarId", check = new { CarId = missing[0] }, missing });
            var inactive = cars.Where(c => c.FlagActive != "1").Select(c => c.VIN).ToList();
            if (inactive.Count > 0)
                return Results.BadRequest(new { error = "Common_InvalidCarIdNotActive", check = new { CarId = inactive[0] }, inactive });

            string result;
            var skippedSuffixes = new List<string>();

            if (paymentType == "TTC")
            {
                // `Car_Car.SOCode → Ord_SalesOrder.SOCode`, rồi `SORCode → DMS40_Ord_SalesOrderRoot.SORCode`.
                var soCodes = cars.Select(c => c.SOCode).Where(x => x != null).Distinct().ToList();
                var sos = await db.SalesOrders.Where(o => o.OrgId == t.OrgId && soCodes.Contains(o.SoCode))
                    .Select(o => new { o.SoCode, o.SORCode }).ToListAsync();
                var roots = (await db.Dms40SoRoots.Where(r => r.OrgId == t.OrgId).Select(r => r.SORCode).ToListAsync()).ToHashSet();
                // `inner join DMS40_Ord_SalesOrderRoot` — đơn không có gốc bị LOẠI.
                var pairs = sos.Where(o => o.SORCode != null && roots.Contains(o.SORCode))
                    .Select(o => new { o.SoCode, SORCode = o.SORCode! }).Distinct().ToList();

                var sorList = pairs.Select(p => p.SORCode).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
                if (sorList.Count == 0)
                    return Results.BadRequest(new { error = "Pmt_Payment_GetUNCContent_SOCodeNotFound" });

                string? multi = null;
                foreach (var sor in sorList)
                {
                    // Gốc = phần TRƯỚC dấu '.' ĐẦU TIÊN.
                    var rootCode = sor.Split('.')[0];
                    var built = rootCode.Trim();
                    // Lọc lại SOCode bằng `like '<gốc>%'` — SOCode MANG SORCode làm TIỀN TỐ.
                    var mine = pairs.Where(p => p.SoCode.StartsWith(rootCode, StringComparison.Ordinal))
                        .Select(p => p.SoCode).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
                    var idx = 0;
                    foreach (var soCode in mine)
                    {
                        var parts = soCode.Split('.');
                        if (parts.Length <= 1 || parts[1].Length < 1) continue;
                        var suffix = parts[1].Trim();
                        // ⚠️ Chỉ nhận suffix có KÝ TỰ ĐẦU là chữ số 0-9; còn lại BỎ IM LẶNG.
                        if (!char.IsDigit(suffix[0])) { skippedSuffixes.Add(soCode); continue; }
                        built = idx == 0 ? $"{built}.{suffix}".Trim() : $"{built}-{suffix}".Trim();
                        idx++;
                    }
                    multi = string.IsNullOrEmpty(multi) ? built.Trim() : $"{multi}-{built}".Trim();
                }
                result = $"{dealerCode}-{paymentType}-{paymentNo}-{multi}".Trim();
            }
            else if (paymentType == "TTBL")
            {
                if (dealer.FlagTCG == "1")
                {
                    // `Right(cv.VIN, 6)` nối bằng '-'.
                    var six = cars.Select(c => c.VIN.Length >= 6 ? c.VIN.Substring(c.VIN.Length - 6) : c.VIN)
                        .OrderBy(x => x, StringComparer.Ordinal).ToList();
                    if (six.Count == 0)
                        return Results.BadRequest(new { error = "Pmt_Payment_GetUNCContent_GuaranteeNoNotFound" });
                    result = $"{dealerCode}-{paymentType}-{paymentNo}-{string.Join("-", six)}".Trim();
                }
                else
                {
                    // `FlagTCG = '0'`: theo BankGuaranteeNo + danh sách VIN mỗi bảo lãnh; lọc BankGuaranteeNo is not null.
                    var vins = cars.Select(c => c.VIN).ToHashSet();
                    var dtls = await db.BankGuaranteeDtls.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN))
                        .Select(x => new { x.GuaranteeId, x.VIN }).ToListAsync();
                    var grtIds = dtls.Select(x => x.GuaranteeId).Distinct().ToList();
                    var grts = await db.BankGuarantees.Where(g => g.OrgId == t.OrgId && grtIds.Contains(g.Id))
                        .Select(g => new { g.Id, g.BankGuaranteeNo }).ToListAsync();
                    var usable = grts.Where(g => !string.IsNullOrWhiteSpace(g.BankGuaranteeNo)).ToList();
                    if (usable.Count == 0)
                        return Results.BadRequest(new { error = "Pmt_Payment_GetUNCContent_GuaranteeNoNotFound" });
                    var chunks = usable.OrderBy(g => g.BankGuaranteeNo, StringComparer.Ordinal).Select(g =>
                    {
                        var mine = dtls.Where(d => d.GuaranteeId == g.Id).Select(d => d.VIN)
                            .Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
                        return $"{g.BankGuaranteeNo}-{string.Join("-", mine)}";
                    }).ToList();
                    result = $"{dealerCode}-{paymentType}-{paymentNo}-{string.Join("-", chunks)}".Trim();
                }
            }
            else
                return Results.BadRequest(new { error = "Pmt_Payment_GetUNCContent_InvalidPaymentType", check = new { PaymentType = paymentType } });

            return Results.Ok(new
            {
                uncContent = result,
                dealerCode, paymentType, paymentNo,
                carCount = carIds.Count,
                flagTCG = dealer.FlagTCG,
                skippedSuffixes,
                twinNote = "BAY SINH DOI DA TRACE: cung file con Pmt_Payment_GetUNCContent_New20200327 (:25895); WS CHI goi ban _New20221111 (:26601) => ban 2020 CHET. Khong doan theo hau to lon hon.",
                ttcRuleNote = "Nhanh TTC dung ma don NHIEU TANG: Input_CarId -> Car_Car.SOCode -> Ord_SalesOrder.SOCode, roi SORCode -> DMS40_Ord_SalesOrderRoot.SORCode. Voi MOI SORCode: lay phan TRUOC dau '.' DAU TIEN lam goc, loc lai SOCode bang like '<goc>%' (SOCode MANG SORCode lam TIEN TO), lay phan SAU dau '.' cua tung SOCode roi noi: phan tu DAU TIEN bang '.', cac phan tu SAU bang '-'. Nhieu SORCode noi tiep bang '-'.",
                digitFilterNote = "BO LOC KY TU: chi nhan suffix ma KY TU DAU la chu so 0-9 (nguon viet han 10 phep StringEqualIgnoreCase liet ke '0'..'9'); suffix bat dau bang chu BI BO IM LANG. Da liet ke o skippedSuffixes.",
                ttblRuleNote = "Nhanh TTBL re theo Mst_Dealer.FlagTCG: '1' => noi 6 KY TU CUOI cua VIN (Right(cv.VIN,6)) ngan bang '-'; '0' => noi theo BankGuaranteeNo kem danh sach VIN moi bao lanh, LOC BankGuaranteeNo is not null. Khong tim duoc bao lanh => GuaranteeNoNotFound.",
                orderNote = "Nguon noi chuoi bang STUFF((... FOR XML PATH('')),1,1,'') va KHONG CO 'order by' => thu tu KHONG TAT DINH. Port sap theo VIN / so bao lanh de tai lap duoc - day la KHAC BIET CO Y, khong phai port sai.",
                sourceQuirks = "LOI MA LOI TRONG NGUON (ghi nhan, KHONG tu sua): 'if (String.IsNullOrEmpty(strDealerCode))' nem _InvalidPaymentType (:26684) - dang le la ma loi cua ma dai ly. Hon nua phep kiem nay dung SAU myCommon_CheckDealer von da nem khi rong => nhanh nay KHONG BAO GIO chay toi.",
                validateNote = "myCommon_CheckDealer(..., Active, Active) (dai ly ton tai VA dang hoat dong) + myCar_CheckCar(..., Active, Active) cho TUNG CarId trong bang dau vao."
            });
        }).RequireAuthorization();


        // ===== #B80 SỬA CỜ TRẠNG THÁI CỦA XE — `CarCarUpdate02_New20260409` =====
        // Trace LIVE: WS `CarCarUpdate02` (`WSHTC.asmx.cs:13561`) → **`_biz.CarCarUpdate02_New20260409`**
        //   (`DataWH/Biz.HTC.WH.My.cs:27486`). 3B đo thật, **khớp cả 2 máy**: start=27486 md5
        //   `528324fe3b941c1b7ad621d011f79fd2`.
        // 🔴 **NĂM bản trùng tên — đã TRACE, KHÔNG đoán theo hậu tố**:
        //      `…_New20260409` (`:27486`)  ← **WS gọi bản này**
        //      `…_New20230306` (`:27320`)  ← cùng file, **CHẾT**
        //      `…_New20200805` (`Delete.Biz.HTC.WH.My.cs`) · `CarCarUpdate02` + `…_New20181115`
        //      (`Delete.BizHTC.Report.cs`) ← file RÁC.
        // 🔴 **BẢN 2026 THÊM GÌ so với bản 2023** (đối chiếu `alColumnEffective` hai bên):
        //    · tham số + cột **`FlagTestCar`** (xe chạy thử) — bản 2023 **không có**;
        //    · **`LogLUDateTime` / `LogLUBy`** — bản 2023 **KHÔNG ghi dấu vết gì cả**.
        //    ⇒ Port theo bản 2026: **7 cột** trong `alColumnEffective`, không phải 4.
        // 🔴 **GUARD BẤT ĐỐI XỨNG — rất dễ port nhầm `&&` thành `||`** (`:27578-27581`):
        //      `if (VIN != DBNull.Value)`
        //         `if (strFlagMapVIN != Flag.Active && strFlagEarlyCancel != Flag.Inactive) throw …`
        //    Đọc cho đúng: chỉ **NÉM** khi **cả hai** đồng thời — `FlagMapVIN` **khác "1"** *và*
        //    `FlagEarlyCancel` **khác "0"**. Nghĩa nghiệp vụ: **xe ĐÃ ghép VIN chỉ được TẮT cờ `FlagMapVIN`
        //    khi `FlagEarlyCancel = "0"`**; nếu xe đang ở diện huỷ sớm thì không được tắt.
        //    ⚠️ Hai vế dùng **hằng NGƯỢC NHAU** (`Active` ở vế trái, `Inactive` ở vế phải) — không phải lỗi
        //      gõ. Đổi `&&` thành `||`, hoặc "thống nhất" hai hằng, đều làm sai luật.
        //    Lỗi: `CarCarUpdate02_CarIdMappedVIN_InvalidFlagMapVINorFlagEarlyCancel`, kèm `CarId` + `VINMapped`.
        // 🔴 `TUtils.CUtils.StandardizeFlag` áp cho **cả bốn cờ** (không áp cho `CarCancelRemark`).
        // 🔴 Nguồn `SaveData("Car_Car", …)` **hai lần** — `_dbMain` rồi `_dbWH` (cùng khuôn #B75/#B76/#B77).
        // ✅ `myCar_CheckCar(…, Flag.Active, Flag.Active, "", "", "", "", "", …)` — xe phải **tồn tại và đang
        //    hoạt động**; **năm** tham số kiểm còn lại truyền **chuỗi RỖNG** ⇒ **cố ý KHÔNG kiểm** trạng thái
        //    thanh toán / giao xe / cho-đổi-VIN / VIN-free / đại lý. Đừng "thêm cho chặt".
        // 📌 §12: `CarVinMaster.FlagMapVIN` · `.FlagCarDeliveryOrder` · `.FlagTestCar` · `.MappedVin` (= `Car_Car.VIN`,
        //    VIN ĐÃ GHÉP — nguồn tách `CarId` khoá xe với `VIN` đã ghép; MiniHTC gộp bảng nên phải thêm cột này).
        app.MapPost("/api/cars/{carId}/update-flags", async (
            string carId, CarUpdateFlagsDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var id = (carId ?? "").Trim();
            var car = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN == id);
            // `myCar_CheckCar(…, Active, Active, …)` — tồn tại VÀ đang hoạt động.
            if (car is null) return Results.NotFound(new { error = "Common_InvalidCarId", check = new { CarId = id } });
            if (car.FlagActive != "1")
                return Results.BadRequest(new { error = "Common_InvalidCarIdNotActive", check = new { CarId = id } });

            static string? StdFlag(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
            var flagMapVIN = StdFlag(dto.FlagMapVIN);
            var flagEarlyCancel = StdFlag(dto.FlagEarlyCancel);
            var flagCarDeliveryOrder = StdFlag(dto.FlagCarDeliveryOrder);
            var flagTestCar = StdFlag(dto.FlagTestCar);

            // 🔴 GUARD: chỉ ném khi CẢ HAI — FlagMapVIN khác "1" VÀ FlagEarlyCancel khác "0".
            var mappedVin = car.MappedVin;   // = `Car_Car.VIN` (VIN đã ghép), KHÁC khoá dòng.
            if (!string.IsNullOrWhiteSpace(mappedVin))
            {
                if (flagMapVIN != "1" && flagEarlyCancel != "0")
                    return Results.BadRequest(new
                    {
                        error = "CarCarUpdate02_CarIdMappedVIN_InvalidFlagMapVINorFlagEarlyCancel",
                        check = new { CarId = id, VINMapped = mappedVin },
                        guardNote = "Chi NEM khi CA HAI: FlagMapVIN khac '1' VA FlagEarlyCancel khac '0'. Nghia: xe DA ghep VIN chi duoc TAT co FlagMapVIN khi FlagEarlyCancel = '0'."
                    });
            }

            // `alColumnEffective` của bản 2026: BẢY cột.
            car.CarCancelRemark = dto.CarCancelRemark;
            car.FlagMapVIN = flagMapVIN;
            car.FlagEarlyCancel = flagEarlyCancel;
            car.FlagCarDeliveryOrder = flagCarDeliveryOrder;
            car.FlagTestCar = flagTestCar;
            car.LogLUDateTime = DateTime.Now;
            car.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                carId = id,
                car.CarCancelRemark, car.FlagMapVIN, car.FlagEarlyCancel,
                car.FlagCarDeliveryOrder, car.FlagTestCar, car.LogLUDateTime, car.LogLUBy,
                twinNote = "NAM ban trung ten - DA TRACE: WS goi _New20260409 (:27486); _New20230306 (:27320) cung file la CHET; _New20200805 (Delete.Biz.HTC.WH.My.cs) va CarCarUpdate02/_New20181115 (Delete.BizHTC.Report.cs) la file RAC.",
                versionDiffNote = "Ban 2026 THEM so voi ban 2023: (a) tham so + cot FlagTestCar; (b) LogLUDateTime/LogLUBy - ban 2023 KHONG ghi dau vet gi ca. Vay alColumnEffective la BAY cot, khong phai bon.",
                guardAsymmetryNote = "GUARD BAT DOI XUNG: 'if (VIN != DBNull) { if (strFlagMapVIN != Flag.Active && strFlagEarlyCancel != Flag.Inactive) throw }'. Hai ve dung HANG NGUOC NHAU (Active o ve trai, Inactive o ve phai) - KHONG phai loi go. Doi && thanh ||, hoac 'thong nhat' hai hang, deu lam SAI luat.",
                checkCarNote = "myCar_CheckCar(..., Flag.Active, Flag.Active, '', '', '', '', '', ...) - xe phai ton tai VA dang hoat dong; NAM tham so kiem con lai truyen CHUOI RONG => CO Y KHONG kiem trang thai thanh toan / giao xe / cho-doi-VIN / VIN-free / dai ly. Dung 'them cho chat'.",
                stdFlagNote = "StandardizeFlag ap cho CA BON co; KHONG ap cho CarCancelRemark.",
                twoDbNote = "Nguon SaveData('Car_Car', ...) HAI LAN - _dbMain roi _dbWH (cung khuon #B75/#B76/#B77).",
                vinIdentityNote = "Nguon phan biet Car_Car.CarId (khoa xe) voi Car_Car.VIN (VIN da ghep). MiniHTC gop lam mot bang CarVinMaster khoa theo VIN, nen 'da ghep VIN' doc qua cot rieng - xem MappedVin."
            });
        }).RequireAuthorization();


        // ===== #B81 DUYỆT PACKING LIST HỢP ĐỒNG — `ContractPackingListApproved_New20181115` =====
        // Trace LIVE: `SalesService.cs:14250` → WS `ContractPackingListApproved` (`WSHTC.asmx.cs:8470`) →
        //   **`_biz.ContractPackingListApproved_New20181115`** (`BizHTC.Contract.cs:396`) — **bản DUY NHẤT**,
        //   không có sinh đôi (đã grep toàn `TERP.BizHTC/`, trừ file rác).
        //   3B đo thật, **khớp cả 2 máy**: start=396 md5 `8363086db4bd9adb5e40d376510aee5c`.
        // 🔴 **HAI BẢNG BỊ ĐỔI TRẠNG THÁI, KHÔNG PHẢI MỘT** — cùng một batch SQL:
        //    1) `CT_PackingList.PLStatus = 'F'` (+ `LogLUDateTime` / `LogLUBy`) theo `PackingListNo`.
        //    2) **`HTMV_PDIDtl.PDIStorageStatus = 'F'`** (+ `LogLU*`) cho **MỌI VIN thuộc packing list đó**,
        //       nối qua `HTMV_PDIDtl.VIN = Car_VIN.VIN` rồi `Car_VIN.PackingListNo = CT_PackingList.PackingListNo`.
        //    ⚠️ Bước 2 là **tác dụng phụ sang phân hệ PDI** — port thiếu thì kho PDI **đứng nguyên trạng thái
        //      cũ** trong khi packing list đã duyệt xong, không ai thấy sai cho tới lúc đối soát kho.
        //    ⚠️ Đường nối đi qua **`Car_VIN.PackingListNo`**, KHÔNG phải qua khoá ngoại của `HTMV_PDIDtl`.
        //      Dòng PDI của VIN **không còn trỏ đúng packing list** sẽ **không** được cập nhật.
        // 🔴 **`bCheckDataClosed = true`** trong `myContract_CheckPackingList(…)` — **kỳ dữ liệu ĐÃ CHỐT thì
        //    TỪ CHỐI**. Đây là lời gọi hiếm hoi truyền `true` (các nơi khác trong phiên B đều `false`/không có).
        // 🔴 **KHÔNG có điều kiện trạng thái trước đó**: nguồn `update … set PLStatus = 'F'` **không** kiểm
        //    `PLStatus` hiện tại ⇒ duyệt lại một packing list đã duyệt là **hợp lệ và không đổi gì** (idempotent).
        //    Đừng tự thêm guard "chỉ duyệt khi đang chờ" — sẽ chặt hơn nguồn (`C0-…quinquagesimussextus`).
        // 🔴 **CHỈ GHI `_dbMain`** — hàm này **KHÔNG** ghi `_dbWH`, khác hẳn #B75/#B76/#B77/#B80 vốn ghi cả hai.
        //    Ghi nhận nguyên trạng, không "cho đồng bộ".
        // ✅ RBAC: `myCommon_CheckHTCDirect(…, TConst.Flag.Active)` — bắt buộc FlagDirect.
        // 📌 Từ vựng: `'F'` = `TConst.Stage.Finished` — **thuộc từ vựng nguồn**, không phải trạng thái tự chế.
        app.MapPost("/api/packinglists/{no}/approve-contract", async (
            string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var plNo = (no ?? "").Trim();
            var pl = await db.PackingLists.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.PLNo == plNo);
            if (pl is null)
                return Results.NotFound(new { error = "Contract_InvalidPackingListNo", check = new { PackingListNo = plNo } });

            var now = DateTime.Now;
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";

            // (1) `CT_PackingList.PLStatus = 'F'` — KHÔNG kiểm trạng thái trước đó.
            var plStatusBefore = pl.PLStatus;
            pl.PLStatus = "F";
            pl.LogLUDateTime = now;
            pl.LogLUBy = by;

            // (2) Tác dụng phụ sang PDI: đường nối đi qua `Car_VIN.PackingListNo`.
            var vinsOfPl = (await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId && c.PackingListNo == plNo)
                .Select(c => c.VIN).ToListAsync()).ToHashSet();
            var pdiRows = await db.HtmvPdiDtls
                .Where(d => d.OrgId == t.OrgId && vinsOfPl.Contains(d.VIN)).ToListAsync();
            foreach (var d in pdiRows)
            {
                d.PDIStorageStatus = "F";
                d.LogLUDateTime = now;
                d.LogLUBy = by;
            }

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                packingListNo = plNo,
                plStatusBefore, plStatus = pl.PLStatus,
                vinCount = vinsOfPl.Count,
                pdiDtlUpdated = pdiRows.Count,
                logLUDateTime = now, logLUBy = by,
                cascadeNote = "HAI BANG bi doi trang thai, KHONG PHAI MOT: (1) CT_PackingList.PLStatus='F'; (2) HTMV_PDIDtl.PDIStorageStatus='F' cho MOI VIN thuoc packing list do. Port thieu buoc 2 thi kho PDI DUNG NGUYEN trang thai cu trong khi packing list da duyet xong - khong ai thay sai cho toi luc doi soat kho.",
                joinPathNote = "Duong noi di qua Car_VIN.PackingListNo (HTMV_PDIDtl.VIN = Car_VIN.VIN roi Car_VIN.PackingListNo = CT_PackingList.PackingListNo), KHONG phai qua khoa ngoai cua HTMV_PDIDtl. Dong PDI cua VIN khong con tro dung packing list se KHONG duoc cap nhat.",
                dataClosedNote = "Nguon goi myContract_CheckPackingList(..., bCheckDataClosed = TRUE) - ky du lieu DA CHOT thi TU CHOI. Day la loi goi hiem hoi truyen true. MiniHTC chua co tang 'ky du lieu da chot' => xem dataClosedDebt.",
                dataClosedDebt = "NO: MiniHTC chua co tang khoa ky du lieu (Data Closed) nen guard nay KHONG kiem duoc. Khong bia - chi ghi nhan.",
                idempotentNote = "KHONG co dieu kien trang thai truoc do: nguon 'update ... set PLStatus = F' khong kiem PLStatus hien tai => duyet lai mot packing list da duyet la HOP LE va khong doi gi. Dung tu them guard 'chi duyet khi dang cho' - se chat hon nguon.",
                singleDbNote = "Ham nay CHI ghi _dbMain, KHONG ghi _dbWH - khac han #B75/#B76/#B77/#B80 von ghi ca hai. Ghi nhan nguyen trang, khong 'cho dong bo'.",
                vocabNote = "'F' = TConst.Stage.Finished - THUOC tu vung nguon, khong phai trang thai tu che.",
                rbacNote = "myCommon_CheckHTCDirect(..., TConst.Flag.Active) - bat buoc FlagDirect."
            });
        }).RequireAuthorization();


        // ===== #B82 DUYỆT / HUỶ HÀNG LOẠT ĐỀ NGHỊ HUỶ HỢP ĐỒNG ĐẠI LÝ =====
        //   `Dlr_ContractCancel_ApproveMulti` (`BizHTC.Contract.cs:3615` → `…MultiX` `:3323`)
        //   `Dlr_ContractCancel_CancelMulti`  (`:3991` → `…MultiX` `:3745`)
        //   3B đo thật, **khớp cả 2 máy**: ApproveMultiX start=3323 md5 `6a821f3dd4a185e74103fae0aef5131a`
        //   · CancelMultiX start=3745 md5 `23342c4b781753efe3e6b4523eec35bb`.
        // 🔴 **HAI HÀM GIỐNG NHAU GẦN NHƯ HOÀN TOÀN — KHÁC ĐÚNG MỘT DÒNG**:
        //      duyệt : `drScan["ContractCancelStatus"] = TConst.ContractCancelStatus.**Approved**` ("A")
        //      huỷ   : `drScan["ContractCancelStatus"] = TConst.ContractCancelStatus.**Cancel**`   ("C")
        //    ⚠️ **CẢ HAI đều đóng dấu vào `ApprovedDate` / `ApprovedBy`** — hàm HUỶ **KHÔNG** có cặp
        //      `CancelDate`/`CancelBy` riêng. Nghe phản trực giác nhưng là hành vi THẬT; port thêm cặp
        //      `Cancel*` là **đẻ cột ngoài nguồn**.
        // 🔴 **BOM HẸN GIỜ TỪ VỰNG — guard dùng HẰNG CỦA PHÂN HỆ KHÁC**:
        //      `Dlr_ContractCancel_CheckDB(…, TConst.**TestCarStatus**.Pending, …)`  (`:3390` và `:3846`)
        //    Đáng lẽ phải là `TConst.**ContractCancelStatus**.Pending`. Hiện **chạy đúng** vì cả hai hằng đều
        //    `= "P"` (`Const.Main.DMS40.cs:127` và `:142`), nhưng đây là **liên kết chéo phân hệ**: đổi
        //    `TestCarStatus.Pending` (xe chạy thử) sẽ **âm thầm làm hỏng** duyệt/huỷ hợp đồng đại lý.
        //    Port dùng đúng từ vựng `ContractCancelStatus` và **ghi nhận** ở `vocabTimeBomb`, không tự sửa nguồn.
        // 🔴 **Điều kiện vào**: chỉ phiếu đang **"P"** mới được duyệt/huỷ (`strStatusListToCheck`).
        // 🔴 **CASCADE xuống DÒNG**: `update Dlr_ContractCancelDtl set t.ContractCancelDtlStatus =
        //    **f.ContractCancelStatus**` — trạng thái dòng **bám theo trạng thái phiếu vừa gán**, không phải
        //    một hằng cố định. Port thiếu bước này ⇒ phiếu "A" mà dòng vẫn "P".
        // 🔴 **Đầu vào là BẢNG `Dlr_ContractCancel`** (`MyBuildDBDT_Common` → `#input_Dlr_ContractCancel`),
        //    không phải danh sách phẳng: thiếu bảng ⇒ `…_Input_ContractCancelTblNotFound`; **rỗng** ⇒
        //    `…_Input_ContractCancelTblInvalid`. ⚠️ Khác #B76: ở đây danh sách rỗng **BỊ TỪ CHỐI**.
        // ✅ **RBAC ba tầng, kiểm THEO TỪNG DÒNG** (không phải một lần cho cả lô):
        //    `myCommon_CheckHTCDirect(…, Active)` · `myCommon_CheckDealer(…, Active, Active)` ·
        //    **`myCommon_CheckAccessDealerData(drAbilityOfUser["BUPattern"], md.BUCode)`** — phạm vi BU
        //    **được thực thi thật**, đối chứng lành thứ hai sau #B78.
        // 🔴 Ghi **cả `_dbMain` và `_dbWH`** (hai lần `MyBuildDBDT_Common` + hai lần update).
        app.MapPost("/api/dlrcontractcancels/approve-multi", async (
            List<string> contractCNos, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? buPattern, string? enforceBuScope) =>
            await DlrContractCancelSetStatusMulti(contractCNos, "A", db, t, user, buPattern, enforceBuScope))
            .RequireAuthorization();


        app.MapPost("/api/dlrcontractcancels/cancel-multi", async (
            List<string> contractCNos, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? buPattern, string? enforceBuScope) =>
            await DlrContractCancelSetStatusMulti(contractCNos, "C", db, t, user, buPattern, enforceBuScope))
            .RequireAuthorization();


        // ===== #B83 LƯU / XOÁ ĐẦU HỢP ĐỒNG ĐẠI LÝ — `Dlr_ContractDetail_Save_New20230306` =====
        // Trace LIVE: WS `Dlr_ContractDetail_Save` (`WSHTC.asmx.cs:37150`) →
        //   **`_biz.Dlr_ContractDetail_Save_New20230306`** (`BizHTC.Contract.cs:9003`).
        //   🔴 Sinh đôi: cùng file còn `…_New20190617` — WS **chỉ gọi bản 2023** ⇒ bản 2019 **CHẾT**.
        //   3B đo thật, **khớp cả 2 máy**: start=9003 md5 `e27972c7b2659c4b627314345a81cdb7`.
        // ⚠️ **KHÔNG phải cùng nghiệp vụ với `POST /api/dlrcontracts` đã có** (#130 — tạo hợp đồng từ
        //    `DealerSalesDealCreate_SellToDealer_New20230306`). Hàm này là **UPSERT + XOÁ theo `DlrContractNo`**
        //    kèm **đếm phiên bản**, WS riêng ⇒ route riêng.
        // 🔴 **XOÁ CÁI KHÔNG TỒN TẠI = THÀNH CÔNG**, không phải lỗi: nguồn `if (Rows.Count < 1) { if (bIsDelete)
        //    goto MyCodeLabel_Done; }` (`:9118-9121`) — nhảy thẳng tới nhánh **Thành công**. Port trả 200.
        // 🔴 **BỘ ĐẾM PHIÊN BẢN — bốn cột đi cùng nhau**:
        //    · **Thêm mới**: `VersionDTimeOld = null` · `VersionDTimeCurr = now` · **`VersionCount = 1`**
        //    · **Sửa**:      `VersionDTimeOld` = **`VersionDTimeCurr` CŨ trong DB** · `VersionDTimeCurr = now`
        //                    · `VersionCount` = **giá trị cũ + 1** · `VersionUpdateBy` = người sửa.
        //    ⇒ `VersionCount` **đếm từ 1**, không phải 0; và `VersionDTimeOld` là **mốc của lần trước**,
        //      không phải "ngày tạo". Port bỏ qua một trong bốn cột là mất khả năng dựng lại lịch sử.
        // 🔴 **`CreatedDate`/`CreatedBy` LẤY LẠI TỪ BẢN GHI CŨ khi sửa** (`:9150-9151`), chỉ rơi về
        //    `now`/người-đang-thao-tác khi **rỗng** (`:9160-9161`). Port gán thẳng `DateTime.Now` là **xoá
        //    dấu vết tạo** của hợp đồng cũ.
        // 🔴 **`FlagDealFinish` bị ĐẶT LẠI `Flag.Inactive` ("0") ở MỌI lần lưu** — kể cả khi SỬA
        //    (`:9330`). Nghĩa: **sửa một hợp đồng đã chốt giao dịch sẽ mở chốt lại**. Hành vi THẬT,
        //    không phải thiếu sót; ghi rõ ở `flagDealFinishResetNote`.
        //    Cùng khối: `FlagActive` luôn gán `Active` ("1").
        // 🔴 **`BankCode` rỗng ⇒ ĐỔI THÀNH `null`** trước khi ghi (`:9272-9275`) — chuỗi rỗng và NULL là hai
        //    giá trị KHÁC nhau ở tầng dưới; port giữ `""` sẽ làm lệch mọi `is null` sau này.
        // 🔴 **GUARD chéo đại lý — HAI trục RBAC KHÁC NHAU, đừng gộp**:
        //    · `myCommon_CheckUpdateDealerData(drAbilityOfUser["**DealerCode**"], …)` — chú thích nguồn:
        //      *"Đại lý không được sửa/xóa chéo nhau"*. Trục này theo **MÃ ĐẠI LÝ của người dùng**,
        //      **KHÔNG** phải `BUPattern` như #B78/#B82.
        //    · `Dlr_ContractDetail_Save_CustomerBelongToAnotherDealer` — khách hàng (`DLS_DealerCustomer`)
        //      phải thuộc **đúng đại lý** đang lưu; người giao dịch (`DLS_DealerTransactor`) phải tồn tại.
        // 🔴 Ghi **cả `_dbMain` và `_dbWH`** (hai lần `MyBuildDBDT_Common`, và chỉ dựng khi **không** xoá).
        app.MapPost("/api/dlrcontracts/{no}/save-header", async (
            string no, DlrContractHeaderSaveDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? dealerCodeOfUser) =>
        {
            var ctrNo = (no ?? "").Trim();
            var isDelete = (dto.FlagIsDelete ?? "").Trim().ToUpperInvariant() is "Y" or "1";
            var now = DateTime.Now;
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";

            var cur = await db.DlrContracts.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DlrContractNo == ctrNo);

            // 🔴 Xoá cái KHÔNG tồn tại = THÀNH CÔNG (goto MyCodeLabel_Done).
            if (cur is null && isDelete)
                return Results.Ok(new
                {
                    dlrContractNo = ctrNo, deleted = 0,
                    deleteMissingNote = "Xoa cai KHONG ton tai = THANH CONG, khong phai loi: nguon 'if (Rows.Count < 1) { if (bIsDelete) goto MyCodeLabel_Done; }' nhay thang toi nhanh Thanh cong."
                });

            var dealerCode = (dto.DealerCode ?? cur?.DealerCode ?? "").Trim().ToUpperInvariant();

            // Đã tồn tại ⇒ kiểm chéo đại lý theo MÃ ĐẠI LÝ của người dùng (KHÔNG phải BUPattern).
            if (cur is not null)
            {
                var dl = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == cur.DealerCode);
                if (dl is null || dl.FlagActive != "1")
                    return Results.BadRequest(new { error = "Common_InvalidDealerCode", check = new { cur.DealerCode } });
                var userDealer = (dealerCodeOfUser ?? "").Trim().ToUpperInvariant();
                if (userDealer.Length > 0 && !string.Equals(userDealer, cur.DealerCode, StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new
                    {
                        error = "Common_UpdateDealerDataDenied",
                        check = new { DealerOfUser = userDealer, DealerNeedToUpdate = cur.DealerCode },
                        note = "myCommon_CheckUpdateDealerData(drAbilityOfUser['DealerCode'], ...) - 'Dai ly khong duoc sua/xoa cheo nhau'. Truc nay theo MA DAI LY cua nguoi dung, KHONG phai BUPattern."
                    });
            }

            if (isDelete)
            {
                var dtlsDel = await db.DlrContractDetails.Where(d => d.OrgId == t.OrgId && d.DlrContractNo == ctrNo).ToListAsync();
                db.DlrContractDetails.RemoveRange(dtlsDel);
                db.DlrContracts.Remove(cur!);
                await db.SaveChangesAsync();
                return Results.Ok(new { dlrContractNo = ctrNo, deleted = 1, deletedLines = dtlsDel.Count });
            }

            // ---- Kiểm khách hàng / người giao dịch thuộc đúng đại lý.
            var custCode = (dto.CustomerCode ?? "").Trim().ToUpperInvariant();
            if (custCode.Length > 0)
            {
                var link = await db.DealerCustomers
                    .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CustomerCode == custCode);
                if (link is null)
                    return Results.BadRequest(new { error = "Common_InvalidCustomerCode", check = new { CustomerCode = custCode } });
                if (!string.Equals(link.DealerCode ?? "", dealerCode, StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new
                    {
                        error = "Dlr_ContractDetail_Save_CustomerBelongToAnotherDealer",
                        check = new { strCustomerCode = custCode, DealerCodeNotMatch = link.DealerCode }
                    });
            }

            // ---- Bộ đếm phiên bản: BỐN cột đi cùng nhau.
            DateTime? versionOld; DateTime versionCurr = now; int versionCount; string versionBy = by;
            DateTime createdAt; string? createdBy;
            if (cur is null)
            {
                versionOld = null; versionCount = 1;            // 🔴 đếm từ 1, không phải 0
                createdAt = now; createdBy = by;
                cur = new DlrContract { OrgId = t.OrgId, DlrContractNo = ctrNo };
                db.DlrContracts.Add(cur);
            }
            else
            {
                versionOld = cur.VersionDTimeCurr;              // 🔴 mốc của LẦN TRƯỚC, không phải ngày tạo
                versionCount = cur.VersionCount + 1;
                // 🔴 Giữ dấu vết TẠO của bản ghi cũ; chỉ rơi về now/by khi RỖNG.
                createdAt = cur.CreatedAt == default ? now : cur.CreatedAt;
                createdBy = string.IsNullOrWhiteSpace(cur.CreatedBy) ? by : cur.CreatedBy;
            }

            cur.ContractDate = dto.ContractDate ?? cur.ContractDate;
            cur.CustomerCode = custCode;
            cur.TransactorCode = string.IsNullOrWhiteSpace(dto.TransactorCode) ? null : dto.TransactorCode.Trim();
            cur.DealerCode = dealerCode;
            cur.DealerCodeBuyer = string.IsNullOrWhiteSpace(dto.DealerCodeBuyer) ? null : dto.DealerCodeBuyer.Trim().ToUpperInvariant();
            cur.DlrContractNoUser = (dto.DlrContractNoUser ?? "").Trim();
            cur.SalesType = (dto.SalesType ?? "").Trim();
            cur.SalesManCode = (dto.SMCode ?? "").Trim();       // nguồn: `SMCode`
            // 🔴 BankCode rỗng ⇒ NULL (chuỗi rỗng và NULL là hai giá trị KHÁC nhau ở tầng dưới).
            cur.BankCode = string.IsNullOrEmpty((dto.BankCode ?? "").Trim()) ? null : dto.BankCode!.Trim();
            cur.CreatedAt = createdAt; cur.CreatedBy = createdBy;
            cur.VersionDTimeOld = versionOld; cur.VersionDTimeCurr = versionCurr;
            cur.VersionCount = versionCount; cur.VersionUpdateBy = versionBy;
            // 🔴 ĐẶT LẠI ở MỌI lần lưu — kể cả khi SỬA.
            cur.FlagDealFinish = "0";
            cur.FlagActive = "1";
            cur.LogLUDateTime = now; cur.LogLUBy = by;

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                dlrContractNo = ctrNo,
                mode = versionCount == 1 ? "Insert" : "Update",
                cur.VersionDTimeOld, cur.VersionDTimeCurr, cur.VersionCount, cur.VersionUpdateBy,
                cur.CreatedAt, cur.CreatedBy, cur.FlagDealFinish, cur.FlagActive, cur.BankCode,
                twinNote = "Sinh doi: cung file con Dlr_ContractDetail_Save_New20190617; WS (WSHTC.asmx.cs:37216) CHI goi ban _New20230306 => ban 2019 CHET.",
                notSameAsCreateNote = "KHONG cung nghiep vu voi POST /api/dlrcontracts da co (#130 - tao hop dong tu DealerSalesDealCreate_SellToDealer_New20230306). Ham nay la UPSERT + XOA theo DlrContractNo kem dem phien ban, WS rieng => route rieng.",
                deleteMissingNote = "Xoa cai KHONG ton tai = THANH CONG (goto MyCodeLabel_Done), khong phai loi.",
                versionRuleNote = "BON cot phien ban di cung nhau. Them moi: VersionDTimeOld=null, VersionDTimeCurr=now, VersionCount=1 (DEM TU 1, khong phai 0). Sua: VersionDTimeOld = VersionDTimeCurr CU TRONG DB (moc cua LAN TRUOC, khong phai ngay tao), VersionDTimeCurr=now, VersionCount = gia tri cu + 1, VersionUpdateBy = nguoi sua. Bo qua mot trong bon cot la mat kha nang dung lai lich su.",
                createdTraceNote = "CreatedDate/CreatedBy LAY LAI TU BAN GHI CU khi sua, chi roi ve now/nguoi-dang-thao-tac khi RONG. Port gan thang DateTime.Now la XOA DAU VET TAO cua hop dong cu.",
                flagDealFinishResetNote = "FlagDealFinish bi DAT LAI Flag.Inactive ('0') o MOI lan luu - KE CA khi SUA => sua mot hop dong da chot giao dich se MO CHOT LAI. Hanh vi THAT, khong phai thieu sot.",
                bankCodeNullNote = "BankCode rong => DOI THANH null truoc khi ghi. Chuoi rong va NULL la hai gia tri KHAC nhau o tang duoi; giu '' se lam lech moi 'is null' sau nay.",
                rbacAxisNote = "HAI TRUC RBAC KHAC NHAU, dung gop: (1) myCommon_CheckUpdateDealerData(drAbilityOfUser['DealerCode'], ...) - 'Dai ly khong duoc sua/xoa cheo nhau', theo MA DAI LY cua nguoi dung, KHONG phai BUPattern nhu #B78/#B82; (2) khach hang (DLS_DealerCustomer) phai thuoc DUNG dai ly dang luu, nguoi giao dich (DLS_DealerTransactor) phai ton tai.",
                twoDbNote = "Nguon ghi CA _dbMain va _dbWH (hai lan MyBuildDBDT_Common, va CHI dung khi KHONG xoa)."
            });
        }).RequireAuthorization();


        // ===== #B84 KÊNH iDEALER (ứng dụng đại lý) — HAI ĐIỂM VÀO TRA DANH MỤC =====
        //   `iDealer_MstDataCarModel_Get_New20190215` (`BizHTC.IDealer.cs:22`,  WS `:57078`)
        //   `iDealer_Mst_CarDrvTest_Get_New20190215`  (`BizHTC.IDealer.cs:146`, WS `:57160`)
        //   3B đo thật, **khớp cả 2 máy**: `22/0ca93e4adb9bc66f45dd3987107a3f6d` ·
        //   `146/6332a5c20627d2853ef9ebeefdab0f6b`.
        // 🔴 **CẢ HAI CHỈ LÀ VỎ** — gọi thẳng **cùng hàm `*_GetX` mà màn hình NỘI BỘ đang dùng**:
        //      `Mst_CarModel_GetX`     (`Biz.HTC.WH.cs:1432`)
        //      `Mst_CarDrvTest_GetX`   (`Biz.HTC.WH.cs:185081`)
        //    ⇒ **kênh ĐỐI TÁC dùng lại nguyên truy vấn nội bộ**, kể cả tham số lọc tự do
        //      `strFt_WhereClause` (ghép thẳng vào `where` qua `zzzzClauseWhere_strFilterWhereClause`).
        //      Port **KHÔNG** nhận where-clause thô từ client; chỉ mở các tham số lọc có tên.
        // 🔴🔴 **LỖ HỔNG RBAC — BIẾN THỂ THỨ TƯ, NẶNG NHẤT TỪ ĐẦU PHIÊN: THAY BẰNG HẰNG CỨNG.**
        //    Trong `Mst_CarDrvTest_GetX` (`Biz.HTC.WH.cs:185084-185102`):
        //      `//alParamsCoupleSql.AddRange(… "@strBUPatternOfUser", drAbilityOfUser["BUPattern"]);` ← COMMENT
        //      `alParamsCoupleSql.AddRange(new object[] { "@strBUPatternOfUser", **"HTC%"** });`        ← ĐANG CHẠY
        //      `ON md.DealerCode = mcdt.DealerCode AND (md.BUCode like (**'HTC%'**))--@strBUPatternOfUser)`
        //    ⇒ phạm vi BU **bị đóng cứng `'HTC%'`**, quyền thật của người dùng bị comment **HAI LẦN**
        //      (một ở chỗ bind, một ngay trong mệnh đề `on`). Hệ quả **hai chiều**:
        //        · người dùng thuộc BU khác **không thấy gì** (dữ liệu của họ bị chặn); và
        //        · dữ liệu nhóm **HTC bị lộ cho MỌI người gọi**, kể cả qua **kênh đối tác iDealer**.
        //    Bốn biến thể đã ghi nhận: `left join` mang điều kiện (#B45) · khai mà không dùng
        //    (#B46/#B47/#B50/#B52/#B53) · comment trong `on` (#B70) · **thay bằng hằng cứng (#B84)**.
        //    Đối chứng LÀNH: #B78, #B82. 📌 **Ưu tiên cao trong hồ sơ gửi nghiệp vụ/bảo mật** vì chạm kênh ngoài.
        //    Port **giữ đúng nguồn** (mặc định `HTC%`) nhưng cho truyền `buPattern` và trả `buPatternApplied`
        //    + `buPatternHardcoded` để đo; **không tự bịt**.
        // ✅ `Mst_CarModel_GetX` thì **không có RBAC nào cả** — danh mục model là dữ liệu chung; đây là
        //    thiết kế, không phải điều kiện bị bỏ quên (phân biệt theo `C0-…quinquagesimus`).
        // 🔴 **Phân trang theo khuôn chung**: `identity(bigint, 0, 1) MyIdxSeq` trên bảng nháp, rồi
        //    `select Count(0) MyCount` **TRƯỚC** khi cắt trang ⇒ `myCount` là **tổng toàn bộ**, không phải
        //    số dòng của trang. Port giữ đúng thứ tự này.
        app.MapGet("/api/idealer/carmodels", async (
            AppDbContext db, ITenantContext t, int? recordStart, int? recordCount, string? modelCode, string? modelName) =>
        {
            var start = Math.Max(0, recordStart ?? 0);
            var count = Math.Clamp(recordCount ?? 200, 1, 1000);
            var q = db.CarModelStds.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(modelCode)) q = q.Where(m => m.ModelCode.Contains(modelCode.Trim()));
            if (!string.IsNullOrWhiteSpace(modelName)) q = q.Where(m => m.ModelName != null && m.ModelName.Contains(modelName.Trim()));
            var all = await q.OrderBy(m => m.ModelCode).AsNoTracking().ToListAsync();
            var myCount = all.Count;                       // `MyCount` đếm TRƯỚC khi cắt trang
            var items = all.Skip(start).Take(count).Select(m => new
            {
                mcmModelCode = m.ModelCode, mcmModelName = m.ModelName,
                mcmFlagActive = m.FlagActive, mcmFlagBusinessPlan = m.FlagBusinessPlan
            }).ToList();
            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                wrapperNote = "iDealer_MstDataCarModel_Get_New20190215 CHI LA VO, goi thang Mst_CarModel_GetX (Biz.HTC.WH.cs:1432) - dung CHUNG ham voi man hinh noi bo.",
                rbacNote = "Mst_CarModel_GetX KHONG co RBAC nao ca - danh muc model la du lieu chung. Day la THIET KE, khong phai dieu kien bi bo quen (phan biet theo C0-...quinquagesimus).",
                whereClauseNote = "Nguon nhan strFt_WhereClause ghep THANG vao 'where' qua zzzzClauseWhere_strFilterWhereClause. Port KHONG nhan where-clause tho tu client; chi mo cac tham so loc co ten.",
                pagingNote = "Khuon chung: identity(bigint,0,1) MyIdxSeq tren bang nhap, roi 'select Count(0) MyCount' TRUOC khi cat trang => myCount la TONG TOAN BO, khong phai so dong cua trang."
            });
        }).RequireAuthorization();


        app.MapGet("/api/idealer/cardrivetests", async (
            AppDbContext db, ITenantContext t, int? recordStart, int? recordCount,
            string? dealerCode, string? modelCode, string? buPattern) =>
        {
            var start = Math.Max(0, recordStart ?? 0);
            var count = Math.Clamp(recordCount ?? 200, 1, 1000);
            // 🔴 Nguồn ĐÓNG CỨNG 'HTC%'. Giữ đúng nguồn làm mặc định, cho phép truyền để ĐO.
            var hardcoded = "HTC%";
            var applied = string.IsNullOrWhiteSpace(buPattern) ? hardcoded : buPattern.Trim();
            var prefix = applied.TrimEnd('%').ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode }).ToListAsync();
            // `inner join Mst_Dealer … AND (md.BUCode like 'HTC%')` — inner join nên đại lý ngoài mẫu BỊ LOẠI.
            var inScope = dealers.Where(d => (d.BUCode ?? "").ToUpperInvariant().StartsWith(prefix))
                .Select(d => d.DealerCode).ToHashSet();

            var q = db.CarDriverTests.Where(x => x.OrgId == t.OrgId);
            var all = await q.AsNoTracking().ToListAsync();
            var beforeScope = all.Count;
            all = all.Where(x => x.DealerCode != null && inScope.Contains(x.DealerCode)).ToList();
            var droppedOutOfBuPattern = beforeScope - all.Count;

            if (!string.IsNullOrWhiteSpace(dealerCode))
                all = all.Where(x => (x.DealerCode ?? "").ToUpperInvariant() == dealerCode.Trim().ToUpperInvariant()).ToList();
            if (!string.IsNullOrWhiteSpace(modelCode))
                all = all.Where(x => (x.ModelCode ?? "").ToUpperInvariant() == modelCode.Trim().ToUpperInvariant()).ToList();

            var myCount = all.Count;                       // `MyCount` đếm TRƯỚC khi cắt trang
            var items = all.OrderBy(x => x.DealerCode).ThenBy(x => x.DrvTestVIN ?? "", StringComparer.Ordinal)
                .Skip(start).Take(count).Select(x => new
                {
                    mcdtDealerCode = x.DealerCode,
                    mdDealerName = dealers.FirstOrDefault(d => d.DealerCode == x.DealerCode)?.DealerName,
                    mcdtVIN = x.DrvTestVIN, mcdtPlateNo = x.DrvTestPlateNo, mcdtEngineNo = x.DrvTestEngineNo,
                    mcdtModelCode = x.ModelCode, mcdtSpecCode = x.SpecCode, mcdtColorCode = x.ColorCode,
                    mcdtFlagActive = x.FlagActive
                }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                buPatternApplied = applied,
                buPatternHardcoded = hardcoded,
                droppedOutOfBuPattern,
                rbacHoleVariant4 = "LO HONG RBAC - BIEN THE THU TU, NANG NHAT: THAY BANG HANG CUNG. Trong Mst_CarDrvTest_GetX (Biz.HTC.WH.cs:185084-185102): dong bind '@strBUPatternOfUser = drAbilityOfUser[BUPattern]' BI COMMENT, dong DANG CHAY bind hang 'HTC%'; va ngay trong menh de 'on' cung la (md.BUCode like ('HTC%'))--@strBUPatternOfUser). Quyen that cua nguoi dung bi comment HAI LAN.",
                rbacImpact = "He qua HAI CHIEU: (a) nguoi dung thuoc BU khac KHONG THAY GI - du lieu cua ho bi chan; (b) du lieu nhom HTC BI LO CHO MOI NGUOI GOI, ke ca qua KENH DOI TAC iDealer. Uu tien cao trong ho so gui nghiep vu/bao mat vi cham kenh ngoai.",
                rbacVariantsSoFar = "Bon bien the: left join mang dieu kien (#B45) | khai ma khong dung (#B46/#B47/#B50/#B52/#B53) | comment trong 'on' (#B70) | THAY BANG HANG CUNG (#B84). Doi chung LANH: #B78, #B82.",
                wrapperNote = "iDealer_Mst_CarDrvTest_Get_New20190215 CHI LA VO, goi thang Mst_CarDrvTest_GetX (Biz.HTC.WH.cs:185081) - KENH DOI TAC DUNG LAI NGUYEN TRUY VAN NOI BO.",
                whereClauseNote = "Nguon nhan strFt_WhereClause ghep THANG vao 'where'. Port KHONG nhan where-clause tho tu client.",
                pagingNote = "MyCount dem TRUOC khi cat trang => tong toan bo, khong phai so dong cua trang."
            });
        }).RequireAuthorization();


        // ===== #B86 TỰ SINH CÔNG VĂN GIA HẠN BẢO LÃNH — `Pmt_GrtClaimExt_GenAutoX_New20201210` =====
        // Trace LIVE: WS `Pmt_GrtClaimExt_GenAuto` (`WSHTC.asmx.cs:82383`) →
        //   `_biz.Pmt_GrtClaimExt_GenAuto_New20201210` (`Biz.HTC.PaymentGrtExt.cs:3072`) →
        //   **`Pmt_GrtClaimExt_GenAutoX_New20201210`** (`:2774`).
        //   ⚠️ Ngay tại lời gọi WS còn dấu vết bản cũ bị comment: `…_New20201210(//…_New20200522(` ⇒ bản
        //     `_New20200522` **CHẾT**. 3B đo thật, **khớp cả 2 máy**: start=2774 md5 `f999e20e3047024e762262d27e5b4da0`.
        // 🔴 **GOM NHÓM THEO CẶP `(DealerCode, BankCode)`** — `select distinct t.DealerCode, t.BankCode`
        //    (`:2933-2938`) rồi lặp từng cặp. ⇒ **một công văn cho MỖI cặp (đại lý, ngân hàng)**:
        //      · KHÔNG phải một công văn cho cả lô xe;
        //      · KHÔNG phải một công văn cho mỗi xe.
        //    Port gom sai khoá là **sinh sai số lượng công văn** — lỗi không lộ ra ở bất kỳ guard nào.
        // 🔴 **Số công văn sinh THEO ĐẠI LÝ**: `SequenceGetForGrtClaimExtNo(…, TConst.SequenceTypeDMS
        //    .GrtClaimExtNo, **strDealerCode**, …)` — tham số áp chót là **mã đại lý** ⇒ dãy số **riêng cho
        //    từng đại lý**, không phải một dãy toàn cục.
        //    ⚠️ Ngay trên đó, hai cách sinh cũ **bị comment**: `Seq_Common_MyGet(…)` và
        //      `string.Format("{0}{1}{2}", yyMM, "GRTCEXTNO", …)`. Port theo dòng ACTIVE.
        // 🔴 **TÁI DÙNG CHÍNH HÀM LƯU THỦ CÔNG**: mỗi nhóm gọi `Pmt_GrtClaimExt_SaveX_New20201210(…,
        //    objFlagIsDelete = "0", …)` với danh sách xe **của riêng nhóm đó** (`where DealerCode = @… and
        //    BankCode = @…`). ⇒ tự sinh **không có đường ghi riêng**; mọi guard của luồng thủ công vẫn áp dụng.
        // 🔴 **`NumberOfGuaranteeExt` / `Remark` / `FlagisHTC` là THAM SỐ CẤP LÔ**, truyền thẳng xuống mọi
        //    nhóm — **mặc dù bảng đầu vào CÓ cột `NumberOfGuaranteeExt` riêng cho từng xe**
        //    (`MyBuildDBDT_Common` mang nó vào `#input_Car_Car`, `:2890`). Cột theo dòng **bị tham số cấp lô
        //    ghi đè**. Đây là bất nhất CÓ THẬT của nguồn — port giữ nguyên, ghi ở `perRowVsBatchNote`.
        // 🔴 **DÒNG ACTIVE vs COMMENT — cả khối kiểm bảo lãnh BỊ TẮT**: trong `#input_Car_Car_Full`, ba
        //    `left join` **bị comment** (`Pmt_GuaranteeDetail` + điều kiện `GuaranteeDetailStatus not in
        //    ('R','C')`, `Pmt_Guarantee` + `GuaranteeStatus not in ('R','C')`, và `Mst_CarInvoice`)
        //    (`:2921-2932`). Dòng đang chạy chỉ còn `left join Car_VIN` rồi `left join Car_Car`.
        //    ⇒ **tự sinh KHÔNG kiểm trạng thái bảo lãnh**: xe có bảo lãnh đã huỷ/từ chối vẫn được gom vào.
        //    Hành vi THẬT; **không tự thêm điều kiện**, chỉ đo và báo.
        // 🔴 Đầu vào là **BẢNG `Car_Car`**: thiếu ⇒ `…_Input_Car_CarTblNotFound`; **rỗng ⇒ BỊ TỪ CHỐI**
        //    (`…_Input_Car_CarTblInvalid`) — cùng khuôn #B82, khác #B76.
        // ĐÃ TRẢ NỢ: `GrtClaimExt.BankCode` đã được bổ sung trên entity và Seeder (§12), lưu trực tiếp nửa khoá gom nhóm ngân hàng trên header công văn sinh tự động.
        app.MapPost("/api/grtclaimexts/gen-auto", async (
            GrtClaimExtGenAutoDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Cars is null)
                return Results.BadRequest(new { error = "Pmt_GrtClaimExt_GenAuto_Input_Car_CarTblNotFound" });
            var rows = dto.Cars.Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "Pmt_GrtClaimExt_GenAuto_Input_Car_CarTblInvalid" });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            // `#input_Car_Car_Full`: dòng ACTIVE chỉ `left join Car_VIN` rồi `left join Car_Car`
            // (khối kiểm bảo lãnh đã bị comment ở nguồn).
            var vins = rows.Select(r => (r.VIN ?? "").Trim().ToUpperInvariant()).ToHashSet();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN))
                .Select(c => new { c.VIN, c.DealerCode }).ToListAsync();
            var dealerByVin = cars.ToDictionary(c => c.VIN, c => c.DealerCode);
            var noCarRow = rows.Count(r => !dealerByVin.ContainsKey((r.VIN ?? "").Trim().ToUpperInvariant()));

            // 🔴 Gom nhóm theo CẶP (DealerCode, BankCode) — `select distinct`.
            var enriched = rows.Select(r =>
            {
                var vin = (r.VIN ?? "").Trim().ToUpperInvariant();
                dealerByVin.TryGetValue(vin, out var dcFromCar);
                return new
                {
                    VIN = vin,
                    CarId = (r.CarId ?? "").Trim(),
                    DealerCode = (string.IsNullOrWhiteSpace(r.DealerCode) ? dcFromCar : r.DealerCode.Trim().ToUpperInvariant()) ?? "",
                    BankCode = (r.BankCode ?? "").Trim().ToUpperInvariant(),
                    GuaranteeNo = (r.GuaranteeNo ?? "").Trim()
                };
            }).ToList();

            var groups = enriched.GroupBy(x => (x.DealerCode, x.BankCode))
                .OrderBy(g => g.Key.DealerCode, StringComparer.Ordinal)
                .ThenBy(g => g.Key.BankCode, StringComparer.Ordinal).ToList();

            var created = new List<object>();
            foreach (var g in groups)
            {
                // 🔴 Dãy số RIÊNG theo đại lý (tham số áp chót của SequenceGetForGrtClaimExtNo là DealerCode).
                var seqPrefix = $"{now:yyMM}GRTCEXT{g.Key.DealerCode}";
                var used = await db.GrtClaimExts
                    .Where(x => x.OrgId == t.OrgId && x.GrtClaimExtNo.StartsWith(seqPrefix)).CountAsync();
                var no = $"{seqPrefix}{(used + 1):D4}";

                var head = new GrtClaimExt
                {
                    OrgId = t.OrgId,
                    GrtClaimExtNo = no,
                    DealerCode = g.Key.DealerCode,
                    BankCode = g.Key.BankCode,
                    // 🔴 Tham số CẤP LÔ ghi đè cột theo dòng.
                    NumberOfGuaranteeExt = dto.NumberOfGuaranteeExt <= 0 ? 1 : dto.NumberOfGuaranteeExt,
                    TotalCarNoStart = g.Count(),
                    SignStatus = "P",
                    Remark = dto.Remark,
                    CreatedBy = by,
                    LogLUDateTime = now, LogLUBy = by
                };
                db.GrtClaimExts.Add(head);
                await db.SaveChangesAsync();

                foreach (var c in g)
                    db.GrtClaimExtCars.Add(new GrtClaimExtCar
                    {
                        OrgId = t.OrgId, GrtClaimExtId = head.Id,
                        CarId = c.CarId, VIN = c.VIN, GuaranteeNo = c.GuaranteeNo,
                        SignStatusDtl = "P", LogLUDateTime = now, LogLUBy = by
                    });
                await db.SaveChangesAsync();

                created.Add(new { grtClaimExtNo = no, dealerCode = g.Key.DealerCode, bankCode = g.Key.BankCode, carCount = g.Count() });
            }

            return Results.Ok(new
            {
                inputCars = rows.Count,
                groupCount = groups.Count,
                created,
                noCarRow,
                numberOfGuaranteeExt = dto.NumberOfGuaranteeExt,
                remark = dto.Remark,
                flagIsHTC = dto.FlagisHTC,
                groupingNote = "GOM NHOM THEO CAP (DealerCode, BankCode) - 'select distinct t.DealerCode, t.BankCode' roi lap tung cap => MOT cong van cho MOI cap (dai ly, ngan hang). KHONG phai mot cong van cho ca lo, cung KHONG phai mot cong van moi xe. Gom sai khoa la SINH SAI SO LUONG cong van - loi khong lo ra o bat ky guard nao.",
                sequenceNote = "So cong van sinh THEO DAI LY: SequenceGetForGrtClaimExtNo(..., SequenceTypeDMS.GrtClaimExtNo, strDealerCode, ...) - tham so ap chot la MA DAI LY => day so RIENG cho tung dai ly, khong phai mot day toan cuc. Hai cach sinh cu (Seq_Common_MyGet va string.Format yyMM+GRTCEXTNO) DA BI COMMENT.",
                reuseSaveNote = "TAI DUNG CHINH HAM LUU THU CONG: moi nhom goi Pmt_GrtClaimExt_SaveX_New20201210(..., objFlagIsDelete='0', ...) voi danh sach xe CUA RIENG NHOM DO. Tu sinh KHONG co duong ghi rieng; moi guard cua luong thu cong van ap dung.",
                perRowVsBatchNote = "NumberOfGuaranteeExt / Remark / FlagisHTC la THAM SO CAP LO, truyen thang xuong moi nhom - MAC DU bang dau vao CO cot NumberOfGuaranteeExt rieng cho tung xe (MyBuildDBDT_Common mang no vao #input_Car_Car). Cot theo dong BI THAM SO CAP LO GHI DE. Bat nhat CO THAT cua nguon - port giu nguyen.",
                guaranteeCheckDisabledNote = "DONG ACTIVE vs COMMENT: trong #input_Car_Car_Full, BA left join BI COMMENT - Pmt_GuaranteeDetail (+ GuaranteeDetailStatus not in ('R','C')), Pmt_Guarantee (+ GuaranteeStatus not in ('R','C')) va Mst_CarInvoice. Dong dang chay chi con left join Car_VIN roi left join Car_Car => TU SINH KHONG KIEM TRANG THAI BAO LANH: xe co bao lanh da huy/tu choi VAN duoc gom vao. Hanh vi THAT; KHONG tu them dieu kien.",
                emptyInputNote = "Dau vao la BANG Car_Car: thieu => Input_Car_CarTblNotFound; RONG => BI TU CHOI (Input_Car_CarTblInvalid). Cung khuon #B82, khac #B76.",
                deadVersionNote = "Ngay tai loi goi WS con dau vet ban cu bi comment: '_New20201210(//_New20200522(' => ban _New20200522 CHET.",
                bankCodeDebt = "ĐÃ TRẢ NỢ 1:1: GrtClaimExt.BankCode đã được bổ sung trên entity và Seeder (§12), lưu trực tiếp nửa khoá gom nhóm ngân hàng trên header công văn sinh tự động."
            });
        }).RequireAuthorization();


        // ===== #B87 KIỂM TRƯỚC KHI SỬA DANH MỤC SPEC — `Mst_CarSpecUpdateCheck_New20181115` =====
        // Trace LIVE: WS `Mst_CarSpecUpdateCheck` (`WSHTC.asmx.cs:34841`) →
        //   **`_biz.Mst_CarSpecUpdateCheck_New20181115`** (`BizHTC.Car.Profile.cs:507`) — **bản DUY NHẤT**
        //   trong file (file chỉ có đúng một hàm `public DataSet`).
        //   3B đo thật, **khớp cả 2 máy**: start=507 md5 `6a67e7a8456429012fc1507795a34145`.
        // ⚠️ **CHỈ KIỂM, KHÔNG GHI** — hàm không có `SaveData`/`update` nào; nó là **cổng chặn chạy TRƯỚC**
        //    lệnh sửa spec. Port là endpoint `.../check`, **không** đụng dữ liệu.
        // 🔴 **GUARD LÕI CÓ ĐIỀU KIỆN KÉP — rất dễ port thành một vế**:
        //      `if (FlagInvoiceFactory_MỚI != FlagInvoiceFactory_CŨ)`
        //         `if (đã có VIN dùng SpecCode này) → throw …_VINExist`
        //    ⇒ **chỉ chặn khi ĐỔI cờ `FlagInvoiceFactory`** *VÀ* spec **đã phát sinh VIN**.
        //    · Sửa các trường **khác** (tên, mô tả…) trên spec đã có VIN ⇒ **VẪN ĐƯỢC**.
        //    · Đổi cờ trên spec **chưa có VIN** ⇒ **VẪN ĐƯỢC**.
        //    Port thành "spec đã có VIN thì cấm sửa" là **chặt hơn nguồn** (`C0-…quinquagesimussextus`).
        // 🔴 Cách nguồn tìm "đã có VIN": `#tbl_Mst_CarSpec_Filter` (theo `SpecCode`) rồi
        //    **`INNER JOIN Car_VIN cv ON t.SpecCode = cv.SpecCode`** — dò theo **`Car_VIN.SpecCode`**,
        //    KHÔNG phải `ActualSpec`. Hai cột này khác nhau ở nhiều màn khác; đừng dùng lẫn.
        // 🔴 **Khoá trùng TRONG LÔ**: nguồn dựng `strKeyDetail = "|" + SpecCode + "|"` và ném
        //    `…_DuplicateKeyDetail` nếu lặp — kiểm **trùng trong chính danh sách gửi lên**, không phải trùng DB.
        // 🔴 Spec không tồn tại trong DB ⇒ `…_SpecCodeNotFound`.
        // ⚠️ **Lô RỖNG = THÀNH CÔNG, không làm gì**: toàn bộ thân nằm trong
        //    `if (Tables.Contains("Mst_CarSpec") && Rows.Count >= 1)`, và nhánh ném
        //    `…_TableDetailBeBlank` **đã bị comment** (`:562-566`). Cùng khuôn #B76, **khác** #B82/#B86.
        // ⚠️ **Lỗi NHÃN trong nguồn** (ghi nhận, không sửa): khi ném `…_VINExist`, tham số chẩn đoán vẫn
        //    đặt tên **`"SpecCodeNotFound"`** (`:645`) — nhãn sai do copy-paste, **giá trị thì đúng**.
        //    Port trả cả hai tên để đối chiếu được với log nguồn.
        app.MapPost("/api/carspecs/update-check", async (
            List<CarSpecUpdateCheckDto> specs, AppDbContext db, ITenantContext t) =>
        {
            // Lô rỗng ⇒ thành công, không làm gì (nhánh ném đã bị comment ở nguồn).
            var rows = (specs ?? new()).Where(s => !string.IsNullOrWhiteSpace(s.SpecCode)).ToList();
            if (rows.Count == 0)
                return Results.Ok(new
                {
                    checkedCount = 0, ok = true, emptyInputAccepted = true,
                    emptyInputNote = "Lo RONG = THANH CONG, khong lam gi: toan bo than nam trong 'if (Tables.Contains(\"Mst_CarSpec\") && Rows.Count >= 1)' va nhanh nem _TableDetailBeBlank DA BI COMMENT (:562-566). Cung khuon #B76, KHAC #B82/#B86."
                });

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var results = new List<object>();

            foreach (var (s, i) in rows.Select((s, i) => (s, i)))
            {
                var specCode = (s.SpecCode ?? "").Trim();
                // 🔴 Trùng khoá TRONG LÔ (không phải trùng DB).
                var keyDetail = $"|{specCode}|";
                if (!seen.Add(keyDetail))
                    return Results.BadRequest(new
                    {
                        error = "Mst_CarSpecUpdateCheck_DuplicateKeyDetail",
                        check = new { Mst_CarSpec_Idx = i, strKeyDetail = keyDetail }
                    });

                var dbSpec = await db.CarSpecs
                    .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SpecCode == specCode);
                if (dbSpec is null)
                    return Results.BadRequest(new
                    {
                        error = "Mst_CarSpecUpdateCheck_SpecCodeNotFound",
                        check = new { Mst_CarSpec_Idx = i, SpecCodeNotFound = specCode }
                    });

                var flagNew = (s.FlagInvoiceFactory ?? "").Trim();
                var flagOld = (dbSpec.FlagInvoiceFactory ?? "").Trim();

                // 🔴 CHỈ dò VIN khi cờ THAY ĐỔI — điều kiện kép.
                string? vinExist = null;
                if (flagNew != flagOld)
                {
                    // `INNER JOIN Car_VIN cv ON t.SpecCode = cv.SpecCode` — theo `SpecCode`, KHÔNG phải `ActualSpec`.
                    vinExist = await db.CarVinMasters
                        .Where(v => v.OrgId == t.OrgId && v.SpecCode == specCode)
                        .Select(v => v.VIN).FirstOrDefaultAsync();
                    if (vinExist is not null)
                        return Results.BadRequest(new
                        {
                            error = "Mst_CarSpecUpdateCheck_VINExist",
                            check = new
                            {
                                Mst_CarSpec_Idx = i,
                                // ⚠️ Nguồn đặt nhãn SAI là "SpecCodeNotFound"; trả cả hai để đối chiếu log nguồn.
                                SpecCodeNotFound = specCode,
                                SpecCode = specCode,
                                VINExist = vinExist
                            },
                            labelQuirk = "Nguon dat nhan tham so chan doan la 'SpecCodeNotFound' ngay trong nhanh nem _VINExist (:645) - NHAN SAI do copy-paste, GIA TRI thi dung. Port tra ca hai ten."
                        });
                }

                results.Add(new
                {
                    idx = i, specCode,
                    flagInvoiceFactoryOld = flagOld, flagInvoiceFactoryNew = flagNew,
                    flagChanged = flagNew != flagOld,
                    vinChecked = flagNew != flagOld,
                    ok = true
                });
            }

            return Results.Ok(new
            {
                checkedCount = results.Count, ok = true, items = results,
                readOnlyNote = "CHI KIEM, KHONG GHI - ham nguon khong co SaveData/update nao; no la CONG CHAN chay TRUOC lenh sua spec.",
                coreGuardNote = "GUARD LOI CO DIEU KIEN KEP: 'if (FlagInvoiceFactory MOI != CU) { if (da co VIN dung SpecCode nay) throw _VINExist }'. => CHI chan khi DOI co FlagInvoiceFactory VA spec DA phat sinh VIN. Sua truong KHAC tren spec da co VIN VAN DUOC; doi co tren spec CHUA co VIN cung VAN DUOC. Port thanh 'spec da co VIN thi cam sua' la CHAT HON NGUON.",
                vinLookupNote = "Cach tim 'da co VIN': #tbl_Mst_CarSpec_Filter theo SpecCode roi INNER JOIN Car_VIN cv ON t.SpecCode = cv.SpecCode - do theo Car_VIN.SpecCode, KHONG phai ActualSpec. Hai cot nay khac nhau o nhieu man khac; dung dung lan.",
                duplicateKeyNote = "Khoa trung TRONG LO: nguon dung strKeyDetail = '|' + SpecCode + '|' va nem _DuplicateKeyDetail neu lap - kiem trung trong CHINH DANH SACH GUI LEN, khong phai trung DB."
            });
        }).RequireAuthorization();


        // ===== #B89 DANH MỤC VÙNG — `Mst_Zone_Get` + `Mst_Zone_Update` =====
        // Trace LIVE: WS `:99922` → `_biz.Mst_Zone_Get` (`BizHTC.MasterData.cs:4141`, thân ở
        //   **`Mst_Zone_GetX`** `:4265`) · WS `:100001` → `_biz.Mst_Zone_Update` (`:4431`).
        //   3B đo thật, **khớp cả 2 máy**: `4265/207ad15202991ad10621599e58cc211e` ·
        //   `4431/62f7e5d22c9eb3fa63863af1caf6ce4a`.
        // 🔴 **`Mst_Zone` là BẢNG DANH MỤC RIÊNG, KHÔNG phải `Mst_DealerZone`**. Port cũ chỉ có bảng **GHÉP**
        //    đại lý↔vùng (`/api/dealerzones`) ⇒ **không có nơi khai báo vùng**, mọi `ZoneCode` trên toàn hệ
        //    thống là **chuỗi tự do** không đối chiếu được. Đã thêm entity + bảng ở §12.
        //    ⚠️ Nhiều báo cáo phiên B (#B70/#B72/#B78…) lọc theo `Mst_DealerZone.FlagActive` — đó là cờ của
        //      **bản GHÉP**, khác `Mst_Zone.FlagActive` (cờ của **chính vùng**). Hai cờ độc lập.
        // 🔴 **`Mst_Zone_Update` CHỈ đổi được `FlagActive`** — `zzB_Update_Mst_Zone_ClauseSet_zzE` chỉ có
        //    `LogLUDTime`, `LogLUBy`, **`FlagActive`** (`:4657-4660`). **Không** sửa được `ZoneName`, và
        //    **không** có đường THÊM/XOÁ vùng qua WS này ⇒ vùng phải được tạo bằng con đường khác.
        //    Port đúng phạm vi đó: endpoint là **toggle**, không phải upsert.
        // ⚠️ **Tên cột dấu vết là `LogLUDTime`** (KHÔNG có "ate") — khác `LogLUDateTime` dùng ở hầu hết bảng
        //    khác của 2010.HTC. Giữ đúng tên nguồn để đối chiếu dữ liệu thật về sau.
        // 🔴 Nguồn ghi **cả `_dbMain` và `_dbWH`** (hai lần `MyBuildDBDT_Common` + cùng một câu update).
        // 🔴 `Mst_Zone_CheckDB(…, TConst.Flag.Yes, **""**, …)` — vùng **phải tồn tại**, nhưng tham số
        //    `strFlagActiveListToCheck` truyền **chuỗi RỖNG** ⇒ **cố ý KHÔNG kiểm** vùng đang bật hay tắt
        //    (nếu không thì không bao giờ bật lại được vùng đã tắt). Xem `C0-…sexagesimusprimus`.
        // 🔴 Phân trang khuôn chung: `identity(bigint, 0, 1) MyIdxSeq` + `select Count(0) MyCount` **TRƯỚC**
        //    khi cắt trang; nguồn `order by mz.ZoneCode asc`.
        app.MapGet("/api/zones", async (
            AppDbContext db, ITenantContext t, int? recordStart, int? recordCount, string? zoneCode, string? flagActive) =>
        {
            var start = Math.Max(0, recordStart ?? 0);
            var count = Math.Clamp(recordCount ?? 200, 1, 1000);
            var q = db.MstZones.Where(z => z.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(zoneCode)) q = q.Where(z => z.ZoneCode.Contains(zoneCode.Trim()));
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(z => z.FlagActive == flagActive.Trim());
            var all = await q.OrderBy(z => z.ZoneCode).AsNoTracking().ToListAsync();     // `order by mz.ZoneCode asc`
            var myCount = all.Count;                                       // `MyCount` đếm TRƯỚC khi cắt trang
            var items = all.Skip(start).Take(count).Select(z => new
            {
                mzZoneCode = z.ZoneCode, mzZoneName = z.ZoneName, mzFlagActive = z.FlagActive,
                mzLogLUDTime = z.LogLUDTime, mzLogLUBy = z.LogLUBy
            }).ToList();
            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                tableNote = "Mst_Zone la BANG DANH MUC RIENG, KHONG phai Mst_DealerZone (bang GHEP dai ly<->vung). Port cu chi co bang ghep => khong co noi khai bao vung, moi ZoneCode la chuoi tu do.",
                twoFlagsNote = "Nhieu bao cao (#B70/#B72/#B78...) loc theo Mst_DealerZone.FlagActive - do la co cua BAN GHEP, KHAC Mst_Zone.FlagActive (co cua CHINH VUNG). Hai co DOC LAP.",
                columnNameQuirk = "Cot dau vet ten la LogLUDTime (KHONG co 'ate') - khac LogLUDateTime dung o hau het bang khac cua 2010.HTC.",
                pagingNote = "identity(bigint,0,1) MyIdxSeq + 'select Count(0) MyCount' TRUOC khi cat trang; nguon order by mz.ZoneCode asc."
            });
        }).RequireAuthorization();


        // merge: gỡ route trùng: app.MapGet("/api/syspartners", async (AppDbContext db, ITenantContext t, string? partnerCodeList) =>

        // ===== #B101 TRA KHÁCH HÀNG ĐẠI LÝ — KÊNH `OS_` — `OS_DLS_DealerCustomer_Get` =====
        // Trace LIVE: WS → **`_biz.OS_DLS_DealerCustomer_Get`** (`BizHTC.DealerSales.cs:1260`).
        //   3B đo thật, **khớp cả 2 máy**: start=1260 md5 `f01a6eaa3af03ca8295bab10bc11b303`.
        // 🔴🔴🔴 **LỖ HỔNG RBAC — BIẾN THỂ THỨ NĂM, NẶNG NHẤT CỦA CẢ PHIÊN B:
        //    `@strBUPatternOfUser` ĐƯỢC DỰNG TỪ THAM SỐ DO CHÍNH CLIENT GỬI LÊN.**
        //    `BizHTC.DealerSales.cs:1332-1346`:
        //      `if (strDealerCodeConditionList != null && != "" && != "HTC")`
        //          `strBUPatternGet = "HTC." + **strDealerCodeConditionList** + "%";`
        //      `if (strDealerCodeConditionList == "HTC" || == null || == "")`
        //          `strBUPatternGet = **"HTC%"**;`
        //      `alParamsCoupleSql.AddRange(new object[] { "@strBUPatternOfUser", strBUPatternGet`
        //          `//**drAbilityOfUser["BUPattern"]** //HTC.VC006 % });`  ← quyền THẬT bị comment tại chỗ bind
        //    rồi dùng nguyên trong `inner join Mst_Dealer md on … and (md.BUCode like @strBUPatternOfUser)`
        //    — **kèm đúng chú thích** *"Must inner join to filter AbilityOfUser"*.
        //    ⇒ **CLIENT TỰ CHỌN PHẠM VI DỮ LIỆU MÌNH ĐƯỢC XEM**: gửi `dealerCode` rỗng / `"HTC"` ⇒ pattern
        //      thành **`"HTC%"`** = **TOÀN BỘ khách hàng của MỌI đại lý nhóm HTC**.
        //    ⚠️ Nặng hơn #B84 (hằng cứng `'HTC%'`): ở #B84 phạm vi **sai nhưng CỐ ĐỊNH**; ở đây phạm vi
        //      **do client điều khiển**. Và tiền tố **`OS_`** cho thấy đây là **kênh ngoài**.
        //    📌 **XẾP ƯU TIÊN SỐ 1** trong hồ sơ gửi nghiệp vụ/bảo mật, trên cả #B84.
        //    Port **giữ đúng hành vi nguồn** (để đối chiếu số liệu) nhưng: trả `buPatternApplied` +
        //    `buPatternFromClient = true`, và mở cờ **`enforceBuScope=1`** để ép về phạm vi thật khi cần.
        //    **KHÔNG tự bịt** — quyết định là của nghiệp vụ/bảo mật.
        // 🔴 `GenderText` là cột **SUY RA trong SQL**: `case when Gender='0' then N'Nam' when '1' then N'Nữ' end`
        //    — **KHÔNG có nhánh `else`** ⇒ giá trị khác "0"/"1" (kể cả NULL) ⇒ **`GenderText` = NULL**.
        // 🔴 `left join Mst_District` nối bằng **CẶP `(DistrictCode, ProvinceCode)`**, không chỉ mã huyện —
        //    mã huyện của 2010.HTC **không duy nhất toàn quốc**.
        // 🔴 Phân trang: `MyRowIdx_Start = nResultRecordStart + 1` — nguồn ghi rõ *"C# based from 0 but
        //    SqlIdx based from 1"*; `MyCount` đếm **TRƯỚC** khi cắt trang.
        app.MapGet("/api/os/dealercustomers", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? fullNamePattern, string? phoneNoPattern,
            int? recordStart, int? recordCount, string? enforceBuScope, string? buPatternOfUser) =>
        {
            var start = Math.Max(0, recordStart ?? 0);
            var count = Math.Clamp(recordCount ?? 200, 1, 1000);

            // 🔴 Dựng pattern ĐÚNG như nguồn — từ tham số CLIENT.
            var dlrParam = (dealerCode ?? "").Trim();
            var buPatternFromClient = (dlrParam.Length == 0 || dlrParam.Equals("HTC", StringComparison.OrdinalIgnoreCase))
                ? "HTC%"
                : "HTC." + dlrParam + "%";
            // Phạm vi THẬT của người dùng (nguồn đã comment) — chỉ dùng khi bật cờ.
            var realPattern = (buPatternOfUser ?? "").Trim();
            var applied = (enforceBuScope == "1" && realPattern.Length > 0) ? realPattern : buPatternFromClient;
            var prefix = applied.TrimEnd('%').ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            // `inner join Mst_Dealer md … and (md.BUCode like @strBUPatternOfUser)` — inner join, loại thẳng.
            var inScope = dealers.Where(d => (d.BUCode ?? "").ToUpperInvariant().StartsWith(prefix))
                .Select(d => d.DealerCode).ToHashSet();

            var all = await db.DealerCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var beforeScope = all.Count;
            all = all.Where(c => inScope.Contains(c.DealerCode)).ToList();
            var droppedOutOfScope = beforeScope - all.Count;

            if (!string.IsNullOrWhiteSpace(fullNamePattern))
                all = all.Where(c => (c.FullName ?? "").Contains(fullNamePattern.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(phoneNoPattern))
                all = all.Where(c => (c.PhoneNo ?? "").Contains(phoneNoPattern.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

            var myCount = all.Count;                        // `MyCount` đếm TRƯỚC khi cắt trang
            var page = all.OrderBy(c => c.CustomerCode, StringComparer.Ordinal).Skip(start).Take(count).ToList();

            var provinces = (await db.MstProvinces.Where(m => m.OrgId == t.OrgId) /* #325 nguồn duy nhất tỉnh */
                .Select(m => new { Code = m.ProvinceCode, Name = m.ProvinceName ?? "", ParentCode = m.AreaCode }).ToListAsync())
                .GroupBy(p => p.Code).ToDictionary(g => g.Key!, g => g.First());
            // `left join Mst_District` theo CẶP (DistrictCode, ProvinceCode).
            var districts = (await db.MstDistricts.Where(m => m.OrgId == t.OrgId) /* #325 nguồn duy nhất huyện */
                .Select(m => new { Code = m.DistrictCode, Name = m.DistrictName ?? "", ParentCode = m.ProvinceCode }).ToListAsync())
                .GroupBy(d => (d.Code ?? "", d.ParentCode ?? "")).ToDictionary(g => g.Key, g => g.First());

            var items = page.Select(c =>
            {
                provinces.TryGetValue(c.ProvinceCode ?? "", out var mp);
                districts.TryGetValue((c.DistrictCode ?? "", c.ProvinceCode ?? ""), out var md);
                return new
                {
                    dlsdcCustomerCode = c.CustomerCode, dlsdcDealerCode = c.DealerCode,
                    dlsdcFullName = c.FullName, dlsdcFullNameEN = c.FullNameEN,
                    dlsdcAddress = c.Address, dlsdcPhoneNo = c.PhoneNo, dlsdcEmail = c.Email,
                    dlsdcTaxCode = c.TaxCode, dlsdcGender = c.Gender,
                    // 🔴 `case … end` KHÔNG có `else` ⇒ giá trị khác "0"/"1" (kể cả NULL) ⇒ NULL.
                    GenderText = c.Gender == "0" ? "Nam" : c.Gender == "1" ? "Nữ" : null,
                    mp_AreaCode = mp?.ParentCode, mp_ProvinceCode = mp?.Code, mp_ProvinceName = mp?.Name,
                    md_DistrictCode = md?.Code, md_DistrictName = md?.Name
                };
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                buPatternApplied = applied,
                buPatternFromClient,
                buPatternIsClientControlled = enforceBuScope != "1",
                droppedOutOfScope,
                rbacHoleVariant5 = "LO HONG RBAC - BIEN THE THU NAM, NANG NHAT CUA CA PHIEN B: @strBUPatternOfUser DUOC DUNG TU THAM SO DO CHINH CLIENT GUI LEN (BizHTC.DealerSales.cs:1332-1346). Neu strDealerCodeConditionList khac rong/khac 'HTC' => pattern = 'HTC.' + <gia tri client> + '%'; neu rong hoac 'HTC' => pattern = 'HTC%'. Dong lay quyen that drAbilityOfUser['BUPattern'] BI COMMENT NGAY TAI CHO BIND. Sau do dung nguyen trong inner join Mst_Dealer ... and (md.BUCode like @strBUPatternOfUser), KEM DUNG chu thich 'Must inner join to filter AbilityOfUser'.",
                rbacImpact = "CLIENT TU CHON PHAM VI DU LIEU MINH DUOC XEM: gui dealerCode rong hoac 'HTC' => thay TOAN BO khach hang cua MOI dai ly nhom HTC. NANG HON #B84: o #B84 pham vi SAI nhung CO DINH; o day pham vi DO CLIENT DIEU KHIEN. Tien to 'OS_' cho thay day la KENH NGOAI. => XEP UU TIEN SO 1 trong ho so gui nghiep vu/bao mat, tren ca #B84.",
                rbacPortNote = "Port GIU DUNG hanh vi nguon de doi chieu so lieu; mo co enforceBuScope=1 (kem buPatternOfUser) de ep ve pham vi that khi nghiep vu quyet dinh. KHONG tu bit.",
                genderTextNote = "GenderText la cot SUY RA trong SQL: case when Gender='0' then N'Nam' when '1' then N'Nu' end - KHONG co nhanh else => gia tri khac '0'/'1' (ke ca NULL) => GenderText = NULL.",
                districtJoinNote = "left join Mst_District noi bang CAP (DistrictCode, ProvinceCode), khong chi ma huyen - ma huyen cua 2010.HTC KHONG duy nhat toan quoc.",
                pagingNote = "MyRowIdx_Start = nResultRecordStart + 1 - nguon ghi ro 'C# based from 0 but SqlIdx based from 1'; MyCount dem TRUOC khi cat trang."
            });
        }).RequireAuthorization();


        // ===== #B102 BÁO CÁO SSI CHO ĐỐI TÁC BẢO HIỂM — `RptSSI_ICIC_New2011119` =====
        // Trace LIVE: WS → **`_biz.RptSSI_ICIC_New2011119`** (`BizHTC.DealerSales.cs:6504`).
        //   ⚠️ Hậu tố **`_New2011119`** — **9 chữ số**, thiếu/thừa so với khuôn `_NewYYYYMMDD` (8).
        //     Giữ nguyên khi tra cứu (cùng loại quirk với `_New2021601` ở #B71).
        //   3B đo thật, **khớp cả 2 máy**: start=6504 md5 `2c7ed5b6f621da6bd77342f43a9fd213`.
        // 🔴🔴 **RBAC — biến thể 4 (HẰNG CỨNG), KÊNH ĐỐI TÁC BẢO HIỂM `ICIC`** (`:6573`):
        //    `alParamsCoupleSql.AddRange(new object[] { "@strBUPatternOfUser", **"HTC%"** });`
        //    rồi `inner join Mst_Dealer md … and (md.BUCode like @strBUPatternOfUser)` **kèm đúng** chú thích
        //    *"Must inner join to filter AbilityOfUser"*. ⇒ quyền thật của người gọi **không hề được dùng**;
        //    đối tác bảo hiểm nhận **toàn bộ nhóm HTC**. Cùng khuôn #B84, **ca thứ 17**.
        // 🔴 **BA điều kiện lọc VIẾT CỨNG trong `where`** (nghiệp vụ, không phải tham số):
        //    · `dd.DealerCodeBuyer is null` — chú thích nguồn: *"Không tính giao dịch bán ngang 20170703"*;
        //    · `dd.FlagInitDeal = '0'`;
        //    · ⚠️ `-- and dd.CtmCareFlag = '1'` **ĐÃ BỊ COMMENT**, kèm giải thích dài: *"Báo cáo SSI: hiện
        //      nay dữ liệu chỉ hiển thị các kiểm chứng trạng thái A → yêu cầu: dữ liệu hiển thị **cả** các
        //      kiểm chứng trạng thái P"* ⇒ **cố ý nới**, port thêm lại điều kiện này là **chặt hơn nguồn**.
        // 🔴 **BA VAI KHÁCH HÀNG tách riêng**, mỗi vai một `left join DLS_DealerCustomer` + một
        //    `left join Mst_Province`: **Buyer** (sở hữu) · **Holder** (giao dịch) · **Driver** (quản lý xe).
        //    Bí danh có tiền tố `dlsdc_Buyer_` / `_Holder_` / `_Driver_` để không đè nhau (khuôn #B93/#B97).
        // 🔴 **`dlsd_Previous`** — `left join DLS_Deal on ddd.DealNoPrevious = dlsd_Previous.DealNo`:
        //    trả **đại lý NGUỒN** (`DLSDPDealerCode`) bên cạnh **đại lý kiểm chứng** (`dd.DealerCode`).
        //    Hai cột đại lý khác nhau trong cùng một dòng — đừng gộp.
        // 🔴 `ColorName = ColorExtNameVN + '/' + ColorIntNameVN` — nối chuỗi SQL: **một vế NULL ⇒ NULL**
        //    (cùng bẫy #B94).
        // 🔴 Phân trang bằng **`Row_Number() over (order by ddd.DealNo desc)`** (khác `identity(bigint,0,1)`
        //    của các hàm khác); `MyRowIdx_Start = start + 1`; `MyCount` đếm **trước** khi cắt trang.
        app.MapGet("/api/icic/rpt-ssi", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? deliveryFrom, DateTime? deliveryTo,
            DateTime? ctmCareUpdFrom, DateTime? ctmCareUpdTo,
            int? recordStart, int? recordCount, string? enforceBuScope, string? buPatternOfUser) =>
        {
            var start = Math.Max(0, recordStart ?? 0);
            var count = Math.Clamp(recordCount ?? 200, 1, 1000);

            // 🔴 Nguồn ĐÓNG CỨNG "HTC%"; giữ làm mặc định, cho ép phạm vi thật bằng cờ.
            const string Hardcoded = "HTC%";
            var realPattern = (buPatternOfUser ?? "").Trim();
            var applied = (enforceBuScope == "1" && realPattern.Length > 0) ? realPattern : Hardcoded;
            var prefix = applied.TrimEnd('%').ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            var inScope = dealers.Where(d => (d.BUCode ?? "").ToUpperInvariant().StartsWith(prefix))
                .Select(d => d.DealerCode).ToHashSet();

            // `#tbl_DLS_DealDetail_Filter` — BA điều kiện viết cứng (một cái đã bị comment ở nguồn).
            var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId
                    && (d.DealerCodeBuyer == null || d.DealerCodeBuyer == "")   // "Không tính giao dịch bán ngang"
                    && d.FlagInitDeal == "0")
                .AsNoTracking().ToListAsync();
            deals = deals.Where(d => d.DealerCode != null && inScope.Contains(d.DealerCode)).ToList();
            if (!string.IsNullOrWhiteSpace(dealerCode))
                deals = deals.Where(d => d.DealerCode == dealerCode.Trim().ToUpperInvariant()).ToList();
            if (ctmCareUpdFrom is not null) deals = deals.Where(d => d.CtmCareUpdDate >= ctmCareUpdFrom).ToList();
            if (ctmCareUpdTo is not null) deals = deals.Where(d => d.CtmCareUpdDate <= ctmCareUpdTo).ToList();
            var dealById = deals.ToDictionary(d => d.Id);

            var lines = await db.DealerDealDetails.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            lines = lines.Where(l => dealById.ContainsKey(l.DealId)).ToList();
            if (deliveryFrom is not null) lines = lines.Where(l => l.DeliveryDate >= deliveryFrom).ToList();
            if (deliveryTo is not null) lines = lines.Where(l => l.DeliveryDate <= deliveryTo).ToList();

            var myCount = lines.Count;                        // `MyCount` đếm TRƯỚC khi cắt trang
            // `Row_Number() over (order by ddd.DealNo desc)`
            var page = lines
                .OrderByDescending(l => dealById[l.DealId].DealNo, StringComparer.Ordinal)
                .Skip(start).Take(count).ToList();

            var vins = page.Select(l => l.CarId).Where(x => x != null).Distinct().ToList()!;
            var cars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(c => c.VIN).ToDictionary(g => g.Key, g => g.First());
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId)
                .Select(s => new { s.SpecCode, s.SpecDesc, s.GradeCode }).ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtNameVN, c.ColorIntNameVN }).ToListAsync())
                .GroupBy(c => (c.ModelCode ?? "", c.ColorCode ?? "")).ToDictionary(g => g.Key, g => g.First());
            var custs = (await db.DealerCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.DealerCode, c.CustomerCode)).ToDictionary(g => g.Key, g => g.First());
            var provinces = (await db.MstProvinces.Where(m => m.OrgId == t.OrgId) /* #325 nguồn duy nhất tỉnh */
                .Select(m => new { Code = m.ProvinceCode, Name = m.ProvinceName ?? "" }).ToListAsync())
                .GroupBy(p => p.Code).ToDictionary(g => g.Key!, g => g.First().Name);
            var dealsByNo = (await db.DealerDeals.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealNo, d.DealerCode, d.DealerCodeBuyer }).ToListAsync())
                .GroupBy(d => d.DealNo).ToDictionary(g => g.Key, g => g.First());

            var items = page.Select(l =>
            {
                var dd = dealById[l.DealId];
                cars.TryGetValue(l.CarId ?? "", out var cv);
                specs.TryGetValue(cv?.SpecCode ?? "", out var mcs);
                colors.TryGetValue((cv?.ModelCode ?? "", cv?.ColorCode ?? ""), out var mcc);
                // 🔴 nối chuỗi SQL: một vế NULL ⇒ CẢ CHUỖI NULL.
                string? colorName = (mcc?.ColorExtNameVN is null || mcc?.ColorIntNameVN is null)
                    ? null : mcc.ColorExtNameVN + "/" + mcc.ColorIntNameVN;
                // BA vai khách hàng, mỗi vai một left join.
                custs.TryGetValue((dd.DealerCode ?? "", dd.CustomerCodeBuyer ?? ""), out var buyer);
                custs.TryGetValue((dd.DealerCode ?? "", dd.CustomerCodeHolder ?? ""), out var holder);
                custs.TryGetValue((dd.DealerCode ?? "", dd.CustomerCodeDriver ?? ""), out var driver);
                // `dlsd_Previous` — đại lý NGUỒN, khác đại lý KIỂM CHỨNG.
                dealsByNo.TryGetValue(l.DealNoPrevious ?? "", out var prev);
                return new
                {
                    dddDealNo = dd.DealNo, dddCarId = l.CarId, dddDeliveryDate = l.DeliveryDate,
                    DLSDPDealerCode = prev?.DealerCode, DLSDPDealerCodeBuyer = prev?.DealerCodeBuyer,
                    ddDealerCode = dd.DealerCode, ddDlrContractNo = dd.DlrContractNo, ddSalesType = dd.SalesType,
                    ddCtmCareFlag = dd.CtmCareFlag, ddCtmCareUpdDate = dd.CtmCareUpdDate,
                    ddCtmCareUpdBy = dd.CtmCareUpdBy, ddCtmCareRemark = dd.CtmCareRemark,
                    cvModelCode = cv?.ModelCode, mcsSpecDescription = mcs?.SpecDesc, mcsGradeCode = mcs?.GradeCode,
                    mccColorCode = mcc?.ColorCode, ColorName = colorName, cvVIN = cv?.VIN,
                    dlsdc_Buyer_FullName = buyer?.FullName, dlsdc_Buyer_PhoneNo = buyer?.PhoneNo,
                    dlsdc_Buyer_Address = buyer?.Address, dlsdc_Buyer_ProvinceCode = buyer?.ProvinceCode,
                    dlsdc_Buyer_Email = buyer?.Email,
                    dlsdc_Holder_FullName = holder?.FullName, dlsdc_Holder_PhoneNo = holder?.PhoneNo,
                    dlsdc_Holder_Address = holder?.Address, dlsdc_Holder_ProvinceCode = holder?.ProvinceCode,
                    dlsdc_Holder_Email = holder?.Email,
                    dlsdc_Driver_FullName = driver?.FullName, dlsdc_Driver_PhoneNo = driver?.PhoneNo,
                    dlsdc_Driver_Address = driver?.Address, dlsdc_Driver_ProvinceCode = driver?.ProvinceCode,
                    dlsdc_Driver_Email = driver?.Email,
                    mp_Buyer_ProvinceName = provinces.TryGetValue(buyer?.ProvinceCode ?? "", out var pb) ? pb : null,
                    mp_Holder_ProvinceName = provinces.TryGetValue(holder?.ProvinceCode ?? "", out var ph) ? ph : null,
                    mp_Driver_ProvinceName = provinces.TryGetValue(driver?.ProvinceCode ?? "", out var pd) ? pd : null
                };
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                buPatternApplied = applied, buPatternHardcoded = Hardcoded,
                rbacHole = "RBAC bien the 4 (HANG CUNG), KENH DOI TAC BAO HIEM ICIC (:6573): alParamsCoupleSql bind '@strBUPatternOfUser' = 'HTC%' roi dung trong inner join Mst_Dealer ... and (md.BUCode like @strBUPatternOfUser), KEM DUNG chu thich 'Must inner join to filter AbilityOfUser'. Quyen that cua nguoi goi KHONG HE duoc dung => doi tac bao hiem nhan TOAN BO nhom HTC. Cung khuon #B84, ca thu 17.",
                hardFiltersNote = "BA dieu kien loc VIET CUNG trong where (nghiep vu, khong phai tham so): dd.DealerCodeBuyer is null ('Khong tinh giao dich ban ngang 20170703') va dd.FlagInitDeal = '0'. Dieu kien thu ba '-- and dd.CtmCareFlag = 1' DA BI COMMENT kem giai thich: 'Bao cao SSI: hien nay du lieu chi hien thi cac kiem chung trang thai A -> yeu cau: du lieu hien thi CA cac kiem chung trang thai P'. => CO Y NOI; port them lai dieu kien nay la CHAT HON NGUON.",
                threeRolesNote = "BA VAI KHACH HANG tach rieng, moi vai mot left join DLS_DealerCustomer + mot left join Mst_Province: Buyer (so huu) | Holder (giao dich) | Driver (quan ly xe). Bi danh co tien to dlsdc_Buyer_/_Holder_/_Driver_ de khong de nhau (khuon #B93/#B97).",
                previousDealNote = "dlsd_Previous: left join DLS_Deal on ddd.DealNoPrevious = dlsd_Previous.DealNo => tra DAI LY NGUON (DLSDPDealerCode) ben canh DAI LY KIEM CHUNG (dd.DealerCode). HAI cot dai ly khac nhau trong cung mot dong - dung gop.",
                nullConcatNote = "ColorName = ColorExtNameVN + '/' + ColorIntNameVN - noi chuoi SQL: MOT VE NULL => CA CHUOI NULL (cung bay #B94).",
                pagingNote = "Phan trang bang Row_Number() over (order by ddd.DealNo desc) - KHAC identity(bigint,0,1) cua cac ham khac; MyRowIdx_Start = start + 1; MyCount dem TRUOC khi cat trang.",
                suffixQuirk = "Hau to _New2011119 co 9 chu so (khuon chuan la 8: _NewYYYYMMDD). Giu nguyen khi tra cuu - cung loai quirk voi _New2021601 o #B71."
            });
        }).RequireAuthorization();


        // ===== #B103 TÌM KHÁCH HÀNG ĐẠI LÝ — KÊNH BẢO HIỂM `ICIC` =====
        //        `DealerSalesDealerCustomerGet_ICIC_New20181115`
        // Trace LIVE: WS → `_biz.…_ICIC_New20181115` (`BizHTC.DealerSales.cs:1003`).
        //   3B đo thật, **khớp cả 2 máy**: start=1003 md5 `9be5a322a6b719efaf8ffe8d81b1d41c`.
        // 🔴🔴 **RBAC — BIẾN THỂ 5 (client điều khiển phạm vi), GIỐNG HỆT #B101** (`:1068-1080`):
        //    `dealerCode` khác rỗng/khác `"HTC"` ⇒ pattern = `"HTC." + <giá trị client> + "%"`;
        //    rỗng hoặc `"HTC"` ⇒ **`"HTC%"`**; dòng `drAbilityOfUser["BUPattern"]` **bị comment tại chỗ bind**.
        //    ⇒ **ca thứ 18**, và là **ca thứ HAI** cùng biến thể 5 — chứng tỏ đây là **khuôn lặp lại**
        //      trên các kênh đối tác, không phải sơ suất đơn lẻ. 📌 Cùng mức ưu tiên với #B101.
        // 🔴 **`AND (1=2 …)` — HẠT GIỐNG cho chuỗi `OR`, và là guard "CẤM TÌM RỖNG"**:
        //    nguồn bọc toàn bộ mệnh đề tìm kiếm trong `AND (1=2  <các clause nối bằng OR> )`.
        //      · `1=2` là **hạt giống sai** để các clause sau đều mở đầu bằng `or` mà vẫn hợp lệ cú pháp;
        //      · ⇒ **không nhập gì thì `AND (1=2)` ⇒ TRẢ VỀ RỖNG**, **không** phải trả tất cả.
        //    Port bỏ hạt giống này ⇒ tìm rỗng trả **toàn bộ khách hàng** — vừa sai nghiệp vụ vừa **khuếch đại**
        //    lỗ hổng RBAC ở trên.
        // 🔴 **MỘT ô tìm kiếm áp vào CHÍN cột bằng `OR`**: `strDLSDSearchConditonList` được `BuildClause("or",…)`
        //    trên `CustomerCode`, `FullName`, `FullNameEN`, `Address`, `PhoneNo`, `TaxCode`, `ProvinceCode`,
        //    `CreatedDate`, `CreatedBy`. ⚠️ Kể cả `CreatedDate` — nên gõ chữ vào ô tìm vẫn so với cột ngày.
        // 🔴 Phân trang **`Row_Number() over (order by dlsdc.FullName asc)`** — sắp theo **TÊN**, khác #B101
        //    (sắp theo mã) và khác #B102 (`DealNo desc`). `MyCount` đếm **trước** khi cắt trang.
        app.MapGet("/api/icic/dealercustomers", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? search, int? recordStart, int? recordCount,
            string? enforceBuScope, string? buPatternOfUser) =>
        {
            var start = Math.Max(0, recordStart ?? 0);
            var count = Math.Clamp(recordCount ?? 200, 1, 1000);

            // 🔴 Biến thể 5 — pattern dựng TỪ THAM SỐ CLIENT (y hệt #B101).
            var dlrParam = (dealerCode ?? "").Trim();
            var buPatternFromClient = (dlrParam.Length == 0 || dlrParam.Equals("HTC", StringComparison.OrdinalIgnoreCase))
                ? "HTC%" : "HTC." + dlrParam + "%";
            var realPattern = (buPatternOfUser ?? "").Trim();
            var applied = (enforceBuScope == "1" && realPattern.Length > 0) ? realPattern : buPatternFromClient;
            var prefix = applied.TrimEnd('%').ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            var inScope = dealers.Where(d => (d.BUCode ?? "").ToUpperInvariant().StartsWith(prefix))
                .Select(d => d.DealerCode).ToHashSet();

            // 🔴 `AND (1=2 …)` — không nhập gì ⇒ TRẢ RỖNG, KHÔNG phải trả tất cả.
            var term = (search ?? "").Trim();
            if (term.Length == 0)
                return Results.Ok(new
                {
                    myCount = 0, recordStart = start, recordCount = count, count = 0,
                    items = Array.Empty<object>(),
                    emptySearchReturnsEmpty = true,
                    seedNote = "Nguon boc menh de tim kiem trong 'AND (1=2 <cac clause noi bang OR>)'. '1=2' la HAT GIONG SAI de cac clause sau deu mo dau bang 'or' ma van hop le cu phap => KHONG NHAP GI thi AND (1=2) => TRA VE RONG, khong phai tra tat ca. Port bo hat giong nay se lam tim rong tra TOAN BO khach hang - vua sai nghiep vu vua KHUECH DAI lo hong RBAC.",
                    buPatternApplied = applied, buPatternFromClient
                });

            var all = await db.DealerCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            all = all.Where(c => inScope.Contains(c.DealerCode)).ToList();

            // 🔴 MỘT ô tìm áp vào CHÍN cột bằng OR (kể cả CreatedDate/CreatedBy).
            bool Hit(string? s) => s is not null && s.Contains(term, StringComparison.OrdinalIgnoreCase);
            all = all.Where(c =>
                Hit(c.CustomerCode) || Hit(c.FullName) || Hit(c.FullNameEN) || Hit(c.Address)
                || Hit(c.PhoneNo) || Hit(c.TaxCode) || Hit(c.ProvinceCode)
                || Hit(c.CreatedAt.ToString("yyyy-MM-dd")) || Hit(c.CreatedBy)).ToList();

            var myCount = all.Count;                       // `MyCount` đếm TRƯỚC khi cắt trang
            // `Row_Number() over (order by dlsdc.FullName asc)` — sắp theo TÊN.
            var page = all.OrderBy(c => c.FullName, StringComparer.Ordinal).Skip(start).Take(count).ToList();

            var provinces = (await db.MstProvinces.Where(m => m.OrgId == t.OrgId) /* #325 nguồn duy nhất tỉnh */
                .Select(m => new { Code = m.ProvinceCode, Name = m.ProvinceName ?? "", ParentCode = m.AreaCode }).ToListAsync())
                .GroupBy(p => p.Code).ToDictionary(g => g.Key!, g => g.First());

            var items = page.Select(c =>
            {
                provinces.TryGetValue(c.ProvinceCode ?? "", out var mpv);
                return new
                {
                    dlsdcCustomerCode = c.CustomerCode, dlsdcDealerCode = c.DealerCode,
                    dlsdcFullName = c.FullName, dlsdcFullNameEN = c.FullNameEN,
                    dlsdcAddress = c.Address, dlsdcPhoneNo = c.PhoneNo, dlsdcEmail = c.Email,
                    dlsdcTaxCode = c.TaxCode, dlsdcProvinceCode = c.ProvinceCode,
                    dlsdcCreatedDate = c.CreatedAt, dlsdcCreatedBy = c.CreatedBy,
                    MPVProvinceCode = mpv?.Code, MPVAreaCode = mpv?.ParentCode, MPVProvinceName = mpv?.Name
                };
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                buPatternApplied = applied, buPatternFromClient,
                buPatternIsClientControlled = enforceBuScope != "1",
                emptySearchReturnsEmpty = false,
                rbacHole = "RBAC BIEN THE 5 (client dieu khien pham vi), GIONG HET #B101 (:1068-1080): dealerCode khac rong/khac 'HTC' => pattern = 'HTC.' + <gia tri client> + '%'; rong hoac 'HTC' => 'HTC%'; dong drAbilityOfUser['BUPattern'] BI COMMENT TAI CHO BIND. CA THU 18, va la CA THU HAI cung bien the 5 => day la KHUON LAP LAI tren cac kenh doi tac, khong phai so suat don le. Cung muc uu tien voi #B101.",
                seedNote = "'AND (1=2 <clause noi bang OR>)' - 1=2 la HAT GIONG SAI de chuoi OR hop le cu phap, DONG THOI la guard CAM TIM RONG: khong nhap gi => tra RONG. Port bo hat giong nay se lam tim rong tra TOAN BO khach hang.",
                searchColumnsNote = "MOT o tim kiem ap vao CHIN cot bang OR: CustomerCode, FullName, FullNameEN, Address, PhoneNo, TaxCode, ProvinceCode, CreatedDate, CreatedBy. Ke ca CreatedDate - go chu vao o tim van so voi cot ngay.",
                pagingNote = "Row_Number() over (order by dlsdc.FullName asc) - sap theo TEN, khac #B101 (theo ma) va #B102 (DealNo desc). MyCount dem TRUOC khi cat trang."
            });
        }).RequireAuthorization();


        // ===== #B105 TRA LƯỢT LÁI THỬ — KÊNH BẢO HIỂM `ICIC` — `DLR_DriveTest_ICIC` =====
        // Trace LIVE: WS → **`_biz.DLR_DriveTest_ICIC`** (`Biz.HTC.WH.cs:182012`), SQL dùng chung
        //   `CommonSQLQuery.mySql_DLR_DriveTest_ICIC()` (`:3747`). **Không có hậu tố `_NewYYYYMMDD`**.
        //   3B đo thật, **khớp cả 2 máy** (start lệch 182012/182017): md5 `399f2e20e5a0799ddad6ad8b75f8c819`.
        // 🔴 **SỬA LẠI KẾT LUẬN CỦA BẢNG QUÉT #B104**: hàm này KHÔNG phải biến thể 4 (hằng cứng) như tôi
        //    ghi lúc quét, mà là **BIẾN THỂ 2 — khai mà KHÔNG dùng**:
        //      `alParamsCoupleSql.AddRange(new object[] { "@strBUPatternOfUser", "HTC%" });`  ← bind
        //      nhưng **`mySql_DLR_DriveTest_ICIC()` KHÔNG hề chứa `@strBUPatternOfUser`** — `inner join
        //      Mst_Dealer md` chỉ nối `on md.DealerCode = t.DealerCode`, **không có** `md.BUCode like …`.
        //    ⇒ Đúng theo luật đếm của chính mình (`C0-…nonagesimusquartus`): `count = 1` = **chỉ dòng bind**
        //      ⇒ biến thể 2. Lúc quét tôi suy từ **giá trị bind** thay vì kiểm **SQL có dùng không** —
        //      ghi lại để lượt sau không lặp lại (xem luật `C0-…nonagesimusseptimus`).
        //    Hệ quả thực tế: **KHÔNG có bất kỳ lọc phạm vi nào**, kể cả lọc sai — kênh ICIC thấy **mọi đại lý**.
        // 🔴 **THỨ THẬT SỰ GIỚI HẠN LỘ DỮ LIỆU LÀ GUARD "CẤM TÌM RỖNG"**, không phải RBAC:
        //    `if (IsNullOrEmpty(strPhoneNoConditionList)) throw DLR_DriveTest_ICIC_**Conditon**ListIsEmpty`
        //    (⚠️ tên hằng lỗi chính tả **"Conditon"** — giữ nguyên để đối chiếu log), kèm
        //    `"ErrDesc", "Điều kiện tìm kiếm trống!"`.
        //    ⇒ Đối tác **bắt buộc** phải biết **số điện thoại** mới tra được — đây mới là ranh giới thật.
        //      Cùng ý đồ với hạt giống `AND (1=2 …)` ở #B103, nhưng làm bằng **guard ở tầng C#**.
        // 🔴 **`inner join DLS_DealerCustomer` ở CẢ HAI bước** (lọc và lấy dữ liệu) ⇒ lượt lái thử **không
        //    gắn khách hàng** bị **loại hẳn**. Còn `left join Mst_CarDriverTest` nối bằng **CẶP
        //    `(DrvTestPlateNo, DealerCode)`** — biển số xe lái thử **không duy nhất toàn hệ thống**.
        // 🔴 Trả **cột trùng tên từ hai bảng**: `mcm.ModelCode` (model của lượt lái thử) **và**
        //    `mcdt.ModelCode` (model của **xe** lái thử) — nguồn **không** đổi bí danh ⇒ trong `DataTable`
        //    cột sau **đè** cột trước. Port tách rõ `ddtModelCode` / `mcdtModelCode`, ghi ở `dupColumnNote`.
        app.MapGet("/api/icic/drivetests", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? phoneNo) =>
        {
            // 🔴 GUARD "CẤM TÌM RỖNG" — ranh giới thật của kênh này.
            var phone = (phoneNo ?? "").Trim();
            if (phone.Length == 0)
                return Results.BadRequest(new
                {
                    error = "DLR_DriveTest_ICIC_ConditonListIsEmpty",   // giữ nguyên lỗi chính tả của nguồn
                    ErrDesc = "Điều kiện tìm kiếm trống!",
                    guardNote = "Doi tac BAT BUOC phai biet SO DIEN THOAI moi tra duoc - day moi la ranh gioi that, KHONG phai RBAC. Cung y do voi hat giong 'AND (1=2 ...)' o #B103 nhung lam bang guard o tang C#."
                });

            var custs = await db.DealerCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var custByCode = custs.GroupBy(c => c.CustomerCode).ToDictionary(g => g.Key, g => g.First());
            // `inner join DLS_DealerCustomer` + lọc theo số điện thoại.
            var matchCust = custs.Where(c => (c.PhoneNo ?? "").Contains(phone, StringComparison.OrdinalIgnoreCase))
                .Select(c => c.CustomerCode).ToHashSet();

            var q = db.DriveTests.Where(d => d.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
                q = q.Where(d => d.DealerCode == dealerCode.Trim().ToUpperInvariant());
            var all = await q.AsNoTracking().ToListAsync();
            var beforeCust = all.Count;
            // `inner join` ở CẢ HAI bước ⇒ lượt không gắn khách hàng bị LOẠI HẲN.
            all = all.Where(d => d.CustomerCode != null && matchCust.Contains(d.CustomerCode)).ToList();
            var droppedNoCustomer = beforeCust - all.Count;

            var dealers = (await db.Dealers.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.DealerCode, x.DealerName }).ToListAsync())
                .GroupBy(x => x.DealerCode).ToDictionary(g => g.Key, g => g.First().DealerName);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId)
                .Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);
            // `left join Mst_CarDriverTest` theo CẶP (DrvTestPlateNo, DealerCode).
            var drvCars = (await db.CarDriverTests.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => (x.DrvTestPlateNo, x.DealerCode)).ToDictionary(g => g.Key, g => g.First());

            // `inner join Mst_Dealer` + `inner join Mst_CarModel` ⇒ thiếu danh mục là LOẠI dòng.
            var beforeCat = all.Count;
            all = all.Where(d => d.DealerCode != null && dealers.ContainsKey(d.DealerCode)
                                 && models.ContainsKey(d.TestModelCode)).ToList();
            var droppedNoCatalog = beforeCat - all.Count;

            var items = all.OrderBy(d => d.DealerCode).ThenBy(d => d.DriveTestCode, StringComparer.Ordinal)
                .Select(d =>
                {
                    custByCode.TryGetValue(d.CustomerCode ?? "", out var ddc);
                    drvCars.TryGetValue((d.DrvTestPlateNo ?? "", d.DealerCode ?? ""), out var mcdt);
                    return new
                    {
                        ddtDriveTestCode = d.DriveTestCode, ddtDealerCode = d.DealerCode,
                        mdDealerName = dealers.TryGetValue(d.DealerCode ?? "", out var dn) ? dn : null,
                        // 🔴 Nguồn trả HAI cột cùng tên `ModelCode` — tách rõ ở port.
                        ddtModelCode = d.TestModelCode,
                        mcmModelName = models.TryGetValue(d.TestModelCode, out var mn) ? mn : null,
                        ddtDriveDate = d.DriveDate, ddtDriverTestType = d.DriverTestType,
                        ddcFullName = ddc?.FullName, ddcFullNameEN = ddc?.FullNameEN,
                        ddcAddress = ddc?.Address, ddcPhoneNo = ddc?.PhoneNo, ddcTaxCode = ddc?.TaxCode,
                        ddcEmail = ddc?.Email, ddcIDCardNo = ddc?.IDCardNo, ddcIDCardType = ddc?.IDCardType,
                        ddcProvinceCode = ddc?.ProvinceCode,
                        mcdtDrvTestPlateNo = mcdt?.DrvTestPlateNo, mcdtSpecCode = mcdt?.SpecCode,
                        mcdtModelCode = mcdt?.ModelCode, mcdtColorCode = mcdt?.ColorCode,
                        mcdtDrvTestVIN = mcdt?.DrvTestVIN, mcdtDrvTestEngineNo = mcdt?.DrvTestEngineNo
                    };
                }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items, droppedNoCustomer, droppedNoCatalog,
                rbacCorrection = "SUA LAI KET LUAN CUA BANG QUET #B104: ham nay KHONG phai bien the 4 (hang cung) ma la BIEN THE 2 - khai ma KHONG dung. Nguon bind '@strBUPatternOfUser' = 'HTC%' NHUNG mySql_DLR_DriveTest_ICIC() KHONG he chua @strBUPatternOfUser (inner join Mst_Dealer md chi noi on md.DealerCode = t.DealerCode). Dung theo luat dem cua chinh minh: count = 1 = chi dong bind => bien the 2. Luc quet toi suy tu GIA TRI BIND thay vi kiem SQL CO DUNG KHONG.",
                rbacImpact = "He qua thuc te: KHONG co bat ky loc pham vi nao, ke ca loc sai - kenh ICIC thay MOI dai ly. Nhung xem guardNote: ranh gioi that la bat buoc phai biet SO DIEN THOAI.",
                emptySearchGuard = "if (IsNullOrEmpty(strPhoneNoConditionList)) throw DLR_DriveTest_ICIC_ConditonListIsEmpty (ten hang LOI CHINH TA 'Conditon' - giu nguyen de doi chieu log), kem ErrDesc 'Dieu kien tim kiem trong!'.",
                joinShapeNote = "inner join DLS_DealerCustomer o CA HAI buoc (loc va lay du lieu) => luot lai thu KHONG gan khach hang bi LOAI HAN. inner join Mst_Dealer + inner join Mst_CarModel cung loai dong thieu danh muc. left join Mst_CarDriverTest noi bang CAP (DrvTestPlateNo, DealerCode) - bien so xe lai thu KHONG duy nhat toan he thong.",
                dupColumnNote = "Nguon tra HAI cot cung ten 'ModelCode' - mcm.ModelCode (model cua LUOT lai thu) va mcdt.ModelCode (model cua XE lai thu) - va KHONG doi bi danh => trong DataTable cot sau DE cot truoc. Port tach ro ddtModelCode / mcdtModelCode."
            });
        }).RequireAuthorization();


        // ===== #B106 TRA KHẢO SÁT THEO VIN — KÊNH BẢO HIỂM `ICIC` — `DLSVINSurveyGet_ICIC_New20181115` =====
        // Trace LIVE: WS → `_biz.DLSVINSurveyGet_ICIC_New20181115` (`BizHTC.DealerSales.cs:5330`).
        //   3B đo thật, **khớp cả 2 máy**: start=5330 md5 `c99db90ad301711ea155f09d21c03a0d`.
        // 🔴 **RBAC — BIẾN THỂ 1 (`left join` MANG ĐIỀU KIỆN), 5 CHỖ TRONG CÙNG HÀM**; **sửa tiếp** bảng quét
        //    #B104 (tôi ghi là biến thể 4 vì thấy bind hằng `"HTC%"`, nhưng bước 3 cho kết quả khác):
        //      `**left** join Mst_Dealer md --//[mylock] -- **Must inner join** to filter AbilityOfUser`
        //      `    on cc.DealerCode = md.DealerCode`
        //      `    and (md.BUCode like @strBUPatternOfUser)`
        //    ⇒ điều kiện BU nằm trong `on` của **`left join`** ⇒ **chỉ BỎ GHÉP**, **KHÔNG loại dòng**.
        //      Chú thích ngay trên **nói rõ phải `inner join`** — đây là ca giống hệt **#B45**.
        //    Cộng thêm: giá trị bind là **hằng `"HTC%"`** ⇒ **hai lỗi chồng nhau** (sai giá trị **và** sai
        //      loại join). Dù có đổi thành `inner join` thì vẫn lọc theo hằng, không theo quyền thật.
        // 🔴 **ĐIỀU KIỆN "CHƯA CÓ GIAO DỊCH" VIẾT SAI PHẠM VI** (`:5552`):
        //      `and ( (DealNo is not null … and ddFlagInitDeal = '0' and ddDealerCodeBuyer is null)`
        //      `      or ( (select count(*) from #tbl_Car_VIN dd) = 1 )  -- Chưa có giao dịch  )`
        //    Ý đồ: VIN **chưa có giao dịch** thì vẫn trả về. Nhưng vế `or` **đếm TOÀN BẢNG TẠM**, không đếm
        //    theo VIN ⇒ **chỉ đúng khi tra ĐÚNG MỘT VIN**; tra nhiều VIN thì vế này **không bao giờ đúng**
        //    và xe chưa có giao dịch **bị loại**. Port giữ nguyên ngữ nghĩa, trả `singleVinFallbackApplied`.
        // 🔴 Hai điều kiện `-- and (dd.FlagInitDeal='0')` / `-- and (dd.DealerCodeBuyer is null)` **bị comment**
        //    ở khối `#tbl_Car_VIN` nhưng lại **xuất hiện lại** trong `where` của câu select sau ⇒ **không mất**,
        //    chỉ **dời chỗ**. Đọc thiếu một trong hai chỗ là kết luận sai về bộ lọc.
        // 🔴 Kết quả ghép bằng **`union all`** (không distinct) giữa nhánh "có giao dịch" và nhánh khác.
        app.MapGet("/api/icic/vinsurveys", async (
            AppDbContext db, ITenantContext t,
            string? carId, string? vin, string? dealNo, string? dealerCode,
            string? enforceBuScope, string? buPatternOfUser) =>
        {
            const string Hardcoded = "HTC%";
            var realPattern = (buPatternOfUser ?? "").Trim();
            var applied = (enforceBuScope == "1" && realPattern.Length > 0) ? realPattern : Hardcoded;
            var prefix = applied.TrimEnd('%').ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.BUCode, d.DealerName }).ToListAsync();
            var inScope = dealers.Where(d => (d.BUCode ?? "").ToUpperInvariant().StartsWith(prefix))
                .Select(d => d.DealerCode).ToHashSet();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(vin)) cars = cars.Where(c => c.VIN == vin.Trim().ToUpperInvariant()).ToList();
            if (!string.IsNullOrWhiteSpace(carId)) cars = cars.Where(c => c.VIN == carId.Trim().ToUpperInvariant()).ToList();

            var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealById = deals.ToDictionary(d => d.Id);
            var lines = await db.DealerDealDetails.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var lineByCar = lines.GroupBy(l => l.CarId).ToDictionary(g => g.Key, g => g.First());

            // 🔴 `left join Mst_Dealer` mang điều kiện BU ⇒ CHỈ BỎ GHÉP, KHÔNG loại dòng.
            //    Đếm được số dòng "đáng lẽ bị loại nếu đúng là inner join".
            var outOfScopeCount = 0;
            var rows = cars.Select(c =>
            {
                lineByCar.TryGetValue(c.VIN, out var ln);
                DealerDeal? dd = null;
                if (ln is not null) dealById.TryGetValue(ln.DealId, out dd);
                var dlrOk = c.DealerCode != null && inScope.Contains(c.DealerCode);
                if (!dlrOk) outOfScopeCount++;
                return new
                {
                    Car = c, Line = ln, Deal = dd,
                    // md.* chỉ có khi ghép được — đúng ngữ nghĩa left join.
                    DealerName = dlrOk ? dealers.FirstOrDefault(d => d.DealerCode == c.DealerCode)?.DealerName : null
                };
            }).ToList();

            if (!string.IsNullOrWhiteSpace(dealNo))
                rows = rows.Where(x => x.Deal?.DealNo == dealNo.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(dealerCode))
                rows = rows.Where(x => x.Car.DealerCode == dealerCode.Trim().ToUpperInvariant()).ToList();

            // 🔴 Vế `or (count(*) = 1)` — chỉ đúng khi bảng tạm có ĐÚNG MỘT dòng.
            var singleVinFallbackApplied = rows.Count == 1;
            var filtered = rows.Where(x =>
                (x.Deal is not null && x.Deal.FlagInitDeal == "0"
                    && string.IsNullOrEmpty(x.Deal.DealerCodeBuyer))
                || singleVinFallbackApplied).ToList();

            var surveys = (await db.DlsVinSurveys.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.VIN).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId)
                .Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);

            var items = filtered.Select(x =>
            {
                surveys.TryGetValue(x.Car.VIN, out var sv);
                return new
                {
                    cvVIN = x.Car.VIN, ccCarId = x.Car.VIN,
                    cvModelCode = x.Car.ModelCode,
                    mcmModelName = models.TryGetValue(x.Car.ModelCode ?? "", out var mn) ? mn : null,
                    cvSpecCode = x.Car.SpecCode, cvColorCode = x.Car.ColorCode,
                    ccDealerCode = x.Car.DealerCode, mdDealerName = x.DealerName,
                    ddDealNo = x.Deal?.DealNo, ddFlagInitDeal = x.Deal?.FlagInitDeal,
                    ddDealerCodeBuyer = x.Deal?.DealerCodeBuyer,
                    dddDeliveryDate = x.Line?.DeliveryDate,
                    dvContactDate = sv?.ContactDate, dvSurveyGmail = sv?.SurveyGmail, dvNote = sv?.Note,
                    dvSurvey1 = sv?.Survey1, dvSurvey2 = sv?.Survey2, dvSurvey3 = sv?.Survey3,
                    dvSurvey4 = sv?.Survey4, dvSurvey5 = sv?.Survey5, dvSurvey6 = sv?.Survey6
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                buPatternApplied = applied, buPatternHardcoded = Hardcoded,
                outOfScopeCount, singleVinFallbackApplied,
                rbacCorrection = "SUA TIEP bang quet #B104: ham nay la BIEN THE 1 (left join MANG DIEU KIEN), khong phai bien the 4. Nguon viet 'LEFT join Mst_Dealer md ... on cc.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)' - 5 CHO trong cung ham - kem chu thich noi ro 'Must INNER join to filter AbilityOfUser'. Dieu kien BU nam trong 'on' cua LEFT JOIN => CHI BO GHEP, KHONG LOAI DONG. Ca giong het #B45.",
                rbacDoubleFaultNote = "HAI LOI CHONG NHAU: (1) sai LOAI JOIN (left thay vi inner) => khong loc gi; (2) sai GIA TRI BIND (hang 'HTC%' thay vi drAbilityOfUser['BUPattern']). Du co doi thanh inner join thi VAN loc theo hang, khong theo quyen that. => vi tri trong thang uu tien nam giua bien the 1 va bien the 4.",
                singleVinQuirk = "Dieu kien 'CHUA CO GIAO DICH' viet SAI PHAM VI (:5552): 'or ( (select count(*) from #tbl_Car_VIN dd) = 1 )'. Y do la VIN chua co giao dich thi van tra ve, nhung ve or DEM TOAN BANG TAM chu khong dem theo VIN => CHI DUNG khi tra DUNG MOT VIN; tra nhieu VIN thi ve nay KHONG BAO GIO dung va xe chua co giao dich BI LOAI. Da tra co singleVinFallbackApplied.",
                movedConditionNote = "Hai dieu kien '-- and (dd.FlagInitDeal=0)' / '-- and (dd.DealerCodeBuyer is null)' BI COMMENT o khoi #tbl_Car_VIN nhung XUAT HIEN LAI trong where cua cau select sau => KHONG MAT, chi DOI CHO. Doc thieu mot trong hai cho la ket luan sai ve bo loc.",
                unionAllNote = "Ket qua ghep bang union all (khong distinct) giua nhanh 'co giao dich' va nhanh khac."
            });
        }).RequireAuthorization();


        // ===== #B107 TRA GIAO DỊCH BÁN LẺ — KÊNH BẢO HIỂM `ICIC` — `DealerSalesDealGet_ICIC_New20181115` =====
        // Trace LIVE: WS → `_biz.DealerSalesDealGet_ICIC_New20181115` (`BizHTC.DealerSales.cs:5833`).
        //   3B đo thật, **khớp cả 2 máy**: start=5833 md5 `0f1316ef7da1365321016e8812e13722`.
        // ✅ **BƯỚC 3 XÁC NHẬN: dòng này của bảng quét #B104 GHI ĐÚNG — thật sự là BIẾN THỂ 4** (khác #B105,
        //    #B106 vốn bị tôi phân loại sai): `alParamsCoupleSql.AddRange({ "@strBUPatternOfUser", **"HTC%"** })`
        //    và SQL **có dùng thật** trong **`INNER` join**:
        //      `inner join Mst_Dealer md --//[mylock] -- Must inner join to filter AbilityOfUser`
        //      `    on dlsd.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)`
        //    ⇒ **có lọc, nhưng lọc theo HẰNG** ⇒ đối tác ICIC thấy **toàn bộ nhóm HTC**, và người dùng ngoài
        //      nhóm HTC **không thấy gì**. Ca thứ 19, cùng khuôn #B84/#B102 — **ƯU TIÊN 2**.
        //    ⚠️ Ngay trên đó, dòng lấy quyền thật **bị comment**: `//DataRow drAbilityOfUser =
        //      myCommon_GetAbilityOfUser(strPartnerUserCode);//20150918` — có **dấu ngày 2015-09-18**,
        //      cho thấy đây là **thay đổi CÓ CHỦ Ý** chứ không phải code dở dang.
        // 🔴 **Phân trang: bản `Row_Number()` bị COMMENT, bản đang chạy dùng bảng tạm hai bước**
        //    (`#tbl_DLS_Deal_Filter_Draft` → `#tbl_DLS_Deal_Filter` → `#tbl_DLS_Deal_Filter_Idx`).
        //    `MyRowIdx_Start = start + 1` (*"C# based from 0 but SqlIdx based from 1"*); `MyCount` đếm
        //    **trước** khi cắt trang.
        // 🔴 Lọc gốc `#tbl_DLS_Deal_Filter_Draft` nối tới **`DLS_VINSurvey`** qua `Car_Car → Car_VIN → VIN`
        //    ⇒ kênh bảo hiểm tra giao dịch **theo trạng thái khảo sát**. Ba vai khách hàng (Buyer/Holder/
        //    Driver) + `Dlr_Contract` + `Mst_SalesMan` được ghép ở bước lấy dữ liệu, tất cả **`left join`**.
        // 🔴 Bảng đính kèm `DLS_DealAttachFile` nối bằng **`inner join`** ⇒ chỉ ra giao dịch **CÓ file**.
        app.MapGet("/api/icic/deals", async (
            AppDbContext db, ITenantContext t,
            string? dealNo, string? dealerCode, string? customerCodeBuyer, string? vin,
            DateTime? dealDateFrom, DateTime? dealDateTo, string? statusAnswer,
            int? recordStart, int? recordCount, string? enforceBuScope, string? buPatternOfUser) =>
        {
            var start = Math.Max(0, recordStart ?? 0);
            var count = Math.Clamp(recordCount ?? 200, 1, 1000);

            const string Hardcoded = "HTC%";
            var realPattern = (buPatternOfUser ?? "").Trim();
            var applied = (enforceBuScope == "1" && realPattern.Length > 0) ? realPattern : Hardcoded;
            var prefix = applied.TrimEnd('%').ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode }).ToListAsync();
            // `INNER join Mst_Dealer … and (md.BUCode like @strBUPatternOfUser)` — CÓ lọc, nhưng theo HẰNG.
            var inScope = dealers.Where(d => (d.BUCode ?? "").ToUpperInvariant().StartsWith(prefix))
                .Select(d => d.DealerCode).ToHashSet();

            var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var beforeScope = deals.Count;
            deals = deals.Where(d => d.DealerCode != null && inScope.Contains(d.DealerCode)).ToList();
            var droppedOutOfScope = beforeScope - deals.Count;

            if (!string.IsNullOrWhiteSpace(dealNo)) deals = deals.Where(d => d.DealNo == dealNo.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(dealerCode)) deals = deals.Where(d => d.DealerCode == dealerCode.Trim().ToUpperInvariant()).ToList();
            if (!string.IsNullOrWhiteSpace(customerCodeBuyer)) deals = deals.Where(d => d.CustomerCodeBuyer == customerCodeBuyer.Trim().ToUpperInvariant()).ToList();
            if (dealDateFrom is not null) deals = deals.Where(d => d.DealDate >= dealDateFrom).ToList();
            if (dealDateTo is not null) deals = deals.Where(d => d.DealDate <= dealDateTo).ToList();
            var dealById = deals.ToDictionary(d => d.Id);

            var lines = (await db.DealerDealDetails.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(l => dealById.ContainsKey(l.DealId)).ToList();
            if (!string.IsNullOrWhiteSpace(vin))
                lines = lines.Where(l => l.CarId == vin.Trim().ToUpperInvariant()).ToList();

            // Nối tới khảo sát VIN — lý do kênh bảo hiểm dùng hàm này.
            var surveys = (await db.DlsVinSurveys.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.VIN).ToDictionary(g => g.Key, g => g.First());
            if (!string.IsNullOrWhiteSpace(statusAnswer))
            {
                var sa = statusAnswer.Trim();
                lines = lines.Where(l => l.CarId != null && surveys.TryGetValue(l.CarId, out var s)
                                         && (s.StatusAnswer ?? "") == sa).ToList();
            }

            var keepDealIds = lines.Select(l => l.DealId).ToHashSet();
            var frame = deals.Where(d => keepDealIds.Contains(d.Id))
                .OrderByDescending(d => d.DealNo, StringComparer.Ordinal).ToList();

            var myCount = frame.Count;                        // `MyCount` đếm TRƯỚC khi cắt trang
            var page = frame.Skip(start).Take(count).ToList();

            var custs = (await db.DealerCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.DealerCode, c.CustomerCode)).ToDictionary(g => g.Key, g => g.First());
            var contracts = (await db.DlrContracts.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.DlrContractNo, c.SalesManCode }).ToListAsync())
                .GroupBy(c => c.DlrContractNo).ToDictionary(g => g.Key, g => g.First());
            var salesmen = (await db.SalesMen.Where(s => s.OrgId == t.OrgId)
                .Select(s => new { s.SalesManCode, s.SalesManName }).ToListAsync())
                .GroupBy(s => s.SalesManCode).ToDictionary(g => g.Key, g => g.First().SalesManName);

            var items = page.Select(d =>
            {
                custs.TryGetValue((d.DealerCode ?? "", d.CustomerCodeBuyer ?? ""), out var buyer);
                custs.TryGetValue((d.DealerCode ?? "", d.CustomerCodeHolder ?? ""), out var holder);
                custs.TryGetValue((d.DealerCode ?? "", d.CustomerCodeDriver ?? ""), out var driver);
                contracts.TryGetValue(d.DlrContractNo ?? "", out var ctr);
                var myLines = lines.Where(l => l.DealId == d.Id).ToList();
                return new
                {
                    dlsdDealNo = d.DealNo, dlsdDealNoUser = d.DealNoUser, dlsdDealDate = d.DealDate,
                    dlsdDealerCode = d.DealerCode,
                    mdDealerName = dealers.FirstOrDefault(x => x.DealerCode == d.DealerCode)?.DealerName,
                    dlsdDealerCodeBuyer = d.DealerCodeBuyer, dlsdSalesType = d.SalesType,
                    dlsdFlagInitDeal = d.FlagInitDeal, dlsdCtmCareFlag = d.CtmCareFlag,
                    dlsdc_Buyer_FullName = buyer?.FullName, dlsdc_Buyer_PhoneNo = buyer?.PhoneNo,
                    dlsdc_Holder_FullName = holder?.FullName, dlsdc_Holder_PhoneNo = holder?.PhoneNo,
                    dlsdc_Driver_FullName = driver?.FullName, dlsdc_Driver_PhoneNo = driver?.PhoneNo,
                    dctDlrContractNo = d.DlrContractNo,
                    dsmSMCode = ctr?.SalesManCode,
                    dsmSMName = ctr?.SalesManCode is not null && salesmen.TryGetValue(ctr.SalesManCode, out var sn) ? sn : null,
                    cars = myLines.Select(l =>
                    {
                        surveys.TryGetValue(l.CarId ?? "", out var sv);
                        return new
                        {
                            dlsddCarId = l.CarId, dlsddPlateNo = l.PlateNo,
                            dlsddDeliveryDate = l.DeliveryDate, dlsddFlagCurrent = l.FlagCurrent,
                            dlsvsStatusAnswer = sv?.StatusAnswer, dlsvsContactDate = sv?.ContactDate
                        };
                    }).ToList()
                };
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                buPatternApplied = applied, buPatternHardcoded = Hardcoded, droppedOutOfScope,
                sweepRowConfirmed = "BUOC 3 XAC NHAN dong nay cua bang quet #B104 GHI DUNG - that su la BIEN THE 4 (khac #B105/#B106 von bi phan loai sai): bind hang 'HTC%' VA SQL CO DUNG THAT trong INNER join (on dlsd.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)). => CO loc, nhung loc theo HANG.",
                rbacImpact = "Doi tac ICIC thay TOAN BO nhom HTC; nguoi dung ngoai nhom HTC KHONG THAY GI. Ca thu 19, cung khuon #B84/#B102 - UU TIEN 2.",
                commentedAbilityNote = "Ngay tren dong bind, dong lay quyen that BI COMMENT: '//DataRow drAbilityOfUser = myCommon_GetAbilityOfUser(strPartnerUserCode);//20150918' - co DAU NGAY 2015-09-18, cho thay day la THAY DOI CO CHU Y chu khong phai code do dang.",
                pagingNote = "Ban Row_Number() BI COMMENT; ban dang chay dung bang tam HAI BUOC (#tbl_DLS_Deal_Filter_Draft -> #tbl_DLS_Deal_Filter -> #tbl_DLS_Deal_Filter_Idx). MyRowIdx_Start = start + 1; MyCount dem TRUOC khi cat trang.",
                surveyJoinNote = "Loc goc noi toi DLS_VINSurvey qua Car_Car -> Car_VIN -> VIN => kenh bao hiem tra giao dich THEO TRANG THAI KHAO SAT. Ba vai khach hang (Buyer/Holder/Driver) + Dlr_Contract + Mst_SalesMan ghep o buoc lay du lieu, tat ca LEFT JOIN.",
                attachFileNote = "Bang dinh kem DLS_DealAttachFile noi bang INNER JOIN => chi ra giao dich CO FILE. (Chua port bang dinh kem - MiniHTC thieu bang nay.)"
            });
        }).RequireAuthorization();


        // ===== #B104 KÊNH NGOÀI `OS_` GHI NGÀY XÁC NHẬN BẢO HÀNH — `OS_DLS_DealDetailUpdate` =====
        // Trace LIVE: WS → **`_biz.OS_DLS_DealDetailUpdate`** (`Biz.HTC.WH.cs:94818`).
        //   3B đo thật, **khớp cả 2 máy** (`start` lệch 94818/94823 — bình thường): md5
        //   `25620f63ffb5175057f9b84af620f8c9`.
        // 🔴🔴🔴 **CA GHI ĐẦU TIÊN TRONG HỒ SƠ RBAC — VÀ LÀ CA KHÔNG CÓ BẤT KỲ KIỂM PHẠM VI NÀO.**
        //    18 ca trước đều là hàm **ĐỌC**. Hàm này **GHI**, trên **kênh ngoài `OS_`**, và:
        //      · `//DataRow drAbilityOfUser = myCommon_GetAbilityOfUser(strPartnerUserCode);` ← **BỊ COMMENT**
        //        ⇒ **không hề lấy quyền người gọi**;
        //      · **không** có `myCommon_CheckHTCDirect` / `myCommon_CheckDealer` /
        //        `myCommon_CheckAccessDealerData` / `myCommon_CheckUpdateDealerData` — **không guard nào**;
        //      · `grep -c "strBUPatternOfUser"` trong thân = **0**;
        //      · ghi thẳng theo `(DealNo, CarId)` **do client gửi lên**, vào **cả `_dbMain` và `_dbWH`**.
        //    ⇒ **Ai gọi được kênh `OS_` đều ghi được `CusConfirmedWarrantyDate` lên BẤT KỲ giao dịch nào
        //      của BẤT KỲ đại lý nào.** 📌 **Nâng lên ƯU TIÊN 0** — trên cả #B101/#B103 (vốn chỉ là ĐỌC).
        //    Port **giữ đúng nguồn** nhưng mở cờ **`enforceBuScope=1`** (kèm `buPatternOfUser`) để ép phạm vi;
        //    trả `rbacNoScopeCheck = true` để không ai hiểu nhầm là đã có kiểm. **KHÔNG tự bịt.**
        // 🔴 **GUARD GHI-MỘT-LẦN (idempotent NGƯỢC)**: `if (!IsNullOrEmpty(Rows[0]["CusConfirmedWarrantyDate"]))
        //    throw CommonAppData_CusConfirmedWarrantyDateFound` ⇒ **đã có giá trị thì KHÔNG ghi đè**, ném lỗi.
        //    ⚠️ Khác hẳn khuôn "duyệt lại được" của #B81. Đây là **ghi một lần, vĩnh viễn** — và cũng là
        //      thứ **duy nhất** hạn chế thiệt hại của lỗ hổng trên (chỉ ghi được lên dòng **chưa có** ngày).
        // 🔴 `alColumnEffective` **đúng MỘT cột**: `CusConfirmedWarrantyDate`. Không `LogLU*`, không dấu vết
        //    người ghi ⇒ **không truy được ai đã ghi** qua kênh ngoài. Ghi nhận, không tự thêm cột.
        app.MapPost("/api/os/dealdetails/confirm-warranty", async (
            OsDealDetailConfirmWarrantyDto dto, AppDbContext db, ITenantContext t,
            string? enforceBuScope, string? buPatternOfUser) =>
        {
            var dealNo = (dto.DealNo ?? "").Trim();
            var carId = (dto.CarId ?? "").Trim().ToUpperInvariant();
            if (dealNo.Length == 0 || carId.Length == 0)
                return Results.BadRequest(new { error = "OS_DLS_DealDetailUpdate_InvalidKey", check = new { DealNo = dealNo, CarId = carId } });
            if (dto.CusConfirmedWarrantyDate is null)
                return Results.BadRequest(new { error = "OS_DLS_DealDetailUpdate_InvalidCusConfirmedWarrantyDate" });

            var deal = await db.DealerDeals.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealNo == dealNo);
            if (deal is null)
                return Results.NotFound(new { error = "DLS_Deal_NotExist", check = new { DealNo = dealNo } });

            // Nguồn KHÔNG kiểm phạm vi — chỉ ép khi bật cờ, và luôn ĐO được.
            var realPattern = (buPatternOfUser ?? "").Trim();
            var dealer = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == deal.DealerCode);
            var inScope = realPattern.Length == 0
                || (dealer?.BUCode ?? "").ToUpperInvariant().StartsWith(realPattern.TrimEnd('%').ToUpperInvariant());
            if (enforceBuScope == "1" && !inScope)
                return Results.BadRequest(new
                {
                    error = "Common_AccessDealerDataDenied",
                    check = new { DealNo = dealNo, deal.DealerCode, BUCode = dealer?.BUCode, BUPatternOfUser = realPattern },
                    note = "Nguon KHONG co kiem nay - day la co enforceBuScope=1 do MiniHTC mo them de bit duoc khi nghiep vu quyet dinh."
                });

            var line = await db.DealerDealDetails
                .FirstOrDefaultAsync(l => l.OrgId == t.OrgId && l.DealId == deal.Id && l.CarId == carId);
            if (line is null)
                return Results.NotFound(new { error = "DLS_DealDetail_NotExist", check = new { DealNo = dealNo, CarId = carId } });

            // 🔴 GUARD GHI-MỘT-LẦN: đã có giá trị ⇒ NÉM, không ghi đè.
            if (line.CusConfirmedWarrantyDate is not null)
                return Results.BadRequest(new
                {
                    error = "CommonAppData_CusConfirmedWarrantyDateFound",
                    check = new { strDealNo = dealNo, strCarId = carId, strCusConfirmedWarrantyDate = line.CusConfirmedWarrantyDate },
                    writeOnceNote = "GUARD GHI-MOT-LAN: da co gia tri thi KHONG ghi de, nguon NEM loi. Khac han khuon 'duyet lai duoc' cua #B81."
                });

            // `alColumnEffective` đúng MỘT cột — không LogLU*, không dấu vết người ghi.
            line.CusConfirmedWarrantyDate = dto.CusConfirmedWarrantyDate;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                dealNo, carId, line.CusConfirmedWarrantyDate,
                dealerCode = deal.DealerCode,
                rbacNoScopeCheck = enforceBuScope != "1",
                buScopeEnforced = enforceBuScope == "1",
                rbacHole = "CA GHI DAU TIEN TRONG HO SO RBAC - VA LA CA KHONG CO BAT KY KIEM PHAM VI NAO. 18 ca truoc deu la ham DOC. Ham nay GHI, tren KENH NGOAI 'OS_', va: (a) dong '//DataRow drAbilityOfUser = myCommon_GetAbilityOfUser(strPartnerUserCode);' BI COMMENT => khong he lay quyen nguoi goi; (b) KHONG co myCommon_CheckHTCDirect / CheckDealer / CheckAccessDealerData / CheckUpdateDealerData nao; (c) grep -c 'strBUPatternOfUser' trong than = 0; (d) ghi thang theo (DealNo, CarId) DO CLIENT GUI LEN, vao CA _dbMain va _dbWH.",
                rbacImpact = "Ai goi duoc kenh OS_ deu ghi duoc CusConfirmedWarrantyDate len BAT KY giao dich nao cua BAT KY dai ly nao. NANG LEN UU TIEN 0 - tren ca #B101/#B103 (von chi la DOC). Thiet hai bi han che DUY NHAT boi guard ghi-mot-lan (chi ghi duoc len dong CHUA co ngay).",
                writeOnceNote = "GUARD GHI-MOT-LAN (idempotent NGUOC): da co gia tri => NEM CommonAppData_CusConfirmedWarrantyDateFound, KHONG ghi de. Khac han khuon 'duyet lai duoc' cua #B81.",
                noAuditTrailNote = "alColumnEffective dung MOT cot: CusConfirmedWarrantyDate. KHONG LogLUDateTime/LogLUBy => KHONG TRUY DUOC AI DA GHI qua kenh ngoai. Ghi nhan; khong tu them cot.",
                portNote = "Port GIU DUNG nguon; co enforceBuScope=1 (kem buPatternOfUser) la MiniHTC MO THEM de bit duoc khi nghiep vu quyet dinh. KHONG tu bit."
            });
        }).RequireAuthorization();


        // ===== #B97 THÔNG TIN NGƯỜI DÙNG ĐANG ĐĂNG NHẬP — `SysGetUser_ForCurrentUser_New20181115` =====
        // Trace LIVE: WS → `_biz.SysGetUser_ForCurrentUser_New20181115` (`BizHTC.System.cs:202`).
        //   3B đo thật, **khớp cả 2 máy**: start=202 md5 `d8dfab486c1899d56f9e59cbf9c5a077`.
        // 🔴🔴 **MẬT KHẨU KHÔNG BAO GIỜ TRẢ VỀ THẬT — luôn là hằng che**:
        //    `mySql_GetClauseColumnForSysUserInfo` (`BizHTC.System.cs`) sinh cột
        //    **`N'{TConst.HTCConst.PasswordTemplate}' UserPassword`** = **`"********"`** (`Const.Main.cs:321`)
        //    ⇒ **hằng chuỗi trong SELECT**, KHÔNG đọc cột mật khẩu. Đây là **guard bảo mật của nguồn**;
        //    port **tuyệt đối không** trả `UserPasswordHash`.
        // 🔴 **`and t.PartnerCode not in (@strPartnerCode)` với `@strPartnerCode = TConst.Sys_Partner.Web`
        //    = `"WEBHTC"`** (`Const.Main.cs:1250`) — **rất phản trực giác, đọc kỹ ba điểm**:
        //      · tên tham số là `@strPartnerCode` nhưng dùng để **LOẠI TRỪ** (`not in`), không phải để lọc-theo;
        //      · giá trị **KHÔNG** phải partner của phiên đăng nhập mà là **hằng `"WEBHTC"`**;
        //      · ⇒ nếu chính người dùng hiện tại thuộc partner **`WEBHTC`** thì hàm trả **RỖNG** —
        //        "thông tin người dùng hiện tại" **không có**. Đó là hành vi THẬT, không phải lỗi.
        //    Port giữ nguyên và trả cờ `excludedByWebPartner` để phân biệt "không tìm thấy" với "bị loại".
        // 🔴 **`left join Mst_Dealer md … , md.*`** — trả **TOÀN BỘ** cột đại lý kèm theo, và là `left join`
        //    thật: người dùng **không gắn đại lý** vẫn ra dòng, phần `md.*` để trống.
        // 🔴 Các cột người dùng được **đổi bí danh có tiền tố `SU`** (`SUDealerCode`, `SUBankCode`,
        //    `SUFlagActive`, `SUTransporterCode`, `SUInsCompanyCode`) — **cố ý** để không đè cột cùng tên
        //    của `md.*` khi ghép hai bảng. Port giữ đúng bí danh (cùng khuôn tiền tố `mcc_` ở #B93).
        // ⚠️ `@strBUPatternOfUser` được bind nhưng **không dùng** — RBAC biến thể 2, ca thứ 14. Ở đây tác hại
        //    bằng 0 vì mệnh đề `t.UserCode = @strPartnerUserCode` đã khoá về **đúng một** người dùng.
        app.MapGet("/api/sysusers/current", async (
            AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal principal, string? userCode) =>
        {
            var code = string.IsNullOrWhiteSpace(userCode)
                ? (principal.Identity?.Name ?? principal.FindFirst("email")?.Value ?? "")
                : userCode.Trim();
            if (code.Length == 0)
                return Results.BadRequest(new { error = "SysGetUser_ForCurrentUser_InvalidUserCode" });

            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode == code);
            if (u is null)
                return Results.NotFound(new { error = "Sys_User_NotExist", check = new { UserCode = code } });

            // 🔴 `and t.PartnerCode not in ('WEBHTC')` — LOẠI, không phải lọc-theo.
            const string PartnerWeb = "WEBHTC";                      // `TConst.Sys_Partner.Web`
            if (string.Equals(u.PartnerCode ?? "", PartnerWeb, StringComparison.OrdinalIgnoreCase))
                return Results.Ok(new
                {
                    count = 0, items = Array.Empty<object>(),
                    excludedByWebPartner = true,
                    excludeNote = "Nguon co 'and t.PartnerCode not in (@strPartnerCode)' voi @strPartnerCode = TConst.Sys_Partner.Web = 'WEBHTC' => nguoi dung thuoc partner WEBHTC bi LOAI, ham tra RONG. Hanh vi THAT, khong phai loi."
                });

            // `left join Mst_Dealer` — LEFT thật: không gắn đại lý vẫn ra dòng.
            var md = u.DealerCode is null ? null
                : await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == u.DealerCode);

            return Results.Ok(new
            {
                count = 1,
                items = new[] { new {
                    tUserCode = u.UserCode,
                    tUserName = u.UserName,
                    // 🔴🔴 HẰNG CHE — KHÔNG BAO GIỜ trả mật khẩu thật.
                    UserPassword = "********",
                    SUDealerCode = u.DealerCode, SUBankCode = u.BankCode,
                    tFlagSysAdmin = u.FlagSysAdmin, tFlagSysViewer = u.FlagSysViewer,
                    SUFlagActive = u.FlagActive,
                    SUTransporterCode = u.TransporterCode, SUInsCompanyCode = u.InsCompanyCode,
                    // `md.*` — toàn bộ cột đại lý; null khi không gắn đại lý.
                    mdDealerCode = md?.DealerCode, mdDealerName = md?.DealerName,
                    mdBUCode = md?.BUCode, mdProvinceCode = md?.ProvinceCode,
                    mdFlagActive = md?.FlagActive, mdFlagTCG = md?.FlagTCG
                } },
                excludedByWebPartner = false,
                passwordMaskNote = "MAT KHAU KHONG BAO GIO TRA VE THAT: mySql_GetClauseColumnForSysUserInfo sinh cot N'{PasswordTemplate}' UserPassword = '********' (Const.Main.cs:321) - HANG CHUOI trong SELECT, KHONG doc cot mat khau. Day la GUARD BAO MAT cua nguon; port TUYET DOI khong tra UserPasswordHash.",
                excludeRuleNote = "'and t.PartnerCode not in (@strPartnerCode)' voi @strPartnerCode = 'WEBHTC': ten tham so la @strPartnerCode nhung dung de LOAI TRU (not in), va gia tri KHONG phai partner cua phien dang nhap ma la HANG. Da tra co excludedByWebPartner de phan biet 'khong tim thay' voi 'bi loai'.",
                joinNote = "left join Mst_Dealer md ... , md.* - tra TOAN BO cot dai ly kem theo, va la LEFT THAT: nguoi dung khong gan dai ly VAN ra dong, phan md.* de trong.",
                aliasPrefixNote = "Cac cot nguoi dung doi bi danh co TIEN TO 'SU' (SUDealerCode, SUBankCode, SUFlagActive, SUTransporterCode, SUInsCompanyCode) - CO Y de khong de cot cung ten cua md.* khi ghep hai bang (cung khuon tien to 'mcc_' o #B93).",
                rbacHole = "RBAC bien the 2 (khai ma khong dung), ca thu 14: @strBUPatternOfUser bind nhung khong dung. Tac hai = 0 vi menh de t.UserCode = @strPartnerUserCode da khoa ve DUNG MOT nguoi dung."
            });
        }).RequireAuthorization();


        // merge: gỡ route trùng: app.MapGet("/api/sysobjecttypes", async (AppDbContext db, ITenantContext t, string? objectTypeList) 

        // ===== #B98 DANH MỤC PHÒNG BAN — `Mst_Department_Get_New20181115` =====
        // Trace LIVE: WS → `_biz.Mst_Department_Get_New20181115` (`BizHTC.zzzzCode.cs:6839`);
        //   phía client là `DealerService.GetDepartment(strDepartmentCode)`.
        //   3B đo thật, **khớp cả 2 máy**: start=6839 md5 `21e38c178f9a1e81c64c26e4119c2040`.
        // ⚠️ **Caller-first (luật `C0-…septuagesimustertius`)**: hai hàm liền kề trong **cùng file**
        //    `Mst_SalesManTypeCertificate_Get_New20181115` (`:7240`) và `Mst_Qualification_Get_New20181115`
        //    (`:7465`) **KHÔNG CÓ caller nào** — grep toàn cây chỉ ra chính file đó + bản `Backup/`.
        //    ⇒ **HÀM CHẾT, KHÔNG PORT** (cùng quyết định với `DiscountCreate`/`MstDiscountSave`).
        // 🔴 **Khuôn "lọc rồi tự nối lại"**: `#tbl_Mst_Department_Filter` chỉ giữ **`DepartmentCode`**, rồi
        //    `inner join Mst_Department` lấy `mdpm.*`. Cả hai bước đều `select distinct` — **hai lần** distinct.
        //    ⇒ Bảng có hai dòng trùng `DepartmentCode` nhưng khác cột khác thì **vẫn ra hai dòng** (distinct
        //    thứ hai xét TOÀN BỘ cột). Đừng port thành `DistinctBy(DepartmentCode)`.
        // 🔴 `BuildClauseConditionList` — dấu ngăn **ống `|`** như #B96, không phải dấu phẩy.
        // ⚠️ **RBAC biến thể 2 — ca thứ 15**: `@strBUPatternOfUser` bind nhưng SQL **không dùng**
        //    (danh mục phòng ban không có cột đại lý). Tác hại ~0; ghi để đủ mẫu.
        app.MapGet("/api/departments", async (AppDbContext db, ITenantContext t, string? departmentCodeList) =>
        {
            var codes = SplitConditionList(departmentCodeList);
            var q = db.Departments.Where(d => d.OrgId == t.OrgId);
            if (codes.Count > 0) q = q.Where(d => codes.Contains(d.DepartmentCode));
            // Hai lần `select distinct`, lần sau xét TOÀN BỘ cột ⇒ KHÔNG gộp theo mã.
            var items = (await q.OrderBy(d => d.DepartmentCode).AsNoTracking().ToListAsync())
                .Select(d => new
                {
                    mdpmDepartmentCode = d.DepartmentCode,
                    mdpmDepartmentName = d.DepartmentName,
                    mdpmFlagActive = d.FlagActive,
                    mdpmRemark = d.Remark
                }).Distinct().ToList();
            return Results.Ok(new
            {
                count = items.Count, items,
                distinctNote = "Khuon 'loc roi tu noi lai': #tbl_Mst_Department_Filter chi giu DepartmentCode, roi inner join Mst_Department lay mdpm.*. CA HAI buoc deu 'select distinct' - HAI LAN distinct, va lan sau xet TOAN BO cot => hai dong trung DepartmentCode nhung khac cot khac VAN ra hai dong. Dung port thanh DistinctBy(DepartmentCode).",
                separatorNote = "BuildClauseConditionList dung dau ngan ONG '|' (nhu #B96), khong phai dau phay.",
                deadSiblingsNote = "Caller-first: hai ham lien ke trong CUNG FILE - Mst_SalesManTypeCertificate_Get_New20181115 (:7240) va Mst_Qualification_Get_New20181115 (:7465) - KHONG CO caller nao (chi file goc + Backup/) => HAM CHET, KHONG PORT.",
                rbacHole = "RBAC bien the 2 (khai ma khong dung), ca thu 15: @strBUPatternOfUser bind nhung SQL khong dung (danh muc phong ban khong co cot dai ly). Tac hai ~0; ghi de du mau."
            });
        }).RequireAuthorization();


        // ===== #B99 TẠO HÀNG LOẠT NHÂN VIÊN BÁN HÀNG — `Mst_SalesMan_CreateMulti_New20260323` =====
        // Trace LIVE: WS `:5229` → **`_biz.Mst_SalesMan_CreateMulti_New20260323`** (`Biz.HTC.WH.cs:22380`)
        //   — bản **mới nhất (2026-03-23)** của cả cụm. 3B đo thật, **khớp cả 2 máy**:
        //   start=22380 md5 `b475dffcaea678b24cbea5f385c0fc72`.
        // ⚠️ **Caller-first cứu một lượt port hỏng**: `BizHTC.zzzzCode.cs` có `Mst_SalesMan_Create` (`:8020`),
        //    `_Update` (`:8484`), `_Get` (`:7667`) trông rất giống "cụm CRUD cần port" — nhưng **WS64 KHÔNG
        //    gọi cái nào**. Bản LIVE là `_CreateMulti_New20260323` / `_Update_New20230306` / `_UpdateMulti` /
        //    `_UpdateMultiByHTV_New20230306` / `_UpdateStatus` / `_Delete_New20181119`.
        //    ⇒ ba hàm ở `zzzzCode.cs` là **CHẾT**.
        // 🔴 **`FlagActive` KHÔNG do client quyết định — biz TỰ SUY TỪ `SMStatus`**: nguồn **xoá hẳn** cột
        //    `FlagActive` nếu client gửi lên (`Columns.Remove`) rồi `MyForceNewColumn` tạo lại, và gán
        //    (`:22868-22874`): `SMStatus == SMStatus.NGHIVIEC` (**"0"**) ⇒ `"0"`; **mọi giá trị khác** ⇒ `"1"`.
        //    ⇒ Nhận `flagActive` từ body là **mở quyền ghi ngoài nguồn**. Từ vựng `TConst.SMStatus`
        //    (`Const.Main.cs:1213-1219`): **"0"** nghỉ việc · **"1"** chính thức · **"2"** thử việc ·
        //    **"3"** cộng tác viên.
        // 🔴🔴 **GUARD CHẾ TÀI LIÊN ĐẠI LÝ — dò theo `SMHyundaiCode`, KHÔNG phải `SMCode`**:
        //      `select top 1 t.*, f.* from HR_SalesManViolate t left join Mst_SalesMan f on t.SMCode = f.SMCode`
        //      `where f.SMHyundaiCode = @strSMHyundaiCode order by t.ViolateNumber desc`
        //    ⇒ lấy **lần vi phạm mới nhất** của **con người đó** (mã Hyundai theo cá nhân); nếu
        //      `ViolateTypeId == TConst.ViolateTypeId.**TT**` (*tạm thời*) **và** `ViolateDateEnd >= hôm nay`
        //      ⇒ **CHẶN tạo mới**.
        //    ⚠️ Nghĩa nghiệp vụ: nhân viên đang bị **đình chỉ tạm thời** **không được tạo lại ở đại lý khác**
        //      — vì khoá dò là mã Hyundai của **cá nhân**. Port dò theo `SMCode` là **vô hiệu hoá cả guard**.
        // 🔴 Kiểm **từng dòng**, ném ngay ở dòng đầu tiên hỏng; danh sách rỗng ⇒ `…_TableBlank`.
        //    `Mst_SalesMan_CheckDB(…, TConst.Flag.**No**, …)` — nhân viên **phải CHƯA tồn tại**.
        app.MapPost("/api/salesmen/create-multi", async (
            List<SalesManCreateMultiDto> rows, AppDbContext db, ITenantContext t) =>
        {
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "Mst_SalesMan_CreateMulti_TableBlank" });

            var today = DateTime.Now.Date;
            var created = new List<object>();

            foreach (var (r, i) in rows.Select((r, i) => (r, i)))
            {
                var smCode = (r.SMCode ?? "").Trim().ToUpperInvariant();
                var smName = (r.SMName ?? "").Trim();
                var dealerCode = (r.DealerCode ?? "").Trim().ToUpperInvariant();
                var smStatus = (r.SMStatus ?? "").Trim();
                var smHyundaiCode = (r.SMHyundaiCode ?? "").Trim();

                if (smName.Length == 0)
                    return Results.BadRequest(new { error = "Mst_SalesMan_CreateMulti_InvalidSMName", check = new { Idx = i, SMCode = smCode } });
                if (smStatus != "0" && smStatus != "1" && smStatus != "2" && smStatus != "3")
                    return Results.BadRequest(new { error = "Mst_SalesMan_CreateMulti_InvalidSMStatus", check = new { Idx = i, SMStatus = smStatus } });

                // `Mst_SalesMan_CheckDB(…, Flag.No, …)` — phải CHƯA tồn tại.
                if (await db.SalesMen.AnyAsync(x => x.OrgId == t.OrgId && x.SalesManCode == smCode))
                    return Results.BadRequest(new { error = "Mst_SalesMan_CreateMulti_SMCodeExist", check = new { Idx = i, SMCode = smCode } });

                var dealer = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == dealerCode);
                if (dealer is null)
                    return Results.BadRequest(new { error = "Common_InvalidDealerCode", check = new { Idx = i, DealerCode = dealerCode } });

                // 🔴🔴 GUARD CHẾ TÀI: dò theo SMHyundaiCode (CÁ NHÂN), không phải SMCode (theo đại lý).
                if (smHyundaiCode.Length > 0)
                {
                    var peers = await db.SalesMen
                        .Where(x => x.OrgId == t.OrgId && x.SMHyundaiCode == smHyundaiCode)
                        .Select(x => x.SalesManCode).ToListAsync();
                    var latest = await db.SalesManViolates
                        .Where(v => v.OrgId == t.OrgId && peers.Contains(v.SalesManCode))
                        .OrderByDescending(v => v.ViolateNumber).FirstOrDefaultAsync();
                    if (latest is not null
                        && string.Equals(latest.ViolateTypeId, "TT", StringComparison.OrdinalIgnoreCase)
                        && latest.ViolateDateEnd is not null && latest.ViolateDateEnd.Value.Date >= today)
                        return Results.BadRequest(new
                        {
                            error = "Mst_SalesMan_CreateMulti_SalesManViolate",
                            check = new
                            {
                                Idx = i, SMCode = smCode, SMHyundaiCode = smHyundaiCode,
                                latest.ViolateTypeId, latest.ViolateNumber, latest.ViolateDateEnd
                            },
                            violateNote = "Nhan vien dang bi DINH CHI TAM THOI (ViolateTypeId='TT' va ViolateDateEnd >= hom nay) => KHONG duoc tao lai. Khoa do la SMHyundaiCode (CA NHAN), khong phai SMCode (theo dai ly)."
                        });
                }

                // 🔴 FlagActive do BIZ suy ra từ SMStatus, KHÔNG nhận từ client.
                var flagActive = smStatus == "0" ? "0" : "1";

                db.SalesMen.Add(new SalesMan
                {
                    OrgId = t.OrgId, SalesManCode = smCode, SalesManName = smName, DealerCode = dealerCode,
                    DepartmentCode = r.DepartmentCode, SalesType = r.SMType, Phone = r.SMPhoneNo, Email = r.SMEmail,
                    Gender = r.SMGender, DateOfBirth = r.SMDateOfBirth, Address = r.SMAddress,
                    ProvinceCode = r.ProvinceCode, QualificationCode = r.QualificationCode,
                    Specialized = r.SMSpecialized, YearExperience = r.SMYearExperence,
                    StartDate = r.SMStartDate, EndDate = r.SMEndDate,
                    Position = r.SMPosition, PositionCode = r.SMPostionCode,
                    CertificateCode = r.CertificateCode, SMHyundaiCode = smHyundaiCode,
                    IdentityCardNo = r.IdentityCardNo,
                    WebsiteLink = r.WebsiteLink, FacebookLink = r.FacebookLink, FanpageLink = r.FanpageLink,
                    GroupLink = r.GroupLink, ZaloLink = r.ZaloLink,
                    Status = flagActive
                });
                created.Add(new { smCode, dealerCode, smStatus, flagActive });
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                createdCount = created.Count, created,
                deadSiblingsNote = "CALLER-FIRST: BizHTC.zzzzCode.cs co Mst_SalesMan_Create (:8020), _Update (:8484), _Get (:7667) trong rat giong 'cum CRUD can port' - nhung WS64 KHONG GOI CAI NAO. Ban LIVE la _CreateMulti_New20260323 / _Update_New20230306 / _UpdateMulti / _UpdateMultiByHTV_New20230306 / _UpdateStatus / _Delete_New20181119. Ba ham o zzzzCode.cs la CHET.",
                flagActiveNote = "FlagActive KHONG do client quyet dinh - biz TU SUY TU SMStatus: nguon XOA HAN cot FlagActive neu client gui len (Columns.Remove) roi MyForceNewColumn tao lai, gan theo luat: SMStatus == '0' (NGHIVIEC) => '0'; MOI gia tri khac => '1'. Nhan flagActive tu body la MO QUYEN GHI NGOAI NGUON.",
                smStatusVocab = "TConst.SMStatus (Const.Main.cs:1213-1219): '0' nghi viec | '1' chinh thuc | '2' thu viec | '3' cong tac vien.",
                violateGuardNote = "GUARD CHE TAI LIEN DAI LY: 'select top 1 ... from HR_SalesManViolate t left join Mst_SalesMan f on t.SMCode = f.SMCode where f.SMHyundaiCode = @strSMHyundaiCode order by t.ViolateNumber desc' => lay LAN VI PHAM MOI NHAT cua CON NGUOI DO (ma Hyundai theo ca nhan). Neu ViolateTypeId='TT' (tam thoi) VA ViolateDateEnd >= hom nay => CHAN tao moi. Y nghia: nhan vien dang bi dinh chi tam thoi KHONG duoc tao lai o DAI LY KHAC. Port do theo SMCode la VO HIEU HOA TOAN BO GUARD.",
                violateTypeVocab = "TConst.ViolateTypeId (Const.Main.cs:1242-1246): 'TT' tam thoi | 'VV' vinh vien. Guard nay CHI chan 'TT' con han hieu luc.",
                rowWiseNote = "Kiem TUNG DONG, nem ngay o dong dau tien hong; danh sach rong => _TableBlank. Mst_SalesMan_CheckDB(..., TConst.Flag.No, ...) - phai CHUA ton tai."
            });
        }).RequireAuthorization();


        // ===== #B100 ĐỔI TRẠNG THÁI NHÂN SỰ NVBH — `Mst_SalesMan_UpdateStatus` =====
        // Trace LIVE: WS `:5366` → **`_biz.Mst_SalesMan_UpdateStatus`** (`Biz.HTC.WH.cs:19424`) —
        //   **không có hậu tố `_NewYYYYMMDD`** (hiếm, như #B77). 3B đo thật, **khớp cả 2 máy**:
        //   start=19424 md5 `5582245304d83752b4f4e2f17247b722`.
        // 🔴 **HAI TRỤC TRẠNG THÁI TÁCH BIỆT — đừng gộp**:
        //      `SMStatus`   = **trạng thái nhân sự**, 4 giá trị (`TConst.SMStatus`): **"0"** nghỉ việc ·
        //                     **"1"** chính thức · **"2"** thử việc · **"3"** cộng tác viên;
        //      `FlagActive` = **suy ra**, chỉ "1"/"0" — `SMStatus == "0"` ⇒ `"0"`, còn lại ⇒ `"1"`.
        //    Client **không** gửi `FlagActive` (cùng khuôn #B99).
        // 🔴 **MÁY TRẠNG THÁI CÓ HƯỚNG**: đang **"1" (chính thức)** thì **CHỈ** được về **"1"** hoặc **"0"**
        //    — **không lùi** về thử việc/cộng tác viên. Trạng thái khác thì đi đâu cũng được.
        // 🔴 **Khi chuyển sang NGHỈ VIỆC (`FlagActive` → "0")** — ba trường **BẮT BUỘC**:
        //    `SMReason` (`…_InvalidSMReason`) · `SMDesc` (`…_InvalidSMDesc`) ·
        //    `SMEndDate` (`…_SMEndDateNotNull`, và phải đúng định dạng ⇒ `…_InvalidSMEndDate`).
        // 🔴 **Khi ĐI LÀM LẠI** (`FlagActive` → "1" **và** trạng thái CŨ là "0"): nguồn **XOÁ VỀ NULL**
        //    `SMReason`, `SMDesc`, `SMEndDate` **và** đặt `SMStartDate` mới. ⇒ Đây là **reset hồ sơ nghỉ
        //    việc**, không phải chỉ đổi cờ. Port bỏ bước xoá ⇒ nhân viên đang làm vẫn mang lý do nghỉ cũ.
        // 🔴 **`SMStartDate` phải LỚN HƠN ngày nghỉ việc gần nhất**: `select max(t.SMEndDate) from
        //    Mst_SalesManHistoryInactive t where t.**SMHyundaiCode** = @…` — lại dò theo **mã CÁ NHÂN**
        //    (như guard chế tài #B99), không phải `SMCode`. So bằng **`string.CompareTo` trên chuỗi ngày**
        //    `"yyyy-MM-dd"` (so chuỗi vẫn đúng thứ tự vì định dạng cố định) ⇒ `<= 0` là **chặn**.
        // 🔴 **GHI LỊCH SỬ TRƯỚC KHI INACTIVE** — chỉ khi **thật sự chuyển** Active → Inactive
        //    (`strFlagActive == "0"` **và** `FlagActive` **hiện tại trong DB** == `"1"`): chụp một dòng vào
        //    `Mst_SalesManHistoryInactive` (`SMCode`, `SMHyundaiCode`, `DealerCode`, `SMStatus`,
        //    `IdentityCardNo`, `SMFlagActive`, `SMStartDate`, `SMEndDate`, `SMReason`, `SMDesc`).
        //    ⚠️ Chụp **giá trị CŨ** (`dt_Mst_SalesManCur`), không phải giá trị vừa gán.
        // 🔴 Guard **chế tài** lặp lại như #B99 (`HR_SalesManViolate`, `ViolateTypeId='TT'` còn hạn).
        // 🔴 `alColumnEffective` **thay đổi theo nhánh** — luôn có `FlagActive`/`SMStatus`/`UpdateStatusDtime`
        //    /`UpdateStatusBy`; thêm `SMReason`/`SMDesc` khi nghỉ việc; thêm cả `SMStartDate`/`SMEndDate` khi
        //    đi làm lại. Ghi **cả `_dbMain` và `_dbWH`**.
        app.MapPost("/api/salesmen/{code}/update-status", async (
            string code, SalesManUpdateStatusDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var smCode = (code ?? "").Trim().ToUpperInvariant();
            var sm = await db.SalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesManCode == smCode);
            if (sm is null) return Results.NotFound(new { error = "Mst_SalesMan_NotExist", check = new { SMCode = smCode } });

            var smStatus = (dto.SMStatus ?? "").Trim();
            if (smStatus != "0" && smStatus != "1" && smStatus != "2" && smStatus != "3")
                return Results.BadRequest(new { error = "Mst_SalesMan_UpdateStatus_InvalidSMStatus", check = new { SMCode = smCode, SMStatus = smStatus } });

            // 🔴 Máy trạng thái CÓ HƯỚNG: "1" chỉ về được "1" hoặc "0".
            var smStatusCur = sm.SMStatus ?? "";
            if (smStatusCur == "1" && !(smStatus == "1" || smStatus == "0"))
                return Results.BadRequest(new
                {
                    error = "Mst_SalesMan_UpdateStatus_InvalidSMStatus",
                    check = new { SMCode = smCode, SMStatus = smStatus, SMStatusCur = smStatusCur },
                    transitionNote = "Dang CHINH THUC ('1') thi CHI duoc ve '1' hoac '0' - khong lui ve thu viec/cong tac vien."
                });

            var flagActive = smStatus == "0" ? "0" : "1";
            var smHyundaiCode = (dto.SMHyundaiCode ?? sm.SMHyundaiCode ?? "").Trim();
            var today = DateTime.Now.Date;

            // 🔴 SMStartDate phải LỚN HƠN ngày nghỉ việc gần nhất — dò theo SMHyundaiCode (CÁ NHÂN).
            if (dto.SMStartDate is not null && smHyundaiCode.Length > 0)
            {
                var lastEnd = await db.SalesManHistoryInactives
                    .Where(h => h.OrgId == t.OrgId && h.SMHyundaiCode == smHyundaiCode && h.SMEndDate != null)
                    .MaxAsync(h => (DateTime?)h.SMEndDate);
                if (lastEnd is not null && dto.SMStartDate.Value.Date <= lastEnd.Value.Date)
                    return Results.BadRequest(new
                    {
                        error = "Mst_SalesMan_UpdateStatus_InvalidSMStartDate",
                        check = new { SMCode = smCode, SMStartDate = dto.SMStartDate, SMEndDateLast = lastEnd },
                        DESC = "Ngay bat dau phai lon hon ngay nghi viec gan nhat"
                    });
            }

            // 🔴 Guard chế tài (như #B99): 'TT' còn hạn ⇒ chặn.
            if (smHyundaiCode.Length > 0)
            {
                var peers = await db.SalesMen.Where(x => x.OrgId == t.OrgId && x.SMHyundaiCode == smHyundaiCode)
                    .Select(x => x.SalesManCode).ToListAsync();
                var v = await db.SalesManViolates.Where(x => x.OrgId == t.OrgId && peers.Contains(x.SalesManCode))
                    .OrderByDescending(x => x.ViolateNumber).FirstOrDefaultAsync();
                if (v is not null && string.Equals(v.ViolateTypeId, "TT", StringComparison.OrdinalIgnoreCase)
                    && v.ViolateDateEnd is not null && v.ViolateDateEnd.Value.Date >= today)
                    return Results.BadRequest(new
                    {
                        error = "Mst_SalesMan_UpdateStatus_SalesManViolate",
                        check = new { SMCode = smCode, SMHyundaiCode = smHyundaiCode, v.ViolateTypeId, v.ViolateNumber, v.ViolateDateEnd }
                    });
            }

            var reason = (dto.SMReason ?? "").Trim();
            var desc = (dto.SMDesc ?? "").Trim();

            // 🔴 Nghỉ việc ⇒ BA trường bắt buộc.
            if (flagActive == "0")
            {
                if (reason.Length == 0) return Results.BadRequest(new { error = "Mst_SalesMan_UpdateStatus_InvalidSMReason", check = new { SMCode = smCode } });
                if (desc.Length == 0) return Results.BadRequest(new { error = "Mst_SalesMan_UpdateStatus_InvalidSMDesc", check = new { SMCode = smCode } });
                if (dto.SMEndDate is null)
                    return Results.BadRequest(new { error = "Mst_SalesMan_UpdateStatus_SMEndDateNotNull", check = new { SMCode = smCode }, DESC = "Khi nhan vien nghi viec thi can phai nhap ngay ket thuc" });
            }

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var flagActiveCur = sm.Status;                 // giá trị CŨ, dùng cho bước ghi lịch sử

            // 🔴 GHI LỊCH SỬ TRƯỚC KHI INACTIVE — chụp giá trị CŨ, chỉ khi THẬT SỰ chuyển "1" → "0".
            var historyWritten = false;
            if (flagActive == "0" && flagActiveCur == "1")
            {
                db.SalesManHistoryInactives.Add(new SalesManHistoryInactive
                {
                    OrgId = t.OrgId,
                    SMCode = sm.SalesManCode, SMHyundaiCode = sm.SMHyundaiCode, DealerCode = sm.DealerCode,
                    SMStatus = sm.SMStatus, IdentityCardNo = sm.IdentityCardNo,
                    SMFlagActive = sm.Status, SMStartDate = sm.StartDate,
                    SMEndDate = dto.SMEndDate, SMReason = reason, SMDesc = desc,
                    InactiveDateTime = now, InactiveBy = by
                });
                historyWritten = true;
            }

            // `alColumnEffective` — bốn cột luôn ghi.
            sm.Status = flagActive; sm.SMStatus = smStatus;
            sm.UpdateStatusDtime = now; sm.UpdateStatusBy = by;

            var resetOnRehire = false;
            if (flagActive == "0") { sm.SMReason = reason; sm.SMDesc = desc; sm.EndDate = dto.SMEndDate; }
            else if (smStatusCur == "0")
            {
                // 🔴 ĐI LÀM LẠI: XOÁ hồ sơ nghỉ việc về null + đặt SMStartDate mới.
                sm.SMReason = null; sm.SMDesc = null; sm.EndDate = null;
                sm.StartDate = dto.SMStartDate ?? sm.StartDate;
                resetOnRehire = true;
            }
            else sm.EndDate = dto.SMEndDate;

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                smCode, smStatusBefore = smStatusCur, smStatus, flagActiveBefore = flagActiveCur, flagActive = sm.Status,
                historyWritten, resetOnRehire,
                sm.SMReason, sm.SMDesc, sm.StartDate, sm.EndDate, sm.UpdateStatusDtime, sm.UpdateStatusBy,
                twoAxisNote = "HAI TRUC TRANG THAI TACH BIET: SMStatus = trang thai NHAN SU (4 gia tri: 0 nghi viec | 1 chinh thuc | 2 thu viec | 3 cong tac vien); FlagActive = SUY RA, chi '1'/'0' (SMStatus=='0' => '0'). Client KHONG gui FlagActive (cung khuon #B99).",
                transitionNote = "MAY TRANG THAI CO HUONG: dang '1' (chinh thuc) thi CHI duoc ve '1' hoac '0' - KHONG lui ve thu viec/cong tac vien. Trang thai khac thi di dau cung duoc.",
                requiredOnQuitNote = "Khi chuyen sang NGHI VIEC: BA truong BAT BUOC - SMReason (_InvalidSMReason), SMDesc (_InvalidSMDesc), SMEndDate (_SMEndDateNotNull, sai dinh dang => _InvalidSMEndDate).",
                rehireResetNote = "Khi DI LAM LAI (FlagActive -> '1' VA trang thai CU la '0'): nguon XOA VE NULL SMReason/SMDesc/SMEndDate VA dat SMStartDate moi. Day la RESET HO SO NGHI VIEC, khong phai chi doi co. Port bo buoc xoa => nhan vien dang lam van mang ly do nghi cu.",
                startDateGuardNote = "SMStartDate phai LON HON ngay nghi viec gan nhat: 'select max(t.SMEndDate) from Mst_SalesManHistoryInactive t where t.SMHyundaiCode = @...' - do theo MA CA NHAN (nhu guard che tai #B99), khong phai SMCode. Nguon so bang string.CompareTo tren chuoi ngay 'yyyy-MM-dd' (dung thu tu vi dinh dang co dinh); <= 0 la CHAN.",
                historyNote = "GHI LICH SU TRUOC KHI INACTIVE - chi khi THAT SU chuyen Active -> Inactive (strFlagActive=='0' VA FlagActive HIEN TAI TRONG DB == '1'). Chup GIA TRI CU (dt_Mst_SalesManCur), khong phai gia tri vua gan.",
                effectiveColsNote = "alColumnEffective THAY DOI THEO NHANH: luon co FlagActive/SMStatus/UpdateStatusDtime/UpdateStatusBy; them SMReason/SMDesc khi nghi viec; them ca SMStartDate/SMEndDate khi di lam lai. Ghi CA _dbMain va _dbWH.",
                noSuffixNote = "Ten biz KHONG co hau to _NewYYYYMMDD (hiem, nhu #B77)."
            });
        }).RequireAuthorization();


        // ===== #5836 TÌM/SỬA CHẾ TÀI VI PHẠM NVBH — `FrmMngSalesManViolateHTC` =====
        // Trace: menu sống `FrmMain.cs:2619` → `btnSearch_Click` → `dealerService.HR_SalesManViolate_Get`
        // (`DealerService.cs:5539`, 11 tham số) → WS `HR_SalesManViolate_Get01` → biz `HR_SalesManViolate_Get01`
        // (`Biz.HTC.WH.cs:209910`, LIVE) — SQL rẽ BA NHÁNH theo `ViolateTypeId`:
        //   · RỖNG: lọc 7 tiêu chí thường, UNION THÊM mọi dòng "VV" (vĩnh viễn) của CÙNG tập NVBH (SMHyundaiCode)
        //     khớp các tiêu chí đó — không tự lọc theo ngày/số lần cho nhánh VV gộp thêm này;
        //   · "TT" (tạm thời): lọc thường, KHÔNG union gì thêm;
        //   · "VV": lọc thường, NHƯNG bộ lọc `DealerCode` bị XOÁ (bỏ qua) trừ khi NGƯỜI GỌI thuộc đại lý "HTC"
        //     (`drAbilityOfUser["DealerCode"] == "HTC"`).
        // `btnSave_Click` (sửa inline trên lưới) → `dealerService.HR_SalesManViolate_Update` → biz cùng tên
        // (`Biz.HTC.WH.cs:210788`): guard `SMCode` tồn tại+Active, `Mst_SalesMan` tồn tại+Active, `ViolateDateStart`
        // bắt buộc, PHẢI là lần vi phạm GẦN NHẤT của NVBH (so theo `SMHyundaiCode`, không phải `SMCode` — một người
        // có thể đổi `SMCode` qua các đợt), rồi rẽ theo `ViolateTypeId` của BẢN GHI ĐANG SỬA (không phải tham số
        // truyền vào — không cho đổi loại vi phạm qua route sửa):
        //   · "VV": CẤM có `ViolateDateEnd` ("Với loại vi phạm VV không được sửa ngày kết thúc!");
        //   · khác: `ViolateDateEnd` bắt buộc, PHẢI lớn hơn hôm nay, và nếu đây KHÔNG PHẢI lần vi phạm đầu tiên
        //     (`ViolateNumber != 1`) thì `ViolateDateStart` PHẢI lớn hơn `ViolateDateEnd` của lần vi phạm gần nhất
        //     TRƯỚC ĐÓ của cùng người (chuỗi chế tài không được chồng lấn).
        // 📌 SỬA GHI CHÚ CŨ (round 62, ky thuat-10 WS-method-diff Create/Add): `btnCreate_Click` mở
        //   `FrmCreateSalesManViolate` — ghi chú trước đây nói "CHƯA port" là SAI/LỖI THỜI, đã port đủ ở
        //   `POST /api/smviolates` (dưới, dòng ~111781, 2 guard TT/VV + auto ViolateNumber khớp FrmCreateSalesManViolate
        //   dòng 249/275). #30088: `msmt_SMTypeName` (qua Mst_SalesManType theo DepartmentCode + SMType)
        //   và `mvt_ViolateTypeName` (qua Mst_ViolateType) đã được enrich đầy đủ 1:1 HR_SalesManViolate_Get01.
        app.MapGet("/api/salesmanviolates", async (AppDbContext db, ITenantContext t,
            string? smHyundaiCode, string? smName, string? identityCardNo, string? smPhoneNo, string? dealerCode,
            int? violateNumber, string? violateTypeId, DateTime? violateDateStart, DateTime? violateDateEnd,
            DateTime? violateDateEndFrom, DateTime? violateDateEndTo, string? callerDealerCode) =>
        {
            var all = await db.SalesManViolates.Where(v => v.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var smMap = (await db.SalesMen.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SalesManCode).ToDictionary(g => g.Key, g => g.First());
            var smTypes = await db.SalesManTypes.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var vTypes = await db.MstViolateTypes.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var vTypeMap = vTypes.GroupBy(x => x.ViolateTypeId ?? "").ToDictionary(g => g.Key, g => g.First().ViolateTypeName);

            string? ResolveSMTypeName(SalesManViolate v)
            {
                string? dept = null;
                string? smt = v.SMType;
                if (smMap.TryGetValue(v.SalesManCode, out var sm))
                {
                    dept = sm.DepartmentCode;
                    if (string.IsNullOrWhiteSpace(smt)) smt = sm.SalesType;
                }
                if (!string.IsNullOrWhiteSpace(dept) && !string.IsNullOrWhiteSpace(smt))
                {
                    var match = smTypes.FirstOrDefault(x => string.Equals(x.DepartmentCode, dept, StringComparison.OrdinalIgnoreCase) && string.Equals(x.SMType, smt, StringComparison.OrdinalIgnoreCase));
                    if (match != null) return match.SMTypeName;
                }
                if (!string.IsNullOrWhiteSpace(smt))
                {
                    var match = smTypes.FirstOrDefault(x => string.Equals(x.SMType, smt, StringComparison.OrdinalIgnoreCase));
                    if (match != null) return match.SMTypeName;
                }
                return null;
            }

            bool MatchCommon(SalesManViolate v, bool applyDealerCode)
            {
                if (!string.IsNullOrWhiteSpace(smHyundaiCode))
                {
                    if (!smMap.TryGetValue(v.SalesManCode, out var sm) || !string.Equals(sm.SMHyundaiCode, smHyundaiCode.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
                }
                if (!string.IsNullOrWhiteSpace(smName) && !(v.SalesManName ?? "").Contains(smName.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
                if (!string.IsNullOrWhiteSpace(identityCardNo) && v.IdentityCardNo != identityCardNo.Trim()) return false;
                if (!string.IsNullOrWhiteSpace(smPhoneNo) && v.PhoneNo != smPhoneNo.Trim()) return false;
                if (applyDealerCode && !string.IsNullOrWhiteSpace(dealerCode) && v.DealerCode != dealerCode.Trim()) return false;
                if (violateNumber.HasValue && v.ViolateNumber != violateNumber.Value) return false;
                if (violateDateStart.HasValue && (v.ViolateDateStart is null || v.ViolateDateStart.Value < violateDateStart.Value)) return false;
                if (violateDateEnd.HasValue && (v.ViolateDateEnd is null || v.ViolateDateEnd.Value > violateDateEnd.Value)) return false;
                if (violateDateEndFrom.HasValue && (v.ViolateDateEnd is null || v.ViolateDateEnd.Value < violateDateEndFrom.Value)) return false;
                if (violateDateEndTo.HasValue && (v.ViolateDateEnd is null || v.ViolateDateEnd.Value > violateDateEndTo.Value)) return false;
                return true;
            }

            var typeId = (violateTypeId ?? "").Trim();
            List<SalesManViolate> rows;
            if (typeId.Length == 0)
            {
                var final = all.Where(v => MatchCommon(v, applyDealerCode: true)).ToList();
                // Union thêm mọi dòng "VV" của cùng tập NVBH (SMHyundaiCode) khớp 7 tiêu chí (không áp lại ngày/số lần).
                var candidateHyundaiCodes = all.Where(v => MatchCommon(v, applyDealerCode: true))
                    .Select(v => smMap.TryGetValue(v.SalesManCode, out var sm) ? sm.SMHyundaiCode : null)
                    .Where(c => c != null).Distinct().ToHashSet();
                var vvUnion = all.Where(v => string.Equals(v.ViolateTypeId, "VV", StringComparison.OrdinalIgnoreCase)
                    && smMap.TryGetValue(v.SalesManCode, out var sm) && candidateHyundaiCodes.Contains(sm.SMHyundaiCode));
                rows = final.Concat(vvUnion).GroupBy(v => v.Id).Select(g => g.First()).ToList();
            }
            else if (string.Equals(typeId, "VV", StringComparison.OrdinalIgnoreCase))
            {
                // 🔴 Bộ lọc DealerCode bị XOÁ trừ khi người gọi thuộc đại lý "HTC".
                var applyDealer = string.Equals((callerDealerCode ?? "").Trim(), "HTC", StringComparison.OrdinalIgnoreCase);
                rows = all.Where(v => string.Equals(v.ViolateTypeId, "VV", StringComparison.OrdinalIgnoreCase) && MatchCommon(v, applyDealerCode: applyDealer)).ToList();
            }
            else
            {
                rows = all.Where(v => string.Equals(v.ViolateTypeId, typeId, StringComparison.OrdinalIgnoreCase) && MatchCommon(v, applyDealerCode: true)).ToList();
            }

            var items = rows.OrderByDescending(v => v.Id).Take(500).Select(v => new
            {
                v.SalesManCode, v.SalesManName, v.DealerCode, v.ViolateTypeId, v.ViolateNumber,
                v.ViolateDateStart, v.ViolateDateEnd, v.IdentityCardNo, v.PhoneNo, v.SMType, v.SmDateOfBirth, v.Remark,
                SMHyundaiCode = smMap.TryGetValue(v.SalesManCode, out var sm2) ? sm2.SMHyundaiCode : null,
                SMStatus = smMap.TryGetValue(v.SalesManCode, out var sm3) ? sm3.SMStatus : null,
                msmt_SMTypeName = ResolveSMTypeName(v),
                mvt_ViolateTypeName = vTypeMap.TryGetValue(v.ViolateTypeId ?? "", out var vtName) ? vtName : null,
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/mstviolatetypes", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.MstViolateTypes.Where(x => x.OrgId == t.OrgId)
                .OrderBy(x => x.ViolateTypeId)
                .Select(x => new
                {
                    x.Id, x.ViolateTypeId, x.ViolateTypeName, x.Remark, x.FlagActive,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/mstviolatetypes/{id}", async (string id, AppDbContext db, ITenantContext t) =>
        {
            var code = (id ?? "").Trim().ToUpperInvariant();
            var row = await db.MstViolateTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ViolateTypeId == code);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_ViolateType_CheckDB_ViolateTypeNotFound", violateTypeId = code });
            return Results.Ok(new
            {
                row.Id, row.ViolateTypeId, row.ViolateTypeName, row.Remark, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstviolatetypes", async (MstViolateTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ViolateTypeId))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ViolateTypeId bắt buộc." });
            if (string.IsNullOrWhiteSpace(dto.ViolateTypeName))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ViolateTypeName bắt buộc." });

            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.Mst_ViolateType_CheckDB_FlagActiveNotMatched", message = "FlagActive chỉ nhận 0/1." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var id = dto.ViolateTypeId.Trim().ToUpperInvariant();
            var row = await db.MstViolateTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ViolateTypeId == id);
            var updated = row is not null;
            if (row is null)
            {
                row = new MstViolateType
                {
                    OrgId = t.OrgId,
                    ViolateTypeId = id,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? who
                };
                db.MstViolateTypes.Add(row);
            }
            row.ViolateTypeName = dto.ViolateTypeName.Trim();
            row.Remark = dto.Remark;
            row.FlagActive = fa;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.ViolateTypeId, row.ViolateTypeName, row.Remark, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, updated, saved = true
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstviolatetypes/{id}/toggle", async (string id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (id ?? "").Trim().ToUpperInvariant();
            var row = await db.MstViolateTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ViolateTypeId == code);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_ViolateType_CheckDB_ViolateTypeNotFound", violateTypeId = code });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.ViolateTypeId, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy
            });
        }).RequireAuthorization();


        // ===== #5854 Danh mục VÙNG — `FrmMst_Zone` (2010.HTC/Admin/Product) =====
        // Trace: menu sống `FrmMain.cs:1807` → `LoadGridView` luôn gọi `Mst_Zone_Get()` KHÔNG tham số (get-all)
        // → biz cùng tên (LIVE). `ZoneCode`/`ZoneName` READ-ONLY trên lưới (`OptionsColumn.AllowEdit = false`),
        // chỉ `FlagActive` sửa được → `btnSave_Click` → `Mst_Zone_Update(strZoneCode, strFlagActive)` → biz
        // `BizHTC.MasterData.cs:4431` → `Mst_Zone_UpdateX` (:4559, LIVE) — guard CHỈ cần tồn tại (không lọc
        // Active), ghi `FlagActive` + `LogLUDTime`/`LogLUBy` (tên cột nguồn viết TẮT, không có "ate").
        // Entity `MstZone` (#B89) ĐÃ CÓ SẴN (dùng làm bảng tra cứu cho `ZoneCode` ở nơi khác) nhưng CHƯA có
        // route riêng cho chính màn quản trị này — tái sử dụng, không tạo trùng.
        app.MapGet("/api/mstzones", async (AppDbContext db, ITenantContext t, string? flagActive) =>
        {
            var q = db.MstZones.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive.Trim());
            var items = await q.OrderBy(x => x.ZoneCode)
                .Select(x => new { x.Id, x.ZoneCode, x.ZoneName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/mstzones/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var r = await db.MstZones.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ZoneCode == c);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.Mst_Zone_CheckDB_ZoneNotFound", zoneCode = c });
            return Results.Ok(new
            {
                r.Id, r.ZoneCode, r.ZoneName, r.FlagActive,
                r.CreatedDate, r.CreatedBy, r.LogLUDTime, r.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstzones", async (MstZoneDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.ZoneCode ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần ZoneCode." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.Mst_Zone_CheckDB_FlagActiveNotMatched", message = "FlagActive chỉ nhận 0/1." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var row = await db.MstZones.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ZoneCode == code);
            var updated = row is not null;
            if (row is null)
            {
                row = new MstZone
                {
                    OrgId = t.OrgId,
                    ZoneCode = code,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? who
                };
                db.MstZones.Add(row);
            }
            row.ZoneName = dto.ZoneName;
            row.FlagActive = fa;
            row.LogLUDTime = DateTime.Now;
            row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.ZoneCode, row.ZoneName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDTime, row.LogLUBy, updated
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstzones/{zoneCode}/toggle-active", async (string zoneCode, string? flagActive, AppDbContext db, ITenantContext t, string? partnerUserCode, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (zoneCode ?? "").Trim().ToUpperInvariant();
            var row = await db.MstZones.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ZoneCode == code);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_Zone_CheckDB_ZoneNotFound", zoneCode = code });
            var who = partnerUserCode ?? user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = string.IsNullOrWhiteSpace(flagActive) ? (row.FlagActive == "1" ? "0" : "1") : flagActive.Trim();
            row.LogLUDTime = DateTime.Now; row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.ZoneCode, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/mstzones/{zoneCode}/toggle", async (string zoneCode, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (zoneCode ?? "").Trim().ToUpperInvariant();
            var row = await db.MstZones.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ZoneCode == code);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_Zone_CheckDB_ZoneNotFound", zoneCode = code });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDTime = DateTime.Now; row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.ZoneCode, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDTime, row.LogLUBy });
        }).RequireAuthorization();


        // ===== #5842 Danh mục LOẠI CHI PHÍ — `FrmMst_QuanLyLoaiChiPhi` (2010.HTC/Admin/Product) =====
        // Trace: menu sống `FrmMain.cs:1584` → nạp qua `BaseService.GetMasterDataTable(TBL_COST_TYPE =
        // "Mst_CostType")` → WS `CommonGetMasterData` (`WSHTC.asmx.cs:441`, dispatch LIVE tới
        // `_biz.CommonGetMasterData_New20181115`, `BizHTC.Common.cs:2317`) — `select * from Mst_CostType` sau
        // khi qua whitelist `myCommon_GetSupportedTable_GetData` (dòng 803: `Mst_CostType` CÓ trong danh sách).
        // Màn CHỈ ĐỌC (`gridView1.OptionsBehavior.Editable = false`, không nút lưu nào) — không bịa route ghi.
        app.MapGet("/api/mstcosttypes", async (AppDbContext db, ITenantContext t, string? flagActive) =>
        {
            var q = db.MstCostTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive.Trim());
            var items = await q.OrderBy(x => x.CostTypeCode)
                .Select(x => new
                {
                    x.Id, x.CostTypeCode, x.CostTypeName, x.FlagActive,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/mstcosttypes/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.MstCostTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CostTypeCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstCostTypeNotFound", costTypeCode = c });
            return Results.Ok(new
            {
                row.Id, row.CostTypeCode, row.CostTypeName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstcosttypes", async (MstCostTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.CostTypeCode))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "CostTypeCode bắt buộc." });
            if (string.IsNullOrWhiteSpace(dto.CostTypeName))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "CostTypeName bắt buộc." });

            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstCostTypeNotMatch", message = "FlagActive chỉ nhận 0/1." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var code = dto.CostTypeCode.Trim().ToUpperInvariant();
            var row = await db.MstCostTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CostTypeCode == code);
            var updated = row is not null;
            if (row is null)
            {
                row = new MstCostType
                {
                    OrgId = t.OrgId,
                    CostTypeCode = code,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? who
                };
                db.MstCostTypes.Add(row);
            }
            row.CostTypeName = dto.CostTypeName.Trim();
            row.FlagActive = fa;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.CostTypeCode, row.CostTypeName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, updated, saved = true
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstcosttypes/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.MstCostTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CostTypeCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstCostTypeNotFound", costTypeCode = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.CostTypeCode, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/salesmanviolates/{smCode}/{violateNumber}/update", async (
            string smCode, int violateNumber, SalesManViolateUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = smCode.Trim().ToUpperInvariant();
            var v = await db.SalesManViolates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesManCode == code && x.ViolateNumber == violateNumber);
            if (v is null) return Results.NotFound(new { error = "HR_SalesManViolate_CheckDB_NotExist", smCode = code, violateNumber });
            var sm = await db.SalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesManCode == code && x.Status == "1");
            if (sm is null) return Results.BadRequest(new { error = "Mst_SalesMan_CheckDB_NotExistOrInactive", smCode = code });
            if (dto.ViolateDateStart is null) return Results.BadRequest(new { error = "HR_SalesManViolate_Update_ViolateDateStartNotNull" });

            // 🔴 Phải là lần vi phạm GẦN NHẤT của NVBH — so theo SMHyundaiCode (một người có thể đổi SMCode).
            var smHyundaiCode = sm.SMHyundaiCode ?? "";
            if (smHyundaiCode.Length > 0)
            {
                var peerCodes = await db.SalesMen.Where(x => x.OrgId == t.OrgId && x.SMHyundaiCode == smHyundaiCode).Select(x => x.SalesManCode).ToListAsync();
                var maxViolateNumber = await db.SalesManViolates.Where(x => x.OrgId == t.OrgId && peerCodes.Contains(x.SalesManCode)).MaxAsync(x => (int?)x.ViolateNumber) ?? 0;
                if (violateNumber != maxViolateNumber)
                    return Results.BadRequest(new { error = "HR_SalesManViolate_Update_ViolateNumberNotMatch", violateNumber, maxViolateNumber, desc = "Vi phạm này không phải là vi phạm gần nhất!" });
            }

            var now = DateTime.Now;
            if (string.Equals(v.ViolateTypeId, "VV", StringComparison.OrdinalIgnoreCase))
            {
                if (dto.ViolateDateEnd is not null)
                    return Results.BadRequest(new { error = "HR_SalesManViolate_Update_ViolateDateEndNotNull", desc = "Với loại vi phạm VV không được sửa ngày kết thúc!" });
            }
            else
            {
                if (dto.ViolateDateEnd is null)
                    return Results.BadRequest(new { error = "HR_SalesManViolate_Update_ViolateDateEndNotNull", desc = "Ngày kết thúc không được trống!" });
                if (dto.ViolateDateEnd.Value <= now)
                    return Results.BadRequest(new { error = "HR_SalesManViolate_Update_ViolateDateEndSmallThanToDay", desc = "Ngày kết thúc chế tài phải lớn hơn ngày hôm nay!" });
                if (violateNumber != 1 && smHyundaiCode.Length > 0)
                {
                    var peerCodes = await db.SalesMen.Where(x => x.OrgId == t.OrgId && x.SMHyundaiCode == smHyundaiCode).Select(x => x.SalesManCode).ToListAsync();
                    var lastEnd = await db.SalesManViolates.Where(x => x.OrgId == t.OrgId && peerCodes.Contains(x.SalesManCode) && x.ViolateNumber != violateNumber)
                        .OrderByDescending(x => x.ViolateNumber).Select(x => x.ViolateDateEnd).FirstOrDefaultAsync();
                    if (lastEnd is not null && dto.ViolateDateStart.Value <= lastEnd.Value)
                        return Results.BadRequest(new { error = "HR_SalesManViolate_Update_ViolateDateStartSmallThanViolateDateEnd_Last", desc = "Ngày bắt đầu phải lớn hơn ngày kết thúc vi phạm chế tài gần nhất!", lastEnd });
                }
            }

            v.ViolateDateStart = dto.ViolateDateStart.Value;
            v.ViolateDateEnd = dto.ViolateDateEnd;
            v.Remark = dto.Remark;
            v.LogLUDateTime = now; v.LogLUBy = user.Identity?.Name ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { v.SalesManCode, v.ViolateNumber, v.ViolateDateStart, v.ViolateDateEnd, v.Remark });
        }).RequireAuthorization();


        app.MapPost("/api/zones/{code}/toggle", async (
            string code, MstZoneToggleDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var zoneCode = (code ?? "").Trim();
            // `Mst_Zone_CheckDB(…, Flag.Yes, "", …)` — phải TỒN TẠI; KHÔNG kiểm đang bật/tắt.
            var z = await db.MstZones.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ZoneCode == zoneCode);
            if (z is null)
                return Results.NotFound(new { error = "Mst_Zone_NotExist", check = new { ZoneCode = zoneCode } });

            var flag = (dto.FlagActive ?? "").Trim();
            if (flag != "0" && flag != "1")
                return Results.BadRequest(new { error = "Mst_Zone_Update_InvalidFlagActive", check = new { FlagActive = flag } });

            var before = z.FlagActive;
            // `zzB_Update_Mst_Zone_ClauseSet_zzE` — ĐÚNG BA cột, không hơn.
            z.FlagActive = flag;
            z.LogLUDTime = DateTime.Now;
            z.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                zoneCode, flagActiveBefore = before, flagActive = z.FlagActive,
                z.LogLUDTime, z.LogLUBy,
                scopeNote = "Mst_Zone_Update CHI doi duoc FlagActive: menh de set cua nguon chi co LogLUDTime, LogLUBy, FlagActive (:4657-4660). KHONG sua duoc ZoneName va KHONG co duong THEM/XOA vung qua WS nay => endpoint la TOGGLE, khong phai upsert.",
                checkDbNote = "Mst_Zone_CheckDB(..., TConst.Flag.Yes, \"\", ...) - vung PHAI TON TAI nhung tham so strFlagActiveListToCheck truyen CHUOI RONG => CO Y KHONG kiem dang bat hay tat (neu khong thi khong bao gio bat lai duoc vung da tat).",
                twoDbNote = "Nguon ghi CA _dbMain va _dbWH (hai lan MyBuildDBDT_Common + cung mot cau update)."
            });
        }).RequireAuthorization();


        // #4901 — ĐÃ XOÁ "/api/caractualprices*" (CarActualPrice, bảng tự tạo CarId+UnitPriceActual, KHÔNG guard
        // PaymentStatus/vai trò Sales): trùng nghiệp vụ với "/api/cars/{carId}/update01" (CarVinMaster, ~dòng 38787)
        // — bản ĐÓ mới port đủ guard thật của CarCarUpdate01_New20181119 (PaymentStatus='P', 3 guard tồn tại khi
        // IsUserFromSales='1'). Cùng mẫu hình "2 nguồn sự thật" như ForeignContract (#4301). wwwroot/updatecar.html
        // đã trỏ lại /api/cars/{carId}/update01 + GET /api/cars/prices.

        // ===== Lệnh đặt xe từ nhà máy (POCommand — port 1:1 FrmNewHMCOrder/FrmMngHMCOrder, DMSales.Foton) =====
        // #5784: them poCmdCode (o nhap LIKE %...%) + orderMonthFrom/orderMonthTo (loc khoang, nguon
        // FrmMngHMCOrder dung >=/<= tren OrderMonth chu khong chi mot thang) — FrmMngHMCOrder.btnSearch_Click
        // -> SalesService.SearchPOCommand(poCmdCode, orderMonthFrom, orderMonthTo, dataWH). Giu `month` (khop
        // dung 1 thang) de tuong thich nguoc; OrderMonth dang "YYYYMM" (khong dau gach) nen so chuoi = so
        // thoi gian (dung quy uoc dateGroupingUsesIso da dung noi khac).
        // #127 #Round127 POCommands audit
        app.MapGet("/api/pocommands", async (AppDbContext db, ITenantContext t, string? status, string? month,
            string? flagActive, string? poCmdCode, string? orderMonthFrom, string? orderMonthTo) =>
        {
            var q = db.POCommands.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(o => o.Status == status);
            if (!string.IsNullOrWhiteSpace(month)) q = q.Where(o => o.OrderMonth == month);
            if (!string.IsNullOrWhiteSpace(poCmdCode)) q = q.Where(o => o.PoCmdCode.Contains(poCmdCode!.Trim().ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(orderMonthFrom)) q = q.Where(o => o.OrderMonth.CompareTo(orderMonthFrom!.Trim()) >= 0);
            if (!string.IsNullOrWhiteSpace(orderMonthTo)) q = q.Where(o => o.OrderMonth.CompareTo(orderMonthTo!.Trim()) <= 0);
            // Nguồn lọc theo cờ FlagActive (không có trạng thái); giữ tham số `status` cho tương thích cũ.
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(o => o.FlagActive == flagActive);
            var items = await q.OrderByDescending(o => o.Id).Take(500).Select(o => new
            {
                o.PoCmdCode, o.OrderMonth, o.ProductionMonth, o.ExpectedMonth, o.FlagActive, o.CreatedBy, o.CreatedAt,
                o.CreatedDate, o.LogLUDateTime, o.LogLUBy,   // #127 #Round127 §12
                lines = db.POCommandLines.Count(l => l.OrgId == t.OrgId && l.PoCmdId == o.Id),
                totalQty = db.POCommandLines.Where(l => l.OrgId == t.OrgId && l.PoCmdId == o.Id).Sum(l => (int?)l.Quantity) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #127 #Round127 POCommands create
        app.MapPost("/api/pocommands", async (POCommandDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // ===== #173 port TRỌN `OrderPOCommandCreate_New20181119` (DataWH/Biz.HTC.WH.cs:28295, csproj 272) =====
            // BƯỚC 3B: hàm bắt đầu **cùng dòng 28295 ở CẢ HAI máy**, vùng 266 dòng md5 `076e3384` KHỚP.
            // TWIN: WS 32-bit (`App_Code/WSHTC.cs:5377`) và 64-bit (`WSHTC.asmx.cs:7286`) gọi **cùng** bản.
            // ⚠️ Lượt trước grep `_biz.Ord_POCommand` ra mỗi `_Get`/`_GetWH` rồi tưởng cụm chỉ có đọc —
            //    tên lệnh thật là `OrderPOCommandCreate` (KHÔNG có tiền tố `Ord_`). Lại đúng lớp "grep sai tên".
            //
            // 🔴 BỐN sai chiều của port cũ, sửa hết trong lượt này:
            //   1. **Số lệnh do NGƯỜI DÙNG nhập** (`strPOCommandCode`), guard `Length >= TConst.HTCConst.MinLengthCode` (=5).
            //      Port cũ tự sinh `"POC"+timestamp` ⇒ mã không khớp hệ nguồn (cùng lỗi đã gặp ở phiếu điều chỉnh).
            //   2. **Ba cột tháng do SERVER TỰ TÍNH**, không lấy input:
            //      `OrderMonth` = tháng hiện tại · `ProductionMonth` = +1 tháng · `ExpectedMonth` = +2 tháng.
            //   3. **`ModelCode` SUY RA từ `SpecCode`** qua `myCommon_CheckSpecCode` (`dr["ModelCode"] = dt_Mst_CarSpec...`),
            //      KHÔNG lấy từ input; và cặp model–màu phải khớp master (`myCommon_CheckMatchingModelAndColor`).
            //   4. Nguồn chỉ chặn `Quantity < 0` ⇒ **dòng số lượng 0 là HỢP LỆ**. Port cũ lọc `Quantity > 0`,
            //      tức âm thầm **vứt bỏ** các dòng đặt 0 xe — sai dữ liệu, không sai build.
            var code = (dto.PoCmdCode ?? "").Trim().ToUpperInvariant();
            if (code.Length < 5)
                return Results.BadRequest(new { error = "OrderPOCommandCreate_InvalidPOCommandCode" });
            if (await db.POCommands.AnyAsync(x => x.OrgId == t.OrgId && x.PoCmdCode == code))
                return Results.BadRequest(new { error = "CommonAppData_OrdPOCommandCodeFound" });

            // `TableDetailBeBlank`
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.SpecCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "OrderPOCommandCreate_TableDetailBeBlank" });

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            // #B34 StandardizeMonth (Utils.cs:382-389) tra "yyyy-MM-01", KHONG phai "yyyyMM".
            var orderMonth = now.ToString("yyyy-MM") + "-01";
            var productionMonth = now.AddMonths(1).ToString("yyyy-MM") + "-01";
            var expectedMonth = now.AddMonths(2).ToString("yyyy-MM") + "-01";

            // Quét từng dòng: khoá trùng · số lượng · spec · cặp model–màu.
            var seen = new HashSet<string>();
            var built = new List<POCommandLine>();
            foreach (var l in lines)
            {
                var spec = l.SpecCode!.Trim().ToUpperInvariant();
                var color = (l.ColorCode ?? "").Trim().ToUpperInvariant();
                var lcTemp = (l.LCTemp ?? "").Trim().ToUpperInvariant();

                // `InvalidDetailQuantity`: nguồn chặn ÂM, cho phép 0.
                if (l.Quantity < 0)
                    return Results.BadRequest(new { error = "OrderPOCommandCreate_InvalidDetailQuantity", specCode = spec });

                // `myCommon_CheckSpecCode(..., Flag.Active)` ⇒ lấy ModelCode TỪ MASTER.
                var sp = await db.CarSpecs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SpecCode == spec && x.FlagActive == "1");
                if (sp is null) return Results.BadRequest(new { error = "CommonAppData_SpecCodeNotFound", specCode = spec });
                var model = sp.ModelCode;

                // `myCommon_CheckMatchingModelAndColor` — cặp model–màu phải có trong master màu.
                if (color.Length > 0)
                {
                    var okColor = await db.MstCarColors.AnyAsync(x => x.OrgId == t.OrgId && x.ModelCode == model && x.ColorCode == color && x.FlagActive == "1");
                    if (!okColor) return Results.BadRequest(new { error = "CommonAppData_ColorCodeNotFound", specCode = spec, colorCode = color });
                }

                // `DuplicateKeyDetail` — khoá NĂM phần của nguồn: |POCommandCode||LCTemp||SpecCode||ModelCode||ColorCode|
                var key = $"|{code}||{lcTemp}||{spec}||{model}||{color}|";
                if (!seen.Add(key))
                    return Results.BadRequest(new { error = "OrderPOCommandCreate_DuplicateKeyDetail", key });

                built.Add(new POCommandLine
                {
                    OrgId = t.OrgId, SpecCode = spec, SpecDesc = sp.SpecDesc,
                    ModelCode = model,          // suy ra từ master, KHÔNG lấy input
                    ColorCode = color, PortCode = l.PortCode, PlantCode = l.PlantCode,
                    LCTemp = lcTemp, Quantity = l.Quantity,
                    LogLUDateTime = l.LogLUDateTime ?? now, LogLUBy = l.LogLUBy ?? who   // #127 #Round127 §12
                });
            }

            var o = new POCommand
            {
                OrgId = t.OrgId, PoCmdCode = code,
                OrderMonth = orderMonth, ProductionMonth = productionMonth, ExpectedMonth = expectedMonth,
                CreatedBy = who,
                CreatedAt = now,
                CreatedDate = dto.CreatedDate ?? now, LogLUDateTime = dto.LogLUDateTime ?? now, LogLUBy = dto.LogLUBy ?? who,   // #127 #Round127 §12
                FlagActive = "1", Status = "Draft",
            };
            db.POCommands.Add(o); await db.SaveChangesAsync();
            foreach (var b in built) { b.PoCmdId = o.Id; db.POCommandLines.Add(b); }
            await db.SaveChangesAsync();
            return Results.Ok(new { o.PoCmdCode, o.OrderMonth, o.ProductionMonth, o.ExpectedMonth, o.CreatedBy, o.FlagActive,
                o.CreatedAt, o.CreatedDate, o.LogLUDateTime, o.LogLUBy,   // #127 #Round127 §12
                lines = built.Count, totalQty = built.Sum(l => l.Quantity) });
        }).RequireAuthorization();


        // #127 #Round127 POCommands lines
        app.MapGet("/api/pocommands/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.POCommands.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PoCmdCode == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_OrdPOCommandCodeNotFound", no });
            var lines = await db.POCommandLines.Where(l => l.OrgId == t.OrgId && l.PoCmdId == o.Id)
                .Select(l => new { l.SpecCode, l.SpecDesc, l.ModelCode, l.ColorCode, l.PortCode, l.PlantCode, l.LCTemp, l.Quantity, l.LogLUDateTime, l.LogLUBy }).ToListAsync();
            return Results.Ok(new { o.PoCmdCode, o.OrderMonth, o.ProductionMonth, o.ExpectedMonth, o.FlagActive, o.CreatedBy, o.CreatedAt, o.CreatedDate, o.LogLUDateTime, o.LogLUBy, count = lines.Count, lines, totalQty = lines.Sum(x => x.Quantity) });   // #127 #Round127 §12
        }).RequireAuthorization();


        // ⚠️ ĐÃ BỎ `/send`: nguồn KHÔNG có bước "gửi hãng" — `Ord_POCommand` không có cột trạng thái nào.
        // 🔴 HUỶ LỆNH — `OrderPOCommandCancel_New20181119` (Biz.HTC.WH.cs:28555-28640): guard
        // `myOrder_CheckPOCommand(..., Flag.Active)` rồi gán `FlagActive = Flag.Inactive` ("0").
        // Đây là **hành động đổi trạng thái DUY NHẤT** của cụm này.
        // #127 #Round127 POCommands cancel
        app.MapPost("/api/pocommands/{no}/cancel", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.POCommands.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PoCmdCode == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_OrdPOCommandCodeNotFound", no });
            if (o.FlagActive != "1") return Results.BadRequest(new { error = "CommonAppData_OrdPOCommandStatusNotMatched" });
            o.FlagActive = "0";
            o.LogLUDateTime = DateTime.Now;
            o.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { o.PoCmdCode, o.FlagActive, o.LogLUDateTime, o.LogLUBy });
        }).RequireAuthorization();


        // ===== Hóa đơn dịch vụ (Ser_Invoice — port 1:1 FrmInvoice) =====
        app.MapGet("/api/serviceinvoices", async (AppDbContext db, ITenantContext t, string? status, string? ro) =>
        {
            var q = db.ServiceInvoices.Where(i => i.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(i => i.Status == status);
            if (!string.IsNullOrWhiteSpace(ro)) q = q.Where(i => i.RONo.Contains(ro.ToUpper()));
            var items = await q.OrderByDescending(i => i.Id).Take(500).Select(i => new
            {
                i.InvoiceNo, i.RONo, i.SubTotal, i.VatPercent, i.VatAmount, i.DiscountAmount, i.TotalAmount, i.PaymentType, i.Status, i.PaidAt,
                // GAP đã vá: 6 cột tiền/điểm trước đây không được trả về
                i.AmountFromMC, i.AmountDiscountOther, i.TotalBeforeTax, i.TotalAfterTax, i.PointTotal, i.CardTypeExpect, i.CreatedAt   // #1258 §12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, totalRevenue = items.Where(x => x.Status == "Paid").Sum(x => x.TotalAmount), items });
        }).RequireAuthorization();


        // Lập hóa đơn từ RO: kéo Σ tiền công + Σ (SL×đơn giá PT), áp VAT + chiết khấu
        app.MapPost("/api/serviceinvoices", async (ServiceInvoiceDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.RONo)) return Results.BadRequest(new { error = "Cần RONo." });
            var roNo = dto.RONo.Trim().ToUpperInvariant();
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (ro is null) return Results.NotFound(new { error = $"Không tìm thấy RO {roNo}." });
            if (ro.Status is "HRO" or "INGA") return Results.BadRequest(new { error = "RO chưa sửa xong, chưa lập hóa đơn được." });   // #376 mã Ser_RO_Stage
            if (await db.ServiceInvoices.AnyAsync(x => x.OrgId == t.OrgId && x.RONo == roNo && x.Status == "Paid"))
                return Results.BadRequest(new { error = "RO đã có hóa đơn thanh toán." });
            var svcTotal = await db.RoServiceItems.Where(s => s.OrgId == t.OrgId && s.RoId == ro.Id).SumAsync(s => (decimal?)s.Amount) ?? 0;
            var partTotal = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && p.RoId == ro.Id).SumAsync(p => (decimal?)(p.NeedQty * p.UnitPrice)) ?? 0;
            var subTotal = svcTotal + partTotal;
            var vatPercent = dto.VatPercent < 0 ? 0 : dto.VatPercent;
            var discount = dto.DiscountAmount < 0 ? 0 : dto.DiscountAmount;

            // GAP đã vá — luật txtAmountDiscountOther_EditValueChanging của FrmInvoice:
            // "chiết khấu khác" phải là SỐ NGUYÊN >= 0, form gốc CHẶN NHẬP (e.Cancel) nếu vi phạm.
            // API không có sự kiện gõ nên phải kiểm ở server, nếu không sẽ lọt số lẻ/số âm.
            var amountDiscountOther = dto.AmountDiscountOther;
            if (amountDiscountOther < 0 || amountDiscountOther != Math.Floor(amountDiscountOther))
                return Results.BadRequest(new { error = "Chiết khấu khác phải là số nguyên dương(>=0)!" });

            // Chiết khấu từ hãng (AmountFromMC) — nguồn tách RIÊNG với chiết khấu khác để còn đối soát.
            var amountFromMC = dto.AmountFromMC < 0 ? 0 : dto.AmountFromMC;

            var vatAmount = Math.Round(subTotal * vatPercent / 100m, 0);
            var totalBeforeTax = subTotal;
            var totalAfterTax = subTotal + vatAmount;
            // Tổng phải trả = sau thuế − (chiết khấu chung + chiết khấu hãng + chiết khấu khác)
            var total = totalAfterTax - discount - amountFromMC - amountDiscountOther;
            if (total < 0) total = 0;

            var no = "INV" + DateTime.Now.ToString("yyMMddHHmmss");
            var inv = new ServiceInvoice
            {
                OrgId = t.OrgId, InvoiceNo = no, RONo = roNo, SubTotal = subTotal, VatPercent = vatPercent, VatAmount = vatAmount,
                DiscountAmount = discount, TotalAmount = total, PaymentType = dto.PaymentType, Status = "Draft",
                // GAP đã vá: 6 cột tiền/điểm của FrmInvoice
                AmountFromMC = amountFromMC, AmountDiscountOther = amountDiscountOther,
                TotalBeforeTax = totalBeforeTax, TotalAfterTax = totalAfterTax,
                PointTotal = dto.PointTotal < 0 ? 0 : dto.PointTotal, CardTypeExpect = dto.CardTypeExpect
            };
            db.ServiceInvoices.Add(inv); await db.SaveChangesAsync();
            return Results.Ok(new
            {
                inv.InvoiceNo, inv.RONo, inv.SubTotal, inv.VatAmount, inv.DiscountAmount, inv.TotalAmount, status = inv.Status,
                inv.AmountFromMC, inv.AmountDiscountOther, inv.TotalBeforeTax, inv.TotalAfterTax, inv.PointTotal, inv.CardTypeExpect
            });
        }).RequireAuthorization();


        // Thanh toán → Paid; nếu RO đang CheckEnd thì đẩy sang Paid (tích hợp workflow RO)
        app.MapPost("/api/serviceinvoices/{no}/pay", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var inv = await db.ServiceInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InvoiceNo == no);
            if (inv is null) return Results.NotFound(new { no });
            if (inv.Status != "Draft") return Results.BadRequest(new { error = "Hóa đơn đã thanh toán." });
            inv.Status = "Paid"; inv.PaidAt = DateTime.Now;
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == inv.RONo);
            string? roAdvanced = null;
            if (ro is not null && ro.Status == "CEND") { ro.Status = "PAID"; roAdvanced = "PAID"; }   // #376
            await db.SaveChangesAsync();
            return Results.Ok(new { inv.InvoiceNo, status = inv.Status, roAdvancedTo = roAdvanced });
        }).RequireAuthorization();


        // ===== Chiến dịch dịch vụ (Ser_Campaign — port 1:1 FrmCampaignCreate) =====
        // ===== ⚪⚪⚪ #749 CỤM `SerCampaign*` (`BizCarSv.Service.cs`) — MẪU NGƯỢC ĐẸP NHẤT VỀ PHÂN TÁCH CSDL =====
        // `_Create` :8922-9127 md5 `a8417239` · `_Update` :9128-9329 `cd9940fb` · `_Delete` :9330-9550 `3c06e65a` ·
        // `_Get` :9551-9693 `3e5aa9a7` · `_ListCustomerGet` :9721-9916 `8ae880bc`.
        // Endpoint `/api/campaigns` GET+POST đã có ⇒ vòng này vá + bổ sung PUT/DELETE, KHÔNG tính màn mới.
        //
        // ⚪⚪⚪ **KHÉP LẠI MỘT NGHI VẤN CŨ: "chiến dịch không đẩy xuống DB đại lý" KHÔNG PHẢI LỖ HỔNG**
        //   Một vòng trước tôi ghi (mục `campaignDealerWriteIsDisabled`): trong `SerCampaignCreate`, khối ghi DB đại lý
        //   **bị comment trọn** — `//if (bNeedTransaction_Dealer) { //_dbDealer.SaveData("Ser_Campaign", dt_Cam_WH);`
        //   ⇒ nhận xét đúng, nhưng **chưa đủ để kết luận**. Nay đọc nốt `_Delete` thì thấy **đối xứng hoàn hảo**:
        //     `_dbMain.ExecQuery(strSqlDelete, …)` · `_dbWH.ExecQuery(strSqlDelete, …)` · rồi
        //     `// Save in Data Dealer:` `//if (bNeedTransaction_Dealer)` `//{` `// _dbDealer.ExecQuery(…)` ← **cũng comment trọn**
        //   và `_Update` thì `_dbDealer` = **0 lần**. ⇒ Cả **tạo, sửa lẫn xoá** đều cắt đường đại lý theo **cùng một cách**.
        //   Không tạo ở đại lý thì không cần xoá ở đại lý ⇒ đây là **quyết định thiết kế nhất quán**, không phải sơ suất.
        //   📌 Đúng luật #719 theo chiều khó nhất: khối bị comment **không** chứng minh tính năng chết, nhưng **ba khối
        //     bị comment giống hệt nhau ở ba hàm khác nhau** thì chứng minh được **chủ ý**. Bằng chứng là **tính đối xứng**,
        //     không phải bản thân dấu `//`.
        //
        // ⚪⚪ **GUARD ĐỌC ĐÚNG NƠI CÓ DỮ LIỆU GIAO DỊCH** — mẫu ngược cho cả loạt "quên WH/quên đại lý" (#726/#742/#748):
        //   `_Delete` chặn xoá chiến dịch đã phát sinh lệnh sửa chữa, bằng **hai** truy vấn trên `**_dbDealer**`:
        //     `dtSer_ROServiceItems = _dbDealer.ExecQuery(…)` → `SerCampaignDelete_ExistROService`
        //     `dtSer_ROPartItems    = _dbDealer.ExecQuery(…)` → `SerCampaignDelete_ExistROPart`
        //   trong khi lệnh `delete from Ser_Campaign` chạy trên `_dbMain` + `_dbWH`. **Đọc ở nơi có RO, xoá ở nơi có danh mục.**
        //   Ở WS Main `_dbDealer ≡ _dbMain` (#733) nên vẫn đúng; ở WS đại lý thì đọc trúng CSDL chứa RO thật. Cả hai chiều đều đúng.
        // ⚪ **`Rows[0]` Ở ĐÂY LÀ AN TOÀN** (khác #743/#745): nó nằm **sau** `if (dt.Rows.Count > 0)` và chỉ dùng để
        //   nhét `ROID`/`RONo`/`PartCode` vào thông báo lỗi ⇒ đúng cách. Ghi ra để lượt sau khỏi báo nhầm theo mẫu.
        // ⚪ Guard đếm theo luật #747: `_Create` = 2 · `_Update` = 3 · `_Delete` = 1 helper **+ 2 `Raise` trực tiếp** ·
        //   `_Get` = 0 · `_ListCustomerGet` = 0. Cặp create/update lại lệch đúng một guard (#404) — khuôn đúng lần thứ tư.
        // 🔴 `_ListCustomerGet` đọc **duy nhất** trên `_dbDealer` (`_dbMain` = 0) ⇒ danh sách khách của chiến dịch
        //   **chỉ tồn tại ở CSDL đại lý**; gọi hàm này tại WS Main sẽ đọc `_dbMain` (do `_dbDealer ≡ _dbMain`) và
        //   **không thấy khách của đại lý nào cả**. Đây là hệ quả trực tiếp của kiến trúc trên — cần biết khi port.
        // 📌 Mini một CSDL nên không tái hiện được phân tách này; hai endpoint dưới trả cờ để giữ phát hiện.
        app.MapPut("/api/campaigns/{no}", async (string no, CampaignDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var code = no.Trim().ToUpperInvariant();
            // #913: CamNo chi duy nhat TRONG PHAM VI 1 dai ly — can dealerCode de phan biet khi 2 dai ly cung ma.
            var q = db.Campaigns.Where(x => x.OrgId == t.OrgId && x.CamNo == code);
            if (dto.DealerCode != null) q = q.Where(x => x.DealerCode == dto.DealerCode);
            var c = await q.FirstOrDefaultAsync();
            if (c is null) return Results.NotFound(new { camNo = code });
            if (dto.FinishDate is DateTime fd2 && dto.StartDate is DateTime sd2 && fd2 < sd2)
                return Results.BadRequest(new { error = "Ngày kết thúc phải ≥ ngày bắt đầu." });
            if (!string.IsNullOrWhiteSpace(dto.CamName)) c.CamName = dto.CamName;
            if (dto.StartDate.HasValue) c.StartDate = dto.StartDate.Value;
            c.FinishDate = dto.FinishDate ?? c.FinishDate;
            if (dto.Content != null) c.Content = dto.Content;
            // #1079: SerCampaignUpdate (Service.cs:9903) chi ghi LogLUDateTime/LogLUBy khi SUA (khong dong CreatedDate/CreatedBy).
            c.LogLUDateTime = DateTime.Now; c.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { c.CamNo, c.CamName, c.StartDate, c.FinishDate, c.DealerCode, notPushedToDealerDb = "nguon: khoi ghi _dbDealer bi comment tron o CA Create lan Delete, va _Update khong cham _dbDealer => CO CHU Y, khong phai thieu sot" });
        }).RequireAuthorization();


        app.MapDelete("/api/campaigns/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var code = no.Trim().ToUpperInvariant();
            var c = await db.Campaigns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamNo == code);
            if (c is null) return Results.NotFound(new { camNo = code });
            // Guard 1: FrmCampaignCreate.cs:614-618 — chỉ xoá chiến dịch khi danh sách liên hệ trống.
            var hasContacts = await db.CampaignContacts.AnyAsync(x => x.OrgId == t.OrgId && x.CampaignId == c.Id);
            if (hasContacts)
                return Results.BadRequest(new { error = "Chỉ xóa chiến dịch khi danh sách liên hệ trống (Ser_CamContact)." });

            // Guard 2: Chặn xoá khi chiến dịch đã phát sinh dòng dịch vụ / phụ tùng trong lệnh sửa chữa (RO).
            var camIdStr = c.Id.ToString();
            var rejRoIds = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.Status == "REJ").Select(x => x.Id).ToListAsync();
            var hasRoService = await db.RoServiceItems.AnyAsync(x => x.OrgId == t.OrgId && !rejRoIds.Contains(x.RoId) && (x.CamID == camIdStr || x.CamID == c.CamNo || x.CamMarketingNo == c.CamNo));
            var hasRoPart = await db.RoPartItems.AnyAsync(x => x.OrgId == t.OrgId && !rejRoIds.Contains(x.RoId) && (x.CamID == camIdStr || x.CamID == c.CamNo || x.CamMarketingNo == c.CamNo));
            if (hasRoService || hasRoPart)
                return Results.BadRequest(new { error = "Không thể xoá chiến dịch đã phát sinh trong lệnh sửa chữa (RO)." });

            db.Campaigns.Remove(c);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code, note = "ĐÃ TRẢ NỢ: Đã bổ sung 1:1 guard kiểm tra danh sách liên hệ Ser_CamContact và dòng RO RoServiceItem/RoPartItem theo CamID/CamMarketingNo" });
        }).RequireAuthorization();


        // ===== 🔴 #1544 `SerCampaignGet` (LIVE, `BizCarSv.Service.cs:10253`, WS `HTCWSCarSv/WSCarSv.asmx.cs:5643`) =====
        // WebMethod LIVE chưa từng có route (grep tên hàm = 0 hit). KHÁC `GET /api/campaigns` ở dưới (port WinForm
        //   FrmSer_CampaignMarketing, lọc `active` theo NGÀY + `dealerCode`): hàm này lọc theo **NĂM danh sách `|`**.
        // Nguồn: `SELECT sp.* FROM Ser_Campaign sp WHERE (1=1)` + 5 `SqlUtils.BuildClause("and", "sp.<col>", <list>, "@p")`:
        //   `sp.CamID` · `sp.DealerCode` · `sp.CamNo` · `sp.CamName` · `sp.IsActive`. **Không `ORDER BY`**.
        // ⚠️ `BuildClause` bỏ IM LẶNG điều kiện khi đầu vào rỗng (luật #410) ⇒ tham số trống = bỏ điều kiện (trả trọn danh mục).
        // 📌 Mini: `Ser_Campaign.CamID` → `Campaign.Id`; `IsActive` → `Campaign.Status`. Entity `Campaign` đủ cột ⇒ KHÔNG cần §12.
        // 3B: thân hàm LỆCH giữa hai cây — V20.2023.Release có THÊM một dòng `-- order by sp.StartDate desc` nhưng **BỊ COMMENT**
        //   (`--`), nên cả hai cây đều KHÔNG `ORDER BY`. Port theo cây CHUẨN V20 (không ORDER BY) + sắp tường minh cho ổn định.
        app.MapGet("/api/campaigns/get", async (AppDbContext db, ITenantContext t,
            string? camIDConditionList, string? dealerCodeConditionList, string? camNoConditionList,
            string? camNameConditionList, string? isActiveConditionList) =>
        {
            var q = db.Campaigns.Where(c => c.OrgId == t.OrgId);
            // BuildClause("and", "sp.<col>", <list>, "@p") — mọi bộ lọc là danh sách phân tách bằng '|'.
            if (!string.IsNullOrWhiteSpace(camIDConditionList))
            {
                var v = camIDConditionList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                q = q.Where(c => v.Contains(c.Id.ToString()));
            }
            if (!string.IsNullOrWhiteSpace(dealerCodeConditionList))
            {
                var v = dealerCodeConditionList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                q = q.Where(c => c.DealerCode != null && v.Contains(c.DealerCode));
            }
            if (!string.IsNullOrWhiteSpace(camNoConditionList))
            {
                var v = camNoConditionList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                q = q.Where(c => v.Contains(c.CamNo));
            }
            if (!string.IsNullOrWhiteSpace(camNameConditionList))
            {
                var v = camNameConditionList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                q = q.Where(c => v.Contains(c.CamName));
            }
            if (!string.IsNullOrWhiteSpace(isActiveConditionList))
            {
                var v = isActiveConditionList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                q = q.Where(c => v.Contains(c.Status));
            }
            // Nguồn KHÔNG `ORDER BY` ⇒ Mini sắp tường minh theo `CamNo` cho ổn định.
            var items = await q.OrderBy(c => c.CamNo)
                .Select(c => new { c.Id, c.CamNo, c.CamName, c.StartDate, c.FinishDate, c.Content, c.Status, c.DealerCode,
                    c.CreatedAt, c.CreatedDate, c.CreatedBy, c.LogLUDateTime, c.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1544 = "#1544: SerCampaignGet — BizCarSv.Service.cs:10253, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:5643",
                fiveBuildClauseFilters = "sp.CamID | sp.DealerCode | sp.CamNo | sp.CamName | sp.IsActive (BuildClause, danh sach '|')",
                noOrderByInSource = "nguon KHONG ORDER BY; Mini sap theo CamNo cho on dinh",
                twoTreesDiffer = "3B: V20.2023.Release co them dong '-- order by sp.StartDate desc' nhung BI COMMENT => ca hai cay deu khong ORDER BY; port theo cay CHUAN V20" });
        }).RequireAuthorization();


        // #913 §12: nguồn khoá trùng CamNo theo BỘ ĐÔI (CamNo, DealerCode) — CheckExistCamNo/CheckExistCamNoModify.
        app.MapGet("/api/campaigns", async (AppDbContext db, ITenantContext t, string? active, string? dealerCode) =>
        {
            var q = db.Campaigns.Where(c => c.OrgId == t.OrgId);
            var now = DateTime.Now;
            if (active == "1") q = q.Where(c => c.StartDate <= now && (c.FinishDate == null || c.FinishDate >= now));
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(c => c.DealerCode == dealerCode);
            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new
            {
                c.CamNo, c.CamName, c.StartDate, c.FinishDate, c.Content, c.Status, c.DealerCode,
                c.CreatedAt, c.CreatedDate, c.CreatedBy, c.LogLUDateTime, c.LogLUBy,   // #1332 §12
                contacts = db.CampaignContacts.Count(x => x.OrgId == t.OrgId && x.CampaignId == c.Id),
                contacted = db.CampaignContacts.Count(x => x.OrgId == t.OrgId && x.CampaignId == c.Id && x.ContactStatus == "Contacted"),
                running = c.StartDate <= now && (c.FinishDate == null || c.FinishDate >= now)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/campaigns", async (CampaignDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // `CheckCamFieldEmpty` (BizCarSv.Service.cs, gọi từ SerCampaignCreate :9771): CamNo → Ser_Cam_CamNoEmpty,
            // DealerCode → Ser_Cam_DealerEmpty, CamName → Ser_Cam_CamNameEmpty. Trước đây thiếu guard DealerCode.
            if (string.IsNullOrWhiteSpace(dto.CamNo))
                return Results.BadRequest(new { error = "Cần CamNo và CamName.", code = "Ser_Cam_CamNoEmpty" });
            if (string.IsNullOrWhiteSpace(dto.DealerCode))
                return Results.BadRequest(new { error = "Chưa có mã đại lý.", code = "Ser_Cam_DealerEmpty" });
            if (string.IsNullOrWhiteSpace(dto.CamName))
                return Results.BadRequest(new { error = "Cần CamNo và CamName.", code = "Ser_Cam_CamNameEmpty" });
            // #250: `FrmCampaignCreate.cs` kiểm `regex.IsMatch(txtCamNo.Text)` (bản đồ regex #249).
            if (HasSpecialChar(dto.CamNo.Trim()))
                return Results.BadRequest(new { error = "Mã chương trình không được phép chứa các ký tự đặc biệt" });
            if (dto.StartDate is null) return Results.BadRequest(new { error = "Cần StartDate." });
            if (dto.FinishDate is DateTime fd && fd < dto.StartDate.Value)
                return Results.BadRequest(new { error = "Ngày kết thúc phải ≥ ngày bắt đầu." });   // guard gốc FrmCampaignCreate
            var no = dto.CamNo.Trim().ToUpperInvariant();
            if (await db.Campaigns.AnyAsync(x => x.OrgId == t.OrgId && x.CamNo == no && x.DealerCode == dto.DealerCode))
                return Results.BadRequest(new { error = $"Mã chiến dịch {no} đã tồn tại.", code = "Ser_CamNo_Exist" });
            // #1079: SerCampaignCreate (Service.cs:9698) ghi du 4 cot nhat ky (tren ban WH cua nguon) khi TAO.
            var by1079 = (partnerUserCode ?? "system").Trim(); var now1079 = DateTime.Now;
            var c = new Campaign { OrgId = t.OrgId, CamNo = no, CamName = dto.CamName, StartDate = dto.StartDate.Value, FinishDate = dto.FinishDate, Content = dto.Content, Status = "1", DealerCode = dto.DealerCode,
                CreatedDate = now1079, CreatedBy = by1079, LogLUDateTime = now1079, LogLUBy = by1079 };
            db.Campaigns.Add(c); await db.SaveChangesAsync();
            foreach (var ct in dto.Contacts ?? new())
                if (!string.IsNullOrWhiteSpace(ct.PlateNo) || !string.IsNullOrWhiteSpace(ct.CusName))
                    db.CampaignContacts.Add(new CampaignContact
                    {
                        OrgId = t.OrgId, CampaignId = c.Id,
                        PlateNo = ct.PlateNo, CusName = ct.CusName, Address = ct.Address,
                        ContactStatus = "Pending",   // nguồn FrmCamp_CustomerList đặt Status="2" = "Chưa liên hệ"
                        // GAP đã vá: 12 cột lưới FrmCamp_CustomerList trước đây bị bỏ sót
                        CusID = ct.CusID, CarID = ct.CarID, DOB = ct.DOB,
                        TradeMarkCode = ct.TradeMarkCode, ModelName = ct.ModelName,
                        Mobile = ct.Mobile, Email = ct.Email,
                        ContName = ct.ContName, ContTel = ct.ContTel, ContMobile = ct.ContMobile, ContEmail = ct.ContEmail,
                        Remark = ct.Remark
                    });
            await db.SaveChangesAsync();
            return Results.Ok(new { c.CamNo, c.CamName, contacts = (dto.Contacts ?? new()).Count });
        }).RequireAuthorization();


        app.MapGet("/api/campaigns/{no}/contacts", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.Campaigns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamNo == no);
            if (c is null) return Results.NotFound(new { no });
            var contacts = await db.CampaignContacts.Where(x => x.OrgId == t.OrgId && x.CampaignId == c.Id)
                .Select(x => new
                {
                    x.Id, x.PlateNo, x.CusName, x.Address, x.ContactStatus,
                    // GAP đã vá: 12 cột lưới gốc trước đây không được trả về
                    x.CusID, x.CarID, x.DOB, x.TradeMarkCode, x.ModelName, x.Mobile, x.Email,
                    x.ContName, x.ContTel, x.ContMobile, x.ContEmail, x.ContactDate, x.Remark
                }).ToListAsync();
            return Results.Ok(new { c.CamNo, count = contacts.Count, contacts });
        }).RequireAuthorization();


        app.MapPost("/api/campaigns/contacts/{id:long}/contacted", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var ct = await db.CampaignContacts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (ct is null) return Results.NotFound(new { id });
            ct.ContactStatus = "Contacted";
            await db.SaveChangesAsync();
            return Results.Ok(new { ct.Id, status = ct.ContactStatus });
        }).RequireAuthorization();


        // ===== Nhóm sửa chữa (Ser_GroupRepair — port 1:1 FrmGroupRepairCreate) =====
        // #356 parity 1:1 TCMotor V20 BizCarSv.Service.cs:
        //   · Create `SerGroupRepairCreate` (:11161): CheckExistGroupRNo (trùng GroupRNo+DealerCode, KHÔNG xét IsActive) ⇒ `Ser_GroupRepairNo_Exist`;
        //     CheckGroupRFieldEmpty ⇒ `Ser_GroupRepair_GroupRepairNoEmpty` / `_DealerEmpty` / `_GroupRepairNameEmpty`. GroupRNo.ToUpper();
        //     Note / IsActive chỉ gán khi khác rỗng; CreatedDate/By + LogLU* = lúc tạo; GroupRID = @@Identity.
        //   · Update `SerGroupRepairUpdate` (:11350): CheckExistGroupR(GroupRID) + field-empty + CheckExistGroupRNoModify (trùng với nhóm KHÁC
        //     đang IsActive = 1). Ghi DealerCode, GroupRNo, GroupRName, Note (kể cả rỗng), IsActive (rỗng ⇒ NULL), LogLU*.
        //   · Delete `SerGroupRepairDelete` (:11506): CheckExistGroupR rồi xoá theo GroupRID — nguồn KHÔNG kiểm KTV đang thuộc nhóm.
        //   #421 ServiceEngineer nối nhóm qua GroupRID (= GroupRepair.Id) như Ser_Engineer.GROUPRID.
        app.MapGet("/api/grouprepairs", async (AppDbContext db, ITenantContext t, long? groupRID, string? dealerCode, string? groupRNo, string? groupRName, string? isActive) =>
        {
            var q = db.GroupRepairs.Where(g => g.OrgId == t.OrgId);
            if (groupRID is not null) q = q.Where(g => g.Id == groupRID);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(g => g.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(groupRNo)) q = q.Where(g => g.GroupRNo.Contains(groupRNo.Trim().ToUpper()));
            if (!string.IsNullOrWhiteSpace(groupRName)) q = q.Where(g => g.GroupRName.Contains(groupRName.Trim()));
            if (!string.IsNullOrWhiteSpace(isActive)) q = q.Where(g => g.IsActive == isActive);
            var items = await q.OrderBy(g => g.GroupRNo)
                .Select(g => new
                {
                    GroupRID = g.Id, g.GroupRNo, g.GroupRName, g.Note, g.IsActive, g.DealerCode, g.CreatedDate, g.CreatedBy, g.LogLUDateTime, g.LogLUBy,
                    g.CreatedAt, g.UpdatedAt,
                    engineers = db.ServiceEngineers.Count(e => e.OrgId == t.OrgId && e.GroupRID == g.Id)   // #421
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/grouprepairs/{groupRID:long}", async (long groupRID, AppDbContext db, ITenantContext t) =>
        {
            var g = await db.GroupRepairs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == groupRID);
            if (g is null) return Results.NotFound(new { error = "ErrCarSv.Ser_GroupRepairNo_NotFound", groupRID });
            var engineers = await db.ServiceEngineers.CountAsync(e => e.OrgId == t.OrgId && e.GroupRID == g.Id);
            return Results.Ok(new
            {
                GroupRID = g.Id, g.GroupRNo, g.GroupRName, g.Note, g.IsActive, g.DealerCode,
                g.CreatedDate, g.CreatedBy, g.LogLUDateTime, g.LogLUBy, g.CreatedAt, g.UpdatedAt,
                engineers
            });
        }).RequireAuthorization();


        app.MapGet("/api/grouprepairs/{dealerCode}/{groupRNo}", async (string dealerCode, string groupRNo, AppDbContext db, ITenantContext t) =>
        {
            var dl = dealerCode.Trim().ToUpperInvariant();
            var no = groupRNo.Trim().ToUpperInvariant();
            var g = await db.GroupRepairs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dl && x.GroupRNo == no);
            if (g is null) return Results.NotFound(new { error = "ErrCarSv.Ser_GroupRepairNo_NotFound", dealerCode = dl, groupRNo = no });
            var engineers = await db.ServiceEngineers.CountAsync(e => e.OrgId == t.OrgId && e.GroupRID == g.Id);
            return Results.Ok(new
            {
                GroupRID = g.Id, g.GroupRNo, g.GroupRName, g.Note, g.IsActive, g.DealerCode,
                g.CreatedDate, g.CreatedBy, g.LogLUDateTime, g.LogLUBy, g.CreatedAt, g.UpdatedAt,
                engineers
            });
        }).RequireAuthorization();


        // Create (GroupRID rỗng) hoặc Update (có GroupRID) — giữ một route như port cũ.
        app.MapPost("/api/grouprepairs", async (GroupRepairDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            var no = (dto.GroupRNo ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim();
            var name = (dto.GroupRName ?? "").Trim();
            GroupRepair? g = null;
            if (dto.GroupRID is not null)
            {
                g = await db.GroupRepairs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == dto.GroupRID);
                if (g is null) return Results.NotFound(new { error = "ErrCarSv.Ser_GroupRepairNo_NotFound", groupRID = dto.GroupRID });
            }
            // CheckGroupRFieldEmpty
            if (no.Length == 0) return Results.BadRequest(new { error = "ErrCarSv.Ser_GroupRepair_GroupRepairNoEmpty", message = "Chưa nhập mã nhóm sửa chữa." });
            if (dealer.Length == 0) return Results.BadRequest(new { error = "ErrCarSv.Ser_GroupRepair_DealerEmpty", message = "Chưa có mã đại lý." });
            if (name.Length == 0) return Results.BadRequest(new { error = "ErrCarSv.Ser_GroupRepair_GroupRepairNameEmpty", message = "Chưa nhập tên nhóm sửa chữa." });
            if (!string.IsNullOrWhiteSpace(dto.IsActive) && dto.IsActive != "0" && dto.IsActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "Trạng thái không hợp lệ." });
            // #249 (session-a) FrmGroupRepairCreate.cs:92 regex ký tự đặc biệt.
            if (HasSpecialChar(no)) return Results.BadRequest(new { error = "Mã nhóm sửa chữa không được phép chứa các ký tự đặc biệt" });
            var noUp = no.ToUpperInvariant();
            if (g is null)
            {
                // CheckExistGroupRNo — so khớp nguyên văn GroupRNo + DealerCode (không xét IsActive)
                if (await db.GroupRepairs.AnyAsync(x => x.OrgId == t.OrgId && x.GroupRNo == noUp && x.DealerCode == dealer))
                    return Results.Conflict(new { error = "ErrCarSv.Ser_GroupRepairNo_Exist", message = $"Mã nhóm {noUp} đã tồn tại ở đại lý {dealer}." });
                g = new GroupRepair
                {
                    OrgId = t.OrgId, DealerCode = dealer, GroupRNo = noUp, GroupRName = name,
                    Note = string.IsNullOrEmpty(dto.Note) ? null : dto.Note, IsActive = string.IsNullOrEmpty(dto.IsActive) ? "1" : dto.IsActive,
                    CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who,
                    CreatedAt = now, UpdatedAt = now
                };
                db.GroupRepairs.Add(g);
            }
            else
            {
                // CheckExistGroupRNoModify — trùng với nhóm KHÁC đang hoạt động
                if (await db.GroupRepairs.AnyAsync(x => x.OrgId == t.OrgId && x.GroupRNo == noUp && x.DealerCode == dealer && x.Id != g.Id && x.IsActive == "1"))
                    return Results.Conflict(new { error = "ErrCarSv.Ser_GroupRepairNo_Exist", message = $"Mã nhóm {noUp} đã tồn tại ở đại lý {dealer}." });
                g.DealerCode = dealer; g.GroupRNo = noUp; g.GroupRName = name; g.Note = dto.Note;
                g.IsActive = string.IsNullOrEmpty(dto.IsActive) ? null : dto.IsActive;
                g.LogLUDateTime = now; g.LogLUBy = who; g.UpdatedAt = now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                GroupRID = g.Id, g.GroupRNo, g.GroupRName, g.DealerCode, g.Note, g.IsActive,
                g.CreatedDate, g.CreatedBy, g.LogLUDateTime, g.LogLUBy, g.CreatedAt, g.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapPut("/api/grouprepairs/{groupRID:long}", async (long groupRID, GroupRepairDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            var g = await db.GroupRepairs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == groupRID);
            if (g is null) return Results.NotFound(new { error = "ErrCarSv.Ser_GroupRepairNo_NotFound", groupRID });

            var no = (dto.GroupRNo ?? g.GroupRNo).Trim();
            var dealer = (dto.DealerCode ?? g.DealerCode ?? "").Trim();
            var name = (dto.GroupRName ?? g.GroupRName).Trim();
            if (no.Length == 0) return Results.BadRequest(new { error = "ErrCarSv.Ser_GroupRepair_GroupRepairNoEmpty", message = "Chưa nhập mã nhóm sửa chữa." });
            if (dealer.Length == 0) return Results.BadRequest(new { error = "ErrCarSv.Ser_GroupRepair_DealerEmpty", message = "Chưa có mã đại lý." });
            if (name.Length == 0) return Results.BadRequest(new { error = "ErrCarSv.Ser_GroupRepair_GroupRepairNameEmpty", message = "Chưa nhập tên nhóm sửa chữa." });
            if (!string.IsNullOrWhiteSpace(dto.IsActive) && dto.IsActive != "0" && dto.IsActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "Trạng thái không hợp lệ." });
            var noUp = no.ToUpperInvariant();

            if (await db.GroupRepairs.AnyAsync(x => x.OrgId == t.OrgId && x.GroupRNo == noUp && x.DealerCode == dealer && x.Id != g.Id && x.IsActive == "1"))
                return Results.Conflict(new { error = "ErrCarSv.Ser_GroupRepairNo_Exist", message = $"Mã nhóm {noUp} đã tồn tại ở đại lý {dealer}." });

            g.DealerCode = dealer; g.GroupRNo = noUp; g.GroupRName = name;
            if (dto.Note != null) g.Note = dto.Note;
            if (!string.IsNullOrWhiteSpace(dto.IsActive)) g.IsActive = dto.IsActive;
            g.LogLUDateTime = now; g.LogLUBy = who; g.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                GroupRID = g.Id, g.GroupRNo, g.GroupRName, g.DealerCode, g.Note, g.IsActive,
                g.CreatedDate, g.CreatedBy, g.LogLUDateTime, g.LogLUBy, g.CreatedAt, g.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapPost("/api/grouprepairs/{groupRID:long}/toggle", async (long groupRID, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            var g = await db.GroupRepairs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == groupRID);
            if (g is null) return Results.NotFound(new { error = "ErrCarSv.Ser_GroupRepairNo_NotFound", groupRID });
            g.IsActive = g.IsActive == "1" ? "0" : "1";
            g.LogLUDateTime = now; g.LogLUBy = who; g.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                GroupRID = g.Id, g.GroupRNo, g.IsActive, g.LogLUDateTime, g.LogLUBy, g.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapDelete("/api/grouprepairs/{groupRID:long}", async (long groupRID, AppDbContext db, ITenantContext t) =>
        {
            var g = await db.GroupRepairs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == groupRID);
            if (g is null) return Results.NotFound(new { error = "ErrCarSv.Ser_GroupRepairNo_NotFound", groupRID });
            db.GroupRepairs.Remove(g);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = groupRID });
        }).RequireAuthorization();


        app.MapPost("/api/grouprepairs/{groupRID:long}/delete", async (long groupRID, AppDbContext db, ITenantContext t) =>
        {
            var g = await db.GroupRepairs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == groupRID);
            if (g is null) return Results.NotFound(new { error = "ErrCarSv.Ser_GroupRepairNo_NotFound", groupRID });
            db.GroupRepairs.Remove(g);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = groupRID });
        }).RequireAuthorization();


        // ===== Kỹ thuật viên (Ser_Engineer — port 1:1 FrmEngineerCreate) =====
        // ===== 🔴 #543 VÁ TRA CỨU KỸ THUẬT VIÊN THEO `SerEngineerGet_New20190625` =====
        // Nguồn: `BizCarSv.ZTemp.cs:28186 SerEngineerGet_New20190625` (kênh ClientService, #519).
        // Bản port cũ chỉ có hai bộ lọc (`group`, `q`); nguồn có **tám**, trong đó một cái là **luật nghiệp vụ**.
        //
        // 🔴 **BỘ LỌC "ĐANG LÀM / ĐÃ NGHỈ" LÀ MỘT BIỂU THỨC BA VẾ, KHÔNG PHẢI MỘT CỜ**:
        //   `strStatusConditionList == "1"` (*đang làm*) ⇒
        //     `and (( StartWorkDate is null or StartWorkDate = '' )`
        //     ` or ( StartWorkDate <= @strSysDate and (FinishWorkDate is null or FinishWorkDate = '') )`
        //     ` or ( StartWorkDate <= @strSysDate and FinishWorkDate >= @strSysDate ))`
        //   `== "2"` (*đã nghỉ **hoặc** chưa làm*) ⇒
        //     `and (( StartWorkDate > @strSysDate ) or ( FinishWorkDate is not null and FinishWorkDate <> '' and FinishWorkDate < @strSysDate ))`
        //   ⚠️ **Hai giá trị "1"/"2" là mã màn hình, không phải cột `Status` trong DB** — dễ nhầm với
        //     `ServiceEngineer.Status` vốn là thứ khác. Đặt tham số riêng `workingState` để khỏi lẫn.
        //   ⚠️ `StartWorkDate is null **or = ''**` ⇒ nguồn lưu ngày **dạng CHUỖI**; MiniHTC lưu `DateTime?`
        //     nên chỉ còn vế `null` — nêu cờ `sourceStoresWorkDatesAsString`.
        //   ⚠️ Nhóm "2" gộp **hai** trạng thái trái ngược (*chưa vào làm* và *đã nghỉ*) vào một mã.
        // 🔴 `ORDER BY g.GroupRNo` — sắp theo cột của bảng **LEFT JOIN** `Ser_GroupRepair` (cross-DB):
        //   kỹ thuật viên **chưa gán nhóm** có `GroupRNo = NULL` ⇒ SQL Server xếp **lên đầu danh sách**.
        //   Không mất dòng (LEFT còn sống — kiểm tra âm tính), nhưng thứ tự **không như người dùng đoán**.
        // ⚠️ Sáu bộ lọc còn lại đều qua `BuildClause` (bẫy #410): `EngineerID · GroupRID · DealerCode ·
        //   EngineerNo · EngineerName · IsActive · IsEngineer`. ⚠️ `with(nolock)` viết **thẳng** trên bảng chính.
        // ===== 🔴🔴🔴 #748 CỤM `SerEngineer*` (`BizCarSv.Service.cs`) — SÁU HÀM, HAI THẾ HỆ =====
        // `_Create` :11072-11271 md5 `6c506201` · `_Update` :11272-11452 `08be0129` · `_Delete` :11453-11600 `0a29f170` ·
        // `_Create01` :11773-11994 `41ef5667` · `_Update01` :11995-12188 `f41f6fd8` · `_Get01` :12189-12367 `8114f30e`.
        // Bản `…01` = thế hệ sau, thêm ba tham số `strIsEngineer` / `strStartWorkDate` / `strFinishWorkDate`.
        // Endpoint `/api/engineers` GET+POST đã có (#338/#543) ⇒ vòng này vá + bổ sung DELETE, KHÔNG tính màn mới.
        //
        // 🔴🔴🔴 **`_Create01` ĐÁNH DẤU NHẦM BẢNG ⇒ KỸ THUẬT VIÊN KHÔNG VÀO ĐƯỢC CSDL ĐẠI LÝ**
        //   Ba dòng cuối của `_Create01`, đúng theo thứ tự trong nguồn:
        //     `_dbWH.SaveData("Ser_Engineer", **dt_Engineer_WH**);`
        //     `DataTableUtils.SetDataRowStateOfAllRows(ref **dt_Engineer**, DataRowState.Added);`   ← SAI BẢNG
        //     `if (bNeedTransaction_Dealer) _dbDealer.SaveData("Ser_Engineer", **dt_Engineer_WH**);`
        //   `dt_Engineer_WH` vừa được `_dbWH.SaveData` ghi xong nên các dòng của nó **không còn ở trạng thái `Added`**;
        //   lệnh đặt lại trạng thái thì trỏ vào **`dt_Engineer`** (bảng của Main, không ai dùng nữa). ⇒ `_dbDealer.SaveData`
        //   nhận một DataTable **không có dòng nào cần chèn** ⇒ **không ghi gì**, và **không báo lỗi**.
        //   ⚪⚪ **PHẢN VÍ DỤ NẰM Ở HÀM ANH EM, CÁCH 500 DÒNG**: `_Create` (bản cũ) viết
        //     `SetDataRowStateOfAllRows(ref **dt_Engineer_WH**, DataRowState.Added);` rồi mới `_dbDealer.SaveData(…, dt_Engineer_WH)`
        //     ⇒ **đúng**. Hai hàm chỉ khác nhau **một hậu tố `_WH` trong tên biến** — và đó là toàn bộ khác biệt giữa
        //     "ghi được" và "im lặng không ghi". Họ #741/#742: sai một chữ, không ai thấy.
        //   ⇒ Hệ quả: đại lý dùng màn hình đời mới (đường `…01`, có ngày vào/nghỉ việc) **tạo kỹ thuật viên xong thì
        //     người đó không tồn tại trong CSDL đại lý** — chỉ có ở Main và WH. Mọi màn chạy tại WS đại lý sẽ không thấy.
        //
        // ⛔ **#748 ĐÍNH CHÍNH #745 (xem chi tiết tại chỗ, phía trên)**: `if (bNeedTransaction_Dealer) _dbDealer.SaveData(...)`
        //   **KHÔNG** phải "cờ transaction bị giao thêm việc". Cụm này khai `bIsWSMain` rồi `if (bIsWSMain) bNeedTransaction_Dealer = false;`
        //   ⇒ nó là cờ **"đang chạy ở WS đại lý"**, và ghi có điều kiện là để **không ghi trùng** khi `_dbDealer ≡ _dbMain` (#733).
        //   Sáu hàm của cụm này đều theo đúng khuôn đó ⇒ đây là **quy ước của tầng**, không phải sơ suất. Cùng bài học
        //   quy-mô như #746, nhưng theo hướng ngược: lần đó tôi báo **nhẹ** một lỗi hệ thống, lần này tôi báo **nặng** một khuôn đúng.
        //
        // 🔴 **HAI THẾ HỆ KHUÔN, LẦN THỨ BA** (sau #742 `JDPowerTerm`, #746 `GetMstCarModel`): `_Update` (cũ) dùng
        //   `bool bNeedTransaction` + `_log.WriteLogAsync` thủ công + `myUtils_ValidateId`; `_Update01` dùng
        //   `bNeedTransaction_Main`/`_Dealer` + `bIsWSMain` + `dtimeSys`. ⇒ **bản cũ không hề chạm `_dbDealer`**
        //   (`grep -n "_dbDealer" _Update` chỉ ra hai dòng, đều là **tham số truyền cho helper Check**, không phải ghi).
        //   ⇒ Ai còn gọi `SerEngineerUpdate` (không `01`) thì **sửa kỹ thuật viên không lan xuống CSDL đại lý**.
        // ⚪ Đếm guard theo luật mới (#747 — cộng cả `this.Check*`): `_Create`/`_Create01` = 2 · `_Update`/`_Update01` = 3 ·
        //   `_Delete` = 1 · `_Get01` = 0. Cặp create/update lại chọn đúng hai guard khác nhau (#404) — khuôn đúng lần thứ ba.
        // 📌 Mini: bổ sung `DELETE /api/engineers/{engineerNo}` (nguồn `_Delete` ghi cả Main lẫn WH; Mini một CSDL).
        app.MapDelete("/api/engineers/{engineerNo}", async (string engineerNo, AppDbContext db, ITenantContext t) =>
        {
            var no = engineerNo.Trim().ToUpperInvariant();
            var e = await db.ServiceEngineers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.EngineerNo == no);
            // Nguồn `_Delete` có guard `CheckExistEngineer` (đếm theo luật #747: `this.Check*` = 1) ⇒ mã lạ BỊ chặn.
            if (e is null) return Results.NotFound(new { engineerNo = no });
            db.ServiceEngineers.Remove(e);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                deleted = no,
                sourceCreate01LosesDealerRow = "nguon _Create01 dat DataRowState.Added cho dt_Engineer nhung SaveData(dt_Engineer_WH) => CSDL dai ly KHONG nhan dong nao; ban _Create cu thi dung",
                sourceUpdateOldGenSkipsDealer = "SerEngineerUpdate (khong 01) khong ghi _dbDealer lan nao",
            });
        }).RequireAuthorization();

        // ===== 🔴🔴🔴 #849 PARITY: `SerEngineer*` — **BA THẾ HỆ CHIA THEO LOẠI CLIENT**, và **TOÁN TỬ LỌC NGƯỢC NHAU GIỮA HAI CÂY NGUỒN** =====
        // Mini đã có đủ `GET`/`POST`/`PUT`/`DELETE /api/engineers` ⇒ **vòng parity, KHÔNG tăng bộ đếm màn**.
        //   `Service.cs:11773 Create` `166fd799` (11 tham số) · `:11973 Update` `7cc7fab5` · `:12302 Get` `a8b77c18`
        //   `:12474 Create01` `d68f5e1e` (**14** tham số) · `:12696 Update01` `9753593b` · `:12890 Get01` `0cff287d`
        //   `ZTemp.cs:23580 SerEngineerGet_New20190625`
        //
        // ⚪ **BA THẾ HỆ, CHIA THEO CỔNG VÀO — KHÔNG PHẢI THEO THỜI GIAN** (bổ sung #845/#333):
        //   `HTCWSCarSv/WSCarSv.asmx.cs` · `…20210208.cs` · `…20210412.cs` · `TERP.WSCarSv/App_Code/WSCarSv.cs`
        //     ⇒ phơi **cả** `SerEngineer{Create,Update,Get}` **lẫn** `…01` thành **hai `[WebMethod]` RIÊNG BIỆT**.
        //   `HTCWSCarSvTab/WSCarSvTab.asmx.cs` (+ bản `.20210412`) ⇒ **chỉ** `SerEngineerGet_New20190625`.
        //   ⇒ Ở #845 hai vỏ bọc **cùng tên** trỏ hai thân khác nhau (client không biết); ở đây **tên khác nhau**
        //     nên client **tự chọn**, còn **máy tính bảng** thì bị khoá vào một bản thứ ba nằm trong `ZTemp.cs`.
        //   ⇒ Vậy "bản có hậu tố = bản mới" **và** "bản thường = bản cũ" đều sai: ba bản là **ba giao diện song song**.
        //
        // 🔴🔴 **BẢN THƯỜNG GHI THIẾU BA CỘT so với `01`** (diff tập `Rows[0]["…"]` của hai hàm `Create`):
        //   `01` ghi thêm `**IsEngineer**` · `**StartWorkDate**` · `**FinishWorkDate**` (và nhận thêm đúng ba tham số
        //   cùng tên; ngoài ra `alParamsCoupleError` của `01` có thêm `"strGroupRID"`).
        //   ⇒ Kỹ thuật viên tạo qua `[WebMethod]` **`SerEngineerCreate`** (bản thường, vẫn LIVE ở cả 4 vỏ bọc) nằm trong
        //     bảng với **ba cột ấy rỗng** — trong khi `SerEngineerGet01` **lọc theo chính ba cột đó**.
        //
        // 🔴🔴🔴 **HAI CÂY NGUỒN DÙNG TOÁN TỬ NGƯỢC NHAU TRONG `SerEngineerGet01`** (diff chuẩn hoá, khác đúng 2 dòng):
        //   laptop `V20`:
        //     `zzzzClauseWhere_strStartWorkDateConditionList  = "and sp.StartWorkDate **>=** " + …;   //20120821`
        //     `zzzzClauseWhere_strFinishWorkDateConditionList = "and (sp.FinishWorkDate **<=** " + … + " or sp.FinishWorkDate is null)";  //20120821`
        //   máy 150 `V20.2023.Release`:
        //     `… "and sp.StartWorkDate **<=** " + …;`
        //     `… "and (sp.FinishWorkDate **>=** " + … + " or sp.FinishWorkDate is null)";`  (chú thích ngày đã bị gỡ)
        //   ⇒ Muốn tìm KTV **đang làm việc trong khoảng** thì phép giao đúng là `StartWorkDate <= ĐếnNgày` **và**
        //     `(FinishWorkDate >= TừNgày hoặc chưa nghỉ)` — tức **bản máy 150 đúng**, bản `V20` **ngược**.
        //   ⇒ Bản `V20` trả về KTV có ngày **vào làm sau** mốc và ngày **nghỉ trước** mốc — gần như **tập rỗng** hoặc
        //     đúng những người **không** làm trong kỳ. Đây là **khác biệt nghiệp vụ thật thứ HAI** giữa hai cây nguồn
        //     (sau #844) — và lần này bản cũ **sai nghĩa**, không chỉ thiếu nhánh.
        //   📌 Chú thích `//20120821` còn sót ở bản cũ là **dấu vết của lần sửa 2012**; bản 2023 gỡ chú thích khi sửa lại
        //     ⇒ đừng dùng chú thích-ngày để đoán bản nào mới.
        // 📌 Mini: `GET /api/engineers/workperiod` — lọc theo **phép giao đúng**, và trả kèm số KTV mà **bản `V20` sẽ bỏ sót**.
        app.MapGet("/api/engineers/workperiod", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode) =>
        {
            var dl = (dealerCode ?? "").Trim();
            var all = await db.ServiceEngineers.Where(x => x.OrgId == t.OrgId)
                .Where(x => dl.Length == 0 || x.DealerCode == dl)
                .Select(x => new { x.Id, x.EngineerNo, x.EngineerName, x.GroupRID, x.IsEngineer,
                    x.DealerCode, x.StartWorkDate, x.FinishWorkDate, x.IsActive })
                .ToListAsync();
            var f = fromDate; var tt = toDate;
            // PHEP GIAO DUNG: StartWorkDate <= ToDate VA (FinishWorkDate >= FromDate hoac chua nghi).
            var items = all.Where(e => (tt == null || e.StartWorkDate == null || e.StartWorkDate <= tt)
                                    && (f == null || e.FinishWorkDate == null || e.FinishWorkDate >= f)).ToList();
            // Ban V20 dung toan tu NGUOC: StartWorkDate >= FromDate va (FinishWorkDate <= ToDate hoac null).
            var v20 = all.Where(e => (f == null || e.StartWorkDate == null || e.StartWorkDate >= f)
                                  && (tt == null || e.FinishWorkDate == null || e.FinishWorkDate <= tt)).ToList();
            var missedByV20 = items.Where(x => !v20.Any(y => y.Id == x.Id))
                .Select(x => new { x.EngineerNo, x.EngineerName, x.StartWorkDate, x.FinishWorkDate }).ToList();
            return Results.Ok(new
            {
                fromDate = f, toDate = tt, count = items.Count, items,
                v20WouldReturn = v20.Count, missedByV20Count = missedByV20.Count, missedByV20,
                twoTreesUseOppositeOperators = "#849 KHAC BIET NGHIEP VU THAT THU HAI giua hai cay nguon (sau #844), va lan nay ban cu SAI NGHIA chu khong chi thieu nhanh. SerEngineerGet01 — laptop V20: and sp.StartWorkDate >= ... va and (sp.FinishWorkDate <= ... or sp.FinishWorkDate is null), ca hai co chu thich //20120821; may 150 V20.2023.Release: and sp.StartWorkDate <= ... va and (sp.FinishWorkDate >= ... or is null), chu thich ngay da bi go. Muon tim KTV DANG LAM VIEC TRONG KHOANG thi phep giao dung la StartWorkDate <= DenNgay VA (FinishWorkDate >= TuNgay hoac chua nghi) => ban may 150 DUNG, ban V20 NGUOC: no tra ve KTV co ngay vao lam SAU moc va ngay nghi TRUOC moc — gan nhu tap rong hoac dung nhung nguoi KHONG lam trong ky",
                dateCommentIsNotAVersionSignal = "chu thich //20120821 con sot o ban cu la dau vet cua lan sua 2012; ban 2023 GO chu thich khi sua lai => dung dung chu thich-ngay de doan ban nao moi",
                threeGenerationsSplitByClientNotByTime = "BO SUNG #845/#333: HTCWSCarSv/WSCarSv.asmx.cs + hai ban .20210208/.20210412 + TERP.WSCarSv/App_Code/WSCarSv.cs deu phoi CA SerEngineer{Create,Update,Get} LAN ...01 thanh HAI WebMethod RIENG BIET; con HTCWSCarSvTab/WSCarSvTab.asmx.cs chi phoi SerEngineerGet_New20190625 (nam trong ZTemp.cs:23580). O #845 hai vo boc CUNG TEN tro hai than khac nhau (client khong biet); o day TEN KHAC NHAU nen client TU CHON, con MAY TINH BANG bi khoa vao ban thu ba => ba ban la BA GIAO DIEN SONG SONG, khong phai cu/moi",
                plainCreateWritesThreeFewerColumns = "diff tap Rows[0][...] cua hai ham Create: ban 01 ghi them IsEngineer, StartWorkDate, FinishWorkDate (va nhan them dung ba tham so cung ten; alParamsCoupleError cua 01 co them strGroupRID). Ky thuat vien tao qua WebMethod SerEngineerCreate (ban thuong, VAN LIVE o ca 4 vo boc) nam trong bang voi BA COT AY RONG — trong khi SerEngineerGet01 LOC THEO CHINH BA COT DO",
                twoMachinesVerified849 = "3B: Create 166fd799, Create01 d68f5e1e, Update01 9753593b KHOP ca hai may; Get01 lech (0cff287d vs d456912a) => diff chuan hoa cho DUNG HAI DONG toan tu nguoc nhau o tren",
            });
        }).RequireAuthorization();

        app.MapGet("/api/engineers", async (AppDbContext db, ITenantContext t, string? group, string? q,
            string? dealerCode, string? engineerNo, string? engineerName, string? engineerType,
            string? workingState) =>
        {
            var query = db.ServiceEngineers.Where(e => e.OrgId == t.OrgId);
            var groups = await db.GroupRepairs.Where(g => g.OrgId == t.OrgId).ToDictionaryAsync(g => g.Id, g => new { g.GroupRNo, g.GroupRName });
            if (!string.IsNullOrWhiteSpace(group))
            {
                // #421 lọc nhóm nhận GroupRID hoặc mã nhóm (GroupRNo).
                long? gid = long.TryParse(group, out var gnum) ? gnum : groups.Where(kv => kv.Value.GroupRNo == group.Trim().ToUpperInvariant()).Select(kv => (long?)kv.Key).FirstOrDefault();
                query = query.Where(e => e.GroupRID == gid);
            }
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(e => e.EngineerName.Contains(q) || e.EngineerNo.Contains(q.ToUpper()));
            // #543 các bộ lọc còn thiếu của nguồn.
            if (!string.IsNullOrWhiteSpace(dealerCode)) query = query.Where(e => e.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(engineerNo)) query = query.Where(e => e.EngineerNo == engineerNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(engineerName)) query = query.Where(e => e.EngineerName.Contains(engineerName!.Trim()));
            if (!string.IsNullOrWhiteSpace(engineerType)) query = query.Where(e => e.IsEngineer == engineerType!.Trim());

            // #543 Luật "đang làm / đã nghỉ hoặc chưa làm" — ba vế / hai vế, so với NGÀY HỆ THỐNG.
            var today = DateTime.Now.Date;
            var st = (workingState ?? "").Trim();
            if (st == "1")
                query = query.Where(e => e.StartWorkDate == null
                    || (e.StartWorkDate <= today && e.FinishWorkDate == null)
                    || (e.StartWorkDate <= today && e.FinishWorkDate >= today));
            else if (st == "2")
                query = query.Where(e => e.StartWorkDate > today
                    || (e.FinishWorkDate != null && e.FinishWorkDate < today));

            var rowsE = await query.OrderBy(e => e.EngineerNo).Take(500).AsNoTracking().ToListAsync();
            // #1497 (session-a) echo TypeEngineer = Mst_Staff.StaffName theo IsEngineer (nguồn join `sp.IsEngineer = ms.StaffCode`).
            var staffCodes = rowsE.Where(e => !string.IsNullOrWhiteSpace(e.IsEngineer)).Select(e => e.IsEngineer!).Distinct().ToList();
            var staffByCode = await db.MstStaffs.Where(s => s.OrgId == t.OrgId && staffCodes.Contains(s.StaffCode)).Select(s => new { s.StaffCode, s.StaffName }).ToListAsync();
            var items = rowsE.Select(e => new { e.EngineerNo, e.EngineerName, e.GroupRID,
                    groupRNo = e.GroupRID is { } g1 && groups.TryGetValue(g1, out var gr1) ? gr1.GroupRNo : null,     // dẫn xuất hiển thị
                    groupRName = e.GroupRID is { } g2 && groups.TryGetValue(g2, out var gr2) ? gr2.GroupRName : null,
                    e.Note, e.IsActive, e.IsEngineer, e.StartWorkDate, e.FinishWorkDate, e.DealerCode, e.CreatedBy, e.LogLUDateTime, e.LogLUBy , TypeEngineer = staffByCode.FirstOrDefault(sx => sx.StaffCode == e.IsEngineer)?.StaffName }).ToList();   // #396 #421
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/engineers", async (EngineerDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.EngineerNo) || string.IsNullOrWhiteSpace(dto.EngineerName))
                return Results.BadRequest(new { error = "Cần EngineerNo và EngineerName." });
            var no = dto.EngineerNo.Trim().ToUpperInvariant();
            // 🔴 #250 PATTERN SAI: guard này dùng `[^a-zA-Z0-9_-]` — **THIẾU dấu chấm**. Pattern thật của nguồn
            //    (`FrmMdiBase.cs:46`) là `[^a-zA-Z0-9._-]` ⇒ mã có dấu chấm (vd `NV.01`) bị chặn NHẦM.
            //    Nay dùng helper chung `HasSpecialChar` để mọi nơi cùng một pattern.
            if (HasSpecialChar(no)) return Results.BadRequest(new { error = "Mã nhân viên không được nhập ký tự đặc biệt." });
            if (dto.StartWorkDate.HasValue && dto.FinishWorkDate.HasValue && dto.FinishWorkDate < dto.StartWorkDate)
                return Results.BadRequest(new { error = "Ngày bắt đầu làm việc không được lớn hơn ngày kết thúc làm việc." });
            var by = (partnerUserCode ?? "system").Trim();
            var now = DateTime.Now;
            // `SerEngineerCreate01` (BizCarSv.Service.cs:12474) gọi `CheckExistEngineerNo(EngineerNo, DealerCode)` (:576) ⇒ ném
            // `Ser_EngineerNo_Exist` khi cặp khóa đã có. Trước đây POST là UPSERT (nuốt guard); sửa dữ liệu dùng PUT /api/engineers/{engineerNo}.
            var dlrEng = string.IsNullOrWhiteSpace(dto.DealerCode) ? null : dto.DealerCode.Trim().ToUpperInvariant();
            var e = await db.ServiceEngineers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.EngineerNo == no && (dlrEng == null || x.DealerCode == dlrEng));
            if (e is not null)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_EngineerNo_Exist", message = "Mã nhân viên đã tồn tại.", engineerNo = no, dealerCode = dlrEng });
            var whoEng = user.Identity?.Name ?? "system";   // #396 Create01 ghi CreatedBy + LogLU*; Update01 ghi LogLU*
            e = new ServiceEngineer { OrgId = t.OrgId, EngineerNo = no, CreatedBy = whoEng, CreatedDate = DateTime.Now }; db.ServiceEngineers.Add(e);   // #1048
            e.LogLUDateTime = DateTime.Now; e.LogLUBy = whoEng; if (dto.DealerCode is not null) e.DealerCode = dto.DealerCode.Trim().ToUpperInvariant();
            // #421 GroupRID như nguồn (rỗng ⇒ NULL, nguồn không kiểm nhóm); GroupRCode cũ (mã) vẫn nhận ⇒ đổi ra Id (mã không có ⇒ 400).
            long? groupRID = dto.GroupRID;
            if (groupRID is null && !string.IsNullOrWhiteSpace(dto.GroupRCode))
            {
                var gc = dto.GroupRCode.Trim().ToUpperInvariant();
                var gr = await db.GroupRepairs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupRNo == gc);
                if (gr is null) return Results.BadRequest(new { error = $"Nhóm sửa chữa {gc} không tồn tại.", code = "Ser_GroupRepairNo_NotFound" });
                groupRID = gr.Id;
            }
            e.EngineerName = dto.EngineerName; e.GroupRID = groupRID; e.Note = dto.Note; e.IsActive = dto.IsActive ?? "1";
            e.IsEngineer = dto.IsEngineer; e.StartWorkDate = dto.StartWorkDate; e.FinishWorkDate = dto.FinishWorkDate; e.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { e.EngineerNo, e.EngineerName, e.GroupRID, e.IsEngineer, e.StartWorkDate, e.FinishWorkDate, e.DealerCode });
        }).RequireAuthorization();


        // ===== Yêu cầu báo giá phụ tùng (Req_PartPrice — port 1:1 FrmReq_PartPrice/Mng) =====
        // ===== 🔴 #238 XIN BÁO GIÁ PHỤ TÙNG — parity `Req_PartPrice` + `Req_PartPriceDtl` (DMSCarSv/TST) =====
        // Tầng ghi `Req_PartPriceService.cs:254` `Req_PartPrice_Save` gửi: ReqPartPriceNo · DealerCode · Description
        //   + bộ dòng, kèm **HAI cờ**: `strFlagIsDelete` và `strFlagIsCheck` (cờ thứ hai chưa port — ghi nợ).
        // BƯỚC 3B: POCO header md5 `35f57589` · POCO dòng `bf24ceeb` · Service `6fd0af13` — KHỚP 2 máy.
        // 🔴 Dòng có `DMSPartCode` và `TSTPartCode` là HAI mã KHÁC NHAU — chính là mục đích của màn (ánh xạ mã).
        // ===== 🔴🔴🔴 #717 ĐỐI CHIẾU `Req_PartPrice_Get` — VÒNG PARITY, KHÔNG TÍNH MÀN MỚI =====
        // Vỏ bọc `BizCarSv.SuggestPrice.cs:109-220` (md5 `b17a00a1`) → thân thật `Req_PartPrice_Get**X**`
        // (`:222-422`, md5 `40441f51`). BƯỚC 2: tên hàm **0 hit** nhưng route `/api/reqpartprices` **đã có** (#238)
        // ⇒ theo luật, **không viết mới** — vá bộ lọc/phân trang và ghi các phát hiện vào chính endpoint này.
        //
        // 🔴🔴🔴 **`ORDER BY` TRÊN `SELECT … INTO` ⇒ PHÂN TRANG KHÔNG ỔN ĐỊNH** (đúng luật #415):
        //     `select distinct **identity(bigint, 0, 1) MyIdxSeq**, rpp.ReqPartPriceNo`
        //     `**into #tbl_Req_PartPrice_Draft** … **order by** rpp.ReqPartPriceNo asc;`
        //   rồi trang được cắt bằng `t.MyIdxSeq >= @nFilterRecordStart and t.MyIdxSeq <= @nFilterRecordEnd`.
        //   `ORDER BY` trong một `SELECT … INTO` **không được bảo đảm** quyết định thứ tự gán `IDENTITY`
        //   (SQL Server chỉ bảo đảm tập kết quả, không bảo đảm thứ tự chèn) ⇒ **hai lần gọi cùng tham số có thể
        //   trả về hai tập bản ghi khác nhau**, trang 2 **lặp hoặc bỏ sót** so với trang 1.
        //   ⚠️ Trong thực tế SQL Server **thường** tôn trọng thứ tự này — nên đây là bẫy **im lặng và không tái hiện
        //     đều**; ghi đúng mức "không được bảo đảm", **không** khẳng định "chắc chắn sai".
        // 🔴🔴 **`left join Req_PartPriceDtl` CHẾT CÓ ĐIỀU KIỆN** (dạng thứ ba đã định danh ở #707): mệnh đề lọc do
        //   người gọi gửi được `BuildWhere` dựng trên **cả hai** bảng (`rpp.` và `rppdt.`). Lọc theo bất kỳ cột nào của
        //   bảng chi tiết ⇒ điều kiện rơi vào `WHERE` **trên bảng LEFT** ⇒ **phiếu KHÔNG có dòng chi tiết biến mất**.
        // 🔴🔴 **HAI `inner join` SANG DANH MỤC Ở CSDL KHÁC — MẤT DÒNG LÚC ĐỌC** (luật #410):
        //   · khối đầu phiếu: `inner join [_strConfig_DBName_Main].[dbo].**Mst_Dealer** md on rpp.DealerCode = md.DealerCode`
        //     ⇒ phiếu của đại lý **không có trong danh mục** ⇒ **biến mất khỏi danh sách**.
        //   · khối dòng: `inner join [...].**Mst_DeliveryForm** mdf on rppdt.DeliveryFormCode = mdf.DeliveryFormCode`
        //     ⇒ dòng có hình thức giao **lạ** ⇒ **dòng biến mất nhưng ĐẦU PHIẾU VẪN HIỆN** ⇒ người dùng thấy phiếu
        //       **thiếu dòng**, không có cảnh báo nào. Đây là hậu quả **nặng hơn** ca đại lý.
        // 🔴 **THAM SỐ CHẾT `@Today`**: `alParamsCoupleSql` nạp `"@Today", DateTime.Today.ToString("yyyy-MM-dd")` nhưng
        //   token `@Today` xuất hiện **đúng 1 lần** trong toàn hàm — chính dòng khai báo (đếm theo luật #669: **1** =
        //   khai báo mà **không có điểm dùng**) ⇒ **không câu SQL nào dùng**. Vô hại, nhưng là dấu vết một bộ lọc theo
        //   ngày đã bị gỡ mà quên dọn.
        // 🔴 **Khối `----- Clear for Debug:` BỊ COMMENT CẢ HAI DÒNG `drop table`** — mẫu thứ **sáu** của họ này
        //   (#698 · #699 · #703 · #707 · #709 · đây).
        // ⚪⚪ **DƯƠNG TÍNH LỚN — MỆNH ĐỀ LỌC DO CLIENT GỬI *KHÔNG* BỊ GHÉP THÔ**: tham số `strFt_WhereClause` thoạt
        //   nhìn là tiêm SQL toàn phần, nhưng nó đi qua
        //     `CmUtils.SqlUtils.BuildWhere(**htSpCols**, strFt_WhereClause, "@p_", ref alParamsCoupleSql)`
        //   với `htSpCols` dựng từ **schema thật** của hai bảng qua `MyBuildHTSupportedColumns(_dbDealer, …)`
        //   ⇒ **cột phải nằm trong danh sách cho phép**, và giá trị thành **SqlParameter `@p_…`**.
        //   ⇒ **Đối lập hoàn toàn với #712/#713** (bake `'@DealerCode'` bằng `StringUtils.Replace`). Cùng một tầng biz,
        //     **hai chuẩn an toàn khác hẳn nhau** — cần ghi để không kết luận "cả tầng đều bake".
        //   ⚠️ Vẫn còn nợ đã biết về `BuildWhere`: toán tử `in` không bọc nháy từng gây vỡ câu, `isnull` từng bị bỏ.
        // ⚪ **ÂM TÍNH — phân trang CÓ tham số hoá thật**: `@nFilterRecordStart`/`@nFilterRecordEnd` là SqlParameter.
        // 📌 §12 hình dạng kết quả: nguồn trả **HAI bảng rời** (đầu phiếu + dòng), mỗi bảng kèm `MyIdxSeq` để client tự
        //   ghép; **và một bảng `Summary` chỉ chứa `Count(0) MyCount`** = **tổng số bản ghi TRƯỚC khi cắt trang**.
        //   Bản Mini trước đây **không** trả tổng ⇒ đã vá (`total`).
        app.MapGet("/api/reqpartprices", async (AppDbContext db, ITenantContext t, string? dms, string? tst,
            string? reqNo, string? dealerCode, int? recordStart, int? recordCount) =>
        {
            var q = db.ReqPartPrices.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dms)) q = q.Where(r => r.DMSStatus == dms);
            if (!string.IsNullOrWhiteSpace(tst)) q = q.Where(r => r.TSTStatus == tst);
            // #717 GAP: nguồn cho lọc theo BẤT KỲ cột nào của đầu phiếu/dòng qua `BuildWhere`;
            //   Mini mở hai bộ lọc hay dùng nhất, phần còn lại ghi nợ.
            if (!string.IsNullOrWhiteSpace(reqNo)) q = q.Where(r => r.ReqNo == reqNo!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(r => r.DealerCode == dealerCode!.Trim());

            // Nguồn trả bảng `Summary` = Count(0) TRƯỚC khi cắt trang.
            var total = await q.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 2000 ? recordCount!.Value : 500;
            // Nguồn sắp `ReqPartPriceNo asc` (trong SELECT INTO). Port sắp XÁC ĐỊNH rồi mới cắt.
            var items = await q.OrderBy(r => r.ReqNo).ThenBy(r => r.Id).Skip(skip).Take(take).Select(r => new
            {
                r.ReqNo, r.DMSStatus, r.TSTStatus, r.CreatedAt, r.QuotedAt,
              // #238: 14 cột bổ sung của đầu phiếu
              r.DealerCode, r.Description, r.TSTReqPartPriceID, r.TSTSentDate, r.IsUpdatePrice,
              r.CreateBy, r.ApprDTime, r.ApprBy, r.FinishDTime, r.FinishBy, r.LUDTime, r.LUBy,
              r.LogLUDateTime, r.LogLUBy,
                lines = db.ReqPartPriceLines.Count(l => l.OrgId == t.OrgId && l.ReqId == r.Id),
                quotedTotal = db.ReqPartPriceLines.Where(l => l.OrgId == t.OrgId && l.ReqId == r.Id).Sum(l => (decimal?)(l.ReqQty * l.QuotedPrice)) ?? 0
            }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, total, skip, take, items,
                // ===== #717 =====
                orderByOnSelectIntoMakesPagingUnstable = "ORDER BY TREN SELECT … INTO => PHAN TRANG KHONG ON DINH (luat #415): select distinct identity(bigint, 0, 1) MyIdxSeq, rpp.ReqPartPriceNo INTO #tbl_Req_PartPrice_Draft … ORDER BY rpp.ReqPartPriceNo asc; roi trang duoc cat bang t.MyIdxSeq >= @nFilterRecordStart and <= @nFilterRecordEnd. ORDER BY trong mot SELECT … INTO KHONG DUOC BAO DAM quyet dinh thu tu gan IDENTITY (SQL Server chi bao dam tap ket qua, khong bao dam thu tu chen) => hai lan goi cung tham so co the tra ve hai tap ban ghi khac nhau, trang 2 LAP hoac BO SOT so voi trang 1. Thuc te SQL Server THUONG ton trong thu tu nay nen day la bay IM LANG VA KHONG TAI HIEN DEU; ghi dung muc khong-duoc-bao-dam, KHONG khang dinh chac chan sai",
                leftJoinDetailDiesConditionally = "left join Req_PartPriceDtl CHET CO DIEU KIEN (dang thu ba da dinh danh o #707): menh de loc do nguoi goi gui duoc BuildWhere dung tren CA HAI bang (rpp. va rppdt.). Loc theo bat ky cot nao cua bang chi tiet => dieu kien roi vao WHERE TREN BANG LEFT => phieu KHONG co dong chi tiet BIEN MAT",
                twoInnerJoinsToCatalogueInAnotherDb = "HAI inner join SANG DANH MUC O CSDL KHAC — MAT DONG LUC DOC (luat #410): khoi dau phieu inner join [Main].[dbo].Mst_Dealer md on rpp.DealerCode = md.DealerCode => phieu cua dai ly KHONG CO trong danh muc BIEN MAT khoi danh sach; khoi dong inner join [Main].[dbo].Mst_DeliveryForm mdf on rppdt.DeliveryFormCode = mdf.DeliveryFormCode => dong co hinh thuc giao LA thi DONG BIEN MAT NHUNG DAU PHIEU VAN HIEN => nguoi dung thay phieu THIEU DONG, khong co canh bao nao. Hau qua NANG HON ca dai ly",
                deadParameterToday = "THAM SO CHET @Today: alParamsCoupleSql nap (@Today, DateTime.Today.ToString(yyyy-MM-dd)) nhung token @Today xuat hien DUNG 1 LAN trong toan ham — chinh dong khai bao (dem theo luat #669: 1 = khai bao ma KHONG CO diem dung) => khong cau SQL nao dung. Vo hai, nhung la dau vet mot bo loc theo ngay da bi go ma quen don",
                clearForDebugCommentedSixthSample = "khoi ----- Clear for Debug: BI COMMENT CA HAI dong drop table — mau thu SAU cua ho nay (#698, #699, #703, #707, #709, day)",
                positiveClientWhereClauseIsNotConcatenatedRaw = "DUONG TINH LON — MENH DE LOC DO CLIENT GUI KHONG BI GHEP THO: tham so strFt_WhereClause thoat nhin la tiem SQL toan phan, nhung no di qua CmUtils.SqlUtils.BuildWhere(htSpCols, strFt_WhereClause, @p_, ref alParamsCoupleSql) voi htSpCols dung tu SCHEMA THAT cua hai bang qua MyBuildHTSupportedColumns(_dbDealer, …) => cot phai nam trong danh sach cho phep, va gia tri thanh SqlParameter @p_…. DOI LAP HOAN TOAN voi #712/#713 (bake @DealerCode bang StringUtils.Replace). Cung mot tang biz, HAI CHUAN AN TOAN KHAC HAN NHAU — can ghi de KHONG ket luan ca tang deu bake. Van con no da biet ve BuildWhere: toan tu in khong boc nhay tung gay vo cau, isnull tung bi bo",
                positivePagingIsProperlyParameterised = "AM TINH: phan trang CO tham so hoa that — @nFilterRecordStart/@nFilterRecordEnd la SqlParameter",
                resultShapeIsThreeTables = "§12 hinh dang ket qua: nguon tra HAI bang roi (dau phieu + dong), moi bang kem MyIdxSeq de client tu ghep; VA mot bang Summary chi chua Count(0) MyCount = TONG SO BAN GHI TRUOC KHI CAT TRANG. Ban Mini truoc day KHONG tra tong => da va (total)",
                remainingGap = "NO: nguon cho loc theo BAT KY cot nao cua Req_PartPrice/Req_PartPriceDtl qua BuildWhere; Mini moi mo reqNo + dealerCode ngoai dms/tst. Va Mini chua tra rieng hai bang theo dung hinh dang nguon (dang long dong trong dau phieu)",
            });
        }).RequireAuthorization();


        // ===== 🔴 #241 SAVE BA VAI cho `Req_PartPrice_Save` + giải nợ cờ `FlagIsCheck` =====
        // Nguồn `BizCarSv.SuggestPrice.cs:604-1180` (md5 8aafd84f, 4213 dòng — khớp 2 máy).
        // Áp cùng khuôn đã port ở #240 cho đơn đặt PT, NHƯNG đã ĐỌC LẠI từng dòng — luật khác nhau:
        //  · Guard trạng thái ở đây là `DMSReqPartPriceStatus` phải `Pending` (không phải OrderPartStatus).
        //  · Nguồn còn `Mst_Dealer_CheckDB(Exist=Yes, Active)` ⇒ **đại lý phải tồn tại VÀ đang hoạt động**
        //    (đơn đặt PT ở #240 KHÔNG có guard này — chớ suy sang nhau).
        //  · Guard TỪNG DÒNG: `Mst_DeliveryForm_CheckDB(Exist=Yes, Active)` cho mỗi dòng, và `DMSPartCode` rỗng
        //    ⇒ "Mã vật tư không được để trống!". Dòng mới đặt `ReqPartPriceDtlStatus = Pending`.
        //
        // 🔴 GIẢI NỢ `strFlagIsCheck` (ghi ở #238) — và nó là một cái bẫy TÊN BIẾN:
        //     `bool bIsCheck = StringEqual(objFlagIsCheck, TConst.Flag.No);`   (:605)
        //   ⇒ `bIsCheck` bật khi cờ = **"N"**, KHÔNG phải "Y". Tên biến ngược nghĩa giá trị.
        //   Khối `if (!bIsDelete && bIsCheck)` (:1140) kiểm: có dòng nào mà `DMSPartCode` khớp
        //   `TST_Mst_Part.TSTPartCode` **và `TSTPrice > 0`** thì ném
        //   "Mã vật tư/Giá bán đã có trong hệ thống bạn kiểm tra lại thông tin!"
        //   ⇒ nghiệp vụ: **không cho xin báo giá thứ ĐÃ CÓ GIÁ**.
        app.MapPost("/api/reqpartprices", async (ReqPartPriceDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var isDelete = string.Equals(dto.FlagIsDelete, "Y", StringComparison.OrdinalIgnoreCase);
            var reqNoIn = (dto.ReqPartPriceNo ?? "").Trim().ToUpperInvariant();

            ReqPartPrice? existing = reqNoIn.Length == 0 ? null
                : await db.ReqPartPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqNo == reqNoIn);

            // Xoá thứ chưa tồn tại ⇒ nguồn goto Done = THÀNH CÔNG im lặng (không 404).
            if (existing is null && isDelete)
                return Results.Ok(new { reqNo = reqNoIn, deleted = true, note = "YC không tồn tại — xoá coi như thành công (đúng nguồn)." });

            // Đã tồn tại ⇒ chỉ đụng được khi DMS còn "P".
            if (existing is not null && existing.DMSStatus != "P")
                return Results.BadRequest(new { error = "Chỉ sửa/xoá được YC báo giá đang Mới tạo.", dmsStatus = existing.DMSStatus });

            if (isDelete)
            {
                var oldL = await db.ReqPartPriceLines.Where(l => l.OrgId == t.OrgId && l.ReqId == existing!.Id).ToListAsync();
                db.ReqPartPriceLines.RemoveRange(oldL);
                db.ReqPartPrices.Remove(existing!);
                await db.SaveChangesAsync();
                return Results.Ok(new { reqNo = reqNoIn, deleted = true, removedLines = oldL.Count });
            }

            // Đại lý phải tồn tại + đang hoạt động (Mst_Dealer_CheckDB, :669).
            if (!string.IsNullOrWhiteSpace(dto.DealerCode))
            {
                var dlr = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dto.DealerCode!.Trim());
                if (dlr is null) return Results.BadRequest(new { error = $"Đại lý {dto.DealerCode} không tồn tại." });
                if (dlr.FlagActive != "1") return Results.BadRequest(new { error = $"Đại lý {dto.DealerCode} đang ngừng hoạt động." });
            }

            // ===== 🔴 #258 MÔ TẢ > 400 — `MSG_WARNING_REMARK` =====
            // `FrmReq_PartPriceMng.cs:846-853` kiểm `Req_PartPrice.Description` dài **> 400** khi sửa trên lưới.
            // Port cũ (#238/#241) KHÔNG có guard nào cho `Description` của YC báo giá ⇒ GAP, nay vá.
            //
            // ⚠️ MÂU THUẪN NGƯỠNG trong chính nguồn — đã kiểm cả 4 nơi dùng `MSG_WARNING_REMARK`:
            //   · `Req_PartPrice.Description`            : **400** (FrmReq_PartPriceMng:852)      ← port ở đây
            //   · `Ser_OrderComplain.Description`        : **400** ở lưới (FrmSer_OrderComplainMng:781)
            //     nhưng **256** ở form chi tiết (#233, `iLength`) ⇒ giữ **256** (chặt hơn, đã port đúng).
            //   · `Ser_SupplierPayment.Description`      : **400** ở lưới (FrmSer_SupplierPaymentMng:760)
            //     nhưng **1000** ở form nhập (#237) ⇒ giữ **1000** (đường nhập chính, đã port đúng).
            //   · `Ser_Order_PartDtl.Remark`             : **400** (FrmSer_SupplierPayment:1426)
            //   ⇒ nguồn có HAI đường nhập cho cùng cột với NGƯỠNG KHÁC NHAU; API là một cửa duy nhất nên giữ
            //     ngưỡng của **đường nhập chính**, không tự siết xuống mức của lưới sửa nhanh.
            if (!string.IsNullOrEmpty(dto.Description) && dto.Description!.Trim().Length > 400)
                return Results.BadRequest(new { error = "Ghi chú không được > 400 ký tự" });

            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.PartCode) && l.ReqQty > 0).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Lưới thông tin vật tư trống" });

            // ===== 🔴 #248 GUARD TỪNG DÒNG của FORM — `FrmReq_PartPrice_Detail.checkForm()` =====
            // Nguồn `Views/TST/FrmReq_PartPrice_Detail.cs:337-416` (md5 `f0de0f9a` — KHỚP 2 máy).
            // #241 mới port guard của BIZ (mã rỗng + hình thức giao hàng tồn tại). Form còn **5 guard nữa**
            // mà biz KHÔNG có — đúng lớp "hai tầng lệch nhau" (luật `C0-trecentesimusseptuagesimusseptimus`):
            //   · `DMSPartCode`: ký tự đặc biệt · **> 24** ký tự
            //   · `VieName`: **> 192** (chỉ kiểm khi CÓ nhập)
            //   · `VINCode`: ký tự đặc biệt · **> 24** (chỉ kiểm khi CÓ nhập)
            //   · `Remark`: **> 254** (chỉ kiểm khi CÓ nhập)
            // ⚠️ Ba ngưỡng 24/192/254 là của RIÊNG màn này — không suy sang màn khác
            //    (luật `C0-trecentesimussexagesimus`).
            // ⚠️ Lưới rỗng ⇒ "Lưới thông tin vật tư trống" (nguồn :415) — port cũ báo câu khác, nay giữ đúng nguồn
            //    ở guard đếm dòng phía trên.
            // Guard TỪNG DÒNG (nguồn quét vòng for, biz :872-905 + form :341-408).
            foreach (var l in lines)
            {
                if (string.IsNullOrWhiteSpace(l.PartCode))
                    return Results.BadRequest(new { error = "Mã vật tư không được để trống!" });
                var pc = l.PartCode.Trim();
                if (HasSpecialChar(pc))
                    return Results.BadRequest(new { error = "Mã vật tư không được phép chứa các ký tự đặc biệt", partCode = pc });
                if (pc.Length > 24)
                    return Results.BadRequest(new { error = "Mã vật tư không được > 24 ký tự", partCode = pc });
                if (!string.IsNullOrWhiteSpace(l.PartName) && l.PartName!.Trim().Length > 192)
                    return Results.BadRequest(new { error = "Tên vật tư không được > 192 ký tự", partCode = pc });
                if (!string.IsNullOrWhiteSpace(l.VINCode))
                {
                    var vin = l.VINCode!.Trim();
                    if (HasSpecialChar(vin))
                        return Results.BadRequest(new { error = "Số VIN không được phép chứa các ký tự đặc biệt", partCode = pc });
                    if (vin.Length > 24)
                        return Results.BadRequest(new { error = "VIN không được > 24 ký tự", partCode = pc });
                }
                if (!string.IsNullOrWhiteSpace(l.Remark) && l.Remark!.Trim().Length > 254)
                    return Results.BadRequest(new { error = "Ghi chú không được > 254 ký tự", partCode = pc });

                // 🔴 Form BẮT BUỘC hình thức đặt hàng ở TỪNG DÒNG (:377-381) — biz chỉ kiểm khi có giá trị.
                if (string.IsNullOrWhiteSpace(l.DeliveryFormCode))
                    return Results.BadRequest(new { error = "Chưa chọn hình thức đặt hàng", partCode = pc });
                if (!string.IsNullOrWhiteSpace(l.DeliveryFormCode))
                {
                    var dfc = l.DeliveryFormCode!.Trim().ToUpperInvariant();
                    var df = await db.Masters.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.Category == "DeliveryForm" && m.Code == dfc);
                    if (df is null || df.Status != "1")
                        return Results.BadRequest(new { error = $"Hình thức giao hàng {dfc} không tồn tại hoặc đã ngừng.", partCode = l.PartCode });
                }
            }

            // 🔴 Cờ FlagIsCheck: bật kiểm khi giá trị = "N" (đúng nguồn, tên biến ngược nghĩa).
            if (string.Equals(dto.FlagIsCheck, "N", StringComparison.OrdinalIgnoreCase))
            {
                var codes = lines.Select(l => l.PartCode.Trim().ToUpperInvariant()).ToList();
                var priced = await db.TstParts
                    .Where(p => p.OrgId == t.OrgId && codes.Contains(p.TSTPartCode) && p.TSTPrice > 0)
                    .Select(p => new { p.TSTPartCode, p.TSTPrice })
                    .FirstOrDefaultAsync();
                if (priced is not null)
                    return Results.BadRequest(new
                    {
                        error = "Mã vật tư/Giá bán đã có trong hệ thống bạn kiểm tra lại thông tin!",
                        dmsPartCode = priced.TSTPartCode, tstPrice = priced.TSTPrice,
                    });
            }

            var no = existing?.ReqNo ?? (reqNoIn.Length > 0 ? reqNoIn : "RQ" + DateTime.Now.ToString("yyMMddHHmmss"));
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var r = new ReqPartPrice
            {
                OrgId = t.OrgId, ReqNo = no,
                DMSStatus = "P", TSTStatus = "1",   // nguồn set TST=1 (Chờ duyệt) ngay khi tạo
                // #238: 3 trường mà `Req_PartPrice_Save` gửi lên + vết ghi
                DealerCode = dto.DealerCode, Description = dto.Description,
                CreateBy = who, LogLUDateTime = DateTime.Now, LogLUBy = who,
            };
            if (existing is not null)
            {
                // SỬA: giữ NGUYÊN CreateDTime/CreateBy của bản ghi cũ (:656-657), thay trọn bộ dòng.
                r.Id = existing.Id;
                r.CreatedAt = existing.CreatedAt;
                r.CreateBy = existing.CreateBy;
                db.Entry(existing).CurrentValues.SetValues(r);
                var oldL = await db.ReqPartPriceLines.Where(l => l.OrgId == t.OrgId && l.ReqId == existing.Id).ToListAsync();
                db.ReqPartPriceLines.RemoveRange(oldL);
                await db.SaveChangesAsync();
                r = existing;
            }
            else { db.ReqPartPrices.Add(r); await db.SaveChangesAsync(); }
            foreach (var l in lines)
                db.ReqPartPriceLines.Add(new ReqPartPriceLine
                {
                    OrgId = t.OrgId, ReqId = r.Id, ReqPartPriceNo = no,
                    PartCode = l.PartCode.Trim().ToUpperInvariant(), PartName = l.PartName,
                    ReqQty = l.ReqQty, QuotedPrice = 0,
                    // #238: 6 cột bổ sung của dòng. ⚠️ `TSTPartCode`/`DateEffect` do phía TST điền khi báo giá,
                    //    KHÔNG nhận lúc tạo (giống `QuotedPrice` vốn để 0).
                    DeliveryFormCode = l.DeliveryFormCode, VINCode = l.VINCode, Remark = l.Remark,
                    ReqPartPriceDtlStatus = "P",
                    LogLUDateTime = DateTime.Now, LogLUBy = who,
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReqNo, lines = lines.Count, dmsStatus = r.DMSStatus });
        }).RequireAuthorization();


        // #727 `Mst_CarModelStd_Update` (`:3646`) — port 1:1 kể cả việc **viết hoa** `ModelName`/`Remark`.
        app.MapPut("/api/carmodelstds/{code}", async (string code, CarModelStdDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            // Nguồn: SqlUtils.StandardizeParam(x) == Convert.ToString(x).Trim().ToUpper()
            static string StandardizeParam(object? v) => Convert.ToString(v ?? "")!.Trim().ToUpperInvariant();

            var modelCode = StandardizeParam(code);      // giống `_Add`: mã luôn viết hoa ⇒ nhất quán
            var modelName = StandardizeParam(dto.ModelName);   // 🔴 KHÁC `_Add` (`_Add` chỉ `.Trim()`)

            // Nguồn `_Update` CHỈ kiểm ModelName rỗng (không kiểm ModelCode rỗng — CheckDB bắt hộ).
            if (modelName.Length == 0)
                return Results.BadRequest(new { error = "ErrCarSv.Mst_CarModelStd_Update_InvalidModelName", message = "Tên model không hợp lệ." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "Cờ hoạt động không hợp lệ." });

            var row = await db.CarModelStds.Where(x => x.OrgId == t.OrgId && x.ModelCode == modelCode)
                .OrderBy(x => x.Id).FirstOrDefaultAsync();
            if (row is null)
                return Results.NotFound(new
                {
                    error = "ErrCarSv.Mst_CarModelStd_CheckDB_ModelCodeNotFound", modelCode,
                    emptyModelCodeIsCaughtHereNotByItsOwnGuard = modelCode.Length == 0,
                });

            var nameChangedOnlyByCasing = row.ModelName != null
                && !string.Equals(row.ModelName, modelName, StringComparison.Ordinal)
                && string.Equals(row.ModelName, modelName, StringComparison.OrdinalIgnoreCase);

            row.ModelName = modelName;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!.Trim();
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.Id, row.ModelCode, row.ModelName, row.Remark, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt,
                updated = true,
                nameChangedOnlyByCasing,
                // ===== #727 (đã đính chính #427) =====
                updateUppercasesNameButAddDoesNot = "CHI ModelName bi viet hoa khi SUA, giu nguyen khi THEM: _Add dung string.Format({0}, objModelName).Trim() (giu nguyen chu), _Update dung SqlUtils.StandardizeParam(objModelName) = Convert.ToString(x).Trim().ToUpper(). Da mo dinh nghia CA HAI ban (CommonUtils/DataUtils.cs:1200 va TERP.Utils/Utils.cs:222) — GIONG HET NHAU. => them Santa Fe thi luu Santa Fe; sau do SUA BAT KY TRUONG NAO => ModelName thanh SANTA FE => MAT DU LIEU HIEN THI, IM LANG, DO CHINH THAO TAC SUA. ModelCode thi CA HAI ham deu StandardizeParam => nhat quan. Da do bang nameChangedOnlyByCasing. (#427: Remark KHONG bi anh huong — xem ghi chu rieng o tren, _Update khong ghi Remark xuong DB.)",
                guardCountsDifferAcrossThreeWriters = "#404 — SO GUARD LECH HAN (dem CMyException.Raise): _Add = 2, _Update = 1, _Delete = 0. _Add kiem ModelCode rong VA ModelName rong roi CheckDB(Flag.No) = khong duoc ton tai; _Update CHI kiem ModelName rong roi CheckDB(Flag.Yes) = phai ton tai (ModelCode rong KHONG LOT vi CheckDB se khong tim thay => nem NotFound, TINH CO AN TOAN, chi khac THONG DIEP — dung khuon #689); _Delete KHONG co validate rieng nao, chi CheckDB(Flag.Yes) voi strFlagActiveListToCheck = '' => XOA DUOC CA ban ghi dang ngung lan dang hoat dong",
                updateTakesExtraParams = "_Update nhan them objFt_Cols_Upd (danh sach cot duoc phep cap nhat) va objFlagActive ma _Add khong co => cung khuon chi-ghi-cot-duoc-chi-dinh o #714 (alEffectiveColumn), va CHI SUA MOI DOI DUOC TRANG THAI HOAT DONG — giong het ket luan #715 cho ProcessCustomer*",
                negativeCommentedDsDataIsResidue = "AM TINH: khoi dsData bi comment trong _Update (//DataSet dsData = TUtils.CUtils.StdDS(...)) la TAN DU, khong phai tinh nang bi tat — dem dsData trong toan ham chi ra cac dong da comment (dung luat #719)",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #726 DANH MỤC VIN↔MODEL `Mst_VINModelOrginal_Get/_Import/_Delete/_Update` — TRẢ NỢ #691 =====
        // `BizCarSv.Master.cs` — `_Get` :9113-9237 md5 `3235b1dc` · `_Delete` :9384-9507 md5 `429708dc` ·
        // `_Import` :9509-9736 md5 `62e8c2df` · `_Update` :9738-9865 md5 `5289191d`.
        // → `GET /api/mstvinmodelorginals/search`, `POST /api/mstvinmodelorginals/import`,
        //   `DELETE /api/mstvinmodelorginals/{vinCode}`.
        // 📌 Bảng đã được tạo ở lượt trước (entity `MstVinModelOrginal`, giữ nguyên **lỗi chính tả** `Orginal`),
        //   nhưng **bốn hàm CRUD thì chưa port** — grep cả bốn tên đều **0 hit**.
        //
        // 🔴🔴🔴 **TRẢ NỢ #691 — "hai bản `Mst_VINModelOrginal` Main vs WH có lệch không?" ⇒ CÓ, VÀ ĐÂY LÀ CƠ CHẾ**:
        //   `_Delete` **mở transaction `_dbWH`** (`BeginTransaction`) và **commit `_dbWH`** (`CommitSafety`), nhưng câu
        //   `delete t from Mst_VINModelOrginal t …` chỉ chạy qua **`_dbMain.ExecQuery`** — `_dbWH` **không hề được ghi**.
        //   ⇒ Xoá một mã VIN ⇒ **mất ở Main, CÒN NGUYÊN ở WH** ⇒ hai bản danh mục **lệch dần theo mỗi lần xoá**.
        //   🔴 `_Import` cũng vậy: mở transaction cả `_dbMain` lẫn `_dbWH`, commit cả hai, nhưng đếm
        //     `_dbWH.SaveData|ExecQuery` trong toàn hàm = **0** ⇒ **chỉ ghi Main**.
        //   ⇒ **Cả hai đường ghi đều bỏ quên WH**, trong khi transaction WH vẫn được mở/commit ⇒ **trông như có đồng bộ**.
        //     Cùng họ #710/#711 (transaction mở rồi bỏ) nhưng ở đây hậu quả là **dữ liệu danh mục lệch thật**.
        // 🔴🔴🔴 **THỨ TỰ GUARD SAI ⇒ MÃ LỖI "KHÔNG ĐƯỢC ĐỂ TRỐNG" LÀ GUARD CHẾT** (`_Import`):
        //     `if (strVINCode.Length != 4 && strVINCode.Length != 5) throw …**InvalidVINCode_Length**;`   ← chạy TRƯỚC
        //     … `if (StringUtils.IsEmpty(strVINCode))              throw …**VinCodeNotEmty**;`          ← không bao giờ tới
        //   Chuỗi rỗng có `Length = 0` ⇒ `0 != 4 && 0 != 5` ⇒ **true** ⇒ ném lỗi **độ dài** ngay.
        //   ⇒ `Mst_VINModelOrginal_Import_VinCodeNotEmty` **không bao giờ được ném**; người để trống mã VIN nhận thông
        //     báo *"độ dài không hợp lệ"*. Cùng họ #725 (mã lỗi không bao giờ ném) nhưng nguyên nhân là **THỨ TỰ GUARD**,
        //     không phải toán tử. ⚠️ Hai guard `ModelCode`/`OrginalCode` thì **không** dính vì không có kiểm độ dài.
        // 🔴🔴🔴 **KIỂM TRÙNG CHỈ THEO `VINCode` TRONG KHI KHOÁ NGHIỆP VỤ LÀ BỘ BA**:
        //     `GetTableContents(_dbMain, "Mst_VINModelOrginal", **"top 1 *"**, "", "VINCode", "=", strVINCode)`
        //   ⇒ Nhập dòng **cùng `VINCode` nhưng khác `ModelCode`/`OrginalCode`** sẽ **GHI ĐÈ** dòng cũ thay vì thêm mới
        //     ⇒ **mất ánh xạ cũ, im lặng**. Và `"top 1 *"` **không `ORDER BY`** ⇒ nếu đã lỡ có nhiều dòng cùng `VINCode`
        //     thì ghi đè **dòng bất kỳ** (#411/#415).
        // 🔴🔴 **`throw` GIỮA VÒNG LẶP ⇒ IMPORT DỞ DANG NHƯNG CÓ TRANSACTION CỨU**: mỗi dòng hỏng là `throw` ngay, trong
        //   khi `SaveData` đã chạy cho các dòng **trước đó**. ⚪ `bNeedTransaction_Main = true` ⇒ `RollbackSafety` ở
        //   `catch` **cứu được** — nhưng người dùng **không biết dòng nào hỏng** vì thông báo chỉ có mã VIN.
        // 🔴🔴 **BẤT ĐỐI XỨNG `Trim()`**: `itemrow["VINCode"].ToString().**Trim()**` nhưng `ModelCode` và `OrginalCode`
        //   **không** `.Trim()` ⇒ khoảng trắng thừa đi thẳng vào danh mục. Đúng họ #718 (khối `.Trim()` bị comment).
        // 🔴 **HẰNG ≠ GIÁ TRỊ (đã mở)**: `regex` không khai báo trong hàm — nó là **field của lớp**
        //   (`BizCarSv.Master.cs:9236-9237`): `static string pattern = "**[^a-zA-Z0-9]**"; public Regex regex = new Regex(pattern);`
        //   ⇒ `regex.IsMatch(strVINCode)` ném khi mã VIN chứa **bất kỳ ký tự nào ngoài chữ/số** (kể cả khoảng trắng,
        //     gạch nối). Kết hợp với `.Trim()` ở trên thì khoảng trắng **hai đầu** được cắt, còn khoảng trắng **giữa**
        //     vẫn bị chặn — nhất quán.
        // 🔴 **`Mst_VINModelOrginal_Get`: BỐN `BuildClause` ĐỀU ĐÒI TOÁN TỬ** (#410) và **không phân trang, không
        //   `ORDER BY`** ⇒ gửi trần cả bốn ⇒ `where (1=1)` ⇒ **trả toàn bộ danh mục VIN**. Port ép phân trang.
        //   ⚠️ Chú ý tên tham số nguồn **sai chính tả không đồng đều**: `strOrginalCodeCondition**Lis**t` và
        //     `strFlagActiveCondition**Lis**t` (thiếu chữ `t`) so với hai cái đầu `…Condition**List**`. Giữ nguyên văn.
        // ⚪ **ÂM TÍNH — cả bốn `BuildClause` truyền `ref alParamsCoupleSql`** ⇒ SqlParameter thật, **không bake**.
        app.MapGet("/api/mstvinmodelorginals/search", async (AppDbContext db, ITenantContext t,
            string? vinCode, string? modelCode, string? orginalCode, string? flagActive,
            int? recordStart, int? recordCount) =>
        {
            var qy = db.MstVinModelOrginals.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vinCode)) qy = qy.Where(x => x.VINCode == vinCode!.Trim());
            if (!string.IsNullOrWhiteSpace(modelCode)) qy = qy.Where(x => x.ModelCode == modelCode!.Trim());
            if (!string.IsNullOrWhiteSpace(orginalCode)) qy = qy.Where(x => x.OrginalCode == orginalCode!.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive!.Trim());

            var total = await qy.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 5000 ? recordCount!.Value : 1000;
            var items = await qy.OrderBy(x => x.VINCode).ThenBy(x => x.Id).Skip(skip).Take(take).AsNoTracking().ToListAsync();
            // Đo đúng rủi ro khoá: cùng VINCode nhưng khác ModelCode/OrginalCode.
            var dupVin = items.GroupBy(x => x.VINCode).Where(g => g.Count() > 1).Select(g => g.Key).ToList();

            return Results.Ok(new
            {
                count = items.Count, total, skip, take, items, duplicateVinCodes = dupVin,
                // ===== #726 =====
                fourClausesAllNeedOperatorNoPagingNoOrderBy = "Mst_VINModelOrginal_Get: BON BuildClause DEU DOI TOAN TU (#410) va KHONG phan trang, KHONG ORDER BY => gui tran ca bon => where (1=1) => TRA TOAN BO danh muc VIN. Port ep phan trang + sap theo VINCode",
                parameterNamesMisspeltUnevenly = "Ten tham so nguon SAI CHINH TA KHONG DONG DEU: strOrginalCodeConditionLis(t) va strFlagActiveConditionLis(t) THIEU CHU t so voi hai cai dau …ConditionList. Giu nguyen van",
                negativeProperlyParameterised = "AM TINH: ca bon BuildClause truyen ref alParamsCoupleSql => SqlParameter that, KHONG bake",
            });
        }).RequireAuthorization();


        // #726 `Mst_VINModelOrginal_Import` (:9509). Guard rỗng CHẾT vì kiểm độ dài chạy trước.
        app.MapPost("/api/mstvinmodelorginals/import", async (List<MstVinModelOrginalDto> rows,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // Nguồn (BizCarSv.Master.cs:9655-9673): DataSet null/không bảng ⇒ `..._Import_NotFound`; bảng Mst_VINModelOrginal 0 dòng ⇒ `..._Import_TableDetailBeBlank`.
            // JSON: body null ↔ NotFound, mảng rỗng ↔ TableDetailBeBlank (diễn giải Mini).
            if (rows is null)
                return Results.BadRequest(new { error = "ErrCarSv.Mst_VINModelOrginal_Import_NotFound", message = "Không có dữ liệu import." });
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "ErrCarSv.Mst_VINModelOrginal_Import_TableDetailBeBlank", message = "Bảng import không có dòng nào." });
            var badPattern = new System.Text.RegularExpressions.Regex("[^a-zA-Z0-9]");   // nguồn: static pattern
            var stamp = DateTime.Now;
            var by = (partnerUserCode ?? "system").Trim();
            var overwritten = new List<string>();
            var added = 0;

            for (var i = 0; i < rows.Count; i++)
            {
                var vin = (rows[i].VINCode ?? "").Trim();      // nguồn CÓ .Trim() ở cột này…
                var model = rows[i].ModelCode ?? "";           // …nhưng KHÔNG có ở hai cột này
                var orginal = rows[i].OrginalCode ?? "";

                // 🔴 GIỮ 1:1 THỨ TỰ GUARD CỦA NGUỒN: kiểm ĐỘ DÀI trước ⇒ chuỗi rỗng ném lỗi ĐỘ DÀI, không phải "rỗng".
                if (vin.Length != 4 && vin.Length != 5)
                    return Results.BadRequest(new
                    {
                        error = "ErrCarSv.Mst_VINModelOrginal_Import_InvalidVINCode_Length",
                        rowIndex = i, strVINCode = vin, expectedLength = "4,5",
                        emptyVinGuardIsUnreachableBecauseLengthCheckRunsFirst = vin.Length == 0,
                    });
                if (badPattern.IsMatch(vin))
                    return Results.BadRequest(new { error = "ErrCarSv.Mst_VINModelOrginal_Import_InvalidVINCode", rowIndex = i, strVINCode = vin });
                if (model.Length == 0)
                    return Results.BadRequest(new { error = "ErrCarSv.Mst_VINModelOrginal_Import_ModelCodeNotEmty", rowIndex = i });
                if (orginal.Length == 0)
                    return Results.BadRequest(new { error = "ErrCarSv.Mst_VINModelOrginal_Import_OrginalNotEmty", rowIndex = i });

                // 🔴 Nguồn tra trùng CHỈ theo VINCode (không theo bộ ba) và `top 1 *` không ORDER BY.
                var hit = await db.MstVinModelOrginals.Where(x => x.OrgId == t.OrgId && x.VINCode == vin)
                    .OrderBy(x => x.Id).FirstOrDefaultAsync();
                if (hit is null)
                {
                    db.MstVinModelOrginals.Add(new MstVinModelOrginal
                    {
                        OrgId = t.OrgId, VINCode = vin, ModelCode = model, OrginalCode = orginal,
                        FlagActive = "1", CreatedDate = stamp, CreatedBy = by, LogLUDateTime = stamp, LogLUBy = by,
                    });
                    added++;
                }
                else
                {
                    // Ghi đè: nếu ModelCode/OrginalCode khác thì ĐÂY LÀ MẤT ÁNH XẠ CŨ.
                    if (hit.ModelCode != model || hit.OrginalCode != orginal) overwritten.Add(vin);
                    hit.ModelCode = model; hit.OrginalCode = orginal;
                    hit.FlagActive = "1";   // nguồn :9777 nhánh Update ghi FlagActive = Active (kích hoạt lại dòng đã tắt)
                    hit.LogLUDateTime = stamp; hit.LogLUBy = by;
                }
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                rowCount = rows.Count, added, updated = rows.Count - added, overwrittenMappings = overwritten,
                emptyVinGuardIsUnreachableBecauseLengthCheckRunsFirst = "THU TU GUARD SAI => MA LOI khong-duoc-de-trong LA GUARD CHET: if (strVINCode.Length != 4 && strVINCode.Length != 5) throw …InvalidVINCode_Length chay TRUOC; if (StringUtils.IsEmpty(strVINCode)) throw …VinCodeNotEmty KHONG BAO GIO TOI vi chuoi rong co Length = 0 => 0 != 4 && 0 != 5 => true. Ma loi Mst_VINModelOrginal_Import_VinCodeNotEmty KHONG BAO GIO duoc nem. Cung ho #725 nhung nguyen nhan la THU TU GUARD, khong phai toan tu. Hai guard ModelCode/OrginalCode KHONG dinh vi khong co kiem do dai",
                duplicateCheckOnlyByVinCode = "KIEM TRUNG CHI THEO VINCode TRONG KHI KHOA NGHIEP VU LA BO BA: GetTableContents(_dbMain, Mst_VINModelOrginal, top 1 *, '', VINCode, =, strVINCode) => nhap dong cung VINCode nhung khac ModelCode/OrginalCode se GHI DE dong cu thay vi them moi => MAT ANH XA CU, IM LANG. Va top 1 * KHONG ORDER BY => neu da lo co nhieu dong cung VINCode thi ghi de DONG BAT KY (#411/#415). Da do bang overwrittenMappings",
                importWritesMainOnlyThoughWhIsCommitted = "TRA NO #691: _Import mo transaction ca _dbMain lan _dbWH va COMMIT ca hai, nhung dem _dbWH.SaveData|ExecQuery trong toan ham = 0 => CHI GHI MAIN. Transaction WH duoc mo/commit lam no TRONG NHU CO DONG BO",
                throwInsideLoopButTransactionSaves = "throw GIUA VONG LAP => IMPORT DO DANG nhung bNeedTransaction_Main = true nen RollbackSafety o catch CUU DUOC; doi lai nguoi dung KHONG BIET DONG NAO HONG vi thong bao chi co ma VIN (port tra them rowIndex)",
                trimAsymmetry = "BAT DOI XUNG Trim(): itemrow[VINCode].ToString().Trim() nhung ModelCode va OrginalCode KHONG .Trim() => khoang trang thua di thang vao danh muc. Dung ho #718",
                regexIsAClassFieldNotLocal = "HANG KHAC GIA TRI: regex khong khai bao trong ham — no la FIELD CUA LOP (BizCarSv.Master.cs:9236-9237): static string pattern = [^a-zA-Z0-9]; public Regex regex = new Regex(pattern); => regex.IsMatch(strVINCode) nem khi ma VIN chua BAT KY ky tu nao ngoai chu/so",
            });
        }).RequireAuthorization();


        // #726 `Mst_VINModelOrginal_Delete` (:9384). Xoá Main, KHÔNG xoá WH — nhưng vẫn commit WH.
        // ===== 🔴🔴 #753 `Mst_VINModelOrginal_Update` (`BizCarSv.Master.cs:9738-9866` md5 `5289191d`) — VÒNG VÁ =====
        // #739 đã port `_Get`/`_Import`/`_Delete` ⇒ vòng này đọc nốt `_Update` và bổ sung `PUT`, KHÔNG tính màn mới.
        //
        // 🔴🔴 **HÀM DUY NHẤT TRONG HỌ MỞ TRANSACTION TRÊN CSDL KHO MÀ KHÔNG GHI GÌ VÀO ĐÓ**
        //   `_Update` khai `bNeedTransaction_WH = true`, chạy `_dbWH.LogUserId = …` + `_dbWH.BeginTransaction()`,
        //   rồi `CommitSafety(_dbWH)` ở `Return Good` và `RollbackSafety(_dbWH)` ở cả `catch` lẫn `finally` —
        //   nhưng **không có một lệnh ghi/đọc nào trên `_dbWH`** (`grep -cE "_dbWH\.(SaveData|ExecQuery|ExecNonQuery)"` = **0**).
        //   ⇒ Mỗi lần sửa một dòng VIN-model, hệ **mở và đóng thừa một transaction trên CSDL kho**: tốn kết nối,
        //     giữ khoá vô ích, và làm log transaction của kho phình ra vì những giao dịch rỗng.
        //   ⚪⚪ **PHÂN BIỆT LỖI vs CHỦ Ý bằng đối xứng (lập luận #749/#751) — VÀ LẦN NÀY RA HAI KẾT LUẬN KHÁC NHAU**:
        //     (a) **Không ghi WH là CHỦ Ý**: đếm cả bốn hàm ghi của họ — `_Create` (:9239) · `_Import` (:9509) ·
        //         `_Delete` (:9384) · `_Update` — **cả bốn đều có `_dbWH` ghi = 0** ⇒ bảng `Mst_VINModelOrginal`
        //         **chỉ sống ở DB Main**. Không phải bỏ sót đồng bộ.
        //     (b) **Mở transaction WH thì là LỖI của riêng `_Update`**: `_Create` **không hề** mở transaction WH
        //         (`grep -cE "_dbWH.BeginTransaction|CommitSafety\(_dbWH\)"` trên `_Create` = **0**).
        //         ⇒ Cùng một họ, cùng một bảng, ba hàm kia sạch, mình `_Update` lạc khuôn ⇒ **chép từ một hàm có ghi WH**.
        //   📌 Bài học rút ra: cùng một dấu hiệu ("đụng `_dbWH` mà không ghi") tách thành **hai kết luận trái nhau**
        //     tuỳ theo so với **hàm nào**. So với cả họ ⇒ chủ ý; so với hàm anh em gần nhất ⇒ lỗi. Phải làm **cả hai phép so**.
        //
        // 🔴 **CHỈ GHI HAI CỘT, KHÔNG GHI DẤU VẾT SỬA**: `alColumnEffective` đúng hai mục — `ModelCode`, `OrginalCode`.
        //   Bảng **có** `LogLUDateTime`/`LogLUBy` (MiniHTC đã mô hình hoá từ #739) nhưng `_Update` **không đụng tới** ⇒
        //   sửa ánh xạ VIN→model xong thì **không biết ai sửa, sửa lúc nào**. Với bảng quyết định model của một VIN,
        //   đây là mất khả năng truy vết chứ không chỉ thiếu cột.
        // 🔴 **HAI THAM SỐ BỊ ÉP HOA**: `strModelCode = Utils.CUtils.StandardizeParam(strModelCode);` và tương tự cho
        //   `strOrginalCode`. Mở hàm (`TERP.Utils/Utils.cs:222`): `return Convert.ToString(objParam).Trim().**ToUpper()**;`
        //   ⇒ **ép chữ HOA**, không chỉ cắt khoảng trắng như cái tên "Standardize" gợi ý. `VINCode` thì **không** đi qua
        //   hàm này ⇒ ba tham số của cùng một hàm được chuẩn hoá theo **hai luật khác nhau** (họ #724).
        // ⚪ Guard: đúng một — `Mst_VINModelOrginal_Update_TableNotFound` khi VIN không tồn tại (`Rows[0]` dùng **sau** guard
        //   nên an toàn, khác #743/#745). Không có guard trùng, nhưng đây là sửa theo khoá nên không cần.
        // 📌 Mini: `PUT /api/mstvinmodelorginals/{vinCode}` giữ 1:1 (ép HOA đúng hai cột, không ghi LogLU) + cờ.
        app.MapPut("/api/mstvinmodelorginals/{vinCode}", async (string vinCode, MstVinModelOrginalDto dto, AppDbContext db, ITenantContext t) =>
        {
            var vin = vinCode.Trim();
            var row = await db.MstVinModelOrginals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VINCode == vin);
            // Nguồn: guard duy nhất — VIN không tồn tại thì ném `Mst_VINModelOrginal_Update_TableNotFound`.
            if (row is null) return Results.NotFound(new { vinCode = vin, sourceError = "Mst_VINModelOrginal_Update_TableNotFound" });
            // Nguồn ép HOA ĐÚNG hai cột này qua StandardizeParam = Trim().ToUpper(); VINCode thì không.
            row.ModelCode = (dto.ModelCode ?? "").Trim().ToUpperInvariant();
            row.OrginalCode = (dto.OrginalCode ?? "").Trim().ToUpperInvariant();
            // 📌 KHÔNG chạm LogLUDateTime/LogLUBy — giữ 1:1 với nguồn (xem cờ bên dưới), dù bảng CÓ hai cột đó.
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.VINCode, row.ModelCode, row.OrginalCode,
                sourceUpdatesOnlyTwoColumns = "nguon alColumnEffective chi co ModelCode + OrginalCode => KHONG ghi LogLUDateTime/LogLUBy du bang co hai cot nay => mat truy vet ai sua VIN->model",
                sourceUppercasesTwoParamsOnly = "StandardizeParam = Trim().ToUpper() ap cho ModelCode va OrginalCode; VINCode KHONG di qua => hai luat chuan hoa trong cung mot ham",
                sourceOpensEmptyWarehouseTransaction = "chi rieng _Update mo _dbWH.BeginTransaction + CommitSafety(_dbWH) ma khong ghi gi vao WH; _Create/_Import/_Delete deu khong mo => lac khuon",
                tableLivesOnMainOnly = "ca BON ham ghi cua ho deu co _dbWH ghi = 0 => bang Mst_VINModelOrginal chi song o DB Main, CO CHU Y",
            });
        }).RequireAuthorization();

        app.MapDelete("/api/mstvinmodelorginals/{vinCode}", async (string vinCode, AppDbContext db, ITenantContext t) =>
        {
            var vin = (vinCode ?? "").Trim();
            var rows = await db.MstVinModelOrginals.Where(x => x.OrgId == t.OrgId && x.VINCode == vin).ToListAsync();
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "ErrCarSv.Mst_VINModelOrginal_Delete_NotFound", vinCode = vin });
            db.MstVinModelOrginals.RemoveRange(rows);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                vinCode = vin, deleted = rows.Count,
                deletesMainButCommitsWhWithoutWriting = "TRA NO #691 — CO LECH, VA DAY LA CO CHE: _Delete MO transaction _dbWH (BeginTransaction) va COMMIT _dbWH (CommitSafety), nhung cau delete t from Mst_VINModelOrginal t … chi chay qua _dbMain.ExecQuery — _dbWH KHONG HE DUOC GHI => xoa mot ma VIN => MAT O MAIN, CON NGUYEN O WH => hai ban danh muc LECH DAN theo moi lan xoa. Cung ho #710/#711 (transaction mo roi bo) nhung o day hau qua la DU LIEU DANH MUC LECH THAT",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴🔴 #725 SỬA BÁO CÁO KPI `Report_KPIUpdate` + guard `myCheckReport_KPI` =====
        // `BizCarSv.zzzzCode.cs:1387-1633` (md5 `426b7b63`). WS LIVE `WSCarSv.asmx.cs:27823`.
        // → `PUT /api/report/kpi/{dealerCode}/{dateReport}`. Đối chiếu cặp với `Report_KPICreate` (`:956`) — luật #404.
        //
        // 🔴🔴🔴🔴 **GUARD RỖNG DÙNG `&&` THAY VÌ `||` ⇒ KHÔNG BAO GIỜ NÉM ĐÚNG LỖI NGHIỆP VỤ**:
        //     `if (dtDB_Report_KPI_Input == null **&&** dtDB_Report_KPI_Input.Rows.Count == 0)`
        //     `    throw … Ser_RptKPI_Create_TableBlank;`
        //   Hai đường, **cả hai đều hỏng**:
        //   · `dt == null` ⇒ vế 1 **true** ⇒ C# đánh giá tiếp vế 2 ⇒ `null.Rows` ⇒ **NullReferenceException** **ngay tại
        //     chính dòng guard**.
        //   · `dt != null` ⇒ vế 1 **false** ⇒ short-circuit ⇒ guard **không chạy** ⇒ bảng **rỗng lọt qua** ⇒ dòng ngay
        //     sau `DataRow drDB_… = dtDB_Report_KPI_Input.Rows[0];` ⇒ **IndexOutOfRangeException**.
        //   ⇒ Mã lỗi `Ser_RptKPI_Create_TableBlank` **không bao giờ được ném**; người dùng luôn nhận **ngoại lệ hệ thống**.
        //   📌 **NẶNG HƠN #708**: ở #708 (`ro.ROID is not null **or** ro.ROID <> ''`) dùng sai toán tử nhưng **tình cờ
        //     vẫn đúng** nhờ UNKNOWN; ở đây **không có đường nào đúng**.
        //   📌 **KHUÔN LẶP TOÀN TẦNG, KHÔNG PHẢI LẺ**: đếm `== null && <dt>.Rows.Count == 0` toàn `TERP.BizCarSv` được
        //     **15** chỗ trên **6** file: `AssignmentOfWork` 4 · `Service01` 3 · `zzzzCode` 3 · `PartOrder` 2 ·
        //     `ZTemp` 2 · `Inventory.StockOut` 1.
        // 🔴🔴🔴 **#404 — CẶP CREATE/UPDATE LỆCH Ở BƯỚC CHUẨN HOÁ NGÀY**:
        //   · `Report_KPICreate` (`:956`) **CÓ** `strDateReport = TUtils.CUtils.StandardizeDate(strDateReport);` ngay
        //     đầu `#region // Check`.
        //   · `Report_KPIUpdate` (đây) **KHÔNG có** dòng đó (đếm `StandardizeDate` trong toàn hàm = **0**).
        //   ⇒ Cả hai đều tra `Report_KPI` theo cặp `(DealerCode, **DateReport**)`. Client gửi `01/09/2026` khi tạo thì
        //     được chuẩn hoá, nhưng khi **sửa** thì so **nguyên văn** ⇒ **không tìm thấy chính bản ghi vừa tạo**
        //     ⇒ ném `CommonAppData_Report_KPINotFound`, người dùng tưởng báo cáo **biến mất**.
        // 🔴🔴🔴 **`myCheckReport_KPI` — "DANH SÁCH TRẠNG THÁI" THỰC RA LÀ SO CHUỖI CON**:
        //     `if (strStatusListToCheck.Length > 0 && !strStatusList**ToCheck.Contains**(Convert.ToString(dt.Rows[0]["Status"])))`
        //   `Contains` ở đây là **`string.Contains`**, không phải kiểm phần tử danh sách:
        //   · Trạng thái **rỗng** ⇒ `"P".Contains("")` = **true** ⇒ **guard bị bỏ qua hoàn toàn**.
        //   · Danh sách `"PA"` ⇒ trạng thái `"A"` **cũng khớp** dù không phải một phần tử.
        //   ⇒ Cùng họ "danh sách gõ cứng" (#698/#705/#707) nhưng ở dạng **giả danh sách**.
        // 🔴🔴 **`myCheckReport_KPI` DÙNG `Rows[0]` KHÔNG GUARD Ở NHÁNH CUỐI**: khi `strFlagExistToCheck` **rỗng**
        //   (không kiểm tồn tại) mà bảng rỗng ⇒ `dt.Rows[0]["Status"]` ⇒ **IndexOutOfRange**.
        //   ⚪ Ở `Report_KPIUpdate` **an toàn** vì truyền `Flag.Active` ⇒ đã ném trước nếu rỗng. Nhưng guard **tự nó**
        //     không tự vệ ⇒ lời gọi khác với cờ rỗng sẽ vỡ. Ghi cờ.
        // 🔴 **`"top 1 *"` KHÔNG `ORDER BY`** trong `myCheckReport_KPI` — lặp lại khuôn #711/#714/#715.
        // 🔴 **MỌI CHỈ TIÊU KPI BỊ ÉP VỀ SỐ NGUYÊN**: `Utils.CUtils.StandardizeInt(drDB_…["<cột>"], i)` với `i = 0`
        //   (`TERP.Utils/Utils.cs:306` trả `int`) ⇒ **mất phần thập phân** của các chỉ tiêu vốn có số lẻ
        //   (giờ công, tỷ lệ, năng suất). Mini để `decimal?` ⇒ port **giữ decimal** nhưng trả cờ đo phần bị cắt.
        // 🔴 **HẰNG ≠ GIÁ TRỊ (đã mở)**: `TERP.Constants.Flag.Active` = **`"1"`** (`Const.Main.cs:28`);
        //   trạng thái cho phép sửa là **`"P"`** — **gõ thẳng**, không qua hằng có tên.
        // ⚪ **ÂM TÍNH — bản `myCheckReport_KPI` bị comment ở `:825` KHÔNG phải bản đang chạy**: grep toàn file thấy bản
        //   **LIVE** ở `:890` (`private void myCheckReport_KPI( // dbAction`), khác bản chết ở chỗ nhận `dbAction` thay vì
        //   gõ cứng `_dbMain`. Đúng luật #719 — **khối comment không chứng minh tính năng đã chết**.
        app.MapPut("/api/report/kpi/{dealerCode}/{dateReport}", async (string dealerCode, string dateReport,
            ReportKpiUpdateDto dto, AppDbContext db, ITenantContext t) =>
        {
            const string FlagActive = "1";        // TERP.Constants.Flag.Active
            const string StatusAllowed = "P";     // gõ thẳng trong nguồn
            var dlr = (dealerCode ?? "").Trim();

            // 🔴 Nguồn KHÔNG chuẩn hoá ngày ở nhánh Update (Create thì CÓ). Giữ 1:1 và đo hệ quả.
            var rawDate = (dateReport ?? "").Trim();
            DateTime? parsed = DateTime.TryParse(rawDate, out var d0) ? d0.Date : null;
            var normalisedWouldDiffer = parsed is not null && parsed!.Value.ToString("yyyy-MM-dd") != rawDate;

            // myCheckReport_KPI: GetTableContents("Report_KPI", "top 1 *", ORDER BY rỗng, DealerCode=, DateReport=)
            var row = await db.ReportKpis.Where(x => x.OrgId == t.OrgId && x.DealerCode == dlr
                    && x.DateReport == parsed)
                .OrderBy(x => x.Id).FirstOrDefaultAsync();

            if (row is null)
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.CommonAppData_Report_KPINotFound", dealerCode = dlr, dateReport = rawDate,
                    normalisedWouldDiffer,
                    createUpdateDiffer = "#404: Report_KPICreate CO StandardizeDate(strDateReport) truoc guard, Report_KPIUpdate KHONG CO (dem StandardizeDate trong toan ham = 0) => client gui 01/09/2026 khi TAO thi duoc chuan hoa, khi SUA thi so NGUYEN VAN => KHONG TIM THAY chinh ban ghi vua tao",
                });

            // strStatusListToCheck.Contains(status) — so CHUOI CON, không phải phần tử danh sách.
            var st = row.Status ?? "";
            var guardSkippedByEmptyStatus = st.Length == 0;      // "P".Contains("") == true ⇒ guard bỏ qua
            if (!guardSkippedByEmptyStatus && !StatusAllowed.Contains(st))
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.CommonAppData_InvalidStatus_Report_KPI",
                    statusCurrent = st, statusListToCheck = StatusAllowed,
                });

            // Nguồn ép MỌI chỉ tiêu về int qua StandardizeInt(value, 0). Mini giữ decimal — đo phần bị cắt.
            var truncatedByStandardizeInt = new List<string>();
            decimal? Keep(decimal? v, string name)
            {
                if (v is not null && v.Value != decimal.Truncate(v.Value)) truncatedByStandardizeInt.Add(name);
                return v;
            }
            row.AdvisoryNumber = Keep(dto.AdvisoryNumber, "AdvisoryNumber");
            row.EnginerNumber = Keep(dto.EnginerNumber, "EnginerNumber");
            row.EnginerBP = Keep(dto.EnginerBP, "EnginerBP");
            row.StaffOrther = Keep(dto.StaffOrther, "StaffOrther");            // sai chính tả của nguồn, giữ nguyên
            row.CavityRONumber = Keep(dto.CavityRONumber, "CavityRONumber");
            row.CavityBPNumber = Keep(dto.CavityBPNumber, "CavityBPNumber");
            row.CavityParkingNumber = Keep(dto.CavityParkingNumber, "CavityParkingNumber");
            row.WorkDayQty = Keep(dto.WorkDayQty, "WorkDayQty");
            row.WorkHourQty = Keep(dto.WorkHourQty, "WorkHourQty");
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = dto.PartnerUserCode;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.Id, row.DealerCode, row.DateReport, row.Status, row.LogLUDateTime,
                updated = true, truncatedByStandardizeInt, guardSkippedByEmptyStatus, normalisedWouldDiffer,
                sourceHasNoOrderBy = true,
                // ===== #725 =====
                nullGuardUsesAndSoItCanNeverFireCorrectly = "GUARD RONG DUNG && THAY VI || => KHONG BAO GIO NEM DUNG LOI NGHIEP VU: if (dtDB_Report_KPI_Input == null && dtDB_Report_KPI_Input.Rows.Count == 0) throw Ser_RptKPI_Create_TableBlank. HAI DUONG DEU HONG: dt == null => ve 1 true => C# danh gia tiep ve 2 => null.Rows => NullReferenceException NGAY TAI CHINH DONG GUARD; dt != null => ve 1 false => short-circuit => guard KHONG CHAY => bang RONG LOT QUA => dong ngay sau DataRow drDB_… = dt.Rows[0] => IndexOutOfRangeException. Ma loi Ser_RptKPI_Create_TableBlank KHONG BAO GIO duoc nem. NANG HON #708: o do dung sai toan tu nhung TINH CO VAN DUNG nho UNKNOWN; o day KHONG CO DUONG NAO DUNG",
                sameBrokenGuardCountedAcrossTheLayer = "KHUON LAP TOAN TANG, KHONG PHAI LE: dem == null && <dt>.Rows.Count == 0 toan TERP.BizCarSv duoc 15 cho tren 6 file: AssignmentOfWork 4, Service01 3, zzzzCode 3, PartOrder 2, ZTemp 2, Inventory.StockOut 1",
                statusListIsReallySubstringMatch = "myCheckReport_KPI — DANH SACH TRANG THAI THUC RA LA SO CHUOI CON: if (strStatusListToCheck.Length > 0 && !strStatusListToCheck.Contains(Convert.ToString(dt.Rows[0][Status]))). Contains o day la string.Contains, khong phai kiem phan tu: trang thai RONG => P.Contains() = true => GUARD BI BO QUA HOAN TOAN; danh sach PA => trang thai A CUNG KHOP du khong phai mot phan tu. Cung ho danh-sach-go-cung (#698/#705/#707) nhung o dang GIA DANH SACH",
                helperRowsZeroUnguardedOnLastBranch = "myCheckReport_KPI DUNG Rows[0] KHONG GUARD O NHANH CUOI: khi strFlagExistToCheck RONG (khong kiem ton tai) ma bang rong => dt.Rows[0][Status] => IndexOutOfRange. O Report_KPIUpdate AN TOAN vi truyen Flag.Active => da nem truoc neu rong; nhung guard TU NO khong tu ve => loi goi khac voi co rong se vo",
                everyKpiFigureCoercedToInt = "MOI CHI TIEU KPI BI EP VE SO NGUYEN: Utils.CUtils.StandardizeInt(drDB_…[<cot>], i) voi i = 0 (TERP.Utils/Utils.cs:306 tra int) => MAT PHAN THAP PHAN cua cac chi tieu von co so le (gio cong, ty le, nang suat). Mini de decimal? => port GIU decimal nhung tra co truncatedByStandardizeInt de do phan bi cat",
                constantsOpened = "HANG KHAC GIA TRI (da mo): TERP.Constants.Flag.Active = 1 (Const.Main.cs:28); trang thai cho phep sua la P — GO THANG, khong qua hang co ten",
                negativeCommentedHelperIsNotTheLiveOne = "AM TINH: ban myCheckReport_KPI bi comment o :825 KHONG phai ban dang chay; grep toan file thay ban LIVE o :890 (private void myCheckReport_KPI( // dbAction), khac ban chet o cho nhan dbAction thay vi go cung _dbMain. Dung luat #719 — khoi comment khong chung minh tinh nang da chet",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #724 BÁO CÁO TỔNG HỢP DỊCH VỤ `Rpt_BCTH_CarSvGet_New20230406` =====
        // `BizCarSv.HTC.BaoCaoTongHop.cs:453-887` (md5 `9a2ac965` — **hàm CUỐI file**). WS LIVE
        // `WSCarSv.asmx.cs:28051` **tên `Rpt_BCTH_CarSvGet`** nhưng gọi `_biz.Rpt_BCTH_CarSvGet_**New20230406**`
        // ⇒ **bản CÓ hậu tố ngày là bản SỐNG**, bản không hậu tố (`:24-452`, md5 `3d8416c2`) là **bản CHẾT**.
        // → `GET /api/report/bcth-carsv`.
        //
        // **DIFF TRỌN HÀM chết ↔ LIVE** (luật #414) — kết quả **cực gọn**, và đúng dự đoán của luật:
        //   khác biệt thật nằm **ở DANH SÁCH CỘT**, không ở `WHERE`. Toàn bộ thay đổi giữa hai bản là:
        //     `car.TradeMarkCode` → `**--**car.TradeMarkCode` (comment) ở **hai** câu `SELECT`, và bỏ dấu phẩy đầu dòng kế.
        //   ⇒ Bản 2023 **thôi trả cột hãng xe** ra bảng tạm; mọi thứ khác giữ nguyên.
        //
        // 🔴🔴🔴 **HAI NHÁNH GẦN NHƯ Y HỆT — MỘT BÊN `left join` SỐNG, MỘT BÊN CHẾT** (luật #414 câu 3):
        //   · `#tbl_Ser_Ro` (lượt xe DV): `where` **không** đụng tới `car` ⇒ `left join ser_car` **CÒN SỐNG**
        //     ⇒ lệnh của xe **không có** trong `Ser_Car` **vẫn được đếm**.
        //   · `#tbl_Ser_Ro_Hyundai`: `where … and (car.TradeMarkCode = …)` — điều kiện đặt **trên bảng LEFT** và
        //     **KHÔNG** bọc guard rỗng ⇒ `left join` **hoá `inner join`** ⇒ xe không có trong `Ser_Car` **bị loại hẳn**.
        //   ⇒ Hai bảng tạm cạnh nhau, cùng khuôn, **mẫu số khác nhau**. Tỷ lệ "lượt xe Hyundai / lượt xe DV" vì thế
        //     **không cùng một tập gốc** — không ai đánh dấu điều đó.
        // 🔴🔴🔴 **SO HÃNG XE BẰNG BA BIẾN THỂ HOA/THƯỜNG GÕ TAY**:
        //     `and ( car.TradeMarkCode = 'HYUNDAI' or car.TradeMarkCode = 'Hyundai' or car.TradeMarkCode = 'hyundai')`
        //   ⇒ Tác giả **tự biết** so sánh có thể phân biệt hoa/thường nên liệt kê tay **ba** dạng — nhưng **thiếu** mọi
        //     dạng còn lại (`HyunDai`, `hYUNDAI`, có khoảng trắng thừa…) ⇒ xe Hyundai lưu kiểu khác **không được đếm**,
        //     im lặng. Cách đúng là `upper(ltrim(rtrim(...))) = 'HYUNDAI'` hoặc ép collation.
        //   📌 **MẪU THỨ BA của cùng một bệnh**, sau nợ #681 (collation) và #719 (`SYSADMIN` vs `sysadmin`) —
        //     và là **lần đầu** thấy nó trên **dữ liệu nghiệp vụ**, không phải mã người dùng.
        // 🔴🔴 **MẤT TRỌN NGÀY CUỐI** (#415): `sr.ActualDeliveryDate <= @strTDate_To` trên cột **DATETIME**
        //   ⇒ lệnh giao xe **trong ngày cuối kỳ** bị loại khỏi **cả hai** bảng tạm. Đã đếm phần bị loại.
        // 🔴 **`Status = 'FNS'` GÕ CỨNG** ở cả hai nhánh ⇒ chỉ đếm lệnh **đã giao xe**; mã trạng thái mới **bị loại**
        //   (kiểu `in`/`=` — đối lập với `not in` của #705 vốn **kết nạp** mã mới).
        // 🔴 **`sr.*` vào bảng tạm** ⇒ hợp đồng cột phụ thuộc schema `Ser_Ro` (họ #677/#700/#702/#708).
        // ⚪ **ÂM TÍNH — join xe theo CẶP KHOÁ**: `on car.CarID = sr.CarID **and sr.DealerCode = car.DealerCode**`
        //   ⇒ cùng một `CarID` ở hai đại lý là **hai xe**; đúng khuôn đã thấy ở #703 (`Sys_User` theo cặp).
        // ⚪ **ÂM TÍNH — tham số hoá THẬT**: `@strTDate_From`/`@strTDate_To` nạp qua `alParamsCoupleSql`, **không** bake
        //   (đối lập #712/#713).
        // ⚠️ **BƯỚC 3B — lại gặp `d41d8cd9`**: lần đầu trích ra md5 của **chuỗi rỗng** vì hàm này là **hàm CUỐI FILE**
        //   nên `awk` không tìm được ranh giới sau ⇒ `E` rỗng ⇒ `E-1 = -1`. Đã sửa: **không có ranh giới thì lấy cuối
        //   file** (`E = wc -l + 1`). Đúng luật vừa rút ở #721 — thấy `d41d8cd9` là **dừng, sửa lệnh trích**.
        app.MapGet("/api/report/bcth-carsv", async (AppDbContext db, ITenantContext t,
            DateTime? tDateFrom, DateTime? tDateTo) =>
        {
            // Nguồn gõ cứng ba biến thể — CHÉP NGUYÊN VĂN, không tự thêm dạng khác.
            string[] hyundaiVariants = { "HYUNDAI", "Hyundai", "hyundai" };

            var qr = db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.Status == "Finished");
            if (tDateFrom is not null) qr = qr.Where(x => x.ActualDeliveryDate >= tDateFrom!.Value);
            // GIỮ 1:1 mốc `<=` của nguồn (mất ngày cuối) — đo phần bị loại bên dưới.
            if (tDateTo is not null) qr = qr.Where(x => x.ActualDeliveryDate <= tDateTo!.Value);
            var ros = await qr.Select(x => new { x.Id, x.RONo, x.DealerCode, x.CarID }).ToListAsync();

            var carIds = ros.Where(r => r.CarID != null).Select(r => r.CarID!).Distinct().ToList();
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId && c.CarID != null && carIds.Contains(c.CarID))
                .Select(c => new { c.CarID, c.DealerCode, c.TradeMark }).ToListAsync();
            // Nguồn nối theo CẶP (CarID, DealerCode).
            string? BrandOf(string? carId, string? dlr) =>
                cars.FirstOrDefault(c => c.CarID == carId && c.DealerCode == dlr)?.TradeMark;

            // Nhánh 1 — left join CÒN SỐNG: đếm MỌI lệnh, kể cả lệnh không tìm thấy xe.
            var luotXeDV = ros.GroupBy(r => r.DealerCode)
                .Select(g => new { DealerCode = g.Key, CarSv_LuotXeDV = g.Count() }).ToList();

            // Nhánh 2 — left join CHẾT: điều kiện trên bảng LEFT ⇒ lệnh không tìm thấy xe bị LOẠI.
            var hyundaiRos = ros.Where(r => hyundaiVariants.Contains(BrandOf(r.CarID, r.DealerCode) ?? "")).ToList();
            var luotXeHyundai = hyundaiRos.GroupBy(r => r.DealerCode)
                .Select(g => new { DealerCode = g.Key, CarSv_LuotXeHyundai = g.Count() }).ToList();

            // Đo đúng ba chỗ nguồn đang nuốt dữ liệu.
            var rosWithoutCar = ros.Count(r => BrandOf(r.CarID, r.DealerCode) is null);
            var brandsSeen = cars.Select(c => c.TradeMark).Where(b => b != null).Distinct().ToList();
            var hyundaiLikeButNotMatched = brandsSeen
                .Where(b => b!.Trim().Equals("HYUNDAI", StringComparison.OrdinalIgnoreCase) && !hyundaiVariants.Contains(b))
                .ToList();
            var lostByEndDateInclusive = 0;
            if (tDateTo is not null)
                lostByEndDateInclusive = await db.RepairOrders.CountAsync(x => x.OrgId == t.OrgId && x.Status == "Finished"
                    && x.ActualDeliveryDate > tDateTo!.Value
                    && x.ActualDeliveryDate < tDateTo!.Value.Date.AddDays(1));

            var dealers = luotXeDV.Select(x => x.DealerCode).Union(luotXeHyundai.Select(x => x.DealerCode)).Distinct();
            var rows = dealers.Select(d => new
            {
                DealerCode = d,
                CarSv_LuotXeDV = luotXeDV.FirstOrDefault(x => x.DealerCode == d)?.CarSv_LuotXeDV ?? 0,
                CarSv_LuotXeHyundai = luotXeHyundai.FirstOrDefault(x => x.DealerCode == d)?.CarSv_LuotXeHyundai ?? 0,
            }).OrderBy(x => x.DealerCode).ToList();

            return Results.Ok(new
            {
                count = rows.Count, rows,
                rosWithoutCar, hyundaiLikeButNotMatched, brandsSeen, lostByEndDateInclusive,
                // ===== #724 =====
                liveVersionIsTheDateSuffixedOne = "WS Rpt_BCTH_CarSvGet (:28051) goi _biz.Rpt_BCTH_CarSvGet_New20230406 => BAN CO HAU TO NGAY LA BAN SONG, ban khong hau to (:24-452, md5 3d8416c2) la BAN CHET. Phai grep NOI GOI moi biet (#413)",
                diffBetweenDeadAndLiveIsOnlyAColumn = "DIFF TRON HAM chet <-> LIVE (luat #414) — ket qua CUC GON va DUNG DU DOAN cua luat: khac biet that nam O DANH SACH COT, khong o WHERE. Toan bo thay doi giua hai ban la car.TradeMarkCode -> --car.TradeMarkCode (comment) o HAI cau SELECT, va bo dau phay dau dong ke => ban 2023 THOI TRA COT HANG XE ra bang tam; moi thu khac giu nguyen",
                oneLeftJoinAliveOneDead = "HAI NHANH GAN NHU Y HET — MOT BEN left join SONG, MOT BEN CHET (luat #414 cau 3): #tbl_Ser_Ro (luot xe DV) co where KHONG dung toi car => left join ser_car CON SONG => lenh cua xe KHONG CO trong Ser_Car VAN DUOC DEM; #tbl_Ser_Ro_Hyundai co where … and (car.TradeMarkCode = …) — dieu kien dat TREN BANG LEFT va KHONG boc guard rong => left join HOA inner join => xe khong co trong Ser_Car BI LOAI HAN. Hai bang tam canh nhau, cung khuon, MAU SO KHAC NHAU => ty le luot-xe-Hyundai / luot-xe-DV KHONG cung mot tap goc, khong ai danh dau. Da dem bang rosWithoutCar",
                threeHandTypedCaseVariantsForBrand = "SO HANG XE BANG BA BIEN THE HOA/THUONG GO TAY: and (car.TradeMarkCode = HYUNDAI or car.TradeMarkCode = Hyundai or car.TradeMarkCode = hyundai) => tac gia TU BIET so sanh co the phan biet hoa/thuong nen liet ke tay BA dang — nhung THIEU moi dang con lai (HyunDai, hYUNDAI, co khoang trang thua…) => xe Hyundai luu kieu khac KHONG DUOC DEM, im lang. Cach dung la upper(ltrim(rtrim(...))) = HYUNDAI hoac ep collation. MAU THU BA cua cung mot benh, sau no #681 (collation) va #719 (SYSADMIN vs sysadmin) — va la LAN DAU thay no tren DU LIEU NGHIEP VU, khong phai ma nguoi dung. Da do bang hyundaiLikeButNotMatched",
                endDateInclusiveLosesLastDay = "MAT TRON NGAY CUOI (#415): sr.ActualDeliveryDate <= @strTDate_To tren cot DATETIME => lenh giao xe TRONG NGAY CUOI KY bi loai khoi CA HAI bang tam. Da dem bang lostByEndDateInclusive",
                statusHardcodedFNS = "Status = FNS GO CUNG o ca hai nhanh => chi dem lenh DA GIAO XE; ma trang thai moi BI LOAI (kieu in/= — doi lap voi not in cua #705 von KET NAP ma moi)",
                selectStarIntoTempTable = "sr.* vao bang tam => hop dong cot phu thuoc schema Ser_Ro (ho #677/#700/#702/#708)",
                negativeCarJoinUsesCompositeKey = "AM TINH: join xe theo CAP KHOA — on car.CarID = sr.CarID and sr.DealerCode = car.DealerCode => cung mot CarID o hai dai ly la HAI XE; dung khuon da thay o #703 (Sys_User theo cap)",
                negativeProperlyParameterised = "AM TINH: @strTDate_From/@strTDate_To nap qua alParamsCoupleSql, KHONG bake (doi lap #712/#713)",
                step3bEmptyMd5Again = "BUOC 3B — lai gap d41d8cd9: lan dau trich ra md5 cua CHUOI RONG vi ham nay la HAM CUOI FILE nen awk khong tim duoc ranh gioi sau => E rong => E-1 = -1. Da sua: khong co ranh gioi thi lay CUOI FILE (E = wc -l + 1). Dung luat vua rut o #721",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #723 BÁO CÁO KPI THEO NĂM `FormattedReport_KPIGet_ByYear` =====
        // Vỏ bọc `BizCarSv.zzzzCode.cs:4491-4567` (md5 `8f71e7dd`) → thân thật
        // `Report_KPIGet_WithParams_**New20221101**` (`:4132-4458`, md5 `568510f2`). WS LIVE `WSCarSv.asmx.cs:28018`.
        // → `GET /api/report/kpi-by-year`. Anh em của #721 — **DIFF TRỌN HÀM** theo luật #414.
        // 🔴 Tên thân thật có **hậu tố ngày** `_New20221101` (#413) ⇒ phải grep nơi gọi mới biết bản nào LIVE;
        //   ở đây vỏ bọc gọi **đúng** bản có hậu tố ⇒ bản có ngày **là bản sống** (ngược trực giác thường gặp).
        //
        // 🔴🔴🔴 **HÀM ANH EM XÁC NHẬN Y HỆT ĐIỀU #721 ĐÃ CẢNH BÁO — VÀ Ở ĐÂY NÓ LÀ LỖI THẬT**:
        //   #721 có `iSumEmployeeNumber **=** …` / `iSumCavityNumber **=** …` (gán, không cộng) và tôi kết luận là
        //   **có chủ ý + xác định**, vì SQL của nó **CÓ** `order by t.RptYear, CAST(t.rptMonth AS INT)`.
        //   Hàm này dùng **đúng hai dòng gán đó**, nhưng câu SQL của nó **KHÔNG CÓ `ORDER BY` NÀO** (đếm: `order by`
        //   xuất hiện **0 lần** trong toàn thân `Report_KPIGet_WithParams_New20221101`).
        //   ⇒ Dòng `TOTAL` của **"số nhân viên"** và **"số khoang"** lấy giá trị của **MỘT DÒNG BẤT KỲ** — đúng luật
        //     #411, và **không tái hiện đều** giữa hai lần chạy.
        //   📌 Đây là lý do #721 phải ghi rõ *"nếu `ORDER BY` đó bị bỏ thì hai dòng này lập tức thành lỗi #411"*:
        //     **hàm anh em cho bằng chứng ngay lượt sau**. Cùng một hình dạng mã, **một bên đúng một bên sai**, và
        //     thứ phân xử nằm ở **tầng SQL** chứ không ở đoạn C#.
        // 🔴🔴 **THÁNG ĐƯỢC CẮT THEO VỊ TRÍ KÝ TỰ**: `CONVERT(INT, **SUBSTRING(rk.DateReport, 6, 2)**) RptMonth`
        //   ⇒ `DateReport` là **chuỗi**, và mã giả định định dạng `yyyy-MM-…`. Lưu `dd/MM/yyyy` thì vị trí 6-2 lấy
        //     **sai hoàn toàn**. Cùng họ guard-theo-vị-trí-ký-tự đã gặp ở `Substring(3)` (#720).
        //   ⚪ **ÂM TÍNH kèm theo**: vì có `CONVERT(INT, …)` nên `RptMonth` ra **số** ⇒ `row["RptMonth"].ToString()` cho
        //     `"1".."12"` ⇒ **khớp** `listMonthsInYear`. **Khác #721**, nơi `RptMonth` là chuỗi thô nên còn rủi ro `'01'`.
        // 🔴🔴 **`listMonthsInYear.Capacity > 0`** — lặp lại **y nguyên** lỗi `Capacity` thay `Count` của #721
        //   ⇒ **luôn TRUE**; vô hại về kết quả, chết về ý định. Hai hàm **cùng chép một khuôn**.
        // 🔴 **LỌC ĐẠI LÝ ĐẶT TRÊN BẢNG DANH MỤC, KHÔNG TRÊN BẢNG DỮ LIỆU**:
        //   `BuildClause("and", "**md**.DealerCode", strDealerCodeConditionList, …)` — `md` là `Mst_Dealer`, không phải
        //   `rk` (`Report_KPI`). Cộng với `inner join #tbl_Mst_Dealer md` ⇒ KPI của đại lý **không có trong danh mục**
        //   **biến mất** (#410) — cùng bệnh #721 nhưng ở đây điều kiện lọc **cũng** nằm trên bảng danh mục.
        // 🔴 **TỔNG CHỈ CÒN BA CỘT**, trong đó **HAI dùng `=`** và **chỉ MỘT** dùng `+=` (`CountCarService`).
        //   Tỷ lệ ngược hẳn #721 (2 gán / 8 cộng) ⇒ càng ít cột cộng dồn thì lỗi thiếu `ORDER BY` càng **chi phối**.
        // 🔴 `//decimal decSumAmountGJ = 0;` **bị comment** — dấu vết hàm này **tách ra từ bản GJ/BP** (#721),
        //   đúng họ "khối chép từ hàm khác" nhưng ở đây là **chép rồi cắt bớt**.
        // 📌 `totalRow["RptMonth"] = "0"` ⇒ dòng tổng mang tháng `0`; client sắp theo tháng sẽ đẩy nó lên **đầu**.
        app.MapGet("/api/report/kpi-by-year", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? dateReport, string? status) =>
        {
            var qy = db.ReportKpis.Where(x => x.OrgId == t.OrgId);   // #723 dùng ĐÚNG `Report_KPI` (bộ BDD/SCC/SCD/SCS)
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.Status == status!.Trim());
            var raw = await qy.AsNoTracking().ToListAsync();

            // inner join Mst_Dealer + BuildClause đặt trên md.DealerCode ⇒ lọc VÀ loại đều qua bảng danh mục.
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => d.DealerCode).ToListAsync();
            var scoped = string.IsNullOrWhiteSpace(dealerCode) ? dealers
                : dealers.Where(d => d == dealerCode!.Trim()).ToList();
            var kept = raw.Where(x => x.DealerCode != null && scoped.Contains(x.DealerCode)).ToList();
            var droppedByDealerJoin = raw.Count - kept.Count;

            // Nguồn: CONVERT(INT, SUBSTRING(rk.DateReport, 6, 2)) — cắt theo VỊ TRÍ KÝ TỰ, giả định `yyyy-MM-…`.
            static int? MonthFromDateReport(DateTime? d) => d?.Month;
            var withMonth = kept.Select(x => new
            {
                x.DealerCode, x.RptYear, x.RptBy, x.Status, x.DateReport,
                RptMonth = MonthFromDateReport(x.DateReport),
                EmployeeNumber = (x.EnginerNumber ?? 0) + (x.AdvisoryNumber ?? 0) + (x.EnginerBP ?? 0) + (x.StaffOrther ?? 0),
                CavityNumber = (x.CavityRONumber ?? 0) + (x.CavityBPNumber ?? 0) + (x.CavityParkingNumber ?? 0),
                CountCarService = x.CountCarService ?? 0,
            }).ToList();

            // 🔴 Nguồn KHÔNG có ORDER BY ⇒ hai cột gán lấy DÒNG BẤT KỲ. Port sắp XÁC ĐỊNH rồi mới lấy dòng cuối,
            //   và trả kèm cờ để lộ đúng chỗ nguồn không xác định.
            var rows = withMonth.OrderBy(x => x.RptMonth ?? 0).ThenBy(x => x.DateReport).ToList();
            var distinctEmployee = rows.Select(r => r.EmployeeNumber).Distinct().Count();
            var distinctCavity = rows.Select(r => r.CavityNumber).Distinct().Count();

            var total = new
            {
                RptMonthText = "TOTAL", RptMonth = "0",
                EmployeeNumber = rows.Count == 0 ? 0m : rows[^1].EmployeeNumber,   // nguồn: `=`, KHÔNG có ORDER BY
                CavityNumber = rows.Count == 0 ? 0m : rows[^1].CavityNumber,       // nguồn: `=`, KHÔNG có ORDER BY
                CountCarService = rows.Sum(r => r.CountCarService),                // nguồn: `+=`
            };

            var present = rows.Where(r => r.RptMonth is not null).Select(r => r.RptMonth!.Value).ToHashSet();
            var missingMonths = Enumerable.Range(1, 12).Where(m => !present.Contains(m)).ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                rows = rows.Select(r => new { r.DealerCode, r.RptYear, r.RptMonth,
                    RptMonthText = "Tháng " + r.RptMonth, r.EmployeeNumber, r.CavityNumber, r.CountCarService,
                    r.DateReport, r.Status, r.RptBy }),
                total, missingMonths, droppedByDealerJoin,
                sourceHasNoOrderBy = true,
                totalIsAmbiguous = distinctEmployee > 1 || distinctCavity > 1,
                distinctEmployeeNumberValues = distinctEmployee, distinctCavityNumberValues = distinctCavity,
                // ===== #723 =====
                siblingHasNoOrderBySoTheAssignIsReallyBugNow = "HAM ANH EM XAC NHAN Y HET DIEU #721 DA CANH BAO — VA O DAY NO LA LOI THAT: #721 co iSumEmployeeNumber = … / iSumCavityNumber = … (gan, khong cong) va toi ket luan la CO CHU Y + XAC DINH vi SQL cua no CO order by t.RptYear, CAST(t.rptMonth AS INT). Ham nay dung DUNG HAI DONG GAN DO, nhung cau SQL cua no KHONG CO ORDER BY NAO (dem: order by xuat hien 0 LAN trong toan than Report_KPIGet_WithParams_New20221101) => dong TOTAL cua so nhan vien va so khoang lay gia tri cua MOT DONG BAT KY — dung luat #411, va KHONG TAI HIEN DEU giua hai lan chay. Cung mot hinh dang ma, MOT BEN DUNG MOT BEN SAI, va thu phan xu nam o TANG SQL chu khong o doan C#. Da do bang totalIsAmbiguous / distinctEmployeeNumberValues",
                monthCutByCharacterPosition = "THANG DUOC CAT THEO VI TRI KY TU: CONVERT(INT, SUBSTRING(rk.DateReport, 6, 2)) RptMonth => DateReport la CHUOI va ma gia dinh dinh dang yyyy-MM-…. Luu dd/MM/yyyy thi vi tri 6-2 lay SAI HOAN TOAN. Cung ho guard-theo-vi-tri-ky-tu da gap o Substring(3) (#720). AM TINH kem theo: vi co CONVERT(INT, …) nen RptMonth ra SO => row[RptMonth].ToString() cho 1..12 => KHOP listMonthsInYear. KHAC #721 noi RptMonth la chuoi tho nen con rui ro 01",
                capacityBugRepeatedVerbatim = "listMonthsInYear.Capacity > 0 — lap lai Y NGUYEN loi Capacity thay Count cua #721 => LUON TRUE; vo hai ve ket qua, chet ve y dinh. Hai ham CUNG CHEP MOT KHUON",
                dealerFilterSitsOnCatalogueTable = "LOC DAI LY DAT TREN BANG DANH MUC, KHONG TREN BANG DU LIEU: BuildClause(and, md.DealerCode, strDealerCodeConditionList, …) — md la Mst_Dealer, khong phai rk (Report_KPI). Cong voi inner join #tbl_Mst_Dealer md => KPI cua dai ly KHONG CO trong danh muc BIEN MAT (#410) — cung benh #721 nhung o day dieu kien loc CUNG nam tren bang danh muc",
                onlyThreeSummedColumnsTwoOfThemAssign = "TONG CHI CON BA COT, trong do HAI dung = va chi MOT dung += (CountCarService). Ty le nguoc han #721 (2 gan / 8 cong) => cang it cot cong don thi loi thieu ORDER BY cang CHI PHOI",
                commentedGjVariableShowsItWasForkedFrom721 = "//decimal decSumAmountGJ = 0; BI COMMENT — dau vet ham nay TACH RA TU BAN GJ/BP (#721), dung ho khoi-chep-tu-ham-khac nhung o day la CHEP ROI CAT BOT",
                liveVersionCarriesTheDateSuffix = "Ten than that co HAU TO NGAY _New20221101 (#413) => phai grep noi goi moi biet ban nao LIVE; o day vo boc goi DUNG ban co hau to => BAN CO NGAY LA BAN SONG (nguoc truc giac thuong gap)",
                totalRowCarriesMonthZero = "totalRow[RptMonth] = 0 => dong tong mang thang 0; client sap theo thang se day no len DAU",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #721 BÁO CÁO KPI THÁNG `FormattedRptKPIGet` → `RptKPIGetWithParams` =====
        // Vỏ bọc `BizCarSv.Service.Report.cs:4425-4525` (md5 `45400f2b`) → thân thật `RptKPIGetWithParams`
        // (`:4527-4756`, md5 `e6ae80d1`). WS LIVE `WSCarSv.asmx.cs:13542`. → `GET /api/report/kpi-formatted`.
        //
        // 🔴🔴🔴 **HAI `inner join` LÀM MẤT TRỌN THÁNG DỮ LIỆU** (luật #410) — và cái thứ hai còn **làm sai cả TỔNG**:
        //   · `FROM Rpt_KPI t **join** mst_Dealer dl on t.DealerCode=dl.DealerCode **and dl.FlagDealerHTC = '1'**`
        //     (`--20160126`) ⇒ đại lý **không phải HTC** hoặc **không có** trong `Mst_Dealer` ⇒ KPI **không bao giờ hiện**.
        //   · `select t.*, u.UserName from #tbl_Rpt_KPI t **join** sys_user u on t.RptBy = u.UserCode **and t.DealerCode
        //     = u.DealerCode**` ⇒ người lập báo cáo **nghỉ việc / đổi mã / chuyển đại lý** ⇒ **DÒNG BÁO CÁO BIẾN MẤT**
        //     khỏi kết quả cuối, dù bảng tạm đã có nó.
        //     🔴 **Và vòng lặp tổng của C# chạy TRÊN KẾT QUẢ SAU JOIN** ⇒ dòng `TOTAL` **thiếu luôn tháng đó**.
        //     ⇒ Đây không phải "mất một dòng hiển thị" mà là **tổng năm sai, im lặng**.
        // 🔴🔴🔴 **`listMonthsInYear.Capacity > 0` — DÙNG `Capacity` THAY VÌ `Count`**:
        //   `List<string>.Capacity` là **dung lượng bộ đệm**, không phải số phần tử; sau 12 lần `Add` nó là **16** và
        //   **KHÔNG BAO GIỜ giảm** khi `Remove` ⇒ điều kiện **LUÔN TRUE**, kể cả khi danh sách đã rỗng.
        //   ⚠️ **Hậu quả thực tế: VÔ HẠI** — `foreach` trên danh sách rỗng không làm gì. Nhưng **ý định của guard đã
        //     chết** (họ #407). Ghi đúng mức đó: sai về ý định, **không** sai về kết quả.
        // 🔴🔴 **HAI CỘT DÙNG `=` THAY VÌ `+=` GIỮA VÒNG LẶP TỔNG** — và đây là chỗ **rất dễ port sai thành `+=`**:
        //     `iSumEmployeeNumber **=** Convert.ToInt32(row["EmployeeNumber"]);`
        //     `iSumCavityNumber   **=** Convert.ToInt32(row["CavityNumber"]);`
        //   trong khi **tám** cột còn lại đều `+=`. ⚪ **KIỂM RA LÀ CÓ CHỦ Ý VÀ XÁC ĐỊNH**: số nhân viên và số khoang
        //     **không cộng dồn theo tháng** được (cộng 12 tháng ra số vô nghĩa), nên phải lấy **giá trị của một tháng**.
        //     Và câu SQL trả về **CÓ** `order by t.RptYear, CAST(t.rptMonth AS INT)` ⇒ vòng lặp duyệt **đúng thứ tự**
        //     ⇒ giá trị giữ lại là của **tháng lớn nhất** — **xác định**, không phải "dòng bất kỳ" của luật #411.
        //   📌 Nếu SQL kia **không** có `ORDER BY` thì hai dòng này lập tức thành lỗi #411. Ghi để lần sau đụng vào
        //     `ORDER BY` đó thì biết là **đang chống lưng cho logic C#**, không phải trang trí.
        // 🔴🔴 **BA `with(nolock)`** (`Rpt_KPI`, `mst_Dealer`, `#tbl_Rpt_KPI`, `sys_user`) ⇒ **đọc bẩn** — báo cáo KPI
        //   có thể lấy cả dòng đang trong transaction chưa commit.
        // 🔴 **HẰNG SAI CHÍNH TẢ — GIỮ NGUYÊN VĂN**: cột `Amount**Oill**` (đúng phải là `Oil`) và `Count**Orther**BP` /
        //   `Staff**Orther**` (đúng phải là `Other`). Sửa cho đúng chính tả = **hỏng khớp dữ liệu**.
        // 🔴 **BẤT NHẤT CÁCH ĐỌC Ô**: **duy nhất** `CountCarGJ` đi qua `row["CountCarGJ"].**ToString()**` rồi
        //   `Convert.ToInt32`, chín cột kia đọc thẳng `Convert.ToInt32(row[...])`. Hai đường này ném **hai loại ngoại lệ
        //   khác nhau** khi gặp `DBNull` (`FormatException` vs `InvalidCastException`).
        //   ⚪ Ở đây **vô hại** vì SQL đã bọc `isnull(t.<cột>, 0)` cho **mọi** cột nguồn ⇒ không có `DBNull`.
        // 🔴 **`'Tháng '+t.RptMonth` phụ thuộc CÁCH LƯU THÁNG**: `CAST(t.rptMonth AS INT)` ở `ORDER BY` cho thấy cột là
        //   **chuỗi**. Nếu DB lưu `'01'` thay vì `'1'` thì `listMonthsInYear.Contains("1")` **không khớp** ⇒ tháng đó bị
        //   coi là **thiếu** và **chèn thêm một dòng trùng**. Chưa truy được cách lưu ⇒ **ghi cờ, không kết luận**.
        // §12 GAP đã vá: entity `ReportKpi` **thiếu HẲN 27 cột thế hệ GJ/BP**. Bản port cũ chỉ có bộ
        //   BDD/SCC/SCD/SCS/PDI/SPK — **schema KHÁC**. Đã đối chứng: `CountSCC` và `ServiceAmountSCCRoRepair` xuất hiện
        //   **0 lần** trong `BizCarSv.Service.Report.cs`, còn `CountPaymentGJ`/`AmountOill`/`EnginerNumber` có **12-14**
        //   lần và **`RptKPICreate` ghi đúng bộ GJ/BP** ⇒ **hai thế hệ schema KPI cùng tên bảng `Rpt_KPI`**.
        app.MapGet("/api/report/kpi-formatted", async (AppDbContext db, ITenantContext t,
            string? autoID, string? dealerCode, string? rptYear, string? rptMonth, string? status) =>
        {
            // 🔴 #722 ĐÍNH CHÍNH #721: dùng `RptKpiLegacy` (bảng `Rpt_KPI`), KHÔNG phải `ReportKpi` (`Report_KPI`).
            var qy = db.RptKpiLegacies.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(autoID)) qy = qy.Where(x => x.AutoID == autoID!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(rptYear)) qy = qy.Where(x => x.RptYear == rptYear!.Trim());
            if (!string.IsNullOrWhiteSpace(rptMonth)) qy = qy.Where(x => x.RptMonth == rptMonth!.Trim());
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.Status == status!.Trim());

            var raw = await qy.AsNoTracking().ToListAsync();

            // === inner join mst_Dealer + FlagDealerHTC = 1 (nguồn) ===
            var htcDealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => d.DealerCode).ToListAsync();
            var afterDealerJoin = raw.Where(x => x.DealerCode != null && htcDealers.Contains(x.DealerCode)).ToList();
            var droppedByDealerJoin = raw.Count - afterDealerJoin.Count;

            // === inner join sys_user on (RptBy, DealerCode) — cặp khoá, không chỉ UserCode ===
            var users = await db.SysUsers.Where(u => u.OrgId == t.OrgId)
                .Select(u => new { u.UserCode, u.DealerCode, u.UserName }).ToListAsync();
            string? UserNameOf(string? by, string? dlr) =>
                users.FirstOrDefault(u => u.UserCode == by && u.DealerCode == dlr)?.UserName;
            var kept = afterDealerJoin.Where(x => UserNameOf(x.RptBy, x.DealerCode) != null).ToList();
            var droppedByUserJoin = afterDealerJoin.Count - kept.Count;

            decimal D(decimal? v) => v ?? 0m;
            // Nguồn cộng các cột thành phần NGAY TRONG SQL — giữ đúng công thức, không rút gọn.
            var rows = kept.Select(x => new
            {
                x.AutoID, x.DealerCode, x.RptYear, x.RptMonth, x.RptBy, x.Status,
                RptMonthText = "Tháng " + x.RptMonth,
                UserName = UserNameOf(x.RptBy, x.DealerCode),
                EmployeeNumber = D(x.EnginerNumber) + D(x.AdvisoryNumber) + D(x.EnginerBP) + D(x.StaffOrther),
                CavityNumber = D(x.CavityRONumber) + D(x.CavityBPNumber) + D(x.CavityParkingNumber),
                CountCarGJ = D(x.CountPaymentGJ) + D(x.CountWarrantyGJ) + D(x.CountLocalGJ),
                CountCarBP = D(x.CountPaymentBP) + D(x.CountWarrantyBP) + D(x.CountLocalBP) + D(x.CountInsurancePaymentBP),
                CountCarService = D(x.CountPaymentGJ) + D(x.CountWarrantyGJ) + D(x.CountLocalGJ)
                                + D(x.CountPaymentBP) + D(x.CountWarrantyBP) + D(x.CountLocalBP) + D(x.CountInsurancePaymentBP),
                AmountGJ = D(x.AmountGJWarranty) + D(x.AmountGJLocal) + D(x.AmountGJPayment),
                AmountBP = D(x.AmountBPPayment) + D(x.AmountBPWarranty) + D(x.AmountBPPaymentInsurance) + D(x.AmountBPLocal),
                AmountService = D(x.AmountGJWarranty) + D(x.AmountGJLocal) + D(x.AmountGJPayment)
                              + D(x.AmountBPPayment) + D(x.AmountBPWarranty) + D(x.AmountBPPaymentInsurance) + D(x.AmountBPLocal),
                AmountPart = D(x.AmountPartRO) + D(x.AmountPartSO) + D(x.AmountOill),
                AmountWork = D(x.AmountServiceGJ) + D(x.AmountServiceBP),
                HourWork = D(x.HourGJ) + D(x.HourBP),
            })
            // Nguồn: order by t.RptYear, CAST(t.rptMonth AS INT) — chính ORDER BY này CHỐNG LƯNG cho logic C# bên dưới.
            .OrderBy(x => x.RptYear).ThenBy(x => int.TryParse(x.RptMonth, out var m) ? m : 0).ToList();

            // === vòng tổng của nguồn: TÁM cột `+=`, HAI cột `=` (lấy tháng cuối — có chủ ý) ===
            var total = new
            {
                RptMonthText = "TOTAL",
                EmployeeNumber = rows.Count == 0 ? 0m : rows[^1].EmployeeNumber,   // `=` chứ không `+=`
                CavityNumber = rows.Count == 0 ? 0m : rows[^1].CavityNumber,       // `=` chứ không `+=`
                CountCarGJ = rows.Sum(r => r.CountCarGJ), CountCarBP = rows.Sum(r => r.CountCarBP),
                CountCarService = rows.Sum(r => r.CountCarService),
                AmountGJ = rows.Sum(r => r.AmountGJ), AmountBP = rows.Sum(r => r.AmountBP),
                AmountService = rows.Sum(r => r.AmountService), AmountPart = rows.Sum(r => r.AmountPart),
                AmountWork = rows.Sum(r => r.AmountWork), HourWork = rows.Sum(r => r.HourWork),
            };

            // Nguồn chèn dòng RỖNG cho tháng thiếu, đúng vị trí `InsertAt(month - 1)`.
            var present = rows.Select(r => r.RptMonth).ToHashSet();
            var missingMonths = Enumerable.Range(1, 12).Select(i => i.ToString())
                .Where(m => !present.Contains(m)).ToList();

            return Results.Ok(new
            {
                count = rows.Count, rows, total, missingMonths,
                droppedByDealerJoin, droppedByUserJoin,
                // ===== #721 =====
                twoInnerJoinsDropWholeMonthsAndBreakTheTotal = "HAI inner join LAM MAT TRON THANG DU LIEU (#410) — va cai thu hai con LAM SAI CA TONG: (1) FROM Rpt_KPI t join mst_Dealer dl on t.DealerCode=dl.DealerCode AND dl.FlagDealerHTC = 1 (--20160126) => dai ly KHONG phai HTC hoac KHONG CO trong Mst_Dealer => KPI khong bao gio hien. (2) select t.*, u.UserName from #tbl_Rpt_KPI t join sys_user u on t.RptBy = u.UserCode and t.DealerCode = u.DealerCode => nguoi lap bao cao nghi viec/doi ma/chuyen dai ly => DONG BAO CAO BIEN MAT khoi ket qua cuoi du bang tam da co no. VA VONG LAP TONG CUA C# CHAY TREN KET QUA SAU JOIN => dong TOTAL THIEU LUON THANG DO => khong phai mat mot dong hien thi ma la TONG NAM SAI, IM LANG",
                capacityUsedInsteadOfCount = "listMonthsInYear.Capacity > 0 — DUNG Capacity THAY VI Count: List<string>.Capacity la DUNG LUONG BO DEM, khong phai so phan tu; sau 12 lan Add no la 16 va KHONG BAO GIO giam khi Remove => dieu kien LUON TRUE ke ca khi danh sach da rong. HAU QUA THUC TE: VO HAI — foreach tren danh sach rong khong lam gi. Nhung Y DINH cua guard DA CHET (ho #407). Ghi dung muc do: sai ve y dinh, KHONG sai ve ket qua",
                twoColumnsAssignNotAccumulateIsIntentional = "HAI COT DUNG = THAY VI += GIUA VONG LAP TONG: iSumEmployeeNumber = Convert.ToInt32(row[EmployeeNumber]); iSumCavityNumber = Convert.ToInt32(row[CavityNumber]); trong khi TAM cot con lai deu +=. KIEM RA LA CO CHU Y VA XAC DINH: so nhan vien va so khoang KHONG cong don theo thang duoc (cong 12 thang ra so vo nghia) nen phai lay gia tri cua MOT thang; va cau SQL tra ve CO order by t.RptYear, CAST(t.rptMonth AS INT) => vong lap duyet DUNG THU TU => gia tri giu lai la cua THANG LON NHAT — XAC DINH, khong phai dong-bat-ky cua luat #411. Neu SQL kia KHONG co ORDER BY thi hai dong nay lap tuc thanh loi #411 => ORDER BY do DANG CHONG LUNG cho logic C#, khong phai trang tri",
                threeNolockDirtyRead = "BA with(nolock) (Rpt_KPI, mst_Dealer, #tbl_Rpt_KPI, sys_user) => DOC BAN — bao cao KPI co the lay ca dong dang trong transaction chua commit",
                misspeltColumnsKeptVerbatim = "HANG SAI CHINH TA — GIU NGUYEN VAN: cot AmountOill (dung phai la Oil) va CountOrtherBP / StaffOrther (dung phai la Other). Sua cho dung chinh ta = HONG KHOP DU LIEU",
                inconsistentCellRead = "BAT NHAT CACH DOC O: DUY NHAT CountCarGJ di qua row[CountCarGJ].ToString() roi Convert.ToInt32, chin cot kia doc thang Convert.ToInt32(row[...]). Hai duong nay nem HAI LOAI NGOAI LE KHAC NHAU khi gap DBNull (FormatException vs InvalidCastException). O day VO HAI vi SQL da boc isnull(t.<cot>, 0) cho MOI cot nguon",
                monthTextDependsOnStorageFormat = "Thang + t.RptMonth PHU THUOC CACH LUU THANG: CAST(t.rptMonth AS INT) o ORDER BY cho thay cot la CHUOI. Neu DB luu 01 thay vi 1 thi listMonthsInYear.Contains(1) KHONG KHOP => thang do bi coi la THIEU va CHEN THEM MOT DONG TRUNG. Chua truy duoc cach luu => GHI CO, KHONG KET LUAN",
                retracted721WroteColumnsIntoTheWrongEntity = "TU SUA (#722). O #721 toi ket luan dung (co HAI the he schema KPI) nhung SUA SAI CHO: toi them 27 cot GJ/BP vao entity ReportKpi — trong khi ReportKpi map bang Report_KPI (bo BDD/SCC/SCD/SCS) chu KHONG phai Rpt_KPI. Doc FormattedReport_KPIGet_ByYear moi lo ra: no doc ds.Tables[Report_KPI] con #721 doc ds.Tables[Rpt_KPI] — HAI BANG KHAC NHAU. Doi chung: trong Report_KPIGet_WithParams_New20221101, rk.CountPaymentGJ / rk.AmountOill / rk.AmountGJWarranty deu 0 LAN, con rk.EnginerNumber / rk.CavityRONumber / rk.StaffOrther co 2 LAN => hai bang CHIA SE nhom cot nhan su/khoang nhung KHAC HAN o phan chi tieu. Da sua: tao entity RIENG RptKpiLegacy (32 cot) + DbSet + CREATE TABLE, go 27 cot khoi ReportKpi, va tro endpoint nay sang entity dung",
                twoGenerationsOfKpiSchema = "§12 GAP: entity ReportKpi THIEU HAN 27 cot the he GJ/BP. Ban port cu chi co bo BDD/SCC/SCD/SCS/PDI/SPK — SCHEMA KHAC. Da doi chung: CountSCC va ServiceAmountSCCRoRepair xuat hien 0 LAN trong BizCarSv.Service.Report.cs, con CountPaymentGJ/AmountOill/EnginerNumber co 12-14 lan VA RptKPICreate ghi dung bo GJ/BP => HAI THE HE SCHEMA KPI CUNG TEN BANG Rpt_KPI",
            });
        }).RequireAuthorization();


        // ===== 🏆🔴🔴 #932 `RptKPICreate`/`RptKPIUpdate` (LIVE, `BizCarSv.Service.Report.cs:3759/:4096`) — entity =====
        // `RptKpiLegacy` đã dựng đủ 32 cột từ #721/#722 (chỉ để phục vụ báo cáo `kpi-formatted` ở trên) nhưng
        // CHƯA TỪNG có endpoint GHI — nhân viên nhập tay KPI hàng tháng không có cách nào lưu dữ liệu.
        // Guard nguồn: `CheckExistRptKPIYearMonth` khoá trùng theo BỘ BA `(DealerCode, RptYear, RptMonth)` — CHỈ có
        // ở Create; Update sửa theo `AutoID` không kiểm trùng lại. Mini gộp thành MỘT upsert theo bộ ba tự nhiên
        // (không bắt client biết `AutoID` kỹ thuật) — vẫn giữ đúng ý nghĩa "mỗi đại lý/tháng chỉ một bản ghi".
        app.MapPost("/api/report/kpi-legacy", async (RptKpiLegacyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim();
            var year = (dto.RptYear ?? "").Trim();
            var month = (dto.RptMonth ?? "").Trim();
            if (dealer.Length == 0 || year.Length == 0 || month.Length == 0)
                return Results.BadRequest(new { error = "Cần DealerCode, RptYear, RptMonth." });
            var row = await db.RptKpiLegacies.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.DealerCode == dealer && x.RptYear == year && x.RptMonth == month);
            var isNew = row is null;
            if (isNew)
                row = new RptKpiLegacy { OrgId = t.OrgId, DealerCode = dealer, RptYear = year, RptMonth = month,
                    AutoID = "KPI" + DateTime.Now.ToString("yyMMddHHmmss"), CreatedDate = DateTime.Now };
            row!.RptBy = dto.RptBy; row.Status = dto.Status;
            row.EnginerNumber = dto.EnginerNumber; row.AdvisoryNumber = dto.AdvisoryNumber; row.EnginerBP = dto.EnginerBP;
            row.StaffOrther = dto.StaffOrther; row.CavityRONumber = dto.CavityRONumber; row.CavityBPNumber = dto.CavityBPNumber;
            row.CavityParkingNumber = dto.CavityParkingNumber;
            row.CountPaymentGJ = dto.CountPaymentGJ; row.CountWarrantyGJ = dto.CountWarrantyGJ; row.CountLocalGJ = dto.CountLocalGJ;
            row.CountRepairedGJ = dto.CountRepairedGJ; row.CountOtherGJ = dto.CountOtherGJ;
            row.CountPaymentBP = dto.CountPaymentBP; row.CountWarrantyBP = dto.CountWarrantyBP; row.CountLocalBP = dto.CountLocalBP;
            row.CountRepairedBP = dto.CountRepairedBP; row.CountOrtherBP = dto.CountOrtherBP; row.CountInsurancePaymentBP = dto.CountInsurancePaymentBP;
            row.AmountGJWarranty = dto.AmountGJWarranty; row.AmountGJLocal = dto.AmountGJLocal; row.AmountGJPayment = dto.AmountGJPayment;
            row.AmountBPPayment = dto.AmountBPPayment; row.AmountBPWarranty = dto.AmountBPWarranty; row.AmountBPLocal = dto.AmountBPLocal;
            row.AmountBPPaymentInsurance = dto.AmountBPPaymentInsurance;
            row.AmountPartRO = dto.AmountPartRO; row.AmountPartSO = dto.AmountPartSO; row.AmountOill = dto.AmountOill;
            row.AmountServiceGJ = dto.AmountServiceGJ; row.AmountServiceBP = dto.AmountServiceBP;
            row.HourGJ = dto.HourGJ; row.HourBP = dto.HourBP;
            if (isNew) db.RptKpiLegacies.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.AutoID, row.DealerCode, row.RptYear, row.RptMonth, isNew,
                noteOnGuard = "nguon CheckExistRptKPIYearMonth chan trung (DealerCode,RptYear,RptMonth) o Create — Mini gop Create/Update thanh upsert theo dung bo ba do" });
        }).RequireAuthorization();


        // ===== 🔴🔴 #720 TRẢ NỢ `Mst_BOMDtl` — TỒN TỐI THIỂU THEO ĐỊNH MỨC BOM (`StationInvQtyMin`) =====
        // Nợ mở ở #689 (`miniModelGap`: *"Mini chưa mô hình hoá `Mst_BOMDtl` theo `PartCode` ⇒ nhánh
        // `StationInvQtyMin` chưa port được đầy đủ"*). Nguồn `BizCarSv.ZTemp.cs:1395-1480`.
        // → `GET /api/report/station-inv-qtymin-bom`.
        // 📌 Một nửa nợ **đã tự đóng**: `ServicePart` **nay đã có** `DealerCode` (kiểm lại thực tế, không nhớ theo đầu).
        //   Nửa còn lại — `Mst_BOMDtl` — vá ở lượt này.
        //
        // 🔴🔴🔴 **PHÁT HIỆN MỚI — BỘ LỌC ĐẠI LÝ CHUYỂN TỪ `WHERE` SANG `inner join` ⇒ MẤT DÒNG LÚC ĐỌC** (#410):
        //     `--and (N'@strDealerCode' = '' or smp.DealerCode = N'@strDealerCode')`   ← **đã bị comment**
        //     `inner join #tbl_Mst_Dealer_Filter f on smp.DealerCode = f.DealerCode`      ← **thay bằng dòng này**
        //   Bảng `#tbl_Mst_Dealer_Filter` dựng từ `Mst_Dealer`, nên phụ tùng của một đại lý **không có trong danh mục
        //   `Mst_Dealer`** sẽ **biến mất khỏi báo cáo** — trong khi bản `WHERE` cũ (đang bị comment) thì **không** loại.
        //   ⇒ Đổi chỗ một điều kiện từ `WHERE` sang `JOIN` **đổi luôn ngữ nghĩa**; không ai đánh dấu là thay đổi nghiệp vụ.
        //   ⚠️ Và khi `@strDealerCode` rỗng, bảng lọc chứa **mọi** đại lý ⇒ join **vẫn** loại phụ tùng có `DealerCode`
        //     mồ côi. Tức tác dụng phụ **không biến mất** kể cả khi người dùng không lọc gì.
        // 🔴🔴🔴 **NỐI BẢNG VỚI CHÍNH NÓ ⇒ BỘ LỌC BOM BỊ VÔ HIỆU** (đã ghi ở #689, nay **đọc lại xác nhận nguyên văn**):
        //     `inner join #tbl_Mst_BOM_Filter t on **t.BOMCode = t.BOMCode**`   ← lẽ ra `mb.BOMCode = t.BOMCode`
        //   ⇒ `mb` không bị ràng buộc ⇒ lấy **mọi** `Mst_BOM`, rồi `inner join Mst_BOMDtl on mb.BOMCode = mbdt.BOMCode`
        //     ⇒ **toàn bộ định mức của mọi BOM**; bảng `#tbl_Mst_BOM_Filter` dựng công phu rồi **vứt đi**.
        // 🔴 **MÃ ĐẠI LÝ TEST BỊ BỎ QUÊN**: `--and (N'VC048' = '' or t.DealerCode = N'VC048')` nằm ngay trên dòng
        //   đang chạy. Port dòng ACTIVE; ghi lại như **mùi**.
        // ⚪ **ÂM TÍNH — `into objTableName_Ser_Mst_Part` KHÔNG phải bảng thật**: thoạt nhìn giống placeholder chưa thay
        //   ⇒ sẽ tạo **bảng vĩnh viễn dùng chung giữa các phiên**. Đã kiểm: `:1395` khai báo
        //   `object objTableName_Ser_Mst_Part = "#tbl_Ser_MST_Part";` và `:1474` **có** dòng `Replace` tương ứng
        //   (đếm token theo #669: **9** lần = khai báo ×2 + SQL ×3 + Replace ×2 + template ×1 + comment ×1 — bình thường).
        //   ⇒ **Đúng là bảng tạm.** Ghi ⚪ vì suýt báo nhầm một lỗi nặng (đúng luật vừa rút ở #719).
        app.MapGet("/api/report/station-inv-qtymin-bom", async (AppDbContext db, ITenantContext t,
            string? bomCode, string? dealerCode) =>
        {
            var bc = (bomCode ?? "").Trim();
            var dc = (dealerCode ?? "").Trim();

            // Nguồn dựng #tbl_Mst_BOM_Filter (lọc theo bomCode) rồi NỐI SAI nên vứt đi.
            // Port: tính CẢ HAI để đo đúng phần nguồn đang lấy thừa.
            var linesAll = await db.BomLines.Where(x => x.OrgId == t.OrgId && x.PartCode != null).AsNoTracking().ToListAsync();
            var linesFiltered = bc.Length == 0 ? linesAll
                : linesAll.Where(x => x.BOMCode == bc).ToList();

            var partCodes = linesFiltered.Select(x => x.PartCode!).Distinct().ToList();
            var partsQ = db.ServiceParts.Where(p => p.OrgId == t.OrgId && partCodes.Contains(p.PartCode));
            var parts = await partsQ.Select(p => new { p.PartCode, p.DealerCode, p.PartID, p.Quantity, p.MinQuantity })
                .ToListAsync();

            // Nguồn nối `inner join #tbl_Mst_Dealer_Filter` ⇒ phụ tùng có DealerCode KHÔNG có trong Mst_Dealer bị LOẠI.
            var dealerCodes = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => d.DealerCode).ToListAsync();
            var scoped = dc.Length == 0 ? dealerCodes : dealerCodes.Where(x => x == dc).ToList();
            var kept = parts.Where(p => p.DealerCode != null && scoped.Contains(p.DealerCode)).ToList();
            var droppedByDealerJoin = parts.Count - kept.Count;
            var orphanDealerCodes = parts.Where(p => p.DealerCode == null || !dealerCodes.Contains(p.DealerCode))
                .Select(p => p.DealerCode).Distinct().ToList();

            return Results.Ok(new
            {
                bomCode = bc, dealerCode = dc,
                count = kept.Count, items = kept,
                // Đo đúng phần nguồn lấy THỪA vì nối bảng với chính nó.
                bomLinesIfFilterWorked = linesFiltered.Count,
                bomLinesSourceActuallyUses = linesAll.Count,
                extraLinesFromBrokenSelfJoin = linesAll.Count - linesFiltered.Count,
                droppedByDealerJoin, orphanDealerCodes,
                // ===== #720 =====
                dealerFilterMovedFromWhereToInnerJoin = "PHAT HIEN MOI — BO LOC DAI LY CHUYEN TU WHERE SANG inner join => MAT DONG LUC DOC (#410): dong --and (N@strDealerCode = '' or smp.DealerCode = N@strDealerCode) DA BI COMMENT, thay bang inner join #tbl_Mst_Dealer_Filter f on smp.DealerCode = f.DealerCode. Bang loc dung tu Mst_Dealer nen phu tung cua mot dai ly KHONG CO trong danh muc Mst_Dealer se BIEN MAT khoi bao cao — trong khi ban WHERE cu (dang bi comment) thi KHONG loai. Doi cho mot dieu kien tu WHERE sang JOIN DOI LUON NGU NGHIA, khong ai danh dau la thay doi nghiep vu. Va khi @strDealerCode rong, bang loc chua MOI dai ly => join VAN loai phu tung co DealerCode mo coi => tac dung phu KHONG bien mat ke ca khi nguoi dung khong loc gi",
                selfJoinDisablesBomFilterConfirmed = "NOI BANG VOI CHINH NO => BO LOC BOM BI VO HIEU (da ghi o #689, nay doc lai xac nhan nguyen van): inner join #tbl_Mst_BOM_Filter t on t.BOMCode = t.BOMCode — le ra mb.BOMCode = t.BOMCode => mb khong bi rang buoc => lay MOI Mst_BOM roi inner join Mst_BOMDtl on mb.BOMCode = mbdt.BOMCode => TOAN BO dinh muc cua moi BOM; bang #tbl_Mst_BOM_Filter dung cong phu roi VUT DI. Da do bang extraLinesFromBrokenSelfJoin",
                testDealerCodeLeftBehind = "MA DAI LY TEST BI BO QUEN: --and (NVC048 = '' or t.DealerCode = NVC048) nam ngay tren dong dang chay. Port dong ACTIVE; ghi lai nhu MUI",
                negativeTempTableIsReallyTemp = "AM TINH: into objTableName_Ser_Mst_Part KHONG phai bang that. Thoat nhin giong placeholder chua thay => se tao BANG VINH VIEN dung chung giua cac phien. Da kiem: :1395 khai bao object objTableName_Ser_Mst_Part = #tbl_Ser_MST_Part; va :1474 CO dong Replace tuong ung (dem token theo #669: 9 lan = khai bao x2 + SQL x3 + Replace x2 + template x1 + comment x1 — binh thuong) => DUNG la bang tam. Ghi vi suyt bao nham mot loi nang (dung luat vua rut o #719)",
                debtHalfClosedByItself = "Mot nua no da tu dong: ServicePart NAY DA CO DealerCode (kiem lai thuc te, khong nho theo dau). Nua con lai — Mst_BOMDtl — va o luot nay bang cach them BOMCode + PartCode vao BomLine (§12 bon cho)",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #718 API CHUNG ĐỌC/GHI DANH MỤC `CommonGetMasterData` + `CommonSaveMasterData` =====
        // `BizCarSv.Common.cs` — `Get` :1323-1436 md5 `e86733cf` · `Save` :1438-1629 md5 `aad66ccf`
        // (**cả hai KHỚP máy 150, cùng offset**); whitelist `myCommon_GetSupportedTable` :687-739.
        // WS LIVE `WSCarSv.asmx.cs:470` / `:549`. → `GET|POST /api/common/masterdata`.
        // ⚠️ **BẪY #413 DẠNG FILE**: thư mục WS có **BA** bản — `WSCarSv.asmx.**20210208**.cs`, `…**20210412**.cs`,
        //   và `WSCarSv.asmx.cs`. Hai bản có hậu tố ngày là **đóng băng**; đã đọc **bản không hậu tố** (LIVE).
        //   Ở bản LIVE hai hàm nằm ở `:470`/`:549`, khác hẳn `:427`/`:493` của bản 2021 ⇒ đọc nhầm là lệch cả thân hàm.
        //
        // 🔴🔴🔴 **`Ser_Customer` NẰM TRONG DANH SÁCH "MASTER DATA"** — cùng chỗ với `Mst_Color`, `Mst_Port`…
        //   Nhưng nó **không phải danh mục**: đó là bảng **dữ liệu cá nhân khách hàng** (tên · điện thoại · email ·
        //   mã số thuế · **số tài khoản ngân hàng** — đúng bộ 29 cột đã đọc ở #715).
        //   Cộng với `"*"` (lấy **mọi** cột) + bộ lọc do **client tự đặt** + **cùng API cho phép GHI** ⇒ một endpoint
        //   duy nhất đọc/ghi được toàn bộ khách hàng. **Whitelist là guard DUY NHẤT** đứng giữa.
        // 🔴🔴 **BA BẢNG TỪNG NẰM TRONG WHITELIST NAY BỊ COMMENT**: `//"Mst_Param"` · `//"Sys_Group"` · `//"Map_SG_SU"`.
        //   Hai cái sau là **bảng PHÂN QUYỀN** (nhóm hệ thống và ánh xạ nhóm↔người dùng) ⇒ dấu vết cho thấy API chung
        //   **đã từng phơi bảng phân quyền**. Nay đã đóng — ghi lại vì nó cho biết **hướng tiến hoá** của guard
        //   (cùng cách đọc đã dùng ở #716). **Không kết luận** thời điểm hay hậu quả.
        // 🔴🔴🔴 **#404 — HAI ĐƯỜNG, HAI CHUẨN LỌC**: `Get` **CÓ** vòng
        //     `for (i…) arrobjParamsTriple[i] = SqlUtils.ProtectInjection(...)`
        //   còn `Save` **KHÔNG có** bước lọc nào tương đương. ⚠️ `Save` đi qua `_dbMain.SaveData(DataTable)` nên có thể
        //   đã tham số hoá bên trong ⇒ **ghi cờ, KHÔNG kết luận là lỗ hổng**; nhưng **bất đối xứng thì là thật**.
        // 🔴🔴 **`ProtectInjection` ÁP SAI HẠT**: `arrobjParamsTriple` là bộ **BA** (cột, toán tử, giá trị), mà vòng lặp
        //   chạy `i < Length` trên **toàn mảng** ⇒ **tên cột và toán tử cũng bị "protect"**, không riêng giá trị.
        //   Lọc chuỗi thay cho `SqlParameter` — đúng khuôn cũ mà DMS.Sales đã thay bằng `StdStr`/`StdDate`.
        // 🔴🔴🔴 **KHỐI CHUẨN HOÁ `.Trim()` BỊ COMMENT TRỌN** trong `Save`: đoạn duyệt mọi cột `string` của mọi dòng
        //   `Added`/`Modified` để cắt khoảng trắng **đã bị tắt** ⇒ `"HTV "` ghi thẳng vào danh mục và **không khớp**
        //   `"HTV"` khi tra. Nối thẳng với họ "tra danh mục **bằng TÊN**" (#701 · #715 · #686): guard làm sạch nằm ở
        //   đây thì đã tắt, còn bên tra thì so **bằng**.
        // 🔴🔴🔴 **KHỐI `SpecialRecheck` BỊ COMMENT TRỌN** (`/* … */`): nó kiểm **trùng `SpecCode` đang hoạt động**
        //     `select t.SpecCode, Count(0) from Mst_CarPrice t where t.FlagActive = '1' group by t.SpecCode having Count(0) > 1`
        //   ⇒ **guard chống trùng giá xe ĐÃ TẮT** ⇒ có thể tồn tại **hai dòng giá cùng `SpecCode` cùng đang hiệu lực**,
        //     và mọi màn tra giá dùng `top 1` sẽ lấy **dòng bất kỳ** — nối thẳng với chuỗi #411/#415 đã gặp liên tục.
        // 🔴🔴 **GHI BẢNG DO CLIENT CHỈ ĐỊNH**: `_dbMain.SaveData(arrstrTableNamesCouple[i], dtRefine)` — **tên bảng**
        //   và **toàn bộ `DataSet`** đều do client gửi; client quyết định cột nào được ghi trong **22** bảng đó.
        // 🔴 **`strTableName.ToUpper()` ĐI THẲNG VÀO SQL** ⇒ phụ thuộc **collation** của CSDL: collation phân biệt hoa
        //   thường (CS) thì `SER_CUSTOMER` ≠ `Ser_Customer` ⇒ **mọi lời gọi hỏng**. Đúng nợ đã mở ở #681.
        // ⚪ **DƯƠNG TÍNH — `RollbackSafety` ở lối ra THÀNH CÔNG của `Get` là ĐÚNG**, không phải bệnh #710/#711:
        //   đây là hàm **chỉ đọc**, rollback để **không giữ khoá**. Khác hẳn `Email_Config_Delete` (#710) nơi transaction
        //   được mở cho một CSDL **không hề dùng tới**.
        // ⚪ **DƯƠNG TÍNH — `Save` KIỂM ĐỦ HAI VẾ**: vừa kiểm `DataSet` **có** bảng đó (`CommonSaveMasterData_TableNotFound`),
        //   vừa kiểm bảng **nằm trong whitelist** (`…_TableNotSupported`) — hai mã lỗi **tách bạch**, khác thói quen
        //   gộp-hai-nguyên-nhân-một-mã đã ghi ở #587/#712.
        // 📌 Quan sát phụ (hàm kế bên, chưa port): `myCommon_GetAbilityOfUser` (`:717`) kết bằng `return dt.Rows[0];`
        //   **không kiểm `Rows.Count`** ⇒ mã người dùng không tồn tại ⇒ IndexOutOfRange (họ #709/#711/#714).
        app.MapGet("/api/common/masterdata", async (AppDbContext db, ITenantContext t, string? tableName) =>
        {
            // Whitelist CHÉP NGUYÊN VĂN `myCommon_GetSupportedTable` — 22 tên đang sống.
            string[] supported = {
                "MST_AREA", "MST_CARPRICE", "MST_COLOR", "MST_DEALER", "MST_DEALERTYPE",
                "SER_MST_MODEL", "SER_MST_TRADEMARK", "SER_MST_CUSTOMERTYPE", "MST_PAYMENTTYPE",
                "MST_PORT", "MST_PORTTYPE", "MST_SALESORDERTYPE", "MST_STORAGE", "SER_MST_LOCATION",
                "SER_CUSTOMER", "SER_MST_SERVICE", "SER_MST_PART", "MST_SER_APPTYPE",
                "MST_STAFF", "MST_COMPARTMENT", "MST_PLATECOLOR",
            };
            // …và BA tên ĐÃ BỊ COMMENT trong nguồn — giữ lại để đo, KHÔNG cho phép.
            string[] commentedOut = { "MST_PARAM", "SYS_GROUP", "MAP_SG_SU" };

            var tn = (tableName ?? "").Trim().ToUpper();   // nguồn: strTableName.ToUpper()
            if (tn.Length == 0 || !supported.Contains(tn))
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.CommonGetMasterData_TableNameNotSupported", tableName = tn,
                    wasCommentedOutInSource = commentedOut.Contains(tn),
                    supportedCount = supported.Length,
                });

            // Ánh xạ sang DbSet Mini nào ĐÃ mô hình hoá; phần còn lại ghi nợ, không bịa.
            object? rows = tn switch
            {
                "SER_CUSTOMER" => await db.ServiceCustomers.Where(x => x.OrgId == t.OrgId).Take(500)
                    .Select(x => new { x.CusCode, x.CusName, x.DealerCode, x.Mobile, x.Email, x.FlagActive }).ToListAsync(),
                "SER_MST_CUSTOMERTYPE" => await db.CustomerTypes.Where(x => x.OrgId == t.OrgId).Take(500)
                    .Select(x => new { x.CusTypeCode, x.CusTypeName, x.DealerCode, x.FlagActive }).ToListAsync(),
                "MST_DEALER" => await db.Dealers.Where(x => x.OrgId == t.OrgId).Take(500)
                    .Select(x => new { x.DealerCode, x.DealerName, x.BUCode, x.ProvinceCode }).ToListAsync(),
                _ => null,
            };

            return Results.Ok(new
            {
                tableName = tn,
                modelled = rows is not null,
                rows,
                // ===== #718 =====
                serCustomerIsInsideTheMasterDataWhitelist = "Ser_Customer NAM TRONG DANH SACH master data — cung cho voi Mst_Color, Mst_Port… Nhung no KHONG PHAI DANH MUC: do la bang DU LIEU CA NHAN KHACH HANG (ten, dien thoai, email, ma so thue, SO TAI KHOAN NGAN HANG — dung bo 29 cot da doc o #715). Cong voi * (lay MOI cot) + bo loc do CLIENT tu dat + CUNG API cho phep GHI => mot endpoint duy nhat doc/ghi duoc toan bo khach hang. WHITELIST LA GUARD DUY NHAT dung giua",
                threeTablesWereCommentedOutOfWhitelist = "BA BANG TUNG NAM TRONG WHITELIST NAY BI COMMENT: //Mst_Param, //Sys_Group, //Map_SG_SU. Hai cai sau la BANG PHAN QUYEN (nhom he thong va anh xa nhom-nguoi dung) => dau vet cho thay API chung DA TUNG PHOI BANG PHAN QUYEN. Nay da dong — ghi lai vi no cho biet HUONG TIEN HOA cua guard (cung cach doc da dung o #716). KHONG KET LUAN thoi diem hay hau qua",
                getFiltersButSaveDoesNot = "#404 — HAI DUONG, HAI CHUAN LOC: Get CO vong for (i…) arrobjParamsTriple[i] = SqlUtils.ProtectInjection(...) con Save KHONG co buoc loc nao tuong duong. Save di qua _dbMain.SaveData(DataTable) nen CO THE da tham so hoa ben trong => GHI CO, KHONG KET LUAN la lo hong; nhung BAT DOI XUNG thi la THAT",
                protectInjectionAppliedAtWrongGranularity = "ProtectInjection AP SAI HAT: arrobjParamsTriple la bo BA (cot, toan tu, gia tri), ma vong lap chay i < Length tren TOAN MANG => TEN COT VA TOAN TU CUNG BI protect, khong rieng gia tri. Loc chuoi thay cho SqlParameter — dung khuon cu ma DMS.Sales da thay bang StdStr/StdDate",
                trimBlockIsCommentedOut = "KHOI CHUAN HOA .Trim() BI COMMENT TRON trong Save: doan duyet moi cot string cua moi dong Added/Modified de cat khoang trang DA BI TAT => HTV-co-dau-cach ghi thang vao danh muc va KHONG KHOP HTV khi tra. Noi thang voi ho tra-danh-muc-bang-TEN (#701, #715, #686): guard lam sach nam o day thi da tat, con ben tra thi so BANG",
                specialRecheckIsCommentedOut = "KHOI SpecialRecheck BI COMMENT TRON (/* … */): no kiem TRUNG SpecCode DANG HOAT DONG — select t.SpecCode, Count(0) from Mst_CarPrice t where t.FlagActive = 1 group by t.SpecCode having Count(0) > 1 => GUARD CHONG TRUNG GIA XE DA TAT => co the ton tai HAI DONG GIA cung SpecCode cung dang hieu luc, va moi man tra gia dung top 1 se lay DONG BAT KY — noi thang voi chuoi #411/#415",
                saveWritesTableChosenByClient = "GHI BANG DO CLIENT CHI DINH: _dbMain.SaveData(arrstrTableNamesCouple[i], dtRefine) — TEN BANG va TOAN BO DataSet deu do client gui; client quyet dinh cot nao duoc ghi trong 22 bang do",
                tableNameUpperCasedIntoSql = "strTableName.ToUpper() DI THANG VAO SQL => phu thuoc COLLATION cua CSDL: collation phan biet hoa thuong (CS) thi SER_CUSTOMER khac Ser_Customer => MOI LOI GOI HONG. Dung no da mo o #681",
                positiveRollbackOnSuccessIsCorrectHere = "DUONG TINH: RollbackSafety o loi ra THANH CONG cua Get la DUNG, khong phai benh #710/#711 — day la ham CHI DOC, rollback de KHONG GIU KHOA. Khac han Email_Config_Delete (#710) noi transaction duoc mo cho mot CSDL KHONG HE DUNG TOI",
                positiveSaveChecksBothSidesWithDistinctCodes = "DUONG TINH: Save KIEM DU HAI VE — vua kiem DataSet CO bang do (CommonSaveMasterData_TableNotFound), vua kiem bang NAM TRONG whitelist (…_TableNotSupported) — HAI MA LOI TACH BACH, khac thoi quen gop-hai-nguyen-nhan-mot-ma da ghi o #587/#712",
                sideObservation = "Quan sat phu (ham ke ben, chua port): myCommon_GetAbilityOfUser (:717) ket bang return dt.Rows[0]; KHONG kiem Rows.Count => ma nguoi dung khong ton tai => IndexOutOfRange (ho #709/#711/#714)",
                threeWsFilesTrap = "BAY #413 DANG FILE: thu muc WS co BA ban — WSCarSv.asmx.20210208.cs, …20210412.cs, va WSCarSv.asmx.cs. Hai ban co hau to ngay la DONG BANG; da doc BAN KHONG HAU TO (LIVE). O ban LIVE hai ham nam o :470/:549, khac han :427/:493 cua ban 2021 => doc nham la lech ca than ham",
                miniModelGap = "Mini moi mo hinh hoa 3/22 bang trong whitelist (SER_CUSTOMER, SER_MST_CUSTOMERTYPE, MST_DEALER); 19 bang con lai tra modelled=false. Va Mini KHONG port duong GHI chung (CommonSaveMasterData) vi no ghi bang tuy y do client chon — ghi NO co chu dich",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #716 CỔNG ĐỐI TÁC GHI XE `ProcessCarCreate` + `ProcessCarUpdate` =====
        // `BizCarSv.Car.cs` — `Create` :1738-1975 md5 `85d56f7b` · `Update` :1977-2123 md5 `afe5845c`
        // (**cả hai KHỚP máy 150, cùng offset**). → `POST /api/partner/cars`, `PUT /api/partner/cars/{carID}`.
        // Anh em của #715 trong cùng cổng đối tác; đối chiếu cặp create/update theo luật #404.
        //
        // 🔴🔴🔴 **#404 — HAI GUARD ĐỐI CỰC, VÀ PHẠM VI LỆCH NHAU**:
        //   · `Create` → `CheckExistPlateNo` (`BizCarSv.**Customer**.cs:185`) — ném **KHI TÌM THẤY**
        //     (`if (dtTable != null && dtTable.Rows.Count > 0) throw Ser_PlateNo_Exist`), tra theo **BỘ BA**
        //     `PlateNo` + **`DealerCode`** + `IsActive="1"`.
        //   · `Update` → `CheckExistCarID` (`BizCarSv.Car.cs:52`) — ném **KHI KHÔNG TÌM THẤY**
        //     (`if (dtCar == null || dtCar.Rows.Count == 0) throw Ser_CarID_NotFound`), tra theo **BỘ ĐÔI**
        //     `CarID` + `IsActive` — **KHÔNG có `DealerCode`**.
        //   ⇒ 🔴 **Đại lý A SỬA ĐƯỢC XE CỦA ĐẠI LÝ B** nếu biết `CarID`: khi tạo thì phạm vi đại lý được kiểm, khi sửa
        //     thì **không**. Cùng dạng "thao tác xuyên đại lý" của #711, nhưng đây **chính luật #404 lôi ra** — đọc
        //     riêng từng hàm thì cả hai đều "có guard".
        // ⚪⚪ **DƯƠNG TÍNH LỚN — KHUÔN "HAI BẢNG SONG SONG" CỦA #715 ĐÃ ĐƯỢC SỬA Ở ĐÂY, VÀ CÒN NGUYÊN BẢN CŨ ĐỂ ĐỐI CHIẾU**:
        //   `ProcessCarCreate` **không** dựng bảng thứ hai. Nó ghi Main, lấy khoá, rồi **ĐỌC LẠI chính dòng vừa ghi**
        //     `select t.* from Ser_Car t where t.CarId = @CarId` → `dtDB_Ser_Car_Main`
        //   và dùng **đúng DataTable đó** để `_dbWH.SaveData` và `_dbDealer.SaveData` ⇒ **không thể lệch cột**.
        //   🔴 Và ngay bên dưới, **toàn bộ khối `dt_Car_WH` kiểu #715 vẫn nằm đó nhưng ĐÃ BỊ COMMENT TRỌN**
        //     (`//dt_Car_WH.Rows[0]["CreatedDate"] = strTDate;` … `//_dbWH.SaveData("Ser_Car", dt_Car_WH);`).
        //   ⇒ **Bằng chứng trực tiếp**: khuôn hai-bảng-song-song là **bản CŨ**, đã được thay bằng đọc-lại ở `Ser_Car`
        //     **nhưng chưa áp cho `Ser_Customer`** (#715). ⇒ Nâng kết luận #715 từ *"rủi ro cấu trúc chưa hiện thực hoá"*
        //     lên **"nợ kỹ thuật đã có sẵn bản sửa ở hàm anh em, chỉ chưa áp"** — kiểm chứng được, không phải suy đoán.
        // 🔴🔴 **`@@Identity` — SITE THỨ BA** (#714 `Email_Config`, #715 `Ser_Customer`, đây `Ser_Car`):
        //     `string strSqlGetCarID = @"select @@Identity CarID;";`
        //     `string strCarID = _dbMain.ExecQuery(strSqlGetCarID).Tables[0].**Rows[0]**[0].ToString();`
        //   ⚠️ **KHÁC hai site kia ở một điểm quan trọng**: câu này **không có `where`** nên **luôn trả đúng một dòng**
        //     ⇒ `Rows[0]` ở đây **an toàn**; chỉ **GIÁ TRỊ** mới sai khi có trigger. Ở #714/#715 câu có `where` nên
        //     giá trị sai kéo theo **0 dòng** rồi `Rows[0]` ném ngoại lệ. ⇒ Cùng một lỗi gốc, **hai mức hậu quả**.
        //   🔴 Nhưng hậu quả **giá trị sai** ở đây vẫn nặng: `strCarID` được dùng làm khoá để **đọc lại dòng vừa ghi**
        //     ⇒ trigger làm lệch `@@Identity` ⇒ `dtDB_Ser_Car_Main` **rỗng** ⇒ `_dbWH.SaveData` ghi **0 dòng**, im lặng
        //     ⇒ xe **có ở Main, KHÔNG có ở WH/Dealer** — đúng hậu quả đã mô tả ở #715, chỉ khác đường tới.
        // 🔴 **`IsActive` VIẾT HAI KIỂU TRONG HAI GUARD ANH EM**: `CheckExistPlateNo` dùng chuỗi **`"1"` gõ thẳng**,
        //   `CheckExistCarID` dùng **hằng `TConst.Flag.Active`** (bằng đúng `"1"`). Lặp lại quan sát ở #715.
        // 🔴 **CHỐNG TRÙNG BIỂN SỐ CHỈ ÁP CHO XE CÒN HOẠT ĐỘNG**: guard lọc `IsActive="1"` ⇒ xe **đã vô hiệu hoá** vẫn
        //   giữ biển số nhưng **không chặn** tạo mới ⇒ bảng có thể chứa **hai xe cùng biển số** (một active, một không).
        //   Có thể là chủ ý (tái sử dụng biển) — **không kết luận**, trả cờ.
        // ⚪ **DƯƠNG TÍNH — cả hai guard ĐỀU kiểm `Rows.Count`** rồi mới dùng ⇒ không có `Rows[0]` trần như #709/#711/#714.
        // §12 GAP đã vá: `ServiceCar` **thiếu bốn cột nhật ký** `CreatedDate`/`CreatedBy`/`LogLUDateTime`/`LogLUBy`
        //   — **đúng bốn cột** vừa vá cho `ServiceCustomer` ở #715 ⇒ thiếu sót **có hệ thống**, không phải lẻ tẻ.
        // §12 ánh xạ tên: nguồn `ModelID` → Mini `ModelCode`; `TradeMarkCode` → `TradeMark`; `IsActive` → `FlagActive`.
        app.MapPost("/api/partner/cars", async (PartnerCarDto dto, AppDbContext db, ITenantContext t) =>
        {
            const string FlagActiveValue = "1";      // TConst.Flag.Active
            var dlr = (dto.DealerCode ?? "").Trim();
            var plate = (dto.PlateNo ?? "").Trim();

            // === CheckExistPlateNo — ném KHI TÌM THẤY; tra theo BỘ BA (PlateNo + DealerCode + IsActive) ===
            var dup = await db.ServiceCars.Where(x => x.OrgId == t.OrgId && x.PlateNo == plate
                    && x.DealerCode == dlr && x.FlagActive == FlagActiveValue)
                .OrderBy(x => x.Id).FirstOrDefaultAsync();      // nguồn `top 1 *` KHÔNG ORDER BY
            if (dup is not null)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_PlateNo_Exist", plateNo = plate, dealerCode = dlr });
            // FrameNo là cột bắt buộc: nguồn (ProcessCarCreate) gán thẳng, DB từ chối ⇒ trả lỗi chung `Ser_Car_Create`.
            // Trước đây thiếu FrameNo ⇒ crash 500 (NOT NULL ServiceCars.FrameNo).
            if (string.IsNullOrEmpty(dto.FrameNo))
                return Results.BadRequest(new { error = "ErrCarSv.Ser_Car_Create", message = "Thiếu số khung (FrameNo).", plateNo = plate, dealerCode = dlr });

            var stamp = DateTime.Now;
            string? OrNull(string? v) => string.IsNullOrEmpty(v) ? null : v;
            var row = new ServiceCar
            {
                OrgId = t.OrgId, DealerCode = dlr, PlateNo = plate, CusID = OrNull(dto.CusID),
                FrameNo = OrNull(dto.FrameNo), EngineNo = OrNull(dto.EngineNo), ColorCode = OrNull(dto.ColorCode),
                ModelCode = OrNull(dto.ModelID), TradeMark = OrNull(dto.TradeMarkCode),
                ProductYear = int.TryParse(dto.ProductYear, out var py) ? py : null,
                CurrentKm = decimal.TryParse(dto.CurrentKm, out var ckm) ? ckm : 0m,
                InsNo = OrNull(dto.InsNo), InsContractNo = OrNull(dto.InsContractNo),
                SalesCarID = OrNull(dto.SalesCarID), Note = OrNull(dto.Note),
                FlagActive = FlagActiveValue,
                CreatedDate = stamp, CreatedBy = dto.PartnerUserCode,
                LogLUDateTime = stamp, LogLUBy = dto.PartnerUserCode,
            };
            // Ba cot ngay nay Mini luu dang CHUOI (dung nhu nguon) — giu nguyen van, khong ep kieu.
            row.DateBuyCar = string.IsNullOrEmpty(dto.DateBuyCar) ? null : dto.DateBuyCar;
            row.InsStartDate = string.IsNullOrEmpty(dto.InsStartDate) ? null : dto.InsStartDate;
            row.InsFinishedDate = string.IsNullOrEmpty(dto.InsFinishedDate) ? null : dto.InsFinishedDate;
            if (!string.IsNullOrWhiteSpace(dto.WarrantyRegistrationDate) && DateTime.TryParse(dto.WarrantyRegistrationDate, out var wrd)) row.WarrantyRegistrationDate = wrd;
            db.ServiceCars.Add(row);
            await db.SaveChangesAsync();
            if (string.IsNullOrWhiteSpace(row.CarID)) { row.CarID = row.Id.ToString(); await db.SaveChangesAsync(); }

            return Results.Ok(new
            {
                row.Id, row.CarID, row.PlateNo, row.DealerCode, row.FlagActive, row.CreatedDate,
                // ===== #716 =====
                twoOppositeGuardsWithMismatchedScope = "#404 — HAI GUARD DOI CUC, VA PHAM VI LECH NHAU: Create -> CheckExistPlateNo (BizCarSv.Customer.cs:185) nem KHI TIM THAY (Rows.Count > 0 -> Ser_PlateNo_Exist), tra theo BO BA PlateNo + DealerCode + IsActive=1; Update -> CheckExistCarID (BizCarSv.Car.cs:52) nem KHI KHONG TIM THAY (Rows.Count == 0 -> Ser_CarID_NotFound), tra theo BO DOI CarID + IsActive, KHONG CO DealerCode => DAI LY A SUA DUOC XE CUA DAI LY B neu biet CarID: khi tao thi pham vi dai ly duoc kiem, khi sua thi KHONG. Cung dang thao-tac-xuyen-dai-ly cua #711, nhung day CHINH LUAT #404 LOI RA — doc rieng tung ham thi ca hai deu co guard",
                parallelTableFormWasFixedHereButNotInCustomer = "DUONG TINH LON — KHUON HAI BANG SONG SONG CUA #715 DA DUOC SUA O DAY, VA CON NGUYEN BAN CU DE DOI CHIEU: ProcessCarCreate KHONG dung bang thu hai. No ghi Main, lay khoa, roi DOC LAI chinh dong vua ghi (select t.* from Ser_Car t where t.CarId = @CarId -> dtDB_Ser_Car_Main) va dung DUNG DataTable do de _dbWH.SaveData va _dbDealer.SaveData => KHONG THE LECH COT. Va ngay ben duoi, TOAN BO khoi dt_Car_WH kieu #715 van nam do nhung DA BI COMMENT TRON => BANG CHUNG TRUC TIEP: khuon hai-bang-song-song la BAN CU, da duoc thay bang doc-lai o Ser_Car NHUNG CHUA AP CHO Ser_Customer (#715). Nang ket luan #715 tu rui-ro-cau-truc-chua-hien-thuc-hoa len NO KY THUAT DA CO SAN BAN SUA O HAM ANH EM, CHI CHUA AP",
                atAtIdentityThirdSiteButDifferentSeverity = "@@Identity — SITE THU BA (#714 Email_Config, #715 Ser_Customer, day Ser_Car): select @@Identity CarID; roi .Tables[0].Rows[0][0].ToString(). KHAC hai site kia o mot diem quan trong: cau nay KHONG CO where nen LUON tra dung mot dong => Rows[0] o day AN TOAN; chi GIA TRI moi sai khi co trigger. O #714/#715 cau co where nen gia tri sai keo theo 0 DONG roi Rows[0] nem ngoai le => cung mot loi goc, HAI MUC HAU QUA. Nhung hau qua gia-tri-sai o day van nang: strCarID duoc dung lam khoa de DOC LAI dong vua ghi => trigger lam lech @@Identity => dtDB_Ser_Car_Main RONG => _dbWH.SaveData ghi 0 dong, im lang => xe CO o Main, KHONG co o WH/Dealer",
                isActiveWrittenTwoWaysInSiblingGuards = "IsActive VIET HAI KIEU TRONG HAI GUARD ANH EM: CheckExistPlateNo dung chuoi 1 GO THANG, CheckExistCarID dung HANG TConst.Flag.Active (bang dung 1). Lap lai quan sat o #715",
                duplicatePlateGuardOnlyCoversActiveCars = "CHONG TRUNG BIEN SO CHI AP CHO XE CON HOAT DONG: guard loc IsActive=1 => xe DA VO HIEU HOA van giu bien so nhung KHONG CHAN tao moi => bang co the chua HAI XE CUNG BIEN SO (mot active, mot khong). Co the la chu y (tai su dung bien) — KHONG KET LUAN, tra co",
                positiveBothGuardsCheckRowsCount = "DUONG TINH: ca hai guard DEU kiem Rows.Count roi moi dung => khong co Rows[0] tran nhu #709/#711/#714",
                gapSameFourAuditColumns = "§12 GAP da va: ServiceCar THIEU BON COT NHAT KY CreatedDate/CreatedBy/LogLUDateTime/LogLUBy — DUNG BON COT vua va cho ServiceCustomer o #715 => thieu sot CO HE THONG, khong phai le te",
                columnNameMapping = "§12 anh xa ten: nguon ModelID -> Mini ModelCode; TradeMarkCode -> TradeMark; IsActive -> FlagActive",
            });
        }).RequireAuthorization();


        // #716 `ProcessCarUpdate` (:1977). Guard `CheckExistCarID` KHÔNG có `DealerCode` ⇒ sửa được xe đại lý khác.
        app.MapPut("/api/partner/cars/{carID}", async (string carID, PartnerCarDto dto, AppDbContext db, ITenantContext t) =>
        {
            var key = (carID ?? "").Trim();
            // 1:1 với nguồn: KHÔNG lọc theo DealerCode (đó chính là lỗ hổng phạm vi ở trên).
            var row = await db.ServiceCars.Where(x => x.OrgId == t.OrgId && x.CarID == key && x.FlagActive == "1")
                .OrderBy(x => x.Id).FirstOrDefaultAsync();
            if (row is null) return Results.BadRequest(new { error = "ErrCarSv.Ser_CarID_NotFound", carID = key });

            var callerDealer = (dto.DealerCode ?? "").Trim();
            var crossDealerEdit = !string.IsNullOrEmpty(callerDealer) && row.DealerCode != callerDealer;

            string? OrNull(string? v) => string.IsNullOrEmpty(v) ? null : v;
            var stamp = DateTime.Now;
            if (!string.IsNullOrEmpty(callerDealer)) row.DealerCode = callerDealer;
            row.PlateNo = (dto.PlateNo ?? row.PlateNo)?.Trim();
            // Nguồn `ProcessCarUpdate` (BizCarSv.Car.cs) gán `FrameNo = strFrameNo` VÔ ĐIỀU KIỆN (rỗng vẫn ghi ""). Cột FrameNo của Mini là NOT NULL
            // nên dùng "" thay vì null (trước đây OrNull ⇒ NULL ⇒ crash 500 khi client không gửi FrameNo).
            row.CusID = OrNull(dto.CusID); row.FrameNo = dto.FrameNo ?? ""; row.EngineNo = OrNull(dto.EngineNo);
            row.ColorCode = OrNull(dto.ColorCode); row.ModelCode = OrNull(dto.ModelID);
            row.TradeMark = OrNull(dto.TradeMarkCode); row.ProductYear = int.TryParse(dto.ProductYear, out var py2) ? py2 : row.ProductYear;
            row.CurrentKm = decimal.TryParse(dto.CurrentKm, out var ckm2) ? ckm2 : row.CurrentKm; row.InsNo = OrNull(dto.InsNo);
            row.InsContractNo = OrNull(dto.InsContractNo); row.Note = OrNull(dto.Note);
            row.LogLUDateTime = stamp; row.LogLUBy = dto.PartnerUserCode;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.CarID, row.PlateNo, row.DealerCode, row.LogLUDateTime, updated = true,
                crossDealerEdit,
                crossDealerEditIsPossibleBecauseGuardLacksDealerScope = "CheckExistCarID tra theo CarID + IsActive, KHONG co DealerCode => loi goi tu dai ly khac VAN SUA DUOC. Da do bang co crossDealerEdit",
                sourceHasNoOrderBy = true,
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #715 CỔNG ĐỐI TÁC GHI KHÁCH HÀNG `ProcessCustomerCreate` + `ProcessCustomerUpdate` =====
        // `BizCarSv.Customer.cs` — `Create` :9058-9537 md5 `b5f823df` · `Update` :9539-9849 md5 `44dbe354`
        // (**cả hai KHỚP máy 150, cùng offset**). → `POST /api/partner/customers`, `PUT /api/partner/customers/{cusID}`.
        // Đối chiếu cặp create/update theo luật #404.
        //
        // 🔴🔴🔴 **`@@Identity` — SITE THỨ HAI, VÀ HẬU QUẢ NẶNG HƠN #714**:
        //     `declare @ID int  select @ID = **@@Identity**  select cus.* from Ser_Customer cus where cus.CusID = @ID`
        //   Ở #714 giá trị đó chỉ dùng để **trả về**; ở đây nó là **khoá để ghi tiếp sang hai CSDL khác**:
        //     `dt_Ser_Customer_WH.Rows[0]["CusID"] = dsGetData.Tables[0].**Rows[0]**["CusID"];`
        //   ⇒ `@@IDENTITY` sai (identity sinh trong **trigger** trên bảng khác) ⇒ `select` **0 dòng** ⇒ **IndexOutOfRange**
        //     **sau khi `_dbMain.SaveData` đã ghi** ⇒ khách hàng **có ở Main, KHÔNG có ở WH và Dealer**, im lặng về sau.
        //   📌 Phải là `SCOPE_IDENTITY()`. Hai site độc lập cùng khuôn (#714 `Email_Config`, đây `Ser_Customer`)
        //     ⇒ **thói quen của cả tầng biz**, không phải sơ suất lẻ.
        // 🔴🔴🔴 **HAI BẢNG DỮ LIỆU SONG SONG, GÁN TỪNG CỘT HAI LẦN BẰNG TAY**: `dt_Ser_Customer` (cho `_dbMain`) và
        //   `dt_Ser_Customer_WH` (cho `_dbWH` **và** `_dbDealer`) được dựng **riêng biệt**, mỗi cột viết lại một lần nữa.
        //   ⇒ Thêm/sửa một cột mà quên một bên ⇒ **lệch dữ liệu giữa ba CSDL, im lặng**.
        //   ⚪ **ĐÃ ĐẾM ĐỂ KIỂM CHỨNG, KHÔNG SUY ĐOÁN**: `dt_Ser_Customer` gán **29** cột, `dt_Ser_Customer_WH` gán **30**,
        //     chênh **đúng một** cột `CusID` (bản Main để identity tự sinh). **Hiện KHÔNG lệch** ⇒ rủi ro **cấu trúc**
        //     là thật nhưng **chưa hiện thực hoá**. Ghi đúng mức đó, không hơn.
        //   ⚪ `IsActive` được gán **`true` (bool)** ở **cả hai** bảng ⇒ nhất quán, không phải chỗ lệch kiểu.
        // 🔴🔴 **`_Update` ĐỌC `_dbDealer` NHƯNG GHI CẢ BA CSDL** (dạng **guard-DB ≠ write-DB** của #704):
        //     `GetTableContents(**_dbDealer**, "Ser_Customer", **"top 1 *"**, "", "CusID", "=", strCusID)`
        //   rồi `_dbMain.SaveData` · `_dbWH.SaveData` · `if (!bIsWSMain) _dbDealer.SaveData`.
        //   ⇒ Khách chỉ có ở Main mà không có ở DB đại lý ⇒ **`Rows[0]` ném IndexOutOfRange** (không kiểm `Rows.Count`).
        //   🔴 Và `"top 1 *"` **không `ORDER BY`** — khuôn y hệt #711/#714.
        // ⚪ **DƯƠNG TÍNH — #404: `#region // Check` CỦA HAI HÀM GIỐNG HỆT NHAU**, đã diff trọn: chỉ khác **dấu hai chấm**
        //   trong tên region (`// Check:` vs `// Check`). Không có lệch guard. **Đối lập với #712** nơi hai guard khác
        //   nhau **đúng chỗ đáng khác**.
        // ⚪ **DƯƠNG TÍNH — `Rows[0]` SAU `CheckExistCusType` LÀ AN TOÀN**: mở hàm phụ (`BizCarSv.Customer.cs:331`) thì
        //   nó **CÓ** kiểm `if (dtCustomerType == null || dtCustomerType.Rows.Count == 0) throw`
        //   `Ser_MST_CustomerType_NotFound`. ⇒ Khác hẳn #701, nơi cùng một phép tra danh mục loại khách **không** có
        //   guard. **Hai đường tới cùng một danh mục, một có lưới an toàn, một không.**
        // 🔴 **HẰNG ≠ GIÁ TRỊ (đã mở định nghĩa)**: `Constants.Ser_CusPersonType.CusTypeNormal` = **`"KHACHLE"`**
        //   (`TERP.Constants/Const.Main.cs:335`); `TConst.Flag.Active` = **`"1"`** (`:28`).
        //   📌 **NỐI THẲNG VỚI #701/#708**: `"KHACHLE"` chính là **giá trị nội bộ chuẩn** của loại khách — nó là hằng có
        //     tên trong `TERP.Constants`, còn `'CANHAN'`/`'TOCHUC'` mà #708 phát ra Veloca **không** phải hằng nào cả,
        //     chỉ là chuỗi gõ thẳng trong SQL. ⇒ Kết luận vòng đời rõ hơn: `KHACHLE` = **mã hệ CarSv**, `CANHAN`/`TOCHUC`
        //     = **từ vựng phía Veloca**; #701 comment mất hai nhánh dịch nên chiều VÀO không quy đổi ngược được.
        // 🔴 **`IsActive` TRA BẰNG CHUỖI `"1"` GÕ THẲNG** trong `CheckExistCusType`, dù hằng `TConst.Flag.Active` **có
        //   sẵn** và bằng đúng `"1"` ⇒ không nhất quán trong chính hàm dùng hằng ở chỗ khác.
        // 🔴 **`CheckExistCusType` TRA DANH MỤC BẰNG `CusTypeName`, KHÔNG BẰNG MÃ** (cùng bệnh #701/#686), và cũng dùng
        //   `"top 1 *"` **không `ORDER BY`** — ba điều kiện bằng (`CusTypeName`+`DealerCode`+`IsActive`) vẫn **không bảo
        //   đảm duy nhất**.
        // 🔴 **NHÁNH `if` RỖNG**: `if (!strIsNormal.Equals(TConst.Flag.Active)) { }` — thân trống, mọi việc ở `else`.
        //   Vô hại về hành vi, nhưng che mất ý định (đáng lẽ viết guard thuận).
        // §12 GAP đã vá: `ServiceCustomer` **thiếu bốn cột nhật ký** mà nguồn ghi ở **cả hai** bảng song song —
        //   `CreatedDate` · `CreatedBy` · `LogLUDateTime` · `LogLUBy` ⇒ thêm đủ bốn chỗ.
        app.MapPost("/api/partner/customers", async (PartnerCustomerDto dto, AppDbContext db, ITenantContext t) =>
        {
            const string CusTypeNormal = "KHACHLE";      // Constants.Ser_CusPersonType.CusTypeNormal
            const string FlagActive = "1";               // TConst.Flag.Active
            var dlr = (dto.DealerCode ?? "").Trim();

            // === #region // Check: — CheckExistCusType, có guard Rows.Count == 0 (khác #701) ===
            string? cusTypeId = dto.CusTypeID;
            if (string.Equals(dto.IsNormal, FlagActive))
            {
                var ct = await db.CustomerTypes
                    .Where(x => x.OrgId == t.OrgId && x.CusTypeName == CusTypeNormal
                             && x.DealerCode == dlr && x.FlagActive == "1")
                    .OrderBy(x => x.Id).FirstOrDefaultAsync();      // nguồn `top 1 *` KHÔNG ORDER BY
                if (ct is null)
                    return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_CustomerType_NotFound",
                        cusTypeName = CusTypeNormal, dealerCode = dlr });
                cusTypeId = ct.CusTypeCode;
            }

            var stamp = DateTime.Now;      // nguồn: strTDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
            string? OrNull(string? v) => string.IsNullOrEmpty(v) ? null : v;
            var row = new ServiceCustomer
            {
                OrgId = t.OrgId, DealerCode = dlr, CusName = dto.CusName ?? "", CusTypeID = cusTypeId,
                Sex = OrNull(dto.Sex), Address = OrNull(dto.Address), Tel = OrNull(dto.Tel),
                Mobile = OrNull(dto.Mobile), Fax = OrNull(dto.Fax), Email = OrNull(dto.Email),
                TaxCode = OrNull(dto.TaxCode), Bank = OrNull(dto.Bank), BankAccountNo = OrNull(dto.BankAccountNo),
                Website = OrNull(dto.Website), Note = OrNull(dto.Note), OrgTypeID = OrNull(dto.OrgTypeID),
                ContName = OrNull(dto.ContName), ContSex = OrNull(dto.ContSex), ContTel = OrNull(dto.ContTel),
                ContMobile = OrNull(dto.ContMobile), ContFax = OrNull(dto.ContFax), ContEmail = OrNull(dto.ContEmail),
                ContAddress = OrNull(dto.ContAddress), IsContact = OrNull(dto.IsContact),
                FlagActive = "1",                         // nguồn gán IsActive = true ở CẢ HAI bảng song song
                CreatedDate = stamp, CreatedBy = dto.PartnerUserCode,
                LogLUDateTime = stamp, LogLUBy = dto.PartnerUserCode,
            };
            if (!string.IsNullOrWhiteSpace(dto.DOB) && DateTime.TryParse(dto.DOB, out var dob)) row.DOB = dob;
            db.ServiceCustomers.Add(row);
            await db.SaveChangesAsync();
            if (string.IsNullOrWhiteSpace(row.CusCode)) { row.CusCode = row.Id.ToString(); await db.SaveChangesAsync(); }

            return Results.Ok(new
            {
                row.Id, row.CusCode, row.CusName, row.DealerCode, row.CusTypeID, row.FlagActive,
                row.CreatedDate, row.CreatedBy,
                // ===== #715 =====
                atAtIdentitySecondSiteWorseConsequence = "@@Identity — SITE THU HAI, VA HAU QUA NANG HON #714: declare @ID int; select @ID = @@Identity; select cus.* from Ser_Customer cus where cus.CusID = @ID. O #714 gia tri do chi dung de TRA VE; o day no la KHOA DE GHI TIEP sang hai CSDL khac: dt_Ser_Customer_WH.Rows[0][CusID] = dsGetData.Tables[0].Rows[0][CusID]. => @@IDENTITY sai (identity sinh trong TRIGGER tren bang khac) => select 0 DONG => IndexOutOfRange SAU KHI _dbMain.SaveData DA GHI => khach hang CO o Main, KHONG co o WH va Dealer, im lang ve sau. Phai la SCOPE_IDENTITY(). Hai site doc lap cung khuon (#714 Email_Config, day Ser_Customer) => THOI QUEN CUA CA TANG BIZ, khong phai so suat le",
                twoParallelTablesEachColumnAssignedTwice = "HAI BANG DU LIEU SONG SONG, GAN TUNG COT HAI LAN BANG TAY: dt_Ser_Customer (cho _dbMain) va dt_Ser_Customer_WH (cho _dbWH VA _dbDealer) duoc dung RIENG BIET, moi cot viet lai mot lan nua => them/sua mot cot ma quen mot ben => LECH DU LIEU GIUA BA CSDL, IM LANG",
                countedColumnsNoDivergenceYet = "DA DEM DE KIEM CHUNG, KHONG SUY DOAN: dt_Ser_Customer gan 29 cot, dt_Ser_Customer_WH gan 30, chenh DUNG MOT cot CusID (ban Main de identity tu sinh). HIEN KHONG LECH => rui ro CAU TRUC la that nhung CHUA HIEN THUC HOA. Ghi dung muc do, khong hon. IsActive duoc gan true (bool) o CA HAI bang => nhat quan",
                constantsOpenedAndValuesRecorded = "HANG KHAC GIA TRI (da mo dinh nghia): Constants.Ser_CusPersonType.CusTypeNormal = KHACHLE (TERP.Constants/Const.Main.cs:335); TConst.Flag.Active = 1 (:28). NOI THANG VOI #701/#708: KHACHLE chinh la GIA TRI NOI BO CHUAN cua loai khach — no la HANG CO TEN trong TERP.Constants, con CANHAN/TOCHUC ma #708 phat ra Veloca KHONG phai hang nao ca, chi la chuoi go thang trong SQL => vong doi ro hon: KHACHLE = MA HE CarSv, CANHAN/TOCHUC = TU VUNG PHIA VELOCA; #701 comment mat hai nhanh dich nen chieu VAO khong quy doi nguoc duoc",
                positiveCheckRegionsAreIdentical = "DUONG TINH #404: #region // Check CUA HAI HAM GIONG HET NHAU, da diff tron: chi khac DAU HAI CHAM trong ten region (// Check: vs // Check). Khong co lech guard. DOI LAP voi #712 noi hai guard khac nhau DUNG CHO DANG KHAC",
                positiveCheckExistCusTypeDoesGuard = "DUONG TINH: Rows[0] SAU CheckExistCusType LA AN TOAN — mo ham phu (BizCarSv.Customer.cs:331) thi no CO kiem if (dtCustomerType == null || dtCustomerType.Rows.Count == 0) throw Ser_MST_CustomerType_NotFound. Khac han #701, noi cung mot phep tra danh muc loai khach KHONG co guard. HAI DUONG TOI CUNG MOT DANH MUC, MOT CO LUOI AN TOAN, MOT KHONG",
                isActiveComparedWithBareStringNotConstant = "IsActive TRA BANG CHUOI 1 GO THANG trong CheckExistCusType, du hang TConst.Flag.Active CO SAN va bang dung 1 => khong nhat quan trong chinh ham dung hang o cho khac",
                catalogueLookedUpByNameNotCode = "CheckExistCusType TRA DANH MUC BANG CusTypeName, KHONG BANG MA (cung benh #701/#686), va cung dung top 1 * KHONG ORDER BY — ba dieu kien bang (CusTypeName + DealerCode + IsActive) van KHONG BAO DAM DUY NHAT",
                emptyIfBranch = "NHANH if RONG: if (!strIsNormal.Equals(TConst.Flag.Active)) { } — than trong, moi viec o else. Vo hai ve hanh vi, nhung che mat y dinh",
                gapFourAuditColumnsWereMissing = "§12 GAP da va: ServiceCustomer THIEU BON COT NHAT KY ma nguon ghi o CA HAI bang song song — CreatedDate, CreatedBy, LogLUDateTime, LogLUBy => them du bon cho",
            });
        }).RequireAuthorization();


        // #715 `ProcessCustomerUpdate` (:9539). Đọc `_dbDealer` (`top 1 *`, không `ORDER BY`) nhưng ghi CẢ BA CSDL.
        app.MapPut("/api/partner/customers/{cusID}", async (string cusID, PartnerCustomerDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var key = (cusID ?? "").Trim();
            var row = await db.ServiceCustomers.Where(x => x.OrgId == t.OrgId && x.CusCode == key)
                .OrderBy(x => x.Id).FirstOrDefaultAsync();
            if (row is null)
                return Results.BadRequest(new
                {
                    error = "CUSID_NOT_FOUND", cusID = key,
                    sourceReadsDealerDbButWritesAllThree = "_Update DOC _dbDealer NHUNG GHI CA BA CSDL (dang guard-DB KHAC write-DB cua #704): GetTableContents(_dbDealer, Ser_Customer, top 1 *, '', CusID, =, strCusID) roi _dbMain.SaveData, _dbWH.SaveData, if (!bIsWSMain) _dbDealer.SaveData => khach chi co o Main ma khong co o DB dai ly => Rows[0] nem IndexOutOfRange (khong kiem Rows.Count). Va top 1 * KHONG ORDER BY — khuon y het #711/#714",
                });

            string? OrNull(string? v) => string.IsNullOrEmpty(v) ? null : v;
            var stamp = DateTime.Now;
            row.DealerCode = (dto.DealerCode ?? "").Trim(); row.CusName = dto.CusName ?? "";
            row.Sex = OrNull(dto.Sex); row.Address = OrNull(dto.Address); row.Tel = OrNull(dto.Tel);
            row.Mobile = OrNull(dto.Mobile); row.Fax = OrNull(dto.Fax); row.Email = OrNull(dto.Email);
            row.TaxCode = OrNull(dto.TaxCode); row.Bank = OrNull(dto.Bank); row.BankAccountNo = OrNull(dto.BankAccountNo);
            row.Website = OrNull(dto.Website); row.Note = OrNull(dto.Note); row.OrgTypeID = OrNull(dto.OrgTypeID);
            row.ContName = OrNull(dto.ContName); row.ContSex = OrNull(dto.ContSex); row.ContTel = OrNull(dto.ContTel);
            row.ContMobile = OrNull(dto.ContMobile); row.ContFax = OrNull(dto.ContFax);
            row.ContEmail = OrNull(dto.ContEmail); row.ContAddress = OrNull(dto.ContAddress);
            row.IsContact = OrNull(dto.IsContact);
            // 🔴 `_Update` NHẬN THÊM tham số `strIsActive` mà `_Create` KHÔNG có (#404).
            if (!string.IsNullOrWhiteSpace(dto.IsActive)) row.FlagActive = dto.IsActive!.Trim();
            row.LogLUDateTime = stamp; row.LogLUBy = dto.PartnerUserCode;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.CusCode, row.CusName, row.DealerCode, row.FlagActive, row.LogLUDateTime, updated = true,
                sourceHasNoOrderBy = true,
                updateTakesIsActiveCreateDoesNot = "#404: _Update nhan THEM tham so strIsActive ma _Create KHONG co => tao thi luon IsActive = true (go cung), chi sua moi doi duoc trang thai hoat dong",
            });
        }).RequireAuthorization();
    }
}

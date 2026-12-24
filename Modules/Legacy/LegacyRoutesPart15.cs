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
    internal static void MapLegacyPart15(this WebApplication app)
    {

        // ===== 🔴🔴🔴 #783 `Ser_MST_ROWarrantyWork_Update` vs `_Update_Dealer` — TÊN NÓI MỘT ĐẰNG, BẢNG GHI MỘT NẺO =====
        // `BizCarSv.AssignmentOfWork.cs`: `_Update` `:4806-5285` md5 `8ac5b066` (**433 dòng**, `Raise` = 2) ·
        // `_Update_Dealer` `:4649-4805` md5 `a0c54a02` (**143 dòng**, `Raise` = **0**). #… đã port cặp `_Save`/`_Save_Dealer`.
        // Hai bản còn khác cả **chữ ký**: bản CmCenter nhận `object[] arrobjDSData`, bản Dealer nhận `DataSet` trực tiếp.
        //
        // 🔴🔴🔴 **`_Update_Dealer` KHÔNG CẬP NHẬT `Ser_MST_ROWarrantyWork` — NÓ CẬP NHẬT `Ser_MST_Service`**
        //   Toàn bộ phần ghi của nó là một câu:
        //     `update t set t.SerName = f.ROWWorkName, t.Cost = f.RatePrice, t.Price = f.Price, t.VAT = f.VAT,`
        //     `             t.Note = f.Remark, t.IsActive = f.FlagActive, t.LogLUDateTime = …, t.LogLUBy = …`
        //     `from **Ser_MST_Service** t inner join #input_Ser_MST_ROWarrantyWork f **on t.SerCode = f.ROWWorkCode**;`
        //   ⇒ Tên hàm hứa "cập nhật **công bảo hành** ở đại lý"; việc thật là **đồng bộ công bảo hành xuống danh mục
        //     DỊCH VỤ của đại lý**, khớp theo `SerCode = ROWWorkCode`. Bảng `Ser_MST_ROWarrantyWork` **không bị đụng tới**.
        //   ⇒ Cùng họ #751 (`SerGetToCCare`) và #781 (`SmsAccountPassword_ResetCache`): **tên hàm mô tả sai việc thật**.
        //     Ở đây hệ quả là người bảo trì tìm nguyên nhân "giá dịch vụ ở đại lý tự đổi" sẽ **không nghĩ tới hàm này**.
        //
        // ⚪⚪ **KIỂM TRA ÂM TÍNH — "TỪ VỰNG LẠ" Ở ĐÂY KHÔNG PHẢI DẤU HIỆU CHÉP KHỐI**
        //   Tham số tên `ds_Ser_Mst_Service`, biến `dt_Ser_Mst_Service_Input`, nhãn SQL `---- Ser_MST_Service:` — trong một
        //   hàm mang tên `…ROWarrantyWork…` ⇒ phản xạ đầu tiên (luật "từ vựng lạ = khối chép từ hàm khác") là báo chép nhầm.
        //   Nhưng đọc câu `update` thì **bảng đích ĐÚNG là `Ser_MST_Service`** ⇒ **từ vựng khớp với việc hàm làm**;
        //   thứ sai lệch là **TÊN HÀM**, không phải thân hàm. ⇒ Rút lại nghi ngờ, và ghi lại để lượt sau không báo trùng.
        //   📌 Bài học: "từ vựng lạ" chỉ là **dấu hiệu**; phải xác định **bảng đích thật** rồi mới kết luận bên nào lạ —
        //     thân hàm hay cái tên.
        //
        // 🔴🔴 **`_Update_Dealer` KHÔNG CÓ GUARD NÀO** (đếm ba nguồn #747+#760: `Raise` = 0 · `this.Check*` = 0 ·
        //   `my*_Check*` = 0), trong khi bản CmCenter có **hai**: `…_Ser_MST_ROWarrantyWorkTblNotFound` và `…TblInvalid`.
        //   ⇒ Bên đại lý: `ds_Ser_Mst_Service.Tables["**Ser_MST_ROWarrantyWork_Input**"]` **không kiểm null** — và lưu ý
        //     tên bảng đầu vào (`…_Input`) **khác** tên tham số lẫn tên hàm ⇒ client gửi sai tên bảng là **NullReference**.
        // 🔴 **`inner join` ⇒ CÔNG BẢO HÀNH CHƯA CÓ DỊCH VỤ TƯƠNG ỨNG THÌ BỎ IM LẶNG**: không `insert`, không báo lỗi,
        //   không đếm dòng khớp. Đại lý mới (chưa có mã dịch vụ) đồng bộ xong vẫn **không có gì thay đổi**.
        // 🔴 **NHÃN REGION SAI**: `#region //// SaveTemp Ser_MST_ROWarrantyWork: **Main.**` nhưng bảng tạm được dựng trên
        //   `_dbDealer` (`MyBuildDBDT_Common(**_dbDealer**, "#input_Ser_MST_ROWarrantyWork", …)`).
        // ⚪ Dòng ghi WH **bị comment** (`//DataSet dsExec_WH = _dbWH.ExecQuery(...)`) ⇒ bản Dealer chỉ ghi đại lý, bản
        //   CmCenter ghi Main + WH ⇒ **phân vai hợp lý**, không phải bỏ sót (khác #742/#748).
        // 📌 Mini: `POST /api/warrantyworkmsts/sync-to-service` — **đặt tên theo việc thật**, và **đếm** số mã không khớp
        //   thay vì bỏ im lặng như nguồn.
        app.MapPost("/api/warrantyworkmsts/sync-to-service", async (List<WarrantyWorkSyncRowDto> rows, AppDbContext db, ITenantContext t) =>
        {
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "Danh sách rỗng.", sourceWouldThrowNullReference = "nguon lay Tables[\"Ser_MST_ROWarrantyWork_Input\"] khong kiem null" });
            var codes = rows.Where(r => !string.IsNullOrWhiteSpace(r.ROWWorkCode))
                .Select(r => r.ROWWorkCode!.Trim().ToUpperInvariant()).Distinct().ToList();
            var services = await db.ServiceItemMsts.Where(x => x.OrgId == t.OrgId && codes.Contains(x.SerCode)).ToListAsync();
            var byCode = services.GroupBy(x => x.SerCode).ToDictionary(g => g.Key, g => g.First());
            var updated = 0; var notMatched = new List<string>();
            foreach (var r in rows)
            {
                var code = (r.ROWWorkCode ?? "").Trim().ToUpperInvariant();
                if (code.Length == 0) continue;
                // Nguồn: inner join ⇒ mã chưa có trong danh mục dịch vụ thì BỎ IM LẶNG (không insert).
                if (!byCode.TryGetValue(code, out var sv)) { notMatched.Add(code); continue; }
                if (r.ROWWorkName != null) sv.SerName = r.ROWWorkName;
                if (r.RatePrice.HasValue) sv.Cost = r.RatePrice.Value;
                if (r.Price.HasValue) sv.Price = r.Price.Value;
                if (r.VAT.HasValue) sv.Vat = r.VAT.Value;
                if (r.Remark != null) sv.Note = r.Remark;
                if (!string.IsNullOrWhiteSpace(r.FlagActive)) sv.FlagActive = r.FlagActive!;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                received = rows.Count, updated, notMatched = notMatched.Count, notMatchedCodes = notMatched,
                sourceNameSaysWarrantyWorkButWritesService = "nguon Ser_MST_ROWarrantyWork_Update_Dealer thuc chat chay update Ser_MST_Service ... inner join #input_Ser_MST_ROWarrantyWork on t.SerCode = f.ROWWorkCode => bang Ser_MST_ROWarrantyWork KHONG bi dung toi",
                sourceDealerVersionHasNoGuard = "ban _Update_Dealer: Raise=0, this.Check*=0, my*_Check*=0; ban CmCenter co 2 guard (...TblNotFound va ...TblInvalid)",
                sourceSilentlySkipsUnmatched = "inner join => cong bao hanh chua co dich vu tuong ung thi bo im lang, khong insert, khong dem",
                sourceRegionLabelSaysMain = "#region //// SaveTemp Ser_MST_ROWarrantyWork: Main. nhung bang tam dung tren _dbDealer",
                vocabularyIsNotCopyPaste = "AM TINH: ten tham so ds_Ser_Mst_Service va nhan SQL ---- Ser_MST_Service KHONG phai chep khoi — chung KHOP voi bang dich that; cai sai lech la TEN HAM",
            });
        }).RequireAuthorization();

        app.MapPost("/api/warrantyworkmsts", async (WarrantyWorkMstDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var code = (dto.ROWWorkCode ?? "").Trim().ToUpperInvariant();
            var model = (dto.ModelCode ?? "").Trim().ToUpperInvariant();
            var lineError = ValidateWarrantyWorkLine(code, dto.ROWWorkName, model, dto.RateHour, dto.RatePrice, dto.Price, dto.VAT, dto.FlagActive);
            if (lineError is not null) return Results.BadRequest(new { error = lineError });

            var row = await db.WarrantyWorkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ROWWorkCode == code && x.ModelCode == model);
            var isNew1095 = row is null;
            if (row is null) { row = new WarrantyWorkMst { OrgId = t.OrgId, ROWWorkCode = code, ModelCode = model }; db.WarrantyWorkMsts.Add(row); }
            if (!string.IsNullOrWhiteSpace(dto.ROWWID)) row.ROWWID = dto.ROWWID!.Trim();
            row.ROWWorkName = dto.ROWWorkName; row.AppTypeCode = dto.AppTypeCode; row.RateHour = dto.RateHour; row.RatePrice = dto.RatePrice; row.Price = dto.Price; row.VAT = dto.VAT; row.Remark = dto.Remark; row.UpdatedAt = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            // #1095: nhanh TAO ghi du 4 cot nhat ky; nhanh SUA chi ghi LogLUDateTime/LogLUBy.
            var by1095 = (partnerUserCode ?? "system").Trim(); var now1095 = DateTime.Now;
            if (isNew1095) { row.CreatedDate = now1095; row.CreatedBy = by1095; }
            row.LogLUDateTime = now1095; row.LogLUBy = by1095;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ROWWID, row.ROWWorkCode, row.ModelCode, row.FlagActive });
        }).RequireAuthorization();


        // Nhập hàng loạt từ Excel — port 1:1 nhánh import của FrmMstWarrantyWorkMng.
        // Nguồn kiểm TOÀN BỘ file trước; gặp lỗi là DỪNG và KHÔNG lưu gì (return giữa vòng lặp).
        app.MapPost("/api/warrantyworkmsts/import", async (
            WarrantyWorkImportDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var lines = dto.Rows ?? new();
            if (lines.Count == 0) return Results.BadRequest(new { error = "File excel không có dữ liệu!" });

            for (var i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                var code = (line.ROWWorkCode ?? "").Trim();
                var model = (line.ModelCode ?? "").Trim();

                var lineError = ValidateWarrantyWorkLine(code, line.ROWWorkName, model, line.RateHour, line.RatePrice, line.Price, line.VAT, line.FlagActive);
                if (lineError is not null) return Results.BadRequest(new { row = i + 1, error = lineError });

                // ⚠️ Nguồn so trùng CHỈ theo mã công việc — vế so ModelCode đã bị COMMENT.
                // Nên hai dòng cùng mã CV nhưng khác model VẪN bị coi là trùng.
                var duplicated = lines
                    .Where((other, otherIndex) => otherIndex != i)
                    .Any(other => string.Equals((other.ROWWorkCode ?? "").Trim(), code, StringComparison.OrdinalIgnoreCase));
                if (duplicated) return Results.BadRequest(new { row = i + 1, error = "Mã công việc trong file excel bị trùng lặp!" });
            }

            var now = DateTime.Now;
            int added = 0, updated = 0;
            foreach (var line in lines)
            {
                var code = line.ROWWorkCode!.Trim().ToUpperInvariant();
                var model = (line.ModelCode ?? "").Trim().ToUpperInvariant();
                var row = await db.WarrantyWorkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ROWWorkCode == code && x.ModelCode == model);
                var isNewWw1178 = row is null;
                if (row is null)
                {
                    row = new WarrantyWorkMst { OrgId = t.OrgId, ROWWorkCode = code, ModelCode = model };
                    db.WarrantyWorkMsts.Add(row); added++;
                }
                else updated++;
                row.ROWWorkName = line.ROWWorkName; row.AppTypeCode = line.AppTypeCode;
                row.RateHour = line.RateHour; row.RatePrice = line.RatePrice;
                row.Price = line.Price; row.VAT = line.VAT; row.Remark = line.Remark;
                if (!string.IsNullOrWhiteSpace(line.FlagActive)) row.FlagActive = line.FlagActive!;
                row.UpdatedAt = now;
                // #1178 SUA BUG THAT: nguon Ser_MST_ROWarrantyWork_Save (BizCarSv.AssignmentOfWork.cs:4036, "Ham
                // CmCenter", goi tu Mst_Warranty_Work_Mng_Save cua nhanh import FrmMstWarrantyWorkMng) ghi du 4 cot
                // nhat ky khi TAO (:4360-4363) va CHI LogLUDateTime/LogLUBy khi SUA (:4230-4231, CreatedDate/CreatedBy
                // bi COMMENT o nhanh sua :4228-4229) — port cu (khac han /api/warrantyworkmsts don le da vá #1095)
                // chua tung dong dau nao.
                var by1178 = (partnerUserCode ?? "system").Trim();
                if (isNewWw1178) { row.CreatedDate = now; row.CreatedBy = by1178; }
                row.LogLUDateTime = now; row.LogLUBy = by1178;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { added, updated, total = lines.Count, message = "Import thành công!" });
        }).RequireAuthorization();


        // #397 ÁP công việc bảo hành cho đại lý — port `Ser_MST_ROWarrantyWork_Save_Dealer` (BizCarSv.AssignmentOfWork.cs:3523; WS LIVE).
        //   Mỗi ROWWorkCode: lấy dòng Ser_MST_ROWarrantyWork ĐẦU TIÊN theo mã (nguồn không lọc model — Rows[0]); không có ⇒ nguồn văng
        //   IndexOutOfRange (rollback) ⇒ ở đây 400. Tìm Ser_MST_Service SerCode = ROWWorkCode:
        //     CÓ ⇒ cập nhật Model, SerName(=ROWWorkName), Price, Cost(=RatePrice), VAT, Note(=Remark), StdManHour(=RateHour), FlagWarranty=1, LogLU*;
        //     CHƯA ⇒ tạo mới thêm SerCode, StdManHour rỗng ⇒ 1, DealerCode, SerTypeID=1, IsActive=1, CreatedBy + LogLU*.
        //   🔴 Ghi nhận nguồn: guard Ser_RO_Create_NotFound_ROService_FlagWarranty (ZTemp.cs:6136) dùng `select count(0)` ⇒ luôn 1 dòng ⇒
        //      KHÔNG BAO GIỜ chặn ở LIVE ⇒ CỐ Ý không port (port theo ý định sẽ từ chối dữ liệu hệ thật vẫn nhận).
        app.MapPost("/api/warrantyworkmsts/apply-dealer", async (WarrantyWorkDealerDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var codes = (dto.ROWWorkCodes ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x != "").Distinct().ToList();
            if (codes.Count == 0) return Results.BadRequest(new { error = "Chưa chọn công việc bảo hành." });
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            int created = 0, updated = 0;
            foreach (var code in codes)
            {
                var w = await db.WarrantyWorkMsts.Where(x => x.OrgId == t.OrgId && x.ROWWorkCode == code).OrderBy(x => x.Id).FirstOrDefaultAsync();
                if (w is null) return Results.BadRequest(new { error = $"Không tìm thấy công việc bảo hành {code}.", code = "Ser_MST_ROWarrantyWork_Save", ROWWorkCode = code });
                var s = await db.ServiceItemMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SerCode == code);
                if (s is null)
                {
                    s = new ServiceItemMst { OrgId = t.OrgId, SerCode = code, StdManHour = w.RateHour == 0 ? 1 : w.RateHour, DealerCode = dealer, SerTypeID = "1", FlagActive = "1", CreatedBy = who };
                    db.ServiceItemMsts.Add(s); created++;
                }
                else { s.StdManHour = w.RateHour; updated++; }
                s.Model = string.IsNullOrEmpty(w.ModelCode) ? null : w.ModelCode; s.SerName = w.ROWWorkName; s.Price = w.Price; s.Cost = w.RatePrice; s.Vat = w.VAT;
                s.Note = string.IsNullOrEmpty(w.Remark) ? null : w.Remark; s.FlagWarranty = "1"; s.LogLUDateTime = now; s.LogLUBy = who;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { dealer, created, updated });
        }).RequireAuthorization();


        // #397 GỠ — port `Ser_MST_ROWarrantyWork_Delete_Dealer` (:5304): dịch vụ SerCode = ROWWorkCode ⇒ FlagWarranty = 0 + LogLU* (không xoá dòng).
        app.MapPost("/api/warrantyworkmsts/unapply-dealer", async (WarrantyWorkDealerDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var codes = (dto.ROWWorkCodes ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x != "").Distinct().ToList();
            if (codes.Count == 0) return Results.BadRequest(new { error = "Chưa chọn công việc bảo hành." });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var rows = await db.ServiceItemMsts.Where(x => x.OrgId == t.OrgId && codes.Contains(x.SerCode)).ToListAsync();
            foreach (var s in rows) { s.FlagWarranty = "0"; s.LogLUDateTime = now; s.LogLUBy = who; }
            await db.SaveChangesAsync();
            return Results.Ok(new { unflagged = rows.Count });
        }).RequireAuthorization();


        app.MapPost("/api/warrantyworkmsts/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var row = await db.WarrantyWorkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            // #1131 cùng luật #1095: toggle = gọi Ser_MST_ROWarrantyWork_Save nhánh SỬA (AssignmentOfWork.cs:4036,
            // dòng 4230/4243 luôn ghi LogLUDateTime/LogLUBy khi cập nhật bản ghi đã tồn tại) — trước đó bị bỏ sót
            // vì chỉ soi `_Delete` (xoá cứng, không liên quan FlagActive) thay vì soi đúng `_Save`.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== #Round147 Điều khoản thanh toán chiết khấu/công nợ (PaymentTermMst — port 1:1 FrmMst_PaymentTerm, TCMotor DMSales.Foton/Admin/Product) =====
        app.MapGet("/api/paymenttermmsts", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.PaymentTermMsts.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.DCPType.Contains(q!) || x.DCPTypeName!.Contains(q!));
            var items = await qry.OrderBy(x => x.DCPType).Take(500)
                .Select(x => new { x.Id, x.DCPType, x.DCPTypeName, x.PaymentDueDays, x.GuaranteeDueDays, x.PaymentCLDueDays, x.PaymentNHSDueDays, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #Round147 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/paymenttermmsts/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.PaymentTermMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DCPType == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_PaymentTerm_NotFound", code = c });
            return Results.Ok(new { row.Id, row.DCPType, row.DCPTypeName, row.PaymentDueDays, row.GuaranteeDueDays, row.PaymentCLDueDays, row.PaymentNHSDueDays, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/paymenttermmsts", async (PaymentTermMstDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.DCPType ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "DCPType", message = "Chưa nhập mã điều khoản." });
            var name = (dto.DCPTypeName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "DCPTypeName", message = "Chưa nhập tên điều khoản." });
            if (dto.PaymentDueDays < 0 || dto.GuaranteeDueDays < 0 || dto.PaymentCLDueDays < 0 || dto.PaymentNHSDueDays < 0)
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_NOT_NUMERIC", message = "Số ngày đến hạn không được âm." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = await db.PaymentTermMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DCPType == code);
            if (row is null)
            {
                row = new PaymentTermMst
                {
                    OrgId = t.OrgId,
                    DCPType = code,
                    DCPTypeName = name,
                    PaymentDueDays = dto.PaymentDueDays,
                    GuaranteeDueDays = dto.GuaranteeDueDays,
                    PaymentCLDueDays = dto.PaymentCLDueDays,
                    PaymentNHSDueDays = dto.PaymentNHSDueDays,
                    FlagActive = fa,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? who,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    UpdatedAt = now
                };
                db.PaymentTermMsts.Add(row);
                await db.SaveChangesAsync();
                return Results.Ok(new { row.Id, row.DCPType, row.DCPTypeName, row.PaymentDueDays, row.GuaranteeDueDays, row.PaymentCLDueDays, row.PaymentNHSDueDays, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, updated = false });
            }
            row.DCPTypeName = name;
            row.PaymentDueDays = dto.PaymentDueDays;
            row.GuaranteeDueDays = dto.GuaranteeDueDays;
            row.PaymentCLDueDays = dto.PaymentCLDueDays;
            row.PaymentNHSDueDays = dto.PaymentNHSDueDays;
            row.FlagActive = fa;
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DCPType, row.DCPTypeName, row.PaymentDueDays, row.GuaranteeDueDays, row.PaymentCLDueDays, row.PaymentNHSDueDays, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, updated = true });
        }).RequireAuthorization();


        app.MapPost("/api/paymenttermmsts/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.PaymentTermMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_PaymentTerm_NotFound", id });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DCPType, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/paymenttermmsts/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.PaymentTermMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DCPType == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_PaymentTerm_NotFound", code = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DCPType, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/paymenttermmsts/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.PaymentTermMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DCPType == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_PaymentTerm_NotFound", code = c });
            db.PaymentTermMsts.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();


        // ===== Tùy chọn tiêu chuẩn theo model+hạng — ⛔ #379 HỢP NHẤT SONG SINH: CarStdOpt (Foton) ≡ CarStdOption (2010.HTC), cùng bảng
        // Car_Std_Opt (TblCarStdOpt) + cùng FrmStandarOption. Bản chuẩn = CarStdOption. Route /api/carstdopts giữ nguyên tham số/hình JSON
        // nhưng ĐỌC/GHI bảng chuẩn (cùng màn, cùng luật ⇒ bí danh, không phải 400). Seeder đã chép dữ liệu cũ sang.
        app.MapGet("/api/carstdopts", async (AppDbContext db, ITenantContext t, string? model, bool? all) =>
        {
            var qry = db.CarStdOptions.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(model)) qry = qry.Where(x => x.ModelCode == model);
            var items = await qry.OrderBy(x => x.ModelCode).ThenBy(x => x.StdCode).Take(1000)
                .Select(x => new { x.Id, x.ModelCode, x.StdCode, x.StdDesc, x.GradeCode, x.GradeDesc, x.FlagActive, x.UpdatedAt }).ToListAsync();   // #1290 §12
            return Results.Ok(new { count = items.Count, items, mergedInto = "/api/carstdoptions" });
        }).RequireAuthorization();


        app.MapPost("/api/carstdopts", async (CarStdOptDto dto, AppDbContext db, ITenantContext t) =>
        {
            var model = (dto.ModelCode ?? "").Trim();
            var std = (dto.StdCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(model)) return Results.BadRequest(new { error = "Chưa chọn model." });
            if (string.IsNullOrWhiteSpace(std)) return Results.BadRequest(new { error = "Chưa nhập mã tùy chọn tiêu chuẩn." });
            if (string.IsNullOrWhiteSpace(dto.StdDesc)) return Results.BadRequest(new { error = "Chưa nhập mô tả tùy chọn tiêu chuẩn." });
            if (string.IsNullOrWhiteSpace(dto.GradeDesc)) return Results.BadRequest(new { error = "Chưa nhập mô tả phân cấp." });
            var row = await db.CarStdOptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode.ToUpper() == model.ToUpper() && x.StdCode.ToUpper() == std.ToUpper());
            if (row is null) { row = new CarStdOption { OrgId = t.OrgId, ModelCode = model.ToUpperInvariant(), StdCode = std.ToUpperInvariant() }; db.CarStdOptions.Add(row); }
            row.StdDesc = dto.StdDesc; row.GradeCode = dto.GradeCode; row.GradeDesc = dto.GradeDesc; row.UpdatedAt = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ModelCode, row.StdCode, row.StdDesc, row.FlagActive });
        }).RequireAuthorization();


        app.MapPost("/api/carstdopts/{id}/toggle", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.CarStdOptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== Cấu hình mẫu phụ lục HĐ theo loại ĐH+HTTT+model (ContractTypeModel — port 1:1 FrmCtr_ContractTypeModel, TCMotor DMSales.Foton/Admin/Product) =====
        app.MapGet("/api/contracttypemodels", async (AppDbContext db, ITenantContext t, string? soType, string? pmtMethodNo, string? model, bool? all) =>
        {
            var qry = db.ContractTypeModels.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(soType)) qry = qry.Where(x => x.SOType == soType);
            if (!string.IsNullOrWhiteSpace(pmtMethodNo)) qry = qry.Where(x => x.PmtMethodNo == pmtMethodNo);
            if (!string.IsNullOrWhiteSpace(model)) qry = qry.Where(x => x.ModelCode == model);
            var items = await qry.OrderBy(x => x.SOType).ThenBy(x => x.ModelCode).Take(1000)
                .Select(x => new { x.Id, x.SOType, x.PmtMethodNo, x.ModelCode, x.ContractType, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #1290 §12
            // #1724 — mpm_PmtMethodName (BizHTC.MasterData.cs:11686, join alias `mpm`): làm giàu tên hiển thị
            // từ category generic "PaymentMethod" đã thêm ở MasterCatalog, KHÔNG lưu trùng cột trên entity.
            var pmtNames = await db.Masters.Where(m => m.OrgId == t.OrgId && m.Category == "PaymentMethod")
                .ToDictionaryAsync(m => m.Code, m => m.Name);
            var itemsOut = items.Select(x => new { x.Id, x.SOType, x.PmtMethodNo, PmtMethodName = pmtNames.TryGetValue(x.PmtMethodNo, out var n) ? n : null, x.ModelCode, x.ContractType, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt });
            return Results.Ok(new { count = items.Count, items = itemsOut });
        }).RequireAuthorization();


        app.MapGet("/api/contracttypemodels/{soType}/{pmtMethodNo}/{modelCode}", async (string soType, string pmtMethodNo, string modelCode, AppDbContext db, ITenantContext t) =>
        {
            var so = (soType ?? "").Trim().ToUpperInvariant();
            var pmt = (pmtMethodNo ?? "").Trim().ToUpperInvariant();
            var model = (modelCode ?? "").Trim().ToUpperInvariant();
            var row = await db.ContractTypeModels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SOType == so && x.PmtMethodNo == pmt && x.ModelCode == model);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Ctr_ContractTypeModel_CheckDB_ContractTypeModelNotFound", message = "Không tìm thấy cấu hình mẫu phụ lục hợp đồng." });
            var pmtName = await db.Masters.Where(m => m.OrgId == t.OrgId && m.Category == "PaymentMethod" && m.Code == row.PmtMethodNo).Select(m => m.Name).FirstOrDefaultAsync();
            return Results.Ok(new { row.Id, row.SOType, row.PmtMethodNo, PmtMethodName = pmtName, row.ModelCode, row.ContractType, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/contracttypemodels", async (ContractTypeModelDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var so = (dto.SOType ?? "").Trim().ToUpperInvariant();
            var pmt = (dto.PmtMethodNo ?? "").Trim().ToUpperInvariant();
            var model = (dto.ModelCode ?? "").Trim().ToUpperInvariant();
            var ctrType = (dto.ContractType ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(so) || string.IsNullOrWhiteSpace(pmt) || string.IsNullOrWhiteSpace(model) || string.IsNullOrWhiteSpace(ctrType))
                return Results.BadRequest(new { error = "ErrHTC.Ctr_ContractTypeModel_Save_Input_Ctr_ContractTypeModelTblInvalid", message = "Thiếu thông tin loại đơn hàng, hình thức thanh toán, model hoặc loại hợp đồng." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.Ctr_ContractTypeModel_CheckDB_FlagActiveNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = await db.ContractTypeModels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SOType == so && x.PmtMethodNo == pmt && x.ModelCode == model);
            if (row is null)
            {
                row = new ContractTypeModel
                {
                    OrgId = t.OrgId,
                    SOType = so,
                    PmtMethodNo = pmt,
                    ModelCode = model,
                    ContractType = ctrType,
                    FlagActive = fa,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? who,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    UpdatedAt = now
                };
                db.ContractTypeModels.Add(row);
            }
            else
            {
                row.ContractType = ctrType;
                row.FlagActive = fa;
                row.LogLUDateTime = now;
                row.LogLUBy = who;
                row.UpdatedAt = now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.SOType, row.PmtMethodNo, row.ModelCode, row.ContractType, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/contracttypemodels/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.ContractTypeModels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Ctr_ContractTypeModel_CheckDB_ContractTypeModelNotFound", id });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.SOType, row.PmtMethodNo, row.ModelCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/contracttypemodels/{soType}/{pmtMethodNo}/{modelCode}/toggle", async (string soType, string pmtMethodNo, string modelCode, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var so = (soType ?? "").Trim().ToUpperInvariant();
            var pmt = (pmtMethodNo ?? "").Trim().ToUpperInvariant();
            var model = (modelCode ?? "").Trim().ToUpperInvariant();
            var row = await db.ContractTypeModels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SOType == so && x.PmtMethodNo == pmt && x.ModelCode == model);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Ctr_ContractTypeModel_CheckDB_ContractTypeModelNotFound", soType = so, pmtMethodNo = pmt, modelCode = model });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.SOType, row.PmtMethodNo, row.ModelCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapDelete("/api/contracttypemodels/{soType}/{pmtMethodNo}/{modelCode}", async (string soType, string pmtMethodNo, string modelCode, AppDbContext db, ITenantContext t) =>
        {
            var so = (soType ?? "").Trim().ToUpperInvariant();
            var pmt = (pmtMethodNo ?? "").Trim().ToUpperInvariant();
            var model = (modelCode ?? "").Trim().ToUpperInvariant();
            var row = await db.ContractTypeModels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SOType == so && x.PmtMethodNo == pmt && x.ModelCode == model);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Ctr_ContractTypeModel_CheckDB_ContractTypeModelNotFound", soType = so, pmtMethodNo = pmt, modelCode = model });
            db.ContractTypeModels.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = new { soType = so, pmtMethodNo = pmt, modelCode = model } });
        }).RequireAuthorization();


        // ===== Tỷ lệ duyệt đơn hàng tối đa theo đại lý+model (RateApprOrderModelMax — port 1:1 FrmRateApprOrderModelMax, 2010.HTC/Admin/Dealer) =====
        app.MapGet("/api/rateapprordermodelmaxes", async (AppDbContext db, ITenantContext t, string? dealer, string? model, bool? all) =>
        {
            var qry = db.RateApprOrderModelMaxes.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(dealer)) qry = qry.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(model)) qry = qry.Where(x => x.ModelCode == model);
            var items = await qry.OrderBy(x => x.DealerCode).ThenBy(x => x.ModelCode).Take(1000).Select(x => new { x.Id, x.DealerCode, x.ModelCode, x.RateApprMax, x.FlagActive,
                x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #147 parity Mst_RateApprOrderModelMax
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/rateapprordermodelmaxes", async (RateApprOrderModelMaxDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var model = (dto.ModelCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(dealer)) return Results.BadRequest(new { error = "Chưa chọn đại lý." });
            if (string.IsNullOrWhiteSpace(model)) return Results.BadRequest(new { error = "Chưa chọn model." });
            if (dto.RateApprMax < 0) return Results.BadRequest(new { error = "Tỷ lệ duyệt tối đa không được âm." });
            var row = await db.RateApprOrderModelMaxes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.ModelCode == model);
            if (row is null) { row = new RateApprOrderModelMax { OrgId = t.OrgId, DealerCode = dealer, ModelCode = model }; db.RateApprOrderModelMaxes.Add(row); }
            row.RateApprMax = dto.RateApprMax; row.UpdatedAt = DateTime.Now;
            // #1285 SUA BUG THAT: LogLUDateTime/LogLUBy truoc day chi ghi LUC TAO (trong khoi khoi tao `new`),
            // khong lam moi khi SUA - moc "sua gan nhat" luon la moc tao dau tien.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DealerCode, row.ModelCode, row.RateApprMax, row.FlagActive });
        }).RequireAuthorization();


        app.MapPost("/api/rateapprordermodelmaxes/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var row = await db.RateApprOrderModelMaxes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();   // #1285 §12
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== Nội dung công việc bảo dưỡng (MaintWorkContent — port 1:1 FrmWorkContents, Admin/Maintenance 2010.HTC) =====
        app.MapGet("/api/maintworkcontents", async (AppDbContext db, ITenantContext t, string? q, string? item, string? active) =>
        {
            var query = db.MaintWorkContents.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.ContentCode.Contains(q!) || (x.Content != null && x.Content.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(item)) query = query.Where(x => x.ItemCode == item);
            if (active == "1" || active == "0") query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderBy(x => x.ItemCode).ThenBy(x => x.DisplayOrder).Take(1000)
                .Select(x => new { x.Id, x.ContentCode, x.ItemCode, x.Content, x.DisplayOrder, x.FlagActive, x.UpdatedAt }).ToListAsync();   // #1291 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/maintworkcontents", async (MaintWorkContentDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.ContentCode ?? "").Trim();
            if (code == "") return Results.BadRequest(new { error = "Thiếu mã nội dung." });
            var c = await db.MaintWorkContents.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ContentCode == code);
            if (c is null) { c = new MaintWorkContent { OrgId = t.OrgId, ContentCode = code }; db.MaintWorkContents.Add(c); }
            c.ItemCode = dto.ItemCode; c.Content = dto.Content; c.DisplayOrder = dto.DisplayOrder; c.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.Id, c.ContentCode });
        }).RequireAuthorization();


        app.MapPost("/api/maintworkcontents/{code}/toggle", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.MaintWorkContents.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ContentCode == code.Trim());
            if (c is null) return Results.NotFound(new { code });
            c.FlagActive = c.FlagActive == "1" ? "0" : "1"; c.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.ContentCode, c.FlagActive });
        }).RequireAuthorization();


        // ===== Quản lý giá vốn phụ tùng (PartCostSnapshot — port 1:1 FrmPartCostManagement/FrmCaluCost/FrmReportHistoryCost, TCMotor) =====
        // Giá vốn bình quân gia quyền THEO KỲ — đúng công thức nguồn (biz Ser_PartCost_Calculate):
        //   AverageCost = (TGD + TGN) / (SLD + SLN)
        //     SLD/TGD = lượng & giá trị TỒN ĐẦU KỲ (phiếu nhập TRƯỚC FromDate)
        //     SLN/TGN = lượng & giá trị NHẬP TRONG KỲ; TGN ĐÃ GỒM THUẾ:
        //               sum(Price*Qty + VAT*0.01*Price*Qty)
        // Bỏ trống FromDate ⇒ nguồn mặc định 1990-01-01 (tính từ đầu, coi như không có tồn đầu kỳ).
        // ===== 🔴🔴🔴 #751 `SerGetToCCare` + `SerAverageCost` — HAI HÀM MÀ TÊN NÓI DỐI =====
        // `SerGetToCCare` (`BizCarSv.Customer.cs:12916-13044` md5 `2d6c4dc2`, 116 dòng active) ·
        // `SerAverageCost` (`BizCarSv.Inventory.Stock.cs:4225-4339` md5 `04aa6aba`) → vỏ bọc, thân thật ở
        // `ProcessSaveAverageCost02` (`:3992-4153` md5 `98d106d7`).
        //
        // 🔴🔴🔴 **`SerGetToCCare` TÊN LÀ "GET" NHƯNG LÀ MỘT HÀM GHI, VÀ TRẢ VỀ RỖNG**
        //   Toàn bộ phần "Save data" của nó đúng bốn dòng SQL:
        //     `--Update to dob`  /  `exec dbo.ProcCusToCareDoB @DealerCode=@@DealerCode ;`
        //   rồi `DataSet dsGetData = **new DataSet()**;` (rỗng) → `MoveDataTable` → `CommitSafety` → return.
        //   ⇒ **Ba tầng gọi sai tên cùng lúc**: tên hàm nói "Get" · biến chứa câu lệnh tên `strSql**Delete**`
        //     (chép từ một hàm xoá) · còn việc thật là **chạy thủ tục cập nhật ngày sinh khách cần chăm sóc**.
        //   ⇒ Người gọi nào chờ dữ liệu trả về sẽ nhận DataSet rỗng và hiểu là "không có khách nào cần chăm sóc",
        //     trong khi hàm vừa **ghi** xong. Đây là dạng nguy hiểm hơn #741/#744 (ở đó chỉ nhãn log sai).
        //   🔴 **NỢ KHÔNG THỂ PORT 1:1**: toàn bộ nghiệp vụ nằm trong **stored procedure `dbo.ProcCusToCareDoB`**,
        //     không có trong mã C# ⇒ MiniHTC **không thể tái hiện**. Ghi nợ, không đoán nội dung proc (#738).
        //   ⚠️ **Tham số viết `@DealerCode=@@DealerCode`** — hai dấu `@`, và DAL được truyền cặp `"@@DealerCode", strDealerCode`.
        //     Trong T-SQL `@@` là tiền tố **biến hệ thống**, nên nếu DAL bind bằng `SqlParameter` thì tên này không hợp lệ;
        //     nó chỉ chạy được nếu DAL **thay chuỗi** trước khi gửi. Đúng họ bẫy "trộn placeholder với tham số runtime".
        //     Cách kiểm chứng: bật `_bDebugMode` và đọc `strSql_SerGetToCCare` mà `myDebug_SaveSql` ghi lại.
        //   ⚪ `#region // Check` **rỗng hoàn toàn** — trích trọn region chỉ ra hai dòng `#region`/`#endregion`
        //     (đủ điều kiện #403 để tuyên bố). Dạng (d) của #728.
        //
        // 🔴🔴 **`SerAverageCost`: BA BẢN, MỘT BẢN CHẾT — ĐẾM NGƯỜI GỌI CHỨ ĐỪNG ĐOÁN THEO TÊN**
        //   `grep -rnoE "ProcessSaveAverageCost[0-9]*\("` toàn tầng cho:
        //     `…**01**` (`:3953`, 36 dòng): **6 nơi gọi**, tất cả từ `BizCarSv.Inventory.StockIn.cs` (đường nhập kho) ⇒ SỐNG
        //     `…**02**` (`:3992`, 154 dòng): **1 nơi gọi** — chính `SerAverageCost` (`:4286`) ⇒ SỐNG
        //     `…` **bản trần** (`:4154`, 62 dòng active): **KHÔNG AI GỌI** ⇒ **CHẾT** (vẫn biên dịch, vẫn nằm trong DLL).
        //   ⇒ Bản trần không có hậu tố lại là bản chết — ngược với trực giác "bản gốc là bản chính". Cùng bài học với
        //     `Ser_App_GetForTab` (hàng đợi ghi hai bản ngày, bản LIVE lại là bản thứ ba).
        //   ⚪ **HAI BẢN SỐNG KHÔNG GHI DB KHO, VÀ CHÚNG NHẤT QUÁN VỚI NHAU** ⇒ chủ ý, không phải bỏ sót:
        //     `01` có `#region // Insert Ser_PartCost In Data WH` mà **thân chỉ là một dòng comment cụt `// k Update Vi`**;
        //     `02` thì `_dbWH` = **0 lần**. Hai hàm, hai cách viết, cùng một kết quả ⇒ áp đúng lập luận #749
        //     (bằng chứng là **tính đối xứng**, không phải dấu `//`). Nhưng ghi lại vì lời giải thích **bị cắt cụt giữa chừng**
        //     — người sau đọc `// k Update Vi` sẽ không biết "vì" cái gì.
        // 📌 `/api/partcosts/calculate` (port từ Form) đã có ⇒ phần giá vốn chỉ vá cờ, KHÔNG viết endpoint thứ hai.
        // ===== 🔴🔴🔴 #752 `DMSWROGet` + `CommonGetMixItem` — CỔNG RA CHO DMS & BỘ TIỆN ÍCH CHUNG =====
        // `DMSWROGet` (`BizCarSv.Service01.cs:14633-14826` md5 `664661b9`, 177 dòng) ·
        // `CommonGetMixItem` (`BizCarSv.Common.cs:981-1098` md5 `9754c2f6`, 112 dòng).
        // BƯỚC 3B đặc biệt: `BizCarSv.Common.cs` **khác nhau giữa hai máy** (2408 dòng ở 150 vs 1742 ở laptop),
        //   nhưng trích riêng hàm `CommonGetMixItem` thì md5 **giống hệt** (`9754c2f6…`), cùng ở dòng 981-1098.
        //   ⇒ Chênh lệch 666 dòng nằm ở hàm khác; hàm này an toàn để port.
        //
        // 🔴🔴🔴 **`DMSWROGet` GHÉP XE THEO CẢ `CusID` ⇒ XE ĐỔI CHỦ LÀ MẤT SẠCH LỆNH SỬA CHỮA CŨ**
        //     `join ser_car car with(nolock) on r.CarID = car.CarID **and r.cusid = car.cusid**`
        //   `Ser_Car.CusID` là **chủ xe HIỆN TẠI**, còn `Ser_RO.CusID` là chủ xe **lúc lập lệnh**. Xe sang tên thì hai
        //   giá trị lệch nhau vĩnh viễn ⇒ mọi RO trước ngày sang tên **rơi khỏi kết quả** (join là INNER).
        //   ⇒ Đối tác DMS gọi API này sẽ thấy lịch sử sửa chữa của xe **cụt mất phần trước khi đổi chủ**.
        //
        // 🔴🔴🔴 **JOIN KHÔNG CÓ `DealerCode` — VÀ #750 CHỨNG MINH ĐÓ LÀ RỦI RO THẬT, KHÔNG PHẢI SUY DIỄN**
        //   Hai join `ser_customer` / `ser_car` chỉ khớp `CusID` / `CarID`, **không** kèm `DealerCode`.
        //   Câu hỏi: `CarID` có duy nhất toàn hệ không? **Có câu trả lời từ #750**: `SerCarDelete` xoá bằng
        //     `where DealerCode = @DealerCode **and** CarID = @CarID` — nếu `CarID` đã duy nhất toàn cục thì thêm
        //     `DealerCode` là thừa. Việc hàm xoá phải dùng **cả hai** khoá cho thấy `CarID` **chỉ duy nhất trong phạm vi
        //     một đại lý** ⇒ join ở đây **có thể ghép lệnh sửa chữa của đại lý A với xe/khách của đại lý B**.
        //   📌 Đây là kiểu kết luận chỉ rút ra được khi **đọc hai hàm ở hai file khác nhau rồi đối chiếu**; đọc riêng
        //     `DMSWROGet` thì chỉ thấy "thiếu điều kiện", không biết nó có hại hay không.
        //
        // 🔴🔴 **`top 100` KHÔNG `ORDER BY`** (#415): 100 dòng **bất kỳ** theo ý bộ tối ưu. Đây là API cho đối tác,
        //   nên đối tác nhận một tập **không xác định và không lặp lại được** giữa hai lần gọi cùng tham số.
        // 🔴 **Hai khối `if/else` giống hệt nhau, kiểm cùng một điều kiện**, chỉ khác chuỗi bị bóc:
        //     `if (rỗng) {} else strRONo… = strRONo….Replace("**LS-**", "");` rồi lặp lại y nguyên với `"**BG-**"`.
        //   `Replace` bóc **mọi** lần xuất hiện, không chỉ tiền tố ⇒ số lệnh chứa `LS-`/`BG-` ở giữa cũng bị cắt.
        // 🔴 `with(nolock)` viết **thô** trên cả bốn bảng (không qua marker `--//[mylock]` như phần còn lại của hệ)
        //   ⇒ đối tác DMS đọc được cả dữ liệu **chưa commit**. ⚪ `case … else N'Không xác định'` thì **không nuốt dòng** — đúng.
        // 🔴 `convert(nvarchar, r.CheckInDate, **23**)` ⇒ style 23 là `yyyy-mm-dd`: **mất phần giờ** của cả ba mốc thời gian.
        //
        // 🔴🔴 **`CommonGetMixItem` — BA NGUỒN THỜI GIAN KHÁC NHAU NÚP SAU BA CÁI TÊN GẦN GIỐNG NHAU**:
        //     `GetTDate`     → `myUtils_GetParamsRaw("TDate")`            ⇒ lấy từ **tham số cấu hình**
        //     `GetTDateTime` → `DateTime.Now`                              ⇒ đồng hồ **máy chủ ứng dụng**
        //     `GetDateTimeDB`→ `TDALUtils.DBUtils.GetDateTime(_dbMain)`    ⇒ đồng hồ **máy chủ CSDL**
        //   Tên gọi gợi ý "cùng nguồn, khác độ chi tiết" nhưng thực chất là **ba nguồn độc lập** có thể lệch nhau.
        //   Mã lạ thì `throw` (`CommonGetMixItem_InvalidMixCode`) ⇒ ⚪ có guard, đúng.
        // ⚪⚪ **ÂM TÍNH QUAN TRỌNG — `GetNewId` KHÔNG bị hỏng bởi `RollbackSafety`, dù nhìn rất giống lỗi**:
        //   Chuỗi gọi là `CommonGetMixItem` → `myCommon_GetNewId(**_dbMain**, "Seq_Id", "")` → `myUtils_GetSeqRaw`, mà
        //   `_dbMain` **đang trong transaction** và nhánh `Return Good` gọi **`RollbackSafety(_dbMain)`**. Tham số lại tên là
        //   `dbMain_**SeqAutoCommit**` ⇒ thoạt đọc là "truyền nhầm handle, số cấp ra bị rollback ⇒ trùng ID".
        //   Đọc tiếp thân `myUtils_GetSeqRaw` thì thấy nó chạy `insert into Seq_Id values (null); delete … where AutoID = @@Identity;`
        //   `select @@Identity Tid;` — tức **chỉ mượn bộ đếm IDENTITY** làm nguồn số. Mà **IDENTITY của SQL Server KHÔNG
        //   quay lại khi rollback** (đặc tính "identity gap"). ⇒ Rollback **không** cấp lại số cũ ⇒ **không trùng**.
        //   ⇒ Thiết kế này **cố ý dựa vào** tính chất đó, và `delete` giữ cho bảng luôn rỗng. **KHÔNG phải bug.**
        //   📌 Ghi ra vì đây là ca suýt over-claim rõ nhất trong loạt vừa qua: bốn tín hiệu đều chỉ về "lỗi"
        //     (tên tham số, transaction, rollback, `@@Identity`) mà kết luận đúng lại là "an toàn".
        // 🔴 **NHƯNG `strPrefix` THÌ CHẾT THẬT**: `myCommon_GetNewId` nhận `string strPrefix` rồi dựng chuỗi bằng
        //     `string.Format("{0}{1}.{2:000}", **""** /*strPrefix*/, DateTime.Now…, nSeq % 1000)`
        //   ⇒ tham số **bị thay bằng chuỗi rỗng ngay tại chỗ dùng**, chú thích `//strPrefix` nằm ngay cạnh. Mọi nơi
        //   truyền tiền tố đều bị bỏ im lặng (họ #461: tham số đi hết các tầng rồi không ai dùng).
        // ⚠️ Rủi ro còn lại của `GetNewId`: khoá là `yyyyMMdd.HHmmss` + `nSeq % 1000` ⇒ **trùng nếu trong CÙNG một giây
        //   có hai lời gọi mà số thứ tự lệch đúng bội 1000**. Ngưỡng an toàn ≈ 1000 lời gọi/giây.
        // 📌 Mini: `GET /api/dms/wro` giữ 1:1 cả bốn bẫy của nguồn và trả cờ cho từng cái.
        app.MapGet("/api/dms/wro", async (AppDbContext db, ITenantContext t, string? roNo, string? plateNo, string? dealer) =>
        {
            var rn = (roNo ?? "").Trim();
            // Nguồn bóc "LS-" rồi "BG-" bằng Replace (mọi vị trí, không chỉ tiền tố). Giữ nguyên hành vi.
            if (rn.Length > 0) { rn = rn.Replace("LS-", "").Replace("BG-", ""); }
            var qy = db.RepairOrders.Where(r => r.OrgId == t.OrgId);
            if (rn.Length > 0) qy = qy.Where(r => r.RONo == rn);
            if (!string.IsNullOrWhiteSpace(dealer)) { var dl = dealer!.Trim().ToUpperInvariant(); qy = qy.Where(r => r.DealerCode == dl); }
            // Nguồn: INNER join ser_customer + INNER join ser_car ON CarID **và** CusID ⇒ giữ 1:1 (kể cả việc nuốt dòng).
            var joined = from r in qy
                         join cu in db.ServiceCustomers.Where(x => x.OrgId == t.OrgId) on r.CusID equals cu.CusCode
                         join ca in db.ServiceCars.Where(x => x.OrgId == t.OrgId)
                             on new { C = r.CarID, U = r.CusID } equals new { C = ca.CarID, U = ca.CusID }
                         select new { r, cu, ca };
            if (!string.IsNullOrWhiteSpace(plateNo)) { var pl = plateNo!.Trim().ToUpperInvariant(); joined = joined.Where(z => z.ca.PlateNo == pl); }
            var raw = await joined.Take(100).Select(z => new { z.r.RONo, cu = z.cu.CusName, z.ca.PlateNo, z.ca.ModelCode, z.r.CheckInDate, z.r.PlanedDeliveryDate, z.r.ActualDeliveryDate, z.r.Status }).ToListAsync();
            var rows = raw.Select(z => new
            {
                z.RONo, cusName = z.cu, z.PlateNo, modelCode = z.ModelCode,
                // Nguồn convert(...,23) ⇒ chỉ ngày, mất giờ. Giữ 1:1.
                checkInDate = z.CheckInDate?.ToString("yyyy-MM-dd"),
                planedDeliveryDate = z.PlanedDeliveryDate?.ToString("yyyy-MM-dd"),
                actualDeliveryDate = z.ActualDeliveryDate?.ToString("yyyy-MM-dd"),
                rawStatus = z.Status,
                status = DmsWroStatusLabel(z.Status),
            }).ToList();
            return Results.Ok(new
            {
                count = rows.Count, items = rows,
                sourceTop100WithoutOrderBy = "nguon SELECT top 100 ... khong ORDER BY => 100 dong BAT KY, khong lap lai duoc giua hai lan goi",
                sourceJoinsCarByCusIdToo = "nguon join ser_car on r.CarID=car.CarID and r.cusid=car.cusid => xe doi chu thi RO cu BIEN MAT",
                sourceJoinsWithoutDealerCode = "join khong kem DealerCode; #750 cho thay SerCarDelete phai dung DealerCode+CarID => CarID chi duy nhat trong pham vi dai ly => co the ghep cheo dai ly",
                sourceUsesRawNolock = "with(nolock) tho tren ca 4 bang => doi tac DMS doc duoc du lieu chua commit",
                sourceConvertStyle23DropsTime = "convert(nvarchar, ..., 23) => mat gio o ca ba moc thoi gian",
            });
        }).RequireAuthorization();

        app.MapPost("/api/customercare/refresh-dob", async (AppDbContext db, ITenantContext t, string? dealer) =>
        {
            if (string.IsNullOrWhiteSpace(dealer)) return Results.BadRequest(new { error = "Cần mã đại lý." });
            // 📌 NỢ #751: nguồn chỉ `exec dbo.ProcCusToCareDoB @DealerCode=…` — nghiệp vụ nằm TRỌN trong stored procedure,
            //   không có trong mã C#. Không bịa nội dung proc; endpoint này công bố đúng tình trạng đó.
            await Task.CompletedTask;
            return Results.Ok(new
            {
                dealer = dealer!.Trim().ToUpperInvariant(),
                applied = false,
                notPortable = "NO: nghiep vu nam tron trong stored procedure dbo.ProcCusToCareDoB, khong co trong ma C# => MiniHTC chua tai hien duoc",
                sourceNameSaysGetButItWrites = "SerGetToCCare ten la Get nhung chi exec mot proc CAP NHAT roi tra DataSet RONG; bien chua cau lenh con ten strSqlDelete",
                sourceParamHasDoubleAt = "nguon viet @DealerCode=@@DealerCode va bind cap \"@@DealerCode\" => chi chay duoc neu DAL THAY CHUOI, khong phai bind SqlParameter",
                sourceCheckRegionEmpty = "#region // Check rong hoan toan (dang d cua #728)",
            });
        }).RequireAuthorization();

        app.MapPost("/api/partcosts/calculate", async (
            PartCostCalculateDto? dto, AppDbContext db, ITenantContext t) =>
        {
            var fromDate = dto?.FromDate ?? new DateTime(1990, 1, 1);
            var toDate = dto?.ToDate ?? DateTime.Today;
            if (toDate < fromDate) return Results.BadRequest(new { error = "Ngày cuối kỳ phải >= ngày đầu kỳ." });
            // Nguồn chốt mốc cuối kỳ tới HẾT NGÀY: CalculateDateTime = ToDate + " 23:59:59".
            var toDateEndOfDay = toDate.Date.AddDays(1).AddTicks(-1);
            // #992: nguồn `Ser_PartCost_Calculate`/`SerAverageCost` LUÔN nhận và lọc theo `strDealerCode` — port cũ
            // tính gộp CHUNG mọi đại lý trong cùng Org, sai phạm vi so với nguồn khi Org có nhiều đại lý.
            var dealerCode = (dto?.DealerCode ?? "").Trim();
            if (dealerCode.Length == 0) return Results.BadRequest(new { error = "Can DealerCode — nguon Ser_PartCostCalculateGet/SerAverageCost luon loc theo dai ly." });

            var confirmedStockInIds = db.PartStockIns
                .Where(o => o.OrgId == t.OrgId && o.Status == "3" && o.DealerCode == dealerCode)
                .Select(o => o.Id);

            var stockInLines = await (
                from line in db.PartStockInLines.Where(l => l.OrgId == t.OrgId && confirmedStockInIds.Contains(l.StockInId))
                join header in db.PartStockIns.Where(o => o.OrgId == t.OrgId) on line.StockInId equals header.Id
                select new { line.PartCode, line.PartName, line.Quantity, line.Price, Vat = line.VAT, header.StockInDate }).ToListAsync();

            // Giá trị một dòng nhập ĐÃ GỒM THUẾ — đúng biểu thức TGN của nguồn.
            static decimal StockInLineValue(decimal quantity, decimal price, decimal vat)
                => quantity * price + vat * 0.01m * price * quantity;

            var openingLines = stockInLines.Where(l => l.StockInDate < fromDate).ToList();
            var inPeriodLines = stockInLines.Where(l => l.StockInDate >= fromDate && l.StockInDate <= toDateEndOfDay).ToList();

            var partCodes = openingLines.Select(l => l.PartCode).Concat(inPeriodLines.Select(l => l.PartCode)).Distinct().ToList();
            if (partCodes.Count == 0) return Results.Ok(new { calculated = 0, message = "Chưa có phiếu nhập đã duyệt để tính giá vốn." });

            // Nguồn chỉ tính phụ tùng đang hiệu lực (p.IsActive = '1') CỦA ĐÚNG ĐẠI LÝ đang chọn.
            var activeParts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId && p.FlagActive == "1" && p.DealerCode == dealerCode).ToListAsync();
            var partByCode = activeParts.ToDictionary(p => p.PartCode, p => p);

            var now = DateTime.Now;
            int calculated = 0, updated = 0;
            foreach (var partCode in partCodes)
            {
                if (!partByCode.TryGetValue(partCode, out var part)) continue;

                var opening = openingLines.Where(l => l.PartCode == partCode).ToList();
                var inPeriod = inPeriodLines.Where(l => l.PartCode == partCode).ToList();

                var openingQty = opening.Sum(l => l.Quantity);
                var openingValue = opening.Sum(l => StockInLineValue(l.Quantity, l.Price, l.Vat));
                var inQty = inPeriod.Sum(l => l.Quantity);
                var inValue = inPeriod.Sum(l => StockInLineValue(l.Quantity, l.Price, l.Vat));

                var totalQty = openingQty + inQty;
                var totalValue = openingValue + inValue;
                // Nguồn lọc `(op.SLD != 0 or si.SLN != 0)` — vừa bỏ dòng vô nghĩa, vừa CHẶN CHIA 0.
                if (totalQty == 0) continue;

                var averageCost = Math.Round(totalValue / totalQty, 2);
                db.PartCostSnapshots.Add(new PartCostSnapshot
                {
                    OrgId = t.OrgId, PartCode = partCode, DealerCode = dealerCode,   // #992
                    PartName = inPeriod.FirstOrDefault()?.PartName ?? opening.FirstOrDefault()?.PartName,
                    AverageCost = averageCost,
                    OpeningQty = openingQty, OpeningValue = openingValue,
                    InQty = inQty, InValue = inValue,
                    TotalQty = totalQty, TotalValue = totalValue,
                    FromDate = fromDate, ToDate = toDate, Method = "Average", CalculatedAt = now
                });
                part.Cost = averageCost;
                updated++; calculated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                calculated, partsUpdated = updated, fromDate, toDate, dealerCode,
                // ===== #992: `Ser_PartCostCalculateGet` (LIVE, `BizCarSv.Inventory.Stock.cs:4385`) =====
                dealerScopeAddedAt992 = "#992: nguon LUON loc theo strDealerCode (bang Ser_PartCost_Calculate.DealerCode) — port truoc day tinh GOP CHUNG moi dai ly trong cung Org. Nay bat buoc dealerCode + loc ServiceParts/StockIn theo dung dai ly, va ghi DealerCode vao PartCostSnapshot de xem lai lich su/lo tinh gan nhat theo GET /api/report/cost-calculate-history",
                // ===== 🔴🔴🔴 #829 TRẢ LỜI CÂU HỎI BỎ NGỎ Ở #828: `strPartId` CHẾT VÌ HÀM TÍNH CHO **TẤT CẢ** =====
                sourcePartIdIsAcceptedButNeverPassedDown = "#829: SerAverageCost (Inventory.Stock.cs:4225-4339 md5 4e550368) nhan string strPartId trong chu ky nhung loi goi than that la ProcessSaveAverageCost02(ref alParamsCoupleError, strFromDate, strToDate, strDealerCode, strCreatedDate) — KHONG co strPartId. #751 da xac dinh day la VO BOC; nay biet them: tham so ma phu tung KHONG duoc truyen xuong",
                realScopeIsAllPartsOfDealer = "#829 HE QUA THAT: ham tinh lai gia von binh quan cho TOAN BO phu tung cua dai ly trong khoang ngay, KHONG phai cho mot ma. Man hinh cho nguoi dung chon MOT phu tung roi bam Tinh gia von => he thong tinh lai gia von cho TAT CA phu tung trong ky. Voi nghiep vu TIEN, tac dong rong hon nhieu so voi dieu nguoi dung tuong",
                partIdNotEvenInErrorLog = "#829: strPartId cung KHONG vao alParamsCoupleError => khi loi, nhat ky khong ghi ma phu tung nguoi dung chon",
                legacyRemnantOfOlderDesign = "#829: strPartId la TAN DU cua thiet ke cu (tinh theo tung ma). Chu ky con giu, than thi da chuyen sang tinh theo ky + dai ly — khong ai go tham so di",
                twoMachinesVerified829 = "#829 BUOC 3B: md5 chuan hoa SerAverageCost tren may 150 = 4e550368 KHOP laptop",
            });
        }).RequireAuthorization();


        // Giá vốn hiện tại theo mã PT (snapshot mới nhất mỗi mã).
        app.MapGet("/api/partcosts", async (AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            var qry = db.PartCostSnapshots.Where(x => x.OrgId == t.OrgId);
            // #992: PartCostSnapshot nay co DealerCode — loc theo dai ly de tranh gop nham hai dai ly cung ma PT.
            if (!string.IsNullOrWhiteSpace(dealerCode)) qry = qry.Where(x => x.DealerCode == dealerCode);
            var snaps = await qry.AsNoTracking().ToListAsync();
            var rows = snaps.GroupBy(x => new { x.PartCode, x.DealerCode }).Select(g => g.OrderByDescending(x => x.Id).First())
                .Select(x => new { x.PartCode, x.PartName, x.DealerCode, x.AverageCost, x.OpeningQty, x.OpeningValue, x.InQty, x.InValue, x.TotalQty, x.TotalValue, x.FromDate, x.ToDate, calculatedAt = x.CalculatedAt.ToString("yyyy-MM-dd HH:mm"), x.Method })   // #1267 §12
                .OrderBy(x => x.PartCode).ToList();
            return Results.Ok(new { count = rows.Count, rows });
        }).RequireAuthorization();


        // ===== 🔴 #1504 GIÁ VỐN BÌNH QUÂN THEO LÔ NHẬP — `Ser_PartAverCostGet` =====
        // Nguồn: `BizCarSv.Inventory.Stock.cs:4320 Ser_PartAverCostGet` → thân thật `BuildGetAverageCost01` (`:3658`).
        //   LIVE (WS `HTCWSCarSv/WSCarSv.asmx.cs` gọi bản trần). Endpoint: `GET /api/partcosts/average`.
        // ⚠️ GREP TRƯỚC: MiniHTC có `/api/partcosts` (đọc `PartCostSnapshot` = `Ser_PartCost_Calculate`, bình quân
        //   THEO KỲ) nhưng **KHÔNG** có route nào đọc bảng `Ser_PartCost` (bình quân theo LÔ NHẬP). Hai bảng KHÁC
        //   nhau (bài học #538) — đây là GAP thật, thêm entity `PartCost` + DbSet + Seeder.
        //
        // 🔴 Nguồn SELECT `t.*` (cả bảng `Ser_PartCost`) + cột ECHO từ join (bài học #539/#542):
        //   `isnull(sb.InStockQuantity,0) InStockQuantity` (join `ser_inv_StockBalance`),
        //   `p.PartCode` + `p.VieName` + `p.Unit` + `p.Model` (join `ser_mst_part`).
        // 🔴 `BuildGetAverageCost01` lấy **mốc giá vốn MỚI NHẤT** mỗi phụ tùng: `Row_Number() over (PARTITION BY
        //   PartID ORDER BY CreatedDate DESC)` rồi lọc `rn = 1` ⇒ port `GroupBy(PartID).OrderByDescending(CreatedDate).First()`.
        // ⚠️ Bộ lọc `strDealerCode`/`strPartCode`/`strPartID` qua `BuildClause`; `strPartCode` lọc trên `p.PartCode`
        //   (bảng master), KHÔNG phải `t.PartCode` (bảng giá vốn không có cột PartCode).
        // ⚠️ Nguồn KHÔNG có `ORDER BY` ở câu kết quả ⇒ port sắp tường minh theo `PartCode`.
        app.MapGet("/api/partcosts/average", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? partCode, string? partId) =>
        {
            var qy = db.PartCosts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(partId)) qy = qy.Where(x => x.PartID == partId!.Trim());
            var all = await qy.AsNoTracking().ToListAsync();
            // Mốc giá vốn MỚI NHẤT mỗi PartID (Row_Number PARTITION BY PartID ORDER BY CreatedDate DESC, rn=1).
            var latest = all.GroupBy(x => x.PartID ?? "")
                .Select(g => g.OrderByDescending(x => x.CreatedDate).ThenByDescending(x => x.Id).First())
                .ToList();

            // Join ser_mst_part (PartCode/VieName/Unit/Model) theo PartID.
            var partIds = latest.Select(x => x.PartID).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var parts = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && x.PartID != null && partIds.Contains(x.PartID!)).AsNoTracking().ToListAsync();
            var partByPartId = parts.GroupBy(x => x.PartID!).ToDictionary(g => g.Key, g => g.First());
            // Lọc theo PartCode (trên bảng master p.PartCode).
            if (!string.IsNullOrWhiteSpace(partCode))
            {
                var pc = partCode!.Trim();
                latest = latest.Where(x => x.PartID != null && partByPartId.TryGetValue(x.PartID!, out var p) && p.PartCode == pc).ToList();
            }

            // Join ser_inv_StockBalance (InStockQuantity) theo PartCode.
            var codes = latest.Select(x => x.PartID).Where(x => x != null && partByPartId.ContainsKey(x!))
                .Select(x => partByPartId[x!].PartCode).Distinct().ToList();
            var stockByPart = await db.PartStocks.Where(x => x.OrgId == t.OrgId && codes.Contains(x.PartCode))
                .GroupBy(x => x.PartCode).Select(g => new { PartCode = g.Key, InStock = g.Sum(x => x.OnHand) }).ToListAsync();
            var stockMap = stockByPart.ToDictionary(x => x.PartCode, x => x.InStock);

            var items = latest.Select(x =>
            {
                var p = x.PartID != null && partByPartId.TryGetValue(x.PartID!, out var pp) ? pp : null;
                return new
                {
                    x.Id, x.DealerCode, x.PartID, x.StockInID, x.AverageCost,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
                    partCode = p?.PartCode,
                    vieName = p?.PartName,
                    unit = p?.Unit,
                    model = p?.Model,
                    inStockQuantity = p != null && stockMap.TryGetValue(p.PartCode, out var q) ? q : 0m,
                };
            }).OrderBy(x => x.partCode).ToList();
            return Results.Ok(new
            {
                count = items.Count, items,
                tableName = "Ser_PartCost",
                notTheSameAs = "PartCostSnapshot (Ser_PartCost_Calculate, binh quan THEO KY) — hai bang khac nhau (bai hoc #538)",
                sourceSelectsWholeTable = "t.* (ca bang Ser_PartCost) + cot ECHO tu join — bai hoc #539/#542",
                latestPerPart = "Row_Number() over (PARTITION BY PartID ORDER BY CreatedDate DESC), loc rn=1 => moc gia von MOI NHAT moi phu tung",
                partCodeFilterOnMaster = "strPartCode loc tren p.PartCode (bang master ser_mst_part), KHONG phai t.PartCode (bang gia von khong co cot PartCode)",
                sourceHasNoOrderBy = "cau ket qua nguon KHONG co order by — port sap tuong minh theo PartCode",
            });
        }).RequireAuthorization();


        // #992: `Ser_PartCostCalculateGet` (LIVE, `BizCarSv.Inventory.Stock.cs:4385`) — TRẢ 2 BẢNG như nguồn:
        // TOÀN BỘ lô tính (theo đại lý, mới nhất trước) + lô GẦN NHẤT riêng (nguồn `TOP(1) ... order by CalculateDateTime DESC`).
        // Nguồn đọc bảng `Ser_PartCost_Calculate` (1 dòng/lô); MiniHTC lưu 1 dòng/PHỤ TÙNG mỗi lô (PartCostSnapshot)
        // nên "1 lô" ở đây là GOM theo (dealerCode, CalculatedAt) — cùng thời điểm tính = cùng 1 lần bấm "Tính giá vốn".
        app.MapGet("/api/report/cost-calculate-history", async (AppDbContext db, ITenantContext t, string dealerCode) =>
        {
            var dc = (dealerCode ?? "").Trim();
            if (dc.Length == 0) return Results.BadRequest(new { error = "Can dealerCode." });
            var rows = await db.PartCostSnapshots.Where(x => x.OrgId == t.OrgId && x.DealerCode == dc).AsNoTracking().ToListAsync();
            var batches = rows.GroupBy(x => x.CalculatedAt)
                .Select(g => new { calculatedAt = g.Key, fromDate = g.First().FromDate, toDate = g.First().ToDate, partsCount = g.Count() })
                .OrderByDescending(x => x.calculatedAt).ToList();
            return Results.Ok(new
            {
                dealerCode = dc, count = batches.Count, batches,
                latestBatch = batches.FirstOrDefault(),
            });
        }).RequireAuthorization();


        // Lịch sử tính giá vốn 1 mã PT (các lần tính theo thời gian).
        app.MapGet("/api/report/cost-history", async (AppDbContext db, ITenantContext t, string partCode, string? dealerCode) =>
        {
            var code = (partCode ?? "").Trim();
            if (code == "") return Results.BadRequest(new { error = "Cần mã phụ tùng." });
            var qry = db.PartCostSnapshots.Where(x => x.OrgId == t.OrgId && x.PartCode == code);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qry = qry.Where(x => x.DealerCode == dealerCode);   // #992
            var rows = await qry.OrderByDescending(x => x.Id)
                .Select(x => new { x.DealerCode, x.AverageCost, x.OpeningQty, x.OpeningValue, x.InQty, x.InValue, x.TotalQty, x.TotalValue, x.FromDate, x.ToDate, x.Method, calculatedAt = x.CalculatedAt.ToString("yyyy-MM-dd HH:mm") }).ToListAsync();
            return Results.Ok(new { partCode = code, count = rows.Count, rows });
        }).RequireAuthorization();


        // ===== Đặt hàng tồn kho tối ưu (report tái-dùng ServiceStockOut — port 1:1 FrmQLDathangtonkhotoiuu, TCMotor) =====
        // Nhu cầu bình quân tháng (MAD) = trung bình SL xuất 6 tháng gần nhất; phân nhóm ABC theo tỉ trọng nhu cầu; đề xuất đặt hàng.
        app.MapGet("/api/report/optimal-reorder", async (AppDbContext db, ITenantContext t, decimal? leadFactor) =>
        {
            var factor = leadFactor is > 0 and <= 12 ? leadFactor.Value : 1.5m; // hệ số thời gian giao + an toàn
            var now = DateTime.Now;
            var startMonth = new DateTime(now.Year, now.Month, 1).AddMonths(-5); // đầu tháng của 6 tháng gần nhất (gồm tháng này)
            var confirmedIds = db.PartStockOuts.Where(o => o.OrgId == t.OrgId && o.Status == "3" && o.StockOutDate >= startMonth)
                .Select(o => new { o.Id, o.StockOutDate });
            var lines = await (from l in db.PartStockOutLines.Where(x => x.OrgId == t.OrgId)
                               join o in confirmedIds on l.StockOutId equals o.Id
                               select new { l.PartCode, l.Quantity, date = o.StockOutDate }).ToListAsync();
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId).Select(p => new { p.PartCode, p.PartName, p.Quantity, p.MinQuantity }).ToListAsync();
            var pMap = parts.ToDictionary(p => p.PartCode, p => p);
            // Gom theo mã PT + 6 rổ tháng (index 0 = 5 tháng trước ... 5 = tháng này).
            int MonthIdx(DateTime d) => (d.Year - startMonth.Year) * 12 + (d.Month - startMonth.Month);
            var byPart = lines.GroupBy(l => l.PartCode).Select(g =>
            {
                var buckets = new decimal[6];
                foreach (var l in g) { var i = MonthIdx(l.date); if (i >= 0 && i < 6) buckets[i] += l.Quantity; }
                var total = buckets.Sum();
                var mad = Math.Round(total / 6m, 2);
                var months = g.Where(x => x.Quantity > 0).Select(x => new DateTime(x.date.Year, x.date.Month, 1)).Distinct().Count();
                pMap.TryGetValue(g.Key, out var p);
                var cur = p?.Quantity ?? 0m;
                var target = Math.Ceiling(mad * factor);
                var suggest = Math.Max(0, target - cur);
                return new { partCode = g.Key, partName = p?.PartName, buckets, total6mo = total, mad, freq = months, current = cur, target, suggestOrder = suggest };
            }).OrderByDescending(x => x.total6mo).ToList();
            // Phân nhóm ABC theo tỉ trọng lũy kế nhu cầu.
            var grand = byPart.Sum(x => x.total6mo);
            decimal cum = 0;
            var rows = byPart.Select(x =>
            {
                cum += x.total6mo;
                var share = grand > 0 ? cum / grand : 0;
                var icc = share <= 0.7m ? "A" : share <= 0.9m ? "B" : "C";
                return new { x.partCode, x.partName, x.buckets, x.total6mo, x.mad, x.freq, x.current, x.target, x.suggestOrder, icc };
            }).ToList();
            return Results.Ok(new { count = rows.Count, needOrder = rows.Count(r => r.suggestOrder > 0), totalSuggest = rows.Sum(r => r.suggestOrder), leadFactor = factor, rows });
        }).RequireAuthorization();


        // ===== File đính kèm đề nghị bảo hành (WarrantyAttachment — port 1:1 FrmROAttachment, TCMotor) =====
        app.MapGet("/api/warrantyclaims/{id}/attachments", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { id });
            var files = await db.WarrantyAttachments.Where(a => a.OrgId == t.OrgId && a.ServiceWarrantyClaimId == id).OrderBy(a => a.Id)
                .Select(a => new { a.Id, a.FileName, a.FileNote, createdAt = a.CreatedAt.ToString("yyyy-MM-dd HH:mm") }).ToListAsync();
            return Results.Ok(new { c.ROWNo, count = files.Count, files });
        }).RequireAuthorization();


        app.MapPost("/api/warrantyclaims/{id}/attachments", async (long id, WarrantyAttachmentDto dto, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { id });
            var fn = (dto.FileName ?? "").Trim();
            if (fn == "") return Results.BadRequest(new { error = "Cần tên file đính kèm." });
            var a = new WarrantyAttachment { OrgId = t.OrgId, ServiceWarrantyClaimId = id, FileName = fn, FileNote = dto.FileNote };
            db.WarrantyAttachments.Add(a); await db.SaveChangesAsync();
            return Results.Ok(new { a.Id, a.FileName });
        }).RequireAuthorization();


        app.MapDelete("/api/warrantyclaims/{id}/attachments/{attId}", async (long id, long attId, AppDbContext db, ITenantContext t) =>
        {
            var a = await db.WarrantyAttachments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ServiceWarrantyClaimId == id && x.Id == attId);
            if (a is null) return Results.NotFound(new { attId });
            db.WarrantyAttachments.Remove(a); await db.SaveChangesAsync();
            return Results.Ok(new { deleted = attId });
        }).RequireAuthorization();


        // ===== 🔴 #303 BÁO CÁO CHẤP THUẬN BẢO HÀNH — viết lại theo bản LIVE =====
        // TRACE TWIN: `SerWarrantyAcceptRpt` có **MƯỜI** biến thể trong 2 file. WS gọi đúng bốn:
        //   `_New20230417` (`WarrantyReport.cs:14575`) · `_GetAll` (:14083) · `_GetAll_WH` (:14329) ·
        //   `_WH_New20230417` (`WH.cs:20271`). Sáu bản còn lại CHẾT — trong đó `SerWarrantyAcceptRpt_WH`
        //   (`WH.cs:19248`) chính là chỗ sweep #302 chỉ tới. Lại một lần nữa: sweep chỉ VỊ TRÍ, không chỉ THẨM QUYỀN.
        //
        // ⚠️ Báo cáo cũ ở đây là **hàng tự chế** (gộp theo đại lý, lấy `claim.Amount`). Nguồn KHÔNG làm vậy:
        //   nó dựng từng DÒNG công + DÒNG phụ tùng rồi mới ra tiền. Nay port đúng.
        //
        // 🔴 CÔNG THỨC TIỀN (khác nhau giữa hai loại dòng — **`Quantity` CHỈ nhân cho phụ tùng**):
        //   `ServicePrice = Factor*Price + Factor*Price*VAT*0.01`
        //   `PartPrice    = Factor*Price*Quantity + Factor*Price*Quantity*VAT*0.01`
        //   (VAT là **phần trăm**, nhân 0.01 — không phải hệ số 0..1.)
        //
        // 🔴 FULL OUTER JOIN công ⟗ phụ tùng theo ROWID: đề nghị **chỉ có công** hoặc **chỉ có phụ tùng** vẫn phải
        //   ra báo cáo. Dùng inner join là mất hẳn hai nhóm đó. Bên thiếu ⇒ tiền = 0 (`ISNULL(...,0)`).
        //
        // 🔴 CHỈ LẤY **MỘT DÒNG ĐẠI DIỆN** mỗi đề nghị: `top 1 itemid where ROWSerType = 'CVC'` (công chính) và
        //   `top 1 itemid where ROWPartType = 'PTC'` (phụ tùng chính) — nhưng **TIỀN thì cộng TOÀN BỘ** các dòng.
        //   Hai việc khác nhau: tên/mã hiển thị lấy dòng chính, số tiền lấy tổng.
        //
        // ⚠️ Lọc trạng thái đặt ở **ĐẦU ĐỀ NGHỊ** (`rwr.WarrantyStatus = 'ACCE'`). Ở mức DÒNG, nguồn đã
        //   **comment mất** `--AND rwrs.WarrantyStatus = 'ACCE'` ⇒ đề nghị đã chấp thuận thì **MỌI dòng đều tính**,
        //   kể cả dòng có trạng thái riêng khác. Giữ đúng (đây là dòng ACTIVE, luật B).
        //
        // ⚠️ Lọc ngày duyệt của nguồn là `convert(char(10), rwr.ApprovedDate, 120)` ⇒ **so CHUỖI yyyy-MM-dd**,
        //   không phải khoảng datetime. ⚠️ Lọc `VAT` là MỘT tham số áp cho **CẢ HAI** bảng dòng (`rwrs.VAT` và `rwrp.VAT`).
        // ===== 🔴 #406 GAP: lọc ngày duyệt của nguồn là **KHOẢNG**, không phải một ngày =====
        // TRACE (đọc thân từng tầng, lệ #400/#405): form `FrmWarrantyReportAcceptRpt`
        //   → `SerROWarrantyReportSerivce.SerWarrantyAcceptRpt(dealer, dateFrom, dateTo, VAT)`
        //   → WS `SerWarrantyAcceptRpt` → biz `SerWarrantyAcceptRpt_New20230417` (`WarrantyReport.cs:14575`).
        //
        // 🔴 **TOÁN TỬ LỌC NẰM Ở TẦNG SERVICE** (lệ #401) — biz chỉ nhận một CHUỖI điều kiện:
        //   `Util.GenDateRangeCondition(from, to)` (`Util.cs:180`) sinh ra **bốn dạng** tuỳ ô nào trống:
        //     cả hai trống → `""` (KHÔNG lọc) · chỉ có `to` → `"<=to"` · chỉ có `from` → `">=from"`
        //     · đủ hai → `">=from|<=to"`   (dấu `|` = AND hai vế, theo cú pháp `SqlUtils.BuildClause`).
        //   Biz áp chuỗi đó lên `convert(char(10), rwr.ApprovedDate, 120)` ⇒ **so sánh CHUỖI**, không phải datetime.
        //   May là `yyyy-MM-dd` xếp thứ tự từ điển trùng thứ tự thời gian nên khoảng vẫn đúng — và form
        //   định dạng bằng `Nonsense.DATE_DB_FORMAT = "yyyy-MM-dd"` (`Constants.cs:120`), **khớp** `char(10)` kiểu 120.
        //   ⚠️ Nếu ai đó đổi `DATE_DB_FORMAT` sang `dd/MM/yyyy` thì bộ lọc **vẫn chạy, vẫn ra kết quả, chỉ là sai** —
        //     so chuỗi không bao giờ báo lỗi kiểu. Đây là lý do port giữ nguyên so-chuỗi thay vì "sửa" thành so ngày.
        //
        // 🔴 Bản port trước (#303) chỉ có `approvedDate` **một ngày, so bằng** ⇒ không diễn đạt được thao tác
        //   thật của form (ô *Ngày duyệt từ* `deMonth` + ô `dateTo`). Nay thêm `from`/`to` đúng 4 dạng trên;
        //   `approvedDate` giữ lại như lối tắt "from = to = ngày đó".
        //
        // 📌 **ĐỐI CHIẾU BẢN `_WH`** (lệ #376/#378 — hậu tố `_WH` KHÔNG mặc nhiên chỉ là đổi CSDL):
        //   diff thân hai hàm LIVE `SerWarrantyAcceptRpt_New20230417` (`WarrantyReport.cs:14575-14938`) vs
        //   `SerWarrantyAcceptRpt_WH_New20230417` (`WH.cs:20271-20632`) = **45 dòng lệch, KHÔNG dòng nào lệch nghiệp vụ**:
        //   `_dbDealer`→`_dbWH`, `Mst_Dealer` bỏ tiền tố `[@strDBName_CommonCenter]`, khác hoa/thường và khoảng trắng,
        //   và **một** `--//[mylock]` bị bỏ trên bảng tạm `#tblFinished`. ⇒ Ở hàm NÀY `_WH` đúng là bản đổi CSDL
        //   thuần tuý — khác hẳn `…_OnlyOneROWID_WH` ở #378 (chỗ đó đổi hẳn điều kiện chọn dòng).
        //   MiniHTC một CSDL ⇒ **không cần tham số `scope`** cho báo cáo này; ghi lại kết luận để lần sau khỏi dò.
        app.MapGet("/api/report/warranty-accept", async (AppDbContext db, ITenantContext t,
            string? dealer, string? approvedDate, string? from, string? to, decimal? vat, string? month) =>
        {
            var q = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId && x.WarrantyStatus == "ACCE");
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer!.Trim().ToUpperInvariant());
            // `month` giữ lại cho client cũ — KHÔNG có trong nguồn, đánh dấu rõ là phần mở rộng.
            if (!string.IsNullOrWhiteSpace(month) && DateTime.TryParse(month + "-01", out var m0))
            {
                var m1 = m0.AddMonths(1);
                q = q.Where(x => x.UpdatedAt >= m0 && x.UpdatedAt < m1);
            }

            var claims = await q.AsNoTracking().ToListAsync();
            // Lọc ngày duyệt: nguồn so CHUỖI `convert(char(10), ApprovedDate, 120)` = "yyyy-MM-dd",
            //   KHÔNG phải khoảng datetime ⇒ lọc sau khi nạp, đúng ngữ nghĩa chuỗi.
            // #406 Bốn dạng của `GenDateRangeCondition`, so **CHUỖI** `yyyy-MM-dd` đúng như nguồn.
            // `approvedDate` (bản #303) = lối tắt "from = to = ngày đó".
            var dFrom = (from ?? approvedDate ?? "").Trim();
            var dTo = (to ?? approvedDate ?? "").Trim();
            if (dFrom.Length > 0) claims = claims
                .Where(x => string.CompareOrdinal(x.ApprovedDate == null ? "" : x.ApprovedDate.Value.ToString("yyyy-MM-dd"), dFrom) >= 0).ToList();
            if (dTo.Length > 0) claims = claims
                .Where(x => string.CompareOrdinal(x.ApprovedDate == null ? "" : x.ApprovedDate.Value.ToString("yyyy-MM-dd"), dTo) <= 0).ToList();
            var ids = claims.Select(c => c.Id).ToList();

            var svcQ = db.WarrantyClaimServiceItems.Where(i => i.OrgId == t.OrgId && ids.Contains(i.ClaimId));
            var partQ = db.WarrantyClaimPartItems.Where(i => i.OrgId == t.OrgId && ids.Contains(i.ClaimId));
            if (vat.HasValue) { svcQ = svcQ.Where(i => i.VAT == vat.Value); partQ = partQ.Where(i => i.Vat == vat.Value); }
            var svcItems = await svcQ.AsNoTracking().ToListAsync();
            var partItems = await partQ.AsNoTracking().ToListAsync();

            var svcByClaim = svcItems.GroupBy(i => i.ClaimId).ToDictionary(g => g.Key, g => g.ToList());
            var partByClaim = partItems.GroupBy(i => i.ClaimId).ToDictionary(g => g.Key, g => g.ToList());

            // Chữ hoa đầu, phần còn lại chữ thường — đúng nguồn:
            //   upper(substring(X,1,1)) + lower(substring(X,2,len(X)))
            static string? TitleOne(string? v)
                => string.IsNullOrWhiteSpace(v) ? v : char.ToUpperInvariant(v![0]) + v.Substring(1).ToLowerInvariant();

            var rows = new List<WarrantyAcceptRptRow>();
            // FULL OUTER JOIN: duyệt hợp của hai tập khoá đề nghị có dòng, cộng cả đề nghị không có dòng nào
            //   (nguồn dùng RIGHT JOIN #tbl_RO_Customer nên đề nghị trống vẫn còn mặt).
            foreach (var c in claims)
            {
                var svs = svcByClaim.TryGetValue(c.Id, out var s1) ? s1 : new List<WarrantyClaimServiceItem>();
                var pts = partByClaim.TryGetValue(c.Id, out var p1) ? p1 : new List<WarrantyClaimPartItem>();
                if (svs.Count == 0 && pts.Count == 0 && vat.HasValue) continue;   // lọc VAT loại sạch hai bên

                decimal servicePrice = svs.Sum(i => (i.Factor ?? 0) * (i.Price ?? 0) + (i.Factor ?? 0) * (i.Price ?? 0) * (i.VAT ?? 0) * 0.01m);
                decimal partPrice = pts.Sum(i => i.Factor * i.Price * i.Quantity
                                                + i.Factor * i.Price * i.Quantity * i.Vat * 0.01m);

                // dòng ĐẠI DIỆN: công chính CVC, phụ tùng chính PTC (top 1 theo Id — nguồn dùng top 1 itemid)
                var mainSvc = svs.Where(i => i.ROWSerType == "CVC").OrderBy(i => i.Id).FirstOrDefault();
                var mainPart = pts.Where(i => i.RowPartType == "PTC").OrderBy(i => i.Id).FirstOrDefault();

                // ItemCode: mã PHỤ TÙNG thắng, mã dịch vụ là dự phòng (Isnull(svp.PartCode, svs.sercode))
                var itemCode = mainPart?.PartCode ?? mainSvc?.SerCode;
                var itemName = TitleOne(mainPart?.PartName ?? mainSvc?.SerName);

                rows.Add(new WarrantyAcceptRptRow(
                    c.Id, c.ROWNo, c.RONo, c.Vin, c.DealerCode, c.ApprovedDate,
                    itemCode, itemName,
                    mainPart?.PartCode, mainPart?.PartName, mainPart?.Quantity,
                    mainSvc?.SerCode, mainSvc?.SerName, mainSvc?.StdManHour,
                    servicePrice, partPrice, servicePrice + partPrice,
                    // ItemIndex của nguồn: "1" = phụ tùng, "2" = công — dùng để sắp xếp lưới.
                    mainPart is not null ? "1" : "2",
                    svs.Count, pts.Count));
            }
            // Đúng nguồn: ORDER BY RONo, ItemIndex.
            rows = rows.OrderBy(r => r.RONo).ThenBy(r => r.ItemIndex).ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                grandServicePrice = rows.Sum(r => r.ServicePrice),
                grandPartPrice = rows.Sum(r => r.PartPrice),
                note = "Tiền = TỔNG mọi dòng; mã/tên lấy DÒNG CHÍNH (CVC/PTC). Lọc ACCE đặt ở đầu đề nghị, "
                     + "KHÔNG lọc ở mức dòng (nguồn đã comment mất điều kiện đó).",
                rows,
            });
        }).RequireAuthorization();


        // ===== 🔴 #406 KẾT XUẤT EXCEL BÁO CÁO CHẤP THUẬN BẢO HÀNH — **MỌI ĐẠI LÝ** =====
        // Nguồn: `FrmWarrantyReportAcceptRpt.btnExportExcel_Click` →
        //   `SerWarrantyAcceptRptAllDealer(from, to, bFlagWH)` (`SerROWarrantyReportSerivce.cs:1393`).
        // ⚠️ Hàm này **KHÔNG có biz riêng**: nó gọi đúng WS `SerWarrantyAcceptRpt` như nút xem báo cáo,
        //   chỉ khác **hai tham số**: `strDealerCodeConditionList = ""` (⇒ **mọi đại lý**) và VAT = `""` (⇒ không lọc VAT).
        //   Tức "báo cáo toàn hệ thống" ở đây chỉ là *bỏ trống ô đại lý* — không phải một truy vấn khác.
        //
        // 🔴 SỐ LIỆU **KHÔNG GIỐNG** lưới trên màn, dù cùng nguồn — form nhào lại trước khi ghi file:
        //   1. `TOTALAMOUNT = Math.Round(partPrice + servicePrice, MidpointRounding.AwayFromZero)`
        //      ⇒ **làm tròn về SỐ NGUYÊN**, nửa lẻ làm tròn RA XA số 0. Chú thích nguồn nói thẳng lý do:
        //        *"làm tròn dữ liệu cột total để khớp dữ liệu các column và TotalAmount.Summary"*.
        //      ⚠️ Cộng-rồi-làm-tròn ⇒ **tổng cột Excel ≠ tổng tiền thật** khi có phần lẻ; đây là chủ đích của nguồn.
        //   2. `CusRequest` bỏ `-` `'` và **xuống dòng**; `CarStatus` bỏ `-` `'` và **TOÀN BỘ khoảng trắng**
        //      ⇒ *"Xe không nổ máy"* thành *"Xekhôngnổmáy"* trong file Excel. Đọc rất khó nhưng là hành vi thật.
        //   3. Cả hai cột **cắt còn 255 ký tự** sau khi dọn.
        //   4. Bỏ hẳn hai cột `ROWID` và `ROWNo`, rồi `SetOrdinal` ép **thứ tự cột cố định**.
        // ⚠️ `BulletinNoHMC` có trong lưới nhưng dòng `SetOrdinal` của nó **đã bị comment** ⇒ **không** ra file (luật B).
        // 📌 (#502b CẬP NHẬT) `WARRANTYSTATUSTEXT` đã trả; nay chỉ còn `HTCROWNo` ⇒ trả `null` và báo `columnsNotModelled`,
        //   thay vì bịa giá trị cho đủ cột.
        // ===== 🔴 #407 CÙNG BÁO CÁO, **HAI HÌNH DẠNG KẾT QUẢ KHÁC HẲN NHAU** =====
        // TRACE (đọc thân WS TRƯỚC, lệ #405): form `FrmWarrantyReportAcceptRpt.PrintDtl` →
        //   `SerWarrantyAcceptRpt_GetAll(dealer, from, to, VAT)` → WS `SerWarrantyAcceptRpt_GetAll`
        //   (`WSCarSv.asmx.cs:19912`) → biz `SerWarrantyAcceptRpt_GetAll` (`WarrantyReport.cs:14083`).
        //   ⚠️ Ở đây WS gọi bản **KHÔNG hậu tố** — khác hẳn nút xem báo cáo (#406) gọi `_New20230417`.
        //     Cùng một màn, hai nút, hai quy ước đặt tên. Chỉ đọc thân WS mới biết.
        //
        // 🔴 `_GetAll` **KHÔNG phải** `SerWarrantyAcceptRpt` + "lấy tất cả đại lý". Nó là **báo cáo MỨC DÒNG**:
        //   · Bản #406 gộp mỗi đề nghị thành **một dòng** (`#tbl_rowr_tmp` full outer join + `sum`),
        //     lấy mã/tên của dòng chính rồi cộng tiền.
        //   · Bản `_GetAll` **bỏ hẳn khối gộp đó** ⇒ trả **từng dòng công và từng dòng phụ tùng**, mỗi dòng
        //     một mã, một mức VAT, một số tiền riêng.
        //   ⇒ Hai báo cáo cùng bộ lọc cho ra **số dòng khác nhau**; đừng dùng cái này kiểm tra cái kia.
        //
        // 🔴 **INNER JOIN, không phải RIGHT JOIN** (khác #406): `_GetAll` nối `#tbl_RO_Customer` với bảng dòng bằng
        //   `inner join` ⇒ **đề nghị đã duyệt nhưng KHÔNG có dòng nào sẽ BIẾN MẤT** khỏi báo cáo chi tiết,
        //   trong khi vẫn **hiện** ở báo cáo tổng (bản #406 dùng `RIGHT JOIN #tbl_RO_Customer` giữ chúng lại).
        //   Đây là lý do thật khiến tổng hai màn lệch nhau — không phải lỗi cộng tiền.
        //
        // 🔴 **`rankType` — thứ tự ưu tiên trong một RO**, chỉ có ở bản này:
        //   công: `CVC`→`1` · `CVPSN`→`2` · còn lại→`3`;  phụ tùng: `PTC`→`1` · `PTTT`→`2` · `VTP`→`3` · còn lại→`4`.
        //   Sắp xếp cuối: `order by RONo asc, ItemIndex DESC, rankType asc` — `ItemIndex` **giảm dần** nên
        //   `2` (Công) đứng TRƯỚC `1` (Phụ tùng). Đọc lướt rất dễ đảo ngược chỗ này.
        //
        // ⚠️ `PartPrice` của dòng công (và `ServicePrice` của dòng phụ tùng) là `''` — **chuỗi rỗng, KHÔNG phải NULL**.
        //   Nên `isnull(t.PartPrice, 0.0)` ở dòng tổng **không bao giờ kích hoạt**; số 0 có được là nhờ SQL Server
        //   ép ngầm `''` → 0 khi hợp kiểu UNION. Guard chống NULL ở đây là **guard chết**.
        // ⚠️ `order by RONo, ItemIndex` đặt trong câu `SELECT … INTO #tbl_part_tmp` — ORDER BY trên SELECT INTO
        //   **không bảo đảm thứ tự gì cả**; thứ tự thật do câu SELECT cuối quyết định. Dòng thừa.
        // ⚠️ `--AND rwrs.WarrantyStatus = 'ACCE'` bị comment ở **cả hai** nhánh (giống #303): lọc ACCE chỉ đặt ở
        //   **đầu đề nghị**, mọi dòng con đều được tính. Giữ 1:1 (luật B).
        // ⚠️ WS đặt `strFunctionName = "SerWarrantyAcceptRpt"` (KHÔNG có `_GetAll`) ⇒ **nhật ký và phân quyền của
        //   nút này ghi dưới tên nút kia**. Tra log theo tên hàm sẽ lẫn hai nút vào nhau.
        // 📌 Bản `_GetAll_WH` (`WarrantyReport.cs:14329` — nằm cùng file, KHÔNG ở `WH.cs`): diff 24 dòng,
        //   **không dòng nào lệch nghiệp vụ** (`_dbDealer`→`_dbWH`, `Mst_Dealer` bỏ tiền tố). Không cần `scope`.
        // ===== 🔴 #409 Ô CHỌN ĐẠI LÝ LỌC THEO **NGÀY TẠO**, CÒN BÁO CÁO LỌC THEO **NGÀY DUYỆT** =====
        // TRACE (thân WS trước, lệ #405): `FrmWarrantyReportAcceptRpt.Init()` →
        //   `Ser_ROWarrantyReportHTCDealer_Get(deMonth.ToString("yyyy-MM"), bFlagWH)` (`…Serivce.cs:1528`)
        //   → WS `Ser_ROWarrantyReportHTCDealer_Get` (`WSCarSv.asmx.cs:20198`)
        //   → biz `Ser_ROWarrantyReportHTCDealer_Get` (`WarrantyReport.cs:18448`).
        //
        // 🔴 **BẤT ĐỐI XỨNG THẬT SỰ CỦA MÀN NÀY**: ô *Ngày duyệt từ* (`deMonth`) vừa nạp danh sách đại lý,
        //   vừa là mốc lọc báo cáo — nhưng **hai bên lọc trên HAI CỘT KHÁC NHAU**:
        //     · Nạp combo : `convert(char(7), td.**CreatedDate**, 120) = 'yyyy-MM'`
        //     · Báo cáo   : `convert(char(10), rwr.**ApprovedDate**, 120)` trong khoảng (#406)
        //   ⇒ Đề nghị **tạo tháng trước, duyệt tháng này**: đại lý đó **KHÔNG có trong danh sách chọn**,
        //     dù báo cáo của nó có dữ liệu. Người dùng không tìm thấy đại lý và kết luận "tháng này không có".
        //   ⇒ Ngược lại, đại lý **tạo tháng này nhưng chưa duyệt xong** vẫn hiện trong combo rồi cho ra
        //     báo cáo **rỗng**. Cả hai chiều đều im lặng.
        //   📌 Giữ 1:1 (lọc theo ngày TẠO) và trả kèm `dealersByApprovedDate` + `mismatch` để nhìn thấy lệch.
        //
        // ⚠️ **NGOẠI LỆ của lệ #401**: lần này toán tử **KHÔNG** nằm ở tầng service — form truyền chuỗi
        //   `yyyy-MM` **trần**, và chính **BIZ** ghép dấu bằng: `BuildClause(…, "=" + strMonthConditionList, …)`.
        //   ⇒ Vị trí toán tử **không có quy luật cố định**; phải đọc cả hai tầng, đừng suy từ hàm khác.
        // ⚠️ Dùng `with(nolock)` **viết thẳng**, không phải dấu `--//[mylock]` ⇒ chấp nhận đọc bẩn.
        // ⚠️ Tên hàm WH là `_GetWH` (**không** phải `_Get_WH`) — lại một quy ước đặt tên nữa trong cùng file.
        //   Diff hai thân: chỉ đổi CSDL, **không lệch nghiệp vụ** ⇒ không cần `scope`.
        // ===== 🔴🔴🔴 #779 `Ser_ROWarrantyReportHTCDealer_Get` ↔ `_GetWH` — TOÁN TỬ "=" NỐI CỨNG LÀM MẤT LỰA CHỌN "MỌI THÁNG" =====
        // `WarrantyReport.cs:18448-18572` md5 `536f931f` (116 dòng) ↔ `:18573-18698` md5 `33303d14` (117 dòng).
        // DIFF trọn hàm: chỉ khác **handle** (`_dbDealer` vs `_dbWH`), **nguồn `Mst_Dealer`** (CommonCenter vs cục bộ),
        // tên hàm/mã lỗi và **một khác biệt khoảng trắng** ⇒ cặp này **lành về nghiệp vụ** (khác cặp ở #771).
        //
        // 🔴🔴🔴 **`"=" + strMonthConditionList` — BỎ TRỐNG THÁNG THÌ BÁO CÁO RỖNG, KHÔNG PHẢI "MỌI THÁNG"**
        //   Cả hai bản viết:
        //     `BuildClause("and", "convert(char(7), td.CreatedDate, 120)", **"=" + strMonthConditionList**, "@p", ref alParamsCoupleSql)`
        //   Nối cứng toán tử `=` vào **trước** giá trị là cách quen thuộc để `BuildClause` **không bỏ im lặng** điều kiện (#410).
        //   Nhưng đọc thân `BuildClause` (`CommonUtils/DataUtils.cs:1074`) mới thấy hệ quả thật:
        //     `if (strConditionList == null) return "";`
        //     `strConditionList = strConditionList.Trim().ToUpper();`
        //     `if (strConditionList.Length < 1) return "";`   ← **chỉ bỏ điều kiện khi chuỗi RỖNG**
        //   Với `"=" + ""` (hoặc `"=" + null`, C# nối `null` thành `""`) thì chuỗi là `"="` ⇒ **Length = 1**, **không rỗng**
        //   ⇒ đi tiếp, `StartsWith("=")` ⇒ sinh `and convert(char(7), td.CreatedDate, 120) = @p0` với **`@p0` là chuỗi rỗng**
        //   ⇒ **không tháng nào khớp** ⇒ **báo cáo trả RỖNG**.
        //   ⇒ Và vì `"="` **luôn** được nối vào, **không có cách nào** xin "mọi tháng" qua tham số này — kể cả bỏ trống.
        //   📌 Đây là mặt trái của thủ thuật chống-bỏ-im-lặng: nó **đổi im lặng "trả hết" thành im lặng "trả rỗng"**.
        //     Cùng họ nợ `zonecode-null-vs-empty-filter` đã ghi trong sổ, nhưng lần này **xác minh bằng cách đọc thân
        //     `BuildClause`**, không suy đoán.
        //
        // 🔴 **LỌC THÁNG BẰNG CHUỖI**: `convert(char(7), td.CreatedDate, 120)` cho ra `yyyy-MM` ⇒ so **chuỗi** trên một
        //   biểu thức của cột ⇒ **không dùng được index** trên `CreatedDate` ⇒ quét bảng mỗi lần mở báo cáo.
        // 🔴 **`inner join Mst_Dealer` ở CẢ HAI BẢN, nhưng LẤY TỪ HAI NƠI**: bản đại lý đọc
        //   `[@strDBName_CommonCenter].[dbo].Mst_Dealer` (`_strConfig_DBName_**Main**` — lần thứ **năm** gặp tên hằng nói dối,
        //   sau #745/#750/#763/#768), bản kho đọc `Mst_Dealer` **cục bộ** ⇒ nếu danh mục đại lý ở kho thiếu một mã thì
        //   bản `_GetWH` **nuốt dòng** trong khi bản kia vẫn hiện (khuôn đã gặp ở #771).
        // 🔴 `with(nolock)` viết **thô** (không qua marker `--//[mylock]`) ⇒ đọc được dữ liệu chưa commit (họ #752).
        // 📌 Mini: endpoint dưới đây bổ sung cờ, và **cho phép bỏ trống `month` để lấy MỌI tháng** — khác nguồn CÓ CHỦ Ý,
        //   vì ở nguồn lựa chọn đó **không tồn tại**.
        app.MapGet("/api/report/warranty-accept/dealers", async (AppDbContext db, ITenantContext t,
            string? month) =>
        {
            // `WarrantyStatus in ('ACCE')` — chỉ đề nghị ĐÃ CHẤP THUẬN.
            var accepted = await db.ServiceWarrantyClaims
                .Where(x => x.OrgId == t.OrgId && x.WarrantyStatus == "Accepted")
                .Select(x => new { x.DealerCode, x.CreatedAt, x.ApprovedDate })
                .ToListAsync();

            var m = (month ?? "").Trim();
            // So CHUỖI `yyyy-MM` — đúng `convert(char(7), …, 120)` của nguồn.
            var byCreated = accepted
                .Where(x => m.Length == 0 || x.CreatedAt.ToString("yyyy-MM") == m)
                .Select(x => x.DealerCode).Where(d => !string.IsNullOrWhiteSpace(d))
                .Distinct().ToList();
            // Chỉ để ĐỐI CHIẾU — không phải hành vi nguồn.
            var byApproved = accepted
                .Where(x => m.Length == 0
                    || (x.ApprovedDate != null && x.ApprovedDate.Value.ToString("yyyy-MM") == m))
                .Select(x => x.DealerCode).Where(d => !string.IsNullOrWhiteSpace(d))
                .Distinct().ToList();

            var names = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName }).ToListAsync();
            var nameOf = names.GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First().DealerName);

            // `inner join Mst_Dealer` ⇒ mã không có trong danh mục đại lý thì BỊ LOẠI, không hiện lên combo.
            var rows = byCreated.Where(d => nameOf.ContainsKey(d!))
                .Select(d => new { dealerCode = d, dealerName = nameOf[d!] })
                .OrderBy(x => x.dealerCode).ToList();
            var notInMaster = byCreated.Where(d => !nameOf.ContainsKey(d!)).OrderBy(x => x).ToList();

            var missingFromCombo = byApproved.Except(byCreated).OrderBy(x => x).ToList();
            var comboButNoReport = byCreated.Except(byApproved).OrderBy(x => x).ToList();

            return Results.Ok(new
            {
                month = m, count = rows.Count, rows,
                // ===== #779: cặp `Ser_ROWarrantyReportHTCDealer_Get` ↔ `_GetWH` =====
                sourceHardcodesEqualsOperator = "#779: nguon goi BuildClause(..., \"=\" + strMonthConditionList, ...). Doc than BuildClause (DataUtils.cs:1074): chi return rong khi chuoi RONG; \"=\" + \"\" = \"=\" co Length=1 nen KHONG rong => sinh and convert(char(7),CreatedDate,120) = @p0 voi @p0 rong => bao cao RONG chu khong phai moi thang",
                sourceHasNoAllMonthsOption = "#779: vi \"=\" LUON duoc noi vao, KHONG co cach nao xin moi thang qua tham so nay; Mini cho bo trong month = lay tat ca (KHAC NGUON CO CHU Y)",
                sourceFiltersMonthAsString = "#779: convert(char(7), td.CreatedDate, 120) => so CHUOI tren bieu thuc cua cot => khong dung duoc index, quet bang moi lan mo bao cao",
                sourceTwoVersionsReadDealerFromDifferentDb = "#779: ban dai ly doc [@strDBName_CommonCenter].[dbo].Mst_Dealer (= _strConfig_DBName_Main — lan thu NAM sau #745/#750/#763/#768), ban kho doc Mst_Dealer CUC BO => thieu ma o kho thi ban _GetWH nuot dong (khuon #771)",
                sourcePairIsCleanOtherwise = "#779: DIFF tron ham cap Get/_GetWH chi khac handle, nguon Mst_Dealer, ten ham/ma loi va mot khac biet khoang trang => LANH ve nghiep vu, khac cap o #771",
                filterColumnNote = "Danh sách này lọc theo NGÀY TẠO (CreatedDate), trong khi báo cáo lọc theo "
                    + "NGÀY DUYỆT (ApprovedDate) — hai cột khác nhau trên cùng một ô nhập.",
                dealersByApprovedDate = byApproved.OrderBy(x => x),
                missingFromCombo,
                missingFromComboNote = missingFromCombo.Count > 0
                    ? "Các đại lý này CÓ đề nghị được duyệt trong tháng nhưng KHÔNG hiện trong ô chọn "
                      + "(đề nghị tạo từ tháng trước) ⇒ người dùng không chọn được, tưởng là không có dữ liệu."
                    : null,
                comboButNoReport,
                comboButNoReportNote = comboButNoReport.Count > 0
                    ? "Các đại lý này HIỆN trong ô chọn nhưng báo cáo sẽ RỖNG (tạo trong tháng, chưa duyệt xong)."
                    : null,
                notInMaster,
                notInMasterNote = notInMaster.Count > 0
                    ? "Có đề nghị mang mã đại lý KHÔNG nằm trong danh mục Mst_Dealer; inner join của nguồn loại "
                      + "chúng khỏi ô chọn ⇒ dữ liệu đó không ai xem được từ màn này."
                    : null,
                operatorLocationNote = "Toán tử '=' do BIZ ghép (BuildClause(…, \"=\" + month, …)), KHÔNG do tầng "
                    + "service — ngược với các hàm khác cùng màn. Vị trí toán tử không có quy luật cố định.",
                nolockNote = "Nguồn dùng with(nolock) viết thẳng (không phải dấu --//[mylock]) ⇒ chấp nhận đọc bẩn.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/report/warranty-accept/lines", async (AppDbContext db, ITenantContext t,
            string? dealer, string? from, string? to, decimal? vat) =>
        {
            var q = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId && x.WarrantyStatus == "Accepted");
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer!.Trim().ToUpperInvariant());
            var claims = await q.AsNoTracking().ToListAsync();

            // Lọc ngày duyệt: KHOẢNG, so CHUỖI `yyyy-MM-dd` — cùng luật #406.
            string DK(DateTime? d) => d == null ? "" : d.Value.ToString("yyyy-MM-dd");
            var dFrom = (from ?? "").Trim(); var dTo = (to ?? "").Trim();
            if (dFrom.Length > 0) claims = claims.Where(x => string.CompareOrdinal(DK(x.ApprovedDate), dFrom) >= 0).ToList();
            if (dTo.Length > 0) claims = claims.Where(x => string.CompareOrdinal(DK(x.ApprovedDate), dTo) <= 0).ToList();

            var byId = claims.ToDictionary(c => c.Id);
            var ids = claims.Select(c => c.Id).ToList();
            var svcQ = db.WarrantyClaimServiceItems.Where(i => i.OrgId == t.OrgId && ids.Contains(i.ClaimId));
            var partQ = db.WarrantyClaimPartItems.Where(i => i.OrgId == t.OrgId && ids.Contains(i.ClaimId));
            if (vat.HasValue) { svcQ = svcQ.Where(i => i.VAT == vat.Value); partQ = partQ.Where(i => i.Vat == vat.Value); }
            var svcItems = await svcQ.AsNoTracking().ToListAsync();
            var partItems = await partQ.AsNoTracking().ToListAsync();

            var rows = new List<WarrantyAcceptLineRow>();
            // --- Nhánh CÔNG: ItemIndex = "2", PartPrice = 0 (nguồn để '' rồi bị ép về 0).
            foreach (var i in svcItems)
            {
                if (!byId.TryGetValue(i.ClaimId, out var c)) continue;
                var price = (i.Factor ?? 0) * (i.Price ?? 0) + (i.Factor ?? 0) * (i.Price ?? 0) * (i.VAT ?? 0) * 0.01m;
                var rank = i.ROWSerType == "CVC" ? "1" : i.ROWSerType == "CVPSN" ? "2" : "3";
                rows.Add(new WarrantyAcceptLineRow(c.RONo, c.Vin, "Công", i.VAT ?? 0,
                    i.SerCode, i.SerName, price, 0m, price, "2", rank));
            }
            // --- Nhánh PHỤ TÙNG: ItemIndex = "1", ServicePrice = 0. Quantity CHỈ nhân ở nhánh này.
            foreach (var i in partItems)
            {
                if (!byId.TryGetValue(i.ClaimId, out var c)) continue;
                var price = i.Factor * i.Price * i.Quantity + i.Factor * i.Price * i.Quantity * i.Vat * 0.01m;
                var rank = i.RowPartType == "PTC" ? "1" : i.RowPartType == "PTTT" ? "2"
                         : i.RowPartType == "VTP" ? "3" : "4";
                rows.Add(new WarrantyAcceptLineRow(c.RONo, c.Vin, "Phụ tùng", i.Vat,
                    i.PartCode, i.PartName, 0m, price, price, "1", rank));
            }

            // 🔴 ItemIndex sắp GIẢM DẦN ⇒ Công ("2") đứng TRƯỚC Phụ tùng ("1").
            rows = rows.OrderBy(r => r.RONo).ThenByDescending(r => r.ItemIndex).ThenBy(r => r.RankType).ToList();

            // INNER JOIN của nguồn ⇒ đề nghị không có dòng nào bị LOẠI. Đếm ra để thấy chênh với báo cáo tổng.
            var claimsWithLines = rows.Select(r => r.RONo).Distinct().Count();
            var claimsDropped = claims.Count - claims.Count(c => svcItems.Any(i => i.ClaimId == c.Id)
                                                              || partItems.Any(i => i.ClaimId == c.Id));

            return Results.Ok(new
            {
                count = rows.Count,
                acceptedClaims = claims.Count, claimsWithLines, claimsDropped,
                grandServicePrice = rows.Sum(r => r.ServicePrice),
                grandPartPrice = rows.Sum(r => r.PartPrice),
                shapeNote = "Đây là báo cáo MỨC DÒNG (mỗi dòng công / mỗi dòng phụ tùng một bản ghi), KHÁC "
                    + "/api/report/warranty-accept vốn gộp mỗi đề nghị thành MỘT dòng. Số dòng hai bên khác nhau "
                    + "là đúng, không phải lỗi.",
                droppedNote = claimsDropped > 0
                    ? $"{claimsDropped} đề nghị đã duyệt KHÔNG có dòng nào nên bị INNER JOIN loại khỏi báo cáo chi "
                      + "tiết, nhưng VẪN hiện ở báo cáo tổng (bên đó dùng RIGHT JOIN). Đây là nguồn lệch tổng thật sự."
                    : null,
                sortNote = "Sắp xếp: RONo tăng, ItemIndex GIẢM (Công trước Phụ tùng), rankType tăng "
                    + "(công CVC<CVPSN<khác; phụ tùng PTC<PTTT<VTP<khác).",
                deadGuardNote = "Nguồn dùng isnull(PartPrice, 0.0) nhưng giá trị là CHUỖI RỖNG chứ không phải NULL "
                    + "⇒ guard đó không bao giờ kích hoạt; số 0 do SQL ép ngầm '' → 0 khi hợp kiểu UNION.",
                logNameNote = "WS đặt strFunctionName = \"SerWarrantyAcceptRpt\" (thiếu _GetAll) ⇒ nhật ký/phân "
                    + "quyền của nút chi tiết ghi lẫn với nút xem báo cáo.",
                rows,
            });
        }).RequireAuthorization();


        // ===== 🔴 #408 KẾT XUẤT CHI TIẾT — **HAI KIỂU LÀM TRÒN KHÁC NHAU trong CÙNG một dòng** =====
        // Nguồn: `FrmWarrantyReportAcceptRpt.btnExportExcelDtl_Click` (`:703`) →
        //   `SerWarrantyAcceptRptDtlAllDealer(from, to, bFlagWH)` (`SerROWarrantyReportSerivce.cs:1442`).
        // ⚠️ Hàm service này gọi đúng WS `SerWarrantyAcceptRpt_GetAll` của #407, chỉ bỏ trống đại lý và VAT
        //   ⇒ **không có truy vấn mới**. Toàn bộ giá trị của lượt này nằm ở phần form NHÀO LẠI dữ liệu.
        //
        // 🔴 **Ba số tiền trên một dòng, làm tròn theo BA cách — nên chúng KHÔNG cộng khớp nhau**:
        //   1. `ServicePrice` và `PartPrice` bị **ghi đè** bằng `Convert.ToInt32(...)` ⇒ làm tròn **NGÂN HÀNG**
        //      (ties-to-even): `0.5`→`0`, `1.5`→`2`, `2.5`→`2`.
        //   2. `TOTALAMOUNT` tính từ **giá trị GỐC chưa làm tròn** (biến `partPrice`/`servicePrice` mà `TryParse`
        //      lấy ra **TRƯỚC** khi ghi đè), rồi `Math.Round(..., AwayFromZero)` ⇒ làm tròn **RA XA SỐ 0**.
        //   ⇒ Ví dụ công `0.5` + phụ tùng `0.5`: hai cột hiển thị `0` và `0`, cột tổng hiển thị `1`.
        //     Người đọc file thấy **0 + 0 = 1**. Không có lỗi nào được báo — đây là hành vi thật của nguồn.
        //   3. Cột `TOTALPRICE` **do SQL tính** (tổng chính xác, không làm tròn) thì bị **XOÁ khỏi file**
        //      cùng với `RANKTYPE` ⇒ con số đúng duy nhất bị bỏ đi, giữ lại con số đã bị nhào.
        //
        // ⚠️ `Convert.ToInt32` **NÉM OverflowException** khi vượt `2_147_483_647`. Với tiền VNĐ đây không phải
        //   giả thuyết xa vời: một dòng > 2,1 tỷ là **sập cả thao tác kết xuất**, không phải sai một ô.
        //   📌 **CỐ Ý LỆCH NGUỒN**: MiniHTC KHÔNG ném — kẹp giá trị và đếm vào `int32OverflowRows`,
        //     vì một API sập vì dữ liệu thì không nói cho ai biết điều gì; con số đếm thì có.
        // ⚠️ Dòng công có `PartPrice` rỗng ⇒ `double.TryParse("")` **thất bại** ⇒ nhánh ghi đè **không chạy**,
        //   và biến cục bộ giữ nguyên `0`. Vô tình đúng, nhưng đúng do `TryParse` hỏng chứ không do guard nào.
        app.MapGet("/api/report/warranty-accept/lines/export", async (AppDbContext db, ITenantContext t,
            string? from, string? to) =>
        {
            // Đại lý + VAT để TRỐNG = mọi đại lý, mọi mức VAT (đúng nguồn).
            var claims = await db.ServiceWarrantyClaims
                .Where(x => x.OrgId == t.OrgId && x.WarrantyStatus == "Accepted").AsNoTracking().ToListAsync();
            string DK(DateTime? d) => d == null ? "" : d.Value.ToString("yyyy-MM-dd");
            var dFrom = (from ?? "").Trim(); var dTo = (to ?? "").Trim();
            if (dFrom.Length > 0) claims = claims.Where(x => string.CompareOrdinal(DK(x.ApprovedDate), dFrom) >= 0).ToList();
            if (dTo.Length > 0) claims = claims.Where(x => string.CompareOrdinal(DK(x.ApprovedDate), dTo) <= 0).ToList();

            var byId = claims.ToDictionary(c => c.Id);
            var ids = claims.Select(c => c.Id).ToList();
            var svcItems = await db.WarrantyClaimServiceItems
                .Where(i => i.OrgId == t.OrgId && ids.Contains(i.ClaimId)).AsNoTracking().ToListAsync();
            var partItems = await db.WarrantyClaimPartItems
                .Where(i => i.OrgId == t.OrgId && ids.Contains(i.ClaimId)).AsNoTracking().ToListAsync();

            // INNER JOIN của #407 vẫn áp: đề nghị không có dòng nào thì không xuất hiện.
            var raw = new List<(string? RONo, string? FrameNo, string ItemType, decimal VAT,
                string? ItemCode, string? ItemName, decimal Service, decimal Part, string ItemIndex, string Rank)>();
            foreach (var i in svcItems)
            {
                if (!byId.TryGetValue(i.ClaimId, out var c)) continue;
                var p = (i.Factor ?? 0) * (i.Price ?? 0) + (i.Factor ?? 0) * (i.Price ?? 0) * (i.VAT ?? 0) * 0.01m;
                raw.Add((c.RONo, c.Vin, "Công", i.VAT ?? 0, i.SerCode, i.SerName, p, 0m, "2",
                    i.ROWSerType == "CVC" ? "1" : i.ROWSerType == "CVPSN" ? "2" : "3"));
            }
            foreach (var i in partItems)
            {
                if (!byId.TryGetValue(i.ClaimId, out var c)) continue;
                var p = i.Factor * i.Price * i.Quantity + i.Factor * i.Price * i.Quantity * i.Vat * 0.01m;
                raw.Add((c.RONo, c.Vin, "Phụ tùng", i.Vat, i.PartCode, i.PartName, 0m, p, "1",
                    i.RowPartType == "PTC" ? "1" : i.RowPartType == "PTTT" ? "2"
                        : i.RowPartType == "VTP" ? "3" : "4"));
            }
            raw = raw.OrderBy(r => r.RONo).ThenByDescending(r => r.ItemIndex).ThenBy(r => r.Rank).ToList();

            // Convert.ToInt32 trên decimal = làm tròn NGÂN HÀNG (ties-to-even) — giống hệt nguồn.
            int overflow = 0;
            long ToInt32Like(decimal v)
            {
                var r = Math.Round(v, 0, MidpointRounding.ToEven);
                if (r > int.MaxValue || r < int.MinValue) { overflow++; return r > 0 ? int.MaxValue : int.MinValue; }
                return (long)r;
            }

            var rows = new List<object>();
            decimal sumColumns = 0m, sumTotalAmount = 0m, sumExact = 0m;
            foreach (var r in raw)
            {
                // 🔴 Cột: ToEven. Tổng: AwayFromZero TRÊN GIÁ TRỊ GỐC. Hai kiểu làm tròn, một dòng.
                var svcCol = ToInt32Like(r.Service);
                var partCol = ToInt32Like(r.Part);
                var totalAmount = Math.Round(r.Service + r.Part, 0, MidpointRounding.AwayFromZero);
                sumColumns += svcCol + partCol; sumTotalAmount += totalAmount; sumExact += r.Service + r.Part;
                rows.Add(new
                {
                    RONo = r.RONo, FrameNo = r.FrameNo, ItemType = r.ItemType, VAT = r.VAT,
                    ItemCode = r.ItemCode, ItemName = r.ItemName,
                    SERVICEPRICE = svcCol,      // đã Convert.ToInt32 (ToEven)
                    PARTPRICE = partCol,        // đã Convert.ToInt32 (ToEven)
                    TOTALAMOUNT = totalAmount,  // Math.Round(gốc, AwayFromZero)
                    // TOTALPRICE và RANKTYPE bị nguồn XOÁ khỏi file ⇒ không trả.
                });
            }

            var columnsDisagree = sumColumns != sumTotalAmount;
            return Results.Ok(new
            {
                count = rows.Count,
                fileNameHint = "BaoCaoChapThuanBaoHanhChiTiet_" + DateTime.Now.ToString("yyyy_MM_dd") + ".xls",
                sumColumns, sumTotalAmount, sumExact, columnsDisagree,
                roundingNote = "SERVICEPRICE/PARTPRICE làm tròn NGÂN HÀNG (Convert.ToInt32, ties-to-even); "
                    + "TOTALAMOUNT làm tròn RA XA 0 trên GIÁ TRỊ GỐC chưa làm tròn. Hai kiểu khác nhau ⇒ trong file "
                    + "SERVICEPRICE + PARTPRICE có thể KHÁC TOTALAMOUNT ngay trên cùng một dòng (0 + 0 = 1).",
                droppedColumnsNote = "Nguồn XOÁ hai cột TOTALPRICE (tổng CHÍNH XÁC do SQL tính) và RANKTYPE khỏi "
                    + "file ⇒ con số đúng duy nhất bị bỏ đi. sumExact ở đây chính là tổng TOTALPRICE đó.",
                int32OverflowRows = overflow,
                int32OverflowNote = overflow > 0
                    ? $"{overflow} dòng vượt Int32: nguồn sẽ NÉM OverflowException và SẬP cả thao tác kết xuất. "
                      + "MiniHTC CỐ Ý lệch — kẹp giá trị và đếm ra đây thay vì ném."
                    : "Nguồn dùng Convert.ToInt32 ⇒ một dòng > 2.147.483.647 VNĐ sẽ làm SẬP cả thao tác kết xuất.",
                sameQueryNote = "Dùng chung WS SerWarrantyAcceptRpt_GetAll với /lines (#407), chỉ bỏ trống đại lý "
                    + "và VAT — không có truy vấn mới.",
                rows,
            });
        }).RequireAuthorization();


        app.MapGet("/api/report/warranty-accept/export", async (AppDbContext db, ITenantContext t,
            string? from, string? to) =>
        {
            // Đại lý để TRỐNG = mọi đại lý (đúng `strDealerCodeConditionList = ""` của nguồn).
            var claims = await db.ServiceWarrantyClaims
                .Where(x => x.OrgId == t.OrgId && x.WarrantyStatus == "Accepted").AsNoTracking().ToListAsync();
            var dFrom = (from ?? "").Trim(); var dTo = (to ?? "").Trim();
            string DK(DateTime? d) => d == null ? "" : d.Value.ToString("yyyy-MM-dd");
            if (dFrom.Length > 0) claims = claims.Where(x => string.CompareOrdinal(DK(x.ApprovedDate), dFrom) >= 0).ToList();
            if (dTo.Length > 0) claims = claims.Where(x => string.CompareOrdinal(DK(x.ApprovedDate), dTo) <= 0).ToList();

            var ids = claims.Select(c => c.Id).ToList();
            var svcItems = await db.WarrantyClaimServiceItems
                .Where(i => i.OrgId == t.OrgId && ids.Contains(i.ClaimId)).AsNoTracking().ToListAsync();
            var partItems = await db.WarrantyClaimPartItems
                .Where(i => i.OrgId == t.OrgId && ids.Contains(i.ClaimId)).AsNoTracking().ToListAsync();
            var svcByClaim = svcItems.GroupBy(i => i.ClaimId).ToDictionary(g => g.Key, g => g.ToList());
            var partByClaim = partItems.GroupBy(i => i.ClaimId).ToDictionary(g => g.Key, g => g.ToList());

            var dealerNames = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName }).ToListAsync();
            var dealerName = dealerNames.GroupBy(d => d.DealerCode)
                .ToDictionary(g => g.Key, g => g.First().DealerName);
            // Phụ tùng LỖI: nguồn join `Ser_MST_Part` theo `PartIDError` để lấy mã + tên.
            var errIds = claims.Select(c => c.PartIDError).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            var errParts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId && errIds.Contains(p.PartID))
                .Select(p => new { p.PartID, p.PartCode, p.PartName }).ToListAsync();
            var errByPartId = errParts.Where(p => p.PartID != null).GroupBy(p => p.PartID!)
                .ToDictionary(g => g.Key, g => g.First());

            // Dọn văn bản đúng nguồn — CarStatus bị bỏ CẢ khoảng trắng, CusRequest thì không.
            static string? Clean(string? v, bool stripSpace)
            {
                if (v == null) return null;
                var s = v.Replace("-", "").Replace("'", "").Replace("\n", "");
                if (stripSpace) s = s.Replace(" ", "");
                s = s.Trim();
                return s.Length > 255 ? s.Substring(0, 255) : s;
            }
            static string? TitleOne(string? v)
                => string.IsNullOrWhiteSpace(v) ? v : char.ToUpperInvariant(v![0]) + v.Substring(1).ToLowerInvariant();

            var rows = new List<object>();
            decimal roundedTotalSum = 0m, exactTotalSum = 0m;
            foreach (var c in claims)
            {
                var svs = svcByClaim.TryGetValue(c.Id, out var s1) ? s1 : new List<WarrantyClaimServiceItem>();
                var pts = partByClaim.TryGetValue(c.Id, out var p1) ? p1 : new List<WarrantyClaimPartItem>();
                decimal servicePrice = svs.Sum(i => (i.Factor ?? 0) * (i.Price ?? 0) + (i.Factor ?? 0) * (i.Price ?? 0) * (i.VAT ?? 0) * 0.01m);
                decimal partPrice = pts.Sum(i => i.Factor * i.Price * i.Quantity
                                                + i.Factor * i.Price * i.Quantity * i.Vat * 0.01m);
                // 🔴 Làm tròn về SỐ NGUYÊN, nửa lẻ ra xa 0 — đúng `Math.Round(x, MidpointRounding.AwayFromZero)`.
                decimal exact = servicePrice + partPrice;
                decimal totalAmount = Math.Round(exact, 0, MidpointRounding.AwayFromZero);
                roundedTotalSum += totalAmount; exactTotalSum += exact;

                var mainSvc = svs.Where(i => i.ROWSerType == "CVC").OrderBy(i => i.Id).FirstOrDefault();
                var mainPart = pts.Where(i => i.RowPartType == "PTC").OrderBy(i => i.Id).FirstOrDefault();
                errByPartId.TryGetValue(c.PartIDError ?? "", out var ep);

                // Thứ tự khai báo dưới đây = đúng thứ tự `SetOrdinal` của nguồn (ROWID/ROWNo đã bị bỏ).
                rows.Add(new
                {
                    DealerCode = c.DealerCode,
                    DealerName = c.DealerCode != null && dealerName.TryGetValue(c.DealerCode, out var dn) ? dn : null,
                    RONo = c.RONo,
                    HTCROWNo = (string?)null,          // chưa mô hình hoá trong MiniHTC
                    FrameNo = c.Vin,
                    PlateNo = c.PlateNo,
                    WarrantyRegistrationDate = c.WarrantyRegistrationDate,
                    Km = c.Km,
                    PartCodeError = ep?.PartCode,
                    PartNameError = ep?.PartName,
                    ITEMCODE = mainPart?.PartCode ?? mainSvc?.SerCode,
                    ITEMNAME = TitleOne(mainPart?.PartName ?? mainSvc?.SerName),
                    PartCode = mainPart?.PartCode,
                    VieName = mainPart?.PartName,
                    Quantity = mainPart?.Quantity,
                    SerCode = mainSvc?.SerCode,
                    SerName = mainSvc?.SerName,
                    StdManHour = mainSvc?.StdManHour,
                    ErrorCodePN = c.ErrorCodePN,
                    ErrorCodeCD = c.ErrorCodeCD,
                    CarStatus = Clean(c.CarStatus, true),    // 🔴 bỏ CẢ khoảng trắng
                    SERVICEPRICE = servicePrice,
                    PARTPRICE = partPrice,
                    TOTALAMOUNT = totalAmount,
                    // ===== #502 TRẢ NỬA NỢ: nhãn trạng thái bảo hành ĐÃ có bảng mã (6 mã, không ELSE) =====
                    // Bảng mã lấy đúng CASE của nguồn (SENT/PEND/CONF/ACCE/REJ/REVERT) — đã dùng ở #460/#466.
                    WARRANTYSTATUSTEXT = c.WarrantyStatus switch
                    {
                        "SENT" => "Chờ xem xét",
                        "PEND" => "Chưa gửi",
                        "CONF" => "Chờ duyệt",
                        "ACCE" => "Chấp thuận B.H",
                        "REJ" => "Không duyệt",
                        "REVERT" => "HTC Hoàn trả",
                        _ => (string?)null,   // nguồn KHÔNG có ELSE ⇒ mã lạ ra null
                    },
                    CusRequest = Clean(c.CusRequest, false),
                    StartDate = c.StartDate,
                    FinishedDate = c.FinishedDate,
                    CreatedDate = c.CreatedAt,
                });
            }

            return Results.Ok(new
            {
                count = rows.Count,
                fileNameHint = "BaoCaoChapThuanBaoHanh_" + DateTime.Now.ToString("yyyy_MM_dd") + ".xls",
                roundedTotalSum, exactTotalSum,
                roundingNote = "TOTALAMOUNT làm tròn về SỐ NGUYÊN (AwayFromZero) TỪNG DÒNG rồi mới cộng ⇒ "
                    + "roundedTotalSum có thể LỆCH exactTotalSum. Đây là chủ đích của nguồn (khớp TotalAmount.Summary).",
                textCleanNote = "CusRequest bỏ - ' và xuống dòng; CarStatus bỏ - ' VÀ TOÀN BỘ khoảng trắng; "
                    + "cả hai cắt còn 255 ký tự — đúng nguồn.",
                // #502: WARRANTYSTATUSTEXT đã trả (dùng bảng mã 6 giá trị của nguồn).
                //   HTCROWNo vẫn nợ: nguồn lấy từ hàm vô hướng SQL 
                //   — không tái tạo được nếu chưa biết thân hàm đó, nên KHÔNG bịa.
                // #502b NỬA NỢ ĐÃ TRẢ: `WARRANTYSTATUSTEXT` nay dựng từ bảng mã 6 giá trị của nguồn
                //   (`SENT`/`PEND`/`CONF`/`ACCE`/`REJ`/`REVERT`, **không có ELSE**) — cùng bảng đã dùng ở #460/#466.
                //   Nợ này trôi lâu chỉ vì ghi chú cũ gộp **hai** cột vào một cờ; tách ra thì một nửa **trả được ngay**.
                //   📌 Lệ: cờ nợ nên đặt **cho từng cột**, đừng gộp — gộp thì phần trả được cũng bị chôn theo.
                // 🔴 `HTCROWNo` **VẪN NỢ**: nguồn lấy từ hàm vô hướng SQL `dbo.ROWarrantyGetHTCWRID(ROWID)`;
                //   chưa đọc được thân hàm đó nên **không bịa** cách sinh mã.
                columnsNotModelled = new[] { "HTCROWNo" },
                warrantyStatusTextPaid = true,
                droppedByCommentNote = "BulletinNoHMC có trên lưới nhưng dòng SetOrdinal của nó đã bị COMMENT "
                    + "trong nguồn ⇒ KHÔNG ra file (port dòng active, luật B).",
                allDealerNote = "Nút kết xuất gọi SerWarrantyAcceptRptAllDealer = CÙNG WS với nút xem báo cáo, "
                    + "chỉ bỏ trống điều kiện đại lý và VAT.",
                rows,
            });
        }).RequireAuthorization();


        // #303 Dòng CÔNG của một đề nghị bảo hành.
        // ===== 🔴 #308 LẦN SỬA GẦN NHẤT TRƯỚC ĐÓ của CÙNG XE + CÙNG PHỤ TÙNG (bảo hành LẶP) =====
        // Nguồn: `Ser_ROWarrantyReportHTC_Get_OnlyOneROWID` (`WarrantyReport.cs:17800`), khối
        //   `select top 1 … into #tblSer_ROActualDeliveryDate`. Xuất hiện **6 chỗ** trong hai file
        //   (`WarrantyReport.cs` ×4 · `WH.cs` ×2) — cùng một luật, dùng ở nhiều màn bảo hành.
        //
        // 🆕 Tìm ra nhờ **sweep `top 1` lệch trục** (`_audit/sweep_top1_orderby_mismatch.js`, sinh từ bài học
        //   `C0-quingentesimustricesimusseptimus` ở #307). Ở ĐÂY lệch trục là **CHỦ ĐÍCH**, không phải lỗi:
        //   `select sr.ROID … order by sr.ActualDeliveryDate desc` = "lấy LỆNH của lần GIAO XE gần nhất".
        //   (Khác hẳn `StockInDateLastest` của #307 — chỗ đó order/select thật sự lệch ý nghĩa.)
        //
        // 🔴 BỐN điều kiện, bỏ cái nào cũng sai:
        //   1. `t.ROID > sr.ROID` — chú thích nguồn: *"Chỉ lấy những báo giá trước đó"*.
        //      ⚠️ Nguồn dùng **thứ tự KHOÁ TĂNG DẦN thay cho thứ tự thời gian** (ROID nhỏ hơn = cũ hơn),
        //        KHÔNG so ngày. Port bằng `Id` để giữ đúng ngữ nghĩa đó.
        //   2. `inner join Ser_ROPartItems on sr.ROID = srpart.ROID AND t.PartID = srpart.PartID`
        //      ⇒ chỉ tính lần sửa **có dùng ĐÚNG phụ tùng đang xét** — đây là cốt lõi của "bảo hành lặp".
        //   3. `sr.ActualDeliveryDate is not null` — phải **đã giao xe** mới tính là một lần sửa hoàn tất.
        //   4. `sr.Status not in ('REJ')` — **BLACKLIST đúng MỘT mã** (lệnh huỷ), không phải whitelist
        //      danh sách trạng thái hợp lệ. Mã lạ/NULL **vẫn được tính**.
        //
        // ⚠️ Ghép xe theo **FrameNo** (số khung) rồi mới sang `CarID` — không ghép thẳng `CarID`.
        // ⚠️ `ActualDeliveryDate` nguồn `convert(varchar, …, 23)` ⇒ trả **CHUỖI `yyyy-MM-dd`**.
        // ⚠️ Trả kèm `Km` — cùng với ngày giao, đây là hai số để tính "lặp sau bao lâu / bao nhiêu km".
        // ===== 🔴 #378 ĐỐI CHIẾU BẢN `_WH` của guard 'lần sửa trước đó' — LỆCH NGHIỆP VỤ, KHÔNG PHẢI ĐỔI CSDL =====
        // Nguồn có bốn hàm cùng họ: `Ser_ROWarrantyReportHTC_Get_OnlyOneROWID(_New20230417)` (`WarrantyReport.cs`)
        // và `…_WH(_New20230417)` (`WH.cs:33266/33646`). Diff bỏ khoảng trắng giữa hai bản **LIVE**:
        //
        // 🔴 **ĐIỀU KIỆN CHỌN LẦN SỬA KHÁC HẲN NHAU**:
        //     bản Main: `and t.ROID > sr.ROID`  `-- Chỉ lấy những báo giá trước đó`
        //     bản `_WH` : `and t.ROID <> sr.ROID`   (**không** có chú thích)
        //   ⇒ Bản Main chỉ xét các lệnh **TRƯỚC ĐÓ**; bản `_WH` xét **MỌI lệnh khác, kể cả lệnh SAU**.
        //     Vì sau đó còn `order by ActualDeliveryDate desc` nên bản `_WH` có thể trả về một lần sửa
        //     **XẢY RA SAU** đề nghị bảo hành và gọi đó là 'lần thay gần nhất trước đó' — sai nghiệp vụ,
        //     và làm hai màn (HTC vs kho) cho ra **kết quả khác nhau trên cùng một hồ sơ**.
        // ⚠️ Danh mục loại BCBH: bản Main join qua `[@strDBName_CommonCenter]`, bản `_WH` join bảng cục bộ;
        //   một chỗ trong bản `_WH` còn đổi `--//[mylock]` thành `with(nolock)` ⇒ **gợi ý khoá khác nhau**.
        //   (Cùng lệ #376: hậu tố `_WH` không chỉ là đổi CSDL.)
        // 📌 MiniHTC một CSDL: `scope` tái hiện **khác biệt điều kiện**, mặc định `main` (bản đúng nghiệp vụ).
        app.MapGet("/api/warrantyclaims/{id:long}/previous-repair", async (long id, AppDbContext db, ITenantContext t, string? scope) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { claimId = id });

            // Lệnh sửa chữa của chính đề nghị này (mốc để so "trước đó").
            var curRo = c.ROID is not null
                ? await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.Id.ToString() == c.ROID)
                : null;
            curRo ??= c.RONo is not null
                ? await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.RONo == c.RONo)
                : null;
            if (curRo is null) return Results.Ok(new { claimId = id, found = false, reason = "Chưa xác định được lệnh sửa chữa của đề nghị." });

            var vin = curRo.Vin ?? c.Vin;
            if (string.IsNullOrWhiteSpace(vin))
                return Results.Ok(new { claimId = id, found = false, reason = "Đề nghị/lệnh không có số khung." });

            // Phụ tùng của đề nghị — chỉ xét lần sửa nào có dùng ĐÚNG một trong các mã này.
            var partCodes = await db.WarrantyClaimPartItems
                .Where(p => p.OrgId == t.OrgId && p.ClaimId == c.Id)
                .Select(p => p.PartCode).Distinct().ToListAsync();
            if (partCodes.Count == 0)
                return Results.Ok(new { claimId = id, found = false, reason = "Đề nghị chưa có dòng phụ tùng." });

            // Các lệnh TRƯỚC ĐÓ của cùng xe: theo THỨ TỰ KHOÁ (Id < Id hiện tại), đúng như nguồn.
            // #378: bản _WH dùng `<>` thay vì `>` ⇒ nhận CẢ lệnh sau. Mặc định giữ bản Main.
            var whScope = (scope ?? "main").Trim().ToLowerInvariant() == "wh";
            var priorRoIds = await db.RepairOrders
                .Where(r => r.OrgId == t.OrgId && r.Vin == vin
                            && (whScope ? r.Id != curRo.Id : r.Id < curRo.Id)
                            && r.ActualDeliveryDate != null
                            && r.Status != "Rejected")            // blacklist đúng MỘT mã, đúng nguồn
                .Select(r => r.Id).ToListAsync();
            if (priorRoIds.Count == 0)
                return Results.Ok(new { claimId = id, found = false, reason = "Xe chưa có lần sửa nào trước đó đã giao." });

            // Lọc tiếp: lệnh đó phải có dùng đúng phụ tùng đang xét.
            var matchedRoIds = await db.RoPartItems
                .Where(pi => pi.OrgId == t.OrgId && priorRoIds.Contains(pi.RoId) && partCodes.Contains(pi.PartCode))
                .Select(pi => pi.RoId).Distinct().ToListAsync();
            if (matchedRoIds.Count == 0)
                return Results.Ok(new { claimId = id, found = false, reason = "Chưa từng thay đúng phụ tùng này ở lần sửa trước." });

            // top 1 theo NGÀY GIAO XE giảm dần (lệch trục có chủ đích — xem chú thích đầu khối).
            var prev = await db.RepairOrders
                .Where(r => r.OrgId == t.OrgId && matchedRoIds.Contains(r.Id))
                .OrderByDescending(r => r.ActualDeliveryDate)
                .FirstOrDefaultAsync();
            if (prev is null) return Results.Ok(new { claimId = id, found = false });

            return Results.Ok(new
            {
                claimId = id, found = true,
                // #378: bản _WH của nguồn dùng `<>` nên có thể trả về một lần sửa XẢY RA SAU.
                scope = whScope ? "wh" : "main",
                scopeNote = whScope
                    ? "Bản _WH dùng `t.ROID <> sr.ROID` ⇒ nhận CẢ lệnh SAU đề nghị; kết quả có thể KHÔNG phải lần sửa trước đó."
                    : "Bản Main dùng `t.ROID > sr.ROID` — chỉ xét lệnh TRƯỚC ĐÓ (đúng nghiệp vụ).",
                laterRepairReturned = whScope && prev.Id > curRo.Id,
                roId = prev.Id, prev.RONo, prev.Km,
                actualDeliveryDate = prev.ActualDeliveryDate?.ToString("yyyy-MM-dd"),   // convert(varchar,…,23)
                daysSincePrevious = prev.ActualDeliveryDate.HasValue
                    ? (int?)(DateTime.Now.Date - prev.ActualDeliveryDate.Value.Date).TotalDays : null,
                partCodes,
                note = "Lần sửa TRƯỚC ĐÓ (theo thứ tự khoá, đúng nguồn) của cùng xe và có dùng đúng phụ tùng đang xét; "
                     + "đã giao xe và không phải lệnh huỷ. Dùng để xét bảo hành LẶP.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/warrantyclaims/{id:long}/serviceitems", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var items = await db.WarrantyClaimServiceItems.Where(i => i.OrgId == t.OrgId && i.ClaimId == id)
                .OrderBy(i => i.Id).AsNoTracking().ToListAsync();
            return Results.Ok(new { claimId = id, count = items.Count, items = items.Select(i => new
            {
                itemId = i.Id, i.SerID, i.SerCode, i.SerName, i.ROWSerType, i.Factor, i.Price, i.VAT,
                i.StdManHour, i.WarrantyStatus, i.Note, i.BulletinID, i.CreatedDate, i.CreatedBy,
                i.ApprovedDate, i.ApprovedBy, i.LogLUDateTime, i.LogLUBy,   // #1236 §12
                // #1484 §12: bon cot nguon `Ser_ROWarrantyReportServiceItems` ma entity Mini thieu.
                i.TypeID, i.ActManHour, i.ExpenseType, i.InsurancePrice,
                servicePrice = i.Factor * i.Price + i.Factor * i.Price * i.VAT * 0.01m,
            }) });
        }).RequireAuthorization();


        app.MapPost("/api/warrantyclaims/{id:long}/serviceitems", async (long id, WarrantyClaimServiceItemDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { claimId = id });
            var type = string.IsNullOrWhiteSpace(dto.ROWSerType) ? null : dto.ROWSerType!.Trim().ToUpperInvariant();
            if (type is not null && type != "CVC" && type != "CVPSN")
                return Results.BadRequest(new { error = "Loại công việc không hợp lệ (chỉ CVC hoặc CVPSN)." });
            // Nguồn: mỗi đề nghị chỉ ĐÚNG MỘT dòng công chính — cùng luật với phụ tùng chính "PTC".
            if (type == "CVC" && await db.WarrantyClaimServiceItems.AnyAsync(i => i.OrgId == t.OrgId && i.ClaimId == id && i.ROWSerType == "CVC"))
                return Results.BadRequest(new { error = "Báo cáo bảo hành chỉ có 1 công việc chính!" });

            var r = new WarrantyClaimServiceItem
            {
                OrgId = t.OrgId, ClaimId = id,
                SerID = dto.SerID, SerCode = dto.SerCode, SerName = dto.SerName, ROWSerType = type,
                Factor = dto.Factor, Price = dto.Price, VAT = dto.VAT, StdManHour = dto.StdManHour,
                WarrantyStatus = dto.WarrantyStatus, Note = dto.Note,
                // ⚠️ Nguồn coi chuỗi "0" như RỖNG cho BulletinID (WarrantyReport.cs:246) — bỏ qua, không ghi.
                BulletinID = long.TryParse(dto.BulletinID?.ToString(), out var bid45) && bid45 > 0 ? bid45 : null,
                // #1484 §12: bon cot nguon `Ser_ROWarrantyReportServiceItems` ma entity Mini thieu.
                TypeID = dto.TypeID, ActManHour = dto.ActManHour, ExpenseType = dto.ExpenseType,
                InsurancePrice = dto.InsurancePrice,
                // #1116 SỬA BUG THẬT: nguồn ProcessSaveROWarrantyReportItems (WarrantyReport.cs:169) ghi đủ 4 cột
                // nhật ký = strPartnerUserCode (actor server) — port cũ nhận dto.CreatedBy từ client cho cả 2 cột.
                CreatedDate = DateTime.Now, CreatedBy = (partnerUserCode ?? "system").Trim(),
                LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
            };
            db.WarrantyClaimServiceItems.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { itemId = r.Id, claimId = id, r.ROWSerType,
                servicePrice = r.Factor * r.Price + r.Factor * r.Price * r.VAT * 0.01m });
        }).RequireAuthorization();


        // Báo cáo NHẬP KHO CHI TIẾT — port 1:1 khối SQL báo cáo nhập của BizCarSv.Inventory.Report.
        // Nguồn trả RIÊNG hai cột tiền: Total (trước thuế) và VATAmount (phần thuế), kèm vị trí THỰC nhập.
        app.MapGet("/api/report/stockin-detail", async (
            AppDbContext db, ITenantContext t, DateTime? from, DateTime? to, string? dealer, string? supplier) =>
        {
            // Nguồn lọc: sti.status = 3 (đã duyệt) + khoảng StockInDate + DealerCode + SupplierID.
            var headers = db.PartStockIns.Where(o => o.OrgId == t.OrgId && o.Status == "3");
            if (from.HasValue) headers = headers.Where(o => o.StockInDate >= from);
            if (to.HasValue) headers = headers.Where(o => o.StockInDate <= to);
            if (!string.IsNullOrWhiteSpace(dealer)) headers = headers.Where(o => o.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(supplier)) headers = headers.Where(o => o.SupplierID == supplier);   // #378 bản chuẩn: SupplierID

            var rows = await (from line in db.PartStockInLines.Where(l => l.OrgId == t.OrgId)
                              join header in headers on line.StockInId equals header.Id
                              orderby header.StockInDate, header.StockInNo
                              select new
                              {
                                  line.PartCode, line.PartName,
                                  date = header.StockInDate, header.StockInNo,
                                  SupplierCode = header.SupplierID, header.DealerCode,
                                  line.Quantity, line.Price,
                                  total = line.BeforeTax,
                                  Vat = line.VAT, vatAmount = line.AfterTax - line.BeforeTax,   // #378 bản chuẩn: BeforeTax/AfterTax
                                  location = line.Location
                              }).Take(2000).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                count = rows.Count,
                totalBeforeVat = rows.Sum(r => r.total),
                totalVat = rows.Sum(r => r.vatAmount),
                grandTotal = rows.Sum(r => r.total + r.vatAmount),
                rows
            });
        }).RequireAuthorization();


        // ===== Báo cáo nhập-xuất-tồn + thẻ kho (report tái-dùng ServiceStockIn/Out — port 1:1 FrmReportInOutStock + FrmReportCardStock, TCMotor) =====
        // Nhập-xuất-tồn theo mã PT: tổng nhập (phiếu Confirmed), tổng xuất (phiếu Confirmed), tồn hiện tại (ServicePart.Quantity).
        app.MapGet("/api/report/stock-inout", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate) =>
        {
            var ins = db.PartStockIns.Where(o => o.OrgId == t.OrgId && o.Status == "3");
            var outs = db.PartStockOuts.Where(o => o.OrgId == t.OrgId && o.Status == "3");
            if (fromDate.HasValue) { ins = ins.Where(o => o.StockInDate.Date >= fromDate.Value.Date); outs = outs.Where(o => o.StockOutDate.Date >= fromDate.Value.Date); }
            if (toDate.HasValue) { ins = ins.Where(o => o.StockInDate.Date <= toDate.Value.Date); outs = outs.Where(o => o.StockOutDate.Date <= toDate.Value.Date); }
            var inIds = ins.Select(o => o.Id); var outIds = outs.Select(o => o.Id);
            var inByPart = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId && inIds.Contains(l.StockInId))
                .GroupBy(l => l.PartCode).Select(g => new { partCode = g.Key, qty = g.Sum(x => x.Quantity) }).ToListAsync();
            var outByPart = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && outIds.Contains(l.StockOutId))
                .GroupBy(l => l.PartCode).Select(g => new { partCode = g.Key, qty = g.Sum(x => x.Quantity) }).ToListAsync();
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId).Select(p => new { p.PartCode, p.PartName, p.Unit, p.Quantity }).ToListAsync();
            var inMap = inByPart.ToDictionary(x => x.partCode, x => x.qty);
            var outMap = outByPart.ToDictionary(x => x.partCode, x => x.qty);
            var codes = parts.Select(p => p.PartCode).Union(inMap.Keys).Union(outMap.Keys).Distinct();
            var pMap = parts.ToDictionary(p => p.PartCode, p => p);
            var rows = codes.Select(c => {
                pMap.TryGetValue(c, out var p);
                var tin = inMap.TryGetValue(c, out var vi) ? vi : 0m;
                var tout = outMap.TryGetValue(c, out var vo) ? vo : 0m;
                return new { partCode = c, partName = p?.PartName, unit = p?.Unit, totalIn = tin, totalOut = tout, current = p?.Quantity ?? 0m };
            }).Where(r => r.totalIn != 0 || r.totalOut != 0).OrderBy(r => r.partCode).ToList();
            return Results.Ok(new { count = rows.Count, sumIn = rows.Sum(r => r.totalIn), sumOut = rows.Sum(r => r.totalOut), rows });
        }).RequireAuthorization();


        // Thẻ kho 1 mã PT: sổ nhập/xuất theo thời gian + tồn lũy kế (chỉ phiếu Confirmed).
        app.MapGet("/api/report/stock-card", async (AppDbContext db, ITenantContext t, string partCode) =>
        {
            var code = (partCode ?? "").Trim();
            if (code == "") return Results.BadRequest(new { error = "Cần mã phụ tùng." });
            var inMoves = await (from l in db.PartStockInLines.Where(x => x.OrgId == t.OrgId && x.PartCode == code)
                                 join h in db.PartStockIns.Where(x => x.OrgId == t.OrgId && x.Status == "3") on l.StockInId equals h.Id
                                 select new { docNo = h.StockInNo, date = (DateTime?)h.StockInDate, inQty = l.Quantity, outQty = 0m }).ToListAsync();
            var outMoves = await (from l in db.PartStockOutLines.Where(x => x.OrgId == t.OrgId && x.PartCode == code)
                                  join h in db.PartStockOuts.Where(x => x.OrgId == t.OrgId && x.Status == "3") on l.StockOutId equals h.Id
                                  select new { docNo = h.StockOutNo, date = (DateTime?)h.StockOutDate, inQty = 0m, outQty = l.Quantity }).ToListAsync();
            var moves = inMoves.Concat(outMoves).OrderBy(m => m.date ?? DateTime.MaxValue).ThenBy(m => m.docNo).ToList();
            decimal bal = 0; var ledger = moves.Select(m => { bal += m.inQty - m.outQty; return new { m.docNo, date = m.date.HasValue ? m.date.Value.ToString("yyyy-MM-dd") : "", m.inQty, m.outQty, balance = bal }; }).ToList();
            return Results.Ok(new { partCode = code, totalIn = moves.Sum(m => m.inQty), totalOut = moves.Sum(m => m.outQty), closing = bal, ledger });
        }).RequireAuthorization();


        // ===== Báo cáo phụ tùng (report tái-dùng ServicePart + ServiceStockOut — port 1:1 FrmReportPartMinQuantity/TopProfit/TopRotate, TCMotor) =====
        // Phụ tùng dưới định mức tồn (Quantity < MinQuantity) — cần đặt hàng bổ sung.
        app.MapGet("/api/report/part-minquantity", async (AppDbContext db, ITenantContext t) =>
        {
            var rows = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1" && x.Quantity < x.MinQuantity)
                .OrderBy(x => x.Quantity - x.MinQuantity)
                .Select(x => new { x.PartCode, x.PartName, x.Unit, x.Quantity, x.MinQuantity, shortage = x.MinQuantity - x.Quantity, x.Location, x.PartGroupCode }).ToListAsync();
            return Results.Ok(new { count = rows.Count, totalShortage = rows.Sum(r => r.shortage), rows });
        }).RequireAuthorization();


        // Top phụ tùng lãi cao: lợi nhuận đơn vị = giá bán - giá vốn, và % lãi trên giá vốn.
        app.MapGet("/api/report/part-topprofit", async (AppDbContext db, ITenantContext t, int? top) =>
        {
            var n = top is > 0 and <= 200 ? top.Value : 20;
            var rows = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1" && x.Price > 0)
                .Select(x => new { x.PartCode, x.PartName, x.Price, x.Cost, unitProfit = x.Price - x.Cost,
                    marginPct = x.Cost > 0 ? Math.Round((x.Price - x.Cost) / x.Cost * 100, 1) : (decimal?)null })
                .OrderByDescending(x => x.unitProfit).Take(n).ToListAsync();
            return Results.Ok(new { count = rows.Count, rows });
        }).RequireAuthorization();


        // ===== 🔴 #5880 `FrmReportPartTopProfit` — KHÁC HẲN `/api/report/part-topprofit` ngay trên =====
        // TRACE: `DoSearch()` gọi `InventoryReportService.Ser_InvReportPartTopProfit(fromDate,toDate,top)` → WS
        // `Ser_InvReportPartTopProfit` (`WSCarSv.asmx.cs:25003`, không `_New…`) → biz LIVE
        // `BizCarSv.Inventory.Report.cs:6729`. Route trên tính lãi TĨNH (Price-Cost trên bảng master), còn hàm
        // NÀY tính lợi nhuận THỰC HIỆN THEO KỲ: chỉ tính lô hàng đã NHẬP (StockIn Status='3') VÀ ĐÃ XUẤT trong
        // [FromDate,ToDate] (DateOut trong kỳ, DateIn <= ToDate), giá vốn ưu tiên dòng phiếu nhập/giá xuất ưu
        // tiên dòng phiếu xuất (fallback SIPrice/SOPrice của lô), giá vốn CHỈ tính khi `Mst_Param(MCC,MCC)=FIFO`
        // (ngược lại = 0, giữ nguyên nhánh Else '0' của nguồn — không suy đoán GetAverageCost đã bị comment).
        // `Top` rỗng = KHÔNG giới hạn (khác route trên mặc định 20) — đúng nguồn không gắn TOP khi tham số rỗng.
        // 🔴 #5880b: nguồn nhận `strDealerCode` (1 đại lý, KHÔNG phải list) và lọc THEO ĐẠI LÝ ở CẢ 4 BẢNG
        // (ser_inv_partInstance dealercode=@; Ser_Inv_StockIn dealercode=@+Status=3; mst_param dealercode=@;
        // ser_mst_part p.Dealercode=@ — BizCarSv.Inventory.Report.cs:6784/6786/6800/6822) — bản vá đầu thiếu hẳn
        // tham số này (lọc suông theo OrgId), giống đúng pattern sibling `/api/reports/inventory-balance`.
        app.MapGet("/api/report/part-topprofit-byperiod", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate, int? top) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode)) return Results.BadRequest(new { error = "Can dealerCode (nguon loc theo dai ly)." });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Can fromDate va toDate." });
            var dealer = dealerCode!.Trim();
            var from = fromDate.Value.Date;
            var to = toDate.Value.Date;

            var mcc = await db.MstParams.Where(p => p.OrgId == t.OrgId && p.DealerCode == dealer
                    && p.ParamCode == "MCC" && p.ParamType == "MCC")
                .Select(p => p.ParamValue).FirstOrDefaultAsync();
            var isFifo = string.Equals(mcc, "FIFO", StringComparison.OrdinalIgnoreCase);

            var confirmedStockInNos = db.PartStockIns.Where(s => s.OrgId == t.OrgId && s.DealerCode == dealer && s.Status == "3").Select(s => s.StockInNo);
            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.Status != "4" && x.Status != "5"
                    && x.StockInNo != null && confirmedStockInNos.Contains(x.StockInNo)
                    && x.StockOutNo != null
                    && x.DateOut != null && x.DateOut >= from && x.DateOut <= to
                    && x.DateIn != null && x.DateIn <= to)
                .AsNoTracking().ToListAsync();

            var stockInIds = inst.Where(x => x.StockInId != null).Select(x => x.StockInId!.Value).ToHashSet();
            var stockOutIds = inst.Where(x => x.StockOutId != null).Select(x => x.StockOutId!.Value).ToHashSet();
            var inLines = stockInIds.Count == 0 ? new List<PartStockInLine>()
                : await db.PartStockInLines.Where(l => l.OrgId == t.OrgId && stockInIds.Contains(l.StockInId)).AsNoTracking().ToListAsync();
            var outLines = stockOutIds.Count == 0 ? new List<PartStockOutLine>()
                : await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && stockOutIds.Contains(l.StockOutId)).AsNoTracking().ToListAsync();
            var inByKey = inLines.GroupBy(l => l.StockInId + "|" + l.PartCode).ToDictionary(g => g.Key, g => g.First());
            var outByKey = outLines.GroupBy(l => l.StockOutId + "|" + l.PartCode).ToDictionary(g => g.Key, g => g.First());
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId && p.DealerCode == dealer).ToDictionaryAsync(p => p.PartCode);

            var rows = inst.GroupBy(x => x.PartCode).Select(g =>
            {
                parts.TryGetValue(g.Key, out var part);
                decimal tongGiaNhap = 0m, tongGiaBan = 0m;
                foreach (var x in g)
                {
                    var siLine = x.StockInId != null && inByKey.TryGetValue(x.StockInId + "|" + x.PartCode, out var li) ? li : null;
                    var soLine = x.StockOutId != null && outByKey.TryGetValue(x.StockOutId + "|" + x.PartCode, out var lo) ? lo : null;
                    if (isFifo)
                    {
                        var siPrice = siLine?.Price ?? x.SIPrice ?? 0m;
                        var siVat = siLine?.VAT ?? 0m;
                        tongGiaNhap += siPrice * x.Quantity + siVat * 0.01m * siPrice * x.Quantity;
                    }
                    var soPrice = soLine?.Price ?? x.SOPrice ?? 0m;
                    var soVat = soLine?.VAT ?? 0m;
                    tongGiaBan += soPrice * x.Quantity + soVat * 0.01m * soPrice * x.Quantity;
                }
                return new { partCode = g.Key, partName = part?.PartName, unit = part?.Unit,
                    tongGiaNhap, tongGiaBan, profit = tongGiaBan - tongGiaNhap };
            }).OrderByDescending(x => x.profit).ThenBy(x => x.partCode).ToList();

            var limited = top is > 0 ? rows.Take(top.Value).ToList() : rows;
            return Results.Ok(new { dealerCode = dealer, count = limited.Count, isFifo, rows = limited });
        }).RequireAuthorization();


        // ===== 🔴 #5884 SỬA LẠI THEO ĐÚNG #417 (`FrmReportPartTopRotate`) — bản cũ SAI HẲN KẾT CẤU =====
        // Bản trước chỉ tính tổng SL xuất (sum PartStockOutLines) — KHÔNG đúng nguồn thật (`DoSearch()` gọi
        // `InventoryReportService.Ser_InvReportPartTopRotate(fromDate,toDate,top)` → WS → biz LIVE
        // `BizCarSv.Inventory.Report.cs:6902`), vốn tính CẢ 2 CHIỀU (nhập lẫn xuất) từ `Ser_Inv_PartInstance`
        // (= `PartInstance` Mini) rồi **INNER JOIN #IN với #OUT theo partid** — nghĩa là CHỈ phụ tùng CÓ CẢ
        // nhập LẪN xuất trong kỳ mới xuất hiện; phụ tùng chỉ-nhập hoặc chỉ-xuất (nhóm ứ đọng/bán-từ-tồn-cũ)
        // BỊ LOẠI khỏi báo cáo — giữ đúng hành vi này (không "sửa cho hợp lý"), trả đếm `inOnlyExcluded`/
        // `outOnlyExcluded` để biết có bao nhiêu phụ tùng bị ẩn.
        // 🔴 Nguồn `select distinct` trên TOÀN BỘ cột (gồm cả Quantity) trước khi gộp — hai dòng chi tiết
        // CÙNG phiếu, CÙNG phụ tùng, CÙNG số lượng bị coi là 1 dòng ⇒ đếm thiếu. Giữ nguyên `.Distinct()`.
        // 🔴 Thứ tự sắp xếp THẬT (`OutQuantity desc, InQuantity asc, SoLanXuat asc, SoLanNhap desc`) MÂU THUẪN
        // với chú thích đầu hàm nguồn ("1:SL xuất 2:SL nhập 3:Số lần xuất 4:Số lần nhập" — ngụ ý cùng chiều ưu
        // tiên) — giữ Y HỆT chiều nguồn (không tự đổi theo chú thích), trả cờ `sortDirectionSuspect=true`.
        app.MapGet("/api/report/part-toprotate", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate, int? top) =>
        {
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Can fromDate va toDate." });
            var from = fromDate.Value.Date;
            var to = toDate.Value.Date;

            var confirmedInIds = db.PartStockIns.Where(s => s.OrgId == t.OrgId && s.Status == "3").Select(s => s.Id);
            var confirmedOutIds = db.PartStockOuts.Where(s => s.OrgId == t.OrgId && s.Status == "3").Select(s => s.Id);

            var inRows = await db.PartInstances.Where(x => x.OrgId == t.OrgId
                    && x.StockInId != null && confirmedInIds.Contains(x.StockInId.Value)
                    && x.DateIn != null && x.DateIn >= from && x.DateIn <= to)
                .Select(x => new { x.PartCode, x.StockInId, x.StockInNo, x.Quantity, x.DateIn })
                .Distinct().ToListAsync();                 // #417: DISTINCT nguyen ban - co the gop nham lo trung so lieu
            var outRows = await db.PartInstances.Where(x => x.OrgId == t.OrgId
                    && x.StockOutId != null && confirmedOutIds.Contains(x.StockOutId.Value)
                    && x.DateOut != null && x.DateOut >= from && x.DateOut <= to)
                .Select(x => new { x.PartCode, x.StockOutId, x.StockOutNo, x.Quantity, x.DateOut })
                .Distinct().ToListAsync();

            var inAgg = inRows.GroupBy(x => x.PartCode).ToDictionary(g => g.Key, g => (InQuantity: g.Sum(x => x.Quantity), SoLanNhap: g.Count()));
            var outAgg = outRows.GroupBy(x => x.PartCode).ToDictionary(g => g.Key, g => (OutQuantity: g.Sum(x => x.Quantity), SoLanXuat: g.Count()));
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId).ToDictionaryAsync(p => p.PartCode);

            var commonCodes = inAgg.Keys.Intersect(outAgg.Keys).Where(parts.ContainsKey).ToList();
            var rows = commonCodes.Select(code =>
            {
                var (inQ, soLanNhap) = inAgg[code]; var (outQ, soLanXuat) = outAgg[code]; var p = parts[code];
                return new { partCode = code, partName = p.PartName, unit = p.Unit,
                    inQuantity = inQ, outQuantity = outQ, soLanNhap, soLanXuat };
            })
            .OrderByDescending(x => x.outQuantity).ThenBy(x => x.inQuantity).ThenBy(x => x.soLanXuat).ThenByDescending(x => x.soLanNhap)
            .ToList();

            var limited = top is > 0 ? rows.Take(top.Value).ToList() : rows;
            var inOnlyExcluded = inAgg.Keys.Except(outAgg.Keys).Count();
            var outOnlyExcluded = outAgg.Keys.Except(inAgg.Keys).Count();
            return Results.Ok(new { count = limited.Count, rows = limited,
                sortDirectionSuspect = true, inOnlyExcluded, outOnlyExcluded });
        }).RequireAuthorization();


        // ===== 🔴 #5878 BÁO CÁO CẦN ĐẶT HÀNG (`FrmReportInvPartOrder`) — KHÁC SIBLING `part-minquantity` =====
        // TRACE: `DoSearch()` gọi `InventoryReportService.Ser_InventoryPartOrderNeed()` (không tham số) → WS
        // `SerInventoryPartOrderNeed` (`WSCarSv.asmx.cs:17300`, không có overload `_New…`) → biz LIVE
        // `BizCarSv.Inventory.Report.cs:5880` — SQL: `(InstockQuantity - MinQuantity) <= 0` (BAO GỒM dấu BẰNG),
        // KHÔNG lọc `FlagActive`, `order by partcode`.
        // 🔴 Màn này KHÁC `FrmReportPartMinQuantity` đã port ở `/api/report/part-minquantity` (ngay trên) ở
        // HAI điểm: (1) biên `<=0` (BẰNG cũng tính) thay vì `<` NGHIÊM NGẶT của route kia; (2) nguồn KHÔNG có
        // điều kiện `FlagActive` nào. Hai route cùng concept "cần đặt hàng" nhưng khác biên + khác tên hàm nguồn
        // → không gộp, giữ route riêng để đúng 1:1 từng màn.
        app.MapGet("/api/report/part-order-need", async (AppDbContext db, ITenantContext t) =>
        {
            var rows = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && x.Quantity - x.MinQuantity <= 0)
                .OrderBy(x => x.PartCode)
                .Select(x => new { x.PartCode, x.PartName, x.Unit, x.MinQuantity, instockQuantity = x.Quantity,
                    minQty = x.Quantity - x.MinQuantity }).ToListAsync();
            return Results.Ok(new { count = rows.Count, rows,
                boundaryNote = "#5878: nguon <=0 (BANG cung tinh la can dat hang), khac nghiem ngat '<' cua /api/report/part-minquantity; nguon khong loc FlagActive." });
        }).RequireAuthorization();


        // ===== 🔴 #1507 BÁO CÁO NHẬP KHO PHỤ TÙNG — `Ser_InventoryReport_In` (LIVE, `BizCarSv.Inventory.Report.cs:1026`) =====
        // Nguồn: `ser_mst_part p` JOIN (subquery `si`) ON `p.PartID = si.PartID`; subquery = `ser_inv_stockindetail stid`
        //   INNER JOIN (`ser_inv_stockin sti` WHERE `status = 3` AND `StockInDate` trong [FromDate, ToDate] AND lọc
        //   DealerCode/SupplierCode) ON `stid.StockInID = sti.StockInID`
        //   INNER JOIN `ser_mst_location l` ON `stid.ActualLocationID = l.LocationID`.
        // Cột: `PartCode`, `Date` (StockInDate), `StockInNo`, `PartID`, `VieName`, `Unit`, `Quantity`, `Price`, `Total`,
        //   `VAT`, `VATAmount`, `Location` (LocationCode).
        // ⚠️ Nguồn lọc `status = 3` (hằng số trạng thái phiếu nhập đã duyệt); Mini dùng `Status == "Confirmed"` (cùng nghĩa).
        // ⚠️ Nguồn KHÔNG `ORDER BY`; Mini sắp theo `StockInDate` rồi `StockInNo` cho ổn định.
        app.MapGet("/api/report/inventory-in", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate, string? dealer, string? supplier) =>
        {
            var ins = db.ServiceStockIns.Where(o => o.OrgId == t.OrgId && o.Status == "Confirmed");
            if (fromDate.HasValue) ins = ins.Where(o => o.StockInDate.HasValue && o.StockInDate.Value.Date >= fromDate.Value.Date);
            if (toDate.HasValue) ins = ins.Where(o => o.StockInDate.HasValue && o.StockInDate.Value.Date <= toDate.Value.Date);
            if (!string.IsNullOrWhiteSpace(dealer)) ins = ins.Where(o => o.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(supplier)) ins = ins.Where(o => o.SupplierCode == supplier);
            var rows = await (from l in db.ServiceStockInLines.Where(x => x.OrgId == t.OrgId)
                              join h in ins on l.ServiceStockInId equals h.Id
                              join p in db.ServiceParts.Where(x => x.OrgId == t.OrgId) on l.PartCode equals p.PartCode
                              join loc in db.SerMstLocations.Where(x => x.OrgId == t.OrgId) on l.ActualLocationCode equals loc.LocationCode into lg
                              from loc in lg.DefaultIfEmpty()
                              select new
                              {
                                  p.PartCode, date = h.StockInDate, h.StockInNo, p.PartID, vieName = p.PartName, p.Unit,
                                  l.Quantity, l.Price, total = l.TotalBeforeVat, l.Vat, l.VatAmount,
                                  location = loc != null ? loc.LocationCode : l.ActualLocationCode
                              }).ToListAsync();
            var ordered = rows.OrderBy(r => r.date ?? DateTime.MaxValue).ThenBy(r => r.StockInNo).ToList();
            return Results.Ok(new { count = ordered.Count, totalAmount = ordered.Sum(r => r.total), rows = ordered });
        }).RequireAuthorization();


        // ===== 🔴 #5882 SỬA LẠI THEO ĐÚNG #415 (`FrmReportPartTopRevenue`) — bản cũ SAI CÔNG THỨC =====
        // Bản trước tính `revenue = qtyOut * GIÁ HIỆN TẠI của ServicePart.Price` — SAI, vì nguồn thật
        // (`BizCarSv.Inventory.Report.cs:6571`, đã trace ở #415 phía dưới) tính doanh thu từ GIÁ + VAT
        // LỊCH SỬ ghi trên TỪNG DÒNG phiếu xuất tại thời điểm bán (`Price*Qty + Price*Qty*VAT/100`), không
        // phải giá catalog hiện tại — hai con số lệch hẳn khi giá phụ tùng từng đổi. Vá theo đúng SQL nguồn:
        // `sto.Status=3` (Kết thúc) + `StockOutTime` trong [FromDate,ToDate] + `AmountFinal>0` + KHÔNG inner-join
        // ServiceParts (nguồn left-join, phụ tùng mất khỏi danh mục vẫn được TÍNH, chỉ mất tên/đơn vị).
        // 🔴 Nguồn câu cuối `select @Top * from #tbl_Revenue` KHÔNG có order by thật (hai order-by trước đó nằm
        // trên SELECT INTO, không giữ thứ tự) ⇒ TOP N của nguồn là N dòng BẤT KỲ — MiniHTC CỐ Ý lệch nguồn:
        // sắp giảm dần theo doanh thu rồi mới cắt N (tái hiện "bất kỳ" là vô nghĩa, không thể kiểm chứng).
        // Trả cờ `sourceHasNoOrderBy=true` để biết số của WinForm gốc có thể khác thứ tự.
        // ⚠️ Nguồn so `StockOutTime <= '@ToDate'` (chuỗi ngày, ngầm 00:00:00) trên cột datetime ⇒ phiếu xuất
        // SAU 0h ngày cuối bị loại — lỗi lệch-một-ngày kinh điển, giữ nguyên hành vi, trả cờ `endDateExclusive=true`.
        app.MapGet("/api/report/part-toprevenue", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate, int? top) =>
        {
            var outs = db.PartStockOuts.Where(o => o.OrgId == t.OrgId && o.Status == "3");
            if (fromDate.HasValue) outs = outs.Where(o => o.StockOutDate >= fromDate.Value.Date);
            if (toDate.HasValue) outs = outs.Where(o => o.StockOutDate <= toDate.Value.Date);   // #5882: endDateExclusive, dung nguyen loi nguon
            var outIds = outs.Select(o => o.Id);
            var lines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && outIds.Contains(l.StockOutId)).AsNoTracking().ToListAsync();
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId).ToDictionaryAsync(p => p.PartCode);
            var rows = lines.GroupBy(l => l.PartCode).Select(g => {
                parts.TryGetValue(g.Key, out var p);
                var amount = g.Sum(l => (l.Price ?? 0m) * l.Quantity + (l.Price ?? 0m) * l.Quantity * l.VAT / 100m);
                return new { partCode = g.Key, partName = p?.PartName, unit = p?.Unit, amountFinal = amount };
            }).Where(x => x.amountFinal > 0).OrderByDescending(x => x.amountFinal).ToList();
            var limited = top is > 0 ? rows.Take(top.Value).ToList() : rows;
            return Results.Ok(new { count = limited.Count, totalRevenue = limited.Sum(r => r.amountFinal), rows = limited,
                sourceHasNoOrderBy = true, endDateExclusive = true });
        }).RequireAuthorization();


        // ===== 🔴 #5888 SỬA LẠI THEO ĐÚNG #419 (`FrmReportPartVariationPrice`) — bản cũ THIẾU LỌC KỲ + LỌC THỪA =====
        // Nguồn thật (`DoSearch()` → `Ser_InvReportPartTopVariationPrice(fromDate,toDate,top)` → biz LIVE
        // `BizCarSv.Inventory.Report.cs:7125`): lọc `Ser_Inv_StockIn.Status='3'` (đã xác nhận) + `StockinDate`
        // trong [FromDate,ToDate] (mốc HEADER phiếu nhập, không phải dòng chi tiết), INNER JOIN `ser_mst_part`
        // (phụ tùng mất khỏi danh mục biến mất — nhất quán cụm #416/#417/#419). Bản cũ KHÔNG lọc kỳ (dùng TOÀN
        // BỘ lịch sử nhập), KHÔNG giới hạn Top, và tự ý thêm `Where(countPrice>1)` — nguồn KHÔNG có điều kiện
        // này, mọi phụ tùng (kể cả chỉ 1 mức giá) đều xuất hiện. Đã bỏ lọc thừa, thêm lọc kỳ + Top.
        // 📌 #419: `CountPrice` đếm SỐ MỨC GIÁ KHÁC NHAU (DISTINCT), KHÔNG PHẢI số lần nhập — đặt tên rõ
        // `distinctPriceCount`, trả thêm `stockInLineCount` (số dòng nhập thật) để không ai hiểu nhầm.
        app.MapGet("/api/report/part-variationprice", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, int? top) =>
        {
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Can fromDate va toDate." });
            var from = fromDate.Value.Date;
            var to = toDate.Value.Date;   // #5888: so <= toDate nhu nguon, endDateExclusive

            var inIds = db.PartStockIns.Where(s => s.OrgId == t.OrgId && s.Status == "3"
                    && s.StockInDate >= from && s.StockInDate <= to)
                .Select(s => s.Id);
            var lines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId && inIds.Contains(l.StockInId)).AsNoTracking().ToListAsync();
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId).ToDictionaryAsync(p => p.PartCode);

            var rows = lines.Where(l => parts.ContainsKey(l.PartCode))
                .GroupBy(l => l.PartCode).Select(g =>
                {
                    var p = parts[g.Key];
                    var distinctPrices = g.Select(x => x.Price).Distinct().ToList();
                    return new
                    {
                        partCode = g.Key, partName = p.PartName, unit = p.Unit,
                        minPrice = distinctPrices.Count > 0 ? distinctPrices.Min() : (decimal?)null,
                        maxPrice = distinctPrices.Count > 0 ? distinctPrices.Max() : (decimal?)null,
                        distinctPriceCount = distinctPrices.Count, stockInLineCount = g.Count()
                    };
                }).OrderByDescending(x => x.distinctPriceCount).ToList();
            var limited = top is > 0 ? rows.Take(top.Value).ToList() : rows;
            return Results.Ok(new { count = limited.Count, rows = limited, endDateExclusive = true });
        }).RequireAuthorization();


        // ===== Lịch hẹn dịch vụ + bảng khoang/bay (ServiceAppointment — port 1:1 FrmAppList + FrmShowCavityStatus, TCMotor) =====
        // ===== 🔴🔴 #621 PARITY DANH SÁCH LỊCH HẸN — **BẢN KHO ĐÚNG, BẢN ĐẠI LÝ ĐÃ BỊ "TỐI ƯU" LÀM HỎNG** =====
        // DIFF hai bản LIVE cạnh nhau trong cùng file (`BizCarSv.ZTemp.cs`): `Ser_App_GetStatusList01_New20201230`
        //   (đại lý, `_dbDealer`) vs `Ser_App_GetStatusList01_WH_New20201230` (kho, `_dbWH`).
        // 3B: laptop `:26252`/`:26679` md5 `8d3e14c4`/`781a052e` **KHỚP** máy 150 `:26271`/`:26698` (lệch **+19**
        //   dòng, căn theo TÊN chứ không theo số dòng).
        //
        // 🔴🔴🔴 **BẢN ĐẠI LÝ: `ORDER BY` ĐẶT TRÊN `SELECT … INTO` ⇒ VÔ NGHĨA, RỒI `TOP 500` MẤT SẮP XẾP** (#415):
        //   Bản đại lý **tách đôi** câu truy vấn và tự ghi chú lý do:
        //     `select tpro.* **into #tmpro1** from #tmpro where (1=1) **order by tpro.AppDateTime asc**;`
        //     `--ToanNH nâng cấp tách riêng order by tpro.AppDateTime asc`
        //     `--Do lệnh order by để trong hàm join có dữ liệu lớn gây chậm`
        //     `select **top 500** tpro.*, … from #tmpro1 tpro left join … where (1=1) **--order by tpro.AppDateTime asc**;`
        //   ⇒ `ORDER BY` trên một `SELECT … INTO` **không bảo toàn thứ tự** của bảng tạm, và câu lấy `TOP 500` thì
        //     `order by` đã **bị comment**. ⇒ Màn lịch hẹn của **cổng đại lý** trả **500 dòng BẤT KỲ**, không phải
        //     500 lịch hẹn sớm nhất. Đúng bẫy #415 — và ở đây nó do **một lần tối ưu hiệu năng** gây ra.
        //   ⚪ **BẢN KHO THÌ ĐÚNG**: không tách bảng tạm, `order by tpro.AppDateTime asc` nằm **trong chính câu**
        //     `top 500` ⇒ cắt đúng 500 lịch hẹn sớm nhất. ⇒ **Bản "cũ hơn về hình thức" lại là bản đúng**; nối tiếp
        //     #616 và #618 — **không suy được** "bản mới/bản nâng cấp thì đúng hơn".
        //   📌 Port sắp tường minh **trước khi** cắt, và nêu cờ để giải thích vì sao số liệu hai cổng lệch nhau.
        // 🔴 **CỘT GHÉP CHUỖI CHẾT VÌ MỘT VẾ ĐẾN TỪ `left join`**:
        //     `(tm.TradeMarkName + ' - ' + **mdl.ModelName**) as TradeMarkNameModel` — `mdl` là `left join` ⇒ xe
        //   thiếu mã model thì **cả cột ghép là NULL** (không phải `"Hãng - "`), trong khi cột `TradeMarkName` đứng
        //   riêng vẫn có giá trị ⇒ trên lưới hiện **ô trống khó hiểu**. Cần `isnull(mdl.ModelName, '')`.
        // 🔴 **HAI BẢN ĐỌC DANH MỤC Ở HAI DB** (bằng chứng thứ hai sau #619, củng cố phần RÚT LẠI):
        //     đại lý: `left join [@strDBName_CommonCenter].[dbo].ser_mst_Model` · `… .sys_user u`
        //     kho   : `left join **ser_mst_Model**`                              · `left join **sys_user** u`
        //   ⇒ Không phải "đợt di trú" theo thời gian mà là **phân kỳ theo CỔNG**: mỗi cổng đọc danh mục ở DB của nó.
        // ⚪ Âm tính (đã ghi ở #474, không soi lại): thiếu `strDateTimeline` ở bản kho · ba bộ dựng mệnh đề khác quy
        //   ước · ba `inner join` làm rơi lịch hẹn thiếu khách/xe/hãng · `join` ≡ `inner join`.
        // ⚠️ Khác biệt nhỏ: bản kho `drop table #tmpro;` **đang chạy**, bản đại lý để **comment** cả hai lệnh drop.
        // 📌 Lượt PARITY — bổ sung cờ cho `/api/appointments` đã có, **không** tăng bộ đếm màn.

        // ===== 🔴 #474 BỘ LỌC THẬT CỦA MÀN DANH SÁCH LỊCH HẸN — `Ser_App_GetStatusList01_New20201230` =====
        // #285 mới port **bảng nhãn trạng thái**; bản thân **bộ lọc** thì endpoint này còn thiếu 4/6.
        // Nguồn (`ZTemp.cs:26252`) dùng **BA bộ dựng mệnh đề khác quy ước nhau trong CÙNG một truy vấn**:
        //   · `BuildClauseConditionSingle("and","car.PlateNo","like","@strPlateNoParttern",…)` — **tự cấp toán tử**,
        //     giá trị bind NGUYÊN VĂN ⇒ người gọi phải tự thêm `%`.
        //   · `BuildClause("and","cus.CusName", …)` · `"ro.AppDateTimeFrom"` · `"ro.Creator"` — **ĐÒI toán tử ở đầu
        //     chuỗi**; thiếu toán tử là **bỏ im lặng** (luật #410).
        //   · `BuildClauseConditionList("and","ro.AppTypeCode", strAppTypeCodeList, "|")` — **KHÔNG đọc toán tử**,
        //     mọi token thành giá trị IN. Truyền `"= TYPE1"` vào đây thì `"="` bị coi là **một mã loại**.
        //   ⇒ Cùng một màn, ba tham số ba luật. Port mô hình hoá theo NGHĨA (contains / equals / IN) và ghi rõ.
        //
        // 🔴 **BỘ LỌC "LÁT CẮT THỜI ĐIỂM" `strDateTimeline`** — chỉ bản Main có:
        //     `and (ro.AppDateTimeFrom <= X and ro.AppDateTime >= X)`
        //   tức "lịch hẹn **đang mở tại thời điểm X**" (X nằm trong khoảng từ–đến), KHÔNG phải "hẹn trong ngày X".
        //   Bản `_WH_New20201230` **không có** mệnh đề này (46 → 37 dòng SQL) ⇒ màn kho **không lọc được theo lát
        //   cắt thời điểm**, trả nhiều dòng hơn. Cờ `timelineFilterMissingInWhBranch`.
        // ⚠️ **BAKE-PARAM MIX**: riêng mệnh đề này nối chuỗi có nháy (`"… <= '" + strDateTimeline + "'"`) trong khi
        //   các mệnh đề anh em đều dùng tham số ⇒ trộn hai lối trong một câu (lệ đã ghi ở sổ). Port dùng tham số thật.
        // ⚪ KIỂM TRA ÂM TÍNH (#403): mệnh đề này **CÓ** guard `if (!StringUtils.IsEmpty(strDateTimeline))` ⇒
        //   bỏ trống thì **không lọc**, KHÔNG rơi vào bẫy `<= ''` trả 0 dòng. Ghi lại để lượt sau khỏi soi lại.
        // ⚪ `inner join` (Main) vs `join` (WH) sang `Ser_Customer`/`Ser_Car`/`Ser_MST_TradeMark` — **cùng nghĩa**,
        //   không phải khác biệt. (Nhưng vẫn là 3 INNER ⇒ thiếu khách/xe/hãng là **mất dòng lúc ĐỌC**.)
        // ===== 🔴 #542 VÁ TRA CỨU LỊCH HẸN THEO BẢN MÁY TÍNH BẢNG `Ser_App_GetX_New20220926` =====
        // Nguồn: `BizCarSv.Tab.cs:2329 Ser_App_GetForTab_New20210108` — **vỏ bọc**, thân thật là
        //   `Ser_App_GetX_New20220926` (`:4114`). Bản port cũ (#474) mới phủ 4 bộ lọc, còn thiếu **ba** thứ:
        //
        // 🔴 **1) KHOẢNG THỜI GIAN GIAO NHAU — BỐN VẾ `OR`, không phải một mốc**:
        //   Nguồn dựng khi có **cả** `DateTimelineFrom` lẫn `DateTimelineTo`:
        //     `and (( AppDateTime BETWEEN từ..đến )`
        //     ` or ( AppDateTimeFrom BETWEEN từ..đến )`
        //     ` or ( AppDateTimeFrom >= từ and AppDateTime <= đến )`
        //     ` or ( AppDateTimeFrom <= từ and AppDateTime >= đến ))`
        //   ⇒ Bốn kiểu **chồng lấn** giữa lịch hẹn và khoảng hỏi (bắt đầu trong, kết thúc trong, nằm trong,
        //     bao trùm). Bản port cũ chỉ có `timeline` **một mốc** ⇒ **bỏ sót** lịch hẹn bao trùm/giao một phần.
        // 🔴 **2) NỐI CHUỖI THẲNG GIÁ TRỊ CLIENT**: bốn vế trên ghép bằng `"... >= '" + strDateTimelineFrom + "'"`
        //   — **không tham số hoá** ⇒ bề mặt **tiêm SQL ở bộ lọc ĐỌC** (họ #536/#538 vốn ở câu XOÁ).
        // 🔴 **3) PHÂN TRANG + TỔNG SỐ**: nguồn có `#tbl_Ser_App_Filter_Draft` với `identity()` rồi lọc
        //   `MyIdxSeq` theo `@nFilterRecordStart/@nFilterRecordEnd`, và trả riêng `select Count(0) MyCount`.
        //   Bản port cũ cắt cứng `Take(500)`, **không** trả tổng ⇒ client không biết còn bao nhiêu.
        //   ⚠️ Nhưng `identity()` lại gán trên `select distinct … **không có `order by`**` (y hệt #533)
        //     ⇒ **trang không ổn định**. Port sắp tường minh trước khi cắt + cờ `sourceHasNoOrderBy`.
        // 🔴 **4) HAI `inner join` LÀM RƠI DÒNG**: `inner join ser_Customer on sera.CusID = cus.CusID` và
        //   `inner join ser_car on sera.carid = car.carid and sera.cusid = car.cusid` ⇒ lịch hẹn **chưa gắn
        //   khách/xe** (khách vãng lai đặt hẹn) **biến mất khỏi danh sách** — luật #410. MiniHTC lưu lịch hẹn
        //   phẳng nên **không** rơi; nêu cờ `sourceInnerJoinsDropUnlinkedAppointments` để biết vì sao số lệch.
        // ⚪ `left join sys_user su on Creator = UserCode and DealerCode = DealerCode` — **không cột nào của `su`**
        //   được select, **không** điều kiện WHERE nào trên `su` ⇒ LEFT **còn sống nhưng THỪA** (họ #414
        //   "khai báo rồi không dùng"): chỉ tốn một phép nối cross-DB mỗi lần tra.
        // ===== 🔴🔴🔴 #769 `idocNet_Support_Ser_App_Get` / `_GetWH` — HÀM ĐỌC LỊCH HẸN **THỨ BA** =====
        // `BizCarSv.ZTemp.cs:33051-33203` md5 `49cf7f3a` và `:33204-33356` md5 `f4a9e61e` — hai vỏ bọc gọi **CÙNG MỘT**
        // thân `idocNet_Support_Ser_App_GetX` (`:33357-33671`), chỉ khác handle truyền vào (`_dbMain` vs `_dbWH`).
        // 🔴 BƯỚC 3B (bắt buộc kỹ vì `ZTemp.cs` **khác nhau giữa hai máy**, +19 dòng ở 150): hàm X ở laptop `:33357-33671`,
        //   ở máy 150 `:33376-33690` — **lệch đúng 19 dòng**, nhưng md5 **chuẩn hoá** của cả hai đều là `cefec818…`
        //   ⇒ **nội dung giống hệt**. Đây là lý do phải so md5 của **vùng đã chuẩn hoá**, không so số dòng.
        //
        // ⚪⚪⚪ **PHẢN VÍ DỤ ĐÓNG LẠI MỘT PHÁT HIỆN CŨ (#542): `left join sys_user` KHÔNG phải join chết cố hữu**
        //   #542 ghi cho `Ser_App_Get…`: *"`left join sys_user su` — không select cột nào, không điều kiện nào"* (join chết).
        //   Hàm thứ ba này join **y hệt** nhưng **có dùng**:
        //     `left join sys_user u on ro.creator = u.Usercode **and** ro.dealercode = u.dealercode` … và `select … **u.UserName**`
        //   ⇒ Cùng một bảng, cùng một khoá, một hàm lấy tên người tạo, một hàm bỏ không ⇒ join chết ở #542 là **LỖI**
        //     (bỏ sót cột khi chép), **không phải** quy ước "join thừa cho vui". Ba hàm đọc cùng nghiệp vụ mới đủ để chốt.
        //
        // 🔴🔴🔴 **PHÂN TRANG: `identity(bigint,0,1)` MÀ KHÔNG CÓ CẢ `ORDER BY` VÔ NGHĨA**
        //   `select identity(bigint, 0, 1) MyIdxSeq, ro.*, … into #tmpro from Ser_App ro … where (1=1) <9 mệnh đề>;`
        //   — **không một `order by` nào**, rồi cắt trang `where (t.MyIdxSeq >= @nFilterRecordStart) and (… <= @nFilterRecordEnd)`.
        //   ⇒ Nặng hơn #766 (ở đó ít nhất có `order by` dù vô nghĩa) và ngang #767: **đánh số hoàn toàn tuỳ ý**.
        // 🔴🔴 **HAI TẦNG GIỚI HẠN CHỒNG NHAU, THEO HAI THỨ TỰ KHÁC NHAU**
        //   Sau khi đã cắt `[RecordStart..RecordEnd]` bằng `MyIdxSeq`, câu trả về còn:
        //     `select **top 500** tpro.*, … from #tbl_Ser_App_Filter tpro … **order by tpro.AppDateTime asc**;`
        //   ⇒ (a) xin trang > 500 dòng thì **500 dòng cuối biến mất im lặng**; (b) trang được **cắt** theo `MyIdxSeq`
        //     nhưng **hiển thị** theo `AppDateTime` ⇒ nội dung các trang **không liên tục theo thời gian**: cùng một
        //     ngày có thể nằm rải ở nhiều trang, và không trang nào cho biết điều đó.
        //   ⚪ Riêng cặp `top 500` + `order by` này thì **đúng luật #415** (TOP có ORDER BY trong chính câu) — cái sai
        //     nằm ở chỗ **thứ tự cắt ≠ thứ tự hiện**, không phải ở bản thân `top`.
        //
        // 🔴🔴 **BA `inner join` — MẤT THƯƠNG HIỆU LÀ MẤT LỊCH HẸN**: `ser_Customer`, `ser_car`, và
        //     `inner join ser_mst_TradeMark tm on car.TradeMarkCode = tm.TradeMarkCode **and ro.DealerCode = tm.DealerCode**`
        //   ⇒ danh mục thương hiệu **theo từng đại lý** (đúng khuôn `Sys_Object` ở #761) ⇒ đại lý **chưa khai** thương hiệu
        //     nào thì **toàn bộ lịch hẹn của xe hiệu đó biến mất** khỏi màn — không thông báo.
        // 🔴 `(tm.TradeMarkName + ' - ' + mdl.ModelName) as TradeMarkNameModel` — `mdl` là **left join** ⇒ xe chưa gắn model
        //   ⇒ **cả chuỗi NULL** (không phải chỉ thiếu vế sau). Cùng bệnh nối chuỗi SQL đã ghi ở #750.
        // 🔴 **Bảng mã `AppStatus` viết HAI lần trong cùng một hàm** (một ở `#tmpro` → `StatusName`, một ở câu trả về
        //   → `NewAppStatus`), **cả hai đều không có `else`** ⇒ mã lạ cho ra NULL, và sửa một chỗ thì quên chỗ kia.
        // ⚪ `isnull(cus.Tel, isnull(cus.mobile, cus.contTel)) as CusTel` — dự phòng ba cấp, viết đúng.
        app.MapGet("/api/appointments", async (AppDbContext db, ITenantContext t, string? plate, string? status,
            DateTime? date, string? cusName, string? creator, string? appTypeCodes,
            DateTime? appDateTimeFrom, DateTime? timeline, string? scope,
            DateTime? timelineFrom, DateTime? timelineTo, int? recordStart, int? recordCount) =>
        {
            var isWh = string.Equals(scope?.Trim(), "wh", StringComparison.OrdinalIgnoreCase);
            var q = db.ServiceAppointments.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(plate)) q = q.Where(x => x.PlateNo != null && x.PlateNo.Contains(plate!));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.AppStatus == status);
            if (date.HasValue) { var d0 = date.Value.Date; var d1 = d0.AddDays(1); q = q.Where(x => x.AppFrom >= d0 && x.AppFrom < d1); }
            // #474: bốn bộ lọc còn thiếu của nguồn.
            if (!string.IsNullOrWhiteSpace(cusName)) q = q.Where(x => x.CusName != null && x.CusName.Contains(cusName!.Trim()));
            if (!string.IsNullOrWhiteSpace(creator)) q = q.Where(x => x.Creator == creator!.Trim());
            if (appDateTimeFrom.HasValue) q = q.Where(x => x.AppFrom >= appDateTimeFrom);
            if (!string.IsNullOrWhiteSpace(appTypeCodes))
            {
                // BuildClauseConditionList: tách theo "|", MỌI token là giá trị IN (không có toán tử).
                var codes = appTypeCodes!.Split((char)124, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                if (codes.Count > 0) q = q.Where(x => x.AppTypeCode != null && codes.Contains(x.AppTypeCode));
            }
            // Lát cắt thời điểm — CHỈ bản Main có; bản kho bỏ qua.
            var timelineApplied = false;
            if (timeline.HasValue && !isWh)
            {
                q = q.Where(x => x.AppFrom <= timeline && x.AppTo >= timeline);
                timelineApplied = true;
            }
            // #542 Khoảng GIAO NHAU bốn vế — đúng nguồn (chỉ áp khi có ĐỦ hai đầu, như nguồn).
            var timelineRangeApplied = false;
            if (timelineFrom.HasValue && timelineTo.HasValue)
            {
                var f = timelineFrom.Value; var e = timelineTo.Value;
                q = q.Where(x => (x.AppTo >= f && x.AppTo <= e)
                    || (x.AppFrom >= f && x.AppFrom <= e)
                    || (x.AppFrom >= f && x.AppTo <= e)
                    || (x.AppFrom <= f && x.AppTo >= e));
                timelineRangeApplied = true;
            }

            // #542 Tổng số TRƯỚC khi cắt trang — nguồn trả riêng bảng MySummary (Count(0) MyCount).
            var myCount = await q.CountAsync();
            var start = Math.Max(0, recordStart ?? 0);
            var take = recordCount is > 0 ? recordCount!.Value : 500;
            var items = await q.OrderBy(x => x.AppFrom).ThenBy(x => x.Id).Skip(start).Take(take).Select(x => new
            {
                x.Id, x.AppNo, x.DealerCode, x.CavityID, CavityName = db.Cavities.Where(cv => cv.OrgId == t.OrgId && cv.CavityNo == x.CavityID).Select(cv => cv.CavityName).FirstOrDefault(), x.PlateNo, x.CusName, x.Mobile, x.ModelName, x.AppTypeCode,
                appFrom = x.AppFrom.ToString("yyyy-MM-dd HH:mm"), appTo = x.AppTo.ToString("yyyy-MM-dd HH:mm"), x.AppStatus, x.Note, x.CVDVCode, x.QuoteNo, x.CusRequest, x.FirstContactDateTime,
                 
                x.CarID,   // #319 §12: phải có ở CẢ GET lẫn POST
                // #323 §12: 4 cột ngày/giờ THÔ + 2 mã gốc — trả kèm để đối chiếu với AppFrom/AppTo đã gộp.
                x.AppDateTime, x.AppTime, x.AppDateTimeFrom, x.AppTimeFrom,
                 
                // #270 §12: cot bo sung co mat o CA GET lan POST
                x.CusID, x.Vin, x.HCCPushStatus, x.HCCPushDateTime,
                x.HCCFinishStatus, x.HCCFinishDateTime,   // #351 §12: ve DONG phai nhin thay duoc nhu ve MO
                // #282 §12
                x.Creator, x.CusAddress, x.CusTel, x.InsNo, x.Source,
                x.LastContactDateTime,
                serviceItems = db.AppointmentServiceItems.Count(i => i.OrgId == t.OrgId && i.AppNo == x.AppNo),
                partItems = db.AppointmentPartItems.Count(i => i.OrgId == t.OrgId && i.AppNo == x.AppNo)
            }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                // ===== #542 =====
                myCount, recordStart = start, recordCount = take,
                timelineRangeApplied,
                timelineRangeIsFourWayOverlap = "AppDateTime trong / AppDateTimeFrom trong / nam trong / bao trum",
                timelineValuesConcatenatedInSource = "'\" + strDateTimelineFrom + \"' — khong tham so hoa",
                sourceHasNoOrderBy = "identity() tren select distinct khong order by => trang khong on dinh",
                // ===== #769: hàm đọc lịch hẹn THỨ BA (`idocNet_Support_Ser_App_Get`/`_GetWH`) =====
                thirdReaderPagingWorse = "#769: idocNet_Support_Ser_App_GetX dung identity(bigint,0,1) MA KHONG CO CA order by vo nghia, roi cat trang bang MyIdxSeq",
                thirdReaderDoubleLimit = "#769: sau khi cat [RecordStart..RecordEnd] con them top 500 + order by tpro.AppDateTime asc => xin trang >500 dong thi mat im lang, va thu tu CAT (MyIdxSeq) khac thu tu HIEN (AppDateTime) => trang khong lien tuc",
                thirdReaderInnerJoinTradeMark = "#769: inner join ser_mst_TradeMark on car.TradeMarkCode = tm.TradeMarkCode AND ro.DealerCode = tm.DealerCode => danh muc thuong hieu theo tung dai ly; dai ly chua khai thi MAT SACH lich hen cua xe hieu do",
                deadLeftJoinIsABugNotConvention = "#769 DONG LAI #542: cung left join sys_user voi cung khoa (creator + dealercode), ham thu ba CO select u.UserName => join chet o #542 la LOI bo sot cot, khong phai quy uoc",
                thirdReaderStatusMapTwice = "#769: bang ma AppStatus viet HAI lan trong cung mot ham (StatusName va NewAppStatus), ca hai KHONG co else",
                thirdReaderTwoMachinesVerified = "#769 BUOC 3B: ZTemp.cs lech 19 dong giua hai may nhung md5 CHUAN HOA cua ham X deu la cefec818 => noi dung giong het",
                sourceInnerJoinsDropUnlinkedAppointments = "inner join ser_Customer + ser_car",
                deadLeftJoinInSource = "left join sys_user su — khong select cot nao, khong dieu kien nao",
                // ===== #474 =====
                scope = isWh ? "wh" : "main",
                timelineApplied,
                timelineFilterMissingInWhBranch = true,
                // ===== #621 =====
                dealerVariantLostOrderingByOptimization = "ban DAI LY tach doi cau truy van: select tpro.* INTO #tmpro1 … ORDER BY tpro.AppDateTime asc (order by tren SELECT INTO la VO NGHIA) roi cau select top 500 co --order by BI COMMENT => man lich hen cong dai ly tra 500 dong BAT KY, khong phai 500 lich hen som nhat (bay #415)",
                optimizationCommentInSource = "--ToanNH nang cap tach rieng order by tpro.AppDateTime asc / --Do lenh order by de trong ham join co du lieu lon gay cham",
                whVariantOrdersCorrectly = "ban KHO khong tach bang tam, order by nam TRONG chinh cau top 500 => cat dung 500 lich hen som nhat; ban cu hon ve hinh thuc lai la ban DUNG (noi tiep #616/#618)",
                portOrdersBeforeTake = true,
                concatColumnDiesFromLeftJoin = "(tm.TradeMarkName + ' - ' + mdl.ModelName) as TradeMarkNameModel — mdl den tu LEFT JOIN => xe thieu ma model thi CA COT ghep la NULL (khong phai Hang - ), trong khi cot TradeMarkName dung rieng van co gia tri => luoi hien o trong kho hieu; can isnull(mdl.ModelName, '')",
                twoGatewaysReadCatalogsFromTwoDbs = "dai ly doc ser_mst_Model va sys_user CHEO sang DB Main; kho doc CUC BO => bang chung thu hai sau #619 rang day KHONG phai dot di tru theo thoi gian ma la PHAN KY THEO CONG",
                dropTempTableActiveOnlyInWhVariant = "ban kho drop table #tmpro dang chay; ban dai ly de comment ca hai lenh drop",
                appTypeCodesIsInListNotOperator = true,
                bakeParamMixInSource = true,
                timelineHasEmptyGuard = true,
            });
        }).RequireAuthorization();


        // Đặt lịch hẹn. Guard: giờ kết thúc > bắt đầu; không trùng khoang cùng lúc (bay không được đặt chồng giờ).
        // ===== 🔴 #331 ĐẶT LỊCH TỪ ỨNG DỤNG DI ĐỘNG (TVO) — `HTCMobileTVO_Ser_App_Create_New20210423` =====
        // (`BizCarSv.TVO.cs:1808`). TRACE TWIN: WS `:37191` gọi bản `_New20210423` ⇒ bản trần (`:1120`) CHẾT.
        // BƯỚC 3B: md5 file TVO **giống hệt** giữa laptop (`V20.2023.Release.V2`) và máy 150 (`V20.2023.Release`).
        //
        // Đây KHÔNG phải bản sao của `POST /api/appointments`: kênh này là **khách tự đặt**, chưa chắc đã có
        // hồ sơ ⇒ nguồn **tự sinh khách + xe** rồi mới tạo lịch. Ba khác biệt cốt lõi so với kênh nội bộ:
        //
        // 🔴 (1) DANH TÍNH KHÁCH TRA THEO **BIỂN SỐ**, không theo tên/điện thoại:
        //       `from Ser_Car t inner join Ser_Customer f on t.CusID = f.CusID`
        //       `where t.PlateNo = @strPlateNo and f.DealerCode = @strDealerCode and t.IsActive = '1'`
        //     ⇒ Biển số đã có tại đại lý đó ⇒ **dùng lại khách + xe cũ**, và tên/di động/địa chỉ vừa gửi lên
        //       bị **BỎ QUA HOÀN TOÀN** (nguồn không cập nhật gì lên hồ sơ cũ). Người đặt hộ, người mua lại xe,
        //       hay gõ nhầm biển đều rơi vào hồ sơ của chủ cũ. Giữ 1:1 vì đây là luật danh tính của kênh,
        //       nhưng trả `customerMatchedByPlate` để chỗ đối chiếu nhìn thấy khi nào hồ sơ cũ được tái dùng.
        //
        // 🔴 (2) **KHÔNG có guard chồng giờ**. Kênh nội bộ (#325) chặn trùng khoang bằng `MyCheck_DateTime_Cavity`
        //     với đủ **3 nhánh** (gồm nhánh bao trùm); kênh di động này **không gọi hàm nào tương tự** —
        //     ⇒ khách tự đặt **đè lên lịch đã có** được. Không tự thêm guard (lệ #299: không tự chế luật),
        //       trả cờ `overlapNotChecked` để lệch với kênh nội bộ là lệch **nhìn thấy được**.
        //
        // 🔴 (3) `AppDateTime` ghi **THÔ**, không cắt ngày như kênh nội bộ:
        //     TVO: `dt_Ser_App.Rows[0]["AppDateTime"] = strAppDateTime;` (nguyên chuỗi client gửi)
        //     nội bộ (#323): `… = Convert.ToDateTime(str).ToString("yyyy-MM-dd");` (**cắt còn ngày**)
        //     ⇒ **cùng một cột, hai kênh ghi hai định dạng khác nhau** — đúng kiểu lệch mà sweep #320 truy.
        //       Port giữ nguyên thô, trả `appDateTimeRawNote`.
        //
        // ⚠️ `Source` **đóng cứng** `"HYUNDAIME"` trong nguồn (có chú thích "Fix cứng") ⇒ không cho client đặt.
        // ⚠️ `AppStatus = "1"` ghi thẳng chữ số — cùng từ vựng thô của #319, không phải nhãn hiển thị.
        // ⚠️ `CreatedDate` dạng `"yyyy-MM-dd HH:mm"` ⇒ **cắt GIÂY** (khác #330 giữ giây).
        //
        // 📌 `alColumnEffective` trong nguồn được tạo RỖNG rồi truyền thẳng vào `SaveData` — biến chết,
        //   không lọc cột nào. Không port.
        // 📌 NỢ ĐÃ KHAI (giữ nguyên nợ chung của fleet, không phát sinh mới ở lượt này):
        //   nguồn ghi **ba** CSDL `_dbMain` + `_dbWH` + `_dbDealer` trong một giao dịch; MiniHTC một CSDL.
        //   Nguồn còn gọi HTTP `NotifyNewAppointment` sang HCC **bên trong giao dịch đang mở** (giữ khoá
        //   suốt lời gọi mạng) — tầng HTTP HCC vẫn là nợ; ở đây chỉ trả `pendingAppCount` mà HCC cần.
        // ===== 🔴 #372 API MOBILE: KHÁCH ĐẾN HẠN BẢO DƯỠNG (`HTCMobileTVO_GetServiceReminders`) =====
        // Nguồn: `BizCarSv.TVO.cs:426-620` — chuỗi 4 bảng tạm `_Draft_01` → `_Draft_02` → `_Draft` → `_Filter`.
        // Chú thích của chính nguồn: *"API này trả về danh sách KH đến hạn bảo dưỡng và làm dịch vụ"*.
        //
        // 🔴 **THAM SỐ NGÀY KHÔNG PHẢI KHOẢNG**: nguồn gán `strFromDate` và `strToDate` **cùng bằng**
        //   `StandardizeDate(strDate)` ⇒ luôn chỉ lọc **ĐÚNG MỘT NGÀY**. Tên biến `From`/`To` gợi ý một
        //   khoảng, nhưng không có tham số thứ hai nào để truyền. Đừng "sửa cho tiện" thành khoảng ngày.
        // 🔴 **PHÂN TRANG KHÔNG PHÂN ĐƯỢC**: `nFilterRecordStart` đóng cứng `0`, `nFilterRecordEnd = start + count - 1`
        //   ⇒ API **luôn trả về `count` bản ghi ĐẦU TIÊN**, không có đường nào lấy trang 2. Ứng dụng mobile
        //   chỉ "xem thêm" được bằng cách tăng `count`. Giữ 1:1 và báo cờ.
        // 🔴 **TRỤC CHỌN BẢN ĐẠI DIỆN LÀ LẦN SỬA CUỐI**, không phải lần tạo:
        //   `select top 1 ro.ROID … order by ro.LogLUDateTime desc`
        //   ⇒ Một lệnh cũ chỉ cần **bị sửa vặt** (đổi ghi chú, cập nhật hành chính) là **nhảy lên làm đại diện**
        //     cho khách đó. Khác hẳn `Tab.cs:8487` (#310) vốn chọn theo `CreatedDate` — cùng mẫu "top 1 lấy
        //     bản đại diện" nhưng **hai trục khác nhau** trong cùng một hệ.
        // ⚠️ Gộp theo `CusID` lấy `max(ReminderMaintanceDate)` — nhưng bước trước đã lọc về đúng một ngày,
        //   nên phép `max` này chỉ còn tác dụng khi cột có phần GIỜ. Giữ nguyên, không rút gọn.
        // ⚠️ **KHÔNG lọc đại lý** ở bất kỳ bước nào ⇒ API trả khách của TOÀN hệ. Chạy trên DB Main.
        // 📌 Đối chiếu 3 cây: laptop `.V2` = 150 `.Release` (md5 `7860ef59`); `V20` khác md5 cả file nhưng
        //   **vùng hàm 426-560 giống hệt** (`c5ea1781`) ⇒ hàm chưa từng đổi.
        // ===== 🔴🔴 #562 SỬA #372: **PORT NHẦM BẢN CHẾT** — bản LIVE là `_20210603`, và nó ĐỔI HÌNH DẠNG KẾT QUẢ =====
        // TRACE WS (luật "đọc thân WS trước"): `HTCWSCarSvTab/WSCarSvTab.asmx.cs:4747` gọi
        //   `_biz.HTCMobileTVO_GetServiceReminders_**20210603**` ⇒ **bản có hậu tố ngày mới là bản SỐNG**.
        //   Bản trần `:426` (mà #372 đã port) chỉ còn được gọi từ `WSCarSvTab.asmx.**20210412**.cs` — **file WS cũ**.
        // ⚠️ **Bẫy đánh lừa**: bản `_20210603` đặt `strFunctionName = "HTCMobileTVO_GetServiceReminders"` —
        //   **không có hậu tố** ⇒ log, mã lỗi, tên SQL debug đều ghi tên bản trần. Ai truy theo **log** sẽ
        //   kết luận bản trần đang chạy. Chỉ **thân WS** mới nói đúng.
        //
        // 📐 DIFF hai bản (luật #414) — khác biệt thật nằm ở **CÁCH CHỌN BẢN ĐẠI DIỆN**, tức **HÌNH DẠNG KẾT QUẢ**:
        //   · Bản **chết**: gom theo `CusID` → `max(ReminderMaintanceDate)` → `top 1 … order by LogLUDateTime desc`
        //     ⇒ **một KHÁCH một dòng**, trục chọn = **lần sửa cuối**.
        //   · Bản **sống**: gom theo `(sc.PlateNo, ro.DealerCode)` → `Max(ro.ROID)`
        //     ⇒ **một XE tại một ĐẠI LÝ một dòng**; khách có ba xe ra **ba dòng**; trục chọn = **ROID lớn nhất**.
        //   ⇒ Đây đúng là câu §12 không bắt được: *"một bản ghi là một CHỨNG TỪ hay một DÒNG?"* — đổi bản là
        //     đổi **số dòng** mà mobile nhận, không phải đổi vài cột.
        //
        // 🔴 **BỘ LỌC NGẦM Ở BẢN SỐNG — `#tblSer_RO_Max` KHÔNG GIỚI HẠN THEO KỲ**:
        //     `from #tbl_PlateNo_DealerCode t inner join Ser_RO ro on ro.DealerCode = t.DealerCode`
        //     `inner join Ser_Car sc on ro.CarID = sc.CarID and t.PlateNo = sc.PlateNo`
        //   Bảng `Ser_RO` ở đây nối theo **biển + đại lý**, **không** nối lại với `#tbl_Ser_RO_Draft_01` ⇒ quét
        //   **TOÀN BỘ lịch sử** lệnh của xe đó, rồi lấy `Max(ROID)`. Sau đó `#tbl_Ser_RO_Draft_02` nối
        //   `t.ROID = f.ROID` với Draft_01 ⇒ **xe nào có lệnh mới hơn nằm NGOÀI ngày lọc thì bị loại sạch**.
        //   ⇒ Thành ra một luật nghiệp vụ ngầm: *"chỉ nhắc khi lần vào xưởng gần nhất chính là lần đang xét"*.
        //   Dòng đáng lẽ giới hạn kỳ **bị comment ngay tại đó**: `--and ro.ReminderMaintanceDate >= @strFromDate`.
        // 🔴 `Max(ro.ROID)` = **giả định ROID tăng dần theo thời gian** — phụ thuộc ngầm vào cách sinh khoá,
        //   khác hẳn bản chết vốn sắp theo `LogLUDateTime`. Hai bản có thể chọn **hai lệnh khác nhau** cho cùng một xe.
        // ⚠️ Bản sống kết bằng `RollbackSafety` (đọc thuần); bản chết gọi `CommitSafety` dù **không ghi gì**.
        // 📌 Giữ tham số `variant`: mặc định `live` (bản đang chạy). `legacy` chạy lại logic #372 để **đối chiếu**
        //   — cùng một ngày, hai bản trả **số dòng khác nhau**, và endpoint nói rõ chênh bao nhiêu.
        app.MapGet("/api/tvo/service-reminders", async (AppDbContext db, ITenantContext t, DateTime? date, int? count,
            string? variant) =>
        {
            var day = (date ?? DateTime.Today).Date;
            var take = count is > 0 ? count!.Value : 50;
            var isLegacy = string.Equals((variant ?? "live").Trim(), "legacy", StringComparison.OrdinalIgnoreCase);

            // _Draft_01: lệnh có ngày hẹn bảo dưỡng RƠI ĐÚNG NGÀY ĐÓ (from = to, không phải khoảng).
            var next = day.AddDays(1);
            var pool = await db.RepairOrders
                .Where(r => r.OrgId == t.OrgId
                            && r.ReminderMaintanceDate >= day && r.ReminderMaintanceDate < next
                            && r.CusID != null)
                .Select(r => new { r.Id, roid = r.Id, r.RONo, r.CusID, r.CarID, r.Vin, r.DealerCode,
                                   r.LicensePlate,   // #562 bản sống gom theo (BIỂN SỐ, ĐẠI LÝ)
                                   r.ReminderMaintanceDate, r.LogLUDateTime })
                .ToListAsync();

            // _Draft_02 + _Draft: mỗi khách lấy mốc hẹn LỚN NHẤT, rồi trong đó chọn lệnh SỬA GẦN NHẤT.
            var legacyPicked = pool
                .GroupBy(r => r.CusID!)
                .Select(g =>
                {
                    var maxDate = g.Max(x => x.ReminderMaintanceDate);
                    var sameDate = g.Where(x => x.ReminderMaintanceDate == maxDate).ToList();
                    // TRỤC = LogLUDateTime (lần sửa cuối), KHÔNG phải ngày tạo — đúng bản CHẾT :426.
                    var rep = sameDate.OrderByDescending(x => x.LogLUDateTime).First();
                    return new { rep, candidates = sameDate.Count };
                })
                .ToList();

            // ===== #562 BẢN SỐNG `_20210603` — gom theo (BIỂN SỐ, ĐẠI LÝ), đại diện = ROID lớn nhất =====
            // #tblSer_RO_Max: quét TOÀN BỘ lịch sử lệnh của (biển, đại lý) — KHÔNG giới hạn ngày (đúng nguồn).
            var pairs = pool.Select(r => new { plate = r.LicensePlate, dealer = r.DealerCode ?? "" })
                .Distinct().ToList();
            var plates = pairs.Select(p => p.plate).Distinct().ToList();
            var allRo = await db.RepairOrders
                .Where(r => r.OrgId == t.OrgId && plates.Contains(r.LicensePlate))
                .Select(r => new { r.Id, r.LicensePlate, r.DealerCode })
                .ToListAsync();
            var maxRoIds = allRo
                .Where(r => pairs.Any(p => p.plate == r.LicensePlate && p.dealer == (r.DealerCode ?? "")))
                .GroupBy(r => new { r.LicensePlate, dealer = r.DealerCode ?? "" })
                .Select(g => g.Max(x => x.Id))
                .ToHashSet();
            // Draft_02: chỉ giữ lệnh vừa thuộc kỳ, VỪA là lệnh mới nhất của xe đó tại đại lý đó.
            var livePicked = pool.Where(r => maxRoIds.Contains(r.Id))
                .OrderBy(r => r.Id)
                .Select(r => new { rep = r, candidates = 1 })
                .ToList();
            // Số xe bị luật ngầm loại: có mặt trong kỳ nhưng đã có lệnh mới hơn ngoài kỳ.
            var droppedByNewerRoOutsidePeriod = pool.Count(r => !maxRoIds.Contains(r.Id));

            var picked = isLegacy ? legacyPicked : livePicked;

            // _Filter: MyIdxSeq trong [0 .. count-1] — start LUÔN bằng 0 nên không có trang 2.
            var totalBeforePaging = picked.Count;
            var legacyRowCount = legacyPicked.Count;   // #562 để đo chênh lệch hình dạng kết quả
            var page = picked.Take(take).ToList();

            var cusIds = page.Select(x => x.rep.CusID!).Distinct().ToList();
            var vins = page.Select(x => x.rep.Vin).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var cus = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId && cusIds.Contains(c.CusCode)).AsNoTracking().ToListAsync();
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId && vins.Contains(c.FrameNo)).AsNoTracking().ToListAsync();
            var modelCodes = cars.Select(c => c.ModelCode).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var models = await db.ServiceModels.Where(m => m.OrgId == t.OrgId && modelCodes.Contains(m.ModelCode)).AsNoTracking().ToListAsync();

            var items = page.Select(x =>
            {
                var r = x.rep;
                var c = cus.FirstOrDefault(z => z.CusCode == r.CusID);
                var car = r.Vin == null ? null : cars.FirstOrDefault(z => z.FrameNo == r.Vin);
                var mdl = car?.ModelCode == null ? null : models.FirstOrDefault(z => z.ModelCode == car.ModelCode);
                return new
                {
                    r.roid, r.RONo,
                    customerCode = r.CusID, customerName = c?.CusName,
                    customerMobile = c?.Mobile, customerIDCardNo = c?.IDCardNo,
                    r.CarID, plateNo = car?.PlateNo, vin = car?.FrameNo,
                    tradeMarkCode = car?.TradeMark,
                    modelCode = mdl?.ModelCode, modelName = mdl?.ModelName,
                    r.ReminderMaintanceDate, r.DealerCode,
                    // Có nhiều lệnh cùng mốc hẹn ⇒ bản hiển thị phụ thuộc LẦN SỬA CUỐI.
                    candidateCount = x.candidates,
                };
            }).ToList();

            return Results.Ok(new
            {
                date = day, count = items.Count, items,
                totalBeforePaging,
                // ===== #562 =====
                variant = isLegacy ? "legacy" : "live",
                liveBizIsDateSuffixed = "WSCarSvTab.asmx.cs goi HTCMobileTVO_GetServiceReminders_20210603; ban tran :426 chi con o file WS cu .20210412",
                liveBizLogsUnsuffixedName = "strFunctionName = HTCMobileTVO_GetServiceReminders => truy theo LOG se ket luan sai ban nao dang chay",
                resultShapeChangedBetweenVariants = "chet: mot KHACH mot dong (gom CusID); song: mot XE tai mot DAI LY mot dong (gom PlateNo+DealerCode)",
                legacyRowCount,
                liveRowCount = livePicked.Count,
                representativeAxis = isLegacy ? "LogLUDateTime desc (lan sua cuoi)" : "Max(ROID) — gia dinh ROID tang dan theo thoi gian",
                droppedByNewerRoOutsidePeriod,
                hiddenRuleOnlyRemindWhenLatestVisit = "#tblSer_RO_Max quet TOAN BO lich su (khong gioi han ky); dong gioi han bi comment: --and ro.ReminderMaintanceDate >= @strFromDate",
                truncated = totalBeforePaging > items.Count,
                pagingStartAlwaysZero = true,
                pagingNote = "Nguồn đóng cứng vị trí bắt đầu = 0 ⇒ chỉ lấy được `count` bản ghi ĐẦU; không có trang 2.",
                singleDayNotRange = true,
                dateNote = "Nguồn đặt from = to = cùng một ngày; tên biến From/To gây hiểu nhầm là khoảng.",
                legacyRepresentativeAxis = "LogLUDateTime (lần SỬA cuối) — trục của bản CHẾT :426",
                axisNote = "Lệnh cũ bị sửa vặt sẽ nhảy lên làm đại diện. Khác Tab.cs:8487 (#310) vốn chọn theo CreatedDate.",
                ambiguousCustomers = page.Count(x => x.candidates > 1),
                noDealerFilter = true,
                carJoinedByVin = true,
                carJoinNote = "Nguồn ghép xe theo CarID; MiniHTC ghép theo VIN vì ServiceCar không có cột CarID.",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #567 PHIẾU THU IN GIẤY (`SerPaymentPaperRpt`) — **NGÀY TRÊN PHIẾU LÀ NGÀY IN** =====
        // Nguồn: `BizCarSv.Debit.cs:3472`. Trả **hai bảng**: `Ser_Payment` (nội dung phiếu) và `Sys_User` (người ký).
        //
        // 🔴🔴 **`convert(varchar, GETDATE(), 103) AS PayDate`** — cột ngày của **chứng từ in ra** lấy từ
        //   **`GETDATE()`**, tức **ngày IN**, chứ không phải ngày thu tiền (`p1.PayDate` có sẵn trong bảng nhưng
        //   **không được chọn**). ⇒ In lại một phiếu thu của ba tháng trước thì tờ giấy ghi **ngày hôm nay**;
        //   hai lần in cùng một phiếu cho **hai chứng từ khác ngày**. Đây là **chứng từ kế toán**, không phải màn tra cứu.
        //   📌 Port trả **cả hai**: `payDate` (ngày thu thật) và `printedDate` (ngày in), kèm cờ `sourcePrintsTodayAsPayDate`.
        // 🔴 **BA BỘ LỌC DÙNG `BuildClause` KHÔNG TOÁN TỬ** (#410) — và đây là báo cáo **in giấy**:
        //     `BuildClause("and", "p.PaymentID", strPaymentIDConditionList, "@p", ref …)`
        //     `BuildClause("and", "u.DealerCode", strDealerCodeConditionList, "@p", ref …)`
        //     `BuildClause("and", "u.UserCode", strUserNameConditionList, "@p", ref …)`
        //   Client gửi giá trị **trần** (không mở đầu bằng `=` / `in` / `like`) ⇒ `BuildClause` **bỏ im lặng** ⇒
        //   câu còn `WHERE 1=1` ⇒ **in TOÀN BỘ phiếu thu của mọi đại lý** và **toàn bộ danh sách người dùng**.
        //   Với một biểu mẫu in ra giấy thì đó là **rò rỉ dữ liệu**, không chỉ là kết quả sai.
        // 🔴 **`#region // Check` HOÀN TOÀN RỖNG** — trích nguyên văn (luật #403): giữa `#region // Check` và
        //   `#endregion` **không có một dòng lệnh nào**. Không kiểm tham số rỗng, không kiểm quyền, không kiểm đại lý.
        //   Cộng với gạch đầu dòng trên: **một lời gọi thiếu toán tử là in sạch dữ liệu toàn hệ**.
        // 🔴 **HAI BẢNG TRẢ VỀ KHÔNG NỐI VỚI NHAU**: `Ser_Payment` và `Sys_User` là **hai câu `SELECT` độc lập**;
        //   phiếu thu **không** nối sang người dùng. Client tự ghép người ký theo mã — nghĩa là **thứ tự / bộ lọc
        //   của bảng thứ hai không liên quan gì đến phiếu đang in**, và nếu bộ lọc user chết thì client nhận cả bảng.
        // 🔴 **BA NGUỒN DỮ LIỆU TRONG MỘT CÂU** (giống #560): đọc bằng `_dbDealer`, nhưng `ser_payment` và `sys_user`
        //   lấy từ `[@strDBName_CommonCenter]` (**cross-DB**), còn `Ser_Customer` / `Ser_Insurance` /
        //   `Ser_Mst_Supplier` lấy **tại chỗ trên DB đại lý**. Phiếu ở trung tâm, tên khách ở đại lý.
        // ⚠️ Ba `LEFT JOIN` đều kèm `with(nolock)` ⇒ **đọc bẩn** khi dựng **chứng từ in**: tên/địa chỉ có thể là
        //   bản ghi **chưa commit** của giao dịch khác.
        // ⚪ Âm tính: ba `LEFT JOIN` song song (khách / bảo hiểm / nhà cung cấp) là **đúng thiết kế** — mỗi phiếu chỉ
        //   khớp một nhánh theo `PaymentType`; đây **không** phải join thừa.
        // 📌 MiniHTC tách ba bảng phiếu thu (`CusDebitPayments` / `InsDebitPayments` / `SupplierDebitPayments`, #558)
        //   nên đọc theo `paymentType`; nguồn dùng chung một bảng `Ser_Payment`.
        app.MapGet("/api/payments/paper-report", async (AppDbContext db, ITenantContext t,
            string? paymentType, string? paymentNo, string? dealerCode, string? userCode) =>
        {
            var pt = (paymentType ?? "1").Trim();
            if (pt is not ("1" or "2" or "3"))
                return Results.BadRequest(new { error = "paymentType chỉ nhận 1 (KH), 2 (BH), 3 (NCC)." });
            // Nguồn KHÔNG chặn tham số rỗng (#region Check rỗng) ⇒ in sạch. Port bắt buộc phải có số phiếu.
            if (string.IsNullOrWhiteSpace(paymentNo))
                return Results.BadRequest(new { error = "paymentNo bắt buộc — nguồn không chặn nên in toàn bộ phiếu thu." });
            var no = paymentNo!.Trim();

            object? row = null;
            if (pt == "1")
            {
                row = await db.CusDebitPayments.Where(x => x.OrgId == t.OrgId && x.PaymentNo == no)
                    .Select(x => new { x.Id, x.PaymentNo, x.PayPersonName, x.PaymentAmount, payDate = x.PayDate,
                        x.Note, x.DealerCode, partyKind = "customer" }).FirstOrDefaultAsync();
            }
            else if (pt == "2")
            {
                row = await db.InsDebitPayments.Where(x => x.OrgId == t.OrgId && x.PaymentNo == no)
                    .Select(x => new { x.Id, x.PaymentNo, payPersonName = (string?)null, x.PaymentAmount, payDate = x.PayDate,
                        x.Note, dealerCode = (string?)null, partyKind = "insurance" }).FirstOrDefaultAsync();
            }
            else
            {
                row = await db.SupplierDebitPayments.Where(x => x.OrgId == t.OrgId && x.PaymentNo == no)
                    .Select(x => new { x.Id, x.PaymentNo, payPersonName = (string?)null, x.PaymentAmount, payDate = x.PayDate,
                        x.Note, dealerCode = (string?)null, partyKind = "supplier" }).FirstOrDefaultAsync();
            }
            if (row is null) return Results.NotFound(new { error = "Không thấy phiếu thu." });

            // Bảng thứ hai của nguồn: danh sách người dùng, KHÔNG nối với phiếu.
            var uq = db.SysUsers.Where(u => u.OrgId == t.OrgId);
            var userFilterApplied = false;
            if (!string.IsNullOrWhiteSpace(dealerCode)) { uq = uq.Where(u => u.DealerCode == dealerCode!.Trim()); userFilterApplied = true; }
            if (!string.IsNullOrWhiteSpace(userCode)) { uq = uq.Where(u => u.UserCode == userCode!.Trim()); userFilterApplied = true; }
            var users = userFilterApplied
                ? await uq.OrderBy(u => u.UserCode).Select(u => new { u.UserCode, u.UserName }).ToListAsync()
                : new List<dynamic>().Select(x => new { UserCode = "", UserName = (string?)null }).ToList();

            return Results.Ok(new
            {
                payment = row, users, paymentType = pt,
                printedDate = DateTime.Now,
                sourcePrintsTodayAsPayDate = "convert(varchar, GETDATE(), 103) AS PayDate — chung tu in ra mang NGAY IN, khong phai ngay thu",
                payDateIsRealValueHere = "port tra payDate that + printedDate rieng",
                threeFiltersWithoutOperator = new[] { "p.PaymentID", "u.DealerCode", "u.UserCode" },
                emptyFilterWouldPrintEverything = "BuildClause bo im lang => WHERE 1=1 => in TOAN BO phieu thu moi dai ly va toan bo danh sach nguoi dung",
                checkRegionIsEmptyInSource = "#region // Check khong co mot dong lenh nao",
                userTableNotJoinedToPayment = "hai cau SELECT doc lap; client tu ghep nguoi ky",
                userListOmittedWhenNoFilter = !userFilterApplied,
                threeDataSourcesInOneQuery = "doc bang _dbDealer; ser_payment + sys_user lay tu CommonCenter; Ser_Customer/Ser_Insurance/Ser_Mst_Supplier lay tai cho",
                dirtyReadOnPrintedDocument = "ba LEFT JOIN deu with(nolock)",
                miniHtcUsesThreePaymentTables = "CusDebitPayments / InsDebitPayments / SupplierDebitPayments (#558); nguon dung chung Ser_Payment",
            });
        }).RequireAuthorization();


        // ===== 🔴 #566 DANH MỤC MẠNG LƯỚI (`CarService_GetNetworkID`) — LỌC SAI CỘT SO VỚI TÊN THAM SỐ =====
        // Nguồn: `BizCarSv.TVO.cs:2914`. **BA cửa WS cùng gọi một biz**, khác nhau ở cách xác thực:
        //   `WSCarSv.asmx.cs:36620` (`CarService_GetNetworkID`, xác thực FOS user/password),
        //   `WSCarSv.asmx.cs:36648` (`CarService_GetNetworkID_**ForDesk**`, xác thực **SessionId**),
        //   `WSCarSvTab.asmx.cs:5027`. Ngoài ra job `DMS40_ChotKPIServices.cs:33` gọi qua `_dbService`.
        //
        // 🔴 **THAM SỐ TÊN `strDealerCode` NHƯNG LỌC CỘT `t.NetworkID`**:
        //     `and (@strDealerCode = '' or t.**NetworkID** = @strDealerCode)`
        //   Bảng `CmCt_Mst_Network` **có cột riêng** cho mạng lưới; người gọi đọc tên tham số sẽ truyền **mã đại lý**,
        //   trong khi câu lệnh so với **mã mạng lưới**. Hai mã **thường trùng nhau** trong hệ này (một đại lý = một
        //   mạng lưới) nên **hiện chạy đúng** — nhưng đây đúng là mục *"LỌC SAI CỘT"* mà §12 không bắt được:
        //   ngày nào một đại lý có nhiều mạng lưới (hoặc ngược lại) là **sai câm**. Port đặt tên tham số `networkId`
        //   và giữ `dealerCode` làm bí danh, trả cờ `paramNamedDealerCodeButFiltersNetworkId`.
        // ⚪ **KIỂM TRA ÂM TÍNH — VÀ LÀ BẰNG CHỨNG TRỰC TIẾP CHO #565**: ở đây guard "rỗng thì bỏ lọc" viết
        //   `(@strDealerCode = '' or …)` — **đúng cách**. Cùng một file `TVO.cs`, `SoBaoHanhOnline_GetSerRoService`
        //   lại viết `(@strPlateNo **is null** or …)` ⇒ **chết**. Hai cách viết cạnh nhau, một đúng một sai:
        //   khẳng định #565 là **lỗi thật**, không phải quy ước của hệ.
        // 🔴 **KHÔNG LỌC `FlagActive`, KHÔNG LOẠI `HTC`** — trong khi mọi chỗ khác đọc cùng bảng đều lọc:
        //     `BizCarSv.AssignmentOfWork.cs:4553` ← `where t.FlagActive = '1' and t.NetworkID not in ('HTC')`
        //   ⇒ API này trả **cả mạng lưới đã ngưng hoạt động** và **cả bản ghi tổng 'HTC'**. Bên gọi phải tự lọc:
        //     job KPI (`DMS40_ChotKPIServices.cs:51`) quả thật có `if (Equals(strNetworkID, "HTC")) …` — **lọc ở
        //     phía client**, nghĩa là client nào quên thì **nhân đôi số liệu**. Port trả cả hai bộ + cờ.
        // ⚠️ `string strCount = "12346560000";` — biến **không dùng ở đâu cả** (hai dòng phân trang ngay dưới bị
        //   comment). Một hằng số vô nghĩa còn sót lại sau khi bỏ phân trang.
        // ⚠️ `StringUtils.Replace(@"…")` gọi với **đúng một tham số**, **không** có cặp thay thế nào ⇒ vô nghĩa,
        //   dấu vết cắt dán từ hàm có cờ `zzzz`. ⚠️ `select t.*` ⇒ hợp đồng API **không xác định**.
        // 📌 §12: MiniHTC chưa có bảng mạng lưới ⇒ thêm entity `NetworkMst` + `CREATE TABLE IF NOT EXISTS`,
        //   cột lấy theo script khởi tạo thật (`Refs/Migrate/…InitDB.VC079.Main.sql:226`).
        app.MapGet("/api/networkmsts", async (AppDbContext db, ITenantContext t,
            string? networkId, string? dealerCode, bool? activeOnly, bool? excludeHtc) =>
        {
            var key = (networkId ?? dealerCode ?? "").Trim();   // nguồn: một tham số, tên là DealerCode
            var q0 = db.NetworkMsts.Where(x => x.OrgId == t.OrgId);
            if (key.Length > 0) q0 = q0.Where(x => x.NetworkID == key);

            var all = await q0.OrderBy(x => x.NetworkID).AsNoTracking().ToListAsync();
            var inactive = all.Count(x => x.FlagActive != "1");
            var htcRows = all.Count(x => x.NetworkID == "HTC");
            var rows = all
                .Where(x => activeOnly != true || x.FlagActive == "1")
                .Where(x => excludeHtc != true || x.NetworkID != "HTC")
                .ToList();

            return Results.Ok(new
            {
                count = rows.Count, rows,
                paramNamedDealerCodeButFiltersNetworkId = "nguon: (@strDealerCode = rong or t.NetworkID = @strDealerCode)",
                emptyGuardWrittenCorrectlyHere = "= rong (dung) — khac SoBaoHanhOnline dung is-null (chet, xem #565)",
                sourceDoesNotFilterFlagActive = true,
                sourceDoesNotExcludeHtc = true,
                inactiveRowsIncludedBySource = inactive,
                htcRowsIncludedBySource = htcRows,
                otherReadersFilterBoth = "BizCarSv.AssignmentOfWork.cs:4553 — where t.FlagActive = 1 and t.NetworkID not in (HTC)",
                clientSideFilteringRequired = "job DMS40_ChotKPIServices tu bo qua HTC o phia client => client nao quen thi nhan doi so lieu",
                unusedConstantInSource = "string strCount = 12346560000 — khong dung o dau",
                pointlessStringReplace = "StringUtils.Replace(@sql) goi voi dung mot tham so, khong cap thay the nao",
                selectStarContract = "nguon select t.* — hop dong API khong xac dinh",
                threeWebMethodsOneBiz = new[] { "CarService_GetNetworkID (FOS)", "CarService_GetNetworkID_ForDesk (SessionId)", "WSCarSvTab" },
            });
        }).RequireAuthorization();


        // #Round161: 1:1 error codes & guards CmCt_Mst_Network (Error.CarSv.cs:198-236)
        app.MapGet("/api/networkmsts/{networkId}", async (string networkId, AppDbContext db, ITenantContext t) =>
        {
            var nid = (networkId ?? "").Trim();
            var row = await db.NetworkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.NetworkID == nid);
            if (row is null && long.TryParse(nid, out var idVal))
                row = await db.NetworkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == idVal);
            if (row is null)
                return Results.NotFound(new { error = "ErrCarSv.CmCt_Mst_Network_CheckDB_NetworkNotFound", networkId = nid });
            return Results.Ok(new
            {
                row.Id, row.NetworkID, row.NetworkName, row.GroupNetworkID, row.CoreAddr,
                row.PingAddr, row.XSysAddr, row.WSUrlAddr, row.DBUrlAddr, row.WAUrlAddr,
                row.FlagActive, row.LogLUDTimeUTC, row.LogLUBy, row.CreatedDate, row.CreatedBy,
                row.LogLUDateTime, row.CreatedAt, row.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapPost("/api/networkmsts", async (NetworkMstDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var nid = (dto.NetworkID ?? "").Trim();
            if (string.IsNullOrWhiteSpace(nid))
                return Results.BadRequest(new { error = "ErrCarSv.CmCt_Mst_Network_Create_InvalidNetworkID", message = "NetworkID bắt buộc." });
            var name = (dto.NetworkName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name))
                return Results.BadRequest(new { error = "ErrCarSv.CmCt_Mst_Network_Create_InvalidNetworkName", message = "NetworkName bắt buộc." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrCarSv.CmCt_Mst_Network_CheckDB_FlagActiveNotMatched", message = "FlagActive chỉ nhận 0/1." });

            var existing = await db.NetworkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.NetworkID == nid);
            if (existing is not null)
                return Results.Conflict(new { error = "ErrCarSv.CmCt_Mst_Network_CheckDB_NetworkExist", message = $"NetworkID {nid} đã tồn tại." });

            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = new NetworkMst
            {
                OrgId = t.OrgId,
                NetworkID = nid,
                NetworkName = name,
                GroupNetworkID = dto.GroupNetworkID,
                CoreAddr = dto.CoreAddr,
                PingAddr = dto.PingAddr,
                XSysAddr = dto.XSysAddr,
                WSUrlAddr = dto.WSUrlAddr,
                DBUrlAddr = dto.DBUrlAddr,
                WAUrlAddr = dto.WAUrlAddr,
                FlagActive = fa,
                CreatedDate = dto.CreatedDate ?? now,
                CreatedBy = dto.CreatedBy ?? actor,
                LogLUDateTime = dto.LogLUDateTime ?? now,
                LogLUBy = dto.LogLUBy ?? actor,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.NetworkMsts.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.NetworkID, row.NetworkName, row.GroupNetworkID, row.CoreAddr,
                row.PingAddr, row.XSysAddr, row.WSUrlAddr, row.DBUrlAddr, row.WAUrlAddr,
                row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy,
                row.CreatedAt, row.UpdatedAt, isNew = true
            });
        }).RequireAuthorization();


        app.MapPut("/api/networkmsts/{networkId}", async (string networkId, NetworkMstDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var nid = (networkId ?? "").Trim();
            var row = await db.NetworkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.NetworkID == nid);
            if (row is null && long.TryParse(nid, out var idVal))
                row = await db.NetworkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == idVal);
            if (row is null)
                return Results.NotFound(new { error = "ErrCarSv.CmCt_Mst_Network_CheckDB_NetworkNotFound", networkId = nid });

            var name = (dto.NetworkName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name))
                return Results.BadRequest(new { error = "ErrCarSv.CmCt_Mst_Network_Update_InvalidNetworkName", message = "NetworkName bắt buộc." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive.Trim() is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrCarSv.CmCt_Mst_Network_CheckDB_FlagActiveNotMatched", message = "FlagActive chỉ nhận 0/1." });

            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            row.NetworkName = name;
            if (dto.GroupNetworkID is not null) row.GroupNetworkID = dto.GroupNetworkID;
            if (dto.CoreAddr is not null) row.CoreAddr = dto.CoreAddr;
            if (dto.PingAddr is not null) row.PingAddr = dto.PingAddr;
            if (dto.XSysAddr is not null) row.XSysAddr = dto.XSysAddr;
            if (dto.WSUrlAddr is not null) row.WSUrlAddr = dto.WSUrlAddr;
            if (dto.DBUrlAddr is not null) row.DBUrlAddr = dto.DBUrlAddr;
            if (dto.WAUrlAddr is not null) row.WAUrlAddr = dto.WAUrlAddr;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive.Trim();
            row.LogLUDateTime = now;
            row.LogLUBy = actor;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.NetworkID, row.NetworkName, row.GroupNetworkID, row.CoreAddr,
                row.PingAddr, row.XSysAddr, row.WSUrlAddr, row.DBUrlAddr, row.WAUrlAddr,
                row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy,
                row.CreatedAt, row.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapPost("/api/networkmsts/{networkId}/toggle", async (string networkId, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var nid = (networkId ?? "").Trim();
            var row = await db.NetworkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.NetworkID == nid);
            if (row is null && long.TryParse(nid, out var idVal))
                row = await db.NetworkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == idVal);
            if (row is null)
                return Results.NotFound(new { error = "ErrCarSv.CmCt_Mst_Network_CheckDB_NetworkNotFound", networkId = nid });

            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = now;
            row.LogLUBy = actor;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.NetworkID, row.FlagActive,
                row.LogLUDateTime, row.LogLUBy, row.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapDelete("/api/networkmsts/{networkId}", async (string networkId, AppDbContext db, ITenantContext t) =>
        {
            var nid = (networkId ?? "").Trim();
            var row = await db.NetworkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.NetworkID == nid);
            if (row is null && long.TryParse(nid, out var idVal))
                row = await db.NetworkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == idVal);
            if (row is null)
                return Results.NotFound(new { error = "ErrCarSv.CmCt_Mst_Network_CheckDB_NetworkNotFound", networkId = nid });

            db.NetworkMsts.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = nid });
        }).RequireAuthorization();


        // ===== 🔴🔴 #565 SỔ BẢO HÀNH ONLINE (`SoBaoHanhOnline_GetSerRoService`) — SINH ĐÔI CỦA #564 =====
        // Nguồn: `BizCarSv.TVO.cs:3038`. **DIFF trước, đọc riêng sau** (luật #414) — và diff cho thấy hai hàm
        //   dùng **chung một khung**, khác nhau ở **tham số, danh sách trạng thái, và danh sách cột**.
        //
        // 🔴🔴 **HAI BỘ LỌC "TUỲ CHỌN" THỰC RA LÀ BẮT BUỘC — GUARD VIẾT `is null` CHO THAM SỐ CHUỖI**:
        //     `and (@strPlateNo **is null** or car.PlateNo = @strPlateNo)`
        //     `and (@strFrameNo **is null** or car.FrameNo = @strFrameNo)`
        //   Tầng WS/EzDAL truyền **chuỗi rỗng** khi client bỏ trống, **không** truyền NULL ⇒ `'' is null` là **false**
        //   ⇒ rơi xuống vế `car.PlateNo = ''` ⇒ **không xe nào khớp** ⇒ API trả **rỗng câm**, không lỗi.
        //   ⇒ Cùng họ với #407 (`isnull(x,…)` trên giá trị đã bị gán `''`): **guard chết vì sai kiểu rỗng**.
        //   📌 Port coi **rỗng = không lọc** (ý định rõ ràng của tác giả) và trả cờ `optionalFiltersAreEffectivelyRequired`.
        // 🔴 **DANH SÁCH TRẠNG THÁI KHÁC HẲN BẢN #564 — VÀ Ở ĐÂY `PAID` CÓ MẶT**:
        //     bản này: `and ro.Status in ('RPRD', 'PAID', 'FNS')` (đặt ngay ở `_Draft_01`)
        //     bản #564: `in ('CRE','PRT','HRO','INGA','RPRD','CEND','FNS')` — **thiếu `PAID`** (nhánh bị comment).
        //   ⇒ Cùng một hệ, cùng một tác giả: API sổ bảo hành **thấy** xe đã thanh toán, API trạng thái xe **không**.
        //     Chứng minh việc thiếu `PAID` ở #564 là **sót**, không phải quy ước chung.
        // 🔴 **BỎ HẲN ĐIỀU KIỆN LOẠI BÁO GIÁ PDI**: bản #564 có `isnull(ro.DlrPDIReqNo,'') = ''`, bản này **không**
        //   ⇒ sổ bảo hành online **có tính cả lệnh PDI**. Khác biệt nghiệp vụ thật, không phải sao chép lỗi.
        // ⚪ **Âm tính đáng ghi**: bản này **KHÔNG** có `left join TVO_Ser_RO_RollbackStatus tvo_ro` — tức **không**
        //   dính lỗi tích Đề-các của #561/#564. Cùng một khung, chỗ có chỗ không: lỗi kia là **chép tay**, không phải
        //   khuôn mẫu chung. Nhưng nhánh `union all` với bảng thu hồi **vẫn còn**, trong khi hai cột `DeletionTime` và
        //   `DeletionStatus` **đều bị comment** ⇒ 🔴 dòng "đã thu hồi" **lẫn vào như dòng thường**, client **không có
        //   cách nào phân biệt**. #564 thì loại chúng đi; bản này thì **trộn lẫn**. Hai cách hỏng, hai chiều ngược nhau.
        // 🔴 `Convert(nvarchar, md.DealerName, **50**) DealerName` — lại là bẫy **style ≠ độ dài** (#561): viết 50
        //   nhưng **vẫn cắt 30**. Tên đại lý dài hơn 30 ký tự bị cụt.
        // ⚠️ Câu cuối **bỏ** điều kiện trạng thái (đã lọc ở `_Draft_01`) — hợp lý; nhưng **không câu nào drop bảng tạm**
        //   (bản #564 có ba lệnh `drop table`). ⚠️ Hai câu `select` phụ (phụ tùng, dịch vụ) **thiếu dấu `;`** kết câu.
        // 📌 Kết quả gồm **BA bảng**: đầu xe/lệnh, rồi **phụ tùng theo ROID**, rồi **dịch vụ theo ROID** —
        //   cả hai đều `inner join` sang danh mục (`Ser_MST_Part`, `Ser_MST_Service`) ⇒ mã không có trong danh mục thì
        //   **dòng biến mất** (#410). Port đếm `droppedByCatalogJoin` cho từng nhóm.
        app.MapGet("/api/warranty-online/ro-service", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, int? count, string? plateNo, string? frameNo) =>
        {
            var f = (fromDate ?? DateTime.Today).Date;
            var toRaw = (toDate ?? DateTime.Today);
            var toEx = toRaw.Date == toRaw ? toRaw.AddDays(1) : toRaw;   // #415
            var take = count is > 0 ? count!.Value : 50;
            // #1215 SUA BUG THAT: cung ho #1213/#1214 — RepairOrder.Status luu chuoi tieng Anh, khong phai ma nguon tho.
            var STATUSES = new[] { "Repaired", "Paid", "Finished" };

            var q0 = db.RepairOrders.Where(r => r.OrgId == t.OrgId
                && STATUSES.Contains(r.Status)
                && r.LogLUDateTime != null && r.LogLUDateTime >= f && r.LogLUDateTime < toEx);
            // Rỗng = KHÔNG lọc (nguồn viết `is null` nên rỗng lại thành lọc bằng rỗng ⇒ trả rỗng câm).
            if (!string.IsNullOrWhiteSpace(plateNo)) q0 = q0.Where(x => x.LicensePlate == plateNo!.Trim());
            if (!string.IsNullOrWhiteSpace(frameNo)) q0 = q0.Where(x => x.Vin == frameNo!.Trim());

            var rows = await q0.OrderBy(x => x.LogLUDateTime).Take(take).AsNoTracking().ToListAsync();
            var roIds = rows.Select(r => r.Id).ToList();
            var vins = rows.Select(r => r.Vin).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var dealerCodes = rows.Select(r => r.DealerCode).Where(x => x != null).Select(x => x!).Distinct().ToList();

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId && vins.Contains(c.FrameNo)).AsNoTracking().ToListAsync();
            var modelCodes = cars.Select(c => c.ModelCode).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var models = await db.ServiceModels.Where(m => m.OrgId == t.OrgId && modelCodes.Contains(m.ModelCode)).AsNoTracking().ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && dealerCodes.Contains(d.DealerCode)).AsNoTracking().ToListAsync();

            var partRows = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && roIds.Contains(p.RoId)).AsNoTracking().ToListAsync();
            var serRows = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId)).AsNoTracking().ToListAsync();
            var serCodes = serRows.Select(x => x.SerCode).Distinct().ToList();
            var serMst = await db.ServiceItemMsts.Where(m => m.OrgId == t.OrgId && serCodes.Contains(m.SerCode)).AsNoTracking().ToListAsync();

            // inner join sang danh muc => ma la thi DONG BIEN MAT (#410). Danh muc PHU TUNG chua co bang
            //   rieng trong MiniHTC (khong bia): lay ten tu chinh dong RO va bao nợ qua co partCatalogNotModelled.
            var droppedServicesByCatalogJoin = serRows.Count(x => !serMst.Any(m => m.SerCode == x.SerCode));

            var items = rows.Select(r =>
            {
                var car = r.Vin == null ? null : cars.FirstOrDefault(c => c.FrameNo == r.Vin);
                var mdl = car?.ModelCode == null ? null : models.FirstOrDefault(m => m.ModelCode == car.ModelCode);
                var d = r.DealerCode == null ? null : dealers.FirstOrDefault(z => z.DealerCode == r.DealerCode);
                return new
                {
                    roId = r.Id, plateNo = r.LicensePlate, vin = r.Vin,
                    modelName = mdl?.ModelName,
                    checkInDateTime = r.CheckInDate, actualDeliveryDateTime = r.ActualDeliveryDate,
                    r.Km, dealerName = d?.DealerName,        // KHÔNG cắt 30 như nguồn
                    parts = partRows.Where(p => p.RoId == r.Id)
                        .Select(p => new { p.PartCode, vieName = p.PartName })
                        .ToList(),
                    services = serRows.Where(x => x.RoId == r.Id)
                        .Where(x => serMst.Any(m => m.SerCode == x.SerCode))
                        .Select(x => new { x.SerCode, serName = serMst.First(m => m.SerCode == x.SerCode).SerName })
                        .ToList(),
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                optionalFiltersAreEffectivelyRequired = "nguon: (@strPlateNo is null or ...) — WS truyen chuoi RONG chu khong NULL => rong se loc bang rong => tra RONG CAM",
                plateNoApplied = !string.IsNullOrWhiteSpace(plateNo),
                frameNoApplied = !string.IsNullOrWhiteSpace(frameNo),
                statusListDiffersFrom564 = "ban nay RPRD/PAID/FNS (CO PAID); #564 thieu PAID => viec thieu o #564 la SOT, khong phai quy uoc",
                pdiNotExcludedHere = "ban nay BO dieu kien isnull(ro.DlrPDIReqNo, rong)=rong => so bao hanh tinh ca lenh PDI",
                noCartesianJoinHere = "ban nay KHONG co left join tvo_ro => loi tich de-cac o #561/#564 la CHEP TAY",
                rollbackRowsIndistinguishable = "union all van con nhung hai cot DeletionTime/DeletionStatus deu bi comment => dong da thu hoi lan vao nhu dong thuong",
                dealerNameTruncated = "Convert(nvarchar, md.DealerName, 50) — 50 la STYLE, van cat 30",
                partCatalogNotModelled = "MiniHTC chua co bang danh muc phu tung => khong do duoc so dong nguon lam roi qua inner join Ser_MST_Part",
                droppedServicesByCatalogJoin,
                tempTablesNeverDropped = "ban nay khong co lenh drop table nao (ban #564 co ba)",
                dateUpperBoundFixed = "nguon <= @strToDate; port dung < ngay ke tiep",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #564 API TVO TRẠNG THÁI XE ĐANG SỬA (`HTCMobileTVO_GetSerRoService`) =====
        // Nguồn: `BizCarSv.TVO.cs:2650-2870`; WS LIVE `WSCarSvTab.asmx.cs:4963` gọi **bản trần** (không hậu tố).
        // Chú thích nguồn: *"trả về tất cả thông tin bao gồm trạng thái dịch vụ của các xe đang sửa chữa và lịch sử"*.
        // Cấu trúc **giống hệt** #561: `union all` lệnh trong kỳ với bảng `TVO_Ser_RO_RollbackStatus` (báo **xoá**
        //   cho mobile), rồi ba bảng tạm `_Draft_01` → `_Draft` → `_Filter`.
        //
        // 🔴🔴 **CƠ CHẾ BÁO XOÁ TỰ HUỶ**: nhánh `union all` thêm các lệnh **đã bị thu hồi trạng thái** vào kết quả
        //   (để mobile biết mà xoá khỏi máy — cột `DeletionStatus = '1'`). Nhưng câu trả về lại có:
        //     `left join Ser_RO ro on t.ROID = ro.ROID` … `where ro.Status in ('CRE','PRT','HRO','INGA','RPRD','CEND','FNS')`
        //   ⇒ Điều kiện `where` đặt trên **bảng LEFT** ⇒ **hoá INNER** (luật #414, câu hỏi thứ ba). Lệnh bị thu hồi
        //     mà trạng thái hiện tại **không nằm trong bảy mã đó** (hoặc bản ghi đã mất) thì **rơi sạch** —
        //     tức **đúng những dòng mà nhánh `union all` sinh ra để báo xoá lại bị loại**. Cả một cơ chế **tự vô hiệu**.
        //   📌 Port: lọc trạng thái **chỉ áp cho dòng thường**, dòng báo xoá **luôn giữ**, và đếm số dòng mà nguồn loại.
        // 🔴 **LẶP LẠI Y HỆT LỖI TÍCH ĐỀ-CÁC CỦA #561**: `left join TVO_Ser_RO_RollbackStatus tvo_ro **on t.ROID = ro.ROID**`
        //   — vế `on` **không nhắc `tvo_ro`**. Hai hàm khác nhau, **cùng một dòng sai**: chép qua chép lại.
        // 🔴 **HAI CỘT TRÙNG TÊN `RONo` TRONG CÙNG MỘT `SELECT`**:
        //     `Convert(nvarchar, ro.RONo, 30) **RONo**` … và … `Convert(nvarchar, 'BG-'+ro.RONo, 30) **RONo**`
        //   ⇒ ADO.NET tự đổi tên cột thứ hai thành `RONo1`. Client đọc `"RONo"` nhận **số trần**, còn bản có tiền tố
        //     `BG-` nằm ở cột **tên khác hẳn tài liệu**. Port trả **hai tên rõ ràng** (`roNo` và `roNoDisplay`).
        // 🔴 **TRẠNG THÁI `PAID` BIẾN MẤT**: nhánh `--when ro.Status in ('PAID') then N'Thanh toán xong'` bị comment,
        //   kèm chú thích *"Issue 981: thêm trạng thái thanh toán xong"* — và `where` cũng **không** liệt kê `PAID`.
        //   ⇒ Xe **đã thanh toán nhưng chưa giao** hoàn toàn **không xuất hiện** trên ứng dụng. Đây là **nợ chưa làm**
        //     ghi thẳng trong code, không phải lỗi gõ. Port giữ 1:1 + cờ `paidStatusMissingIssue981`.
        // 🔴 `Convert(nvarchar, …, 30)` khắp nơi ⇒ cắt 30 ký tự (bẫy **style ≠ độ dài**, #561). Riêng
        //   `Left(Convert(ngày,120),19)` đúng. `CusRequest` bị cắt 30 là mất nội dung yêu cầu của khách.
        // 🔴 `ro.LogLUDateTime <= @strToDate` mất trọn ngày cuối (#415) ⇒ port dùng `<` ngày kế tiếp.
        // ⚪ Âm tính: `isnull(ro.DlrPDIReqNo, '') = ''` loại báo giá PDI — **cố ý**, có chú thích *"Không lấy BG PDI"*.
        // ⚪ Âm tính: `left join Ser_MST_Model md` ở `_Draft_01` **không chọn cột nào, không điều kiện nào** — join
        //   thừa, nhưng `select distinct` chặn nở dòng nên **vô hại**; khác hẳn `tvo_ro` ở câu cuối (không distinct).
        app.MapGet("/api/tvo/ro-service-status", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, int? count) =>
        {
            var f = (fromDate ?? DateTime.Today).Date;
            var toRaw = (toDate ?? DateTime.Today);
            var toEx = toRaw.Date == toRaw ? toRaw.AddDays(1) : toRaw;   // #415
            var take = count is > 0 ? count!.Value : 50;

            // #1213 SUA BUG THAT: mang nay truoc day dung MA NGUON THO ("CRE"/"PRT"/.../"FNS") de loc truc tiep
            // RepairOrder.Status, nhung cot do luu CHUOI TIENG ANH ("HasRO"/"InGarage"/...— xem `_roFlow` va
            // `roStatusSourceCodes` khai o cum "Lenh sua chua RO" phia duoi file) => STATUSES.Contains(r.Status)
            // KHONG BAO GIO dung, moi RO deu bi loai (droppedByStatusFilter = tong so, rows luon RONG).
            var STATUSES = new[] { "Created", "PrintedQuote", "HasRO", "InGarage", "Repaired", "CheckEnd", "Finished" };

            // _Draft_01: lệnh sửa trong kỳ, BỎ báo giá PDI (đúng nguồn).
            var pool = await db.RepairOrders
                .Where(r => r.OrgId == t.OrgId
                            && (r.DlrPDIReqNo == null || r.DlrPDIReqNo == "")
                            && r.LogLUDateTime != null && r.LogLUDateTime >= f && r.LogLUDateTime < toEx)
                .OrderBy(r => r.LogLUDateTime)
                .AsNoTracking().ToListAsync();

            // Nguồn: where ro.Status in (...) tren bang LEFT => hoa INNER, an ca dong bao xoa.
            var droppedByStatusFilter = pool.Count(r => !STATUSES.Contains(r.Status));
            var rows = pool.Where(r => STATUSES.Contains(r.Status)).Take(take).ToList();

            var vins = rows.Select(r => r.Vin).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var cusIds = rows.Select(r => r.CusID).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId && vins.Contains(c.FrameNo)).AsNoTracking().ToListAsync();
            var cus = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId && cusIds.Contains(c.CusCode)).AsNoTracking().ToListAsync();
            var modelCodes = cars.Select(c => c.ModelCode).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var models = await db.ServiceModels.Where(m => m.OrgId == t.OrgId && modelCodes.Contains(m.ModelCode)).AsNoTracking().ToListAsync();

            // #1213: cung sua nhu STATUSES o tren — so theo chuoi Mini luu, khong phai ma nguon tho.
            string StatusName(string st) => st switch
            {
                "Created" or "PrintedQuote" or "HasRO" => "Chờ sửa",
                "InGarage" => "Đang sửa",
                "Repaired" => "Sửa xong",
                "CheckEnd" => "Kiểm tra cuối cùng",
                "Finished" => "Đã giao xe",
                _ => "Không xác định",     // Paid/Rejected/Wait4Part/HasPart/NotResponding — nhánh bị comment ở nguồn
            };

            var items = rows.Select(r =>
            {
                var car = r.Vin == null ? null : cars.FirstOrDefault(c => c.FrameNo == r.Vin);
                var c = r.CusID == null ? null : cus.FirstOrDefault(z => z.CusCode == r.CusID);
                var mdl = car?.ModelCode == null ? null : models.FirstOrDefault(m => m.ModelCode == car.ModelCode);
                return new
                {
                    cusId = r.CusID, roId = r.Id,
                    roNo = r.RONo,                    // nguồn: cột "RONo" số trần
                    roNoDisplay = "BG-" + r.RONo,     // nguồn: cột THỨ HAI cũng tên RONo => ADO.NET đổi thành RONo1
                    customerCode = c?.CusCode, customerName = c?.CusName,   // KHÔNG cắt 30
                    customerMobile = c?.Mobile, customerIDCardNo = c?.IDCardNo,
                    r.CarID, plateNo = r.LicensePlate, vin = r.Vin,
                    tradeMarkCode = car?.TradeMark, modelCode = car?.ModelCode, modelName = mdl?.ModelName,
                    checkInDateTime = r.CheckInDate, actualDeliveryDateTime = r.ActualDeliveryDate,
                    planedDeliveryDateTime = r.PlanedDeliveryDate,
                    statusCode = r.Status, statusName = StatusName(r.Status),
                    r.CusRequest,                     // KHÔNG cắt 30 — nguồn cắt mất nội dung yêu cầu
                    r.DealerCode, r.Km, creatorCode = r.Creator,
                    deletionTime = (DateTime?)null, deletionStatus = "0",
                    createDateTime = r.CreatedAt, r.LogLUDateTime, r.FlagPause,
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                deletionMechanismSelfDefeating = "union all them dong bao xoa, roi where ro.Status in (...) tren bang LEFT hoa INNER => chinh nhung dong do bi loai",
                droppedByStatusFilter,
                statusWhitelist = STATUSES,
                paidStatusMissingIssue981 = "nhanh case PAID bi comment VA where cung khong liet ke PAID => xe da thanh toan chua giao bien mat",
                duplicateColumnNameRONo = "hai cot cung ten RONo trong mot SELECT (so tran va 'BG-'+RONo) => ADO.NET doi ten cot thu hai thanh RONo1",
                cartesianJoinRepeatedFrom561 = "left join TVO_Ser_RO_RollbackStatus tvo_ro ON t.ROID = ro.ROID — ve on khong nhac tvo_ro (giong het #561)",
                sourceTruncatesStringsAt30 = "Convert(nvarchar, x, 30) — ke ca CusRequest",
                dateUpperBoundFixed = "nguon <= @strToDate; port dung < ngay ke tiep",
                pdiExcludedOnPurpose = "isnull(ro.DlrPDIReqNo, rong) = rong — co chu thich Khong lay BG PDI",
                rollbackRowsNotModelled = "TVO_Ser_RO_RollbackStatus chua co trong MiniHTC => deletionStatus=0",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #563 API TVO LẤY LỊCH HẸN (`HTCMobileTVO_GetSer_App`) — **SÁU BỘ LỌC BỊ COMMENT SẠCH** =====
        // Nguồn: `BizCarSv.TVO.cs:888-1080`. WS LIVE: `WSCarSvTab.asmx.cs:4812` gọi **bản trần** (không hậu tố)
        //   — ngược với #562, nên **phải trace từng hàm**, không suy từ hàm hàng xóm.
        //
        // 🔴🔴 **TOÀN BỘ SÁU BỘ LỌC ĐỀU CHẾT** — không chỉ cờ `zzzz` trong SQL trơ lại thành chú thích, mà **cả
        //   phần khai báo lẫn lời gọi `StringUtils.Replace` cũng bị comment**:
        //     `//string zzzzClauseWhere_strDealerCodeList = BuildClauseConditionList("and", "ro.DealerCode", …);`
        //     `//string zzzzClauseWhere_strStatusList …` · `//… strPlateNoParttern …` · `//… CusName …`
        //     `//… AppDateTime …` · `//… Creator …` · và cả khối `//strSqlGetData = StringUtils.Replace(…)`.
        //   ⇒ API **không lọc đại lý, không lọc trạng thái, không lọc biển số, không lọc tên khách, không lọc
        //     ngày hẹn, không lọc người tạo**. Ứng dụng mobile gửi tham số lên thì bị **bỏ hết**, và dữ liệu trả về
        //     là của **toàn hệ thống** chứ không riêng đại lý gọi. Đây là mức nặng nhất của họ lỗi "cờ search DEAD":
        //     ở #410 tham số chết vì **thiếu toán tử**; ở đây chết vì **cả hàng lệnh bị comment**.
        //   📌 Port **áp thật** các bộ lọc đó (client đã gửi lên thì phải có tác dụng) và trả cờ nói rõ nguồn không áp.
        // 🔴 Điều kiện **duy nhất còn sống** về trạng thái là hằng cứng `and ro.AppStatus in ('2')` ⇒ chỉ lịch
        //   **Xác nhận**. Bộ lọc trạng thái do người dùng chọn (`strStatusList`) nằm trong nhóm bị comment ⇒ dù
        //   mobile xin trạng thái khác cũng **không bao giờ nhận được**.
        // ⚪ Kiểm tra âm tính: `case ro.AppStatus when '2' then N'Xác nhận' end` có ba nhánh khác bị comment ⇒
        //   `StatusName` sẽ **NULL** với mọi mã khác. Vì đã lọc cứng `in ('2')` nên **hiện không lộ** — nhưng nếu
        //   ai đó bỏ dòng lọc cứng để "mở rộng trạng thái" thì cột tên trạng thái **trắng câm**. Ghi lại làm mìn.
        // 🔴 **HAI `left join` VÀO CÙNG MỘT BẢNG `sys_user`, NỐI KHÁC SỐ CỘT**:
        //     `left join sys_user u on ro.creator = u.Usercode **and ro.dealercode = u.dealercode**`
        //     `left join Sys_User suser on ro.CVDVCode = suser.UserCode`   ← **thiếu vế đại lý**
        //   ⇒ Mã người dùng trùng nhau giữa hai đại lý là `suser` **nở dòng**: một lịch hẹn ra nhiều dòng.
        //   Cùng một bảng, cùng một câu, một chỗ nhớ nối đại lý, một chỗ quên — dấu hiệu chép tay.
        // 🔴 `inner join ser_mst_TradeMark tm on car.TradeMarkCode = tm.TradeMarkCode **and ro.DealerCode = tm.DealerCode**`
        //   — nối **INNER** sang **danh mục hãng xe** kèm ràng buộc đại lý ⇒ đại lý nào chưa khai hãng đó thì
        //   **mọi lịch hẹn của xe hãng đó biến mất** (#410: mất dữ liệu lúc ĐỌC). Port đếm `droppedByTradeMarkJoin`.
        // 🔴 `Convert(nvarchar, cus.CusName, 30)` … — lại là bẫy **style ≠ độ dài** (#561): tên khách, tên CVDV
        //   **bị cắt còn 30 ký tự**. Port trả **nguyên văn**.
        // 🔴 `ro.LogLUDateTime <= @strToDate` mất trọn ngày cuối (#415) ⇒ port dùng **< ngày kế tiếp**.
        // ⚠️ `identity(bigint,0,1)` trên `select … into` **không có `order by`** ⇒ số thứ tự (và do đó **trang**)
        //   không ổn định (#415). ⚠️ `nFilterRecordStart` đóng cứng **0** ⇒ **không có trang 2**.
        // ⚠️ `drop table #tmpro` nhưng **không drop** `#tbl_Ser_App_Filter` — sót dọn dẹp trong chính câu SQL.
        // ⚠️ `left join Ser_Engineer se on tpro.CVDVCode = se.EngineerNo` — so **mã cố vấn dịch vụ** với **mã kỹ
        //   thuật viên**: hai vai khác nhau, chỉ khớp khi hệ dùng chung một dải mã. Giữ 1:1 + cờ.
        // 📌 MiniHTC: cột trạng thái là `ServiceAppointment.Status` (chính là `AppStatus` chữ số, xem #319);
        //   mốc thời gian dùng `CreatedAt` vì entity chưa có `LogLUDateTime` — ghi rõ, không lặng lẽ đổi trục.
        app.MapGet("/api/tvo/appointments/confirmed", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, int? count,
            string? dealerCode, string? statusList, string? plateNo, string? cusName, string? creator) =>
        {
            var f = (fromDate ?? DateTime.Today).Date;
            var toRaw = (toDate ?? DateTime.Today);
            var toEx = toRaw.Date == toRaw ? toRaw.AddDays(1) : toRaw;   // #415
            var take = count is > 0 ? count!.Value : 50;

            var q0 = db.ServiceAppointments.Where(x => x.OrgId == t.OrgId
                && x.CreatedAt >= f && x.CreatedAt < toEx);

            // Trạng thái: nguồn CỨNG in ('2'); bộ lọc do người dùng chọn đã bị comment.
            // #1221: '2' la ma nguon tho cua "Confirmed" (xem appointmentStatusSourceCodes) - Mini luu ten trang thai.
            var statuses = (statusList ?? "").Split((char)124, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            if (statuses.Count > 0) q0 = q0.Where(x => statuses.Contains(x.AppStatus));
            else q0 = q0.Where(x => x.AppStatus == "Confirmed");

            // Năm bộ lọc còn lại — nguồn KHÔNG áp (bị comment); port áp thật.
            var revived = new List<string>();
            if (!string.IsNullOrWhiteSpace(dealerCode)) { q0 = q0.Where(x => x.DealerCode == dealerCode!.Trim()); revived.Add("dealerCode"); }
            if (!string.IsNullOrWhiteSpace(plateNo)) { var p = plateNo!.Trim().ToLower(); q0 = q0.Where(x => x.PlateNo != null && x.PlateNo.ToLower().Contains(p)); revived.Add("plateNo"); }
            if (!string.IsNullOrWhiteSpace(cusName)) { var c = cusName!.Trim().ToLower(); q0 = q0.Where(x => x.CusName != null && x.CusName.ToLower().Contains(c)); revived.Add("cusName"); }
            if (!string.IsNullOrWhiteSpace(creator)) { q0 = q0.Where(x => x.Creator == creator!.Trim()); revived.Add("creator"); }
            if (statuses.Count > 0) revived.Add("statusList");

            var myCount = await q0.CountAsync();
            var rows = await q0.OrderBy(x => x.AppFrom).ThenBy(x => x.Id).Take(take).AsNoTracking().ToListAsync();

            // inner join danh mục hãng xe KÈM ràng buộc đại lý — đếm số lịch nguồn sẽ làm rơi.
            var models = await db.ServiceModels.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var tradeMarks = cars.Where(c => c.TradeMark != null).Select(c => c.TradeMark!).Distinct().ToHashSet();
            var droppedByTradeMarkJoin = rows.Count(r =>
                r.Vin != null && cars.Any(c => c.FrameNo == r.Vin && (c.TradeMark == null || !tradeMarks.Contains(c.TradeMark))));

            var items = rows.Select(r =>
            {
                var car = r.Vin == null ? null : cars.FirstOrDefault(c => c.FrameNo == r.Vin);
                var mdl = car?.ModelCode == null ? null : models.FirstOrDefault(m => m.ModelCode == car.ModelCode);
                return new
                {
                    r.Id, r.AppNo, appAppNo = "AP-" + r.AppNo,
                    customerCode = r.CusID, customerName = r.CusName,   // KHÔNG cắt 30 ký tự
                    customerMobile = r.Mobile, customerTel = r.CusTel,
                    r.PlateNo, vin = r.Vin, tradeMarkCode = car?.TradeMark,
                    modelCode = car?.ModelCode, modelName = mdl?.ModelName ?? r.ModelName,
                    r.DealerCode, r.CVDVCode,  r.Creator,
                    appStatus = r.AppStatus,
                    statusName = r.AppStatus == "2" ? "Xác nhận" : null,   // đúng nguồn: nhánh khác bị comment
                    appFrom = r.AppFrom.ToString("yyyy-MM-dd HH:mm"),
                    appTo = r.AppTo.ToString("yyyy-MM-dd HH:mm"),
                    r.CusRequest, r.Note, r.QuoteNo, createDateTime = r.CreatedAt,
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, myCount, items,
                allSixFiltersCommentedOutInSource = new[] { "strDealerCodeList", "strStatusList", "strPlateNoParttern", "CusName", "AppDateTime", "Creator" },
                commentedAtDeclarationAndReplaceToo = "ca dong khai bao lan khoi StringUtils.Replace deu bi comment => tham so mobile gui len bi bo het, du lieu tra ve la TOAN HE",
                filtersRevivedByPort = revived,
                hardCodedStatusInSource = "and ro.AppStatus in ('2') — chi lich Xac nhan",
                statusNameOtherBranchesCommented = "case chi con nhanh '2'; bo dong loc cung thi StatusName trang cam",
                sysUserJoinedTwiceWithDifferentKeys = "u: Usercode+dealercode; suser: chi UserCode => trung ma giua hai dai ly se NO DONG",
                droppedByTradeMarkJoin,
                tradeMarkJoinIsInnerWithDealer = "inner join ser_mst_TradeMark on TradeMarkCode and ro.DealerCode = tm.DealerCode",
                sourceTruncatesStringsAt30 = "Convert(nvarchar, x, 30): 30 la STYLE, nvarchar mac dinh 30 ky tu",
                dateUpperBoundFixed = "nguon <= @strToDate; port dung < ngay ke tiep",
                pagingStartAlwaysZero = true,
                identityWithoutOrderBy = "identity() tren select into khong order by => so thu tu/trang khong on dinh",
                tempTableNotDropped = "#tbl_Ser_App_Filter khong duoc drop",
                engineerJoinedByCvdvCode = "left join Ser_Engineer on CVDVCode = EngineerNo — hai vai khac nhau",
                dateAxisSubstituted = "MiniHTC dung CreatedAt vi entity chua co LogLUDateTime",
            });
        }).RequireAuthorization();


        app.MapPost("/api/tvo/appointments", async (TvoAppCreateDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // Thứ tự và tập trường bắt buộc lấy đúng theo nguồn. ModelCode và CVDVCode **không** bắt buộc
            //   (hai guard đó bị comment trong nguồn) ⇒ không tự thêm.
            var req = new (string k, string? v)[]
            {
                ("CustomerName", dto.CustomerName), ("CustomerMobile", dto.CustomerMobile),
                ("CustomerAddress", dto.CustomerAddress), ("PlateNo", dto.PlateNo),
                ("TradeMarkCode", dto.TradeMarkCode), ("AppDateTime", dto.AppDateTime),
                ("AppTime", dto.AppTime), ("CusRequest", dto.CusRequest), ("DealerCode", dto.DealerCode),
            };
            foreach (var (k, v) in req)
                if (string.IsNullOrWhiteSpace(v)) return Results.BadRequest(new { error = "Thiếu tham số bắt buộc: " + k,
                    // mã lỗi nguồn dạng `HTCMobileTVO_Ser_App_Create_Check_Invalid<Trường>`
                    code = "HTCMobileTVO_Ser_App_Create_Check_Invalid" + k });

            var dealer = dto.DealerCode!.Trim().ToUpperInvariant();
            var plate = dto.PlateNo!.Trim().ToUpperInvariant();

            // Nguồn gọi CheckExistDealerCode / CheckExistTradeMarkCode / CheckExistEngineerCode(nếu có CVDV).
            // `HTCMobileTVO_Ser_App_Create_New20210423` (BizCarSv.TVO.cs:2018): CheckExistDealerCode(Flag.Active) → CheckExistTradeMarkCode(TradeMarkCode,
            // DealerCode, Active) → CheckExistEngineerCode(CVDV, DealerCode, Active) nếu có CVDV. Trước đây chỉ kiểm đại lý TỒN TẠI (không kiểm đang hoạt động),
            // bỏ hẳn hai kiểm tra còn lại.
            if (!await db.Dealers.AnyAsync(d => d.OrgId == t.OrgId && d.DealerCode == dealer && d.FlagActive == "1"))
                return Results.BadRequest(new { error = "Đại lý không tồn tại hoặc đã ngừng hoạt động: " + dealer, code = "HTCMobileTVO_Ser_App_DealerCodeNotFound" });
            var tmCode = dto.TradeMarkCode!.Trim();
            if (!await db.ServiceTradeMarks.AnyAsync(m => m.OrgId == t.OrgId && m.TradeMarkCode == tmCode && m.DealerCode == dealer && m.FlagActive == "1"))
                return Results.BadRequest(new { error = "Thương hiệu xe không tồn tại: " + tmCode, code = "HTCMobileTVO_Ser_App_Create_Check_TradeMarkCode_NotFound" });

            var cvdv = (dto.CVDVCode ?? "").Trim();
            if (cvdv.Length > 0 && !await db.ServiceEngineers.AnyAsync(e => e.OrgId == t.OrgId && e.EngineerNo == cvdv && e.DealerCode == dealer && e.IsActive == "1"))
                return Results.BadRequest(new { error = "Cố vấn dịch vụ không tồn tại: " + cvdv, code = "HTCMobileTVO_Ser_App_CVDVNotFound" });

            // ---- (1) tra khách + xe THEO BIỂN SỐ (xe còn hiệu lực) ----
            var car = await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId
                && c.PlateNo == plate && c.DealerCode == dealer && c.FlagActive == "1");
            var matchedByPlate = car is not null;

            var now = DateTime.Now;
            string? cusId = car?.CusID;
            string? carId = car?.CarID;
            string? cusCreated = null, carCreated = null;

            if (!matchedByPlate)
            {
                // Nguồn tạo khách với **hầu hết cột = DBNull** — chỉ giữ tên / di động / địa chỉ.
                //   `IsContact = true` và `IsActive = true` là hai giá trị đóng cứng.
                cusId = "TVO" + now.ToString("yyMMddHHmmssfff");
                db.ServiceCustomers.Add(new ServiceCustomer
                {
                    // MiniHTC định danh khách dịch vụ bằng `CusCode` (không có cột `CusID` như nguồn);
                    //   `ServiceCar.CusID` trỏ về đúng giá trị này nên quan hệ hai bảng giữ nguyên.
                    OrgId = t.OrgId, CusCode = cusId, DealerCode = dealer,
                    CusName = dto.CustomerName!.Trim(), Mobile = dto.CustomerMobile!.Trim(),
                    Address = dto.CustomerAddress!.Trim(),
                    // 🔴 LỆCH CÓ CHỦ ĐÍCH: nguồn **nhận** `strCustomerIDCardNo`, đưa vào mảng ghi log, rồi
                    //   **KHÔNG GHI VÀO ĐÂU CẢ** — số CMND/CCCD khách nhập trên app **rơi mất im lặng**.
                    //   Không có chú thích nào giải thích ⇒ là sót, không phải luật (lệ #272/#275).
                    //   MiniHTC đã sẵn cột `IDCardNo` ⇒ **ghi lại**, và trả cờ `idCardNoStoredWebOnly`.
                    IDCardNo = string.IsNullOrWhiteSpace(dto.CustomerIDCardNo) ? null : dto.CustomerIDCardNo!.Trim(),
                    // Nguồn ghi `true` (cột bit); MiniHTC dùng từ vựng cờ "1"/"0" ⇒ "1".
                    IsContact = "1", FlagActive = "1",
                    // #1167 SỬA BUG THẬT: nguồn HTCMobileTVO_Ser_App_Create_New20210423 (BizCarSv.TVO.cs:2334-2337)
                    // ghi CreatedDate/CreatedBy/LogLUDateTime/LogLUBy = strTDate/strPartnerUserCode trên dt_Ser_Car —
                    // port cũ bỏ sót cả 4 cột trên ServiceCustomer lẫn ServiceCar.
                    CreatedDate = now, CreatedBy = (partnerUserCode ?? "system").Trim(),
                    LogLUDateTime = now, LogLUBy = (partnerUserCode ?? "system").Trim(),
                });
                cusCreated = cusId;

                carId = "TVOC" + now.ToString("yyMMddHHmmssfff");
                db.ServiceCars.Add(new ServiceCar
                {
                    OrgId = t.OrgId, CarID = carId, CusID = cusId, DealerCode = dealer, PlateNo = plate,
                    TradeMark = dto.TradeMarkCode!.Trim(), ModelCode = string.IsNullOrWhiteSpace(dto.ModelCode) ? null : dto.ModelCode!.Trim(),
                    CusName = dto.CustomerName!.Trim(), CusMobile = dto.CustomerMobile!.Trim(),
                    FlagActive = "1",
                    CreatedDate = now, CreatedBy = (partnerUserCode ?? "system").Trim(),
                    LogLUDateTime = now, LogLUBy = (partnerUserCode ?? "system").Trim(),
                });
                carCreated = carId;
            }
            else
            {
                // ---- (2) hậu kiểm của nguồn: xe này có đang thuộc về khách KHÁC không ----
                //   `where t.CarID = @strCarID and f.CusID <> @strCusID` ⇒ ném lỗi `…_ReCheck_InvalidCusID`.
                //   ⚠️ Nguồn chạy hậu kiểm **SAU KHI đã ghi** lịch hẹn vào cả ba CSDL; an toàn chỉ nhờ giao dịch
                //     bọc ngoài rollback. Port kiểm **TRƯỚC KHI ghi** — cùng kết quả, không dựa vào rollback.
                if (!string.IsNullOrWhiteSpace(carId) && !string.IsNullOrWhiteSpace(cusId)
                    && await db.ServiceCars.AnyAsync(c => c.OrgId == t.OrgId && c.CarID == carId && c.CusID != cusId))
                    return Results.BadRequest(new { error = "Xe đang thuộc về khách hàng khác — không tạo được lịch hẹn.", carId });
            }

            // ---- (3) tạo lịch hẹn ----
            var appNo = "APP" + now.ToString("yyMMddHHmmss");
            // AppFrom/AppTo là cột bắt buộc của MiniHTC; nguồn không có cặp này (chỉ ngày + giờ THÔ)
            //   ⇒ dựng lại từ AppDateTime + AppTime để hai bên không rời nhau, giống cách #323 làm ngược lại.
            var appFrom = DateTime.TryParse((dto.AppDateTime + " " + dto.AppTime).Trim(), out var pf) ? pf
                : DateTime.TryParse(dto.AppDateTime, out var pd) ? pd : now;
            var a = new ServiceAppointment
            {
                OrgId = t.OrgId, AppNo = appNo, DealerCode = dealer, PlateNo = plate,
                CusID = cusId, CarID = carId,
                CusName = dto.CustomerName!.Trim(), Mobile = dto.CustomerMobile!.Trim(),
                CusAddress = dto.CustomerAddress!.Trim(),
                CusRequest = dto.CusRequest!.Trim(),
                Creator = dto.PartnerUserCode,
                // #1221 SUA BUG THAT: nguon ghi AppStatus THO ("1"), nhung ServiceAppointment.Status cua Mini
                // luu TEN TRANG THAI TIENG ANH ("Booked" v.v — quyet dinh CO CHU Y cua #285: "giu ten trang thai
                // noi bo cua port", xem appointmentStatusSourceCodes/appointmentTransitions cung file) - ghi "1"
                // khien lich hen nay VO HINH voi POST /api/appointments/{id}/status (tra ve loi vi "1" khong nam
                // trong appointmentTransitions) va voi moi bo dem/filter khac dung ten trang thai.
                AppStatus = "1",
                Source = "HYUNDAIME",               // ĐÓNG CỨNG trong nguồn — client không đặt được
                // ⚠️ THÔ, **không** cắt ngày — khác kênh nội bộ (#323). Xem chú thích (3) ở đầu khối.
                AppDateTime = dto.AppDateTime!.Trim(), AppDateTimeFrom = dto.AppDateTime!.Trim(),
                AppTime = dto.AppTime!.Trim(), AppTimeFrom = dto.AppTime!.Trim(),
                CVDVCode = cvdv == "" ? null : cvdv,
                AppFrom = appFrom, AppTo = appFrom,
                // Nguồn: `CreatedDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm")` ⇒ CẮT GIÂY.
                CreatedAt = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0),
            };
            db.ServiceAppointments.Add(a);
            await db.SaveChangesAsync();

            // Nguồn đếm số lịch `AppStatus = '1'` của đại lý rồi gửi sang HCC (`itemcount`).
            // #1221: so voi "Booked" (ten trang thai Mini luu), khong phai ma nguon tho "1".
            var pendingAppCount = await db.ServiceAppointments.CountAsync(x => x.OrgId == t.OrgId
                && x.DealerCode == dealer && x.AppStatus == "Booked");

            return Results.Ok(new
            {
                a.Id, appNo, dealerCode = dealer, plateNo = plate, cusId, carId,
                appStatus = "1", source = "HYUNDAIME",
                // Danh tính tra theo BIỂN SỐ: true = dùng lại hồ sơ cũ, tên/di động/địa chỉ gửi lên bị bỏ qua.
                customerMatchedByPlate = matchedByPlate,
                customerCreated = cusCreated, carCreated = carCreated,
                pendingAppCount,
                overlapNotChecked = true,
                overlapNote = "Kênh di động KHÔNG kiểm chồng giờ (kênh nội bộ #325 có kiểm) — đúng nguồn.",
                appDateTimeRawNote = "AppDateTime lưu THÔ theo chuỗi client gửi; kênh nội bộ cắt còn \"yyyy-MM-dd\".",
                idCardNoStoredWebOnly = !string.IsNullOrWhiteSpace(dto.CustomerIDCardNo),
                idCardNoNote = string.IsNullOrWhiteSpace(dto.CustomerIDCardNo) ? null
                    : "Nguồn NHẬN CustomerIDCardNo rồi bỏ rơi (không ghi vào đâu); web có ghi ⇒ dữ liệu web ĐẦY HƠN.",
            });
        }).RequireAuthorization();


        app.MapPost("/api/appointments", async (AppointmentDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.AppTo <= dto.AppFrom) return Results.BadRequest(new { error = "Giờ kết thúc phải sau giờ bắt đầu." });
            // #399 Ser_App.CavityID = mã khoang (Cavity.CavityNo). Client cũ gửi CavityName ⇒ quy về mã theo danh mục.
            var cavity = (dto.CavityID ?? "").Trim().ToUpperInvariant();
            if (cavity == "" && !string.IsNullOrWhiteSpace(dto.CavityName))
                cavity = await db.Cavities.Where(c => c.OrgId == t.OrgId && c.CavityName == dto.CavityName.Trim()).Select(c => c.CavityNo).FirstOrDefaultAsync() ?? dto.CavityName.Trim();
            if (cavity != "")
            {
                // Kiểm tra khoang có tồn tại trong danh mục Cavity (nếu đã khai báo).
                var hasCavityMaster = await db.Cavities.AnyAsync(c => c.OrgId == t.OrgId);
                if (hasCavityMaster && !await db.Cavities.AnyAsync(c => c.OrgId == t.OrgId && c.CavityNo == cavity))
                    return Results.BadRequest(new { error = "Khoang/bay không có trong danh mục: " + cavity });
                // ===== 🔴 #325 CHỐNG CHỒNG GIỜ CÙNG KHOANG — đối chiếu `MyCheck_DateTime_Cavity` (`ZTemp.cs:23125`) =====
                // TRACE TWIN: bản `…_Cavityxxx` (`:23078`) CHẾT; bản LIVE nhận thêm tham số `dbAction`.
                //
                // 🔴 SỬA 1 — KHOÁ SAI CỘT: nguồn lọc `t.CavityID = @strCavityID` (**khoá**), port cũ lọc theo
                //   `CavityName` (**tên hiển thị**) ⇒ hai lịch hẹn cùng khoang nhưng ghi tên khác chính tả
                //   (“Bay 1” vs “BAY 1”) **KHÔNG bị coi là trùng** ⇒ đặt chồng lọt lưới.
                //   Nay khoá theo `CavityID`; chỉ khi thiếu `CavityID` mới lùi về tên (dữ liệu cũ), và ghi rõ.
                //
                // ⚠️ SO SÁNH HAI GUARD CHỒNG GIỜ TRONG CÙNG HỆ — mức đầy đủ KHÁC NHAU:
                //   • **Lịch hẹn** (đây): nguồn có **BA** nhánh — hai nhánh mốc + nhánh
                //     `(cũ.From >= mới.From AND cũ.To <= mới.To)` ⇒ bắt được cả ca **khoảng mới BAO TRÙM khoảng cũ**
                //     ⇒ **ĐẦY ĐỦ**.
                //   • **Phân công công việc** (#309): chỉ **HAI** nhánh mốc ⇒ **BỎ SÓT** ca bao trùm.
                //   ⇒ Cùng khái niệm "khoang bận", một chỗ đã vá, một chỗ chưa. Xác nhận lỗ hổng ghi ở #309 là
                //     **bất nhất có thật của nguồn**, không phải thiết kế chung.
                //   Vị từ của MiniHTC (`x.AppFrom < dto.AppTo && dto.AppFrom < x.AppTo`) **tương đương** ba nhánh
                //   của nguồn ⇒ giữ nguyên, đúng bản LIVE.
                //
                // ⚠️ Nguồn loại `AppStatus != '4'` (Hủy) — **blacklist đúng MỘT mã**, mã lạ/NULL **vẫn tính là bận**.
                var cavityId = (dto.CavityID ?? "").Trim();
                var overlap = cavityId.Length > 0
                    ? await db.ServiceAppointments.AnyAsync(x => x.OrgId == t.OrgId && x.CavityID == cavityId
                          && x.AppStatus != "Cancelled" && x.AppFrom < dto.AppTo && dto.AppFrom < x.AppTo)
                    // lùi về TÊN chỉ khi chưa có CavityID (dữ liệu cũ) — kém chính xác, đã khai báo.
                    : await db.ServiceAppointments.AnyAsync(x => x.OrgId == t.OrgId && x.CavityID == cavity
                          && x.AppStatus != "4" && x.AppFrom < dto.AppTo && dto.AppFrom < x.AppTo);
                if (overlap) return Results.BadRequest(new
                {
                    error = "Khoang " + (cavityId.Length > 0 ? cavityId : cavity) + " đã có lịch trùng khung giờ.",
                    matchedBy = cavityId.Length > 0 ? "CavityID (đúng nguồn)" : "CavityName (dữ liệu cũ, kém chính xác)",
                });
            }
            var engineerNo = (dto.CVDVCode ?? dto.EngineerNo ?? "").Trim().ToUpperInvariant();   // #399 CVDVCode (EngineerNo cũ vẫn nhận)
            if (engineerNo != "" && !await db.ServiceEngineers.AnyAsync(e => e.OrgId == t.OrgId && e.EngineerNo == engineerNo))
                return Results.BadRequest(new { error = "CVDV không tồn tại: " + engineerNo });
            // TWIN đã trace: WS gọi `Ser_App_Create_New20201230` (BizCarSv.ZTemp.cs) — KHÔNG phải `Ser_App_Create` trần.
            // Bản LIVE NÉM LỖI khi dòng dịch vụ/phụ tùng thiếu mã (bản cũ chỉ ghi DBNull) ⇒ port theo bản LIVE.
            var serviceItems = dto.ServiceItems ?? new();
            foreach (var line in serviceItems)
                if (string.IsNullOrWhiteSpace(line.SerCode))
                    return Results.BadRequest(new { error = "Dịch vụ không có trong danh mục!" });
            var partItems = dto.PartItems ?? new();
            foreach (var line in partItems)
                if (string.IsNullOrWhiteSpace(line.PartCode))
                    return Results.BadRequest(new { error = "Phụ tùng không có trong kho!" });

            // #336 Số lịch hẹn port 1:1 `myUtil_GetCmSeqCode` (BizCarSv.Common.cs:814, gọi ở Appointment.cs:251 với
            //   Prefix = "", bảng Ser_App, cột AppNo): định dạng **DealerCode-yyMMdd-NNN**, reset MỖI NGÀY, PHẠM VI theo
            //   đại lý; NNN = 3 ký tự cuối của Max(AppNo) khớp mẫu + 1. Rồi `CheckExistAppNo` (đã tồn tại ⇒ lỗi).
            //   Bản cũ "APP"+yyMMddHHmmss ⇒ 2 lịch tạo cùng giây TRÙNG số (đã gặp khi verify #335).
            //   Nguồn lấy DealerCode từ phiên người dùng; MiniHTC chưa có đại lý-theo-phiên ⇒ nhận qua DTO, BẮT BUỘC.
            var dealerApp = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (dealerApp == "") return Results.BadRequest(new { error = "Chưa chọn đại lý (xưởng) của lịch hẹn." });
            var seqPrefix = CmSeq.Pattern("", dealerApp);
            var no = CmSeq.Next(await db.ServiceAppointments.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealerApp && x.AppNo.StartsWith(seqPrefix))
                .Select(x => x.AppNo).ToListAsync(), seqPrefix);
            if (await db.ServiceAppointments.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealerApp && x.AppNo == no))
                return Results.BadRequest(new { error = $"Số lịch hẹn {no} đã tồn tại.", code = "Ser_App_CheckExistAppNo" });
            // 🔴 #270 KÊNH TẠO quyết định có đẩy HCC hay không: nguồn chỉ gắn `HCC_Appointment_AddOSX` vào
            //   `Ser_App_Create_ForTab` (kênh máy tính bảng), KHÔNG gắn vào nhánh tạo thường.
            //   ⇒ `Channel == "TAB"` mới đặt cờ chờ đẩy; mặc định để `null` = không thuộc diện đẩy.
            var isTab = string.Equals((dto.Channel ?? "").Trim(), "TAB", StringComparison.OrdinalIgnoreCase);
                // ===== 🔴 #319 SO HAI MÁY: bản 150 của `Ser_App_Create_ForTab` ghi **5 cột** mà bản laptop KHÔNG =====
            var a = new ServiceAppointment { OrgId = t.OrgId, AppNo = no, DealerCode = dealerApp, CavityID = cavity == "" ? null : cavity, PlateNo = dto.PlateNo,
                CusName = dto.CusName, Mobile = dto.Mobile, ModelName = dto.ModelName, AppTypeCode = dto.AppTypeCode ?? dto.AppType, AppFrom = dto.AppFrom, AppTo = dto.AppTo, Note = dto.Note, AppStatus = "1",
                CVDVCode = engineerNo == "" ? null : engineerNo, QuoteNo = dto.QuoteNo, CusRequest = dto.CusRequest, FirstContactDateTime = dto.FirstContactDateTime,
                // merge session-a #270/#282/#319/#323/#1046
                CusID = dto.CusID, Vin = dto.Vin?.Trim().ToUpperInvariant(),
                // #282 §12: 8 cột thật của `TblSerAppRO`. `Source` là cột NGUỒN; `Channel` (#270, port tự đặt)
                //   được ghi vào chính cột đó khi client không gửi `Source` riêng.
                Creator = dto.Creator, CusAddress = dto.CusAddress, CusTel = dto.CusTel, InsNo = dto.InsNo,
                // ===== 🔴 #319 SO HAI MÁY: bản 150 của `Ser_App_Create_ForTab` ghi **5 cột** mà bản laptop KHÔNG =====
                //   `AppStatus` · `AppDateTime` · `CarID` · `InsNo` · `Note` (file `BizCarSv.Tab.cs` lệch **+18 dòng**;
                //   khoanh được đúng chỗ chèn bằng **độ dịch dòng từng hàm** — quy trình 3 tầng của #318).
                //   MiniHTC đã có 4/5 (`AppFrom`≈AppDateTime · `Status` · `InsNo` · `Note`); **thiếu `CarID`** ⇒ bổ sung.
                CarID = dto.CarID,
                // ===== 🔴 #323 bốn cột NGÀY/GIỜ THÔ + hai mã của nguồn =====
                // Nguồn ghi mỗi cột dưới một guard RIÊNG ⇒ cho phép có ngày mà không giờ (và ngược lại).
                //   Rỗng thì **KHÔNG ghi** (giữ nguyên) — khác nhóm "rỗng = xoá" ở #321, phải đọc từng hàm.
                // Không có giá trị truyền lên ⇒ dựng lại từ `AppFrom`/`AppTo` để dữ liệu hai bên không rời nhau.
                AppDateTime = string.IsNullOrWhiteSpace(dto.AppDateTime) ? dto.AppTo.ToString("yyyy-MM-dd") : dto.AppDateTime!.Trim(),
                AppTime = string.IsNullOrWhiteSpace(dto.AppTime) ? dto.AppTo.ToString("HH:mm") : dto.AppTime!.Trim(),
                AppDateTimeFrom = string.IsNullOrWhiteSpace(dto.AppDateTimeFrom) ? dto.AppFrom.ToString("yyyy-MM-dd") : dto.AppDateTimeFrom!.Trim(),
                AppTimeFrom = string.IsNullOrWhiteSpace(dto.AppTimeFrom) ? dto.AppFrom.ToString("HH:mm") : dto.AppTimeFrom!.Trim(),
                // nguồn .Trim(),
                Source = string.IsNullOrWhiteSpace(dto.Source) ? (string.IsNullOrWhiteSpace(dto.Channel) ? null : dto.Channel!.Trim().ToUpperInvariant()) : dto.Source!.Trim().ToUpperInvariant(),
                // #1046: nguồn CHỈ ghi khi client truyền khác rỗng — không tự lấy DateTime.Now (đó là CreatedAt).
                CreatedDate = dto.CreatedDate,
                HCCPushStatus = isTab ? "P" : null };
            db.ServiceAppointments.Add(a);

            foreach (var line in serviceItems)
                db.AppointmentServiceItems.Add(new AppointmentServiceItem
                {
                    OrgId = t.OrgId, AppNo = no,
                    SerCode = line.SerCode!.Trim().ToUpperInvariant(), SerName = line.SerName,
                    StdManHour = line.StdManHour, Note = line.Note
                });
            foreach (var line in partItems)
                db.AppointmentPartItems.Add(new AppointmentPartItem
                {
                    OrgId = t.OrgId, AppNo = no,
                    PartCode = line.PartCode!.Trim().ToUpperInvariant(), PartName = line.PartName, EngName = line.EngName,
                    Unit = line.Unit, Quantity = line.Quantity, Note = line.Note
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { a.Id, a.AppNo, a.AppStatus, a.HCCPushStatus, serviceItems = serviceItems.Count, partItems = partItems.Count });
        }).RequireAuthorization();


        // Nội dung đặt trước của lịch hẹn: danh sách dịch vụ + phụ tùng khách yêu cầu.
        // 🔴 #270 PAYLOAD ĐẨY LỊCH HẸN SANG HCC — dựng đúng 24 trường của nguồn
        //   (`HCCIntergration/BizCarSv.HCC.cs:71-107`, câu `----- HCC_Appointment:`).
        // ⚠️ `AppointmentSourceCode` là **hằng chuỗi `'DMS'`** ngay trong câu SQL, không phải cột nào cả.
        // ⚠️ `AppointmentDTimeUTC` = `CONCAT(sa.AppDateTimeFrom, ' ', sa.AppTimeFrom)` — nguồn tách NGÀY và GIỜ
        //   thành hai cột rồi mới ghép; MiniHTC lưu một `DateTime` nên định dạng lại cho khớp.
        // ⚠️ Nguồn chặn trước: `AppId` rỗng ⇒ ném `HCC_Appointment_AddOSX_InvalidAppId`.
        // 📌 NỢ: lời gọi HTTP thật (`HCCService.Login` → đẩy `RQ_HCC_Appointment`) chưa port; endpoint này dựng
        //   payload + trục trạng thái, phần còn lại là tầng vận chuyển.
        // 🔴 #282 GHI MỐC LIÊN HỆ KHÁCH của lịch hẹn (`FirstContactDateTime` / `LastContactDateTime`).
        // Nguồn giữ **HAI** mốc chứ không phải một: lần liên hệ ĐẦU TIÊN không bao giờ bị ghi đè, lần GẦN NHẤT
        //   cập nhật mỗi lần gọi ⇒ đo được "bao lâu mới liên hệ được khách lần đầu" và "liên hệ gần nhất khi nào".
        //   Gộp một cột là mất hẳn chỉ tiêu thứ nhất.
        // ===== 🔴🔴 #954 `Ser_App_Delete` (LIVE, `BizCarSv.Appointment.cs:1022`) — XOÁ LỊCH HẸN, CHƯA CÓ =====
        // Guard `CheckStatusAppForDelete`: chỉ xoá được khi `AppStatus` là "1" (MỚI TẠO) hoặc "4" (HUỶ) — bảng mã
        // đúng nguồn (`Rpt_Ser_App_GroupByDateAndStatusForTab`, #698): 1=MOITAO, 2=XACNHAN, 3=TIEPNHAN, 4=HUY.
        // MiniHTC dùng nhãn chuỗi (`Booked`/`Cancelled`…) — chấp nhận CẢ HAI dạng (số thô lẫn nhãn) vì #319 đã ghi
        // dữ liệu cũ có thể còn ở dạng số thô. Xoá cascade đúng thứ tự nguồn: `AppServiceItems`/`AppPartItems`
        // (`Ser_App_DeleteForCheckDeleteItems`) rồi mới xoá `Ser_App`.
        app.MapDelete("/api/appointments/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var a = await db.ServiceAppointments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppNo == no);
            if (a is null) return Results.NotFound(new { no });
            var deletable = new[] { "1", "4", "Booked", "Cancelled" };
            if (!deletable.Contains(a.AppStatus))
                return Results.BadRequest(new { error = "Ser_App_Not_Delete", status = a.AppStatus, deletable });
            var svcItems = await db.AppointmentServiceItems.Where(x => x.OrgId == t.OrgId && x.AppNo == no).ToListAsync();
            db.AppointmentServiceItems.RemoveRange(svcItems);
            var partItems = await db.AppointmentPartItems.Where(x => x.OrgId == t.OrgId && x.AppNo == no).ToListAsync();
            db.AppointmentPartItems.RemoveRange(partItems);
            db.ServiceAppointments.Remove(a);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no });
        }).RequireAuthorization();


        app.MapPost("/api/appointments/{no}/contact", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var a = await db.ServiceAppointments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppNo == no.Trim());
            if (a is null) return Results.NotFound(new { no });
            var now = DateTime.Now;
            var isFirst = a.FirstContactDateTime is null;
            if (isFirst) a.FirstContactDateTime = now;   // chỉ ghi MỘT lần, không đè
            a.LastContactDateTime = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { a.AppNo, firstContact = a.FirstContactDateTime, lastContact = a.LastContactDateTime, isFirstContact = isFirst });
        }).RequireAuthorization();


        app.MapGet("/api/appointments/{no}/hcc-payload", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            if (no == "") return Results.BadRequest(new { error = "Thiếu số lịch hẹn." });
            var a = await db.ServiceAppointments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppNo == no);
            if (a is null) return Results.NotFound(new { no });

            var d = a.DealerCode == null ? null : await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == a.DealerCode);
            var cus = a.CusID == null ? null : await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusCode == a.CusID);
            var car = a.Vin == null ? null : await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.FrameNo == a.Vin);

            return Results.Ok(new
            {
                OrgID = d?.OrgHCCID, NetworkID = d?.NetworkHCCID, DealerCode = a.DealerCode,
                AppointmentCode = a.AppNo, AppointmentType = a.AppTypeCode,
                AppointmentDTimeUTC = a.AppFrom.ToString("yyyy-MM-dd HH:mm:ss"),
                UserCodeOwner = a.CVDVCode,
                AppointmentSourceCode = "DMS",
                CustomerCode = cus?.CusCode ?? a.CusID, CustomerName = cus?.CusName ?? a.CusName,
                CustomerPhone = cus?.Mobile ?? a.Mobile, CustomerEmail = cus?.Email, CustomerAddress = cus?.Address,
                ProvinceCode = cus?.ProvinceCode, DistrictCode = cus?.DistrictCode,
                ContactName = cus?.ContName, ContactPhone = cus?.ContMobile,
                ContactEmail = cus?.ContEmail, ContactAddress = cus?.ContAddress,
                // 🔴 #317 SỬA: nguồn lấy CẢ HAI **TỪ XE**, KHÔNG có dự phòng sang lịch hẹn:
                //   `car.PlateNo PlateNo` · `car.FrameNo VIN` (LEFT JOIN ⇒ xe không tra được thì để **NULL**).
                //   Port cũ thêm `?? a.PlateNo` và dùng thẳng `a.Vin` ⇒ **tự nghĩ ra dự phòng** (lớp lỗi
                //   `C0-quingentesimusquartusdecimus`). Nếu biển số trên lịch hẹn khác hồ sơ xe, HCC nhận số
                //   KHÁC với thứ nguồn gửi — mà không có gì báo.
                PlateNo = car?.PlateNo, TradeMarkCode = car?.TradeMark,
                // `smm.ModelCode` — nguồn join `Ser_MST_Model` qua `car.ModelID`; MiniHTC lưu sẵn mã model trên xe.
                ModelCode = car?.ModelCode, VIN = car?.FrameNo,
                AppointmentRequest = a.CusRequest,
                // Giữ giá trị của lịch hẹn ở trường RIÊNG để đối chiếu, KHÔNG trộn vào payload.
                plateNoOnAppointment = a.PlateNo, vinOnAppointment = a.Vin,
                carResolved = car is not null,
                pushStatus = a.HCCPushStatus,
            });
        }).RequireAuthorization();


        // ===== 🔴 #351 GHI KẾT QUẢ ĐẨY **LỆNH ĐÓNG** LỊCH HẸN SANG HCC =====
        // Cụm `HCC*` trên lịch hẹn là **cơ chế của riêng MiniHTC** (nguồn không có cột nào tên `HCC…` trên
        //   `Ser_App` — nguồn gọi thẳng web service). Vì tầng HTTP HCC vẫn là nợ, MiniHTC mô hình hoá bằng
        //   một HÀNG ĐỢI hai vế: **MỞ** khi tạo lịch (#270) và **ĐÓNG** khi xe tới tiếp nhận (#271).
        // 🔴 Vế MỞ có đủ bộ ba `HCCPushStatus` / `HCCPushDateTime` / `HCCPushNote` và endpoint ghi kết quả;
        //   vế ĐÓNG mới chỉ đặt `HCCFinishStatus = "P"` lúc tiếp nhận rồi **bỏ lửng** — không có đường ghi
        //   kết quả, `HCCFinishDateTime` nằm chết ⇒ **không biết lệnh đóng đã đẩy được hay chưa**.
        //   Đây là cụm bị port dở, cùng mô-típ #348 (cụm phiên bản hợp đồng).
        app.MapPost("/api/appointments/{no}/hccfinish", async (string no, AppointmentHccPushDto dto, AppDbContext db, ITenantContext t) =>
        {
            var a = await db.ServiceAppointments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppNo == no.Trim());
            if (a is null) return Results.NotFound(new { no });
            var to = (dto.ToStatus ?? "").Trim().ToUpperInvariant();
            if (to != "A" && to != "R") return Results.BadRequest(new { error = "ToStatus chỉ nhận A (thành công) hoặc R (lỗi)." });
            // Chỉ lịch hẹn ĐÃ được tiếp nhận mới có lệnh đóng để đẩy (nơi đặt "P").
            if (a.HCCFinishStatus is null)
                return Results.BadRequest(new { error = "Lịch hẹn chưa tiếp nhận nên không có lệnh đóng để đẩy HCC." });
            a.HCCFinishStatus = to; a.HCCFinishDateTime = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { a.AppNo, a.HCCFinishStatus, a.HCCFinishDateTime });
        }).RequireAuthorization();


        // #270 Ghi kết quả đẩy HCC (bộ đẩy gọi lại) — cùng lệ với `/api/warrantyclaims/{id}/hmcsync`.
        app.MapPost("/api/appointments/{no}/hccpush", async (string no, AppointmentHccPushDto dto, AppDbContext db, ITenantContext t) =>
        {
            var a = await db.ServiceAppointments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppNo == no.Trim());
            if (a is null) return Results.NotFound(new { no });
            var to = (dto.ToStatus ?? "").Trim().ToUpperInvariant();
            if (to != "A" && to != "R") return Results.BadRequest(new { error = "ToStatus chỉ nhận A (thành công) hoặc R (lỗi)." });
            if (a.HCCPushStatus is null) return Results.BadRequest(new { error = "Lịch hẹn này không thuộc diện đẩy HCC (chỉ kênh TAB)." });
            a.HCCPushStatus = to; a.HCCPushDateTime = DateTime.Now; a.HCCPushNote = dto.Note;
            await db.SaveChangesAsync();
            return Results.Ok(new { a.AppNo, a.HCCPushStatus, a.HCCPushDateTime });
        }).RequireAuthorization();


        // ===== 🔴 #544 VÁ HAI BẢNG CON CỦA LỊCH HẸN THEO `Ser_App_GetX_New20220926` =====
        // Nguồn: hai macro `zzB_Select_Ser_AppServiceItems_zzE` / `zzB_Select_Ser_AppPartItems_zzE`
        //   (`BizCarSv.Tab.cs:4114` trong thân `Ser_App_GetX_New20220926`, xem #542).
        //
        // 🔴 **THIẾU HẲN `InventoryQuantity` — CỘT QUYẾT ĐỊNH CỦA MÀN HẸN**:
        //     `(isnull(sb.TotalInStock, 0) + isnull(sb.TotalInShipment, 0)) InventoryQuantity`
        //     `left join vwSer_inv_stockbalancebypart sb on rp.partid = sb.partid`
        //   ⇒ Người nhận hẹn nhìn ngay được **phụ tùng có sẵn hay không** trước khi hứa ngày trả xe.
        //   Bản port cũ **không trả gì** ⇒ mất hẳn cơ sở quyết định. Nay bù, dùng đúng **công thức của màn hẹn**
        //   (tồn + hàng đang về), **không** dùng công thức của màn đặt hàng (chỉ tồn) — hai công thức là **chủ đích**
        //   khác nhau, đã phân tích ở `/api/serviceparts/{code}/inventory`.
        //   ⚠️ MiniHTC **chưa mô hình hoá "hàng đang về"** (nợ #423) ⇒ trả `inShipment = null` + cờ, **không bịa 0**.
        // 🔴 **TÊN/ĐVT LẤY TỪ DANH MỤC, KHÔNG PHẢI TỪ DÒNG**: nguồn `left join Ser_Mst_Part mp on mp.PartID = rp.PartID`
        //   rồi lấy `mp.PartCode · mp.EngName · mp.VieName · mp.Unit`; dòng chi tiết chỉ giữ `Quantity`/`Note`.
        //   MiniHTC lưu **bản chụp** tên/ĐVT trên dòng ⇒ **hình dạng khác**: nếu danh mục đổi tên, nguồn hiện tên MỚI
        //   còn MiniHTC giữ tên CŨ. Trả **cả hai** (tên trên dòng + tên tra danh mục) + cờ `nameFromMasterInSource`.
        //   ⚪ LEFT ở đây **còn sống** (không điều kiện WHERE nào trên `mp`/`sb`) ⇒ phụ tùng đã xoá khỏi danh mục
        //     vẫn ra dòng, chỉ trống tên — kiểm tra âm tính.
        // ⚠️ `rp.Quantity` được trả **HAI LẦN**: `Quantity` và alias `Need` — hai cột **trùng giá trị**
        //   (họ `Qty`/`QtyRO` ở #507). Giữ cả hai để khớp hình dạng.
        // ⚠️ Dịch vụ: `left join Ser_Mst_Service ms on ms.SerID = rs.SerID` ⇒ `SerCode/SerName/StdManHour` **từ danh mục**,
        //   còn `rs.Note` và `rs.ItemID` từ dòng. ⚠️ Hai bảng con dùng `inner join` vào bảng chi tiết nên lịch hẹn
        //   **không có hạng mục** đơn giản là **không có dòng nào** ở bảng đó (không phải lỗi).
        app.MapGet("/api/appointments/{no}/items", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var a = await db.ServiceAppointments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppNo == no);
            if (a is null) return Results.NotFound(new { no });

            var svcRows = await db.AppointmentServiceItems.Where(x => x.OrgId == t.OrgId && x.AppNo == no).AsNoTracking().ToListAsync();
            var svcCodes = svcRows.Select(x => x.SerCode).Where(x => x != null).Select(x => x!).ToList();
            var svcMaster = await db.ServiceItemMsts.Where(m => m.OrgId == t.OrgId && svcCodes.Contains(m.SerCode))
                .Select(m => new { m.SerCode, m.SerName, m.StdManHour }).ToListAsync();
            var services = svcRows.Select(x =>
            {
                var m = svcMaster.FirstOrDefault(v => v.SerCode == x.SerCode);
                return new
                {
                    x.Id, x.SerCode,
                    x.SerName,                                   // bản chụp trên dòng
                    serNameFromMaster = m?.SerName,              // nguồn lấy cột này
                    x.StdManHour,
                    stdManHourFromMaster = m?.StdManHour,
                    x.Note,
                    // #1501 §12 — cột nguồn `Ser_AppServiceItems` nay đã mô hình hoá + echo.
                    x.ItemID, x.SerID, x.LogLUDateTime, x.LogLUBy,
                };
            }).ToList();

            var partRows = await db.AppointmentPartItems.Where(x => x.OrgId == t.OrgId && x.AppNo == no).AsNoTracking().ToListAsync();
            var partCodes = partRows.Select(x => x.PartCode).Where(x => x != null).Select(x => x!).ToList();
            var partMaster = await db.ServiceParts.Where(m => m.OrgId == t.OrgId && partCodes.Contains(m.PartCode))
                .Select(m => new { m.PartCode, m.PartName, m.Unit }).ToListAsync();
            // Công thức của MÀN HẸN: tồn + hàng đang về. "Hàng đang về" chưa có nguồn đúng (#423) ⇒ null.
            var stock = await db.PartStocks.Where(s => s.OrgId == t.OrgId && partCodes.Contains(s.PartCode))
                .GroupBy(s => s.PartCode).Select(g => new { PartCode = g.Key, OnHand = g.Sum(x => x.OnHand) })
                .ToListAsync();

            var parts = partRows.Select(x =>
            {
                var m = partMaster.FirstOrDefault(v => v.PartCode == x.PartCode);
                var st = stock.FirstOrDefault(v => v.PartCode == x.PartCode);
                return new
                {
                    x.Id, x.PartCode,
                    x.PartName, x.EngName, x.Unit,               // bản chụp trên dòng
                    partNameFromMaster = m?.PartName,            // nguồn lấy cột này (mp.VieName)
                    unitFromMaster = m?.Unit,
                    x.Quantity,
                    Need = x.Quantity,                           // alias TRÙNG giá trị, đúng nguồn
                    x.Note,
                    inStock = st?.OnHand ?? 0m,
                    inShipment = (decimal?)null,                 // #423: chưa có nguồn đúng, KHÔNG bịa 0
                    InventoryQuantity = (decimal?)null,          // = inStock + inShipment ⇒ chưa tính được
                    // #1501 §12 — cột nguồn `Ser_AppPartItems` nay đã mô hình hoá + echo.
                    x.ItemID, x.PartID, x.LogLUDateTime, x.LogLUBy,
                };
            }).ToList();

            return Results.Ok(new
            {
                a.AppNo, a.PlateNo, a.CusName, a.CusRequest, a.AppFrom, a.AppTo, a.AppStatus,
                services, parts,
                // Tổng giờ công định mức — cơ sở ước tính thời gian giữ khoang cho lịch hẹn.
                totalStdManHour = services.Sum(s => s.StdManHour ?? 0),
                inventoryFormulaOfThisScreen = "isnull(TotalInStock,0) + isnull(TotalInShipment,0)",
                inShipmentNotModelled = "#423 — chua co nguon dung, tra null thay vi 0",
                nameFromMasterInSource = "mp.VieName / mp.Unit / ms.SerName — MiniHTC luu ban chup tren dong",
                quantityReturnedTwiceInSource = "Quantity va alias Need",
                masterJoinsAreLeftAndAlive = true,
            });
        }).RequireAuthorization();


        app.MapGet("/api/appointments/statuses", () => Results.Ok(new
        {
            statuses = appointmentStatusSourceCodes.Select(kv => new
            {
                appStatus = kv.Key, name = kv.Value,
                // #285 (session-a) nhãn hiển thị nguyên văn nguồn · #289 giá trị gửi Hyundai Me (NULL = không đẩy).
                displayName = appointmentStatusDisplayNames.TryGetValue(kv.Key, out var dn) ? dn : null,
                hyundaiMe = appointmentStatusHyundaiMe.TryGetValue(kv.Key, out var hm) ? hm : null,
            }),
            // #289: bảng nhãn THEO MÀN (applist = 4 mã · applist01 = 5 mã, thêm "Đã liên hệ & Chưa xác nhận").
            byScreen = appointmentStatusDisplayNamesByScreen.Select(s => new
            {
                screen = s.Key, names = s.Value.Select(kv => new { code = kv.Key, name = kv.Value }),
            }),
            transitions = appointmentTransitions.Select(kv => new { from = kv.Key, to = kv.Value }),
            statusFiveWritableNote = "#444: mã '5' (Đã liên hệ & Chưa xác nhận) KHÔNG chỉ là nhãn — "
                + "FrmQuotationApp.btnDaLHChuaXN_Click gọi Ser_AppUpdateStatus(appId, \"5\") ⇒ ghi thẳng vào CSDL. "
                + "Bộ máy trạng thái của bản port cũ dừng ở 1..4 nên KHÔNG có đường nào đặt được trạng thái này.",
            // ===== ✅ #445 QUÉT TRỌN BIZ (áp luật #441) — đếm được mức độ của lỗi, không còn ước lượng =====
            // Duyệt **mọi** khối `case ro.AppStatus` / `case tpro.AppStatus` trong `TERP.BizCarSv`, bỏ dòng comment,
            // rồi kiểm 10 dòng kế xem có `when '5'` không:
            //     **19 khối ACTIVE · chỉ 6 khối có mã '5' · 13 khối THIẾU** (thêm 2 khối đã bị comment).
            //   Danh sách thiếu: `Appointment.cs` 1497/1527/1692/1726 (**cả bốn** — chính là màn danh sách lịch hẹn)
            //   · `PushToHyundaiMe.cs:315` · `TVO.cs` 959/1029 · `WH.cs` 3228/3262 · `ZTemp.cs` 26125/26159/26553/26587.
            // ⇒ Trạng thái `5` **ghi được** từ nút trên màn báo giá lịch hẹn, nhưng **13/19 đường hiển thị không**
            //   **dịch nổi nó** — và vì các `CASE` đó **không có `ELSE`**, kết quả là **ô trạng thái TRỐNG**,
            //   không phải chữ "Không xác định". Người dùng thấy một dòng lịch hẹn **không có trạng thái**.
            // 📌 Chỉ 6/19 khối biết mã `5` ⇒ đây không phải "một màn quên", mà là **tính năng thêm sau mà chỉ
            //   vá vào vài chỗ hiển thị**. MiniHTC có nhãn cho cả 5 mã ở **mọi** đường đọc.
            statusFiveDisplaySweep = new { caseBlocksActive = 19, withCode5 = 6, missingCode5 = 13, commentedOut = 2 },
            statusFiveDisplaySweepNote = "Quét toàn TERP.BizCarSv: 19 khối CASE AppStatus đang chạy, chỉ 6 khối có "
                + "when '5', 13 khối THIẾU (gồm CẢ BỐN khối ở Appointment.cs — màn danh sách lịch hẹn). Các CASE "
                + "đó không có ELSE ⇒ ô trạng thái TRỐNG, không phải 'Không xác định'.",
            statusFiveDisplaysBlankNote = "🔴 LỖI NGUỒN: CASE hiển thị ở Ser_App…(BizCarSv.Appointment.cs:1497) chỉ "
                + "có when '1'..'4' và KHÔNG có ELSE ⇒ lịch hẹn ở trạng thái '5' hiện StatusName = NULL, tức Ô "
                + "TRẠNG THÁI TRỐNG trên lưới. Chính màn đặt được trạng thái đó lại không hiển thị được nó.",
            cancelNotTerminalNote = "#444: HUỶ KHÔNG phải trạng thái cuối. Sau khi huỷ, nguồn bật lại btnConfirm/"
                + "btnSave/btnDelete/btnDaLHChuaXN ⇒ vẫn xác nhận lại, sửa, hoặc chuyển 'đã liên hệ' được. Bảng "
                + "chuyển tiếp cũ ghi Cancelled = rỗng nên CHẶN OAN luồng 'khách huỷ rồi gọi lại đặt tiếp'.",
            note = "#285: mã nguồn của AppStatus là CHỮ SỐ 1..4 (kiểm bằng lệnh GHI, tham số LỌC và CASE hiển thị). "
                 + "Lớp hằng TConst.Ser_App (CREA/CONF/ACCE/REJ) KHÔNG được dùng ở đâu trong cây ⇒ hằng chết. "
                 + "Done không có ở nguồn — giữ cho dữ liệu port cũ."
        })).RequireAuthorization();


        // ===== 🔴 #448 SỬA CUỘC HẸN — nguồn dùng **OVERLOAD KHÁC** của guard chống trùng khoang =====
        // `MyCheck_DateTime_Cavity` có **HAI overload LIVE** trong `BizCarSv.ZTemp.cs`, cùng tên, khác đúng một tham số:
        //   · `:23125` — **5 tham số** (không có `strAppId`) ← **TẠO** gọi bản này (`Ser_App_CreateX_New20201230:24119`)
        //   · `:23175` — **6 tham số**, thêm `strAppId`, và SQL có thêm đúng một dòng: `and t.AppId <> @strAppId`
        //     ← đây là bản dành cho **SỬA**: **tự loại chính cuộc hẹn đang sửa** khỏi phép kiểm trùng.
        //   ⇒ Thiếu dòng đó thì **sửa giờ một cuộc hẹn sẽ báo trùng với CHÍNH NÓ** — lỗi kinh điển của guard
        //     chồng lịch. Nguồn đã xử lý đúng bằng cách tách overload; bản port trước **chưa có đường SỬA nào**.
        //
        // 📌 **ĐÍNH CHÍNH MỘT NHẦM LẪN CỦA CHÍNH TÔI trong lượt này**: ban đầu tôi đọc trúng
        //   `MyCheck_DateTime_Cavity**xxx**` (`:23078`) — bản **CHẾT** theo quy ước hậu tố `xxx` — và bản chết đó
        //   chỉ có **HAI** nhánh chồng giờ nên **bỏ sót ca "khoảng mới BAO TRÙM khoảng cũ"**. Đếm lại trên hai bản
        //   LIVE: `concat(t.AppDateTimeFrom` xuất hiện **3 lần ở CẢ HAI** ⇒ bản đang chạy **có đủ ba nhánh**,
        //   đúng như #325 đã ghi. ⇒ Lỗ hổng bao trùm là của **bản cũ đã bị bỏ**, không phải của bản đang chạy.
        //   (Lại đúng lệ #425: grep khớp nhầm site — lần này là khớp vào **bản chết** vì tên là tiền tố của tên sống.)
        //
        // ⚠️ Phép so của nguồn là **so CHUỖI** `concat(t.AppDateTimeFrom, ' ', t.AppTimeFrom)` — nối hai cột
        //   **văn bản** ngày và giờ. Chỉ đúng khi cả hai đều đệm 0 và cùng định dạng; lệch định dạng là **hỏng câm**.
        app.MapPut("/api/appointments/{appNo}", async (string appNo, AppointmentDto dto, AppDbContext db, ITenantContext t) =>
        {
            var a = await db.ServiceAppointments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppNo == appNo);
            if (a is null) return Results.NotFound(new { appNo });

            if (dto.AppTo <= dto.AppFrom)
                return Results.BadRequest(new { error = "Giờ kết thúc phải sau giờ bắt đầu." });

            var cavity = (dto.CavityName ?? "").Trim();
            var cavityId = (dto.CavityID ?? "").Trim();
            if (cavity != "" || cavityId != "")
            {
                // 🔴 ĐÚNG overload 6 tham số: loại CHÍNH cuộc hẹn đang sửa (and t.AppId <> @strAppId).
                var overlap = cavityId.Length > 0
                    ? await db.ServiceAppointments.AnyAsync(x => x.OrgId == t.OrgId && x.CavityID == cavityId
                          && x.AppNo != appNo
                          && x.AppStatus != "Cancelled" && x.AppFrom < dto.AppTo && dto.AppFrom < x.AppTo)
                    : await db.ServiceAppointments.AnyAsync(x => x.OrgId == t.OrgId && x.CavityID == cavity
                          && x.AppNo != appNo
                          && x.AppStatus != "Cancelled" && x.AppFrom < dto.AppTo && dto.AppFrom < x.AppTo);
                if (overlap) return Results.BadRequest(new
                {
                    error = "Khoang " + (cavityId.Length > 0 ? cavityId : cavity) + " đã có lịch trùng khung giờ.",
                    selfExcluded = true,
                    selfExcludedNote = "Đã loại chính cuộc hẹn đang sửa khỏi phép kiểm (đúng overload 6 tham số "
                        + "của nguồn: and t.AppId <> @strAppId). Thiếu dòng này thì sửa giờ sẽ báo trùng với CHÍNH NÓ.",
                });
            }

            if (!string.IsNullOrWhiteSpace(dto.CavityName)) a.CavityID = dto.CavityName!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.CavityID)) a.CavityID = dto.CavityID!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.PlateNo)) a.PlateNo = dto.PlateNo!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.CusName)) a.CusName = dto.CusName!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.ModelName)) a.ModelName = dto.ModelName!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.AppType)) a.AppTypeCode = dto.AppType!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.CusRequest)) a.CusRequest = dto.CusRequest!.Trim();
            a.AppFrom = dto.AppFrom; a.AppTo = dto.AppTo;
            // #1010: `Ser_App_Update` (BizCarSv.Appointment.cs:515) ghi thêm 7 cột — DTO ĐÃ CÓ đủ 7 trường
            // (dùng ở POST §282/§319/§323) nhưng PUT CHƯA TỪNG đọc — cùng khuôn bug #422/#1005: DTO có tham số
            // không chứng minh tham số được PUT dùng. Nguồn ghi "rỗng ⇒ KHÔNG đụng" cho từng cột riêng lẻ.
            if (!string.IsNullOrWhiteSpace(dto.Creator)) a.Creator = dto.Creator!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.CusID)) a.CusID = dto.CusID!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.InsNo)) a.InsNo = dto.InsNo!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.CarID)) a.CarID = dto.CarID!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.Note)) a.Note = dto.Note!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.AppDateTime)) a.AppDateTime = dto.AppDateTime!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.AppTime)) a.AppTime = dto.AppTime!.Trim();
            // Nguồn XOÁ TOÀN BỘ rồi CHÈN LẠI từ input (không so khớp dòng cũ) — chỉ làm khi client THẬT SỰ gửi
            // danh sách (khác `null`); gửi `null` = không đụng dòng dịch vụ/phụ tùng (tránh xoá trắng do payload
            // rút gọn — nguồn luôn nhận dsFull nên không có khái niệm "null", Mini thêm lằn ranh này có chủ đích).
            int? newServiceItemsCount = null, newPartItemsCount = null;
            if (dto.ServiceItems is not null)
            {
                var oldSvc = await db.AppointmentServiceItems.Where(x => x.OrgId == t.OrgId && x.AppNo == appNo).ToListAsync();
                db.AppointmentServiceItems.RemoveRange(oldSvc);
                foreach (var line in dto.ServiceItems)
                    if (!string.IsNullOrWhiteSpace(line.SerCode))
                        db.AppointmentServiceItems.Add(new AppointmentServiceItem
                        {
                            OrgId = t.OrgId, AppNo = appNo, SerCode = line.SerCode!.Trim().ToUpperInvariant(),
                            SerName = line.SerName, StdManHour = line.StdManHour, Note = line.Note
                        });
                newServiceItemsCount = dto.ServiceItems.Count;
            }
            if (dto.PartItems is not null)
            {
                var oldPart = await db.AppointmentPartItems.Where(x => x.OrgId == t.OrgId && x.AppNo == appNo).ToListAsync();
                db.AppointmentPartItems.RemoveRange(oldPart);
                foreach (var line in dto.PartItems)
                    if (!string.IsNullOrWhiteSpace(line.PartCode))
                        db.AppointmentPartItems.Add(new AppointmentPartItem
                        {
                            OrgId = t.OrgId, AppNo = appNo, PartCode = line.PartCode!.Trim().ToUpperInvariant(),
                            PartName = line.PartName, EngName = line.EngName, Unit = line.Unit, Quantity = line.Quantity, Note = line.Note
                        });
                newPartItemsCount = dto.PartItems.Count;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                a.AppNo, a.CavityID,  a.AppFrom, a.AppTo, a.AppStatus,
                a.Note, a.InsNo, a.CarID, serviceItems = newServiceItemsCount, partItems = newPartItemsCount,
                overloadNote = "Nguồn có HAI overload LIVE cùng tên MyCheck_DateTime_Cavity: bản 5 tham số cho TẠO "
                    + "(ZTemp.cs:23125) và bản 6 tham số cho SỬA (:23175) — bản sửa thêm đúng một dòng "
                    + "`and t.AppId <> @strAppId` để tự loại chính nó.",
                // ===== 🔴 #449 QUÉT TRỌN BIZ: quy ước hậu tố `xxx` = "code chết" **KHÔNG ĐÁNG TIN** =====
                // Đếm trên `TERP.BizCarSv`: **50** hàm mang hậu tố `xxx` trong tên định nghĩa.
                // Với mỗi tên, tìm nơi GỌI (bỏ chính dòng định nghĩa, bỏ dòng comment):
                //     **8/50 vẫn còn được gọi**, và trong 8 đó **5 hàm được gọi từ hàm KHÔNG mang `xxx`** —
                //     tức từ code đang sống:
                //   · `CheckExistStockInxxx` ← `SerStockInCreate_New20240115` · `SerStockInUpdate_New20240115`
                //     · `SerStockInStatusUpdate` · `Blt_SerStockInStatusUpdate` (bốn nơi, có bản **2024**)
                //   · `CheckExistPartInstancexxx` ← `ProcessSaveStockInPb` · `CheckExistStockInNoxxx`
                //   · `CheckStockInPartInstanceRejectxxx` · `ProcessSaveStockInPbxxx`
                //   (3 hàm còn lại chỉ được gọi từ hàm `xxx` khác ⇒ chết-gọi-chết, coi như chết thật.)
                //
                // ⇒ **Hậu tố `xxx` chỉ là Ý ĐỊNH của người viết, không phải sự thật về liveness.** Một guard tên
                //   "đã bỏ" đang được **hàm tạo phiếu nhập bản 2024** dùng để kiểm tra. Bỏ qua nó khi port là
                //   **bỏ mất một guard đang chạy**.
                // 📌 Sửa lệ: gặp `xxx`/`zzzz`/`Delete.`/` - Copy` thì **vẫn phải tìm nơi GỌI** rồi xét xem hàm gọi
                //   có sống không, y như trace twin. Chỉ tên thôi không kết luận được.
                // ===== 🔴 #450 ĐÍNH CHÍNH SỐ LIỆU CỦA #449 — phép đo cũ dùng mẫu nhận diện THIẾU =====
                // Sai ở đâu: #449 dò định nghĩa hàm bằng `grep` liệt kê tay **bốn** kiểu trả về
                //   (`public DataSet` · `private void` · `public void` · `private DataSet`). Cây nguồn còn có
                //   `private ArrayList`, `private DataTable`, `private string`… ⇒ **bỏ sót cả định nghĩa lẫn hàm GỌI**.
                //   Hệ quả cụ thể: lời gọi ở `Inventory.StockIn.cs:1649` bị quy nhầm cho `SerStockInCreate_New20240115`,
                //   trong khi nó thật sự nằm trong `private **ArrayList** UpdateOldStockInForAdjxxx` (`:1635`) —
                //   một hàm `xxx` khác. Câu "bản 2024 gọi guard đã bỏ" ở #449 vì thế **KHÔNG đúng**.
                //
                // Đo lại bằng `_audit/sweepxxx.js` (nhận diện thành viên bằng biểu thức chính quy đầy đủ, và xác
                // định hàm bao quanh theo **định nghĩa gần nhất phía trên**):
                //     **60** hàm có hậu tố `xxx` · **10** còn được gọi · **4** được gọi từ hàm KHÔNG mang `xxx`
                //     · 6 chỉ được gọi từ hàm `xxx` khác (chết-gọi-chết).
                // Bốn hàm mang tên "đã bỏ" nhưng **đang được code sống gọi** — kèm ĐÍCH DANH nơi gọi:
                //   · `CheckExistStockInxxx`        ← `Blt_SerStockInStatusUpdate` (`Bulletin.cs:342`)
                //                                     · `SerStockInStatusUpdateToFinishedAdjustment` (`StockIn.cs:6857`)
                //   · `UpdateStockInStatusxxx`      ← `Blt_SerStockInStatusUpdate` · `SerStockInStatusUpdate` (`:4362`)
                //   · `CheckExistStockInNoxxx`      ← `CreateStockIn` (`StockIn.cs:2399`)
                //   · `CheckExistPartInstancexxx`   ← `ProcessStockIn01` (`Stock.cs:1833`)
                // ⇒ **KẾT LUẬN CỦA #449 VẪN ĐÚNG** (hậu tố `xxx` không chứng minh hàm đã chết), nhưng **bằng chứng
                //   đã được thay bằng bản đo đúng**. Cái sai là con số và một lời quy kết, không phải cái kết luận.
                // 📌 Bài học công cụ: đây là lần **thứ tư** cùng một họ lỗi đo (offset cứng #411 · grep trúng chỗ GỌI
                //   #425 · biên vùng thiếu `private void` #430 · nay thiếu **kiểu trả về** #450). Từ nay dò định nghĩa
                //   thành viên C# phải dùng script, không dùng danh sách kiểu liệt kê tay.
                // ===== ✅ #452 KIỂM LẠI BẰNG **KHẢ ĐẠT THẬT** (reachability), không còn đoán theo một mức gọi =====
                // Công cụ mới `_audit/reach.js`: dựng đồ thị gọi trong `TERP.BizCarSv`, lấy **điểm vào** là mọi
                //   `_biz.<Ten>(` xuất hiện trong `HTCWSCarSv` (tức các `[WebMethod]`), rồi BFS.
                // 📊 Số đo toàn cây: **782 điểm vào WS · 1580 hàm biz · 1217 khả đạt**
                //   ⇒ **363 hàm (23%) KHÔNG khả đạt từ bất kỳ WebMethod nào** — gần một phần tư tầng biz là code chết.
                // 📊 Riêng 60 hàm hậu tố `xxx`: **4 khả đạt · 56 chết**. Bốn hàm khả đạt **đúng bằng** danh sách #450
                //   ⇒ phép đo một-mức của #450 tình cờ cho đúng TẬP, nhưng lý lẽ thì chưa đủ chặt.
                //
                // 🔴 **BỎ MỘT BẰNG CHỨNG SAI CỦA #450**: ở đó tôi dẫn `Blt_SerStockInStatusUpdate` như "hàm sống"
                //   gọi `CheckExistStockInxxx` và `UpdateStockInStatusxxx`. Kiểm lại: **không WebMethod nào** gọi nó
                //   (grep cả `HTCWSCarSv` lẫn `TERP.WSCarSv` = 0 hit) và BFS xác nhận **KHÔNG khả đạt** ⇒ nó **cũng chết**.
                //   Hai hàm kia vẫn khả đạt, nhưng qua đường khác: `SerStockInStatusUpdateToFinishedAdjustment`,
                //   `SerStockInStatusUpdate`, `CreateStockIn`, `ProcessStockIn01`.
                //   ⇒ Kết luận giữ nguyên; **một dòng dẫn chứng bị rút**.
                // 📌 Bài học: "được gọi bởi một hàm không mang `xxx`" **chưa đủ** — hàm gọi đó có thể tự nó chết.
                //   Liveness phải tính **bắc cầu từ điểm vào thật**, và điểm vào ở hệ này là `[WebMethod]`.
                // ===== 🔴 #453 ĐÍNH CHÍNH SỐ ĐO CỦA #452 — công cụ quét **KHÔNG ĐỆ QUY** =====
                // Phát hiện nhờ BƯỚC 3B: đối chiếu điểm vào WS hai máy lệch **đúng 1** hàm — `HCC_NoShow_CreateOS`
                //   chỉ có ở máy 150. Truy tiếp thì biz của nó nằm ở `TERP.BizCarSv/**HCCIntergration**/BizCarSv.HCC.cs`
                //   — tức **thư mục con**. Mà `reach.js` dùng `fs.readdirSync(dir)` phẳng ⇒ chỉ đọc **40/57** file (bỏ 30%).
                // 📊 Đo lại (quét đệ quy): **820 điểm vào WS · 1717 hàm biz · 1278 khả đạt**
                //   ⇒ **439 hàm (25,6%) KHÔNG khả đạt** — không phải 363/23% như #452 công bố.
                // 📊 Tập `xxx` **KHÔNG đổi** (60 · 10 · 4): toàn bộ hàm `xxx` nằm ở file mức trên, nên #450 vẫn đúng;
                //   và `Blt_SerStockInStatusUpdate` vẫn **KHÔNG khả đạt** kể cả khi đã thêm 17 file ⇒ #452 giữ kết luận.
                // 🔴 Đây là lần **thứ năm** cùng một họ lỗi ĐO (offset cứng #411 · grep trúng chỗ GỌI #425 ·
                //   biên vùng thiếu `private void` #430 · thiếu kiểu trả về #450 · nay **quét không đệ quy** #453).
                //   📌 Luật mới: công cụ quét cây nguồn phải **in ra số file đã đọc** và số đó phải khớp `find -name *.cs`.
                // ⚠️ HỆ QUẢ LỚN HƠN: hai cây nguồn **KHÔNG bằng nhau** — máy 150 (`V20.2023.Release`) có thêm WebMethod
                //   `HCC_NoShow_CreateOS` mà laptop (`V20.2023.Release.V2`) không có ⇒ giả định "V2 ≡ Release" là **sai**.
                //   Từ nay mỗi lượt phải chấp nhận 150 có thể **mới hơn**, và ghi nợ đối chiếu toàn bộ delta hai cây.
                // ===== ✅ #479 ĐO LẠI KHẢ ĐẠT + HỌ HẬU TỐ VỚI TẬP SỐNG ĐẦY ĐỦ (4 project WS, #478) =====
                // 📊 Khả đạt: **896 điểm vào · 1717 hàm biz · 1413 khả đạt** ⇒ **304 hàm (17,7%) không khả đạt**,
                //   thay vì 820/1278/439 (25,6%) mà #453 công bố. Nói cách khác: **135 hàm trước bị gán nhầm là chết**.
                // 📊 Hàm mang hậu tố phiên bản: **264 · khả đạt 186 · chết 78** (trước: 171/93).
                //   MiniHTC trích dẫn **45** hàm (trước đếm 36), trong đó **5 hàm chết** — và **cả 5 đều đã được ghi
                //   đúng là CHẾT** từ trước (`SerStockIn/Out…_New20240115` · `Ser_InvReportBalanceRpt_New20180610` ·
                //   `Ser_RO_GetWarranty_V2`) ⇒ **tập vẫn đóng, 0 chỗ sai**.
                // 📌 Con số cũ ở dòng dưới giữ lại để đối chiếu, KHÔNG dùng nữa.
                // ===== 🔴 #481 RÀ LẠI MỌI KẾT LUẬN "CHẾT" + TINH CHỈNH TẬP SỐNG LẦN NỮA =====
                // (a) **Bản lưu trữ không được biên dịch**: trong thư mục WS còn các bản chụp theo ngày
                //   `WSCarSv.asmx.20210208.cs` · `…20210412.cs` · `WSCarSvTab.asmx.20210412.cs`.
                //   Mở `HTCWSCarSv.csproj` thì `<Compile Include>` **chỉ có 2 mục** (`WSCarSv.asmx.cs` và `AssemblyInfo.cs`)
                //   ⇒ ba file kia **KHÔNG vào bản build**. #478 gộp cả chúng nên **thổi phồng** tập sống.
                //   Loại đúng ba file đó: **1009 tên** (không phải 1059) · **852 điểm vào · 1364 khả đạt · 353 chết**.
                //   ⚠️ `TERP.WSCarSv`/`TERP.WSHTC` là **website project** (thư mục `App_Code`, không có `.csproj`)
                //     ⇒ mọi file trong `App_Code` **đều được biên dịch** — vẫn tính là sống.
                //
                // (b) **Rà 10 tên đã bị ghi là CHẾT** trên tập sống đã sửa. Kết quả: **9 đúng, 1 SAI**.
                //   🔴 SAI: `SerCarGet` — #458 viết "bản trần không WebMethod nào gọi ⇒ CHẾT". Thực ra nó **SỐNG**,
                //     gọi từ `TERP.WSCarSv/App_Code/WSCarSv.cs:12682` (kênh **đối tác**, không phải kênh web).
                //     ⇒ Cùng bài học #480: nhiều bản cùng sống, mỗi bản một KÊNH. Câu "bản trần chết" của #458 **bị rút**;
                //     phần port của #458 (endpoint `/api/servicecars/detail` theo `_New20210816`) **vẫn đúng** vì kênh
                //     web thật sự dùng bản `_New20210816`.
                //   ✅ 9 tên còn lại xác nhận CHẾT thật: `CommonSignIn2026NC` · `SerStockIn/Out…_New20240115` ·
                //     `Ser_RO_GetWarranty_V2` · `Blt_SerStockInStatusUpdate` · `Ser_InvReportBalanceRpt_New20180610` ·
                //     `…_SumLocation_New20180601` · `SerWarrantyAcceptRpt_WH` · `Blt_Bulletin_Get_byVin_New20210618`.
                // ⚠️ Công cụ dò theo KHOẢNG CÁCH chữ ("tên nằm gần chữ CHẾT") cho **9/10 báo động giả** vì tên này là
                //   TIỀN TỐ của tên kia (`CommonSignIn` vs `CommonSignIn2026NC`). Đã phải đọc từng câu mới kết luận —
                //   ghi lại để không tin con số thô của công cụ đó.
                // 📌 Bài học: "file có trong thư mục" ≠ "file được biên dịch". Project có `.csproj` thì phải đọc
                //   `<Compile Include>`; website project (`App_Code`) thì mọi file đều tính.
                deadClaimAudit = new { claimsChecked = 10, confirmedDead = 9, wrongClaims = 1,
                    falseAlarmsFromProximityTool = 9,
                    wrongOne = "SerCarGet — song qua TERP.WSCarSv/App_Code" },
                // ===== 🔴🔴 #519 **CÓ KÊNH VÀO THỨ NĂM** — MÔ HÌNH "BỐN DỰ ÁN WS" VẪN CÒN THIẾU =====
                // Đi port `RptCrdCardForServiceFortab` (:3656) thì thấy **không WS nào gọi** ⇒ theo mô hình #481
                //   nó là **CHẾT**. Nhưng grep toàn cây thì có người gọi:
                //   `TERP.HTCService.ClientService/Services/CrdCardService.cs:61` — **tầng dịch vụ CLIENT**
                //   (ứng dụng desktop/máy tính bảng gọi thẳng `BizCarSv`, **không qua SOAP**).
                //   ⇒ Đây là **kênh vào thứ NĂM**, ngang hàng bốn dự án WS, mà #478/#481 chưa từng tính.
                // ⚠️ Vì sao công cụ bỏ sót: `reach.js` chỉ bắt `_biz.Ten(` — kênh này viết `biz.Ten(` (**không gạch
                //   dưới**, biz là **tham số truyền vào hàm**). Một ký tự khác nhau ⇒ mất trắng một kênh.
                //   Đã sửa `callRe` thành `\b_?biz\.` và chạy lại.
                // 📊 **Đo lại toàn bộ**: 4 kênh → `diemVao=852 · khaDat=1364 · chet=353`
                //                       5 kênh → `diemVao=859 · khaDat=**1373** · chet=**344**` (đọc 116 file, 1016 tên).
                // 🔴 **BẢY hàm bị mô hình cũ kết luận CHẾT nhưng thực tế CÒN SỐNG** (kiểm từng cái bằng reach.js
                //   với tập 4 kênh — cả bảy đều trả "KHONG kha dat"):
                //     `CarSv_Ser_CustomerCar_Create_New20220926` (TẠO xe khách hàng — hàm GHI!) ·
                //     `Ser_ReceptionF_Reception_New20210727` (tiếp nhận — hàm GHI!) · `UploadFile_ForTab` ·
                //     `Mst_Compartment_Get` · `Mst_PlateColor_Get` · `Mst_Staff_Get` · `RptCrdCardForServiceFortab`.
                //   Hai trong số đó là **hàm GHI dữ liệu** — xoá nhầm/bỏ port vì tưởng chết là mất tính năng thật.
                // ⚪ MiniHTC **chưa từng trích dẫn** bảy tên này (grep = 0) ⇒ **không có kết luận cũ nào phải rút**;
                //   đây là **kiểm tra âm tính có giá trị**: sai sót của mô hình chưa kịp gây hậu quả trong bản port.
                // 📌 Bài học (họ #453/#478/#481/#509): **mỗi lần mở rộng tập kênh vào lại lòi ra kênh mới**.
                //   Quy tắc từ nay: trước khi gọi một hàm là "chết", phải grep `<Ten>(` trên **toàn cây**, không chỉ
                //   trong tập kênh đã biết; tập kênh là **giả thiết**, grep toàn cây là **bằng chứng**.
                liveSetV4 = new { entryChannels = 5, wsEntryPoints = 859, reachable = 1373, unreachable = 344,
                    fifthChannel = "TERP.HTCService.ClientService (goi biz.Ten( truc tiep, khong qua SOAP)",
                    toolBugFixed = "reach.js callRe chi bat _biz. => bo sot biz.",
                    revivedFromDead = new[] { "CarSv_Ser_CustomerCar_Create_New20220926",
                        "Ser_ReceptionF_Reception_New20210727", "UploadFile_ForTab", "Mst_Compartment_Get",
                        "Mst_PlateColor_Get", "Mst_Staff_Get", "RptCrdCardForServiceFortab" },
                    writeFunctionsAmongRevived = 2,
                    // ===== ⚠️ #521 SỬA LẠI CON SỐ CỦA CHÍNH #519: `citedByMiniHtc = 0` LÀ **SAI** =====
                    // #519 grep **đúng tên đầy đủ** của bảy hàm trong `Program.cs` và được 0 ⇒ kết luận
                    //   "MiniHTC chưa từng trích dẫn". Grep **lỏng** (bỏ hậu tố ngày, tra theo tên BẢNG/MÀN) cho
                    //   kết quả khác hẳn — vì bản port **viết tắt** tên hàm hoặc gọi theo **tên màn WinForm**:
                    //     · `CarSv_Ser_CustomerCar_Create_New20220926` → **ĐÃ PORT** ở #332 (`:41256`), nơi viết
                    //       tắt là `…_New20220926` nên grep tên đầy đủ **trượt**. #332 còn trace đúng hai đường
                    //       LIVE và chỉ ra bản 2022 hơn bản 2019 đúng một cột `PlateColorCode`.
                    //     · `Mst_Staff_Get`   → màn `/api/staffmsts` (`:22823`) đã có (port theo `FrmMst_Staff`).
                    //     · `Mst_Compartment_Get` → `/api/compartmentmsts` (`:22791`) đã có.
                    //     · `Mst_PlateColor_Get`  → vừa port ở **#520**.
                    //   ⇒ **Bốn trong bảy** hàm "hồi sinh" thực ra **đã được phủ**; chỉ còn **ba**:
                    //     `UploadFile_ForTab` (nợ tầng lưu file, xem `:31943`) · `Ser_ReceptionF_Reception_New20210727`
                    //     (MiniHTC có `POST /api/receptions` nhưng **chưa đối chiếu** với bản này) ·
                    //     `RptCrdCardForServiceFortab` (**thân rỗng**, xem #517 — không có gì để port).
                    // 📌 Bài học lặp lại lần thứ hai trong cùng phiên (sau #509): **một con số grep chỉ đúng bằng
                    //   độ chính xác của mẫu tìm**. #519 tự dặn "grep toàn cây mới là bằng chứng" rồi lại grep
                    //   **tên đầy đủ** trong bản port — mà bản port có quyền viết tắt. Quy tắc bổ sung:
                    //   khi kiểm "MiniHTC đã port chưa", grep theo **TÊN BẢNG + TÊN MÀN + tên hàm ĐÃ CẮT hậu tố**,
                    //   đúng như BƯỚC 2 của quy trình vẫn yêu cầu.
                    citedByMiniHtc = 4,
                    citedButWithAbbreviatedNames = new[] { "CarSv_Ser_CustomerCar_Create_New20220926 (#332)",
                        "Mst_Staff_Get (/api/staffmsts)", "Mst_Compartment_Get (/api/compartmentmsts)",
                        "Mst_PlateColor_Get (#520)" },
                    stillUnported = new[] { "UploadFile_ForTab", "Ser_ReceptionF_Reception_New20210727",
                        "RptCrdCardForServiceFortab (than rong — khong co gi de port)" },
                    correctsOwnClaim = "#519 citedByMiniHtc=0 (grep ten day du bi truot)",
                    supersedes = "#481 liveSetV3 (852/1364/353) — do thieu kenh ClientService" },
                liveSetV3 = new { compiledOnlyNames = 1009, archivedFilesExcluded = 3,
                    wsEntryPoints = 852, reachable = 1364, unreachable = 353,
                    supersedes = "#478/#479 (1059/896/1413) — do gom ca ban luu tru khong duoc bien dich" },
                deadSuffixReachV2 = new { wsEntryPoints = 896, bizFunctions = 1717, reachable = 1413,
                    unreachable = 304, versionSuffixed = 264, versionReachable = 186, versionDead = 78,
                    citedByMiniHtc = 45, citedAndDead = 5, citedDeadAlreadyFlagged = 5,
                    supersedes = "#452/#453/#456 — do chi quet 1/4 project WS" },
                deadSuffixReach = new { wsEntryPoints = 820, bizFunctions = 1717, reachable = 1278,
                    unreachable = 439, xxxReachable = 4, xxxDead = 56,
                    supersedes = "#452 (782/1580/1217/363) — do quét không đệ quy" },
                // ===== ✅ #456 QUÉT ĐẾM ĐƯỢC: "bản có hậu tố ngày" có phải bản đang chạy không? =====
                // Lý do quét: đây là lần **thứ ba** cùng một bẫy (#448 đọc `…Cavity**xxx**` thay vì bản trần ·
                //   #455 port từ `CommonSignIn**2026NC**` đã chết · #449/#450 với `…_New20240115`).
                //   Theo luật "gặp lần thứ hai thì QUÉT CẢ CÂY", công cụ `_audit/sweepversion.js` (in kèm SỐ FILE
                //   đọc được — luật #453) lọc mọi tên hàm biz có hậu tố phiên bản rồi đối chiếu với khả đạt.
                // 📊 **264 hàm mang hậu tố phiên bản: 171 khả đạt · 93 CHẾT (35%)**.
                //   MiniHTC trích dẫn **36** hàm trong số đó ⇒ **33 sống, 3 chết**:
                //   `SerStockInCreate_New20240115` · `SerStockInUpdate_New20240115` · `SerStockOutUpdate_New20240115`
                //   — cả ba **đã được ghi đúng là CHẾT** ở #302/#320/#450 (WS gọi bản TRẦN: `_biz.SerStockInCreate(` …).
                // ✅ **TẬP ĐÓNG — 0 chỗ còn sai**: không có hàm chết nào đang được port dùng như luật sống.
                //   Ghi lại con số để lượt sau khỏi quét lại; quét lại chỉ khi cây nguồn đổi.
                // ===== ✅ #465 QUÉT ĐẾM ĐƯỢC: chữ ký PROXY có khớp WebMethod không? =====
                // Dựng sau khi #464 nghi ngờ sai lệch chữ ký. Công cụ `_audit/sweepproxy.js` đọc
                //   `Web References/HTCCarSv/Reference.cs` (66287 dòng) và `WSCarSv.asmx.cs` (40396 dòng),
                //   bỏ dòng comment, chỉ lấy WebMethod **không bị comment**, rồi so **TẬP TÊN** tham số.
                // 📊 **728 hàm proxy · 732 WebMethod · 728 tên khớp hai bên · LỆCH = 0**.
                //   ⇒ Không có hàm nào proxy và máy chủ lệch tham số. Giả thuyết của #464 **bị bác bỏ bằng số liệu**.
                // ===== 🔴 #467 QUÉT CẢ HỌ `_WH`: "bản kho chỉ khác CSDL" là **SAI Ở 1/3 SỐ CA** =====
                // Lý do quét: #462 kết luận `Ser_CustomerCare_GetNew_WH` chỉ khác **cơ sở dữ liệu**, rồi lượt này
                //   `Ser_InvReportInsuranceDebitRpt_WH` **cũng thế** (29/29 dòng SQL trùng khít) ⇒ gặp lần thứ hai
                //   thì **quét cả cây** thay vì tổng quát hoá từ hai ca (luật #441).
                // Công cụ `_audit/sweepwh.js` (in kèm số file đọc — luật #453): cắt thân từng hàm, giữ **chỉ dòng SQL**,
                //   chuẩn hoá (bỏ tiền tố chéo-DB · bỏ hậu tố `_WH` · `with(nolock)`→`--//[mylock]` · bỏ chú thích
                //   đuôi `--…` · `(1=1)`→`1=1` · gom khoảng trắng · hạ chữ thường) rồi so hai chuỗi.
                // 📊 **91 hàm `_WH`, cả 91 đều có bản gốc cùng tên. GIỐNG HỆT: 64. KHÁC: 27.**
                //   ⇒ Giả định "bản kho chỉ đổi CSDL" **đúng khoảng 2/3**, KHÔNG phải luật chung.
                //     Mỗi lần port một nhánh `_WH` vẫn phải DIFF, không được suy từ ca trước.
                // ⚠️ **27 là CẬN TRÊN, không phải số đã xác nhận**: trong đó **10 cặp có SỐ DÒNG SQL BẰNG NHAU**
                //   và hai ca đã soi tay (`Ser_CustomerCare_GetNew_WH` 95/96 · `Ser_InvReportInsuranceDebitRpt_WH`)
                //   hoá ra **chỉ khác chú thích/khoảng trắng** ⇒ bộ chuẩn hoá còn sót. Nói "27 hàm khác luật" là
                //   **over-claim**; nói đúng là "27 cặp CẦN SOI, 17 trong số đó lệch cả số dòng nên khả năng cao là thật".
                // 🔴 Nhóm lệch NHIỀU nhất (số dòng SQL gốc→_WH) — đây là nợ port có tên:
                //   `SerStockOutSearch_WH` 46→**80** · `Ser_ROWarrantyReport_Get_WH` 75→**50** ·
                //   `Ser_CustomerCar_Get_WH` 105→**92** · `Ser_Part_OrderGet_StatusList_WH` 91→**81** ·
                //   `Ser_InvReportCusDebitRpt_WH` 43→**36** · `Ser_InvReportPartTopVariationPrice_WH` 19→**12** ·
                //   `Ser_CampaignMarketing_Get_WH` 55→**63** · `SerROInvoiceBill_WH` 43→**52**.
                //   ⇒ Bản kho **THÊM hoặc BỚT hẳn khối SQL**, không chỉ đổi tên CSDL.
                // ===== 🔴🔴 #468 ĐO LẠI HỌ `_WH`: #467 GHÉP SAI CẶP =====
                // Sai ở đâu: `sweepwh.js` ghép `X_WH` với **tên trần `X`**. Nhưng bản MAIN đang chạy thường mang
                //   hậu tố ngày, còn tên trần là **bản chết**. Ca lộ ra: `SerStockOutSearch_WH` bị báo "46→80";
                //   thực tế WS gọi `SerStockOutSearch_New20180623`, và so đúng cặp thì **80/80 — GIỐNG HỆT**.
                //   ⇒ Một phần "khác biệt" của #467 là **giả**, do so với bản chết.
                // Công cụ mới `_audit/sweepwh2.js`: với mỗi `X_WH` lấy mọi ứng viên `X` và `X_New########`, **ưu tiên
                //   bản được WebMethod gọi** (826 hàm biz có WS gọi), rồi mới so SQL đã chuẩn hoá.
                // 📊 **91 cặp, ghép đủ 91 · GIỐNG HỆT 44 · KHÁC 47** (trong đó **37 lệch cả số dòng SQL**).
                //   ⇒ Con số đúng **xấu hơn** #467 tưởng: chỉ `48%` bản kho trùng luật với bản chính.
                //
                // 🔴 HÌNH DẠNG CỦA SAI LỆCH — **bản `_WH` TỤT HẬU so với bản chính**, không phải khác thiết kế:
                //   `Report_KPIGet_Real` 344→**232** · `Ser_ROWarrantyReport_Get` 77→**50** ·
                //   `SerWarrantyAcceptRpt` 90→**73** · `Ser_ROWarrantyReportHTMV_Get` 99→**90** ·
                //   `Ser_App_GetStatusList01` 46→**30** · `Ser_InvReportTotalStockOutRpt` 15→**5**.
                //   Các bản chính đều là `_New2023…` ⇒ **đợt sửa 2023 KHÔNG được chép sang nhánh kho**.
                //   ⇒ Màn "tra cả lịch sử / bản kho" đang trả số tính theo **bộ luật CŨ**. Đây là nợ hệ thống,
                //     không phải nợ của một màn.
                // ⚪ Hai ca đi NGƯỢC (bản chính gần như rỗng SQL, `_WH` mới là bản đầy đủ):
                //   `Rpt_DMSSer_Chart_ThongKeBaoHanh` 2→**59** · `Rpt_DMSSer_Warranty_MainPart` 2→**25**
                //   ⇒ bản chính là **vỏ bọc**, phải đọc tiếp mới thấy SQL (đúng cảnh báo "biz có thể chỉ là VỎ BỌC").
                // ===== 🔴🔴 #471 ĐO LẦN THỨ BA — #468 MỚI SỬA MỘT NỬA =====
                // #468 đã biết "bản chính có thể mang hậu tố ngày", nên chọn MAIN theo tập hàm được WS gọi.
                //   Nhưng **phía `_WH` cũng có hậu tố ngày** — cây nguồn có **51 hàm `X_WH_New########`** —
                //   và `X_WH` trần thường **cũng là bản chết**. #468 vẫn so bản chính SỐNG với bản kho CHẾT.
                // Ca lộ ra: `SerWarrantyAcceptRpt`. #468 báo 90→73; nhưng WS gọi `SerWarrantyAcceptRpt_WH_New20230417`,
                //   còn `SerWarrantyAcceptRpt_WH` trần **không WebMethod nào gọi**. So đúng cặp SỐNG–SỐNG thì
                //   hai bên **GIỐNG NHAU** (một lượt trước đã đọc tay và ghi "45 dòng lệch, không dòng nào lệch nghiệp vụ").
                // Công cụ `_audit/sweepwh3.js`: chọn **cả hai phía** theo tập WS-gọi; phía nào không có bản sống thì
                //   **bỏ qua, không đoán**.
                // 📊 **93 base có biến thể `_WH` · 88 so được (cả hai phía đều sống) · 5 bỏ qua**
                //     **· GIỐNG HỆT 62 · KHÁC 26 (chỉ 12 lệch số dòng)**.
                //   ⇒ Nợ "nhánh kho tụt hậu" **NHỎ HƠN NHIỀU** so với #468 công bố (45 khác/37 lệch).
                //     Phần lớn "khác biệt" của #467 và #468 là **giả, do ghép với bản chết**.
                // 🔴 12 ca lệch THẬT, và hình dạng **ngược** với kết luận vội của #468: nhóm lệch mạnh nhất là
                //   bản kho **LỚN HƠN** bản chính — `Ser_InvReportBalanceRpt` 19→**41** ·
                //   `Ser_InvReportBalanceRpt_SumLocation` 23→**45** · `Ser_InventoryReport_InOutBalance` 67→**89** ·
                //   `Ser_CampaignMarketing_Get` 55→**63**. Nhóm bản chính lớn hơn: `Ser_CustomerCar_Get` 105→92 ·
                //   `Ser_Part_OrderGet_StatusList` 91→81 · `Ser_App_GetStatusList01` 46→37 · `Ser_InvReportCusDebitRpt` 43→36.
                //   ⇒ **Không có một chiều "tụt hậu" chung**; phải soi từng cặp. Câu "đợt sửa 2023 không chép sang
                //     nhánh kho" của #468 **bị rút** — nó dựa trên các cặp ghép sai.
                // 📌 Bài học đo (lần thứ BẢY của họ lỗi này): khi hai phía đều có biến thể phiên bản thì phải
                //   chọn bản sống **CHO CẢ HAI PHÍA**, và **bỏ qua** cặp thiếu bản sống thay vì lấy đại.
                // ===== ⚠️ #475 CẢNH BÁO ĐỌC SỐ: `sqlIdentical`/`differing` dưới đây đếm **SQL VIẾT THẲNG** =====
                // Cây nguồn sinh SQL bằng macro `zzB_…_zzE` + `StringUtils.Replace` (**78 chỗ** ở `Inventory.Report.cs`,
                //   **71 chỗ** ở `WH.cs`). Hàm dùng macro chỉ để lại **một dòng giữ chỗ** ⇒ phép đếm coi như "thiếu".
                // Quét riêng dấu hiệu tồn-đầu-kỳ (`_audit/sweepopen.js`, dựa trên chữ viết thẳng): 88 cặp so được —
                //   **cả hai có 1 · CHỈ `_WH` có 2 · chỉ MAIN có 0 · cả hai không 85**. Hai ca "chỉ `_WH`" chính là
                //   `Ser_InvReportBalanceRpt` và `…_SumLocation` — và đọc tay thì bản chính **CÓ** khối đó qua macro.
                //   ⇒ Chỉ số này **KHÔNG kết luận được** "bản kho làm thêm"; nó chỉ nói "viết thẳng hay không".
                openingBalanceSweep = new { comparablePairs = 88, bothInline = 1, whInlineOnly = 2,
                    mainInlineOnly = 0, neitherInline = 85,
                    caveat = "Dem chu SQL VIET THANG; ban chinh dung macro zzB_..._zzE nen khoi bi coi la thieu." },
                // ===== ✅ #476 CÔNG CỤ ĐÃ BIẾT ĐẾM MACRO — con số nào còn dùng được =====
                // Nâng  và : mỗi lần so đều in thêm 
                //   (số dòng giữ chỗ ). Nhờ vậy chỗ nào không so được là **nhìn thấy ngay**,
                //   không còn im lặng như #472/#473.
                // 📊 Trong **26 cặp KHÁC** của #471: **12 cặp có dùng macro** ⇒ số dòng SQL của chúng
                //   **không so sánh được**; chỉ **14 cặp không macro** mới là ứng viên lệch thật.
                // Ví dụ rõ:  — main ,  
                //   ⇒ bản chính **tiêm nhiều khối hơn**, nên con số 67→89 KHÔNG chứng minh điều gì.
                // ===== 🔴🔴 #478 GỐC CỦA MỌI PHÉP ĐO LIVENESS BỊ SAI: TÔI CHỈ QUÉT **MỘT** PROJECT WS =====
                // Cây nguồn có **BỐN** project web-service gọi tầng biz, không phải một:
                //   `HTCWSCarSv` (830 tên) · `HTCWSCarSvTab` (97) · `TERP.WSCarSv` (436) · `TERP.WSHTC` (162).
                //   Hợp lại = **1059 tên hàm biz được gọi**, so với **830** mà #452/#456/#468/#471 dùng
                //   ⇒ tập "hàm sống" bị **thiếu 229 tên (22%)**.
                // 🔴 HỆ QUẢ CỤ THỂ — **rút một kết luận của #461**: ở đó tôi viết cụm `Blt_Bulletin_Get_byVin`
                //   "có 4 bản, WS chỉ gọi bản 2022-11-14 ⇒ ba bản kia chết". Kiểm trên CẢ BỐN project:
                //     · `Blt_Bulletin_Get_byVin`            ← `TERP.WSCarSv`
                //     · `…_New20180625`                     ← `HTCWSCarSv`
                //     · `…_New20191104`                     ← `HTCWSCarSvTab`   ⇐ **SỐNG**, không phải chết
                //     · `…_New20210618`                     ← thật sự CHẾT
                //     · `…_New20221114`                     ← `HTCWSCarSv`
                //   ⇒ **4/5 bản đều sống**, mỗi bản phục vụ một KÊNH khác nhau (web · máy tính bảng · đối tác).
                //     Câu "ba bản kia chết" của #461 **bị rút**; phần port của #461 (bộ lọc DateExpired) vẫn đúng.
                // ✅ Đã sửa GỐC: `_audit/reach.js`, `sweepversion.js`, `sweepwh3.js`, `sweepopen.js` nay nhận
                //   **danh sách thư mục WS** (phân cách bằng dấu phẩy) và in số file + số tên đã đọc.
                // 📊 Đo lại họ `_WH` với tập sống đầy đủ: **89 cặp so được · GIỐNG HỆT 60 · KHÁC 29**
                //   (15 lệch số dòng, 12 cặp dính macro).
                // ⚠️ Còn một điểm CHƯA chắc, ghi rõ thay vì lấp liếm: khi **cả bản trần lẫn bản `_New…` đều sống**
                //   (mỗi cái phục vụ một kênh), "bản chính" là bản NÀO phụ thuộc kênh đang xét ⇒ so một cặp duy nhất
                //   là chưa đủ. Công cụ hiện chọn bản nhiều dòng SQL nhất — **một heuristic**, không phải chân lý.
                liveSetFix = new { wsProjects = 4, namesHTCWSCarSv = 830, namesAllProjects = 1059,
                    missedBefore = 229, whPairsRecomputed = 89, sqlIdentical = 60, differing = 29 },
                // ===== ✅ #484 PHÂN LOẠI 23 CẶP `_WH` CÒN LỆCH (macro-free, tập sống đã sửa ở #481) =====
                // 📊 **76 cặp macro-free so được · GIỐNG HỆT 53 · CẦN SOI 23.**
                // Đã soi tay và **đóng 4 ca**:
                //   ✅ `Ser_Part_OrderGet_StatusList` (91→81): Main gom `#tbl_Ser_Part_Order_SumTotal`
                //     (`group by OrderPartID, OrderNO`, `where(1=1)`) rồi LEFT join; `_WH` dùng **truy vấn con tương quan**
                //     `(select sum(t.DeliveryQuantity) … where t.OrderPartID = si.OrderPartID)`.
                //     Bộ lọc chỉ giới hạn **ĐƠN**, không giới hạn **DÒNG** ⇒ tổng mỗi đơn **như nhau**;
                //     đơn không có dòng nào thì cả hai đều ra `NULL`. ⇒ **Lệch HIỆU NĂNG, không lệch số.**
                //   ✅ `Ser_CustomerCar_Get` (105→92): cùng đúng khuôn đó, đã đóng ở #480.
                //   ✅ `Ser_CampaignMarketing_Get` (55→63): bảng kết quả phụ, đã port ở #482.
                //   ⚪ `Rpt_SerCamMarketingHTC_Summary` và `Rpt_Ser_ReceptionF_SumQtyRecepForTab`: **main-only 0 /**
                //     **wh-only 0** ⇒ hai tập dòng SQL **bằng nhau**, chỉ khác THỨ TỰ xuất hiện ⇒ cosmetic.
                //   ⇒ Còn **18 cặp** thực sự phải đọc tay.
                //
                // ⚠️ THÀNH THẬT VỀ CÔNG CỤ: tôi có viết bộ phân loại tự động "Main dùng bảng tạm ↔ `_WH` dùng truy vấn
                //   con" (`_audit/sweeprewrite.js`) — nó trả **0 cặp**, tức **KHÔNG nhận ra** ngay cả hai ca tôi vừa xác
                //   nhận bằng tay (dòng `inner join Ser_Part_OrderDetail` không khớp mẫu "bảng tạm"). Vậy con số phân
                //   loại ở đây là **do đọc tay**, không phải do công cụ. Giữ công cụ lại nhưng **không dùng số của nó**.
                //   📌 Đây là lần thứ chín của họ lỗi ĐO — lần này tôi bắt được TRƯỚC khi báo cáo, nhờ đã soi tay trước.
                // ===== ⚪ #485 ĐÓNG CA `Ser_RO_Get` (main-only 4 / wh-only 4) — HAI LỐI VIẾT, CÙNG MỘT TẬP =====
                // Main (`BizCarSv.Service.RO.cs:32`) lọc bằng `where exists (select ROID from ser_RO ro join ser_Customer`
                //   `cus … join ser_car car … and ro0.ROID = ro.ROID + 6 mệnh đề zzzz…)`.
                // `_WH` (`BizCarSv.zzzzCode.cs:7277`) dựng `select distinct ro.ROID into #tbl_ser_RO_Filter` với **đúng
                //   hai phép nối và đúng sáu mệnh đề đó**, rồi `inner join` lại.
                //   ⚪ Bảng tạm chỉ chứa **một cột ROID** và có `distinct` ⇒ **không nở dòng**; `EXISTS` cũng không.
                //     ⇒ **Cùng một tập ROID.** Khác biệt là **lối viết**, không phải nghiệp vụ.
                // ⚠️ Khác thật duy nhất: Main nối `ser_car` **chéo CSDL** (`[@strDBName_CommonCenter].[dbo].ser_car`),
                //   bản kho nối bảng **cục bộ** — đúng khuôn định tuyến CSDL đã gặp ở #462.
                // 🔴 **LỖI CHUNG CỦA CẢ HAI BẢN** (không phải lệch giữa hai bản): `select @ROID = ro0.ROID` lấy giá trị
                //   từ một truy vấn **NHIỀU DÒNG, KHÔNG ORDER BY** ⇒ `@ROID` nhận **một dòng bất kỳ**.
                //   ⚪ Ở đây **vô hại** vì giá trị chỉ dùng cho `IF not @ROID IS NULL` (kiểm tra TỒN TẠI), không dùng
                //     làm khoá đọc dữ liệu. Ghi lại như **kiểm tra âm tính có lý do**, để lượt sau khỏi báo động lại.
                //   ⇒ Nhưng nếu lượt nào thấy khuôn `select @X = …` mà giá trị **được dùng tiếp**, thì đó là bẫy #411 thật.
                // ⇒ Trừ ca này khỏi hàng đợi: **còn 17 cặp** phải đọc tay.
                roGetPairClosed = new { equivalentSets = true, differenceIsQueryForm = true,
                    mainUsesCrossDbSerCar = true, sharedScalarPickWithoutOrderBy = true,
                    harmlessBecauseExistenceCheckOnly = true },
                // ===== ✅ #494 BỎ THÊM MỘT LỚP NHIỄU: `inner join` ≡ `join` =====
                // Ca lộ ra: `Ser_RO_ReportResult_Revenue` bị xếp "lệch 15/15 dòng", nhưng đọc ra thì phần lớn là
                //   bản chính viết `inner join` còn bản kho viết `join` — **cùng nghĩa trong T-SQL**.
                //   Sau khi chuẩn hoá, cặp này còn **3/3 dòng**, và cả ba chỉ khác **vị trí dấu ngoặc/khoảng trắng**
                //   (`(select …` vs `select …` · `,(select` vs `, ( select`) ⇒ **tương đương**. Đóng thêm một ca.
                // 📊 Sweep sau khi thêm chuẩn hoá: **88 cặp so được · GIỐNG HỆT 60 · KHÁC 28**
                //   (15 lệch số dòng · 12 cặp dính macro).
                // 📌 Đây là **lớp nhiễu thứ ba** đã gỡ (sau dấu `--//[mylock]` và chú thích đuôi `--…`).
                //   Mỗi lần gỡ một lớp, danh sách "cần soi" ngắn lại mà **không phải đọc thêm hàm nào**
                //   ⇒ luôn gỡ nhiễu TRƯỚC khi ngồi đọc tay.
                innerJoinNormalized = true,

                // ===== 🔴 #495 HAI GIỚI HẠN CỦA CÔNG CỤ SO SÁNH — ghi rõ thay vì để nó nói dối tiếp =====
                // Ca kiểm: `Ser_InvReportPartMinQuantity` bị sweep xếp "lệch 28 → 9 dòng".
                //
                // 🔴 (1) **CHỌN "BẢN CHÍNH" SAI KÊNH**. Cả hai bản đều SỐNG, mỗi bản một kênh:
                //     `Ser_InvReportPartMinQuantity_New20181027` ← `HTCWSCarSv`      (kênh WEB)
                //     `Ser_InvReportPartMinQuantity` (trần)      ← `TERP.WSCarSv`    (kênh ĐỐI TÁC)
                //   Công cụ chọn bản **nhiều dòng SQL nhất** ⇒ vớ phải bản đối tác rồi so với bản kho ⇒ số vô nghĩa.
                //   So **đúng cặp cùng kênh** (`_New20181027` vs `_WH_New20181027`): **9/9 dòng, macro 6/6, GIỐNG HỆT**.
                //   📌 Khi cả bản trần lẫn bản hậu-tố cùng sống, "bản chính" **phụ thuộc KÊNH** — không có một
                //     lựa chọn đúng duy nhất, nên mọi con số của sweep phải đọc kèm câu hỏi "so với kênh nào?".
                //
                // 🔴 (2) **CÔNG CỤ CHỈ ĐỌC SQL, KHÔNG ĐỌC GUARD C#**. Cặp trên SQL giống hệt, nhưng thân C# thì:
                //     bản chính có **2** lần `TConst.HTCConst.HTC_WareHouse` · bản `_WH` có **0**
                //   ⇒ chỉ bản chính **kẹp mốc ngày về 2017-12-31** — đúng như #422 đã kết luận bằng cách **đếm chuỗi
                //     trong toàn thân hàm**, không phải bằng diff SQL. ⇒ **#422 vẫn đúng**, và nó đúng *nhờ* dùng
                //     phép đo khác. Diff SQL mà báo "giống hệt" **không** kết luận được "hai bản hành xử như nhau".
                //   📌 Luật: sau khi diff SQL, phải **đếm thêm các mốc trong thân C#** (hằng, guard, `throw`,
                //     `Convert`) rồi mới nói hai bản tương đương.
                // ===== 🔴🔴 #496 CÔNG CỤ MỚI `_audit/diffguard.js` — SO **PHẦN C#**, KHÔNG CHỈ SQL =====
                // Dựng để bịt đúng lỗ hổng #495 nêu: đếm các mốc trong thân hàm (`throw` · `Check*` · hằng `TConst.*`
                //   · `Convert.To*` · `if (` · `.AddDays/Months` · `SaveData/ExecNonQuery`), ghép **cùng hậu tố**
                //   để không lẫn kênh (luật #495).
                // 📊 **86 cặp cùng-kênh · mốc C# GIỐNG HỆT 76 · KHÁC 10.**
                //
                // 🔴 **TỔNG QUÁT HOÁ #422 TỪ 1 LÊN 5 BÁO CÁO**: chữ ký `TConstHang 2/0` + `ifGuard 2/1` chính là
                //   **khối kẹp mốc ngày `HTC_WareHouse` ("2017-12-31") CHỈ có ở bản chính**. Đã mở từng thân hàm
                //   đếm lại, cả năm đều `HTC_WareHouse = 2` ở bản chính và **0** ở bản kho:
                //     · `Ser_InvReportBalanceRpt_New20221011`
                //     · `Ser_InvReportBalanceRpt_SumLocation_New20221011`
                //     · `Ser_InvReportCardStockRpt_New20230623`
                //     · `Ser_InvReportPartMinQuantity_New20181027`   (ca #422 đã biết)
                //     · `Ser_InventoryReport_InOutBalance_New20191112`
                //   ⇒ Với **năm** báo cáo kho này, màn chính và màn kho **xem hai mốc thời gian khác nhau** khi người
                //     dùng xin mốc ≤ 31-12-2017. #422 chỉ mới thấy một; nay là **một họ**.
                //     (#472/#473 đã port hai trong số đó kèm `scope=main|wh`; ba cái còn lại là **nợ có tên**.)
                // 🔴 `Ser_ROWarrantyReportHTMV_Get`: `throw 4/1` · `Convert 8/1` · `ifGuard 13/10`
                //   ⇒ bản kho **thiếu 3 lệnh ném lỗi** so với bản chính — nghĩa là có ba tình huống mà màn chính
                //     chặn còn màn kho **cho đi tiếp**. Chưa đọc từng cái nên **không kết luận hậu quả**; ghi thành nợ.
                // ⚪ Bốn cặp còn lại lệch nhẹ (1 `Check`, 1-2 `ifGuard`, 2 hằng) — xếp hàng đọc tay.
                // ===== ⚠️ #503 MỘT BÁO ĐỘNG GIẢ CỦA `diffguard`, VÀ MỘT BÀI HỌC VỀ CÁCH SỬA CÔNG CỤ =====
                // `Ser_CampaignDealerRpt` bị #496 xếp "lệch `Check 1/0`". Đọc ra: dòng khớp là
                //   `#region //CheckExistRptKPI` — **một chỉ thị vùng, không phải lời gọi**. Bộ lọc chỉ bỏ dòng
                //   bắt đầu bằng `//`, nên dòng `#region` (thụt đầu dòng) vẫn lọt.
                //   Sửa: bỏ luôn `#region`/`#endregion` ⇒ **86 cặp · giống hệt 77 · khác 9** (trước 76/10).
                // 📌 Bài học thao tác (họ #427): sửa regex qua `node -e` trong bash **bị nuốt dấu `\\`** —
                //   ba lần vá liên tiếp đều ra `/^s*#…/` thay vì `/^\\s*#…/`, và lần thứ tư còn **làm hỏng file**
                //   (phải `git checkout` khôi phục). Cách đúng: **ghi bản vá ra FILE rồi chạy**, không nhét regex
                //   qua dòng lệnh. Đã ghi vào sổ.
                // ⚪ Chín cặp còn lại đã có lời giải hoặc đang là nợ có tên:
                //   · **5 cặp** = khối kẹp mốc ngày (#496) — đã port hết ở #472/#473/#498/#499/#500.
                //   · `Ser_ROWarrantyReportHTMV_Get` = thiếu cả tác dụng phụ HMC (#497, nợ có tên).
                //   · `Ser_App_GetStatusList01` `ifGuard 2/1` = lát cắt thời điểm chỉ có ở bản chính (#474, đã port).
                //   · `Rpt_Ser_ReceptionF_SumQtyRecepForTab` `TConstHang 2/0` và `SerStockOutSearch` `0/2`
                //     ⇒ **hai ca CHƯA đọc** — ghi thành nợ, không đoán.
                cSharpGuardSweep = new { sameChannelPairs = 86, guardMarksIdentical = 77, differing = 9,
                    falseAlarmFixed = "Ser_CampaignDealerRpt (#region bi dem nham la loi goi)",
                // ===== 🔴🔴 #504 ĐỌC CA THỨ NHẤT: BẢN KHO **BỎ HẲN NHÁNH RẼ THEO KIỂU BÁO CÁO** =====
                // `Rpt_Ser_ReceptionF_SumQtyRecepForTab` (`Tab/BizCarSv.Tab.Report.cs:26`) — bản CHÍNH rẽ hai nhánh:
                //     `if (StringEqualIgnoreCase(TConst.ReportType.Hour, strReportType))` → `Rpt_Ser_ReceptionF_SumQtyRecepX`
                //     `else`                                                             → `Rpt_Ser_RO_RevenueByReportTypeX(…, TConst.Flag.No)`
                //   Bản `_WH` (`:160`) **không có `if/else`** — nó **luôn** gọi `Rpt_Ser_ReceptionF_SumQtyRecepX`.
                //   ⇒ Người dùng chọn **NGÀY / THÁNG / NĂM** ở màn kho thì vẫn nhận **số liệu theo GIỜ**,
                //     không có cảnh báo nào. Đây là `TConstHang 2/0` mà #496 khoanh — nay đã đọc ra nghĩa.
                // ⚠️ HẰNG ≠ GIÁ TRỊ (đã mở `Const.Main.cs:219`): `Hour="HOUR"` · `DAY="DAY"` · `Month="MONTH"`
                //   · `Year="YEAR"`. Lưu ý **tên hằng không nhất quán** (`DAY` viết hoa cả cụm, ba cái kia Pascal)
                //   — dễ gõ nhầm `ReportType.Day` (không tồn tại) khi port.
                // ⚠️ So khớp bằng `StringEqualIgnoreCase` ⇒ **không phân biệt hoa thường**; truyền "hour" vẫn trúng.
                // #1042-audit: "nợ có tên" cũ ĐÃ TRẢ ở #506 (GET /api/reports/reception-qty-by-period) — bao gồm
                //   đúng luật rẽ nhánh HOUR/DAY/MONTH và chặn thẳng YEAR (nguồn tự rỗng-im-lặng cho nhánh này).
                receptionSumByReportType = new { mainBranchesByReportType = true, whAlwaysUsesHourPath = true,
                    reportTypeValues = new[] { "HOUR", "DAY", "MONTH", "YEAR" },
                    comparisonIsCaseInsensitive = true,
                    portedAt = "GET /api/reports/reception-qty-by-period (#506)" },
                // ===== 🔴 #505 ĐỌC CA CUỐI — VÀ NÓ **KHÔNG PHẢI** LỆCH MAIN↔KHO, MÀ LÀ **KÊNH ĐỐI TÁC TỤT HẬU** =====
                // `diffguard` báo `SerStockOutSearch` vs `SerStockOutSearch_WH` lệch `TConstHang 0/2 · ifGuard 1/3`
                //   — tức bản kho có **NHIỀU** guard hơn bản chính, nghe đã ngược đời.
                // Kiểm đúng cặp cùng kênh (luật #495): bản LIVE của kênh WEB là `SerStockOutSearch_New20180623`,
                //   và nó **CÓ đủ hai guard** `if (StringEqual(strIsGetDetail, TConst.Flag.Active))` (đếm = 2).
                //   Bản **trần** `SerStockOutSearch` chỉ sống qua `TERP.WSCarSv` (**kênh ĐỐI TÁC**) và **thiếu cả hai**.
                //   ⇒ Không phải "bản kho làm thêm" — mà là **bản đối tác chưa được cập nhật**.
                // 🔴 Hai guard đó bọc khối `zzzzClauseSelect_Inv_StockOutDetail` (mặc định `"-- Nothing."`):
                //   chỉ khi `strIsGetDetail = "1"` mới ghép thêm truy vấn **chi tiết tồn/vị trí** (`#tbl_sbb`).
                //   ⇒ Ở kênh đối tác, cờ `IsGetDetail` **không có tác dụng** — hình dạng kết quả cố định.
                //     Đối tác gửi `IsGetDetail=1` mà không nhận được khối chi tiết thì **không có lỗi nào báo về**.
                // 📌 Đây là ca thứ ba cho thấy: mọi con số của `diffguard`/`diffwh` phải đọc kèm câu hỏi
                //   **"hai bên có cùng KÊNH không?"** — #495 nêu, #504 và #505 xác nhận bằng hai ca độc lập.
                // ⇒ **Danh sách 9 cặp lệch của #503 nay đã đọc HẾT**: 5 kẹp mốc ngày (đã port) · 1 tác dụng phụ HMC
                //   (#497, nợ) · 1 lát cắt thời điểm (#474, đã port) · 1 rẽ nhánh kiểu báo cáo (#504, nợ) ·
                //   1 kênh đối tác tụt hậu (ca này). **Không còn cặp nào chưa đọc.**
                stockOutSearchChannelLag = new { webMainHasGuards = true, partnerBareLacksGuards = true,
                    guardControls = "khoi chi tiet ton/vi tri (#tbl_sbb) theo co IsGetDetail",
                    consequence = "Kenh doi tac: co IsGetDetail khong co tac dung, khong bao loi" },
                // ===== 🔴🔴 #509 **RÚT LẠI #497**: KHÔNG HỀ CÓ "TÁC DỤNG PHỤ ĐẨY HMC" TRONG HÀM ĐỌC =====
                // Đi trả nợ #497 (port tầng GHI sang HMC) thì phát hiện **không có gì để port** — vì tuyên bố gốc SAI.
                // 📊 Đếm lại với ranh giới hàm ĐÚNG (mọi chữ ký method, không chỉ `public DataSet`/`public void`):
                //     `Ser_ROWarrantyReportHTMV_Get`        (:21119..21610) → `Sync_Warranty_To_HMC` = **0**
                //     `..._New20191108`                     (:21611..22111) → **0**
                //     `..._New20230417`                     (:22112..22621) → **0**
                //   Tám lần khớp đều nằm trong hàm **HÀNG XÓM** `public UtilHMC.WARTUtilHMC Sync_HMC(` (:22622),
                //   do `Ser_ROWarrantyReport_SendHMC` gọi. ⇒ **Đọc báo cáo KHÔNG đẩy HMC**; việc đẩy nằm ở một
                //   WebMethod GHI riêng, đúng như tên nó. #497 đọc thành "hàm _Get có tác dụng phụ" là **SAI**.
                // 🔴 **NGUYÊN NHÂN GỐC LÀ LỖI CÔNG CỤ, KHÔNG PHẢI LỖI ĐỌC**: `diffguard.js` nhận diện ranh giới hàm
                //   bằng `memberRe` với lớp ký tự kiểu trả về `[A-Za-z0-9_<>,\[\]\s]` — **thiếu dấu chấm**.
                //   Kiểu `UtilHMC.WARTUtilHMC` có dấu chấm ⇒ `Sync_HMC` **không được tính là ranh giới** ⇒ thân nó
                //   bị **nhập vào hàm liền trước**, thổi phồng mọi con số của hàm đó (`throw 4/1` chính là thế).
                //   Sửa: thêm `.` vào lớp ký tự. **Chạy lại toàn bộ**:
                //     trước: 86 cặp · giống hệt 77 · khác 9   →   **sau: 79 cặp · giống hệt 73 · khác 6**
                //   Sáu cặp khác **đều là họ kẹp mốc ngày** đã port ở #472/#473/#498/#499/#500 + lát cắt #474.
                //   ⇒ `Ser_ROWarrantyReportHTMV_Get` **biến mất khỏi danh sách lệch** — bản chính và bản kho
                //     có **cùng 1 lệnh ném lỗi** và **cùng** khối làm giàu DMS Sales (đếm lại: throw 1/1,
                //     `CarVINGetList_Sales` 1/1) ⇒ phát hiện #508 áp cho **cả hai** nhánh, không riêng bản chính.
                // ⚪ **#505 vẫn ĐÚNG** (kiểm lại bằng tay với ranh giới mới): thân `SerStockOutSearch` trần
                //   (`Inventory.StockOut.cs:3789..4021`) có `strIsGetDetail` = **0 lần** ⇒ kênh đối tác thật sự
                //   không có khối chi tiết. Kết luận đứng vững dù tín hiệu sinh ra nó nay đã đổi.
                // 📌 Bài học (họ #453/#478/#481): **một con số sai vì công cụ cắt sai ranh giới sẽ đẻ ra một
                //   kết luận nghiệp vụ sai và một MỤC NỢ MA**. Nợ #497 nay **đóng vì không tồn tại**, không phải
                //   vì đã làm xong. Trước khi ghi nợ theo số của công cụ: **kiểm tay một ca**.
                hmcSideEffectClaimRetracted = new { retracts = "#497",
                    hmcCallsInsideHtmvGetFunctions = 0,
                    actualOwner = "Sync_HMC (:22622) do Ser_ROWarrantyReport_SendHMC goi",
                // ===== #778: trả nợ #695 — cặp SendHMC/_SendHMC_Auto của báo cáo bảo hành =====
                twoMachinesRunDifferentLogic = "#778: WarrantyReport.cs laptop 23124 dong / may 150 23646 dong. Laptop CHI co Ser_ROWarrantyReport_SendHMCX (:9149); may 150 co THEM ...SendHMCX_20260227 (:9659). Va vo boc goi khac nhau: laptop -> SendHMCX, 150 -> SendHMCX_20260227 => THAN THAT khac nhau tuy may, o dung duong day du lieu sang HANG",
                newVersionGuardIsInverted = "#778: ban 150 viet //Neu BCBH da gui HMC thanh cong thi khong cho gui lai roi lai if (!Equal(strHMCApiStatus, HMCApiStatus.Success)) throw => CHAN dung ca can gui (Pending/Fail) va CHO gui lai ca da Success",
                errorPayloadProvesInversion = "#778: chinh khoi alParamsCoupleError ngay tren throw ghi Check.HMCApiStatusListToCheck = {Pending},{Fail} => danh sach hop le tac gia tu khai la P/R, nen dieu kien dung phai la NOT IN {P,R}",
                stageApprovedCoincidence = "#778 AM TINH: ban laptop so strHMCApiStatus != TConst.Stage.Approved — lop hang KHAC, nhung Stage.Approved = A trung y het HMCApiStatus.Success = A => dung y nghiep vu; la bug BAO TRI (doi Stage.Approved la vo cam), khong phai bug hanh vi",
                twoVersionsRequireDifferentInputStatus = "#778: laptop doi CheckExistROWarrantyReport(..., Status.Accepted) con 150 doi Status.Confirmed => cung mot nut gui HMC, may nay doi ACCE may kia doi CONF",
                whichVersionIsDeployedIsUnknown = "#778 NO: chua biet ban nao chay tren moi truong that; port theo ban 150 (moi hon, 150 la may dev chinh) nhung CHUA CHOT",
                    rootCause = "diffguard memberRe thieu dau '.' trong kieu tra ve => nuot ham hang xom",
                    sweepBefore = "86/77/9", sweepAfter = "79/73/6",
                    debtClosedAsNonexistent = true },
                guardDiffListFullyRead = true,
                    dateClampOnlyInMainBranch = 5,
                    missingThrowsInWhBranch = "Ser_ROWarrantyReportHTMV_Get (throw 4 vs 1)" },

                // ===== 🔴🔴 #497 ĐỌC RA NGUYÊN NHÂN: KHÔNG PHẢI "THIẾU GUARD" MÀ LÀ **THIẾU CẢ TÁC DỤNG PHỤ** =====
                // #496 mới thấy chữ ký `throw 4/1` ở `Ser_ROWarrantyReportHTMV_Get` và **cố ý chưa kết luận**.
                //   Nay đọc từng khối: cả **ba** lệnh ném thiếu đều là `TError.ErrCarSv.**Sync_Warranty_To_HMC_Fail**`.
                // 📊 Đếm trong thân hàm: chuỗi `Sync_Warranty_To_HMC` xuất hiện **8 lần ở bản chính · 0 lần ở bản kho**.
                //   ⇒ Bản `_WH` **không hề gọi API đồng bộ sang HMC**, chứ không phải "gọi mà quên bắt lỗi".
                // 🔴 Ý nghĩa thật, và nó nặng hơn cách đọc ban đầu:
                //   · Bản chính là hàm **ĐỌC báo cáo NHƯNG CÓ TÁC DỤNG PHỤ** — nó **đẩy dữ liệu sang HMC** và
                //     **ném lỗi** nếu HMC hỏng (`result == null` · `result.response == null` · ngoại lệ HTTP).
                //     Tên hàm là `..._Get` nhưng **không phải chỉ đọc**.
                //   · Bản kho là hàm **đọc thuần**.
                //   ⇒ Cùng một "báo cáo", mở ở màn chính có thể **ghi ra hệ ngoài và báo lỗi**; mở ở màn kho thì không.
                //     Người dùng không có cách nào biết mình đang ở nhánh nào.
                // ⚠️ Cả hai bản đều LIVE và **cùng do `HTCWSCarSv` gọi** ⇒ đây là **hai WebMethod song song**,
                //   không phải chuyện "kênh web vs kênh kho" như #495.
                // ⚠️ Ngay dưới lệnh ném thứ nhất còn hai dòng **đã bị COMMENT**:
                //   `//CMyDataSet.SetRemark(ref mdsFinal, "ERROR_SYNC_TO_HMC");` và `//…SetWarningParams(…)`
                //   ⇒ trước đây lỗi HMC chỉ **ghi chú vào kết quả**; nay **ném thẳng**. Port dòng ACTIVE: ném.
                // 📌 NỢ ĐÃ KHAI (không bịa): MiniHTC chưa có tầng gọi HMC ⇒ **chưa port tác dụng phụ này**.
                //   Ghi thành cờ để lượt sau không tưởng nhầm là đã xong.
                htmvGetSideEffect = new { mainPushesToHmc = true, whBranchIsReadOnly = true,
                    hmcMentionsMainVsWh = "8 vs 0", throwsAreAllSyncFail = 3,
                    bothLiveFromSameWs = "HTCWSCarSv",
                    olderBehaviourWasRemarkOnly = true,
                    notPortedYet = "MiniHTC chua co tang goi HMC — tac dung phu nay CHUA port" },
                whDiffToolLimits = new { mainChoiceDependsOnChannel = true, sqlOnlyDiffMissesCSharpGuards = true,
                    caseChecked = "Ser_InvReportPartMinQuantity: SQL 9/9 giong het nhung guard kep ngay 2 vs 0" },
                whDifferingTriage = new { macroFreeComparable = 76, identical = 53, needReview = 23,
                    closedByHand = 4, remaining = 18,
                    classifierFoundNothing = true,
                    note = "Con so phan loai la do DOC TAY; bo phan loai tu dong tra 0 va da bi bo qua." },
                macroAwareness = new { differingPairs = 26, pairsUsingMacro = 12, macroFreeCandidates = 14,
                    note = "So dong SQL chi so sanh duoc khi CA HAI phia macro=0." },
                whTwinSweep = new { basesWithWhVariant = 93, comparableBothLive = 88, skippedNoLiveSide = 5,
                    sqlIdentical = 62, differing = 26, differingLineCount = 12,
                    supersedes = "#467 (64/27) va #468 (44/47) — ca hai deu ghep voi ban CHET o mot phia",
                    note = "Khong co chieu tut-hau chung: 4 ca ban KHO lon hon, 4 ca ban CHINH lon hon." },
                proxyVsWebMethodSweep = new { proxyMethods = 728, webMethods = 732, matchedByName = 728,
                    signatureMismatches = 0 },
                versionSuffixSweep = new { versionSuffixedFunctions = 264, reachable = 171, dead = 93,
                    citedByMiniHtc = 36, citedAndDead = 3, citedDeadAlreadyFlagged = 3, openIssues = 0 },
                sourceTreeDelta = new { laptop = "V20.2023.Release.V2", may150 = "V20.2023.Release",
                    wsEntryPointsLaptop = 830, wsEntryPoints150 = 831,
                    onlyOn150 = new[] { "HCC_NoShow_CreateOS" },
                    // ✅ #456 ĐÃ TRẢ XONG NỢ "đối chiếu toàn bộ delta hai cây" (mở ở #453):
                    //   **1766 file laptop · 1797 file 150 · 1828 đường dẫn chung**.
                    //   · **0 file chỉ có ở laptop** ⇒ laptop ⊂ 150.
                    //   · **31 file chỉ có ở 150** = trọn project job `Refs/Jobs/DMS.Service.Job.OSHCC` (đã port #269/#272).
                    //   · File chung LỆCH NỘI DUNG (bỏ SDK bên thứ ba `Reader2100DemoSDK`): `WSCarSv.asmx.cs` ·
                    //     `BizCarSv.Common.cs` · `.Tab.cs` · `.WarrantyReport.cs` · `.ZTemp.cs` · `HCCIntergration/*` ·
                    //     `Error.CarSv.cs` — đều đã soi: `SendHMCX_20260227` (#302), wiring `HCC_Appointment_AddOSX`
                    //     (#270), danh sách chặn đăng nhập (#318 → **sửa ở #455**).
                    filesLaptop = 1766, files150 = 1797, sharedPaths = 1828,
                    onlyOnLaptop = 0, onlyOn150Files = 31,
                    deltaAuditClosed = true,
                    note = "Laptop ⊂ 150. Delta = trọn project job OSHCC + 10 file lệch nội dung, đã soi hết." },
                deadSuffixReachNote = "Reachability thật (BFS từ 782 điểm vào WebMethod): 1217/1580 hàm biz khả "
                    + "đạt ⇒ 363 hàm (23%) là code chết. Trong 60 hàm hậu tố xxx: 4 khả đạt, 56 chết. "
                    + "Blt_SerStockInStatusUpdate — từng được #450 dẫn như 'hàm sống' — thực ra KHÔNG khả đạt; "
                    + "dẫn chứng đó đã rút, kết luận giữ nguyên.",
                deadSuffixSweep = new { xxxFunctions = 60, stillCalled = 10, calledFromLiveCaller = 4 },
                deadSuffixSweepNote = "Quét lại bằng script (mẫu nhận diện thành viên ĐẦY ĐỦ): 60 hàm hậu tố xxx, "
                    + "10 còn được gọi, 4 được gọi từ hàm KHÔNG mang xxx — CheckExistStockInxxx, UpdateStockInStatusxxx, "
                    + "CheckExistStockInNoxxx, CheckExistPartInstancexxx. Hậu tố xxx là Ý ĐỊNH, không phải sự thật "
                    + "về liveness. (#450 đính chính số liệu của #449: bản đo cũ liệt kê tay 4 kiểu trả về nên bỏ sót.)",
                deadTwinNote = "Còn một bản CHẾT MyCheck_DateTime_Cavityxxx (:23078) chỉ có HAI nhánh chồng giờ "
                    + "⇒ bỏ sót ca 'khoảng mới bao trùm khoảng cũ'. Hai bản LIVE đều có ĐỦ BA nhánh (đếm chuỗi "
                    + "concat(t.AppDateTimeFrom = 3 ở cả hai) ⇒ lỗ hổng đó thuộc về bản cũ đã bỏ.",
                stringCompareNote = "Nguồn so CHUỖI concat(cột ngày, ' ', cột giờ) — hai cột VĂN BẢN; chỉ đúng khi "
                    + "cùng định dạng và đệm 0, lệch định dạng là hỏng câm.",
            });
        }).RequireAuthorization();


        app.MapPost("/api/appointments/{id}/status", async (long id, AppointmentStatusDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var a = await db.ServiceAppointments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (a is null) return Results.NotFound(new { id });
            var s = (dto.Status ?? "").Trim();
            if (!appointmentStatusSourceCodes.ContainsKey(s))
                return Results.BadRequest(new { error = $"Trạng thái hợp lệ: {string.Join(", ", appointmentStatusSourceCodes.Keys)}" });
            // Chỉ cho đi theo bảng chuyển tiếp — port cũ cho nhảy tự do giữa mọi trạng thái.
            if (!appointmentTransitions.TryGetValue(a.AppStatus, out var allowedNext) || !allowedNext.Contains(s))
                return Results.BadRequest(new { error = $"Không thể chuyển từ '{a.AppStatus}' sang '{s}'. Cho phép: {string.Join(", ", allowedNext ?? Array.Empty<string>())}" });
            a.AppStatus = s; a.LogLUDateTime = DateTime.Now; a.LogLUBy = user.Identity?.Name ?? "system"; await db.SaveChangesAsync();   // nguồn ghi AppStatus + LogLUDateTime/LogLUBy
            return Results.Ok(new { a.Id, a.AppStatus, name = appointmentStatusSourceCodes[s] });
        }).RequireAuthorization();


        // ===== 🔴 #431 BẢNG KHOANG THEO NGÀY — bổ sung bốn luật hiển thị của `FrmShowCavityStatus` =====
        // Nguồn: `Views/Appointment/FrmShowCavityStatus.cs` (262 dòng) — vẽ biểu đồ Gantt từ
        //   `Ser_AppROGet(…)` + `Ser_CavityGet("","","","","","1","")` (tham số thứ 6 = **chỉ khoang đang dùng**).
        // Bản port trước chỉ liệt kê lịch hẹn theo khoang; bốn luật sau **nằm ở phần VẼ**, dễ bị bỏ khi port API:
        //
        // 🔴 1. **KHUNG GIỜ CỐ ĐỊNH 06:00 → 19:00** của ngày đang xem:
        //      `ganttChart.FromDate = new DateTime(y, m, d, **6**, 0, 0)` · `ToDate = … **19**, 0, 0`
        //    ⇒ Lịch hẹn **ngoài khung này vẫn tồn tại nhưng KHÔNG hiện trên biểu đồ**. Người điều phối nhìn
        //      bảng thấy khoang trống, thực tế đã có hẹn lúc 5h30 hoặc 20h. Đây là **ẩn dữ liệu khi VẼ**,
        //      không phải bộ lọc dữ liệu — nên không ai thấy nó trong câu truy vấn.
        // 🔴 2. **MÀU THEO LOẠI HẸN** (`AppTypeCode`) — chính là thứ làm bảng này có ích:
        //      `BDDK` → cam nhạt (248,203,173) · `SCC` → xám (201,201,201) · `SCDS` → xanh (0,176,240)
        //      · `SCK` → vàng (255,255,0) · **còn lại** → xanh lá.
        // 🔴 3. **`AppStatus == "2"` (đã xác nhận) ⇒ ĐÁNH DẤU SAO** trên thanh. Bản port cũ dùng tiêu chí
        //    khác hẳn (`Status != "Cancelled"`) ⇒ mất phân biệt "đã xác nhận" với "mới đặt".
        //    (Mã trạng thái là **CHỮ SỐ 1..4** — xem ghi chú #285 ngay phía trên.)
        // 🔴 4. Dòng có `AppDateTimeFrom` hoặc `AppDateTime` **rỗng** bị `continue` — **bỏ qua LẶNG LẼ**,
        //    không đếm, không cảnh báo. Nay trả `skippedNoTime`.
        //
        // 📌 **KẾT QUẢ ÂM TÍNH đáng ghi**: form này parse ngày bằng
        //   `DateTime.ParseExact(x, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)` — **đúng cách**,
        //   ngược hẳn với `DateTime.Now.ToString()` phụ thuộc văn hoá ở #421. Cùng một cây nguồn, hai lối làm.
        // ⚠️ Lịch hẹn **chưa gán khoang** (`CavityID` rỗng) không bao giờ lên bảng — cả nguồn lẫn bản port.
        // ===== 🔴 #446 CUỘC HẸN NÀY ĐÃ CÓ BÁO GIÁ CHƯA (`Ser_RO_Get_ByAppId`) =====
        // TRACE: `FrmQuotationApp.btnCreateRO_Click` (`:2612`) → `AppointmentService.Ser_RO_Get_ByAppId`
        //   (`:508`) → biz (`BizCarSv.Appointment.cs:2086`). Kết quả quyết định nhãn nút:
        //   có báo giá ⇒ **"Xem báo giá"**, chưa có ⇒ **"Tạo báo giá"**.
        //
        // 🔴 **CHỌN BÁO GIÁ BẰNG BIẾN, KHÔNG SẮP XẾP**:
        //     `declare @ROID int`
        //     `select @ROID = ro0.ROID from ser_RO ro0 where exists ( … )`
        //   Không `TOP`, không `ORDER BY` ⇒ nếu **một cuộc hẹn có nhiều lệnh sửa**, `@ROID` nhận **một cái BẤT KỲ**
        //   (cái cuối cùng máy quét trúng). Cùng họ với lỗi `TOP` thiếu `ORDER BY` ở #415, nhưng ở đây nó quyết định
        //   **người dùng được mở báo giá NÀO**. 📌 MiniHTC sắp theo `Id` và trả `candidateCount` để thấy khi có nhiều.
        //
        // 🔴 **NHÁNH "KHÔNG CÓ" TRẢ VỀ BẢNG SAI LƯỢC ĐỒ**: `else BEGIN select 1 where (1 = 0) END`
        //   ⇒ một bảng **rỗng nhưng chỉ có một cột vô danh**, rồi biz vẫn **đặt tên nó là `Ser_RO`**.
        //   Client nhận một bảng tên đúng, **lược đồ sai**. Và vì có guard `if (dsGetData.Tables.Count > 1)`,
        //   hai bảng `Ser_Service`/`Ser_Part` **không tồn tại** trong trường hợp này ⇒ `ds.Tables["Ser_Part"]`
        //   trả **null**, được gán thẳng vào `frm.dtSerAppParts` — null lan âm thầm sang màn báo giá.
        //
        // 🔴 **NGUỒN DÒNG ĐỔI THEO NHÁNH**: trong `btnCreateRO_Click`, khi đã có báo giá và `bRoFirst == false`,
        //   nguồn **ghi đè** `frm.dtSerAppParts`/`Services` bằng các bảng lấy từ **LỆNH SỬA**, thay cho bảng lấy từ
        //   **CUỘC HẸN** gán ngay phía trên. ⇒ Cùng một màn, dòng công/phụ tùng hiển thị có thể đến từ **hai nguồn
        //   khác nhau** tuỳ đã có báo giá hay chưa. Đọc lướt sẽ tưởng luôn lấy từ cuộc hẹn.
        //
        // ⚠️ Chuỗi fallback tên/địa chỉ người liên hệ, đáng chú ý vì **địa chỉ đi theo cái TÊN**:
        //   `isnull(ro.CusName, isnull(cus.ContName, cus.CusName)) CusName` và
        //   `case when ro.CusName is not null then ro.**CusAddress** when cus.ContName is not null then cus.**ContAddress**`
        //   `     else cus.Address end` — điều kiện xét **cột TÊN** để chọn **cột ĐỊA CHỈ**.
        app.MapGet("/api/appointments/{appNo}/quotation", async (string appNo, AppDbContext db, ITenantContext t) =>
        {
            var app = await db.ServiceAppointments
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppNo == appNo);
            if (app is null) return Results.NotFound(new { appNo });

            var candidates = await db.RepairOrders
                .Where(r => r.OrgId == t.OrgId && r.AppId == db.ServiceAppointments.Where(a => a.OrgId == t.OrgId && a.AppNo == appNo).Select(a => (long?)a.Id).FirstOrDefault())
                .OrderBy(r => r.Id).ToListAsync();

            if (candidates.Count == 0)
                return Results.Ok(new
                {
                    appNo, hasQuotation = false, buttonLabel = "Tạo báo giá",
                    candidateCount = 0,
                    emptyShapeNote = "Nguồn trả `select 1 where (1=0)` cho trường hợp này ⇒ một bảng RỖNG chỉ có "
                        + "MỘT CỘT VÔ DANH nhưng vẫn được đặt tên Ser_RO (lược đồ sai), và hai bảng Ser_Service/"
                        + "Ser_Part KHÔNG tồn tại ⇒ ds.Tables[\"Ser_Part\"] trả null, lan âm thầm sang màn báo giá.",
                });

            var ro = candidates[0];
            return Results.Ok(new
            {
                appNo, hasQuotation = true, buttonLabel = "Xem báo giá",
                candidateCount = candidates.Count,
                ro.Id, ro.RONo, ro.Status, ro.CusRequest, ro.CarStatus, ro.Assistant, ro.Km,
                ro.CusID, ro.CarID, ro.DealerCode,
                // ===== ✅ #447 QUÉT TRỌN BIZ (luật #441): mẫu "chọn một dòng vào biến" dùng **33 lần, 0 lần có
                //        tiêu chí chọn** =====
                // Duyệt mọi `select @X = …` trong SQL nguồn, bỏ các `@@Identity`/`SCOPE_IDENTITY()` (đó là lấy khoá
                // vừa sinh, không phải chọn dòng):
                //     **33 chỗ · 0 chỗ có `ORDER BY` hoặc `TOP` · 22/33 lọc bằng mệnh đề ĐỘNG (`zzzzClauseWhere…`)**.
                // ⚠️ **Không kết luận cả 33 đều sai**: khi `WHERE` khoá vào một cột duy nhất (số RO, số phiếu) thì
                //   "lấy dòng bất kỳ" vẫn ra đúng. Điều đo được là: **tính đúng đắn phụ thuộc HOÀN TOÀN vào việc
                //   mệnh đề lọc có duy nhất hay không — và không chỗ nào tự bảo đảm điều đó.**
                //   22 chỗ lọc bằng mệnh đề **dựng động lúc chạy** ⇒ tính duy nhất **không thể biết khi đọc code**.
                // 📌 Ở #446 thì mệnh đề là `ro.AppId` — **không** phải khoá duy nhất (một cuộc hẹn có thể có nhiều
                //   lệnh sửa) ⇒ đây là chỗ mẫu này **thật sự nguy hiểm**, và là lý do endpoint trả `candidateCount`.
                scalarPickSweep = new { sites = 33, withOrderByOrTop = 0, filteredByDynamicClause = 22 },
                scalarPickSweepNote = "Quét toàn TERP.BizCarSv: mẫu `select @X = …` (bỏ @@Identity/SCOPE_IDENTITY) "
                    + "dùng 33 lần, KHÔNG lần nào kèm ORDER BY hay TOP; 22/33 lọc bằng mệnh đề dựng ĐỘNG lúc chạy. "
                    + "Không phải cả 33 đều sai — nhưng tính đúng đắn phụ thuộc hoàn toàn vào việc mệnh đề lọc có "
                    + "duy nhất hay không, và không chỗ nào tự bảo đảm điều đó.",
                arbitraryPickNote = candidates.Count > 1
                    ? $"Cuộc hẹn này có {candidates.Count} lệnh sửa. NGUỒN chọn bằng `select @ROID = ro0.ROID … "
                      + "where exists(…)` KHÔNG có TOP/ORDER BY ⇒ lấy một cái BẤT KỲ; người dùng có thể được mở "
                      + "báo giá khác nhau giữa hai lần bấm. MiniHTC sắp theo Id cho ổn định."
                    : null,
                lineSourceSwitchNote = "Trong nguồn, khi ĐÃ có báo giá và bRoFirst = false, các bảng dòng công/phụ "
                    + "tùng bị GHI ĐÈ bằng dữ liệu lấy từ LỆNH SỬA thay cho dữ liệu lấy từ CUỘC HẸN gán ngay phía "
                    + "trên ⇒ cùng một màn, dòng hiển thị đến từ hai nguồn khác nhau tuỳ đã có báo giá hay chưa.",
                contactFallbackNote = "Tên người liên hệ: isnull(ro.CusName, isnull(cus.ContName, cus.CusName)). "
                    + "Địa chỉ chọn theo ĐIỀU KIỆN TRÊN CỘT TÊN (when ro.CusName is not null then ro.CusAddress …) "
                    + "⇒ địa chỉ đi theo nguồn của cái TÊN, không tự xét cột địa chỉ.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/appointments/cavity-board", async (AppDbContext db, ITenantContext t,
            DateTime? date, int? fromHour, int? toHour) =>
        {
            var d0 = (date ?? DateTime.Today).Date; var d1 = d0.AddDays(1);
            // Khung giờ vẽ của nguồn: 6h → 19h. Cho phép nới bằng tham số, mặc định giữ đúng nguồn.
            var h0 = fromHour ?? 6; var h1 = toHour ?? 19;
            var winFrom = d0.AddHours(h0); var winTo = d0.AddHours(h1);

            var cavities = await db.Cavities.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1")
                .OrderBy(c => c.CavityName).Select(c => new { c.CavityName, c.CavityNo }).ToListAsync();   // Cavity dung CavityNo

            var raw = await db.ServiceAppointments.Where(x => x.OrgId == t.OrgId && x.CavityID != null
                    && x.AppStatus != "4" && x.AppFrom >= d0 && x.AppFrom < d1)
                .OrderBy(x => x.AppFrom).AsNoTracking().ToListAsync();

            // Nguồn: dòng thiếu giờ bắt đầu/kết thúc bị `continue` — bỏ qua lặng lẽ. Nay ĐẾM ra.
            var skippedNoTime = raw.Count(x => x.AppFrom == default || x.AppTo == default);
            var valid = raw.Where(x => x.AppFrom != default && x.AppTo != default).ToList();

            static string ColorOf(string? code) => code switch
            {
                "BDDK" => "#F8CBAD",   // 248,203,173
                "SCC" => "#C9C9C9",    // 201,201,201
                "SCDS" => "#00B0F0",   // 0,176,240
                "SCK" => "#FFFF00",    // 255,255,0
                _ => "#008000",        // Color.Green
            };

            var shaped = valid.Select(x => new
            {
                x.CavityID, x.AppNo, x.PlateNo, x.CusName, x.ModelName, x.AppStatus,
                appTypeCode = x.AppTypeCode,
                color = ColorOf(x.AppTypeCode),
                // AppStatus "2" = ĐÃ XÁC NHẬN ⇒ nguồn vẽ dấu sao trên thanh.
                markStar = x.AppStatus == "2",
                appFrom = x.AppFrom.ToString("HH:mm"), appTo = x.AppTo.ToString("HH:mm"),
                // Nằm ngoài khung vẽ 6h-19h ⇒ nguồn KHÔNG hiển thị.
                outsideChartWindow = x.AppFrom < winFrom || x.AppTo > winTo,
            }).ToList();

            var outsideCount = shaped.Count(a => a.outsideChartWindow);
            var board = cavities.Select(cv => new
            {
                cavityID = cv.CavityNo, cavityName = cv.CavityName, cavityNo = cv.CavityNo,
                appointments = shaped.Where(a => a.CavityID == cv.CavityNo).ToList(),   // #399 nối theo mã khoang
            }).ToList();

            return Results.Ok(new
            {
                date = d0.ToString("yyyy-MM-dd"),
                chartWindow = new { from = winFrom.ToString("HH:mm"), to = winTo.ToString("HH:mm") },
                totalCavity = cavities.Count, totalApp = shaped.Count,
                outsideChartWindowCount = outsideCount,
                outsideChartWindowNote = outsideCount > 0
                    ? "Có lịch hẹn nằm NGOÀI khung vẽ 06:00-19:00 của nguồn ⇒ trên WinForm chúng KHÔNG hiện, "
                      + "khoang trông như đang trống. Đây là ẩn dữ liệu lúc VẼ, không phải bộ lọc truy vấn."
                    : null,
                skippedNoTime,
                skippedNoTimeNote = skippedNoTime > 0
                    ? "Nguồn `continue` bỏ qua dòng thiếu giờ bắt đầu/kết thúc — lặng lẽ, không đếm, không cảnh báo."
                    : null,
                colorLegend = new
                {
                    BDDK = "#F8CBAD", SCC = "#C9C9C9", SCDS = "#00B0F0", SCK = "#FFFF00", other = "#008000",
                },
                markStarNote = "Nguồn đánh dấu SAO khi AppStatus = \"2\" (đã xác nhận). Bản port trước chỉ lọc "
                    + "Status != Cancelled ⇒ mất phân biệt 'đã xác nhận' với 'mới đặt'.",
                parseExactNote = "KẾT QUẢ ÂM TÍNH: form này parse ngày bằng ParseExact(..., InvariantCulture) — "
                    + "ĐÚNG cách, ngược hẳn DateTime.Now.ToString() phụ thuộc văn hoá ở #421. Cùng cây nguồn, hai lối làm.",
                unassignedNote = "Lịch hẹn CHƯA gán khoang không bao giờ lên bảng — cả nguồn lẫn bản port.",
                board,
            });
        }).RequireAuthorization();


        // ===== Công nợ bảo hiểm + thu tiền (InsDebit — port 1:1 FrmInsDebitSearch/FrmInsPaymentCreate, TCMotor) =====
        app.MapGet("/api/insdebits", async (AppDbContext db, ITenantContext t, string? q, string? status, bool? isDebit) =>
        {
            var query = db.InsDebits.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.DebitNo.Contains(q!) || (x.InsName != null && x.InsName.Contains(q!)) || (x.InsNo != null && x.InsNo.Contains(q!)) || (x.RONo != null && x.RONo.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(status)) query = query.Where(x => x.Status == status);
            // #1684 §12 — cung guard chkIsDebit voi FrmCusDebitSearch (xem chu thich tren /api/cusdebits).
            if (isDebit == true) query = query.Where(x => x.DebitAmount - x.PaidAmount > 0);
            var items = await query.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.DebitNo, x.InsNo, x.InsName, x.RONo, x.DebitAmount, x.PaidAmount, balance = x.DebitAmount - x.PaidAmount, x.Status, x.Note,
                debitDate = x.DebitDate.HasValue ? x.DebitDate.Value.ToString("yyyy-MM-dd") : "", x.CreatedAt   // #1273 §12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, totalDebit = items.Sum(i => i.DebitAmount), totalPaid = items.Sum(i => i.PaidAmount), totalBalance = items.Sum(i => i.balance), items });
        }).RequireAuthorization();


        // Tạo công nợ bảo hiểm (hãng BH nợ tiền bồi thường theo RO). DebitAmount > 0.
        app.MapPost("/api/insdebits", async (InsDebitDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.DebitAmount <= 0) return Results.BadRequest(new { error = "Số tiền công nợ phải lớn hơn 0." });
            var no = "ID" + DateTime.Now.ToString("yyMMddHHmmss");
            var r = new InsDebit { OrgId = t.OrgId, DebitNo = no, InsNo = dto.InsNo, InsName = dto.InsName, RONo = dto.RONo, DebitAmount = dto.DebitAmount, PaidAmount = 0, DebitDate = dto.DebitDate ?? DateTime.Now, Note = dto.Note, Status = "Open" };
            db.InsDebits.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.DebitNo });
        }).RequireAuthorization();


        app.MapGet("/api/insdebits/{no}/payments", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.InsDebits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DebitNo == no);
            if (h is null) return Results.NotFound(new { no });
            var pays = await db.InsDebitPayments.Where(p => p.OrgId == t.OrgId && p.InsDebitId == h.Id).OrderBy(p => p.Id)
                .Select(p => new { p.PaymentAmount, p.Note, p.PaymentNo, p.DealerCode, p.PayPersonName, p.PayPersonIDCardNo, p.CreatedAt, payDate = p.PayDate.HasValue ? p.PayDate.Value.ToString("yyyy-MM-dd") : "" }).ToListAsync();   // #1408 §12
            return Results.Ok(new { h.DebitNo, h.DebitAmount, h.PaidAmount, balance = h.DebitAmount - h.PaidAmount, h.Status, count = pays.Count, payments = pays });
        }).RequireAuthorization();


        // Thu tiền công nợ bảo hiểm (không vượt số dư; đủ tiền -> Paid).
        app.MapPost("/api/insdebits/{no}/payments", async (string no, InsDebitPaymentDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.InsDebits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DebitNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (dto.PaymentAmount <= 0) return Results.BadRequest(new { error = "Số tiền thu phải lớn hơn 0." });
            // ===== 🔴 #570 SỬA CHÚ THÍCH SAI Ở TRÊN — ĐỌC TRỌN `checkPaymentFieldEmpty` (`Debit.cs`) =====
            // Chú thích cũ ghi *"người nộp + CMND/CCCD ... đều BẮT BUỘC"* — **sai**. Trong thân hàm check,
            //   **cả hai** guard đó nằm trong một khối `/* … */` **bị comment**:
            //     `/*  if (IsEmpty(strPayPersonName)) throw … Ser_CusDebit_PayPersonEmpty;`
            //     `    if (IsEmpty(strPayPersonIDCardNo)) throw … Ser_CusDebit_PayPersonIDEmpty;  */`
            //   ⇒ Nguồn hiện chỉ bắt buộc **ba** thứ: `DealerCode` · `PaymentAmount` · `PayDate`.
            //   Hai tham số kia **vẫn nằm trong chữ ký hàm** nên đọc chữ ký sẽ tưởng còn kiểm.
            //   📌 MiniHTC **giữ** chặt hơn nguồn (vẫn bắt buộc) vì phiếu thu tiền mặt cần danh tính người nộp —
            //     nhưng nay nói **đúng** rằng đó là **lựa chọn của port**, không phải guard của nguồn.
            // 🔴 **GUARD SỐ TIỀN CỦA NGUỒN KHÔNG BAO GIỜ CHẠY ĐÚNG**:
            //     `if (!double.TryParse(strPaymentAmount, out result) && !double.IsPositiveInfinity(float.Parse(strPaymentAmount)))`
            //   · Chuỗi **hợp lệ** ⇒ `TryParse` true ⇒ vế đầu **false** ⇒ bỏ qua kiểm ⇒ số **âm** vẫn lọt.
            //   · Chuỗi **không phải số** ⇒ vế đầu true ⇒ chạy tiếp `float.Parse(...)` ⇒ **ném `FormatException` thô**,
            //     **không** phải mã lỗi nghiệp vụ `Ser_CusDebit_ReceptAmountNotNumber` mà dòng này định ném.
            //   ⇒ Mã lỗi "số tiền không phải số" **không bao giờ tới tay người dùng**. Port kiểm số âm/không phải số tử tế.
            // ⚠️ `//, strCusID` — lời gọi có comment **đúng tham số này**, và hàm check cũng **không còn** tham số đó.
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Chưa nhập mã đại lý." });
            if (string.IsNullOrWhiteSpace(dto.PayPersonName)) return Results.BadRequest(new { error = "Chưa nhập tên người nộp tiền." });
            if (string.IsNullOrWhiteSpace(dto.PayPersonIDCardNo)) return Results.BadRequest(new { error = "Chưa nhập số CMND/CCCD người nộp tiền." });
            if (dto.PayDate is null) return Results.BadRequest(new { error = "Chưa nhập ngày thu tiền." });
            var balance = h.DebitAmount - h.PaidAmount;
            if (dto.PaymentAmount > balance) return Results.BadRequest(new { error = $"Số tiền thu vượt số dư công nợ ({balance})." });
            db.InsDebitPayments.Add(new InsDebitPayment { OrgId = t.OrgId, InsDebitId = h.Id, PaymentAmount = dto.PaymentAmount, PayDate = dto.PayDate ?? DateTime.Now, Note = dto.Note,
                PaymentNo = "PM" + DateTime.Now.ToString("yyMMddHHmmss"), DealerCode = dto.DealerCode, PayPersonName = dto.PayPersonName, PayPersonIDCardNo = dto.PayPersonIDCardNo });
            h.PaidAmount += dto.PaymentAmount;
            if (h.PaidAmount >= h.DebitAmount) h.Status = "Paid";
            await db.SaveChangesAsync();
            return Results.Ok(new { h.DebitNo, paidAmount = h.PaidAmount, balance = h.DebitAmount - h.PaidAmount, status = h.Status });
        }).RequireAuthorization();


        // ===== Công nợ nhà cung cấp phụ tùng + thu tiền (SupplierDebit — port 1:1 FrmSuplierDebitCreate/FrmSupplierDebitSearch/FrmSupplierPaymentCreate, TCMotor DMSCarSv/Debit) =====
        app.MapGet("/api/supplierdebits", async (AppDbContext db, ITenantContext t, string? supplier, string? supplierName, string? status, bool? isDebit) =>
        {
            var query = db.SupplierDebits.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(supplier)) query = query.Where(x => x.SupplierCode == supplier);
            if (!string.IsNullOrWhiteSpace(status)) query = query.Where(x => x.Status == status);
            // #1684 §12 — cung guard chkIsDebit voi FrmCusDebitSearch (xem chu thich o /api/cusdebits).
            if (isDebit == true) query = query.Where(x => x.DebitAmount - x.PaidAmount > 0);
            var rows = await query.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            // #1684 §12 FrmSupplierDebitSearch loc theo txtSupplierName.Text (TEN NCC), khong theo ma —
            // SupplierDebit chi luu SupplierCode => join sang danh muc SerMstSuppliers lay SupplierName.
            var codes = rows.Select(x => x.SupplierCode).Distinct().ToList();
            var names = await db.SerMstSuppliers.Where(x => x.OrgId == t.OrgId && codes.Contains(x.SupplierCode))
                .ToDictionaryAsync(x => x.SupplierCode, x => x.SupplierName);
            var items = rows.Select(x => new
            {
                x.Id, x.SupplierCode, supplierName = names.TryGetValue(x.SupplierCode, out var sn) ? sn : null, x.StockInNo, x.DebitAmount, x.PaidAmount, balance = x.DebitAmount - x.PaidAmount, x.Status, x.Note,
                debitDate = x.DebitDate.HasValue ? x.DebitDate.Value.ToString("yyyy-MM-dd") : "", x.CreatedAt   // #1273 §12
            }).ToList();
            if (!string.IsNullOrWhiteSpace(supplierName))
                items = items.Where(x => x.supplierName != null && x.supplierName.Contains(supplierName!, StringComparison.OrdinalIgnoreCase)).ToList();
            return Results.Ok(new { count = items.Count, totalDebit = items.Sum(i => i.DebitAmount), totalPaid = items.Sum(i => i.PaidAmount), totalBalance = items.Sum(i => i.balance), items });
        }).RequireAuthorization();


        // Tạo/cộng dồn nợ NCC theo (SupplierCode, StockInNo) — khớp Check_HaveDebit_01 WinForm gốc.
        app.MapPost("/api/supplierdebits", async (SupplierDebitDto dto, AppDbContext db, ITenantContext t) =>
        {
            var supplier = (dto.SupplierCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(supplier)) return Results.BadRequest(new { error = "Chưa chọn nhà cung cấp." });
            if (dto.DebitAmount <= 0) return Results.BadRequest(new { error = "Số tiền nợ phải lớn hơn 0." });
            if (dto.DebitDate is null) return Results.BadRequest(new { error = "Chưa nhập ngày trả nợ." });
            var stockIn = (dto.StockInNo ?? "").Trim();
            // audit 2026-09-03: CheckDebitAmount() gốc chặn số tiền nợ > dDefaultDebitAmount (số tiền phải trả = tổng phiếu nhập) — port trước thiếu guard này.
            if (!string.IsNullOrWhiteSpace(stockIn))
            {
                var stockInTotal = await (from h in db.PartStockIns.Where(x => x.OrgId == t.OrgId && x.StockInNo == stockIn) join l in db.PartStockInLines on h.Id equals l.StockInId select (decimal?)l.AfterTax).SumAsync();   // #378 tổng sau thuế các dòng (bản chuẩn không lưu TotalAmount)
                if (stockInTotal is not null)
                {
                    var already = await db.SupplierDebits.Where(x => x.OrgId == t.OrgId && x.SupplierCode == supplier && x.StockInNo == stockIn).Select(x => x.DebitAmount).FirstOrDefaultAsync();
                    if (already + dto.DebitAmount > stockInTotal.Value)
                        return Results.BadRequest(new { error = $"Số tiền nợ vượt quá số tiền phải trả ({stockInTotal.Value})." });
                }
            }
            var row = await db.SupplierDebits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SupplierCode == supplier && x.StockInNo == stockIn);
            var isNew = row is null;
            if (isNew) { row = new SupplierDebit { OrgId = t.OrgId, SupplierCode = supplier, StockInNo = stockIn, Status = "Open" }; db.SupplierDebits.Add(row); }
            row!.DebitAmount += dto.DebitAmount; row.DebitDate = dto.DebitDate; row.Note = dto.Note;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.SupplierCode, row.StockInNo, row.DebitAmount, isNew });
        }).RequireAuthorization();


        app.MapDelete("/api/supplierdebits/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.SupplierDebits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            db.SupplierDebits.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id });
        }).RequireAuthorization();


        app.MapGet("/api/supplierdebits/{id:long}/payments", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.SupplierDebits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            var pays = await db.SupplierDebitPayments.Where(p => p.OrgId == t.OrgId && p.SupplierDebitId == h.Id).OrderBy(p => p.Id)
                .Select(p => new { p.PaymentAmount, p.Note, p.PaymentNo, p.DealerCode, p.PayPersonName, p.PayPersonIDCardNo, p.CreatedAt, payDate = p.PayDate.HasValue ? p.PayDate.Value.ToString("yyyy-MM-dd") : "" }).ToListAsync();   // #1408 §12
            return Results.Ok(new { h.Id, h.SupplierCode, h.StockInNo, h.DebitAmount, h.PaidAmount, balance = h.DebitAmount - h.PaidAmount, h.Status, count = pays.Count, payments = pays });   // #1410 §12
        }).RequireAuthorization();


        // Thanh toán nợ NCC (không vượt số dư; đủ tiền -> Paid).
        app.MapPost("/api/supplierdebits/{id:long}/payments", async (long id, SupplierDebitPaymentDto dto, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.SupplierDebits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            if (dto.PaymentAmount <= 0) return Results.BadRequest(new { error = "Số tiền trả phải lớn hơn 0." });
            // ===== 🔴 #570 SỬA CHÚ THÍCH SAI Ở TRÊN — ĐỌC TRỌN `checkPaymentFieldEmpty` (`Debit.cs`) =====
            // Chú thích cũ ghi *"người nộp + CMND/CCCD ... đều BẮT BUỘC"* — **sai**. Trong thân hàm check,
            //   **cả hai** guard đó nằm trong một khối `/* … */` **bị comment**:
            //     `/*  if (IsEmpty(strPayPersonName)) throw … Ser_CusDebit_PayPersonEmpty;`
            //     `    if (IsEmpty(strPayPersonIDCardNo)) throw … Ser_CusDebit_PayPersonIDEmpty;  */`
            //   ⇒ Nguồn hiện chỉ bắt buộc **ba** thứ: `DealerCode` · `PaymentAmount` · `PayDate`.
            //   Hai tham số kia **vẫn nằm trong chữ ký hàm** nên đọc chữ ký sẽ tưởng còn kiểm.
            //   📌 MiniHTC **giữ** chặt hơn nguồn (vẫn bắt buộc) vì phiếu thu tiền mặt cần danh tính người nộp —
            //     nhưng nay nói **đúng** rằng đó là **lựa chọn của port**, không phải guard của nguồn.
            // 🔴 **GUARD SỐ TIỀN CỦA NGUỒN KHÔNG BAO GIỜ CHẠY ĐÚNG**:
            //     `if (!double.TryParse(strPaymentAmount, out result) && !double.IsPositiveInfinity(float.Parse(strPaymentAmount)))`
            //   · Chuỗi **hợp lệ** ⇒ `TryParse` true ⇒ vế đầu **false** ⇒ bỏ qua kiểm ⇒ số **âm** vẫn lọt.
            //   · Chuỗi **không phải số** ⇒ vế đầu true ⇒ chạy tiếp `float.Parse(...)` ⇒ **ném `FormatException` thô**,
            //     **không** phải mã lỗi nghiệp vụ `Ser_CusDebit_ReceptAmountNotNumber` mà dòng này định ném.
            //   ⇒ Mã lỗi "số tiền không phải số" **không bao giờ tới tay người dùng**. Port kiểm số âm/không phải số tử tế.
            // ⚠️ `//, strCusID` — lời gọi có comment **đúng tham số này**, và hàm check cũng **không còn** tham số đó.
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Chưa nhập mã đại lý." });
            if (string.IsNullOrWhiteSpace(dto.PayPersonName)) return Results.BadRequest(new { error = "Chưa nhập tên người nộp tiền." });
            if (string.IsNullOrWhiteSpace(dto.PayPersonIDCardNo)) return Results.BadRequest(new { error = "Chưa nhập số CMND/CCCD người nộp tiền." });
            if (dto.PayDate is null) return Results.BadRequest(new { error = "Chưa nhập ngày thu tiền." });
            var balance = h.DebitAmount - h.PaidAmount;
            if (dto.PaymentAmount > balance) return Results.BadRequest(new { error = $"Số tiền trả vượt số dư công nợ ({balance})." });
            db.SupplierDebitPayments.Add(new SupplierDebitPayment { OrgId = t.OrgId, SupplierDebitId = h.Id, PaymentAmount = dto.PaymentAmount, PayDate = dto.PayDate ?? DateTime.Now, Note = dto.Note,
                PaymentNo = "PM" + DateTime.Now.ToString("yyMMddHHmmss"), DealerCode = dto.DealerCode, PayPersonName = dto.PayPersonName, PayPersonIDCardNo = dto.PayPersonIDCardNo });
            h.PaidAmount += dto.PaymentAmount;
            if (h.PaidAmount >= h.DebitAmount) h.Status = "Paid";
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, paidAmount = h.PaidAmount, balance = h.DebitAmount - h.PaidAmount, status = h.Status });
        }).RequireAuthorization();


        // ===== 🔴 PHÂN BỔ 1 PHIẾU THU sang NHIỀU CÔNG NỢ (luật của nguồn mà port cũ làm mất) =====
        // Nguồn BizCarSv.Debit.cs:2976-3007: 1 phiếu thu (Ser_Payment) sinh NHIỀU dòng Ser_PaymentDetail,
        // trả lần lượt các công nợ CHƯA HẾT DƯ cho tới khi hết tiền. Port cũ gắn CHẶT 1 lần thu = 1 công nợ
        // ⇒ thu 1 lần cho nhiều RO phải tự tay bổ ra từng dòng, và số phiếu thu không nối được các dòng đó với nhau.
        // Ba chủ thể (khách hàng / bảo hiểm / nhà cung cấp) dùng CHUNG luật này — nguồn chỉ khác cột khoá.
        app.MapPost("/api/debits/allocate-payment", async (
            string subject, SerPaymentAllocateDto dto, AppDbContext db, ITenantContext t) =>
        {
            subject = (subject ?? "").Trim().ToLowerInvariant();
            if (subject != "cus" && subject != "ins" && subject != "supplier")
                return Results.BadRequest(new { error = "subject phải là cus | ins | supplier." });

            // Guard của nguồn (checkPaymentFieldEmpty).
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Chưa nhập mã đại lý." });
            if (dto.PaymentAmount <= 0) return Results.BadRequest(new { error = "Số tiền thu phải lớn hơn 0." });
            if (string.IsNullOrWhiteSpace(dto.PayPersonName)) return Results.BadRequest(new { error = "Chưa nhập tên người nộp tiền." });
            if (string.IsNullOrWhiteSpace(dto.PayPersonIDCardNo)) return Results.BadRequest(new { error = "Chưa nhập số CMND/CCCD người nộp tiền." });
            if (dto.PayDate is null) return Results.BadRequest(new { error = "Chưa nhập ngày thu tiền." });
            if (string.IsNullOrWhiteSpace(dto.SubjectKey))
                return Results.BadRequest(new { error = "Chưa chọn chủ thể công nợ (mã KH / số HĐ bảo hiểm / mã NCC)." });

            var payNo = "PM" + DateTime.Now.ToString("yyMMddHHmmss");
            var payDate = dto.PayDate;
            var remaining = dto.PaymentAmount;
            var allocated = new List<object>();

            // ⚠️ LỆCH CÓ CHỦ ĐÍCH so với nguồn: nguồn so sánh "dư nợ > tiền còn lại" nên khi BẰNG NHAU sẽ đi nhánh
            // else rồi vòng sau sinh thêm 1 dòng phân bổ SỐ TIỀN 0. Ở đây dừng ngay khi hết tiền.
            // Tiền dư (nếu trả quá tổng nợ) KHÔNG bị chặn — giống nguồn — mà trả về ở "unallocated".
            if (subject == "cus")
            {
                var debts = await db.CusDebits.Where(x => x.OrgId == t.OrgId && x.CusId == dto.SubjectKey
                                && x.DebitAmount > x.PaidAmount).AsTracking().OrderBy(x => x.Id).ToListAsync(); // vinacore:tracked-write
                foreach (var h in debts)
                {
                    if (remaining <= 0) break;
                    var left = h.DebitAmount - h.PaidAmount;
                    var take = left > remaining ? remaining : left;
                    db.CusDebitPayments.Add(new CusDebitPayment { OrgId = t.OrgId, CusDebitId = h.Id, PaymentAmount = take,
                        PayDate = payDate, Note = dto.Note, PaymentNo = payNo, DealerCode = dto.DealerCode,
                        PayPersonName = dto.PayPersonName, PayPersonIDCardNo = dto.PayPersonIDCardNo });
                    h.PaidAmount += take;
                    if (h.PaidAmount >= h.DebitAmount) h.Status = "Paid";
                    remaining -= take;
                    allocated.Add(new { debitNo = h.DebitNo, amount = take, status = h.Status });
                }
            }
            else if (subject == "ins")
            {
                var debts = await db.InsDebits.Where(x => x.OrgId == t.OrgId && x.InsNo == dto.SubjectKey
                                && x.DebitAmount > x.PaidAmount).AsTracking().OrderBy(x => x.Id).ToListAsync(); // vinacore:tracked-write
                foreach (var h in debts)
                {
                    if (remaining <= 0) break;
                    var left = h.DebitAmount - h.PaidAmount;
                    var take = left > remaining ? remaining : left;
                    db.InsDebitPayments.Add(new InsDebitPayment { OrgId = t.OrgId, InsDebitId = h.Id, PaymentAmount = take,
                        PayDate = payDate, Note = dto.Note, PaymentNo = payNo, DealerCode = dto.DealerCode,
                        PayPersonName = dto.PayPersonName, PayPersonIDCardNo = dto.PayPersonIDCardNo });
                    h.PaidAmount += take;
                    if (h.PaidAmount >= h.DebitAmount) h.Status = "Paid";
                    remaining -= take;
                    allocated.Add(new { debitNo = h.DebitNo, amount = take, status = h.Status });
                }
            }
            else
            {
                var debts = await db.SupplierDebits.Where(x => x.OrgId == t.OrgId && x.SupplierCode == dto.SubjectKey
                                && x.DebitAmount > x.PaidAmount).AsTracking().OrderBy(x => x.Id).ToListAsync(); // vinacore:tracked-write
                foreach (var h in debts)
                {
                    if (remaining <= 0) break;
                    var left = h.DebitAmount - h.PaidAmount;
                    var take = left > remaining ? remaining : left;
                    db.SupplierDebitPayments.Add(new SupplierDebitPayment { OrgId = t.OrgId, SupplierDebitId = h.Id, PaymentAmount = take,
                        PayDate = payDate, Note = dto.Note, PaymentNo = payNo, DealerCode = dto.DealerCode,
                        PayPersonName = dto.PayPersonName, PayPersonIDCardNo = dto.PayPersonIDCardNo });
                    h.PaidAmount += take;
                    if (h.PaidAmount >= h.DebitAmount) h.Status = "Paid";
                    remaining -= take;
                    allocated.Add(new { debitNo = h.StockInNo ?? "", amount = take, status = h.Status });
                }
            }

            if (allocated.Count == 0)
                return Results.BadRequest(new { error = "Chủ thể này không còn công nợ nào chưa trả hết." });

            await db.SaveChangesAsync();
            return Results.Ok(new { paymentNo = payNo, subject, subjectKey = dto.SubjectKey,
                paymentAmount = dto.PaymentAmount, allocatedAmount = dto.PaymentAmount - remaining,
                unallocated = remaining, count = allocated.Count, allocated });
        }).RequireAuthorization();


        // Tra 1 phiếu thu theo SỐ PHIẾU — gom các dòng phân bổ của cùng lần nộp (cả 3 chủ thể).
        app.MapGet("/api/debits/payments/{paymentNo}", async (string paymentNo, AppDbContext db, ITenantContext t) =>
        {
            var no = paymentNo.Trim();
            var cus = await db.CusDebitPayments.Where(x => x.OrgId == t.OrgId && x.PaymentNo == no)
                .Select(x => new { subject = "cus", x.PaymentAmount, x.DealerCode, x.PayPersonName, x.PayPersonIDCardNo, x.Note,
                    payDate = x.PayDate.HasValue ? x.PayDate.Value.ToString("yyyy-MM-dd") : "", x.CreatedAt }).ToListAsync();   // #1324 §12
            var ins = await db.InsDebitPayments.Where(x => x.OrgId == t.OrgId && x.PaymentNo == no)
                .Select(x => new { subject = "ins", x.PaymentAmount, x.DealerCode, x.PayPersonName, x.PayPersonIDCardNo, x.Note,
                    payDate = x.PayDate.HasValue ? x.PayDate.Value.ToString("yyyy-MM-dd") : "", x.CreatedAt }).ToListAsync();   // #1324 §12
            var sup = await db.SupplierDebitPayments.Where(x => x.OrgId == t.OrgId && x.PaymentNo == no)
                .Select(x => new { subject = "supplier", x.PaymentAmount, x.DealerCode, x.PayPersonName, x.PayPersonIDCardNo, x.Note,
                    payDate = x.PayDate.HasValue ? x.PayDate.Value.ToString("yyyy-MM-dd") : "", x.CreatedAt }).ToListAsync();   // #1324 §12
            var all = cus.Concat(ins).Concat(sup).ToList();
            if (all.Count == 0) return Results.NotFound(new { paymentNo = no });
            return Results.Ok(new { paymentNo = no, count = all.Count, totalAmount = all.Sum(x => x.PaymentAmount), lines = all });
        }).RequireAuthorization();


        // ===== Báo cáo công nợ (report tái-dùng CusDebit + InsDebit — port 1:1 FrmReportTotalCusDebit/InsDebit/ReceivableDebit + FrmReportSerPaymentGet, TCMotor) =====
        // Tổng công nợ phải thu: gộp dư nợ khách hàng + hãng bảo hiểm (mỗi bên 1 nhóm), có tổng cộng.
        app.MapGet("/api/report/receivable-debt", async (AppDbContext db, ITenantContext t, string? debtorType) =>
        {
            var cus = await db.CusDebits.Where(x => x.OrgId == t.OrgId && x.DebitAmount > x.PaidAmount)
                .GroupBy(x => new { x.CusId, x.CusName })
                .Select(g => new { debtorType = "Customer", code = g.Key.CusId, name = g.Key.CusName, debit = g.Sum(x => x.DebitAmount), paid = g.Sum(x => x.PaidAmount), balance = g.Sum(x => x.DebitAmount - x.PaidAmount) }).ToListAsync();
            var ins = await db.InsDebits.Where(x => x.OrgId == t.OrgId && x.DebitAmount > x.PaidAmount)
                .GroupBy(x => new { x.InsNo, x.InsName })
                .Select(g => new { debtorType = "Insurance", code = g.Key.InsNo, name = g.Key.InsName, debit = g.Sum(x => x.DebitAmount), paid = g.Sum(x => x.PaidAmount), balance = g.Sum(x => x.DebitAmount - x.PaidAmount) }).ToListAsync();
            var all = cus.Concat(ins).ToList();
            if (!string.IsNullOrWhiteSpace(debtorType)) all = all.Where(r => r.debtorType == debtorType).ToList();
            all = all.OrderByDescending(r => r.balance).ToList();
            return Results.Ok(new { totalCustomer = cus.Sum(r => r.balance), totalInsurance = ins.Sum(r => r.balance), grandTotal = all.Sum(r => r.balance), rows = all });
        }).RequireAuthorization();


        // ===== 🔴 #215 TÌM KIẾM CÔNG NỢ (3 loại) — `SerCusDebitSearch` =====
        // Màn gốc: `Views/Debit/FrmCusDebitSearch.cs` (258 dòng, DMSCarSv) — hai nút `btnSearch` · `btnExit`.
        // Nguồn: `TERP.BizCarSv/BizCarSv.Debit.cs:1632`; WS LIVE (`WSCarSv.asmx.cs:18250`) gọi đúng hàm này.
        // BƯỚC 3B: md5 CẢ FILE `9119d491` (3784 dòng) KHỚP 2 máy.
        //
        // 🔴 PHÁT HIỆN GIẢI THÍCH #213/#214: nguồn lọc **`d.DebitType = @DebitType` VÀ `r.PaymentType = @DebitType`**
        //    — tức mã loại nợ và mã loại phiếu thu DÙNG CHUNG một bộ hằng `TConst.SerDebitType` (Const.Main.cs:372):
        //      **1 = khách hàng · 2 = bảo hiểm · 3 = nhà cung cấp**.
        //    ⇒ `PaymentType='1'` ở #213 và `'2'` ở #214 không phải hai quy ước rời rạc mà là CÙNG một bảng mã.
        //    Nguồn có hẳn ba nhánh SQL theo `DebitType` (1632: khách hàng · 1876: bảo hiểm · 1930: nhà cung cấp).
        //
        // 🔴 Bộ lọc của nguồn dựng bằng `SqlUtils.BuildClause` với chuỗi điều kiện đã ghép sẵn ở tầng service:
        //    tên/hãng BH/NCC nhận dạng `"like %giá trị%"` ⇒ **so khớp CHỨA, không phân biệt hoa thường**.
        //    Riêng `strIsDebit`: nếu = `Flag.Active` ("1") thì thành `"> 0"`, ngược lại **chuỗi rỗng ⇒ BỎ HẲN điều kiện**
        //    (không phải lọc `= 0`). Nghĩa là: bật cờ ⇒ chỉ hiện dòng CÒN nợ; tắt cờ ⇒ hiện TẤT CẢ.
        // ===== 🔴 #559 VÁ `/api/debits/search` — TRẢ HAI NỢ CÓ TÊN + GHI NHẬN LỖI `FULL JOIN` =====
        // Nguồn: `BizCarSv.Debit.cs:1632 SerCusDebitSearch` (đã port ở cụm #213/#214/#215).
        // Hai bộ lọc từng ghi *"chưa nối, KHÔNG bịa"* nay **trả được**, vì hai cột cần thiết đã có:
        //   · `dealerCode` — cột `CusDebit.DealerCode` vừa thêm ở **#557 §12**;
        //   · `plateNo` — nối qua `RONo` sang `RepairOrders.LicensePlate` (nguồn nối `c.PlateNo` trên bảng khách).
        //   ⚠️ Riêng `groupName` (`sg.GroupName`) **vẫn là nợ**: MiniHTC chưa có bảng nhóm khách hàng.
        //
        // 🔴🔴 **#568 RÚT LẠI KẾT LUẬN CỦA #558/#559 — KHÔNG CÓ LỖI `FULL JOIN` NÀO Ở ĐÂY**:
        //   #558 và #559 ghi rằng `zzzzClauseJoin_Debit` luôn được thay bằng `"ON d1.CusID = r1.CusID"` nên nợ
        //   bảo hiểm/NCC bị tách đôi. **Sai** — vì tôi mới đọc **nhánh đầu tiên**. Đọc trọn hàm thì thấy
        //   `SerCusDebitSearch` có **BA nhánh** theo `strDebitType`, mỗi nhánh thay bằng **khoá đúng của loại đó**:
        //     `if (StringEqual(strDebitType, TConst.SerDebitType.**CusDebit**))`      → `"ON d1.CusID = r1.CusID"`
        //     `if (StringEqual(strDebitType, TConst.SerDebitType.**InsuranceDebit**))` → `"ON d1.**InsNo** = r1.InsNo"`
        //     `if (StringEqual(strDebitType, TConst.SerDebitType.**SupplierDebit**))` → `"ON d1.**SupplierID** = r1.SupplierID"`
        //   ⇒ Dòng `--ON d1.CusID = r1.CusID and d1.InsNo=… and d1.SupplierID=…` là **phương án gộp một lần** đã bị
        //     **thay bằng ba nhánh riêng** — nó là **mã cũ**, không phải "điều kiện đúng bị bỏ quên".
        //   📌 Bài học quy trình: cờ `zzzzXxx` trong chuỗi SQL **không** nói nó được thay bằng gì. Phải grep **mọi**
        //     lời gọi `Replace(…, "zzzzXxx", …)` trong hàm — có thể có **nhiều lời gọi ở nhiều nhánh**.
        //     Đọc một lời gọi rồi kết luận là đúng kiểu lỗi mà chính #562 đã dạy: **một nhánh không đại diện cả hàm**.
        //
        // 🔴 **LỖI THẬT PHÁT HIỆN KHI ĐỌC TRỌN BA NHÁNH — TIỀN TỐ `and` BỊ BỎ TRỐNG Ở NHÁNH BẢO HIỂM**:
        //     nhánh khách:     `BuildClause(**"and "**, "c.CusName", strNameConditionList, "@p", …)`
        //     nhánh bảo hiểm:  `BuildClause(**""**,     "c.CusName", strNameConditionList, "@p", …)`   ← **rỗng**
        //   `BuildClause` kết bằng `string.Format("{0} ({1})", strOperatorPrefix, …)` ⇒ tiền tố rỗng sinh ra
        //   `" ((c.CusName = @p3))"` **không có `and`** đứng trước, dán thẳng vào `WHERE` sau mệnh đề khác
        //   ⇒ **lỗi cú pháp SQL** ⇒ **cả báo cáo ném lỗi** mỗi khi người dùng lọc **tên khách** ở loại nợ **bảo hiểm**.
        //   Không phải "bỏ im lặng" như #410 — đây là **hỏng to tiếng**, nhưng chỉ trên đúng một tổ hợp tham số.
        // ⚠️ `BuildClause` còn `strConditionList.Trim().**ToUpper()**` ⇒ **mọi giá trị lọc bị viết hoa** trước khi
        //   thành tham số. Với collation phân biệt hoa–thường thì lọc theo tên **không khớp gì cả**.
        // 🔴 **Chỉ `DealerCode` được bọc toán tử; các bộ lọc khác thì không** — bằng chứng trực tiếp cho bẫy #410:
        //     `BuildClause("and", "c.DealerCode", **"=" + strDealerCodeConditionList**, …)`
        //     `BuildClause("and", "c.CusID", strCusIDConditionList, …)`   ← **không** toán tử ⇒ **bỏ im lặng**
        //     `BuildClause("and", "c.PlateNo", strPlateNoConditionList, …)` ← **không** toán tử
        //   ⚠️ Một lời gọi còn viết `"and "` (**thừa dấu cách**) — vô hại, nhưng là dấu vết chép tay.
        // ⚠️ Ba tham số bị **bake**: `d.DealerCode = '@DealerCode'` · `d.DebitType = '@DebitType'` ·
        //   `r.PaymentType = '@DebitType'`. ⚪ Kiểm tra âm tính: hai bảng mã **trùng giá trị**
        //   (`SerDebitType 1/2/3` ↔ `SerPaymentType 1/2/3`) nên dùng chung **hiện đúng** — nhưng là phụ thuộc ngầm.
        app.MapGet("/api/debits/search", async (AppDbContext db, ITenantContext t,
            string? debitType, string? name, string? plateNo, string? insName, string? supplierName, string? isDebit,
            string? dealerCode) =>
        {
            var dt = (debitType ?? "1").Trim();
            if (dt is not ("1" or "2" or "3"))
                return Results.BadRequest(new { error = "Loại công nợ chỉ nhận 1 (khách hàng) | 2 (bảo hiểm) | 3 (nhà cung cấp)." });
            var onlyDebt = (isDebit ?? "").Trim() == "1";   // nguồn: Flag.Active ⇒ "> 0"; ngược lại bỏ hẳn điều kiện

            var rows = new List<object>();
            if (dt == "1")
            {
                var q1 = db.CusDebits.Where(x => x.OrgId == t.OrgId);
                if (!string.IsNullOrWhiteSpace(name)) q1 = q1.Where(x => x.CusName != null && x.CusName.ToLower().Contains(name!.Trim().ToLower()));
                // #559 dealerCode — bộ lọc DUY NHẤT được nguồn bọc toán tử "=".
                if (!string.IsNullOrWhiteSpace(dealerCode)) q1 = q1.Where(x => x.DealerCode == dealerCode!.Trim());
                // #559 plateNo — nguồn lọc c.PlateNo; MiniHTC nối qua RONo sang lệnh sửa chữa.
                if (!string.IsNullOrWhiteSpace(plateNo))
                {
                    var pl = plateNo!.Trim().ToLower();
                    var roNos = await db.RepairOrders.Where(r => r.OrgId == t.OrgId && r.LicensePlate.ToLower().Contains(pl))
                        .Select(r => r.RONo).ToListAsync();
                    q1 = q1.Where(x => x.RONo != null && roNos.Contains(x.RONo!));
                }
                var list = await q1.GroupBy(x => new { x.CusId, x.CusName })
                    .Select(g => new { g.Key.CusId, g.Key.CusName, Debit = g.Sum(x => x.DebitAmount), Paid = g.Sum(x => x.PaidAmount) })
                    .ToListAsync();
                rows.AddRange(list.Select(x => new { code = x.CusId, itemName = x.CusName, debitType = dt,
                                                    debitAmount = x.Debit, paymentAmount = x.Paid, remain = x.Debit - x.Paid })
                                  .Where(r => !onlyDebt || r.remain > 0).Cast<object>());
            }
            else if (dt == "2")
            {
                var q2 = db.InsDebits.Where(x => x.OrgId == t.OrgId);
                if (!string.IsNullOrWhiteSpace(insName)) q2 = q2.Where(x => x.InsName != null && x.InsName.ToLower().Contains(insName!.Trim().ToLower()));
                var list = await q2.GroupBy(x => new { x.InsNo, x.InsName })
                    .Select(g => new { g.Key.InsNo, g.Key.InsName, Debit = g.Sum(x => x.DebitAmount), Paid = g.Sum(x => x.PaidAmount) })
                    .ToListAsync();
                rows.AddRange(list.Select(x => new { code = x.InsNo, itemName = x.InsName, debitType = dt,
                                                    debitAmount = x.Debit, paymentAmount = x.Paid, remain = x.Debit - x.Paid })
                                  .Where(r => !onlyDebt || r.remain > 0).Cast<object>());
            }
            else
            {
                var q3 = db.SupplierDebits.Where(x => x.OrgId == t.OrgId);
                // Entity MiniHTC chỉ có SupplierCode (không lưu tên NCC) ⇒ lọc theo MÃ; tên do bảng NCC riêng giữ.
                if (!string.IsNullOrWhiteSpace(supplierName)) q3 = q3.Where(x => x.SupplierCode.ToLower().Contains(supplierName!.Trim().ToLower()));
                var list = await q3.GroupBy(x => new { x.SupplierCode })
                    .Select(g => new { g.Key.SupplierCode, Debit = g.Sum(x => x.DebitAmount), Paid = g.Sum(x => x.PaidAmount) })
                    .ToListAsync();
                rows.AddRange(list.Select(x => new { code = x.SupplierCode, itemName = (string?)null, debitType = dt,
                                                    debitAmount = x.Debit, paymentAmount = x.Paid, remain = x.Debit - x.Paid })
                                  .Where(r => !onlyDebt || r.remain > 0).Cast<object>());
            }

            return Results.Ok(new { debitType = dt, onlyDebt, count = rows.Count, rows,
                note = "DebitType dùng chung bảng mã với PaymentType (TConst.SerDebitType: 1 KH · 2 BH · 3 NCC).",
                // ===== #559 =====
                dealerCodeFilterApplied = !string.IsNullOrWhiteSpace(dealerCode),
                plateNoFilterApplied = !string.IsNullOrWhiteSpace(plateNo) && dt == "1",
                plateNoResolvedVia = "CusDebit.RONo -> RepairOrder.LicensePlate",
                // #568 RUT LAI hai co sai cua #559 (xem chu thich dau endpoint).
                retracted_sourceFullJoinOnCusIdOnly = "SAI — nguon co BA nhanh theo strDebitType, moi nhanh noi dung khoa cua loai do",
                joinKeyPerDebitType = "1 -> d1.CusID = r1.CusID · 2 -> d1.InsNo = r1.InsNo · 3 -> d1.SupplierID = r1.SupplierID",
                commentedJoinLineIsOldCode = "--ON d1.CusID=r1.CusID and d1.InsNo=... la phuong an gop mot lan DA BI THAY, khong phai dieu kien bi bo quen",
                insuranceBranchMissingAndPrefix = "BuildClause(\"\", \"c.CusName\", ...) — tien to rong => sinh menh de KHONG co 'and' => LOI CU PHAP SQL khi loc ten khach o loai no bao hiem",
                buildClauseUppercasesValues = "strConditionList.Trim().ToUpper() — moi gia tri loc bi viet hoa",
                onlyDealerCodeGetsOperatorPrefix = true,
                stillOwed = "Bo loc nhom khach (sg.GroupName) — MiniHTC chua co bang nhom khach hang." });
        }).RequireAuthorization();
    }
}

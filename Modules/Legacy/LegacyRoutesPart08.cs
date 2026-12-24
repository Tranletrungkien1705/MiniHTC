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
    internal static void MapLegacyPart08(this WebApplication app)
    {

        // ===== 🔴 #1517 `Ser_Mst_Service_Get` (LIVE, `HTCWSCarSv/WSCarSv.asmx.cs:2549`) — DANH MỤC DỊCH VỤ PHÂN TRANG =====
        // Nguồn `BizCarSv.Service.cs:966` — KHÁC `_New20210618` (#902, đã port ở `/api/serviceitems/search-full`):
        //   hàm này là bản CŨ, lọc theo `t.SerID` (list `|`) · `t.DealerCode` (list `|`) · `t.SerCode` **LIKE** ·
        //   `t.SerName` **LIKE** · `t.IsActive` (list `|`), phân trang `Row_Number() over (order by t.SerID desc)`
        //   cắt theo `MyRowIdx` [start+1 .. start+count], trả 2 bảng: `Ser_Service_Summary` (Count) + `Ser_Mst_Service`.
        //   Mỗi dòng kèm `isnull(mcsf.Factor, mct.CusFactor) Factor` từ left join `Ser_Mst_CusServiceFactor`
        //   (theo CusTypeID+SerID+DealerCode) và `Ser_Mst_CustomerType` (theo CusTypeID+DealerCode).
        // 🔴 HÀNG khác GIÁ TRỊ: `strIsActiveList = strIsActiveList.ToUpper().Replace("TRUE","1").Replace("FALSE","0")`
        //   — nguồn tự đổi TRUE/FALSE thành 1/0 TRƯỚC khi build clause ⇒ GIỮ NGUYÊN hành vi này.
        // 🔴 `if (string.IsNullOrEmpty(strCusTypeID)) strCusTypeID = "null";` rồi bake vào `ON mcsf.CusTypeID = @CusTypeID`
        //   ⇒ khi rỗng, SQL thành `= null` (literal, KHÔNG phải IS NULL) ⇒ join KHÔNG bao giờ khớp (dead-join, họ #887/#889).
        //   Mini: khi cusTypeId rỗng thì KHÔNG join (Factor = null) — tương đương kết quả dead-join, không bake SQL.
        // 📌 MiniHTC chưa có cột `SerID` riêng (bài học #30072): dùng `SerCode` làm khoá dịch vụ, `Id` làm thứ tự
        //   (tương đương `order by t.SerID desc`). `CusServiceFactor.SerID` của Mini lưu `SerCode` (xem #902).
        app.MapGet("/api/serviceitems/get", async (AppDbContext db, ITenantContext t,
            string? serIdList, string? dealerCodeList, string? serCodePattern, string? serNamePattern,
            string? cusTypeId, string? isActiveList, int? resultRecordStart, int? resultRecordCount) =>
        {
            var qry = db.ServiceItemMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(serIdList))
            {
                var ids = serIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => ids.Contains(x.SerCode));
            }
            if (!string.IsNullOrWhiteSpace(dealerCodeList))
            {
                var dlrs = dealerCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.DealerCode != null && dlrs.Contains(x.DealerCode));
            }
            if (!string.IsNullOrWhiteSpace(serCodePattern)) qry = qry.Where(x => x.SerCode.Contains(serCodePattern!));
            if (!string.IsNullOrWhiteSpace(serNamePattern)) qry = qry.Where(x => x.SerName != null && x.SerName.Contains(serNamePattern!));
            // HÀNG khác GIÁ TRỊ: nguồn đổi TRUE/FALSE -> 1/0 trước khi lọc IsActive.
            if (!string.IsNullOrWhiteSpace(isActiveList))
            {
                var act = isActiveList!.ToUpper().Replace("TRUE", "1").Replace("FALSE", "0")
                    .Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => act.Contains(x.FlagActive));
            }

            var total = await qry.CountAsync();
            var start = resultRecordStart ?? 0;
            var count = resultRecordCount is > 0 ? resultRecordCount!.Value : 100;
            var page = await qry.OrderByDescending(x => x.Id).Skip(start).Take(count).AsNoTracking().ToListAsync();

            // Factor: isnull(mcsf.Factor, mct.CusFactor). Nguồn dead-join khi CusTypeID rỗng ⇒ Mini bỏ join (Factor null).
            Dictionary<string, decimal?> factorBySer = new();
            if (!string.IsNullOrWhiteSpace(cusTypeId))
            {
                var serCodes = page.Select(x => x.SerCode).ToList();
                var csf = await db.CusServiceFactors.Where(x => x.OrgId == t.OrgId && x.CusTypeID == cusTypeId && serCodes.Contains(x.SerID)).AsNoTracking().ToListAsync();
                var ct = await db.CustomerTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusTypeCode == cusTypeId);
                foreach (var s in page)
                    factorBySer[s.SerCode] = csf.FirstOrDefault(x => x.SerID == s.SerCode)?.Factor ?? ct?.CusFactor;
            }

            return Results.Ok(new
            {
                summary = new { myCount = total },
                start, count = page.Count,
                items = page.Select(s => new { s.SerCode, s.SerName, s.Cost, s.Price, s.Model, s.Vat, s.Note, s.FlagActive,
                    s.DealerCode, s.SerTypeID, s.StdManHour, s.Status, s.FlagWarranty,
                    s.CreatedDate, s.CreatedBy, s.LogLUDateTime, s.LogLUBy, s.CreatedAt,
                    factor = factorBySer.TryGetValue(s.SerCode, out var f) ? f : (decimal?)null }),
                onlyLiveConfirmed1517 = "#1517: Ser_Mst_Service_Get — BizCarSv.Service.cs:966, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:2549",
                isActiveTrueFalseRewrite = "HANG khac GIA TRI: nguon strIsActiveList.ToUpper().Replace(TRUE,1).Replace(FALSE,0) truoc khi build clause — Mini giu nguyen",
                cusTypeIdEmptyIsDeadJoin = "nguon: if rong strCusTypeID = chuoi 'null' roi bake vao ON mcsf.CusTypeID = @CusTypeID => '= null' literal (khong phai IS NULL) => join khong bao gio khop (ho #887/#889). Mini: cusTypeId rong => khong join, Factor = null",
                echoAllColumnsFromStar = "#1517: nguon SELECT t.* => moi cot Ser_Mst_Service phai co o GET (bai hoc #539)",
            });
        }).RequireAuthorization();

        app.MapPost("/api/serviceitems", async (ServiceItemDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SerCode)) return Results.BadRequest(new { error = "Chưa nhập mã dịch vụ." });
            if (string.IsNullOrWhiteSpace(dto.SerName)) return Results.BadRequest(new { error = "Chưa nhập tên dịch vụ." });
            // ===== 🔴 #252 txtMaDV — MỘT tên control, HAI nghĩa ở hai màn =====
            // `Views/Services/FrmServices.cs:409` và `:645` kiểm `this.regex.IsMatch(txtMaDV.Text)`
            //   ⇒ ở màn này `txtMaDV` bind vào **`SerCode`** (mã DỊCH VỤ) — xem :169, :227, :281.
            // ⚠️ Thông điệp của nguồn ở đây là `MSG_WARNING_KEYSPE_PARTCODE` = "Mã **phụ tùng** không được phép
            //    chứa các ký tự đặc biệt" — **SAI nghĩa** (chép từ màn phụ tùng), nhưng đây là 1:1 nên GIỮ NGUYÊN.
            if (HasSpecialChar(dto.SerCode.Trim()))
                return Results.BadRequest(new { error = "Mã phụ tùng không được phép chứa các ký tự đặc biệt" });
            if (dto.Price < 0 || dto.Cost < 0 || dto.Vat < 0) return Results.BadRequest(new { error = "Giá/vốn/VAT không hợp lệ." });
            var code = dto.SerCode.Trim().ToUpperInvariant();

            var ex = await db.ServiceItemMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SerCode == code);

            // ===== 🔴 #297 LUẬT GHI ĐÈ TỪ DANH MỤC CÔNG BẢO HÀNH CỦA HÃNG — CHỈ ÁP DỤNG KHI TẠO MỚI =====
            // Nguồn `Ser_Mst_Service_Create` (`BizCarSv.Service.cs`), chú thích **của chính tác giả**:
            //   *"Tạo mới nếu mã CV trùng mới mã CV bảo hành của HTV thì lấy từ master CV bảo hàng xuống,
            //     Đại lý ko dc tạo mới"*
            // ⇒ nếu `SerCode` trùng một công bảo hành **đang hiệu lực** trong `Ser_MST_ROWarrantyWork` thì **MỌI**
            //   trường người dùng nhập bị **GHI ĐÈ** bằng giá trị của danh mục hãng, kèm `SerTypeID = "1"` và
            //   `FlagWarranty` bật. Người dùng nhập gì cũng không có tác dụng — đây là **dữ liệu của HÃNG**.
            // ⚠️ Ánh xạ cột: `ROWWorkName`→SerName · `RateHour`→StdManHour · `RatePrice`→Cost · `Price`→Price ·
            //   `VAT`→Vat · `Model`→Model · `Remark`→Note. `FlagWarranty` mặc định TẮT, chỉ bật ở nhánh này.
            // 🔴 #1032 SỬA GAP: `Ser_Mst_Service_Update` (`BizCarSv.Service.cs:1823`, endpoint dùng chung này CŨNG
            //   đứng cho Update vì Mini không có route Update riêng) KHÔNG hề tra `Ser_MST_ROWarrantyWork` — Update
            //   ghi THẲNG giá trị client gửi, không override. Port cũ áp override cho CẢ HAI nhánh (create lẫn update)
            //   ⇒ sửa một dịch vụ trùng mã công bảo hành thì input bị ghi đè âm thầm mỗi lần sửa, nguồn không vậy.
            //   Thu hẹp: chỉ tra/áp override khi TẠO MỚI (`ex is null`), đúng phạm vi nguồn.
            var ww = ex is null
                ? await db.WarrantyWorkMsts.FirstOrDefaultAsync(w => w.OrgId == t.OrgId
                    && w.ROWWorkCode == code && w.FlagActive == "1")
                : null;

            var serName = dto.SerName; var cost = dto.Cost; var price = dto.Price;
            var vat = dto.Vat; var model = dto.Model; var note = dto.Note;
            var serTypeId = dto.SerTypeID; var stdManHour = dto.StdManHour;
            var flagWarranty = "0";                       // nguồn: Constants.Flag.Inactive
            if (ww is not null)
            {
                serName = ww.ROWWorkName; serTypeId = "1";
                stdManHour = ww.RateHour; cost = ww.RatePrice; price = ww.Price;
                vat = ww.VAT; model = ww.ModelCode; note = ww.Remark;
                flagWarranty = "1";                       // Constants.Flag.Active
            }

            if (ex is not null)
            {
                ex.SerName = serName; ex.Cost = cost; ex.Price = price; ex.Model = model; ex.Vat = vat; ex.Note = note; ex.FlagActive = "1";
                ex.DealerCode = dto.DealerCode?.Trim().ToUpperInvariant();
                // Nguồn ghi **DBNull khi rỗng** cho SerTypeID, không ghi chuỗi rỗng.
                ex.SerTypeID = string.IsNullOrWhiteSpace(serTypeId) ? null : serTypeId;
                ex.StdManHour = stdManHour; ex.Factor = dto.Factor;
                ex.Status = dto.Status;
                // #1032: Update nguồn KHÔNG đụng FlagWarranty — giữ nguyên giá trị cũ, không reset về "0".
                // #1130 §12: `Ser_Mst_Service_Update` (có strIsActive) LUÔN ghi LogLUDateTime/LogLUBy — entity
                // chưa từng có cột, nhánh SỬA-QUA-UPSERT bỏ sót hoàn toàn.
                ex.LogLUDateTime = DateTime.Now; ex.LogLUBy = (partnerUserCode ?? "system").Trim();
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.SerCode, updated = true, fromWarrantyWork = false });
            }
            var by1130 = (partnerUserCode ?? "system").Trim(); var now1130 = DateTime.Now;
            var r = new ServiceItemMst
            {
                OrgId = t.OrgId, SerCode = code, SerName = serName, Cost = cost, Price = price,
                Model = model, Vat = vat, Note = note, FlagActive = "1",
                DealerCode = dto.DealerCode?.Trim().ToUpperInvariant(),
                SerTypeID = string.IsNullOrWhiteSpace(serTypeId) ? null : serTypeId,
                StdManHour = stdManHour, Factor = dto.Factor, Status = dto.Status, FlagWarranty = flagWarranty,
                // #1130 §12: Ser_Mst_Service_Create ghi đủ 4 cột nhật ký lúc tạo.
                CreatedDate = now1130, CreatedBy = by1130, LogLUDateTime = now1130, LogLUBy = by1130,
            };
            db.ServiceItemMsts.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.SerCode, updated = false, fromWarrantyWork = ww is not null,
                note = ww is not null ? "Mã trùng công bảo hành của hãng — toàn bộ thông tin lấy từ danh mục hãng." : null });
        }).RequireAuthorization();


        app.MapPost("/api/serviceitems/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            code = code.Trim().ToUpperInvariant();
            var x = await db.ServiceItemMsts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.SerCode == code);
            if (x is null) return Results.NotFound(new { code });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            // #1130: toggle = gọi Ser_Mst_Service_Update đổi strIsActive — hàm nguồn luôn ghi 2 cột nhật ký.
            x.LogLUDateTime = DateTime.Now; x.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { x.SerCode, flagActive = x.FlagActive });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #944 `Ser_Mst_Service_Delete` (LIVE, `BizCarSv.Service.cs:1613-1814`) — ĐÃ PHÂN TÍCH Ở #825 NHƯNG CHƯA TỪNG PORT =====
        // #825 đã đọc trọn hàm và xác định đây là **"guard im lặng"**: hàm CÓ tra tham chiếu thật (`Ser_ROServiceItems`
        // và `Ser_ServicePackageServiceItems`) trước khi xoá, nhưng nếu CÓ dòng tham chiếu thì chỉ ÂM THẦM KHÔNG XOÁ —
        // không `Raise`, không trả mã lỗi, không báo gì. Người dùng bấm Xoá tưởng đã xong, mở lại vẫn còn.
        // Phân tích đã xong nhưng CHƯA CÓ endpoint nào thật sự port hành vi này — vá ngay bây giờ.
        // 🔴🔴 **CỐ Ý PORT TỐT HƠN NGUỒN Ở MỘT ĐIỂM**: giữ đúng LOGIC chặn (không xoá khi còn tham chiếu), nhưng trả
        // về **rõ ràng** `blocked=true` + số dòng tham chiếu thay vì im lặng — tránh lặp lại đúng cái bẫy UX mà #825
        // vừa vạch ra (người dùng không biết vì sao "xoá" không có tác dụng).
        app.MapDelete("/api/serviceitems/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var x = await db.ServiceItemMsts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.SerCode == code);
            if (x is null) return Results.NotFound(new { code });
            var roRefs = await db.RoServiceItems.CountAsync(r => r.OrgId == t.OrgId && r.SerCode == code);
            var pkgRefs = await db.ServicePackageServices.CountAsync(p => p.OrgId == t.OrgId && p.SerCode == code);
            if (roRefs > 0 || pkgRefs > 0)
                return Results.Conflict(new
                {
                    error = "Ser_Mst_Service_Delete_InUse", serCode = code, blocked = true, roServiceItemRefs = roRefs, servicePackageRefs = pkgRefs,
                    sourceIsSilentAboutThis = "Ser_Mst_Service_Delete (Service.cs:1613-1814): nguon KHONG bao loi khi chan, chi AM THAM khong xoa (#825 'guard im lang'). Mini tra ro ly do thay vi im lang.",
                });
            db.ServiceItemMsts.Remove(x);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        // Nhập dịch vụ hàng loạt từ Excel (port 1:1 FrmImportService).
        // #1177 SUA SAI PHAN LOAI #941 (cung ho #938/#1176): FrmImportService.cs (CA HAI ban WinForm) goi THANG
        // _mstService.Ser_Mst_Service_Import(...) — CUNG MOT ham nguon voi kenh WS "import-catalog" (BizCarSv.
        // Service.cs:1990), khong phai "hai kenh doc lap" nhu #941 tung ket luan. Ham nguon AP DUNG VO DIEU KIEN
        // cho MOI caller: neu SERCODE trung cong bao hanh dang hieu luc trong Ser_MST_ROWarrantyWork thi GHI DE
        // MOI truong bang danh muc hang (ca nhanh TAO lan SUA — khac han cap doi Create/Update rieng le cua
        // POST /api/serviceitems, noi #1032 da xac nhan override CHI ap dung luc TAO) + audit-trail day du.
        // Port cu bo qua ca override lan audit.
        app.MapPost("/api/serviceitems/import", async (ServiceItemImportDto dto, string? dealerCode,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var rows = dto.Rows ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dòng nào để nhập." });
            var dl = (dealerCode ?? "").Trim();
            var errors = new List<object>();
            var seen = new HashSet<string>();
            int created = 0, updated = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i]; var line = i + 1;
                var code = (r.SerCode ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(code)) { errors.Add(new { line, error = "Thiếu mã dịch vụ." }); continue; }
                if (string.IsNullOrWhiteSpace(r.SerName)) { errors.Add(new { line, code, error = "Thiếu tên dịch vụ." }); continue; }
                if (r.Price < 0 || r.Cost < 0) { errors.Add(new { line, code, error = "Giá/vốn không hợp lệ." }); continue; }

                // ===== 🔴 #256 GUARD SỐNG ở nguồn — `FrmImportService.cs:97` (md5 `2c16d21b`, KHỚP 2 máy) =====
                // `if (this.regex.IsMatch(strSerCode)) ShowWarningMsgBox(MSG_WARNING_KEYSPE_SERCODE)`
                //   ⇒ "Mã công việc không được phép chứa các ký tự đặc biệt".
                // ⚠️ ĐỐI CHIẾU với `FrmImportPart.cs:110-114`: guard y hệt nhưng **BỊ COMMENT TOÀN BỘ**
                //    ⇒ import PHỤ TÙNG **cố ý KHÔNG kiểm** ký tự đặc biệt. Xem chú thích ở /api/serviceparts/import.
                if (HasSpecialChar(code))
                { errors.Add(new { line, code, error = "Mã công việc không được phép chứa các ký tự đặc biệt" }); continue; }

                // Thông điệp trùng mã đổi về ĐÚNG nguồn: `MSG_WARNING_DUPLICATE_SERCODE` = "Mã công việc trùng nhau".
                if (!seen.Add(code)) { errors.Add(new { line, code, error = "Mã công việc trùng nhau" }); continue; }
                // #1177: override VÔ ĐIỀU KIỆN (CẢ tạo lẫn sửa) theo Ser_MST_ROWarrantyWork — khác `POST /api/serviceitems`.
                var ww = await db.WarrantyWorkMsts.FirstOrDefaultAsync(w => w.OrgId == t.OrgId && w.ROWWorkCode == code && w.FlagActive == "1");
                var serName = r.SerName; var cost = r.Cost; var price = r.Price; var vat = r.Vat; var model = r.Model; var note = r.Note;
                var stdManHour = 1m; var flagWarranty = "0";
                if (ww is not null)
                {
                    serName = ww.ROWWorkName; stdManHour = ww.RateHour; cost = ww.RatePrice; price = ww.Price;
                    vat = ww.VAT; model = ww.ModelCode; note = ww.Remark; flagWarranty = "1";
                }
                var ex = await db.ServiceItemMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SerCode == code && x.DealerCode == dl);
                var by1177 = (partnerUserCode ?? "system").Trim(); var now1177 = DateTime.Now;
                var isNewItem1177 = ex is null;
                if (ex is null) { ex = new ServiceItemMst { OrgId = t.OrgId, SerCode = code, DealerCode = dl }; db.ServiceItemMsts.Add(ex); created++; }
                else updated++;
                if (isNewItem1177) { ex.CreatedDate = now1177; ex.CreatedBy = by1177; ex.StdManHour = stdManHour; }
                ex.LogLUDateTime = now1177; ex.LogLUBy = by1177;
                ex.SerName = serName; ex.Cost = cost; ex.Price = price; ex.Model = model; ex.Vat = vat; ex.Note = note;
                ex.FlagActive = "1"; ex.FlagWarranty = flagWarranty;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = rows.Count, created, updated, errorCount = errors.Count, errors,
                warrantyOverrideNote = "SerCode trung cong bao hanh dang hieu luc (Ser_MST_ROWarrantyWork) thi MOI truong bi ghi de bang danh muc hang, ca luc tao lan luc sua." });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #941 `Ser_Mst_Service_Import` (LIVE, `BizCarSv.Service.cs:1990`) — KÊNH WS RIÊNG, CHƯA CÓ =====
        // ⚠️ Route KHÁC `/api/serviceitems/import` ở trên (port `FrmImportService` — kênh WinForm, guard ký tự đặc
        // biệt sống). Đúng họ #397/#938/#939: kênh WS riêng cho hệ ngoài/đối tác.
        // 🔴🔴🔴 **ÁP DỤNG LẠI ĐÚNG LUẬT #297** (đã port ở `POST /api/serviceitems` cho đường tạo/sửa đơn lẻ) VÀO
        // ĐƯỜNG IMPORT — nguồn LẶP LẠI y hệt logic ghi đè: nếu `SERCODE` trùng công bảo hành ĐANG HIỆU LỰC trong
        // `Ser_MST_ROWarrantyWork`, MỌI trường Excel gửi lên bị GHI ĐÈ bằng giá trị danh mục hãng
        // (`ROWWorkName`→SerName · `RateHour`→StdManHour · `RatePrice`→Cost · `Price`→Price · `VAT`→Vat ·
        // `Model`→Model · `Remark`→Note), kèm bật `FlagWarranty`. `.../import` (WinForm) KHÔNG có nhánh này —
        // đúng vì `FrmImportService` không phải kênh đối tác, không cần đối chiếu danh mục hãng.
        app.MapPost("/api/serviceitems/import-catalog", async (ServiceItemImportDto dto, string? dealerCode,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var dl = (dealerCode ?? "").Trim().ToUpperInvariant();
            var rows = dto.Rows ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dòng nào để nhập." });
            var errors = new List<object>();
            var saved = new List<object>();
            foreach (var r in rows)
            {
                var code = (r.SerCode ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrWhiteSpace(r.SerName)) { errors.Add(new { r.SerCode, error = "Ser_Mst_Service_Import_SerNameNotEmty" }); continue; }
                if (r.Price < 0) { errors.Add(new { r.SerCode, error = "Ser_Mst_Service_Import_PriceNotEmty" }); continue; }
                var serName = r.SerName; var cost = r.Cost; var price = r.Price; var vat = r.Vat; var model = r.Model; var note = r.Note;
                decimal stdManHour = 1; var flagWarranty = "0";
                var ww = await db.WarrantyWorkMsts.FirstOrDefaultAsync(w => w.OrgId == t.OrgId && w.ROWWorkCode == code && w.FlagActive == "1");
                if (ww is not null)
                {
                    serName = ww.ROWWorkName; stdManHour = ww.RateHour; cost = ww.RatePrice; price = ww.Price;
                    vat = ww.VAT; model = ww.ModelCode; note = ww.Remark; flagWarranty = "1";
                }
                var ex = await db.ServiceItemMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SerCode == code && x.DealerCode == dl);
                // #1198 SUA BUG THAT: nguon Ser_Mst_Service_Import (BizCarSv.Service.cs:1990+2135-2136 tao,
                // +2212-2213 sua) ghi du 4 cot nhat ky khi tao va cap LogLUDateTime/LogLUBy khi sua — cung ho
                // #1177 (kenh WinForm) nhung kenh WS rieng nay (#941) tu truoc chua tung dong cot nao.
                var by1198 = (partnerUserCode ?? "system").Trim(); var now1198 = DateTime.Now;
                var isNewItem1198 = ex is null;
                if (ex is null) { ex = new ServiceItemMst { OrgId = t.OrgId, SerCode = code, DealerCode = dl }; db.ServiceItemMsts.Add(ex); }
                if (isNewItem1198) { ex.CreatedDate = now1198; ex.CreatedBy = by1198; }
                ex.LogLUDateTime = now1198; ex.LogLUBy = by1198;
                ex.SerName = serName; ex.Cost = cost; ex.Price = price; ex.Vat = vat; ex.Model = model; ex.Note = note;
                ex.StdManHour = stdManHour; ex.FlagWarranty = flagWarranty; ex.FlagActive = "1";
                saved.Add(new { ex.SerCode, ex.SerName, fromWarrantyWork = ww is not null });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { savedCount = saved.Count, errorCount = errors.Count, saved, errors,
                warrantyWorkOverrideNote = "SERCODE trung cong bao hanh HTC (Ser_MST_ROWarrantyWork, Active) thi TOAN BO truong Excel gui bi ghi de bang du lieu hang (#297 ap lai cho duong import)." });
        }).RequireAuthorization();


        // ===== Danh mục model xe dịch vụ (ServiceModel — port 1:1 FrmModel/FrmImportModel, TCMotor) =====
        app.MapGet("/api/servicemodels", async (AppDbContext db, ITenantContext t, string? q, string? trade, string? active) =>
        {
            var query = db.ServiceModels.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.ModelCode.Contains(q!.ToUpper()) || (x.ModelName != null && x.ModelName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(trade)) query = query.Where(x => x.TradeMarkCode == trade);
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var page = await query.OrderBy(x => x.ModelCode).Take(500).AsNoTracking().ToListAsync();
            // #1499 §12 — nguồn `Ser_Mst_Model_Get_New20200203` (LIVE, WS :2285) SELECT
            // `t.*, mcmstd.ModelCode mcmstd_ModelCode, mcmstd.ModelName mcmstd_ModelName` — 2 cột ECHO từ
            // `LEFT JOIN Mst_CarModelStd mcmstd ON t.ModelCode = mcmstd.ModelCode` (bài học #542/#543).
            var modelCodes = page.Select(x => x.ModelCode).Distinct().ToList();
            var stdByCode = await db.CarModelStds.Where(m => m.OrgId == t.OrgId && modelCodes.Contains(m.ModelCode))
                .Select(m => new { m.ModelCode, m.ModelName }).ToListAsync();
            var items = page.Select(x => new { x.ModelCode, x.ModelName, x.TradeMarkCode, x.ProductionCode, x.ModelID, x.DealerCode, x.FlagActive, x.IsActive,   // #1549 ECHO cot nguon IsActive
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt,   // #1313 #Round156 §12
                mcmstd_ModelCode = stdByCode.FirstOrDefault(m => m.ModelCode == x.ModelCode)?.ModelCode,   // #1499 ECHO
                mcmstd_ModelName = stdByCode.FirstOrDefault(m => m.ModelCode == x.ModelCode)?.ModelName }).ToList();   // #1499 ECHO
            return Results.Ok(new { count = items.Count, items,
                echoColumnsFromJoin = "#1499: mcmstd_ModelCode/mcmstd_ModelName (join Mst_CarModelStd theo ModelCode) — 2 cot ECHO nguon tra ra (bai hoc #542/#543)" });
        }).RequireAuthorization();


        app.MapGet("/api/servicemodels/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var x = await db.ServiceModels.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.ModelCode == c);
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_Model_NotFound", code = c });
            var std = await db.CarModelStds.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.ModelCode == c);
            return Results.Ok(new
            {
                x.ModelCode, x.ModelName, x.TradeMarkCode, x.ProductionCode, x.ModelID, x.DealerCode, x.FlagActive, x.IsActive,
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt,
                mcmstd_ModelCode = std?.ModelCode,
                mcmstd_ModelName = std?.ModelName
            });
        }).RequireAuthorization();


        app.MapPost("/api/servicemodels", async (ServiceModelDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ModelCode)) return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_Model_Create_ModelCodeNotEmty", message = "Chưa nhập mã model." });
            if (string.IsNullOrWhiteSpace(dto.ModelName)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa nhập tên model." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ được là 0 hoặc 1." });
            var code = dto.ModelCode.Trim().ToUpperInvariant();
            // `Ser_Mst_Model_Create_New20200203` (BizCarSv.Master.cs:2602) và `_Update_New20200203` (:3063) đều gọi `Mst_CarModelStd_CheckDB(Yes, Active)`
            // (BizCarSv.Tab.cs:2902): model phải có trong danh mục chuẩn `Mst_CarModelStd` (⇒ `..._ModelCodeNotFound`) và đang FlagActive=1 (⇒ `..._ModelCodeNotMatched`).
            var stdModel = await db.CarModelStds.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.ModelCode == code);
            if (stdModel is null)
                return Results.BadRequest(new { error = "ErrCarSv.Mst_CarModelStd_CheckDB_ModelCodeNotFound", message = "Model chưa có trong danh mục chuẩn (Mst_CarModelStd).", modelCode = code });
            if (stdModel.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrCarSv.Mst_CarModelStd_CheckDB_ModelCodeNotMatched", message = "Model trong danh mục chuẩn đang ngưng hoạt động.", modelCode = code });
            var now = DateTime.Now;
            var who = (partnerUserCode ?? "system").Trim();
            var ex = await db.ServiceModels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == code);
            if (ex is not null)
            {
                ex.ModelName = dto.ModelName; ex.TradeMarkCode = dto.TradeMarkCode; ex.ProductionCode = dto.ProductionCode; ex.ModelID = dto.ModelID; ex.DealerCode = dto.DealerCode;
                if (!string.IsNullOrWhiteSpace(dto.FlagActive)) ex.FlagActive = dto.FlagActive!;
                ex.IsActive = dto.IsActive ?? ex.FlagActive;
                // #1129 §12: nguồn `_Update_New20200203` (có tham số strIsActive) LUÔN ghi LogLUDateTime/LogLUBy —
                ex.LogLUDateTime = dto.LogLUDateTime ?? now; ex.LogLUBy = dto.LogLUBy ?? who;
                ex.UpdatedAt = now;
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.ModelCode, ex.ModelName, ex.TradeMarkCode, ex.ProductionCode, ex.ModelID, ex.DealerCode, ex.FlagActive, ex.IsActive, ex.CreatedDate, ex.CreatedBy, ex.LogLUDateTime, ex.LogLUBy, ex.CreatedAt, ex.UpdatedAt, updated = true });
            }
            // #1049: Ser_Mst_Model_Create_New20200203 ghi CreatedDate/CreatedBy VÔ ĐIỀU KIỆN lúc tạo.
            var r = new ServiceModel
            {
                OrgId = t.OrgId, ModelCode = code, ModelName = dto.ModelName, TradeMarkCode = dto.TradeMarkCode, ProductionCode = dto.ProductionCode, ModelID = dto.ModelID, DealerCode = dto.DealerCode,
                FlagActive = dto.FlagActive ?? "1", IsActive = dto.IsActive ?? (dto.FlagActive ?? "1"),
                CreatedDate = dto.CreatedDate ?? now, CreatedBy = dto.CreatedBy ?? who,
                // #1129 §12: nguồn Create cũng ghi LogLUDateTime/LogLUBy cùng lúc với Created*.
                LogLUDateTime = dto.LogLUDateTime ?? now, LogLUBy = dto.LogLUBy ?? who,
                CreatedAt = now, UpdatedAt = now
            };
            db.ServiceModels.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.ModelCode, r.ModelName, r.TradeMarkCode, r.ProductionCode, r.ModelID, r.DealerCode, r.FlagActive, r.IsActive, r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, r.CreatedAt, r.UpdatedAt, updated = false });
        }).RequireAuthorization();


        app.MapPost("/api/servicemodels/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            code = code.Trim().ToUpperInvariant();
            var x = await db.ServiceModels.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.ModelCode == code);
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_Model_NotFound", code });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            x.IsActive = x.FlagActive;
            x.UpdatedAt = DateTime.Now;
            // #1129: toggle = gọi _Update_New20200203 đổi strIsActive — hàm nguồn luôn ghi 2 cột nhật ký.
            x.LogLUDateTime = DateTime.Now; x.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { x.ModelCode, flagActive = x.FlagActive, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt });
        }).RequireAuthorization();


        // Nhập model hàng loạt từ Excel (port 1:1 FrmImportModel) — cùng entity.
        // ===== 🔴🔴🔴 #845 MÀN MỚI: XOÁ MODEL XE DỊCH VỤ — `Ser_Mst_Model_*` (`Master.cs`), HAI THẾ HỆ CÙNG SỐNG =====
        // Bảy hàm, đo bằng công thức **đã sửa** của #844 (`sed 's/[[:space:]]//g'`):
        //   `:2349 Create` `29a74da8` (169 dòng, Raise=0, Save=2) · `:2518 Create_New20200203` `02259bf8` (199, Raise=1, Save=3)
        //   `:2843 Update` `37a53945` (151, Raise=0)            · `:2994 Update_New20200203` `7e2bb432` (188, Raise=1, Save=3)
        //   `:3182 Import` `cb5f2746` (246, Raise=3, Save=4)    · `:3428 Import_New20200203` `bff67677` (285, Raise=5, Save=6)
        //   `:2717 Delete` `b8730c17` (126) → `this.CheckModelForDelete(…)`
        //   **3B**: `Delete` và `CheckModelForDelete` (`7f421dc0`) **KHỚP**; `Create`/`Create_New` cho md5 khác nhưng
        //   **diff chuẩn hoá = 0 dòng** ⇒ vẫn là **lệch cách đo**, xem mục ⛔ bên dưới.
        //
        // 🔴🔴🔴 **HAI WEB SERVICE CÙNG TÊN `[WebMethod]`, TRỎ VÀO HAI THÂN HÀM KHÁC NHAU**
        //   `HTCWSCarSv/WSCarSv.asmx.cs:2419` → `_biz.Ser_Mst_Model_Create**_New20200203**`
        //   `HTCWSCarSv/WSCarSv.asmx.cs:2495` → `_biz.Ser_Mst_Model_Update**_New20200203**`
        //   `HTCWSCarSv/WSCarSv.asmx.cs:2533` → `_biz.Ser_Mst_Model_Import**_New20200203**`
        //   `TERP.WSCarSv/App_Code/WSCarSv.cs:2882 / :3136 / :3265` → `_biz.Ser_Mst_Model_{Create,Update,Import}` **bản thường**
        //   ⇒ **Cùng một tên dịch vụ, hai máy chủ WS, hai hành vi khác nhau.** Đây **không** phải "bản cũ chết":
        //     cả hai đều LIVE, chỉ khác **cổng vào**. ⇒ Client gọi vào `TERP.WSCarSv` nhận thế hệ **cũ**.
        //   📌 Khác hẳn khuôn đã biết ở TVAN ("nâng version = clone hàm mới + repoint controller"): ở đó **một** vỏ bọc
        //     được trỏ lại; ở đây **hai vỏ bọc song song** và chỉ **một** được trỏ lại ⇒ bản cũ **không hề chết**.
        //
        // 🔴🔴 **BẢN THƯỜNG THIẾU MỘT CỘT VÀ MỘT GUARD SO VỚI BẢN MỚI**
        //   `Create_New20200203` ghi thêm `dt_Ser_Mst_Model.Rows[0]["**ModelCode**"] = strModelCode` và có cả
        //     `throw CMyException.Raise(…)` khi thiếu `strModelCode`, cộng `Mst_CarModelStd_CheckDB(…, Flag.Yes, Flag.Active)`
        //     (model phải có trong **danh mục chuẩn**).
        //   `Create` bản thường **không ghi `ModelCode`** và **không có guard nào** ⇒ model tạo qua `TERP.WSCarSv`
        //     nằm trong bảng với **`ModelCode` rỗng/NULL** và **không được đối chiếu danh mục chuẩn**.
        //   Bản mới còn mở `_dbDealer` (3 CSDL); bản thường chỉ `_dbMain` + `_dbWH`.
        //
        // 🔴 **`#region // Check:` CỦA BẢN THƯỜNG CHỈ CHỨA `strTDate`** ⇒ rỗng về nghiệp vụ.
        //   ⇒ Đây là **lần thứ BA** liên tiếp gặp khuôn này (#841 `Ser_CustomerCareBth`, #843 `Mst_Param_Create`, nay
        //     `Ser_Mst_Model_Create`). Theo luật "lần thứ ba thì đi tìm hàm làm ĐÚNG" — **đã tìm được ở #844**
        //     (`Ser_MST_CustomerType_*`: cả ba hàm đều có guard thật, và guard xoá tra bảng tham chiếu).
        //     ⇒ Từ nay so cụm master mới với **#844**, không so với cụm rỗng.
        //
        // 🔴🔴 **GUARD ĐỌC MỘT CSDL, LỆNH XOÁ CHẠY TRÊN HAI CSDL KHÁC** — dạng mới, chưa gặp
        //   `Ser_Mst_Model_Delete` gọi `this.CheckModelForDelete(**_dbDealer**, ref …, strModelID, strDealerCode)`
        //   — helper tra `Ser_Car` theo `(ModelID, DealerCode)` **trên DB ĐẠI LÝ** rồi ném `Ser_Mst_Model_Delete_UserAnother`.
        //   Nhưng thân xoá chạy `_dbMain.ExecQuery(…)` và `_dbWH.ExecQuery(…)` — **không hề đụng `_dbDealer`**.
        //   ⇒ Nếu DB đại lý **rỗng / chưa đồng bộ / là đại lý khác**, guard **đi qua**, còn xe đang tham chiếu model
        //     ở Main và WH thành **mồ côi**. Guard và hành động **nhìn hai nguồn dữ liệu khác nhau**.
        //   ⇒ Khác #819 (`SerEngineerDelete` **không có** guard) và khác #844 (`CheckCustomerTypeForDelete` cũng nhận
        //     `dbAction` nhưng **được truyền đúng DB**) — ở đây guard **có mặt nhưng trỏ sai nguồn**.
        // 🔴 **`select @@Identity ModelID`** — **ca thứ HAI** sau #844, cùng khuôn: id lấy xong được gán thẳng vào
        //   `dt_Ser_Mst_Model_WH.Rows[0]["ModelID"]` ⇒ trigger bất kỳ là bản WH lệch id.
        // 🔴 **Từ vựng lạ**: trong `CheckModelForDelete`, biến giữ kết quả `Ser_Car` lại tên `**dtCusType**` —
        //   chép nguyên từ `CheckCustomerTypeForDelete` (#844), quên đổi tên.
        //
        // ⛔ **Tinh chỉnh luật đo của #331**: lần này cả hai phía đều dùng `sed 's/[[:space:]]//g'` mà md5 vẫn khác
        //   (`29a74da8` vs `4c74c50d`) trong khi diff **rỗng**. Nguyên nhân: phía laptop tôi chạy `echo "$B" | sed | md5sum`
        //   (command substitution **cắt newline cuối**), phía 150 chạy `sed -n … | sed | md5sum` (**giữ**).
        //   ⇒ Không chỉ cần **công thức chuẩn hoá đúng**, mà phải là **đúng cùng MỘT đường ống** ở cả hai máy.
        // 📌 Mini: `DELETE /api/servicemodels/{code}` — guard tham chiếu chạy trên **cùng** nguồn dữ liệu với lệnh xoá
        //   (vá lỗi trỏ sai DB của nguồn), và **bắt buộc** `ModelCode` như thế hệ `_New20200203`.
        // ===== 🔴🔴 #848 MÀN MỚI: VỊ TRÍ KHO — `Ser_Mst_Location_{Get,Create,Update,Delete,Import}` =====
        // `BizCarSv.Master.cs`, **cả năm LIVE** (mỗi hàm 4 vỏ bọc). Mini đã có entity `SerMstLocation` (#738)
        // nhưng **chưa có endpoint nào** ⇒ màn mới.
        //   `:6630 Get` `a035214a` · `:6764 Create` `b9707928` (3 SaveData, 1 guard) · `:6955 Delete` `7d061b40`
        //   (**3 Raise, 5 ExecQuery**) · `:7198 Update` `ad4d8c4e` (3 SaveData, 2 guard) · `:7371 Import` `86a07532`
        //   (**6 SaveData**).
        //   **3B**: bốn hàm **KHỚP**; `Delete` lệch (`7d061b40` vs `b3370ddd`) ⇒ **diff chuẩn hoá** theo luật mới:
        //     khác **đúng một dòng** — bản `V20.2023.Release` có thêm `, siso.StockOutNo` trong `select distinct`
        //     của guard phiếu xuất. Cột ấy chỉ nằm trong câu dùng để **đếm sự tồn tại** (`Rows.Count > 0`)
        //     ⇒ **không đổi hành vi**. Ghi đúng mức đó, không phóng đại.
        //
        // ⚪⚪ **`_Delete` Ở ĐÂY LÀ XOÁ MỀM — TÊN HÀM NÓI KHÔNG ĐÚNG VIỆC NÓ LÀM**
        //     `update Ser_MST_Location set IsActive = 0 where (1=1) and LocationID = @LocationID`
        //   ⇒ **Không** có `delete` nào. Suốt các vòng trước, mọi `…_Delete` đọc được (#819, #821, #824, #825, #839,
        //     #841, #843, #847) đều là **xoá cứng**; đây là ca **xoá mềm** đầu tiên. ⇒ Đừng suy nghĩa từ hậu tố tên.
        //   🔴 Và hằng bị viết thành **literal**: `set IsActive = **0**` (số, không nháy) trong khi cả tầng dùng
        //     `TConst.Flag.Inactive = **"0"**` (chuỗi). Cột là kiểu chuỗi ⇒ SQL Server ép ngầm; đúng luật HẰNG ≠ GIÁ TRỊ.
        //
        // 🔴🔴 **THAM SỐ `@DealerCode` ĐƯỢC TRUYỀN NHƯNG CÂU LỆNH KHÔNG HỀ DÙNG**
        //   Cả ba lời gọi (`_dbMain`, `_dbWH`, `_dbDealer`) đều truyền `"@DealerCode", strDealerCode` trong khi
        //   `strSqlDelete` chỉ có `and LocationID = @LocationID`.
        //   ⇒ Tham số **chết** (họ #828), **và** lệnh ghi **không có chiều đại lý** — y như #847 (`SerGroupRepair`).
        //     Khác #847 ở chỗ: ở đây người viết **có ý định** lọc đại lý (đã truyền tham số) nhưng **quên viết mệnh đề**;
        //     ở #847 thì cả guard lẫn lệnh đều không nhắc tới đại lý.
        //
        // 🔴🔴🔴 **GUARD TỒN KHO CHỈ KIỂM ĐÚNG MỘT DÒNG** — `top 1` + `Rows[0]`
        //     `GetTableContents(_dbDealer, "Ser_Inv_StockBalance", "**top 1 ***", "", "LocationID","=",…, "DealerCode","=",…)`
        //     `if (… Rows.Count > 0) { … Convert(dtStockBalance.**Rows[0]**["InStockQuantity"]) … if (> 0) throw }`
        //   ⇒ `Ser_Inv_StockBalance` là tồn kho **theo từng phụ tùng tại từng vị trí** ⇒ một `LocationID` có **nhiều**
        //     dòng. Câu lấy `top 1` **không `ORDER BY`** (#415) rồi chỉ đọc `Rows[0]`.
        //   ⇒ Nếu dòng đầu tiên tình cờ có `InStockQuantity = 0` còn các phụ tùng khác **vẫn còn tồn**, guard **đi qua**
        //     và vị trí bị vô hiệu hoá **dù đang chứa hàng**. Đúng ra phải là `sum(InStockQuantity) > 0` hoặc
        //     `exists (… where InStockQuantity > 0)`.
        //   ⇒ Khác hẳn hai guard anh em ngay bên dưới (phiếu nhập / phiếu xuất) — chúng dùng `select distinct … where`
        //     rồi chỉ xét `Rows.Count > 0` nên **đúng**. ⇒ Trong **cùng một hàm**, hai guard đúng và một guard hỏng.
        //
        // ⚪ **Guard và lệnh ghi NHÌN CÙNG TẬP CSDL**: cả ba guard chạy trên `_dbDealer` (nơi thật sự giữ tồn kho và
        //   phiếu nhập/xuất), còn lệnh `update` chạy trên `_dbMain` + `_dbWH` + `_dbDealer` ⇒ **bao trùm**.
        //   ⇒ Trái với #845 (`Ser_Mst_Model_Delete` guard đọc `_dbDealer` nhưng xoá ở Main+WH, **không** chạm Dealer).
        // 📌 Mini: `GET`/`POST`/`PUT`/`DELETE /api/sermstlocations` — `DELETE` là **xoá mềm** đúng như nguồn, có **lọc**
        //   `DealerCode` (vá tham số chết), và guard tồn kho **cộng gộp mọi dòng** thay vì chỉ đọc dòng đầu.
        // ===== 🔴🔴🔴 #850 MÀN MỚI: DANH MỤC LOẠI ẢNH BẢO HÀNH — `Ser_MST_ROWarrantyPhotoType_{Get, PhotoType_Get}` =====
        // `BizCarSv.Master.cs:10554 _Get` md5 `85d4a7e1` (118 dòng) · `:10672 _PhotoType_Get` md5 `745ba88b` (127).
        // Mỗi hàm **đúng một** vỏ bọc ⇒ LIVE nhưng hẹp. **3B**: cả hai md5 **KHỚP** máy 150.
        // MiniHTC trước đây chỉ có bảng **chi tiết** `ROWarrantyTypePhoto`, **thiếu hẳn danh mục gốc** ⇒ §12 đủ bốn chỗ.
        //
        // 🔴🔴🔴 **`BuildClause` LỌC SAI CỘT — VÀ HÀM ANH EM CHỨNG MINH ĐIỀU ĐÓ**
        //   `Ser_MST_ROWarrantyPhotoType_Get`:
        //     `BuildClause("and", "t.**ROMSID**", str**ROWPTCode**List, "@p", ref alParamsCoupleSql)`
        //   `Ser_MST_ROWarrantyPhotoType_PhotoType_Get` (ngay dưới, **cùng tên biến**):
        //     `BuildClause("and", "t.**ROWPTCode**", str**ROWPTCode**List, "@p", ref alParamsCoupleSql)`
        //   ⇒ Tham số tên `strROWPTCodeList` (danh sách **mã loại ảnh**) nhưng hàm thứ nhất đem lọc cột `ROMSID` —
        //     **`ROMSID` là khoá của `Ser_MST_ROMaintanceSetting`** (bảng mốc bảo dưỡng, chính là màn #846),
        //     **không** thuộc nghiệp vụ loại ảnh. Đây là **tên cột chép từ hàm khác**.
        //   ⇒ Hai kết cục, **không có kết cục nào là hành vi mong muốn**:
        //     · caller truyền danh sách **rỗng** ⇒ `BuildClause` trả `""` (đúng ngữ nghĩa đã chứng minh ở #832) ⇒
        //       **bộ lọc biến mất**, câu trả về **toàn bộ danh mục**;
        //     · caller truyền danh sách **khác rỗng** ⇒ SQL tham chiếu cột `ROMSID` trên bảng loại ảnh ⇒ **lỗi thô**
        //       `Invalid column name` (nếu bảng không có cột đó), hoặc lọc theo **một cột hoàn toàn khác nghĩa**.
        //   ⇒ Cùng họ #410 (`BuildClause` nuốt điều kiện) nhưng **nặng hơn**: ở #410 điều kiện **mất**; ở đây nó **trỏ nhầm bảng**.
        //
        // 🔴🔴 **`inner join` VÀO DANH MỤC + LỌC `FlagActive` ⇒ MẤT DÒNG KHI ĐỌC** (#410)
        //   `_PhotoType_Get` gom `Ser_MST_ROWarrantyType_PhotoType` vào `#tmpsmrowpt` rồi:
        //     `inner join Ser_MST_ROWarrantyPhotoType f on tmpsmrowpt.ROWPTCode = f.ROWPTCode`
        //     `where (1=1) and f.FlagActive = '1'`
        //   ⇒ Một loại ảnh **bắt buộc** đã cấu hình cho loại bảo hành sẽ **biến mất khỏi checklist** nếu mã của nó
        //     bị **vô hiệu hoá** (hoặc bị xoá) trong danh mục. Danh sách yêu cầu **tự ngắn lại, im lặng** —
        //     kỹ thuật viên không bị đòi tấm ảnh đó nữa, và hồ sơ bảo hành vẫn "đủ".
        //   ⇒ Đúng luật "`join` vào bảng danh mục = mất dữ liệu khi ĐỌC"; đúng ra là `left join` + hiển thị mã trần.
        //
        // 🔴 **BẢNG TẠM VÒNG VO KHÔNG LÀM GÌ** (giống #842): `select t.* into #tmpsmrowpt … ; select tmpsmrowpt.*`
        //   `from #tmpsmrowpt where (1=1);` ở hàm `_Get` — bảng tạm được tạo rồi đọc lại **nguyên vẹn, không lọc thêm**,
        //   tương đương một câu `select` duy nhất.
        // 🔴 **KỶ LUẬT KHOÁ TRỘN LẪN TRONG CÙNG MỘT LÔ LỆNH**: câu đọc bảng gốc dùng `with (nolock)` (**đọc bẩn**),
        //   câu đọc bảng tạm lại mang dấu `--//[mylock]`. Hai chế độ khoá đối lập cách nhau bốn dòng.
        // 🔴 `and f.FlagActive = '1'` — **literal**, trong khi tầng có `TConst.Flag.Active` (HẰNG ≠ GIÁ TRỊ).
        // 📌 Mini: `GET`/`POST /api/rowarrantyphototypes` (danh mục gốc) và `GET /api/rowarrantytypes/{id}/phototypes`
        //   dùng **`left join`** để **không nuốt** loại ảnh vắng danh mục, và lọc **đúng cột** `ROWPTCode`.
        app.MapGet("/api/rowarrantyphototypes", async (AppDbContext db, ITenantContext t, string? code, bool? all) =>
        {
            var c = (code ?? "").Trim();
            var items = await db.RoWarrantyPhotoTypes.Where(x => x.OrgId == t.OrgId)
                .Where(x => c.Length == 0 || x.ROWPTCode == c)
                .Where(x => all == true || x.FlagActive == "1")
                .OrderBy(x => x.ROWPTCode)
                .Select(x => new { x.Id, x.ROWPTCode, x.ROWPTName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                sourceFiltersWrongColumn = "#850: Ser_MST_ROWarrantyPhotoType_Get goi BuildClause(and, t.ROMSID, strROWPTCodeList, @p, ref alParamsCoupleSql) — tham so ten strROWPTCodeList (danh sach MA LOAI ANH) nhung dem loc cot ROMSID, von la khoa cua Ser_MST_ROMaintanceSetting (bang moc bao duong, chinh la man #846). Ham ANH EM ngay duoi dung CUNG TEN BIEN nhung loc t.ROWPTCode => chung minh day la TEN COT CHEP TU HAM KHAC",
                twoOutcomesNeitherIsIntended = "hai ket cuc, KHONG co ket cuc nao la hanh vi mong muon: (1) caller truyen danh sach RONG => BuildClause tra chuoi rong (ngu nghia da chung minh o #832) => BO LOC BIEN MAT, cau tra ve TOAN BO danh muc; (2) caller truyen danh sach khac rong => SQL tham chieu cot ROMSID tren bang loai anh => loi tho Invalid column name, hoac loc theo MOT COT HOAN TOAN KHAC NGHIA. Cung ho #410 nhung NANG HON: o #410 dieu kien MAT, o day no TRO NHAM BANG",
                pointlessTempTable850 = "select t.* into #tmpsmrowpt ... ; select tmpsmrowpt.* from #tmpsmrowpt where (1=1); — bang tam duoc tao roi doc lai NGUYEN VEN, khong loc them, tuong duong mot cau select duy nhat (giong #842)",
                mixedLockingDiscipline = "KY LUAT KHOA TRON LAN TRONG CUNG MOT LO LENH: cau doc bang goc dung with (nolock) (DOC BAN) con cau doc bang tam lai mang dau --//[mylock]. Hai che do khoa doi lap cach nhau bon dong",
                twoMachinesVerified850 = "md5 chuan hoa KHOP may 150: _Get 85d4a7e1, _PhotoType_Get 745ba88b",
            });
        }).RequireAuthorization();


        app.MapPost("/api/rowarrantyphototypes", async (RoWarrantyPhotoTypeDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var c = (dto.ROWPTCode ?? "").Trim().ToUpperInvariant();
            if (c.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Thiếu mã loại ảnh bảo hành (ROWPTCode)." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ được là 0 hoặc 1." });
            var row = await db.RoWarrantyPhotoTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ROWPTCode == c);
            var now = DateTime.Now;
            var by = (partnerUserCode ?? "system").Trim();
            var isNew = row is null;
            if (row is null) { row = new RoWarrantyPhotoType { OrgId = t.OrgId, ROWPTCode = c, FlagActive = "1" }; db.RoWarrantyPhotoTypes.Add(row); }
            if (isNew) { row.CreatedDate = now; row.CreatedBy = by; }
            row.LogLUDateTime = now; row.LogLUBy = by; row.UpdatedAt = now;
            if (dto.ROWPTName != null) row.ROWPTName = dto.ROWPTName;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ROWPTCode, row.ROWPTName, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/rowarrantyphototypes/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.RoWarrantyPhotoTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ROWPTCode == c);
            if (row is null) return Results.NotFound(new { code = c, error = "ErrCarSv.Ser_MST_ROWarrantyPhotoType_NotFound" });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            var now = DateTime.Now;
            row.UpdatedAt = now;
            row.LogLUDateTime = now;
            row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ROWPTCode, row.ROWPTName, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/rowarrantyphototypes/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.RoWarrantyPhotoTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ROWPTCode == c);
            if (row is null) return Results.NotFound(new { code = c, error = "ErrCarSv.Ser_MST_ROWarrantyPhotoType_NotFound" });
            db.RoWarrantyPhotoTypes.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();


        app.MapGet("/api/rowarrantytypes/{id:long}/phototypes", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var links = await db.ROWarrantyTypePhotos
                .Where(x => x.OrgId == t.OrgId && x.ROWarrantyTypeId == id)
                .Select(x => new { x.Id, x.ROWPTCode, x.ROWPTName }).ToListAsync();
            var codes = links.Select(x => x.ROWPTCode).Distinct().ToList();
            var cat = await db.RoWarrantyPhotoTypes
                .Where(x => x.OrgId == t.OrgId && codes.Contains(x.ROWPTCode))
                .Select(x => new { x.ROWPTCode, x.ROWPTName, x.FlagActive }).ToListAsync();
            var map = cat.GroupBy(x => x.ROWPTCode).ToDictionary(g => g.Key, g => g.First());
            // LEFT JOIN: khong nuot loai anh vang danh muc hoac da vo hieu hoa (nguon dung inner join + FlagActive = 1).
            var items = links.Select(l =>
            {
                map.TryGetValue(l.ROWPTCode, out var m);
                return new
                {
                    l.Id, l.ROWPTCode,
                    name = m?.ROWPTName ?? l.ROWPTName,
                    inCatalog = m != null,
                    catalogFlagActive = m?.FlagActive,
                    sourceWouldDrop = m == null || m.FlagActive != "1",
                };
            }).ToList();
            return Results.Ok(new
            {
                roWarrantyTypeId = id, count = items.Count, items,
                rowsSourceWouldDrop = items.Count(x => x.sourceWouldDrop),
                sourceInnerJoinsCatalogAndFiltersActive = "#850: _PhotoType_Get gom Ser_MST_ROWarrantyType_PhotoType vao #tmpsmrowpt roi inner join Ser_MST_ROWarrantyPhotoType f on tmpsmrowpt.ROWPTCode = f.ROWPTCode where (1=1) and f.FlagActive = 1 => mot loai anh BAT BUOC da cau hinh cho loai bao hanh se BIEN MAT khoi checklist neu ma cua no bi vo hieu hoa (hoac bi xoa) trong danh muc. Danh sach yeu cau TU NGAN LAI, IM LANG — ky thuat vien khong bi doi tam anh do nua va ho so bao hanh van du. Dung luat join vao bang danh muc = mat du lieu khi DOC (#410); dung ra la left join + hien thi ma tran",
                literalInsteadOfConstant850 = "and f.FlagActive = 1 la LITERAL trong khi tang co TConst.Flag.Active (HANG khac GIA TRI)",
            });
        }).RequireAuthorization();

        app.MapGet("/api/sermstlocations", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? stockNo, bool? all) =>
        {
            var dl = (dealerCode ?? "").Trim();
            var sn = (stockNo ?? "").Trim();
            var items = await db.SerMstLocations.Where(x => x.OrgId == t.OrgId)
                .Where(x => dl.Length == 0 || x.DealerCode == dl)
                .Where(x => sn.Length == 0 || x.StockNo == sn)
                .Where(x => all == true || x.IsActive == "1")
                .OrderBy(x => x.LocationCode)
                .Select(x => new { x.Id, x.LocationID, x.LocationCode, x.LocationName, x.StockNo, x.DealerCode, x.IsActive,
                    x.LocationHight, x.LocationSurface, x.LocationType,   // #937
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
                    x.CreatedAt, x.UpdatedAt })   // #1315 #Round156 §12
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/sermstlocations/{locationId}", async (string locationId, AppDbContext db, ITenantContext t) =>
        {
            var id = (locationId ?? "").Trim();
            var row = await db.SerMstLocations.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LocationID == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_Location_NotExist", locationId = id });
            return Results.Ok(new
            {
                row.Id, row.LocationID, row.LocationCode, row.LocationName, row.StockNo, row.DealerCode, row.IsActive,
                row.LocationHight, row.LocationSurface, row.LocationType,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt
            });
        }).RequireAuthorization();


        // ===== 🔴 #1516 `Ser_Mst_Location_Get` (LIVE, `HTCWSCarSv/WSCarSv.asmx.cs:4843`) — GET DANH MỤC VỊ TRÍ KHO =====
        // Nguồn `BizCarSv.Master.cs:6630` — `select t.* from Ser_Mst_Location t` với 6 bộ lọc:
        //   `t.LocationID` (list `|`) · `t.LocationCode` (list `|`) · `t.DealerCode` (list `|`) ·
        //   `t.LocationName` **LIKE** · `t.LocationType` (list `|`) · `t.IsActive` (list `|`).
        // ⚠️ Route `/api/sermstlocations` (port từ WinForm `FrmLocationCreate`) chỉ lọc dealerCode/stockNo/all —
        //   KHÔNG có LocationIDList/LocationCodeList/LocationNamePattern(LIKE)/LocationTypeList ⇒ đây là GAP thật.
        // 📌 §12: entity `SerMstLocation` đã đủ cột (t.* = cả bảng) — không thêm field mới.
        app.MapGet("/api/serlocations/get", async (AppDbContext db, ITenantContext t,
            string? locationIdList, string? locationCodeList, string? dealerCodeList,
            string? locationNamePattern, string? locationTypeList, string? isActiveList) =>
        {
            var qry = db.SerMstLocations.Where(x => x.OrgId == t.OrgId);
            // BuildClauseConditionList("and", "t.LocationID", strLocationIDList, "|") — danh sách phân tách bằng '|'.
            if (!string.IsNullOrWhiteSpace(locationIdList))
            {
                var ids = locationIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.LocationID != null && ids.Contains(x.LocationID));
            }
            if (!string.IsNullOrWhiteSpace(locationCodeList))
            {
                var codes = locationCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.LocationCode != null && codes.Contains(x.LocationCode));
            }
            if (!string.IsNullOrWhiteSpace(dealerCodeList))
            {
                var dlrs = dealerCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.DealerCode != null && dlrs.Contains(x.DealerCode));
            }
            // BuildClauseConditionSingle("and", "t.LocationName", "like", …) — LIKE, không phải khớp chính xác.
            if (!string.IsNullOrWhiteSpace(locationNamePattern)) qry = qry.Where(x => x.LocationName != null && x.LocationName.Contains(locationNamePattern!));
            if (!string.IsNullOrWhiteSpace(locationTypeList))
            {
                var types = locationTypeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.LocationType != null && types.Contains(x.LocationType));
            }
            if (!string.IsNullOrWhiteSpace(isActiveList))
            {
                var act = isActiveList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => act.Contains(x.IsActive));
            }
            var items = await qry.OrderBy(x => x.LocationCode)
                .Select(x => new { x.Id, x.LocationID, x.LocationCode, x.LocationName, x.StockNo, x.DealerCode, x.IsActive,
                    x.LocationHight, x.LocationSurface, x.LocationType,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1516 = "#1516: Ser_Mst_Location_Get — BizCarSv.Master.cs:6630, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:4843",
                echoAllColumnsFromStar = "#1516: nguon SELECT t.* => moi cot Ser_Mst_Location phai co o GET (bai hoc #539)" });
        }).RequireAuthorization();


        // ===== 🔴 #1523 `SerLocationGet` (LIVE, `BizCarSv.Inventory.Master.cs:1065`, WS `HTCWSCarSv/WSCarSv.asmx.cs:13935`) =====
        // Nguồn `SELECT loc.* FROM Ser_Mst_Location loc` với **TÁM** bộ lọc dạng DANH SÁCH `|` (`BuildClause`):
        //   `loc.LocationID` · `loc.LocationCode` · `loc.DealerCode` · `loc.LocationName` · `loc.LocationType` ·
        //   `loc.LocationSurface` · `loc.LocationHight` · `loc.IsActive`.
        // ⚠️ KHÁC `Ser_Mst_Location_Get` (route `/api/serlocations/get` ở trên, Master.cs:6630): hàm đó chỉ có 6 bộ lọc
        //   (LocationID/Code/DealerCode/Name LIKE/Type/IsActive) và `LocationName` là **LIKE**; hàm NÀY có thêm
        //   `LocationSurface` + `LocationHight` và `LocationName` là **khớp danh sách** (không LIKE). Đây là GAP thật.
        // 3B: hai cây nguồn (V20 vs V20.2023.Release) — thân hàm md5 KHỚP (1865e6c5).
        app.MapGet("/api/serlocations/getbyfilter", async (AppDbContext db, ITenantContext t,
            string? locationIdList, string? locationCodeList, string? dealerCodeList, string? locationNameList,
            string? locationTypeList, string? locationSurfaceList, string? locationHightList, string? isActiveList) =>
        {
            var qry = db.SerMstLocations.Where(x => x.OrgId == t.OrgId);
            // BuildClause("and", "loc.<col>", <list>, "@p") — mọi bộ lọc đều là danh sách phân tách bằng '|'.
            if (!string.IsNullOrWhiteSpace(locationIdList))
            {
                var v = locationIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.LocationID != null && v.Contains(x.LocationID));
            }
            if (!string.IsNullOrWhiteSpace(locationCodeList))
            {
                var v = locationCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.LocationCode != null && v.Contains(x.LocationCode));
            }
            if (!string.IsNullOrWhiteSpace(dealerCodeList))
            {
                var v = dealerCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.DealerCode != null && v.Contains(x.DealerCode));
            }
            if (!string.IsNullOrWhiteSpace(locationNameList))
            {
                var v = locationNameList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.LocationName != null && v.Contains(x.LocationName));
            }
            if (!string.IsNullOrWhiteSpace(locationTypeList))
            {
                var v = locationTypeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.LocationType != null && v.Contains(x.LocationType));
            }
            if (!string.IsNullOrWhiteSpace(locationSurfaceList))
            {
                var v = locationSurfaceList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.LocationSurface != null && v.Contains(x.LocationSurface));
            }
            if (!string.IsNullOrWhiteSpace(locationHightList))
            {
                var v = locationHightList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.LocationHight != null && v.Contains(x.LocationHight));
            }
            if (!string.IsNullOrWhiteSpace(isActiveList))
            {
                var v = isActiveList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => v.Contains(x.IsActive));
            }
            var items = await qry.OrderBy(x => x.LocationCode)
                .Select(x => new { x.Id, x.LocationID, x.LocationCode, x.LocationName, x.StockNo, x.DealerCode, x.IsActive,
                    x.LocationHight, x.LocationSurface, x.LocationType,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1523 = "#1523: SerLocationGet — BizCarSv.Inventory.Master.cs:1065, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:13935",
                differsFromSerMstLocationGet = "#1523: KHAC Ser_Mst_Location_Get (Master.cs:6630, route /api/serlocations/get): ham nay co THEM LocationSurface + LocationHight va LocationName khop DANH SACH (khong LIKE)",
                twoTreesMatch = "3B: than ham SerLocationGet md5 KHOP giua V20 va V20.2023.Release (1865e6c5)" });
        }).RequireAuthorization();


        app.MapPost("/api/sermstlocations", async (SerMstLocationDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var lc = (dto.LocationCode ?? "").Trim().ToUpperInvariant();
            if (lc.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa nhập mã vị trí kho." });
            var dl = (dto.DealerCode ?? "").Trim();
            if (dl.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa chọn đại lý." });
            if (!string.IsNullOrWhiteSpace(dto.IsActive) && dto.IsActive != "0" && dto.IsActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "IsActive chỉ được là 0 hoặc 1." });
            var dup = await db.SerMstLocations.AnyAsync(x => x.OrgId == t.OrgId && x.LocationCode == lc && x.DealerCode == dl);
            if (dup) return Results.Conflict(new { error = "ErrCarSv.Ser_Mst_LocationCodeExist", locationCode = lc, dealerCode = dl });
            // #1070: Ser_Mst_Location_Create ghi VÔ ĐIỀU KIỆN CreatedDate/CreatedBy/LogLUDateTime/LogLUBy.
            var by1070 = (partnerUserCode ?? "system").Trim(); var now1070 = DateTime.Now;
            var row = new SerMstLocation
            {
                OrgId = t.OrgId, LocationCode = lc, LocationName = dto.LocationName,
                StockNo = dto.StockNo, DealerCode = dl, IsActive = dto.IsActive ?? "1",
                LocationID = (dto.LocationID ?? lc),
                // #937 §12: Ser_Mst_Location_Create ghi ca ba cot nay, port cu bo sot.
                LocationHight = dto.LocationHight, LocationSurface = dto.LocationSurface, LocationType = dto.LocationType,
                CreatedDate = dto.CreatedDate ?? now1070, CreatedBy = dto.CreatedBy ?? by1070,
                LogLUDateTime = dto.LogLUDateTime ?? now1070, LogLUBy = dto.LogLUBy ?? by1070,
                CreatedAt = now1070, UpdatedAt = now1070
            };
            db.SerMstLocations.Add(row); await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.LocationID, row.LocationCode, row.LocationName, row.StockNo, row.DealerCode, row.IsActive,
                row.LocationHight, row.LocationSurface, row.LocationType,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPut("/api/sermstlocations/{locationId}", async (string locationId, SerMstLocationDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var id = (locationId ?? "").Trim();
            var row = await db.SerMstLocations.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LocationID == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_Location_NotExist", locationId = id });
            if (!string.IsNullOrWhiteSpace(dto.IsActive) && dto.IsActive != "0" && dto.IsActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "IsActive chỉ được là 0 hoặc 1." });
            if (!string.IsNullOrWhiteSpace(dto.LocationName)) row.LocationName = dto.LocationName;
            if (!string.IsNullOrWhiteSpace(dto.StockNo)) row.StockNo = dto.StockNo;
            if (!string.IsNullOrWhiteSpace(dto.IsActive)) row.IsActive = dto.IsActive!;
            // #937 §12: Ser_Mst_Location_Update ghi ca ba cot nay (moi cot dung dung bien cua no, KHONG co bug), port cu bo sot.
            if (dto.LocationHight is not null) row.LocationHight = dto.LocationHight;
            if (dto.LocationSurface is not null) row.LocationSurface = dto.LocationSurface;
            if (dto.LocationType is not null) row.LocationType = dto.LocationType;
            // #1070: Ser_Mst_Location_Update ghi LogLUDateTime/LogLUBy (KHÔNG ghi lại CreatedDate/CreatedBy).
            row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = dto.LogLUDateTime ?? DateTime.Now; row.LogLUBy = dto.LogLUBy ?? (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.LocationID, row.LocationCode, row.LocationName, row.StockNo, row.DealerCode, row.IsActive,
                row.LocationHight, row.LocationSurface, row.LocationType,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/sermstlocations/{locationId}/toggle", async (string locationId, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var id = (locationId ?? "").Trim();
            var row = await db.SerMstLocations.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LocationID == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_Location_NotExist", locationId = id });
            row.IsActive = row.IsActive == "1" ? "0" : "1";
            row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.LocationID, isActive = row.IsActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        // ===== 🔴🔴 #937b `Ser_Mst_Location_Import` (LIVE, `BizCarSv.Master.cs:7371`) — NHẬP HÀNG LOẠT, CHƯA CÓ =====
        // Nguồn nhận DataSet Excel (`LOCATIONCODE`/`LOCATIONNAME`/`LOCATIONHIGHT`/`LOCATIONSURFACE`/`LOCATIONTYPE`/
        // `STOCKNO`), upsert theo `(LocationCode, DealerCode)`.
        // 🔴🔴 **BUG COPY-PASTE CỦA NGUỒN — CHỈ Ở `_Import`, KHÔNG có ở `_Create`/`_Update` trần**: cả ba nhánh
        // `if (!StringUtils.IsEmpty(strLocationHight))` đều dùng CHUNG biến `strLocationHight` để quyết định có ghi
        // `LOCATIONHIGHT` **và** `LOCATIONSURFACE` **và** `LOCATIONTYPE` hay không — hai cột sau lẽ ra phải tự kiểm tra
        // biến của CHÍNH NÓ (`strLocationSuface`/`strLocationType`). Hậu quả: nếu dòng Excel có `LOCATIONHIGHT` rỗng
        // nhưng `LOCATIONSURFACE`/`LOCATIONTYPE` có giá trị, CẢ HAI vẫn bị ghi `NULL` theo nhánh else của Height.
        // Áp luật "port dòng ACTIVE": giữ NGUYÊN lỗi này (không tự sửa), ghi rõ trong response để không ai tưởng nhầm.
        app.MapPost("/api/sermstlocations/import", async (List<SerMstLocationImportRowDto> rows, string? dealerCode,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // Nguồn `Ser_Mst_Location_Import` (BizCarSv.Master.cs:7425): `ds_Location == null || Tables.Count == 0` ⇒ `Ser_MST_Location_Import_TableNotFound`.
            // JSON không có "DataSet không bảng": coi body null/mảng rỗng là tương đương (diễn giải của Mini, không phải dòng nguồn).
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_Location_Import_TableNotFound", message = "Không có dữ liệu import vị trí kho." });
            var dl = (dealerCode ?? "").Trim();
            var saved = new List<object>();
            foreach (var row in rows)
            {
                var lc = (row.LocationCode ?? "").Trim().ToUpperInvariant();
                if (lc.Length == 0) continue;
                var heightEmpty = string.IsNullOrEmpty(row.LocationHight);   // biến DUY NHẤT quyết định cả ba cột — đúng bug nguồn
                var r = await db.SerMstLocations.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LocationCode == lc && x.DealerCode == dl);
                // #1183 SUA BUG THAT: nguon Ser_Mst_Location_Import (BizCarSv.Master.cs:7371+127-131 tao,
                // +213-215 sua) ghi du 4 cot nhat ky khi tao va cap LogLUDateTime/LogLUBy khi sua — port cu
                // chua tung dong cot nao.
                var by1183 = (partnerUserCode ?? "system").Trim(); var now1183 = DateTime.Now;
                var isNewLoc1183 = r is null;
                if (r is null) { r = new SerMstLocation { OrgId = t.OrgId, LocationCode = lc, DealerCode = dl, LocationID = lc, CreatedAt = now1183, UpdatedAt = now1183 }; db.SerMstLocations.Add(r); }
                if (isNewLoc1183) { r.CreatedDate = now1183; r.CreatedBy = by1183; }
                r.LogLUDateTime = now1183; r.LogLUBy = by1183;
                r.UpdatedAt = now1183;
                r.LocationName = row.LocationName;
                r.LocationHight = heightEmpty ? null : row.LocationHight;
                r.LocationSurface = heightEmpty ? null : row.LocationSurface;      // bug nguồn: gate theo Height, không theo Surface
                r.LocationType = heightEmpty ? null : row.LocationType;            // bug nguồn: gate theo Height, không theo Type
                r.StockNo = string.IsNullOrEmpty(row.StockNo) ? null : row.StockNo;
                r.IsActive = "1";
                saved.Add(new { r.LocationCode, r.LocationHight, r.LocationSurface, r.LocationType });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { savedCount = saved.Count, saved,
                sourceCopyPasteBug = "Ser_Mst_Location_Import (BizCarSv.Master.cs:7371): ca ba nhanh if (!IsEmpty(strLocationHight)) deu dung CHUNG bien Height, khong tu kiem bien cua chinh no (Surface/Type) — giu nguyen dung 'port dong ACTIVE', KHONG tu sua" });
        }).RequireAuthorization();


        app.MapDelete("/api/sermstlocations/{locationId}", async (string locationId, AppDbContext db,
            ITenantContext t, string? dealerCode) =>
        {
            var id = (locationId ?? "").Trim();
            var dl = (dealerCode ?? "").Trim();
            // Va THAM SO CHET cua nguon: loc CA DealerCode, khong chi LocationID.
            var row = await db.SerMstLocations.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LocationID == id
                && (dl.Length == 0 || x.DealerCode == dl));
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_Location_NotExist", locationId = id, dealerCode = dl });
            // 3 guard của `Ser_Mst_Location_Delete` (BizCarSv.Master.cs:6990-7120), thứ tự nguồn, mỗi guard CHỈ đọc DÒNG ĐẦU (`top 1`/`Rows[0]`):
            //  1) còn tồn kho tại vị trí (Ser_Inv_StockBalance.InStockQuantity > 0)        ⇒ `Ser_Location_AvaiableQuantityBalance`
            //  2) còn dòng phiếu NHẬP (phiếu Status không phải 4/5) có ActualLocationID này, Quantity > 0 ⇒ `Ser_Location_AvaiableStockInDetail`
            //  3) còn dòng phiếu XUẤT (phiếu Status không phải 4/5) tương tự                ⇒ `Ser_Location_AvaiableStockOutDetail`
            // Trước đây xoá mềm thẳng, bỏ qua cả ba. Nguồn lọc theo đại lý của vị trí.
            var locDealer = row.DealerCode;
            var firstBal = await db.SerInvStockBalances.Where(b => b.OrgId == t.OrgId && b.LocationID == id && b.DealerCode == locDealer)
                .OrderBy(b => b.Id).FirstOrDefaultAsync();
            if (firstBal is not null && firstBal.InStockQuantity > 0)
                return Results.BadRequest(new { error = "Vị trí còn tồn kho, không xoá được.", code = "Ser_Location_AvaiableQuantityBalance", locationId = id });
            var firstIn = await (from l in db.PartStockInLines join h in db.PartStockIns on l.StockInId equals h.Id
                                 where l.OrgId == t.OrgId && h.OrgId == t.OrgId && h.Status != "4" && h.Status != "5" && l.DealerCode == locDealer && l.ActualLocationID == id
                                 orderby l.Id select new { h.StockInNo, l.Quantity }).FirstOrDefaultAsync();
            if (firstIn is not null && firstIn.Quantity > 0)
                return Results.BadRequest(new { error = "Vị trí còn phiếu nhập chưa hoàn tất, không xoá được.", code = "Ser_Location_AvaiableStockInDetail", stockInNo = firstIn.StockInNo });
            var firstOut = await (from l in db.PartStockOutLines join h in db.PartStockOuts on l.StockOutId equals h.Id
                                  where l.OrgId == t.OrgId && h.OrgId == t.OrgId && h.Status != "4" && h.Status != "5" && l.DealerCode == locDealer && l.ActualLocationID == id
                                  orderby l.Id select new { h.StockOutNo, l.Quantity }).FirstOrDefaultAsync();
            if (firstOut is not null && firstOut.Quantity > 0)
                return Results.BadRequest(new { error = "Vị trí còn phiếu xuất chưa hoàn tất, không xoá được.", code = "Ser_Location_AvaiableStockOutDetail", stockOutNo = firstOut.StockOutNo });
            row.IsActive = "0";   // XOA MEM, dung nhu nguon (update set IsActive = 0)
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                locationId = id, isActive = row.IsActive, softDeleted = true,
                sourceDeleteIsActuallySoftDelete = "#848: than ham Ser_Mst_Location_Delete la update Ser_MST_Location set IsActive = 0 where (1=1) and LocationID = @LocationID — KHONG co delete nao. Suot cac vong truoc, moi ..._Delete doc duoc (#819, #821, #824, #825, #839, #841, #843, #847) deu la XOA CUNG; day la ca XOA MEM dau tien => dung suy nghia tu hau to ten ham",
                sourceUsesLiteralInsteadOfConstant = "set IsActive = 0 (SO, khong nhay) trong khi ca tang dung TConst.Flag.Inactive = chuoi 0; cot la kieu chuoi nen SQL Server ep ngam — dung luat HANG khac GIA TRI",
                sourcePassesDeadDealerParam = "CA BA loi goi (_dbMain, _dbWH, _dbDealer) deu truyen @DealerCode, strDealerCode trong khi strSqlDelete CHI co and LocationID = @LocationID => tham so CHET (ho #828) VA lenh ghi KHONG co chieu dai ly. Khac #847 o cho: o day nguoi viet CO Y DINH loc dai ly (da truyen tham so) nhung QUEN viet menh de; o #847 ca guard lan lenh deu khong nhac toi dai ly",
                stockGuardChecksOnlyOneRow = "GUARD TON KHO CHI KIEM DUNG MOT DONG: GetTableContents(_dbDealer, Ser_Inv_StockBalance, top 1 *, rong, LocationID, =, ..., DealerCode, =, ...) roi chi doc Rows[0][InStockQuantity]. Ser_Inv_StockBalance la ton kho THEO TUNG PHU TUNG tai tung vi tri => mot LocationID co NHIEU dong; top 1 KHONG ORDER BY (#415). Neu dong dau tinh co co InStockQuantity = 0 con cac phu tung khac VAN CON TON thi guard DI QUA va vi tri bi vo hieu hoa du dang chua hang. Dung ra phai la sum(InStockQuantity) > 0 hoac exists (... where InStockQuantity > 0)",
                twoSiblingGuardsInSameFunctionAreCorrect = "AM TINH: hai guard anh em ngay ben duoi (phieu nhap / phieu xuat) dung select distinct ... where roi chi xet Rows.Count > 0 nen DUNG => trong CUNG MOT HAM, hai guard dung va mot guard hong",
                guardsAndWriteSeeSameDbSet = "AM TINH: ca ba guard chay tren _dbDealer (noi that su giu ton kho va phieu nhap/xuat), con lenh update chay tren _dbMain + _dbWH + _dbDealer => BAO TRUM. Trai voi #845 (Ser_Mst_Model_Delete guard doc _dbDealer nhung xoa o Main+WH, KHONG cham Dealer)",
                twoMachinesDiffOneLine848 = "3B: bon ham KHOP; Delete lech (7d061b40 vs b3370ddd) nen DIFF CHUAN HOA theo luat #331: khac DUNG MOT DONG — ban V20.2023.Release co them , siso.StockOutNo trong select distinct cua guard phieu xuat. Cot ay chi nam trong cau dung de DEM SU TON TAI (Rows.Count > 0) => KHONG doi hanh vi",
            });
        }).RequireAuthorization();

        // ===== 🔴🔴🔴 #846 MÀN MỚI: THIẾT LẬP MỐC BẢO DƯỠNG THEO KM — `Ser_MST_ROMaintanceSetting_{Get,Save}` =====
        // `BizCarSv.Master.cs:10121 Get` md5 `0fff7da7` (121 dòng) · `:10242 Save` md5 `2cbe74b7` (**312 dòng**,
        // `Raise`=2, `SaveData`=3, `ExecQuery`=4). Vỏ bọc LIVE: `HTCWSCarSv/WSCarSv.asmx.cs:27725` và `:27755`.
        // **3B**: cả hai md5 **KHỚP** máy 150. Mini **chưa hề có** bảng này ⇒ §12 đủ bốn chỗ.
        //
        // 🔴🔴🔴 **GIÁ TRỊ CỦA CLIENT ĐƯỢC NHÚNG THẲNG VÀO SQL, TRONG DẤU NHÁY**
        //     `… where (1=1) and t.ROMSID = '**@strROMSID**'` + `StringUtils.Replace(…, "@strROMSID",`
        //     `    dt_…_Input.Rows[i]["ROMSID"].ToString())`
        //   ⇒ Đây **không** phải tham số: `@strROMSID` nằm **trong cặp nháy đơn** và bị thay bằng `Replace` chuỗi.
        //     Giá trị đến từ **DataSet do client gửi lên** ⇒ **bề mặt SQL injection**.
        //   ⇒ Cùng họ cảnh báo `[BAKE-PARAM-MIX]` đã ghi, nhưng ở đây **không có** trộn param — là **bake thuần**,
        //     nên không có guard nào chết câm; thứ hỏng là **ranh giới dữ liệu/mã lệnh**.
        //   📌 Đối chiếu: chính hàm này ở khối sau lại dùng **đúng** tham số — `_dbMain.ExecQuery(strSql_Get_Ser_ROWW_Main,`
        //     `"@ROMSID", iROMSID)` ⇒ **hai cách viết đối lập cách nhau chưa tới 100 dòng trong CÙNG một hàm**.
        //
        // 🔴🔴 **`Rows[0]` TRẦN, VÀ NHÁNH ĐƯỢC CHỌN CHỈ BẰNG SỰ TỒN TẠI CỦA CỘT**
        //   Nhánh SỬA được chọn bởi `if (dt_…_Input.Columns.Contains("ROMSID"))` — tức chỉ cần **CÓ CỘT**, bất kể
        //   giá trị rỗng hay không tồn tại trong DB. Ngay trong nhánh đó: `DataRow dr = dt_…_Get.**Rows[0]**;`
        //   **không** kiểm `Rows.Count`.
        //   ⇒ Client gửi một dòng **mới** trong `DataSet` vốn có sẵn cột `ROMSID` ⇒ câu `select` trả **0 dòng** ⇒
        //     `IndexOutOfRangeException` thô, không phải mã lỗi nghiệp vụ. Thuộc nhóm **44 site trần trụi** của #814.
        //
        // 🔴🔴🔴 **`select @@Identity` — CA THỨ BA, VÀ LẦN NÀY ĐẾM ĐƯỢC CẢ TẦNG**
        //   `string strSqlGetROMSID = @"select @@Identity ROMSID;"` rồi `iROMSID` được dùng để `select` lại dòng vừa
        //   chèn, và **chính dòng đó** cung cấp mọi giá trị cho câu `insert … into` DB kho (`_dbWH.ExecQuery(…,`
        //   `"@Km", dtDB_…_Main.**Rows[0]**["Km"], …)`).
        //   ⇒ Nếu `@@IDENTITY` trả id của một **trigger** (nó không an toàn phạm vi), câu `select` lại trả **0 dòng**
        //     ⇒ `Rows[0]` **nổ**. Hai lỗi **cộng hưởng**: id sai + `Rows[0]` trần.
        //   ⇒ Theo luật "lần thứ ba thì đi tìm hàm làm ĐÚNG", **đã đếm cả tầng**:
        //     **`@@Identity` = 152 chỗ** (bỏ dòng comment) · **`SCOPE_IDENTITY()` = 3 chỗ**
        //       (`Inventory.Quote.cs:1282` · `Service01.cs:6927` · `Service01.cs:7844`).
        //     ⇒ Tầng **biết** hàm đúng, chỉ dùng ở **3/155** chỗ. Con số này giống hệt trên máy 150 (**3**).
        //   🔴 Đáng chú ý nhất trong 152: `BizCarSv.Common.cs:469` và `CampaignMarketing/BizCarSv.Seq.cs:26` dùng
        //     `delete {0} where AutoID = **@@Identity**; select @@Identity Tid;` — **xoá theo `@@Identity`** trong bộ
        //     sinh `Tid`. Ghi làm **đầu mối cần đọc riêng**, chưa đọc trọn nên **chưa kết luận**.
        // ⚪ `--//[mylock]` đặt sau tham chiếu bảng ở cả hai câu (đúng chỗ).
        // 📌 Mini: `GET`/`POST /api/romaintancesettings` — upsert theo `ROMSID` **có kiểm tồn tại** (nguồn không kiểm),
        //   chọn nhánh theo **giá trị** `ROMSID` chứ không theo sự tồn tại của cột, và không nhúng chuỗi vào SQL.
        app.MapGet("/api/romaintancesettings", async (AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            var dl = (dealerCode ?? "").Trim();
            var items = await db.RoMaintanceSettings.Where(x => x.OrgId == t.OrgId)
                .Where(x => dl.Length == 0 || x.DealerCode == dl)
                .OrderBy(x => x.Km)
                .Select(x => new { x.Id, x.ROMSID, x.Km, x.Maintances, x.DealerCode, x.FlagActive, x.LogLUDateTime, x.LogLUBy })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/romaintancesettings", async (RoMaintanceSettingSaveDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var lines = dto.Items ?? new List<RoMaintanceSettingDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "khong co dong nao de luu" });
            // #1003: nguon Ser_MST_ROMaintanceSetting_Save guard Maintances<0 va Km<0 (Ser_MST_ROMaintanceSetting_Save_InvalidValue) — port cu thieu ca hai.
            foreach (var l in lines)
            {
                if (l.Km is < 0)
                    return Results.BadRequest(new { error = "Ser_MST_ROMaintanceSetting_Save_InvalidValue", detail = "Km khong duoc am.", l.ROMSID });
                if (!string.IsNullOrWhiteSpace(l.Maintances) && int.TryParse(l.Maintances, out var qty) && qty < 0)
                    return Results.BadRequest(new { error = "Ser_MST_ROMaintanceSetting_Save_InvalidValue", detail = "So luong hang muc bao duong khong duoc am.", l.ROMSID });
            }
            var updated = 0; var inserted = 0; var notFound = new List<long>();
            // #1099: nguon Ser_MST_ROMaintanceSetting_Save ghi CA LogLUDateTime lan LogLUBy (chi 2 cot nay,
            // bang khong co CreatedDate/CreatedBy) — port cu chi wire LogLUDateTime, thieu han LogLUBy.
            var by1099 = (partnerUserCode ?? "system").Trim();
            foreach (var l in lines)
            {
                // Guard NGUON THIEU: nguon chon nhanh SUA chi bang Columns.Contains(ROMSID) roi doc Rows[0] khong kiem.
                if (l.ROMSID is > 0)
                {
                    var cur = await db.RoMaintanceSettings
                        .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ROMSID == l.ROMSID!.Value);
                    if (cur is null) { notFound.Add(l.ROMSID!.Value); continue; }
                    cur.Km = l.Km; cur.Maintances = l.Maintances;
                    if (!string.IsNullOrWhiteSpace(l.FlagActive)) cur.FlagActive = l.FlagActive!;
                    cur.LogLUDateTime = DateTime.UtcNow; cur.LogLUBy = by1099;
                    updated++;
                }
                else
                {
                    var next = await db.RoMaintanceSettings.Where(x => x.OrgId == t.OrgId)
                        .Select(x => (long?)x.ROMSID).MaxAsync() ?? 0L;
                    db.RoMaintanceSettings.Add(new RoMaintanceSetting
                    {
                        OrgId = t.OrgId, ROMSID = next + 1, Km = l.Km, Maintances = l.Maintances,
                        DealerCode = dto.DealerCode, FlagActive = l.FlagActive ?? "1",
                        LogLUDateTime = DateTime.UtcNow, LogLUBy = by1099,
                    });
                    inserted++;
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                updated, inserted, notFoundCount = notFound.Count, notFound,
                sourceBakesClientValueIntoSql = "#846: nguon dung ... where (1=1) and t.ROMSID = (nhay don)@strROMSID(nhay don) roi StringUtils.Replace(..., @strROMSID, dt_Input.Rows[i][ROMSID].ToString()) => KHONG phai tham so: placeholder nam TRONG CAP NHAY DON va bi thay bang Replace chuoi, gia tri den tu DataSet do CLIENT gui len => BE MAT SQL INJECTION. Cung ho canh bao BAKE-PARAM-MIX nhung o day KHONG co tron param — la BAKE THUAN, nen khong guard nao chet cam; thu hong la RANH GIOI du-lieu/ma-lenh",
                sameFunctionAlsoDoesItRight = "doi chieu: CHINH ham nay o khoi sau lai dung DUNG tham so — _dbMain.ExecQuery(strSql_Get_Ser_ROWW_Main, @ROMSID, iROMSID) => HAI CACH VIET DOI LAP cach nhau chua toi 100 dong trong CUNG MOT HAM",
                branchChosenByColumnExistenceNotValue = "nhanh SUA duoc chon boi if (dt_Input.Columns.Contains(ROMSID)) — tuc chi can CO COT, bat ke gia tri rong hay khong ton tai trong DB. Ngay trong nhanh do: DataRow dr = dt_Get.Rows[0] KHONG kiem Rows.Count => client gui mot dong MOI trong DataSet von co san cot ROMSID thi cau select tra 0 dong => IndexOutOfRangeException tho. Thuoc nhom 44 site tran trui cua #814",
                atAtIdentityThirdOccurrenceWithLayerCount = "select @@Identity ROMSID — CA THU BA (sau #844, #845). Lan nay DEM CA TANG: @@Identity = 152 cho (bo dong comment) con SCOPE_IDENTITY() = 3 cho (Inventory.Quote.cs:1282, Service01.cs:6927, Service01.cs:7844) => tang BIET ham dung, chi dung o 3/155 cho. Con so nay giong het tren may 150 (3)",
                identityBugCompoundsWithBareRows0 = "hai loi CONG HUONG: iROMSID duoc dung de select lai dong vua chen, va CHINH dong do cung cap moi gia tri cho cau insert sang DB kho (_dbWH.ExecQuery(..., @Km, dtDB_Main.Rows[0][Km], ...)). Neu @@IDENTITY tra id cua mot TRIGGER thi cau select tra 0 dong => Rows[0] NO",
                seqGeneratorDeletesByAtAtIdentity = "DAU MOI CAN DOC RIENG (chua doc tron nen CHUA ket luan): BizCarSv.Common.cs:469 va CampaignMarketing/BizCarSv.Seq.cs:26 dung delete {0} where AutoID = @@Identity; select @@Identity Tid; — XOA THEO @@Identity trong bo sinh Tid",
                mylockPlacedCorrectly846 = "AM TINH: --//[mylock] dat sau tham chieu bang o ca hai cau (dung cho)",
                twoMachinesVerified846 = "md5 chuan hoa KHOP may 150: Get 0fff7da7, Save 2cbe74b7",
            });
        }).RequireAuthorization();

        app.MapDelete("/api/servicemodels/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.ServiceModels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_Model_NotFound", modelCode = c });
            // Guard cua NGUON (CheckModelForDelete) — NHUNG chay tren CUNG nguon voi lenh xoa, khac nguon.
            var inUse = await db.ServiceCars.CountAsync(x => x.OrgId == t.OrgId && x.ModelCode == c);
            if (inUse > 0)
            {
                return Results.Conflict(new
                {
                    error = "ErrCarSv.Ser_Mst_Model_Delete_UserAnother", modelCode = c, carCount = inUse,
                    guardReadsDifferentDbThanDelete = "#845 DANG MOI: nguon goi CheckModelForDelete(_dbDealer, ...) — helper tra Ser_Car theo (ModelID, DealerCode) tren DB DAI LY — nhung than xoa chay _dbMain.ExecQuery va _dbWH.ExecQuery, KHONG he dung _dbDealer. Neu DB dai ly rong / chua dong bo / la dai ly khac thi guard DI QUA, con xe dang tham chieu model o Main va WH thanh MO COI. Guard va hanh dong NHIN HAI NGUON DU LIEU KHAC NHAU. Khac #819 (khong co guard) va khac #844 (helper cung nhan dbAction nhung duoc truyen DUNG DB) — o day guard CO MAT nhung TRO SAI NGUON",
                });
            }
            db.ServiceModels.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                modelCode = c,
                twoWebServicesPointAtTwoGenerations = "#845: HTCWSCarSv/WSCarSv.asmx.cs:2419/:2495/:2533 tro vao _biz.Ser_Mst_Model_{Create,Update,Import}_New20200203 con TERP.WSCarSv/App_Code/WSCarSv.cs:2882/:3136/:3265 tro vao ban THUONG. CUNG MOT TEN WebMethod, HAI MAY CHU WS, HAI HANH VI. Day KHONG phai ban cu chet: ca hai deu LIVE, chi khac CONG VAO => client goi vao TERP.WSCarSv nhan the he CU. Khac khuon TVAN (nang version = clone + repoint controller) vi o do MOT vo boc duoc tro lai, con o day HAI vo boc song song va chi MOT duoc tro lai",
                plainGenerationMissesColumnAndGuard = "ban thuong THIEU mot cot va mot guard: Create_New20200203 ghi them Rows[0][ModelCode] = strModelCode, co throw Raise khi thieu strModelCode, va goi Mst_CarModelStd_CheckDB(..., Flag.Yes, Flag.Active) (model phai co trong DANH MUC CHUAN). Ban Create thuong KHONG ghi ModelCode va KHONG co guard nao => model tao qua TERP.WSCarSv nam trong bang voi ModelCode rong/NULL va khong duoc doi chieu danh muc chuan. Ban moi con mo _dbDealer (3 CSDL); ban thuong chi _dbMain + _dbWH",
                emptyCheckRegionThirdTimeInARow = "#region // Check: cua ban thuong CHI chua string strTDate = ... => rong ve nghiep vu. LAN THU BA lien tiep gap khuon nay (#841 Ser_CustomerCareBth, #843 Mst_Param_Create, nay Ser_Mst_Model_Create). Theo luat lan-thu-ba-di-tim-ham-lam-DUNG: DA TIM DUOC o #844 (Ser_MST_CustomerType_* — ca ba ham deu co guard that, guard xoa tra bang tham chieu). Tu nay so cum master moi voi #844",
                atAtIdentitySecondOccurrence = "select @@Identity ModelID — CA THU HAI sau #844, cung khuon: id lay xong duoc gan thang vao dt_Ser_Mst_Model_WH.Rows[0][ModelID] => trigger bat ky la ban WH lech id",
                strangeVocabularyInGuardHelper = "trong CheckModelForDelete, bien giu ket qua Ser_Car lai ten dtCusType — chep nguyen tu CheckCustomerTypeForDelete (#844), quen doi ten",
                refines331MeasurementRule = "TINH CHINH luat do cua #331: lan nay CA HAI phia deu dung sed s/[[:space:]]//g ma md5 van khac (29a74da8 vs 4c74c50d) trong khi diff RONG. Nguyen nhan: phia laptop chay echo \"$B\" | sed | md5sum (command substitution CAT newline cuoi), phia 150 chay sed -n ... | sed | md5sum (GIU). Khong chi can CONG THUC chuan hoa dung, ma phai la dung CUNG MOT DUONG ONG o ca hai may",
                twoMachinesVerified845 = "Delete b8730c17 va CheckModelForDelete 7f421dc0 KHOP; Create va Create_New20200203 diff chuan hoa = 0 dong",
            });
        }).RequireAuthorization();

        // ===== 🔴🔴🔴 #940 VÁ THEO `Ser_Mst_Model_Import_New20200203` (LIVE, `Master.cs:3428`) — THẾ HỆ THẬT ĐANG CHẠY =====
        // #845 đã xác định: HTCWSCarSv (host chính, đang deploy) trỏ WebMethod `Ser_Mst_Model_Import` vào thân
        // `…_New20200203`, KHÔNG phải bản trần — endpoint cũ ở đây port theo bản TRẦN (thiếu guard) vì chưa đọc kỹ
        // #845 lúc viết. Bản `_New20200203` có BA khác biệt cần vá:
        //   1) Guard `TradeMarkCode`/`ModelName` không rỗng (mã lỗi nguồn VAY từ `Ser_Mst_Service_Import` — họ #414
        //      "từ vựng lạ", giữ Ý NGHĨA không giữ TÊN MÃ LỖI sai theo).
        //   2) `ModelCode` không rỗng — RỒI PHẢI TỒN TẠI trong danh mục chuẩn `Mst_CarModelStd` (ACTIVE) qua
        //      `Mst_CarModelStd_CheckDB(..., FlagExistToCheck=Yes, FlagActiveListToCheck=Active)` — model KHÔNG có
        //      trong danh mục chuẩn thì import bị từ chối.
        // ⚠️ Nguồn upsert theo **`(ModelName, DealerCode)`** (không phải `ModelCode`) — giữ nguyên khoá `ModelCode`
        //    của Mini (đã đúng từ trước, an toàn hơn — tránh hai dòng cùng `ModelCode` khác `ModelName`), CHỈ vá
        //    thêm 2 guard còn thiếu, không đổi khoá upsert (rủi ro trùng `ModelCode` nếu đổi theo nguồn).
        app.MapPost("/api/servicemodels/import", async (ServiceModelImportDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var rows = dto.Rows ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dòng nào để nhập." });
            var errors = new List<object>();
            var seen = new HashSet<string>();
            int created = 0, updated = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i]; var line = i + 1;
                var code = (r.ModelCode ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrWhiteSpace(r.TradeMarkCode)) { errors.Add(new { line, error = "Ser_Mst_Model_Import_TradeMarkCodeNotEmty" }); continue; }
                if (string.IsNullOrWhiteSpace(r.ModelName)) { errors.Add(new { line, code, error = "Ser_Mst_Model_Import_ModelNameNotEmty" }); continue; }
                if (string.IsNullOrEmpty(code)) { errors.Add(new { line, error = "Ser_Mst_Model_Import_ModelCodeNotEmty" }); continue; }
                var std = await db.CarModelStds.AnyAsync(m => m.OrgId == t.OrgId && m.ModelCode == code && m.FlagActive == "1");
                if (!std) { errors.Add(new { line, code, error = "Mst_CarModelStd_CheckDB_NotFound", note = "ModelCode chua co trong danh muc chuan Mst_CarModelStd" }); continue; }
                if (!seen.Add(code)) { errors.Add(new { line, code, error = "Mã model bị trùng trong file nhập." }); continue; }
                var ex = await db.ServiceModels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == code);
                // #1182 SUA BUG THAT: nguon Ser_Mst_Model_Import_New20200203 (BizCarSv.Master.cs:3428+170-174 tao,
                // +212-214 sua) ghi du 4 cot nhat ky khi tao va cap LogLUDateTime/LogLUBy khi sua — port cu chua
                // tung dong cot nao.
                var by1182 = (partnerUserCode ?? "system").Trim(); var now1182 = DateTime.Now;
                if (ex is not null)
                {
                    ex.ModelName = r.ModelName; ex.TradeMarkCode = r.TradeMarkCode; ex.ProductionCode = r.ProductionCode; ex.DealerCode = r.DealerCode; ex.FlagActive = "1";
                    ex.LogLUDateTime = now1182; ex.LogLUBy = by1182;
                    updated++;
                }
                else
                {
                    db.ServiceModels.Add(new ServiceModel { OrgId = t.OrgId, ModelCode = code, ModelName = r.ModelName, TradeMarkCode = r.TradeMarkCode, ProductionCode = r.ProductionCode, DealerCode = r.DealerCode, FlagActive = "1",
                        CreatedDate = now1182, CreatedBy = by1182, LogLUDateTime = now1182, LogLUBy = by1182 });
                    created++;
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = rows.Count, created, updated, errorCount = errors.Count, errors,
                upsertKeyDiffersFromSource = "Nguon upsert theo (ModelName, DealerCode); Mini giu khoa ModelCode (an toan hon, khong doi de tranh trung ModelCode khac ModelName)." });
        }).RequireAuthorization();


        // ===== Xuất kho phụ tùng dịch vụ (ServiceStockOut header-detail — port 1:1 FrmSerInventoryAccStockOut01, TCMotor) =====
        // ⛔ #378 HỢP NHẤT SONG SINH Ser_Inv_StockOut (khuôn #340): bản chuẩn = PartStockOut. GET đọc bản chuẩn (giữ hình JSON cũ:
        //   ReceiverCode = CusID, Status "Confirmed"/"Draft" ↔ mã "3"/"1"); mọi lệnh GHI trả 400 kèm route mới. Seeder #377 đã chép dữ liệu cũ.
        app.MapGet("/api/servicestockouts", async (AppDbContext db, ITenantContext t, string? q, string? status) =>
        {
            var query = db.PartStockOuts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.StockOutNo.Contains(q!) || (x.CusID != null && x.CusID.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(status)) { var st = status == "Confirmed" ? "3" : status == "Draft" ? "1" : status; query = query.Where(x => x.Status == st); }
            var items = await query.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.StockOutNo, ReceiverCode = x.CusID, x.StockOutDate, x.StockOutType, Status = x.Status == "3" ? "Confirmed" : x.Status == "1" ? "Draft" : x.Status, StatusCode = x.Status,
                TotalQty = db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && l.StockOutId == x.Id).Sum(l => (decimal?)l.Quantity) ?? 0,
                TotalAmount = db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && l.StockOutId == x.Id).Sum(l => (decimal?)l.TotalPrice) ?? 0,
                x.DealerCode, x.CusID, x.UserCode, x.TruckNo,  x.CreatedAt,   // #1443 §12
                lines = db.PartStockOutLines.Count(l => l.OrgId == t.OrgId && l.StockOutId == x.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items, mergedInto = "/api/stockouts" });
        }).RequireAuthorization();


        app.MapPost("/api/servicestockouts", (ServiceStockOutDto dto) => Results.BadRequest(new { error = "Phiếu xuất kho đã hợp nhất vào bản chuẩn Ser_Inv_StockOut: /api/stockouts (+ /{no}/execute|post|reject).", route = "/api/stockouts", page = "/stockout.html" })).RequireAuthorization();


        // Doanh thu BÁN NGOÀI từ phiếu xuất thường — port 1:1 hai khối #tbl_Ser_Inv_StockOut_PartOut
        // và #tbl_Ser_Inv_StockOut_ShellOut của báo cáo tổng hợp (BizCarSv.HTC.BaoCaoTongHop).
        // ⚠️ Nguồn tách DẦU NHỚT khỏi PHỤ TÙNG bằng một danh sách mã CỨNG trong biz, không phải cờ trên master.
        app.MapGet("/api/report/stockout-revenue", async (
            AppDbContext db, ITenantContext t, DateTime? from, DateTime? to) =>
        {
            // Danh sách mã dầu nhớt hardcode trong biz nguồn — giữ nguyên để số liệu khớp báo cáo cũ.
            var shellPartCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "D001", "D002", "D003", "D004", "D005", "D006", "D007", "D008", "0510000441", "0520000611" };

            // Nguồn lọc: Status='3' (đã xuất) + StockOutType='2' (phiếu xuất thường) + khoảng ngày xuất.
            var headers = db.PartStockOuts.Where(o => o.OrgId == t.OrgId && o.Status == "3" && o.StockOutType == "2");
            if (from.HasValue) headers = headers.Where(o => o.StockOutDate >= from);
            if (to.HasValue) headers = headers.Where(o => o.StockOutDate <= to);
            var headerIds = await headers.Select(o => o.Id).ToListAsync();

            var lines = await db.PartStockOutLines
                .Where(l => l.OrgId == t.OrgId && headerIds.Contains(l.StockOutId))
                .Select(l => new { l.PartCode, l.PartName, l.Quantity, Amount = l.TotalPrice }).ToListAsync();   // #378 bản chuẩn: TotalPrice

            var shellLines = lines.Where(l => shellPartCodes.Contains(l.PartCode)).ToList();
            var partLines = lines.Where(l => !shellPartCodes.Contains(l.PartCode)).ToList();

            return Results.Ok(new
            {
                from, to,
                partAmountOut = partLines.Sum(l => l.Amount),     // phụ tùng bán ngoài
                shellAmountOut = shellLines.Sum(l => l.Amount),   // dầu nhớt bán ngoài
                totalAmountOut = lines.Sum(l => l.Amount),
                partLineCount = partLines.Count,
                shellLineCount = shellLines.Count
            });
        }).RequireAuthorization();


        app.MapGet("/api/servicestockouts/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == no);
            if (h is null) return Results.NotFound(new { no });
            var lines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && l.StockOutId == h.Id)
                .Select(l => new { l.PartCode, l.PartName, l.Quantity, l.Price, Vat = l.VAT, Amount = l.TotalPrice, l.DealerCode, l.PartID /*merge session-a*/  }).ToListAsync();
            return Results.Ok(new { h.StockOutNo, Status = h.Status == "3" ? "Confirmed" : h.Status == "1" ? "Draft" : h.Status, count = lines.Count, lines, mergedInto = "/api/stockouts", h.StockOutType, stockOutDate = h.StockOutDate.ToString("yyyy-MM-dd") /*merge session-a*/  });
        }).RequireAuthorization();


        // Xác nhận xuất kho: kiểm tồn đủ TẤT CẢ dòng trước, rồi TRỪ TỒN ServicePart (all-or-nothing).
        app.MapPost("/api/servicestockouts/{no}/confirm", (string no) => Results.BadRequest(new { error = "Phiếu xuất kho đã hợp nhất vào bản chuẩn Ser_Inv_StockOut: /api/stockouts (+ /{no}/execute|post|reject).", route = $"/api/stockouts/{no}/execute + /post" })).RequireAuthorization();


        // ===== Nhập kho phụ tùng dịch vụ (ServiceStockIn header-detail — port 1:1 FrmSerInventoryAccStockIn, TCMotor) =====
        // ⛔ #378 HỢP NHẤT SONG SINH Ser_Inv_StockIn (khuôn #340): bản chuẩn = PartStockIn. SupplierCode = SupplierID, TotalAmount = Σ AfterTax.
        // ===== 🔴🔴🔴 #892 — `Ser_Mst_Part_GetForSupplierPaymentSave` (chọn dòng nhập kho để lập phiếu chi trả NCC) — **1436/`2800 (51,4%)**
        // `BizCarSv.Inventory.StockOut.cs:15064` (181 dòng), LIVE. **3B khớp cả hai cây**. Hàng đợi **29**.
        //
        // 🔴🔴🔴 **`si.DealerCode = '@strDealerCode'` — BAKE QUA `StringUtils.Replace`, KHÔNG THAM SỐ HOÁ**:
        //   trong khi `strPartCodeList`/`strStockInNoList` đều đi đúng `SqlUtils.BuildClause` (tham số hoá), riêng
        //   `strDealerCode` — chỉ qua `StandardizeParam` (không lọc ký tự) — được nhét vào NGOẶC ĐƠN literal SQL.
        //   Cùng họ #886/#887/#889 (một tham số bị bỏ sót khỏi tham số hoá trong khi các tham số anh em đều đúng).
        // 🔴🔴🔴 **TỒN KHO BỊ NHÂN BẢN THEO TỪNG LÔ NHẬP — `GROUP BY` CHỨA CỘT KHÔNG NẰM TRONG ĐIỀU KIỆN JOIN**:
        //     `join Ser_Inv_StockBalance sb on sb.DealerCode = t.DealerCode and sb.PartID = t.PartID`
        //     `group by sb.PartID, sb.DealerCode, **t.StockInID**` ⟵ **StockInID không xuất hiện trong ON**
        //   ⇒ nếu một phụ tùng từng nhập qua **N lô** (N `StockInID` khác nhau), `SUM(sb.InStockQuantity)` — vốn là
        //   **tổng tồn kho DUY NHẤT của phụ tùng đó** — bị **lặp lại N LẦN**, mỗi lần gắn với một lô nhập khác nhau.
        //   ⇒ Màn chọn dòng để lập phiếu chi trả **hiển thị "tồn kho" bị thổi phồng gấp N lần** cho phụ tùng nhập
        //   nhiều lô, dù số tồn thật không đổi. Khác #872 (subquery thiếu tương quan làm MẤT dòng) — đây là NHÂN dòng
        //   giữ nguyên giá trị (biến thể mới của họ #410/#414: `GROUP BY` một cột không tham gia `ON` = phóng đại số liệu tổng hợp, không phải mất dòng).
        // ⚪ `PriceAfterVAT = Price + Price*(VAT/100)` — công thức VAT ĐÚNG (không dính `/100` một mình như #860).
        // ⚪ `left join Ser_Mst_Location` — catalog LEFT JOIN, không mất dòng (#410 tránh đúng).
        // 📌 Mini: `GET /api/servicestockins/for-supplier-payment` — tham số hoá `dealerCode`, và vì MiniHTC lưu
        // tồn kho MỘT giá trị/phụ tùng (không tách theo lô nhập) nên KHÔNG dính bug nhân bản — ghi rõ để không ai
        // hiểu nhầm là "đã sửa engine tồn kho theo lô", chỉ là mô hình dữ liệu khác từ đầu.
        app.MapGet("/api/servicestockins/for-supplier-payment", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? partCodeList, string? stockInNoList) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode)) return Results.BadRequest(new { error = "Can dealerCode." });
            var partCodes = (partCodeList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var stockInNos = (stockInNoList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

            var heads = await db.ServiceStockIns.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealerCode
                && (stockInNos.Count == 0 || stockInNos.Contains(x.StockInNo))).AsNoTracking().ToListAsync();
            var headIds = heads.Select(x => x.Id).ToList();
            var lines = await db.ServiceStockInLines.Where(x => x.OrgId == t.OrgId && headIds.Contains(x.ServiceStockInId)
                && (partCodes.Count == 0 || partCodes.Contains(x.PartCode))).AsNoTracking().ToListAsync();
            var partCodesInLines = lines.Select(x => x.PartCode).Distinct().ToList();
            var parts = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && partCodesInLines.Contains(x.PartCode)).AsNoTracking().ToListAsync();

            var items = lines.Select(l =>
            {
                var head = heads.First(h => h.Id == l.ServiceStockInId);
                var part = parts.FirstOrDefault(p => p.PartCode == l.PartCode);
                return new
                {
                    dealerCode = head.DealerCode, l.PartCode, partName = part?.PartName, unit = part?.Unit,
                    head.StockInNo, l.Price, l.Vat,
                    priceAfterVat = l.Price + l.Price * (l.Vat / 100m),
                    qtyInventory = part?.Quantity ?? 0,   // #892: MOT gia tri/phu tung — KHONG nhan ban theo lo (khac loi nguon)
                    locationCode = (string?)null,          // Mini chua mo hinh hoa vi tri XUAT rieng cho man nay
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                onlyExistsOnBoth892 = "#892: Ser_Mst_Part_GetForSupplierPaymentSave — BizCarSv.Inventory.StockOut.cs:15064, LIVE ca hai cay. Hang doi 29",
                dealerCodeInjection = "si.DealerCode = @strDealerCode BAKE qua StringUtils.Replace, KHONG tham so hoa — cung ho #886/#887/#889, trong khi PartCodeList/StockInNoList deu dung SqlUtils.BuildClause",
                stockQtyMultipliedPerBatch = "TON KHO BI NHAN BAN THEO TUNG LO NHAP: group by sb.PartID, sb.DealerCode, t.StockInID nhung StockInID KHONG nam trong dieu kien JOIN (ON chi co DealerCode+PartID) => SUM(InStockQuantity) — von la TONG DUY NHAT cua phu tung — bi LAP LAI N LAN neu phu tung nhap qua N lo khac nhau. Bien the moi cua ho #410/#414: GROUP BY mot cot khong tham gia ON = PHONG DAI so lieu tong hop (khong phai mat dong nhu #872)",
                miniSidestepsBugByDataModel = "Mini luu ton kho MOT gia tri/phu tung (ServicePart.Quantity), khong tach theo StockInID, nen KHONG dinh bug nhan ban — day la khac biet MO HINH DU LIEU tu dau, khong phai da sua engine tinh ton kho theo lo",
            });
        }).RequireAuthorization();

        app.MapGet("/api/servicestockins", async (AppDbContext db, ITenantContext t, string? q, string? status) =>
        {
            var query = db.PartStockIns.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.StockInNo.Contains(q!) || (x.SupplierID != null && x.SupplierID.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(status)) { var st = status == "Confirmed" ? "3" : status == "Draft" ? "1" : status; query = query.Where(x => x.Status == st); }
            var items = await query.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.StockInNo, SupplierCode = x.SupplierID, x.DealerCode, x.StockInDate, Status = x.Status == "3" ? "Confirmed" : x.Status == "1" ? "Draft" : x.Status, StatusCode = x.Status,
                TotalAmount = db.PartStockInLines.Where(l => l.OrgId == t.OrgId && l.StockInId == x.Id).Sum(l => (decimal?)l.AfterTax) ?? 0,
                lines = db.PartStockInLines.Count(l => l.OrgId == t.OrgId && l.StockInId == x.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items, mergedInto = "/api/stockins" });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #994 `SerStockInGetMaxStockInNo`/`_V2` (LIVE CẢ HAI, BizCarSv.Inventory.StockIn.cs:4107/4233) =====
        // TRACE 2 CỔNG WS: `HTCWSCarSv/WSCarSv.asmx.cs:14721` gọi `_V2` (CÓ lọc `like '%'+yymmdd(hôm nay)+'%'`);
        // `TERP.WSCarSv/App_Code/WSCarSv.cs:21377` gọi bản TRẦN (KHÔNG lọc ngày) — ĐÚNG khuôn bug đã phát hiện ở
        // `SerOrderPartGetMaxOrderNo`/`_V2` (#601/#604): hai cổng SỐNG cấp số theo HAI LUẬT khác nhau trên CÙNG
        // một bảng ⇒ cổng "theo ngày" luôn cấp số NHỎ HƠN cổng "toàn bộ" đã dùng ⇒ TRÙNG SỐ CHỨNG TỪ có hệ thống,
        // không cần đua tranh. Cả hai bản còn dùng `with(nolock)` + `MAX()` trên CHUỖI (không nguyên tử, không ép
        // kiểu số) + lọc `LEN` qua `BuildClause` (rỗng ⇒ mất điều kiện #410).
        // 📌 Port AN TOÀN (như #601 đã làm cho OrderPart): lọc đúng đại lý, ép kiểu số khi so sánh, không dùng `LIKE`
        // trên số chứng từ, và không phân biệt "trong ngày"/"toàn bộ" (chỉ MỘT luật, tránh chính bug nguồn mắc phải).
        app.MapGet("/api/servicestockins/next-number", async (AppDbContext db, ITenantContext t, string dealerCode, int stockInNoLength = 10) =>
        {
            var dc = (dealerCode ?? "").Trim();
            if (dc.Length == 0) return Results.BadRequest(new { error = "Can dealerCode." });
            var candidates = await db.ServiceStockIns
                .Where(x => x.OrgId == t.OrgId && x.DealerCode == dc && x.StockInNo.Length == stockInNoLength)
                .Select(x => x.StockInNo).ToListAsync();
            // So theo PHAN SO (khong LIKE theo ngay, khong MAX() chuoi tho) — tranh ca hai bug nguon.
            var maxNo = candidates.Where(s => long.TryParse(s, out _)).Select(long.Parse).DefaultIfEmpty(0).Max();
            return Results.Ok(new
            {
                dealerCode = dc, stockInNoLength, maxStockInNo = maxNo == 0 ? null : maxNo.ToString(),
                nextStockInNo = (maxNo + 1).ToString().PadLeft(stockInNoLength, '0'),
                onlyExistsOnMachine150_994 = "#994: SerStockInGetMaxStockInNo/_V2 — BizCarSv.Inventory.StockIn.cs:4107/4233",
                twoLiveGatewaysTwoLaws = "HTCWSCarSv goi _V2 (loc like yymmdd hom nay); TERP.WSCarSv/App_Code goi ban TRAN (khong loc ngay) — TRUNG SO CHUNG TU CO HE THONG khi hai cong cung chay, dung khuon bug da phat hien o SerOrderPartGetMaxOrderNo/_V2 (#601/#604). Port CHI dung MOT luat (khong LIKE ngay, khong nolock, ep so) de khong ke thua bug nao trong hai ban nguon.",
                noAtomicGuarantee = "Van co khoang ho dua tranh giua doc-max va ghi (chua co unique constraint tren (DealerCode, StockInNo) trong Seeder) — ghi lai nhu nguon, khong khang dinh da vá triet de.",
            });
        }).RequireAuthorization();


        // Tạo phiếu nhập (header + dòng; tính Amount=Qty*Price + tổng).
        app.MapPost("/api/servicestockins", (ServiceStockInDto dto) => Results.BadRequest(new { error = "Phiếu nhập kho đã hợp nhất vào bản chuẩn Ser_Inv_StockIn: /api/stockins (+ /{no}/execute|post|reject).", route = "/api/stockins", page = "/stockin.html" })).RequireAuthorization();


        app.MapGet("/api/servicestockins/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockInNo == no);
            if (h is null) return Results.NotFound(new { no });
            var lines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId && l.StockInId == h.Id)
                .Select(l => new { l.PartCode, l.PartName, l.Quantity, l.Price, Vat = l.VAT, ActualLocationCode = l.Location, TotalBeforeVat = l.BeforeTax, VatAmount = l.AfterTax - l.BeforeTax, Amount = l.AfterTax }).ToListAsync();
            return Results.Ok(new { h.StockInNo, Status = h.Status == "3" ? "Confirmed" : h.Status == "1" ? "Draft" : h.Status, count = lines.Count, lines, mergedInto = "/api/stockins" });
        }).RequireAuthorization();


        // Xác nhận nhập kho: Draft->Confirmed + CỘNG TỒN vào ServicePart (tích hợp thật).
        app.MapPost("/api/servicestockins/{no}/confirm", (string no) => Results.BadRequest(new { error = "Phiếu nhập kho đã hợp nhất vào bản chuẩn Ser_Inv_StockIn: /api/stockins (+ /{no}/execute|post|reject).", route = $"/api/stockins/{no}/execute + /post" })).RequireAuthorization();


        app.MapGet("/api/stockdocs/statuses", () => Results.Ok(new
        {
            statuses = stockDocStatusSourceCodes.Select(kv => new { status = kv.Key, sourceCode = kv.Value }),
            voidStatuses = stockDocVoidStatuses,
            note = "Adjustment(4) và Rejected(5) bị loại khỏi mọi báo cáo kho; Confirmed(3) mới là 'đã duyệt'."
        })).RequireAuthorization();


        // Huỷ / điều chỉnh PHIẾU NHẬP. Nếu phiếu đã duyệt (đã cộng tồn) thì phải TRỪ LẠI tồn.
        app.MapPost("/api/servicestockins/{no}/void", (string no) => Results.BadRequest(new { error = "Phiếu nhập kho đã hợp nhất vào bản chuẩn Ser_Inv_StockIn: /api/stockins (+ /{no}/execute|post|reject).", route = $"/api/stockins/{no}/reject" })).RequireAuthorization();


        // Huỷ / điều chỉnh PHIẾU XUẤT. Nếu phiếu đã duyệt (đã trừ tồn) thì phải CỘNG LẠI tồn.
        app.MapPost("/api/servicestockouts/{no}/void", (string no) => Results.BadRequest(new { error = "Phiếu xuất kho đã hợp nhất vào bản chuẩn Ser_Inv_StockOut: /api/stockouts (+ /{no}/execute|post|reject).", route = $"/api/stockouts/{no}/reject" })).RequireAuthorization();


        // ===== Nhập phụ tùng nợ từ Excel (port 1:1 FrmImportSerPartOO — TCMotor DMSCarSv/Services) =====
        // Nguồn: btnImportExcel_Click (validate) + btnSave_Click (gọi partService.SerPartOOCreate từng dòng).
        // ⚠️ Excel gốc đọc bằng ExcelImport.Query(file, "A2") ⇒ HEADER Ở DÒNG 2, không phải dòng 1.
        //    Client phải parse Excel rồi POST danh sách dòng vào đây (API nhận JSON, không nhận file .xls).
        // Đặc tính quan trọng của nguồn: validate TOÀN BỘ các dòng TRƯỚC, chỉ 1 dòng sai là DỪNG HẲN,
        // không lưu dòng nào (all-or-nothing) — tránh nhập nửa vời.
        app.MapPost("/api/servicepartoos/import", async (
            ImportPartOORequest request,
            AppDbContext database,
            ITenantContext tenant,
            System.Security.Claims.ClaimsPrincipal httpUser,
            string? partnerUserCode) =>
        {
            var importRows = request.Rows ?? new List<ImportPartOORowDto>();
            // Nguồn: file rỗng → "File excel import không có dữ liệu"
            if (importRows.Count == 0)
                return Results.BadRequest(new { error = "File excel import không có dữ liệu" });

            // --- Pha 1: validate TẤT CẢ các dòng (không ghi gì xuống DB) ---
            foreach (var row in importRows)
            {
                var validationError = ValidatePartOOImportRow(row);
                if (validationError is not null) return Results.BadRequest(new { error = validationError });
            }

            // --- Pha 2: mã phụ tùng phải TỒN TẠI trong hệ thống (nguồn tra Mst_Part theo danh sách PartCode) ---
            var importedPartCodes = importRows
                .Select(row => row.PartCode.Trim().ToUpperInvariant())
                .Distinct()
                .ToList();
            var knownPartCodes = await database.ServiceParts
                .Where(part => part.OrgId == tenant.OrgId && importedPartCodes.Contains(part.PartCode))
                .Select(part => part.PartCode)
                .ToListAsync();

            if (knownPartCodes.Count == 0)
                return Results.BadRequest(new { error = "Danh sách phụ tùng import không có trong hệ thống" });

            var knownPartCodeSet = knownPartCodes.ToHashSet();
            // ===== 🔴 #427 CÁCH NGUỒN TRA DANH MỤC: chuỗi điều kiện DỰNG TAY, và một "bản vá" 2019
            //        chữa TRIỆU CHỨNG chứ không chữa NGUYÊN NHÂN =====
            // Nguồn (`FrmImportSerPartOO`) gom mã phụ tùng đã khử trùng rồi **tự nối chuỗi**:
            //     `strPartCodeList = "in |" + "A|B|C"`
            //     `// 20190528 Thêm dấu | sau đk IN mới tìm được phần tử đầu tiên. VD: "in |001CHU01|001CHU02"`
            //   rồi đưa vào `MstPartGet2GetPaging` với cỡ trang `Int32.MaxValue` (⇒ lấy hết, không phân trang).
            //
            // 🔴 **HAI HÀM DỰNG MỆNH ĐỀ CÓ QUY ƯỚC NGƯỢC NHAU** — đây mới là nguyên nhân thật:
            //   · `SqlUtils.BuildClause`             (`DataUtils.cs:1074`) **ĐÒI** tiền tố toán tử (`"in …"`, `"= …"`);
            //     thiếu tiền tố thì nó **bỏ im lặng** cả mệnh đề (lệ #410).
            //   · `SqlUtils.BuildClauseConditionList` (`DataUtils.cs:1015`) **KHÔNG đọc toán tử**: nó cắt chuỗi theo
            //     dấu phân cách rồi tự dựng danh sách IN từ **mọi** token.
            //   Người viết truyền tiền tố `"in "` cho hàm **THỨ HAI** ⇒ token đầu thành `"IN A"` thay vì `"A"`
            //   ⇒ **phần tử đầu tiên của danh sách bị mất**. Bản vá 2019 thêm một dấu phân cách để tiền tố tách
            //   thành token riêng — cứu được phần tử đầu, **nhưng chuỗi rác `IN` vẫn đi vào SQL** như một giá trị
            //   trong danh sách ở **mọi** truy vấn. Chữa triệu chứng, để nguyên nguyên nhân.
            //   ⚠️ Chú thích trong nguồn chỉ ghi lại **hiện tượng** ("thêm dấu | mới tìm được phần tử đầu"),
            //     không ghi vì sao — nên bẫy này còn nguyên cho người sửa sau.
            // 📌 MiniHTC không dựng chuỗi điều kiện nên không dính; ghi lại vì đây là **bẫy chung của cả hệ**:
            //   trước khi truyền một chuỗi điều kiện, phải biết hàm nhận nó thuộc **quy ước nào**.
            var missingPartCodes = importedPartCodes.Where(code => !knownPartCodeSet.Contains(code)).ToList();
            var missingPartCode = missingPartCodes.FirstOrDefault();
            if (missingPartCode is not null)
                return Results.BadRequest(new
                {
                    // Thông điệp giữ 1:1 với nguồn (nguồn chỉ báo MỘT mã).
                    error = $"Mã phụ tùng '{missingPartCode}' không có trong hệ thống!",
                    // Bổ sung KHÔNG lệch hành vi: liệt kê hết để sửa một lần thay vì nhập lại nhiều lượt.
                    missingPartCodes,
                    conditionBuilderNote = "Nguồn dựng tay chuỗi \"in |A|B\" cho BuildClauseConditionList — hàm "
                        + "này KHÔNG đọc toán tử, nên tiền tố 'in' trở thành một GIÁ TRỊ rác trong danh sách IN. "
                        + "Bản vá 2019 thêm dấu phân cách chỉ cứu được phần tử đầu bị mất, không bỏ được giá trị rác.",
                });

            // --- Pha 2b (#383): 3 luật biz `Ser_Part_OO_Create` mà SerPartOOCreate áp cho TỪNG dòng — kiểm hết TRƯỚC khi ghi (all-or-nothing).
            // --- Pha 3: mọi dòng hợp lệ → tạo phụ tùng nợ (nguồn gọi Ser_Part_OO_Create từng dòng) ---
            // #1181 SUA BUG THAT: nguon Ser_Part_OO_Create (BizCarSv.Service.cs:15795+150-154) ghi du 4 cot nhat
            // ky khi tao — cong import Mini chua tung dong dau nao, khac han POST /api/servicepartoos don le (#1081).
            var by1181 = (partnerUserCode ?? "system").Trim(); var now1181 = DateTime.Now;
            foreach (var row in importRows)
            {
                var rowPlate = row.OOPlateNo.Trim();
                var rowOwed = decimal.Parse(row.SoLuongNo.Trim());
                var rowReturned = string.IsNullOrWhiteSpace(row.SoLuongTra) ? 0 : decimal.Parse(row.SoLuongTra.Trim());
                if (rowOwed <= 0) return Results.BadRequest(new { error = "Phải nhập số lượng nợ", plate = rowPlate, part = row.PartCode });
                if (rowPlate.Length < 8 || rowPlate.Length > 10) return Results.BadRequest(new { error = "Biển số phải từ 8 đến 10 ký tự!", plate = rowPlate });
                if (rowReturned > rowOwed) return Results.BadRequest(new { error = "Số lượng trả không được lớn hơn số lượng nợ!", plate = rowPlate, part = row.PartCode });
            }

            // --- Pha 3: mọi dòng hợp lệ → ghi phụ tùng nợ vào BẢN CHUẨN PartBackorder (#383; nguồn gọi SerPartOOCreate từng dòng).
            //     Khoá nguồn (PartID, OOPlateNo) ⇒ dòng trùng khoá cập nhật dòng đã có thay vì tạo bản thứ hai.
            var createdCount = 0; var updatedCount = 0;
            var importUser = httpUser.Identity?.Name ?? "system"; var importNow = DateTime.Now;
            foreach (var row in importRows)
            {
                var plate = row.OOPlateNo.Trim().ToUpperInvariant();
                var code = row.PartCode.Trim().ToUpperInvariant();
                var target = database.PartBackorders.Local.FirstOrDefault(x => x.OrgId == tenant.OrgId && x.OOPlateNo == plate && x.PartCode == code)
                    ?? await database.PartBackorders.FirstOrDefaultAsync(x => x.OrgId == tenant.OrgId && x.OOPlateNo == plate && x.PartCode == code);
                if (target is null)
                {
                    target = new PartBackorder { OrgId = tenant.OrgId, OOPlateNo = plate, PartCode = code, CreatedDate = importNow, CreatedBy = importUser };
                    database.PartBackorders.Add(target); createdCount++;
                }
                else updatedCount++;
                target.SoLuongNo = decimal.Parse(row.SoLuongNo.Trim());
                target.SoLuongTra = string.IsNullOrWhiteSpace(row.SoLuongTra) ? 0 : decimal.Parse(row.SoLuongTra.Trim());
                target.LoaiXe = row.LoaiXe; target.CVDV = row.CVDV; target.GhiChu = row.GhiChu;
                target.DealerCode = request.DealerCode?.Trim().ToUpperInvariant();
                target.NgayDatHang = ParseOptionalDate(row.NgayDatHang);
                target.NgayVeDuKien = ParseOptionalDate(row.NgayVeDuKien);
                target.NgayHenTra = ParseOptionalDate(row.NgayHenTra);
                target.LogLUDateTime = importNow; target.LogLUBy = importUser;
            }
            await database.SaveChangesAsync();

            return Results.Ok(new { imported = createdCount, updated = updatedCount, message = "Đã tạo phụ tùng nợ thành công" });
        }).RequireAuthorization();


        // ===== Phụ tùng nợ/chờ giao theo xe — ⛔ #383 HỢP NHẤT SONG SINH Ser_Part_OO: bản chuẩn = PartBackorder (/api/partbackorders).
        // GET đọc bản chuẩn, giữ hình JSON cũ (QtyNeeded = SoLuongNo, QtyFulfilled = SoLuongTra, Status suy ra Open/Fulfilled — nguồn KHÔNG có
        // mã phiếu OONo hay trạng thái; OONo trả null). GHI trả 400 kèm route mới: nguồn trả hàng bằng cách SỬA SoLuongTra (Ser_Part_OO_Update).
        // ===== ⛔ #789 ĐÍNH CHÍNH #491 (`Ser_Part_OO_Get` ↔ `_WH`) =====
        // `BizCarSv.Service.cs:14874-15112` md5 `a9c96b05` (225 dòng) ↔ `BizCarSv.WH.cs:27177-27414` md5 `d11b3b00` (222 dòng).
        // #491 ghi *"cặp `_WH` khác **đúng một dòng khoảng trắng**"*. DIFF chuẩn hoá trọn hàm cho thấy **không phải**:
        //   · nhiều dòng khác **khoảng trắng** (`,string` vs `, string`; `,"zzzz…"` vs `, "zzzz…"`), không phải một;
        //   · và một khác biệt **thật sự có nghĩa khi tra sự cố**: bản đại lý dùng `TError.**ErrCarSv**.Ser_Part_OO_Get`,
        //     bản kho dùng `TError.**ErrCarSv_WH**.Ser_Part_OO_Get_WH` — **hai lớp hằng mã lỗi khác nhau** (#788 đếm được
        //     `ErrCarSv_WH` xuất hiện **128** lần toàn tầng).
        // ⇒ Kết luận "tương đương về **nghiệp vụ**" vẫn đúng; câu chữ "khác đúng một dòng khoảng trắng" thì **sai** và đã sửa.
        //
        // 🔴🔴 **BỔ SUNG — Ô LỌC "CÒN NỢ KHÁCH" CHỈ CÓ TÁC DỤNG MỘT CHIỀU**
        //   `string zzzzClauseWhereIsConNoKhach = "";`
        //   `if (strIsConNoKhach == TConst.Flag.Active) zzzzClauseWhereIsConNoKhach = "and t.SoLuongConNoKhach > 0";`
        //   ⇒ Chọn **"Có"** (`"1"`) thì lọc đúng. Chọn **"Không"** (`"0"`) — hoặc bất kỳ giá trị nào khác — thì mệnh đề
        //     **rỗng** ⇒ **trả TẤT CẢ**, gồm cả dòng còn nợ. Người dùng tưởng đang xem "phụ tùng đã trả hết cho khách",
        //     thực tế đang xem **toàn bộ**.
        //   📌 #491 có ghi "chỉ bật khi = 1" nhưng **chưa nêu hệ quả**; đây là chỗ khác nhau giữa *mô tả cơ chế* và
        //     *nói ra cái người dùng nhìn thấy*. Ghi bổ sung, không phải phát hiện mới về cơ chế.
        // 🔴 Tên cột nguyên văn: `SoLuongConNoKhach` (tiếng Việt không dấu) — giữ đúng khi tra cứu.
        // ===== 🔴 #491 BỔ SUNG BỘ LỌC THẬT CỦA `Ser_Part_OO_Get` (`BizCarSv.Service.cs:14874`) =====
        // ⚪ Cặp `_WH` (`WH.cs:27177`) khác **đúng một dòng khoảng trắng** ⇒ tương đương; đóng thêm một ca của
        //   #484 (**còn 11**).
        //
        // ⚪ **KIỂM TRA ÂM TÍNH QUAN TRỌNG (#410)** — thoạt nhìn tưởng bẫy nhưng KHÔNG phải:
        //   Năm tham số tên `…Pattern` (`OOPlateNo` · `PartCode` · `PartName` · `CVDV` · `GhiChu`) đi qua
        //   `SqlUtils.BuildClause` — vốn **ĐÒI toán tử ở đầu chuỗi**, thiếu là **bỏ im lặng**.
        //   Truy tới chỗ gọi (`MstPartService.cs:1428`): giá trị được bọc bằng `Util.GenLikeCondition2Percent(x)`,
        //   và hàm đó (`TERP.HTCClient/Common/Util.cs:81`) trả **`"like %{0}%"`** — **CÓ** toán tử ⇒ điều kiện CHẠY.
        //   ⇒ Ghi lại để lượt sau khỏi báo động nhầm. **Nhưng** phải kèm một sự thật khác:
        // 🔴 **BA bộ lọc CHẾT-THEO-NGƯỜI-GỌI**: cùng lời gọi đó truyền `""` cho `strCVDVPattern`,
        //   `strLoaiXePattern` và `strGhiChuPattern` ⇒ ba ô lọc này **không bao giờ chạy từ màn hiện có**
        //   (đúng lệ #466: "chết" là thuộc tính của TỪNG NGƯỜI GỌI, không phải của câu SQL).
        // ⚠️ `strLoaiXePattern` là ngoại lệ về CÁCH dựng: nó dùng `BuildClauseConditionSingle(…, "like", …)`
        //   ⇒ **tự cấp toán tử**, giá trị bind nguyên văn — khác hẳn năm cái kia. Ba lối dựng trong một hàm.
        // 🔴 Ô lọc **"còn nợ khách"** chỉ bật khi tham số bằng `Flag.Active` (**"1"**), và khi đó thêm
        //   `and t.SoLuongConNoKhach > 0` — điều kiện đặt trên **cột tính ở bảng tạm**, không phải cột gốc.
        //   MiniHTC chưa có cột đó ⇒ ánh xạ sang `QtyNeeded - QtyFulfilled > 0` và **nêu cờ**, không lặng lẽ đổi nghĩa.
        // ⚠️ `PartID`/`DealerCode` dùng `BuildClauseConditionList(…, "|")` ⇒ **danh sách IN**, mọi token là GIÁ TRỊ
        //   (không đọc toán tử) — người gọi truyền "= X" vào đây thì "=" thành một mã.
        app.MapGet("/api/servicepartoos", async (AppDbContext db, ITenantContext t, string? part, string? plate,
            string? status, string? partCodes, string? dealerCodes, string? loaiXe, string? cvdv, string? ghiChu,
            string? isConNoKhach) =>
        {
            var query = db.PartBackorders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(part)) query = query.Where(x => x.PartCode.Contains(part!.ToUpper()) || (x.PartName != null && x.PartName.Contains(part!)));
            if (!string.IsNullOrWhiteSpace(plate)) query = query.Where(x => x.OOPlateNo == plate);
            if (status == "Open") query = query.Where(x => x.SoLuongTra < x.SoLuongNo);
            else if (status == "Fulfilled") query = query.Where(x => x.SoLuongTra >= x.SoLuongNo);
            // #491: hai ô danh sách IN (nguồn tách bằng "|", KHÔNG đọc toán tử).
            if (!string.IsNullOrWhiteSpace(partCodes))
            {
                var codes = partCodes!.Split((char)124, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();
                if (codes.Count > 0) query = query.Where(x => codes.Contains(x.PartCode));
            }
            if (!string.IsNullOrWhiteSpace(dealerCodes))
            {
                var codes = dealerCodes!.Split((char)124, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();
                if (codes.Count > 0) query = query.Where(x => x.DealerCode != null && codes.Contains(x.DealerCode));
            }
            // #491: ba ô mà màn hiện có của nguồn truyền rỗng ⇒ ở nguồn là CHẾT-theo-người-gọi; MiniHTC cho dùng thật.
            if (!string.IsNullOrWhiteSpace(loaiXe)) query = query.Where(x => x.LoaiXe != null && x.LoaiXe.Contains(loaiXe!.Trim()));
            if (!string.IsNullOrWhiteSpace(cvdv)) query = query.Where(x => x.CVDV != null && x.CVDV.Contains(cvdv!.Trim()));
            if (!string.IsNullOrWhiteSpace(ghiChu)) query = query.Where(x => x.GhiChu != null && x.GhiChu.Contains(ghiChu!.Trim()));
            // #491: "còn nợ khách" — nguồn chỉ bật khi tham số = "1" (Flag.Active).
            var conNoKhachApplied = isConNoKhach == "1";
            if (conNoKhachApplied) query = query.Where(x => x.SoLuongNo - x.SoLuongTra > 0);
            var items = await query.OrderByDescending(x => x.Id).Take(500)
                .Select(x => new
                {
                    OONo = (string?)null, x.PartCode, x.PartName, PlateNo = x.OOPlateNo, QtyNeeded = x.SoLuongNo, QtyFulfilled = x.SoLuongTra,
                    remaining = x.SoLuongNo - x.SoLuongTra, Note = x.GhiChu, Status = x.SoLuongTra >= x.SoLuongNo ? "Fulfilled" : "Open",
                    x.LoaiXe, x.CVDV, x.DealerCode, x.NgayDatHang, x.NgayVeDuKien, x.NgayHenTra,
                    createdAt = x.CreatedDate.ToString("yyyy-MM-dd"),
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy   // #1318 §12
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, openCount = items.Count(i => i.Status == "Open"), items, mergedInto = "/api/partbackorders", conNoKhachApplied, conNoKhachMappedTo = "QtyNeeded - QtyFulfilled > 0", conNoKhachSourceColumn = "SoLuongConNoKhach (cot tinh o bang tam cua nguon)", patternParamsCarryOperator = true, deadForCallerFilters = new[] { "CVDV", "LoaiXe", "GhiChu" }, listFiltersAreInNotOperator = new[] { "partCodes", "dealerCodes" }, whTwinEquivalent = true, whTwinDiffIsNotOnlyWhitespace = "#789 DINH CHINH: #491 ghi cap _WH khac DUNG MOT dong khoang trang. DIFF chuan hoa tron ham cho thay con khac LOP HANG MA LOI (ban dai ly TError.ErrCarSv.Ser_Part_OO_Get vs ban kho TError.ErrCarSv_WH.Ser_Part_OO_Get_WH) va NHIEU dong khoang trang, chu khong phai mot. Nghiep vu van tuong duong", whUsesSeparateErrorClass = "#789: lop TError.ErrCarSv_WH.* xuat hien 128 lan toan tang (dem o #788) => hai khong gian ma loi cho cung mot nghiep vu; grep mot ten ma se bo sot nhanh kia", conNoKhachIsOneWayOnly = "#789: nguon viet zzzzClauseWhereIsConNoKhach = \"\" roi CHI gan \"and t.SoLuongConNoKhach > 0\" khi strIsConNoKhach == Flag.Active (=1). Moi gia tri khac — KE CA \"0\" (chi lay da tra het) — deu de menh de RONG => chon Khong thi tra TAT CA (ca con no lan het no), khong phai loc nguoc. O loc chi co tac dung MOT CHIEU" /*merge session-a*/  });
        }).RequireAuthorization();


        app.MapPost("/api/servicepartoos", (ServicePartOODto dto) => Results.BadRequest(new { error = "Phụ tùng nợ đã hợp nhất vào bản chuẩn Ser_Part_OO: /api/partbackorders (khoá biển số + mã PT).", route = "/api/partbackorders", page = "/partbackorder.html" })).RequireAuthorization();


        app.MapPost("/api/servicepartoos/{no}/fulfill", (string no, ServicePartFulfillDto dto) => Results.BadRequest(new { error = "Nguồn trả phụ tùng bằng cách cập nhật SoLuongTra (Ser_Part_OO_Update): POST /api/partbackorders.", route = "/api/partbackorders" })).RequireAuthorization();


        // ===== Nhập phụ tùng hàng loạt từ Excel (port 1:1 FrmImportPart, TCMotor) — tái dùng ServicePart =====
        // #1176 SUA SAI PHAN LOAI #938: doc lai FrmImportPart.cs (CA HAI ban WinForm) xac nhan no goi THANG
        // _mstService.Ser_Mst_Part_Import(dt_Service.Copy()) — CUNG MOT ham nguon voi kenh WS "import-catalog"
        // (BizCarSv.Service.cs:5843), KHONG PHAI "hai kenh doc lap" nhu #938 tung ket luan. Luoi Excel WinForm
        // CO san hai cot GroupName/TypeName (FrmImportPart.cs:59-60, "Loai vat tu"/"Loai hang") — nguon AP DUNG
        // VO DIEU KIEN cho MOI caller: override theo TST_Mst_Part, guard PartGroup/PartType theo ten+dealer+active,
        // va dong bo Ser_Inv_PartPrice (khoa PartID+DateEffect=hom nay). Port cu (#256/#938) chi ghi 5/10 truong,
        // bo qua ca ba hanh vi tren VA audit-trail — vá đủ, đúng khuôn #1174/#1175.
        app.MapPost("/api/serviceparts/import", async (ServicePartImportDto dto, string? dealerCode,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var rows = dto.Rows ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dòng nào để nhập." });
            var dl = (dealerCode ?? "").Trim();
            var errors = new List<object>();
            // Phát hiện trùng mã trong lô nhập — nguồn `MSG_WARNING_DUPLICATE_PARTCODE` = "Mã phụ tùng trùng nhau".
            // ===== 🔴 #256 CỐ Ý KHÔNG thêm guard ký tự đặc biệt ở đây =====
            // Bản đồ regex #249 liệt kê `FrmImportPart.cs` là màn "dùng `regex.IsMatch`". Nhưng mở ra đọc
            // (:110-114) thì **cả khối guard BỊ COMMENT**:
            //     `//if (this.regex.IsMatch(strPartCode))`
            //     `//{ Util.ShowWarningMsgBox(ErrorMessage.MSG_WARNING_KEYSPE_PARTCODE); return; }`
            // ⇒ nguồn **cố ý tắt** kiểm ký tự đặc biệt cho import PHỤ TÙNG (khác `FrmImportService` vốn còn SỐNG,
            //   và khác `FrmPartPriceImport` cũng còn SỐNG). Thêm guard ở đây = **chặt hơn nguồn**, chặn nhầm
            //   mã phụ tùng hợp lệ của NCC. Giữ nguyên, không vá. (md5 `cbd2ec62` — KHỚP 2 máy.)
            var seen = new HashSet<string>();
            int created = 0, updated = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var line = i + 1;
                var code = (row.PartCode ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(code)) { errors.Add(new { line, error = "Thiếu mã phụ tùng." }); continue; }
                var vieName = row.VieName; var unit = row.Unit; var vat = row.VAT; var price = row.Price;
                var tst = await db.TstParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TSTPartCode == code);
                if (tst is not null) { vieName = tst.VieName; unit = tst.Unit; vat = tst.VAT; price = tst.TSTPrice; }
                if (string.IsNullOrWhiteSpace(vieName)) { errors.Add(new { line, code, error = "Ser_Mst_Part_Import_VieNameNotEmty" }); continue; }
                if (string.IsNullOrWhiteSpace(unit)) { errors.Add(new { line, code, error = "Ser_Mst_Part_Import_UnitNotEmty" }); continue; }
                if (price is null) { errors.Add(new { line, code, error = "Ser_Mst_Part_Import_PriceNotEmty" }); continue; }
                if (row.MinQuantity is null) { errors.Add(new { line, code, error = "Ser_Mst_Part_Import_MinQuantityNotEmty" }); continue; }
                if (row.Cost is null) { errors.Add(new { line, code, error = "Ser_Mst_Part_Import_CostNotEmty" }); continue; }
                if (vat is null) { errors.Add(new { line, code, error = "Ser_Mst_Part_Import_VATNotEmty" }); continue; }
                if (!seen.Add(code)) { errors.Add(new { line, code, error = "Mã phụ tùng bị trùng trong file nhập." }); continue; }
                var group = await db.PartGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupName == row.GroupName && x.FlagActive == "1");
                if (group is null) { errors.Add(new { line, code, error = "Ser_Mst_Part_Import_PartGroupNotFound", row.GroupName }); continue; }
                var type = await db.SerPartTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TypeName == row.TypeName && x.FlagActive == "1");
                if (type is null) { errors.Add(new { line, code, error = "Ser_Mst_Part_Import_PartTypeNotFound", row.TypeName }); continue; }
                var ex = await db.ServiceParts.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.PartCode == code && p.DealerCode == dl);
                var by1176 = (partnerUserCode ?? "system").Trim(); var now1176 = DateTime.Now;
                var isNewPart1176 = ex is null;
                if (ex is null) { ex = new ServicePart { OrgId = t.OrgId, PartCode = code, DealerCode = dl }; db.ServiceParts.Add(ex); created++; }
                else updated++;
                if (isNewPart1176) { ex.CreatedDate = now1176; ex.CreatedBy = by1176; }
                ex.LogLUDateTime = now1176; ex.LogLUBy = by1176;
                ex.EngName = row.EngName; ex.PartName = vieName; ex.Unit = unit; ex.Model = row.Model;
                ex.VAT = vat; ex.MinQuantity = row.MinQuantity.Value; ex.Cost = row.Cost.Value; ex.Price = price.Value;
                ex.PartGroupCode = group.GroupCode; ex.PartTypeID = type.Id; ex.FlagActive = "1";
                var priceRow = await db.PartPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == code && x.EffectiveDate == now1176.Date);
                var isNewPrice1176 = priceRow is null;
                if (priceRow is null) { priceRow = new PartPrice { OrgId = t.OrgId, PartCode = code, EffectiveDate = now1176.Date }; db.PartPrices.Add(priceRow); }
                priceRow.PartName = vieName; priceRow.Price = price.Value; priceRow.IsActive = "1";
                if (isNewPrice1176) { priceRow.CreatedDate = now1176; priceRow.CreatedBy = by1176; }
                priceRow.LogLUDateTime = now1176; priceRow.LogLUBy = by1176;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = rows.Count, created, updated, errorCount = errors.Count, errors,
                tstOverrideNote = "PartCode co trong TST_Mst_Part thi VieName/Unit/VAT/Price lay tu TST, bo qua gia tri Excel gui." });
        }).RequireAuthorization();


        // ===== Xe khách trong hệ thống dịch vụ (ServiceCar — port 1:1 FrmCarInfo, TCMotor) =====
        app.MapGet("/api/servicecars", async (AppDbContext db, ITenantContext t, string? q, string? model, string? active) =>
        {
            var query = db.ServiceCars.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.FrameNo.Contains(q!.ToUpper()) || (x.PlateNo != null && x.PlateNo.Contains(q!)) || (x.CusName != null && x.CusName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(model)) query = query.Where(x => x.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderBy(x => x.FrameNo).Take(500).Select(x => new
            {
                x.FrameNo, x.PlateNo, x.EngineNo, x.ModelCode, x.ColorCode, x.TradeMark, x.ProductYear, x.CurrentKm, x.CusName, x.CusMobile, x.FlagActive,
                x.MemberCarID, x.DealerCode, x.CusID,
                // #222 §12: 8 trường mới phải chiếu ở CẢ GET
                x.CarID, x.SalesCarID, x.DateBuyCar, x.InsNo, x.InsContractNo, x.InsStartDate, x.InsFinishedDate, x.Note, x.PlateColorCode, x.CurrentServiceDate,
                x.SerialNo, x.BatteryNo, x.ProductionCode,                                    // #333 §12
                x.CusConfirmedWarrantyDate, x.WarrantyExpiresDate, x.WarrantyKM,              // #333 §12
                warrantyRegistrationDate = x.WarrantyRegistrationDate.HasValue                // #334 §12
                    ? x.WarrantyRegistrationDate.Value.ToString("yyyy-MM-dd") : "",
                warrantyDate = x.WarrantyDate.HasValue ? x.WarrantyDate.Value.ToString("yyyy-MM-dd") : ""
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== 🔴 #333 MA TRẬN KÊNH ⇄ CỘT của họ `ProcessSaveCar01` (`BizCarSv.Customer.cs`) =====
        // **NĂM WebMethod LIVE** trong `WSCarSv.asmx.cs`, mỗi cái dùng một biến thể riêng ghi **cùng bảng `Ser_Car`**:
        //   `SerCustomerCarSalesCreate_New20180817` (:20859) → `…_New20180817`
        //   `SerCustomerCarSalesCreate_SBHOnline`   (:20936) → `…_SBHOnline`
        //   `SerCustomerCarSync_FromPDI`            (:34830) → `…_FromPDI` **và** `…_FromPDIExt`
        //   `CarSv_Ser_CustomerCar_SalesCreate_New20180622` (:37005) ┐ **cùng** dùng `…_New20180622`
        //   `CarSv_Ser_CustomerCar_MBSCreate`               (:37099) ┘
        //   Bản trần `ProcessSaveCar01` chỉ được gọi từ `WSCarSv.cs` (KHÔNG phải codebehind `.asmx.cs`) ⇒ chết.
        //
        // Cột NGOÀI 12 cột chung — không kênh nào ghi đủ:
        //   kênh          | Serial | Battery | ModelID | 3 cột bảo hành | ProductionCode | Created* | LogLU*
        //   N20180817     |   ✔    |    ✔    |    –    |       –        |       –        |    –     |   –
        //   SBHOnline     |   ✔    |    ✔    |    –    |       ✔        |       –        |    –     |   –
        //   FromPDI       |   ✔    |    ✔    |    ✔    |       –        |       –        |    ✔     |   –
        //   FromPDIExt    |   ✔    |    ✔    |    –    |       –        |       –        |    –     |   –  (SQL update)
        //   N20180622     |   –    |    –    |    ✔    |       –        |       ✔        |    –     |   ✔
        //
        // 🔴 `_New20180622` là biến thể **NGÀY MỚI NHẤT** nhưng lại là bản LIVE **DUY NHẤT KHÔNG** ghi
        //   `SerialNo`/`BatteryNo` — thêm một lần "mới nhất = đầy đủ nhất" là SAI. Nó còn phục vụ **hai** WebMethod.
        // ⚠️ `FromPDIExt` ghi bằng **SQL `update … set t.SerialNo/t.BatteryNo`**, không qua DataTable ⇒ máy quét
        //   đếm cột theo `["X"] =` trả về **0 cột** cho nó. Bốn dạng ghi cột (lệ #314) vẫn còn hiệu lực.
        // ⚠️ `VIN` **không phải cột ghi**: nguồn dùng `row["VIN"]` làm **cột ĐẦU VÀO** rồi gán
        //   `newRow["FrameNo"] = row["VIN"]`. Mẫu quét `\["X"\]\s*=` bắt nhầm cả `row["VIN"] ==` (so sánh)
        //   ⇒ đã siết thành `=[^=]`. Cùng loại lỗi đếm với #310/#314.
        //
        // ===== 🔴 #334 ĐƯỜNG **SỬA** XE — `ProcessUpdateCar*` (`BizCarSv.zzzzCode.cs`) =====
        // TRACE TWIN theo ĐƯỜNG GỌI (lệ #332), **hai** bản còn sống trong codebehind `WSCarSv.asmx.cs`:
        //   `Ser_Customer_Update01_New20220926` (:7515)  → `ProcessUpdateCar_New20220926`  ⇒ **24 cột**
        //   `OS_Ser_Customer_Update01`          (:36073) → `ProcessUpdateCar_New20210802`  ⇒ **21 cột**
        //   Hai bản CHẾT: `Ser_Customer_Update01` (chỉ gọi từ `WSCarSv.cs`, **không** phải codebehind) và
        //     `…_New20180619` (chỉ còn trong ảnh chụp cũ `.asmx.20210208/.20210412.cs`).
        //
        // 🔴 Ba cột kênh **OS (đối tác)** KHÔNG sửa được, kênh nội bộ thì có:
        //   `PlateColorCode` · `WarrantyExpiresDate` · `WarrantyKM`
        //   ⇒ đối tác gọi OS API không bao giờ đổi được màu biển và hạn bảo hành mở rộng. Cùng bảng `Ser_Car`.
        //   (Trùng mô-típ #332/#333: **một bảng, mỗi kênh một tập cột**.)
        //
        // ✅ ĐÃ KIỂM `alColumnEffective`: khác #331 (nơi danh sách để RỖNG = biến chết), hai bản này **có nạp**
        //   danh sách, nên tập cột lưu thật = giao của (cột được gán) ∩ (danh sách hiệu lực). Đã trích cả hai
        //   và chúng **trùng khít** tập cột gán (24 và 21) ⇒ không có cột nào bị âm thầm loại. Ghi lại vì nếu
        //   lệch thì mọi con số cột ở trên đều sai.
        //
        // 🔴 RỖNG = **XOÁ** ở đường sửa: nguồn viết `if (!IsEmpty(x)) { ghi } else { ghi DBNull }` cho
        //   `ProductYear` · `WarrantyRegistrationDate` · `PlateColorCode` … ⇒ gửi lên rỗng là **xoá giá trị cũ**,
        //   KHÁC nhóm "rỗng = giữ nguyên" của lịch hẹn (#323). Port gán thẳng `ex.X = dto.X` ⇒ cùng kết quả.
        // ⚠️ `WarrantyRegistrationDate` nguồn `Convert.ToDateTime(...).ToString("yyyy-MM-dd")` ⇒ **CẮT còn NGÀY**.
        //
        // Upsert theo số khung (VIN). Guard km không giảm (chỉ tăng hoặc giữ).
        // ===== 🔴 #458 TRA CỨU XE KÈM DỮ LIỆU GHÉP — `SerCarGet_New20210816` (`BizCarSv.Car.cs:1181`) =====
        // TRACE 4 TẦNG (không map theo tên): nút *"Cập nhật TTKH"* của màn báo giá lịch hẹn
        //   (`Views/Appointment/FrmQuotationApp.cs:1955 btnCapNhatTTKH_Click`) → `MstCarService.SerCarGet`
        //   (`:161`, 11 tham số) → WS `SerCarGet` → biz **`SerCarGet_New20210816`**.
        //   ⚠️ Trong `BizCarSv.Car.cs` CÒN một hàm tên trần `SerCarGet` (`:967`) — **KHÔNG WebMethod nào gọi**
        //     (WS chỉ gọi `_New20210816`, `_FromMemberNo`, `_WH`) ⇒ bản trần **CHẾT**. Đây đúng là trường hợp
        //     ngược với #455: lần này bản MANG HẬU TỐ NGÀY mới là bản sống. ⇒ Chỉ `grep` nơi gọi mới biết.
        //
        // 🔴 KẾT QUẢ SAI HÌNH DẠNG Ở NGUỒN: câu lệnh chọn `t.*` **và** `cus.*` — hai bảng dùng chung nhiều tên cột
        //   (`DealerCode`, `CusID`, `CreatedAt`…) ⇒ `DataTable` tự đổi tên cột trùng thành `CusID1`, `DealerCode1`…
        //   Form đọc theo TÊN nên thứ tự cột đổi là hỏng. Port trả **đối tượng lồng** (`car` / `customer`) để
        //   không tái hiện cái bẫy đó — sai lệch **CỐ Ý**, ghi cờ `wildcardColumnCollisionInSource`.
        // 🔴 `inner join Ser_Customer cus on cus.DealerCode = t.DealerCode **and** cus.CusID = t.CusID` — nối HAI
        //   cột và là INNER ⇒ xe có khách thuộc **đại lý khác** thì **mất hẳn lúc ĐỌC** (luật #410).
        //   Đếm và trả `droppedByCustomerDealerMismatch`.
        // ⚪ `left join ser_insurance` nối `InsNo` **và** `DealerCode`, WHERE không đụng tới `sin` ⇒ LEFT còn SỐNG.
        //   Ba `left join` danh mục (tỉnh/huyện/model) cũng sống. Kiểm tra âm tính, ghi để khỏi soi lại.
        // ⚠️ `#region // Check` của nguồn **RỖNG** — không có guard nào (đã đọc, không suy đoán).
        // ⚠️ **KHÔNG có `ORDER BY`** ⇒ thứ tự trả về không xác định. Port sắp theo `FrameNo` + cờ `sourceHasNoOrderBy`.
        // ⚠️ Tầng service bọc **mọi** tham số thành `"= " + giá trị` ⇒ `BuildClause` đủ toán tử, **không** dính bẫy
        //   điều kiện chết (#410). Nhưng màn này truyền `strIsActive = ""` ⇒ **xe đã ngừng theo dõi VẪN hiện**.
        // ⚠️ Cột lệch tên: nguồn lấy `sin.TelePhone`, MiniHTC lưu `SerInsurance.Phone`; và `SerInsurance` chưa có
        //   `DealerCode` nên vế nối theo đại lý của bảo hiểm **chưa áp** — ghi cờ, không bịa cột.
        app.MapGet("/api/servicecars/detail", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? carId, string? cusId, string? plateNo, string? frameNo,
            string? engineNo, string? modelId, string? tradeMarkCode, string? salesCarId,
            string? insNo, string? isActive) =>
        {
            var cars = db.ServiceCars.Where(x => x.OrgId == t.OrgId);
            // 11 bộ lọc của nguồn, tất cả là so BẰNG (service bọc "= "), không phải LIKE.
            if (!string.IsNullOrWhiteSpace(dealerCode)) cars = cars.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(carId)) cars = cars.Where(x => x.CarID == carId);
            if (!string.IsNullOrWhiteSpace(cusId)) cars = cars.Where(x => x.CusID == cusId);
            if (!string.IsNullOrWhiteSpace(plateNo)) cars = cars.Where(x => x.PlateNo == plateNo);
            if (!string.IsNullOrWhiteSpace(frameNo)) cars = cars.Where(x => x.FrameNo == frameNo);
            if (!string.IsNullOrWhiteSpace(engineNo)) cars = cars.Where(x => x.EngineNo == engineNo);
            if (!string.IsNullOrWhiteSpace(modelId)) cars = cars.Where(x => x.ModelCode == modelId);
            if (!string.IsNullOrWhiteSpace(tradeMarkCode)) cars = cars.Where(x => x.TradeMark == tradeMarkCode);
            if (!string.IsNullOrWhiteSpace(salesCarId)) cars = cars.Where(x => x.SalesCarID == salesCarId);
            if (!string.IsNullOrWhiteSpace(insNo)) cars = cars.Where(x => x.InsNo == insNo);
            if (!string.IsNullOrWhiteSpace(isActive)) cars = cars.Where(x => x.FlagActive == isActive);

            var carList = await cars.OrderBy(x => x.FrameNo).Take(500).AsNoTracking().ToListAsync();

            var custs = await db.ServiceCustomers.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.CusCode, x.CusName, x.DealerCode, x.Address, x.Mobile, x.Tel, x.Email,
                                   x.ProvinceCode, x.DistrictCode, x.Sex, x.ContName, x.ContMobile }).ToListAsync();
            // Khoá ghép ĐÚNG nguồn: (DealerCode, CusID) — không phải mình CusID.
            var custByKey = custs.Where(x => x.DealerCode != null)
                .GroupBy(x => x.DealerCode + "|" + x.CusCode).ToDictionary(g => g.Key, g => g.First());

            var before = carList.Count;
            var paired = carList
                .Select(c => new { c, cus = (c.DealerCode != null && c.CusID != null
                                             && custByKey.ContainsKey(c.DealerCode + "|" + c.CusID))
                                            ? custByKey[c.DealerCode + "|" + c.CusID] : null })
                .Where(p => p.cus != null).ToList();   // INNER join của nguồn
            var droppedByCustomerDealerMismatch = before - paired.Count;

            var provinces = await db.MstProvinces.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.ProvinceCode, x.ProvinceName }).ToListAsync();
            var provByCode = provinces.GroupBy(x => x.ProvinceCode).ToDictionary(g => g.Key, g => g.First().ProvinceName);
            var districts = await db.MstDistricts.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.ProvinceCode, x.DistrictCode, x.DistrictName }).ToListAsync();
            var distByKey = districts.GroupBy(x => x.ProvinceCode + "|" + x.DistrictCode)
                .ToDictionary(g => g.Key, g => g.First().DistrictName);
            var models = await db.ServiceModels.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.ModelCode, x.ModelName, x.ProductionCode }).ToListAsync();
            var modelByCode = models.GroupBy(x => x.ModelCode).ToDictionary(g => g.Key, g => g.First());
            var inss = await db.SerInsurances.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.InsNo, x.InsVieName, x.Telephone, x.Taxcode, x.Address }).ToListAsync();
            var insByNo = inss.GroupBy(x => x.InsNo).ToDictionary(g => g.Key, g => g.First());

            var items = paired.Select(p => new
            {
                car = new
                {
                    p.c.CarID, p.c.FrameNo, p.c.PlateNo, p.c.EngineNo, p.c.ModelCode, p.c.ColorCode,
                    p.c.TradeMark, p.c.ProductYear, p.c.CurrentKm, p.c.DealerCode, p.c.CusID,
                    p.c.SalesCarID, p.c.InsNo, p.c.FlagActive, p.c.CurrentServiceDate,
                },
                customer = new
                {
                    CusID = p.cus!.CusCode, p.cus.CusName, p.cus.Address, p.cus.Mobile, p.cus.Tel,
                    p.cus.Email, p.cus.Sex, p.cus.ContName, p.cus.ContMobile,
                    p.cus.ProvinceCode, p.cus.DistrictCode,
                },
                // 4 cột từ bảo hiểm (nguồn: sin.InsVieName/TelePhone/TaxCode/Address)
                InsName = p.c.InsNo != null && insByNo.ContainsKey(p.c.InsNo) ? insByNo[p.c.InsNo].InsVieName : null,
                InsPhone = p.c.InsNo != null && insByNo.ContainsKey(p.c.InsNo) ? insByNo[p.c.InsNo].Telephone : null,
                InsTaxCode = p.c.InsNo != null && insByNo.ContainsKey(p.c.InsNo) ? insByNo[p.c.InsNo].Taxcode : null,
                InsAddress = p.c.InsNo != null && insByNo.ContainsKey(p.c.InsNo) ? insByNo[p.c.InsNo].Address : null,
                // tỉnh / huyện của KHÁCH (nguồn đặt tiền tố mp_ / md_)
                mp_ProvinceCode = p.cus.ProvinceCode,
                mp_ProvinceName = p.cus.ProvinceCode != null && provByCode.ContainsKey(p.cus.ProvinceCode)
                    ? provByCode[p.cus.ProvinceCode] : null,
                md_DistrictCode = p.cus.DistrictCode,
                md_DistrictName = p.cus.ProvinceCode != null && p.cus.DistrictCode != null
                    && distByKey.ContainsKey(p.cus.ProvinceCode + "|" + p.cus.DistrictCode)
                    ? distByKey[p.cus.ProvinceCode + "|" + p.cus.DistrictCode] : null,
                // model (nguồn đặt tiền tố smm_)
                smm_ModelID = p.c.ModelCode,
                smm_ModelName = p.c.ModelCode != null && modelByCode.ContainsKey(p.c.ModelCode)
                    ? modelByCode[p.c.ModelCode].ModelName : null,
                smm_ProductionCode = p.c.ModelCode != null && modelByCode.ContainsKey(p.c.ModelCode)
                    ? modelByCode[p.c.ModelCode].ProductionCode : null,
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                droppedByCustomerDealerMismatch,
                sourceHasNoOrderBy = true,
                wildcardColumnCollisionInSource = true,
                inactiveCarsIncludedWhenIsActiveEmpty = string.IsNullOrWhiteSpace(isActive),
                insuranceDealerLegNotApplied = true,
                deadTwinNote = "Biz tên trần SerCarGet (Car.cs:967) KHÔNG có WebMethod nào gọi — bản sống là _New20210816.",
            });
        }).RequireAuthorization();


        app.MapPost("/api/servicecars", async (ServiceCarDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.FrameNo)) return Results.BadRequest(new { error = "Chưa nhập số khung (VIN)." });
            if (dto.CurrentKm < 0) return Results.BadRequest(new { error = "Số km không hợp lệ." });
            var vin = dto.FrameNo.Trim().ToUpperInvariant();
            var ex = await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.FrameNo == vin);
            if (ex is not null)
            {
                if (dto.CurrentKm < ex.CurrentKm) return Results.BadRequest(new { error = $"Số km mới ({dto.CurrentKm}) không được nhỏ hơn số km hiện tại ({ex.CurrentKm})." });
                ex.PlateNo = dto.PlateNo; ex.EngineNo = dto.EngineNo; ex.ModelCode = dto.ModelCode; ex.ColorCode = dto.ColorCode; ex.TradeMark = dto.TradeMark; ex.ProductYear = dto.ProductYear; ex.CurrentKm = dto.CurrentKm; ex.WarrantyDate = dto.WarrantyDate; ex.CusName = dto.CusName; ex.CusMobile = dto.CusMobile; ex.FlagActive = "1"; ex.PlateColorCode = dto.PlateColorCode;   // #382
                // 🔴 #223: sweep hai-nhánh phát hiện `CusID`/`DealerCode` CHỈ được gán khi TẠO MỚI ⇒ sửa xe đã có
                //    thì hai trường này không bao giờ đổi được. Nguồn `CarUpdate` CÓ gửi cả hai
                //    (`_serCar.CusID`, `_serCar.DealerCode` — MstCarService.cs:109) ⇒ phải cập nhật.
                //    Riêng `MemberCarID` KHÔNG nằm trong `CarUpdate`: nó có lệnh RIÊNG
                //    (`CarSv_SerCarUpdate_MemberCarID` → `POST /api/servicecars/{frameNo}/membercar`)
                //    nên CỐ Ý chỉ gán lúc tạo mới — không phải bỏ sót.
                ex.CusID = dto.CusID; ex.DealerCode = dto.DealerCode;
                // ===== #222 parity: 8 trường còn thiếu của `CarUpdate` (tầng service) =====
                ex.CarID = dto.CarID;
                ex.SalesCarID = dto.SalesCarID;
                ex.DateBuyCar = dto.DateBuyCar;
                ex.InsNo = dto.InsNo;
                ex.InsContractNo = dto.InsContractNo;
                ex.InsStartDate = dto.InsStartDate;
                ex.InsFinishedDate = dto.InsFinishedDate;
                ex.Note = dto.Note;
                ex.PlateColorCode = dto.PlateColorCode;   // #332 §12
                // ===== 🔴 #333 BẤT ĐỐI XỨNG TẠO/SỬA CỦA NGUỒN — port CÓ CHỦ ĐÍCH khác nguồn =====
                // `ProcessSaveCar01_SBHOnline` ghi ba cột bảo hành ở nhánh **TẠO**, nhưng ở nhánh **SỬA**
                //   cả khối bị **comment** (`//20210408`):
                //     `//if (!StringUtils.IsEmpty(row["CusConfirmedWarrantyDate"]…)) { … }`
                //   ⇒ sửa xe thì ba cột bảo hành **rơi im lặng**, người dùng không được báo gì.
                //   Không có chú thích giải thích ⇒ là sót, không phải luật (lệ #272/#275) ⇒ web GHI cả khi sửa,
                //   và trả `warrantyFieldsUpdatedWebOnly` để lệch với WinForm là lệch **nhìn thấy được**.
                ex.SerialNo = dto.SerialNo; ex.BatteryNo = dto.BatteryNo;
                ex.ProductionCode = dto.ProductionCode;
                var warrantyTouched = dto.CusConfirmedWarrantyDate is not null
                    || dto.WarrantyExpiresDate is not null || dto.WarrantyKM is not null;
                ex.CusConfirmedWarrantyDate = dto.CusConfirmedWarrantyDate;
                ex.WarrantyExpiresDate = dto.WarrantyExpiresDate;
                ex.WarrantyKM = dto.WarrantyKM;
                // #334 §12: cả hai bản LIVE của đường sửa đều ghi `WarrantyRegistrationDate`, nhưng cổng upsert
                //   này chưa hề gán nó (trước nay chỉ đặt được qua `POST /api/servicecars/warranty-reg-batch`).
                //   Nguồn cắt còn NGÀY ⇒ `.Date`.
                ex.WarrantyRegistrationDate = dto.WarrantyRegistrationDate?.Date;
                await db.SaveChangesAsync();
                return Results.Ok(new
                {
                    ex.FrameNo, updated = true,
                    warrantyFieldsUpdatedWebOnly = warrantyTouched,
                    warrantyNote = warrantyTouched
                        ? "Nguồn KHÔNG ghi ba cột bảo hành khi SỬA (khối bị comment 20210408); web có ghi."
                        : null,
                });
            }
            var r = new ServiceCar { OrgId = t.OrgId, FrameNo = vin, PlateNo = dto.PlateNo, EngineNo = dto.EngineNo, ModelCode = dto.ModelCode, ColorCode = dto.ColorCode, TradeMark = dto.TradeMark, ProductYear = dto.ProductYear, CurrentKm = dto.CurrentKm, WarrantyDate = dto.WarrantyDate, CusName = dto.CusName, CusMobile = dto.CusMobile,
                MemberCarID = dto.MemberCarID, DealerCode = dto.DealerCode, CusID = dto.CusID, FlagActive = "1",
                // #222 parity: 8 trường của `CarUpdate`
                CarID = dto.CarID, SalesCarID = dto.SalesCarID, DateBuyCar = dto.DateBuyCar, InsNo = dto.InsNo, InsContractNo = dto.InsContractNo, InsStartDate = dto.InsStartDate, InsFinishedDate = dto.InsFinishedDate, Note = dto.Note, PlateColorCode = dto.PlateColorCode,
                // #333 §12 — sáu cột của họ `ProcessSaveCar01`.
                SerialNo = dto.SerialNo, BatteryNo = dto.BatteryNo, ProductionCode = dto.ProductionCode,
                CusConfirmedWarrantyDate = dto.CusConfirmedWarrantyDate,
                WarrantyExpiresDate = dto.WarrantyExpiresDate, WarrantyKM = dto.WarrantyKM,
                WarrantyRegistrationDate = dto.WarrantyRegistrationDate?.Date };   // #334 §12, cắt còn NGÀY
            db.ServiceCars.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.FrameNo, updated = false });
        }).RequireAuthorization();


        // ===== 🔴🔴 #948 companion-scan (#403/#947 mở rộng): `ProcessSaveCar20220926` (helper nội bộ của
        // `Ser_CustomerUpdateCarCreate20220926`, LIVE — `Customer.cs:6931`, "hàm mang dấu ngày không `_New`" #798-note)
        // — CHƯA CÓ đường đăng ký xe MỚI kèm guard chặn trùng biển số =====
        // KHÁC `POST /api/servicecars` ở trên (upsert theo `FrameNo`/VIN, không chặn trùng biển số ở đại lý khác xe):
        // nguồn ở đây CHỈ CHO TẠO MỚI (không sửa), và guard `CheckExistPlateNo` **CHẶN** nếu biển số ĐÃ tồn tại
        // (đang Active) trong CÙNG đại lý — ngược hẳn với semantics upsert. Chỉ ghi các cột KHÁC RỖNG (giữ DBNull
        // cho cột rỗng, không XOÁ vì đây là tạo mới).
        app.MapPost("/api/servicecars/register-new", async (ServiceCarDto dto, AppDbContext db, ITenantContext t) =>
        {
            var dl = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var plate = (dto.PlateNo ?? "").Trim().ToUpperInvariant();
            if (!string.IsNullOrWhiteSpace(plate))
            {
                var dup = await db.ServiceCars.AnyAsync(x => x.OrgId == t.OrgId && x.PlateNo == plate && x.DealerCode == dl && x.FlagActive == "1");
                if (dup) return Results.Conflict(new { error = "Ser_PlateNo_Exist", plateNo = plate, dealerCode = dl });
            }
            var r = new ServiceCar
            {
                OrgId = t.OrgId, FrameNo = dto.FrameNo, DealerCode = dl, CusID = dto.CusID,
                ModelCode = dto.ModelCode, PlateNo = dto.PlateNo, EngineNo = dto.EngineNo,
                ProductYear = dto.ProductYear, ColorCode = dto.ColorCode, WarrantyRegistrationDate = dto.WarrantyRegistrationDate?.Date,
                CurrentKm = dto.CurrentKm, TradeMark = dto.TradeMark, SalesCarID = dto.SalesCarID,
                InsStartDate = dto.InsStartDate, InsNo = dto.InsNo, InsFinishedDate = dto.InsFinishedDate,
                InsContractNo = dto.InsContractNo, SerialNo = dto.SerialNo, BatteryNo = dto.BatteryNo,
                Note = dto.Note, WarrantyExpiresDate = dto.WarrantyExpiresDate, CusConfirmedWarrantyDate = dto.CusConfirmedWarrantyDate,
                WarrantyKM = dto.WarrantyKM, PlateColorCode = dto.PlateColorCode, FlagActive = "1",
            };
            db.ServiceCars.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.FrameNo, r.PlateNo, r.CusID,
                note = "Nguon: ProcessSaveCar20220926 (helper cua Ser_CustomerUpdateCarCreate20220926) — CHI TAO MOI, chan trung bien so trong dai ly, khac upsert cua /api/servicecars." });
        }).RequireAuthorization();


        // 🔴 GÁN MÃ XE HỘI VIÊN (Loyalty) cho xe dịch vụ — port `CarSv_SerCarUpdate_MemberCarID`
        // (`DMS-Loyalty/DMS/TERP.BizDMS/Biz.zzzz.iNOS.CarSv.cs:2630-2770`, hệ CHỈ có trên máy 150).
        // ===== 🔴🔴🔴 #745 `CarSv_SerCarUpdate_KeyVIN` / `_KeyPlateNo` — API NGOÀI SỬA XE + CHỦ XE =====
        // `BizCarSv.Customer.cs` :18910-19455 md5 `c4431620` và :18364-18909 md5 `55393b96` — **cùng 506 dòng active**.
        // DIFF chuẩn hoá trọn hàm ra **đúng 8 cụm**, tất cả hợp lý: tên hàm · mã lỗi · vị trí `strFrameNo` trong chữ ký ·
        //   khoá tra (`sc.FrameNo = @FrameNo` vs `sc.PlateNo = @PlateNo`) · cột được phép sửa (bản khoá-VIN cho sửa
        //   **PlateNo**, bản khoá-biển cho sửa **FrameNo**) · và **một khác biệt khoảng trắng** `if(` vs `if (`
        //   ⇒ dấu hiệu **sinh đôi chép tay**, không phải sinh từ khuôn. KHÁC `SerCarUpdate` (#399) — đó là đường của form.
        //
        // ⛔⛔ **#748 RÚT LẠI TOÀN BỘ MỤC NGAY DƯỚI ĐÂY — TÔI ĐÃ ĐỌC SÓT MỘT DÒNG.**
        //   Ở #748 (cụm `SerEngineer*`) tôi gặp lại đúng khuôn này và đọc kỹ hơn phần khai báo:
        //     `bool **bIsWSMain** = string.Equals(_strConfig_FlagIsWSMain, TConst.Flag.Yes);`
        //     `bool bNeedTransaction_Dealer = true;`
        //     `**if (bIsWSMain) bNeedTransaction_Dealer = false;**`   ← dòng tôi đã bỏ sót ở #745
        //   Grep lại chính hàm `CarSv_SerCarUpdate_KeyVIN`: ba dòng trên **CÓ ĐỦ** (dòng 32/35/36). Nghĩa là
        //   `bNeedTransaction_Dealer` **không phải** một cờ transaction thuần — nó là **"đang chạy ở WS đại lý hay WS Main"**.
        //   Và ở WS Main thì `_dbDealer` **CHÍNH LÀ** `_dbMain` (đã chứng minh ở #733: `if (bIsWSMain) s_dbCache_Dealer = s_dbCache_Main;`)
        //   ⇒ nếu vẫn `_dbDealer.SaveData(...)` thì **ghi trùng lần thứ hai lên cùng một CSDL**.
        //   ⇒ `if (bNeedTransaction_Dealer) _dbDealer.SaveData(...)` là **ĐÚNG VÀ CẦN THIẾT**, không phải mìn.
        //   📌 Lỗi của tôi: grep `bool bNeedTransaction` chỉ bắt dòng **khai báo** và thấy `= true`, nên bỏ mất dòng
        //     **gán lại** ngay bên dưới. Khuôn "khai báo `= true` rồi gán lại có điều kiện" làm mọi phép grep một-dòng nói dối.
        // (Giữ nguyên văn mục sai bên dưới để lượt sau đối chiếu được, KHÔNG xoá dấu vết.)
        // ``🔴🔴🔴 CỜ TRANSACTION BỊ DÙNG LÀM CỜ "CÓ GHI HAY KHÔNG"`` — SAI, xem đính chính trên:
        //     `_dbMain.SaveData("Ser_Car", …);`
        //     `_dbWH.SaveData("Ser_Car", …);`
        //     `**if (bNeedTransaction_Dealer)** _dbDealer.SaveData("Ser_Car", …);`   ← và y hệt cho `Ser_Customer`
        //   `bNeedTransaction_Dealer` sinh ra để trả lời "có mở transaction không", **không phải** "có ghi DB đại lý không".
        //   Hôm nay cả ba cờ đều `true` nên chưa lộ; nhưng ai đó tắt transaction đại lý vì khoá/hiệu năng sẽ **im lặng
        //   ngắt luôn đường ghi xuống DB đại lý** — xe và chủ xe chỉ còn ở Main + WH. Đây là **mìn hẹn giờ**, và là mặt
        //   trái của #742: ở đó cờ transaction bị bỏ quên, ở đây nó bị **giao thêm việc không phải của nó**.
        //
        // 🔴🔴 **`Convert.ToInt32(_dbMain.ExecQuery("select @@Identity ModelID").Tables[0].Rows[0]["ModelID"])`**
        //   — ba lỗi chồng nhau trên MỘT dòng: (a) `@@IDENTITY` chứ không `SCOPE_IDENTITY()` ⇒ trigger trên bảng khác
        //   sẽ trả identity của bảng đó (giống #744); (b) `Rows[0]` **không kiểm rỗng** (#411); (c) khi `@@IDENTITY`
        //   là NULL thì `Convert.ToInt32(DBNull)` **ném `InvalidCastException`** chứ không trả 0 ⇒ hàm chết **giữa**
        //   transaction ⇒ rollback **cả phần cập nhật xe vốn hợp lệ**. Người dùng mất trắng thao tác vì một mã model mới.
        //
        // 🔴🔴 **TỈNH TRA DB ĐẠI LÝ, HUYỆN TRA DB MAIN** — hai danh mục cùng cấp, hai CSDL khác nhau:
        //     `dtDB_Mst_Province = **_dbDealer**.ExecQuery(strSqlCheck_Province …)`
        //     `dtDB_Mst_District = **_dbMain**.ExecQuery(strSqlCheck_**Distrinct** …)`  ← tên biến sai chính tả, giữ nguyên văn
        //   Ở WS Main thì `_dbDealer` **chính là** `_dbMain` (#733) nên không lộ; chạy tại WS đại lý mà hai CSDL lệch
        //   danh mục thì hồ sơ hợp lệ vẫn bị chặn với lỗi "huyện không tồn tại" — và người dùng không có cách nào sửa.
        //
        // 🔴 **GIỚI TÍNH KIỂM BẰNG HẰNG CỜ HOẠT ĐỘNG**: `if (!IsNullOrEmpty(strGender) && strGender != TERP.Constants.Flag.Active
        //   && strGender != TERP.Constants.Flag.Inactive)`. Mở hằng (`Const.Main.cs:28-29`): `Active = "1"`, `Inactive = "0"`
        //   ⇒ giới tính hợp lệ là **"1"/"0"**, mượn nguyên bộ cờ hoạt động. Mã lỗi ném ra lại là
        //   `CarSv_**Ser_CustomerCar_SalesCreate**_InvalidGender` — **mã lỗi của hàm khác** ⇒ khối chép từ hàm tạo xe (họ #744).
        // 🔴 `alColumnEffective` được **`Clear()` rồi dùng lại** cho `Ser_Customer` sau khi đã ghi `Ser_Car` (5 cột:
        //   `PlateNo`/`ModelID`/`TradeMarkCode`/`LogLUDateTime`/`LogLUBy`) ⇒ chèn một dòng gán sai chỗ là ghi nhầm bảng.
        // ⚪ **ÂM TÍNH — `//_dbWH.InsertHuge("#tbl_Ser_MST_Model", …)` bị comment KHÔNG phải lỗ hổng**: bảng tạm chỉ
        //   phục vụ câu insert model trên `_dbMain`; bản sao sang kho đi bằng đường khác — `_dbWH.SaveData("Ser_MST_Model", …)`
        //   **có chạy** ngay bên dưới. Áp luật #719: đã grep trọn hàm tìm bản đang chạy TRƯỚC khi báo thiếu.
        // 📌 Mini: `PUT /api/carsv/servicecars` nhận `key=vin|plate` — **một endpoint cho cả hai hàm sinh đôi**, giữ đúng
        //   5 cột `Ser_Car` của nguồn và ghi vô điều kiện (không tái hiện cờ transaction-làm-cờ-ghi).
        app.MapPut("/api/carsv/servicecars", async (CarSvSerCarUpdateDto dto, AppDbContext db, ITenantContext t) =>
        {
            var key = (dto.Key ?? "vin").Trim().ToLowerInvariant();
            if (key != "vin" && key != "plate") return Results.BadRequest(new { error = "key phải là vin hoặc plate." });
            var vin = (dto.FrameNo ?? "").Trim().ToUpperInvariant();
            var plate = (dto.PlateNo ?? "").Trim().ToUpperInvariant();
            if (key == "vin" && vin.Length == 0) return Results.BadRequest(new { error = "Chưa nhập số khung." });
            if (key == "plate" && plate.Length == 0) return Results.BadRequest(new { error = "Chưa nhập biển số." });
            // Nguồn: giới tính hợp lệ là "1"/"0" (mượn Flag.Active/Inactive) — giữ 1:1.
            if (!string.IsNullOrWhiteSpace(dto.Sex) && dto.Sex != "1" && dto.Sex != "0")
                return Results.BadRequest(new { error = "Giới tính chỉ nhận \"1\" hoặc \"0\".", sourceReusesActiveFlagConstants = true });
            if (string.IsNullOrWhiteSpace(dto.CusName)) return Results.BadRequest(new { error = "Chưa nhập tên khách hàng." });
            var car = key == "vin"
                ? await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.FrameNo == vin)
                : await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PlateNo == plate);
            if (car is null) return Results.NotFound(new { key, vin, plate });
            // 5 cột của nguồn — bản khoá-VIN sửa PlateNo, bản khoá-biển sửa FrameNo.
            if (key == "vin") { if (plate.Length > 0) car.PlateNo = plate; }
            else { if (vin.Length > 0) car.FrameNo = vin; }
            if (!string.IsNullOrWhiteSpace(dto.TradeMarkCode)) car.TradeMark = dto.TradeMarkCode; // nguon: cot Ser_Car.TradeMarkCode, Mini dat ten TradeMark
            car.LogLUDateTime = DateTime.Now;
            car.LogLUBy = "carsv-api";
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                key, car.FrameNo, car.PlateNo, tradeMarkCode = car.TradeMark,
                sourceDealerWriteGatedByTransactionFlag = "nguon: if (bNeedTransaction_Dealer) _dbDealer.SaveData(...) => tat transaction dai ly la im lang ngat duong ghi",
                sourceIdentityCastCanThrow = "nguon: Convert.ToInt32(select @@Identity) nem InvalidCastException khi NULL => rollback ca thao tac hop le",
                sourceProvinceOnDealerDistrictOnMain = "nguon tra tinh o _dbDealer nhung tra huyen o _dbMain",
            });
        }).RequireAuthorization();

        // ===== 🔴🔴🔴 #750 `SerCarGet_FromMemberNo` + `SerCarDelete` (`BizCarSv.Car.cs`) =====
        // `_FromMemberNo` :1582-1737 md5 `38a4dae8` (144 dòng) · `SerCarDelete` :602-747 md5 `3898ee7a` (136 dòng).
        // BƯỚC 3B: `md5sum BizCarSv.Car.cs` = `f6d4e8ad…` — **giống hệt máy 150**.
        //
        // ⚪⚪⚪ **`SerCarDelete` LÀ MẪU XOÁ ĐÚNG NHẤT GẶP TỚI GIỜ — VÀ NÓ CHỨNG MINH #747 LÀ LỖI THẬT**:
        //     guard `this.CheckExistCarID(...)` · `delete from Ser_Car where (1=1) and **DealerCode = @DealerCode** and CarID = @CarID`
        //     chạy trên **`_dbMain`** + **`_dbWH`** + `if (bNeedTransaction_Dealer) { _dbDealer.ExecQuery(…) }`.
        //   ⇒ Đủ cả bốn: có guard · có phạm vi đại lý · xoá đủ ba CSDL · và dùng đúng khuôn `bIsWSMain` (#748).
        //   📌 Ở #747 tôi báo `SerGroupRepairDelete` xoá **không có điều kiện đại lý**. Câu hỏi còn treo khi đó là
        //     "hay đó là quy ước của tầng?". Hàm này trả lời dứt điểm: **cùng tầng, cùng kiểu bảng, mà viết đủ `DealerCode`**
        //     ⇒ thiếu ở `SerGroupRepairDelete` là **lỗi**, không phải quy ước. Đây là "đi tìm một hàm làm ĐÚNG" ra kết quả DƯƠNG.
        //
        // 🔴🔴 **`SerCarGet_FromMemberNo`: `select sc.*, cus.*` — HAI DẤU SAO CHỒNG NHAU**
        //   `Ser_Car` và `Ser_Customer` **cùng có** `DealerCode`, `IsActive`, `CusID`, `LogLUDateTime`, `LogLUBy`…
        //   ⇒ DataTable trả về có **cột trùng tên**, ADO.NET tự đặt lại thành `DealerCode1`, `IsActive1`… ⇒ client đọc
        //   theo tên **không biết mình đang lấy cột của bảng nào**. Tác giả **có nhận ra** vấn đề — bằng chứng là ba dòng
        //   thêm tay ngay dưới: `cus.Address **CusAddress**`, `cus.Tel **CusTel**`, `cus.Mobile **CusMobile**` — nhưng chỉ
        //   đặt bí danh cho **ba** cột, còn hàng chục cột trùng khác để nguyên. **Vá nửa vời**, và phần chưa vá là phần
        //   nguy hiểm nhất (`IsActive`, `DealerCode`).
        //
        // 🔴🔴 **`inner join Ser_Customer` + `and cus.IsActive = '1'` ⇒ XE BIẾN MẤT KHỎI KẾT QUẢ** (họ #410):
        //   Hàm tra cứu xe **theo số thẻ hội viên**. Nhưng xe chỉ hiện ra nếu **khách hàng gắn với nó còn tồn tại VÀ
        //   đang hoạt động**. Xe chưa gán khách, hoặc khách bị đánh `IsActive = 0`, thì **tra số thẻ ra rỗng** —
        //   người dùng kết luận "thẻ này không có xe" thay vì "khách của xe đã bị khoá". Đúng bệnh "join sang bảng
        //   danh mục = mất dữ liệu lúc ĐỌC"; ba `left join` còn lại (`Ser_Insurance`, `Mst_Province`, `Mst_District`)
        //   thì viết đúng là `left` ⇒ **chỉ mình `Ser_Customer` bị nâng lên `inner`**.
        //
        // 🔴 **LEFT JOIN CHẾT CÓ ĐIỀU KIỆN (trạng thái thứ ba của #414)**:
        //     `left join [@strDBName_CommonCenter].[dbo].ser_mst_model smm on sc.ModelID = smm.ModelID **and sc.DealerCode = smm.DealerCode**`
        //   `ser_mst_model` nằm ở CSDL **dùng chung**; nếu bản ghi model dùng chung mang `DealerCode` khác (hoặc NULL)
        //   thì điều kiện thứ hai **không bao giờ khớp** ⇒ `ModelName` luôn NULL cho đúng những đại lý đó.
        // 🔴 **`( smm.TradeMarkCode + ' - ' + smm.ModelName ) ModelName`**: nối chuỗi SQL — **một vế NULL là cả biểu thức NULL**
        //   (không phải chuỗi rỗng). Cộng với gạch đầu trên: mất `TradeMarkCode` là mất luôn tên model.
        // 🔴 **MARKER KHOÁ BỊ HỎNG Ở HAI BẢNG**: house-style của hệ là `--//[mylock]` sau mỗi tham chiếu bảng, nhưng
        //   `inner join Ser_Customer cus --//[mylock]**)**` và `left join … ser_mst_model smm --//[mylock]**)**` có
        //   **dấu `)` thừa dính đuôi** ⇒ marker **không còn khớp mẫu** ⇒ hai bảng này **không được gắn rowlock** trong khi
        //   bốn bảng còn lại thì có. Một ký tự, và nó chỉ lộ ra khi đọc từng dòng chứ không phải khi đọc nghĩa câu SQL.
        // 🔴 `@strDBName_CommonCenter` ← `_strConfig_DBName_**Main**` — lặp lại đúng phát hiện #745: **tên tham số nói dối**
        //   ("CommonCenter") trong khi giá trị là DB Main. Lần thứ hai gặp ⇒ là **khuôn của tầng**, không phải cá biệt.
        // 📌 Mini: `GET /api/servicecars/by-memberno` (giữ 1:1 cả hai bẫy: chỉ trả xe có khách còn hoạt động) và
        //   `DELETE /api/servicecars/{carId}` (giữ phạm vi hai khoá `DealerCode` + `CarID` như nguồn).
        app.MapGet("/api/servicecars/by-memberno", async (AppDbContext db, ITenantContext t, string? memberNo, string? dealer) =>
        {
            var qy = from c in db.ServiceCars.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                     join cu in db.ServiceCustomers.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                         on new { c.OrgId, Cus = c.CusID } equals new { cu.OrgId, Cus = cu.CusCode }
                     select new { c, cu };
            if (!string.IsNullOrWhiteSpace(memberNo)) { var mn = memberNo!.Trim(); qy = qy.Where(z => z.c.MemberCarID == mn); }
            if (!string.IsNullOrWhiteSpace(dealer)) { var dl = dealer!.Trim().ToUpperInvariant(); qy = qy.Where(z => z.c.DealerCode == dl); }
            var rows = await qy.Take(500).Select(z => new
            {
                z.c.FrameNo, z.c.PlateNo, z.c.MemberCarID, z.c.ModelCode, z.c.TradeMark, z.c.DealerCode,
                cusCode = z.cu.CusCode, cusName = z.cu.CusName, // nguon: IsActive -> entity FlagActive
                // Nguồn đặt bí danh đúng BA cột này (Cus*) và bỏ mặc hàng chục cột trùng tên khác.
                cusAddress = z.cu.Address, cusTel = z.cu.Tel, cusMobile = z.cu.Mobile,
            }).ToListAsync();
            return Results.Ok(new
            {
                count = rows.Count, items = rows,
                sourceInnerJoinsCustomer = "nguon dung INNER JOIN Ser_Customer + and cus.IsActive=1 => xe chua gan khach hoac khach bi khoa se BIEN MAT khoi ket qua tra theo so the",
                sourceSelectsTwoStars = "nguon select sc.*, cus.* => cot trung ten bi ADO.NET doi thanh DealerCode1/IsActive1; chi 3 cot duoc dat bi danh Cus*",
                sourceModelJoinCanDieByDealerCode = "left join ser_mst_model ... and sc.DealerCode = smm.DealerCode tren CSDL dung chung => ModelName luon NULL neu ban ghi model khong mang dung DealerCode",
                sourceLockMarkerBrokenOnTwoTables = "--//[mylock]) co dau ) thua o Ser_Customer va ser_mst_model => hai bang nay khong duoc gan rowlock",
            });
        }).RequireAuthorization();


        // #750 Nguồn `SerCarDelete` xoá theo **hai** khoá `DealerCode` + `CarID`, có guard `CheckExistCarID`,
        //   và xoá trên cả ba CSDL. Mini một CSDL, giữ nguyên phạm vi hai khoá.
        app.MapDelete("/api/servicecars/by-carid/{carId}", async (string carId, AppDbContext db, ITenantContext t, string? dealer) =>
        {
            if (string.IsNullOrWhiteSpace(dealer)) return Results.BadRequest(new { error = "Cần mã đại lý (nguồn xoá theo DealerCode + CarID)." });
            var id = carId.Trim(); var dl = dealer!.Trim().ToUpperInvariant();
            var car = await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CarID == id && x.DealerCode == dl);
            if (car is null) return Results.NotFound(new { carId = id, dealer = dl });
            db.ServiceCars.Remove(car);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id, dealer = dl, sourceDeletesOnThreeDbs = "nguon xoa _dbMain + _dbWH + _dbDealer (co dieu kien bIsWSMain) — mau xoa DAY DU nhat gap toi gio" });
        }).RequireAuthorization();

        app.MapPost("/api/servicecars/{frameNo}/membercar", async (
            string frameNo, ServiceCarMemberDto dto, AppDbContext db, ITenantContext t) =>
        {
            var fn = frameNo.Trim().ToUpperInvariant();
            var dealer = (dto.DealerCode ?? "").Trim();
            var cus = (dto.CusID ?? "").Trim();
            var mem = (dto.MemberCarID ?? "").Trim();
            if (dealer.Length == 0) return Results.BadRequest(new { error = "Chưa có mã đại lý." });
            if (cus.Length == 0) return Results.BadRequest(new { error = "Chưa có mã khách hàng." });
            if (mem.Length == 0) return Results.BadRequest(new { error = "Chưa có mã xe hội viên." });

            // Guard 1 (nguồn): mã xe hội viên KHÔNG được đã gán cho xe khác ĐANG HOẠT ĐỘNG trong CÙNG đại lý.
            var dup = await db.ServiceCars.AnyAsync(x => x.OrgId == t.OrgId && x.FlagActive == "1"
                && x.MemberCarID == mem && x.DealerCode == dealer && x.FrameNo != fn);
            if (dup) return Results.BadRequest(new { error = $"Mã xe hội viên {mem} đã được gán cho xe khác của đại lý {dealer}." });

            // Guard 2 (nguồn): xe phải tồn tại theo BỘ BA đại lý + số khung + khách hàng.
            var car = await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.DealerCode == dealer && x.FrameNo == fn && x.CusID == cus);
            if (car is null)
                return Results.NotFound(new { error = "Không tìm thấy xe theo đại lý + số khung + mã khách hàng.", dealer, frameNo = fn, cusID = cus });

            car.MemberCarID = mem;
            await db.SaveChangesAsync();
            return Results.Ok(new { car.FrameNo, car.DealerCode, car.CusID, car.MemberCarID });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #962 `CarSv_SerCarUpdate_New20180622` (LIVE, `BizCarSv.Customer.cs:16676`) — GÁN XE HỘI VIÊN
        //   + SỬA KHÁCH CÙNG LÚC, BẢN CŨ HƠN `/membercar` Ở TRÊN =====
        // Phát hiện qua #408. KHÁC endpoint `/membercar` (nguồn `CarSv_SerCarUpdate_MemberCarID`, guard trùng CÓ
        //   enforce): hàm này TÍNH bộ kiểm trùng MemberCarID (`dtDB_Ser_Car_Check`) rồi **KHÔNG BAO GIỜ dùng kết
        //   quả đó** — không có `if (...Rows.Count > 0) throw` nào theo sau ⇒ guard trùng MemberCarID **chết hoàn
        //   toàn** ở hàm này (khác `/membercar` nơi guard đó SỐNG). Port giữ đúng: KHÔNG chặn trùng MemberCarID.
        // 🔴 Cùng lúc GHI ĐÈ nhiều trường của `Ser_Customer` (CusName bắt buộc; IDCardNo/ProvinceCode/DistrictCode/
        //   Tel/Mobile/Address theo luật "rỗng = XOÁ" — khác nhóm "rỗng = giữ nguyên" hay gặp ở các hàm khác).
        // 🔴 `objDOB = StandardizeDateOrDBNull(strDOB)` được TÍNH nhưng dòng ghi thật lại dùng `strDOB` (chuỗi
        //   thô, KHÔNG chuẩn hoá) — biến `objDOB` chết, một bẫy #411 khác trong cùng hàm.
        // 🔴 `strGender` chỉ nhận đúng "1"/"0" (Flag.Active/Inactive), không phải giới tính tự do.
        // ⚪ Xe (theo DealerCode+FrameNo+CusID) nguồn ĐỌC THẲNG `Rows[0]` KHÔNG guard tồn tại trước đó ⇒ xe không
        //   khớp bộ ba này sẽ crash IndexOutOfRange ở nguồn; Mini trả `NotFound` thay vì crash.
        app.MapPost("/api/servicecars/{frameNo}/membercar-and-customer", async (
            string frameNo, ServiceCarMemberAndCustomerDto dto, AppDbContext db, ITenantContext t) =>
        {
            var fn = frameNo.Trim().ToUpperInvariant();
            var dealer = (dto.DealerCode ?? "").Trim();
            var cusId = (dto.CusID ?? "").Trim();
            if (dealer.Length == 0) return Results.BadRequest(new { error = "Chưa có mã đại lý." });
            if (cusId.Length == 0) return Results.BadRequest(new { error = "Chưa có mã khách hàng." });

            var dealerRow = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.Status == "1");
            if (dealerRow is null) return Results.BadRequest(new { error = "Mst_Dealer_CheckDB", message = "Đại lý không tồn tại hoặc không hoạt động.", dealer });

            var provinceCode = (dto.ProvinceCode ?? "").Trim().ToUpperInvariant();
            if (provinceCode.Length > 0 && !await db.MstProvinces.AnyAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == provinceCode))
                return Results.BadRequest(new { error = "Ser_CustomerCar_SalesCreate_InvalidProvinceCode", provinceCode });
            var districtCode = (dto.DistrictCode ?? "").Trim().ToUpperInvariant();
            if (districtCode.Length > 0 && !await db.MstDistricts.AnyAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == provinceCode && x.DistrictCode == districtCode))
                return Results.BadRequest(new { error = "Ser_CustomerCar_SalesCreate_InvalidDistrictCode", provinceCode, districtCode });
            if (string.IsNullOrWhiteSpace(dto.CusName))
                return Results.BadRequest(new { error = "CarSv_SerCarUpdate_InvalidCusName", message = "Tên khách hàng không được để trống." });
            var gender = (dto.Gender ?? "").Trim();
            if (gender.Length > 0 && gender != "1" && gender != "0")
                return Results.BadRequest(new { error = "CarSv_Ser_CustomerCar_SalesCreate_InvalidGender", message = "Giới tính chỉ nhận '1' hoặc '0'.", gender });

            var cus = await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusCode == cusId && x.DealerCode == dealer);
            if (cus is null) return Results.BadRequest(new { error = "CarSv_SerCarUpdate_Ser_CustomerNotFound", cusId, dealer });

            var car = await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.FrameNo == fn && x.CusID == cusId);
            if (car is null)
                return Results.NotFound(new { error = "Không tìm thấy xe theo đại lý + số khung + mã khách hàng (nguồn crash IndexOutOfRange ở đây, Mini trả NotFound).", dealer, frameNo = fn, cusId });

            // KHÔNG chặn trùng MemberCarID — port đúng bẫy #411 của nguồn (guard tính rồi bỏ).
            car.MemberCarID = string.IsNullOrWhiteSpace(dto.MemberCarID) ? null : dto.MemberCarID.Trim();

            cus.CusName = dto.CusName!.Trim();
            cus.IDCardNo = string.IsNullOrWhiteSpace(dto.IDCardNo) ? null : dto.IDCardNo.Trim().ToUpperInvariant();
            cus.ProvinceCode = provinceCode.Length > 0 ? provinceCode : null;
            cus.DistrictCode = districtCode.Length > 0 ? districtCode : null;
            cus.Tel = string.IsNullOrWhiteSpace(dto.Tel) ? null : dto.Tel.Trim();
            cus.Mobile = string.IsNullOrWhiteSpace(dto.Mobile) ? null : dto.Mobile.Trim();
            cus.Address = string.IsNullOrWhiteSpace(dto.CusAddress) ? null : dto.CusAddress.Trim();
            cus.Sex = gender.Length > 0 ? gender : null;
            cus.DOB = dto.DOB;   // Mini kieu DateTime? nen buoc phai parse — nguon ghi chuoi tho (objDOB chuan hoa bi bo qua)
            cus.LogLUDateTime = DateTime.Now;

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                car.FrameNo, car.DealerCode, car.CusID, car.MemberCarID,
                cus.CusCode, cus.CusName, cus.IDCardNo, cus.ProvinceCode, cus.DistrictCode, cus.Tel, cus.Mobile, cus.Address, cus.Sex, cus.DOB,
                emptyClearsFieldNote = "IDCardNo/ProvinceCode/DistrictCode/Tel/Mobile/Address theo dung nguon: truyen rong se XOA gia tri cu (khac nhieu ham khac dung luat rong=giu nguyen).",
                duplicateMemberCarIdNotEnforcedNote = "Nguon TINH bo kiem trung MemberCarID (dtDB_Ser_Car_Check) nhung KHONG BAO GIO dung ket qua do — giu dung, khac /membercar o tren (guard SONG).",
            });
        }).RequireAuthorization();


        // ===== 🔴 #399 SỬA THÔNG TIN XE (`FrmCustomerCarSearch` → `SerCarUpdate`, `BizCarSv.Car.cs:328`) =====
        // TRACE 4 tầng: form → `MstCarService.CarUpdate` (`:109`) → WS `SerCarUpdate` → biz `SerCarUpdate`.
        //
        // 🔴 **THAM SỐ ĐI HẾT BỐN TẦNG RỒI KHÔNG AI DÙNG**: tầng service `JsonConvert.SerializeObject(objCrdMember)`
        //   (đối tượng **hội viên Loyalty**) và truyền lên WS; biz nhận `string objCrdMember` — nhưng **toàn bộ**
        //   khối `#region // Update PlateNo Loyalty` ở cuối hàm **đã bị COMMENT**. ⇒ Đổi biển số **KHÔNG**
        //   đồng bộ sang hệ Loyalty; công sức serialize JSON qua bốn tầng là **vô ích**.
        //   Đừng port cái tham số này thành đường ghi — nó là **luật đã chết** (lệ #305).
        // 🔴 HAI guard của nguồn, cả hai đọc trên **DB đại lý**:
        //   · `CheckExistCarID` — xe phải tồn tại;
        //   · `CheckExistPlateNoModify` — **biển số không được trùng xe khác** (loại trừ chính nó).
        // ⚠️ Ghi `Ser_Car` trên **Main + WH + Dealer** (Dealer có điều kiện), `alColumnEffective` liệt kê
        //   **20 cột** — không phải cả bảng.
        // 📌 Màn tìm kiếm khách–xe cũng gọi `SerCustomerGetByCusIDOrPlateNo(strCusID, "")`: tên có 'OrPlateNo'
        //   nhưng thân hàm **không dùng tham số biển số**, và **cả 4 nơi gọi đều truyền rỗng** ⇒ nửa 'tìm theo
        //   biển số' chưa bao giờ chạy. Endpoint `/api/servicecustomers/search` hiện có **đúng nguồn**: không tìm
        //   theo biển số.
        // ===== 🔴 #424 CẬP NHẬT NGÀY ĐĂNG KÝ BẢO HÀNH HÀNG LOẠT — nhập dở dang **không quay lui được**,
        //        và một `break` đặt nhầm chỗ **cắt cụt vòng đồng bộ đại lý** =====
        // TRACE: `FrmHTCUpdateWarrantyRegistrationDate.btnSave_Click` → `SerCarHTCUpdateWarrantyDateService`
        //   → WS `SerCarHTCUpdateWarrantyDate` (`WSCarSv.asmx.cs:8014`) → biz (`BizCarSv.Car.cs:2125`).
        //
        // 🔴 **GHI TỪNG DÒNG, KIỂM TỪNG DÒNG, DỪNG GIỮA CHỪNG**: form lặp qua lưới, **kiểm tra bên TRONG vòng lặp**
        //   và `return` ngay khi gặp dòng hỏng — **sau khi đã gọi WS ghi cho mọi dòng phía trước**.
        //   ⇒ Nhập 100 dòng mà dòng thứ 50 sai: **49 dòng đầu ĐÃ ghi vào CSDL**, 51 dòng sau không.
        //     Hộp thoại chỉ nói dòng đó sai, **không nói gì về việc đã ghi một nửa**. Không có giao dịch bao ngoài.
        //   📌 MiniHTC **CỐ Ý LỆCH**: kiểm **TOÀN BỘ trước**, có lỗi thì **không ghi dòng nào**, và trả về danh
        //     sách lỗi theo từng dòng. Ghi nửa chừng một cách im lặng là thứ không nên tái hiện.
        //
        // 🔴 **GUARD NGÀY RỖNG LÀ CODE CHẾT**: form gọi `Convert.ToDateTime(row[...])` **TRƯỚC** khi kiểm
        //   `IsEmpty(strWarrantyRegistrationDate)` ⇒ ô ngày để trống **ném FormatException trước**, rơi vào
        //   `catch` chung và hiện hộp lỗi kỹ thuật. Câu *"Ngày bảo hành không được để trống"* **không bao giờ hiện**.
        //   ⚠️ `Convert.ToDateTime` còn phụ thuộc **văn hoá máy** (cùng lệ #421).
        // 🔴 **Kiểm trùng VIN quét lại cả bảng cho MỖI dòng** (`dt_Guarantee.Select(FrameNo = X)`) ⇒ O(n²), và
        //   vì nằm trong vòng lặp nên trùng chỉ bị phát hiện **khi chạm dòng đầu tiên của cặp** — lại là sau khi
        //   các dòng trước đã ghi.
        //
        // 🔴 **GUARD CỦA BIZ** (đọc `#region // Check`, trích nguyên): hai cái, cả hai đều ném lỗi:
        //   1. VIN phải tồn tại trong `ser_car` → `SerCarHTCUpdateWarrantyDate_SerCarNotFound`.
        //   2. `DateBuyCar` (ngày mua xe) **không được sau** ngày đăng ký bảo hành
        //      → `SerCarHTCUpdateWarrantyDate_InvalidWarrantyRegistrationDate`.
        //   ⚠️ Câu kiểm VIN **KHÔNG lọc DealerCode** dù tham số `strDealerCode` có được truyền và trim ⇒ cập nhật
        //     được VIN thuộc **đại lý khác**. Bất đối xứng đáng ngờ, ghi lại.
        //   ⚠️ `DateBuyCar` lưu dạng **CHUỖI** và so bằng `Convert.ToDateTime` ⇒ lại phụ thuộc văn hoá.
        //
        // 🔴 **BA NƠI GHI + RPC SANG TỪNG ĐẠI LÝ**: biz mở **ba** giao dịch (`_dbMain`, `_dbWH`, `_dbDealer`) rồi
        //   `SaveData("Ser_Car", …)` **ba lần**; sau đó còn duyệt danh sách đại lý, lấy `WSURLADDR` từ `Mst_Network`
        //   và gọi **web service của TỪNG đại lý** (`ws.SerCarHTCUpdateWarrantyDate_SaveDealer`).
        //   ⇒ Một thao tác trông như "sửa một ô ngày" thực chất là **ghi ba CSDL + N lời gọi liên hệ thống**.
        //   🔴 Trong vòng đó: `if (string.IsNullOrEmpty(strUrl)) **break**;` — **`break` chứ không phải `continue`**
        //     ⇒ gặp **một** đại lý chưa khai URL là **bỏ luôn TẤT CẢ đại lý còn lại** trong danh sách, im lặng.
        //     Đại lý đứng sau trong danh sách **không bao giờ được đồng bộ**, và không ai biết.
        //   ⚠️ Dòng `//if (strDealer.Equals("VS058"))` là bộ lọc gỡ lỗi **đã bị comment** — port dòng ACTIVE.
        //   📌 MiniHTC một CSDL, không có RPC ⇒ ghi cờ `dealerPushNotModelled` thay vì giả vờ đã đồng bộ.
        app.MapPost("/api/servicecars/warranty-registration-date", async (WarrantyRegDateImportDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var rows = dto.Rows ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Lưới dữ liệu trống" });

            var now = DateTime.Now;
            var errors = new List<object>();

            // Trùng VIN trong chính tệp nhập (nguồn kiểm bằng cách quét lại cả bảng mỗi dòng).
            var dupVins = rows.GroupBy(r => (r.FrameNo ?? "").Trim())
                .Where(g => g.Key.Length > 0 && g.Count() > 1).Select(g => g.Key).ToHashSet();

            var vins = rows.Select(r => (r.FrameNo ?? "").Trim()).Where(v => v.Length > 0).Distinct().ToList();
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId && vins.Contains(c.FrameNo)).ToListAsync();
            var carByVin = cars.GroupBy(c => c.FrameNo).ToDictionary(g => g.Key, g => g.First());

            // --- KIỂM TOÀN BỘ TRƯỚC (cố ý lệch nguồn: nguồn kiểm-và-ghi xen kẽ).
            for (var i = 0; i < rows.Count; i++)
            {
                var r = rows[i]; var line = i + 1;
                var vin = (r.FrameNo ?? "").Trim();
                if (vin.Length == 0)
                { errors.Add(new { line, error = "Số Vin không được để trống" }); continue; }
                if (r.WarrantyRegistrationDate == null)
                { errors.Add(new { line, vin, error = "Ngày bảo hành không được để trống" }); continue; }
                if (r.WarrantyRegistrationDate.Value > now)
                { errors.Add(new { line, vin, error = "Ngày bảo hành không được lớn hơn ngày hiện tại" }); continue; }
                if (dupVins.Contains(vin))
                { errors.Add(new { line, vin, error = "Số Vin không được trùng nhau" }); continue; }
                if (!carByVin.TryGetValue(vin, out var car))
                { errors.Add(new { line, vin, error = "SerCarHTCUpdateWarrantyDate_SerCarNotFound" }); continue; }
                // Guard biz #2: ngày mua xe không được SAU ngày đăng ký bảo hành. DateBuyCar lưu dạng CHUỖI.
                if (!string.IsNullOrWhiteSpace(car.DateBuyCar)
                    && DateTime.TryParse(car.DateBuyCar, out var buy)
                    && buy > r.WarrantyRegistrationDate.Value)
                    errors.Add(new
                    {
                        line, vin, error = "SerCarHTCUpdateWarrantyDate_InvalidWarrantyRegistrationDate",
                        dateBuyCar = car.DateBuyCar, warrantyRegistrationDate = r.WarrantyRegistrationDate,
                    });
            }

            if (errors.Count > 0)
                return Results.BadRequest(new
                {
                    error = "Có dòng không hợp lệ — KHÔNG ghi dòng nào.", errorCount = errors.Count, errors,
                    divergenceNote = "CỐ Ý LỆCH NGUỒN: nguồn kiểm và ghi XEN KẼ trong cùng vòng lặp nên khi gặp "
                        + "dòng hỏng nó đã ghi xong mọi dòng phía trước và không quay lui được. MiniHTC kiểm toàn "
                        + "bộ trước, sai thì không ghi gì.",
                });

            // --- GHI (một CSDL; nguồn ghi Main + WH + Dealer rồi còn RPC sang từng đại lý).
            // #1188 SUA BUG THAT: nguon SerCarHTCUpdateWarrantyDate (BizCarSv.Car.cs:2118+141-143) ghi
            // LogLUDateTime/LogLUBy tren dt_Ser_CarUpdate — port cu chua tung dong dau (khac han SerCarUpdate
            // tran, von KHONG ghi cot nao, da xac nhan o #1051).
            var by1188 = (partnerUserCode ?? "system").Trim(); var now1188 = DateTime.Now;
            var updated = 0;
            foreach (var r in rows)
            {
                var car = carByVin[(r.FrameNo ?? "").Trim()];
                car.WarrantyRegistrationDate = r.WarrantyRegistrationDate;
                car.LogLUDateTime = now1188; car.LogLUBy = by1188;
                // ServiceCar khong co cot UpdatedAt
                updated++;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                updated,
                allOrNothingNote = "Đã kiểm toàn bộ trước khi ghi. Nguồn thì ghi dần từng dòng và DỪNG giữa chừng "
                    + "khi gặp lỗi, để lại dữ liệu ghi một nửa mà không thông báo.",
                deadGuardNote = "Trong nguồn, Convert.ToDateTime chạy TRƯỚC khi kiểm ngày rỗng ⇒ câu 'Ngày bảo "
                    + "hành không được để trống' là CODE CHẾT, ô trống chỉ ném FormatException.",
                tripleWriteNotModelled = true,
                tripleWriteNote = "Biz mở BA giao dịch (Main/WH/Dealer) và SaveData(\"Ser_Car\") ba lần. MiniHTC "
                    + "một CSDL ⇒ chỉ ghi một nơi.",
                dealerPushNotModelled = true,
                dealerPushNote = "Biz còn duyệt Mst_Network lấy WSURLADDR và gọi web service CỦA TỪNG ĐẠI LÝ "
                    + "(SerCarHTCUpdateWarrantyDate_SaveDealer). MiniHTC không có RPC ⇒ báo cờ, không giả vờ đã đồng bộ.",
                dealerLoopBreakBugNote = "🔴 Trong vòng đó nguồn dùng `if (string.IsNullOrEmpty(strUrl)) break;` — "
                    + "BREAK chứ không phải CONTINUE ⇒ một đại lý chưa khai URL sẽ CẮT CỤT toàn bộ đại lý còn lại "
                    + "trong danh sách, im lặng. Các đại lý đứng sau không bao giờ được đồng bộ.",
                crossDealerNote = "Câu kiểm VIN của biz KHÔNG lọc DealerCode dù có nhận tham số đó ⇒ cập nhật "
                    + "được VIN thuộc đại lý khác. Bất đối xứng đáng ngờ.",
                excelHeaderNote = "Tệp nhập của nguồn đọc bằng ExcelImport.Query(file, \"Ser_Car\", \"A2\") "
                    + "⇒ HEADER Ở DÒNG 2 (lệ #402).",
            });
        }).RequireAuthorization();


        app.MapPut("/api/servicecars/{vin}", async (string vin, ServiceCarUpdateDto dto, AppDbContext db, ITenantContext t) =>
        {
            vin = (vin ?? "").Trim().ToUpperInvariant();
            var car = await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.FrameNo == vin);
            if (car is null) return Results.NotFound(new { vin });

            // Guard: biển số không trùng XE KHÁC (loại trừ chính nó) — đúng CheckExistPlateNoModify.
            if (!string.IsNullOrWhiteSpace(dto.PlateNo))
            {
                var plate = dto.PlateNo!.Trim().ToUpperInvariant();
                var dup = await db.ServiceCars.AnyAsync(x => x.OrgId == t.OrgId && x.Id != car.Id && x.PlateNo == plate);
                if (dup) return Results.BadRequest(new { error = "Biển số đã thuộc về xe khác.", plateNo = plate });
            }

            var plateOld = car.PlateNo;

            // 20 cột của alColumnEffective, giữ đúng danh sách nguồn.
            car.DealerCode = dto.DealerCode ?? car.DealerCode;
            car.CusID = dto.CusID ?? car.CusID;
            car.ModelCode = dto.ModelID ?? car.ModelCode;
            if (!string.IsNullOrWhiteSpace(dto.PlateNo)) car.PlateNo = dto.PlateNo!.Trim().ToUpperInvariant();
            if (!string.IsNullOrWhiteSpace(dto.FrameNo)) car.FrameNo = dto.FrameNo!.Trim().ToUpperInvariant();
            car.EngineNo = dto.EngineNo ?? car.EngineNo;
            car.ProductYear = dto.ProductYear ?? car.ProductYear;
            car.ColorCode = dto.ColorCode ?? car.ColorCode;
            car.WarrantyRegistrationDate = dto.WarrantyRegistrationDate ?? car.WarrantyRegistrationDate;
            car.DateBuyCar = dto.DateBuyCar ?? car.DateBuyCar;
            if (dto.CurrentKm is not null) car.CurrentKm = dto.CurrentKm.Value;
            car.TradeMark = dto.TradeMarkCode ?? car.TradeMark;
            car.SalesCarID = dto.SalesCarID ?? car.SalesCarID;
            car.InsStartDate = dto.InsStartDate ?? car.InsStartDate;
            car.InsNo = dto.InsNo ?? car.InsNo;
            car.InsFinishedDate = dto.InsFinishedDate ?? car.InsFinishedDate;
            car.InsContractNo = dto.InsContractNo ?? car.InsContractNo;
            car.FlagActive = dto.IsActive ?? car.FlagActive;
            car.Note = dto.Note ?? car.Note;
            await db.SaveChangesAsync();

            var plateChanged = !string.Equals(plateOld, car.PlateNo, StringComparison.OrdinalIgnoreCase);
            return Results.Ok(new
            {
                car.FrameNo, car.PlateNo, car.DealerCode, car.CusID, car.ModelCode, car.FlagActive,
                plateChanged, plateOld,
                loyaltySyncDead = true,
                loyaltyNote = "Nguồn nhận đối tượng hội viên Loyalty dưới dạng JSON qua CẢ BỐN tầng, nhưng khối "
                    + "\"Update PlateNo Loyalty\" ĐÃ BỊ COMMENT ⇒ đổi biển số KHÔNG đồng bộ sang Loyalty. Luật đã chết.",
                columnsNote = "Nguồn liệt kê ĐÚNG 20 cột trong alColumnEffective — không ghi cả bảng.",
                dualWriteNote = "Nguồn ghi Ser_Car trên Main + WH + Dealer; MiniHTC một CSDL.",
            });
        }).RequireAuthorization();


        app.MapPost("/api/servicecars/{vin}/toggle", async (string vin, AppDbContext db, ITenantContext t) =>
        {
            vin = vin.Trim().ToUpperInvariant();
            var x = await db.ServiceCars.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.FrameNo == vin);
            if (x is null) return Results.NotFound(new { vin });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { x.FrameNo, flagActive = x.FlagActive });
        }).RequireAuthorization();


        // ===== Báo giá sửa chữa — ⛔ #393 HỢP NHẤT SONG SINH: báo giá FrmQuotation = Ser_RO giai đoạn CRE/PRT (bản chuẩn RepairOrder, #392).
        // Route này là BÍ DANH CHỈ ĐỌC giữ hình JSON cũ (QuoteNo = RONo, PlateNo = LicensePlate, LaborTotal = Σ tiền công, PartTotal = Σ SL×đơn giá,
        // Status = mã Ser_RO_Stage). Tạo báo giá = POST /api/repairorders (ra CRE); "duyệt" = POST /api/repairorders/{no}/create-ro; huỷ = /reject.
        app.MapGet("/api/servicequotations", async (AppDbContext db, ITenantContext t, string? q, string? status) =>
        {
            var query = db.RepairOrders.Where(x => x.OrgId == t.OrgId && (x.Status == "CRE" || x.Status == "PRT"));
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.RONo.Contains(q!) || x.LicensePlate.Contains(q!));
            if (!string.IsNullOrWhiteSpace(status)) { var st = RoCode(status); query = query.Where(x => x.Status == st); }
            var items = await query.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.Id, QuoteNo = x.RONo, x.RONo, x.Vin, PlateNo = x.LicensePlate, x.CusName,
                LaborTotal = db.RoServiceItems.Where(s => s.OrgId == t.OrgId && s.RoId == x.Id).Sum(s => (decimal?)s.Amount) ?? 0,
                PartTotal = db.RoPartItems.Where(p => p.OrgId == t.OrgId && p.RoId == x.Id).Sum(p => (decimal?)(p.NeedQty * p.UnitPrice)) ?? 0,
                x.Status, InsuranceDeductible = x.InsuranceDeductible ?? 0, x.CreatedAt   // #1304
            }).ToListAsync();
            var rows = items.Select(x => new { x.Id, x.QuoteNo, x.RONo, x.Vin, x.PlateNo, x.CusName, x.LaborTotal, x.PartTotal, GrandTotal = x.LaborTotal + x.PartTotal, x.Status, x.InsuranceDeductible }).ToList();
            return Results.Ok(new { count = rows.Count, totalValue = rows.Sum(i => i.GrandTotal), items = rows, mergedInto = "/api/repairorders" });
        }).RequireAuthorization();


        app.MapPost("/api/servicequotations", (ServiceQuotationDto dto) =>
            Results.BadRequest(new { error = "Báo giá = lệnh sửa chữa giai đoạn CRE (Ser_RO_Create). Tạo qua /api/repairorders.", route = "/api/repairorders", page = "/repairorder.html" })).RequireAuthorization();


        app.MapGet("/api/servicequotations/{id}/detail", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            var labors = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == id).AsNoTracking().ToListAsync();
            var parts = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == id).AsNoTracking().ToListAsync();
            return Results.Ok(new { QuoteNo = h.RONo, h.RONo, PlateNo = h.LicensePlate, h.CusName, h.Status,
                labors = labors.Select(x => new { x.SerCode, x.SerName, x.Amount, x.ExpenseType }), parts = parts.Select(x => new { x.PartCode, x.PartName, Quantity = x.NeedQty, Price = x.UnitPrice, x.ExpenseType }),
                mergedInto = $"/api/repairorders/{h.RONo}" });
        }).RequireAuthorization();


        app.MapPost("/api/servicequotations/{id}/status", (long id, ServiceQuotationStatusDto dto) =>
            Results.BadRequest(new { error = "Duyệt báo giá = Tạo RO (Ser_RO_CreateRO); huỷ = từ chối RO.", route = "/api/repairorders/{no}/create-ro | /reject" })).RequireAuthorization();


        // ===== Thống kê bảo hành theo chiều (report tái-dùng ServiceWarrantyClaim — port 1:1 FrmChartWarrantyDealer/Month + FrmTK_WarrantyModel, TCMotor) =====
        // dimension: dealer | month | type. Đếm số ĐN + tổng tiền + số đã chấp thuận, gộp theo chiều.
        app.MapGet("/api/report/warranty-stats", async (AppDbContext db, ITenantContext t, string? dimension, DateTime? fromDate, DateTime? toDate) =>
        {
            var q = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId);
            if (fromDate.HasValue) q = q.Where(x => x.CreatedAt >= fromDate.Value.Date);
            if (toDate.HasValue) q = q.Where(x => x.CreatedAt < toDate.Value.Date.AddDays(1));
            var claims = await q.Select(x => new { x.DealerCode, x.WarrantyType, x.Amount, x.WarrantyStatus, x.CreatedAt }).ToListAsync();
            var dim = (dimension ?? "dealer").Trim().ToLowerInvariant();
            var keyed = claims.Select(c => new
            {
                key = dim == "month" ? c.CreatedAt.ToString("yyyy-MM") : dim == "type" ? (c.WarrantyType ?? "(không loại)") : (c.DealerCode ?? "(không rõ)"),
                c.Amount, c.WarrantyStatus
            });
            var rows = keyed.GroupBy(c => c.key).Select(g => new
            {
                key = g.Key, claims = g.Count(), totalAmount = g.Sum(x => x.Amount),
                accepted = g.Count(x => x.WarrantyStatus == "ACCE"), acceptedAmount = g.Where(x => x.WarrantyStatus == "ACCE").Sum(x => x.Amount)
            }).OrderByDescending(r => r.totalAmount).ToList();
            return Results.Ok(new { dimension = dim, count = rows.Count, totalClaims = claims.Count, grandAmount = rows.Sum(r => r.totalAmount), rows });
        }).RequireAuthorization();


        // ===== Báo cáo chiến dịch marketing (report tái-dùng ServiceCampaign — port 1:1 FrmReportCamMarketingHTC/FrmCamExportRpt, TCMotor) =====
        app.MapGet("/api/report/campaign-marketing", async (AppDbContext db, ITenantContext t, string? status) =>
        {
            var q = db.ServiceCampaigns.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
            var cams = await q.OrderByDescending(x => x.Id).Select(x => new { x.Id, x.CamNo, x.CamName, x.CamDesc, x.ConditionDealer, x.Status, x.StartDate, x.EndDate, x.CreatedAt }).ToListAsync();   // #1321 §12
            var partAgg = await db.ServiceCampaignParts.Where(p => p.OrgId == t.OrgId)
                .GroupBy(p => p.ServiceCampaignId)
                .Select(g => new { camId = g.Key, parts = g.Count(), avgDiscount = g.Average(x => x.PercentDiscount), maxDiscount = g.Max(x => x.PercentDiscount) }).ToListAsync();
            var pMap = partAgg.ToDictionary(x => x.camId, x => x);
            var rows = cams.Select(c => {
                pMap.TryGetValue(c.Id, out var pa);
                return new { c.CamNo, c.CamName, c.CamDesc, c.ConditionDealer, c.Status,
                    startDate = c.StartDate.HasValue ? c.StartDate.Value.ToString("yyyy-MM-dd") : "",
                    endDate = c.EndDate.HasValue ? c.EndDate.Value.ToString("yyyy-MM-dd") : "",
                    c.CreatedAt,
                    parts = pa?.parts ?? 0, avgDiscount = pa != null ? Math.Round(pa.avgDiscount, 1) : 0m, maxDiscount = pa?.maxDiscount ?? 0m };
            }).ToList();
            var byStatus = cams.GroupBy(c => c.Status).Select(g => new { status = g.Key, count = g.Count() }).ToList();
            return Results.Ok(new { count = rows.Count, active = cams.Count(c => c.Status == "Active"), byStatus, rows });
        }).RequireAuthorization();


        // ===== Báo cáo bảo hành gửi DMS (report tái-dùng ServiceWarrantyClaim — port 1:1 FrmRpt_DMSSer_Rpt_DMSClaim, TCMotor) =====
        //
        // ===== 🔴🔴🔴 #683 ĐỌC NGUỒN THẬT `Rpt_DMSSer_Rpt_DMSClaim_WH` — BÁO CÁO NÀY GHÉP **HAI HỆ NGOÀI** =====
        // (`Report.Special.Warranty.cs:4160-4374`, md5 `2f9c41fc` **KHỚP** máy 150. Bản Main `:3946-4158`, md5 `3b728df1`.
        //  WS `WSCarSv.asmx.cs:33762` gọi thẳng.)
        // 🔴 Hàm **không có SQL**; nó ghép **hai nguồn ngoài**:
        //   ① `ws.Rpt_DMSSer_Rpt_DMSClaim_WH(...)` → hệ **DMS.Sales** (bảng chính),
        //   ② `postWebApi_DMSClaimByClaimType(...)` → REST **iCIC/HCC** (bảng `DMSClaimByClaimType`, khiếu nại theo loại).
        //   ⇒ Port hiện tại của MiniHTC tự tính từ `ServiceWarrantyClaims` — **không phải** dữ liệu của hai hệ đó.
        //     Giữ nguyên phần đang chạy, **ghi rõ đây là XẤP XỈ** và nêu các cạm bẫy của nguồn.
        //
        // 🔴🔴🔴 **BẢNG ĐẦU CỦA BẢN KHO ĐẶT TÊN CÓ `_WH`, NHƯNG KHÔNG CLIENT NÀO ĐỌC TÊN ĐÓ**:
        //   `dsGetData.Tables[0].TableName = **strFunctionName**` ⇒ bản kho đặt `"Rpt_DMSSer_Rpt_DMSClaim_WH"`.
        //   📌 Grep toàn cây: **0** chỗ đọc `Tables["Rpt_DMSSer_Rpt_DMSClaim_WH"]`; client duy nhất
        //   (`Service.ReportService.cs:1317`) đọc `Tables["**Rpt_DMSSer_Rpt_DMSClaim**"]` (không `_WH`)
        //   ⇒ ai dùng lại đoạn đọc đó cho bản kho sẽ nhận **`null`** rồi `NullReferenceException`.
        //   ⚠️ Đối chiếu #680: ở đó **ngược lại** — bản kho dùng **hằng chuỗi** không `_WH`, bản Main dùng biến.
        //     Hai file, **hai quy ước ngược nhau**, cùng một đội.
        // 🔴🔴🔴 **BÓC TOÁN TỬ BẰNG CẮT CỨNG 3 KÝ TỰ** (guard theo **VỊ TRÍ KÝ TỰ**, họ #411 nhưng trên chuỗi):
        //     `dealerCode = strDealerCodeConditionList.Substring(3, strDealerCodeConditionList.Length - 3);`
        //   📌 Truy tới **giá trị thật** (luật #410): client ghép `"in " + Util.StretchListStringNew(lstDealerCode)`
        //     (`Service.ReportService.cs:1308`), và `StretchListStringNew` (`Common/Util.cs:160`) nối bằng **dấu phẩy**
        //     ⇒ chuỗi là `"in VN030,VN031"` ⇒ `Substring(3)` cho `VN030,VN031`. **Đúng cho đúng một cách ghép này.**
        //     Đổi toán tử sang `"="` (1 ký tự) hay `"like "` (5) ⇒ mã đại lý **lệch ký tự**, không lỗi, không cảnh báo.
        //   📌 Và trường `dealercode` (tên **số ít**) của HCC nhận **danh sách phân tách bằng dấu phẩy** — chỉ chạy nếu
        //     phía HCC tự tách. Không kiểm chứng được từ nguồn ⇒ ghi là **rủi ro cần đo**, không kết luận.
        // 🔴🔴 **HAI HÀM GHÉP DANH SÁCH DÙNG HAI DẤU PHÂN TÁCH KHÁC NHAU**: 📌 đếm — `StretchListString` (nối bằng
        //   **`|`**, đúng dấu mà `BuildClauseConditionList(…, "|")` tách) = **43** site; `StretchListString**New**`
        //   (nối bằng **`,`**) = **3** site. Cùng loại tham số `…ConditionList` nhưng **hai bộ phân tách**.
        // 🔴🔴 **BẢNG HCC RỖNG THÌ KHÔNG CÓ CỘT NÀO**: `DataTable dtDB_DmsClaim_HCC = new DataTable("DMSClaimByClaimType")`
        //   chỉ được nạp schema khi `lst_DmsClaim_Return.Count > 0` ⇒ HCC trả 0 dòng thì client nhận bảng **không cột**,
        //   khác hẳn "có cột, 0 dòng" ⇒ lưới có thể vỡ thay vì hiện rỗng.
        // 🔴🔴 **CẢ HAI `throw` CỦA NHÁNH HCC LẠI BỊ NUỐT** bởi `catch (Exception ex)` bao ngoài (chỉ ghi lỗi rồi chảy
        //   tiếp xuống `// Return Good:`) — **cùng cấu trúc với #680**, nay là **site thứ hai**.
        //   📌 Đếm trong `TERP.BizCarSv`: `CProcessException.Process(...)` **không** kèm `return` = **272** site;
        //     kèm `return` = **1044** ⇒ dạng "ghi lỗi rồi đi tiếp" là **thiểu số lớn (`21%)**.
        //     ⚠️ **Không** kết luận cả 272 đều sai — một số nằm trong vòng lặp là chủ đích; cần phân loại theo vai trò.
        // ⚪ **ÂM TÍNH — mã lỗi `…_FromDMSSale` KHÔNG có biến thể `_WH` là CHỦ ĐÍCH**: `TERP.Constants/Error.CarSv.cs`
        //   `:1794-1797` chỉ khai `Rpt_DMSSer_Rpt_DMSClaim` · `…_WH` · `…_FromDMSSale` · `…_FromiCIC`
        //   ⇒ hai bản sinh đôi **buộc phải** dùng chung mã `_FromDMSSale`. Không phải sơ suất.
        // 🔴 `Timeout = 123456000` (`34 giờ) trên WS client — nằm trong loạt site đã đếm trước đây.
        // 🔴 Bản Main còn một dòng **URL test bị comment** kèm **IP:cổng cứng** (`14.238.1.12:11208`, trỏ `…Sales.WH.WS`
        //   dù nằm trong hàm Main). Port **dòng ACTIVE**, chỉ ghi lại như mùi cấu hình.
        app.MapGet("/api/report/dms-claim", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate) =>
        {
            var q = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId && x.WarrantyStatus != "PEND"); // đã gửi DMS
            if (fromDate.HasValue) q = q.Where(x => x.CreatedAt >= fromDate.Value.Date);
            if (toDate.HasValue) q = q.Where(x => x.CreatedAt < toDate.Value.Date.AddDays(1));
            var claims = await q.Select(x => new { x.ROWNo, x.DealerCode, x.Vin, x.PlateNo, x.WarrantyType, x.Amount, x.WarrantyStatus }).ToListAsync();
            var byStatus = claims.GroupBy(c => c.WarrantyStatus).Select(g => new { status = g.Key, count = g.Count(), amount = g.Sum(x => x.Amount) }).ToList();
            var accepted = claims.Count(c => c.WarrantyStatus == "ACCE");
            var decided = claims.Count(c => c.WarrantyStatus == "ACCE" || c.WarrantyStatus == "REJ");
            var acceptRate = decided > 0 ? Math.Round((decimal)accepted / decided * 100, 1) : 0m;
            var rows = claims.OrderByDescending(c => c.Amount).Select(c => new { c.ROWNo, c.DealerCode, c.Vin, c.PlateNo, c.WarrantyType, c.Amount, c.WarrantyStatus }).ToList();
            return Results.Ok(new { count = claims.Count, totalAmount = claims.Sum(c => c.Amount), accepted, acceptRate, byStatus, rows,
                // ===== #683 =====
                sourceMergesTwoExternalSystems = "ham nguon KHONG co SQL; no ghep HAI nguon ngoai: (1) ws.Rpt_DMSSer_Rpt_DMSClaim_WH(...) -> he DMS.Sales (bang chinh), (2) postWebApi_DMSClaimByClaimType(...) -> REST iCIC/HCC (bang DMSClaimByClaimType, khieu nai theo loai). Port hien tai cua MiniHTC tu tinh tu ServiceWarrantyClaims — KHONG phai du lieu cua hai he do => day la XAP XI",
                firstTableNamedWithWhSuffixButNoClientReadsIt = "BANG DAU CUA BAN KHO DAT TEN CO _WH NHUNG KHONG CLIENT NAO DOC TEN DO: dsGetData.Tables[0].TableName = strFunctionName => ban kho dat Rpt_DMSSer_Rpt_DMSClaim_WH. Grep toan cay: 0 cho doc Tables[Rpt_DMSSer_Rpt_DMSClaim_WH]; client duy nhat (Service.ReportService.cs:1317) doc Tables[Rpt_DMSSer_Rpt_DMSClaim] khong _WH => ai dung lai doan doc do cho ban kho se nhan null roi NullReferenceException. Doi chieu #680: o do NGUOC LAI — ban kho dung HANG CHUOI khong _WH, ban Main dung bien => hai file hai quy uoc nguoc nhau",
                operatorStrippedByFixedSubstring3 = "BOC TOAN TU BANG CAT CUNG 3 KY TU (guard theo VI TRI KY TU, ho #411 nhung tren chuoi): dealerCode = strDealerCodeConditionList.Substring(3, Length - 3). Truy toi GIA TRI THAT (#410): client ghep \"in \" + Util.StretchListStringNew(lstDealerCode) (Service.ReportService.cs:1308), va StretchListStringNew (Common/Util.cs:160) noi bang DAU PHAY => chuoi la in VN030,VN031 => Substring(3) cho VN030,VN031. DUNG cho dung mot cach ghep nay; doi toan tu sang = (1 ky tu) hay like (5) thi ma dai ly LECH KY TU, khong loi khong canh bao",
                hccDealerCodeFieldReceivesCommaList = "truong dealercode (ten SO IT) cua HCC nhan DANH SACH phan tach bang dau phay — chi chay neu phia HCC tu tach; khong kiem chung duoc tu nguon => ghi la RUI RO CAN DO, khong ket luan",
                twoJoinHelpersUseDifferentSeparators = "HAI HAM GHEP DANH SACH DUNG HAI DAU PHAN TACH: dem — StretchListString (noi bang |, dung dau ma BuildClauseConditionList(…, |) tach) = 43 site; StretchListStringNew (noi bang ,) = 3 site. Cung loai tham so …ConditionList nhung HAI BO PHAN TACH",
                emptyHccTableHasNoColumns = "BANG HCC RONG THI KHONG CO COT NAO: DataTable dtDB_DmsClaim_HCC = new DataTable(DMSClaimByClaimType) chi duoc nap schema khi lst_DmsClaim_Return.Count > 0 => HCC tra 0 dong thi client nhan bang KHONG COT, khac han co-cot-0-dong => luoi co the vo thay vi hien rong",
                bothHccThrowsAreSwallowedAgain = "CA HAI throw CUA NHANH HCC LAI BI NUOT boi catch (Exception ex) bao ngoai (chi ghi loi roi chay tiep xuong // Return Good:) — cung cau truc voi #680, nay la SITE THU HAI. Dem trong TERP.BizCarSv: CProcessException.Process(...) KHONG kem return = 272 site; kem return = 1044 => dang ghi-loi-roi-di-tiep la THIEU SO LON (`21%). KHONG ket luan ca 272 deu sai — mot so nam trong vong lap la chu dich, can phan loai theo vai tro",
                negativeSharedErrorCodeIsIntentional = "AM TINH: ma loi …_FromDMSSale KHONG co bien the _WH la CHU DICH — TERP.Constants/Error.CarSv.cs:1794-1797 chi khai Rpt_DMSSer_Rpt_DMSClaim, …_WH, …_FromDMSSale, …_FromiCIC => hai ban sinh doi BUOC PHAI dung chung ma _FromDMSSale, khong phai so suat",
                timeoutIs34Hours = "Timeout = 123456000 (`34 gio) tren WS client — nam trong loat site da dem truoc day",
                commentedTestUrlWithHardcodedIp = "ban Main con mot dong URL test BI COMMENT kem IP:cong cung (14.238.1.12:11208, tro …Sales.WH.WS du nam trong ham Main); port dong ACTIVE, chi ghi lai nhu mui cau hinh",
            });
        }).RequireAuthorization();


        // ===== Báo cáo bảo hành theo phụ tùng chính (report tái-dùng ServiceWarrantyClaim — port 1:1 FrmReportWarranty_MainPart, TCMotor/Warranty) =====
        // Top phụ tùng xuất hiện trong đề nghị bảo hành: số ĐN + tổng tiền + số đã chấp thuận theo mã PT.
        // ===== 🔴🔴 #658 PARITY `Rpt_DMSSer_Warranty_MainPart_WH_New20230417` — VÀ MỘT LẦN TỰ SỬA VỀ CÁCH DIFF =====
        // 3B: vỏ bọc `WH.cs:13513` md5 `c1f187e3` **KHỚP** máy 150; **thân thật** `Rpt_DMSSer_Warranty_MainPartX_New20230417`
        //   (`ZTemp.cs:719-909`) md5 `a84aa5d4` **KHỚP** máy 150 `:719`.
        //
        // 🔴 **TỰ SỬA — CHUẨN HOÁ QUÁ TAY SUÝT CHO KẾT LUẬN SAI**: lần DIFF đầu tôi thay **toàn bộ** hậu tố
        //   `_New20230417` bằng chuỗi rỗng ở cả hai bản rồi thấy chúng **giống hệt**, và suýt ghi *"đợt 2023-04-17 có
        //   hàm được nhân bản mà không đổi gì"*. Sai: phép chuẩn hoá đó **xoá luôn hậu tố trong LỜI GỌI HÀM CON**.
        //   Chuẩn hoá lại cho đúng thì hai vỏ bọc khác nhau **đúng một dòng** — chúng gọi **hai thân khác nhau**:
        //     cũ : `Rpt_DMSSer_Warranty_MainPartX(` · mới: `Rpt_DMSSer_Warranty_MainPartX**_New20230417**(`
        //   ⇒ Đây chính là cái bẫy tôi đã tự ghi ở #645 ("phải kiểm lại các literal đã bị chuẩn hoá") — và lần này tôi
        //     mắc đúng vào nó. **Kết luận đúng: đợt 2023-04-17 KHÔNG có hàm clone rỗng; hàm này có thay đổi thật.**
        //
        // 🔴🔴 **THAY ĐỔI THẬT NẰM Ở THÂN `…X` — ĐÚNG KHUÔN ĐỢT 2023-04-17, NHƯNG NẶNG HƠN #623/#640**:
        //   DIFF `Rpt_DMSSer_Warranty_MainPartX` → `…X_New20230417` cho **đúng ba** thay đổi:
        //     `,sc.FrameNo`                  → `,**ro**.FrameNo`
        //     `,sc.WarrantyRegistrationDate` → `,**ro**.WarrantyRegistrationDate`
        //     **thêm** `left join Ser_RO ro --//[mylock] on srr.ROID = ro.ROID`
        //   ⇒ Cùng luật "lấy thông tin xe từ **lệnh** thay vì **hồ sơ xe**" như #618/#623/#640.
        //   ⚠️ **NHƯNG Ở ĐÂY NẶNG HƠN**: ở #623/#640 bảng `ro` vốn **đã được nối sẵn** nên hầu như luôn có; ở đây `ro`
        //     là **`left join` MỚI THÊM** ⇒ BCBH **chưa gắn lệnh sửa chữa** thì `ro` **NULL** ⇒ **cả hai cột thành**
        //     **NULL** dù `sc` (hồ sơ xe) vẫn có dữ liệu. Và vẫn **không** có `isnull(ro.X, sc.X)` ⇒ **mất dữ liệu**
        //     **rõ rệt hơn** hai ca trước. Port dùng **dự phòng** và nêu cờ.
        // ⚪ Thân này cũng dùng **cơ chế ternary** đã tìm ra ở #655:
        //   `"@strDBName_CommonCenter.", dbAction == _dbDealer ? "[" + _strConfig_DBName_Main + "].[dbo]." : ""`
        //   ⇒ nằm trong **7 site** đã đếm; khác biệt còn lại giữa hai thân **chỉ là khoảng trắng** quanh dấu `+`.
        // 📌 Lượt PARITY — vá endpoint `/api/report/warranty-by-part` đã có, **không** tăng bộ đếm màn.
        app.MapGet("/api/report/warranty-by-part", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate, int? top) =>
        {
            var n = top is > 0 and <= 200 ? top.Value : 30;
            var q = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId && x.PartCode != null && x.PartCode != "");
            if (fromDate.HasValue) q = q.Where(x => x.CreatedAt >= fromDate.Value.Date);
            if (toDate.HasValue) q = q.Where(x => x.CreatedAt < toDate.Value.Date.AddDays(1));
            var claims = await q.Select(x => new { x.PartCode, x.Amount, x.WarrantyStatus }).ToListAsync();
            var rows = claims.GroupBy(c => c.PartCode!).Select(g => new
            {
                partCode = g.Key, claims = g.Count(), totalAmount = g.Sum(x => x.Amount),
                accepted = g.Count(x => x.WarrantyStatus == "ACCE"), acceptedAmount = g.Where(x => x.WarrantyStatus == "ACCE").Sum(x => x.Amount)
            }).OrderByDescending(r => r.claims).ThenByDescending(r => r.totalAmount).Take(n).ToList();
            return Results.Ok(new { count = rows.Count, totalClaims = claims.Count, grandAmount = rows.Sum(r => r.totalAmount), rows });
        }).RequireAuthorization();


        // ===== Báo cáo yêu cầu bảo hành TCG (report tái-dùng WarrantyClaimTC — port 1:1 FrmClaimReport, 2010.HTC/Report) =====
        // Thống kê YCBH theo trạng thái + theo đại lý + tỉ lệ chấp thuận, lọc khoảng ngày.
        app.MapGet("/api/report/tcg-warranty-claim", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate, string? dealer) =>
        {
            var q = db.WarrantyClaims.Where(x => x.OrgId == t.OrgId);
            if (fromDate.HasValue) q = q.Where(x => x.CreatedAt >= fromDate.Value.Date);
            if (toDate.HasValue) q = q.Where(x => x.CreatedAt < toDate.Value.Date.AddDays(1));
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            var claims = await q.Select(x => new { x.DealerCode, x.Status }).ToListAsync();
            var byStatus = claims.GroupBy(c => c.Status).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var byDealer = claims.GroupBy(c => c.DealerCode).Select(g => new
            {
                dealerCode = g.Key, total = g.Count(),
                approved = g.Count(x => x.Status == "Approved" || x.Status == "Paid"), rejected = g.Count(x => x.Status == "Rejected")
            }).OrderByDescending(x => x.total).ToList();
            var decided = claims.Count(c => c.Status == "Approved" || c.Status == "Paid" || c.Status == "Rejected");
            var accepted = claims.Count(c => c.Status == "Approved" || c.Status == "Paid");
            return Results.Ok(new { total = claims.Count, accepted, acceptRate = decided > 0 ? Math.Round((decimal)accepted / decided * 100, 1) : 0m, byStatus, byDealer });
        }).RequireAuthorization();


        // ===== Báo cáo hợp đồng đại lý (report tái-dùng DealerContract + DealerContractDetail — port 1:1 FrmContractReportForDealer, 2010.HTC/Report) =====
        // Gộp HĐ đại lý theo đại lý = số HĐ + số xe + tổng giá trị (đơn giá), lọc trạng thái.
        app.MapGet("/api/report/dealer-contracts", async (AppDbContext db, ITenantContext t, string? dealer, string? status) =>
        {
            var q = db.DealerContracts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
            var contracts = await q.Select(x => new { x.Id, x.DealerCode, x.Status }).ToListAsync();
            var cids = contracts.Select(c => c.Id).ToHashSet();
            var details = await db.DealerContractDetails.Where(x => x.OrgId == t.OrgId).Select(x => new { x.DealerContractId, x.UnitPrice }).ToListAsync();
            var detByC = details.Where(x => cids.Contains(x.DealerContractId)).GroupBy(x => x.DealerContractId)
                .ToDictionary(g => g.Key, g => new { cars = g.Count(), value = g.Sum(x => x.UnitPrice) });
            var rows = contracts.GroupBy(c => c.DealerCode ?? "(không rõ)").Select(g =>
            {
                int cars = 0; decimal val = 0;
                foreach (var c in g) if (detByC.TryGetValue(c.Id, out var v)) { cars += v.cars; val += v.value; }
                return new { dealerCode = g.Key, contracts = g.Count(), cars, totalValue = val };
            }).OrderByDescending(r => r.totalValue).ToList();
            return Results.Ok(new { count = rows.Count, totalContracts = rows.Sum(r => r.contracts), totalCars = rows.Sum(r => r.cars), grandValue = rows.Sum(r => r.totalValue), rows });
        }).RequireAuthorization();


        // ===== Báo cáo bán hàng đại lý (retail) (report tái-dùng DealerDeal + DealerDealDetail — port 1:1 FrmBanHangDL, 2010.HTC/Report) =====
        // Bán lẻ đại lý→khách: gộp theo đại lý = số HĐ + số xe + tổng giá trị (giá sau VAT), lọc khoảng ngày lập HĐ.
        app.MapGet("/api/report/dealer-retail-sales", async (AppDbContext db, ITenantContext t, string? dealer, DateTime? fromDate, DateTime? toDate) =>
        {
            var q = db.DealerDeals.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (fromDate.HasValue) q = q.Where(x => x.DealDate >= fromDate.Value.Date);
            if (toDate.HasValue) q = q.Where(x => x.DealDate < toDate.Value.Date.AddDays(1));
            var deals = await q.Select(x => new { x.Id, x.DealerCode }).ToListAsync();
            var dealIds = deals.Select(d => d.Id).ToHashSet();
            var details = await db.DealerDealDetails.Where(x => x.OrgId == t.OrgId).Select(x => new { x.DealId, x.PriceAFVAT }).ToListAsync();
            var detByDeal = details.Where(x => dealIds.Contains(x.DealId)).GroupBy(x => x.DealId)
                .ToDictionary(g => g.Key, g => new { cars = g.Count(), value = g.Sum(x => x.PriceAFVAT) });
            var rows = deals.GroupBy(d => d.DealerCode ?? "(không rõ)").Select(g =>
            {
                int cars = 0; decimal val = 0;
                foreach (var d in g) if (detByDeal.TryGetValue(d.Id, out var v)) { cars += v.cars; val += v.value; }
                return new { dealerCode = g.Key, deals = g.Count(), cars, totalValue = val };
            }).OrderByDescending(r => r.totalValue).ToList();
            return Results.Ok(new { count = rows.Count, totalDeals = rows.Sum(r => r.deals), totalCars = rows.Sum(r => r.cars), grandValue = rows.Sum(r => r.totalValue), rows });
        }).RequireAuthorization();


        // ===== Báo cáo nhu cầu đặt hàng theo lịch sử SalesOrder — KHÔNG phải port FrmBCGoiYDatHang (sửa nhãn sai
        // #5909: comment cũ ghi "port 1:1 FrmBCGoiYDatHang" nhưng công thức ở đây (TB SL đặt N tháng × hệ số, gom
        // SalesOrder) KHÔNG khớp công thức nguồn — xem route `/api/report/goi-y-dat-hang` phía dưới mới là bản port
        // thật. Giữ route này vì `ordersuggestion.html` đang dùng, chỉ sửa lại nhãn cho đúng sự thật.) =====
        app.MapGet("/api/report/order-suggestion", async (AppDbContext db, ITenantContext t, int? months, decimal? factor, string? dealer) =>
        {
            var n = months is > 0 and <= 24 ? months.Value : 6;
            var f = factor is > 0 and <= 6 ? factor.Value : 1m;
            var cutoff = DateTime.Today.AddMonths(-n);
            var soIds = db.SalesOrders.Where(o => o.OrgId == t.OrgId && o.CreatedAt >= cutoff && (o.Status == "A1" || o.Status == "A2" || o.Status == "P"));
            if (!string.IsNullOrWhiteSpace(dealer)) soIds = soIds.Where(o => o.DealerCode == dealer);
            var lines = await (from l in db.SalesOrderLines.Where(x => x.OrgId == t.OrgId)
                               join o in soIds on l.SalesOrderId equals o.Id
                               select new { o.DealerCode, l.ModelCode, l.SpecCode, l.RequestedQuantity }).ToListAsync();
            var rows = lines.GroupBy(x => new { x.DealerCode, x.ModelCode, spec = x.SpecCode ?? "" })
                .Select(g => {
                    var total = g.Sum(x => x.RequestedQuantity);
                    var avg = Math.Round((decimal)total / n, 1);
                    return new { g.Key.DealerCode, g.Key.ModelCode, spec = g.Key.spec, totalQty = total, avgMonthly = avg, suggestOrder = (int)Math.Ceiling(avg * f) };
                }).OrderBy(r => r.DealerCode).ThenByDescending(r => r.totalQty).ToList();
            return Results.Ok(new { months = n, factor = f, count = rows.Count, totalSuggest = rows.Sum(r => r.suggestOrder), rows });
        }).RequireAuthorization();


        // ===== #5909 §12 — FrmBCGoiYDatHang (báo cáo GỢI Ý ĐẶT HÀNG thật, 2010.HTC/Sales). Trace nguồn:
        // FrmBCGoiYDatHang.cs -> SalesService.Rpt_GoiYDatHang -> WSHTC.asmx.cs:24285 -> BizHTC zTemp.Report.cs:9341
        // Rpt_GoiYDatHang -> Rpt_GoiYDatHangX (:8692) -> RptSQLQuery.cs GetDataDraft/GetDataTonHDBL/GetDataTKBO.
        // 9 cột nguồn `TblRpt_GoiYDatHang`, phân loại theo §0 DEBAI_STUB:
        //   (A) CẦN PORT — công thức rõ, port ĐÚNG công thức:
        //     QtyTotal_HTC = tổng Qty của GoiYDatHangHtcs 3 tháng hiện tại/+1/+2 (zTemp.Report.cs:8886-8977)
        //     Qty_AvgSale  = round(SL bán lẻ 12 tháng gần nhất / 12). Nguồn đọc bảng pivot `Rpt_MasterDataByDealer`
        //       (RptType='BANLE') — Mini chưa có bảng đó, tính trực tiếp từ DealerDealDetail+CarVinMasters.
        //     Qty_TKBO = ĐẠI LÝ TỰ NHẬP (không phải công thức), bảng mirror GoiYDatHangDealers; có POST riêng để
        //       lưu, tương đương `Rpt_GoiYDatHang_Dealer_Save` (zTemp.Report.cs:10381).
        //     Qty_TKBOCuoiKy = Qty_TKBO * Qty_AvgSale (zTemp.Report.cs:9144)
        //     Qty_GoiYDatHang = Qty_TKBOCuoiKy + QtyTotal_HTC - Qty_TKBODauKy (zTemp.Report.cs:9145)
        //     Rtl_QtyTotal = tổng Rtl_QtyM{hiện tại/+1/+2} của BusinessPlanDtl đã duyệt A2/ACTUAL, đúng năm từng
        //       tháng (xử lý qua năm mới) (zTemp.Report.cs:9229).
        //   (D) ĐƠN GIẢN HOÁ CÓ CHỦ ĐÍCH — nguồn nặng >500 dòng SQL/cột (nhiều bảng Car/Deal/Contract/Payment +
        //       trạng thái back-order + tuổi tồn theo kỳ), KHÔNG port nguyên văn SQL trong 1 cụm:
        //     Qty_TKBODauKy ~ số VIN tại đại lý (CarVinMasters.DealerCode) ĐÃ xuất kho (VinMyStatuses.DeliveryOutDate
        //       khác null) mà CHƯA bán lẻ xong (không có DealerDealDetail.DeliveryDate khác null ứng với VIN đó).
        //       Nguồn thật còn cộng back-order CHƯA map VIN + trừ số hủy hợp đồng theo tuổi tồn — KHÔNG port ở đây.
        //     Qty_HDBL ~ số hợp đồng bán lẻ (DealerDealDetail FlagCurrent='1') CHƯA giao xe (DeliveryDate null).
        //       Nguồn thật trừ thêm số hủy theo từng tuổi tồn (TonDauKy/PhatSinh/GiaoXe/Hủy) — KHÔNG port ở đây.
        //   (B) CỐ Ý BỎ: QtyTotal_Dealer — ĐÃ XÁC NHẬN là cột CHẾT ở nguồn LIVE (gán FieldName cho 2 cột lưới
        //       nhưng bị comment khỏi `listColTotal`/`listColDB` ở FrmBCGoiYDatHang.cs:335-338/389-399; không có
        //       SQL nào sinh cột này trong `Rpt_GoiYDatHangX` hiện hành, chỉ còn ở Backup/Delete). Không port (#540).
        //   ⚠️ Nhóm theo (DealerCode, ModelCode, SpecCode) — KHÔNG tách theo màu (`ColorExtCode`) như nguồn, vì
        //      CarVinMasters chỉ có `ColorCode` (không có cột màu thứ hai khớp `ColorExtCode`) — đơn giản hoá thêm.
        app.MapGet("/api/report/goi-y-dat-hang", async (AppDbContext db, ITenantContext t, string? dealerCode, string? modelCode, string? month) =>
        {
            DateTime m0Start;
            if (!string.IsNullOrWhiteSpace(month) && DateTime.TryParseExact(month + "01", "yyyyMMdd",
                    System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsed))
                m0Start = parsed;
            else
                m0Start = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            var months3 = new[] { m0Start, m0Start.AddMonths(1), m0Start.AddMonths(2) };
            var monthKeys3 = months3.Select(d => d.ToString("yyyyMM")).ToArray();
            var avgFrom = m0Start.AddMonths(-12);

            var dealerF = (dealerCode ?? "").Trim();
            var modelF = (modelCode ?? "").Trim();

            // QtyTotal_HTC — dự báo HTC 3 tháng
            var htcQ = db.GoiYDatHangHtcs.Where(x => x.OrgId == t.OrgId && monthKeys3.Contains(x.RptMonth));
            if (dealerF.Length > 0) htcQ = htcQ.Where(x => x.DealerCode == dealerF);
            if (modelF.Length > 0) htcQ = htcQ.Where(x => x.ModelCode == modelF);
            var htcRows = await htcQ.Select(x => new { x.DealerCode, x.ModelCode, x.SpecCode, x.Qty }).ToListAsync();

            // Qty_TKBO — đại lý tự nhập
            var tkboQ = db.GoiYDatHangDealers.Where(x => x.OrgId == t.OrgId && x.RptMonth == "TKBO");
            if (dealerF.Length > 0) tkboQ = tkboQ.Where(x => x.DealerCode == dealerF);
            if (modelF.Length > 0) tkboQ = tkboQ.Where(x => x.ModelCode == modelF);
            var tkboRows = await tkboQ.Select(x => new { x.DealerCode, x.ModelCode, x.SpecCode, x.Qty }).ToListAsync();

            // Qty_AvgSale — SL bán lẻ 12 tháng gần nhất, lấy qua DealerDealDetail (FlagCurrent=1) join Deal + CarVinMaster
            var dealQ = db.DealerDeals.Where(x => x.OrgId == t.OrgId && x.DealDate >= avgFrom && x.DealDate < m0Start);
            if (dealerF.Length > 0) dealQ = dealQ.Where(x => x.DealerCode == dealerF);
            var retailLines = await (from dd in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && x.FlagCurrent == "1")
                                      join d in dealQ on dd.DealId equals d.Id
                                      join cv in db.CarVinMasters.Where(x => x.OrgId == t.OrgId) on dd.VIN equals cv.VIN
                                      select new { d.DealerCode, cv.ModelCode, cv.SpecCode }).ToListAsync();
            if (modelF.Length > 0) retailLines = retailLines.Where(x => x.ModelCode == modelF).ToList();

            // Qty_HDBL (ĐƠN GIẢN HOÁ) — hợp đồng bán lẻ hiện hành chưa giao xe
            var hdblLines = await (from dd in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && x.FlagCurrent == "1" && x.DeliveryDate == null)
                                    join d in db.DealerDeals.Where(x => x.OrgId == t.OrgId) on dd.DealId equals d.Id
                                    join cv in db.CarVinMasters.Where(x => x.OrgId == t.OrgId) on dd.VIN equals cv.VIN
                                    select new { d.DealerCode, cv.ModelCode, cv.SpecCode }).ToListAsync();
            if (dealerF.Length > 0) hdblLines = hdblLines.Where(x => x.DealerCode == dealerF).ToList();
            if (modelF.Length > 0) hdblLines = hdblLines.Where(x => x.ModelCode == modelF).ToList();

            // Qty_TKBODauKy (ĐƠN GIẢN HOÁ) — VIN đã xuất kho về đại lý, chưa bán lẻ xong
            var deliveredVins = (await db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && x.FlagCurrent == "1" && x.DeliveryDate != null && x.VIN != null)
                .Select(x => x.VIN!).Distinct().ToListAsync()).ToHashSet();
            var outboundVins = (await db.VinMyStatuses.Where(x => x.OrgId == t.OrgId && x.DeliveryOutDate != null)
                .Select(x => x.VIN).ToListAsync()).ToHashSet();
            var carQ = db.CarVinMasters.Where(x => x.OrgId == t.OrgId && x.DealerCode != null);
            if (dealerF.Length > 0) carQ = carQ.Where(x => x.DealerCode == dealerF);
            if (modelF.Length > 0) carQ = carQ.Where(x => x.ModelCode == modelF);
            var dauKyLines = (await carQ.Select(x => new { x.VIN, x.DealerCode, x.ModelCode, x.SpecCode }).ToListAsync())
                .Where(x => outboundVins.Contains(x.VIN) && !deliveredVins.Contains(x.VIN)).ToList();

            // Rtl_QtyTotal — Kế hoạch KD đã duyệt A2/ACTUAL, 3 tháng hiện tại/+1/+2 (xử lý qua năm mới)
            var planHeaders = await db.BusinessPlanHeaders.Where(x => x.OrgId == t.OrgId && x.Status == "A2" && x.Version == "ACTUAL"
                && (dealerF.Length == 0 || x.DealerCode == dealerF)).AsNoTracking().ToListAsync();
            var planCodeToDealer = planHeaders.ToDictionary(h => h.BusinessPlanCode, h => h.DealerCode);
            var planYears = months3.Select(d => d.Year).Distinct().ToArray();
            var planDtlsQ = db.BusinessPlanDtls.Where(x => x.OrgId == t.OrgId && planYears.Contains(x.YearPlan) && planCodeToDealer.Keys.Contains(x.BusinessPlanCode));
            if (modelF.Length > 0) planDtlsQ = planDtlsQ.Where(x => x.ModelCode == modelF);
            var planDtls = await planDtlsQ.AsNoTracking().ToListAsync();
            static decimal RtlQtyMonth(BusinessPlanDtl d, int mo) => mo switch
            {
                1 => d.Rtl_QtyM1, 2 => d.Rtl_QtyM2, 3 => d.Rtl_QtyM3, 4 => d.Rtl_QtyM4, 5 => d.Rtl_QtyM5, 6 => d.Rtl_QtyM6,
                7 => d.Rtl_QtyM7, 8 => d.Rtl_QtyM8, 9 => d.Rtl_QtyM9, 10 => d.Rtl_QtyM10, 11 => d.Rtl_QtyM11, 12 => d.Rtl_QtyM12,
                _ => 0m
            };
            var rtlLines = new List<(string DealerCode, string ModelCode, decimal Qty)>();
            foreach (var mDate in months3)
                foreach (var d in planDtls.Where(x => x.YearPlan == mDate.Year))
                    if (planCodeToDealer.TryGetValue(d.BusinessPlanCode, out var dc))
                        rtlLines.Add((dc, d.ModelCode, RtlQtyMonth(d, mDate.Month)));

            // gộp tất cả theo khoá (DealerCode, ModelCode, SpecCode) — SpecCode rỗng gộp vào "" khi nguồn không tách spec (Rtl_QtyTotal)
            var keys = new HashSet<(string DealerCode, string ModelCode, string SpecCode)>();
            foreach (var x in htcRows) keys.Add((x.DealerCode, x.ModelCode, x.SpecCode ?? ""));
            foreach (var x in tkboRows) keys.Add((x.DealerCode, x.ModelCode, x.SpecCode ?? ""));
            foreach (var x in retailLines) keys.Add((x.DealerCode, x.ModelCode, x.SpecCode ?? ""));
            foreach (var x in hdblLines) keys.Add((x.DealerCode, x.ModelCode, x.SpecCode ?? ""));
            foreach (var x in dauKyLines) keys.Add((x.DealerCode!, x.ModelCode ?? "", x.SpecCode ?? ""));

            var rows = keys.Select(k =>
            {
                var qtyTotalHtc = htcRows.Where(x => x.DealerCode == k.DealerCode && x.ModelCode == k.ModelCode && (x.SpecCode ?? "") == k.SpecCode).Sum(x => x.Qty);
                var qtyTkbo = tkboRows.Where(x => x.DealerCode == k.DealerCode && x.ModelCode == k.ModelCode && (x.SpecCode ?? "") == k.SpecCode).Sum(x => x.Qty);
                var retailCount = retailLines.Count(x => x.DealerCode == k.DealerCode && x.ModelCode == k.ModelCode && (x.SpecCode ?? "") == k.SpecCode);
                var qtyAvgSale = Math.Round(retailCount / 12m, 0);
                var qtyHdbl = hdblLines.Count(x => x.DealerCode == k.DealerCode && x.ModelCode == k.ModelCode && (x.SpecCode ?? "") == k.SpecCode);
                var qtyTkboDauKy = dauKyLines.Count(x => x.DealerCode == k.DealerCode && x.ModelCode == k.ModelCode && (x.SpecCode ?? "") == k.SpecCode);
                var qtyTkboCuoiKy = Math.Round(qtyTkbo * qtyAvgSale, 0);
                var qtyGoiYDatHang = Math.Round(qtyTkboCuoiKy + qtyTotalHtc - qtyTkboDauKy, 0);
                var rtlQtyTotal = rtlLines.Where(x => x.DealerCode == k.DealerCode && x.ModelCode == k.ModelCode).Sum(x => x.Qty);
                return new
                {
                    dealerCode = k.DealerCode, modelCode = k.ModelCode, specCode = k.SpecCode,
                    qtyTotal_HTC = qtyTotalHtc, qty_AvgSale = qtyAvgSale, qty_TKBO = qtyTkbo,
                    qty_TKBODauKy = (decimal)qtyTkboDauKy, qty_TKBOCuoiKy = qtyTkboCuoiKy, qty_GoiYDatHang = qtyGoiYDatHang,
                    qty_HDBL = (decimal)qtyHdbl, rtl_QtyTotal = rtlQtyTotal
                };
            }).OrderBy(r => r.dealerCode).ThenBy(r => r.modelCode).ToList();

            return Results.Ok(new { months = monthKeys3, count = rows.Count, rows });
        }).RequireAuthorization();


        // #5909 — HTC nhập dự báo bán cho đại lý theo tháng (input của QtyTotal_HTC), tương đương
        // `Rpt_GoiYDatHang_HTC_Save` nguồn (không trace được số dòng cụ thể do hàm save không có tên chuẩn hoá
        // trong zTemp.Report.cs — ghi rõ không suy diễn).
        app.MapPost("/api/report/goi-y-dat-hang/htc-forecast", async (AppDbContext db, ITenantContext t, GoiYDatHangHtcDto dto) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode) || string.IsNullOrWhiteSpace(dto.ModelCode) || string.IsNullOrWhiteSpace(dto.RptMonth))
                return Results.BadRequest(new { error = "Can dealerCode, modelCode, rptMonth (yyyyMM)." });
            var row = await db.GoiYDatHangHtcs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dto.DealerCode
                && x.ModelCode == dto.ModelCode && (x.SpecCode ?? "") == (dto.SpecCode ?? "") && x.RptMonth == dto.RptMonth);
            if (row is null)
            {
                row = new GoiYDatHangHtc { OrgId = t.OrgId, DealerCode = dto.DealerCode, ModelCode = dto.ModelCode, SpecCode = dto.SpecCode, RptMonth = dto.RptMonth };
                db.GoiYDatHangHtcs.Add(row);
            }
            row.Qty = dto.Qty;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DealerCode, row.ModelCode, row.SpecCode, row.RptMonth, row.Qty });
        }).RequireAuthorization();


        // #5909 — đại lý tự nhập số tháng TK&BO cuối kỳ, tương đương `Rpt_GoiYDatHang_Dealer_Save`
        // (BizHTC.zTemp.Report.cs:10381).
        app.MapPost("/api/report/goi-y-dat-hang/dealer-tkbo", async (AppDbContext db, ITenantContext t, GoiYDatHangDealerDto dto) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode) || string.IsNullOrWhiteSpace(dto.ModelCode))
                return Results.BadRequest(new { error = "Can dealerCode, modelCode." });
            var row = await db.GoiYDatHangDealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dto.DealerCode
                && x.ModelCode == dto.ModelCode && (x.SpecCode ?? "") == (dto.SpecCode ?? "") && x.RptMonth == "TKBO");
            if (row is null)
            {
                row = new GoiYDatHangDealer { OrgId = t.OrgId, DealerCode = dto.DealerCode, ModelCode = dto.ModelCode, SpecCode = dto.SpecCode, RptMonth = "TKBO" };
                db.GoiYDatHangDealers.Add(row);
            }
            row.Qty = dto.Qty;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DealerCode, row.ModelCode, row.SpecCode, row.RptMonth, row.Qty });
        }).RequireAuthorization();


        // ===== Báo cáo doanh thu dịch vụ (report tái-dùng ServiceInvoice — port 1:1 FrmAccTotalRevenue + FrmSer_InvReportRevenueRpt, TCMotor) =====
        // Gộp hóa đơn theo tháng: tiền hàng (subtotal) + VAT − chiết khấu = tổng; tách đã thu (Paid) vs chưa thu.
        app.MapGet("/api/report/service-revenue", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate) =>
        {
            var q = db.ServiceInvoices.Where(x => x.OrgId == t.OrgId);
            if (fromDate.HasValue) q = q.Where(x => x.CreatedAt >= fromDate.Value.Date);
            if (toDate.HasValue) q = q.Where(x => x.CreatedAt < toDate.Value.Date.AddDays(1));
            var invs = await q.Select(x => new { x.SubTotal, x.VatAmount, x.DiscountAmount, x.TotalAmount, x.Status, x.CreatedAt }).ToListAsync();
            var byMonth = invs.GroupBy(x => x.CreatedAt.ToString("yyyy-MM")).Select(g => new
            {
                month = g.Key, invoices = g.Count(),
                subTotal = g.Sum(x => x.SubTotal), vat = g.Sum(x => x.VatAmount), discount = g.Sum(x => x.DiscountAmount), total = g.Sum(x => x.TotalAmount),
                paid = g.Where(x => x.Status == "Paid").Sum(x => x.TotalAmount), unpaid = g.Where(x => x.Status != "Paid").Sum(x => x.TotalAmount)
            }).OrderByDescending(x => x.month).ToList();
            return Results.Ok(new
            {
                totalInvoices = invs.Count,
                grandTotal = invs.Sum(x => x.TotalAmount), grandSubTotal = invs.Sum(x => x.SubTotal), grandVat = invs.Sum(x => x.VatAmount),
                grandPaid = invs.Where(x => x.Status == "Paid").Sum(x => x.TotalAmount), grandUnpaid = invs.Where(x => x.Status != "Paid").Sum(x => x.TotalAmount),
                byMonth
            });
        }).RequireAuthorization();


        // ===== 🔴 #5894 `FrmReportTotalRevenue` — CHƯA TỪNG PORT (tiêu đề comment trên ghi nhầm tên hàm) =====
        // Ghi chú "port 1:1 ... FrmSer_InvReportRevenueRpt" ở route `/api/report/service-revenue` phía trên
        // KHÔNG khớp: route đó gộp `ServiceInvoice` theo tháng, trong khi hàm nguồn thật của màn này
        // (`DoSearch()` → `ServiceReportService.Ser_InvReportRevenueRpt(creator,fromDate,toDate)` → WS cùng tên
        // → biz LIVE **`Ser_InvReportRevenueRpt_New20230417`**, `BizCarSv.Service.Report.cs:3081`) tính DOANH
        // THU TỪNG LỆNH SỬA CHỮA (RO) đã thanh toán, có tách phần BẢO HIỂM và phần CÒN NỢ — khác hẳn.
        // Nguồn lọc: `ro.Status in ('FNS','PAID')` + `PaidCreatedDate` trong [FromDate,ToDate] (so NGÀY, bỏ giờ
        // qua CONVERT 120) + lọc tuỳ chọn `ro.Creator` (người lập lệnh, KHÔNG phải người thu tiền).
        // `Amount`/`AmountVAT`/`SumAmount` = tổng TẤT CẢ dòng phụ tùng+dịch vụ của RO (không lọc ExpenseType);
        // `InsAmount` = CHỈ RIÊNG phần `ExpenseType='ROINSURANCE'` (thông tin thêm, KHÔNG trừ khỏi SumAmount).
        // `DebitAmount` = dư nợ khách hàng CÒN LẠI sau khi trừ đã thu (`CusDebit.DebitAmount - PaidAmount`, lọc
        // `DebitType='1'`, khớp theo `RONo`); `RevenueCash` = `SumAmount - DebitAmount` (tiền mặt THỰC THU).
        app.MapGet("/api/report/ro-revenue-paid", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? creator) =>
        {
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Can fromDate va toDate." });
            var from = fromDate.Value.Date;
            var to = toDate.Value.Date;
            var cr = (creator ?? "").Trim();

            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId
                    && (x.Status == "Finished" || x.Status == "Paid")
                    && x.PaidCreatedDate != null && x.PaidCreatedDate.Value.Date >= from && x.PaidCreatedDate.Value.Date <= to
                    && (cr.Length == 0 || x.Creator == cr))
                .AsNoTracking().ToListAsync();
            var roIds = ros.Select(x => x.Id).ToList();
            var partLines = roIds.Count == 0 ? new List<RoPartItem>()
                : await db.RoPartItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId)).AsNoTracking().ToListAsync();
            var serLines = roIds.Count == 0 ? new List<RoServiceItem>()
                : await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId)).AsNoTracking().ToListAsync();
            var roNos = ros.Select(x => x.RONo).ToList();
            var debits = roNos.Count == 0 ? new List<CusDebit>()
                : await db.CusDebits.Where(x => x.OrgId == t.OrgId && x.DebitType == "1" && roNos.Contains(x.RONo!)).AsNoTracking().ToListAsync();
            var debitByRoNo = debits.GroupBy(x => x.RONo!).ToDictionary(g => g.Key, g => g.Sum(x => x.DebitAmount - x.PaidAmount));

            var items = ros.Select(ro =>
            {
                var parts = partLines.Where(p => p.RoId == ro.Id).ToList();
                var sers = serLines.Where(s => s.RoId == ro.Id).ToList();
                var partAmount = parts.Sum(p => p.Factor * p.NeedQty * p.UnitPrice);
                var partVat = parts.Sum(p => p.Factor * p.NeedQty * p.UnitPrice * p.Vat * 0.01m);
                var serAmount = sers.Sum(s => s.Factor * s.Price);
                var serVat = sers.Sum(s => s.Factor * s.Price * s.Vat * 0.01m);
                var amount = partAmount + serAmount;
                var amountVat = partVat + serVat;
                var partIns = parts.Where(p => p.ExpenseType == "ROINSURANCE").Sum(p => p.Factor * p.NeedQty * p.UnitPrice * (1 + p.Vat * 0.01m));
                var serIns = sers.Where(s => s.ExpenseType == "ROINSURANCE").Sum(s => s.Factor * s.Price * (1 + s.Vat * 0.01m));
                var debitLeft = debitByRoNo.TryGetValue(ro.RONo, out var d) ? d : 0m;
                var sumAmount = amount + amountVat;
                return new
                {
                    roNo = "BG-" + ro.RONo, plateNo = ro.LicensePlate, ro.CheckInDate, ro.PaidCreatedDate, ro.ActualDeliveryDate,
                    ro.CusName, phoneNo = ro.CusTel ?? ro.CusMobile, ro.TradeMarkCode,
                    amount, amountVAT = amountVat, sumAmount,
                    debitAmount = debitLeft, revenueCash = sumAmount - debitLeft,
                    insAmount = partIns + serIns,
                };
            }).OrderBy(x => x.roNo).ToList();
            return Results.Ok(new
            {
                fromDate, toDate, creator = cr.Length > 0 ? cr : null,
                count = items.Count, totalSumAmount = items.Sum(x => x.sumAmount), totalRevenueCash = items.Sum(x => x.revenueCash),
                totalInsAmount = items.Sum(x => x.insAmount), items,
                insAmountIsInfoOnlyNote = "insAmount CHI la phan tach thong tin (ExpenseType=ROINSURANCE), KHONG bi tru khoi sumAmount/amount dung nguon",
            });
        }).RequireAuthorization();


        // ===== KPI dịch vụ tổng hợp (report tái-dùng RepairOrder + ServiceInvoice — port 1:1 FrmReportKPI/FrmReportCollectiveDisplay_KPI/FrmRpt_Correct_Repair_Rate, TCMotor) =====
        app.MapGet("/api/report/service-kpi", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate) =>
        {
            var qro = db.RepairOrders.Where(x => x.OrgId == t.OrgId);
            if (fromDate.HasValue) qro = qro.Where(x => x.CheckInDate.HasValue && x.CheckInDate.Value.Date >= fromDate.Value.Date);
            if (toDate.HasValue) qro = qro.Where(x => x.CheckInDate.HasValue && x.CheckInDate.Value.Date <= toDate.Value.Date);
            var ros = await qro.Select(x => x.Status).ToListAsync();
            var totalRO = ros.Count;
            var finished = ros.Count(s => s == "FNS");   // #376 Ser_RO_Stage.Finished
            var byStatus = ros.GroupBy(s => s).Select(g => new { status = g.Key, count = g.Count() }).ToList();
            // Tỉ lệ hoàn tất (giao xe) — proxy cho "sửa đúng, hoàn thành".
            var correctRate = totalRO > 0 ? Math.Round((decimal)finished / totalRO * 100, 1) : 0m;

            var qinv = db.ServiceInvoices.Where(x => x.OrgId == t.OrgId);
            if (fromDate.HasValue) qinv = qinv.Where(x => x.CreatedAt >= fromDate.Value.Date);
            if (toDate.HasValue) qinv = qinv.Where(x => x.CreatedAt < toDate.Value.Date.AddDays(1));
            var invs = await qinv.Select(x => new { x.TotalAmount, x.Status }).ToListAsync();
            var paidInv = invs.Where(i => i.Status == "Paid").ToList();
            var revenue = paidInv.Sum(i => i.TotalAmount);
            var avgTicket = paidInv.Count > 0 ? Math.Round(revenue / paidInv.Count, 0) : 0m;

            return Results.Ok(new
            {
                totalRO, finished, correctRate, byStatus,
                totalInvoices = invs.Count, paidInvoices = paidInv.Count, revenue, avgTicket,
                unpaidInvoices = invs.Count(i => i.Status != "Paid")
            });
        }).RequireAuthorization();


        // ===== Tần suất dịch vụ theo xe (port 1:1 `FrmRpt_Vehicle_Service_Frequency`, TCMotor) =====
        // Mỗi VIN: số lượt vào xưởng + khoảng cách TB (ngày) giữa các lượt liên tiếp (chỉ xe >=2 lượt mới có tần suất).
        //
        // ===== 🔴 #376 ĐỐI CHIẾU BẢN GỐC ↔ BẢN `_WH` (hai hàm song sinh, KHÁC NHAU HƠN LÀ ĐỔI CSDL) =====
        // Nguồn có cặp `Rpt_Vehicle_Service_Frequency` (`:6845`) / `…_WH` (`:7080`), và cặp
        // `Rpt_Correct_Repair_Rate` (`:6440`) / `…_WH` (`:6643`). Diff từng dòng cho thấy **ba** khác biệt thật:
        //
        // 🔴 1. **BA CSDL, không phải hai**: `Rpt_Vehicle_Service_Frequency` chạy trên `_dbDealer` (**DB đại lý**),
        //    `Rpt_Correct_Repair_Rate` chạy trên `_dbMain`, còn cả hai bản `_WH` chạy trên `_dbWH`.
        //    ⇒ Đừng giả định 'bản thường = Main'; phải đọc đúng đối tượng `_db*` mà hàm gọi.
        // 🔴 2. **BỘ LỌC KHÁC NHAU giữa hai bản**: ở `Rpt_Correct_Repair_Rate` dòng
        //    `and (sr.ReceptionFNo is not null or sr.ReceptionFNo != '')` bị **COMMENT** trong bản thường
        //    nhưng **ĐANG CHẠY** trong bản `_WH` ⇒ hai báo cáo cùng tên trả **tập dòng khác nhau**.
        //    ⚠️ Bản thân điều kiện đó **viết sai phép logic**: dùng `or` nên chuỗi RỖNG vẫn lọt
        //      (`'' is not null` = TRUE). Muốn loại cả NULL lẫn rỗng phải là `and`. Giữ 1:1: chỉ loại NULL.
        // 🔴 3. **CHỖ GIỮ DANH MỤC MODEL KHÁC NHAU**: bản thường `left join [@strDBName_CommonCenter].[dbo].Ser_MST_Model`,
        //    bản `_WH` `left join Ser_MST_Model` (bảng cục bộ).
        //    ⚠️ Và placeholder `@strDBName_CommonCenter` được **gán bằng `_strConfig_DBName_Main`** — tên nói
        //      'CommonCenter' nhưng giá trị là **DB Main**. Lại một cái tên nói dối (cùng lệ #375).
        //
        // MiniHTC dùng một CSDL nên không tái hiện được ba-CSDL; `scope` chỉ tái hiện **khác biệt BỘ LỌC**
        // và trả kèm ghi chú để không ai tưởng port thiếu.
        app.MapGet("/api/report/vehicle-frequency", async (AppDbContext db, ITenantContext t, int? minVisits,
            string? scope, string? dealers, DateTime? from, DateTime? to) =>
        {
            var minV = minVisits is > 0 ? minVisits.Value : 2;
            var wh = (scope ?? "main").Trim().ToLowerInvariant() == "wh";

            var codes = (dealers ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();

            var qy = db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.Vin != null && x.Vin != "" && x.CheckInDate.HasValue);
            if (codes.Count > 0) qy = qy.Where(x => x.DealerCode != null && codes.Contains(x.DealerCode));
            if (from is not null) qy = qy.Where(x => x.CheckInDate >= from);
            if (to is not null) qy = qy.Where(x => x.CheckInDate <= to);
            // Chỉ bản _WH bật bộ lọc này; và đúng nguồn thì nó CHỈ loại NULL (phép `or` làm rỗng vẫn lọt).
            if (wh) qy = qy.Where(x => x.ReceptionFNo != null);

            var ros = await qy.Select(x => new { x.Vin, x.CusName, x.CheckInDate }).ToListAsync();
            var rows = ros.GroupBy(x => x.Vin!).Select(g =>
            {
                var dates = g.Select(x => x.CheckInDate!.Value.Date).OrderBy(d => d).ToList();
                double avgGap = 0;
                if (dates.Count >= 2)
                {
                    double sum = 0;
                    for (int i = 1; i < dates.Count; i++) sum += (dates[i] - dates[i - 1]).TotalDays;
                    avgGap = Math.Round(sum / (dates.Count - 1), 1);
                }
                return new { vin = g.Key, cusName = g.Select(x => x.CusName).FirstOrDefault(x => x != null),
                    visits = dates.Count, firstVisit = dates.First().ToString("yyyy-MM-dd"), lastVisit = dates.Last().ToString("yyyy-MM-dd"), avgGapDays = avgGap };
            }).Where(r => r.visits >= minV).OrderByDescending(r => r.visits).ThenBy(r => r.avgGapDays).ToList();
            return Results.Ok(new
            {
                minVisits = minV, count = rows.Count,
                avgVisits = rows.Count > 0 ? Math.Round(rows.Average(r => (double)r.visits), 1) : 0,
                rows,
                scope = wh ? "wh" : "main",
                dealerFilter = codes,
                receptionFilterApplied = wh,
                filterDivergenceNote = "Bộ lọc `ReceptionFNo` bị COMMENT ở bản thường nhưng ĐANG CHẠY ở bản _WH "
                    + "⇒ hai báo cáo cùng tên trả tập dòng khác nhau.",
                brokenConditionNote = "Nguồn viết `(x is not null or x <> '')` — dùng `or` nên chuỗi RỖNG vẫn lọt; "
                    + "chỉ NULL bị loại. Giữ nguyên 1:1, không tự sửa thành `and`.",
                threeDatabasesNote = "Nguồn: bản này chạy trên DB ĐẠI LÝ, Rpt_Correct_Repair_Rate chạy trên Main, "
                    + "cả hai bản _WH chạy trên WH. MiniHTC một CSDL nên không tái hiện được.",
                commonCenterNameLieNote = "Placeholder @strDBName_CommonCenter được gán bằng _strConfig_DBName_Main "
                    + "— tên nói CommonCenter nhưng giá trị là DB Main.",
            });
        }).RequireAuthorization();


        // ===== Wave 2 — `Rpt_Vehicle_Service_Frequency_WH` (LIVE, `BizCarSv.Service.Report.cs:6852-7084`, WS `HTCWSCarSv/WSCarSv.asmx.cs:32835`, WinForm `FrmRpt_Vehicle_Service_Frequency.cs:190`) =====
        // Khác với `/api/report/vehicle-frequency` cũ (tổng hợp đơn giản theo VIN), hàm nguồn trả ĐÚNG 3 bảng:
        //   K1 `Rpt_Summary` (`TotalRO`, `TotalCar`, `ServiceFrequencyRate` = TotalRO / TotalCar làm tròn 2 số — Frm:228)
        //   K2 `Rpt_Vehicle_Service_Frequency` (`DealerCode`, `PlateNo`, `FrameNo`, `CusName`, `CheckInCount`, `having count >= 2`, `order by DealerCode asc`)
        //   K3 `Rpt_Vehicle_Service_FrequencyDtl` (`DealerCode`, `'BG-' + RONo`, `CusName`, `PlateNo`, `FrameNo`, `ModelName`, `Km`, `Creator`, `CheckInDate`, `ActualDeliveryDate`, `CusRequest`)
        // Chỉ tính `Ser_RO.Status = 'FNS'`, inner join `Ser_Car`, left join `Ser_MST_Model`.
        app.MapGet("/api/report/vehicle-frequency-wh", async (AppDbContext db, ITenantContext t,
            string? dealers, DateTime? from, DateTime? to, int? minVisits) =>
        {
            var dealerList = (dealers ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            if (dealerList.Count == 0)
                return Results.BadRequest(new { error = "Phải chọn đại lý (strDealerCodeConditionList).", code = "ErrCarSv.Rpt_Vehicle_Service_Frequency_WH_InvalidDealerCodeConditionList" });
            if (from is null && to is null)
                return Results.BadRequest(new { error = "Phải nhập khoảng ngày CheckInDate (strCheckInDateConditionList).", code = "ErrCarSv.Rpt_Vehicle_Service_Frequency_WH_InvalidCheckInDateConditionList" });
            if (from is not null && to is not null && from > to)
                return Results.BadRequest(new { error = "Thời gian xem báo cáo không hợp lệ (from > to).", code = "ErrCarSv.Rpt_Vehicle_Service_Frequency_WH_InvalidCheckInDateConditionList" });

            var toEff = to.HasValue && to.Value.TimeOfDay == TimeSpan.Zero ? to.Value.Date.AddDays(1).AddSeconds(-1) : to;
            var minV = minVisits is > 0 ? minVisits.Value : 2;

            var roQ = db.RepairOrders.Where(r => r.OrgId == t.OrgId && r.Status == "FNS"
                && r.DealerCode != null && dealerList.Contains(r.DealerCode.ToUpper()) && r.CheckInDate.HasValue);
            if (from is not null) roQ = roQ.Where(r => r.CheckInDate >= from);
            if (toEff is not null) roQ = roQ.Where(r => r.CheckInDate <= toEff);
            var ros = await roQ.AsNoTracking().ToListAsync();

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var models = await db.ServiceModels.Where(m => m.OrgId == t.OrgId)
                .Select(m => new { m.ModelCode, m.ModelID, m.ModelName }).ToListAsync();

            // #tbl_Ser_RO_PlateNo: inner join Ser_RO + Ser_Car (ưu tiên CarID, dự phòng FrameNo/PlateNo trong MiniHTC).
            var joined = new List<(RepairOrder Ro, ServiceCar Car, string PlateNo)>();
            foreach (var ro in ros)
            {
                ServiceCar? car = null;
                if (!string.IsNullOrWhiteSpace(ro.CarID))
                    car = cars.FirstOrDefault(c => c.Id.ToString() == ro.CarID.Trim());
                if (car is null && !string.IsNullOrWhiteSpace(ro.Vin))
                    car = cars.FirstOrDefault(c => string.Equals(c.FrameNo, ro.Vin.Trim(), StringComparison.OrdinalIgnoreCase));
                if (car is null && !string.IsNullOrWhiteSpace(ro.LicensePlate))
                    car = cars.FirstOrDefault(c => string.Equals(c.PlateNo, ro.LicensePlate.Trim(), StringComparison.OrdinalIgnoreCase));
                if (car is null) continue;
                var plate = (car.PlateNo ?? "").Trim();
                if (plate.Length == 0) continue;
                joined.Add((ro, car, plate));
            }

            var totalRO = ros.Count;
            var totalCar = joined.Select(x => x.PlateNo.ToUpperInvariant()).Distinct().Count();
            var freqRate = totalCar > 0 ? Math.Round((double)totalRO / totalCar, 2) : 0.0;

            // #tbl_Ser_RO_PlateNo_GroupBy: group by PlateNo having count >= 2, chọn top 1 ROID.
            var groups = joined
                .GroupBy(x => x.PlateNo.ToUpperInvariant())
                .Where(g => g.Count() >= minV)
                .Select(g => new { Key = g.Key, CheckInCount = g.Count(), First = g.First() })
                .ToList();
            var qualifiedPlates = new HashSet<string>(groups.Select(g => g.Key));

            // K2: Rpt_Vehicle_Service_Frequency — order by sr.DealerCode asc.
            var frequency = groups
                .OrderBy(g => g.First.Ro.DealerCode, StringComparer.OrdinalIgnoreCase)
                .ThenBy(g => g.First.PlateNo, StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    dealerCode = g.First.Ro.DealerCode,
                    plateNo = g.First.Car.PlateNo,
                    frameNo = g.First.Car.FrameNo,
                    cusName = g.First.Ro.CusName,
                    checkInCount = g.CheckInCount,
                }).ToList();

            // K3: Rpt_Vehicle_Service_FrequencyDtl — left join Ser_MST_Model.
            var details = joined
                .Where(x => qualifiedPlates.Contains(x.PlateNo.ToUpperInvariant()))
                .Select(x =>
                {
                    var mdl = models.FirstOrDefault(m =>
                        (!string.IsNullOrWhiteSpace(x.Car.ModelCode) && (string.Equals(m.ModelCode, x.Car.ModelCode, StringComparison.OrdinalIgnoreCase) || string.Equals(m.ModelID, x.Car.ModelCode, StringComparison.OrdinalIgnoreCase)))
                        || (!string.IsNullOrWhiteSpace(x.Ro.ModelID) && (string.Equals(m.ModelID, x.Ro.ModelID, StringComparison.OrdinalIgnoreCase) || string.Equals(m.ModelCode, x.Ro.ModelID, StringComparison.OrdinalIgnoreCase))));
                    return new
                    {
                        dealerCode = x.Ro.DealerCode,
                        roNo = "BG-" + x.Ro.RONo,
                        cusName = x.Ro.CusName,
                        plateNo = x.Car.PlateNo,
                        frameNo = x.Car.FrameNo,
                        modelName = mdl?.ModelName,
                        km = x.Ro.Km,
                        creator = x.Ro.Creator,
                        checkInDate = x.Ro.CheckInDate,
                        actualDeliveryDate = x.Ro.ActualDeliveryDate,
                        cusRequest = x.Ro.CusRequest,
                    };
                }).ToList();

            return Results.Ok(new
            {
                summary = new { totalRO, totalCar, serviceFrequencyRate = freqRate },
                frequencyCount = frequency.Count,
                frequency,
                detailCount = details.Count,
                details,
                dealers = dealerList,
                from,
                to = toEff,
                minVisits = minV,
                sourceMethod = "Rpt_Vehicle_Service_Frequency_WH (BizCarSv.Service.Report.cs:6852-7084)",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #997 `Rpt_Correct_Repair_Rate`/`_WH` (LIVE, `BizCarSv.Service.Report.cs:6440/6643`) — TỶ LỆ SỬA ĐÚNG NGAY LẦN ĐẦU =====
        // ĐÃ nhắc tên ở ghi chú #376 (cùng khối với `Rpt_Vehicle_Service_Frequency`) NHƯNG CHƯA TỪNG CÓ ENDPOINT —
        // #376 chỉ port `Rpt_Vehicle_Service_Frequency` (đo TẦN SUẤT ra xưởng), một chỉ số HOÀN TOÀN KHÁC với
        // "tỷ lệ sửa đúng ngay lần đầu" (đo RO nào FINISHED rồi PHẢI QUAY LẠI SỬA LẠI qua liên kết `Ser_ReceptionF.
        // BackRepairStatus='1'`) — bị gộp nhầm là "đã port" vì cùng khối ghi chú diff, đúng bẫy #420 mới (route đã
        // có của HÀM KHÁC che khuất hàm THẬT SỰ chưa có, dù cùng đoạn văn nhắc tên).
        // 🔴 Bản thường: `and (sr.ReceptionFNo is not null or sr.ReceptionFNo != '')` BỊ COMMENT (không lọc gì thêm).
        // Bản `_WH`: dòng đó ĐANG CHẠY nhưng dùng `or` nên chuỗi RỖNG vẫn lọt qua (chỉ NULL bị loại) — giữ 1:1,
        // không tự sửa thành `and`. Theo mẫu #376: `scope=wh` bật đúng lọc này, không tạo endpoint thứ hai.
        app.MapGet("/api/report/correct-repair-rate", async (AppDbContext db, ITenantContext t,
            string dealerCodeList, DateTime checkInDateFrom, DateTime? checkInDateTo, string? scope) =>
        {
            var wh = (scope ?? "main").Trim().ToLowerInvariant() == "wh";
            var dealers = (dealerCodeList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();
            if (dealers.Count == 0) return Results.BadRequest(new { error = "Rpt_Correct_Repair_Rate_InvalidDealerCodeConditionList" });
            var toDate = checkInDateTo ?? DateTime.Today;

            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.Status == "Finished"
                && dealers.Contains(x.DealerCode) && x.CheckInDate >= checkInDateFrom && x.CheckInDate <= toDate)
                .AsNoTracking().ToListAsync();
            var receptionFNos = ros.Where(x => x.ReceptionFNo != null).Select(x => x.ReceptionFNo!).Distinct().ToList();
            var receptions = await db.Receptions.Where(x => x.OrgId == t.OrgId && receptionFNos.Contains(x.ReceptionFNo)).AsNoTracking().ToListAsync();
            var backRepairFNos = receptions
                // Nguồn dùng `or` — chỉ NULL bị loại, chuỗi rỗng vẫn lọt (giữ nguyên khi scope=wh).
                .Where(x => x.BackRepairStatus == "1" && (!wh || x.ReceptionFNo != null))
                .Select(x => x.ReceptionFNo).ToHashSet();
            var backRepairRos = ros.Where(x => x.ReceptionFNo != null && backRepairFNos.Contains(x.ReceptionFNo)).ToList();

            var carIds = backRepairRos.Select(x => x.CarID).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var cars = await db.ServiceCars.Where(x => x.OrgId == t.OrgId && carIds.Contains(x.CarID)).AsNoTracking().ToListAsync();
            var modelIds = cars.Select(x => x.ModelCode).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var models = await db.ServiceModels.Where(x => x.OrgId == t.OrgId && modelIds.Contains(x.ModelCode)).AsNoTracking().ToListAsync();

            var detail = backRepairRos.Select(r =>
            {
                var car = cars.FirstOrDefault(c => c.CarID == r.CarID);
                var model = car?.ModelCode is null ? null : models.FirstOrDefault(m => m.ModelCode == car.ModelCode);
                return new
                {
                    r.DealerCode, roNo = "BG-" + r.RONo, r.CusName, plateNo = car?.PlateNo, frameNo = car?.FrameNo,
                    modelName = model?.ModelName, r.Km, r.Creator, r.CheckInDate, r.ActualDeliveryDate, r.CusRequest,
                };
            }).ToList();

            return Results.Ok(new
            {
                totalRO = ros.Count, totalROBackRepair = backRepairRos.Count,
                rate = ros.Count == 0 ? 0 : Math.Round((double)backRepairRos.Count / ros.Count * 100, 2),
                detail, scope = wh ? "wh" : "main",
                onlyExistsOnMachine150_997 = "#997: Rpt_Correct_Repair_Rate/_WH — BizCarSv.Service.Report.cs:6440/6643",
                distinctFromVehicleFrequency = "KHAC HOAN TOAN #376 (Rpt_Vehicle_Service_Frequency — do TAN SUAT ra xuong): ham nay do RO FINISHED roi PHAI QUAY LAI SUA LAI (Ser_ReceptionF.BackRepairStatus=1), tung bi tuong da port vi cung khoi ghi chu #376 nhac ten — CHUA TUNG co endpoint truoc #997.",
                brokenOrConditionKeptAsIs = "Nguon viet (ReceptionFNo is not null or ReceptionFNo != '') — dung 'or' nen chuoi RONG van lot qua, chi NULL bi loai; giu 1:1 khi scope=wh, khong tu sua thanh 'and'.",
            });
        }).RequireAuthorization();


        // ===== 🔴 #311 KHẢ NĂNG CUNG ỨNG PHỤ TÙNG — viết lại theo nguồn `Rpt_AbilitySupplyParts` =====
        // Nguồn: `BizCarSv.Inventory.Report.cs:8303` (LIVE). 🆕 Đến được nhờ rà **17 hit "lệch trục"** của sweep
        //   `top 1` (#308/#310): ba cặp `select f.StockOutID/StockOutTime … order by f.StockOutNo asc` nằm trong
        //   báo cáo này.
        //
        // ⚠️ Bản cũ ở đây là **HÀNG TỰ CHẾ**: gom `ServicePartOO` theo mã PT rồi chia ra %,. Nguồn KHÔNG làm vậy —
        //   nó đi từ **LỆNH SỬA CHỮA** → lệnh xuất kho → **bảng nối** (#294) → phiếu xuất, rồi tính đáp ứng.
        //
        // 🔴 BỐN điểm nguồn mà bản tự chế sai hẳn:
        //  1. **Lọc RO là BLACKLIST, không phải whitelist.** Nguồn: `t.Status NOT IN (Wait4Part, HasPart,
        //     NotResponding, RejectRO)` ⇒ **LOẠI** bốn trạng thái đó, giữ mọi trạng thái còn lại (kể cả mã lạ).
        //     Đọc lướt rất dễ hiểu ngược thành "chỉ lấy bốn trạng thái này".
        //  2. **Kỳ báo cáo theo THÁNG** (`strPeriodMonth`) lọc trên `CreatedDate` của LỆNH, từ ngày đầu đến ngày
        //     cuối tháng — không phải khoảng ngày tuỳ ý.
        //  3. **Phiếu xuất đại diện = phiếu ĐẦU TIÊN theo SỐ**, không phải mới nhất:
        //     `select top 1 f.StockOutID … where f.Status = '3' order by f.StockOutNo **asc**`.
        //     ⚠️ `StockOutNo` là **CHUỖI** ⇒ sắp tăng dần theo chuỗi, chỉ đúng thứ tự thời gian nếu cách đánh số
        //       giữ được thứ tự từ điển. Đây là giả định của nguồn, giữ nguyên và ghi lại.
        //     ⚠️ Nguồn viết **HAI subquery giống hệt** (một lấy `StockOutID`, một lấy `StockOutTime`) cùng `order by`
        //       ⇒ hai giá trị chắc chắn cùng một dòng. Port lấy một lần rồi tách ra.
        //  4. **Tỉ lệ đáp ứng là CHUỖI "đã/cần"**, KHÔNG phải phần trăm: `CONCAT(ResponseQuantityTotal, '/',
        //     RequestQuantityTotal)`. Có **HAI** tỉ lệ khác nhau: theo **mã phụ tùng** và theo **LỆNH**.
        //     Bản cũ trả `fillRate` % ⇒ khác hẳn con số người dùng quen đọc.
        //
        // 📌 Đã kiểm và KHÔNG phải lỗi: `f.Status = '@strStatusFinish'` trông giống bẫy **[BAKE-PARAM-MIX]**
        //   (nháy bao quanh tham số), nhưng `@strStatusFinish` được **bake** bằng `StringUtils.Replace` với
        //   `TConst.Ser_Inv_StockOut.Finished` = `"3"` (`:8779`) ⇒ thành `'3'`, hợp lệ.
        //
        // 📌 NỢ ĐÃ KHAI: nguồn còn tham số `strRespondType` và bảng `…NotResponse` (chi tiết PT **không** đáp ứng,
        //   có nhánh `case when h.ResponseQuantity is null then t.NotResponseQuantity else h.NotResponseQuantity`).
        //   Port lượt này làm **hai tỉ lệ + danh sách đáp ứng/không đáp ứng theo mã PT**; nhánh RespondType chưa làm.
        //
        // ===== 🔴🔴 #686 ĐỌC BẢN KHO `Rpt_AbilitySupplyParts_WH` — BỔ SUNG BỐN ĐIỂM #311 CHƯA GHI =====
        // Vỏ bọc `Inventory.Report.cs:8823-8938` (md5 `9b3bacbc`) → thân thật **`Rpt_AbilitySupplyParts_WH**X**`**
        // (`:8939-9341`, md5 `6e6c67d0`) — **cả hai KHỚP** máy 150. WS `WSCarSv.asmx.cs:38362` gọi vỏ bọc.
        // ⚪ **BẢN KHO KHÔNG THÊM GÌ**: diff thân `…PartsX` (`:8420-8822`, md5 `cc1df9a4`) ↔ `…Parts_WHX` sau khi
        //   **chuẩn hoá khoảng trắng** (phương pháp #671) ra **0 dòng khác** trên **289 dòng** — hai md5 thô khác nhau
        //   **hoàn toàn do khoảng trắng**. Kết luận "tương đương" ở đây có bằng chứng dứt khoát.
        //
        // 🔴🔴🔴 **LỌC LOẠI PHỤ TÙNG BẰNG TÊN TIẾNG VIỆT HARDCODE TRONG C#**:
        //     SQL: `and j.TypeName in (N'@strTypeNamePTTT', N'@strTypeNamePTDB')`
        //     C# : `strTypeNamePTTT = "Phụ tùng thông thường"` · `strTypeNamePTDB = "Phụ tùng đặc biệt (động cơ, lốc máy)"`
        //   ⇒ Báo cáo lọc theo **TÊN** trong danh mục `Ser_MST_PartType`, **không** theo mã. Sửa một chữ, thêm một dấu
        //     cách, hay đổi cách viết dấu ngoặc trong danh mục ⇒ **báo cáo trả 0 dòng**, không lỗi, không cảnh báo.
        //     Và hai chuỗi đó nằm **trong mã nguồn**, muốn đổi phải build lại.
        // 🔴🔴 **BỐN CÂU `select null tbl_…, * from …` LÀ BỐN RESULT SET THẬT** (được đặt tên ở `nIdxTable++`):
        //   `Rpt_AbilitySupplyPartsResponse` · `…NotResponse` · `…_ResponseRateByPartCode` · `…_ResponseRateByRO`.
        //   Mỗi bảng có **cột đầu tên `tbl_…` giá trị luôn NULL** — vốn là dấu phân cách khi debug, nay là **hợp đồng
        //   API cố định ở cả bốn bảng**. ⚠️ Khác #681 (ở đó các câu tương tự **bị comment**, chỉ câu cuối còn sống).
        // 🔴 **`'' StockOutTime` và `null ResponseQuantity`** ở `#tbl_…NotResponse_Temp2` rồi ghép với `Temp1`
        //   (cột `StockOutTime` kiểu **datetime**) ⇒ `''` bị ép thành **`1900-01-01`**. Cùng họ guard-chết #685/#407:
        //   dùng `''` thay cho NULL làm mọi `isnull` phía sau **vô tác dụng**.
        // ⚪ **DƯƠNG TÍNH — hàm này THAM SỐ HOÁ ĐÚNG** (giống #681, cùng file `Inventory.Report.cs`):
        //   `@strDealerCode` · `@strPartCode` · `@strVieName` · `@strFirstPeriodMonth` · `@strLastPeriodMonth` đi qua
        //   `_dbWH.ExecQuery(sql, "@x", val …)` thành **SqlParameter thật**; chỉ các **hằng** (`@strStatus1..4` = `W4P`,
        //   `HPA`, `NORE`, `REJ` · `@strStatusFinish` = `"3"` · hai `@strTypeName…`) mới `Replace` — và **đều được bọc
        //   nháy trong SQL** ⇒ hợp lệ. ⇒ Hai hàm đã đọc trong file này **đều không có bề mặt tiêm SQL**.
        // ⚪ **ÂM TÍNH — `inner join Ser_Car h on t.CarID = h.CarID` KHÔNG kèm `and t.CusID = h.CusID`**
        //   ⇒ **không** thuộc lớp mất-dòng 102-site của #673. Kiểm rồi mới ghi.
        // 📌 Hằng `TConst.RespondType`: `Yes = "**Response**"` · `No = "**NotResponse**"` — là **chuỗi**, không phải
        //   `1`/`0`; nhánh `else` của `StringEqualIgnoreCase(strRespondType, Yes)` trả bảng `…NotResponse`
        //   ⇒ **mọi giá trị lạ đều rơi vào "không đáp ứng"**, kể cả chuỗi rỗng.
        // ===== 🔴🔴🔴 #756 `Rpt_AbilitySupplyParts_Save_AutoDealer` — JOB CHỤP SỐ LIỆU KHẢ NĂNG CUNG ỨNG =====
        // Vỏ bọc `BizCarSv.Inventory.Report.cs:9342-9510` → thân thật **`…_Save_AutoDealerX`** (`:9814-10070`
        // md5 `c5876890`, 240 dòng active). BƯỚC 3B: md5 file = `a2533ff4…` — **giống hệt máy 150**.
        // #311/#686 đã port phần ĐỌC (`/api/report/part-supply-ability`) ⇒ vòng này là đường GHI (chụp snapshot).
        //
        // 🔴🔴🔴 **CHÈN MÀ KHÔNG XOÁ KỲ CŨ ⇒ CHẠY LẠI JOB LÀ SỐ LIỆU NHÂN ĐÔI**
        //   Toàn bộ phần ghi của hàm X là **một** câu `insert into Rpt_AbilitySupplyParts (…17 cột…) select … from
        //   #input_Rpt_AbilitySupplyParts t`. Đếm trọn hàm: `grep -c "delete"` = **0**.
        //   `Rpt_AbilitySupplyParts` là bảng **chụp theo tháng** (`MonthReport`), nên chạy lại job cho **cùng một tháng**
        //   — vì lỗi mạng, vì chạy tay để kiểm tra, vì lịch trùng — sẽ **cộng dồn thêm một bộ dòng nữa**. Báo cáo đọc ra
        //   gấp đôi (hoặc gấp N) mà **không có dấu hiệu nào** để phân biệt: các dòng giống hệt nhau, không có cột lần chạy.
        //   ⇒ Đây là loại lỗi mà **§12 không bắt được** (đúng cột, đúng kiểu, chỉ sai **số dòng**).
        //
        // ⚪⚪ **HAI KIỂM TRA ÂM TÍNH — CẢ HAI ĐỀU SUÝT THÀNH BÁO CÁO SAI CỦA TÔI**:
        //   (1) **`_dbAction` KHÔNG phải CSDL thứ tư.** Đọc hàm X thấy `_dbAction.ExecQuery(strSqlExec)` bên cạnh
        //       `_dbMain` và `_dbWH` ⇒ phản xạ đầu tiên là "phát hiện handle thứ tư, #733 thiếu". Nhưng `grep -rnE
        //       "IEzDAL[^/]*_dbAction"` cho thấy nó là **TÊN THAM SỐ** của các hàm `…X` (`, TDAL.IEzDAL _dbAction`),
        //       và lời gọi ở vỏ bọc truyền vào chính **`_dbDealer`**. ⇒ Vẫn đúng **ba** CSDL như #733 đã chốt.
        //       📌 Đây là lần thứ ba một cái tên `_db…` lạ suýt làm tôi công bố thêm CSDL (sau `_dbWH_Sys` và `_dbCarSv`
        //       ở #728/#732, đều đã phải rút lại ở #733). Luật: thấy `_db<tên lạ>` ⇒ **grep khai báo trước**, đừng đếm.
        //   (2) **Ba lần `ExecQuery` cùng một câu KHÔNG gây chèn trùng ở WS Main.** Thứ tự thật:
        //       `_dbMain.ExecQuery(strSqlExec);` · `_dbWH.ExecQuery(strSqlExec);` · rồi **`if (!bIsWSMain) { _dbAction.ExecQuery(…) }`**
        //       ⇒ đúng khuôn `bIsWSMain` mà tôi đã đính chính ở #748: ở WS Main `_dbDealer ≡ _dbMain` nên **phải bỏ qua**
        //       lần ghi thứ ba, và nguồn **có** bỏ qua. Mẫu đúng, không phải bug.
        //
        // 🔴🔴 **REGION TÊN `// Call All Dealer:` NHƯNG CHỈ LẤY ĐÚNG MỘT ĐẠI LÝ**
        //     `select t.DealerCode from Mst_Dealer t where (1=1) … **and t.DealerCode = @strDealerCode**`
        //   Tên region hứa "gọi cho mọi đại lý"; câu lệnh lọc **một** mã, và WS (`WSCarSv.asmx.cs:38516`) cũng truyền
        //   `strDealerCode` từ ngoài vào. ⇒ Hàm `_Auto**Dealer**` này **không tự quét đại lý**; ai đó tin cái tên region
        //   mà lên lịch chạy một lần/tháng sẽ chỉ chụp được **một** đại lý. (Họ #751: tên nói dối về việc hàm làm.)
        // 🔴 **MÃ ĐẠI LÝ TEST ĐÓNG CỨNG TRONG SQL SẢN XUẤT**: `and t.DealerCode not in ('**VN101**') -- Đại lý idocNet Test`
        //   — nguyên văn cả comment tiếng Việt. Thêm/bớt đại lý test phải sửa mã nguồn và build lại.
        //   Hai điều kiện còn lại (`FlagActive = '1'`, `FlagDealerHTC = '1'`) thì nằm ở dữ liệu — không nhất quán.
        // 🔴 **BIẾN CHẾT + TỪ VỰNG LẠ**: `string strListShellCode = _strConfig_ListShellCode;` — `grep -n` trong trọn hàm
        //   cho **đúng một** lần xuất hiện (chính dòng khai báo) ⇒ gán rồi **không ai dùng**. "ShellCode" (mã vỏ xe)
        //   không liên quan gì tới phần còn lại của hàm ⇒ dấu vân tay khối chép từ báo cáo khác (họ #744/#745/#754).
        // 📌 Mini: `POST /api/report/part-supply-ability/snapshot` — **xoá kỳ cũ trước khi chèn** (khác nguồn CÓ CHỦ Ý)
        //   và trả về số dòng đã xoá để thấy rõ nguồn sẽ nhân đôi ở đúng chỗ nào.
        app.MapPost("/api/report/part-supply-ability/snapshot", async (RptAbilitySupplySnapshotDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var dealer = dto.DealerCode;
            var monthReport = dto.MonthReport;
            if (string.IsNullOrWhiteSpace(dealer)) return Results.BadRequest(new { error = "Cần mã đại lý." });
            if (string.IsNullOrWhiteSpace(monthReport)) return Results.BadRequest(new { error = "Cần kỳ báo cáo (yyyy-MM)." });
            var dl = dealer!.Trim().ToUpperInvariant();
            var mr = monthReport!.Trim();
            // Nguồn lọc đại lý: FlagActive = 1, FlagDealerHTC = 1, và loại cứng "VN101".
            var dlr = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dl);
            if (dlr is null) return Results.NotFound(new { dealer = dl });
            if (dl == "VN101") return Results.BadRequest(new { error = "Đại lý test bị loại ở nguồn.", hardcodedInSourceSql = true });
            // #1492 §12 — bảng chụp `Rpt_AbilitySupplyParts` đã được mô hình hoá (entity + Seeder).
            // Nguồn: MỘT câu `insert into Rpt_AbilitySupplyParts (17 cột) select … from #input_Rpt_AbilitySupplyParts`,
            //   `grep -c "delete"` = 0 ⇒ chạy lại job cùng MonthReport là CỘNG DỒN. Mini port XOÁ-TRƯỚC-CHÈN
            //   (khác nguồn CÓ CHỦ Ý) và trả số dòng đã xoá để thấy rõ nguồn sẽ nhân đôi ở đúng chỗ nào.
            var oldRows = await db.RptAbilitySupplyParts
                .Where(x => x.OrgId == t.OrgId && x.DealerCode == dl && x.MonthReport == mr).ToListAsync();
            var deleted = oldRows.Count;
            if (deleted > 0) { db.RptAbilitySupplyParts.RemoveRange(oldRows); }
            var now = DateTime.Now;
            var who = (partnerUserCode ?? "system").Trim();
            var incoming = dto.Rows ?? new List<RptAbilitySupplyRowDto>();
            foreach (var r in incoming)
            {
                db.RptAbilitySupplyParts.Add(new RptAbilitySupplyPart
                {
                    OrgId = t.OrgId, DealerCode = dl, MonthReport = mr,
                    ROID = r.ROID, RONo = r.RONo, PlateNo = r.PlateNo, PartID = r.PartID, PartCode = r.PartCode,
                    VieName = r.VieName, Unit = r.Unit,
                    RequestQuantity = r.RequestQuantity, ResponseQuantity = r.ResponseQuantity, NotResponseQuantity = r.NotResponseQuantity,
                    StockOutTime = r.StockOutTime, CreateDTime = r.CreateDTime ?? now, CreateBy = r.CreateBy ?? who,
                    LogLUDTime = now, LogLUBy = who,
                });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                dealer = dl, monthReport = mr, deleted, inserted = incoming.Count,
                sourceInsertsWithoutDelete = "nguon: 1 cau insert into Rpt_AbilitySupplyParts, grep delete = 0 => chay lai job cung MonthReport la CONG DON, khong co cot lan chay de phan biet",
                sourceRegionSaysAllDealerButFiltersOne = "region // Call All Dealer nhung SQL co and t.DealerCode = @strDealerCode, va WS cung truyen tu ngoai vao",
                sourceHardcodesTestDealer = "and t.DealerCode not in (VN101) -- Dai ly idocNet Test: ma dai ly test dong cung trong SQL san xuat",
                sourceHasDeadVariable = "string strListShellCode = _strConfig_ListShellCode; xuat hien dung 1 lan (chinh dong khai bao) => bien chet, tu vung la",
                sourceSkipsDealerWriteAtMain = "if (!bIsWSMain) moi ghi handle thu ba => KHONG chen trung o WS Main (mau DUNG, xem #748)",
            });
        }).RequireAuthorization();

        app.MapGet("/api/report/part-supply-ability", async (AppDbContext db, ITenantContext t,
            string? periodMonth, string? dealer, string? partCode, string? respondType) =>
        {
            // Kỳ: mặc định tháng hiện tại. Nguồn lọc CreatedDate của LỆNH trong [đầu tháng, cuối tháng].
            var baseMonth = DateTime.TryParse((periodMonth ?? "") + "-01", out var pm) ? pm : new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
            var monthFrom = new DateTime(baseMonth.Year, baseMonth.Month, 1);
            var monthTo = monthFrom.AddMonths(1);
            var periodStr = monthFrom.ToString("yyyy-MM");
            var dl = !string.IsNullOrWhiteSpace(dealer) ? dealer!.Trim().ToUpperInvariant() : null;
            var pc = !string.IsNullOrWhiteSpace(partCode) ? partCode!.Trim().ToUpperInvariant() : null;

            // 1. Kiểm tra dữ liệu chụp RptAbilitySupplyParts trước (nếu có)
            var snapQuery = db.RptAbilitySupplyParts.Where(x => x.OrgId == t.OrgId && x.MonthReport == periodStr);
            if (dl != null) snapQuery = snapQuery.Where(x => x.DealerCode == dl);
            if (pc != null) snapQuery = snapQuery.Where(x => x.PartCode == pc);
            var snapshots = await snapQuery.AsNoTracking().ToListAsync();

            List<dynamic> byPart;
            int roQuantity;
            int roResponded;

            if (snapshots.Count > 0)
            {
                // Tính toán từ dữ liệu snapshot đã chốt
                var partGroups = snapshots.GroupBy(s => s.PartCode ?? "")
                    .Select(g =>
                    {
                        var req = g.Sum(x => x.RequestQuantity ?? 0m);
                        var resp = g.Sum(x => x.ResponseQuantity ?? 0m);
                        var notResp = g.Sum(x => x.NotResponseQuantity ?? 0m);
                        return (dynamic)new
                        {
                            partCode = g.Key,
                            requestQuantity = req,
                            responseQuantity = resp,
                            notResponseQuantity = notResp,
                            responseRateByPartCode = resp.ToString("0.##") + "/" + req.ToString("0.##"),
                            responded = notResp == 0m && req > 0m
                        };
                    }).OrderBy(x => x.partCode).ToList<dynamic>();
                byPart = partGroups;

                roQuantity = snapshots.Select(s => s.RONo).Where(r => !string.IsNullOrEmpty(r)).Distinct().Count();
                roResponded = snapshots.Where(s => (s.ResponseQuantity ?? 0m) > 0m).Select(s => s.RONo).Where(r => !string.IsNullOrEmpty(r)).Distinct().Count();
            }
            else
            {
                // 1. LỆNH trong kỳ — BLACKLIST bốn trạng thái (đúng nguồn: NOT IN).
                var excluded = new[] { "Wait4Part", "HasPart", "NotResponding", "Rejected" };
                var roQuery = db.RepairOrders.Where(r => r.OrgId == t.OrgId
                    && r.CreatedAt >= monthFrom && r.CreatedAt < monthTo
                    && !excluded.Contains(r.Status));
                if (dl != null) roQuery = roQuery.Where(r => r.DealerCode == dl);
                var ros = await roQuery.Select(r => new { r.Id, r.RONo }).ToListAsync();
                var roIds = ros.Select(x => x.Id).ToList();
                var roNos = ros.Select(x => x.RONo).ToList();

                // 2. Lệnh xuất kho của các lệnh đó → bảng nối (#294) → phiếu xuất ĐÃ KẾT THÚC ("3").
                var orders = await db.SerStockOutOrders
                    .Where(o => o.OrgId == t.OrgId && o.RONo != null && roNos.Contains(o.RONo))
                    .Select(o => new { o.Id, o.RONo }).ToListAsync();
                var orderIds = orders.Select(o => o.Id).ToList();

                var links = await (from lk in db.SerStockOutOrderStockOuts
                                   join so in db.PartStockOuts on lk.StockOutId equals so.Id
                                   where lk.OrgId == t.OrgId && so.OrgId == t.OrgId
                                         && orderIds.Contains(lk.StockOutOrderId)
                                         && so.Status == "3"                       // TConst.Ser_Inv_StockOut.Finished
                                   select new { lk.StockOutOrderId, so.Id, so.StockOutNo, so.StockOutDate, so.StockOutDateTime })
                                  .AsNoTracking().ToListAsync();
                // Phiếu ĐẠI DIỆN của mỗi lệnh xuất: ĐẦU TIÊN theo SỐ (chuỗi) tăng dần — đúng nguồn.
                var firstByOrder = links.GroupBy(x => x.StockOutOrderId)
                    .ToDictionary(g => g.Key, g => g.OrderBy(x => x.StockOutNo, StringComparer.Ordinal).First());

                // 3. Dòng phụ tùng: cần (theo lệnh xuất) vs đã xuất (theo phiếu đại diện).
                var needLines = await db.SerStockOutOrderLines
                    .Where(l => l.OrgId == t.OrgId && orderIds.Contains(l.OrderId)).AsNoTracking().ToListAsync();
                var doneStockOutIds = firstByOrder.Values.Select(v => v.Id).ToList();
                var doneLines = await db.PartStockOutLines
                    .Where(l => l.OrgId == t.OrgId && doneStockOutIds.Contains(l.StockOutId)).AsNoTracking().ToListAsync();

                if (pc != null)
                {
                    needLines = needLines.Where(l => l.PartCode == pc).ToList();
                    doneLines = doneLines.Where(l => l.PartCode == pc).ToList();
                }

                var needByPart = needLines.GroupBy(l => l.PartCode).ToDictionary(g => g.Key, g => g.Sum(x => x.OrderQuantity));
                // PartStockOutLine dung cot Quantity (khac SerStockOutOrderLine dung OrderQuantity).
                var doneByPart = doneLines.GroupBy(l => l.PartCode).ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));

                byPart = needByPart.Keys.Union(doneByPart.Keys).OrderBy(k => k).Select(part =>
                {
                    var need = needByPart.TryGetValue(part, out var n) ? n : 0m;
                    var done = doneByPart.TryGetValue(part, out var d) ? d : 0m;
                    var notResp = need - done > 0 ? need - done : 0m;
                    return (dynamic)new
                    {
                        partCode = part,
                        requestQuantity = need,
                        responseQuantity = done,
                        notResponseQuantity = notResp,
                        // ⚠️ CHUỖI "đã/cần" đúng nguồn, KHÔNG phải phần trăm.
                        responseRateByPartCode = done.ToString("0.##") + "/" + need.ToString("0.##"),
                        responded = notResp == 0m && need > 0m
                    };
                }).ToList<dynamic>();

                // 4. Tỉ lệ theo LỆNH: số lệnh có phiếu xuất đã kết thúc / tổng số lệnh trong kỳ.
                var respondedOrderIds = firstByOrder.Keys.ToHashSet();
                roResponded = orders.Where(o => respondedOrderIds.Contains(o.Id)).Select(o => o.RONo).Distinct().Count();
                roQuantity = ros.Count;
            }

            var totalReq = byPart.Sum(x => (decimal)x.requestQuantity);
            var totalResp = byPart.Sum(x => (decimal)x.responseQuantity);
            var rateByPart = totalResp.ToString("0.##") + "/" + totalReq.ToString("0.##");

            // Lọc theo RespondType nguồn ("1" = Đáp ứng, "0" = Không đáp ứng)
            var respList = byPart.Where(x => (decimal)x.notResponseQuantity == 0m && (decimal)x.requestQuantity > 0m).ToList();
            var notRespList = byPart.Where(x => (decimal)x.notResponseQuantity > 0m).ToList();

            IEnumerable<dynamic> filteredRows = byPart;
            if (respondType == "1" || respondType?.ToLowerInvariant() == "true")
            {
                filteredRows = respList;
            }
            else if (respondType == "0" || respondType?.ToLowerInvariant() == "false")
            {
                filteredRows = notRespList;
            }

            return Results.Ok(new
            {
                periodMonth = periodStr,
                dealer = dl,
                respondType,
                roQuantity,
                roResponseQuantity = roResponded,
                responseRateByRO = roResponded + "/" + roQuantity,
                requestQuantityTotal = totalReq,
                responseQuantityTotal = totalResp,
                responseRateByPartCode = rateByPart,
                count = filteredRows.Count(),
                responded = respList,
                notResponded = notRespList,
                rows = filteredRows,
                note = "Tỉ lệ là CHUỖI \"đã/cần\" đúng nguồn, KHÔNG phải %. Lọc lệnh là BLACKLIST (loại "
                     + "Wait4Part/HasPart/NotResponding/Rejected). Phiếu xuất đại diện = ĐẦU TIÊN theo SỐ (chuỗi) tăng dần.",
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo BizCarSv.Inventory.Report.cs:7965-8051 (Rpt_AbilitySupplyParts) — tham số respondType ('1' đáp ứng, '0' không đáp ứng) và cấu trúc NotResponseQuantity hai tầng (thiếu một phần + chưa có phiếu xuất)."
            });
        }).RequireAuthorization();


        // #311 Bản CŨ (tự chế, gom ServicePartOO theo mã PT rồi ra %). GIỮ ở route riêng để không vỡ client đang
        //   dùng, nhưng KHÔNG còn là "port 1:1" — con số khác hẳn nguồn.
        app.MapGet("/api/report/part-supply-ability-legacy", async (AppDbContext db, ITenantContext t) =>
        {
            // #383 đọc BẢN CHUẨN Ser_Part_OO (PartBackorder): cần = SoLuongNo, đã giao = SoLuongTra, còn mở = SoLuongTra < SoLuongNo.
            var agg = (await db.PartBackorders.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.PartCode, x.SoLuongNo, x.SoLuongTra }).ToListAsync())
                .GroupBy(x => x.PartCode)
                .Select(g => new { partCode = g.Key, needed = g.Sum(x => x.SoLuongNo), fulfilled = g.Sum(x => x.SoLuongTra), orders = g.Count(), openOrders = g.Count(x => x.SoLuongTra < x.SoLuongNo) })
                .ToList();
            var rows = agg.Select(a => new { a.partCode, a.needed, a.fulfilled, backorder = a.needed - a.fulfilled, a.orders, a.openOrders,
                    fillRate = a.needed > 0 ? Math.Round(a.fulfilled / a.needed * 100, 1) : 100m })
                .OrderBy(r => r.fillRate).ThenByDescending(r => r.backorder).ToList();
            var totNeed = rows.Sum(r => r.needed); var totFill = rows.Sum(r => r.fulfilled);
            return Results.Ok(new { count = rows.Count, totalNeeded = totNeed, totalFulfilled = totFill,
                overallFillRate = totNeed > 0 ? Math.Round(totFill / totNeed * 100, 1) : 100m, rows });
        }).RequireAuthorization();


        // ===== Khách lâu không quay lại (report tái-dùng RepairOrder — port 1:1 FrmReportCustomerNotBack, TCMotor) =====
        // Xe/khách có lần vào xưởng gần nhất cách đây > N tháng (mặc định 6) — cần chăm sóc kéo về.
        app.MapGet("/api/report/customer-notback", async (AppDbContext db, ITenantContext t, int? months) =>
        {
            var n = months is > 0 and <= 60 ? months.Value : 6;
            var cutoff = DateTime.Today.AddMonths(-n);
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.CheckInDate.HasValue)
                .Select(x => new { x.Vin, x.CusName, x.LicensePlate, x.CheckInDate }).ToListAsync();
            var rows = ros.GroupBy(x => new { vin = x.Vin ?? "", cus = x.CusName ?? "", plate = x.LicensePlate ?? "" })
                .Select(g => new { g.Key.vin, cusName = g.Key.cus, plateNo = g.Key.plate, visits = g.Count(), lastVisit = g.Max(x => x.CheckInDate!.Value) })
                .Where(r => r.lastVisit < cutoff)
                .OrderBy(r => r.lastVisit)
                .Select(r => new { r.vin, r.cusName, r.plateNo, r.visits, lastVisit = r.lastVisit.ToString("yyyy-MM-dd"), daysSince = (int)(DateTime.Today - r.lastVisit.Date).TotalDays })
                .ToList();
            return Results.Ok(new { months = n, count = rows.Count, rows });
        }).RequireAuthorization();


        // ===== Phụ tùng luân chuyển chậm (report tái-dùng ServicePart + ServiceStockOut — port 1:1 FrmRpt_SlowRotationParts, TCMotor) =====
        //
        // ===== 🔴🔴 #681 ĐỌC NGUỒN THẬT `Rpt_SlowRotationParts_WH` — PORT CŨ ĐOÁN SAI HÌNH DẠNG =====
        // Vỏ bọc `Inventory.Report.cs:10361-10482` (md5 `04ab2e11`) → thân thật **`Rpt_SlowRotationParts_WH**X**`**
        // (`:10483-10651`, md5 `5b74b6ed`) — **cả hai KHỚP** máy 150. WS `WSCarSv.asmx.cs:38442` gọi vỏ bọc.
        // ⚠️ **LỖI PHƯƠNG PHÁP CỦA TÔI, ĐÃ SỬA**: các lượt trước tôi cắt vùng hàm bằng `awk /public DataSet /`.
        //   Thân thật ở đây khai `**private void** …WHX(` ⇒ ranh giới **không khớp** ⇒ vùng trích **nuốt luôn hàm sau**
        //   và md5 tính trên **artefact sai**. Nay cắt bằng ranh giới **mọi kiểu khai báo** (`public|private|protected|
        //   internal` + `void|DataSet|…`). Đây là lần thứ hai một giả định về **chỗ đặt code** làm hỏng phép đo (lần đầu:
        //   mẫu số hàm `_WH` ở #676).
        //
        // 🔴 **HÌNH DẠNG THẬT KHÁC HẲN PORT CŨ**: nguồn **không** đếm "số lượng xuất trong N tháng". Nó dựng
        //   `StockInDate = (select top 1 f.StockInDate … order by f.StockInDate desc)` và `StockOutDate` tương tự, rồi
        //   `TransactionDate = CASE WHEN ISNULL(StockOutDate,0) > ISNULL(StockInDate,0) THEN StockOutDate WHEN < THEN`
        //   `StockInDate ELSE StockOutDate END` và `RotaionTime = DATEDIFF(day, TransactionDate, GETDATE())`
        //   ⇒ tiêu chí là **"bao nhiêu ngày kể từ lần động vào kho GẦN NHẤT"**, lọc theo **khoảng ngày giao dịch** và
        //     **khoảng số ngày tồn**, **không** theo tỉ lệ xuất/tồn. Port cũ đoán `soldInPeriod < stock*0.1` — **sai
        //     tiêu chí**. Nay viết lại theo nguồn, giữ tham số `months` cũ làm đường lùi.
        // 🔴🔴 **PHỤ TÙNG CHƯA TỪNG NHẬP LẪN XUẤT — ĐỐI TƯỢNG "CHẬM" NHẤT — BIẾN MẤT KHI ĐẶT NGƯỠNG**: cả hai ngày NULL
        //   ⇒ nhánh `ELSE t.StockOutDate` ⇒ `TransactionDate` **NULL** ⇒ `DATEDIFF(day, NULL, GETDATE())` **NULL**
        //   ⇒ `RotaionTime` NULL ⇒ bộ lọc `(@strRotationTimeValueFrom = '' or t.RotaionTime >= @…)` **loại sạch** ngay
        //     khi người dùng gõ ngưỡng. Bỏ trống ngưỡng thì lại hiện. ⇒ Báo cáo **đảo kết quả theo một ô lọc**.
        // 🔴 **`ISNULL(t.StockOutDate, 0)`** — so `datetime` với **`0`**; SQL Server ép `0` thành **`1900-01-01`**.
        //   Chạy được và về ngữ nghĩa cũng hợp lý ("chưa từng" = rất cũ), nhưng là phép ép ngầm, không phải ý định rõ.
        // 🔴 **CỘT RÁC THÀNH HỢP ĐỒNG API**: câu cuối là `select null tbl_Rpt_SlowRotationParts, * from #tbl_…` — cột đầu
        //   tên `tbl_Rpt_SlowRotationParts`, giá trị luôn **NULL**, vốn là dấu phân cách khi debug. Các câu `--select null
        //   tbl_…` khác **đều bị comment**; **chỉ câu cuối còn sống** ⇒ client nhận thêm một cột rác cố định.
        // 🔴 **`StandardizeParam` = `Trim().**ToUpper()**`** (`TERP.Utils/Utils.cs:222`) áp cho `strPartCode` **và**
        //   `strVieName` ⇒ tên tiếng Việt bị **ép HOA** rồi so `=` chính xác với `t.VieName`.
        //   ⚠️ Có hỏng hay không **phụ thuộc collation của DB** (CI thì vô hại) ⇒ **không kết luận**, ghi là rủi ro cần đo.
        // ⚪ **DƯƠNG TÍNH — HÀM NÀY THAM SỐ HOÁ ĐÚNG**, hiếm trong hệ: **7** tham số (`@strDealerCode`, `@strPartCode`,
        //   `@strVieName`, `@strTradingDateFrom/To`, `@strRotationTimeValueFrom/To`) đi qua `ExecQuery(sql, "@x", val…)`
        //   thành **SqlParameter thật**; chỉ `@strIsActive` (hằng nội bộ, `TConst.Flag.Active` = **"1"**) và hai template
        //   `zzB_…_zzE` được `Replace`. ⇒ **Không có bề mặt tiêm SQL** — đối lập hẳn #672/#673/#679.
        //   ⚪ Cũng **không** dính bẫy `[BAKE-PARAM-MIX]`: `@strIsActive` không phải tiền tố của tham số runtime nào.
        // ⚪ **ÂM TÍNH — `select top 1 … order by` ở đây HỢP LỆ**: nằm trong **subquery tương quan**, không phải
        //   `SELECT … INTO` ⇒ `ORDER BY` **có hiệu lực** (khác #679).
        app.MapGet("/api/report/slow-rotation-parts", async (AppDbContext db, ITenantContext t, int? months,
            DateTime? tradingDateFrom, DateTime? tradingDateTo, int? rotationFrom, int? rotationTo) =>
        {
            var n = months is > 0 and <= 36 ? months.Value : 6;
            var cutoff = DateTime.Today.AddMonths(-n);
            var outIds = db.PartStockOuts.Where(o => o.OrgId == t.OrgId && o.Status == "3" && o.StockOutDate >= cutoff).Select(o => o.Id);
            var outByPart = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && outIds.Contains(l.StockOutId))
                .GroupBy(l => l.PartCode).Select(g => new { partCode = g.Key, qty = g.Sum(x => x.Quantity) }).ToListAsync();
            var outMap = outByPart.ToDictionary(x => x.partCode, x => x.qty);
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId && p.FlagActive == "1" && p.Quantity > 0)
                .Select(p => new { p.PartCode, p.PartName, p.Unit, p.Quantity, p.Cost }).ToListAsync();
            var rows = parts.Select(p => {
                var outQ = outMap.TryGetValue(p.PartCode, out var v) ? v : 0m;
                return new { p.PartCode, p.PartName, p.Unit, stock = p.Quantity, soldInPeriod = outQ, stockValue = p.Quantity * p.Cost };
            }).Where(r => r.soldInPeriod == 0 || r.soldInPeriod < r.stock * 0.1m)  // xuất < 10% tồn hoặc không xuất
              .OrderByDescending(r => r.stockValue).ToList();

            // ===== #681: hình dạng THẬT của nguồn — ngày động kho gần nhất và số ngày kể từ đó =====
            var lastIn = (await db.ServiceStockInLines.Where(l => l.OrgId == t.OrgId)
                    .Join(db.ServiceStockIns.Where(h => h.OrgId == t.OrgId), l => l.ServiceStockInId, h => h.Id,
                          (l, h) => new { l.PartCode, h.StockInDate })
                    .Where(x => x.StockInDate != null).AsNoTracking().ToListAsync())
                .GroupBy(x => x.PartCode).ToDictionary(g => g.Key, g => g.Max(x => x.StockInDate));
            var lastOut = (await db.ServiceStockOutLines.Where(l => l.OrgId == t.OrgId)
                    .Join(db.ServiceStockOuts.Where(h => h.OrgId == t.OrgId), l => l.ServiceStockOutId, h => h.Id,
                          (l, h) => new { l.PartCode, h.StockOutDate })
                    .Where(x => x.StockOutDate != null).AsNoTracking().ToListAsync())
                .GroupBy(x => x.PartCode).ToDictionary(g => g.Key, g => g.Max(x => x.StockOutDate));

            var today = DateTime.Today;
            var rotationRows = parts.Select(p =>
            {
                lastIn.TryGetValue(p.PartCode, out var din);
                lastOut.TryGetValue(p.PartCode, out var dout);
                // Nguồn: CASE > / < / ELSE StockOutDate ⇒ hai NULL cho ra NULL.
                DateTime? tran = (dout, din) switch
                {
                    (null, null) => null,
                    (not null, null) => dout,
                    (null, not null) => din,
                    _ => dout > din ? dout : (dout < din ? din : dout),
                };
                int? rotation = tran is null ? null : (int)(today - tran.Value.Date).TotalDays;
                return new { p.PartCode, p.PartName, p.Unit, stock = p.Quantity, lastInDate = din,
                             lastOutDate = dout, transactionDate = tran, rotationTime = rotation,
                             stockValue = p.Quantity * p.Cost };
            })
            .Where(r => tradingDateFrom is null || (r.transactionDate is not null && r.transactionDate >= tradingDateFrom))
            .Where(r => tradingDateTo is null || (r.transactionDate is not null && r.transactionDate <= tradingDateTo))
            .Where(r => rotationFrom is null || (r.rotationTime is not null && r.rotationTime >= rotationFrom))
            .Where(r => rotationTo is null || (r.rotationTime is not null && r.rotationTime <= rotationTo))
            .OrderByDescending(r => r.rotationTime ?? int.MaxValue).ToList();

            var neverMoved = parts.Count(p => !lastIn.ContainsKey(p.PartCode) && !lastOut.ContainsKey(p.PartCode));

            return Results.Ok(new { months = n, count = rows.Count, tiedUpValue = rows.Sum(r => r.stockValue), rows,
                rotationRows, rotationCount = rotationRows.Count,
                // ===== #681 =====
                sourceShapeIsDaysSinceLastMovement = "HINH DANG THAT KHAC HAN PORT CU: nguon KHONG dem so luong xuat trong N thang. No dung StockInDate = (select top 1 f.StockInDate … order by f.StockInDate desc) va StockOutDate tuong tu, roi TransactionDate = CASE WHEN ISNULL(StockOutDate,0) > ISNULL(StockInDate,0) THEN StockOutDate WHEN < THEN StockInDate ELSE StockOutDate END, va RotaionTime = DATEDIFF(day, TransactionDate, GETDATE()) => tieu chi la BAO NHIEU NGAY KE TU LAN DONG VAO KHO GAN NHAT, loc theo khoang ngay giao dich va khoang so ngay ton, KHONG theo ti le xuat/ton. Port cu doan soldInPeriod < stock*0.1 la SAI TIEU CHI; nay viet lai theo nguon, giu tham so months cu lam duong lui",
                neverMovedPartsVanishWhenThresholdSet = "PHU TUNG CHUA TUNG NHAP LAN XUAT — DOI TUONG CHAM NHAT — BIEN MAT KHI DAT NGUONG: ca hai ngay NULL => nhanh ELSE t.StockOutDate => TransactionDate NULL => DATEDIFF(day, NULL, GETDATE()) NULL => RotaionTime NULL => bo loc (@strRotationTimeValueFrom = '' or t.RotaionTime >= @…) LOAI SACH ngay khi nguoi dung go nguong; bo trong nguong thi lai hien => bao cao DAO KET QUA THEO MOT O LOC",
                neverMovedPartCount = neverMoved,
                isnullDatetimeComparedToZero = "ISNULL(t.StockOutDate, 0) — so datetime voi 0; SQL Server ep 0 thanh 1900-01-01. Chay duoc va ngu nghia cung hop ly (chua tung = rat cu) nhung la phep ep NGAM",
                junkNullColumnBecameApiContract = "cau cuoi la select null tbl_Rpt_SlowRotationParts, * from #tbl_… — cot dau ten tbl_Rpt_SlowRotationParts, gia tri luon NULL, von la dau phan cach khi debug. Cac cau --select null tbl_… khac DEU BI COMMENT; CHI cau cuoi con song => client nhan them mot cot rac co dinh",
                standardizeParamUppercasesVietnameseName = "StandardizeParam = Trim().ToUpper() (TERP.Utils/Utils.cs:222) ap cho strPartCode VA strVieName => ten tieng Viet bi EP HOA roi so = chinh xac voi t.VieName. Co hong hay khong PHU THUOC COLLATION cua DB (CI thi vo hai) => KHONG ket luan, ghi la rui ro can do",
                positiveThisFunctionParameterisesProperly = "DUONG TINH hiem trong he: 7 tham so (@strDealerCode, @strPartCode, @strVieName, @strTradingDateFrom/To, @strRotationTimeValueFrom/To) di qua ExecQuery(sql, @x, val…) thanh SqlParameter THAT; chi @strIsActive (hang noi bo TConst.Flag.Active = 1) va hai template zzB_…_zzE duoc Replace => KHONG co be mat tiem SQL, doi lap han #672/#673/#679. Cung KHONG dinh bay [BAKE-PARAM-MIX]: @strIsActive khong phai tien to cua tham so runtime nao",
                negativeTop1OrderByIsValidHere = "AM TINH: select top 1 … order by o day HOP LE vi nam trong SUBQUERY TUONG QUAN, khong phai SELECT … INTO => ORDER BY co hieu luc (khac #679)",
                wrapperCallsPrivateVoidX = "vo boc Rpt_SlowRotationParts_WH (Inventory.Report.cs:10361-10482, md5 04ab2e11) goi than that Rpt_SlowRotationParts_WHX (:10483-10651, md5 5b74b6ed), ca hai KHOP may 150. LOI PHUONG PHAP DA SUA: cac luot truoc toi cat vung ham bang awk /public DataSet /; than that khai private void …WHX( nen ranh gioi KHONG khop => vung trich NUOT LUON ham sau va md5 tinh tren ARTEFACT SAI. Nay cat bang ranh gioi MOI KIEU KHAI BAO",
            });
        }).RequireAuthorization();


        // ===== Xe còn hạn bảo hành (report tái-dùng ServiceCar — port 1:1 FrmTK_XeConHanBaoHanh, TCMotor) =====
        app.MapGet("/api/report/cars-under-warranty", async (AppDbContext db, ITenantContext t, int? soonDays) =>
        {
            var soon = soonDays is > 0 and <= 365 ? soonDays.Value : 30;
            var today = DateTime.Today;
            var cars = await db.ServiceCars.Where(v => v.OrgId == t.OrgId && v.WarrantyDate.HasValue && v.WarrantyDate.Value >= today)
                .Select(v => new { v.FrameNo, v.PlateNo, v.ModelCode, v.CusName, v.WarrantyDate }).ToListAsync();
            var rows = cars.Select(v => new { v.FrameNo, v.PlateNo, v.ModelCode, v.CusName,
                    warrantyDate = v.WarrantyDate!.Value.ToString("yyyy-MM-dd"), daysLeft = (int)(v.WarrantyDate.Value.Date - today).TotalDays })
                .OrderBy(v => v.daysLeft).ToList();
            return Results.Ok(new { count = rows.Count, expiringSoon = rows.Count(r => r.daysLeft <= soon), soonDays = soon, rows });
        }).RequireAuthorization();


        // ===== Bảng theo dõi tiến độ sửa chữa (report tái-dùng RepairOrder — port 1:1 FrmDealerHistoryShareMng/Display, TCMotor) =====
        // Danh sách RO theo trạng thái tiến độ + đếm theo từng trạng thái (bảng điều hành xưởng).
        app.MapGet("/api/report/ro-status-board", async (AppDbContext db, ITenantContext t, string? status, DateTime? fromDate, DateTime? toDate) =>
        {
            var q = db.RepairOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
            if (fromDate.HasValue) q = q.Where(x => x.CheckInDate.HasValue && x.CheckInDate.Value.Date >= fromDate.Value.Date);
            if (toDate.HasValue) q = q.Where(x => x.CheckInDate.HasValue && x.CheckInDate.Value.Date <= toDate.Value.Date);
            var rows = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.RONo, x.LicensePlate, x.Vin, x.CusName, x.CusRequest, x.Status, x.CusWaiting,
                checkInDate = x.CheckInDate.HasValue ? x.CheckInDate.Value.ToString("yyyy-MM-dd") : "",
                planedDelivery = x.PlanedDeliveryDate.HasValue ? x.PlanedDeliveryDate.Value.ToString("yyyy-MM-dd") : ""
            }).ToListAsync();
            // Đếm theo mọi trạng thái trong phạm vi ngày (không phụ thuộc filter status).
            var qAll = db.RepairOrders.Where(x => x.OrgId == t.OrgId);
            if (fromDate.HasValue) qAll = qAll.Where(x => x.CheckInDate.HasValue && x.CheckInDate.Value.Date >= fromDate.Value.Date);
            if (toDate.HasValue) qAll = qAll.Where(x => x.CheckInDate.HasValue && x.CheckInDate.Value.Date <= toDate.Value.Date);
            var byStatus = await qAll.GroupBy(x => x.Status).Select(g => new { status = g.Key, count = g.Count() }).ToListAsync();
            return Results.Ok(new { count = rows.Count, byStatus, rows });
        }).RequireAuthorization();


        // ===== Báo cáo đếm lượt khách dịch vụ (report tái-dùng RepairOrder — port 1:1 FrmReportCountCus/_OnlyHTC/_ToHTC, TCMotor) =====
        // Đếm số lượt vào xưởng (RO) theo từng xe/khách; phân loại khách mới (1 lượt) vs quay lại (>1 lượt); lọc khoảng ngày check-in.
        app.MapGet("/api/report/customer-visits", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate, string? kind) =>
        {
            var q = db.RepairOrders.Where(x => x.OrgId == t.OrgId);
            if (fromDate.HasValue) q = q.Where(x => x.CheckInDate.HasValue && x.CheckInDate.Value.Date >= fromDate.Value.Date);
            if (toDate.HasValue) q = q.Where(x => x.CheckInDate.HasValue && x.CheckInDate.Value.Date <= toDate.Value.Date);
            var ros = await q.Select(x => new { x.Vin, x.CusName, x.CheckInDate }).ToListAsync();
            var grouped = ros.GroupBy(x => new { vin = x.Vin ?? "", cus = x.CusName ?? "" }).Select(g => new
            {
                vin = g.Key.vin, cusName = g.Key.cus, visits = g.Count(),
                lastVisit = g.Max(x => x.CheckInDate).HasValue ? g.Max(x => x.CheckInDate)!.Value.ToString("yyyy-MM-dd") : ""
            }).ToList();
            // kind: new (1 lượt) | returning (>1 lượt) | all
            var k = (kind ?? "all").Trim().ToLowerInvariant();
            var rows = (k == "new" ? grouped.Where(r => r.visits == 1)
                     : k == "returning" ? grouped.Where(r => r.visits > 1)
                     : grouped).OrderByDescending(r => r.visits).ToList();
            return Results.Ok(new
            {
                totalCustomers = grouped.Count, totalVisits = grouped.Sum(r => r.visits),
                newCustomers = grouped.Count(r => r.visits == 1), returningCustomers = grouped.Count(r => r.visits > 1),
                count = rows.Count, rows
            });
        }).RequireAuthorization();


        // ===== Ngày đăng ký bảo hành theo VIN (ServiceCar.WarrantyRegistrationDate — port 1:1 FrmHTCSearch/UpdateWarrantyRegistrationDate, TCMotor) =====
        // Tìm xe + ngày đăng ký BH (lọc frame/biển số; onlyMissing=true chỉ xe chưa có ngày ĐK).
        // ===== 🔴 #425 TÌM KHÁCH + XE CÓ PHÂN TRANG (`SerCustomerCarGetPagingHTC`) — **BỐN TÊN cho MỘT chuỗi gọi**
        //        và một lượt kiểm cho ra **kết quả ÂM TÍNH** đáng ghi =====
        // TRACE đầy đủ (đọc thân từng tầng, lệ #400 — mỗi tầng đổi tên một lần):
        //   form `FrmHTCSearchWarrantyRegistrationDate`
        //     → service `SerCustomerCarGetPagingHTC`   (`SerCarHTCUpdateWarrantyDateService.cs:102`)
        //     → WS      `Ser_CustomerCar_Get`          (`WSCarSv.asmx.cs:6656`)
        //     → biz     `Ser_CustomerCar_Get20220626`  (`BizCarSv.Customer.cs:1257` — chỉ là VỎ BỌC)
        //     → thân    `Ser_CustomerCar_GetX`         (`:1517` — nơi có SQL thật)
        //   ⇒ **Bốn tên khác nhau cho một chuỗi gọi.** Grep theo bất kỳ tên nào cũng chỉ thấy một mắt xích.
        //
        // 📌 **KẾT QUẢ ÂM TÍNH, đã kiểm chứ không đoán** — hai chỗ trông giống bẫy đã gặp nhưng **KHÔNG phải bẫy**:
        //   1. Tầng service bọc `"%" + x + "%"` **KHÔNG kèm chữ `like`** (khác các service khác dựng `"like %x%"`).
        //      Theo lệ #410 thì giá trị trần vào `BuildClause` sẽ **chết câm**. Nhưng ở đây biz dùng
        //      `BuildClauseConditionSingle("and", cột, **"like"**, @param, giá trị, …)` — **toán tử do BIZ cấp riêng**,
        //      không đọc từ chuỗi ⇒ bộ lọc **CHẠY ĐÚNG**. Lại một xác nhận: vị trí toán tử không có quy luật (#409).
        //   2. Số điện thoại lọc trên **HAI cột** `t.Tel` và `t.Mobile`, cả hai mệnh đề đều mang tiền tố `and`.
        //      Nếu ghép thẳng thì phải khớp CẢ HAI ⇒ gần như không ra kết quả. Nhưng SQL bọc chúng thành
        //      `and ( ((1=1) <Tel>) OR ((1=1) <Mobile>) )` ⇒ **đúng ý OR**. Không phải lỗi.
        //   ⇒ Ghi lại cả hai để lần sau khỏi 'phát hiện' lại cùng một thứ đã kiểm.
        //
        // 🔴 **BẤT ĐỐI XỨNG TOÁN TỬ**: `CusName` · `Address` · `PlateNo` · `FrameNo` · `EngineNo` dùng `like`;
        //   còn `TradeMarkCode` và `ModelId` dùng **`=` (khớp CHÍNH XÁC)**. Người dùng gõ một phần mã hãng/mã
        //   dòng xe sẽ **không ra gì**, trong khi mọi ô khác trên cùng form đều tìm gần đúng.
        // ⚠️ **KHE HỞ NHẬT KÝ**: danh sách tham số ghi log lỗi (`alParamsCoupleError`) của cả `Get20220626` lẫn
        //   `GetX` liệt kê CusName/Address/PlateNo/FrameNo/EngineNo/TradeMark/ModelId nhưng **BỎ SÓT `strPhonePattern`**
        //   ⇒ khi hàm ném lỗi, nhật ký **không ghi lại người dùng đã tìm số điện thoại nào**.
        // ⚠️ Phân trang theo `Row_Number() over (order by t.CusName asc)`; có **một bản dòng đó bị comment**
        //   ở khối trên, bản ACTIVE nằm ở khối dưới — port dòng active.
        // ⚠️ Biên trang: `@MyRowIdx_Start = start + 1` (chú thích nguồn: *C# đếm từ 0, SQL đếm từ 1*),
        //   `@MyRowIdx_End = start + count` ⇒ **bao gồm cả hai đầu**.
        app.MapGet("/api/servicecars/search-paging", async (AppDbContext db, ITenantContext t,
            string? cusId, string? dealer, string? cusName, string? address, string? phone,
            string? plateNo, string? frameNo, string? engineNo, string? tradeMark, string? modelId,
            int? page, int? pageSize) =>
        {
            var size = pageSize is > 0 ? pageSize!.Value : 30;
            var cur = page is > 0 ? page!.Value : 1;
            var start = (cur - 1) * size;

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var custs = (await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => c.CusCode).ToDictionary(g => g.Key, g => g.First());

            bool Like(string? v, string? pat) => string.IsNullOrWhiteSpace(pat)
                || (v ?? "").Contains(pat!.Trim(), StringComparison.OrdinalIgnoreCase);

            var joined = cars.Select(c =>
            {
                custs.TryGetValue(c.CusID ?? "", out var cu);
                return new { Car = c, Cus = cu };
            })
            .Where(x => string.IsNullOrWhiteSpace(cusId) || x.Car.CusID == cusId)
            .Where(x => string.IsNullOrWhiteSpace(dealer) || x.Car.DealerCode == dealer)
            .Where(x => Like(x.Cus?.CusName, cusName))
            .Where(x => Like(x.Cus?.Address, address))
            .Where(x => Like(x.Car.PlateNo, plateNo))
            .Where(x => Like(x.Car.FrameNo, frameNo))
            .Where(x => Like(x.Car.EngineNo, engineNo))
            // 🔴 Hai cột này nguồn dùng "=" chứ KHÔNG phải like.
            .Where(x => string.IsNullOrWhiteSpace(tradeMark) || x.Car.TradeMark == tradeMark)
            .Where(x => string.IsNullOrWhiteSpace(modelId) || x.Car.ModelCode == modelId)
            // Điện thoại: Tel HOẶC Mobile (nguồn bọc hai mệnh đề trong một khối OR).
            .Where(x => string.IsNullOrWhiteSpace(phone)
                     || Like(x.Cus?.Tel, phone) || Like(x.Cus?.Mobile, phone))
            // Row_Number() over (order by t.CusName asc)
            .OrderBy(x => x.Cus?.CusName ?? "")
            .ToList();

            var total = joined.Count;
            var rows = joined.Skip(start).Take(size).Select(x => new
            {
                cusId = x.Car.CusID, cusName = x.Cus?.CusName, address = x.Cus?.Address,
                tel = x.Cus?.Tel, mobile = x.Cus?.Mobile,
                plateNo = x.Car.PlateNo, frameNo = x.Car.FrameNo, engineNo = x.Car.EngineNo,
                tradeMark = x.Car.TradeMark, modelCode = x.Car.ModelCode,
                dealerCode = x.Car.DealerCode,
                warrantyRegistrationDate = x.Car.WarrantyRegistrationDate,
                dateBuyCar = x.Car.DateBuyCar,
            }).ToList();

            return Results.Ok(new
            {
                count = rows.Count, total, page = cur, pageSize = size,
                rowIdxStart = start + 1, rowIdxEnd = start + size,
                fourNamesNote = "Một chuỗi gọi, BỐN tên: SerCustomerCarGetPagingHTC (service) → Ser_CustomerCar_Get "
                    + "(WS) → Ser_CustomerCar_Get20220626 (biz, chỉ là vỏ bọc) → Ser_CustomerCar_GetX (SQL thật). "
                    + "Grep theo bất kỳ tên nào cũng chỉ thấy một mắt xích.",
                verifiedNotABugNote = "Đã KIỂM hai chỗ trông giống bẫy nhưng KHÔNG phải: (1) service bọc %x% không "
                    + "kèm chữ like, nhưng biz cấp toán tử riêng qua BuildClauseConditionSingle nên bộ lọc CHẠY; "
                    + "(2) Tel và Mobile tuy cùng tiền tố 'and' nhưng SQL bọc chúng trong một khối OR nên đúng ý.",
                operatorAsymmetryNote = "CusName/Address/PlateNo/FrameNo/EngineNo dùng LIKE, còn TradeMarkCode và "
                    + "ModelId dùng '=' (khớp CHÍNH XÁC) ⇒ gõ một phần mã hãng hoặc mã dòng xe sẽ không ra gì, "
                    + "trong khi mọi ô khác trên cùng form đều tìm gần đúng.",
                logGapNote = "Danh sách tham số ghi log lỗi của cả Get20220626 lẫn GetX BỎ SÓT strPhonePattern ⇒ "
                    + "khi hàm ném lỗi, nhật ký không ghi người dùng đã tìm số điện thoại nào.",
                // ===== #426 ĐỐI CHIẾU TWIN Ser_CustomerCar_Get_WH (WH.cs:31401-31777) =====
                // Bản _WH KHÔNG gọi lại GetX mà CHÉP TOÀN BỘ SQL vào thân mình (352 vs 361 dòng).
                // Đếm chuỗi: BuildClauseConditionSingle 9=9 · like 7=7 · t.Tel 2=2 · t.Mobile 2=2 ·
                //   car.TradeMarkCode 2=2 · car.ModelId 1=1 · MyRowIdx_Start 2=2 · rt.status FNS 1=1.
                // ⇒ KHÔNG có lệch nghiệp vụ. Khác biệt là CÁCH TÍNH, không phải KẾT QUẢ:
                //   · bản Main gom sẵn vào hai bảng tạm (#tbl_customer_tmp_CheckInDate/_CheckInCount) rồi nối;
                //   · bản _WH dùng HAI TRUY VẤN CON TƯƠNG QUAN chạy LẠI CHO TỪNG DÒNG kết quả.
                //   Cùng số liệu, nhưng chi phí khác hẳn khi tập kết quả lớn — lệch HIỆU NĂNG, không lệch số.
                // ⚠️ Bản Main còn một bảng tạm trung gian #tbl_ID_CusName (4 lần) mà _WH không có, và giữ lại
                //   một dòng Row_Number ĐÃ COMMENT; bản _WH đã bỏ dòng chết đó.
                // 📊 Thống kê twin _WH tới #426: giống nghiệp vụ #406/#407/#409/#418/#426 · lệch #378/#413/#422.
                // ===== ✅ #480 XÁC NHẬN LẠI CẶP NÀY BẰNG CÔNG CỤ, VÀ MỘT PHÁT HIỆN MỚI VỀ KÊNH =====
                // Sweep `_WH` (#471/#478) xếp cặp này vào nhóm "lệch" (105 → 92 dòng SQL, macro=0).
                //   Soi lại: đúng như #426 đã kết luận bằng tay — **không lệch nghiệp vụ**, chỉ khác CÁCH TÍNH
                //   (`#tbl_customer_tmp_CheckInDate/_CheckInCount` của Main vs hai truy vấn con tương quan của `_WH`).
                //   Đọc trọn hai khối: cả hai đều nối `Ser_RO` **chỉ theo `CusID`**, `where(1=1)` — **không** có phạm vi
                //   đại lý hay khoảng ngày ở CẢ HAI bên ⇒ cùng con số. Ghi lại như một **kiểm tra âm tính có bằng chứng**.
                //   📌 Vậy con số "105→92" của sweep là **chênh cách viết**, không phải nợ port. Trừ ca này khỏi hàng đợi.
                //
                // 🔴 PHÁT HIỆN MỚI (nhờ #478 quét đủ 4 project WS): **hai hàm biz khác nhau** cùng phục vụ tên gần giống,
                //   mỗi hàm cho MỘT KÊNH:
                //     · `HTCWSCarSv`    → `_biz.Ser_CustomerCar_Get20220626`  (vỏ bọc → `…_GetX`) — kênh WEB
                //     · `HTCWSCarSvTab` → `_biz.Ser_CustomerCar_Get`          (bản TRẦN)      — kênh MÁY TÍNH BẢNG
                //   ⇒ Bản trần **KHÔNG chết** như cách đọc cũ; nó là đường của máy tính bảng. Khi sửa một bên phải
                //     hỏi ngay "kênh kia có dùng chung không?" — đây đã là lần thứ hai gặp (xem #324: 4/5 WebMethod
                //     đối tác dùng lại hàm nội bộ).
                customerCarGetChannels = new { web = "Ser_CustomerCar_Get20220626", tablet = "Ser_CustomerCar_Get",
                    wh = "Ser_CustomerCar_Get_WH", sweepGapIsStyleOnly = true },
                whTwinNote = "Ser_CustomerCar_Get_WH chép toàn bộ SQL thay vì gọi lại GetX; KHÔNG lệch nghiệp vụ "
                    + "(đếm chuỗi 8 mốc đều bằng nhau) nhưng tính FirstCheckInDate/CheckInCount bằng HAI TRUY VẤN "
                    + "CON TƯƠNG QUAN cho TỪNG DÒNG, trong khi bản Main gom sẵn vào bảng tạm ⇒ lệch HIỆU NĂNG.",

                // ===== 🔴 #442 MÀN GỬI SMS DÙNG CHUNG THÂN NÀY, NHƯNG **BỎ TRỐNG Ô SỐ ĐIỆN THOẠI** =====
                // `FrmSMSCustomerSearch` (`Views/SMS`, 420 dòng) → `MstCustomerService.SerCustomerCarGet`
                //   (`MstCustomerService.cs:540`) → WS `Ser_CustomerCar_**GetDL**` (`WSCarSv.asmx.cs:6709`)
                //   → biz `Ser_CustomerCar_GetDL20220626` (`Customer.cs:1387`) → **cùng thân `Ser_CustomerCar_GetX`**
                //   như #425, chỉ khác: truyền `_dbDealer` thay vì `_dbMain`.
                //   ⇒ Hậu tố `DL` ở đây = **CSDL đại lý**; SQL y hệt. (Đối chiếu xong, không lệch nghiệp vụ.)
                //
                // 🔴 **Ô SỐ ĐIỆN THOẠI KHÔNG ĐƯỢC TRUYỀN**: lời gọi của màn SMS để **chuỗi rỗng** ở đúng vị trí đó,
                //   kèm chú thích `//So dien thoai 20130103`. Tra ngược chữ ký service:
                //   `string strPhonePattern, //20130103 -issue 986` — tham số được **thêm năm 2013 cho issue 986**
                //   và ở `Ser_CustomerCar_GetX` nó **có hoạt động thật** (lọc `t.Tel` **HOẶC** `t.Mobile`, đã kiểm ở #425).
                //   ⇒ Tính năng tìm theo số điện thoại **đã làm xong ở tầng dưới** nhưng **màn SMS không nối dây**.
                //     Trớ trêu: đây đúng là màn mà số điện thoại quan trọng nhất — nó dùng để **chọn người nhận tin nhắn**.
                //     Màn cũng **không có ô nhập** số điện thoại (kiểm cả file `.Designer.cs`) ⇒ không phải điều khiển
                //     chết, mà là tính năng **chưa bao giờ được đưa lên giao diện**.
                //
                // ⚠️ Màn SMS gọi với `startRow = 0`, `numRow = Int32.MaxValue` ⇒ **tải TOÀN BỘ khách hàng một lần**,
                //   không phân trang, dù thân hàm có sẵn cơ chế phân trang bằng `Row_Number`.
                // ⚠️ Nó **có** truyền `TradeMarkCode` và `ModelId` — hai ô mà #425 đã chỉ ra là dùng `=` (khớp CHÍNH XÁC)
                //   trong khi mọi ô khác dùng `like`. Trên màn SMS hai ô này là hộp chọn nên khớp chính xác là hợp lý;
                //   chính ở màn nhập tay (#425) thì nó mới gây khó.
                // ===== ✅ #443 QUÉT TRỌN CLIENT (áp luật #441: lỗi lặp lần hai ⇒ ĐỔI SANG QUÉT) =====
                // Không chỉ màn SMS. Đếm trên toàn bộ `TERP.HTCServiceClient/Views`:
                //   · **13** nơi gọi `SerCustomerCarGet(` / `SerCustomerCarGetPagingHTC(` (đã bỏ dòng comment);
                //   · **0** nơi truyền bất cứ thứ gì vào tham số số điện thoại — không `txtPhone`/`txtMobile`/`txtTel`
                //     nào xuất hiện gần bất kỳ lời gọi nào;
                //   · **0** phép gán `…PhonePattern =` trong toàn bộ thư mục `Views`.
                // ⇒ Tham số `strPhonePattern` (thêm **2013**, `issue 986`) được cài **đầy đủ ở tầng dưới**
                //   (`t.Tel like @p **OR** t.Mobile like @p`, đã kiểm ở #425) nhưng **KHÔNG một màn nào trong client
                //   dùng tới**. Một tính năng hoàn chỉnh, đã trả tiền để làm, **chưa từng được đưa lên giao diện** —
                //   suốt hơn mười năm.
                // ⚠️ `FrmQuotation` và `FrmQuotationApp` **có** ô điện thoại (12 hit trong `.Designer.cs`) nhưng là ô
                //   **NHẬP** số điện thoại khách lên báo giá, không phải ô **TÌM** — đã kiểm để khỏi kết luận nhầm.
                // 📌 MiniHTC **có** lọc điện thoại ở `/api/servicecars/search-paging` (tham số `phone`, Tel HOẶC
                //   Mobile) ⇒ bản port **dùng được** tính năng mà bản gốc bỏ quên.
                phoneFilterSweep = new { callSites = 13, callSitesWiringPhone = 0, phonePatternAssignments = 0 },
                phoneFilterSweepNote = "Quét toàn bộ Views: 13 nơi gọi hàm tìm khách–xe, KHÔNG nơi nào truyền tham "
                    + "số số điện thoại, và 0 phép gán …PhonePattern. Tính năng thêm 2013 (issue 986) cài đầy đủ ở "
                    + "tầng biz nhưng chưa từng được nối lên giao diện. MiniHTC có dùng (tham số phone).",
                smsScreenPhoneNotWiredNote = "Màn FrmSMSCustomerSearch dùng CHUNG thân Ser_CustomerCar_GetX nhưng "
                    + "truyền chuỗi rỗng vào tham số số điện thoại (chú thích //So dien thoai 20130103). Tham số này "
                    + "được thêm 2013 cho issue 986 và CHẠY THẬT ở tầng dưới (Tel HOẶC Mobile, đã kiểm #425) — chỉ là "
                    + "màn SMS không nối dây, và cũng không có ô nhập trên giao diện. Đúng màn cần số điện thoại nhất.",
                dlVariantNote = "Ser_CustomerCar_GetDL20220626 gọi CÙNG thân GetX, chỉ đổi _dbMain → _dbDealer ⇒ "
                    + "hậu tố DL = CSDL đại lý, SQL y hệt, không lệch nghiệp vụ.",
                smsLoadsAllNote = "Màn SMS gọi với startRow = 0, numRow = Int32.MaxValue ⇒ tải TOÀN BỘ khách hàng "
                    + "một lần, bỏ qua cơ chế phân trang có sẵn trong thân hàm.",
                pagingBoundNote = "Nguồn: MyRowIdx_Start = start + 1 (C# đếm từ 0, SQL đếm từ 1), MyRowIdx_End = "
                    + "start + count ⇒ bao gồm cả hai đầu.",
                rows,
            });
        }).RequireAuthorization();


        app.MapGet("/api/servicecars/warranty-reg", async (AppDbContext db, ITenantContext t, string? frame, string? plate, bool? onlyMissing) =>
        {
            var q = db.ServiceCars.Where(v => v.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(frame)) q = q.Where(v => v.FrameNo.Contains(frame!));
            if (!string.IsNullOrWhiteSpace(plate)) q = q.Where(v => v.PlateNo != null && v.PlateNo.Contains(plate!));
            if (onlyMissing == true) q = q.Where(v => v.WarrantyRegistrationDate == null);
            var items = await q.OrderBy(v => v.FrameNo).Take(500).Select(v => new
            {
                v.FrameNo, v.PlateNo, v.ModelCode, v.CusName,
                warrantyRegDate = v.WarrantyRegistrationDate.HasValue ? v.WarrantyRegistrationDate.Value.ToString("yyyy-MM-dd") : "",
                warrantyDate = v.WarrantyDate.HasValue ? v.WarrantyDate.Value.ToString("yyyy-MM-dd") : ""
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, withReg = items.Count(i => i.warrantyRegDate != ""), items });
        }).RequireAuthorization();


        // Cập nhật hàng loạt ngày đăng ký BH theo số khung (Excel: FrameNo + ngày). Validate frame tồn tại + ngày hợp lệ + không tương lai.
        app.MapPost("/api/servicecars/warranty-reg-batch", async (List<WarrantyRegRowDto> rows, AppDbContext db, ITenantContext t) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Không có dòng nào." });
            int updated = 0, errorCount = 0; var errors = new List<object>();
            int line = 0;
            foreach (var r in rows)
            {
                line++;
                var frame = (r.FrameNo ?? "").Trim();
                if (frame == "") { errorCount++; errors.Add(new { line, error = "Thiếu số khung." }); continue; }
                if (!DateTime.TryParse(r.WarrantyRegDate, out var d)) { errorCount++; errors.Add(new { line, frame, error = "Ngày không hợp lệ." }); continue; }
                if (d.Date > DateTime.Today) { errorCount++; errors.Add(new { line, frame, error = "Ngày đăng ký không được ở tương lai." }); continue; }
                var car = await db.ServiceCars.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.FrameNo == frame);
                if (car is null) { errorCount++; errors.Add(new { line, frame, error = "Không tìm thấy xe (số khung)." }); continue; }
                car.WarrantyRegistrationDate = d.Date; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = rows.Count, updated, errorCount, errors });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #950 `OS_Ser_CarSalesUpd` (LIVE, `BizCarSv.Customer.cs:4373`) — CỔNG NGOÀI SỬA/XOÁ BẢO HÀNH XE, CHƯA CÓ =====
        // KHÁC `warranty-reg-batch` ở trên (công cụ Excel nội bộ, chỉ set MỘT cột `WarrantyRegistrationDate`):
        // đây là API cho ĐỐI TÁC NGOÀI (kênh "OS"), nhận CẢ BA cột bảo hành + cờ `FlagDelete`.
        // 🔴🔴 **`DealerCode` LÀ THAM SỐ CHẾT**: câu tra tồn tại chỉ lọc `FrameNo` — dòng lọc `and sc.DealerCode =
        // @strDealerCode` bị COMMENT NGAY TRONG NGUỒN — client gửi đại lý sai vẫn sửa được xe của đại lý khác.
        // 🔴🔴 **`WarrantyRegistrationDate` NHẬN NHƯNG KHÔNG DÙNG** ở nhánh cập nhật: tham số được bind vào câu SQL
        // nhưng câu lệnh `UPDATE` chỉ gán `WarrantyExpiresDate`/`CusConfirmedWarrantyDate` — cột thứ ba bị BỎ QUA
        // hoàn toàn (khác `warranty-reg-batch`, đúng cột đó, nhưng đây là API riêng, không dùng chung logic).
        // 🔴 **`FlagDelete = Active` KHÔNG XOÁ XE — XOÁ TRẮNG CẢ BA NGÀY BẢO HÀNH** (đặt cả ba về NULL) — tên tham
        // số nói "xoá" nhưng hành vi thật là "reset thông tin bảo hành", giữ nguyên record xe.
        // ⚪ Nguồn tự nhận thiếu index vì MỘT `FrameNo` có thể ứng với NHIỀU `CarID` (dữ liệu thực tế lộn xộn) — cập
        // nhật áp dụng cho TẤT CẢ xe cùng số khung, không chỉ dòng đầu tiên.
        app.MapPost("/api/servicecars/os-warranty-update", async (OsCarSalesUpdDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var frame = (dto.FrameNo ?? "").Trim();
            if (frame == "") return Results.BadRequest(new { error = "Cần FrameNo." });
            var cars = await db.ServiceCars.Where(v => v.OrgId == t.OrgId && v.FrameNo == frame).ToListAsync();
            if (cars.Count == 0) return Results.NotFound(new { error = "OS_Ser_CustomerSalesUpd_SalesCarID_NotExist", frameNo = frame });
            var isDelete = string.Equals(dto.FlagDelete, "1", StringComparison.Ordinal);
            var now = DateTime.Now;
            foreach (var car in cars)
            {
                if (isDelete)
                {
                    car.WarrantyExpiresDate = null; car.CusConfirmedWarrantyDate = null; car.WarrantyRegistrationDate = null;
                }
                else
                {
                    car.WarrantyExpiresDate = dto.WarrantyExpiresDate; car.CusConfirmedWarrantyDate = dto.CusConfirmedWarrantyDate;
                    // 🔴 dto.WarrantyRegistrationDate CỐ Ý KHÔNG gán — đúng bug nguồn (tham số nhận nhưng không dùng).
                }
                // #1106 SỬA BUG THẬT: nguồn `OS_Ser_CarSalesUpd` (Customer.cs:4373) ghi LogLUBy = strPartnerUserCode
                // (actor server gọi OS) — port cũ nhận dto.LogLUBy tự client gửi.
                car.LogLUDateTime = now; car.LogLUBy = (partnerUserCode ?? "system").Trim();
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { frameNo = frame, carsUpdated = cars.Count, isDelete,
                dealerCodeIsDeadParam = "Nguon COMMENT dieu kien loc DealerCode trong cau tra ton tai — moi dai ly deu sua duoc xe cua dai ly khac qua cong nay.",
                warrantyRegistrationDateNotWrittenOnUpdate = "Nhanh khong-xoa: tham so nhan nhung KHONG duoc gan vao cot nao (dung bug nguon)." });
        }).RequireAuthorization();


        // ===== Danh mục phụ tùng dịch vụ (ServicePart — port 1:1 FrmPart/FrmPartSearch, TCMotor) =====
        // #991: `SerPartGetAllByDealer` (LIVE, `BizCarSv.Inventory.Master.cs:1221`) — hàm nguồn nạp picklist PT
        // theo đại lý (chỉ 4 cột PartID/PartCode/Unit/VieName, IsActive='1' cứng) chưa từng ghép vào GET chung
        // vì thiếu filter `dealerCode` — entity `ServicePart.DealerCode` đã có sẵn từ trước, chỉ thiếu tham số lọc.
        // #999: `Ser_Mst_Part_Get_OnlyPart` (LIVE, `BizCarSv.Service.cs:3593`) — nguồn nối THÊM `Ser_Mst_PartGroup`/
        // `Ser_Mst_PartType` để trả `PartGroupName`/`PartTypeName` (GET chung trước đây chỉ có mã, không có tên).
        // ⚠️ Nguồn còn lọc theo dòng họ nhóm (`pg.FamilyID like '<mã>.%' or t.PartGroupID = '<mã>'`) BẰNG NỐI CHUỖI
        // TRỰC TIẾP (không tham số hoá — bề mặt SQL injection thật của nguồn) — Mini KHÔNG có cột `FamilyID`
        // (đường dẫn phả hệ nhóm) trên `PartGroup`, chỉ có `ParentCode` một cấp; không suy diễn hành vi multi-cấp
        // khi không có dữ liệu để xác nhận, ghi nợ rõ thay vì bịa.
        // #1004: `Ser_Mst_Part_Get_InvSearch` (LIVE, `BizCarSv.Service.cs:5584`) — picklist PT CÒN TỒN KHO cho màn
        // lập hoá đơn/báo giá (`and sb.InStockQuantity > 0`). Thêm `inStockOnly` vào GET chung thay vì tạo endpoint
        // mới. KHÔNG port khối `PriceEffectTmp`/`RANK() OVER (... ORDER BY DateEffect DESC)` (giá hiệu lực tính
        // lại lúc hiển thị, không phải dữ liệu đã lưu — cùng lý do đã ghi ở #996/#999).
        // #310 GET theo Ser_Mst_Part_Get (BizCarSv.Service.cs:2296): PriceEffect = giá áp dụng mới nhất (Ser_Inv_PartPrice active,
        // DateEffect ≤ hôm nay, RANK theo DateEffect desc) — không có thì = Price; TSTPrice = TST_Mst_Part.TSTPrice cùng mã.
        app.MapGet("/api/serviceparts", async (AppDbContext db, ITenantContext t, string? q, string? group, string? active, string? freqUsed, string? flagInTST, string? dealerCode, bool? inStockOnly) =>
        {
            var query = db.ServiceParts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.PartCode.Contains(q!.ToUpper()) || (x.PartName != null && x.PartName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(group)) query = query.Where(x => x.PartGroupCode == group);
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            if (!string.IsNullOrWhiteSpace(dealerCode)) query = query.Where(x => x.DealerCode == dealerCode);   // #991
            if (inStockOnly == true) query = query.Where(x => x.Quantity > 0);   // #1004
            if (!string.IsNullOrWhiteSpace(freqUsed)) query = query.Where(x => x.FreqUsed == freqUsed);
            if (!string.IsNullOrWhiteSpace(flagInTST)) query = query.Where(x => x.FlagInTST == flagInTST);
            var rows = await query.OrderBy(x => x.PartCode).Take(500).AsNoTracking().ToListAsync();
            var codes = rows.Select(r => r.PartCode).ToList();
            var tomorrow = DateTime.Today.AddDays(1);
            var prices = await db.PartPrices.Where(p => p.OrgId == t.OrgId && codes.Contains(p.PartCode) && p.Status == "1" && p.EffectiveDate < tomorrow)
                .Select(p => new { p.PartCode, p.Price, p.EffectiveDate }).ToListAsync();
            var tst = await db.TstParts.Where(p => p.OrgId == t.OrgId && codes.Contains(p.TSTPartCode)).Select(p => new { p.TSTPartCode, p.TSTPrice }).ToListAsync();
            var typeIds = rows.Where(r => r.PartTypeID != null).Select(r => r.PartTypeID!.Value).Distinct().ToList();
            var types = await db.SerPartTypes.Where(p => p.OrgId == t.OrgId && typeIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.TypeName);
            var items = rows.Select(x => new { x.PartCode, x.PartName, x.EngName, x.Unit, x.Price, x.Cost, x.Location, x.Quantity, x.MinQuantity, x.PartGroupCode, x.Model, x.Note, x.FlagActive,
                    x.PartTypeID, PartTypeName = x.PartTypeID is long tid && types.TryGetValue(tid, out var tn) ? tn : null, x.VAT, x.FreqUsed, x.FlagInTST,
                    PriceEffect = prices.Where(p => p.PartCode == x.PartCode).OrderByDescending(p => p.EffectiveDate).Select(p => (decimal?)p.Price).FirstOrDefault() ?? x.Price,
                    TSTPrice = tst.Where(p => p.TSTPartCode == x.PartCode).Select(p => (decimal?)p.TSTPrice).FirstOrDefault(),
                    lowStock = x.Quantity < x.MinQuantity }).ToList();
            return Results.Ok(new { count = items.Count, lowStockCount = items.Count(i => i.lowStock), items });
        }).RequireAuthorization();


        // ===== 🔴 #1502 TRA CỨU PHỤ TÙNG CHO MÀN LỆNH SỬA CHỮA — `Ser_Mst_Part_Get_ForROW` =====
        // Nguồn: `BizCarSv.Service.cs:3857 Ser_Mst_Part_Get_ForROW` (LIVE, WS `HTCWSCarSv/WSCarSv.asmx.cs:3818`
        //   gọi bản trần). Endpoint: `GET /api/serviceparts/for-row`.
        // ⚠️ GREP TRƯỚC: MiniHTC có `/api/serviceparts` (GET chung) và `/api/serviceparts/...` nhiều route khác,
        //   nhưng **KHÔNG** có route nào port hàm này (grep `Ser_Mst_Part_Get_ForROW` = 0 hit). Đây là GAP thật.
        //
        // 🔴 Nguồn SELECT `f.*` (cả bảng `Ser_MST_Part`) — bài học #539: route phải echo ĐỦ cột entity.
        //   Bốn bộ lọc: `PartID`/`DealerCode`/`PartCode`/`IsActive` (tất cả qua `BuildClause`/`BuildClauseConditionList`).
        //   ⚠️ `DealerCode` dùng `BuildClauseConditionList` (danh sách `|`) — KHÁC ba bộ lọc kia dùng `BuildClause`.
        //   ⚠️ `IsActive` được chuẩn hoá `TRUE`→`1`, `FALSE`→`0` TRƯỚC khi lọc (nguồn `strIsActiveList.ToUpper().Replace(...)`).
        // 🔴 PHÂN TRANG: nguồn dùng `Row_Number() over (ORDER BY t.PartCode ASC)` rồi lọc `MyRowIdx` trong
        //   `[start+1, start+count]` (C# 0-based, SQL 1-based) ⇒ port `Skip(start).Take(count)` + trả `myCount`.
        //   ⚠️ Nguồn trả HAI bảng: `Ser_Part_Summary` (MyCount) + `Ser_Mst_Part` (dữ liệu) — port trả `myCount` + `items`.
        // ⚠️ Nguồn KHÔNG có `ORDER BY` ở câu kết quả (chỉ có trong `Row_Number`) ⇒ port sắp tường minh theo `PartCode`.
        app.MapGet("/api/serviceparts/for-row", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? partId, string? partCode, string? isActive,
            int? recordStart, int? recordCount) =>
        {
            var qy = db.ServiceParts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(partId)) qy = qy.Where(x => x.PartID == partId!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(partCode)) qy = qy.Where(x => x.PartCode == partCode!.Trim());
            // Nguồn chuẩn hoá TRUE/FALSE -> 1/0 trước khi lọc.
            if (!string.IsNullOrWhiteSpace(isActive))
            {
                var act = isActive!.Trim().ToUpperInvariant().Replace("TRUE", "1").Replace("FALSE", "0");
                qy = qy.Where(x => x.FlagActive == act);
            }
            var myCount = await qy.CountAsync();
            var start = Math.Max(0, recordStart ?? 0);
            var count = recordCount is > 0 ? recordCount!.Value : myCount;
            var items = await qy.OrderBy(x => x.PartCode).Skip(start).Take(count)
                .Select(x => new
                {
                    x.Id, x.PartCode, x.PartName, x.EngName, x.Unit, x.Price, x.Cost, x.Location,
                    x.Quantity, x.MinQuantity, x.PartGroupCode, x.Model, x.Note, x.FlagActive, x.CreatedAt,
                    x.PartID, x.PartTypeID, x.DealerCode, x.VAT, x.InventoryQuantity,
                    x.TotalPrice, x.BalanceLocationId, x.FreqUsed, x.PriceEffect,
                    x.TSTPrice, x.TSTPriceBefore, x.FlagInTST, x.CusDebt,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
                }).ToListAsync();
            return Results.Ok(new
            {
                myCount, count = items.Count, items,
                sourceSelectsWholeTable = "f.* (ca bang Ser_MST_Part) — bai hoc #539",
                dealerCodeUsesListClause = "DealerCode dung BuildClauseConditionList (danh sach |), ba bo loc kia dung BuildClause",
                isActiveNormalized = "TRUE->1, FALSE->0 truoc khi loc (nguon strIsActiveList.ToUpper().Replace)",
                pagingByRowNumber = "Row_Number() over (ORDER BY t.PartCode ASC), loc MyRowIdx trong [start+1, start+count]",
                sourceHasNoOrderBy = "cau ket qua nguon KHONG co order by (chi co trong Row_Number) — port sap tuong minh theo PartCode",
            });
        }).RequireAuthorization();


        // ===== 🔴 #1503 TRA CỨU NHIỀU PHỤ TÙNG THEO TỒN KHO — `Ser_Mst_Part_Get_Multi_InvSearch` =====
        // Nguồn: `BizCarSv.Service.cs:6581 Ser_Mst_Part_Get_Multi_InvSearch` (LIVE, WS `HTCWSCarSv/WSCarSv.asmx.cs:4012`
        //   gọi bản trần). Endpoint: `GET /api/serviceparts/multi-invsearch`.
        // ⚠️ GREP TRƯỚC: MiniHTC có `/api/serviceparts` (GET chung, có `inStockOnly` #1004) nhưng **KHÔNG** có route
        //   nào port hàm này (grep `Ser_Mst_Part_Get_Multi_InvSearch` = 0 hit). Đây là GAP thật.
        //
        // 🔴 Nguồn SELECT `t.*` (cả bảng `Ser_Mst_Part`) + cột ECHO từ join (bài học #539/#542):
        //   `pg.GroupName PartGroupName` (join `Ser_Mst_PartGroup`), `pt.TypeName PartTypeName` (join `Ser_Mst_PartType`),
        //   `isnull(sb.InStockQuantity,0) InStockQuantity` + `sb.LocationId` + `sb.LocationCode` (join `ser_inv_StockBalance`),
        //   `tprice.Price PriceEffectTmp` + `tprice.PartPriceID` (join giá hiệu lực mới nhất từ `Ser_Inv_Partprice`).
        //   ⚠️ Cột dẫn xuất `ISNULL(t.PriceEffectTmp, t.Price) AS PriceEffect` — giá hiệu lực tính lúc đọc.
        // 🔴 GUARD CỨNG: `AND sb.InStockQuantity > 0` — CHỈ trả phụ tùng CÒN TỒN KHO (join `ser_inv_StockBalance` là
        //   INNER ⇒ phụ tùng không có dòng tồn kho bị loại hẳn).
        // ⚠️ `strPartGroupIDList` nối chuỗi TRỰC TIẾP (`pg.FamilyID LIKE '<ma>.%' or t.PartGroupID = '<ma>'`) —
        //   bề mặt SQL injection thật của nguồn; MiniHTC `PartGroup` chỉ có `ParentCode` một cấp, KHÔNG có `FamilyID`
        //   ⇒ port lọc theo `PartGroupCode` một cấp, ghi nợ rõ (cùng lý do đã ghi ở #1004).
        // ⚠️ `strCusTypeID` được gán `"null"` khi rỗng nhưng token `@CusTypeID` KHÔNG xuất hiện trong SQL ⇒ tham số
        //   CHẾT (bài học #540) — port bỏ qua, ghi cờ.
        // ⚠️ PHÂN TRANG: `Row_Number() over (order by t.PartId desc)` rồi lọc `MyRowIdx` trong `[start+1, start+count]`.
        //   Nguồn trả HAI bảng: `Ser_Part_Summary` (MyCount) + `Ser_Mst_Part` (dữ liệu).
        app.MapGet("/api/serviceparts/multi-invsearch", async (AppDbContext db, ITenantContext t,
            string? partId, string? dealerCode, string? partCode, string? engName, string? vieName,
            string? isActive, string? partGroupId, int? recordStart, int? recordCount) =>
        {
            var qy = db.ServiceParts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(partId)) qy = qy.Where(x => x.PartID == partId!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(partCode)) qy = qy.Where(x => x.PartCode == partCode!.Trim());
            if (!string.IsNullOrWhiteSpace(engName)) qy = qy.Where(x => x.EngName != null && x.EngName!.Contains(engName!.Trim()));
            if (!string.IsNullOrWhiteSpace(vieName)) qy = qy.Where(x => x.PartName != null && x.PartName!.Contains(vieName!.Trim()));
            if (!string.IsNullOrWhiteSpace(isActive))
            {
                var act = isActive!.Trim().ToUpperInvariant().Replace("TRUE", "1").Replace("FALSE", "0");
                qy = qy.Where(x => x.FlagActive == act);
            }
            // Nguồn lọc theo dòng họ nhóm (FamilyID) — Mini chỉ có ParentCode một cấp ⇒ lọc một cấp, ghi nợ.
            if (!string.IsNullOrWhiteSpace(partGroupId)) qy = qy.Where(x => x.PartGroupCode == partGroupId!.Trim());

            // GUARD CỨNG: chỉ phụ tùng CÒN TỒN KHO (join ser_inv_StockBalance INNER + InStockQuantity > 0).
            var stockByPart = await db.PartStocks.Where(x => x.OrgId == t.OrgId && x.OnHand > 0)
                .GroupBy(x => x.PartCode)
                .Select(g => new { PartCode = g.Key, InStock = g.Sum(x => x.OnHand), Location = g.Max(x => x.Location) })
                .ToListAsync();
            var stockMap = stockByPart.ToDictionary(x => x.PartCode, x => x);
            var inStockCodes = stockMap.Keys.ToList();
            qy = qy.Where(x => inStockCodes.Contains(x.PartCode));

            var myCount = await qy.CountAsync();
            var start = Math.Max(0, recordStart ?? 0);
            var count = recordCount is > 0 ? recordCount!.Value : myCount;
            var parts = await qy.OrderByDescending(x => x.PartID).Skip(start).Take(count).AsNoTracking().ToListAsync();

            var groupCodes = parts.Select(x => x.PartGroupCode).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var groups = await db.PartGroups.Where(x => x.OrgId == t.OrgId && groupCodes.Contains(x.GroupCode)).AsNoTracking().ToListAsync();
            var typeIds = parts.Select(x => x.PartTypeID).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var types = await db.SerPartTypes.Where(x => x.OrgId == t.OrgId && typeIds.Contains((long?)x.Id)).AsNoTracking().ToListAsync();
            var partCodes = parts.Select(x => x.PartCode).Distinct().ToList();
            // Giá hiệu lực mới nhất (RANK() OVER PARTITION BY PartId ORDER BY DateEffect DESC, rn=1, IsActive='1', DateEffect <= now).
            var now = DateTime.Now;
            var prices = await db.PartPrices.Where(x => x.OrgId == t.OrgId && partCodes.Contains(x.PartCode)
                    && x.IsActive == "1" && x.EffectiveDate <= now)
                .AsNoTracking().ToListAsync();
            var latestPrice = prices.GroupBy(x => x.PartCode)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.EffectiveDate).First());

            var items = parts.Select(x =>
            {
                var st = stockMap.TryGetValue(x.PartCode, out var s) ? s : null;
                var lp = latestPrice.TryGetValue(x.PartCode, out var p) ? p : null;
                return new
                {
                    x.Id, x.PartCode, x.PartName, x.EngName, x.Unit, x.Price, x.Cost, x.Location,
                    x.Quantity, x.MinQuantity, x.PartGroupCode, x.Model, x.Note, x.FlagActive, x.CreatedAt,
                    x.PartID, x.PartTypeID, x.DealerCode, x.VAT, x.InventoryQuantity,
                    // `PriceEffect` KHÔNG lấy cột lưu: nguồn tính `ISNULL(PriceEffectTmp, Price) AS PriceEffect` lúc đọc (xem `priceEffect` bên dưới);
                    // lấy cả hai ⇒ JSON trùng tên ⇒ GET luôn 500.
                    x.TotalPrice, x.BalanceLocationId, x.FreqUsed,
                    x.TSTPrice, x.TSTPriceBefore, x.FlagInTST, x.CusDebt,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
                    partGroupName = groups.FirstOrDefault(g => g.GroupCode == x.PartGroupCode)?.GroupName,
                    partTypeName = types.FirstOrDefault(pt => pt.Id == x.PartTypeID)?.TypeName,
                    inStockQuantity = st?.InStock ?? 0m,
                    locationId = st?.Location,
                    locationCode = st?.Location,
                    priceEffectTmp = lp?.Price,
                    partPriceId = lp?.Id,
                    priceEffect = lp?.Price ?? x.Price,
                };
            }).ToList();
            return Results.Ok(new
            {
                myCount, count = items.Count, items,
                sourceSelectsWholeTable = "t.* (ca bang Ser_MST_Part) + cot ECHO tu join — bai hoc #539/#542",
                hardGuardInStockOnly = "AND sb.InStockQuantity > 0 — chi tra phu tung CON TON KHO (join ser_inv_StockBalance INNER)",
                priceEffectDerived = "ISNULL(t.PriceEffectTmp, t.Price) AS PriceEffect — gia hieu luc tinh luc doc",
                partGroupFamilyFilterNotPorted = "nguon loc pg.FamilyID like '<ma>.%' or t.PartGroupID = '<ma>' (BAKE CHUOI TRUC TIEP). MiniHTC PartGroup chi co ParentCode mot cap, khong co FamilyID — loc mot cap, ghi NO.",
                cusTypeIdDeadParam = "strCusTypeID gan 'null' khi rong nhung token @CusTypeID KHONG xuat hien trong SQL => tham so CHET (bai hoc #540)",
                pagingByRowNumber = "Row_Number() over (order by t.PartId desc), loc MyRowIdx trong [start+1, start+count]",
            });
        }).RequireAuthorization();
    }
}

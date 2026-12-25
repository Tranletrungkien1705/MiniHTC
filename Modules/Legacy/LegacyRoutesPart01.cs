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
    internal static void MapLegacyPart01(this WebApplication app)
    {

        // ===== Màn "Quản lý Khu vực" (port 1:1 FrmArea) — CRUD Mst_Area =====
        app.MapGet("/api/areas", async (AppDbContext db, ITenantContext t, string? q) =>
        {
            var query = db.Areas.Where(a => a.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(a => a.AreaCode.Contains(q) || a.AreaName.Contains(q));
            var items = await query.OrderBy(a => a.AreaCode)
                .Select(a => new { a.AreaCode, a.AreaName, a.AreaRootCode, a.Level, a.Status, a.AreaBUPattern, a.CreatedDate, a.CreatedBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Khớp btnApply_Click gốc: Level tự tính = Level(cha theo AreaRootCode)+1; root (không có cha, hoặc cha không tồn tại)=1.
        app.MapPost("/api/areas", async (AreaDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.AreaCode))
                return Results.BadRequest(new { error = "Chưa nhập mã khu vực.", code = "Mst_Area_Add_InvalidAreaCode" });
            if (string.IsNullOrWhiteSpace(dto.AreaName))
                return Results.BadRequest(new { error = "Chưa nhập tên khu vực.", code = "Mst_Area_Add_InvalidAreaName" });
            var code = dto.AreaCode.Trim().ToUpperInvariant();
            var rootCode = string.IsNullOrWhiteSpace(dto.AreaRootCode) ? null : dto.AreaRootCode.Trim().ToUpperInvariant();
            int level = 1;
            if (rootCode is not null)
            {
                var parent = await db.Areas.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AreaCode == rootCode);
                if (parent is null) return Results.BadRequest(new { error = $"Khu vực cha '{rootCode}' không tồn tại.", code = "Mst_Area_Add_AreaRootNotExist" });
                if (parent.AreaCode == code) return Results.BadRequest(new { error = "Khu vực không thể là cha của chính nó.", code = "Mst_Area_Add_AreaRootCannotBeSelf" });
                level = parent.Level + 1;
            }
            var a = await db.Areas.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AreaCode == code);
            if (a is null) { a = new Area { OrgId = t.OrgId, AreaCode = code, AreaName = dto.AreaName.Trim(), AreaRootCode = rootCode, Level = level, Status = dto.Status ?? "1", AreaBUPattern = dto.AreaBUPattern, CreatedDate = dto.CreatedDate ?? DateTime.Now, CreatedBy = dto.CreatedBy ?? (user.Identity?.Name ?? "system") }; db.Areas.Add(a); }
            else { a.AreaName = dto.AreaName.Trim(); a.AreaRootCode = rootCode; a.Level = level; a.Status = dto.Status ?? a.Status; if (dto.AreaBUPattern is not null) a.AreaBUPattern = dto.AreaBUPattern; if (dto.CreatedBy is not null) a.CreatedBy = dto.CreatedBy; }   // btnApply: upsert
            await db.SaveChangesAsync();
            return Results.Ok(new { a.AreaCode, a.AreaName, a.AreaRootCode, a.Level, a.Status, a.AreaBUPattern, a.CreatedDate, a.CreatedBy });
        }).RequireAuthorization();


        app.MapDelete("/api/areas/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var a = await db.Areas.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AreaCode == code);
            if (a is null) return Results.NotFound(new { error = "Không tìm thấy khu vực.", code = "Mst_Area_CheckDB_AreaNotFound", areaCode = code });
            db.Areas.Remove(a); await db.SaveChangesAsync();   // btnDelDb
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        app.MapGet("/api/master-categories", () => Results.Ok(new
        {
            count = MasterCatalog.Length,
            items = MasterCatalog.Select(c => new { cat = c.Cat, label = c.Label })
        })).RequireAuthorization();


        app.MapGet("/api/master/{cat}", async (string cat, AppDbContext db, ITenantContext t, string? q) =>
        {
            var query = db.Masters.Where(m => m.OrgId == t.OrgId && m.Category == cat);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(m => m.Code.Contains(q) || m.Name.Contains(q));
            var items = await query.OrderBy(m => m.Code).Select(m => new { m.Code, m.Name, m.ParentCode, m.Status }).ToListAsync();
            return Results.Ok(new { category = cat, count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/master/{cat}", async (string cat, MasterDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (MasterMovedCategories.TryGetValue(cat, out var movedTo))
                return Results.BadRequest(new { error = $"Danh mục '{cat}' đã chuyển sang bảng riêng — dùng {movedTo}." });
            if (string.IsNullOrWhiteSpace(dto.Code) || string.IsNullOrWhiteSpace(dto.Name))
                return Results.BadRequest(new { error = "Cần Code và Name." });
            var code = dto.Code.Trim().ToUpperInvariant();
            string? parentCode = string.IsNullOrWhiteSpace(dto.ParentCode) ? null : dto.ParentCode.Trim().ToUpperInvariant();
            if (MasterParentRule.TryGetValue(cat, out var parentCat))
            {
                if (parentCode is null) return Results.BadRequest(new { error = $"Category '{cat}' cần ParentCode." });
                bool parentExists = parentCat == "__Area__"
                    ? await db.Areas.AnyAsync(a => a.OrgId == t.OrgId && a.AreaCode == parentCode)
                    : parentCat == "__SalesManType__"
                    ? await db.SalesManTypes.AnyAsync(s => s.OrgId == t.OrgId && s.SMType == parentCode)
                    : await db.Masters.AnyAsync(m => m.OrgId == t.OrgId && m.Category == parentCat && m.Code == parentCode);
                if (!parentExists) return Results.BadRequest(new { error = $"ParentCode '{parentCode}' không tồn tại." });
            }
            var m = await db.Masters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Category == cat && x.Code == code);
            if (m is null) { m = new MasterItem { OrgId = t.OrgId, Category = cat, Code = code, Name = dto.Name.Trim(), ParentCode = parentCode, Status = dto.Status ?? "1" }; db.Masters.Add(m); }
            else { m.Name = dto.Name.Trim(); m.ParentCode = parentCode; m.Status = dto.Status ?? m.Status; }
            await db.SaveChangesAsync();
            return Results.Ok(new { category = cat, m.Code, m.Name, m.ParentCode, m.Status });
        }).RequireAuthorization();


        app.MapDelete("/api/master/{cat}/{code}", async (string cat, string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var m = await db.Masters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Category == cat && x.Code == code);
            if (m is null) return Results.NotFound(new { cat, code });
            db.Masters.Remove(m); await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        // ===== 🔴 #232 ĐỊA ĐIỂM GIAO HÀNG — `Mst_DeliveryLocation` (TCMotor DMSCarSv/TST) =====
        // Màn: `Views/TST/FrmMst_DeliveryLocationMng.cs` (525 dòng, tra cứu + mở màn tạo) và
        //      `FrmMst_DeliveryLocation.cs` (278 dòng, nhập liệu). Tầng service `Mst_DeliveryLocationService.cs`
        //      (Get/Add/Update/Delete) → WS `WSCarSv.asmx.cs:39369` → biz `BizCarSv.Master.cs:11256`
        //      (hàm làm việc thật là `Mst_DeliveryLocation_GetX` :11108).
        // BƯỚC 3B: `BizCarSv.Master.cs` md5 `90585079` (12871 dòng) — KHỚP laptop và máy 150 (đã đo ở #227).
        //
        // 🔴 KHOÁ LÀ CẶP (DeliveryLocationCode, DealerCode) — xem chú thích entity.
        // 🔴 BỐN bộ lọc của nguồn (`SqlUtils.BuildClause`, :11202-11205): DeliveryLocationCode · DealerCode ·
        //    DeliveryLocationName · FlagActive. Tầng service bọc `%…%` cho **mã** và **tên**
        //    (`GenLikeCondition2Percent`) nhưng để `=` cho DealerCode và FlagActive (`GenEqualCondition2`)
        //    ⇒ mã và tên khớp CHỨA, hai cái kia khớp CHÍNH XÁC. Giữ đúng bất đối xứng này.
        // ⚠️ Nguồn nối `inner join Mst_Dealer` để lấy `DealerName` ⇒ địa điểm trỏ tới đại lý KHÔNG tồn tại sẽ
        //    **bị loại khỏi kết quả** (không phải left join). Giữ đúng.
        //
        // 🔴 LỖI CỦA NGUỒN — ĐÃ SỬA, có ghi lại: `#tbl_..._Filter_Draft` chỉ `select distinct DeliveryLocationCode`
        //    (thiếu DealerCode) rồi bước cuối join lại `on t.DeliveryLocationCode = mdl.DeliveryLocationCode` —
        //    cũng thiếu DealerCode. Vì khoá là CẶP, hai đại lý trùng mã sẽ làm kết quả **NỞ DÒNG**, và lọc theo
        //    `DealerCode` (chỉ áp ở bước Draft) **không cứu được** vì join cuối đã kéo lại mọi đại lý.
        //    Bản port lọc và khớp theo ĐỦ CẶP. Đây là sai lệch CỐ Ý so với nguồn, dựa trên chính khoá mà
        //    `_Update`/`_Delete`/`CheckDB` của nguồn dùng.
        // ===== 🔴🔴🔴 #635 PARITY `Mst_DeliveryLocation_GetX` (`Master.cs:11108`) — **RÒ RỈ CHÉO ĐẠI LÝ Ở MÀN DANH MỤC** =====
        // 3B: laptop `:11108` md5 `1b913afd` **KHỚP** máy 150 `:11108`.
        // ⚠️ **HAI CỔNG CHO CÙNG MỘT DANH MỤC**: endpoint dưới đây port từ đường **WinForm/DMS** (`%…%` +
        //   `GenEqualCondition2`); còn WS `Mst_DeliveryLocation_Get` (`:11256`) gọi `…_GetX` dùng **`BuildClause`**
        //   (đòi toán tử ở đầu chuỗi, thiếu là **rơi im lặng** — #410) ⇒ **cùng một danh mục, hai ngữ nghĩa lọc**:
        //   đường WinForm khớp **CHỨA**, đường WS khớp theo **toán tử người gọi tự truyền**.
        //
        // 🔴🔴🔴 **`DISTINCT` VÀ JOIN-NGƯỢC CHỈ THEO **MỘT NỬA** KHOÁ ⇒ BỘ LỌC ĐẠI LÝ BỊ RÒ**:
        //   Khoá thật của bảng là **CẶP** (`DeliveryLocationCode`, `DealerCode`) — chứng minh bằng hai hàm ghi:
        //     `Mst_DeliveryLocation_CheckDB`: `where t.DeliveryLocationCode = @… **and t.DealerCode = @…**`
        //     `Mst_DeliveryLocation_Delete` : `delete … where DeliveryLocationCode = @… **and DealerCode = @…**`
        //   Nhưng `…_GetX` thì:
        //     bảng lọc  : `select **distinct** identity(...) MyIdxSeq, mdl.DeliveryLocationCode into #tbl_…_Filter_Draft`
        //                 (WHERE **có** lọc `mdl.DealerCode`)
        //     bảng kết quả: `inner join Mst_DeliveryLocation mdl **on t.DeliveryLocationCode = mdl.DeliveryLocationCode**`
        //                 — **KHÔNG** nối lại `DealerCode`.
        //   ⇒ Hai hệ quả **cùng lúc**:
        //     ① `Count(0)` đếm **số MÃ** chứ không phải số bản ghi (họ #631 — tổng bị co lại);
        //     ② Lọc theo đại lý **A** chọn ra các *mã* của A, rồi câu kết quả **nở lại sang MỌI đại lý** dùng chung mã
        //        đó ⇒ **địa điểm giao xe của đại lý B lọt vào danh sách của A**. Đây là **rò rỉ dữ liệu chéo đại lý**,
        //        không chỉ là lệch số.
        //   📌 Khẳng định này dựa trên **khoá do chính nguồn định nghĩa** (hai hàm ghi ở trên), không phải suy đoán.
        // 🔴🔴 **`inner join Mst_Dealer` CHỈ CÓ Ở KHỐI KẾT QUẢ**: `inner join Mst_Dealer md on mdl.DealerCode = md.DealerCode`
        //   (để lấy `md.DealerName`) — bảng lọc/đếm **không** có join này ⇒ địa điểm thuộc đại lý đã bị xoá khỏi
        //   `Mst_Dealer` **vẫn được đếm** nhưng **không hiện** (họ #628 — tổng lớn hơn danh sách).
        //   ⇒ Một hàm chứa **cả hai chiều lệch**: ① co tổng lại, ② lại làm rơi dòng. Đừng kết luận "net" chiều nào.
        // ⚪ Đối chứng #634: bảng anh em `Mst_DeliveryForm` khoá **một cột**, `distinct` một cột ⇒ **an toàn**. Cùng
        //   một khuôn, khác khoá ⇒ khác hậu quả. Đây chính là tiêu chí đã chốt ở #632.
        // 📌 Lượt PARITY — vá endpoint đã có, **không** tăng bộ đếm màn. Port **giữ đúng cặp khoá**.
        app.MapGet("/api/deliverylocations", async (AppDbContext db, ITenantContext t,
            string? deliveryLocationCode, string? dealerCode, string? deliveryLocationName, string? flagActive) =>
        {
            var qy = from d in db.DeliveryLocations.Where(x => x.OrgId == t.OrgId)
                     join dl in db.Dealers.Where(x => x.OrgId == t.OrgId) on d.DealerCode equals dl.DealerCode
                     select new { d, dealerName = dl.DealerName };

            // khớp CHỨA (nguồn bọc %…%)
            if (!string.IsNullOrWhiteSpace(deliveryLocationCode))
                qy = qy.Where(x => x.d.DeliveryLocationCode.ToLower().Contains(deliveryLocationCode!.Trim().ToLower()));
            if (!string.IsNullOrWhiteSpace(deliveryLocationName))
                qy = qy.Where(x => x.d.DeliveryLocationName.ToLower().Contains(deliveryLocationName!.Trim().ToLower()));
            // khớp CHÍNH XÁC (nguồn dùng GenEqualCondition2)
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.d.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.d.FlagActive == flagActive!.Trim());

            var items = await qy.OrderBy(x => x.d.DeliveryLocationCode).ThenBy(x => x.d.DealerCode)
                .Select(x => new { x.d.DeliveryLocationCode, x.d.DealerCode, x.dealerName,
                                   x.d.DeliveryLocationName, x.d.FlagActive, x.d.LogLUDateTime, x.d.LogLUBy,
                                   x.d.CreatedDate, x.d.CreatedBy, x.d.CreatedAt, x.d.UpdatedAt })
                .ToListAsync();

            // ===== #635: đo thật hai hậu quả của nguồn trên chính dữ liệu đang có =====
            var allLocs = await db.DeliveryLocations.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.DeliveryLocationCode, x.DealerCode }).ToListAsync();
            var dealerCodes = await db.Dealers.Where(x => x.OrgId == t.OrgId).Select(x => x.DealerCode).ToListAsync();
            // ① distinct theo MỘT cột ⇒ tổng của nguồn = số MÃ, không phải số bản ghi
            var sourceMyCountWouldBe = allLocs.Select(x => x.DeliveryLocationCode).Distinct().Count();
            // ② mã dùng chung bởi >1 đại lý ⇒ chính là số mã làm rò bộ lọc đại lý
            var codesSharedAcrossDealers = allLocs.GroupBy(x => x.DeliveryLocationCode)
                .Count(g => g.Select(x => x.DealerCode).Distinct().Count() > 1);
            // ③ inner join Mst_Dealer chỉ ở khối kết quả ⇒ dòng bị nuốt khỏi danh sách nhưng vẫn được đếm
            var droppedByDealerJoin = allLocs.Count(x => !dealerCodes.Contains(x.DealerCode));

            return Results.Ok(new
            {
                count = items.Count, items,
                // ===== #635 =====
                realKeyIsThePair = "khoa that la CAP (DeliveryLocationCode, DealerCode) — chung minh bang Mst_DeliveryLocation_CheckDB (where code = @… AND DealerCode = @…) va _Delete (delete … where code = @… AND DealerCode = @…)",
                getxDistinctsAndJoinsOnHalfTheKey = "nhung _GetX distinct chi tren DeliveryLocationCode va cau ket qua noi nguoc lai CHI theo cot do, KHONG noi lai DealerCode",
                consequenceOneCountIsCodes = "Count(0) dem SO MA chu khong phai so ban ghi (ho #631 — tong bi co lai)",
                sourceMyCountWouldBe,
                consequenceTwoDealerFilterLeaks = "loc theo dai ly A chon ra cac MA cua A roi cau ket qua NO LAI sang MOI dai ly dung chung ma do => dia diem giao xe cua dai ly B lot vao danh sach cua A — RO RI DU LIEU CHEO DAI LY, khong chi lech so",
                codesSharedAcrossDealers,
                consequenceThreeDealerJoinDropsRows = "inner join Mst_Dealer CHI co o khoi ket qua (de lay DealerName); bang loc/dem KHONG co join nay => dia diem thuoc dai ly da bi xoa khoi Mst_Dealer VAN duoc dem nhung KHONG hien (ho #628)",
                droppedByDealerJoin,
                bothMismatchDirectionsInOneFunction = "mot ham chua CA HAI chieu lech: co tong lai VA lam roi dong — dung ket luan net chieu nao",
                portKeepsFullKey = "port loc va sap theo DU CAP (DeliveryLocationCode, DealerCode) nen khong ro ri",
                twoGatewaysTwoFilterSemantics = "endpoint nay port tu duong WinForm/DMS (%…% + GenEqualCondition2); WS Mst_DeliveryLocation_Get goi _GetX dung BuildClause (doi toan tu o dau chuoi, thieu la roi im lang #410) => cung mot danh muc, HAI ngu nghia loc",
                siblingTableIsSafe = "AM TINH doi chung #634: Mst_DeliveryForm khoa MOT cot nen distinct mot cot la dung; cung mot khuon, khac khoa => khac hau qua",
            });
        }).RequireAuthorization();


        // Chi tiết 1 địa điểm theo cặp khoá (dealerCode, code)
        app.MapGet("/api/deliverylocations/{dealerCode}/{code}", async (
            string dealerCode, string code, AppDbContext db, ITenantContext t) =>
        {
            dealerCode = dealerCode.Trim(); code = code.Trim();
            var d = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealerCode);
            var row = await db.DeliveryLocations.FirstOrDefaultAsync(
                x => x.OrgId == t.OrgId && x.DeliveryLocationCode == code && x.DealerCode == dealerCode);
            if (row is null) return Results.NotFound(new { dealerCode, deliveryLocationCode = code, error = "Không tìm thấy địa điểm giao hàng.", code = "Mst_DeliveryLocation_CheckDB_DeliveryLocationNotFound" });
            return Results.Ok(new
            {
                row.Id, row.DeliveryLocationCode, row.DealerCode, dealerName = d?.DealerName,
                row.DeliveryLocationName, row.FlagActive, row.LogLUDateTime, row.LogLUBy,
                row.CreatedDate, row.CreatedBy, row.CreatedAt, row.UpdatedAt
            });
        }).RequireAuthorization();


        // Thêm/sửa — port `Mst_DeliveryLocation_Add` (BizCarSv.Master.cs:11386) và `_Update`.
        // NĂM guard của `_Add`, port đủ:
        //  1. `DeliveryLocationCode` rỗng ⇒ `Add_InvalidDeliveryLocationCode`
        //  2. `DealerCode` rỗng ⇒ `Add_InvalidDealerCode`
        //  3. `Mst_Dealer_CheckDB(FlagExist=Yes, FlagActiveList=Active)` ⇒ đại lý phải TỒN TẠI **và ĐANG HOẠT ĐỘNG**
        //  4. `Mst_DeliveryLocation_CheckDB(code, dealerCode, FlagExistToCheck = **No**)` ⇒ cặp khoá **không được trùng**
        //  5. Tên rỗng ⇒ lỗi; tên **> 200 ký tự** ⇒ lỗi ("Tên địa điểm không được nhập quá dài!")
        // ⚠️ `_Add` đặt `FlagActive = Active` CỨNG (không nhận từ client); chỉ `_Update` mới đổi được cờ.
        app.MapPost("/api/deliverylocations", async (DeliveryLocationDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.DeliveryLocationCode ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim();
            var name = (dto.DeliveryLocationName ?? "").Trim();
            if (code.Length == 0) return Results.BadRequest(new { error = "Chưa nhập mã địa điểm giao hàng.", code = "Mst_DeliveryLocation_Add_InvalidDeliveryLocationCode" });
            // 🔴 #249 GUARD KÝ TỰ ĐẶC BIỆT — `FrmMst_DeliveryLocation.cs` kiểm `regex.IsMatch(deliveryLocationCode)`.
            //    #232 port màn này mà BỎ SÓT guard; sweep "màn nào dùng regex của lớp cha" mới lộ ra.
            // #257: dùng ĐÚNG hằng của nguồn `MSG_WARNING_KEYSPE_DELIVERYLOCATIONCODE` (Constants.cs:40) =
            //   "Mã **địa điểm** không được phép chứa các ký tự đặc biệt" — #249 tôi tự chế thành
            //   "Mã địa điểm **giao hàng**…", sai chữ so với nguồn.
            if (HasSpecialChar(code))
                return Results.BadRequest(new { error = "Mã địa điểm không được phép chứa các ký tự đặc biệt", code = "MSG_WARNING_KEYSPE_DELIVERYLOCATIONCODE", val = code });
            if (dealer.Length == 0) return Results.BadRequest(new { error = "Chưa chọn đại lý.", code = "Mst_DeliveryLocation_Add_InvalidDealerCode" });
            if (name.Length == 0) return Results.BadRequest(new { error = "Chưa nhập tên địa điểm giao hàng.", code = "Mst_DeliveryLocation_Add_InvalidDeliveryLocationName" });
            if (name.Length > 200) return Results.BadRequest(new { error = "Tên địa điểm không được nhập quá dài!", code = "Mst_DeliveryLocation_Add_InvalidDeliveryLocationName" });

            var d = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer);
            if (d is null) return Results.BadRequest(new { error = $"Đại lý {dealer} không tồn tại.", code = "CommonAppData_DealerNotFound" });
            if (d.FlagActive != "1") return Results.BadRequest(new { error = $"Đại lý {dealer} đang ngừng hoạt động.", code = "Mst_DeliveryLocation_CheckDB_FlagActiveNotMatched" });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var row = await db.DeliveryLocations.FirstOrDefaultAsync(
                x => x.OrgId == t.OrgId && x.DeliveryLocationCode == code && x.DealerCode == dealer);
            // Guard 4 của `_Add` (BizCarSv.Master.cs:11186): CheckDB(FlagExistToCheck = No) ⇒ cặp khóa ĐÃ TỒN TẠI thì lỗi.
            // Trước đây route này là upsert nên guard bị bỏ qua dù chú thích ghi "port đủ"; muốn sửa thì dùng PUT /{dealerCode}/{code}.
            if (row is not null)
                return Results.BadRequest(new { error = "Mã địa điểm đã tồn tại trong hệ thống!", code = "Mst_DeliveryLocation_CheckDB_DeliveryLocationExist", dealerCode = dealer, deliveryLocationCode = code });
            var isNew = true;
            var now = DateTime.Now;
            row = new DeliveryLocation { OrgId = t.OrgId, DeliveryLocationCode = code, DealerCode = dealer, CreatedDate = dto.CreatedDate ?? now, CreatedBy = dto.CreatedBy ?? who, CreatedAt = now, UpdatedAt = now };
            db.DeliveryLocations.Add(row);
            row.FlagActive = "1";   // _Add đặt cứng Active; client không đổi được lúc tạo
            row.DeliveryLocationName = name;
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.DeliveryLocationCode, row.DealerCode, row.DeliveryLocationName,
                                    row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.CreatedDate, row.CreatedBy,
                                    row.CreatedAt, row.UpdatedAt, created = isNew });
        }).RequireAuthorization();


        // Bật/tắt trạng thái địa điểm giao hàng theo cặp khoá (dealerCode, code)
        app.MapPost("/api/deliverylocations/{dealerCode}/{code}/toggle", async (
            string dealerCode, string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            dealerCode = dealerCode.Trim(); code = code.Trim();
            var row = await db.DeliveryLocations.FirstOrDefaultAsync(
                x => x.OrgId == t.OrgId && x.DeliveryLocationCode == code && x.DealerCode == dealerCode);
            if (row is null) return Results.NotFound(new { dealerCode, deliveryLocationCode = code, error = "Không tìm thấy địa điểm giao hàng.", code = "Mst_DeliveryLocation_CheckDB_DeliveryLocationNotFound" });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.DeliveryLocationCode, row.DealerCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        // Xoá — nguồn `Mst_DeliveryLocation_Delete` truyền ĐỦ CẶP (code, dealerCode).
        app.MapDelete("/api/deliverylocations/{dealerCode}/{code}", async (
            string dealerCode, string code, AppDbContext db, ITenantContext t) =>
        {
            dealerCode = dealerCode.Trim(); code = code.Trim();
            var row = await db.DeliveryLocations.FirstOrDefaultAsync(
                x => x.OrgId == t.OrgId && x.DeliveryLocationCode == code && x.DealerCode == dealerCode);
            if (row is null) return Results.NotFound(new { dealerCode, deliveryLocationCode = code, error = "Không tìm thấy địa điểm giao hàng.", code = "Mst_DeliveryLocation_CheckDB_DeliveryLocationNotFound" });
            db.DeliveryLocations.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code, dealerCode });
        }).RequireAuthorization();


        // ===== Đại lý (Mst_Dealer) — port 1:1 FrmDealer =====
        // ===== #545 VÁ BỘ LỌC CỦA `SerDealerGet` (kênh ClientService) =====
        // Nguồn: `BizCarSv.Master.cs:7623 SerDealerGet` — chỉ `select * from Mst_Dealer` với **hai** bộ lọc
        //   `BuildClause("and", "d.DealerCode", …)` và `BuildClause("and", "d.FlagActive", …)`, **không `order by`**.
        // Bản port đã có đủ cột (#349 §12) nhưng chỉ có ô tìm chung `q` ⇒ bù hai bộ lọc **theo đúng cột nguồn**.
        // ⚠️ Hai bộ lọc này dính bẫy #410 ở nguồn (thiếu toán tử là **bỏ im lặng**) — cùng lớp với #520.
        // ⚪ Kiểm tra âm tính: hàm **không có** join nào ⇒ không có dòng bị nuốt; `select *` nên hình dạng
        //   kết quả bám lược đồ bảng (MiniHTC liệt kê tường minh — khác **cố ý**, đã ghi ở #349).
        app.MapGet("/api/dealers", async (AppDbContext db, ITenantContext t, string? q,
            string? dealerCode, string? flagActive) =>
        {
            var query = db.Dealers.Where(d => d.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(d => d.DealerCode.Contains(q) || d.DealerName.Contains(q));
            // #545 hai bộ lọc của nguồn.
            if (!string.IsNullOrWhiteSpace(dealerCode)) query = query.Where(d => d.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) query = query.Where(d => d.FlagActive == flagActive!.Trim());
            var items = await query.OrderBy(d => d.DealerCode).Select(d => new
            { d.DealerCode, d.DealerName, d.DealerType, d.BUCode, d.BuPattern, d.ProvinceCode, d.Address, d.Phone, d.Fax, d.Email, d.TaxCode,
              d.FlagDirect, d.FlagActive, d.FlagDealerHTC, d.OrgHCCID, d.NetworkHCCID, d.DealerScale, d.MRKAMCode, d.DealerPhoneNo, d.DealerFaxNo, d.CompanyName, d.CompanyAddress, d.ShowroomAddress,   // #349 §12 (merge: sửa comment chèn giữa dòng)
              d.GarageAddress, d.GarageManagerPhoneNo, d.GaragePhoneNo, d.GarageFaxNo, d.DirectorName, d.DirectorPhoneNo, d.DirectorEmail,
              d.SalesManagerName, d.SalesManagerPhoneNo, d.SalesManagerEmail, d.GarageManagerName, d.GarageManagerEmail,
              d.ContactName, d.Signer, d.SignerPosition, d.CtrNoSigner, d.CtrNoSignerPosition, d.Remark, d.HTCStaffInCharge, d.WarrantyStaffInCharge,   // #977
              d.DealerAddress01, d.DealerAddress02, d.DealerAddress03, d.DealerAddress04, d.DealerAddress05,
              d.FlagTCG, d.FlagOrdTCG, d.FlagAutoLXX, d.FlagAutoMapVIN, d.FlagAutoSOAppr, d.Status,
              d.FlagDoiTac, d.TCKTEmail, d.WsUrlAddr, d.CreatedAt, d.CreatedDate, d.CreatedBy, d.LogLUDateTime, d.LogLUBy }).ToListAsync();   // #362 #1223 #1271 §12 #Round131 §12
            return Results.Ok(new
            {
                count = items.Count, items,
                // #545 nguồn (SerDealerGet) chỉ có đúng hai bộ lọc này và KHÔNG sắp xếp.
                sourceFilters = new[] { "d.DealerCode", "d.FlagActive" },
                sourceHasNoOrderBy = true,
                sourceHasNoJoin = true,
            });
        }).RequireAuthorization();


        // Khớp gviewDb_ValidatingEditor gốc: ProvinceCode/BUCode/BuPattern/DealerName bắt buộc.
        app.MapPost("/api/dealers", async (DealerDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode))
                return Results.BadRequest(new { error = "Chưa nhập mã đại lý.", code = "CommonAppData_DealerCodeBeBlank" });
            if (string.IsNullOrWhiteSpace(dto.DealerName))
                return Results.BadRequest(new { error = "Chưa nhập tên đại lý.", code = "CommonAppData_DealerNameBeBlank" });
            if (string.IsNullOrWhiteSpace(dto.ProvinceCode))
                return Results.BadRequest(new { error = "Chưa nhập mã tỉnh thành.", code = "Mst_Dealer_InvalidProvinceCode" });
            if (string.IsNullOrWhiteSpace(dto.BUCode))
                return Results.BadRequest(new { error = "Chưa nhập mã đơn vị kinh doanh (BUCode).", code = "Mst_Dealer_InvalidBUCode" });
            if (string.IsNullOrWhiteSpace(dto.BuPattern))
                return Results.BadRequest(new { error = "Chưa nhập phân loại BU (BuPattern).", code = "Mst_Dealer_InvalidBuPattern" });
            if (DealerImportRules.ViolatesOrdTcg(dto.FlagTCG, dto.FlagOrdTCG))
                return Results.BadRequest(new { error = DealerImportRules.OrdTcgError, code = DealerImportRules.OrdTcgErrorCode });
            var code = dto.DealerCode.Trim().ToUpperInvariant();
            var d = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == code);
            if (d is null) { d = new Dealer { OrgId = t.OrgId, DealerCode = code, CreatedDate = dto.CreatedDate ?? DateTime.Now, CreatedBy = dto.CreatedBy ?? (user.Identity?.Name ?? "system") }; db.Dealers.Add(d); }
            d.DealerName = dto.DealerName.Trim(); d.DealerType = dto.DealerType; d.BUCode = dto.BUCode; d.BuPattern = dto.BuPattern; d.ProvinceCode = dto.ProvinceCode;
            d.Address = dto.Address; d.Phone = dto.Phone; d.Fax = dto.Fax; d.Email = dto.Email; d.TaxCode = dto.TaxCode;
            d.FlagDirect = dto.FlagDirect; d.FlagActive = dto.FlagActive; d.DealerScale = dto.DealerScale;
            d.FlagDealerHTC = dto.FlagDealerHTC;   // #335 §12
            // ===== 🔴 #349 HAI MÃ ĐỊNH DANH HCC của đại lý =====
            // Trong **mọi** cây nguồn, `OrgHCCID`/`NetworkHCCID` chỉ xuất hiện ở mệnh đề ĐỌC
            //   (`md.OrgHCCID OrgID`, `md.NetworkHCCID NetworkID` — `BizCarSv.HCC.cs:76`, `BizHTC.HCC.cs:367`…)
            //   để dựng payload gửi HCC; **không có câu GHI nào**. Chúng là **dữ liệu master** của đại lý,
            //   nhập qua màn danh mục chứ không do nghiệp vụ sinh ra.
            // ⇒ Thiếu đường ghi thì payload HCC **vĩnh viễn rỗng hai trường định danh** — tích hợp không chạy được.
            //   Đưa vào chính cổng master đại lý (cùng cách đã làm với `FlagDealerHTC` ở #335), KHÔNG phải
            //   tự chế luật nghiệp vụ: đây là ô nhập danh mục như `50` trường master khác của endpoint này.
            d.OrgHCCID = dto.OrgHCCID; d.NetworkHCCID = dto.NetworkHCCID;
            d.DealerPhoneNo = dto.DealerPhoneNo; d.DealerFaxNo = dto.DealerFaxNo; d.CompanyName = dto.CompanyName; d.CompanyAddress = dto.CompanyAddress;
            d.ShowroomAddress = dto.ShowroomAddress; d.GarageAddress = dto.GarageAddress; d.GarageManagerPhoneNo = dto.GarageManagerPhoneNo; d.GaragePhoneNo = dto.GaragePhoneNo; d.GarageFaxNo = dto.GarageFaxNo;
            d.DirectorName = dto.DirectorName; d.DirectorPhoneNo = dto.DirectorPhoneNo; d.DirectorEmail = dto.DirectorEmail;
            d.SalesManagerName = dto.SalesManagerName; d.SalesManagerPhoneNo = dto.SalesManagerPhoneNo; d.SalesManagerEmail = dto.SalesManagerEmail;
            d.GarageManagerName = dto.GarageManagerName; d.GarageManagerEmail = dto.GarageManagerEmail;
            d.ContactName = dto.ContactName; d.Signer = dto.Signer; d.SignerPosition = dto.SignerPosition; d.CtrNoSigner = dto.CtrNoSigner; d.CtrNoSignerPosition = dto.CtrNoSignerPosition;
            d.Remark = dto.Remark; d.HTCStaffInCharge = dto.HTCStaffInCharge; d.WarrantyStaffInCharge = dto.WarrantyStaffInCharge;   // #977
            d.WsUrlAddr = dto.WsUrlAddr;   // #1223
            d.DealerAddress01 = dto.DealerAddress01; d.DealerAddress02 = dto.DealerAddress02; d.DealerAddress03 = dto.DealerAddress03; d.DealerAddress04 = dto.DealerAddress04; d.DealerAddress05 = dto.DealerAddress05;
            d.FlagTCG = dto.FlagTCG; d.FlagOrdTCG = dto.FlagOrdTCG; d.FlagAutoLXX = dto.FlagAutoLXX; d.FlagAutoMapVIN = dto.FlagAutoMapVIN; d.FlagAutoSOAppr = dto.FlagAutoSOAppr;
            d.Status = dto.Status ?? "1";
            d.FlagDoiTac = dto.FlagDoiTac == "1" ? "1" : "0"; d.TCKTEmail = string.IsNullOrWhiteSpace(dto.TCKTEmail) ? null : dto.TCKTEmail.Trim();   // #362
            d.LogLUDateTime = DateTime.Now; d.LogLUBy = dto.LogLUBy ?? (user.Identity?.Name ?? "system");
            await db.SaveChangesAsync();
            return Results.Ok(new { d.DealerCode, d.DealerName, d.Status, d.FlagDoiTac, d.TCKTEmail, d.CreatedDate, d.CreatedBy, d.LogLUDateTime, d.LogLUBy });
        }).RequireAuthorization();


        // Import hàng loạt data thật từ Mst_Dealer (SQL nguồn 2010.HTC) — dedupe theo DealerCode.
        app.MapPost("/api/import/dealers", async (List<ImportDealerRowDto> rows, AppDbContext db, ITenantContext t) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu import." });
            int added = 0, updated = 0;
            foreach (var r in rows)
            {
                if (string.IsNullOrWhiteSpace(r.DealerCode)) continue;
                var code = r.DealerCode.Trim().ToUpperInvariant();
                var d = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == code);
                if (d is null) { d = new Dealer { OrgId = t.OrgId, DealerCode = code }; db.Dealers.Add(d); added++; } else updated++;
                d.DealerName = r.DealerName ?? d.DealerName; d.DealerType = r.DealerType; d.BUCode = r.BUCode; d.BuPattern = r.BuPattern; d.ProvinceCode = r.ProvinceCode;
                d.DealerPhoneNo = r.DealerPhoneNo; d.DealerFaxNo = r.DealerFaxNo; d.CompanyName = r.CompanyName; d.CompanyAddress = r.CompanyAddress; d.ShowroomAddress = r.ShowroomAddress;
                d.TaxCode = r.TaxCode; d.DirectorName = r.DirectorName; d.DirectorPhoneNo = r.DirectorPhoneNo; d.DirectorEmail = r.DirectorEmail;
                d.ContactName = r.ContactName; d.FlagDirect = r.FlagDirect; d.FlagActive = r.FlagActive; d.DealerScale = r.DealerScale; d.Remark = r.Remark;
                d.Status = r.FlagActive == "0" ? "0" : "1";
                DealerImportRules.ApplyExtraColumns(d, r);
                // Một dòng sai thì dừng cả lô, chưa ghi gì xuống DB (như nguồn).
                if (DealerImportRules.ViolatesOrdTcg(d.FlagTCG, d.FlagOrdTCG))
                    return Results.BadRequest(new { error = "Lưới import. " + DealerImportRules.OrdTcgError, code = DealerImportRules.OrdTcgErrorCode, dealerCode = code });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { added, updated, total = rows.Count });
        }).RequireAuthorization();


        app.MapDelete("/api/dealers/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var d = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == code);
            if (d is null) return Results.NotFound(new { error = "Không tìm thấy đại lý.", code = "CommonAppData_MstDealerNotFound", dealerCode = code });
            db.Dealers.Remove(d); await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        // ===== Bảng giá xe (Mst_CarPrice) — port 1:1 FrmCarPrice =====
        app.MapGet("/api/carprices", async (AppDbContext db, ITenantContext t, string? model) =>
        {
            var query = db.CarPrices.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(model)) query = query.Where(c => c.ModelCode.Contains(model));
            var items = await query.OrderBy(c => c.ModelCode).ThenByDescending(c => c.EffectiveDate).Select(c => new
            { c.Id, c.ModelCode, c.SpecCode, c.ColorCode, c.EffectiveDate, c.SoType, c.Price, c.Vat, priceVat = c.Price * (1 + c.Vat / 100), c.Status, c.CreatedAt, c.CreatedDate, c.CreatedBy, c.LogLUDateTime, c.LogLUBy }).ToListAsync();   // #1254 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Khớp gviewDbPrice_ValidatingEditor gốc: khoá hỗn hợp Model+Spec+Color+EffectiveDate+SoType (1 model/spec/color có NHIỀU giá theo thời điểm+loại đơn) — trước audit chỉ khoá theo Model+Spec+Color (mất hoàn toàn tính năng lịch sử giá).
        app.MapPost("/api/carprices", async (CarPriceDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ModelCode)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần ModelCode." });
            if (dto.Price < 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_NOT_NUMERIC", message = "Price không hợp lệ." });
            if (dto.EffectiveDate is null) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần EffectiveDate." });
            var model = dto.ModelCode.Trim().ToUpperInvariant();
            var spec = dto.SpecCode?.Trim().ToUpperInvariant() ?? "";
            var color = dto.ColorCode?.Trim().ToUpperInvariant() ?? "";
            var soType = dto.SoType?.Trim().ToUpperInvariant() ?? "";
            if (await CarPriceMasterGuard.CheckAsync(db, t.OrgId, model, spec, color) is { } bad)
                return Results.BadRequest(new { error = bad.Error, message = bad.Message });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var c = await db.CarPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == model && (x.SpecCode ?? "") == spec && (x.ColorCode ?? "") == color && x.EffectiveDate == dto.EffectiveDate && x.SoType == soType);
            if (c is null)
            {
                c = new CarPrice { OrgId = t.OrgId, ModelCode = model, SpecCode = spec, ColorCode = color, EffectiveDate = dto.EffectiveDate.Value, SoType = soType, CreatedDate = now, CreatedBy = who };
                db.CarPrices.Add(c);
            }
            c.Price = dto.Price; c.Vat = dto.Vat ?? 10; c.Status = dto.Status ?? "1";
            c.LogLUDateTime = now; c.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.ModelCode, c.SpecCode, c.ColorCode, c.EffectiveDate, c.SoType, c.Price, c.Vat, c.CreatedDate, c.CreatedBy, c.LogLUDateTime, c.LogLUBy });
        }).RequireAuthorization();


        app.MapDelete("/api/carprices/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.CarPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstCarPriceNotFound", id });
            db.CarPrices.Remove(c); await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id });
        }).RequireAuthorization();


        // audit 2026-09-03: cụm "/api/customers" (Customer entity, twin trace sai FrmCustomerBase) đã XOÁ —
        // xem chú thích trong Entities.cs. Dùng /api/dealercustomers (DealerCustomer, port đúng FrmNewCustomer)
        // cho nghiệp vụ khách hàng, và /api/master/CustomerBase cho danh mục "Nguồn khách hàng".

        // ===== Nhân viên bán hàng (Mst_SalesMan) — port 1:1 FrmCreateSalesMan =====
        // #5766: them 4 bo loc ngay + FlagActive dung nguyen SearchSalesMan (DealerService.cs:3064,
        // FrmSalesMan.btnSearch_Click) — man NAY (FrmSalesMan, Mst_SalesMan) KHAC FrmMngSalesManApproved/
        // FrmMngSalesManHTC (Mst_DlSalesMan, da port #119). Doc toan van Mst_SalesMan_GetX_New20210415
        // (Biz.HTC.WH.cs:18014 vo -> SQL CommonSQLQuery.cs:1230, 12 bang tam) xac nhan CAC COT DAN XUAT
        // (DayDealerCur/DayWorkOld tinh luy ke qua Mst_SalesManHistoryInactive, tong CC/Training, danh sach
        // Certificate, so Violation qua HR_SalesManViolate) KHONG bounded — can dau tu rieng, GHI NO rieng
        // (xem debtNote). Phan CO THE port ngay: 4 bo loc (StartDate/EndDate tu-den, FlagActive) tren route
        // /api/salesmen DA CO san (chi thieu filter, khong thieu entity/route).
        app.MapGet("/api/salesmen", async (AppDbContext db, ITenantContext t, string? q, string? dealer,
            DateTime? startedDateFrom, DateTime? startedDateTo, DateTime? endDateFrom, DateTime? endDateTo, string? flagActive) =>
        {
            var query = db.SalesMen.Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(s => s.SalesManCode.Contains(q) || s.SalesManName.Contains(q));
            if (!string.IsNullOrWhiteSpace(dealer)) query = query.Where(s => s.DealerCode == dealer);
            // #5766: SearchSalesMan dung ">="/"<=" tren SMStartDate/SMEndDate (khong phai khoang "StdDTime" chuan
            // #B57/#dmssales-stddate-vs-stddtime) — port giu dung nguyen ">="/"<=" vi nguon khong chuan hoa gio.
            if (startedDateFrom != null) query = query.Where(s => s.StartDate != null && s.StartDate >= startedDateFrom);
            if (startedDateTo != null) query = query.Where(s => s.StartDate != null && s.StartDate <= startedDateTo);
            if (endDateFrom != null) query = query.Where(s => s.EndDate != null && s.EndDate >= endDateFrom);
            if (endDateTo != null) query = query.Where(s => s.EndDate != null && s.EndDate <= endDateTo);
            // #5766: nguon "strFlagActive" khi CO (chkActive.Checked) loc "SMStatus notin '0'" (tuc DANG LAM VIEC:
            // chinh thuc/thu viec/CTV), KHONG phai so FlagActive — giu dung ten tham so client (de khop UI cu) nhung
            // ap dung dung cot/dieu kien nguon.
            if (!string.IsNullOrWhiteSpace(flagActive)) query = query.Where(s => s.SMStatus != "0");
            var items = await query.OrderBy(s => s.SalesManCode).Take(500).Select(s => new
            { s.SalesManCode, s.SalesManName, s.DealerCode, s.DepartmentCode, s.SalesType, s.Phone, s.Email, s.Status,
              s.Gender, s.DateOfBirth, s.Address, s.ProvinceCode, s.QualificationCode, s.Specialized, s.YearExperience,
              s.StartDate, s.EndDate, s.Position, s.PositionCode, s.CertificateCode, s.SMHyundaiCode, s.IdentityCardNo,
              s.WebsiteLink, s.FacebookLink, s.FanpageLink, s.GroupLink, s.ZaloLink, s.AccountHTA, s.LastestUpdDateTime, s.SMStatus }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                debtNote538 = "NO - KHONG DOAN: FrmSalesMan con can cot dan xuat tu Mst_SalesMan_GetX_New20210415 (12 bang tam, CommonSQLQuery.cs:1230) - DayDealerCur/DayWorkOld (so ngay lam viec LUY KE qua Mst_SalesManHistoryInactive, tinh ca cac lan nghi-lam-lai), tong CC (cham soc khach hang), tong Training, danh sach Certificate, so Violation (HR_SalesManViolate). KHONG co entity/bang tuong duong nao trong Mini cho Mst_SalesManHistoryInactive/HR_SalesManViolate - can dau tu rieng (schema moi + doc sau tung bang), KHONG doan cong thuc.",
            });
        }).RequireAuthorization();


        app.MapPost("/api/salesmen", async (SalesManDto dto, AppDbContext db, ITenantContext t) =>
        {
            // audit 2026-09-03: bổ sung guard đúng nguồn FrmCreateSalesMan.btnSave_Click (trước chỉ check SalesManName)
            if (string.IsNullOrWhiteSpace(dto.SMHyundaiCode)) return Results.BadRequest(new { error = "Chưa nhập Mã nhân viên Hyundai!" });
            if (string.IsNullOrWhiteSpace(dto.IdentityCardNo)) return Results.BadRequest(new { error = "Chưa nhập Số CMND/ thẻ CCCD!" });
            if (string.IsNullOrWhiteSpace(dto.DepartmentCode)) return Results.BadRequest(new { error = "Chưa chọn Mã phòng ban!" });
            if (string.IsNullOrWhiteSpace(dto.SalesType)) return Results.BadRequest(new { error = "Chưa chọn Mã loại nhân viên!" });
            if (string.IsNullOrWhiteSpace(dto.SalesManName)) return Results.BadRequest(new { error = "Chưa nhập Họ và tên nhân viên!" });
            if (string.IsNullOrWhiteSpace(dto.Gender)) return Results.BadRequest(new { error = "Chưa chọn Giới tính!" });
            if (dto.DateOfBirth is null) return Results.BadRequest(new { error = "Chưa nhập Ngày sinh!" });
            if (string.IsNullOrWhiteSpace(dto.Phone)) return Results.BadRequest(new { error = "Chưa nhập Số điện thoại nhân viên!" });
            if (!System.Text.RegularExpressions.Regex.IsMatch(dto.Phone.Trim(), @"^0\d{9,10}$")) return Results.BadRequest(new { error = "Số điện thoại không hợp lệ!" });
            if (string.IsNullOrWhiteSpace(dto.Status) || dto.Status == "0") return Results.BadRequest(new { error = "Chưa chọn Trạng thái!" });
            if (string.IsNullOrWhiteSpace(dto.PositionCode)) return Results.BadRequest(new { error = "Chưa nhập Chức vụ!" });
            if (!string.IsNullOrWhiteSpace(dto.Email) && !System.Text.RegularExpressions.Regex.IsMatch(dto.Email, @"^[^@\s]+@[^@\s]+\.[^@\s]+$"))
                return Results.BadRequest(new { error = "Email không hợp lệ!" });
            // #315 Mst_SalesManType_CheckDB_New20180619(dept, SMType, exist=1, FlagActive=1) + luật FlagEmail của nguồn
            // (Mst_SalesMan_Update_New20230306 / CreateMulti_New20230306, Biz.HTC.WH.cs:18684-18712 / 20901):
            // "Đối với loại nhân viên có FlagEmail = 1 then bắt buộc nhập Email" ⇒ Mst_SalesMan_Update_InvalidSMEmail.
            var smTypeRow = await db.SalesManTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.DepartmentCode == dto.DepartmentCode.Trim() && x.SMType == dto.SalesType.Trim());
            if (smTypeRow is null || smTypeRow.FlagActive != "1")
                return Results.BadRequest(new { error = $"Loại nhân viên {dto.SalesType}/{dto.DepartmentCode} không tồn tại hoặc ngừng hoạt động (Mst_SalesManType)." });
            if (smTypeRow.FlagEmail == "1" && string.IsNullOrWhiteSpace(dto.Email))
                return Results.BadRequest(new { error = $"Loại nhân viên {smTypeRow.SMType} bắt buộc nhập Email (Mst_SalesMan_Update_InvalidSMEmail)." });
            if (string.IsNullOrWhiteSpace(dto.Address)) return Results.BadRequest(new { error = "Chưa nhập Địa chỉ!" });
            if (string.IsNullOrWhiteSpace(dto.ProvinceCode)) return Results.BadRequest(new { error = "Chưa chọn Quê quán!" });
            // #319 Mst_Qualification_CheckDB(exist=1, active=1) — cả Update_New20230306 lẫn CreateMulti_New20230306.
            var qualCode = (dto.QualificationCode ?? "").Trim();
            if (!await db.MstQualifications.AnyAsync(x => x.OrgId == t.OrgId && x.QualificationCode == qualCode && x.FlagActive == "1"))
                return Results.BadRequest(new { error = $"Trình độ chuyên môn {qualCode} không tồn tại hoặc ngừng hoạt động (Mst_Qualification)." });
            // #319 Update_New20230306 bắt buộc SMPosition (InvalidSMPosition).
            if (string.IsNullOrWhiteSpace(dto.Position)) return Results.BadRequest(new { error = "Chưa nhập Chức vụ (Mst_SalesMan_Update_InvalidSMPosition)." });

            if (string.IsNullOrWhiteSpace(dto.Specialized)) return Results.BadRequest(new { error = "Chưa nhập Chuyên ngành!" });
            if (string.IsNullOrWhiteSpace(dto.QualificationCode)) return Results.BadRequest(new { error = "Chưa chọn Trình độ chuyên môn!" });
            if (string.IsNullOrWhiteSpace(dto.CertificateCode)) return Results.BadRequest(new { error = "Chưa chọn Chứng chỉ!" });
            if (dto.StartDate is null) return Results.BadRequest(new { error = "Chưa nhập Ngày bắt đầu!" });
            if (dto.SalesType.Trim().Equals("TVBH", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(dto.WebsiteLink)) return Results.BadRequest(new { error = "Chưa nhập Website!" });
                if (string.IsNullOrWhiteSpace(dto.FacebookLink)) return Results.BadRequest(new { error = "Chưa nhập Facebook cá nhân!" });
                if (string.IsNullOrWhiteSpace(dto.FanpageLink)) return Results.BadRequest(new { error = "Chưa nhập Fanpage!" });
                if (string.IsNullOrWhiteSpace(dto.GroupLink)) return Results.BadRequest(new { error = "Chưa nhập Group!" });
                if (string.IsNullOrWhiteSpace(dto.ZaloLink)) return Results.BadRequest(new { error = "Chưa nhập Zalo!" });
            }
            var code = string.IsNullOrWhiteSpace(dto.SalesManCode) ? "NV" + DateTime.Now.ToString("yyMMddHHmmss") : dto.SalesManCode.Trim().ToUpperInvariant();
            var s = await db.SalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesManCode == code);
            // #319 TẠO MỚI (CreateMulti_New20230306) đối chiếu CẢ SMPosition lẫn SMPostionCode với Mst_Position (exist + active);
            //      SỬA (Update_New20230306) KHÔNG đối chiếu danh mục chức vụ — giữ đúng khác biệt của nguồn.
            if (s is null)
            {
                foreach (var pc in new[] { dto.Position!.Trim(), dto.PositionCode!.Trim() }.Distinct())
                    if (!await db.MstPositions.AnyAsync(x => x.OrgId == t.OrgId && x.PositionCode == pc && x.FlagActive == "1"))
                        return Results.BadRequest(new { error = $"Chức vụ {pc} không tồn tại hoặc ngừng hoạt động (Mst_Position)." });
            }
            if (s is null) { s = new SalesMan { OrgId = t.OrgId, SalesManCode = code }; db.SalesMen.Add(s); }
            s.SalesManName = dto.SalesManName.Trim(); s.DealerCode = dto.DealerCode; s.DepartmentCode = dto.DepartmentCode; s.SalesType = dto.SalesType;
            s.Phone = dto.Phone; s.Email = dto.Email; s.Status = dto.Status ?? "1";
            s.Gender = dto.Gender; s.DateOfBirth = dto.DateOfBirth; s.Address = dto.Address; s.ProvinceCode = dto.ProvinceCode;
            s.QualificationCode = dto.QualificationCode; s.Specialized = dto.Specialized; s.YearExperience = dto.YearExperience;
            s.StartDate = dto.StartDate; s.EndDate = dto.EndDate; s.Position = dto.Position; s.PositionCode = dto.PositionCode;
            s.CertificateCode = dto.CertificateCode; s.SMHyundaiCode = dto.SMHyundaiCode; s.IdentityCardNo = dto.IdentityCardNo;
            s.WebsiteLink = dto.WebsiteLink; s.FacebookLink = dto.FacebookLink; s.FanpageLink = dto.FanpageLink;
            s.GroupLink = dto.GroupLink; s.ZaloLink = dto.ZaloLink; s.AccountHTA = dto.AccountHTA;
            // #B269 - nguon ghi moc cap nhat ho so NVBH gan nhat (Mst_SalesMan.LastestUpdDateTime);
            // bao cao Rpt_UpdSalesManByDelear chon "top 1 ... order by LastestUpdDateTime desc" theo cot nay.
            s.LastestUpdDateTime = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { s.SalesManCode, s.SalesManName, s.Status });
        }).RequireAuthorization();


        // ===== #5692 BÁO CÁO THEO DÕI CẬP NHẬT NVBH THEO ĐẠI LÝ — `FrmRptUpdSalesManByDealer` (2010.HTC, CHUA_CO) =====
        // Nguồn: `ReportService.Rpt_UpdSalesManByDelear(bool dataWH)` → WS `Rpt_UpdSalesManByDelear`/`_WH`
        //   (`WSHTC.asmx.cs:31901`) → biz LIVE `Rpt_UpdSalesManByDelear_New20181115` (`BizHTC.zzzzCode.cs:16448`,
        //   `_dbMain` — bản `_WH` cùng SQL chạy `_dbWH`, Mini 1 CSDL nên gộp 1 route như #5684/#296/#1544).
        // SQL: với mỗi đại lý ACTIVE, lấy NVBH có `LastestUpdDateTime` MỚI NHẤT (`top 1 … order by … desc`,
        //   KHÔNG lọc SMStatus/SalesType), rồi `inner join Mst_SalesMan` theo SMCode ⇒ đại lý KHÔNG có bất kỳ
        //   NVBH nào bị LOẠI khỏi kết quả (inner join rớt NULL SMCode).
        // 🔴 Guard nguồn: `myCommon_CheckHTCDirect` bị COMMENT TRỌN (dòng 16499-16503) ⇒ KHÔNG guard — giữ đúng,
        //   không tự thêm `flagDirect`. `@strBUPatternOfUser` nạp nhưng SQL không dùng (ca thứ 11 của họ lỗi đã
        //   ghi ở #B45-#B53/#B269...) ⇒ scope BU VÔ HIỆU ở nguồn — port KHÔNG tự thêm lọc theo người gọi.
        // 📌 §12: `Mst_Dealer`→`Dealer` (BUCode/Status/DealerName đủ), `Mst_SalesMan`→`SalesMan`
        //   (`LastestUpdDateTime` đã có từ #B269, SalesManCode=SMCode) — KHÔNG cần entity mới.
        app.MapGet("/api/reports/upd-salesman-by-dealer", async (AppDbContext db, ITenantContext t) =>
        {
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && d.Status == "1").AsNoTracking().ToListAsync();
            var salesMen = await db.SalesMen.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var items = dealers
                .Select(d => new { d.DealerCode, d.DealerName,
                    latest = salesMen.Where(s => s.DealerCode == d.DealerCode)
                        .OrderByDescending(s => s.LastestUpdDateTime).FirstOrDefault() })
                .Where(x => x.latest != null)   // inner join Mst_SalesMan theo SMCode => dai ly khong co NVBH nao bi roi
                .Select(x => new { x.DealerCode, x.DealerName, SMCode = x.latest!.SalesManCode, x.latest.LastestUpdDateTime })
                .OrderBy(x => x.DealerCode, StringComparer.Ordinal)
                .ToList();
            return Results.Ok(new
            {
                count = items.Count, items,
                singleDbNote = "#5692: nguon co 2 ham (Main/WH) chay CUNG SQL tren 2 DB khac nhau qua dataWH; Mini 1 DB nen gop 1 route.",
                sourceNoGuardNote = "#5692: myCommon_CheckHTCDirect bi comment tron o nguon => KHONG co guard, port giu dung khong tu them flagDirect.",
                buScopeDeadNote = "#5692: @strBUPatternOfUser nap nhung SQL khong dung mot lan nao (ca thu 11 cua ho loi nay, sau #B45-#B53/#B269) => scope theo nguoi goi VO HIEU o nguon, port khong tu them loc.",
            });
        }).RequireAuthorization();


        // #5589 — Sửa PHÒNG BAN / LOẠI NVBH theo lô (Support_Mst_SalesMan_UpdateDepartmentAndSMType —
        // 2010.HTC Biz.HTC.WH.hkt.cs:7470). TWIN: chỉ `TERP.WSHTC.64` (99643). =====
        // 🔴 Nguồn có **BA nhánh update** tuỳ trường nào thực sự đổi (cả hai / chỉ phòng ban / chỉ loại) —
        //    chỉ ghi đúng cột đã đổi, không đụng cột kia. Giá trị mới để trống ⇒ **giữ giá trị hiện tại**.
        // 🔴 Guard nguồn: cặp (`DepartmentCode`, `SMType`) mới phải tồn tại trong `Mst_SalesManType`
        //    (master khoá kép) — MiniHTC CÓ master này nên guard đã port đủ.
        // 🔴 2 guard THIẾU, phát hiện khi đọc lại đầy đủ `:7620-7651`: (1) `SMStatus` KHÔNG được = "0" —
        //    nhân viên "đã nghỉ việc ở đại lý này" bị chặn sửa (`SaleManOffThisDealer`); (2) cả hai trường mới
        //    (`DepartmentCodeNew`+`SMTypeNew`) RỖNG CÙNG LÚC là lỗi input (`DepartmentCodeAndSalesTypeIsNotNull`,
        //    nguồn từ chối 400 dù "không đổi gì" — không phải chỉ bỏ qua lặng lẽ). Đã thêm cả hai.
        app.MapGet("/api/salesmen/dept-smtype-history", async (AppDbContext db, ITenantContext t, string? smCode) =>
        {
            var qy = db.SalesManUpdDeptSMTypeHiss.Where(h => h.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(smCode)) qy = qy.Where(h => h.SMCode == smCode.Trim().ToUpperInvariant());
            var items = await qy.OrderByDescending(h => h.Id).Take(500)
                .Select(h => new { h.SMCode, h.DepartmentCodeOld, h.DepartmentCodeNew, h.SMTypeOld, h.SMTypeNew, h.UpdDTime, h.UpdBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/salesmen/update-dept-smtype", async (SalesManUpdDeptDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // #5589
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.SMCode)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Chưa chọn nhân viên nào." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            int changedDept = 0, changedType = 0, skipped = 0;
            foreach (var r in rows)
            {
                var code = r.SMCode!.Trim().ToUpperInvariant();
                if (string.IsNullOrWhiteSpace(r.DepartmentCodeNew) && string.IsNullOrWhiteSpace(r.SMTypeNew))
                    return Results.BadRequest(new { error = $"{code}: mã phòng ban + loại NVBH không được cùng rỗng." });
                var sm = await db.SalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesManCode == code);
                if (sm is null) return Results.BadRequest(new { error = $"Không tìm thấy nhân viên {code}." });
                if (sm.Status == "0") return Results.BadRequest(new { error = $"Nhân viên {code} đã nghỉ việc ở đại lý này." });

                var deptOld = sm.DepartmentCode ?? "";
                var typeOld = sm.SalesType ?? "";
                // Giá trị mới để trống ⇒ giữ nguyên giá trị hiện tại (nguồn gán lại từ DB).
                var deptNew = string.IsNullOrWhiteSpace(r.DepartmentCodeNew) ? deptOld : r.DepartmentCodeNew!.Trim().ToUpperInvariant();
                var typeNew = string.IsNullOrWhiteSpace(r.SMTypeNew) ? typeOld : r.SMTypeNew!.Trim().ToUpperInvariant();

                var deptChanged = !string.Equals(deptOld, deptNew, StringComparison.OrdinalIgnoreCase);
                var typeChanged = !string.Equals(typeOld, typeNew, StringComparison.OrdinalIgnoreCase);
                if (!deptChanged && !typeChanged) { skipped++; continue; }

                // Guard: cặp (phòng ban, loại NVBH) phải có trong master khoá kép.
                var okPair = await db.SalesManTypes.AnyAsync(x => x.OrgId == t.OrgId && x.DepartmentCode == deptNew && x.SMType == typeNew);
                if (!okPair) return Results.BadRequest(new { error = $"Cặp phòng ban/loại NVBH ({deptNew}/{typeNew}) không có trong danh mục." });

                db.SalesManUpdDeptSMTypeHiss.Add(new SalesManUpdDeptSMTypeHis
                {
                    OrgId = t.OrgId, SMCode = code,
                    DepartmentCodeOld = deptOld, DepartmentCodeNew = deptNew,
                    SMTypeOld = typeOld, SMTypeNew = typeNew,
                    UpdDTime = now, UpdBy = who,
                });
                // Ba nhánh của nguồn: chỉ ghi đúng cột đã đổi.
                if (deptChanged) { sm.DepartmentCode = deptNew; changedDept++; }
                if (typeChanged) { sm.SalesType = typeNew; changedType++; }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { rows = rows.Count, changedDept, changedType, skipped });
        }).RequireAuthorization();


        app.MapDelete("/api/salesmen/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var s = await db.SalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesManCode == code);
            if (s is null) return Results.NotFound(new { code });
            db.SalesMen.Remove(s); await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        // Import hàng loạt NVBH thật từ Mst_SalesMan (SQL nguồn 2010.HTC, 18490 dòng thật). Dedupe theo SalesManCode.
        app.MapPost("/api/import/salesmen", async (List<ImportSalesManDto> rows, AppDbContext db, ITenantContext t) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu import." });
            int added = 0, skipped = 0;
            foreach (var r in rows)
            {
                if (string.IsNullOrWhiteSpace(r.SMCode) || string.IsNullOrWhiteSpace(r.SMName)) { skipped++; continue; }
                var code = r.SMCode.Trim().ToUpperInvariant();
                if (await db.SalesMen.AnyAsync(x => x.OrgId == t.OrgId && x.SalesManCode == code)) { skipped++; continue; }
                db.SalesMen.Add(new SalesMan
                {
                    OrgId = t.OrgId, SalesManCode = code, SalesManName = r.SMName.Trim(), DealerCode = r.DealerCode, DepartmentCode = r.DepartmentCode,
                    SalesType = r.SMType, Phone = r.SMPhoneNo, Email = r.SMEmail, Status = r.SMStatus == "0" ? "0" : "1",
                    Gender = r.SMGender, DateOfBirth = DateTime.TryParse(r.SMDateOfBirth, out var dob) ? dob : null, Address = r.SMAddress,
                    ProvinceCode = r.ProvinceCode, QualificationCode = r.QualificationCode, Specialized = r.SMSpecialized,
                    StartDate = DateTime.TryParse(r.SMStartDate, out var sd) ? sd : null, PositionCode = r.SMPostionCode,
                    SMHyundaiCode = r.SMHyundaiCode, IdentityCardNo = r.IdentityCardNo,
                    WebsiteLink = r.WebsiteLink, FacebookLink = r.FacebookLink, FanpageLink = r.FanpageLink, GroupLink = r.GroupLink, ZaloLink = r.ZaloLink, AccountHTA = r.AccountHTA
                });
                added++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { added, skipped, total = rows.Count });
        }).RequireAuthorization();


        // ===== Báo cáo đại lý (port 1:1 kiểu FrmBC*/Rpt — read-only + lọc + tổng hợp) =====
        app.MapGet("/api/reports/dealers", async (AppDbContext db, ITenantContext t, string? province, string? status) =>
        {
            var q = db.Dealers.Where(d => d.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(province)) q = q.Where(d => d.ProvinceCode == province);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(d => d.Status == status);
            var rows = await q.OrderBy(d => d.ProvinceCode).ThenBy(d => d.DealerCode)
                .Select(d => new { d.DealerCode, d.DealerName, d.ProvinceCode, d.Phone, d.Status }).ToListAsync();
            var byProvince = rows.GroupBy(r => r.ProvinceCode ?? "(chưa có)")
                .Select(g => new { province = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            return Results.Ok(new
            {
                total = rows.Count,
                active = rows.Count(r => r.Status == "1"),
                inactive = rows.Count(r => r.Status != "1"),
                byProvince,
                rows
            });
        }).RequireAuthorization();


        // ===== PDI - Kiểm tra trước giao xe (port 1:1 FrmMngDlr_PDIRequest) =====
        // #5780: PdiRequest la QUY TRINH KIEM TRA RIENG cua Mini (tu sinh ma PDI+timestamp, trang thai
        // Requested->Inspecting->Passed/Failed), KHONG phai ban port cua luong nguon Dlr_PDIRequest+
        // Dlr_PDIRequestDtl (proxy WS cheo sang DMS Sales, BizCarSv.DMSSales.cs:19/178) — nguon do da ghi
        // no cau truc o #743 ("Mini khong co ket noi DMS Sales thuc => ghi NO, khong bia"), KHONG DOI.
        // Bo loc duoi day CHI them vao QUY TRINH RIENG cua Mini (dealerCode/dateCreated da co san tren
        // entity, code la bien the cua dlrPDIReqNo) — khong lien quan nhanh DMS Sales proxy noi tren.
        // `dlrContractNo` (man nguon) KHONG co cot tuong duong trong PdiRequest — CHUA them (can quyet dinh
        // co nen mo rong entity hay khong), ghi no rieng ben duoi. Toggle Main/WH khong ap dung (Mini
        // khong mo hinh hoa 2 CSDL).
        app.MapGet("/api/pdi", async (AppDbContext db, ITenantContext t, string? status, string? vin,
            string? code, string? dealerCode, DateTime? dateCreatedFrom, DateTime? dateCreatedTo, string? dlrContractNo) =>
        {
            var q = db.PdiRequests.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(p => p.Status == status);
            if (!string.IsNullOrWhiteSpace(vin)) { var v = vin.Trim().ToUpperInvariant(); q = q.Where(p => p.Vin == v); }
            if (!string.IsNullOrWhiteSpace(code)) q = q.Where(p => p.Code.StartsWith(code!.Trim().ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(p => p.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(dlrContractNo)) { var c = dlrContractNo.Trim().ToUpperInvariant(); q = q.Where(p => p.DlrContractNo == c); }
            if (dateCreatedFrom is not null) q = q.Where(p => p.CreatedAt >= dateCreatedFrom.Value.Date);
            if (dateCreatedTo is not null) q = q.Where(p => p.CreatedAt < dateCreatedTo.Value.Date.AddDays(1));
            var items = await q.OrderByDescending(p => p.Id).Take(500).Select(p => new
            { p.Code, p.Vin, p.DealerCode, p.Status, p.Inspector, p.Result, p.CreatedAt, p.InspectedAt, p.DlrContractNo }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items
            });
        }).RequireAuthorization();


        app.MapPost("/api/pdi", async (PdiDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.Vin)) return Results.BadRequest(new { error = "Cần Vin." });
            var code = "PDI" + DateTime.Now.ToString("yyMMddHHmmss");
            var p = new PdiRequest
            {
                OrgId = t.OrgId,
                Code = code,
                Vin = dto.Vin.Trim().ToUpperInvariant(),
                DealerCode = dto.DealerCode ?? "",
                DlrContractNo = string.IsNullOrWhiteSpace(dto.DlrContractNo) ? null : dto.DlrContractNo.Trim().ToUpperInvariant(),
                Status = "Requested"
            };
            db.PdiRequests.Add(p); await db.SaveChangesAsync();
            return Results.Ok(new { p.Code, p.Vin, status = p.Status, p.DlrContractNo });
        }).RequireAuthorization();


        app.MapPost("/api/pdi/{code}/{action}", async (string code, string action, PdiResultDto? dto, AppDbContext db, ITenantContext t) =>
        {
            if (action is not ("start" or "pass" or "fail")) return Results.BadRequest(new { error = "action = start|pass|fail" });
            code = code.Trim().ToUpperInvariant();
            var p = await db.PdiRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Code == code);
            if (p is null) return Results.NotFound(new { code });
            if (action == "start") { if (p.Status != "Requested") return Results.BadRequest(new { error = "Sai trạng thái." }); p.Status = "Inspecting"; p.Inspector = dto?.Inspector; }
            else { if (p.Status != "Inspecting") return Results.BadRequest(new { error = "Chưa bắt đầu kiểm tra." }); p.Status = action == "pass" ? "Passed" : "Failed"; p.Result = dto?.Result; p.InspectedAt = DateTime.Now; }
            await db.SaveChangesAsync();
            return Results.Ok(new { p.Code, p.Vin, status = p.Status, p.Inspector, p.Result });
        }).RequireAuthorization();


        // ===== Thu hồi xe (port 1:1 FrmMngCarRetrieve / FrmNewCarRetrieve) =====
        // Audit #17: thêm StorageCode/ExpectedStartDate/ExpectedEndDate/FlagEarlyCancel/RetrieveRemark.
        // 🔴 #117 parity với biz nguồn `StorageCarRetrieveCreate/Approve/DetailUpdate/DetailDel_New20181119`
        //    (Biz.HTC.WH.cs 69175 / 69828 / 70205 / 70418), bảng nguồn là CẶP Sto_CarRetrieve + …Detail.
        //    GAP đã vá: (a) mã trạng thái "Pending/Approved/Rejected" → **"P"/"A"/"R"** theo `TConst.Stage`;
        //    (b) thêm `RetrieveOrderNo` (số lệnh, nhiều xe chung một lệnh ở nguồn), `RetrieveDtlStatus`,
        //    `DeliveryOrderNo`, `CreatedBy`, `ApprovedBy`; (c) thêm guard xe của nguồn (`myCar_CheckCar`)
        //    và guard `SPL_SPSupportRetail`; (d) thêm endpoint sửa/xoá dòng.
        // ⚠️ Nguồn ghi song song `_dbMain` + `_dbWH` — MiniHTC một DB, nợ `_dbWH` chung fleet.
        app.MapGet("/api/retrieves", async (AppDbContext db, ITenantContext t, string? status, string? orderNo) =>
        {
            var q = db.CarRetrieves.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.RetrieveStatus == status);
            if (!string.IsNullOrWhiteSpace(orderNo)) q = q.Where(r => r.RetrieveOrderNo == orderNo);
            var rows = await q.OrderByDescending(r => r.Id).Take(500).AsNoTracking().ToListAsync();
            // #313 LastDeliveryOrderNo / LastStorageCode / LastDeliveryOutDate KHÔNG phải cột DB: nguồn
            // (SalesService.SearchCarRetrieve:9354 ← BaseService.SearchCarAndJoinInfo ← CarCarGetList) ghép từ LỆNH GIAO
            // hiện tại của xe (Delivery_Order_No, CDOD.StorageCode, CDOD.DeliveryOutDate). Mini: dòng DO mới nhất theo VIN.
            var vins = rows.Select(r => r.Vin).Distinct().ToList();
            var lastDo = (await (from c in db.DeliveryOrderCars
                                 join d in db.DeliveryOrders on c.DoId equals d.Id
                                 where c.OrgId == t.OrgId && vins.Contains(c.Vin)
                                 select new { c.Id, c.Vin, d.DoNo, c.StorageCode, c.DeliveryOutDate }).ToListAsync())
                .GroupBy(x => x.Vin).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Id).First());
            var items = rows.Select(r =>
            {
                lastDo.TryGetValue(r.Vin, out var ld);
                return new
                { r.Code, r.RetrieveOrderNo, r.Vin, r.DealerCode, r.StorageCode, r.ExpectedStartDate, r.ExpectedEndDate,
                  r.FlagEarlyCancel, r.RetrieveRemark, r.DeliveryOrderNo, r.RetrieveStatus, r.RetrieveDtlStatus,
                  r.CreatedDate, r.CreatedBy, r.ApprovedDate, r.ApprovedBy,
                  r.RetrieveOutDate, r.RetrieveEndDate, r.LogLUDateTime, r.LogLUBy,
                  r.CarId, r.RetrieveStartDate, r.Remark,   // #Round 125 §12
                  LastDeliveryOrderNo = ld?.DoNo, LastStorageCode = ld?.StorageCode, LastDeliveryOutDate = ld?.DeliveryOutDate };
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/retrieves", async (RetrieveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.Vin)) return Results.BadRequest(new { error = "CommonAppData_VINIsEmpty" });
            if (string.IsNullOrWhiteSpace(dto.StorageCode)) return Results.BadRequest(new { error = "StorageCarRetrieveCreate_InvalidStorageType" });
            if (dto.ExpectedStartDate is null || dto.ExpectedEndDate is null) return Results.BadRequest(new { error = "StorageCarRetrieveCreate_InvalidDetailExpectedEndDate" });
            var vin = dto.Vin.Trim().ToUpperInvariant();
            // 🔴 #Round 110 ĐÃ TRẢ NỢ 1:1 guard `myCar_CheckCar` của nguồn (Biz.HTC.WH.cs:69303-69315) trên CarVinMaster:
            //    tồn tại + Active · `DeliveryStatus = "F"` (ĐÃ GIAO tới đại lý) · `FlagAllowChangeVIN = "0"` ·
            //    `VINFreeStatus = "0"` (đã map VIN).
            var car = await db.CarVinMasters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin);
            if (car is null || car.FlagActive != "1")
                return Results.BadRequest(new { error = "StorageCarRetrieveCreate_TableDetailBeBlank", vin });
            if (car.DeliveryStatus != "F")
                return Results.BadRequest(new { error = "StorageCarRetrieveCreate_CarBelongToAnotherDealer", vin });
            if (car.FlagAllowChangeVIN != "0" || car.VINFreeStatus != "0")
                return Results.BadRequest(new { error = "StorageCarRetrieveCreate_InvalidDetailRetrieveEndDate", vin });

            // 🔴 Guard nguồn (69448-69466) ĐÃ port được vì có sẵn entity: xe đang có hỗ trợ bán lẻ
            //    (`SPL_SPSupportRetail`) thì KHÔNG được thu hồi.
            if (await db.SPSupportRetails.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vin))
                return Results.BadRequest(new { error = "StorageCarRetrieveCreate_ExistCar_DocReqDtl", vin });

            var code = "TH" + DateTime.Now.ToString("yyMMddHHmmss");
            var r = new CarRetrieve
            {
                OrgId = t.OrgId, Code = code,
                // Số LỆNH của nguồn: nhiều xe có thể dùng chung một lệnh; không truyền thì dùng chính mã phiếu.
                RetrieveOrderNo = string.IsNullOrWhiteSpace(dto.RetrieveOrderNo) ? code : dto.RetrieveOrderNo!.Trim(),
                Vin = vin,
                DealerCode = dto.DealerCode ?? "", StorageCode = dto.StorageCode.Trim().ToUpperInvariant(),
                ExpectedStartDate = dto.ExpectedStartDate, ExpectedEndDate = dto.ExpectedEndDate,
                FlagEarlyCancel = dto.FlagEarlyCancel, RetrieveRemark = dto.RetrieveRemark,
                DeliveryOrderNo = "", // nguồn luôn ghi rỗng khi tạo
                RetrieveStatus = "P", RetrieveDtlStatus = "P",
                CreatedBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system",
                CarId = dto.CarId, RetrieveStartDate = dto.RetrieveStartDate, Remark = dto.Remark,   // #Round 125 §12
            };
            db.CarRetrieves.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new
            {
                r.Code, r.RetrieveOrderNo, r.Vin, r.StorageCode, r.RetrieveStatus,
                r.CarId, r.RetrieveStartDate, r.Remark,   // #Round 125 §12
                debtNote = "ĐÃ TRẢ NỢ 1:1 guard myCar_CheckCar (Biz.HTC.WH.cs:69303-69315) trên CarVinMaster: FlagActive='1', DeliveryStatus='F', FlagAllowChangeVIN='0', VINFreeStatus='0'."
            });
        }).RequireAuthorization();


        app.MapPost("/api/retrieves/{code}/{action}", async (string code, string action, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve" or "reject")) return Results.BadRequest(new { error = "StorageCarRetrieveApprove_InvalidFlagUnapprove" });
            code = code.Trim().ToUpperInvariant();
            var r = await db.CarRetrieves.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Code == code);
            if (r is null) return Results.NotFound(new { error = "CommonAppData_StorageStorageRetrieveNotFound", code });
            // 🔴 Mã trạng thái theo `TConst.Stage` của nguồn: "P" → "A" / "R" (sửa ở #117).
            if (r.RetrieveStatus != "P") return Results.BadRequest(new { error = "StorageCarRetrieveApprove_InvalidFlagUnapprove", status = r.RetrieveStatus });
            r.RetrieveStatus = action == "approve" ? "A" : "R";
            r.RetrieveDtlStatus = r.RetrieveStatus; // bản phẳng: đầu và dòng là một, đồng bộ luôn
            r.ApprovedDate = DateTime.Now;
            r.ApprovedBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { r.Code, r.Vin, r.RetrieveStatus });
        }).RequireAuthorization();


        // Sửa dòng thu hồi — nguồn `StorageCarRetrieveDetailUpdate` (Biz.HTC.WH.cs:70205) ghi
        // StorageCode / ExpectedStartDate / ExpectedEndDate / Remark, và `DeliveryOrderNo` (chỉ ở đây mới có giá trị).
        app.MapPost("/api/retrieves/{code}/detail", async (string code, RetrieveDetailDto dto, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var r = await db.CarRetrieves.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Code == code);
            if (r is null) return Results.NotFound(new { error = "CommonAppData_StorageStorageRetrieveNotFound", code });
            if (r.RetrieveStatus != "P") return Results.BadRequest(new { error = "StorageCarRetrieveDetailUpdate", status = r.RetrieveStatus });
            if (!string.IsNullOrWhiteSpace(dto.StorageCode)) r.StorageCode = dto.StorageCode!.Trim().ToUpperInvariant();
            if (dto.ExpectedStartDate is not null) r.ExpectedStartDate = dto.ExpectedStartDate;
            if (dto.ExpectedEndDate is not null) r.ExpectedEndDate = dto.ExpectedEndDate;
            r.DeliveryOrderNo = dto.DeliveryOrderNo;
            r.RetrieveRemark = dto.RetrieveRemark;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.Code, r.StorageCode, r.ExpectedStartDate, r.ExpectedEndDate, r.DeliveryOrderNo });
        }).RequireAuthorization();


        // Xoá dòng thu hồi — nguồn `StorageCarRetrieveDetailDel` (Biz.HTC.WH.cs:70418).
        app.MapPost("/api/retrieves/{code}/detail-delete", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var r = await db.CarRetrieves.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Code == code);
            if (r is null) return Results.NotFound(new { error = "CommonAppData_StorageStorageRetrieveNotFound", code });
            if (r.RetrieveStatus != "P") return Results.BadRequest(new { error = "StorageCarRetrieve_Del", status = r.RetrieveStatus });
            db.CarRetrieves.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        // ===== Hủy xe (port 1:1 FrmCarCancel / FrmMngCarCancel) =====
        // Audit #18: rename Reason→CarCancelRemark; thêm FlagEarlyCancel/FlagMapVIN; guard CancelTypeCode bắt buộc
        app.MapGet("/api/cancels", async (AppDbContext db, ITenantContext t, string? status) =>
        {
            var q = db.CarCancels.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(c => c.Status == status);
            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new
            { c.Code, c.Vin, c.CancelTypeCode, c.CarCancelRemark, c.FlagEarlyCancel, c.FlagMapVIN, c.Status, c.CreatedAt, c.ApprovedAt,
              c.CreatedBy, c.LogLUDateTime, c.LogLUBy,   // §12
              // #201 §12: trạng thái THẬT của xe nằm ở `Car_Car.FlagActive`, không phải cột Status của nhật ký.
              flagActive = db.CarVinMasters.Where(m => m.OrgId == t.OrgId && m.VIN == c.Vin).Select(m => m.FlagActive).FirstOrDefault(),
              carCancelDate = db.CarVinMasters.Where(m => m.OrgId == t.OrgId && m.VIN == c.Vin).Select(m => m.CarCancelDate).FirstOrDefault(),
              // check_cot_1to1.py báo FrmMngCarCancel/RejectCar thiếu `CarCancelTypeView` — đây là tên hiển thị
              // của `CancelTypeCode`, lấy qua combo category generic "CarCancelType" (MasterCatalog, dòng ~164)
              // đã có sẵn, không phải cột lưu riêng — join MasterItem theo Category+Code để trả displayName.
              carCancelTypeView = db.Masters.Where(m => m.OrgId == t.OrgId && m.Category == "CarCancelType" && m.Code == c.CancelTypeCode).Select(m => m.Name).FirstOrDefault()
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== 🔴 #201 HUỶ XE — `CarCarCancel_New20181119` (DataWH/Biz.HTC.WH.cs:59995) =====
        // BƯỚC 3B: md5 **vùng hàm** 59995-60400 = `38788ac1` KHỚP 2 máy (file này có lệch ở chỗ khác — xem #196/#197).
        // TWIN: **cả hai bit** WSHTC 32 và 64 cùng gọi `_New20181119` ⇒ không lệch. Cặp lệnh của nguồn đúng HAI cái:
        //   `CarCarCancel_New20181119` (huỷ) và `CarCarReActive_New20181119` (60200, kích hoạt lại) — KHÔNG có
        //   lệnh duyệt/từ chối nào ⇒ `/api/cancels/{code}/{action}` cũ là BỊA (đã gỡ, xem ghi chú bên dưới).
        //
        // 🔴 Nguồn KHÔNG có bảng huỷ riêng: ghi thẳng **5 cột của `Car_Car`** —
        //   huỷ: `FlagActive="0"`, `CarCancelType`, `CarCancelRemark`, `CarCancelDate=hôm nay`, `CarCancelBy`;
        //   kích hoạt lại: `FlagActive="1"`, `CarCancelType="NONE"`, `CarCancelRemark`, hai cột mốc về **NULL**.
        //   Bảng `CarCancels` của port cũ giữ lại làm NHẬT KÝ, nhưng nay phải ghi kèm 5 cột thật.
        //
        // BỐN GUARD của nguồn (60064-60140), port đủ:
        //  1. `CarCancelType` rỗng ⇒ `CarCarCancel_InvalidCarCancelType`;
        //  2. xe phải tồn tại và đang `FlagActive = Active`;
        //  3. 🔴 **tổng thanh toán phải bằng 0** — còn dòng `Pmt_PaymentDetail` ⇒ `CarCarCancel_PaymentMustBeZero`;
        //  4. 🔴 **không được có lệnh giao xe** — còn dòng `Car_DeliveryOrderDetail` ⇒ `CarCarCancel_CarDeliveryOrderExisting`.
        app.MapPost("/api/cancels", async (CancelDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.Vin))
                return Results.BadRequest(new { error = "Cần Vin.", code = "CommonAppData_VINIsEmpty" });
            if (string.IsNullOrWhiteSpace(dto.CancelTypeCode) || dto.CancelTypeCode.Trim().ToUpperInvariant() == "NONE")
                return Results.BadRequest(new { error = "Cần loại hủy (CancelTypeCode) hợp lệ.", code = "CarCarCancel_InvalidCarCancelType" });

            var vinC = dto.Vin.Trim().ToUpperInvariant();
            var cvmC = await db.CarVinMasters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vinC);
            // guard 2 — xe phải tồn tại và đang hoạt động (nguồn: strFlagActiveListToCheck = Flag.Active).
            if (cvmC is null) return Results.NotFound(new { error = $"Không tìm thấy xe {vinC}.", code = "CommonAppData_CarCarNotFound", vin = vinC });
            if ((cvmC.FlagActive ?? "1") != "1")
                return Results.BadRequest(new { error = $"Xe {vinC} đang không hoạt động — không huỷ lại được.", code = "CommonAppData_CarCarStatusNotMatched" });
            // guard 3 — còn phát sinh thanh toán thì KHÔNG huỷ.
            // #350 port 1:1 `CarCarCancel_New20181119` (Biz.HTC.WH.cs:58290-58309) + `mySql_GetClauseSelect_ForGetCarPaymentTotal`:
            //   Σ Pmt_PaymentDetail.Amount theo **CarId**, chỉ phiếu PaymentStatus ∈ {A,F}; khác 0 ⇒ `CarCarCancel_PaymentMustBeZero`.
            //   Bản cũ đọc bảng SONG SINH `PmtLines` (RefNo = VIN) ⇒ bỏ sót mọi thanh toán thật ở PmtPaymentDetails.
            var carIdC = string.IsNullOrWhiteSpace(cvmC.CarId) ? vinC : cvmC.CarId!;
            var paidC = (await (from d in db.PmtPaymentDetails join p in db.PmtPayments on d.PaymentNo equals p.PaymentNo
                                where d.OrgId == t.OrgId && p.OrgId == t.OrgId && d.CarId == carIdC && (p.PaymentStatus == "A" || p.PaymentStatus == "F")
                                select d.Amount).ToListAsync()).Sum(a => a ?? 0m);
            if (paidC != 0m)
                return Results.BadRequest(new { error = $"Xe {vinC} đã phát sinh thanh toán — tổng thanh toán phải bằng 0.", code = "CarCarCancel_PaymentMustBeZero", AmountTotal = paidC });
            // guard 4 — đã nằm trong lệnh giao xe thì KHÔNG huỷ.
            if (await db.DeliveryOrderCars.AnyAsync(x => x.OrgId == t.OrgId && x.Vin == vinC))
                return Results.BadRequest(new { error = $"Xe {vinC} đang nằm trong lệnh giao xe — không huỷ được.", code = "CarCarCancel_CarDeliveryOrderExisting" });
            var code = "HX" + DateTime.Now.ToString("yyMMddHHmmss");
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var c = new CarCancel
            {
                OrgId = t.OrgId, Code = code, Vin = dto.Vin.Trim().ToUpperInvariant(),
                CancelTypeCode = dto.CancelTypeCode.Trim(), CarCancelRemark = dto.CarCancelRemark,
                FlagEarlyCancel = dto.FlagEarlyCancel, FlagMapVIN = dto.FlagMapVIN,
                Status = "Requested",
                CreatedBy = who,
                LogLUDateTime = DateTime.Now,
                LogLUBy = who
            };
            db.CarCancels.Add(c);
            // #201: ghi 5 cột THẬT của `Car_Car` — đây mới là chỗ nguồn lưu trạng thái huỷ.
            cvmC.FlagActive = "0";
            cvmC.CarCancelType = dto.CancelTypeCode.Trim();
            cvmC.CarCancelRemark = dto.CarCancelRemark;
            cvmC.CarCancelDate = DateTime.Now;
            cvmC.CarCancelBy = who;
            cvmC.LogLUDateTime = DateTime.Now; cvmC.LogLUBy = cvmC.CarCancelBy;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.Code, c.Vin, status = c.Status, flagActive = cvmC.FlagActive,
                                    cvmC.CarCancelType, cvmC.CarCancelDate, cvmC.CarCancelBy,
                                    c.CreatedBy, c.LogLUDateTime, c.LogLUBy });
        }).RequireAuthorization();


        // ===== KÍCH HOẠT LẠI XE ĐÃ HUỶ — `CarCarReActive_New20181119` (DataWH/Biz.HTC.WH.cs:58408) =====
        // Lệnh thứ hai của cặp huỷ/kích hoạt lại (xem chú thích #201 ngay trên). Guard: xe phải tồn tại và đang `FlagActive = Inactive`
        // (`myCar_CheckCar(Exist=Active, FlagActiveListToCheck=Inactive)`); ghi 5 cột `Car_Car`: FlagActive="1", CarCancelType="NONE",
        // CarCancelRemark = tham số, CarCancelDate = NULL, CarCancelBy = NULL (nguồn KHÔNG ghi LogLU* ở lệnh này).
        app.MapPost("/api/cancels/{vin}/reactivate", async (string vin, CancelReactiveDto? dto, AppDbContext db, ITenantContext t) =>
        {
            var v = (vin ?? "").Trim().ToUpperInvariant();
            var cvm = await db.CarVinMasters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == v);
            if (cvm is null) return Results.NotFound(new { error = $"Không tìm thấy xe {v}.", code = "CommonAppData_CarCarNotFound", vin = v });
            if ((cvm.FlagActive ?? "1") != "0")
                return Results.BadRequest(new { error = $"Xe {v} đang hoạt động — không cần kích hoạt lại.", code = "CommonAppData_CarCarStatusNotMatched", vin = v, flagActive = cvm.FlagActive });
            cvm.FlagActive = "1";
            cvm.CarCancelType = "NONE";
            cvm.CarCancelRemark = dto?.CarCancelRemark;
            cvm.CarCancelDate = null;
            cvm.CarCancelBy = null;
            await db.SaveChangesAsync();
            return Results.Ok(new { vin = v, flagActive = cvm.FlagActive, cvm.CarCancelType, cvm.CarCancelRemark, cvm.CarCancelDate, cvm.CarCancelBy });
        }).RequireAuthorization();


        // ⚠️ #201 ĐÃ BỎ `POST /api/cancels/{code}/{action}` (approve|reject) — **nguồn KHÔNG có lệnh duyệt huỷ xe**.
        //    Đã quét CẢ HAI cổng `TERP.WSHTC` (32-bit) và `TERP.WSHTC.64` (đúng luật `C0-ducentesimusnonagesimusquartus`):
        //    toàn hệ chỉ có **hai** lệnh cho việc này — `CarCarCancel_New20181119` và `CarCarReActive_New20181119`.
        //    Huỷ xe có hiệu lực NGAY khi gọi lệnh (ghi `Car_Car.FlagActive="0"`), không qua bước duyệt nào;
        //    "kích hoạt lại" là lệnh RIÊNG, không phải trạng thái của phiếu huỷ.
        //    ⇒ Từ vựng `Requested/Approved/Rejected` của port cũ cũng không có ở nguồn; cột `CarCancel.Status`
        //    nay chỉ còn là nhãn nhật ký nội bộ, trạng thái thật nằm ở `CarVinMaster.FlagActive`.

        // ===== Cấu hình hệ thống (port 1:1 FrmMngConfig*/Setup) =====
        app.MapGet("/api/configs", async (AppDbContext db, ITenantContext t, string? q) =>
        {
            var query = db.Configs.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(c => c.ConfigKey.Contains(q));
            var items = await query.OrderBy(c => c.ConfigKey).Select(c => new { c.ConfigKey, c.ConfigValue, c.Description, c.UpdatedAt }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/configs", async (ConfigDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ConfigKey)) return Results.BadRequest(new { error = "Cần ConfigKey." });
            var key = dto.ConfigKey.Trim();
            var c = await db.Configs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ConfigKey == key);
            if (c is null) { c = new SysConfig { OrgId = t.OrgId, ConfigKey = key }; db.Configs.Add(c); }
            c.ConfigValue = dto.ConfigValue ?? ""; c.Description = dto.Description; c.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.ConfigKey, c.ConfigValue });
        }).RequireAuthorization();


        app.MapDelete("/api/configs/{key}", async (string key, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.Configs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ConfigKey == key);
            if (c is null) return Results.NotFound(new { key });
            db.Configs.Remove(c); await db.SaveChangesAsync();
            return Results.Ok(new { deleted = key });
        }).RequireAuthorization();


        // ===== Kế hoạch/chỉ tiêu KD (port 1:1 FrmMngBusinessPlan) =====
        app.MapGet("/api/plans", async (AppDbContext db, ITenantContext t, string? month, string? dealer) =>
        {
            var q = db.BusinessPlans.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(month)) q = q.Where(p => p.Month == month);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(p => p.DealerCode == dealer);
            var rows = await q.OrderBy(p => p.Month).ThenBy(p => p.DealerCode).Take(500).Select(p => new
            { p.DealerCode, p.ModelCode, p.Month, p.TargetQty, p.ActualQty, achieve = p.TargetQty == 0 ? 0 : Math.Round(p.ActualQty * 100.0 / p.TargetQty, 1), p.UpdatedAt }).ToListAsync();   // #1271 §12
            return Results.Ok(new { count = rows.Count, totalTarget = rows.Sum(r => r.TargetQty), totalActual = rows.Sum(r => r.ActualQty), rows });
        }).RequireAuthorization();


        app.MapPost("/api/plans", async (PlanDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode) || string.IsNullOrWhiteSpace(dto.ModelCode) || string.IsNullOrWhiteSpace(dto.Month))
                return Results.BadRequest(new { error = "Cần DealerCode, ModelCode, Month (YYYYMM)." });
            var dealer = dto.DealerCode.Trim().ToUpperInvariant(); var model = dto.ModelCode.Trim().ToUpperInvariant(); var month = dto.Month.Trim();
            var p = await db.BusinessPlans.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.ModelCode == model && x.Month == month);
            if (p is null) { p = new BusinessPlan { OrgId = t.OrgId, DealerCode = dealer, ModelCode = model, Month = month }; db.BusinessPlans.Add(p); }
            p.TargetQty = dto.TargetQty; if (dto.ActualQty.HasValue) p.ActualQty = dto.ActualQty.Value; p.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.DealerCode, p.ModelCode, p.Month, p.TargetQty, p.ActualQty });
        }).RequireAuthorization();


        // audit 2026-09-03: vòng đời duyệt kế hoạch KD (FrmMngBusinessPlan) — Pending→Approved1→Approved2(→Cancelled nếu ACTUAL).
        app.MapGet("/api/planheaders", async (AppDbContext db, ITenantContext t, string? dealer, string? status, int? year) =>
        {
            var q = db.BusinessPlanHeaders.Where(h => h.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(h => h.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(h => h.Status == status);
            if (year.HasValue) q = q.Where(h => h.YearPlan == year.Value);
            var items = await q.OrderByDescending(h => h.Id).Take(500)
                .Select(h => new { h.BusinessPlanCode, h.DealerCode, h.YearPlan, h.Version, h.Status, h.HTCStaffInCharge, h.CreatedAt, h.Approve1At, h.Approve2At, h.CancelledAt,
                    h.Approve1By, h.Approve2By, h.TimesPlan, h.LogLUDateTime, h.LogLUBy,
                    h.CreatedDate, h.CreatedBy, h.AreaCodeDealer, h.AreaNameDealer, h.PlanType, h.FlagActive, h.MonthPlan }).ToListAsync();   // #1226 & Round 123 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/planheaders", async (PlanHeaderDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode))
                return Results.BadRequest(new { error = "Cần DealerCode.", code = "CommonAppData_InvalidDealerCode" });
            if (dto.YearPlan <= 0)
                return Results.BadRequest(new { error = "Cần YearPlan.", code = "BPL_BusinessPlan_Create_InvalidYearPlan" });
            var dealer = dto.DealerCode.Trim().ToUpperInvariant();
            var ver = dto.Version == "ACTUAL" ? "ACTUAL" : "INIT";
            if (await db.BusinessPlanHeaders.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.YearPlan == dto.YearPlan && x.Version == ver))
                return Results.BadRequest(new { error = $"Kế hoạch năm {dto.YearPlan} của đại lý {dealer} phiên bản {ver} đã tồn tại.", code = "BPL_BusinessPlan_Create_ExistBusinessPlanDealer" });

            var code = $"BPL{dto.YearPlan}-{dealer}-{(await db.BusinessPlanHeaders.CountAsync(h => h.OrgId == t.OrgId) + 1):D4}";
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var h = new BusinessPlanHeader
            {
                OrgId = t.OrgId, BusinessPlanCode = code, DealerCode = dealer, YearPlan = dto.YearPlan,
                Version = ver,
                Status = "P",   // TConst.BusinessPlanStatus.Pending (BizHTC.zTemp.cs:48481)
                HTCStaffInCharge = dto.HTCStaffInCharge,
                CreatedDate = dto.CreatedDate ?? DateTime.Now,
                CreatedBy = dto.CreatedBy ?? who,
                AreaCodeDealer = dto.AreaCodeDealer,
                AreaNameDealer = dto.AreaNameDealer,
                PlanType = dto.PlanType,
                FlagActive = dto.FlagActive ?? "1",
                MonthPlan = dto.MonthPlan,
                LogLUDateTime = DateTime.Now,
                LogLUBy = who
            };
            db.BusinessPlanHeaders.Add(h); await db.SaveChangesAsync();
            return Results.Ok(new { h.BusinessPlanCode, h.Status, h.CreatedDate, h.CreatedBy, h.AreaCodeDealer, h.AreaNameDealer, h.PlanType, h.FlagActive, h.MonthPlan, h.LogLUDateTime, h.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/planheaders/{code}/approve1", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var h = await db.BusinessPlanHeaders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BusinessPlanCode == code);
            if (h is null) return Results.NotFound(new { error = $"Không tìm thấy kế hoạch {code}.", code = "CommonAppData_BusinessPlanNotFound" });
            if (h.Status != "P") return Results.BadRequest(new { error = "Trạng thái kế hoạch kinh doanh không hợp lệ!", code = "BPL_BusinessPlan_Save_InvalidBusinessPlanStatus" });
            h.Status = "A1"; h.Approve1At = DateTime.Now; h.Approve1By = user.Identity?.Name ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { h.BusinessPlanCode, h.Status });
        }).RequireAuthorization();


        app.MapPost("/api/planheaders/{code}/approve2", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var h = await db.BusinessPlanHeaders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BusinessPlanCode == code);
            if (h is null) return Results.NotFound(new { error = $"Không tìm thấy kế hoạch {code}.", code = "CommonAppData_BusinessPlanNotFound" });
            if (h.Status != "A1") return Results.BadRequest(new { error = "Trạng thái kế hoạch kinh doanh không hợp lệ!", code = "CommonAppData_BusinessPlanStatusNotMatched" });
            h.Status = "A2"; h.Approve2At = DateTime.Now; h.Approve2By = user.Identity?.Name ?? "system";
            // 🔴 Nguồn ghi trạng thái DÒNG là "A" (KHÔNG phải "A2" như header) — BizHTC.zTemp.cs:50221.
            var dtls = await db.BusinessPlanDtls.Where(x => x.OrgId == t.OrgId && x.BusinessPlanCode == code).ToListAsync();
            foreach (var dl in dtls) dl.BusinessPlanDtlStatus = "A";
            await db.SaveChangesAsync();
            return Results.Ok(new { h.BusinessPlanCode, h.Status });
        }).RequireAuthorization();


        // ===== #177 BỎ DUYỆT CẤP 2 kế hoạch kinh doanh — `BPL_BusinessPlan_UnApprove2` =====
        // Nguồn: `TERP.BizHTC/DataWH/BizHTC.zTemp.cs:50378` (csproj 276). BƯỚC 3B: md5 cả file `dbb71f7d` KHỚP 2 máy.
        //
        // 🔴 TWIN LỆCH BIT — hai bề mặt KHÁC HẲN NHAU về số cấp duyệt:
        //    · WS **32-bit**: `BPL_BusinessPlan_Approve` + `_UnApprove`          (duyệt MỘT cấp)
        //    · WS **64-bit**: `_Approve1` + `_Approve2` + `_UnApprove2`          (duyệt HAI cấp)
        //    Canonical = 64-bit (hai cấp) — đúng như port đang làm.
        //
        // 🔴 SỬA MỘT HIỂU SAI HÀNH ĐỘNG (cùng lớp #167 `PRD_..._Cancel` và #172 `_RejectGrtClaim`):
        //    Port cũ đặt endpoint này là `/cancel` và **chỉ ghi `CancelledAt`, giữ nguyên `Status = "A2"`**,
        //    kèm ghi chú "nguồn không có mã huỷ nên giữ A2". Guard thì trace ĐÚNG (`A2` + `ACTUAL`),
        //    nhưng **hành động thì sai**: nguồn không huỷ gì cả — nó **BỎ DUYỆT**, đưa kế hoạch **về "P"**
        //    và **XOÁ SẠCH** `Appr1DTime`/`Appr1By`/`Appr2DTime`/`Appr2By`/`TimesPlan` (nguồn gán `DBNull.Value`).
        //    Hệ quả của port cũ: kế hoạch **kẹt vĩnh viễn ở "A2"**, không bao giờ sửa/duyệt lại được.
        //    ⇒ Đổi tên endpoint theo NGHĨA THẬT: `/unapprove2`.
        //
        // Guard nguồn (`BPL_BusinessPlan_CheckDB`): `BusinessPlanStatus = "A2"` **và** `Version = "ACTUAL"`
        //   ⇒ chỉ bỏ duyệt được bản kế hoạch THỰC TẾ đã duyệt cấp 2, không đụng bản "INIT".
        // RBAC: nguồn gọi `myCommon_CheckHTCDirect` — nợ chung fleet.
        app.MapPost("/api/planheaders/{code}/unapprove2", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var h = await db.BusinessPlanHeaders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BusinessPlanCode == code);
            if (h is null) return Results.NotFound(new { error = $"Không tìm thấy kế hoạch {code}.", code = "CommonAppData_BusinessPlanNotFound" });
            if (h.Status != "A2")
                return Results.BadRequest(new { error = $"Kế hoạch đang ở '{h.Status}' — chỉ bỏ duyệt được bản đã duyệt cấp 2 (A2).", code = "CommonAppData_BusinessPlanStatusNotMatched" });
            if (h.Version != "ACTUAL")
                return Results.BadRequest(new { error = $"Phiên bản '{h.Version}' — chỉ bỏ duyệt được bản THỰC TẾ (ACTUAL).", code = "BPL_BusinessPlan_UnApprove2_InvalidVersion" });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            // Nguồn ghi lại đúng bộ này: trạng thái về "P", Version giữ "ACTUAL", năm cột mốc duyệt về NULL.
            h.Status = "P";
            h.Version = "ACTUAL";
            h.Approve1At = null; h.Approve1By = null;
            h.Approve2At = null; h.Approve2By = null;
            h.TimesPlan = null;
            h.LogLUDateTime = DateTime.Now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.BusinessPlanCode, h.Status, h.Version,
                h.Approve1At, h.Approve1By, h.Approve2At, h.Approve2By, h.TimesPlan, h.LogLUDateTime, h.LogLUBy });
        }).RequireAuthorization();



        app.MapGet("/api/planheaders/statuses", () => Results.Ok(new
        {
            statuses = new[] {
                new { code = "P", name = "Chờ duyệt" },
                new { code = "A1", name = "Đã duyệt cấp 1" },
                new { code = "A2", name = "Đã duyệt cấp 2" },
                new { code = "A", name = "Đã duyệt (dùng cho dòng chi tiết)" } },
            versions = new[] { "INIT", "ACTUAL" },
            note = "Nguồn KHÔNG có mã huỷ. Thao tác duy nhất lùi trạng thái là BỎ DUYỆT CẤP 2 (`/unapprove2`): A2 → P và xoá sạch mốc duyệt.",
        })).RequireAuthorization();


        // 🔴 DÒNG chi tiết kế hoạch KD (BPL_BusinessPlanDtl) — 3 loại × 12 tháng theo từng Model.
        app.MapGet("/api/planheaders/{code}/lines", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.BusinessPlanHeaders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BusinessPlanCode == code);
            if (h is null) return Results.NotFound(new { error = $"Không tìm thấy kế hoạch {code}.", code = "CommonAppData_BusinessPlanNotFound" });
            var lines = await db.BusinessPlanDtls.Where(l => l.OrgId == t.OrgId && l.BusinessPlanCode == code)
                .OrderBy(l => l.ModelCode).Select(l => new
                {
                    l.Id, l.ModelCode, l.BusinessPlanDtlStatus, l.VersionDtl, l.Rtl_TotalQtyDeal, l.BO_TotalQtyBO,
                    l.Rtl_QtyM, l.Ord_QtyM, l.BO_QtyM,
                    l.Rtl_QtyM1, l.Rtl_QtyM2, l.Rtl_QtyM3, l.Rtl_QtyM4, l.Rtl_QtyM5, l.Rtl_QtyM6, l.Rtl_QtyM7, l.Rtl_QtyM8, l.Rtl_QtyM9, l.Rtl_QtyM10, l.Rtl_QtyM11, l.Rtl_QtyM12, l.Ord_QtyM1, l.Ord_QtyM2, l.Ord_QtyM3, l.Ord_QtyM4, l.Ord_QtyM5, l.Ord_QtyM6, l.Ord_QtyM7, l.Ord_QtyM8, l.Ord_QtyM9, l.Ord_QtyM10, l.Ord_QtyM11, l.Ord_QtyM12, l.BO_QtyM1, l.BO_QtyM2, l.BO_QtyM3, l.BO_QtyM4, l.BO_QtyM5, l.BO_QtyM6, l.BO_QtyM7, l.BO_QtyM8, l.BO_QtyM9, l.BO_QtyM10, l.BO_QtyM11, l.BO_QtyM12,
                }).ToListAsync();
            return Results.Ok(new { h.BusinessPlanCode, h.DealerCode, h.YearPlan, h.Version, h.Status, h.HTCStaffInCharge, h.CreatedAt, h.Approve1At, h.Approve2At, h.CancelledAt,
                h.Approve1By, h.Approve2By, h.TimesPlan, h.LogLUDateTime, h.LogLUBy,   // #1401 §12
                h.CreatedDate, h.CreatedBy, h.AreaCodeDealer, h.AreaNameDealer, h.PlanType, h.FlagActive, h.MonthPlan,   // Round 123 §12
                count = lines.Count, lines });
        }).RequireAuthorization();


        app.MapPost("/api/planheaders/{code}/lines", async (
            string code, BusinessPlanDtlDto dto, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.BusinessPlanHeaders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BusinessPlanCode == code);
            if (h is null) return Results.NotFound(new { error = $"Không tìm thấy kế hoạch {code}.", code = "CommonAppData_BusinessPlanNotFound" });
            // Nguồn chỉ cho sửa chi tiết khi kế hoạch còn chờ duyệt (BizHTC.zTemp.cs:48742).
            if (h.Status != "P")
                return Results.BadRequest(new { error = $"Chỉ sửa chi tiết khi kế hoạch đang chờ duyệt (đang: {h.Status}).", code = "BPL_BusinessPlan_Save_InvalidBusinessPlanStatus" });
            var model = (dto.ModelCode ?? "").Trim().ToUpperInvariant();
            if (model.Length == 0)
                return Results.BadRequest(new { error = "Chưa nhập mã model.", code = "BPL_BusinessPlan_Create_ModelCodeInvalid" });

            var row = await db.BusinessPlanDtls.FirstOrDefaultAsync(l => l.OrgId == t.OrgId && l.BusinessPlanCode == code && l.ModelCode == model);
            if (row is null)
            {
                row = new BusinessPlanDtl { OrgId = t.OrgId, BusinessPlanCode = code, ModelCode = model };
                db.BusinessPlanDtls.Add(row);
            }
            row.YearPlan = h.YearPlan;
            row.VersionDtl = h.Version;              // dòng theo phiên bản của header lúc lập
            row.BusinessPlanDtlStatus = "P";
            row.Rtl_TotalQtyDeal = dto.Rtl_TotalQtyDeal;
            row.BO_TotalQtyBO = dto.BO_TotalQtyBO;
            row.Rtl_QtyM = dto.Rtl_QtyM;
            row.Ord_QtyM = dto.Ord_QtyM;
            row.BO_QtyM = dto.BO_QtyM;
            row.Rtl_QtyM1 = dto.Rtl_QtyM1;
            row.Rtl_QtyM2 = dto.Rtl_QtyM2;
            row.Rtl_QtyM3 = dto.Rtl_QtyM3;
            row.Rtl_QtyM4 = dto.Rtl_QtyM4;
            row.Rtl_QtyM5 = dto.Rtl_QtyM5;
            row.Rtl_QtyM6 = dto.Rtl_QtyM6;
            row.Rtl_QtyM7 = dto.Rtl_QtyM7;
            row.Rtl_QtyM8 = dto.Rtl_QtyM8;
            row.Rtl_QtyM9 = dto.Rtl_QtyM9;
            row.Rtl_QtyM10 = dto.Rtl_QtyM10;
            row.Rtl_QtyM11 = dto.Rtl_QtyM11;
            row.Rtl_QtyM12 = dto.Rtl_QtyM12;
            row.Ord_QtyM1 = dto.Ord_QtyM1;
            row.Ord_QtyM2 = dto.Ord_QtyM2;
            row.Ord_QtyM3 = dto.Ord_QtyM3;
            row.Ord_QtyM4 = dto.Ord_QtyM4;
            row.Ord_QtyM5 = dto.Ord_QtyM5;
            row.Ord_QtyM6 = dto.Ord_QtyM6;
            row.Ord_QtyM7 = dto.Ord_QtyM7;
            row.Ord_QtyM8 = dto.Ord_QtyM8;
            row.Ord_QtyM9 = dto.Ord_QtyM9;
            row.Ord_QtyM10 = dto.Ord_QtyM10;
            row.Ord_QtyM11 = dto.Ord_QtyM11;
            row.Ord_QtyM12 = dto.Ord_QtyM12;
            row.BO_QtyM1 = dto.BO_QtyM1;
            row.BO_QtyM2 = dto.BO_QtyM2;
            row.BO_QtyM3 = dto.BO_QtyM3;
            row.BO_QtyM4 = dto.BO_QtyM4;
            row.BO_QtyM5 = dto.BO_QtyM5;
            row.BO_QtyM6 = dto.BO_QtyM6;
            row.BO_QtyM7 = dto.BO_QtyM7;
            row.BO_QtyM8 = dto.BO_QtyM8;
            row.BO_QtyM9 = dto.BO_QtyM9;
            row.BO_QtyM10 = dto.BO_QtyM10;
            row.BO_QtyM11 = dto.BO_QtyM11;
            row.BO_QtyM12 = dto.BO_QtyM12;
            await db.SaveChangesAsync();
            return Results.Ok(new { code, row.ModelCode, row.BusinessPlanDtlStatus, row.VersionDtl, row.Rtl_QtyM, row.Ord_QtyM, row.BO_QtyM });
        }).RequireAuthorization();


        // ===== Lái thử xe (port 1:1 FrmMstCarDriverTest — TCMotor) =====
        app.MapGet("/api/testdrives", async (AppDbContext db, ITenantContext t, string? status) =>
        {
            var q = db.TestDrives.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new
            { x.Code, x.CustomerName, x.Phone, x.ModelCode, x.DealerCode, x.ScheduledAt, x.Status, x.Note, x.CreatedAt }).ToListAsync();   // #1253 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/testdrives", async (TestDriveDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.CustomerName) || string.IsNullOrWhiteSpace(dto.ModelCode))
                return Results.BadRequest(new { error = "Cần CustomerName và ModelCode." });
            if (dto.ScheduledAt == default) return Results.BadRequest(new { error = "Cần ScheduledAt." });
            var code = "TD" + DateTime.Now.ToString("yyMMddHHmmss");
            var x = new TestDrive { OrgId = t.OrgId, Code = code, CustomerName = dto.CustomerName.Trim(), Phone = dto.Phone ?? "", ModelCode = dto.ModelCode.Trim().ToUpperInvariant(), DealerCode = dto.DealerCode, ScheduledAt = dto.ScheduledAt, Status = "Booked", Note = dto.Note };   // #1253 §12
            db.TestDrives.Add(x); await db.SaveChangesAsync();
            return Results.Ok(new { x.Code, x.CustomerName, x.ModelCode, status = x.Status });
        }).RequireAuthorization();


        app.MapPost("/api/testdrives/{code}/{action}", async (string code, string action, AppDbContext db, ITenantContext t) =>
        {
            if (action is not ("done" or "cancel")) return Results.BadRequest(new { error = "action = done|cancel" });
            code = code.Trim().ToUpperInvariant();
            var x = await db.TestDrives.FirstOrDefaultAsync(y => y.OrgId == t.OrgId && y.Code == code);
            if (x is null) return Results.NotFound(new { code });
            if (x.Status != "Booked") return Results.BadRequest(new { error = "Đã xử lý." });
            x.Status = action == "done" ? "Done" : "Cancelled";
            await db.SaveChangesAsync();
            return Results.Ok(new { x.Code, status = x.Status });
        }).RequireAuthorization();


        // ===== Yêu cầu bảo hành dịch vụ TCMotor (port 1:1 Warranty Claim) ===== #4512
        // 🔴 Đã audit: KHÔNG tìm thấy màn WinForm/biz nguồn cụ thể nào khớp tên/entity này ở cả
        //    2010.HTC/50.Source lẫn 2021.1.TCMotor — comment nguồn mơ hồ, không trích hàm/dòng.
        //    Kết luận: tính năng tự phát sinh của MiniHTC (không phải port 1:1), ngoài phạm vi audit source.
        app.MapGet("/api/wclaims", async (AppDbContext db, ITenantContext t, string? status) =>
        {
            var q = db.WarrantyClaims.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(c => c.Status == status);
            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new
            { c.ClaimNo, c.Vin, c.DealerCode, c.ErrorCode, c.PartsCost, c.LaborCost, total = c.PartsCost + c.LaborCost, c.Status }).ToListAsync();
            return Results.Ok(new { count = items.Count, approvedValue = items.Where(i => i.Status is "Approved" or "Paid").Sum(i => i.total), items });
        }).RequireAuthorization();


        app.MapPost("/api/wclaims", async (WClaimDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.Vin)) return Results.BadRequest(new { error = "Cần Vin." });
            var no = "WC" + DateTime.Now.ToString("yyMMddHHmmss");
            var c = new WarrantyClaimTC { OrgId = t.OrgId, ClaimNo = no, Vin = dto.Vin.Trim().ToUpperInvariant(), DealerCode = dto.DealerCode ?? "", ErrorCode = dto.ErrorCode, PartsCost = dto.PartsCost, LaborCost = dto.LaborCost, Status = "Submitted" };
            db.WarrantyClaims.Add(c); await db.SaveChangesAsync();
            return Results.Ok(new { c.ClaimNo, c.Vin, total = c.PartsCost + c.LaborCost, status = c.Status });
        }).RequireAuthorization();


        app.MapPost("/api/wclaims/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t) =>
        {
            if (action is not ("approve" or "reject" or "pay")) return Results.BadRequest(new { error = "action = approve|reject|pay" });
            no = no.Trim().ToUpperInvariant();
            var c = await db.WarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ClaimNo == no);
            if (c is null) return Results.NotFound(new { no });
            if (action == "approve") { if (c.Status != "Submitted") return Results.BadRequest(new { error = "Sai trạng thái." }); c.Status = "Approved"; c.DecidedAt = DateTime.Now; }
            else if (action == "reject") { if (c.Status != "Submitted") return Results.BadRequest(new { error = "Sai trạng thái." }); c.Status = "Rejected"; c.DecidedAt = DateTime.Now; }
            else { if (c.Status != "Approved") return Results.BadRequest(new { error = "Chưa duyệt." }); c.Status = "Paid"; }
            await db.SaveChangesAsync();
            return Results.Ok(new { c.ClaimNo, status = c.Status });
        }).RequireAuthorization();


        // Tra ẢNH CHỤP biên bản giao xe đã xoá (`Sto_DlvMinutes_HisDel`).
        app.MapGet("/api/dlvminutes/deleted-history", async (AppDbContext db, ITenantContext t, string? no) =>
        {
            var qy = db.DlvMinutesHisDels.Where(h => h.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(no)) qy = qy.Where(h => h.DlvMinutesNo == no.Trim().ToUpperInvariant());
            var items = await qy.OrderByDescending(h => h.Id).Take(500).Select(h => new
            {
                h.DlvMinutesNo, h.DealerCode, h.TransporterCode, h.FDlvMnStatus, h.TDlvMnStatus, h.ConfirmStatus,
                h.DlvStartDate, h.DlvEndDate, h.FProvinceCode, h.FDistrictCode, h.TProvinceCode, h.TDistrictCode,
                h.Remark, h.CarCount, h.DelDTime, h.DelBy
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Tra LỊCH SỬ sửa HĐ bán lẻ theo từng trường (3 bảng `Dlr_Contract_Update*_His` của nguồn).
        app.MapGet("/api/dlrcontracts/{no}/change-history", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var bank = await db.DlrContractUpdBankCodeHiss.Where(h => h.OrgId == t.OrgId && h.DlrContractNo == no)
                .OrderByDescending(h => h.Id).Select(h => new { h.BankCodeOld, h.BankCodeNew, h.UpdDTime, h.UpdBy }).ToListAsync();
            var salesType = await db.DlrContractUpdSalesTypeHiss.Where(h => h.OrgId == t.OrgId && h.DlrContractNo == no)
                .OrderByDescending(h => h.Id).Select(h => new { h.SalesTypeOld, h.SalesTypeNew, h.UpdDTime, h.UpdBy }).ToListAsync();
            var smCode = await db.DlrContractUpdSMCodeHiss.Where(h => h.OrgId == t.OrgId && h.DlrContractNo == no)
                .OrderByDescending(h => h.Id).Select(h => new { h.SMCodeOld, h.SMCodeNew, h.UpdDTime, h.UpdBy }).ToListAsync();
            return Results.Ok(new { no, bankCode = bank, salesType, salesManCode = smCode });
        }).RequireAuthorization();


        // ===== Sửa NGÂN HÀNG tài trợ của giao dịch bán lẻ (Support_DLS_Deal_UpdateBankCode —
        // 2010.HTC Biz.HTC.WH.hkt.cs:7848). TWIN: chỉ `TERP.WSHTC.64` (99643). =====
        // 🔴 Guard đặc thù: `DealerCodeBuyer` **phải RỖNG** — giao dịch bán cho ĐẠI LÝ khác thì KHÔNG sửa được
        //    ngân hàng (nguồn ném `..._DealerCodeBuyerInvalid`). Chỉ áp dụng cho giao dịch bán khách lẻ.
        // ✅ Guard `Mst_Bank` ĐÃ PORT: Kiểm tra tồn tại và FlagActive = 1.
        app.MapGet("/api/deals/bankcode-history", async (AppDbContext db, ITenantContext t, string? dealNo) =>
        {
            var qy = db.DealUpdBankCodeHiss.Where(h => h.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo)) qy = qy.Where(h => h.DealNo == dealNo);
            var items = await qy.OrderByDescending(h => h.Id).Take(500)
                .Select(h => new { h.DealNo, h.BankCodeOld, h.BankCodeNew, h.UpdDTime, h.UpdBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/deals/update-bankcode", async (DealUpdBankCodeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DealNo) && !string.IsNullOrWhiteSpace(r.BankCodeNew)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Chưa có dòng nào để sửa ngân hàng." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            int updated = 0, skipped = 0;
            foreach (var r in rows)
            {
                var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == r.DealNo);
                if (d is null) return Results.BadRequest(new { error = $"Không tìm thấy giao dịch {r.DealNo}." });
                // 🔴 Guard nguồn: bán cho đại lý khác ⇒ không được sửa ngân hàng.
                if (!string.IsNullOrWhiteSpace(d.DealerCodeBuyer))
                    return Results.BadRequest(new { error = $"Giao dịch {r.DealNo} bán cho đại lý {d.DealerCodeBuyer} — không sửa được ngân hàng tài trợ." });

                var newVal = r.BankCodeNew!.Trim().ToUpperInvariant();
                // ✅ Guard Mst_Bank ĐÃ PORT: nguồn Support_DLS_Deal_UpdateBankCode (Biz.HTC.WH.hkt.cs:7997) gọi Mst_Bank_CheckDB kiểm tra BankCodeNew tồn tại và FlagActive = '1'.
                var bankExists = await db.MstBanks.AnyAsync(b => b.OrgId == t.OrgId && b.BankCode == newVal && b.FlagActive == "1");
                if (!bankExists)
                    return Results.BadRequest(new { error = $"Ngân hàng tài trợ '{newVal}' không tồn tại hoặc đã ngừng hoạt động." });

                var oldVal = d.BankCode;
                if (string.Equals(oldVal ?? "", newVal, StringComparison.OrdinalIgnoreCase)) { skipped++; continue; }

                db.DealUpdBankCodeHiss.Add(new DealUpdBankCodeHis
                {
                    OrgId = t.OrgId, DealNo = r.DealNo!, BankCodeOld = oldVal, BankCodeNew = newVal,
                    UpdDTime = now, UpdBy = who,
                });
                d.BankCode = newVal;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { rows = rows.Count, updated, skipped });
        }).RequireAuthorization();


        // ===== Sửa SỐ/NGÀY HOÁ ĐƠN KHÁCH của dòng bán lẻ (Dls_DealDetailCusInvoice_Update —
        // 2010.HTC Biz.HTC.WH.hkt.cs:7116). TWIN: chỉ `TERP.WSHTC.64` (27587). =====
        // 🔴 Ba nhánh update theo trường **thực sự đổi**; giá trị mới trống ⇒ giữ nguyên giá trị hiện tại;
        //    **cả hai trống ⇒ bỏ qua dòng** (nguồn không ghi gì cho dòng đó).
        app.MapGet("/api/dealdetail/cusinvoice-history", async (AppDbContext db, ITenantContext t, string? dealNo, string? carId) =>
        {
            var qy = db.DealDetailCusInvoiceHisUpds.Where(h => h.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo)) qy = qy.Where(h => h.DealNo == dealNo);
            if (!string.IsNullOrWhiteSpace(carId)) qy = qy.Where(h => h.CarId == carId.Trim().ToUpperInvariant());
            var items = await qy.OrderByDescending(h => h.Id).Take(500).Select(h => new
            {
                h.DealNo, h.CarId, h.CusInvoiceNoOld, h.CusInvoiceNoNew,
                h.CusInvoiceDateOld, h.CusInvoiceDateNew, h.UpdDTime, h.UpdBy
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dealdetail/update-cusinvoice", async (DealDetailCusInvoiceDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DealNo) && !string.IsNullOrWhiteSpace(r.CarId)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Chưa chọn dòng nào." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            int changedNo = 0, changedDate = 0, skipped = 0;
            foreach (var r in rows)
            {
                var carId = r.CarId!.Trim().ToUpperInvariant();
                // Cả hai giá trị mới đều trống ⇒ nguồn bỏ qua dòng này.
                if (string.IsNullOrWhiteSpace(r.CusInvoiceNoNew) && r.CusInvoiceDateNew is null) { skipped++; continue; }

                var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == r.DealNo);
                if (d is null) return Results.BadRequest(new { error = $"Không tìm thấy giao dịch {r.DealNo}." });
                var line = await db.DealerDealDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealId == d.Id && x.CarId == carId);
                if (line is null) return Results.BadRequest(new { error = $"Giao dịch {r.DealNo} không có xe {carId}." });

                var noOld = line.CusInvoiceNo;
                var dateOld = line.CusInvoiceDate;
                // Trống ⇒ giữ nguyên giá trị hiện tại (nguồn gán lại từ bản ghi DB).
                var noNew = string.IsNullOrWhiteSpace(r.CusInvoiceNoNew) ? noOld : r.CusInvoiceNoNew!.Trim();
                var dateNew = r.CusInvoiceDateNew ?? dateOld;

                var noChanged = !string.Equals(noOld ?? "", noNew ?? "", StringComparison.OrdinalIgnoreCase);
                var dateChanged = dateOld != dateNew;
                if (!noChanged && !dateChanged) { skipped++; continue; }

                db.DealDetailCusInvoiceHisUpds.Add(new DealDetailCusInvoiceHisUpd
                {
                    OrgId = t.OrgId, DealNo = r.DealNo!, CarId = carId,
                    CusInvoiceNoOld = noOld, CusInvoiceNoNew = noNew,
                    CusInvoiceDateOld = dateOld, CusInvoiceDateNew = dateNew,
                    UpdDTime = now, UpdBy = who,
                });
                if (noChanged) { line.CusInvoiceNo = noNew; changedNo++; }
                if (dateChanged) { line.CusInvoiceDate = dateNew; changedDate++; }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { rows = rows.Count, changedNo, changedDate, skipped });
        }).RequireAuthorization();


        // ===== Sửa GIÁ dòng giao dịch bán lẻ (Dls_DealDetail_UpdatePrice — 2010.HTC Biz.HTC.WH.hkt.cs:6771) =====
        // 🔴 Luật nguồn: tra bảng xe theo **VIN** để lấy `CarId` rồi mới update — **KHÔNG lấy CarId từ input**;
        //    không tìm thấy xe thì báo lỗi. Update `DLS_DealDetail.Price = PriceNew` theo `DealNo` + `CarId`,
        //    và ghi lịch sử `Dls_DealDetail_HisUpdPrice` (giá cũ + giá mới).
        // ⚠️ Trong MiniHTC `DealerDealDetail.CarId` chính là VIN, nên bước tra xe quy về **kiểm VIN tồn tại**
        //    trong master VIN (`CarVinMasters`).
        // TWIN: chỉ `TERP.WSHTC.64` (27520).
        app.MapGet("/api/dealdetail/price-history", async (AppDbContext db, ITenantContext t, string? dealNo, string? carId) =>
        {
            var qy = db.DlsDealDetailHisUpdPrices.Where(h => h.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo)) qy = qy.Where(h => h.DealNo == dealNo);
            if (!string.IsNullOrWhiteSpace(carId)) qy = qy.Where(h => h.CarId == carId.Trim().ToUpperInvariant());
            var items = await qy.OrderByDescending(h => h.Id).Take(500)
                .Select(h => new { h.DealNo, h.CarId, h.PriceOld, h.PriceNew, h.UpdDTime, h.UpdBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dealdetail/update-price", async (DealDetailPriceDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DealNo) && !string.IsNullOrWhiteSpace(r.VIN) && r.PriceNew is not null).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Chưa có dòng nào để sửa giá." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var updated = 0;
            foreach (var r in rows)
            {
                var vin = r.VIN!.Trim().ToUpperInvariant();
                // Guard nguồn: xe phải tồn tại (nguồn tra Car_Car theo VIN để lấy CarId).
                var carExists = await db.CarVinMasters.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vin);
                if (!carExists) return Results.BadRequest(new { error = $"Không tìm thấy xe VIN {vin}." });

                var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == r.DealNo);
                if (d is null) return Results.BadRequest(new { error = $"Không tìm thấy giao dịch {r.DealNo}." });
                var line = await db.DealerDealDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealId == d.Id && x.CarId == vin);
                if (line is null) return Results.BadRequest(new { error = $"Giao dịch {r.DealNo} không có xe {vin}." });

                db.DlsDealDetailHisUpdPrices.Add(new DlsDealDetailHisUpdPrice
                {
                    OrgId = t.OrgId, DealNo = r.DealNo!, CarId = vin,
                    PriceOld = line.Price, PriceNew = r.PriceNew, UpdDTime = now, UpdBy = who,
                });
                line.Price = r.PriceNew;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { rows = rows.Count, updated });
        }).RequireAuthorization();


        // ===== Sửa BIÊN BẢN GIAO XE: ngày xuất kho & tỉnh/huyện tuyến =====
        // Port 1:1 `Support_Sto_DlvMinutes_UpdateDlvStartDateAndDeliveryOutDate` (Biz.HTC.WH.hkt.cs:8155)
        // và `Support_Sto_DlvMinutes_UpdateProvinceAndDistrict` (8856). TWIN: **chỉ `TERP.WSHTC.64`** (99709/99842).
        // 🔴 Hàm 1 cùng lớp với CarDeliveryDate: **một giá trị `DateNew` ghi vào HAI bảng, HAI tên cột**
        //    (`Sto_DlvMinutes.DlvStartDate` join DlvMnNo+VIN · `Car_DeliveryOrderDetail.DeliveryOutDate`
        //     join DeliveryOrderNo+DeliveryVIN), kèm lịch sử lưu giá trị cũ của cả hai.
        app.MapPost("/api/dlvminutes/update-dates", async (DlvUpdDatesDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.VIN) && r.DateNew is not null).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Chưa có dòng nào để sửa ngày xuất kho." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            int nDlv = 0, nDo = 0;
            foreach (var r in rows)
            {
                var vin = r.VIN!.Trim().ToUpperInvariant();
                var newDate = r.DateNew!.Value;
                var his = new DlvMinutesUpdDateHis
                {
                    OrgId = t.OrgId, DlvMnNo = r.DlvMnNo, DeliveryOrderNo = r.DeliveryOrderNo, VIN = vin,
                    DlvStartDateNew = newDate, DeliveryOutDateNew = newDate, UpdDTime = now, UpdBy = who,
                };
                if (!string.IsNullOrWhiteSpace(r.DlvMnNo))
                {
                    // 🔴 #B36 GAP: nguồn khoá **CẶP (`DlvMnNo`, `VIN`)** — cả ở guard tồn tại
                    //    (`Biz.HTC.WH.hkt.cs:8257-8261`: `and t.DlvMnNo = @strDlvMnNo and t.VIN = @strVIN`)
                    //    lẫn ở câu update (`:8464-8466`: `on t.DlvMnNo = f.DlvMnNo and t.VIN = f.VIN`).
                    //    Port cũ khớp **chỉ số biên bản** rồi ghi vào **HEADER** ⇒ một biên bản chở nhiều xe thì
                    //    sửa ngày xuất kho của MỘT xe **đổi luôn cho cả lô**. Dòng xe (`TranspDlvConfirmCar`)
                    //    đã có sẵn cột `DlvStartDate` đúng khuôn nguồn — port cũ không dùng tới.
                    var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo == r.DlvMnNo);
                    if (m is null)
                        return Results.BadRequest(new { error = $"Không tìm thấy biên bản {r.DlvMnNo}.", vin });
                    var mc = await db.TranspDlvConfirmCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TranspDlvConfirmId == m.Id && x.VIN == vin);
                    if (mc is null)
                        return Results.BadRequest(new { error = $"Xe {vin} không nằm trong biên bản {r.DlvMnNo}.", rowKey = "(DlvMnNo, VIN)" });
                    his.DlvStartDateOld = mc.DlvStartDate; mc.DlvStartDate = newDate; nDlv++;
                }
                if (!string.IsNullOrWhiteSpace(r.DeliveryOrderNo))
                {
                    var o = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo == r.DeliveryOrderNo);
                    if (o is not null)
                    {
                        var c = await db.DeliveryOrderCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoId == o.Id && x.Vin == vin);
                        if (c is not null) { his.DeliveryOutDateOld = c.DeliveryOutDate; c.DeliveryOutDate = newDate; nDo++; }
                    }
                }
                db.DlvMinutesUpdDateHiss.Add(his);
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { rows = rows.Count, dlvMinutesUpdated = nDlv, deliveryOrderCarsUpdated = nDo });
        }).RequireAuthorization();


        // #1438 §12 — lịch sử sửa ngày xuất kho/tuyến của biên bản giao xe (ghi ở update-dates/update-province)
        // chưa có đường đọc lại nào, cùng khuôn /api/dlrcontracts/{no}/change-history.
        app.MapGet("/api/dlvminutes/{no}/change-history", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var dates = await db.DlvMinutesUpdDateHiss.Where(h => h.OrgId == t.OrgId && h.DlvMnNo == no)
                .OrderByDescending(h => h.Id)
                .Select(h => new { h.DeliveryOrderNo, h.VIN, h.DlvStartDateOld, h.DlvStartDateNew, h.DeliveryOutDateOld, h.DeliveryOutDateNew, h.UpdDTime, h.UpdBy }).ToListAsync();
            var provinces = await db.DlvMinutesUpdProvinceHiss.Where(h => h.OrgId == t.OrgId && h.DlvMnNo == no)
                .OrderByDescending(h => h.Id)
                .Select(h => new { h.VIN, h.FProvinceCodeOld, h.FProvinceCodeNew, h.FDistrictCodeOld, h.FDistrictCodeNew,
                    h.TProvinceCodeOld, h.TProvinceCodeNew, h.TDistrictCodeOld, h.TDistrictCodeNew, h.UpdDTime, h.UpdBy }).ToListAsync();
            return Results.Ok(new { no, dates, provinces });
        }).RequireAuthorization();


        // 🔴 Sửa TỈNH/HUYỆN tuyến giao — nguồn **kiểm cặp tỉnh–huyện mới có tồn tại trong `Mst_District`**
        //    cho CẢ hai đầu tuyến (F: nơi đi, T: nơi đến) trước khi cập nhật.
        app.MapPost("/api/dlvminutes/update-province", async (DlvUpdProvinceDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DlvMnNo) && !string.IsNullOrWhiteSpace(r.VIN)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Chưa có dòng nào để sửa tỉnh/huyện." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var updated = 0;
            foreach (var r in rows)
            {
                var hdr = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo == r.DlvMnNo);
                if (hdr is null) return Results.BadRequest(new { error = $"Không tìm thấy biên bản {r.DlvMnNo}.", guard = "…_DlvMnNoNotExist" });
                // 🔴 #B36 GAP (cùng loại với hàm sửa ngày): nguồn khoá **CẶP (`DlvMnNo`, `VIN`)** — mỗi xe trong
                //    biên bản có **tuyến riêng** (`Biz.HTC.WH.hkt.cs:9022`: `and t.VIN = @strVIN`; và cả sáu bảng
                //    tạm cập nhật đều mang `drInput["VIN"]` làm khoá, `:9150-9250`). Port cũ khớp **chỉ số biên
                //    bản** rồi ghi vào **HEADER** ⇒ đổi tuyến của MỘT xe **đổi luôn cho cả lô**.
                var m = await db.TranspDlvConfirmCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                    && x.TranspDlvConfirmId == hdr.Id && x.VIN == r.VIN!.Trim().ToUpperInvariant());
                if (m is null) return Results.BadRequest(new { error = $"Xe {r.VIN} không nằm trong biên bản {r.DlvMnNo}.", rowKey = "(DlvMnNo, VIN)" });
                // ✅ GUARD ĐÃ PORT (nợ #92 đóng ở #116, sau khi có master `Mst_District` từ #115).
                // Nguồn (`Biz.HTC.WH.hkt.cs:9072-9140`) kiểm CẶP (ProvinceCode, DistrictCode) phải tồn tại
                // trong `Mst_District`, làm RIÊNG cho từng đầu tuyến: F (nơi đi) và T (nơi đến).
                // 🔴 Guard chỉ chạy khi giá trị THỰC SỰ ĐỔI — nguồn bọc trong
                //    `if (!drInput["FProvinceCodeNew"].Equals(...) || !drInput["FDistrictCodeNew"].Equals(...))`.
                var fProvNew = string.IsNullOrWhiteSpace(r.FProvinceCodeNew) ? m.FProvinceCode : r.FProvinceCodeNew;
                var fDistNew = string.IsNullOrWhiteSpace(r.FDistrictCodeNew) ? m.FDistrictCode : r.FDistrictCodeNew;
                if (fProvNew != m.FProvinceCode || fDistNew != m.FDistrictCode)
                {
                    var okF = await db.MstDistricts.AnyAsync(x => x.OrgId == t.OrgId
                        && x.ProvinceCode == fProvNew && x.DistrictCode == fDistNew);
                    if (!okF) return Results.BadRequest(new { error = $"Tỉnh + xã giao (nơi đi) không hợp lệ: {fProvNew}/{fDistNew}." });
                }
                var tProvNew = string.IsNullOrWhiteSpace(r.TProvinceCodeNew) ? m.TProvinceCode : r.TProvinceCodeNew;
                var tDistNew = string.IsNullOrWhiteSpace(r.TDistrictCodeNew) ? m.TDistrictCode : r.TDistrictCodeNew;
                if (tProvNew != m.TProvinceCode || tDistNew != m.TDistrictCode)
                {
                    var okT = await db.MstDistricts.AnyAsync(x => x.OrgId == t.OrgId
                        && x.ProvinceCode == tProvNew && x.DistrictCode == tDistNew);
                    if (!okT) return Results.BadRequest(new { error = $"Tỉnh + xã giao (nơi đến) không hợp lệ: {tProvNew}/{tDistNew}." });
                }
                var his = new DlvMinutesUpdProvinceHis
                {
                    OrgId = t.OrgId, DlvMnNo = r.DlvMnNo, VIN = r.VIN!.Trim().ToUpperInvariant(), UpdDTime = now, UpdBy = who,
                    FProvinceCodeOld = m.FProvinceCode, FDistrictCodeOld = m.FDistrictCode,
                    TProvinceCodeOld = m.TProvinceCode, TDistrictCodeOld = m.TDistrictCode,
                    FProvinceCodeNew = r.FProvinceCodeNew, FDistrictCodeNew = r.FDistrictCodeNew,
                    TProvinceCodeNew = r.TProvinceCodeNew, TDistrictCodeNew = r.TDistrictCodeNew,
                };
                if (!string.IsNullOrWhiteSpace(r.FProvinceCodeNew)) m.FProvinceCode = r.FProvinceCodeNew;
                if (!string.IsNullOrWhiteSpace(r.FDistrictCodeNew)) m.FDistrictCode = r.FDistrictCodeNew;
                if (!string.IsNullOrWhiteSpace(r.TProvinceCodeNew)) m.TProvinceCode = r.TProvinceCodeNew;
                if (!string.IsNullOrWhiteSpace(r.TDistrictCodeNew)) m.TDistrictCode = r.TDistrictCodeNew;
                db.DlvMinutesUpdProvinceHiss.Add(his);
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { rows = rows.Count, updated });
        }).RequireAuthorization();


        // ===== Cập nhật NGÀY GIAO XE (CarDeliveryDate_Update — port 1:1 2010.HTC Biz.HTC.WH.cs:139603) ===== #5042
        // 🔴 MỘT hành động ghi vào **BA bảng** với **ba tên cột khác nhau** nhưng cùng một giá trị:
        //   · `Sto_DlvMinutes.DlvEndDate`            join `DlvMnNo` + `VIN`, **guard `FDlvMnStatus = 'A'`**
        //   · `Car_DeliveryOrderDetail.DeliveryEndDate` join `DeliveryOrderNo` + `CarId`
        //   · `DLS_DealDetail.DeliveryDate`          join `DealNo` + `CarId`
        // và ghi lịch sử `CarDeliveryDate_HisUpd` lưu **giá trị CŨ của cả ba cột** + giá trị mới.
        // TWIN: chỉ `TERP.WSHTC.64` (36429) có hàm này; md5 thân hàm khớp 2 máy.
        // 🔴 #5042 Re-verify nguồn (`:139698-139814`) phát hiện kiến trúc SAI ở port cũ:
        //   (a) `DeliveryOrderNo`/`CarId`/`DealNo` KHÔNG phải input độc lập — nguồn DẪN XUẤT tuần tự từ
        //       (`DlvMnNo`,`VIN`): `Sto_DlvMinutes` (where DlvMnNo+VIN+FDlvMnStatus='A') → cột `RefOrdNo` của
        //       dòng đó chính là `DeliveryOrderNo` → `Car_DeliveryOrderDetail` (where DeliveryOrderNo+VIN) → cột
        //       `CarId` của dòng đó → `DLS_DealDetail` join `DLS_Deal` (where CarId + `FlagInitDeal='1'`).
        //   (b) CẢ BA bước đều BẮT BUỘC tồn tại (ném lỗi `..._DlvMnNoNotExist`/`..._DeliveryOrderNoVsVINNotExist`/
        //       `..._DealNoNotExist` nếu thiếu) — port cũ coi các bước là tuỳ chọn, ÂM THẦM bỏ qua nếu không thấy.
        //   (c) `Sto_DlvMinutes.DlvEndDate` port cũ ghi nhầm vào HEADER `TranspDlvConfirm.DlvEndDate` (model cũ,
        //       1 VIN/biên bản) — PHẢI ghi vào `TranspDlvConfirmCar.DlvEndDate` (model ĐÚNG, khoá theo CẶP
        //       (biên bản, VIN), xem docstring `TranspDlvConfirmCar`).
        app.MapGet("/api/cardeliverydate/history", async (AppDbContext db, ITenantContext t, string? vin) =>
        {
            var qy = db.CarDeliveryDateHisUpds.Where(h => h.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) qy = qy.Where(h => h.VIN == vin.Trim().ToUpperInvariant());
            var items = await qy.OrderByDescending(h => h.Id).Take(500).Select(h => new
            {
                h.VIN, h.DlvMnNo, h.DeliveryOrderNo, h.CarId, h.DealNo,
                h.DlvEndDateOld, h.DeliveryEndDateOld, h.DeliveryDateOld,
                h.DlvEndDateNew, h.DeliveryEndDateNew, h.DeliveryDateNew, h.UpdDTime, h.UpdBy
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/cardeliverydate/update", async (CarDeliveryDateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.VIN) && !string.IsNullOrWhiteSpace(r.DlvMnNo) && r.CarDeliveryDate is not null).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Chưa có dòng nào để cập nhật ngày giao xe (cần VIN + DlvMnNo + ngày giao)." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var hisRows = new List<CarDeliveryDateHisUpd>();
            foreach (var r in rows)
            {
                var vin = r.VIN!.Trim().ToUpperInvariant();
                var dlvMnNo = r.DlvMnNo!.Trim();
                var newDate = r.CarDeliveryDate!.Value;

                // Bước 1: Sto_DlvMinutes where DlvMnNo+VIN+FDlvMnStatus='A' — BẮT BUỘC, ghi vào TranspDlvConfirmCar (model đúng).
                var confirm = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo == dlvMnNo && x.FDlvMnStatus == "A");
                var confirmCar = confirm is null ? null : await db.TranspDlvConfirmCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TranspDlvConfirmId == confirm.Id && x.VIN == vin);
                if (confirm is null || confirmCar is null)
                    return Results.BadRequest(new { error = $"VIN {vin}: số BBGN {dlvMnNo} không tồn tại dữ liệu (đã duyệt phía F) cho xe này." });

                // Bước 2: Car_DeliveryOrderDetail where DeliveryOrderNo(=RefOrdNo của BBGN)+VIN — BẮT BUỘC.
                var deliveryOrderNo = confirm.RefOrdNo;
                var order = string.IsNullOrWhiteSpace(deliveryOrderNo) ? null : await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo == deliveryOrderNo);
                var orderCar = order is null ? null : await db.DeliveryOrderCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoId == order.Id && x.Vin == vin);
                if (order is null || orderCar is null)
                    return Results.BadRequest(new { error = $"VIN {vin}: số đơn hàng {deliveryOrderNo} + VIN không tồn tại dữ liệu." });

                // Bước 3: DLS_DealDetail join DLS_Deal where CarId(=của dòng trên)+FlagInitDeal='1' — BẮT BUỘC.
                var carId = orderCar.CarId;
                var dealMatch = await (from dd in db.DealerDealDetails
                                        join d in db.DealerDeals on dd.DealId equals d.Id
                                        where dd.OrgId == t.OrgId && d.OrgId == t.OrgId && dd.CarId == carId && d.FlagInitDeal == "1"
                                        select new { dd, d.DealNo }).FirstOrDefaultAsync();
                if (dealMatch is null)
                    return Results.BadRequest(new { error = $"VIN {vin}: không tồn tại giao dịch (CarId {carId}, FlagInitDeal='1')." });
                var dealDetail = dealMatch.dd;

                hisRows.Add(new CarDeliveryDateHisUpd
                {
                    OrgId = t.OrgId, VIN = vin, DlvMnNo = dlvMnNo, DeliveryOrderNo = deliveryOrderNo, CarId = carId, DealNo = dealMatch.DealNo,
                    DlvEndDateOld = confirmCar.DlvEndDate, DeliveryEndDateOld = orderCar.DeliveryEndDate, DeliveryDateOld = dealDetail.DeliveryDate,
                    DlvEndDateNew = newDate, DeliveryEndDateNew = newDate, DeliveryDateNew = newDate,
                    UpdDTime = now, UpdBy = who,
                });
                confirmCar.DlvEndDate = newDate; orderCar.DeliveryEndDate = newDate; dealDetail.DeliveryDate = newDate;
            }
            db.CarDeliveryDateHisUpds.AddRange(hisRows);
            await db.SaveChangesAsync();
            return Results.Ok(new { rows = rows.Count, updated = hisRows.Count });
        }).RequireAuthorization();


        // ===== Đơn mua xe từ hãng (Ord_PurchaseOrder — port 1:1 OrderPOCreate_New2018119 /
        // OrderPOCancel_New20181119, 2010.HTC Biz.HTC.WH.cs:27908/28160) =====
        // ⚠️ Nguồn KHÔNG có cột trạng thái: vòng đời chỉ bằng cờ `FlagActive` ("1"→"0"), giống `Ord_POCommand`.
        app.MapGet("/api/purchaseorders", async (AppDbContext db, ITenantContext t, string? month, string? flagActive) =>
        {
            var qy = db.PurchaseOrders.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(month)) qy = qy.Where(o => o.OrderMonth == month);
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(o => o.FlagActive == flagActive);
            var items = await qy.OrderByDescending(o => o.Id).Take(500).Select(o => new
            {
                o.POCode, o.OrderMonth, o.ProductionMonth, o.ExpectedMonth, o.FlagActive, o.CreatedBy, o.CreatedAt,
                o.CreatedDate, o.LogLUDateTime, o.LogLUBy,   // Round 123 §12
                lines = db.PurchaseOrderLines.Count(l => l.OrgId == t.OrgId && l.PurchaseOrderId == o.Id),
                totalQty = db.PurchaseOrderLines.Where(l => l.OrgId == t.OrgId && l.PurchaseOrderId == o.Id).Sum(l => (int?)l.Quantity) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/purchaseorders", async (PurchaseOrderDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? flagDirect) =>
        {
            // ===== #B34 ĐỐI CHIẾU THÊM VỚI TWIN **2010.HTC** `OrderPOCreate_New2018119` =====
            //   (`DataWH/Biz.HTC.WH.cs:27908`; WS 64-bit `WSHTC.asmx.cs:7103` → tên biz có **lỗi chính tả
            //   `_New2018119`** thiếu một chữ số — giữ nguyên khi tra cứu). Bản chết cùng họ:
            //   `Delete.BizHTC.Report.cs:69144` (`_New2018115`) và `Biz.HTC.WH.Rel.20230823.cs:25814` (file
            //   không nằm trong `TERP.BizHTC.csproj`).
            // #174 trước đây đối chiếu twin **TCMotor DMSCarSv** (`BizHTC.Order.cs:2780`). Bản 2010.HTC lệch 2 chỗ:
            // 🔴 GAP A — **RBAC**: `myCommon_CheckHTCDirect(…, TConst.Flag.Active)` (`:27972-27976`) là **DÒNG
            //    ACTIVE** ở bản 2010.HTC ⇒ chỉ người dùng HTC trực tiếp được tạo đơn mua. Port thiếu hẳn.
            // 🔴 GAP B — **ĐỊNH DẠNG THÁNG**: `TUtils.CUtils.StandardizeMonth` (`TERP.Utils/Utils.cs:382-389`)
            //    trả **`"yyyy-MM-01"`** (`return string.Format("{0}-01", dtime.ToString("yyyy-MM"))`), KHÔNG
            //    phải `"yyyyMM"`. Port ghi `"202609"` ⇒ lệch hẳn dữ liệu hệ nguồn và bộ lọc `?month=` của GET
            //    không bao giờ khớp. Đã sửa ở **CẢ HAI** site cùng khuôn (đơn mua + lệnh đặt xe).
            if (flagDirect == "0")
                return Results.BadRequest(new { error = "Chỉ người dùng HTC trực tiếp (FlagDirect='1') được tạo đơn mua xe.", guard = "myCommon_CheckHTCDirect(Flag.Active)" });
            // ===== #174 port TRỌN `OrderPOCreate` (TCMotor DMSCarSv, TERP.BizHTC/BizHTC.Order.cs:2780) =====
            // BƯỚC 3B — ca "TÊN THƯ MỤC KHÁC, NỘI DUNG GIỐNG": laptop có `DMSCarSv/V20.2023.Release.**V2**`,
            //   máy 150 có `DMSCarSv/V20.2023.Release` (không hậu tố V2) — **md5 `b1c089a3` GIỐNG HỆT**.
            //   Laptop còn có `DMSCarSv/V20` md5 y hệt; `DMSales.Foton` là bản KHÁC (`d841d5fb`).
            // TWIN: `TERP.WSHTC/App_Code/WSHTC.cs` gọi thẳng `_biz.OrderPOCreate` (cụm này chỉ có WS 32-bit).
            //
            // 🔴 Cùng khuôn với `OrderPOCommandCreate` đã vá ở #173 — và port cũ mắc **đúng bốn lỗi ấy**:
            //   1. **Số đơn do NGƯỜI DÙNG nhập** (`strPOCode`), guard `Length >= TConst.HTCConst.MinLengthCode` (=5).
            //      Port cũ: rỗng thì tự sinh `"PO"+timestamp` ⇒ mã không tra được ở hệ nguồn.
            //   2. **Ba cột tháng SERVER TỰ TÍNH**: `OrderMonth` = tháng hiện tại · `+1` · `+2`. Port cũ lấy từ DTO.
            //   3. Nguồn chặn `Quantity < 0` ⇒ **dòng 0 xe HỢP LỆ**; port cũ lọc `> 0` ⇒ vứt âm thầm.
            //   4. Thiếu `DuplicateKeyDetail` (khoá của nguồn) và hai guard master.
            // ⚠️ KHÁC #173 một điểm: ở đây nguồn nhận **CẢ `ModelCode` lẫn `SpecCode`** rồi kiểm KHỚP nhau
            //    (`myCommon_CheckMatchingModelAndSpecCode`) — không suy `ModelCode` ra từ spec như bên POCommand.
            var code = (dto.POCode ?? "").Trim().ToUpperInvariant();
            if (code.Length < 5)
                return Results.BadRequest(new { error = "Số đơn mua phải có ít nhất 5 ký tự.", code = "OrderPOCreate_InvalidPOCode" });
            if (await db.PurchaseOrders.AnyAsync(x => x.OrgId == t.OrgId && x.POCode == code))
                return Results.BadRequest(new { error = $"Số đơn mua {code} đã tồn tại!", code = "CommonAppData_OrdPOCodeFound" });

            // `OrderPOCreate_TableDetailBeBlank`
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.SpecCode)).ToList();
            if (lines.Count == 0)
                return Results.BadRequest(new { error = "Chưa có dòng chi tiết nào.", code = "OrderPOCreate_TableDetailBeBlank" });

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            // #B34 StandardizeMonth (Utils.cs:382-389) tra "yyyy-MM-01", KHONG phai "yyyyMM".
            var orderMonth = now.ToString("yyyy-MM") + "-01";
            var productionMonth = now.AddMonths(1).ToString("yyyy-MM") + "-01";
            var expectedMonth = now.AddMonths(2).ToString("yyyy-MM") + "-01";

            var seen = new HashSet<string>();
            var built = new List<PurchaseOrderLine>();
            foreach (var l in lines)
            {
                var spec = l.SpecCode.Trim().ToUpperInvariant();
                var model = (l.ModelCode ?? "").Trim().ToUpperInvariant();
                var color = (l.ColorCode ?? "").Trim().ToUpperInvariant();

                // `OrderPOCreate_InvalidDetailQuantity`: chặn ÂM, cho phép 0.
                if (l.Quantity < 0)
                    return Results.BadRequest(new { error = $"Spec {spec}: số lượng không hợp lệ.", code = "OrderPOCreate_InvalidDetailQuantity", specCode = spec });

                // `myCommon_CheckMatchingModelAndSpecCode` — spec phải tồn tại VÀ thuộc đúng model đã khai.
                var sp = await db.CarSpecs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SpecCode == spec && x.FlagActive == "1");
                if (sp is null)
                    return Results.BadRequest(new { error = $"Spec {spec} không tồn tại hoặc đã ngừng hoạt động.", code = "CommonAppData_SpecCodeNotFound", specCode = spec });
                if (model.Length > 0 && sp.ModelCode != model)
                    return Results.BadRequest(new { error = $"Spec {spec} thuộc model {sp.ModelCode}, không phải {model}.", code = "OrderPOCreate_InvalidDetailModelCode", specCode = spec });
                if (model.Length == 0) model = sp.ModelCode;

                // `myCommon_CheckMatchingModelAndColor`
                if (color.Length > 0)
                {
                    var okColor = await db.MstCarColors.AnyAsync(x => x.OrgId == t.OrgId && x.ModelCode == model && x.ColorCode == color && x.FlagActive == "1");
                    if (!okColor)
                        return Results.BadRequest(new { error = $"Màu {color} không thuộc model {model}.", code = "CommonAppData_ColorCodeNotFound", specCode = spec, colorCode = color });
                }

                // `OrderPOCreate_DuplicateKeyDetail`
                var key = $"|{code}||{spec}||{model}||{color}|";
                if (!seen.Add(key))
                    return Results.BadRequest(new { error = $"Dòng trùng khoá (Spec/Model/Màu): {spec}/{model}/{color}.", code = "OrderPOCreate_DuplicateKeyDetail", key });

                built.Add(new PurchaseOrderLine
                {
                    OrgId = t.OrgId, POCode = code, SpecCode = spec, ModelCode = model, ColorCode = color, Quantity = l.Quantity,
                    ColorName = l.ColorName, ColorNameVN = l.ColorNameVN, LogLUDateTime = l.LogLUDateTime ?? now, LogLUBy = l.LogLUBy ?? who
                });
            }

            var o = new PurchaseOrder
            {
                OrgId = t.OrgId, POCode = code,
                OrderMonth = orderMonth, ProductionMonth = productionMonth, ExpectedMonth = expectedMonth,
                FlagActive = "1",
                CreatedBy = who,
                CreatedAt = now,
                CreatedDate = dto.CreatedDate ?? now,
                LogLUDateTime = dto.LogLUDateTime ?? now,
                LogLUBy = dto.LogLUBy ?? who
            };
            db.PurchaseOrders.Add(o); await db.SaveChangesAsync();
            foreach (var b in built) { b.PurchaseOrderId = o.Id; db.PurchaseOrderLines.Add(b); }
            await db.SaveChangesAsync();
            return Results.Ok(new { o.POCode, o.OrderMonth, o.ProductionMonth, o.ExpectedMonth, o.FlagActive, o.CreatedBy,
                o.CreatedDate, o.LogLUDateTime, o.LogLUBy,   // Round 123 §12
                lines = built.Count, totalQty = built.Sum(l => l.Quantity) });
        }).RequireAuthorization();


        app.MapGet("/api/purchaseorders/{code}/lines", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var o = await db.PurchaseOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.POCode == code);
            if (o is null) return Results.NotFound(new { error = $"Không tìm thấy đơn mua {code}.", code = "CommonAppData_OrdPOCodeNotFound" });
            var lines = await db.PurchaseOrderLines.Where(l => l.OrgId == t.OrgId && l.PurchaseOrderId == o.Id)
                .Select(l => new { l.POCode, l.SpecCode, l.ModelCode, l.ColorCode, l.Quantity,
                    l.ColorName, l.ColorNameVN, l.LogLUDateTime, l.LogLUBy }).ToListAsync();
            return Results.Ok(new { o.POCode, o.OrderMonth, o.ProductionMonth, o.ExpectedMonth, o.FlagActive,
                o.CreatedDate, o.LogLUDateTime, o.LogLUBy,   // Round 123 §12
                count = lines.Count, lines, totalQty = lines.Sum(x => x.Quantity) });
        }).RequireAuthorization();


        // 🔴 HUỶ — `OrderPOCancel_New20181119`: guard `myOrder_CheckPO(..., Flag.Active)` rồi gán
        // `FlagActive = Flag.Inactive`. Nguồn **KHÔNG xoá dòng chi tiết** khi huỷ.
        app.MapPost("/api/purchaseorders/{code}/cancel", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = code.Trim().ToUpperInvariant();
            var o = await db.PurchaseOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.POCode == code);
            if (o is null) return Results.NotFound(new { error = $"Không tìm thấy đơn mua {code}.", code = "CommonAppData_OrdPOCodeNotFound" });
            if (o.FlagActive != "1")
                return Results.BadRequest(new { error = "Đơn mua đã huỷ.", code = "CommonAppData_OrdPOStatusNotMatched" });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            o.FlagActive = "0";
            o.LogLUDateTime = DateTime.Now;
            o.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { o.POCode, o.FlagActive, o.LogLUDateTime, o.LogLUBy });
        }).RequireAuthorization();


        // ===== Đơn đặt hàng NCC (port 1:1 Supplier PO — TCMotor) =====
        app.MapGet("/api/pos", async (AppDbContext db, ITenantContext t, string? status) =>
        {
            var q = db.SupplierPOs.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(p => p.Status == status);
            var items = await q.OrderByDescending(p => p.Id).Take(500).Select(p => new
            { p.PoNo, p.SupplierCode, p.Note, p.Total, p.Status, p.CreatedAt, p.SentAt, p.ReceivedAt }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/pos", async (PODto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SupplierCode)) return Results.BadRequest(new { error = "Cần SupplierCode." });
            var no = "PO" + DateTime.Now.ToString("yyMMddHHmmss");
            var p = new SupplierPO { OrgId = t.OrgId, PoNo = no, SupplierCode = dto.SupplierCode.Trim().ToUpperInvariant(), Note = dto.Note, Total = dto.Total, Status = "Draft" };
            db.SupplierPOs.Add(p); await db.SaveChangesAsync();
            return Results.Ok(new { p.PoNo, p.SupplierCode, p.Total, status = p.Status });
        }).RequireAuthorization();


        app.MapPost("/api/pos/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t) =>
        {
            if (action is not ("send" or "receive" or "cancel")) return Results.BadRequest(new { error = "action = send|receive|cancel" });
            no = no.Trim().ToUpperInvariant();
            var p = await db.SupplierPOs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PoNo == no);
            if (p is null) return Results.NotFound(new { no });
            var now = DateTime.Now;
            if (action == "send") { if (p.Status != "Draft") return Results.BadRequest(new { error = "Sai trạng thái." }); p.Status = "Sent"; p.SentAt = now; }
            else if (action == "receive") { if (p.Status != "Sent") return Results.BadRequest(new { error = "Chưa gửi." }); p.Status = "Received"; p.ReceivedAt = now; }
            else { if (p.Status == "Received") return Results.BadRequest(new { error = "Đã nhận." }); p.Status = "Cancelled"; }
            await db.SaveChangesAsync();
            return Results.Ok(new { p.PoNo, status = p.Status });
        }).RequireAuthorization();


        // ===== BOM định mức bảo dưỡng (header-detail, port 1:1 FrmMstBOMMng — TCMotor) =====
        // #394 parity Mst_BOM_Add / Mst_BOM_Update (BizCarSv.ZTemp.cs:22637 / 22999; WS WSCarSv.asmx.cs:32599): nguồn CHỈ có 2 lệnh ghi —
        //   Add = đầu + ≥1 dòng trong MỘT lệnh; Update = sửa từng phần đầu (Ft_Cols_Upd: BOMDesc/Remark/FlagActive) + XOÁ dòng cũ, chèn lại ≥1 dòng.
        //   Thêm/xoá TỪNG dòng lẻ là lối tự đặt ⇒ 400 + route. ModelCode/MaintLevel là cột RIÊNG MiniHTC (nguồn không có) — giữ, không bắt buộc.
        app.MapGet("/api/boms", async (AppDbContext db, ITenantContext t, string? model) =>
        {
            var q = db.Boms.Where(b => b.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(b => b.ModelCode.Contains(model));
            var items = await q.OrderBy(b => b.BomCode).Select(b => new
            { b.BomCode, b.BOMDesc, b.Remark, b.FlagActive, b.ModelCode, b.MaintLevel, b.LogLUDateTime, b.LogLUBy, b.CreatedAt,     // #1226 §12
              lines = db.BomLines.Count(l => l.OrgId == t.OrgId && l.BomId == b.Id) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #689 ĐỌC NGUỒN THẬT CỦA BOM — `Mst_BOM_Get/Add/Update/Delete` (`ZTemp.cs`) =====
        // md5: `Get` `e2b2c34d` · `Add` `b0525661` · `Update` `10229f4e` · `Delete` `17590415` ·
        // `Mst_BOM_CheckDB` `51c4bb8d` — **cả năm KHỚP** máy 150 (offset lệch **+19** đúng như `ZTemp.cs` đã biết).
        // WS `WSCarSv.asmx.cs:33400/33440/33478/33512`. **Bốn hàm này chưa từng được đọc** trong các lượt trước —
        // port BOM cũ viết theo màn WinForm, không theo biz.
        //
        // 🔴🔴🔴 **MÃ LỖI NÓI NGƯỢC SỰ THẬT** (`Mst_BOM_CheckDB`): khi `strFlagExistToCheck = Flag.Inactive` **và bảng
        //   CÓ dòng** (tức **mã BOM đã tồn tại**), hàm ném `TError.ErrCarSv.Mst_BOM_CheckDB_BOMCode**NotExist**`.
        //   Đúng ra phải là "đã tồn tại/trùng mã". ⇒ Thêm BOM **trùng mã** thì client nhận thông điệp **"không tồn tại"**.
        //   Nhánh còn lại thì đúng: `Flag.Active` + **0 dòng** ⇒ `…BOMCodeNotFound`.
        //   Đây đúng lớp "message lệch code condition" đã ghi ở luật port-guard (sự cố StoragePayment).
        // 🔴🔴🔴 **GUARD CREATE/UPDATE BẤT ĐỐI XỨNG** (luật #404 — phải đối chiếu CẢ HAI):
        //   · `Mst_BOM_Add`   : `if (string.IsNullOrEmpty(strBOMCode)) throw …Mst_BOM_Add_InvalidBOMCode`
        //                       rồi `Mst_BOM_CheckDB(…, TConst.Flag.**No**, …)` ⇒ **không được tồn tại**.
        //   · `Mst_BOM_Update`: **KHÔNG có** kiểm rỗng; chỉ `CheckDB(…, TConst.Flag.**Yes**, …)` ⇒ **phải tồn tại**.
        //   · `Mst_BOM_Delete`: **KHÔNG có** kiểm rỗng; giống Update.
        //   ⚪ Mã rỗng ở Update/Delete **không gây hại** vì `CheckDB` tra `where t.BOMCode = @strBOMCode` không thấy
        //     ⇒ ném `…BOMCodeNotFound`. Nhưng thông điệp sẽ là "không tìm thấy", không phải "thiếu mã".
        //   📌 Giá trị hằng đã mở: `Flag.Yes = Active = "1"`, `Flag.No = Inactive = "0"` (`Const.Main.cs:26-33`)
        //     ⇒ hai cách gọi tên khác nhau nhưng **giá trị khớp** với so sánh trong `CheckDB` ⚪ (kiểm rồi mới ghi).
        // 🔴🔴 **KHỐI KIỂM THỨ HAI CỦA `CheckDB` ĐỌC CỘT KHÔNG THUỘC BẢNG `Mst_BOM`**:
        //     `if (strFlagActiveListToCheck.Length > 0 && !strFlagActiveListToCheck.Contains(`
        //     `    Convert.ToString(dtDB_Mst_BOM.Rows[0]["**ReceptionFStatus**"])))` … và `Rows[0]["**AppStatus**"]`
        //   Hai cột đó thuộc màn **tiếp nhận/cuộc hẹn** — rõ ràng **sao chép từ một `…_CheckDB` khác** mà quên đổi.
        //   🕓 **Hiện KHÔNG chạy**: cả ba caller đều truyền `""` ⇒ `.Length > 0` false. Bật lên là
        //     `ArgumentException: Column 'ReceptionFStatus' does not belong to table` — **và cũng sẽ nổ `Rows[0]` nếu**
        //     **bảng rỗng**. Ghi theo hạng mục 🕓 "hỏng khi bật lại", không phải "đang hỏng".
        // 🔴🔴 **CẬP NHẬT THEO DANH SÁCH CỘT BẰNG `Contains` (SO CHUỖI CON)**: `Mst_BOM_Update` quyết định cập nhật cột nào
        //   bằng `strFt_Cols_Upd.Contains("Mst_BOM.BOMDesc".ToUpper())` · `…Remark` · `…FlagActive`.
        //   ⚪ Ở đây **an toàn** vì không tên nào là **tiền tố** của tên khác — nhưng cơ chế thì mong manh: thêm một cột
        //     tên `Mst_BOM.Remark2` là `Contains("MST_BOM.REMARK")` **bật nhầm** cả hai.
        // 🔴 `select **top 1** * from Mst_BOM t where t.BOMCode = @strBOMCode` — `top 1` **không `ORDER BY`** (#415);
        //   vô hại nếu `BOMCode` là khoá, nhưng nguồn **không** dựa vào ràng buộc khoá nào để bảo đảm điều đó.
        // ⚪ **ÂM TÍNH — `CheckDB` tham số hoá đúng**: `ExecQuery(strSqlCheck, "@strBOMCode", strBOMCode)` ⇒ SqlParameter
        //   thật. Và `CheckDB` **luôn chạy trên `_dbMain`** bất kể hàm gọi nó nhắm CSDL nào.
        //
        // Mst_BOM_Add: BOMCode rỗng ⇒ InvalidBOMCode; đã có ⇒ Mst_BOM_CheckDB (FlagExist=No); thiếu bảng dòng ⇒ BOMDtlTblNotFound; 0 dòng ⇒ BOMDtlTblInvalid.
        app.MapPost("/api/boms", async (BomDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.BomCode ?? "").Trim().ToUpperInvariant();
            if (code == "") return Results.BadRequest(new { error = "Chưa nhập mã BOM.", code = "Mst_BOM_Add_InvalidBOMCode" });
            if (await db.Boms.AnyAsync(x => x.OrgId == t.OrgId && x.BomCode == code)) return Results.BadRequest(new { error = $"BOM {code} đã tồn tại.", code = "Mst_BOM_CheckDB_Exist" });
            if (dto.Lines is null) return Results.BadRequest(new { error = "Thiếu bảng dòng phụ tùng.", code = "Mst_BOM_Add_BOMDtlTblNotFound" });
            if (dto.Lines.Count < 1) return Results.BadRequest(new { error = "BOM phải có ít nhất 1 dòng phụ tùng.", code = "Mst_BOM_Add_BOMDtlTblInvalid" });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var b = new Bom { OrgId = t.OrgId, BomCode = code, BOMDesc = (dto.BOMDesc ?? "").Trim(), Remark = (dto.Remark ?? "").Trim(), FlagActive = "1",
                ModelCode = (dto.ModelCode ?? "").Trim().ToUpperInvariant(), MaintLevel = dto.MaintLevel, LogLUDateTime = now, LogLUBy = who };
            db.Boms.Add(b); await db.SaveChangesAsync();
            foreach (var l in dto.Lines)
                db.BomLines.Add(new BomLine { OrgId = t.OrgId, BomId = b.Id, PartCode = (l.PartCode ?? "").Trim().ToUpperInvariant(), PartName = l.PartName, Unit = l.Unit, QtyMin = l.QtyMin, LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { b.BomCode, b.BOMDesc, b.FlagActive, lines = dto.Lines.Count });
        }).RequireAuthorization();


        // Mst_BOM_Update: BOM phải tồn tại; đầu sửa TỪNG PHẦN (null = không sửa ⇔ không có trong Ft_Cols_Upd); bảng dòng bắt buộc ≥1 ⇒ xoá hết rồi chèn lại.
        app.MapPost("/api/boms/{code}/update", async (string code, BomUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = code.Trim().ToUpperInvariant();
            var b = await db.Boms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BomCode == code);
            if (b is null) return Results.NotFound(new { error = $"BOM {code} không tồn tại.", code = "Mst_BOM_CheckDB_NotExist" });
            if (dto.Lines is null) return Results.BadRequest(new { error = "Thiếu bảng dòng phụ tùng.", code = "Mst_BOM_Update_BOMDtlTblNotFound" });
            if (dto.Lines.Count < 1) return Results.BadRequest(new { error = "BOM phải có ít nhất 1 dòng phụ tùng.", code = "Mst_BOM_Update_BOMDtlTblInvalid" });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            if (dto.BOMDesc is not null) b.BOMDesc = dto.BOMDesc.Trim();
            if (dto.Remark is not null) b.Remark = dto.Remark.Trim();
            if (dto.FlagActive is not null) b.FlagActive = dto.FlagActive.Trim();
            b.LogLUDateTime = now; b.LogLUBy = who;
            db.BomLines.RemoveRange(await db.BomLines.Where(l => l.OrgId == t.OrgId && l.BomId == b.Id).ToListAsync());
            foreach (var l in dto.Lines)
                db.BomLines.Add(new BomLine { OrgId = t.OrgId, BomId = b.Id, PartCode = (l.PartCode ?? "").Trim().ToUpperInvariant(), PartName = l.PartName, Unit = l.Unit, QtyMin = l.QtyMin, LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { b.BomCode, b.BOMDesc, b.FlagActive, lines = dto.Lines.Count });
        }).RequireAuthorization();


        app.MapGet("/api/boms/{code}/lines", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var b = await db.Boms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BomCode == code);
            if (b is null) return Results.NotFound(new { code });
            var lines = await db.BomLines.Where(l => l.OrgId == t.OrgId && l.BomId == b.Id).Select(l => new { l.Id, l.PartCode, l.PartName, l.Unit, l.QtyMin }).ToListAsync();
            return Results.Ok(new { bom = b.BomCode, b.BOMDesc, b.Remark, b.FlagActive, count = lines.Count, lines });
        }).RequireAuthorization();


        app.MapPost("/api/boms/{code}/lines", (string code) =>
            Results.BadRequest(new { error = "Nguồn không thêm dòng lẻ — sửa BOM bằng Mst_BOM_Update (gửi lại toàn bộ dòng).", route = $"/api/boms/{code}/update" })).RequireAuthorization();


        app.MapDelete("/api/boms/lines/{id:long}", (long id) =>
            Results.BadRequest(new { error = "Nguồn không xoá dòng lẻ — sửa BOM bằng Mst_BOM_Update (gửi lại toàn bộ dòng).", route = "/api/boms/{code}/update" })).RequireAuthorization();


        // ===== 🔴🔴 #943 `Mst_BOM_Delete` (LIVE, `BizCarSv.ZTemp.cs:23390`) — CHƯA TỪNG có đường xoá HEADER =====
        // #689 đã đọc trọn cụm `Mst_BOM_*`, Mini đã có Get/Create/Update (`POST /api/boms` gộp cả hai qua `allowUpdate`)
        // và `DELETE /api/boms/lines/{id}` (xoá TỪNG dòng chi tiết) nhưng CHƯA có đường xoá CẢ BOM (header + mọi dòng).
        // Guard nguồn: `Mst_BOM_CheckDB(strBOMCode, FlagExistToCheck=Yes, "")` — BOM phải tồn tại (không lọc trạng
        // thái). Thân: XOÁ CỨNG `Mst_BOMDtl` (mọi dòng chi tiết của BOM) rồi `Mst_BOM` (header) — cùng một giao dịch.
        app.MapDelete("/api/boms/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var b = await db.Boms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BomCode == c);
            if (b is null) return Results.NotFound(new { error = "Mst_BOM_CheckDB_BOMCodeNotFound", bomCode = c });
            var lines = await db.BomLines.Where(x => x.OrgId == t.OrgId && x.BomId == b.Id).ToListAsync();
            db.BomLines.RemoveRange(lines);
            db.Boms.Remove(b);
            await db.SaveChangesAsync();
            return Results.Ok(new { bomCode = c, deletedLines = lines.Count });
        }).RequireAuthorization();


        // ===== Hãng bảo hiểm + khách hàng thuộc hãng (port 1:1 FrmInsuranceCreate/Modify — TCMotor DMSCarSv/Admin) =====
        // Nguồn: ValidateInput() + checkInsuranceExist() + gviewPart_ValidateRow() + mst.SerInsuranceCreate.
        // ⛔ #381 HỢP NHẤT SONG SINH Ser_Insurance: bản chuẩn = SerInsurance (master /api/serinsurances). Route này giữ hình JSON cũ
        //   (Status = FlagActive) nhưng đọc/ghi bản chuẩn; khách hàng thuộc hãng nối qua ServiceInsuranceCustomer.SerInsuranceId.
        app.MapGet("/api/insurances", async (AppDbContext database, ITenantContext tenant, string? keyword) =>
        {
            var insuranceQuery = database.SerInsurances.Where(insurance => insurance.OrgId == tenant.OrgId);
            if (!string.IsNullOrWhiteSpace(keyword))
            {
                var searchKeyword = keyword.Trim();
                insuranceQuery = insuranceQuery.Where(insurance =>
                    insurance.InsNo.Contains(searchKeyword) || (insurance.InsVieName != null && insurance.InsVieName.Contains(searchKeyword)));
            }
            var items = await insuranceQuery.OrderBy(insurance => insurance.InsNo)
                .Select(insurance => new
                {
                    insurance.Id, insurance.InsNo, insurance.InsVieName, insurance.InsEngName, insurance.Address,
                    insurance.Email, insurance.Telephone, insurance.Fax, insurance.Website, insurance.Taxcode,
                    insurance.Description, Status = insurance.FlagActive, insurance.DealerCode,
                    customers = database.ServiceInsuranceCustomers
                        .Count(customer => customer.OrgId == tenant.OrgId && customer.SerInsuranceId == insurance.Id)
                })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items, mergedInto = "/api/serinsurances" });
        }).RequireAuthorization();


        // ===== 🔴 #1524 `SerInsuranceGet` (LIVE, `BizCarSv.Service.cs:8956`, WS `HTCWSCarSv/WSCarSv.asmx.cs:5477`) =====
        // Nguồn `SELECT * INTO #Ser_Insurance FROM Ser_Insurance sin` với **BỐN** bộ lọc dạng DANH SÁCH `|` (`BuildClause`):
        //   `sin.InsNo` · `sin.DealerCode` · `sin.InsVieName` · `sin.Address`.
        // Nếu `strIsGetDetail == Active` (TConst.Flag.Active = "1") thì trả THÊM bảng `Ser_InsuranceCustomer`:
        //   `select cgc.*, cus.CusName, cus.Address, cus.Tel, tg.INSVIENAME, tg.ADDRESS INSADDRESS, tg.TELEPHONE, tg.TAXCODE`
        //   `from Ser_InsuranceCustomer cgc inner join #Ser_Insurance tg ON cgc.InsNo=tg.InsNo and cgc.DealerCode=tg.DealerCode`
        //   `left join ser_customer cus ON cgc.CusID=cus.CusID` lọc theo `cus.CusID` (strCusIDConditionList).
        // ⚠️ KHÁC `GET /api/insurances` ở trên (port WinForm FrmInsuranceCreate/Modify, lọc `keyword` trên InsNo/InsVieName):
        //   hàm này lọc theo 4 DANH SÁCH `|` + trả bảng con tuỳ chọn. Đây là GAP thật (grep tên = 0 hit).
        // 📌 Mini: entity `ServiceInsurance` (bảng `ServiceInsurances`) là bản port của `Ser_Insurance`; bảng con
        //   `ServiceInsuranceCustomer` (FK `ServiceInsuranceId`) thay cho cặp khoá `(InsNo, DealerCode)` của nguồn.
        // 3B: hai cây nguồn (V20 vs V20.2023.Release) — thân hàm md5 KHỚP (4b274485).
        app.MapGet("/api/insurances/get", async (AppDbContext db, ITenantContext t,
            string? insNoList, string? dealerCodeList, string? insVieNameList, string? addressList,
            string? cusIdList, string? isGetDetail) =>
        {
            var qry = db.ServiceInsurances.Where(x => x.OrgId == t.OrgId);
            // BuildClause("and", "sin.<col>", <list>, "@p") — mọi bộ lọc đều là danh sách phân tách bằng '|'.
            if (!string.IsNullOrWhiteSpace(insNoList))
            {
                var v = insNoList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => v.Contains(x.InsNo));
            }
            if (!string.IsNullOrWhiteSpace(dealerCodeList))
            {
                var v = dealerCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.DealerCode != null && v.Contains(x.DealerCode));
            }
            if (!string.IsNullOrWhiteSpace(insVieNameList))
            {
                var v = insVieNameList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => v.Contains(x.InsVieName));
            }
            if (!string.IsNullOrWhiteSpace(addressList))
            {
                var v = addressList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => v.Contains(x.Address));
            }
            var heads = await qry.OrderBy(x => x.InsNo).Select(x => new
            {
                x.Id, x.InsNo, x.InsVieName, x.InsEngName, x.Address, x.Email, x.Telephone, x.Fax, x.Website,
                x.Taxcode, x.Description, x.Status, x.DealerCode, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
            }).ToListAsync();
            // `strIsGetDetail == TConst.Flag.Active` ("1") ⇒ trả thêm bảng con.
            var getDetail = string.Equals(isGetDetail, "1", StringComparison.OrdinalIgnoreCase);
            List<object>? customers = null;
            if (getDetail)
            {
                var headIds = heads.Select(h => h.Id).ToList();
                var cq = db.ServiceInsuranceCustomers.Where(c => c.OrgId == t.OrgId && headIds.Contains(c.ServiceInsuranceId));
                if (!string.IsNullOrWhiteSpace(cusIdList))
                {
                    var v = cusIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                    cq = cq.Where(c => v.Contains(c.CusId));
                }
                var crows = await cq.AsNoTracking().ToListAsync();
                // `left join ser_customer cus ON cgc.CusID=cus.CusID` — tra CusName/Address/Tel.
                var cusIds = crows.Select(c => c.CusId).Distinct().ToList();
                var cusMap = (await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId && cusIds.Contains(c.CusCode))
                    .Select(c => new { c.CusCode, c.CusName, c.Address, c.Tel }).ToListAsync())
                    .GroupBy(c => c.CusCode).ToDictionary(g => g.Key, g => g.First());
                var headMap = heads.ToDictionary(h => h.Id);
                customers = crows.Select(c =>
                {
                    cusMap.TryGetValue(c.CusId, out var cu);
                    headMap.TryGetValue(c.ServiceInsuranceId, out var hd);
                    return (object)new
                    {
                        c.Id, c.ServiceInsuranceId, c.CusId, c.CusName, c.Address, c.Mobile, c.Description,
                        // `cus.CusName, cus.Address, cus.Tel` (left join ser_customer)
                        CusNameFromCustomer = cu?.CusName, AddressFromCustomer = cu?.Address, TelFromCustomer = cu?.Tel,
                        // `tg.INSVIENAME, tg.ADDRESS INSADDRESS, tg.TELEPHONE, tg.TAXCODE` (join #Ser_Insurance)
                        INSVIENAME = hd?.InsVieName, INSADDRESS = hd?.Address, TELEPHONE = hd?.Telephone, TAXCODE = hd?.Taxcode,
                    };
                }).ToList();
            }
            return Results.Ok(new { count = heads.Count, items = heads, customers,
                onlyLiveConfirmed1524 = "#1524: SerInsuranceGet — BizCarSv.Service.cs:8956, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:5477",
                detailGatedByFlag = "#1524: bang con Ser_InsuranceCustomer CHI tra khi strIsGetDetail == TConst.Flag.Active (\"1\")",
                twoTreesMatch = "3B: than ham SerInsuranceGet md5 KHOP giua V20 va V20.2023.Release (4b274485)" });
        }).RequireAuthorization();


        app.MapPost("/api/insurances", async (ServiceInsuranceDto request, AppDbContext database, ITenantContext tenant, string? partnerUserCode) =>
        {
            // LUẬT 1-3 (ValidateInput): 3 trường bắt buộc, giữ nguyên văn thông báo form gốc.
            if (string.IsNullOrWhiteSpace(request.InsNo))
                return Results.BadRequest(new { error = "Phải nhập vào mã hãng bảo hiểm" });
            if (string.IsNullOrWhiteSpace(request.InsVieName))
                return Results.BadRequest(new { error = "Phải nhập vào tên tiếng việt" });
            if (string.IsNullOrWhiteSpace(request.Address))
                return Results.BadRequest(new { error = "Phải nhập vào địa chỉ" });

            var insuranceNo = request.InsNo.Trim().ToUpperInvariant();
            var dealerCode = request.DealerCode?.Trim().ToUpperInvariant();   // #1008

            // LUẬT 4 (checkInsuranceExist): mã hãng BH đã tồn tại thì KHÔNG cho tạo mới.
            // #1008 SUA BUG THAT: nguon checkCreateExistSerIns khoa theo BO DOI (InsNo, DealerCode) — port cu
            // khoa InsNo TOAN CUC, khien mot ma hang BH bi chan trung o MOI dai ly thay vi chi trong cung dai ly.
            var alreadyExists = await database.SerInsurances
                .AnyAsync(insurance => insurance.OrgId == tenant.OrgId && insurance.InsNo.ToUpper() == insuranceNo && insurance.DealerCode == dealerCode);
            if (alreadyExists)
                return Results.BadRequest(new { error = "Hãng bảo hiểm đã tồn tại!" });

            // LUẬT 5 (gviewPart_ValidateRow): mỗi dòng khách hàng phải có CusId, và CusId KHÔNG trùng nhau.
            var customerRows = request.Customers ?? new List<InsuranceCustomerDto>();
            var validationError = ValidateInsuranceCustomerRows(customerRows);
            if (validationError is not null) return Results.BadRequest(new { error = validationError });

            // #1078: SerInsuranceCreate (Service.cs:9308) ghi ca 4 cot nhat ky khi TAO; port cu chi co CreatedAt chung.
            var by1078 = (partnerUserCode ?? "system").Trim(); var now1078 = DateTime.Now;
            var insuranceCompany = new SerInsurance
            {
                OrgId = tenant.OrgId,
                InsNo = insuranceNo,
                InsVieName = request.InsVieName.Trim(),
                InsEngName = request.InsEngName,
                Address = request.Address.Trim(),
                Email = request.Email, Telephone = request.Telephone, Fax = request.Fax,
                Website = request.Website, Taxcode = request.Taxcode, Description = request.Description,
                DealerCode = dealerCode,   // #1008
                CreatedDate = now1078, CreatedBy = by1078, LogLUDateTime = now1078, LogLUBy = by1078,
            };
            database.SerInsurances.Add(insuranceCompany);
            await database.SaveChangesAsync();

            foreach (var customerRow in customerRows)
                database.ServiceInsuranceCustomers.Add(new ServiceInsuranceCustomer
                {
                    OrgId = tenant.OrgId,
                    SerInsuranceId = insuranceCompany.Id,
                    CusId = customerRow.CusId.Trim().ToUpperInvariant(),
                    CusName = customerRow.CusName,
                    Address = customerRow.Address,
                    Mobile = customerRow.Mobile,
                    Description = customerRow.Description
                });
            await database.SaveChangesAsync();

            return Results.Ok(new { insuranceCompany.Id, insuranceCompany.InsNo, insuranceCompany.InsVieName, customers = customerRows.Count });
        }).RequireAuthorization();


        app.MapGet("/api/insurances/{insNo}/customers", async (string insNo, AppDbContext database, ITenantContext tenant) =>
        {
            var insuranceNo = insNo.Trim().ToUpperInvariant();
            var insuranceCompany = await database.SerInsurances
                .FirstOrDefaultAsync(insurance => insurance.OrgId == tenant.OrgId && insurance.InsNo.ToUpper() == insuranceNo);
            if (insuranceCompany is null) return Results.NotFound(new { error = "Không tồn tại." });

            var customers = await database.ServiceInsuranceCustomers
                .Where(customer => customer.OrgId == tenant.OrgId && customer.SerInsuranceId == insuranceCompany.Id)
                .Select(customer => new { customer.CusId, customer.CusName, customer.Address, customer.Mobile, customer.Description })
                .ToListAsync();
            // #1514: nguồn `Ser_InsuranceGet` (BizCarSv.Service.cs:8956) khi `strIsGetDetail=Active` chạy khối Detail:
            //   `select cgc.*, cus.CusName, cus.Address, cus.Tel, tg.INSVIENAME, tg.ADDRESS INSADDRESS, tg.TELEPHONE, tg.TAXCODE`
            //   (inner join #Ser_Insurance tg ON cgc.InsNo=tg.InsNo AND cgc.DealerCode=tg.DealerCode;
            //    left join ser_customer cus ON cgc.CusID=cus.CusID).
            //   ⇒ cột ECHO `CusName`/`Address` (từ ser_customer, ĐÈ lên cột cùng tên của cgc) + `Tel` + 4 cột header
            //     (`INSVIENAME`/`INSADDRESS`/`TELEPHONE`/`TAXCODE`). Port cũ bỏ sót toàn bộ (bài học #542/#552).
            var cusIds = customers.Where(x => !string.IsNullOrWhiteSpace(x.CusId)).Select(x => x.CusId).Distinct().ToList();
            var cusMap = (await database.ServiceCustomers.Where(x => x.OrgId == tenant.OrgId && cusIds.Contains(x.CusCode))
                    .Select(x => new { x.CusCode, x.CusName, x.Address, x.Tel }).ToListAsync())
                .GroupBy(x => x.CusCode).ToDictionary(g => g.Key, g => g.First());
            var customersEcho = customers.Select(x =>
            {
                cusMap.TryGetValue(x.CusId, out var cus);
                return new
                {
                    x.CusId,
                    CusName = cus?.CusName ?? x.CusName,   // ECHO đè lên cột cùng tên của cgc (nguồn: cus.CusName)
                    Address = cus?.Address ?? x.Address,   // ECHO đè lên cột cùng tên của cgc (nguồn: cus.Address)
                    Tel = cus?.Tel,                        // ECHO mới (nguồn: cus.Tel)
                    x.Mobile, x.Description,
                    INSVIENAME = insuranceCompany.InsVieName,
                    INSADDRESS = insuranceCompany.Address,
                    TELEPHONE = insuranceCompany.Telephone,
                    TAXCODE = insuranceCompany.Taxcode,
                };
            }).ToList();
            return Results.Ok(new { insNo = insuranceCompany.InsNo, count = customersEcho.Count, customers = customersEcho });
        }).RequireAuthorization();


        // ===== Truy vấn hội viên Hyundai theo đại lý (port 1:1 FrmQuery_LoyaltyMember — TCMotor DMSCarSv/Services) =====
        // Nguồn: btnQuery_Click → LoyaltyService.Map_QueryDealer_Member_Create(dealerCode, memberNo, phone);
        // tra Crd_Member bên Loyalty (WA_Crd_Member_Get) lọc MemberNo + PhoneNo + trạng thái "APPROVE".
        app.MapPost("/api/loyalty/member-queries", async (
            QueryLoyaltyMemberDto request,
            AppDbContext database,
            ITenantContext tenant) =>
        {
            // LUẬT 1: mã hội viên bắt buộc.
            if (string.IsNullOrWhiteSpace(request.MemberNo))
                return Results.BadRequest(new { error = "Mã hội viên trống!" });

            // LUẬT 2: số điện thoại bắt buộc.
            if (string.IsNullOrWhiteSpace(request.PhoneNo))
                return Results.BadRequest(new { error = "Số điện thoại trống!" });

            // LUẬT 3: form gốc chặn tại txtPhone_KeyPress — ô điện thoại CHỈ nhận chữ số.
            // API không có sự kiện gõ phím nên phải kiểm lại ở server, nếu không sẽ lọt dữ liệu bẩn.
            var phoneNo = request.PhoneNo.Trim();
            if (!phoneNo.All(char.IsDigit))
                return Results.BadRequest(new { error = "Số điện thoại chỉ được nhập chữ số!" });

            if (string.IsNullOrWhiteSpace(request.DealerCode))
                return Results.BadRequest(new { error = "Cần mã đại lý (dealerCode)." });

            var memberNo = request.MemberNo.Trim().ToUpperInvariant();
            var dealerCode = request.DealerCode.Trim().ToUpperInvariant();

            // Nguồn chỉ chấp nhận hội viên đã duyệt (BuidWhereClause(..., "APPROVE")).
            // Bản fleet không nối được Loyalty thật nên đối chiếu dữ liệu hội viên cục bộ.
            var memberExistsLocally = await database.MemberVouchers
                .AnyAsync(voucher => voucher.OrgId == tenant.OrgId && voucher.MemberNo == memberNo);

            // Ghi nhận map Đại lý ↔ Hội viên (Map_QueryDealer_Member_Create); truy vấn lại thì cập nhật bản cũ.
            var existingQuery = await database.DealerMemberQueries.FirstOrDefaultAsync(query =>
                query.OrgId == tenant.OrgId && query.DealerCode == dealerCode && query.MemberNo == memberNo);
            if (existingQuery is null)
            {
                existingQuery = new DealerMemberQuery { OrgId = tenant.OrgId, DealerCode = dealerCode, MemberNo = memberNo };
                database.DealerMemberQueries.Add(existingQuery);
            }
            existingQuery.PhoneNo = phoneNo;
            existingQuery.CardNo = request.CardNo;
            existingQuery.MemberStatus = "APPROVE";
            existingQuery.QueriedAt = DateTime.Now;

            await database.SaveChangesAsync();
            return Results.Ok(new
            {
                existingQuery.DealerCode,
                existingQuery.MemberNo,
                existingQuery.PhoneNo,
                existingQuery.CardNo,
                foundInLoyalty = memberExistsLocally,
                message = "Truy vấn thành công!"   // đúng thông báo form gốc
            });
        }).RequireAuthorization();


        app.MapGet("/api/loyalty/member-queries", async (
            AppDbContext database, ITenantContext tenant, string? dealerCode, string? memberNo) =>
        {
            var memberQueries = database.DealerMemberQueries.Where(query => query.OrgId == tenant.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
                memberQueries = memberQueries.Where(query => query.DealerCode == dealerCode.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(memberNo))
                memberQueries = memberQueries.Where(query => query.MemberNo == memberNo.Trim().ToUpperInvariant());

            var items = await memberQueries.OrderByDescending(query => query.QueriedAt)
                .Select(query => new { query.DealerCode, query.MemberNo, query.PhoneNo, query.CardNo, query.MemberStatus, query.QueriedAt })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== Lịch sử thời gian GXDK / dự kiến giao xe (port 1:1 FrmHistoryGXDK — TCMotor DMSCarSv/Services) =====
        // Nguồn: Ser_Ro_PlanedDeliveryDate_HisGet / _HisDelete (bảng Ser_Ro_PlanedDeliveryDate_His).
        // Mỗi lần đổi ngày dự kiến giao → ghi 1 dòng lịch sử; dòng mới nhất mang FlagCurrent="1".
        app.MapGet("/api/gxdk", async (
            AppDbContext database,
            ITenantContext tenant,
            string? roNo,
            string? plateNo,
            string? cusName,
            DateTime? fromDate,
            DateTime? toDate) =>
        {
            var historyQuery = database.RoDeliveryDateHistories.Where(history => history.OrgId == tenant.OrgId);

            // Nguồn: txtRONo.Text.Replace("BG-","") — bỏ tiền tố số báo giá trước khi khớp số LSC.
            if (!string.IsNullOrWhiteSpace(roNo))
            {
                var searchRoNo = roNo.Trim().ToUpperInvariant().Replace("BG-", "").Trim();
                historyQuery = historyQuery.Where(history => history.RoNo.Contains(searchRoNo));
            }
            if (!string.IsNullOrWhiteSpace(plateNo))
            {
                var searchPlateNo = plateNo.Trim().ToUpperInvariant();
                historyQuery = historyQuery.Where(history => (history.PlateNo ?? "").ToUpper().Contains(searchPlateNo));
            }
            if (!string.IsNullOrWhiteSpace(cusName))
                historyQuery = historyQuery.Where(history => (history.CusName ?? "").Contains(cusName.Trim()));
            // Khoảng thời gian GXDK (txtPlanedDeliveryDateFrom / txPlanedDeliveryDateTo)
            if (fromDate.HasValue) historyQuery = historyQuery.Where(history => history.PlanedDeliveryDate >= fromDate.Value);
            if (toDate.HasValue) historyQuery = historyQuery.Where(history => history.PlanedDeliveryDate <= toDate.Value);

            var historyRows = await historyQuery
                .OrderByDescending(history => history.PlanedDeliveryDate)
                .Select(history => new
                {
                    history.Id, history.RoNo, history.PlateNo, history.CusName,
                    history.PlanedDeliveryDate, history.Remark, history.FlagCurrent,
                    isLatest = history.FlagCurrent == "1"   // bản mới nhất → UI nên khoá nút xoá
                })
                .ToListAsync();

            return Results.Ok(new { count = historyRows.Count, items = historyRows });
        }).RequireAuthorization();


        // Ghi nhận 1 lần đổi thời gian GXDK: bản cũ bị hạ FlagCurrent="0", bản mới thành "1".
        app.MapPost("/api/gxdk", async (DeliveryDateHistoryDto request, AppDbContext database, ITenantContext tenant) =>
        {
            if (string.IsNullOrWhiteSpace(request.RoNo))
                return Results.BadRequest(new { error = "Cần số lệnh sửa chữa (roNo)." });

            var repairOrderNo = request.RoNo.Trim().ToUpperInvariant().Replace("BG-", "").Trim();
            var repairOrder = await database.RepairOrders
                .FirstOrDefaultAsync(order => order.OrgId == tenant.OrgId && order.RONo == repairOrderNo);
            if (repairOrder is null)
                return Results.NotFound(new { error = $"Không tìm thấy RO {repairOrderNo}." });
            // #916 §12: nguồn Ser_RO_UpdatePlanedDeliveryDate (BizCarSv.Service01.cs:15137) có 2 guard port cũ THIẾU:
            if (repairOrder.Status == "Finished")
                return Results.BadRequest(new { error = "Ser_RO_UpdatePlanedDeliveryDate_InvalidStatus", detail = "RO đã hoàn thành (Finished), không được đổi ngày giao dự kiến." });
            if (repairOrder.PlanedDeliveryDate.HasValue
                && repairOrder.PlanedDeliveryDate.Value.ToString("yyyy-MM-dd HH:mm") == request.PlanedDeliveryDate.ToString("yyyy-MM-dd HH:mm"))
                return Results.BadRequest(new { error = "Ser_RO_UpdatePlanedDeliveryDate_EqualPlanedDeliveryDateOld", detail = "Ngày giao dự kiến mới trùng ngày cũ." });

            // Hạ cờ mọi bản lịch sử trước đó của RO này (chỉ được tồn tại DUY NHẤT 1 bản FlagCurrent="1").
            var previousHistories = await database.RoDeliveryDateHistories
                .Where(history => history.OrgId == tenant.OrgId
                               && history.RepairOrderId == repairOrder.Id
                               && history.FlagCurrent == "1")
                .ToListAsync();
            foreach (var previousHistory in previousHistories) previousHistory.FlagCurrent = "0";

            var newHistory = new RoDeliveryDateHistory
            {
                OrgId = tenant.OrgId,
                RepairOrderId = repairOrder.Id,
                RoNo = repairOrder.RONo,
                PlateNo = request.PlateNo ?? repairOrder.LicensePlate,
                CusName = request.CusName ?? repairOrder.CusName,
                PlanedDeliveryDate = request.PlanedDeliveryDate,
                Remark = request.Remark,
                FlagCurrent = "1"
            };
            database.RoDeliveryDateHistories.Add(newHistory);

            // Đồng bộ luôn ngày dự kiến giao trên chính lệnh sửa chữa.
            repairOrder.PlanedDeliveryDate = request.PlanedDeliveryDate;

            await database.SaveChangesAsync();
            return Results.Ok(new { newHistory.Id, newHistory.RoNo, newHistory.PlanedDeliveryDate, newHistory.FlagCurrent });
        }).RequireAuthorization();


        // Xoá 1 dòng lịch sử — 🔴 GUARD GỐC: cấm xoá bản mới nhất (FlagCurrent="1").
        app.MapDelete("/api/gxdk/{historyId:long}", async (long historyId, AppDbContext database, ITenantContext tenant) =>
        {
            var history = await database.RoDeliveryDateHistories
                .FirstOrDefaultAsync(row => row.OrgId == tenant.OrgId && row.Id == historyId);
            if (history is null) return Results.NotFound(new { error = "Không tồn tại." });

            // Nguồn btnDel_Click: chỉ xoá khi FLAGCURRENT == "0"; ngược lại báo lỗi và KHÔNG xoá.
            if (history.FlagCurrent != "0")
                return Results.BadRequest(new { error = "Không được xóa Thời gian GXDK mới nhất." });

            database.RoDeliveryDateHistories.Remove(history);
            await database.SaveChangesAsync();
            return Results.Ok(new { deleted = historyId });
        }).RequireAuthorization();


        // ===== Voucher điểm hội viên áp vào LSC (port 1:1 FrmMember_Voucher — TCMotor DMSCarSv/Services) =====
        // Nguồn: LoyaltyService.WA_OSCarSv_Crd_MemberVoucher_Get(memberNo) + serROService.Ser_RO_UpdateMemberVoucher.
        // ===== 🔴 #463 TRA THẺ HỘI VIÊN — `LoyaltyService.Crd_Card_Get` (`LoyaltyService.cs:103`) =====
        // TRACE: `Views/Services/FrmQuotation.cs` → `loyaltyService.Crd_Card_Get(cardNo, memberNo, "*", "*")`.
        //   ⚠️ **KHÔNG đi qua WS/biz của DMSCarSv**: gọi thẳng REST sang hệ Loyalty
        //   `Loyalty_URL + "CrdCard/WA_OSCarSv_Crd_Card_Get"` ⇒ grep trong `TERP.BizCarSv` ra **0 dòng**;
        //   ai chỉ tra biz sẽ kết luận nhầm "màn này không có nguồn".
        //
        // 🔴 **ĐẠI LÝ `V3601` BỊ LOẠI ÂM THẦM**: `if (!SystemGlobal.strDealerCode.Equals("V3601"))` mới gọi API.
        //   Với đại lý đó, `objReturn` giữ nguyên đối tượng RỖNG ⇒ màn hiện **không thẻ, không khuyến mãi**,
        //   **không thông báo gì**. Nhân viên sẽ tưởng khách chưa là hội viên. Cờ `dealerExcludedSilently`.
        //   📌 Cùng mã `V3601` đã thấy ở danh sách chặn đăng nhập (#318/#455) — một đại lý bị vô hiệu nhiều nơi.
        // 🔴 **XIN CỘT LẺ = KHÔNG CÓ DỮ LIỆU**: bảng chỉ được nạp khi `strGetCrd_Card.Equals("*")` /
        //   `strGetPromotion.Equals("*")`. Truyền danh sách cột cụ thể thì nguồn vẫn `Tables.Add` một
        //   `DataTable` **rỗng** ⇒ đúng hình dạng, sai nội dung, không lỗi. Cờ `onlyStarReturnsRows`.
        // ⚠️ Bộ lọc (`Crd_Card_Get_BuidWhereClause` — nguồn viết THIẾU chữ "l": **Buid**, giữ nguyên khi tra cứu):
        //   `Crd_Member.MemberNo = @memberNo` · `Crd_Member.**MemberStatus** = "APPROVE"` · `Crd_Card.CardNo = @cardNo`.
        //   ⚠️ "APPROVE" là trạng thái **HỘI VIÊN**, KHÔNG phải trạng thái THẺ (`Crd_Card.CardStatus`) — hai cột
        //     khác nhau, rất dễ port nhầm sang lọc thẻ.
        // ⚠️ `Ft_RecordCount = "123456000"` — con số "vô hạn" gõ tay, không phải giới hạn nghiệp vụ.
        // ⚠️ Kết quả là **HAI bảng**: `Crd_Card` và `Crd_DealUsePromotionDtl`; bảng thứ hai luôn được thêm vào
        //   dataset kể cả khi rỗng ⇒ đếm số bảng không nói lên có dữ liệu hay không.
        app.MapGet("/api/loyalty/cards", async (AppDbContext db, ITenantContext t,
            string? cardNo, string? memberNo, string? getCard, string? getPromotion, string? dealerCode) =>
        {
            // Đại lý bị loại âm thầm ở nguồn — port giữ hành vi nhưng NÓI RA.
            if (string.Equals(dealerCode?.Trim(), "V3601", StringComparison.OrdinalIgnoreCase))
                return Results.Ok(new
                {
                    count = 0, items = Array.Empty<object>(), promotions = Array.Empty<object>(),
                    dealerExcludedSilently = true,
                    note = "Nguồn KHÔNG gọi API Loyalty cho đại lý V3601 và trả dataset rỗng, không báo lỗi.",
                });

            var wantCard = (getCard ?? "*").Trim();
            var wantPromotion = (getPromotion ?? "*").Trim();

            var qy = db.LoyaltyCards.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(memberNo)) qy = qy.Where(x => x.MemberNo == memberNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(cardNo)) qy = qy.Where(x => x.CardNo == cardNo!.Trim().ToUpperInvariant());

            var rows = wantCard == "*"
                ? await qy.OrderBy(x => x.CardNo).Select(x => new
                  {
                      x.CardNo, x.MemberNo, x.NetworkID, x.RankPolicyCode,
                      x.CardTypeUse, x.CardTypeInit, x.CardTypeUsePrev, x.CardNoPrev, x.CardStatus,
                      x.EffDateStart, x.EffDateEnd, x.CardActiveDate,
                      x.PointTotal, x.PointBlock, x.PointAvail,
                      x.AmountTotal, x.AmountBlock, x.AmountAvail,
                      x.QtyVisitTotal, x.QtyVisitBlock, x.QtyVisitAvail,
                      x.PointBonus, x.PointCardRank, x.TotalAmountPeriod,
                      x.FlagExceptionally, x.DLCodeExceptionally, x.Remark,
                  }).ToListAsync()
                : null;

            return Results.Ok(new
            {
                count = rows?.Count ?? 0,
                items = (object?)rows ?? Array.Empty<object>(),
                promotions = Array.Empty<object>(),   // Crd_DealUsePromotionDtl — chưa có nguồn dữ liệu cục bộ
                onlyStarReturnsRows = wantCard != "*" || wantPromotion != "*",
                memberStatusFilter = "APPROVE",
                memberStatusIsMemberNotCard = true,
                recordCountMagicNumber = "123456000",
                dealerExcludedSilently = false,
            });
        }).RequireAuthorization();


        app.MapPost("/api/loyalty/cards", async (LoyaltyCardDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.CardNo) || string.IsNullOrWhiteSpace(dto.MemberNo))
                return Results.BadRequest(new { error = "Cần CardNo và MemberNo." });
            var no = dto.CardNo.Trim().ToUpperInvariant();
            var mem = dto.MemberNo.Trim().ToUpperInvariant();
            var c = await db.LoyaltyCards.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CardNo == no);
            if (c is null) { c = new LoyaltyCard { OrgId = t.OrgId, CardNo = no }; db.LoyaltyCards.Add(c); }
            c.MemberNo = mem;
            c.NetworkID = dto.NetworkID; c.RankPolicyCode = dto.RankPolicyCode;
            c.CardTypeUse = dto.CardTypeUse; c.CardTypeInit = dto.CardTypeInit;
            c.CardTypeUsePrev = dto.CardTypeUsePrev; c.CardNoPrev = dto.CardNoPrev;
            c.CardStatus = dto.CardStatus;
            c.EffDateStart = dto.EffDateStart; c.EffDateEnd = dto.EffDateEnd; c.CardActiveDate = dto.CardActiveDate;
            c.PointTotal = dto.PointTotal; c.PointBlock = dto.PointBlock; c.PointAvail = dto.PointAvail;
            c.AmountTotal = dto.AmountTotal; c.AmountBlock = dto.AmountBlock; c.AmountAvail = dto.AmountAvail;
            c.QtyVisitTotal = dto.QtyVisitTotal; c.QtyVisitBlock = dto.QtyVisitBlock; c.QtyVisitAvail = dto.QtyVisitAvail;
            c.PointBonus = dto.PointBonus; c.PointCardRank = dto.PointCardRank;
            c.TotalAmountPeriod = dto.TotalAmountPeriod;
            c.FlagExceptionally = dto.FlagExceptionally; c.DLCodeExceptionally = dto.DLCodeExceptionally;
            c.Remark = dto.Remark;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.CardNo, c.MemberNo, c.CardTypeUse, c.CardStatus, c.PointAvail });
        }).RequireAuthorization();
    }
}

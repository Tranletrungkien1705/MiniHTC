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
    internal static void MapLegacyPart03(this WebApplication app)
    {
        app.MapGet("/api/docreqs/search-tcg", async (
            AppDbContext db, ITenantContext t,
            string? drTcgListCode, string? drTcgListStatus, DateTime? createdFrom, DateTime? createdTo,
            string? carId, string? vin, string? drTcgDtlStatus,
            string? buPattern, string? enforceBuScope, int? recordStart, int? recordCount) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // Luồng TCG nằm cùng bảng với ĐNGT thường, phân biệt bằng `TypeCRR` (nợ mô hình đã ghi ở #B40).
            var heads = await db.DocReqs.Where(x => x.OrgId == t.OrgId && x.TypeCRR == "DEALERTCG").AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(drTcgListCode))
            { var k = drTcgListCode.Trim().ToUpperInvariant(); heads = heads.Where(h => h.DocReqNo.ToUpperInvariant().Contains(k)).ToList(); }
            if (!string.IsNullOrWhiteSpace(drTcgListStatus))
            { var set = drTcgListStatus.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToHashSet(); heads = heads.Where(h => set.Contains(h.Status)).ToList(); }
            if (createdFrom is not null) heads = heads.Where(h => h.CreatedAt >= createdFrom).ToList();
            if (createdTo is not null) heads = heads.Where(h => h.CreatedAt <= createdTo).ToList();

            var headIds = heads.Select(h => h.Id).ToList();
            var dtls = await db.DocReqCars.Where(x => x.OrgId == t.OrgId && headIds.Contains(x.DocReqId)).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(vin))
            { var k = vin.Trim().ToUpperInvariant(); dtls = dtls.Where(x => x.Vin.ToUpperInvariant().Contains(k)).ToList(); }
            if (!string.IsNullOrWhiteSpace(drTcgDtlStatus)) dtls = dtls.Where(x => x.DRDtlStatus == drTcgDtlStatus.Trim()).ToList();

            // `inner join Car_VIN` — VIN chưa khai bị LOẠI.
            var vinKeys = dtls.Select(x => x.Vin).Distinct().ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vinKeys.Contains(c.VIN)).AsNoTracking().ToListAsync();
            var known = cars.Select(c => c.VIN).ToHashSet();
            var droppedNoCarVin = dtls.Count(x => !known.Contains(x.Vin));
            dtls = dtls.Where(x => known.Contains(x.Vin)).ToList();
            if (!string.IsNullOrWhiteSpace(carId))
            { var k = carId.Trim().ToUpperInvariant(); dtls = dtls.Where(x => x.Vin.ToUpperInvariant().Contains(k)).ToList(); }

            // Phạm vi BU: nguồn dùng LEFT JOIN ⇒ **không loại**. Đo số dòng lẽ ra bị loại; chỉ lọc khi bật cờ.
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            bool InScope(string? dealerCode)
            {
                if (pattern is null) return true;
                var dl = dealers.FirstOrDefault(x => x.DealerCode == dealerCode);
                return dl is not null && (dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern);
            }
            var carDealer = cars.ToDictionary(c => c.VIN, c => c.DealerCode);
            var outOfScopeCount = dtls.Count(x => !InScope(carDealer.TryGetValue(x.Vin, out var dc) ? dc : null));
            if (enforceBuScope == "1")
                dtls = dtls.Where(x => InScope(carDealer.TryGetValue(x.Vin, out var dc) ? dc : null)).ToList();

            // Phân trang trên `distinct DRTCGListCode`, `order by DRTCGListCode`; MyCount đếm TRƯỚC khi cắt.
            var keptHeadIds = dtls.Select(x => x.DocReqId).ToHashSet();
            heads = heads.Where(h => keptHeadIds.Contains(h.Id)).ToList();
            var orderedNos = heads.Select(h => h.DocReqNo).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            var myCount = orderedNos.Count;
            var pageNos = orderedNos.Skip(start).Take(count).ToHashSet();
            heads = heads.Where(h => pageNos.Contains(h.DocReqNo)).ToList();
            var pageIds = heads.Select(h => h.Id).ToHashSet();
            dtls = dtls.Where(x => pageIds.Contains(x.DocReqId)).ToList();

            var items = dtls.Select(x =>
            {
                var h = heads.First(z => z.Id == x.DocReqId);
                var cv = cars.First(c => c.VIN == x.Vin);
                return new
                {
                    drTcgListCode = h.DocReqNo, drTcgListStatus = h.Status, cdrtcglCreatedDate = h.CreatedAt,
                    cdrtcgdVIN = x.Vin, drTcgDtlStatus = x.DRDtlStatus,
                    x.CancelDate, x.CancelBy, x.Remark, x.ApprovedDate1, x.ApprovedBy1, x.ApprovedDate2, x.ApprovedBy2,
                    cvModelCode = cv.ModelCode, cvSpecCode = cv.SpecCode, cvColorCode = cv.ColorCode,
                    ccDealerCode = cv.DealerCode
                };
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                droppedNoCarVin,
                outOfScopeCount, buScopeEnforced = enforceBuScope == "1",
                rbacQuirk = "Nguồn dùng LEFT JOIN Mst_Dealer nhưng chú thích ghi 'Must inner join to filter AbilityOfUser' ⇒ phạm vi BU KHÔNG lọc được. Port giữ đúng nguồn; bật enforceBuScope=1 để lọc theo ý định trong chú thích. CẦN NGHIỆP VỤ CHỐT.",
                filterShapes = "LIKE: DRTCGListCode/VIN/CarId · 'in': DRTCGListStatus · '=': DRTCGDtlStatus · khoảng: CreatedDate",
                joinNote = "inner join Car_VIN ⇒ VIN chưa khai bị LOẠI; điều kiện ConfirmStatus not in ('R','C') nằm TRONG mệnh đề on, không loại cả xe."
            });
        }).RequireAuthorization();

        app.MapPost("/api/docreqs/{no}/cars/delete-tcg", async (string no, CdrCancelDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            // `..._TableDetailBeBlank`
            var vins = (dto.Vins ?? new()).Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v.Trim().ToUpperInvariant()).ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "Car_DocReqTCGDtlDelete_ByDealer_TableDetailBeBlank", message = "Chưa chọn xe nào để xoá." });
            // `..._DuplicateKeyDetail`
            var dup = vins.GroupBy(v => v).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = "Car_DocReqTCGDtlDelete_ByDealer_DuplicateKeyDetail", vin = dup.Key, message = $"VIN {dup.Key} bị trùng trong danh sách!" });
            vins = vins.Distinct().ToList();

            var d = await db.DocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_Car_DocReqDtlNotFound", no });
            // `myCar_CheckCar_DocReqTCGList(…, Flag.Active, Stage.Pending)` — theo CODE là "P", không phải "C".
            if (d.Status != "P")
                return Results.BadRequest(new
                {
                    error = "CommonAppData_Car_DocReqDtl_DRDtlStatusNotMatched",
                    message = $"Đề nghị TCG đang ở '{d.Status}' — chỉ xoá được khi đang chờ duyệt 'P'.",
                    guard = "myCar_CheckCar_DocReqTCGList(Stage.Pending)",
                    sourceQuirk = "Chú thích nguồn viết 'chỉ xóa Đề nghị ở trạng thái C' nhưng THAM SỐ thực là Stage.Pending — port theo CODE."
                });

            var lines = await db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DocReqId == d.Id && vins.Contains(x.Vin)).ToListAsync();
            foreach (var vin in vins)
            {
                // `myCar_CheckCar_DocReqTCGDtl(…, Flag.Active, Stage.Pending)`
                var line = lines.FirstOrDefault(x => x.Vin == vin);
                if (line is null) return Results.BadRequest(new { error = "CommonAppData_Car_DocReqDtlNotFound", vin, message = $"Xe {vin} không nằm trong đề nghị {no}." });
                if (line.DRDtlStatus != "P")
                    return Results.BadRequest(new { error = "CommonAppData_Car_DocReqDtl_DRDtlStatusNotMatched", vin, message = $"Xe {vin} đang ở '{line.DRDtlStatus}' — luồng TCG chỉ xoá được dòng đang 'P'.", note = "Khác luồng thường: ở đó phải HUỶ về 'C' trước rồi mới xoá (#B31)." });
            }

            db.DocReqCars.RemoveRange(lines);
            await db.SaveChangesAsync();

            // "Kỹ thuật lọc ngược": hết dòng thì xoá luôn đầu đề nghị.
            var remain = await db.DocReqCars.CountAsync(x => x.OrgId == t.OrgId && x.DocReqId == d.Id);
            var headerDeleted = false;
            string? headerStatusNew = null;
            if (remain == 0) { db.DocReqs.Remove(d); await db.SaveChangesAsync(); headerDeleted = true; }
            else
            {
                // `SetStatusCar_DocReqTCGList_New20181119(…)` tại `:85481` — cùng hàm rollup của #B40.
                var allDtl = await db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DocReqId == d.Id)
                    .Select(x => x.DRDtlStatus).ToListAsync();
                headerStatusNew = RollupDocReqTcgListStatus(allDtl);
                if (headerStatusNew is not null) { d.Status = headerStatusNew; await db.SaveChangesAsync(); }
            }

            return Results.Ok(new
            {
                requestNo = no, deleted = vins.Count, vins, remainingCars = remain, headerDeleted,
                headerStatus = headerDeleted ? null : d.Status, headerStatusChanged = headerStatusNew is not null,
                rbacNote = "myCommon_CheckHTCDirect ở nguồn BỊ COMMENT — không port (lệnh ByDealer).",
                headerDeleteRule = "Nguồn xoá luôn Car_DocReqTCGList khi không còn Car_DocReqTCGDtl tương ứng."
            });
        }).RequireAuthorization();

        app.MapPost("/api/docreqs/{no}/edit-support", async (string no, DocReqSupportDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var d = await db.DocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_DocReqNotFound", no });
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.Vin)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu được thay đổi" });
            int updated = 0; var notFound = new List<string>();
            foreach (var r in rows)
            {
                var vin = r.Vin!.Trim().ToUpperInvariant();
                var c = await db.DocReqCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqId == d.Id && x.Vin == vin);
                if (c is null) { notFound.Add(vin); continue; }
                c.LetterRepresentationDate = r.LetterRepresentationDate; c.LetterRepresentationNo = r.LetterRepresentationNo; c.LoanSupportDay = r.LoanSupportDay;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // 🔴 DUYỆT CẤP 1 ở HEADER — `CarDocReqApprove1_New20181119` (Biz.HTC.WH.cs:82296-82380). Vào từ "P".
        //    ⚠️ Luật rẽ nhánh theo LOẠI ĐỀ NGHỊ: `TypeCRR == "NORMAL"` ⇒ **nhảy thẳng "A2"** và ghi luôn
        //    ApprovedDate2/By2 (đề nghị thường duyệt một lần là xong); loại khác chỉ lên "A1", còn phải
        //    duyệt cấp 2 **theo TỪNG XE**. Port cũ có submit/complete phẳng — mất hẳn nhánh này.
        app.MapPost("/api/docreqs/{no}/approve1", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var d = await db.DocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_DocReqNotFound", no });
            if (d.Status != "P") return Results.BadRequest(new { error = "CommonAppData_DRListStatusNotMatched", message = "Chỉ duyệt cấp 1 đề nghị đang chờ duyệt (P)." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            d.ApprovedDate1 = now; d.ApprovedBy1 = who;
            if (string.Equals(d.TypeCRR, "NORMAL", StringComparison.OrdinalIgnoreCase))
            { d.Status = "A2"; d.ApprovedDate2 = now; d.ApprovedBy2 = who; }
            else d.Status = "A1";
            // Dòng đi theo header ở bước này (nguồn duyệt cấp 2 vào từ "A1" của DÒNG).
            foreach (var c in await db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DocReqId == d.Id && x.DRDtlStatus == "P").ToListAsync())
                c.DRDtlStatus = d.Status;
            await db.SaveChangesAsync();
            return Results.Ok(new { d.DocReqNo, status = d.Status, d.TypeCRR, oneStep = d.Status == "A2" });
        }).RequireAuthorization();


        // 🔴 HUỶ CẢ ĐỀ NGHỊ — `CarDocReqListCancel_New20181119` (Biz.HTC.WH.cs:84912-85170).
        // Khác hẳn huỷ từng xe: chỉ vào từ **"P"** (đề nghị chưa duyệt), và **lan trạng thái "C" xuống MỌI dòng**.
        app.MapPost("/api/docreqs/{no}/cancel", async (string no, DocReqCarActionDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var d = await db.DocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_DocReqNotFound", no });
            if (d.Status != "P") return Results.BadRequest(new { error = "CommonAppData_DRListStatusNotMatched", message = "Chỉ huỷ được đề nghị đang chờ duyệt (P)." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";

            // 🔴 RBAC theo NGƯỜI TẠO, không theo đại lý ghi trên đề nghị: nguồn lấy `CreatedBy` → đại lý của
            //    người đó → `myCommon_CheckAccessDealerData(BUPattern, BUCode)`. Nguyên văn comment nguồn:
            //    "Đại lý được Hủy đề nghị do Đại lý tạo ra. Không được hủy đề nghị do HTC tạo hộ".
            //    ⚠️ MiniHTC chưa có tầng BUPattern/ability ⇒ tạm kiểm bằng chính người tạo; đã ghi nợ RBAC.
            if (!string.IsNullOrWhiteSpace(d.CreatedBy) && !string.Equals(d.CreatedBy, who, StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = $"Đề nghị do '{d.CreatedBy}' tạo — bạn không huỷ được đề nghị người khác tạo hộ." });

            var cars = await db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DocReqId == d.Id).ToListAsync();
            var vins = cars.Select(x => x.Vin).ToList();

            // Huỷ đề nghị NORMAL thì phải huỷ đề nghị SPECIAL của cùng xe TRƯỚC (nguồn kiểm từng VIN).
            if (string.Equals(d.TypeCRR, "NORMAL", StringComparison.OrdinalIgnoreCase))
            {
                var specialIds = db.DocReqs.Where(x => x.OrgId == t.OrgId && x.TypeCRR == "SPECIAL" && x.Id != d.Id).Select(x => x.Id);
                var blocked = await db.DocReqCars.Where(x => x.OrgId == t.OrgId && vins.Contains(x.Vin) && specialIds.Contains(x.DocReqId))
                    .Select(x => x.Vin).FirstOrDefaultAsync();
                if (blocked != null)
                    return Results.BadRequest(new { error = "CarDocReqListCancel_ExistAnotherSpecial", vin = blocked, message = $"Xe {blocked} còn đề nghị loại đặc biệt — phải huỷ đề nghị đặc biệt trước." });
            }
            // Guard hạ nguồn: đề nghị giải chấp (ReqDMNo) và đề nghị hoá đơn (ReqIVNo).
            var dm = await db.RedeemRequestLines.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN!)).Select(x => x.VIN).FirstOrDefaultAsync();
            if (dm != null) return Results.BadRequest(new { error = "CarDocReqListCancel_ExistRedeem", vin = dm, message = $"Xe {dm} đã có đề nghị giải chấp — không huỷ được đề nghị hồ sơ." });
            var iv = await db.RedeemInvoiceRequestLines.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN!)).Select(x => x.VIN).FirstOrDefaultAsync();
            if (iv != null) return Results.BadRequest(new { error = "CarDocReqListCancel_ExistRDInvoice", vin = iv, message = $"Xe {iv} đã có đề nghị hoá đơn — không huỷ được đề nghị hồ sơ." });

            var now = DateTime.Now;
            d.Status = "C"; d.CancelDate = now; d.CancelBy = who;
            // Nguồn lan xuống MỌI dòng bằng một câu update (không lọc theo trạng thái dòng).
            // #B45 SS12 - ghi luon CancelDate/CancelBy cho DONG (nguon Car_DocReqTCGDtl co hai cot nay)
            foreach (var c in cars) { c.DRDtlStatus = "C"; c.CancelDate = now; c.CancelBy = who; }

            // Nguồn gửi email thông báo khi đề nghị do ĐẠI LÝ tạo (`TypeCRR == DEALER`) — nhánh dễ bị bỏ sót.
            var mailed = false;
            if (string.Equals(d.TypeCRR, "DEALER", StringComparison.OrdinalIgnoreCase))
            {
                db.EmailSends.Add(new EmailSend
                {
                    OrgId = t.OrgId,
                    BatchNo = "DRCANCEL" + now.ToString("yyMMddHHmmss"),
                    Email = "",
                    EmailType = "DOCREQ_CANCEL",
                    Subject = $"Huỷ đề nghị giấy tờ {d.DocReqNo}",
                    Body = $"Đề nghị {d.DocReqNo} (đại lý {d.DealerCode}, {cars.Count} xe) đã bị huỷ bởi {who}." + (dto?.Remark is null ? "" : $" Lý do: {dto.Remark}"),
                    DealerCode = d.DealerCode,
                    Status = "0",   // hàng đợi — đúng cờ nguồn, chưa gửi
                });
                mailed = true;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { d.DocReqNo, status = d.Status, statusName = "Huỷ", carsCancelled = cars.Count, mailQueued = mailed });
        }).RequireAuthorization();


        // 🔴 DUYỆT CẤP 2 / TỪ CHỐI / HUỶ — nguồn thao tác theo **TỪNG XE**, không theo cả đề nghị:
        //    `CarDocReqDtlApprove2_New20181119` (82492) · `CarDocReqDtlReject_New20181119` (83426) ·
        //    `CarDocReqDtlCancel_New20210223` (82986).
        //    ⚠️ TWIN: WS 32-bit gọi bản Cancel `_New20181119`, còn **`TERP.WSHTC.64` gọi `_New20210223`**
        //    (bản 64-bit là bản CI/CD đang chạy) ⇒ port theo `_New20210223`.
        app.MapPost("/api/docreqs/{no}/cars/{vin}/{action}", async (string no, string vin, string action, DocReqCarActionDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve2" or "reject" or "cancel"))
                return Results.BadRequest(new { error = "action = approve2|reject|cancel" });
            no = no.Trim().ToUpperInvariant(); vin = vin.Trim().ToUpperInvariant();
            var d = await db.DocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_DocReqNotFound", no });
            var c = await db.DocReqCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqId == d.Id && x.Vin == vin);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_Car_DocReqDtlNotFound", no, vin });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            if (action == "approve2")
            {
                // 🔴 Luồng TCG dùng hàm RIÊNG `CarDocReqTCGDtlApprove2_New20181119` (Biz.HTC.WH.cs:82847-82931):
                //    vào từ **"P"** (không phải "A1") rồi lên thẳng "A2", và ghi **CẢ BỐN** cột duyệt cùng lúc —
                //    duyệt một lần là qua cả hai cấp.
                //    ⚠️ Nợ cấu trúc: nguồn để luồng TCG ở **bảng RIÊNG** `Car_DocReqTCGList`/`Car_DocReqTCGDtl`
                //    (cột trạng thái `DRTCGDtlStatus`), MiniHTC đang gộp chung và phân biệt bằng `TypeCRR`.
                if (string.Equals(d.TypeCRR, "DEALERTCG", StringComparison.OrdinalIgnoreCase))
                {
                    if (c.DRDtlStatus != "P") return Results.BadRequest(new { error = "CommonAppData_Car_DocReqDtl_DRDtlStatusNotMatched", message = $"Xe {vin} (luồng TCG) phải đang chờ duyệt (P)." });
                    c.DRDtlStatus = "A2";
                    c.ApprovedDate1 = now; c.ApprovedBy1 = who; c.ApprovedDate2 = now; c.ApprovedBy2 = who;
                    await db.SaveChangesAsync();

                    // ===== #B40 GAP — SIDE-EFFECT `SetStatusCar_DocReqTCGList_New20181119` (`Biz.HTC.WH.cs:82627`) =====
                    // Nguồn gọi ngay sau khi ghi dòng (`:82936`) để **TÍNH LẠI trạng thái ĐẦU đề nghị** từ trạng thái
                    // của TẤT CẢ các dòng. Port cũ thiếu hẳn ⇒ đầu đề nghị **đứng nguyên trạng thái cũ mãi mãi**,
                    // dù mọi dòng đã duyệt xong. Chuỗi `if / else if` — **nhánh đầu khớp là dừng**, đúng thứ tự:
                    //   1. có **BẤT KỲ** dòng "A1"            → "A1"   (một dòng A1 thắng tất cả)
                    //   2. `countF + countC == countAll && countF > 0` → "F"
                    //   3. `countC == countAll`               → "C"
                    //   4. `countP == countAll`               → "P"
                    //   5. `countA2 == countAll`              → "A2"
                    //   6. `countAll == countF + countA2`     → "A2"
                    //   7. `else`                             → **KHÔNG LÀM GÌ** (thân đã bị comment sạch ở nguồn)
                    var allDtl = await db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DocReqId == d.Id)
                        .Select(x => x.DRDtlStatus).ToListAsync();
                    var headerStatusNew = RollupDocReqTcgListStatus(allDtl);
                    if (headerStatusNew is not null) { d.Status = headerStatusNew; await db.SaveChangesAsync(); }
                    return Results.Ok(new
                    {
                        no, vin, status = c.DRDtlStatus, statusName = "Duyệt cấp 2 (TCG, một bước)",
                        headerStatus = d.Status, headerStatusChanged = headerStatusNew is not null,
                        rollupRule = "SetStatusCar_DocReqTCGList: A1 nếu có bất kỳ dòng A1; F nếu F+C=All và F>0; C nếu toàn C; P nếu toàn P; A2 nếu toàn A2 hoặc F+A2=All; else GIỮ NGUYÊN."
                    });
                }
                // Nguồn: `strRequestStatusListToCheck = Stage.Approved1` ⇒ CHỈ từ "A1".
                if (c.DRDtlStatus != "A1") return Results.BadRequest(new { error = "CommonAppData_Car_DocReqDtl_DRDtlStatusNotMatched", message = $"Xe {vin} phải ở trạng thái duyệt cấp 1 (A1)." });
                c.DRDtlStatus = "A2"; c.ApprovedDate2 = now; c.ApprovedBy2 = who;
                await db.SaveChangesAsync();
                return Results.Ok(new { no, vin, status = c.DRDtlStatus, statusName = "Duyệt cấp 2" });
            }

            // Hai nhánh còn lại đều yêu cầu HEADER thuộc "P,A1,A2,F" (nguồn guard cả hai tầng).
            if (d.Status is not ("P" or "A1" or "A2" or "F"))
                return Results.BadRequest(new { error = "CommonAppData_DRListStatusNotMatched", message = $"Đề nghị đang ở trạng thái '{d.Status}' — không thao tác được." });

            if (action == "reject")
            {
                // 🔴 Nguồn cho từ chối CHỈ từ "A2" — tức là **từ chối SAU khi đã duyệt cấp 2**, không phải trước.
                if (c.DRDtlStatus != "A2") return Results.BadRequest(new { error = "CommonAppData_Car_DocReqDtl_DRDtlStatusNotMatched", message = $"Xe {vin} chỉ từ chối được sau khi đã duyệt cấp 2 (A2)." });
                c.DRDtlStatus = "R"; c.RejectDate = now; c.RejectBy = who; c.Remark = dto?.Remark;
                await db.SaveChangesAsync();
                return Results.Ok(new { no, vin, status = c.DRDtlStatus, statusName = "Từ chối" });
            }

            // cancel: dòng phải thuộc "A1,A2" + 3 ràng buộc hạ nguồn của nguồn.
            if (c.DRDtlStatus is not ("A1" or "A2"))
                return Results.BadRequest(new { error = "CommonAppData_Car_DocReqDtl_DRDtlStatusNotMatched", message = $"Xe {vin} chỉ huỷ được khi đang ở A1 hoặc A2." });
            // (1) Đã phát hành hoá đơn HTC hoặc TCG cho xe ⇒ cấm huỷ.
            if (await db.InvoiceLines.AnyAsync(x => x.OrgId == t.OrgId && x.Vin == vin))
                return Results.BadRequest(new { error = "CarDocReqDtlCancel_ExistInvoice", message = $"Xe {vin} đã có hoá đơn — không huỷ được đề nghị hồ sơ." });
            // (2) Đã có đề nghị giải chấp (`ReqDMNo`) ⇒ cấm.
            if (await db.RedeemRequestLines.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vin))
                return Results.BadRequest(new { error = "CarDocReqDtlCancel_ExistRedeem", message = $"Xe {vin} đã có đề nghị giải chấp — không huỷ được." });
            // (3) Xe đang nằm trong một đề nghị loại SPECIAL khác ⇒ cấm.
            var specialIds = db.DocReqs.Where(x => x.OrgId == t.OrgId && x.TypeCRR == "SPECIAL" && x.Id != d.Id).Select(x => x.Id);
            if (await db.DocReqCars.AnyAsync(x => x.OrgId == t.OrgId && x.Vin == vin && specialIds.Contains(x.DocReqId)))
                return Results.BadRequest(new { error = "CarDocReqDtlCancel_ExistAnotherSpecial", message = $"Xe {vin} đang thuộc một đề nghị loại đặc biệt khác — không huỷ được." });
            c.DRDtlStatus = "C"; c.Remark = dto?.Remark; c.CancelDate = DateTime.Now; c.CancelBy = user.Identity?.Name ?? "system";   // #B45 SS12
            await db.SaveChangesAsync();
            return Results.Ok(new { no, vin, status = c.DRDtlStatus, statusName = "Huỷ" });
        }).RequireAuthorization();


        // ===== Thiết lập hóa đơn theo model (InvoiceSetup — port 1:1 FrmMst_InvoiceSetup, 2010.HTC/Admin/Product) =====
        app.MapGet("/api/invoicesetups", async (AppDbContext db, ITenantContext t, string? active, string? model) =>
        {
            var q = db.InvoiceSetups.Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(s => s.FlagActive == active);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(s => s.ModelCode == model);
            var items = await q.OrderByDescending(s => s.Id).Take(500).Select(s => new { s.ModelCode, s.FlagInvoiceHTMV, s.FlagInvoiceTCG, s.FlagActive, s.LogLUDateTime, s.LogLUBy, s.CreatedAt }).ToListAsync();   // #1254 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/invoicesetups", async (InvoiceSetupDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ModelCode)) return Results.BadRequest(new { error = "Chưa nhập model." });
            var md = dto.ModelCode.Trim().ToUpperInvariant();
            var ex = await db.InvoiceSetups.FirstOrDefaultAsync(s => s.OrgId == t.OrgId && s.ModelCode == md);
            if (ex is not null) { ex.FlagInvoiceHTMV = dto.FlagInvoiceHTMV == "1" ? "1" : "0"; ex.FlagInvoiceTCG = dto.FlagInvoiceTCG == "1" ? "1" : "0"; ex.FlagActive = "1"; await db.SaveChangesAsync(); return Results.Ok(new { ex.ModelCode, updated = true }); }
            var s2 = new InvoiceSetup { OrgId = t.OrgId, ModelCode = md, FlagInvoiceHTMV = dto.FlagInvoiceHTMV == "1" ? "1" : "0", FlagInvoiceTCG = dto.FlagInvoiceTCG == "1" ? "1" : "0", FlagActive = "1" };
            db.InvoiceSetups.Add(s2); await db.SaveChangesAsync();
            return Results.Ok(new { s2.ModelCode, updated = false });
        }).RequireAuthorization();


        // ===== #185 THIẾT LẬP HOÁ ĐƠN theo model — cụm `Mst_InvoiceSetup_*` =====
        // Nguồn: `TERP.BizHTC/DataWH/Biz.HTC.WH.cs` (csproj 272) — `_CreateMulti` (206588), `_Update` (207257).
        // BƯỚC 3B: hàm `_Update` bắt đầu **KHÁC DÒNG** (laptop 207257 / máy 150 207262) — căn theo MỐC HÀM
        //   (luật #156), vùng 160 dòng md5 `5cdaec42` KHỚP. Đã liệt kê ranh giới hàm: 207257 → 207415.
        // 🔴 TWIN: cụm này **CHỈ có ở WS 64-bit** (`_CreateMulti` · `_Get` · `_Update`); WS 32-bit **không có hàm nào**.
        //
        // 🔴 Cách tìm ra: danh sách 36 hàm field-mask (#184). Đây là hàm thứ BA được port.
        //    Port cũ chỉ có POST upsert đơn — **ghi CẢ HAI cờ mỗi lần gọi**, tức rộng hơn nguồn.
        //
        // 🔴 `_CreateMulti` — tạo HÀNG LOẠT, ba guard mỗi dòng:
        //    · `Mst_InvoiceSetup_CheckDB(..., Flag.No)` — model **CHƯA có** thiết lập (chặn trùng);
        //    · `Mst_CarModel_CheckDB_New20210604(..., Flag.Yes)` — model phải TỒN TẠI trong master xe;
        //    · hai cờ phải là **đúng "0" hoặc "1"**, rỗng cũng là lỗi
        //      (`CreateMulti_InvalidFlagInvoiceHTMV` / `_InvalidFlagInvoiceTCG`).
        //      ⚠️ Port cũ dùng `dto.X == "1" ? "1" : "0"` ⇒ **nuốt mọi giá trị rác thành "0"** thay vì báo lỗi.
        app.MapPost("/api/invoicesetups/create-multi", async (InvoiceSetupMultiDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto.Items ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.ModelCode)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Chưa có dòng thiết lập nào." });   // CreateMulti_TableBlank
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var built = new List<InvoiceSetup>();
            foreach (var r in rows)
            {
                var md = r.ModelCode!.Trim().ToUpperInvariant();
                if (await db.InvoiceSetups.AnyAsync(s => s.OrgId == t.OrgId && s.ModelCode == md))
                    return Results.BadRequest(new { error = $"Model {md} đã có thiết lập hoá đơn.", modelCode = md });
                if (!await db.CarModelStds.AnyAsync(m => m.OrgId == t.OrgId && m.ModelCode == md))
                    return Results.BadRequest(new { error = $"Model {md} không tồn tại trong danh mục xe.", modelCode = md });
                // Hai cờ PHẢI là "0" hoặc "1" — rỗng/giá trị lạ đều là LỖI, không tự quy về "0".
                if (r.FlagInvoiceHTMV is not ("0" or "1"))
                    return Results.BadRequest(new { error = $"Model {md}: cờ hoá đơn HTMV phải là \"0\" hoặc \"1\".", modelCode = md });
                if (r.FlagInvoiceTCG is not ("0" or "1"))
                    return Results.BadRequest(new { error = $"Model {md}: cờ hoá đơn TCG phải là \"0\" hoặc \"1\".", modelCode = md });
                built.Add(new InvoiceSetup { OrgId = t.OrgId, ModelCode = md,
                    FlagInvoiceHTMV = r.FlagInvoiceHTMV!, FlagInvoiceTCG = r.FlagInvoiceTCG!,
                    FlagActive = "1", CreatedAt = now, LogLUDateTime = now, LogLUBy = who });
            }
            db.InvoiceSetups.AddRange(built);
            await db.SaveChangesAsync();
            return Results.Ok(new { created = built.Count, models = built.Select(x => x.ModelCode) });
        }).RequireAuthorization();


        // 🔴 `_Update` (207257) — FIELD-MASK hai cờ:
        //    `bUpd_FlagInvoiceHTMV = mask.Contains("Mst_InvoiceSetup.FlagInvoiceHTMV".ToUpper())`
        //    `bUpd_FlagInvoiceTCG  = mask.Contains("Mst_InvoiceSetup.FlagInvoiceTCG".ToUpper())`
        //    Chỉ cờ có trong mask mới được ghi; `LogLUDateTime`/`LogLUBy` **luôn** ghi.
        //    Guard duy nhất: `Mst_InvoiceSetup_CheckDB(..., Flag.Yes)` — bản ghi phải tồn tại.
        //    ⚠️ **KHÔNG có guard theo cột** ở lệnh này (khác #184) — mask chỉ chọn cột, không kéo theo kiểm tra.
        // ⚠️ LỆCH CÓ CHỦ ĐÍCH: nguồn ghi `LogLUDateTime` với format **"yyyyMMddHH:mm:ss"** (thiếu dấu gạch/khoảng
        //    trắng) — toàn hệ dùng "yyyy-MM-dd HH:mm:ss" ở **671** chỗ, format kia chỉ **10** chỗ ⇒ lỗi gõ của nguồn,
        //    không phải quy ước. Ghi mốc bằng `DateTime` chuẩn (luật `C0-ducentesimustricesimussecundus`).
        app.MapPost("/api/invoicesetups/{model}/update", async (string model, InvoiceSetupUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            model = model.Trim().ToUpperInvariant();
            var s = await db.InvoiceSetups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == model);
            if (s is null) return Results.NotFound(new { model });

            var mask = (dto.FtColsUpd ?? "").ToUpperInvariant();
            var updHTMV = mask.Contains("MST_INVOICESETUP.FLAGINVOICEHTMV");
            var updTCG = mask.Contains("MST_INVOICESETUP.FLAGINVOICETCG");

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (updHTMV) s.FlagInvoiceHTMV = (dto.FlagInvoiceHTMV ?? "").Trim();
            if (updTCG) s.FlagInvoiceTCG = (dto.FlagInvoiceTCG ?? "").Trim();
            s.LogLUDateTime = DateTime.Now; s.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { s.ModelCode, updatedHTMV = updHTMV, updatedTCG = updTCG,
                s.FlagInvoiceHTMV, s.FlagInvoiceTCG, s.LogLUDateTime, s.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/invoicesetups/{model}/toggle", async (string model, AppDbContext db, ITenantContext t) =>
        {
            model = model.Trim().ToUpperInvariant();
            var s = await db.InvoiceSetups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == model);
            if (s is null) return Results.NotFound(new { model });
            s.FlagActive = s.FlagActive == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { s.ModelCode, flagActive = s.FlagActive });
        }).RequireAuthorization();


        // ===== Ngưỡng bán hàng — ⛔ #389 HỢP NHẤT SONG SINH Mst_MngRateTonKhoBanHang: SalesInventoryThreshold ≡ MngRateTonKhoBanHang. Bản chuẩn port đúng
        // `_Get`/`_Save` (/api/dms40/mngrate-tonkho-banhang). Route này là BÍ DANH: GET đọc bản chuẩn (FlagActive luôn "1" — nguồn không có cờ);
        // POST = _Save một dòng (xoá theo khoá đôi rồi chèn, guard nguồn ModelCode phải tồn tại); /toggle ⇒ 400 (nguồn không có "tắt" — muốn bỏ thì xoá).
        app.MapGet("/api/salesinvthresholds", async (AppDbContext db, ITenantContext t, string? dealer, string? model, string? active) =>
        {
            var q = db.MngRateTonKhoBanHangs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode == model);
            if (active == "0") q = q.Where(x => false);
            var items = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.ModelCode).Take(500).Select(x => new { x.DealerCode, x.ModelCode, x.NguongBH, FlagActive = "1", x.Remark, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #1254 & #Round129 §12
            return Results.Ok(new { count = items.Count, items, mergedInto = "/api/dms40/mngrate-tonkho-banhang" });
        }).RequireAuthorization();


        app.MapPost("/api/salesinvthresholds", async (SalesInvThresholdDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Mst_MngRateTonKhoBanHang_Create_InvalidDealerCode" });
            if (string.IsNullOrWhiteSpace(dto.ModelCode)) return Results.BadRequest(new { error = "Mst_MngRateTonKhoBanHang_Create_InvalidModelCode" });
            if (dto.NguongBH < 0) return Results.BadRequest(new { error = "Mst_MngRateTonKhoBanHang_Create_InvalidNguongBH" });
            var dl = dto.DealerCode.Trim().ToUpperInvariant(); var md = dto.ModelCode.Trim().ToUpperInvariant();
            if (!await db.CarModelStds.AnyAsync(m => m.OrgId == t.OrgId && m.ModelCode == md))
                return Results.BadRequest(new { error = "Mst_MngRateTonKhoBanHang_Create_InvalidModelCode", check = new { ModelCode = md } });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var ex = await db.MngRateTonKhoBanHangs.Where(x => x.OrgId == t.OrgId && x.DealerCode == dl && x.ModelCode == md).ToListAsync();
            db.MngRateTonKhoBanHangs.RemoveRange(ex);   // _Save: xoá theo khoá đôi rồi chèn lại
            var item = new MngRateTonKhoBanHang { OrgId = t.OrgId, DealerCode = dl, ModelCode = md, NguongBH = dto.NguongBH, Remark = dto.Remark,
                CreatedDate = dto.CreatedDate ?? now, CreatedBy = dto.CreatedBy ?? who,
                LogLUDateTime = now, LogLUBy = who };
            db.MngRateTonKhoBanHangs.Add(item);
            await db.SaveChangesAsync();
            return Results.Ok(new { DealerCode = dl, ModelCode = md, dto.NguongBH, item.CreatedDate, item.CreatedBy, updated = ex.Count > 0 });
        }).RequireAuthorization();


        app.MapPost("/api/salesinvthresholds/{dealer}/{model}/toggle", (string dealer, string model) =>
            Results.BadRequest(new { error = "Mst_MngRateTonKhoBanHang không có cờ hiệu lực — muốn bỏ thì XOÁ (_Save FlagIsDelete=1).", route = "/api/dms40/mngrate-tonkho-banhang/save" })).RequireAuthorization();


        // ===== Xe thế chấp tại ngân hàng (BankCarMortage — port 1:1 FrmBankCarMortage + FrmDeliveryPlan, cụm Bank) =====
        // Màn 1: tra cứu list xe đang thế chấp (dealer/bank/vin/socode/ngày giao tài sản).
        app.MapGet("/api/bankmortages", async (AppDbContext db, ITenantContext t, string? dealer, string? bank, string? vin, string? soCode, string? guaranteeType, string? active, string? mortageBankPattern) =>
        {
            var q = db.BankCarMortages.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(m => m.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(bank)) q = q.Where(m => m.BankCode == bank || m.MortageBankCode == bank);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(m => m.VIN.Contains(vin!));
            // 🔴 RBAC của `Bank_CarVIN_Mortage_Get` (TERP.BizBank/Report.cs:1527+) dùng BIẾN THỂ KHÁC:
            // pattern lấy từ **`MBBankBUPattern`** (KHÔNG phải `MBBankCode`) và lọc theo **ngân hàng đang nhận
            // thế chấp CỦA XE** (`mb.BankCode = cv.MortageBankCode`) — KHÔNG rẽ nhánh theo vai trò.
            if (!string.IsNullOrWhiteSpace(mortageBankPattern))
            { var pmb = mortageBankPattern!.Trim().Replace("%", ""); q = q.Where(m => m.MortageBankCode.Contains(pmb)); }
            if (!string.IsNullOrWhiteSpace(soCode)) q = q.Where(m => m.SOCode == soCode);
            if (!string.IsNullOrWhiteSpace(guaranteeType)) q = q.Where(m => m.GuaranteeType == guaranteeType);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(m => m.FlagActive == active);
            var items = await q.OrderByDescending(m => m.Id).Take(500)
                .Select(m => new { m.VIN, m.CarId, m.SOCode, m.DealerCode, m.BankCode, m.MortageBankCode, m.ModelCode, m.SpecCode, m.GuaranteeType, m.DeliveryRangeType, m.MortageStartDate, m.DlvStartDate, m.DlvEndDate, m.FlagActive, m.CreatedAt }).ToListAsync();   // #1254 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Đăng ký/cập nhật xe thế chấp (upsert theo VIN).
        app.MapPost("/api/bankmortages", async (BankMortageDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.VIN)) return Results.BadRequest(new { error = "Chưa nhập số khung (VIN)." });
            if (string.IsNullOrWhiteSpace(dto.MortageBankCode)) return Results.BadRequest(new { error = "Chưa chọn ngân hàng nhận thế chấp." });
            // 🔴 #186 SỬA BUG DỮ LIỆU: `GuaranteeType` KHÔNG phải cờ 0/1 mà là **loại bảo lãnh**
            //    (`TConst.GuaranteeType`, Const.Main.cs:1139): **"BL"** bảo lãnh · **"LCTC"** LC trả chậm
            //    · **"LCUP"** LC Upas · **"EPLC"**. Port cũ ép `dto.GuaranteeType == "1" ? "1" : "0"`
            //    ⇒ MỌI loại bảo lãnh đều thành "0"/"1" và guard ở #161 (`grtType == "BL"` ⇒ BANKBL,
            //    `LCTC`/`LCUP` ⇒ BANKLC) **KHÔNG BAO GIỜ khớp** — bug câm LIÊN CỤM.
            var gtIn = (dto.GuaranteeType ?? "").Trim().ToUpperInvariant();
            if (gtIn is not ("BL" or "LCTC" or "LCUP" or "EPLC"))
                return Results.BadRequest(new { error = "Loại bảo lãnh phải là BL | LCTC | LCUP | EPLC." });
            var gt = gtIn;
            var range = dto.DeliveryRangeType is "DlvThisWeek" or "DlvNextWeek" ? dto.DeliveryRangeType : "DlvImmediate";
            var vin = dto.VIN.Trim().ToUpperInvariant();
            var ex = await db.BankCarMortages.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.VIN == vin);
            if (ex is not null)
            {
                ex.CarId = dto.CarId ?? ""; ex.SOCode = dto.SOCode ?? ""; ex.DealerCode = dto.DealerCode ?? "";
                ex.BankCode = dto.BankCode ?? ""; ex.MortageBankCode = dto.MortageBankCode; ex.ModelCode = dto.ModelCode ?? ""; ex.SpecCode = dto.SpecCode ?? "";
                ex.GuaranteeType = gt; ex.DeliveryRangeType = range;
                ex.MortageStartDate = dto.MortageStartDate; ex.DlvStartDate = dto.DlvStartDate; ex.DlvEndDate = dto.DlvEndDate; ex.FlagActive = "1";
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.VIN, updated = true });
            }
            var m2 = new BankCarMortage
            {
                OrgId = t.OrgId, VIN = vin, CarId = dto.CarId ?? "", SOCode = dto.SOCode ?? "", DealerCode = dto.DealerCode ?? "",
                BankCode = dto.BankCode ?? "", MortageBankCode = dto.MortageBankCode, ModelCode = dto.ModelCode ?? "", SpecCode = dto.SpecCode ?? "",
                GuaranteeType = gt, DeliveryRangeType = range, MortageStartDate = dto.MortageStartDate, DlvStartDate = dto.DlvStartDate, DlvEndDate = dto.DlvEndDate, FlagActive = "1"
            };
            db.BankCarMortages.Add(m2); await db.SaveChangesAsync();
            return Results.Ok(new { m2.VIN, updated = false });
        }).RequireAuthorization();


        app.MapPost("/api/bankmortages/{vin}/toggle", async (string vin, AppDbContext db, ITenantContext t) =>
        {
            vin = vin.Trim().ToUpperInvariant();
            var m = await db.BankCarMortages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin);
            if (m is null) return Results.NotFound(new { vin });
            m.FlagActive = m.FlagActive == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { m.VIN, flagActive = m.FlagActive });
        }).RequireAuthorization();


        // Màn 2: Kế hoạch giao xe (FrmDeliveryPlan) — pivot đếm xe theo khoảng giao × model, lọc dealer/bank/loại BL.
        app.MapGet("/api/bankmortages/deliveryplan", async (AppDbContext db, ITenantContext t, string? dealer, string? bank, string? guaranteeType, string? mortageBankPattern) =>
        {
            var q = db.BankCarMortages.Where(m => m.OrgId == t.OrgId && m.FlagActive == "1");
            // 🔴 RBAC của `Bank_CarVIN_Mortage_Get` (TERP.BizBank/Report.cs:1527+) dùng BIẾN THỂ KHÁC:
            // pattern lấy từ **`MBBankBUPattern`** (KHÔNG phải `MBBankCode`) và lọc theo **ngân hàng đang nhận
            // thế chấp CỦA XE** (`mb.BankCode = cv.MortageBankCode`) — KHÔNG rẽ nhánh theo vai trò.
            if (!string.IsNullOrWhiteSpace(mortageBankPattern))
            { var pmb = mortageBankPattern!.Trim().Replace("%", ""); q = q.Where(m => m.MortageBankCode.Contains(pmb)); }
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(m => m.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(bank)) q = q.Where(m => m.BankCode == bank || m.MortageBankCode == bank);
            if (!string.IsNullOrWhiteSpace(guaranteeType)) q = q.Where(m => m.GuaranteeType == guaranteeType);
            var rows = await q.Select(m => new { m.ModelCode, m.DeliveryRangeType }).ToListAsync();
            var pivot = rows.GroupBy(r => r.ModelCode)
                .Select(g => new
                {
                    modelCode = string.IsNullOrEmpty(g.Key) ? "(chưa rõ)" : g.Key,
                    giaoNgay = g.Count(x => x.DeliveryRangeType == "DlvImmediate"),
                    trongTuan = g.Count(x => x.DeliveryRangeType == "DlvThisWeek"),
                    tuanToi = g.Count(x => x.DeliveryRangeType == "DlvNextWeek"),
                    total = g.Count()
                })
                .OrderByDescending(x => x.total).ToList();
            return Results.Ok(new { total = rows.Count, byRange = new[] { new { key = "Giao ngay", value = rows.Count(r => r.DeliveryRangeType == "DlvImmediate") }, new { key = "Trong tuần", value = rows.Count(r => r.DeliveryRangeType == "DlvThisWeek") }, new { key = "Tuần tới", value = rows.Count(r => r.DeliveryRangeType == "DlvNextWeek") } }, pivot });
        }).RequireAuthorization();


        app.MapGet("/api/bank/rbac-note", () => Results.Ok(new { note = BankRbacFilterNote })).RequireAuthorization();


        app.MapGet("/api/bankgrts/rbac", () => Results.Ok(new
        {
            roles = new[] {
                new { guaranteeType = "0", name = "Ngân hàng GIÁM SÁT", filterColumn = "BankCodeMonitor", param = "bankAbilityPattern" },
                new { guaranteeType = "1", name = "Ngân hàng PHÁT HÀNH", filterColumn = "BankBUCode", param = "buAbilityPattern" } },
            note = "Nguồn RẼ NHÁNH tầng lọc theo vai trò ngân hàng (TERP.BizBank/Report.cs:703-713); pattern rỗng = xem tất cả (nội bộ HTC).",
        })).RequireAuthorization();

        app.MapGet("/api/bankgrts/statuses", () => Results.Ok(new
        {
            guaranteeTypes = new[] { "BL", "LCTC", "LCUP", "EPLC" }.Select(c => new { GuaranteeType = c, GuaranteeTypeName = GuaranteeTypeName(c) }),
            statuses = new[] {
                new { code = "P", name = "Chờ duyệt" },
                new { code = "A", name = "Đã duyệt" },
                new { code = "R", name = "Bị từ chối" } },
            warningPeriod = BankGrtWarningPeriod,
            note = "Duyệt yêu cầu Term và TermActual đều >= WarningPeriod; TermWarning = TermActual - WarningPeriod.",
        })).RequireAuthorization();


        app.MapGet("/api/bankgrts", async (AppDbContext db, ITenantContext t, string? dealer, string? bank, string? grtNo, string? status, string? type, string? settled,
            string? bankAbilityPattern, string? buAbilityPattern) =>
        {
            var q = db.BankGuarantees.Where(g => g.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(g => g.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(bank)) q = q.Where(g => g.BankCode == bank);
            if (!string.IsNullOrWhiteSpace(grtNo)) q = q.Where(g => g.GuaranteeNo.Contains(grtNo!) || g.BankGuaranteeNo.Contains(grtNo!));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(g => g.Status == status);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(g => g.GuaranteeType == type);
            if (!string.IsNullOrWhiteSpace(settled)) q = q.Where(g => g.FlagSettled == settled);
            // 🔴 RBAC của cổng ngân hàng (`TERP.BizBank/Report.cs:703-713`) — **RẼ NHÁNH THEO VAI TRÒ**:
            //   GuaranteeType "0" (NH GIÁM SÁT)  ⇒ lọc `BankCodeMonitor like @strAbilityOfBank`
            //   GuaranteeType "1" (NH PHÁT HÀNH) ⇒ lọc `BankBUCode      like @strAbilityOfUser`
            // Port cũ KHÔNG có tầng lọc này ⇒ một ngân hàng đăng nhập **thấy bảo lãnh của mọi ngân hàng khác**.
            // Truyền pattern rỗng = xem tất cả (người dùng nội bộ HTC).
            if (!string.IsNullOrWhiteSpace(bankAbilityPattern))
            {
                var pm = bankAbilityPattern!.Trim().Replace("%", "");
                q = q.Where(g => g.GuaranteeType != "0" || g.BankCodeMonitor.Contains(pm));
            }
            if (!string.IsNullOrWhiteSpace(buAbilityPattern))
            {
                var pu = buAbilityPattern!.Trim().Replace("%", "");
                q = q.Where(g => g.GuaranteeType != "1" || (g.BankBUCode != null && g.BankBUCode.Contains(pu)));
            }
            var items = await q.OrderByDescending(g => g.Id).Take(500).Select(g => new
            {
                g.GuaranteeNo, g.DealerCode, g.BankCode, g.BankGuaranteeNo, g.GuaranteeType, // biểu thức CASE (EF không dịch được local function) — cùng bảng mã với GuaranteeTypeName()
                GuaranteeTypeName = g.GuaranteeType == "BL" ? "Bảo lãnh" : g.GuaranteeType == "LCTC" ? "LC trả chậm" : g.GuaranteeType == "LCUP" ? "LC Upas" : g.GuaranteeType == "EPLC" ? "EPLC" : g.GuaranteeType, g.Term, g.DateOpen, g.DateExpired, g.DateEnd, g.DateRecieveGrtRoot, g.TotalAmount, g.Status, g.FlagSettled, g.CreatedAt,
                g.CreatedDate, g.CreatedBy,   // #Round124 §12: TblGuarantee.CreatedDate/CreatedBy
                g.ApprovedAt,
                g.DiscountPmtDate, g.DiscountPmtValue, g.Fee,
                g.DateEnd_Discount, g.LogLUDateTime, g.LogLUBy,   // #342
                cars = db.BankGuaranteeDtls.Count(c => c.OrgId == t.OrgId && c.GuaranteeId == g.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== #5830 TÌM BẢO LÃNH MỨC CHI TIẾT (theo xe) — `FrmMngGrtDetail` (2021.1.TCMotor) =====
        // Trace: menu sống `FrmMain.cs:1818` → `btnSearch_Click` → `salesSv.Pmt_GuaranteeDetailGet(...)` (13 tham
        // số bề mặt client) → `SalesService.cs:6966` xây CHUỖI ĐIỀU KIỆN rồi gọi `_dbService.PaymentGuaranteeGet`
        // (bản dịch vụ chỉ CÓ Ở CÂY TCMotor — `TERP.WSHTC.64/WSHTC.asmx.cs:8433` → biz
        // `TERP.BizHTC/BizHTC.Payment.cs:1176`, hàm "BuildWhere" khổng lồ ~45 tham số 7 bảng, CHỈ một overload).
        // `/api/bankgrts` (phía trên) trả HEADER (đếm `cars`), còn màn này cần DÒNG CHI TIẾT THEO XE — khác mức
        // dữ liệu, không phải chỉ thiếu filter.
        // Bảy tham số THỰC SỰ được client truyền (phần còn lại trong ~45 tham số luôn truyền rỗng, bỏ qua, không
        // bịa thêm filter nguồn không hề dùng ở màn này):
        //   `grtNo/dealerCode/bankCode/grtBankNo` → `Pmt_Guarantee` (header); `status` LUÔN hardcode **"A"**
        //   (nguồn comment dòng gán động, chỉ còn gán cứng — màn này CHỈ xem bảo lãnh đã duyệt);
        //   `dateFrom/dateTo` → khoảng `Pmt_Guarantee.CreatedDate`; `grtType` → `Pmt_Guarantee.GuaranteeType`;
        //   `tatToan` (0=tất cả · 1=đã tất toán · 2=chưa) → `Pmt_Guarantee.DateEnd` is/is not null;
        //   `carId`/`vin` → **`Car_Car.CarID`/`Car_Car.VIN`** (KHÔNG phải cột trên `Pmt_GuaranteeDetail` — tham số
        //   `strPMGDCarIdConditionList` của detail luôn truyền rỗng, dễ nhầm);
        //   `soCode` → `Ord_SalesOrder.SOCode` (qua VIN → `CarVinMaster.SOCode`);
        //   `actRecordNo` → `Pmt_Payment.AccountingRecordNo` (qua `Pmt_PaymentDetail.GuaranteeNo` rồi `PaymentNo`).
        app.MapGet("/api/bankgrts/detail-search", async (AppDbContext db, ITenantContext t,
            string? grtNo, string? dealerCode, string? bankCode, string? grtBankNo, string? soCode,
            string? actRecordNo, DateTime? dateFrom, DateTime? dateTo, string? carId, string? vin,
            int tatToan, string? grtType) =>
        {
            var gq = db.BankGuarantees.Where(g => g.OrgId == t.OrgId && g.Status == "A");
            if (!string.IsNullOrWhiteSpace(grtNo)) gq = gq.Where(g => g.GuaranteeNo.Contains(grtNo.Trim()));
            if (!string.IsNullOrWhiteSpace(dealerCode)) gq = gq.Where(g => g.DealerCode == dealerCode.Trim());
            if (!string.IsNullOrWhiteSpace(bankCode)) gq = gq.Where(g => g.BankCode.Contains(bankCode.Trim()));
            if (!string.IsNullOrWhiteSpace(grtBankNo)) gq = gq.Where(g => g.BankGuaranteeNo.Contains(grtBankNo.Trim()));
            if (!string.IsNullOrWhiteSpace(grtType)) gq = gq.Where(g => g.GuaranteeType == grtType.Trim());
            if (dateFrom.HasValue) gq = gq.Where(g => g.CreatedAt >= dateFrom.Value);
            if (dateTo.HasValue) gq = gq.Where(g => g.CreatedAt <= dateTo.Value);
            if (tatToan == 1) gq = gq.Where(g => g.DateEnd != null);
            else if (tatToan == 2) gq = gq.Where(g => g.DateEnd == null);
            var headers = await gq.AsNoTracking().ToListAsync();
            var headerByNo = headers.ToDictionary(g => g.GuaranteeNo);
            var headerIds = headers.Select(g => g.Id).ToList();

            var dtls = await db.BankGuaranteeDtls.Where(d => d.OrgId == t.OrgId && headerIds.Contains(d.GuaranteeId)).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(vin))
            { var k = vin.Trim().ToUpperInvariant(); dtls = dtls.Where(d => d.VIN.ToUpperInvariant().Contains(k)).ToList(); }

            var vins = dtls.Select(d => d.VIN).Distinct().ToList();
            var cars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).AsNoTracking().ToListAsync())
                .ToDictionary(c => c.VIN);
            if (!string.IsNullOrWhiteSpace(carId))
            {
                var k = carId.Trim().ToUpperInvariant();
                dtls = dtls.Where(d => cars.TryGetValue(d.VIN, out var cc) && (cc.CarId ?? "").ToUpperInvariant().Contains(k)).ToList();
            }
            if (!string.IsNullOrWhiteSpace(soCode))
            {
                var k = soCode.Trim().ToUpperInvariant();
                dtls = dtls.Where(d => cars.TryGetValue(d.VIN, out var cc) && (cc.SOCode ?? "").ToUpperInvariant().Contains(k)).ToList();
            }

            if (!string.IsNullOrWhiteSpace(actRecordNo))
            {
                var k = actRecordNo.Trim().ToUpperInvariant();
                var grtNosWithRecord = (from pd in db.PmtPaymentDetails.Where(x => x.OrgId == t.OrgId && x.GuaranteeNo != null)
                                         join p in db.PmtPayments.Where(x => x.OrgId == t.OrgId && x.AccountingRecordNo != null)
                                            on pd.PaymentNo equals p.PaymentNo
                                         where p.AccountingRecordNo!.ToUpper().Contains(k)
                                         select pd.GuaranteeNo!).Distinct().ToList();
                var set = grtNosWithRecord.ToHashSet();
                dtls = dtls.Where(d => headerByNo.TryGetValue(
                    headers.First(h => h.Id == d.GuaranteeId).GuaranteeNo, out _) &&
                    set.Contains(headers.First(h => h.Id == d.GuaranteeId).GuaranteeNo)).ToList();
            }

            var items = dtls.OrderByDescending(d => d.Id).Take(500).Select(d =>
            {
                var g = headers.First(h => h.Id == d.GuaranteeId);
                cars.TryGetValue(d.VIN, out var cc);
                return new
                {
                    g.GuaranteeNo, g.DealerCode, g.BankCode, g.BankGuaranteeNo, g.GuaranteeType, g.Term, g.TermActual,
                    PGDateOpen = g.DateOpen, PGDateExpired = g.DateExpired, PGDDateEnd = g.DateEnd, g.DateEnd_Discount, g.DiscountPmtValue, g.DiscountPmtDate,
                    g.BankCodeMonitor, g.CreatedAt,
                    d.VIN, CarId = cc?.CarId, SOCode = cc?.SOCode, ModelCode = cc?.ModelCode, ColorCode = cc?.ColorCode,
                    d.GrtValue, d.GrtPercent, d.DiscountValue, d.DiscountPercent, d.DateStart, d.DateWarning, DtlDateExpired = d.DateExpired,
                    d.GuaranteeDetailStatus,
                };
            }).ToList();
            return Results.Ok(new { count = items.Count, items,
                realFiltersNote = "7 tham số thật dùng ở màn này: grtNo/dealerCode/bankCode/grtBankNo (header), " +
                    "status luôn 'A', dateFrom/to (CreatedDate), grtType, tatToan (DateEnd is/isnot null), " +
                    "carId/vin (Car_Car, KHÔNG phải Pmt_GuaranteeDetail), soCode (Ord_SalesOrder qua VIN), " +
                    "actRecordNo (Pmt_Payment.AccountingRecordNo qua Pmt_PaymentDetail.GuaranteeNo)." });
        }).RequireAuthorization();


        app.MapPost("/api/bankgrts", async (BankGrtDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "PaymentGuaranteeCreate_InvalidDetailDealerCode", message = "Chưa chọn đại lý." });
            if (string.IsNullOrWhiteSpace(dto.BankCode)) return Results.BadRequest(new { error = "PaymentGuaranteeCreate_InvalidBankCode", message = "Chưa chọn ngân hàng bảo lãnh." });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "PaymentGuaranteeCreate_TableDetailBeBlank", message = "Chưa có chi tiết xe bảo lãnh." });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "PaymentGuaranteeCreate_DuplicateKeyDetail", vin = dupe.Key, message = $"VIN {dupe.Key} bị trùng!" });
            // 🔴 #186 SỬA BUG DỮ LIỆU: `GuaranteeType` KHÔNG phải cờ 0/1 mà là **loại bảo lãnh**
            //    (`TConst.GuaranteeType`, Const.Main.cs:1139): **"BL"** bảo lãnh · **"LCTC"** LC trả chậm
            //    · **"LCUP"** LC Upas · **"EPLC"**. Port cũ ép `dto.GuaranteeType == "1" ? "1" : "0"`
            //    ⇒ MỌI loại bảo lãnh đều thành "0"/"1" và guard ở #161 (`grtType == "BL"` ⇒ BANKBL,
            //    `LCTC`/`LCUP` ⇒ BANKLC) **KHÔNG BAO GIỜ khớp** — bug câm LIÊN CỤM.
            var gtIn = (dto.GuaranteeType ?? "").Trim().ToUpperInvariant();
            if (gtIn is not ("BL" or "LCTC" or "LCUP" or "EPLC"))
                return Results.BadRequest(new { error = "PaymentGuaranteeCreate_InvalidGuaranteeType", message = "Loại bảo lãnh phải là BL | LCTC | LCUP | EPLC." });
            var gtype = gtIn;
            // 🔴 `LCUP` BẮT BUỘC có số ngày trả chậm >= 0 (`_InvalidNumberOfDaysDeferredPayment`).
            if (gtype == "LCUP" && (dto.NumberOfDaysDeferredPayment is null || dto.NumberOfDaysDeferredPayment < 0))
                return Results.BadRequest(new { error = "PaymentGuaranteeCreate_InvalidNumberOfDaysDeferredPayment", message = "Bảo lãnh LC Upas (LCUP) phải có số ngày trả chậm >= 0." });
            var no = "BLNH" + DateTime.Now.ToString("yyMMddHHmmss");
            var nowB = DateTime.Now;
            var g2 = new BankGuarantee
            {
                OrgId = t.OrgId, GuaranteeNo = no, DealerCode = dto.DealerCode.Trim(), BankCode = dto.BankCode.Trim(),
                NumberOfDaysDeferredPayment = dto.NumberOfDaysDeferredPayment,
                BankGuaranteeNo = dto.BankGuaranteeNo ?? "", GuaranteeType = gtype, Term = dto.Term,
                BankCodeMonitor = dto.BankCodeMonitor ?? "", BankBUCode = dto.BankBUCode,
                DateOpen = dto.DateOpen, DateExpired = dto.DateExpired, DateEnd = dto.DateEnd, Remark = dto.Remark ?? "",
                TypeFee = dto.TypeFee, NumberOfGuaranteeExt = dto.NumberOfGuaranteeExt,
                CreatedDate = dto.CreatedDate ?? nowB, CreatedBy = dto.CreatedBy ?? "system",   // #Round124 §12
                LogLUDateTime = nowB, LogLUBy = "system",
                // Nguồn tạo ở "P" (TConst.Stage.Pending) — BizHTC.zTemp.cs:14542.
                Status = "P", FlagSettled = "0", TotalAmount = cars.Sum(c => c.GrtValue)
            };
            db.BankGuarantees.Add(g2); await db.SaveChangesAsync();
            foreach (var c in cars)
                // #318 GuaranteeValueOrg = GuaranteeValue lúc tạo (PaymentGuaranteeCreate_New20230306, TCFIntergration.cs:527).
                db.BankGuaranteeDtls.Add(new BankGuaranteeDtl { OrgId = t.OrgId, GuaranteeId = g2.Id, VIN = c.VIN.Trim().ToUpperInvariant(), CarId = c.CarId?.Trim(), GrtValue = c.GrtValue, GrtValueOrg = c.GrtValue, GrtPercent = c.GrtPercent, DiscountValue = c.DiscountValue, DiscountPercent = c.DiscountPercent, DateStart = c.DateStart, DateWarning = c.DateWarning, DateExpired = c.DateExpired,
                    GuaranteeDetailStatus = "P", TotalCompletedDate = c.TotalCompletedDate, DiscountDays = c.DiscountDays,
                    DateRecieveGrtRoot = c.DateRecieveGrtRoot, OSODGrtEndDate = c.OSODGrtEndDate, SOCode = c.SOCode, DlrCtrNo = c.DlrCtrNo,
                    NumberOfDaysDeferredPayment = c.NumberOfDaysDeferredPayment, FlagDealerContractDMS40 = c.FlagDealerContractDMS40,
                    GrtClaimExtType = c.GrtClaimExtType, GrtDateExpired = c.GrtDateExpired, GrtDateStart = c.GrtDateStart,
                    GrtDateEnd = c.GrtDateEnd, VHHTCInvoiceDate = c.VHHTCInvoiceDate,
                    DateStartUpdateDTime = c.DateStartUpdateDTime, DCPType = c.DCPType, DCPTypeName = c.DCPTypeName,
                    CreatedDate = c.CreatedDate ?? nowB, CreatedBy = c.CreatedBy ?? "system" });   // #Round124 §12
            await db.SaveChangesAsync();
            return Results.Ok(new { g2.GuaranteeNo, cars = cars.Count, totalAmount = g2.TotalAmount, g2.TypeFee, g2.NumberOfGuaranteeExt, g2.CreatedDate, g2.CreatedBy });
        }).RequireAuthorization();


        app.MapGet("/api/bankgrts/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.BankGuarantees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GuaranteeNo == no);
            if (g is null) return Results.NotFound(new { error = "CommonAppData_PaymentGuaranteeNotFound", no });
            var cars = await db.BankGuaranteeDtls.Where(c => c.OrgId == t.OrgId && c.GuaranteeId == g.Id)
                .Select(c => new { c.VIN, c.GrtValue, c.GrtValueOrg, c.GrtPercent, c.DiscountValue, c.DiscountPercent, c.DateStart, c.DateWarning, c.DateExpired, c.GuaranteeDetailStatus, c.DateEnd, c.DeferredPaymentDays, c.FlagDtlDiscount, c.CarId, c.RemarkCancel, c.CancelDTime, c.CancelBy, c.TotalCompletedDate, c.DiscountDays, c.DateRecieveGrtRoot, c.OSODGrtEndDate, c.SOCode, c.DlrCtrNo, c.NumberOfDaysDeferredPayment, c.FlagDealerContractDMS40, c.GrtClaimExtType, c.GrtDateExpired, c.GrtDateStart, c.GrtDateEnd, c.VHHTCInvoiceDate, c.DateStartUpdateDTime, c.DCPType, c.DCPTypeName, c.CreatedDate, c.CreatedBy }).ToListAsync();   // #Round124 §12
            return Results.Ok(new { g.GuaranteeNo, g.DealerCode, g.BankCode, g.BankGuaranteeNo, g.GuaranteeType, g.Term, g.TermActual, g.TermWarning, g.DateOpen, g.DateExpired, g.DateEnd, g.DateRecieveGrtRoot,
                g.Status, g.FlagSettled, g.TotalAmount, g.Fee, g.DiscountPmtValue, g.DiscountPmtDate, g.Remark, g.RemarkReject, g.CreatedAt, g.CreatedDate, g.CreatedBy, g.ApprovedAt, g.ApprovedBy, g.SettledAt, g.CancelDate, g.CancelBy, g.TypeFee, g.NumberOfGuaranteeExt,   // #1371 §12 + #30084, §12 TotalCompletedDate, DiscountDays, TypeFee, NumberOfGuaranteeExt, #Round124 §12
                count = cars.Count, cars });
        }).RequireAuthorization();


        // Sửa bảo lãnh — cập nhật ngày hết hạn + ngày kết thúc theo VIN (port 1:1 FrmEditGrtExpiredDate, TCMotor/Sales/Payment).
        app.MapPost("/api/bankgrts/{no}/edit-expiry", async (string no, GrtExpiryEditDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.BankGuarantees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GuaranteeNo == no);
            if (g is null) return Results.NotFound(new { error = "CommonAppData_PaymentGuaranteeNotFound", no });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.VIN)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "PaymentGuaranteeCreate_TableDetailBeBlank", message = "Không có xe thay đổi." });
            foreach (var l in lines)
                if (l.DateExpired.HasValue && l.DateEnd.HasValue && l.DateEnd < l.DateExpired)
                    return Results.BadRequest(new { error = "PaymentGuaranteeDetailUpdate_InvalidDateParams", message = $"VIN {l.VIN}: ngày kết thúc phải >= ngày hết hạn." });
            var cars = await db.BankGuaranteeDtls.Where(c => c.OrgId == t.OrgId && c.GuaranteeId == g.Id).ToListAsync();
            var byVin = cars.ToDictionary(c => c.VIN.ToUpperInvariant(), c => c);
            int updated = 0; var notFound = new List<string>();
            foreach (var l in lines)
            {
                var key = l.VIN!.Trim().ToUpperInvariant();
                if (!byVin.TryGetValue(key, out var c)) { notFound.Add(l.VIN!.Trim()); continue; }
                if (l.DateExpired.HasValue) c.DateExpired = l.DateExpired;
                if (l.DateEnd.HasValue) c.DateEnd = l.DateEnd;
                updated++;
            }
            await db.SaveChangesAsync();
            // #352 hiệu ứng phụ nguồn (lối vào theo GuaranteeNo): myPmt_Guarantee_Upd_DateEnd_01 + _DateEnd_Discount — có ở
            //   PaymentGuaranteeApprove_*_20210111 (Biz.HTC.WH.My.cs:10861/11319), PaymentGuaranteeDetailUpdate_New20191225 (TCF :1936),
            //   Pmt_GuaranteeDetail_UpdateDateExpired_Cal/_20210111 (TCF :2405/:3399), PaymentGuaranteeDetailCancel_New20230306 (WH :42505).
            await GrtDiscount.UpdDateEnd01(db, t.OrgId, new[] { no }, user.Identity?.Name ?? "system");
            await GrtDiscount.UpdDateEndDiscount(db, t.OrgId, new[] { no }, user.Identity?.Name ?? "system");
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // Cập nhật giá trị bảo lãnh theo VIN (port 1:1 FrmEditGrtValue, 2010.HTC).
        app.MapPost("/api/bankgrts/{no}/edit-value", async (string no, GrtValueEditDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.BankGuarantees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GuaranteeNo == no);
            if (g is null) return Results.NotFound(new { error = "CommonAppData_PaymentGuaranteeNotFound", no });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.VIN)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "PaymentGuaranteeCreate_TableDetailBeBlank", message = "Không có xe thay đổi." });
            if (lines.Any(l => l.GrtValue < 0)) return Results.BadRequest(new { error = "PaymentGuaranteeDetailUpdate_InvalidGrtValNew", message = "Giá trị bảo lãnh không được âm." });
            var cars = await db.BankGuaranteeDtls.Where(c => c.OrgId == t.OrgId && c.GuaranteeId == g.Id).ToListAsync();
            var byVin = cars.ToDictionary(c => c.VIN.ToUpperInvariant(), c => c);
            int updated = 0; var notFound = new List<string>();
            foreach (var l in lines)
            {
                var key = l.VIN!.Trim().ToUpperInvariant();
                if (!byVin.TryGetValue(key, out var c)) { notFound.Add(l.VIN!.Trim()); continue; }
                // #318 sửa giá trị KHÔNG đụng GrtValueOrg (giá trị gốc) — PaymentGuaranteeDetailUpdateMulti_GuaranteeValue chỉ ghi GuaranteeValue.
                c.GrtValue = l.GrtValue; updated++;
            }
            // cập nhật lại tổng giá trị bảo lãnh trên header
            g.TotalAmount = cars.Sum(c => c.GrtValue);
            await db.SaveChangesAsync();
            // #352 hiệu ứng phụ nguồn (lối vào theo GuaranteeNo): myPmt_Guarantee_Upd_DateEnd_01 + _DateEnd_Discount — có ở
            //   PaymentGuaranteeApprove_*_20210111 (Biz.HTC.WH.My.cs:10861/11319), PaymentGuaranteeDetailUpdate_New20191225 (TCF :1936),
            //   Pmt_GuaranteeDetail_UpdateDateExpired_Cal/_20210111 (TCF :2405/:3399), PaymentGuaranteeDetailCancel_New20230306 (WH :42505).
            await GrtDiscount.UpdDateEnd01(db, t.OrgId, new[] { g.GuaranteeNo }, user.Identity?.Name ?? "system");
            await GrtDiscount.UpdDateEndDiscount(db, t.OrgId, new[] { g.GuaranteeNo }, user.Identity?.Name ?? "system");
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, totalAmount = g.TotalAmount, notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // Sửa bảo lãnh: ngày hiệu lực + giá trị + cờ chiết khấu theo VIN (port 1:1 FrmEditGrt, 2010.HTC) — khớp btnApply_Click gốc (chỉ dòng EDIT status mới gửi).
        app.MapPost("/api/bankgrts/{no}/edit-start", async (string no, GrtStartEditDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.BankGuarantees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GuaranteeNo == no);
            if (g is null) return Results.NotFound(new { error = "CommonAppData_PaymentGuaranteeNotFound", no });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.VIN)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "PaymentGuaranteeCreate_TableDetailBeBlank", message = "Không có dữ liệu được thay đổi." });
            var cars = await db.BankGuaranteeDtls.Where(c => c.OrgId == t.OrgId && c.GuaranteeId == g.Id).ToListAsync();
            var byVin = cars.ToDictionary(c => c.VIN.ToUpperInvariant(), c => c);
            int updated = 0; var notFound = new List<string>();
            foreach (var l in lines)
            {
                var key = l.VIN!.Trim().ToUpperInvariant();
                if (!byVin.TryGetValue(key, out var c)) { notFound.Add(l.VIN!.Trim()); continue; }
                if (l.DateStart.HasValue) c.DateStart = l.DateStart;
                if (l.DateExpired.HasValue) c.DateExpired = l.DateExpired;
                if (l.GrtValue.HasValue) c.GrtValue = l.GrtValue.Value;
                c.FlagDtlDiscount = l.FlagDtlDiscount;
                updated++;
            }
            if (lines.Any(l => l.GrtValue.HasValue)) g.TotalAmount = cars.Sum(c => c.GrtValue);
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // Cập nhật số ngày trả chậm (TCLC) theo VIN (port 1:1 FrmEditGrtSoNgayTCLC, 2010.HTC).
        app.MapPost("/api/bankgrts/{no}/edit-deferred", async (string no, GrtDeferredEditDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.BankGuarantees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GuaranteeNo == no);
            if (g is null) return Results.NotFound(new { error = "CommonAppData_PaymentGuaranteeNotFound", no });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.VIN)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "PaymentGuaranteeCreate_TableDetailBeBlank", message = "Không có xe thay đổi." });
            if (lines.Any(l => l.DeferredPaymentDays < 0)) return Results.BadRequest(new { error = "Pmt_Guarantee_UpdateNumberOfDaysDeferredPayment_InvalidNumberOfDaysDeferredPayment", message = "Số ngày trả chậm không được âm." });
            var cars = await db.BankGuaranteeDtls.Where(c => c.OrgId == t.OrgId && c.GuaranteeId == g.Id).ToListAsync();
            var byVin = cars.ToDictionary(c => c.VIN.ToUpperInvariant(), c => c);
            int updated = 0; var notFound = new List<string>();
            foreach (var l in lines)
            {
                var key = l.VIN!.Trim().ToUpperInvariant();
                if (!byVin.TryGetValue(key, out var c)) { notFound.Add(l.VIN!.Trim()); continue; }
                c.DeferredPaymentDays = l.DeferredPaymentDays; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // Cập nhật hàng loạt "Ngày nhận LC/BL gốc" theo số bảo lãnh NH (port 1:1 FrmEditDateRecieveGrtRoot/FrmUpdateGrtDate, 2010.HTC/Sales/Payment).
        // Khớp gốc: khóa theo BankGuaranteeNo (không phải VIN) — 1 dòng lưới = 1 bảo lãnh; cảnh báo (không chặn) nếu BankGuaranteeNo trùng nhiều bản ghi, áp dụng cho tất cả bản trùng.
        app.MapPost("/api/bankgrts/date-recieve-root", async (GrtDateRecieveRootDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.BankGuaranteeNo)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu được thay đổi." });
            if (rows.Any(r => r.DateRecieveGrtRoot is null)) return Results.BadRequest(new { error = "Ngày nhận LC/BL gốc không được trống!" });
            int updated = 0; var notFound = new List<string>();
            foreach (var r in rows)
            {
                var no = r.BankGuaranteeNo!.Trim();
                var matches = await db.BankGuarantees.Where(g => g.OrgId == t.OrgId && g.BankGuaranteeNo == no).ToListAsync();
                if (matches.Count == 0) { notFound.Add(no); continue; }
                foreach (var g in matches) { g.DateRecieveGrtRoot = r.DateRecieveGrtRoot; updated++; }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // #316 Cập nhật bảo lãnh — PaymentGuaranteeUpdate_New20221212 (Biz.HTC.WH.cs, LIVE WSHTC.64:9171) ← FrmMngGrt.UpdateGrtWorker:2120.
        // Guard: bảo lãnh phải tồn tại + đã duyệt "A" (myPayment_CheckGuarantee); ngày & giá trị CK thực trả đi CẶP
        // (InvalidDiscountPmtDate / InvalidDiscountPmtValue). Ghi: BankGuaranteeNo, DateExpired, DiscountPmtDate/Value, DateRecieveGrtRoot, Fee.
        // #317 mở BLOCKED #316: guard Invalid_Req_PaymentDiscount (có cả ngày + giá trị CK ⇒ BẮT BUỘC có dòng ĐNCK 'A2' thuộc ĐNCK 'S'
        //    cùng GuaranteeNo, xe còn trong BL — GuaranteeDetailStatus ∉ {R,C}) + hậu xử lý "mọi BL trong ĐNCK đã nhập CK ⇒ ĐNCK → 'F'".
        //    ⚠️ Phần GỬI EMAIL (DMS40_Email_BatchSendEmail) chưa port — Mini chưa có hạ tầng email batch.
        app.MapPost("/api/bankgrts/{no}/update", async (string no, GrtUpdateDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.BankGuarantees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GuaranteeNo == no);
            if (g is null) return Results.NotFound(new { error = "CommonAppData_PaymentGuaranteeNotFound", no });
            if (g.Status != "A") return Results.BadRequest(new { error = "CommonAppData_PaymentGuaranteeStatusNotMatched", status = g.Status, message = $"Chỉ cập nhật bảo lãnh đã duyệt (đang: {g.Status})." });
            var hasVal = dto.DiscountPmtValue is not null; var hasDate = dto.DiscountPmtDate is not null;
            if (hasVal && !hasDate) return Results.BadRequest(new { error = "PaymentGuaranteeUpdate_InvalidDiscountPmtDate", message = "Có giá trị chiết khấu thực trả nhưng thiếu ngày." });
            if (!hasVal && hasDate) return Results.BadRequest(new { error = "PaymentGuaranteeUpdate_InvalidDiscountPmtValue", message = "Có ngày chiết khấu thực trả nhưng thiếu giá trị." });
            if (hasVal && hasDate)
            {
                var grtVins = await db.BankGuaranteeDtls.Where(d => d.OrgId == t.OrgId && d.GuaranteeId == g.Id && d.GuaranteeDetailStatus != "R" && d.GuaranteeDetailStatus != "C")
                    .Select(d => d.VIN).ToListAsync();
                var okDnck = await (from l in db.ReqPaymentDiscountLines
                                    join h in db.ReqPaymentDiscounts on l.ReqId equals h.Id
                                    where l.OrgId == t.OrgId && l.GuaranteeNo == no && l.PmtDctDtlStatus == "A2" && h.PmtDctStatus == "S" && grtVins.Contains(l.VIN)
                                    select l.Id).AnyAsync();
                if (!okDnck) return Results.BadRequest(new { error = "PaymentGuaranteeUpdate_Invalid_Req_PaymentDiscount", message = "Bảo lãnh chưa có Đề nghị chiết khấu đã ký.", no });
            }
            // Nguồn ghi đè cả 6 cột theo đúng giá trị gửi lên (rỗng ⇒ NULL).
            g.BankGuaranteeNo = (dto.BankGuaranteeNo ?? "").Trim();
            g.DateExpired = dto.DateExpired;
            g.DiscountPmtDate = dto.DiscountPmtDate?.Date;
            g.DiscountPmtValue = dto.DiscountPmtValue;
            g.DateRecieveGrtRoot = dto.DateRecieveGrtRoot;
            g.Fee = dto.Fee;
            await db.SaveChangesAsync();
            // Hậu xử lý: mỗi ĐNCK 'S' có chứa BL này — nếu MỌI BL trong ĐNCK đều đã có DiscountPmtValue ⇒ PmtDctStatus = 'F'.
            var finished = new List<string>();
            if (hasVal)
            {
                var reqIds = await (from l in db.ReqPaymentDiscountLines join h in db.ReqPaymentDiscounts on l.ReqId equals h.Id
                                    where l.OrgId == t.OrgId && l.GuaranteeNo == no && h.PmtDctStatus == "S" select h.Id).Distinct().ToListAsync();
                foreach (var rid in reqIds)
                {
                    var grtNos = await db.ReqPaymentDiscountLines.Where(l => l.OrgId == t.OrgId && l.ReqId == rid && l.GuaranteeNo != null)
                        .Select(l => l.GuaranteeNo!).Distinct().ToListAsync();
                    var vals = await db.BankGuarantees.Where(x => x.OrgId == t.OrgId && grtNos.Contains(x.GuaranteeNo)).Select(x => x.DiscountPmtValue).ToListAsync();
                    if (vals.Count > 0 && vals.All(v => v != null))
                    {
                        var h = await db.ReqPaymentDiscounts.FirstAsync(x => x.Id == rid);
                        h.PmtDctStatus = "F"; finished.Add(h.PaymentDiscountNo);
                    }
                }
                if (finished.Count > 0) await db.SaveChangesAsync();
            }
            return Results.Ok(new { g.GuaranteeNo, g.BankGuaranteeNo, g.DateExpired, g.DiscountPmtDate, g.DiscountPmtValue, g.DateRecieveGrtRoot, g.Fee, finishedPaymentDiscounts = finished });
        }).RequireAuthorization();


        app.MapPost("/api/bankgrts/{no}/{action}", async (
            string no, string action, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, int? termActualQ, string? remark) =>
        {
            if (action is not ("approve" or "reject" or "settle")) return Results.BadRequest(new { error = "action = approve|reject|settle" });
            no = no.Trim().ToUpperInvariant();
            var g = await db.BankGuarantees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GuaranteeNo == no);
            if (g is null) return Results.NotFound(new { error = "CommonAppData_PaymentGuaranteeNotFound", no });
            if (action is "approve" or "reject")
            {
                if (g.Status != "P") return Results.BadRequest(new { error = "CommonAppData_PaymentGuaranteeStatusNotMatched", status = g.Status, message = $"Bảo lãnh không ở trạng thái chờ duyệt (đang: {g.Status})." });
                if (action == "approve")
                {
                    // Guard của nguồn (Biz.HTC.WH.My.cs:10600-10630): CẢ kỳ hạn đăng ký LẪN kỳ hạn thực tế
                    // phải >= WarningPeriod, mỗi cái một mã lỗi riêng.
                    var termActual = termActualQ ?? g.TermActual;
                    if (g.Term < BankGrtWarningPeriod)
                        return Results.BadRequest(new { error = "PaymentGuaranteeApprove_InvalidTerm", term = g.Term, minTerm = BankGrtWarningPeriod, message = $"Kỳ hạn bảo lãnh phải >= {BankGrtWarningPeriod} (đang: {g.Term})." });
                    if (termActual < BankGrtWarningPeriod)
                        return Results.BadRequest(new { error = "PaymentGuaranteeApprove_InvalidTermActual", termActual, minTerm = BankGrtWarningPeriod, message = $"Kỳ hạn thực tế phải >= {BankGrtWarningPeriod} (đang: {termActual})." });
                    g.Status = "A"; g.ApprovedAt = DateTime.Now;
                    g.TermActual = termActual;
                    // Giá trị DẪN XUẤT của nguồn — không phải nhập tay.
                    g.TermWarning = termActual - BankGrtWarningPeriod;
                }
                else
                {
                    g.Status = "R";
                    if (!string.IsNullOrWhiteSpace(remark)) g.RemarkReject = remark!.Trim();
                }
                g.ApprovedBy = user.Identity?.Name ?? "system";

                // 🔴 Nguồn LAN trạng thái xuống TẤT CẢ dòng chi tiết (Biz.HTC.WH.My.cs:10675-10681).
                var dtls = await db.BankGuaranteeDtls.Where(x => x.OrgId == t.OrgId && x.GuaranteeId == g.Id).ToListAsync();
                foreach (var d in dtls) d.GuaranteeDetailStatus = g.Status;
            }
            else // settle = tất toán
            {
                if (g.Status != "A") return Results.BadRequest(new { error = "CommonAppData_PaymentGuaranteeStatusNotMatched", status = g.Status, message = "Chỉ tất toán bảo lãnh đã duyệt." });
                if (g.FlagSettled == "1") return Results.BadRequest(new { error = "PaymentGuaranteeSettle_AlreadySettled", message = "Bảo lãnh đã tất toán." });
                g.FlagSettled = "1"; g.SettledAt = DateTime.Now;
            }
            await db.SaveChangesAsync();
            if (action is "approve" or "reject")
            {
            // #352 hiệu ứng phụ nguồn (lối vào theo GuaranteeNo): myPmt_Guarantee_Upd_DateEnd_01 + _DateEnd_Discount — có ở
            //   PaymentGuaranteeApprove_*_20210111 (Biz.HTC.WH.My.cs:10861/11319), PaymentGuaranteeDetailUpdate_New20191225 (TCF :1936),
            //   Pmt_GuaranteeDetail_UpdateDateExpired_Cal/_20210111 (TCF :2405/:3399), PaymentGuaranteeDetailCancel_New20230306 (WH :42505).
                await GrtDiscount.UpdDateEnd01(db, t.OrgId, new[] { g.GuaranteeNo }, user.Identity?.Name ?? "system");
                await GrtDiscount.UpdDateEndDiscount(db, t.OrgId, new[] { g.GuaranteeNo }, user.Identity?.Name ?? "system");
                await db.SaveChangesAsync();
            }
            return Results.Ok(new { g.GuaranteeNo, g.Status, g.FlagSettled, g.TermActual, g.TermWarning, g.RemarkReject, g.DateEnd, g.DateEnd_Discount });
        }).RequireAuthorization();


        // #30084 Nợ lớn: Huỷ dòng xe trong bảo lãnh (PaymentGuaranteeDetailCancel_New20230306)
        app.MapPost("/api/bankgrts/{no}/cancel-car", async (
            string no, BankGrtCancelCarDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.RemarkCancel)) return Results.BadRequest(new { error = "PaymentGuaranteeDetailCancel_InvalidRemarkCancel" });
            no = no.Trim().ToUpperInvariant();
            var g = await db.BankGuarantees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GuaranteeNo == no);
            if (g is null) return Results.NotFound(new { error = "CommonAppData_PaymentGuaranteeNotFound", no });

            var vin = dto.Vin?.Trim().ToUpperInvariant();
            var carId = dto.CarId?.Trim();
            var dtl = await db.BankGuaranteeDtls.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.GuaranteeId == g.Id
                && (c.VIN == vin || (carId != null && c.CarId == carId)));
            if (dtl is null) return Results.NotFound(new { error = "CommonAppData_PaymentGuaranteeDetailNotFound", no, vin });

            if (dtl.GuaranteeDetailStatus != "A")
                return Results.BadRequest(new { error = "PaymentGuaranteeDetailCancel_GrtDtlStatusNotApproved" });

            // Guard 1: Yêu cầu hồ sơ xe (DocReqCar)
            var docReqs = await db.DocReqCars.Where(x => x.OrgId == t.OrgId && (x.Vin == dtl.VIN || (dtl.CarId != null && x.Vin == dtl.CarId))).AsNoTracking().ToListAsync();
            if (docReqs.Any(x => x.DRDtlStatus != "C" && x.DRDtlStatus != "R"))
                return Results.BadRequest(new { error = "PaymentGuaranteeDetailCancel_InvalidDRDtlStatus" });

            // Guard 2: Tổng thanh toán cho xe này phải = 0
            var pmtDetails = await (from pd in db.PmtPaymentDetails
                                    join p in db.PmtPayments on pd.PaymentNo equals p.PaymentNo
                                    where pd.OrgId == t.OrgId && p.OrgId == t.OrgId
                                       && pd.GuaranteeNo == g.GuaranteeNo
                                       && (pd.CarId == dtl.VIN || (dtl.CarId != null && pd.CarId == dtl.CarId))
                                       && (p.PaymentStatus == "P" || p.PaymentStatus == "A" || p.PaymentStatus == "F")
                                    select pd.Amount).ToListAsync();
            decimal sumPmt = pmtDetails.Sum(a => a ?? 0m);
            if (sumPmt > 0)
                return Results.BadRequest(new { error = "PaymentGuaranteeDetailCancel_AccumulatePaymentNotZero" });

            // Update detail
            dtl.GuaranteeDetailStatus = "C";
            dtl.RemarkCancel = dto.RemarkCancel.Trim();
            dtl.CancelDTime = DateTime.Now;
            dtl.CancelBy = user.Identity?.Name ?? "system";
            dtl.GrtValue = 0; // Trả lại hạn mức (BizHTC.WH.cs:40003 myPmt_GuaranteeDetail_Upd_GuaranteeValue)

            // Cascade update header (myPmt_Guarantee_Upd_GrtStatus01_New20181119)
            var allDtls = await db.BankGuaranteeDtls.Where(c => c.OrgId == t.OrgId && c.GuaranteeId == g.Id).ToListAsync();
            var activeStatuses = new[] { "P", "A", "A1", "A2", "F" };
            if (!allDtls.Any(d => activeStatuses.Contains(d.GuaranteeDetailStatus)))
            {
                g.Status = "C";
                g.CancelDate = DateTime.Now;
                g.CancelBy = user.Identity?.Name ?? "system";
            }
            // Update TotalAmount
            g.TotalAmount = allDtls.Sum(d => d.GrtValue);

            await db.SaveChangesAsync();

            // Hiệu ứng phụ: tính lại ngày kết thúc
            await GrtDiscount.UpdDateEnd01(db, t.OrgId, new[] { g.GuaranteeNo }, user.Identity?.Name ?? "system");
            await GrtDiscount.UpdDateEndDiscount(db, t.OrgId, new[] { g.GuaranteeNo }, user.Identity?.Name ?? "system");

            await db.SaveChangesAsync();

            return Results.Ok(new {
                g.GuaranteeNo, g.Status, g.TotalAmount, g.CancelDate,
                dtl.VIN, dtl.GuaranteeDetailStatus, dtl.RemarkCancel, dtl.CancelDTime
            });
        }).RequireAuthorization();


        // ===== Lệnh xuất xe - NH xác nhận nhận xe (BankDeliveryOrder — port 1:1 FrmBankDO, cụm Bank) =====
        app.MapGet("/api/bankdos", async (AppDbContext db, ITenantContext t, string? dealer, string? doNo, string? status,
            string? bankAbilityPattern, string? buAbilityPattern) =>
        {
            var q = db.BankDeliveryOrders.Where(d => d.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(d => d.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(doNo)) q = q.Where(d => d.DONo.Contains(doNo!) || d.SOCode.Contains(doNo!));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(d => d.Status == status);
            // 🔴 RBAC cổng ngân hàng — RẼ NHÁNH THEO VAI TRÒ (TERP.BizBank/Report.cs:282-294).
            // Port cũ KHÔNG có tầng lọc ⇒ ngân hàng đăng nhập thấy DO của mọi ngân hàng khác.
            if (!string.IsNullOrWhiteSpace(bankAbilityPattern))
            { var pm = bankAbilityPattern!.Trim().Replace("%", ""); q = q.Where(d => d.GuaranteeType != "0" || d.BankCodeMonitor.Contains(pm)); }
            if (!string.IsNullOrWhiteSpace(buAbilityPattern))
            { var pu = buAbilityPattern!.Trim().Replace("%", ""); q = q.Where(d => d.GuaranteeType != "1" || (d.BankBUCode != null && d.BankBUCode.Contains(pu))); }
            var items = await q.OrderByDescending(d => d.Id).Take(500).Select(d => new
            {
                d.DONo, d.DealerCode, d.SOCode, d.Status, d.CreatedAt, d.ConfirmedAt,
                d.BankCode, d.BankCodeMonitor, d.BankBUCode, d.GuaranteeType,
                d.DealerName, d.DeliveryAddress, d.ApprovedDate, d.ApprovedBy, d.CreatedBy,   // #Round119 §12
                cars = db.BankDoCars.Count(c => c.OrgId == t.OrgId && c.DeliveryOrderId == d.Id),
                confirmed = db.BankDoCars.Count(c => c.OrgId == t.OrgId && c.DeliveryOrderId == d.Id && c.ConfirmStatus == "1")
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/bankdos", async (BankDoDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "CarDeliveryOrderCreate_InvalidDealerCode" });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "CarDeliveryOrderCreate_TableDetailBeBlank" });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "CarDeliveryOrderCreate_DuplicateKeyDetail", key = dupe.Key });
            var no = "DO" + DateTime.Now.ToString("yyMMddHHmmss");
            var d2 = new BankDeliveryOrder { OrgId = t.OrgId, DONo = no, BankCode = dto.BankCode ?? "", BankCodeMonitor = dto.BankCodeMonitor ?? "", BankBUCode = dto.BankBUCode, GuaranteeType = (dto.GuaranteeType ?? "").Trim().ToUpperInvariant(), DealerCode = dto.DealerCode.Trim(), SOCode = dto.SOCode ?? "", Status = "Open",
                DealerName = dto.DealerName, DeliveryAddress = dto.DeliveryAddress, ApprovedDate = dto.ApprovedDate, ApprovedBy = dto.ApprovedBy, CreatedBy = dto.CreatedBy };
            db.BankDeliveryOrders.Add(d2); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.BankDoCars.Add(new BankDoCar { OrgId = t.OrgId, DeliveryOrderId = d2.Id, VIN = c.VIN.Trim().ToUpperInvariant(), CarId = c.CarId ?? "", BankGrtNo = c.BankGrtNo ?? "", SpecCode = c.SpecCode ?? "", ColorCode = c.ColorCode ?? "", DeliveryExpectedDate = c.DeliveryExpectedDate, DeliveryOutDate = c.DeliveryOutDate, ConfirmStatus = "0",
                    StorageCode = c.StorageCode, DeliveryStartDate = c.DeliveryStartDate, DeliveryEndDate = c.DeliveryEndDate, DeliveryRemark = c.DeliveryRemark, ConfirmBy = c.ConfirmBy, DlrCtrNo = c.DlrCtrNo });
            await db.SaveChangesAsync();
            return Results.Ok(new { d2.DONo, cars = cars.Count, d2.DealerName, d2.DeliveryAddress, d2.ApprovedDate, d2.ApprovedBy, d2.CreatedBy });
        }).RequireAuthorization();


        app.MapGet("/api/bankdos/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var d = await db.BankDeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DONo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderNotFound", no });
            var cars = await db.BankDoCars.Where(c => c.OrgId == t.OrgId && c.DeliveryOrderId == d.Id)
                .Select(c => new { c.VIN, c.CarId, c.BankGrtNo, c.SpecCode, c.ColorCode, c.DeliveryExpectedDate, c.DeliveryOutDate, c.ConfirmStatus, c.ConfirmRemark, c.ConfirmedAt,
                    c.StorageCode, c.DeliveryStartDate, c.DeliveryEndDate, c.DeliveryRemark, c.ConfirmBy, c.DlrCtrNo }).ToListAsync();   // #Round119 §12
            return Results.Ok(new { d.DONo, d.DealerCode, d.SOCode, d.Status, d.CreatedAt, d.ConfirmedAt,
                d.BankCode, d.BankCodeMonitor, d.BankBUCode, d.GuaranteeType,   // #1370 §12
                d.DealerName, d.DeliveryAddress, d.ApprovedDate, d.ApprovedBy, d.CreatedBy,   // #Round119 §12
                count = cars.Count, cars });
        }).RequireAuthorization();


        // NH xác nhận nhận 1 xe; khi tất cả xe đã nhận -> header Confirmed.
        app.MapPost("/api/bankdos/{no}/cars/{vin}/confirm", async (string no, string vin, BankDoConfirmDto? body, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant(); vin = vin.Trim().ToUpperInvariant();
            var d = await db.BankDeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DONo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderNotFound", no });
            var car = await db.BankDoCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DeliveryOrderId == d.Id && c.VIN == vin);
            if (car is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderDetailNotFound", vin });
            if (car.ConfirmStatus == "1") return Results.BadRequest(new { error = "CommonAppData_CarDeliveryOrderDetailConfirmStatusNotMatched" });
            car.ConfirmStatus = "1"; car.ConfirmRemark = body?.Remark ?? ""; car.ConfirmedAt = DateTime.Now;
            await db.SaveChangesAsync();
            var remain = await db.BankDoCars.CountAsync(c => c.OrgId == t.OrgId && c.DeliveryOrderId == d.Id && c.ConfirmStatus != "1");
            if (remain == 0 && d.Status == "Open") { d.Status = "Confirmed"; d.ConfirmedAt = DateTime.Now; await db.SaveChangesAsync(); }
            return Results.Ok(new { car.VIN, confirmStatus = car.ConfirmStatus, doStatus = d.Status, remain });
        }).RequireAuthorization();


        app.MapPost("/api/bankdos/{no}/confirmall", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var d = await db.BankDeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DONo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderNotFound", no });
            var pending = await db.BankDoCars.Where(c => c.OrgId == t.OrgId && c.DeliveryOrderId == d.Id && c.ConfirmStatus != "1").ToListAsync();
            if (pending.Count == 0) return Results.BadRequest(new { error = "CommonAppData_CarDeliveryOrderDetailConfirmStatusNotMatched" });
            foreach (var c in pending) { c.ConfirmStatus = "1"; c.ConfirmedAt = DateTime.Now; }
            d.Status = "Confirmed"; d.ConfirmedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { d.DONo, status = d.Status, confirmed = pending.Count });
        }).RequireAuthorization();


        // ===== Biên bản vận chuyển (BankTransportMinute — port 1:1 FrmBankTransportMinutes, cụm Bank) =====
        app.MapGet("/api/banktms", async (AppDbContext db, ITenantContext t, string? dealer, string? bank, string? tmNo, string? status,
            string? bankAbilityPattern, string? buAbilityPattern) =>
        {
            var q = db.BankTransportMinutes.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(m => m.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(bank)) q = q.Where(m => m.BankCode == bank || m.BankCodeMonitor == bank);
            if (!string.IsNullOrWhiteSpace(tmNo)) q = q.Where(m => m.TransportMinutesNo.Contains(tmNo!));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(m => m.Status == status);
            if (!string.IsNullOrWhiteSpace(bankAbilityPattern))
            { var pm = bankAbilityPattern!.Trim().Replace("%", ""); q = q.Where(m => m.GuaranteeType != "0" || m.BankCodeMonitor.Contains(pm)); }
            if (!string.IsNullOrWhiteSpace(buAbilityPattern))
            { var pu = buAbilityPattern!.Trim().Replace("%", ""); q = q.Where(m => m.GuaranteeType != "1" || (m.BankBUCode != null && m.BankBUCode.Contains(pu))); }
            var items = await q.OrderByDescending(m => m.Id).Take(500).Select(m => new
            {
            // 🔴 RBAC cổng ngân hàng — cùng mẫu rẽ nhánh vai trò (TERP.BizBank/Report.cs:690-713).
                m.TransportMinutesNo, m.DealerCode, m.BankCode, m.BankCodeMonitor, m.Status, m.DLApprDateTime, m.HTCAppr2DateTime, m.CreatedAt,
                m.BankBUCode, m.GuaranteeType,
                m.DLApprBy, m.HTCAppr2By, m.HTCCancelDateTime, m.HTCCancelBy, m.DLTransportMinutesStatus, m.HTCTransportMinutesStatus, m.FilePath,   // #Round119 §12
                cars = db.BankTmCars.Count(c => c.OrgId == t.OrgId && c.TransportMinuteId == m.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/banktms", async (BankTmDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Car_TransportMinutes_Create_CheckInputMaster" });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Car_TransportMinutes_Create_TableBlank" });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "Car_TransportMinutes_Create_CheckInputDetail", key = dupe.Key });
            var no = "BBVC" + DateTime.Now.ToString("yyMMddHHmmss");
            var m2 = new BankTransportMinute { OrgId = t.OrgId, TransportMinutesNo = no, DealerCode = dto.DealerCode.Trim(), BankCode = dto.BankCode ?? "", BankCodeMonitor = dto.BankCodeMonitor ?? "", Status = "Draft",
                DLApprBy = dto.DLApprBy, HTCAppr2By = dto.HTCAppr2By, HTCCancelDateTime = dto.HTCCancelDateTime, HTCCancelBy = dto.HTCCancelBy, DLTransportMinutesStatus = dto.DLTransportMinutesStatus ?? "P", HTCTransportMinutesStatus = dto.HTCTransportMinutesStatus ?? "P", FilePath = dto.FilePath };
            db.BankTransportMinutes.Add(m2); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.BankTmCars.Add(new BankTmCar { OrgId = t.OrgId, TransportMinuteId = m2.Id, VIN = c.VIN.Trim().ToUpperInvariant(), CarId = c.CarId ?? "", EngineNo = c.EngineNo ?? "", SOCode = c.SOCode ?? "", GuaranteeNo = c.GuaranteeNo ?? "", DlrCtrNo = c.DlrCtrNo ?? "", ColorCode = c.ColorCode ?? "",
                    DeliveryOrderNo = c.DeliveryOrderNo, TransportReqNo = c.TransportReqNo, TransportMinutesDtlStatus = c.TransportMinutesDtlStatus ?? "P" });
            await db.SaveChangesAsync();
            return Results.Ok(new { m2.TransportMinutesNo, cars = cars.Count, m2.DLApprBy, m2.HTCAppr2By, m2.HTCCancelDateTime, m2.HTCCancelBy, m2.DLTransportMinutesStatus, m2.HTCTransportMinutesStatus, m2.FilePath });
        }).RequireAuthorization();


        app.MapGet("/api/banktms/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.BankTransportMinutes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransportMinutesNo == no);
            if (m is null) return Results.NotFound(new { error = "Car_TransportMinutes_CheckDB_TransportMinutesNoNotFound", no });
            var cars = await db.BankTmCars.Where(c => c.OrgId == t.OrgId && c.TransportMinuteId == m.Id)
                .Select(c => new { c.VIN, c.CarId, c.EngineNo, c.SOCode, c.GuaranteeNo, c.DlrCtrNo, c.ColorCode,
                    c.DeliveryOrderNo, c.TransportReqNo, c.TransportMinutesDtlStatus }).ToListAsync();   // #Round119 §12
            return Results.Ok(new { m.TransportMinutesNo, m.DealerCode, m.BankCode, m.BankCodeMonitor, m.Status, m.DLApprDateTime, m.HTCAppr2DateTime, m.CreatedAt,
                m.BankBUCode, m.GuaranteeType,   // #1373 §12
                m.DLApprBy, m.HTCAppr2By, m.HTCCancelDateTime, m.HTCCancelBy, m.DLTransportMinutesStatus, m.HTCTransportMinutesStatus, m.FilePath,   // #Round119 §12
                count = cars.Count, cars });
        }).RequireAuthorization();


        // Ký kép: ĐL ký (dealer) + HTC ký (htc); đủ 2 chữ ký -> Approved (Đã ký).
        app.MapPost("/api/banktms/{no}/sign/{side}", async (string no, string side, AppDbContext db, ITenantContext t) =>
        {
            if (side is not ("dealer" or "htc")) return Results.BadRequest(new { error = "side = dealer|htc" });
            no = no.Trim().ToUpperInvariant();
            var m = await db.BankTransportMinutes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransportMinutesNo == no);
            if (m is null) return Results.NotFound(new { error = "Car_TransportMinutes_CheckDB_TransportMinutesNoNotFound", no });
            if (m.Status == "Cancel") return Results.BadRequest(new { error = "Car_TransportMinutes_CheckDB_InvalidTransportMinutesStatusNotMatch" });
            if (m.Status == "Approved") return Results.BadRequest(new { error = "Car_TransportMinutes_CheckDB_InvalidTransportMinutesStatusNotMatch" });
            if (side == "dealer")
            {
                if (m.DLApprDateTime != null) return Results.BadRequest(new { error = "Car_TransportMinutes_CheckDB_InvalidDLTransportMinutesStatusNotMatch" });
                m.DLApprDateTime = DateTime.Now;
            }
            else
            {
                if (m.HTCAppr2DateTime != null) return Results.BadRequest(new { error = "Car_TransportMinutes_CheckDB_InvalidHTCTransportMinutesStatusNotMatch" });
                m.HTCAppr2DateTime = DateTime.Now;
            }
            if (m.DLApprDateTime != null && m.HTCAppr2DateTime != null) m.Status = "Approved";
            await db.SaveChangesAsync();
            return Results.Ok(new { m.TransportMinutesNo, m.Status, dlSigned = m.DLApprDateTime != null, htcSigned = m.HTCAppr2DateTime != null });
        }).RequireAuthorization();


        app.MapPost("/api/banktms/{no}/cancel", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.BankTransportMinutes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransportMinutesNo == no);
            if (m is null) return Results.NotFound(new { error = "Car_TransportMinutes_CheckDB_TransportMinutesNoNotFound", no });
            if (m.Status == "Approved") return Results.BadRequest(new { error = "Car_TransportMinutes_CheckDB_InvalidTransportMinutesStatusNotMatch" });
            m.Status = "Cancel";
            await db.SaveChangesAsync();
            return Results.Ok(new { m.TransportMinutesNo, m.Status });
        }).RequireAuthorization();


        // ===== Phiếu thanh toán ngân hàng (BankPayment — port 1:1 FrmMngPM, cụm Bank) =====
        // ===== 🔴 #203 HỢP NHẤT `/api/bankpms` về đúng bảng nguồn `Pmt_Payment` =====
        // Tiếp nợ #202 (đã ghi CÓ DANH SÁCH). Đối chiếu nguồn xong:
        //  · `PaymentPaymentCreate_New20191202` (BankIntergration/BizHTC.MBBank.cs:446-460) ghi `Pmt_PaymentDetail`
        //    đúng **5 cột**: `PaymentNo` · `CarId` · `GuaranteeNo` · `DlrCtrNo` · `Amount`. Không hơn.
        //  · 11 cột "thừa" của `BankPaymentCar` KHÔNG thuộc bảng chi tiết mà là **dữ liệu DẪN XUẤT / của bảng khác**:
        //    `AmountAccum` = `Sum(pmpd_Accum.Amount)` trong báo cáo (DataWH/Biz.HTC.WH.My.cs:1871);
        //    `UnitPriceActual` là cột của `Car_Car` (`cc.UnitPriceActual`); VIN/ModelCode/SpecCode/ColorCode lấy bằng
        //    JOIN `Car_Car`→`Car_VIN`. Port cũ đã **lưu cứng dữ liệu dẫn xuất vào bảng chi tiết**.
        //  ⇒ `PmtPayment`/`PmtPaymentDetail` (#155) là bản ĐÚNG; cụm này chuyển sang dùng chúng.
        //    `BankPayment`/`BankPaymentCar` trở thành entity CHẾT (giữ class để không phá dữ liệu cũ).
        app.MapGet("/api/bankpms", async (AppDbContext db, ITenantContext t, string? dealer, string? pmNo, string? status) =>
        {
            var q = db.PmtPayments.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(p => p.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(pmNo)) q = q.Where(p => p.PaymentNo.Contains(pmNo!) || (p.BankPaymentNo != null && p.BankPaymentNo.Contains(pmNo!)));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(p => p.PaymentStatus == status);
            var items = await q.OrderByDescending(p => p.Id).Take(500).Select(p => new
            {
                p.PaymentNo, p.BankPaymentNo, p.DealerCode, p.BankCodeSend, p.BankCodeReceive, p.Funds, p.TotalAmount,
                p.PaymentStatus, p.AccountingRecordNo, p.CreatedDate, p.ApprovedDate, p.InterestRate, p.LoanPeriod,
                p.PaymentEndDate, p.TCF_MaGiaoDich, p.TCF_RemarkTranfer, p.TCF_AutoId, p.TCF_BSInputNo, p.FlagDMS_TCF, p.LogLUDateTime, p.LogLUBy,   // #332
                p.BulkInfo, p.StatusMapTCF, p.NewAccountingRecordNo, // #Round122 §12
                cars = db.PmtPaymentDetails.Count(c => c.OrgId == t.OrgId && c.PaymentNo == p.PaymentNo)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/bankpms", async (BankPmDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidDealerCode", message = "Chưa chọn đại lý." });
            if (string.IsNullOrWhiteSpace(dto.BankCodeReceive)) return Results.BadRequest(new { error = "ErrHTC.PaymentPaymentCreate_BankCodeReceiveIsEmpty", message = "Chưa chọn ngân hàng nhận." });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "ErrHTC.PaymentPaymentCreate_TableDetailBeBlank", message = "Chưa có xe trên phiếu thanh toán." });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "ErrHTC.PaymentPaymentCreate_DuplicateKeyDetail", message = $"VIN {dupe.Key} bị trùng!" });
            // #30077 guard nguồn `myCar_CheckDlrCtrNo` — thêm mới ở bản 2025 (BankIntergration/BizHTC.MBBank.cs:239-300,
            // gọi tại :3302 trong `Pmt_Payment_Save_New20230306`), KHÔNG có ở bản 20220125 (diff 2 cây nguồn cùng brand).
            // Đòi DlrCtrNo không rỗng VÀ phải khớp đúng `Car_Car.DlrCtrNo` hiện tại của xe + xe FlagActive="1" —
            // chặn phiếu thanh toán ghi nhầm số hợp đồng đại lý.
            foreach (var c in cars)
            {
                if (string.IsNullOrWhiteSpace(c.DlrCtrNo)) return Results.BadRequest(new { error = "ErrHTC.PaymentPaymentCreate_DlrCtrNoIsEmpty", message = $"Xe {c.VIN}: chưa có số hợp đồng đại lý (DlrCtrNo)." });
                var carIdResolved = string.IsNullOrWhiteSpace(c.CarId) ? c.VIN.Trim().ToUpperInvariant() : c.CarId!.Trim();
                var carDlr = await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.VIN == carIdResolved)
                    .Select(v => new { v.DlrCtrNo, v.FlagActive }).FirstOrDefaultAsync();
                if (carDlr is null || carDlr.FlagActive != "1") return Results.BadRequest(new { error = "ErrHTC.PaymentPaymentApprove_CarBeInactive", message = $"Xe {c.VIN}: không tồn tại hoặc không active.", carId = carIdResolved });
                if (carDlr.DlrCtrNo != c.DlrCtrNo.Trim()) return Results.BadRequest(new { error = $"Xe {c.VIN}: số hợp đồng {c.DlrCtrNo} không khớp hợp đồng hiện tại của xe ({carDlr.DlrCtrNo}).", carId = carIdResolved });
            }
            var no = "PTT" + DateTime.Now.ToString("yyMMddHHmmss");
            var p2 = new PmtPayment
            {
                OrgId = t.OrgId, PaymentNo = no, BankPaymentNo = dto.BankPaymentNo, DealerCode = dto.DealerCode.Trim(),
                BankCodeSend = dto.BankCodeSend, BankCodeReceive = dto.BankCodeReceive.Trim(),
                BankAccountSend = dto.BankAccountSend, BankAccountReceive = dto.BankAccountReceive,
                Funds = dto.Funds, BankLending = dto.BankLending, Remark = dto.Remark,
                PaymentStatus = "P",                      // TConst.Stage.Pending
                TotalAmount = cars.Sum(c => c.AmountCurrent),
                TransferType = dto.TransferType,
                LoanPeriod = dto.LoanPeriod,
                InterestRate = dto.InterestRate,
                PaymentType_TTCORTTBL = dto.PaymentType_TTCORTTBL, // #Round113 §12
                BulkInfo = dto.BulkInfo, StatusMapTCF = dto.StatusMapTCF, NewAccountingRecordNo = dto.NewAccountingRecordNo // #Round122 §12
            };
            db.PmtPayments.Add(p2);
            foreach (var c in cars)
                // #203: chi tiết chỉ giữ ĐÚNG 5 cột của `Pmt_PaymentDetail`. Các trường VIN/ModelCode/SpecCode/
                //   ColorCode/SOCode/AmountAccum/PercentAccum/UnitPriceActual/PercentCurrent/BankGuaranteeNo mà DTO
                //   còn nhận là **dữ liệu dẫn xuất** — nguồn KHÔNG lưu ở đây, GET dựng lại bằng join (xem `/cars`).
                db.PmtPaymentDetails.Add(new PmtPaymentDetail
                {
                    OrgId = t.OrgId, PaymentNo = no,
                    CarId = string.IsNullOrWhiteSpace(c.CarId) ? c.VIN.Trim().ToUpperInvariant() : c.CarId!.Trim(),
                    GuaranteeNo = c.GuaranteeNo, DlrCtrNo = c.DlrCtrNo, Amount = c.AmountCurrent,
                    PMGBankCode = c.PMGBankCode, // #Round113 §12
                    AmountAccum = c.AmountAccum, PercentAccum = c.PercentAccum, AmountTotal = c.AmountTotal, PaymentTotalPercent = c.PaymentTotalPercent // #Round122 §12
                });
            // #344 PostCheck `myPmt_Payment_CheckTotalValue` (Pmt_Payment_Save_* MBBank.cs:3650) — vi phạm ⇒ rollback.
            await using (var tx344b = await db.Database.BeginTransactionAsync())
            {
                await db.SaveChangesAsync();
                var bad344b = await PmtCheck.OverDeposit(db, t.OrgId, no);
                if (bad344b is not null) { await tx344b.RollbackAsync(); return Results.BadRequest(bad344b); }
                await tx344b.CommitAsync();
            }
            return Results.Ok(new { p2.PaymentNo, cars = cars.Count, totalAmount = p2.TotalAmount, p2.PaymentType_TTCORTTBL, p2.BulkInfo, p2.StatusMapTCF, p2.NewAccountingRecordNo });
        }).RequireAuthorization();


        app.MapGet("/api/bankpms/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.PmtPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_PaymentPaymentNotFound", no });
            // #203: 5 cột thật của `Pmt_PaymentDetail`; ModelCode/SpecCode lấy bằng JOIN đúng như nguồn
            //   (`Pmt_PaymentDetail.CarId` → `Car_Car` → `Car_VIN`), KHÔNG lưu cứng trong bảng chi tiết.
            var cars = await db.PmtPaymentDetails.Where(c => c.OrgId == t.OrgId && c.PaymentNo == no)
                .Select(c => new
                {
                    c.CarId, c.GuaranteeNo, c.DlrCtrNo, c.Amount, c.PMGBankCode, // #Round113 §12
                    c.AmountAccum, c.PercentAccum, c.AmountTotal, c.PaymentTotalPercent, // #Round122 §12
                    vin       = db.CarVinMasters.Where(m => m.OrgId == t.OrgId && m.VIN == c.CarId).Select(m => m.VIN).FirstOrDefault(),
                    modelCode = db.CarVinMasters.Where(m => m.OrgId == t.OrgId && m.VIN == c.CarId).Select(m => m.ModelCode).FirstOrDefault(),
                    specCode  = db.CarVinMasters.Where(m => m.OrgId == t.OrgId && m.VIN == c.CarId).Select(m => m.SpecCode).FirstOrDefault()
                }).ToListAsync();
            return Results.Ok(new { p.PaymentNo, p.BankPaymentNo, p.DealerCode, p.BankCodeSend, p.BankCodeReceive, p.Funds,
                p.PaymentStatus, p.TotalAmount, p.AccountingRecordNo, p.CreatedDate, p.ApprovedDate, p.InterestRate, p.LoanPeriod, p.PaymentType_TTCORTTBL,   // #1372 #Round113 §12
                p.BulkInfo, p.StatusMapTCF, p.NewAccountingRecordNo, // #Round122 §12
                count = cars.Count, cars });
        }).RequireAuthorization();


        // Duyệt phiếu TT: Draft -> Approved (gán số ghi sổ kế toán) / Rejected.
        app.MapPost("/api/bankpms/{no}/{action}", async (string no, string action, string? accNo, AppDbContext db, ITenantContext t) =>
        {
            if (action is not ("approve" or "reject")) return Results.BadRequest(new { error = "action = approve|reject" });
            no = no.Trim().ToUpperInvariant();
            var p = await db.PmtPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_PaymentPaymentNotFound", no });
            // 🔴 #202 TỪ VỰNG: nguồn ghi `PaymentStatus` bằng `TConst.Stage` (P/A/R/C) — đã grep mọi chỗ gán
            //    `["PaymentStatus"] =` trong `TERP.BizHTC`: tất cả đều là `TConst.Stage.*`. Bộ Draft/Approved/Rejected
            //    của port cũ KHÔNG có ở nguồn ⇒ đổi + migration trong Seeder.
            //    Lệnh nguồn tương ứng có thật ở cổng WSHTC (cả 32 lẫn 64 bit):
            //    `PaymentPaymentApprove_Approve_New20210601` / `PaymentPaymentApprove_Reject_new20200130`.
            if (p.PaymentStatus != "P") return Results.BadRequest(new { error = "ErrHTC.CommonAppData_PaymentPaymentStatusNotMatched", message = "Phiếu thanh toán không ở trạng thái chờ duyệt.", current = p.PaymentStatus });
            if (action == "approve")
            {
                p.PaymentStatus = "A"; p.ApprovedDate = DateTime.Now;   // #203: tên cột đúng nguồn
                p.AccountingRecordNo = string.IsNullOrWhiteSpace(accNo) ? "GS" + DateTime.Now.ToString("yyMMddHHmmss") : accNo!.Trim();
            }
            else p.PaymentStatus = "R";
            await db.SaveChangesAsync();
            return Results.Ok(new { p.PaymentNo, p.PaymentStatus, p.AccountingRecordNo });
        }).RequireAuthorization();


        // ===== #5832 DUYỆT TỰ ĐỘNG A (đối soát TCF) — `FrmMngPM.btnAutoAppA_Click` =====
        // Trace: menu sống qua `FrmMngPM` (`FrmMain.cs:1946/1955`) → `FrmMngPM_ApproveAuto` (dialog gom tham số,
        // KHÔNG tự gọi biz) → vòng lặp gọi `sv.PaymentPaymentApprove_Approve(...)` mỗi dòng (`SalesService.cs:34108`)
        // → WS `PaymentPaymentApprove_Approve` (`WSHTC.asmx.cs:10631`) → biz
        // `_biz.PaymentPaymentApprove_Approve_New20210601` (`TCFIntergration/BizHTC.TCFIntergration.cs:7119`) →
        // `PaymentPaymentApprove_New20210601` (`DataWH/BizHTC.zTemp.cs:63579`, PRIVATE — chỉ gọi được qua lớp vỏ
        // trên) → `PaymentPaymentApproveX_20210601` (:63781, bản `_New20210601`, KHÁC `_X_20191223` cũ hơn cùng
        // tên gốc — dễ nhầm, đã đọc đúng bản dispatch qua WS). Route `/approve` phía trên là duyệt THỦ CÔNG đơn
        // giản (P→A + AccountingRecordNo); route này là duyệt TỰ ĐỘNG qua đối soát sổ phụ ngân hàng (TCF), ghi
        // THÊM 5 cột TCF + PaymentEndDate — khác hẳn bộ cột, không phải chỉ thiếu filter.
        // 🔴 PHÁT HIỆN — NĂM THAM SỐ TRUYỀN XUYÊN QUA WS NHƯNG BỊ BIZ ÂM THẦM BỎ RƠI: chữ ký WS
        // `PaymentPaymentApprove_Approve` CÓ nhận `strTCF_PaymentType/strTCF_BankCodeReceive/strTCF_DealerCode/
        // strTCF_TotalAmount/strTCF_MaGiaoDich`, nhưng lệnh gọi `_biz.PaymentPaymentApprove_Approve_New20210601(...)`
        // (`WSHTC.asmx.cs:10699-10712`) KHÔNG truyền 5 tham số này xuống — client gửi lên nhưng server không
        // dùng. Port CHỈ nhận và BỎ QUA, không bịa cột lưu cho chúng (đúng mẫu #5820).
        // 🔴 `ApprovedBy` KHÔNG LUÔN là người đăng nhập: nếu `FlagDMS_TCF == "1"` (khớp tự động với sổ phụ),
        // nguồn ghi cứng `ApprovedBy = "WSHTC"` (vết kiểm toán là tài khoản hệ thống, không phải người bấm nút).
        // 🔴 Guard RIÊNG trước khi vào biz chính: `FlagDMS_TCF` không rỗng VÀ bằng "0" (Inactive) ⇒ lỗi
        // `PaymentPaymentApprove_DataTCFInvalid` — ngăn duyệt khi dữ liệu TCF được đánh dấu "chưa khớp".
        // 📌 NỢ — HIỆU ỨNG RA NGOÀI (không bịa): (1) file Excel đính kèm (`objFileName`/base64) được NHẬN nhưng
        // KHÔNG lưu — nguồn còn nối `DMS40_Email_BatchSendEmail_PmtPmtApproveSendMail` gửi mail kèm file, MiniHTC
        // không gửi mail. #Round113: Đã trả nợ (2) `myPmt_Payment_CheckTotalValue` (PostCheck ràng buộc giá trị).
        app.MapPost("/api/bankpms/{no}/approve-tcf", async (string no, BankPmApproveTcfDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.PmtPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
            if (p is null) return Results.NotFound(new { no });
            if (p.PaymentStatus != "P") return Results.BadRequest(new { error = "Phiếu thanh toán không ở trạng thái chờ duyệt.", code = "myPayment_CheckPayment_StatusNotMatched", current = p.PaymentStatus });
            var flagTcf = (dto.FlagDMS_TCF ?? "").Trim();
            if (flagTcf.Length > 0 && flagTcf == "0")
                return Results.BadRequest(new { error = "Dữ liệu TCF được đánh dấu chưa khớp (FlagDMS_TCF=0) — không thể duyệt tự động.", code = "PaymentPaymentApprove_DataTCFInvalid" });

            var now = DateTime.Now;
            p.PaymentStatus = "A";
            p.AccountingRecordNo = (dto.AccountingRecordNo ?? "").Trim();
            p.TCF_RemarkTranfer = dto.TCF_RemarkTranfer;
            p.TCF_AutoId = (dto.TCF_AutoId ?? "").Trim();
            p.TCF_BSInputNo = (dto.TCF_BSInputNo ?? "").Trim();
            p.FlagDMS_TCF = flagTcf;
            p.PaymentEndDate = dto.PaymentEndDate;
            p.ApprovedDate = now;
            p.ApprovedBy = string.Equals(flagTcf, "1", StringComparison.OrdinalIgnoreCase) ? "WSHTC" : (user.Identity?.Name ?? "system");
            p.RemarkReason = "";   // nguồn luôn truyền rỗng ở luồng duyệt tự động này

            // #Round113 Trả nợ 1:1 PostCheck myPmt_Payment_CheckTotalValue (PmtCheck.OverDeposit) trước khi commit
            await using (var tx = await db.Database.BeginTransactionAsync())
            {
                await db.SaveChangesAsync();
                var bad = await PmtCheck.OverDeposit(db, t.OrgId, no);
                if (bad is not null) { await tx.RollbackAsync(); return Results.BadRequest(bad); }
                await tx.CommitAsync();
            }
            return Results.Ok(new { p.PaymentNo, p.PaymentStatus, p.AccountingRecordNo, p.ApprovedBy, p.ApprovedDate, p.PaymentEndDate,
                p.TCF_RemarkTranfer, p.TCF_AutoId, p.TCF_BSInputNo, p.FlagDMS_TCF,
                droppedParamsNote = "TCF_PaymentType/TCF_BankCodeReceive/TCF_DealerCode/TCF_TotalAmount/TCF_MaGiaoDich " +
                    "nguồn nhận ở WS nhưng KHÔNG truyền xuống biz — nhận và bỏ qua, không bịa cột lưu (#5832).",
                fileAndMailDebtNote = "NỢ: file Excel đính kèm không lưu, mail duyệt không gửi (PostCheck myPmt_Payment_CheckTotalValue đã trả nợ 1:1 #Round113)." });
        }).RequireAuthorization();


        // Cập nhật số chứng từ kế toán trên phiếu TT (port 1:1 FrmUpdateChungTuKT, Sales/Payment) — ghi old->new.
        // #333 Trace: FrmUpdateChungTuKT.btnSave → SalesService.UpdateCTKT (map NewAccountingRecordNo → AccountingRecordNo)
        //   → WS `Pmt_Payment_UpdateFinancial` (TCFIntergration.cs:2771) — CÙNG hàm với /api/payments/update-financial.
        //   🔴 Guard nguồn = `Pmt_Payment_CheckDB(…, TConst.Stage.Finished)` ⇒ CHỈ phiếu "F". Bản cũ so với chuỗi
        //   "Approved" (từ vựng cũ; PaymentStatus nay là P/A/R/F/C) ⇒ KHÔNG BAO GIỜ qua được. Ghi 3 cột như nguồn
        //   (AccountingRecordNo + LogLUDateTime/LogLUBy).
        app.MapPost("/api/bankpms/{no}/ctkt", async (string no, BankPmCtktDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.PmtPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
            if (p is null) return Results.NotFound(new { no });
            if (string.IsNullOrWhiteSpace(dto.NewAccountingRecordNo)) return Results.BadRequest(new { error = "Chưa nhập số chứng từ kế toán mới." });
            if (p.PaymentStatus != "F") return Results.BadRequest(new { error = "Chỉ cập nhật chứng từ trên phiếu thanh toán đã hoàn tất (F).", code = "Pmt_Payment_CheckDB_StatusNotMatched", current = p.PaymentStatus });
            var oldNo = p.AccountingRecordNo;
            p.AccountingRecordNo = dto.NewAccountingRecordNo.Trim();
            p.LogLUDateTime = DateTime.Now; p.LogLUBy = user.Identity?.Name ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { p.PaymentNo, oldAccountingRecordNo = oldNo, newAccountingRecordNo = p.AccountingRecordNo });
        }).RequireAuthorization();


        // Sửa lãi suất + kỳ hạn vay theo lô (port 1:1 FrmUpdate_Pmt_Payment, Sales/Payment) — guard: cả 2 bắt buộc + số; lãi suất 0-100; kỳ hạn > 0.
        app.MapPost("/api/bankpms/interest-rate", async (BankPmInterestDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.PaymentNo)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu được thay đổi" });
            foreach (var r in rows)
            {
                if (r.InterestRate is null || r.LoanPeriod is null)
                    return Results.BadRequest(new { error = $"Cần nhập đủ thông tin lãi suất và kỳ hạn cho thanh toán {r.PaymentNo}!" });
                if (r.InterestRate < 0 || r.InterestRate > 100)
                    return Results.BadRequest(new { error = $"Thông tin lãi suất của thanh toán {r.PaymentNo} phải lớn hơn bằng 0(>=0) và nhỏ hơn bằng 100(<=100)!" });
                if (r.LoanPeriod < 0)
                    return Results.BadRequest(new { error = $"Thông tin kỳ hạn của thanh toán {r.PaymentNo} phải lớn hơn 0(>0)!" });
            }
            int updated = 0; var notFound = new List<string>();
            foreach (var r in rows)
            {
                var no = r.PaymentNo!.Trim().ToUpperInvariant();
                var p = await db.PmtPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
                if (p is null) { notFound.Add(no); continue; }
                p.InterestRate = r.InterestRate; p.LoanPeriod = r.LoanPeriod;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // Sửa thanh toán — xác nhận ngày hết hạn TT + số ghi sổ theo lô (port 1:1 FrmEditPMPayEndDate, Sales/Payment; PmConfirmDateEnd).
        // Import danh sách (PaymentNo, AccountingRecordNo, PaymentEndDate) -> cập nhật từng phiếu tìm theo PaymentNo; báo matched/notFound.
        // ===== #332 XÁC NHẬN THANH TOÁN + đối soát TCF (port 1:1 `PaymentPaymentConfirm_MultiAndpushTCF` →
        //   `PaymentPaymentConfirm_MultiX`, TCFIntergration/BizHTC.TCFIntergration.cs:6626/6740). Nguồn chạy trong MỘT
        //   giao dịch, lỗi bất kỳ dòng nào ⇒ rollback cả lô ⇒ ở đây KIỂM HẾT rồi mới ghi. Guard theo thứ tự nguồn:
        //   1) bảng rỗng ⇒ `_PaymentInvalid`; 2) phiếu tồn tại & đang **A** (`myPayment_CheckPayment` Stage.Approved);
        //   3) AccountingRecordNo rỗng ⇒ `_AccountingRecordNoInvalid`; 4) PaymentEndDate rỗng ⇒ `_PaymentEndDateInvalid`;
        //   5) "Check TCF": TCF_AutoId / TCF_BSInputNo / PaymentEndDate rỗng HOẶC FlagDMS_TCF != '1' ⇒ `_DataTCFInvalid`.
        //   Ghi: PaymentStatus = **F** + AccountingRecordNo/PaymentEndDate + 5 cột TCF + LogLU.
        //   ⚠️ 1:1 nguồn: `ConfirmDate`/`ConfirmBy` được ÉP thêm cột nhưng KHÔNG gán ⇒ câu update ghi **NULL** (giữ đúng).
        //   🔴 NỢ hiệu ứng phụ chưa port: myPayment_UpdateCarPaymentStatus_New20181119 (Car_Car), myPmt_Guarantee_Upd_DateEnd_01 /
        //   _DateEnd_Discount, PostCheck myPmt_Payment_CheckTotalValue, và đẩy sang TCF `OS_DMS_TCF_WA_OSDMS_Bank_BankStatementDtl_UpdateX`
        //   (hiệu ứng RA NGOÀI — không tự bắn). Nguồn ghi song song _dbMain + _dbWH.
        app.MapPost("/api/bankpms/confirm-tcf", async (BankPmConfirmTcfDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto.Rows ?? new()).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "PaymentPaymentConfirm_MultiAndpushTCF_PaymentInvalid" });
            var plan = new List<(PmtPayment p, BankPmConfirmTcfRowDto r)>();
            foreach (var r in rows)
            {
                var no = (r.PaymentNo ?? "").Trim().ToUpperInvariant();
                var p = await db.PmtPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
                if (p is null) return Results.BadRequest(new { error = $"Phiếu thanh toán '{no}' không tồn tại.", code = "Payment_CheckPayment_PaymentNoNotFound" });
                if (p.PaymentStatus != "A") return Results.BadRequest(new { error = $"Phiếu thanh toán '{no}' không ở trạng thái đã duyệt (A).", code = "Payment_CheckPayment_StatusNotMatched", current = p.PaymentStatus });
                if (string.IsNullOrWhiteSpace(r.AccountingRecordNo)) return Results.BadRequest(new { error = "PaymentPaymentConfirm_MultiAndpushTCF_AccountingRecordNoInvalid", paymentNo = no });
                if (r.PaymentEndDate is null) return Results.BadRequest(new { error = "PaymentPaymentConfirm_MultiAndpushTCF_PaymentEndDateInvalid", paymentNo = no });
                plan.Add((p, r));
            }
            var bad = plan.FirstOrDefault(x => string.IsNullOrWhiteSpace(x.r.TCF_AutoId) || string.IsNullOrWhiteSpace(x.r.TCF_BSInputNo) || x.r.FlagDMS_TCF != "1");
            if (bad.p is not null) return Results.BadRequest(new { error = "PaymentPaymentConfirm_MultiAndpushTCF_DataTCFInvalid", paymentNo = bad.p.PaymentNo,
                rule = "TCF_AutoId / TCF_BSInputNo / PaymentEndDate không được rỗng và FlagDMS_TCF phải = '1'" });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            await using var txTcf = await db.Database.BeginTransactionAsync();   // #344 nguồn một giao dịch — PostCheck lỗi ⇒ rollback cả lô
            foreach (var (p, r) in plan)
            {
                p.PaymentStatus = "F";
                p.AccountingRecordNo = r.AccountingRecordNo!.Trim(); p.PaymentEndDate = r.PaymentEndDate!.Value.Date;
                p.TCF_MaGiaoDich = r.TCF_MaGiaoDich?.Trim(); p.TCF_RemarkTranfer = r.TCF_RemarkTranfer;
                p.TCF_AutoId = r.TCF_AutoId!.Trim(); p.TCF_BSInputNo = r.TCF_BSInputNo!.Trim(); p.FlagDMS_TCF = r.FlagDMS_TCF;
                p.ConfirmDate = null; p.ConfirmBy = null;   // 1:1 nguồn (xem ghi chú đầu khối)
                p.LogLUDateTime = now; p.LogLUBy = who;
            }
            await db.SaveChangesAsync();
            // #342 hiệu ứng phụ nguồn: myPmt_Guarantee_Upd_DateEnd_Discount_New20181119(strPaymentNo) cho từng phiếu
            //   ⇒ #tbl_Grt_Id = distinct GuaranteeNo của Pmt_PaymentDetail thuộc phiếu.
            var confirmedNos = plan.Select(x => x.p.PaymentNo).ToList();
            // #345 thứ tự nguồn (TCFIntergration.cs:6964): Car_Car.PaymentStatus TRƯỚC, rồi DateEnd_01/_Discount, rồi PostCheck.
            var carsUpdated = 0;
            foreach (var pn in confirmedNos) carsUpdated += await PmtCheck.UpdCarPaymentStatus(db, t.OrgId, pn, who);
            var grtNosTcf = await db.PmtPaymentDetails.Where(d => d.OrgId == t.OrgId && confirmedNos.Contains(d.PaymentNo) && d.GuaranteeNo != null)
                .Select(d => d.GuaranteeNo!).Distinct().ToListAsync();
            // #343 thứ tự nguồn (TCFIntergration.cs:6973-6990): DateEnd_01 rồi DateEnd_Discount.
            await GrtDiscount.UpdDateEnd01(db, t.OrgId, grtNosTcf, who);
            var grtUpdated = await GrtDiscount.UpdDateEndDiscount(db, t.OrgId, grtNosTcf, who);
            await db.SaveChangesAsync();
            // #344 PostCheck nguồn (TCFIntergration.cs:6996) chạy cho TỪNG phiếu, sau các cập nhật.
            foreach (var pn in confirmedNos)
            {
                var bad344 = await PmtCheck.OverDeposit(db, t.OrgId, pn);
                if (bad344 is not null) { await txTcf.RollbackAsync(); return Results.BadRequest(bad344); }
            }
            await txTcf.CommitAsync();
            return Results.Ok(new { confirmed = plan.Count, paymentNos = confirmedNos, carsUpdated, guaranteesRecalculated = grtUpdated,
                debt = "Chưa chạy: đẩy sao kê sang TCF (hiệu ứng ra ngoài, không tự bắn)." });
        }).RequireAuthorization();


        // ===== #346 XÁC NHẬN thanh toán ĐƠN LẺ + HỦY XÁC NHẬN (port 1:1 `PaymentPaymentConfirm_New20181119` /
        //   `PaymentPaymentUndoConfirm_New20181119`, 2010.HTC Biz.HTC.WH.cs:45650 / 45855; WS WSHTC.asmx.cs:10763 / 10893). =====
        //   Confirm: guard phiếu tồn tại + **A**; AccountingRecordNo dài < `TConst.HTCConst.MinLengthCode` (=5) ⇒
        //     `PaymentPaymentConfirm_InvalidAccountingRecordNo` (guard ngày hết hạn của nguồn ĐÃ COMMENT ⇒ không port);
        //     ghi PaymentStatus=F + AccountingRecordNo + PaymentEndDate + **ConfirmDate = hôm nay, ConfirmBy = người dùng**
        //     (KHÁC bản TCF #332 vốn ghi NULL); rồi Car_Car.PaymentStatus → DateEnd_01 → DateEnd_Discount → PostCheck CheckTotalValue.
        //   UndoConfirm: guard phiếu **F**; CHỈ đặt lại PaymentStatus=A (ConfirmDate/By giữ nguyên — dòng gán đã comment; KHÔNG LogLU);
        //     rồi Car_Car.PaymentStatus → DateEnd_01 → DateEnd_Discount; KHÔNG PostCheck.
        //   ⚠️ NỢ RBAC: nguồn gọi `myCommon_CheckHTCDirect(FlagDirect=Active)` — MiniHTC chưa có mô hình ability người dùng.
        app.MapPost("/api/bankpms/{no}/confirm", async (string no, BankPmConfirmDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = (no ?? "").Trim().ToUpperInvariant();
            var p = await db.PmtPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_PaymentPaymentNotFound", code = "Payment_CheckPayment_PaymentNoNotFound", message = $"Phiếu thanh toán '{no}' không tồn tại." });
            if (p.PaymentStatus != "A") return Results.BadRequest(new { error = "ErrHTC.CommonAppData_PaymentPaymentStatusNotMatched", code = "Payment_CheckPayment_StatusNotMatched", message = $"Phiếu thanh toán '{no}' không ở trạng thái đã duyệt (A).", current = p.PaymentStatus });
            var acc = (dto.AccountingRecordNo ?? "").Trim();
            if (acc.Length < 5) return Results.BadRequest(new { error = "ErrHTC.PaymentPaymentConfirm_InvalidAccountingRecordNo", minLength = 5 });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            p.PaymentStatus = "F"; p.AccountingRecordNo = acc; p.PaymentEndDate = dto.PaymentEndDate?.Date;
            p.ConfirmDate = now.Date; p.ConfirmBy = who;
            await db.SaveChangesAsync();
            var cars = await PmtCheck.UpdCarPaymentStatus(db, t.OrgId, no, who);
            var grtNos = await db.PmtPaymentDetails.Where(d => d.OrgId == t.OrgId && d.PaymentNo == no && d.GuaranteeNo != null).Select(d => d.GuaranteeNo!).Distinct().ToListAsync();
            await GrtDiscount.UpdDateEnd01(db, t.OrgId, grtNos, who);
            await GrtDiscount.UpdDateEndDiscount(db, t.OrgId, grtNos, who);
            await db.SaveChangesAsync();
            var bad = await PmtCheck.OverDeposit(db, t.OrgId, no);
            if (bad is not null) { await tx.RollbackAsync(); return Results.BadRequest(bad); }
            await tx.CommitAsync();
            return Results.Ok(new { p.PaymentNo, p.PaymentStatus, p.AccountingRecordNo, p.PaymentEndDate, p.ConfirmDate, p.ConfirmBy, carsUpdated = cars, guarantees = grtNos.Count });
        }).RequireAuthorization();


        app.MapPost("/api/bankpms/{no}/undo-confirm", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = (no ?? "").Trim().ToUpperInvariant();
            var p = await db.PmtPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_PaymentPaymentNotFound", code = "Payment_CheckPayment_PaymentNoNotFound", message = $"Phiếu thanh toán '{no}' không tồn tại." });
            if (p.PaymentStatus != "F") return Results.BadRequest(new { error = "ErrHTC.CommonAppData_PaymentPaymentStatusNotMatched", code = "Payment_CheckPayment_StatusNotMatched", message = $"Phiếu thanh toán '{no}' chưa xác nhận (F) nên không hủy xác nhận được.", current = p.PaymentStatus });
            var who = user.Identity?.Name ?? "system";
            await using var tx = await db.Database.BeginTransactionAsync();
            p.PaymentStatus = "A";   // 1:1 nguồn: ConfirmDate/ConfirmBy giữ nguyên, không ghi LogLU trên phiếu
            await db.SaveChangesAsync();
            var cars = await PmtCheck.UpdCarPaymentStatus(db, t.OrgId, no, who);
            var grtNos = await db.PmtPaymentDetails.Where(d => d.OrgId == t.OrgId && d.PaymentNo == no && d.GuaranteeNo != null).Select(d => d.GuaranteeNo!).Distinct().ToListAsync();
            await GrtDiscount.UpdDateEnd01(db, t.OrgId, grtNos, who);
            await GrtDiscount.UpdDateEndDiscount(db, t.OrgId, grtNos, who);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Results.Ok(new { p.PaymentNo, p.PaymentStatus, carsUpdated = cars, guarantees = grtNos.Count });
        }).RequireAuthorization();


        app.MapGet("/api/bankpms/enddate", async (AppDbContext db, ITenantContext t, string? q) =>
        {
            var qry = db.PmtPayments.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(p => p.PaymentNo.Contains(q!) || p.AccountingRecordNo.Contains(q!));
            var items = await qry.OrderByDescending(p => p.Id).Take(500)
                .Select(p => new { p.PaymentNo, p.DealerCode, p.TotalAmount, p.PaymentStatus, p.AccountingRecordNo, p.PaymentEndDate }).ToListAsync();
            return Results.Ok(new { count = items.Count, withEndDate = items.Count(x => x.PaymentEndDate != null), items });
        }).RequireAuthorization();


        app.MapPost("/api/bankpms/confirm-enddate", async (PmConfirmEndDateDto dto, AppDbContext db, ITenantContext t) =>
        {
            var lines = (dto.Lines ?? new List<PmEndDateRowDto>()).Where(l => !string.IsNullOrWhiteSpace(l.PaymentNo)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Phải có ít nhất 1 dòng." });
            var nos = lines.Select(l => l.PaymentNo!.Trim().ToUpperInvariant()).ToHashSet();
            var rows = await db.PmtPayments.Where(p => p.OrgId == t.OrgId && nos.Contains(p.PaymentNo)).ToListAsync();
            var byNo = rows.ToDictionary(p => p.PaymentNo.ToUpperInvariant(), p => p);
            int matched = 0; var notFound = new List<string>();
            foreach (var l in lines)
            {
                var key = l.PaymentNo!.Trim().ToUpperInvariant();
                if (!byNo.TryGetValue(key, out var p)) { notFound.Add(l.PaymentNo!.Trim()); continue; }
                if (l.PaymentEndDate.HasValue) p.PaymentEndDate = l.PaymentEndDate;
                if (!string.IsNullOrWhiteSpace(l.AccountingRecordNo)) p.AccountingRecordNo = l.AccountingRecordNo!.Trim();
                matched++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { matched, notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // ===== Hóa đơn VAT HTC (VatInvoice — port 1:1 FrmMngInvoice, cụm Bank) =====
        app.MapGet("/api/vatinvoices", async (AppDbContext db, ITenantContext t, string? dealer, string? invNo, string? status, string? adjType) =>
        {
            var q = db.VatInvoices.Where(v => v.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(v => v.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(invNo)) q = q.Where(v => v.HTCInvoiceCode.Contains(invNo!) || v.HTCInvoiceNo.Contains(invNo!));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(v => v.VatHTCStatus == status);
            if (adjType == "adj") q = q.Where(v => v.InvoiceAdjType != "");
            else if (adjType == "root") q = q.Where(v => v.InvoiceAdjType == "");
            var items = await q.OrderByDescending(v => v.Id).Take(500).Select(v => new
            {
                v.HTCInvoiceCode, v.HTCInvoiceNo, v.InvoiceIDCode, v.InvoiceIDType, v.HTCInvoiceDate, v.VAT, v.DealerCode, v.BankCode, v.SourceInvoiceName, v.InvoiceAdjType, v.RootHTCInvoiceNo, v.OS_HDDT_InvoiceCode, v.VatHTCStatus, v.CreatedAt,   // #274 §12
                v.CreatedDate, v.CreatedBy,   // #Round124 §12: TblVAT_HTCInvoice.CreatedDate/CreatedBy
                v.ApprovedDate, v.ApprovedBy,  v.FlagisHTC,   // #348
                v.Adj_DeleteReason, v.InvoicePrintNo, v.BeforeAdj_DeleteRemark, v.AfterAdj_DeleteRemark, v.LogLUDateTime, v.LogLUBy,   // #330
                v.OS_HDDT_RefNo, v.HddtSyncedAt, v.PaymentMethodCode, v.SourceInvoiceCode, v.RefNo,   // #195 §12
                v.ValGoodsNotTaxable, v.ValGoodsNotChargeTax, v.ValGoodsVAT5, v.ValVAT5, v.ValGoodsVAT10, v.ValVAT10,
                v.TotalValInvoice, v.TotalValVAT, v.TotalValPmt, v.CurrencyCode, v.CurrencyRate,
                  v.DeleteReason,   // #1225 §12: co duong ghi (huy/tu choi) nhung chua tung chieu o day
                cars = db.VatInvoiceCars.Count(c => c.OrgId == t.OrgId && c.VatInvoiceId == v.Id),
                totalPrice = db.VatInvoiceCars.Where(c => c.OrgId == t.OrgId && c.VatInvoiceId == v.Id).Sum(c => (decimal?)c.HTCUnitPrice) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/vatinvoices", async (VatInvoiceDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Chưa chọn đại lý.", errorCode = "VAT_HTCInvoiceCreate_InvalidDealerCode" });
            if (string.IsNullOrWhiteSpace(dto.InvoiceIDCode)) return Results.BadRequest(new { error = "Chưa nhập ký hiệu hóa đơn.", errorCode = "VAT_HTCInvoiceCreate_InvalidInvoiceIDCode" });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Chưa có xe trên hóa đơn.", errorCode = "VAT_HTCInvoiceCreate_TableDetailBeBlank" });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bị trùng!", errorCode = "VAT_HTCInvoiceCreate_DuplicateKeyDetail", vin = dupe.Key });
            // ===== 🔴 #195 HOÁ ĐƠN THAY THẾ / ĐIỀU CHỈNH — `VAT_HTCInvoiceCreate_Special_New20190816` (8329) =====
            var srcCode = (dto.SourceInvoiceCode ?? "").Trim().ToUpperInvariant();
            if (srcCode.Length > 0 && srcCode is not ("INVOICEROOT" or "INVOICEADJ" or "INVOICEREPLACE"))
                return Results.BadRequest(new { error = "SourceInvoiceCode phải là INVOICEROOT | INVOICEADJ | INVOICEREPLACE.", errorCode = "VAT_HTCInvoiceImportNew_InvalidSourceInvoiceCode" });

            // ===== 🔴 #274 hai guard nữa của đường NHẬP (`VAT_HTCInvoiceImportNew_New20190816`, :9038 và :9109) =====
            var idType = string.IsNullOrWhiteSpace(dto.InvoiceIDType) ? "HTC" : dto.InvoiceIDType!.Trim().ToUpperInvariant();
            if (idType != "HTC")
                return Results.BadRequest(new { error = "InvoiceIDType phải là HTC (nguồn: ..._InvalidInvoiceIDType).", errorCode = "VAT_HTCInvoiceCreate_InvalidInvoiceIDType", invoiceIDType = idType });

            // Nguồn liệt kê nguyên văn ba giá trị hợp lệ trong tham số lỗi: "NORMAL, ADJINCREASE, ADJDESCREASE".
            var adjType = (dto.InvoiceAdjType ?? "").Trim().ToUpperInvariant();
            if (adjType.Length > 0 && adjType is not ("NORMAL" or "ADJINCREASE" or "ADJDESCREASE"))
                return Results.BadRequest(new { error = "InvoiceAdjType phải là NORMAL | ADJINCREASE | ADJDESCREASE.", errorCode = "VAT_HTCInvoiceCreate_InvalidInvoiceAdjType" });

            var refNo = (dto.RefNo ?? "").Trim().ToUpperInvariant();
            VatInvoice? rootInv = null;
            if (srcCode == "INVOICEREPLACE")
            {
                if (refNo.Length == 0)
                    return Results.BadRequest(new { error = "Hoá đơn thay thế phải chỉ ra mã hoá đơn gốc (RefNo).", errorCode = "VAT_HTCInvoiceCreate_InvalidRefNo" });
                rootInv = await db.VatInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.HTCInvoiceCode == refNo);
                if (rootInv is null) return Results.NotFound(new { error = $"Không tìm thấy hoá đơn gốc {refNo}.", errorCode = "CommonAppData_VAT_HTCInvoiceNotFound", refNo });
            }

            var code = "HDVAT" + DateTime.Now.ToString("yyMMddHHmmss");
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var v2 = new VatInvoice
            {
                OrgId = t.OrgId, HTCInvoiceCode = code, InvoiceIDCode = dto.InvoiceIDCode.Trim(), InvoiceIDType = idType, VAT = dto.VAT is null or < 0 ? 10 : dto.VAT.Value, DealerCode = dto.DealerCode.Trim(), BankCode = dto.BankCode ?? "",
                SourceInvoiceName = dto.SourceInvoiceName ?? "", InvoiceAdjType = dto.InvoiceAdjType ?? "", RootHTCInvoiceNo = dto.RootHTCInvoiceNo ?? "",
                SourceInvoiceCode = srcCode, RefNo = refNo,      // #195
                FlagisHTC = dto.FlagisHTC?.Trim(),   // #348 (nguồn ghi lúc tạo; trước chỉ có ở song sinh VatHtcInvoice)
                CreatedDate = dto.CreatedDate ?? now, CreatedBy = dto.CreatedBy ?? who,   // #Round124 §12
                LogLUDateTime = now, LogLUBy = who,
                VatHTCStatus = "P",
                OS_HDDT_RefNo = dto.OS_HDDT_RefNo,
                PaymentMethodCode = string.IsNullOrWhiteSpace(dto.PaymentMethodCode) ? "CK" : dto.PaymentMethodCode!.Trim().ToUpperInvariant(),
                ValGoodsNotTaxable = 0m, ValGoodsNotChargeTax = 0m,
                ValGoodsVAT5 = 0m, ValVAT5 = 0m,
                ValGoodsVAT10 = 0m, ValVAT10 = 0m,
                TotalValInvoice = 0m, TotalValVAT = 0m, TotalValPmt = 0m,
                CurrencyCode = string.IsNullOrWhiteSpace(dto.CurrencyCode) ? "VND" : dto.CurrencyCode!.Trim().ToUpperInvariant(),
                CurrencyRate = dto.CurrencyRate <= 0 ? 1 : dto.CurrencyRate
            };
            await using var txCr = await db.Database.BeginTransactionAsync();
            db.VatInvoices.Add(v2); await db.SaveChangesAsync();
            foreach (var c in cars)
            {
                var htcVat = c.HTCVAT ?? Math.Round(c.HTCUnitPrice * v2.VAT / 100m, 0);
                db.VatInvoiceCars.Add(new VatInvoiceCar {
                    OrgId = t.OrgId, VatInvoiceId = v2.Id, VIN = c.VIN.Trim().ToUpperInvariant(),
                    ModelCode = c.ModelCode ?? "", SpecCode = c.SpecCode ?? "", EngineNo = c.EngineNo ?? "",
                    BrandName = c.BrandName ?? "", CarType = c.CarType ?? "", InvoiceNoFactory = c.InvoiceNoFactory ?? "",
                    ProductionYear = c.ProductionYear ?? "", HTCUnitPrice = c.HTCUnitPrice, CustomsClearanceDate = c.CustomsClearanceDate,
                    InvoiceNoFactoryDate = c.InvoiceNoFactoryDate, ProductionMonth = c.ProductionMonth ?? "",
                    HTCVAT = htcVat, ActualSpec = c.ActualSpec ?? c.SpecCode ?? "",   // #Round124 §12
                    LogLUDateTime = now, LogLUBy = who
                });
            }
            // 🔴 #195: huỷ hoá đơn GỐC — đúng khối `if (…InvoiceReplace)` của nguồn.
            if (rootInv is not null)
            {
                rootInv.VatHTCStatus = "C";
                rootInv.LogLUDateTime = DateTime.Now;
                rootInv.LogLUBy = who;
            }
            var goods = cars.Sum(c => c.HTCUnitPrice);
            var rate = v2.VAT;
            decimal tax = Math.Round(goods * rate / 100m, 0);
            if (rate == 10m) { v2.ValGoodsVAT10 = goods; v2.ValVAT10 = tax; }
            else if (rate == 5m) { v2.ValGoodsVAT5 = goods; v2.ValVAT5 = tax; }
            else if (rate == 0m) { v2.ValGoodsNotChargeTax = goods; tax = 0m; }   // VAT0: CÓ chịu thuế, suất 0%
            else { v2.ValGoodsNotTaxable = goods; tax = 0m; }                     // NULL: KHÔNG chịu thuế
            v2.TotalValInvoice = goods;
            v2.TotalValVAT = tax;
            v2.TotalValPmt = goods + tax;

            await db.SaveChangesAsync();
            if (rootInv is not null) await HtcInvoiceCarList.RemoveAsync(db, rootInv);   // nguồn gỡ bảng kê của hoá đơn gốc (:4183)
            await txCr.CommitAsync();
            return Results.Ok(new { v2.HTCInvoiceCode, cars = cars.Count, sourceInvoiceCode = srcCode, refNo,
                v2.CreatedDate, v2.CreatedBy,   // #Round124 §12
                v2.TotalValInvoice, v2.TotalValVAT, v2.TotalValPmt,
                amountsDerived = true,
                amountsNote = "Chín cột tiền do MÁY CHỦ tính từ dòng chi tiết; nguồn không lưu chúng và không nhận từ client.",
                notTaxableVsZeroRateNote = "KHÔNG chịu thuế (VATRateCode NULL) và thuế suất 0% (VAT0) là HAI ô khác nhau — nguồn tách riêng.",
                perLineVatRateNotModelled = true,
                perLineNote = "Nguồn gom theo thuế suất TỪNG DÒNG; MiniHTC chưa có cột thuế suất trên dòng nên dùng thuế suất của ĐẦU hoá đơn.",
                cancelledRootInvoice = rootInv?.HTCInvoiceCode });
        }).RequireAuthorization();


        app.MapGet("/api/vatinvoices/{code}/cars", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var v = await db.VatInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.HTCInvoiceCode == code);
            if (v is null) return Results.NotFound(new { error = $"Không tìm thấy hoá đơn {code}.", errorCode = "CommonAppData_VAT_HTCInvoiceNotFound", code });
            var cars = await db.VatInvoiceCars.Where(c => c.OrgId == t.OrgId && c.VatInvoiceId == v.Id)
                .Select(c => new { c.VIN, c.ModelCode, c.SpecCode, c.EngineNo, c.BrandName, c.CarType, c.InvoiceNoFactory, c.ProductionYear, c.HTCUnitPrice, c.CustomsClearanceDate,
                                   c.InvoiceNoFactoryDate, c.ProductionMonth, c.HTCVAT, c.ActualSpec,   // #Round124 §12
                                   c.HTCStatusDetail, c.ApprovedDate, c.ApprovedBy, c.LogLUDateTime, c.LogLUBy }).ToListAsync();   // #194 §12
            return Results.Ok(new { v.HTCInvoiceCode, v.HTCInvoiceNo, v.DealerCode, v.VatHTCStatus, v.SourceInvoiceCode, v.RefNo, v.CreatedDate, v.CreatedBy, count = cars.Count, cars });   // #195 §12 + #Round124 §12
        }).RequireAuthorization();


        app.MapGet("/api/vatinvoices/paymentmethods", () => Results.Ok(new
        {
            methods = paymentMethodNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            note = "Nguồn mặc định CK khi đẩy hoá đơn sang HDDT.",
        })).RequireAuthorization();


        // Danh sách hoá đơn CHỜ ĐẨY sang HDDT: đã duyệt, đã có số hoá đơn, nhưng chưa có mã tra cứu.
        app.MapGet("/api/vatinvoices/hddt-pending", async (AppDbContext db, ITenantContext t, string? dealer) =>
        {
            var qy = db.VatInvoices.Where(x => x.OrgId == t.OrgId
                && x.VatHTCStatus == "F" && x.HTCInvoiceNo != "" && x.OS_HDDT_InvoiceCode == "");
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(x => x.DealerCode == dealer);
            var items = await qy.OrderBy(x => x.Id).Select(x => new
            {
                x.HTCInvoiceCode, x.HTCInvoiceNo, x.InvoiceIDCode, x.HTCInvoiceDate, x.DealerCode,
                x.OS_HDDT_RefNo, x.PaymentMethodCode, x.TotalValInvoice, x.TotalValVAT, x.TotalValPmt,
                x.ValGoodsNotTaxable, x.ValGoodsNotChargeTax, x.ValGoodsVAT5, x.ValVAT5, x.ValGoodsVAT10, x.ValVAT10,
                x.CurrencyCode, x.CurrencyRate,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Nhận MÃ TRA CỨU do hệ HDDT cấp về.
        app.MapPost("/api/vatinvoices/{code}/hddt", async (
            string code, VatHddtDto dto, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var v = await db.VatInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.HTCInvoiceCode == code);
            if (v is null) return Results.NotFound(new { code });

            // Nguồn chỉ đẩy hoá đơn đã có số; hoá đơn chưa duyệt/đã huỷ thì không đẩy.
            if (v.VatHTCStatus != "F")
                return Results.BadRequest(new { error = $"Chỉ đẩy HDDT cho hoá đơn đã duyệt (đang: {v.VatHTCStatus})." });
            if (string.IsNullOrWhiteSpace(v.HTCInvoiceNo))
                return Results.BadRequest(new { error = "Hoá đơn chưa được gán số — chưa đẩy HDDT được." });

            var invCode = (dto.OS_HDDT_InvoiceCode ?? "").Trim();
            if (invCode.Length == 0)
                return Results.BadRequest(new { error = "Chưa có mã tra cứu do hệ HDDT cấp (không được tự sinh)." });
            // Đã có mã tra cứu thì KHÔNG ghi đè — tránh mất vết hoá đơn đã phát hành trên cổng HDDT.
            if (!string.IsNullOrWhiteSpace(v.OS_HDDT_InvoiceCode))
                return Results.BadRequest(new { error = $"Hoá đơn đã có mã tra cứu HDDT ({v.OS_HDDT_InvoiceCode})." });

            v.OS_HDDT_InvoiceCode = invCode;
            if (!string.IsNullOrWhiteSpace(dto.OS_HDDT_RefNo)) v.OS_HDDT_RefNo = dto.OS_HDDT_RefNo!.Trim();
            v.HddtSyncedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { v.HTCInvoiceCode, v.OS_HDDT_InvoiceCode, v.OS_HDDT_RefNo, v.HddtSyncedAt });
        }).RequireAuthorization();


        app.MapGet("/api/vatinvoices/statuses", () => Results.Ok(new
        {
            statuses = vatStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            note = "Mã theo TConst.Stage của nguồn. Nguồn TÁCH 'duyệt' và 'gán số hoá đơn' thành 2 bước.",
        })).RequireAuthorization();


        // 🔴 GÁN SỐ HOÁ ĐƠN — bước RIÊNG của nguồn (Biz.HTC.WH.cs:123182), port cũ gộp vào "issue".
        // Luật quan trọng nhất: **SỐ hoá đơn phải ĐỒNG BIẾN với NGÀY hoá đơn** trong cùng ký hiệu:
        //   - so với hoá đơn có số LIỀN DƯỚI: ngày mới KHÔNG được sớm hơn ngày của nó;
        //   - so với hoá đơn có số LIỀN TRÊN: ngày mới KHÔNG được muộn hơn ngày của nó.
        // Port cũ không có luật này ⇒ phát hành được hoá đơn số lớn mang ngày lùi về trước.
        app.MapPost("/api/vatinvoices/{code}/invoiceno", async (
            string code, VatInvoiceNoDto dto, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var v = await db.VatInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.HTCInvoiceCode == code);
            if (v is null) return Results.NotFound(new { error = $"Không tìm thấy hoá đơn {code}.", errorCode = "CommonAppData_VAT_HTCInvoiceNotFound", code });

            var noStr = (dto.HTCInvoiceNo ?? "").Trim();
            if (noStr.Length == 0) return Results.BadRequest(new { error = "Chưa nhập số hoá đơn.", errorCode = "VAT_HTCInvoiceUpdate_HTCInvoiceNoInvalidLength" });
            if (!decimal.TryParse(noStr, out var noVal))
                return Results.BadRequest(new { error = "Số hoá đơn phải là số (nguồn so sánh bằng giá trị số).", errorCode = "VAT_HTCInvoiceUpdate_HTCInvoiceNoInvalidFormat1" });

            // 🔴 #274 ĐỘ DÀI: nguồn `if (strHTCInvoiceNo.Length < 7) throw ..._HTCInvoiceNoInvalidLength`,
            //   kèm dòng cũ bị comment `//if (strHTCInvoiceNo.Length != 7)` và ghi chú *"20180308 nới luật check số
            //   hoá đơn"* ⇒ luật ĐANG CHẠY là **tối thiểu 7**, KHÔNG phải đúng 7. Port theo dòng đang chạy.
            if (noStr.Length < 7)
                return Results.BadRequest(new { error = "Số hoá đơn phải có ít nhất 7 ký tự.", errorCode = "VAT_HTCInvoiceUpdate_HTCInvoiceNoInvalidLength", htcInvoiceNo = noStr });
            if (dto.HTCInvoiceDate is null) return Results.BadRequest(new { error = "Chưa nhập ngày hoá đơn.", errorCode = "VAT_HTCInvoiceUpdate_HTCInvoiceDate" });
            var idCode = string.IsNullOrWhiteSpace(dto.InvoiceIDCode) ? v.InvoiceIDCode : dto.InvoiceIDCode!.Trim();
            if (string.IsNullOrWhiteSpace(idCode)) return Results.BadRequest(new { error = "Chưa có ký hiệu hoá đơn.", errorCode = "VAT_HTCInvoiceUpdate_HTCInvoiceNoInvalidFormat2" });
            var day = dto.HTCInvoiceDate.Value.Date;

            // 🔴 #274 TRÙNG SỐ HOÁ ĐƠN — nguồn `..._HTCInvoiceNoExist` (:9190). Port cũ thiếu hẳn.
            //   Cùng phạm vi với phép tìm liền kề: cùng ký hiệu + cùng loại + chưa bị huỷ/từ chối.
            var noExists = await db.VatInvoices.AnyAsync(x => x.OrgId == t.OrgId && x.InvoiceIDCode == idCode
                && x.InvoiceIDType == "HTC" && x.HTCInvoiceCode != code && x.HTCInvoiceNo == noStr
                && x.VatHTCStatus != "R" && x.VatHTCStatus != "C");
            if (noExists)
                return Results.BadRequest(new { error = "Số hoá đơn đã tồn tại trong cùng ký hiệu.", errorCode = "VAT_HTCInvoiceUpdate_HTCInvoiceNoExist", htcInvoiceNo = noStr, invoiceIDCode = idCode });

            // Cùng ký hiệu, khác chính nó, đã có số + ngày.
            var siblings = await db.VatInvoices
                .Where(x => x.OrgId == t.OrgId && x.InvoiceIDCode == idCode && x.HTCInvoiceCode != code
                            && x.InvoiceIDType == "HTC"
                            && x.VatHTCStatus != "R" && x.VatHTCStatus != "C"
                            && x.HTCInvoiceNo != "" && x.HTCInvoiceDate != null)
                .Select(x => new { x.HTCInvoiceNo, x.HTCInvoiceDate }).ToListAsync();

            var parsed = siblings
                .Select(x => new { ok = decimal.TryParse(x.HTCInvoiceNo, out var n), no = decimal.TryParse(x.HTCInvoiceNo, out var n2) ? n2 : 0m, date = x.HTCInvoiceDate!.Value.Date })
                .Where(x => x.ok).ToList();

            var canDuoi = parsed.Where(x => x.no < noVal).OrderByDescending(x => x.no).FirstOrDefault();
            if (canDuoi != null && day < canDuoi.date)
                return Results.BadRequest(new { error = $"Ngày hoá đơn ({day:yyyy-MM-dd}) không được sớm hơn ngày của hoá đơn số liền dưới ({canDuoi.no}, {canDuoi.date:yyyy-MM-dd}).", errorCode = "VAT_HTCInvoiceUpdate_HTCInvoiceDate_CanDuoi" });

            var canTren = parsed.Where(x => x.no > noVal).OrderBy(x => x.no).FirstOrDefault();
            if (canTren != null && day > canTren.date)
                return Results.BadRequest(new { error = $"Ngày hoá đơn ({day:yyyy-MM-dd}) không được muộn hơn ngày của hoá đơn số liền trên ({canTren.no}, {canTren.date:yyyy-MM-dd}).", errorCode = "VAT_HTCInvoiceUpdate_HTCInvoiceDate_CanTren" });

            v.HTCInvoiceNo = noStr; v.InvoiceIDCode = idCode; v.HTCInvoiceDate = dto.HTCInvoiceDate;
            await db.SaveChangesAsync();
            return Results.Ok(new { v.HTCInvoiceCode, v.HTCInvoiceNo, v.InvoiceIDCode, v.HTCInvoiceDate, status = v.VatHTCStatus });
        }).RequireAuthorization();


        // 🔴 DUYỆT hoá đơn — CHỈ từ "P" (nguồn: myCheck_VAT_HTCInvoice với strStatusListToCheck = Stage.Pending).
        app.MapPost("/api/vatinvoices/{code}/approve", async (
            string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = code.Trim().ToUpperInvariant();
            var v = await db.VatInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.HTCInvoiceCode == code);
            if (v is null) return Results.NotFound(new { error = $"Không tìm thấy hoá đơn {code}.", errorCode = "CommonAppData_VAT_HTCInvoiceNotFound", code });
            if (v.VatHTCStatus != "P") return Results.BadRequest(new { error = $"Chỉ duyệt được hoá đơn đang chờ duyệt (đang: {v.VatHTCStatus}).", errorCode = "CommonAppData_VAT_HTCInvoiceStatusNotMatched" });
            // 🔴 #194 CASCADE DÒNG CHI TIẾT — nguồn `VAT_HTCInvoiceApproveX` (BizHTC.HDDTIntergration.cs:5562,
            //    **bản máy 150**; md5 laptop `b61052b7` ≠ 150 `2933a7fa`, bản 150 mới hơn 93 dòng ⇒ canonical).
            var whoAp = user.Identity?.Name ?? "system";
            var nowAp = DateTime.Now;
            v.VatHTCStatus = "F";
            v.ApprovedDate = nowAp; v.ApprovedBy = whoAp;
            var carsAp = await db.VatInvoiceCars.Where(c => c.OrgId == t.OrgId && c.VatInvoiceId == v.Id).ToListAsync();
            foreach (var c in carsAp)
            { c.HTCStatusDetail = "F"; c.ApprovedDate = nowAp; c.ApprovedBy = whoAp; c.LogLUDateTime = nowAp; c.LogLUBy = whoAp; }
            await using var txAp = await db.Database.BeginTransactionAsync();
            await db.SaveChangesAsync();
            await HtcInvoiceCarList.ApproveAsync(db, v);
            await txAp.CommitAsync();
            return Results.Ok(new { v.HTCInvoiceCode, status = v.VatHTCStatus, v.ApprovedDate, v.ApprovedBy, detailRows = carsAp.Count });
        }).RequireAuthorization();


        // 🔴 HUỶ DUYỆT — CHỈ từ "F" (nguồn dùng CHUNG hàm với cờ FlagUnapprove; huỷ đưa về Stage.Cancel).
        app.MapPost("/api/vatinvoices/{code}/unapprove", async (
            string code, string? reason, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = code.Trim().ToUpperInvariant();
            var v = await db.VatInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.HTCInvoiceCode == code);
            if (v is null) return Results.NotFound(new { error = $"Không tìm thấy hoá đơn {code}.", errorCode = "CommonAppData_VAT_HTCInvoiceNotFound", code });
            if (v.VatHTCStatus != "F") return Results.BadRequest(new { error = $"Chỉ huỷ được hoá đơn đã duyệt (đang: {v.VatHTCStatus}).", errorCode = "CommonAppData_VAT_HTCInvoiceStatusNotMatched" });
            var whoUn = user.Identity?.Name ?? "system";
            var nowUn = DateTime.Now;
            v.VatHTCStatus = "C";
            if (!string.IsNullOrWhiteSpace(reason)) v.DeleteReason = reason!.Trim();
            v.ApprovedDate = nowUn; v.ApprovedBy = whoUn;
            var carsUn = await db.VatInvoiceCars.Where(c => c.OrgId == t.OrgId && c.VatInvoiceId == v.Id).ToListAsync();
            foreach (var c in carsUn) { c.HTCStatusDetail = "C"; c.LogLUDateTime = nowUn; c.LogLUBy = whoUn; }
            await using var txUn = await db.Database.BeginTransactionAsync();
            await db.SaveChangesAsync();
            await HtcInvoiceCarList.RemoveAsync(db, v);
            await txUn.CommitAsync();
            return Results.Ok(new { v.HTCInvoiceCode, status = v.VatHTCStatus, v.DeleteReason, detailRows = carsUn.Count });
        }).RequireAuthorization();


        // TỪ CHỐI hoá đơn chờ duyệt — nguồn có mã "R" (SQL lọc `not in ('R','C')`).
        app.MapPost("/api/vatinvoices/{code}/reject", async (
            string code, string? reason, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = code.Trim().ToUpperInvariant();
            var v = await db.VatInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.HTCInvoiceCode == code);
            if (v is null) return Results.NotFound(new { error = $"Không tìm thấy hoá đơn {code}.", errorCode = "CommonAppData_VAT_HTCInvoiceNotFound", code });
            if (v.VatHTCStatus != "P") return Results.BadRequest(new { error = $"Chỉ từ chối được hoá đơn đang chờ duyệt (đang: {v.VatHTCStatus}).", errorCode = "CommonAppData_VAT_HTCInvoiceStatusNotMatched" });
            if (string.IsNullOrWhiteSpace(reason)) return Results.BadRequest(new { error = "Từ chối phải ghi lý do.", errorCode = "VAT_HTCInvoiceReject_ReasonBeBlank" });
            v.VatHTCStatus = "R"; v.DeleteReason = reason!.Trim();
            v.ApprovedDate = DateTime.Now; v.ApprovedBy = user.Identity?.Name ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { v.HTCInvoiceCode, status = v.VatHTCStatus, v.DeleteReason });
        }).RequireAuthorization();


        // Xóa/điều chỉnh HĐ đã phát hành: Issued -> Deleted (bắt buộc lý do).
        app.MapPost("/api/vatinvoices/{code}/delete", async (string code, string? reason, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var v = await db.VatInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.HTCInvoiceCode == code);
            if (v is null) return Results.NotFound(new { error = $"Không tìm thấy hoá đơn {code}.", errorCode = "CommonAppData_VAT_HTCInvoiceNotFound", code });
            if (v.VatHTCStatus != "F") return Results.BadRequest(new { error = "Chỉ xóa được hóa đơn đã duyệt/phát hành.", errorCode = "CommonAppData_VAT_HTCInvoiceStatusNotMatched" });
            if (v.SourceInvoiceCode == "INVOICEREPLACE") return Results.BadRequest(new { error = "Không thể xóa hóa đơn thay thế.", errorCode = "VAT_HTCInvoiceDelete_NotDelInvoiceReplace" });
            if (string.IsNullOrWhiteSpace(reason)) return Results.BadRequest(new { error = "Chưa nhập lý do xóa hóa đơn.", errorCode = "VAT_HTCInvoiceDelete_ReasonBeBlank" });
            v.VatHTCStatus = "C"; v.DeleteReason = reason!.Trim();   // nguồn dùng Stage.Cancel
            await using var txDel = await db.Database.BeginTransactionAsync();
            await db.SaveChangesAsync();
            // Xóa hóa đơn điều chỉnh không đụng bảng kê của hóa đơn gốc (VAT_HTCInvoiceDelete chỉ xóa bảng kê cùng mã).
            if (HtcInvoiceCarList.HasList(v.SourceInvoiceCode, v.InvoiceAdjType)) await HtcInvoiceCarList.RemoveAsync(db, v);
            await txDel.CommitAsync();
            return Results.Ok(new { v.HTCInvoiceCode, status = v.VatHTCStatus, v.DeleteReason });
        }).RequireAuthorization();


        // ===== Công văn gia hạn bảo lãnh (GrtClaimExt — port 1:1 FrmMngGrtClaimPM, cụm Bank) =====
        // ===== 🔴 #5866 `FrmQLCVanGiaHan_PhatHanhBL` dùng CHUNG bảng nhưng đòi 13 bộ lọc — route cũ chỉ có 3 =====
        // Nguồn `Pmt_GrtClaimExt_Get` (`SalesService.cs:20602`, dựng WHERE động qua `AddWhereClause`, LIKE trên
        // hầu hết cột) lọc trên 4 bảng: `Pmt_GrtClaimExt` (header), `Pmt_GrtClaimExtDtl` (chi tiết xe),
        // `Guarantee` (ngân hàng), `Car_Car` (số HĐ đại lý qua VIN). Route GET cũ (port cho `FrmMngGrtClaimPM`)
        // chỉ có dealer/no/sign — thêm đủ phần còn lại CHO MÀN NÀY, giữ nguyên route cũ (bổ sung, không phá vỡ).
        // ⚠️ `strPGCDCarId` (lọc CarId trên `Pmt_GrtClaimExtDtl`) nguồn LUÔN truyền "" ở màn này (`txtCarId` bị
        // comment trong `btnSearch_Click`) — KHÔNG port tham số đó riêng, dùng chung `carId` với `strCarID`
        // (tham số THẬT SỰ được dùng, buộc vào `txtCarID`).
        app.MapGet("/api/grtclaimexts", async (AppDbContext db, ITenantContext t, string? dealer, string? no, string? sign,
            DateTime? createdFrom, DateTime? createdTo, DateTime? signDateFrom, DateTime? signDateTo, string? flagisHTC,
            string? carId, string? vin, string? guaranteeNo, string? bankCode, string? bankCodeMonitor,
            string? bankGuaranteeNo, string? dlrContractNo) =>
        {
            var q = db.GrtClaimExts.Where(g => g.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(g => g.DealerCode.Contains(dealer!));   // nguồn LIKE, không "="
            if (!string.IsNullOrWhiteSpace(no)) q = q.Where(g => g.GrtClaimExtNo.Contains(no!));
            if (!string.IsNullOrWhiteSpace(sign)) q = q.Where(g => g.SignStatus == sign);
            if (!string.IsNullOrWhiteSpace(flagisHTC)) q = q.Where(g => g.FlagisHTC == flagisHTC);
            if (createdFrom is not null) q = q.Where(g => g.CreatedAt >= createdFrom);
            if (createdTo is not null) q = q.Where(g => g.CreatedAt <= createdTo);
            if (signDateFrom is not null) q = q.Where(g => g.SignDateTime != null && g.SignDateTime >= signDateFrom);
            if (signDateTo is not null) q = q.Where(g => g.SignDateTime != null && g.SignDateTime <= signDateTo);

            // Bộ lọc nằm ở bảng chi tiết (CarId/VIN/GuaranteeNo) hoặc phải JOIN (Guarantee/Car_VIN) — lọc theo
            // TẬP GrtClaimExtId khớp điều kiện rồi mới AND vào header, đúng ngữ nghĩa "có ít nhất 1 dòng khớp".
            if (!string.IsNullOrWhiteSpace(carId) || !string.IsNullOrWhiteSpace(vin) || !string.IsNullOrWhiteSpace(guaranteeNo)
                || !string.IsNullOrWhiteSpace(bankCode) || !string.IsNullOrWhiteSpace(bankCodeMonitor)
                || !string.IsNullOrWhiteSpace(bankGuaranteeNo) || !string.IsNullOrWhiteSpace(dlrContractNo))
            {
                var dtlQ = db.GrtClaimExtCars.Where(c => c.OrgId == t.OrgId);
                if (!string.IsNullOrWhiteSpace(carId)) dtlQ = dtlQ.Where(c => c.CarId.Contains(carId!));
                if (!string.IsNullOrWhiteSpace(vin)) dtlQ = dtlQ.Where(c => c.VIN.Contains(vin!));
                if (!string.IsNullOrWhiteSpace(guaranteeNo)) dtlQ = dtlQ.Where(c => c.GuaranteeNo.Contains(guaranteeNo!));
                if (!string.IsNullOrWhiteSpace(bankCode) || !string.IsNullOrWhiteSpace(bankCodeMonitor) || !string.IsNullOrWhiteSpace(bankGuaranteeNo))
                {
                    var grtNos = db.Guarantees.Where(x => x.OrgId == t.OrgId
                        && (string.IsNullOrWhiteSpace(bankCode) || x.BankCode == bankCode)
                        && (string.IsNullOrWhiteSpace(bankCodeMonitor) || x.BankCodeMonitor == bankCodeMonitor)
                        && (string.IsNullOrWhiteSpace(bankGuaranteeNo) || (x.BankGrtNo != null && x.BankGrtNo.Contains(bankGuaranteeNo!))))
                        .Select(x => x.GrtNo);
                    dtlQ = dtlQ.Where(c => grtNos.Contains(c.GuaranteeNo));
                }
                if (!string.IsNullOrWhiteSpace(dlrContractNo))
                {
                    var vins = db.CarVinMasters.Where(x => x.OrgId == t.OrgId && x.DlrCtrNo != null && x.DlrCtrNo.Contains(dlrContractNo!)).Select(x => x.VIN);
                    dtlQ = dtlQ.Where(c => vins.Contains(c.VIN));
                }
                var matchedIds = dtlQ.Select(c => c.GrtClaimExtId).Distinct();
                q = q.Where(g => matchedIds.Contains(g.Id));
            }

            var items = await q.OrderByDescending(g => g.Id).Take(500).Select(g => new
            {
                g.GrtClaimExtNo, g.DealerCode, g.BankCode, g.NumberOfGuaranteeExt, g.TotalCarNoStart, g.SignStatus, g.FileName, g.SignDateTime, g.SignBy, g.CreatedAt, g.CreatedBy,
                g.Remark, g.CancelDateTime, g.CancelBy, g.LUDateTime, g.LUBy,   // #191 §12: cột mới phải chiếu ở CẢ GET
                g.LogLUDateTime, g.LogLUBy,   // #1451 §12
                g.FlagisHTC,   // #5866 §12
                cars = db.GrtClaimExtCars.Count(c => c.OrgId == t.OrgId && c.GrtClaimExtId == g.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/grtclaimexts", async (GrtClaimExtDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Chưa chọn đại lý." });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Chưa có xe gia hạn bảo lãnh." });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bị trùng!" });
            var no = "CVGH" + DateTime.Now.ToString("yyMMddHHmmss");
            var g2 = new GrtClaimExt { OrgId = t.OrgId, GrtClaimExtNo = no, DealerCode = dto.DealerCode.Trim(), BankCode = dto.BankCode?.Trim(), NumberOfGuaranteeExt = dto.NumberOfGuaranteeExt <= 0 ? 1 : dto.NumberOfGuaranteeExt, TotalCarNoStart = cars.Count, SignStatus = "P" };
            // #191 parity: nguồn `_SaveX_New20200522` ghi kèm CreatedBy/Remark/LU*/LogLU* ngay khi tạo.
            var whoNew = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var nowNew = DateTime.Now;
            g2.CreatedBy = whoNew; g2.Remark = (dto.Remark ?? "").Trim();
            g2.LUDateTime = nowNew; g2.LUBy = whoNew; g2.LogLUDateTime = nowNew; g2.LogLUBy = whoNew;
            db.GrtClaimExts.Add(g2); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.GrtClaimExtCars.Add(new GrtClaimExtCar { OrgId = t.OrgId, GrtClaimExtId = g2.Id, CarId = c.CarId ?? "", VIN = c.VIN.Trim().ToUpperInvariant(), GuaranteeNo = c.GuaranteeNo ?? "", SignStatusDtl = "P" });
            await db.SaveChangesAsync();
            return Results.Ok(new { g2.GrtClaimExtNo, g2.BankCode, cars = cars.Count });
        }).RequireAuthorization();


        app.MapGet("/api/grtclaimexts/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.GrtClaimExts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GrtClaimExtNo == no);
            if (g is null) return Results.NotFound(new { no });
            var cars = await db.GrtClaimExtCars.Where(c => c.OrgId == t.OrgId && c.GrtClaimExtId == g.Id)
                .Select(c => new { c.CarId, c.VIN, c.GuaranteeNo, c.SignStatusDtl, c.LogLUDateTime, c.LogLUBy }).ToListAsync();
            return Results.Ok(new { g.GrtClaimExtNo, g.DealerCode, g.BankCode, g.NumberOfGuaranteeExt, g.TotalCarNoStart, g.SignStatus, g.FileName, g.SignDateTime, g.SignBy, g.CreatedAt, g.CreatedBy,
                g.Remark, g.CancelDateTime, g.CancelBy, g.LUDateTime, g.LUBy,   // #1450 §12
                g.LogLUDateTime, g.LogLUBy,   // #1451 §12
                count = cars.Count, cars });
        }).RequireAuthorization();


        // Ký công văn gia hạn (upload file đã ký). Guard idempotent theo FileName (đã ký thì không ký lại).
        app.MapPost("/api/grtclaimexts/{no}/sign", async (string no, GrtClaimExtSignDto body, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.GrtClaimExts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GrtClaimExtNo == no);
            if (g is null) return Results.NotFound(new { no });
            if (string.IsNullOrWhiteSpace(body.FileName)) return Results.BadRequest(new { error = "Chưa có file ký." });
            if (!string.IsNullOrWhiteSpace(g.FileName)) return Results.BadRequest(new { error = "Công văn đã được ký (đã có file), không ký lại." });
            // 🔴 #191: nguồn `_SignX`(3201) đặt `GrtClaimExtStatus = Approved ("A")` — KHÔNG phải "S";
            //    ghi kèm `SignBy`, `Remark`, `LU*`, `LogLU*`, và `GrtClaimExtStatusDtl` của CHI TIẾT theo header.
            //    (Guard trạng thái của nguồn ở đây cũng CHẾT CÂM — xem ghi chú ở `/cancel`; giữ guard idempotent
            //     theo FileName mà port cũ đã có, vì nó chặn thật.)
            var whoSign = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var nowSign = DateTime.Now;
            g.FileName = body.FileName.Trim(); g.SignDateTime = nowSign; g.SignBy = whoSign; g.SignStatus = "A";
            g.Remark = (body.Remark ?? g.Remark ?? "").Trim();
            g.LUDateTime = nowSign; g.LUBy = whoSign; g.LogLUDateTime = nowSign; g.LogLUBy = whoSign;
            var cars = await db.GrtClaimExtCars.Where(c => c.OrgId == t.OrgId && c.GrtClaimExtId == g.Id).ToListAsync();
            foreach (var c in cars) { c.SignStatusDtl = "A"; c.LogLUDateTime = nowSign; c.LogLUBy = whoSign; }
            await db.SaveChangesAsync();
            return Results.Ok(new { g.GrtClaimExtNo, signStatus = g.SignStatus, g.FileName, signedCars = cars.Count });
        }).RequireAuthorization();


        // ===== #191 Huỷ công văn gia hạn bảo lãnh — `Pmt_GrtClaimExt_Cancel` (LỆNH CÒN THIẾU HẲN) =====
        // Nguồn: `TERP.BizHTC/Biz.HTC.PaymentGrtExt.cs` — `_CancelX`(4159) / `_Cancel`(4379);
        //   họ hàng: `_SaveX_New20200522`(1297) · `_SaveX_New20201210`(2007) · `_SignX`(3201) · `_CheckDB`(25).
        // BƯỚC 3B: md5 CẢ FILE `fc962972` KHỚP 2 máy — dù TÊN THƯ MỤC KHÁC NHAU
        //   (laptop: `ERP.V15.DataWH.Release.20220125` · máy 150: `ERP.V15.DataWH.Release.2025`).
        //
        // 🔴 TWIN (loại mới): HAI đường ghi cùng bảng dùng HAI phiên bản `SaveX` KHÁC NHAU, **cả hai đều LIVE**:
        //   · nhập tay  : WS64 `Pmt_GrtClaimExt_Save_New20200522` → `_SaveX_New20200522`;
        //   · tự sinh   : WS64 `Pmt_GrtClaimExt_GenAuto_New20201210` → `_GenAutoX_New20201210` → `_SaveX_New20201210`.
        //   ⇒ "hàm version cao hơn = hàm sống" là SAI ở đây; phải trace THEO TỪNG ĐƯỜNG.
        //   Cả cụm `Pmt_GrtClaimExt_*` CHỈ có ở WS 64-bit; WS 32-bit không có lệnh nào.
        //
        // 🔴 GUARD CHẾT CÂM CỦA NGUỒN (giữ nguyên hành vi, chỉ ghi rõ — cùng cách xử lý ở #189):
        //   `_CheckDB(..., strFlagExistToCheck, strStatusListToCheck, ...)`: tham số 1 CHỈ so với `Flag.Active`("1")
        //   / `Flag.Inactive`("0"); tham số 2 mới là danh sách trạng thái. `_CancelX`(4211) truyền
        //   `GrtClaimExtStatus.Approved`("A") vào **tham số 1** và để tham số 2 RỖNG ⇒ không nhánh nào khớp
        //   ⇒ **không kiểm gì cả**: huỷ được ở MỌI trạng thái, và cũng KHÔNG kiểm bản ghi có tồn tại.
        //   `_SignX`(3259) mắc y hệt với `Pending`("P"). Cách dùng ĐÚNG (`Flag.Yes`) nằm ở 3532 và 3922.
        //   ⇒ Port giữ đúng hành vi nguồn: KHÔNG chặn theo trạng thái. (NotFound ở đây là do tra cứu bản ghi,
        //     không phải guard của nguồn.)
        //
        // 🔴 TAXONOMY (`TConst.GrtClaimExtStatus`, Const.Main.DMS40.cs:81): `P` Pending → `A` Approved → `C` Cancel.
        //   Port cũ dùng `"S"` cho ĐÃ KÝ — SAI TỪ VỰNG (không có "S" trong nguồn); đã đổi + migration `S → A`.
        // Nguồn ghi khi huỷ: `GrtClaimExtStatus="C"`, `Remark`, `CancelDateTime`, `CancelBy`, `LUDateTime/LUBy`,
        //   `LogLUDateTime/LogLUBy`; và **cập nhật CHI TIẾT** `Pmt_GrtClaimExtDtl.GrtClaimExtStatusDtl = "C"`
        //   + `LogLUDateTime/LogLUBy` (join qua `GrtClaimExtNo`). Ghi song song `_dbMain` và `_dbWH` (nợ dual-write).
        app.MapPost("/api/grtclaimexts/{no}/cancel", async (string no, GrtClaimExtCancelDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.GrtClaimExts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GrtClaimExtNo == no);
            if (g is null) return Results.NotFound(new { no });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            g.SignStatus = "C";                       // cột `GrtClaimExtStatus` của nguồn
            g.Remark = (dto.Remark ?? "").Trim();     // nguồn ghi ĐÈ Remark bằng chuỗi truyền vào (kể cả rỗng)
            g.CancelDateTime = now; g.CancelBy = who;
            g.LUDateTime = now; g.LUBy = who;
            g.LogLUDateTime = now; g.LogLUBy = who;

            var cars = await db.GrtClaimExtCars.Where(c => c.OrgId == t.OrgId && c.GrtClaimExtId == g.Id).ToListAsync();
            foreach (var c in cars) { c.SignStatusDtl = "C"; c.LogLUDateTime = now; c.LogLUBy = who; }

            await db.SaveChangesAsync();
            return Results.Ok(new { g.GrtClaimExtNo, status = g.SignStatus, g.Remark, g.CancelDateTime, g.CancelBy, cancelledCars = cars.Count });
        }).RequireAuthorization();


        // Xóa công văn gia hạn (port 1:1 FrmQLCVanGiaHan_PhatHanhBL btnDelete_Click) — chỉ khi SignStatus=P (chưa ký).
        app.MapDelete("/api/grtclaimexts/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.GrtClaimExts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GrtClaimExtNo == no);
            if (g is null) return Results.NotFound(new { no });
            if (g.SignStatus != "P") return Results.BadRequest(new { error = "Trạng thái công văn không hợp lệ!" });
            db.GrtClaimExtCars.RemoveRange(db.GrtClaimExtCars.Where(c => c.OrgId == t.OrgId && c.GrtClaimExtId == g.Id));
            db.GrtClaimExts.Remove(g);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no });
        }).RequireAuthorization();


        // #5612 — ĐÃ XOÁ `SupportRecord`/`SupportPatchLog` (bảng tự tạo gộp giá/ngày giao/mã NVBH/mã NH vào
        // 1 record khoá theo VIN). Cả 4 trường ĐÃ CÓ route riêng, đúng khoá, đúng guard, đúng bảng lịch sử
        // TỪ TRƯỚC (grep xác nhận code vẫn còn, không phải xoá nhầm):
        //   - Price        → `POST /api/dealdetail/update-price` (DealerDealDetail.Price, khoá DealNo+CarId,
        //                     guard VIN tồn tại, log `DlsDealDetailHisUpdPrice`).
        //   - DeliveryDate → `POST /api/cardeliverydate/update` (DealerDealDetail.DeliveryDate).
        //   - BankCode     → `POST /api/deals/update-bankcode` (DealerDeal.BankCode, guard DealerCodeBuyer rỗng,
        //                     log `DealUpdBankCodeHis`) — KHÁC HẲN `Dlr_Contract.BankCode` (xem dưới).
        //   - SalesManCode → `POST /api/dlrcontracts/{no}/patch` field=bankCode|salesType|salesManCode
        //                     (Dlr_Contract, log `DlrContractUpd{BankCode,SalesType,SMCode}His` riêng từng trường).
        // SupportRecord GHÉP NHẦM 2 THỰC THỂ KHÁC NHAU làm một (BankCode của `DealerDeal` != BankCode của
        // `DlrContract`), khoá sai (VIN thay vì DealNo/DlrContractNo+CarId), KHÔNG guard gì — mẫu "2 nguồn sự
        // thật" lần thứ 7 (sau #4301/#4901/#4988/#5119/#5187/#5420). `wwwroot/support.html` là UI DUY NHẤT gọi
        // route cũ — đã viết lại thành trang ghi chú trỏ sang 4 route thật (chưa có UI riêng cho các route đó).

        // ===== Đề nghị thế chấp xe (ReqMortgage — port 1:1 FrmNewRM_ReqMortgage + FrmMngRM_ReqMortgage, Sales/Payment) =====
        app.MapGet("/api/reqmortgages", async (AppDbContext db, ITenantContext t, string? bank, string? no, string? status) =>
        {
            var q = db.ReqMortgages.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(bank)) q = q.Where(r => r.MortageBankCode == bank);
            if (!string.IsNullOrWhiteSpace(no)) q = q.Where(r => r.ReqRMNo.Contains(no!));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
            var items = await q.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.ReqRMNo, r.MortageBankCode, r.DealerCode, r.Status, r.MortageDate, r.CreatedAt, r.ApprovedAt,
                // #140 parity RM_ReqMortgage.
                r.CreatedBy, r.LUDateTime, r.LUBy, r.ApprovedBy, r.FinishedAt, r.FinishBy, r.Remark, r.LogLUDateTime, r.LogLUBy,
                cars = db.ReqMortgageCars.Count(c => c.OrgId == t.OrgId && c.ReqMortgageId == r.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/reqmortgages", async (ReqMortgageDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.MortageBankCode)) return Results.BadRequest(new { error = "RM_ReqMortgage_Create_InvalidReqRMNo" });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "RM_ReqMortgage_Create_TableDetailBeBlank" });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "RM_ReqMortgage_Create_DuplicateKeyDetail", key = dupe.Key });
            var no = "RM" + DateTime.Now.ToString("yyMMddHHmmss");
            var whoRM = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var nowRM = DateTime.Now;
            var r2 = new ReqMortgage { OrgId = t.OrgId, ReqRMNo = no, MortageBankCode = dto.MortageBankCode.Trim(), DealerCode = dto.DealerCode ?? "", MortageDate = dto.MortageDate, Status = "P",
                // #140 parity RM_ReqMortgage.
                CreatedBy = whoRM, LUDateTime = nowRM, LUBy = whoRM, Remark = dto.Remark, LogLUDateTime = nowRM, LogLUBy = whoRM };
            db.ReqMortgages.Add(r2); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.ReqMortgageCars.Add(new ReqMortgageCar { OrgId = t.OrgId, ReqMortgageId = r2.Id, VIN = c.VIN.Trim().ToUpperInvariant(), ModelCode = c.ModelCode ?? "", EngineNo = c.EngineNo ?? "", CQNo = c.CQNo ?? "", CONo = c.CONo ?? "", DeclarationNo = c.DeclarationNo ?? "", CODate = c.CODate,
                    RMDtlStatus = "P",
                    // #140 parity RM_ReqMortgageDtl. ReqDMNo cố ý ĐỂ TRỐNG: nguồn gán DBNull khi tạo,
                    // chỉ điền khi có đề nghị giải chấp duyệt lên xe này (GiaiChap.cs:988).
                    CarId = c.CarId, DealerCode = c.DealerCode ?? dto.DealerCode, Remark = c.Remark,
                    MMSDocReqIdx = c.MMSDocReqIdx, OrderNoMnfPlMMS = c.OrderNoMnfPlMMS,
                    LogLUDateTime = nowRM, LogLUBy = whoRM });
            await db.SaveChangesAsync();
            return Results.Ok(new { r2.ReqRMNo, cars = cars.Count });
        }).RequireAuthorization();


        app.MapGet("/api/reqmortgages/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.ReqMortgages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqRMNo == no);
            if (r is null) return Results.NotFound(new { error = "RM_ReqMortgage_CheckDB_ReqMortgageNotFound", no });
            var cars = await db.ReqMortgageCars.Where(c => c.OrgId == t.OrgId && c.ReqMortgageId == r.Id)
                .Select(c => new { c.VIN, c.ModelCode, c.EngineNo, c.CQNo, c.CONo, c.DeclarationNo, c.CODate,
                    c.RMDtlStatus, c.MortageBankCode, c.MortageStartDate, c.RedeemDate, c.ApprovedDate, c.ApprovedBy,
                    // #140 parity RM_ReqMortgageDtl.
                    c.CarId, c.DealerCode, c.FinishDate, c.FinishBy, c.ReqDMNo, c.Remark, c.MMSDocReqIdx, c.OrderNoMnfPlMMS, c.LogLUDateTime, c.LogLUBy }).ToListAsync();
            return Results.Ok(new { r.ReqRMNo, r.MortageBankCode, r.DealerCode, r.Status, r.MortageDate, r.CreatedAt, r.ApprovedAt,
                r.CreatedBy, r.LUDateTime, r.LUBy, r.ApprovedBy, r.FinishedAt, r.FinishBy, r.Remark, r.LogLUDateTime, r.LogLUBy,   // #1361 §12
                count = cars.Count, cars });
        }).RequireAuthorization();


        app.MapPost("/api/reqmortgages/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t) =>
        {
            if (action is not ("approve" or "cancel")) return Results.BadRequest(new { error = "action = approve|cancel" });
            no = no.Trim().ToUpperInvariant();
            var r = await db.ReqMortgages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqRMNo == no);
            if (r is null) return Results.NotFound(new { error = "RM_ReqMortgage_CheckDB_ReqMortgageNotFound", no });
            if (r.Status != "P") return Results.BadRequest(new { error = "RM_ReqMortgage_CheckDB_RMStatusNotMatched" });
            if (action == "approve")
            {
                r.Status = "A"; r.ApprovedAt = DateTime.Now;
                // ⚠️ Lối tắt: nguồn duyệt TỪNG VIN (xem /approve-vin). Ở đây đồng bộ mọi dòng cho nhất quán.
                foreach (var c in await db.ReqMortgageCars.Where(c => c.OrgId == t.OrgId && c.ReqMortgageId == r.Id).ToListAsync())
                {
                    if (c.RMDtlStatus != "P") continue;
                    c.RMDtlStatus = "A"; c.ApprovedDate = DateTime.Now;
                    c.MortageStartDate = DateTime.Now.Date;          // nguồn: MortageStartDate = ngày duyệt
                    c.MortageBankCode = r.MortageBankCode;
                }
            }
            else r.Status = "C";
            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReqRMNo, r.Status });
        }).RequireAuthorization();


        // 🔴 DUYỆT THẾ CHẤP THEO TỪNG VIN — đúng chiều nguồn (BizHTC.GiaiChap.cs:1370-1388).
        // Nguồn ghi cho DÒNG: RMDtlStatus="A" + ApprovedDate/By + **MortageStartDate = ngày duyệt** + MortageBankCode.
        app.MapPost("/api/reqmortgages/{no}/approve-vin", async (
            string no, string vin, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var v = (vin ?? "").Trim().ToUpperInvariant();
            if (v.Length == 0) return Results.BadRequest(new { error = "Chưa chọn VIN cần duyệt." });
            var r = await db.ReqMortgages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqRMNo.ToUpper() == no);
            if (r is null) return Results.NotFound(new { error = "RM_ReqMortgage_CheckDB_ReqMortgageNotFound", no });
            var line = await db.ReqMortgageCars
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqMortgageId == r.Id && x.VIN.ToUpper() == v);
            if (line is null) return Results.NotFound(new { error = "RM_ReqMortgageDtl_CheckDB_ReqMortgageDtlNotFound", no, vin = v });
            // Guard nguồn (RM_ReqMortgageDtl_CheckDB với RMDtlStatusListToCheck = Pending).
            if (line.RMDtlStatus != "P")
                return Results.BadRequest(new { error = "RM_ReqMortgageDtl_CheckDB_RMDtlStatusNotMatched" });

            var now = DateTime.Now;
            line.RMDtlStatus = "A";
            line.ApprovedDate = now; line.ApprovedBy = user.Identity?.Name ?? "system";
            line.MortageStartDate = now.Date;
            line.MortageBankCode = r.MortageBankCode;

            var stillPending = await db.ReqMortgageCars
                .CountAsync(x => x.OrgId == t.OrgId && x.ReqMortgageId == r.Id && x.RMDtlStatus == "P" && x.Id != line.Id);
            if (stillPending == 0 && r.Status == "P") { r.Status = "A"; r.ApprovedAt = now; }

            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReqRMNo, vin = v, lineStatus = line.RMDtlStatus, headerStatus = r.Status,
                line.MortageStartDate, remainingPending = stillPending });
        }).RequireAuthorization();


        // 🔴 XOÁ DÒNG VIN CHỜ DUYỆT — port 1:1 `RM_ReqMortgageDtl_Delete` → `_DeleteX`
        // (BizHTC.GiaiChap.cs:1587/1703, caller FrmMngRM_ReqMortgage.cs:628). Nguồn: header phải "P"
        // (RM_ReqMortgage_CheckDB Pending) + mỗi dòng VIN phải "P" (RM_ReqMortgageDtl_CheckDB Pending)
        // rồi xoá hẳn dòng đó; nếu sau khi xoá KHÔNG còn dòng nào cho header, xoá luôn header.
        app.MapPost("/api/reqmortgages/{no}/delete-cars", async (
            string no, ReqMortgageDeleteCarsDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var vins = (dto.Vins ?? new()).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim().ToUpperInvariant()).Distinct().ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "RM_ReqMortgageDtl_Delete_TableDetailBeBlank" });
            var r = await db.ReqMortgages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqRMNo.ToUpper() == no);
            if (r is null) return Results.NotFound(new { error = "RM_ReqMortgage_CheckDB_ReqMortgageNotFound", no });
            if (r.Status != "P") return Results.BadRequest(new { error = "RM_ReqMortgage_CheckDB_RMStatusNotMatched" });

            var lines = await db.ReqMortgageCars.Where(x => x.OrgId == t.OrgId && x.ReqMortgageId == r.Id && vins.Contains(x.VIN.ToUpper())).ToListAsync();
            var missing = vins.Except(lines.Select(l => l.VIN.ToUpper())).ToList();
            if (missing.Count > 0) return Results.NotFound(new { error = "RM_ReqMortgageDtl_CheckDB_ReqMortgageDtlNotFound", missing });
            var bad = lines.FirstOrDefault(l => l.RMDtlStatus != "P");
            if (bad is not null) return Results.BadRequest(new { error = "RM_ReqMortgageDtl_CheckDB_RMDtlStatusNotMatched", vin = bad.VIN });

            db.ReqMortgageCars.RemoveRange(lines);
            await db.SaveChangesAsync();

            var remaining = await db.ReqMortgageCars.CountAsync(x => x.OrgId == t.OrgId && x.ReqMortgageId == r.Id);
            var headerDeleted = false;
            if (remaining == 0) { db.ReqMortgages.Remove(r); await db.SaveChangesAsync(); headerDeleted = true; }

            return Results.Ok(new { no, deleted = lines.Count, remaining, headerDeleted });
        }).RequireAuthorization();


        app.MapGet("/api/reqmortgages/statuses", () => Results.Ok(new
        {
            statuses = new[] {
                new { code = "P", name = "Chờ duyệt" },
                new { code = "A", name = "Đang thế chấp" },
                new { code = "F", name = "Đã giải chấp" },
                new { code = "C", name = "Đã huỷ" } },
            note = "Giải chấp KHÔNG làm ở đây — duyệt đề nghị giải chấp (/api/reqredeems/{no}/approve-vin) sẽ đóng dòng thế chấp về 'F' và ghi RedeemDate.",
        })).RequireAuthorization();


        // ===== Yêu cầu chứng từ QC/xuất xưởng (QcDocReq — port 1:1 FrmMngQCDocReq, Sales/HTMV) =====
        app.MapGet("/api/qcdocreqs", async (AppDbContext db, ITenantContext t, string? no, string? status) =>
        {
            var q = db.QcDocReqs.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(no)) q = q.Where(r => r.DocReqNo.Contains(no!));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.DocReqStatus == status);
            var items = await q.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.DocReqNo, r.CreateBy, r.DocReqStatus, r.CreateDTime, r.ApprDTime, r.ApprBy, r.Remark, r.LogLUDTime, r.LogLUBy,   // #372
                cars = db.QcDocReqCars.Count(c => c.OrgId == t.OrgId && c.QcDocReqId == r.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/qcdocreqs", async (QcDocReqDto dto, AppDbContext db, ITenantContext t) =>
        {
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Chưa có xe yêu cầu chứng từ." });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bị trùng!" });
            var no = "QCDR" + DateTime.Now.ToString("yyMMddHHmmss");
            var r2 = new QcDocReq { OrgId = t.OrgId, DocReqNo = no, CreateBy = dto.CreateBy ?? "system", DocReqStatus = "PENDING",
                Remark = string.IsNullOrWhiteSpace(dto.Remark) ? null : dto.Remark.Trim(), LogLUDTime = DateTime.Now, LogLUBy = dto.CreateBy ?? "system" };   // #372
            db.QcDocReqs.Add(r2); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.QcDocReqCars.Add(new QcDocReqCar { OrgId = t.OrgId, QcDocReqId = r2.Id, OrderNo = c.OrderNo ?? "", ModelCode = c.ModelCode ?? "", SpecCode = c.SpecCode ?? "", ColorCode = c.ColorCode ?? "", VIN = c.VIN.Trim().ToUpperInvariant(), EngineNo = c.EngineNo ?? "", OriginNo = c.OriginNo ?? "", FGFormNo = c.FGFormNo ?? "", QCNo = c.QCNo ?? "", ClearanceFormNo = c.ClearanceFormNo ?? "", DocDeliverTypeCode = c.DocDeliverTypeCode ?? "", DocReqDtlStatus = "PENDING", FlagChangedFGFormNo = c.FlagChangedFGFormNo,
                    OrdMonth = c.OrdMonth ?? "", SpecDescription = c.SpecDescription ?? "", ColorNameVN = c.ColorNameVN ?? "", FGFormDate = c.FGFormDate, IssueDate = c.IssueDate, ClearanceFormDate = c.ClearanceFormDate, PDIDate = c.PDIDate });   // #5900
            await db.SaveChangesAsync();
            return Results.Ok(new { r2.DocReqNo, cars = cars.Count });
        }).RequireAuthorization();


        app.MapGet("/api/qcdocreqs/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.QcDocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo == no);
            if (r is null) return Results.NotFound(new { no });
            var cars = await db.QcDocReqCars.Where(c => c.OrgId == t.OrgId && c.QcDocReqId == r.Id)
                .Select(c => new { c.OrderNo, c.ModelCode, c.SpecCode, c.ColorCode, c.VIN, c.EngineNo, c.OriginNo, c.FGFormNo, c.QCNo, c.ClearanceFormNo, c.DocReqDtlStatus, c.DocDeliverTypeCode, c.FlagChangedFGFormNo, /*merge session-a*/
                    c.OrdMonth, c.SpecDescription, c.ColorNameVN, c.FGFormDate, c.IssueDate, c.ClearanceFormDate, c.PDIDate }).ToListAsync();   // #5900
            return Results.Ok(new { r.DocReqNo, r.DocReqStatus, count = cars.Count, cars, r.CreateBy, r.CreateDTime, r.ApprDTime /*merge session-a*/  });
        }).RequireAuthorization();


        app.MapPost("/api/qcdocreqs/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve" or "cancel")) return Results.BadRequest(new { error = "action = approve|cancel" });
            no = no.Trim().ToUpperInvariant();
            var r = await db.QcDocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo == no);
            if (r is null) return Results.NotFound(new { no });
            if (r.DocReqStatus != "PENDING") return Results.BadRequest(new { error = action == "approve" ? "Yêu cầu không ở trạng thái chờ duyệt." : "Không thể hủy yêu cầu này." });
            r.DocReqStatus = action == "approve" ? "APPROVE" : "CANCEL";
            var whoQc = user.Identity?.Name ?? "system";
            if (action == "approve") { r.ApprDTime = DateTime.Now; r.ApprBy = whoQc; }   // #372 TblQC_DocReq.ApprDTime/ApprBy
            r.LogLUDTime = DateTime.Now; r.LogLUBy = whoQc;
            var cars = await db.QcDocReqCars.Where(c => c.OrgId == t.OrgId && c.QcDocReqId == r.Id).ToListAsync();
            foreach (var c in cars) c.DocReqDtlStatus = r.DocReqStatus;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.DocReqNo, status = r.DocReqStatus, cars = cars.Count });
        }).RequireAuthorization();


        // ===== Đơn hàng nâng cấp (UpgradeOrder — port 1:1 FrmUpgradeOrder + FrmUpgradeMngOrderHtc, Sales/Upgrade) =====
        app.MapGet("/api/upgradeorders", async (AppDbContext db, ITenantContext t, string? dealer, string? month, string? type, string? status) =>
        {
            var q = db.UpgradeOrders.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(o => o.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(month)) q = q.Where(o => o.OrderMonth == month);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(o => o.OrderType == type);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(o => o.Status == status);
            var items = await q.OrderByDescending(o => o.Id).Take(500).Select(o => new
            {
                o.OrderNo, o.DealerCode, o.OrderMonth, o.OrderType, o.OrderPolicy, o.TotalQty, o.Status, o.CreatedAt, o.ApprovedAt,
                lines = db.UpgradeOrderLines.Count(l => l.OrgId == t.OrgId && l.UpgradeOrderId == o.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/upgradeorders", async (UpgradeOrderDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.OrderType)) return Results.BadRequest(new { error = "Chưa chọn loại đơn hàng!" });
            if (string.IsNullOrWhiteSpace(dto.OrderPolicy)) return Results.BadRequest(new { error = "Chưa chọn chính sách đơn hàng!" });
            if (string.IsNullOrWhiteSpace(dto.OrderMonth)) return Results.BadRequest(new { error = "Chưa nhập tháng đơn hàng!" });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.ModelCode) && l.Quantity > 0).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Lưới đơn hàng trống!" });
            var no = "UPO" + DateTime.Now.ToString("yyMMddHHmmss");
            var o2 = new UpgradeOrder { OrgId = t.OrgId, OrderNo = no, DealerCode = dto.DealerCode ?? "", OrderMonth = dto.OrderMonth.Trim(), OrderType = dto.OrderType.Trim(), OrderPolicy = dto.OrderPolicy.Trim(), Status = "Draft", TotalQty = lines.Sum(l => l.Quantity) };
            db.UpgradeOrders.Add(o2); await db.SaveChangesAsync();
            foreach (var l in lines)
                db.UpgradeOrderLines.Add(new UpgradeOrderLine { OrgId = t.OrgId, UpgradeOrderId = o2.Id, ModelCode = l.ModelCode.Trim(), SpecCode = l.SpecCode ?? "", ColorCode = l.ColorCode ?? "", Quantity = l.Quantity, PromotionModel = l.PromotionModel ?? "", DiscountAmount = l.DiscountAmount });
            await db.SaveChangesAsync();
            return Results.Ok(new { o2.OrderNo, lines = lines.Count, totalQty = o2.TotalQty });
        }).RequireAuthorization();


        app.MapGet("/api/upgradeorders/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.UpgradeOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderNo == no);
            if (o is null) return Results.NotFound(new { no });
            var lines = await db.UpgradeOrderLines.Where(l => l.OrgId == t.OrgId && l.UpgradeOrderId == o.Id)
                .Select(l => new { l.ModelCode, l.SpecCode, l.ColorCode, l.Quantity, l.PromotionModel, l.DiscountAmount }).ToListAsync();
            return Results.Ok(new { o.OrderNo, o.DealerCode, o.OrderMonth, o.OrderType, o.OrderPolicy, o.TotalQty, o.Status, o.CreatedAt, o.ApprovedAt, count = lines.Count, lines });   // #1398 §12
        }).RequireAuthorization();


        app.MapPost("/api/upgradeorders/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t) =>
        {
            if (action is not ("approve" or "reject")) return Results.BadRequest(new { error = "action = approve|reject" });
            no = no.Trim().ToUpperInvariant();
            var o = await db.UpgradeOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderNo == no);
            if (o is null) return Results.NotFound(new { no });
            if (o.Status != "Draft") return Results.BadRequest(new { error = "Đơn hàng không ở trạng thái chờ duyệt." });
            o.Status = action == "approve" ? "Approved" : "Rejected";
            if (action == "approve") o.ApprovedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { o.OrderNo, o.Status });
        }).RequireAuthorization();


        // ===== Tính chi phí tài chính / chiết khấu TT (FnExpCalc — port 1:1 FrmDMS40_2019_FnExp_Calc, Sales/Upgrade2019) =====
        app.MapGet("/api/fnexpcalcs", async (AppDbContext db, ITenantContext t, string? dealer, string? caNo, string? status) =>
        {
            var q = db.FnExpCalcs.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(c => c.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(caNo)) q = q.Where(c => c.CaNo.Contains(caNo!));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(c => c.Status == status);
            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new
            {
                c.CaNo, c.DealerCode, c.FnExpPercent, c.TotalFnExp, c.Status, c.DlrSignStatus, c.HTCSignStatus, c.FnExpStatus, c.CreatedAt, c.ApprovedAt,
                lines = db.FnExpCalcLines.Count(l => l.OrgId == t.OrgId && l.FnExpCalcId == c.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/fnexpcalcs", async (FnExpCalcDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Chưa chọn đại lý." });
            if (dto.FnExpPercent <= 0) return Results.BadRequest(new { error = "Lãi suất CPTC phải > 0." });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.CarId)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Chưa có xe để tính chi phí tài chính." });
            var rate = dto.FnExpPercent;
            // Chi phi TC 1 dong = (coc*ngayCoc + BL*ngayBL) * laiSuat%/nam / 360 (nguon 0.41.CalcFnExp.cs:981-990), lam tron dong.
            decimal CalcLine(FnExpCalcLineDto l) => Math.Round((l.FnDepositAmount * l.FnDepositCountDate + l.FnGrtAmount * l.FnGrtCountDate) * (rate / 100m) / 360m, 0);
            var ca = "CA" + DateTime.Now.ToString("yyMMddHHmmss");
            var c2 = new FnExpCalc { OrgId = t.OrgId, CaNo = ca, DealerCode = dto.DealerCode.Trim(), FnExpPercent = rate, Status = "Draft", DlrSignStatus = dto.DlrSignStatus ?? "NS", HTCSignStatus = dto.HTCSignStatus ?? "NS", FnExpStatus = dto.FnExpStatus ?? "NS" };
            db.FnExpCalcs.Add(c2); await db.SaveChangesAsync();
            decimal total = 0;
            foreach (var l in lines)
            {
                var fn = CalcLine(l); total += fn;
                db.FnExpCalcLines.Add(new FnExpCalcLine { OrgId = t.OrgId, FnExpCalcId = c2.Id, CarId = l.CarId.Trim(), SOCode = l.SOCode ?? "", FnDepositAmount = l.FnDepositAmount, FnDepositCountDate = l.FnDepositCountDate, FnGrtAmount = l.FnGrtAmount, FnGrtCountDate = l.FnGrtCountDate, FnTotalAmount = fn, PDAmount = l.PDAmount, TermActual = l.TermActual });
            }
            c2.TotalFnExp = total; await db.SaveChangesAsync();
            return Results.Ok(new { c2.CaNo, lines = lines.Count, totalFnExp = total, c2.DlrSignStatus, c2.HTCSignStatus, c2.FnExpStatus });
        }).RequireAuthorization();


        app.MapGet("/api/fnexpcalcs/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.FnExpCalcs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CaNo == no);
            if (c is null) return Results.NotFound(new { no });
            var lines = await db.FnExpCalcLines.Where(l => l.OrgId == t.OrgId && l.FnExpCalcId == c.Id)
                .Select(l => new { l.CarId, l.SOCode, l.FnDepositAmount, l.FnDepositCountDate, l.FnGrtAmount, l.FnGrtCountDate, l.FnTotalAmount, l.PDAmount, l.TermActual }).ToListAsync();
            return Results.Ok(new { c.CaNo, c.DealerCode, c.FnExpPercent, c.TotalFnExp, c.Status, c.DlrSignStatus, c.HTCSignStatus, c.FnExpStatus, c.CreatedAt, c.ApprovedAt, count = lines.Count, lines });   // #1403 §12
        }).RequireAuthorization();


        app.MapPost("/api/fnexpcalcs/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t) =>
        {
            if (action is not ("approve" or "reject")) return Results.BadRequest(new { error = "action = approve|reject" });
            no = no.Trim().ToUpperInvariant();
            var c = await db.FnExpCalcs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CaNo == no);
            if (c is null) return Results.NotFound(new { no });
            if (c.Status != "Draft") return Results.BadRequest(new { error = "Bảng tính không ở trạng thái chờ duyệt." });
            c.Status = action == "approve" ? "Approved" : "Rejected";
            if (action == "approve")
            {
                c.ApprovedAt = DateTime.Now;
                c.DlrSignStatus = "A";
                c.HTCSignStatus = "A";
                c.FnExpStatus = "S";
            }
            else
            {
                c.DlrSignStatus = "C";
                c.HTCSignStatus = "C";
                c.FnExpStatus = "C";
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { c.CaNo, c.Status, c.DlrSignStatus, c.HTCSignStatus, c.FnExpStatus });
        }).RequireAuthorization();


        // ===== #5816 TÌM KIẾM BẢNG TÍNH CPTC (QUẢN LÝ) — `FrmDMS40_2019_MngDMS40_FnExp_Calc_FnExp_PmDc` =====
        // Trace: menu sống FrmMain.cs:2763/2766 → `DMS40_FnExp_Calc_FnExp_PmDcService.DMS40_FnExp_Calc_FnExp_PmDc_Get`
        //   → WS → biz `DMS40_FnExp_Calc_FnExp_PmDc_Get` (2010.HTC `DMS40/0.41.CalcFnExp.cs:2754`) → `…GetX_
        //   New20190418` (:1475). Trước #5816 Mini chỉ có `/api/fnexpcalcs` (màn TẠO/duyệt, 3 bộ lọc: dealer/caNo/
        //   status) — màn NÀY là màn TÌM KIẾM riêng, rộng hơn (11 tham số + cờ Main/WH), không dùng lại được.
        // 🔴 BUG THẬT — `flagisHTC` NƯỚNG THẲNG VÀO LITERAL (không tham số hoá), khác MỌI bộ lọc còn lại của CHÍNH
        //   hàm này (đều qua `BuildWhere`/allow-list an toàn): `and ('@strFlagisHTC' = '' or cc.FlagisHTC =
        //   '@strFlagisHTC')` — `StringUtils.Replace` thay trực tiếp vào chuỗi SQL. Bề mặt injection còn đó dù
        //   client đã COMMENT bộ lọc `FlagisHTC` kiểu `AddWhereClause` thông thường (client vẫn gửi `flagisHTC`
        //   qua MỘT tham số RIÊNG, không qua `strWhereClause`) — không port theo kiểu nướng, nhưng GHI LẠI đúng
        //   hiện trạng nguồn, không tự vá giùm nguồn.
        // ĐÃ TRẢ NỢ: Mini `FnExpCalc` đã có đầy đủ ba trục riêng: `DlrSignStatus`/`HTCSignStatus`/`FnExpStatus`
        //   ("NS"=chưa ký/"A","S"=đã ký/"C"=từ chối). BUPattern (`@strBUPatternOfUser`) chưa có claim BUPattern để enforce (khuôn #B46/#B47).
        app.MapGet("/api/fnexpcalcs/search", async (AppDbContext db, ITenantContext t,
            string? caNo, string? dealerCode, DateTime? createdFrom, DateTime? createdTo,
            string? dlrSignStatus, string? htcSignStatus, string? fnExpStatus,
            string? carId, string? vin, string? flagEarlyCancel, string? flagisHTC) =>
        {
            var q = db.FnExpCalcs.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(caNo)) q = q.Where(c => c.CaNo.Contains(caNo!.Trim()));
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(c => c.DealerCode == dealerCode!.Trim());
            if (createdFrom.HasValue) q = q.Where(c => c.CreatedAt >= createdFrom.Value);
            if (createdTo.HasValue) q = q.Where(c => c.CreatedAt <= createdTo.Value);
            if (!string.IsNullOrWhiteSpace(dlrSignStatus)) q = q.Where(c => c.DlrSignStatus == dlrSignStatus!.Trim());
            if (!string.IsNullOrWhiteSpace(htcSignStatus)) q = q.Where(c => c.HTCSignStatus == htcSignStatus!.Trim());
            if (!string.IsNullOrWhiteSpace(fnExpStatus)) q = q.Where(c => c.Status == fnExpStatus!.Trim() || c.FnExpStatus == fnExpStatus!.Trim());

            var cas = await q.AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(carId) || !string.IsNullOrWhiteSpace(vin)
                || !string.IsNullOrWhiteSpace(flagEarlyCancel) || !string.IsNullOrWhiteSpace(flagisHTC))
            {
                var caIds = cas.Select(c => c.Id).ToList();
                var lines = await db.FnExpCalcLines.Where(l => l.OrgId == t.OrgId && caIds.Contains(l.FnExpCalcId)).AsNoTracking().ToListAsync();
                var carIds = lines.Select(l => l.CarId).Distinct().ToList();
                var carsByCarId = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.CarId != null && carIds.Contains(c.CarId!))
                    .AsNoTracking().ToListAsync()).Where(c => c.CarId != null).GroupBy(c => c.CarId!).ToDictionary(g => g.Key, g => g.First());
                bool LineMatches(FnExpCalcLine l)
                {
                    if (!string.IsNullOrWhiteSpace(carId) && !l.CarId.Contains(carId!.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
                    carsByCarId.TryGetValue(l.CarId, out var cv);
                    if (!string.IsNullOrWhiteSpace(vin) && !(cv != null && cv.VIN.Contains(vin!.Trim(), StringComparison.OrdinalIgnoreCase))) return false;
                    if (!string.IsNullOrWhiteSpace(flagEarlyCancel) && cv?.FlagEarlyCancel != flagEarlyCancel!.Trim()) return false;
                    if (!string.IsNullOrWhiteSpace(flagisHTC) && cv?.FlagisHTC != flagisHTC!.Trim()) return false;
                    return true;
                }
                var okCaIds = lines.Where(LineMatches).Select(l => l.FnExpCalcId).ToHashSet();
                cas = cas.Where(c => okCaIds.Contains(c.Id)).ToList();
            }

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());
            var items = cas.OrderBy(c => c.CaNo).Select(c =>
            {
                dealers.TryGetValue(c.DealerCode ?? "", out var dl);
                var caLines = db.FnExpCalcLines.Where(l => l.OrgId == t.OrgId && l.FnExpCalcId == c.Id).ToList();
                return new
                {
                    c.CaNo, c.DealerCode, DealerName = dl?.DealerName, c.CreatedAt, c.Status,
                    c.DlrSignStatus, c.HTCSignStatus, c.FnExpStatus,
                    fnExpStatusName = c.FnExpStatus == "S" || c.Status == "Approved" ? "Đã duyệt" : c.FnExpStatus == "C" || c.Status == "Rejected" ? "Từ chối" : "Chưa ký",
                    fnTotalAmountTotal = caLines.Sum(l => l.FnTotalAmount), pdAmountTotal = caLines.Sum(l => l.PDAmount),
                    lines = caLines.Count
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                signStatusAxesNote = "Ba trục riêng DlrSignStatus/HTCSignStatus/FnExpStatus của nguồn đã được port đầy đủ 1:1 sang FnExpCalc (#5816 trả nợ).",
                bakeParamMixNote = "Nguon nuong flagisHTC THANG vao literal SQL (khong tham so hoa), khac moi bo loc " +
                    "con lai cua chinh ham nay (qua BuildWhere an toan) - ghi lai hien trang, khong tu va giup nguon (#5816).",
                buPatternNotEnforcedNote = "md.BUCode like @strBUPatternOfUser dang SONG o nguon (inner join, khong " +
                    "comment) - Mini chua co claim BUPattern de enforce giong het, khong tu bit (#5816)."
            });
        }).RequireAuthorization();


        // ===== Lịch sản xuất / ETA xe nhập (WoSchedule — port 1:1 FrmImportETAMng, Sales/WorkOrder) =====
        app.MapGet("/api/woschedules", async (AppDbContext db, ITenantContext t, string? no, string? createdBy, string? status) =>
        {
            var q = db.WoSchedules.Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(no)) q = q.Where(s => s.ScheduleNo.Contains(no!));
            if (!string.IsNullOrWhiteSpace(createdBy)) q = q.Where(s => s.CreatedBy == createdBy);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(s => s.Status == status);
            var items = await q.OrderByDescending(s => s.Id).Take(500).Select(s => new
            {
                s.ScheduleNo, s.CreatedBy, s.Status, s.CreatedAt,
                lines = db.WoScheduleLines.Count(l => l.OrgId == t.OrgId && l.WoScheduleId == s.Id),
                totalOrder = db.WoScheduleLines.Where(l => l.OrgId == t.OrgId && l.WoScheduleId == s.Id).Sum(l => (int?)l.QtyOrder) ?? 0,
                totalProduct = db.WoScheduleLines.Where(l => l.OrgId == t.OrgId && l.WoScheduleId == s.Id).Sum(l => (int?)l.QtyProduct) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/woschedules", async (WoScheduleDto dto, AppDbContext db, ITenantContext t) =>
        {
            // #404 WO_Schedule_Add_New20181115 (BizHTC.WorkOrder.cs:360-440): QtyOrder < 0 ⇒ _InvalidQtyOrder; bốn cột
            //   QtyProduct / QtyCurrProduct / QtyCurrEstimate / QtyCFOrder phải 0 ≤ x ≤ QtyOrder ⇒ 400 (port cũ KẸP QtyProduct — sai nguồn).
            //   QtyOrder = 0 hợp lệ ở nguồn ⇒ không còn lọc bỏ dòng SL 0.
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.WorkOrderNo)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Lịch sản xuất trống." });
            foreach (var l in lines)
            {
                if (l.QtyOrder < 0) return Results.BadRequest(new { error = $"{l.WorkOrderNo}: SL đặt hàng âm.", code = "WO_Schedule_Add_InvalidQtyOrder", l.QtyOrder });
                foreach (var (name, v) in new[] { ("QtyProduct", l.QtyProduct), ("QtyCurrProduct", l.QtyCurrProduct), ("QtyCurrEstimate", l.QtyCurrEstimate), ("QtyCFOrder", l.QtyCFOrder) })
                    if (v < 0 || v > l.QtyOrder)
                        return Results.BadRequest(new { error = $"{l.WorkOrderNo}: {name} = {v} phải nằm trong [0, {l.QtyOrder}].", code = "WO_Schedule_Add_Invalid" + name, l.QtyOrder });
            }
            var dupe = lines.GroupBy(l => l.WorkOrderNo.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"Số lệnh SX {dupe.Key} bị trùng!" });
            var no = "WOS" + DateTime.Now.ToString("yyMMddHHmmss");
            // #404 nguồn khoá WO_Schedule theo CreatedDate (tới giây) ⇒ hai lần tạo cùng giây vỡ PK ⇒ báo lỗi; port cũ tạo TRÙNG số lịch.
            if (await db.WoSchedules.AnyAsync(x => x.OrgId == t.OrgId && x.ScheduleNo == no))
                return Results.BadRequest(new { error = $"Lịch {no} đã tồn tại, thử lại sau 1 giây.", code = "WO_Schedule_Add_ExistCreatedDate" });
            var s2 = new WoSchedule { OrgId = t.OrgId, ScheduleNo = no, CreatedBy = dto.CreatedBy ?? "system", Status = "Open" };
            db.WoSchedules.Add(s2); await db.SaveChangesAsync();
            foreach (var l in lines)
            {
                var prod = l.QtyProduct;
                db.WoScheduleLines.Add(new WoScheduleLine { OrgId = t.OrgId, WoScheduleId = s2.Id, WorkOrderNo = l.WorkOrderNo.Trim(), ModelCode = l.ModelCode ?? "", SpecCode = l.SpecCode ?? "", ColorCode = l.ColorCode ?? "", QtyOrder = l.QtyOrder, QtyProduct = prod, QtyRemain = l.QtyOrder - prod, CreatedDate = DateTime.Now, QtyRemainOrder = l.QtyRemainOrder ?? 0m,
                    QtyCurrProduct = l.QtyCurrProduct, QtyCurrEstimate = l.QtyCurrEstimate, QtyCFOrder = l.QtyCFOrder });   // #404
            }
            await db.SaveChangesAsync();
            // Neu tat ca dong da du SL -> Closed
            if (!await db.WoScheduleLines.AnyAsync(l => l.OrgId == t.OrgId && l.WoScheduleId == s2.Id && l.QtyRemain > 0)) { s2.Status = "Closed"; await db.SaveChangesAsync(); }
            return Results.Ok(new { s2.ScheduleNo, lines = lines.Count, status = s2.Status });
        }).RequireAuthorization();
    }
}

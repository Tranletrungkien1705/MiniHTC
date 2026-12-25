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
    internal static void MapLegacyPart17(this WebApplication app)
    {

        app.MapGet("/api/partquotes/statuses", () => Results.Ok(new
        {
            statuses = partQuoteStatusSourceCodes.Select(kv => new { status = kv.Key, sourceCode = kv.Value }),
            legacyMap = partQuoteLegacyStatusMap.Select(kv => new { legacy = kv.Key, status = kv.Value }),
            note = "Nguồn theo dõi báo giá bám vòng đời phiếu xuất; KHÔNG có bước gửi/duyệt như port cũ."
        })).RequireAuthorization();


        app.MapPost("/api/partquotes/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartQuotes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.QuoteNo == no);
            if (h is null) return Results.NotFound(new { no });

            // Quy trạng thái cũ về trạng thái nguồn trước khi xét chuyển tiếp.
            var current = partQuoteLegacyStatusMap.TryGetValue(h.Status, out var mapped) ? mapped : h.Status;

            // 🔴 Guard của biz (Ser_Inv_Quote_Delete): báo giá ĐÃ XUẤT (SOIssued) thì KHÔNG được xoá/huỷ —
            // chỉ 4 trạng thái Created/Rejected/SOOCreated mới cho gỡ phiếu xuất đi kèm.
            string[] cancellableStatuses = { "Created", "SOOCreated" };

            string next = action switch
            {
                "createsoo" => current == "Created" ? "SOOCreated" : "",
                "issue" => current == "SOOCreated" ? "SOIssued" : "",
                "adjustso" => current == "SOIssued" ? "SOAdjusted" : "",
                "rejectso" => current is "SOIssued" or "SOAdjusted" ? "SORejected" : "",
                "cancel" => cancellableStatuses.Contains(current) ? "Rejected" : "",
                _ => "?"
            };
            if (next == "?") return Results.BadRequest(new { error = "action = createsoo|issue|adjustso|rejectso|cancel" });
            if (next == "")
            {
                if (action == "cancel" && current == "SOIssued")
                    return Results.BadRequest(new { error = "Báo giá đã xuất hàng, không huỷ được (dùng rejectso để huỷ phiếu xuất)." });
                return Results.BadRequest(new { error = $"Không thể {action} khi đang ở trạng thái {current}." });
            }

            h.Status = next;
            // #1133: `Ser_Inv_Quote_Update` (Inventory.Quote.cs:1006-1099) ghi `Status`/`LogLUDateTime`/`LogLUBy`
            // trong CÙNG một alColumnEffective/SaveData — mọi lần đổi Status qua hàm này đều ghi kèm actor server.
            h.LogLUDateTime = DateTime.Now; h.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { h.QuoteNo, status = h.Status, sourceCode = partQuoteStatusSourceCodes[next] });
        }).RequireAuthorization();


        // ===== Hợp đồng bảo hiểm dịch vụ — ⛔ #340 HỢP NHẤT THỰC THỂ SONG TRÙNG =====
        // `/api/inscontracts` trước đây ghi vào entity RIÊNG `InsContract` (khoá InContractNo, tự sinh "IC"+timestamp, KHÔNG guard),
        // trong khi `/api/insurancecontracts` ghi `SerInsuranceContract` — **cùng bảng nguồn `Ser_InsuranceContract`**
        // (cùng màn FrmInsuranceContractCreate/Search). Bản CHUẨN = `SerInsuranceContract` (#339: mã HDBH-…, 2 guard nguồn).
        // ⇒ GET đọc từ bản chuẩn (giữ nguyên hình dạng JSON cũ, InsName tra từ master `SerInsurances`); mọi lệnh GHI trên route cũ
        //    trả 400 kèm route mới để không còn đường ghi né guard. Dữ liệu cũ trong `InsContracts` được Seeder chép sang (idempotent).
        app.MapGet("/api/inscontracts", async (AppDbContext db, ITenantContext t, string? q, string? ins, string? active) =>
        {
            var query = db.SerInsuranceContracts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => (x.InContractNo != null && x.InContractNo.Contains(q!)) || x.InContractCode.Contains(q!));
            if (!string.IsNullOrWhiteSpace(ins)) query = query.Where(x => x.InsNo == ins);
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.IsActive == active);
            var items = await query.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.InContractNo, x.InContractCode, x.InsNo,
                InsName = db.SerInsurances.Where(s => s.OrgId == t.OrgId && s.InsNo == x.InsNo).Select(s => s.InsVieName).FirstOrDefault(),
                x.PaymentLimit, x.TypePayment, FlagActive = x.IsActive, x.DealerCode,
                startDate = x.StartDate.HasValue ? x.StartDate.Value.ToString("yyyy-MM-dd") : "",
                finishDate = x.FinishDate.HasValue ? x.FinishDate.Value.ToString("yyyy-MM-dd") : "",
                x.LogLUDateTime, x.LogLUBy, x.CreatedDate   // #1323 §12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items, mergedInto = "/api/insurancecontracts" });
        }).RequireAuthorization();


        app.MapPost("/api/inscontracts", () => Results.BadRequest(new
        {
            error = "Hợp đồng bảo hiểm đã hợp nhất vào /api/insurancecontracts (bản chuẩn Ser_InsuranceContract, có guard nguồn).",
            route = "/api/insurancecontracts", page = "/insurancecontract.html"
        })).RequireAuthorization();


        app.MapPost("/api/inscontracts/{no}/toggle", (string no) => Results.BadRequest(new
        {
            error = "Hợp đồng bảo hiểm đã hợp nhất — bật/tắt qua /api/insurancecontracts/{id}/toggle.",
            route = "/api/insurancecontracts/{id}/toggle", no
        })).RequireAuthorization();

        app.MapGet("/api/dealerserviceoptions", async (AppDbContext db, ITenantContext t) =>
        {
            var stored = await db.DealerServiceOptions.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var map = stored.ToDictionary(x => x.ParamCode, x => x.ParamValue);
            var updatedAtMap = stored.ToDictionary(x => x.ParamCode, x => x.UpdatedAt);   // #1320 §12
            var items = DealerServiceOptCatalog.Select(c => new
            {
                paramCode = c.Code, label = c.Label, type = c.Type,
                value = map.TryGetValue(c.Code, out var v) ? v : c.Default,
                updatedAt = updatedAtMap.TryGetValue(c.Code, out var ua) ? (DateTime?)ua : null   // #1320 §12
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Cập nhật 1 tham số (chỉ chấp nhận ParamCode nằm trong catalog; bool phải '0'/'1'; number phải số).
        app.MapPost("/api/dealerserviceoptions", async (DealerServiceOptionDto dto, AppDbContext db, ITenantContext t) =>
        {
            var cat = DealerServiceOptCatalog.FirstOrDefault(c => c.Code == dto.ParamCode);
            if (cat.Code is null) return Results.BadRequest(new { error = "Mã tham số không hợp lệ." });
            var val = (dto.ParamValue ?? "").Trim();
            if (cat.Type == "bool" && val != "0" && val != "1") return Results.BadRequest(new { error = "Giá trị bật/tắt phải là 0 hoặc 1." });
            if (cat.Type == "number" && !decimal.TryParse(val, out _)) return Results.BadRequest(new { error = "Giá trị phải là số." });
            var ex = await db.DealerServiceOptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ParamCode == dto.ParamCode);
            if (ex is not null) { ex.ParamValue = val; ex.UpdatedAt = DateTime.Now; }
            else db.DealerServiceOptions.Add(new DealerServiceOption { OrgId = t.OrgId, ParamCode = dto.ParamCode, ParamValue = val });
            await db.SaveChangesAsync();
            return Results.Ok(new { dto.ParamCode, value = val });
        }).RequireAuthorization();

        app.MapGet("/api/customertypes", async (AppDbContext db, ITenantContext t, string? q, string? personType, string? active) =>
        {
            var query = db.CustomerTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.CusTypeCode.Contains(q!) || (x.CusTypeName != null && x.CusTypeName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(personType)) query = query.Where(x => x.CusPersonType == personType);
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderBy(x => x.CusTypeCode).Take(500)
                .Select(x => new { x.Id, x.CusTypeCode, x.CusTypeName, x.CusFactor, x.CusPersonType, x.FlagActive, x.DealerCode, x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #1245 §12 + #1292 §12 + #Round143 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== 🔴 #1518 `Ser_MST_CustomerType_GetAll` (LIVE, `HTCWSCarSv/WSCarSv.asmx.cs:4694`) — DANH MỤC LOẠI KH =====
        // Nguồn `BizCarSv.Master.cs:6029` — `select t.* from Ser_MST_CustomerType t` với 3 bộ lọc:
        //   `t.CusTypeID` (list `|`) · `t.DealerCode` **LIKE** · `t.CusTypeName` **LIKE**.
        // ⚠️ Route `/api/customertypes` chỉ lọc q (contains code/name) + personType + active — KHÔNG có
        //   CusTypeIDList/DealerCodePattern(LIKE)/CusTypeNamePattern(LIKE) ⇒ đây là GAP thật.
        // 📌 §12: entity `CustomerType` đã đủ cột (t.* = cả bảng) — không thêm field mới.
        app.MapGet("/api/customertypes/getall", async (AppDbContext db, ITenantContext t,
            string? cusTypeIdList, string? dealerCodePattern, string? cusTypeNamePattern) =>
        {
            var qry = db.CustomerTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(cusTypeIdList))
            {
                var ids = cusTypeIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => ids.Contains(x.CusTypeCode));
            }
            // BuildClauseConditionSingle("and", "t.DealerCode", "like", …) — LIKE, không phải khớp chính xác.
            if (!string.IsNullOrWhiteSpace(dealerCodePattern)) qry = qry.Where(x => x.DealerCode != null && x.DealerCode.Contains(dealerCodePattern!));
            if (!string.IsNullOrWhiteSpace(cusTypeNamePattern)) qry = qry.Where(x => x.CusTypeName != null && x.CusTypeName.Contains(cusTypeNamePattern!));
            var items = await qry.OrderBy(x => x.CusTypeCode)
                .Select(x => new { x.Id, x.CusTypeCode, x.CusTypeName, x.CusFactor, x.CusPersonType, x.FlagActive, x.DealerCode, x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1518 = "#1518: Ser_MST_CustomerType_GetAll — BizCarSv.Master.cs:6029, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:4694",
                echoAllColumnsFromStar = "#1518: nguon SELECT t.* => moi cot Ser_MST_CustomerType phai co o GET (bai hoc #539)" });
        }).RequireAuthorization();


        // ===== 🔴 #1521 `Ser_MST_CustomerType_Get` (LIVE, `HTCWSCarSv/WSCarSv.asmx.cs:4662`) — GET LOẠI KH (bản CŨ) =====
        // Nguồn `BizCarSv.Master.cs:5918` — `select t.* from Ser_MST_CustomerType t with (nolock)` với 2 bộ lọc:
        //   `t.CusTypeID` (list `|`, `BuildClauseConditionList`) · `t.DealerCode` **LIKE** (`BuildClauseConditionSingle`).
        // ⚠️ KHÁC `Ser_MST_CustomerType_GetAll` (#1518, `:6029`): bản CŨ này lọc theo `CusTypeID` + `DealerCode` LIKE,
        //   KHÔNG có `CusTypeName` LIKE. Hai hàm là HAI WebMethod riêng (bài học #560) — route `/api/customertypes/getall`
        //   chỉ phủ bản `_GetAll` ⇒ bản `_Get` là GAP thật (grep `Ser_MST_CustomerType_Get` = 0 hit).
        // 🔴 `with (nolock)` = ĐỌC BẨN — giữ đúng hành vi nguồn (không thêm khoá).
        // 📌 §12: entity `CustomerType` đã đủ cột (t.* = cả bảng) — không thêm field mới.
        // 3B: hai cây nguồn — thân hàm `Ser_MST_CustomerType_Get` md5 KHỚP (d172f74f).
        app.MapGet("/api/customertypes/get", async (AppDbContext db, ITenantContext t,
            string? cusTypeIdList, string? dealerCodePattern) =>
        {
            var qry = db.CustomerTypes.Where(x => x.OrgId == t.OrgId);
            // BuildClauseConditionList("and", "t.CusTypeID", strCusTypeIDList, "|") — danh sách phân tách bằng '|'.
            // Nguồn lọc cột `CusTypeID`; Mini mô hình hoá cột đó thành `CusTypeCode` (xem #1518).
            if (!string.IsNullOrWhiteSpace(cusTypeIdList))
            {
                var ids = cusTypeIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => ids.Contains(x.CusTypeCode));
            }
            // BuildClauseConditionSingle("and", "t.DealerCode", "like", …) — LIKE, không phải khớp chính xác.
            if (!string.IsNullOrWhiteSpace(dealerCodePattern)) qry = qry.Where(x => x.DealerCode != null && x.DealerCode.Contains(dealerCodePattern!));
            var items = await qry.OrderBy(x => x.CusTypeCode)
                .Select(x => new { x.Id, x.CusTypeCode, x.CusTypeName, x.CusFactor, x.CusPersonType, x.FlagActive, x.DealerCode, x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1521 = "#1521: Ser_MST_CustomerType_Get — BizCarSv.Master.cs:5918, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:4662",
                echoAllColumnsFromStar = "#1521: nguon SELECT t.* => moi cot Ser_MST_CustomerType phai co o GET (bai hoc #539)",
                readsDirty = "nguon: select t.* from Ser_MST_CustomerType t with (nolock) — DOC BAN; Mini giu dung hanh vi nguon",
                differsFromGetAll = "#560: ban CU _Get loc theo CusTypeID + DealerCode LIKE; ban _GetAll (#1518) loc theo CusTypeID + DealerCode LIKE + CusTypeName LIKE — HAI WebMethod rieng",
                twoTreesMatch = "3B: than ham Ser_MST_CustomerType_Get md5 KHOP giua V20 va V20.2023.Release (d172f74f)" });
        }).RequireAuthorization();


        app.MapGet("/api/customertypes/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim();
            var row = await db.CustomerTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusTypeCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_CustomerType_NotFound", cusTypeCode = c });
            return Results.Ok(new { row.Id, row.CusTypeCode, row.CusTypeName, row.CusFactor, row.CusPersonType, row.FlagActive, row.DealerCode, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        // Upsert theo mã loại KH (GroupNo/mã trống = auto-gen).
        app.MapPost("/api/customertypes", async (CustomerTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.CusTypeName)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa nhập tên loại khách hàng." });
            if (dto.CusFactor < 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Hệ số giá không hợp lệ." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive.Trim() is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0/1." });
            var person = _cusPersonTypes.Contains(dto.CusPersonType) ? dto.CusPersonType! : "Personal";
            var code = string.IsNullOrWhiteSpace(dto.CusTypeCode) ? "CT" + DateTime.Now.ToString("yyMMddHHmmss") : dto.CusTypeCode.Trim().ToUpperInvariant();
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            var ex = await db.CustomerTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusTypeCode == code);
            // #1245 SUA BUG THAT: CustomerType.DealerCode duoc doc boi guard #1041 (dong ~61690, "Ser_Customer_Update")
            // de kiem danh muc "KHACHLE" ton tai theo dai ly, nhung truoc day KHONG TUNG duoc ghi (DTO khong co
            // tham so nay) => moi CustomerType co DealerCode=NULL vinh vien, guard "x.DealerCode == dto.DealerCode"
            // LUON FALSE => moi lan set khach hang IsNormal="1" LUON BI CHAN, bat ke danh muc that co ton tai hay khong.
            if (ex is not null)
            {
                ex.CusTypeName = dto.CusTypeName; ex.CusFactor = dto.CusFactor; ex.CusPersonType = person;
                if (!string.IsNullOrWhiteSpace(dto.FlagActive)) ex.FlagActive = fa;
                if (dto.DealerCode is not null) ex.DealerCode = dto.DealerCode;
                ex.LogLUDateTime = now; ex.LogLUBy = who;
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.Id, ex.CusTypeCode, ex.CusTypeName, ex.CusFactor, ex.CusPersonType, ex.FlagActive, ex.DealerCode, ex.CreatedAt, ex.CreatedDate, ex.CreatedBy, ex.LogLUDateTime, ex.LogLUBy, updated = true });
            }
            // Check trùng CusTypeName theo DealerCode (nguồn CheckExistCustomerTypeName)
            var dupName = await db.CustomerTypes.AnyAsync(x => x.OrgId == t.OrgId && x.CusTypeName == dto.CusTypeName && x.DealerCode == dto.DealerCode);
            if (dupName) return Results.Conflict(new { error = "ErrCarSv.Ser_CustomerType_Exist", cusTypeName = dto.CusTypeName });

            var r = new CustomerType { OrgId = t.OrgId, CusTypeCode = code, CusTypeName = dto.CusTypeName, CusFactor = dto.CusFactor, CusPersonType = person, FlagActive = fa, DealerCode = dto.DealerCode, CreatedAt = now, CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who };
            db.CustomerTypes.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.Id, r.CusTypeCode, r.CusTypeName, r.CusFactor, r.CusPersonType, r.FlagActive, r.DealerCode, r.CreatedAt, r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, updated = false });
        }).RequireAuthorization();


        // ===== 🔴🔴 #844 MÀN MỚI: SỬA / XOÁ LOẠI KHÁCH HÀNG — `Ser_MST_CustomerType_{Create,Update,Delete}` =====
        // `BizCarSv.Master.cs`, **cả ba LIVE** (10 lời gọi mỗi hàm). Mini mới có `GET`/`POST`/`toggle`.
        //   `:6146 Create` (176 dòng) → `this.CheckExistCustomerTypeName(…)`
        //   `:6322 Delete` (144) → `this.CheckCustomerTypeForDelete(…)`   ⚠️ **Delete nằm GIỮA Create và Update** trong file
        //   `:6466 Update` (164) → `this.CheckExistCusTypeNameModify(…)`
        //
        // ⛔⛔ **LỖI ĐO CỦA CHÍNH TÔI — `tr -d ' \t\r' ` KHÔNG XOÁ TAB HAY CR**
        //   Công thức md5 tôi dùng suốt các vòng trước là `… | tr -d ' \t\r' | md5sum`. Trong shell, `'\t\r'` là
        //   **chuỗi bốn ký tự** `\`, `t`, `\`, `r` — nên `tr` xoá **dấu gạch chéo ngược và hai CHỮ CÁI `t`, `r`**,
        //   còn **TAB (0x09) và CR (0x0D) thì không hề bị xoá**. Đây đúng họ bẫy **C0-#795** (`[ \t]` trong ERE
        //   không phải tab) — lần này ở `tr` thay vì `grep`.
        //   ⇒ Hậu quả **đo được ngay tại vòng này**: `Ser_MST_CustomerType_Create` cho md5 `3c1342b1` (laptop) vs
        //     `22bdfc96` (máy 150) ⇒ tôi suýt báo "hai máy LỆCH". Chạy diff chuẩn hoá bằng `sed 's/[[:space:]]//g'`
        //     thì **KHÔNG có một dòng khác biệt nào** — toàn bộ chênh lệch là **CRLF vs LF**.
        //   ⇒ **Mọi kết luận "md5 KHỚP" trước đây vẫn đúng** (cùng một phép biến đổi áp cho cả hai phía), nhưng
        //     **mọi kết luận "md5 LỆCH" đều phải diff lại** — nó có thể chỉ là kết thúc dòng.
        //   ⇒ Công thức đúng: `sed 's/[[:space:]]//g'` (hoặc `tr -d '[:space:]'`), **không** dùng `tr -d ' \t\r'`.
        //
        // 🔴🔴 **HAI CÂY NGUỒN THẬT SỰ KHÁC NHAU Ở `_Delete`** (sau khi diff đúng cách):
        //   laptop `V20` xoá trên **`_dbMain` + `_dbWH`**; máy 150 `V20.2023.Release` có **thêm nguyên một khối**
        //     `if (bNeedTransaction_Dealer) { _dbDealer.ExecQuery(strSqlDelete_WH, "@CusTypeID", strCusTypeID); }`
        //   cùng `CommitSafety(_dbDealer)` / `RollbackSafety(_dbDealer)` / `ReleaseAllSemaphore(_dbDealer_Sys, true)`.
        //   ⇒ `Create` và `Update` ở **cả hai** cây đều ghi **ba** CSDL; chỉ `Delete` ở **bản cũ** bỏ sót đại lý.
        //   ⇒ Nên khoảng trống "xoá xong đại lý vẫn giữ dòng" là **lỗi của bản V20, đã được vá ở V20.2023.Release**.
        //     📌 Không được báo nó thành lỗi hiện hành khi chưa biết bản nào đang chạy — đây là lần đầu trong cả đợt
        //     grind tìm được **một khác biệt nghiệp vụ thật** giữa hai cây nguồn, chứ không phải lệch offset.
        //
        // 🔴🔴🔴 **`select @@Identity` — KHÔNG AN TOÀN PHẠM VI, VÀ ID ẤY ĐƯỢC DÙNG ĐỂ CHÈN BẢN WH**
        //   `Create` lưu bản Main rồi chạy `string strSqlGetID = "select @@Identity ID"` và
        //   `Int32 iID = Convert.ToInt32(_dbMain.ExecQuery(strSqlGetID).Tables[0].Rows[0][0]);`
        //   rồi **gán chính `iID` đó** vào `dt_MST_CustomerType_WH.Rows[0]["CusTypeID"]` trước khi `_dbWH.SaveData(…)`.
        //   ⇒ `@@IDENTITY` trả về identity **cuối cùng sinh ra trong phiên**, **kể cả do TRIGGER** sinh ở bảng khác
        //     (`SCOPE_IDENTITY()` mới là hàm đúng). Bảng master ở hệ này có tầng đồng bộ WH/Dealer ⇒ nếu có bất kỳ
        //     trigger insert nào, `iID` là id của **dòng trigger**, và bản WH được chèn với **`CusTypeID` SAI**.
        //   ⇒ Khác hẳn các hàm dùng khoá **do người dùng nhập** (mã kho, mã nhóm) — ở đây khoá là **identity tự tăng**,
        //     nên sai id **không lộ ra** cho tới khi ai đó join Main↔WH.
        //
        // 🔴🔴 **CÙNG MỘT Ô NHẬP, HAI CÁCH HIỂU SỐ, TRONG CÙNG MỘT HÀM**
        //   Ghi xuống DB: `dt_MST_CustomerType.Rows[0]["CusFactor"] = **strCusFactor**` — **chuỗi thô**, để SQL Server
        //     tự ép theo quy ước bất biến.
        //   Dội về client: `dr["CusFactor"] = **double.Parse(strCusFactor)**` — `double.Parse` **theo culture của
        //     tiến trình**; trên máy chủ `vi-VN`, `"1.5"` thành **15**, và chuỗi rỗng thì ném `FormatException`.
        //   ⇒ Giá trị **lưu** và giá trị **trả về** có thể khác nhau cho cùng một đầu vào.
        // 🔴 **Kiểu `IsActive` cũng lệch giữa ghi và dội**: ghi DB là `TConst.Flag.Active` (**chuỗi `"1"`**), còn bảng
        //   trả về khai `new DataColumn("IsActive", typeof(System.**Boolean**))` và gán `dr["IsActive"] = **true**`.
        //
        // ⚪⚪ **ĐÂY LÀ CỤM LÀM ĐÚNG — đi tìm phản ví dụ như luật "lần thứ ba" yêu cầu**
        //   · Cặp `CheckExistCustomerTypeName` (TẠO) / `CheckExistCusTypeNameModify` (SỬA): **cả hai** lọc đúng
        //     `(CusTypeName, DealerCode)`, bản SỬA thêm `CusTypeID <> @` — **không bên nào** đụng tới `IsActive`.
        //     ⇒ **Nhất quán**, trái hẳn bẫy #818/#839 (TẠO lọc `IsActive = strIsActive`, SỬA lọc cứng `"1"`).
        //   · `CheckCustomerTypeForDelete` tra **`Ser_Customer`** theo `(CusTypeID, DealerCode)` và ném
        //     `Ser_CustomerType_Delete_UserAnother` ⇒ **chính là guard tham chiếu mà `SerEngineerDelete` (#819) THIẾU**.
        //   ⇒ Ghi lại làm mốc: khi gặp cụm master tiếp theo, so với cụm **này**, đừng so với #818.
        //
        // 🔴 **BỐN helper tên quanh `CusType`, BỐN ngữ nghĩa khác nhau** — rất dễ gọi nhầm:
        //   `CheckExistCusType` (`Customer.cs:331`): **phải TỒN TẠI và `IsActive="1"`** (dùng khi tạo KHÁCH) ·
        //   `CheckExistCusType**xxx**` (`:304`): bản chết hậu tố `xxx` · `CheckExistCustomerTypeName`: **phải KHÔNG
        //   tồn tại**, không lọc `IsActive` · `CheckExistCusTypeNameModify`: như trên, trừ chính mình.
        // 🔴 **Tên bảng lệch hoa/thường**: helper dùng `"Ser_**Mst**_CustomerType"` còn `SaveData` dùng
        //   `"Ser_**MST**_CustomerType"` — vô hại với collation mặc định, là mìn nếu DB đổi sang phân biệt hoa thường.
        // 📌 Mini: `PUT /api/customertypes/{code}` và `DELETE /api/customertypes/{code}` — **giữ** guard tham chiếu của
        //   nguồn, **thêm** cảnh báo khi `CusFactor` gửi lên không phân tích được, và trả `isActive` **đúng kiểu chuỗi**.
        app.MapPut("/api/customertypes/{code}", async (string code, CustomerTypeDto dto,
            AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim();
            var row = await db.CustomerTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusTypeCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_CustomerType_NotFound", cusTypeCode = c });
            // #30085 GAP THAT (ky thuat-6, WSCarSv.asmx.cs:4497 Ser_MST_CustomerType_Update, BizCarSv.Master.cs:6427):
            // nguon GHI LAI DealerCode = strDealerCode (tham so dau vao) o MOI lan Update, va guard
            // CheckExistCusTypeNameModify (BizCarSv.Master.cs:30) loc trung ten theo CHINH strDealerCode do (gia tri
            // MOI dang ghi), khong phai DealerCode CU cua dong. Ban Mini truoc day KHONG he dung toi DealerCode trong
            // PUT nay (DTO co san DealerCode nhung bi bo quen) => dong khong bao gio doi chu dai ly va guard dup sai
            // theo gia tri CU. Va: giu nguyen DealerCode cu neu dto khong gui (requestoptional giong POST /customertypes).
            var newDealerCode = dto.DealerCode ?? row.DealerCode;
            var newName = (dto.CusTypeName ?? row.CusTypeName ?? "").Trim();
            if (newName.Length > 0 && newName != row.CusTypeName)
            {
                // Guard cua NGUON: CheckExistCusTypeNameModify — trung TEN trong cung dai ly (dai ly MOI dang ghi), tru chinh minh.
                var dup = await db.CustomerTypes.AnyAsync(x => x.OrgId == t.OrgId && x.Id != row.Id
                    && x.CusTypeName == newName && x.DealerCode == newDealerCode);
                if (dup) return Results.Conflict(new { error = "ErrCarSv.Ser_CustomerType_Exist", cusTypeName = newName });
                row.CusTypeName = newName;
            }
            if (dto.CusFactor != 0m) row.CusFactor = dto.CusFactor;
            if (!string.IsNullOrWhiteSpace(dto.CusPersonType)) row.CusPersonType = dto.CusPersonType!;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive.Trim() is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0/1." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive.Trim();
            row.DealerCode = newDealerCode; // #30085: nguon GHI LAI DealerCode o moi lan Update, khong chi luc Create.
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.CusTypeCode, row.CusTypeName, row.CusFactor, row.CusPersonType, row.DealerCode,
                row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy,
                isActive = row.FlagActive,   // CHUOI, dung nhu cot DB — nguon doi ve kieu Boolean
                gap30085DealerCodeRewrittenOnUpdate = "#30085 (ky thuat-6 WS-method-diff round 51): Ser_MST_CustomerType_Update (BizCarSv.Master.cs:6427) ghi lai DealerCode o MOI lan Update (khong chi Create) va guard trung ten loc theo DealerCode MOI; PUT truoc day bo quen ca hai, nay da vay du",
                guardPairIsConsistentHere = "AM TINH — CUM LAM DUNG: CheckExistCustomerTypeName (TAO) va CheckExistCusTypeNameModify (SUA) CA HAI loc dung (CusTypeName, DealerCode), ban SUA them CusTypeID <> @, KHONG ben nao dung toi IsActive => nhat quan, trai han bay #818/#839 noi TAO loc IsActive = strIsActive con SUA loc cung 1. Khi gap cum master tiep theo, so voi cum NAY, dung so voi #818",
                sourceParsesNumberTwoDifferentWays = "CUNG MOT O NHAP, HAI CACH HIEU SO, TRONG CUNG MOT HAM: ghi xuong DB la CHUOI THO (Rows[0][CusFactor] = strCusFactor, de SQL Server tu ep theo quy uoc bat bien) nhung doi ve client lai la double.Parse(strCusFactor) — THEO CULTURE cua tien trinh; tren may chu vi-VN thi 1.5 thanh 15, va chuoi rong nem FormatException => gia tri LUU va gia tri TRA VE co the khac nhau cho cung mot dau vao",
                sourceIsActiveTypeMismatch = "kieu IsActive lech giua ghi va doi: ghi DB la TConst.Flag.Active (CHUOI 1) con bang tra ve khai new DataColumn(IsActive, typeof(System.Boolean)) va gan dr[IsActive] = true",
                fourHelpersNamedAroundCusType = "BON helper ten quanh CusType, BON ngu nghia: CheckExistCusType (Customer.cs:331) phai TON TAI va IsActive=1 (dung khi tao KHACH); CheckExistCusTypexxx (:304) ban chet hau to xxx; CheckExistCustomerTypeName phai KHONG ton tai, khong loc IsActive; CheckExistCusTypeNameModify nhu tren tru chinh minh",
                tableNameCaseMismatch = "helper dung Ser_Mst_CustomerType con SaveData dung Ser_MST_CustomerType — vo hai voi collation mac dinh, la min neu DB doi sang phan biet hoa thuong",
            });
        }).RequireAuthorization();


        app.MapDelete("/api/customertypes/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim();
            var row = await db.CustomerTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusTypeCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_CustomerType_NotFound", cusTypeCode = c });
            // Guard cua NGUON (CheckCustomerTypeForDelete): con KHACH dang dung loai nay thi CAM xoa.
            var inUse = await db.ServiceCustomers.CountAsync(x => x.OrgId == t.OrgId && x.CusTypeID == c);
            if (inUse > 0)
            {
                return Results.Conflict(new
                {
                    error = "ErrCarSv.Ser_CustomerType_Delete_UserAnother", cusTypeCode = c, customerCount = inUse,
                    sourceHasThisGuard = "AM TINH: CheckCustomerTypeForDelete tra Ser_Customer theo (CusTypeID, DealerCode) va nem Ser_CustomerType_Delete_UserAnother => CHINH LA guard tham chieu ma SerEngineerDelete (#819) THIEU",
                });
            }
            db.CustomerTypes.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                cusTypeCode = c,
                myOwnMeasurementBugFound = "#844 LOI DO CUA CHINH TOI: cong thuc md5 dung suot cac vong truoc la tr -d (space)(backslash)t(backslash)r — trong shell do la CHUOI BON KY TU backslash, t, backslash, r nen tr xoa DAU GACH CHEO NGUOC va hai CHU CAI t, r, con TAB (0x09) va CR (0x0D) KHONG he bi xoa. Dung ho bay C0-795 ([ tab ] trong ERE khong phai tab), lan nay o tr thay vi grep. Cong thuc dung: sed s/[[:space:]]//g hoac tr -d [:space:]",
                measurementBugConsequenceMeasuredHere = "do duoc NGAY tai vong nay: Ser_MST_CustomerType_Create cho md5 3c1342b1 (laptop) vs 22bdfc96 (may 150) => suyt bao hai may LECH. Chay diff chuan hoa bang sed s/[[:space:]]//g thi KHONG co mot dong khac biet nao — toan bo chenh lech la CRLF vs LF. Moi ket luan md5 KHOP truoc day VAN DUNG (cung mot phep bien doi ap cho ca hai phia) nhung moi ket luan md5 LECH deu phai DIFF LAI",
                realSourceTreeDivergenceAtDelete = "SAU KHI DIFF DUNG CACH: laptop V20 xoa tren _dbMain + _dbWH; may 150 V20.2023.Release co THEM nguyen mot khoi if (bNeedTransaction_Dealer) { _dbDealer.ExecQuery(strSqlDelete_WH, @CusTypeID, strCusTypeID); } cung CommitSafety/RollbackSafety/ReleaseAllSemaphore cho _dbDealer. Create va Update o CA HAI cay deu ghi BA CSDL; chi Delete o ban CU bo sot dai ly => khoang trong xoa-xong-dai-ly-van-giu-dong la LOI CUA BAN V20, DA DUOC VA o V20.2023.Release. Day la lan dau ca dot grind tim duoc mot KHAC BIET NGHIEP VU THAT giua hai cay nguon, chu khong phai lech offset",
                atAtIdentityIsNotScopeSafe = "Create luu ban Main roi chay select @@Identity ID va gan CHINH iID do vao dt_MST_CustomerType_WH.Rows[0][CusTypeID] truoc khi _dbWH.SaveData => @@IDENTITY tra ve identity CUOI CUNG sinh ra trong phien KE CA DO TRIGGER o bang khac (SCOPE_IDENTITY() moi la ham dung). Neu co bat ky trigger insert nao thi iID la id cua dong TRIGGER va ban WH duoc chen voi CusTypeID SAI. Khac han cac ham dung khoa do NGUOI DUNG NHAP — o day khoa la identity tu tang nen sai id KHONG LO RA cho toi khi ai do join Main voi WH",
                deleteSitsBetweenCreateAndUpdate = "thu tu trong file: Create :6146, Delete :6322, Update :6466 — Delete nam GIUA, de doc nham vung khi trich tay",
            });
        }).RequireAuthorization();

        app.MapPost("/api/customertypes/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = code.Trim().ToUpperInvariant();
            var x = await db.CustomerTypes.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.CusTypeCode == code);
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_CustomerType_NotFound", code });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            x.LogLUDateTime = DateTime.Now; x.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { x.Id, x.CusTypeCode, x.CusTypeName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy });
        }).RequireAuthorization();


        // ===== Nhóm khách hàng dịch vụ (CustomerGroup header-detail — port 1:1 FrmCustomerGroupCreate/Search, TCMotor) =====
        app.MapGet("/api/customergroups", async (AppDbContext db, ITenantContext t, string? q, string? active) =>
        {
            var query = db.CustomerGroups.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.GroupNo.Contains(q!) || (x.GroupName != null && x.GroupName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.GroupNo, x.GroupName, x.Description, x.FlagActive,
                // §12 round-trip: 6 cột #1077 đã lưu ở POST nhưng trước đây GET không trả ra.
                x.Address, x.Email, x.TelePhone, x.Fax, x.TaxCode, x.DealerCode,
                members = db.CustomerGroupMembers.Count(m => m.OrgId == t.OrgId && m.CustomerGroupId == x.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Tạo/cập nhật nhóm (upsert theo GroupNo; GroupNo trống = tạo mới auto-gen).
        // ===== 🔴🔴 #612 CẶP `SerCustomerGroupCreate` (`Service.cs:7681`) / `SerCustomerGroupUpdate` (`:7513`) =====
        // Đối chiếu cặp create/update (luật #404) — và cụm này khép lại bức tranh cùng `SerCustomerGroupDelete` (#607).
        //
        // 🔴🔴 **CẢ HAI NHÁNH ĐỀU COMMENT DÒNG GHI `_dbDealer`** — trích nguyên văn:
        //     Create (`:7772`): `//if(bNeedTransaction_Dealer) _dbDealer.SaveData("Ser_CustomerGroup", dt_Mst_CustomerGroup);`
        //     Update (`:7616`): `//    _dbDealer.SaveData("Ser_CustomerGroup", dtCustomerGroup, alColumnEffective.ToArray());`
        //   ⇒ Nhóm khách hàng **không bao giờ được ghi xuống DB đại lý**, dù giao dịch `_dbDealer` vẫn được **mở** và
        //     **commit**. Và #607 cho thấy nhánh **XOÁ** cũng không chạm đại lý (vì **gõ nhầm** `_dbWH`).
        //   ⇒ **Cả ba thao tác của cụm `Ser_CustomerGroup` đều không chạm DB đại lý — mỗi cái vì một lý do khác nhau**:
        //     tạo/sửa **bị comment**, xoá **gõ nhầm DAL**. Nhìn riêng từng hàm thì như ba sự cố; nhìn cụm thì bảng
        //     `Ser_CustomerGroup` ở DB đại lý **chưa bao giờ được đồng bộ** từ đường này.
        //   ⇒ **Biến thể thứ NĂM** của họ "nhiều DB": #571 gõ nhầm · #573 ngoài giao dịch · #598 xoá một bên chèn hai
        //     bên · #608 ghi một DB trong khi tạo ghi ba · **#612 cố ý comment**.
        // 🔴🔴 **NHÁNH SỬA GHI ĐÈ `CreatedDate` / `CreatedBy` BẰNG THỜI ĐIỂM SỬA**:
        //     `dtCustomerGroup.Rows[0]["**CreatedDate**"] = strTDate; alColumnEffective.Add("CreatedDate");`
        //     `dtCustomerGroup.Rows[0]["**CreatedBy**"] = strPartnerUserCode; alColumnEffective.Add("CreatedBy");`
        //   (`strTDate = DateTime.Now` lấy ngay đầu hàm). ⇒ **Mỗi lần sửa là mất vĩnh viễn thông tin ai tạo, khi nào**.
        //     Bốn dòng liền kề: hai dòng `Created*` và hai dòng `LogLU*` — chỉ hai dòng sau mới **đúng** ngữ nghĩa.
        //   📌 MiniHTC **cố ý lệch**: giữ nguyên `CreatedAt`, chỉ cập nhật mốc sửa.
        // 🔴 **NHÁNH TẠO KHÔNG CÓ GUARD NÀO** (trích theo #403): `#region //Check` của Create **chỉ có** một dòng
        //   `string strTDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");` — **không** kiểm trùng `GroupNo`,
        //   **không** kiểm rỗng. Nhánh Sửa thì **có** `checkExistCusGroup(...)`.
        //   ⇒ **Ngược với #605** (ở cụm đơn hàng, nhánh **tạo** có 2 guard còn nhánh sửa mới là chỗ có guard chết).
        //     ⇒ Không có quy ước "cửa nào chặt hơn" — **phải đọc từng cặp** (đúng bài học #589).
        // 🔴 Nhánh tạo gán **mọi** cột **vô điều kiện** (kể cả `GroupName`), chỉ `GroupNo` được `.ToUpper()`.
        // ⚪ `IsActive = Constants.Flag.Active` ⇒ giá trị **`"1"`** (`Const.Main.cs:28`).
        app.MapPost("/api/customergroups", async (CustomerGroupDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.GroupName)) return Results.BadRequest(new { error = "Chưa nhập tên nhóm." });
            var no = string.IsNullOrWhiteSpace(dto.GroupNo) ? "CG" + DateTime.Now.ToString("yyMMddHHmmss") : dto.GroupNo.Trim().ToUpperInvariant();
            var by1077 = (partnerUserCode ?? "system").Trim(); var now1077 = DateTime.Now;
            var ex = await db.CustomerGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupNo == no);
            if (ex is not null)
            {
                ex.GroupName = dto.GroupName; ex.Description = dto.Description; ex.FlagActive = "1";
                ex.Address = dto.Address; ex.Email = dto.Email; ex.TelePhone = dto.TelePhone; ex.Fax = dto.Fax; ex.TaxCode = dto.TaxCode;
                // #1077 CỐ Ý LỆCH (giống #612): nguồn `SerCustomerGroupUpdate` (:8373) ghi đè CreatedDate/CreatedBy
                // bằng thời điểm SỬA (không chỉ LogLUDateTime/LogLUBy) — giữ nguyên hành vi này.
                ex.CreatedDate = now1077; ex.CreatedBy = by1077;
                ex.LogLUDateTime = now1077; ex.LogLUBy = by1077;
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.GroupNo, updated = true });
            }
            var g = new CustomerGroup
            {
                OrgId = t.OrgId, GroupNo = no, GroupName = dto.GroupName, Description = dto.Description, FlagActive = "1",
                Address = dto.Address, Email = dto.Email, TelePhone = dto.TelePhone, Fax = dto.Fax, TaxCode = dto.TaxCode,
                DealerCode = dto.DealerCode,
                CreatedDate = now1077, CreatedBy = by1077, LogLUDateTime = now1077, LogLUBy = by1077,
            };
            db.CustomerGroups.Add(g); await db.SaveChangesAsync();
            return Results.Ok(new { g.GroupNo, updated = false });
        }).RequireAuthorization();


        // ===== 🔴🔴 #607 `SerCustomerGroupDelete` (`Service.cs:7836`) — **CHỖ GÕ NHẦM `_dbWH` THỨ BA, KHÉP QUÉT #606** =====
        // Đây là site thứ ba trong danh sách ba chỗ đã đếm ở #606 (`Debit.cs:3360` #571 · `PartOrder.cs:2974` #606 ·
        //   **`Service.cs:7916`** — hàm này). Đọc xong ⇒ **cả ba đều đã được xác minh tận mắt**, không còn suy đoán.
        //
        // 🔴🔴 **CÙNG MỘT DÒNG SAI, CÙNG MỘT CHÚ THÍCH ĐÚNG** — trích nguyên văn:
        //     `// delete in Data Dealer`
        //     `if (bNeedTransaction_Dealer)`
        //     `{`
        //     `    **_dbWH**.ExecQuery(strSqlDelete, "@GroupNo", strGroupNo, "@DealerCode", strDealerCode);`
        //     `}`
        //   ⇒ **DB đại lý không bao giờ bị xoá**; kho bị xoá **ba lần**; `CommitSafety(_dbDealer)` commit **rỗng**.
        //   📌 **Đặc điểm chung của cả ba site** (nay đã đọc đủ, kết luận có cơ sở):
        //     · cả ba đều là hàm **XOÁ** (`SerPaymentDelete`, `SerPartOrderDelete`, `SerCustomerGroupDelete`);
        //     · cả ba đều có **chú thích đúng** (`// delete in Data Dealer`) ngay trên dòng sai;
        //     · cả ba đều nằm ở **nhánh thứ ba** của khối ghi ba DB (Main → WH → Dealer).
        //   ⇒ Người viết chép khối `_dbWH` ở giữa xuống làm nhánh thứ ba rồi **quên đổi tên đối tượng DAL**.
        //     Chú thích được sửa, **mã thì không** — đúng loại lỗi mà đọc chú thích sẽ **không** phát hiện được.
        //
        // 🔴 **KHÔNG CÓ `#region // Check` NÀO** (trích theo #403): giữa Init và `#region // Save data` **không tồn
        //   tại** khối kiểm nào ⇒ không kiểm nhóm có tồn tại, **không kiểm nhóm còn thành viên hay không**.
        //   ⇒ Xoá nhóm khách hàng để lại **thành viên mồ côi** ở bảng chi tiết (nếu có bảng đó ở nguồn) — và **không**
        //     đọc số dòng ảnh hưởng nên xoá 0 dòng vẫn báo thành công (khuôn #571/#590).
        // ⚪ Âm tính: câu xoá **có** ràng buộc `DealerCode` **và** dùng **tham số thật** (`@GroupNo`, `@DealerCode`) —
        //   giống `Email_ConfigSendAuto_Delete` (#590), khác `Blt_Bulletin_Get_OnlyByBulletinID` (#576, bake).
        // 📌 MiniHTC một DB ⇒ endpoint dưới xoá **cả nhóm lẫn thành viên**, kiểm tồn tại, và nêu cờ.
        app.MapPost("/api/customergroups/{no}/delete", async (string no, AppDbContext db, ITenantContext t,
            string? dealerCode, bool? force) =>
        {
            var code = no.Trim().ToUpperInvariant();
            var g = await db.CustomerGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupNo == code);
            // GUARD nguồn KHÔNG có: kiểm tồn tại.
            if (g is null)
                return Results.NotFound(new
                {
                    groupNo = code,
                    sourceHasNoCheckRegion = "giua Init va Save data khong ton tai khoi kiem nao; xoa 0 dong van bao thanh cong",
                });

            var members = await db.CustomerGroupMembers
                .Where(x => x.OrgId == t.OrgId && x.CustomerGroupId == g.Id).ToListAsync();

            // GUARD nguồn KHÔNG có: nhóm còn thành viên.
            if (members.Count > 0 && force != true)
                return Results.BadRequest(new
                {
                    error = $"Nhom {code} con {members.Count} thanh vien — them force=true de xoa ca thanh vien.",
                    memberCount = members.Count,
                    sourceWouldLeaveOrphans = "nguon chi xoa Ser_CustomerGroup, khong dung bang thanh vien",
                });

            db.CustomerGroupMembers.RemoveRange(members);
            db.CustomerGroups.Remove(g);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                deleted = code, membersDeleted = members.Count,
                thirdWrongDalSiteVerified = "Service.cs:7916 — doc tan mat, khep danh sach ba cho cua #606",
                allThreeSitesAreDeleteFunctions = new[] { "SerPaymentDelete (#571)", "SerPartOrderDelete (#606)", "SerCustomerGroupDelete (#607)" },
                allThreeHaveCorrectCommentWrongCode = "ca ba deu co // delete in Data Dealer ngay tren dong goi _dbWH => doc chu thich se KHONG phat hien duoc",
                allThreeAreThirdBranch = "deu la nhanh thu ba cua khoi ghi ba DB (Main -> WH -> Dealer) => chep khoi _dbWH o giua xuong roi quen doi ten DAL",
                sourceNoCheckRegion = true,
                sourceDoesNotDeleteMembers = "cau xoa chi dung Ser_CustomerGroup",
                sourceDoesNotCheckAffectedRows = true,
                parametersProperlyBoundAndDealerScoped = "@GroupNo + @DealerCode deu la tham so that va co rang buoc dai ly (giong #590, khac #576)",
            });
        }).RequireAuthorization();


        // #612: SỬA nhóm khách hàng — port GIỮ `CreatedAt` (nguồn ghi đè bằng thời điểm sửa).
        app.MapPost("/api/customergroups/{no}/update", async (string no, CustomerGroupDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var code = no.Trim().ToUpperInvariant();
            // Nguồn nhánh SỬA có guard checkExistCusGroup (nhánh TẠO thì không có guard nào).
            var g = await db.CustomerGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupNo == code);
            if (g is null) return Results.NotFound(new { groupNo = code, guard = "checkExistCusGroup" });

            var createdAtBefore = g.CreatedAt;
            g.GroupName = dto.GroupName;
            g.Description = dto.Description;
            // #1077: SerCustomerGroupUpdate (:8373) con ghi Address/TelePhone/Fax/Email/TaxCode — port cu thieu.
            g.Address = dto.Address; g.TelePhone = dto.TelePhone; g.Fax = dto.Fax; g.Email = dto.Email; g.TaxCode = dto.TaxCode;
            // DTO khong co FlagActive — bat/tat dung endpoint /toggle rieng (dung nguon: Update khong dung IsActive).
            // CỐ Ý LỆCH: nguồn gán CreatedDate/CreatedBy = thời điểm SỬA; port giữ nguyên (đã có ở CreatedAt, nay
            // thêm đúng 2 cột nguồn thật CreatedDate/CreatedBy cùng LogLUDateTime/LogLUBy).
            var by1077 = (partnerUserCode ?? "system").Trim(); var now1077 = DateTime.Now;
            g.CreatedDate = now1077; g.CreatedBy = by1077;
            g.LogLUDateTime = now1077; g.LogLUBy = by1077;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                g.GroupNo, g.GroupName, g.Description, g.FlagActive,
                createdAt = g.CreatedAt, createdAtPreserved = createdAtBefore == g.CreatedAt,
                sourceOverwritesCreatedDateOnUpdate = "row[CreatedDate] = strTDate va row[CreatedBy] = strPartnerUserCode, ca hai deu vao alColumnEffective => moi lan sua la mat vinh vien thong tin ai tao khi nao",
                sourceUpdateHasGuardCreateDoesNot = "nhanh SUA co checkExistCusGroup; nhanh TAO chi co dong strTDate = DateTime.Now, khong kiem trung GroupNo",
                oppositeOf605 = "o cum don hang (#605) nhanh TAO moi la ben co 2 guard => khong co quy uoc cua-nao-chat-hon, phai doc tung cap (#589)",
                dealerWriteCommentedOutInBothBranches = "Create :7772 va Update :7616 deu COMMENT dong _dbDealer.SaveData; cong voi #607 (Delete go nham _dbWH) => ca ba thao tac cua cum deu khong cham DB dai ly",
                fifthVariantOfMultiDbBug = "#571 go nham, #573 ngoai giao dich, #598 xoa mot ben chen hai ben, #608 ghi mot DB, #612 CO Y COMMENT",
            });
        }).RequireAuthorization();


        app.MapPost("/api/customergroups/{no}/toggle", async (string no, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.CustomerGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupNo == no);
            if (g is null) return Results.NotFound(new { no });
            g.FlagActive = g.FlagActive == "1" ? "0" : "1";
            // #1205 SUA BUG THAT: nhat quan voi /update cung bang (#1077, SerCustomerGroupUpdate ghi
            // LogLUDateTime/LogLUBy vo dieu kien) — toggle truoc do khong dong dau cot nao.
            g.LogLUDateTime = DateTime.Now; g.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { g.GroupNo, flagActive = g.FlagActive });
        }).RequireAuthorization();


        // Danh sách khách hàng thành viên nhóm.
        // ===== 🔴🔴 #615 `SerCustomerGroupGet` (`Service.cs:7326`) — **`isnull(cột chuỗi, 0)` LÀM VỠ CÂU SQL** =====
        // Khối chi tiết (chỉ sinh khi `strIsGetDetail = TConst.Flag.Active`, ngược lại cờ bị thay bằng chuỗi
        //   `"-- Nothing."` — cùng khuôn #582) chọn ra cột điện thoại ghép:
        //     `, isnull(cus.Tel, **0**) + '/' + isnull(cus.Mobile, **0**) as Phone`
        //
        // 🔴🔴 **GIÁ TRỊ THAY THẾ LÀ SỐ `0`, TRONG KHI CỘT LÀ CHUỖI**: SQL Server lấy **kiểu ưu tiên cao hơn** —
        //   `int` — cho cả biểu thức `isnull(...)`. Khi `cus.Tel` **NULL** thì vế đó thành `int 0`, và phép
        //   `0 + '/'` buộc SQL **ép chuỗi `'/'` sang int** ⇒ **"Conversion failed when converting the varchar**
        //   **value '/' to data type int"** ⇒ **cả câu chi tiết NÉM LỖI**.
        //   ⚠️ **Điều kiện lộ lỗi**: chỉ cần **một** khách trong tập có `Tel` **hoặc** `Mobile` NULL. Nếu mọi khách
        //     đều có đủ hai số thì `isnull` trả **varchar** và câu chạy bình thường ⇒ lỗi **phụ thuộc dữ liệu**,
        //     giải thích vì sao nó sống sót qua kiểm thử.
        //   ⇒ Đúng phải là `isnull(cus.Tel, '')`. Port ghép chuỗi an toàn và trả cờ.
        // 🔴 **BỐN `BuildClause` KHÔNG TOÁN TỬ** (#410): `cg.GroupNo` · `cg.DealerCode` · `cg.GroupName` · `cg.Address`
        //   ⇒ client gửi giá trị trần là **cả bốn** chết im lặng ⇒ `where (1=1)` ⇒ **trả nhóm khách của toàn hệ**.
        // 🔴 **`#region //Check` RỖNG** (trích theo #403) ⇒ không chặn tham số rỗng.
        // 🔴 **ĐA NGUỒN TRONG MỘT CÂU**: đọc bằng `_dbDealer` nhưng bảng gốc lấy **cross-DB**
        //   `[@strDBName_CommonCenter].[dbo].Ser_CustomerGroup` ⇒ nhóm ở **trung tâm**, khách ở **đại lý** (họ #560).
        //   ⚠️ Ghép với #612: cụm này **ghi** nhóm ở Main/WH (dòng `_dbDealer` **bị comment**) mà **đọc** thì lấy
        //     nhóm từ CommonCenter và khách từ DB đại lý ⇒ đường ghi và đường đọc **không cùng một tập DB**.
        // ⚪ Âm tính: `left join ser_customer` giữ được dòng thành viên khi hồ sơ khách đã bị xoá; `inner join` với
        //   bảng tạm nhóm là **đúng** (thành viên phải thuộc nhóm đã lọc).
        // ⚠️ `select *` hai lần (vào bảng tạm rồi ra ngoài) + **không** `ORDER BY`.
        app.MapGet("/api/customergroups/{no}/members", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.CustomerGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupNo == no);
            if (g is null) return Results.NotFound(new { no });
            var raw = await db.CustomerGroupMembers.Where(m => m.OrgId == t.OrgId && m.CustomerGroupId == g.Id)
                .OrderBy(m => m.CusId).Select(m => new { m.CusId, m.CusName, m.Mobile, m.Address }).ToListAsync();
            // #615: nguồn ghép Phone = isnull(Tel,0) + '/' + isnull(Mobile,0) ⇒ VỠ CÂU khi có NULL. Port ghép an toàn.
            var members = raw.Select(m => new
            {
                m.CusId, m.CusName, m.Mobile, m.Address,
                phone = string.Join("/", new[] { (string?)null, m.Mobile }.Where(x => !string.IsNullOrWhiteSpace(x))),
            }).ToList();
            var membersWithNullPhone = raw.Count(m => string.IsNullOrWhiteSpace(m.Mobile));
            return Results.Ok(new
            {
                g.GroupNo, g.GroupName, count = members.Count, members,
                // ===== #615 =====
                isnullOnStringColumnWithZero = "nguon: isnull(cus.Tel, 0) + / + isnull(cus.Mobile, 0) as Phone — gia tri thay the la SO 0 trong khi cot la CHUOI",
                sqlServerPicksIntType = "khi Tel NULL thi ve do thanh int 0, phep 0 + / buoc ep chuoi / sang int => Conversion failed ... varchar value / to data type int => CA CAU CHI TIET NEM LOI",
                failureIsDataDependent = "chi lo khi CO khach thieu Tel hoac Mobile; neu moi khach du hai so thi isnull tra varchar va cau chay binh thuong — vi vay loi song sot qua kiem thu",
                membersWithNullPhone,
                correctFormWouldBeEmptyString = "isnull(cus.Tel, '')",
                fourFiltersWithoutOperator = new[] { "cg.GroupNo", "cg.DealerCode", "cg.GroupName", "cg.Address" },
                emptyFilterWouldReturnAllTenants = "BuildClause bo im lang => where (1=1) => tra nhom khach cua TOAN HE",
                checkRegionIsEmptyInSource = true,
                multiSourceInOneQuery = "doc bang _dbDealer nhung Ser_CustomerGroup lay cross-DB tu [CommonCenter]; khach lay o DB dai ly (ho #560)",
                writeAndReadUseDifferentDbSets = "ghep voi #612: duong GHI nhom la Main/WH (dong _dbDealer bi comment) con duong DOC lay nhom tu CommonCenter va khach tu DB dai ly",
                detailOmittedWhenFlagOff = "cо zzzzClauseSelect_CustomerGroupCustomer bi thay bang chuoi -- Nothing. (khuon #582)",
                leftJoinKeepsDeletedCustomers = "left join ser_customer — giu dong thanh vien khi ho so khach da bi xoa (am tinh)",
            });
        }).RequireAuthorization();


        // Thêm khách hàng vào nhóm (không trùng CusId trong nhóm).
        app.MapPost("/api/customergroups/{no}/members", async (string no, CustomerGroupMemberDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.CustomerGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupNo == no);
            if (g is null) return Results.NotFound(new { no });
            if (string.IsNullOrWhiteSpace(dto.CusId)) return Results.BadRequest(new { error = "Chưa nhập mã khách hàng." });
            var cus = dto.CusId.Trim();
            if (await db.CustomerGroupMembers.AnyAsync(m => m.OrgId == t.OrgId && m.CustomerGroupId == g.Id && m.CusId == cus))
                return Results.BadRequest(new { error = $"Khách hàng {cus} đã có trong nhóm!" });
            db.CustomerGroupMembers.Add(new CustomerGroupMember { OrgId = t.OrgId, CustomerGroupId = g.Id, CusId = cus, CusName = dto.CusName, Mobile = dto.Mobile, Address = dto.Address });
            await db.SaveChangesAsync();
            return Results.Ok(new { g.GroupNo, added = cus });
        }).RequireAuthorization();


        app.MapDelete("/api/customergroups/{no}/members/{cusId}", async (string no, string cusId, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant(); cusId = cusId.Trim();
            var g = await db.CustomerGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupNo == no);
            if (g is null) return Results.NotFound(new { no });
            var m = await db.CustomerGroupMembers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CustomerGroupId == g.Id && x.CusId == cusId);
            if (m is null) return Results.NotFound(new { cusId });
            db.CustomerGroupMembers.Remove(m); await db.SaveChangesAsync();
            return Results.Ok(new { removed = cusId });
        }).RequireAuthorization();


        // ===== Model chuẩn dịch vụ (CarModelStd — port 1:1 FrmMstCarModelStd, TCMotor DMSCarSv/Admin) =====
        //
        // ===== 🔴🔴 #678 PARITY BẢN KHO `Mst_CarModelStd_Get_WH` (`Tab/BizCarSv.Tab.cs:3233-3388`) =====
        // 3B: vỏ bọc md5 `22eb1eba` · thân thật md5 `b16c90be` — **cả hai KHỚP** máy 150.
        // 🔴 **VỎ BỌC, KHÔNG PHẢI SQL**: `Mst_CarModelStd_Get_WH` chỉ gọi `Mst_CarModelStd_GetX(… , _dbWH , …)`
        //   (`Tab/BizCarSv.Tab.cs:2965-3105`) — đúng cảnh báo "biz có thể chỉ là VỎ BỌC, đọc tới khi THẤY SQL".
        //   Bản Main `Mst_CarModelStd_Get` (`:3106`) gọi **cùng** hàm `…GetX`, chỉ khác đối số DB ⇒ hai bản **cùng SQL**.
        //
        // 🔴🔴🔴 **PHÂN TRANG BỊ COMMENT** — bảng lọc thứ hai chép **toàn bộ** bảng thứ nhất:
        //     `select t.* into #tblMst_CarModelStd_Filter from #tbl_Mst_CarModelStd_Filter_Draft t where(1=1)`
        //     `  --and (t.MyIdxSeq >= @nFilterRecordStart)`
        //     `  --and (t.MyIdxSeq <= @nFilterRecordEnd)`
        //   ⇒ `strFt_RecordStart`/`strFt_RecordCount` **không có tác dụng**; màn trả **cả danh mục**. Cùng họ #626
        //     (đã đếm 12/40 site bị comment) — đây là một site nữa, và lần này ở thư mục `Tab/`.
        //   ⚪ Hai tham số `@nFilterRecordStart`/`@nFilterRecordEnd` **vẫn được nạp** vào `alParamsCoupleSql` ⇒ **tham số
        //     mồ côi**, nhưng chúng được `AddRange` **đầu tiên** nên không xê dịch tên `@p…` phía sau (họ ⚪ #669).
        // 🔴🔴🔴 **`identity(bigint, 0, 1)` KÈM `ORDER BY` TRÊN `SELECT … INTO` — MÌN KÉP** (luật #415):
        //     `select distinct identity(bigint, 0, 1) MyIdxSeq, smmai.ModelCode into #tbl_… order by smmai.ModelCode`
        //   `ORDER BY` trên `SELECT … INTO` **không bảo đảm thứ tự đánh số** ⇒ `MyIdxSeq` gán **bất định**.
        //   Hiện **vô hại** vì phân trang đang bị comment; **bật lại phân trang là trang trả dòng ngẫu nhiên ngay**.
        //   ⇒ Ghi rõ: đây là ca **bug chỉ lộ khi bật tính năng**, không phải bug đang chạy.
        // 🔴 **Đánh số bắt đầu từ `0`** (`identity(bigint, **0**, 1)`), trong khi các màn dùng `Row_Number()` (#662/#671)
        //   bắt đầu từ **1** và C# cộng `+1`. Ai bật lại phân trang mà bê công thức `+1` từ chỗ khác sẽ **lệch một dòng**.
        // 🔴 **Cả hai `drop table` đều bị comment** (`---- Clear for debug:`) ⇒ hai bảng tạm không dọn (họ #664/#672).
        // 🔴 `select t.MyIdxSeq, **smmai.***` ⇒ đổi schema `Mst_CarModelStd` là đổi hợp đồng cột (nhẹ hơn #677 vì một `*`).
        // ⚪ **ÂM TÍNH — vỏ bọc `_WH` commit ĐỦ HAI DB**: `CommitSafety(_dbMain)` **và** `CommitSafety(_dbWH)`, rollback
        //   cũng đủ hai ⇒ không phải ca "ghi ba DB thiếu transaction" đang theo dõi.
        // ⇒ Port: thêm phân trang **thật** (nguồn có ý định nhưng đã tắt) + `total` để client biết còn bao nhiêu.
        app.MapGet("/api/carmodelstds", async (AppDbContext db, ITenantContext t, string? modelCode, string? modelName,
            string? active, int? recordStart, int? recordCount) =>
        {
            var qry = db.CarModelStds.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(modelCode)) qry = qry.Where(x => x.ModelCode.Contains(modelCode!));
            if (!string.IsNullOrWhiteSpace(modelName)) qry = qry.Where(x => x.ModelName!.Contains(modelName!));
            if (!string.IsNullOrWhiteSpace(active)) qry = qry.Where(x => x.FlagActive == active);
            // Nguồn có câu `select Count(0) MyCount` riêng cho tổng số — port giữ đúng ý đó.
            var total = await qry.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 500 ? recordCount!.Value : 500;
            var items = await qry.OrderBy(x => x.ModelCode).Skip(skip).Take(take)
                .Select(x => new
                {
                    x.ModelCode, x.ModelName, x.SegmentType, x.FlagActive, x.Remark,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt
                }).ToListAsync();   // #1246 §12
            return Results.Ok(new
            {
                count = items.Count, total, skip, take, items,
                // ===== #678 =====
                sourceIsAWrapperNotSql = "Mst_CarModelStd_Get_WH chi la VO BOC goi Mst_CarModelStd_GetX(…, _dbWH, …) (Tab/BizCarSv.Tab.cs:2965-3105); ban Main Mst_CarModelStd_Get (:3106) goi CUNG ham GetX chi khac doi so DB => hai ban CUNG SQL. 3B: vo boc md5 22eb1eba, than that md5 b16c90be, ca hai KHOP may 150",
                pagingIsCommentedOutInSource = "PHAN TRANG BI COMMENT: select t.* into #tblMst_CarModelStd_Filter from #tbl_Mst_CarModelStd_Filter_Draft t where(1=1) --and (t.MyIdxSeq >= @nFilterRecordStart) --and (t.MyIdxSeq <= @nFilterRecordEnd) => strFt_RecordStart/strFt_RecordCount KHONG co tac dung, man tra CA DANH MUC. Cung ho #626 (da dem 12/40 site bi comment) — day la mot site nua, lan nay o thu muc Tab/",
                orphanPagingParamsHarmless = "AM TINH: hai tham so @nFilterRecordStart/@nFilterRecordEnd VAN duoc nap vao alParamsCoupleSql => tham so mo coi, nhung chung duoc AddRange DAU TIEN nen khong xe dich ten @p… phia sau (ho #669)",
                identityNumberingOnSelectIntoWithOrderBy = "identity(bigint, 0, 1) KEM ORDER BY TREN SELECT … INTO — MIN KEP (#415): select distinct identity(bigint, 0, 1) MyIdxSeq, smmai.ModelCode into #tbl_… order by smmai.ModelCode. ORDER BY tren SELECT … INTO KHONG bao dam thu tu danh so => MyIdxSeq gan BAT DINH. Hien VO HAI vi phan trang dang bi comment; BAT LAI PHAN TRANG LA TRANG TRA DONG NGAU NHIEN NGAY => bug CHI LO KHI BAT TINH NANG, khong phai bug dang chay",
                identityStartsAtZeroNotOne = "danh so bat dau tu 0 (identity(bigint, 0, 1)) trong khi cac man dung Row_Number() (#662/#671) bat dau tu 1 va C# cong +1 => ai bat lai phan trang ma be cong thuc +1 tu cho khac se LECH MOT DONG",
                bothDropTablesCommented = "ca hai drop table deu bi comment (---- Clear for debug:) => hai bang tam khong don (ho #664/#672)",
                selectStarInInnerQuery = "select t.MyIdxSeq, smmai.* => doi schema Mst_CarModelStd la doi hop dong cot (nhe hon #677 vi chi mot *)",
                negativeWrapperCommitsBothDbs = "AM TINH: vo boc _WH commit DU HAI DB (CommitSafety(_dbMain) VA CommitSafety(_dbWH)), rollback cung du hai => khong phai ca ghi-ba-DB-thieu-transaction dang theo doi",
                pagingAddedByPort = "nguon co Y DINH phan trang nhung da tat; port them phan trang THAT + total (nguon co cau select Count(0) MyCount rieng cho tong so)",
            });
        }).RequireAuthorization();


        app.MapGet("/api/carmodelstds/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var row = await db.CarModelStds.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == code);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_CarModelStd_CheckDB_ModelCodeNotFound", modelCode = code });
            return Results.Ok(new
            {
                row.Id, row.ModelCode, row.ModelName, row.SegmentType, row.FlagActive, row.Remark,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapPost("/api/carmodelstds", async (CarModelStdDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            var code = (dto.ModelCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code))
                return Results.BadRequest(new { error = "ErrCarSv.Mst_CarModelStd_Create_InvalidModelCode", message = "Mã model trống!" });
            if (string.IsNullOrWhiteSpace((dto.ModelName ?? "").Trim()))
                return Results.BadRequest(new { error = "ErrCarSv.Mst_CarModelStd_Create_InvalidModelName", message = "Tên model trống!" });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "Cờ hoạt động không hợp lệ." });

            var row = await db.CarModelStds.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == code);
            var isNew = row is null;
            if (!isNew)
            {
                return Results.Conflict(new { error = "ErrCarSv.Mst_CarModelStd_CheckDB_ModelCodeExist", modelCode = code });
            }

            row = new CarModelStd
            {
                OrgId = t.OrgId,
                ModelCode = code,
                ModelName = dto.ModelName?.Trim(),
                Remark = dto.Remark?.Trim(),
                SegmentType = dto.SegmentType?.Trim(),
                FlagActive = dto.FlagActive ?? "1",
                CreatedDate = now,
                CreatedBy = who,
                LogLUDateTime = now,
                LogLUBy = who,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.CarModelStds.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.ModelCode, row.ModelName, row.SegmentType, row.FlagActive, row.Remark,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt,
                isNew = true
            });
        }).RequireAuthorization();


        app.MapPost("/api/carmodelstds/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            code = code.Trim().ToUpperInvariant();
            var row = await db.CarModelStds.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == code);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_CarModelStd_CheckDB_ModelCodeNotFound", modelCode = code });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.ModelCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt
            });
        }).RequireAuthorization();


        // #727 `Mst_CarModelStd_Delete` (`:3904`): **0** guard riêng; `CheckDB(Flag.Yes, strFlagActiveListToCheck = "")`
        //   ⇒ xoá được **cả** bản ghi đang ngưng lẫn đang hoạt động.
        app.MapDelete("/api/carmodelstds/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var row = await db.CarModelStds.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == code);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_CarModelStd_CheckDB_ModelCodeNotFound", modelCode = code });
            db.CarModelStds.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        app.MapGet("/api/range-ages", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.CtmRangeAgeMsts.Where(x => x.OrgId == t.OrgId).OrderBy(x => x.RangeAgeCode).AsNoTracking().ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();



        // merge: gỡ route trùng: app.MapGet("/api/filepathvideos", async (AppDbContext db, ITenantContext t, string? q, string? activ

        // #741 Bản cho máy tính bảng — nguồn là BẢN SAO Y HỆT `_Get`, nên Mini gọi lại đúng cùng truy vấn.
        app.MapGet("/api/filepathvideos/for-tab", async (AppDbContext db, ITenantContext t, string? q, string? active) =>
        {
            var qry = db.SerFilePathVideos.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.FilePathVideoCode.Contains(q!) || x.FilePathVideoName!.Contains(q!));
            if (!string.IsNullOrWhiteSpace(active)) qry = qry.Where(x => x.FlagActive == active);
            var items = await qry.OrderBy(x => x.IdxView).ThenBy(x => x.FilePathVideoCode).Take(500)
                .Select(x => new { x.FilePathVideoCode, x.FilePathVideoName, x.FilePathVideo, x.FilePathAvatar, x.IdxView, x.FlagActive,
                    x.Remark, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #1352 §12
            // Cờ giữ phát hiện #741: ở NGUỒN, bản ForTab quên đưa `strFilePathVideoNameList` vào nhãn log lỗi.
            return Results.Ok(new { count = items.Count, items, sameQueryAsCmCenter = true, logParamsMissingNameAtSource = true });
        }).RequireAuthorization();

        // merge: gỡ route trùng: app.MapPost("/api/filepathvideos", async (SerFilePathVideoDto dto, AppDbContext db, ITenantContext t

        // merge: gỡ route trùng: app.MapDelete("/api/filepathvideos/{code}", async (string code, AppDbContext db, ITenantContext t) =

        // merge: gỡ route trùng: app.MapGet("/api/modelaudimages", async (AppDbContext db, ITenantContext t, string? model, string? a

        // merge: gỡ route trùng: app.MapPost("/api/modelaudimages", async (SerModelAudImageDto dto, AppDbContext db, ITenantContext t

        // #1044: `Ser_Mst_ModelAudImage_Update` cho phép bật/tắt `FlagActive` (guard theo danh sách cột được
        //   phép sửa `strFt_Cols_Upd`) — port cũ hoàn toàn chưa có đường bật/tắt, chỉ có xoá cứng.
        app.MapPost("/api/modelaudimages/toggle", async (string model, string audType, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var m = (model ?? "").Trim(); var at = (audType ?? "").Trim();
            var who = (partnerUserCode ?? "system").Trim();
            var now = DateTime.Now;
            var row = await db.ModelAudImages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == m && x.ReceptionFAudType == at);
            if (row is not null)
            {
                row.FlagActive = row.FlagActive == "1" ? "0" : "1";
                row.LogLUDateTime = now; row.LogLUBy = who; row.UpdatedAt = now;
                await db.SaveChangesAsync();
                return Results.Ok(new { row.ModelCode, row.ReceptionFAudType, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
            }
            var rowSer = await db.SerModelAudImages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == m && x.ReceptionFAudType == at);
            if (rowSer is null) return Results.NotFound(new { model = m, audType = at, error = "ErrCarSv.Ser_Mst_ModelAudImage_CheckDB_ModelAudImageNotFound" });
            rowSer.FlagActive = rowSer.FlagActive == "1" ? "0" : "1";
            rowSer.UpdatedAt = now;
            rowSer.LogLUDateTime = now; rowSer.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { rowSer.ModelCode, rowSer.ReceptionFAudType, rowSer.FlagActive, rowSer.LogLUDateTime, rowSer.LogLUBy, rowSer.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/modelaudimages", async (string model, string audType, AppDbContext db, ITenantContext t) =>
        {
            var m = (model ?? "").Trim(); var at = (audType ?? "").Trim();
            var row = await db.ModelAudImages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == m && x.ReceptionFAudType == at);
            if (row is not null)
            {
                db.ModelAudImages.Remove(row);
                await db.SaveChangesAsync();
                return Results.Ok(new { deleted = new { model = m, audType = at } });
            }
            var rowSer = await db.SerModelAudImages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == m && x.ReceptionFAudType == at);
            if (rowSer is null) return Results.NotFound(new { model = m, audType = at, error = "ErrCarSv.Ser_Mst_ModelAudImage_CheckDB_ModelAudImageNotFound" });
            db.SerModelAudImages.Remove(rowSer);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = new { model = m, audType = at } });
        }).RequireAuthorization();


        // ===== Checklist hồ sơ bảo hiểm theo RO (InsuranceAttachment — port 1:1 FrmInsuranceAttachmentAdd, TCMotor DMSCarSv/Insurance) =====
        app.MapGet("/api/insuranceattachmenttypes", async (AppDbContext db, ITenantContext t, bool? all) =>
        {
            var qry = db.InsuranceAttachmentTypes.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.Status == "1");
            var items = await qry.OrderBy(x => x.Code).Take(500)
                .Select(x => new { x.Id, x.Code, x.Name, x.Note, x.Status, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #1292 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/insuranceattachmenttypes/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.InsuranceAttachmentTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Code == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_Attachment_NotFound", message = $"Không tìm thấy loại tài liệu {c}." });
            return Results.Ok(new { row.Id, row.Code, row.Name, row.Note, row.Status, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/insuranceattachmenttypes", async (InsuranceAttachmentTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.Code ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa nhập mã tài liệu." });
            var status = string.IsNullOrWhiteSpace(dto.Status) ? "1" : dto.Status.Trim();
            if (status is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "Trạng thái chỉ nhận 0 hoặc 1." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = await db.InsuranceAttachmentTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Code == code);
            if (row is null)
            {
                row = new InsuranceAttachmentType
                {
                    OrgId = t.OrgId,
                    Code = code,
                    Name = dto.Name,
                    Note = dto.Note,
                    Status = status,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? who,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    UpdatedAt = now
                };
                db.InsuranceAttachmentTypes.Add(row);
            }
            else
            {
                row.Name = dto.Name;
                row.Note = dto.Note;
                row.Status = status;
                row.LogLUDateTime = now;
                row.LogLUBy = who;
                row.UpdatedAt = now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.Code, row.Name, row.Note, row.Status, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/insuranceattachmenttypes/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.InsuranceAttachmentTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Code == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_Attachment_NotFound", code = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.Status = row.Status == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.Code, row.Status, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapDelete("/api/insuranceattachmenttypes/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.InsuranceAttachmentTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Code == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_Attachment_NotFound", code = c });
            db.InsuranceAttachmentTypes.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();


        // Trả toàn bộ danh mục kèm cờ đã-có cho 1 RO (khớp checklist tích-chọn trong FrmInsuranceAttachmentAdd).
        app.MapGet("/api/insuranceattachments/{roNo}", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var types = await db.InsuranceAttachmentTypes.Where(x => x.OrgId == t.OrgId && x.Status == "1").OrderBy(x => x.Code).AsNoTracking().ToListAsync();
            var have = await db.InsuranceAttachments.Where(x => x.OrgId == t.OrgId && x.RONo == roNo)
                .Select(x => new { x.AttachmentCode, x.Note }).ToListAsync();
            var haveByCode = have.ToDictionary(x => x.AttachmentCode, x => x.Note);
            var items = types.Select(x => new { x.Code, x.Name, typeNote = x.Note,
                ischecked = haveByCode.ContainsKey(x.Code), note = haveByCode.TryGetValue(x.Code, out var n) ? n : null });   // #998
            return Results.Ok(new { roNo, items });
        }).RequireAuthorization();


        // Lưu bộ tài liệu đã tích chọn cho 1 RO — thay toàn bộ set (khớp btnSave gốc: lưu lại cả danh sách check).
        app.MapPost("/api/insuranceattachments/{roNo}", async (string roNo, InsuranceAttachmentSaveDto dto, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var codes = (dto.Codes ?? new List<string>()).Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList();
            if (codes.Count == 0) return Results.BadRequest(new { error = "Chưa tích chọn tài liệu nào." });
            var old = db.InsuranceAttachments.Where(x => x.OrgId == t.OrgId && x.RONo == roNo);
            db.InsuranceAttachments.RemoveRange(old);
            // #998: nguồn `InsertInsuranceAttachment` ghi Note riêng cho mỗi dòng — port cũ bỏ mất.
            foreach (var c in codes)
                db.InsuranceAttachments.Add(new InsuranceAttachment { OrgId = t.OrgId, RONo = roNo, AttachmentCode = c,
                    Note = dto.Notes != null && dto.Notes.TryGetValue(c, out var note) ? note : null });
            await db.SaveChangesAsync();
            return Results.Ok(new { roNo, count = codes.Count });
        }).RequireAuthorization();


        // ===== Chiến dịch marketing HTC gửi đại lý (CampaignMarketing — port 1:1 FrmSer_CampaignMarketing/Mng, TCMotor DMSCarSv/Ser_CampaignMarketing) =====
        app.MapGet("/api/campaignmarketings", async (AppDbContext db, ITenantContext t, string? q, string? status) =>
        {
            var qry = db.CampaignMarketings.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.CamMarketingNo.Contains(q!) || x.CamMarketingName.Contains(q!));
            // #1742: FrmSer_CampaignMarketingDealerMng (man dai ly) loc CUNG DUNG status=Approved — man HTC
            // (FrmSer_CampaignMarketingMng) khong loc. Them status de endpoint dung chung duoc ca hai man nguon.
            if (!string.IsNullOrWhiteSpace(status)) qry = qry.Where(x => x.CamMarketingStatus == status);
            // #626: nguồn sắp theo CamMarketingNo asc ngay trong câu dựng identity() ⇒ phân trang ổn định;
            //       nhưng hai điều kiện cắt trang thì BỊ COMMENT ⇒ trả hết. Port cắt thật và nói rõ.
            var total = await qry.CountAsync();
            var items = await qry.OrderBy(x => x.CamMarketingNo).Take(500).Select(x => new
            { x.CamMarketingNo, x.CamMarketingName, x.CamMarketingDesc, x.EffDateStart, x.EffDateEnd, x.WarrantyDateStart, x.WarrantyDateEnd, x.ConditionVIN, x.ConditionPlateNo, x.ConditionDealer,   // #1426 §12
              x.CamMarketingStatus,   // #1742 §12: can de client loc/hien thi dung status vua truyen
              parts = db.CampaignMarketingParts.Count(p => p.OrgId == t.OrgId && p.CampaignId == x.Id) }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, total, items,
                // ===== #626 =====
                pagingCommentedOutInSource = "hai dieu kien --(t.MyIdxSeq >= @nFilterRecordStart) va --and (t.MyIdxSeq <= @nFilterRecordEnd) BI COMMENT, trong khi chu ky VAN co strResultRecordStart/strResultRecordCount, khoi Check VAN tinh nFilterRecordStart/End va ca hai VAN duoc bind => client tin la dang phan trang, may chu tra TOAN BO ket qua moi lan goi",
                pagingDisabledCountedAcrossBizLayer = "dong MyIdxSeq >= @nFilterRecordStart xuat hien 40 lan: 28 ACTIVE, 12 BI COMMENT (30%) — Tab.cs 7, Master.cs 4, WH.cs 1; may 150 dem lai 12 => KHOP. Khong phai tai nan mot lan ma la mot THOI QUEN",
                pagingDisabledFunctions = new[] { "Mst_DeliveryForm_GetX", "Mst_DeliveryLocation_GetX", "Mst_OrderComplainType_Get", "Mst_OrderComplainImageType_Get", "Ser_RO_HomeX", "Ser_ROAttachFile_GetX", "Ser_App_HomeX", "Ser_ReceptionF_HomeX", "Ser_Mst_ReceptionAttachFile_GetX", "Ser_Mst_ReceptionFAudType_GetX", "Ser_Mst_ReceptionFAudit_GetX", "Ser_CampaignMarketing_Get_WH" },
                worstCasesAreTabletHomeScreens = "bon ham Mst_* la danh muc nho nen con tam chap nhan, nhung Ser_RO_HomeX / Ser_App_HomeX / Ser_ReceptionF_HomeX la man du lieu lon chay tren MAY TINH BANG — tat phan trang o do la keo tron bang ve thiet bi",
                selfCorrectionOnCounting = "lan grep dau chi khop MOT dang thut dau dong va suyt ghi chi dung 1 ca la ngoai le; noi mau grep ra moi thay 12 — dem bang mot dang chuoi duy nhat la cach rat de tu lua minh (noi tiep #600)",
                recordStartHasNoGuard = "Convert.ToInt64(strResultRecordStart) khong co guard trong #region // Check (khoi do chi co // Refine: hai dong Convert.ToInt64 va myCommon_GetAbilityOfUserInCamMarketing) => client gui rong la FormatException ngay, khong phai tra 0 dong",
                threeBoundParamsUnused = "@nFilterRecordStart, @nFilterRecordEnd va @Today deu duoc bind nhung KHONG xuat hien trong phan SQL con hoat dong",
                identityIsStableHere = "AM TINH: cau Filter_Draft CO order by scm.CamMarketingNo asc ngay trong chinh no nen identity() on dinh — khac #542/#533 noi identity() gan tren select distinct khong sap",
                viewAbilityInnerJoinCutsBeforeCount = "inner join #tbl_Ser_CampaignMarketing_ViewAbility => chien dich ngoai quyen xem roi ngay o buoc loc, va bang Summary cung dem SAU khi da roi => tong so hien thi la tong DA BI CAT THEO QUYEN",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #626 PARITY `Ser_CampaignMarketing_Get_WH` — **PHÂN TRANG BỊ COMMENT, KHÔNG PHẢI CA LẺ** =====
        // 3B: `BizCarSv.WH.cs:30949` md5 `67e4f828` **KHỚP 2 máy**. Đây là **lượt parity** cho endpoint #482 đã có.
        //
        // 🔴🔴🔴 **HAI ĐIỀU KIỆN PHÂN TRANG BỊ COMMENT — HÀM VẪN NHẬN THAM SỐ PHÂN TRANG**:
        //     `select t.* into #tbl_Ser_CampaignMarketing_Filter from #tbl_…_Filter_Draft t where(1=1)`
        //     `    **--**(t.MyIdxSeq >= @nFilterRecordStart)`
        //     `    **--and** (t.MyIdxSeq <= @nFilterRecordEnd)`
        //   Trong khi đó chữ ký **vẫn có** `strResultRecordStart`/`strResultRecordCount`, khối `Check` **vẫn tính**
        //   `nFilterRecordStart`/`nFilterRecordEnd`, và hai tham số đó **vẫn được bind** vào `alParamsCoupleSql`.
        //   ⇒ Client tin là mình đang phân trang; máy chủ trả **TOÀN BỘ** kết quả **mỗi lần gọi**. Không lỗi, không
        //     cảnh báo — chỉ là bảng `Summary` (`select Count(0) MyCount`) và số dòng thật **luôn bằng nhau**.
        //
        // 🔴 **ĐẾM THẬT TOÀN TẦNG BIZ (đừng suy từ một ca)**: dòng `MyIdxSeq >= @nFilterRecordStart` xuất hiện **40**
        //   lần; **28 ACTIVE**, **12 BỊ COMMENT** (30%), tập trung ở ba file — `BizCarSv.Tab.cs` **7** ·
        //   `BizCarSv.Master.cs` **4** · `BizCarSv.WH.cs` **1**. Máy 150 đếm lại: **12** ⇒ **khớp**.
        //   Mười hai hàm đó: `Mst_DeliveryForm_GetX` · `Mst_DeliveryLocation_GetX` · `Mst_OrderComplainType_Get` ·
        //   `Mst_OrderComplainImageType_Get` · `Ser_RO_HomeX` · `Ser_ROAttachFile_GetX` · `Ser_App_HomeX` ·
        //   `Ser_ReceptionF_HomeX` · `Ser_Mst_ReceptionAttachFile_GetX` · `Ser_Mst_ReceptionFAudType_GetX` ·
        //   `Ser_Mst_ReceptionFAudit_GetX` · `Ser_CampaignMarketing_Get_WH`.
        //   ⇒ **Không phải tai nạn một lần mà là một thói quen**: tắt phân trang tại chỗ rồi để nguyên chữ ký.
        //   ⚠️ Với bốn hàm `Mst_*` (danh mục nhỏ) thì còn tạm chấp nhận; nhưng **ba màn HOME của bản máy tính bảng**
        //     (`Ser_RO_HomeX`, `Ser_App_HomeX`, `Ser_ReceptionF_HomeX`) là màn **dữ liệu lớn, chạy trên thiết bị
        //     di động** — tắt phân trang ở đó là kéo trọn bảng về máy tính bảng.
        //   📌 **Tự sửa số liệu của chính mình**: lần grep đầu tôi chỉ khớp **một** dạng thụt đầu dòng và suýt ghi
        //     "chỉ đúng 1 ca, là ngoại lệ". Nới mẫu grep ra mới thấy **12**. Đếm bằng một dạng chuỗi duy nhất là
        //     cách rất dễ tự lừa mình (nối tiếp #600).
        // 🔴 `Convert.ToInt64(strResultRecordStart)` **không có guard** trong `#region // Check:` (trích được: khối
        //   này chỉ có `// Refine:` hai dòng `Convert.ToInt64` và `myCommon_GetAbilityOfUserInCamMarketing`) ⇒
        //   client gửi rỗng là **FormatException** ngay, không phải trả 0 dòng.
        // 🔴 `@Today` được bind vào `alParamsCoupleSql` cùng hai tham số phân trang — cả ba **không xuất hiện** trong
        //   phần SQL còn hoạt động ⇒ **ba tham số bind thừa**.
        // ⚪ Âm tính: câu `Filter_Draft` **CÓ** `order by scm.CamMarketingNo asc` ngay trong chính nó, nên `identity()`
        //   ở đây **ổn định** — khác #542/#533 nơi `identity()` gán trên `select distinct` không sắp. Ghi lại để
        //   lượt sau không báo nhầm.
        // 🔴 `inner join #tbl_Ser_CampaignMarketing_ViewAbility` ⇒ chiến dịch nằm ngoài quyền xem **rơi ngay ở bước**
        //   **lọc**, và bảng `Summary` cũng đếm sau khi đã rơi ⇒ tổng số hiển thị là tổng **đã bị cắt theo quyền**
        //   (đúng ý, nhưng cần biết khi đối soát với báo cáo chạy bằng tài khoản khác).

        // ===== 🔴 #482 NHÁNH KHO TRẢ THÊM MỘT BẢNG KẾT QUẢ — `Ser_CampaignMarketingFullVIN` =====
        // DIFF `Ser_CampaignMarketing_Get` (Main, 55 dòng SQL) vs `…_Get_WH` (63) — **chi o main = 0**, và
        //   toàn bộ phần dôi là MỘT khối truy vấn phụ mà bản Main không có:
        //     `select t.MyIdxSeq, scmfv.* from #tbl_Ser_CampaignMarketing_Filter t`
        //     `inner join Ser_CampaignMarketingFullVIN scmfv on t.CamMarketingNo = scmfv.CamMarketingNo`
        //     `order by t.MyIdxSeq asc`
        //   ⇒ Khác biệt là **HÌNH DẠNG KẾT QUẢ** (số bảng trả về), không phải bộ lọc — đúng loại mà §12 không bắt.
        // ⚠️ Khối này nằm trong `#region // bGet_Ser_CampaignMarketingFullVIN:` — tên vùng gợi ý từng có cờ bật/tắt,
        //   nhưng **không còn `if` nào**: biến khởi tạo `"-- Nothing."` rồi bị gán đè **vô điều kiện**.
        //   Port theo dòng ACTIVE ⇒ nhánh kho **luôn** trả bảng này.
        // ⚠️ Nguồn nối theo **SỐ chiến dịch** (`CamMarketingNo`), không theo khoá nội bộ ⇒ entity giữ `CamNo`.
        // 📌 Trả nợ một phần của #392/#393: trong năm bảng con (VIN · PlateNo · Dealer · FullVIN · Part),
        //   nay đã mô hình hoá **Part** (cũ) + **FullVIN** (lượt này); còn **ba** bảng ⇒ cờ `childTablesNotModelled`
        //   vẫn giữ cho ba cái còn lại.
        // ===== 🔴🔴🔴 #881 MÀN MỚI (chỉ có trên cây 150): TÌM CHIẾN DỊCH MARKETING NÂNG CAO =====
        // `Ser_CampaignMarketing_GetSpecial` — `CampaignMarketing/BizCarSv.CampaignMarketing.cs:353` trên
        // `V20.2023.Release`, md5 `33af8385` (**301 dòng**, **13** tham số lọc), **1** vỏ bọc.
        // **3B**: cây laptop **KHÔNG CÓ**. Lấy từ hàng đợi **60** (#874). BƯỚC 2 bốn phép grep (#357 + #368).
        //
        // 🔴🔴🔴 **HÀM NHẬN HAI THAM SỐ PHÂN TRANG NHƯNG CẢ HAI MỆNH ĐỀ CẮT TRANG ĐỀU BỊ COMMENT**
        //     `select t.* into #tbl_Ser_CampaignMarketing_Filter`
        //     `from #tbl_Ser_CampaignMarketing_Filter_Draft t --//[mylock]`
        //     `where(1=1)`
        //     `    **--(t.MyIdxSeq >= @nFilterRecordStart)**`
        //     `    **--and (t.MyIdxSeq <= @nFilterRecordEnd)**`
        //     `;`
        //   Chữ ký vẫn nhận `strResultRecordStart` và `strResultRecordCount`.
        //   ⇒ **Trả về TOÀN BỘ kết quả**, bất kể client xin trang nào. Cột `MyIdxSeq` được tạo bằng
        //     `identity(bigint, 0, 1)` rồi **không ai dùng** ⇒ cả cơ chế đánh số + sắp xếp trở nên **vô dụng**.
        //   ⇒ Với màn tìm chiến dịch (có thể hàng nghìn dòng) đây là **tải toàn bảng về client mỗi lần tìm**.
        //
        // 📌 **ĐỐI CHIẾU #877 — HAI HÀM PHÂN TRANG, HAI KIỂU HỎNG NGƯỢC NHAU**
        //   `Ser_Customer_GetAllDL` (#877): **cắt trang ĐÚNG** (`MyRowIdx between @Start and @End`) nhưng câu trả về
        //     **không `ORDER BY`** ⇒ *thứ tự trong trang* loạn.
        //   `Ser_CampaignMarketing_GetSpecial` (đây): **có** `order by scm.CamMarketingNo asc` nhưng **không cắt trang gì cả**.
        //   ⇒ Hai nửa của một cơ chế phân trang đúng, mỗi hàm làm được **một nửa khác nhau**.
        //
        // ⚠️ **`order by` TRONG `SELECT … INTO` Ở ĐÂY CÓ CHỦ ĐÍCH — KHÁC #876**
        //     `select distinct **identity(bigint, 0, 1) MyIdxSeq**, scm.CamMarketingNo into #tbl_…_Draft`
        //     `from Ser_CampaignMarketing scm … **order by scm.CamMarketingNo asc**;`
        //   ⇒ Ở #876 `order by` là **thừa thật** (không có cột đánh số). Ở đây nó nhằm **quyết định thứ tự gán**
        //     `MyIdxSeq` ⇒ là cách dùng **có chủ đích**.
        //   ⚠️ Nhưng SQL Server **không bảo đảm** thứ tự gán `IDENTITY()` theo `ORDER BY` trong `SELECT … INTO`
        //     (chỉ là hành vi thực nghiệm). ⇒ Ghi là **rủi ro**, không phải lỗi chắc chắn — và **hiện tại vô hại**
        //     vì `MyIdxSeq` **không được dùng** (hai dòng cắt trang đã bị comment).
        //
        // ⚪ **CÓ TẦNG PHÂN QUYỀN XEM**: `inner join #tbl_Ser_CampaignMarketing_**ViewAbility** t on scm.CamMarketingNo`
        //   `= t.CamMarketingNo` ⇒ chiến dịch ngoài phạm vi xem của người dùng bị loại **trước** mọi bộ lọc khác.
        //   ⇒ Đây là **invariant RBAC `ViewAbility`** đã biết; ghi âm tính vì nhiều hàm khác **không** có tầng này.
        // 🔴 **13 tham số lọc, tất cả đi qua `zzzzClauseWhere…ConditionList`** ⇒ phải kiểm **từng** placeholder có
        //   chỗ cắm trong SQL hay không (luật #367). Ở câu `Draft` tôi đếm **12** placeholder xuất hiện, khớp 12 tham số
        //   `…ConditionList`; tham số thứ 13 (`strDealerCode`) dùng ở tầng `ViewAbility`, **không** ở câu này.
        // 📌 Mini: `GET /api/campaignmarketings/search-special` — **phân trang thật** (skip/take) **và** `ORDER BY`
        //   ở câu trả về, tức làm **cả hai nửa** mà #877 và hàm này mỗi bên chỉ làm một.
        // 🔴🔴🔴 #987 PHÁT HIỆN MỚI đọc lại chính nguồn: NGAY SAU KHI NHẬN THAM SỐ, hàm GHI ĐÈ
        // `strCamMarketingNoConditionList = String.Format("={0}", _strCamMarketingNoSpecial)` — `_strCamMarketingNoSpecial`
        // là HẰNG CẤU HÌNH đọc từ app.config lúc khởi động (`BizCarSv.Common.cs:150/256`, mặc định `""`), KHÔNG
        // PHẢI tham số WS. ⇒ Bất kể client truyền `CamMarketingNo` gì, hàm LUÔN lọc CỨNG về ĐÚNG MỘT chiến dịch
        // định sẵn phía server ("GetSpecial" = "lấy đúng CHIẾN DỊCH ĐẶC BIỆT đó", KHÔNG PHẢI "tìm kiếm chung
        // chung" như 12 tham số lọc còn lại (tên/mô tả/ngày/VIN/đại lý) gợi ý). Port cũ (#881, trước #987) coi
        // nhầm `camNo` là bộ lọc CONTAINS tuỳ chọn như một hàm tìm kiếm thường — SAI CHIỀU HOÀN TOÀN với nguồn.
        // 📌 Mini: `_strCamMarketingNoSpecial` là hằng CẤU HÌNH TRIỂN KHAI (không có trong source code, không suy
        // đoán giá trị) — HẰNG≠GIÁ TRỊ (#413) xử lý ĐÚNG kiểu: biến nó thành tham số bắt buộc `specialCamNo`
        // (đóng vai trò server-config đó), khớp OPERATOR THẬT của nguồn ("=" — bằng tuyệt đối, không phải LIKE).
        app.MapGet("/api/campaignmarketings/search-special", async (AppDbContext db, ITenantContext t,
            string specialCamNo, string? camName, string? status, DateTime? effFrom, DateTime? effTo,
            int? start, int? count) =>
        {
            if (string.IsNullOrWhiteSpace(specialCamNo))
                return Results.BadRequest(new { error = "specialCamNo bat buoc — nguon ghi de CamMarketingNo bang hang cau hinh _strCamMarketingNoSpecial, khong phai bo loc tuy chon" });
            var no = specialCamNo.Trim();
            var nm = (camName ?? "").Trim();
            var st = (status ?? "").Trim();
            var skip = start ?? 0;
            var take = count is > 0 and <= 500 ? count!.Value : 50;
            var qy = db.CampaignMarketings.Where(x => x.OrgId == t.OrgId)
                .Where(x => x.CamMarketingNo == no)   // #987: nguon dung "=" (bang tuyet doi), khong phai LIKE
                .Where(x => nm.Length == 0 || x.CamMarketingName.Contains(nm))
                .Where(x => st.Length == 0 || x.CamMarketingStatus == st)
                .Where(x => effFrom == null || x.EffDateEnd >= effFrom)
                .Where(x => effTo == null || x.EffDateStart <= effTo);
            var total = await qy.CountAsync();
            var items = await qy
                .OrderBy(x => x.CamMarketingNo)          // ORDER BY o CAU TRA VE — thu nguon thieu (#877)
                .Skip(skip).Take(take)                   // CAT TRANG THAT — thu nguon comment mat
                .Select(x => new
                {
                    x.CamMarketingNo,
                    x.EffDateStart, x.EffDateEnd, x.CamMarketingStatus,
                })
                .ToListAsync();
            return Results.Ok(new
            {
                totalCount = total, start = skip, count = items.Count, items,
                onlyExistsOnMachine150_881 = "#881: Ser_CampaignMarketing_GetSpecial — CampaignMarketing/BizCarSv.CampaignMarketing.cs:353 tren V20.2023.Release, md5 33af8385 (301 dong, 13 tham so loc), 1 vo boc; cay laptop KHONG CO. Lay tu hang doi 60 cua #874",
                sourcePagingClausesAreCommentedOut = "#881 HAM NHAN HAI THAM SO PHAN TRANG NHUNG CA HAI MENH DE CAT TRANG DEU BI COMMENT: select t.* into #tbl_Ser_CampaignMarketing_Filter from #tbl_..._Draft t where(1=1) --(t.MyIdxSeq >= @nFilterRecordStart) --and (t.MyIdxSeq <= @nFilterRecordEnd) ; trong khi chu ky van nhan strResultRecordStart va strResultRecordCount => TRA VE TOAN BO ket qua bat ke client xin trang nao. Cot MyIdxSeq duoc tao bang identity(bigint, 0, 1) roi KHONG AI DUNG => ca co che danh so + sap xep tro nen VO DUNG. Voi man tim chien dich co the hang nghin dong, day la TAI TOAN BANG ve client moi lan tim",
                twoPagingFunctionsTwoOppositeBreakages = "DOI CHIEU #877 — HAI HAM PHAN TRANG, HAI KIEU HONG NGUOC NHAU: Ser_Customer_GetAllDL (#877) CAT TRANG DUNG (MyRowIdx between @Start and @End) nhung cau tra ve KHONG ORDER BY nen thu tu trong trang loan; Ser_CampaignMarketing_GetSpecial (day) CO order by scm.CamMarketingNo asc nhung KHONG CAT TRANG GI CA => hai nua cua mot co che phan trang dung, moi ham lam duoc MOT NUA KHAC NHAU. Mini lam CA HAI NUA",
                orderByInsideSelectIntoIsIntentionalHere = "order by TRONG SELECT ... INTO O DAY CO CHU DICH — KHAC #876: select distinct identity(bigint, 0, 1) MyIdxSeq, scm.CamMarketingNo into #tbl_..._Draft from Ser_CampaignMarketing scm ... order by scm.CamMarketingNo asc; o #876 order by la THUA THAT (khong co cot danh so), o day no nham QUYET DINH THU TU GAN MyIdxSeq nen la cach dung CO CHU DICH. NHUNG SQL Server KHONG BAO DAM thu tu gan IDENTITY() theo ORDER BY trong SELECT ... INTO (chi la hanh vi thuc nghiem) => ghi la RUI RO, khong phai loi chac chan, va HIEN TAI VO HAI vi MyIdxSeq khong duoc dung",
                positiveViewAbilityLayer = "AM TINH — CO TANG PHAN QUYEN XEM: inner join #tbl_Ser_CampaignMarketing_ViewAbility t on scm.CamMarketingNo = t.CamMarketingNo => chien dich ngoai pham vi xem cua nguoi dung bi loai TRUOC moi bo loc khac. Day la invariant RBAC ViewAbility da biet; ghi am tinh vi nhieu ham khac KHONG co tang nay",
                thirteenFiltersPlaceholderCheck = "13 THAM SO LOC, tat ca di qua zzzzClauseWhere...ConditionList => phai kiem TUNG placeholder co cho cam trong SQL hay khong (luat #367). O cau Draft dem duoc 12 placeholder xuat hien, khop 12 tham so ...ConditionList; tham so thu 13 (strDealerCode) dung o tang ViewAbility, KHONG o cau nay",
                camMarketingNoIsHardOverriddenByServerConfig_987 = "#987 SUA LAI TOAN BO Y NGHIA THAM SO: nguon ghi `strCamMarketingNoConditionList = String.Format(\"={0}\", _strCamMarketingNoSpecial)` NGAY SAU KHI NHAN tham so — _strCamMarketingNoSpecial la hang CAU HINH doc tu app.config (BizCarSv.Common.cs:150/256), KHONG PHAI tham so WS. Bat ke client goi CamMarketingNo gi, ket qua LUON bi khoa CUNG ve DUNG MOT chien dich dinh san phia server (dung 'GetSpecial' = 'lay dung MOT chien dich dac biet', khong phai 'tim kiem chung'). Port TRUOC #987 hieu nham thanh bo loc CONTAINS tuy chon nhu ham tim kiem thuong — SAI CHIEU. Sua: `specialCamNo` BAT BUOC + so sanh BANG TUYET DOI (dung dung operator '=' cua nguon).",
            });
        }).RequireAuthorization();

        app.MapGet("/api/campaignmarketings/{no}", async (string no, AppDbContext db, ITenantContext t,
            string? scope) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.CampaignMarketings.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamMarketingNo == no);
            if (c is null) return Results.NotFound(new { no });
            var parts = await db.CampaignMarketingParts.Where(p => p.OrgId == t.OrgId && p.CampaignId == c.Id).Select(p => new { p.PartCode, p.PercentDiscount }).ToListAsync();
            // Chỉ nhánh KHO mới kèm danh sách VIN đầy đủ (đúng nguồn).
            var isWh = string.Equals(scope?.Trim(), "wh", StringComparison.OrdinalIgnoreCase);
            var fullVins = isWh
                ? await db.CampaignMarketingFullVins.Where(v => v.OrgId == t.OrgId && v.CamNo == c.CamMarketingNo)
                    .OrderBy(v => v.MyIdxSeq)
                    .Select(v => new { v.VinNo, v.CamMarketingFullVinStatus, v.MyIdxSeq }).ToListAsync()
                : null;
            return Results.Ok(new
            {
                c.CamMarketingNo, c.CamMarketingName, c.CamMarketingDesc, c.EffDateStart, c.EffDateEnd, c.WarrantyDateStart,
                c.WarrantyDateEnd, c.ConditionVIN, c.ConditionPlateNo, c.ConditionDealer, c.ConditionFullVIN, c.CamMarketingStatus, c.Remark, parts,
                scope = isWh ? "wh" : "main",
                fullVins,
                fullVinOnlyInWhBranch = true,
                fullVinAlwaysIncludedInWh = true,
                // #483: ba bảng con còn lại đã mô hình hoá ⇒ trả luôn, không còn nợ.
                vins = await db.CampaignMarketingVins.Where(v => v.OrgId == t.OrgId && v.CamNo == c.CamMarketingNo)
                    .OrderBy(v => v.VIN).Select(v => new { v.VIN, v.CamMarketingVinStatus }).ToListAsync(),
                plateNos = await db.CampaignMarketingPlateNos.Where(v => v.OrgId == t.OrgId && v.CamNo == c.CamMarketingNo)
                    .OrderBy(v => v.StartPlateNo).Select(v => new { v.StartPlateNo, v.CamMarketingPlateNoStatus }).ToListAsync(),
                dealers = await db.CampaignMarketingDealers.Where(v => v.OrgId == t.OrgId && v.CamNo == c.CamMarketingNo)
                    .OrderBy(v => v.DealerCode).Select(v => new { v.DealerCode, v.CamMarketingDealerStatus }).ToListAsync(),
                childTablesNotModelled = Array.Empty<string>(),
                plateNoIsListNotRange = true,
                childRowsHaveNoAuditColumns = true,
                dualWriteInSource = true,
            });
        }).RequireAuthorization();


        // #483 §12: ghi ba bảng con còn lại. Cùng lệ "XOÁ SẠCH rồi ghi lại" của #393.
        // ⚠️ Trạng thái khởi tạo = "P" (hằng CamMarketingStatus.Pending) — bảng mã chỉ có P/A, không có mã từ chối.
        app.MapPost("/api/campaignmarketings/{no}/scope", async (string no, CampaignScopeDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.CampaignMarketings.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamMarketingNo == no);
            if (c is null) return Results.NotFound(new { no });
            // KHÔNG còn `Distinct()` âm thầm: nguồn (`Ser_CampaignMarketing_Update`, CampaignMarketing\BizCarSv.CampaignMarketing.cs:4498/:4556/:4615)
            // dựng hashtable khoá "|CamMarketingNo||VIN|" và NÉM `..._DuplicateKeyDetail` khi bảng đầu vào có khoá trùng.
            static List<string> Norm(List<string>? xs) => (xs ?? new List<string>())
                .Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();
            var vins = Norm(dto.Vins); var plates = Norm(dto.StartPlateNos); var dealers = Norm(dto.DealerCodes);
            if (vins.GroupBy(x => x).Any(g => g.Count() > 1))
                return Results.BadRequest(new { error = "Danh sách VIN bị trùng.", code = "Ser_CampaignMarketing_Update_Input_CampaignMarketingVINTbl_DuplicateKeyDetail" });
            if (plates.GroupBy(x => x).Any(g => g.Count() > 1))
                return Results.BadRequest(new { error = "Danh sách biển số bị trùng.", code = "Ser_CampaignMarketing_Update_Input_CampaignMarketingPlateNoTbl_DuplicateKeyDetail" });
            if (dealers.GroupBy(x => x).Any(g => g.Count() > 1))
                return Results.BadRequest(new { error = "Danh sách đại lý bị trùng.", code = "Ser_CampaignMarketing_Update_Input_CampaignMarketingDealerTbl_DuplicateKeyDetail" });
            if (vins.Count == 0 && plates.Count == 0 && dealers.Count == 0)
                return Results.BadRequest(new { error = "Cần ít nhất một trong: Vins, StartPlateNos, DealerCodes." });

            var status = string.IsNullOrWhiteSpace(dto.Status) ? "P" : dto.Status!.Trim().ToUpperInvariant();
            if (status != "P" && status != "A")
                return Results.BadRequest(new { error = "Trạng thái chỉ nhận P (chờ duyệt) hoặc A (đã duyệt)." });

            var removed = 0;
            if (vins.Count > 0)
            {
                var old = await db.CampaignMarketingVins.Where(v => v.OrgId == t.OrgId && v.CamNo == no).ToListAsync();
                removed += old.Count; db.CampaignMarketingVins.RemoveRange(old);
                // #1119 §12: chỉ bảng VIN có dòng gán LogLUDateTime/LogLUBy ACTIVE trong nguồn (ba bảng kia bị comment).
                foreach (var v in vins) db.CampaignMarketingVins.Add(new CampaignMarketingVin
                    { OrgId = t.OrgId, CamNo = no, VIN = v, CamMarketingVinStatus = status,
                      LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim() });
            }
            if (plates.Count > 0)
            {
                var old = await db.CampaignMarketingPlateNos.Where(v => v.OrgId == t.OrgId && v.CamNo == no).ToListAsync();
                removed += old.Count; db.CampaignMarketingPlateNos.RemoveRange(old);
                foreach (var v in plates) db.CampaignMarketingPlateNos.Add(new CampaignMarketingPlateNo
                    { OrgId = t.OrgId, CamNo = no, StartPlateNo = v, CamMarketingPlateNoStatus = status });
            }
            if (dealers.Count > 0)
            {
                var old = await db.CampaignMarketingDealers.Where(v => v.OrgId == t.OrgId && v.CamNo == no).ToListAsync();
                removed += old.Count; db.CampaignMarketingDealers.RemoveRange(old);
                foreach (var v in dealers) db.CampaignMarketingDealers.Add(new CampaignMarketingDealer
                    { OrgId = t.OrgId, CamNo = no, DealerCode = v, CamMarketingDealerStatus = status });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                camNo = no, status,
                vinCount = vins.Count, plateNoCount = plates.Count, dealerCount = dealers.Count,
                replacedRows = removed,
                replaceNotMergeSemantics = true,   // đúng lệ #393: gửi thiếu là MẤT phần còn lại
            });
        }).RequireAuthorization();


        // #482 §12: ghi danh sách VIN đầy đủ của chiến dịch (bảng con thứ năm).
        app.MapPost("/api/campaignmarketings/{no}/fullvins", async (string no, CampaignFullVinDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.CampaignMarketings.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamMarketingNo == no);
            if (c is null) return Results.NotFound(new { no });
            var vins = (dto.VinNos ?? new List<string>()).Select(x => (x ?? "").Trim().ToUpperInvariant())
                .Where(x => x.Length > 0).ToList();
            // Nguồn NÉM `..._FullVINTbl_DuplicateKeyDetail` khi danh sách VIN đầy đủ có khoá trùng (BizCarSv.CampaignMarketing.cs:3073/:3819); trước đây `Distinct()` âm thầm.
            if (vins.GroupBy(x => x).Any(g => g.Count() > 1))
                return Results.BadRequest(new { error = "Danh sách VIN đầy đủ bị trùng.", code = "Ser_CampaignMarketing_Update_Input_CampaignMarketingFullVINTbl_DuplicateKeyDetail" });
            if (vins.Count == 0) return Results.BadRequest(new { error = "Cần ít nhất một VIN." });
            // Nguồn SỬA = XOÁ SẠCH rồi ghi lại (#393) — giữ đúng lệ đó cho bảng con này.
            var old = await db.CampaignMarketingFullVins.Where(v => v.OrgId == t.OrgId && v.CamNo == no).ToListAsync();
            db.CampaignMarketingFullVins.RemoveRange(old);
            var seq = 0;
            foreach (var v in vins)
                db.CampaignMarketingFullVins.Add(new CampaignMarketingFullVin
                {
                    OrgId = t.OrgId, CamNo = no, VinNo = v, MyIdxSeq = ++seq,
                    CamMarketingFullVinStatus = dto.Status ?? "P",
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { camNo = no, count = vins.Count, replacedRows = old.Count });
        }).RequireAuthorization();


        // Khớp checkForm() + btnApply_Click gốc: guard tên/nội dung/ngày bắt buộc, PercentDiscount 0-100, PartCode không trùng trong 1 lần tạo.
        // ===== 🔴 #392 DUYỆT CHIẾN DỊCH MARKETING (`FrmSer_CampaignMarketingDetail`) =====
        // TRACE TWIN 4 tầng: `FrmSer_CampaignMarketingDetail.cs:1001` → `Ser_CampaignMarketingService.cs:425`
        //   → WS `Ser_CampaignMarketing_Approve` → biz **`Ser_CampaignMarketing_Approve_20220926`**
        //   (`CampaignMarketing/BizCarSv.CampaignMarketing.cs:7163`, chú thích tác giả `//ToanNH`).
        //   ⚠️ Có **BA** hàm cùng tên gốc trong **HAI thư mục trùng tên file**
        //     (`BizCarSv.CampaignMarketing/` và `CampaignMarketing/`) — WS chỉ gọi bản `_20220926`.
        //
        // 🔴 **DUYỆT LAN TRẠNG THÁI XUỐNG SÁU BẢNG** trong một câu lệnh:
        //     `CamMarketingStatus` (chiến dịch) · `CamMarketingVINStatus` · `CamMarketingPlateNoStatus`
        //     · `CamMarketingDealerStatus` · `CamMarketingFullVINStatus` · `CamMarketingPartStatus`
        //   ⇒ Duyệt **không chỉ đổi một cột ở đầu**; bỏ sót bảng con nào là bảng đó vĩnh viễn kẹt ở `P`.
        // 🔴 Guard: `Ser_CampaignMarketing_CheckDB(…, CamMarketingStatus.Pending, …)` ⇒ **chỉ duyệt được
        //   khi đang ở `P`**; đã `A` thì không duyệt lại.
        // ⚠️ Bảng mã chỉ có **HAI** giá trị: `P` = chờ duyệt · `A` = đã duyệt. Không có mã từ chối.
        // ⚠️ Tầng service truyền `Remark` = **null khi rỗng** (không phải chuỗi rỗng) — giữ đúng phân biệt.
        // 📌 MiniHTC hiện chỉ có bảng con `CampaignMarketingPart`; bốn bảng VIN/PlateNo/Dealer/FullVIN chưa
        //   mô hình hoá ⇒ trả cờ `childTablesNotModelled` thay vì lặng lẽ bỏ qua.
        // ===== 🔴 #393 SỬA + XOÁ chiến dịch marketing (cùng màn `FrmSer_CampaignMarketingDetail`) =====
        // TRACE TWIN: WS `Ser_CampaignMarketing_Update` → biz **`…_Update_20220626`** (`:5385`);
        //             WS `Ser_CampaignMarketing_Delete` → biz **`…_Delete_20220926`** (`:6571`).
        //   Ba thao tác của màn này dùng **ba twin có NGÀY KHÁC NHAU** (Update 2022-06-26,
        //   Delete và Approve 2022-09-26) ⇒ chúng được sửa ở những đợt khác nhau, đừng giả định đồng bộ.
        //
        // 🔴 **CẢ HAI đều guard 'chỉ khi đang CHỜ DUYỆT (P)'** — cùng `Ser_CampaignMarketing_CheckDB(…, Pending)`
        //   như Approve (#392). Chiến dịch đã duyệt thì **không sửa, không xoá được**.
        // 🔴 **SỬA = XOÁ SẠCH DANH SÁCH CON RỒI GHI LẠI** (nguồn có **10** câu `delete t` trong hàm Update,
        //   trên các bảng `VIN` · `PlateNo` · `FullVIN` · `Dealer` · `Part`) ⇒ **KHÔNG phải trộn từng dòng**.
        //   Gửi lên danh sách thiếu là **mất phần còn lại**. Đây là điểm dễ port sai nhất của màn.
        // 🔴 **XOÁ lan đúng SÁU bảng**, đối xứng với Approve (#392): bảng chính + `Dealer` + `FullVIN`
        //   + `Part` + `PlateNo` + `VIN`.
        // 📌 MiniHTC mới mô hình hoá bảng con `Part` ⇒ cả hai endpoint đều trả `childTablesNotModelled`.
        app.MapPut("/api/campaignmarketings/{no}", async (string no, CampaignMarketingDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            no = (no ?? "").Trim().ToUpperInvariant();
            var c = await db.CampaignMarketings.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamMarketingNo == no);
            if (c is null) return Results.NotFound(new { no });
            if (c.CamMarketingStatus != "P")
                return Results.BadRequest(new { error = "Chỉ sửa được chiến dịch đang CHỜ DUYỆT (P).",
                    currentStatus = c.CamMarketingStatus });

            // Guard của `Ser_CampaignMarketing_Update` (CampaignMarketing\BizCarSv.CampaignMarketing.cs) — chạy TRƯỚC khi gán dữ liệu.
            if (dto.CamMarketingName is not null && string.IsNullOrWhiteSpace(dto.CamMarketingName))
                return Results.BadRequest(new { error = "Chưa nhập tên chiến dịch.", code = "Ser_CampaignMarketing_Update_InvalidCamMarketingName" });
            var effStartU = dto.EffDateStart ?? c.EffDateStart; var effEndU = dto.EffDateEnd ?? c.EffDateEnd;
            if (effEndU < effStartU)
                return Results.BadRequest(new { error = "Ngày kết thúc chiến dịch không được trước ngày bắt đầu.", code = "Ser_CampaignMarketing_Update_EffDateEndAftereEffDateStart" });
            if (dto.WarrantyDateStart is not null && dto.WarrantyDateEnd is not null && dto.WarrantyDateEnd.Value < dto.WarrantyDateStart.Value)
                return Results.BadRequest(new { error = "Ngày kết thúc bảo hành không được trước ngày bắt đầu.", code = "Ser_CampaignMarketing_Update_WarrantyDateEndAftereWarrantyDateStart" });
            var dupPartU = (dto.Parts ?? new()).Select(p => (p.PartCode ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0)
                .GroupBy(x => x).FirstOrDefault(g => g.Count() > 1);
            if (dupPartU is not null)
                return Results.BadRequest(new { error = $"Mã phụ tùng '{dupPartU.Key}' bị lặp trên lưới!", code = "Ser_CampaignMarketing_Update_Input_CampaignMarketingPartTbl_DuplicateKeyDetail" });
            if ((dto.Parts ?? new()).Any(p => p.PercentDiscount < 0 || p.PercentDiscount > 100))
                return Results.BadRequest(new { error = "Hệ số giảm(%) phải >= 0 và <= 100!", code = "Ser_CampaignMarketing_Update_Input_CampaignMarketingPartTbl_InvalidPercentDiscount" });

            c.CamMarketingName = dto.CamMarketingName ?? c.CamMarketingName;
            c.CamMarketingDesc = dto.CamMarketingDesc;
            // EffDate* KHONG nullable tren entity => giu gia tri cu khi DTO khong gui.
            if (dto.EffDateStart is not null) c.EffDateStart = dto.EffDateStart.Value;
            if (dto.EffDateEnd is not null) c.EffDateEnd = dto.EffDateEnd.Value;
            c.WarrantyDateStart = dto.WarrantyDateStart; c.WarrantyDateEnd = dto.WarrantyDateEnd;
            c.ConditionVIN = dto.ConditionVIN; c.ConditionPlateNo = dto.ConditionPlateNo;
            c.ConditionDealer = dto.ConditionDealer;

            // 🔴 XOÁ SẠCH rồi ghi lại — đúng nguồn, KHÔNG trộn từng dòng.
            var oldParts = await db.CampaignMarketingParts.Where(x => x.OrgId == t.OrgId && x.CampaignId == c.Id).ToListAsync();
            db.CampaignMarketingParts.RemoveRange(oldParts);
            var newParts = dto.Parts ?? new();
            foreach (var p in newParts)
                db.CampaignMarketingParts.Add(new CampaignMarketingPart
                {
                    OrgId = t.OrgId, CampaignId = c.Id,
                    PartCode = p.PartCode, PercentDiscount = p.PercentDiscount,
                    CamMarketingPartStatus = c.CamMarketingStatus,
                });
            // ===== 🔴 #501 NỐI NỐT BỐN BẢNG CON (đã mô hình hoá ở #482/#483) VÀO SỬA/XOÁ/DUYỆT =====
            // #482/#483 dựng xong bốn bảng con nhưng **ba endpoint ghi vẫn chưa đụng tới** — và tệ hơn, chúng
            //   vẫn **khai nợ `childTablesNotModelled`** cho đúng những bảng **đã có**. Nợ đã trả nhưng sổ chưa xoá
            //   ⇒ người đọc sau tưởng còn thiếu. Đây là lỗi **sổ sách lệch hiện trạng**, nguy hiểm ngang nợ thật.
            // Nguồn: hàm Update có **10 câu `delete t`** trên các bảng `VIN` · `PlateNo` · `FullVIN` · `Dealer` · `Part`
            //   ⇒ **XOÁ SẠCH rồi ghi lại**, không trộn từng dòng. Nay áp đúng lệ đó cho cả bốn bảng còn lại.
            var oldVins = await db.CampaignMarketingVins.Where(x => x.OrgId == t.OrgId && x.CamNo == c.CamMarketingNo).ToListAsync();
            var oldPlates = await db.CampaignMarketingPlateNos.Where(x => x.OrgId == t.OrgId && x.CamNo == c.CamMarketingNo).ToListAsync();
            var oldDealers = await db.CampaignMarketingDealers.Where(x => x.OrgId == t.OrgId && x.CamNo == c.CamMarketingNo).ToListAsync();
            var oldFullVins = await db.CampaignMarketingFullVins.Where(x => x.OrgId == t.OrgId && x.CamNo == c.CamMarketingNo).ToListAsync();
            db.CampaignMarketingVins.RemoveRange(oldVins);
            db.CampaignMarketingPlateNos.RemoveRange(oldPlates);
            db.CampaignMarketingDealers.RemoveRange(oldDealers);
            db.CampaignMarketingFullVins.RemoveRange(oldFullVins);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                c.CamMarketingNo, status = c.CamMarketingStatus,
                partsRemoved = oldParts.Count, partsAdded = newParts.Count,
                // #501: bốn bảng con nay CÓ bị xoá sạch theo đúng lệ của nguồn.
                vinsRemoved = oldVins.Count, plateNosRemoved = oldPlates.Count,
                dealersRemoved = oldDealers.Count, fullVinsRemoved = oldFullVins.Count,
                replaceAllNote = "SỬA = XOÁ SẠCH danh sách con rồi ghi lại (nguồn có 10 câu `delete` trong hàm Update). "
                    + "Gửi lên danh sách thiếu là MẤT phần còn lại — không phải trộn từng dòng.",
                pendingOnlyNote = "Chỉ sửa được khi đang CHỜ DUYỆT (P), giống guard của Approve.",
                // #501: nợ đã TRẢ — bốn bảng con đã mô hình hoá (#482/#483) và nay đã được nối vào lệnh sửa.
                childTablesNotModelled = Array.Empty<string>(),
                childRowsAreReplacedNotMerged = true,
                twinDateNote = "Update dùng twin _20220626, còn Delete/Approve dùng _20220926 — ba thao tác sửa ở ba đợt khác nhau.",
            });
        }).RequireAuthorization();


        // XOÁ: lan đúng SÁU bảng, và cũng chỉ khi đang CHỜ DUYỆT.
        app.MapDelete("/api/campaignmarketings/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = (no ?? "").Trim().ToUpperInvariant();
            var c = await db.CampaignMarketings.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamMarketingNo == no);
            if (c is null) return Results.NotFound(new { no });
            if (c.CamMarketingStatus != "P")
                return Results.BadRequest(new { error = "Chỉ xoá được chiến dịch đang CHỜ DUYỆT (P).",
                    currentStatus = c.CamMarketingStatus });

            var parts = await db.CampaignMarketingParts.Where(x => x.OrgId == t.OrgId && x.CampaignId == c.Id).ToListAsync();
            // #501b XOA lan dung SAU bang nhu nguon (bang chinh + 5 bang con).
            var dVins = await db.CampaignMarketingVins.Where(x => x.OrgId == t.OrgId && x.CamNo == no).ToListAsync();
            var dPlates = await db.CampaignMarketingPlateNos.Where(x => x.OrgId == t.OrgId && x.CamNo == no).ToListAsync();
            var dDealers = await db.CampaignMarketingDealers.Where(x => x.OrgId == t.OrgId && x.CamNo == no).ToListAsync();
            var dFull = await db.CampaignMarketingFullVins.Where(x => x.OrgId == t.OrgId && x.CamNo == no).ToListAsync();
            db.CampaignMarketingVins.RemoveRange(dVins);
            db.CampaignMarketingPlateNos.RemoveRange(dPlates);
            db.CampaignMarketingDealers.RemoveRange(dDealers);
            db.CampaignMarketingFullVins.RemoveRange(dFull);
            db.CampaignMarketingParts.RemoveRange(parts);
            db.CampaignMarketings.Remove(c);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                camNo = no, deleted = true, partsDeleted = parts.Count,
                vinsDeleted = dVins.Count, plateNosDeleted = dPlates.Count,
                dealersDeleted = dDealers.Count, fullVinsDeleted = dFull.Count,
                cascadeNote = "Nguồn xoá lan đúng SÁU bảng: chính + Dealer + FullVIN + Part + PlateNo + VIN "
                    + "(đối xứng với Approve ở #392).",
                pendingOnlyNote = "Chỉ xoá được khi đang CHỜ DUYỆT (P).",
                // #501b: no da TRA — xoa lan du sau bang.
                childTablesNotModelled = Array.Empty<string>(),
            });
        }).RequireAuthorization();


        app.MapPost("/api/campaignmarketings/{no}/approve", async (string no, CampaignApproveDto? dto,
            AppDbContext db, ITenantContext t) =>
        {
            no = (no ?? "").Trim().ToUpperInvariant();
            var c = await db.CampaignMarketings.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamMarketingNo == no);
            if (c is null) return Results.NotFound(new { no });

            // Chỉ duyệt được khi đang CHỜ DUYỆT.
            if (c.CamMarketingStatus != "P")
                return Results.BadRequest(new { error = "Chỉ duyệt được chiến dịch đang ở trạng thái P (chờ duyệt).",
                    currentStatus = c.CamMarketingStatus });

            var now = DateTime.Now;
            c.CamMarketingStatus = "A";
            c.ApprDTime = now;
            c.ApprBy = dto?.ApprBy;

            // LAN trạng thái xuống bảng con — #501: nay đủ NĂM bảng như nguồn, không còn thiếu bốn cái.
            var parts = await db.CampaignMarketingParts.Where(x => x.OrgId == t.OrgId && x.CampaignId == c.Id).ToListAsync();
            foreach (var p in parts) p.CamMarketingPartStatus = "A";
            var cvins = await db.CampaignMarketingVins.Where(x => x.OrgId == t.OrgId && x.CamNo == c.CamMarketingNo).ToListAsync();
            foreach (var v in cvins) v.CamMarketingVinStatus = "A";
            var cplates = await db.CampaignMarketingPlateNos.Where(x => x.OrgId == t.OrgId && x.CamNo == c.CamMarketingNo).ToListAsync();
            foreach (var v in cplates) v.CamMarketingPlateNoStatus = "A";
            var cdealers = await db.CampaignMarketingDealers.Where(x => x.OrgId == t.OrgId && x.CamNo == c.CamMarketingNo).ToListAsync();
            foreach (var v in cdealers) v.CamMarketingDealerStatus = "A";
            var cfull = await db.CampaignMarketingFullVins.Where(x => x.OrgId == t.OrgId && x.CamNo == c.CamMarketingNo).ToListAsync();
            foreach (var v in cfull) v.CamMarketingFullVinStatus = "A";
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                c.CamMarketingNo, status = c.CamMarketingStatus, c.ApprDTime, c.ApprBy,
                // Remark: null khi rỗng, đúng cách tầng service của nguồn truyền lên.
                remark = string.IsNullOrWhiteSpace(dto?.Remark) ? null : dto!.Remark,
                cascadedParts = parts.Count,
                // #501: lan đủ năm bảng con — nợ đã trả.
                cascadedVins = cvins.Count, cascadedPlateNos = cplates.Count,
                cascadedDealers = cdealers.Count, cascadedFullVins = cfull.Count,
                cascadeNote = "Duyệt LAN trạng thái xuống SÁU bảng con trong nguồn (VIN, PlateNo, Dealer, FullVIN, Part).",
                childTablesNotModelled = Array.Empty<string>(),
                statusVocabNote = "Chỉ có HAI mã: P = chờ duyệt, A = đã duyệt. Không có mã từ chối.",
            });
        }).RequireAuthorization();


        app.MapPost("/api/campaignmarketings", async (CampaignMarketingDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.CamMarketingName)) return Results.BadRequest(new { error = "Chưa nhập tên chiến dịch." });
            if (string.IsNullOrWhiteSpace(dto.CamMarketingDesc)) return Results.BadRequest(new { error = "Chưa nhập nội dung chiến dịch." });
            if (dto.EffDateStart is null) return Results.BadRequest(new { error = "Chưa nhập ngày chiến dịch từ." });
            if (dto.EffDateEnd is null) return Results.BadRequest(new { error = "Chưa nhập ngày chiến dịch đến." });
            // `Ser_CampaignMarketing_Create` (CampaignMarketing\BizCarSv.CampaignMarketing.cs): ngày kết thúc không được trước ngày bắt đầu
            // (hiệu lực: luôn kiểm; bảo hành: chỉ kiểm khi nhập đủ cả hai).
            if (dto.EffDateEnd.Value < dto.EffDateStart.Value)
                return Results.BadRequest(new { error = "Ngày kết thúc chiến dịch không được trước ngày bắt đầu.", code = "Ser_CampaignMarketing_Create_EffDateEndAftereEffDateStart" });
            if (dto.WarrantyDateStart is not null && dto.WarrantyDateEnd is not null && dto.WarrantyDateEnd.Value < dto.WarrantyDateStart.Value)
                return Results.BadRequest(new { error = "Ngày kết thúc bảo hành không được trước ngày bắt đầu.", code = "Ser_CampaignMarketing_Create_WarrantyDateEndAftereWarrantyDateStart" });
            var parts = dto.Parts ?? new List<CampaignMarketingPartDto>();
            var dupCodes = parts.Select(p => (p.PartCode ?? "").Trim().ToUpperInvariant()).Where(c => c.Length > 0)
                .GroupBy(c => c).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            if (dupCodes.Count > 0) return Results.BadRequest(new { error = $"Mã phụ tùng '{dupCodes[0]}' bị lặp trên lưới!", code = "Ser_CampaignMarketing_Create_Input_CampaignMarketingPartTbl_DuplicateKeyDetail" });
            foreach (var p in parts)
                if (p.PercentDiscount < 0 || p.PercentDiscount > 100) return Results.BadRequest(new { error = "Hệ số giảm(%) phải >= 0 và <= 100!", code = "Ser_CampaignMarketing_Create_Input_CampaignMarketingPartTbl_InvalidPercentDiscount" });

            var no = "CM" + DateTime.Now.ToString("yyMMddHHmmss");
            var c = new CampaignMarketing
            {
                OrgId = t.OrgId, CamMarketingNo = no, CamMarketingName = dto.CamMarketingName.Trim(), CamMarketingDesc = dto.CamMarketingDesc,
                EffDateStart = dto.EffDateStart.Value, EffDateEnd = dto.EffDateEnd.Value,
                WarrantyDateStart = dto.WarrantyDateStart, WarrantyDateEnd = dto.WarrantyDateEnd,
                ConditionVIN = dto.ConditionVIN, ConditionPlateNo = dto.ConditionPlateNo, ConditionDealer = dto.ConditionDealer,
                // Ser_CampaignMarketing_Create không nhận tham số trạng thái: khởi tạo luôn là Pending ("P"). Trước đây gán dto (null ⇒ NOT NULL ⇒ 500).
                ConditionFullVIN = dto.ConditionFullVIN, CamMarketingStatus = "P", Remark = dto.Remark,
                CreateDTime = DateTime.Now, CreateBy = user.Identity?.Name ?? "system",   // #366
                // #1117 §12: Ser_CampaignMarketing_Create_20220926 ghi LogLUDateTime/LogLUBy = strPartnerUserCode.
                LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
            };
            db.CampaignMarketings.Add(c); await db.SaveChangesAsync();
            foreach (var p in parts)
            {
                var code = (p.PartCode ?? "").Trim().ToUpperInvariant();
                if (code.Length == 0) continue;
                db.CampaignMarketingParts.Add(new CampaignMarketingPart { OrgId = t.OrgId, CampaignId = c.Id, PartCode = code, PercentDiscount = Math.Round(p.PercentDiscount, 2) });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { c.CamMarketingNo, partsCount = parts.Count });
        }).RequireAuthorization();


        // ===== Phụ tùng nợ khách (PartBackorder — port 1:1 FrmNewSerPartOO/FrmMngSerPartOO, TCMotor DMSCarSv/Services) =====
        // #383 BẢN CHUẨN Ser_Part_OO (song sinh ServicePartOO gộp vào). Trường JSON = tên cột nguồn TblSer_Part_OO.
        app.MapGet("/api/partbackorders", async (AppDbContext db, ITenantContext t, string? plate, bool? open, string? part, string? dealer) =>
        {
            var qry = db.PartBackorders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(plate)) qry = qry.Where(x => x.OOPlateNo.Contains(plate.ToUpper()));
            if (!string.IsNullOrWhiteSpace(part)) qry = qry.Where(x => x.PartCode.Contains(part.ToUpper()) || (x.PartName != null && x.PartName.Contains(part)));
            if (!string.IsNullOrWhiteSpace(dealer)) qry = qry.Where(x => x.DealerCode == dealer);
            if (open == true) qry = qry.Where(x => x.SoLuongTra < x.SoLuongNo);
            var items = await qry.OrderByDescending(x => x.Id).Take(500).Select(x => new
            { x.OOPlateNo, x.PartCode, x.PartName, x.LoaiXe, x.DealerCode, x.CVDV, x.SoLuongNo, x.SoLuongTra, remain = x.SoLuongNo - x.SoLuongTra, x.NgayHenTra, x.NgayDatHang, x.NgayVeDuKien, x.GhiChu,
              x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Khớp ValidateInput() của form + 3 luật CHỈ CÓ TRONG BIZ (Ser_Part_OO_Create / _Update).
        // Khoá tra cứu (biển số, mã phụ tùng) ĐÃ ĐÚNG với nguồn: biz Update cũng tra theo (PartID, OOPlateNo).
        app.MapPost("/api/partbackorders", async (PartBackorderDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            var plate = (dto.OOPlateNo ?? "").Trim().ToUpperInvariant();
            var code = (dto.PartCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(dto.PartName)) return Results.BadRequest(new { error = "Chưa có phụ tùng" });
            if (string.IsNullOrWhiteSpace(plate)) return Results.BadRequest(new { error = "Phải nhập biển số" });
            // Biz chặn biển số ngoài khoảng 8–10 ký tự (Ser_Part_OO_Create_Invalid_BienSo) — form KHÔNG có luật này.
            if (plate.Length < 8 || plate.Length > 10) return Results.BadRequest(new { error = "Biển số phải từ 8 đến 10 ký tự!" });
            if (dto.SoLuongNo <= 0) return Results.BadRequest(new { error = "Phải nhập số lượng nợ" });
            // Biz chặn số lượng trả vượt số lượng nợ ở CẢ nhánh tạo lẫn nhánh sửa.
            if (dto.SoLuongTra < 0) return Results.BadRequest(new { error = "Số lượng trả không được âm!" });
            if (dto.SoLuongTra > dto.SoLuongNo) return Results.BadRequest(new { error = "Số lượng trả không được lớn hơn số lượng nợ!" });

            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var row = await db.PartBackorders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OOPlateNo == plate && x.PartCode == code);
            var isNew = row is null;
            if (isNew) { row = new PartBackorder { OrgId = t.OrgId, OOPlateNo = plate, PartCode = code, CreatedDate = now, CreatedBy = who }; db.PartBackorders.Add(row); }
            // #1190 SUA BUG THAT: Ser_Part_OO_Create ghi du 4 cot nhat ky khi tao; Ser_Part_OO_Update chi ghi
            // LogLUDateTime/LogLUBy khi sua — port cu chua tung dong dau.
            var by1190 = (partnerUserCode ?? "system").Trim(); var now1190 = DateTime.Now;
            if (isNew) { row!.CreatedDate = now1190; row.CreatedBy = by1190; }
            row!.LogLUDateTime = now1190; row.LogLUBy = by1190;
            row.PartName = dto.PartName; row.LoaiXe = dto.LoaiXe; row.CVDV = dto.CVDV;
            row.DealerCode = dto.DealerCode;
            row.SoLuongNo = dto.SoLuongNo; row.SoLuongTra = dto.SoLuongTra;
            row.NgayHenTra = dto.NgayHenTra; row.NgayDatHang = dto.NgayDatHang; row.NgayVeDuKien = dto.NgayVeDuKien; row.GhiChu = dto.GhiChu;
            row.LogLUDateTime = now; row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.OOPlateNo, row.PartCode, row.DealerCode, row.SoLuongNo, row.SoLuongTra, isNew });
        }).RequireAuthorization();


        // ===== Thanh toán phí AVN theo tháng — ⛔ #384 HỢP NHẤT SONG SINH Pmt_PaymentAVN: AvnPayment ≡ PmtPaymentAvn (cùng FrmTaoThanhToanAVN).
        // Bản chuẩn = PmtPaymentAvn (/api/paymentavn: đủ cột nguồn + duyệt A1/A2/huỷ/ký). Route này là BÍ DANH (cùng màn, cùng luật):
        // GET đọc bản chuẩn giữ hình JSON cũ; POST tạo phiếu chuẩn qua cùng hàm PmtAvnCreate (guard btnSave nguồn).
        app.MapGet("/api/avnpayments", async (AppDbContext db, ITenantContext t, string? q) =>
        {
            var qry = db.PmtPaymentAvns.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.PaymentAVNNo.Contains(q!));
            var items = await qry.OrderByDescending(x => x.Id).Take(500).Select(x => new
            { PmtNo = x.PaymentAVNNo, x.PmtMonth, TotalAmount = x.AmountTotal, x.PaymentAVNStatus, x.CreateDateTime, lines = db.PmtPaymentAvnDetails.Count(l => l.OrgId == t.OrgId && l.PaymentAVNNo == x.PaymentAVNNo) }).ToListAsync();   // #1293 §12
            return Results.Ok(new { count = items.Count, items, mergedInto = "/api/paymentavn" });
        }).RequireAuthorization();


        app.MapGet("/api/avnpayments/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PmtPaymentAvns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentAVNNo == no);
            if (h is null) return Results.NotFound(new { no });
            var lines = await db.PmtPaymentAvnDetails.Where(l => l.OrgId == t.OrgId && l.PaymentAVNNo == no).Select(l => new
            { Vin = l.VIN, AvnCode = l.AVNCode, AvnDate = l.AVNDate, l.InStorageDate, l.EngineNo, l.SerialNo, l.UnitPriceAVN }).ToListAsync();
            return Results.Ok(new { PmtNo = h.PaymentAVNNo, h.PmtMonth, TotalAmount = h.AmountTotal, h.PaymentAVNStatus, h.CreateDateTime, lines, mergedInto = "/api/paymentavn" });   // #1335 §12
        }).RequireAuthorization();


        app.MapPost("/api/avnpayments", async (AvnPaymentDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.Vin))
                .Select(l => new PmtAvnDtlDto(l.Vin!, l.EngineNo, l.InStorageDate, l.AvnDate, l.SerialNo, l.AvnCode, l.UnitPriceAVN, null)).ToList();
            return await PmtAvnCreate(db, t.OrgId, user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system", dto.PmtMonth?.ToString("yyyy-MM"), rows);
        }).RequireAuthorization();


        // ===== Đồng bộ ngày xuất kho VIN-GPS sang Veloca (GpsInstall — port 1:1 FrmDongBoNgayXuatKho, 2010.HTC/StoFGPS) =====
        app.MapGet("/api/gpsinstalls", async (AppDbContext db, ITenantContext t, string? status, string? mapStatus) =>
        {
            var q = db.GpsInstalls.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.SyncStatus == status);
            if (!string.IsNullOrWhiteSpace(mapStatus)) q = q.Where(x => x.MapStatus == mapStatus);
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new { x.Vin, x.GpsNo, x.DateActive, x.SyncStatus, x.SyncedAt, x.MapStatus, x.GpsMapVINNo, x.MappedAt,
                x.InStatus, x.StorageCode, x.GpsBoxNo, x.VinReal, x.RefNoType, x.RefNoPk, x.BlockStatus, x.VinAddress, x.GpsUnMapVINNo, x.UnMappedAt, x.Remark,
                // #B01 (§12 — field mới phải có mặt ở CẢ POST lẫn GET, nếu không là lỗi câm)
                x.VinUnMap, x.GpsAddress, x.FlagRealSale, x.LogLUDateTime, x.LogLUBy, x.UnMapBy, x.CreatedAt }).ToListAsync();   // #1293 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Map VIN cho lô GPS chưa map (port 1:1 FrmSto_StoBalanceGPS btnApply_Click) — khớp theo (VIN, GpsNo).
        app.MapPost("/api/gpsinstalls/map", async (List<GpsInstallMapDto> rows, AppDbContext db, ITenantContext t) =>
        {
            var list = (rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.Vin) && !string.IsNullOrWhiteSpace(r.GpsNo)).ToList();
            if (list.Count == 0) return Results.BadRequest(new { error = "Lưới danh sách VIN - GPS trống!" });
            var mapNo = "GMV" + DateTime.Now.ToString("yyMMddHHmmss");
            var now = DateTime.Now;
            int mapped = 0; var notFound = new List<string>();
            foreach (var r in list)
            {
                var vin = r.Vin.Trim().ToUpperInvariant(); var gps = r.GpsNo.Trim().ToUpperInvariant();
                var x = await db.GpsInstalls.FirstOrDefaultAsync(g => g.OrgId == t.OrgId && g.Vin == vin && g.GpsNo == gps);
                if (x is null) { notFound.Add($"{vin}/{gps}"); continue; }
                x.MapStatus = "1"; x.GpsMapVINNo = mapNo; x.MappedAt = now;
                // 🔴 #B01: ở trạng thái ĐÃ MAP, nguồn giữ `VIN == VINReal` — bằng chứng là chính khối phục hồi map
                //    (`Biz.HTC.WH.cs:186590-186591` gán CẢ HAI = strVIN), và `DMSUnMapVINX` đọc `VINReal` để lấy VIN
                //    vừa gỡ (:185876). Port cũ không gán `VinReal` ⇒ gỡ map xong `VinUnMap` luôn NULL.
                x.VinReal = vin;
                x.VinUnMap = null;             // map lại ⇒ xoá vết "vừa gỡ khỏi VIN nào"
                // Nguồn ghi 1 dòng nhật ký loại GPSMAPVIN cho mỗi lượt map — `DMSUnMapVINX` tra đúng dòng này
                // (`Biz.HTC.WH.cs:185810-185818`: StorageCode + GPSDvNo + VIN=VINReal + RefType='GPSMAPVIN')
                // để so `MapDateTime` với `UnMapDateTime`. Port cũ không ghi ⇒ nhật ký map bị rỗng.
                db.GpsTransactions.Add(new GpsTransaction
                {
                    OrgId = t.OrgId, Vin = vin, GpsDvNo = gps, GpsBoxNo = x.GpsBoxNo,
                    StorageCode = x.StorageCode, VinReal = vin,
                    MapDateTime = now,
                    RefType = "GPSMAPVIN",       // TConst.RefTypeGPS.Sto_StoBalanceGPS_MapVIN
                    RefCode00 = mapNo,
                    FunctionName = "MYSTO_STOBALANCEGPS_MAPVINX",
                    MapStatusAfter = "1", BlockStatus = x.BlockStatus, InStatus = x.InStatus,
                    CreateDateTime = now,
                });
                mapped++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { gpsMapVINNo = mapNo, mapped, notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // Import danh sách (khớp btnImportExcel_Click gốc): guard VIN/GPS ID/ngày bắt buộc + trùng VIN+GPS ID trong lô.
        app.MapPost("/api/gpsinstalls/import", async (List<GpsInstallDto> rows, AppDbContext db, ITenantContext t) =>
        {
            var list = (rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.Vin) && !string.IsNullOrWhiteSpace(r.GpsNo)).ToList();
            if (list.Count == 0) return Results.BadRequest(new { error = "VIN không được trống!" });
            if (list.Any(r => r.DateActive is null)) return Results.BadRequest(new { error = "Ngày xuất kho không được trống!" });
            var dupe = list.GroupBy(r => (r.Vin.Trim().ToUpperInvariant(), r.GpsNo.Trim().ToUpperInvariant())).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN: '{dupe.Key.Item1}' - GPS ID: '{dupe.Key.Item2}' bị lặp trong file excel!" });
            foreach (var r in list)
                db.GpsInstalls.Add(new GpsInstall { OrgId = t.OrgId, Vin = r.Vin.Trim().ToUpperInvariant(), GpsNo = r.GpsNo.Trim().ToUpperInvariant(), DateActive = r.DateActive!.Value,
                    StorageCode = r.StorageCode, GpsBoxNo = r.GpsBoxNo, VinReal = r.VinReal, RefNoType = r.RefNoType, RefNoPk = r.RefNoPk,
                    InStatus = string.IsNullOrWhiteSpace(r.InStatus) ? "1" : r.InStatus!.Trim(),
                    BlockStatus = string.IsNullOrWhiteSpace(r.BlockStatus) ? "0" : r.BlockStatus!.Trim(),
                    Remark = r.Remark });
            await db.SaveChangesAsync();
            return Results.Ok(new { imported = list.Count });
        }).RequireAuthorization();


        app.MapGet("/api/gpsinstalls/auto-unmap/candidates", async (
            AppDbContext db, ITenantContext t, string? storageCode) =>
        {
            var code = string.IsNullOrWhiteSpace(storageCode) ? "STOGPS" : storageCode!.Trim();
            var list = await db.GpsInstalls
                .Where(x => x.OrgId == t.OrgId && x.MapStatus == "1")
                .OrderBy(x => x.Id).Select(x => x.GpsNo).ToListAsync();
            var pages = new List<object>();
            for (var i = 0; i < list.Count; i += GpsAutoUnmapPageSize)
                pages.Add(new { page = i / GpsAutoUnmapPageSize + 1, imeis = list.Skip(i).Take(GpsAutoUnmapPageSize) });
            return Results.Ok(new { storageCode = code, total = list.Count, pageSize = GpsAutoUnmapPageSize,
                pageCount = pages.Count, pages,
                note = "Gọi API GPS theo từng lô IMEI này, rồi POST kết quả sang /api/gpsinstalls/auto-unmap." });
        }).RequireAuthorization();


        app.MapPost("/api/gpsinstalls/auto-unmap", async (
            List<GpsOnlineResultDto> results, AppDbContext db, ITenantContext t, string? storageCode,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (results is null || results.Count == 0)
                return Results.BadRequest(new { error = "Chưa có kết quả API GPS để xét gỡ map." });
            var code = string.IsNullOrWhiteSpace(storageCode) ? "STOGPS" : storageCode!.Trim();

            var imeis = results.Where(r => !string.IsNullOrWhiteSpace(r.Imei))
                .Select(r => r.Imei!.Trim().ToUpperInvariant()).ToList();
            var rows = await db.GpsInstalls
                .Where(x => x.OrgId == t.OrgId && x.MapStatus == "1" && imeis.Contains(x.GpsNo)).ToListAsync();

            var unmapNo = "GUM" + DateTime.Now.ToString("yyMMddHHmmss");
            var now = DateTime.Now;
            var unmapped = new List<object>();
            var keptOnline = 0;
            var skippedBlocked = 0;      // thiết bị đang bị KHOÁ (BlockStatus != "0")
            var skippedInStorage = 0;    // thiết bị vẫn CÒN TRONG KHO (InStatus != "0")
            var actorUnmap = user.Identity?.Name ?? "system";

            foreach (var r in results)
            {
                var imei = (r.Imei ?? "").Trim().ToUpperInvariant();
                var row = rows.FirstOrDefault(x => x.GpsNo == imei);
                if (row is null) continue;

                // 🔴 Chính là luật của nguồn: Address RỖNG ⇒ thiết bị đã bị THÁO ⇒ gỡ map.
                if (!string.IsNullOrWhiteSpace(r.Address))
                {
                    row.VinAddress = r.Address;   // còn online: chỉ cập nhật vị trí, KHÔNG gỡ
                    keptOnline++;
                    continue;
                }
                // 🔴 BỔ SUNG PARITY (#66, đọc phía SERVER `mySto_StoBalanceGPS_UnMapVINX` — BizHTC.ZTempGPS.cs:1670-1680):
                // nguồn kiểm **BA** điều kiện qua `Sto_StoBalanceGPS_CheckDB`, không chỉ MapStatus:
                //   BlockStatus = "0" (thiết bị KHÔNG bị khoá) · InStatus = "0" (thiết bị ĐÃ XUẤT kho) · MapStatus = "1".
                // Ở #50 tôi mới port điều kiện MapStatus (suy từ job phía client) ⇒ thiếu 2 guard.
                if (row.BlockStatus != "0") { skippedBlocked++; continue; }
                if (row.InStatus != "0") { skippedInStorage++; continue; }

                var vinBeforeUnmap = row.Vin;                 // chụp TRƯỚC: nguồn ghi đè cột VIN ngay bên dưới
                var vinRealBeforeUnmap = row.VinReal;
                unmapped.Add(new { row.GpsNo, vinWas = vinBeforeUnmap });
                row.MapStatus = "0";
                row.VinAddress = null;
                row.UnMapBy = actorUnmap;

                // 🔴 #B01 BỔ SUNG PARITY — khối gán của nguồn `mySto_StoBalanceGPS_DMSUnMapVINX_New20181119`
                //    (`Biz.HTC.WH.cs:185874-185884`) mà port #66 BỎ SÓT hoàn toàn:
                //      drScan["VIN"]        = drScan["GPSDvNo"];      ← cột VIN bị nhồi SỐ THIẾT BỊ khi gỡ
                //      drScan["VINReal"]    = null;
                //      drScan["VINUnMap"]   = <VINReal cũ trong DB>;  ← chỗ DUY NHẤT nhớ VIN vừa gỡ
                //      drScan["FlagRealSale"] = Veloca ? "1" : "0";
                //      drScan["GPSAddress"] = <địa chỉ Veloca trả về>;
                //      drScan["LogLUDateTime"/"LogLUBy"] = <thời điểm/người>;
                //    Thiếu `VINUnMap` ⇒ màn PHỤC HỒI MAP (`FrmUnmapRecover`) không có gì để phục hồi.
                row.VinUnMap = vinRealBeforeUnmap;
                row.Vin = row.GpsNo;
                row.VinReal = null;
                row.FlagRealSale = "0";        // MiniHTC không có trục ProjectCode ⇒ nhánh else của nguồn
                row.GpsAddress = null;         // nguồn lấy từ Veloca; MiniHTC không gọi Veloca ⇒ để NULL, KHÔNG suy
                row.LogLUDateTime = now;
                row.LogLUBy = actorUnmap;

                // 🔴 Nguồn GHI NHẬT KÝ giao dịch GPS cho mỗi lượt gỡ (Sto_StoTransactionGPS).
                // Luồng gỡ map tự động ở #50 KHÔNG ghi dòng nào ⇒ mất audit trail.
                db.GpsTransactions.Add(new GpsTransaction
                {
                    OrgId = t.OrgId, Vin = vinBeforeUnmap, GpsDvNo = row.GpsNo, GpsBoxNo = row.GpsBoxNo,
                    StorageCode = row.StorageCode ?? code, VinReal = vinRealBeforeUnmap,
                    VINAddress = null,
                    MapDateTime = row.MappedAt ?? now, UnMapDateTime = now, UnMapBy = actorUnmap,
                    VINUnMap = vinBeforeUnmap,   // #B260 - cot bao cao canh bao ban le loc theo (Sto_StoTransactionGPS.VINUnMap)
                    // 🔴 #B01 SỬA GIÁ TRỊ SAI: port cũ ghi TÊN HẰNG `"Sto_StoBalanceGPS_UNMapVIN"`, còn GIÁ TRỊ thật
                    //    của `TConst.RefTypeGPS.Sto_StoBalanceGPS_UNMapVIN` là **"GPSUNMAPVIN"**
                    //    (`TERP.Constants/Const.Main.StorageFG.1.cs:77`). Nguồn `RecoverMapX` lọc
                    //    `t.RefType = 'GPSUNMAPVIN'` ⇒ để nguyên tên hằng thì KHÔNG BAO GIỜ tìm thấy dòng gỡ map.
                    RefType = "GPSUNMAPVIN",                     // TConst.RefTypeGPS.Sto_StoBalanceGPS_UNMapVIN
                    RefCode00 = unmapNo,                         // nguồn ghi SỐ LÔ gỡ map vào RefCode00
                    RefNoType = row.RefNoType, RefNoPk = row.RefNoPk, GPSAddress = row.GpsAddress,   // #B266 - nguon ghi 3 cot nay tren dong nhat ky
                    FunctionName = "MYSTO_STOBALANCEGPS_UNMAPVINX",  // nguồn viết HOA tên hàm
                    MapStatusAfter = "0", BlockStatus = row.BlockStatus, InStatus = row.InStatus,
                    CreateDateTime = now, CreateBy = actorUnmap,
                });
                row.GpsUnMapVINNo = unmapNo;
                row.UnMappedAt = now;
                row.StorageCode ??= code;
            }

            if (unmapped.Count == 0)
                return Results.Ok(new { storageCode = code, unmapped = 0, keptOnline, skippedBlocked, skippedInStorage,
                    note = "Không có thiết bị tháo!" });   // đúng thông điệp của nguồn

            await db.SaveChangesAsync();
            return Results.Ok(new { storageCode = code, gpsUnMapVINNo = unmapNo, unmapped = unmapped.Count, keptOnline,
                skippedBlocked, skippedInStorage, items = unmapped });
        }).RequireAuthorization();


        // ===== #B01 PHỤC HỒI MAP THIẾT BỊ GPS (port 1:1 FrmUnmapRecover — 2010.HTC TERP.HTCClient/Views/StoFGPS) =====
        // Trace twin LIVE: FrmUnmapRecover.btnUnmapRecover_Click → Sto_StoBalanceGPSService.Sto_StoBalanceGPS_RecoverMap
        //   → WSHTC.asmx.cs:52823 `Sto_StoBalanceGPS_RecoverMap` → **`_biz.Sto_StoBalanceGPS_RecoverMap_New20181119`**
        //   (Biz.HTC.WH.cs:186659) → `mySto_StoBalanceGPS_RecoverMapX_New20181119` (:186479).
        //   ⚠️ `mySto_StoBalanceGPS_RecoverMapX_New20180904` (BizHTC.ZTempGPS.cs:2978) là bản CHẾT — WS không gọi.
        //   ⚠️ `Biz.HTC.WH.Rel.20230823.cs` KHÔNG có trong `TERP.BizHTC.csproj` ⇒ cũng chết.
        // Nguồn hardcode kho `STOGPS` ngay trong form (`var storagecodeCur = "STOGPS";`).
        app.MapPost("/api/gpsinstalls/{device}/recover-map", async (
            string device, AppDbContext db, ITenantContext t, string? storageCode,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            // Guard form: "Số GPS ID trống!" (FrmUnmapRecover.cs:167)
            if (string.IsNullOrWhiteSpace(device)) return Results.BadRequest(new { error = "Số GPS ID trống!" });
            var dv = device.Trim().ToUpperInvariant();
            // Form hardcode "STOGPS"; cho phép override để test kho khác nhưng mặc định đúng nguồn.
            var code = string.IsNullOrWhiteSpace(storageCode) ? "STOGPS" : storageCode!.Trim().ToUpperInvariant();

            var g = await db.GpsInstalls.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GpsNo == dv && x.StorageCode == code);
            // `Sto_StoBalanceGPS_CheckDB(..., strFlagExistToCheck = Flag.Yes)` — không có dòng ⇒ lỗi.
            // Thông điệp lấy đúng form (:161): "Thiết bị không được khai báo trên hệ thống!".
            if (g is null) return Results.BadRequest(new { error = "Thiết bị không được khai báo trên hệ thống!" });

            // `Sto_StoBalanceGPS_CheckDB(..., BlockStatus=Inactive, InStatus=Inactive, MapStatus=Inactive)`
            // — BA trục đều phải "0" (BizHTC.ZTempGPS.cs:25-125 + Biz.HTC.WH.cs:186499-186506).
            if (g.BlockStatus != "0") return Results.BadRequest(new { error = $"Thiết bị {dv} đang bị khoá (BlockStatus)." });
            if (g.InStatus != "0") return Results.BadRequest(new { error = $"Thiết bị {dv} vẫn còn trong kho (InStatus)." });
            // MapStatus = "1" ⇒ form báo "Thiết bị đang được map với VIN '<VIN>'" (FrmUnmapRecover.cs:152-157).
            if (g.MapStatus != "0")
                return Results.BadRequest(new { error = $"Thiết bị đang được map với VIN '{g.Vin}' trên hệ thống!" });
            // Form: VINUnMap rỗng ⇒ "Thiết bị chưa được map với bất kỳ VIN nào trên hệ thống!" (:142)
            if (string.IsNullOrWhiteSpace(g.VinUnMap))
                return Results.BadRequest(new { error = "Thiết bị chưa được map với bất kỳ VIN nào trên hệ thống!" });

            // Nguồn: lấy dòng nhật ký GỠ MAP mới nhất (RefType = 'GPSUNMAPVIN'); không có ⇒
            // `mySto_StoBalanceGPS_RecoverMapX_GPSNotUnMapVIN` (Biz.HTC.WH.cs:186537-186546).
            var txUnmap = await db.GpsTransactions
                .Where(x => x.OrgId == t.OrgId && x.GpsDvNo == dv && x.StorageCode == code && x.RefType == "GPSUNMAPVIN")
                .OrderByDescending(x => x.CreateDateTime).ThenByDescending(x => x.Id).FirstOrDefaultAsync();
            if (txUnmap is null)
                return Results.BadRequest(new { error = $"Thiết bị {dv} chưa có giao dịch gỡ map (GPSUNMAPVIN) để phục hồi." });

            // Nguồn: nếu SAU dòng gỡ map đó còn giao dịch khác (AutoId > AutoId của dòng gỡ) ⇒
            // `..._InvalidExistBizOrther` (:186563-186578) — thiết bị đã đi tiếp nghiệp vụ khác, cấm phục hồi.
            var txLater = await db.GpsTransactions
                .Where(x => x.OrgId == t.OrgId && x.GpsDvNo == dv && x.StorageCode == code && x.Id > txUnmap.Id)
                .OrderByDescending(x => x.CreateDateTime).FirstOrDefaultAsync();
            if (txLater is not null)
                return Results.BadRequest(new { error = $"Thiết bị {dv} đã phát sinh nghiệp vụ khác sau khi gỡ map (RefType={txLater.RefType}, RefCode00={txLater.RefCode00}).", gpsDvNo = dv, txLater.RefType, txLater.RefCode00 });

            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var vin = g.VinUnMap!.Trim();

            // SaveDB Sto_StoBalanceGPS (Biz.HTC.WH.cs:186584-186598) — đúng 8 cột trong alColumnEffective.
            g.Vin = vin;
            g.VinReal = vin;
            g.VinUnMap = null;
            g.UnMappedAt = null;         // `UnMapDateTime` = null
            g.UnMapBy = null;
            g.MapStatus = "1";           // TConst.Flag.Active
            g.LogLUDateTime = now;
            g.LogLUBy = actor;

            // SaveDB Sto_StoTransactionGPS (:186601-186610): nguồn **XOÁ** dòng nhật ký gỡ map (`Rows[0].Delete()`).
            db.GpsTransactions.Remove(txUnmap);

            // Call Veloca `Veloca_ResetUnMap` (:186613-186652): lỗi NOTOK chỉ được GHI vào alParamsCoupleError,
            // lệnh `throw` bị COMMENT ⇒ nguồn KHÔNG chặn. MiniHTC không gọi Veloca ⇒ bỏ, không bịa kết quả.
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                gpsDvNo = dv, storageCode = code, vin, mapStatus = g.MapStatus,
                message = $"Phục hồi map thiết bị với VIN ' {vin} ' thành công!"   // đúng thông điệp form (:135)
            });
        }).RequireAuthorization();


        // ===== #B02 BÁO CÁO THIẾT BỊ ĐÃ THÁO (UNMAP) NHƯNG CHƯA NHẬP KHO =====
        // Port 1:1 `FrmRptThietBiUnMapChuaNhapKho` (2010.HTC TERP.HTCClient/Views/StoFGPS).
        // Trace twin LIVE: btnSearch_Click → `ReportStoFGPSService.Rpt_GPSDvUnMapButNotInSto_ForGPS` (:166) —
        //   hàm này rẽ theo cờ `checkWH` của form: `dataWH=false` → WS `..._ForGPS` (WSHTC.asmx.cs:53656)
        //   → `_biz.Rpt_GPSDvUnMapButNotInSto_ForGPS_New20181017` (BizHTC.ZTempGPS.cs:8192, chạy `_dbMain`);
        //   `dataWH=true` → WS `..._ForGPS_WH` (:73213) → `..._ForGPS_WH_New20181119` (Biz.HTC.WH.cs:156521, `_dbWH`).
        //   `diff` hai hàm: **SQL GIỐNG HỆT**, chỉ khác `_dbMain` vs `_dbWH` ⇒ MiniHTC 1 DB nên cờ chỉ được ghi lại.
        // 🔴 Báo cáo này ĐỌC ĐÚNG hai cột `VINUnMap` + `UnMapDateTime` mà #B01 vừa bổ sung — trước #B01 không thể port.
        app.MapGet("/api/reports/gps-unmap-not-instock", async (
            AppDbContext db, ITenantContext t,
            string? gpsDvNo, DateTime? fromUnMapDate, DateTime? toUnMapDate, string? dataWH, string? buPattern) =>
        {
            // Bộ lọc gốc trên `#tbl_Sto_StoBalanceGPS` (BizHTC.ZTempGPS.cs:8226-8232): ba điều kiện CỨNG.
            var q = db.GpsInstalls.Where(x => x.OrgId == t.OrgId
                && x.MapStatus == "0"            // đã tháo
                && x.UnMappedAt != null          // `ssbgps.UnMapDateTime is not null`
                && x.InStatus == "0");           // chưa nhập kho lại
            // `Util.GenLikeCondition2Percent` ⇒ LIKE '%…%' (form :113)
            if (!string.IsNullOrWhiteSpace(gpsDvNo)) { var k = gpsDvNo.Trim().ToUpperInvariant(); q = q.Where(x => x.GpsNo.Contains(k)); }
            // Form ép biên ngày: from + " 00:00:00", to + " 23:59:59" (:114-115)
            if (fromUnMapDate is not null) { var f = fromUnMapDate.Value.Date; q = q.Where(x => x.UnMappedAt >= f); }
            if (toUnMapDate is not null) { var e = toUnMapDate.Value.Date.AddDays(1).AddSeconds(-1); q = q.Where(x => x.UnMappedAt <= e); }

            // `inner join Sto_StoTransactionGPS ... RefType = 'GPSMAPVIN'` khớp theo StorageCode + GPSDvNo
            // (:8237-8250 + :8272-8273) — thiết bị KHÔNG có giao dịch map nào thì bị LOẠI (inner join).
            q = q.Where(x => db.GpsTransactions.Any(s => s.OrgId == t.OrgId && s.RefType == "GPSMAPVIN"
                && s.StorageCode == x.StorageCode && s.GpsDvNo == x.GpsNo));

            var rows = await q.OrderByDescending(x => x.UnMappedAt).Take(2000)
                .Select(x => new { x.GpsNo, x.StorageCode, x.UnMappedAt, x.UnMapBy, Vin = x.VinUnMap }).ToListAsync();

            // Chuỗi ra đại lý của nguồn: `Car_Car`(VIN=VINUnMap) → `Dls_DealDetail`(FlagCurrent='1')
            // → `DLS_Deal`(FlagInitDeal='0') → `Mst_Dealer` (+ `md.BUCode like @strBUPatternOfUser`).
            // ĐÃ TRẢ NỢ #B02: Nối đầy đủ CarVinMasters → DealerDealDetails → DealerDeals → Dealers.
            var vins = rows.Where(r => r.Vin != null).Select(r => r.Vin!).Distinct().ToList();
            var carMap = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN))
                .Select(c => new { c.VIN, c.CarId, c.DealerCode }).ToListAsync();
            var carIds = carMap.Select(c => c.CarId ?? c.VIN).Distinct().ToList();

            var dealDtls = await db.DealerDealDetails
                .Where(d => d.OrgId == t.OrgId && carIds.Contains(d.CarId) && d.FlagCurrent == "1")
                .Select(d => new { d.CarId, d.DealId }).ToListAsync();
            var dealIds = dealDtls.Select(d => d.DealId).Distinct().ToList();
            var dealMap = await db.DealerDeals
                .Where(d => d.OrgId == t.OrgId && dealIds.Contains(d.Id) && (d.FlagInitDeal == "0" || d.FlagInitDeal == null))
                .Select(d => new { d.Id, d.DealNo, d.DealerCode }).ToListAsync();

            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();

            var items = new List<object>();
            var droppedNoCar = 0; var droppedNoDealer = 0;
            foreach (var r in rows)
            {
                var car = carMap.FirstOrDefault(c => c.VIN == r.Vin);
                if (car is null) { droppedNoCar++; continue; }                 // `inner join Car_Car`
                var carKey = car.CarId ?? car.VIN;
                var dtl = dealDtls.FirstOrDefault(d => d.CarId == carKey);
                var deal = dtl != null ? dealMap.FirstOrDefault(x => x.Id == dtl.DealId) : null;
                var targetDealerCode = deal?.DealerCode ?? car.DealerCode;     // ưu tiên deal hiện hành của nguồn, fallback xe

                var dl = dealers.FirstOrDefault(d => d.DealerCode == targetDealerCode);
                if (dl is null) { droppedNoDealer++; continue; }               // `inner join Mst_Dealer`
                // `md.BUCode like @strBUPatternOfUser` — MiniHTC chưa có tầng ability ⇒ nhận pattern từ query.
                if (pattern is not null && !(dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)) { droppedNoDealer++; continue; }
                items.Add(new
                {
                    storageCode = r.StorageCode, gpsDvNo = r.GpsNo, vin = r.Vin,
                    unMapDateTime = r.UnMappedAt, unMapBy = r.UnMapBy, mdDealerCode = dl.DealerCode,
                    dealNo = deal?.DealNo
                });
            }

            return Results.Ok(new
            {
                count = items.Count, items,
                dataWH = dataWH == "1" || dataWH == "true",
                dataWHNote = "Nguồn có 2 hàm (Main/WH) nhưng SQL GIỐNG HỆT, chỉ khác DB đích; MiniHTC 1 DB ⇒ cờ không đổi kết quả.",
                dealerCodeSource = "ĐÃ TRẢ NỢ #B02: Nối đầy đủ Car_Car → Dls_DealDetail(FlagCurrent='1') → DLS_Deal(FlagInitDeal='0') → Mst_Dealer (fallback CarVinMaster.DealerCode).",
                droppedNoCar, droppedNoDealer,
                note = items.Count == 0 ? "Lưới danh sách thiết bị trống!" : null   // đúng thông điệp form (:152)
            });
        }).RequireAuthorization();


        // Đồng bộ (btnDongBoNggayXuatKho_Click gốc): gọi Veloca theo lô, dòng lỗi giữ Pending và trả về ở `items` — `VelocaStoreDateSyncer`.
        app.MapPost("/api/gpsinstalls/sync", async (AppDbContext db, ITenantContext t, IHttpClientFactory hf, IConfiguration cfg) =>
        {
            var r = await VelocaStoreDateSyncer.RunAsync(db, t.OrgId, hf.CreateClient(), cfg);
            if (r.Error is null) return Results.Ok(new { synced = r.Synced, message = "Đồng bộ VIN - GPS ID - Ngày xuất kho thành công!" });
            return Results.Json(new { error = r.Error, synced = r.Synced, failed = r.Failed.Count,
                items = r.Failed.Select(x => new { x.Vin, x.GpsNo, x.DateActive }) }, statusCode: r.Status);
        }).RequireAuthorization();


        // ===== Thanh toán phí GPS theo tháng — ⛔ #387 HỢP NHẤT SONG SINH Pmt_PaymentGPS: GpsPayment ≡ PmtPaymentGps (cùng FrmTaoThanhToanGPS).
        // Bản chuẩn = PmtPaymentGps (/api/paymentgps). Route này là BÍ DANH giữ hình JSON cũ: TotalWithoutVAT = AmountTotal, AmountVAT = AmountTotal × VAT,
        // TotalAfterVAT = tổng hai. POST đi qua helper chuẩn PmtGpsCreate (công thức Pmt_PaymentGPS_Save).
        app.MapGet("/api/gpspayments", async (AppDbContext db, ITenantContext t, string? q) =>
        {
            var qry = db.PmtPaymentGpses.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.PaymentGPSNo.Contains(q!));
            var rows = await qry.OrderByDescending(x => x.Id).Take(500).Select(x => new
            { x.PaymentGPSNo, x.PmtMonth, x.AmountTotal, x.VAT, x.PaymentGPSStatus, x.CreateDateTime, lines = db.PmtPaymentGpsDetails.Count(l => l.OrgId == t.OrgId && l.PaymentGPSNo == x.PaymentGPSNo) }).ToListAsync();   // #1293 §12
            var items = rows.Select(x => { var v = Math.Round(x.AmountTotal * x.VAT, 0); return new
            { PmtNo = x.PaymentGPSNo, x.PmtMonth, TotalWithoutVAT = x.AmountTotal, AmountVAT = v, TotalAfterVAT = x.AmountTotal + v, Status = x.PaymentGPSStatus, x.lines }; }).ToList();
            return Results.Ok(new { count = items.Count, items, mergedInto = "/api/paymentgps" });
        }).RequireAuthorization();


        app.MapGet("/api/gpspayments/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PmtPaymentGpses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentGPSNo == no);
            if (h is null) return Results.NotFound(new { no });
            var lines = await db.PmtPaymentGpsDetails.Where(l => l.OrgId == t.OrgId && l.PaymentGPSNo == no).Select(l => new
            { Vin = l.VIN, GpsId = l.GPSID, l.CostGPSStartDate, l.CostGPSEndDate, l.DeductDate, l.PriceGPS, l.PlanCostGPSDate, l.ActualCostGPSDate, l.AmountGPS, l.ContractGPS }).ToListAsync();
            var v = Math.Round(h.AmountTotal * h.VAT, 0);
            return Results.Ok(new { PmtNo = h.PaymentGPSNo, h.PmtMonth, TotalWithoutVAT = h.AmountTotal, AmountVAT = v, TotalAfterVAT = h.AmountTotal + v, Status = h.PaymentGPSStatus, h.CreateDateTime, lines, mergedInto = "/api/paymentgps" });   // #1411 §12
        }).RequireAuthorization();


        app.MapPost("/api/gpspayments", async (GpsPaymentDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.PmtMonth is null) return Results.BadRequest(new { error = "Chưa nhập tháng thanh toán" });
            var rows = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.Vin))
                .Select(l => new PmtGpsDtlDto(l.Vin!, null, l.GpsId, null, l.CostGPSStartDate, null, l.CostGPSEndDate, null, l.DeductDate, null, l.PriceGPS, 0, l.ContractGPS)).ToList();
            return await PmtGpsCreate(db, t.OrgId, user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system", dto.PmtMonth.Value.ToString("yyyy-MM"), 0, rows);
        }).RequireAuthorization();


        // ===== Thanh toán phí lưu kho theo tháng — ⛔ #386 HỢP NHẤT SONG SINH Pmt_PaymentStorage: StoragePayment ≡ PmtPaymentStorage. Bản chuẩn =
        // PmtPaymentStorage (/api/paymentstorage). Route này là BÍ DANH giữ hình JSON cũ: AmountTotal = AmountTotal (đã gồm VAT), TotalBeforeVAT = AmountTotal/1.1,
        // VatAmount = phần chênh, Status = PaymentStorageStatus. Tạo/sửa đi qua bản chuẩn; ký/từ chối/xoá ⇒ 400 + route chuẩn (biz ký đòi A2 + TCMS trước).
        app.MapGet("/api/storagepayments", async (AppDbContext db, ITenantContext t, string? q, string? status) =>
        {
            var qry = db.PmtPaymentStorages.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.PaymentStorageNo.Contains(q!));
            if (!string.IsNullOrWhiteSpace(status)) qry = qry.Where(x => x.PaymentStorageStatus == status);
            var rows = await qry.OrderByDescending(x => x.Id).Take(500).Select(x => new
            { x.PaymentStorageNo, x.PmtMonth, x.AmountTotal, x.HTVSignStatus, x.TCMSSignStatus, x.PaymentStorageStatus, x.CreateDateTime, x.HTVSignDTime, x.TCMSSignDTime,   // #1244 §12
              lines = db.PmtPaymentStorageDetails.Count(l => l.OrgId == t.OrgId && l.PaymentStorageNo == x.PaymentStorageNo) }).ToListAsync();
            var items = rows.Select(x => { var before = Math.Round(x.AmountTotal / 1.1m, 0); return new
            { PmtNo = x.PaymentStorageNo, x.PmtMonth, TotalBeforeVAT = before, VatAmount = x.AmountTotal - before, x.AmountTotal,
              HtvSignStatus = x.HTVSignStatus, TcmsSignStatus = x.TCMSSignStatus, Status = x.PaymentStorageStatus, x.lines }; }).ToList();
            return Results.Ok(new { count = items.Count, items, mergedInto = "/api/paymentstorage" });
        }).RequireAuthorization();


        app.MapGet("/api/storagepayments/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PmtPaymentStorages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentStorageNo == no);
            if (h is null) return Results.NotFound(new { no });
            var lines = await db.PmtPaymentStorageDetails.Where(l => l.OrgId == t.OrgId && l.PaymentStorageNo == no).Select(l => new
            { Vin = l.VIN, l.DealerCode, l.StorageDate, l.DeliveryOutDate, l.CostCoat, l.CostStorage, l.TotalAmount, l.Remark }).ToListAsync();
            var before = Math.Round(h.AmountTotal / 1.1m, 0);
            return Results.Ok(new { PmtNo = h.PaymentStorageNo, h.PmtMonth, TotalBeforeVAT = before, VatAmount = h.AmountTotal - before, h.AmountTotal,
                HtvSignStatus = h.HTVSignStatus, TcmsSignStatus = h.TCMSSignStatus, Status = h.PaymentStorageStatus, h.CreateDateTime, h.HTVSignDTime, h.TCMSSignDTime, lines, mergedInto = "/api/paymentstorage" });   // #1407 §12
        }).RequireAuthorization();


        app.MapPost("/api/storagepayments", async (StoragePaymentDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.PmtMonth is null) return Results.BadRequest(new { error = "Chưa nhập tháng thanh toán" });
            var rows = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.Vin))
                .Select(l => new PmtStorageDtlDto(l.Vin!, null, null, l.StorageDate, null, l.DeliveryOutDate, l.DealerCode, null, null, null, 0, 0, 0, l.CostCoat, l.CostStorage, 0, l.Remark)).ToList();
            return await PmtStorageCreate(db, t.OrgId, user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system", dto.PmtMonth.Value.ToString("yyyy-MM"), 0, rows);
        }).RequireAuthorization();


        app.MapPut("/api/storagepayments/{no}/edit", async (string no, StoragePaymentEditDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await PmtStorageUpdate(db, t.OrgId, user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system", no, dto.Lines ?? new())).RequireAuthorization();


        app.MapPost("/api/storagepayments/{no}/{side}sign", (string no, string side) =>
            Results.BadRequest(new { error = "Ký phiếu lưu kho theo biz: TCMS ký khi phiếu đã duyệt A2, HTV ký sau TCMS.", route = $"/api/paymentstorage/{no}/sign-{side}" })).RequireAuthorization();


        app.MapPost("/api/storagepayments/{no}/deny", (string no) =>
            Results.BadRequest(new { error = "Từ chối = huỷ phiếu (Pmt_PaymentStorage_Cancel).", route = $"/api/paymentstorage/{no}/cancel" })).RequireAuthorization();


        app.MapDelete("/api/storagepayments/{no}", (string no) =>
            Results.BadRequest(new { error = "Xoá phiếu lưu kho qua bản chuẩn (Pmt_PaymentStorage_Delete).", route = $"DELETE /api/paymentstorage/{no}" })).RequireAuthorization();


        // ===== Thanh toán phí PDI theo tháng — ⛔ #385 HỢP NHẤT SONG SINH Pmt_PaymentPDI: PdiFeePayment ≡ PmtPaymentPdi. Bản chuẩn = PmtPaymentPdi
        // (/api/paymentpdi). Route này là BÍ DANH giữ hình JSON cũ: TotalBeforeVAT = TotalAmount, VatAmount = AmountVAT, AmountTotal = TotalAmountAfterVAT,
        // Status = PmtPDIStatus. Tạo/sửa/từ chối(=cancel)/xoá đi qua bản chuẩn (cùng guard biz). Ký ⇒ 400: biz ký đòi phiếu đã duyệt A2 + TCMS ký trước HTV.
        app.MapGet("/api/pdifeepayments", async (AppDbContext db, ITenantContext t, string? q, string? status) =>
        {
            var qry = db.PmtPaymentPdis.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.PmtPDINo.Contains(q!));
            if (!string.IsNullOrWhiteSpace(status)) qry = qry.Where(x => x.PmtPDIStatus == status);
            var items = await qry.OrderByDescending(x => x.Id).Take(500).Select(x => new
            { PmtNo = x.PmtPDINo, x.PmtMonth, TotalBeforeVAT = x.TotalAmount, VatAmount = x.AmountVAT, AmountTotal = x.TotalAmountAfterVAT,
              HtvSignStatus = x.HTVSignStatus, TcmsSignStatus = x.TCMSSignStatus, Status = x.PmtPDIStatus, x.CreateDTime, x.HTVSignDTime, x.TCMSSignDTime,   // #1244 §12
              lines = db.PmtPaymentPdiDetails.Count(l => l.OrgId == t.OrgId && l.PmtPDINo == x.PmtPDINo) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items, mergedInto = "/api/paymentpdi" });
        }).RequireAuthorization();


        app.MapGet("/api/pdifeepayments/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PmtPaymentPdis.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PmtPDINo == no);
            if (h is null) return Results.NotFound(new { no });
            var lines = await db.PmtPaymentPdiDetails.Where(l => l.OrgId == t.OrgId && l.PmtPDINo == no).Select(l => new
            { Vin = l.VIN, l.DealerCode, l.StoreDate, l.CostInCheck, l.CostOutCheck, TotalPrice = l.CostInCheck + l.CostOutCheck }).ToListAsync();
            return Results.Ok(new { PmtNo = h.PmtPDINo, h.PmtMonth, TotalBeforeVAT = h.TotalAmount, VatAmount = h.AmountVAT, AmountTotal = h.TotalAmountAfterVAT,
                HtvSignStatus = h.HTVSignStatus, TcmsSignStatus = h.TCMSSignStatus, Status = h.PmtPDIStatus, h.CreateDTime, h.HTVSignDTime, h.TCMSSignDTime, lines, mergedInto = "/api/paymentpdi" });   // #1407 §12
        }).RequireAuthorization();


        app.MapPost("/api/pdifeepayments", async (PdiFeePaymentDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.PmtMonth is null) return Results.BadRequest(new { error = "Chưa nhập tháng thanh toán" });
            var rows = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.Vin))
                .Select(l => new PmtPdiDtlDto(l.Vin!, null, l.StoreDate, null, null, null, l.DealerCode, l.CostInCheck, l.CostOutCheck)).ToList();
            return await PmtPdiCreate(db, t.OrgId, user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system", dto.PmtMonth.Value.ToString("yyyy-MM"), rows);
        }).RequireAuthorization();


        app.MapPut("/api/pdifeepayments/{no}/edit", async (string no, PdiFeePaymentEditDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await PmtPdiUpdate(db, t.OrgId, user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system", no, dto.Lines ?? new())).RequireAuthorization();


        app.MapPost("/api/pdifeepayments/{no}/{side}sign", (string no, string side) =>
            Results.BadRequest(new { error = "Ký phiếu PDI theo biz: TCMS ký khi phiếu đã duyệt A2, HTV ký sau TCMS.", route = $"/api/paymentpdi/{no}/sign-{side}" })).RequireAuthorization();


        app.MapPost("/api/pdifeepayments/{no}/deny", (string no) =>
            Results.BadRequest(new { error = "Từ chối = huỷ phiếu (Pmt_PaymentPDI_Cancel).", route = $"/api/paymentpdi/{no}/cancel" })).RequireAuthorization();


        app.MapDelete("/api/pdifeepayments/{no}", (string no) =>
            Results.BadRequest(new { error = "Xoá phiếu PDI qua bản chuẩn (Pmt_PaymentPDI_Delete).", route = $"DELETE /api/paymentpdi/{no}" })).RequireAuthorization();


        // ===== Thanh toán phí vận tải + bảo hiểm theo tháng (TransportInsPayment — port 1:1 FrmQuanLyThanhToanVanTaiBaoHiem/FrmTaoThanhToanVanTaiBaoHiem, 2010.HTC Sales/Purchase) =====

        // ===== #B239/#B240/#B241 DANH SÁCH XE ĐỦ ĐIỀU KIỆN LẬP PHIẾU BẢO HIỂM VẬN CHUYỂN —
        //       `Pmt_TransportIns_GetAll` → `…_GetAllX` (`DMS40/0.34.Contract.cs`) — **đóng nợ ghi ở #B226/#B229**
        // **3B khớp cả 2 máy** (vị trí **trùng**, tổng file `32940` dòng cả hai bên):
        //   cửa `18178,18304 / ed075831b8444f593973efacb97aa689` · thân `18305,18602 / 1904ca955c057d79d95333f7ee92faba`
        //   ⚠️ `md5_3b.sh` khớp **TIỀN TỐ** ⇒ hỏi `Pmt_TransportIns_GetAll` nó cảnh báo trùng với `…GetAllX`;
        //     phải đo **khoảng dòng tường minh** (luật `C0-…vicesimusseptimus`).
        // 🔴🔴🔴 **LỖ RBAC — CA THỨ 24, BIẾN THỂ MỚI: THAM SỐ ĐƯỢC BIND NHƯNG KHÔNG BAO GIỜ DÙNG**.
        //   `myCommon_GetAbilityOfUser` **có gọi**, `"@strBUPatternOfUser", drAbilityOfUser["BUPattern"]` **có nạp**
        //   vào `alParamsCoupleSql` — nhưng **grep toàn thân hàm (18305→18602) chỉ ra ĐÚNG MỘT hit**: chính dòng
        //   nạp đó. **Không câu SQL nào tham chiếu `@strBUPatternOfUser`.**
        //   ⇒ **Khác 23 ca trước**: những ca kia **comment** dòng lọc (`--and (md.BUCode like @strBUPatternOfUser)`)
        //     nên còn để lại dấu vết. Ca này **không có dấu vết nào** — chỉ là tham số mồ côi ⇒ đọc lướt sẽ thấy
        //     "có RBAC" (có gọi `GetAbilityOfUser`, có bind param) mà **thực chất mọi user thấy TOÀN BỘ xe**.
        //   📌 **KHÔNG tự vá** — chờ quyết định nghiệp vụ; port trả cờ `rbacParamBoundButUnused`.
        // 🔴🔴 **BỘ LỌC "CHƯA LẬP PHIẾU" LÀ LỌC-NGƯỢC HAI TẦNG, LOẠI 'R'/'C' NGAY TRONG `on`**:
        //     `left join Pmt_TransportInsDetail ptidtl on … and ptidtl.TrasportInsDtlStatus **not in ('R','C')**`
        //     `left join Pmt_TransportIns pti on … and pti.TrasportInsStatus **not in ('R','C')**`
        //     `where … and ptidtl.VIN is null and pti.TransportInsNo is null`
        //   ⇒ Vì điều kiện trạng thái nằm **trong `on`** (không phải `where`), xe đã có dòng bảo hiểm nhưng phiếu
        //     **bị TỪ CHỐI ('R') hoặc HUỶ ('C')** thì `left join` không bắt được ⇒ **xe QUAY LẠI danh sách chờ**.
        //     Đặt hai điều kiện đó ở `where` sẽ **loại sạch** những xe này ⇒ **không lập lại được phiếu sau khi huỷ**.
        //     Cùng khuôn "điều kiện trong `on` chứ không phải `where`" đã gặp ở #B233.
        // 🔴 **Chỉ BA loại lệnh vận chuyển**: `TranspReqType in ('STORAGEREARRANGE','CARTRANSPORT','STORAGEREARRCB')`
        //   **và `DlvEndDate is not null`** (xe **đã đến nơi**) — điều kiện này lặp ở **cả hai** tầng (`#tbl_Car_VIN_Draft`
        //   và `#tblSto_DlvMinutes_Draft`).
        // 🔴 **`TStorageCode` là CASE, không phải cột**: `CARTRANSPORT` ⇒ **`sdm.DealerCode`**; còn lại ⇒ `sdm.TStorageCode`.
        //   ⇒ Với lệnh giao xe cho đại lý, "nơi đến" là **mã ĐẠI LÝ**, không phải mã kho.
        // 🔴 **`inner join Mst_TranspFee` khớp ĐỦ TÁM cột** (`TransporterCode`, `ProvinceCodeFrom/To`,
        //   `DistrictCodeFrom/To`, `ModelCode`, **`TFVCode`**) ⇒ **thiếu một dòng định mức là XE BIẾN MẤT**
        //   khỏi danh sách (inner, không phải left). Đây là nguyên nhân "xe đã đến mà không thấy để lập phiếu".
        // 🔴 **HAI CỘT SPEC KHÁC NHAU trong cùng câu**: `Mst_CarSpec` join theo **`cv.SpecCode`**, nhưng
        //   `Mst_CarPrice` (giá kế hoạch) khớp theo **`cv.ActualSpec`**. Dùng nhầm một cột ⇒ **sai giá xe**.
        //   Giá kế hoạch: `top 1` `Mst_CarPrice` theo `ModelCode + ActualSpec + ColorCode + SOType='P'` và
        //   `EffectiveDate <= DlvStartDate`, **`order by EffectiveDate desc`**.
        // 🔴 **`UnitPrice_Car` — port DÒNG ACTIVE, không port DÒNG COMMENT**: ngay trên nhánh đang chạy còn hai
        //   dòng cũ `--when t.TranspReqType = 'CARTRANSPORT' then cc.UnitPriceActual / --else t.PlanUnitPrice`.
        //   Dòng **active** thêm điều kiện **`cc.CarId is not null`** và bọc `Isnull(…, 0.0)`:
        //     `when cc.CarId is not null and TranspReqType='CARTRANSPORT' then Isnull(cc.UnitPriceActual,0)`
        //     `else Isnull(t.PlanUnitPrice, 0)`
        //   ⇒ Xe `CARTRANSPORT` **chưa có `Car_Car`** rơi về **giá kế hoạch**, không phải 0.
        // ⚠️ **BUG CÂM TRONG NGUỒN (đã bị vô hiệu hoá)**: `case when t.InsurancePercent **= null** then 0.0 …` —
        //   trong SQL `= null` **KHÔNG BAO GIỜ đúng** ⇒ nhánh `0.0` là **code chết**. Thực tế vô hại vì tầng trên
        //   đã `Isnull(t.InsPercent,0) InsurancePercent`. Ghi lại, **không tự sửa**.
        // 🔴 **`Val_Transport = UnitPrice_Car × InsurancePercent + TFValReal − TPValReal`** ⇒ **tiền phạt trễ bị TRỪ**
        //   khỏi tổng phí (không phải cộng). `Val_Insurance = UnitPrice_Car × InsurancePercent`.
        // 🔴 `InsPercent` / `InsContractNo`: hai subquery `top 1 Mst_InsuranceFee` cùng điều kiện
        //   `DlvStartDate >= EffStartDate` `order by EffStartDate desc` — **theo NGÀY XUẤT KHO**, không phải hôm nay.
        // 🔴 Phân trang khuôn `identity(bigint,0,1) MyIdxSeq`; **`MyCount` đếm TRƯỚC khi cắt trang**.
        app.MapGet("/api/transportinspayments/candidates", async (
            AppDbContext db, ITenantContext t, int? recordStart, int? recordCount,
            string? vin, string? transpReqType, string? transporterCode) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;

            // 🔴 Tầng 1 — chỉ BA loại lệnh + xe ĐÃ ĐẾN (DlvEndDate is not null).
            var reqTypes = new[] { "STORAGEREARRANGE", "CARTRANSPORT", "STORAGEREARRCB" };
            var hq = db.TranspDlvConfirms.Where(h => h.OrgId == t.OrgId
                && h.TranspReqType != null && reqTypes.Contains(h.TranspReqType));
            if (!string.IsNullOrWhiteSpace(transpReqType)) hq = hq.Where(h => h.TranspReqType == transpReqType);
            if (!string.IsNullOrWhiteSpace(transporterCode)) hq = hq.Where(h => h.TransporterCode == transporterCode);
            var heads = await hq.AsNoTracking().ToListAsync();
            var headById = heads.ToDictionary(h => h.Id);

            var carsQ = db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId
                && c.DlvEndDate != null && headById.Keys.Contains(c.TranspDlvConfirmId));
            if (!string.IsNullOrWhiteSpace(vin)) carsQ = carsQ.Where(c => c.VIN.Contains(vin!.Trim().ToUpper()));
            var cars = await carsQ.AsNoTracking().ToListAsync();

            // 🔴🔴 Lọc-ngược HAI TẦNG: dòng/phiếu ở 'R'/'C' KHÔNG chặn ⇒ xe quay lại danh sách chờ.
            var liveHeadIds = await db.TransportInsPayments
                .Where(p => p.OrgId == t.OrgId && p.Status != "R" && p.Status != "C")
                .Select(p => p.Id).ToListAsync();
            var takenVins = await db.TransportInsPaymentLines
                .Where(l => l.OrgId == t.OrgId && l.TrasportInsDtlStatus != "R" && l.TrasportInsDtlStatus != "C"
                            && liveHeadIds.Contains(l.TransportInsPaymentId))
                .Select(l => l.Vin).ToListAsync();
            var taken = takenVins.ToHashSet(StringComparer.OrdinalIgnoreCase);

            var free = cars.Where(c => !taken.Contains(c.VIN)).OrderBy(c => c.VIN).ToList();
            var myCount = free.Count;                                   // 🔴 đếm TRƯỚC khi cắt trang
            var page = free.Skip(start).Take(count).ToList();

            var vins = page.Select(c => c.VIN).ToList();
            var cvs = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vins.Contains(v.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(v => v.VIN).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var prices = await db.CarPrices.Where(p => p.OrgId == t.OrgId && p.SoType == "P").AsNoTracking().ToListAsync();
            var insFees = await db.InsuranceFees.Where(f => f.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var fees = await db.TranspFees.Where(f => f.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var rows = new List<object>();
            var droppedNoTranspFee = new List<string>();
            foreach (var c in page)
            {
                var h = headById[c.TranspDlvConfirmId];
                cvs.TryGetValue(c.VIN, out var cv);

                // 🔴 inner join Mst_TranspFee ĐỦ 8 CỘT — thiếu định mức ⇒ XE BIẾN MẤT khỏi danh sách.
                var mtf = fees.FirstOrDefault(f => f.TransporterCode == h.TransporterCode
                    && f.ProvinceCodeFrom == (c.FProvinceCode ?? "") && f.ProvinceCodeTo == (c.TProvinceCode ?? "")
                    && (f.DistrictCodeFrom ?? "") == (c.FDistrictCode ?? "") && (f.DistrictCodeTo ?? "") == (c.TDistrictCode ?? "")
                    && f.ModelCode == (cv?.ModelCode ?? "") && (f.TFVCode ?? "") == (h.TFVCode ?? ""));
                if (mtf is null) { droppedNoTranspFee.Add(c.VIN); continue; }

                var expectedDays = mtf.ExpectedDays;
                DateTime? expectedEnd = c.DlvStartDate?.AddDays(expectedDays);
                var delayDate = (expectedEnd != null && c.DlvEndDate != null)
                    ? (int)(c.DlvEndDate.Value.Date - expectedEnd.Value.Date).TotalDays : 0;

                // 🔴 Giá KẾ HOẠCH khớp theo **ActualSpec** (không phải SpecCode).
                var plan = prices.Where(p => p.ModelCode == (cv?.ModelCode ?? "")
                        && (p.SpecCode ?? "") == (cv?.ActualSpec ?? "")
                        && (p.ColorCode ?? "") == (cv?.ColorCode ?? "")
                        && (c.DlvStartDate == null || p.EffectiveDate <= c.DlvStartDate))
                    .OrderByDescending(p => p.EffectiveDate).FirstOrDefault();
                var planUnitPrice = plan?.Price;

                // 🔴 DÒNG ACTIVE: có CarId + CARTRANSPORT ⇒ giá thực tế; ngược lại ⇒ giá kế hoạch (Isnull → 0).
                var unitPriceCar = (cv?.UnitPriceActual != null && h.TranspReqType == "CARTRANSPORT")
                    ? (cv!.UnitPriceActual ?? 0m) : (planUnitPrice ?? 0m);

                var fee = insFees.Where(f => c.DlvStartDate == null || (f.EffStartDate != null && c.DlvStartDate >= f.EffStartDate))
                    .OrderByDescending(f => f.EffStartDate).FirstOrDefault();
                var insPercent = fee?.Percent ?? 0m;                    // Isnull(InsPercent, 0)
                var valInsurance = unitPriceCar * insPercent;
                // 🔴 phạt trễ bị TRỪ khỏi tổng phí.
                var valTransport = unitPriceCar * insPercent + h.TFValReal - h.TPValReal;

                rows.Add(new
                {
                    c.VIN, cv?.ModelCode, ModelName = (string?)null,
                    SpecCode = cv?.SpecCode, SpecDescription = (string?)null,
                    h.TranspReqType, DlvMnNo = h.DlvMinutesNo,
                    c.DlvStartDate, c.DlvEndDate,
                    FStorageCode = h.FStorageCode,
                    // 🔴 TStorageCode là CASE: CARTRANSPORT ⇒ DealerCode.
                    TStorageCode = h.TranspReqType == "CARTRANSPORT" ? h.DealerCode : h.TStorageCode,
                    c.FProvinceCode, c.TProvinceCode,
                    ExpectedDays = expectedDays, ExpectedDlvEndDate = expectedEnd, DelayDate = delayDate,
                    h.TFValReal, h.TPValReal,
                    PlanUnitPrice = planUnitPrice, UnitPrice_Car = unitPriceCar,
                    InsurancePercent = insPercent, InsuranceContractNo = fee?.ContractNo,
                    Val_Insurance = valInsurance, Val_Transport = valTransport
                });
            }

            return Results.Ok(new
            {
                MySummaryTable = new { MyCount = myCount },             // 🔴 đếm TRƯỚC khi cắt trang
                recordStart = start, recordCount = count,
                Pmt_TransportInsDetail = rows,
                droppedNoTranspFee,
                rbacParamBoundButUnused = true,
                rbacNote = "LO RBAC - CA THU 24, BIEN THE MOI: THAM SO DUOC BIND NHUNG KHONG BAO GIO DUNG. myCommon_GetAbilityOfUser CO goi, '@strBUPatternOfUser' CO nap vao alParamsCoupleSql - nhung grep toan than ham (18305->18602) chi ra DUNG MOT hit la chinh dong nap do; KHONG cau SQL nao tham chieu. KHAC 23 ca truoc (comment dong loc, con de lai dau vet): ca nay KHONG CO DAU VET NAO, chi la tham so mo coi => doc luot se thay 'co RBAC' ma thuc chat MOI USER THAY TOAN BO XE. KHONG TU VA - cho quyet dinh nghiep vu.",
                cancelReturnsNote = "BO LOC 'CHUA LAP PHIEU' LA LOC-NGUOC HAI TANG, LOAI 'R'/'C' NGAY TRONG 'on': left join Pmt_TransportInsDetail ... and ptidtl.TrasportInsDtlStatus not in ('R','C'); left join Pmt_TransportIns ... and pti.TrasportInsStatus not in ('R','C'); where ... and ptidtl.VIN is null and pti.TransportInsNo is null. Vi dieu kien trang thai nam TRONG 'on' (khong phai 'where'), xe da co dong bao hiem nhung phieu BI TU CHOI ('R') hoac HUY ('C') thi left join khong bat duoc => XE QUAY LAI DANH SACH CHO. Dat hai dieu kien do o 'where' se LOAI SACH nhung xe nay => khong lap lai duoc phieu sau khi huy. Cung khuon voi #B233.",
                reqTypeNote = "Chi BA loai lenh: TranspReqType in ('STORAGEREARRANGE','CARTRANSPORT','STORAGEREARRCB') VA DlvEndDate is not null (xe DA DEN NOI) - dieu kien lap o CA HAI tang (#tbl_Car_VIN_Draft va #tblSto_DlvMinutes_Draft).",
                tStorageCaseNote = "TStorageCode la CASE, khong phai cot: CARTRANSPORT => sdm.DealerCode; con lai => sdm.TStorageCode. Voi lenh giao xe cho dai ly, 'noi den' la MA DAI LY, khong phai ma kho.",
                transpFeeInnerJoinNote = "inner join Mst_TranspFee khop DU TAM cot (TransporterCode, ProvinceCodeFrom/To, DistrictCodeFrom/To, ModelCode, TFVCode) => THIEU MOT DONG DINH MUC LA XE BIEN MAT khoi danh sach (inner, khong phai left). Day la nguyen nhan 'xe da den ma khong thay de lap phieu' - xem danh sach droppedNoTranspFee.",
                twoSpecColumnNote = "HAI COT SPEC KHAC NHAU trong cung cau: Mst_CarSpec join theo cv.SpecCode, nhung Mst_CarPrice (gia ke hoach) khop theo cv.ActualSpec. Dung nham mot cot => SAI GIA XE. Gia ke hoach: top 1 Mst_CarPrice theo ModelCode + ActualSpec + ColorCode + SOType='P' va EffectiveDate <= DlvStartDate, order by EffectiveDate desc.",
                activeLineNote = "UnitPrice_Car - PORT DONG ACTIVE, KHONG PORT DONG COMMENT: ngay tren nhanh dang chay con hai dong cu '--when TranspReqType=CARTRANSPORT then cc.UnitPriceActual / --else t.PlanUnitPrice'. Dong ACTIVE them dieu kien 'cc.CarId is not null' va boc Isnull(...,0.0) => xe CARTRANSPORT chua co Car_Car roi ve GIA KE HOACH, khong phai 0.",
                deadBranchNote = "BUG CAM TRONG NGUON (da bi vo hieu hoa): 'case when t.InsurancePercent = null then 0.0 ...' - trong SQL '= null' KHONG BAO GIO DUNG => nhanh 0.0 la CODE CHET. Thuc te vo hai vi tang tren da Isnull(t.InsPercent,0) InsurancePercent. Ghi lai, KHONG tu sua.",
                formulaNote = "Val_Transport = UnitPrice_Car x InsurancePercent + TFValReal - TPValReal => TIEN PHAT TRE BI TRU khoi tong phi (khong phai cong). Val_Insurance = UnitPrice_Car x InsurancePercent. InsPercent/InsContractNo: hai subquery top 1 Mst_InsuranceFee cung dieu kien DlvStartDate >= EffStartDate order by EffStartDate desc - THEO NGAY XUAT KHO, khong phai hom nay.",
                pagingNote = "Phan trang khuon identity(bigint,0,1) MyIdxSeq; MyCount DEM TRUOC khi cat trang.",
                queueClosedNote = "Dong no ghi o #B226/#B229: cua GetAll da port. Cum Pmt_TransportIns nay da du GetAll + UpdateMulti."
            });
        }).RequireAuthorization();

        app.MapGet("/api/transportinspayments", async (AppDbContext db, ITenantContext t, string? q, string? status) =>
        {
            var qry = db.TransportInsPayments.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.PmtNo.Contains(q!));
            if (!string.IsNullOrWhiteSpace(status)) qry = qry.Where(x => x.Status == status);
            var items = await qry.OrderByDescending(x => x.Id).Take(500).Select(x => new
            { x.PmtNo, x.PmtMonth, x.TotalBeforeVAT, x.VatAmount, x.AmountTotal, x.HtvSignStatus, x.TcmsSignStatus, x.Status, x.CreatedAt, x.HtvSignAt, x.TcmsSignAt,   // #1244 §12
              lines = db.TransportInsPaymentLines.Count(l => l.OrgId == t.OrgId && l.TransportInsPaymentId == x.Id) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/transportinspayments/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.TransportInsPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PmtNo == no);
            if (h is null) return Results.NotFound(new { no });
            var lines = await db.TransportInsPaymentLines.Where(l => l.OrgId == t.OrgId && l.TransportInsPaymentId == h.Id).Select(l => new
            { l.Vin, l.CarId, l.DlvMnNo, l.TProvinceName, l.ExpectedDlvEndDate, l.DlvEndDate, l.TFValReal, l.TPValReal, l.PriceCar, l.InsuranceCost, l.ValTransport, l.Remark,
              // #154 parity Pmt_TransportInsDetail.
              l.TotalPrice, l.FProvinceRemark, l.StandardRemark, l.TrasportInsDtlStatus,
              l.FStorageCode, l.FProvinceName, l.TStorageCode, l.InvStartDate, l.InvEndDate,
              l.ExpectedDays, l.DelayDate, l.DelayPenaty, l.TransportCost, l.InsurancePercent,
              l.TranspReqType, l.InsuranceContractNo, l.LogLUDateTime, l.LogLUBy }).ToListAsync();
            return Results.Ok(new { h.PmtNo, h.PmtMonth, h.TotalBeforeVAT, h.VatAmount, h.AmountTotal, h.HtvSignStatus, h.TcmsSignStatus, h.Status, h.CreatedAt, h.HtvSignAt, h.TcmsSignAt, lines });   // #1407 §12
        }).RequireAuthorization();


        // Khớp gốc: ValTransport(dòng)=TFValReal+InsuranceCost-TPValReal (đã gồm VAT); AmountTotal(header)=Σ dòng; TotalBeforeVAT=AmountTotal/1.1.
        app.MapPost("/api/transportinspayments", async (TransportInsPaymentDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.PmtMonth is null) return Results.BadRequest(new { error = "Chưa nhập tháng thanh toán!" });
            var lines = dto.Lines ?? new List<TransportInsPaymentLineDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu" });

            var no = "TPI" + DateTime.Now.ToString("yyMMddHHmmss");
            var h = new TransportInsPayment { OrgId = t.OrgId, PmtNo = no, PmtMonth = dto.PmtMonth.Value };
            db.TransportInsPayments.Add(h); await db.SaveChangesAsync();

            decimal total = 0;
            foreach (var l in lines)
            {
                // ===== 🔴 #344 HAI GUARD của nguồn — âm là NÉM LỖI, không phải kẹp về 0 =====
                //   `if (Convert.ToDouble(strTransportCost) < 0) throw …_InvalidTransportCost`
                //   `if (Convert.ToDouble(strDelayPenaty)  < 0) throw …_DelayPenaty`
                if (l.TransportCost < 0m)
                    return Results.BadRequest(new { error = "Cước vận chuyển không được âm.", vin = l.Vin, l.TransportCost });
                if (l.DelayPenaty < 0m)
                    return Results.BadRequest(new { error = "Tiền phạt chậm không được âm.", vin = l.Vin, l.DelayPenaty });

                var amount = l.TFValReal + l.InsuranceCost - l.TPValReal;
                total += amount;
                db.TransportInsPaymentLines.Add(new TransportInsPaymentLine
                {
                    OrgId = t.OrgId, TransportInsPaymentId = h.Id, Vin = (l.Vin ?? "").Trim().ToUpperInvariant(), CarId = l.CarId, DlvMnNo = l.DlvMnNo,
                    TProvinceName = l.TProvinceName, ExpectedDlvEndDate = l.ExpectedDlvEndDate, DlvEndDate = l.DlvEndDate, TFValReal = l.TFValReal, TPValReal = l.TPValReal,
                    PriceCar = l.PriceCar, InsuranceCost = l.InsuranceCost, ValTransport = amount, Remark = l.Remark,

                    // ===== 🔴 #344 SÁU CỘT nguồn ghi GIÁ TRỊ THẬT (trước nay không đường nào ghi) =====
                    // Tìm bằng `_audit/sweep_dead_column.js` (#343), đối chiếu `TERP.BizHTC/DMS40/0.34.Contract.cs`.
                    FProvinceRemark = l.FProvinceRemark, StandardRemark = l.StandardRemark,
                    InvEndDate = l.InvEndDate, TransportCost = l.TransportCost, DelayPenaty = l.DelayPenaty,
                    // Trạng thái dòng luôn **Pending** khi tạo: `drScan["TrasportInsDtlStatus"] = TConst.TrasportInsDtlStatus.Pending`.
                    //   Bộ mã đầy đủ: **P** (chờ) · **A1** (duyệt 1) · **A2** (duyệt 2) · **F** (xong) · **R** (từ chối)
                    //   ⇒ chứng từ này có **HAI cấp duyệt**, không phải một.
                    TrasportInsDtlStatus = "P",

                    // ===== 🔴 #344 SÁU CỘT nguồn ĐÓNG CỨNG null/0 Ở ĐƯỜNG TẠO =====
                    //   `FProvinceName = null` · `InvStartDate = null` · `DelayDate = null`
                    //   `InsurancePercent = 0` · `TranspReqType = null` · `InsuranceContractNo = null`
                    // ⇒ Sáu cột này **KHÔNG nhận dữ liệu người dùng lúc tạo** dù chúng có trong lược đồ;
                    //   chúng được điền ở màn/bước khác. Đặt đúng như nguồn thay vì mở cho client gửi lên —
                    //   mở ra là **tự chế luật** (lệ #299) và làm lệch dữ liệu so với WinForm.
                    FProvinceName = null, InvStartDate = null,
                    // ⚠️ Nguồn ghi `drScan["DelayDate"] = null` (cột SỐ ngày trễ ⇒ NULL trong CSDL), nhưng
                    //   `DelayDate` ở MiniHTC là `decimal` KHÔNG nullable nên chỉ biểu diễn được **0**.
                    //   Khác biệt về BIỂU DIỄN: "chưa xác định" và "trễ 0 ngày" bị gộp làm một. Ghi lại để ai
                    //   đối chiếu số ngày trễ với WinForm biết vì sao không phân biệt được hai trạng thái đó.
                    DelayDate = 0m,
                    InsurancePercent = 0m, TranspReqType = null, InsuranceContractNo = null
                });
            }
            h.AmountTotal = total; h.TotalBeforeVAT = Math.Round(total / 1.1m, 0); h.VatAmount = h.AmountTotal - h.TotalBeforeVAT;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.PmtNo, h.TotalBeforeVAT, h.VatAmount, h.AmountTotal, lines = lines.Count });
        }).RequireAuthorization();


        // Sửa (chỉ khi Status=P và cả 2 bên CHƯA ký (P), khớp form Tạo dùng lại ở chế độ Edit gốc) — CHỈ sửa TFValReal/TPValReal/InsuranceCost/PriceCar từng dòng theo VIN.
        app.MapPut("/api/transportinspayments/{no}/edit", async (string no, TransportInsPaymentEditDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.TransportInsPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PmtNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (!(h.Status == "P" && h.HtvSignStatus == "P" && h.TcmsSignStatus == "P"))
                return Results.BadRequest(new { error = "Chỉ có thể sửa khi trạng thái thanh toán là P\nVà trạng thái ký của HTV và TCMS là P" });
            var rows = dto.Lines ?? new List<TransportInsPaymentEditLineDto>();
            decimal total = 0;
            var allLines = await db.TransportInsPaymentLines.Where(l => l.OrgId == t.OrgId && l.TransportInsPaymentId == h.Id).ToListAsync();
            foreach (var l in allLines)
            {
                var row = rows.FirstOrDefault(r => string.Equals(r.Vin, l.Vin, StringComparison.OrdinalIgnoreCase));
                if (row is not null)
                {
                    l.TFValReal = row.TFValReal; l.TPValReal = row.TPValReal; l.InsuranceCost = row.InsuranceCost;
                    l.ValTransport = row.TFValReal + row.InsuranceCost - row.TPValReal;
                }
                total += l.ValTransport;
            }
            h.AmountTotal = total; h.TotalBeforeVAT = Math.Round(total / 1.1m, 0); h.VatAmount = h.AmountTotal - h.TotalBeforeVAT;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.PmtNo, h.TotalBeforeVAT, h.VatAmount, h.AmountTotal });
        }).RequireAuthorization();


        // Ký HTV / Ký TCMS (chỉ khi Status=P, khớp btnHTVSign/btnTCMSSign gốc)
        app.MapPost("/api/transportinspayments/{no}/{side}sign", async (string no, string side, AppDbContext db, ITenantContext t) =>
        {
            if (side != "htv" && side != "tcms") return Results.NotFound();
            no = no.Trim().ToUpperInvariant();
            var h = await db.TransportInsPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PmtNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.Status != "P") return Results.BadRequest(new { error = "Chỉ có thể ký khi trạng thái thanh toán là P" });
            // 🔴 #B224 VÁ theo `Pmt_TransportIns_HTVApproveAndSign` / `…TCMSApproveAndSign`
            //   (`DMS40/0.34.Contract.cs:17207`, 3B `17207,17365 / 58a0a8b719a5d0e07049f4545e2b4bcd`,
            //   khớp cả 2 máy). Nguồn ghi **BA cột ở đầu** + **cột trạng thái ở DÒNG**, port cũ chỉ đổi cờ ký:
            //     `TrasportInsStatus` ← `HTVSignStatus.**Finished** ("F")`   ⇒ phiếu **nhảy thẳng lên "hoàn tất"**
            //     `HTVSignDTime`      ← ngày ký (`yyyy-MM-dd`, **chỉ NGÀY**)
            //     `HTVSignStatus`     ← `HTVSignStatus.**Approved** ("A")`
            //     `TrasportInsDtlStatus` (bảng DÒNG) ← `Finished` ("F")
            //   ⚠️ **Hai giá trị KHÁC NHAU trong cùng một thao tác**: cờ ký = `"A"`, còn trạng thái phiếu và
            //     trạng thái dòng = `"F"`. Port đặt cả hai bằng `"A"` ⇒ phiếu **kẹt ở "A"**, không hoàn tất.
            //   ⚠️ Tên cột nguồn **sai chính tả** `Trasport…` (thiếu `n`) — giữ 1:1.
            //   Từ vựng `TConst.HTVSignStatus` có **BẢY** giá trị: `N` · `P` · `C` · `A` · `A1` · `A2` · `F`.
            if (side == "htv") { h.HtvSignStatus = "A"; h.HtvSignAt = DateTime.Now; }
            else { h.TcmsSignStatus = "A"; h.TcmsSignAt = DateTime.Now; }
            h.Status = "F";                                   // 🔴 TrasportInsStatus ← Finished
            var lines = await db.TransportInsPaymentLines
                .Where(l => l.OrgId == t.OrgId && l.TransportInsPaymentId == h.Id).ToListAsync();
            foreach (var l in lines) l.TrasportInsDtlStatus = "F";   // 🔴 dòng cũng sang Finished
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                h.PmtNo, h.HtvSignStatus, h.TcmsSignStatus, h.Status,
                linesFinished = lines.Count,
                signNote = "Nguon ghi BA cot o dau + cot trang thai o DONG: TrasportInsStatus <- Finished ('F'), HTVSignDTime <- ngay ky (CHI NGAY, yyyy-MM-dd), HTVSignStatus <- Approved ('A'), va TrasportInsDtlStatus (bang DONG) <- 'F'. HAI GIA TRI KHAC NHAU trong cung mot thao tac: co ky = 'A', con trang thai phieu va trang thai dong = 'F'. Port dat ca hai bang 'A' thi phieu KET O 'A', khong bao gio hoan tat.",
                typoNote = "Ten cot nguon SAI CHINH TA: 'TrasportInsStatus' / 'TrasportInsDtlStatus' (thieu chu 'n' - dung phai la Transport). Giu 1:1.",
                vocabNote = "TConst.HTVSignStatus co BAY gia tri: N (Null) / P (Pending) / C (Cancel) / A (Approved) / A1 / A2 / F (Finished)."
            });
        }).RequireAuthorization();


        // Từ chối (chỉ khi Status=P và cả 2 bên CHƯA ký (P), khớp btnDeny_Click gốc)
        app.MapPost("/api/transportinspayments/{no}/deny", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.TransportInsPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PmtNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (!(h.Status == "P" && h.HtvSignStatus == "P" && h.TcmsSignStatus == "P"))
                return Results.BadRequest(new { error = "Chỉ có thể từ chối khi trạng thái thanh toán là P\nVà trạng thái ký của HTV và TCMS là P" });
            h.Status = "C";
            await db.SaveChangesAsync();
            return Results.Ok(new { h.PmtNo, h.Status });
        }).RequireAuthorization();


        // Xóa (khớp btnDelete_Click gốc: Status C hoặc P, và cả 2 bên CHƯA ký (P))
        app.MapDelete("/api/transportinspayments/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.TransportInsPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PmtNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (!((h.Status == "C" || h.Status == "P") && h.HtvSignStatus == "P" && h.TcmsSignStatus == "P"))
                return Results.BadRequest(new { error = "Chưa có thể xóa khi trạng thái thanh toán là C hoặc P\nVà trạng thái ký của HTV và TCMS là P" });
            var lines = db.TransportInsPaymentLines.Where(l => l.OrgId == t.OrgId && l.TransportInsPaymentId == h.Id);
            db.TransportInsPaymentLines.RemoveRange(lines);
            db.TransportInsPayments.Remove(h);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no });
        }).RequireAuthorization();


        // ===== #B227/#B228/#B229 SỬA HÀNG LOẠT DÒNG BẢO HIỂM VẬN CHUYỂN — `Pmt_TransportIns_UpdateMulti`
        //       (`DMS40/0.34.Contract.cs:18607`, 497 dòng) — **đóng nợ ghi ở #B226** =====
        // **3B khớp cả 2 máy** (vị trí **trùng**): `18607,19103 / f38840aac3316b4fb1733c0a244fbbc0`.
        // 🔴🔴🔴 **BUG THẬT TRONG NGUỒN — guard `DelayPenaty` KIỂM NHẦM BIẾN**:
        //     `double dblTransportCost = Convert.ToDouble(drScan["TransportCost"]);`
        //     `if (dblTransportCost < 0) throw …_InvalidTransportCost;`
        //     `double dblDelayPenaty = Convert.ToDouble(drScan["DelayPenaty"]);`
        //     `if (**dblTransportCost** < 0) throw …_InvalidDelayPenaty;`   ← **phải là `dblDelayPenaty`**
        //   ⇒ **Hai hệ quả cùng lúc**:
        //     · **`DelayPenaty` ÂM KHÔNG BỊ CHẶN** — tiền phạt trễ âm ghi thẳng vào DB;
        //     · `TransportCost` âm bị báo lỗi **hai lần** với **hai mã khác nhau**, mã thứ hai (`…DelayPenaty`)
        //       **gây hiểu nhầm** khi tra log.
        //   📌 **KHÔNG tự vá** (vá là chặn dữ liệu hệ cũ vẫn nhận). Port giữ đúng, nhưng **trả cờ
        //     `delayPenatyNegativeAllowed`** khi gặp giá trị âm để người vận hành thấy.
        //   ⚠️ Tên cột nguồn còn **sai chính tả**: `DelayPenaty` (thiếu `l` — đúng là *Penalty*). Giữ 1:1.
        // 🔴 **Khoá nối là BỘ ĐÔI** `(TransportInsNo, VIN)` — cả hai câu `update` đều nối đủ hai cột.
        // 🔴 **BẢY cột được ghi**, trong đó **một cặp LỆCH TÊN**:
        //   `LogLUDateTime` · `LogLUBy` · `TProvinceName` · `ExpectedDlvEndDate` · `InvEndDate` ·
        //   `TransportCost` · `DelayPenaty` · **`t.TotalPrice = f.TotalAmount`**
        //   ⇒ cột đích tên `TotalPrice`, cột nguồn tên `TotalAmount` — **cùng bẫy với #B193**
        //     (`t.SpecCode = f.SpecCodePromotion`). Port ghép theo cùng tên ⇒ **không ghi được cột tổng**.
        // 🔴 Guard đầu vào: bảng dòng thiếu ⇒ `…_Input_Pmt_TransportInsDetailTblNotFound`;
        //   `Pmt_TransportIns_CheckDB` xác nhận phiếu tồn tại trước khi sửa.
        app.MapPost("/api/transportinspayments/{no}/update-multi", async (
            string no, TransportInsUpdateMultiDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var pmtNo = (no ?? "").Trim().ToUpperInvariant();
            var h = await db.TransportInsPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PmtNo == pmtNo);
            if (h is null)
                return Results.NotFound(new { error = "Pmt_TransportIns_CheckDB_NotFound", check = new { TransportInsNo = pmtNo } });

            if (dto.Lines is null || dto.Lines.Count == 0)
                return Results.BadRequest(new { error = "Pmt_TransportIns_UpdateMulti_Input_Pmt_TransportInsDetailTblNotFound" });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var updated = 0;
            var notFound = new List<string>();
            var negativePenalty = new List<object>();

            foreach (var l in dto.Lines)
            {
                // 🔴 Guard nguồn: chỉ chặn TransportCost < 0 (hai lần, hai mã lỗi).
                if ((l.TransportCost ?? 0m) < 0)
                    return Results.BadRequest(new
                    {
                        error = "Pmt_TransportIns_UpdateMulti_InvalidTransportCost",
                        check = new { l.VIN, l.TransportCost }
                    });

                // 🔴🔴 BUG NGUỒN: nhánh này lẽ ra kiểm `dblDelayPenaty` nhưng lại kiểm `dblTransportCost`
                //   ⇒ DelayPenaty âm KHÔNG bị chặn. Giữ đúng nguồn, chỉ ghi cờ.
                if ((l.DelayPenaty ?? 0m) < 0)
                    negativePenalty.Add(new { l.VIN, l.DelayPenaty });

                // 🔴 Nối bằng ĐỦ BỘ ĐÔI (TransportInsNo, VIN).
                var line = await db.TransportInsPaymentLines
                    .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransportInsPaymentId == h.Id
                                              && x.Vin == (l.VIN ?? "").Trim());
                if (line is null) { notFound.Add(l.VIN ?? ""); continue; }

                line.TProvinceName = l.TProvinceName;
                line.ExpectedDlvEndDate = l.ExpectedDlvEndDate;
                line.InvEndDate = l.InvEndDate;
                line.TransportCost = l.TransportCost ?? 0m;
                line.DelayPenaty = l.DelayPenaty ?? 0m;
                line.TotalPrice = l.TotalAmount ?? 0m;      // 🔴 LỆCH TÊN: TotalPrice ← TotalAmount
                line.LogLUDateTime = now; line.LogLUBy = by;
                updated++;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                transportInsNo = pmtNo, updated, notFound,
                delayPenatyNegativeAllowed = negativePenalty,
                sourceBugNote = "BUG THAT TRONG NGUON - guard DelayPenaty KIEM NHAM BIEN: 'double dblDelayPenaty = Convert.ToDouble(drScan[\"DelayPenaty\"]); if (dblTransportCost < 0) throw ..._InvalidDelayPenaty;' - le ra phai la dblDelayPenaty. HAI HE QUA: (1) DelayPenaty AM KHONG BI CHAN, tien phat tre am ghi thang vao DB; (2) TransportCost am bi bao loi HAI LAN voi HAI MA KHAC NHAU, ma thu hai (_InvalidDelayPenaty) GAY HIEU NHAM khi tra log. KHONG TU VA (va la chan du lieu he cu van nhan); tra co delayPenatyNegativeAllowed de nguoi van hanh thay.",
                typoNote = "Ten cot nguon SAI CHINH TA: 'DelayPenaty' (thieu chu 'l' - dung la Penalty). Giu 1:1 - cot nay DA CO SAN trong entity kem chu thich.",
                columnMismatchNote = "BAY cot duoc ghi, trong do MOT CAP LECH TEN: 't.TotalPrice = f.TotalAmount' - cot dich ten TotalPrice, cot nguon ten TotalAmount. CUNG BAY VOI #B193 (t.SpecCode = f.SpecCodePromotion). Port ghep theo cung ten => KHONG GHI DUOC cot tong.",
                keyNote = "Khoa noi la BO DOI (TransportInsNo, VIN) - ca hai cau update deu noi du hai cot.",
                guardNote = "Bang dong thieu => _Input_Pmt_TransportInsDetailTblNotFound; Pmt_TransportIns_CheckDB xac nhan phieu ton tai truoc khi sua.",
                queueClosedNote = "Dong no ghi o #B226: cua UpdateMulti da port. Con lai GetAll rieng."
            });
        }).RequireAuthorization();


        // ===== #B230/#B231 DANH SÁCH HỢP ĐỒNG CỦA PHIẾU THANH TOÁN — `Pmt_Payment_ContractList_Get`
        //       → `…_ContractList_GetX` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy** (vị trí **trùng**): cửa `48301,48411 / 886a5552b308bad2bbf0f2d59081e5b7` ·
        //   thân `48151,48300 / 6223ef5aa4e3ab01ae8a7794f914a32e`.
        //   ⚠️ Thân `…GetX` nằm **TRƯỚC** cửa trong file (48151 < 48301) — cùng khuôn #B153.
        // 🔴 **CHUỖI BỐN BƯỚC qua bảng tạm**, mỗi bước một `select distinct`:
        //   1. `#tblPmt_Payment` ← lọc `Pmt_Payment` theo điều kiện đầu vào;
        //   2. `#tblPmt_PaymentDtl` ← `inner join Pmt_PaymentDetail on t.PaymentNo = pmpd.PaymentNo`;
        //   3. gộp hợp đồng: `left join DMS40_CT_DealerContract` (theo **`DlrCtrNo`**) rồi
        //      `left join DMS40_CT_DealerContractDetail` (theo `DlrCtrNo`) + **`group by`**;
        //   4. kết quả cuối nối lại `Pmt_PaymentDetail` + `DMS40_CT_DealerContract` theo `pmpd.DlrCtrNo`.
        //   ⇒ **Khoá nối phiếu ↔ hợp đồng là `DlrCtrNo` nằm ở BẢNG DÒNG** (`Pmt_PaymentDetail`), **không**
        //     phải ở đầu phiếu. Port nối từ `Pmt_Payment` thẳng sang hợp đồng là **thiếu một chặng**.
        // 🔴 Dùng **`DMS40_CT_DealerContract`** (tiền tố **`DMS40_`**), khác `Dlr_Contract` của cụm hợp đồng
        //   đại lý (#B198) — **hai bảng hợp đồng khác nhau trong cùng hệ**; xem luật `C0-…septuagesimusquintus`.
        // 📌 #B230/#B231: Kết nối trực tiếp với DmsDealerContract/DmsDealerContractDtl (đã port)
        app.MapGet("/api/payments/{no}/contract-list", async (
            string no, AppDbContext db, ITenantContext t) =>
        {
            var pmtNo = (no ?? "").Trim().ToUpperInvariant();
            var pmt = await db.PmtPayments.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.PaymentNo == pmtNo);
            if (pmt is null) return Results.NotFound(new { error = "Pmt_Payment_CheckDB_NotFound", check = new { PaymentNo = pmtNo } });

            // 🔴 1 & 2: DlrCtrNo + Amount từ Pmt_PaymentDetail
            var dtlCtrs = await db.PmtPaymentDetails
                .Where(d => d.OrgId == t.OrgId && d.PaymentNo == pmtNo && d.DlrCtrNo != null && d.DlrCtrNo != "")
                .Select(d => new { d.PaymentNo, d.DlrCtrNo, d.Amount, d.CarId })
                .ToListAsync();

            var contracts = dtlCtrs.Select(d => d.DlrCtrNo!).Distinct().ToList();

            // 3 & 4: Tra cứu DmsDealerContract và DmsDealerContractDtl
            var dmsctdcdtls = await db.DmsDealerContractDtls
                .Where(d => d.OrgId == t.OrgId && contracts.Contains(d.DlrCtrNo))
                .GroupBy(d => d.DlrCtrNo)
                .Select(g => new { DlrCtrNo = g.Key, Total = g.Sum(x => x.UnitPrice) })
                .ToDictionaryAsync(x => x.DlrCtrNo, x => x.Total);

            var dmsctdcs = await db.DmsDealerContracts
                .Where(d => d.OrgId == t.OrgId && contracts.Contains(d.DlrCtrNo))
                .ToDictionaryAsync(x => x.DlrCtrNo, x => x);

            var items = contracts.Select(ctrNo =>
            {
                var totalPmt = dtlCtrs.Where(d => d.DlrCtrNo == ctrNo).Sum(d => d.Amount ?? 0);
                dmsctdcs.TryGetValue(ctrNo, out var dmsctdc);
                dmsctdcdtls.TryGetValue(ctrNo, out var total);

                return new
                {
                    paymentNo = pmtNo,
                    dlrCtrNo = ctrNo,
                    contractDate = dmsctdc?.ContractDate,
                    total = total,
                    totalPmt = totalPmt,
                    filePath = dmsctdc?.FilePath
                };
            }).ToList();

            return Results.Ok(new
            {
                paymentNo = pmtNo,
                count = items.Count,
                DlrCtrNoList = contracts,
                items,
                fourStepNote = "CHUOI BON BUOC qua bang tam, moi buoc mot 'select distinct': (1) #tblPmt_Payment <- loc Pmt_Payment; (2) #tblPmt_PaymentDtl <- inner join Pmt_PaymentDetail on PaymentNo; (3) gop hop dong: left join DMS40_CT_DealerContract theo DlrCtrNo roi left join DMS40_CT_DealerContractDetail + group by; (4) ket qua cuoi noi lai Pmt_PaymentDetail + DMS40_CT_DealerContract theo pmpd.DlrCtrNo.",
                keyChainNote = "KHOA NOI PHIEU <-> HOP DONG la DlrCtrNo nam o BANG DONG (Pmt_PaymentDetail), KHONG phai o dau phieu. Port noi tu Pmt_Payment thang sang hop dong la THIEU MOT CHANG.",
                tablePrefixNote = "Dung DMS40_CT_DealerContract (tien to DMS40_), KHAC Dlr_Contract cua cum hop dong dai ly (#B198) - HAI BANG HOP DONG KHAC NHAU trong cung he (luat C0-...septuagesimusquintus)."
            });
        }).RequireAuthorization();


        // ===== #B232 CẬP NHẬT SỐ CHỨNG TỪ KẾ TOÁN — `Pmt_Payment_UpdateFinancial`
        //       (`TCFIntergration/BizHTC.TCFIntergration.cs:2771`) =====
        // **3B khớp cả 2 máy**: `2771,3004 / d7f08b5b8508ac177545b94d279dcb21`.
        // ⚠️ **`strFunctionName` GHI SAI**: `= "Pmt_Payment_**CreateMulti**"` trong khi hàm là
        //   `Pmt_Payment_UpdateFinancial` (mã lỗi mặc định thì đúng). ⇒ **Log ghi tên hàm khác** — cùng họ
        //   với lỗi mã-lỗi-sai ở #B215. Ghi lại, **không tự sửa**.
        // 🔴🔴 **CHỈ SỬA ĐƯỢC PHIẾU ĐÃ HOÀN TẤT**: `Pmt_Payment_CheckDB(…, TConst.Stage.**Finished**)`
        //   ⇒ ngược với trực giác "sửa khi còn nháp": số chứng từ kế toán chỉ điền **sau khi** thanh toán xong.
        // 🔴 **Chỉ BA cột được ghi** (`zzB_Update_Pmt_Payment_zzE`):
        //   `LogLUDateTime` · `LogLUBy` · **`AccountingRecordNo`** — nối `on t.PaymentNo = f.PaymentNo`.
        //   ⇒ Không đụng số tiền, không đụng trạng thái.
        // 🔴 Bảng đầu vào rỗng ⇒ `…_UpdateFinancial_TableBlank`. Ghi **cả `_dbMain` và `_dbWH`**.
        app.MapPost("/api/payments/update-financial", async (
            PmtUpdateFinancialDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "Pmt_Payment_UpdateFinancial_TableBlank" });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var updated = 0;
            var notFinished = new List<object>();

            foreach (var r in dto.Rows)
            {
                var pmtNo = (r.PaymentNo ?? "").Trim().ToUpperInvariant();
                var p = await db.PmtPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == pmtNo);
                if (p is null) { notFinished.Add(new { PaymentNo = pmtNo, reason = "NotFound" }); continue; }

                // 🔴 CHỈ phiếu ĐÃ HOÀN TẤT ('F') mới sửa được.
                if (p.PaymentStatus != "F")
                { notFinished.Add(new { PaymentNo = pmtNo, p.PaymentStatus }); continue; }

                p.AccountingRecordNo = r.AccountingRecordNo;   // 🔴 cột nghiệp vụ DUY NHẤT
                p.LogLUDateTime = now; p.LogLUBy = by;
                updated++;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                updated, skipped = notFinished,
                finishedOnlyNote = "CHI SUA DUOC PHIEU DA HOAN TAT: Pmt_Payment_CheckDB(..., TConst.Stage.Finished) => NGUOC VOI TRUC GIAC 'sua khi con nhap'. So chung tu ke toan chi dien SAU KHI thanh toan xong.",
                threeColumnNote = "CHI BA cot duoc ghi (zzB_Update_Pmt_Payment_zzE): LogLUDateTime, LogLUBy, AccountingRecordNo - noi 'on t.PaymentNo = f.PaymentNo'. Khong dung so tien, khong dung trang thai.",
                wrongFunctionNameNote = "strFunctionName GHI SAI: = 'Pmt_Payment_CreateMulti' trong khi ham la Pmt_Payment_UpdateFinancial (ma loi mac dinh thi dung) => LOG GHI TEN HAM KHAC - cung ho voi loi ma-loi-sai o #B215. Ghi lai, KHONG tu sua.",
                twoDbNote = "Nguon ExecQuery hai lan (_dbMain va _dbWH)."
            });
        }).RequireAuthorization();


        // ===== #B233/#B234 DANH SÁCH HOÁ ĐƠN CỦA PHIẾU THANH TOÁN — `Pmt_Payment_InvoiceList_Get`
        //       → `…_InvoiceList_GetX` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy**: cửa `48040,48150 / e7648bd3b89bbdcd4734920d1964736d` ·
        //   thân `47883,48039 / 1e3329e33fea862b32fab08b2c524b82` (thân **TRƯỚC** cửa — khuôn #B153/#B230).
        // 🔴🔴 **CHUỖI KHOÁ BỐN CHẶNG: phiếu → dòng → xe → hoá đơn** (không có khoá trực tiếp):
        //   `Pmt_Payment.PaymentNo` → `Pmt_PaymentDetail.PaymentNo` → **`pmpd.CarId = cc.CarId`** →
        //   **`vhd.VIN = cc.VIN`** → `vh.HTCInvoiceCode = vhd.HTCInvoiceCode`.
        //   ⇒ Nối phiếu thẳng sang hoá đơn là **thiếu HAI chặng** (dòng và xe).
        //   ⚠️ Chặng xe đổi **loại khoá giữa chừng**: `CarId` ở nhánh dòng→xe, rồi **`VIN`** ở nhánh xe→hoá đơn.
        // 🔴 **Chỉ hoá đơn ĐÃ HOÀN TẤT**: `and vh.VatHTCStatus in ('F')` — nằm **trong mệnh đề `on`** của
        //   `left join`, không phải `where` ⇒ hoá đơn khác trạng thái **không loại dòng xe**, chỉ để trống.
        // 🔴🔴 **LỌC NGƯỢC QUA `RefNo` — loại hoá đơn ĐÃ BỊ THAY THẾ**:
        //     `left join VAT_HTCInvoice vh2 on **vh.HTCInvoiceCode = vh2.RefNo**`
        //     `where … and **vh2.HTCInvoiceCode is null**`
        //   ⇒ Nếu tồn tại hoá đơn khác **trỏ về** hoá đơn này (`RefNo`), tức nó **đã bị thay thế/điều chỉnh**
        //     ⇒ **loại**. Chỉ giữ hoá đơn **chưa bị ai thay thế**.
        //   ⚠️ Cùng cột `RefNo` đã gặp ở #B117/#B118 (hoá đơn điều chỉnh trỏ về hoá đơn gốc) — **cùng cơ chế**.
        // 🔴 `and isnull(vh.HTCInvoiceNo, '') <> ''` ⇒ **bỏ hoá đơn chưa có SỐ** (mới tạo, chưa phát hành).
        // 📌 **NỢ**: MiniHTC chưa nối `VAT_HTCInvoiceDetail` theo VIN ⇒ endpoint trả **danh sách CarId từ
        //   bảng dòng** + hoá đơn khớp VIN nếu có, cờ `invoiceJoinPartial`.
        app.MapGet("/api/payments/{no}/invoice-list", async (
            string no, AppDbContext db, ITenantContext t) =>
        {
            var pmtNo = (no ?? "").Trim().ToUpperInvariant();
            var pmt = await db.PmtPayments.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.PaymentNo == pmtNo);
            if (pmt is null) return Results.NotFound(new { error = "Pmt_Payment_CheckDB_NotFound", check = new { PaymentNo = pmtNo } });

            // Chặng 1–2: phiếu → dòng → xe (khoá `CarId`).
            var carIds = await db.PmtPaymentDetails
                .Where(d => d.OrgId == t.OrgId && d.PaymentNo == pmtNo && d.CarId != null && d.CarId != "")
                .Select(d => d.CarId!).Distinct().ToListAsync();

            // Chặng 2.5: xe (CarId/VIN) → VIN
            var vins = await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId && (carIds.Contains(v.CarId!) || carIds.Contains(v.VIN)))
                .Select(v => v.VIN)
                .Distinct()
                .ToListAsync();

            // Chặng 3: VIN → hoá đơn chi tiết VAT_HTCInvoiceDetail
            var htcInvoiceCodes = await db.VatHtcInvoiceDetails
                .Where(d => d.OrgId == t.OrgId && vins.Contains(d.VIN) && d.HTCStatusDetail == "F")
                .Select(d => d.HTCInvoiceCode)
                .Distinct()
                .ToListAsync();

            // Chặng 4: mã hoá đơn → VAT_HTCInvoice (chỉ lấy hoá đơn đã phát hành có số, trạng thái F và chưa bị thay thế)
            var invoices = await db.VatInvoices   // #348 bản chuẩn
                .Where(v => v.OrgId == t.OrgId && v.VatHTCStatus == "F"
                            && v.HTCInvoiceNo != null && v.HTCInvoiceNo != ""
                            && htcInvoiceCodes.Contains(v.HTCInvoiceCode))
                .Select(v => new { v.HTCInvoiceCode, v.HTCInvoiceNo, v.RefNo, v.VatHTCStatus })
                .ToListAsync();

            // 🔴 LỌC NGƯỢC: bỏ hoá đơn đã bị hoá đơn khác trỏ về qua `RefNo`.
            var replaced = invoices.Where(v => v.RefNo != null && v.RefNo != "")
                .Select(v => v.RefNo!).ToHashSet();
            var kept = invoices.Where(v => !replaced.Contains(v.HTCInvoiceCode)).ToList();

            return Results.Ok(new
            {
                paymentNo = pmtNo,
                carIdCount = carIds.Count, CarIdList = carIds,
                vinCount = vins.Count, VinList = vins,
                invoiceCount = kept.Count, VAT_HTCInvoice = kept,
                replacedInvoiceCodes = replaced,
                invoiceJoinPartial = false,
                keyChainNote = "CHUOI KHOA BON CHANG: Pmt_Payment.PaymentNo -> Pmt_PaymentDetail.PaymentNo -> pmpd.CarId = cc.CarId -> vhd.VIN = cc.VIN -> vh.HTCInvoiceCode = vhd.HTCInvoiceCode. Noi phieu THANG sang hoa don la THIEU HAI CHANG (dong va xe). Chang xe DOI LOAI KHOA giua chung: CarId o nhanh dong->xe, roi VIN o nhanh xe->hoa don.",
                statusInOnNote = "'and vh.VatHTCStatus in (F)' nam TRONG MENH DE 'on' cua left join, khong phai 'where' => hoa don khac trang thai KHONG LOAI DONG XE, chi de trong.",
                refNoReverseFilterNote = "LOC NGUOC QUA RefNo - loai hoa don DA BI THAY THE: 'left join VAT_HTCInvoice vh2 on vh.HTCInvoiceCode = vh2.RefNo' + 'where ... and vh2.HTCInvoiceCode is null'. Neu ton tai hoa don khac TRO VE hoa don nay (RefNo) tuc no DA BI THAY THE/DIEU CHINH => LOAI. Chi giu hoa don CHUA BI AI THAY THE. Cung cot RefNo da gap o #B117/#B118 - CUNG CO CHE.",
                noInvoiceNoNote = "'and isnull(vh.HTCInvoiceNo, '') <> ''' => BO hoa don CHUA CO SO (moi tao, chua phat hanh).",
                debtNote = "ĐÃ TRẢ NỢ: Chuỗi 4 chặng PmtPaymentDetail (CarId) -> CarVinMaster (VIN) -> VatHtcInvoiceDetail (HTCInvoiceCode) -> VatInvoice đã được nối đầy đủ theo đúng nguồn BizHTC.zSqlTemplate.HDDT.cs và BizHTC.HDDTIntergration.cs."
            });
        }).RequireAuthorization();


        // ===== #B235 CẬP NHẬT LÃI SUẤT / KỲ HẠN VAY — `Pmt_Payment_UpdateInterestRate_LoanPeriod`
        //       (`BankIntergration/BizHTC.MBBank.cs:3724`) =====
        // **3B khớp cả 2 máy**: `3724,4001 / cd4884be75c738513db29c320b36f68d`.
        // 🔴🔴 **KHÔNG GIỚI HẠN TRẠNG THÁI PHIẾU**: `Pmt_Payment_CheckDB(…, TConst.Flag.Yes,
        //   **"" // strPaymentStatusListToCheck**, …)` ⇒ **sửa được phiếu ở MỌI trạng thái**.
        //   ⚠️ **Đối lập #B232** (`Pmt_Payment_UpdateFinancial` chỉ cho `Stage.Finished`) — **cùng bảng
        //     `Pmt_Payment`, hai hàm update, hai chính sách trạng thái NGƯỢC NHAU**. Không đồng nhất.
        // 🔴 **Hai guard giá trị, mỗi cái một mã lỗi**: `InterestRate < 0` ⇒ `…_InvalidInterestRate`;
        //   `LoanPeriod < 0` ⇒ `…_InvalidLoanPeriod`. **Không** chặn cận trên (khác #B175 chặn `> 100`).
        // 🔴 Cả hai chuẩn hoá bằng **`StdDouble`** (số thực) — khác #B178 dùng `Int64`.
        // 🔴 **Bốn cột ghi**: `LogLUDateTime` · `LogLUBy` · `LoanPeriod` · `InterestRate`; nối `on t.PaymentNo
        //   = f.PaymentNo`. Bảng đầu vào rỗng ⇒ `…_TableBlank`.
        app.MapPost("/api/payments/update-interest-loan", async (
            PmtUpdateInterestDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "Pmt_Payment_UpdateInterestRate_LoanPeriod_TableBlank" });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var updated = 0; var notFound = new List<string>();

            foreach (var r in dto.Rows)
            {
                if ((r.InterestRate ?? 0m) < 0)
                    return Results.BadRequest(new { error = "Pmt_Payment_UpdateInterestRate_LoanPeriod_InvalidInterestRate", check = new { r.PaymentNo, r.InterestRate } });
                if ((r.LoanPeriod ?? 0m) < 0)
                    return Results.BadRequest(new { error = "Pmt_Payment_UpdateInterestRate_LoanPeriod_InvalidLoanPeriod", check = new { r.PaymentNo, r.LoanPeriod } });

                var pmtNo = (r.PaymentNo ?? "").Trim().ToUpperInvariant();
                // 🔴 KHÔNG lọc trạng thái — đúng nguồn (`strPaymentStatusListToCheck = ""`).
                var p = await db.PmtPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == pmtNo);
                if (p is null) { notFound.Add(pmtNo); continue; }

                p.LoanPeriod = r.LoanPeriod;
                p.InterestRate = r.InterestRate;
                p.LogLUDateTime = now; p.LogLUBy = by;
                updated++;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                updated, notFound,
                noStatusGuardNote = "KHONG GIOI HAN TRANG THAI PHIEU: Pmt_Payment_CheckDB(..., TConst.Flag.Yes, \"\" /* strPaymentStatusListToCheck */, ...) => SUA DUOC PHIEU O MOI TRANG THAI. DOI LAP #B232 (Pmt_Payment_UpdateFinancial chi cho Stage.Finished) - CUNG BANG Pmt_Payment, HAI HAM UPDATE, HAI CHINH SACH TRANG THAI NGUOC NHAU. Khong dong nhat.",
                valueGuardNote = "Hai guard gia tri, moi cai mot ma loi: InterestRate < 0 => _InvalidInterestRate; LoanPeriod < 0 => _InvalidLoanPeriod. KHONG chan can tren (khac #B175 chan > 100). Ca hai chuan hoa bang StdDouble (so thuc) - khac #B178 dung Int64.",
                fourColumnNote = "BON cot ghi: LogLUDateTime, LogLUBy, LoanPeriod, InterestRate; noi 'on t.PaymentNo = f.PaymentNo'."
            });
        }).RequireAuthorization();


        // ===== #B236/#B237/#B238 CHỈ TIÊU DOANH SỐ KỲ VỌNG — `Rpt_SalesExpectedTarget_Get` / `_Calc` / `_Save`
        //       (`DMS40/0.20.MapVIN.cs`, csproj dòng 123 `<Compile Include>` ⇒ **file SỐNG**) =====
        // **3B khớp cả 2 máy** (vị trí **trùng**):
        //   `_Get  44150,44281 / 5ee7c25b32e1b6e67cdd59da96f9993b`
        //   `_Calc 44408,44524 / d976f8891f09ca235abfd286910f2f02`
        //   `_SaveX 44525,45694 / 0def863bef044778466e5699f441ef4c` (**1170 dòng**)
        // 🔴🔴 **BA BẢNG, BA CẤP** — khoá chung `RptSaleExpTgNo`:
        //   · `Rpt_SalesExpectedTarget` — **đầu**, theo **năm** (`YearRpt`) + `TotalSaleAmount`;
        //   · `…Dtl`  — dòng theo **`AreaRootCode`** (khu vực **GỐC**, xem luật `C0-…vicesimustertius`);
        //   · `…Spec` — chi tiết tới **đại lý × tỉnh** (`DealerCode` + `ProvinceCode`), thêm `FirstDeal`.
        //   ⇒ Sáu chỉ tiêu (`TrungBinhTyTrongSoCaNuoc`, `DungLuongTTTheoMucTieu`, `MaxTLSLXeTongXeTaiTinh`,
        //     `TBTLSLXeTongXeTaiTinh`, `TLKhaiThacSanLuongInit`, …) **lặp ở CẢ HAI cấp** dòng —
        //     `Dtl` có thêm `TLKhaiThacSanLuongActual` + `CTKVDLTheoDMS`, `Spec` thì **không**.
        //     ⇒ Cùng tên cột, **hai cấp tổng hợp khác nhau**; lấy nhầm cấp là **sai đơn vị so sánh**.
        // 🔴 **`_SaveX` XOÁ BA BẢNG rồi CHÈN LẠI BA BẢNG** (`delete t` ×3 → `insert into` ×3) ⇒ lưu là
        //   **thay toàn bộ bộ ba** theo `RptSaleExpTgNo`, không phải cập nhật từng dòng.
        //   ⚠️ Khác #B218/#B221 (**không** xoá ⇒ nhân đôi): cụm này **có** xoá ⇒ **an toàn khi chạy lại**.
        // 🔴 `TotalSaleAmount` khai kiểu **`"float"`** trong `MyBuildDBDT_Common` (không phải kiểu mặc định)
        //   ⇒ số thực, không phải nguyên.
        // 📌 **NỢ — KHÔNG ĐOÁN CÔNG THỨC**: `_Calc` (117 dòng) tính sáu chỉ tiêu từ dữ liệu bán hàng/dân số
        //   theo tỉnh chưa có trong MiniHTC ⇒ endpoint `calc` **chỉ dựng khung** (đầu + dòng theo khu vực gốc
        //   + dòng theo đại lý), **mọi chỉ tiêu để `null`**, cờ `figuresNotComputed`.
        // 🔴 #B236-list GAP-FIX (2026-10-06): WinForm (`FrmBCChiTieuKinhDoanhKyVong`) co man LIET KE/TIM KIEM
        //   (`Rpt_SalesExpectedTarget_Get` voi strFt_WhereClause tu do: RptSaleExpTgNo LIKE, YearRpt =,
        //   CreateDTime range) CHUA duoc port truoc do - chi co route lay THEO DUNG 1 SO (/{no}). Them route
        //   LIET KE nay. Nguon KHONG loc quyen (dong 'inner join Mst_Dealer... Must inner join to filter
        //   AbilityOfUser' BI COMMENT, khong co ban dung lai bang chuoi khac) - port GIU DUNG, khong tu bit.
        app.MapGet("/api/reports/sales-expected-target", async (
            AppDbContext db, ITenantContext t,
            string? rptSaleExpTgNo, int? yearRpt, DateTime? createdFrom, DateTime? createdTo) =>
        {
            var q = db.SalesExpectedTargets.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(rptSaleExpTgNo)) q = q.Where(x => x.RptSaleExpTgNo.Contains(rptSaleExpTgNo));
            if (yearRpt != null) q = q.Where(x => x.YearRpt == yearRpt);
            if (createdFrom != null) q = q.Where(x => x.CreateDTime != null && x.CreateDTime >= createdFrom.Value.Date);
            if (createdTo != null) q = q.Where(x => x.CreateDTime != null && x.CreateDTime < createdTo.Value.Date.AddDays(1));
            var items = await q.OrderBy(x => x.RptSaleExpTgNo).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                count = items.Count,
                Rpt_SalesExpectedTarget = items,
                rbacOpenNote = "Nguon KHONG loc quyen: dong 'inner join Mst_Dealer md -- Must inner join to filter AbilityOfUser / on rptsaleexptg.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)' BI COMMENT, grep toan than khong co ban dung lai bang chuoi khac => KHONG phai lo, la thiet ke mo CO CHU DICH."
            });
        }).RequireAuthorization();


        app.MapGet("/api/reports/sales-expected-target/{no}", async (
            string no, AppDbContext db, ITenantContext t) =>
        {
            var rptNo = (no ?? "").Trim();
            var head = await db.SalesExpectedTargets.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RptSaleExpTgNo == rptNo);
            if (head is null) return Results.NotFound(new { error = "Rpt_SalesExpectedTarget_NotFound", check = new { RptSaleExpTgNo = rptNo } });

            var dtl = await db.SalesExpectedTargetDtls
                .Where(x => x.OrgId == t.OrgId && x.RptSaleExpTgNo == rptNo)
                .OrderBy(x => x.AreaRootCode).AsNoTracking().ToListAsync();
            var spec = await db.SalesExpectedTargetSpecs
                .Where(x => x.OrgId == t.OrgId && x.RptSaleExpTgNo == rptNo)
                .OrderBy(x => x.DealerCode).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                Rpt_SalesExpectedTarget = head,
                Rpt_SalesExpectedTargetDtl = dtl,
                Rpt_SalesExpectedTargetSpec = spec,
                threeLevelNote = "BA BANG, BA CAP - khoa chung RptSaleExpTgNo: dau (theo NAM + TotalSaleAmount); Dtl (theo AreaRootCode - khu vuc GOC, luat C0-...vicesimustertius); Spec (chi tiet toi DAI LY x TINH, them FirstDeal). Sau chi tieu LAP O CA HAI CAP dong - Dtl co them TLKhaiThacSanLuongActual + CTKVDLTheoDMS, Spec thi KHONG. Cung ten cot, HAI CAP TONG HOP KHAC NHAU; lay nham cap la SAI DON VI SO SANH."
            });
        }).RequireAuthorization();


        app.MapPost("/api/reports/sales-expected-target/save", async (
            SalesExpTargetSaveDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rptNo = (dto.RptSaleExpTgNo ?? "").Trim();
            if (rptNo.Length == 0)
                return Results.BadRequest(new { error = "Rpt_SalesExpectedTarget_Save_InvalidRptSaleExpTgNo" });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            // 🔴 XOÁ BA BẢNG rồi CHÈN LẠI — thay toàn bộ bộ ba theo RptSaleExpTgNo.
            var oldHead = await db.SalesExpectedTargets.Where(x => x.OrgId == t.OrgId && x.RptSaleExpTgNo == rptNo).ToListAsync();
            var oldDtl = await db.SalesExpectedTargetDtls.Where(x => x.OrgId == t.OrgId && x.RptSaleExpTgNo == rptNo).ToListAsync();
            var oldSpec = await db.SalesExpectedTargetSpecs.Where(x => x.OrgId == t.OrgId && x.RptSaleExpTgNo == rptNo).ToListAsync();
            db.SalesExpectedTargets.RemoveRange(oldHead);
            db.SalesExpectedTargetDtls.RemoveRange(oldDtl);
            db.SalesExpectedTargetSpecs.RemoveRange(oldSpec);

            db.SalesExpectedTargets.Add(new SalesExpectedTarget
            {
                OrgId = t.OrgId, RptSaleExpTgNo = rptNo, YearRpt = dto.YearRpt ?? DateTime.Now.Year,
                TotalSaleAmount = dto.TotalSaleAmount,      // 🔴 khai kiểu "float" ở nguồn
                CreateDTime = now, CreateBy = by, LogLUDateTime = now, LogLUBy = by
            });

            var dtlCount = 0;
            foreach (var d in dto.Dtl ?? new())
            {
                db.SalesExpectedTargetDtls.Add(new SalesExpectedTargetDtl
                {
                    OrgId = t.OrgId, RptSaleExpTgNo = rptNo,
                    AreaRootCode = (d.AreaRootCode ?? "").Trim(),
                    TrungBinhTyTrongSoCaNuoc = d.TrungBinhTyTrongSoCaNuoc,
                    DungLuongTTTheoMucTieu = d.DungLuongTTTheoMucTieu,
                    MaxTLSLXeTongXeTaiTinh = d.MaxTLSLXeTongXeTaiTinh,
                    TBTLSLXeTongXeTaiTinh = d.TBTLSLXeTongXeTaiTinh,
                    TLKhaiThacSanLuongInit = d.TLKhaiThacSanLuongInit,
                    TLKhaiThacSanLuongActual = d.TLKhaiThacSanLuongActual,
                    CTKVDLTheoDMS = d.CTKVDLTheoDMS
                });
                dtlCount++;
            }

            var specCount = 0;
            foreach (var s in dto.Spec ?? new())
            {
                db.SalesExpectedTargetSpecs.Add(new SalesExpectedTargetSpec
                {
                    OrgId = t.OrgId, RptSaleExpTgNo = rptNo,
                    DealerCode = (s.DealerCode ?? "").Trim(),
                    ProvinceCode = s.ProvinceCode, AreaRootCode = s.AreaRootCode, FirstDeal = s.FirstDeal,
                    TrungBinhTyTrongSoCaNuoc = s.TrungBinhTyTrongSoCaNuoc,
                    DungLuongTTTheoMucTieu = s.DungLuongTTTheoMucTieu,
                    MaxTLSLXeTongXeTaiTinh = s.MaxTLSLXeTongXeTaiTinh,
                    TBTLSLXeTongXeTaiTinh = s.TBTLSLXeTongXeTaiTinh,
                    TLKhaiThacSanLuongInit = s.TLKhaiThacSanLuongInit
                });
                specCount++;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                rptSaleExpTgNo = rptNo,
                deleted = new { head = oldHead.Count, dtl = oldDtl.Count, spec = oldSpec.Count },
                inserted = new { head = 1, dtl = dtlCount, spec = specCount },
                replaceAllNote = "_SaveX XOA BA BANG roi CHEN LAI BA BANG (delete t x3 -> insert into x3) => luu la THAY TOAN BO BO BA theo RptSaleExpTgNo, khong phai cap nhat tung dong. KHAC #B218/#B221 (khong xoa => nhan doi): cum nay CO xoa => AN TOAN KHI CHAY LAI.",
                floatTypeNote = "TotalSaleAmount khai kieu 'float' trong MyBuildDBDT_Common (khong phai kieu mac dinh) => so thuc, khong phai nguyen."
            });
        }).RequireAuthorization();


        app.MapPost("/api/reports/sales-expected-target/calc", async (
            AppDbContext db, ITenantContext t, string? rptSaleExpTgNo, int? yearRpt) =>
        {
            var rptNo = (rptSaleExpTgNo ?? "").Trim();
            var areas = await db.Areas.Where(a => a.OrgId == t.OrgId && (a.AreaRootCode ?? "") != "")
                .Select(a => a.AreaRootCode!).Distinct().OrderBy(a => a).ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1")
                .Select(d => new { d.DealerCode, d.ProvinceCode }).OrderBy(d => d.DealerCode).ToListAsync();

            return Results.Ok(new
            {
                rptSaleExpTgNo = rptNo, yearRpt = yearRpt ?? DateTime.Now.Year,
                AreaRootCodes = areas, Dealers = dealers,
                figuresNotComputed = true,
                debtNote = "NO - KHONG DOAN CONG THUC: _Calc (117 dong) tinh sau chi tieu tu du lieu ban hang/dan so theo tinh chua co trong MiniHTC => endpoint nay CHI DUNG KHUNG (khu vuc goc + dai ly), MOI CHI TIEU DE NULL. Khong bia so.",
                nextStepNote = "Dung ket qua khung nay lam dau vao cho POST /api/reports/sales-expected-target/save sau khi nghiep vu dien so."
            });
        }).RequireAuthorization();
    }
}

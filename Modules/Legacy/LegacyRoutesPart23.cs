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
    internal static void MapLegacyPart23(this WebApplication app)
    {

        // ===== 🔴 #279 BÁO CÁO SSI (Sales Satisfaction Index) — `RptSSI_ICIC_New2011119` =====
        // Chuỗi gọi 3 tầng: WS iCIC `Sales_ReportSSI_New20180622` (`ERP.ICIC/BizSalesSv.DlsDeal.cs:4681`, hệ CHỈ
        //   CÓ TRÊN LAPTOP) → proxy sang `WSHTC64.RptSSI_ICIC` → biz thật `BizHTC.DealerSales.cs:6504` (cây
        //   `ERP.V15.DataWH.Release.2025`, file này KHỚP 2 máy — xem bảng đo toàn cây #273).
        //
        // ⚠️ TRACE TWIN — chú thích `// Used` ĐÁNH LỪA: cả `Sales_ReportSSI` lẫn `Sales_ReportSSI_New20180622`
        //   đều được tác giả ghi `// Used`, nhưng WS chỉ gọi bản `_New20180622` ⇒ bản kia CHẾT. Chú thích của
        //   người viết KHÔNG thay được việc trace lời gọi.
        // ⚠️ Bản biz thật cũng có nhiều bản trong `TERP.BizHTC/Backup/` và `Delete.BizHTC.*` — sweep .csproj cho
        //   thấy **106 file CHẾT** trong TERP.BizHTC (cả thư mục `Backup/` không được biên dịch).
        //
        // 🔴 CÔNG THỨC `Mytotal` = SỐ CÂU ĐÃ TRẢ LỜI, đếm trên **Survey1..Survey29**:
        //   `case when (Survey{i} is null or Survey{i} = '' or Survey{i} = 0) then 0 else 1 end` rồi CỘNG lại.
        //   ⇒ trả lời **"0" cũng bị coi là CHƯA trả lời** (nguồn so cột text với số 0 — ép kiểu ngầm).
        //
        // 🔴 BỘ LỌC `StatusAnswer` (`TConst.SurveyStage`) — và **hai nhánh CHỒNG NHAU**:
        //   `ALLANSWERED` ⇒ `Mytotal >= 12` · `ANSWERED` ⇒ `Mytotal >= 0 and < 12` · `NOANSWER` ⇒ `Mytotal = 0`
        //   ⚠️ `Mytotal = 0` **thoả CẢ `ANSWERED` LẪN `NOANSWER`** (vì `>= 0`). Giữ nguyên hành vi nguồn.
        //   ⚠️ Tên hằng `ALLANSWERED` ĐÁNH LỪA: ngưỡng là **12**, không phải 29 — "trả lời hết" ở đây nghĩa là
        //      **từ 12 câu trở lên**. Đọc tên hằng mà không tra ngưỡng là port sai.
        //
        // 🔴 HAI ĐIỀU KIỆN LỌC GIAO DỊCH:
        //   `and dd.DealerCodeBuyer is null` — **KHÔNG tính giao dịch bán ngang** (đại lý bán cho đại lý), nguồn
        //     ghi chú `-- Không tính giao dịch bán ngang 20170703`.
        //   `and dd.FlagInitDeal = '0'` — loại giao dịch khởi tạo.
        // ⚠️ Dòng `-- and dd.CtmCareFlag = '1'` **ĐÃ BỊ COMMENT** kèm ghi chú *"Báo cáo SSI: Hiện nay dữ liệu chỉ
        //   hiển thị các kiểm chứng trạng thái A"* ⇒ **KHÔNG lọc theo cờ kiểm chứng**. Port theo dòng ĐANG CHẠY.
        app.MapGet("/api/report/ssi", async (AppDbContext db, ITenantContext t,
            string? dealer, DateTime? deliveryFrom, DateTime? deliveryTo,
            DateTime? ctmCareFrom, DateTime? ctmCareTo, string? statusAnswer) =>
        {
            var stage = (statusAnswer ?? "").Trim().ToUpperInvariant();
            if (stage.Length > 0 && stage is not ("ALLANSWERED" or "ANSWERED" or "NOANSWER"))
                return Results.BadRequest(new { error = "StatusAnswer phải là ALLANSWERED | ANSWERED | NOANSWER." });

            var deals = db.DealerDeals.Where(d => d.OrgId == t.OrgId
                // Không tính giao dịch BÁN NGANG (đại lý bán cho đại lý) — nguồn: 20170703.
                && (d.DealerCodeBuyer == null || d.DealerCodeBuyer == "")
                // Loại giao dịch khởi tạo.
                && (d.FlagInitDeal == null || d.FlagInitDeal == "0"));
            if (!string.IsNullOrWhiteSpace(dealer)) deals = deals.Where(d => d.DealerCode == dealer!.Trim().ToUpperInvariant());
            if (ctmCareFrom.HasValue) deals = deals.Where(d => d.CtmCareUpdDate != null && d.CtmCareUpdDate >= ctmCareFrom.Value);
            if (ctmCareTo.HasValue) deals = deals.Where(d => d.CtmCareUpdDate != null && d.CtmCareUpdDate <= ctmCareTo.Value);
            var dealList = await deals.AsNoTracking().ToListAsync();
            var dealIds = dealList.Select(d => d.Id).ToList();

            var lines = await db.DealerDealDetails
                .Where(x => x.OrgId == t.OrgId && dealIds.Contains(x.DealId)
                            && (deliveryFrom == null || (x.DeliveryDate != null && x.DeliveryDate >= deliveryFrom))
                            && (deliveryTo == null || (x.DeliveryDate != null && x.DeliveryDate <= deliveryTo)))
                .AsNoTracking().ToListAsync();

            var vins = lines.Select(l => l.CarId).Distinct().ToList();
            var surveys = await db.DlsVinSurveys.Where(s => s.OrgId == t.OrgId && vins.Contains(s.VIN)).AsNoTracking().ToListAsync();

            // Đúng công thức nguồn: rỗng/null/"0" ⇒ CHƯA trả lời.
            static int Answered(string? v) => string.IsNullOrWhiteSpace(v) || v.Trim() == "0" ? 0 : 1;
            int MyTotal(DlsVinSurvey s) =>
                Answered(s.Survey1) +        Answered(s.Survey2) +        Answered(s.Survey3) +        Answered(s.Survey4) +        Answered(s.Survey5) +        Answered(s.Survey6) +        Answered(s.Survey7) +        Answered(s.Survey8) +        Answered(s.Survey9) +        Answered(s.Survey10) +        Answered(s.Survey11) +        Answered(s.Survey12) +        Answered(s.Survey13) +        Answered(s.Survey14) +        Answered(s.Survey15) +        Answered(s.Survey16) +        Answered(s.Survey17) +        Answered(s.Survey18) +        Answered(s.Survey19) +        Answered(s.Survey20) +        Answered(s.Survey21) +        Answered(s.Survey22) +        Answered(s.Survey23) +        Answered(s.Survey24) +        Answered(s.Survey25) +        Answered(s.Survey26) +        Answered(s.Survey27) +        Answered(s.Survey28) +        Answered(s.Survey29);

            var totals = surveys.ToDictionary(s => s.VIN, s => MyTotal(s));
            var dealById = dealList.ToDictionary(d => d.Id);

            var rows = lines.Select(l =>
            {
                var d = dealById[l.DealId];
                var my = totals.TryGetValue(l.CarId, out var m) ? m : 0;
                return new
                {
                    dealNo = d.DealNo, carId = l.CarId, plateNo = l.PlateNo,
                    deliveryDate = l.DeliveryDate, cusInvoiceNo = l.CusInvoiceNo, cusInvoiceDate = l.CusInvoiceDate,
                    dealerCode = d.DealerCode, ctmCareFlag = d.CtmCareFlag, ctmCareUpdDate = d.CtmCareUpdDate,
                    ctmCareUpdBy = d.CtmCareUpdBy, ctmCareRemark = d.CtmCareRemark,
                    myTotal = my,
                };
            })
            // Ba nhánh nguyên văn nguồn — KHÔNG sửa chỗ chồng nhau của ANSWERED/NOANSWER.
            .Where(r => stage.Length == 0
                     || (stage == "ALLANSWERED" && r.myTotal >= 12)
                     || (stage == "ANSWERED" && r.myTotal >= 0 && r.myTotal < 12)
                     || (stage == "NOANSWER" && r.myTotal == 0))
            .OrderByDescending(r => r.deliveryDate).Take(500).ToList();

            return Results.Ok(new
            {
                statusAnswer = stage.Length == 0 ? null : stage,
                allAnsweredThreshold = 12,        // ngưỡng THẬT của nguồn (KHÔNG phải 29)
                surveyQuestionCount = 29,
                summary = new
                {
                    total = rows.Count,
                    allAnswered = rows.Count(r => r.myTotal >= 12),
                    noAnswer = rows.Count(r => r.myTotal == 0),
                },
                count = rows.Count, rows,
            });
        }).RequireAuthorization();


        // ===== KHẢO SÁT bán lẻ: theo GIAO DỊCH (DLS_DealSurvey) và theo XE/VIN (DLS_VINSurvey) =====
        // Port 1:1 `DealerSalesDealUpdate_Survey_New20190424` (BizHTC.DealerSales.cs:5225) và
        // `DlsVINSurvey_Update_New20190424` (7214). TWIN: đã diff TOÀN BỘ danh sách hàm của cụm ở cả hai WS —
        // **khớp hoàn toàn**, không có hàm nào lệch bit (khác cụm KH đại lý ở #124).
        // 🔴 29 câu hỏi `Survey1`..`Survey29` là **cột RỜI**, không phải bảng con — giữ nguyên dạng để khớp
        //    schema khi import dữ liệu thật từ SQL 228.
        // 🔴 KHÁC BIỆT dual-write giữa HAI bảng anh em: `DLS_DealSurvey` ghi CẢ `_dbMain` lẫn `_dbWH`
        //    (5225-5226), còn `DLS_VINSurvey` có dòng `_dbWH` **BỊ COMMENT** (7215, 7538) ⇒ chỉ ghi `_dbMain`.
        //    Đừng suy hành vi từ bảng này sang bảng kia.
        // 🔴 Cả hai là **UPSERT theo khoá** (DealNo / VIN): nguồn có nhánh tạo mới và nhánh cập nhật riêng
        //    (5225 vs 5276; 7214 vs 7537).
        app.MapGet("/api/dealsurveys", async (AppDbContext db, ITenantContext t, string? dealNo) =>
        {
            var qy = db.DlsDealSurveys.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo)) qy = qy.Where(x => x.DealNo == dealNo);
            var items = await qy.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.DealNo, x.Note, x.ContactDate,
                x.Survey1, x.Survey2, x.Survey3, x.Survey4, x.Survey5, x.Survey6, x.Survey7, x.Survey8, x.Survey9, x.Survey10, x.Survey11, x.Survey12, x.Survey13, x.Survey14, x.Survey15, x.Survey16, x.Survey17, x.Survey18, x.Survey19, x.Survey20, x.Survey21, x.Survey22, x.Survey23, x.Survey24, x.Survey25, x.Survey26, x.Survey27, x.Survey28, x.Survey29,
                x.LogLUDateTime, x.LogLUBy,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dealsurveys/save", async (DlsDealSurveyDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = (dto.DealNo ?? "").Trim();
            if (no.Length < 1) return Results.BadRequest(new { error = "Số giao dịch rỗng." });
            var row = await db.DlsDealSurveys.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
            var isNew = row is null;
            if (isNew) { row = new DlsDealSurvey { OrgId = t.OrgId, DealNo = no }; db.DlsDealSurveys.Add(row); }
            row!.Note = dto.Note;
            row.ContactDate = dto.ContactDate;
            row.Survey1 = dto.Survey1;
            row.Survey2 = dto.Survey2;
            row.Survey3 = dto.Survey3;
            row.Survey4 = dto.Survey4;
            row.Survey5 = dto.Survey5;
            row.Survey6 = dto.Survey6;
            row.Survey7 = dto.Survey7;
            row.Survey8 = dto.Survey8;
            row.Survey9 = dto.Survey9;
            row.Survey10 = dto.Survey10;
            row.Survey11 = dto.Survey11;
            row.Survey12 = dto.Survey12;
            row.Survey13 = dto.Survey13;
            row.Survey14 = dto.Survey14;
            row.Survey15 = dto.Survey15;
            row.Survey16 = dto.Survey16;
            row.Survey17 = dto.Survey17;
            row.Survey18 = dto.Survey18;
            row.Survey19 = dto.Survey19;
            row.Survey20 = dto.Survey20;
            row.Survey21 = dto.Survey21;
            row.Survey22 = dto.Survey22;
            row.Survey23 = dto.Survey23;
            row.Survey24 = dto.Survey24;
            row.Survey25 = dto.Survey25;
            row.Survey26 = dto.Survey26;
            row.Survey27 = dto.Survey27;
            row.Survey28 = dto.Survey28;
            row.Survey29 = dto.Survey29;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.DealNo, created = isNew });
        }).RequireAuthorization();


        app.MapGet("/api/vinsurveys", async (AppDbContext db, ITenantContext t, string? vin) =>
        {
            var qy = db.DlsVinSurveys.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) qy = qy.Where(x => x.VIN == vin);
            var items = await qy.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.VIN, x.Note, x.ContactDate, x.SurveyGmail,
                x.Survey1, x.Survey2, x.Survey3, x.Survey4, x.Survey5, x.Survey6, x.Survey7, x.Survey8, x.Survey9, x.Survey10, x.Survey11, x.Survey12, x.Survey13, x.Survey14, x.Survey15, x.Survey16, x.Survey17, x.Survey18, x.Survey19, x.Survey20, x.Survey21, x.Survey22, x.Survey23, x.Survey24, x.Survey25, x.Survey26, x.Survey27, x.Survey28, x.Survey29,
                x.SurveyDateTime, x.SurveyPosition, x.LogLUDateTime, x.LogLUBy,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/vinsurveys/save", async (DlsVinSurveyDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var vin = (dto.VIN ?? "").Trim().ToUpperInvariant();
            if (vin.Length < 1) return Results.BadRequest(new { error = "VIN rỗng." });
            var row = await db.DlsVinSurveys.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin);
            var isNew = row is null;
            if (isNew) { row = new DlsVinSurvey { OrgId = t.OrgId, VIN = vin }; db.DlsVinSurveys.Add(row); }
            row!.Note = dto.Note;
            row.ContactDate = dto.ContactDate;
            row.SurveyGmail = dto.SurveyGmail;
            row.Survey1 = dto.Survey1;
            row.Survey2 = dto.Survey2;
            row.Survey3 = dto.Survey3;
            row.Survey4 = dto.Survey4;
            row.Survey5 = dto.Survey5;
            row.Survey6 = dto.Survey6;
            row.Survey7 = dto.Survey7;
            row.Survey8 = dto.Survey8;
            row.Survey9 = dto.Survey9;
            row.Survey10 = dto.Survey10;
            row.Survey11 = dto.Survey11;
            row.Survey12 = dto.Survey12;
            row.Survey13 = dto.Survey13;
            row.Survey14 = dto.Survey14;
            row.Survey15 = dto.Survey15;
            row.Survey16 = dto.Survey16;
            row.Survey17 = dto.Survey17;
            row.Survey18 = dto.Survey18;
            row.Survey19 = dto.Survey19;
            row.Survey20 = dto.Survey20;
            row.Survey21 = dto.Survey21;
            row.Survey22 = dto.Survey22;
            row.Survey23 = dto.Survey23;
            row.Survey24 = dto.Survey24;
            row.Survey25 = dto.Survey25;
            row.Survey26 = dto.Survey26;
            row.Survey27 = dto.Survey27;
            row.Survey28 = dto.Survey28;
            row.Survey29 = dto.Survey29;
            // 🔴 Nguồn tự đặt thời điểm khảo sát = DateTime.Now, KHÔNG nhận từ client (dòng 7213).
            row.SurveyDateTime = DateTime.Now;
            row.SurveyPosition = dto.SurveyPosition;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.VIN, created = isNew });
        }).RequireAuthorization();


        // 🔴 #124 Sửa KH đại lý — port `DealerSalesDealerCustomerUpdateAll_New20210109` (Biz.HTC.WH.cs:108188).
        // TWIN: WS 64-bit gọi bản 2021 này, WS 32-bit vẫn gọi bản 2018 — canonical là bản 2021 ("Nâng cấp ghi log").
        // Sau khi ghi bản chính, nguồn **chụp SNAPSHOT toàn bộ bản ghi** sang `DLS_DealerCustomer_Upd`
        // (`AcceptChanges()` + `SetAdded()` rồi SaveData, dòng 108529-108541) — KHÔNG phải cặp Old/New.
        app.MapPost("/api/dealercustomers/update", async (DealerCustomerUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.CustomerCode ?? "").Trim().ToUpperInvariant();
            var c = await db.DealerCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CustomerCode == code);
            if (c is null) return Results.NotFound(new { error = "DealerSalesDealerCustomerUpdate_CustomerNotFound", customerCode = code });
            if (dto.FullName is not null && string.IsNullOrWhiteSpace(dto.FullName)) return Results.BadRequest(new { error = "DealerSalesDealerCustomerUpdate_InvalidFullName" });
            if (dto.FullNameEN is not null && dto.FullNameEN.Trim().Length < 1) return Results.BadRequest(new { error = "DealerSalesDealerCustomerUpdate_InvalidFullNameEN" });

            // Nguồn ghi các cột này không điều kiện; riêng IDCardType/IDCardNo chỉ ghi khi KHÔNG rỗng
            // (`if (!IsEmpty(...))`, dòng 108515-108516) — giữ đúng để không xoá mất giấy tờ đã lưu.
            if (!string.IsNullOrWhiteSpace(dto.FullName)) c.FullName = dto.FullName!.Trim();
            c.FullNameEN = dto.FullNameEN;
            c.Gender = dto.Gender;
            if (!string.IsNullOrWhiteSpace(dto.Address)) c.Address = dto.Address!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.PhoneNo)) c.PhoneNo = dto.PhoneNo!.Trim();
            c.TaxCode = dto.TaxCode;
            c.ProvinceCode = dto.ProvinceCode;
            c.DistrictCode = dto.DistrictCode;
            c.CusBaseCode = dto.CusBaseCode;          // cột nguồn: CustomerBaseCode
            c.DateOfBirth = dto.DateOfBirth;
            c.Email = dto.Email;
            c.RepresentName = dto.RepresentName;
            c.Position = dto.Position;
            c.CusAccountBank = dto.CusAccountBank;
            if (!string.IsNullOrWhiteSpace(dto.IDCardType)) c.IDCardType = dto.IDCardType;
            if (!string.IsNullOrWhiteSpace(dto.IDCardNo)) c.IDCardNo = dto.IDCardNo;
            var whoUpd = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            c.LogLUDateTime = DateTime.Now;
            c.LogLUBy = whoUpd;

            // 🔴 Snapshot SAU khi sửa, đúng như nguồn.
            db.DealerCustomerUpdLogs.Add(new DealerCustomerUpdLog
            {
                OrgId = t.OrgId, CustomerCode = c.CustomerCode, DealerCode = c.DealerCode,
                CusBaseCode = c.CusBaseCode, FullName = c.FullName, FullNameEN = c.FullNameEN,
                Address = c.Address, PhoneNo = c.PhoneNo, Email = c.Email, TaxCode = c.TaxCode,
                ProvinceCode = c.ProvinceCode, DistrictCode = c.DistrictCode,
                IDCardNo = c.IDCardNo, IDCardType = c.IDCardType, Gender = c.Gender, DateOfBirth = c.DateOfBirth,
                RepresentName = c.RepresentName, Position = c.Position, CusAccountBank = c.CusAccountBank,
                LoggedAt = DateTime.Now,
                LoggedBy = whoUpd,
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { c.CustomerCode, c.FullName, logged = true, c.LogLUDateTime, c.LogLUBy });
        }).RequireAuthorization();


        // Đọc nhật ký sửa. Vì nguồn lưu SNAPSHOT (không phải Old/New), muốn biết "đổi gì" phải so hai bản liên tiếp.
        app.MapGet("/api/dealercustomers/updlogs", async (AppDbContext db, ITenantContext t, string? customerCode) =>
        {
            var qy = db.DealerCustomerUpdLogs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(customerCode)) qy = qy.Where(x => x.CustomerCode == customerCode);
            var items = await qy.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.CustomerCode, x.DealerCode, x.CusBaseCode, x.FullName, x.FullNameEN, x.Address, x.PhoneNo,
                x.Email, x.TaxCode, x.ProvinceCode, x.DistrictCode, x.IDCardNo, x.IDCardType, x.Gender,
                x.DateOfBirth, x.RepresentName, x.Position, x.CusAccountBank, x.LoggedAt, x.LoggedBy,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items, note = "Mỗi dòng là SNAPSHOT toàn bộ bản ghi sau một lần sửa (nguồn không lưu Old/New)." });
        }).RequireAuthorization();


        app.MapPost("/api/dealercustomers", async (DealerCustomerDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.CustomerCode is not null && dto.CustomerCode.Trim().Length < 1) return Results.BadRequest(new { error = "DealerSalesDealerCustomerCreate_InvalidCustomerCode" });
            if (string.IsNullOrWhiteSpace(dto.CusTypeCode)) return Results.BadRequest(new { error = "Hãy nhập loại khách hàng." });
            if (string.IsNullOrWhiteSpace(dto.FullName)) return Results.BadRequest(new { error = "DealerSalesDealerCustomerCreate_InvalidFullName" });
            if (dto.FullNameEN is not null && dto.FullNameEN.Trim().Length < 1) return Results.BadRequest(new { error = "DealerSalesDealerCustomerCreate_InvalidFullNameEN" });
            if (string.IsNullOrWhiteSpace(dto.Address)) return Results.BadRequest(new { error = "Hãy nhập Địa chỉ." });
            if (string.IsNullOrWhiteSpace(dto.PhoneNo)) return Results.BadRequest(new { error = "Hãy nhập Số điện thoại." });
            // audit 2026-09-03: regex đúng nguồn Util.IsPhoneNumber2 (FrmNewCustomer.txtPhone_Validating)
            if (!System.Text.RegularExpressions.Regex.IsMatch(dto.PhoneNo.Trim(), @"^(01[2689]|09|08|07|06|05|04|03|02)[0-9]{8,9}$"))
                return Results.BadRequest(new { error = "Số điện thoại không hợp lệ!" });
            if (!string.IsNullOrWhiteSpace(dto.IDCardNo) && dto.IDCardNo.Any(ch => !char.IsLetterOrDigit(ch)))
                return Results.BadRequest(new { error = "IDCardNo không được nhập ký tự đặc biệt." });
            // audit 2026-09-03: bổ sung guard thiếu — nguồn bắt buộc Tỉnh/Giới tính/Nguồn KH (btnApply_Click)
            if (string.IsNullOrWhiteSpace(dto.ProvinceCode)) return Results.BadRequest(new { error = "Hãy chọn Tỉnh." });
            if (string.IsNullOrWhiteSpace(dto.Gender)) return Results.BadRequest(new { error = "Hãy chọn Giới tính." });
            if (string.IsNullOrWhiteSpace(dto.CusBaseCode)) return Results.BadRequest(new { error = "Hãy chọn Nguồn khách hàng." });
            if (!string.IsNullOrWhiteSpace(dto.Email) && !System.Text.RegularExpressions.Regex.IsMatch(dto.Email, @"\w+([-+.']\w+)*@\w+([-.]\w+)*\.\w+([-.]\w+)*"))
                return Results.BadRequest(new { error = "Email không hợp lệ." });
            var code = string.IsNullOrWhiteSpace(dto.CustomerCode) ? "DC" + DateTime.Now.ToString("yyMMddHHmmss") : dto.CustomerCode.Trim().ToUpperInvariant();
            if (await db.DealerCustomers.AnyAsync(c => c.OrgId == t.OrgId && c.CustomerCode == code))
                return Results.BadRequest(new { error = "CommonAppData_DealerSalesCustomerFound", code, message = $"Mã KH {code} đã tồn tại!" });
            var whoCust = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var nowCust = DateTime.Now;
            var c = new DealerCustomer
            {
                OrgId = t.OrgId, CustomerCode = code, DealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant(), CusTypeCode = dto.CusTypeCode.Trim(),
                CreatedBy = whoCust,
                CreatedAt = nowCust,
                CreatedDate = dto.CreatedDate ?? nowCust,
                LogLUDateTime = dto.LogLUDateTime ?? nowCust,
                LogLUBy = dto.LogLUBy ?? whoCust,
                CusBaseCode = dto.CusBaseCode, FullName = dto.FullName.Trim(), FullNameEN = dto.FullNameEN, Address = dto.Address.Trim(), PhoneNo = dto.PhoneNo.Trim(),
                Email = dto.Email, TaxCode = dto.TaxCode, ProvinceCode = dto.ProvinceCode, DistrictCode = dto.DistrictCode,
                IDCardNo = dto.IDCardNo, IDCardType = dto.IDCardType, Gender = dto.Gender, DateOfBirth = dto.DateOfBirth,
                RepresentName = dto.RepresentName, Position = dto.Position, CusAccountBank = dto.CusAccountBank
            };
            db.DealerCustomers.Add(c); await db.SaveChangesAsync();
            return Results.Ok(new { c.CustomerCode, c.FullName, c.CreatedDate, c.LogLUDateTime, c.LogLUBy });
        }).RequireAuthorization();


        // ===== Giao dịch bán lẻ đại lý (DealerDeal — port 1:1 FrmNewDeal/FrmMngDeal, DMSales.Foton/SalesDealer) =====
        // ===== Sửa ngày lập HĐ + cờ kiểm chứng CSKH (EditDeal — port 1:1 FrmEditDeal_DealDate/FrmEditDeal_KiemChung, 2010.HTC/SalesDealer) =====
        app.MapGet("/api/editdeal/dealinfo", async (AppDbContext db, ITenantContext t, string? dealNo, string? dealer) =>
        {
            var q = db.DealerDeals.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo)) q = q.Where(x => x.DealNo.Contains(dealNo!) || (x.DealNoUser != null && x.DealNoUser.Contains(dealNo!)));
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            var rows = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.Id, x.DealNo, x.DealNoUser, x.DealerCode, dealDate = x.DealDate.ToString("yyyy-MM-dd"), x.CtmCareFlag,
                x.CtmCareUpdDate, x.CtmCareUpdBy, x.CtmCareRemark,   // #196 §12
                x.FlagInitDeal   // #279 §12
            }).ToListAsync();
            return Results.Ok(new { count = rows.Count, rows });
        }).RequireAuthorization();


        // Sửa ngày lập HĐ (không tương lai) và/hoặc cờ kiểm chứng CSKH (1=đã kiểm chứng / 0=chưa).
        app.MapPost("/api/editdeal/dealinfo", async (List<DealInfoFixDto> fixes, AppDbContext db, ITenantContext t) =>
        {
            if (fixes is null || fixes.Count == 0) return Results.BadRequest(new { error = "Không có dòng nào." });
            int updated = 0; var changes = new List<object>();
            foreach (var f in fixes)
            {
                var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == f.Id);
                if (d is null) { changes.Add(new { f.Id, error = "Không tìm thấy HĐ." }); continue; }
                DateTime newDate = d.DealDate;
                if (!string.IsNullOrWhiteSpace(f.DealDate))
                {
                    if (!DateTime.TryParse(f.DealDate, out var dt)) { changes.Add(new { f.Id, error = "Ngày không hợp lệ." }); continue; }
                    if (dt.Date > DateTime.Today) { changes.Add(new { f.Id, error = "Ngày lập HĐ không được ở tương lai." }); continue; }
                    newDate = dt.Date;
                }
                var newFlag = d.CtmCareFlag;
                if (!string.IsNullOrWhiteSpace(f.CtmCareFlag))
                {
                    var fl = f.CtmCareFlag.Trim();
                    if (fl != "0" && fl != "1") { changes.Add(new { f.Id, error = "Cờ kiểm chứng phải là 0 hoặc 1." }); continue; }
                    newFlag = fl;
                }
                if (newDate == d.DealDate && newFlag == d.CtmCareFlag) continue;
                changes.Add(new { d.Id, d.DealNo, oldDate = d.DealDate.ToString("yyyy-MM-dd"), newDate = newDate.ToString("yyyy-MM-dd"), oldFlag = d.CtmCareFlag, newFlag });
                d.DealDate = newDate; d.CtmCareFlag = newFlag; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = fixes.Count, updated, changes });
        }).RequireAuthorization();


        // ===== Sửa biển số xe trong HĐ đại lý (EditDeal — port 1:1 FrmEditDeal_PlateNo, 2010.HTC/SalesDealer) =====
        app.MapGet("/api/editdeal/plateno", async (AppDbContext db, ITenantContext t, string? dealNo, string? vin) =>
        {
            var q = from d in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId)
                    join h in db.DealerDeals.Where(x => x.OrgId == t.OrgId) on d.DealId equals h.Id
                    select new { d.Id, h.DealNo, d.CarId, d.PlateNo };
            if (!string.IsNullOrWhiteSpace(dealNo)) q = q.Where(x => x.DealNo.Contains(dealNo!));
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.CarId.Contains(vin!));
            var rows = await q.OrderBy(x => x.DealNo).Take(500).AsNoTracking().ToListAsync();
            return Results.Ok(new { count = rows.Count, rows });
        }).RequireAuthorization();


        app.MapPost("/api/editdeal/plateno", async (List<PlateNoFixDto> fixes, AppDbContext db, ITenantContext t) =>
        {
            if (fixes is null || fixes.Count == 0) return Results.BadRequest(new { error = "Không có dòng nào." });
            int updated = 0; var changes = new List<object>();
            foreach (var f in fixes)
            {
                var pl = (f.PlateNo ?? "").Trim().ToUpperInvariant();
                if (pl == "") { changes.Add(new { f.Id, error = "Biển số trống." }); continue; }
                var d = await db.DealerDealDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == f.Id);
                if (d is null) { changes.Add(new { f.Id, error = "Không tìm thấy xe trong HĐ." }); continue; }
                // Chống trùng biển số trong cùng org (bỏ chính nó).
                if (await db.DealerDealDetails.AnyAsync(x => x.OrgId == t.OrgId && x.Id != d.Id && x.PlateNo == pl))
                { changes.Add(new { f.Id, error = "Biển số đã gán cho xe khác: " + pl }); continue; }
                if (d.PlateNo == pl) continue;
                changes.Add(new { d.Id, d.CarId, oldPlate = d.PlateNo, newPlate = pl });
                d.PlateNo = pl; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = fixes.Count, updated, changes });
        }).RequireAuthorization();


        // ===== Sửa kiểu bán lẻ trong HĐ đại lý (EditDeal — port 1:1 FrmEditDeal_SalesType, 2010.HTC/SalesDealer) =====
        app.MapGet("/api/editdeal/salestype", async (AppDbContext db, ITenantContext t, string? dealNo, string? dealer) =>
        {
            var q = db.DealerDeals.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo)) q = q.Where(x => x.DealNo.Contains(dealNo!) || (x.DealNoUser != null && x.DealNoUser.Contains(dealNo!)));
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            var rows = await q.OrderByDescending(x => x.Id).Take(500)
                .Select(x => new { x.Id, x.DealNo, x.DealNoUser, x.DealerCode, x.SalesType }).ToListAsync();
            return Results.Ok(new { count = rows.Count, rows });
        }).RequireAuthorization();


        app.MapPost("/api/editdeal/salestype", async (List<SalesTypeFixDto> fixes, AppDbContext db, ITenantContext t) =>
        {
            if (fixes is null || fixes.Count == 0) return Results.BadRequest(new { error = "Không có dòng nào." });
            int updated = 0; var changes = new List<object>();
            foreach (var f in fixes)
            {
                var st = (f.SalesType ?? "").Trim();
                if (st == "") { changes.Add(new { f.Id, error = "Kiểu bán trống." }); continue; }
                var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == f.Id);
                if (d is null) { changes.Add(new { f.Id, error = "Không tìm thấy HĐ." }); continue; }
                if (d.SalesType == st) continue;
                changes.Add(new { d.Id, d.DealNo, oldType = d.SalesType, newType = st });
                d.SalesType = st; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = fixes.Count, updated, changes });
        }).RequireAuthorization();


        // ===== Công cụ sửa HĐ VAT xuất khách (Support — port 1:1 FrmSearchForCusInvoice_Update/FrmSupportCusInvoice_Update, 2010.HTC) =====
        app.MapGet("/api/support/cus-invoice", async (AppDbContext db, ITenantContext t, string? dealNo, string? vin) =>
        {
            var q = from d in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId)
                    join h in db.DealerDeals.Where(x => x.OrgId == t.OrgId) on d.DealId equals h.Id
                    select new { d.Id, h.DealNo, d.CarId, d.CusInvoiceNo, d.CusInvoiceDate };
            if (!string.IsNullOrWhiteSpace(dealNo)) q = q.Where(x => x.DealNo.Contains(dealNo!));
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.CarId.Contains(vin!));
            var rows = await q.OrderBy(x => x.DealNo).Take(500)
                .Select(x => new { x.Id, x.DealNo, x.CarId, x.CusInvoiceNo, cusInvoiceDate = x.CusInvoiceDate.HasValue ? x.CusInvoiceDate.Value.ToString("yyyy-MM-dd") : "" }).ToListAsync();
            return Results.Ok(new { count = rows.Count, rows });
        }).RequireAuthorization();


        app.MapPost("/api/support/cus-invoice", async (List<CusInvoiceFixDto> fixes, AppDbContext db, ITenantContext t) =>
        {
            if (fixes is null || fixes.Count == 0) return Results.BadRequest(new { error = "Không có dòng nào." });
            int updated = 0; var changes = new List<object>();
            foreach (var f in fixes)
            {
                var d = await db.DealerDealDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == f.Id);
                if (d is null) { changes.Add(new { f.Id, error = "Không tìm thấy dòng." }); continue; }
                DateTime? newDate = d.CusInvoiceDate;
                if (!string.IsNullOrWhiteSpace(f.CusInvoiceDate))
                {
                    if (!DateTime.TryParse(f.CusInvoiceDate, out var dt)) { changes.Add(new { f.Id, error = "Ngày HĐ không hợp lệ." }); continue; }
                    newDate = dt.Date;
                }
                var newNo = string.IsNullOrWhiteSpace(f.CusInvoiceNo) ? d.CusInvoiceNo : f.CusInvoiceNo.Trim();
                if (newNo == d.CusInvoiceNo && newDate == d.CusInvoiceDate) continue;
                changes.Add(new { d.Id, d.CarId, oldNo = d.CusInvoiceNo, newNo });
                d.CusInvoiceNo = newNo; d.CusInvoiceDate = newDate; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = fixes.Count, updated, changes });
        }).RequireAuthorization();


        // ===== Công cụ sửa mã ngân hàng trên HĐ đại lý (Support — port 1:1 FrmSearchForDLS_Deal_UpdateBankCode/FrmSupportDLS_Deal_UpdateBankCode, 2010.HTC) =====
        app.MapGet("/api/support/deal-bankcode", async (AppDbContext db, ITenantContext t, string? dealNo, string? dealer) =>
        {
            var q = db.DealerDeals.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo)) q = q.Where(x => x.DealNo.Contains(dealNo!) || (x.DealNoUser != null && x.DealNoUser.Contains(dealNo!)));
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            var rows = await q.OrderByDescending(x => x.Id).Take(500)
                .Select(x => new { x.Id, x.DealNo, x.DealNoUser, x.DealerCode, x.BankCode }).ToListAsync();
            return Results.Ok(new { count = rows.Count, rows });
        }).RequireAuthorization();


        app.MapPost("/api/support/deal-bankcode", async (List<DealBankFixDto> fixes, AppDbContext db, ITenantContext t) =>
        {
            if (fixes is null || fixes.Count == 0) return Results.BadRequest(new { error = "Không có dòng nào." });
            int updated = 0; var changes = new List<object>();
            foreach (var f in fixes)
            {
                var bc = (f.BankCode ?? "").Trim();
                if (bc == "") { changes.Add(new { f.Id, error = "Mã ngân hàng trống." }); continue; }
                var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == f.Id);
                if (d is null) { changes.Add(new { f.Id, error = "Không tìm thấy HĐ." }); continue; }
                if (d.BankCode == bc) continue;
                changes.Add(new { d.Id, d.DealNo, oldBank = d.BankCode, newBank = bc });
                d.BankCode = bc; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = fixes.Count, updated, changes });
        }).RequireAuthorization();


        // ===== Công cụ sửa phòng ban + loại NVBH (Support — port 1:1 FrmSearchForUpdateDepartmentAndSMType/FrmSupportUpdateDepartmentAndSMType, 2010.HTC) =====
        app.MapGet("/api/support/salesman-dept", async (AppDbContext db, ITenantContext t, string? q, string? dealer) =>
        {
            var query = db.SalesMen.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.SalesManCode.Contains(q!) || x.SalesManName.Contains(q!));
            if (!string.IsNullOrWhiteSpace(dealer)) query = query.Where(x => x.DealerCode == dealer);
            var rows = await query.OrderBy(x => x.SalesManCode).Take(500)
                .Select(x => new { x.Id, x.SalesManCode, x.SalesManName, x.DealerCode, x.DepartmentCode, x.SalesType }).ToListAsync();
            return Results.Ok(new { count = rows.Count, rows });
        }).RequireAuthorization();


        app.MapPost("/api/support/salesman-dept", async (List<SalesmanDeptFixDto> fixes, AppDbContext db, ITenantContext t) =>
        {
            if (fixes is null || fixes.Count == 0) return Results.BadRequest(new { error = "Không có dòng nào." });
            int updated = 0; var changes = new List<object>();
            foreach (var f in fixes)
            {
                var s = await db.SalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == f.Id);
                if (s is null) { changes.Add(new { f.Id, error = "Không tìm thấy NVBH." }); continue; }
                var dept = string.IsNullOrWhiteSpace(f.DepartmentCode) ? s.DepartmentCode : f.DepartmentCode.Trim();
                var type = string.IsNullOrWhiteSpace(f.SalesType) ? s.SalesType : f.SalesType.Trim();
                if (dept == s.DepartmentCode && type == s.SalesType) continue;
                changes.Add(new { s.Id, s.SalesManCode, oldDept = s.DepartmentCode, oldType = s.SalesType, newDept = dept, newType = type });
                s.DepartmentCode = dept; s.SalesType = type; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = fixes.Count, updated, changes });
        }).RequireAuthorization();


        // ===== Công cụ sửa ngày giao xe thực tế (Support — port 1:1 FrmSearchForCarDeliveryDate_Update/FrmSupportCarDeliveryDate_Update, 2010.HTC) =====
        app.MapGet("/api/support/delivery-date", async (AppDbContext db, ITenantContext t, string? doNo, string? status) =>
        {
            var query = db.DeliveryOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(doNo)) query = query.Where(x => x.DoNo.Contains(doNo!));
            if (!string.IsNullOrWhiteSpace(status)) query = query.Where(x => x.Status == status);
            var rows = await query.OrderByDescending(x => x.Id).Take(500)
                .Select(x => new { x.Id, x.DoNo, x.Status, deliveredAt = x.DeliveredAt.HasValue ? x.DeliveredAt.Value.ToString("yyyy-MM-dd") : "" }).ToListAsync();
            return Results.Ok(new { count = rows.Count, rows });
        }).RequireAuthorization();


        app.MapPost("/api/support/delivery-date", async (List<DeliveryDateFixDto> fixes, AppDbContext db, ITenantContext t) =>
        {
            if (fixes is null || fixes.Count == 0) return Results.BadRequest(new { error = "Không có dòng nào." });
            int updated = 0; var changes = new List<object>();
            foreach (var f in fixes)
            {
                if (!DateTime.TryParse(f.DeliveredAt, out var d)) { changes.Add(new { f.Id, error = "Ngày không hợp lệ." }); continue; }
                if (d.Date > DateTime.Today) { changes.Add(new { f.Id, error = "Ngày giao không được ở tương lai." }); continue; }
                var o = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == f.Id);
                if (o is null) { changes.Add(new { f.Id, error = "Không tìm thấy lệnh giao." }); continue; }
                changes.Add(new { o.Id, o.DoNo, oldDate = o.DeliveredAt.HasValue ? o.DeliveredAt.Value.ToString("yyyy-MM-dd") : "", newDate = d.Date.ToString("yyyy-MM-dd") });
                o.DeliveredAt = d.Date; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = fixes.Count, updated, changes });
        }).RequireAuthorization();


        // ===== Công cụ sửa mã NVBH trên HĐ đại lý (Support — port 1:1 FrmSearchForDlr_Contract_UpdateSMCode/FrmSupport_Dlr_Contract_UpdateSMCode, 2010.HTC) =====
        app.MapGet("/api/support/contract-smcode", async (AppDbContext db, ITenantContext t, string? contractNo, string? dealer) =>
        {
            var q = db.DlrContracts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(contractNo)) q = q.Where(x => x.DlrContractNo.Contains(contractNo!) || x.DlrContractNoUser.Contains(contractNo!));
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            var rows = await q.OrderByDescending(x => x.Id).Take(500)
                .Select(x => new { x.Id, x.DlrContractNo, x.DlrContractNoUser, x.DealerCode, x.SalesManCode }).ToListAsync();
            return Results.Ok(new { count = rows.Count, rows });
        }).RequireAuthorization();


        app.MapPost("/api/support/contract-smcode", async (List<ContractSmFixDto> fixes, AppDbContext db, ITenantContext t) =>
        {
            if (fixes is null || fixes.Count == 0) return Results.BadRequest(new { error = "Không có dòng nào." });
            int updated = 0; var changes = new List<object>();
            foreach (var f in fixes)
            {
                var sm = (f.NewSmCode ?? "").Trim();
                if (sm == "") { changes.Add(new { f.Id, error = "Mã NVBH trống." }); continue; }
                var c = await db.DlrContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == f.Id);
                if (c is null) { changes.Add(new { f.Id, error = "Không tìm thấy HĐ." }); continue; }
                if (c.SalesManCode == sm) continue;
                changes.Add(new { c.Id, c.DlrContractNo, oldSm = c.SalesManCode, newSm = sm });
                c.SalesManCode = sm; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = fixes.Count, updated, changes });
        }).RequireAuthorization();


        // ===== Công cụ sửa tỉnh/huyện khách đại lý (Support — port 1:1 FrmSearchForUpdateProvinceAndDistrict/FrmSupport_BBGN_UpdateProvinceAndDistrict, 2010.HTC) =====
        app.MapGet("/api/support/customer-region", async (AppDbContext db, ITenantContext t, string? q, bool? onlyMissing) =>
        {
            var query = db.DealerCustomers.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.FullName.Contains(q!) || x.CustomerCode.Contains(q!));
            if (onlyMissing == true) query = query.Where(x => x.ProvinceCode == null || x.ProvinceCode == "" || x.DistrictCode == null || x.DistrictCode == "");
            var rows = await query.OrderByDescending(x => x.Id).Take(500)
                .Select(x => new { x.Id, cusId = x.CustomerCode, cusName = x.FullName, x.ProvinceCode, x.DistrictCode }).ToListAsync();
            return Results.Ok(new { count = rows.Count, rows });
        }).RequireAuthorization();


        app.MapPost("/api/support/customer-region", async (List<CustomerRegionFixDto> fixes, AppDbContext db, ITenantContext t) =>
        {
            if (fixes is null || fixes.Count == 0) return Results.BadRequest(new { error = "Không có dòng nào." });
            int updated = 0; var changes = new List<object>();
            foreach (var f in fixes)
            {
                var c = await db.DealerCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == f.Id);
                if (c is null) { changes.Add(new { f.Id, error = "Không tìm thấy khách." }); continue; }
                var prov = string.IsNullOrWhiteSpace(f.ProvinceCode) ? c.ProvinceCode : f.ProvinceCode.Trim();
                var dist = string.IsNullOrWhiteSpace(f.DistrictCode) ? c.DistrictCode : f.DistrictCode.Trim();
                if (prov == c.ProvinceCode && dist == c.DistrictCode) continue;
                changes.Add(new { c.Id, cusName = c.FullName, oldProvince = c.ProvinceCode, oldDistrict = c.DistrictCode, newProvince = prov, newDistrict = dist });
                c.ProvinceCode = prov; c.DistrictCode = dist; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = fixes.Count, updated, changes });
        }).RequireAuthorization();


        // ===== Công cụ sửa giá HĐ đại lý (Support — port 1:1 FrmSearchForUpdatePrice/FrmSupportUpdatePrice, 2010.HTC) =====
        // Tra chi tiết xe trong HĐ đại lý theo số HĐ / VIN để sửa giá (giá sau VAT).
        app.MapGet("/api/support/deal-prices", async (AppDbContext db, ITenantContext t, string? dealNo, string? vin) =>
        {
            var q = from d in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId)
                    join h in db.DealerDeals.Where(x => x.OrgId == t.OrgId) on d.DealId equals h.Id
                    select new { d.Id, h.DealNo, h.DealerCode, d.CarId, d.PriceAFVAT };
            if (!string.IsNullOrWhiteSpace(dealNo)) q = q.Where(x => x.DealNo.Contains(dealNo!));
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.CarId.Contains(vin!));
            var rows = await q.OrderBy(x => x.DealNo).ThenBy(x => x.CarId).Take(500).AsNoTracking().ToListAsync();
            return Results.Ok(new { count = rows.Count, rows });
        }).RequireAuthorization();


        // Sửa giá hàng loạt theo id dòng chi tiết. Trả số dòng đã sửa + log giá cũ→mới.
        app.MapPost("/api/support/deal-prices", async (List<DealPriceFixDto> fixes, AppDbContext db, ITenantContext t) =>
        {
            if (fixes is null || fixes.Count == 0) return Results.BadRequest(new { error = "Không có dòng nào." });
            int updated = 0; var changes = new List<object>();
            foreach (var f in fixes)
            {
                if (f.NewPrice < 0) { changes.Add(new { f.Id, error = "Giá âm." }); continue; }
                var d = await db.DealerDealDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == f.Id);
                if (d is null) { changes.Add(new { f.Id, error = "Không tìm thấy dòng." }); continue; }
                if (d.PriceAFVAT == f.NewPrice) continue;
                changes.Add(new { d.Id, d.CarId, oldPrice = d.PriceAFVAT, newPrice = f.NewPrice });
                d.PriceAFVAT = f.NewPrice; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = fixes.Count, updated, changes });
        }).RequireAuthorization();


        app.MapGet("/api/dealerdeals", async (AppDbContext db, ITenantContext t, string? dealer, string? salesType, string? buyer) =>
        {
            var q = db.DealerDeals.Where(d => d.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(d => d.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(salesType)) q = q.Where(d => d.SalesType == salesType);
            if (!string.IsNullOrWhiteSpace(buyer)) q = q.Where(d => d.CustomerCodeBuyer == buyer);
            var items = await q.OrderByDescending(d => d.Id).Take(500).Select(d => new
            {
                d.DealNo, d.DealNoUser, d.DealerCode, d.CustomerCodeBuyer, d.SalesType, d.FlagPDI, d.DealDate,
                // #1458 §12: nguồn `DealerSalesDealGet_ICIC_New20230613` (LIVE, BizHTC.DealerSales.cs:10288) header
                //   SELECT là `dlsd.*` — TOÀN BỘ cột DLS_Deal ở ngay danh sách chính, KHÔNG chỉ ở màn chi tiết
                //   (đã có sẵn ở /api/dealerdeals/{no}/cars, xem #1364). Danh sách trước đây chỉ trả 7 cột.
                d.CustomerCodeDriver, d.CustomerCodeHolder, d.DlrContractNo, d.BankCode, d.CtmCareFlag,
                d.FlagInitDeal, d.CtmCareUpdDate, d.CtmCareUpdBy, d.CtmCareRemark, d.ReasonNotPDI,
                d.DealerCodeBuyer, d.SalesManCode,
                d.CreatedDate, d.CreatedBy, d.LogLUDateTime, d.LogLUBy,   // #Round 128 §12
                cars = db.DealerDealDetails.Count(c => c.OrgId == t.OrgId && c.DealId == d.Id),
                total = db.DealerDealDetails.Where(c => c.OrgId == t.OrgId && c.DealId == d.Id).Sum(c => (decimal?)c.PriceAFVAT) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dealerdeals", async (DealerDealDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "CommonAppData_InvalidDealerCode" });
            if (string.IsNullOrWhiteSpace(dto.CustomerCodeBuyer)) return Results.BadRequest(new { error = "DealerSalesDealCreate_CustomerNotFound" });
            if (string.IsNullOrWhiteSpace(dto.SalesType)) return Results.BadRequest(new { error = "DealerSalesDealCreate_InvalidSalesType" });
            if (dto.DealNoUser is not null && dto.DealNoUser.Trim().Length < 1) return Results.BadRequest(new { error = "DealerSalesDealCreate_InvalidDealNoUser" });
            var buyer = await db.DealerCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CustomerCode == dto.CustomerCodeBuyer.Trim().ToUpperInvariant());
            if (buyer is null) return Results.BadRequest(new { error = "DealerSalesDealCreate_CustomerNotFound" });
            if (!string.IsNullOrWhiteSpace(buyer.DealerCode) && !string.IsNullOrWhiteSpace(dto.DealerCode) && !buyer.DealerCode.Equals(dto.DealerCode.Trim(), StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "DealerSalesDealCreate_CustomerBelongToAnotherDealer" });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.CarId)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "DealerSalesDealCreate_TableDetailBeBlank" });
            var dupe = cars.GroupBy(c => c.CarId.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "DealerSalesDealCreate_DuplicateKeyDetail", key = dupe.Key });
            var flagPdi = dto.FlagPDI == "0" ? "0" : "1";
            if (flagPdi == "0" && string.IsNullOrWhiteSpace(dto.ReasonNotPDI)) return Results.BadRequest(new { error = "DealerSalesDealCreate_ReasonNotPDIRequired" });
            var whoDeal = user.Identity?.Name ?? "system";
            var nowDeal = DateTime.Now;
            var no = "DL" + nowDeal.ToString("yyMMddHHmmss");
            var d = new DealerDeal
            {
                OrgId = t.OrgId, DealNo = no, DealNoUser = dto.DealNoUser, DealerCode = dto.DealerCode.Trim().ToUpperInvariant(),
                CustomerCodeBuyer = dto.CustomerCodeBuyer.Trim().ToUpperInvariant(), CustomerCodeDriver = dto.CustomerCodeDriver, CustomerCodeHolder = dto.CustomerCodeHolder,
                DlrContractNo = dto.DlrContractNo, SalesType = dto.SalesType.Trim(), FlagPDI = flagPdi, ReasonNotPDI = dto.ReasonNotPDI,
                BankCode = dto.BankCode, BankName = dto.BankName, PmtType = dto.PmtType, FlagInitDeal = "0",
                CreatedBy = whoDeal, CreatedDate = dto.CreatedDate ?? nowDeal, LogLUDateTime = nowDeal, LogLUBy = whoDeal
            };
            db.DealerDeals.Add(d); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.DealerDealDetails.Add(new DealerDealDetail
                {
                    OrgId = t.OrgId, DealId = d.Id, CarId = c.CarId.Trim().ToUpperInvariant(),
                    CusInvoiceNo = c.CusInvoiceNo, CusInvoiceDate = c.CusInvoiceDate, PriceAFVAT = c.PriceAFVAT,
                    CreatedDate = c.CreatedDate ?? nowDeal, CreatedBy = c.CreatedBy ?? whoDeal,   // #Round 128 §12
                    LogLUDateTime = c.LogLUDateTime ?? nowDeal,
                    LogLUBy = c.LogLUBy ?? whoDeal,
                    OS_HDDT_InvoiceLink = c.OS_HDDT_InvoiceLink,
                    OS_HDDT_InvoiceCode = c.OS_HDDT_InvoiceCode
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { d.DealNo, d.CustomerCodeBuyer, cars = cars.Count, d.BankName, d.PmtType, d.CreatedDate, d.CreatedBy, d.LogLUDateTime, d.LogLUBy });
        }).RequireAuthorization();


        app.MapGet("/api/dealerdeals/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_DealerSalesDealNotFound", no });
            var cars = await db.DealerDealDetails.Where(c => c.OrgId == t.OrgId && c.DealId == d.Id)
                // #1462 §12: cùng route #1459 nhưng ở TẦNG DÒNG XE — entity DealerDealDetail còn Price/DeliveryDate/
                //   WarrantyExpiresDate mà mảng cars của màn chi tiết chưa từng chiếu.
                .Select(c => new { c.CarId, c.CusInvoiceNo, c.CusInvoiceDate, c.PriceAFVAT, c.PlateNo, c.Price, c.DeliveryDate, c.WarrantyExpiresDate, c.DeliveryStatus, c.ConfirmDate, c.ConfirmBy, c.CreatedDate, c.CreatedBy, c.LogLUDateTime, c.LogLUBy, c.OS_HDDT_InvoiceLink, c.OS_HDDT_InvoiceCode }).ToListAsync();
            return Results.Ok(new { d.DealNo, d.DealNoUser, d.DealerCode, d.DealDate, d.CustomerCodeBuyer, d.CustomerCodeDriver, d.CustomerCodeHolder, d.SalesType, d.FlagPDI, d.CtmCareFlag, count = cars.Count, cars, total = cars.Sum(x => x.PriceAFVAT),
                // #1459 §12: cùng gap #1458 — nguồn `dlsd.*` còn 9 cột nữa mà màn CHI TIẾT (đáng lẽ đủ nhất) cũng thiếu.
                d.DlrContractNo, d.BankCode, d.BankName, d.PmtType, d.FlagInitDeal, d.CtmCareUpdDate, d.CtmCareUpdBy, d.CtmCareRemark,
                d.ReasonNotPDI, d.DealerCodeBuyer, d.SalesManCode,
                d.CreatedDate, d.CreatedBy, d.LogLUDateTime, d.LogLUBy });   // #1364 & #Round 128 §12
        }).RequireAuthorization();


        app.MapPost("/api/dealerdeals/{no}/delete", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_DealerSalesDealNotFound", dealNo = no });
            var dtls = await db.DealerDealDetails.Where(c => c.OrgId == t.OrgId && c.DealId == d.Id).ToListAsync();
            if (dtls.Any(c => c.DeliveryStatus == "A" || c.DeliveryStatus == "F"))
                return Results.BadRequest(new { error = "DealerSalesDealDelete_CarDeliveried" });
            db.DealerDealDetails.RemoveRange(dtls);
            db.DealerDeals.Remove(d);
            await db.SaveChangesAsync();
            return Results.Ok(new { dealNo = no, deleted = true });
        }).RequireAuthorization();


        // Sửa hàng loạt KH mua/lái/đứng tên trên các GD bán lẻ đã lập (port 1:1 FrmEditDeal_KHGD, 2010.HTC/SalesDealer)
        // Re-verify: guard CHUNG RBAC+FlagInitDeal (Biz.HTC.WH.My.cs, cùng cụm #5301/#5364) + mỗi mã KH gửi lên
        // phải tồn tại trong DLS_DealerCustomer (DealerCustomer) — cả 3 field đều thiếu guard trước đây.
        app.MapPost("/api/dealerdeals/edit-khgd", async (EditDealKhgdDto dto, AppDbContext db, ITenantContext t, string? flagDirect) =>
        {
            if (flagDirect == "0") return Results.BadRequest(new { error = "Chỉ người dùng HTC trực tiếp (FlagDirect='1') được sửa thông tin giao dịch." });
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DealNo)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu được thay đổi" });

            var custCodes = rows.SelectMany(r => new[] { r.CustomerCodeBuyer, r.CustomerCodeHolder, r.CustomerCodeDriver })
                .Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c!.Trim()).ToHashSet();
            var validCusts = (await db.DealerCustomers.Where(x => x.OrgId == t.OrgId && custCodes.Contains(x.CustomerCode)).Select(x => x.CustomerCode).ToListAsync()).ToHashSet();
            var invalidCust = custCodes.Except(validCusts).ToList();
            if (invalidCust.Count > 0) return Results.BadRequest(new { error = $"Khách hàng không tồn tại: {string.Join(", ", invalidCust.Take(10))}." });

            int updated = 0; var notFound = new List<string>(); var locked = new List<string>();
            foreach (var r in rows)
            {
                var no = r.DealNo!.Trim();
                var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
                if (d is null) { notFound.Add(no); continue; }
                if (DealLocked(d)) { locked.Add(no); continue; }
                if (r.CustomerCodeBuyer is not null) d.CustomerCodeBuyer = r.CustomerCodeBuyer;
                d.CustomerCodeHolder = r.CustomerCodeHolder;
                d.CustomerCodeDriver = r.CustomerCodeDriver;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20), locked = locked.Distinct().Take(20) });
        }).RequireAuthorization();


        // Sửa kiểu bán lẻ hàng loạt (port 1:1 FrmEditDeal_SalesType/DealerSalesDealUpdateSalesTypeMulti gốc)
        // Re-verify: guard CHUNG RBAC+FlagInitDeal + mySalesType_CheckSalesType (SalesType mới phải tồn tại+Active
        // trong Mst_DealerSalesType) — đều thiếu trước đây.
        app.MapPost("/api/dealerdeals/edit-salestype", async (EditDealSalesTypeDto dto, AppDbContext db, ITenantContext t, string? flagDirect) =>
        {
            if (flagDirect == "0") return Results.BadRequest(new { error = "Chỉ người dùng HTC trực tiếp (FlagDirect='1') được sửa thông tin giao dịch." });
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DealNo) && !string.IsNullOrWhiteSpace(r.SalesType)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu được thay đổi" });

            var types = rows.Select(r => r.SalesType!.Trim().ToUpperInvariant()).ToHashSet();
            var validTypes = (await db.MstDealerSalesTypes.Where(x => x.OrgId == t.OrgId && types.Contains(x.SalesType) && x.FlagActive == "1").Select(x => x.SalesType).ToListAsync()).ToHashSet();
            var invalidTypes = types.Except(validTypes).ToList();
            if (invalidTypes.Count > 0) return Results.BadRequest(new { error = $"Kiểu bán không tồn tại hoặc ngừng hoạt động: {string.Join(", ", invalidTypes)}." });

            int updated = 0; var notFound = new List<string>(); var locked = new List<string>();
            foreach (var r in rows)
            {
                var no = r.DealNo!.Trim();
                var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
                if (d is null) { notFound.Add(no); continue; }
                if (DealLocked(d)) { locked.Add(no); continue; }
                d.SalesType = r.SalesType!.Trim().ToUpperInvariant();
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20), locked = locked.Distinct().Take(20) });
        }).RequireAuthorization();


        // ===== 🔴 #196 DUYỆT KIỂM CHỨNG BÁN LẺ — `OSHCC_DLS_Deal_UpdCtmCareFlagX_New20260805` =====
        // Nguồn: `TERP.BizHTC/HCC/BizHTC.HCC.cs` — hàm mới ở **3654**, call-site đã repoint (3398).
        //
        // 🔴 BƯỚC 3B — HÀM NÀY **CHỈ CÓ TRÊN MÁY 150**:
        //   So đúng cặp `.Release.2025` ↔ `.Release.2025` (đúng luật `C0-ducentesimusoctogesimustertius`):
        //   laptop `HCC/BizHTC.HCC.cs` 3651 dòng · máy 150 **3982 dòng (+331)**; bản 150 có thêm nguyên hàm
        //   `..._New20260805` ("Nâng cấp Call sang Membership tạo hội viên khi Duyệt kiểm chứng bán lẻ", 2026-08-05)
        //   và ĐỔI call-site sang gọi nó. Bản laptop vẫn gọi `OSHCC_DLS_Deal_UpdCtmCareFlagX` cũ.
        //   `BizHTC.Common.cs` trên 150 cũng có thêm 8 biến cấu hình `_strUrlAPI_Loyalty*` phục vụ đúng hàm này.
        //   ⇒ canonical cho cụm HCC = **máy 150**. (Ngược với #195, nơi canonical là laptop — mỗi FILE một chiều.)
        //
        // SÁU GUARD của nguồn, đúng thứ tự:
        //  1. Deal phải TỒN TẠI (`myDealerSales_CheckDeal(..., Flag.Yes, "")`).
        //  2. `CtmCareFlag` đang `Flag.Active` ⇒ lỗi `..._InvalidCtmCareFlag` (đã kiểm chứng rồi, không làm lại).
        //  3. `DealerCodeBuyer` CÓ giá trị ⇒ lỗi `..._CannotUpdateDealWithAnotherDealer` (bán sang đại lý khác).
        //  4. `DLS_DealDetail` phải có ít nhất 1 dòng ⇒ `..._TableDetailNotBlank`.
        //  5. TỪNG dòng chi tiết: `CusInvoiceNo` ≠ rỗng · `CusInvoiceDate` ≠ null · `PlateNo` ≠ rỗng
        //     (ba mã lỗi riêng: `..._CusInvoiceNoNotNull` / `..._CusInvoiceDateNotNull` / `..._PlateNoNotNull`).
        //  6. `DLS_DealAttachFile` phải có ít nhất 1 dòng **`DlsFileType = 'BILL'`** — nguồn ghi chú thẳng:
        //     *"Phải có ảnh hóa đơn mới được kiểm chứng 20180313"* ⇒ `..._TableAttachNotBlank`.
        // GHI: `CtmCareFlag = "1"`, `CtmCareUpdDate`, `CtmCareUpdBy`, `CtmCareRemark` (ghi `_dbMain` và `_dbWH`).
        //
        // ⚠️ NỢ (không bịa): sau khi ghi, nguồn dựng một câu SQL gộp 6 bảng
        //   (`DLS_Deal` × `DLS_DealerCustomer` × `Dls_DealDetail` × `Car_Car` × `Mst_CarModel`) rồi **gọi API Loyalty**
        //   `Crd_Member_AddAndApprByDMS` để tạo + duyệt hội viên. MiniHTC chưa có tầng gọi API ngoài ⇒ endpoint này
        //   TRẢ VỀ sẵn `loyaltyPayload` đúng các trường nguồn map (kể cả **đảo giới tính**: nguồn `Gender='0'` (Nam)
        //   ⇒ gửi `MemberGender='1'`) để tầng tích hợp dùng, và ghi nợ phần gọi HTTP thật.
        app.MapPost("/api/dealerdeals/{no}/verify-ctmcare", async (string no, VerifyCtmCareDto dto,
            AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim();
            var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
            if (d is null) return Results.NotFound(new { no });                                  // guard 1

            if ((d.CtmCareFlag ?? "") == "1")                                                    // guard 2
                return Results.BadRequest(new { error = "Hợp đồng đã được kiểm chứng rồi.", dealNo = no });

            if (!string.IsNullOrWhiteSpace(d.DealerCodeBuyer))                                   // guard 3
                return Results.BadRequest(new { error = "Hợp đồng bán cho đại lý khác — không kiểm chứng được.", dealerCodeBuyer = d.DealerCodeBuyer });

            var lines = await db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && x.DealId == d.Id).ToListAsync();
            if (lines.Count == 0)                                                                // guard 4
                return Results.BadRequest(new { error = "Hợp đồng chưa có dòng chi tiết." });

            foreach (var l in lines)                                                             // guard 5
            {
                if (string.IsNullOrWhiteSpace(l.CusInvoiceNo))
                    return Results.BadRequest(new { error = "Chưa có số hoá đơn khách hàng.", carId = l.CarId });
                if (l.CusInvoiceDate is null)
                    return Results.BadRequest(new { error = "Chưa có ngày hoá đơn khách hàng.", carId = l.CarId });
                if (string.IsNullOrWhiteSpace(l.PlateNo))
                    return Results.BadRequest(new { error = "Chưa có biển số xe.", carId = l.CarId });
            }

            // guard 6 — phải có ảnh hoá đơn ("BILL") mới được kiểm chứng.
            var hasBill = await db.DlsDealAttachFiles
                .AnyAsync(x => x.OrgId == t.OrgId && x.DealNo == no && x.DlsFileType == "BILL");
            if (!hasBill)
                return Results.BadRequest(new { error = "Chưa đính kèm ảnh hoá đơn (DlsFileType = 'BILL') — không kiểm chứng được." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            d.CtmCareFlag = "1";
            d.CtmCareUpdDate = now; d.CtmCareUpdBy = who;
            d.CtmCareRemark = (dto.Remark ?? "").Trim();
            await db.SaveChangesAsync();

            // Dữ liệu hội viên đúng phép map của nguồn — CHƯA gọi API (ghi nợ tầng tích hợp Loyalty).
            //
            // 🔴 #273 ĐỐI CHIẾU LẠI TỪNG TRƯỜNG với `objCrd_Member` của nguồn (`BizHTC.HCC.cs:3895-3915` —
            //   đọc được nhờ cách so 2 máy xác lập ở #269-#272). Nguồn gán **20 trường**, port cũ mới có 16
            //   ⇒ **THIẾU 6**: `VIN` · `ModelCode` · `ModelName` · `WarrantyExpiryDate` · `MemberActiveDate` ·
            //   `RegistrationDate`.
            //
            // 🔴 `RegistrationDate` và `MemberActiveDate` LẤY CÙNG MỘT CỘT `ddd.DeliveryDate` — nguồn select nó
            //   HAI LẦN với hai alias (`:3864-3865`). Không phải chép nhầm: hội viên **đăng ký và có hiệu lực**
            //   cùng thời điểm giao xe. Thiếu một trong hai thì bên Loyalty mất mốc tính kỳ.
            // ⚠️ Nguồn join `Car_Car cc on ddd.CarId = cc.CarId` rồi lấy `cc.VIN`/`cc.ModelCode` ⇒ ở nguồn
            //   `CarId` **KHÁC** VIN. MiniHTC lưu VIN ngay trong `DealerDealDetail.CarId` nên phép join co lại
            //   thành tra `CarVinMaster` theo VIN; tra không ra thì để `vin = CarId`, `modelCode/modelName = null`
            //   — **KHÔNG bịa giá trị**.
            // ⚠️ `carId` không có trong payload nguồn (nguồn chỉ dùng nó để join) — giữ lại, đánh dấu là trường THÊM.
            var cust = await db.DealerCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CustomerCode == d.CustomerCodeBuyer);

            var carIds = lines.Select(x => x.CarId).Distinct().ToList();
            var vinRows = await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && carIds.Contains(v.VIN)).ToListAsync();
            var vinMap = vinRows.GroupBy(v => v.VIN).ToDictionary(g => g.Key, g => g.First());
            var modelCodes = vinRows.Where(v => v.ModelCode != null).Select(v => v.ModelCode!).Distinct().ToList();
            var modelRows = await db.CarModelStds.Where(m => m.OrgId == t.OrgId && modelCodes.Contains(m.ModelCode)).ToListAsync();
            var modelMap = modelRows.GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);

            var loyaltyPayload = lines.Select(l =>
            {
                var cv = vinMap.TryGetValue(l.CarId, out var v) ? v : null;
                var mCode = cv?.ModelCode;
                return new
                {
                    dealNo = d.DealNo,
                    customerCode = d.CustomerCodeBuyer,
                    memberName = cust?.FullName,
                    phoneNo = cust?.PhoneNo,
                    memberGender = (cust?.Gender ?? "") == "0" ? "1" : "0",   // 🔴 nguồn ĐẢO cờ giới tính, giữ nguyên
                    dateOfBirth = cust?.DateOfBirth,
                    provinceCode = cust?.ProvinceCode,
                    districtCode = cust?.DistrictCode,
                    memAddress = cust?.Address,
                    idCardNo = cust?.IDCardNo,
                    carId = l.CarId,                                          // trường THÊM của port, nguồn không gửi
                    carNo = l.PlateNo,
                    vin = cv?.VIN ?? l.CarId,                                 // #273 cc.VIN
                    tradeMarkCode = "HYUNDAI",                                // nguồn ghi CỨNG
                    modelCode = mCode,                                        // #273 cc.ModelCode
                    modelName = mCode != null && modelMap.TryGetValue(mCode, out var mn) ? mn : null, // #273 mcm.ModelName
                    dlCodeRegis = d.DealerCode,
                    warrantyExpiryDate = l.WarrantyExpiresDate,               // #273 ddd.WarrantyExpiresDate
                    memberActiveDate = l.DeliveryDate,                        // #273 ddd.DeliveryDate (alias 1)
                    registrationDate = l.DeliveryDate,                        // #273 ddd.DeliveryDate (alias 2 — CÙNG cột)
                    invoiceDate = l.CusInvoiceDate,
                };
            }).ToList();

            return Results.Ok(new { d.DealNo, ctmCareFlag = d.CtmCareFlag, d.CtmCareUpdDate, d.CtmCareUpdBy, d.CtmCareRemark,
                detailRows = lines.Count, loyaltyPayload,
                note = "Chưa gọi API Loyalty Crd_Member_AddAndApprByDMS — MiniHTC chưa có tầng gọi API ngoài (nợ)." });
        }).RequireAuthorization();


        // Sửa cờ kiểm chứng CSKH hàng loạt (port 1:1 FrmEditDeal_KiemChung/DealerSalesDealUpdateCtmCareInfoMulti gốc)
        app.MapPost("/api/dealerdeals/edit-ctmcare", async (EditDealCtmCareDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DealNo)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu được thay đổi" });
            int updated = 0; var notFound = new List<string>();
            foreach (var r in rows)
            {
                var no = r.DealNo!.Trim();
                var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
                if (d is null) { notFound.Add(no); continue; }
                d.CtmCareFlag = r.CtmCareFlag;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // Sửa biển số xe hàng loạt (port 1:1 FrmEditDeal_PlateNo/DealerSalesDealUpdatePlateNoMulti gốc) — khóa theo (DealNo, CarId)
        // Re-verify: guard CHUNG RBAC+FlagInitDeal + myCar_CheckCar (xe phải tồn tại+Active) — đều thiếu trước đây.
        app.MapPost("/api/dealerdeals/edit-platenumber", async (EditDealPlateNoDto dto, AppDbContext db, ITenantContext t, string? flagDirect) =>
        {
            if (flagDirect == "0") return Results.BadRequest(new { error = "Chỉ người dùng HTC trực tiếp (FlagDirect='1') được sửa thông tin giao dịch." });
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DealNo) && !string.IsNullOrWhiteSpace(r.CarId)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu được thay đổi" });

            var carIds = rows.Select(r => r.CarId!.Trim()).ToHashSet();
            var cars = (await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && x.CarId != null && carIds.Contains(x.CarId!)).ToListAsync())
                .ToDictionary(x => x.CarId!);
            var invalidCars = carIds.Where(c => !cars.TryGetValue(c, out var car) || car.FlagActive == "0").ToList();
            if (invalidCars.Count > 0) return Results.BadRequest(new { error = $"Xe không tồn tại hoặc ngừng hoạt động: {string.Join(", ", invalidCars.Take(10))}." });

            int updated = 0; var notFound = new List<string>(); var locked = new List<string>();
            foreach (var r in rows)
            {
                var no = r.DealNo!.Trim(); var carId = r.CarId!.Trim();
                var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
                if (d is null) { notFound.Add(no); continue; }
                if (DealLocked(d)) { locked.Add(no); continue; }
                var line = await db.DealerDealDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealId == d.Id && x.CarId == carId);
                if (line is null) { notFound.Add($"{no}/{carId}"); continue; }
                line.PlateNo = r.PlateNo;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20), locked = locked.Distinct().Take(20) });
        }).RequireAuthorization();


        // ===== #B08 TÌM XE ĐỂ BÁN CHO ĐẠI LÝ (port 1:1 FrmSearchCarForDealer, 2010.HTC/SalesDealer) =====
        // Trace twin LIVE (đọc WS TRƯỚC): `btnQuery_Click` (:150) → `DealerService.SearchCarToSellToDealer`
        //   (`DealerService.cs:1600`) → WS `DealerSalesDealGet_Car` (`WSHTC.asmx.cs:25421`)
        //   → **`_biz.DealerSalesDealGet_Car_New20181115`** (`BizHTC.DealerSales.cs:3326`).
        // ✅ grep `ws.` / `WSNM` trọn thân hàm ⇒ KHÔNG gọi WS ngoài (luật C0-…tertius).
        // 🔴 HAI BIẾN THỂ CÙNG MỘT WS, khác **HÌNH DẠNG BỘ LỌC VIN** (luật C0-…quartus):
        //   · `SearchCarToSellToDealer`        → `GenLikeCondition(vin)`     = MỘT giá trị, LIKE
        //   · `SearchCarToSellToDealer_ListVIN`→ `GenContainsCondition(vin)` = DANH SÁCH VIN, IN
        //   ⇒ endpoint nhận `vin` (một, LIKE) **hoặc** `vins` (nhiều, khớp tuyệt đối).

        // ===== #B10 TÌM XE ĐỂ LÀM PDI (port 1:1 FrmSearchCarForPDI, 2010.HTC/SalesDealer) =====
        // Trace twin LIVE (đọc WS TRƯỚC): `DealerService.SearchCarToPDI` → WS `SearchCarToPDI`
        //   (`WSHTC.asmx.cs:84668`) → **`_biz.SearchCarToPDI`** (`BizHTC.DealerSales.cs:3679`).
        // 🔴 HÌNH DẠNG BỘ LỌC — bốn ô, BA hình dạng khác nhau (đọc `Gen*Condition`, không đoán theo tên):
        //   · `dealerCodeBuyer` → `GenEqualCondition2` ⇒ **"=" tuyệt đối**
        //   · `modelCode`       → `GenEqualCondition2` ⇒ **"=" tuyệt đối**
        //   · `vin`             → `GenLikeCondition`   ⇒ **LIKE %…%**
        //   · `dlrContractNo`   → `GenEqualCondition`  ⇒ **"=" tuyệt đối**
        //   · `isInStock`       → `GenEqualCondition2(Flag.Active)` gán vào `strDLSDDFlagCurrentConditionList`
        //     ⇒ lại là **`DLS_DealDetail.FlagCurrent = '1'`**, KHÔNG phải tồn kho (giống bẫy ở #B08).
        // 🔴 HAI NHÁNH SQL HOÀN TOÀN KHÁC NHAU tuỳ `dlrContractNo` có hay không (`:3749` vs `:3861`):
        //   · CÓ số hợp đồng → nối thêm `Dlr_ContractDtl` + `Dlr_Contract`, trả `DlrContractNo`/`DDCFullName`/
        //     `DlvExpectedDate` THẬT, và **tự thêm guard `dc.DlrCtrStatus = TConst.Stage.Approved` ("A")**
        //     — guard này CHỈ tồn tại ở nhánh này (`:3837`).
        //   · KHÔNG có → truy vấn gọn hơn, ba cột kia trả **chuỗi RỖNG** (nguồn `select '' DlrContractNo`…).

        // ===== #B11 SỬA DÒNG XE TRÊN GIAO DỊCH BÁN (port 1:1 FrmMngDeal — 2 nút sửa) =====
        // Trace twin LIVE (đọc WS TRƯỚC):
        //   `DealerService.UpdateNormalInfoDealDetail` (:1384) → WS `DealerSalesDealDetailUpdate_NormalInfo`
        //     → **`_biz.…_NormalInfo_New20181119`** (`Biz.HTC.WH.cs:94997`)
        //   `DealerService.UpdateDeliveryDateDealDetail` (:1434) → WS `…_DeliveryDate`
        //     → **`_biz.…_DeliveryDate_New20181119`** (`Biz.HTC.WH.cs:95592`)
        // Khoá nghiệp vụ của CẢ HAI = cặp (`DealNo`, `CarId`).

        // --- 1) Sửa BIỂN SỐ (NormalInfo) ---
        app.MapPost("/api/deals/{dealNo}/cars/{carId}/plateno", async (
            string dealNo, string carId, DealDetailPlateNoDto dto, AppDbContext db, ITenantContext t) =>
        {
            var no = dealNo.Trim().ToUpperInvariant();
            var cid = carId.Trim().ToUpperInvariant();
            // `..._InvalidPlateNo` — nguồn chặn biển số rỗng.
            if (string.IsNullOrWhiteSpace(dto.PlateNo)) return Results.BadRequest(new { error = "Biển số không hợp lệ." });
            var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
            if (d is null) return Results.NotFound(new { dealNo = no });
            var line = await db.DealerDealDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealId == d.Id && x.CarId == cid);
            if (line is null) return Results.NotFound(new { dealNo = no, carId = cid });

            // `Car_Car_CheckDB(..., strCDODConfirmStatusListToCheck = TConst.Stage.Finished)`
            //   -- chú thích nguồn: "Đại lý phải đã Nhập xe."  (Stage.Finished = "F")
            var vinOfLine = line.VIN ?? line.CarId;
            var inStorage = await db.DeliveryOrderCars.AnyAsync(c => c.OrgId == t.OrgId && c.Vin == vinOfLine && c.ConfirmStatus == "F");
            if (!inStorage) return Results.BadRequest(new { error = $"Xe {vinOfLine} đại lý chưa nhập kho (ConfirmStatus phải = 'F')." });

            // `myCommon_CheckDealer(..., Flag.Active, Flag.Active)` — đại lý của giao dịch phải tồn tại & hoạt động.
            var dealer = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == d.DealerCode);
            if (dealer is null) return Results.BadRequest(new { error = $"Đại lý {d.DealerCode} không tồn tại." });
            if ((dealer.FlagActive ?? dealer.Status) == "0") return Results.BadRequest(new { error = $"Đại lý {d.DealerCode} đang ngưng hoạt động." });
            // ⚠️ `myCommon_CheckAccessDealerData(BUCode)` — tầng ability BUPattern, nợ chung fleet.

            // 🔴 GUARD CỐT LÕI mà port cũ không có: `CtmCareFlag = TConst.Flag.Active` ("1") ⇒ CẤM sửa biển số.
            //    Nguyên văn thông điệp nguồn (Biz.HTC.WH.cs:95229): "Đã kiểm chứng, không được nhập (sửa) biển số".
            if (d.CtmCareFlag == "1")
                return Results.BadRequest(new { error = "Đã kiểm chứng, không được nhập (sửa) biển số", dealNo = no, ctmCareFlag = d.CtmCareFlag });

            // ===== #B14 CẢNH BÁO TRÙNG BIỂN SỐ (port `FrmMngDeal.cs:853-885` + `GetDealDetailByPlateNo` :2443) =====
            // Luật nguồn: **chỉ chạy khi người dùng KHÔNG phải HTC** (`if (!MasterInit.Instance.IsHTC())`), tức phía
            // ĐẠI LÝ. Tra mọi dòng đang mang biển số này (lọc kèm `FlagInitDeal = "0"` do client hardcode); nếu cặp
            // (`DealNo`, `CarId`) hiện tại **không nằm trong** kết quả (tức biển số thực sự đổi sang xe khác) thì hỏi:
            //   "Biển số '{plateNo}' đã được gắn cho xe '{danh sách CarId};…'. Bạn có chắc chắn muốn cập nhật…?"
            // ⚠️ Ở nguồn đây là **MessageBox phía CLIENT** (chọn No thì `return`, không gọi service). Chuyển sang
            //    server nên phải có cờ xác nhận — đây là **chuyển vị trí có nhãn**, không phải luật mới.
            var newPlate = dto.PlateNo.Trim();
            if (!dto.IsHTC)                                        // `!MasterInit.Instance.IsHTC()`
            {
                var dupLines = await (
                    from f in db.DealerDealDetails.Where(f => f.OrgId == t.OrgId && f.PlateNo == newPlate)
                    join z in db.DealerDeals.Where(z => z.OrgId == t.OrgId && z.FlagInitDeal == "0")
                         on f.DealId equals z.Id
                    select new { f.CarId, DealNo = z.DealNo }).ToListAsync();
                // "Nếu biển số không thay đổi thì bỏ qua" — cặp (DealNo, CarId) hiện tại đã có trong kết quả.
                var isSameCar = dupLines.Any(x => x.DealNo == no && x.CarId == cid);
                if (dupLines.Count > 0 && !isSameCar && !dto.ConfirmDuplicatePlateNo)
                {
                    var carDup = string.Join(";", dupLines.Select(x => x.CarId).Distinct());
                    return Results.BadRequest(new
                    {
                        error = $"Biển số '{newPlate}' đã được gắn cho xe '{carDup}'. Bạn có chắc chắn muốn cập nhật biển số này cho xe {cid}?",
                        needConfirm = true, plateNo = newPlate, duplicatedCarIds = carDup, duplicates = dupLines
                    });
                }
            }

            // `alColumnEffective` chỉ có ĐÚNG MỘT cột: PlateNo (:95246).
            line.PlateNo = newPlate;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                dealNo = no, carId = cid, line.PlateNo,
                // ⚠️ NỢ: sau khi lưu, nguồn gọi WS NGOÀI của hệ dịch vụ (`_strConfig_OS_URLWSCarSv`) đẩy thông tin
                //    người mua/người đứng tên sang CarSv; lỗi chỉ `SetWarning` (KHÔNG chặn lưu). MiniHTC chưa có tầng đó.
                carSvPushNote = "NỢ: nguồn đẩy thông tin KH sang WS CarSv sau khi lưu (lỗi chỉ cảnh báo, không chặn) — chưa port."
            });
        }).RequireAuthorization();


        // --- 2) Xác nhận / sửa NGÀY GIAO XE (DeliveryDate) ---
        app.MapPost("/api/deals/{dealNo}/cars/{carId}/deliverydate", async (
            string dealNo, string carId, DealDetailDeliveryDateDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = dealNo.Trim().ToUpperInvariant();
            var cid = carId.Trim().ToUpperInvariant();
            var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
            if (d is null) return Results.NotFound(new { dealNo = no });
            var line = await db.DealerDealDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealId == d.Id && x.CarId == cid);
            if (line is null) return Results.NotFound(new { dealNo = no, carId = cid });

            var vinOfLine = line.VIN ?? line.CarId;
            var inStorage = await db.DeliveryOrderCars.AnyAsync(c => c.OrgId == t.OrgId && c.Vin == vinOfLine && c.ConfirmStatus == "F");
            if (!inStorage) return Results.BadRequest(new { error = $"Xe {vinOfLine} đại lý chưa nhập kho (ConfirmStatus phải = 'F')." });

            // 🔴 "Check SellToDealer" (:95706-95714): `DLSDDealerCodeBuyer` CÓ giá trị ⇒ ném
            //    `..._CannotUpdateDealWithAnotherDealer`. Nghĩa là **KHÔNG được sửa ngày giao của giao dịch
            //    bán buôn ĐL→ĐL** — chỉ giao dịch bán lẻ cho khách mới được.
            if (!string.IsNullOrWhiteSpace(d.DealerCodeBuyer))
                return Results.BadRequest(new { error = "Không sửa được ngày giao của giao dịch bán cho đại lý khác.", dealerCodeBuyer = d.DealerCodeBuyer });

            var dealer = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == d.DealerCode);
            if (dealer is null) return Results.BadRequest(new { error = $"Đại lý {d.DealerCode} không tồn tại." });
            if ((dealer.FlagActive ?? dealer.Status) == "0") return Results.BadRequest(new { error = $"Đại lý {d.DealerCode} đang ngưng hoạt động." });

            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var oldDate = line.DeliveryDate;
            // `bDeliveryConfirm` = client gửi ngày (form: rỗng ⇒ chuỗi ""), tức đây là lượt XÁC NHẬN giao.
            var bDeliveryConfirm = dto.DeliveryDate is not null;
            // `bConfirmFirstTime` = confirm && DeliveryStatus == Stage.Pending ("P")
            var bConfirmFirstTime = bDeliveryConfirm && line.DeliveryStatus == "P";
            // `bConfirmOrReconfirm` = confirm && ( "P"  ||  ("A" && ngày MỚI khác ngày CŨ) )
            var bConfirmOrReconfirm = bDeliveryConfirm &&
                (line.DeliveryStatus == "P" || (line.DeliveryStatus == "A" && oldDate != dto.DeliveryDate));

            if (bConfirmOrReconfirm)
            {
                // 4 cột của `alColumnEffective` (:95744-95747).
                line.DeliveryDate = dto.DeliveryDate;
                line.DeliveryStatus = "A";            // TConst.Stage.Approved
                line.ConfirmDate = now;
                line.ConfirmBy = who;
            }

            int hmcRows = 0;
            if (bConfirmFirstTime)
            {
                // 🔴 CHỈ lần xác nhận ĐẦU TIÊN mới có hai side-effect này (nhánh `bConfirmFirstTime`, :95770+):
                //   (a) `Car_Car.SellStatus = TConst.Stage.Finished` ("F") — xe chuyển sang trạng thái ĐÃ BÁN;
                //   (b) sinh `HMC_Report` với `DeliveryType = TConst.HTCConst.HMCRpt_DeliveryToEndUser` = **"001A"**.
                var car = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN == vinOfLine);
                if (car is not null) car.SellStatus = "F";
                var contents = BuildHmcPerformContents(d.DealerCode, dto.DeliveryDate ?? now, vinOfLine, "001A", d.SalesType, now);
                db.HmcReports.Add(new HmcReport { OrgId = t.OrgId, DealerCode = d.DealerCode, DealNo = no,
                    CarId = cid, VIN = vinOfLine, DeliveryType = "001A", SalesType = d.SalesType,
                    PerformDate = dto.DeliveryDate ?? now, CreatedDate = now, CreatedBy = who, PerformContents = contents });
                hmcRows = 1;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                dealNo = no, carId = cid, line.DeliveryDate, line.DeliveryStatus, line.ConfirmDate, line.ConfirmBy,
                bDeliveryConfirm, bConfirmFirstTime, bConfirmOrReconfirm, hmcReportRows = hmcRows,
                sellStatusSetToFinished = bConfirmFirstTime
            });
        }).RequireAuthorization();

        app.MapGet("/api/dealerdeals/cars-to-pdi", async (
            AppDbContext db, ITenantContext t,
            string? dealerCodeBuyer, string? vin, string? modelCode, string? dlrContractNo, string? inStock, string? buPattern) =>
        {
            var buyerKey = string.IsNullOrWhiteSpace(dealerCodeBuyer) ? null : dealerCodeBuyer.Trim().ToUpperInvariant();
            var vinKey = string.IsNullOrWhiteSpace(vin) ? null : vin.Trim().ToUpperInvariant();
            var modelKey = string.IsNullOrWhiteSpace(modelCode) ? null : modelCode.Trim().ToUpperInvariant();
            var ctrKey = string.IsNullOrWhiteSpace(dlrContractNo) ? null : dlrContractNo.Trim().ToUpperInvariant();
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var hasContract = ctrKey is not null;

            // `from DLS_Deal dlsd inner join Mst_Dealer md on dlsd.DealerCodeBuyer = md.DealerCode and BUCode like …`
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId && d.DealerCodeBuyer != null && d.DealerCodeBuyer != "").AsNoTracking().ToListAsync();
            if (buyerKey is not null) deals = deals.Where(d => d.DealerCodeBuyer == buyerKey).ToList();     // "=" tuyệt đối
            int droppedByDealerJoin = 0;
            deals = deals.Where(d =>
            {
                var dl = dealers.FirstOrDefault(x => x.DealerCode == d.DealerCodeBuyer);
                if (dl is null) { droppedByDealerJoin++; return false; }                    // nối TRONG ⇒ mất dòng
                if (pattern is not null && !(dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)) { droppedByDealerJoin++; return false; }
                return true;
            }).ToList();

            var dealIds = deals.Select(d => d.Id).ToList();
            var details = await db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && dealIds.Contains(x.DealId)).AsNoTracking().ToListAsync();
            // ô tick "còn trong kho" ⇒ `dlsdd.FlagCurrent = '1'` (Flag.Active) — lại là cột FlagCurrent.
            if (inStock == "1" || inStock == "true") details = details.Where(x => x.FlagCurrent == "1").ToList();

            // MiniHTC không có `Car_Car`; `DealerDealDetail.CarId` chính là VIN (ghi rõ ở entity) ⇒ nối thẳng Car_VIN.
            var carIds = details.Select(x => x.CarId).Distinct().ToList();
            var carsVin = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && carIds.Contains(c.VIN)).AsNoTracking().ToListAsync();
            // `inner join Car_DeliveryOrderDetail cdod on cc.CarId = cdod.CarId and cdod.ConfirmStatus = 'F'`
            //   -- chú thích nguồn: "Đại lý đã nhập Kho."  (Stage.Finished = "F")
            var confirmedVins = (await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && c.ConfirmStatus == "F" && carIds.Contains(c.Vin))
                .Select(c => c.Vin).ToListAsync()).ToHashSet();

            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync();
            var ctrDtls = hasContract
                ? await db.DlrContractDetails.Where(x => x.OrgId == t.OrgId && x.DlrContractNo == ctrKey).AsNoTracking().ToListAsync()
                : new List<DlrContractDetail>();
            var contracts = hasContract
                ? await db.DlrContracts.Where(c => c.OrgId == t.OrgId && c.DlrContractNo == ctrKey).AsNoTracking().ToListAsync()
                : new List<DlrContract>();
            var dealerCustomers = hasContract
                ? await db.DealerCustomers.Where(c => c.OrgId == t.OrgId).Select(c => new { c.CustomerCode, c.FullName }).ToListAsync()
                : null;

            var items = new List<object>();
            int droppedNoCar = 0, droppedNotInStorage = 0, droppedNoContractDtl = 0, droppedCtrNotApproved = 0;
            var seen = new HashSet<string>();                                   // `select distinct`
            foreach (var d in details)
            {
                var cv = carsVin.FirstOrDefault(c => c.VIN == d.CarId);
                if (cv is null) { droppedNoCar++; continue; }                   // inner join Car_Car/Car_VIN
                if (!confirmedVins.Contains(d.CarId)) { droppedNotInStorage++; continue; }
                if (vinKey is not null && !cv.VIN.ToUpperInvariant().Contains(vinKey)) continue;          // LIKE
                if (modelKey is not null && !string.Equals(cv.ModelCode, modelKey, StringComparison.OrdinalIgnoreCase)) continue;  // "="

                string? outCtrNo = null, outFullName = null; DateTime? outDlvExpected = null;
                if (hasContract)
                {
                    // `inner join Dlr_ContractDtl dcd on cc.ModelCode = dcd.ModelCode and cc.SpecCode = dcd.SpecCode
                    //  and **cv.ColorCode** = dcd.ColorCode` — chú thích nguồn (20210909, ToanNH): màu lấy theo màu
                    // của VIN vì khi map VIN có luật bỏ qua màu, còn hợp đồng lại tạo theo màu của VIN.
                    var dcd = ctrDtls.FirstOrDefault(x => x.ModelCode == cv.ModelCode && x.SpecCode == cv.SpecCode && x.ColorCode == cv.ColorCode);
                    if (dcd is null) { droppedNoContractDtl++; continue; }
                    var dc = contracts.FirstOrDefault(x => x.DlrContractNo == dcd.DlrContractNo);
                    // 🔴 Guard `dc.DlrCtrStatus = Stage.Approved` ("A") — nguồn CHỈ thêm khi có số hợp đồng (:3837).
                    if (dc is null || dc.Status != "A") { droppedCtrNotApproved++; continue; }
                    outCtrNo = dcd.DlrContractNo;
                    outDlvExpected = dcd.DlvExpectedDate;
                    outFullName = dealerCustomers?.FirstOrDefault(x => x.CustomerCode == dc.CustomerCode)?.FullName;
                }

                var key = $"{cv.VIN}|{outCtrNo}";
                if (!seen.Add(key)) continue;
                items.Add(new
                {
                    vin = cv.VIN, cvSpecCode = cv.SpecCode, cvModelCode = cv.ModelCode, cvColorCode = cv.ColorCode,
                    cvActualSpec = cv.ActualSpec,
                    cvActualSpecDescription = specs.FirstOrDefault(s => s.SpecCode == cv.ActualSpec)?.SpecDesc,
                    // Nhánh KHÔNG có số hợp đồng: nguồn trả **chuỗi rỗng** cho ba cột này, không phải null.
                    dlrContractNo = outCtrNo ?? "", ddcFullName = outFullName ?? "",
                    dlvExpectedDate = hasContract ? (object?)outDlvExpected : ""
                });
            }

            return Results.Ok(new
            {
                count = items.Count, items,
                branch = hasContract ? "CÓ số hợp đồng (nối Dlr_ContractDtl + guard DlrCtrStatus='A')" : "KHÔNG có số hợp đồng (3 cột hợp đồng trả rỗng)",
                filterShapes = new { dealerCodeBuyer = "=", modelCode = "=", vin = "LIKE", dlrContractNo = "=", inStock = "DLS_DealDetail.FlagCurrent='1'" },
                droppedByDealerJoin, droppedNoCar, droppedNotInStorage, droppedNoContractDtl, droppedCtrNotApproved,
                note = items.Count == 0 ? "Không có kết quả nào phù hợp điều kiện tìm kiếm" : null
            });
        }).RequireAuthorization();

        app.MapGet("/api/dealerdeals/cars-to-sell-to-dealer", async (
            AppDbContext db, ITenantContext t,
            string? carId, string? vin, string? vins, string? specCode, string? actualSpec, string? modelCode,
            string? dealerCodeBuyer, string? inStock, string? buPattern) =>
        {
            // 🔴 Ô "Spec" của form đi vào tham số **actualSpec**, KHÔNG phải specCode: form gọi
            //    `SearchCarToSellToDealer(carId, vin, "", spec, modelCode, …)` (FrmSearchCarForDealer.cs:150)
            //    trong khi chữ ký là `(cardId, vin, specCode, actualSpec, modelCode, …)`.
            //    Giữ cả hai tham số để không mất khả năng lọc, nhưng ghi rõ cái nào là của form.
            var vinList = string.IsNullOrWhiteSpace(vins)
                ? new List<string>()
                : vins.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                      .Select(v => v.ToUpperInvariant()).Distinct().ToList();

            // --- `#tbl_DLS_DealDetail_Filter` (BizHTC.DealerSales.cs:3437-3480) ---
            // `inner join Mst_Dealer md on dlsd.DealerCodeBuyer = md.DealerCode and md.BUCode like @strBUPatternOfUser`
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.DealerName, d.BUCode }).ToListAsync();

            var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId && d.DealerCodeBuyer != null).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(dealerCodeBuyer))
            {
                var k = dealerCodeBuyer.Trim().ToUpperInvariant();      // GenLikeCondition ⇒ LIKE '%…%'
                deals = deals.Where(d => (d.DealerCodeBuyer ?? "").ToUpperInvariant().Contains(k)).ToList();
            }
            // `inner join Mst_Dealer` — đại lý mua không có trong danh mục ⇒ dòng bị LOẠI (không phải left join).
            var dealIds = deals.Select(d => d.Id).ToList();
            var details = await db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && dealIds.Contains(x.DealId)).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(carId))
            {
                var k = carId.Trim().ToUpperInvariant();                 // GenLikeCondition ⇒ LIKE '%…%'
                details = details.Where(x => x.CarId.ToUpperInvariant().Contains(k)).ToList();
            }
            // 🔴 chkInStock ⇒ `strDLSDDFlagCurrentConditionList = GenEqualCondition(Flag.Yes)` = `FlagCurrent = '1'`
            //    (Flag.Yes = Flag.Active = "1", `Const.Main.cs:51-55`). Tên ô tick nói "InStock", cột là FlagCurrent.
            if (inStock == "1" || inStock == "true") details = details.Where(x => x.FlagCurrent == "1").ToList();

            // `inner join Car_VIN cv on cc.VIN = cv.VIN` — MiniHTC không có `Car_Car`, `DealerDealDetail.CarId`
            // chính là VIN (đã ghi ở entity: "CarId // VIN/CarID") ⇒ nối thẳng sang `CarVinMaster`.
            var carIds = details.Select(x => x.CarId).Distinct().ToList();
            var carsVin = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && carIds.Contains(c.VIN)).AsNoTracking().ToListAsync();
            // `inner join Car_DeliveryOrderDetail cdod on cc.CarId = cdod.CarId and cdod.ConfirmStatus = 'F'`
            //   -- chú thích của nguồn: "Đại lý đã nhập Kho".
            var doneVins = (await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && c.ConfirmStatus == "F" && carIds.Contains(c.Vin))
                .Select(c => c.Vin).ToListAsync()).ToHashSet();

            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync();

            // --- `#tblDlr_PDIRequest` + `#tblDlr_PDIRequestDtl` (:3486-3516) ---
            // RANK() OVER(PARTITION BY VIN ORDER BY dpr.ApprovedDate, dpr.DlrPDIReqNo DESC) rồi lấy Rank = '1';
            // guard: `dpr.DlrPDIReqStatus='A'` · `dc.DlrCtrStatus='A'` · `dcc.FlagCancel='0'` · `dcc.FlagDelivery='0'`.
            var pdiReqs = await db.DlrPdiRequests.Where(r => r.OrgId == t.OrgId && r.Status == "A")
                .Select(r => new { r.Id, r.DlrPdiReqNo, r.ApprovedDate }).ToListAsync();
            var pdiReqIds = pdiReqs.Select(r => r.Id).ToList();
            var pdiDtls = await db.DlrPdiRequestDetails
                .Where(d => d.OrgId == t.OrgId && pdiReqIds.Contains(d.DlrPdiReqId) && d.VIN != null && carIds.Contains(d.VIN!))
                .Select(d => new { d.DlrPdiReqId, d.VIN, d.CtrCarId, d.DlrContractNo }).ToListAsync();
            var ctrCars = await db.DlrContractCars.Where(c => c.OrgId == t.OrgId && c.FlagCancel == "0" && c.FlagDelivery == "0")
                .Select(c => new { c.CtrCarId }).ToListAsync();
            var ctrCarIds = ctrCars.Select(c => c.CtrCarId).ToHashSet();
            // `dc.DlrCtrStatus = 'A'` ⇒ MiniHTC `DlrContract.Status` (đã ghi chú: P mới tạo · A xác nhận · C huỷ · F hoàn thành)
            var activeContracts = (await db.DlrContracts.Where(c => c.OrgId == t.OrgId && c.Status == "A")
                .Select(c => c.DlrContractNo).ToListAsync()).ToHashSet();
            var pdiBest = pdiDtls
                .Where(d => d.CtrCarId != null && ctrCarIds.Contains(d.CtrCarId!)
                            && d.DlrContractNo != null && activeContracts.Contains(d.DlrContractNo!))
                .Select(d => new { d.VIN, d.CtrCarId, d.DlrContractNo, Req = pdiReqs.First(r => r.Id == d.DlrPdiReqId) })
                .GroupBy(x => x.VIN!)
                // Rank = 1 ⇒ ApprovedDate tăng dần, rồi DlrPDIReqNo GIẢM dần (đúng thứ tự ORDER BY của nguồn).
                .ToDictionary(g => g.Key, g => g.OrderBy(x => x.Req.ApprovedDate).ThenByDescending(x => x.Req.DlrPdiReqNo).First());

            var items = new List<object>();
            int skipNoDealer = 0, skipNoCar = 0, skipNotInStorage = 0;
            foreach (var d in details)
            {
                var deal = deals.First(x => x.Id == d.DealId);
                var dlBuyer = dealers.FirstOrDefault(x => x.DealerCode == deal.DealerCodeBuyer);
                if (dlBuyer is null) { skipNoDealer++; continue; }
                if (pattern is not null && !(dlBuyer.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)) { skipNoDealer++; continue; }
                var cv = carsVin.FirstOrDefault(c => c.VIN == d.CarId);
                if (cv is null) { skipNoCar++; continue; }                       // inner join Car_VIN
                if (!doneVins.Contains(d.CarId)) { skipNotInStorage++; continue; } // inner join Car_DeliveryOrderDetail 'F'
                // Bộ lọc trên Car_VIN — LIKE từng cột (BuildClause "and", "cv.<Cột>", GenLikeCondition(...)).
                if (!string.IsNullOrWhiteSpace(vin) && !(cv.VIN ?? "").ToUpperInvariant().Contains(vin.Trim().ToUpperInvariant())) continue;
                if (vinList.Count > 0 && !vinList.Contains(cv.VIN.ToUpperInvariant())) continue;   // biến thể _ListVIN: IN
                if (!string.IsNullOrWhiteSpace(specCode) && !(cv.SpecCode ?? "").ToUpperInvariant().Contains(specCode.Trim().ToUpperInvariant())) continue;
                if (!string.IsNullOrWhiteSpace(actualSpec) && !(cv.ActualSpec ?? "").ToUpperInvariant().Contains(actualSpec.Trim().ToUpperInvariant())) continue;
                if (!string.IsNullOrWhiteSpace(modelCode) && !(cv.ModelCode ?? "").ToUpperInvariant().Contains(modelCode.Trim().ToUpperInvariant())) continue;

                // `left join Dls_Deal dlsd_Previous on dlsdd.DealNoPrevious = dlsd_Previous.DealNo`
                var prev = string.IsNullOrWhiteSpace(d.DealNoPrevious) ? null : deals.FirstOrDefault(x => x.DealNo == d.DealNoPrevious)
                           ?? await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == d.DealNoPrevious);
                // `left join Mst_CarSpec mcs on cv.ActualSpec = mcs.SpecCode` — join theo **ActualSpec**, không phải SpecCode.
                var actualSpecDesc = specs.FirstOrDefault(s => s.SpecCode == cv.ActualSpec)?.SpecDesc;
                pdiBest.TryGetValue(cv.VIN, out var pdi);
                items.Add(new
                {
                    dealNo = deal.DealNo, carId = d.CarId, d.PlateNo, d.DeliveryDate, d.DeliveryStatus,
                    d.ConfirmDate, d.ConfirmBy, d.FlagCurrent, d.DealNoPrevious, d.Price, d.PriceAFVAT,
                    dealerCode = deal.DealerCode, dealerCodeBuyer = deal.DealerCodeBuyer, dealerNameBuyer = dlBuyer.DealerName,
                    dlsdpDealerCode = prev?.DealerCode, dlsdpDealerCodeBuyer = prev?.DealerCodeBuyer,   // alias DLSDPDealerCode*
                    vin = cv.VIN, cvSpecCode = cv.SpecCode, cvModelCode = cv.ModelCode, cvColorCode = cv.ColorCode,
                    cv.EngineNo, cv.KeyNo, cv.TypeCB, cv.LoaiThung,
                    cvActualSpec = cv.ActualSpec, cvSerialNo = cv.SerialNo, cvActualSpecDescription = actualSpecDesc,
                    pdiCtrCarId = pdi?.CtrCarId, pdiDlrContractNo = pdi?.DlrContractNo
                });
            }

            return Results.Ok(new
            {
                count = items.Count, items,
                vinFilterShape = vinList.Count > 0 ? "IN (biến thể _ListVIN)" : "LIKE (biến thể một VIN)",
                skipNoDealer, skipNoCar, skipNotInStorage,
                note = items.Count == 0 ? "Không có kết quả nào phù hợp điều kiện tìm kiếm" : null   // Nonsense.MESS_NOTFOUND_RESULT
            });
        }).RequireAuthorization();


        // 🔴 #B09 ĐÃ GỠ `POST /api/dealerdeals/todealer` — bản port MỎNG TRÙNG của cùng màn `FrmNewDealToDealer`:
        //    nó chỉ ghi 2/7 bảng, KHÔNG có guard nào của nguồn (xe phải `FlagCurrent="1"` + đã nhập kho
        //    `ConfirmStatus="F"`, đại lý mua phải active, số giao dịch ≥ 5 ký tự), và **hardcode `SalesType = "F7"`**
        //    trong khi nguồn nhận `strSalesType` từ client. Dùng `POST /api/wholesaledeals` (bản đầy đủ).

        // ===== Yêu cầu PDI của đại lý (DlrPdiRequest — port 1:1 FrmNewDlr_PDIRequest, DMSales.Foton/SalesDealer) =====

        // ===== #B16 TÌM YÊU CẦU PDI ĐẠI LÝ (port 1:1 `SearchDlrPDIRequest` → `DlrPDIRequest_Get`) =====
        // Dùng bởi `FrmNewDlr_PDIRequest` (:216) và `FrmMngDlr_PDIRequest`.
        // Trace: `Dlr_PDIRequestService.SearchDlrPDIRequest` (:145) → WS `DlrPDIRequest_Get`
        //   (`WSHTC.asmx.cs:84951`) → `_biz.DlrPDIRequest_Get` (`…DlrPDIRequest.cs:1914`, **VỎ BỌC**)
        //   → **`Dlr_PDIRequest_GetX`** (`:855`) — SQL thật.
        // 🔴 `left join Dlr_PDIRequestDtl` RỒI `inner join Car_VIN cv on dprd.VIN = cv.VIN` ⇒ cái `left join`
        //    **bị vô hiệu**: yêu cầu KHÔNG có dòng nào, hoặc dòng có VIN chưa khai trong `Car_VIN`, đều **bị LOẠI**.
        //    Đây là mất dữ liệu lúc ĐỌC, không có cảnh báo nào.
        // 🔴 Chín bộ lọc, HAI hình dạng: `DlrPDIReqNo`/`VIN`/`DlrContractNo`/`CtrCarId` = **LIKE %…%**;
        //    `DealerCode`/`DlrPDIReqStatus`/`ROStatus` = **"="**; `CreatedDate` = **">=" và "<="** (một khoảng).

        // ===== #B17 SỬA HÀNG LOẠT QUY CÁCH XE THEO CarId (port 1:1 `FrmUpdateSpec_CarID`, 2010.HTC/Sales) =====
        // Trace twin LIVE: `FrmUpdateSpec_CarID.cs:136` → `sv.CarCar_UpdateMultiSpecCode(table)` → WS
        //   `CarCar_UpdateMultiSpecCode` (`WSHTC.asmx.cs:13476`) → **`_biz.CarCar_UpdateMultiSpecCode`**
        //   (`BizHTC.zTemp.cs:32`). Input là **BẢNG** (`#input_Car_Car`), update join theo `t.CarId = f.CarId`.
        // 🔴 RBAC **DÒNG ACTIVE, không phải comment**: `myCommon_CheckHTCDirect(..., TConst.Flag.Active)` (`:97-101`)
        //    ⇒ chỉ người dùng **HTC trực tiếp** được chạy màn này. (Đối chiếu: cùng file, nhiều hàm khác có khối này
        //    bị comment — ở đây thì KHÔNG.) MiniHTC chưa có tầng ability ⇒ nhận cờ `flagDirect` và ghi rõ nợ.
        // 🔴 `alColumnEffective` chỉ có **BA cột**: `SpecCode` + `LogLUDateTime` + `LogLUBy` (`:242-246`).
        app.MapPost("/api/cars/update-multi-speccode", async (
            List<CarSpecBatchDto> rows, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? flagDirect) =>
        {
            // `..._CarCarTblNotFound` / `..._CarCarTblInvalid`
            if (rows is null) return Results.BadRequest(new { error = "Thiếu bảng xe cần sửa quy cách." });
            var list = rows.Where(r => !string.IsNullOrWhiteSpace(r.CarId) && !string.IsNullOrWhiteSpace(r.SpecCode)).ToList();
            if (list.Count == 0) return Results.BadRequest(new { error = "Bảng xe cần sửa quy cách rỗng hoặc thiếu CarId/SpecCode." });

            // `myCommon_CheckHTCDirect(..., Flag.Active)` — port thành cờ vì chưa có tầng ability.
            if (flagDirect == "0") return Results.BadRequest(new { error = "Chỉ người dùng HTC trực tiếp (FlagDirect='1') được sửa quy cách hàng loạt." });

            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var carIds = list.Select(r => r.CarId!.Trim().ToUpperInvariant()).ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && (carIds.Contains(c.VIN) || (c.CarId != null && carIds.Contains(c.CarId)))).ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToListAsync();

            // Nguồn kiểm **TỪNG DÒNG rồi mới ghi cả lô** — một dòng hỏng là **ném lỗi, không ghi gì**
            // (toàn bộ nằm trong một transaction `_dbMain`). Port đúng: validate hết trước, ghi sau.
            foreach (var r in list)
            {
                var cid = r.CarId!.Trim().ToUpperInvariant();
                var spec = r.SpecCode!.Trim();
                // `myCar_CheckCar(..., FlagExist=Yes, FlagActive=Active, "", "",
                //                 strFlagAllowChangeVINListToCheck = Flag.Yes, strVINFreeStatusToCheck = Flag.Active, "")`
                // ⇒ xe phải TỒN TẠI, đang hoạt động, **cho phép đổi VIN** và **VIN đang TỰ DO**.
                var car = cars.FirstOrDefault(c => c.VIN == cid || c.CarId == cid);
                if (car is null) return Results.BadRequest(new { error = $"Xe {cid} không tồn tại." });
                if ((car.FlagActive ?? "1") == "0") return Results.BadRequest(new { error = $"Xe {cid} đã bị huỷ/ngưng hoạt động." });
                // Guard nguồn: FlagAllowChangeVIN phải = Yes ("1").
                if ((car.FlagAllowChangeVIN ?? "1") != "1")
                    return Results.BadRequest(new { error = $"Xe {cid} không cho phép đổi quy cách (FlagAllowChangeVIN != '1')." });
                // Guard CỐT LÕI nguồn: xe PHẢI CHƯA map VIN (VINFreeStatus = Active = "1").
                if ((car.VINFreeStatus ?? "1") != "1")
                    return Results.BadRequest(new { error = $"Xe {cid} đã map VIN — không đổi quy cách được (VINFreeStatus != '1')." });
                // `myCommon_CheckSpecCode(..., Flag.Active)` + kiểm `FlagActive` của chính bản ghi quy cách.
                var sp = specs.FirstOrDefault(s => s.SpecCode == spec);
                if (sp is null) return Results.BadRequest(new { error = $"Quy cách {spec} không tồn tại." });
                if (sp.FlagActive == "0")
                    return Results.BadRequest(new { error = $"Quy cách {spec} đang ngưng hoạt động (FlagActive='0')." });
                // `myCommon_CheckMatchingModelAndSpecCode(..., dt_Car_Car_Check["ModelCode"], drInput["SpecCode"])`
                // ⇒ quy cách mới phải THUỘC ĐÚNG dòng xe (ModelCode) của chiếc xe đó.
                if (!string.IsNullOrEmpty(sp.ModelCode) && !string.IsNullOrEmpty(car.ModelCode)
                    && !string.Equals(sp.ModelCode, car.ModelCode, StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = $"Quy cách {spec} không thuộc dòng xe {car.ModelCode} của xe {cid}." });
            }

            int updated = 0;
            foreach (var r in list)
            {
                var cid = r.CarId!.Trim().ToUpperInvariant();
                var car = cars.First(c => c.VIN == cid || c.CarId == cid);
                car.SpecCode = r.SpecCode!.Trim();          // 3 cột của `alColumnEffective`
                car.LogLUDateTime = now; car.LogLUBy = who;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                updated, columnsWritten = new[] { "SpecCode", "LogLUDateTime", "LogLUBy" },
                rbacNote = "Nguồn có myCommon_CheckHTCDirect(Flag.Active) ở DÒNG ACTIVE — chỉ HTC trực tiếp; MiniHTC nhận qua cờ flagDirect (nợ tầng ability).",
                guardsNote = "ĐÃ TRẢ NỢ 1:1 theo BizHTC.zTemp.cs:150-189 & BizHTC.Car.cs:179-208: kiểm tra đầy đủ FlagAllowChangeVIN='1' (cho phép đổi VIN) và VINFreeStatus='1' (VIN tự do) trên CarVinMaster."
            });
        }).RequireAuthorization();

        app.MapGet("/api/dlrpdirequests/search", async (
            AppDbContext db, ITenantContext t,
            string? dlrPDIReqNo, string? dealerCode, DateTime? createdFrom, DateTime? createdTo,
            string? dlrPDIReqStatus, string? vin, string? dlrContractNo, string? roStatus, string? ctrCarId,
            string? buPattern, int? recordStart, int? recordCount) =>
        {
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            var reqs = await db.DlrPdiRequests.Where(r => r.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            int droppedByDealerJoin = 0;
            reqs = reqs.Where(r =>
            {
                var dl = dealers.FirstOrDefault(x => x.DealerCode == r.DealerCode);
                if (dl is null) { droppedByDealerJoin++; return false; }
                if (pattern is not null && !(dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)) { droppedByDealerJoin++; return false; }
                return true;
            }).ToList();

            // Bộ lọc trên ĐẦU yêu cầu.
            if (!string.IsNullOrWhiteSpace(dlrPDIReqNo)) { var k = dlrPDIReqNo.Trim().ToUpperInvariant(); reqs = reqs.Where(r => r.DlrPdiReqNo.ToUpperInvariant().Contains(k)).ToList(); }
            if (!string.IsNullOrWhiteSpace(dealerCode)) reqs = reqs.Where(r => r.DealerCode == dealerCode.Trim().ToUpperInvariant()).ToList();
            if (createdFrom is not null) reqs = reqs.Where(r => r.CreatedAt >= createdFrom).ToList();
            if (createdTo is not null) reqs = reqs.Where(r => r.CreatedAt <= createdTo).ToList();
            if (!string.IsNullOrWhiteSpace(dlrPDIReqStatus)) reqs = reqs.Where(r => r.Status == dlrPDIReqStatus.Trim()).ToList();

            var reqIds = reqs.Select(r => r.Id).ToList();
            var dtls = await db.DlrPdiRequestDetails.Where(x => x.OrgId == t.OrgId && reqIds.Contains(x.DlrPdiReqId)).AsNoTracking().ToListAsync();
            // Bộ lọc trên DÒNG.
            if (!string.IsNullOrWhiteSpace(vin)) { var k = vin.Trim().ToUpperInvariant(); dtls = dtls.Where(x => (x.VIN ?? "").ToUpperInvariant().Contains(k)).ToList(); }
            if (!string.IsNullOrWhiteSpace(dlrContractNo)) { var k = dlrContractNo.Trim().ToUpperInvariant(); dtls = dtls.Where(x => (x.DlrContractNo ?? "").ToUpperInvariant().Contains(k)).ToList(); }
            if (!string.IsNullOrWhiteSpace(roStatus)) dtls = dtls.Where(x => x.ROStatus == roStatus.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(ctrCarId)) { var k = ctrCarId.Trim().ToUpperInvariant(); dtls = dtls.Where(x => (x.CtrCarId ?? "").ToUpperInvariant().Contains(k)).ToList(); }

            // 🔴 `inner join Car_VIN` sau `left join` ⇒ dòng có VIN chưa khai bị LOẠI, và yêu cầu không còn dòng nào
            //    cũng biến mất khỏi kết quả.
            var vinKeys = dtls.Where(x => x.VIN != null).Select(x => x.VIN!).Distinct().ToList();
            var carsVin = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vinKeys.Contains(c.VIN)).AsNoTracking().ToListAsync();
            var knownVins = carsVin.Select(c => c.VIN).ToHashSet();
            var droppedNoCarVin = dtls.Count(x => x.VIN == null || !knownVins.Contains(x.VIN));
            dtls = dtls.Where(x => x.VIN != null && knownVins.Contains(x.VIN)).ToList();
            var keptReqIds = dtls.Select(x => x.DlrPdiReqId).ToHashSet();
            var droppedReqNoLine = reqs.Count(r => !keptReqIds.Contains(r.Id));
            reqs = reqs.Where(r => keptReqIds.Contains(r.Id)).ToList();

            // Phân trang `identity(bigint,0,1) MyIdxSeq` trên `distinct DlrPDIReqNo`, `order by dpr.DlrPDIReqNo`.
            var orderedNos = reqs.Select(r => r.DlrPdiReqNo).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            var myCount = orderedNos.Count;
            var pageNos = orderedNos.Skip(start).Take(count).ToHashSet();
            reqs = reqs.Where(r => pageNos.Contains(r.DlrPdiReqNo)).ToList();
            var pageReqIds = reqs.Select(r => r.Id).ToHashSet();
            dtls = dtls.Where(x => pageReqIds.Contains(x.DlrPdiReqId)).ToList();

            // `#tblDLS_Deal`: giao dịch bán của các VIN trong trang — 🔴 **chỉ `dd.FlagInitDeal = '0'`**.
            var pageVins = dtls.Select(x => x.VIN!).Distinct().ToList();
            var dealLines = await (
                from f in db.DealerDealDetails.Where(f => f.OrgId == t.OrgId && pageVins.Contains(f.CarId))
                join z in db.DealerDeals.Where(z => z.OrgId == t.OrgId && z.FlagInitDeal == "0") on f.DealId equals z.Id
                select new { VIN = f.CarId, z.DealNo, z.DealDate, z.SalesType, z.DealerCode, z.DealerCodeBuyer }).ToListAsync();

            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtNameVN, c.ColorIntNameVN }).ToListAsync();
            var ctrDtls = await db.DlrContractDetails.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var custs = await db.DealerCustomers.Where(c => c.OrgId == t.OrgId).Select(c => new { c.CustomerCode, c.FullName, c.DealerCode }).ToListAsync();

            var items = dtls.Select(x =>
            {
                var r = reqs.First(z => z.Id == x.DlrPdiReqId);
                var cv = carsVin.First(c => c.VIN == x.VIN);
                var mo = models.FirstOrDefault(m => m.ModelCode == cv.ModelCode);
                var sp = specs.FirstOrDefault(s => s.SpecCode == cv.SpecCode);
                var co = colors.FirstOrDefault(c => c.ModelCode == cv.ModelCode && c.ColorCode == cv.ColorCode);
                var dcd = ctrDtls.FirstOrDefault(z => z.DlrContractNo == x.DlrContractNo
                                                      && z.ModelCode == cv.ModelCode && z.SpecCode == cv.SpecCode && z.ColorCode == cv.ColorCode);
                var anyDeal = dealLines.FirstOrDefault(d => d.VIN == x.VIN);
                // 🔴 `DealNo`/`DealDate` chỉ lấy giao dịch có **`dd.DealerCodeBuyer is null`** — tức **bán LẺ**,
                //    loại giao dịch bán buôn ĐL→ĐL; còn `SalesType`/`DealerCode` KHÔNG có điều kiện đó.
                var retailDeal = dealLines.FirstOrDefault(d => d.VIN == x.VIN && string.IsNullOrEmpty(d.DealerCodeBuyer));
                var cust = custs.FirstOrDefault(c => c.DealerCode == r.DealerCode);
                return new
                {
                    r.DlrPdiReqNo, dlrPDIReqStatus = r.Status, r.DealerCode, r.CreatedAt, r.CreatedBy,
                    r.ApprovedDate, r.ApprovedBy, r.FlagAccessory, r.Remark,
                    x.VIN, x.DlrContractNo, x.CtrCarId, x.RONo, x.ROCreatedDate, x.ROStatus, x.DlrPDIReqDtlStatus,
                    cvVIN = cv.VIN, cvSerialNo = cv.SerialNo, cvSpecCode = cv.SpecCode, mcsSpecDescription = sp?.SpecDesc,
                    cvModelCode = cv.ModelCode, mcmModelName = mo?.ModelName, cvColorCode = cv.ColorCode,
                    mccColorNameVN = co is null ? null : $"{co.ColorExtNameVN}/{co.ColorIntNameVN}",   // `concat(…,'/',…)`
                    cvActualSpec = cv.ActualSpec,
                    ddcCustomerCode = cust?.CustomerCode, ddcFullName = cust?.FullName,
                    dcdDlvExpectedDate = dcd?.DlvExpectedDate,
                    flagDealNo = anyDeal is null ? "0" : "1",       // `IsNull((select top 1 '1' …), 0)`
                    salesType = anyDeal?.SalesType, dealerCodeOfDeal = anyDeal?.DealerCode,
                    dealNo = retailDeal?.DealNo, dealDate = retailDeal?.DealDate
                };
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                rowShape = "MỘT bản ghi = MỘT DÒNG XE của yêu cầu PDI",
                filterShapes = "LIKE: DlrPDIReqNo/VIN/DlrContractNo/CtrCarId · '=': DealerCode/DlrPDIReqStatus/ROStatus · khoảng: CreatedDate",
                dealNoRule = "DealNo/DealDate chỉ lấy giao dịch có DealerCodeBuyer rỗng (bán LẺ); SalesType/DealerCode không có điều kiện đó",
                droppedByDealerJoin, droppedNoCarVin, droppedReqNoLine,
                droppedNote = "inner join Car_VIN sau left join ⇒ dòng VIN chưa khai VÀ yêu cầu không còn dòng nào đều bị loại (đúng nguồn)"
            });
        }).RequireAuthorization();

        // ===== 🔴🔴🔴 #743 `DlrPDIRequest_Get_FromDMSSales` / `_GetWH_FromDMSSales` — CỔNG KÉO YÊU CẦU PDI TỪ DMS SALES =====
        // `BizCarSv.DMSSales.cs` :19-177 md5 `a5a77066` (144 dòng active) và :178-335 md5 `92dffb61` (146 dòng).
        // Cả hai **không chạy một câu SQL nào** (`SaveData`/`ExecNonQuery`/`ExecQuery` = 0/0/0) — chúng là **proxy**
        // gọi web service DMS Sales `WSHTC64.DlrPDIRequest_Get_OS` / `…_GetWH_OS` rồi bê nguyên hai bảng
        // `Dlr_PDIRequest` + `Dlr_PDIRequestDtl` về. Diff hai bản = **đúng 4 cụm**: tên hàm · mã lỗi · tên method WS
        // (`_Get_OS` vs `_GetWH_OS`) · `bNeedTransaction_Main` **false vs true**.
        //
        // 🔴🔴🔴 **`catch` NUỐT LỖI RỒI ĐI THẲNG VÀO NHÁNH "Return Good"**
        //   `catch (Exception ex) { TUtils.CProcessException.Process(ref mdsFinal, ex, …); }` — **không `throw` lại**,
        //   và ngay sau khối `try/catch` là `// Return Good:` → `mdsFinal.AcceptChanges(); return mdsFinal;`.
        //   ⇒ DMS Sales **chết, treo, đổi schema hay trả lỗi** thì hàm vẫn **trả về bình thường**, chỉ khác là
        //     **không có bảng dữ liệu nào**. Client nào không tự gọi `HasError` sẽ đọc thành **"đại lý không có
        //     yêu cầu PDI nào"** — tức **im lặng biến sự cố hệ thống thành kết quả rỗng hợp lệ** (họ #710/#736).
        //   🔴 **Tinh vi hơn**: chính hàm này **có** guard `if (CMyDataSet.HasError(mds_DMSSale)) throw CMyException.Raise(…_01)`,
        //     nhưng guard đó nằm **BÊN TRONG `try`** ⇒ cú `throw` của nó **rơi vào đúng cái `catch` đang nuốt**.
        //     ⇒ guard không làm hàm thất bại, nó chỉ **ghi thêm mã lỗi vào log**. Đây là dạng thứ SÁU của
        //     "guard vắng mặt" (nối tiếp năm dạng ở #736): **guard đầy đủ, đúng chỗ, nhưng bị `catch` của chính hàm vô hiệu hoá.**
        //
        // 🔴🔴 **`Timeout = 123456000` — 123.456.000 ms ≈ 34,3 GIỜ**: đây không phải hạn chờ mà là "không bao giờ hết giờ",
        //   và con số là **dãy gõ bừa 1-2-3-4-5-6** chứ không phải một giá trị được cân nhắc. Một request DMS Sales treo sẽ
        //   **giữ luồng IIS suốt hơn một ngày**; vài request như vậy là đủ làm cạn pool. Cộng với lỗi nuốt ở trên: người dùng
        //   **không thấy lỗi, chỉ thấy màn hình quay mãi**.
        //
        // 🔴 **`Rows[0]` KHÔNG KIỂM RỖNG NGAY TRONG NHÁNH XỬ LÝ LỖI** (họ #411):
        //   `mds_DMSSale.Tables["c_K_DT_SysInfo"].**Rows[0]**["ErrorCode"]` — nếu DMS Sales trả về DataSet lỗi mà thiếu
        //   bảng `c_K_DT_SysInfo` hoặc bảng rỗng thì dòng này ném `NullReference`/`IndexOutOfRange`, **đè mất lỗi gốc**,
        //   rồi lại bị `catch` nuốt ⇒ mã lỗi thật của DMS Sales **không bao giờ tới được log**.
        // 🔴 Hai bảng lấy theo tên cứng `Tables["Dlr_PDIRequest"]` / `["Dlr_PDIRequestDtl"]` **không kiểm null** ⇒ DMS Sales
        //   đổi tên bảng là NRE ⇒ cũng bị nuốt ⇒ **rỗng im lặng**. Ba lỗi trên **cộng dồn về cùng một triệu chứng**.
        // ⚪ **ÂM TÍNH — `bNeedTransaction_Main` false/true lệch nhau KHÔNG gây hại ở đây**: khác #742, hai hàm này
        //   **không ghi gì**, nên bản `false` chỉ là lạc khuôn chứ không mất khả năng rollback. Ghi ra để lượt sau khỏi
        //   báo trùng — và để thấy **cùng một dấu hiệu có thể là bug ở hàm này, vô hại ở hàm kia**: phải xét theo có ghi hay không.
        // 📌 Mini **không có** kết nối DMS Sales thật ⇒ endpoint dưới đây phục vụ đúng **hình dạng hợp đồng** (hai bảng
        //   `Dlr_PDIRequest` + `Dlr_PDIRequestDtl`) từ dữ liệu Mini và **nói thẳng** là không gọi DMS Sales — KHÔNG bịa
        //   một tầng proxy giả (cùng nguyên tắc "ghi NỢ thay vì bịa dữ liệu" ở #738).
        // ===== 🔴🔴 #746 `GetMstDealer_FromDMSsales` / `GetMstCarModel_FromDMSsales` — KÉO DANH MỤC TỪ DMS SALES =====
        // `BizCarSv.Report.Special.Warranty.cs` :49-185 md5 `edf285c2` · :186-334 md5 `0919dd43`. Cùng họ #743:
        // proxy gọi `WSHTC64.MstDealerGetAll_ForDMSDV` / `MstCarModelGetAll_ForDMSDV`, **không ghi CSDL nào**
        // (`_dbMain` chỉ có `LogUserId` + `BeginTransaction`).
        //
        // 🔴🔴 **TINH CHỈNH PHÁT HIỆN #743 VỀ `Timeout = 123456000` — KHÔNG PHẢI SƠ SUẤT MỘT CHỖ**:
        //   Ở #743 tôi mô tả nó như "dãy gõ bừa" của riêng hàm đó. Đếm lại toàn `TERP.BizCarSv`:
        //     `grep -rhoE "Timeout = [0-9]+" --include=*.cs . | sort | uniq -c` ⇒ **39 lần, TẤT CẢ đều là `123456000`**,
        //     **không một ngoại lệ nào**. ⇒ Đây là **hằng số mặc định của cả tầng**, được sao chép 39 lần, chứ không phải
        //     một người gõ bừa một lần. Hệ quả thực tế **nặng hơn** chứ không nhẹ đi: mọi cổng ra DMS Sales đều
        //     "không bao giờ hết giờ" (`34,3 giờ), và sửa đúng phải sửa **cả 39 chỗ** chứ không vá một hàm.
        //   📌 Đây là lần áp luật "ghi anti-pattern lần thứ ba trở đi thì đi tìm một hàm làm ĐÚNG" — và kết quả là
        //     **không tìm được hàm nào làm đúng**. Ghi lại kết quả tìm kiếm âm tính đó thay vì im lặng.
        //
        // 🔴🔴 **CÙNG MỘT WEB SERVICE, HAI HÀM GIẢI MÃ KHÁC NHAU** (nghi vấn có cơ sở, chưa kết luận):
        //     `GetMstDealer…`  → `TERP.Utils.CUtils.**MyDSDecodeForOSSale**(mds_DMSSale)`
        //     `GetMstCarModel…`→ `TERP.Utils.CUtils.**MyDSDecode**(mds_DMSSale)`
        //   Hai hàm dùng **chung** `WSDMSSale.WSHTC64` và **chung** `_strConfig_DMSSale_Url` ⇒ cùng một đối tác, cùng một
        //   kiểu đóng gói. Một trong hai lối giải mã phải sai, **trừ khi** DMS Sales cố ý mã hoá hai bảng theo hai cách.
        //   Cách kiểm chứng khi có môi trường thật: gọi cả hai, đếm `Tables["Mst_CarModel"].Rows.Count`; nếu bảng model
        //   về **rỗng hoặc cột lệch** trong khi bảng dealer bình thường thì `MyDSDecode` là bên sai. **Ghi NỢ**, không đoán.
        //
        // 🔴 **HAI THẾ HỆ KHUÔN NẰM KỀ NHAU** (giống #742): `GetMstDealer` dùng khuôn MỚI (`ProcessBizReq` /
        //   `ProcessBizReturn` / `bNeedTransaction_**Main**` / `dtimeSys`); `GetMstCarModel` ngay dưới vẫn dùng khuôn CŨ
        //   (`_log.WriteLogAsync` thủ công + `myUtils_ValidateId` + `bNeedTransaction`). ⇒ hàm dưới **chưa được nâng**.
        //   Kèm nhãn comment sai `// strAppU**Part**Code` cho tham số `strPartnerUserCode` — dấu vân tay chép khối (họ #744/#745).
        // 🔴 **`catch` lại nuốt lỗi rồi đi tiếp** y như #743, và guard `HasError` + `throw` lại nằm **trong `try`** ⇒
        //   dạng thứ SÁU của "guard vắng mặt" lặp lần thứ hai. Cùng `Tables["c_K_DT_SysInfo"].Rows[0]` không kiểm rỗng.
        // ⚪ **ÂM TÍNH — `Return Good` một bên `RollbackSafety`, một bên `CommitSafety`**: khác nhau nhưng **vô hại**,
        //   vì cả hai hàm không ghi gì. Cùng dấu hiệu, kết luận khác #742 — vẫn phải xét "hàm này có ghi không" trước.
        // ⚪ **ÂM TÍNH — dòng `//Url = @"http://14.238.1.12:11208/Test.DMS.HTC.Sales.WH.WS/WSHTC.asmx"` bị comment**:
        //   có dòng active thay thế ngay trên (`Url = _strConfig_DMSSale_Url`) ⇒ **đúng luật port dòng ACTIVE**, không phải
        //   tính năng chết. Ghi ra vì nó để lộ **IP + cổng + tên site nội bộ** ngay trong mã nguồn.
        // 📌 Mini không có kết nối DMS Sales ⇒ endpoint dưới đây phục vụ đúng hình dạng hợp đồng từ dữ liệu Mini và
        //   nói thẳng điều đó (nguyên tắc "ghi NỢ thay vì bịa" — #738/#743).
        app.MapGet("/api/masterdata/from-dmssales", async (AppDbContext db, ITenantContext t, string? what) =>
        {
            var w = (what ?? "dealer").Trim().ToLowerInvariant();
            if (w != "dealer" && w != "carmodel") return Results.BadRequest(new { error = "what phải là dealer hoặc carmodel." });
            object payload;
            if (w == "dealer")
            {
                var rows = await db.Dealers.Where(x => x.OrgId == t.OrgId)
                    .OrderBy(x => x.DealerCode).Take(2000)
                    .Select(x => new { x.DealerCode, x.DealerName, x.BUCode, x.ProvinceCode, x.Address }).ToListAsync();
                payload = new { table = "Mst_Dealer", count = rows.Count, rows };
            }
            else
            {
                var rows = await db.CarModelStds.Where(x => x.OrgId == t.OrgId)
                    .OrderBy(x => x.Id).Take(2000).AsNoTracking().ToListAsync();
                payload = new { table = "Mst_CarModel", count = rows.Count, rows };
            }
            return Results.Ok(new
            {
                what = w, data = payload,
                sourceTimeoutMs = 123456000,
                sourceTimeoutIsLayerWide = "dem toan TERP.BizCarSv: 39/39 cho deu la 123456000, khong mot ngoai le => hang so mac dinh ca tang, khong phai so suat mot cho",
                sourceDecoderMismatch = "GetMstDealer dung MyDSDecodeForOSSale con GetMstCarModel dung MyDSDecode tren CUNG mot WS => NO, can moi truong that de xac minh",
                sourceSwallowsWsFailure = "catch khong throw lai va guard HasError nam trong try => giong het #743",
                notProxiedHere = "Mini khong goi WS DMS Sales; du lieu lay tu chinh Mini, chi giu dung hinh dang hop dong",
            });
        }).RequireAuthorization();

        app.MapGet("/api/dlrpdirequests/from-dmssales", async (AppDbContext db, ITenantContext t, string? dealer, string? scope) =>
        {
            var wh = string.Equals(scope, "wh", StringComparison.OrdinalIgnoreCase);
            var q = db.DlrPdiRequests.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(p => p.DealerCode == dealer);
            var heads = await q.OrderByDescending(p => p.Id).Take(500).AsNoTracking().ToListAsync();
            var ids = heads.Select(h => h.Id).ToList();
            var lines = await db.DlrPdiRequestDetails.Where(c => c.OrgId == t.OrgId && ids.Contains(c.DlrPdiReqId))
                .Select(c => new { c.DlrPdiReqId, c.RONo, c.ROCreatedDate, c.ROStatus, c.DlrPDIReqDtlStatus }).ToListAsync();
            return Results.Ok(new
            {
                scope = wh ? "GetWH_OS" : "Get_OS",
                Dlr_PDIRequest = heads.Select(h => new { h.DlrPdiReqNo, h.DealerCode, h.Status, h.CreatedAt, h.DoneAt }),
                Dlr_PDIRequestDtl = lines,
                // Ba cờ dưới giữ nguyên phát hiện #743 để không ai đọc endpoint này mà tưởng nguồn đã an toàn.
                sourceSwallowsWsFailure = "catch(...) khong throw lai va di thang vao nhanh Return Good => DMS Sales chet van tra ve RONG hop le",
                sourceGuardDisabledByOwnCatch = "guard HasError + throw nam TRONG try nen roi vao dung cai catch dang nuot => chi ghi log, khong lam ham that bai",
                sourceTimeoutMs = 123456000,
                notProxiedHere = "Mini khong goi WS DMS Sales; du lieu lay tu chinh Mini, chi giu dung hinh dang hop dong 2 bang",
            });
        }).RequireAuthorization();

        app.MapGet("/api/dlrpdirequests", async (AppDbContext db, ITenantContext t, string? status, string? dealer) =>
        {
            var q = db.DlrPdiRequests.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(p => p.Status == status);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(p => p.DealerCode == dealer);
            var items = await q.OrderByDescending(p => p.Id).Take(500).Select(p => new
            {
                p.DlrPdiReqNo, p.DealerCode, p.Status, p.CreatedAt, p.CreatedDate, p.CreatedBy, p.DoneAt,
                p.ApprovedDate, p.ApprovedBy, p.Remark, p.FlagAccessory,   // #Round129 §12
                cars = db.DlrPdiRequestDetails.Count(c => c.OrgId == t.OrgId && c.DlrPdiReqId == p.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dlrpdirequests", async (DlrPdiRequestDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            // ===== #B15 PORT LẠI 1:1 `DlrPDIRequestCreate` (FrmNewDlr_PDIRequest / …2) =====
            // Trace: `Dlr_PDIRequestService.DlrPDIRequestCreate` (:45) → WS `DlrPDIRequestCreate`
            //   (`WSHTC.asmx.cs:84744`) → `_biz.DlrPDIRequestCreate` (`Biz.HTC.WH.DlrPDIRequest.cs:1438`, **VỎ BỌC**)
            //   → **`DlrPDIRequestCreateX_New20230306`** (`:584`) — SQL/guard thật ở đây.
            // 🔴 KHOÁ DÒNG SAI Ở PORT CŨ: nguồn khoá theo **VIN** (`strKeyDetail = "|{VIN}|"`, :673) và bắt buộc
            //    `DlrContractNo` + `CtrCarId`; `RONo`/`ROCreatedDate` nguồn gán **DBNull lúc tạo** (:840-841),
            //    `ROStatus` khởi tạo bằng literal **"NORE"**. Port cũ **bắt buộc RONo** và dùng nó làm khoá ⇒
            //    không thể tạo yêu cầu đúng nghiệp vụ, và không lưu VIN/hợp đồng/xe-hợp-đồng.
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "DlrPDIRequestCreate_InvalidDealerCode" });
            var cars = (dto.Cars ?? dto.Details ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.VIN)).ToList();
            // `..._TableDetailBeBlank`
            if (cars.Count == 0) return Results.BadRequest(new { error = "DlrPDIRequestCreate_TableDetailBeBlank" });

            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var no = "PDIR" + now.ToString("yyMMddHHmmss");
            // `if (strDlrPDIReqNo.Length < TConst.HTCConst.MinLengthCode)` ⇒ **5** (Const.Main.cs:322)
            if (no.Length < 5) return Results.BadRequest(new { error = "DlrPDIRequestCreate_InvalidDlrPDIReqNo" });
            var dealerCode = dto.DealerCode.Trim().ToUpperInvariant();

            if (await db.Dealers.AnyAsync(x => x.OrgId == t.OrgId))
            {
                var dealer = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealerCode);
                if (dealer is null) return Results.BadRequest(new { error = "CommonAppData_DealerNotFound", dealer = dealerCode });
                if ((dealer.FlagActive ?? dealer.Status) == "0") return Results.BadRequest(new { error = "CommonAppData_DealerNotActive", dealer = dealerCode });
            }

            // `..._DuplicateKeyDetail` — khoá là **VIN**, không phải RONo.
            var dupVin = cars.GroupBy(r => r.VIN!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupVin != null) return Results.BadRequest(new { error = "DlrPDIRequestCreate_DuplicateKeyDetail", vin = dupVin.Key });
            // `..._DuplicateCtrCarId`
            var dupCtr = cars.Where(r => !string.IsNullOrWhiteSpace(r.CtrCarId))
                .GroupBy(r => r.CtrCarId!.Trim()).FirstOrDefault(g => g.Count() > 1);
            if (dupCtr != null) return Results.BadRequest(new { error = "DlrPDIRequestCreate_DuplicateCtrCarId", ctrCarId = dupCtr.Key });

            var vinKeys = cars.Select(r => r.VIN!.Trim().ToUpperInvariant()).ToList();
            var vinMasters = await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && vinKeys.Contains(x.VIN))
                .Select(x => new { x.VIN, x.ModelCode, x.SpecCode, x.ColorCode }).ToListAsync();
            // `Car_Car_CheckDB(..., strCDODConfirmStatusListToCheck = TConst.Stage.Finished)` — "Đại lý phải đã Nhập xe."
            var confirmedVins = (await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && x.ConfirmStatus == "F" && vinKeys.Contains(x.Vin))
                .Select(x => x.Vin).ToListAsync()).ToHashSet();
            var ctrCars = await db.DlrContractCars.Where(x => x.OrgId == t.OrgId).ToListAsync();
            var ctrDtls = await db.DlrContractDetails.Where(x => x.OrgId == t.OrgId).ToListAsync();

            var hasVinMasters = await db.CarVinMasters.AnyAsync(x => x.OrgId == t.OrgId);
            foreach (var r in cars)
            {
                var v = r.VIN!.Trim().ToUpperInvariant();
                if (hasVinMasters)
                {
                    var m = vinMasters.FirstOrDefault(x => x.VIN == v);
                    if (m is null) return Results.BadRequest(new { error = "CommonAppData_CarNotFound", vin = v });
                    if (confirmedVins.Count > 0 && !confirmedVins.Contains(v)) return Results.BadRequest(new { error = "DlrPDIRequestCreate_CarNotConfirmed", vin = v });
                    if (!string.IsNullOrWhiteSpace(r.DlrContractNo))
                    {
                        var inCtr = ctrDtls.Any(x => x.DlrContractNo == r.DlrContractNo!.Trim()
                                                     && x.ModelCode == m.ModelCode && x.SpecCode == m.SpecCode && x.ColorCode == m.ColorCode);
                        if (!inCtr) return Results.BadRequest(new { error = "DlrPDIRequestCreate_InputDetailNotInDlrContract", vin = v, dlrContractNo = r.DlrContractNo });
                    }
                }
                if (!string.IsNullOrWhiteSpace(r.CtrCarId))
                {
                    var cc = ctrCars.FirstOrDefault(x => (r.DlrContractNo == null || x.DlrContractNo == r.DlrContractNo.Trim()) && x.CtrCarId == r.CtrCarId!.Trim());
                    if (cc is null) return Results.BadRequest(new { error = "Dlr_ContractCar_CheckDB_ContractCarNotFound", ctrCarId = r.CtrCarId });
                    if (cc.FlagCancel != "0") return Results.BadRequest(new { error = "Dlr_ContractCancel_CheckDB_FlagCancelNotMatched", ctrCarId = r.CtrCarId });
                    if (cc.FlagDelivery != "0") return Results.BadRequest(new { error = "Dlr_ContractCancel_CheckDB_FlagDeliveryNotMatched", ctrCarId = r.CtrCarId });
                }
            }

            // Đầu yêu cầu (`dt_Dlr_PDIRequest`, :806-820): Approved* để **NULL**, trạng thái **"O"** (Open).
            var remark = dto.Remark ?? dto.Remarks;
            var p = new DlrPdiRequest
            {
                OrgId = t.OrgId, DlrPdiReqNo = no, DealerCode = dealerCode, Status = "O",
                CreatedAt = now, CreatedDate = dto.CreatedDate ?? dto.RequestDate ?? now, CreatedBy = who, ApprovedDate = null, ApprovedBy = null,
                FlagAccessory = dto.FlagAccessory, Remark = remark
            };
            db.DlrPdiRequests.Add(p); await db.SaveChangesAsync();
            foreach (var r in cars)
                db.DlrPdiRequestDetails.Add(new DlrPdiRequestDetail
                {
                    OrgId = t.OrgId, DlrPdiReqId = p.Id,
                    VIN = r.VIN!.Trim().ToUpperInvariant(),
                    DlrContractNo = r.DlrContractNo?.Trim(), CtrCarId = r.CtrCarId?.Trim(),
                    RONo = r.RONo, ROCreatedDate = r.ROCreatedDate,
                    ROFinishedDate = r.ROFinishedDate,
                    ROStatus = "NORE",                       // literal của nguồn: NotResponding
                    DlrPDIReqDtlStatus = "O",
                    DealNo = r.DealNo,
                    DealDate = r.DealDate,
                    SalesType = r.SalesType,
                    DealerCode = dealerCode,
                    FlagDealNo = r.FlagDealNo ?? "0",
                    FlagDlrContractNo = r.FlagDlrContractNo ?? "0",
                    CreatedDate = r.CreatedDate ?? now,
                    CreatedBy = r.CreatedBy ?? who
                });
            await db.SaveChangesAsync();
            return Results.Created($"/api/dlrpdirequests/{p.DlrPdiReqNo}", new { dlrPdiReqNo = p.DlrPdiReqNo, cars = cars.Count, status = p.Status, p.FlagAccessory, p.CreatedDate, p.CreatedBy,
                rowKey = "VIN (khoá dòng của nguồn), KHÔNG phải RONo — RONo/ROCreatedDate để NULL, ROStatus='NORE'" });
        }).RequireAuthorization();


        app.MapGet("/api/dlrpdirequests/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.DlrPdiRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrPdiReqNo == no);
            if (p is null) return Results.NotFound(new { error = "CommonAppData_PDIRequestNotFound", no });
            return Results.Ok(new
            {
                p.DlrPdiReqNo, p.DealerCode, p.Status, p.CreatedAt, p.CreatedDate, p.CreatedBy, p.DoneAt,
                p.ApprovedDate, p.ApprovedBy, p.Remark, p.FlagAccessory
            });
        }).RequireAuthorization();


        app.MapGet("/api/dlrpdirequests/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.DlrPdiRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrPdiReqNo == no);
            if (p is null) return Results.NotFound(new { error = "CommonAppData_PDIRequestNotFound", no });
            var lines = await db.DlrPdiRequestDetails.Where(c => c.OrgId == t.OrgId && c.DlrPdiReqId == p.Id)
                .Select(c => new
                {
                    c.VIN, c.CtrCarId, c.DlrContractNo, c.RONo, c.ROCreatedDate, c.ROFinishedDate, c.ROStatus, c.DlrPDIReqDtlStatus,
                    c.DealNo, c.DealDate, c.SalesType, c.DealerCode, c.FlagDealNo, c.FlagDlrContractNo,
                    c.CreatedDate, c.CreatedBy   // #Round129 §12
                }).ToListAsync();
            return Results.Ok(lines);
        }).RequireAuthorization();


        app.MapPost("/api/dlrpdirequests/{no}/request", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.DlrPdiRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrPdiReqNo == no);
            if (p is null) return Results.NotFound(new { error = "CommonAppData_PDIRequestNotFound", no });
            if (p.Status != "P") return Results.BadRequest(new { error = "CmApp_PDIRequest_DlrPDIReqStatusNotMatched", no, currentStatus = p.Status, requiredStatus = "P" });
            p.Status = "R";
            await db.SaveChangesAsync();
            return Results.Ok(new { p.DlrPdiReqNo, status = p.Status });
        }).RequireAuthorization();


        app.MapGet("/api/dlrpdirequests/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.DlrPdiRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrPdiReqNo == no);
            if (p is null) return Results.NotFound(new { error = "CommonAppData_PDIRequestNotFound", no });
            var cars = await db.DlrPdiRequestDetails.Where(c => c.OrgId == t.OrgId && c.DlrPdiReqId == p.Id)
                .Select(c => new {
                    c.VIN, c.CtrCarId, c.DlrContractNo, c.RONo, c.ROCreatedDate, c.ROFinishedDate, c.ROStatus, c.DlrPDIReqDtlStatus,
                    c.DealNo, c.DealDate, c.SalesType, c.DealerCode, c.FlagDealNo, c.FlagDlrContractNo,
                    c.CreatedDate, c.CreatedBy   // #Round129 §12
                }).ToListAsync();
            return Results.Ok(new { p.DlrPdiReqNo, p.DealerCode, p.Status, p.CreatedAt, p.CreatedDate, p.CreatedBy, p.DoneAt, p.ApprovedBy, p.ApprovedDate, p.Remark, p.FlagAccessory, count = cars.Count, cars });   // #1380 §12
        }).RequireAuthorization();


        // 🔴 DUYỆT — `DlrPDIRequestApprove` (Biz.HTC.WH.DlrPDIRequest.cs:1735-1870). Vào từ **"P"**, ra **"A"**;
        // ghi `Remark`/`ApprovedDate`/`ApprovedBy` rồi **lan trạng thái 'A' xuống MỌI dòng** (`DlrPDIReqDtlStatus`).
        // ⚠️ Port cũ gọi bước này là "complete" (Draft→Done) — mất hẳn ngữ nghĩa DUYỆT và cả tầng trạng thái dòng.
        // ⚠️ Nguồn KHÔNG có từ chối/huỷ cho yêu cầu này.
        app.MapPost("/api/dlrpdirequests/{no}/approve", async (string no, DlrPdiApproveDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.DlrPdiRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrPdiReqNo == no);
            if (p is null) return Results.NotFound(new { error = "CommonAppData_PDIRequestNotFound", no });
            if (p.Status != "P") return Results.BadRequest(new { error = "CmApp_PDIRequest_DlrPDIReqStatusNotMatched", no, currentStatus = p.Status, requiredStatus = "P" });
            var now = DateTime.Now;
            p.Status = "A"; p.DoneAt = now; p.ApprovedDate = now;
            p.ApprovedBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            p.Remark = dto?.Remark;
            var lines = await db.DlrPdiRequestDetails.Where(x => x.OrgId == t.OrgId && x.DlrPdiReqId == p.Id).ToListAsync();
            foreach (var l in lines) l.DlrPDIReqDtlStatus = "A";
            await db.SaveChangesAsync();
            return Results.Ok(new { p.DlrPdiReqNo, status = p.Status, statusName = "Đã duyệt", linesUpdated = lines.Count });
        }).RequireAuthorization();


        // 🔴 XOÁ — `DlrPDIRequestDelete` (1564-1735): guard header **"P"** (đã duyệt thì không xoá được);
        // xoá dòng rồi xoá header. Đây là đường DUY NHẤT để bỏ một yêu cầu — nguồn không có huỷ/từ chối.
        app.MapDelete("/api/dlrpdirequests/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.DlrPdiRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrPdiReqNo == no);
            if (p is null) return Results.NotFound(new { error = "CommonAppData_PDIRequestNotFound", no });
            if (p.Status != "P") return Results.BadRequest(new { error = "CmApp_PDIRequest_DlrPDIReqStatusNotMatched", no, currentStatus = p.Status, requiredStatus = "P" });
            var lines = await db.DlrPdiRequestDetails.Where(x => x.OrgId == t.OrgId && x.DlrPdiReqId == p.Id).ToListAsync();
            db.DlrPdiRequestDetails.RemoveRange(lines);
            db.DlrPdiRequests.Remove(p);
            await db.SaveChangesAsync();
            return Results.Ok(new { no, linesDeleted = lines.Count });
        }).RequireAuthorization();


        // ===== Chi tiết tờ khai hải quan (CtTkhq/CT_TKHQ — port 1:1 FrmNewCT_TKHQ, DMSales.Foton) =====
        // #127 #Round127 CtTkhqs audit
        app.MapGet("/api/cttkhqs", async (AppDbContext db, ITenantContext t, string? port) =>
        {
            var query = db.CtTkhqs.Where(k => k.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(port)) query = query.Where(k => k.PortCode == port);
            var items = await query.OrderByDescending(k => k.Id).Take(500).Select(k => new
            {
                k.DeclarationNo, k.OpenDate, k.PortCode, k.Remark, k.TaxPaymentDate, k.CreatedAt,
                k.CreatedDate, k.CreatedBy, k.LogLUDateTime, k.LogLUBy,   // #127 #Round127 §12
                vins = db.CtTkhqVins.Count(v => v.OrgId == t.OrgId && v.CtTkhqId == k.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Sửa hàng loạt ngày nộp thuế (port 1:1 FrmMngCT_TKHQ btnUpdateTaxPaymentDate_Click) — guard TaxPaymentDate >= OpenDate.
        // ===== #B26 PARITY `ContractTKHQUpdate_TaxPaymentDate_New20181119` (Biz.HTC.WH.cs:38199) =====
        // Trace twin LIVE: `FrmMngCT_TKHQ.cs:501` → `salesSv.ContractTKHQUpdate_TaxPaymentDate(ds_Car_VIN)`
        //   → WS (`WSHTC.asmx.cs:8794`) → `_biz.ContractTKHQUpdate_TaxPaymentDate_New20181119`.
        //   Khoá dòng của nguồn = **`DeclarationNo`** (`strKeyDetail = "|{DeclarationNo}|"`, `:38297`).
        // 🔴 BỐN GUARD nguồn mà port cũ THIẾU — và ba trong đó nguồn **NÉM LỖI** còn port cũ **bỏ qua im lặng**:
        //   · `..._DuplicateKeyDetail`   — trùng `DeclarationNo` trong bảng gửi lên
        //   · `..._InvalidOpenDate`      — TKHQ **chưa có ngày mở** (`OpenDate` rỗng) ⇒ chặn
        //   · `..._InvalidTaxPaymentDate`— ngày nộp thuế RỖNG ⇒ chặn (port cũ `continue`, coi như thành công)
        //   · `CT_TKHQ_CheckDB(Flag.Active)` — TKHQ không tồn tại ⇒ **ném lỗi** (port cũ gom `notFound` rồi trả 200)
        //   + `..._OpenDateAfterTaxPaymentDate` — `OpenDate > TaxPaymentDate` ⇒ chặn (port cũ đã có).
        // 🔴 RBAC `myCommon_CheckHTCDirect(..., Flag.Active)` (`:38258`) là DÒNG ACTIVE.
        // #127 #Round127 CtTkhqs tax-payment-date
        app.MapPost("/api/cttkhqs/tax-payment-date", async (CtTkhqTaxDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? flagDirect) =>
        {
            if (flagDirect == "0") return Results.BadRequest(new { error = "Chỉ người dùng HTC trực tiếp (FlagDirect='1') được cập nhật ngày nộp thuế." });
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DeclarationNo)).ToList();
            // `ContractTKHQUpdate_TaxPaymentDate_TableDetailBeBlank`
            if (rows.Count == 0) return Results.BadRequest(new { error = "ContractTKHQUpdate_TaxPaymentDate_TableDetailBeBlank" });
            // `ContractTKHQUpdate_TaxPaymentDate_DuplicateKeyDetail`
            var dup = rows.GroupBy(r => r.DeclarationNo!.Trim()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = "ContractTKHQUpdate_TaxPaymentDate_DuplicateKeyDetail", declarationNo = dup.Key });

            var nos = rows.Select(r => r.DeclarationNo!.Trim()).ToList();
            var tkhqs = await db.CtTkhqs.Where(x => x.OrgId == t.OrgId && nos.Contains(x.DeclarationNo)).ToListAsync();

            // Nguồn kiểm TỪNG DÒNG rồi mới ghi cả lô (một transaction) ⇒ validate hết trước, ghi sau.
            foreach (var r in rows)
            {
                var no = r.DeclarationNo!.Trim();
                var k = tkhqs.FirstOrDefault(x => x.DeclarationNo == no);
                if (k is null) return Results.BadRequest(new { error = "CommonAppData_ContractTKHQNotFound", declarationNo = no });
                // `ContractTKHQUpdate_TaxPaymentDate_InvalidOpenDate` — `StandardizeDate(OpenDate)` rỗng ⇒ chặn.
                if (k.OpenDate == default) return Results.BadRequest(new { error = "ContractTKHQUpdate_TaxPaymentDate_InvalidOpenDate", declarationNo = no });
                // `ContractTKHQUpdate_TaxPaymentDate_InvalidTaxPaymentDate`
                if (r.TaxPaymentDate is null) return Results.BadRequest(new { error = "ContractTKHQUpdate_TaxPaymentDate_InvalidTaxPaymentDate", declarationNo = no });
                // `ContractTKHQUpdate_TaxPaymentDate_OpenDateAfterTaxPaymentDate` — nguồn so bằng `strOpenDate.CompareTo(strTaxPaymentDate) > 0`
                //   trên chuỗi "yyyy-MM-dd" ⇒ so theo NGÀY, không theo giờ.
                if (k.OpenDate.Date > r.TaxPaymentDate.Value.Date)
                    return Results.BadRequest(new { error = "ContractTKHQUpdate_TaxPaymentDate_OpenDateAfterTaxPaymentDate", declarationNo = no });
            }

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            int updated = 0;
            foreach (var r in rows)
            {
                var k = tkhqs.First(x => x.DeclarationNo == r.DeclarationNo!.Trim());
                k.TaxPaymentDate = r.TaxPaymentDate;   // ngữ nghĩa ĐÚNG: mỗi dòng ngày của chính nó
                k.LogLUDateTime = now; k.LogLUBy = who;   // #127 #Round127 §12
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                updated, columnsWritten = new[] { "TaxPaymentDate", "LogLUDateTime", "LogLUBy" },
                sourceQuirk = rows.Count > 1
                    ? "⚠️ Nguồn gán ..._Input.Rows[0][TaxPaymentDate] cho MỌI dòng (Biz.HTC.WH.cs:38386) — gần như chắc chắn là lỗi chỉ số. Bản port này gán ĐÚNG ngày của từng dòng. Nếu cần khớp tuyệt đối hành vi nguồn, xác nhận để đổi."
                    : null,
                guardsAdded = new[] { "DuplicateKeyDetail", "InvalidOpenDate", "InvalidTaxPaymentDate", "TKHQ không tồn tại ⇒ lỗi (không còn trả 200)", "CheckHTCDirect" }
            });
        }).RequireAuthorization();


        // Xóa hàng loạt tờ khai (port 1:1 FrmMngCT_TKHQ btnDeleteTk_Click)
        // #127 #Round127 CtTkhqs delete-batch
        app.MapPost("/api/cttkhqs/delete-batch", async (CtTkhqDeleteDto dto, AppDbContext db, ITenantContext t) =>
        {
            var nos = (dto.DeclarationNos ?? new()).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).ToList();
            if (nos.Count == 0) return Results.BadRequest(new { error = "ContractTKHQCreate_TableDetailBeBlank" });
            var deleted = new List<string>();
            foreach (var no in nos)
            {
                var k = await db.CtTkhqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DeclarationNo == no);
                if (k is null) continue;
                db.CtTkhqVins.RemoveRange(db.CtTkhqVins.Where(v => v.OrgId == t.OrgId && v.CtTkhqId == k.Id));
                db.CtTkhqs.Remove(k);
                deleted.Add(no);
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted });
        }).RequireAuthorization();


        // #127 #Round127 CtTkhqs create
        app.MapPost("/api/cttkhqs", async (CtTkhqDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DeclarationNo)) return Results.BadRequest(new { error = "ContractTKHQCreate_InvalidDeclarationNo" });
            if (dto.OpenDate is null) return Results.BadRequest(new { error = "ContractTKHQCreate_InvalidOpenDate" });
            var no = dto.DeclarationNo.Trim();
            if (await db.CtTkhqs.AnyAsync(k => k.OrgId == t.OrgId && k.DeclarationNo == no))
                return Results.BadRequest(new { error = "CommonAppData_ContractTKHQFound" });
            var vins = (dto.Vins ?? new()).Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "ContractTKHQCreate_TableDetailBeBlank" });
            var dupe = vins.GroupBy(v => v.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "ContractTKHQCreate_DuplicateKeyDetail", vin = dupe.Key });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var k = new CtTkhq
            {
                OrgId = t.OrgId, DeclarationNo = no, OpenDate = dto.OpenDate.Value, PortCode = dto.PortCode, Remark = dto.Remark,
                TaxPaymentDate = dto.TaxPaymentDate,
                CreatedDate = dto.CreatedDate ?? now,
                CreatedBy = dto.CreatedBy ?? who,
                LogLUDateTime = dto.LogLUDateTime ?? now,
                LogLUBy = dto.LogLUBy ?? who,   // #127 #Round127 §12
            };
            db.CtTkhqs.Add(k); await db.SaveChangesAsync();
            foreach (var v in vins)
                db.CtTkhqVins.Add(new CtTkhqVin
                {
                    OrgId = t.OrgId, CtTkhqId = k.Id, Vin = v.Trim().ToUpperInvariant(),
                    LogLUDateTime = now, LogLUBy = who,   // #127 #Round127 §12
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { k.DeclarationNo, k.CreatedDate, k.CreatedBy, k.LogLUDateTime, k.LogLUBy, vins = vins.Count });
        }).RequireAuthorization();


        // #127 #Round127 CtTkhqs vins
        app.MapGet("/api/cttkhqs/{no}/vins", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var k = await db.CtTkhqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DeclarationNo == no);
            if (k is null) return Results.NotFound(new { error = "CommonAppData_ContractTKHQNotFound", no });
            var vins = await db.CtTkhqVins.Where(v => v.OrgId == t.OrgId && v.CtTkhqId == k.Id)
                .Select(v => new { v.Vin, v.LogLUDateTime, v.LogLUBy }).ToListAsync();   // #127 #Round127 §12
            return Results.Ok(new { k.DeclarationNo, k.CreatedDate, k.CreatedBy, k.LogLUDateTime, k.LogLUBy, count = vins.Count, vins });
        }).RequireAuthorization();


        // ===== Đơn đặt hàng (SalesOrder/So — port 1:1 FrmOrder, DMSales.Foton) =====
        app.MapGet("/api/salesorders", async (AppDbContext db, ITenantContext t, string? status, string? dealer, string? type) =>
        {
            var query = db.SalesOrders.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) query = query.Where(o => o.Status == status);
            if (!string.IsNullOrWhiteSpace(dealer)) query = query.Where(o => o.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(type)) query = query.Where(o => o.OrderType == type);
            var items = await query.OrderByDescending(o => o.Id).Take(500).Select(o => new
            {
                o.SoCode, o.OrderType, o.PayType, o.SORCode, o.DealerCode, o.Status, o.CreatedAt, o.SentAt,
                o.SalesPolicy, o.ExpectedMonth, o.LatestDeliveryDate, o.Approved1At, o.Approved2At, o.RejectReason,
                o.ApprovedDateOld, o.DepositDutyEndDateOld, o.GrtEndDateOld, o.CarDueDateOld, o.UpdDTime, o.UpdBy,
                o.CreatedDate, o.CreatedBy, o.ApprovedDate1, o.ApprovedBy2,
                lines = db.SalesOrderLines.Count(l => l.OrgId == t.OrgId && l.SalesOrderId == o.Id),
                qty = db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && l.SalesOrderId == o.Id).Sum(l => (int?)l.RequestedQuantity) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/salesorders", async (SalesOrderDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "CommonAppData_InvalidDealerCode" });
            var type = (dto.OrderType ?? "Plan").Trim();
            if (type is not ("Plan" or "UnPlan")) return Results.BadRequest(new { error = "CommonAppData_MstSOTypeNotFound" });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.ModelCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "OrderSOCreate_TableDetailBeBlank" });
            if (lines.Any(l => l.RequestedQuantity <= 0)) return Results.BadRequest(new { error = "OrderSOCreate_InvalidDetailRequestedQuantity" });
            var dupe = lines.GroupBy(l => $"{l.ModelCode?.Trim()}|{l.SpecCode?.Trim()}|{l.ColorCode?.Trim()}").FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "OrderSOCreate_DuplicateKeyDetail", key = dupe.Key });
            var no = (type == "Plan" ? "SOP" : "SOU") + DateTime.Now.ToString("yyMMddHHmmss");
            var o = new SalesOrder { OrgId = t.OrgId, SoCode = no, OrderType = type, PayType = dto.PayType, OrderMonth = dto.OrderMonth, ApprovedDate2 = dto.ApprovedDate2, FlagPmtDelayDone = dto.FlagPmtDelayDone, PenalizeActual = dto.PenalizeActual ?? 0m, SORCode = string.IsNullOrWhiteSpace(dto.SORCode) ? null : dto.SORCode.Trim(), // 🔴 Nguồn tạo đơn là "P" (chờ duyệt) NGAY — không có bước nháp/gửi.
            DealerCode = dto.DealerCode.Trim().ToUpperInvariant(), Status = "P",
            ApprovedDateOld = dto.ApprovedDateOld, DepositDutyEndDateOld = dto.DepositDutyEndDateOld, GrtEndDateOld = dto.GrtEndDateOld, CarDueDateOld = dto.CarDueDateOld, UpdDTime = dto.UpdDTime, UpdBy = dto.UpdBy,
            CreatedDate = dto.CreatedDate ?? DateTime.Now, CreatedBy = dto.CreatedBy ?? (user.Identity?.Name ?? "system"),
            ApprovedDate1 = dto.ApprovedDate1, ApprovedBy2 = dto.ApprovedBy2 };
            db.SalesOrders.Add(o); await db.SaveChangesAsync();
            foreach (var l in lines)
                db.SalesOrderLines.Add(new SalesOrderLine { OrgId = t.OrgId, SalesOrderId = o.Id, ModelCode = l.ModelCode.Trim(), SpecCode = l.SpecCode, ContractType = l.ContractType, YearProduction = l.YearProduction, RequestedQuantity = l.RequestedQuantity, RequestedDate = l.RequestedDate, UnitPrice = l.UnitPrice, RemarkDL = l.RemarkDL, ColorCode = l.ColorCode, CarId = l.CarId,
                CreatedDate = l.CreatedDate ?? DateTime.Now, CreatedBy = l.CreatedBy ?? (user.Identity?.Name ?? "system"),
                LogLUDateTime = l.LogLUDateTime ?? DateTime.Now, LogLUBy = l.LogLUBy ?? (user.Identity?.Name ?? "system") });
            await db.SaveChangesAsync();
            return Results.Ok(new { o.SoCode, o.OrderType, lines = lines.Count, status = o.Status, o.OrderMonth, o.ApprovedDate2, o.FlagPmtDelayDone, o.PenalizeActual, o.ApprovedDateOld, o.DepositDutyEndDateOld, o.GrtEndDateOld, o.CarDueDateOld, o.UpdDTime, o.UpdBy, o.CreatedDate, o.CreatedBy, o.ApprovedDate1, o.ApprovedBy2 });
        }).RequireAuthorization();


        app.MapGet("/api/salesorders/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.SalesOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SoCode == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_OrdSOCodeNotFound", no });
            var lines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && l.SalesOrderId == o.Id)
                .Select(l => new { l.ModelCode, l.SpecCode, l.ColorCode, l.ContractType, l.YearProduction, l.RequestedQuantity, l.RequestedDate, l.UnitPrice, l.RemarkDL, l.ApprovedQuantity, l.ApprovedDate, l.UnitPriceInit, l.MapVINRanking, l.Remark, l.CarId, l.CreatedDate, l.CreatedBy, l.LogLUDateTime, l.LogLUBy }).ToListAsync();
            return Results.Ok(new { o.SoCode, o.OrderType, o.PayType, o.DealerCode, o.Status, o.CreatedAt, o.SentAt,
                o.SPCode, o.SalesPolicy, o.ExpectedMonth, o.ProductionMonth, o.OrderMonth, o.ApprovedDate2, o.FlagPmtDelayDone, o.PenalizeActual, o.LatestDeliveryDate, o.Approved1At, o.Approved2At, o.ApprovedBy1, o.RejectReason, o.RejectedAt,   // #1391 §12, ApprovedDate2
                o.DepositDutyEndDate, o.GrtEndDate, o.CarDueDate, o.ApprovedDateOld, o.DepositDutyEndDateOld, o.GrtEndDateOld, o.CarDueDateOld, o.UpdDTime, o.UpdBy,
                o.CreatedDate, o.CreatedBy, o.ApprovedDate1, o.ApprovedBy2,
                count = lines.Count, lines, qty = lines.Sum(x => x.RequestedQuantity) });
        }).RequireAuthorization();


        // ⚠️ ĐÃ BỎ `/api/salesorders/{no}/send`: nguồn KHÔNG có bước "gửi đơn" — `OrderSOCreate_New20181119`
        //    tạo thẳng `SOStatus = "P"`. "Draft"/"Sent" là hai trạng thái port cũ tự đặt.

        // 🔴 HUỶ đơn hàng — `OrderSOCancel_New20181119` (Biz.HTC.WH.cs:24674-24782): chỉ từ "P", sang "C".
        //    Nguồn phân biệt **Huỷ ("C")** với **Từ chối ("R")** là hai đường khác nhau; port cũ thiếu hẳn Huỷ.
        // ===== #B38 AUDIT PARITY `OrderSOCancel_New20181119` (`FrmMngOrderDealer` → `sv.CancelSalesOrder`) =====
        // Trace: `SalesService.CancelSalesOrder(List<string> lstSoCode)` (`:318`) — **nhận DANH SÁCH mã đơn** và
        //   gọi WS `OrderSOCancel` **từng mã một trong vòng lặp**, trả `Hashtable<soCode, bool>`; mã nào lỗi thì
        //   để `false`, **không làm hỏng các mã còn lại**.
        // 🔴 GAP 1 — thiếu `myCommon_CheckDealer(…, TConst.Flag.Active)` (`:24747`): đại lý của đơn phải TỒN TẠI.
        // 🔴 GAP 2 — thiếu `myCommon_CheckAccessDealerData(BUPattern, Mst_Dealer.BUCode)` (`:24755`) — RBAC phạm vi.
        // 🔴 GAP 3 — `alColumnEffective` của nguồn có **ĐÚNG MỘT cột: `SOStatus`** (`:24765`). Port cũ còn ghi
        //    `RejectReason` + `RejectedAt` — **cột NGOÀI nguồn**, và tệ hơn: mượn cột của đường **TỪ CHỐI ("R")**
        //    cho hành động **HUỶ ("C")**, làm nhoè đúng hai đường mà nguồn cố tình tách. Đã bỏ.
        // ⚠️ **DÒNG COMMENT, KHÔNG PORT**: guard `OrderSOCancel_Expired` (không cho đại lý huỷ đơn Plan sau ngày
        //    15) nằm trong `if` **vẫn còn** nhưng **thân đã bị comment sạch** (`:24761-24772`), kèm chú thích
        //    nguồn *"20110525.HoangTV: Requested by DucLA: Ignore this check."* ⇒ port dòng ACTIVE = **không chặn**.
        app.MapPost("/api/salesorders/{no}/cancel", async (string no, AppDbContext db, ITenantContext t,
            string? buPattern) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.SalesOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SoCode == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_OrdSOCodeNotFound", no });
            // `myOrder_CheckSO(…, Flag.Active, Stage.Pending)`
            if (o.Status != "P") return Results.BadRequest(new { error = "CommonAppData_OrdSOStatusNotMatched", guard = "myOrder_CheckSO(SOStatus=P)" });
            // GAP 1 — `myCommon_CheckDealer(…, Flag.Active)`
            var d = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == o.DealerCode);
            if (d is null) return Results.BadRequest(new { error = $"Đại lý {o.DealerCode} của đơn không tồn tại.", guard = "myCommon_CheckDealer" });
            // GAP 2 — `myCommon_CheckAccessDealerData(BUPattern, BUCode)`
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            if (pattern is not null && !(d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                return Results.BadRequest(new { error = $"Ngoài phạm vi dữ liệu: BUCode {d.BUCode} không thuộc {buPattern}.", guard = "myCommon_CheckAccessDealerData" });

            o.Status = "C";   // GAP 3 — alColumnEffective của nguồn CHỈ có SOStatus
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                o.SoCode, status = o.Status, statusName = "Huỷ",
                columnsWritten = new[] { "SOStatus" },
                note = "Nguồn KHÔNG ghi lý do/người/thời điểm huỷ — huỷ ('C') và từ chối ('R') là hai đường tách biệt.",
                expiredGuard = "OrderSOCancel_Expired ở nguồn đã bị COMMENT (Requested by DucLA: Ignore this check) — không port."
            });
        }).RequireAuthorization();


        // #B38 — HUỶ HÀNG LOẠT, đúng khuôn `SalesService.CancelSalesOrder(List<string>)`:
        // 🔴 nguồn **KHÔNG dùng một transaction chung**: nó lặp từng mã, gọi WS riêng lẻ, và trả
        //    `Hashtable<soCode, bool>` — mã nào lỗi thì `false`, **các mã còn lại vẫn được huỷ**.
        //    Vì vậy endpoint này trả **kết quả TỪNG MÃ** thay vì fail cả lô ở mã hỏng đầu tiên.

        // ===== #B43 CỜ ĐÃ XỬ LÝ PHẠT TRẢ CHẬM — `OrderSO_Upd_02_New20181119` (`FrmMngOrderHtc`) =====
        // Trace LIVE: `FrmMngOrderHtc` (`:706-726`) → `salesSV.OrDerSOFlagDone(so)` (`SalesService.cs:259`)
        //   → WS `OrderSO_Upd_02` (`WSHTC.asmx.cs:6966`) → **`_biz.OrderSO_Upd_02_New20181119`**
        //   (`DataWH/Biz.HTC.WH.cs:26469`). Bản chết: `Delete.BizHTC.Report.cs:69001` (`_New20181115`),
        //   `Biz.HTC.WH.Rel.20230823.cs:24720` (ngoài csproj).
        // 🔴 **`SearchSO` của màn này ĐÃ CHẾT**: bị comment ở **cả ba tầng** — form (`:357-358`),
        //    `SalesService.cs:558` và `:771`. Tra theo tên hàm sẽ tưởng màn có chức năng tìm kiếm; **không có**.
        //    Nghiệp vụ GHI duy nhất còn sống của màn là cờ này ⇒ port đúng phần còn sống.
        // 🔴 `alColumnEffective` đúng **MỘT cột**: `FlagPmtDelayDone` (`:26597`), giá trị lấy thẳng từ input.
        // 🔴 Bốn guard: `myCommon_CheckHTCDirect(Flag.Active)` — **dòng ACTIVE**; `myOrder_CheckSO(Flag.Active,
        //    **Stage.Approved2**)` — đơn phải đã **duyệt cấp 2**; `myCommon_CheckDealer(Active, Active)`;
        //    `myCommon_CheckAccessDealerData(BUPattern, BUCode)`.
        // 🔴 Form chỉ gửi khi giá trị thuộc đúng **{"0","1"}** (`FrmMngOrderHtc.cs:611-617`) — không tự chế
        //    giá trị khác; và **lặp từng đơn**, lỗi một đơn thì `break` (dừng hẳn), không bỏ qua như huỷ đơn (#B38).

        // ===== #B44 KIỂM TRA TRƯỚC KHI TẠO GIAO DỊCH BÁN LẺ — `DealerSalesDealWarning_New20181119` =====
        // Trace LIVE: `FrmNewDealFromRetail` → `salesSv.InsertDealWarning(deal)` (`DealerService.cs:1109`)
        //   → WS `DealerSalesDealWarning` (`WSHTC.asmx.cs:25756`) → **`_biz.DealerSalesDealWarning_New20181119`**
        //   (`DataWH/Biz.HTC.WH.cs:91694`). Bản chết: `BizHTC.DealerSales.cs:4511` (`_New20181115`),
        //   `Delete.BizHTC.DealerSales.cs:3213`, `Biz.HTC.WH.Rel.20230823.cs:87757`.
        // 🔴 Đây là **BƯỚC RIÊNG, chạy TRƯỚC** `InsertDeal` — form gọi hàm này để **cảnh báo** rồi mới lưu.
        //    Port cũ chỉ có `DealerSalesDealCreate`, **thiếu hẳn bước cảnh báo** ⇒ người dùng mất hẳn lớp
        //    kiểm tra "xe không khớp hợp đồng đại lý" trước khi ghi.
        // 🔴 HAI mức, khác hẳn nhau — đừng gộp:
        //   · **LỖI CỨNG** `_InputDetailNotInDlrContract`: bộ **(ModelCode, SpecCode)** của xe **không có**
        //     trong hợp đồng đại lý (`:91963-91975`). Chú ý: **chỉ so Model+Spec, KHÔNG so màu**.
        //   · **CẢNH BÁO** `_InputDetailNotColorDlrContract`: hợp đồng **có** (Model, Spec) nhưng **màu khác**
        //     — điều kiện chính xác `arrColor.Count() > 0 && arrColorOther.Count() <= 0` (`:92022`), tức
        //     "tồn tại dòng cùng Model+Spec màu KHÁC, và KHÔNG có dòng đúng màu này". Gom **tất cả** dòng
        //     lệch màu rồi mới ném **một** lỗi liệt kê đủ (`:92073-92077`).
        // ⚠️ **DÒNG COMMENT, KHÔNG PORT**: guard `_InputDetailValidQtyColor` (so SỐ LƯỢNG theo màu) đã bị rem
        //    (`:92035-92042`) kèm chú thích nguồn *"20140324 case của anh Hương tạm thời rem lại"* — có ví dụ
        //    nghiệp vụ đi kèm. Port theo dòng ACTIVE ⇒ **không kiểm số lượng theo màu**.
        app.MapPost("/api/dealerdeals/warning", async (DealerDealDto dto, AppDbContext db, ITenantContext t) =>
        {
            // Các guard đầu giống hệt `DealerSalesDealCreate` (nguồn chạy lại toàn bộ) — kiểm phần cốt lõi.
            if (string.IsNullOrWhiteSpace(dto.DlrContractNo))
                return Results.BadRequest(new { error = "Thiếu số hợp đồng đại lý.", guard = "DealerSalesDealCreate_InvalidDlrContractNo" });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.CarId)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Chưa chọn xe.", guard = "DealerSalesDealCreate_TableDetailBeBlank" });
            var dupe = cars.GroupBy(c => c.CarId.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"Xe {dupe.Key} bị trùng!", guard = "DealerSalesDealCreate_DuplicateKeyDetail" });

            var ctrNo = dto.DlrContractNo!.Trim();
            // `dtContractDtl` — các dòng của hợp đồng đại lý.
            var ctrDtls = await db.DlrContractDetails.Where(x => x.OrgId == t.OrgId && x.DlrContractNo == ctrNo)
                .Select(x => new { x.ModelCode, x.SpecCode, x.ColorCode }).ToListAsync();

            var vins = cars.Select(c => c.CarId.Trim().ToUpperInvariant()).ToList();
            var vinInfo = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN))
                .Select(c => new { c.VIN, c.ModelCode, c.SpecCode, c.ColorCode }).ToListAsync();

            var colorWarnings = new List<object>();
            foreach (var vin in vins)
            {
                var v = vinInfo.FirstOrDefault(x => x.VIN == vin);
                if (v is null) return Results.BadRequest(new { error = $"Xe {vin} chưa khai báo trên hệ thống." });
                var model = (v.ModelCode ?? "").Trim(); var spec = (v.SpecCode ?? "").Trim(); var color = (v.ColorCode ?? "").Trim();

                // LỖI CỨNG — chỉ so (Model, Spec), KHÔNG so màu.
                var sameModelSpec = ctrDtls.Where(x => (x.ModelCode ?? "").Trim() == model && (x.SpecCode ?? "").Trim() == spec).ToList();
                if (sameModelSpec.Count == 0)
                    return Results.BadRequest(new
                    {
                        error = $"Xe {vin} (model {model}, spec {spec}) không nằm trong hợp đồng đại lý {ctrNo}.",
                        guard = "DealerSalesDealWarning_InputDetailNotInDlrContract"
                    });

                // CẢNH BÁO — có cùng Model+Spec màu KHÁC, nhưng KHÔNG có dòng đúng màu này.
                var exactColor = sameModelSpec.Count(x => (x.ColorCode ?? "").Trim() == color);
                var otherColor = sameModelSpec.Count(x => (x.ColorCode ?? "").Trim() != color);
                if (otherColor > 0 && exactColor <= 0)
                    colorWarnings.Add(new { vin, modelCode = model, specCode = spec, colorCode = color });
            }

            if (colorWarnings.Count > 0)
                return Results.BadRequest(new
                {
                    error = "Có xe không đúng màu so với hợp đồng đại lý.",
                    guard = "DealerSalesDealWarning_InputDetailNotColorDlrContract",
                    isWarning = true,      // `CmUtils.CMyDataSet.SetWarning(ref mdsFinal, true)` của nguồn
                    items = colorWarnings,
                    note = "Nguồn gom TẤT CẢ dòng lệch màu rồi mới ném MỘT lỗi liệt kê đủ, không dừng ở dòng đầu."
                });

            return Results.Ok(new
            {
                ok = true, cars = vins.Count, dlrContractNo = ctrNo,
                checkedRules = new[] { "InputDetailNotInDlrContract (Model+Spec, KHÔNG so màu)", "InputDetailNotColorDlrContract (cảnh báo lệch màu)" },
                notPorted = "Guard _InputDetailValidQtyColor (so SỐ LƯỢNG theo màu) đã bị REM ở nguồn (:92035-92042, '20140324 case của anh Hương tạm thời rem lại') — không port."
            });
        }).RequireAuthorization();

        app.MapPost("/api/salesorders/flag-pmtdelay-done", async (List<SoFlagDoneDto> rows, AppDbContext db,
            ITenantContext t, string? flagDirect, string? buPattern) =>
        {
            var list = (rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.SOCode)).ToList();
            if (list.Count == 0) return Results.BadRequest(new { error = "Không có đơn hàng thay đổi" });   // nguyên văn thông báo của form
            // `myCommon_CheckHTCDirect(Flag.Active)` — dòng ACTIVE.
            if (flagDirect == "0")
                return Results.BadRequest(new { error = "Chỉ người dùng HTC trực tiếp (FlagDirect='1') được cập nhật cờ này.", guard = "myCommon_CheckHTCDirect" });
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            var codes = list.Select(r => r.SOCode!.Trim().ToUpperInvariant()).Distinct().ToList();
            var orders = await db.SalesOrders.Where(o => o.OrgId == t.OrgId && codes.Contains(o.SoCode)).ToListAsync();
            var dealerCodes = orders.Select(o => o.DealerCode).Distinct().ToList();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && dealerCodes.Contains(d.DealerCode))
                .Select(d => new { d.DealerCode, d.BUCode, d.FlagActive, d.Status }).ToListAsync();

            // Nguồn lặp từng đơn; form **dừng hẳn** ở đơn lỗi đầu tiên (`break`) — port giữ đúng: validate hết trước.
            foreach (var r in list)
            {
                var code = r.SOCode!.Trim().ToUpperInvariant();
                var flag = (r.FlagPmtDelayDone ?? "").Trim();
                // Form chỉ gửi khi thuộc {"0","1"} — không đẻ giá trị ngoài từ vựng nguồn.
                if (flag is not ("0" or "1"))
                    return Results.BadRequest(new { error = $"Đơn {code}: FlagPmtDelayDone phải là '0' hoặc '1'.", allowed = new[] { "0", "1" } });
                var o = orders.FirstOrDefault(x => x.SoCode == code);
                if (o is null) return Results.BadRequest(new { error = $"Không tìm thấy đơn hàng {code}." });
                // `myOrder_CheckSO(…, Stage.Approved2)`
                if (o.Status != "A2")
                    return Results.BadRequest(new { error = $"Đơn {code} đang ở '{o.Status}' — chỉ đơn đã duyệt cấp 2 ('A2') mới đặt được cờ.", guard = "myOrder_CheckSO(Stage.Approved2)" });
                // `myCommon_CheckDealer(Active, Active)`
                var d = dealers.FirstOrDefault(x => x.DealerCode == o.DealerCode);
                if (d is null) return Results.BadRequest(new { error = $"Đại lý {o.DealerCode} của đơn {code} không tồn tại.", guard = "myCommon_CheckDealer" });
                if ((d.FlagActive ?? d.Status) == "0")
                    return Results.BadRequest(new { error = $"Đại lý {o.DealerCode} đang ngưng hoạt động.", guard = "myCommon_CheckDealer(FlagActive)" });
                // `myCommon_CheckAccessDealerData(BUPattern, BUCode)`
                if (pattern is not null && !(d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                    return Results.BadRequest(new { error = $"Ngoài phạm vi dữ liệu: BUCode {d.BUCode} không thuộc {buPattern}.", guard = "myCommon_CheckAccessDealerData" });
            }

            foreach (var r in list)
            {
                var o = orders.First(x => x.SoCode == r.SOCode!.Trim().ToUpperInvariant());
                o.FlagPmtDelayDone = r.FlagPmtDelayDone!.Trim();   // alColumnEffective: ĐÚNG một cột
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                updated = list.Count, soCodes = codes,
                columnsWritten = new[] { "FlagPmtDelayDone" },
                deadFunctionNote = "SearchSO của FrmMngOrderHtc đã bị comment ở CẢ BA tầng (form + SalesService:558 + :771) — màn không còn chức năng tìm kiếm ở hệ nguồn.",
                errorPolicy = "Form dừng hẳn ở đơn lỗi đầu tiên (break) — khác huỷ đơn hàng loạt (#B38) vốn bỏ qua đơn lỗi."
            });
        }).RequireAuthorization();

        app.MapPost("/api/salesorders/cancel-multi", async (List<string> soCodes, AppDbContext db,
            ITenantContext t, string? buPattern) =>
        {
            var codes = (soCodes ?? new()).Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToUpperInvariant()).Distinct().ToList();
            if (codes.Count == 0) return Results.BadRequest(new { error = "Chưa chọn đơn hàng nào để huỷ." });
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            var orders = await db.SalesOrders.Where(x => x.OrgId == t.OrgId && codes.Contains(x.SoCode)).ToListAsync();
            var dealerCodes = orders.Select(x => x.DealerCode).Distinct().ToList();
            var dealers = await db.Dealers.Where(x => x.OrgId == t.OrgId && dealerCodes.Contains(x.DealerCode))
                .Select(x => new { x.DealerCode, x.BUCode }).ToListAsync();

            var results = new List<object>(); int nOk = 0;
            foreach (var code in codes)
            {
                var o = orders.FirstOrDefault(x => x.SoCode == code);
                if (o is null) { results.Add(new { soCode = code, ok = false, reason = "Không tìm thấy đơn hàng." }); continue; }
                if (o.Status != "P") { results.Add(new { soCode = code, ok = false, reason = $"Đơn đang ở '{o.Status}', chỉ huỷ được đơn 'P'." }); continue; }
                var d = dealers.FirstOrDefault(x => x.DealerCode == o.DealerCode);
                if (d is null) { results.Add(new { soCode = code, ok = false, reason = $"Đại lý {o.DealerCode} không tồn tại." }); continue; }
                if (pattern is not null && !(d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                { results.Add(new { soCode = code, ok = false, reason = $"Ngoài phạm vi dữ liệu (BUCode {d.BUCode})." }); continue; }
                o.Status = "C";
                results.Add(new { soCode = code, ok = true, reason = (string?)null }); nOk++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                total = codes.Count, cancelled = nOk,
                results,
                perCodeRule = "Nguồn lặp từng mã, lỗi một mã KHÔNG chặn các mã còn lại (Hashtable<soCode,bool>)."
            });
        }).RequireAuthorization();


        // Duyệt cấp 1 (FrmOrderApprove): chính sách bán + tháng dự kiến/SX/ngày giao + SL duyệt từng dòng; mọi dòng phải có năm SX
        app.MapPost("/api/salesorders/{no}/approve1", async (string no, SoApprove1Dto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.SalesOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SoCode == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_OrdSOCodeNotFound", no });
            if (o.Status != "P") return Results.BadRequest(new { error = "CommonAppData_OrdSOStatusNotMatched" });
            var lines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && l.SalesOrderId == o.Id).ToListAsync();
            if (lines.Any(l => string.IsNullOrWhiteSpace(l.YearProduction)))
                return Results.BadRequest(new { error = "OrderSOApprove1_WorkingDayNotBeSet" });

            // 🔴 Nguồn duyệt cấp 1 nhận TOÀN BỘ dòng chi tiết từ người duyệt và guard rất chặt
            //    (`OrderSOApprove1_new20181119`, Biz.HTC.WH.cs:25389-25485). Port cũ tự gán SL duyệt = SL yêu cầu.
            var inLines = dto.Lines ?? new();
            if (inLines.Count == 0)
                return Results.BadRequest(new { error = "OrderSOApprove1_TableDetailBeBlank" });
            if (inLines.Count != lines.Count)
                return Results.BadRequest(new { error = "OrderSOApprove1_InvalidDetailRowCount", count = inLines.Count, expected = lines.Count });
            // Khoá đối chiếu ĐÚNG nguồn: |SOCode||SpecCode||ModelCode||ColorCode| — ColorCode là một phần khoá.
            static string LineKey(string so, string? spec, string model, string? color) => $"|{so}||{spec}||{model}||{color}|";
            var inByKey = new Dictionary<string, SoApprove1LineDto>();
            foreach (var il in inLines)
            {
                var k = LineKey(o.SoCode, il.SpecCode, il.ModelCode ?? "", il.ColorCode);
                if (inByKey.ContainsKey(k))
                    return Results.BadRequest(new { error = "OrderSOApprove1_DuplicateKeyDetail", key = k });
                inByKey[k] = il;
            }
            foreach (var l in lines)
            {
                if (!inByKey.TryGetValue(LineKey(o.SoCode, l.SpecCode, l.ModelCode, l.ColorCode), out var il))
                    return Results.BadRequest(new { error = "OrderSOApprove1_InputDetailNotCorrespondingWithDB", key = $"{l.ModelCode}/{l.SpecCode}/{l.ColorCode}" });
                if (il.ApprovedQuantity < 0)
                    return Results.BadRequest(new { error = "OrderSOApprove1_InvalidDetailApprovedQuantity", model = l.ModelCode });
                // Nguồn bắt buộc UnitPriceInit **>= 1.0** (không phải chỉ > 0).
                if (il.UnitPriceInit < 1.0m)
                    return Results.BadRequest(new { error = "OrderSOApprove1_InvalidDetailUnitPriceInit", model = l.ModelCode });
                l.ApprovedQuantity = il.ApprovedQuantity;
                l.ApprovedDate = il.ApprovedDate;
                l.UnitPriceInit = il.UnitPriceInit;
                l.MapVINRanking = 5.0m;   // nguồn gán CỨNG 5.0, cố tình không lấy input (dòng `dr["MapVINRanking"] = 5.0;`)
                l.Remark = il.Remark;
            }
            o.SPCode = dto.SPCode; o.SalesPolicy = dto.SalesPolicy; o.ExpectedMonth = dto.ExpectedMonth;
            o.ProductionMonth = dto.ProductionMonth; o.LatestDeliveryDate = dto.LatestDeliveryDate;
            o.Status = "A1"; o.Approved1At = DateTime.Now; o.ApprovedDate1 = DateTime.Now;
            o.ApprovedBy1 = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { o.SoCode, status = o.Status, statusName = "Duyệt cấp 1", approvedLines = lines.Count });
        }).RequireAuthorization();


        // Duyệt cấp 2 (duyệt cuối)
        // 🔴 Duyệt cấp 2 — `OrderSOApprove2_New20181119` (Biz.HTC.WH.cs:25698-25813). Vào từ "A1".
        //    Nguồn có **HAI ngả trong CÙNG một hàm**: mặc định → "A2"; nếu `strFlagUnapprove = Flag.Active`
        //    thì **BỎ DUYỆT, trả đơn về "P"**. Port cũ thiếu hẳn ngả bỏ duyệt.
        app.MapPost("/api/salesorders/{no}/approve2", async (string no, AppDbContext db, ITenantContext t, bool? unapprove, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.SalesOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SoCode == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_OrdSOCodeNotFound", no });
            if (o.Status != "A1") return Results.BadRequest(new { error = "CommonAppData_OrdSOStatusNotMatched" });
            if (unapprove == true)
            {
                o.Status = "P"; o.Approved1At = null; o.Approved2At = null; o.ApprovedDate1 = null; o.ApprovedBy2 = null;
                await db.SaveChangesAsync();
                return Results.Ok(new { o.SoCode, status = o.Status, statusName = "Chờ duyệt (đã bỏ duyệt)" });
            }
            o.Status = "A2"; o.Approved2At = DateTime.Now;
            o.ApprovedBy2 = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { o.SoCode, status = o.Status, statusName = "Duyệt cấp 2" });
        }).RequireAuthorization();


        app.MapPost("/api/salesorders/{no}/reject", async (string no, SoRejectDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.SalesOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SoCode == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_OrdSOCodeNotFound", no });
            // 🔴 Nguồn (`OrderSOReject_New201811119`) guard `strSOStatusListToCheck = Stage.Pending` ⇒ **CHỈ từ "P"**.
            //    Port cũ cho từ chối cả đơn đã duyệt cấp 1 — guard RỘNG hơn nguồn (sai chiều).
            if (o.Status != "P") return Results.BadRequest(new { error = "CommonAppData_OrdSOStatusNotMatched" });
            o.Status = "R"; o.RejectReason = dto.Reason; o.RejectedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { o.SoCode, status = o.Status });
        }).RequireAuthorization();


        // ===== #B77 TÍNH LẠI BA MỐC HẠN CỦA ĐƠN BÁN — `Ord_SalesOrder_Update_Calc` =====
        // Trace LIVE: WS `Ord_SalesOrder_Update_Calc` (`WSHTC.asmx.cs:95559`) →
        //   **`_biz.Ord_SalesOrder_Update_Calc`** (`DataWH/Biz.HTC.WH.My.cs:20631`) — **KHÔNG có hậu tố
        //   `_NewYYYYMMDD`**, hiếm gặp; hàm dùng chung `mySql_GetClauseSelect_Mst_Calendar_GetForDayT()`
        //   (`BizHTC.Common.cs:1682`).
        //   3B đo thật, **khớp cả 2 máy**: start=20631 md5 `95d1d482a1736df64afc3797748a2d73`.
        // 🔴 **"NGÀY THỨ T" LÀ NGÀY LÀM VIỆC THỨ T, KHÔNG PHẢI CỘNG T NGÀY LỊCH.** Cơ chế của nguồn:
        //      `select identity(bigint, 0, 1) MyIdxSeq, … into #tbl_Mst_Calendar_Filter from Mst_Calendar`
        //        `where CalendarType = 'WorkingDay' and StatusValue = 0 and Date >= @strMCALDate_From`
        //      rồi `left join … on t.MyIdxSeq + @nDayT = t1.MyIdxSeq`
        //    ⇒ đánh số **liên tiếp CÁC NGÀY LÀM VIỆC** đã lọc, rồi nhảy **T VỊ TRÍ** trong dãy đó.
        //    ⚠️ **`StatusValue = 0` NGHĨA LÀ NGÀY LÀM VIỆC** (0 = không nghỉ) — cả hai mệnh đề đều kèm chú
        //      thích *"Only WorkingDay"*. Hiểu ngược dấu là lệch toàn bộ mốc hạn.
        //    ⚠️ Cửa sổ lọc bắt đầu từ **`@strMCALDate_From` = `ApprovedDate`**, nên `MyIdxSeq = 0` chính là
        //      ngày làm việc **đầu tiên >= ngày duyệt**; không phải chỉ số toàn cục.
        // 🔴 **BA MỐC, HAI CƠ CHẾ KHÁC NHAU — đừng gộp**:
        //    1) `DepositDutyEndDate` (ngày ĐL cam kết thanh toán **hết cọc**) = ngày **làm việc** thứ
        //       `Calendar_DepositDuty_DayT` kể từ `f_WorkingDate_Get_01(ApprovedDate)`.
        //    2) `GrtEndDate` (ngày hết hạn **phát hành bảo lãnh**) = cùng cơ chế, tham số **riêng**
        //       `Calendar_GrtDuty_DayT` (chú thích nguồn: **7 ngày**).
        //    3) `CarDueDate` (ngày đến hạn **trả xe** cho ĐL) = `DepositDutyEndDate` **+ số NGÀY LỊCH**
        //       (`dateadd(dd, …)`), **không** phải ngày làm việc.
        // 🔴 **Bảng số ngày của `CarDueDate` và cái bẫy `else`**:
        //      `AssemblyStatus='CKD'` và `FlagAmbulance='0'` ⇒ **45**
        //      `AssemblyStatus='CBU'` và `FlagAmbulance='0'` ⇒ **60**
        //      **else** ⇒ **80**
        //    ⚠️ Nguồn `left join Mst_CarSpec` (theo **CẢ `SpecCode` VÀ `ModelCode`**). Dòng **không khớp spec**
        //      có `AssemblyStatus` NULL ⇒ rơi vào `else` và **im lặng nhận 80 ngày**, KHÔNG báo lỗi. Nghĩa là
        //      `else 80` gánh **hai** nhóm rất khác nhau: xe cứu thương (đúng ý đồ) và **spec sai/thiếu** (lỗi
        //      dữ liệu bị che). Port trả `noSpecMatchCount` để đo, **không tự đổi thành lỗi**.
        // 🔴 **HAI HẬU KIỂM CHẶN CỨNG**: sau khi điền, nguồn `select * … where DepositDutyEndDate is null`
        //    (và tương tự `GrtEndDate is null`); **còn bất kỳ dòng NULL nào ⇒ NÉM**
        //    `…_WorkingDayNotBeSet` / `…_WorkingDayNotBeSet_GrtDateEnd`, kèm 7 tham số chẩn đoán từ `Rows[0]`.
        //    ⇒ **Lịch làm việc chưa khai báo đủ xa là CẢ LỆNH HỎNG**, không phải "để trống rồi tính sau".
        //    Port giữ đúng: thiếu lịch ⇒ trả lỗi đó, **không** ghi mốc nào.
        // 🔴 Bước 1 luôn chạy trước: `update Ord_SalesOrderDetail set ApprovedDate = @strApprovedDate
        //    where SOCode = @strSOCode` — **mọi dòng** của đơn, không lọc thêm.
        // 🔴 Nguồn ghi **cả `_dbMain` và `_dbWH`** ở **cả bốn** bước (cùng khuôn #B75/#B76).
        // 📌 NỢ: hai tham số `Calendar_DepositDuty_DayT` / `Calendar_GrtDuty_DayT` nằm ở bảng tham số hệ thống
        //    (`myUtils_GetParamsRaw`) **chưa có trong MiniHTC**. **KHÔNG đoán**: nhận qua query
        //    `depositDutyDayT` / `grtDutyDayT`; thiếu ⇒ trả `Ord_SalesOrder_Update_Calc_ParamNotSet`.
        //    Riêng `grtDutyDayT` có chú thích nguồn ghi 7 nhưng **vẫn không mặc định** — chú thích không phải dữ liệu.
        app.MapPost("/api/salesorders/{no}/recalc-duedates", async (
            string no, AppDbContext db, ITenantContext t,
            DateTime? approvedDate, int? depositDutyDayT, int? grtDutyDayT) =>
        {
            var soCode = (no ?? "").Trim().ToUpperInvariant();
            if (soCode.Length < 1)
                return Results.BadRequest(new { error = "Ord_SalesOrder_Update_Calc_SOCodeEmpty" });
            if (approvedDate is null)
                return Results.BadRequest(new { error = "Ord_SalesOrder_Update_Calc_ApprovedDateEmpty", check = new { SOCode = soCode } });
            if (depositDutyDayT is null || grtDutyDayT is null)
                return Results.BadRequest(new
                {
                    error = "Ord_SalesOrder_Update_Calc_ParamNotSet",
                    missing = new[] { depositDutyDayT is null ? "Calendar_DepositDuty_DayT" : null,
                                      grtDutyDayT is null ? "Calendar_GrtDuty_DayT" : null }.Where(x => x != null),
                    note = "Hai tham so nay nam o bang tham so he thong (myUtils_GetParamsRaw) chua co trong MiniHTC. KHONG doan gia tri - phai truyen vao."
                });

            var so = await db.SalesOrders.FirstOrDefaultAsync(o => o.OrgId == t.OrgId && o.SoCode == soCode);
            if (so is null)
                return Results.BadRequest(new { error = "Ord_SalesOrder_Update_Calc_SOCodeNotFound", check = new { SOCode = soCode } });

            var appr = approvedDate.Value.Date;
            var lines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && l.SalesOrderId == so.Id).ToListAsync();

            // ---- Bước 1: mọi dòng của đơn nhận ApprovedDate.
            foreach (var l in lines) l.ApprovedDate = appr;

            // ---- Dãy NGÀY LÀM VIỆC kể từ ApprovedDate (`StatusValue = 0` = ngày làm việc).
            var workDays = await db.MstCalendars
                .Where(c => c.OrgId == t.OrgId && c.CalendarType == "WorkingDay" && c.StatusValue == "0" && c.Date >= appr)
                .OrderBy(c => c.Date).Select(c => c.Date).ToListAsync();
            // `f_WorkingDate_Get_01(ApprovedDate)` — ngày làm việc đầu tiên >= ngày duyệt = phần tử MyIdxSeq 0.
            DateTime? DayT(int n) => (n >= 0 && n < workDays.Count) ? workDays[n] : (DateTime?)null;

            var depositEnd = DayT(depositDutyDayT.Value);
            var grtEnd = DayT(grtDutyDayT.Value);

            // ---- Hậu kiểm 1: còn dòng nào NULL ⇒ NÉM (không ghi gì).
            if (depositEnd is null)
            {
                var r0 = lines.FirstOrDefault();
                return Results.BadRequest(new
                {
                    error = "Ord_SalesOrder_Update_Calc_WorkingDayNotBeSet",
                    check = new
                    {
                        RowCount = lines.Count, SOCode = soCode, r0?.SpecCode, r0?.ModelCode, r0?.ColorCode,
                        ApprovedDate = appr, DepositDutyEndDate = (DateTime?)null
                    },
                    calendarNote = $"Lich lam viec chi co {workDays.Count} ngay tu {appr:yyyy-MM-dd} tro di, can it nhat {depositDutyDayT + 1}. Nguon NEM loi nay chu KHONG de trong roi tinh sau."
                });
            }
            if (grtEnd is null)
            {
                var r0 = lines.FirstOrDefault();
                return Results.BadRequest(new
                {
                    error = "Ord_SalesOrder_Update_Calc_WorkingDayNotBeSet_GrtDateEnd",
                    check = new
                    {
                        RowCount = lines.Count, SOCode = soCode, r0?.SpecCode, r0?.ModelCode, r0?.ColorCode,
                        ApprovedDate = appr, GrtEndDate = (DateTime?)null
                    },
                    calendarNote = $"Lich lam viec chi co {workDays.Count} ngay tu {appr:yyyy-MM-dd} tro di, can it nhat {grtDutyDayT + 1}."
                });
            }

            foreach (var l in lines) { l.DepositDutyEndDate = depositEnd; l.GrtEndDate = grtEnd; }

            // ---- Bước 4: CarDueDate = DepositDutyEndDate + số NGÀY LỊCH theo spec.
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId)
                .Select(s => new { s.SpecCode, s.ModelCode, s.AssemblyStatus, s.FlagAmbulance }).ToListAsync();
            var noSpecMatchCount = 0;
            var byDays = new Dictionary<int, int>();
            foreach (var l in lines)
            {
                // `left join Mst_CarSpec` theo CẢ SpecCode VÀ ModelCode.
                var sp = specs.FirstOrDefault(s => s.SpecCode == (l.SpecCode ?? "") && (s.ModelCode ?? "") == l.ModelCode);
                if (sp is null) noSpecMatchCount++;
                var asm = sp?.AssemblyStatus;
                var amb = sp?.FlagAmbulance;
                // 🔴 `else 80` gánh CẢ xe cứu thương LẪN dòng không khớp spec (AssemblyStatus NULL).
                var nDay = (asm == "CKD" && amb == "0") ? 45
                         : (asm == "CBU" && amb == "0") ? 60
                         : 80;
                byDays.TryGetValue(nDay, out var c); byDays[nDay] = c + 1;
                l.CarDueDate = depositEnd.Value.AddDays(nDay);      // `dateadd(dd, …)` — NGÀY LỊCH.
            }

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                soCode, approvedDate = appr,
                depositDutyDayT, grtDutyDayT,
                depositDutyEndDate = depositEnd, grtEndDate = grtEnd,
                lineCount = lines.Count,
                noSpecMatchCount,
                carDueDayBreakdown = byDays.OrderBy(x => x.Key).Select(x => new { nDay = x.Key, lines = x.Value }).ToList(),
                items = lines.Select(l => new
                {
                    l.SpecCode, l.ModelCode, l.ColorCode, l.ApprovedDate,
                    l.DepositDutyEndDate, l.GrtEndDate, l.CarDueDate
                }).ToList(),
                dayTNote = "'Ngay thu T' la NGAY LAM VIEC THU T, KHONG phai cong T ngay lich: nguon danh so lien tiep cac ngay da loc (CalendarType='WorkingDay' AND StatusValue=0, Date >= ApprovedDate) bang identity(bigint,0,1) MyIdxSeq roi self-join 't.MyIdxSeq + @nDayT = t1.MyIdxSeq' de nhay T VI TRI trong day do.",
                statusValueNote = "StatusValue = 0 NGHIA LA NGAY LAM VIEC (0 = khong nghi) - ca hai menh de deu kem chu thich 'Only WorkingDay'. Hieu nguoc dau la lech toan bo moc han.",
                threeDatesNote = "BA MOC, HAI CO CHE: DepositDutyEndDate va GrtEndDate dung NGAY LAM VIEC thu N (hai tham so RIENG); con CarDueDate = DepositDutyEndDate + so NGAY LICH (dateadd(dd,...)). Dung gop lam mot.",
                carDueRuleNote = "So ngay cong vao CarDueDate: CKD+FlagAmbulance='0' => 45 | CBU+FlagAmbulance='0' => 60 | else => 80. CANH BAO: nguon left join Mst_CarSpec theo CA SpecCode VA ModelCode; dong KHONG KHOP SPEC co AssemblyStatus NULL nen roi vao 'else' va IM LANG nhan 80 ngay, KHONG bao loi. Vay 'else 80' ganh HAI nhom rat khac nhau: xe cuu thuong (dung y do) va SPEC SAI/THIEU (loi du lieu bi che). Da do bang noSpecMatchCount; KHONG tu doi thanh loi.",
                postCheckNote = "HAI HAU KIEM CHAN CUNG: sau khi dien, nguon select lai cac dong con NULL; CON BAT KY DONG NAO ==> NEM WorkingDayNotBeSet / WorkingDayNotBeSet_GrtDateEnd kem 7 tham so chan doan tu Rows[0]. Lich lam viec chua khai bao du xa la CA LENH HONG, khong phai 'de trong roi tinh sau'.",
                twoDbNote = "Nguon ghi CA _dbMain va _dbWH o ca BON buoc - cung khuon #B75/#B76, khong phai 2-phase commit.",
                noSuffixNote = "Ten biz KHONG co hau to _NewYYYYMMDD - hiem gap trong 2010.HTC; dung dung ten khi tra cuu.",
                paramDebt = "NO: Calendar_DepositDuty_DayT / Calendar_GrtDuty_DayT nam o bang tham so he thong chua co trong MiniHTC. KHONG doan - nhan qua query. Chu thich nguon ghi GrtDuty = 7 ngay nhung VAN KHONG dat mac dinh: chu thich khong phai du lieu."
            });
        }).RequireAuthorization();

        app.MapGet("/api/dms40/so-root-approvals", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.Dms40SoRootApprovals.Where(x => x.OrgId == t.OrgId).OrderByDescending(x => x.Id).Take(100)
                .Select(x => new { x.ApprovalNo, x.RuleType, x.AffectedCount, x.RunAt }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #5481 — hành vi HIỆN TẠI là stub (xem comment phía trên): blanket approve/cancel mọi SO Status=="P",
        // KHÔNG khớp thuật toán cung-cầu/FinishAuto thật. Giữ nguyên để không half-implement; đã ghi nợ đầy đủ.
        app.MapPost("/api/dms40/so-root-approvals/run", async (Dms40ApproveDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rule = (dto.RuleType ?? "").Trim();
            if (!_d4OsoraRules.Contains(rule)) return Results.BadRequest(new { error = "Luật không hợp lệ (Rule1|Rule2|Rule2A|Rule3|RuleCancel)." });
            var pending = await db.SalesOrders.Where(o => o.OrgId == t.OrgId && o.Status == "P").ToListAsync();
            var now = DateTime.Now;
            if (rule == "RuleCancel")
                foreach (var o in pending) { o.Status = "C"; o.RejectReason = "Hủy tự động (" + rule + ")"; o.RejectedAt = now; }
            else
                foreach (var o in pending) { o.Status = "A2"; o.Approved1At = now; o.Approved2At = now; }
            var no = "D4OSORA" + DateTime.Now.ToString("yyMMddHHmmss");
            var log = new Dms40SoRootApproval { OrgId = t.OrgId, ApprovalNo = no, RuleType = rule, AffectedCount = pending.Count, RunAt = now };
            db.Dms40SoRootApprovals.Add(log);
            await db.SaveChangesAsync();
            return Results.Ok(new { log.ApprovalNo, log.RuleType, affected = pending.Count });
        }).RequireAuthorization();


        // Đổi số đơn hàng SO (port 1:1 FrmOrderSOModify, DMSales.Foton/Sales). Chỉ đổi khi còn Draft; mã mới không được trùng.
        app.MapPost("/api/salesorders/{no}/rename-code", async (string no, SoRenameDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.SalesOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SoCode == no);
            if (o is null) return Results.NotFound(new { no });
            var newCode = (dto.NewSoCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(newCode)) return Results.BadRequest(new { error = "Chưa nhập số đơn hàng mới." });
            if (o.Status != "P") return Results.BadRequest(new { error = "Chỉ đổi số đơn hàng khi đơn còn chờ duyệt (P)." });
            if (newCode != no && await db.SalesOrders.AnyAsync(x => x.OrgId == t.OrgId && x.SoCode == newCode))
                return Results.BadRequest(new { error = $"Số đơn hàng '{newCode}' đã tồn tại." });
            var oldCode = o.SoCode;
            o.SoCode = newCode;
            await db.SaveChangesAsync();
            return Results.Ok(new { oldCode, newCode = o.SoCode });
        }).RequireAuthorization();


        // ===== Packing List (PackingList/PL — port 1:1 FrmNewPL/FrmMngPL, DMSales.Foton) =====
        // ===== #162: MỐC VÒNG ĐỜI XE THEO VIN (VIN_MyStatus) =====
        // Nguồn: DataWH/Biz.HTC.WH.cs:33899 (csproj 272) — ContractPackingListCreate_New20190923, ghi tại 35533.
        // BƯỚC 3B: hàm bắt đầu cùng dòng 33899 ở CẢ HAI máy, vùng 1767 dòng md5 d5407aae KHỚP.
        app.MapGet("/api/vinmystatus", async (AppDbContext db, ITenantContext t, string? vin, string? pending) =>
        {
            var q = db.VinMyStatuses.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.VIN == vin!.Trim().ToUpperInvariant());
            // "pending=1": xe đã dựng mốc nhưng CHƯA map VIN và CHƯA xuất kho — đúng trạng thái nguồn tạo ra.
            if (pending == "1") q = q.Where(x => x.MapDateTime == null && x.DeliveryOutDate == null);
            var items = await q.OrderByDescending(x => x.Id).Take(1000).Select(x => new {
                x.VIN, x.MapDateTime, x.DeliveryOutDate, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/packinglists", async (AppDbContext db, ITenantContext t, string? lc, string? port) =>
        {
            var query = db.PackingLists.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(lc)) query = query.Where(p => p.LcNo == lc);
            if (!string.IsNullOrWhiteSpace(port)) query = query.Where(p => p.PortCode == port);
            var items = await query.OrderByDescending(p => p.Id).Take(500).Select(p => new
            {
                p.PLNo, p.LcNo, p.PortCode, p.PLType, p.DeclarationNo, p.ShippingDateStart, p.ShippingDateEndExpected, p.ShippingDateEnd, p.PLStatus, p.CreatedAt,
                p.CreatedDate, p.CreatedBy,   // #Round124 §12: TblCT_PackingList.CreatedDate/CreatedBy
                p.LogLUDateTime, p.LogLUBy,   // #B81 §12
                vins = db.PackingListVins.Count(v => v.OrgId == t.OrgId && v.PLId == p.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/packinglists", async (PackingListDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.LcNo)) return Results.BadRequest(new { error = "Cần số LC.", errorCode = "ContractPackingListCreate_ImportantParamBeBlank" });
            if (dto.ShippingDateStart is null) return Results.BadRequest(new { error = "Chưa có thông tin ngày lên tàu.", errorCode = "ContractPackingListCreate_ImportantParamBeBlank" });
            if (dto.ShippingDateEndExpected is null) return Results.BadRequest(new { error = "Chưa có thông tin ngày DK đến cảng.", errorCode = "ContractPackingListCreate_ImportantParamBeBlank" });
            if (dto.ShippingDateEndExpected.Value < dto.ShippingDateStart.Value)
                return Results.BadRequest(new { error = "Ngày dự kiến đến cảng không được sớm hơn ngày lên tàu.", errorCode = "ContractPackingListCreate_InvalidShippingDateEndExpected" });
            var vins = (dto.Vins ?? new()).Where(v => !string.IsNullOrWhiteSpace(v.Vin)).ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "VIN trong danh sách không được trống!", errorCode = "ContractPackingListCreate_TableDetailBeBlank" });
            var dupe = vins.GroupBy(v => v.Vin.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bị trùng!", errorCode = "ContractPackingListCreate_DuplicateKeyDetail", vin = dupe.Key });
            var whoPl = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var nowPl = DateTime.Now;
            var no = "PL" + nowPl.ToString("yyMMddHHmmss");
            var p = new PackingList { OrgId = t.OrgId, PLNo = no, LcNo = dto.LcNo.Trim(), PortCode = dto.PortCode, PLType = dto.PLType, DeclarationNo = dto.DeclarationNo?.Trim(), ShippingDateStart = dto.ShippingDateStart.Value, ShippingDateEndExpected = dto.ShippingDateEndExpected.Value,
                CreatedDate = dto.CreatedDate ?? nowPl, CreatedBy = dto.CreatedBy ?? whoPl,   // #Round124 §12
                LogLUDateTime = nowPl, LogLUBy = whoPl,
                // 🔴 #123 parity CT_PackingList: nguồn gán ngày đến cảng THỰC TẾ bằng ngày dự kiến ngay khi tạo
                // (Biz.HTC.WH.cs:34688-34689), và đặt PLStatus = Stage.Finished ("F") NGAY — nhánh đặt "P" theo
                // PLType != HTMV đã bị COMMENT ở nguồn (34691-34693).
                ShippingDateEnd = dto.ShippingDateEndExpected.Value, PLStatus = "F" };
            db.PackingLists.Add(p); await db.SaveChangesAsync();
            foreach (var v in vins)
                db.PackingListVins.Add(new PackingListVin { OrgId = t.OrgId, PLId = p.Id, Vin = v.Vin.Trim().ToUpperInvariant(), CrateType = v.CrateType,
                    CreatedDate = v.CreatedDate ?? nowPl, CreatedBy = v.CreatedBy ?? whoPl, LogLUDateTime = nowPl, LogLUBy = whoPl });   // #Round124 §12
            // ===== #162 side-effect: nguồn `ContractPackingListCreate_New20190923` ghi BỐN bảng =====
            //   CT_PackingList · Car_VIN · VIN_MyStatus · Mng_Device_Car — port cũ chỉ có hai bảng đầu.
            foreach (var v in vins)
            {
                var vinUp = (v.Vin ?? "").Trim().ToUpperInvariant();
                // (1) dựng MỐC vòng đời cho VIN, hai mốc để NULL đúng như nguồn (điền ở bước sau).
                if (vinUp.Length > 0 && !await db.VinMyStatuses.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vinUp))
                    db.VinMyStatuses.Add(new VinMyStatus { OrgId = t.OrgId, VIN = vinUp,
                        MapDateTime = null, DeliveryOutDate = null, LogLUDateTime = nowPl, LogLUBy = whoPl });

                // (2) gắn THIẾT BỊ của xe: nguồn KHÔNG nhận từ đầu vào mà JOIN Mst_DeviceType_Spec
                //     theo Car_VIN.ActualSpec (lọc FlagActive='1') ⇒ suy ra theo SPEC THỰC TẾ của xe.
                var carVin = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN == vinUp);
                if (carVin is not null)
                {
                    if (!string.IsNullOrWhiteSpace(p.DeclarationNo)) carVin.DeclarationNo = p.DeclarationNo;
                    var devTypes = await db.DeviceTypeSpecs
                        .Where(d => d.OrgId == t.OrgId && d.SpecCode == carVin.SpecCode && d.FlagActive == "1")
                        .Select(d => d.DeviceTypeCode).Distinct().ToListAsync();
                    foreach (var dt in devTypes)
                    {
                        if (await db.DeviceCars.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vinUp && x.DeviceTypeCode == dt)) continue;
                        db.DeviceCars.Add(new DeviceCar { OrgId = t.OrgId, VIN = vinUp, ModelCode = carVin.ModelCode,
                            SpecCode = carVin.SpecCode, DeviceTypeCode = dt,
                            LogLUDateTime = nowPl, LogLUBy = whoPl });
                    }
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { p.PLNo, p.LcNo, p.DeclarationNo, vins = vins.Count, p.CreatedDate, p.CreatedBy, p.LogLUDateTime, p.LogLUBy });
        }).RequireAuthorization();


        app.MapGet("/api/storagetransactions/reftypes", () => Results.Ok(new
        {
            refTypes = storageRefTypeNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            note = "FlagInDay bật khi xe rời kho ngay trong ngày vào — chỉ tính phí lưu kho ngày đó cho kho xuất.",
        })).RequireAuthorization();


        app.MapGet("/api/storagetransactions", async (
            AppDbContext db, ITenantContext t, string? vin, string? refNo, string? refType, string? storageCode) =>
        {
            // #4762 — re-verify: Sto_StorageTransaction_AddX (Biz.HTC.WH.cs:212240) guard list khớp đúng (TableBeBlank/
            // DuplicateVIN/VINIsEmpty/RefNoIsEmpty/RefTypeIsEmpty/StorageCodeIsEmpty active; StorageCodeToIsEmpty/
            // DTimeToIsEmpty bị comment :212369/:212393 — Mini không port đúng 2 guard đã tắt này). FlagInDay SQL
            // (:212425-212442) khớp đúng logic Mini: kho ĐẾN của dòng cũ = kho ĐI dòng mới, cùng ngày.
            var qy = db.StorageTransactions.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) qy = qy.Where(x => x.Vin == vin);
            if (!string.IsNullOrWhiteSpace(refNo)) qy = qy.Where(x => x.RefNo == refNo);
            if (!string.IsNullOrWhiteSpace(refType)) qy = qy.Where(x => x.RefType == refType);
            if (!string.IsNullOrWhiteSpace(storageCode)) qy = qy.Where(x => x.StorageCode == storageCode || x.StorageCodeTo == storageCode);
            var items = await qy.OrderBy(x => x.Vin).ThenBy(x => x.DTimeFrom).Take(1000).Select(x => new
            {
                x.Id, x.Vin, x.RefNo, x.RefType, x.StorageCode, x.StorageCodeTo, x.DTimeFrom, x.DTimeTo,
                x.FlagInDay, x.Remark, x.CreatedBy, x.CreatedDTime,
                stillInStorage = x.StorageCodeTo == null,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, inStorage = items.Count(i => i.stillInStorage), items });
        }).RequireAuthorization();


        // Ghi giao dịch kho theo LÔ — port đủ chuỗi guard của Sto_StorageTransaction_AddX.
        app.MapPost("/api/storagetransactions", async (
            List<StorageTransactionDto> rows, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "Danh sách giao dịch kho trống." });

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var prepared = new List<StorageTransaction>();
            var actor = user.Identity?.Name ?? "system";

            foreach (var r in rows)
            {
                var vin = (r.Vin ?? "").Trim();
                // Guard nguồn: các trường BẮT BUỘC. StorageCodeTo/DTimeTo KHÔNG bắt buộc —
                // nguồn có sẵn 2 guard cho chúng nhưng đã COMMENT (luật "port dòng active").
                if (vin.Length == 0) return Results.BadRequest(new { error = "Có dòng thiếu số khung (VIN)." });
                var refNo = (r.RefNo ?? "").Trim();
                if (refNo.Length == 0) return Results.BadRequest(new { error = $"VIN {vin}: chưa nhập số chứng từ (RefNo)." });
                var refType = (r.RefType ?? "").Trim().ToUpperInvariant();
                if (refType.Length == 0) return Results.BadRequest(new { error = $"VIN {vin}: chưa nhập loại chứng từ (RefType)." });
                if (!storageRefTypeNames.ContainsKey(refType))
                    return Results.BadRequest(new { error = $"VIN {vin}: loại chứng từ không hợp lệ (chỉ PL/BBGN)." });
                var storageCode = (r.StorageCode ?? "").Trim();
                if (storageCode.Length == 0) return Results.BadRequest(new { error = $"VIN {vin}: chưa nhập mã kho." });
                if (r.DTimeFrom is null) return Results.BadRequest(new { error = $"VIN {vin}: chưa nhập thời điểm vào kho." });

                // Guard nguồn: TRÙNG VIN trong cùng một lô input.
                if (!seen.Add(vin)) return Results.BadRequest(new { error = $"VIN {vin} bị lặp trong cùng một lô." });

                // Guard nguồn (Sto_StorageTransaction_Check, FlagExist = Inactive): cặp (VIN, RefNo) đã tồn tại thì CẤM ghi lại.
                var dup = await db.StorageTransactions.AnyAsync(x => x.OrgId == t.OrgId && x.Vin == vin && x.RefNo == refNo);
                if (dup) return Results.BadRequest(new { error = $"VIN {vin} đã có giao dịch kho với chứng từ {refNo}." });

                // 🔴 Luật FlagInDay (ảnh hưởng TIỀN): có giao dịch trước của chính VIN này rời kho ĐÚNG TRONG NGÀY
                // xe vào kho mới, và kho ĐẾN của giao dịch cũ chính là kho ĐI của giao dịch mới.
                var day = r.DTimeFrom.Value.Date;
                var inDay = await db.StorageTransactions.AnyAsync(x => x.OrgId == t.OrgId && x.Vin == vin
                    && x.StorageCodeTo == storageCode && x.DTimeTo != null
                    && x.DTimeTo.Value.Date == day);

                prepared.Add(new StorageTransaction
                {
                    OrgId = t.OrgId, Vin = vin, RefNo = refNo, RefType = refType, StorageCode = storageCode,
                    StorageCodeTo = string.IsNullOrWhiteSpace(r.StorageCodeTo) ? null : r.StorageCodeTo!.Trim(),
                    DTimeFrom = r.DTimeFrom.Value, DTimeTo = r.DTimeTo,
                    FlagInDay = inDay ? "1" : "0", Remark = r.Remark, CreatedBy = actor,
                });
            }

            db.StorageTransactions.AddRange(prepared);
            await db.SaveChangesAsync();
            return Results.Ok(new { created = prepared.Count, inDay = prepared.Count(x => x.FlagInDay == "1"),
                items = prepared.Select(x => new { x.Id, x.Vin, x.RefNo, x.RefType, x.StorageCode, x.FlagInDay }) });
        }).RequireAuthorization();


        // Sinh giao dịch kho từ PACKING LIST — port vùng đã sửa ở bản máy 150 (CarVINUpdateMulti_New20181119).
        // 🔴 Guard MỚI của bản 150: KHÔNG gọi hàm ghi khi không còn dòng nào cần ghi.
        // Bản laptop gọi thẳng ⇒ ghi kho với lô RỖNG.
        app.MapPost("/api/packinglists/{no}/storage-transactions", async (
            string no, List<PackingListStorageDto> rows, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim();
            var pl = await db.PackingLists.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PLNo == no);
            if (pl is null) return Results.NotFound(new { no });
            if (rows is null) rows = new List<PackingListStorageDto>();

            var plVins = await db.PackingListVins.Where(x => x.OrgId == t.OrgId && x.PLId == pl.Id)
                .Select(x => x.Vin).ToListAsync();
            var vinSet = new HashSet<string>(plVins, StringComparer.OrdinalIgnoreCase);

            var actor = user.Identity?.Name ?? "system";
            var prepared = new List<StorageTransaction>();
            var skippedNoStoreDate = 0; var skippedExisted = 0; var skippedNotInPl = 0;

            foreach (var r in rows)
            {
                var vin = (r.Vin ?? "").Trim();
                if (vin.Length == 0 || !vinSet.Contains(vin)) { skippedNotInPl++; continue; }
                // Nguồn chỉ ghi cho VIN CÓ ngày nhập kho (StoreDate).
                if (r.StoreDate is null) { skippedNoStoreDate++; continue; }
                // Nguồn chỉ ghi khi CHƯA có giao dịch (VIN, RefNo) — có rồi thì bỏ qua, KHÔNG báo lỗi.
                if (await db.StorageTransactions.AnyAsync(x => x.OrgId == t.OrgId && x.Vin == vin && x.RefNo == no))
                { skippedExisted++; continue; }
                if (prepared.Any(x => string.Equals(x.Vin, vin, StringComparison.OrdinalIgnoreCase))) { skippedExisted++; continue; }

                var day = r.StoreDate.Value.Date;
                var storageCode = (r.StorageCodeCurrent ?? "").Trim();
                var inDay = storageCode.Length > 0 && await db.StorageTransactions.AnyAsync(x => x.OrgId == t.OrgId
                    && x.Vin == vin && x.StorageCodeTo == storageCode && x.DTimeTo != null && x.DTimeTo.Value.Date == day);

                prepared.Add(new StorageTransaction
                {
                    OrgId = t.OrgId, Vin = vin, RefNo = no,
                    RefType = "PL",                       // TConst.Sto_StorageTransaction_RefType.PL
                    StorageCode = storageCode,
                    StorageCodeTo = null,                 // nguồn ghi DBNull — xe mới vào kho, chưa xuất
                    DTimeFrom = r.StoreDate.Value,
                    DTimeTo = null, Remark = null,
                    FlagInDay = inDay ? "1" : "0", CreatedBy = actor,
                });
            }

            // 🔴 Chính là guard bản 150: không có dòng nào thì KHÔNG ghi gì cả.
            if (prepared.Count == 0)
                return Results.Ok(new { plNo = no, created = 0, skippedNoStoreDate, skippedExisted, skippedNotInPl,
                    note = "Không có VIN nào cần ghi giao dịch kho — không gọi ghi (guard bản máy 150)." });

            db.StorageTransactions.AddRange(prepared);
            await db.SaveChangesAsync();
            return Results.Ok(new { plNo = no, created = prepared.Count, skippedNoStoreDate, skippedExisted, skippedNotInPl,
                items = prepared.Select(x => new { x.Vin, x.StorageCode, x.DTimeFrom, x.FlagInDay }) });
        }).RequireAuthorization();


        app.MapGet("/api/packinglists/{no}/vins", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.PackingLists.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PLNo == no);
            if (p is null) return Results.NotFound(new { error = $"Không tìm thấy packing list {no}.", errorCode = "CommonAppData_ContractPackingListNotFound", no });
            var vins = await db.PackingListVins.Where(v => v.OrgId == t.OrgId && v.PLId == p.Id)
                .Select(v => new { v.Vin, v.CrateType, v.CreatedDate, v.CreatedBy, v.LogLUDateTime, v.LogLUBy }).ToListAsync();   // #Round124 §12
            return Results.Ok(new { p.PLNo, p.LcNo, p.CreatedDate, p.CreatedBy, count = vins.Count, vins });
        }).RequireAuthorization();


        // #4301 — ĐÃ XOÁ "/api/foreigncontracts*" (ForeignContract/ForeignContractLine, bảng tự tạo free-form
        // RefNo+LcTemp): trùng nghiệp vụ với "/api/contractoverseas*" (CtContractOversea, ~dòng 12235) — bản ĐÓ
        // mới đúng kiến trúc nguồn thật (CO "claim" dòng PI có sẵn qua ContractContractOverseaCreate_New20181119,
        // đủ guard MinLength(5)/not-found/belong-to-another-contract). Bản free-form là code chết từ fire trước
        // khi có bản đúng — wwwroot/forcontract.html đã trỏ lại sang /api/contractoverseas*.

        // ===== Đề nghị giấy tờ xe (CarDocRequest/DR — port 1:1 FrmNewDR/FrmMngDR, DMSales.Foton) =====
        app.MapGet("/api/cardocrequests", async (AppDbContext db, ITenantContext t, string? status, string? dealer) =>
        {
            var query = db.CarDocRequests.Where(r => r.OrgId == t.OrgId);
            // #374 DRListStatus mã nguồn; vẫn nhận tên cũ Draft/Done/Rejected để không vỡ client.
            if (!string.IsNullOrWhiteSpace(status))
            {
                var stC = status.Trim() switch { "Draft" => "P", "Done" => "F", "Rejected" => "R", var x => x };
                query = query.Where(r => r.Status == stC);
            }
            if (!string.IsNullOrWhiteSpace(dealer)) query = query.Where(r => r.DealerCode == dealer);
            var items = await query.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.RequestNo, r.DealerCode, r.ReceivedPerson, r.ReceivedAddress, r.Status, r.TypeCRR, r.CreatedAt, r.DoneAt,
                cars = db.CarDocRequestCars.Count(c => c.OrgId == t.OrgId && c.RequestId == r.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/cardocrequests", async (CarDocRequestDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ReceivedPerson)) return Results.BadRequest(new { error = "Cần người nhận." });
            if (string.IsNullOrWhiteSpace(dto.ReceivedAddress)) return Results.BadRequest(new { error = "Cần địa chỉ nhận." });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.CarId)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Cần ít nhất 1 xe." });
            var dupe = cars.GroupBy(c => c.CarId.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"Xe {dupe.Key} bị trùng!" });
            // #1241 SUA BUG THAT: CarDocReqTypeCRR (Car_DocReqDtl.TypeCRR) truoc day khong co tren DTO va khong
            // tung duoc ghi khi tao dong ⇒ 3 guard doc lai cot nay (dong ~23967/55186/55191) LUON bi vo hieu
            // (NULL khong bao gio khop "NORMAL"/"SPECIAL"). Bo sung tham so + validate "Bản 2024 chỉ chấp nhận
            // NORMAL hoặc DEALER" theo doc-comment cua entity.
            foreach (var c in cars)
            {
                var typeCrr = (c.CarDocReqTypeCRR ?? "NORMAL").Trim().ToUpperInvariant();
                if (typeCrr is not ("NORMAL" or "DEALER")) return Results.BadRequest(new { error = $"Xe {c.CarId}: CarDocReqTypeCRR phải là NORMAL hoặc DEALER (đang '{typeCrr}')." });
            }
            var no = "DR" + DateTime.Now.ToString("yyMMddHHmmss");
            // #B31 — `TypeCRR` phải nằm trong TỪ VỰNG `TConst.CarDocReqType`; không tự chế giá trị mới.
            var typeCRR = string.IsNullOrWhiteSpace(dto.TypeCRR) ? "NORMAL" : dto.TypeCRR.Trim().ToUpperInvariant();
            if (typeCRR is not ("NORMAL" or "SPECIAL" or "DEALER" or "DEALERTCG"))
                return Results.BadRequest(new { error = $"TypeCRR '{typeCRR}' không hợp lệ.", allowed = new[] { "NORMAL", "SPECIAL", "DEALER", "DEALERTCG" } });
            var r = new CarDocRequest { OrgId = t.OrgId, RequestNo = no, DealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant(), ReceivedPerson = dto.ReceivedPerson.Trim(), ReceivedAddress = dto.ReceivedAddress.Trim(), Status = "P", TypeCRR = typeCRR };   // #374 TConst.Stage.Pending
            db.CarDocRequests.Add(r); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.CarDocRequestCars.Add(new CarDocRequestCar { OrgId = t.OrgId, RequestId = r.Id, CarId = c.CarId.Trim().ToUpperInvariant(), Remark = c.Remark, DeliveryStartDate = c.DeliveryStartDate, CarDocReqTypeCRR = (c.CarDocReqTypeCRR ?? "NORMAL").Trim().ToUpperInvariant(), DealerCodeInvoice = c.DealerCodeInvoice, DRListCode = c.DRListCode, ReceivedDateInvoice = c.ReceivedDateInvoice });
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RequestNo, r.ReceivedPerson, r.TypeCRR, cars = cars.Count, status = r.Status });
        }).RequireAuthorization();


        app.MapGet("/api/cardocrequests/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.CarDocRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RequestNo == no);
            if (r is null) return Results.NotFound(new { no });
            var cars = await db.CarDocRequestCars.Where(c => c.OrgId == t.OrgId && c.RequestId == r.Id)
                .Select(c => new { c.CarId, c.Remark, c.DeliveryStartDate, c.CarDocReqTypeCRR, c.DRDtlStatus, c.RejectDate, c.RejectBy, c.LogLUDateTime, c.LogLUBy, c.DealerCodeInvoice, c.DRListCode, c.ReceivedDateInvoice }).ToListAsync();
            return Results.Ok(new { r.RequestNo, r.Status, r.TypeCRR, count = cars.Count, cars, r.DealerCode, r.ReceivedPerson, r.ReceivedAddress, r.CreatedAt, r.DoneAt, r.RejectReason, r.RejectedAt /*merge session-a*/  });
        }).RequireAuthorization();



        // ===== #B39 HUỶ DÒNG XE CỦA ĐỀ NGHỊ GIẤY TỜ — `CarDocReqDtlCancel_New20210223` =====
        // Trace LIVE: `FrmMngDocReqDealer` → `salesSv.CancelCDRDetail(strDRListCode, List<string> lstVin)`
        //   (`SalesService.cs:25935`) → WS `CarDocReqDtlCancel` (`WSHTC.asmx.cs:38387`) →
        //   **`_biz.CarDocReqDtlCancel_New20210223`** (`DataWH/Biz.HTC.WH.cs:82986`).
        //   ⚠️ **4 bản CHẾT** cùng họ: `Delete.BizHTC.Report.cs:118296` (không hậu tố) và `:118610`
        //      (`_New20181115`), `DataWH/Delete.Biz.HTC.WH.My.cs:18445` (`_New20181119`), và bản trong
        //      `Biz.HTC.WH.Rel.20230823.cs:79103` (file ngoài `TERP.BizHTC.csproj`).
        // 🔴 Đây là **bước BẮT BUỘC TRƯỚC** lệnh xoá đã port ở #B31: `Car_DocReqDtlDelete` chỉ nhận dòng
        //    đang ở `"C"`. Trước lượt này MiniHTC **không có đường nào đưa dòng về "C"** ⇒ lệnh xoá vô dụng.
        // 🔴 Đầu vào là **một `DRListCode` + DANH SÁCH VIN**, nguồn lặp từng VIN trong CÙNG transaction.
        // 🔴 `alColumnEffective` đúng **4 cột** (`:83262-83266`): `DRDtlStatus = Stage.Cancel ("C")` ·
        //    `CancelDate` · `CancelBy` · `Remark`. Nguồn tách hẳn cặp HUỶ với cặp TỪ CHỐI (`RejectDate`/`RejectBy`).
        // 🔴 NĂM guard, trong đó **hai guard cuối chính là NỢ đã ghi ở #B31** — nay đọc được SQL nên đóng luôn:
        //    · `_ExistAnotherSpecial` — chú thích nguồn: *"Muốn hủy Đề nghị Normal ⇒ phải hủy ĐN Special trước"*;
        //    · `_ExistInvoice` — `VAT_HTCInvoiceDetail.HTCInvoiceCode` hoặc `VAT_TCGInvoiceDetail.TCGInvoiceCode`;
        //    · `_ExistRedeem` — `RD_ReqRedeemDtl` join **`DRListCode` VÀ `VIN`**, chỉ dòng `DMReqDtlStatus not in ('R','C')`;
        //    · `_ExistRDInvoice` — `RD_ReqInvoiceDtl` join **CHỈ theo `VIN`** (KHÔNG kèm `DRListCode` — khác hẳn
        //      nhánh giải chấp ngay bên trên; chép nhầm là đổi hẳn nghiệp vụ), dòng `RDReqIvDtlStatus not in ('R','C')`.
        // #375 Duyệt ĐẦU đề nghị — port `CarDocReqApprove1_New20190722` (BizHTC.zTemp.cs:10375; WS WSHTC.64 — LIVE, bản _New20181119 không còn gọi).
        //   myCar_CheckCarDocReq: tồn tại + DRListStatus ∈ {P}. TypeCRR = NORMAL ⇒ A2 (ghi ApprovedDate2/By2 cùng lúc); loại khác ⇒ A1.
        //   ApprovedDate1/By1 luôn ghi. DÒNG: DRDtlStatus + ApprovedDate1/By1 (+Date2/By2 khi NORMAL) + LogLU*.
        //   🔴 LỖI NGUỒN ghi nhận: câu UPDATE dòng dùng @DRDtlStatus/@LogLUDateTime/@LogLUBy/@strDRListCode nhưng ExecNonQuery KHÔNG truyền
        //   tham số ⇒ T-SQL "Must declare the scalar variable" ⇒ cả giao dịch rollback. Port theo Ý ĐỊNH: dòng nhận cùng trạng thái với đầu.
        //   Gửi email (DMS40_Email_BatchSendEmail_SendCarDocReq*) — hệ ngoài, không port.
        app.MapPost("/api/cardocrequests/{no}/approve1", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.CarDocRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RequestNo == no);
            if (r is null) return Results.BadRequest(new { error = $"Không tìm thấy đề nghị {no}.", code = "myCar_CheckCarDocReq_NotExist" });
            if (r.Status != "P") return Results.BadRequest(new { error = $"Đề nghị đang '{r.Status}', chỉ duyệt được khi 'P'.", code = "myCar_CheckCarDocReq_StatusNotMatched", r.Status });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var isNormal = string.Equals(r.TypeCRR, "NORMAL", StringComparison.OrdinalIgnoreCase);
            r.Status = isNormal ? "A2" : "A1";
            if (isNormal) { r.ApprovedDate2 = now; r.ApprovedBy2 = who; }
            r.ApprovedDate1 = now; r.ApprovedBy1 = who;
            var lines = await db.CarDocRequestCars.Where(x => x.OrgId == t.OrgId && x.RequestId == r.Id).ToListAsync();
            foreach (var l in lines)
            {
                l.DRDtlStatus = r.Status; l.ApprovedDate1 = now; l.ApprovedBy1 = who;
                if (isNormal) { l.ApprovedDate2 = now; l.ApprovedBy2 = who; }
                l.LogLUDateTime = now; l.LogLUBy = who;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RequestNo, r.Status, r.TypeCRR, lines = lines.Count, r.ApprovedDate1, r.ApprovedBy1, r.ApprovedDate2, r.ApprovedBy2 });
        }).RequireAuthorization();


        app.MapPost("/api/cardocrequests/{no}/cars/cancel", async (string no, CdrCancelDto dto,
            AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            // `CarDocReqDtlCancel_TblVINTblNotFound` / `_TblVINTblNotInvalid`
            var vins = (dto.Vins ?? new()).Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v.Trim().ToUpperInvariant()).Distinct().ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "Chưa chọn xe nào để huỷ.", guard = "CarDocReqDtlCancel_TblVINTblNotFound" });

            var r = await db.CarDocRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RequestNo == no);
            if (r is null) return Results.NotFound(new { no });

            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var lines = await db.CarDocRequestCars.Where(x => x.OrgId == t.OrgId && x.RequestId == r.Id && vins.Contains(x.CarId)).ToListAsync();

            // Nguồn lặp từng VIN trong CÙNG một transaction ⇒ validate hết trước, ghi sau.
            foreach (var vin in vins)
            {
                // `myCar_CheckCar_DocReqDtl(…, Flag.Active)`
                var line = lines.FirstOrDefault(x => x.CarId == vin);
                if (line is null) return Results.BadRequest(new { error = $"Xe {vin} không nằm trong đề nghị {no}." });

                // GUARD 1 — chéo NORMAL ↔ SPECIAL.
                if (string.Equals(r.TypeCRR, "NORMAL", StringComparison.OrdinalIgnoreCase))
                {
                    var aliveSpecial = await (
                        from c in db.CarDocRequestCars.Where(c => c.OrgId == t.OrgId && c.CarId == vin && c.DRDtlStatus != "R" && c.DRDtlStatus != "C")
                        join h in db.CarDocRequests.Where(h => h.OrgId == t.OrgId && h.Id != r.Id
                                                               && h.TypeCRR != "NORMAL" && h.Status != "R" && h.Status != "C")
                             on c.RequestId equals h.Id
                        select h.RequestNo).FirstOrDefaultAsync();
                    if (aliveSpecial is not null)
                        return Results.BadRequest(new { error = $"Xe {vin} còn trong đề nghị SPECIAL {aliveSpecial} còn sống — huỷ đề nghị SPECIAL trước.", guard = "CarDocReqDtlCancel_ExistAnotherSpecial" });
                }

                // GUARD 2 — đã có hoá đơn HTC hoặc TCG.
                var hasHtcInv = await db.VatInvoiceCars.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vin);   // #348 bản chuẩn
                var hasTcgInv = await db.VatTcgInvoiceDetails.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vin);
                if (hasHtcInv || hasTcgInv)
                    return Results.BadRequest(new { error = $"Xe {vin} đã có hoá đơn (HTC={hasHtcInv}, TCG={hasTcgInv}) — không huỷ được dòng đề nghị.", guard = "CarDocReqDtlCancel_ExistInvoice" });

                // GUARD 3 — `_ExistRedeem`: join theo **DRListCode VÀ VIN**.
                var redeem = await db.ReqRedeemDtls.Where(x => x.OrgId == t.OrgId && x.VIN == vin
                        && x.DRListCode == no && x.DMReqDtlStatus != "R" && x.DMReqDtlStatus != "C")
                    .Select(x => x.ReqRedeemId).FirstOrDefaultAsync();
                if (redeem != 0)
                    return Results.BadRequest(new { error = $"Xe {vin} đã có đề nghị GIẢI CHẤP còn sống (id {redeem}) — không huỷ được.", guard = "CarDocReqDtlCancel_ExistRedeem" });

                // GUARD 4 — `_ExistRDInvoice`: join **CHỈ theo VIN**, không kèm DRListCode.
                var rdInv = await db.ReqInvoiceDtls.Where(x => x.OrgId == t.OrgId && x.VIN == vin
                        && x.RDReqIvDtlStatus != "R" && x.RDReqIvDtlStatus != "C")
                    .Select(x => x.ReqInvoiceId).FirstOrDefaultAsync();
                if (rdInv != 0)
                    return Results.BadRequest(new { error = $"Xe {vin} đã có đề nghị HOÁ ĐƠN giải chấp còn sống (id {rdInv}) — không huỷ được.", guard = "CarDocReqDtlCancel_ExistRDInvoice", joinNote = "Nguồn join CHỈ theo VIN, không kèm DRListCode." });
            }

            foreach (var vin in vins)
            {
                var line = lines.First(x => x.CarId == vin);
                line.DRDtlStatus = "C";                 // `TConst.Stage.Cancel`
                line.CancelDate = now; line.CancelBy = who;
                line.Remark = dto.Remark;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                requestNo = no, cancelled = vins.Count, vins,
                columnsWritten = new[] { "DRDtlStatus", "CancelDate", "CancelBy", "Remark" },
                nextStep = "Dòng đã ở 'C' — nay mới xoá được bằng DELETE /api/cardocrequests/{no}/cars/{carId} (#B31).",
                guardsChecked = new[] { "ExistAnotherSpecial", "ExistInvoice(HTC/TCG)", "ExistRedeem", "ExistRDInvoice" }
            });
        }).RequireAuthorization();

        // ===== #B42 CẢNH BÁO — **KHÔNG PORT** `Car_DocReqDtlDelete_ByDealer_New20181119` (`:84003`) =====
        // Hàm anh em "ByDealer" của khối dưới đây là **HÀM CHẾT LOGIC**: nó gọi `myCar_CheckCarDocReq` **HAI LẦN**
        // cho **CÙNG một `strDRListCode`**, với hai danh sách trạng thái **loại trừ nhau**:
        //   · `:84076` → `TConst.Stage.Cancel` = `"C"`      (chú thích: *"chỉ xóa Đề nghị ở trạng thái C"*)
        //   · `:84107` → `"P,A1,A2,F"`                       (**không chứa "C"**)
        // `myCar_CheckCarDocReq` chỉ có **MỘT chữ ký** (`BizHTC.Car.Profile.cs:147`), luôn kiểm **cùng cột**
        // `Car_DocReqList.DRListStatus` bằng `strRequestStatusListToCheck.Contains(status)` (`:190`).
        // ⇒ Không trạng thái thật nào thoả **cả hai** ⇒ hàm **luôn ném `CommonAppData_DRListStatusNotMatched`**.
        // ⚠️ Kẽ hở duy nhất: `.Contains` là so **chuỗi con**, nên `DRListStatus` **RỖNG** sẽ lọt cả hai guard
        //    (`"C".Contains("")` và `"P,A1,A2,F".Contains("")` đều `true`). Thực tế mọi đề nghị đều có trạng thái.
        // 🔴 Vì vậy **KHÔNG tạo endpoint** cho nó: port một hàm mà hệ nguồn không bao giờ chạy được thành API
        //    chạy được chính là **bịa nghiệp vụ**. Ghi nhận ở đây để lượt sau không "port cho đủ danh sách".
        // 📌 Cần người nghiệp vụ chốt ý định thật (đầu đề nghị phải "C" hay "P,A1,A2,F") rồi mới port.
        // 📌 Đối chiếu: bản HTC (`Car_DocReqDtlDelete_New20181119`, ngay dưới) **không** mắc lỗi này — chỉ gọi
        //    guard đầu đề nghị **một lần** với `"P,A1,A2,F"`.

        // ===== #B31 XOÁ DÒNG XE KHỎI ĐỀ NGHỊ GIAO HỒ SƠ — `Car_DocReqDtlDelete_New20181119` =====
        // Trace twin LIVE: `SalesService.DeleteCDRDetail` (`:26022`) → WS (`WSHTC.asmx.cs:38579`) →
        //   **`_biz.Car_DocReqDtlDelete_New20181119`** (`Biz.HTC.WH.cs:83620`).
        //   ⚠️ **4 bản CHẾT** cùng họ trong `Delete.BizHTC.Report.cs` (`:118913`, `:119297`, `:119670`, `:120022`),
        //      và một biến thể `_ByDealer_New20181119` (`:84003`) dùng cho WS khác (`:38645`).
        // 🔴 GUARD 1 — chỉ xoá được dòng đang ở **`Stage.Cancel` ("C")**: `myCar_CheckCar_DocReqDtl(..., TConst.Stage.Cancel)`
        //    kèm chú thích nguyên văn của nguồn: *"chỉ xóa Đề nghị ở trạng thái C"*. ⇒ **phải HUỶ trước, rồi mới XOÁ**.
        // 🔴 GUARD 2 — ĐỀ NGHỊ phải thuộc **"P,A1,A2,F"** (`myCar_CheckCarDocReq`).
        // 🔴 GUARD 3 — **CHÉO Normal ↔ SPECIAL** (`..._ExistAnotherSpecial`): đề nghị loại `Normal` mà VIN đó còn nằm
        //    trong một đề nghị **SPECIAL khác còn sống** ⇒ chặn. (Cùng cơ chế đã port ở lệnh TỪ CHỐI #209.)
        // 🔴 GUARD 4 — **`..._ExistInvoice`**: VIN đã có **hoá đơn HTC** (`VHD_HTCInvoiceCode`) **hoặc** **hoá đơn TCG**
        //    (`VTD_TCGInvoiceCode`) khác rỗng ⇒ chặn xoá.
        // 🔴 GUARD 5/6 — `..._ExistRedeem` và `..._ExistRDInvoice`: đã có đề nghị giải chấp / hoá đơn giải chấp ⇒ chặn.
        // 🔴 SIDE-EFFECT DỌN RÁC: sau khi xoá dòng, nguồn **xoá luôn ĐỀ NGHỊ nếu không còn dòng nào**
        //    (`delete Car_DocReqList … left join Car_DocReqDtl … where cdrd.DRListCode is null` — "kỹ thuật lọc ngược",
        //    chú thích của nguồn). Port cũ không có bước này ⇒ để lại đề nghị RỖNG treo trong danh sách.
        app.MapDelete("/api/cardocrequests/{no}/cars/{carId}", async (string no, string carId,
            AppDbContext db, ITenantContext t, string? flagDirect) =>
        {
            // `myCommon_CheckHTCDirect(..., Flag.Active)` (`:83680`) — DÒNG ACTIVE.
            if (flagDirect == "0") return Results.BadRequest(new { error = "Chỉ người dùng HTC trực tiếp (FlagDirect='1') được xoá dòng đề nghị." });
            no = no.Trim().ToUpperInvariant(); carId = carId.Trim().ToUpperInvariant();
            var r = await db.CarDocRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RequestNo == no);
            if (r is null) return Results.NotFound(new { no });
            var line = await db.CarDocRequestCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RequestId == r.Id && x.CarId == carId);
            if (line is null) return Results.NotFound(new { no, carId });

            // GUARD 1 — dòng phải đang "C" (đã huỷ).
            if (line.DRDtlStatus != "C")
                return Results.BadRequest(new { error = $"Chỉ xoá được dòng đang ở trạng thái huỷ 'C' (đang '{line.DRDtlStatus}') — phải HUỶ trước rồi mới xoá." });
            // GUARD 2 — đề nghị phải thuộc P,A1,A2,F.
            var listStatus = r.Status;
            if (listStatus is not ("P" or "A1" or "A2" or "F"))
                return Results.BadRequest(new { error = $"Đề nghị phải thuộc 'P,A1,A2,F' (đang '{listStatus}')." });

            // GUARD 3 — chéo Normal ↔ SPECIAL.
            if (string.Equals(r.TypeCRR, "NORMAL", StringComparison.OrdinalIgnoreCase))
            {
                var aliveSpecial = await (
                    from c in db.CarDocRequestCars.Where(c => c.OrgId == t.OrgId && c.CarId == carId && c.DRDtlStatus != "R" && c.DRDtlStatus != "C")
                    join h in db.CarDocRequests.Where(h => h.OrgId == t.OrgId && h.Id != r.Id
                                                           && h.TypeCRR != "NORMAL" && h.Status != "R" && h.Status != "C")
                         on c.RequestId equals h.Id
                    select h.RequestNo).FirstOrDefaultAsync();
                if (aliveSpecial is not null)
                    return Results.BadRequest(new { error = $"Xe {carId} còn nằm trong đề nghị SPECIAL {aliveSpecial} còn sống — huỷ đề nghị SPECIAL trước.", guard = "CarDocReqDtlDelete_ExistAnotherSpecial" });
            }

            // GUARD 4 — đã có hoá đơn HTC hoặc TCG.
            var hasHtcInv = await db.VatInvoiceCars.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == carId);   // #348 bản chuẩn
            var hasTcgInv = await db.VatTcgInvoiceDetails.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == carId);
            if (hasHtcInv || hasTcgInv)
                return Results.BadRequest(new { error = $"Xe {carId} đã có hoá đơn (HTC={hasHtcInv}, TCG={hasTcgInv}) — không xoá được dòng đề nghị.", guard = "CarDocReqDtlDelete_ExistInvoice" });

            // ✅ #B39 ĐÓNG NỢ #B31 — hai guard cuối, SQL đọc được ở hàm HUỶ anh em (`Biz.HTC.WH.cs:83225-83246`).
            // GUARD 5 — `_ExistRedeem`: `RD_ReqRedeemDtl` join **DRListCode VÀ VIN**, dòng `not in ('R','C')`.
            var delRedeem = await db.ReqRedeemDtls.Where(x => x.OrgId == t.OrgId && x.VIN == carId
                    && x.DRListCode == no && x.DMReqDtlStatus != "R" && x.DMReqDtlStatus != "C")
                .Select(x => x.ReqRedeemId).FirstOrDefaultAsync();
            if (delRedeem != 0)
                return Results.BadRequest(new { error = $"Xe {carId} đã có đề nghị GIẢI CHẤP còn sống (id {delRedeem}) — không xoá được.", guard = "Car_DocReqDtlDelete_ExistRedeem" });
            // GUARD 6 — `_ExistRDInvoice`: `RD_ReqInvoiceDtl` join **CHỈ theo VIN**, dòng `not in ('R','C')`.
            var delRdInv = await db.ReqInvoiceDtls.Where(x => x.OrgId == t.OrgId && x.VIN == carId
                    && x.RDReqIvDtlStatus != "R" && x.RDReqIvDtlStatus != "C")
                .Select(x => x.ReqInvoiceId).FirstOrDefaultAsync();
            if (delRdInv != 0)
                return Results.BadRequest(new { error = $"Xe {carId} đã có đề nghị HOÁ ĐƠN giải chấp còn sống (id {delRdInv}) — không xoá được.", guard = "Car_DocReqDtlDelete_ExistRDInvoice" });

            db.CarDocRequestCars.Remove(line);
            await db.SaveChangesAsync();

            // SIDE-EFFECT: xoá luôn ĐỀ NGHỊ nếu không còn dòng nào ("kỹ thuật lọc ngược" của nguồn).
            var remain = await db.CarDocRequestCars.CountAsync(x => x.OrgId == t.OrgId && x.RequestId == r.Id);
            var headerDeleted = false;
            if (remain == 0) { db.CarDocRequests.Remove(r); await db.SaveChangesAsync(); headerDeleted = true; }

            return Results.Ok(new
            {
                deleted = new { no, carId }, remainingCars = remain, headerDeleted,
                headerDeleteRule = "Nguồn xoá luôn Car_DocReqList khi không còn Car_DocReqDtl tương ứng (left join … where is null).",
                guardsChecked = new[] { "DRDtlStatus='C'", "DRListStatus in (P,A1,A2,F)", "ExistAnotherSpecial", "ExistInvoice(HTC/TCG)" },
                debt = "ĐÃ ĐÓNG ở #B39: _ExistRedeem và _ExistRDInvoice nay đã kiểm (SQL đọc được từ hàm HUỶ anh em)."
            });
        }).RequireAuthorization();


        // ⚠️ #B31 ĐÃ GỠ `POST /api/cardocrequests/{no}/complete` — nút "hoàn tất" **TỰ CHẾ** (Draft→Done).
        //    Họ lệnh THẬT của nguồn ở mức DÒNG: `CarDocReqDtlApprove2` · `CarDocReqDtlCancel` · `CarDocReqDtlReject`
        //    · `Car_DocReqDtlDelete`; ở mức ĐỀ NGHỊ chỉ có `CarDocReqListCancel` / `CarDocReqListDelete`.
        //    **Không có lệnh nào "hoàn tất" cả đề nghị** (luật C0-trecentesimusseptuagesimussextus).

        // ===== 🔴 #209 TỪ CHỐI THEO DÒNG — `CarDocReqDtlReject_New20181119` (DataWH/Biz.HTC.WH.cs:83426) =====
        // BƯỚC 3B: căn theo **MỐC HÀM** (laptop 83426 / máy 150 83431 — file này lệch offset, xem luật #208):
        //   md5 vùng hàm `634c0032` KHỚP 2 máy.
        // TWIN FILE: hàm còn ở `Biz.HTC.WH.Rel.20230823.cs:79543` — file KHÔNG có trong csproj ⇒ FILE CHẾT.
        //
        // ⚠️ ĐÃ BỎ `POST /api/cardocrequests/{no}/reject` (từ chối theo HEADER): nguồn **không có** lệnh nào từ chối
        //    cả đề nghị. Cả họ lệnh đều ở mức DÒNG — `CarDocReqDtlApprove2` · `CarDocReqDtlCancel` ·
        //    `CarDocReqDtlReject` · `Car_DocReqDtlDelete`; mức đề nghị chỉ có `CarDocReqListCancel`/`...ListDelete`.
        //
        // BA GUARD của nguồn, đúng thứ tự:
        //  1. DÒNG phải đang **"A2"** (đã duyệt cấp 2) — `myCar_CheckCar_DocReqDtl(..., "A2")`;
        //  2. ĐỀ NGHỊ phải thuộc **"P,A1,A2,F"** — `myCar_CheckCarDocReq(..., "P,A1,A2,F")`;
        //  3. 🔴 **GUARD CHÉO Normal ↔ SPECIAL**: nếu đề nghị là loại `Normal` mà chính VIN đó còn nằm trong một
        //     đề nghị **SPECIAL khác** còn sống (`DRListStatus not in ('R','C')` **và** `DRDtlStatus not in ('R','C')`)
        //     ⇒ chặn với `CarDocReqDtlReject_ExistAnotherSpecial` — *muốn huỷ ĐN Normal phải huỷ ĐN Special trước*.
        //
        // Nguồn ghi trên DÒNG: `DRDtlStatus = Stage.Rejected ("R")` · `RejectDate` · `RejectBy` · `Remark` · `LogLU*`.
        // #374 đã đổi `CarDocRequest.Status` sang `DRListStatus` P/A1/A2/A/F/R/C (Seeder chuyển Draft/Done/Rejected → P/F/R).
        app.MapPost("/api/cardocrequests/{no}/cars/{carId}/reject", async (string no, string carId,
            SoRejectDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant(); carId = carId.Trim().ToUpperInvariant();
            var r = await db.CarDocRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RequestNo == no);
            if (r is null) return Results.NotFound(new { no });
            var line = await db.CarDocRequestCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RequestId == r.Id && x.CarId == carId);
            if (line is null) return Results.NotFound(new { no, carId });

            // guard 1 — dòng phải đã duyệt cấp 2.
            if ((line.DRDtlStatus ?? "") != "A2")
                return Results.BadRequest(new { error = $"Dòng xe {carId} đang '{line.DRDtlStatus}' — chỉ từ chối dòng đã duyệt cấp 2 (A2)." });

            // guard 3 — Normal mà VIN còn trong một ĐN SPECIAL khác còn sống thì chặn.
            if (string.Equals(line.CarDocReqTypeCRR, "NORMAL", StringComparison.OrdinalIgnoreCase))
            {
                var conflict = await db.CarDocRequestCars
                    .Where(x => x.OrgId == t.OrgId && x.CarId == carId && x.RequestId != r.Id
                             && x.DRDtlStatus != "R" && x.DRDtlStatus != "C"
                             && x.CarDocReqTypeCRR == "SPECIAL")
                    .Select(x => x.RequestId).FirstOrDefaultAsync();
                if (conflict != 0)
                    return Results.BadRequest(new { error = $"Xe {carId} còn nằm trong một đề nghị SPECIAL khác — phải huỷ đề nghị SPECIAL trước.", conflictRequestId = conflict });
            }

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            line.DRDtlStatus = "R";                      // TConst.Stage.Rejected
            line.RejectDate = now; line.RejectBy = who;
            if (!string.IsNullOrWhiteSpace(dto?.Reason)) line.Remark = dto!.Reason!.Trim();   // nguồn ghi vào `Remark`
            line.LogLUDateTime = now; line.LogLUBy = who;

            await db.SaveChangesAsync();
            return Results.Ok(new { r.RequestNo, line.CarId, drDtlStatus = line.DRDtlStatus, line.RejectDate, line.RejectBy, line.Remark });
        }).RequireAuthorization();


        // ===== Lệnh giao xe cho đại lý (DeliveryOrder — port 1:1 FrmNewDO/FrmMngDO, DMSales.Foton) =====
        app.MapGet("/api/deliveryorders", async (AppDbContext db, ITenantContext t, string? status, string? dealer) =>
        {
            var q = db.DeliveryOrders.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(o => o.Status == status);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(o => o.DealerCode == dealer);
            var items = await q.OrderByDescending(o => o.Id).Take(500).Select(o => new
            {
                o.DoNo, o.DealerCode, o.Status, o.CreatedAt, o.CreatedBy, o.DeliveredAt, o.Approved1At, o.Approved2At, o.RejectReason,   // #1475 CreatedBy
                o.ApprovedBy1, o.ApprovedBy2, o.RejectedAt,   // #1231 §12
                o.DeliveryAddress, o.TransportCompanyName, o.TransportCompanyPhoneNo, o.TransportCompanyFaxNo, o.D4CDONo, o.D4CDOType,
                o.DealerName, o.ApprovedDate, o.ApprovedBy,   // #Round119 §12
                o.LogLUDateTime, o.LogLUBy,   // #Round 125 §12
                cars = db.DeliveryOrderCars.Count(c => c.OrgId == t.OrgId && c.DoId == o.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/deliveryorders", async (DeliveryOrderDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "CarDeliveryOrderCreate_InvalidDealerCode" });
            var vins = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.Vin)).ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "CarDeliveryOrderCreate_TableDetailBeBlank" });
            var dupe = vins.GroupBy(c => c.Vin.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "CarDeliveryOrderCreate_DuplicateKeyDetail", key = dupe.Key });
            var no = "DO" + DateTime.Now.ToString("yyMMddHHmmss");
            // 🔴 Nguồn `CarDeliveryOrderCreate_New20181119` (Biz.HTC.WH.cs:49868) tạo lệnh là "P" ngay.
            // #1475: nguồn CarDeliveryOrderCreate ghi CreatedBy = strPartnerUserCode (người lập lệnh).
            var whoDO = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var nowDO = DateTime.Now;
            var o = new DeliveryOrder { OrgId = t.OrgId, DoNo = no, DealerCode = dto.DealerCode.Trim().ToUpperInvariant(), Status = "P", CreatedBy = whoDO,
                DealerName = dto.DealerName, ApprovedDate = dto.ApprovedDate, ApprovedBy = dto.ApprovedBy,
                LogLUDateTime = dto.LogLUDateTime ?? nowDO, LogLUBy = dto.LogLUBy ?? whoDO };   // #Round 125 §12
            db.DeliveryOrders.Add(o); await db.SaveChangesAsync();
            foreach (var c in vins)
                db.DeliveryOrderCars.Add(new DeliveryOrderCar { OrgId = t.OrgId, DoId = o.Id, Vin = c.Vin.Trim().ToUpperInvariant(), ModelCode = c.ModelCode, ColorCode = c.ColorCode, StorageCode = c.StorageCode, DeliveryExpectDate = c.DeliveryExpectDate, DeliveryVIN = c.DeliveryVIN, TransportMinutesExpectedDate = c.TransportMinutesExpectedDate,
                    ConfirmRemark = c.ConfirmRemark, DlrCtrNo = c.DlrCtrNo, DealerCode = c.DealerCode ?? dto.DealerCode.Trim().ToUpperInvariant(), DealerName = c.DealerName ?? dto.DealerName,
                    PaymentPercent = c.PaymentPercent, GrtPercent = c.GrtPercent, BankGrtNo = c.BankGrtNo, UnitPriceActual = c.UnitPriceActual,   // #Round 125 §12
                    LogLUDateTime = nowDO, LogLUBy = whoDO });
            await db.SaveChangesAsync();
            return Results.Ok(new { o.DoNo, o.DealerCode, cars = vins.Count, status = o.Status, o.DealerName, o.ApprovedDate, o.ApprovedBy, o.LogLUDateTime, o.LogLUBy });
        }).RequireAuthorization();


        // ===== #175 TỰ SINH LỆNH GIAO XE HÀNG LOẠT — `DMS40_Car_DeliveryOrder_CreateAuto_New20190125` =====
        // Nguồn: `TERP.BizHTC/DMS40/zTemp.0.31.Car.cs:4601` (csproj 280).
        // BƯỚC 3B: md5 CẢ FILE `9a2ec524` KHỚP 2 máy. TWIN: WS 32-bit và 64-bit gọi CÙNG bản `_New20190125`.
        //
        // 🔴 Đây là lệnh CUỐI CÙNG còn thiếu của cụm `Car_DeliveryOrder` — MiniHTC đã có
        //    Create/Approve1/Approve2/DetailUpdate/DetailDelete, chỉ thiếu bản TỰ SINH.
        //
        // Nghiệp vụ: từ một **đợt tự sinh** (`D4CDONo`) đã gom sẵn danh sách đại lý (`Auto_Car_DeliveryOrder_Dealer`)
        // và danh sách xe theo đại lý (`Auto_Car_DeliveryOrder_Car`), hàm **duyệt TỪNG đại lý** và với mỗi đại lý:
        //   1. xin một số lệnh giao mới (`SequenceGetForDMS_MyGet`, `SequenceTypeDMS.CarDeliveryOrder`);
        //   2. lấy địa chỉ giao = `Mst_Dealer.DealerAddress01` (KHÔNG nhập tay);
        //   3. lấy xe của đại lý đó, mỗi dòng gồm `CarId` + `StorageCode` = **`Car_VIN.StorageCodeCurrent`**
        //      (kho HIỆN TẠI của xe, không phải kho khai báo) + `DeliveryVIN`, còn `DeliveryOutDate`/`DeliveryRemark`
        //      để **NULL** (điền ở bước giao thực tế);
        //   4. gọi liền chuỗi **Create → Approve1 → Approve2** ⇒ lệnh giao ra đời **đã duyệt cấp 2 ngay**.
        //
        // 🔴 `D4CDOType` bắt buộc (`CreateAuto_InvalidD4CDOType`) và chỉ nhận **"RULE1"** hoặc **"RULE2"**
        //    (`TConst.D4CDOType`). Khác biệt: RULE1 dùng `CarDeliveryOrderCreateX`, RULE2 dùng
        //    `CarDeliveryOrderCreate_Rule2X`; **cả hai nhánh đều duyệt tiếp 1 rồi 2**.
        // ⚠️ Nguồn gọi Approve2 với `dtimeTDate.AddSeconds(2)` — cố ý để mốc duyệt cấp 2 SAU cấp 1, tránh hai
        //    mốc trùng giây. Đã giữ.
        app.MapPost("/api/deliveryorders/create-auto", async (DoCreateAutoDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var batchNo = (dto.D4CDONo ?? "").Trim().ToUpperInvariant();
            if (batchNo.Length == 0) return Results.BadRequest(new { error = "Auto_Car_DeliveryOrder_SaveX_Input_CarDeliveryOrderDealerTblNotFound" });
            var ruleType = (dto.D4CDOType ?? "").Trim().ToUpperInvariant();
            if (ruleType is not ("RULE1" or "RULE2"))
                return Results.BadRequest(new { error = "DMS40_Car_DeliveryOrder_CreateAuto_InvalidD4CDOType" });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            // Danh sách đại lý của đợt.
            var dealerCodes = await db.AutoDoDealers.Where(x => x.OrgId == t.OrgId && x.D4CDONo == batchNo)
                .Select(x => x.DealerCode).Distinct().ToListAsync();
            if (dealerCodes.Count == 0)
                return Results.BadRequest(new { error = "Auto_Car_DeliveryOrder_SaveX_StorageCodeDealerInvalid", d4cdoNo = batchNo });

            var created = new List<object>();
            foreach (var dealerCode in dealerCodes)
            {
                // Địa chỉ giao lấy từ MASTER đại lý, không nhập tay.
                var dlr = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealerCode);
                if (dlr is null) return Results.BadRequest(new { error = $"Đại lý {dealerCode} không tồn tại.", dealerCode });

                var cars = await db.AutoDoCars.Where(x => x.OrgId == t.OrgId && x.D4CDONo == batchNo && x.DealerCode == dealerCode).AsNoTracking().ToListAsync();
                if (cars.Count == 0) continue;   // đại lý không có xe trong đợt thì bỏ qua

                var doNo = "DO" + now.ToString("yyMMddHHmmss") + created.Count.ToString("00");
                var o = new DeliveryOrder
                {
                    OrgId = t.OrgId, DoNo = doNo, DealerCode = dealerCode,
                    DeliveryAddress = dlr.DealerAddress01,
                    // chuỗi Create → Approve1 → Approve2 chạy liền ⇒ trạng thái cuối là "A2"
                    Status = "A2", CreatedAt = now, CreatedBy = who,   // #1475 nguồn ghi CreatedBy = strPartnerUserCode
                    Approved1At = now, ApprovedBy1 = who,
                    Approved2At = now.AddSeconds(2), ApprovedBy2 = who,   // nguồn cộng 2 giây, giữ nguyên
                    // Ba cot don vi van chuyen: nguon truyen vao CarDeliveryOrderCreateX qua tham so.
                    TransportCompanyName = dto.TransportCompanyName, TransportCompanyPhoneNo = dto.TransportCompanyPhoneNo,
                    TransportCompanyFaxNo = dto.TransportCompanyFaxNo,
                    D4CDONo = batchNo, D4CDOType = ruleType,
                    LogLUDateTime = now, LogLUBy = who,   // #Round 125 §12
                };
                db.DeliveryOrders.Add(o);
                await db.SaveChangesAsync();

                foreach (var c in cars)
                {
                    // `StorageCode` lấy từ `Car_VIN.StorageCodeCurrent` — kho HIỆN TẠI của xe.
                    var vinRow = await db.CarVinMasters.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.VIN == c.VIN);
                    db.DeliveryOrderCars.Add(new DeliveryOrderCar
                    {
                        OrgId = t.OrgId, DoId = o.Id, Vin = c.VIN, CarId = c.CarId,
                        StorageCode = vinRow?.StorageCodeCurrent ?? c.StorageCode,
                        DeliveryOutDate = null, DeliveryRemark = null,   // nguồn để NULL, điền ở bước giao thực tế
                        ConfirmStatus = "P",
                        LogLUDateTime = now, LogLUBy = who,
                    });
                }
                await db.SaveChangesAsync();
                created.Add(new { doNo, dealerCode, cars = cars.Count });
            }

            return Results.Ok(new { d4cdoNo = batchNo, d4cdoType = ruleType, dealers = dealerCodes.Count,
                ordersCreated = created.Count, orders = created });
        }).RequireAuthorization();


        app.MapGet("/api/deliveryorders/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderNotFound", no });
            var cars = await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && c.DoId == o.Id)
                .Select(c => new { c.Vin, c.CarId, c.ModelCode, c.ColorCode, c.StorageCode, c.DeliveryExpectDate, c.DeliveryOutDate, c.DeliveryRemark, c.ConfirmStatus,
                                   c.LogLUDateTime, c.LogLUBy,   // #197 §12
                                   // #1461 §12: route song sinh `/carsdates` có 4 cột này mà route hiển thị chính lại
                                   //   thiếu, và ngược lại route đó lại thiếu CarId/DeliveryRemark — gap CẢ HAI CHIỀU (họ #533).
                                   c.DeliveryStartDate, c.DeliveryEndDate, c.ConfirmDate, c.ConfirmBy,
                                   c.DeliveryVIN, c.TransportMinutesExpectedDate,
                                   c.ConfirmRemark, c.DlrCtrNo, c.DealerCode, c.DealerName,   // #Round119 §12
                                   c.PaymentPercent, c.GrtPercent, c.BankGrtNo, c.UnitPriceActual,   // #Round 125 §12
                                   flagAllowChangeVIN = db.CarVinMasters.Where(m => m.OrgId == t.OrgId && m.VIN == c.Vin).Select(m => m.FlagAllowChangeVIN).FirstOrDefault() }).ToListAsync();
            return Results.Ok(new { o.DoNo, o.DealerCode, o.Status, o.ApprovedBy1, o.ApprovedBy2, o.DealerName, o.ApprovedDate, o.ApprovedBy, o.LogLUDateTime, o.LogLUBy, count = cars.Count, cars });
        }).RequireAuthorization();


        // Sửa lệnh giao — cập nhật ngày giao BĐ/KT + ngày xuất kho theo VIN (port 1:1 FrmEditDO, TCMotor/Sales/Logistic).
        app.MapGet("/api/deliveryorders/{no}/carsdates", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderNotFound", no });
            var cars = await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && c.DoId == o.Id)
                .Select(c => new { c.Vin, c.ModelCode, c.ColorCode, c.StorageCode, c.DeliveryExpectDate, c.DeliveryStartDate, c.DeliveryEndDate, c.DeliveryOutDate,
                    c.ConfirmStatus, c.ConfirmDate, c.ConfirmBy, c.LogLUDateTime, c.LogLUBy,
                    c.CarId, c.DeliveryRemark, c.DeliveryVIN, c.TransportMinutesExpectedDate,
                    c.ConfirmRemark, c.DlrCtrNo, c.DealerCode, c.DealerName,   // #Round119 §12
                    c.PaymentPercent, c.GrtPercent, c.BankGrtNo, c.UnitPriceActual }).ToListAsync();   // #Round 125 §12
            return Results.Ok(new { o.DoNo, o.DealerCode, o.Status, o.DealerName, o.ApprovedDate, o.ApprovedBy, o.LogLUDateTime, o.LogLUBy, count = cars.Count, cars });
        }).RequireAuthorization();


        app.MapPost("/api/deliveryorders/{no}/edit-dates", async (string no, DoEditDatesDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderNotFound", no });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.Vin)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "CarDeliveryOrderCreate_TableDetailBeBlank" });
            // validate: ngày KT >= ngày BĐ
            foreach (var l in lines)
                if (l.DeliveryStartDate.HasValue && l.DeliveryEndDate.HasValue && l.DeliveryEndDate < l.DeliveryStartDate)
                    return Results.BadRequest(new { error = "CarDeliveryOrderCreate_InvalidDetailDeliveryExpectedDate", vin = l.Vin });
            var cars = await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && c.DoId == o.Id).ToListAsync();
            var byVin = cars.ToDictionary(c => c.Vin.ToUpperInvariant(), c => c);
            int updated = 0; var notFound = new List<string>();
            foreach (var l in lines)
            {
                var key = l.Vin!.Trim().ToUpperInvariant();
                if (!byVin.TryGetValue(key, out var c)) { notFound.Add(l.Vin!.Trim()); continue; }
                c.DeliveryStartDate = l.DeliveryStartDate; c.DeliveryEndDate = l.DeliveryEndDate; c.DeliveryOutDate = l.DeliveryOutDate;
                c.LogLUDateTime = DateTime.Now;
                updated++;
            }
            o.LogLUDateTime = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // ⚠️ ĐÃ BỎ `/deliver`: nguồn KHÔNG có trạng thái "đã giao" trên `Car_DeliveryOrder`
        //    (chỉ 3 điểm ghi cột trạng thái, đều là P/A1/A2/R). Giao xe thực tế thuộc màn Biên bản giao xe.
        // ⚠️ ĐÃ BỎ `/reject` riêng: nguồn đặt **từ chối là NHÁNH FALSE của duyệt cấp 1**
        //    (`objDeliveryOrderStatusNew = bApprove ? Approved1 : Rejected`), không phải một hành động độc lập.

        // 🔴 Duyệt cấp 1 — `CarDeliveryOrderApprove1_New20181119` (Biz.HTC.WH.cs:50318-50420).
        //    Vào từ "P". `approve=false` ⇒ **"R" (từ chối)** ngay trong hàm này. Ghi cả ngày LẪN người duyệt.
        app.MapPost("/api/deliveryorders/{no}/approve1", async (string no, DoApproveDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderNotFound", no });
            if (o.Status != "P") return Results.BadRequest(new { error = "CommonAppData_CarDeliveryOrderStatusNotMatched" });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var ok = dto?.Approve ?? true;
            var now1 = DateTime.Now;
            o.Status = ok ? "A1" : "R";
            o.Approved1At = now1; o.ApprovedBy1 = who;
            o.LogLUDateTime = now1; o.LogLUBy = who;   // #Round 125 §12
            if (!ok) { o.RejectReason = dto?.Reason; o.RejectedAt = now1; }

            // 🔴 #197 CASCADE khi TỪ CHỐI — khối `if (!bApprove)` của nguồn (Biz.HTC.WH.cs:50424-50470).
            //    Vùng hàm 50318-50630 md5 `c5ffcc37` KHỚP 2 máy (file này CÓ lệch ở chỗ khác — dòng `65379 —
            //    nên phải đo md5 THEO VÙNG HÀM, không theo cả file; xem luật `C0-ducentesimusoctogesimusprimus`).
            //    Nguồn làm HAI việc mà port cũ bỏ cả hai:
            //      (a) mọi dòng xe của lệnh → `ConfirmStatus = "R"` + `LogLU*`;
            //      (b) 🔴 `Car_Car.FlagAllowChangeVIN = "1"` cho từng xe — **trả xe về trạng thái còn đổi VIN được**.
            //    Nhánh DUYỆT (`bApprove`) KHÔNG cascade gì — giữ đúng sự bất đối xứng đó.
            var rejectedRows = 0; var vinsFreed = 0;
            if (!ok)
            {
                var doCars = await db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId && x.DoId == o.Id).ToListAsync();
                foreach (var dc in doCars)
                { dc.ConfirmStatus = "R"; dc.LogLUDateTime = now1; dc.LogLUBy = who; rejectedRows++; }
                var vins = doCars.Select(x => x.Vin).ToList();
                foreach (var cv in await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN)).ToListAsync())
                { cv.FlagAllowChangeVIN = "1"; cv.LogLUDateTime = now1; cv.LogLUBy = who; vinsFreed++; }
            }

            await db.SaveChangesAsync();
            return Results.Ok(new { o.DoNo, status = o.Status, statusName = ok ? "Duyệt cấp 1" : "Từ chối",
                                    rejectedRows, vinsFreed });
        }).RequireAuthorization();


        // 🔴 Duyệt cấp 2 — `CarDeliveryOrderApprove2_New20181119` (50523-50626). Vào từ "A1".
        //    `approve=false` ⇒ **BỎ DUYỆT, trả lệnh về "P"** (KHÁC cấp 1: cấp 1 từ chối sang "R").
        app.MapPost("/api/deliveryorders/{no}/approve2", async (string no, DoApproveDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderNotFound", no });
            if (o.Status != "A1") return Results.BadRequest(new { error = "CommonAppData_CarDeliveryOrderStatusNotMatched" });
            var ok = dto?.Approve ?? true;
            var now2 = DateTime.Now;
            var who2 = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            o.Status = ok ? "A2" : "P";
            o.Approved2At = now2; o.ApprovedBy2 = who2;
            o.LogLUDateTime = now2; o.LogLUBy = who2;   // #Round 125 §12
            await db.SaveChangesAsync();
            return Results.Ok(new { o.DoNo, status = o.Status, statusName = ok ? "Duyệt cấp 2" : "Chờ duyệt (đã bỏ duyệt)" });
        }).RequireAuthorization();
    }
}

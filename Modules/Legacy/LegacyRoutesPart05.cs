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
    internal static void MapLegacyPart05(this WebApplication app)
    {

        app.MapGet("/api/mstdealersalestypes/{salesType}", async (string salesType, AppDbContext db, ITenantContext t) =>
        {
            var code = (salesType ?? "").Trim();
            var r = await db.MstDealerSalesTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesType == code);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstDealerSalesTypeNotFound", salesType = code });
            return Results.Ok(new
            {
                r.SalesType, r.SalesTypeName, r.SalesTypeNameVN, r.SalesGroupType,
                r.SalesTypeDes, r.SalesTypeDesVN, r.FlagActive,
                r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstdealersalestypes", async (MstDealerSalesTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var type = (dto.SalesType ?? "").Trim();
            if (type.Length < 1) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần SalesType." });
            var group = (dto.SalesGroupType ?? "").Trim();
            if (group.Length < 1) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần SalesGroupType." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstDealerSalesTypeNotMatch", message = "FlagActive chỉ nhận 0/1." });
            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var r = await db.MstDealerSalesTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesType == type);
            var updated = r is not null;
            if (r is null)
            {
                r = new MstDealerSalesType
                {
                    OrgId = t.OrgId,
                    SalesType = type,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? actor
                };
                db.MstDealerSalesTypes.Add(r);
            }
            r.SalesGroupType = group;
            if (dto.SalesTypeName != null) r.SalesTypeName = dto.SalesTypeName;
            if (dto.SalesTypeNameVN != null) r.SalesTypeNameVN = dto.SalesTypeNameVN;
            if (dto.SalesTypeDes != null) r.SalesTypeDes = dto.SalesTypeDes;
            if (dto.SalesTypeDesVN != null) r.SalesTypeDesVN = dto.SalesTypeDesVN;
            r.FlagActive = fa;
            r.LogLUDateTime = DateTime.Now;
            r.LogLUBy = actor;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                r.SalesType, r.SalesTypeName, r.SalesTypeNameVN, r.SalesGroupType,
                r.SalesTypeDes, r.SalesTypeDesVN, r.FlagActive,
                r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, updated
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstdealersalestypes/{salesType}/toggle", async (string salesType, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (salesType ?? "").Trim();
            var r = await db.MstDealerSalesTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesType == code);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstDealerSalesTypeNotFound", salesType = code });
            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            r.FlagActive = r.FlagActive == "1" ? "0" : "1";
            r.LogLUDateTime = DateTime.Now;
            r.LogLUBy = actor;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.SalesType, r.FlagActive, r.LogLUDateTime, r.LogLUBy });
        }).RequireAuthorization();


        // ===== Gán VÙNG THỊ TRƯỜNG cho đại lý (Mst_Dealer_UpdateMRKAMCode — port 1:1
        // `Mst_Dealer_UpdateMRKAMCode_New20181115`, 2010.HTC BizHTC.Marketing.cs:12035).
        // TWIN: WSHTC.cs:37369 và WSHTC.64:50350. =====
        // Nguồn chỉ ghi ĐÚNG MỘT cột `MRKAMCode` của `Mst_Dealer` (alColumnEffective chỉ có cột này),
        // sau khi kiểm đại lý tồn tại và vùng thị trường tồn tại (`MRK_Mst_AreaMarket_CheckDB`).
        app.MapPost("/api/dealers/update-mrkamcode", async (DealerMrkamCodeDto dto, AppDbContext db, ITenantContext t) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim();
            var code = (dto.MRKAMCode ?? "").Trim();
            var row = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer);
            if (row is null) return Results.NotFound(new { error = $"Không có đại lý {dealer}." });
            // #5556 — Guard nguồn: vùng thị trường phải tồn tại trong MRK_Mst_AreaMarket.
            if (!await db.MrkMstAreaMarkets.AnyAsync(x => x.OrgId == t.OrgId && x.MRKAMCode == code))
                return Results.BadRequest(new { error = $"Vùng thị trường {code} không tồn tại." });
            row.MRKAMCode = code;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.DealerCode, row.MRKAMCode });
        }).RequireAuthorization();


        app.MapPost("/api/seqcommon/get", async (SeqCommonDto dto, AppDbContext db, ITenantContext t) =>
        {
            var type = (dto.SequenceType ?? "").Trim();
            if (!seqMap.TryGetValue(type, out var map))
                return Results.BadRequest(new { error = $"Loại mã không hợp lệ. Cho phép: {string.Join(", ", seqMap.Keys)}." });

            // Nguồn mượn IDENTITY của SQL Server; ở đây tăng bộ đếm theo tên bảng Seq_* tương ứng.
            var counter = await db.SeqCounters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SeqTableName == map.Table);
            if (counter is null)
            {
                counter = new SeqCounter { OrgId = t.OrgId, SeqTableName = map.Table, LastValue = 0 };
                db.SeqCounters.Add(counter);
            }
            counter.LastValue += 1;
            await db.SaveChangesAsync();

            // Mã ngày {3}: ký tự[năm-2010] + ký tự[tháng] + ký tự[ngày] trên bảng 36 ký tự.
            const string enc = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
            var now = DateTime.Now;
            var yIdx = now.Year - 2010; // TConst.BizMix.Default_RootYear
            if (yIdx < 0 || yIdx >= enc.Length)
                return Results.BadRequest(new { error = $"Năm {now.Year} nằm ngoài bảng mã 36 ký tự của nguồn." });
            var dateCode = $"{enc[yIdx]}{enc[now.Month]}{enc[now.Day]}";

            var seq = counter.LastValue % map.MaxSeq; // 🔴 lấy DƯ — mã quay vòng khi vượt ngưỡng
            var code = string.Format(map.Format, dto.ParamPrefix ?? "", seq, dto.ParamPostfix ?? "", dateCode);
            return Results.Ok(new { sequenceType = type, seqTable = map.Table, seq, dateCode, code });
        }).RequireAuthorization();


        // Xem bộ đếm hiện tại (không cấp số mới) — tiện cho vận hành, nguồn không có hàm tương ứng.
        app.MapGet("/api/seqcommon", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.SeqCounters.Where(x => x.OrgId == t.OrgId)
                .OrderBy(x => x.SeqTableName).Select(x => new { x.SeqTableName, x.LastValue }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== Master của module Marketing (port 1:1 các hàm `*_Get` trong BizHTC.Marketing.cs:
        // Mst_KPI(7662) · Mst_KPIType(7949) · MRK_Mst_AreaMarket(11828) · Mst_DocType(12238) ·
        // Mst_EvenType(12490) · Mst_Quater(12749) · Mst_FileType(13008) · Mst_Disbursment(13256) ·
        // Mst_Doc Get(13515)/Create(13726)/Delete(13904)). TWIN: cả WS 32-bit lẫn 64-bit. =====
        // 🔴 Ba master Mst_KPI / Mst_KPIType / MRK_Mst_AreaMarket dùng cột cờ tên `FlagAcitve` —
        //    SAI CHÍNH TẢ NGUYÊN VĂN trong DB nguồn (dòng 7808 / 8080 / 11961). Giữ nguyên, không "sửa".
        // Đây là các master mà những lượt trước phải ghi nợ vì MiniHTC chưa có
        // (Mst_KPI #112 · Mst_Quater #110 · Mst_EvenType + Mst_FileType #111).
        // ===== 🔴 #329 BÁO CÁO KPI XƯỞNG DỊCH VỤ (`Report_KPI`) — MiniHTC chưa có bản ghi báo cáo =====
        // Cụm lệch LỚN NHẤT của sweep #320 (**44 cột**). TRACE TWIN: WS `:27809` gọi
        //   `Report_KPICreate_New20221101` (**100 cột**) ⇒ bản trần (56 cột) CHẾT.
        // ⚠️ Cả hai bản nằm trong `BizCarSv.zzzzCode.cs` — tên file gợi ý "code rác" nhưng **bản LIVE ở đó**.
        //   Bài học: **đừng loại hàm theo tên file**, chỉ WS mới quyết định (cùng lệ "đừng loại theo tên hàm").
        // 📌 Bề mặt KPI của nguồn có **9 WebMethod**: Create · Update · Approved · Get · Get_Real · Get_WH ·
        //   Get_Real_WH · Create_AutoAllDealer · Create_AutoDealer. Lượt này port **bản ghi + Create/Get**;
        //   duyệt (`Approved`) và hai job tự sinh theo đại lý là **NỢ ĐÃ KHAI**.
        // ===== 🔴 #5774 SỬA LẠI TWIN #410: trace cũ bám màn ĐÃ CHẾT, không phải màn Mini đang port =====
        // Phát hiện qua 3 agent đọc toàn văn (2026-10-06): khối `#410` gốc trace `FrmReportDisplay_KPI` →
        //   `DBSerReportKPI.RptKPIGet` → bảng `Rpt_KPI` (khuôn GJ/BP). Nhưng `FrmMain.cs:583-586` (CẢ `V20` và
        //   `V20.2023.Release.V2`) CHO THẤY `MDI_ID_REPORTCREATE_KPI`/`REPORTDISPLAY_KPI`/... bị **COMMENT HẾT**
        //   khỏi menu — switch-case còn (`:1374-1390`) nhưng KHÔNG AI CHẠM TỚI được từ UI ⇒ **CHẾT**. Menu CÒN
        //   SỐNG duy nhất (`:587`, `MDI_ID_REPORT_KPI_NEW`) mở `FrmReportKPI` — màn DÙNG BẢNG `Report_KPI`
        //   (khuôn BDD/SCC/SCD/SCS, ĐÚNG khuôn entity `ReportKpi` Mini đang có ~90 cột). Twin #410 gốc SAI MÀN.
        // TWIN ĐÚNG: `FrmReportKPI.cs:914/919` → `ReportKPIService.cs:83-115` (`Report_KPIGet`) → WS
        //   `Report_KPIGet` (`WSCarSv.asmx.cs:27986`) → biz `Report_KPIGet` (`BizCarSv.zzzzCode.cs:4460`, vỏ bọc)
        //   → **`Report_KPIGet_WithParams_New20221101`** (`:4132-4459`, SQL thật). (`FrmReportKPI` còn gọi
        //   `Report_KPIGet_Real_New20221101` ở nhánh khác — hàm đó TÍNH TRỰC TIẾP từ Ser_RO/Ser_Engineer/
        //   Ser_Cavity/Mst_Param, KHÔNG đụng bảng `Report_KPI` — không áp dụng cho entity này, không port.)
        // Đối chiếu lại 5 điểm của twin cũ với TWIN ĐÚNG (xem toàn SQL `zzzzCode.cs:4178-4389`):
        //   (a) **Lọc trạng thái**: cơ chế KHÁC — form KHÔNG truyền `Flag.Active="1"` trần, mà truyền thẳng `""`
        //       (`FrmReportKPI.cs:914/919`) ⇒ `BuildClause` nhận chuỗi rỗng, tự trả `""` ngay từ đầu (không phải
        //       do không khớp toán tử). **Kết quả giống nhau**: lọc trạng thái KHÔNG BAO GIỜ chạy ở màn sống —
        //       không phải bug, mà là màn chưa từng cho người dùng lọc theo trạng thái. Port giữ nguyên: mặc định
        //       KHÔNG lọc (đúng nguồn), `status=...` là tiện ích THÊM của Mini (nguồn UI không có), `statusFilter`
        //       không còn ý nghĩa phân nhánh nguồn/Mini vì chỉ có 1 hành vi nguồn — bỏ khỏi API phía dưới.
        //   (b) Nối ẩn `mst_Dealer.FlagDealerHTC='1'`: **CÓ THẬT** ở twin đúng (`:4384`) — giữ nguyên hành vi Mini.
        //   (c) Nối TRONG ẩn `sys_user` theo `(CreatedBy=UserCode, DealerCode=DealerCode)`: **CÓ THẬT** ở twin đúng
        //       (`:4380-4382`, cột nguồn là `CreatedBy` không phải `RptBy`) — giữ nguyên hành vi Mini.
        //   (d) ❌ **KHÔNG CÒN ÁP DỤNG**: twin đúng KHÔNG CÓ `order by`/`CAST(RptMonth AS INT)` nào (đọc hết SQL
        //       `:4178-4389`, 0 ORDER BY) — tháng lấy bằng `CONVERT(INT, SUBSTRING(DateReport,6,2))` trong SELECT,
        //       không phải order-by nên không có rủi ro "ném lỗi cả truy vấn". Bug mô tả thuộc màn ĐÃ CHẾT. Việc
        //       Mini tự sắp theo năm/tháng + đẩy tháng không-phải-số xuống cuối là TIỆN ÍCH TỰ THÊM (nguồn không
        //       sắp gì cả) — giữ lại vì hợp lý, chỉ sửa lại bản chất: không phải "tái hiện đúng nguồn".
        //   (e) `.ToUpper()` trong `BuildClause`: **CÓ THẬT** ở twin đúng (cùng `DataUtils.cs:1084`, áp dụng khi
        //       lọc dealer/khác) — giữ nguyên hành vi Mini.
        //   (f) `isnull(...,0)` phủ mọi chỉ tiêu số: **CÓ THẬT** ở twin đúng (`:4198-4366`) — giữ nguyên ghi chú.
        //   (g) ❌ **KHÔNG CÒN ÁP DỤNG**: `strDealerCode` ở twin đúng **ÁP DỤNG ĐÚNG** qua
        //       `strDealerCodeConditionList`/`BuildClause` (`:4392`) — KHÔNG phải tham số chết. Ghi chú "tham số
        //       chết" cũ sai do bị gán nhầm từ màn khác (thật ra `Report_KPIGet_Real` có 1 tham số chết khác,
        //       `strListShellCode` bị ghi đè bởi config session ở `:2628` — nhưng hàm đó không liên quan bảng
        //       `Report_KPI`/entity này, không áp dụng ở đây).
        // 📌 Bài học: khi 1 cụm WinForm có "Create/Display pair" trùng tên nhóm, PHẢI tự kiểm `FrmMain.cs` còn
        //   menu-case SỐNG hay bị comment-out TRƯỚC khi trace sâu — tên nghe "mới hơn" không đảm bảo là bản chạy.
        app.MapGet("/api/reportkpis", async (AppDbContext db, ITenantContext t, string? dealer, string? status,
            long? autoId, string? year, string? month) =>
        {
            var qy = db.ReportKpis.Where(x => x.OrgId == t.OrgId);
            if (autoId.HasValue) qy = qy.Where(x => x.Id == autoId.Value);
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(x => x.DealerCode == dealer!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(year)) qy = qy.Where(x => x.RptYear == year!.Trim());
            if (!string.IsNullOrWhiteSpace(month)) qy = qy.Where(x => x.RptMonth == month!.Trim());
            // #5774: màn sống (`FrmReportKPI`) luôn truyền trạng thái RỖNG cho biz ⇒ KHÔNG BAO GIỜ lọc theo trạng
            // thái ở nguồn (không phải bug BuildClause như twin #410 cũ tưởng — xem comment phía trên). `status`
            // dưới đây là TIỆN ÍCH MINI THÊM (nguồn UI không có lựa chọn này), không phải tái hiện hành vi nguồn.
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.Status == status);

            var all = await qy.AsNoTracking().ToListAsync();
            var beforeJoins = all.Count;

            // --- Phép nối ẩn 1: chỉ đại lý thuộc mạng lưới HTC.
            var htcDealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagDealerHTC == "1")
                .Select(d => d.DealerCode).ToListAsync()).ToHashSet();
            var afterDealer = all.Where(x => x.DealerCode != null && htcDealers.Contains(x.DealerCode)).ToList();
            var droppedByDealerFlag = beforeJoins - afterDealer.Count;

            // --- Phép nối ẩn 2: người lập phải còn trong sys_user VÀ vẫn thuộc đúng đại lý đó.
            var users = await db.SysUsers.Where(u => u.OrgId == t.OrgId)
                .Select(u => new { u.UserCode, u.DealerCode, u.UserName }).ToListAsync();
            var userKey = users.Where(u => u.DealerCode != null)
                .GroupBy(u => u.UserCode + "\u0001" + u.DealerCode)
                .ToDictionary(g => g.Key, g => g.First().UserName);
            var kept = afterDealer.Where(x => x.RptBy != null && x.DealerCode != null
                && userKey.ContainsKey(x.RptBy + "\u0001" + x.DealerCode)).ToList();
            var droppedByAuthorJoin = afterDealer.Count - kept.Count;

            // --- Thứ tự nguồn: năm tăng, rồi THÁNG SẮP THEO SỐ (nguồn CAST(RptMonth AS INT)).
            var nonNumericMonths = kept.Where(x => !int.TryParse((x.RptMonth ?? "").Trim(), out _))
                .Select(x => x.RptMonth).Distinct().ToList();
            var items = kept
                .OrderBy(x => x.RptYear)
                .ThenBy(x => int.TryParse((x.RptMonth ?? "").Trim(), out var mi) ? mi : int.MaxValue)
                .Take(500).Select(x => new
            {
                // #410 Cột dẫn xuất do SQL nguồn tính, không lưu trong bảng.
                UserName = x.RptBy != null && x.DealerCode != null
                    && userKey.TryGetValue(x.RptBy + "\u0001" + x.DealerCode, out var un) ? un : null,
                RptMonthText = x.RptMonth == null ? null : "Tháng " + x.RptMonth,
                EmployeeNumber = (x.EnginerNumber ?? 0) + (x.AdvisoryNumber ?? 0)
                               + (x.EnginerBP ?? 0) + (x.StaffOrther ?? 0),
                CavityNumber = (x.CavityRONumber ?? 0) + (x.CavityBPNumber ?? 0) + (x.CavityParkingNumber ?? 0),
                x.Id,
                // #403 §12 ky bao cao
                x.RptYear, x.RptMonth, x.RptBy,
                x.AccessoryAmountAfterVAT,
                x.AccessoryAmountOut,
                x.AdvisoryNumber,
                x.ApprovedBy,
                x.ApprovedDate,
                x.CabinetPaintNumber,
                x.CarPerAdviserDay,
                x.CavityBPNumber,
                x.CavityCopperNumber,
                x.CavityMaintainNumber,
                x.CavityOtherNumber,
                x.CavityParkingNumber,
                x.CavityQtyPerEngineerBDNSCC,
                x.CavityRONumber,
                x.CountBDD,
                x.CountBDDLocal,
                x.CountBDDLocal_SCL, x.CountBDDLocal_Khac,   // #30073
                x.CountBDDPerCavityMaintain,
                x.CountBDDRoRepair,
                x.CountCarService,
                x.CountSCC,
                x.CountSCCLocal,
                x.CountSCCPerCavityRO,
                x.CountSCCRoInsurance,
                x.CountSCCRoRepair,
                x.CountSCCRoWarranty,
                x.CountSCD,
                x.CountSCDLocal,
                x.CountSCDLocal_SCL, x.CountSCDLocal_Khac,   // #30073
                x.CountSCDPerCavityCopper,
                x.CountSCDRoInsurance,
                x.CountSCDRoRepair,
                x.CountSCDRoWarranty,
                x.CountSCS,
                x.CountSCSLocal,
                x.CountSCSLocal_SCL, x.CountSCSLocal_Khac,   // #30073
                x.CountSCSPerCabinetPaint,
                x.CountSCSPerCavityBP,
                x.CountSCSRoInsurance,
                x.CountSCSRoRepair,
                x.CountSCSRoWarranty,
                x.CountSPK,
                x.CountSPKLocal,
                x.CountPDI,   // #335 §12
                x.CountPDIRoRepair,   // #335 §12
                x.CountPDILocal,   // #335 §12
                x.CountSPKRoRepair,
                x.DateReport,
                x.DealerCode,
                x.EmploymentRate,
                x.EnginerBP,
                x.EnginerNumber,
                x.LaborProductivity,
                x.LogLUBy,
                x.LogLUDateTime,
                x.PaintingTechnicianQty,
                x.PartAmountLocal,
                x.PartAmountOut,
                x.PartAmountRoInsurance,
                x.PartAmountRoRepair,
                x.PartAmountRoWarranty,
                x.PartAmountShell,
                x.PartProfitRate,
                x.RevenuePerAdviser,
                x.RevenuePerKTVBDN,
                x.RevenuePerKTVSCC,
                x.RevenuePerKTVSCD,
                x.RevenuePerKTVSCS,
                x.SerProfitRate,
                x.ServiceAmountBDDLocal,
                x.ServiceAmountBDDLocal_SCL, x.ServiceAmountBDDLocal_Khac,   // #30073
                x.ServiceAmountBDDRoRepair,
                x.ServiceAmountSCCLocal,
                x.ServiceAmountSCCLocal_SCL, x.ServiceAmountSCCLocal_Khac,   // #30073
                x.ServiceAmountSCCRoInsurance,
                x.ServiceAmountSCCRoRepair,
                x.ServiceAmountSCCRoWarranty,
                x.ServiceAmountSCDLocal,
                x.ServiceAmountSCDLocal_SCL, x.ServiceAmountSCDLocal_Khac,   // #30073
                x.ServiceAmountSCDRoInsurance,
                x.ServiceAmountSCDRoRepair,
                x.ServiceAmountSCDRoWarranty,
                x.ServiceAmountSCSLocal,
                x.ServiceAmountSCSLocal_SCL, x.ServiceAmountSCSLocal_Khac,   // #30073
                x.ServiceAmountSCSRoInsurance,
                x.ServiceAmountSCSRoRepair,
                x.ServiceAmountSCSRoWarranty,
                x.ServiceAmountSPKLocal,
                x.ServiceAmountPDIRoRepair,   // #336 §12
                x.ServiceAmountPDILocal,   // #336 §12
                x.ServiceAmountSPKRoRepair,
                x.ServiceProductivity,
                x.ServiceTechnicianQty,
                x.ShellAmountOut,
                x.SparePartsStaff,
                x.StaffOrther,
                x.Status,
                x.UnitPriceBDN,
                x.UnitPriceSCC,
                x.UnitPriceSCD,
                x.UnitPriceSCS,
                x.WorkDayQty,
                x.WorkHourActualQty,
                x.WorkHourBDNQty,
                x.WorkHourFeeQty,
                x.WorkHourPerCarRO,
                x.WorkHourQty,
                x.WorkHourSCCQty,
                x.WorkHourSCDQty,
                x.WorkHourSCSQty,
                x.CreatedBy, x.CreatedAt,
            }).ToList();   // #410 co: `kept` da la List trong bo nho (hai phep noi an loc trong C#)

            return Results.Ok(new
            {
                count = items.Count,
                matchedBeforeJoins = beforeJoins,
                droppedByDealerFlag,
                droppedByDealerFlagNote = droppedByDealerFlag > 0
                    ? "Bị loại vì đại lý KHÔNG có FlagDealerHTC = '1'. Nguồn nối mst_Dealer kèm điều kiện này "
                      + "nên báo cáo của đại lý ngoài mạng lưới HTC tồn tại trong bảng nhưng không bao giờ hiện."
                    : null,
                droppedByAuthorJoin,
                droppedByAuthorJoinNote = droppedByAuthorJoin > 0
                    ? "Bị loại vì người lập (RptBy) không còn trong sys_user, HOẶC đã chuyển sang đại lý khác "
                      + "(nguồn nối TRONG theo cả UserCode LẪN DealerCode). Báo cáo vẫn nằm trong CSDL, chỉ là "
                      + "không ai nhìn thấy nữa — mất dữ liệu lúc ĐỌC, không phải lúc ghi."
                    : null,
                statusFilterApplied = !string.IsNullOrWhiteSpace(status),
                statusFilterNote = "#5774: màn sống (`FrmReportKPI`) luôn truyền trạng thái RỖNG cho biz ⇒ KHÔNG "
                    + "BAO GIỜ lọc theo trạng thái ở nguồn thật (không phải bug BuildClause — ghi chú cũ bám "
                    + "nhầm màn `FrmReportDisplay_KPI` đã CHẾT, bị comment khỏi menu `FrmMain.cs`). Tham số "
                    + "`status` ở đây là tiện ích Mini thêm, không phải tái hiện lựa chọn nguồn (nguồn không có).",
                nonNumericMonths,
                nonNumericMonthNote = nonNumericMonths.Count > 0
                    ? "Có RptMonth không phải số. #5774: twin đúng (`Report_KPIGet_WithParams_New20221101`) KHÔNG "
                      + "có order-by nào theo RptMonth (lấy tháng bằng CONVERT/SUBSTRING(DateReport) trong SELECT, "
                      + "không sắp) — rủi ro 'CAST ném lỗi cả truy vấn' thuộc màn ĐÃ CHẾT, không áp dụng ở đây. "
                      + "Thứ tự năm/tháng dưới đây là tiện ích Mini tự thêm (nguồn không sắp gì)."
                    : null,
                derivedComputed = new[] { "EmployeeNumber", "CavityNumber", "RptMonthText", "UserName" },
                derivedNotApplicableNote = "#5774: nguồn CÓ 9 cột tổng GJ/BP (CountCarGJ/CountCarBP/AmountGJ/"
                    + "AmountBP/AmountService/AmountPart/AmountWork/HourWork) nhưng chúng thuộc bảng `Rpt_KPI` "
                    + "(khuôn GJ/BP) của màn `FrmReportCreate_KPI`/`FrmReportDisplay_KPI` — cặp màn này bị COMMENT "
                    + "khỏi menu (`FrmMain.cs:583-586`, cả 2 release TCMotor) ⇒ KHÔNG ÁP DỤNG cho entity `ReportKpi` "
                    + "(khuôn bảng `Report_KPI` của màn SỐNG `FrmReportKPI`). Không ghi nợ khung — không có gì để port.",
                nullFlattenedNote = "Nguồn bọc isnull(...,0) mọi chỉ tiêu ⇒ NULL và 0 trả về GIỐNG HỆT NHAU. "
                    + "Khác biệt NULL-hay-0 giữa lệnh TẠO (#403) và SỬA (#404) KHÔNG nhìn thấy qua endpoint này.",
                items,
            });
        }).RequireAuthorization();


        // ===== 🔴 #330 DUYỆT BÁO CÁO KPI (`Report_KPIApproved`, `zzzzCode.cs:1635`) =====
        // 🔴 "DUYỆT" Ở ĐÂY **KHÔNG ĐỔI TRẠNG THÁI** — chỉ đóng dấu người/thời điểm:
        //   `Report_KPICreate` đã đặt `Status = Stage.Finished` (**"F"**) **NGAY LÚC TẠO** (`zzzzCode.cs:`1285`);
        //   `Report_KPIApproved` đặt lại **đúng giá trị đó** rồi ghi `ApprovedDate` / `ApprovedBy` / LogLU*.
        //   ⇒ Không có luồng Pending→Approved cho báo cáo KPI, dù tên hàm gợi ý thế. Port giữ đúng: không dựng
        //     trạng thái trung gian, chỉ đóng dấu.
        // ⚠️ KHOÁ tra là **cặp (DealerCode, DateReport)**, KHÔNG phải Id.
        // ⚠️ `ApprovedDate` dùng `"yyyy-MM-dd HH:mm:ss"` ⇒ **GIỮ GIÂY** — khác các mốc của lệnh sửa chữa vốn cắt
        //   tới PHÚT (#321/#328). Độ chính xác thời gian **không đồng nhất** giữa các màn; port theo từng chỗ.
        app.MapPost("/api/reportkpis/approve", async (ReportKpiApproveDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (dealer.Length == 0 || dto.DateReport is null)
                return Results.BadRequest(new { error = "Cần DealerCode và DateReport (khoá tra của nguồn)." });

            var rows = await db.ReportKpis.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                && x.DateReport == dto.DateReport).ToListAsync();
            if (rows.Count == 0) return Results.NotFound(new { dealer, dto.DateReport });

            var now = DateTime.Now;   // giữ GIÂY, đúng nguồn
            // #1103 SỬA BUG THẬT: nguồn `Report_KPIApproved` (zzzzCode.cs:1636) KHÔNG có tham số client cho người
            // duyệt — cả `ApprovedBy` lẫn `LogLUBy` đều gán từ `strPartnerUserCode` (actor server). Port cũ nhận
            // thẳng `dto.ApprovedBy` từ client, cho phép client tự xưng là ai đã duyệt.
            var approver1103 = (partnerUserCode ?? "system").Trim();
            foreach (var r in rows)
            {
                r.Status = "F";                 // Stage.Finished — vốn đã là "F" từ lúc tạo
                r.ApprovedDate = now;
                r.ApprovedBy = approver1103;
                r.LogLUDateTime = now;
                r.LogLUBy = approver1103;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                dealerCode = dealer, dto.DateReport, approved = rows.Count,
                status = "F",
                note = "Duyệt KPI chỉ đóng dấu ApprovedDate/ApprovedBy — Status đã là \"F\" từ lúc TẠO, không đổi.",
            });
        }).RequireAuthorization();


        // ===== 🔴 #330 SINH BÁO CÁO KPI TỰ ĐỘNG — hai job LIVE, **ghi KHÁC SỐ CỘT** =====
        // TRACE TWIN cả hai (WS `:30350` và `:30418`) rồi lần tiếp xuống hàm chúng gọi:
        //   `Report_KPICreate_AutoAllDealer`        (LIVE) → gọi `Report_KPICreateX`            ⇒ **61 cột**
        //   `Report_KPICreate_AutoDealer_New20221101` (LIVE) → gọi `Report_KPICreateX_New20221101` ⇒ **105 cột**
        //   (`Report_KPICreate_AutoDealer` bản trần KHÔNG được WS gọi ⇒ chết.)
        // 🔴 ⇒ **Chạy job "TẤT CẢ đại lý" ghi 61 cột; chạy job "MỘT đại lý" ghi 105 cột — cùng bảng `Report_KPI`.**
        //   Báo cáo sinh hàng loạt **thiếu 44 cột** so với sinh lẻ. Đây là bất nhất CÓ THẬT trong nguồn,
        //   không phải port sót — trả cờ `columnSetNote` để người đối chiếu thấy ngay.
        //
        // ⚠️ GUARD NGÀY BÁO CÁO (chỉ có ở `AutoAllDealer`):
        //   `if (strDateReport.CompareTo(DateTime.Now.ToString("yyyy-MM-01")) > 0) throw …_InvalidDateReport`
        //   ⇒ **so CHUỖI**, không phải so ngày: chỉ cho sinh báo cáo cho **kỳ ≤ ngày 1 tháng hiện tại**.
        //   Port so chuỗi y hệt để biên giới trùng khớp với nguồn.
        app.MapPost("/api/reportkpis/auto", async (ReportKpiAutoDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.DateReport is null) return Results.BadRequest(new { error = "Cần DateReport." });
            var dateStr = dto.DateReport.Value.ToString("yyyy-MM-dd");
            var boundary = DateTime.Now.ToString("yyyy-MM-01");
            // so CHUỖI đúng như nguồn (CompareTo trên chuỗi "yyyy-MM-dd")
            if (string.CompareOrdinal(dateStr, boundary) > 0)
                return Results.BadRequest(new
                {
                    error = "Kỳ báo cáo không hợp lệ: chỉ sinh cho kỳ ≤ ngày 1 tháng hiện tại.",
                    dateReport = dateStr, boundary,
                });

            // ===== 🔴 #335 LỌC ĐẠI LÝ — #330 port THIẾU HẲN, đây là GAP của chính lượt trước =====
            // Nguồn (`ZTemp.cs`, trong cả hai job auto):
            //   `from Mst_Dealer t where t.DealerCode not in ('VN101') -- Đại lý idocNet Test`
            //   `and t.FlagActive = '1' and t.FlagDealerHTC = '1'`
            // #330 dùng `db.Dealers.Where(d => d.OrgId == t.OrgId)` — **không lọc gì** ⇒ sẽ sinh báo cáo KPI cho
            //   đại lý đã ngừng hoạt động, đại lý KHÔNG thuộc HTC, và cả **đại lý TEST VN101**. Nay vá đủ ba điều kiện.
            var oneDealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var allDealers = oneDealer.Length == 0;

            var dq = db.Dealers.Where(d => d.OrgId == t.OrgId
                && d.DealerCode != "VN101"          // đại lý idocNet Test — nguồn loại đích danh
                && d.FlagActive == "1"
                && d.FlagDealerHTC == "1");
            if (!allDealers) dq = dq.Where(d => d.DealerCode == oneDealer);
            var dealers = await dq.Select(d => d.DealerCode).ToListAsync();

            // ===== 🔴 #335 CỬA SỔ KỲ BÁO CÁO — nguồn tính từ `strDateReport` =====
            //   `strDateFrom = dtimeReport.ToString("yyyy-MM-01")`  (mùng 1 của tháng kỳ)
            //   `strDateTo   = dtimeReport.AddMonths(1).ToString("yyyy-MM-01") rồi AddDays(-1)` (ngày cuối tháng)
            var rp = dto.DateReport!.Value;
            var dateFrom = new DateTime(rp.Year, rp.Month, 1);
            var dateTo = dateFrom.AddMonths(1).AddDays(-1);

            // ===== 🔴 #335 QUẦN THỂ LỆNH được tính (`#tbl_Ser_RO`) =====
            //   `and sr.ActualDeliveryDate >= @strDateFrom and sr.ActualDeliveryDate <= @strDateTo`
            //   `and sr.[status] in ('FNS')`
            // ⚠️ Mốc lọc là **ActualDeliveryDate (giờ giao xe thực tế)**, KHÔNG phải ngày lập lệnh hay
            //   `FinishedDate` ⇒ lệnh hoàn tất cuối tháng trước mà giao xe tháng này thì tính vào **tháng này**.
            // ⚠️ `'FNS'` là từ vựng của nguồn; MiniHTC dùng nhãn `"Finished"` cho cùng trạng thái đó.
            var roIds = await db.RepairOrders
                .Where(r => r.OrgId == t.OrgId && r.Status == "Finished"
                    && r.ActualDeliveryDate != null
                    && r.ActualDeliveryDate >= dateFrom && r.ActualDeliveryDate <= dateTo)
                .Select(r => new { r.Id, r.DealerCode, r.ActualDeliveryDate }).ToListAsync();

            // #336: thêm Factor/Price/Vat để tính DOANH THU TIỀN CÔNG, ngoài phân loại để ĐẾM LƯỢT (#335).
            var items = await db.RoServiceItems.Where(i => i.OrgId == t.OrgId)
                .Select(i => new { i.RoId, i.ROType, i.ExpenseType, i.Factor, i.Price, i.Vat }).ToListAsync();

            // ===== 🔴 #336 THAM SỐ ĐƠN GIÁ CÔNG — nguồn đọc `#tbl_Mst_Param` theo `ParamCode` =====
            // `UnitPriceBDN` · `UnitPriceSCC` · `UnitPriceSCD` · `UnitPriceSCS` (đã có sẵn trong catalog
            //   `DealerServiceOptCatalog` của MiniHTC).
            // ⚠️ **BDD dùng tham số tên BDN**: loại công việc là `BDD` (Bảo Dưỡng) nhưng đơn giá tra bằng
            //   `UnitPrice**BDN**` (Bảo Dưỡng Nhanh). Lệch tên CÓ THẬT trong nguồn — không phải gõ nhầm ở đây.
            var prm = (await db.DealerServiceOptions.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => x.ParamCode).ToDictionary(g => g.Key, g => g.First().ParamValue);
            decimal Prm(string code) => prm.TryGetValue(code, out var v)
                && decimal.TryParse(v, out var d) ? d : 0m;
            var upBDN = Prm("UnitPriceBDN"); var upSCC = Prm("UnitPriceSCC");
            var upSCD = Prm("UnitPriceSCD"); var upSCS = Prm("UnitPriceSCS");

            // ===== 🔴 #337 DOANH THU PHỤ TÙNG =====
            // Danh sách mã **dầu nhớt** — nguồn đọc từ web.config; ở đây là tham số `ListShellCode`.
            var shellCodes = (prm.TryGetValue("ListShellCode", out var sc) ? sc : "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.ToUpperInvariant()).ToHashSet();

            // ⚠️ Nguồn `inner join Ser_Mst_Part smp` ⇒ dòng phụ tùng **không có trong danh mục** bị LOẠI khỏi
            //   doanh thu (không phải cộng 0 — mà biến mất). Giữ đúng: lọc theo tập mã có trong danh mục.
            var partMaster = (await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => p.PartCode).ToListAsync()).ToHashSet();

            var parts = await db.RoPartItems.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.RoId, p.PartCode, p.ExpenseType, p.FlagAccessory,
                    p.Factor, p.NeedQty, p.UnitPrice, p.Vat }).ToListAsync();

            // ===== 🔴 #338 DANH MỤC KTV và KHOANG — cùng MỘT vị từ hiệu lực theo ngày =====
            // Nguồn (cho cả `Ser_Engineer` lẫn `Ser_Cavity`): `Isactive = '1'` **và** ba nhánh
            //   `(Start is null and Finish is null)`
            //   `or (Start <= @strDateTo and Finish is null)`
            //   `or (Start <= @strDateTo and Finish >= @strDateTo)`
            // 🔴 Ngay phía trên là **bản CŨ bị comment** dùng `@strDateFrom`, kèm chú thích
            //   *"20221220. HuongTTT. Ms Đông confirm luật cũ là sai. Đúng là lấy những KTV có Ngày bắt đầu
            //   trong tháng tìm kiếm"* ⇒ port **bản ACTIVE (mốc dateTo)**, không port dòng comment.
            // ⚠️ Nhánh 3 đòi `Finish >= dateTo` ⇒ **KTV nghỉ giữa tháng bị loại HẲN** khỏi kỳ đó
            //   (không tính theo tỉ lệ ngày công). Đó là luật của nguồn, giữ nguyên.
            bool Effective(DateTime? start, DateTime? finish) =>
                (start == null && finish == null)
                || (start != null && start <= dateTo && finish == null)
                || (start != null && start <= dateTo && finish != null && finish >= dateTo);

            static DateTime? AsDate(string? s) => DateTime.TryParse(s, out var v) ? v : (DateTime?)null;
            bool EffectiveStr(string? start, string? finish) => Effective(AsDate(start), AsDate(finish));

            var engineers = (await db.ServiceEngineers.Where(e => e.OrgId == t.OrgId && e.IsActive == "1")
                    .Select(e => new { e.DealerCode, e.IsEngineer, e.StartWorkDate, e.FinishWorkDate }).ToListAsync())
                .Where(e => Effective(e.StartWorkDate, e.FinishWorkDate)).ToList();

            var cavities = (await db.Cavities.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1")
                    .Select(c => new { c.DealerCode, c.CavityType, c.StartUseDate, c.FinishUseDate }).ToListAsync())
                // Cavity luu ngay dang CHUOI (khac ServiceEngineer dung DateTime) => doi truoc khi so.
                //   Chuoi rong / khong parse duoc coi nhu NULL, dung nhu isnull cua nguon.
                .Where(c => EffectiveStr(c.StartUseDate, c.FinishUseDate)).ToList();

            var created = 0;
            foreach (var d in dealers)
            {
                // Không sinh trùng kỳ cho cùng đại lý.
                if (await db.ReportKpis.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == d
                        && x.DateReport == dto.DateReport)) continue;

                var ro = roIds.Where(r => r.DealerCode == d).Select(r => r.Id).ToHashSet();
                // ===== 🔴 #335 CÁCH ĐẾM: đếm **LỆNH (lượt xe)**, KHÔNG đếm dòng dịch vụ =====
                //   `select count(0) from #tbl_Ser_RO q where q.ROID in (select t.ROID from items where …)`
                //   ⇒ một lệnh có 5 dòng SCC vẫn chỉ tính **1 lượt**. Đếm dòng dịch vụ là SAI.
                //   ⇒ cũng vì thế `CountSCC` **KHÔNG** bằng tổng 4 mã nguồn tiền: một lệnh vừa có dòng
                //     khách trả tiền vừa có dòng bảo hành sẽ được đếm ở **cả hai**.
                int N(string type, string? exp = null) => items
                    .Where(i => ro.Contains(i.RoId) && i.ROType == type
                        && (exp == null || i.ExpenseType == exp))
                    .Select(i => i.RoId).Distinct().Count();

                // ===== 🔴 #336 DOANH THU TIỀN CÔNG theo cặp loại×nguồn-tiền =====
                //   `SUM(isnull(sri.Factor,0) * isnull(sri.Price,0) * (1 + (sri.VAT * 0.01)))`
                //   ⇒ **ĐÃ GỒM VAT**; `Factor` là hệ số giờ công. Không có `distinct`: tính TỪNG DÒNG dịch vụ
                //     (khác nhóm ĐẾM ở #335 vốn `distinct` theo lệnh) — hai nhóm chỉ tiêu, hai đơn vị.
                decimal A(string type, string exp) => items
                    .Where(i => ro.Contains(i.RoId) && i.ROType == type && i.ExpenseType == exp)
                    .Sum(i => i.Factor * i.Price * (1m + i.Vat * 0.01m));

                var aBDD = A("BDD", "ROREPAIR") + A("BDD", "LOCAL");
                var aSCC = A("SCC", "ROREPAIR") + A("SCC", "ROWARRANTY") + A("SCC", "ROINSURANCE") + A("SCC", "LOCAL");
                var aSCD = A("SCD", "ROREPAIR") + A("SCD", "ROWARRANTY") + A("SCD", "ROINSURANCE") + A("SCD", "LOCAL");
                var aSCS = A("SCS", "ROREPAIR") + A("SCS", "ROWARRANTY") + A("SCS", "ROINSURANCE") + A("SCS", "LOCAL");

                // ===== 🔴 #336 GIỜ CÔNG = DOANH THU ÷ ĐƠN GIÁ CÔNG (không phải giờ bấm máy) =====
                //   `case when UnitPriceX = 0 then 0 else Round(round(<doanh thu>, 0) / UnitPriceX, 1) end`
                //   ⚠️ Làm tròn **HAI BƯỚC**: doanh thu về 0 số lẻ TRƯỚC khi chia, thương về 1 số lẻ.
                //   ⚠️ Đơn giá = 0 ⇒ trả 0, KHÔNG chia (guard chia-cho-không của nguồn).
                decimal WH(decimal amount, decimal unitPrice) => unitPrice == 0m ? 0m
                    : Math.Round(Math.Round(amount, 0, MidpointRounding.AwayFromZero) / unitPrice, 1,
                        MidpointRounding.AwayFromZero);
                var whBDN = WH(aBDD, upBDN); var whSCC = WH(aSCC, upSCC);
                var whSCD = WH(aSCD, upSCD); var whSCS = WH(aSCS, upSCS);

                // ===== 🔴 #336 SỐ NGÀY LÀM VIỆC — chú thích nguồn MÂU THUẪN với code =====
                //   Chú thích: *"Bằng tổng số ngày **tạo RO** trong tháng"*
                //   Code:      `group by t.DealerCode, t.**ActualDeliveryFormatDate**` rồi đếm nhóm
                //   ⇒ thực chất là **số ngày CÓ GIAO XE** phân biệt, KHÔNG phải ngày tạo lệnh.
                //     Port theo **CODE** (lệ: nguồn sự thật là câu lệnh đang chạy, không phải chú thích).
                var workDayQty = roIds.Where(r => r.DealerCode == d && r.ActualDeliveryDate != null)
                    .Select(r => r.ActualDeliveryDate!.Value.Date).Distinct().Count();

                // ===== 🔴 #338 ĐẾM KTV / KHOANG theo đại lý, rồi ra giờ công hành chính và các tỉ lệ =====
                int NE(string type) => engineers.Count(e => e.DealerCode == d && e.IsEngineer == type);
                int NC(string type) => cavities.Count(c => c.DealerCode == d && c.CavityType == type);

                // A.I — số lượng nhân sự theo vai trò (đếm từ danh mục, KHÔNG do người dùng khai).
                var advisoryNumber = NE("CVDV");     // cố vấn dịch vụ
                var enginerNumber = NE("SCC");       // KTV sửa chữa chung

                // A.II — số khoang theo loại. Mã loại khoang: BDN · SCC · KHAC · KD (đồng) · KS (sơn) · BS (buồng sơn).
                var cavMaintain = NC("BDN"); var cavRO = NC("SCC"); var cavOther = NC("KHAC");
                var cavCopper = NC("KD"); var cavBP = NC("KS"); var cabinetPaint = NC("BS");

                // A.I — bốn vai trò còn lại. Bảy mã `IsEngineer` của nguồn phủ đủ ở đây:
                //   CVDV (cố vấn) · BDN · SCC · KTVD (đồng) · KTVS (sơn) · NVPT (phụ tùng) · KHAC.
                var serviceTechQty = NE("BDN");      // KTV bảo dưỡng nhanh
                var enginerBP = NE("KTVD");          // KTV đồng
                var paintingTechQty = NE("KTVS");    // KTV sơn
                var sparePartsStaff = NE("NVPT");    // nhân viên phụ tùng
                var staffOrther = NE("KHAC");        // nhân viên khác (rửa xe, thu ngân…)

                // A.IV.2 — giờ công HÀNH CHÍNH = (số KTV 4 loại) × số ngày làm việc × 8.
                // ⚠️ Nguồn có **HAI công thức cũ bị comment** dùng tập loại KTV khác hẳn
                //   (KTVD/KTVS/NVPT/KHAC, và một bản đếm theo KHOANG) — chỉ port bản **đang chạy**:
                //   `BDN + SCC + KTVD + KTVS`.
                var ktvCount = NE("BDN") + NE("SCC") + NE("KTVD") + NE("KTVS");
                var workHourQty = (decimal)ktvCount * workDayQty * 8m;

                // Tỉ lệ — mẫu chung: `<tử> / <mẫu1> / <mẫu2>`, làm tròn 1 số lẻ,
                //   guard `khi mẫu nào = 0 thì trả 0` (không chia).
                // Mẫu MỘT mẫu số (nguồn: `case when <mẫu> = 0 then 0 else Round(tử/mẫu, 1) end`).
                decimal Ratio1(decimal num, decimal den) =>
                    den == 0m ? 0m : Math.Round(num / den, 1, MidpointRounding.AwayFromZero);

                decimal Ratio(decimal num, decimal den1, decimal den2) =>
                    den1 == 0m || den2 == 0m ? 0m
                    : Math.Round(num / den1 / den2, 1, MidpointRounding.AwayFromZero);

                // ===== 🔴 #337 DOANH THU PHỤ TÙNG theo nguồn tiền =====
                //   `SUM(isnull(Factor,0) * isnull(Quantity,0) * isnull(Price,0) * (1 + VAT*0.01))`
                //   ⚠️ Công thức phụ tùng có **THÊM `Quantity`** so với công thức tiền công (#336) —
                //     tiền công chỉ `Factor × Price × (1+VAT)`. Bốn thừa số, không phải ba.
                //   Bộ lọc chung: `ExpenseType = <mã>` **và** `FlagAccessory = '0'` (loại phụ kiện)
                //     **và** `PartCode NOT IN <danh sách dầu nhớt>` **và** có trong danh mục phụ tùng.
                decimal PA(string exp) => parts
                    .Where(p => ro.Contains(p.RoId) && p.ExpenseType == exp
                        && p.FlagAccessory == "0"
                        && !shellCodes.Contains(p.PartCode.ToUpperInvariant())
                        && partMaster.Contains(p.PartCode))
                    .Sum(p => p.Factor * p.NeedQty * p.UnitPrice * (1m + p.Vat * 0.01m));

                // 🔴 NHÓM DẦU NHỚT LỌC **KHÁC HẲN** bốn nhóm trên: chỉ `PartCode IN <danh sách>` —
                //   **KHÔNG** lọc `ExpenseType`, **KHÔNG** lọc `FlagAccessory`. Bất đối xứng CÓ THẬT trong nguồn
                //   ⇒ một dòng dầu nhớt là phụ kiện, hoặc thuộc nguồn tiền bất kỳ, vẫn được cộng vào đây.
                var paShell = parts
                    .Where(p => ro.Contains(p.RoId)
                        && shellCodes.Contains(p.PartCode.ToUpperInvariant())
                        && partMaster.Contains(p.PartCode))
                    .Sum(p => p.Factor * p.NeedQty * p.UnitPrice * (1m + p.Vat * 0.01m));

                db.ReportKpis.Add(new ReportKpi
                {
                    OrgId = t.OrgId, DealerCode = d, DateReport = dto.DateReport,

                    // #337 doanh thu phụ tùng — nguồn `round(..., 0)` khi ghi ra báo cáo.
                    PartAmountRoRepair = Math.Round(PA("ROREPAIR"), 0, MidpointRounding.AwayFromZero),
                    PartAmountRoWarranty = Math.Round(PA("ROWARRANTY"), 0, MidpointRounding.AwayFromZero),
                    PartAmountRoInsurance = Math.Round(PA("ROINSURANCE"), 0, MidpointRounding.AwayFromZero),
                    PartAmountLocal = Math.Round(PA("LOCAL"), 0, MidpointRounding.AwayFromZero),
                    PartAmountShell = Math.Round(paShell, 0, MidpointRounding.AwayFromZero),

                    // #336 doanh thu tiền công — 18 cặp, đúng bộ mà `Report_KPICreateX_New20221101` ghi.
                    ServiceAmountBDDRoRepair = A("BDD", "ROREPAIR"), ServiceAmountBDDLocal = A("BDD", "LOCAL"),
                    ServiceAmountSCCRoRepair = A("SCC", "ROREPAIR"), ServiceAmountSCCRoWarranty = A("SCC", "ROWARRANTY"),
                    ServiceAmountSCCRoInsurance = A("SCC", "ROINSURANCE"), ServiceAmountSCCLocal = A("SCC", "LOCAL"),
                    ServiceAmountSCDRoRepair = A("SCD", "ROREPAIR"), ServiceAmountSCDRoWarranty = A("SCD", "ROWARRANTY"),
                    ServiceAmountSCDRoInsurance = A("SCD", "ROINSURANCE"), ServiceAmountSCDLocal = A("SCD", "LOCAL"),
                    ServiceAmountSCSRoRepair = A("SCS", "ROREPAIR"), ServiceAmountSCSRoWarranty = A("SCS", "ROWARRANTY"),
                    ServiceAmountSCSRoInsurance = A("SCS", "ROINSURANCE"), ServiceAmountSCSLocal = A("SCS", "LOCAL"),
                    ServiceAmountSPKRoRepair = A("SPK", "ROREPAIR"), ServiceAmountSPKLocal = A("SPK", "LOCAL"),
                    ServiceAmountPDIRoRepair = A("PDI", "ROREPAIR"), ServiceAmountPDILocal = A("PDI", "LOCAL"),

                    // #336 giờ công quy từ doanh thu + tổng giờ công có tính phí (= tổng 4 nhóm).
                    WorkHourBDNQty = whBDN, WorkHourSCCQty = whSCC,
                    WorkHourSCDQty = whSCD, WorkHourSCSQty = whSCS,
                    WorkHourFeeQty = whBDN + whSCC + whSCD + whSCS,
                    WorkDayQty = workDayQty,

                    // #338 nhân sự / khoang / giờ công hành chính.
                    AdvisoryNumber = advisoryNumber, EnginerNumber = enginerNumber,
                    CavityMaintainNumber = cavMaintain, CavityRONumber = cavRO, CavityOtherNumber = cavOther,
                    CavityCopperNumber = cavCopper, CavityBPNumber = cavBP, CabinetPaintNumber = cabinetPaint,
                    WorkHourQty = workHourQty,

                    // #338 tỉ lệ khai thác — lượt xe / nguồn lực / ngày.
                    // #339 số lượng nhân sự theo vai trò.
                    ServiceTechnicianQty = serviceTechQty, EnginerBP = enginerBP,
                    PaintingTechnicianQty = paintingTechQty, SparePartsStaff = sparePartsStaff,
                    StaffOrther = staffOrther,

                    // ===== 🔴 #339 CHỤP LẠI THAM SỐ vào chính bản báo cáo =====
                    // Nguồn ghi thẳng `SerProfitRate`/`PartProfitRate`/`UnitPrice*` vào `Report_KPI`.
                    // ⇒ Báo cáo giữ **ảnh chụp** tham số tại thời điểm sinh; sửa tham số sau đó **không**
                    //   làm đổi báo cáo cũ. Nhờ vậy mới truy ngược được vì sao giờ công tháng trước ra thế.
                    SerProfitRate = Prm("SerProfitRate"), PartProfitRate = Prm("PartProfitRate"),
                    UnitPriceBDN = upBDN, UnitPriceSCC = upSCC, UnitPriceSCD = upSCD, UnitPriceSCS = upSCS,

                    // #339 doanh thu tiền công bình quân đầu KTV — mỗi loại chia cho ĐÚNG vai trò của nó.
                    RevenuePerKTVBDN = Ratio1(aBDD, serviceTechQty),
                    RevenuePerKTVSCC = Ratio1(aSCC, enginerNumber),
                    RevenuePerKTVSCD = Ratio1(aSCD, enginerBP),
                    RevenuePerKTVSCS = Ratio1(aSCS, paintingTechQty),

                    // #339 năng suất xưởng = giờ công CÓ TÍNH PHÍ / giờ công HÀNH CHÍNH.
                    ServiceProductivity = Ratio1(whBDN + whSCC + whSCD + whSCS, workHourQty),
                    // #339 số khoang BDN+SCC trên mỗi KTV BDN+SCC.
                    CavityQtyPerEngineerBDNSCC = Ratio1(cavMaintain + cavRO, serviceTechQty + enginerNumber),

                    CarPerAdviserDay = Ratio(ro.Count, advisoryNumber, workDayQty),
                    CountBDDPerCavityMaintain = Ratio(N("BDD"), cavMaintain, workDayQty),
                    CountSCCPerCavityRO = Ratio(N("SCC"), cavRO, workDayQty),
                    CountSCDPerCavityCopper = Ratio(N("SCD"), cavCopper, workDayQty),
                    CountSCSPerCavityBP = Ratio(N("SCS"), cavBP, workDayQty),
                    CountSCSPerCabinetPaint = Ratio(N("SCS"), cabinetPaint, workDayQty),
                    Status = "F",                       // nguồn đặt Finished ngay lúc tạo
                    CreatedBy = dto.CreatedBy,

                    // I. Tổng số lượt xe dịch vụ = đếm TOÀN BỘ lệnh trong kỳ (không lọc theo loại).
                    CountCarService = ro.Count,

                    // 1. Bảo dưỡng — chỉ có ROREPAIR và LOCAL (không có bảo hành/bảo hiểm).
                    CountBDD = N("BDD"), CountBDDRoRepair = N("BDD", "ROREPAIR"), CountBDDLocal = N("BDD", "LOCAL"),
                    // 2. Sửa chữa chung — đủ bốn nguồn tiền.
                    CountSCC = N("SCC"), CountSCCRoRepair = N("SCC", "ROREPAIR"),
                    CountSCCRoWarranty = N("SCC", "ROWARRANTY"), CountSCCRoInsurance = N("SCC", "ROINSURANCE"),
                    CountSCCLocal = N("SCC", "LOCAL"),
                    // 3. Sửa chữa đồng.
                    CountSCD = N("SCD"), CountSCDRoRepair = N("SCD", "ROREPAIR"),
                    CountSCDRoWarranty = N("SCD", "ROWARRANTY"), CountSCDRoInsurance = N("SCD", "ROINSURANCE"),
                    CountSCDLocal = N("SCD", "LOCAL"),
                    // 4. Sửa chữa sơn.
                    CountSCS = N("SCS"), CountSCSRoRepair = N("SCS", "ROREPAIR"),
                    CountSCSRoWarranty = N("SCS", "ROWARRANTY"), CountSCSRoInsurance = N("SCS", "ROINSURANCE"),
                    CountSCSLocal = N("SCS", "LOCAL"),
                    // 5. Phụ kiện — chỉ ROREPAIR và LOCAL.
                    CountSPK = N("SPK"), CountSPKRoRepair = N("SPK", "ROREPAIR"), CountSPKLocal = N("SPK", "LOCAL"),
                    // 6. PDI — chỉ ROREPAIR và LOCAL.
                    CountPDI = N("PDI"), CountPDIRoRepair = N("PDI", "ROREPAIR"), CountPDILocal = N("PDI", "LOCAL"),
                });
                created++;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                dateReport = dateStr, mode = allDealers ? "AutoAllDealer" : "AutoDealer",
                dealers = dealers.Count, created,
                dateFrom = dateFrom.ToString("yyyy-MM-dd"), dateTo = dateTo.ToString("yyyy-MM-dd"),
                // 📌 #335: đã port **nhóm ĐẾM LƯỢT** (25 chỉ tiêu: tổng lượt xe + 6 tổng theo loại + 18 cặp
                //   loại×nguồn-tiền). Các nhóm còn lại của nguồn **CHƯA** port ⇒ khai rõ, không nhận vơ:
                //   – doanh thu tiền công `ServiceAmount*` (SUM Factor×Price×(1+VAT/100) theo 18 cặp)
                //   – giờ công `WorkHour*` (= doanh thu ÷ tham số đơn giá `UnitPrice{BDN,SCC,SCD,SCS}`)
                //   – các tỉ lệ /khoang /CVDV /ngày, doanh thu phụ tùng, lợi nhuận gộp
                computedFigures = "counts+amounts+feehours",
                computedGroups = new[]
                {
                    "CountCarService", "Count<Loại>", "Count<Loại><NguồnTiền>",           // #335
                    "ServiceAmount<Loại><NguồnTiền> (18 cặp)",                            // #336
                    "WorkHour{BDN,SCC,SCD,SCS}Qty", "WorkHourFeeQty", "WorkDayQty",       // #336
                    "PartAmount{RoRepair,RoWarranty,RoInsurance,Local,Shell}",            // #337
                    "AdvisoryNumber/EnginerNumber", "Cavity*Number/CabinetPaintNumber",   // #338
                    "WorkHourQty", "CarPerAdviserDay", "Count<Loại>Per<Khoang>",          // #338
                    "ServiceTechnicianQty/EnginerBP/PaintingTechnicianQty/SparePartsStaff/StaffOrther", // #339
                    "SerProfitRate/PartProfitRate/UnitPrice* (ảnh chụp tham số)",         // #339
                    "RevenuePerKTV*", "ServiceProductivity", "CavityQtyPerEngineerBDNSCC",// #339
                },
                // 🔴 #338 `CavityParkingNumber`: nguồn có cột nhưng **câu tính đã bị COMMENT**
                //   (`--, (select count(0) … CavityType='BS') CavityParkingNumber`) ⇒ **luôn rỗng trong MỌI
                //   báo cáo**, giống họ `Count*Local_SCL` ở #335. Không tính, và nói rõ vì sao.
                alwaysEmptyInSource = new[] { "CavityParkingNumber" },
                // 🔴 #337 Danh sách mã dầu nhớt CHƯA khai ⇒ `PartAmountShell` = 0 và bốn nhóm kia **không loại**
                //   dầu nhớt ra, nên bị cộng dư. Trả cờ để phân biệt "chưa cấu hình" với "không có số liệu".
                shellCodeConfigured = shellCodes.Count > 0,
                // Còn lại — vẫn CHƯA port, cần dữ liệu MiniHTC hiện chưa có:
                //   `WorkHourQty` cần **danh mục KTV theo loại** (`Ser_Engineer.IsEngineer` ∈ BDN/SCC/KTVD/KTVS);
                //   `WorkHourActualQty` cần **phút sửa chữa thực tế từng lệnh** (trừ thời gian tạm dừng);
                //   `PartAmount*` cần dòng phụ tùng theo nguồn tiền; các tỉ lệ /khoang /CVDV /ngày ăn theo hai cái trên.
                // `PartAmountOut` CHƯA port: nguồn lấy từ **phiếu XUẤT KHO** (`Ser_Inv_StockOut` + chi tiết),
                //   không phải dòng phụ tùng của lệnh; lại lọc bằng `smpt.TypeName <> N'Phụ kiện'` —
                //   **so khớp theo TÊN loại phụ tùng**, không theo mã ⇒ đổi tên danh mục là hỏng bộ lọc.
                // Còn lại đều cần dữ liệu MiniHTC chưa theo dõi: `WorkHourActualQty` (phút sửa chữa thực tế,
                //   trừ thời gian tạm dừng) — và `WorkHourPerCarRO` ăn theo nó; `PartAmountOut` (phiếu xuất kho).
                // Còn lại đều **chặn bởi dữ liệu**, không phải bởi công thức:
                //   `WorkHourActualQty` (phút sửa chữa thực tế, trừ tạm dừng) — và `WorkHourPerCarRO`,
                //     `LaborProductivity`, `EmploymentRate` đều chia cho nó nên cùng bị chặn;
                //   `PartAmountOut` · `ShellAmountOut` · `AccessoryAmountOut` · `AccessoryAmountAfterVAT`
                //     lấy từ **phiếu xuất kho**, và `RevenuePerAdviser` cộng chúng qua `AllPartAmount`
                //     ⇒ tính bây giờ sẽ ra số **THẤP HƠN thực tế**, nên KHÔNG tính, thà để trống.
                pendingGroups = new[] { "WorkHourActualQty", "WorkHourPerCarRO", "LaborProductivity", "EmploymentRate",
                    "PartAmountOut", "ShellAmountOut", "AccessoryAmountOut", "AccessoryAmountAfterVAT", "RevenuePerAdviser" },
                unitPrices = new { upBDN, upSCC, upSCD, upSCS },
                // 🔴 Đơn giá = 0 ⇒ mọi giờ công của nhóm đó bằng 0 (guard của nguồn), KHÔNG phải lỗi tính.
                unitPriceMissing = new[] { upBDN, upSCC, upSCD, upSCS }.Count(v => v == 0m),
                // 🔴 Nguồn ĐÓNG CỨNG 0 cho các chỉ tiêu tách nội bộ: `, 0 CountSCCLocal_SCL` và
                //   `, 0 CountSCCLocal_Khac` (lặp cho BDD/SCD/SCS) ⇒ "số lượt sửa chữa lại" và "khác
                //   (PDI, xe lưu kho, xe lái thử)" **luôn bằng 0 trong MỌI báo cáo**, không phải do thiếu dữ liệu.
                alwaysZeroInSource = new[] { "Count*Local_SCL", "Count*Local_Khac" },
                columnSetNote = allDealers
                    ? "Nguồn: job TẤT CẢ đại lý gọi Report_KPICreateX (61 cột) — THIẾU 44 cột so với job một đại lý."
                    : "Nguồn: job MỘT đại lý gọi Report_KPICreateX_New20221101 (105 cột) — bộ đầy đủ.",
                note = "Guard kỳ báo cáo so CHUỖI với ngày 1 tháng hiện tại, đúng như nguồn.",
            });
        }).RequireAuthorization();


        // ===== 🔴 #403 ĐÍNH CHÍNH: nguồn CÓ guard duy nhất (đại lý, năm, tháng) =====
        // TRACE 4 tầng của màn `FrmReportCreate_KPI`: form → `DBSerReportKPI.RptKPICreate` (37 tham số)
        //   → WS `RptKPICreate` → biz `RptKPICreate` (`BizCarSv.Service.Report.cs:3759`).
        //
        // 🔴 Chú thích cũ ở đây ghi *"Nguồn không chặn trường nào ở mức biz"* — **SAI**. Đọc biz thấy khối
        //   `#region //Check` gọi `CheckExistRptKPIYearMonth(DealerCode, RptYear, RptMonth)`
        //   ⇒ **một đại lý chỉ có MỘT báo cáo KPI cho mỗi cặp (năm, tháng)**. Thiếu guard này thì mỗi lần
        //     bấm Tạo lại sinh thêm một bản trùng kỳ, và mọi báo cáo tổng hợp đếm hai lần.
        // ⚠️ Nguồn gán **luôn luôn** năm cột khung: `DealerCode` · `RptYear` · `RptMonth` · `RptBy` · `Status`;
        //   còn **mọi chỉ tiêu số** chỉ gán khi **khác rỗng** (`if (!StringUtils.IsEmpty(...))`) ⇒ ô để trống
        //   thành **NULL**, không phải 0. Giữ đúng: DTO dùng kiểu nullable, không ép về 0.
        // ⚠️ Ghi bằng `_dbMain.SaveData("Rpt_KPI", dt_KPI)` — **dạng HAI THAM SỐ**, tức ghi mọi cột của
        //   DataTable (lệ đã đo ở #374/#381), và chỉ ghi trên **DB Main** (không WH/Dealer).
        // ===== 🔴 #404 SỬA BÁO CÁO KPI (`RptKPIUpdate`, `Service.Report.cs:4096`) =====
        // Cùng màn `FrmReportCreate_KPI` với #403, nhưng **hai thao tác cư xử KHÁC NHAU** ở hai điểm:
        //
        // 🔴 1. **GUARD KHÁC NHAU** — và đây là một lỗ hổng của nguồn:
        //    · TẠO   dùng `CheckExistRptKPIYearMonth(DealerCode, RptYear, RptMonth)` ⇒ **chống trùng kỳ**.
        //    · SỬA   dùng `CheckExistRptKPI(strAutoID)` ⇒ **chỉ kiểm bản ghi có tồn tại**.
        //    ⇒ Sửa **được phép dời báo cáo sang một kỳ đã có báo cáo khác** — không ai chặn. Cửa sau đúng
        //      vào cái mà guard lúc tạo cố ngăn. Port giữ 1:1 và **báo cờ** khi phát hiện trùng kỳ.
        // 🔴 2. **Ô ĐỂ TRỐNG mang HAI nghĩa tuỳ THAO TÁC**:
        //    · TẠO: chỉ gán khi khác rỗng (`14` ô) ⇒ để trống thành **NULL**.
        //    · SỬA: `if (IsEmpty(x)) x = TConst.Flag.Inactive` với `Inactive = "0"` (`26` ô)
        //           ⇒ để trống thành **SỐ 0**.
        //    ⇒ Cùng một ô trên cùng một form: tạo xong để trống thì cột NULL, sửa xong để trống thì cột 0.
        //      Báo cáo tổng hợp phân biệt NULL với 0 sẽ ra hai kết quả khác nhau tuỳ người dùng bấm gì.
        // ⚠️ `alColumnEffective` của SỬA **có liệt kê cột** (khác lệnh TẠO dùng `SaveData` hai tham số).
        // ===== 🔴 #405 SỐ KPI **THỰC TẾ** (`RptKPIGetReal`) — và một BẤT ĐỒNG MÃ HOÁ nguy hiểm =====
        // TRACE (theo lệ #400, đọc thân từng tầng): form `FrmReportCreate_KPI` → `DBSerReportKPI.RptKPIGetReal`
        //   → WS `RptKPIGetReal` → biz **`RptKPIGetReal_New20160602`** (`CampaignMarketing/BizCarSv.ZTemp.cs:2438`).
        //   ⚠️ Có bản `RptKPIGetReal` **không hậu tố** ở `Service.Report.cs:4758` — **KHÔNG phải bản LIVE**;
        //     đọc nhầm bản đó là chuyện suýt xảy ra ở chính lượt này.
        //
        // 🔴 **CÙNG MỘT CỘT, HAI BẢNG MÃ KHÁC NHAU** trong cùng cây nguồn:
        //   · Bản LIVE (2016) đếm nhân sự bằng **SỐ**: `IsEngineer=1` (cố vấn DV) · `=2` (KTV) · `=3` (KTV đồng sơn)
        //     · `=4` (nhân viên khác); và khoang bằng `CavityType=1/2/3`.
        //   · Các hàm mới hơn (ví dụ `Report_KPIGet_Real_WH_New20221101`, 2022) so cùng cột đó với **CHUỖI**:
        //     `'CVDV'` · `'KTVD'` · `'KTVS'` · `'BDN'` · `'SCC'` · `'KHAC'` · `'NVPT'` (đo được: 20 chỗ dùng số, 45 chỗ dùng chuỗi).
        //   ⇒ Nếu dữ liệu hiện dùng mã CHỮ thì **bốn chỉ tiêu nhân sự của màn KPI luôn bằng 0** — đúng kiểu
        //     'số 0 câm': báo cáo vẫn chạy, vẫn ra kết quả, chỉ là sai.
        // 📌 MiniHTC lưu mã CHỮ (`ServiceEngineer.EngineerType`, `Cavity.CavityType`) ⇒ endpoint đếm theo mã chữ
        //   và trả kèm **phân bố mã thực có** để người dùng tự đối chiếu, thay vì im lặng trả 0.
        // ===== 🔴 #411 GUARD "ĐỦ 12 THÁNG" TRƯỚC KHI KẾT XUẤT — kiểm tra bằng **VỊ TRÍ DÒNG** =====
        // Nguồn: `FrmReportDisplay_KPI.exportToExcelByXML` (`:331`). Trước khi ghi file, form bắt buộc
        //   **mọi tháng từ 1 đến tháng hiện tại** của năm đang xem phải có báo cáo KPI đã lưu.
        //
        // 🔴 Cách kiểm tra **KHÔNG tra theo tháng, mà tra theo CHỈ SỐ DÒNG**:
        //     `if (iMonth != Convert.ToInt16(dt.Rows[iMonth - 1][RptMonth])) { cảnh báo; return; }`
        //   Tức nó **giả định dòng thứ i-1 chính là tháng i**. Điều đó chỉ đúng nhờ `order by t.RptYear,`
        //   `CAST(t.RptMonth AS INT)` ở biz (#410) — một **phụ thuộc ngầm giữa hai tầng**: đổi ORDER BY của
        //   truy vấn là guard này sai ngay, mà không ai sửa dòng nào ở form.
        //   ⚠️ Truy vấn lọc theo NĂM lấy từ ô `txtNam`. Ô đó **để trống** thì không có mệnh đề năm ⇒ dòng của
        //     **nhiều năm** trộn vào nhau, `Rows[0]` là tháng 1 của năm CŨ NHẤT ⇒ guard so nhầm năm mà vẫn
        //     có thể **PASS**. Kết xuất ra file với dữ liệu năm khác.
        //
        // ⚠️ `catch { cảnh báo "tháng N chưa lưu"; return; }` **nuốt MỌI ngoại lệ**, không riêng thiếu dòng.
        //   Lỗi ép kiểu (tháng chứa chữ) cũng bị báo thành *"tháng N chưa được lưu"* ⇒ **chẩn đoán sai**,
        //   người dùng đi tạo lại báo cáo đã có sẵn.
        // ⚠️ Mốc trên là `iMonth < GetServerDateTime().Month + 1` ⇒ tháng 1..tháng HIỆN TẠI **theo giờ SERVER**,
        //   không theo năm đang xem: xem năm cũ vào tháng 3 thì chỉ đòi 3 tháng, xem vào tháng 12 thì đòi 12.
        // ⚠️ Mẫu file cứng ở `C://DMSTemp//Tmp.KPI.xml` (`File.Copy`) — không có mẫu thì ném lỗi. Không port được.
        app.MapGet("/api/reportkpis/export-check", async (AppDbContext db, ITenantContext t,
            string? dealer, string? year, int? upToMonth) =>
        {
            if (string.IsNullOrWhiteSpace(dealer))
                return Results.BadRequest(new { error = "Thiếu mã đại lý." });

            var y = (year ?? "").Trim();
            var rows = await db.ReportKpis
                .Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer!.Trim().ToUpperInvariant())
                .Select(x => new { x.RptYear, x.RptMonth }).ToListAsync();
            // Ô năm để TRỐNG ⇒ nguồn KHÔNG lọc năm. Giữ 1:1 và báo cờ.
            var yearFilterMissing = y.Length == 0;
            if (!yearFilterMissing) rows = rows.Where(x => x.RptYear == y).ToList();

            // Thứ tự nguồn (#410): năm tăng, rồi tháng theo SỐ.
            var ordered = rows
                .OrderBy(x => x.RptYear)
                .ThenBy(x => int.TryParse((x.RptMonth ?? "").Trim(), out var mi) ? mi : int.MaxValue)
                .ToList();

            var last = upToMonth ?? DateTime.Now.Month;   // nguồn: tháng hiện tại theo giờ SERVER
            string? firstMissingReason = null;
            int? firstMissingMonth = null;
            for (var m = 1; m <= last; m++)
            {
                // 🔴 TRA THEO VỊ TRÍ, đúng nguồn: dòng thứ m-1 phải là tháng m.
                if (ordered.Count < m)
                {
                    firstMissingMonth = m; firstMissingReason = "thiếu dòng ở vị trí " + (m - 1); break;
                }
                if (!int.TryParse((ordered[m - 1].RptMonth ?? "").Trim(), out var got))
                {
                    firstMissingMonth = m;
                    firstMissingReason = "RptMonth không phải số ('" + ordered[m - 1].RptMonth + "') — nguồn ném "
                        + "lỗi ép kiểu rồi BÁO NHẦM thành 'tháng chưa lưu'";
                    break;
                }
                if (got != m)
                {
                    firstMissingMonth = m;
                    firstMissingReason = "vị trí " + (m - 1) + " đang là tháng " + got + ", không phải tháng " + m;
                    break;
                }
            }

            var ok = firstMissingMonth == null;
            var yearsPresent = ordered.Select(x => x.RptYear).Distinct().ToList();
            return Results.Ok(new
            {
                dealer, year = y, upToMonth = last, canExport = ok,
                firstMissingMonth, firstMissingReason,
                message = ok ? null : $"Dữ liệu báo cáo KPI của tháng {firstMissingMonth} chưa được lưu.",
                monthsFound = ordered.Select(x => x.RptMonth).ToList(),
                positionalCheckNote = "Nguồn KHÔNG tra theo tháng mà tra theo VỊ TRÍ DÒNG (Rows[i-1] phải là "
                    + "tháng i) — chỉ đúng nhờ ORDER BY của biz. Đổi ORDER BY là guard sai ngay, không ai sửa form.",
                yearFilterMissing,
                yearFilterMissingNote = yearFilterMissing
                    ? "KHÔNG truyền năm ⇒ nguồn không lọc năm ⇒ dòng NHIỀU NĂM trộn vào nhau, vị trí 0 là tháng 1 "
                      + "của năm CŨ NHẤT ⇒ guard có thể PASS nhầm và kết xuất dữ liệu năm khác."
                    : null,
                yearsPresent,
                serverMonthNote = "Mốc trên lấy theo tháng HIỆN TẠI của server, không theo năm đang xem: xem năm "
                    + "cũ vào tháng 3 thì chỉ đòi 3 tháng, xem vào tháng 12 thì đòi đủ 12.",
                templateNote = "Nguồn còn File.Copy mẫu cứng C://DMSTemp//Tmp.KPI.xml — phần dựng file XML không "
                    + "port được sang API.",
            });
        }).RequireAuthorization();


        // ===== 🔴 #432 CHỐT ĐƯỢC CÂU HỎI TREO TỪ #405: `IsEngineer` lưu **MÃ CHỮ**, không phải số =====
        // Bằng chứng nằm trong `SerEmployeeGetStatus` (`BizCarSv.Service.cs:12368`) — hàm nạp danh sách nhân sự
        // cho màn báo giá lịch hẹn (`FrmQuotationApp`, bản 2023):
        //     `LEFT JOIN [@strDBName_CommonCenter].[dbo].Mst_Staff ms ON sp.**IsEngineer = ms.StaffCode**`
        //     `SELECT … ms.StaffName TypeEngineer`
        // ⇒ `IsEngineer` **là khoá ngoại trỏ tới `Mst_Staff.StaffCode`** — một **mã loại nhân sự** ở danh mục
        //   trung tâm, và tên loại lấy từ `StaffName`. Không phải cờ số 1..4.
        // ⇒ Thêm bằng chứng từ nơi GỌI: `FrmQuotationApp` truyền thẳng chuỗi `"CVDV"` vào tham số `strIsEngineer`.
        //
        // 📌 **KẾT LUẬN cho #405/#412**: dữ liệu hiện dùng **mã chữ** ⇒ hàm KPI 2016
        //   (`RptKPIGetReal_New20160602`) so `IsEngineer = 1..4` sẽ **không khớp dòng nào** ⇒ bốn chỉ tiêu nhân sự
        //   của màn KPI **luôn bằng 0**. Đây chính là "số 0 câm" đã cảnh báo ở #405 — nay có căn cứ, không còn là
        //   giả thuyết. MiniHTC đang đếm theo mã chữ ⇒ **đúng hướng**; `mappingUnverifiedNote` vẫn giữ vì bảng ánh
        //   xạ số→chữ (1↔CVDV…) thì chưa có nguồn nào xác nhận, chỉ suy từ chú thích.
        //
        // 🔴 **VÀ MỘT LỖI SỐNG PHÁT HIỆN KÈM** (cùng gốc #427/#428 — lần thứ BA):
        //   Tầng service dựng `strIsEngineerConditionList = "=" + strIsEngineer` ⇒ `"=CVDV"`,
        //   nhưng biz đưa nó vào `SqlUtils.BuildClauseConditionList("and", "sp.IsEngineer", …, "|")` —
        //   hàm **KHÔNG đọc toán tử**, mọi token đều thành GIÁ TRỊ ⇒ SQL thành `sp.IsEngineer in (N'=CVDV')`
        //   ⇒ **không khớp gì**. Nghĩa là danh sách **cố vấn dịch vụ trên màn báo giá lịch hẹn là RỖNG**.
        //   Ba ô lọc khác cùng hàm (`EngineerID`, `EngineerNo`, `EngineerName`) đi qua `BuildClause` nên **chạy đúng**.
        //
        // 📌 **KẾT QUẢ ÂM TÍNH đã kiểm**: `strStatus` truyền **trần** `"1"` — theo lệ #410 tưởng chết câm, **nhưng**
        //   biz **không** đưa nó qua `BuildClause` mà tự viết tay `if (strStatusConditionList == "1") …` ⇒ **chạy đúng**.
        //
        // 🔴 **HAI ĐỊNH NGHĨA "ĐANG LÀM VIỆC" KHÁC NHAU trong cùng hệ**:
        //   · `SerEmployeeGetStatus` (trạng thái "1"): `StartWorkDate is null **or** = ''` **VẪN TÍNH LÀ ĐANG LÀM**;
        //   · `RptKPIGetReal_New20160602` (#412): đòi `substring(StartWorkDate,1,7) <= kỳ` ⇒ ngày trống **BỊ LOẠI**.
        //   ⇒ Nhân sự chưa khai ngày vào làm **có mặt ở màn báo giá nhưng biến mất khỏi KPI**. Cùng một người,
        //     hai màn trả lời khác nhau câu hỏi "đang làm việc?".
        // #5822 BỔ SUNG BA Ô LỌC CÒN THIẾU của `FrmEmployeeSearch` (`Views/Admin/FrmEmployeeSearch.cs:261`,
        //   `SerEmployeeGetStatus(groupRepair, engineerNo, engineerName, …)`) — route này trước chỉ phục vụ đúng
        //   bộ tham số của `FrmQuotationApp` (engineerType/status/dealer); CÙNG một hàm biz, khác màn gọi, khác
        //   tập tham số dùng tới — không phải route mới, chỉ thêm filter còn thiếu (đúng luật "route có nhưng
        //   thiếu filter không phải CHUA_CO").
        app.MapGet("/api/serviceengineers/by-type", async (AppDbContext db, ITenantContext t,
            string? engineerType, string? status, string? dealer,
            string? groupRepair, string? engineerNo, string? engineerName) =>
        {
            var all = await db.ServiceEngineers.Where(e => e.OrgId == t.OrgId
                    && (dealer == null || e.DealerCode == dealer)).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(groupRepair) && long.TryParse(groupRepair.Trim(), out var groupRid))
                all = all.Where(e => e.GroupRID == groupRid).ToList();
            if (!string.IsNullOrWhiteSpace(engineerNo))
                all = all.Where(e => e.EngineerNo.Contains(engineerNo.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(engineerName))
                all = all.Where(e => e.EngineerName.Contains(engineerName.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

            // Lọc theo MÃ LOẠI NHÂN SỰ (mã chữ, khoá ngoại tới Mst_Staff.StaffCode).
            var typeQ = (engineerType ?? "").Trim();
            var byType = typeQ.Length == 0 ? all
                : all.Where(e => string.Equals(e.IsEngineer, typeQ, StringComparison.OrdinalIgnoreCase)).ToList();

            // Trạng thái làm việc — nguồn tự viết tay SQL, KHÔNG qua BuildClause.
            var now = DateTime.Now;
            bool Working(ServiceEngineer e)
                => e.StartWorkDate == null                                   // 🔴 ngày trống = ĐANG LÀM (theo màn này)
                || (e.StartWorkDate <= now && e.FinishWorkDate == null)
                || (e.StartWorkDate <= now && e.FinishWorkDate >= now);

            var rows = status switch
            {
                "1" => byType.Where(Working).ToList(),
                "2" => byType.Where(e => !Working(e)).ToList(),
                _ => byType,
            };

            var noStartDate = byType.Count(e => e.StartWorkDate == null);
            var typeDistribution = all.GroupBy(e => e.IsEngineer ?? "(null)")
                .Select(g => new { code = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                rows = rows.Select(e => new
                {
                    e.EngineerNo, e.EngineerName, e.IsEngineer, e.GroupRID, e.DealerCode,
                    e.IsActive, e.StartWorkDate, e.FinishWorkDate,
                }),
                typeDistribution,
                isEngineerIsCodeNote = "CHỐT #405: IsEngineer là KHOÁ NGOẠI tới Mst_Staff.StaffCode (mã CHỮ), "
                    + "bằng chứng: LEFT JOIN Mst_Staff ms ON sp.IsEngineer = ms.StaffCode, và màn FrmQuotationApp "
                    + "truyền thẳng chuỗi \"CVDV\". ⇒ Hàm KPI 2016 so IsEngineer = 1..4 KHÔNG khớp dòng nào ⇒ bốn "
                    + "chỉ tiêu nhân sự của màn KPI luôn bằng 0.",
                sourceTypeFilterBroken = true,
                sourceTypeFilterNote = "Trong NGUỒN, bộ lọc loại nhân sự HỎNG: service dựng \"=CVDV\" rồi đưa vào "
                    + "BuildClauseConditionList (hàm KHÔNG đọc toán tử) ⇒ SQL thành sp.IsEngineer in (N'=CVDV') "
                    + "⇒ không khớp gì ⇒ danh sách cố vấn dịch vụ trên màn báo giá lịch hẹn là RỖNG. Ba ô lọc khác "
                    + "cùng hàm đi qua BuildClause nên chạy đúng. Đây là lần thứ BA của cùng một gốc (#427/#428).",
                statusFilterOkNote = "KẾT QUẢ ÂM TÍNH: strStatus truyền trần \"1\" — tưởng chết câm theo lệ #410, "
                    + "nhưng biz KHÔNG dùng BuildClause mà tự viết tay if (strStatusConditionList == \"1\") ⇒ chạy đúng.",
                noStartDate,
                workingDefinitionConflictNote = "HAI định nghĩa 'đang làm việc' khác nhau: màn này coi "
                    + "StartWorkDate rỗng LÀ ĐANG LÀM; còn RptKPIGetReal (#412) đòi StartWorkDate <= kỳ nên ngày "
                    + "trống BỊ LOẠI ⇒ nhân sự chưa khai ngày vào làm có mặt ở màn báo giá nhưng biến mất khỏi KPI.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/reportkpis/real", async (AppDbContext db, ITenantContext t,
            string? dealer, string? year, string? month) =>
        {
            if (string.IsNullOrWhiteSpace(dealer))
                return Results.BadRequest(new { error = "Thiếu mã đại lý." });

            // ===== 🔴 #412 ĐÍNH CHÍNH #405: nhân sự phải đếm **TẠI THỜI ĐIỂM CỦA KỲ**, không phải hiện tại =====
            // Đọc lại thân `RptKPIGetReal_New20160602` (`ZTemp.cs:2438`) cho phần tôi bỏ sót ở #405:
            //   `or ((substring(e.StartWorkDate,1,7) <= '@RptMonth' and e.FinishWorkDate is null))`
            //   `or ((substring(e.StartWorkDate,1,7) <= '@RptMonth' and substring(e.FinishWorkDate,1,7) >= '@RptMonth'))`
            //   và y hệt cho khoang với `StartUseDate`/`FinishUseDate`.
            // ⇒ Đây là **ảnh chụp NHÂN SỰ CỦA THÁNG ĐÓ**: người vào sau kỳ **không** được tính, người đã nghỉ
            //   trước kỳ **không** được tính, người còn làm (`FinishWorkDate is null`) thì tính.
            // 🔴 Bản #405 đếm **toàn bộ nhân sự hiện tại** ⇒ mở lại báo cáo KPI của một kỳ CŨ sẽ ra **số của hôm
            //   nay**, không phải số của kỳ đó. Báo cáo quá khứ **tự đổi giá trị theo thời gian** — sai câm.
            // ⚠️ Nguồn so bằng `substring(...,1,7)` ⇒ **so CHUỖI `yyyy-MM`**, giữ nguyên cách so đó.
            // ⚠️ Nguồn đệm số 0 cho tháng một chữ số bằng `TConst.Flag.Inactive` — một hằng tên là **"Inactive"**
            //   dùng làm **ký tự số 0**. Tên hằng nói một đằng, công dụng một nẻo.
            // ⚠️ `strRptYear.Substring(2, 2)` ⇒ năm dưới 4 ký tự là **ném lỗi**; và mã kỳ ghép lại (`"2609"`)
            //   được dùng để lọc `t.rono like '%-@RptYearMonth%'` — tức **lọc kỳ bằng cách bóc chuỗi SỐ RO**,
            //   không phải bằng cột ngày. Đổi quy tắc đánh số RO là hỏng toàn bộ báo cáo này.
            var mm = (month ?? "").Trim();
            if (mm.Length == 1) mm = "0" + mm;              // đúng nguồn: đệm 0 cho tháng một chữ số
            var yy = (year ?? "").Trim();
            var periodKey = yy.Length == 4 && mm.Length == 2 ? yy + "-" + mm : null;   // "yyyy-MM"
            var yearTooShort = yy.Length > 0 && yy.Length < 4;
            var roYearMonth = yy.Length >= 4 && mm.Length == 2 ? yy.Substring(2, 2) + mm : null;

            // Cửa sổ hiệu lực: bắt đầu <= kỳ, VÀ (chưa kết thúc HOẶC kết thúc >= kỳ). So CHUỖI yyyy-MM.
            bool InPeriod(string? start, string? finish)
            {
                if (periodKey == null) return true;                       // không đủ kỳ ⇒ không lọc (đúng nguồn)
                var s = (start ?? "");
                if (s.Length < 7 || string.CompareOrdinal(s.Substring(0, 7), periodKey) > 0) return false;
                var f = (finish ?? "");
                if (f.Length < 7) return true;                            // FinishDate is null ⇒ còn hiệu lực
                return string.CompareOrdinal(f.Substring(0, 7), periodKey) >= 0;
            }

            var engineersAll = await db.ServiceEngineers
                .Where(e => e.OrgId == t.OrgId && e.DealerCode == dealer)
                .Select(e => new { e.IsEngineer, e.StartWorkDate, e.FinishWorkDate }).ToListAsync();
            var cavitiesAll = await db.Cavities
                .Where(c => c.OrgId == t.OrgId && c.DealerCode == dealer)
                .Select(c => new { c.CavityType, c.StartUseDate, c.FinishUseDate }).ToListAsync();

            var engineers = engineersAll.Where(e => InPeriod(
                    e.StartWorkDate?.ToString("yyyy-MM"), e.FinishWorkDate?.ToString("yyyy-MM")))
                .Select(e => new { e.IsEngineer }).ToList();
            var cavities = cavitiesAll.Where(c => InPeriod(c.StartUseDate, c.FinishUseDate))
                .Select(c => new { c.CavityType }).ToList();
            var engineersExcludedByPeriod = engineersAll.Count - engineers.Count;
            var cavitiesExcludedByPeriod = cavitiesAll.Count - cavities.Count;

            int NE(params string[] codes) => engineers.Count(e => e.IsEngineer != null && codes.Contains(e.IsEngineer));
            int NC(params string[] codes) => cavities.Count(c => c.CavityType != null && codes.Contains(c.CavityType));

            // ===== 🔴 #5876 §12 PHẦN CÒN THIẾU CỦA CHÍNH `RptKPIGetReal_New20160602` (ZTemp.cs:2438-2933):
            // #412/#405 chỉ port 7 chỉ tiêu nhân sự/khoang ở trên — hàm nguồn còn 19 chỉ tiêu SỐ LƯỢT/DOANH THU/GIỜ
            // CÔNG tính TRỰC TIẾP từ `Ser_RO`+`Ser_ROPartItems`+`Ser_ROServiceItems`+`Ser_Inv_StockOut(Detail)`,
            // lọc theo `t.rono like '%-@RptYearMonth%'` (giống `roYearMonth` đã có ở trên, TÁI DÙNG đúng biến).
            // Nguồn JOIN `ser_mst_part` chỉ để lấy `PartCode` — MiniHTC lưu PartCode thẳng trên dòng, không cần JOIN.
            List<RepairOrder> roRows = new();
            if (roYearMonth != null)
            {
                roRows = await db.RepairOrders.Where(r => r.OrgId == t.OrgId && r.DealerCode == dealer
                        && (r.Status == "FNS" || r.Status == "PAID") && r.RONo.Contains("-" + roYearMonth))
                    .AsNoTracking().ToListAsync();
            }
            var roIds = roRows.Select(r => r.Id).ToHashSet();
            var roById = roRows.ToDictionary(r => r.Id);
            var partLines = roIds.Count == 0 ? new List<RoPartItem>()
                : await db.RoPartItems.Where(p => p.OrgId == t.OrgId && roIds.Contains(p.RoId)).AsNoTracking().ToListAsync();
            var serviceLines = roIds.Count == 0 ? new List<RoServiceItem>()
                : await db.RoServiceItems.Where(s => s.OrgId == t.OrgId && roIds.Contains(s.RoId)).AsNoTracking().ToListAsync();

            // #tblCountService nguồn: UNION ALL (dòng phụ tùng, dòng công) rồi DISTINCT theo (roId, ExpenseType)
            // — ROType/IsReRepair lấy từ HEADER của chính roId đó nên không cần đưa vào khoá distinct riêng.
            var countServicePairs = partLines.Select(p => (RoId: p.RoId, ExpenseType: p.ExpenseType ?? ""))
                .Concat(serviceLines.Select(s => (RoId: s.RoId, ExpenseType: s.ExpenseType ?? "")))
                .Distinct()
                .Select(x => (x.RoId, x.ExpenseType, ROType: roById[x.RoId].ROType, IsReRepair: roById[x.RoId].IsReRepair))
                .ToList();
            int CS(string roType, bool? isReRepair, params string[] expenseTypes) => countServicePairs.Count(x =>
                x.ROType == roType && expenseTypes.Contains(x.ExpenseType)
                && (isReRepair == null || (isReRepair == true) == (x.IsReRepair == "1")));

            decimal PartAmt(IEnumerable<RoPartItem> src) => src.Sum(p => p.Factor * p.NeedQty * p.UnitPrice * (1 + p.Vat / 100m));
            decimal SvcAmt(IEnumerable<RoServiceItem> src) => src.Sum(s => s.Factor * s.Price * (1 + s.Vat / 100m));
            IEnumerable<RoPartItem> PartsWhere(string roType, params string[] expenseTypes) =>
                partLines.Where(p => roById.TryGetValue(p.RoId, out var ro) && ro.ROType == roType
                    && expenseTypes.Contains(p.ExpenseType ?? ""));
            IEnumerable<RoServiceItem> SvcWhere(string roType, params string[] expenseTypes) =>
                serviceLines.Where(s => roById.TryGetValue(s.RoId, out var ro) && ro.ROType == roType
                    && (expenseTypes.Length == 0 || expenseTypes.Contains(s.ExpenseType ?? "")));

            // Danh mục mã dầu nhớt Shell (nguồn: literal 10 mã trong SQL, KHÔNG phải danh mục tra bảng).
            var oilPartCodes = new[] { "D001", "D002", "D003", "D004", "D005", "D006", "D007", "D008", "0510000441", "0520000611" };
            var repairPartCodes = new[] { "D001", "D002", "D003", "D004", "D005", "D006", "D007", "D008" };

            var stockOutIds = (await db.ServiceStockOuts.Where(o => o.OrgId == t.OrgId && o.DealerCode == dealer
                    && o.StockOutType == "2" && o.Status == "Confirmed"
                    && roYearMonth != null && o.StockOutNo.Contains("-" + roYearMonth))
                .Select(o => o.Id).ToListAsync()).ToHashSet();
            var stockOutLines = stockOutIds.Count == 0 ? new List<ServiceStockOutLine>()
                : await db.ServiceStockOutLines.Where(l => l.OrgId == t.OrgId && stockOutIds.Contains(l.ServiceStockOutId)).AsNoTracking().ToListAsync();
            decimal StockOutAmt(IEnumerable<string> codes) => stockOutLines.Where(l => codes.Contains(l.PartCode))
                .Sum(l => l.Quantity * l.Price * (1 + l.Vat / 100m));

            // Doanh thu phụ tùng sửa chữa/dầu nhớt RO: nguồn KHÔNG lọc theo ROType (JOIN thẳng #tblserRO, không
            // thêm điều kiện ro.ROType) — áp dụng cho MỌI RO trong kỳ, cả GJ lẫn BP.
            decimal PartAmtAnyRoType(IEnumerable<string> codes, bool exclude) =>
                partLines.Where(p => roById.ContainsKey(p.RoId) && (exclude ? !codes.Contains(p.PartCode) : codes.Contains(p.PartCode)))
                    .Sum(p => p.Factor * p.NeedQty * p.UnitPrice * (1 + p.Vat / 100m));

            return Results.Ok(new
            {
                dealer, year, month,
                // Bốn chỉ tiêu NHÂN SỰ — nguồn LIVE đếm bằng số 1..4, MiniHTC đếm bằng mã chữ tương ứng.
                advisoryNumber = NE("CVDV"),
                enginerNumber = NE("KTVD"),
                enginerBP = NE("KTVS"),
                staffOrther = NE("NVPT", "KHAC"),
                // Ba chỉ tiêu KHOANG — nguồn LIVE đếm bằng CavityType 1/2/3.
                cavityRONumber = NC("SCC"),
                cavityBPNumber = NC("BS"),
                cavityParkingNumber = NC("KD"),
                // ===== #5876 19 chỉ tiêu SỐ LƯỢT/DOANH THU/GIỜ CÔNG còn lại của RptKPIGetReal_New20160602 =====
                // GJ = sửa chữa chung (ROType='1') · BP = đồng sơn (ROType='2').
                countPaymentGJ = CS("1", null, "ROREPAIR", "ROINSURANCE"),
                countWarrantyGJ = CS("1", null, "ROWARRANTY"),
                countLocalGJ = CS("1", null, "LOCAL"),
                countRepairedGJ = CS("1", true, "LOCAL"),
                countOtherGJ = CS("1", false, "LOCAL"),
                countPaymentBP = CS("2", null, "ROREPAIR"),
                countWarrantyBP = CS("2", null, "ROWARRANTY"),
                countInsurancePaymentBP = CS("2", null, "ROINSURANCE"),
                countLocalBP = CS("2", null, "LOCAL"),
                countRepairedBP = CS("2", true, "LOCAL"),
                countOrtherBP = CS("2", false, "LOCAL"),
                amountGJPayment = PartAmt(PartsWhere("1", "ROREPAIR", "ROINSURANCE")) + SvcAmt(SvcWhere("1", "ROREPAIR", "ROINSURANCE")),
                amountGJWarranty = PartAmt(PartsWhere("1", "ROWARRANTY")) + SvcAmt(SvcWhere("1", "ROWARRANTY")),
                amountGJLocal = PartAmt(PartsWhere("1", "LOCAL")) + SvcAmt(SvcWhere("1", "LOCAL")),
                amountBPPayment = PartAmt(PartsWhere("2", "ROREPAIR")) + SvcAmt(SvcWhere("2", "ROREPAIR")),
                amountBPWarranty = PartAmt(PartsWhere("2", "ROWARRANTY")) + SvcAmt(SvcWhere("2", "ROWARRANTY")),
                amountBPLocal = PartAmt(PartsWhere("2", "LOCAL")) + SvcAmt(SvcWhere("2", "LOCAL")),
                amountBPPaymentInsurance = PartAmt(PartsWhere("2", "ROINSURANCE")) + SvcAmt(SvcWhere("2", "ROINSURANCE")),
                amountPartRO = PartAmtAnyRoType(repairPartCodes, exclude: true),
                amountPartSO = stockOutLines.Where(l => !repairPartCodes.Contains(l.PartCode))
                    .Sum(l => l.Quantity * l.Price * (1 + l.Vat / 100m)),
                amountOill = PartAmtAnyRoType(oilPartCodes, exclude: false) + StockOutAmt(oilPartCodes),
                amountServiceGJ = SvcAmt(SvcWhere("1")),
                amountServiceBP = SvcAmt(SvcWhere("2")),
                hourGJ = roRows.Where(r => r.ROType == "1").Sum(r => r.TotalActHours ?? 0m),
                hourBP = roRows.Where(r => r.ROType == "2").Sum(r => r.TotalActHours ?? 0m),
                roFilteredCount = roRows.Count,
                roNumberFilterAppliedNote = "19 chỉ tiêu SL/DT/giờ công NÀY lọc kỳ bằng RONo LIKE '%-<yyMM>%' + "
                    + "StockOutNo LIKE '%-<yyMM>%' (đúng nguồn) — KHÁC bảy chỉ tiêu nhân sự/khoang ở trên (lọc theo "
                    + "cửa sổ StartWorkDate/FinishWorkDate, không đụng RONo).",
                countDistinctByExpenseTypeNote = "Nguồn DISTINCT theo (roId, ExpenseType) rồi COUNT(*) — một RO có "
                    + "NHIỀU dòng khác ExpenseType (vd vừa ROREPAIR vừa ROWARRANTY) bị đếm vào CẢ HAI chỉ tiêu, "
                    + "không phải đếm đầu xe duy nhất. Giữ nguyên hành vi này, không tự ý thêm DISTINCT theo RO.",
                partRevenueScopeNote = "amountPartRO/amountOill KHÔNG lọc theo ROType (nguồn JOIN thẳng #tblserRO, "
                    + "không thêm ro.ROType) — tính trên MỌI RO khớp kỳ, gồm cả GJ lẫn BP.",
                oilPartCodeListNote = "Danh sách mã dầu nhớt Shell là LITERAL 10 mã trong SQL nguồn (D001-D008 + "
                    + "0510000441 + 0520000611), không phải danh mục tra bảng — giữ nguyên literal.",
                // Phân bố mã THỰC CÓ trong dữ liệu — để đối chiếu, không đoán.
                engineerTypeDistribution = engineers.GroupBy(e => e.IsEngineer ?? "(null)")
                    .Select(g => new { code = g.Key, count = g.Count() }).OrderByDescending(x => x.count),
                cavityTypeDistribution = cavities.GroupBy(c => c.CavityType ?? "(null)")
                    .Select(g => new { code = g.Key, count = g.Count() }).OrderByDescending(x => x.count),
                // #412 các cờ về CỬA SỔ HIỆU LỰC theo kỳ
                periodKey, engineersExcludedByPeriod, cavitiesExcludedByPeriod,
                periodScopeNote = periodKey == null
                    ? "KHÔNG đủ (năm 4 chữ số + tháng) ⇒ không lọc theo kỳ, đếm toàn bộ — giống nguồn khi thiếu tham số."
                    : "Chỉ đếm nhân sự/khoang CÓ HIỆU LỰC trong kỳ " + periodKey + " (bắt đầu <= kỳ, và chưa kết "
                      + "thúc hoặc kết thúc >= kỳ). Bản #405 đếm toàn bộ hiện tại ⇒ báo cáo kỳ cũ tự đổi số theo "
                      + "thời gian; nay đã sửa.",
                yearTooShort,
                yearTooShortNote = yearTooShort
                    ? "Năm dưới 4 ký tự: nguồn gọi strRptYear.Substring(2,2) ⇒ NÉM LỖI. MiniHTC không ném, chỉ báo cờ."
                    : null,
                roYearMonth,
                roNumberFilterNote = "Nguồn còn lọc kỳ bằng t.rono like '%-<yyMM>%' — BÓC CHUỖI SỐ RO chứ không "
                    + "dùng cột ngày. Đổi quy tắc đánh số RO là hỏng toàn bộ báo cáo này. MiniHTC chưa mô hình hoá "
                    + "quy tắc đánh số RO nên KHÔNG áp bộ lọc đó — ghi rõ thay vì giả vờ đủ.",
                padConstantNote = "Nguồn đệm 0 cho tháng một chữ số bằng hằng TConst.Flag.Inactive — hằng tên "
                    + "'Inactive' dùng làm KÝ TỰ SỐ 0.",
                encodingConflict = true,
                encodingNote = "Cùng cột IsEngineer/CavityType: bản LIVE (2016) so với SỐ 1..4, các hàm 2022 so với "
                    + "CHUỖI (CVDV/KTVD/KTVS/BDN/SCC/KHAC/NVPT). Đo được 20 chỗ dùng số, 45 chỗ dùng chuỗi.",
                zeroRiskNote = "Nếu dữ liệu dùng mã CHỮ thì bốn chỉ tiêu nhân sự của bản LIVE luôn bằng 0 — báo cáo "
                    + "vẫn chạy, chỉ là sai. Xem *Distribution để biết mã thực tế đang có.",
                mappingUnverifiedNote = "Ánh xạ số→chữ (1↔CVDV, 2↔KTVD, 3↔KTVS, 4↔NVPT/KHAC; khoang 1↔SCC, 2↔BS, "
                    + "3↔KD) suy từ chú thích nguồn, CHƯA đối chiếu được với dữ liệu thật — cần nghiệp vụ xác nhận.",
                liveTwinNote = "Bản LIVE là RptKPIGetReal_New20160602 (ZTemp.cs:2438); bản không hậu tố ở "
                    + "Service.Report.cs:4758 KHÔNG phải bản WS gọi.",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #1060 BÁO CÁO DASHBOARD ĐẠI LÝ THEO KHOẢNG NGÀY (`Report_KPIGet_Real_New20221101`) =====
        // KHÁC HẲN endpoint trên: nguồn LIVE `Report_KPIGet_Real_New20221101` (BizCarSv.zzzzCode.cs:2954-4688,
        // _biz gọi tại WSCarSv.asmx.cs:27137, cổng WS RIÊNG `Report_KPIGet_Real` — không phải `RptKPIGetReal`),
        // nhận `strDateFrom`/`strDateTo` (khoảng ngày trực tiếp) thay vì năm/tháng, và dùng MÃ CHỮ luôn (không có
        // bất nhất số/chữ như bản 2016). Hàm nguồn dài ~1734 dòng, trả HÀNG TRĂM cột dashboard (mục La Mã A/B) —
        // port TOÀN BỘ trong một lần là quá lớn (đã ghi ở manifest); lượt này CHỈ port ĐÚNG A.I "Nhân sự" +
        // A.II "Tổng số khoang" (đọc ZTemp.cs:3050-3069 cho cửa sổ hiệu lực nhân sự/khoang, :3621-3641 cho công
        // thức đếm) — các mục A.III trở đi CHƯA port, ghi rõ cờ để fire sau tiếp tục đúng vị trí.
        app.MapGet("/api/reportkpis/dealerdashboard", async (AppDbContext db, ITenantContext t,
            string? dealer, DateTime? dateFrom, DateTime? dateTo, string? shellCodes) =>
        {
            // #1064: `strListShellCode` của nguồn — danh sách mã phụ tùng "dầu nhớt" do client truyền, phân
            // cách bằng dấu phẩy (khớp quy ước tham số danh sách phổ biến của MiniHTC).
            var shellCodeSet = (shellCodes ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => s.ToUpperInvariant()).ToHashSet();
            if (string.IsNullOrWhiteSpace(dealer)) return Results.BadRequest(new { error = "Thiếu mã đại lý." });
            if (dateFrom is null || dateTo is null) return Results.BadRequest(new { error = "Thiếu strDateFrom/strDateTo." });

            // ===== Cửa sổ hiệu lực NHÂN SỰ/KHOANG (ZTemp.cs:3062-3068/3081-3087) — KHÁC endpoint /real ở trên:
            //   so `StartWorkDate <= @strDateFrom` (mốc ĐẦU kỳ, không phải cuối) — nghĩa là chỉ tính người/khoang
            //   ĐÃ TỒN TẠI TỪ TRƯỚC kỳ và (chưa nghỉ HOẶC nghỉ sau khi kỳ đã kết thúc `>= @strDateTo`).
            bool InWindow(DateTime? start, DateTime? finish)
            {
                if (start is null && finish is null) return true;
                if (start <= dateFrom && finish is null) return true;
                if (start <= dateFrom && finish >= dateTo) return true;
                return false;
            }
            var engineers = await db.ServiceEngineers.Where(e => e.OrgId == t.OrgId && e.DealerCode == dealer)
                .Select(e => new { e.IsEngineer, e.StartWorkDate, e.FinishWorkDate }).ToListAsync();
            var cavities = await db.Cavities.Where(c => c.OrgId == t.OrgId && c.DealerCode == dealer)
                .Select(c => new { c.CavityType, StartUseDateTime = c.StartUseDate, FinishUseDateTime = c.FinishUseDate }).ToListAsync();
            // StartUseDate/FinishUseDate của Cavity lưu dạng CHUỖI (#296) — parse best-effort, rỗng/không parse
            // được coi như null (đúng nguồn: `is null or = ''`).
            DateTime? ParseOrNull(string? s) => DateTime.TryParse(s, out var d) ? d : null;
            var engInWindow = engineers.Where(e => InWindow(e.StartWorkDate, e.FinishWorkDate)).ToList();
            var cavInWindow = cavities.Where(c => InWindow(ParseOrNull(c.StartUseDateTime), ParseOrNull(c.FinishUseDateTime))).ToList();
            int NE(params string[] codes) => engInWindow.Count(e => e.IsEngineer != null && codes.Contains(e.IsEngineer));
            int NC(params string[] codes) => cavInWindow.Count(c => c.CavityType != null && codes.Contains(c.CavityType));

            // ===== #1061 A.III Đơn giá nhân công (ZTemp.cs:3644-3661) — tra `#tbl_Mst_Param` (Mst_Param lọc theo
            // DealerCode, ZTemp.cs:3090-3100), mỗi ParamCode một dòng, KHÔNG group theo gì khác.
            var paramMap = await db.MstParams.Where(p => p.OrgId == t.OrgId && p.DealerCode == dealer)
                .ToDictionaryAsync(p => p.ParamCode, p => p.ParamValue);
            double ParamF(string code) => paramMap.TryGetValue(code, out var v) && double.TryParse(v, out var d) ? d : 0;
            var unitPriceBDN = ParamF("UnitPriceBDN"); var unitPriceSCC = ParamF("UnitPriceSCC");
            var unitPriceSCD = ParamF("UnitPriceSCD"); var unitPriceSCS = ParamF("UnitPriceSCS");
            // ===== #1061 A.V Tỷ lệ lợi nhuận gộp (ZTemp.cs:3732-3737) — cùng cơ chế tra Mst_Param.
            var serProfitRate = ParamF("SerProfitRate"); var partProfitRate = ParamF("PartProfitRate");

            // ===== #1062 B.I Tổng số lượt xe dịch vụ (ZTemp.cs:3102-3114/3740-3779) — #tbl_Ser_RO lọc
            // ActualDeliveryDate trong khoảng + Status='FNS'; #tbl_Ser_ROServiceItems join theo ROID lấy ROTYpe/
            // ExpenseType. Đếm PHÂN BIỆT theo RO (khớp nguồn: `q.ROID in (select t.ROID from ...)`, không đếm dòng).
            var rosInPeriod = await db.RepairOrders.Where(r => r.OrgId == t.OrgId && r.DealerCode == dealer
                    && r.Status == "Finished" && r.ActualDeliveryDate >= dateFrom && r.ActualDeliveryDate <= dateTo)
                .Select(r => new { r.Id, r.ActualDeliveryDate, r.StartDate, r.FinishedDate }).ToListAsync();
            var roIdsInPeriod = rosInPeriod.Select(r => r.Id).ToList();
            var roServiceRows = await db.RoServiceItems.Where(s => s.OrgId == t.OrgId && roIdsInPeriod.Contains(s.RoId))
                .Select(s => new { s.RoId, s.ROType, s.ExpenseType, s.Factor, s.Price, s.Vat }).ToListAsync();
            int CountRO(string roType, string? expenseType = null) => roServiceRows
                .Where(s => s.ROType == roType && (expenseType == null || s.ExpenseType == expenseType))
                .Select(s => s.RoId).Distinct().Count();
            // ===== #1063 B.II Tổng doanh thu tiền công dịch vụ (ZTemp.cs:3192-3431 khối SUM, :3783-3827 tổng hợp)
            // — SUM(isnull(Factor,0)*isnull(Price,0)*(1+VAT*0.01)) theo TỪNG dòng (không distinct theo RO, khác B.I).
            decimal ServiceAmount(string roType, string? expenseType = null) => roServiceRows
                .Where(s => s.ROType == roType && (expenseType == null || s.ExpenseType == expenseType))
                .Sum(s => s.Factor * s.Price * (1 + s.Vat / 100m));

            // ===== #1064 B.III Tổng doanh thu phụ tùng, dầu nhớt (phần 1: PART_* — ZTemp.cs:3433-3506, dòng
            // sửa chữa) — KHÁC B.II: nhóm THEO ExpenseType (không theo ROType), và LOẠI mã "dầu nhớt"
            // (`smp.PartCode Not in @strListShellCode`) khỏi 4 nhóm ROREPAIR/ROWARRANTY/ROINSURANCE/LOCAL —
            // PART_SHELL cộng RIÊNG cho đúng những mã CÓ trong danh sách đó (`in @strListShellCode`).
            var roPartRows = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && roIdsInPeriod.Contains(p.RoId))
                .Select(p => new { p.PartCode, p.ExpenseType, p.NeedQty, p.Factor, p.UnitPrice, p.Vat, p.FlagAccessory }).ToListAsync();
            decimal PartAmount(string? expenseType, bool shell) => roPartRows
                .Where(p => (expenseType == null || p.ExpenseType == expenseType)
                    && (shell == shellCodeSet.Contains((p.PartCode ?? "").ToUpperInvariant())))
                .Sum(p => p.Factor * p.NeedQty * p.UnitPrice * (1 + p.Vat / 100m));
            var partRoRepair = PartAmount("ROREPAIR", false); var partRoWarranty = PartAmount("ROWARRANTY", false);
            var partRoInsurance = PartAmount("ROINSURANCE", false); var partLocal = PartAmount("LOCAL", false);
            var partShell = PartAmount(null, true);
            // ===== #1067 B.III phần 2a "Doanh thu phụ kiện" (ZTemp.cs:3168-3190, `#tbl_Ser_ROPartItemsIsAccessory*`)
            // — LỌC `FlagAccessory='1'` (KHÁC PART_* dùng `FlagAccessory` mặc định — không lọc gì).
            // ⚠️ HẰNG≠GIÁ TRỊ: công thức KHÔNG nhân `Factor` (nguồn nguyên văn `Price*Quantity*(1+VAT*0.01)`,
            // khác 5 công thức PART_* ở trên đều CÓ `Factor`) — port ĐÚNG dòng active, không tổng quát hoá.
            var accessoryAmountAfterVAT = roPartRows.Where(p => p.FlagAccessory == "1")
                .Sum(p => p.NeedQty * p.UnitPrice * (1 + p.Vat / 100m));

            // ===== #1068 B.III phần 2b-i "Doanh thu phụ kiện BÁN RA NGOÀI" (ZTemp.cs:3509-3557, `AccessoryAmountOut`)
            // — nguồn: `Ser_Inv_StockOut` (Status='3'≈Confirmed, StockOutType='2') INNER JOIN
            // `Ser_Inv_StockOutOrderStockOut` (bắt buộc phiếu xuất PHẢI sinh từ MỘT LỆNH XUẤT, không tính phiếu lẻ)
            // rồi lọc theo `Ser_MST_PartType.TypeName = N'Phụ kiện'` (so khớp TÊN danh mục, không theo mã).
            // ⚠️ Công thức KHÔNG nhân Factor (giống #1067): `Quantity*Price*(1+VAT*0.01)`.
            var stockOutOrderIds = (await db.SerStockOutOrderStockOuts.Where(j => j.OrgId == t.OrgId)
                .Select(j => j.StockOutId).ToListAsync()).ToHashSet();
            var confirmedStockOutIds = await db.ServiceStockOuts.Where(o => o.OrgId == t.OrgId && o.DealerCode == dealer
                    && o.Status == "Confirmed" && o.StockOutType == "2"
                    && o.StockOutDate >= dateFrom && o.StockOutDate <= dateTo && stockOutOrderIds.Contains(o.Id))
                .Select(o => o.Id).ToListAsync();
            var accessoryPartTypeIds = (await db.SerPartTypes.Where(pt => pt.OrgId == t.OrgId && pt.TypeName == "Phụ kiện")
                .Select(pt => pt.Id.ToString()).ToListAsync()).ToHashSet();
            var accessoryPartCodes = (await db.ServiceParts.Where(p => p.OrgId == t.OrgId
                    && p.PartTypeID != null && accessoryPartTypeIds.Contains(p.PartTypeID!.Value.ToString()))
                .Select(p => p.PartCode).ToListAsync()).ToHashSet();
            var accessoryAmountOut = await db.ServiceStockOutLines.Where(l => l.OrgId == t.OrgId
                    && confirmedStockOutIds.Contains(l.ServiceStockOutId) && accessoryPartCodes.Contains(l.PartCode))
                .SumAsync(l => l.Quantity * l.Price * (1 + l.Vat / 100m));

            // ===== #1069 B.III phần 2b-ii "PartAmountOut"/"ShellAmountOut" (ZTemp.cs:3559-3615) — nguồn INNER JOIN
            // `Ser_ROPartItems f on t.ROID=f.ROID and t.PartID=f.PartID where f.FlagAccessory='0'`: dòng xuất kho
            // CHỈ tính khi khớp ĐÚNG (RO, PartCode) với một dòng phụ tùng KHÔNG PHẢI phụ kiện của RO đó — dòng
            // không khớp bị LOẠI HẲN (INNER JOIN, không phải LEFT). Chuỗi liên kết: StockOut → (junction) →
            // StockOutOrder.RONo → RepairOrder.Id → RoPartItems(RoId, PartCode, FlagAccessory).
            var stockOutToOrderId = await db.SerStockOutOrderStockOuts.Where(j => j.OrgId == t.OrgId
                    && confirmedStockOutIds.Contains(j.StockOutId))
                .ToDictionaryAsync(j => j.StockOutId, j => j.StockOutOrderId);
            var orderIdToRONo = await db.SerStockOutOrders.Where(o => o.OrgId == t.OrgId
                    && stockOutToOrderId.Values.Contains(o.Id) && o.RONo != null)
                .ToDictionaryAsync(o => o.Id, o => o.RONo!);
            var roNoToId = await db.RepairOrders.Where(r => r.OrgId == t.OrgId && orderIdToRONo.Values.Contains(r.RONo))
                .ToDictionaryAsync(r => r.RONo, r => r.Id);
            var roAccessoryFlags = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && roNoToId.Values.Contains(p.RoId))
                .Select(p => new { p.RoId, p.PartCode, p.FlagAccessory }).ToListAsync();
            var noAccessoryPairs = roAccessoryFlags.Where(p => p.FlagAccessory == "0")
                .Select(p => (p.RoId, PartCode: (p.PartCode ?? "").ToUpperInvariant())).ToHashSet();
            var stockOutLinesForNoAccessory = await db.ServiceStockOutLines.Where(l => l.OrgId == t.OrgId
                    && confirmedStockOutIds.Contains(l.ServiceStockOutId))
                .Select(l => new { l.ServiceStockOutId, l.PartCode, l.Quantity, l.Price, l.Vat }).ToListAsync();
            decimal PartOutAmount(bool shell) => stockOutLinesForNoAccessory.Where(l =>
            {
                if (!stockOutToOrderId.TryGetValue(l.ServiceStockOutId, out var orderId)) return false;
                if (!orderIdToRONo.TryGetValue(orderId, out var roNo)) return false;
                if (!roNoToId.TryGetValue(roNo, out var roId)) return false;
                if (!noAccessoryPairs.Contains((roId, (l.PartCode ?? "").ToUpperInvariant()))) return false;
                return shell == shellCodeSet.Contains((l.PartCode ?? "").ToUpperInvariant());
            }).Sum(l => l.Quantity * l.Price * (1 + l.Vat / 100m));
            var partAmountOut = PartOutAmount(false);
            var shellAmountOut = PartOutAmount(true);

            // ===== #1065 A.IV Số giờ làm việc của KTV (ZTemp.cs:3663-3727) — dùng lại `ServiceAmount`/`unitPrice*`
            // đã có từ #1061/#1063 (đúng đề xuất lesson #460: mở rộng, không tính lại).
            // 1. Tổng số ngày làm việc = số NGÀY (theo lịch) riêng biệt có RO giao xe trong kỳ.
            var workDayQty = rosInPeriod.Where(r => r.ActualDeliveryDate.HasValue)
                .Select(r => r.ActualDeliveryDate!.Value.Date).Distinct().Count();
            // 2. Tổng số giờ công hành chính = (KTVD+KTVS+NVPT+KHAC) * WorkDayQty * 8.
            var workHourQty = (NE("KTVD") + NE("KTVS") + NE("NVPT") + NE("KHAC")) * workDayQty * 8;
            // 3. Tổng số giờ công có tính phí = SUM 4 nhóm, mỗi nhóm Round(Round(ServiceAmountNhóm,0)/ĐơnGiá, 1),
            //    0 nếu đơn giá = 0 (tránh chia 0, đúng nguồn `case when ... = 0 then 0`).
            decimal WorkHour(decimal serviceAmountGroup, double unitPrice) =>
                unitPrice == 0 ? 0 : Math.Round(Math.Round(serviceAmountGroup) / (decimal)unitPrice, 1);
            var serviceAmountBDDTotal = ServiceAmount("BDD");
            var serviceAmountSCCTotal = ServiceAmount("SCC");
            var serviceAmountSCDTotal = ServiceAmount("SCD");
            var serviceAmountSCSTotal = ServiceAmount("SCS");
            var workHourBDNQty = WorkHour(serviceAmountBDDTotal, unitPriceBDN);
            var workHourSCCQty = WorkHour(serviceAmountSCCTotal, unitPriceSCC);
            var workHourSCDQty = WorkHour(serviceAmountSCDTotal, unitPriceSCD);
            var workHourSCSQty = WorkHour(serviceAmountSCSTotal, unitPriceSCS);
            var workHourFeeQty = workHourBDNQty + workHourSCCQty + workHourSCDQty + workHourSCSQty;
            // 4. Tổng số giờ công lao động thực tế = Round(SUM(DATEDIFF(MINUTE,StartDate,FinishedDate))/60, 1).
            var workMinuteROQty = rosInPeriod.Where(r => r.StartDate.HasValue && r.FinishedDate.HasValue)
                .Sum(r => (decimal)(r.FinishedDate!.Value - r.StartDate!.Value).TotalMinutes);
            var workHourActualQty = Math.Round(workMinuteROQty / 60m, 1);

            // ===== A.I/A.II/B.I biến dùng chung cho CẢ B.IV lẫn khối trả về (tính MỘT LẦN, đúng lesson #460).
            var employeeNumber = engInWindow.Count;
            var advisoryNumber = NE("CVDV"); var serviceTechnicianQty = NE("BDN"); var enginerNumber = NE("SCC");
            var enginerBP = NE("KTVD"); var paintingTechnicianQty = NE("KTVS"); var sparePartsStaff = NE("NVPT"); var staffOrther = NE("KHAC");
            var cavityNumber = cavInWindow.Count;
            var cavityMaintainNumber = NC("BDN"); var cavityRONumber = NC("SCC"); var cavityOtherNumber = NC("KHAC");
            var cavityCopperNumber = NC("KD"); var cavityBPNumber = NC("KS"); var cabinetPaintNumber = NC("BS"); var cavityParkingNumber = NC("KTN");
            var countCarService = roIdsInPeriod.Count;
            var countBDD = CountRO("BDD"); var countBDDRoRepair = CountRO("BDD", "ROREPAIR"); var countBDDLocal = CountRO("BDD", "LOCAL");
            var countSCC = CountRO("SCC"); var countSCCRoRepair = CountRO("SCC", "ROREPAIR"); var countSCCRoWarranty = CountRO("SCC", "ROWARRANTY");
            var countSCCRoInsurance = CountRO("SCC", "ROINSURANCE"); var countSCCLocal = CountRO("SCC", "LOCAL");
            var countSCD = CountRO("SCD"); var countSCDRoRepair = CountRO("SCD", "ROREPAIR"); var countSCDRoWarranty = CountRO("SCD", "ROWARRANTY");
            var countSCDRoInsurance = CountRO("SCD", "ROINSURANCE"); var countSCDLocal = CountRO("SCD", "LOCAL");
            var countSCS = CountRO("SCS"); var countSCSRoRepair = CountRO("SCS", "ROREPAIR"); var countSCSRoWarranty = CountRO("SCS", "ROWARRANTY");
            var countSCSRoInsurance = CountRO("SCS", "ROINSURANCE"); var countSCSLocal = CountRO("SCS", "LOCAL");
            var countPDI = CountRO("PDI"); var countPDIRoRepair = CountRO("PDI", "ROREPAIR"); var countPDILocal = CountRO("PDI", "LOCAL");
            var countSPK = CountRO("SPK"); var countSPKRoRepair = CountRO("SPK", "ROREPAIR"); var countSPKLocal = CountRO("SPK", "LOCAL");
            var serviceAmountTotal = Math.Round(serviceAmountBDDTotal + serviceAmountSCCTotal + serviceAmountSCDTotal
                + serviceAmountSCSTotal + ServiceAmount("PDI") + ServiceAmount("SPK"));

            // ===== #1066 B.IV Quản lý hoạt động xưởng dịch vụ (ZTemp.cs:3970-4066) — 4 cột `CountWorkTime*`
            // nguồn HARDCODE 0 (chưa cài công thức, giữ nguyên — port dòng ACTIVE); 16 chỉ số 5-20 là TỶ SỐ
            // thuần tuý trên các giá trị ĐÃ TÍNH ở A.I-A.V/B.I-B.III (không cần query thêm) — mỗi tỷ số nguồn
            // `case when <mẫu số>=0 then 0 else Round(tử/mẫu,1) end` (tránh chia 0).
            decimal SafeDiv(decimal numerator, decimal denominator) => denominator == 0 ? 0 : Math.Round(numerator / denominator, 1);
            // ⚠️ AllPartAmount nguồn CÒN CỘNG PartAmountOut/ShellAmountOut/AccessoryAmountAfterVAT/AccessoryAmountOut
            // (khối StockOut/phụ kiện — B.III phần 2, CHƯA port) — ở đây chỉ có phần "dòng sửa chữa" (B.III phần 1).
            // III. Tổng doanh thu phụ tùng, dầu nhớt — ĐỦ CẢ 8 số hạng nguồn (ZTemp.cs:3831-3832).
            var allPartAmountTotal = partRoRepair + partRoWarranty + partRoInsurance + partLocal + partShell
                + accessoryAmountAfterVAT + partAmountOut + shellAmountOut + accessoryAmountOut;
            var carPerAdviserDay = (advisoryNumber == 0 || workDayQty == 0) ? 0 : SafeDiv(countCarService, advisoryNumber * workDayQty);
            var workHourPerCarRO = SafeDiv(workHourActualQty, countCarService);
            var cavityQtyPerEngineerBDNSCC = (serviceTechnicianQty + enginerNumber == 0) ? 0
                : SafeDiv(cavityMaintainNumber + cavityRONumber, serviceTechnicianQty + enginerNumber);
            var countBDDPerCavityMaintain = (cavityMaintainNumber == 0 || workDayQty == 0) ? 0 : SafeDiv(countBDD, cavityMaintainNumber * workDayQty);
            var countSCCPerCavityRO = (cavityRONumber == 0 || workDayQty == 0) ? 0 : SafeDiv(countSCC, cavityRONumber * workDayQty);
            var countSCDPerCavityCopper = (cavityCopperNumber == 0 || workDayQty == 0) ? 0 : SafeDiv(countSCD, cavityCopperNumber * workDayQty);
            var countSCSPerCavityBP = (cavityBPNumber == 0 || workDayQty == 0) ? 0 : SafeDiv(countSCS, cavityBPNumber * workDayQty);
            var countSCSPerCabinetPaint = (cabinetPaintNumber == 0 || workDayQty == 0) ? 0 : SafeDiv(countSCS, cabinetPaintNumber * workDayQty);
            var revenuePerAdviser = SafeDiv(serviceAmountTotal + allPartAmountTotal, advisoryNumber);
            var revenuePerKTVBDN = SafeDiv(serviceAmountBDDTotal, serviceTechnicianQty);
            var revenuePerKTVSCC = SafeDiv(serviceAmountSCCTotal, enginerNumber);
            var revenuePerKTVSCD = SafeDiv(serviceAmountSCDTotal, enginerBP);
            var revenuePerKTVSCS = SafeDiv(serviceAmountSCSTotal, paintingTechnicianQty);
            var laborProductivity = SafeDiv(workHourFeeQty, workHourActualQty);
            var serviceProductivity = SafeDiv(workHourFeeQty, workHourQty);
            var employmentRate = SafeDiv(workHourActualQty, workHourQty);

            return Results.Ok(new
            {
                dealer, dateFrom, dateTo,
                // ===== A.I Nhân sự bộ phận dịch vụ, phụ tùng (ZTemp.cs:3622-3629) =====
                employeeNumber, advisoryNumber, serviceTechnicianQty, enginerNumber, enginerBP, paintingTechnicianQty, sparePartsStaff, staffOrther,
                // ===== A.II Tổng số khoang (ZTemp.cs:3633-3641) =====
                cavityNumber, cavityMaintainNumber, cavityRONumber, cavityOtherNumber, cavityCopperNumber, cavityBPNumber, cabinetPaintNumber, cavityParkingNumber,
                // ===== A.III Đơn giá nhân công =====
                unitPrice = unitPriceBDN + unitPriceSCC + unitPriceSCD + unitPriceSCS,   // Tổng 1+2+3+4
                unitPriceBDN, unitPriceSCC, unitPriceSCD, unitPriceSCS,
                // ===== A.IV Số giờ làm việc của KTV =====
                workHourKTV = workDayQty + workHourQty + workHourFeeQty + workHourActualQty,   // Tổng 1+2+3+4 (nguyên văn nguồn)
                workDayQty, workHourQty, workHourFeeQty, workHourBDNQty, workHourSCCQty, workHourSCDQty, workHourSCSQty, workHourActualQty,
                // ===== A.V Tỷ lệ lợi nhuận gộp =====
                profitRate = serProfitRate + partProfitRate,   // Tổng 1+2 (nguyên văn nguồn: "công thức gây khó hiểu")
                serProfitRate, partProfitRate,
                // ===== B.I Tổng số lượt xe dịch vụ =====
                countCarService, countBDD, countBDDRoRepair, countBDDLocal,
                countSCC, countSCCRoRepair, countSCCRoWarranty, countSCCRoInsurance, countSCCLocal,
                countSCD, countSCDRoRepair, countSCDRoWarranty, countSCDRoInsurance, countSCDLocal,
                countSCS, countSCSRoRepair, countSCSRoWarranty, countSCSRoInsurance, countSCSLocal,
                countPDI, countPDIRoRepair, countPDILocal, countSPK, countSPKRoRepair, countSPKLocal,
                // ===== B.II Tổng doanh thu tiền công dịch vụ =====
                serviceAmount = serviceAmountTotal,
                serviceAmountBDD = Math.Round(serviceAmountBDDTotal),
                serviceAmountBDDRoRepair = Math.Round(ServiceAmount("BDD", "ROREPAIR")), serviceAmountBDDLocal = Math.Round(ServiceAmount("BDD", "LOCAL")),
                serviceAmountSCC = Math.Round(serviceAmountSCCTotal),
                serviceAmountSCCRoRepair = Math.Round(ServiceAmount("SCC", "ROREPAIR")), serviceAmountSCCRoWarranty = Math.Round(ServiceAmount("SCC", "ROWARRANTY")),
                serviceAmountSCCRoInsurance = Math.Round(ServiceAmount("SCC", "ROINSURANCE")), serviceAmountSCCLocal = Math.Round(ServiceAmount("SCC", "LOCAL")),
                serviceAmountSCD = Math.Round(serviceAmountSCDTotal),
                serviceAmountSCDRoRepair = Math.Round(ServiceAmount("SCD", "ROREPAIR")), serviceAmountSCDRoWarranty = Math.Round(ServiceAmount("SCD", "ROWARRANTY")),
                serviceAmountSCDRoInsurance = Math.Round(ServiceAmount("SCD", "ROINSURANCE")), serviceAmountSCDLocal = Math.Round(ServiceAmount("SCD", "LOCAL")),
                serviceAmountSCS = Math.Round(serviceAmountSCSTotal),
                serviceAmountSCSRoRepair = Math.Round(ServiceAmount("SCS", "ROREPAIR")), serviceAmountSCSRoWarranty = Math.Round(ServiceAmount("SCS", "ROWARRANTY")),
                serviceAmountSCSRoInsurance = Math.Round(ServiceAmount("SCS", "ROINSURANCE")), serviceAmountSCSLocal = Math.Round(ServiceAmount("SCS", "LOCAL")),
                serviceAmountPDI = Math.Round(ServiceAmount("PDI")),
                serviceAmountPDIRoRepair = Math.Round(ServiceAmount("PDI", "ROREPAIR")), serviceAmountPDILocal = Math.Round(ServiceAmount("PDI", "LOCAL")),
                serviceAmountSPK = Math.Round(ServiceAmount("SPK")),
                serviceAmountSPKRoRepair = Math.Round(ServiceAmount("SPK", "ROREPAIR")), serviceAmountSPKLocal = Math.Round(ServiceAmount("SPK", "LOCAL")),
                // ===== B.III Tổng doanh thu phụ tùng, dầu nhớt (PHẦN 1 dòng sửa chữa + PHẦN 2a phụ kiện từ RO;
                // PHẦN 2b bán ra ngoài qua StockOut vẫn CHƯA port, xem notPortedYet) =====
                allPartAmount = Math.Round(allPartAmountTotal),   // III. Tổng — ĐỦ cả 8 số hạng nguồn
                partAmountNotShell = Math.Round(partRoRepair + partRoWarranty + partRoInsurance + partLocal),
                partAmountRoRepair = Math.Round(partRoRepair), partAmountRoWarranty = Math.Round(partRoWarranty),
                partAmountRoInsurance = Math.Round(partRoInsurance), partAmountLocal = Math.Round(partLocal),
                partAmountShell = Math.Round(partShell),
                accessoryAmountAfterVAT = Math.Round(accessoryAmountAfterVAT),
                accessoryAmountOut = Math.Round(accessoryAmountOut),
                partAmountOut = Math.Round(partAmountOut), shellAmountOut = Math.Round(shellAmountOut),
                // ===== B.IV Quản lý hoạt động xưởng dịch vụ (4 cột đầu HARDCODE 0 đúng nguồn; 16 chỉ số sau
                // là TỶ SỐ suy ra từ dữ liệu đã tính ở trên) =====
                countWorkTime = 0, countWorkTime_DBD = 0, countWorkTime_SCC = 0, countWorkTime_SCD = 0, countWorkTime_SCS = 0,
                carPerAdviserDay, workHourPerCarRO, cavityQtyPerEngineerBDNSCC,
                countBDDPerCavityMaintain, countSCCPerCavityRO, countSCDPerCavityCopper, countSCSPerCavityBP, countSCSPerCabinetPaint,
                revenuePerAdviser, revenuePerKTVBDN, revenuePerKTVSCC, revenuePerKTVSCD, revenuePerKTVSCS,
                laborProductivity, serviceProductivity, employmentRate,
                portComplete = "#1069: ĐỦ 8/8 mục La Mã của Report_KPIGet_Real_New20221101 (A.I-A.V, B.I-B.IV) — "
                    + "port xong toàn bộ hàm nguồn ~1734 dòng qua các fire #1060/#1061/#1062/#1063/#1064/#1065/"
                    + "#1066/#1067/#1068/#1069. 4 cột `CountWorkTime*` giữ HARDCODE 0 đúng nguồn (chưa cài công thức "
                    + "ở chính nguồn, không phải MiniHTC thiếu).",
                liveTwinNote = "Report_KPIGet_Real_New20221101 (zzzzCode.cs:2954) — KHÁC HẲN /api/reportkpis/real "
                    + "(dùng RptKPIGetReal_New20160602, năm/tháng). Cổng WS: Report_KPIGet_Real (WSCarSv.asmx.cs:27120).",
            });
        }).RequireAuthorization();


        app.MapPut("/api/reportkpis/{id:long}", async (long id, ReportKpiDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var r = await db.ReportKpis.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (r is null) return Results.NotFound(new { id });

            // Bốn cột khung: SỬA gán VÔ ĐIỀU KIỆN (nằm đầu alColumnEffective của nguồn).
            r.RptYear = dto.RptYear; r.RptMonth = dto.RptMonth; r.RptBy = dto.RptBy;
            if (!string.IsNullOrWhiteSpace(dto.Status)) r.Status = dto.Status;
            if (!string.IsNullOrWhiteSpace(dto.DealerCode)) r.DealerCode = dto.DealerCode;

            // 🔴 Ô để trống ⇒ SỐ 0 (khác lệnh TẠO để NULL). Áp cho MỌI chỉ tiêu số.
            var eProps = typeof(ReportKpi).GetProperties()
                .Where(p => p.CanWrite && (p.PropertyType == typeof(decimal?) || p.PropertyType == typeof(decimal)))
                .ToDictionary(p => p.Name);
            var zeroed = new List<string>(); var copied = 0;
            foreach (var dp in typeof(ReportKpiDto).GetProperties())
            {
                if (!eProps.TryGetValue(dp.Name, out var ep)) continue;
                var v = dp.GetValue(dto);
                if (v is null) { ep.SetValue(r, ep.PropertyType == typeof(decimal?) ? (decimal?)0m : 0m); zeroed.Add(dp.Name); }
                else { ep.SetValue(r, v); copied++; }
            }

            // Nguồn KHÔNG chặn trùng kỳ khi sửa — vẫn lưu, nhưng ta báo ra.
            var periodClash = !string.IsNullOrWhiteSpace(r.DealerCode)
                && !string.IsNullOrWhiteSpace(r.RptYear) && !string.IsNullOrWhiteSpace(r.RptMonth)
                && await db.ReportKpis.AnyAsync(x => x.OrgId == t.OrgId && x.Id != r.Id
                    && x.DealerCode == r.DealerCode && x.RptYear == r.RptYear && x.RptMonth == r.RptMonth);

            // #1104 SỬA BUG THẬT: nguồn `Report_KPIUpdate` (zzzzCode.cs:1388) ghi `LogLUBy = strPartnerUserCode`
            // (actor server) — KHÔNG liên quan `RptBy` (cột nghiệp vụ "người báo cáo"). Port cũ tái dùng dto.RptBy
            // cho cả cột audit, làm mất dấu vết actor thật khi RptBy khác người đang thao tác.
            r.LogLUDateTime = DateTime.Now; r.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                r.Id, r.DealerCode, r.RptYear, r.RptMonth, r.Status,
                figuresCopied = copied, figuresZeroed = zeroed.Count,
                emptyMeansZeroNote = "Khi SỬA, ô để trống thành SỐ 0 (nguồn: `if (IsEmpty(x)) x = Flag.Inactive`, "
                    + "Inactive = \"0\"). Khác lệnh TẠO — ở đó ô trống để NULL.",
                periodClash,
                periodClashNote = periodClash
                    ? "Kỳ này ĐÃ CÓ báo cáo khác. Nguồn KHÔNG chặn khi sửa (guard lúc sửa chỉ kiểm bản ghi tồn tại) "
                      + "⇒ giữ 1:1 và chỉ báo cờ; đây là cửa sau vòng qua guard chống trùng kỳ lúc tạo."
                    : null,
                guardDiffNote = "TẠO dùng CheckExistRptKPIYearMonth (chống trùng kỳ); SỬA dùng CheckExistRptKPI "
                    + "(chỉ kiểm tồn tại) — hai thao tác, hai guard khác nhau.",
            });
        }).RequireAuthorization();


        app.MapPost("/api/reportkpis", async (ReportKpiDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // 🔴 #403 Guard của nguồn: KHÔNG cho hai báo cáo cùng (đại lý, năm, tháng).
            if (!string.IsNullOrWhiteSpace(dto.DealerCode)
                && !string.IsNullOrWhiteSpace(dto.RptYear) && !string.IsNullOrWhiteSpace(dto.RptMonth))
            {
                var dup = await db.ReportKpis.AnyAsync(x => x.OrgId == t.OrgId
                    && x.DealerCode == dto.DealerCode
                    && x.RptYear == dto.RptYear && x.RptMonth == dto.RptMonth);
                if (dup)
                    return Results.BadRequest(new
                    {
                        error = "Ser_RptKPI_Create_Exist",
                        message = "Đại lý này đã có báo cáo KPI cho kỳ (năm, tháng) đó.",
                        dto.DealerCode, dto.RptYear, dto.RptMonth,
                    });
            }

            var r = new ReportKpi
            {
                OrgId = t.OrgId,
                // #403 §12 kỳ báo cáo
                RptYear = dto.RptYear, RptMonth = dto.RptMonth, RptBy = dto.RptBy,
                AccessoryAmountAfterVAT = dto.AccessoryAmountAfterVAT,
                AccessoryAmountOut = dto.AccessoryAmountOut,
                AdvisoryNumber = dto.AdvisoryNumber,
                ApprovedBy = dto.ApprovedBy,
                ApprovedDate = dto.ApprovedDate,
                CabinetPaintNumber = dto.CabinetPaintNumber,
                CarPerAdviserDay = dto.CarPerAdviserDay,
                CavityBPNumber = dto.CavityBPNumber,
                CavityCopperNumber = dto.CavityCopperNumber,
                CavityMaintainNumber = dto.CavityMaintainNumber,
                CavityOtherNumber = dto.CavityOtherNumber,
                CavityParkingNumber = dto.CavityParkingNumber,
                CavityQtyPerEngineerBDNSCC = dto.CavityQtyPerEngineerBDNSCC,
                CavityRONumber = dto.CavityRONumber,
                CountBDD = dto.CountBDD,
                CountBDDLocal = dto.CountBDDLocal,
                // #30073: nguon ep cung literal 0 cho 14 cot *Local_SCL/*Local_Khac (SELECT/UI/Create deu khong
                // dung du lieu thuc), giu settable o Mini (xem comment dau class ReportKpi trong Entities.cs).
                CountBDDLocal_SCL = dto.CountBDDLocal_SCL,
                CountBDDLocal_Khac = dto.CountBDDLocal_Khac,
                CountBDDPerCavityMaintain = dto.CountBDDPerCavityMaintain,
                CountBDDRoRepair = dto.CountBDDRoRepair,
                CountCarService = dto.CountCarService,
                CountSCC = dto.CountSCC,
                CountSCCLocal = dto.CountSCCLocal,
                CountSCCPerCavityRO = dto.CountSCCPerCavityRO,
                CountSCCRoInsurance = dto.CountSCCRoInsurance,
                CountSCCRoRepair = dto.CountSCCRoRepair,
                CountSCCRoWarranty = dto.CountSCCRoWarranty,
                CountSCD = dto.CountSCD,
                CountSCDLocal = dto.CountSCDLocal,
                CountSCDLocal_SCL = dto.CountSCDLocal_SCL,
                CountSCDLocal_Khac = dto.CountSCDLocal_Khac,
                CountSCDPerCavityCopper = dto.CountSCDPerCavityCopper,
                CountSCDRoInsurance = dto.CountSCDRoInsurance,
                CountSCDRoRepair = dto.CountSCDRoRepair,
                CountSCDRoWarranty = dto.CountSCDRoWarranty,
                CountSCS = dto.CountSCS,
                CountSCSLocal = dto.CountSCSLocal,
                CountSCSLocal_SCL = dto.CountSCSLocal_SCL,
                CountSCSLocal_Khac = dto.CountSCSLocal_Khac,
                CountSCSPerCabinetPaint = dto.CountSCSPerCabinetPaint,
                CountSCSPerCavityBP = dto.CountSCSPerCavityBP,
                CountSCSRoInsurance = dto.CountSCSRoInsurance,
                CountSCSRoRepair = dto.CountSCSRoRepair,
                CountSCSRoWarranty = dto.CountSCSRoWarranty,
                CountSPK = dto.CountSPK,
                CountSPKLocal = dto.CountSPKLocal,
                CountPDI = dto.CountPDI,
                CountPDIRoRepair = dto.CountPDIRoRepair,
                CountPDILocal = dto.CountPDILocal,
                CountSPKRoRepair = dto.CountSPKRoRepair,
                DateReport = dto.DateReport,
                DealerCode = dto.DealerCode,
                EmploymentRate = dto.EmploymentRate,
                EnginerBP = dto.EnginerBP,
                EnginerNumber = dto.EnginerNumber,
                LaborProductivity = dto.LaborProductivity,
                // #1105: LogLUBy/LogLUDateTime duoc gan lai ben duoi tu partnerUserCode (server actor), khong tu client.
                PaintingTechnicianQty = dto.PaintingTechnicianQty,
                PartAmountLocal = dto.PartAmountLocal,
                PartAmountOut = dto.PartAmountOut,
                PartAmountRoInsurance = dto.PartAmountRoInsurance,
                PartAmountRoRepair = dto.PartAmountRoRepair,
                PartAmountRoWarranty = dto.PartAmountRoWarranty,
                PartAmountShell = dto.PartAmountShell,
                PartProfitRate = dto.PartProfitRate,
                RevenuePerAdviser = dto.RevenuePerAdviser,
                RevenuePerKTVBDN = dto.RevenuePerKTVBDN,
                RevenuePerKTVSCC = dto.RevenuePerKTVSCC,
                RevenuePerKTVSCD = dto.RevenuePerKTVSCD,
                RevenuePerKTVSCS = dto.RevenuePerKTVSCS,
                SerProfitRate = dto.SerProfitRate,
                ServiceAmountBDDLocal = dto.ServiceAmountBDDLocal,
                ServiceAmountBDDLocal_SCL = dto.ServiceAmountBDDLocal_SCL,
                ServiceAmountBDDLocal_Khac = dto.ServiceAmountBDDLocal_Khac,
                ServiceAmountBDDRoRepair = dto.ServiceAmountBDDRoRepair,
                ServiceAmountSCCLocal = dto.ServiceAmountSCCLocal,
                ServiceAmountSCCLocal_SCL = dto.ServiceAmountSCCLocal_SCL,
                ServiceAmountSCCLocal_Khac = dto.ServiceAmountSCCLocal_Khac,
                ServiceAmountSCCRoInsurance = dto.ServiceAmountSCCRoInsurance,
                ServiceAmountSCCRoRepair = dto.ServiceAmountSCCRoRepair,
                ServiceAmountSCCRoWarranty = dto.ServiceAmountSCCRoWarranty,
                ServiceAmountSCDLocal = dto.ServiceAmountSCDLocal,
                ServiceAmountSCDLocal_SCL = dto.ServiceAmountSCDLocal_SCL,
                ServiceAmountSCDLocal_Khac = dto.ServiceAmountSCDLocal_Khac,
                ServiceAmountSCDRoInsurance = dto.ServiceAmountSCDRoInsurance,
                ServiceAmountSCDRoRepair = dto.ServiceAmountSCDRoRepair,
                ServiceAmountSCDRoWarranty = dto.ServiceAmountSCDRoWarranty,
                ServiceAmountSCSLocal = dto.ServiceAmountSCSLocal,
                ServiceAmountSCSLocal_SCL = dto.ServiceAmountSCSLocal_SCL,
                ServiceAmountSCSLocal_Khac = dto.ServiceAmountSCSLocal_Khac,
                ServiceAmountSCSRoInsurance = dto.ServiceAmountSCSRoInsurance,
                ServiceAmountSCSRoRepair = dto.ServiceAmountSCSRoRepair,
                ServiceAmountSCSRoWarranty = dto.ServiceAmountSCSRoWarranty,
                ServiceAmountSPKLocal = dto.ServiceAmountSPKLocal,
                ServiceAmountPDIRoRepair = dto.ServiceAmountPDIRoRepair,
                ServiceAmountPDILocal = dto.ServiceAmountPDILocal,
                ServiceAmountSPKRoRepair = dto.ServiceAmountSPKRoRepair,
                ServiceProductivity = dto.ServiceProductivity,
                ServiceTechnicianQty = dto.ServiceTechnicianQty,
                ShellAmountOut = dto.ShellAmountOut,
                SparePartsStaff = dto.SparePartsStaff,
                StaffOrther = dto.StaffOrther,
                Status = dto.Status,
                UnitPriceBDN = dto.UnitPriceBDN,
                UnitPriceSCC = dto.UnitPriceSCC,
                UnitPriceSCD = dto.UnitPriceSCD,
                UnitPriceSCS = dto.UnitPriceSCS,
                WorkDayQty = dto.WorkDayQty,
                WorkHourActualQty = dto.WorkHourActualQty,
                WorkHourBDNQty = dto.WorkHourBDNQty,
                WorkHourFeeQty = dto.WorkHourFeeQty,
                WorkHourPerCarRO = dto.WorkHourPerCarRO,
                WorkHourQty = dto.WorkHourQty,
                WorkHourSCCQty = dto.WorkHourSCCQty,
                WorkHourSCDQty = dto.WorkHourSCDQty,
                WorkHourSCSQty = dto.WorkHourSCSQty,
                // #1105 SỬA BUG THẬT: nguồn `Report_KPICreate`/`_New20221101` (zzzzCode.cs:956/1151) ghi CẢ
                // `CreatedBy` LẪN `LogLUBy` từ `strPartnerUserCode` (actor server) — port cũ nhận `dto.CreatedBy`
                // từ client và bỏ sót hẳn LogLUDateTime/LogLUBy.
                CreatedBy = (partnerUserCode ?? "system").Trim(),
                LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
            };
            db.ReportKpis.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.Id, r.DealerCode, r.DateReport, r.Status });
        }).RequireAuthorization();


        // #5652 — Mst_KPI (`BizHTC.Marketing.cs:7589-7835`). Nguồn CHỈ có Get/CheckDB, không Save/Add — master
        // chỉ DBA nạp (cùng mẫu #5556/#5564/#5636/#5644). `Mst_KPI_Get` join sang `Mst_KPIType` lấy thêm
        // `KPITypeName` — cột thật thuộc `MstKpiType`, Mini trước đây thiếu (đã bổ sung, xem `/api/mstkpitypes`).
        app.MapGet("/api/mstkpis", async (AppDbContext db, ITenantContext t, string? kpiCode, string? kpiType, string? flagAcitve) =>
        {
            var qy = db.MstKpis.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(kpiCode)) qy = qy.Where(x => x.KPICode == kpiCode);
            if (!string.IsNullOrWhiteSpace(kpiType)) qy = qy.Where(x => x.KPIType == kpiType);
            if (!string.IsNullOrWhiteSpace(flagAcitve)) qy = qy.Where(x => x.FlagAcitve == flagAcitve);
            var items = await qy.OrderBy(x => x.KPIType).ThenBy(x => x.KPICode)
                .Select(x => new { x.KPICode, x.KPIType, x.FlagAcitve }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #5652 — KPITypeName là cột thật của Mst_KPIType, Mini trước đây thiếu (xem comment ở /api/mstkpis).
        app.MapGet("/api/mstkpitypes", async (AppDbContext db, ITenantContext t, string? kpiType, string? flagAcitve) =>
        {
            var qy = db.MstKpiTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(kpiType)) qy = qy.Where(x => x.KPIType == kpiType);
            if (!string.IsNullOrWhiteSpace(flagAcitve)) qy = qy.Where(x => x.FlagAcitve == flagAcitve);
            var items = await qy.OrderBy(x => x.KPIType).Select(x => new { x.KPIType, x.KPITypeName, x.FlagAcitve }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #5556 — nguồn chỉ có Get/CheckDB, không có Save/CRUD riêng nào cho master này (DBA nạp trực tiếp).
        app.MapGet("/api/mrkareamarkets", async (AppDbContext db, ITenantContext t, string? mrkamCode, string? flagAcitve) =>
        {
            var qy = db.MrkMstAreaMarkets.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(mrkamCode)) qy = qy.Where(x => x.MRKAMCode == mrkamCode);
            if (!string.IsNullOrWhiteSpace(flagAcitve)) qy = qy.Where(x => x.FlagAcitve == flagAcitve);
            var items = await qy.OrderBy(x => x.MRKAMCode).Select(x => new { x.MRKAMCode, x.MRKAMName, x.FlagAcitve }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Nguồn sắp xếp theo `Seq`, không theo mã.
        app.MapGet("/api/mstdoctypes", async (AppDbContext db, ITenantContext t, string? docType) =>
        {
            var qy = db.MstDocTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(docType)) qy = qy.Where(x => x.DocType == docType);
            var items = await qy.OrderBy(x => x.Seq).Select(x => new { x.DocType, x.Seq }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #5644 — Mst_EvenType (`BizHTC.Marketing.cs:12438-12647`). Nguồn CHỈ có `_Get` (select `met.*`) +
        // `_CheckDB` (dùng làm guard FK, vd `MRK_Campaign_Save`) — KHÔNG hàm Save/Add, master chỉ DBA nạp
        // (cùng mẫu `#5556`/`#5564`/`#5636`). Xác nhận đúng 2 cột thật `EvenType`+`DocType`, không có cột nào
        // khác (grep toàn bộ usage không thấy cột thứ 3). ⚠️ Quirk nguồn: lọc theo `EvenType` nhưng select ra
        // `DocType` — giữ cả hai cột.
        app.MapGet("/api/msteventypes", async (AppDbContext db, ITenantContext t, string? evenType) =>
        {
            var qy = db.MstEvenTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(evenType)) qy = qy.Where(x => x.EvenType == evenType);
            var items = await qy.OrderBy(x => x.EvenType).Select(x => new { x.EvenType, x.DocType }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #5668 — Mst_Quater (`BizHTC.Marketing.cs:12697-12906`). Nguồn CHỈ có `_Get`+`_CheckDB`, không Save —
        // master DBA nạp (cùng mẫu `#5556`/`#5564`/`#5636`/`#5644`). Toàn bộ `BizHTC.Marketing.cs` chỉ tham
        // chiếu đúng 1 cột `QuaterCode` (grep xác nhận) — không có Name/StartDate/EndDate nào bị bỏ sót.
        app.MapGet("/api/mstquaters", async (AppDbContext db, ITenantContext t, string? quaterCode) =>
        {
            var qy = db.MstQuaters.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(quaterCode)) qy = qy.Where(x => x.QuaterCode == quaterCode);
            var items = await qy.OrderBy(x => x.QuaterCode).Select(x => new { x.QuaterCode }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/mstfiletypes", async (AppDbContext db, ITenantContext t, string? fileType) =>
        {
            var qy = db.MstFileTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(fileType)) qy = qy.Where(x => x.FileType == fileType);
            var items = await qy.OrderBy(x => x.FileType).Select(x => new { x.FileType }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #5636 — Master nguồn chi (Mst_Disbursment, `BizHTC.Marketing.cs:13204-13413`). Nguồn CHỈ có
        // `Mst_Disbursment_Get` + `_CheckDB` (guard tồn tại/active), KHÔNG có hàm Save/Add nào — master này chỉ
        // được DBA nạp trực tiếp, không qua UI (cùng mẫu MrkMstAreaMarket #5556/MstOrderComplainImageType #5564).
        // GET-only khớp đúng. ⚠️ Lệch chính tả nội bộ nguồn (không phải lỗi Mini): cột SQL thật là
        // `DisburmentCode` (thiếu chữ "s") nhưng tham số điều kiện là `strMDDisbursmentCodeConditionList` (đủ
        // "s") — Mini theo tên tham số, không theo tên cột thô, không có cột Name/mô tả nào khác bị bỏ sót.
        app.MapGet("/api/mstdisbursments", async (AppDbContext db, ITenantContext t, string? disbursmentCode) =>
        {
            var qy = db.MstDisbursments.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(disbursmentCode)) qy = qy.Where(x => x.DisbursmentCode == disbursmentCode);
            var items = await qy.OrderBy(x => x.DisbursmentCode).Select(x => new { x.DisbursmentCode }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== #149: Tài liệu marketing (MstDoc — port 1:1 FrmMstDoc / Mst_Doc_Get/Create/Delete, 2010.HTC BizHTC.Marketing.cs:13464-13964) =====
        app.MapGet("/api/mstdocs", async (AppDbContext db, ITenantContext t, string? docType, string? flagActive) =>
        {
            var qy = db.MstDocs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(docType)) qy = qy.Where(x => x.DocType == docType);
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var items = await qy.OrderByDescending(x => x.Id)
                .Select(x => new { x.Id, x.DocName, x.DocType, x.FileNameActual, x.FilePath, x.FlagActive, x.Remark, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt })
                .ToListAsync();   // #149 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/mstdocs/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.MstDocs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstDocNotFound", id });
            return Results.Ok(new { row.Id, row.DocName, row.DocType, row.FileNameActual, row.FilePath, row.FlagActive, row.Remark, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/mstdocs/create", async (MstDocCreateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var name = (dto.DocName ?? "").Trim();
            var docType = (dto.DocType ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest(new { error = "ErrHTC.Mst_Doc_Create_InvalidDocName", field = "DocName", message = "Tên tài liệu rỗng." });
            if (string.IsNullOrWhiteSpace(docType)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "DocType", message = "Chưa chọn loại tài liệu." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });

            // Guard nguồn Mst_DocType_CheckDB: loại tài liệu phải tồn tại.
            if (await db.MstDocTypes.AnyAsync(x => x.OrgId == t.OrgId) && !await db.MstDocTypes.AnyAsync(x => x.OrgId == t.OrgId && x.DocType == docType))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstDocTypeNotFound", field = "DocType", message = $"Loại tài liệu {docType} không tồn tại." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = new MstDoc
            {
                OrgId = t.OrgId,
                DocName = name,
                DocType = docType,
                FileNameActual = dto.FileNameActual,
                FilePath = dto.FilePath,
                FlagActive = fa,
                Remark = dto.Remark,
                CreatedDate = dto.CreatedDate ?? now,
                CreatedBy = dto.CreatedBy ?? who,
                LogLUDateTime = now,
                LogLUBy = who,
                UpdatedAt = now
            };
            db.MstDocs.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DocName, row.DocType, row.FileNameActual, row.FilePath, row.FlagActive, row.Remark, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, saved = true });
        }).RequireAuthorization();


        app.MapPost("/api/mstdocs", async (MstDocCreateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var name = (dto.DocName ?? "").Trim();
            var docType = (dto.DocType ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest(new { error = "ErrHTC.Mst_Doc_Create_InvalidDocName", field = "DocName", message = "Tên tài liệu rỗng." });
            if (string.IsNullOrWhiteSpace(docType)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "DocType", message = "Chưa chọn loại tài liệu." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });

            if (await db.MstDocTypes.AnyAsync(x => x.OrgId == t.OrgId) && !await db.MstDocTypes.AnyAsync(x => x.OrgId == t.OrgId && x.DocType == docType))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstDocTypeNotFound", field = "DocType", message = $"Loại tài liệu {docType} không tồn tại." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = new MstDoc
            {
                OrgId = t.OrgId,
                DocName = name,
                DocType = docType,
                FileNameActual = dto.FileNameActual,
                FilePath = dto.FilePath,
                FlagActive = fa,
                Remark = dto.Remark,
                CreatedDate = dto.CreatedDate ?? now,
                CreatedBy = dto.CreatedBy ?? who,
                LogLUDateTime = now,
                LogLUBy = who,
                UpdatedAt = now
            };
            db.MstDocs.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DocName, row.DocType, row.FileNameActual, row.FilePath, row.FlagActive, row.Remark, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, saved = true });
        }).RequireAuthorization();


        app.MapPost("/api/mstdocs/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.MstDocs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstDocNotFound", id });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DocName, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/mstdocs/delete", async (MstDocKeyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.MstDocs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == dto.Id);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstDocNotFound", id = dto.Id });
            db.MstDocs.Remove(row); // nguồn XOÁ THẬT
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = dto.Id });
        }).RequireAuthorization();


        app.MapDelete("/api/mstdocs/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.MstDocs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstDocNotFound", id });
            db.MstDocs.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id });
        }).RequireAuthorization();


        // ===== Chiến dịch ĐẠI LÝ theo quý (MRK_CampaignDL — port 1:1 cụm 7 hàm: Get(8517) / Save(9042) /
        // Update(10724) / Approve(10368) + 3 hàm đọc chi tiết RegisterDtl(10989) / ActualDtl(11252) /
        // QuarterKPI(11516), 2010.HTC BizHTC.Marketing.cs). TWIN: 7/7, cả WS 32-bit lẫn 64-bit. =====
        // 🔴 Cụm LỚN NHẤT module: MỘT lệnh Save ghi SÁU bảng. Khoá nghiệp vụ = bộ BA
        //    (DealerCode, MRKCamDLYear, MRKCamDLQuarter).
        // 🔴 Trạng thái dùng CHUNG `TConst.MRKCampaignStatus` với cụm MRK_Campaign (#111) — chỉ "P"/"A" —
        //    nhưng tên CỘT mỗi bảng một khác: MRKCamDLStatus / …StatusRegister / …StatusRegisterDtl /
        //    …StatusActual / …StatusActualDtl / …StatusQKPI.
        // 🔴 Approve đồng bộ xuống CẢ NĂM bảng con.
        // 🔴 Update CHỈ sửa BA trường: BonusPoint, ObligationKPI, KPIRank. Các cột điểm còn lại do hệ thống
        //    tính (nguồn đọc lại từ DB rồi ghi nguyên) — người dùng không sửa được.
        // ⚠️ Cột `CreateDateTime`/`CreateBy` ở bảng này KHÔNG có chữ d, khác mọi cụm khác trong cùng file.
        // ⚠️ Guard `Mst_KPI_CheckDB` chưa port — MiniHTC không có master Mst_KPI.
        app.MapGet("/api/mrkcampaigndls", async (AppDbContext db, ITenantContext t, string? dealerCode, string? year, string? quarter, string? status) =>
        {
            var qy = db.MrkCampaignDLs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(year)) qy = qy.Where(x => x.MRKCamDLYear == year);
            if (!string.IsNullOrWhiteSpace(quarter)) qy = qy.Where(x => x.MRKCamDLQuarter == quarter);
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.MRKCamDLStatus == status);
            var items = await qy.OrderByDescending(x => x.Id).Select(x => new
            {
                x.DealerCode, x.MRKCamDLYear, x.MRKCamDLQuarter,
                x.SalePromotionPoint, x.BrandingPoint, x.BonusPoint,
                x.TotalRealPoint, x.TotalRegisterPoint, x.DegreeCompletionKPI,
                x.ObligationKPI, x.KPIRank, x.RegisterFilePath, x.ResultFilePath,
                x.MRKCamDLStatus, x.Remark, x.LUDateTime, x.LUBy,
                x.CreateDateTime, x.CreateBy, x.ApproveDateTime, x.ApproveBy, x.LogLUDateTime, x.LogLUBy,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Ba hàm đọc chi tiết riêng của nguồn — giữ nguyên thành ba endpoint riêng.
        app.MapGet("/api/mrkcampaigndls/registerdtl", async (AppDbContext db, ITenantContext t, string? dealerCode, string? year, string? quarter) =>
        {
            var qy = db.MrkCampaignDLRegisterDtls.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(year)) qy = qy.Where(x => x.MRKCamDLYear == year);
            if (!string.IsNullOrWhiteSpace(quarter)) qy = qy.Where(x => x.MRKCamDLQuarter == quarter);
            var items = await qy.OrderBy(x => x.KPICode).Select(d => new
            {
                d.MRKCamDLRegisterNo, d.DealerCode, d.MRKCamDLYear, d.MRKCamDLQuarter,
                d.KPICode, d.KPIType, d.QtyRegister, d.ValQualityRegister,
                d.MRKCamDLStatusRegisterDtl, d.LogLUDateTime, d.LogLUBy,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/mrkcampaigndls/actualdtl", async (AppDbContext db, ITenantContext t, string? dealerCode, string? year, string? quarter) =>
        {
            var qy = db.MrkCampaignDLActualDtls.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(year)) qy = qy.Where(x => x.MRKCamDLYear == year);
            if (!string.IsNullOrWhiteSpace(quarter)) qy = qy.Where(x => x.MRKCamDLQuarter == quarter);
            var items = await qy.OrderBy(x => x.KPICode).Select(d => new
            {
                d.MRKCamDLActualNo, d.DealerCode, d.MRKCamDLYear, d.MRKCamDLQuarter,
                d.KPICode, d.KPIType, d.QtyActual, d.ValQualityActual,
                d.MRKCamDLStatusActualDtl, d.LogLUDateTime, d.LogLUBy,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/mrkcampaigndls/quarterkpi", async (AppDbContext db, ITenantContext t, string? dealerCode, string? year, string? quarter) =>
        {
            var qy = db.MrkCampaignDLQuarterKPIs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(year)) qy = qy.Where(x => x.MRKCamDLYear == year);
            if (!string.IsNullOrWhiteSpace(quarter)) qy = qy.Where(x => x.MRKCamDLQuarter == quarter);
            var items = await qy.OrderBy(x => x.KPICode).Select(d => new
            {
                d.DealerCode, d.MRKCamDLYear, d.MRKCamDLQuarter, d.KPICode, d.KPIType,
                d.RegisterStandardPoint, d.TotalQtyRegister, d.TotalQtyActual,
                d.AvgValQualityActual, d.ActualPoint, d.MRKCamDLStatusQKPI, d.Remark,
                d.LogLUDateTime, d.LogLUBy,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // 🔴 Save: cờ FlagIsDelete = "1" thì xoá CẢ SÁU bảng; ngược lại xoá rồi chèn lại cả sáu.
        app.MapPost("/api/mrkcampaigndls/save", async (MrkCampaignDLSaveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim();
            var year = (dto.MRKCamDLYear ?? "").Trim();
            var quarter = (dto.MRKCamDLQuarter ?? "").Trim();
            if (dealer.Length < 1) return Results.BadRequest(new { error = "Mã đại lý rỗng." });
            if (year.Length < 1) return Results.BadRequest(new { error = "Năm rỗng." });
            if (quarter.Length < 1) return Results.BadRequest(new { error = "Quý rỗng." });

            var isDelete = (dto.FlagIsDelete ?? "").Trim() == "1";
            if (!isDelete)
            {
                // 1:1 guard: MRKCamDLYear < SysDate (BizHTC.Marketing.cs:9206-9217)
                if (int.TryParse(year.Length >= 4 ? year.Substring(0, 4) : year, out var yVal) && yVal < DateTime.Now.Year)
                    return Results.BadRequest(new { error = "Năm chiến dịch đại lý không được nhỏ hơn năm hiện tại (MRK_CampaignDL_Save_InvalidMRKCamDLYearAfterSysDate)." });
                // 1:1 guard: MRK_CampaignDLRegisterTableBlank (BizHTC.Marketing.cs:9295)
                if (dto.Registers is null || dto.Registers.Count == 0)
                    return Results.BadRequest(new { error = "Danh sách đăng ký chiến dịch đại lý không được rỗng (MRK_CampaignDL_Save_MRKCampaignDLRegisterTableBlank)." });
            }

            var cur = await db.MrkCampaignDLs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.DealerCode == dealer && x.MRKCamDLYear == year && x.MRKCamDLQuarter == quarter);
            if (cur is not null && cur.MRKCamDLStatus != "P")
                return Results.BadRequest(new { error = $"Chiến dịch đại lý đang {cur.MRKCamDLStatus}, chỉ sửa/xoá được khi 'P'." });

            // Gom sẵn bản ghi cũ của cả sáu bảng theo khoá ba.
            var oldReg = await db.MrkCampaignDLRegisters.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.MRKCamDLYear == year && x.MRKCamDLQuarter == quarter).ToListAsync();
            var oldRegDtl = await db.MrkCampaignDLRegisterDtls.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.MRKCamDLYear == year && x.MRKCamDLQuarter == quarter).ToListAsync();
            var oldAct = await db.MrkCampaignDLActuals.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.MRKCamDLYear == year && x.MRKCamDLQuarter == quarter).ToListAsync();
            var oldActDtl = await db.MrkCampaignDLActualDtls.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.MRKCamDLYear == year && x.MRKCamDLQuarter == quarter).ToListAsync();
            var oldQKPI = await db.MrkCampaignDLQuarterKPIs.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.MRKCamDLYear == year && x.MRKCamDLQuarter == quarter).ToListAsync();

            if (isDelete && cur is null)
                return Results.Ok(new { deleted = 0, note = "Không có bản ghi — nguồn coi là thành công." });

            var createdAt = cur?.CreateDateTime ?? DateTime.Now;
            var createdBy = cur?.CreateBy;
            db.MrkCampaignDLRegisters.RemoveRange(oldReg);
            db.MrkCampaignDLRegisterDtls.RemoveRange(oldRegDtl);
            db.MrkCampaignDLActuals.RemoveRange(oldAct);
            db.MrkCampaignDLActualDtls.RemoveRange(oldActDtl);
            db.MrkCampaignDLQuarterKPIs.RemoveRange(oldQKPI);
            if (cur is not null) db.MrkCampaignDLs.Remove(cur);
            if (isDelete)
            {
                await db.SaveChangesAsync();
                return Results.Ok(new { deleted = 1, dealer, year, quarter });
            }
            await db.SaveChangesAsync();

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            db.MrkCampaignDLs.Add(new MrkCampaignDL
            {
                OrgId = t.OrgId, DealerCode = dealer, MRKCamDLYear = year, MRKCamDLQuarter = quarter,
                BonusPoint = dto.BonusPoint, ObligationKPI = dto.ObligationKPI, KPIRank = dto.KPIRank,
                RegisterFilePath = dto.RegisterFilePath, ResultFilePath = dto.ResultFilePath,
                MRKCamDLStatus = "P", Remark = dto.Remark,
                LUDateTime = now, LUBy = who,
                CreateDateTime = createdAt, CreateBy = createdBy ?? who,
                LogLUDateTime = now, LogLUBy = who,
            });
            foreach (var r in dto.Registers ?? new())
                db.MrkCampaignDLRegisters.Add(new MrkCampaignDLRegister
                {
                    OrgId = t.OrgId, MRKCamDLRegisterNo = (r.MRKCamDLRegisterNo ?? "").Trim(),
                    DealerCode = dealer, MRKCamDLYear = year, MRKCamDLQuarter = quarter,
                    MRKPICamDLRegisterName = r.MRKPICamDLRegisterName,
                    RegisterFilePath = r.RegisterFilePath, ReportFilePath = r.ReportFilePath,
                    EffDateStart = r.EffDateStart, EffDateEnd = r.EffDateEnd, ReportDateEnd = r.ReportDateEnd,
                    MRKCamDLStatusRegister = "P", Remark = r.Remark, LogLUDateTime = now, LogLUBy = who,
                });
            foreach (var r in dto.RegisterDtls ?? new())
                db.MrkCampaignDLRegisterDtls.Add(new MrkCampaignDLRegisterDtl
                {
                    OrgId = t.OrgId, MRKCamDLRegisterNo = (r.MRKCamDLRegisterNo ?? "").Trim(),
                    DealerCode = dealer, MRKCamDLYear = year, MRKCamDLQuarter = quarter,
                    KPICode = (r.KPICode ?? "").Trim(), KPIType = r.KPIType,
                    QtyRegister = r.QtyRegister, ValQualityRegister = r.ValQualityRegister,
                    MRKCamDLStatusRegisterDtl = "P", LogLUDateTime = now, LogLUBy = who,
                });
            foreach (var r in dto.Actuals ?? new())
                db.MrkCampaignDLActuals.Add(new MrkCampaignDLActual
                {
                    OrgId = t.OrgId, MRKCamDLActualNo = (r.MRKCamDLActualNo ?? "").Trim(),
                    DealerCode = dealer, MRKCamDLYear = year, MRKCamDLQuarter = quarter,
                    MRKPICamDLActualName = r.MRKPICamDLActualName,
                    RegisterFilePath = r.RegisterFilePath, ReportFilePath = r.ReportFilePath,
                    EffDateStart = r.EffDateStart, EffDateEnd = r.EffDateEnd, ReportDateEnd = r.ReportDateEnd,
                    MRKCamDLStatusActual = "P", Remark = r.Remark, LogLUDateTime = now, LogLUBy = who,
                });
            foreach (var r in dto.ActualDtls ?? new())
                db.MrkCampaignDLActualDtls.Add(new MrkCampaignDLActualDtl
                {
                    OrgId = t.OrgId, MRKCamDLActualNo = (r.MRKCamDLActualNo ?? "").Trim(),
                    DealerCode = dealer, MRKCamDLYear = year, MRKCamDLQuarter = quarter,
                    KPICode = (r.KPICode ?? "").Trim(), KPIType = r.KPIType,
                    QtyActual = r.QtyActual, ValQualityActual = r.ValQualityActual,
                    MRKCamDLStatusActualDtl = "P", LogLUDateTime = now, LogLUBy = who,
                });
            foreach (var r in dto.QuarterKPIs ?? new())
                db.MrkCampaignDLQuarterKPIs.Add(new MrkCampaignDLQuarterKPI
                {
                    OrgId = t.OrgId, DealerCode = dealer, MRKCamDLYear = year, MRKCamDLQuarter = quarter,
                    KPICode = (r.KPICode ?? "").Trim(), KPIType = r.KPIType,
                    RegisterStandardPoint = r.RegisterStandardPoint,
                    TotalQtyRegister = r.TotalQtyRegister, TotalQtyActual = r.TotalQtyActual,
                    AvgValQualityActual = r.AvgValQualityActual, ActualPoint = r.ActualPoint,
                    MRKCamDLStatusQKPI = "P", Remark = r.Remark, LogLUDateTime = now, LogLUBy = who,
                });
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                dealer, year, quarter, status = "P",
                registers = (dto.Registers ?? new()).Count, registerDtls = (dto.RegisterDtls ?? new()).Count,
                actuals = (dto.Actuals ?? new()).Count, actualDtls = (dto.ActualDtls ?? new()).Count,
                quarterKPIs = (dto.QuarterKPIs ?? new()).Count,
            });
        }).RequireAuthorization();


        // 🔴 Update CHỈ sửa ba trường; các cột điểm do hệ thống tính nên KHÔNG nhận từ client.
        app.MapPost("/api/mrkcampaigndls/update", async (MrkCampaignDLUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim();
            var year = (dto.MRKCamDLYear ?? "").Trim();
            var quarter = (dto.MRKCamDLQuarter ?? "").Trim();
            var row = await db.MrkCampaignDLs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.DealerCode == dealer && x.MRKCamDLYear == year && x.MRKCamDLQuarter == quarter);
            if (row is null) return Results.NotFound(new { error = $"Không có chiến dịch đại lý {dealer}/{year}/{quarter} (MRK_CampaignDL_CheckDB_MRKCampaignDLNotFound)." });
            if (row.MRKCamDLStatus != "P")
                return Results.BadRequest(new { error = $"Đang {row.MRKCamDLStatus}, chỉ sửa được khi 'P' (MRK_CampaignDL_CheckDB_InvalidMRKCampaignStatusNotMatch)." });

            row.BonusPoint = dto.BonusPoint;
            row.ObligationKPI = dto.ObligationKPI;
            row.KPIRank = dto.KPIRank;
            if (dto.Remark != null) row.Remark = dto.Remark;

            // ===== 🔴 #345 TÍNH LẠI 5 CỘT TỔNG HỢP — port cũ chỉ ghi 3 trường người dùng nhập =====
            // Nguồn `myMRK_CampaignDL_Update` (`BizHTC.Marketing.cs:8365`, bản canonical `.Release.2025`,
            //   md5 giống hệt 2 máy). Năm cột này được ghi bằng **SQL `update … set`** (dạng ghi thứ 4,
            //   lệ #314) nên máy quét đếm theo `["X"] =` **không thấy** — phải grep thêm `t.Col = f.Col`.
            //
            // Nguồn số liệu: `MRK_CampaignDLQuarterKPI` của **đúng** (đại lý, năm, quý), tách theo `KPIType`:
            //   `SalePromotionPoint` = SUM(`ActualPoint`) khi `KPIType = 'SALEPROMOTION'`
            //   `BrandingPoint`      = SUM(`ActualPoint`) khi `KPIType = 'BRANDING'`
            //   `TotalRegisterPoint` = SUM(`RegisterStandardPoint`) — **KHÔNG lọc KPIType** (cả hai loại)
            //   `TotalRealPoint`     = SalePromotion + Branding + **BonusPoint**
            //   `DegreeCompletionKPI`= TotalRealPoint / TotalRegisterPoint
            // ⚠️ `BonusPoint` vừa được người dùng sửa ở ngay trên và là **đầu vào** của `TotalRealPoint`
            //   ⇒ bắt buộc tính lại SAU khi gán, không phải trước.
            var kpis = await db.MrkCampaignDLQuarterKPIs
                .Where(k => k.OrgId == t.OrgId && k.DealerCode == dealer
                    && k.MRKCamDLYear == year && k.MRKCamDLQuarter == quarter)
                .Select(k => new { k.KPIType, k.ActualPoint, k.RegisterStandardPoint }).ToListAsync();

            row.SalePromotionPoint = kpis.Where(k => k.KPIType == "SALEPROMOTION").Sum(k => k.ActualPoint);
            row.BrandingPoint = kpis.Where(k => k.KPIType == "BRANDING").Sum(k => k.ActualPoint);
            row.TotalRegisterPoint = kpis.Sum(k => k.RegisterStandardPoint);
            row.TotalRealPoint = row.SalePromotionPoint + row.BrandingPoint + row.BonusPoint;

            // 🔴 LỆCH CÓ CHỦ ĐÍCH: nguồn chia THẲNG, **không guard mẫu = 0**:
            //   `((f.SalePromotionPoint + f.BrandingPoint + t.BonusPoint) / f.TotalRegisterPoint) DegreeCompletionKPI`
            //   ⇒ đại lý chưa đăng ký điểm nào (`TotalRegisterPoint = 0`) sẽ làm **CẢ CÂU UPDATE ném lỗi**
            //     chia-cho-không, hỏng luôn những đại lý khác trong cùng mẻ. Khác hẳn các tỉ lệ KPI xưởng
            //     dịch vụ (#338) vốn đều có `case when <mẫu> = 0 then 0`.
            //   ⇒ Không bắt chước (lệ #272/#275): trả 0 và **báo cờ** để chỗ đối chiếu biết vì sao web có số
            //     mà WinForm thì lỗi.
            var noRegisterPoint = row.TotalRegisterPoint == 0m;
            row.DegreeCompletionKPI = noRegisterPoint ? 0m : row.TotalRealPoint / row.TotalRegisterPoint;
            row.LUDateTime = DateTime.Now;
            row.LUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.LogLUDateTime = row.LUDateTime.Value; row.LogLUBy = row.LUBy;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                dealer, year, quarter, row.BonusPoint, row.ObligationKPI, row.KPIRank,
                // #345 §12: năm cột tổng hợp vừa tính lại phải NHÌN THẤY ĐƯỢC ở kết quả.
                row.SalePromotionPoint, row.BrandingPoint, row.TotalRegisterPoint,
                row.TotalRealPoint, row.DegreeCompletionKPI,
                // 🔴 Đại lý chưa đăng ký điểm nào: nguồn CHIA CHO 0 ⇒ cả câu update ném lỗi;
                //   web trả 0 và bật cờ này để lệch là lệch nhìn thấy được.
                noRegisterPoint,
                degreeNote = noRegisterPoint
                    ? "TotalRegisterPoint = 0 ⇒ web trả DegreeCompletionKPI = 0; nguồn sẽ LỖI chia-cho-không."
                    : null,
            });
        }).RequireAuthorization();


        // 🔴 Approve đồng bộ trạng thái xuống CẢ NĂM bảng con.
        app.MapPost("/api/mrkcampaigndls/approve", async (MrkCampaignDLKeyDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim();
            var year = (dto.MRKCamDLYear ?? "").Trim();
            var quarter = (dto.MRKCamDLQuarter ?? "").Trim();
            var row = await db.MrkCampaignDLs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.DealerCode == dealer && x.MRKCamDLYear == year && x.MRKCamDLQuarter == quarter);
            if (row is null) return Results.NotFound(new { error = $"Không có chiến dịch đại lý {dealer}/{year}/{quarter} (MRK_CampaignDL_CheckDB_MRKCampaignDLNotFound)." });
            if (row.MRKCamDLStatus != "P")
                return Results.BadRequest(new { error = $"Đang {row.MRKCamDLStatus}, chỉ duyệt được khi 'P' (MRK_CampaignDL_CheckDB_InvalidMRKCampaignStatusNotMatch)." });

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.MRKCamDLStatus = "A"; row.ApproveDateTime = now; row.ApproveBy = who;
            row.LogLUDateTime = now; row.LogLUBy = who;
            var reg = await db.MrkCampaignDLRegisters.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.MRKCamDLYear == year && x.MRKCamDLQuarter == quarter).ToListAsync();
            foreach (var r in reg) { r.MRKCamDLStatusRegister = "A"; r.LogLUDateTime = now; r.LogLUBy = who; }
            var regDtl = await db.MrkCampaignDLRegisterDtls.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.MRKCamDLYear == year && x.MRKCamDLQuarter == quarter).ToListAsync();
            foreach (var r in regDtl) { r.MRKCamDLStatusRegisterDtl = "A"; r.LogLUDateTime = now; r.LogLUBy = who; }
            var act = await db.MrkCampaignDLActuals.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.MRKCamDLYear == year && x.MRKCamDLQuarter == quarter).ToListAsync();
            foreach (var r in act) { r.MRKCamDLStatusActual = "A"; r.LogLUDateTime = now; r.LogLUBy = who; }
            var actDtl = await db.MrkCampaignDLActualDtls.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.MRKCamDLYear == year && x.MRKCamDLQuarter == quarter).ToListAsync();
            foreach (var r in actDtl) { r.MRKCamDLStatusActualDtl = "A"; r.LogLUDateTime = now; r.LogLUBy = who; }
            var qkpi = await db.MrkCampaignDLQuarterKPIs.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.MRKCamDLYear == year && x.MRKCamDLQuarter == quarter).ToListAsync();
            foreach (var r in qkpi) { r.MRKCamDLStatusQKPI = "A"; r.LogLUDateTime = now; r.LogLUBy = who; }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                dealer, year, quarter, status = "A",
                synced = new { registers = reg.Count, registerDtls = regDtl.Count, actuals = act.Count, actualDtls = actDtl.Count, quarterKPIs = qkpi.Count },
            });
        }).RequireAuthorization();


        // ===== Chiến dịch marketing (MRK_Campaign — port 1:1 cụm 3 hàm Get(15916) / Save(16167) /
        // Approve(16628), 2010.HTC BizHTC.Marketing.cs). TWIN: 3/3, cả WS 32-bit lẫn 64-bit. =====
        // 🔴 Hằng trạng thái riêng `TConst.MRKCampaignStatus` (Const.Main.cs:832): chỉ "P" và "A".
        // 🔴 `Save` mang cờ `strFlagIsDelete` (luật C0-centesimusdecimus): "1" thì CHỈ XOÁ; ngược lại UPSERT.
        //    Sửa bản ghi đã có thì nó phải đang "P".
        // 🔴 `Approve` cập nhật CẢ HAI bảng: đầu + đồng bộ `MRKCampaignStatusDetail` từng dòng.
        // ⚠️ Guard `Mst_EvenType_CheckDB` và `Mst_FileType_CheckDB` chưa port — MiniHTC chưa có hai master đó.
        app.MapGet("/api/mrkcampaigns", async (AppDbContext db, ITenantContext t, string? no, string? dealerCode, string? status) =>
        {
            var qy = db.MrkCampaigns.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(no)) qy = qy.Where(x => x.MRKCampaignNo == no);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.MRKCampaignStatus == status);
            var items = await qy.OrderByDescending(x => x.Id).Select(x => new
            {
                x.MRKCampaignNo, x.MRKCampaignName, x.DealerCode, x.EvenType, x.StartDate, x.EndDate,
                x.MRKCampaignStatus, x.Remark, x.CreatedDateTime, x.CreatedBy,
                x.LUDateTime, x.LUBy, x.ApproveDateTime, x.ApproveBy, x.LogLUDateTime, x.LogLUBy,
            }).ToListAsync();
            var nos = items.Select(i => i.MRKCampaignNo).ToList();
            var dtls = await db.MrkCampaignDetails.Where(d => d.OrgId == t.OrgId && nos.Contains(d.MRKCampaignNo))
                .Select(d => new
                {
                    d.MRKCampaignNo, d.FileType, d.FileNameActual, d.FilePath,
                    d.MRKCampaignStatusDetail, d.LUDateTime, d.LUBy, d.LogLUDateTime, d.LogLUBy,
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, items, details = dtls });
        }).RequireAuthorization();


        app.MapPost("/api/mrkcampaigns/save", async (MrkCampaignSaveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = (dto.MRKCampaignNo ?? "").Trim();
            if (no.Length < 1) return Results.BadRequest(new { error = "Số chiến dịch rỗng (MRK_Campaign_Save_InvalidMRKCampaignNo)." });
            var cur = await db.MrkCampaigns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MRKCampaignNo == no);

            // 🔴 Nhánh XOÁ: nguồn không đòi bảng chi tiết; không có bản ghi thì coi là thành công.
            if ((dto.FlagIsDelete ?? "").Trim() == "1")
            {
                if (cur is null) return Results.Ok(new { deleted = 0, no, note = "Không có bản ghi — nguồn coi là thành công." });
                if (cur.MRKCampaignStatus != "P")
                    return Results.BadRequest(new { error = $"Chiến dịch {no} đang {cur.MRKCampaignStatus}, chỉ xoá được khi 'P' (MRK_Campaign_Save_InvalidMRKCampaignStatus)." });
                var curDtls = await db.MrkCampaignDetails.Where(d => d.OrgId == t.OrgId && d.MRKCampaignNo == no).ToListAsync();
                db.MrkCampaignDetails.RemoveRange(curDtls);
                db.MrkCampaigns.Remove(cur);
                await db.SaveChangesAsync();
                return Results.Ok(new { deleted = 1, detailsDeleted = curDtls.Count, no });
            }

            var name = (dto.MRKCampaignName ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim();
            if (name.Length < 1) return Results.BadRequest(new { error = "Tên chiến dịch rỗng." });
            if (dealer.Length < 1) return Results.BadRequest(new { error = "Chưa chọn đại lý." });

            // 1:1 guard: StartDate > EndDate (BizHTC.Marketing.cs:16315-16326)
            if (dto.StartDate.HasValue && dto.EndDate.HasValue && dto.StartDate.Value > dto.EndDate.Value)
                return Results.BadRequest(new { error = "Ngày bắt đầu không được lớn hơn ngày kết thúc (MRK_Campaign_Save_InvalidStartDateAfterEndDate)." });

            // 1:1 guard: TableBlank (BizHTC.Marketing.cs:16396)
            if (dto.Details is null || dto.Details.Count == 0)
                return Results.BadRequest(new { error = "Bảng chi tiết chiến dịch không được rỗng (MRK_Campaign_Save_TableBlank)." });

            var createdAt = DateTime.Now;
            var createdBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (cur is not null)
            {
                if (cur.MRKCampaignStatus != "P")
                    return Results.BadRequest(new { error = $"Chiến dịch {no} đang {cur.MRKCampaignStatus}, chỉ sửa được khi 'P' (MRK_Campaign_Save_InvalidMRKCampaignStatus)." });
                createdAt = cur.CreatedDateTime; createdBy = cur.CreatedBy ?? createdBy;
                db.MrkCampaignDetails.RemoveRange(
                    await db.MrkCampaignDetails.Where(d => d.OrgId == t.OrgId && d.MRKCampaignNo == no).ToListAsync());
                db.MrkCampaigns.Remove(cur);
                await db.SaveChangesAsync();
            }

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            db.MrkCampaigns.Add(new MrkCampaign
            {
                OrgId = t.OrgId, MRKCampaignNo = no, MRKCampaignName = name, DealerCode = dealer,
                EvenType = dto.EvenType, StartDate = dto.StartDate, EndDate = dto.EndDate,
                MRKCampaignStatus = "P", Remark = dto.Remark,
                CreatedDateTime = createdAt, CreatedBy = createdBy,
                LUDateTime = now, LUBy = who, LogLUDateTime = now, LogLUBy = who,
            });
            var files = dto.Details ?? new();
            foreach (var f in files)
                db.MrkCampaignDetails.Add(new MrkCampaignDetail
                {
                    OrgId = t.OrgId, MRKCampaignNo = no,
                    FileType = f.FileType, FileNameActual = f.FileNameActual, FilePath = f.FilePath,
                    MRKCampaignStatusDetail = "P",
                    LUDateTime = now, LUBy = who, LogLUDateTime = now, LogLUBy = who,
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { no, details = files.Count, status = "P" });
        }).RequireAuthorization();


        app.MapPost("/api/mrkcampaigns/approve", async (MrkCampaignKeyDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = (dto.MRKCampaignNo ?? "").Trim();
            var row = await db.MrkCampaigns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MRKCampaignNo == no);
            if (row is null) return Results.NotFound(new { error = $"Không có chiến dịch {no} (MRK_Campaign_CheckDB_MRKCampaignNotFound)." });
            if (row.MRKCampaignStatus != "P")
                return Results.BadRequest(new { error = $"Chiến dịch đang {row.MRKCampaignStatus}, chỉ duyệt được khi 'P' (MRK_Campaign_CheckDB_InvalidMRKCampaignStatusNotMatch)." });

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.MRKCampaignStatus = "A";
            row.ApproveDateTime = now; row.ApproveBy = who; row.LogLUDateTime = now; row.LogLUBy = who;
            var dtls = await db.MrkCampaignDetails.Where(d => d.OrgId == t.OrgId && d.MRKCampaignNo == no).ToListAsync();
            foreach (var d in dtls) { d.MRKCampaignStatusDetail = "A"; d.LogLUDateTime = now; d.LogLUBy = who; }
            await db.SaveChangesAsync();
            return Results.Ok(new { no, status = "A", detailsSynced = dtls.Count });
        }).RequireAuthorization();


        app.MapGet("/api/mrkkpidisbursments", async (AppDbContext db, ITenantContext t, string? year, string? quaterCode, string? dealerCode, string? type) =>
        {
            // #5548
            var qy = db.MrkKpiDisbursments.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(year)) qy = qy.Where(x => x.KPIDisbursmentYear == year);
            if (!string.IsNullOrWhiteSpace(quaterCode)) qy = qy.Where(x => x.QuaterCode == quaterCode);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(type)) qy = qy.Where(x => x.KPIDisbursmentType == type);
            var items = await qy.OrderBy(x => x.KPIDisbursmentYear).ThenBy(x => x.QuaterCode).ThenBy(x => x.DealerCode)
                .Select(x => new
                {
                    x.KPIDisbursmentYear, x.QuaterCode, x.DealerCode, x.KPIDisbursmentType,
                    x.FileNameActual, x.FilePath, x.FlagActive,
                    x.CreatedDateTime, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/mrkkpidisbursments/save", async (MrkKpiDisbursmentSaveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // #5548
            var year = (dto.KPIDisbursmentYear ?? "").Trim();
            var quater = (dto.QuaterCode ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim();
            var type = (dto.KPIDisbursmentType ?? "").Trim();
            if (year.Length < 1) return Results.BadRequest(new { error = "Năm rỗng." });
            if (quater.Length < 1) return Results.BadRequest(new { error = "Mã quý rỗng." });
            if (dealer.Length < 1) return Results.BadRequest(new { error = "Mã đại lý rỗng." });
            // So sánh KHÔNG phân biệt hoa thường, đúng như `StringEqualIgnoreCase` của nguồn.
            var matched = MrkKpiDisbTypes.FirstOrDefault(x => string.Equals(x, type, StringComparison.OrdinalIgnoreCase));
            if (matched is null)
                return Results.BadRequest(new { error = $"Loại KPI/giải ngân không hợp lệ (MRK_KPIDisbursment_Save_InvalidKPIDisburmentType). Cho phép: {string.Join(", ", MrkKpiDisbTypes)}." });

            // Khoá bốn — dùng chung cho cả nhánh xoá lẫn nhánh upsert.
            var old = await db.MrkKpiDisbursments.Where(x => x.OrgId == t.OrgId
                && x.KPIDisbursmentYear == year && x.QuaterCode == quater
                && x.DealerCode == dealer && x.KPIDisbursmentType == matched).ToListAsync();

            var isDelete = (dto.FlagIsDelete ?? "").Trim() == "1"; // TConst.Flag.Yes
            if (isDelete)
            {
                db.MrkKpiDisbursments.RemoveRange(old);
                await db.SaveChangesAsync();
                return Results.Ok(new { deleted = old.Count, year, quater, dealer, type = matched });
            }

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            // Giữ nguyên dấu vết tạo của bản ghi cũ, đúng như nguồn đọc lại CreatedDateTime/CreatedBy trước khi xoá.
            var createdAt = old.Count > 0 ? old[0].CreatedDateTime : now;
            var createdBy = old.Count > 0 ? (old[0].CreatedBy ?? who) : who;
            db.MrkKpiDisbursments.RemoveRange(old);
            db.MrkKpiDisbursments.Add(new MrkKpiDisbursment
            {
                OrgId = t.OrgId, KPIDisbursmentYear = year, QuaterCode = quater,
                DealerCode = dealer, KPIDisbursmentType = matched,
                FileNameActual = dto.FileNameActual, FilePath = dto.FilePath,
                FlagActive = "1", // nguồn luôn ghi Flag.Active khi lưu
                CreatedDateTime = createdAt, CreatedBy = createdBy,
                LogLUDateTime = now, LogLUBy = who,
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { saved = 1, replaced = old.Count, year, quater, dealer, type = matched });
        }).RequireAuthorization();


        // ===== Hạn mức ngân sách marketing theo năm (MRK_ScopeLimit — port 1:1 cụm 4 hàm
        // Get(14570) / Save(14092) / Approve(14808) / Detail_Get(15031), 2010.HTC BizHTC.Marketing.cs).
        // TWIN: 4/4 hàm, cả WS 32-bit lẫn 64-bit. =====
        // 🔴 Cụm này dùng hằng trạng thái RIÊNG `TConst.MRKScopLimitStatus` (tên hằng thiếu chữ e) — chỉ
        //    "P" (chờ duyệt) và "A" (đã duyệt). KHÔNG có "R"/"F"/"M" như cụm chi phí marketing.
        // 🔴 4 QUÝ hạn mức nhưng 6 ĐỢT giải ngân — bất đối xứng đúng theo nghiệp vụ, không phải lỗi.
        //    Tên cột giữ nguyên chính tả nguồn: `Quater` (Quarter) và `Disbursment` (Disbursement).
        app.MapGet("/api/mrkscopelimits", async (AppDbContext db, ITenantContext t, string? no, string? year, string? status) =>
        {
            var qy = db.MrkScopeLimits.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(no)) qy = qy.Where(x => x.MRKScopeLimitNo == no);
            if (!string.IsNullOrWhiteSpace(year)) qy = qy.Where(x => x.MRKScopeLimitYear == year);
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.MRKScopeLimitStatus == status);
            var items = await qy.OrderByDescending(x => x.Id).Select(x => new
            {
                x.MRKScopeLimitNo, x.MRKScopeLimitYear, x.MRKScopeLimitStatus,
                x.CreatedDateTime, x.CreatedBy, x.LUDateTime, x.LUBy,
                x.ApproveDateTime, x.ApproveBy, x.LogLUDateTime, x.LogLUBy,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Tương ứng `MRK_ScopeLimitDetail_Get` — nguồn tách thành hàm đọc riêng cho phần chi tiết.
        app.MapGet("/api/mrkscopelimitdetails", async (AppDbContext db, ITenantContext t, string? no, string? dealerCode) =>
        {
            var qy = db.MrkScopeLimitDetails.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(no)) qy = qy.Where(x => x.MRKScopeLimitNo == no);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode);
            var items = await qy.OrderBy(x => x.DealerCode).Select(d => new
            {
                d.MRKScopeLimitNo, d.DealerCode,
                d.Amount1QuaterScopeLimit, d.Amount2QuaterScopeLimit, d.Amount3QuaterScopeLimit, d.Amount4QuaterScopeLimit,
                d.Amount1DisbursmentCash, d.Amount2DisbursmentCash, d.Amount3DisbursmentCash, d.Amount4DisbursmentCash, d.Amount5DisbursmentCash, d.Amount6DisbursmentCash,
                d.MRKScopeLimitStatusDetail, d.Remark, d.LUDateTime, d.LUBy, d.LogLUDateTime, d.LogLUBy,
                QuaterTotal = d.Amount1QuaterScopeLimit + d.Amount2QuaterScopeLimit + d.Amount3QuaterScopeLimit + d.Amount4QuaterScopeLimit,
                DisbursmentTotal = d.Amount1DisbursmentCash + d.Amount2DisbursmentCash + d.Amount3DisbursmentCash + d.Amount4DisbursmentCash + d.Amount5DisbursmentCash + d.Amount6DisbursmentCash,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // 🔴 Save = XOÁ TRẮNG rồi INSERT lại cả đầu lẫn chi tiết. Bản ghi đã có thì PHẢI đang "P",
        //    và `CreatedDateTime`/`CreatedBy` gốc được GIỮ NGUYÊN (nguồn đọc lại từ DB trước khi xoá).
        app.MapPost("/api/mrkscopelimits/save", async (MrkScopeLimitSaveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = (dto.MRKScopeLimitNo ?? "").Trim();
            var year = (dto.MRKScopeLimitYear ?? "").Trim();
            if (no.Length < 1) return Results.BadRequest(new { error = "Số hạn mức rỗng (MRK_ScopeLimit_Save_InvalidMRKScopeLimitNo)." });
            if (year.Length < 1) return Results.BadRequest(new { error = "Năm hạn mức rỗng (MRK_ScopeLimit_Save_InvalidMRKScopeLimitYear)." });
            // 🔴 Cờ `FlagIsDelete` của nguồn (`strFlagIsDelete == "1"`): CHỈ XOÁ, không đòi bảng chi tiết.
            // Bản ghi không tồn tại thì nguồn `goto MyCodeLabel_Done` — coi là THÀNH CÔNG, không báo lỗi.
            if ((dto.FlagIsDelete ?? "").Trim() == "1")
            {
                var cur = await db.MrkScopeLimits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MRKScopeLimitNo == no);
                if (cur is null) return Results.Ok(new { deleted = 0, no, note = "Không có bản ghi — nguồn coi là thành công." });
                if (cur.MRKScopeLimitStatus != "P")
                    return Results.BadRequest(new { error = $"Hạn mức {no} đang {cur.MRKScopeLimitStatus}, chỉ xoá được khi 'P' (MRK_ScopeLimit_Save_InvalidMRKScopeLimitStatus)." });
                var curDtls = await db.MrkScopeLimitDetails.Where(d => d.OrgId == t.OrgId && d.MRKScopeLimitNo == no).ToListAsync();
                db.MrkScopeLimitDetails.RemoveRange(curDtls);
                db.MrkScopeLimits.Remove(cur);
                await db.SaveChangesAsync();
                return Results.Ok(new { deleted = 1, detailsDeleted = curDtls.Count, no });
            }

            var rows = (dto.Details ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DealerCode)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Bảng chi tiết rỗng (MRK_ScopeLimit_Save_TableBlank)." });

            var seen = new HashSet<string>();
            foreach (var r in rows)
            {
                if (!seen.Add(r.DealerCode!.Trim()))
                    return Results.BadRequest(new { error = $"Đại lý {r.DealerCode} bị lặp trong bảng chi tiết." });
                // Guard nguồn: cả 10 số tiền đều không được âm (một mã lỗi chung).
                if (r.Amount1QuaterScopeLimit < 0m || r.Amount2QuaterScopeLimit < 0m || r.Amount3QuaterScopeLimit < 0m || r.Amount4QuaterScopeLimit < 0m || r.Amount1DisbursmentCash < 0m || r.Amount2DisbursmentCash < 0m || r.Amount3DisbursmentCash < 0m || r.Amount4DisbursmentCash < 0m || r.Amount5DisbursmentCash < 0m || r.Amount6DisbursmentCash < 0m)
                    return Results.BadRequest(new { error = $"Đại lý {r.DealerCode}: có số tiền âm (MRK_ScopeLimit_Save_InvalidAmount)." });
            }

            var old = await db.MrkScopeLimits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MRKScopeLimitNo == no);
            var createdAt = DateTime.Now;
            var createdBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (old is not null)
            {
                if (old.MRKScopeLimitStatus != "P")
                    return Results.BadRequest(new { error = $"Hạn mức {no} đang {old.MRKScopeLimitStatus}, chỉ sửa được khi 'P' (MRK_ScopeLimit_Save_InvalidMRKScopeLimitStatus)." });
                // Giữ nguyên dấu vết tạo ban đầu.
                createdAt = old.CreatedDateTime; createdBy = old.CreatedBy ?? createdBy;
                db.MrkScopeLimitDetails.RemoveRange(
                    await db.MrkScopeLimitDetails.Where(d => d.OrgId == t.OrgId && d.MRKScopeLimitNo == no).ToListAsync());
                db.MrkScopeLimits.Remove(old);
                await db.SaveChangesAsync();
            }

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            db.MrkScopeLimits.Add(new MrkScopeLimit
            {
                OrgId = t.OrgId, MRKScopeLimitNo = no, MRKScopeLimitYear = year, MRKScopeLimitStatus = "P",
                CreatedDateTime = createdAt, CreatedBy = createdBy,
                LUDateTime = now, LUBy = who, LogLUDateTime = now, LogLUBy = who,
            });
            foreach (var r in rows)
                db.MrkScopeLimitDetails.Add(new MrkScopeLimitDetail
                {
                    OrgId = t.OrgId, MRKScopeLimitNo = no, DealerCode = r.DealerCode!.Trim(),
                    Amount1QuaterScopeLimit = r.Amount1QuaterScopeLimit ?? 0m, Amount2QuaterScopeLimit = r.Amount2QuaterScopeLimit ?? 0m, Amount3QuaterScopeLimit = r.Amount3QuaterScopeLimit ?? 0m, Amount4QuaterScopeLimit = r.Amount4QuaterScopeLimit ?? 0m,
                    Amount1DisbursmentCash = r.Amount1DisbursmentCash ?? 0m, Amount2DisbursmentCash = r.Amount2DisbursmentCash ?? 0m, Amount3DisbursmentCash = r.Amount3DisbursmentCash ?? 0m, Amount4DisbursmentCash = r.Amount4DisbursmentCash ?? 0m, Amount5DisbursmentCash = r.Amount5DisbursmentCash ?? 0m, Amount6DisbursmentCash = r.Amount6DisbursmentCash ?? 0m,
                    MRKScopeLimitStatusDetail = "P", Remark = r.Remark,
                    LUDateTime = now, LUBy = who, LogLUDateTime = now, LogLUBy = who,
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { no, year, details = rows.Count, status = "P" });
        }).RequireAuthorization();


        // 🔴 Duyệt cập nhật CẢ HAI bảng: phần đầu và đồng bộ xuống MRKScopeLimitStatusDetail của từng dòng.
        app.MapPost("/api/mrkscopelimits/approve", async (MrkScopeLimitKeyDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = (dto.MRKScopeLimitNo ?? "").Trim();
            var row = await db.MrkScopeLimits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MRKScopeLimitNo == no);
            if (row is null) return Results.NotFound(new { error = $"Không có hạn mức {no} (MRK_ScopeLimit_CheckDB_MRKScopeLimitNotFound)." });
            if (row.MRKScopeLimitStatus != "P")
                return Results.BadRequest(new { error = $"Hạn mức đang {row.MRKScopeLimitStatus}, chỉ duyệt được khi 'P' (MRK_ScopeLimit_CheckDB_InvalidMRKScopeLimitStatusNotMatch)." });

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.MRKScopeLimitStatus = "A";
            row.ApproveDateTime = now; row.ApproveBy = who;
            row.LogLUDateTime = now; row.LogLUBy = who;
            var dtls = await db.MrkScopeLimitDetails.Where(d => d.OrgId == t.OrgId && d.MRKScopeLimitNo == no).ToListAsync();
            foreach (var d in dtls) { d.MRKScopeLimitStatusDetail = "A"; d.LogLUDateTime = now; d.LogLUBy = who; }
            await db.SaveChangesAsync();
            return Results.Ok(new { no, status = "A", detailsSynced = dtls.Count });
        }).RequireAuthorization();


        app.MapGet("/api/mktfeeattaches", async (AppDbContext db, ITenantContext t, string? feeCode, string? activityCode, string? fileAttachType) =>
        {
            // #5530
            var qy = db.MktFeeDetailAttaches.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(feeCode)) qy = qy.Where(x => x.MKTFeeCode == feeCode);
            if (!string.IsNullOrWhiteSpace(activityCode)) qy = qy.Where(x => x.MKTActivityCode == activityCode);
            if (!string.IsNullOrWhiteSpace(fileAttachType)) qy = qy.Where(x => x.FileAttachType == fileAttachType.Trim().ToUpperInvariant());
            var items = await qy.OrderBy(x => x.FileAttachType).ThenBy(x => x.Idx).Select(x => new
            {
                x.MKTFeeCode, x.MKTActivityCode, x.FileAttachType, x.Idx,
                x.FilePath, x.FileDesc, x.FileType, x.LogLUDateTime, x.LogLUBy,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Nộp hồ sơ MỘT loại: thay thế trọn bộ file của đúng loại đó.
        app.MapPost("/api/mktfeeattaches/save", async (MktFeeAttachSaveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // #5530
            var code = (dto.MKTFeeCode ?? "").Trim();
            var act = (dto.MKTActivityCode ?? "").Trim();
            var kind = (dto.FileAttachType ?? "").Trim().ToUpperInvariant();
            if (!MktAttachTypes.Contains(kind))
                return Results.BadRequest(new { error = $"Loại hồ sơ không hợp lệ. Cho phép: {string.Join(", ", MktAttachTypes)}." });

            var fee = await db.MktFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code);
            if (fee is null) return Results.NotFound(new { error = $"Không có phiếu {code}." });
            if (fee.MKTStatus != "P" && fee.MKTStatus != "A")
                return Results.BadRequest(new { error = $"Phiếu đang {fee.MKTStatus}, chỉ nộp hồ sơ khi 'P' hoặc 'A'." });
            var row = await db.MktFeeDetails.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.MKTFeeCode == code && d.MKTActivityCode == act);
            if (row is null) return Results.NotFound(new { error = $"Phiếu {code} không có dòng {act}." });
            if (row.MKTFeeDetailStatus != "P" && row.MKTFeeDetailStatus != "A")
                return Results.BadRequest(new { error = $"Dòng đang {row.MKTFeeDetailStatus}, chỉ nộp hồ sơ khi 'P' hoặc 'A'." });

            var files = (dto.Files ?? new()).ToList();
            // 🔴 Guard nguồn: loại hồ sơ đã được duyệt thì không nộp lại được nữa.
            var curStatus = kind switch
            {
                "DESIGNIMAGE" => row.StatusDesignImage,
                "ACTUALIMAGE" => row.StatusActualImage,
                "CONTRACT" => row.StatusContract,
                _ => row.StatusInvoice,
            };
            if (files.Count > 0 && curStatus == "A")
                return Results.BadRequest(new { error = "Hồ sơ loại này đã được duyệt, không nộp lại được." });

            var seen = new HashSet<string>();
            foreach (var f in files)
            {
                if (string.IsNullOrWhiteSpace(f.FilePath)) return Results.BadRequest(new { error = "Có file thiếu đường dẫn." });
                if (!seen.Add($"|{code}||{act}||{kind}||{f.Idx}|"))
                    return Results.BadRequest(new { error = $"Số thứ tự file {f.Idx} bị lặp trong loại {kind}." });
            }

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            // Xoá rồi chèn lại — CHỈ đúng loại hồ sơ này.
            var old = await db.MktFeeDetailAttaches
                .Where(x => x.OrgId == t.OrgId && x.MKTFeeCode == code && x.MKTActivityCode == act && x.FileAttachType == kind)
                .ToListAsync();
            db.MktFeeDetailAttaches.RemoveRange(old);
            foreach (var f in files)
                db.MktFeeDetailAttaches.Add(new MktFeeDetailAttach
                {
                    OrgId = t.OrgId, MKTFeeCode = code, MKTActivityCode = act, FileAttachType = kind,
                    Idx = f.Idx ?? 0, FilePath = f.FilePath!.Trim(), FileDesc = f.FileDesc, FileType = f.FileType,
                    LogLUDateTime = now, LogLUBy = who,
                });

            // Có nộp file thì trạng thái loại đó về "P" kèm ghi chú của đại lý.
            if (files.Count > 0)
                switch (kind)
                {
                    case "DESIGNIMAGE": row.StatusDesignImage = "P"; row.RemarkDlrDesignImage = dto.RemarkDlr; break;
                    case "ACTUALIMAGE": row.StatusActualImage = "P"; row.RemarkDlrActualImage = dto.RemarkDlr; break;
                    case "CONTRACT": row.StatusContract = "P"; row.RemarkDlrContract = dto.RemarkDlr; break;
                    default: row.StatusInvoice = "P"; row.RemarkDlrInvoice = dto.RemarkDlr; break;
                }
            row.LogLUDateTime = now; row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { code, act, kind, removed = old.Count, saved = files.Count });
        }).RequireAuthorization();


        // Duyệt / trả lại hồ sơ một loại. 🔴 TRẢ LẠI ghi "M" (Modify), KHÔNG phải "R".
        app.MapPost("/api/mktfeeattaches/approve", async (MktFeeAttachDecisionDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await MktAttachDecide(dto, "A", db, t, user)).RequireAuthorization();


        app.MapPost("/api/mktfeeattaches/reject", async (MktFeeAttachDecisionDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await MktAttachDecide(dto, "M", db, t, user)).RequireAuthorization();


        // ===== Dòng chi phí marketing (MKT_MarketingFeeDetail — port 1:1 cụm 6 hàm
        // Create(4157) / Update(3858) / UpdateHTCLimit(3608) / Approved(4555) / Rejected(4696) / Delete(4400),
        // 2010.HTC BizHTC.Marketing.cs). TWIN: 6/6 hàm, cả WS 32-bit lẫn 64-bit. =====
        // 🔴 Trạng thái PHIẾU mà mỗi lệnh đòi hỏi KHÁC NHAU, đọc kỹ kẻo port lẫn:
        //    · Create / Update / Delete dòng: phiếu ở **"P" HOẶC "A"** (vẫn thêm/sửa/xoá được sau khi phiếu đã duyệt);
        //    · Approved / Rejected / UpdateHTCLimit: phiếu phải **"A"**.
        //    Còn TRẠNG THÁI DÒNG thì: Create/Update/Delete/Approved/Rejected đòi dòng **"P"**;
        //    riêng UpdateHTCLimit đòi dòng **"A"**.
        // 🔴 Approved và Rejected ghi CHUNG hai cột `ApprovedDetailDate`/`ApprovedDetailBy` — cột tên "Approved"
        //    nhưng cũng lưu dấu vết TỪ CHỐI. Đừng suy trạng thái từ việc hai cột này có giá trị.
        // ⚠️ Xem `### C0-bug7`: cả Approved lẫn Rejected của nguồn gán `LogLUDateTime = strPartnerUserCode`
        //    (ghi MÃ NGƯỜI DÙNG vào cột NGÀY GIỜ). Port ghi đúng thời gian, không nhân bản lỗi.
        app.MapPost("/api/mktfeedetails/create", async (MktFeeDetailCreateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.MKTFeeCode ?? "").Trim();
            var act = (dto.MKTActivityCode ?? "").Trim();
            var fee = await db.MktFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code);
            if (fee is null) return Results.NotFound(new { error = $"Không có phiếu {code} (MKT_MarketingFee_CheckDB_MKT_MarketingFeeNotFound)." });
            // Nguồn: strMKTStatusListToCheck = "P,A" — thêm dòng được cả khi phiếu ĐÃ duyệt.
            if (fee.MKTStatus != "P" && fee.MKTStatus != "A")
                return Results.BadRequest(new { error = $"Phiếu đang {fee.MKTStatus}, chỉ thêm dòng khi 'P' hoặc 'A' (MKT_MarketingFee_CheckDB_MKTStatusNotMatched)." });
            if (dto.Qty is null) return Results.BadRequest(new { error = "Số lượng rỗng (MKT_MarketingFeeDetailUpdate_InvalidQty)." });
            if (dto.Qty < 0) return Results.BadRequest(new { error = "Số lượng < 0 (MKT_MarketingFeeDetailUpdate_InvalidQty01)." });
            if (dto.Qty == 0) return Results.BadRequest(new { error = "Số lượng phải > 0 (MKT_MarketingFeeDetailUpdate_InvalidQty01)." });
            if (dto.Price is null) return Results.BadRequest(new { error = "Đơn giá rỗng (MKT_MarketingFeeDetailUpdate_InvalidPrice)." });
            if (dto.Price < 0m) return Results.BadRequest(new { error = "Đơn giá < 0 (MKT_MarketingFeeDetailUpdate_InvalidPrice01)." });
            if (dto.Price == 0m) return Results.BadRequest(new { error = "Đơn giá phải > 0." });
            if (!await db.MktActivities.AnyAsync(x => x.OrgId == t.OrgId && x.MKTActivityCode == act && x.FlagActive == "1"))
                return Results.BadRequest(new { error = $"Hoạt động {act} không tồn tại hoặc đã ngưng." });
            if (await db.MktFeeDetails.AnyAsync(d => d.OrgId == t.OrgId && d.MKTFeeCode == code && d.MKTActivityCode == act))
                return Results.BadRequest(new { error = $"Phiếu {code} đã có dòng cho hoạt động {act} (MKT_MarketingFeeDetail_CheckDB_MKTFeeDetailExist)." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            db.MktFeeDetails.Add(new MktFeeDetail
            {
                OrgId = t.OrgId, MKTFeeCode = code, MKTActivityCode = act,
                Qty = dto.Qty!.Value, Price = dto.Price!.Value, Remark = dto.Remark,
                MKTFeeDetailStatus = "P", LogLUDateTime = DateTime.Now, LogLUBy = who,
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { code, act, mktFeeDetailStatus = "P" });
        }).RequireAuthorization();


        app.MapPost("/api/mktfeedetails/update", async (MktFeeDetailUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.MKTFeeCode ?? "").Trim();
            var act = (dto.MKTActivityCode ?? "").Trim();
            var fee = await db.MktFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code);
            if (fee is null) return Results.NotFound(new { error = $"Không có phiếu {code} (MKT_MarketingFee_CheckDB_MKT_MarketingFeeNotFound)." });
            if (fee.MKTStatus != "P" && fee.MKTStatus != "A")
                return Results.BadRequest(new { error = $"Phiếu đang {fee.MKTStatus}, chỉ sửa dòng khi 'P' hoặc 'A' (MKT_MarketingFee_CheckDB_MKTStatusNotMatched)." });
            var row = await db.MktFeeDetails.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.MKTFeeCode == code && d.MKTActivityCode == act);
            if (row is null) return Results.NotFound(new { error = $"Phiếu {code} không có dòng {act} (MKT_MarketingFeeDetail_CheckDB_MKTFeeDetailNotFound)." });
            if (row.MKTFeeDetailStatus != "P")
                return Results.BadRequest(new { error = $"Dòng đang {row.MKTFeeDetailStatus}, chỉ sửa được khi 'P' (MKT_MarketingFeeDetail_CheckDB_MKTFeeDetaukStatusNotMatched)." });
            if (dto.Qty is null) return Results.BadRequest(new { error = "Số lượng rỗng (MKT_MarketingFeeDetailUpdate_InvalidQty)." });
            if (dto.Qty < 0) return Results.BadRequest(new { error = "Số lượng < 0 (MKT_MarketingFeeDetailUpdate_InvalidQty01)." });
            if (dto.Qty == 0) return Results.BadRequest(new { error = "Số lượng phải > 0 (MKT_MarketingFeeDetailUpdate_InvalidQty01)." });
            if (dto.Price is null) return Results.BadRequest(new { error = "Đơn giá rỗng (MKT_MarketingFeeDetailUpdate_InvalidPrice)." });
            if (dto.Price < 0m) return Results.BadRequest(new { error = "Đơn giá < 0 (MKT_MarketingFeeDetailUpdate_InvalidPrice01)." });
            if (dto.Price == 0m) return Results.BadRequest(new { error = "Đơn giá phải > 0." });

            row.Qty = dto.Qty!.Value; row.Price = dto.Price!.Value; row.Remark = dto.Remark;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { code, act, row.Qty, row.Price });
        }).RequireAuthorization();


        // 🔴 Nhập TIỀN HTC HỖ TRỢ: nguồn chỉ cho khi phiếu "A", dòng "A", VÀ — nếu số tiền > 0 — bắt buộc
        //    đã có file đính kèm loại HOÁ ĐƠN với `StatusInvoice = "A"`. Số tiền = 0 thì không đòi hồ sơ.
        app.MapPost("/api/mktfeedetails/updatehtclimit", async (MktFeeDetailLimitDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.MKTFeeCode ?? "").Trim();
            var act = (dto.MKTActivityCode ?? "").Trim();
            var fee = await db.MktFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code);
            if (fee is null) return Results.NotFound(new { error = $"Không có phiếu {code} (MKT_MarketingFee_CheckDB_MKT_MarketingFeeNotFound)." });
            if (fee.MKTStatus != "A") return Results.BadRequest(new { error = $"Phiếu đang {fee.MKTStatus}, chỉ nhập tiền hỗ trợ khi phiếu 'A' (MKT_MarketingFee_CheckDB_MKTStatusNotMatched)." });
            var row = await db.MktFeeDetails.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.MKTFeeCode == code && d.MKTActivityCode == act);
            if (row is null) return Results.NotFound(new { error = $"Phiếu {code} không có dòng {act} (MKT_MarketingFeeDetail_CheckDB_MKTFeeDetailNotFound)." });
            if (row.MKTFeeDetailStatus != "A") return Results.BadRequest(new { error = $"Dòng đang {row.MKTFeeDetailStatus}, chỉ nhập tiền hỗ trợ khi dòng 'A' (MKT_MarketingFeeDetail_CheckDB_MKTFeeDetailStatusNotMatched)." });

            if (dto.TotalHTCSuport < 0m)
                return Results.BadRequest(new { error = "Tiền hỗ trợ không được âm (MKT_MarketingFeeDetailUpdateHTCLimit_InvalidPrice01)." });
            var total = dto.TotalHTCSuport ?? 0m;
            if (total > 0m && row.StatusInvoice != "A")
                return Results.BadRequest(new { error = "Chỉ nhập được tiền hỗ trợ khi hoá đơn đính kèm đã được duyệt (MKT_MarketingFeeDetailUpdateHTCLimit_InvalidTotalHTCSuport_StatusInvoiceNotMatch)." });
            row.TotalHTCSuport = total;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { code, act, row.TotalHTCSuport });
        }).RequireAuthorization();


        // Duyệt / từ chối MỘT dòng. Nguồn tách thành hai hàm riêng nhưng thân giống hệt, chỉ khác giá trị đích.
        app.MapPost("/api/mktfeedetails/approve", async (MktFeeDetailKeyDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await MktFeeDetailSetStatus(dto, "A", db, t, user)).RequireAuthorization();


        app.MapPost("/api/mktfeedetails/reject", async (MktFeeDetailKeyDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await MktFeeDetailSetStatus(dto, "R", db, t, user)).RequireAuthorization();


        app.MapPost("/api/mktfeedetails/delete", async (MktFeeDetailKeyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.MKTFeeCode ?? "").Trim();
            var act = (dto.MKTActivityCode ?? "").Trim();
            var fee = await db.MktFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code);
            if (fee is null) return Results.NotFound(new { error = $"Không có phiếu {code} (MKT_MarketingFee_CheckDB_MKT_MarketingFeeNotFound)." });
            if (fee.MKTStatus != "P" && fee.MKTStatus != "A")
                return Results.BadRequest(new { error = $"Phiếu đang {fee.MKTStatus}, chỉ xoá dòng khi 'P' hoặc 'A' (MKT_MarketingFee_CheckDB_MKTStatusNotMatched)." });
            var row = await db.MktFeeDetails.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.MKTFeeCode == code && d.MKTActivityCode == act);
            if (row is null) return Results.NotFound(new { error = $"Phiếu {code} không có dòng {act} (MKT_MarketingFeeDetail_CheckDB_MKTFeeDetailNotFound)." });
            if (row.MKTFeeDetailStatus != "P")
                return Results.BadRequest(new { error = $"Dòng đang {row.MKTFeeDetailStatus}, chỉ xoá được khi 'P' (MKT_MarketingFeeDetailDelete_InvalidStatus)." });
            var attaches = await db.MktFeeDetailAttaches.Where(a => a.OrgId == t.OrgId && a.MKTFeeCode == code && a.MKTActivityCode == act).ToListAsync();
            db.MktFeeDetailAttaches.RemoveRange(attaches);
            db.MktFeeDetails.Remove(row); // nguồn XOÁ THẬT
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = $"{code}/{act}" });
        }).RequireAuthorization();


        // ===== Phiếu chi phí marketing (MKT_MarketingFee — port 1:1 cụm 7 hàm
        // Get/Create/Update/Finished/Delete/ForceDelete/Approve_New20181115, 2010.HTC BizHTC.Marketing.cs
        // 6764 / 6259 / 6582 / 2981 / 7037 / 7235 / 7395). TWIN: 7/7 hàm, cả WS 32-bit lẫn 64-bit. =====
        // 🔴 Vòng đời MKTStatus: "P" tạo → "A" duyệt / "R" từ chối → "F" kết thúc.
        // 🔴 HAI cách xoá KHÁC HẲN: Delete chỉ khi "P" (và chặn nếu có dòng đã "A");
        //    ForceDelete chỉ khi "A", có RBAC CheckHTCDirect, và xoá dây chuyền Attach + Detail trước.
        app.MapGet("/api/mktfees", async (AppDbContext db, ITenantContext t, string? feeCode, string? dealerCode, string? mktStatus) =>
        {
            var qy = db.MktFees.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(feeCode)) qy = qy.Where(x => x.MKTFeeCode == feeCode);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(mktStatus)) qy = qy.Where(x => x.MKTStatus == mktStatus);
            var items = await qy.OrderByDescending(x => x.Id).Select(x => new
            {
                x.MKTFeeCode, x.MKTFeeName, x.DealerCode, x.DateStart, x.DateEnd, x.Remark, x.MKTStatus,
                x.ApprovedDate, x.ApprovedBy, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
            }).ToListAsync();
            var codes = items.Select(i => i.MKTFeeCode).ToList();
            var dtls = await db.MktFeeDetails.Where(d => d.OrgId == t.OrgId && codes.Contains(d.MKTFeeCode))
                .Select(d => new
                {
                    d.MKTFeeCode, d.MKTActivityCode, d.Qty, d.Price, d.Remark, d.MKTFeeDetailStatus,
                    d.StatusDesignImage, d.StatusActualImage, d.StatusContract, d.StatusInvoice,
                    d.TotalHTCSuport, d.ApprovedDetailDate, d.ApprovedDetailBy, d.LogLUDateTime, d.LogLUBy,
                    d.RemarkDlrDesignImage, d.RemarkHTCDesignImage, d.ApprovedDateDesignImage, d.ApprovedByDesignImage,
                    d.RemarkDlrActualImage, d.RemarkHTCActualImage, d.ApprovedDateActualImage, d.ApprovedByActualImage,
                    d.RemarkDlrContract, d.RemarkHTCContract, d.ApprovedDateContract, d.ApprovedByContract,
                    d.RemarkDlrInvoice, d.RemarkHTCInvoice, d.ApprovedDateInvoice, d.ApprovedByInvoice,
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, items, details = dtls });
        }).RequireAuthorization();


        app.MapPost("/api/mktfees/create", async (MktFeeCreateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.MKTFeeCode ?? "").Trim();
            var name = (dto.MKTFeeName ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim();
            if (code.Length < 1) return Results.BadRequest(new { error = "Mã phiếu chi phí rỗng (MKT_MarketingFeeCreate_InvalidMKTFeeCode)." });
            if (await db.MktFees.AnyAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code))
                return Results.BadRequest(new { error = $"Phiếu {code} đã tồn tại (MKT_MarketingFee_CheckDB_MKT_MarketingFeeExist)." });
            if (name.Length < 1) return Results.BadRequest(new { error = "Tên phiếu chi phí rỗng (MKT_MarketingFeeCreate_InvalidMKTFeeName)." });
            if (dealer.Length < 1) return Results.BadRequest(new { error = "Chưa chọn đại lý." });
            // 🔴 #B213 VÁ GUARD NGÀY theo nguồn `MKT_MarketingFeeCreate_New20181115`
            //   (`BizHTC.Marketing.cs:6259`, 3B `6259,6581 / 4b5006d5ff4d9ac4a45e12796e914389`, khớp cả 2 máy):
            //   `if (Convert.ToDateTime(strDateStart).Date > Convert.ToDateTime(strDateEnd).Date)
            //       throw …_InvalidDate;`
            //   ⇒ Ngày bắt đầu **không được sau** ngày kết thúc. Bản port trước **thiếu hẳn** guard này ⇒ tạo
            //     được phiếu chi phí có kỳ **ngược**, mọi báo cáo cộng theo kỳ sẽ **bỏ sót** phiếu đó.
            //   ⚠️ Nguồn so **theo NGÀY** (`.Date`), nên `Start == End` (cùng ngày) là **hợp lệ**.
            if (dto.DateStart is not null && dto.DateEnd is not null
                && dto.DateStart.Value.Date > dto.DateEnd.Value.Date)
                return Results.BadRequest(new
                {
                    error = "MKT_MarketingFeeCreate_InvalidDate",
                    check = new { dto.DateStart, dto.DateEnd },
                    note = "Nguon: if (Convert.ToDateTime(strDateStart).Date > Convert.ToDateTime(strDateEnd).Date) throw _InvalidDate. So THEO NGAY nen Start == End la HOP LE."
                });

            var rows = dto.Details ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Bảng chi tiết rỗng (MKT_MarketingFeeCreate_TableMKTFeeDetailBeBlank)." });
            // Nguồn dựng khoá "|MKTFeeCode||MKTActivityCode|" để bắt TRÙNG ngay trong bảng đầu vào.
            var seen = new HashSet<string>();
            foreach (var r in rows)
            {
                var act = (r.MKTActivityCode ?? "").Trim();
                if (!seen.Add($"|{code}||{act}|"))
                    return Results.BadRequest(new { error = $"Hoạt động {act} bị lặp trong phiếu (MKT_MarketingFeeCreate_DuplicateKeyMKTFeeDetail)." });
                if (r.Qty is null) return Results.BadRequest(new { error = $"Hoạt động {act}: Số lượng rỗng (MKT_MarketingFeeCreate_InvalidMKTFeeDetailQty)." });
                if (r.Qty <= 0) return Results.BadRequest(new { error = $"Hoạt động {act}: Số lượng phải > 0 (MKT_MarketingFeeCreate_InvalidMKTFeeDetailQty1)." });
                if (r.Price is null) return Results.BadRequest(new { error = $"Hoạt động {act}: Đơn giá rỗng (MKT_MarketingFeeCreate_InvalidMKTFeeDetailPrice)." });
                if (r.Price < 0m) return Results.BadRequest(new { error = $"Hoạt động {act}: Đơn giá phải >= 0 (MKT_MarketingFeeCreate_InvalidMKTFeeDetailPrice1)." });
                // Guard nguồn: hoạt động phải tồn tại VÀ đang Active ("1").
                var ok = await db.MktActivities.AnyAsync(x => x.OrgId == t.OrgId && x.MKTActivityCode == act && x.FlagActive == "1");
                if (!ok) return Results.BadRequest(new { error = $"Hoạt động {act} không tồn tại hoặc đã ngưng." });
            }

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            db.MktFees.Add(new MktFee
            {
                OrgId = t.OrgId, MKTFeeCode = code, MKTFeeName = name, DealerCode = dealer,
                DateStart = dto.DateStart, DateEnd = dto.DateEnd, Remark = dto.Remark,
                MKTStatus = "P", CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who,
            });
            foreach (var r in rows)
                db.MktFeeDetails.Add(new MktFeeDetail
                {
                    OrgId = t.OrgId, MKTFeeCode = code, MKTActivityCode = r.MKTActivityCode!.Trim(),
                    Qty = r.Qty!.Value, Price = r.Price!.Value, Remark = r.Remark,
                    MKTFeeDetailStatus = "P", LogLUDateTime = now, LogLUBy = who,
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { code, details = rows.Count, mktStatus = "P" });
        }).RequireAuthorization();


        // Sửa phần đầu: nguồn chỉ cho khi phiếu còn "P", và luôn ghi 4 cột Name/DateStart/DateEnd/Remark.
        app.MapPost("/api/mktfees/update", async (MktFeeUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.MKTFeeCode ?? "").Trim();
            var row = await db.MktFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code);
            if (row is null) return Results.NotFound(new { error = $"Không có phiếu {code} (MKT_MarketingFee_CheckDB_MKT_MarketingFeeNotFound)." });
            if (row.MKTStatus != "P") return Results.BadRequest(new { error = $"Phiếu đang {row.MKTStatus}, chỉ sửa được khi 'P' (MKT_MarketingFee_CheckDB_MKTStatusNotMatched)." });
            var name = (dto.MKTFeeName ?? "").Trim();
            if (name.Length < 1) return Results.BadRequest(new { error = "Tên phiếu chi phí rỗng (MKT_MarketingFeeUpdate_InvalidMKTFeeName)." });
            if (dto.DateStart is not null && dto.DateEnd is not null
                && dto.DateStart.Value.Date > dto.DateEnd.Value.Date)
                return Results.BadRequest(new
                {
                    error = "MKT_MarketingFeeUpdate_InvalidDate",
                    check = new { dto.DateStart, dto.DateEnd },
                    note = "Nguon: if (Convert.ToDateTime(strDateStart).Date > Convert.ToDateTime(strDateEnd).Date) throw _InvalidDate."
                });
            row.MKTFeeName = name; row.DateStart = dto.DateStart; row.DateEnd = dto.DateEnd; row.Remark = dto.Remark;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.MKTFeeCode, row.MKTStatus });
        }).RequireAuthorization();


        // Duyệt / từ chối: nguồn dùng CHUNG một hàm, cờ `bApprove` quyết định "A" hay "R".
        app.MapPost("/api/mktfees/approve", async (MktFeeApproveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.MKTFeeCode ?? "").Trim();
            var row = await db.MktFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code);
            if (row is null) return Results.NotFound(new { error = $"Không có phiếu {code} (MKT_MarketingFee_CheckDB_MKT_MarketingFeeNotFound)." });
            if (row.MKTStatus != "P") return Results.BadRequest(new { error = $"Phiếu đang {row.MKTStatus}, chỉ duyệt được khi 'P' (MKT_MarketingFee_CheckDB_MKTStatusNotMatched)." });
            var dtls = await db.MktFeeDetails.Where(d => d.OrgId == t.OrgId && d.MKTFeeCode == code).AsNoTracking().ToListAsync();
            // Guard nguồn: mọi dòng chi tiết phải còn "P" (dòng để trống trạng thái thì bỏ qua).
            var bad = dtls.Where(d => !string.IsNullOrWhiteSpace(d.MKTFeeDetailStatus) && d.MKTFeeDetailStatus != "P")
                          .Select(d => d.MKTActivityCode).ToList();
            if (bad.Count > 0) return Results.BadRequest(new { error = $"Dòng chi tiết không ở 'P' (MKT_MarketingFeeApprove_InvalidMKTFeeDetailStatus): {string.Join(", ", bad.Take(10))}." });

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.MKTStatus = dto.Approve == false ? "R" : "A";
            row.ApprovedDate = now; row.ApprovedBy = who; row.LogLUDateTime = now; row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.MKTFeeCode, row.MKTStatus });
        }).RequireAuthorization();


        // Kết thúc phiếu: "A" → "F".
        // 🔴 C0-bug6 — nguồn viết guard "A hoặc R" thành `!= "A" || != "R"`, biểu thức LUÔN ĐÚNG nên hàm
        //    Finished của legacy không bao giờ chạy lọt. Ở đây port theo **Ý ĐỊNH ghi trong comment nguồn**
        //    ("Check tất cả HĐ trạng thái là A hoặc R") — tức `&&`. Khác biệt có chủ đích, đã ghi sổ để người quyết.
        app.MapPost("/api/mktfees/finish", async (MktFeeKeyDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.MKTFeeCode ?? "").Trim();
            var row = await db.MktFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code);
            if (row is null) return Results.NotFound(new { error = $"Không có phiếu {code} (MKT_MarketingFee_CheckDB_MKT_MarketingFeeNotFound)." });
            if (row.MKTStatus != "A") return Results.BadRequest(new { error = $"Phiếu đang {row.MKTStatus}, chỉ kết thúc được khi 'A' (MKT_MarketingFee_CheckDB_MKTStatusNotMatched)." });
            var dtls = await db.MktFeeDetails.Where(d => d.OrgId == t.OrgId && d.MKTFeeCode == code).ToListAsync();
            if (dtls.Count == 0) return Results.BadRequest(new { error = "Phiếu không có dòng chi tiết nào (MKT_MarketingFeeFinished_MKTDetailTableBlank)." });

            var acts = dtls.Select(d => d.MKTActivityCode).ToList();
            var actMap = await db.MktActivities.Where(x => x.OrgId == t.OrgId && acts.Contains(x.MKTActivityCode))
                .ToDictionaryAsync(x => x.MKTActivityCode);
            foreach (var d in dtls)
            {
                if (d.MKTFeeDetailStatus != "A" && d.MKTFeeDetailStatus != "R")
                    return Results.BadRequest(new { error = $"Dòng {d.MKTActivityCode} chưa chốt (trạng thái {d.MKTFeeDetailStatus}), phải là 'A' hoặc 'R' (MKT_MarketingFeeFinished_InvalidMKTFeeDetailStatus)." });
                if (d.MKTFeeDetailStatus != "A") continue; // chỉ dòng được duyệt mới bị soi hồ sơ
                actMap.TryGetValue(d.MKTActivityCode, out var act);
                // Ba cờ hồ sơ chỉ bắt buộc khi hoạt động bật cờ = "1"…
                if (act?.FlagDesignImage == "1" && d.StatusDesignImage != "A")
                    return Results.BadRequest(new { error = $"Dòng {d.MKTActivityCode}: ảnh thiết kế chưa được duyệt (MKT_MarketingFeeFinished_InvalidStatusDesignImage)." });
                if (act?.FlagActualImage == "1" && d.StatusActualImage != "A")
                    return Results.BadRequest(new { error = $"Dòng {d.MKTActivityCode}: ảnh thực tế chưa được duyệt (MKT_MarketingFeeFinished_InvalidStatusActualImage)." });
                if (act?.FlagContract == "1" && d.StatusContract != "A")
                    return Results.BadRequest(new { error = $"Dòng {d.MKTActivityCode}: hợp đồng chưa được duyệt (MKT_MarketingFeeFinished_InvalidStatusContract)." });
                // …riêng hoá đơn KHÔNG có cờ gate, nguồn LUÔN bắt buộc "A".
                if (d.StatusInvoice != "A")
                    return Results.BadRequest(new { error = $"Dòng {d.MKTActivityCode}: hoá đơn chưa được duyệt (MKT_MarketingFeeFinished_InvalidStatusInvoice)." });
            }
            row.MKTStatus = "F";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.MKTFeeCode, row.MKTStatus });
        }).RequireAuthorization();


        // Xoá thường: chỉ khi "P", và CHẶN nếu đã có dòng chi tiết được duyệt.
        app.MapPost("/api/mktfees/delete", async (MktFeeKeyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.MKTFeeCode ?? "").Trim();
            var row = await db.MktFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code);
            if (row is null) return Results.NotFound(new { error = $"Không có phiếu {code} (MKT_MarketingFee_CheckDB_MKT_MarketingFeeNotFound)." });
            if (row.MKTStatus != "P") return Results.BadRequest(new { error = $"Phiếu đang {row.MKTStatus}, chỉ xoá được khi 'P' (MKT_MarketingFee_CheckDB_MKTStatusNotMatched)." });
            var dtls = await db.MktFeeDetails.Where(d => d.OrgId == t.OrgId && d.MKTFeeCode == code).ToListAsync();
            var approved = dtls.Where(d => d.MKTFeeDetailStatus == "A").Select(d => d.MKTActivityCode).ToList();
            if (approved.Count > 0)
                return Results.BadRequest(new { error = $"Đã có dòng được duyệt, không xoá được (MKT_MarketingFeeDelete_InvalidStatus): {string.Join(", ", approved.Take(10))}." });
            var attaches = await db.MktFeeDetailAttaches.Where(a => a.OrgId == t.OrgId && a.MKTFeeCode == code).ToListAsync();
            db.MktFeeDetailAttaches.RemoveRange(attaches);
            db.MktFeeDetails.RemoveRange(dtls);
            db.MktFees.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        // Xoá cưỡng chế: NGƯỢC LẠI — chỉ khi phiếu ĐÃ DUYỆT ("A"), xoá dây chuyền Attach + Detail rồi mới xoá đầu.
        // ⚠️ Nguồn còn một câu xoá `MKT_MarketingFeeAttach` nhưng ĐANG BỊ COMMENT — bảng đó chưa port, ghi nợ.
        // ⚠️ RBAC `myCommon_CheckHTCDirect` của nguồn chưa port (nợ chung toàn fleet).
        app.MapPost("/api/mktfees/forcedelete", async (MktFeeKeyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.MKTFeeCode ?? "").Trim();
            var row = await db.MktFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code);
            if (row is null) return Results.NotFound(new { error = $"Không có phiếu {code} (MKT_MarketingFee_CheckDB_MKT_MarketingFeeNotFound)." });
            if (row.MKTStatus != "A") return Results.BadRequest(new { error = $"Xoá cưỡng chế chỉ áp dụng cho phiếu đã duyệt ('A'), phiếu đang {row.MKTStatus} (MKT_MarketingFee_CheckDB_MKTStatusNotMatched)." });
            var dtls = await db.MktFeeDetails.Where(d => d.OrgId == t.OrgId && d.MKTFeeCode == code).ToListAsync();
            var attaches = await db.MktFeeDetailAttaches.Where(a => a.OrgId == t.OrgId && a.MKTFeeCode == code).ToListAsync();
            db.MktFeeDetailAttaches.RemoveRange(attaches);
            db.MktFeeDetails.RemoveRange(dtls);
            db.MktFees.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { forceDeleted = code, detailsRemoved = dtls.Count, attachesRemoved = attaches.Count });
        }).RequireAuthorization();


        // ===== Master LOẠI hoạt động marketing (Mst_MarketingActivityType — port 1:1 cụm 4 hàm
        // Get/_Create/_Update/_Delete_New20181115, 2010.HTC BizHTC.Marketing.cs 90/260/416/579) =====
        // 🔴 Delete của nguồn là XOÁ THẬT (DataRow.Delete()), KHÔNG phải hạ FlagActive — và nguồn KHÔNG
        //    kiểm tra loại này còn hoạt động nào đang dùng. Port giữ nguyên hành vi, chỉ trả kèm số hoạt động
        //    sẽ bị mồ côi để người dùng thấy (`orphaned`), không tự ý thêm guard nguồn không có.
        // 🔴 FlagActive theo TConst.Flag: "1" = Active, "0" = Inactive (KHÔNG phải "Y"/"N").
        // ⚠️ RBAC nguồn CheckHTCDirect chưa port — nợ chung toàn fleet.
        app.MapGet("/api/mktactivitytypes", async (AppDbContext db, ITenantContext t, string? code, string? flagActive) =>
        {
            var qy = db.MktActivityTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(code)) qy = qy.Where(x => x.MKTActivityTypeCode == code);
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var items = await qy.OrderBy(x => x.MKTActivityTypeCode).Select(x => new
            {
                x.MKTActivityTypeCode, x.MKTActivityTypeName, x.FlagActive, x.Remark,
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/mktactivitytypes/create", async (MktActivityTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.MKTActivityTypeCode ?? "").Trim();
            var name = (dto.MKTActivityTypeName ?? "").Trim();
            if (code.Length < 1) return Results.BadRequest(new { error = "Mã loại hoạt động rỗng." });
            if (name.Length < 1) return Results.BadRequest(new { error = "Tên loại hoạt động rỗng." });
            // Guard nguồn CheckDB với FlagExistToCheck = Flag.No: mã PHẢI chưa tồn tại.
            if (await db.MktActivityTypes.AnyAsync(x => x.OrgId == t.OrgId && x.MKTActivityTypeCode == code))
                return Results.BadRequest(new { error = $"Loại hoạt động {code} đã tồn tại." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            db.MktActivityTypes.Add(new MktActivityType
            {
                OrgId = t.OrgId, MKTActivityTypeCode = code, MKTActivityTypeName = name,
                FlagActive = "1", // nguồn luôn tạo ở trạng thái Active
                Remark = dto.Remark, CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who,
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { code, flagActive = "1" });
        }).RequireAuthorization();


        // Nguồn dùng `Ft_Cols_Upd` — danh sách cột được phép sửa; cột không có trong danh sách thì GIỮ NGUYÊN.
        app.MapPost("/api/mktactivitytypes/update", async (MktActivityTypeUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.MKTActivityTypeCode ?? "").Trim();
            var row = await db.MktActivityTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTActivityTypeCode == code);
            if (row is null) return Results.NotFound(new { error = $"Không có loại hoạt động {code}." });
            var cols = (dto.Cols ?? new()).Select(c => c.Trim().ToUpperInvariant()).ToHashSet();
            // 🔴 #B85 SỬA LỆCH PARITY: nguồn so `strFt_Cols_Upd.Contains("<Bảng>.<Cột>".ToUpper())` —
            //    **so CHUỖI CON trên tên ĐẦY ĐỦ `Bảng.Cột`**, không phải so phần tử theo tên cột trần.
            //    Port cũ dùng `cols.Contains(<tên cột trần>)` ⇒ client gửi đúng định dạng của nguồn
            //    (`"Mst_MarketingActivityType.MKTActivityTypeName"`) sẽ **KHÔNG khớp** và endpoint
            //    **chỉ ghi `LogLU*` rồi trả 200** — sửa không ăn, không báo lỗi.
            //    Nay chấp nhận **cả hai** dạng: tên trần và tên đầy đủ `Bảng.Cột` (so chuỗi con như nguồn).
            bool Upd(string c)
            {
                var u = c.ToUpperInvariant();
                return cols.Any(x => x == u || x.EndsWith("." + u, StringComparison.Ordinal) || x.Contains(u, StringComparison.Ordinal));
            }

            if (Upd("MKTActivityTypeName"))
            {
                var name = (dto.MKTActivityTypeName ?? "").Trim();
                if (name.Length < 1) return Results.BadRequest(new { error = "Tên loại hoạt động rỗng." });
                row.MKTActivityTypeName = name;
            }
            if (Upd("FlagActive")) row.FlagActive = dto.FlagActive ?? row.FlagActive;
            if (Upd("Remark")) row.Remark = dto.Remark;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.MKTActivityTypeCode, row.MKTActivityTypeName, row.FlagActive });
        }).RequireAuthorization();


        app.MapPost("/api/mktactivitytypes/delete", async (MktActivityTypeKeyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.MKTActivityTypeCode ?? "").Trim();
            var row = await db.MktActivityTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTActivityTypeCode == code);
            if (row is null) return Results.NotFound(new { error = $"Không có loại hoạt động {code}." });
            // Nguồn XOÁ THẬT và KHÔNG chặn khi còn hoạt động tham chiếu — chỉ báo lại số bị mồ côi.
            var orphaned = await db.MktActivities.CountAsync(x => x.OrgId == t.OrgId && x.MKTActivityTypeCode == code);
            db.MktActivityTypes.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code, orphaned });
        }).RequireAuthorization();


        // ===== Master HOẠT ĐỘNG marketing (Mst_MarketingActivity — port 1:1 cụm 4 hàm, BizHTC.Marketing.cs
        // 766 / 977 / 1164 / 1359; hàm Update của nguồn viết thường chữ n: `_Update_new20181115`) =====
        // 🔴 Guard FK: MKTActivityTypeCode PHẢI tồn tại trong Mst_MarketingActivityType — kiểm ở CẢ Create LẪN Update.
        // 🔴 Ba cờ hồ sơ: FlagDesignImage (ảnh thiết kế) / FlagActualImage (ảnh thực tế) / FlagContract (hợp đồng).
        app.MapGet("/api/mktactivities", async (AppDbContext db, ITenantContext t, string? code, string? typeCode, string? flagActive) =>
        {
            var qy = db.MktActivities.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(code)) qy = qy.Where(x => x.MKTActivityCode == code);
            if (!string.IsNullOrWhiteSpace(typeCode)) qy = qy.Where(x => x.MKTActivityTypeCode == typeCode);
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var items = await qy.OrderBy(x => x.MKTActivityCode).Select(x => new
            {
                x.MKTActivityCode, x.MKTActivityName, x.MKTActivityTypeCode, x.FlagActive,
                x.FlagDesignImage, x.FlagActualImage, x.FlagContract, x.Remark,
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/mktactivities/create", async (MktActivityDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.MKTActivityCode ?? "").Trim();
            var name = (dto.MKTActivityName ?? "").Trim();
            var typeCode = (dto.MKTActivityTypeCode ?? "").Trim();
            if (code.Length < 1) return Results.BadRequest(new { error = "Mã hoạt động rỗng." });
            if (name.Length < 1) return Results.BadRequest(new { error = "Tên hoạt động rỗng." });
            if (await db.MktActivities.AnyAsync(x => x.OrgId == t.OrgId && x.MKTActivityCode == code))
                return Results.BadRequest(new { error = $"Hoạt động {code} đã tồn tại." });
            // 🔴 Guard FK của nguồn: loại hoạt động phải có thật.
            if (!await db.MktActivityTypes.AnyAsync(x => x.OrgId == t.OrgId && x.MKTActivityTypeCode == typeCode))
                return Results.BadRequest(new { error = $"Loại hoạt động {typeCode} không tồn tại." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            db.MktActivities.Add(new MktActivity
            {
                OrgId = t.OrgId, MKTActivityCode = code, MKTActivityName = name, MKTActivityTypeCode = typeCode,
                FlagActive = "1",
                FlagDesignImage = dto.FlagDesignImage, FlagActualImage = dto.FlagActualImage, FlagContract = dto.FlagContract,
                Remark = dto.Remark, CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who,
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { code, typeCode, flagActive = "1" });
        }).RequireAuthorization();


        app.MapPost("/api/mktactivities/update", async (MktActivityUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.MKTActivityCode ?? "").Trim();
            var row = await db.MktActivities.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTActivityCode == code);
            if (row is null) return Results.NotFound(new { error = $"Không có hoạt động {code}." });
            var cols = (dto.Cols ?? new()).Select(c => c.Trim().ToUpperInvariant()).ToHashSet();
            // 🔴 #B85 SỬA LỆCH PARITY: nguồn so `strFt_Cols_Upd.Contains("<Bảng>.<Cột>".ToUpper())` —
            //    **so CHUỖI CON trên tên ĐẦY ĐỦ `Bảng.Cột`**, không phải so phần tử theo tên cột trần.
            //    Port cũ dùng `cols.Contains(<tên cột trần>)` ⇒ client gửi đúng định dạng của nguồn
            //    (`"Mst_MarketingActivityType.MKTActivityTypeName"`) sẽ **KHÔNG khớp** và endpoint
            //    **chỉ ghi `LogLU*` rồi trả 200** — sửa không ăn, không báo lỗi.
            //    Nay chấp nhận **cả hai** dạng: tên trần và tên đầy đủ `Bảng.Cột` (so chuỗi con như nguồn).
            bool Upd(string c)
            {
                var u = c.ToUpperInvariant();
                return cols.Any(x => x == u || x.EndsWith("." + u, StringComparison.Ordinal) || x.Contains(u, StringComparison.Ordinal));
            }

            if (Upd("MKTActivityName"))
            {
                var name = (dto.MKTActivityName ?? "").Trim();
                if (name.Length < 1) return Results.BadRequest(new { error = "Tên hoạt động rỗng." });
                row.MKTActivityName = name;
            }
            if (Upd("MKTActivityTypeCode"))
            {
                var typeCode = (dto.MKTActivityTypeCode ?? "").Trim();
                // 🔴 Nguồn kiểm FK lại ở Update, không chỉ ở Create.
                if (!await db.MktActivityTypes.AnyAsync(x => x.OrgId == t.OrgId && x.MKTActivityTypeCode == typeCode))
                    return Results.BadRequest(new { error = $"Loại hoạt động {typeCode} không tồn tại." });
                row.MKTActivityTypeCode = typeCode;
            }
            if (Upd("FlagActive")) row.FlagActive = dto.FlagActive ?? row.FlagActive;
            if (Upd("Remark")) row.Remark = dto.Remark;
            if (Upd("FlagDesignImage")) row.FlagDesignImage = dto.FlagDesignImage;
            if (Upd("FlagActualImage")) row.FlagActualImage = dto.FlagActualImage;
            if (Upd("FlagContract")) row.FlagContract = dto.FlagContract;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.MKTActivityCode, row.MKTActivityName, row.MKTActivityTypeCode, row.FlagActive });
        }).RequireAuthorization();


        app.MapPost("/api/mktactivities/delete", async (MktActivityKeyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.MKTActivityCode ?? "").Trim();
            var row = await db.MktActivities.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTActivityCode == code);
            if (row is null) return Results.NotFound(new { error = $"Không có hoạt động {code}." });
            db.MktActivities.Remove(row); // nguồn XOÁ THẬT
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        app.MapGet("/api/rptmarketing", async (AppDbContext db, ITenantContext t, string? mktYear, string? dealerCode, string? rptStatus) =>
        {
            // #4578 (tag lặp lại trong thân route — header cụm bị helper MktYearValid chắn khỏi backward-scan)
            var qy = db.RptMarketings.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(mktYear)) qy = qy.Where(x => x.MKTYear == mktYear);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(rptStatus)) qy = qy.Where(x => x.RptStatus == rptStatus);
            var items = await qy.OrderBy(x => x.MKTYear).ThenBy(x => x.DealerCode).Select(x => new
            {
                x.Id, x.MKTYear, x.DealerCode,
                x.Limit1, x.Limit2, x.Limit3, x.Limit4,
                x.Payment1, x.Payment2, x.Payment3, x.Payment4,
                x.Remark, x.RptStatus, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
                LimitTotal = (x.Limit1 ?? 0) + (x.Limit2 ?? 0) + (x.Limit3 ?? 0) + (x.Limit4 ?? 0),
                PaymentTotal = (x.Payment1 ?? 0) + (x.Payment2 ?? 0) + (x.Payment3 ?? 0) + (x.Payment4 ?? 0),
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/rptmarketing/create", async (RptMarketingCreateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var year = (dto.MKTYear ?? "").Trim();
            if (!MktYearValid(year)) return Results.BadRequest(new { error = "Năm không hợp lệ (4 chữ số, 1900..2100)." });
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DealerCode)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Bảng Rpt_Marketing đầu vào rỗng." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            foreach (var r in rows)
            {
                var neg = MktNegative(r);
                if (neg is not null) return Results.BadRequest(new { error = $"Đại lý {r.DealerCode}: {neg}" });
                // 🔴 Guard nguồn Rpt_MarketingActive_CheckDB với FlagExistToCheck = "N": cặp (năm, đại lý) PHẢI CHƯA có.
                var dup = await db.RptMarketings.AnyAsync(x => x.OrgId == t.OrgId && x.MKTYear == year && x.DealerCode == r.DealerCode);
                if (dup) return Results.BadRequest(new { error = $"Năm {year} đã có dòng cho đại lý {r.DealerCode}." });
            }
            foreach (var r in rows)
                db.RptMarketings.Add(new RptMarketing
                {
                    OrgId = t.OrgId, MKTYear = year, DealerCode = r.DealerCode!.Trim(),
                    Limit1 = r.Limit1, Limit2 = r.Limit2, Limit3 = r.Limit3, Limit4 = r.Limit4,
                    Payment1 = r.Payment1, Payment2 = r.Payment2, Payment3 = r.Payment3, Payment4 = r.Payment4,
                    Remark = r.Remark, RptStatus = "P",
                    CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who,
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { created = rows.Count, mktYear = year, rptStatus = "P" });
        }).RequireAuthorization();


        // 🔴 Nguồn XOÁ TRẮNG cả năm rồi insert lại — thay thế toàn bộ, không merge theo đại lý.
        app.MapPost("/api/rptmarketing/updatemulti", async (RptMarketingCreateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var year = (dto.MKTYear ?? "").Trim();
            if (!MktYearValid(year)) return Results.BadRequest(new { error = "Năm không hợp lệ (4 chữ số, 1900..2100)." });
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DealerCode)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Bảng Rpt_Marketing đầu vào rỗng." });
            foreach (var r in rows)
            {
                var neg = MktNegative(r);
                if (neg is not null) return Results.BadRequest(new { error = $"Đại lý {r.DealerCode}: {neg}" });
            }
            var old = await db.RptMarketings.Where(x => x.OrgId == t.OrgId && x.MKTYear == year).ToListAsync();
            // Guard nguồn Rpt_MarketingActive_CheckDB_Year: cả năm phải đang chờ duyệt.
            var notPending = old.Where(x => x.RptStatus != "P").Select(x => x.DealerCode).Distinct().ToList();
            if (notPending.Count > 0)
                return Results.BadRequest(new { error = $"Năm {year} đã duyệt/khoá ở các đại lý: {string.Join(", ", notPending.Take(10))}." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            db.RptMarketings.RemoveRange(old);
            foreach (var r in rows)
                db.RptMarketings.Add(new RptMarketing
                {
                    OrgId = t.OrgId, MKTYear = year, DealerCode = r.DealerCode!.Trim(),
                    Limit1 = r.Limit1, Limit2 = r.Limit2, Limit3 = r.Limit3, Limit4 = r.Limit4,
                    Payment1 = r.Payment1, Payment2 = r.Payment2, Payment3 = r.Payment3, Payment4 = r.Payment4,
                    Remark = r.Remark, RptStatus = "P",
                    CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who,
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = old.Count, created = rows.Count, mktYear = year });
        }).RequireAuthorization();


        // Sửa MỘT dòng: nguồn chỉ ghi cột có giá trị parse được (alColumnEffective); Remark luôn ghi đè.
        app.MapPost("/api/rptmarketing/update", async (RptMarketingUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var year = (dto.MKTYear ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim();
            var row = await db.RptMarketings.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTYear == year && x.DealerCode == dealer);
            if (row is null) return Results.NotFound(new { error = $"Không có dòng marketing năm {year} cho đại lý {dealer}." });
            // Guard nguồn: chỉ sửa được khi còn chờ duyệt.
            if (row.RptStatus != "P") return Results.BadRequest(new { error = $"Dòng đang ở trạng thái {row.RptStatus}, chỉ sửa được khi 'P'." });
            var neg = MktNegative(new RptMarketingRowDto(dealer, dto.Limit1, dto.Limit2, dto.Limit3, dto.Limit4, dto.Payment1, dto.Payment2, dto.Payment3, dto.Payment4, dto.Remark));
            if (neg is not null) return Results.BadRequest(new { error = neg });

            if (dto.Limit1 is not null) row.Limit1 = dto.Limit1;
            if (dto.Limit2 is not null) row.Limit2 = dto.Limit2;
            if (dto.Limit3 is not null) row.Limit3 = dto.Limit3;
            if (dto.Limit4 is not null) row.Limit4 = dto.Limit4;
            if (dto.Payment1 is not null) row.Payment1 = dto.Payment1;
            if (dto.Payment2 is not null) row.Payment2 = dto.Payment2;
            if (dto.Payment3 is not null) row.Payment3 = dto.Payment3;
            if (dto.Payment4 is not null) row.Payment4 = dto.Payment4;
            row.Remark = dto.Remark; // nguồn luôn ghi Remark, kể cả rỗng
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.MKTYear, row.DealerCode, row.RptStatus });
        }).RequireAuthorization();


        // 🔴 Duyệt CẢ NĂM một phát (nguồn: update … where MKTYear = @strMKTYear), không nhận DealerCode.
        app.MapPost("/api/rptmarketing/approve", async (RptMarketingApproveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var year = (dto.MKTYear ?? "").Trim();
            if (!MktYearValid(year)) return Results.BadRequest(new { error = "Năm không hợp lệ (4 chữ số, 1900..2100)." });
            var rows = await db.RptMarketings.Where(x => x.OrgId == t.OrgId && x.MKTYear == year).ToListAsync();
            if (rows.Count == 0) return Results.BadRequest(new { error = $"Năm {year} chưa có dòng marketing nào." });
            var notPending = rows.Where(x => x.RptStatus != "P").Select(x => x.DealerCode).Distinct().ToList();
            if (notPending.Count > 0)
                return Results.BadRequest(new { error = $"Năm {year} có dòng không ở trạng thái 'P': {string.Join(", ", notPending.Take(10))}." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            foreach (var r in rows) { r.RptStatus = "A"; r.LogLUDateTime = now; r.LogLUBy = who; }
            await db.SaveChangesAsync();
            return Results.Ok(new { approved = rows.Count, mktYear = year, rptStatus = "A" });
        }).RequireAuthorization();


        // #5597 — Nhật ký gọi API SBHOnline (OS_SBHOnline_Log — port 1:1 OS_SBHOnline_Log_Create,
        // 2010.HTC BizHTC.DealerSales.cs:4433; 17 điểm gọi ở Biz.HTC.WH.cs + Biz.HTC.WH.hkt.cs) =====
        // 🔴 HAI trục tên khác nhau: `FuncCall` = hàm nghiệp vụ ERP kích hoạt (DealerSalesDealCreate /
        //    DealerSalesDealUpdateMulti / DealerSalesDealDelete); `FuncCode` = lệnh API SBHOnline
        //    (fleet_owner_create / fleet_owner_update / fleet_create / fleet_update / fleet_car_id).
        // 🔴 `ErrCode` KHÔNG phải mã số: "0" = thành công, ngược lại là THÔNG ĐIỆP lỗi nguyên văn
        //    (`response.errorMessage`, hoặc `ex.Message + "/" + response.errorMessage`).
        // 🔴 Nguồn KHÔNG có guard nào (`#region // Check` RỖNG, xác nhận lại tại chỗ) và catch nuốt trọn
        //    (không rollback, không trả lỗi ra ngoài) ⇒ POST không bao giờ trả 4xx vì lý do nghiệp vụ — đây là
        //    log ghi-và-quên, lỗi khi GHI LOG không được phép làm hỏng giao dịch nghiệp vụ chính đang gọi nó.
        app.MapGet("/api/sbhonlineapilogs", async (AppDbContext db, ITenantContext t, string? dealNo, string? carId, string? funcCall, string? funcCode, string? createdBy, bool? onlyError) =>
        {
            // #5597
            var qy = db.SbhOnlineApiLogs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo)) qy = qy.Where(x => x.DealNo == dealNo);
            if (!string.IsNullOrWhiteSpace(carId)) qy = qy.Where(x => x.CarId == carId);
            if (!string.IsNullOrWhiteSpace(funcCall)) qy = qy.Where(x => x.FuncCall == funcCall);
            if (!string.IsNullOrWhiteSpace(funcCode)) qy = qy.Where(x => x.FuncCode == funcCode);
            if (!string.IsNullOrWhiteSpace(createdBy)) qy = qy.Where(x => x.CreatedBy == createdBy);
            // `ErrCode` khác "0" nghĩa là lỗi — bản thân nó CHÍNH LÀ thông điệp lỗi.
            if (onlyError == true) qy = qy.Where(x => x.ErrCode != "0");
            var items = await qy.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.FuncCall, x.FuncCode, x.RQ, x.RT, x.DealNo, x.CarId, x.ErrCode, x.CreatedDateTime, x.CreatedBy,
                Success = x.ErrCode == "0",
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/sbhonlineapilogs", async (SbhOnlineApiLogDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // #5597 — Nguồn không kiểm tra gì cả (region Check rỗng) — giữ nguyên, chỉ chuẩn hoá khoảng trắng.
            db.SbhOnlineApiLogs.Add(new SbhOnlineApiLog
            {
                OrgId = t.OrgId,
                FuncCall = dto.FuncCall, FuncCode = dto.FuncCode,
                RQ = dto.RQ, RT = dto.RT,
                DealNo = (dto.DealNo ?? "").Trim(), CarId = (dto.CarId ?? "").Trim(),
                ErrCode = string.IsNullOrWhiteSpace(dto.ErrCode) ? "0" : dto.ErrCode,
                CreatedDateTime = DateTime.Now,
                CreatedBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system",
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { logged = true, success = string.IsNullOrWhiteSpace(dto.ErrCode) || dto.ErrCode == "0" });
        }).RequireAuthorization();


        // ===== Nhật ký đẩy xe đã bán sang CarService (DLS_LogCarSv — port 1:1 DSL_LogCarSvCreate,
        // 2010.HTC BizHTC.DealerSales.cs:3974 / DSL_LogCarSvGet_New20181115:4104).
        // TWIN: cả WSHTC 32-bit (WSHTC.cs:26209) lẫn 64-bit đều gọi cùng bản `_New20181115`. =====
        // 🔴 `ErrCode = "0"` là THÀNH CÔNG; khác "0" là mã lỗi CarService trả về.
        // 🔴 `FuncCode`: nhánh thành công ghi tên lệnh (`SerCustomerCarSalesCreate`, `OS_Ser_CarSalesUpd`,
        //    `OS_Ser_CarSalesDelX`); nhánh lỗi ghi `PVal` — function code nơi phát sinh lỗi.
        // 🔴 Nguồn NUỐT lỗi (catch chỉ rollback, không ném): ghi log hỏng KHÔNG được làm hỏng luồng bán xe.
        //    Vì vậy POST dưới đây trả 200 kèm `logged=false` + `reason` thay vì 400.
        // ⚠️ Nguồn lọc thêm theo `Mst_Dealer.BUCode like @strBUPatternOfUser` (RBAC) — nợ chung toàn fleet.
        app.MapGet("/api/carsvlogs", async (AppDbContext db, ITenantContext t, string? dealNo, string? dealerCode, string? carId, string? vin, string? funcCode, string? errCode, string? createdBy, bool? onlyError) =>
        {
            var qy = db.CarSvLogs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo)) qy = qy.Where(x => x.DealNo == dealNo);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(carId)) qy = qy.Where(x => x.CarId == carId);
            if (!string.IsNullOrWhiteSpace(vin)) qy = qy.Where(x => x.VIN == vin);
            if (!string.IsNullOrWhiteSpace(funcCode)) qy = qy.Where(x => x.FuncCode == funcCode);
            if (!string.IsNullOrWhiteSpace(errCode)) qy = qy.Where(x => x.ErrCode == errCode);
            if (!string.IsNullOrWhiteSpace(createdBy)) qy = qy.Where(x => x.CreatedBy == createdBy);
            // Tiện dụng: chỉ lấy các lần đẩy LỖI (ErrCode khác "0").
            if (onlyError == true) qy = qy.Where(x => x.ErrCode != "0");
            var items = await qy.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.DealNo, x.DealerCode, x.CarId, x.VIN, x.FuncCode, x.ErrCode, x.CreatedDateTime, x.CreatedBy,
                Success = x.ErrCode == "0",
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/carsvlogs", async (CarSvLogDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dealNo = (dto.DealNo ?? "").Trim();
            var carId = (dto.CarId ?? "").Trim();
            var vin = (dto.VIN ?? "").Trim();
            // 🔴 Guard nguồn, nhưng thất bại thì NUỐT (không ném) — đúng như `catch` của `DSL_LogCarSvCreate`.
            // MinLengthCode = 5 (TConst.HTCConst, Const.Main.cs:322).
            string? reason = null;
            if (dealNo.Length < 5) reason = "DealNo ngắn hơn MinLengthCode (5).";
            else if (vin.Length < 1) reason = "VIN rỗng.";
            else if (carId.Length < 1) reason = "CarId rỗng.";
            if (reason is not null) return Results.Ok(new { logged = false, reason });

            db.CarSvLogs.Add(new CarSvLog
            {
                OrgId = t.OrgId, DealNo = dealNo, DealerCode = (dto.DealerCode ?? "").Trim(),
                CarId = carId, VIN = vin, FuncCode = dto.FuncCode, ErrCode = dto.ErrCode ?? "0",
                CreatedDateTime = DateTime.Now,
                CreatedBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system",
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { logged = true, success = (dto.ErrCode ?? "0") == "0" });
        }).RequireAuthorization();


        // ===== Nhật ký gọi API GPS (GPS_LogGPS — port 1:1 GPS_LogGPS_Add,
        // 2010.HTC StorageFG/BizHTC.ConnGPSVelocaDMS.cs:1476) ===== #4217
        // 🔴 Mỗi lần gọi API ghi HAI dòng chung một `LogId`: "RQ" trước khi gửi (Status rỗng ở lời gọi, nhưng
        //    nguồn CHUẨN HOÁ rỗng→"NOTDATA" ngay trong GPS_LogGPS_Add:1503 trước khi lưu DB) và
        //    "RS" sau khi nhận (Status = kết quả, hoặc "FALSE" khi lỗi). Endpoint dưới đây phơi đúng mô hình đó.
        // 🔴 `FunctionType` theo `TConst.TypeCallGPS`: MAPVIN · OUTSTO · GETADDRESSONLINE · SEARCHADDRESSS ·
        //    DMSUNMAPVIN (giữ nguyên "SEARCHADDRESSS" thừa một chữ S của nguồn).
        app.MapGet("/api/gpscalllogs", async (AppDbContext db, ITenantContext t, string? logId, string? logType, string? functionType, string? status) =>
        {
            var qy = db.GpsCallLogs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(logId)) qy = qy.Where(x => x.LogId == logId);
            if (!string.IsNullOrWhiteSpace(logType)) qy = qy.Where(x => x.LogType == logType.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(functionType)) qy = qy.Where(x => x.FunctionType == functionType.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.Status == status);
            var items = await qy.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.LogId, x.LogType, x.Status, x.Exception, x.DataSend, x.DataResponse,
                x.IDMSKey, x.FunctionName, x.FunctionType, x.Trycount, x.Url, x.Remark, x.CreatedAt
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Ghi một dòng nhật ký (dùng cho cả RQ lẫn RS — đúng như nguồn gọi cùng một hàm `GPS_LogGPS_Add`).
        app.MapPost("/api/gpscalllogs", async (GpsCallLogDto dto, AppDbContext db, ITenantContext t) =>
        {
            var logType = (dto.LogType ?? "RQ").Trim().ToUpperInvariant();
            if (logType is not ("RQ" or "RS")) return Results.BadRequest(new { error = "LogType = RQ | RS (TConst.LogTypeGPS)." });
            var fnType = string.IsNullOrWhiteSpace(dto.FunctionType) ? null : dto.FunctionType!.Trim().ToUpperInvariant();
            string[] okTypes = { "MAPVIN", "OUTSTO", "GETADDRESSONLINE", "SEARCHADDRESSS", "DMSUNMAPVIN" };
            if (fnType is not null && !okTypes.Contains(fnType))
                return Results.BadRequest(new { error = $"FunctionType không hợp lệ. Cho phép: {string.Join(", ", okTypes)}." });
            var logId = string.IsNullOrWhiteSpace(dto.LogId) ? Guid.NewGuid().ToString("N") : dto.LogId!.Trim();
            // #4217 — nguồn StandardizeParam(Status) rồi ép "NOTDATA" nếu rỗng (ConnGPSVelocaDMS.cs:1502-1503), KHÔNG để rỗng như port cũ.
            var status = logType == "RQ" ? "" : (dto.Status ?? "");
            if (string.IsNullOrEmpty(status)) status = "NOTDATA";
            var row = new GpsCallLog
            {
                OrgId = t.OrgId, LogId = logId, LogType = logType,
                Status = status,
                Exception = dto.Exception, DataSend = dto.DataSend, DataResponse = dto.DataResponse,
                IDMSKey = dto.IDMSKey, FunctionName = dto.FunctionName, FunctionType = fnType,
                Trycount = string.IsNullOrWhiteSpace(dto.Trycount) ? "1" : dto.Trycount, // nguồn luôn truyền "1"
                Url = dto.Url, Remark = dto.Remark,
            };
            db.GpsCallLogs.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.LogId, row.LogType, row.FunctionType, row.Status });
        }).RequireAuthorization();


        // Tra một lần gọi trọn vẹn: ghép cặp RQ + RS theo LogId.
        app.MapGet("/api/gpscalllogs/{logId}/pair", async (string logId, AppDbContext db, ITenantContext t) =>
        {
            var rows = await db.GpsCallLogs.Where(x => x.OrgId == t.OrgId && x.LogId == logId)
                .OrderBy(x => x.Id).AsNoTracking().ToListAsync();
            if (rows.Count == 0) return Results.NotFound(new { logId });
            var rq = rows.FirstOrDefault(x => x.LogType == "RQ");
            var rs = rows.FirstOrDefault(x => x.LogType == "RS");
            return Results.Ok(new
            {
                logId,
                request = rq is null ? null : new { rq.FunctionType, rq.FunctionName, rq.Url, rq.DataSend, rq.CreatedAt },
                response = rs is null ? null : new { rs.Status, rs.DataResponse, rs.Exception, rs.CreatedAt },
                completed = rq is not null && rs is not null,
            });
        }).RequireAuthorization();


        // ===== Kế hoạch bán lẻ theo tháng (Rpt_PlanRetail — port 1:1 Rpt_PlanRetail_Create/Approve/Cancel/Update,
        // 2010.HTC BizHTC.Report.cs:33001/33644/33900/34417-35072). TWIN: chỉ `TERP.WSHTC.64` (95765/95832/95901). =====
        // 🔴 Trạng thái `TConst.PRStatus`: "P" mới tạo · "A" duyệt · "C" từ chối.
        // ⚠️ Guard phản trực giác: **duyệt vào từ "P" HOẶC "C"** (bản đã từ chối duyệt lại được);
        //    **từ chối chỉ vào từ "P"**.
        // 📌 #30085 (Round 73) — `Rpt_PlanRetail_Update` (`FrmRpt_PlanRetailDtl.cs:544` → `BizHTC.Report.cs:34417-35072`):
        // Carry-forward theo CASE trên `PlanTimes` (1-6): mỗi lần sửa chỉ ô `QtyPlanNth` khớp đúng `PlanTimes` hiện tại
        // lấy giá trị MỚI từ client, các ô `nth` NHỎ HƠN được chép lại từ dòng `PlanTimes` ngay trước đó (join `#tbl_Rpt_PlanRetailDtl_Previous`,
        // chỉ khi plan trước đã `PRStatus='A'`), kèm tính tự động các cột tỷ lệ `QtyNewSignPerTarget`, `QtyRetailedPerPlan`, `QtyRetailAndCtrPerPlan`.
        app.MapGet("/api/planretails", async (AppDbContext db, ITenantContext t, string? month, string? dealer, string? status) =>
        {
            var qy = db.PlanRetails.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(month)) qy = qy.Where(x => x.PlanMonth == month);
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.PRStatus == status);
            var items = await qy.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.Id, x.PlanMonth, x.PlanTimes, x.PlanTimesPrev, x.DealerCode, x.PRStatus,
                x.ApprovedBy, x.ApprovedDate, x.CancelBy, x.CancelDate, x.CreatedBy, x.CreatedAt,
                x.Remark, x.UpdateDTime, x.UpdateBy, x.LogLUDateTime, x.LogLUBy,
                lines = db.PlanRetailDtls.Count(l => l.OrgId == t.OrgId && l.PlanRetailId == x.Id),
                totalQty = db.PlanRetailDtls.Where(l => l.OrgId == t.OrgId && l.PlanRetailId == x.Id).Sum(l => (int?)l.Quantity) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== #30086 (Round 75): Tạo kế hoạch bán lẻ và tự động đồng bộ Rpt_PlanRetailModel =====
        app.MapPost("/api/planretails", async (PlanRetailDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.PlanMonth)) return Results.BadRequest(new { error = "Cần PlanMonth (YYYY-MM)." });
            if (string.IsNullOrWhiteSpace(dto.PlanTimes)) return Results.BadRequest(new { error = "Cần PlanTimes (lần lập trong tháng)." });
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Cần DealerCode." });
            var month = dto.PlanMonth.Trim(); var times = dto.PlanTimes.Trim(); var dealer = dto.DealerCode.Trim().ToUpperInvariant();
            // Khoá nghiệp vụ của nguồn: PlanMonth + PlanTimes + DealerCode.
            if (await db.PlanRetails.AnyAsync(x => x.OrgId == t.OrgId && x.PlanMonth == month && x.PlanTimes == times && x.DealerCode == dealer))
                return Results.BadRequest(new { error = $"Kế hoạch {month} lần {times} của đại lý {dealer} đã tồn tại!" });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var h = new PlanRetail
            {
                OrgId = t.OrgId, PlanMonth = month, PlanTimes = times, PlanTimesPrev = dto.PlanTimesPrev,
                DealerCode = dealer, PRStatus = "P", Remark = dto.Remark,
                CreatedBy = who, CreatedAt = DateTime.Now,
                LogLUDateTime = DateTime.Now, LogLUBy = who
            };
            db.PlanRetails.Add(h); await db.SaveChangesAsync();
            var lines = (dto.Lines ?? new()).Where(l => l.Quantity > 0 || (l.QtyPlan1st ?? 0) > 0 || (l.QtyPlan2nd ?? 0) > 0 || (l.QtyPlan3rd ?? 0) > 0 || (l.QtyPlan4th ?? 0) > 0 || (l.QtyPlan5th ?? 0) > 0 || (l.QtyPlan6th ?? 0) > 0).ToList();
            foreach (var l in lines)
            {
                int p1 = l.QtyPlan1st ?? 0, p2 = l.QtyPlan2nd ?? 0, p3 = l.QtyPlan3rd ?? 0, p4 = l.QtyPlan4th ?? 0, p5 = l.QtyPlan5th ?? 0, p6 = l.QtyPlan6th ?? 0;
                int activeQty = l.Quantity > 0 ? l.Quantity : (times switch {
                    "1" => p1, "2" => p2, "3" => p3, "4" => p4, "5" => p5, "6" => p6, _ => 0
                });
                if (times == "1" && p1 == 0 && activeQty > 0) p1 = activeQty;
                else if (times == "2" && p2 == 0 && activeQty > 0) p2 = activeQty;
                else if (times == "3" && p3 == 0 && activeQty > 0) p3 = activeQty;
                else if (times == "4" && p4 == 0 && activeQty > 0) p4 = activeQty;
                else if (times == "5" && p5 == 0 && activeQty > 0) p5 = activeQty;
                else if (times == "6" && p6 == 0 && activeQty > 0) p6 = activeQty;

                var dtl = new PlanRetailDtl
                {
                    OrgId = t.OrgId, PlanRetailId = h.Id,
                    ModelCode = l.ModelCode, SpecCode = l.SpecCode, ColorCode = l.ColorCode,
                    Quantity = activeQty,
                    QtyAvailDealer = l.QtyAvailDealer ?? 0,
                    QtyCtrSignTarget = l.QtyCtrSignTarget ?? 0,
                    QtyPlan1st = p1, QtyPlan2nd = p2, QtyPlan3rd = p3,
                    QtyPlan4th = p4, QtyPlan5th = p5, QtyPlan6th = p6,
                    QtyNewSignInMonth = l.QtyNewSignInMonth ?? 0,
                    QtyRetailed = l.QtyRetailed ?? 0,
                    QtyRetailAndCtr = l.QtyRetailAndCtr ?? 0,
                    LogLUDateTime = DateTime.Now, LogLUBy = who
                };
                if (dtl.QtyCtrSignTarget > 0 && dtl.QtyNewSignInMonth > 0)
                    dtl.QtyNewSignPerTarget = Math.Round(((decimal)dtl.QtyNewSignInMonth / dtl.QtyCtrSignTarget) * 100m, 1);
                if (activeQty > 0 && dtl.QtyRetailed > 0)
                    dtl.QtyRetailedPerPlan = Math.Round(((decimal)dtl.QtyRetailed / activeQty) * 100m, 1);
                if (activeQty > 0 && dtl.QtyRetailAndCtr > 0)
                    dtl.QtyRetailAndCtrPerPlan = Math.Round(((decimal)dtl.QtyRetailAndCtr / activeQty) * 100m, 1);

                db.PlanRetailDtls.Add(dtl);
            }
            // Nguồn ghi CÙNG LÚC bảng gộp theo model (Rpt_PlanRetailModel) — gộp từ chi tiết.
            foreach (var g in lines.Where(l => !string.IsNullOrWhiteSpace(l.ModelCode)).GroupBy(l => l.ModelCode!.Trim().ToUpperInvariant()))
                db.PlanRetailModels.Add(new PlanRetailModel { OrgId = t.OrgId, PlanRetailId = h.Id, ModelCode = g.Key, Quantity = g.Sum(x => x.Quantity > 0 ? x.Quantity : (times switch { "1" => x.QtyPlan1st ?? 0, "2" => x.QtyPlan2nd ?? 0, "3" => x.QtyPlan3rd ?? 0, "4" => x.QtyPlan4th ?? 0, "5" => x.QtyPlan5th ?? 0, "6" => x.QtyPlan6th ?? 0, _ => 0 })) });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.PlanMonth, h.PlanTimes, h.DealerCode, status = h.PRStatus, lines = lines.Count });
        }).RequireAuthorization();


        app.MapGet("/api/planretails/{id}/lines", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.PlanRetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            var lines = await db.PlanRetailDtls.Where(l => l.OrgId == t.OrgId && l.PlanRetailId == id)
                .Select(l => new {
                    l.Id, l.ModelCode, l.SpecCode, l.ColorCode, l.Quantity,
                    l.QtyAvailDealer, l.QtyCtrSignTarget,
                    l.QtyPlan1st, l.QtyPlan2nd, l.QtyPlan3rd, l.QtyPlan4th, l.QtyPlan5th, l.QtyPlan6th,
                    l.QtyNewSignInMonth, l.QtyNewSignPerTarget,
                    l.QtyRetailed, l.QtyRetailedPerPlan,
                    l.QtyRetailAndCtr, l.QtyRetailAndCtrPerPlan,
                    l.LogLUDateTime, l.LogLUBy
                }).ToListAsync();
            var byModel = await db.PlanRetailModels.Where(m => m.OrgId == t.OrgId && m.PlanRetailId == id)
                .Select(m => new { m.ModelCode, m.Quantity }).ToListAsync();
            return Results.Ok(new { h.Id, h.PlanMonth, h.PlanTimes, h.PlanTimesPrev, h.DealerCode, h.PRStatus,
                h.ApprovedBy, h.ApprovedDate, h.CancelBy, h.CancelDate, h.CreatedBy, h.CreatedAt,
                h.Remark, h.UpdateDTime, h.UpdateBy, h.LogLUDateTime, h.LogLUBy,
                count = lines.Count, lines, byModel });
        }).RequireAuthorization();


        // #30086 — Bảng tổng hợp model của kế hoạch bán lẻ (Rpt_PlanRetailModel: DealerCode, PlanMonth, PlanTimes, BusinessPlanCode, ModelCode, QtyPlan)
        app.MapGet("/api/planretails/{id}/models", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.PlanRetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            var models = await db.PlanRetailModels.Where(m => m.OrgId == t.OrgId && m.PlanRetailId == id)
                .Select(m => new { m.Id, m.PlanRetailId, m.ModelCode, m.BusinessPlanCode, m.Quantity })
                .ToListAsync();
            return Results.Ok(new { h.Id, h.PlanMonth, h.PlanTimes, h.DealerCode, count = models.Count, models });
        }).RequireAuthorization();


        app.MapPost("/api/planretails/update", async (PlanRetailBatchUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Cần DealerCode." });
            if (string.IsNullOrWhiteSpace(dto.PlanMonth)) return Results.BadRequest(new { error = "Cần PlanMonth." });
            if (string.IsNullOrWhiteSpace(dto.PlanTimes)) return Results.BadRequest(new { error = "Cần PlanTimes." });
            var month = dto.PlanMonth.Trim();
            if (month.Length > 7 && month.EndsWith("-01")) month = month.Substring(0, 7);
            var times = dto.PlanTimes.Trim();
            var dealer = dto.DealerCode.Trim().ToUpperInvariant();
            var h = await db.PlanRetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && (x.PlanMonth == month || x.PlanMonth == dto.PlanMonth.Trim()) && x.PlanTimes == times && x.DealerCode == dealer);
            if (h is null) return Results.NotFound(new { error = $"Không tìm thấy kế hoạch {dto.PlanMonth} lần {times} của đại lý {dealer}." });
            return await ExecutePlanRetailUpdateAsync(h, dto.Remark, dto.Lines, db, t, user);
        }).RequireAuthorization();


        app.MapPost("/api/planretails/{id}/update", async (long id, PlanRetailUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var h = await db.PlanRetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            return await ExecutePlanRetailUpdateAsync(h, dto.Remark, dto.Lines, db, t, user);
        }).RequireAuthorization();


        app.MapPut("/api/planretails/{id}", async (long id, PlanRetailUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var h = await db.PlanRetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            return await ExecutePlanRetailUpdateAsync(h, dto.Remark, dto.Lines, db, t, user);
        }).RequireAuthorization();


        app.MapPost("/api/planretails/{id}/{action}", async (long id, string action, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve" or "cancel")) return Results.BadRequest(new { error = "action = approve|cancel" });
            var h = await db.PlanRetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (action == "approve")
            {
                // Guard nguồn `Rpt_PlanRetail_Approve`: strPRStatusListToCheck = "P, C".
                if (h.PRStatus is not ("P" or "C"))
                    return Results.BadRequest(new { error = $"Kế hoạch đang ở '{h.PRStatus}' — chỉ duyệt khi mới tạo (P) hoặc đã từ chối (C)." });
                h.PRStatus = "A"; h.ApprovedDate = DateTime.Now; h.ApprovedBy = who;
            }
            else
            {
                // Guard nguồn `Rpt_PlanRetail_Cancel`: PRStatus.Pending ⇒ CHỈ từ "P".
                if (h.PRStatus != "P")
                    return Results.BadRequest(new { error = $"Kế hoạch đang ở '{h.PRStatus}' — chỉ từ chối khi còn mới tạo (P)." });
                h.PRStatus = "C"; h.CancelDate = DateTime.Now; h.CancelBy = who;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, status = h.PRStatus });
        }).RequireAuthorization();


        // Tra LỊCH SỬ đẩy SBH online (`Rpt_PushSBHOnline_History`). #4697
        // Re-verify: SBHOnline_HistoryCreate/Rpt_PushSBHOnline_History tồn tại thật trong
        // TERP.BizHTC/DataWH/Biz.HTC.WH.cs + BizHTC.DealerSales.cs — khớp citation ở 2 điểm ghi (dòng dưới).
        app.MapGet("/api/sbhonline/push-history", async (AppDbContext db, ITenantContext t, string? vin, string? dealNo) =>
        {
            var qy = db.SbhOnlinePushHistories.Where(h => h.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) qy = qy.Where(h => h.VIN == vin.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(dealNo)) qy = qy.Where(h => h.DealNo == dealNo);
            var items = await qy.OrderByDescending(h => h.Id).Take(500)
                .Select(h => new { h.VIN, h.CarId, h.DealNo, h.PushDate, h.PushBy, h.PushTo, h.PushStatus, h.FlagSucsess }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== Đẩy Sổ Bảo Hành online (SbhOnline — port 1:1 Frm_RePostSBHOnline, SalesDealer) =====
        app.MapGet("/api/sbhonline", async (AppDbContext db, ITenantContext t, string? dealNo, string? vin, string? status) =>
        {
            var q = db.SbhOnlines.Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo)) q = q.Where(s => s.DealNo.Contains(dealNo!));
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(s => s.VIN.Contains(vin!.ToUpper()));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(s => s.PostStatus == status);
            var items = await q.OrderByDescending(s => s.Id).Take(500)
                .Select(s => new { s.VIN, s.CarId, s.DealNo, s.DealerCode, s.DeliveryDate, s.WarrantyExpiresDate, s.PostStatus, s.PushCount, s.LastPushAt, s.CreatedAt }).ToListAsync();   // #1254 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/sbhonline", async (SbhOnlineDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.VIN)) return Results.BadRequest(new { error = "Chưa nhập số khung (VIN)." });
            var vin = dto.VIN.Trim().ToUpperInvariant();
            var ex = await db.SbhOnlines.FirstOrDefaultAsync(s => s.OrgId == t.OrgId && s.VIN == vin);
            if (ex is not null)
            {
                ex.CarId = dto.CarId ?? ""; ex.DealNo = dto.DealNo ?? ""; ex.DealerCode = dto.DealerCode ?? ""; ex.DeliveryDate = dto.DeliveryDate; ex.WarrantyExpiresDate = dto.WarrantyExpiresDate ?? ex.WarrantyExpiresDate;
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.VIN, updated = true });
            }
            var s2 = new SbhOnline { OrgId = t.OrgId, VIN = vin, CarId = dto.CarId ?? "", DealNo = dto.DealNo ?? "", DealerCode = dto.DealerCode ?? "", DeliveryDate = dto.DeliveryDate, WarrantyExpiresDate = dto.WarrantyExpiresDate, PostStatus = "Pending" };
            db.SbhOnlines.Add(s2); await db.SaveChangesAsync();
            return Results.Ok(new { s2.VIN, updated = false });
        }).RequireAuthorization();


        // Đẩy / đẩy lại SBH lên online: Pending->Posted (hoặc Posted->Posted = đẩy lại), tăng PushCount.
        app.MapPost("/api/sbhonline/{vin}/push", async (string vin, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            vin = vin.Trim().ToUpperInvariant();
            var s = await db.SbhOnlines.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin);
            if (s is null) return Results.NotFound(new { vin });
            // 🔴 Guard nguồn `RePush_SBHOnline` (Biz.HTC.WH.hkt.cs:5867): xe KHÔNG có ngày hết hạn bảo hành
            //    thì chặn đẩy (`RePush_SBHOnline_InvalidWarrantyExpiresDate`).
            if (s.WarrantyExpiresDate is null)
                return Results.BadRequest(new { error = $"Xe {vin} chưa có ngày hết hạn bảo hành — không đẩy được SBH online." });
            var wasRepush = s.PostStatus == "Posted";
            var now = DateTime.Now;
            s.PostStatus = "Posted"; s.PushCount += 1; s.LastPushAt = now;
            // 🔴 Nguồn ghi lịch sử mỗi lần đẩy (`SBHOnline_HistoryCreate` → `Rpt_PushSBHOnline_History`) —
            //    port cũ chỉ tăng bộ đếm, không lưu ai đẩy / đẩy đi đâu / kết quả ra sao.
            db.SbhOnlinePushHistories.Add(new SbhOnlinePushHistory
            {
                OrgId = t.OrgId, DealNo = s.DealNo, CarId = s.CarId, VIN = s.VIN,
                PushDate = now, PushBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system",
                PushTo = "SBHOnline", PushStatus = s.PostStatus, FlagSucsess = "1",
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { s.VIN, status = s.PostStatus, s.PushCount, rePush = wasRepush, message = "Đẩy thành công!" });
        }).RequireAuthorization();
    }
}

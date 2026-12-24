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
    internal static void MapLegacyPart11(this WebApplication app)
    {

        app.MapPost("/api/tstparts/dealer-net-price/send-hmc", async (AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var userCode = user.Identity?.Name ?? "system";
            var cache = await db.TstMstPartDnps.Where(x => x.OrgId == t.OrgId).ToListAsync();
            var cacheByCode = cache.ToDictionary(x => x.TSTPartCode, x => x);
            var parts = await db.TstParts.Where(x => x.OrgId == t.OrgId && x.TSTWarrantyPrice != null && x.TSTWarrantyPrice > 0).ToListAsync();
            var eligible = parts.Where(p => !cacheByCode.TryGetValue(p.TSTPartCode, out var c) || c.TSTWarrantyPrice != p.TSTWarrantyPrice).ToList();
            // #982: nguon nem loi "Danh sach Part day trong!" khi khong co PT nao du dieu kien.
            if (eligible.Count == 0) return Results.BadRequest(new { error = "Rpt_DMSSer_DealerNetPrice_SendHMC_TablePartSendEmty" });

            var now = DateTime.Now;
            var maxRptId = await db.RptDealerNetPrices.Where(x => x.OrgId == t.OrgId).Select(x => (long?)x.RptID).MaxAsync() ?? 0;
            var rptId = maxRptId + 1;
            var fileName = $"A26AX_DNP_{now:yyyyMMdd}.txt";
            var fileContent = string.Join("\n", eligible.Select(p => $"{p.TSTPartCode}\t{(int)Math.Round((p.TSTWarrantyPrice ?? 0) / 100m, 0)}"));

            db.RptDealerNetPrices.Add(new RptDealerNetPrice
            {
                OrgId = t.OrgId, RptID = rptId, CreatedDateTime = now, CreatedBy = userCode, FilePath = fileName,
                LogLUDateTime = now, LogLUBy = userCode,
            });
            foreach (var p in eligible)
            {
                cacheByCode.TryGetValue(p.TSTPartCode, out var old);
                db.RptDealerNetPriceDetails.Add(new RptDealerNetPriceDetail
                {
                    OrgId = t.OrgId, RptID = rptId, TSTPartCode = p.TSTPartCode, UpdateDateTime = p.LUDTime,
                    TSTPrice = (int)Math.Round((p.TSTWarrantyPrice ?? 0) / 100m, 0), TSTWarrantyPrice = p.TSTWarrantyPrice,
                    TSTWarrantyPriceOld = old?.TSTWarrantyPrice, EngName = p.EngName, VieName = p.VieName,
                    LogLUDateTime = now, LogLUBy = userCode,
                });
                if (old is not null) { old.TSTWarrantyPrice = p.TSTWarrantyPrice; old.LogLUDateTime = now; old.LogLUBy = userCode; }
                else db.TstMstPartDnps.Add(new TstMstPartDnp { OrgId = t.OrgId, TSTPartCode = p.TSTPartCode, TSTWarrantyPrice = p.TSTWarrantyPrice, LogLUDateTime = now, LogLUBy = userCode });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                rptId, fileName, fileContent, partsCount = eligible.Count,
                sftpNotSimulated = true,
                onlyExistsOnMachine150_982 = "#982: Rpt_DMSSer_DealerNetPrice_SendHMC(X) — BizCarSv.Report.Special.Warranty.cs:4700",
                sftpSkippedReason = "Nguon SftpClient.UploadFile(...) len server HMC qua cau hinh FTP trien khai rieng (_str_HOST_FTP_*), khong co trong MiniHTC — DB (RptDealerNetPrice/Detail + cache TstMstPartDnp) ghi DU theo nguon, chi KHONG goi SFTP that. fileContent tra ve de caller tu tai neu can gui tay",
            });
        }).RequireAuthorization();


        // ===== 🏆🔴🔴 #983 CỤM MỚI `Rpt_DMSSer_PartsOrderDetail_{LastGet,PartGet,SendHMC,SendHMC_Auto}` =====
        // `BizCarSv.Report.Special.Warranty.cs:5179-5877` trên máy 150. LIVE xác nhận qua
        // `HTCWSCarSv/WSCarSv.asmx.cs:33961/33990/34020/34099`. Song song #982 (DNP — theo dõi GIÁ đổi) nhưng khác
        // TIÊU CHÍ chọn dòng: đơn đặt PT (`Ser_Order_Part`/`Ser_Order_PartDtl`) đã DUYỆT ĐỦ SỐ LƯỢNG
        // (`QtyAppr = QtyOrd`), giao qua NCC (`DeliveryFormCode='2'`), NCC xác nhận (`SupplierStatus in ('2','4')`),
        // loại `TST`, và CHƯA TỪNG gửi (khoá (OrderPartNo, PartID) trên `Rpt_PartsOrderDetail_Part` — theo dõi
        // "đã gửi" chứ KHÔNG theo dõi giá như #982, vì đơn hàng không đổi giá sau khi NCC đã duyệt).
        // ⚠️ KHÔNG SFTP THẬT — cùng lý do đã ghi ở #982 (cấu hình FTP triển khai riêng, không có trong MiniHTC).
        // #988: xoá GET `.../eligible` — TRÙNG `#695` (`GET /api/report/parts-order-detail-to-hmc`, đã port TRƯỚC
        // #983, có ghi nợ rõ `miniModelGap`: "Mini chưa mô hình hoá Rpt_PartsOrderDetail_Part nên chưa lọc được
        // chưa-từng-gửi"). Trả nợ THẬT tại `#695` bằng bảng `RptPartsOrderDetailPart` vừa thêm — xem sửa bên dưới.
        app.MapGet("/api/orderparts/hmc-report/last-batch", async (AppDbContext db, ITenantContext t) =>
        {
            var header = await db.RptPartsOrderDetails.Where(x => x.OrgId == t.OrgId).OrderByDescending(x => x.RptID).FirstOrDefaultAsync();
            if (header is null) return Results.Ok(new { header = (object?)null, lines = Array.Empty<object>() });
            var lines = await db.RptPartsOrderDetailParts.Where(x => x.OrgId == t.OrgId && x.RptID == header.RptID).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                header = new { header.RptID, header.CreatedDateTime, header.CreatedBy, header.FilePath },
                lines = lines.Select(l => new { l.OrderPartNo, l.PartID }),
                onlyExistsOnMachine150_983 = "#983: Rpt_DMSSer_PartsOrderDetail_LastGet — BizCarSv.Report.Special.Warranty.cs:5218 (MAX(RptID))",
            });
        }).RequireAuthorization();


        app.MapPost("/api/orderparts/hmc-report/send-hmc", async (AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var userCode = user.Identity?.Name ?? "system";
            var sentKeys = (await db.RptPartsOrderDetailParts.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Select(x => (x.OrderPartNo, x.PartID)).ToHashSet();
            var orders = await db.OrderParts.Where(x => x.OrgId == t.OrgId && x.OrderPartType == "TST"
                && x.DeliveryFormCode == "2" && x.SupplierStatus != null && (x.SupplierStatus == "2" || x.SupplierStatus == "4")).ToListAsync();
            var orderIds = orders.Select(x => x.Id).ToList();
            var lines = await db.OrderPartLines.Where(x => x.OrgId == t.OrgId && orderIds.Contains(x.OrderPartId)
                && x.PartID != null && x.QtyAppr == x.OrderQty).ToListAsync();
            var eligiblePairs = new List<(long orderId, string orderSuppierNo, OrderPartLine line)>();
            foreach (var o in orders)
            foreach (var l in lines.Where(x => x.OrderPartId == o.Id))
            {
                var key = (o.OrderSuppierNo ?? "", l.PartID!);
                if (!sentKeys.Contains(key)) eligiblePairs.Add((o.Id, o.OrderSuppierNo ?? "", l));
            }
            // #983: nguon nem loi "Danh sach Part day trong!" khi khong co dong nao du dieu kien.
            if (eligiblePairs.Count == 0) return Results.BadRequest(new { error = "Rpt_DMSSer_PartsOrderDetail_SendHMC_TablePartSendEmty" });

            var now = DateTime.Now;
            var maxRptId = await db.RptPartsOrderDetails.Where(x => x.OrgId == t.OrgId).Select(x => (long?)x.RptID).MaxAsync() ?? 0;
            var rptId = maxRptId + 1;
            var fileName = $"A26AX_POD_{now:yyyyMMdd}.txt";
            var fileContent = string.Join("\n", eligiblePairs.Select(p => $"{p.orderSuppierNo}\t{p.line.PartID}\t{p.line.QtyAppr}"));

            db.RptPartsOrderDetails.Add(new RptPartsOrderDetail
            {
                OrgId = t.OrgId, RptID = rptId, CreatedDateTime = now, CreatedBy = userCode, FilePath = fileName,
                LogLUDateTime = now, LogLUBy = userCode,
            });
            foreach (var p in eligiblePairs)
                db.RptPartsOrderDetailParts.Add(new RptPartsOrderDetailPart
                {
                    OrgId = t.OrgId, RptID = rptId, OrderPartNo = p.orderSuppierNo, PartID = p.line.PartID!,
                    LogLUDateTime = now, LogLUBy = userCode,
                });
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                rptId, fileName, fileContent, partsCount = eligiblePairs.Count,
                sftpNotSimulated = true,
                onlyExistsOnMachine150_983 = "#983: Rpt_DMSSer_PartsOrderDetail_SendHMC(X) — BizCarSv.Report.Special.Warranty.cs:5487",
                sftpSkippedReason = "Giong #982: SftpClient.UploadFile(...) khong co trong MiniHTC — DB ghi du, chi khong goi SFTP that.",
            });
        }).RequireAuthorization();


        // ===== 🏆🔴🔴 #30076 CỤM MỚI `Rpt_DuBaoDatHang5THTMV{_Get,_Save,_UpdateMulti}` =====
        // ===== 🏆🔴 #Round148 #541 GAP THẬT (0 hit `DuBaoDatHang5THTMV`/`RptDBDH5TCode` trước fire này — `FlagIsMonth` có hit khác ở
        // `Ord_OrderPlan_HTMV`, không liên quan). Nguồn WinForms `FrmRptDatHangHTMV5ThangTiepTheo(Detail).cs`, biz thật
        // `zTemp.Report.cs:14420` (đọc), `:14710` (tạo), `:15342` (sửa kế hoạch). Xem comment đầy đủ ở entity
        // `RptDuBaoDatHang5THTMV`/`RptDuBaoDatHang5THTMVDetail` (Models/Entities.cs) — không tạo bảng riêng cho
        // `...DetailForModel` (chỉ là DataTable group-by tại thời điểm đọc, không có INSERT/CREATE TABLE ở nguồn).
        // `Rpt_DuBaoDatHang5THTMV_SaveX` gọi WS ngoài `MMS_Rpt_Statistic_MnfPlOrder` để lấy avg bán hàng/tồn kho —
        // không model hoá ở Mini (không có hệ thống MMS), nên POST create nhận trực tiếp các Qty* đầu vào tương ứng.
        app.MapGet("/api/reports/dubaodathang-5t-htmv", async (AppDbContext db, ITenantContext t, string? flagIsMonth) =>
        {
            var q = db.RptDuBaoDatHang5THTMVs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(flagIsMonth)) q = q.Where(x => x.FlagIsMonth == flagIsMonth);
            var items = await q.OrderByDescending(x => x.RptDBDH5TCode).Take(500)
                .Select(x => new { x.RptDBDH5TCode, x.FlagIsMonth, x.CreatedDate, x.CreatedBy, x.UpdatedDate, x.UpdatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #541 GET chi tiết 1 bản ghi — port `Rpt_DuBaoDatHang5THTMVGetX` (`:14420-14709`): trả header + Detail (theo
        // Spec/Model) + DetailForModel (group theo ModelCode, SUM các cột rồi tính lại md_TotalBHTB/md_QtyTBBHMonthN..N4
        // — `:14582-14641`). Cả 2 mức đều TÍNH LẠI QtyTBBHMonthN../TotalBHTB từ TotalStorage/QtyChoose/QtyPlanMonthN..N4
        // tại thời điểm đọc (nguồn không tin cột lưu, xem comment entity Detail) — KHÔNG đọc cột stored tương ứng.
        app.MapGet("/api/reports/dubaodathang-5t-htmv/{rptDBDH5TCode}", async (string rptDBDH5TCode, AppDbContext db, ITenantContext t) =>
        {
            var header = await db.RptDuBaoDatHang5THTMVs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RptDBDH5TCode == rptDBDH5TCode);
            if (header is null) return Results.NotFound(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_NotFound", rptDBDH5TCode });
            var details = await db.RptDuBaoDatHang5THTMVDetails.Where(x => x.OrgId == t.OrgId && x.RptDBDH5TCode == rptDBDH5TCode).AsNoTracking().ToListAsync();

            static decimal TBBH(decimal totalStorage, decimal qtyChoose, decimal qtyPlanMonth)
                => qtyChoose == 0 ? 0 : (totalStorage + qtyPlanMonth) / qtyChoose - 3;

            var detailOut = details.Select(d =>
            {
                var totalStorage = d.TotalStorage ?? 0; var qtyChoose = d.QtyChoose ?? 0;
                return new
                {
                    d.SpecCode, d.ModelCode,
                    d.QtySellCusMonth12, d.QtySellCusMonth6, d.QtySellCusMonth3, d.QtySellCusMonth1,
                    d.QtyChoose, d.QtyStorageDealer, d.QtyBODealer, d.QtyStorageHTV, d.QtyBOHTMV, d.TotalStorage,
                    d.QtyPlanMonthN, d.QtyPlanMonthN1, d.QtyPlanMonthN2, d.QtyPlanMonthN3, d.QtyPlanMonthN4,
                    QtyTBBHMonthN = TBBH(totalStorage, qtyChoose, d.QtyPlanMonthN ?? 0),
                    QtyTBBHMonthN1 = TBBH(totalStorage, qtyChoose, d.QtyPlanMonthN1 ?? 0),
                    QtyTBBHMonthN2 = TBBH(totalStorage, qtyChoose, d.QtyPlanMonthN2 ?? 0),
                    QtyTBBHMonthN3 = TBBH(totalStorage, qtyChoose, d.QtyPlanMonthN3 ?? 0),
                    QtyTBBHMonthN4 = TBBH(totalStorage, qtyChoose, d.QtyPlanMonthN4 ?? 0),
                };
            }).ToList();

            var detailForModel = details.GroupBy(x => x.ModelCode).Select(g =>
            {
                var mdQtyChoose = g.Sum(x => x.QtyChoose ?? 0);
                var mdTotalStorage = g.Sum(x => x.TotalStorage ?? 0);
                decimal MdTBBH(decimal qtyPlanMonth) => mdQtyChoose == 0 ? 0 : (mdTotalStorage + qtyPlanMonth) / mdQtyChoose - 3;
                return new
                {
                    ModelCode = g.Key,
                    md_QtySellCusMonth12 = g.Sum(x => x.QtySellCusMonth12 ?? 0), md_QtySellCusMonth6 = g.Sum(x => x.QtySellCusMonth6 ?? 0),
                    md_QtySellCusMonth3 = g.Sum(x => x.QtySellCusMonth3 ?? 0), md_QtySellCusMonth1 = g.Sum(x => x.QtySellCusMonth1 ?? 0),
                    md_QtyChoose = mdQtyChoose,
                    md_QtyStorageDealer = g.Sum(x => x.QtyStorageDealer ?? 0), md_QtyBODealer = g.Sum(x => x.QtyBODealer ?? 0),
                    md_QtyStorageHTV = g.Sum(x => x.QtyStorageHTV ?? 0), md_QtyBOHTMV = g.Sum(x => x.QtyBOHTMV ?? 0),
                    md_TotalStorage = mdTotalStorage,
                    md_QtyPlanMonthN = g.Sum(x => x.QtyPlanMonthN ?? 0), md_QtyPlanMonthN1 = g.Sum(x => x.QtyPlanMonthN1 ?? 0),
                    md_QtyPlanMonthN2 = g.Sum(x => x.QtyPlanMonthN2 ?? 0), md_QtyPlanMonthN3 = g.Sum(x => x.QtyPlanMonthN3 ?? 0),
                    md_QtyPlanMonthN4 = g.Sum(x => x.QtyPlanMonthN4 ?? 0),
                    md_TotalBHTB = mdQtyChoose == 0 ? 0 : mdTotalStorage / mdQtyChoose,
                    md_QtyTBBHMonthN = MdTBBH(g.Sum(x => x.QtyPlanMonthN ?? 0)), md_QtyTBBHMonthN1 = MdTBBH(g.Sum(x => x.QtyPlanMonthN1 ?? 0)),
                    md_QtyTBBHMonthN2 = MdTBBH(g.Sum(x => x.QtyPlanMonthN2 ?? 0)), md_QtyTBBHMonthN3 = MdTBBH(g.Sum(x => x.QtyPlanMonthN3 ?? 0)),
                    md_QtyTBBHMonthN4 = MdTBBH(g.Sum(x => x.QtyPlanMonthN4 ?? 0)),
                };
            }).ToList();

            return Results.Ok(new
            {
                header = new { header.RptDBDH5TCode, header.FlagIsMonth, header.CreatedDate, header.CreatedBy, header.UpdatedDate, header.UpdatedBy, header.LogLUDateTime, header.LogLUBy },
                detail = detailOut, detailForModel,
            });
        }).RequireAuthorization();


        // #541 POST tạo mới — port `Rpt_DuBaoDatHang5THTMV_SaveX` (`:14847-15340`). Mã `RptDBDH5TCode` sinh tự động nếu
        // không truyền (nguồn sinh qua `SequenceGetForDMS_New20210626` — Mini dùng timestamp). Theo đúng nguồn
        // (`:15282/15289-15298`), các dòng detail luôn khởi tạo `QtyChoose=0`/`QtyPlanMonthN..N4=0` — chỉ sửa được
        // qua route update-plan bên dưới (`UpdateMulti`).
        app.MapPost("/api/reports/dubaodathang-5t-htmv", async (RptDuBaoDatHang5THTMVCreateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Details is null || dto.Details.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "Details", message = "Details không được rỗng." });
            var userCode = user.Identity?.Name ?? "WSHTC";
            var now = DateTime.Now;
            var code = string.IsNullOrWhiteSpace(dto.RptDBDH5TCode) ? $"DBDH5T{now:yyyyMMddHHmmssfff}" : dto.RptDBDH5TCode!.Trim();
            if (await db.RptDuBaoDatHang5THTMVs.AnyAsync(x => x.OrgId == t.OrgId && x.RptDBDH5TCode == code))
                return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_SaveX_RptDBDH5TCodeExisted", rptDBDH5TCode = code });

            db.RptDuBaoDatHang5THTMVs.Add(new RptDuBaoDatHang5THTMV
            {
                OrgId = t.OrgId, RptDBDH5TCode = code, FlagIsMonth = dto.FlagIsMonth,
                CreatedDate = now, CreatedBy = userCode, LogLUDateTime = now, LogLUBy = userCode,
            });
            foreach (var d in dto.Details)
                db.RptDuBaoDatHang5THTMVDetails.Add(new RptDuBaoDatHang5THTMVDetail
            {
                OrgId = t.OrgId, RptDBDH5TCode = code, SpecCode = d.SpecCode, ModelCode = d.ModelCode,
                QtySellCusMonth12 = d.QtySellCusMonth12, QtySellCusMonth6 = d.QtySellCusMonth6,
                QtySellCusMonth3 = d.QtySellCusMonth3, QtySellCusMonth1 = d.QtySellCusMonth1,
                QtyChoose = 0, QtyStorageDealer = d.QtyStorageDealer, QtyBODealer = d.QtyBODealer,
                QtyStorageHTV = d.QtyStorageHTV, QtyBOHTMV = d.QtyBOHTMV, TotalStorage = d.TotalStorage,
                TotalBHTB = 0, QtyPlanMonthN = 0, QtyPlanMonthN1 = 0, QtyPlanMonthN2 = 0, QtyPlanMonthN3 = 0, QtyPlanMonthN4 = 0,
                QtyTBBHMonthN = 0, QtyTBBHMonthN1 = 0, QtyTBBHMonthN2 = 0, QtyTBBHMonthN3 = 0, QtyTBBHMonthN4 = 0,
                FlagIsMonth = dto.FlagIsMonth, LogLUDateTime = now, LogLUBy = userCode,
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { rptDBDH5TCode = code, detailCount = dto.Details.Count });
        }).RequireAuthorization();


        // #541 POST sửa kế hoạch — port `Rpt_DuBaoDatHang5THTMV_UpdateMulti` (`:15342-15671`): khoá match
        // `(RptDBDH5TCode, SpecCode)` (`:15620-15621`), guard `QtyChoose`/`QtyPlanMonthN..N4` >= 0 (nguồn ném lỗi nếu
        // âm, `:15474-15550`), và cập nhật `UpdatedDate`/`UpdatedBy`/`LogLUDateTime`/`LogLUBy` trên header (`:15625-15635`).
        app.MapPost("/api/reports/dubaodathang-5t-htmv/{rptDBDH5TCode}/update-plan", async (string rptDBDH5TCode, List<RptDuBaoDatHang5THTMVPlanDto> lines, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var header = await db.RptDuBaoDatHang5THTMVs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RptDBDH5TCode == rptDBDH5TCode);
            if (header is null) return Results.NotFound(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_NotFound", rptDBDH5TCode });
            if (lines is null || lines.Count == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "Lines", message = "Danh sách dòng không được rỗng." });
            foreach (var l in lines)
            {
                if (l.QtyChoose < 0) return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_InvalidQtyChoose", specCode = l.SpecCode });
                if (l.QtyPlanMonthN < 0) return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_InvalidQtyPlanMonthN", specCode = l.SpecCode });
                if (l.QtyPlanMonthN1 < 0) return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_InvalidQtyPlanMonthN1", specCode = l.SpecCode });
                if (l.QtyPlanMonthN2 < 0) return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_InvalidQtyPlanMonthN2", specCode = l.SpecCode });
                if (l.QtyPlanMonthN3 < 0) return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_InvalidQtyPlanMonthN3", specCode = l.SpecCode });
                if (l.QtyPlanMonthN4 < 0) return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_InvalidQtyPlanMonthN4", specCode = l.SpecCode });
            }
            var userCode = user.Identity?.Name ?? "WSHTC";
            var now = DateTime.Now;
            var updated = 0;
            foreach (var l in lines)
            {
                var row = await db.RptDuBaoDatHang5THTMVDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RptDBDH5TCode == rptDBDH5TCode && x.SpecCode == l.SpecCode);
                if (row is null) continue;
                row.QtyChoose = l.QtyChoose; row.QtyPlanMonthN = l.QtyPlanMonthN; row.QtyPlanMonthN1 = l.QtyPlanMonthN1;
                row.QtyPlanMonthN2 = l.QtyPlanMonthN2; row.QtyPlanMonthN3 = l.QtyPlanMonthN3; row.QtyPlanMonthN4 = l.QtyPlanMonthN4;
                row.LogLUDateTime = now; row.LogLUBy = userCode;
                updated++;
            }
            header.UpdatedDate = now; header.UpdatedBy = userCode; header.LogLUDateTime = now; header.LogLUBy = userCode;
            await db.SaveChangesAsync();
            return Results.Ok(new { rptDBDH5TCode, updatedCount = updated });
        }).RequireAuthorization();


        // ===== 🏆🔴 #Round147 `TST_Mst_PartGroup_Get`/`TST_Mst_PartType_Get` (LIVE, `BizCarSv.Service.cs:18136/:17862`) =====
        app.MapGet("/api/tstmstpartgroups", async (AppDbContext db, ITenantContext t, bool? all) =>
        {
            var qry = db.TstMstPartGroups.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            var items = await qry.OrderBy(x => x.GroupCode).Take(500)
                .Select(x => new { x.Id, x.GroupCode, x.GroupName, x.FlagActive, x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #Round147 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/tstmstpartgroups/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.TstMstPartGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_PartGroup_NotFound", code = c });
            return Results.Ok(new { row.Id, row.GroupCode, row.GroupName, row.FlagActive, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/tstmstpartgroups", async (TstMstPartGroupDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.GroupCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_PartGroup_Create_InvalidGroupCode", field = "GroupCode", message = "Chưa nhập mã nhóm phụ tùng TST." });
            var name = (dto.GroupName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_PartGroup_Create_InvalidGroupName", field = "GroupName", message = "Chưa nhập tên nhóm phụ tùng TST." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = await db.TstMstPartGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupCode == code);
            if (row is null)
            {
                row = new TstMstPartGroup
                {
                    OrgId = t.OrgId,
                    GroupCode = code,
                    GroupName = name,
                    FlagActive = fa,
                    CreatedAt = now,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? who,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    UpdatedAt = now
                };
                db.TstMstPartGroups.Add(row);
                await db.SaveChangesAsync();
                return Results.Ok(new { row.Id, row.GroupCode, row.GroupName, row.FlagActive, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, updated = false });
            }
            row.GroupName = name;
            row.FlagActive = fa;
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.GroupCode, row.GroupName, row.FlagActive, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, updated = true });
        }).RequireAuthorization();


        app.MapPost("/api/tstmstpartgroups/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.TstMstPartGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_PartGroup_NotFound", id });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.GroupCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/tstmstpartgroups/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.TstMstPartGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_PartGroup_NotFound", code = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.GroupCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/tstmstpartgroups/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.TstMstPartGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_PartGroup_NotFound", code = c });
            db.TstMstPartGroups.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();


        app.MapGet("/api/tstmstparttypes", async (AppDbContext db, ITenantContext t, bool? all) =>
        {
            var qry = db.TstMstPartTypes.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            var items = await qry.OrderBy(x => x.TypeCode).Take(500)
                .Select(x => new { x.Id, x.TypeCode, x.TypeName, x.FlagActive, x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #Round147 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/tstmstparttypes/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.TstMstPartTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TypeCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_PartType_NotFound", code = c });
            return Results.Ok(new { row.Id, row.TypeCode, row.TypeName, row.FlagActive, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/tstmstparttypes", async (TstMstPartTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.TypeCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "TypeCode", message = "Chưa nhập mã loại phụ tùng TST." });
            var name = (dto.TypeName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_PartType_Create_InvalidTypeName", field = "TypeName", message = "Chưa nhập tên loại phụ tùng TST." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = await db.TstMstPartTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TypeCode == code);
            if (row is null)
            {
                row = new TstMstPartType
                {
                    OrgId = t.OrgId,
                    TypeCode = code,
                    TypeName = name,
                    FlagActive = fa,
                    CreatedAt = now,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? who,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    UpdatedAt = now
                };
                db.TstMstPartTypes.Add(row);
                await db.SaveChangesAsync();
                return Results.Ok(new { row.Id, row.TypeCode, row.TypeName, row.FlagActive, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, updated = false });
            }
            row.TypeName = name;
            row.FlagActive = fa;
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.TypeCode, row.TypeName, row.FlagActive, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, updated = true });
        }).RequireAuthorization();


        app.MapPost("/api/tstmstparttypes/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.TstMstPartTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_PartType_NotFound", id });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.TypeCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/tstmstparttypes/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.TstMstPartTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TypeCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_PartType_NotFound", code = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.TypeCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/tstmstparttypes/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.TstMstPartTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TypeCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_PartType_NotFound", code = c });
            db.TstMstPartTypes.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();


        // ===== Thư viện kỹ thuật (TechnicalLibrary — port 1:1 FrmSer_Technical_Library, TCMotor DMSCarSv) =====
        app.MapGet("/api/technicallibraries", async (AppDbContext db, ITenantContext t, string? model, string? q, bool? all) =>
        {
            var qry = db.TechnicalLibraries.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.IsActive == "1");
            if (!string.IsNullOrWhiteSpace(model)) qry = qry.Where(x => x.Model == model);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.TechnicalLibraryCode.Contains(q!) || x.ReRepairRemark!.Contains(q!) || x.ReRepairReason!.Contains(q!) || x.PlateNo!.Contains(q!));
            var items = await qry.OrderByDescending(x => x.Id).Take(500).Select(x => new {
                x.Id, x.TechnicalLibraryCode, x.DealerCode, x.PlateNo, x.Model, x.Engine, x.Gear, x.Version, x.ReRepairType,
                x.ReRepairRemark, x.ReRepairFeedback, x.ReRepairReason, x.ReRepairSolution,  x.ExclusionTest, x.Type, x.IsActive, x.CreatedBy, x.CreatedAt
            }).ToListAsync();
            // #1513: nguồn `Ser_Technical_Library_GetWH` (BizCarSv.ZTemp.cs:25336) → thân thật `Ser_Technical_Library_GetX`
            //   (:25044) SELECT `t.MyIdxSeq, srl.*, md.DealerName` (INNER JOIN Mst_Dealer md ON srl.DealerCode = md.DealerCode)
            //   ⇒ cột ECHO `DealerName` LUÔN được trả ra. Port cũ bỏ sót (bài học #542/#552).
            var dealerCodes = items.Where(x => !string.IsNullOrWhiteSpace(x.DealerCode)).Select(x => x.DealerCode!).Distinct().ToList();
            var dealerMap = (await db.Dealers.Where(x => x.OrgId == t.OrgId && dealerCodes.Contains(x.DealerCode))
                    .Select(x => new { x.DealerCode, x.DealerName }).ToListAsync())
                .GroupBy(x => x.DealerCode).ToDictionary(g => g.Key, g => g.First().DealerName);
            var itemsEcho = items.Select(x => new {
                x.Id, x.TechnicalLibraryCode, x.DealerCode, x.PlateNo, x.Model, x.Engine, x.Gear, x.Version, x.ReRepairType,
                x.ReRepairRemark, x.ReRepairFeedback, x.ReRepairReason, x.ReRepairSolution, x.ExclusionTest, x.Type, x.IsActive, x.CreatedBy, x.CreatedAt,
                DealerName = dealerMap.TryGetValue(x.DealerCode ?? "", out var dn) ? dn : null }).ToList();
            return Results.Ok(new { count = itemsEcho.Count, items = itemsEcho });
        }).RequireAuthorization();


        app.MapPost("/api/technicallibraries", async (TechnicalLibraryDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.Model)) return Results.BadRequest(new { error = "Chưa nhập Model." });
            if (string.IsNullOrWhiteSpace(dto.ReRepairRemark)) return Results.BadRequest(new { error = "Chưa nhập triệu chứng." });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var row = new TechnicalLibrary {
                OrgId = t.OrgId, TechnicalLibraryCode = "TLIB" + DateTime.Now.ToString("yyMMddHHmmss"),
                DealerCode = dto.DealerCode, PlateNo = dto.PlateNo, Model = dto.Model.Trim(), Engine = dto.Engine, Gear = dto.Gear, ReRepairType = dto.ReRepairType,
                ReRepairRemark = dto.ReRepairRemark, ReRepairReason = dto.ReRepairReason, ReRepairSolution = dto.ReRepairSolution, ReRepairFeedback = dto.ReRepairFeedback, ExclusionTest = dto.ExclusionTest,   // #395
                // #1029 §12: ba cột nguồn `Ser_Technical_Library_Save` ghi mà port cũ thiếu hoàn toàn.
                Version = dto.Version, Type = dto.Type,
                // #926 §12: nguồn Ser_Technical_Library_Add ghi IsActive = Flag.Inactive ("0") khi tạo mới — bài viết
                // chờ DUYỆT (Ser_Technical_Library_Approve) mới hiển thị/dùng được. Port cũ bật Active ngay, bỏ qua
                // toàn bộ vòng duyệt.
                IsActive = "0", CreatedBy = by, CreatedAt = DateTime.Now,
                // #1090: nguon con ghi CreatedDate + LogLUDateTime/LogLUBy (cung actor voi CreatedBy) khi TAO.
                CreatedDate = DateTime.Now, LogLUDateTime = DateTime.Now, LogLUBy = by,
            };
            db.TechnicalLibraries.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.TechnicalLibraryCode, row.Model, row.CreatedBy, row.IsActive,
                pendingApproval = "cho duyet qua POST /api/technicallibraries/{code}/approve" });
        }).RequireAuthorization();


        // #1029 `Ser_Technical_Library_Update` (LIVE, `BizCarSv.ZTemp.cs:26395`) — TỪNG CHƯA TỪNG PORT (chỉ có
        // Add/Approve/Delete). Nguồn cập nhật ĐÚNG 12 cột (không đụng DealerCode/IsActive/CreatedBy/CreatedDate —
        // những cột đó thuộc nhánh tạo/duyệt riêng): PlateNo/Model/Engine/Gear/Version/ReRepairType/ReRepairRemark/
        // ReRepairFeedback/ReRepairReason/ReRepairSolution/ExclusionTest/Type.
        app.MapPut("/api/technicallibraries/{code}", async (string code, TechnicalLibraryDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var libCode = code.Trim().ToUpperInvariant();
            var row = await db.TechnicalLibraries.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TechnicalLibraryCode == libCode);
            if (row is null) return Results.NotFound(new { error = "Ser_Technical_Library_Add_Ser_Technical_LibraryTblNotFound", code = libCode });
            row.PlateNo = dto.PlateNo; row.Model = dto.Model; row.Engine = dto.Engine; row.Gear = dto.Gear;
            row.Version = dto.Version; row.ReRepairType = dto.ReRepairType; row.ReRepairRemark = dto.ReRepairRemark;
            row.ReRepairFeedback = dto.ReRepairFeedback; row.ReRepairReason = dto.ReRepairReason;
            row.ReRepairSolution = dto.ReRepairSolution; row.ExclusionTest = dto.ExclusionTest; row.Type = dto.Type;
            // #1154: Ser_Technical_Library_Update (ZTemp.cs:26395) ghi LogLUDateTime/LogLUBy = strPartnerUserCode
            // (khong dung DealerCode/IsActive/CreatedBy nhu comment tren da xac nhan) — port cu bo sot 2 cot nay.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.TechnicalLibraryCode, row.Model, row.Version, row.Type,
                sourceDoesNotTouchDealerCodeOrIsActive = true });
        }).RequireAuthorization();


        // #926 `Ser_Technical_Library_Approve` (LIVE, `BizCarSv.ZTemp.cs:32420`) — guard nguồn CHỈ duyệt được bài
        // đang Inactive ("0"); tham số Remark nguồn NHẬN nhưng KHÔNG GHI cột nào (dead input, giữ nguyên 1:1).
        app.MapPost("/api/technicallibraries/{code}/approve", async (string code, TechnicalLibraryApproveDto? dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var libCode = code.Trim().ToUpperInvariant();
            var row = await db.TechnicalLibraries.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TechnicalLibraryCode == libCode);
            if (row is null) return Results.NotFound(new { error = "Ser_Technical_Library_CheckDB_TechnicalLibraryCodeNotFound", code = libCode });
            if (row.IsActive != "0")
                return Results.BadRequest(new { error = "Ser_Technical_Library_CheckDB_TechnicalLibraryCodeNotFound", detail = "Chỉ duyệt được bài đang chờ duyệt (Inactive)." });
            row.IsActive = "1";
            // #1155: nguồn Ser_Technical_Library_Approve (ZTemp.cs:26228) ghi IsActive/LogLUDateTime/LogLUBy
            // TRONG CÙNG một câu update — port cũ bỏ sót 2 cột nhật ký.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.TechnicalLibraryCode, row.IsActive,
                remarkNotPersisted = "nguon nhan strRemark nhung khong ghi cot nao — giu dung 1:1, khong bia cot moi" });
        }).RequireAuthorization();


        app.MapPost("/api/technicallibraries/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var row = await db.TechnicalLibraries.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.IsActive = row.IsActive == "1" ? "0" : "1";
            // #1155: chieu bat (0->1) khop dung Ser_Technical_Library_Approve (ghi kem LogLUBy); chieu tat chua
            // co ham nguon rieng — ap dung cung quy uoc (khong de trong dau vet) nhu #1153.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.IsActive });
        }).RequireAuthorization();


        // #927 `Ser_Technical_Library_Delete` (LIVE, `BizCarSv.ZTemp.cs:32847`) — XOÁ CỨNG, chưa từng có đường xoá.
        // Guard nguồn: bản ghi phải tồn tại đúng theo (TechnicalLibraryCode, DealerCode) mới xoá được.
        app.MapDelete("/api/technicallibraries/{code}", async (string code, string dealerCode, AppDbContext db, ITenantContext t) =>
        {
            var libCode = code.Trim().ToUpperInvariant();
            var row = await db.TechnicalLibraries.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.TechnicalLibraryCode == libCode && x.DealerCode == dealerCode);
            if (row is null) return Results.NotFound(new { error = "Ser_Technical_Library_CheckDB_TechnicalLibraryCodeNotFound", code = libCode, dealerCode });
            db.TechnicalLibraries.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = libCode });
        }).RequireAuthorization();


        // ===== Master nhà cung cấp phụ tùng (SerMstSupplier — port 1:1 FrmMstSupplierCreate/Search, TCMotor DMSCarSv) =====
        // #380 bản CHUẨN của Ser_MST_Supplier (song sinh ServiceSupplier đã gộp vào). Nguồn: MstSupplierService.MstSupplierSearch/GetAll
        //   lọc theo strDealerCode; ValidateInput (FrmMstSupplierCreate:80-99) bắt buộc Mã + Tên + Địa chỉ.
        // #5858 — bổ sung supplierCode/supplierName/address cho đúng `MstSupplierSearch` (`FrmMstSupplierSearch`,
        // `MstSupplierService.cs:63`): nguồn truyền BA bộ lọc ĐỘC LẬP (mỗi ô nhập RIÊNG, AND với nhau qua
        // `like %…%`), KHÁC hẳn `q` cũ (OR gộp code/name trong MỘT ô). Giữ `q` để không phá caller cũ.
        app.MapGet("/api/sersuppliers", async (AppDbContext db, ITenantContext t, string? q, bool? all, string? dealer, string? dealerCode,
            string? supplierCode, string? supplierName, string? address) =>
        {
            var qry = db.SerMstSuppliers.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(dealerCode)) qry = qry.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.SupplierCode.Contains(q!) || x.SupplierName!.Contains(q!));
            if (!string.IsNullOrWhiteSpace(dealer)) qry = qry.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(supplierCode)) qry = qry.Where(x => x.SupplierCode.Contains(supplierCode!));
            if (!string.IsNullOrWhiteSpace(supplierName)) qry = qry.Where(x => x.SupplierName != null && x.SupplierName.Contains(supplierName!));
            if (!string.IsNullOrWhiteSpace(address)) qry = qry.Where(x => x.Address != null && x.Address.Contains(address!));
            var items = await qry.OrderBy(x => x.SupplierCode).Take(500).Select(x => new { x.Id, x.SupplierCode, x.SupplierName, x.Address, x.Phone, x.Fax, x.ContactName, x.ContactPhone, x.DealerCode, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt, x.SupplierID /*merge session-a*/  }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== 🔴 #1522 `SerSupplierGetForCode` (LIVE, `BizCarSv.Inventory.Master.cs:934`, WS `HTCWSCarSv/WSCarSv.asmx.cs:13840`) =====
        // Nguồn SELECT **CHỈ 4 cột** `sup.SupplierID, sup.SupplierName, sup.SupplierCode, sup.Address`
        //   từ `Ser_MST_Supplier sup` với HAI bộ lọc dạng DANH SÁCH `|` (`BuildClause`):
        //   `sup.DealerCode` (strDealerCodeConditionList) · `sup.IsActive` (strIsActiveConditionList).
        // ⚠️ KHÁC `SerSupplierGet` (route `/api/sersuppliers` ở trên): hàm này KHÔNG `SELECT *`, KHÔNG lọc `q`/`all`,
        //   và lọc DealerCode/IsActive theo DANH SÁCH `|` (không phải một giá trị). Đây là GAP thật (grep tên = 0 hit).
        // 3B: hai cây nguồn (V20 vs V20.2023.Release) — thân hàm md5 KHỚP (a8fe4869).
        app.MapGet("/api/sersuppliers/getforcode", async (AppDbContext db, ITenantContext t,
            string? dealerCodeList, string? isActiveList) =>
        {
            var qry = db.SerMstSuppliers.Where(x => x.OrgId == t.OrgId);
            // BuildClause("and", "sup.DealerCode", strDealerCodeConditionList, "@p") — danh sách phân tách bằng '|'.
            if (!string.IsNullOrWhiteSpace(dealerCodeList))
            {
                var dl = dealerCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.DealerCode != null && dl.Contains(x.DealerCode));
            }
            if (!string.IsNullOrWhiteSpace(isActiveList))
            {
                var act = isActiveList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => act.Contains(x.FlagActive));
            }
            // Nguồn chỉ chiếu 4 cột — giữ đúng, KHÔNG echo thêm (khác SerSupplierGet SELECT *).
            var items = await qry.OrderBy(x => x.SupplierCode)
                .Select(x => new { x.SupplierID, x.SupplierName, x.SupplierCode, x.Address })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1522 = "#1522: SerSupplierGetForCode — BizCarSv.Inventory.Master.cs:934, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:13840",
                sourceSelectsFourColumnsOnly = "#1522: nguon CHI chieu SupplierID/SupplierName/SupplierCode/Address (KHONG phai SELECT *) — khac SerSupplierGet",
                twoTreesMatch = "3B: than ham SerSupplierGetForCode md5 KHOP giua V20 va V20.2023.Release (a8fe4869)" });
        }).RequireAuthorization();


        // Chi tiết 1 nhà cung cấp theo mã NCC
        app.MapGet("/api/sersuppliers/{supplierCode}", async (string supplierCode, string? dealerCode, AppDbContext db, ITenantContext t) =>
        {
            var code = (supplierCode ?? "").Trim().ToUpperInvariant();
            var q = db.SerMstSuppliers.Where(x => x.OrgId == t.OrgId && x.SupplierCode.ToUpper() == code);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode.Trim());
            var row = await q.FirstOrDefaultAsync();
            if (row is null) return Results.NotFound(new { error = "Không tìm thấy nhà cung cấp.", code = "ErrCarSv.Ser_Mst_Supplier_NotFound", supplierCode = code, dealerCode });
            return Results.Ok(new
            {
                row.Id, row.SupplierCode, row.SupplierName, row.Address, row.Phone, row.Fax,
                row.ContactName, row.ContactPhone, row.DealerCode, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt, row.SupplierID
            });
        }).RequireAuthorization();


        app.MapPost("/api/sersuppliers", async (SerSupplierDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var code = (dto.SupplierCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "Chưa nhập mã nhà cung cấp.", code = "ErrCarSv.Ser_Mst_Supplier_CodeEmpty" });
            if (string.IsNullOrWhiteSpace(dto.SupplierName)) return Results.BadRequest(new { error = "Chưa nhập tên nhà cung cấp.", code = "ErrCarSv.Ser_Mst_Supplier_NameEmpty" });
            if (string.IsNullOrWhiteSpace(dto.Address)) return Results.BadRequest(new { error = "Chưa nhập địa chỉ.", code = "ErrCarSv.Ser_Mst_Supplier_AddressEmpty" });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1") return Results.BadRequest(new { error = "Trạng thái hoạt động không hợp lệ.", code = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch" });
            if (!string.IsNullOrWhiteSpace(dto.Phone) && !dto.Phone!.All(c => char.IsDigit(c) || c is ' ' or '-' or '+' or '(' or ')')) return Results.BadRequest(new { error = "Số điện thoại không hợp lệ." });
            // #911 §12: nguồn khoá trùng theo (SupplierCode, DealerCode, IsActive) — thiếu DealerCode thì hai đại lý
            // không thể cùng dùng một mã NCC (điều nguồn cho phép).
            // `SerSupplierCreate` (BizCarSv.Inventory.Master.cs:259): checkExistSupplierCode(SupplierCode, DealerCode, IsActive) ⇒ `Ser_Mst_Supplier_Exist`,
            // rồi checkSupplierFieldEmpty: Code → Name → Address → DealerCode (`Ser_Mst_Supplier_DealerEmpty`). Sửa dữ liệu dùng PUT /api/sersuppliers/{supplierCode}.
            // Trước đây POST là UPSERT (nuốt guard trùng mã) và nhận DealerCode rỗng.
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Chưa chọn đại lý.", code = "ErrCarSv.Ser_Mst_Supplier_DealerEmpty" });
            var activeNew = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive!;
            if (await db.SerMstSuppliers.AnyAsync(x => x.OrgId == t.OrgId && x.SupplierCode.ToUpper() == code.ToUpper() && x.DealerCode == dto.DealerCode && x.FlagActive == activeNew))
                return Results.BadRequest(new { error = "Mã nhà cung cấp đã tồn tại.", code = "ErrCarSv.Ser_Mst_Supplier_Exist", supplierCode = code, dealerCode = dto.DealerCode });
            SerMstSupplier? row = null;
            var by1073 = (partnerUserCode ?? "system").Trim(); var now1073 = DateTime.Now;
            // #1073: Create ghi VÔ ĐIỀU KIỆN cả 4 cột nhật ký; Update chỉ ghi lại LogLU*.
            if (row is null) { row = new SerMstSupplier { OrgId = t.OrgId, SupplierCode = code, DealerCode = dto.DealerCode, CreatedDate = dto.CreatedDate ?? now1073, CreatedBy = dto.CreatedBy ?? by1073, CreatedAt = dto.CreatedAt ?? now1073, UpdatedAt = now1073 }; db.SerMstSuppliers.Add(row); }
            row.SupplierName = dto.SupplierName; row.Address = dto.Address; row.Phone = dto.Phone; row.Fax = dto.Fax; row.UpdatedAt = now1073;
            row.ContactName = dto.ContactName; row.ContactPhone = dto.ContactPhone; row.DealerCode = dto.DealerCode;
            row.LogLUDateTime = now1073; row.LogLUBy = by1073;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.SupplierCode, row.SupplierName, row.DealerCode, row.FlagActive, row.ContactName, row.ContactPhone, row.Address, row.Phone, row.Fax, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #818 PARITY NHÀ CUNG CẤP PHỤ TÙNG — `SerSupplier{Create,Update,Delete,Get,GetForCode}` =====
        // Mini port khối này **từ FORM** (`FrmMstSupplierCreate/Search`) chứ chưa đối chiếu **biz**. Năm hàm trong
        // `BizCarSv.Inventory.Master.cs`, **cả năm LIVE** qua web WS:
        //   `:259 Create` md5 `c17495d0` (183 dòng, `Raise`=0, `SaveData`=**3**) — `WS:14181`
        //   `:451 Update` md5 `2480a044` (170, `Raise`=0, `SaveData`=**3**)      — `WS:14227`
        //   `:629 Delete` md5 `1587e0a9` (151, `Raise`=**1**)                     — `WS:14266`
        //   `:787 Get`    md5 `e385fb2c` (137)                                    — `WS:14301`
        //   `:934 GetForCode` md5 `05332814` (119)                                — `WS:14336`
        //   **BƯỚC 3B**: `Inventory.Master.cs` **2104** dòng trên **cả hai** máy; md5 `Update` trên 150 = `2480a044` **KHỚP**.
        //
        // ⚪ **`Raise`=0 KHÔNG có nghĩa là không guard** (#403, khuôn #747/#760): trích trọn `#region // Check`:
        //   Create → `checkExistSupplierCode(...)` + `checkSupplierFieldEmpty(...)`
        //   Update → `checkExistSupplier(...)` + `checkExistSupplierCodeModify(...)`
        //   Delete → `Ser_Inv_StockIn_Exist_NotDelete_Supplier` (không xoá được NCC **đã có phiếu nhập**).
        //
        // 🔴🔴🔴 **GAP 1 — PHẠM VI LỌC CỦA GUARD TRÙNG MÃ LỆCH GIỮA CREATE VÀ UPDATE** (đúng chỗ #404 cảnh báo)
        //   `checkExistSupplierCode` (dùng khi **TẠO**):
        //     `GetTableContents(dbAction, "Ser_MST_Supplier", "top 1 *", "",`
        //     `    "SupplierCode","=",strSupplierCode, "DealerCode","=",strDealerCode, "IsActive","=",**strIsActive**)`
        //   `checkExistSupplierCodeModify` (dùng khi **SỬA**):
        //     `… "SupplierID","<>",strSupplierID, "SupplierCode","=",…, "DealerCode","=",…, "IsActive","=",**"1"**)`
        //   ⇒ Bản **TẠO** kiểm trùng **trong cùng nhóm `IsActive` của bản ghi sắp tạo** (lời gọi truyền thẳng
        //     `strIsActive`), còn bản **SỬA** kiểm cứng `"1"`.
        //   ⇒ **Hệ quả**: tạo NCC mới với `IsActive = "0"` thì guard **chỉ tìm trong nhóm đã vô hiệu hoá** ⇒ **trùng mã
        //     với một NCC ĐANG HOẠT ĐỘNG vẫn tạo được**. Chiều ngược lại cũng vậy.
        //     ⇒ `Ser_MST_Supplier` có thể có **nhiều dòng cùng `SupplierCode` + `DealerCode`**, khác nhau `IsActive`.
        //   ⚪ Phần **đúng** của bản sửa: `"SupplierID","<>",strSupplierID` ⇒ **loại chính nó ra** (cùng khuôn đúng ở #807).
        //
        // 🔴🔴🔴 **GAP 2 — SỬA KHÔNG KIỂM TRƯỜNG BẮT BUỘC**
        //   Create gọi `checkSupplierFieldEmpty(ref alParamsCoupleError, strSupplierCode, strDealerCode,`
        //   `strSupplierName, strAddress, strIsActive)`. **Update KHÔNG gọi hàm này.**
        //   ⇒ **Sửa một NCC có thể xoá trắng tên và địa chỉ** trong khi **tạo mới** thì bắt buộc phải nhập.
        //   📌 Đây đúng dạng #404: "cặp create/update — phạm vi lọc lệch nhau là lỗ hổng hay gặp nhất", ở đây lệch
        //     **cả hai** chiều: một guard **khác phạm vi**, một guard **vắng hẳn**.
        //
        // 🔴 **GHI BA CSDL**: `_dbMain.SaveData("Ser_MST_Supplier", …)` · `_dbWH.SaveData(…)` ·
        //   `if (bNeedTransaction_Dealer) _dbDealer.SaveData(…)` ⇒ ba lần ghi độc lập (khuôn #812; nhánh `_dbDealer`
        //   có gác cờ nên **đúng** theo #748).
        // 🔴 **Tên cột nguồn là `IsActive`, Mini đang dùng `FlagActive`** trên entity `SerMstSupplier` ⇒ khi đối chiếu
        //   dữ liệu thật phải nhớ ánh xạ này (nguồn cũng có chỗ dùng `FlagActive` cho bảng khác — dễ lẫn).
        // 📌 Mini: bổ sung `PUT /api/sersuppliers/{supplierCode}` — **áp CẢ HAI** guard mà nguồn thiếu ở nhánh sửa,
        //   và kiểm trùng mã **không phân biệt `IsActive`**.
        // ===== 🔴🔴🔴 #819 PARITY KỸ THUẬT VIÊN — `SerEngineer*`: SỬA/XOÁ KHÔNG CHẠM CSDL ĐẠI LÝ =====
        // **Tám** hàm trong `BizCarSv.Service.cs` (+1 ở `ZTemp.cs`), **cả tám LIVE**. Có **hai bộ song song**:
        //   bộ thường: `:11072 Create` md5 `362087d3` · `:11272 Update` `408853bf` · `:11453 Delete` `117de396` · `:11601 Get`
        //   bộ `01`:   `:11773 Create01` `6da03fad` · `:11995 Update01` `558df1f5` · `:12189 Get01`
        //   thêm `SerEngineerGet_New20190625` (`ZTemp.cs:28186`) — **2** lời gọi.
        //   **BƯỚC 3B**: `Service.cs` **19588** dòng trên **cả hai** máy; md5 `Update` trên 150 = `408853bf` **KHỚP**.
        //
        // ⚪ **NGƯỢC VỚI #818 — ĐÂY LÀ CHỖ NGUỒN LÀM ĐÚNG CẶP CREATE/UPDATE (#404)**
        //   Create   → `CheckEngineerFieldEmpty` + `CheckExistEngineerNo`
        //   Update   → `CheckEngineerFieldEmpty` + `CheckExistEngineer` + `CheckExistEngineerNoModify`
        //   Create01 → `CheckEngineerFieldEmpty` + `CheckExistEngineerNo`
        //   Update01 → `CheckEngineerFieldEmpty` + `CheckExistEngineer` + `CheckExistEngineerNoModify`
        //   ⇒ **Cả bốn** đều kiểm trường bắt buộc; nhánh sửa còn **thêm** guard tồn tại. Đúng đối xứng —
        //     trái hẳn `SerSupplierUpdate` ở #818 (bỏ hẳn `checkSupplierFieldEmpty`). ⇒ **Không phải cả tầng đều lệch.**
        //
        // 🔴🔴🔴 **GAP THẬT: `Update` VÀ `Delete` BỎ HẲN NHÁNH CSDL ĐẠI LÝ**
        //   Đếm `SaveData` theo handle:
        //     `Create`    → `_dbMain` · `_dbWH` · **`_dbDealer`**   (3)
        //     `Create01`  → `_dbMain` · `_dbWH` · **`_dbDealer`**   (3)
        //     `Update01`  → `_dbMain` · `_dbWH` · **`_dbDealer`**   (3)  — có đủ `bNeedTransaction_Dealer`,
        //                   `_dbDealer.BeginTransaction()`, `CommitSafety/RollbackSafety(_dbDealer)`
        //     `Update`    → `_dbMain` · `_dbWH`                      (**2**) — **không có** `bNeedTransaction_Dealer`,
        //                   **không có** `_dbDealer.SaveData`; `_dbDealer` chỉ xuất hiện làm **tham số cho guard**
        //     `Delete`    → câu `delete from Ser_Engineer where EngineerID = @EngineerID` chạy qua
        //                   `_dbMain.ExecQuery(...)` và `_dbWH.ExecQuery(...)` — **không có** nhánh `_dbDealer`
        //   ⇒ **Sửa hoặc xoá kỹ thuật viên qua bộ không-`01` thì CSDL đại lý KHÔNG đổi**: tên KTV ở đại lý **đứng yên**,
        //     và **KTV đã xoá vẫn còn** ở đại lý ⇒ vẫn chọn được khi giao việc.
        //   📌 Đây **không phải** khuôn `bNeedTransaction_Dealer = false` ở WS Main (#748) — ở đó cờ **có tồn tại**
        //     và dòng `SaveData` **có mặt**, chỉ không chạy. Ở `Update`/`Delete` thì **dòng đó không được viết ra**.
        //     Bằng chứng nó là **thiếu sót** chứ không phải chủ ý: `Create` **cùng bộ** và `Update01` **đều có**.
        //
        // 🔴🔴 **`Delete` XOÁ CỨNG VÀ KHÔNG KIỂM RÀNG BUỘC**: guard duy nhất là `CheckExistEngineer` (tồn tại).
        //   So với `SerSupplierDelete` (#818) **có** `Ser_Inv_StockIn_Exist_NotDelete_Supplier` (không xoá NCC đã có
        //   phiếu nhập) ⇒ **hai màn master, hai mức bảo vệ khác nhau**: KTV **đang gắn lệnh sửa chữa / phiếu giao việc**
        //   vẫn xoá được, để lại khoá mồ côi.
        // ⚪ Câu `delete` chạy bằng **`ExecQuery`** chứ không phải `ExecNonQuery` — đúng bài học #742
        //   (`ExecQuery` **không** read-only, nó chỉ nghĩa là "chạy SQL, trả DataSet").
        // 📌 Mini: `PUT /api/engineers/{engineerNo}` — cập nhật **đủ cả ba phạm vi** như bộ `01`, và **chặn xoá** khi
        //   KTV còn được tham chiếu (điều nguồn không làm).
        // ===== ⚪🔴 #820 QUÉT KHUÔN "HÀM GHI BỎ NHÁNH `_dbDealer`" (#819) — CHỈ CÒN **MỘT** CA LIVE =====
        // #819 tìm ra `SerEngineerUpdate`/`Delete` bỏ hẳn nhánh CSDL đại lý. Trước khi coi đó là **khuôn**, đo cho hết
        // trên `TERP.BizCarSv/*.cs`.
        //
        // **Bước 1 — tổ hợp handle của mọi hàm có `SaveData`** (`M` = `_dbMain`, `W` = `_dbWH`, `D` = `_dbDealer`):
        //   **367** hàm — `MWD` **203** · `MW-` **91** · `M--` **67** · `M-D` 2 · `-W-` 2 · `-WD` 1 · `--D` 1.
        //   ⚠️ `MW-` **tự nó không phải lỗi**: rất nhiều bảng chỉ sống ở Main+WH. Cần tiêu chí chặt hơn.
        //
        // **Bước 2 — so theo BẢNG**: bảng nào có **cả** hàm ghi `_dbDealer` **lẫn** hàm không ghi? Ra một loạt
        //   (`Ser_RO` 23/20 · `Ser_Customer` 27/4 · `Ser_Car` 22/3 · `Ser_ROWarrantyReport` 15/4 · `Ser_Engineer` **3/1** …).
        //   Ba bảng có tỉ lệ lệch rõ nhất (`Ser_Car`, `Ser_Customer`, `Ser_Engineer`) cho **tám** hàm "thiếu `D`":
        //     `ProcessSaveCar01` · `ProcessUpdateCar` · `HTCMobileTVO_Ser_App_Create` · `SerCustomerCarSalesCreate` ·
        //     `Ser_Customer_Update01` · `CarSv_Ser_CustomerCar_Create` · `SerEngineerUpdate`.
        //
        // **Bước 3 — lọc LIVE/CHẾT (bước quyết định)**: đếm lời gọi từ **cả ba** đường vào:
        //     `SerEngineerUpdate`            → **WS gọi 1** ⇒ **LIVE**
        //     `HTCMobileTVO_Ser_App_Create`  → WS gọi 0, nội bộ 1 (**chỉ khai báo**) ⇒ **CHẾT**
        //       (cả hai WS gọi `…_Create_**New20210423**`, không gọi bản trần)
        //     `SerCustomerCarSalesCreate` · `Ser_Customer_Update01` · `CarSv_Ser_CustomerCar_Create` → **CHẾT** (y hệt)
        //     `ProcessSaveCar01` → chỉ được gọi từ `SerCustomerCarSalesCreate` (**chết**) ⇒ **nằm trong nhánh chết**
        //     `ProcessUpdateCar` → chỉ được gọi từ `Ser_Customer_Update01` (**chết**) ⇒ **nằm trong nhánh chết**
        //
        // ⚪ **KẾT LUẬN: khuôn này chỉ còn ĐÚNG MỘT ca LIVE — `SerEngineerUpdate`** (cộng `SerEngineerDelete`, mà phép
        //   quét **không** bắt được vì nó xoá bằng `ExecQuery` chứ không `SaveData`). ⇒ #819 là **cá biệt**, không phải
        //   bệnh của tầng ⇒ **càng đáng vá dứt điểm**, và **không** được suy rộng.
        // 📌 **Danh sách tự kiểm chứng**: phép quét độc lập tìm ra đúng `Ser_Engineer` 3-có/1-không và đúng tên
        //   `SerEngineerUpdate` — ca đã biết từ #819.
        // 📌 **Bài học đo lường**: "thiếu nhánh ghi" **phải lọc LIVE/CHẾT trước khi báo**. Nếu dừng ở bước 2 thì đã báo
        //   **8 lỗi** trong khi thật sự chỉ có **1** — bảy cái kia nằm trong khối hàm chết đã đo ở #795/#800.
        // ===== 🔴🔴🔴 #821 MÀN MỚI: XOÁ TỆP ĐÍNH KÈM ĐỢT GỬI MAIL — `Ser_Email_Attachment_Delete` =====
        // `BizCarSv.SendMail.cs:5137-5249` md5 `48642cf5` (105 dòng, `Raise`=**0**, `SaveData`=1). LIVE qua web WS.
        // **BƯỚC 3B**: md5 chuẩn hoá trên máy 150 = `48642cf5` **KHỚP** (file 5631 dòng cả hai máy, đã đo ở #813).
        // Chọn từ **44 site `Rows[0]` trần trụi** của #814 — `SendMail.cs` đứng đầu với **10** site; lọc LIVE:
        //   **8/9** site trong file này thuộc hàm **đang LIVE** (`Email_SendEmail_Update` · `EmailSendEmailUpdateStatus` ·
        //   `Email_ConfigSendAuto_Update` · `Email_ConfigSendAuto_Cancel` · `Email_Config_Update` · `Email_TempEmail_Cancel` ·
        //   `Email_SendEmailAutoTemp_Update` · `Ser_Email_Attachment_Delete`), chỉ `ProcessSaveSendEmail` là helper nội bộ.
        //   ⇒ **Khác hẳn #820**: ổ này **không** nằm trong nhánh chết.
        //
        // 🔴🔴🔴 **BA LỖI CHỒNG NHAU TRONG ĐÚNG BA DÒNG** — nguyên văn:
        //     `DataTable dt_Email_BatchSendEmail = TDALUtils.DBUtils.GetTableContents(`
        //     `    _dbMain, "Email_BatchSendEmail", **"Attachment"**, "", "BatchId", "=", strBatchSendEmailId);`
        //     `dt_Email_BatchSendEmail.**Rows[0]**["Attachment"] = DBNull.Value; alEffectiveColumn.Add(**"AppStatus"**);`
        //     `_dbMain.SaveData("Email_BatchSendEmail", dt_Email_BatchSendEmail, alEffectiveColumn.ToArray());`
        //   ① **`strColumnList = "Attachment"`** ⇒ `DataTable` trả về **chỉ một cột**, **không có khoá `BatchId`**
        //      ⇒ `SaveData` không có gì để định danh dòng cần cập nhật.
        //   ② **`alEffectiveColumn.Add("AppStatus")`** trong khi cột vừa gán là **`Attachment`** ⇒ danh sách cột được ghi
        //      trỏ vào **một cột KHÁC**, và cột đó **thậm chí không có** trong `DataTable` (vì ① chỉ lấy `Attachment`).
        //   ③ **`Rows[0]` không guard** ⇒ `BatchId` không tồn tại ⇒ **`IndexOutOfRangeException` thô**.
        //   ⇒ **Hàm "xoá tệp đính kèm" gần như chắc chắn không xoá được gì**: hoặc ném lỗi ở ②/③, hoặc `SaveData`
        //     không tìm thấy cột/khoá nên **im lặng không làm gì**. Trong cả hai trường hợp, **tệp đính kèm vẫn còn**.
        //
        // 📌 **CÙNG HỌ #813 NHƯNG NẶNG HƠN**: ở #813 (`Email_TempEmail_Update`) cột `IsActive` được gán mà **quên** đưa
        //   vào `alEffectiveColumn`; ở đây thì **có** đưa vào — nhưng **đưa nhầm tên cột**. ⇒ Đây là **lần thứ hai**
        //   trong **cùng một file** `SendMail.cs` mà danh sách `alEffectiveColumn` lệch khỏi cột thực sự được gán.
        //   ⇒ Dạng lỗi này **§12 không bắt được**: cột có trong bảng, có trong entity, có trong DTO — chỉ **danh sách
        //     cột được ghi** là sai.
        // 🔴 Hàm chỉ ghi `_dbMain` (`M--`), không có `_dbWH`/`_dbDealer` — nằm trong nhóm **67** hàm `M--` đã đếm ở #820.
        //   ⚪ Ở đây **không kết luận** là thiếu: `Email_BatchSendEmail` là bảng cấu hình gửi mail, có thể chỉ sống ở Main.
        // 📌 Mini: `DELETE /api/emailbatches/{batchNo}/attachment` — xoá **đúng cột đã gán**, tra cứu **có khoá**,
        //   và guard kết quả trước khi ghi.
        // ===== 🔴🔴🔴 #822 QUÉT KHUÔN "CỘT ĐƯỢC GÁN NHƯNG KHÔNG NẰM TRONG DANH SÁCH GHI" (#813, #821) =====
        // Hai lượt đã gặp cùng khuôn trong **cùng file** `SendMail.cs` ⇒ đo cho hết `TERP.BizCarSv/*.cs`.
        // **Phương pháp**: với mỗi hàm, dựng hai tập — tập cột được gán (`Rows[0]["X"] = …`) và tập cột trong
        // `alEffectiveColumn.Add("Y")` / `alColumnEffective.Add("Y")` — rồi so hai tập.
        //   · **82** hàm có lệch; bỏ nhóm `assigned=0` (hàm gán cột bằng cách khác, heuristic không thấy) ⇒ **50** hàm
        //     có **cột được gán mà KHÔNG nằm trong danh sách ghi**.
        //
        // ⚠️ **50 KHÔNG PHẢI 50 LỖI** — ba tầng lọc tay đã loại gần hết:
        //   ① **Cột chỉ gán khi TẠO MỚI** (`CreatedBy`, `CreatedDate`, `<Bảng>ID` là khoá) — các hàm `*_Import`,
        //      `*_Create`, `Ser_Customer_Update`… ⇒ `SaveData` bản insert **không cần** danh sách cột ⇒ **không phải lỗi**.
        //   ② **Cột được ghi bởi MỘT HÀM KHÁC gọi kèm**. Ca điển hình: `UpdateStockOut` gán `Status` mà không `Add`,
        //      nhưng **7/8** caller của nó **đều gọi kèm** `UpdateStockOutStatus` — và hàm đó **CÓ** `Add("Status")`.
        //      ⇒ Nếu dừng ở phép quét thì đã báo oan cả 8 nhánh.
        //   ③ **Nhánh CHẾT**: `UpdateStockOut_New20240115` chỉ được gọi từ `SerStockOutUpdate_New20240115` — WS gọi **0**.
        //
        // ✅ **CÒN LẠI HAI CA LIVE THẬT** (cộng hai ca đã biết ở #813 và #821 ⇒ **bốn**):
        //
        // 🔴🔴🔴 **CA 1 — `SerStockInStatusUpdateToFinishedAdjustment` (`Inventory.StockIn.cs:6857-7092` md5 `2a39949a`)**
        //   LIVE qua `WS:15108`. Nguyên văn:
        //     `dt_Inv_StockIn**Old**.Rows[0]["Status"] = TConst.Ser_Inv_StockIn.Adjustment;`   ← **không** `.Add("Status")`
        //     `…Rows[0]["AdjustmentBy"] = …; alColumnEffective.Add("AdjustmentBy");`           ← bốn dòng dưới **đều có**
        //     `…["AdjustmentDate"] … ["AdjustmentNote"] … ["OldStockInID"] …`
        //     `_dbMain.SaveData("Ser_Inv_StockIn", dt_Inv_StockInOld, alColumnEffective.ToArray());`
        //   Và hàm `UpdateStockInStatus` gọi ở dưới **KHÔNG cứu** được: nó nhận `str**StockInNo**` (phiếu **MỚI**) với
        //   `TConst.Ser_Inv_StockIn.**Finished**`, chứ không phải phiếu cũ.
        //   ⇒ **Phiếu nhập CŨ không bao giờ được đánh dấu `Adjustment` ("4")** ⇒ nó **vẫn ở `Finished` ("3")**
        //     ⇒ ① có thể bị điều chỉnh **lại nhiều lần**; ② mọi báo cáo lọc `Status = '3'` sẽ tính **cả phiếu cũ lẫn
        //     phiếu mới** ⇒ **nhân đôi số liệu nhập kho**.
        //
        // 🔴🔴🔴 **CA 2 — `UpdateStockOut` qua đường `SerStockOutUpdate`** (`Inventory.StockOut.cs:2183-2364`)
        //   `dt_Inv_StockOut.Rows[0]["Status"] = strStatus;` — **không** `Add("Status")`; rồi
        //   `_dbMain.SaveData(…, alColumnEffective.ToArray())` + `_dbWH.SaveData(…)`.
        //   Trong **8** caller, **duy nhất `SerStockOutUpdate`** (LIVE, WS gọi 1) **không** gọi kèm `UpdateStockOutStatus`
        //   — mà nó **có** truyền `strStatus` xuống. ⇒ **Sửa phiếu xuất kho thì trạng thái người dùng chọn KHÔNG được lưu.**
        //
        // ⚪ **HÀM LÀM ĐÚNG (đối chứng bắt buộc)**: `UpdateStockOutStatus` — cùng file — viết
        //   `dt_Inv_StockOut.Rows[0]["Status"] = strStatus; alColumnEffective.Add("Status");` ⇒ chứng minh hai ca trên
        //   là **thiếu sót**, không phải quy ước nhà.
        // 📌 **Bài học đo lường**: khuôn này cần **ba** tầng lọc (cột-tạo-mới · helper-ghi-kèm · nhánh-chết). Dừng ở
        //   phép quét thô sẽ báo **50**; lọc đủ còn **2**.
        // ===== 🔴🔴🔴 #823 MÀN MỚI: VÁ HAI CA LIVE CỦA #822 — SỬA PHIẾU XUẤT & ĐIỀU CHỈNH PHIẾU NHẬP =====
        // #822 quét ra **hai** ca LIVE của khuôn "cột được gán nhưng không nằm trong danh sách ghi"; Mini **chưa có**
        // endpoint cho cả hai (grep: `SerStockOutUpdate` chỉ xuất hiện trong chú thích #822). Vòng này **port + vá**.
        //
        // 🔴 **CA 1 — điều chỉnh phiếu nhập** (`SerStockInStatusUpdateToFinishedAdjustment`, `WS:15108`):
        //   nguồn gán `Status = Adjustment ("4")` cho phiếu **CŨ** nhưng **không** đưa `"Status"` vào `alColumnEffective`
        //   ⇒ phiếu cũ **vẫn ở `Finished` ("3")**. Mini đánh dấu **thật**, và trả về **cả hai** phiếu để đối chiếu.
        //   Hằng (`Const.Main.cs:203-210`): `Pending="1"` · `Executing="2"` · `Finished="3"` · **`Adjustment="4"`** ·
        //   `Reject="5"` (chú thích `// Kết thúc` — **sai**, đã ghi ở #817).
        //
        // 🔴 **CA 2 — sửa phiếu xuất** (`SerStockOutUpdate` → `UpdateStockOut`): nguồn gán `Status = strStatus` nhưng
        //   **không** `Add("Status")`, và đây là caller **duy nhất** không gọi kèm `UpdateStockOutStatus`
        //   ⇒ **trạng thái người dùng chọn không được lưu**. Mini lưu **đúng** cột đó.
        //   ⚠️ Nhưng **giữ máy trạng thái của #816**: chỉ cho `1→2`, `2→3`, `2→1` (revert). Nguồn ở nhánh này
        //     **không** đi qua `UpdateStockOutStatus` nên **cũng không có guard nào** — Mini **thêm** guard và nói rõ.
        // ===== 🔴🔴🔴 #824 MÀN MỚI: SỬA / XOÁ HÃNG BẢO HIỂM — `SerInsurance{Get,Create,Update,Delete}` =====
        // Bốn hàm trong `BizCarSv.Service.cs`, **cả bốn LIVE** qua web WS (Mini mới có `GET`/`POST /api/insurances`
        // port **từ FORM**, chưa có sửa/xoá và chưa đối chiếu biz):
        //   `:8180 Get`    md5 `80a591a8` (181 dòng, `Raise`=0, `SaveData`=0)
        //   `:8371 Update` md5 `22ff2fe7` (151, `SaveData`=**3**) → guard `this.checkExistSerIns(...)`
        //   `:8532 Create` md5 `cdaa23dc` (155, `SaveData`=**3**) → guard `this.checkCreateExistSerIns(...)`
        //   `:8699 Delete` md5 `30a4282d` (134, `SaveData`=0)     → **KHÔNG guard nào**
        //   **BƯỚC 3B**: md5 `Delete` trên máy 150 = `30a4282d` **KHỚP** (`Service.cs` 19588 dòng cả hai máy, đo ở #819).
        //
        // ⚪ **ĐỐI CHỨNG VỚI #818 — Ở ĐÂY PHẠM VI LỌC NHẤT QUÁN**: cả hai guard đều tra
        //     `GetTableContents(dbAction, "Ser_Insurance", "top 1 *", "", "InsNo","=",…, "DealerCode","=",…, "IsActive","=",**"1"**)`
        //   — **cùng** `IsActive = "1"` cứng; chỉ khác **chiều kiểm**: `checkCreateExistSerIns` ném `Ser_Insurance_**Exist**`
        //   khi **tìm thấy**, `checkExistSerIns` ném `Ser_Insurance_**NotExist**` khi **không** tìm thấy.
        //   ⇒ Đúng khuôn cặp create/update (#404). **Không** lặp lại lỗi lệch phạm vi của `SerSupplier*` (#818).
        //
        // 🔴🔴🔴 **`SerInsuranceDelete` KHÔNG CÓ GUARD NÀO — VÀ NÓ XOÁ CASCADE THỦ CÔNG**
        //   Áp **#403**, trích **trọn** danh sách region của hàm: `#region // temp` · `#region // Init:` ·
        //   `#region // Save data` — **không có** `#region Check`; `CMyException.Raise` = 0, `this.Check*` = 0,
        //   `my*_Check*` = 0. ⇒ **Không guard thật.**
        //   Thân hàm là **hai câu `delete` liền nhau** (nguyên văn):
        //     `delete from **Ser_InsuranceCustomer** where (1=1) and InsNo = @InsNo and DealerCode=@DealerCode ;`
        //     `delete from **Ser_Insurance**         where (1=1) and InsNo = @InsNo and DealerCode=@DealerCode ;`
        //   chạy trên **BA** CSDL: `_dbMain.ExecQuery(...)` · `_dbWH.ExecQuery(...)` · `_dbDealer.ExecQuery(...)`.
        //   ⇒ ① **Xoá một hãng bảo hiểm là xoá luôn TOÀN BỘ danh sách khách hàng đã mua** của hãng đó —
        //      không đếm, không cảnh báo, không hỏi lại.
        //   ⇒ ② **Không kiểm tồn tại** (trong khi `Update` **có** `checkExistSerIns`) ⇒ xoá mã không có thật thì
        //      **im lặng thành công** (`delete` khớp 0 dòng).
        //   ⇒ ③ **Không kiểm ràng buộc công nợ**: #790 đã đọc `SerInsuranceDebitDetailGet` — **có** công nợ bảo hiểm
        //      (`Ser_CusDebit` + `Ser_Payment` với `PaymentType = '2'`) ⇒ xoá hãng để lại **dòng công nợ mồ côi**.
        //   📌 Cùng khuôn `SerEngineerDelete` (#819, cũng không kiểm ràng buộc) nhưng **nặng hơn**: ở đây thiếu **cả**
        //     guard tồn tại **lẫn** guard ràng buộc, **và** có cascade.
        // ⚪ `ExecQuery` chạy câu `delete` — lại một lần nữa đúng **#742** (`ExecQuery` **không** read-only).
        // 📌 Mini: `PUT /api/insurances/{insNo}` (kiểm tồn tại + trùng mã) và `DELETE /api/insurances/{insNo}`
        //   (**đếm** khách hàng sẽ bị xoá theo và **bắt xác nhận** thay vì cascade im lặng).
        // ===== 🔴🔴 #825 QUÉT GUARD CỦA MỌI HÀM `Delete` LIVE — VÀ MỘT DẠNG GUARD MỚI: **CÓ NHƯNG IM LẶNG** =====
        // Khuôn "Delete không kiểm ràng buộc" đã gặp **ba** lần (#818 `SerSupplierDelete` **CÓ** guard · #819
        // `SerEngineerDelete` **không** · #824 `SerInsuranceDelete` **không**) ⇒ đo cho hết.
        //
        // **Bước 1** — liệt kê mọi hàm `*Delete*`/`*Remove*` được gọi từ **cả ba** đường vào: **60** tên; tìm được
        //   khai báo `public DataSet` cho **56**.
        // **Bước 2** — đếm guard (`CMyException.Raise` + `this.*Check*` + `my*_Check*`):
        //   · **24/56** có ít nhất một `Raise`;
        //   · **16/56** có **cả hai đếm = 0**: `Email_ConfigSendAuto_Delete` · `Email_Config_Delete` ·
        //     `Email_SendEmailAutoTemp_Delete` · `Email_TempEmail_Delete` · `JDPowerTerm_Delete` · `Mst_BOM_Delete` ·
        //     `Mst_DeliveryLocation_Delete` · `Mst_Param_Delete` · `SerCustomerGroupDelete` · **`SerInsuranceDelete`** ·
        //     `Ser_CustomerCareBth_Delete` · **`Ser_Email_Attachment_Delete`** · `Ser_MST_PartGroup_Delete` ·
        //     `Ser_MST_ROWarrantyWork_Delete_Dealer` · **`Ser_Mst_Service_Delete`** · `Ser_ReceptionF_Delete_New20180921`.
        //   ⚠️ Hai cái in đậm đã xác thực ở #824/#821; cái thứ ba thì **KHÔNG** như phép đếm nói —
        //
        // ⚪🔴 **`Ser_Mst_Service_Delete` (`Service.cs:1613-1814` md5 `ad306357`) — SUÝT BÁO OAN**
        //   Phép đếm ra `Raise`=0, `Check*`=0. Nhưng mở ra thì **CÓ** `#region // Check` và nó tra **ba** bảng:
        //     `select t.SerID into #tbl_Temp from ser_mst_Service t where t.SerID = @SerID ;`
        //     `select t.SerID from **Ser_ROServiceItems** t join #tbl_Temp tp on t.SerID = tp.SerID ;`
        //     `select t.SerID from **Ser_ServicePackageServiceItems** t join #tbl_Temp tp with(nolock) on … ;`
        //   rồi:
        //     `if ((dtROServiceItems == null || dtROServiceItems.Rows.Count == 0)`
        //     `    && (dtROServicePackageServiceItems == null || dtROServicePackageServiceItems.Rows.Count == 0))`
        //     `{ #region // Delete: … }`
        //   ⇒ **Guard CÓ THẬT** và đúng nghiệp vụ (chỉ xoá khi không còn dòng dịch vụ nào tham chiếu).
        //
        // 🔴🔴 **NHƯNG ĐÓ LÀ "GUARD IM LẶNG"**: nếu **có** ràng buộc thì hàm **chỉ không xoá** — **không** `Raise`,
        //   **không** trả mã lỗi, **không** báo gì. Người dùng bấm Xoá, hệ thống **im lặng không làm gì**, màn hình
        //   không có thông báo ⇒ **tưởng đã xoá**, đến khi mở lại mới thấy còn.
        //   ⇒ Đây là **dạng riêng**, khác hẳn tám dạng "guard vắng mặt" đã ghi (#728/#736/#743/#747/#760/#774):
        //     guard **hiện diện và chạy đúng**, chỉ **không phản hồi**.
        //   📌 **Hệ quả cho phép đo**: `Raise`=0 + `Check*`=0 **không kết luận được gì** — phải **mở ra đọc**.
        //     Trong 16 hàm trên, ít nhất **một** cái là guard-im-lặng chứ không phải không-guard.
        //
        // ⚪ **HÀM LÀM ĐÚNG (có guard VÀ có báo lỗi)** — 9 mã `*NotDelete*` trong `TERP.Constants`:
        //     `Ser_Part_NotDelete` ← `Ser_Mst_Part_Delete` · `Ser_Inv_StockOut_NotDelete` ← `CheckStockOutForDelete` ·
        //     `Blt_Bulletin_NotDelete` ← `Blt_Bullentin_Delete` (**sai chính tả `Bullentin` ở tên hàm**) ·
        //     `Ser_Inv_Quote_SOONotDelete` ← `Ser_Inv_Quote_Delete` · `Ser_Inv_StockIn_Exist_NotDelete_Supplier` ←
        //     `SerSupplierDelete` (#818) · `Ser_Inv_Stock_NotDeleteOnlyOneStock` · `Ser_Part_NotDelete` ·
        //     `Ser_ReceptionF_DeleteX_ExistRONotDeleter` (**sai chính tả `NotDeleter`**) ·
        //     `Ser_WarrantyReport_NotDelete_Accept` · `Ser_WarrantyReport_NotDelete_Sent`.
        //   ⇒ **Không phải cả tầng đều thiếu** — có hẳn một quy ước đặt tên mã lỗi cho việc này.
        //
        // 🔗 **CHUỖI NHÂN QUẢ NỐI VỚI #788**: #788 đã ghi `Ser_RO_Statistic_Service_ByGroup` dùng `**inner join**
        //   Ser_Mst_Service` ⇒ **dịch vụ bị xoá khỏi danh mục thì dòng RO biến mất khỏi thống kê, im lặng**.
        //   Nay thấy đầu kia: `Ser_Mst_Service_Delete` **có** chặn xoá khi còn `Ser_ROServiceItems` ⇒ ⚪ **hai đầu khớp nhau**,
        //   dữ liệu cũ khó rơi vào cảnh đó — **trừ khi** ai xoá thẳng bằng SQL, hoặc `Ser_ROServiceItems` đã bị dọn trước.
        // ===== 🔴🔴🔴 #827 MÀN MỚI: LỊCH SỬ LỆNH SỬA CHỮA — `SerROHistoryGet` (`Service01.cs:14298-14417`) =====
        // md5 `19ebdca7` (108 dòng, `Raise`=**0**). LIVE qua web WS. **BƯỚC 3B**: md5 trên máy 150 = `19ebdca7` **KHỚP**.
        //
        // 🔴🔴🔴 **THAM SỐ `strStatus` LÀ THAM SỐ CHẾT — TRẠNG THÁI BỊ HARD-CODE**
        //   Chữ ký nhận `string strStatus`, nhưng SQL viết **cứng**:
        //     `select * FROM [@strDBName_CommonCenter].[dbo].Ser_ROHistory td --//[mylock]`
        //     `WHERE (1=1) AND td.Status in(**'REJ'**) zzzzClauseWhere_strROIDConditionList ;`
        //   `grep -c strStatus` trên **trọn** thân hàm = **1** — đúng **một** lần, ở **chữ ký**. Nó **không** vào
        //   `alParamsCoupleError`, **không** vào `BuildClause`, **không** vào `Replace`.
        //   ⇒ Màn "lịch sử lệnh sửa chữa" **chỉ trả về bản ghi bị TỪ CHỐI**, bất kể người dùng chọn trạng thái nào.
        //   **HẰNG ≠ GIÁ TRỊ**: `REJ` = `TConst.Ser_RO_Stage.RejectRO` — chú thích nguyên văn ở `Const.Main.cs:179`
        //   là `// Hủy // Lập lệnh sửa chữa` (**hai** lời chú thích dính nhau, đã ghi ở #815).
        //   📌 Khác `#806` (`strROIDList` **có** vào SQL nhưng sai toán tử): ở đây tham số **không vào SQL chút nào**.
        //
        // 🔴🔴 **`"=" + strROID` — NỐI TOÁN TỬ VÀO GIÁ TRỊ** (họ #779):
        //     `BuildClause("and", "td.ROID", **"=" + strROID**, "@p", ref alParamsCoupleSql)`
        //   ⇒ `strROID` rỗng thì đối số thành chuỗi `"="` chứ **không** phải rỗng ⇒ hành vi "bỏ lọc" không còn là bỏ lọc.
        // 🔴 **`select *`** ⇒ kéo toàn bộ cột của `Ser_ROHistory` về client (họ #763).
        // 🔴 **Đọc từ CSDL khác qua tên đầy đủ**: `[@strDBName_CommonCenter].[dbo]` ← `_strConfig_DBName_**Main**`
        //   (**tên hằng nói dối**, lần thứ **bảy** sau #745/#750/#763/#768/#779/#790) trong khi handle là `_dbDealer`.
        // 🔴 `bNeedTransaction_Dealer = true` + `RollbackSafety(_dbDealer)` cho một hàm **chỉ đọc** (khuôn #803).
        // ⚪ `Raise`=0 và **không** có `#region Check` — hàm thuần đọc, đúng bản chất (đã trích trọn theo #403).
        //
        // 🔴 **CẦN XÁC MINH (ghi kèm, không kết luận)**: `Ser_RO_Delete` (`Service01.cs:5763`) xoá
        //   `Ser_ROServiceItemsEngineer` bằng `inner join #tbl … on t.EngineerID = q.EngineerID **and t.ItemID = q.ItemID**`
        //   — **không** có `ROID` trong điều kiện join. Nếu cùng cặp (`EngineerID`,`ItemID`) xuất hiện ở RO khác thì
        //   **xoá nhầm**. Chưa có DB để đo tính duy nhất của `ItemID` ⇒ **không kết luận**.
        // 📌 §12: `RoHistory` đủ **4 chỗ** — entity + DbSet + Seeder `CREATE TABLE IF NOT EXISTS` + **cả GET lẫn POST**.
        // ===== 🔴🔴🔴 #828 QUÉT "THAM SỐ CHẾT" TOÀN TẦNG (#806, #808, #827) — **18 CA THẬT** =====
        // Khuôn "hàm nhận tham số rồi không dùng" đã gặp **ba** lần ⇒ đo cho hết `TERP.BizCarSv/*.cs`.
        // **Phương pháp**: với mỗi `public DataSet`, đọc **trọn chữ ký nhiều dòng** (tới dấu `)`), lấy tập tham số `str*`,
        // rồi đếm số lần mỗi tham số xuất hiện **trong thân**; bằng **0** ⇒ ứng viên.
        //   · thô: **2532** ca ⇒ bỏ tham số **hạ tầng** (`strGwUserCode`/`strGwPassword`/`strTid`/`strPartnerCode`/
        //     `strPartnerUserCode`/`strLanguageCode` — WS đã xác thực nên biz không dùng) ⇒ **53**;
        //   · bỏ `strFOSUserCode`/`strFOSPassword` và nhiễu regex ⇒ **24**;
        //   · ⚠️ **bỏ tham số ĐÃ BỊ COMMENT ngay trong chữ ký** (`//, string strTotalActHours`) — **6** ca:
        //     `CarSv_SerCarUpdate_KeyPlateNo`/`_KeyVIN`/`CarSv_Ser_CustomerCar_SalesCreate_New20180622`/`…_MBSCreate`
        //     (`strPrjCode`) · `SerStockInStatusUpdateToFinishedAdjustment` (`strIsAdjustment`) ·
        //     `SerROToRepaireStatus` (`strTotalActHours`). ⇒ Đó là tham số **đã gỡ**, không phải **chết**.
        //   ⇒ **CÒN 18 CA THẬT.**
        //
        // 🔴🔴🔴 **NHÓM RBAC / HỆ THỐNG — `strDealerCodeList` CHẾT Ở BA HÀM**
        //   `Ser_SysGetPartner` · `Ser_SysGetObjectType` · `Ser_SysGetMapSysUserSysObjectForCurrentUser` (`System.cs`)
        //   ⇒ Ô lọc **đại lý** được truyền vào nhưng **không bao giờ vào SQL** ⇒ ba màn hệ thống trả về **toàn bộ**
        //     đối tác / loại đối tượng / ánh xạ người dùng-đối tượng. Nối thẳng chuỗi **#761/#764/#765** (rò dữ liệu
        //     chéo đại lý ở tầng phân quyền) — nay có thêm **cơ chế thứ tư**: tham số lọc **chết ngay ở biz**.
        //
        // 🔴🔴🔴 **`SP_SharePartCreate` (`PartOrder.cs`) — BỐN tham số vô hướng bị bỏ**
        //   Chữ ký (nguyên văn): `… , string strDealerCode , string **strCreatedDate** , string **strCreatedBy** ,`
        //   `string **strPartID** , string **strQuantityShare** , **DataSet dsSPDetail** )`
        //   ⇒ Dữ liệu thật lấy **hoàn toàn** từ `dsSPDetail`; bốn tham số vô hướng **bị lờ**.
        //   ⇒ Client gửi `strPartID`/`strQuantityShare` mà **không** gửi `dsSPDetail` thì **không tạo gì** — và
        //     `strCreatedBy`/`strCreatedDate` gửi lên cũng **không được dùng** (người tạo thực tế lấy từ nơi khác).
        //
        // 🔴🔴 **ĐƠN ĐẶT PHỤ TÙNG — lọc NGƯỜI TẠO chết ở CẢ HAI nhánh**:
        //   `Ser_Part_OrderGet_StatusList` (`PartOrder.cs`) **và** `Ser_Part_OrderGet_StatusList_WH` (`WH.cs`) đều có
        //   `strOrderCreatorCodeConditionList` **không vào thân** ⇒ ô "người tạo đơn" **vô tác dụng** ở cả đại lý lẫn kho.
        //   ⚪ Đây là cặp `_WH` **lệch giống nhau** — khác #801 (một bản đúng một bản sai).
        //
        // 🔴🔴 **BÁO CÁO BẢO HÀNH — 4 ca**: `Ser_ROWarrantyReport_Create_20230220` và `…_Update_V2_New20230220` bỏ
        //   `strModelID`; `Ser_ROWarrantyReport_ItemStatus_Update` và `…_V2` bỏ `strROID`.
        //   📌 `strModelID` nằm đúng trong **13 cột chụp ảnh** mà #798 phát hiện bản `_20230220` thêm vào —
        //     nghĩa là cột đó **có** trong danh sách ghi nhưng **giá trị lấy từ nơi khác**, không phải tham số.
        //
        // 🔴 **Còn lại (5)**: `Ser_Inv_Quote_Create` bỏ `strIsActive` · `SerAverageCost` bỏ `strPartId` ·
        //   `Ser_Inv_StockIn_Save` bỏ `strOrderPartId` · `SerStockOutStatusUpdateToFinished` bỏ `strOldStockOutID` ·
        //   `SerROHistoryGet` bỏ `strStatus` (#827).
        //   ⚠️ `SerAverageCost` bỏ `strPartId` đáng soi nhất trong nhóm này — **giá vốn bình quân** mà không nhận mã
        //     phụ tùng thì tính cho **cái gì**? Chưa đọc thân hàm ⇒ ghi là **cần đọc tiếp**, không kết luận.
        // 📌 **Bài học đo lường**: khuôn này cần **ba** tầng lọc (tham số hạ tầng · nhiễu regex · **tham số đã comment**).
        //   Thô **2532** → lọc đủ **18**. Riêng tầng "đã comment" loại **6/24** — nếu bỏ qua sẽ báo oan 25%.
        // ===== 🔴🔴🔴 #832 MÀN MỚI: BÁO CÁO PHỤ TÙNG THEO BÁO GIÁ — `SerQuotePartRpt` =====
        // `BizCarSv.Inventory.Quote.cs:1990-2151` md5 `936def49` (152 dòng, `Raise`=**0**), LIVE qua web WS `:20645`.
        // ⚠️ Đây là **hàm CUỐI FILE** ⇒ phải dùng nhánh dự phòng `[ -z "$E" ] && E=$((L+1))` khi trích, nếu không md5
        //   ra `d41d8cd9` (md5 chuỗi rỗng) — đúng bẫy đã ghi ở **C0-310**. Lần này đã vấp và tự sửa ngay.
        // **BƯỚC 3B**: file **2151** dòng trên **cả hai** máy; md5 trên 150 = `936def49` **KHỚP**.
        //
        // 🔴🔴🔴 **HAI BỘ LỌC BIẾN MẤT IM LẶNG — VÀ NAY CÓ BẰNG CHỨNG MÃ NGUỒN CHO #410**
        //   Hàm gọi: `BuildClause("and", "t.DealerCode", **strDealerCode**, "@p", ref alParamsCoupleSql)` và
        //            `BuildClause("and", "t.QuoteID",    **strQuoteID**,    "@p", ref alParamsCoupleSql)`
        //   — **không** có tiền tố toán tử (khác `"=" + strX` ở #779/#827/#830).
        //   Mở `CommonUtils/DataUtils.cs:1074 BuildClause`: nó `Split('|')` rồi với mỗi điều kiện chỉ đặt `nCase`
        //   khi chuỗi **bắt đầu bằng** `=` · `!=` · `>=` · `<=` · `LIKE` · `NOT LIKE` · `IS NULL` · `IS NOT NULL` ·
        //   `IN` · `NOT IN`. Không khớp cái nào ⇒ `nCase` **giữ 0** ⇒ **không nhánh `if` nào chạy** ⇒ `strbdResult`
        //   rỗng ⇒ `if (strbdResult.Length < 1) **return ""**`.
        //   ⇒ Client gửi `"D01"` (mã đại lý thuần) thì **cả hai** mệnh đề **biến mất** ⇒ báo cáo trả về **TẤT CẢ báo giá
        //     của MỌI đại lý**. Chỉ khi client tự gửi `"=D01"` thì mới lọc.
        //   🔴 Và WS (`WSCarSv.asmx.cs:20645`) truyền **thẳng** `strDealerCode`/`strQuoteID` từ client xuống — **không**
        //     thêm toán tử ⇒ toàn bộ việc lọc phụ thuộc vào **hợp đồng ngầm** rằng client tự ghép dấu `=`.
        //   📌 Đây là **rò dữ liệu chéo đại lý**, cùng họ với chuỗi #761/#764/#765/#828 nhưng **cơ chế thứ NĂM**:
        //     tham số **có** vào `BuildClause` nhưng **thiếu toán tử** nên bị hàm đó nuốt.
        //
        // 🔴🔴 **TÊN CỘT NÓI DỐI**: `isnull(cus.Tel, cus.mobile) **cusMobile**` — cột tên "mobile" nhưng **ưu tiên `Tel`**
        //   (điện thoại bàn), chỉ rơi về `mobile` khi `Tel` NULL. Mà `cus.Mobile` **cũng** được trả riêng ở dòng trên
        //   ⇒ hai cột cùng nói về điện thoại, **một cái mang tên sai**. Mẫu in ra "di động" thực chất là **số bàn**.
        //
        // 🔴 **`left join sys_user su on t.Creator = su.UserCode AND t.DealerCode = su.DealerCode`** (đọc từ
        //   `[@strDBName_CommonCenter]`) ⇒ ⚪ là `left join` nên **không nuốt dòng**, nhưng người tạo báo giá đã **chuyển
        //   đại lý** thì `UserName` trả về **rỗng** — báo cáo mất tên người lập.
        //
        // ⚪ **ÂM TÍNH — công thức tiền ĐÚNG**: `Amount = Qty*Price*Factor + Qty*Price*0.01*VAT*Factor`
        //   `= Qty*Price*Factor*(1 + VAT/100)` ⇒ VAT tính trên giá **đã** nhân hệ số, đúng ý; và `0.01*VAT` là **nhân**
        //   số thực nên **không** dính bẫy chia nguyên `VAT/100` của **#408**. `AmountBeforeVAT` cũng nhất quán.
        //   (Chú thích nguyên văn cạnh hai dòng đó: `-------20121226 - issue 813`.)
        // 🔴 `SELECT t.*` **hai lần** + `select * from #tbl_Inv_Quote` ⇒ trả toàn bộ cột (họ #763).
        // ⚪ `drop table #tbl_Inv_Quote` ở cuối — và `select` lấy dữ liệu **trước** khi drop ⇒ đúng thứ tự, không lỗi.
        // 📌 Mini: `GET /api/partquotes/part-report` — lọc **thật sự có tác dụng** và **đếm** số dòng mà nguồn sẽ trả thừa.
        // ===== 🔴🔴🔴 #833 QUÉT "BUILDCLAUSE THIẾU TOÁN TỬ" TOÀN TẦNG (#832 / #410) — **161 SITE** =====
        // #832 chứng minh bằng mã nguồn: `BuildClause` **trả chuỗi rỗng** nếu giá trị không bắt đầu bằng toán tử.
        // Quét `TERP.BizCarSv/*.cs`: **1812** site `SqlUtils.BuildClause(` + **579** site `BuildClauseConditionList(`.
        //
        // **Hợp đồng ngầm lộ ra khi phân loại đối số thứ ba**: đại đa số mang hậu tố **`…ConditionList`**
        //   (`strDealerCodeConditionList` **226** · `strStatusConditionList` **83** · `strROIDConditionList` **66** ·
        //   `strPlateNoConditionList` **59** · `strFrameNoConditionList` **47** · `strCreatedDateConditionList` **47** …)
        //   ⇒ hậu tố đó **chính là lời hứa** "chuỗi này đã mang toán tử" (`=D01`, `>=2024-01-01|<=2024-01-31`, `like %x%`).
        //   Và **17** site viết thẳng `"=" + strDealerCode` — cách **chắc chắn đúng**.
        //
        // 🔴 **NHƯNG CÓ 161 SITE DÙNG BIẾN TRẦN** — không hậu tố `ConditionList`/`List`/`Pattern`, cũng không `"=" +`:
        //   `strCheckInDate` **29** · `strDealerCode` **13** · `strROExpenseType` 8 · `strCusName` 8 · `strCreator` 7 ·
        //   `strRemark` 6 · `strAppDateTime` 6 · `strUserCode` 4 · `strPartId` 4 · `strPartCode` 4 · `strModel` 4 ·
        //   `strIsDebit` 4 · `strSupplierID` 3 · `strRoNo` 3 · …
        //   ⇒ Với những site này, **việc lọc có sống hay không phụ thuộc hoàn toàn vào client tự ghép toán tử** —
        //     mà **tên tham số không hề nói ra điều đó**.
        //   ⚠️ **KHÔNG kết luận cả 161 đều hỏng**: nhiều màn có thể luôn gửi kèm `=`. Nhưng đây là **bề mặt rủi ro**
        //     đã định lượng, và **ba** ca dưới đây đã **kiểm LIVE**:
        //
        // ✅ **BA CA LIVE ĐÃ XÁC THỰC**
        //   · `SerQuotePartRpt` (#832) — `t.DealerCode` **và** `t.QuoteID` đều trần; WS truyền thẳng giá trị client.
        //   · `Ser_AssignmentWork_Get` (`AssignmentOfWork.cs:2016`, WS gọi **1**) — `BuildClause("and", "ro.DealerCode",`
        //     `**strDealerCode**, …)`; WS truyền thẳng `strDealerCode` ⇒ **màn giao việc** cùng rủi ro rò chéo đại lý.
        //   · `Email_SendEmail_Get` (`SendMail.cs:698`, WS gọi **1**) — y hệt.
        //   ⚪ `BuildGetAverageCost01**xxx**` (`Inventory.Stock.cs:3833`) cũng trong danh sách nhưng **WS gọi 0** —
        //     đúng khuôn hậu tố `xxx` **chết** (#802), nên **loại**.
        //
        // 🔴🔴 **TÊN BIẾN CLAUSE TỰ MÂU THUẪN — NGƯỜI VIẾT NHẦM CHÍNH QUY ƯỚC CỦA MÌNH**
        //   `Inventory.Stock.cs:3833` và `SendMail.cs:698` đặt tên biến là
        //     `string zzzzClauseWhere**DealerCodeConditionList** = SqlUtils.BuildClause("and", "t.DealerCode", **strDealerCode**, …)`
        //   ⇒ **tên biến hứa "ConditionList" (có toán tử) nhưng giá trị truyền vào là biến TRẦN**. Người đọc sau sẽ tin
        //     tên biến và bỏ qua. Đây là dạng "tên nói dối" ở **cấp biến cục bộ**, khác các ca trước (tên hàm/tên cột).
        //
        // 🔴 **NHÃN LOG SAI KÈM THEO**: `BizCarSv.Service.RO.cs:57` viết `, "strCheckInDate", **strFrameNoList**`
        //   trong `alParamsCoupleError` ⇒ nhật ký lỗi ghi **số khung** dưới nhãn **ngày tiếp nhận** (họ #741/#744).
        // 📌 **Luật quét để lại**: `grep -noE "SqlUtils\.BuildClause\([^;]{0,200}"` rồi lấy **đối số thứ ba**; nếu nó là
        //   biến `str*` **không** có hậu tố `ConditionList`/`List`/`Pattern` và **không** bắt đầu bằng `"=" +` ⇒ **nghi ngay**,
        //   rồi lọc tiếp bằng **LIVE/CHẾT** (bài học #820) trước khi báo.
        // ===== 🔴🔴🔴 #834 MÀN MỚI: TRA PHIẾU GIAO VIỆC (bản WEB) — `Ser_AssignmentWork_Get` =====
        // `BizCarSv.AssignmentOfWork.cs:1908-2117` md5 `6d69608a` (194 dòng, `Raise`=**0**), LIVE qua web WS.
        // Mini đã port bản **tablet** `…_Get_**ForTab**` (`:2118-2472` md5 `0c8da630`, 332 dòng, **2** `Raise`) nhưng
        // **chưa** có bản web ⇒ đây là cặp "hai đường, hai hàm" quen thuộc.
        // **BƯỚC 3B**: md5 trên máy 150 = `6d69608a` **KHỚP**.
        //
        // ⚪ **NGƯỢC KHUÔN THƯỜNG GẶP: BẢN TABLET GIÀU HƠN BẢN WEB**
        //   `_ForTab` có **phân trang** (`strFt_RecordStart`/`strFt_RecordCount`) và **sáu** bộ lọc mà bản web không có:
        //   `strROCreator` · `strROCreatedBy` · `strEngineerID` · `strROStatusList` · `strWorkTypeStart` · `strWorkTypeFinish`;
        //   nó cũng có **2** `Raise` trong khi bản web có **0**. ⇒ Không phải lúc nào "tablet cũng là bản cũ" (#794/#796).
        //   🔴 Nhưng `_ForTab` dùng `Convert.ToInt64(strFt_RecordStart)` — **không `TryParse`** ⇒ chuỗi rỗng/chữ ném
        //     **`FormatException` thô** (khuôn #802).
        //
        // 🔴🔴🔴 **`select top 500 … INTO #tmpsaw` KHÔNG CÓ `ORDER BY`** (#415)
        //   Câu đầu gom `Ser_AssignmentWork` + `Ser_RO` + `ser_car` + `Ser_MST_Model` vào bảng tạm với `top 500`.
        //   ⇒ Quá 500 phiếu thì **cắt 500 dòng BẤT KỲ** — và vì là `SELECT … INTO`, thêm `ORDER BY` cũng **vô nghĩa**.
        //   ⇒ Màn giao việc **mất dữ liệu im lặng** ở đại lý đông việc; không có tham số phân trang nào để lấy phần còn lại
        //     (bản `_ForTab` **có**, bản web **không**).
        //
        // 🔴🔴 **`inner join ser_car car on ro.CarID=car.CarID AND ro.CusID=car.CusID AND ro.DealerCode=car.DealerCode`**
        //   ⇒ đúng khuôn đã bắt ở **#752** (`DMSWROGet`) và **#788** (thống kê dịch vụ): **xe đổi chủ** thì `ro.CusID`
        //     (chủ lúc lập lệnh) ≠ `car.CusID` (chủ hiện tại) ⇒ **phiếu giao việc biến mất khỏi màn tra**. Lần thứ **ba**.
        //
        // 🔴🔴🔴 **`inner join Ser_Engineer se` — NỐI THẲNG VỚI #819**
        //   Câu thứ ba lấy danh sách kỹ thuật viên của phiếu:
        //     `from Ser_AssignmentWorkEngineer sawe inner join #tmpsaw … **inner join Ser_Engineer se** on sawe.EngineerID = se.EngineerID`
        //   ⇒ **Kỹ thuật viên bị xoá khỏi danh mục thì dòng phân công biến mất** khỏi màn.
        //   🔗 Mà **#819** đã chứng minh `SerEngineerDelete` **xoá cứng** (`delete from Ser_Engineer`), guard duy nhất là
        //     `CheckExistEngineer` (**tồn tại**), **không** kiểm ràng buộc — và nó **không xoá** ở CSDL đại lý.
        //   ⇒ **Chuỗi nhân quả hoàn chỉnh**: xoá KTV ⇒ `inner join` nuốt dòng ⇒ phiếu giao việc **mất người thực hiện**
        //     mà **không có lỗi nào báo**. Đây là cặp "đầu ghi thiếu guard + đầu đọc dùng inner join" thứ **hai**
        //     sau cặp `Ser_Mst_Service_Delete` ↔ #788 (ở đó đầu ghi **có** guard nên hai đầu khớp — xem #825).
        //
        // 🔴 `zzzzClauseWhere_str**DealerCode**` — biến **trần**, đúng **161 site** đã đếm ở #833 ⇒ lọc đại lý chỉ sống
        //   nếu client tự ghép toán tử.
        // 🔴 **Join chéo CSDL**: `Ser_AssignmentWork` và `Ser_AssignmentWorkEngineer` đọc từ `[@strDBName_CommonCenter]`
        //   còn `Ser_RO` / `ser_car` / `Ser_Engineer` đọc **cục bộ** ⇒ một câu `inner join` bắc qua **hai CSDL**.
        // ⚪ `left join Ser_MST_Model` và `left join Ser_GroupRepair` ⇒ **không** nuốt dòng khi thiếu model/nhóm thợ.
        // 📌 Mini: `GET /api/assignmentworks/search` — **đếm riêng** ba nguyên nhân mất dòng thay vì để im lặng, và
        //   **có phân trang** (điều bản web thiếu).
        // ===== 🔴🔴🔴 #835 QUÉT KHUÔN "JOIN XE THEO CHỦ XE" TOÀN TẦNG (#752, #788, #834) — **59 HÀM LIVE** =====
        // Khuôn `join ser_car … on ro.CarID = car.CarID **AND ro.CusID = car.CusID**` đã gặp **ba** lần ⇒ đo cho hết.
        //   · **390** site `join … ser_car` trong `TERP.BizCarSv/*.cs`; **114** trong đó là `left join`.
        //   · Lọc những site có điều kiện `CusID = car.CusID` (quét 3 dòng sau mệnh đề join): **251** site —
        //     **201 `INNER`** · **50 `LEFT`**.
        //   · Gom theo hàm: **124** hàm phân biệt có `INNER` kiểu này; lọc **LIVE/CHẾT** (#820) ⇒ **59 hàm LIVE**.
        //
        // 🔴 **59 hàm LIVE đó trải khắp nghiệp vụ chính** (trích): `DMSWROGet` (#752) · `Ser_AssignmentWork_Get` +
        //   `…_ForTab` (#834) · `Ser_App_GetStatusList` + `…01_New20201230` + `…01_WH_New20201230` + `…_Get_New20190621`
        //   (lịch hẹn) · `Ser_CustomerCare_GetNew` + `…_All` + hai bản `_WH` (chăm sóc khách) · `Ser_CustomerCareMace_Get` ·
        //   `Ser_ROInvoice_Get_New20230220` + `…_WH_New20220926` (hoá đơn) · **tám** hàm `Ser_ROWarrantyReportHTC_*_New20230417`
        //   (báo cáo bảo hành HTC/RLU/RLUU/OnlyOneROWID, cả `_WH`) · `Ser_CampaignDealerRpt(_WH)` ·
        //   `Ser_Customer_GetByJDPowerTerm_New20210618` · ba hàm `HTCMobileTVO_*` (app di động).
        //   ⇒ **Xe đổi chủ** (`ro.CusID` = chủ lúc lập lệnh ≠ `car.CusID` = chủ hiện tại) ⇒ dòng **biến mất im lặng**
        //     khỏi tất cả những màn này. Đây là **một lỗi, 59 mặt**.
        //
        // ⚪ **CÓ HÀM LÀM ĐÚNG — DÙNG `LEFT`** (luật "tìm bản làm đúng"): `SerInsuranceDebitDetailGet(_WH)` (#790 đã ghi) ·
        //   `CarSv_Ser_CustomerCar_Get` · `SerStockOutOrderGet` / `…GetQuote` / `…GetWH` · `SerStockOutPaperRpt` ·
        //   `SerStockOutSearch` / `…_New20180623` / `…_New20240115`.
        //   ⇒ Khuôn `LEFT` **tồn tại và được dùng có ý thức** ⇒ 201 site `INNER` kia **không** phải "quy ước nhà".
        //
        // 🔴🔴 **VÀ CÓ HÀM DÙNG CẢ HAI TRONG CÙNG MỘT THÂN**: `SerCusDebitDetailGet` (`Debit.cs`) —
        //     dòng `1052: JOIN Ser_Car car` (viết **trần** ⇒ **INNER**) và `1066: left join ser_car car`;
        //     lặp lại y hệt ở `1210` / `1224`; thêm `1383: left join ser_car car with(nolock)`.
        //   ⇒ Trong **cùng một hàm**, hai câu truy vấn cùng nối `ser_car` nhưng **một câu nuốt dòng, một câu không**
        //     ⇒ **hai bảng kết quả của cùng một màn có phạm vi dữ liệu khác nhau**. Người dùng thấy dòng công nợ ở
        //     bảng này mà không thấy ở bảng kia, **không có gì giải thích**.
        //   ⚠️ `JOIN` viết trần chính là `INNER JOIN` — đã cảnh báo ở #788, nay là bằng chứng thứ hai rằng nó **dễ đọc lướt**.
        // 📌 **Không over-claim**: 59 là số hàm **LIVE có khuôn đó**, không phải 59 lỗi đã chứng minh — mức độ ảnh hưởng
        //   tuỳ tần suất xe đổi chủ trong dữ liệu thật, thứ **chưa đo được** vì không có DB.
        // ===== 🔴🔴🔴 #836 MÀN MỚI: NHẬP TEM PHỤ TÙNG TỪ FILE — `SerImpPartInstance` =====
        // `BizCarSv.Inventory.Stock.cs:1038-1167` md5 `414678c1` (120 dòng, `Raise`=**0**, `SaveData`=0 — uỷ quyền cho
        // `ProcessStockIn`, chính hàm đã đọc ở **#802**). LIVE qua web WS. **3B**: md5 trên 150 = `414678c1` **KHỚP**.
        // Đầu vào là **`DataSet dsPartInstance`**, lấy bảng theo **tên cứng** `dsPartInstance.Tables["Ser_Inv_StockInDetail"]`.
        //
        // ⚪ **KIỂM TRƯỚC KHI BÁO — `Rows[0]` Ở ĐÂY AN TOÀN** (tránh lặp bẫy #818 về **chiều** kiểm):
        //   `this.CheckExistPart(...)` và `this.CheckExistLocation(...)` đều ném khi **KHÔNG** tìm thấy
        //   (`TError.ErrCarSv.**Ser_Part_NotFound**` / `**Ser_Location_NotFound**`, mẫu `if (dt == null || dt.Rows.Count == 0) throw`)
        //   ⇒ `dtPart.Rows[0]` / `dtLocation.Rows[0]` ngay sau đó **có bảo đảm**. Đây là nhóm **25 site có guard gián tiếp**
        //   của #814, **không** thuộc nhóm 44 ca trần trụi. `CheckExistLocation` còn lọc thêm `IsActive = Flag.Active`.
        //
        // 🔴🔴🔴 **CỘT `STOCKNO` VỪA ĐƯỢC THÊM MỚI, VỪA ĐƯỢC ĐỌC — RỒI BỊ GHI ĐÈ**
        //   Ba việc xảy ra trong **cùng một khối** `#region // Add ID fields` (nguyên văn):
        //     `dtPartInstance.Columns.AddRange(new DataColumn[]{ new DataColumn("PARTID",…), new DataColumn("LOCATIONID",…),`
        //     `                                                  new DataColumn(**"STOCKNO"**, typeof(System.String)) });`
        //     `foreach (DataRow row in dtPartInstance.Rows) {`
        //     `    … string strStockNo = row[**"STOCKNO"**].ToString();`      ← đọc **chính cột vừa thêm**
        //     `    … row[**"STOCKNO"**] = dtLocation.Rows[0]["STOCKNO"]; }`   ← rồi **ghi đè** bằng kho của **VỊ TRÍ**
        //   ⇒ ① Nếu `DataSet` client **chưa có** cột `STOCKNO`: `AddRange` tạo cột **rỗng**, nên `strStockNo` **luôn rỗng**
        //      ⇒ **biến chết** (khai báo, gán, không ai dùng).
        //   ⇒ ② Nếu client **đã có** cột `STOCKNO` trong file nhập: `Columns.AddRange` ném **`DuplicateNameException`**
        //      ⇒ **toàn bộ lần nhập hỏng** với lỗi .NET thô, không phải mã lỗi nghiệp vụ.
        //   ⇒ ③ Trong **cả hai** trường hợp, giá trị cuối cùng ghi xuống là `dtLocation.Rows[0]["STOCKNO"]` —
        //      **kho suy ra từ VỊ TRÍ**, không phải kho người dùng khai trong file. Nếu file nhập có cột kho thì
        //      **giá trị đó bị bỏ, im lặng**.
        //   📌 Đây là biến thể mới của họ "cột bị ghi đè": #813 (`TempFileAttachment` nhận hai kiểu) và #821
        //     (`alEffectiveColumn` trỏ nhầm cột) đều ở tầng **ghi**; ca này ở tầng **chuẩn bị dữ liệu đầu vào**.
        //
        // 🔴 **TÊN BẢNG CỨNG TRONG DATASET**: `dsPartInstance.Tables["Ser_Inv_StockInDetail"]` — client gửi sai tên bảng
        //   ⇒ `dtPartInstance` là **null** ⇒ `NullReferenceException` ở dòng `Columns.AddRange` ngay sau đó, **không guard**.
        // 🔴 **Chú thích nghi ngờ của chính tác giả**: `alParamsCoupleError = ProcessStockIn(_dbDealer, **//Check lại**`
        //   — và `ProcessStockIn` chính là đường nhập kho chính đã đọc ở #802 (guard số lượng âm sống ở
        //   `ProcessSaveStockInPb`, không ở đây).
        // ⚪ Mô hình giao dịch **nhất quán**: `bNeedTransaction_Main/WH/Dealer` đủ ba, `if (bIsWSMain) bNeedTransaction_Dealer = false`
        //   (khuôn #748) và `CommitSafety` cho cả ba ⇒ không thuộc nhóm lệch handle của #803.
        // 📌 Mini: `POST /api/stockins/import-partinstance` — **giữ** kho người dùng khai nếu có, **báo rõ** khi nó khác
        //   kho suy từ vị trí (nguồn ghi đè im lặng), và guard tên bảng/khoá tra cứu.
        // ===== 🔴🔴🔴 #837 MÀN MỚI: DANH SÁCH KHÁCH CỦA CHIẾN DỊCH — `SerCampaign_ListCustomerGet` =====
        // `BizCarSv.Service.cs:9721-9916` md5 `836f094c` (186 dòng, `Raise`=**0**), LIVE qua web WS.
        // Mini đã có `/api/campaigns` (CRUD chiến dịch) nhưng **chưa** có màn danh sách khách. **3B**: md5 trên 150
        // = `836f094c` **KHỚP**.
        //
        // 🔴🔴🔴 **BẢNG GỐC LÀ *XE*, KHÔNG PHẢI CHIẾN DỊCH — VÀ WHERE GIẾT `LEFT JOIN`**
        //   `FROM **ser_car car** LEFT JOIN ser_customer cus ON car.cusid = cus.cusid`
        //   `LEFT JOIN […].ser_camContact cc ON car.cusid = cc.cusid AND cc.carid = car.carid`
        //   `LEFT JOIN […].Ser_Campaign cam ON cc.Camid = cam.camid`
        //   `LEFT JOIN […].ser_mst_model md ON car.modelid = md.modelid`
        //   `WHERE (1=1) **and cus.Isactive = '1' and car.isactive = '1'** zzzzClauseWhere_strCamIDConditionList …`
        //   ⇒ ① Điều kiện `cus.Isactive = '1'` đặt ở **WHERE** trên bảng **LEFT JOIN** ⇒ **giết `left join`**:
        //     xe **không có** bản ghi khách tương ứng bị **loại hẳn** (NULL không thoả `= '1'`). Đúng trạng thái
        //     **"chết có điều kiện"** của #414 — muốn giữ thì phải chuyển điều kiện lên `ON`.
        //   ⇒ ② Mọi mệnh đề lọc chiến dịch (`cam.CamID`, `cam.CamNo`, `cam.CamName`, `cam.IsActive`) cũng nằm ở
        //     **WHERE** trên bảng `cam` (LEFT JOIN) ⇒ khi người dùng **có** chọn chiến dịch thì ba `left join`
        //     `cc`/`cam` **hoá thành inner**; khi **không** chọn thì câu trả về **MỌI XE** của đại lý — kể cả xe
        //     chưa từng thuộc chiến dịch nào. **Một màn, hai hành vi hoàn toàn khác nhau** tuỳ ô lọc.
        //
        // 🔴🔴 **BA MỆNH ĐỀ ĐẠI LÝ DÙNG CHUNG MỘT BIẾN — VÀ CHÚNG `AND` VỚI NHAU**
        //     `…DealerCode**01**… = BuildClause("and", "**cam**.DealerCode", strDealerCodeConditionList, …)`
        //     `…DealerCode**02**… = BuildClause("and", "**cus**.DealerCode", strDealerCodeConditionList, …)`
        //     `…DealerCode**03**… = BuildClause("and", "**car**.DealerCode", strDealerCodeConditionList, …)`
        //   ⇒ Cùng một giá trị áp cho **ba** bảng trong **cùng một `WHERE`** ⇒ **AND cả ba**.
        //   📌 Thoạt nhìn giống ca **#809** (`strContactDateConditionList` dùng cho ba cột) nhưng ở #809 ba placeholder
        //     nằm ở **ba bảng tạm khác nhau** nên vô hại; **ở đây chúng cùng một câu** ⇒ **chiến dịch toàn quốc**
        //     (`cam.DealerCode` là mã hãng/rỗng, khác mã đại lý) sẽ **loại sạch** danh sách khách.
        //     ⇒ Cùng một cách viết, **hai kết cục khác nhau** — phải đọc **vị trí** placeholder, không chỉ đếm số lần dùng biến.
        //
        // 🔴🔴 **`CASE` TRẠNG THÁI KHÔNG CÓ `ELSE` — VÀ THỨ TỰ NGƯỢC TRỰC GIÁC**
        //     `case cc.Status when '1' then N'Đã liên hệ' when '2' then N'Chưa liên hệ'`
        //     `                when '3' then N'Không liên hệ' end as NewStatus`
        //   ⇒ ① **Không `ELSE`** ⇒ trạng thái ngoài {1,2,3} ⇒ `NewStatus` = **NULL**; và xe không thuộc chiến dịch
        //     (`cc.Status` NULL) cũng ra **NULL** ⇒ hai nguyên nhân khác hẳn nhau cho **cùng một ô trống**.
        //   ⇒ ② **`'1' = Đã liên hệ`, `'2' = Chưa liên hệ`** — **ngược** thói quen (thường `1` = chưa làm).
        //     Tra `TERP.Constants` **không** thấy lớp hằng nào cho trạng thái `ser_camContact` ⇒ **ba chuỗi này là
        //     literal viết thẳng trong SQL**, không có hằng để đối chiếu ⇒ nơi khác rất dễ hiểu ngược.
        // 🔴 Câu thứ nhất `SELECT * FROM …Ser_Campaign` ⇒ trả toàn bộ cột (họ #763).
        // 📌 Mini: `GET /api/campaigns/{camId}/customers` — giữ **đúng** ngữ nghĩa `left join` (không giết bằng WHERE),
        //   **đếm riêng** số dòng mà nguồn sẽ loại, và trả `statusText` **có nhánh mặc định**.
        app.MapGet("/api/campaigns/{camId}/customers", async (string camId, AppDbContext db, ITenantContext t,
            string? dealerCode) =>
        {
            var cid = (camId ?? "").Trim();
            var dl = (dealerCode ?? "").Trim().ToUpperInvariant();
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Where(c => dl.Length == 0 || c.DealerCode == dl)
                .Select(c => new { c.Id, c.CarID, c.CusID, c.PlateNo, c.FrameNo, c.TradeMark, c.DealerCode, c.FlagActive })
                .ToListAsync();
            var cusList = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.CusCode, c.CusName, c.Mobile, c.Address, c.FlagActive }).ToListAsync();
            var cusMap = cusList.GroupBy(x => x.CusCode).ToDictionary(g => g.Key, g => g.First());
            var rows = cars.Select(c =>
            {
                cusMap.TryGetValue(c.CusID ?? "", out var cus);
                // Nguon dat cus.Isactive = 1 va car.isactive = 1 o WHERE tren bang LEFT JOIN => GIET left join.
                var sourceWouldDrop = cus == null || cus.FlagActive != "1" || c.FlagActive != "1";
                return new { c.CarID, c.PlateNo, c.FrameNo, c.TradeMark, c.DealerCode,
                    cusId = c.CusID, cusName = cus?.CusName, mobile = cus?.Mobile, address = cus?.Address,
                    sourceWouldDrop };
            }).ToList();
            return Results.Ok(new
            {
                camId = cid, dealerCode = dl.Length > 0 ? dl : null,
                count = rows.Count, items = rows,
                rowsSourceWouldDrop = rows.Count(r => r.sourceWouldDrop),
                statusTextMap = new { _1 = "Đã liên hệ", _2 = "Chưa liên hệ", _3 = "Không liên hệ", other = "(khong xac dinh)" },
                sourceBaseTableIsCarNotCampaign = "NGUON: FROM ser_car car LEFT JOIN ser_customer / ser_camContact / Ser_Campaign / ser_mst_model => BANG GOC la XE, khong phai chien dich. Khi nguoi dung KHONG chon chien dich thi cau tra ve MOI XE cua dai ly, ke ca xe chua tung thuoc chien dich nao; khi CO chon thi cac menh de tren cam.* nam o WHERE lam ba left join hoa thanh INNER => MOT MAN, HAI HANH VI hoan toan khac nhau tuy o loc",
                sourceWhereKillsLeftJoin = "and cus.Isactive = 1 va car.isactive = 1 dat o WHERE tren bang LEFT JOIN => GIET left join: xe khong co ban ghi khach tuong ung bi LOAI HAN (NULL khong thoa = 1). Dung trang thai CHET CO DIEU KIEN cua #414 — muon giu thi phai chuyen dieu kien len ON",
                threeDealerClausesShareOneVariable = "DealerCode01/02/03 deu dung strDealerCodeConditionList cho ba bang cam/cus/car trong CUNG MOT WHERE => AND ca ba. Thoat nhin giong #809 (mot bien cho ba cot) nhung o #809 ba placeholder nam o BA BANG TAM khac nhau nen vo hai; o day chung CUNG MOT CAU => chien dich TOAN QUOC (cam.DealerCode khac ma dai ly) se LOAI SACH danh sach khach. Cung mot cach viet, HAI ket cuc — phai doc VI TRI placeholder, khong chi dem so lan dung bien",
                sourceCaseHasNoElse = "case cc.Status when 1 then Da lien he when 2 then Chua lien he when 3 then Khong lien he end as NewStatus — KHONG co ELSE => trang thai ngoai {1,2,3} ra NULL; va xe khong thuoc chien dich (cc.Status NULL) cung ra NULL => HAI nguyen nhan khac han nhau cho CUNG MOT o trong",
                sourceStatusOrderIsCounterintuitive = "1 = Da lien he, 2 = Chua lien he — NGUOC thoi quen (thuong 1 = chua lam). Tra TERP.Constants KHONG thay lop hang nao cho trang thai ser_camContact => ba chuoi nay la LITERAL viet thang trong SQL, khong co hang de doi chieu => noi khac rat de hieu nguoc",
                sourceSelectsStar = "cau thu nhat SELECT * FROM ...Ser_Campaign => tra toan bo cot (ho #763)",
                twoMachinesVerified = "md5 chuan hoa tren may 150 = 836f094c KHOP laptop",
            });
        }).RequireAuthorization();

        app.MapPost("/api/stockins/import-partinstance", async (PartInstanceImportDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var lines = dto.Lines ?? new List<PartInstanceImportLineDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "khong co dong nao de nhap" });
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var partCodes = lines.Select(l => (l.PartCode ?? "").Trim()).Where(x => x.Length > 0).Distinct().ToList();
            var locCodes = lines.Select(l => (l.LocationCode ?? "").Trim()).Where(x => x.Length > 0).Distinct().ToList();
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId && partCodes.Contains(p.PartCode))
                .Select(p => p.PartCode).ToListAsync();
            // Nguon loc them IsActive = Flag.Active trong CheckExistLocation — Mini giu dung.
            var locs = await db.SerMstLocations
                .Where(l => l.OrgId == t.OrgId && l.IsActive == "1" && l.LocationCode != null && locCodes.Contains(l.LocationCode))
                .Select(l => new { l.LocationCode, l.StockNo }).ToListAsync();
            var locMap = locs.GroupBy(x => x.LocationCode!).ToDictionary(g => g.Key, g => g.First().StockNo);
            var rows = lines.Select((l, i) =>
            {
                var pc = (l.PartCode ?? "").Trim();
                var lc = (l.LocationCode ?? "").Trim();
                var partOk = parts.Contains(pc);
                var locOk = locMap.ContainsKey(lc);
                var stockFromLocation = locOk ? locMap[lc] : null;
                var declared = (l.StockNo ?? "").Trim();
                return new
                {
                    rowIndex = i, partCode = pc, locationCode = lc,
                    partFound = partOk, locationFound = locOk,
                    stockNoDeclared = declared.Length > 0 ? declared : null,
                    stockNoFromLocation = stockFromLocation,
                    stockNoOverwritten = declared.Length > 0 && stockFromLocation != null && declared != stockFromLocation,
                    error = !partOk ? "Ser_Part_NotFound" : (!locOk ? "Ser_Location_NotFound" : null),
                };
            }).ToList();
            var bad = rows.Where(r => r.error != null).ToList();
            var overwritten = rows.Count(r => r.stockNoOverwritten);
            return Results.Ok(new
            {
                lineCount = rows.Count, invalidCount = bad.Count, invalid = bad,
                stockNoOverwrittenCount = overwritten, items = rows,
                canImport = bad.Count == 0,
                sourceAddsAndReadsSameColumn = "NGUON: trong cung mot khoi #region // Add ID fields, Columns.AddRange them cot STOCKNO roi vong lap doc chinh cot do (string strStockNo = row[STOCKNO].ToString()) va sau do GHI DE bang dtLocation.Rows[0][STOCKNO]. (1) Neu client CHUA co cot STOCKNO: cot vua them RONG nen strStockNo LUON RONG => bien chet. (2) Neu client DA co cot do: Columns.AddRange nem DuplicateNameException => toan bo lan nhap hong voi loi .NET tho",
                sourceOverwritesDeclaredStockNo = "trong CA HAI truong hop, gia tri cuoi cung ghi xuong la kho suy ra tu VI TRI (dtLocation.Rows[0][STOCKNO]) chu khong phai kho nguoi dung khai trong file => neu file nhap co cot kho thi gia tri do bi BO IM LANG. Mini GIU kho nguoi dung khai va BAO RO khi no khac kho suy tu vi tri (stockNoOverwritten)",
                newVariantOfOverwriteFamily = "bien the moi cua ho cot-bi-ghi-de: #813 (TempFileAttachment nhan hai kieu) va #821 (alEffectiveColumn tro nham cot) deu o tang GHI; ca nay o tang CHUAN BI DU LIEU DAU VAO",
                rows0IsSafeHere = "AM TINH (tranh lap bay #818 ve CHIEU kiem): CheckExistPart va CheckExistLocation deu nem khi KHONG tim thay (Ser_Part_NotFound / Ser_Location_NotFound, mau if (dt == null || dt.Rows.Count == 0) throw) => dtPart.Rows[0] / dtLocation.Rows[0] ngay sau do CO bao dam. Thuoc nhom 25 site co guard gian tiep cua #814, KHONG phai nhom 44 ca tran trui. CheckExistLocation con loc them IsActive = Flag.Active",
                sourceHardcodesTableName = "dsPartInstance.Tables[\"Ser_Inv_StockInDetail\"] — client gui sai ten bang thi dtPartInstance la NULL => NullReferenceException ngay o dong Columns.AddRange, KHONG guard",
                authorsOwnDoubtComment = "alParamsCoupleError = ProcessStockIn(_dbDealer, //Check lai — chu thich nghi ngo cua chinh tac gia; va ProcessStockIn chinh la duong nhap kho chinh da doc o #802 (guard so luong am song o ProcessSaveStockInPb, khong o day)",
                transactionModelIsConsistent = "AM TINH: bNeedTransaction_Main/WH/Dealer du ba, if (bIsWSMain) bNeedTransaction_Dealer = false (khuon #748), CommitSafety cho ca ba => khong thuoc nhom lech handle cua #803",
                twoMachinesVerified = "md5 chuan hoa tren may 150 = 414678c1 KHOP laptop",
            });
        }).RequireAuthorization();

        app.MapGet("/api/_meta/car-owner-join-sweep", () => Results.Ok(new
        {
            trigger = "khuon join ser_car ... on ro.CarID = car.CarID AND ro.CusID = car.CusID gap BA lan: #752 (DMSWROGet), #788 (thong ke dich vu), #834 (phieu giao viec)",
            joinSerCarSites = 390,
            ofWhichLeftJoin = 114,
            sitesWithOwnerCondition = 251,
            innerWithOwnerCondition = 201,
            leftWithOwnerCondition = 50,
            distinctFunctionsWithInner = 124,
            liveFunctionsWithInner = 59,
            liveExamples = new[] { "DMSWROGet (#752)", "Ser_AssignmentWork_Get + _ForTab (#834)",
                "Ser_App_GetStatusList / _01_New20201230 / _01_WH_New20201230 / _Get_New20190621 (lich hen)",
                "Ser_CustomerCare_GetNew / _All / hai ban _WH (cham soc khach)", "Ser_CustomerCareMace_Get",
                "Ser_ROInvoice_Get_New20230220 / _WH_New20220926 (hoa don)",
                "TAM ham Ser_ROWarrantyReportHTC_*_New20230417 (HTC/RLU/RLUU/OnlyOneROWID, ca _WH)",
                "Ser_CampaignDealerRpt(_WH)", "Ser_Customer_GetByJDPowerTerm_New20210618",
                "ba ham HTCMobileTVO_* (app di dong)" },
            consequence = "xe DOI CHU (ro.CusID = chu luc lap lenh khac car.CusID = chu hien tai) => dong BIEN MAT IM LANG khoi tat ca nhung man nay. MOT loi, 59 mat",
            functionsDoingItRight = new[] { "SerInsuranceDebitDetailGet(_WH) (#790)", "CarSv_Ser_CustomerCar_Get",
                "SerStockOutOrderGet / _GetQuote / _GetWH", "SerStockOutPaperRpt",
                "SerStockOutSearch / _New20180623 / _New20240115" },
            leftPatternExists = "khuon LEFT TON TAI va duoc dung co y thuc => 201 site INNER kia KHONG phai quy uoc nha",
            bothInOneFunction = "SerCusDebitDetailGet (Debit.cs) co CA HAI trong cung mot than: dong 1052 JOIN Ser_Car car (viet TRAN => INNER) va dong 1066 left join ser_car car; lap lai y het o 1210/1224; them 1383 left join ser_car car with(nolock) => trong CUNG MOT HAM, hai cau truy van cung noi ser_car nhung MOT CAU NUOT DONG, mot cau khong => hai bang ket qua cua cung mot man co PHAM VI DU LIEU KHAC NHAU",
            bareJoinIsInnerJoin = "JOIN viet tran chinh la INNER JOIN — da canh bao o #788, nay la bang chung thu hai rang no DE DOC LUOT",
            notOverclaimed = "59 la so ham LIVE CO KHUON do, khong phai 59 loi da chung minh — muc do anh huong tuy tan suat xe doi chu trong du lieu that, thu CHUA DO DUOC vi khong co DB",
        })).RequireAuthorization();

        app.MapGet("/api/assignmentworks/search", async (AppDbContext db, ITenantContext t,
            string? roId, string? roNo, string? dealerCode, int? skip, int? take) =>
        {
            var qy = db.SerAssignmentWorks.Where(x => x.OrgId == t.OrgId);
            var rid = (roId ?? "").Trim();
            if (rid.Length > 0) qy = qy.Where(x => x.ROID == rid);
            var rno = (roNo ?? "").Trim();
            if (rno.Length > 0) qy = qy.Where(x => x.RONo == rno);
            // #1467 §12: nguon Ser_AssignmentWork_Get loc that theo ro.DealerCode (join Ser_RO qua ROID) — tham so
            //   dealerCode o day truoc day NHAN vao nhung KHONG BAO GIO duoc ap dung (dieu kien bien mat, ho #410).
            var dc = (dealerCode ?? "").Trim();
            if (dc.Length > 0) qy = qy.Where(x => db.RepairOrders.Any(r => r.OrgId == t.OrgId && r.RONo == x.RONo && r.DealerCode == dc));
            var totalBeforeTop = await qy.CountAsync();
            var rows = await qy.OrderBy(x => x.Id).Skip(skip ?? 0).Take(Math.Min(take ?? 500, 2000))
                .Select(x => new { x.Id, x.ROID, x.RONo, x.WorkTypeStart, x.WorkTypeFinish,
                    x.SCCPlanStartDTime, x.SCCPlanFinishDTime, x.SCCActualStartDTime, x.SCCActualFinishDTime,
                    x.CreateDTime, x.CreateBy })
                .ToListAsync();
            var awIds = rows.Select(r => r.Id).ToList();
            var roNos = rows.Select(r => r.RONo).Distinct().ToList();
            var engs = await db.SerAssignmentWorkEngineers
                .Where(e => e.OrgId == t.OrgId && awIds.Contains(e.AssignmentWorkId)).AsNoTracking().ToListAsync();
            // Ba nguyen nhan mat dong cua nguon — Mini DEM thay vi bo im lang.
            var engineerNos = await db.ServiceEngineers.Where(e => e.OrgId == t.OrgId)
                .Select(e => e.EngineerNo).ToListAsync();
            var droppedEngineerNotInCatalog = engs.Count(e => !engineerNos.Contains(e.EngineerNo));
            var carPairs = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.CarID, c.CusID }).ToListAsync();
            var roList = await db.RepairOrders.Where(r => r.OrgId == t.OrgId && roNos.Contains(r.RONo))
                .Select(r => new { r.RONo, r.CarID, r.CusID }).ToListAsync();
            var carSet = carPairs.Where(c => c.CarID != null).Select(c => c.CarID + "|" + (c.CusID ?? "")).ToHashSet();
            var droppedCarOwnerChanged = roList.Count(r => r.CarID != null && !carSet.Contains(r.CarID + "|" + (r.CusID ?? "")));
            return Results.Ok(new
            {
                count = rows.Count, items = rows, engineerRowCount = engs.Count,
                totalBeforeTop, skip = skip ?? 0, take = Math.Min(take ?? 500, 2000),
                rowsSourceWouldCutOff = Math.Max(0, totalBeforeTop - 500),
                droppedEngineerNotInCatalog, droppedCarOwnerChanged,
                sourceTopFiveHundredWithoutOrderBy = "select top 500 ... INTO #tmpsaw KHONG co ORDER BY (#415): qua 500 phieu thi cat 500 dong BAT KY, va vi la SELECT ... INTO nen them ORDER BY cung VO NGHIA. Ban web KHONG co tham so phan trang de lay phan con lai (ban _ForTab thi CO)",
                sourceInnerJoinCarByOwner = "inner join ser_car car on ro.CarID=car.CarID AND ro.CusID=car.CusID AND ro.DealerCode=car.DealerCode => xe DOI CHU thi ro.CusID (chu luc lap lenh) khac car.CusID (chu hien tai) => phieu giao viec BIEN MAT khoi man tra. Khuon da bat o #752 va #788 — lan thu BA",
                sourceInnerJoinEngineerChainsWith819 = "cau thu ba: from Ser_AssignmentWorkEngineer sawe inner join #tmpsaw ... INNER JOIN Ser_Engineer se on sawe.EngineerID = se.EngineerID => ky thuat vien bi XOA khoi danh muc thi dong phan cong bien mat. Ma #819 da chung minh SerEngineerDelete XOA CUNG (delete from Ser_Engineer), guard duy nhat la CheckExistEngineer (ton tai), KHONG kiem rang buoc => CHUOI NHAN QUA HOAN CHINH: xoa KTV => inner join nuot dong => phieu giao viec mat nguoi thuc hien ma KHONG co loi nao bao",
                secondPairOfWriteGuardAndReadJoin = "day la cap (dau ghi thieu guard + dau doc dung inner join) thu HAI, sau cap Ser_Mst_Service_Delete <-> #788 — o do dau ghi CO guard nen hai dau khop (xem #825)",
                sourceDealerFilterIsBareVariable = "zzzzClauseWhere_strDealerCode dung bien TRAN — dung 161 site da dem o #833 => loc dai ly chi song neu client tu ghep toan tu",
                sourceJoinsAcrossTwoDatabases = "Ser_AssignmentWork va Ser_AssignmentWorkEngineer doc tu [@strDBName_CommonCenter] con Ser_RO / ser_car / Ser_Engineer doc CUC BO => mot cau inner join bac qua HAI CSDL",
                tabletVersionIsRicherThanWeb = "AM TINH — NGUOC khuon #794/#796: ban _ForTab co PHAN TRANG (strFt_RecordStart/strFt_RecordCount) va SAU bo loc ma ban web khong co (strROCreator, strROCreatedBy, strEngineerID, strROStatusList, strWorkTypeStart, strWorkTypeFinish), lai co 2 Raise trong khi ban web co 0",
                tabletUsesConvertNotTryParse = "ban _ForTab dung Convert.ToInt64(strFt_RecordStart) — khong TryParse => chuoi rong/chu nem FormatException THO (khuon #802)",
                leftJoinsAreSafe = "AM TINH: left join Ser_MST_Model va left join Ser_GroupRepair => khong nuot dong khi thieu model / nhom tho",
                twoMachinesVerified = "md5 chuan hoa Ser_AssignmentWork_Get tren may 150 = 6d69608a KHOP laptop",
            });
        }).RequireAuthorization();

        app.MapGet("/api/_meta/buildclause-missing-operator-sweep", () => Results.Ok(new
        {
            trigger = "#832 chung minh bang ma nguon: CommonUtils/DataUtils.cs:1074 BuildClause tra chuoi RONG neu gia tri khong bat dau bang toan tu (#410)",
            buildClauseSites = 1812,
            buildClauseConditionListSites = 579,
            contractRevealedByNaming = "dai da so doi so thu ba mang hau to …ConditionList (strDealerCodeConditionList 226, strStatusConditionList 83, strROIDConditionList 66, strPlateNoConditionList 59, strFrameNoConditionList 47, strCreatedDateConditionList 47...) => hau to do CHINH LA loi hua chuoi da mang toan tu. Va 17 site viet thang \"=\" + strDealerCode — cach chac chan dung",
            sitesUsingBareVariable = 161,
            topBareVariables = new[] { "strCheckInDate 29", "strDealerCode 13", "strROExpenseType 8", "strCusName 8",
                "strCreator 7", "strRemark 6", "strAppDateTime 6", "strUserCode 4", "strPartId 4", "strPartCode 4",
                "strModel 4", "strIsDebit 4", "strSupplierID 3", "strRoNo 3" },
            notOverclaimed = "KHONG ket luan ca 161 deu hong: nhieu man co the luon gui kem dau =. Day la BE MAT RUI RO da dinh luong, va viec loc co song hay khong phu thuoc hoan toan vao client tu ghep toan tu — ma TEN THAM SO khong he noi ra dieu do",
            verifiedLiveCases = new[]
            {
                "SerQuotePartRpt (#832): t.DealerCode VA t.QuoteID deu tran; WS truyen thang gia tri client",
                "Ser_AssignmentWork_Get (AssignmentOfWork.cs:2016, WS goi 1): BuildClause(and, ro.DealerCode, strDealerCode, ...) — man GIAO VIEC, cung rui ro ro cheo dai ly",
                "Email_SendEmail_Get (SendMail.cs:698, WS goi 1): y het",
            },
            excludedDeadCase = "BuildGetAverageCost01xxx (Inventory.Stock.cs:3833) cung trong danh sach nhung WS goi 0 — dung khuon hau to xxx CHET (#802) nen LOAI",
            variableNameContradictsItsValue = "Inventory.Stock.cs:3833 va SendMail.cs:698 dat ten bien la zzzzClauseWhereDealerCodeConditionList = SqlUtils.BuildClause(and, t.DealerCode, strDealerCode, ...) => TEN BIEN hua ConditionList (co toan tu) nhung GIA TRI truyen vao la bien TRAN. Nguoi doc sau se tin ten bien va bo qua. Day la ten-noi-doi o CAP BIEN CUC BO, khac cac ca truoc (ten ham / ten cot)",
            mislabeledErrorParam = "BizCarSv.Service.RO.cs:57 viet , \"strCheckInDate\", strFrameNoList trong alParamsCoupleError => nhat ky loi ghi SO KHUNG duoi nhan NGAY TIEP NHAN (ho #741/#744)",
            sweepRule = "grep -noE SqlUtils.BuildClause\\([^;]{0,200} roi lay DOI SO THU BA; neu la bien str* KHONG co hau to ConditionList/List/Pattern va KHONG bat dau bang \"=\" + => NGHI NGAY, roi loc tiep bang LIVE/CHET (#820) truoc khi bao",
        })).RequireAuthorization();

        app.MapGet("/api/partquotes/part-report", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? quoteNo) =>
        {
            var all = await db.PartQuotes.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var qn = (quoteNo ?? "").Trim();
            var heads = all.Where(x => qn.Length == 0 || x.QuoteNo == qn).ToList();
            var ids = heads.Select(h => h.Id).ToList();
            var lines = await db.PartQuoteLines
                .Where(l => l.OrgId == t.OrgId && ids.Contains(l.PartQuoteId)).AsNoTracking().ToListAsync();
            var rows = lines.Select(l =>
            {
                var head = heads.First(h => h.Id == l.PartQuoteId);
                // Cong thuc nguon: Qty*Price*Factor + Qty*Price*0.01*VAT*Factor
                var beforeVat = l.Quantity * l.UnitPrice * l.Factor;
                var amount = beforeVat + l.Quantity * l.UnitPrice * 0.01m * l.Vat * l.Factor;
                return new { head.QuoteNo, head.CusId, head.CusName, head.Mobile, l.PartCode, l.PartName,
                    l.Unit, l.Quantity, l.UnitPrice, l.Vat, l.Factor,
                    amountBeforeVat = beforeVat, amount };
            }).ToList();
            return Results.Ok(new
            {
                count = rows.Count, items = rows,
                quoteHeadCount = heads.Count, quoteHeadCountIgnoringFilter = all.Count,
                headsSourceWouldReturnExtra = all.Count - heads.Count,
                sourceFiltersVanishSilently = "BUG THAT: ham goi BuildClause(and, t.DealerCode, strDealerCode, @p, ...) va BuildClause(and, t.QuoteID, strQuoteID, ...) — KHONG co tien to toan tu. Doc CommonUtils/DataUtils.cs:1074: BuildClause chi dat nCase khi chuoi BAT DAU BANG =, !=, >=, <=, LIKE, NOT LIKE, IS NULL, IS NOT NULL, IN, NOT IN. Khong khop thi nCase giu 0 => khong nhanh if nao chay => strbdResult rong => if (strbdResult.Length < 1) return \"\" => DIEU KIEN BIEN MAT IM LANG",
                consequenceCrossDealer = "client gui D01 (ma dai ly thuan) thi CA HAI menh de bien mat => bao cao tra ve TAT CA bao gia cua MOI dai ly. Chi khi client tu gui =D01 moi loc",
                wsPassesRawValue = "WSCarSv.asmx.cs:20645 truyen THANG strDealerCode/strQuoteID tu client xuong, KHONG them toan tu => viec loc phu thuoc vao HOP DONG NGAM rang client tu ghep dau =",
                fifthMechanismOfCrossDealerLeak = "co che thu NAM cua chuoi ro du lieu cheo dai ly (#761/#764/#765/#828): tham so CO vao BuildClause nhung THIEU TOAN TU nen bi ham do nuot. Day cung la BANG CHUNG MA NGUON cho #410",
                columnNameLies = "isnull(cus.Tel, cus.mobile) cusMobile — cot ten mobile nhung UU TIEN Tel (dien thoai ban), chi roi ve mobile khi Tel NULL; ma cus.Mobile CUNG duoc tra rieng => hai cot cung noi ve dien thoai, mot cai mang ten SAI",
                creatorNameLostIfUserMoved = "left join sys_user su on t.Creator = su.UserCode AND t.DealerCode = su.DealerCode (doc tu CommonCenter) — la LEFT join nen khong nuot dong, nhung nguoi tao bao gia da CHUYEN DAI LY thi UserName tra ve RONG",
                amountFormulaIsCorrect = "AM TINH: Amount = Qty*Price*Factor + Qty*Price*0.01*VAT*Factor = Qty*Price*Factor*(1 + VAT/100) => VAT tinh tren gia DA nhan he so, dung y; va 0.01*VAT la NHAN so thuc nen KHONG dinh bay chia nguyen VAT/100 cua #408. Chu thich nguyen van canh hai dong do: -------20121226 - issue 813",
                sourceSelectsStar = "SELECT t.* hai lan + select * from #tbl_Inv_Quote => tra toan bo cot (ho #763)",
                tempTableDropOrderIsFine = "AM TINH: drop table #tbl_Inv_Quote o cuoi, va select lay du lieu TRUOC khi drop => dung thu tu",
                lastFunctionInFileTrap = "day la HAM CUOI FILE => phai dung nhanh du phong [ -z $E ] && E=$((L+1)) khi trich, neu khong md5 ra d41d8cd9 (md5 chuoi rong) — dung bay C0-310. Lan nay da vap va tu sua ngay",
                twoMachinesVerified = "Inventory.Quote.cs 2151 dong tren CA HAI may; md5 chuan hoa tren 150 = 936def49 KHOP laptop",
            });
        }).RequireAuthorization();

        app.MapGet("/api/_meta/dead-parameter-sweep", () => Results.Ok(new
        {
            trigger = "#806 (strROIDList sai toan tu), #808 (strModelCodeList bake nham bien), #827 (strStatus khong vao SQL)",
            method = "voi moi public DataSet, doc TRON chu ky nhieu dong (toi dau dong ngoac dong), lay tap tham so str*, roi dem so lan xuat hien trong THAN; bang 0 => ung vien",
            rawCandidates = 2532,
            afterDroppingInfraParams = 53,
            afterDroppingFosAndRegexNoise = 24,
            afterDroppingCommentedOutParams = 18,
            commentedOutNotDead = new[] { "CarSv_SerCarUpdate_KeyPlateNo/_KeyVIN/CarSv_Ser_CustomerCar_SalesCreate_New20180622/_MBSCreate: strPrjCode",
                "SerStockInStatusUpdateToFinishedAdjustment: strIsAdjustment", "SerROToRepaireStatus: strTotalActHours (//, string strTotalActHours)" },
            rbacGroup = "strDealerCodeList CHET o BA ham System.cs: Ser_SysGetPartner, Ser_SysGetObjectType, Ser_SysGetMapSysUserSysObjectForCurrentUser => o loc DAI LY khong bao gio vao SQL => ba man he thong tra ve TOAN BO doi tac / loai doi tuong / anh xa nguoi dung-doi tuong. Noi chuoi #761/#764/#765 (ro du lieu cheo dai ly o tang phan quyen) — CO CHE THU TU: tham so loc chet ngay o biz",
            sharePartCreate = "SP_SharePartCreate (PartOrder.cs) bo BON tham so vo huong: strCreatedDate, strCreatedBy, strPartID, strQuantityShare — du lieu that lay HOAN TOAN tu DataSet dsSPDetail => client gui strPartID/strQuantityShare ma khong gui dsSPDetail thi KHONG TAO GI; strCreatedBy/strCreatedDate gui len cung khong duoc dung",
            partOrderCreatorFilter = "Ser_Part_OrderGet_StatusList (PartOrder.cs) VA Ser_Part_OrderGet_StatusList_WH (WH.cs) deu co strOrderCreatorCodeConditionList khong vao than => o NGUOI TAO DON vo tac dung o CA dai ly lan kho. Cap _WH LECH GIONG NHAU — khac #801 (mot ban dung mot ban sai)",
            warrantyReportGroup = "Ser_ROWarrantyReport_Create_20230220 va _Update_V2_New20230220 bo strModelID; Ser_ROWarrantyReport_ItemStatus_Update va _V2 bo strROID. strModelID nam dung trong 13 cot chup anh ma #798 phat hien ban _20230220 them vao => cot CO trong danh sach ghi nhung GIA TRI lay tu noi khac, khong phai tham so",
            remainingFive = new[] { "Ser_Inv_Quote_Create: strIsActive", "SerAverageCost: strPartId", "Ser_Inv_StockIn_Save: strOrderPartId",
                "SerStockOutStatusUpdateToFinished: strOldStockOutID", "SerROHistoryGet: strStatus (#827)" },
            needsReading = "SerAverageCost bo strPartId dang soi nhat: GIA VON BINH QUAN ma khong nhan ma phu tung thi tinh cho CAI GI? Chua doc than ham => CAN DOC TIEP, khong ket luan",
            measurementLesson = "khuon nay can BA tang loc (tham so ha tang / nhieu regex / THAM SO DA COMMENT trong chu ky). Tho 2532 -> loc du 18. Rieng tang da-comment loai 6/24 — bo qua se bao oan 25%",
        })).RequireAuthorization();

        app.MapGet("/api/rohistories", async (AppDbContext db, ITenantContext t, string? roId, string? status) =>
        {
            var qy = db.RoHistories.Where(x => x.OrgId == t.OrgId);
            var rid = (roId ?? "").Trim();
            if (rid.Length > 0) qy = qy.Where(x => x.ROID == rid);
            // Nguon hard-code in(REJ) va BO QUA tham so strStatus — Mini dung tham so that.
            var st = (status ?? "").Trim();
            var appliedStatus = st.Length > 0 ? st : "REJ";
            var rows = await qy.Where(x => x.Status == appliedStatus)
                .OrderByDescending(x => x.LogLUDateTime)
                .Select(x => new { x.Id, x.ROHID, x.ROID, x.Status, x.Reason, x.LogLUDateTime, x.LogLUBy })
                .Take(1000).ToListAsync();
            var allStatusCount = await qy.CountAsync();
            return Results.Ok(new
            {
                count = rows.Count, items = rows, roId = rid.Length > 0 ? rid : null,
                appliedStatus, rowCountIgnoringStatus = allStatusCount,
                rowsSourceWouldHide = allStatusCount - rows.Count,
                sourceIgnoresStatusParameter = "NGUON: chu ky nhan string strStatus nhung SQL viet cung AND td.Status in(REJ); grep -c strStatus tren TRON than ham = 1 — dung MOT lan, o CHU KY. No khong vao alParamsCoupleError, khong vao BuildClause, khong vao Replace => man lich su lenh sua chua CHI tra ve ban ghi bi TU CHOI, bat ke nguoi dung chon trang thai nao",
                rejConstantValue = "REJ = TConst.Ser_RO_Stage.RejectRO; chu thich nguyen van o Const.Main.cs:179 la // Huy // Lap lenh sua chua (HAI loi chu thich dinh nhau, da ghi o #815)",
                differsFrom806 = "khac #806 (strROIDList CO vao SQL nhung sai toan tu =): o day tham so KHONG vao SQL chut nao",
                sourceConcatenatesOperator = "BuildClause(and, td.ROID, \"=\" + strROID, @p, ref alParamsCoupleSql) — noi toan tu vao gia tri (ho #779): strROID rong thi doi so thanh chuoi = chu khong phai rong",
                sourceSelectsStar = "select * => keo toan bo cot cua Ser_ROHistory ve client (ho #763)",
                sourceReadsAnotherDbByFullName = "[@strDBName_CommonCenter].[dbo].Ser_ROHistory voi @strDBName_CommonCenter <- _strConfig_DBName_Main (TEN HANG NOI DOI, lan thu BAY sau #745/#750/#763/#768/#779/#790) trong khi handle la _dbDealer",
                sourceOpensTransactionForReadOnly = "bNeedTransaction_Dealer = true + RollbackSafety(_dbDealer) cho ham CHI DOC (khuon #803)",
                sourceHasNoGuardByNature = "AM TINH (#403): Raise=0 va KHONG co #region Check — ham thuan doc, dung ban chat",
                needsVerification = "CAN XAC MINH: Ser_RO_Delete (Service01.cs:5763) xoa Ser_ROServiceItemsEngineer bang inner join on t.EngineerID = q.EngineerID and t.ItemID = q.ItemID — KHONG co ROID trong dieu kien join. Neu cung cap (EngineerID, ItemID) xuat hien o RO khac thi XOA NHAM. Chua co DB de do tinh duy nhat cua ItemID => KHONG ket luan",
                miniModelNote = "Mini CHUA biet du cot cua Ser_ROHistory (nguon dung select *); entity RoHistory chi giu khoa doc duoc tu Ser_RO_Delete: ROHID + ROID, cong Status/Reason/LogLU*",
            });
        }).RequireAuthorization();


        app.MapPost("/api/rohistories", async (RoHistoryDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rohid = (dto.ROHID ?? "").Trim();
            if (rohid.Length == 0) return Results.BadRequest(new { error = "Chua nhap ROHID" });
            var row = await db.RoHistories.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ROHID == rohid);
            if (row is null) { row = new RoHistory { OrgId = t.OrgId, ROHID = rohid }; db.RoHistories.Add(row); }
            row.ROID = (dto.ROID ?? row.ROID ?? "").Trim();
            row.Status = string.IsNullOrWhiteSpace(dto.Status) ? row.Status : dto.Status!.Trim();
            if (dto.Reason != null) row.Reason = dto.Reason;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = dto.LogLUBy;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ROHID, row.ROID, row.Status, row.Reason, row.LogLUDateTime });
        }).RequireAuthorization();


        // ===== 🔴 #957 `Ser_ROHistory_Create` (LIVE — companion-scan #400 trong CÙNG FILE `Service01.cs:13280`) =====
        // Nguồn qua helper `InsertToROHistory` (`:13223`): LUÔN CHÈN DÒNG MỚI vào `Ser_ROHistory` (ROHID sinh bởi
        //   `select @@Identity`), ghi `ROID`/`Status`/`HistoryDate`/`UserCode`/`Note`, rồi nhân bản dòng vừa chèn
        //   sang `_dbWH` (Data WH — không mô phỏng, Mini không có kho tách biệt).
        // 🔴 KHÁC HẲN `POST /api/rohistories` Ở TRÊN (đã port cho một hàm khác — UPSERT theo `ROHID` có sẵn, dùng
        //   cho việc SỬA một dòng lịch sử đã có): hàm này KHÔNG nhận ROHID đầu vào, mỗi lần gọi luôn tạo THÊM MỘT
        //   DÒNG MỚI — đúng ngữ nghĩa "ghi log", không phải "cập nhật trạng thái hiện tại".
        // Xác nhận LIVE: `_biz.Ser_ROHistory_Create(` có ở `HTCWSCarSv/WSCarSv.asmx.cs:11227`; đồng thời có DbService
        //   wrapper `TERP.HTCServiceClient/DbServices/SerROService.cs:1001` (cổng đối tác, không thấy caller WinForm).
        // ⚠️ Entity `RoHistory` (Mini) không có cột `UserCode`/`Note`/`HistoryDate` riêng — tái dùng đúng khuôn hai
        //   cột đã có (`LogLUBy`↔UserCode, `Reason`↔Note) như dòng port trước; `LogLUDateTime` nhận `HistoryDate`
        //   nếu parse được, không thì dùng giờ hệ thống (nguồn ghi thẳng chuỗi tham số, không có định dạng bắt buộc).
        // 🔴 Mini không có IDENTITY tự tăng dùng chung — sinh `ROHID` bằng GUID rút gọn để đảm bảo DUY NHẤT,
        //   khác nguồn (số nguyên tăng dần) nhưng giữ đúng ngữ nghĩa "khoá mới cho mỗi lần chèn".
        app.MapPost("/api/repairorders/history-log", async (RoHistoryCreateDto dto, AppDbContext db, ITenantContext t) =>
        {
            var roid = (dto.ROID ?? "").Trim();
            if (roid.Length == 0) return Results.BadRequest(new { error = "Cần ROID." });
            var status = (dto.Status ?? "").Trim();
            DateTime? historyDate = DateTime.TryParse(dto.HistoryDate, out var hd) ? hd : null;
            var row = new RoHistory
            {
                OrgId = t.OrgId,
                ROHID = Guid.NewGuid().ToString("N").Substring(0, 12),
                ROID = roid,
                Status = status,
                Reason = dto.Note,
                LogLUBy = dto.UserCode,
                LogLUDateTime = historyDate ?? DateTime.Now,
            };
            db.RoHistories.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ROHID, row.ROID, row.Status, note = row.Reason, userCode = row.LogLUBy, row.LogLUDateTime,
                alwaysInsertsNewRowNote = "Khac /api/rohistories (upsert theo ROHID) - moi lan goi day LUON la MOT dong lich su moi, dung nhu nguon." });
        }).RequireAuthorization();


        app.MapGet("/api/_meta/delete-guard-sweep", () => Results.Ok(new
        {
            trigger = "khuon Delete khong kiem rang buoc gap BA lan: #818 (co guard), #819 (khong), #824 (khong)",
            deleteFunctionsCalledByAllThreePaths = 60,
            declarationsFound = 56,
            withAtLeastOneRaise = 24,
            withZeroRaiseAndZeroCheck = 16,
            zeroGuardList = new[] { "Email_ConfigSendAuto_Delete", "Email_Config_Delete", "Email_SendEmailAutoTemp_Delete",
                "Email_TempEmail_Delete", "JDPowerTerm_Delete", "Mst_BOM_Delete", "Mst_DeliveryLocation_Delete",
                "Mst_Param_Delete", "SerCustomerGroupDelete", "SerInsuranceDelete", "Ser_CustomerCareBth_Delete",
                "Ser_Email_Attachment_Delete", "Ser_MST_PartGroup_Delete", "Ser_MST_ROWarrantyWork_Delete_Dealer",
                "Ser_Mst_Service_Delete", "Ser_ReceptionF_Delete_New20180921" },
            silentGuardDiscovery = "Ser_Mst_Service_Delete (Service.cs:1613-1814 md5 ad306357) co Raise=0 va Check*=0 nhung MO RA thi CO #region // Check tra BA bang (ser_mst_Service -> #tbl_Temp, Ser_ROServiceItems, Ser_ServicePackageServiceItems) roi if (ca hai rong) { delete } => GUARD CO THAT va dung nghiep vu",
            silentGuardIsItsOwnShape = "NHUNG do la GUARD IM LANG: neu CO rang buoc thi ham CHI KHONG XOA — khong Raise, khong tra ma loi, khong bao gi => nguoi dung bam Xoa, he thong im lang khong lam gi, TUONG DA XOA. Day la dang RIENG, khac han tam dang guard-vang-mat da ghi (#728/#736/#743/#747/#760/#774): guard HIEN DIEN va CHAY DUNG, chi KHONG PHAN HOI",
            measurementConsequence = "Raise=0 + Check*=0 KHONG ket luan duoc gi — phai MO RA DOC. Trong 16 ham tren, it nhat MOT cai la guard-im-lang chu khong phai khong-guard",
            functionsDoingItRight = new[] { "Ser_Mst_Part_Delete -> Ser_Part_NotDelete", "CheckStockOutForDelete -> Ser_Inv_StockOut_NotDelete",
                "Blt_Bullentin_Delete -> Blt_Bulletin_NotDelete (sai chinh ta Bullentin o TEN HAM)", "Ser_Inv_Quote_Delete -> Ser_Inv_Quote_SOONotDelete",
                "SerSupplierDelete -> Ser_Inv_StockIn_Exist_NotDelete_Supplier (#818)", "Ser_Inv_Stock_NotDeleteOnlyOneStock",
                "Ser_ReceptionF_DeleteX_ExistRONotDeleter (sai chinh ta NotDeleter)", "Ser_WarrantyReport_NotDelete_Accept", "Ser_WarrantyReport_NotDelete_Sent" },
            notAllLayerIsMissingIt = "co han mot quy uoc dat ten ma loi cho viec nay (9 ma *NotDelete*) => KHONG phai ca tang deu thieu",
            causalChainWith788 = "#788 ghi Ser_RO_Statistic_Service_ByGroup dung INNER JOIN Ser_Mst_Service => dich vu bi xoa khoi danh muc thi dong RO bien mat khoi thong ke, IM LANG. Nay thay dau kia: Ser_Mst_Service_Delete CO chan xoa khi con Ser_ROServiceItems => HAI DAU KHOP NHAU, du lieu cu kho roi vao canh do — TRU KHI ai xoa thang bang SQL hoac Ser_ROServiceItems da bi don truoc",
        })).RequireAuthorization();

        app.MapPut("/api/insurances/{insNo}", async (string insNo, InsuranceEditDto dto,
            AppDbContext db, ITenantContext t, string? dealerCode, string? partnerUserCode) =>
        {
            var no = (insNo ?? "").Trim();
            // #1008: InsNo chi duy nhat TRONG CUNG dai ly — them dealerCode de phan biet khi hai dai ly cung ma.
            var dl = dealerCode?.Trim().ToUpperInvariant();
            var row = await db.ServiceInsurances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsNo == no && (dl == null || x.DealerCode == dl));
            if (row is null) return Results.NotFound(new { error = "Ser_Insurance_NotExist", insNo = no });
            var newNo = (dto.InsNo ?? no).Trim();
            if (!string.Equals(newNo, no, StringComparison.OrdinalIgnoreCase))
            {
                var dup = await db.ServiceInsurances.AnyAsync(x => x.OrgId == t.OrgId && x.Id != row.Id && x.InsNo == newNo && x.DealerCode == row.DealerCode);
                if (dup) return Results.Conflict(new { error = "Ser_Insurance_Exist", insNo = newNo });
                row.InsNo = newNo;
            }
            if (!string.IsNullOrWhiteSpace(dto.InsVieName)) row.InsVieName = dto.InsVieName!;
            if (dto.InsEngName != null) row.InsEngName = dto.InsEngName;
            if (!string.IsNullOrWhiteSpace(dto.Address)) row.Address = dto.Address!;
            if (dto.Email != null) row.Email = dto.Email;
            if (dto.Telephone != null) row.Telephone = dto.Telephone;
            if (dto.Taxcode != null) row.Taxcode = dto.Taxcode;
            // #1007 SUA BUG THAT: nguon SerInsuranceUpdate ghi CA Fax/Website/Description VO DIEU KIEN
            // (Service.cs:8371-8473) — ca ba cot da co tren entity ServiceInsurance va duoc POST /api/insurances
            // ghi khi TAO MOI, nhung PUT (sua) chua tung doc chung — cung ho bug #1005/#1006.
            if (dto.Fax != null) row.Fax = dto.Fax;
            if (dto.Website != null) row.Website = dto.Website;
            if (dto.Description != null) row.Description = dto.Description;
            if (!string.IsNullOrWhiteSpace(dto.Status)) row.Status = dto.Status!;
            // #1078: SerInsuranceUpdate (Service.cs:9146) chi ghi LogLUDateTime/LogLUBy khi SUA (KHONG dong CreatedDate/CreatedBy nhu #1077).
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.InsNo, row.InsVieName, row.Address, row.Status, row.Fax, row.Website, row.Description, row.DealerCode,
                sourceGuardScopesAreConsistent = "AM TINH (doi chung voi #818): checkCreateExistSerIns va checkExistSerIns deu tra GetTableContents(..., InsNo, =, ..., DealerCode, =, ..., IsActive, =, 1) — CUNG IsActive = 1 cung; chi khac CHIEU kiem (Exist khi tim thay vs NotExist khi khong tim thay) => dung khuon cap create/update (#404), KHONG lap lai loi lech pham vi cua SerSupplier* (#818)",
            });
        }).RequireAuthorization();


        app.MapDelete("/api/insurances/{insNo}", async (string insNo, AppDbContext db, ITenantContext t,
            bool? confirmCascade) =>
        {
            var no = (insNo ?? "").Trim();
            var row = await db.ServiceInsurances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsNo == no);
            if (row is null)
            {
                // Nguon KHONG kiem ton tai: delete khop 0 dong => IM LANG THANH CONG.
                return Results.NotFound(new { error = "Ser_Insurance_NotExist", insNo = no,
                    sourceWouldSilentlySucceed = true });
            }
            var cusCount = await db.ServiceInsuranceCustomers.CountAsync(x => x.OrgId == t.OrgId && x.ServiceInsuranceId == row.Id);
            if (cusCount > 0 && confirmCascade != true)
            {
                return Results.Conflict(new
                {
                    error = "xoa hang bao hiem se xoa luon danh sach khach hang da mua",
                    insNo = no, customerRowsToDelete = cusCount,
                    hint = "goi lai voi confirmCascade=true neu that su muon xoa",
                    sourceCascadesSilently = true,
                });
            }
            var cus = await db.ServiceInsuranceCustomers.Where(x => x.OrgId == t.OrgId && x.ServiceInsuranceId == row.Id).ToListAsync();
            db.ServiceInsuranceCustomers.RemoveRange(cus);
            db.ServiceInsurances.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                insNo = no, deletedCustomerRows = cus.Count,
                sourceDeleteHasNoGuardAtAll = "AP #403 — trich TRON danh sach region cua SerInsuranceDelete: #region // temp, #region // Init:, #region // Save data — KHONG co #region Check; CMyException.Raise = 0, this.Check* = 0, my*_Check* = 0 => KHONG guard that",
                sourceDeletesCascadeManually = "than ham la HAI cau delete lien nhau: delete from Ser_InsuranceCustomer where InsNo = @InsNo and DealerCode = @DealerCode; roi delete from Ser_Insurance ... — chay tren BA CSDL (_dbMain.ExecQuery, _dbWH.ExecQuery, _dbDealer.ExecQuery) => xoa mot hang bao hiem la xoa luon TOAN BO danh sach khach hang da mua, khong dem khong canh bao",
                sourceDeleteSkipsExistenceCheck = "Update CO checkExistSerIns nhung Delete KHONG => xoa ma khong co that thi delete khop 0 dong va IM LANG THANH CONG",
                sourceDeleteSkipsDebtCheck = "#790 da doc SerInsuranceDebitDetailGet — CO cong no bao hiem (Ser_CusDebit + Ser_Payment voi PaymentType = 2) => xoa hang de lai dong cong no MO COI",
                comparedToEngineerDelete = "cung khuon SerEngineerDelete (#819, cung khong kiem rang buoc) nhung NANG HON: o day thieu CA guard ton tai LAN guard rang buoc, VA co cascade",
                execQueryRunsDelete = "AM TINH: ExecQuery chay cau delete — lai dung #742 (ExecQuery KHONG read-only)",
                twoMachinesVerified = "md5 chuan hoa SerInsuranceDelete tren may 150 = 30a4282d KHOP laptop (Service.cs 19588 dong ca hai may, do o #819)",
            });
        }).RequireAuthorization();

        app.MapPut("/api/stockouts/{stockOutId}/edit", async (long stockOutId, StockOutEditDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var so = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == stockOutId);
            if (so == null) return Results.NotFound(new { error = "khong tim thay phieu xuat" });
            var cur = (so.Status ?? "").Trim();
            var next = (dto.Status ?? "").Trim();
            var statusChanged = next.Length > 0 && next != cur;
            if (statusChanged)
            {
                // Nguon o nhanh nay KHONG goi UpdateStockOutStatus nen KHONG co guard — Mini them, theo may trang thai #816.
                var ok = (cur == "1" && next == "2") || (cur == "2" && (next == "3" || next == "1"));
                if (!ok)
                {
                    return Results.BadRequest(new { error = "buoc chuyen trang thai khong hop le", currentStatus = cur,
                        newStatus = next, allowed = "1->2, 2->3, 2->1",
                        sourceHasNoGuardOnThisPath = true });
                }
            }
            if (dto.Description != null) so.Description = dto.Description;
            if (dto.TruckNo != null) so.TruckNo = dto.TruckNo;
            if (dto.DriverName != null) so.DriverName = dto.DriverName;
            if (statusChanged) so.Status = next;            // <- dong ma NGUON quen dua vao alColumnEffective
            // #1195 SUA BUG THAT: nguon UpdateStockOut (BizCarSv.Inventory.StockOut.cs:1653+103-105) ghi ca
            // LogLUDateTime lan LogLUBy — port cu chi co LogLUDateTime.
            so.LogLUDateTime = DateTime.Now; so.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                stockOutId, oldStatus = cur, status = so.Status, statusChanged,
                so.Description, so.TruckNo, so.DriverName,
                sourceDropsStatusFromEffectiveColumns = "NGUON UpdateStockOut (Inventory.StockOut.cs:2183-2364): dt_Inv_StockOut.Rows[0][Status] = strStatus NHUNG KHONG co alColumnEffective.Add(Status); roi _dbMain.SaveData + _dbWH.SaveData voi alColumnEffective.ToArray() => trang thai nguoi dung chon KHONG DUOC LUU",
                onlyThisCallerIsAffected = "trong 8 caller cua UpdateStockOut, DUY NHAT SerStockOutUpdate (LIVE, WS goi 1) khong goi kem UpdateStockOutStatus — bay caller kia co goi nen Status van duoc ghi (#822 tang loc ②)",
                theFunctionDoingItRight = "UpdateStockOutStatus cung file viet Rows[0][Status] = strStatus; alColumnEffective.Add(Status) => chung minh day la THIEU SOT",
                miniAddsGuardSourceLacks = "nguon o nhanh nay khong di qua UpdateStockOutStatus nen KHONG co guard may trang thai; Mini them guard 1->2, 2->3, 2->1 theo #816 va noi ro",
            });
        }).RequireAuthorization();


        app.MapPost("/api/stockins/{oldStockInId}/finish-adjustment", async (long oldStockInId,
            StockInAdjustFinishDto dto, AppDbContext db, ITenantContext t) =>
        {
            var oldSi = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == oldStockInId);
            if (oldSi == null) return Results.NotFound(new { error = "khong tim thay phieu nhap cu", oldStockInId });
            var newNo = (dto.NewStockInNo ?? "").Trim();
            var newSi = newNo.Length > 0
                ? await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockInNo == newNo)
                : null;
            if (newNo.Length > 0 && newSi == null)
            {
                return Results.NotFound(new { error = "khong tim thay phieu nhap moi", newStockInNo = newNo });
            }
            var oldStatusBefore = oldSi.Status;
            // <- BON dong duoi day NGUON co ghi; dong Status thi KHONG (thieu .Add("Status"))
            oldSi.AdjustmentBy = dto.AdjustmentBy;
            oldSi.AdjustmentDate = dto.AdjustmentDate ?? DateTime.Now;
            oldSi.AdjustmentNote = dto.AdjustmentNote;
            oldSi.OldStockInID = dto.OldStockInNo;
            oldSi.Status = "4";                    // Adjustment — dong ma NGUON KHONG ghi duoc
            oldSi.IsAdjustment = "1";
            if (newSi != null) newSi.Status = "3"; // Finished — nguon dat qua UpdateStockInStatus(strStockInNo, Finished)
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                oldStockInId, oldStatusBefore, oldStatusAfter = oldSi.Status,
                newStockInNo = newSi?.StockInNo, newStatus = newSi?.Status,
                statusConstants = new { Pending = "1", Executing = "2", Finished = "3", Adjustment = "4", Reject = "5" },
                sourceNeverMarksOldStockInAsAdjustment = "NGUON SerStockInStatusUpdateToFinishedAdjustment (Inventory.StockIn.cs:6857-7092 md5 2a39949a, LIVE WS:15108): dt_Inv_StockInOld.Rows[0][Status] = Adjustment KHONG co .Add(Status) trong khi BON dong duoi (AdjustmentBy/AdjustmentDate/AdjustmentNote/OldStockInID) deu co => phieu nhap CU van o Finished (3)",
                helperDoesNotRescueIt = "UpdateStockInStatus goi o duoi nhan strStockInNo (phieu MOI) voi TConst.Ser_Inv_StockIn.Finished — KHONG phai phieu cu",
                impactIfUnpatched = "(1) phieu cu co the bi dieu chinh LAI nhieu lan; (2) moi bao cao loc Status = 3 tinh CA phieu cu lan phieu moi => NHAN DOI so lieu nhap kho",
                rejectConstantCommentIsWrong = "Const.Main.cs:203-210: Reject = 5 mang chu thich // Ket thuc — trung chu thich cua Finished = 3 (da ghi o #817)",
            });
        }).RequireAuthorization();

        app.MapGet("/api/_meta/effective-column-mismatch-sweep", () => Results.Ok(new
        {
            trigger = "#813 (IsActive khong duoc dua vao alEffectiveColumn) va #821 (dua NHAM ten cot) — hai lan trong cung file SendMail.cs",
            method = "voi moi ham, dung hai tap: cot duoc gan (Rows[0][X] = ...) va cot trong alEffectiveColumn.Add(Y) / alColumnEffective.Add(Y), roi so hai tap",
            functionsWithMismatch = 82,
            afterDroppingAssignedZero = 50,
            filtersApplied = new[]
            {
                "① cot chi gan khi TAO MOI (CreatedBy, CreatedDate, <Bang>ID la khoa) — cac ham *_Import, *_Create: SaveData ban insert KHONG can danh sach cot => khong phai loi",
                "② cot duoc ghi boi MOT HAM KHAC goi kem: UpdateStockOut gan Status ma khong Add, nhung 7/8 caller deu goi kem UpdateStockOutStatus — ham do CO Add(Status) => dung o phep quet thi da bao oan ca 8 nhanh",
                "③ nhanh CHET: UpdateStockOut_New20240115 chi duoc goi tu SerStockOutUpdate_New20240115 — WS goi 0",
            },
            liveCasesRemaining = 2,
            plusKnownCases = new[] { "#813 Email_TempEmail_Update — IsActive", "#821 Ser_Email_Attachment_Delete — Attachment/AppStatus" },
            case1 = new
            {
                fn = "SerStockInStatusUpdateToFinishedAdjustment",
                at = "Inventory.StockIn.cs:6857-7092", md5 = "2a39949a", live = "WS:15108",
                detail = "dt_Inv_StockInOld.Rows[0][Status] = TConst.Ser_Inv_StockIn.Adjustment KHONG co .Add(Status), trong khi BON dong duoi (AdjustmentBy/AdjustmentDate/AdjustmentNote/OldStockInID) deu co",
                notRescuedByHelper = "UpdateStockInStatus goi o duoi nhan strStockInNo (phieu MOI) voi TConst.Ser_Inv_StockIn.Finished, KHONG phai phieu cu",
                impact = "phieu nhap CU khong bao gio duoc danh dau Adjustment (4) => van o Finished (3) => (1) co the bi dieu chinh LAI nhieu lan; (2) moi bao cao loc Status = 3 se tinh CA phieu cu lan phieu moi => NHAN DOI so lieu nhap kho",
            },
            case2 = new
            {
                fn = "UpdateStockOut (qua duong SerStockOutUpdate)",
                at = "Inventory.StockOut.cs:2183-2364",
                detail = "Rows[0][Status] = strStatus KHONG co Add(Status); roi _dbMain.SaveData + _dbWH.SaveData voi alColumnEffective.ToArray()",
                onlyOneCallerAffected = "trong 8 caller, DUY NHAT SerStockOutUpdate (LIVE, WS goi 1) khong goi kem UpdateStockOutStatus — ma no CO truyen strStatus xuong",
                impact = "sua phieu xuat kho thi TRANG THAI nguoi dung chon KHONG DUOC LUU",
            },
            theFunctionDoingItRight = "UpdateStockOutStatus — cung file — viet dt_Inv_StockOut.Rows[0][Status] = strStatus; alColumnEffective.Add(Status); => chung minh hai ca tren la THIEU SOT, khong phai quy uoc nha",
            measurementLesson = "khuon nay can BA tang loc (cot-tao-moi / helper-ghi-kem / nhanh-chet). Dung o phep quet tho se bao 50; loc du con 2",
        })).RequireAuthorization();

        app.MapDelete("/api/emailbatches/{batchNo}/attachment", async (string batchNo, AppDbContext db, ITenantContext t) =>
        {
            var no = (batchNo ?? "").Trim();
            var rows = await db.EmailBatches.Where(x => x.OrgId == t.OrgId && x.BatchNo == no).ToListAsync();
            if (rows.Count == 0)
            {
                return Results.NotFound(new { error = "khong tim thay dot gui mail", batchNo = no,
                    sourceWouldThrowIndexOutOfRange = true });
            }
            if (rows.Count > 1)
            {
                return Results.Conflict(new { error = "BatchNo khop nhieu hon mot dot", matchCount = rows.Count });
            }
            var batch = rows[0];
            var had = batch.AttachmentName;
            batch.AttachmentName = null;                       // nguon gan Attachment = DBNull.Value
            // Nguon chi dong den cot Attachment cua header; cac dong file dinh kem rieng thi Mini danh dau luon.
            var files = await db.EmailBatchFileAttaches.Where(x => x.OrgId == t.OrgId && x.BatchNo == no).AsNoTracking().ToListAsync();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                batchNo = no, clearedAttachmentName = had, attachedFileRowCount = files.Count,
                sourceSelectsOnlyOneColumnWithoutKey = "NGUON: GetTableContents(_dbMain, Email_BatchSendEmail, \"Attachment\", \"\", BatchId, =, strBatchSendEmailId) — strColumnList chi la Attachment nen DataTable tra ve CHI MOT COT, KHONG co khoa BatchId => SaveData khong co gi de dinh danh dong can cap nhat",
                sourceAddsWrongColumnToEffectiveList = "NGUON: Rows[0][\"Attachment\"] = DBNull.Value; alEffectiveColumn.Add(\"AppStatus\") — gan cot Attachment nhung dua vao danh sach cot duoc ghi la AppStatus, va cot do THAM CHI KHONG CO trong DataTable => ham xoa tep dinh kem gan nhu chac chan KHONG XOA DUOC GI: hoac nem loi, hoac SaveData im lang khong lam gi. Ca hai truong hop tep dinh kem VAN CON",
                sourceUsesFirstRowWithoutGuard = "Rows[0] dung ngay sau GetTableContents, khong kiem Rows.Count => BatchId khong ton tai se nem IndexOutOfRangeException tho (site nam trong 44 ca tran trui cua #814)",
                sameFamilyAs813ButWorse = "CUNG HO #813 (Email_TempEmail_Update quen dua IsActive vao alEffectiveColumn) NHUNG NANG HON: o day CO dua vao — chi la DUA NHAM TEN COT. Lan thu HAI trong CUNG MOT FILE SendMail.cs ma alEffectiveColumn lech khoi cot thuc su duoc gan",
                section12CannotCatchThis = "cot co trong bang, co trong entity, co trong DTO — chi DANH SACH COT DUOC GHI la sai => §12 khong bat duoc",
                liveFilterOfSendMailSites = "SendMail.cs dung dau danh sach 44 site Rows[0] tran trui (#814) voi 10 site; loc LIVE: 8/9 thuoc ham DANG LIVE (Email_SendEmail_Update, EmailSendEmailUpdateStatus, Email_ConfigSendAuto_Update, Email_ConfigSendAuto_Cancel, Email_Config_Update, Email_TempEmail_Cancel, Email_SendEmailAutoTemp_Update, Ser_Email_Attachment_Delete), chi ProcessSaveSendEmail la helper noi bo => KHAC HAN #820, o nay KHONG nam trong nhanh chet",
                sourceWritesMainOnly = "ham chi ghi _dbMain (M--), nam trong nhom 67 ham M-- da dem o #820. KHONG ket luan la thieu: Email_BatchSendEmail la bang cau hinh gui mail, co the chi song o Main",
                twoMachinesVerified = "md5 chuan hoa tren may 150 = 48642cf5 KHOP laptop (SendMail.cs 5631 dong ca hai may, da do o #813)",
            });
        }).RequireAuthorization();

        app.MapGet("/api/_meta/missing-dealer-write-sweep", () => Results.Ok(new
        {
            trigger = "#819: SerEngineerUpdate va SerEngineerDelete bo han nhanh _dbDealer trong khi Create/Create01/Update01 deu co",
            scope = "TERP.BizCarSv/*.cs",
            functionsWithSaveData = 367,
            handleCombinations = new { MWD = 203, MW_ = 91, M__ = 67, M_D = 2, _W_ = 2, _WD = 1, __D = 1 },
            mwIsNotItselfABug = "MW- (91 ham) TU NO khong phai loi: rat nhieu bang chi song o Main+WH. Phai so THEO BANG: bang nao co CA ham ghi _dbDealer LAN ham khong ghi",
            tablesWithBothShapes = new[] { "Ser_RO 23/20", "Ser_Customer 27/4", "Ser_Car 22/3", "Ser_ROWarrantyReport 15/4", "Ser_Engineer 3/1", "Ser_Mst_Part 5/1", "Ser_Part_OrderDetail 4/1" },
            candidatesFromThreeSkewedTables = new[] { "ProcessSaveCar01", "ProcessUpdateCar", "HTCMobileTVO_Ser_App_Create",
                "SerCustomerCarSalesCreate", "Ser_Customer_Update01", "CarSv_Ser_CustomerCar_Create", "SerEngineerUpdate" },
            liveFilterResult = new[]
            {
                "SerEngineerUpdate: WS goi 1 => LIVE (dung ca #819)",
                "HTCMobileTVO_Ser_App_Create: WS goi 0, noi bo 1 (chi khai bao) => CHET — ca hai WS goi …_Create_New20210423",
                "SerCustomerCarSalesCreate / Ser_Customer_Update01 / CarSv_Ser_CustomerCar_Create: CHET (y het)",
                "ProcessSaveCar01: chi duoc goi tu SerCustomerCarSalesCreate (chet) => nam trong nhanh chet",
                "ProcessUpdateCar: chi duoc goi tu Ser_Customer_Update01 (chet) => nam trong nhanh chet",
            },
            liveCasesRemaining = 1,
            conclusion = "khuon nay chi con DUNG MOT ca LIVE — SerEngineerUpdate (cong SerEngineerDelete, ma phep quet KHONG bat duoc vi no xoa bang ExecQuery chu khong SaveData) => #819 la CA BIET, khong phai benh cua tang => cang dang va dut diem va KHONG suy rong",
            selfValidating = "phep quet doc lap tim ra dung Ser_Engineer 3-co/1-khong va dung ten SerEngineerUpdate — ca da biet tu #819",
            measurementLesson = "thieu nhanh ghi PHAI loc LIVE/CHET truoc khi bao. Neu dung o buoc 2 thi da bao 8 loi trong khi that su chi co 1 — bay cai kia nam trong khoi ham chet da do o #795/#800",
        })).RequireAuthorization();

        app.MapPut("/api/engineers/{engineerNo}", async (string engineerNo, EngineerUpdateDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var no = (engineerNo ?? "").Trim();
            var row = await db.ServiceEngineers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.EngineerNo == no);
            if (row is null) return Results.NotFound(new { error = "CheckExistEngineer: khong tim thay ky thuat vien", engineerNo = no });
            // CheckEngineerFieldEmpty — nguon CO kiem o CA Create lan Update (khac #818).
            var newName = dto.EngineerName ?? row.EngineerName;
            if (string.IsNullOrWhiteSpace(newName))
            {
                return Results.BadRequest(new { error = "CheckEngineerFieldEmpty: ten ky thuat vien bat buoc" });
            }
            // CheckExistEngineerNoModify — loai chinh no ra.
            var newNo = (dto.EngineerNo ?? no).Trim();
            if (!string.Equals(newNo, no, StringComparison.OrdinalIgnoreCase))
            {
                var dup = await db.ServiceEngineers.AnyAsync(x => x.OrgId == t.OrgId && x.Id != row.Id && x.EngineerNo == newNo);
                if (dup) return Results.Conflict(new { error = "CheckExistEngineerNoModify: trung ma ky thuat vien", engineerNo = newNo });
                row.EngineerNo = newNo;
            }
            row.EngineerName = newName;
            // #1006 SUA BUG THAT: nguon SerEngineerUpdate ghi CA strGroupRID lan strDealerCode vao CHINH HAI COT
            // do (Ser_Engineer.GroupRID/DealerCode) — entity ServiceEngineer.DealerCode DA CO tu #338, ghi chu cu
            // "entity Mini khong co DealerCode — giu o Note" la STALE, va GroupRID chua tung duoc doc o day.
            if (dto.DealerCode != null) row.DealerCode = dto.DealerCode.Trim().ToUpperInvariant();
            if (dto.GroupRCode != null) row.GroupRID = string.IsNullOrWhiteSpace(dto.GroupRCode) ? null : await db.GroupRepairs.Where(g => g.OrgId == t.OrgId && g.GroupRNo == dto.GroupRCode.Trim().ToUpper()).Select(g => (long?)g.Id).FirstOrDefaultAsync();   // merge #421
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.IsActive = dto.FlagActive!;
            // #1132: nguồn `SerEngineerUpdate01` ghi `LogLUDateTime`/`LogLUBy` = strPartnerUserCode qua
            // `alColumnEffective` MỖI LẦN sửa (kể cả chỉ đổi `IsActive`) — cột đã có sẵn từ #1048 (theo POST tạo)
            // nhưng route PUT riêng này (sửa) chưa từng wire.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.EngineerNo, row.EngineerName, row.GroupRID, row.DealerCode, row.IsActive,
                sourceUpdateSkipsDealerDatabase = "GAP THAT: dem SaveData theo handle — Create/Create01/Update01 deu ghi _dbMain + _dbWH + _dbDealer (3), rieng Update chi ghi _dbMain + _dbWH (2) va KHONG co bNeedTransaction_Dealer, KHONG co _dbDealer.SaveData (_dbDealer chi xuat hien lam THAM SO cho guard) => sua ky thuat vien qua bo khong-01 thi CSDL DAI LY KHONG DOI",
                sourceDeleteSkipsDealerDatabase = "cau delete from Ser_Engineer where EngineerID = @EngineerID chay qua _dbMain.ExecQuery va _dbWH.ExecQuery — KHONG co nhanh _dbDealer => KTV DA XOA VAN CON o dai ly, van chon duoc khi giao viec",
                notTheWsMainPattern = "KHONG phai khuon bNeedTransaction_Dealer = false o WS Main (#748): o do co TON TAI va dong SaveData CO MAT, chi khong chay. O Update/Delete thi dong do KHONG DUOC VIET RA. Bang chung la thieu sot: Create CUNG BO va Update01 deu co",
                createUpdatePairIsCorrectHere = "AM TINH — NGUOC VOI #818: ca bon ham Create/Update/Create01/Update01 deu goi CheckEngineerFieldEmpty; nhanh sua con THEM CheckExistEngineer + CheckExistEngineerNoModify => doi xung dung (#404). Trai han SerSupplierUpdate o #818 (bo han checkSupplierFieldEmpty) => KHONG phai ca tang deu lech",
                deleteHasNoReferentialGuard = "SerEngineerDelete guard duy nhat la CheckExistEngineer (ton tai). So voi SerSupplierDelete (#818) CO Ser_Inv_StockIn_Exist_NotDelete_Supplier => hai man master hai muc bao ve khac nhau: KTV dang gan lenh sua chua / phieu giao viec van xoa duoc, de lai khoa mo coi",
                deleteRunsThroughExecQuery = "AM TINH: cau delete chay bang ExecQuery chu khong phai ExecNonQuery — dung bai hoc #742 (ExecQuery KHONG read-only)",
                twoParallelSets = "hai bo song song cung LIVE: Create/Update/Get va Create01/Update01/Get01, cong SerEngineerGet_New20190625 (ZTemp.cs:28186, 2 loi goi)",
                twoMachinesVerified = "Service.cs 19588 dong tren CA HAI may; md5 chuan hoa SerEngineerUpdate tren 150 = 408853bf KHOP laptop",
            });
        }).RequireAuthorization();

        app.MapPut("/api/sersuppliers/{supplierCode}", async (string supplierCode, SerSupplierDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var code = (supplierCode ?? "").Trim();
            var row = await db.SerMstSuppliers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SupplierCode == code);
            if (row is null) return Results.NotFound(new { error = "Không tìm thấy nhà cung cấp.", code = "ErrCarSv.Ser_Mst_Supplier_NotFound", supplierCode = code });
            // GAP 2 — nguon chi kiem o CREATE, Mini kiem ca o UPDATE.
            var newName = dto.SupplierName ?? row.SupplierName;
            var newAddr = dto.Address ?? row.Address;
            if (string.IsNullOrWhiteSpace(newName))
                return Results.BadRequest(new { error = "Chưa nhập tên nhà cung cấp.", code = "ErrCarSv.Ser_Mst_Supplier_NameEmpty" });
            if (string.IsNullOrWhiteSpace(newAddr))
                return Results.BadRequest(new { error = "Chưa nhập địa chỉ.", code = "ErrCarSv.Ser_Mst_Supplier_AddressEmpty" });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "Trạng thái hoạt động không hợp lệ.", code = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch" });

            // GAP 1 — kiem trung ma KHONG phan biet IsActive (nguon: Create theo strIsActive, Update cung '1').
            // #911: khoa trung PHAI ke ca DealerCode (nguon: checkExistSupplierCodeModify loc ca DealerCode).
            var newCode = (dto.SupplierCode ?? code).Trim();
            var newDealerCode = dto.DealerCode ?? row.DealerCode;
            if (!string.Equals(newCode, code, StringComparison.OrdinalIgnoreCase) || newDealerCode != row.DealerCode)
            {
                var dup = await db.SerMstSuppliers.AnyAsync(x => x.OrgId == t.OrgId && x.Id != row.Id
                    && x.SupplierCode == newCode && x.DealerCode == newDealerCode);
                if (dup) return Results.Conflict(new { error = "Mã nhà cung cấp đã tồn tại.", code = "ErrCarSv.Ser_Mst_Supplier_Exist", supplierCode = newCode, dealerCode = newDealerCode });
                row.SupplierCode = newCode; row.DealerCode = newDealerCode;
            }
            row.SupplierName = newName; row.Address = newAddr;
            if (dto.Phone != null) row.Phone = dto.Phone;
            if (dto.Fax != null) row.Fax = dto.Fax;
            // #1031: nguồn `SerSupplierUpdate` (Inventory.Master.cs:451) cũng gán thẳng hai cột này, cùng khuôn Create.
            if (dto.ContactName != null) row.ContactName = dto.ContactName;
            if (dto.ContactPhone != null) row.ContactPhone = dto.ContactPhone;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            // #1073: SerSupplierUpdate ghi lại LogLUDateTime/LogLUBy.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.SupplierCode, row.SupplierName, row.Address, row.Phone, row.Fax, row.DealerCode, row.FlagActive,
                row.ContactName, row.ContactPhone, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt,
                sourceDuplicateGuardScopeDiffers = "GAP 1 (#404): checkExistSupplierCode (TAO) loc IsActive = strIsActive — gia tri cua chinh ban ghi sap tao; checkExistSupplierCodeModify (SUA) loc IsActive = 1 CUNG. => tao NCC moi voi IsActive = 0 thi guard CHI tim trong nhom da vo hieu hoa => TRUNG MA voi mot NCC DANG HOAT DONG van tao duoc; chieu nguoc lai cung vay => Ser_MST_Supplier co the co NHIEU dong cung SupplierCode + DealerCode khac nhau IsActive",
                sourceUpdateSkipsFieldEmptyCheck = "GAP 2: Create goi checkSupplierFieldEmpty(..., strSupplierName, strAddress, strIsActive) nhung Update KHONG goi => SUA mot NCC co the XOA TRANG ten va dia chi trong khi TAO MOI thi bat buoc phai nhap",
                sourceModifyGuardExcludesItself = "AM TINH: checkExistSupplierCodeModify co SupplierID <> strSupplierID => loai chinh no ra, dung khuon da thay o #807",
                raiseZeroDoesNotMeanNoGuard = "AM TINH (#403): Create va Update deu co Raise=0 nhung guard nam trong helper — Create: checkExistSupplierCode + checkSupplierFieldEmpty; Update: checkExistSupplier + checkExistSupplierCodeModify; Delete: Ser_Inv_StockIn_Exist_NotDelete_Supplier (khong xoa duoc NCC da co phieu nhap)",
                sourceWritesThreeDatabases = "_dbMain.SaveData(Ser_MST_Supplier) + _dbWH.SaveData + if (bNeedTransaction_Dealer) _dbDealer.SaveData => ba lan ghi doc lap (khuon #812); nhanh _dbDealer co gac co nen DUNG theo #748",
                columnNameMapping = "nguon dung cot IsActive, Mini dung FlagActive tren entity SerMstSupplier — nho anh xa nay khi doi chieu du lieu that",
                twoMachinesVerified = "Inventory.Master.cs 2104 dong tren CA HAI may; md5 chuan hoa SerSupplierUpdate tren 150 = 2480a044 KHOP laptop",
            });
        }).RequireAuthorization();


        app.MapPost("/api/sersuppliers/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var row = await db.SerMstSuppliers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "Không tìm thấy nhà cung cấp.", code = "ErrCarSv.Ser_Mst_Supplier_NotFound", id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive, row.UpdatedAt, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/sersuppliers/{supplierCode}/toggle", async (string supplierCode, string? dealerCode, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var code = (supplierCode ?? "").Trim().ToUpperInvariant();
            var q = db.SerMstSuppliers.Where(x => x.OrgId == t.OrgId && x.SupplierCode.ToUpper() == code);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode.Trim());
            var row = await q.FirstOrDefaultAsync();
            if (row is null) return Results.NotFound(new { error = "Không tìm thấy nhà cung cấp.", code = "ErrCarSv.Ser_Mst_Supplier_NotFound", supplierCode = code, dealerCode });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.SupplierCode, row.FlagActive, row.UpdatedAt, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        // ===== #5856 XOÁ NHÀ CUNG CẤP — `FrmMstSupplierModify.btnDelete_Click` (2021.1.TCMotor/DMSCarSv) =====
        app.MapDelete("/api/sersuppliers/{supplierCode}", async (string supplierCode, string? dealerCode, AppDbContext db, ITenantContext t) =>
        {
            var code = (supplierCode ?? "").Trim().ToUpperInvariant();
            var q = db.SerMstSuppliers.Where(x => x.OrgId == t.OrgId && x.SupplierCode.ToUpper() == code);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode);
            var row = await q.FirstOrDefaultAsync();
            if (row is null) return Results.NotFound(new { error = "Không tìm thấy nhà cung cấp.", code = "ErrCarSv.Ser_Mst_Supplier_NotFound", supplierCode = code, dealerCode });

            var hasStockIn = await db.ServiceStockIns.AnyAsync(x => x.OrgId == t.OrgId
                && x.SupplierCode == row.SupplierCode && x.DealerCode == row.DealerCode);
            if (hasStockIn)
                return Results.BadRequest(new { error = "Nhà cung cấp đã có phiếu nhập kho, không thể xóa.", code = "ErrCarSv.Ser_Inv_StockIn_Exist_NotDelete_Supplier", supplierCode = row.SupplierCode, dealerCode = row.DealerCode });

            db.SerMstSuppliers.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = row.SupplierCode, row.DealerCode });
        }).RequireAuthorization();


        // ===== 🔴🔴 #620 BẢNG KÊ THANH TOÁN LỆNH SỬA CHỮA `SerROInvoiceBill_WH` (`BizCarSv.WH.cs:726`) =====
        // 3B: laptop `V20.2023.Release.V2:726` md5 `10d1b0d5` **KHỚP** máy 150 `V20.2023.Release:726` `10d1b0d5`.
        // TRACE WS: cổng **kho** `WSCarSv.asmx…:44993` gọi `_biz.SerROInvoiceBill_**WH**` (không hậu tố ngày);
        //   cổng **đại lý** `:18573` gọi `_biz.SerROInvoiceBill_**New20180624**` ⇒ **lại hai cổng, hai hàm khác nhau**
        //   (họ #604/#611/#613/#614) — không phải cặp `_WH`/không-`_WH` của cùng một bản.
        // Kết quả **5 bảng**: Sys_User · Ser_RO · Ser_Customer (+Tỉnh/Huyện) · và bảng tiền cuối.
        //
        // 🔴🔴 **`full outer join` RỒI LẤY KHOÁ TỪ **MỘT** VẾ — MẤT KHOÁ LỆNH**:
        //     `select **rop.ROID**, (isnull(rpAmount,0)+isnull(rsAmount,0)) Amount into #tmpAmount`
        //     `from #tbl_rop rop **full outer join** #tbl_rsp rsp on rop.ROID = rsp.ROID`
        //   ⇒ Lệnh sửa chữa **chỉ có công dịch vụ, không có phụ tùng** thì vế `rop` **không tồn tại** ⇒ `rop.ROID`
        //     là **NULL**, dù `Amount` vẫn cộng đúng phần dịch vụ. Dòng tiền đó **mất khoá**, và bước sau
        //     `right join #tmpAmount am on am.ROID = debit.ROID` **không bao giờ khớp** ⇒ bảng kê trả về một dòng
        //     **ROID rỗng**, không gắn được vào lệnh nào. ⇒ Đúng phải là `isnull(rop.ROID, rsp.ROID)`.
        //   ⚠️ Chính vì tác giả *có ý thức* dùng `full outer join` (để không mất lệnh thiếu một vế) mà lỗi càng khó
        //     thấy: cấu trúc join đúng, **phép chọn cột thì sai** — đúng cảnh báo #414 "khác biệt nằm ở DANH SÁCH CỘT".
        // 🔴🔴 **`case` TÍNH TIỀN KHÔNG CÓ `else`, VÀ `VAT` KHÔNG ĐƯỢC BỌC `isnull`**:
        //     `case when rp.VAT = 0 then sum(…) when rp.VAT != 0 then sum(…*(1+rp.VAT/100)) end`
        //   Quantity/Factor/Price **đều** được `isnull(...,0)` nhưng `rp.VAT` thì **không**. VAT **NULL** ⇒ cả hai vế
        //   so sánh là UNKNOWN ⇒ `case` trả **NULL** ⇒ nhóm VAT đó cho `rpAmount = NULL` ⇒ bước ngoài `sum(rpAmount)`
        //   **bỏ qua NULL** ⇒ **toàn bộ dòng phụ tùng có VAT rỗng biến mất khỏi tổng tiền**, không lỗi, không cảnh báo.
        //   Y hệt cho khối dịch vụ (`rs.VAT`).
        // 🔴 **CHIA CHO HẰNG NGUYÊN `100`** — quét đếm toàn tầng biz: **156/156** site viết `VAT/100` (16 `VAT / 100`,
        //   4 `VAT /100`, 136 `VAT/100`) và **không có site nào** viết `/100.0` hay `convert(...)`. ⇒ Nếu cột `VAT`
        //   là kiểu **nguyên** thì `10/100 = 0` ⇒ `*(1+0)` ⇒ **VAT bị bỏ sạch trên toàn hệ cùng lúc**. Không truy được
        //   kiểu cột từ source ⇒ **ghi rủi ro có điều kiện**, không kết luận; nhưng nếu đúng thì đây là lỗi **hệ thống**,
        //   không phải lỗi một hàm. Port dùng `decimal` nên miễn nhiễm.
        // 🔴 **TIỀN DỊCH VỤ KHÔNG NHÂN SỐ LƯỢNG**: phụ tùng `Quantity*Factor*Price` nhưng dịch vụ chỉ `Factor*Price`
        //   ⇒ hai công thức **bất đối xứng** trong cùng một bảng kê.
        // 🔴🔴 **`#tbl_debit` GOM CÔNG NỢ CỦA *TOÀN BỘ* BẢNG, KHÔNG LỌC THEO LỆNH ĐANG XEM**:
        //     `select cdb.ROID, sum(isnull(cdb.DebitAmount,0)) … from ser_cusdebit cdb **with(nolock)** group by cdb.ROID`
        //   — không hề nối `#tbl_ser_ro` ⇒ quét và gom **mọi** công nợ trong hệ chỉ để lấy **một** lệnh. Mìn hiệu năng.
        //   ⚠️ Và đây là **câu duy nhất** trong hàm dùng `with(nolock)` giữa một rừng `--//[mylock]` ⇒ **trộn hai chiến**
        //     **lược khoá trong CÙNG một batch** (nối tiếp #574/#618: hệ có cả hai chiều, không suy được quy luật).
        // 🔴 `INNER JOIN #tbl_ser_ro` ở bảng khách hàng ⇒ lệnh **chưa gắn khách** rơi khỏi bảng 3 (#410).
        // ⚪ Âm tính: hai `left join Mst_Province/Mst_District` giữ được khách thiếu mã tỉnh/huyện; `District` nối
        //   bằng **cặp** (ProvinceCode, DistrictCode) — **đúng**, vì mã huyện chỉ duy nhất trong một tỉnh.
        // ⚪ Âm tính: câu `sys_user` ở đây **không** nối `#tbl_ser_ro` (khác #617) ⇒ trả **cả danh mục** người dùng theo
        //   bộ lọc đại lý — đúng ý cho ô chọn người thu tiền, không phải bug.
        // 🔴 `#region //Check` **RỖNG** (trích theo #403) và **ba** `BuildClause` (`t.DealerCode`, `r.ROID`,
        //   `t.UserCode`) đều rơi vào bẫy #410 nếu client gửi giá trị trần.
        // ⚠️ Hàm **chỉ đọc** nhưng `bNeedTransaction_WH = **true**` ⇒ mở transaction trên `_dbWH`, trong khi
        //   `_dbMain.LogUserId` mới là chỗ gán người dùng ⇒ **mở giao dịch một DB, gán log DB khác**.
        app.MapGet("/api/ro-invoice-bill/{roNo}", async (AppDbContext db, ITenantContext t, string? roNo) =>
        {
            var no = (roNo ?? "").Trim().ToUpperInvariant();
            if (no.Length == 0) return Results.BadRequest(new { error = "roNo bat buoc." });
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (ro is null) return Results.NotFound(new { roNo = no });

            var cus = ro.CusID == null ? null
                : await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CusCode == ro.CusID);

            // Nguồn: Quantity*Factor*Price*(1+VAT/100) — VAT KHÔNG bọc isnull ⇒ dòng VAT rỗng bị nuốt.
            var pRows = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id)
                .Select(x => new { x.NeedQty, x.UnitPrice, x.Factor, x.Vat }).ToListAsync();
            var sRows = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id)
                .Select(x => new { x.Price, x.Factor, x.Vat }).ToListAsync();

            var partAmount = pRows.Sum(x => x.NeedQty * x.Factor * x.UnitPrice * (1m + x.Vat / 100m));
            // Nguồn KHÔNG nhân số lượng ở khối dịch vụ — giữ 1:1.
            var serviceAmount = sRows.Sum(x => x.Price * x.Factor * (1m + x.Vat / 100m));
            var totalAmount = partAmount + serviceAmount;

            var debitAmount = await db.CusDebits.Where(d => d.OrgId == t.OrgId && d.RONo == no)
                .SumAsync(d => (decimal?)d.DebitAmount) ?? 0m;

            return Results.Ok(new
            {
                roNo = no, ro.Status, ro.CheckInDate, ro.DealerCode, ro.Creator,
                customer = cus is null ? null : new { cus.CusCode, cus.CusName, cus.Address, cus.Mobile, cus.ProvinceCode, cus.DistrictCode },
                partAmount, serviceAmount, totalAmount,
                debitAmount,
                paymentAmount = totalAmount - debitAmount,
                // ===== #620 =====
                fullOuterJoinLosesKey = "nguon: select rop.ROID … from #tbl_rop rop FULL OUTER JOIN #tbl_rsp rsp on rop.ROID = rsp.ROID => lenh chi co cong dich vu (khong co phu tung) thi rop.ROID la NULL, Amount van cong dung nhung dong tien MAT KHOA; buoc sau right join on am.ROID = debit.ROID khong bao gio khop => bang ke tra ve mot dong ROID rong. Dung phai la isnull(rop.ROID, rsp.ROID)",
                errorIsInColumnListNotJoinShape = "cau truc full outer join la DUNG Y (de khong mat lenh thieu mot ve); sai o PHEP CHON COT — dung canh bao #414",
                caseHasNoElseAndVatNotNullGuarded = "Quantity/Factor/Price deu duoc isnull(...,0) nhung rp.VAT (va rs.VAT) thi KHONG; VAT NULL => ca hai ve so sanh UNKNOWN => case tra NULL => sum(rpAmount) bo qua NULL => TOAN BO dong co VAT rong bien mat khoi tong tien, khong loi khong canh bao",
                vatDividedByIntegerLiteralEverywhere = "quet dem toan tang biz: 156/156 site viet VAT/100 (16 VAT / 100, 4 VAT /100, 136 VAT/100), KHONG site nao viet /100.0 hay convert; neu cot VAT la kieu NGUYEN thi 10/100 = 0 => VAT bi bo sach TREN TOAN HE cung luc — rui ro CO DIEU KIEN, khong ket luan vi khong truy duoc kieu cot tu source; port dung decimal nen mien nhiem",
                serviceFormulaOmitsQuantity = "phu tung Quantity*Factor*Price nhung dich vu chi Factor*Price — hai cong thuc BAT DOI XUNG trong cung mot bang ke; port GIU 1:1",
                debitAggregatesWholeTable = "nguon: from ser_cusdebit cdb with(nolock) group by cdb.ROID — KHONG noi #tbl_ser_ro => gom moi cong no trong he chi de lay MOT lenh (min hieu nang)",
                mixedLockingInOneBatch = "day la cau DUY NHAT dung with(nolock) giua mot rung --//[mylock] trong cung mot batch (noi tiep #574/#618)",
                customerInnerJoinDropsRo = "INNER JOIN #tbl_ser_ro o bang khach hang => lenh chua gan khach roi khoi bang 3",
                districtJoinedByPairIsCorrect = "left join Mst_District theo CAP (ProvinceCode, DistrictCode) — dung, vi ma huyen chi duy nhat trong mot tinh (am tinh)",
                sysUserNotJoinedToRoHere = "khac #617: cau sys_user o day KHONG noi #tbl_ser_ro => tra ca danh muc nguoi dung theo bo loc dai ly — dung y cho o chon nguoi thu tien, khong phai bug",
                checkRegionIsEmptyInSource = true,
                twoGatewaysCallDifferentFunctions = "cong kho goi _biz.SerROInvoiceBill_WH (khong hau to ngay), cong dai ly goi _biz.SerROInvoiceBill_New20180624 => KHONG phai cap _WH/khong-_WH cua cung mot ban",
                readOnlyButOpensTransaction = "bNeedTransaction_WH = true => mo transaction tren _dbWH trong khi _dbMain.LogUserId moi la cho gan nguoi dung",
                // ===== 🔴 #801 TRẢ NỢ #800 + TRUY RA NGUỒN GỐC CÁI BẤT THƯỜNG MÀ #620 CHỈ MÔ TẢ =====
                remeasuredWithCorrectFormula = "#801 (tra no #800): SerROInvoiceBill nam trong 41 ten rui ro thut-TAB. Do lai bang cong thuc dung: ban TRAN Service01.cs:13639-13875 md5 fdba352c (217 dong) | ban LIVE dai ly _New20180624 :13876-14118 md5 c3791085 (222 dong) | ban LIVE kho _WH WH.cs:726-974 md5 2a432677 (229 dong). Ca ba deu Raise=0, SaveData=0, ExecQuery=1",
                plainVariantIsDeadAndIsTheCopySource = "#801: ban TRAN SerROInvoiceBill (Service01.cs:13639) KHONG duong nao goi => CHET. Va no chinh la NGUON CHEP: no dung _dbMain NHAT QUAN (_dbMain.LogUserId VA _dbMain.BeginTransaction) cung voi _log.WriteLogAsync. Ban _WH chep tu no, doi cac thao tac sang _dbWH (6 cho) nhung QUEN doi dong _dbMain.LogUserId => day la LY DO cua cai bat thuong #620 ghi nhan",
                logUserIdOnWrongHandle = "#801 hau qua that: _dbMain.LogUserId duoc gan trong khi CA 6 thao tac (BeginTransaction + ExecQuery) deu tren _dbWH => ket noi THUC SU chay truy van khong co danh tinh nguoi dung; nhat ky DAL cua _dbWH mat user, con _dbMain thi duoc gan user ma khong dung",
                dealerLiveUsesAnotherFunctionsErrorCode = "#801 khuon #792 lap lai: ban LIVE dai ly co strFunctionName = SerROInvoiceBill nhung strErrorCodeDefault = TError.ErrCarSv.Ser_RO_ReportInvoiceBill — MA LOI CUA HAM KHAC. Ban _WH dung DUNG (ErrCarSv_WH.SerROInvoiceBill_WH)",
                whVariantIsTheOneDoingItRight = "#801: day la ca BAN KHO LAM DUNG con ban dai ly sai — nguoc voi #792 (ca hai cung sai). Ghi lai de khong tong quat hoa nhanh kho luon tut hau",
                dealerLiveRewrittenNotCopied = "#801: ban LIVE dai ly _New20180624 dung ProcessBizReq + _dbDealer (6 cho, nhat quan) thay vi _log.WriteLogAsync + _dbMain => no duoc VIET LAI theo khuon moi, khong phai chep tu ban tran nhu ban _WH",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #619 PARITY `Ser_StockAdj_Get_WH` (`BizCarSv.WH.cs`) — **RÚT LẠI KẾT LUẬN #581/#611/#618** =====
        // 3B: laptop `V20.2023.Release.V2:1408` md5 `965736f3` **KHỚP** máy 150 `V20.2023.Release:1408` `965736f3`.
        //     Cây cũ `V20:1104` md5 `fb2ee4e8` ⇒ **hai cây, hai bản** của cùng một hàm.
        //
        // 🔴🔴🔴 **RÚT LẠI: `[@strDBName_CommonCenter]` KHÔNG PHẢI MỘT DB RIÊNG.**
        //   Đếm thật toàn tầng biz: `"@strDBName_CommonCenter", **_strConfig_DBName_Main**` = **180/180** site trên
        //   laptop, **233/233** trên máy 150, và `_strConfig_DBName_Main` là **config DBName DUY NHẤT** tồn tại
        //   (199 lần dùng, không có `_strConfig_DBName_CommonCenter` nào). ⇒ Chỗ giữ chỗ mang tên "CommonCenter"
        //   nhưng **giá trị luôn là tên DB Main**. Đây đúng là bẫy **HẰNG ≠ GIÁ TRỊ**: ba lượt trước (#581, #611,
        //   #618) tôi đọc *tên* rồi kết luận có "đợt di trú danh mục sang DB trung tâm" — **sai về bản chất**.
        //   ⇒ Phát biểu ĐÚNG: các hàm chạy trên `_dbWH`/`_dbDealer` **gọi chéo sang DB Main bằng tên tường minh**
        //     để lấy danh mục dùng chung. Vẫn là phát hiện ba-DB thật, nhưng **không có DB thứ tư** nào tên
        //     CommonCenter, và **không suy ra được** chiều "di trú".
        // 🔴🔴 **CHIỀU ĐI CÒN NGƯỢC LẠI**: DIFF hai cây của chính hàm này chỉ **2 dòng**, và cây **MỚI** (bản live
        //   trên máy 150) **BỎ** tiền tố chéo:
        //     cũ : `join [@strDBName_CommonCenter].[dbo].sys_user u` · `, "@strDBName_CommonCenter", _strConfig_DBName_Main`
        //     mới: `join **sys_user** u`                              · `**//**, "@strDBName_CommonCenter", …` (**bị comment**)
        //   ⇒ Bản mới đọc `sys_user` **cục bộ trong DB WH**, bản cũ đọc ở **Main**. Nếu `sys_user` của WH không phải
        //     bản sao đồng bộ của Main thì **hai cây loại đi hai tập dòng khác nhau** (xem inner join dưới).
        //   ⚠️ Dòng thay thế bị **comment chứ không xoá**: chiều hiện tại vô hại (SQL không còn chuỗi cần thay), nhưng
        //     ai khôi phục tiền tố mà quên bỏ comment thì **tên DB không được thay** ⇒ **lỗi cú pháp SQL**.
        // 🔴🔴 **INNER JOIN SANG BẢNG NGƯỜI DÙNG BẰNG *HAI* KHOÁ** (#410 — mất dòng lúc ĐỌC):
        //     `join sys_user u on tt.UserCreate = u.UserCode **and tt.DealerCode = u.DealerCode**`
        //   ⇒ Phiếu điều chỉnh **biến mất khỏi danh sách** nếu người tạo đã bị xoá, **hoặc** đã được chuyển sang
        //     đại lý khác (khoá thứ hai lệch). Người dùng chuyển đại lý là việc **bình thường** ⇒ phiếu cũ của họ
        //     rụng dần theo thời gian, **không có thông báo nào**.
        // 🔴 **`case tt.status when 0 … when 1 … end` KHÔNG CÓ `else`** ⇒ trạng thái ngoài {0,1} ⇒ `StatusText` **NULL**.
        // 🔴🔴 **KHỐI CHI TIẾT NUỐT DÒNG BẰNG `inner join ser_inv_stockbalance`**:
        //     `inner join ser_inv_stockbalance sb on td.partid = sb.partid **and** td.BalanceLocationId = sb.LocationId`
        //   ⇒ Dòng phụ tùng **chưa có bản ghi tồn** ở kho cân đối đó bị **loại khỏi chi tiết phiếu**. Với chứng từ
        //     **điều chỉnh tồn kho**, đây chính là **trường hợp cần điều chỉnh nhất** (phụ tùng mới, kho mới) ⇒
        //     phiếu hiển thị **ít dòng hơn** số dòng đã lưu ⇒ **lệch câm**.
        //   ⚪ Âm tính: `inner join Ser_MST_part` và `inner join #Ser_Inv_StockAdj` là **đúng ý**.
        // 🔴 Khối chi tiết chỉ sinh khi `strIsGetDetail == TConst.Flag.**Active**`; mở hằng lấy GIÁ TRỊ = **"1"**
        //   (`Const.Main.cs:28`), ngược lại thay bằng `-- Nothing.` (khuôn #582) ⇒ chỗ gọi phải tự kiểm `Tables.Count > 1`.
        // ⚠️ **Không có `ORDER BY`** ở cả hai câu; bảng tạm chỉ giữ `StockAdjId` rồi nối lại bảng gốc.
        // 📌 Lượt PARITY — vá endpoint `/api/stockadjs` đã có, **không** tăng bộ đếm màn.

        // ===== Phiếu điều chỉnh tồn kho (StockAdj — port 1:1 FrmStockAdjCreate/Search, TCMotor DMSCarSv) =====
        app.MapGet("/api/stockadjs", async (AppDbContext db, ITenantContext t, string? status, string? no, bool? isPending, bool? isFinished, DateTime? fromDate, DateTime? toDate) =>
        {
            var q = db.StockAdjs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
            if (!string.IsNullOrWhiteSpace(no)) q = q.Where(x => x.StockAdjNo.Contains(no!));
            // FrmStockAdjSearch: isPending/isFinished KHÔNG loại trừ nhau — cả hai hoặc cả hai false = không lọc.
            if (isPending == true && isFinished != true) q = q.Where(x => x.Status == "0");
            else if (isFinished == true && isPending != true) q = q.Where(x => x.Status == "1");
            if (fromDate is not null) q = q.Where(x => x.StockAdjDate != null && x.StockAdjDate >= fromDate);
            if (toDate is not null) q = q.Where(x => x.StockAdjDate != null && x.StockAdjDate <= toDate);
            var rows = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new {
                x.Id, x.StockAdjNo, x.StorageCode, x.DealerCode, x.StockAdjDate, x.UserCreate, x.Remark, x.Status, x.CreatedBy, x.CreatedAt, x.ApprovedAt, x.LogLUDateTime, x.LogLUBy,   // #1228 §12
                lines = db.StockAdjLines.Count(l => l.OrgId == t.OrgId && l.StockAdjId == x.Id)
            }).ToListAsync();
            // #619: nguồn nối sys_user bằng HAI khoá (UserCode + DealerCode) và là INNER ⇒ nuốt phiếu.
            var users = await db.SysUsers.Where(u => u.OrgId == t.OrgId)
                .Select(u => new { u.UserCode, u.UserName, u.DealerCode }).ToListAsync();
            var items = rows.Select(x => new
            {
                x.Id, x.StockAdjNo, x.StorageCode, x.DealerCode, x.StockAdjDate, x.Remark, x.Status,
                x.CreatedBy, x.CreatedAt, x.ApprovedAt, x.LogLUDateTime, x.LogLUBy, x.lines,
                userName = users.FirstOrDefault(u => u.UserCode == x.CreatedBy && u.DealerCode == x.DealerCode)?.UserName,
                // Nguồn: case status when 0 / when 1 — KHÔNG có else ⇒ ngoài {0,1} là NULL.
                statusText = x.Status == "0" ? "Mới tạo" : x.Status == "1" ? "Kết thúc" : null,
            }).ToList();
            var droppedByUserJoin = items.Count(x => x.userName is null);
            return Results.Ok(new
            {
                count = items.Count, items,
                // ===== #619 =====
                droppedByInnerJoinSysUser = droppedByUserJoin,
                sysUserJoinIsInnerOnTwoKeys = "nguon: join sys_user u on tt.UserCreate = u.UserCode AND tt.DealerCode = u.DealerCode => phieu BIEN MAT khoi danh sach neu nguoi tao bi xoa HOAC da chuyen sang dai ly khac; port GIU phieu va dem so bi nuot",
                statusTextHasNoElse = "case tt.status when 0 then Moi tao when 1 then Ket thuc end — khong co else => trang thai ngoai {0,1} tra NULL",
                commonCenterPlaceholderIsActuallyMainDb = "RUT LAI #581/#611/#618: @strDBName_CommonCenter luon duoc thay bang _strConfig_DBName_Main (180/180 site laptop, 233/233 may 150) va _strConfig_DBName_Main la config DBName DUY NHAT => KHONG co DB rieng ten CommonCenter, chi la goi cheo sang DB Main bang ten tuong minh",
                migrationDirectionIsNotOneWay = "DIFF hai cay cua chinh ham nay: cay MOI (live tren may 150) BO tien to cheo, doc sys_user CUC BO trong DB WH; dong Replace bi COMMENT chu khong xoa",
                twoTreesReadSysUserFromDifferentDbs = "cay cu doc sys_user o Main, cay moi doc o WH => neu sys_user cua WH khong phai ban sao dong bo thi hai cay loai di hai tap dong khac nhau",
                noOrderByInSource = true,
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #1542 — `Ser_StockAdj_Get` (bản ĐẠI LÝ, LIVE WS `HTCWSCarSv/WSCarSv.asmx.cs:16829` goi THANG) =====
        // Nguon `BizCarSv.Inventory.Stock.cs:4427-4600` (md5 than ham KHOP giua V20 va V20.2023.Release).
        // GREP TRUOC: Mini co `GET /api/stockadjs` (port `Ser_StockAdj_Get_WH` #619) nhung **KHONG** co route nao port
        //   ban DAI LY `Ser_StockAdj_Get` (grep `Ser_StockAdj_Get\b` = 0 hit ngoai `_WH`) ⇒ GAP that. 🔴 BAN ANH EM cua
        //   #619: cung khuon phieu dieu chinh ton kho nhung chay tren `_dbDealer`; MiniHTC mot CSDL ⇒ giu HAI route
        //   rieng (bai hoc #560).
        // 🔴🔴 INNER JOIN SANG BANG NGUOI DUNG BANG *HAI* KHOA (#410 — mat dong luc DOC):
        //   `join sys_user u on tt.UserCreate = u.UserCode and tt.DealerCode = u.DealerCode` ⇒ phieu BIEN MAT neu nguoi
        //   tao bi xoa HOAC da chuyen dai ly. Port GIU phieu va dem so bi nuot (giong #619).
        // 🔴 `case tt.status when 0 then N'Moi tao' when 1 then N'Ket thuc' end` KHONG CO `else` ⇒ ngoai {0,1} ⇒ NULL.
        // 🔴🔴 KHOI CHI TIET NUOT DONG BANG `inner join ser_inv_stockbalance sb on td.partid = sb.partid and
        //   td.BalanceLocationId = sb.LocationId` ⇒ dong phu tung CHUA co ban ghi ton o kho can doi do bi LOAI.
        //   ⚪ Am tinh: `inner join Ser_MST_part` va `inner join #Ser_Inv_StockAdj` la DUNG Y.
        // 🔴 Khoi chi tiet chi sinh khi `strIsGetDetail == TConst.Flag.Active` (gia tri "1"); nguoc lai thay bang
        //   `-- Nothing.` ⇒ cho goi phai tu kiem `Tables.Count > 1`.
        // ⚠️ `[@strDBName_CommonCenter]` luon = `_strConfig_DBName_Main` (bai hoc #619) ⇒ Mini mot CSDL.
        // ⚠️ **Khong co `ORDER BY`** o ca hai cau; bang tam chi giu `StockAdjId` roi noi lai bang goc.
        // ⚠️ `Ser_Inv_StockAdj` → Mini `StockAdj`; `Ser_Inv_StockAdjDetail` → Mini `StockAdjLine`;
        //   `Ser_MST_part` → Mini `ServicePart`; `ser_inv_stockbalance` → Mini `SerInvStockBalance`; `sys_user` → Mini `SysUser`.
        //   Entity `StockAdj`/`StockAdjLine`/`ServicePart`/`SerInvStockBalance`/`SysUser` da du cot ⇒ KHONG can §12.
        app.MapGet("/api/stockadjs/dealer", async (AppDbContext db, ITenantContext t,
            string? stockAdjIdList, string? dealerCodeList, string? stockAdjNoList, string? stockAdjDateList,
            string? statusList, string? userCreateList, string? isGetDetail) =>
        {
            var idList = (stockAdjIdList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var dealerCodes = (dealerCodeList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var noList = (stockAdjNoList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var dateList = (stockAdjDateList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var statusListV = (statusList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var userList = (userCreateList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

            var q = db.StockAdjs.Where(x => x.OrgId == t.OrgId);
            if (idList.Count > 0) q = q.Where(x => idList.Contains(x.Id.ToString()));
            if (dealerCodes.Count > 0) q = q.Where(x => x.DealerCode != null && dealerCodes.Contains(x.DealerCode));
            if (noList.Count > 0) q = q.Where(x => noList.Contains(x.StockAdjNo));
            if (dateList.Count > 0) q = q.Where(x => x.StockAdjDate != null && dateList.Contains(x.StockAdjDate.Value.ToString("yyyy-MM-dd")));
            if (statusListV.Count > 0) q = q.Where(x => statusListV.Contains(x.Status));
            if (userList.Count > 0) q = q.Where(x => x.CreatedBy != null && userList.Contains(x.CreatedBy));
            var rows = await q.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();

            // Nguon: join sys_user u on tt.UserCreate = u.UserCode AND tt.DealerCode = u.DealerCode (INNER ⇒ nuot phieu).
            var users = await db.SysUsers.Where(u => u.OrgId == t.OrgId)
                .Select(u => new { u.UserCode, u.UserName, u.DealerCode }).ToListAsync();

            // Khoi chi tiet: chi sinh khi strIsGetDetail == "1" (TConst.Flag.Active).
            var wantDetail = (isGetDetail ?? "").Trim() == "1";
            List<object>? detail = null;
            if (wantDetail)
            {
                var adjIds = rows.Select(x => x.Id).ToList();
                var lines = await db.StockAdjLines.Where(l => l.OrgId == t.OrgId && adjIds.Contains(l.StockAdjId)).AsNoTracking().ToListAsync();
                // inner join Ser_MST_part p on td.partid = p.partId ⇒ chi giu dong co phu tung trong danh muc.
                var partCodes = lines.Select(l => l.PartCode).Distinct().ToList();
                var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId && partCodes.Contains(p.PartCode))
                    .Select(p => new { p.PartCode, p.PartID, p.PartName, p.Unit }).ToListAsync();
                var partByCode = parts.ToDictionary(p => p.PartCode, p => p);
                // inner join ser_inv_stockbalance sb on td.partid = sb.partid and td.BalanceLocationId = sb.LocationId ⇒ nuot dong.
                var balances = await db.SerInvStockBalances.Where(b => b.OrgId == t.OrgId).AsNoTracking().ToListAsync();
                detail = lines
                    .Where(l => partByCode.ContainsKey(l.PartCode))
                    .Select(l =>
                    {
                        var part = partByCode[l.PartCode];
                        var bal = balances.FirstOrDefault(b => b.PartID == part.PartID && b.LocationID == l.BalanceLocation);
                        return new { l, part, bal };
                    })
                    .Where(x => x.bal is not null)   // inner join ser_inv_stockbalance ⇒ loai dong khong co ban ghi ton
                    .Select(x => (object)new
                    {
                        x.l.StockAdjId, x.l.PartCode, partName = x.part.PartName, unit = x.part.Unit,
                        x.l.QtyBalance, x.l.QtyAdjust, x.l.BalanceLocation, x.l.InStockLocation,
                        balanceQuantity = x.bal!.InStockQuantity,
                    })
                    .ToList();
            }

            var items = rows.Select(x => new
            {
                x.Id, x.StockAdjNo, x.StorageCode, x.DealerCode, x.StockAdjDate, x.Remark, x.Status,
                x.CreatedBy, x.CreatedAt, x.ApprovedAt, x.LogLUDateTime, x.LogLUBy,
                userName = users.FirstOrDefault(u => u.UserCode == x.CreatedBy && u.DealerCode == x.DealerCode)?.UserName,
                // Nguon: case status when 0 / when 1 — KHONG co else ⇒ ngoai {0,1} la NULL.
                statusText = x.Status == "0" ? "Mới tạo" : x.Status == "1" ? "Kết thúc" : null,
            }).ToList();
            var droppedByUserJoin = items.Count(x => x.userName is null);
            return Results.Ok(new
            {
                count = items.Count, items, detail,
                onlyLiveConfirmed1542 = "#1542: Ser_StockAdj_Get — BizCarSv.Inventory.Stock.cs:4427, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:16829 (WS goi THANG)",
                siblingOf619 = "BAN ANH EM cua #619 (Ser_StockAdj_Get_WH): cung khuon phieu dieu chinh ton kho nhung chay tren _dbDealer; MiniHTC mot CSDL => giu HAI route rieng (bai hoc #560)",
                droppedByInnerJoinSysUser = droppedByUserJoin,
                sysUserJoinIsInnerOnTwoKeys = "nguon: join sys_user u on tt.UserCreate = u.UserCode AND tt.DealerCode = u.DealerCode => phieu BIEN MAT neu nguoi tao bi xoa HOAC da chuyen dai ly; port GIU phieu va dem so bi nuot",
                statusTextHasNoElse = "case tt.status when 0 then Moi tao when 1 then Ket thuc end — khong co else => trang thai ngoai {0,1} tra NULL",
                detailBlockDropsRowsByBalanceJoin = "khoi chi tiet: inner join ser_inv_stockbalance sb on td.partid = sb.partid and td.BalanceLocationId = sb.LocationId => dong phu tung CHUA co ban ghi ton o kho can doi do bi LOAI (am tinh: inner join Ser_MST_part va #Ser_Inv_StockAdj la dung y)",
                detailOnlyWhenIsGetDetailActive = "khoi chi tiet chi sinh khi strIsGetDetail == TConst.Flag.Active (gia tri 1); nguoc lai thay bang -- Nothing. => cho goi phai tu kiem Tables.Count > 1",
                noOrderByInSource = true,
                twoTreesMatch = "3B: than ham Ser_StockAdj_Get md5 KHOP giua V20 va V20.2023.Release (ddb9a50a)",
            });
        }).RequireAuthorization();


        app.MapPost("/api/stockadjs", async (StockAdjDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.PartCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Chưa có dòng phụ tùng." });
            var dup = lines.GroupBy(l => l.PartCode!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"Mã phụ tùng {dup.Key} bị trùng!" });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            // 🔴 Số phiếu do CLIENT truyền rồi `.ToUpper()` (nguồn `StockOutAdjCreate`: tham số `strStockOutAdjNo`),
            //    KHÔNG phải server tự sinh — port cũ tự bịa "ADJyyMMddHHmmss" ⇒ không khớp số phiếu hệ nguồn.
            var no = (dto.StockAdjNo ?? "").Trim().ToUpperInvariant();
            if (no.Length == 0) return Results.BadRequest(new { error = "Bạn chưa nhập số phiếu điều chỉnh." });
            if (await db.StockAdjs.AnyAsync(x => x.OrgId == t.OrgId && x.StockAdjNo == no))
                return Results.BadRequest(new { error = $"Số phiếu {no} đã tồn tại!" });
            var h = new StockAdj { OrgId = t.OrgId, StockAdjNo = no, StorageCode = dto.StorageCode, DealerCode = dto.DealerCode, StockAdjDate = dto.StockAdjDate ?? DateTime.Now, Remark = dto.Remark, Status = "0", CreatedBy = by, CreatedAt = DateTime.Now, UserCreate = dto.UserCreate, LogLUDateTime = DateTime.Now, LogLUBy = by };   // #1075   // #395 UserCreate
            db.StockAdjs.Add(h); await db.SaveChangesAsync();
            foreach (var l in lines)
                db.StockAdjLines.Add(new StockAdjLine { OrgId = t.OrgId, StockAdjId = h.Id, PartCode = l.PartCode!.Trim(), PartName = l.PartName, Unit = l.Unit, QtyBalance = l.QtyBalance, QtyAdjust = l.QtyAdjust, BalanceLocation = l.BalanceLocation, InStockLocation = l.InStockLocation, PartID = l.PartID, LogLUBy = by, LogLUDateTime = DateTime.Now });   // #1554
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockAdjNo, lines = lines.Count });
        }).RequireAuthorization();


        app.MapGet("/api/stockadjs/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.StockAdjs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockAdjNo == no);
            if (h is null) return Results.NotFound(new { no });
            var lines = await db.StockAdjLines.Where(l => l.OrgId == t.OrgId && l.StockAdjId == h.Id)
                .Select(l => new { l.PartCode, l.PartName, l.Unit, l.QtyBalance, l.QtyAdjust, l.BalanceLocation, l.InStockLocation, l.PartID, l.LogLUBy, l.LogLUDateTime }).ToListAsync();   // #1554
            // #619: khối chi tiết của nguồn dùng `inner join ser_inv_stockbalance sb on td.partid = sb.partid
            //       and td.BalanceLocationId = sb.LocationId` ⇒ dòng chưa có bản ghi tồn ở kho cân đối bị LOẠI.
            var droppedByBalanceJoin = lines.Count(l => string.IsNullOrWhiteSpace(l.BalanceLocation));
            return Results.Ok(new
            {
                h.StockAdjNo, h.StorageCode, h.DealerCode, h.StockAdjDate, h.Remark, h.Status, h.CreatedBy, h.CreatedAt, h.ApprovedAt, h.LogLUDateTime, h.LogLUBy,   // #1392 §12
                count = lines.Count, totalAdjust = lines.Sum(x => x.QtyAdjust), lines,
                // ===== #619 =====
                droppedByInnerJoinStockBalance = droppedByBalanceJoin,
                detailJoinDropsPartsWithoutBalance = "nguon: inner join ser_inv_stockbalance theo (partid, BalanceLocationId) => dong phu tung CHUA CO ban ghi ton o kho can doi bi loai khoi chi tiet; voi chung tu DIEU CHINH TON KHO day chinh la truong hop can dieu chinh nhat (phu tung moi, kho moi) => phieu hien thi IT DONG hon so dong da luu",
                detailOnlyWhenFlagActive = "khoi chi tiet chi sinh khi strIsGetDetail == TConst.Flag.Active, mo hang lay GIA TRI = 1 (Const.Main.cs:28); nguoc lai thay bang -- Nothing. (khuon #582) => cho goi phai tu kiem Tables.Count > 1",
                portReturnsAllLines = true,
            });
        }).RequireAuthorization();


        // 🔴 KẾT THÚC phiếu điều chỉnh — port `ProcessFinishStockOutAdj` (BizCarSv.Inventory.StockAdj.cs:240-378).
        // Port cũ chỉ ĐỔI CỜ approve/reject mà **KHÔNG hề động vào tồn kho** ⇒ "điều chỉnh tồn kho" không điều chỉnh gì.
        // Nguồn khi kết thúc: mỗi dòng TRỪ tồn ở kho CÂN ĐỐI rồi CHUYỂN sang kho ĐÍCH, có guard tồn tại tồn kho trước.
        // ⚠️ Nhánh "reject" đã BỎ: nguồn không có huỷ phiếu điều chỉnh (`Ser_StockAdj` chỉ "0"/"1").
        // ===== #176 SỬA và XOÁ phiếu điều chỉnh tồn — `Ser_StockAdj_Update` (5300) / `_Delete` (4829) =====
        // Nguồn: TCMotor `DMSCarSv/TERP.BizCarSv/BizCarSv.Inventory.Stock.cs` — BƯỚC 3B: md5 cả file `d91ec639`
        //   KHỚP 2 máy (laptop `V20.2023.Release.V2`, máy 150 `V20.2023.Release` — hai tên, một nội dung, xem #174).
        // TWIN: `TERP.WSCarSv/App_Code/WSCarSv.cs` gọi `_biz.Ser_StockAdj_Create/_Update/_Delete/_Get` —
        //   bốn lệnh, MiniHTC mới có Create + Get + finish ⇒ lượt này bù nốt Update và Delete.
        //
        // ⚠️ LƯU Ý BẢNG: cụm này ghi **`Ser_Inv_StockAdj`**, KHÁC bảng `Ser_Inv_StockOutAdj` của
        //    `StockOutAdjCreate` (`BizCarSv.Inventory.StockAdj.cs`). Hai bảng, hai cụm — dễ lẫn vì tên gần giống.
        app.MapPost("/api/stockadjs/{no}/update", async (string no, StockAdjDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.StockAdjs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockAdjNo == no);
            if (h is null) return Results.NotFound(new { no });

            // 🔴 `Ser_StockAdj_NotAllowFinish`: phiếu đã kết thúc ("1") thì không sửa được nữa.
            if (h.Status != "0")
                return Results.BadRequest(new { error = $"Phiếu đang ở trạng thái '{h.Status}' — chỉ sửa được phiếu Mới tạo (0)." });

            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.PartCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Chưa có dòng phụ tùng." });

            var wh = dto.StorageCode ?? h.StorageCode ?? "";
            var seen = new HashSet<string>();
            foreach (var l in lines)
            {
                var part = l.PartCode!.Trim().ToUpperInvariant();
                var bal = (l.BalanceLocation ?? "").Trim();
                var dst = (l.InStockLocation ?? "").Trim();

                // 🔴 `Ser_StockAdj_LocationNotChange`: vị trí CÂN ĐỐI và vị trí ĐÍCH không được trùng nhau —
                //    điều chỉnh mà không đổi vị trí thì vô nghĩa. Guard này chỉ có ở `_Update`, `_Create` KHÔNG có.
                if (bal.Equals(dst, StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = $"{part}: vị trí cân đối và vị trí đích trùng nhau ('{bal}').", partCode = part });

                // 🔴 `Ser_StockAdj_QtyChangeOverBalance`: số lượng điều chỉnh không được vượt TỒN THỰC tại vị trí cân đối.
                // ⚠️ Nguồn chỉ kiểm KHI TÌM THẤY dòng tồn (`if (dtStockBalance != null && Rows.Count > 0)`);
                //    không có tồn thì **bỏ qua**, không báo lỗi. Giữ đúng — khác `/finish` vốn bắt buộc phải có tồn.
                var st = await db.PartStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == wh
                    && x.PartCode == part && (x.Location ?? "") == bal);
                if (st is not null && st.OnHand < l.QtyAdjust)
                    return Results.BadRequest(new { error = $"{part}@{bal}: số lượng điều chỉnh {l.QtyAdjust} vượt tồn {st.OnHand}.", partCode = part });

                // `Ser_StockAdj_PartDuplicate`
                if (!seen.Add(part))
                    return Results.BadRequest(new { error = $"Mã phụ tùng {part} bị trùng!", partCode = part });
            }

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            if (dto.StorageCode is not null) h.StorageCode = dto.StorageCode;
            if (dto.DealerCode is not null) h.DealerCode = dto.DealerCode;
            if (dto.StockAdjDate is not null) h.StockAdjDate = dto.StockAdjDate;
            if (dto.UserCreate is not null) h.UserCreate = dto.UserCreate;   // #395 Ser_StockAdj_Update ghi UserCreate
            h.Remark = dto.Remark;
            h.LogLUDateTime = now; h.LogLUBy = who;

            // Nguồn dựng lại trọn bộ dòng theo bảng đầu vào.
            var old = await db.StockAdjLines.Where(l => l.OrgId == t.OrgId && l.StockAdjId == h.Id).ToListAsync();
            db.StockAdjLines.RemoveRange(old);
            foreach (var l in lines)
                db.StockAdjLines.Add(new StockAdjLine
                {
                    OrgId = t.OrgId, StockAdjId = h.Id, PartCode = l.PartCode!.Trim().ToUpperInvariant(),
                    PartName = l.PartName, Unit = l.Unit, QtyBalance = l.QtyBalance, QtyAdjust = l.QtyAdjust,
                    BalanceLocation = l.BalanceLocation, InStockLocation = l.InStockLocation
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockAdjNo, h.Status, replaced = old.Count, lines = lines.Count, h.LogLUDateTime, h.LogLUBy });
        }).RequireAuthorization();


        // 🔴 `Ser_StockAdj_Delete` (4829): guard DUY NHẤT là **`Status == Finished` thì chặn**
        //    (`Ser_StockAdj_DeleteNotAllow`) — tức phiếu Mới tạo xoá được, phiếu đã kết thúc thì không.
        app.MapDelete("/api/stockadjs/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.StockAdjs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockAdjNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.Status == "1")
                return Results.BadRequest(new { error = "Phiếu đã kết thúc — không xoá được." });
            var lines = await db.StockAdjLines.Where(l => l.OrgId == t.OrgId && l.StockAdjId == h.Id).ToListAsync();
            db.StockAdjLines.RemoveRange(lines);
            db.StockAdjs.Remove(h);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no, linesDeleted = lines.Count });
        }).RequireAuthorization();


        app.MapPost("/api/stockadjs/{no}/finish", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.StockAdjs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockAdjNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.Status != "0") return Results.BadRequest(new { error = "Chỉ kết thúc được phiếu ở trạng thái Mới tạo." });
            var lines = await db.StockAdjLines.Where(l => l.OrgId == t.OrgId && l.StockAdjId == h.Id).ToListAsync();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Phiếu không có dòng phụ tùng." });

            var wh = h.StorageCode ?? "";
            // Guard theo nguồn: CheckNotExistStockBalance / CheckNotFoundPartInstance — thiếu tồn ở kho cân đối là LỖI, không âm thầm bỏ qua.
            foreach (var l in lines)
            {
                var bal = l.BalanceLocation ?? "";
                var st = await db.PartStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == wh && x.PartCode == l.PartCode && (x.Location ?? "") == bal);
                if (st is null) return Results.BadRequest(new { error = $"Không tìm thấy tồn kho của {l.PartCode} tại vị trí cân đối '{bal}'." });
                if (st.OnHand < l.QtyAdjust) return Results.BadRequest(new { error = $"Tồn không đủ cho {l.PartCode}@{bal}: cần {l.QtyAdjust}, còn {st.OnHand}." });
            }
            foreach (var l in lines)
            {
                var bal = l.BalanceLocation ?? "";
                var src = await db.PartStocks.FirstAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == wh && x.PartCode == l.PartCode && (x.Location ?? "") == bal);
                src.OnHand -= l.QtyAdjust; src.UpdatedAt = DateTime.Now;

                // ⚠️ MÂU THUẪN NGUỒN (đã ghi C0-bug3, KHÔNG tự sửa nguồn): nhánh "chưa có bản ghi kho đích" nguồn GÁN
                //    `= dActualQuantity` (cộng vào) còn nhánh "đã có" lại viết `- dActualQuantity` (trừ tiếp).
                //    Port theo nhánh insert + đúng ngữ nghĩa comment nguồn "Chuyển số lượng" ⇒ CỘNG vào kho đích.
                var dst0 = l.InStockLocation ?? "";
                var dst = await db.PartStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == wh && x.PartCode == l.PartCode && (x.Location ?? "") == dst0);
                if (dst is null)
                {
                    dst = new PartStock { OrgId = t.OrgId, WarehouseCode = wh, PartCode = l.PartCode, PartName = l.PartName, Location = l.InStockLocation, OnHand = 0 };
                    db.PartStocks.Add(dst);
                }
                dst.OnHand += l.QtyAdjust; dst.UpdatedAt = DateTime.Now;
            }
            h.Status = "1"; h.ApprovedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockAdjNo, status = h.Status, statusName = "Kết thúc", adjustedLines = lines.Count });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #906 Master loại công việc DV (`Ser_MST_ServiceType`) — VÁ khoá upsert + `DealerCode` =====
        // Nguồn LIVE `Ser_Mst_ServiceType_{Get,Create,Update,Delete}` (`BizCarSv.Master.cs:5045/:5171/:5326/:5471`,
        // xác nhận qua `HTCWSCarSv/WSCarSv.asmx.cs`). Bảng `Ser_MST_ServiceType` — cùng nghi ngờ ban đầu bằng
        // case-insensitive grep, thoạt tưởng "chưa port", nhưng đã có port TỪ NGUỒN WINFORM khác (`FrmServiceTypeCreate`,
        // entity `SerServiceType`) — cùng bẫy đặt tên như #389.
        // 🔴🔴🔴 **`Ser_Mst_ServiceType_Update` GHI THIẾU CẢ HAI CỘT NHẬT KÝ, DÙ ĐÃ TÍNH SẴN `strTDate`**:
        //     `//dt_ServiceType.Rows[0]["LogLUDateTime"] = strTDate; alColumnEffective.Add("LogLUDateTime");`
        //     `//dt_ServiceType.Rows[0]["LogLuBy"] = strPartnerUserCode; alColumnEffective.Add("LogLuBy");`
        //   Cả hai dòng ghi nhật ký đều bị COMMENT — cập nhật tên/đại lý của loại dịch vụ không để lại vết người sửa.
        //   Mini KHÔNG port lại lỗi này: `UpdatedAt` vẫn được ghi (hành vi tốt hơn nguồn, giữ nguyên).
        // 🔴🔴 **PORT CŨ THIẾU `DealerCode` — LÀM SAI KHOÁ UPSERT**: nguồn `Create`/`Update`/`Delete` đều nhận/lưu',
        // `DealerCode` (mỗi đại lý có DANH SÁCH LOẠI DỊCH VỤ RIÊNG, khoá thật là `TypeID` tự tăng, KHÔNG phải',
        // `TypeName`). Port cũ upsert theo `TypeName` TOÀN CỤC (không có `DealerCode`) ⇒ hai đại lý cùng đặt tên',
        // loại DV giống nhau sẽ VÔ TÌNH DÙNG CHUNG một dòng thay vì có hai dòng riêng theo nguồn.',
        // ⚪ `Create` nguồn KHÔNG kiểm trùng tên (không guard) — Mini upsert theo tên vẫn AN TOÀN HƠN, giữ nguyên.
        // ===== #149: Master loại dịch vụ/công việc (SerServiceType — port 1:1 FrmServiceTypeCreate/Search, TCMotor DMSCarSv) =====
        app.MapGet("/api/serservicetypes", async (AppDbContext db, ITenantContext t, string? q, bool? all, string? dealerCode) =>
        {
            var qry = db.SerServiceTypes.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.TypeName.Contains(q!));
            if (!string.IsNullOrWhiteSpace(dealerCode)) qry = qry.Where(x => x.DealerCode == dealerCode);
            var items = await qry.OrderBy(x => x.TypeName).Take(500)
                .Select(x => new { x.Id, x.TypeName, x.FlagActive, x.DealerCode, x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #149 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/serservicetypes/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.SerServiceTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_ServiceTypeID_NotFound", id });
            return Results.Ok(new { row.Id, row.TypeName, row.FlagActive, row.DealerCode, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/serservicetypes", async (SerServiceTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            var name = (dto.TypeName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "TypeName", message = "Chưa nhập tên loại công việc." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? (partnerUserCode ?? "system").Trim();
            var now = DateTime.Now;
            var row = await db.SerServiceTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TypeName == name && x.DealerCode == dto.DealerCode);
            if (row is null)
            {
                row = new SerServiceType
                {
                    OrgId = t.OrgId,
                    TypeName = name,
                    DealerCode = dto.DealerCode,
                    FlagActive = fa,
                    CreatedAt = now,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? who,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    UpdatedAt = now
                };
                db.SerServiceTypes.Add(row);
                await db.SaveChangesAsync();
                return Results.Ok(new { row.Id, row.TypeName, row.FlagActive, row.DealerCode, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, updated = false, saved = true });
            }
            row.FlagActive = fa;
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.TypeName, row.FlagActive, row.DealerCode, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, updated = true, saved = true });
        }).RequireAuthorization();


        app.MapPost("/api/serservicetypes/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.SerServiceTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_ServiceTypeID_NotFound", id });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.TypeName, row.FlagActive, row.DealerCode, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/serservicetypes/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.SerServiceTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_ServiceTypeID_NotFound", id });
            db.SerServiceTypes.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id });
        }).RequireAuthorization();


        // ===== 🔴 #1520 `Ser_Mst_ServiceType_Get` (LIVE, `HTCWSCarSv/WSCarSv.asmx.cs:4507`) — GET DANH MỤC LOẠI DỊCH VỤ =====
        // Nguồn `BizCarSv.Master.cs:5098` — `select t.* from Ser_MST_ServiceType t` với 3 bộ lọc qua `SqlUtils.BuildClause`
        //   (KHÁC `BuildClauseConditionList`): `t.TypeID` · `t.DealerCode` · `t.TypeName` — mỗi bộ là danh sách `|`,
        //   mỗi phần tử có thể mang TIỀN TỐ TOÁN TỬ (`=`, `!=`, `>`, `<`, `>=`, `<=`, `LIKE`, `NOT LIKE`, `IS NULL`,
        //   `IS NOT NULL`, `IN`, `NOT IN`); thiếu toán tử ⇒ `nCase = 0` ⇒ mệnh đề **BỊ BỎ IM LẶNG** (#410).
        //   `BuildClause` còn `.ToUpper()` CẢ chuỗi điều kiện LẪN giá trị ⇒ so sánh luôn ở dạng HOA.
        // ⚠️ Route `/api/serservicetypes` (POST) + `/{id}/toggle` + DELETE đã có, nhưng KHÔNG có GET nào
        //   theo bộ lọc nguồn ⇒ đây là GAP thật (grep `Ser_Mst_ServiceType_Get` = 0 hit).
        // 📌 §12: entity `SerServiceType` đã đủ cột (t.* = cả bảng, kể cả `LogLU*` #1508) — không thêm field mới.
        // 3B: hai cây nguồn — thân hàm `Ser_Mst_ServiceType_Get` md5 KHỚP (3b6a1a2d).
        app.MapGet("/api/serservicetypes/get", async (AppDbContext db, ITenantContext t,
            string? typeIdConditionList, string? dealerCodeConditionList, string? typeNameConditionList) =>
        {
            var qry = db.SerServiceTypes.Where(x => x.OrgId == t.OrgId);
            // BuildClause("and", "t.TypeID", strTypeIDConditionList, "@p", …) — danh sách `|`, mỗi phần tử có thể có toán tử.
            if (!string.IsNullOrWhiteSpace(typeIdConditionList))
            {
                var conds = typeIdConditionList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                foreach (var raw in conds)
                {
                    var c = raw.Trim().ToUpper();
                    if (c.Length < 1) continue;
                    if (c.StartsWith("IS NULL")) { qry = qry.Where(x => x.TypeName == null); continue; }
                    if (c.StartsWith("IS NOT NULL")) { qry = qry.Where(x => x.TypeName != null); continue; }
                    // TypeID là khoá số tự tăng — nguồn so sánh dạng chuỗi; Mini so theo Id (long).
                    if (c.StartsWith("=")) { var v = c.Substring(1).Trim(); if (long.TryParse(v, out var n)) qry = qry.Where(x => x.Id == n); continue; }
                    if (c.StartsWith("!=")) { var v = c.Substring(2).Trim(); if (long.TryParse(v, out var n)) qry = qry.Where(x => x.Id != n); continue; }
                    if (c.StartsWith(">=")) { var v = c.Substring(2).Trim(); if (long.TryParse(v, out var n)) qry = qry.Where(x => x.Id >= n); continue; }
                    if (c.StartsWith("<=")) { var v = c.Substring(2).Trim(); if (long.TryParse(v, out var n)) qry = qry.Where(x => x.Id <= n); continue; }
                    if (c.StartsWith(">")) { var v = c.Substring(1).Trim(); if (long.TryParse(v, out var n)) qry = qry.Where(x => x.Id > n); continue; }
                    if (c.StartsWith("<")) { var v = c.Substring(1).Trim(); if (long.TryParse(v, out var n)) qry = qry.Where(x => x.Id < n); continue; }
                    // Giá trị TRẦN (không toán tử) ⇒ nCase = 0 ⇒ nguồn BỎ IM LẶNG mệnh đề (#410) — giữ đúng, không lọc.
                }
            }
            if (!string.IsNullOrWhiteSpace(dealerCodeConditionList))
            {
                var conds = dealerCodeConditionList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                foreach (var raw in conds)
                {
                    var c = raw.Trim().ToUpper();
                    if (c.Length < 1) continue;
                    if (c.StartsWith("IS NULL")) { qry = qry.Where(x => x.DealerCode == null); continue; }
                    if (c.StartsWith("IS NOT NULL")) { qry = qry.Where(x => x.DealerCode != null); continue; }
                    if (c.StartsWith("!=")) { var v = c.Substring(2).Trim(); qry = qry.Where(x => x.DealerCode != v); continue; }
                    if (c.StartsWith("=")) { var v = c.Substring(1).Trim(); qry = qry.Where(x => x.DealerCode == v); continue; }
                    if (c.StartsWith("LIKE")) { var v = c.Substring(4).Trim().Replace("%", ""); qry = qry.Where(x => x.DealerCode != null && x.DealerCode.ToUpper().Contains(v)); continue; }
                    if (c.StartsWith("NOT LIKE")) { var v = c.Substring(8).Trim().Replace("%", ""); qry = qry.Where(x => x.DealerCode == null || !x.DealerCode.ToUpper().Contains(v)); continue; }
                    // Giá trị TRẦN ⇒ nguồn bỏ im lặng mệnh đề (#410).
                }
            }
            if (!string.IsNullOrWhiteSpace(typeNameConditionList))
            {
                var conds = typeNameConditionList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                foreach (var raw in conds)
                {
                    var c = raw.Trim().ToUpper();
                    if (c.Length < 1) continue;
                    if (c.StartsWith("IS NULL")) { qry = qry.Where(x => x.TypeName == null); continue; }
                    if (c.StartsWith("IS NOT NULL")) { qry = qry.Where(x => x.TypeName != null); continue; }
                    if (c.StartsWith("!=")) { var v = c.Substring(2).Trim(); qry = qry.Where(x => x.TypeName != v); continue; }
                    if (c.StartsWith("=")) { var v = c.Substring(1).Trim(); qry = qry.Where(x => x.TypeName == v); continue; }
                    if (c.StartsWith("LIKE")) { var v = c.Substring(4).Trim().Replace("%", ""); qry = qry.Where(x => x.TypeName != null && x.TypeName.ToUpper().Contains(v)); continue; }
                    if (c.StartsWith("NOT LIKE")) { var v = c.Substring(8).Trim().Replace("%", ""); qry = qry.Where(x => x.TypeName == null || !x.TypeName.ToUpper().Contains(v)); continue; }
                    // Giá trị TRẦN ⇒ nguồn bỏ im lặng mệnh đề (#410).
                }
            }
            var items = await qry.OrderBy(x => x.TypeName)
                .Select(x => new { x.Id, x.TypeName, x.DealerCode, x.FlagActive, x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1520 = "#1520: Ser_Mst_ServiceType_Get — BizCarSv.Master.cs:5098, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:4507",
                echoAllColumnsFromStar = "#1520: nguon SELECT t.* => moi cot Ser_MST_ServiceType phai co o GET (bai hoc #539)",
                buildClauseSilentDrop = "#410: nguon dung SqlUtils.BuildClause (doi toan tu o dau chuoi); gia tri TRAN khong toan tu => nCase=0 => menh de BI BO IM LANG — Mini giu dung, khong loc",
                buildClauseUppercasesBothSides = "BuildClause .ToUpper() CA chuoi dieu kien LAN gia tri => so sanh luon o dang HOA; Mini giu dung",
                twoTreesMatch = "3B: than ham Ser_Mst_ServiceType_Get md5 KHOP giua V20 va V20.2023.Release (3b6a1a2d)" });
        }).RequireAuthorization();


        // ===== 🔴 #1058 MÀN: `Mst_Ser_AppType` (loại lịch hẹn dịch vụ) =====
        // #Round161: 1:1 error codes & guards, GET by code/id, PUT, toggle, DELETE, port §12 fields.
        app.MapGet("/api/serapptypes", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.SerAppTypeMsts.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.AppTypeCode.Contains(q!) || (x.AppTypeName != null && x.AppTypeName.Contains(q!)));
            var items = await qry.OrderBy(x => x.AppTypeCode).Take(500)
                .Select(x => new
                {
                    x.Id, x.AppTypeCode, x.AppTypeName, x.FlagActive,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/serapptypes/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim();
            var row = await db.SerAppTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppTypeCode == c);
            if (row is null && long.TryParse(c, out var idVal))
                row = await db.SerAppTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == idVal);
            if (row is null)
                return Results.NotFound(new { error = "ErrCarSv.Mst_Ser_AppType_NotFound", appTypeCode = c });
            return Results.Ok(new
            {
                row.Id, row.AppTypeCode, row.AppTypeName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapPost("/api/serapptypes", async (SerAppTypeMstDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            var code = (dto.AppTypeCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "AppTypeCode bắt buộc." });
            var name = (dto.AppTypeName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "AppTypeName bắt buộc." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0/1." });

            var existing = await db.SerAppTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppTypeCode == code);
            if (existing is not null)
                return Results.Conflict(new { error = "ErrHTC.MSG_WARNING_DUPLICATE_VALUE", message = "AppTypeCode đã tồn tại." });

            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? (partnerUserCode ?? "system").Trim();
            var now = DateTime.Now;
            var row = new SerAppTypeMst
            {
                OrgId = t.OrgId,
                AppTypeCode = code,
                AppTypeName = name,
                FlagActive = fa,
                CreatedDate = dto.CreatedDate ?? now,
                CreatedBy = dto.CreatedBy ?? actor,
                LogLUDateTime = dto.LogLUDateTime ?? now,
                LogLUBy = dto.LogLUBy ?? actor,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.SerAppTypeMsts.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.AppTypeCode, row.AppTypeName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt,
                isNew = true
            });
        }).RequireAuthorization();


        app.MapPut("/api/serapptypes/{code}", async (string code, SerAppTypeMstDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            var c = (code ?? "").Trim();
            var row = await db.SerAppTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppTypeCode == c);
            if (row is null && long.TryParse(c, out var idVal))
                row = await db.SerAppTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == idVal);
            if (row is null)
                return Results.NotFound(new { error = "ErrCarSv.Mst_Ser_AppType_NotFound", appTypeCode = c });

            var name = (dto.AppTypeName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "AppTypeName bắt buộc." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive.Trim() is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0/1." });

            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? (partnerUserCode ?? "system").Trim();
            var now = DateTime.Now;
            row.AppTypeName = name;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive.Trim();
            row.LogLUDateTime = now;
            row.LogLUBy = actor;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.AppTypeCode, row.AppTypeName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapPost("/api/serapptypes/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            var c = (code ?? "").Trim();
            var row = await db.SerAppTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppTypeCode == c);
            if (row is null && long.TryParse(c, out var idVal))
                row = await db.SerAppTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == idVal);
            if (row is null)
                return Results.NotFound(new { error = "ErrCarSv.Mst_Ser_AppType_NotFound", appTypeCode = c });

            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? (partnerUserCode ?? "system").Trim();
            var now = DateTime.Now;
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = now;
            row.LogLUBy = actor;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.AppTypeCode, row.FlagActive,
                row.LogLUDateTime, row.LogLUBy, row.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapDelete("/api/serapptypes/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim();
            var row = await db.SerAppTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppTypeCode == c);
            if (row is null && long.TryParse(c, out var idVal))
                row = await db.SerAppTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == idVal);
            if (row is null)
                return Results.NotFound(new { error = "ErrCarSv.Mst_Ser_AppType_NotFound", appTypeCode = c });

            db.SerAppTypeMsts.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();


        // ===== 🔴 #1059 MÀN CHƯA TỪNG PORT: `Mst_Staff` (danh mục nhân viên chung) =====
        app.MapGet("/api/mststaffs", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.MstStaffs.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.StaffCode.Contains(q!) || (x.StaffName != null && x.StaffName.Contains(q!)));
            var items = await qry.OrderBy(x => x.StaffCode).Take(500)
                .Select(x => new
                {
                    x.Id, x.StaffCode, x.StaffName, x.FlagActive,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/mststaffs/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var scode = (code ?? "").Trim();
            var row = await db.MstStaffs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StaffCode == scode);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstStaffNotFound", staffCode = scode });
            return Results.Ok(new
            {
                row.Id, row.StaffCode, row.StaffName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/mststaffs", async (MstStaffDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.StaffCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần StaffCode." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstStaffNotMatch", message = "FlagActive chỉ nhận 0/1." });
            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var row = await db.MstStaffs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StaffCode == code);
            var isNew = row is null;
            if (isNew)
            {
                row = new MstStaff
                {
                    OrgId = t.OrgId,
                    StaffCode = code,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? actor
                };
                db.MstStaffs.Add(row);
            }
            row!.StaffName = dto.StaffName;
            row.FlagActive = fa;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = actor;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.StaffCode, row.StaffName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, isNew
            });
        }).RequireAuthorization();


        app.MapPost("/api/mststaffs/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.MstStaffs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstStaffNotFound", id });
            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = actor;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.StaffCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/mststaffs/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var scode = (code ?? "").Trim();
            var row = await db.MstStaffs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StaffCode == scode);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstStaffNotFound", staffCode = scode });
            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = actor;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.StaffCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        // ===== Master kho dịch vụ (SerStock — port 1:1 FrmStockCreate/Search, TCMotor DMSCarSv) =====
        app.MapGet("/api/serstocks", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.SerStocks.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.StockNo.Contains(q!) || x.StockName!.Contains(q!));
            var items = await qry.OrderBy(x => x.StockNo).Take(500).Select(x => new { x.Id, x.StockNo, x.StockName, x.Contact, x.Address, x.Email, x.FlagActive,
                x.TelePhone, x.Fax, x.Mobi, x.Manager, x.Description, x.DealerCode, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt }).ToListAsync();   // #1347 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Chi tiết 1 kho dịch vụ theo mã kho
        app.MapGet("/api/serstocks/{stockNo}", async (string stockNo, AppDbContext db, ITenantContext t) =>
        {
            var no = (stockNo ?? "").Trim();
            var row = await db.SerStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockNo == no);
            if (row is null) return Results.NotFound(new { error = "Không tìm thấy kho.", code = "ErrCarSv.Ser_Inv_Stock_NotExist", stockNo = no });
            return Results.Ok(new
            {
                row.Id, row.StockNo, row.StockName, row.Contact, row.Address, row.Email, row.FlagActive,
                row.TelePhone, row.Fax, row.Mobi, row.Manager, row.Description, row.DealerCode,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapPost("/api/serstocks", async (SerStockDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var no = (dto.StockNo ?? "").Trim();
            if (string.IsNullOrWhiteSpace(no)) return Results.BadRequest(new { error = "Chưa nhập mã kho.", code = "ErrCarSv.Ser_Inv_Stock_NotExist" });
            if (!string.IsNullOrWhiteSpace(dto.Email) && !(dto.Email!.Contains('@') && dto.Email.Contains('.'))) return Results.BadRequest(new { error = "Email không hợp lệ.", code = "ErrHTC.CommonAppData_EmailInvalid" });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1") return Results.BadRequest(new { error = "Trạng thái hoạt động không hợp lệ.", code = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch" });
            var by1074 = (partnerUserCode ?? "system").Trim(); var now1074 = DateTime.Now;
            var row = await db.SerStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockNo == no);
            // #1074: SerStockCreate ghi VÔ ĐIỀU KIỆN 6 cột nghiệp vụ + 4 cột nhật ký (DealerCode/CreatedDate/
            // CreatedBy chỉ set lúc TẠO — Update không đụng lại).
            if (row is null) { row = new SerStock { OrgId = t.OrgId, StockNo = no, DealerCode = dto.DealerCode, CreatedDate = dto.CreatedDate ?? now1074, CreatedBy = dto.CreatedBy ?? by1074, CreatedAt = dto.CreatedAt ?? now1074, UpdatedAt = now1074 }; db.SerStocks.Add(row); }
            row.StockName = dto.StockName; row.Contact = dto.Contact; row.Address = dto.Address; row.Email = dto.Email; row.UpdatedAt = now1074;
            row.TelePhone = dto.TelePhone; row.Fax = dto.Fax; row.Mobi = dto.Mobi; row.Manager = dto.Manager; row.Description = dto.Description;
            row.LogLUDateTime = now1074; row.LogLUBy = by1074;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.StockNo, row.StockName, row.FlagActive, row.TelePhone, row.Fax, row.Mobi, row.Manager, row.Description, row.DealerCode, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #838 MÀN MỚI: SỬA / XOÁ KHO — `SerStock{Get,Create,Update,Delete}` (`Inventory.Master.cs`) =====
        // Bốn hàm, **cả bốn LIVE** qua web WS (Mini mới có `GET`/`POST /api/serstocks` + `/toggle`, port **từ FORM**):
        //   `:1483 Get`    md5 `3ee77869` (129 dòng, `Raise`=0)
        //   `:1622 Update` md5 `06c994ad` (148, `SaveData`=**3**) → guard `this.checkExistStockCode(...)`
        //   `:1779 Create` md5 `30ad7f6c` (147, `SaveData`=**3**) → **KHÔNG guard nào**
        //   `:1933 Delete` md5 `abeb16f7` (163, `Raise`=**2**)
        //   ⚠️ `Delete` là **hàm cuối file** (file 2104 dòng) ⇒ lại phải dùng nhánh dự phòng `E=$((L+1))` — bẫy **C0-310**
        //     vấp lần thứ **hai** (sau #832). **3B**: md5 `Delete` trên 150 = `abeb16f7` **KHỚP**.
        //
        // 🔴🔴🔴 **CẢ `Create` LẪN `Update` ĐỀU KHÔNG CHỐNG TRÙNG MÃ KHO**
        //   Áp **#403**, trích **trọn** danh sách region của `SerStockCreate`: `#region // temp` · `#region // Init:` ·
        //   `#region // Save data` · catch · finally — **không có `#region Check`**; `Raise`=0, `this.Check*`=0.
        //   Còn `SerStockUpdate` **có** gọi `checkExistStockCode`, nhưng mở helper ra thì nó tra
        //     `GetTableContents(…, "StockNo","=",strStockNo, "DealerCode","=",strDealerCode, "IsActive","=","1")`
        //     `if (dtStock == null || dtStock.Rows.Count == 0) throw … **Ser_Inv_Stock_NotExist**`
        //   ⇒ Nó là guard **"phải TỒN TẠI"** cho nhánh sửa, **KHÔNG** phải guard chống trùng.
        //   ⇒ **Không nhánh nào chặn tạo hai kho cùng `StockNo` trong một đại lý.**
        //   📌 **Đừng đọc vội thành "ngược chiều #818"**: ở #818 (`SerSupplier*`) Create **có** `checkExistSupplierCode`
        //     (ném khi **tìm thấy**) còn Update lọc sai phạm vi; ở #824 (`SerInsurance*`) **cả hai** đều có và nhất quán.
        //     Ở đây là trường hợp **thứ ba**: **cả hai đều thiếu**. ⇒ Ba màn master **trong cùng một file**
        //     `Inventory.Master.cs` + `Service.cs` có **ba mức bảo vệ khác nhau** cho cùng một loại nghiệp vụ.
        //
        // ⚪🔴 **NGHỊCH LÝ: `Delete` ĐƯỢC BẢO VỆ TỐT HƠN `Create`**
        //   `SerStockDelete` có **2** `Raise`: `Ser_Inv_Stock_**NotExist**` và
        //   `Ser_Inv_Stock_**NotDeleteOnlyOneStock**` — **không cho xoá kho cuối cùng** của đại lý.
        //   ⇒ Thuộc nhóm **9 mã `*NotDelete*`** đã đếm ở **#825** (các hàm `Delete` làm đúng).
        //   ⇒ Tức là: **xoá thì có hai lớp chặn, còn tạo thì không có lớp nào** — trái hẳn trực giác về rủi ro.
        //   Thân xoá: `delete from Ser_Inv_Stock …` chạy trên **ba** CSDL (`_dbMain` · `_dbWH` · `_dbDealer`, đều qua
        //   `ExecQuery` — lại đúng **#742**).
        // 📌 Mini: `PUT /api/serstocks/{stockNo}` và `DELETE /api/serstocks/{stockNo}` — **thêm** guard chống trùng mã
        //   (nguồn thiếu ở cả hai nhánh) và **giữ** guard "không xoá kho cuối cùng" của nguồn.
        app.MapPut("/api/serstocks/{stockNo}", async (string stockNo, SerStockDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var no = (stockNo ?? "").Trim();
            var row = await db.SerStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockNo == no);
            if (row is null) return Results.NotFound(new { error = "Không tìm thấy kho.", code = "ErrCarSv.Ser_Inv_Stock_NotExist", stockNo = no });
            var newNo = (dto.StockNo ?? no).Trim();
            if (!string.Equals(newNo, no, StringComparison.OrdinalIgnoreCase))
            {
                // Guard NGUON THIEU o ca hai nhanh — Mini them.
                var dup = await db.SerStocks.AnyAsync(x => x.OrgId == t.OrgId && x.Id != row.Id && x.StockNo == newNo);
                if (dup) return Results.Conflict(new { error = "Mã kho đã tồn tại.", code = "ErrCarSv.Ser_Inv_StockNoInLocation_Exist", stockNo = newNo, sourceHasNoSuchGuard = true });
                row.StockNo = newNo;
            }
            if (dto.StockName != null) row.StockName = dto.StockName;
            if (dto.Contact != null) row.Contact = dto.Contact;
            if (dto.Address != null) row.Address = dto.Address;
            // #1074: SerStockUpdate ghi lại Email/TelePhone/Fax/Mobi/Manager/Description + LogLU* — Email bị
            // bỏ sót ở port cũ dù DTO đã có sẵn field từ trước; DealerCode/Created* KHÔNG ghi lại (đúng nguồn).
            if (dto.Email != null) row.Email = dto.Email;
            if (dto.TelePhone != null) row.TelePhone = dto.TelePhone;
            if (dto.Fax != null) row.Fax = dto.Fax;
            if (dto.Mobi != null) row.Mobi = dto.Mobi;
            if (dto.Manager != null) row.Manager = dto.Manager;
            if (dto.Description != null) row.Description = dto.Description;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            row.UpdatedAt = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.StockNo, row.StockName, row.FlagActive, row.CreatedAt, row.UpdatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy,
                sourceNeitherBranchGuardsDuplicate = "NGUON: SerStockCreate KHONG co #region Check nao (trich TRON danh sach region theo #403: temp / Init / Save data / catch / finally), Raise=0, Check*=0. SerStockUpdate CO goi checkExistStockCode nhung helper do nem khi KHONG tim thay (Ser_Inv_Stock_NotExist) => guard PHAI TON TAI cho nhanh sua, KHONG phai chong trung => khong nhanh nao chan tao hai kho cung StockNo trong mot dai ly",
                threeMasterScreensThreeLevels = "KHONG doc voi thanh nguoc chieu #818: #818 (SerSupplier*) Create CO checkExistSupplierCode (nem khi TIM THAY) con Update loc sai pham vi; #824 (SerInsurance*) CA HAI deu co va nhat quan; day la truong hop THU BA — CA HAI deu thieu => ba man master co BA MUC BAO VE khac nhau cho cung mot loai nghiep vu",
            });
        }).RequireAuthorization();


        app.MapDelete("/api/serstocks/{stockNo}", async (string stockNo, AppDbContext db, ITenantContext t) =>
        {
            var no = (stockNo ?? "").Trim();
            var row = await db.SerStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockNo == no);
            if (row is null) return Results.NotFound(new { error = "Không tìm thấy kho.", code = "ErrCarSv.Ser_Inv_Stock_NotExist", stockNo = no });
            // Guard cua NGUON: Ser_Inv_Stock_NotDeleteOnlyOneStock — khong cho xoa kho CUOI CUNG.
            var total = await db.SerStocks.CountAsync(x => x.OrgId == t.OrgId);
            if (total <= 1)
            {
                return Results.Conflict(new { error = "Không thể xóa kho cuối cùng.", code = "ErrCarSv.Ser_Inv_Stock_NotDeleteOnlyOneStock",
                    message = "khong duoc xoa kho cuoi cung", remaining = total });
            }
            db.SerStocks.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                stockNo = no, remaining = total - 1,
                sourceDeleteIsBetterGuardedThanCreate = "NGHICH LY: SerStockDelete co HAI Raise (Ser_Inv_Stock_NotExist va Ser_Inv_Stock_NotDeleteOnlyOneStock — khong cho xoa kho CUOI CUNG cua dai ly) trong khi SerStockCreate khong co lop nao => XOA thi hai lop chan, TAO thi khong lop nao, trai han truc giac ve rui ro",
                deleteBelongsToNotDeleteFamily = "Ser_Inv_Stock_NotDeleteOnlyOneStock thuoc nhom 9 ma *NotDelete* da dem o #825 (cac ham Delete lam DUNG)",
                sourceDeletesThreeDatabases = "than xoa: delete from Ser_Inv_Stock ... chay tren BA CSDL (_dbMain, _dbWH, _dbDealer) deu qua ExecQuery — lai dung #742 (ExecQuery KHONG read-only)",
                lastFunctionInFileTrapAgain = "SerStockDelete la HAM CUOI FILE (file 2104 dong) => phai dung nhanh du phong E=L+1; bay C0-310 vap lan thu HAI sau #832",
                twoMachinesVerified = "md5 chuan hoa SerStockDelete tren may 150 = abeb16f7 KHOP laptop",
            });
        }).RequireAuthorization();


        app.MapPost("/api/serstocks/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var row = await db.SerStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "Không tìm thấy kho.", code = "ErrCarSv.Ser_Inv_Stock_NotExist", id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.StockNo, row.FlagActive, row.UpdatedAt, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/serstocks/{stockNo}/toggle", async (string stockNo, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var no = (stockNo ?? "").Trim();
            var row = await db.SerStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockNo == no);
            if (row is null) return Results.NotFound(new { error = "Không tìm thấy kho.", code = "ErrCarSv.Ser_Inv_Stock_NotExist", stockNo = no });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.StockNo, row.FlagActive, row.UpdatedAt, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        // ===== Master loại phụ tùng DV (SerPartType — port 1:1 FrmPartTypeCreate/Search, TCMotor DMSCarSv) =====
        // ===== 🔴🔴 #963 §12 `Ser_Mst_PartType_Get/_Create/_Update/_Delete` (LIVE cả hai máy, `BizCarSv.Master.cs:4400`) —
        //   ĐÃ CÓ ENDPOINT NHƯNG THIẾU BA CỘT NGUỒN DÙNG THẬT =====
        // Phát hiện qua #408 rồi #409 (route có sẵn nhưng không mang tên hàm nguồn nào, không đủ cột).
        // Nguồn bảng `Ser_MST_PartType` có `TypeCode` (mã nghiệp vụ, KHÁC `TypeName`) + `DealerCode` (phạm vi
        //   trùng lặp) + `CreatedDate`/`CreatedBy` — port cũ chỉ có `TypeName`+`FlagActive` ⇒ (a) không có mã
        //   nghiệp vụ để tra chéo màn khác dùng `TypeCode`; (b) trùng TÊN bị chặn TOÀN HỆ THỐNG thay vì CHỈ trong
        //   CÙNG đại lý (nguồn: `CheckExistTypePartName`/`CheckExistTypeCode` đều lọc `DealerCode`).
        // 🔴 BẤT ĐỐI XỨNG GUARD CÓ THẬT: `_Create` kiểm CẢ HAI (`CheckExistTypeCode` + `CheckExistTypePartName`);
        //   `_Update` CHỈ kiểm trùng TÊN (loại trừ chính nó, `CheckExistTypePartNameWhenUpdate`) — KHÔNG kiểm lại
        //   `TypeCode` ⇒ sửa có thể đổi `TypeCode` thành mã đã dùng bởi dòng khác mà không bị chặn. Giữ đúng.
        // 🔴 `_Delete` là XOÁ CỨNG theo khoá nội bộ (PartTypeID), KHÔNG có guard tham chiếu (không kiểm phụ tùng
        //   nào đang dùng loại này) — port giữ đúng, không tự thêm rào chắn nguồn không có.
        app.MapGet("/api/serparttypes", async (AppDbContext db, ITenantContext t, string? q, bool? all, string? dealerCode) =>
        {
            var qry = db.SerPartTypes.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(dealerCode)) qry = qry.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.TypeName.Contains(q!) || (x.TypeCode != null && x.TypeCode.Contains(q!)));
            var items = await qry.OrderBy(x => x.TypeName).Take(500)
                .Select(x => new { x.Id, x.TypeCode, x.TypeName, x.DealerCode, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt }).ToListAsync();   // #1274 #Round156 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/serparttypes/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var x = await db.SerPartTypes.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.Id == id);
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_PartType_NotFound", id });
            return Results.Ok(new
            {
                x.Id, x.TypeCode, x.TypeName, x.DealerCode, x.FlagActive,
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapPost("/api/serparttypes", async (long? id, SerPartTypeDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var name = (dto.TypeName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa nhập tên loại phụ tùng." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ được là 0 hoặc 1." });
            var dealerCode = string.IsNullOrWhiteSpace(dto.DealerCode) ? null : dto.DealerCode!.Trim();
            var typeCode = string.IsNullOrWhiteSpace(dto.TypeCode) ? null : dto.TypeCode!.Trim();
            var now = DateTime.Now;
            var who = (partnerUserCode ?? "system").Trim();

            SerPartType? row = id.HasValue
                ? await db.SerPartTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id.Value)
                : null;

            if (row is null)
            {
                // _Create: kiểm CẢ HAI, trong CÙNG đại lý.
                if (typeCode is not null && await db.SerPartTypes.AnyAsync(x => x.OrgId == t.OrgId && x.TypeCode == typeCode && x.DealerCode == dealerCode))
                    return Results.Conflict(new { error = "ErrCarSv.Ser_Mst_PartType_Exist", message = "Mã loại phụ tùng đã tồn tại ở đại lý này.", typeCode });
                if (await db.SerPartTypes.AnyAsync(x => x.OrgId == t.OrgId && x.TypeName == name && x.DealerCode == dealerCode))
                    return Results.Conflict(new { error = "ErrCarSv.Ser_Mst_PartType_Exist", message = "Tên loại phụ tùng đã tồn tại ở đại lý này.", name });
                // #1053: strPartnerUserCode thật của nguồn — sửa hằng "api" tự chế thành tham số theo đúng convention.
                row = new SerPartType
                {
                    OrgId = t.OrgId, TypeCode = typeCode, DealerCode = dealerCode, TypeName = name,
                    FlagActive = dto.FlagActive ?? "1",
                    CreatedDate = dto.CreatedDate ?? now, CreatedBy = dto.CreatedBy ?? who,
                    LogLUDateTime = dto.LogLUDateTime ?? now, LogLUBy = dto.LogLUBy ?? who,
                    CreatedAt = now, UpdatedAt = now
                };
                db.SerPartTypes.Add(row);
            }
            else
            {
                // _Update: CHỈ kiểm trùng TÊN (loại trừ chính nó) — KHÔNG kiểm lại TypeCode, đúng bất đối xứng nguồn.
                if (await db.SerPartTypes.AnyAsync(x => x.OrgId == t.OrgId && x.TypeName == name && x.DealerCode == dealerCode && x.Id != row.Id))
                    return Results.Conflict(new { error = "ErrCarSv.Ser_Mst_PartType_Exist", message = "Tên loại phụ tùng đã tồn tại ở đại lý này.", name });
                row.TypeCode = typeCode;
                row.DealerCode = dealerCode;
                row.TypeName = name;
                if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
                row.LogLUDateTime = dto.LogLUDateTime ?? now;
                row.LogLUBy = dto.LogLUBy ?? who;
                row.UpdatedAt = now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.TypeCode, row.TypeName, row.DealerCode, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt, updated = id.HasValue });
        }).RequireAuthorization();


        app.MapPost("/api/serparttypes/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var row = await db.SerPartTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_PartType_NotFound", id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/serparttypes/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.SerPartTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_PartType_NotFound", id });
            db.SerPartTypes.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id,
                noReferenceGuardNote = "Nguon Ser_Mst_PartType_Delete xoa CUNG khong kiem phu tung nao dang dung loai nay — giu dung, khong tu them rao chan." });
        }).RequireAuthorization();


        // ===== 🔴 #355 KHÁCH ĐỦ ĐIỀU KIỆN KHẢO SÁT J.D. POWER — `Ser_Customer_GetByJDPowerTerm` =====
        // (`BizCarSv.Service01.cs:16692`; WS `WSCarSv.asmx.cs` CÓ gọi ⇒ LIVE). MiniHTC trước nay mới port
        //   **master kỳ khảo sát** (CRUD), chưa có phần **dùng** cửa sổ kỳ để lọc lệnh.
        //
        // 🔴 LỖI TIỀM ẨN CỦA NGUỒN — cửa sổ kỳ lấy bằng **HAI truy vấn `TOP 1` ĐỘC LẬP, đều KHÔNG `order by`**:
        //   `AND RO.CheckInDate >= (SELECT TOP 1 JDPStartDate FROM JDP_Mst_JDPowerTerm WHERE FlagActive='1')`
        //   `AND RO.CheckInDate <= (SELECT TOP 1 JPDEndDate   FROM JDP_Mst_JDPowerTerm WHERE FlagActive='1')`
        //   ⇒ Nếu có **nhiều hơn một** kỳ đang hiệu lực thì ngày ĐẦU và ngày CUỐI có thể đến từ **HAI BẢN GHI
        //     KHÁC NHAU** — cửa sổ lai, không tương ứng kỳ nào cả. Nặng hơn "lấy dòng bất kỳ" thông thường.
        //   ⇒ Port đọc **MỘT** bản ghi kỳ (thứ tự xác định) cho cả hai đầu, và **báo cờ** khi >1 kỳ đang hiệu lực.
        // ⚠️ Chính tả nguồn: `JDPStartDate` nhưng `J**PD**EndDate` (đảo PD/DP) — giữ nguyên khi đối chiếu.
        //
        // Bộ lọc của nguồn:
        //   `RO.Status NOT IN ('CRE','PRT','HPA','NORE','REJ')` — **danh sách ĐEN**, mã lạ vẫn được tính
        //   `cus.IsActive = '1'` · `CheckInDate` trong cửa sổ kỳ
        //   `ltrim(rtrim(car.TradeMarkCode)) IN ('Hyundai','HYUNDAI')` — nguồn liệt kê **hai biến thể hoa/thường**
        //     vì đối chiếu chuỗi có phân biệt; port dùng so sánh không phân biệt hoa thường, kết quả bao trùm.
        // ⚠️ Nguồn trả `TOP 1` (cũng không `order by`) ⇒ "một khách bất kỳ đủ điều kiện". Port giữ 1 bản ghi
        //   nhưng sắp xếp xác định để gọi hai lần ra cùng kết quả.
        app.MapGet("/api/jdpowerterms/eligible", async (AppDbContext db, ITenantContext t,
            string? cusCode, string? dealerCode, string? roNo) =>
        {
            var terms = await db.JDPowerTerms.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.Id).AsNoTracking().ToListAsync();
            if (terms.Count == 0)
                return Results.BadRequest(new { error = "Chưa khai kỳ khảo sát J.D. Power nào đang hiệu lực." });

            var term = terms[0];
            if (term.StartDate is null || term.EndDate is null)
                return Results.BadRequest(new { error = "Kỳ khảo sát thiếu ngày bắt đầu hoặc ngày kết thúc.", term.JDPTermCode });

            // Danh sách ĐEN đúng nguồn — dùng mã của nguồn rồi đổi sang nhãn MiniHTC.
            var blocked = new[] { "Created", "PrintedQuote", "HasPart", "NotResponding", "Rejected" };

            var qy = from r in db.RepairOrders
                     join c in db.ServiceCustomers on r.CusName equals c.CusName
                     where r.OrgId == t.OrgId && c.OrgId == t.OrgId
                        && !blocked.Contains(r.Status)
                        && c.FlagActive == "1"
                        && r.CheckInDate != null
                        && r.CheckInDate >= term.StartDate && r.CheckInDate <= term.EndDate
                     select new { r.RONo, r.Status, r.CheckInDate, c.CusCode, c.CusName, c.DealerCode, r.Vin };

            if (!string.IsNullOrWhiteSpace(cusCode)) qy = qy.Where(x => x.CusCode == cusCode!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(roNo)) qy = qy.Where(x => x.RONo == roNo!.Trim().ToUpperInvariant());

            // Nguồn lọc hãng xe trên `Ser_Car.TradeMarkCode`; MiniHTC nối xe qua số khung của lệnh.
            var rows = await qy.OrderBy(x => x.RONo).Take(50).AsNoTracking().ToListAsync();
            var vins = rows.Select(x => x.Vin).ToList();
            var hyundaiVins = (await db.ServiceCars
                    .Where(c => c.OrgId == t.OrgId && c.FrameNo != null && vins.Contains(c.FrameNo))
                    .Select(c => new { c.FrameNo, c.TradeMark }).ToListAsync())
                .Where(c => string.Equals((c.TradeMark ?? "").Trim(), "Hyundai", StringComparison.OrdinalIgnoreCase))
                .Select(c => c.FrameNo).ToHashSet();
            var hit = rows.FirstOrDefault(x => x.Vin != null && hyundaiVins.Contains(x.Vin));

            return Results.Ok(new
            {
                term = new { term.JDPTermCode, term.JDPTermName, term.StartDate, term.EndDate },
                eligible = hit,
                found = hit is not null,
                // 🔴 Nguồn lấy ngày đầu/cuối bằng HAI `TOP 1` độc lập ⇒ nhiều kỳ hiệu lực thì cửa sổ có thể LAI.
                activeTermCount = terms.Count,
                mixedWindowRisk = terms.Count > 1,
                mixedWindowNote = terms.Count > 1
                    ? "Có " + terms.Count + " kỳ đang hiệu lực. Nguồn lấy JDPStartDate và JPDEndDate bằng hai TOP 1 "
                      + "ĐỘC LẬP không order by ⇒ cửa sổ của nguồn có thể ghép từ hai kỳ khác nhau. Web dùng MỘT kỳ."
                    : null,
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #757 `OSVeloca_Ser_Inv_StockIn_GetByStockInID_New20240606` — CỔNG ĐỒNG BỘ PHIẾU NHẬP SANG VELOCA =====
        // `BizCarSv.Inventory.StockIn.cs:9167-9628` md5 `2673a035` (442 dòng active). Một câu SQL dài chạy trên
        // **`_dbDealer`** (`_dbMain` = 0 lần), trả về **năm** bảng: `Mst_Inventory` · `Mst_Product` · `Mst_Customer` ·
        // `InvF_InventoryIn` · `InvF_InventoryInDtl` — tên bảng là **từ vựng của Veloca**, không phải của DMSCarSv.
        //
        // 🔴🔴 **BỘ LỌC CHỐNG ĐỒNG BỘ HAI LẦN NẰM NGAY Ở BẢNG TẠM ĐẦU TIÊN**
        //     `and (t.FlagSyncVeloca is null or t.FlagSyncVeloca = '0')`
        //     `-- 20240511. HuongTTT: Chỉ cho get thông tin những PN chưa đồng bộ (trước phục vụ test nên mở cho 1 PN
        //      được đồng bộ nhiều lần)` ← nguyên văn
        //   ⇒ Gọi lại cho một phiếu **đã đồng bộ** thì trả về **năm bảng RỖNG**, **không** báo lỗi.
        //   ⇒ Ngữ nghĩa ẩn mà bên gọi buộc phải biết: **rỗng = "đã đồng bộ rồi"**, không phải "không tìm thấy phiếu".
        //   Hai tình huống hoàn toàn khác nhau cho ra **cùng một phản hồi** — đúng họ #710/#743 (im lặng), nhưng ở đây
        //   là **cố ý** và có ghi chú ngày tháng, nên phải port kèm lời giải thích chứ không phải "sửa cho đúng".
        //
        // 🕓🕓 **HAI PHIÊN BẢN CỦA CÙNG `Table1` NẰM CẠNH NHAU, MỘT BỊ COMMENT — VÀ HAI GHI CHÚ CHỈ NGƯỢC NHAU**
        //   Khối A (bị comment, `----- Return Mst_Inventory: (Table1)`):
        //     `-- 20240401. HuongTTT: Code này là **đúng** nhưng để bởi vì hiện phần tạo PN đang để mã kho là null nên
        //      rem phần này lại. **Bao giờ PN truyền vào mã kho thì dùng đoạn này.**`
        //   Khối B (**đang chạy**, `--- Return Mst_Inventory: (Table1)`):
        //     `-- 20240401. HuongTTT: Code này xử lý cho trường hợp PN **không** truyền vào Mã kho -> **Sau khi NC cho
        //      PN truyền vào mã kho thì rem đoạn này lại.**`
        //   ⇒ Đây là **nợ đóng băng có điều kiện kích hoạt viết sẵn**: khi hệ cho phép phiếu nhập mang mã kho, phải
        //     **hoán đổi hai khối**. Không làm ⇒ `Mst_Inventory` tiếp tục dựng theo lối tạm.
        //   ⚪⚪ **KIỂM TRA ÂM TÍNH — TÔI SUÝT BÁO "LỆCH NHÃN NĂM BẢNG"**: thấy khối `Table1` bị comment trong khi
        //     `dsGetData.Tables[nIdxTable++].TableName = "Mst_Inventory"` vẫn gán đủ **năm** tên, phản xạ đầu tiên là
        //     "SQL trả 4 bảng mà gán 5 tên ⇒ lệch hết nhãn hoặc `IndexOutOfRange`". Grep `^-+ *Return` trong trọn hàm
        //     cho thấy có **HAI** khối `Return Mst_Inventory: (Table1)` — khối thứ hai **đang chạy** ⇒ vẫn đủ năm bảng.
        //     Đúng luật #719 lần thứ tư: **grep tìm bản đang chạy TRƯỚC khi báo lỗ hổng**.
        // ⚪ Guard: `CMyException.Raise` = 0 và `this.Check*` = 0 (luật #747) ⇒ không guard — nhưng hợp lý cho một hàm đọc
        //   mà điều kiện lọc đã nằm trong SQL.
        // 📌 Mini: `GET /api/osveloca/stockin/{stockInId}` giữ **đúng** bộ lọc `FlagSyncVeloca` và phân biệt rõ ba trạng thái
        //   (không tồn tại · đã đồng bộ · trả dữ liệu) — **khác nguồn CÓ CHỦ Ý** ở chỗ tách "đã đồng bộ" khỏi "rỗng".
        // ===== 🔴🔴🔴 #759 `OSVeloca_Ser_Inv_StockOut_GetByStockOutID_New20240606` — SONG SINH CỦA #757, NẶNG HƠN =====
        // `BizCarSv.Inventory.StockOut.cs:19346-20057` md5 `a2a55d60` (**682 dòng active**, gấp rưỡi bản nhập).
        // BƯỚC 3B: md5 file = `8e73ba77…` — **giống hệt máy 150**. Chạy trên `_dbDealer`, trả **SÁU** bảng
        // (`Mst_Inventory`/`Mst_Product`/`Mst_Customer`/`InvF_InventoryOut`/**`InvF_InventoryOutCover`**/`InvF_InventoryOutDtl`).
        // Hai đặc điểm đã ghi ở #757 lặp lại **y hệt**: guard `FlagSyncVeloca` (ghi chú `20240511. HuongTTT`, đổi "PN"→"PX")
        // và **hai phiên bản `Return Mst_Inventory`** (một comment, một chạy, hai ghi chú chỉ ngược nhau).
        //
        // 🔴 **HAI HÀM SINH ĐÔI ĐÁNH SỐ BẢNG LỆCH NHAU MỘT ĐƠN VỊ**: bản nhập (#757) chú thích `(Table1)`…`(Table5)`,
        //   bản xuất chú thích `(**Table0**)`…`(Table5)`. Cùng một tác giả, cùng một khuôn, hai hệ đánh số ⇒ ai đối chiếu
        //   tài liệu tích hợp giữa hai chiều nhập/xuất sẽ lệch đúng một bảng.
        //
        // 🔴🔴🔴 **BA `select top 1` KHÔNG `ORDER BY`, ĐỘC LẬP NHAU, LẤY BA CỘT TỪ BẢNG CHƯA GỘP**
        //   Bảng `InvF_InventoryOutCover` được dựng hai bước:
        //     `#tbl_..._Cover_**Filter**`  — **một dòng cho mỗi dòng chi tiết phiếu xuất** (`Ser_Inv_StockOutDetail`),
        //        nên **một mã phụ tùng có thể có NHIỀU dòng** (khác vị trí kho, khác `StockOutDetailIndex`, và giá có thể
        //        khác nhau vì `case when sisodro.PartID is not null then Factor*Price else sisod.Price end`).
        //     `#tbl_..._Cover_**GrpBy**` — `group by (IF_InvOutNo, ProductCodeRoot)` với `Sum(Qty)`, `Sum(ValOutAfterDesc)`, `Sum(ValVAT)`.
        //   Đến câu trả về, nguồn lấy `Qty`/`ValOutAfterDesc`/`ValVAT` từ **GrpBy** (đã tổng), nhưng lấy
        //     `VAT` · `UPOut` · `UnitCode` bằng **ba subquery `select top 1 … from #tbl_..._Cover_Filter`** — **bảng CHƯA gộp**,
        //     cả ba đều **không `ORDER BY`** và **độc lập với nhau**.
        //   ⇒ Hệ quả không phải "thứ tự không xác định" mà là **phá vỡ tính nhất quán của một hàng**:
        //     · `UPOut` là đơn giá của **một dòng bất kỳ**, còn `ValOutAfterDesc` là **tổng của cả nhóm**
        //       ⇒ đối tác **không thể kiểm `Qty × UPOut ≈ ValOutAfterDesc`** khi một mã có nhiều dòng khác giá;
        //     · `VAT` cũng lấy một dòng bất kỳ, trong khi `ValVAT` là tổng ⇒ hai dòng khác thuế suất là số không khớp;
        //     · ba subquery chạy độc lập ⇒ về lý thuyết có thể lấy từ **ba dòng khác nhau** của cùng nhóm.
        //   📌 Đây là biến thể nguy hiểm nhất của #415 gặp tới giờ: `top 1` không phải để "lấy dòng mới nhất" mà để
        //     **nhét một giá trị chi tiết vào một hàng đã tổng hợp**. Chỉ vô hại khi mọi dòng trong nhóm trùng giá/thuế/đơn vị.
        // 🔴 **HAI CỘT ĐÓNG CỨNG 0**: `, 0 UPOutDesc` và `, 0 UPInv` ⇒ đối tác Veloca luôn nhận **đơn giá sau giảm = 0**
        //   và **đơn giá tồn = 0**. Không có nhánh nào gán giá trị thật ở nơi khác.
        // ⚠️ `sisod.Quantity * sisod.Price * sisod.**VAT/100**` — nếu `VAT` là số nguyên thì đây là **chia nguyên** (#408).
        //   Nợ "VAT int-or-decimal" đã mở từ #705/#708 ⇒ **không mở nợ mới**, chỉ ghi thêm một điểm phát sinh.
        // 📌 Mini: `GET /api/osveloca/stockout/{stockOutId}` — tách rõ ba trạng thái như #757, và **tính `UPOut`/`VAT` từ
        //   chính nhóm đã gộp** thay vì bốc một dòng bất kỳ (khác nguồn CÓ CHỦ Ý, nêu ở cờ).
        app.MapGet("/api/osveloca/stockout/{stockOutId}", async (string stockOutId, AppDbContext db, ITenantContext t) =>
        {
            var id = stockOutId.Trim();
            var head = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == id);
            if (head is null) return Results.NotFound(new { stockOutId = id, note = "Nguồn KHÔNG phân biệt ca này với ca đã đồng bộ — cả hai đều trả rỗng." });
            var notSynced = string.IsNullOrEmpty(head.FlagSyncVeloca) || head.FlagSyncVeloca == "0";
            if (!notSynced)
                return Results.Ok(new { stockOutId = id, alreadySynced = true, tables = (object?)null,
                    sourceReturnsEmptyTablesHere = "nguon tra SAU bang RONG va KHONG bao loi" });
            var lines = await db.PartStockOutLines.Where(x => x.OrgId == t.OrgId && x.StockOutId == head.Id).AsNoTracking().ToListAsync();
            // Nguồn: Filter = 1 dòng/chi tiết; GrpBy = gộp theo (phiếu, mã PT). Mini gộp tương đương.
            var cover = lines.GroupBy(l => l.PartCode).Select(g =>
            {
                var qty = g.Sum(x => x.Quantity);
                var valAfterDesc = g.Sum(x => x.Quantity * ((x.RoPrice ?? 0m) > 0m ? (x.RoFactor ?? 1m) * (x.RoPrice ?? 0m) : (x.Price ?? 0m)));
                var valVat = g.Sum(x => x.Quantity * ((x.RoPrice ?? 0m) > 0m ? (x.RoFactor ?? 1m) * (x.RoPrice ?? 0m) : (x.Price ?? 0m)) * (x.VAT) / 100m);
                var distinctVat = g.Select(x => x.VAT).Distinct().Count();
                var distinctUnit = g.Select(x => x.UnitCode ?? "").Distinct().Count();
                return new
                {
                    productCodeRoot = g.Key, qty, valOutAfterDesc = valAfterDesc, valVAT = valVat,
                    valOutAfterVAT = valAfterDesc + valVat,
                    // KHÁC NGUỒN CÓ CHỦ Ý: đơn giá suy ra TỪ NHÓM ĐÃ GỘP, không bốc một dòng bất kỳ bằng top 1.
                    upOut = qty == 0m ? 0m : valAfterDesc / qty,
                    vat = distinctVat == 1 ? g.First().VAT : (decimal?)null,
                    unitCode = distinctUnit == 1 ? g.First().UnitCode : null,
                    rowsInGroup = g.Count(), vatIsAmbiguous = distinctVat > 1, unitIsAmbiguous = distinctUnit > 1,
                    upOutDesc = 0m, upInv = 0m,   // nguồn đóng cứng 0
                };
            }).ToList();
            return Results.Ok(new
            {
                stockOutId = id, alreadySynced = false,
                InvF_InventoryOut = new { head.StockOutNo, head.StockOutDate, head.WarehouseCode, head.DealerCode, head.CusID, head.Status },
                InvF_InventoryOutCover = cover,
                InvF_InventoryOutDtl = lines,
                sourceUsesThreeIndependentTop1 = "nguon lay VAT/UPOut/UnitCode bang BA subquery select top 1 khong ORDER BY tren bang CHUA GOP, trong khi Qty/ValOutAfterDesc/ValVAT lay tu bang DA GOP => Qty x UPOut co the KHONG bang ValOutAfterDesc",
                sourceHardcodesTwoZeroColumns = "0 UPOutDesc va 0 UPInv dong cung trong SQL",
                sourceTableNumberingOffByOne = "ban xuat chu thich (Table0)..(Table5) con ban nhap #757 chu thich (Table1)..(Table5) => lech mot bang khi doi chieu tai lieu hai chieu",
                miniDerivesUnitPriceFromGroup = "Mini tinh upOut = valOutAfterDesc / qty va bao vatIsAmbiguous/unitIsAmbiguous khi nhom co nhieu gia tri khac nhau",
                vatIntDivisionDebt = "nguon: Quantity * Price * VAT/100 — neu VAT la int thi la CHIA NGUYEN; no da mo tu #705/#708",
            });
        }).RequireAuthorization();

        app.MapGet("/api/osveloca/stockin/{stockInId}", async (string stockInId, AppDbContext db, ITenantContext t) =>
        {
            var id = stockInId.Trim();
            var head = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockInID == id);
            if (head is null) return Results.NotFound(new { stockInId = id, note = "Nguồn KHÔNG phân biệt được ca này với ca đã đồng bộ — cả hai đều trả rỗng." });
            // Nguồn: and (t.FlagSyncVeloca is null or t.FlagSyncVeloca = '0')
            var notSynced = string.IsNullOrEmpty(head.FlagSyncVeloca) || head.FlagSyncVeloca == "0";
            if (!notSynced)
                return Results.Ok(new
                {
                    stockInId = id, alreadySynced = true, tables = (object?)null,
                    sourceReturnsEmptyTablesHere = "nguon tra NAM bang RONG va KHONG bao loi => ben goi phai tu hieu rong = da dong bo",
                });
            var lines = await db.PartStockInLines.Where(x => x.OrgId == t.OrgId && x.StockInId == head.Id).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                stockInId = id, alreadySynced = false,
                InvF_InventoryIn = new { head.StockInNo, head.StockInDate, head.WarehouseCode, head.DealerCode, head.SupplierID, head.Status },
                InvF_InventoryInDtl = lines,
                sourceReadsOnDealerDbOnly = "nguon chay tren _dbDealer, _dbMain = 0 lan",
                sourceReturnsFiveVelocaTables = "Mst_Inventory / Mst_Product / Mst_Customer / InvF_InventoryIn / InvF_InventoryInDtl — tu vung cua Veloca, khong phai cua DMSCarSv",
                sourceHasTwoTable1Variants = "hai khoi Return Mst_Inventory (Table1): khoi bi comment la ban DUNG cho PN co ma kho, khoi dang chay la ban tam cho PN khong co ma kho; khi NC xong phai HOAN DOI hai khoi",
                sourceSyncGuardInFirstTempTable = "and (t.FlagSyncVeloca is null or t.FlagSyncVeloca = 0) — chong dong bo hai lan, ghi chu 20240511 HuongTTT",
            });
        }).RequireAuthorization();

        // ===== 🔴 #356 LỊCH CÔNG ĐOẠN CỦA LỆNH GỬI SANG VELOCA — `OSVeloca_Ser_RO_GetByROID` =====
        // (`BizCarSv.ZTemp.cs:15373`). Hệ **Veloca CHỈ có trên máy 150** (đúng cảnh báo 3B).
        // Toàn bộ dữ liệu **DẪN XUẤT**, không có bảng lưu riêng: loại công việc lấy từ dòng dịch vụ của lệnh,
        //   lịch công đoạn lấy từ **phân công công việc** (`Ser_AssignmentWork`).
        //
        // 🔴 GỘP 6 LOẠI THÀNH 3 khi báo sang Veloca (`case` trên `srsi.ROType`):
        //   `BDD → SCC` · `PDI → SCC` · `SPK → SCC` · `SCC → SCC` · `SCD → SCD` · `SCS → SCS`
        //   ⇒ Veloca chỉ biết **BA** nhóm; bốn loại công việc khác nhau bên trong đều hiện ra là **SCC**.
        //     Đừng dùng số liệu Veloca để đối chiếu KPI theo loại (#335 đếm đủ 6 loại) — hai bên khác hạt.
        // ⚠️ `case` **KHÔNG có `else`** ⇒ mã `ROType` lạ cho ra `GroupRepairType = NULL`, không phải bỏ dòng.
        //
        // ⚠️ MỐC THỜI GIAN đổi sang UTC bằng `DateAdd(hh, -7, …)` rồi `CONVERT(varchar, …, 20)`
        //   ⇒ **trừ cứng 7 giờ** (VN = UTC+7) và định dạng `yyyy-MM-dd HH:mm:ss`. Không dùng múi giờ hệ thống:
        //     máy chạy ở múi khác vẫn phải ra đúng con số này.
        //
        // 🔴 `top 1` KHÔNG `order by` ở nhánh "thay thế": dòng công đoạn có `GroupRepairType` **không nằm trong**
        //   bảng loại công việc của lệnh sẽ được thay bằng **một loại BẤT KỲ** trong tập còn lại của cùng lệnh
        //   (`select top 1 g.GroupRepairType … where g.RONoSys = t.RONoSys`).
        //   ⇒ Port chọn **xác định** (thứ tự bảng chữ cái) + trả cờ `replacedType` để chỗ nào lệch còn truy được.
        // ===== 🔴 #357 TIỀN THEO NGUỒN CHI TRẢ + CÔNG NỢ của lệnh (lát thứ hai của `OSVeloca_Ser_RO_GetByROID`) =====
        // Nguồn tách tiền từng dòng theo `ExpenseType` rồi cộng lại:
        //   `ROREPAIR`                      → `RepairAmountAfterVAT`        = `Factor×Price×Qty×(1+VAT%)`
        //   `ROINSURANCE` + `InsurancePrice > 0` → `PartialRepairAmountAfterVAT`   = **`InsurancePrice`**
        //                                     và `PartialInsuranceAmountAfterVAT` = **toàn dòng − InsurancePrice**
        //   `ROINSURANCE` + `InsurancePrice` rỗng/0 → `FullInsuranceAmountAfterVAT` = toàn dòng
        //   `ROWARRANTY` → `WarrantyAmountAfterVAT` · `LOCAL` → `LocalAmountAfterVAT`
        // Tổng: `RepairAmountAfterVAT = Σ(Repair + PartialRepair)` · `InsuranceAmountAfterVAT = Σ(PartialIns + FullIns)`
        //
        // ===== 🔴 #435 ĐÍNH CHÍNH + CHỐT #357: mâu thuẫn KHÔNG nằm giữa hai báo cáo, mà giữa **HAI HÀM SINH ĐÔI**
        //        trong CÙNG một file, cách nhau `700 dòng =====
        // Đọc lại **bí danh cột** (không đọc riêng biểu thức) ở `BizCarSv.ZTemp.cs`:
        //   · `OSVeloca_Ser_RO_Get` (`:15002`), quanh `:15199`:
        //       `PartialRepairAmountAfterVAT`    = **InsurancePrice**
        //       `PartialInsuranceAmountAfterVAT` = **toàn dòng − InsurancePrice**
        //   · `OSVeloca_Ser_RO_GetByROID` (`:15373`), quanh `:15938`:
        //       `PartialRepairAmountAfterVAT`    = **toàn dòng − InsurancePrice**
        //       `PartialInsuranceAmountAfterVAT` = **InsurancePrice**
        //   ⇒ **Cùng một điều kiện, cùng một cột, hai bí danh HOÁN ĐỔI cho nhau.** Với một dòng có
        //     `InsurancePrice = X` và tổng dòng `Y`: hàm này nói bảo hiểm chịu `X`, hàm kia nói bảo hiểm chịu `Y − X`.
        //     Hai hàm **không thể cùng đúng**.
        //
        // 🔴 **ĐÍNH CHÍNH ghi chú #357 của chính tôi**: nó mô tả `InsurancePrice` nằm ở phía **SỬA CHỮA** —
        //   điều đó đúng với `OSVeloca_Ser_RO_Get`, nhưng **hàm đang port ở đây là `_GetByROID`**, và ở hàm đó
        //   `InsurancePrice` nằm ở phía **BẢO HIỂM**. Tôi đã gán nhầm quy ước của hàm này cho hàm kia.
        //
        // 📌 **BA BẰNG CHỨNG ĐỘC LẬP đều nói `InsurancePrice` = phần BẢO HIỂM chịu**:
        //   ① `OSVeloca_Ser_RO_GetByROID` đặt nó vào `PartialInsuranceAmountAfterVAT`;
        //   ② `ProcessGetInsuranceDebit` (`BizCarSv.Service01.cs:11856` — hàm GHI CÔNG NỢ hãng bảo hiểm):
        //      `when rsi.InsurancePrice > 0 then InsurancePrice` … cộng vào `InsuranceAmount`;
        //   ③ **Nhãn trên giao diện**: `CAPTION_INSURANCE = "Giá bảo hiểm"` (`FrmQuotationApp.cs:68`,
        //      `FrmInvoice.cs:75`) — cột người dùng nhập chính là *giá bảo hiểm duyệt cho dòng đó*.
        //   ⇒ `OSVeloca_Ser_RO_Get` là **bản LẺ LOI**, nhiều khả năng là bên sai. Nhưng nó vẫn đang chạy,
        //     nên **KHÔNG tự sửa**: giữ đúng công thức của TỪNG hàm, và cờ dưới đây nay chỉ **đích danh hàm lệch**
        //     thay vì nói chung chung "hai báo cáo hiểu ngược nhau".
        //
        // 🔴 CÔNG THỨC CŨ BỊ COMMENT kèm ghi chú của chính tác giả:
        //   `//, (ServiceAmountAfterVAT + PartAmountAfterVAT - TotalDebitAmount) TotalValCusPmt -- 20231209. HuongTTT: Sai`
        //   Bản ĐANG CHẠY: `(RepairAmountAfterVAT - TotalCusDebitAmount) TotalValCusPmt`
        //   ⇒ Khác hai chỗ: dùng **RepairAmountAfterVAT** (không phải tổng dịch vụ+phụ tùng) và trừ **CHỈ nợ
        //     KHÁCH** (không phải tổng nợ). Port bản active (lệ "port dòng đang chạy, không port dòng comment").
        //
        // ⚠️ `Ser_CusDebit` của nguồn là **MỘT bảng** phân biệt bằng `DebitType` (**'1'** = nợ khách · **'2'** = nợ
        //   bảo hiểm — khớp hằng `TConst.SerDebitType.InsuranceDebit` tìm ở #342). MiniHTC tách thành **HAI**
        //   entity `CusDebit` và `InsDebit` ⇒ ở đây phải cộng từ hai nguồn mới ra đúng `TotalDebitAmount`.
        // ===== 🔴 #359 DÒNG CÔNG VIỆC CỦA BÁO GIÁ gửi Veloca (`Table 9` của `OSVeloca_Ser_RO_GetByROID`) =====
        // 🔴 ĐÍNH CHÍNH #356: ở **cấp DÒNG** Veloca nhận **ĐỦ SÁU** loại công việc, KHÔNG gộp:
        //   `BDD → BAODUONG` · `SCC → SUACHUA` · `SCD → SUACHUADONG` · `SCS → SUACHUASON`
        //   `PDI → PDI` · `SPK → PHUKIEN`
        //   Phép gộp 6→3 ở #356 **chỉ áp cho `Table 12` (loại công việc/lịch công đoạn)**. Hai cấp, hai hạt —
        //   nói "Veloca chỉ biết 3 nhóm" là **thiếu chính xác**; đúng là *lịch công đoạn* chỉ có 3 nhóm.
        //
        // Đối tượng chi trả: `ROWARRANTY → BAOHANH` · `ROINSURANCE → BAOHIEM` · `ROREPAIR → KHACHHANG`
        //   · `LOCAL → NOIBO`. Cả hai bảng mã đều **KHÔNG có nhánh `else`** ⇒ mã lạ ra NULL.
        //
        // 🔴 `Factor` MANG HAI NGHĨA tuỳ khoảng giá trị:
        //   `Factor ≤ 1`  ⇒ **hệ số CHIẾT KHẤU**: `UP = Price` (giá gốc), `DiscountRate = (1 − Factor)×100`
        //   `Factor > 1`  ⇒ **hệ số NHÂN GIÁ**:   `UP = Price × Factor`, `DiscountRate = 0`
        //   `Factor < 0`  ⇒ `DiscountRate = 0` (chặn âm)
        //   ⇒ Veloca nhận **giá GỐC + tỉ lệ chiết khấu**, không phải giá đã chiết khấu. Tiền thực vẫn là
        //     `Factor × Price` nên khớp công thức KPI (#336) — chỉ khác cách TRÌNH BÀY.
        //
        // ⚠️ CẶP COMMENT/ACTIVE: `ValInsAfterVATService` bản cũ (bị comment) tính
        //   `(Factor×Price)×(1+VAT) khi ExpenseType = ROINSURANCE`; bản **đang chạy** dùng
        //   `PartialInsuranceAmountAfterVAT + FullInsuranceAmountAfterVAT` — chính phép tách đã port ở #357.
        // ===== 🔴 #360 DÒNG PHỤ TÙNG của báo giá gửi Veloca (`Table 10`) =====
        // 🔴 `RepairType` của dòng PHỤ TÙNG **KHÔNG lấy từ chính dòng đó** mà từ **dòng DỊCH VỤ ĐẦU TIÊN**
        //   của lệnh — nguồn ghi rõ trong chú thích:
        //   `select top 1 (case … end) from Ser_ROServiceItems where t.ROID = srsi.ROID order by srsi.ItemID asc`
        //   `-- 20240521. HuongTTT: Lấy Loại sửa chữa đầu tiên của Dịch vụ`
        //   ⇒ Lệnh vừa có bảo dưỡng vừa có sửa chữa sơn thì **MỌI dòng phụ tùng** đều mang loại của dòng dịch vụ
        //     có `ItemID` nhỏ nhất. Đây là **đơn giản hoá có chủ đích của nguồn**, không phải lỗi — nhưng nếu bên
        //     Veloca thống kê phụ tùng theo loại sửa chữa thì số đó **không phản ánh phụ tùng thực dùng cho loại nào**.
        //   ✅ `top 1` này **CÓ `order by`** (khác 21 chỗ thiếu order by đã ghi ở sổ) ⇒ kết quả **xác định**.
        //
        // Khác dòng dịch vụ (#359): có thêm `Qty`, và **mọi công thức tiền đều nhân thêm `Quantity`**
        //   (`ValBeforeVATPart = Price × Factor × Quantity` …) — cùng lệ #337: phụ tùng có bốn thừa số.
        // `Factor` vẫn mang hai nghĩa như #359 (≤1 chiết khấu, >1 nhân giá).
        // ⚠️ Lại một CẶP COMMENT/ACTIVE: `ValInsAfterVATPart` bản cũ tính thẳng theo `ROINSURANCE`; bản đang
        //   chạy dùng `PartialInsuranceAmountAfterVAT + FullInsuranceAmountAfterVAT` (phép tách #357).
        // ===== 🔴 #361 KỸ THUẬT VIÊN của báo giá gửi Veloca (`Table 11`) =====
        // Hai dòng **bị comment kèm ngày** ở đây mang **quyết định tích hợp**, không phải rác:
        //   `--, sawe.EngineerID EngineerNo   --20241204. Không dùng mã hệ thống để đồng bộ`
        //     ⇒ **KHÔNG gửi mã nội bộ** (`EngineerID`) sang Veloca; phải gửi `EngineerNo` (mã nghiệp vụ).
        //     MiniHTC vốn đã lưu `EngineerNo` trên `SerAssignmentWorkEngineer` nên khớp sẵn.
        //   `--inner join Ser_ROServiceItemsEngineer srsie  -- 20240215.`
        //     ⇒ nguồn **ĐỔI BẢNG NGUỒN**: trước lấy KTV gán theo **dòng dịch vụ**, nay lấy KTV theo **PHÂN CÔNG**
        //       (`Ser_AssignmentWorkEngineer`), nối bằng `WorkType`. Port bảng nào là khác biệt thật về dữ liệu.
        //
        // 🔴 NỐI THEO `WorkType` ⇒ **TÍCH CHÉO**: một KTV được phân công loại SCC sẽ xuất hiện cạnh **MỌI** dòng
        //   dịch vụ có `WorkType = SCC`. Lệnh có 3 dòng SCC và 2 KTV SCC ⇒ **6 dòng**. Đây là ý đồ của nguồn
        //   (Veloca cần biết ai làm việc gì), nhưng **đừng đếm số dòng này ra "số KTV"**.
        // ⚠️ `WorkType` dùng ở đây là bản **ĐÃ GỘP 6→3** (`#tbl_Ser_ROServiceItems_WorkType`, chú thích 20240215)
        //   — cùng phép gộp của `Table 12`, KHÁC `RepairType` cấp dòng vốn giữ đủ 6 (#359).
        // ===== 🔴 #362 ĐẦU LỆNH gửi Veloca (`Table 8` — bảng trung tâm của `OSVeloca_Ser_RO_GetByROID`) =====
        // 🔴 `CustomerCode` — quyết định hợp nhất mã khách (`20240401`):
        //   `case when sc.SalesCusID is not null and sc.SalesCusID <> '' then sc.SalesCusID else CusID end`
        //   *"Dùng mã KH Sales để đồng bộ… Mục đích: 1 KH ở cả DMS và Veloca đều có 1 mã KH duy nhất"*
        //   ⇒ Dùng thẳng `CusID` là **tạo trùng khách bên Veloca**. Đã thêm cột `SalesCusID` (§12).
        // 🔴 `InsCode` (`20240205`): đổi từ `sr.InsNo` (số bảo hiểm trên **LỆNH**) sang `scar.InsNo` (trên **XE**).
        //   Lại một cặp comment/active đổi **nguồn dữ liệu**, không phải dọn code.
        // ⚠️ `TotalValAfterVATRO` (`20240124`): bản cũ **trừ** `AmountDiscountOther`, bản đang chạy **KHÔNG trừ**.
        //   Giảm trừ đó chỉ vào `TotalValEnd` và `TotalValCusROAfterVAT`.
        // 🔴 MIỄN THƯỜNG (`InsuranceDeductible`) là phần **KHÁCH chịu**:
        //   `TotalValCusROAfterVAT = RepairAmountAfterVAT + InsuranceDeductible − AmountDiscountOther − AmountFromMC`
        //   `TotalValInsROAfterVAT = InsuranceAmountAfterVAT − InsuranceDeductible` — **khớp đúng** công thức ghi
        //   công nợ bảo hiểm ở #342 (nợ = tiền bảo hiểm − miễn thường).
        // ⚠️ `FinishDTimeUTC` lấy `sr.FinishedDate` = lúc **SỬA XONG** (xem #340), KHÔNG phải lúc giao xe.
        // ⚠️ `CusPmtDateUTC` và `PaidDTimeUTC` **cùng lấy** `PaidCreatedDate` — nguồn trả hai tên cho một mốc.
        // ⚠️ `FlagRetry = sr.IsReRepair` — chính cột port ở #343; nếu không vá lượt đó thì trường này luôn rỗng.
        // ===== 🔴 #363 CHĂM SÓC 72h + NHẮC BẢO DƯỠNG gửi Veloca (`Table 18` & `Table 19`) =====
        // 🔴 HAI BẢNG MÃ TRẠNG THÁI KHÁC NHAU cho **cùng ba trạng thái** — trong cùng một API:
        //   `Table 18` (chăm sóc 72h) dùng mã CHỮ:  `PEND → PENDING` · `CINFB → CONTACTED`
        //                                            `CIFB → CONTACTED` · `REJ → CANCEL`
        //   `Table 19` (nhắc bảo dưỡng) dùng mã SỐ: `'0' → PENDING` · `'1' → CONTACTED` · `'2' → CANCEL`
        //   ⇒ Đừng dùng chung một hàm đổi mã cho hai bảng.
        // 🔴 `CINFB` và `CIFB` (đã liên hệ CÓ / KHÔNG phản hồi) **gộp làm một** `CONTACTED`
        //   ⇒ bên Veloca **không phân biệt được** khách có phản hồi hay không.
        // 🔴 Trường tên `ContactDateUTC`/`ContactDTimeUTC` **KHÔNG hề đổi sang UTC**: nguồn gán thẳng
        //   `scc.ContactDate`, khác hẳn các mốc khác vốn dùng `DateAdd(hh, -7, …)` (#356).
        //   ⇒ **Tên trường nói dối**: hậu tố `UTC` nhưng giá trị là giờ ĐỊA PHƯƠNG. Giữ 1:1 và báo cờ,
        //     vì "sửa cho đúng tên" sẽ lệch 7 giờ so với dữ liệu Veloca đang có.
        // ⚠️ Nguồn trả **hai tên cho một giá trị** ở cả hai bảng (`ContactDateUTC` = `ContactDTimeUTC`;
        //   `Note` = `CusCare72hRemark`) — cùng thói quen đã thấy ở `Table 8` (#362).
        // ⚠️ Chính tả nguồn: `CusCare72hSatus` (thiếu chữ "t"). Giữ nguyên tên trường theo nguồn.
        // ===== 🔴 #364 CỤM BẢO HIỂM gửi Veloca (`Table 15/16/17`) =====
        // 🔴 `Table 15`: **hãng bảo hiểm được gửi sang Veloca NHƯ MỘT KHÁCH HÀNG** — các trường đều mang tiền tố
        //   `Customer*` (`CustomerCode = InsNo`, `CustomerName = InsVieName`…) và `CustomerGender` đóng cứng
        //   **`'TOCHUC'`** (tổ chức). ⇒ Bên Veloca, hãng bảo hiểm nằm chung danh mục KHÁCH HÀNG, không phải
        //   danh mục riêng. Đừng port thành một master tách biệt.
        // ⚠️ Nguồn đóng cứng RỖNG/NULL **không nhất quán trong cùng một câu lệnh**:
        //   `CustomerMobilePhone = ''` · `ContactPhone = ''` nhưng `CustomerDateOfBirth = null` ·
        //   `ContactName = null` · `ContactEmail = null`. Giữ đúng từng loại — chuỗi rỗng và NULL khác nhau
        //   ở phía nhận.
        //
        // `Table 16` (hợp đồng bảo hiểm) và `Table 17` (ghép HĐBH–hãng–xe) **cùng dùng lại quy tắc hợp nhất mã
        //   khách `SalesCusID`** của #362 (chú thích `20240401`) ⇒ ba bảng, một quy tắc; sửa một chỗ phải sửa cả ba.
        // ⚠️ `Table 16` trả **BA TÊN cho MỘT giá trị**: `InsContractNoSys` = `InsContractNo` = `SealNo`
        //   (đều là `sc.InsContractNo`) — mức trùng lặp cao hơn cả `Table 8`/`Table 18` (hai tên).
        // Bộ lọc chung của 16/17: `InsContractNo is not null and <> ''` ⇒ xe chưa có số hợp đồng thì **không gửi**.
        // ===== 🔴 #365 MASTER XE + KHÁCH + MAP gửi Veloca (`Table 4/5/6`) =====
        // 🔴 `ContactPhone` — **WORKAROUND cho ràng buộc của HỆ NHẬN**:
        //   `case when sc.ContMobile = sc.Mobile then '' else sc.ContMobile end`
        //   `-- 20240203. HuongTTT: Vì luật check trùng sdt ở CustomerCenter`
        //   ⇒ SĐT người liên hệ **TRÙNG** SĐT khách thì gửi **RỖNG**, vì bên CustomerCenter có luật chống
        //     trùng số điện thoại. Bỏ qua bước này ⇒ **bản ghi bị hệ nhận từ chối**. Rất dễ port sót vì
        //     nhìn vào chỉ thấy "gán ContMobile".
        // 🔴 `CustomerGender`: `Sex = '0' → FEMALE` · `'1' → MALE` · **else `OTHER`** — bảng mã này CÓ nhánh
        //   `else` (khác các bảng mã khác trong cùng API vốn ra NULL). ⇒ Nay đã biết nghĩa của guard giới tính
        //   ở #332 (chỉ nhận rỗng/"0"/"1"): **1 = NAM, 0 = NỮ**.
        // 🔴 `CustomerType` (`20240206`): `CusTypeID` rỗng/null **HOẶC** loại người = cá nhân ⇒ `CANHAN`, còn lại
        //   `TOCHUC` — **thiếu thông tin cũng thành CÁ NHÂN**, không phải để trống.
        // ⚠️ `BHInvoiceCTMCode = 'HTV'` đóng cứng (`20240220`: *"Xe con mặc định đơn vị bảo hành mã là HTV"*).
        // ⚠️ `BankCode` và `BankName` **cùng lấy** `sc.Bank` — lại hai tên một giá trị (#362/#363/#364).
        // ⚠️ `CustomerPhoneNo = Isnull(Tel, '')` ⇒ NULL hoá **chuỗi rỗng**, trong khi `CustomerMobilePhone`
        //   giữ nguyên NULL. Cùng câu lệnh, hai cách xử lý NULL (cùng lệ #364).
        // ⚠️ `Table 4`: `ProductGrpCode` = `'OTHER'` khi `ModelID` null **hoặc bằng 0**; `WarrantyDate` lấy
        //   `WarrantyRegistrationDate` — chính cột đã vá ở #334, không có nó thì trường này luôn rỗng.
        // 📌 Quy tắc mã khách `SalesCusID` (#362) xuất hiện ở **bốn** bảng: 5 · 6 · 8 · 16/17.
        // ===== 🔴 #366 DANH MỤC gửi kèm lệnh sang Veloca (`Table 0/1/2/3`) =====
        // Nguồn gửi **danh mục ĐI KÈM từng lệnh** (không phải đồng bộ master toàn bộ): chỉ hiệu xe/model/khoang/KTV
        //   **liên quan tới lệnh đó**. ⇒ Veloca tự dựng danh mục từ dữ liệu đi kèm, nên **thiếu một dòng danh mục
        //   là hỏng bản ghi tham chiếu tới nó**.
        //
        // 🔴 `Table 1` (model) là **UNION BA NHÁNH**, không phải một truy vấn:
        //   (1) model của **XE**  (2) model của **LỆNH** — hai chỗ có thể KHÁC nhau nên phải lấy cả hai
        //   (3) một dòng **`'OTHER'` tự sinh**, chỉ khi `ModelID` của xe `null` hoặc `= 0`
        //   ⇒ Nhánh (3) tồn tại để khớp với `ProductGrpCode = 'OTHER'` mà `Table 4` gán cho xe không có model
        //     (#365). **Bỏ nhánh này ⇒ Veloca nhận xe trỏ tới nhóm sản phẩm KHÔNG TỒN TẠI.**
        // ⚠️ `ProductGrpCode` = `ProductGrpBUCode` (cùng `ModelID`) và `ProductGrpName` = `ProductGrpDesc`
        //   (cùng `ModelName`) — hai cặp "hai tên một giá trị" nữa. `ProductGrpBUPattern` = `ModelID + '%'`
        //   (mẫu LIKE, không phải mã).
        //
        // 🔴 `Table 2` (khoang): `CavityType` đổi sang **mã có cấu trúc của Veloca**:
        //   `BDN → CABTYPNO.A01.00001` · `SCC → …00002` · `KHAC → …00003`
        //   `KD → …00004` · `KS → …00005` · `BS → …00006`
        //   ⇒ Không gửi mã nội bộ; Veloca có danh mục loại khoang riêng đánh số sẵn.
        // ⚠️ `Table 3` (KTV): dùng `EngineerNo` (quyết định `20241204`, cùng #361) và **`Remark` cũng gán
        //   `EngineerNo`** — trùng giá trị với chính khoá, giữ 1:1.
        // ===== 🔴 #367 DANH MỤC SẢN PHẨM + KHUYẾN MẠI gửi Veloca (`Table 7` & `Table 20`) — HAI BẢNG CUỐI =====
        // 🔴 `Table 7` (`Ser_Mst_Part` — tên bảng nói "phụ tùng") thực ra là **UNION phụ tùng + dịch vụ vào MỘT
        //   danh mục SẢN PHẨM duy nhất**, phân biệt bằng `ProductType`: `'PRODUCT'` / `'SERVICE'`.
        //   ⇒ Bên Veloca **không có danh mục dịch vụ riêng**; port thành hai master tách biệt là sai mô hình.
        //   ⚠️ Đơn vị tính của nhánh dịch vụ đóng cứng `N'Lần'` (dịch vụ không có cột đơn vị).
        // 🔴 `ProductNameEN` **KHÔNG phải tên tiếng Anh** — cả hai nhánh đều gán **MÃ** (`PartCode` / `SerCode`),
        //   và `Remark` gán **lại chính mã đó**. Tên trường nói dối lần nữa (cùng lệ `…UTC` ở #363):
        //   "sửa cho đúng nghĩa" bằng cách đưa tên tiếng Anh thật vào sẽ lệch dữ liệu Veloca đang có.
        //   ⇒ Một dòng gửi đi mang mã ở BA ô: `ProductCodeUser` · `ProductNameEN` · `Remark`.
        // 🔴 `Table 20` (`Ser_Campaign`) đọc từ **CSDL CommonCenter** (`[@strDBName_CommonCenter]`), không phải DB
        //   đại lý — khuyến mại là danh mục DÙNG CHUNG toàn hệ. Lọc `CamID is not null and CamID <> ''` trên
        //   **cả dòng dịch vụ lẫn dòng phụ tùng** (UNION hai nhánh, `distinct`).
        //   ⇒ §12: đã thêm cột `CamID` vào CẢ HAI bảng dòng RO — trước lượt này MiniHTC không có ô nào ghi mã
        //     khuyến mại, nên bảng 20 gửi sang Veloca sẽ **luôn rỗng mà không báo lỗi**.
        // ⚠️ `EffDateEnd` lấy `FinishedDate` của chiến dịch (ngày KẾT THÚC chương trình) — trùng TÊN cột với
        //   `FinishedDate` của LỆNH SỬA CHỮA vốn là "lúc sửa xong" (#340/#362). Cùng tên, hai nghĩa, hai bảng.
        app.MapGet("/api/osveloca/ro/{roNo}/products", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (r is null) return Results.NotFound(new { roNo });

            var partCodes = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && p.RoId == r.Id)
                .Select(p => p.PartCode).Distinct().ToListAsync();
            var serCodes = await db.RoServiceItems.Where(s => s.OrgId == t.OrgId && s.RoId == r.Id)
                .Select(s => s.SerCode).Distinct().ToListAsync();

            // Nhánh PRODUCT — phụ tùng. Mã nằm ở BA ô, đúng nguồn.
            var products = (await db.ServiceParts.Where(x => x.OrgId == t.OrgId && partCodes.Contains(x.PartCode)).AsNoTracking().ToListAsync())
                .Select(x => new
                {
                    roNo, x.DealerCode,
                    productCodeUser = x.PartCode,
                    productType = "PRODUCT",
                    productName = x.PartName,
                    productNameEN = x.PartCode,      // ⚠️ là MÃ, không phải tên tiếng Anh
                    productBarCode = x.PartID,
                    unitCode = x.Unit,
                    remark = x.PartCode,             // ⚠️ lại là MÃ
                }).ToList<object>();

            // Nhánh SERVICE — dịch vụ, đơn vị đóng cứng "Lần".
            var services = (await db.ServiceItemMsts.Where(x => x.OrgId == t.OrgId && serCodes.Contains(x.SerCode)).AsNoTracking().ToListAsync())
                .Select(x => new
                {
                    roNo, x.DealerCode,
                    productCodeUser = x.SerCode,
                    productType = "SERVICE",
                    productName = x.SerName,
                    productNameEN = x.SerCode,
                    productBarCode = x.Id.ToString(),
                    unitCode = "Lần",                // nguồn đóng cứng
                    remark = x.SerCode,
                }).ToList<object>();

            var all = products.Concat(services).ToList();
            var foundPart = products.Count; var foundSer = services.Count;

            return Results.Ok(new
            {
                roNo, count = all.Count, products = all,
                oneCatalogNote = "Veloca dùng MỘT danh mục sản phẩm chung; phụ tùng và dịch vụ phân biệt bằng ProductType.",
                codeInThreeFieldsNote = "ProductCodeUser = ProductNameEN = Remark (đều là MÃ). Tên trường ProductNameEN nói dối.",
                // Thiếu một dòng danh mục ⇒ Veloca có dòng RO trỏ tới sản phẩm không tồn tại (cùng lệ #366).
                missingPartCodes = partCodes.Except(products.Select(p => (string)p.GetType().GetProperty("productCodeUser")!.GetValue(p)!)).ToList(),
                missingSerCodes = serCodes.Except(services.Select(s => (string)s.GetType().GetProperty("productCodeUser")!.GetValue(s)!)).ToList(),
                joinedByCodeNote = "Nguồn ghép theo PartID/SerID; MiniHTC lưu MÃ trên dòng RO nên ghép theo mã.",
                serviceBarCodeNote = foundSer == 0 ? null
                    : "ProductBarCode của dịch vụ dùng khoá nội bộ (MiniHTC chưa có cột SerID riêng).",
                resolved = new { parts = foundPart, services = foundSer },
            });
        }).RequireAuthorization();


        // Khuyến mại (Table 20) — danh mục DÙNG CHUNG, nguồn đọc từ CSDL CommonCenter.
        app.MapGet("/api/osveloca/ro/{roNo}/campaigns", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (r is null) return Results.NotFound(new { roNo });

            // UNION hai nhánh: mã khuyến mại trên dòng DỊCH VỤ và trên dòng PHỤ TÙNG.
            var fromSvc = await db.RoServiceItems.Where(s => s.OrgId == t.OrgId && s.RoId == r.Id && s.CamID != null && s.CamID != "")
                .Select(s => s.CamID!).ToListAsync();
            var fromPrt = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && p.RoId == r.Id && p.CamID != null && p.CamID != "")
                .Select(p => p.CamID!).ToListAsync();
            var camIds = fromSvc.Concat(fromPrt).Distinct().ToList();

            var cams = await db.Campaigns.Where(c => c.OrgId == t.OrgId && camIds.Contains(c.CamNo))
                .Select(c => new
                {
                    prmCode = c.CamNo,
                    prmName = c.CamName,
                    prmDescription = c.Content,
                    effDateStart = c.StartDate,
                    effDateEnd = c.FinishDate,   // ngày KẾT THÚC chiến dịch — KHÁC FinishedDate của lệnh (#340)
                }).ToListAsync();

            return Results.Ok(new
            {
                roNo, count = cams.Count, campaigns = cams,
                sourceNote = "Nguồn đọc chiến dịch từ CSDL CommonCenter — danh mục dùng chung, không thuộc DB đại lý.",
                fromServiceLines = fromSvc.Distinct().Count(), fromPartLines = fromPrt.Distinct().Count(),
                missingCamIds = camIds.Except(cams.Select(c => c.prmCode)).ToList(),
                effDateEndNote = "EffDateEnd = FinishedDate của CHIẾN DỊCH; đừng nhầm với FinishedDate của lệnh (= lúc sửa xong).",
            });
        }).RequireAuthorization();


        app.MapGet("/api/osveloca/ro/{roNo}/catalogs", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (r is null) return Results.NotFound(new { roNo });

            var car = r.Vin == null ? null
                : await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.FrameNo == r.Vin);

            // Table 0 — hiệu xe của lệnh.
            var brandCode = car?.TradeMark ?? r.TradeMarkCode;
            var brands = brandCode == null ? new List<object>()
                // ServiceTradeMark cua MiniHTC KHONG co DealerCode (nguon Table 0 co) => lay cua LENH.
                : (await db.ServiceTradeMarks.Where(x => x.OrgId == t.OrgId && x.TradeMarkCode == brandCode)
                    .Select(x => new { brandCode = x.TradeMarkCode, dealerCode = r.DealerCode, brandName = x.TradeMarkName })
                    .ToListAsync()).Cast<object>().ToList();

            // Table 1 — model: UNION ba nhánh (model của XE, model của LỆNH, và dòng OTHER tự sinh).
            var modelCodes = new List<string>();
            if (!string.IsNullOrWhiteSpace(car?.ModelCode)) modelCodes.Add(car!.ModelCode!);
            if (!string.IsNullOrWhiteSpace(r.ModelID)) modelCodes.Add(r.ModelID!);
            modelCodes = modelCodes.Distinct().ToList();

            var models = (await db.ServiceModels.Where(m => m.OrgId == t.OrgId && modelCodes.Contains(m.ModelCode))
                    .Select(m => new { m.ModelCode, m.ModelName, m.TradeMarkCode }).ToListAsync())
                .Select(m => new
                {
                    productGrpCode = m.ModelCode, productGrpBUCode = m.ModelCode,
                    productGrpBUPattern = m.ModelCode + "%",
                    dealerCode = r.DealerCode, brandCode = m.TradeMarkCode,
                    productGrpName = m.ModelName, productGrpDesc = m.ModelName,
                    synthetic = false,
                }).ToList();

            // Nhánh (3): xe KHÔNG có model ⇒ tự sinh dòng OTHER để khớp ProductGrpCode = "OTHER" ở Table 4.
            var carHasNoModel = string.IsNullOrWhiteSpace(car?.ModelCode) || car!.ModelCode == "0";
            if (carHasNoModel && car is not null)
                models.Add(new
                {
                    productGrpCode = "OTHER", productGrpBUCode = "OTHER",
                    productGrpBUPattern = "OTHER%",
                    dealerCode = car.DealerCode, brandCode = car.TradeMark,
                    productGrpName = "OTHER", productGrpDesc = "OTHER",
                    synthetic = true,
                });

            // Table 2 — khoang của các công đoạn trong lệnh; CavityType đổi sang mã có cấu trúc của Veloca.
            static string? CabinTypeOf(string? ct) => ct switch
            {
                "BDN" => "CABTYPNO.A01.00001", "SCC" => "CABTYPNO.A01.00002",
                "KHAC" => "CABTYPNO.A01.00003", "KD" => "CABTYPNO.A01.00004",
                "KS" => "CABTYPNO.A01.00005", "BS" => "CABTYPNO.A01.00006",
                _ => null,
            };
            var aw = await db.SerAssignmentWorks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            var cavityIds = aw is null ? new List<string>()
                : (await db.SerAssignmentWorkStages.Where(s => s.OrgId == t.OrgId && s.AssignmentWorkId == aw.Id)
                    .Select(s => s.CavityId).ToListAsync()).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var cavities = (await db.Cavities.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(c => cavityIds.Contains(c.Id.ToString()))
                .Select(c => new
                {
                    repairCabinCode = c.CavityNo, c.DealerCode,
                    repairCabinName = c.CavityName, description = c.Note,
                    repairCabinTypeCode = CabinTypeOf(c.CavityType),
                    sourceCavityType = c.CavityType,
                }).ToList();

            // Table 3 — KTV được phân công trong lệnh. Gửi EngineerNo (không phải mã nội bộ).
            var engNos = aw is null ? new List<string>()
                : await db.SerAssignmentWorkEngineers.Where(e => e.OrgId == t.OrgId && e.AssignmentWorkId == aw.Id)
                    .Select(e => e.EngineerNo).Distinct().ToListAsync();
            var engineers = await db.ServiceEngineers.Where(e => e.OrgId == t.OrgId && engNos.Contains(e.EngineerNo))
                .Select(e => new { e.EngineerNo, e.DealerCode, remark = e.EngineerNo, e.EngineerName })
                .ToListAsync();

            return Results.Ok(new
            {
                roNo, brands, models, cavities, engineers,
                syntheticOtherModel = carHasNoModel,
                syntheticOtherNote = carHasNoModel
                    ? "Xe không có model ⇒ tự sinh dòng nhóm sản phẩm OTHER; bỏ dòng này thì xe trỏ tới nhóm KHÔNG TỒN TẠI."
                    : null,
                unmappedCavityTypes = cavities.Where(c => c.repairCabinTypeCode is null)
                    .Select(c => c.sourceCavityType).Distinct().ToList(),
                catalogScopeNote = "Danh mục gửi ĐI KÈM lệnh (chỉ phần liên quan), không phải đồng bộ master toàn bộ.",
            });
        }).RequireAuthorization();
    }
}

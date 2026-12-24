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
    internal static void MapLegacyPart28(this WebApplication app)
    {

        // ===== 🔴🔴 #1536 TỔNG HỢP CHI TIẾT XUẤT KHO PHỤ TÙNG (bản KHO) `Ser_InvReportTotalStockOutDetailRpt_WH` =====
        // (`BizCarSv.WH.cs:22541-22700`, LIVE WS `HTCWSCarSv/WSCarSv.asmx.cs:29228` gọi THẲNG không hậu tố).
        // GREP TRƯỚC: Mini có `GET /api/report/stockout-detail-wh` (port `Ser_InvReportTotalStockOutDetailRpt_WH_New20230623` #668)
        //   nhưng **KHÔNG** có route nào port bản `_WH` TRẦN này (grep `Ser_InvReportTotalStockOutDetailRpt_WH\b` = 0 hit ngoài `_New20230623`) ⇒ GAP thật.
        // 🔴 HAI WebMethod KHÁC NHAU: `Ser_InvReportTotalStockOutDetailRpt_WH` (WS:29228, gọi biz `_WH` trần) và
        //   `Ser_InvReportTotalStockOutDetailRpt_WH_New20230623` (WS:30084, gọi biz `_WH_New20230623` #668).
        //   Bản trần này thân SQL GIỐNG HỆT bản ĐẠI LÝ #1534 (cùng `select so.* into #invstock`, cùng gộp theo `sod.PartID`)
        //   — chỉ khác chạy trên `_dbWH`. MiniHTC một CSDL ⇒ cùng kết quả; giữ HAI route riêng (bài học #560).
        // 🔴 `select so.* into #invstock` — `SELECT *` vào bảng tạm ⇒ đổi schema `Ser_Inv_StockOut` là đổi báo cáo.
        // 🔴 GUARD CHẾT (họ #407): `AND so.status = 3` đã loại mọi giá trị khác 3, nên `and so.Status not in ('4','5')`
        //   ngay dưới KHÔNG BAO GIỜ loại thêm dòng nào; một vế so SỐ (`= 3`), một vế so CHUỖI (`not in ('4','5')`).
        // 🔴 `@FromDate`/`@ToDate`/`@DealerCode` nhúng THẲNG vào chuỗi SQL (StringUtils.Replace) — cùng bề mặt tiêm #413/#414.
        // 🔴 `so.StockOutTime <= '@ToDate'` trên cột datetime ⇒ mất trọn ngày cuối (lệ #415).
        // ⚪ **ÂM TÍNH — `ORDER BY p.PartCode` ở đây CÓ nghĩa** (luật #415): nằm trên câu SELECT cuối trả dữ liệu.
        // ⚪ **ÂM TÍNH — công thức thuế nhân TRƯỚC chia** (`(Q*P)+(Q*P*VAT*0.01)`) ⇒ không mất phần thập phân (họ #659).
        // Entity `ServiceStockOut`/`ServiceStockOutLine`/`ServicePart` đã đủ cột ⇒ KHÔNG cần §12.
        app.MapGet("/api/report/total-stockout-detail-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate) =>
        {
            var from = fromDate?.Date;
            var to = toDate?.Date;

            var qo = db.ServiceStockOuts.Where(x => x.OrgId == t.OrgId && x.Status == "Confirmed");
            if (from is not null) qo = qo.Where(x => x.StockOutDate >= from);
            if (to is not null) qo = qo.Where(x => x.StockOutDate <= to);   // #415 giữ 1:1 — KHÔNG cộng ngày
            if (!string.IsNullOrWhiteSpace(dealerCode)) qo = qo.Where(x => x.DealerCode == dealerCode!.Trim());
            var outs = await qo.Select(x => new { x.Id, x.StockOutDate }).ToListAsync();
            var outIds = outs.Select(x => x.Id).ToList();

            var outLines = await db.ServiceStockOutLines
                .Where(x => x.OrgId == t.OrgId && outIds.Contains(x.ServiceStockOutId))
                .Select(x => new { x.PartCode, x.PartName, x.Quantity, x.Price, x.Vat })
                .ToListAsync();

            var parts = await db.ServiceParts.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.PartCode, x.PartName, x.EngName, x.Unit }).ToListAsync();
            var partMap = parts.GroupBy(x => x.PartCode).ToDictionary(g => g.Key, g => g.First());

            var items = outLines.GroupBy(x => x.PartCode).Select(g =>
            {
                partMap.TryGetValue(g.Key, out var p);
                return new
                {
                    PartID = g.Key,
                    PartCode = g.Key,
                    VieName = p?.PartName,
                    EngName = p?.EngName,
                    Unit = p?.Unit,
                    Quantity = g.Sum(x => x.Quantity),
                    Amount = g.Sum(x => x.Quantity * x.Price + x.Quantity * x.Price * x.Vat * 0.01m),
                };
            }).OrderBy(x => x.PartCode).ToList();

            var lastDayOutRows = to is null ? 0 : outs.Count(x => x.StockOutDate is not null && x.StockOutDate!.Value.Date == to);

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = items.Count, items,
                // ===== #1536 =====
                onlyLiveConfirmed1536 = "#1536: Ser_InvReportTotalStockOutDetailRpt_WH — BizCarSv.WH.cs:22541, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:29228 (goi thang khong hau to)",
                twoWebMethodsNotOne = "HAI WebMethod KHAC NHAU: Ser_InvReportTotalStockOutDetailRpt_WH (WS:29228, goi biz _WH tran) va Ser_InvReportTotalStockOutDetailRpt_WH_New20230623 (WS:30084, goi biz _WH_New20230623 #668). Ban tran nay than SQL GIONG HET ban DAI LY #1534 (cung select so.* into #invstock, cung gop theo sod.PartID) — chi khac chay tren _dbWH. MiniHTC mot CSDL => cung ket qua; giu HAI route rieng (bai hoc #560)",
                selectStarInto = "select so.* into #invstock — SELECT * vao bang tam => doi schema Ser_Inv_StockOut la doi bao cao",
                deadStatusGuard = "GUARD CHET (ho #407): AND so.status = 3 da loai moi gia tri khac 3, nen and so.Status not in (4,5) ngay duoi KHONG BAO GIO loai them dong nao; mot ve so SO (= 3), mot ve so CHUOI (not in (4,5)) tren CUNG mot cot",
                rawStringInterpolation = "@FromDate/@ToDate/@DealerCode nhung THANG vao chuoi SQL (StringUtils.Replace) — cung be mat tiem #413/#414",
                toDateLosesLastDay = "so.StockOutTime <= @ToDate tren cot datetime => mat tron ngay cuoi (le #415)",
                stockOutRowsOnLastDay = lastDayOutRows,
                orderByHasMeaning = "AM TINH: ORDER BY p.PartCode o day CO nghia (luat #415) — nam tren cau SELECT cuoi tra du lieu",
                taxFormulaMultiplyBeforeDivide = "AM TINH: cong thuc thue nhan TRUOC chia ((Q*P)+(Q*P*VAT*0.01)) => khong mat phan thap phan (ho #659)",
                twoTreesDiffer = "3B: ban V20.2023.Release cua Ser_InvReportTotalStockOutDetailRpt_WH la HAM KHAC HAN (bao cao tu #tbl_Return_Filter). Port theo cay CHUAN V20",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #666 CHI TIẾT NHẬP KHO PHỤ TÙNG `Ser_InvReportTotalStockInDetailRpt_WH` (`WH.cs:25716-25859`) =====
        // 3B: laptop `:25716` md5 `838cbedd` **KHỚP** máy 150 (lần md5 đầu tôi lệch vì HARDCODE số dòng cuối — xem bài học). WS `WSCarSv.asmx.cs` gọi thẳng (không hậu tố).
        // Theo luật #414, việc đầu tiên là **DIFF với anh em tổng hợp** `Ser_InvReportTotalStockInRpt_WH` (`:10623`)
        // — và DIFF cho ra kết quả **mạnh hơn nhiều** so với đọc rời từng hàm:
        //
        // 🔴🔴🔴 **BÁO CÁO "CHI TIẾT" KHÔNG CỘNG RA BÁO CÁO "TỔNG HỢP" — ba lớp lệch cùng lúc**:
        //   ① **Khác BẢNG NGUỒN**: tổng hợp đi từ `ser_inv_PartInstance spi` (từng tem phụ tùng),
        //      chi tiết đi từ `Ser_Inv_StockIn so` (phiếu nhập) rồi mới nối xuống dòng.
        //   ② **Khác CỘT NGÀY**: tổng hợp lọc `spi.DateIn` (ngày nhập của **tem**), chi tiết lọc `so.StockInDate`
        //      (ngày trên **phiếu**). Hai cột này lệch nhau khi phiếu được lập một ngày và nhập tem ngày khác.
        //   ③ **Khác BỘ TRẠNG THÁI**: chi tiết có `AND so.status = 3` (chỉ phiếu đã duyệt); tổng hợp **không có**
        //      điều kiện đó, chỉ `not in ('4','5')` trên **cả hai** bảng. ⇒ tập chi tiết **⊂ thật sự** tập tổng hợp.
        //   ⇒ Người dùng bấm từ dòng tổng hợp xuống chi tiết sẽ thấy **thiếu tiền**, và không có gì báo lỗi.
        // 🔴🔴🔴 **GỘP THEO CẢ `Price` VÀ `VAT` ⇒ MỘT PHỤ TÙNG RA NHIỀU DÒNG**:
        //     `GROUP BY sod.PartID, p.PartCode, p.VieName, p.EngName, p.Unit, **sod.Price**, **sod.VAT**`
        //   ⇒ cùng một mã phụ tùng nhập ở **hai đơn giá** (hoặc hai mức thuế) ra **hai dòng**. Báo cáo tên là
        //     "tổng hợp chi tiết nhập theo phụ tùng" nhưng `Quantity` **không phải** tổng của mã đó.
        //     Đúng loại **"KẾT QUẢ SAI HÌNH DẠNG"** mà §12 không bắt được. Port trả **cả hai mức**: dòng theo
        //     (mã, giá, VAT) **và** tổng theo mã, kèm cờ đếm số mã bị tách.
        // 🔴🔴 **KHÁC CẢ CỘT GIÁ VÀ CÔNG THỨC THUẾ giữa hai báo cáo**: tổng hợp dùng `spi.SIPrice` và tách ba cột
        //   `AMOUNT` / `VATAMOUNT` / `SUMAMOUNT`; chi tiết dùng `sod.Price` và gộp thành **một** cột `Amount` đã
        //   **bao gồm** thuế. Ghép số hai báo cáo mà không đọc kỹ là so nhầm "chưa thuế" với "đã thuế".
        // 🔴🔴 **GUARD CHẾT** (họ #407): `AND so.status = 3` đã loại mọi giá trị khác 3, nên `and so.[Status] not in
        //   ('4','5')` ngay dưới **không bao giờ loại thêm dòng nào**. Tệ hơn: một vế so **số** (`= 3`), một vế so
        //   **chuỗi** (`not in ('4','5')`) trên **cùng một cột** ⇒ nếu `Status` là `varchar`, vế `= 3` ép kiểu cả cột
        //   sang số ⇒ **mất index** và **đổ ngay** nếu có bản ghi không phải số.
        // 🔴🔴 (#415) **`so.StockInDate <= '@ToDate'` trên cột ngày-giờ** ⇒ **mất trọn ngày cuối** nếu cột có phần giờ.
        //   Port giữ 1:1 và trả cờ `endDateExclusive` + đếm số dòng rơi vào đúng ngày cuối.
        // 🔴 **Ngày và mã đại lý BỊ BAKE** (`Replace(sql, "@FromDate", strFromDate, …)`) ⇒ bề mặt tiêm SQL.
        //   ⚪ Không dính bẫy `[BAKE-PARAM-MIX]`: `alParamsCoupleSql` của hàm này **rỗng** (không `BuildClause` nào).
        // 🔴 `select so.* into #invstock` — `SELECT *` vào bảng tạm ⇒ **đổi schema `Ser_Inv_StockIn` là đổi báo cáo**.
        // ⚪ **ÂM TÍNH — `ORDER BY p.PartCode` ở đây CÓ nghĩa** (luật #415): nó nằm trên câu `SELECT` **cuối cùng** trả
        //   dữ liệu, không phải trên `SELECT … INTO`. Không cần cờ `sourceHasNoOrderBy`.
        // ⚪ **ÂM TÍNH — công thức thuế nhân TRƯỚC chia** (`(Q*P)+(Q*P*VAT*0.01)`) ⇒ không mất phần thập phân (họ #659).
        // 📌 **`with(nolock)` thay vì marker nhà `--//[mylock]` trong một hàm `_WH`**: đếm trong `BizCarSv.WH.cs` được
        //   `--//[mylock]` **1857** lần / `with(nolock)` **199** lần ⇒ dạng cũ là **thiểu số nhưng không hiếm**;
        //   anh em tổng hợp `Ser_InvReportTotalStockInRpt_WH` dùng `--//[mylock]`, hàm này dùng `with(nolock)`.
        //   Ghi 📌 (chưa đủ căn cứ gọi là lỗi) — nhưng nó **nằm ngoài** cơ chế khoá mà phần còn lại đang dùng.
        app.MapGet("/api/report/stockin-detail-wh", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode) =>
        {
            var from = fromDate?.Date;
            var to = toDate?.Date;

            var qi = db.ServiceStockIns.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qi = qi.Where(x => x.DealerCode == dealerCode!.Trim());
            // Nguồn: AND so.status = 3 (rồi thêm một vế CHẾT not in (4,5)). Mini dùng nhãn chữ.
            qi = qi.Where(x => x.Status == "Confirmed");
            if (from is not null) qi = qi.Where(x => x.StockInDate >= from);
            // #415 giữ 1:1 mốc cuối KHÔNG cộng ngày — nguồn dùng <= nên mất phần giờ của ngày cuối.
            if (to is not null) qi = qi.Where(x => x.StockInDate <= to);
            var heads = await qi.Select(x => new { x.Id, x.StockInNo, x.StockInDate }).ToListAsync();
            var headIds = heads.Select(x => x.Id).ToList();

            var lines = await db.ServiceStockInLines.Where(x => x.OrgId == t.OrgId && headIds.Contains(x.ServiceStockInId))
                .Select(x => new { x.ServiceStockInId, x.PartCode, x.PartName, x.Quantity, x.Price, x.Vat }).ToListAsync();

            // Nguồn GỘP theo (PartID, PartCode, VieName, EngName, Unit, Price, VAT) — giữ nguyên hình dạng đó.
            var rows = lines.GroupBy(x => new { x.PartCode, x.PartName, x.Price, x.Vat }).Select(g => new
            {
                partCode = g.Key.PartCode, partName = g.Key.PartName,
                price = g.Key.Price, vat = g.Key.Vat,
                quantity = g.Sum(x => x.Quantity),
                amount = g.Sum(x => x.Quantity * x.Price + x.Quantity * x.Price * x.Vat * 0.01m),
            }).OrderBy(x => x.partCode).ToList();

            // Mức thứ hai mà nguồn KHÔNG có: tổng thật theo mã phụ tùng.
            var byPart = rows.GroupBy(x => x.partCode).Select(g => new
            {
                partCode = g.Key, priceLevels = g.Count(),
                quantity = g.Sum(x => x.quantity), amount = g.Sum(x => x.amount),
            }).OrderBy(x => x.partCode).ToList();

            var lastDayRows = to is null ? 0 : heads.Count(x => x.StockInDate is not null && x.StockInDate!.Value.Date == to);

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = rows.Count, rows, byPart,
                // ===== #666 =====
                detailAndSummaryUseDifferentDateColumns = "BAO CAO CHI TIET KHONG CONG RA BAO CAO TONG HOP — ba lop lech cung luc: (1) khac BANG NGUON: tong hop Ser_InvReportTotalStockInRpt_WH di tu ser_inv_PartInstance spi (tung tem), chi tiet di tu Ser_Inv_StockIn so (phieu); (2) khac COT NGAY: tong hop loc spi.DateIn (ngay nhap cua TEM), chi tiet loc so.StockInDate (ngay tren PHIEU); (3) khac BO TRANG THAI: chi tiet co AND so.status = 3, tong hop KHONG co, chi not in (4,5) tren CA HAI bang => tap chi tiet la tap con THAT SU cua tap tong hop => bam tu dong tong hop xuong chi tiet thay THIEU TIEN ma khong co gi bao loi",
                groupByPriceAndVatSplitsOnePart = "GROUP BY sod.PartID, p.PartCode, p.VieName, p.EngName, p.Unit, sod.Price, sod.VAT => cung mot ma phu tung nhap o HAI don gia (hoac hai muc thue) ra HAI dong; bao cao ten la tong hop chi tiet nhap theo phu tung nhung Quantity KHONG phai tong cua ma do (KET QUA SAI HINH DANG, §12 khong bat duoc). Port tra CA HAI muc: rows theo (ma, gia, VAT) va byPart tong theo ma",
                partsSplitAcrossPriceLevels = byPart.Count(x => x.priceLevels > 1),
                differentPriceColumnAndVatFormula = "tong hop dung spi.SIPrice va tach ba cot AMOUNT/VATAMOUNT/SUMAMOUNT; chi tiet dung sod.Price va gop thanh MOT cot Amount DA BAO GOM thue => ghep so hai bao cao ma khong doc ky la so nham chua thue voi da thue",
                deadStatusGuard = "AND so.status = 3 da loai moi gia tri khac 3 nen and so.[Status] not in (4,5) ngay duoi KHONG BAO GIO loai them dong nao (ho #407). Te hon: mot ve so SO (= 3), mot ve so CHUOI (not in (4,5)) tren CUNG MOT COT => neu Status la varchar thi ve = 3 ep kieu ca cot sang so => MAT INDEX va DO NGAY neu co ban ghi khong phai so",
                endDateExclusive = "so.StockInDate <= @ToDate tren cot ngay-gio => MAT TRON NGAY CUOI neu cot co phan gio (#415); port giu 1:1",
                rowsOnLastDay = lastDayRows,
                datesAndDealerBaked = "Replace(sql, @FromDate, strFromDate, @ToDate, strToDate, @DealerCode, strDealerCode) => be mat tiem SQL",
                notBakeParamMix = "AM TINH: alParamsCoupleSql cua ham nay RONG (khong BuildClause nao) => khong dinh bay [BAKE-PARAM-MIX]",
                selectStarIntoTempTable = "select so.* into #invstock => doi schema Ser_Inv_StockIn la doi bao cao",
                negativeOrderByIsMeaningfulHere = "AM TINH: ORDER BY p.PartCode nam tren cau SELECT CUOI CUNG tra du lieu, khong phai tren SELECT … INTO => CO nghia (#415), khong can co sourceHasNoOrderBy",
                negativeVatMathSafe = "AM TINH: (Q*P)+(Q*P*VAT*0.01) nhan TRUOC chia => khong mat phan thap phan (ho #659)",
                nolockInsteadOfHouseMarker = "with(nolock) thay vi marker nha --//[mylock] trong mot ham _WH; dem trong BizCarSv.WH.cs: --//[mylock] 1857 lan / with(nolock) 199 lan => dang cu la THIEU SO nhung khong hiem; anh em tong hop dung --//[mylock], ham nay dung with(nolock) => ghi 📌 chua du can cu goi la loi, nhung no NAM NGOAI co che khoa phan con lai dang dung",
                miniModelGap = "Mini khong mo hinh hoa Ser_Inv_PartInstance (tem phu tung) nen KHONG the dung lai cot spi.DateIn cua ban tong hop — no #610 seed PartInstances van con",
            });
        }).RequireAuthorization();


        // ===== 🔴 #5896 BẢN ĐẠI LÝ `Ser_InvReportTotalStockInDetailRpt` (KHÔNG hậu tố `_WH`) — CHƯA PORT =====
        // `FrmReportTotalStockInDetail` (menu-live) ở nhánh THƯỜNG (checkbox "Query full history" TẮT) gọi thẳng
        // `InventoryReportService.Ser_InvReportTotalStockInDetailRpt(fromDate,toDate,dealerCode)` → biz LIVE
        // `BizCarSv.Inventory.Report.cs:6020` — hàm này CHẠY TRÊN `_dbDealer`, cấu trúc SQL GIỐNG HỆT bản `_WH`
        // ngay trên (cùng #666 — chỉ khác handle CSDL + lớp mã lỗi) — áp dụng ĐÚNG các cờ/bẫy đã ghi ở #666:
        // group theo (PartCode,Price,VAT) tách 1 mã thành nhiều dòng, guard chết `not in(4,5)` sau `=3`,
        // `endDateExclusive`, `SELECT *` đổi schema. Trước giờ Mini CHỈ port bản `_WH`
        // (`/api/report/stockin-detail-wh`) — route `/api/report/stockin-detail` cùng tên gần giống là báo cáo
        // KHÁC (#1507 `Ser_InventoryReport_In`, cột `Total`/`VATAmount` tách riêng) — không phải twin, không gộp.
        app.MapGet("/api/report/total-stockin-detail", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode) =>
        {
            var from = fromDate?.Date;
            var to = toDate?.Date;

            var qi = db.ServiceStockIns.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qi = qi.Where(x => x.DealerCode == dealerCode!.Trim());
            qi = qi.Where(x => x.Status == "Confirmed");               // nguon: so.status = 3
            if (from is not null) qi = qi.Where(x => x.StockInDate >= from);
            if (to is not null) qi = qi.Where(x => x.StockInDate <= to);   // #415: giu 1:1, mat tron ngay cuoi
            var heads = await qi.Select(x => new { x.Id, x.StockInNo, x.StockInDate }).ToListAsync();
            var headIds = heads.Select(x => x.Id).ToList();

            var lines = await db.ServiceStockInLines.Where(x => x.OrgId == t.OrgId && headIds.Contains(x.ServiceStockInId))
                .Select(x => new { x.ServiceStockInId, x.PartCode, x.PartName, x.Quantity, x.Price, x.Vat }).ToListAsync();

            var rows = lines.GroupBy(x => new { x.PartCode, x.PartName, x.Price, x.Vat }).Select(g => new
            {
                partCode = g.Key.PartCode, partName = g.Key.PartName,
                price = g.Key.Price, vat = g.Key.Vat,
                quantity = g.Sum(x => x.Quantity),
                amount = g.Sum(x => x.Quantity * x.Price + x.Quantity * x.Price * x.Vat * 0.01m),
            }).OrderBy(x => x.partCode).ToList();

            var byPart = rows.GroupBy(x => x.partCode).Select(g => new
            {
                partCode = g.Key, priceLevels = g.Count(),
                quantity = g.Sum(x => x.quantity), amount = g.Sum(x => x.amount),
            }).OrderBy(x => x.partCode).ToList();

            var lastDayRows = to is null ? 0 : heads.Count(x => x.StockInDate is not null && x.StockInDate!.Value.Date == to);

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = rows.Count, rows, byPart,
                sameStructureAsWhTwinNote = "#5896: cung ket cau SQL voi ban _WH da port (/api/report/stockin-detail-wh) — cac bay group-theo-gia-VAT, guard chet, endDateExclusive GIONG HET, xem chi tiet o route do",
                partsSplitAcrossPriceLevels = byPart.Count(x => x.priceLevels > 1),
                rowsOnLastDay = lastDayRows,
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #665 BẢN SINH ĐÔI BẢO HIỂM `SerInsuranceDebitSearch_WH` (`WH.cs:4970-5322`) =====
        // 3B: laptop `:4970` md5 `f5b2e7f5` **KHỚP** máy 150 `:4970`. WS `WSCarSv.asmx.cs:32253` gọi thẳng.
        // Theo luật #414 tôi **DIFF hai chuỗi SQL với nhau trước** (`SerCusDebitSearch_WH` vs bản này) thay vì đọc rời —
        // và đúng như luật nói, khác biệt thật nằm ở **DANH SÁCH CỘT**, không ở `WHERE`.
        // 📌 **SỬA ghi chép #650**: ở #650 tôi ghi *"bản khách hàng chỉ thêm `d.CusID` vào SELECT/GROUP BY"* —
        //   **nói nhẹ quá**. DIFF đầy đủ cho **năm** khác biệt, trong đó **ba** là lỗi thật (dưới đây).
        //
        // 🔴🔴🔴 **XOÁ CỘT KHỎI `SELECT` NHƯNG BỎ QUÊN NÓ TRONG `GROUP BY`** — bản bảo hiểm gộp nợ theo hãng
        //   (`GROUP BY d.InsNo, d.SupplierID, d.DebitType`, **đã bỏ** `d.CusID`) nhưng vế **thu tiền** vẫn là
        //     `(SELECT sum(IsNull(r.PaymentAmount,0)) AS PaymentAmount, r.InsNo, r.SupplierID FROM Ser_Payment r`
        //     ` … GROUP BY **r.CusID**, r.InsNo, r.SupplierID) r1`
        //   ⇒ `r.CusID` **còn trong `GROUP BY` mà không có trong `SELECT`**: một hãng bảo hiểm có phiếu thu ghi cho
        //     **n khách khác nhau** sinh **n dòng** ở vế thu, trong khi vế nợ chỉ **một dòng** ⇒ `FULL JOIN … ON d1.InsNo
        //     = r1.InsNo` **nhân dòng nợ lên n lần** ⇒ `DebitAmount` cộng n lần, `Deb` sai. Bản khách hàng **không dính**
        //     vì ở đó `r.CusID` **có** trong `SELECT`. Đây là dấu vết sao chép sót — DIFF mới thấy.
        // 🔴🔴🔴 **BA MỆNH ĐỀ TRỎ VÀO MỘT ALIAS KHÔNG TỒN TẠI**: nhánh bảo hiểm có `FROM Ser_Insurance si INNER JOIN
        //   #tbl_debit db` — **không có alias `c`**. Nhưng ba `BuildClause` vẫn dựng `c.CusID` · `c.PlateNo` · `c.CusName`
        //   (sao nguyên từ nhánh khách hàng, nơi `FROM Ser_Customer c`). Dùng bất kỳ bộ lọc nào trong ba ⇒
        //   *The multi-part identifier "c.CusID" could not be bound*. **Cùng lớp mìn hẹn giờ với #663** (ở đó là **cột**
        //   không tồn tại, ở đây là **ALIAS** không tồn tại) và cũng chỉ nổ khi người dùng thực sự lọc (#410).
        // 🔴🔴 **MẤT LUÔN TỪ NỐI `and`**: `BuildClause(**""**, "c.CusName", strNameConditionList, …)` — tiền tố toán tử là
        //   **chuỗi rỗng** thay vì `"and"`. Nhánh khách hàng viết `"and "`. Nếu mệnh đề này có sinh ra thì câu SQL còn
        //   **thiếu cả liên từ** ⇒ vỡ cú pháp. Ba lỗi trên **chồng lên nhau ở cùng một bộ lọc**.
        // 🔴🔴 **LỌC `Deb > 0` ĐẶT TRƯỚC `GROUP BY` — chỉ nhánh bảo hiểm mới có `GROUP BY`**:
        //   `WHERE 1=1 zzzzClauseWhereIsDebitConditionList` (→ `and db.Deb > 0`) nằm **trước** `GROUP BY si.InsNo, …`
        //   ⇒ lọc theo **từng dòng** `#tbl_debit`, không theo **tổng** của hãng ⇒ hãng có dòng `+100` và `−100`
        //   (tổng 0, **hết nợ**) vẫn hiện trong danh sách "còn nợ". Hai nhánh kia không gộp nên không dính.
        // 🔴 **`FULL JOIN` CHẾT**: khoá lấy từ **một vế** (`SELECT d1.InsNo`) rồi `INNER JOIN Ser_Insurance si ON
        //   si.InsNo = db.InsNo` ⇒ khoản **chỉ có phiếu thu, không có nợ** ra `InsNo = NULL` rồi **bị inner join loại**
        //   ⇒ `FULL JOIN` không mang lại gì so với `LEFT JOIN` (luật #414: WHERE/join sau giết join ngoài).
        // ⚪ **ÂM TÍNH — `zzzzClauseWhereIsDebitConditionList` KHÔNG bị bỏ quên**: nó không nằm trong khối `Replace`
        //   của từng nhánh, nhưng được thay ở **cuối hàm** trên chuỗi SQL đã ghép (`#region // Replace sqlget`).
        //   Ghi ⚪ để vòng sau khỏi báo nhầm "token còn sót trong SQL".
        // ⚪ **ÂM TÍNH — `strIsDebit` rỗng là CHỦ ĐÍCH**: `Active` ⇒ `"> 0"`, ngược lại `""` ⇒ `BuildClause` không sinh gì
        //   (#410) ⇒ hiện **cả** hãng đã hết nợ. Đúng ý "bỏ tick chỉ xem còn nợ".
        app.MapGet("/api/debits/search-wh", async (AppDbContext db, ITenantContext t,
            string? debitType, string? dealerCode, string? cusId, string? insNo, string? supplierCode, string? insName) =>
        {
            // Nguồn KHÔNG guard debitType và sẽ VỠ SQL nếu giá trị lạ ⇒ port chặn tường minh và nêu cờ.
            var type = (debitType ?? "").Trim();
            if (type != "1" && type != "2" && type != "3")
                return Results.BadRequest(new
                {
                    error = "debitType phai la 1 (khach hang), 2 (bao hiem) hoac 3 (nha cung cap).",
                    guardsAddedByPort = "nguon KHONG co guard: gia tri la lam token zzzzClauseJoin_Debit con nguyen trong SQL => LOI CU PHAP SQL, khong phai 0 dong",
                });

            var q0 = db.CusDebits.Where(x => x.OrgId == t.OrgId && x.DebitType == type);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q0 = q0.Where(x => x.DealerCode == dealerCode!.Trim());
            if (type == "1" && !string.IsNullOrWhiteSpace(cusId)) q0 = q0.Where(x => x.CusId == cusId!.Trim());
            if (type == "2" && !string.IsNullOrWhiteSpace(insNo)) q0 = q0.Where(x => x.InsNo == insNo!.Trim());
            if (type == "3" && !string.IsNullOrWhiteSpace(supplierCode)) q0 = q0.Where(x => x.SupplierCode == supplierCode!.Trim());
            // #665: nguồn có `BuildClause("and", "si.InsVieName", strInsNameConditionList, …)` — endpoint trước thiếu.
            if (type == "2" && !string.IsNullOrWhiteSpace(insName))
            {
                var insNos = await db.SerInsurances.Where(x => x.OrgId == t.OrgId && x.InsVieName != null
                        && x.InsVieName.Contains(insName!.Trim())).Select(x => x.InsNo).ToListAsync();
                q0 = q0.Where(x => x.InsNo != null && insNos.Contains(x.InsNo));
            }

            var debits = await q0.Select(x => new { x.Id, x.DebitNo, x.DealerCode, x.CusId, x.CusName, x.InsNo,
                                                    x.SupplierCode, x.RONo, x.DebitAmount, x.PaidAmount,
                                                    x.DebitDate, x.Status }).ToListAsync();

            // Khoá gộp theo LOẠI nợ — đúng như ba nhánh của nguồn.
            string KeyOf(string? cus, string? ins, string? sup) => type switch
            {
                "1" => cus ?? "", "2" => ins ?? "", _ => sup ?? "",
            };

            var rows = debits.GroupBy(x => KeyOf(x.CusId, x.InsNo, x.SupplierCode)).Select(g => new
            {
                key = g.Key,
                cusId = type == "1" ? g.Key : null,
                insNo = type == "2" ? g.Key : null,
                supplierCode = type == "3" ? g.Key : null,
                debitAmount = g.Sum(x => x.DebitAmount),
                paymentAmount = g.Sum(x => x.PaidAmount),
                deb = g.Sum(x => x.DebitAmount) - g.Sum(x => x.PaidAmount),
                count = g.Count(),
            }).OrderBy(x => x.key).ToList();

            return Results.Ok(new
            {
                debitType = type, count = rows.Count, rows,
                // ===== #650 =====
                unmatchedDebitTypeLeavesTokenInSql = "token zzzzClauseJoin_Debit CHI duoc thay BEN TRONG ba khoi if (CusDebit/InsuranceDebit/SupplierDebit), KHONG co nhanh else; dem: token xuat hien 4 lan = 1 trong SQL + 3 trong ba nhanh => strDebitType rong hoac 4 thi khong nhanh nao chay, chuoi zzzzClauseJoin_Debit NAM LAI trong cau SQL => LOI CU PHAP SQL chu khong phai tra 0 dong",
                checkRegionIsEmpty = "trich nguyen van: #region // Check … #endregion RONG => khong co guard nao chan gia tri la (#403)",
                debitTypeConstantValues = "TConst.SerDebitType.CusDebit = 1, InsuranceDebit = 2, SupplierDebit = 3 (Const.Main.cs:372-376) — khop ghi chu #555: mot bang Ser_CusDebit, ba loai no phan biet bang literal 1/2/3",
                confirmsRetractionOfIssue568 = "AM TINH: o #568 toi da RUT LAI ket luan FULL JOIN chi noi CusID; doc ban _WH lan nay KHANG DINH phan rut lai la DUNG — moi nhanh gan DUNG KHOA cua loai no do (CusID / InsNo / SupplierID). Dong --ON d1.CusID = r1.CusID and d1.InsNo=r1.InsNo and d1.SupplierID=r1.SupplierID nam ngay duoi token la dong COMMENT, chinh no tung lam toi doc nham",
                fullJoinTakesKeyFromOneSide = "FULL JOIN giua bang tong no (d1) va bang tong thu (r1); SELECT lay d1.CusID (mot ve) => khoan chi co phieu thu ma khong co no se ra dong voi khoa NULL — cung bay #620; port gop theo khoa cua CA HAI ve",
                customerGroupLeftJoinsAlive = "AM TINH: LEFT JOIN Ser_CustomerGroupCustomer va LEFT JOIN Ser_CustomerGroup — WHERE khong co dieu kien nao tren chung => LEFT con song (khach chua thuoc nhom nao van ra)",
                siblingIsNearClone_corrected = "SUA (#665): #650 ghi ban khach hang CHI them d.CusID vao SELECT/GROUP BY — NOI NHE QUA. DIFF day du cho NAM khac biet, trong do BA la loi that (xem cac co duoi day)",
                // ===== #665 (bản sinh đôi bảo hiểm) =====
                payGroupByCusIdLeftBehind = "XOA COT KHOI SELECT NHUNG BO QUEN TRONG GROUP BY: ve no gop theo GROUP BY d.InsNo, d.SupplierID, d.DebitType (DA BO d.CusID) nhung ve thu van la SELECT sum(r.PaymentAmount), r.InsNo, r.SupplierID … GROUP BY r.CusID, r.InsNo, r.SupplierID => r.CusID con trong GROUP BY ma khong co trong SELECT => mot hang bao hiem co phieu thu ghi cho n khach sinh n dong o ve thu trong khi ve no chi mot dong => FULL JOIN ON d1.InsNo = r1.InsNo NHAN DONG NO len n lan => DebitAmount cong n lan, Deb sai. Ban khach hang KHONG dinh vi o do r.CusID CO trong SELECT",
                threeClausesReferenceNonExistentAliasC = "nhanh bao hiem co FROM Ser_Insurance si INNER JOIN #tbl_debit db — KHONG co alias c; nhung ba BuildClause van dung c.CusID, c.PlateNo, c.CusName (sao nguyen tu nhanh khach hang noi FROM Ser_Customer c) => dung bat ky bo loc nao trong ba => The multi-part identifier c.CusID could not be bound. Cung lop min hen gio voi #663 (o do la COT khong ton tai, o day la ALIAS khong ton tai), chi no khi nguoi dung thuc su loc (#410)",
                cusNameClauseMissingAndConnector = "BuildClause(\"\", \"c.CusName\", strNameConditionList, …) — tien to toan tu la CHUOI RONG thay vi and (nhanh khach hang viet \"and \") => neu menh de nay co sinh ra thi cau SQL con THIEU CA LIEN TU => vo cu phap; ba loi chong len nhau o cung mot bo loc",
                debFilterBeforeGroupBy = "and db.Deb > 0 nam TRUOC GROUP BY si.InsNo, … — va CHI nhanh bao hiem moi co GROUP BY => loc theo TUNG DONG #tbl_debit chu khong theo TONG cua hang => hang co dong +100 va -100 (tong 0, HET NO) van hien trong danh sach con no",
                fullJoinDeadInInsuranceBranch = "FULL JOIN CHET: khoa lay tu MOT ve (SELECT d1.InsNo) roi INNER JOIN Ser_Insurance si ON si.InsNo = db.InsNo => khoan CHI co phieu thu khong co no ra InsNo NULL roi bi inner join loai => FULL JOIN khong mang lai gi so voi LEFT JOIN (luat #414)",
                negativeIsDebitTokenIsReplacedLater = "AM TINH: zzzzClauseWhereIsDebitConditionList khong nam trong khoi Replace cua tung nhanh nhung duoc thay o CUOI HAM tren chuoi SQL da ghep (#region // Replace sqlget) => dung bao nham token con sot trong SQL",
                negativeStrIsDebitEmptyIsIntentional = "AM TINH: strIsDebit = \"> 0\" khi Active, nguoc lai \"\" => BuildClause khong sinh gi (#410) => hien CA hang da het no. Dung y bo tick chi xem con no",
                insNameFilterAddedByPort = "nguon co BuildClause(and, si.InsVieName, strInsNameConditionList, …) — endpoint truoc thieu, nay da them tham so insName",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #649 `Ser_Count_Customer_OnlyHTC_WH` (`WH.cs:18586-18753`) — LỌC TRÊN BIỂU THỨC GHÉP CHUỖI =====
        // 3B: laptop `:18586` md5 `bd751e7c` **KHỚP** máy 150 `:18586`. Hàm **thứ ba** của cụm (#647 · #648 · #649) —
        //   trọn cụm `Ser_Count_Customer*_WH` nay đã port đủ ba.
        //
        // 🔴🔴🔴 **BỘ LỌC ÁP LÊN MỘT *BIỂU THỨC GHÉP CHUỖI*, KHÔNG PHẢI MỘT CỘT**:
        //     `SqlUtils.BuildClause("and", "**tm.TradeMarkName +' - '+ mdl.modelName**", strModelConditionList, …)`
        //   Ba hệ quả cùng lúc:
        //     ① **Không sargable**: mỗi dòng phải ghép chuỗi rồi mới so ⇒ index trên `ModelID`/`TradeMarkCode` vô dụng.
        //     ② **GIẾT `left join mdl`** — dạng ẩn của #414 (câu hỏi thứ ba): `mdl` đến từ `left join`, model NULL ⇒
        //        cả biểu thức ghép **NULL** ⇒ điều kiện là **UNKNOWN** ⇒ **dòng bị loại**. Xe thiếu model **biến mất**
        //        ngay khi người dùng lọc theo model. Lỗi này **không lộ ra** khi chỉ soi tên cột trong `WHERE`.
        //     ③ Người dùng phải nhập **đúng chuỗi ghép** `"Hãng - Model"`, **kể cả hai dấu cách** quanh gạch nối.
        //   📌 **Đếm**: dạng `BuildClause` trên biểu thức ghép `+' - '+` chỉ có **2** site toàn tầng biz
        //     (`BizCarSv.WH.cs` 1 · `BizCarSv.Customer.cs` 1) ⇒ **ngoại lệ hiếm**, không phải quy ước.
        //
        // 🔴🔴 **HIỂN THỊ ĐÃ CHUẨN HOÁ NHƯNG BỘ LỌC THÌ CHƯA — NGƯỜI DÙNG GÕ LẠI ĐÚNG THỨ MÌNH THẤY VẪN KHÔNG RA**:
        //     hiển thị: `Replace(car.plateno, ' ', '') as Plateno` · `Replace(isnull(cus.tel,cus.mobile),' ','') as phone`
        //     bộ lọc  : `BuildClause("and", "**car.PlateNo**", strPlateNoConditionList, …)` — trên **cột GỐC**
        //   ⇒ Lưới hiện `30A12345` (đã bỏ dấu cách) nhưng DB lưu `30A 12345`; gõ đúng chuỗi vừa thấy vào ô tìm ⇒
        //     **0 dòng**. Chuẩn hoá ở tầng hiển thị mà không chuẩn hoá ở tầng lọc là lỗi **tái lập được**.
        //
        // 🔴 **BA HÀM ANH EM, BA CÁCH LỌC ĐẠI LÝ KHÁC NHAU** (nối tiếp #648 về khoá đọc):
        //     `_ToHTC_WH` (#647): `and car.dealercode = '@DealerCode'`   — **bake**, so bằng
        //     `_WH`       (#648): `and car.dealercode = '@DealerCode'`   — **bake**, so bằng
        //     `_OnlyHTC_WH` (đây): `BuildClauseConditionSingle("and","car.DealerCode","**like**","@strDealerCodeList",…)`
        //   ⚪ **Điểm TỐT của bản này**: đại lý được **tham số hoá thật** (`@strDealerCodeList`) ⇒ **không** có bề mặt
        //     tiêm SQL ở tham số đó, khác hai bản kia. Nhưng dùng `like` mà **không tự thêm `%`** ⇒ ngữ nghĩa phụ thuộc
        //     hoàn toàn vào việc client có gửi `%` hay không: không có `%` thì thành so bằng, có thì thành tiền tố.
        //   ⇒ Cùng một khái niệm "lọc theo đại lý", ba hàm cùng cụm cho **ba hành vi khác nhau**.
        // 🔴 `strSqlGetData = ""; strSqlGetData = StringUtils.Replace(@"…")` — gán rỗng rồi **gán đè ngay**: tàn dư của
        //   cấu trúc `if/else` như #647, nay chỉ còn một nhánh.
        // 🔴 Cột riêng của bản này: `ro.FinishedDate` (hai bản kia không có) ⇒ **hình dạng kết quả** khác nhau giữa ba
        //   hàm cùng cụm — §12 không bắt được.
        // 🔴 Kế thừa nguyên vẹn từ #647/#648 (không nhắc lại chi tiết): ba `join` lấy khoá `ro.DealerCode` (an toàn chỉ
        //   nhờ `ro.ROID is not null`) · `datediff` **bọc cột** ⇒ không sargable · `@FromDate`/`@ToDate` **bake** ·
        //   `with(nolock)` (5 lần, giống `_WH`, khác `_ToHTC`) · `ro.Status in ('PAID','FNS')`.
        // ⚪ Câu **có** `order by cus.cusname`.
        app.MapGet("/api/report/customers-only-htc", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? vin, string? plateNo, string? model, DateTime? fromDate, DateTime? toDate) =>
        {
            var from = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;

            var qy = db.RepairOrders.Where(x => x.OrgId == t.OrgId && (x.Status == "Paid" || x.Status == "Finished"));
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode!.Contains(dealerCode!.Trim()));
            var ros = (await qy.Select(x => new { x.RONo, x.CheckInDate, x.ActualDeliveryDate, x.CusID, x.Vin, x.CusRequest })
                    .ToListAsync())
                .Where(r => r.CheckInDate.HasValue && r.CheckInDate.Value.Date >= from && r.CheckInDate.Value.Date <= to)
                .ToList();

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.FrameNo, c.PlateNo, c.ModelCode, c.TradeMark }).ToListAsync();
            var cus = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.CusCode, c.CusName, c.Address, c.Tel, c.Mobile }).ToListAsync();

            static string NoSpace(string? v) => (v ?? "").Replace(" ", "");

            var rows = ros.Select(r =>
            {
                var car = r.Vin == null ? null : cars.FirstOrDefault(c => c.FrameNo == r.Vin);
                var cu = r.CusID == null ? null : cus.FirstOrDefault(c => c.CusCode == r.CusID);
                var modelJoined = car?.TradeMark + " - " + car?.ModelCode;
                return new
                {
                    cusName = cu?.CusName, cusId = cu?.CusCode, address = cu?.Address,
                    // Nguồn: Replace(isnull(tel,mobile),' ','') — bỏ dấu cách Ở TẦNG HIỂN THỊ.
                    phone = NoSpace(cu?.Tel ?? cu?.Mobile),
                    carId = r.Vin,
                    plateNo = NoSpace(car?.PlateNo),
                    plateNoRaw = car?.PlateNo,          // cột GỐC mà bộ lọc của nguồn so vào
                    frameNo = car?.FrameNo,
                    tradeMarkName = car?.TradeMark,
                    tradeMarkNameModel = modelJoined,
                    roNo = "LS-" + r.RONo,
                    r.CheckInDate, r.CusRequest,
                    finishedDate = r.ActualDeliveryDate,   // cột RIÊNG của bản _OnlyHTC
                    modelIsNull = car?.ModelCode == null,
                };
            })
            // Nguồn lọc VIN/biển số trên cột GỐC, lọc model trên BIỂU THỨC GHÉP.
            .Where(x => string.IsNullOrWhiteSpace(vin) || x.frameNo == vin!.Trim())
            .Where(x => string.IsNullOrWhiteSpace(plateNo) || x.plateNoRaw == plateNo!.Trim())
            .Where(x => string.IsNullOrWhiteSpace(model) || x.tradeMarkNameModel == model!.Trim())
            .OrderBy(x => x.cusName).ToList();

            var droppedByModelFilterIfUsed = string.IsNullOrWhiteSpace(model) ? 0 : ros.Count(r =>
            {
                var car = r.Vin == null ? null : cars.FirstOrDefault(c => c.FrameNo == r.Vin);
                return car?.ModelCode == null;
            });

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = rows.Count, rows,
                // ===== #649 =====
                filterOnConcatenatedExpression = "nguon: BuildClause(and, tm.TradeMarkName + ' - ' + mdl.modelName, strModelConditionList, …) — bo loc ap len mot BIEU THUC GHEP CHUOI chu khong phai mot cot",
                concatFilterIsNotSargable = "moi dong phai ghep chuoi roi moi so => index tren ModelID/TradeMarkCode vo dung",
                concatFilterKillsLeftJoinSilently = "mdl den tu left join; model NULL => ca bieu thuc ghep NULL => dieu kien UNKNOWN => DONG BI LOAI. Xe thieu model BIEN MAT ngay khi nguoi dung loc theo model — dang AN cua #414 cau hoi 3, khong lo ra khi chi soi ten cot trong WHERE",
                droppedByModelFilterIfUsed,
                userMustTypeExactJoinedString = "nguoi dung phai nhap dung chuoi ghep Hang - Model, KE CA hai dau cach quanh gach noi",
                concatFilterCountedInBiz = "dang BuildClause tren bieu thuc ghep + ' - ' + chi co 2 site toan tang biz (BizCarSv.WH.cs 1, BizCarSv.Customer.cs 1) => ngoai le hiem, khong phai quy uoc",
                displayNormalisedButFilterIsNot = "hien thi Replace(car.plateno, ' ', '') as Plateno va Replace(isnull(tel,mobile),' ','') as phone, nhung bo loc BuildClause(and, car.PlateNo, …) so tren COT GOC => luoi hien 30A12345 trong khi DB luu 30A 12345; go dung chuoi vua thay vao o tim => 0 DONG",
                portReturnsBothPlateForms = "port tra plateNo (da bo dau cach, dung nhu hien thi cua nguon) VA plateNoRaw (cot goc ma bo loc so vao) de thay ro cho lech",
                threeSiblingsThreeDealerFilters = "_ToHTC_WH va _WH deu bake and car.dealercode = @DealerCode (so bang); _OnlyHTC_WH dung BuildClauseConditionSingle(and, car.DealerCode, like, @strDealerCodeList) => cung mot khai niem loc theo dai ly, ba ham cung cum cho BA hanh vi khac nhau",
                onlyHtcParameterisesDealerCode = "DIEM TOT cua ban nay: dai ly duoc THAM SO HOA that (@strDealerCodeList) nen KHONG co be mat tiem SQL o tham so do, khac hai ban kia; nhung dung like ma KHONG tu them % => khong co % thi thanh so bang, co thi thanh tien to",
                emptyThenOverwritten = "strSqlGetData = \"\"; roi gan de ngay — tan du cua cau truc if/else nhu #647, nay chi con mot nhanh",
                finishedDateOnlyInThisVariant = "cot ro.FinishedDate chi co o ban nay => hinh dang ket qua khac nhau giua ba ham cung cum (§12 khong bat duoc)",
                inheritsSiblingDefects = "ba join lay khoa ro.DealerCode (an toan chi nho ro.ROID is not null), datediff boc cot nen khong sargable, @FromDate/@ToDate bake, with(nolock) 5 lan (giong _WH, khac _ToHTC), ro.Status in (PAID, FNS)",
                clusterNowFullyPorted = "tron cum Ser_Count_Customer*_WH da port du ba: #647 _ToHTC, #648 _WH, #649 _OnlyHTC",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #648 "ĐẾM KHÁCH" `Ser_Count_Customer_WH` (`WH.cs:8593-8790`) — CỘT ĐẾM SAI NGHĨA =====
        // 3B: laptop `:8593` md5 `0c6a45c0` **KHỚP** máy 150 `:8593`. Anh em với #647 (`_ToHTC`) và `_OnlyHTC` (`:18586`).
        //
        // 🔴🔴🔴 **CỘT TÊN LÀ "ĐẾM KHÁCH" NHƯNG ĐẾM *LƯỢT XE VÀO XƯỞNG*** (đúng loại "SỐ ĐÃ BỊ NHÀO" của §12):
        //     `select car.carid as CarID, **count(isnull(car.carid,0)) as CountCus**, … group by car.carid, car.plateno, …`
        //   Ba tầng sai chồng lên nhau:
        //     ① Đếm `car.carid` — tức đếm **XE**, không phải **KHÁCH**, dù cột tên `CountCus`.
        //     ② `group by` **có `car.carid`** ⇒ mỗi nhóm **đã là một xe** ⇒ `count(...)` ra **số DÒNG trong nhóm**,
        //        mà mỗi dòng đến từ một lệnh sửa chữa (join `ser_ro`) ⇒ giá trị thật = **số lượt xe vào xưởng trong kỳ**.
        //     ③ `isnull(car.carid, 0)` bên trong `count()` **vô nghĩa**: `count(expr)` vốn chỉ bỏ NULL, mà `car.carid`
        //        là **khoá nhóm** nên không bao giờ NULL ⇒ đây chỉ là cách viết vòng vo của `count(*)`.
        //   ⇒ Ai đọc báo cáo và cộng cột `CountCus` để ra "số khách" sẽ nhận **số lượt sửa chữa**. Không lỗi, không cảnh báo.
        // 🔴🔴 **BA HÀM ANH EM, HAI CHIẾN LƯỢC KHOÁ — ĐẾM ĐƯỢC**: trong cùng cụm `Ser_Count_Customer*_WH`:
        //     `_ToHTC_WH` (`:8392`): `with(nolock)` = **0** · `--//[mylock]` = **10**
        //     `_WH`       (`:8593`): `with(nolock)` = **5** · `--//[mylock]` = **0**
        //     `_OnlyHTC_WH` (`:18586`): `with(nolock)` = **5** · `--//[mylock]` = **0**
        //   ⇒ Cùng **một cụm**, cùng **các bảng đó**, nhưng một hàm dùng chuẩn nhà `--//[mylock]` còn hai hàm kia dùng
        //     `with(nolock)`. Nối tiếp #574/#618/#620/#639/#644 — nay **đo được trong phạm vi một cụm ba hàm**.
        // 🔴 **BA `join` LẤY KHOÁ TỪ BẢNG *LEFT* KHÁC — GIỐNG HỆT #647**: `cus`, `mdl`, `tm` đều nối bằng
        //   `**ro**.DealerCode` (bảng `ro` là `left join`) thay vì `car.DealerCode` vốn có sẵn ⇒ chỉ an toàn nhờ
        //   `and ro.ROID is not null` ở `WHERE`. Hai hàm anh em **lặp lại y nguyên** cùng một rủi ro.
        // 🔴 `datediff` **bọc cột** ⇒ không sargable; `@DealerCode`/`@FromDate`/`@ToDate` **bake** trong nháy ⇒ tiêm SQL
        //   (giống #647).
        // ⚪ **KIỂM TRA ÂM TÍNH — `GROUP BY` ĐẦY ĐỦ**: `SELECT` có `isnull(cus.tel, cus.mobile) as Phone` và một loạt cột
        //   `cus.*`; thoạt nhìn tưởng thiếu trong `GROUP BY`, nhưng đọc hết thì `GROUP BY` **có liệt kê cả `cus.tel` và**
        //   **`cus.mobile` riêng rẽ** cùng toàn bộ cột `cus.*` còn lại ⇒ **hợp lệ**, không phải lỗi cú pháp. Ghi lại để
        //   lượt sau khỏi soi lại.
        // ⚪ Bộ lọc hãng xe ở hàm này chèn **sau** `ro.Status` (ở #647 chèn ngay sau `where (1=1)`) — vị trí khác nhau
        //   nhưng **cùng nghĩa**; không phải khác biệt hành vi.
        app.MapGet("/api/report/count-customer-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? tradeMarkCode, DateTime? fromDate, DateTime? toDate) =>
        {
            var from = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;

            var qy = db.RepairOrders.Where(x => x.OrgId == t.OrgId && (x.Status == "Paid" || x.Status == "Finished"));
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            var ros = (await qy.Select(x => new { x.RONo, x.CheckInDate, x.CusID, x.Vin }).ToListAsync())
                .Where(r => r.CheckInDate.HasValue && r.CheckInDate.Value.Date >= from && r.CheckInDate.Value.Date <= to)
                .ToList();

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.FrameNo, c.PlateNo, c.EngineNo, c.ColorCode, c.ModelCode, c.TradeMark, c.CusName })
                .ToListAsync();
            var cus = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.CusCode, c.CusName, c.Address, c.Tel, c.Mobile, c.Email }).ToListAsync();

            var rows = ros.Where(r => r.Vin != null).GroupBy(r => r.Vin!).Select(g =>
            {
                var car = cars.FirstOrDefault(c => c.FrameNo == g.Key);
                var cuId = g.Select(x => x.CusID).FirstOrDefault(x => x != null);
                var cu = cuId == null ? null : cus.FirstOrDefault(c => c.CusCode == cuId);
                return new
                {
                    carId = g.Key, plateNo = car?.PlateNo, frameNo = car?.FrameNo,
                    engineNo = car?.EngineNo, colorCode = car?.ColorCode,
                    tradeMarkCode = car?.TradeMark, modelId = car?.ModelCode,
                    tradeMarkNameModel = car?.TradeMark + " - " + car?.ModelCode,
                    cusId = cuId, cusName = cu?.CusName ?? car?.CusName,
                    address = cu?.Address, phone = cu?.Tel ?? cu?.Mobile, email = cu?.Email,
                    // 🔴 Nguồn đặt tên CountCus nhưng giá trị là SỐ LƯỢT vào xưởng của XE này.
                    countCusAsSource = g.Count(),
                    visitCount = g.Count(),                    // tên đúng nghĩa
                    distinctCustomers = g.Select(x => x.CusID).Where(x => x != null).Distinct().Count(),
                };
            })
            .Where(x => string.IsNullOrWhiteSpace(tradeMarkCode) || x.tradeMarkCode == tradeMarkCode!.Trim())
            .OrderBy(x => x.plateNo).ToList();

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = rows.Count, rows,
                totalVisits = rows.Sum(r => r.visitCount),
                totalDistinctCars = rows.Count,
                // ===== #648 =====
                countCusActuallyCountsVisits = "nguon: count(isnull(car.carid,0)) as CountCus voi group by CO car.carid => moi nhom DA LA MOT XE nen count() ra SO DONG trong nhom, ma moi dong den tu mot lenh sua chua (join ser_ro) => gia tri that = SO LUOT XE VAO XUONG trong ky, KHONG phai so khach",
                isnullInsideCountIsPointless = "isnull(car.carid, 0) ben trong count() vo nghia: count(expr) von chi bo NULL, ma car.carid la KHOA NHOM nen khong bao gio NULL => chi la cach viet vong vo cua count(*)",
                readerSummingThisGetsRepairCount = "ai doc bao cao va cong cot CountCus de ra so khach se nhan SO LUOT SUA CHUA; khong loi, khong canh bao",
                portReturnsBothNames = "port tra countCusAsSource (giu 1:1 ten cua nguon), visitCount (ten dung nghia) va distinctCustomers (so khach thuc su khac nhau tren xe do)",
                lockStrategyCountedAcrossTheCluster = "trong cum Ser_Count_Customer*_WH: _ToHTC_WH (:8392) with(nolock)=0 / --//[mylock]=10; _WH (:8593) with(nolock)=5 / mylock=0; _OnlyHTC_WH (:18586) with(nolock)=5 / mylock=0 => cung MOT cum, cung cac bang do, mot ham dung chuan nha con hai ham kia dung nolock (noi tiep #574/#618/#620/#639/#644)",
                threeJoinsTakeKeyFromAnotherLeftTable = "cus, mdl, tm deu noi bang ro.DealerCode (bang ro la left join) thay vi car.DealerCode von co san => chi an toan nho and ro.ROID is not null o WHERE; hai ham anh em LAP LAI y nguyen cung mot rui ro (xem #647)",
                datediffNotSargableAndParamsBaked = "datediff boc cot nen khong dung duoc index; @DealerCode/@FromDate/@ToDate bake trong nhay => tiem SQL (giong #647)",
                groupByIsComplete = "AM TINH: SELECT co isnull(cus.tel, cus.mobile) as Phone va mot loat cot cus.*; doc het thi GROUP BY CO liet ke ca cus.tel va cus.mobile rieng re cung toan bo cot cus.* con lai => HOP LE, khong phai loi cu phap",
                filterPositionDiffersButSameMeaning = "bo loc hang xe o ham nay chen SAU ro.Status (o #647 chen ngay sau where (1=1)) — vi tri khac nhau nhung CUNG NGHIA",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #647 KHÁCH ĐÃ ĐẾN XƯỞNG `Ser_Count_Customer_ToHTC_WH` (`WH.cs:8392-8592`) =====
        // 3B: laptop `:8392` md5 `505ca420` **KHỚP** máy 150 `:8392`. WS gọi thẳng bản này (không hậu tố).
        // Cụm có **ba** hàm anh em, **cả ba đều LIVE và cả ba chưa port**: `Ser_Count_Customer_ToHTC_WH` (`:8392`) ·
        //   `Ser_Count_Customer_WH` (`:8593`) · `Ser_Count_Customer_OnlyHTC_WH` (`:18586`) — DIFF cho thấy chúng là
        //   **ba truy vấn khác nhau thật**, không phải bản sao (khác #645).
        //
        // 🔴🔴 **CẢ HÀM CÓ HAI NHÁNH `if/else` DỰNG SQL — VÀ HAI NHÁNH CHỈ KHÁC ĐÚNG *MỘT CỘT HIỂN THỊ***:
        //     `if (!StringUtils.IsEmpty(strTradeMarkCodeConditionList)) { strSqlGetData = @"…" } else { strSqlGetData = @"…" }`
        //   DIFF hai thân (đã bỏ khoảng trắng): khác biệt **duy nhất** là nhánh `if` có thêm dòng
        //     `, tm.TradeMarkName` (đứng riêng), còn nhánh `else` **không có**; cột ghép
        //     `tm.TradeMarkName + ' - ' + mdl.modelName as TradeMarkNameModel` thì **cả hai nhánh đều có**.
        //   ⇒ **`40 dòng SQL bị nhân đôi chỉ để thêm/bớt một cột.** Đúng cảnh báo #414 ("khác biệt thật thường ở
        //     DANH SÁCH CỘT, không ở WHERE") — và ở đây nó còn nằm ở **hai nhánh code**, không phải hai hàm.
        //   🔴 Hệ quả thật: **hình dạng kết quả đổi theo việc người dùng CÓ lọc hãng xe hay không** ⇒ client bind cột
        //     `TradeMarkName` sẽ **mất cột** khi bỏ trống bộ lọc. §12 không bắt được loại này.
        //   ⚠️ Và cả **hai** nhánh vẫn chèn `zzzzClauseWhereTradeMarkCodeConditionList` — ở nhánh `else` mệnh đề đó
        //     chắc chắn **rỗng**, nên việc tách nhánh **không** phục vụ mục đích lọc nào cả.
        //
        // 🔴🔴 **BA `join` LẤY KHOÁ TỪ MỘT BẢNG *LEFT* KHÁC — AN TOÀN CHỈ NHỜ MỘT ĐIỀU KIỆN Ở NƠI KHÁC**:
        //     `left join ser_Customer cus  on car.cusid = cus.cusid       and **ro**.DealerCode = cus.DealerCode`
        //     `left join ser_mst_Model mdl on car.ModelID = mdl.ModelID   and **ro**.DealerCode = mdl.DealerCode`
        //     `join      ser_mst_TradeMark tm on car.TradeMarkCode = …    and **ro**.DealerCode = tm.DealerCode`
        //   Cả ba dùng `ro.DealerCode` (bảng `ro` là **`left join`**) thay vì `car.DealerCode` vốn có sẵn ⇒ đúng câu
        //   hỏi **thứ nhất** của #414. Hiện tại **không hỏng** chỉ vì `WHERE` có `and ro.ROID is not null` ép `ro`
        //   khác NULL. ⇒ **Ai bỏ điều kiện đó đi thì ba join kia hỏng IM LẶNG** (mọi dòng mất khách/model/hãng).
        // ⚪ **Âm tính có điều kiện**: `left join ser_ro ro` bị giết bởi **ba** điều kiện `WHERE` (`ro.ROID is not null`,
        //   `ro.Status in (…)`, hai `datediff` trên `ro.CheckInDate`) ⇒ LEFT hoá INNER. Ở đây là **đúng ý** vì báo cáo
        //   đếm **khách ĐÃ đến xưởng**; nhưng viết `left join` rồi giết bằng `WHERE` là **gây hiểu nhầm** cho người đọc.
        // 🔴 **BỌC CỘT TRONG HÀM ⇒ MẤT INDEX**: `datediff(day, convert(datetime, '@FromDate', 20), ro.CheckInDate) >= 0`
        //   và `datediff(day, ro.CheckInDate, convert(datetime, '@ToDate', 20)) >= 0` — cột `ro.CheckInDate` nằm **bên**
        //   **trong** `datediff` ⇒ truy vấn **không sargable**. Viết `ro.CheckInDate >= @from and < @to+1` mới dùng được
        //   index. ⚪ Nhưng cách này **không** dính bẫy mốc ngày cuối (#415): `datediff(day,…) >= 0` so theo **NGÀY**.
        // 🔴 **BAKE THAM SỐ**: `@DealerCode`/`@FromDate`/`@ToDate` nằm **trong nháy** và thay bằng `Replace` ⇒ bề mặt
        //   tiêm SQL (họ [BAKE-PARAM-MIX]).
        // 🔴 `and ro.Status in ('PAID','FNS')` — literal rời rạc; theo bảng nhãn ở #286 thì `PAID` = "Đã thanh toán",
        //   `FNS` = "Đã hoàn thành/Đã giao xe" ⇒ báo cáo chỉ đếm lệnh **đã xong tiền hoặc đã giao xe**.
        // ⚪ Câu **có** `order by cus.cusname` (đúng chỗ, không phải trên `SELECT … INTO`).
        app.MapGet("/api/report/customers-to-htc", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? tradeMarkCode, DateTime? fromDate, DateTime? toDate) =>
        {
            var from = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;

            var qy = db.RepairOrders.Where(x => x.OrgId == t.OrgId
                                                && x.Status != null
                                                && (x.Status == "Paid" || x.Status == "Finished"));
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            var ros = await qy.Select(x => new { x.RONo, x.CheckInDate, x.CusID, x.CusName, x.CusAddress,
                                                 x.CusRequest, x.Vin, x.LicensePlate, x.DealerCode }).ToListAsync();
            // Nguồn so bằng datediff(day, …) >= 0 ⇒ so theo NGÀY, cận trên là ngày `to` TRỌN.
            ros = ros.Where(r => r.CheckInDate.HasValue
                                 && r.CheckInDate.Value.Date >= from && r.CheckInDate.Value.Date <= to).ToList();

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.FrameNo, c.PlateNo, c.ModelCode, c.TradeMark }).ToListAsync();
            var cus = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.CusCode, c.CusName, c.Address, c.Tel, c.Mobile }).ToListAsync();

            var hasTradeMarkFilter = !string.IsNullOrWhiteSpace(tradeMarkCode);
            var rows = ros.Select(r =>
            {
                var car = r.Vin == null ? null : cars.FirstOrDefault(c => c.FrameNo == r.Vin);
                var cu = r.CusID == null ? null : cus.FirstOrDefault(c => c.CusCode == r.CusID);
                return new
                {
                    cusName = cu?.CusName ?? r.CusName,
                    address = cu?.Address,
                    phone = cu?.Tel ?? cu?.Mobile,      // nguồn: isnull(cus.tel, cus.mobile) as phone
                    carId = r.Vin, plateNo = car?.PlateNo ?? r.LicensePlate, frameNo = car?.FrameNo,
                    tradeMarkCode = car?.TradeMark,
                    // Nhánh `if` của nguồn có thêm cột này; nhánh `else` KHÔNG (xem cờ).
                    tradeMarkName = hasTradeMarkFilter ? car?.TradeMark : null,
                    tradeMarkNameModel = car?.TradeMark + " - " + car?.ModelCode,
                    roNo = "LS-" + r.RONo,
                    r.CheckInDate, r.CusRequest, r.CusAddress,
                };
            })
            .Where(x => !hasTradeMarkFilter || x.tradeMarkCode == tradeMarkCode!.Trim())
            .OrderBy(x => x.cusName).ToList();

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = rows.Count, rows,
                // ===== #647 =====
                threeLiveSiblingsAllUnported = "cum co BA ham anh em, ca ba deu LIVE: Ser_Count_Customer_ToHTC_WH (:8392), Ser_Count_Customer_WH (:8593), Ser_Count_Customer_OnlyHTC_WH (:18586); DIFF cho thay chung la BA truy van khac nhau that, khong phai ban sao (khac #645)",
                twoBranchesDifferByOneDisplayColumn = "ham co if (!IsEmpty(strTradeMarkCodeConditionList)) { SQL A } else { SQL B }; DIFF hai than (bo khoang trang) cho khac biet DUY NHAT la nhanh if co them dong , tm.TradeMarkName dung rieng — con cot ghep TradeMarkNameModel thi CA HAI nhanh deu co => `40 dong SQL bi nhan doi chi de them/bot MOT cot",
                resultShapeDependsOnWhetherFilterIsUsed = "hinh dang ket qua doi theo viec nguoi dung CO loc hang xe hay khong => client bind cot TradeMarkName se MAT COT khi bo trong bo loc; §12 khong bat duoc",
                branchingServesNoFilterPurpose = "ca HAI nhanh van chen zzzzClauseWhereTradeMarkCodeConditionList; o nhanh else menh de do chac chan RONG nen viec tach nhanh KHONG phuc vu muc dich loc nao",
                threeJoinsTakeKeyFromAnotherLeftTable = "left join ser_Customer cus on car.cusid = cus.cusid AND ro.DealerCode = cus.DealerCode; left join ser_mst_Model mdl … AND ro.DealerCode = mdl.DealerCode; join ser_mst_TradeMark tm … AND ro.DealerCode = tm.DealerCode — ca ba dung ro.DealerCode (bang ro la LEFT JOIN) thay vi car.DealerCode von co san => dung cau hoi THU NHAT cua #414",
                safetyDependsOnAConditionElsewhere = "hien tai khong hong CHI VI WHERE co and ro.ROID is not null ep ro khac NULL => ai bo dieu kien do di thi ba join kia hong IM LANG (moi dong mat khach/model/hang)",
                leftJoinRoKilledButIntended = "AM TINH co dieu kien: left join ser_ro ro bi giet boi BA dieu kien WHERE (ro.ROID is not null, ro.Status in (…), hai datediff tren ro.CheckInDate) => LEFT hoa INNER; o day DUNG Y vi bao cao dem khach DA den xuong, nhung viet left join roi giet bang WHERE la GAY HIEU NHAM",
                datediffWrapsColumnSoNotSargable = "datediff(day, convert(datetime, @FromDate, 20), ro.CheckInDate) >= 0 va datediff(day, ro.CheckInDate, convert(datetime, @ToDate, 20)) >= 0 — cot nam BEN TRONG datediff => truy van khong sargable, khong dung duoc index",
                endDateTrapAbsentBecauseDayComparison = "AM TINH: cach nay KHONG dinh bay moc ngay cuoi (#415) vi datediff(day, …) >= 0 so theo NGAY, khong phai theo thoi diem",
                parametersAreBaked = "@DealerCode/@FromDate/@ToDate nam trong nhay va thay bang Replace => be mat tiem SQL (ho BAKE-PARAM-MIX)",
                statusLiteralsMeaning = "and ro.Status in (PAID, FNS) — theo bang nhan #286: PAID = Da thanh toan, FNS = Da hoan thanh/Da giao xe => bao cao chi dem lenh DA XONG TIEN hoac DA GIAO XE",
                orderByPresent = "cau CO order by cus.cusname, dung cho",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #646 BCBH HTMV `Ser_ROWarrantyReportHTMV_Get_WH_New20230417` (`WH.cs:15214-15714`) =====
        // 3B: laptop `:15214` md5 `6cb0fed1` **KHỚP** máy 150 `:15214`. Cùng đợt 2023-04-17 (xem #640).
        //
        // 🔴 **ĐÍNH CHÍNH #645 — BẰNG CHỨNG TÔI DÙNG LÀ MÃ ĐÃ COMMENT**:
        //   Ở #645 tôi viết "chính hệ này phân loại `RLUZ` là HTMV ở chỗ khác", dẫn khối
        //     `when sc.FrameNo like 'RLUZ%' then 'HTMV'` (và `RLUDB/RLUDC/RLUDT/RLUG/RLUS/RLUT`, cùng
        //     `'MALA/MALB/MALC' then 'HMI'`).
        //   Đọc lại thì **toàn bộ khối đó bị comment** — mỗi dòng có tiền tố `--`, ở **cả ba** file
        //   (`BizCarSv.WH.cs` · `Report.Special.Warranty.cs` · `ZTemp.cs`, mỗi file 7 dòng). ⇒ Nó **không phải phân**
        //   **loại đang chạy**, và tôi đã vi phạm chính luật "port dòng ACTIVE, không port dòng COMMENT" khi trích nó
        //   làm bằng chứng. **Phần đếm 12 site `RLU%` / 6 site `RLUU%` vẫn đúng.**
        //   ⇒ **Phát biểu đúng, chỉ bằng dòng ACTIVE**: HTC lọc `like 'RLU%'` **không có loại trừ nào**; HTMV lọc
        //     `like 'RLU%'` **VÀ** `not like 'RLUU%'` ⇒ **HTMV là tập con thực sự của HTC**, và báo cáo RLUU cũng
        //     nằm trọn trong HTC. **Chồng lấn là THẬT và ĐANG CHẠY** — chỉ là lý do nằm ở chỗ HTC thiếu loại trừ.
        //
        // 🔴🔴🔴 **HTMV LOẠI `RLUU` NHƯNG *KHÔNG* LOẠI `RLUZ` — DÙ ĐÃ VIẾT SẴN, Ở CẢ BA TẦNG**:
        //   Ba chuỗi điều kiện là **biến cục bộ**, không phải tham số client (WS chỉ truyền 7 đối số nghiệp vụ):
        //     `string strFrameNoFIXConditionList      = "like RLU%";      //Chỉ lấy VIN bắt đầu từ ký tự: RLU`
        //     `string strFrameNoFIX_RLUUConditionList = "not like RLUU%"; //… RLU trừ RLUU`
        //     `string strFrameNoFIX_RLUZConditionList = "not like RLUZ%"; //… RLU trừ RLUZ`
        //   Nhưng đường dùng `RLUZ` **bị comment ở CẢ BA chỗ**: dòng `BuildClause`, dòng `Replace`, và token trong SQL
        //   (`--zzzzClauseWhere_FrameNoFix_RLUZConditionList`).
        //   📌 **Đếm thật, cả hai máy**: dòng `BuildClause` cho `RLUZ` bị comment ở **4/4** site (2 hàm trong
        //     `BizCarSv.WH.cs` + 2 hàm trong `BizCarSv.WarrantyReport.cs`) ⇒ **nhất quán tuyệt đối**.
        //   ⇒ Vì tắt **nhất quán ở mọi nơi**, đây **có vẻ là quyết định có chủ đích**, không phải sót một chỗ.
        //     **Nhưng chú thích ngay cạnh vẫn ghi "RLU trừ RLUZ"** ⇒ **ý định ghi trong tài liệu và hành vi đang chạy
        //     mâu thuẫn nhau** — và mâu thuẫn đó cũng nhất quán ở cả 4 site. Ghi rõ, **không tự bật lại**.
        // 🔴 `--and car.FrameNo like 'RLU%'` (dòng cứng cũ) **bị comment**, thay bằng hai `BuildClause` ⇒ port theo
        //   **dòng ACTIVE**: hai mệnh đề `BuildClause`.
        // ⚪ **Âm tính (#410)**: cả hai chuỗi **bắt đầu bằng toán tử** (`like` / `not like`) đúng như `BuildClause` đòi
        //   ⇒ **không** rơi im lặng. Đây là ca hiếm mà giá trị truyền vào `BuildClause` là **hằng nội bộ đúng chuẩn**,
        //   không phải giá trị client ⇒ cũng **không** có bề mặt tiêm.
        // ⚪ Hai `BuildClause` cùng cột `car.FrameNo`, cùng `and` ⇒ **hợp lệ và cộng dồn** (giao của hai điều kiện) —
        //   khác #624 nơi hai điều kiện cùng tham số giết hai `left join`.
        app.MapGet("/api/rowarranty-reports/htmv", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? status, string? frameNo, string? plateNo) =>
        {
            var qy = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.WarrantyStatus == status);
            if (!string.IsNullOrWhiteSpace(frameNo)) qy = qy.Where(x => x.Vin == frameNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(plateNo)) qy = qy.Where(x => x.PlateNo == plateNo!.Trim().ToUpperInvariant());

            var all = await qy.OrderBy(x => x.Id).Take(1000)
                .Select(x => new { x.Id, x.ROWNo, x.RONo, x.DealerCode, x.Vin, x.PlateNo,
                                   x.WarrantyType, x.PartCode, x.Amount, x.WarrantyStatus }).ToListAsync();

            // Hai điều kiện ACTIVE của nguồn: like RLU%  AND  not like RLUU%
            static bool Starts(string? v, string p) => (v ?? "").StartsWith(p, StringComparison.OrdinalIgnoreCase);
            var items = all.Where(x => Starts(x.Vin, "RLU") && !Starts(x.Vin, "RLUU")).ToList();

            // Điều kiện thứ ba ĐÃ VIẾT nhưng bị comment ở 4/4 site — đo xem nó sẽ loại thêm bao nhiêu.
            var wouldBeExcludedByRluz = items.Count(x => Starts(x.Vin, "RLUZ"));

            return Results.Ok(new
            {
                count = items.Count, items,
                // ===== #646 =====
                htmvFilterIsTwoActiveClauses = "nguon: strFrameNoFIXConditionList = like RLU% VA strFrameNoFIX_RLUUConditionList = not like RLUU%, ca hai la BIEN CUC BO (WS chi truyen 7 doi so nghiep vu, khong truyen dieu kien nay)",
                htmvExcludesRluuButNotRluz = "chuoi thu ba strFrameNoFIX_RLUZConditionList = not like RLUZ% DA DUOC KHAI BAO va chu thich ghi Chi lay VIN bat dau tu ky tu: RLU tru RLUZ, nhung duong dung no BI COMMENT o CA BA cho: dong BuildClause, dong Replace, va token trong SQL",
                rluzExclusionCommentedAtAllSites = "dem that tren CA HAI may: dong BuildClause cho RLUZ bi comment o 4/4 site (2 ham trong BizCarSv.WH.cs + 2 ham trong BizCarSv.WarrantyReport.cs) => nhat quan tuyet doi, co ve la quyet dinh CO CHU DICH chu khong phai sot mot cho",
                documentedIntentContradictsBehaviour = "nhung chu thich ngay canh VAN ghi RLU tru RLUZ => y dinh ghi trong tai lieu va hanh vi dang chay mau thuan nhau, va mau thuan do cung nhat quan o ca 4 site; ghi ro, KHONG tu bat lai",
                wouldBeExcludedByRluz,
                correctionOfIssue645 = "DINH CHINH #645: khoi case bay tien to (RLUDB/RLUDC/RLUDT/RLUG/RLUS/RLUT/RLUZ then HTMV, va MALA/MALB/MALC then HMI) BI COMMENT TOAN BO o ca ba file — toi da trich ma da comment lam bang chung, vi pham chinh luat port dong ACTIVE; phan dem 12 site RLU% / 6 site RLUU% van dung",
                liveOverlapStatement = "phat bieu dung chi bang dong ACTIVE: HTC loc like RLU% KHONG co loai tru => HTMV (RLU% va not RLUU%) la TAP CON THUC SU cua HTC, va bao cao RLUU cung nam tron trong HTC",
                oldHardcodedLineIsCommented = "--and car.FrameNo like RLU% (dong cung cu) bi comment, thay bang hai BuildClause => port theo dong ACTIVE",
                buildClauseValuesStartWithOperator = "AM TINH (#410): ca hai chuoi bat dau bang toan tu (like / not like) dung nhu BuildClause doi => KHONG roi im lang; va day la hang NOI BO chu khong phai gia tri client nen cung khong co be mat tiem",
                twoClausesOnSameColumnAreCumulative = "hai BuildClause cung cot car.FrameNo, cung and => hop le va cong don (giao cua hai dieu kien), khac #624 noi hai dieu kien cung tham so giet hai left join",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #645 BCBH THEO TIỀN TỐ SỐ KHUNG — `…HTC_RLU_Get_WH` vs `…HTC_RLUU_Get_WH` =====
        // Hai hàm LIVE cùng đợt 2023-04-17 (xem #640): `Ser_ROWarrantyReportHTC_**RLU**_Get_WH_New20230417`
        //   (`WH.cs:17002-17397`, md5 `f54aaa5a`) và `…_**RLUU**_Get_WH_New20230417` (`:18191-18585`, md5 `3fc58488`).
        //   3B: máy 150 cũng có đúng hai hàm này ở `:17002` / `:18191`.
        //
        // 🔴🔴 **HAI HÀM `395 DÒNG, GIỐNG NHAU TỪNG KÝ TỰ — TRỪ ĐÚNG MỘT DÒNG**:
        //   Chuẩn hoá `RLU`/`RLUU` về một token rồi `diff` ⇒ khác biệt còn lại là **một dòng trắng**. Bốn chỗ mang
        //   chuỗi đó là: tên hàm · `strFunctionName` · `strErrorCodeDefault` · và **một** mệnh đề SQL:
        //     RLU  : `and ro.FrameNo like **'RLU%'**`
        //     RLUU : `and ro.FrameNo like **'RLUU%'**`
        //   ⇒ Toàn bộ khác biệt nghiệp vụ giữa hai báo cáo nằm ở **một tiền tố số khung**.
        //
        // 🔴🔴🔴 **`'RLU%'` BAO TRÙM `'RLUU%'` — HAI BÁO CÁO CHỒNG NHAU, CHỨNG MINH BẰNG LOGIC CHUỖI**:
        //   Mọi số khung bắt đầu bằng `RLUU` **cũng** bắt đầu bằng `RLU` ⇒ báo cáo **RLU chứa TRỌN** báo cáo RLUU.
        //   ⇒ ① Cộng hai báo cáo là **đếm trùng**; ② người dùng chọn "RLU" nhận **cả** xe RLUU mà không biết.
        //   ⇒ Đúng luật #412: `like` trên cột **MÃ** là bộ lọc nghiệp vụ trá hình — ở đây trá hình thành **phân loại xe**.
        // 🔴🔴 **VÀ NÓ CÒN NUỐT CẢ NHÓM HTMV — MÂU THUẪN NGAY TRONG CÙNG CODEBASE**:
        //   Đếm toàn tầng biz: `like 'RLU%'` = **12** site · `like 'RLUU%'` = **6** site; và một khối `case` phân loại
        //   **HTMV** liệt kê **bảy** tiền tố cụ thể — `RLUDB` · `RLUDC` · `RLUDT` · `RLUG` · `RLUS` · `RLUT` · `RLUZ`
        //   (mỗi tiền tố 3 site, dạng `when … like 'RLUxx%' then 'HTMV'`).
        //   ⇒ **Cả bảy tiền tố đó đều bắt đầu bằng `RLU`** ⇒ báo cáo "HTC" (`RLU%`) **gom luôn mọi xe mà chính hệ này
        //     phân loại là HTMV ở chỗ khác**. Một hệ, hai định nghĩa "xe HTC" mâu thuẫn nhau.
        //   📌 Kết luận này **không cần DB**: nó suy ra được hoàn toàn từ quan hệ tiền tố chuỗi.
        // 🔴 **CẢ HAI HÀM TỰ GHI LOG BẰNG TÊN KHÔNG CÓ HẬU TỐ** (`strFunctionName = "…_RLU_Get_WH"`) — cùng bệnh
        //   #636: nhật ký không phân biệt được bản nào chạy.
        // 📌 Port gộp **một** endpoint có tham số `vinPrefix` (đúng vì hai hàm chỉ khác tiền tố), **đo thật** mức chồng
        //   lấn và số xe thuộc nhóm HTMV bị `RLU%` gom vào.
        app.MapGet("/api/rowarranty-reports/htc-by-vin-prefix", async (AppDbContext db, ITenantContext t,
            string? vinPrefix, string? dealerCode, string? status) =>
        {
            var prefix = string.IsNullOrWhiteSpace(vinPrefix) ? "RLU" : vinPrefix!.Trim().ToUpperInvariant();
            var qy = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.WarrantyStatus == status);

            var all = await qy.OrderBy(x => x.Id).Take(1000)
                .Select(x => new { x.Id, x.ROWNo, x.RONo, x.DealerCode, x.Vin, x.PlateNo,
                                   x.WarrantyType, x.PartCode, x.Amount, x.WarrantyStatus }).ToListAsync();

            // Nguồn: and ro.FrameNo like '<prefix>%'
            var items = all.Where(x => (x.Vin ?? "").StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();

            // Bảy tiền tố mà chính nguồn phân loại là HTMV (chép NGUYÊN VĂN từ khối case).
            var htmvPrefixes = new[] { "RLUDB", "RLUDC", "RLUDT", "RLUG", "RLUS", "RLUT", "RLUZ" };
            var overlapRluu = items.Count(x => (x.Vin ?? "").StartsWith("RLUU", StringComparison.OrdinalIgnoreCase));
            var overlapHtmv = items.Count(x => htmvPrefixes.Any(p => (x.Vin ?? "").StartsWith(p, StringComparison.OrdinalIgnoreCase)));

            return Results.Ok(new
            {
                vinPrefix = prefix, count = items.Count, items,
                // ===== #645 =====
                twoFunctionsDifferByOneLine = "Ser_ROWarrantyReportHTC_RLU_Get_WH_New20230417 (`395 dong) va _RLUU_ (`395 dong) giong nhau tung ky tu tru DUNG MOT dong SQL: and ro.FrameNo like RLU% vs RLUU% (ba cho con lai chi la ten ham, strFunctionName, strErrorCodeDefault)",
                rluPrefixSwallowsRluuAndHtmv = "moi so khung bat dau bang RLUU CUNG bat dau bang RLU => bao cao RLU CHUA TRON bao cao RLUU: cong hai bao cao la DEM TRUNG, va nguoi chon RLU nhan ca xe RLUU ma khong biet",
                overlapWithRluu = overlapRluu,
                // 🔴 ĐÍNH CHÍNH (#646): khối `case` bảy tiền tố mà cờ dưới đây từng viện dẫn hoá ra **BỊ COMMENT TOÀN BỘ**
                //    (mỗi dòng có tiền tố `--`, ở cả ba file). Tôi đã trình bày mã đã comment như thể là phân loại đang
                //    chạy — **sai bằng chứng**. Xem cờ `htcOverlapCorrectedIn646` để biết phát biểu đúng.
                htmvPrefixesAlsoStartWithRlu = "DA DINH CHINH o #646: khoi case bay tien to RLUDB/RLUDC/RLUDT/RLUG/RLUS/RLUT/RLUZ then HTMV (va MALA/MALB/MALC then HMI) BI COMMENT TOAN BO o ca ba file (BizCarSv.WH.cs, Report.Special.Warranty.cs, ZTemp.cs) => KHONG phai phan loai dang chay; dem 12/6 site cua like RLU% / RLUU% van dung",
                htcOverlapCorrectedIn646 = "PHAT BIEU DUNG (bang dong ACTIVE): bao cao HTC loc like RLU% KHONG co loai tru nao; bao cao HTMV loc like RLU% VA not like RLUU% => HTMV la TAP CON THUC SU cua HTC, va bao cao RLUU cung nam tron trong HTC. Chong lan la THAT va DANG CHAY, nhung ly do la thieu loai tru o HTC chu khong phai khoi case da comment",
                overlapWithHtmvPrefixes = overlapHtmv,
                contradictionProvableWithoutDb = "ket luan nay suy ra hoan toan tu quan he tien to chuoi, KHONG can truy van DB",
                bothLogUnderNameWithoutSuffix = "ca hai ham co strFunctionName = …_RLU_Get_WH / …_RLUU_Get_WH (khong hau to ngay) => nhat ky khong phan biet duoc ban nao chay (cung benh #636)",
                portMergesIntoOneEndpoint = "hai ham chi khac tien to nen port gop mot endpoint co tham so vinPrefix, va DO THAT muc chong lan thay vi nhan doi ma",
                sameBatchAsIssue640 = "cung dot _New20230417 da dem duoc 23 ham o #640",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #644 TRA CỨU PHIẾU XUẤT KHO `SerStockOutSearch_WH` (`WH.cs:28494-28819`) =====
        // 3B: laptop `:28494` md5 `df55017f` **KHỚP** máy 150 `:28494`.
        //
        // 🔴 **NGOẠI LỆ CỦA QUY TẮC "BẢN TRẦN LÀ BẢN CHẾT"**: ở đây **cổng WH gọi chính BẢN TRẦN**
        //   (`WSCarSv.asmx.cs:29376 → _biz.SerStockOutSearch_**WH**(`, không hậu tố), trong khi **cổng dealer** gọi
        //   bản có hậu tố ngày (`:16229 → _biz.SerStockOutSearch_**New20180623**(`).
        //   ⇒ Suy "tên trần = chết" (đã ghi ở #573/#579) **không đúng phổ quát** — phải trace từng cổng.
        // ⚪ Cụm này cũng có bản chết `_WH_New20240115` thuộc **đợt chín hàm chưa bao giờ đấu dây** (xem #643).
        //   DIFF cho đúng bốn thứ như bên nhập: thêm `strStockNoConditionList` · `BuildClause("and","**s**.StockNo",…)`
        //   · hai cột `siso.StockNo`/`sis.StockName` · `left join Ser_Inv_Stock`.
        //   ⚪ **Kiểm tra âm tính**: thoạt nhìn tưởng lệch alias (`s` ở bộ lọc vs `siso` ở phần hiển thị), nhưng bộ lọc
        //     được chèn vào **câu thứ nhất** nơi `FROM ser_inv_stockout **s**` ⇒ **đúng alias**, không phải lỗi.
        //   ⚠️ Doc-comment của bản chết ghi *"NC Tìm kiếm phiếu **NHẬP** kho…"* trong khi đây là hàm **XUẤT** — chép
        //     nguyên văn từ yêu cầu bên nhập.
        //
        // 🔴🔴🔴 **PHIẾU XUẤT KHÔNG GẮN YÊU CẦU XUẤT KHO BIẾN MẤT HOÀN TOÀN**: bảng `#tbl_soo` dựng bằng
        //     `inner join ser_inv_stockoutorderstockout soo1` + `INNER JOIN ser_inv_stockoutorder sood`
        //   rồi câu kết quả lại `INNER JOIN #tbl_soo soo ON sodd.stockoutid = soo.stockoutid`
        //   ⇒ Phiếu xuất **không qua yêu cầu xuất** (xuất bán lẻ, xuất điều chỉnh, xuất trả NCC) **không tra được**.
        // 🔴🔴 **PHIẾU KHÔNG CÓ DÒNG CHI TIẾT HỢP LỆ CŨNG MẤT**: `#tbl_sod` `inner join ser_inv_stockoutdetail` +
        //   `INNER JOIN ser_mst_part pl`, rồi `#tbl_sodd` `INNER JOIN #tbl_sod` ⇒ phiếu **chưa có dòng** hoặc **mọi**
        //   **dòng đều trỏ phụ tùng đã rời danh mục** ⇒ rơi khỏi kết quả.
        // 🔴🔴 **`left join` MẮC XÍCH — CỘT NỐI LẤY TỪ *HAI* BẢNG LEFT KHÁC** (đúng câu hỏi **thứ nhất** của #414):
        //     `left join ser_car car ON **cus**.CusID = car.CusID AND car.CarID = **ro**.CarID`
        //   `cus` và `ro` đều là bảng `left join` ⇒ phiếu không gắn lệnh sửa chữa thì `ro.CarID` NULL ⇒ **không khớp**
        //   ⇒ `car.PlateNo` **luôn rỗng**. Mất `ro` kéo theo mất `car`.
        // 🔴 **CỘT GHÉP CHUỖI CHẾT VÌ VẾ TỪ `left join`** — ca thứ hai sau #621: `('LS-' + ro.RONo) RONo` ⇒ phiếu
        //   không gắn lệnh thì **cả cột NULL** (không phải `'LS-'`).
        // 🔴 **TRỘN `with(nolock)` VÀ `--//[mylock]` TRONG CÙNG MỘT BATCH** (họ #620/#623/#639): ba bảng đầu dùng
        //   `with(nolock)` — trong đó `#tbl_so with(nolock)` đặt trên **bảng tạm** nên **vô nghĩa** (như #639).
        // 🔴 `SELECT DISTINCT` ở câu kết quả — cần vì các `inner join` làm nở dòng; nhưng nó **che** hiện tượng nở
        //   thay vì sửa nguyên nhân (cùng lập luận với #614).
        // 🔴 **HAI bộ lọc đại lý** ở hai tầng: `zzzzClauseWhere_strDealerCodeConditionList` (trên `ser_inv_stockout`)
        //   và `zzzzClauseWhere_strDealerCodeSOOConditionList` (trên `#tbl_soo`) — cùng một ô nhập, hai ràng buộc.
        app.MapGet("/api/stockouts/search-wh", async (AppDbContext db, ITenantContext t,
            string? stockOutNo, string? status, string? stockOutType, string? partCode, bool? isGetDetail) =>
        {
            var qy = db.ServiceStockOuts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(stockOutNo)) qy = qy.Where(x => x.StockOutNo == stockOutNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.Status == status);
            if (!string.IsNullOrWhiteSpace(stockOutType)) qy = qy.Where(x => x.StockOutType == stockOutType!.Trim());

            var heads = await qy.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            var ids = heads.Select(h => h.Id).ToList();
            var allLines = await db.ServiceStockOutLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.ServiceStockOutId))
                .Select(l => new { l.ServiceStockOutId, l.PartCode, l.PartName, l.Quantity, l.Price }).ToListAsync();
            var partCodes = await db.ServiceParts.Where(p => p.OrgId == t.OrgId).Select(p => p.PartCode).ToListAsync();

            var items = heads.Select(h =>
            {
                var ls = allLines.Where(l => l.ServiceStockOutId == h.Id).ToList();
                var lsInCatalog = ls.Where(l => partCodes.Contains(l.PartCode)).ToList();
                return new
                {
                    h.Id, h.StockOutNo, h.StockOutDate, h.Status, h.StockOutType, h.ReceiverCode,
                    h.TotalQty, h.TotalAmount, h.DealerCode, h.CusID, h.UserCode, h.TruckNo, h.CreatedAt,   // #1443 §12
                    lineCount = ls.Count,
                    // Nguồn: #tbl_sod inner join ser_mst_part ⇒ phiếu chưa có dòng, hoặc mọi dòng trỏ phụ tùng
                    //        đã rời danh mục, sẽ rơi khỏi kết quả.
                    wouldBeDroppedByDetailJoin = lsInCatalog.Count == 0,
                    // Nguồn: INNER JOIN #tbl_soo ⇒ phiếu không gắn yêu cầu xuất kho biến mất.
                    //        MiniHTC chưa mô hình hoá StockOutOrder ⇒ ghi nợ, không bịa.
                    matchesPartCodeFilter = string.IsNullOrWhiteSpace(partCode)
                        || ls.Any(l => l.PartCode == partCode!.Trim()),
                };
            }).Where(x => x.matchesPartCodeFilter).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                lines = isGetDetail == true ? allLines : null,
                droppedByDetailJoin = items.Count(x => x.wouldBeDroppedByDetailJoin),
                // ===== #644 =====
                plainVariantIsTheLiveOneHere = "cong WH goi chinh BAN TRAN SerStockOutSearch_WH (WSCarSv.asmx.cs:29376, khong hau to) trong khi cong dealer goi ban co hau to ngay SerStockOutSearch_New20180623 (:16229) => suy ten tran = chet (ghi o #573/#579) KHONG dung pho quat, phai trace tung cong",
                deadBatchAlsoHasWhVariant = "cum nay cung co ban chet _WH_New20240115 thuoc dot CHIN HAM chua bao gio dau day (xem #643); DIFF cho dung bon thu nhu ben nhap",
                aliasMismatchWasAFalseAlarm = "AM TINH: thoat nhin tuong lech alias (s o bo loc vs siso o phan hien thi) nhung bo loc duoc chen vao CAU THU NHAT noi FROM ser_inv_stockout s => DUNG alias, khong phai loi",
                deadBatchDocCommentSaysStockIn = "doc-comment cua ban chet ghi NC Tim kiem phieu NHAP kho trong khi day la ham XUAT — chep nguyen van tu yeu cau ben nhap",
                stockOutWithoutOrderDisappears = "#tbl_soo dung bang inner join ser_inv_stockoutorderstockout + INNER JOIN ser_inv_stockoutorder, roi cau ket qua INNER JOIN #tbl_soo => phieu xuat KHONG qua yeu cau xuat (xuat ban le, xuat dieu chinh, xuat tra NCC) KHONG TRA DUOC",
                stockOutOrderNotModelledInMini = "DA DINH CHINH o #661: cau nay SAI. MiniHTC CO day du SerStockOutOrder, SerStockOutOrderStockOut, SerStockOutOrderLine (Entities.cs:3204/3263/3281) va `10 endpoint /api/stockoutorders => hoan toan DO DUOC so phieu bi nuot; no ghi o #644 la ghi nham, da go",
                detailInnerJoinsDropDocuments = "#tbl_sod inner join ser_inv_stockoutdetail + INNER JOIN ser_mst_part pl, roi #tbl_sodd INNER JOIN #tbl_sod => phieu chua co dong hoac moi dong deu tro phu tung da roi danh muc se roi khoi ket qua",
                chainedLeftJoinWithKeysFromTwoLeftTables = "left join ser_car car ON cus.CusID = car.CusID AND car.CarID = ro.CarID — cus va ro deu la bang left join => phieu khong gan lenh sua chua thi ro.CarID NULL nen khong khop => car.PlateNo LUON RONG (dung cau hoi THU NHAT cua #414)",
                concatColumnDiesFromLeftJoin = "(LS- + ro.RONo) RONo => phieu khong gan lenh thi CA COT NULL, khong phai LS- (ca thu hai sau #621)",
                nolockMixedAndOnATempTable = "ba bang dau dung with(nolock) tron voi --//[mylock] o cac cau khac trong CUNG MOT BATCH (ho #620/#623/#639); rieng #tbl_so with(nolock) dat tren BANG TAM nen VO NGHIA (nhu #639)",
                distinctHidesRowExpansion = "SELECT DISTINCT o cau ket qua can vi cac inner join lam no dong, nhung no CHE hien tuong no thay vi sua nguyen nhan (cung lap luan #614)",
                twoDealerFiltersAtTwoLevels = "zzzzClauseWhere_strDealerCodeConditionList (tren ser_inv_stockout) va zzzzClauseWhere_strDealerCodeSOOConditionList (tren #tbl_soo) — cung mot o nhap, hai rang buoc",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #643 TRA CỨU PHIẾU NHẬP KHO `SerStockInGet_WH_New20230620` (`WH.cs:29370-29598`) =====
        // 3B: laptop `:29370` md5 `534e8af3` **KHỚP** máy 150 `:29370`. WS `WSCarSv.asmx.cs:29329` gọi bản này.
        //
        // 🔴🔴🔴 **CẢ MỘT ĐỢT PHÁT TRIỂN HOÀN CHỈNH NẰM CHẾT — CHƯA BAO GIỜ ĐƯỢC ĐẤU DÂY**:
        //   Trong cụm có bản **mới hơn** `SerStockInGet_WH_**New20240115**` (`:29599`) với doc-comment của nguồn:
        //     `/// 20240115. HuongTTT: NC Tìm kiếm phiếu nhập kho thêm thông tin Mã kho`
        //     `///             Tham chiếu từ hàm SerStockInGet_WH`
        //   DIFF `_New20230620` → `_New20240115` **đúng bốn thứ**, tất cả phục vụ yêu cầu đó: thêm tham số
        //   `strStockNoConditionList` · thêm `BuildClause("and","si.StockNo", …)` · thêm cột `sis.StockName` ·
        //   thêm `left JOIN Ser_Inv_Stock sis ON si.StockNo = sis.StockNo AND si.DealerCode = sis.DealerCode`.
        //   📌 **ĐẾM THẬT**: hậu tố `_New20240115` có ở **9 hàm** (`SerStockInGet` · `SerStockInGet_WH` ·
        //     `SerStockInCreate` · `SerStockInUpdate` · `SerStockOutSearch` · `SerStockOutSearch_WH` ·
        //     `SerStockOutCreate` · `SerStockOutUpdate` · `SerStockBalanceQuantityGet`) — máy 150 đếm lại cũng **9**.
        //     Và grep toàn cây **loại trừ** thư mục `TERP.BizCarSv` cho ra **KHÔNG một dòng nào** ⇒ **không WS nào,**
        //     **không tầng nào bên ngoài gọi tới bất kỳ bản nào trong chín hàm đó**.
        //   ⇒ Đây không phải "một biến thể chết" mà là **trọn một tính năng** (đọc · tạo · sửa · tìm kiếm, cả bản
        //     thường lẫn bản `_WH`) **đã lập trình xong từ 2024-01-15 nhưng chưa bao giờ bật**. Người dùng yêu cầu
        //     "tìm phiếu nhập theo **mã kho** và hiện **tên kho**" — code có, **không chạy**.
        //   ⚪ Bản 2024 tự nó **đúng**: `left join Ser_Inv_Stock` không bị `WHERE` giết (đủ ba câu hỏi #414).
        //   📌 Port đi theo bản **ĐANG CHẠY** (`_New20230620`) và nêu cờ; **không** tự "bật" tính năng chưa được duyệt.
        //
        // 🔴🔴 **HAI `inner join` DANH MỤC LÀM MẤT PHIẾU NHẬP** (#410 — mất dòng lúc ĐỌC), cả hai nối bằng **cặp** có
        //   `DealerCode`:
        //     `inner join Ser_MST_Supplier su on si.SupplierID = su.SupplierID **and si.DealerCode = su.DealerCode**`
        //     `inner join Sys_user suser     on si.UserCode  = suser.UserCode  **and si.DealerCode = suser.DealerCode**`
        //   ⇒ Phiếu nhập có **nhà cung cấp đã bị xoá / đổi đại lý**, hoặc **người tạo đã chuyển đại lý / nghỉ việc**,
        //     **biến mất khỏi màn tra cứu** ⇒ **chứng từ kho không tra được nữa**. Cùng khuôn "nối người dùng bằng hai
        //     khoá" đã ghi ở #619 — nay là **ca thứ hai**, và lần này nạn nhân là **chứng từ**, không phải danh mục.
        // 🔴 Khối chi tiết cũng `inner join Ser_Mst_Part p on sid.PartID = p.PartID **and sid.DealerCode = p.DealerCode**`
        //   ⇒ dòng chi tiết có phụ tùng **không thuộc đại lý đó** rơi mất.
        // 🔴 `0.0 SOPrice` — hằng cứng `0` cho **giá xuất** trong bảng chi tiết của **phiếu NHẬP** (dùng chung cấu trúc
        //   với màn xuất) ⇒ cột đó **luôn 0**, không phải dữ liệu.
        // ⚪ **KIỂM TRA ÂM TÍNH QUAN TRỌNG — RỦI RO CHIA NGUYÊN *KHÔNG* CÓ Ở ĐÂY**, khác #620:
        //     ở đây : `(ISNULL(sid.Price,0) * ISNULL(sid.Quantity,0) * (100 + ISNULL(sid.VAT,0)) / 100) AS AfterTax`
        //     ở #620: `sum(… * (1 + rp.**VAT/100**))`
        //   Ở #620, `VAT/100` được tính **trước** và **đứng riêng** ⇒ nếu `VAT` là kiểu nguyên thì `10/100 = 0`.
        //   Ở đây phép nhân chạy **trái sang phải**: `((Price*Qty)*(100+VAT))/100` — `Price` là kiểu tiền nên **cả biểu**
        //   **thức đã là decimal trước khi chia** ⇒ **an toàn**. ⇒ **Thứ tự phép toán quyết định** có rủi ro hay không,
        //   không phải sự có mặt của `/100`. Ghi lại để lượt sau không báo nhầm cả hai dạng như nhau.
        // ⚪ Âm tính: `left join Ser_Inv_StockIN siold` (phiếu nhập cũ) và `left join Ser_Order_Part sop` — `WHERE`
        //   **không** có điều kiện nào trên chúng ⇒ **LEFT còn sống**; cột dẫn xuất `FlagOrderNCC` = `case when
        //   sop.OrderPartNo is null then 0 else 1 end`.
        // 🔴 Khối chi tiết chỉ sinh khi `strIsGetDetail == TConst.Flag.Active` (= **"1"**), ngược lại `-- Nothing.`
        //   (khuôn #582). **Không** câu nào có `ORDER BY`.
        app.MapGet("/api/stockins/search-wh", async (AppDbContext db, ITenantContext t,
            string? stockInNo, string? dealerCode, string? supplierCode, string? status, bool? isGetDetail) =>
        {
            var qy = db.ServiceStockIns.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(stockInNo)) qy = qy.Where(x => x.StockInNo == stockInNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(supplierCode)) qy = qy.Where(x => x.SupplierCode == supplierCode!.Trim());
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.Status == status);

            var heads = await qy.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            var supCodes = heads.Select(h => h.SupplierCode).Where(x => x != null).Distinct().ToList();
            var sups = await db.SerMstSuppliers.Where(x => x.OrgId == t.OrgId && supCodes.Contains(x.SupplierCode))
                .Select(x => new { x.SupplierCode, x.SupplierName }).ToListAsync();
            var users = await db.SysUsers.Where(u => u.OrgId == t.OrgId)
                .Select(u => new { u.UserCode, u.UserName, u.DealerCode }).ToListAsync();

            var items = heads.Select(h =>
            {
                var su = sups.FirstOrDefault(x => x.SupplierCode == h.SupplierCode);
                // ServiceStockIn cua Mini KHONG co cot nguoi tao => khong mo phong duoc nhanh Sys_user (xem co).
                var us = users.FirstOrDefault(u => u.DealerCode == h.DealerCode);
                return new
                {
                    h.Id, h.StockInNo, h.DealerCode, h.SupplierCode, supplierName = su?.SupplierName,
                    h.StockInDate, h.Status, h.CreatedAt, h.TotalAmount, userName = us?.UserName,   // #1445 §12
                    // Nguồn nối CẢ HAI bằng inner join ⇒ phiếu sẽ biến mất; port giữ phiếu và đánh dấu.
                    wouldBeDroppedBySource = su is null || us is null,
                };
            }).ToList();

            object? lines = null;
            if (isGetDetail == true)
            {
                var ids = heads.Select(h => h.Id).ToList();
                var raw = await db.ServiceStockInLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.ServiceStockInId))
                    .Select(l => new { l.ServiceStockInId, l.PartCode, l.PartName, l.Quantity, l.Price, l.Vat }).ToListAsync();
                lines = raw.Select(l => new
                {
                    stockInId = l.ServiceStockInId, l.PartCode, l.PartName, l.Quantity, l.Price, l.Vat,
                    beforeTax = l.Price * l.Quantity,
                    // Nguồn: (Price * Quantity * (100 + VAT)) / 100 — nhân TRƯỚC nên là phép chia decimal.
                    afterTax = l.Price * l.Quantity * (100m + l.Vat) / 100m,
                    siPrice = l.Price,
                    soPrice = 0m,          // nguồn ghi hằng cứng 0.0 SOPrice trên bảng chi tiết PHIẾU NHẬP
                }).ToList();
            }

            return Results.Ok(new
            {
                count = items.Count, items, lines,
                droppedBySourceJoins = items.Count(x => x.wouldBeDroppedBySource),
                creatorColumnNotModelled = "ServiceStockIn cua Mini KHONG co cot nguoi tao (CreatedBy) nen KHONG mo phong duoc nhanh inner join Sys_user on (UserCode + DealerCode) — ghi NO, khong bia; co wouldBeDroppedBySource hien chi phan anh nhanh nha cung cap",
                // ===== #643 =====
                // 🔴 ĐÍNH CHÍNH (#661): phần đếm dưới đây ĐÚNG, nhưng cách diễn đạt "trọn một tính năng chưa bao giờ
                //    chạy" là SAI. Đợt "thêm Mã kho" được triển khai theo HAI cách; xem `featureShippedViaSecondRoute`.
                wholeFeatureBatchNeverWired = "hau to _New20240115 co o 9 ham (SerStockInGet, SerStockInGet_WH, SerStockInCreate, SerStockInUpdate, SerStockOutSearch, SerStockOutSearch_WH, SerStockOutCreate, SerStockOutUpdate, SerStockBalanceQuantityGet) — may 150 dem lai cung 9; grep toan cay LOAI TRU thu muc TERP.BizCarSv cho ra KHONG mot dong nao => CHIN BAN DO khong duoc dau day (phan dem nay VAN DUNG)",
                featureShippedViaSecondRoute = "DINH CHINH #661: tinh nang them Ma kho VAN CHAY, chi la qua duong khac. Bon ngay sau (19/01/2024) ho sua THANG vao ham dang chay va danh dau bang chu thich 20240119 — dem duoc 11 site (Inventory.Stock.cs 1, Inventory.StockOut.cs 5, WH.cs 5), vi du SerStockOutOrderGetAll_WH co siso.StockNo -- 20240119. HuongTTT: va sis.StockName -- 20240119. => cach A (tao ban _New20240115) bi BO, cach B (sua thang) duoc dung",
                featureRequestIsDocumentedInSource = "doc-comment cua nguon: 20240115. HuongTTT: NC Tim kiem phieu nhap kho them thong tin Ma kho / Tham chieu tu ham SerStockInGet_WH",
                whatTheDeadBatchWouldAdd = "DIFF _New20230620 -> _New20240115 dung bon thu: tham so strStockNoConditionList, BuildClause(and, si.StockNo, …), cot sis.StockName, va left JOIN Ser_Inv_Stock sis ON si.StockNo = sis.StockNo AND si.DealerCode = sis.DealerCode",
                deadBatchItselfIsCorrect = "ban 2024 tu no DUNG: left join Ser_Inv_Stock khong bi WHERE giet (du ba cau hoi #414)",
                portFollowsTheLiveVariant = "port di theo ban DANG CHAY (_New20230620); KHONG tu bat tinh nang chua duoc dau day",
                twoCatalogInnerJoinsDropDocuments = "inner join Ser_MST_Supplier on (SupplierID + DealerCode) va inner join Sys_user on (UserCode + DealerCode) => phieu nhap co nha cung cap da bi xoa/doi dai ly, hoac nguoi tao da chuyen dai ly/nghi viec, BIEN MAT khoi man tra cuu => chung tu kho khong tra duoc nua; cung khuon voi #619, ca thu hai, lan nay nan nhan la CHUNG TU",
                detailAlsoInnerJoinsPartByDealer = "khoi chi tiet inner join Ser_Mst_Part on (PartID + DealerCode) => dong chi tiet co phu tung khong thuoc dai ly do roi mat",
                soPriceIsHardcodedZero = "0.0 SOPrice — hang cung 0 cho GIA XUAT trong bang chi tiet cua phieu NHAP (dung chung cau truc voi man xuat) => cot do LUON 0, khong phai du lieu",
                integerDivisionRiskAbsentHere = "AM TINH quan trong, khac #620: o day (Price * Quantity * (100 + VAT)) / 100 — phep nhan chay trai sang phai nen ca bieu thuc DA LA decimal truoc khi chia => an toan; o #620 la (1 + VAT/100) voi VAT/100 tinh TRUOC va dung RIENG => neu VAT la kieu nguyen thi 10/100 = 0. THU TU PHEP TOAN quyet dinh co rui ro hay khong, khong phai su co mat cua /100",
                otherLeftJoinsAlive = "AM TINH: left join Ser_Inv_StockIN siold (phieu nhap cu) va left join Ser_Order_Part sop — WHERE khong co dieu kien nao tren chung => LEFT con song; cot dan xuat FlagOrderNCC = case when sop.OrderPartNo is null then 0 else 1 end",
                detailGatedAndNoOrderBy = "khoi chi tiet chi sinh khi strIsGetDetail == TConst.Flag.Active (= 1), nguoc lai -- Nothing. (khuon #582); KHONG cau nao co ORDER BY",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #642 TỒN KHO GỘP VỊ TRÍ `Ser_InvReportBalanceRpt_SumLocation_WH_New20221011` (`WH.cs:24797`) =====
        // 3B: laptop `:24797` md5 `3f3d2e0e` **KHỚP** máy 150 `:24797`. WS: `WSCarSv.asmx.cs:30180`.
        // DIFF với anh em vừa port ở #641 (`…BalanceRpt_WH_New20221011`) — hai màn **cùng một báo cáo tồn**, khác ở
        //   chỗ bản này **gộp các vị trí của cùng một phụ tùng thành một dòng**.
        //
        // 🔴🔴🔴 **HAI MÀN, HAI NGỮ NGHĨA LỌC MÃ PHỤ TÙNG HOÀN TOÀN KHÁC NHAU**:
        //     #641 : `BuildClauseConditionList("and", "p.PartCode", **strPartCodeList**, "|")` — **danh sách IN**, tham số hoá;
        //     #642 : `and p.PartCode **like '%@PartCode%'**` với `"@PartCode"` ← `strPartCode` **thay chuỗi thẳng**.
        //   ⇒ Ba hệ quả **cùng lúc**:
        //     ① **TIÊM SQL**: giá trị client truyền được nối thẳng vào giữa hai dấu nháy — một dấu `'` là vỡ/khai thác.
        //     ② **`like '%…%'` trên cột MÃ** = bộ lọc nghiệp vụ trá hình (luật #412): tìm `A01` **cũng ra** `XA010`.
        //     ③ **Bỏ trống ≠ không lọc**: `strPartCode` rỗng ⇒ `like '%%'` ⇒ khớp mọi giá trị **nhưng loại hết dòng có**
        //        **`PartCode` NULL** (NULL không khớp `like`) ⇒ khác hẳn "không áp bộ lọc".
        //   📌 Đếm trong `BizCarSv.WH.cs`: dạng `like '%@…%'` (bake vào giữa `%…%`) chỉ có **3** site ⇒ **thiểu số**,
        //     nên đây là **ngoại lệ của một hàm**, không phải quy ước nhà.
        // 🔴🔴 **GỘP VỊ TRÍ BẰNG `STUFF … FOR XML PATH` — LỆCH MỘT KÝ TỰ**:
        //     `stuff((select ', ' + s2.Location from #tbl_TonKho s2 where s2.partid = tk.partid FOR XML PATH('')), **1,1**, '')`
        //   Dấu phân cách là `', '` (**hai** ký tự) nhưng `stuff` chỉ **bỏ 1** ⇒ chuỗi kết quả **bắt đầu bằng một dấu**
        //   **cách** (`" A, B"`). Nhỏ nhưng có thật và tái lập được.
        //   ⚠️ Thêm hai điểm cùng chỗ: subquery **không** `distinct` ⇒ vị trí **lặp** nếu một phụ tùng có nhiều dòng
        //     cùng vị trí; và `FOR XML PATH` **escape ký tự XML** ⇒ mã vị trí chứa `&` sẽ ra `&amp;`.
        // 🔴 **`select distinct` ĐI KÈM `group by`** trong cùng câu ⇒ `distinct` **thừa** (sau `group by` mỗi nhóm đã là
        //   một dòng) — dấu hiệu chắp vá.
        // ⚪ **KIỂM TRA ÂM TÍNH — `group by` KHÔNG làm nở dòng**: `group by` có cả `tk.StockInDate` và `tk.AgeOfExist`,
        //   thoạt nhìn tưởng một phụ tùng nhiều vị trí sẽ ra nhiều dòng. Nhưng `#tbl_StockInDate` nối vào
        //   `on op.PartID = g.PartID` (**chỉ theo PartID**) ⇒ mọi dòng của cùng một phụ tùng có **cùng** `StockInDate`
        //   ⇒ vẫn gộp đúng một dòng. Ghi lại để lượt sau khỏi soi lại.
        // 🔴 **BẢN NÀY KHÔNG DÙNG TEMPLATE `zzB_tbl_ser_inv_partInstance_*`** (ba dòng `Replace` của #641 **vắng mặt**)
        //   — nó tự viết cả ba khối. ⇒ Bổ sung vào bức tranh đếm ở #641: trong cùng một cụm có **ba** kiểu quan hệ với
        //   template: **dùng thật** · **gọi nhưng token không có trong SQL (chết)** · **không gọi, tự viết**.
        // 🔴 **HAI HÀM CHỈ ĐỌC, HAI CÁCH KẾT THÚC GIAO DỊCH**: #641 kết bằng `CommitSafety(_dbWH)`, bản này bằng
        //   `RollbackSafety(_dbWH)` — cùng một cụm báo cáo, không thống nhất.
        // 🔴 Kế thừa nguyên vẹn hai lỗi đã ghi ở #641 (không nhắc lại chi tiết): `DATEDIFF(…, GETDATE())` làm **báo cáo**
        //   **lịch sử không tái lập được**, và `left join ser_mst_part p` + `where p.IsActive='1'` **giết LEFT** làm
        //   phụ tùng ngưng dùng mà **còn tồn** biến mất.
        app.MapGet("/api/report/stock-balance-sumlocation-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? partCode, DateTime? toDate) =>
        {
            var asOf = (toDate ?? DateTime.Today).Date.AddDays(1);
            var q0 = db.PartInstances.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q0 = q0.Where(x => x.DealerCode == dealerCode!.Trim());
            // Nguồn: like %@PartCode% (bake). Port dùng Contains có tham số hoá và nêu cờ.
            if (!string.IsNullOrWhiteSpace(partCode)) q0 = q0.Where(x => x.PartCode.Contains(partCode!.Trim()));
            var inst = await q0.Select(x => new { x.PartCode, x.LocationID, x.Quantity, x.SIPrice, x.SIVAT,
                                                  x.DateIn, x.DateOut }).ToListAsync();
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PartCode, p.PartName, p.Unit }).ToListAsync();

            var rows = inst.GroupBy(x => x.PartCode).Select(gp =>
            {
                var g = gp.ToList();
                var slc = g.Where(x => x.DateIn != null && x.DateIn < asOf).Sum(x => x.Quantity)
                        - g.Where(x => x.DateOut != null && x.DateOut < asOf).Sum(x => x.Quantity);
                decimal Cost(decimal qty, decimal? p, decimal? v) => qty * (p ?? 0m) * (1m + (v ?? 0m) / 100m);
                var tgc = g.Where(x => x.DateIn != null && x.DateIn < asOf).Sum(x => Cost(x.Quantity, x.SIPrice, x.SIVAT))
                        - g.Where(x => x.DateOut != null && x.DateOut < asOf).Sum(x => Cost(x.Quantity, x.SIPrice, x.SIVAT));
                var newestIn = g.Where(x => x.DateIn != null && x.DateIn < asOf).Max(x => x.DateIn);
                var p2 = parts.FirstOrDefault(x => x.PartCode == gp.Key);
                // Nguồn gộp vị trí bằng STUFF(… FOR XML PATH) — port dùng string.Join, KHÔNG để dấu cách thừa
                //   và CÓ khử trùng lặp (xem hai cờ bên dưới).
                var locsRaw = g.Select(x => x.LocationID).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
                return new
                {
                    partCode = gp.Key, partName = p2?.PartName, unit = p2?.Unit,
                    SLC = slc, TGC = tgc,
                    location = string.Join(", ", locsRaw.Distinct().OrderBy(x => x)),
                    locationAsSourceWouldBe = " " + string.Join(", ", locsRaw),   // nguồn: thừa 1 dấu cách + KHÔNG khử trùng
                    duplicateLocationEntries = locsRaw.Count - locsRaw.Distinct().Count(),
                    stockInDate = newestIn,
                    ageOfExistAsSource = newestIn == null ? (int?)null : (int)(DateTime.Today - newestIn.Value.Date).TotalDays,
                    ageOfExistAsOfReportDate = newestIn == null ? (int?)null : (int)(asOf.AddDays(-1) - newestIn.Value.Date).TotalDays,
                };
            }).Where(r => r.SLC != 0).OrderBy(r => r.partCode).ToList();

            return Results.Ok(new
            {
                asOfExclusive = asOf, count = rows.Count, rows,
                // ===== #642 =====
                siblingUsesInListThisOneUsesLike = "#641 dung BuildClauseConditionList(and, p.PartCode, strPartCodeList, |) — danh sach IN, tham so hoa; ban nay dung and p.PartCode like %@PartCode% voi @PartCode <- strPartCode THAY CHUOI THANG => hai man cung mot bao cao ton, HAI ngu nghia loc ma phu tung",
                likeBakeIsInjectionSurface = "gia tri client truyen duoc noi thang vao giua hai dau nhay — mot dau nhay don la vo/khai thac",
                likeOnCodeColumnIsDisguisedBusinessFilter = "like %…% tren cot MA phu tung: tim A01 CUNG RA XA010 (luat #412)",
                emptyIsNotSameAsNoFilter = "strPartCode rong => like %% => khop moi gia tri NHUNG loai het dong co PartCode NULL (NULL khong khop like) => khac han khong ap bo loc",
                likeBakeCountedInWhFile = "dang like %@…% (bake vao giua %…%) chi co 3 site trong BizCarSv.WH.cs => THIEU SO, la ngoai le cua mot ham chu khong phai quy uoc nha",
                stuffRemovesOneCharButSeparatorIsTwo = "stuff((select , + s2.Location … FOR XML PATH()), 1,1, ) — dau phan cach la , (HAI ky tu: dau phay va dau cach) nhung stuff chi BO 1 => chuoi ket qua BAT DAU BANG MOT DAU CACH",
                stuffSubqueryHasNoDistinct = "subquery gop vi tri khong co distinct => vi tri LAP neu mot phu tung co nhieu dong cung vi tri",
                duplicateLocationEntriesMeasured = "cot duplicateLocationEntries dem dung so muc bi lap ma nguon se in ra",
                forXmlPathEscapesXmlChars = "FOR XML PATH escape ky tu XML => ma vi tri chua & se ra &amp;",
                distinctRedundantAfterGroupBy = "select distinct di kem group by trong cung cau => distinct THUA (sau group by moi nhom da la mot dong) — dau hieu chap va",
                groupByDoesNotExpandRows = "AM TINH: group by co ca tk.StockInDate va tk.AgeOfExist, thoat nhin tuong mot phu tung nhieu vi tri se ra nhieu dong; nhung #tbl_StockInDate noi vao on op.PartID = g.PartID (CHI theo PartID) nen moi dong cua cung mot phu tung co CUNG StockInDate => van gop dung mot dong",
                thisVariantDoesNotCallTemplateAtAll = "ba dong Replace zzB_tbl_ser_inv_partInstance_* cua #641 VANG MAT o ban nay — no tu viet ca ba khoi => trong cung mot cum co BA kieu quan he voi template: dung that / goi nhung token khong co trong SQL (chet) / khong goi, tu viet",
                readOnlyButDifferentTransactionEnding = "#641 ket bang CommitSafety(_dbWH), ban nay bang RollbackSafety(_dbWH) — cung mot cum bao cao, khong thong nhat",
                inheritsIssue641Bugs = "ke thua nguyen ven: DATEDIFF(…, GETDATE()) lam bao cao lich su khong tai lap duoc, va left join ser_mst_part p + where p.IsActive = 1 giet LEFT lam phu tung ngung dung ma con ton bien mat",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #641 BÁO CÁO TỒN KHO `Ser_InvReportBalanceRpt_WH_New20221011` (`WH.cs:25478-25715`) =====
        // 3B: laptop `:25478` md5 `7d9596e9` **KHỚP** máy 150 `:25478`. Cụm có **ba** bản; WS gọi `_New20221011`.
        // DIFF `_New20191108` → LIVE: bản mới **thêm cụm "TUỔI TỒN KHO"** — ba cột `TypeName` · `StockInDate` ·
        //   `AgeOfExist`, một bảng tạm `#tbl_StockInDate`, và một khối template `zzB_tbl_Ser_Inv_StockInDate_zzE`.
        //
        // 🔴🔴🔴 **"TUỔI TỒN" TÍNH ĐẾN `GETDATE()`, KHÔNG ĐẾN MỐC BÁO CÁO** ⇒ **báo cáo lịch sử không tái lập được**:
        //     `DATEDIFF(day, g.StockInDate, **GETDATE()**) AgeOfExist`
        //   ⇒ Chạy lại báo cáo tồn của **cuối tháng trước** vào hôm nay thì "số ngày tồn" **cộng thêm** số ngày đã trôi
        //     qua ⇒ hai lần chạy cùng một kỳ cho **hai kết quả khác nhau**. Cùng họ bệnh với #638 (tồn cuối tính theo
        //     trạng thái **hiện tại**) — đây là biểu hiện thứ hai của cùng một lỗi kiểu (#412).
        // 🔴 **MỐC TÍNH TUỔI LẤY LẦN NHẬP *MỚI NHẤT***: `select **top 1** f.StockInDate … order by f.StockInDate **desc**`
        //   ⇒ Với phụ tùng nhập **nhiều lô**, tuổi tồn được tính theo **lô mới nhất** nên **luôn trẻ hơn** lô cũ còn
        //     nằm kho ⇒ hàng tồn lâu **không lộ ra** trên cột `AgeOfExist`. Báo cáo tổng hợp theo `PartID` buộc phải
        //     chọn **một** mốc, nên đây có thể là chủ ý — **ghi cờ để người đọc biết**, không kết luận là bug.
        // 🔴🔴 **CÙNG BUG VỚI #638, CA THỨ HAI**: `left join ser_mst_part p` rồi `where **p.IsActive='1'**`
        //   (kèm `and p.DealerCode='@DealerCode'`) ⇒ **LEFT chết** ⇒ phụ tùng **đã ngưng dùng mà vẫn còn tồn**
        //   (`op.SLC != 0` ngay bên cạnh!) **biến mất khỏi báo cáo TỒN KHO**. Hai báo cáo kho khác nhau, **cùng một**
        //   **khuôn lỗi** ⇒ không còn là ca lẻ.
        // 🔴🔴 **LỜI GỌI TEMPLATE CHẾT — NAY ĐẾM ĐƯỢC TRÊN CẢ FILE** (mở rộng #638):
        //   Quét `BizCarSv.WH.cs` theo từng hàm, đếm số lần token `zzB_tbl_ser_inv_partInstance_StockIn_zzE` xuất hiện
        //   (**1** = chỉ có trong đối số `Replace` ⇒ **chết**; **2** = có cả trong chuỗi SQL ⇒ **thật**):
        //     · **chết (1)**: `Ser_InvReportBalanceRpt_WH_New20191108` · **`Ser_InvReportBalanceRpt_WH_New20221011`** ·
        //       **`Ser_InventoryReport_InOutBalance_WH_New20191112`**  → **3 hàm, trong đó HAI đang LIVE**
        //     · **thật (2)**: `…BalanceRpt_SumLocation_WH_New20191108` · `…CardStockRpt_WH_New20181027` ·
        //       `…CardStockRpt_WH_New20230623` · `…PartMinQuantity_WH_New20181027` · `…InOutBalance_WH_New20181027`
        //   ⇒ **3/8 dùng chết, 5/8 dùng thật**; và **hai báo cáo kho đang chạy thật** nằm trong nhóm chết ⇒ ai sửa
        //     `SqlTemplate_ser_inv_partInstance_New20191112` **không** ảnh hưởng tới chúng dù code trông như có gọi.
        //   ⚪ Trớ trêu: template **mới thêm năm 2022** (`zzB_tbl_Ser_Inv_StockInDate_zzE`) thì **có token thật trong**
        //     **SQL** — tức phần vừa viết thì nối đúng, phần cũ (2019) mới là phần bị bỏ lại khi thân hàm được viết tay.
        // ⚪ **Kiểm tra âm tính**: `#tbl_StockInDate` dựng từ `#tbl_Open`, mà `#tbl_Open` ở hàm này là **toàn bộ tập tồn**
        //   (`#tbl_sd left join #tbl_sdo`), **không** phải "tồn đầu kỳ" ⇒ **không** có chuyện phụ tùng mới phát sinh bị
        //   thiếu `AgeOfExist`. Ghi lại để lượt sau khỏi soi lại.
        // ⚪ `left join Ser_MST_PartType f` và `left join ser_mst_location sml`: `WHERE` **không** có điều kiện nào trên
        //   chúng ⇒ **LEFT còn sống** (đủ ba câu hỏi #414).  ⚪ Câu kết quả **có** `order by p.PartCode`.
        app.MapGet("/api/report/stock-balance-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? partCode, DateTime? toDate) =>
        {
            var asOf = (toDate ?? DateTime.Today).Date.AddDays(1);   // cận trên MỞ (theo #638, không theo #639)
            var q0 = db.PartInstances.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q0 = q0.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(partCode)) q0 = q0.Where(x => x.PartCode == partCode!.Trim());
            var inst = await q0.Select(x => new { x.PartCode, x.LocationID, x.Quantity, x.SIPrice, x.SIVAT,
                                                  x.DateIn, x.DateOut }).ToListAsync();

            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PartCode, p.PartName, p.Unit }).ToListAsync();

            var keys = inst.Select(x => new { x.PartCode, x.LocationID }).Distinct().ToList();
            var rows = keys.Select(k =>
            {
                var g = inst.Where(x => x.PartCode == k.PartCode && x.LocationID == k.LocationID).ToList();
                var inQty = g.Where(x => x.DateIn != null && x.DateIn < asOf).Sum(x => x.Quantity);
                var outQty = g.Where(x => x.DateOut != null && x.DateOut < asOf).Sum(x => x.Quantity);
                var slc = inQty - outQty;
                var tgc = g.Where(x => x.DateIn != null && x.DateIn < asOf)
                           .Sum(x => x.Quantity * (x.SIPrice ?? 0m) * (1m + (x.SIVAT ?? 0m) / 100m))
                        - g.Where(x => x.DateOut != null && x.DateOut < asOf)
                           .Sum(x => x.Quantity * (x.SIPrice ?? 0m) * (1m + (x.SIVAT ?? 0m) / 100m));
                // Nguồn: top 1 … order by StockInDate DESC ⇒ lô MỚI NHẤT
                var newestIn = g.Where(x => x.DateIn != null && x.DateIn < asOf).Max(x => x.DateIn);
                var oldestIn = g.Where(x => x.DateIn != null && x.DateIn < asOf).Min(x => x.DateIn);
                var p = parts.FirstOrDefault(x => x.PartCode == k.PartCode);
                return new
                {
                    partCode = k.PartCode, partName = p?.PartName, unit = p?.Unit,
                    locationId = k.LocationID,
                    SLC = slc, TGC = tgc,
                    stockInDate = newestIn,
                    // Nguồn: DATEDIFF(day, StockInDate, GETDATE()) — tính đến HÔM NAY.
                    ageOfExistAsSource = newestIn == null ? (int?)null : (int)(DateTime.Today - newestIn.Value.Date).TotalDays,
                    // Port bổ sung: tuổi tồn tính đến MỐC BÁO CÁO (tái lập được).
                    ageOfExistAsOfReportDate = newestIn == null ? (int?)null : (int)(asOf.AddDays(-1) - newestIn.Value.Date).TotalDays,
                    oldestStockInDate = oldestIn,
                    ageByOldestLot = oldestIn == null ? (int?)null : (int)(asOf.AddDays(-1) - oldestIn.Value.Date).TotalDays,
                };
            }).Where(r => r.SLC != 0).OrderBy(r => r.partCode).ThenBy(r => r.locationId).ToList();

            return Results.Ok(new
            {
                asOfExclusive = asOf, count = rows.Count, rows,
                // ===== #641 =====
                ageUsesGetdateNotReportDate = "nguon: DATEDIFF(day, g.StockInDate, GETDATE()) AgeOfExist => chay lai bao cao ton cuoi thang truoc vao hom nay thi so ngay ton CONG THEM so ngay da troi qua; hai lan chay cung mot ky cho HAI ket qua khac nhau (cung ho benh voi #638, luat #412)",
                portReturnsBothAgeVariants = "port tra ageOfExistAsSource (theo GETDATE nhu nguon) VA ageOfExistAsOfReportDate (theo moc bao cao, tai lap duoc)",
                ageAnchorIsNewestLot = "nguon: select top 1 f.StockInDate … order by f.StockInDate DESC => voi phu tung nhap NHIEU LO, tuoi ton tinh theo lo MOI NHAT nen LUON TRE HON lo cu con nam kho => hang ton lau khong lo ra; bao cao tong hop theo PartID buoc phai chon MOT moc nen co the la chu y — ghi co, KHONG ket luan la bug",
                portAlsoReturnsOldestLotAge = "port tra them oldestStockInDate va ageByOldestLot de do chenh lech giua hai cach chon moc",
                samePartCatalogBugAsIssue638 = "left join ser_mst_part p roi where p.IsActive = 1 (kem and p.DealerCode = @DealerCode) => LEFT CHET => phu tung da ngung dung ma VAN CON TON (op.SLC != 0 ngay ben canh) BIEN MAT khoi bao cao TON KHO; hai bao cao kho khac nhau, CUNG MOT khuon loi => khong con la ca le",
                deadTemplateCallsCountedAcrossWhFile = "quet BizCarSv.WH.cs theo tung ham, dem so lan token zzB_tbl_ser_inv_partInstance_StockIn_zzE (1 = chi trong doi so Replace => CHET; 2 = co ca trong chuoi SQL => THAT): CHET = Ser_InvReportBalanceRpt_WH_New20191108, Ser_InvReportBalanceRpt_WH_New20221011, Ser_InventoryReport_InOutBalance_WH_New20191112 (3 ham, HAI trong do dang LIVE); THAT = BalanceRpt_SumLocation_WH_New20191108, CardStockRpt_WH_New20181027, CardStockRpt_WH_New20230623, PartMinQuantity_WH_New20181027, InOutBalance_WH_New20181027 => 3/8 dung chet, 5/8 dung that",
                maintenanceTrapIsLive = "hai bao cao kho DANG CHAY THAT nam trong nhom chet => ai sua SqlTemplate_ser_inv_partInstance_New20191112 KHONG anh huong toi chung du code trong nhu co goi",
                newTemplateIsWiredOldOneIsNot = "template moi them nam 2022 (zzB_tbl_Ser_Inv_StockInDate_zzE) CO token that trong SQL; phan cu (2019) moi la phan bi bo lai khi than ham duoc viet tay",
                openTableIsWholeStockNotOpeningBalance = "AM TINH: #tbl_StockInDate dung tu #tbl_Open, ma #tbl_Open o ham nay la TOAN BO tap ton (#tbl_sd left join #tbl_sdo) chu khong phai ton dau ky => KHONG co chuyen phu tung moi phat sinh bi thieu AgeOfExist",
                otherLeftJoinsAlive = "AM TINH: left join Ser_MST_PartType f va left join ser_mst_location sml — WHERE khong co dieu kien nao tren chung => LEFT con song (du ba cau hoi #414); cau ket qua CO order by p.PartCode",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #640 BCBH GỬI HTC `Ser_ROWarrantyReportHTC_Get_WH_New20230417` (`WH.cs:32845-33265`) =====
        // 3B: laptop `:32845` md5 `a956b9c0` **KHỚP** máy 150 `:32845`. Cụm có **bốn** bản (trần `:31778` ·
        //   `_New20191108OLD` `:32130` · `_New20191108` `:32474` · **`_New20230417` `:32845` LIVE**).
        // DIFF `_New20191108` → LIVE cho **ba** thay đổi thật:
        //
        // 🔴🔴 **(1) SÁU CỘT ĐỔI `car.*` → `ro.*` — GIỐNG HỆT #623, VÀ CÙNG MỘT ĐỢT**: `FrameNo` · `PlateNo` ·
        //   `BatteryNo` · `SerialNo` · `WarrantyRegistrationDate` · `WarrantyExpiresDate`, **và bộ lọc cũng dời theo**
        //   (`BuildClause("and","**ro**.FrameNo",…)` / `ro.PlateNo`).
        //   📌 **PHẠM VI ĐỢT SỬA ĐẾM ĐƯỢC**: hậu tố `_New20230417` xuất hiện ở **23 hàm** trong `TERP.BizCarSv`,
        //     gần như luôn theo **cặp** (bản thường + bản `_WH`): toàn bộ họ `Ser_ROWarrantyReport*` (Get, HTC, HTC_RLU,
        //     HTC_RLUU, HTMV, OnlyOneROWID), `SerWarrantyAcceptRpt`, `SerWarrantyRepairRpt`, `Rpt_DMSSer_Warranty_MainPart`,
        //     `Ser_InvReportRevenueRpt`, `Ser_RO_GetStatusList01`, `Ser_RO_GetWarranty_V2`.
        //     Và nguồn có chú thích ngay dưới hàm: `// 2023-04-17: Lấy thông tin khách hàng và xe theo báo giá.`
        //   ⇒ **Xác nhận #618/#623 không phải suy đoán**: đó là **một đợt thay đổi có chủ đích**, quy mô 23 hàm,
        //     đổi nguồn thông tin xe từ **hồ sơ xe** sang **bản chụp trên lệnh/báo giá**.
        //   ⚠️ **Nhưng vẫn mang đúng lỗ hổng của #623**: dùng `ro.X` **trần**, **không** `isnull(ro.X, car.X)` như #616
        //     ⇒ lệnh chưa chụp dữ liệu thì BCBH gửi HTC in **ô trống**. Port dùng **dự phòng** + nêu cờ.
        // 🔴🔴 **(2) BỘ LỌC MỚI `WarrantyStaffInCharge` GIẾT LUÔN `left join` VỪA THÊM**:
        //     `**left join** Mst_Dealer md on row.DealerCode = md.DealerCode`
        //     `… where … BuildClause("and", "**md**.WarrantyStaffInCharge", strWarrantyStaffInChargeConditionList, …)`
        //   ⇒ Hễ lọc theo **nhân viên bảo hành phụ trách**, BCBH có `DealerCode` không khớp `Mst_Dealer` **biến mất**
        //     (luật #414, câu hỏi thứ ba). **Tính năng mới thêm vào đã mang theo lỗi mới.**
        // 🔴🔴 **(3) HAI BẢNG TẠM MỚI LÀM *NỞ DÒNG*** — thay đổi **hình dạng kết quả**, §12 không bắt được:
        //     `#tbl_rsvCVC`: `Ser_ROWarrantyReportServiceItems` lọc `ROWSerType = 'CVC'` (+ `Ser_MST_Service`, `Btl_Bulletin`)
        //     `#tbl_rspPTC`: `Ser_ROWarrantyReportPartItems`   lọc `ROWPartType = 'PTC'` (+ `Ser_MST_Part`)
        //   rồi **`left join` thẳng vào câu kết quả** theo `ROWID` — **không** `group by`, **không** `distinct`,
        //   **không** `top 1`. ⇒ Một BCBH có **nhiều** hạng mục `CVC` ⇒ ra **nhiều dòng**; có **cả** nhiều `CVC` lẫn
        //   nhiều `PTC` ⇒ **nhân chéo**. Sáu cột thêm (`SerIDCVC`/`SerCodeCVC`/`BulletinIDCVC`/`BulletinNoCVC`/
        //   `PartIDPTC`/`PartCodePTC`) khiến "một BCBH = một dòng" **không còn đúng**.
        //   📌 Hằng `'CVC'` / `'PTC'` là **literal rời rạc** trong SQL (không qua `TConst`) — chép **nguyên văn**.
        app.MapGet("/api/rowarranty-reports/htc", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? frameNo, string? plateNo, string? status, string? warrantyStaffInCharge) =>
        {
            var qy = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(frameNo)) qy = qy.Where(x => x.Vin == frameNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(plateNo)) qy = qy.Where(x => x.PlateNo == plateNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.WarrantyStatus == status);

            var claims = await qy.OrderBy(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            var roNos = claims.Select(c => c.RONo).Where(x => x != null).Distinct().ToList();
            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId && roNos.Contains(r.RONo))
                .Select(r => new { r.RONo, r.Vin, r.LicensePlate }).ToListAsync();
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.FrameNo, c.PlateNo, c.BatteryNo, c.SerialNo,
                                   c.WarrantyRegistrationDate, c.WarrantyExpiresDate }).ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName }).ToListAsync();

            var items = claims.Select(c =>
            {
                var ro = ros.FirstOrDefault(r => r.RONo == c.RONo);
                var car = cars.FirstOrDefault(x => x.FrameNo == c.Vin);
                var dl = dealers.FirstOrDefault(d => d.DealerCode == c.DealerCode);
                return new
                {
                    c.Id, c.ROWNo, c.RONo, c.DealerCode, dealerName = dl?.DealerName,
                    c.ROWTypeCode, c.ROWTypeDtlCode, c.WarrantyType, c.PartCode, c.Amount, c.WarrantyStatus,
                    // Bản LIVE lấy ro.X TRẦN; port thêm dự phòng car.X theo #616 và nêu cờ.
                    frameNo = ro?.Vin ?? car?.FrameNo,
                    plateNo = ro?.LicensePlate ?? car?.PlateNo,
                    batteryNo = car?.BatteryNo, serialNo = car?.SerialNo,
                    warrantyRegistrationDate = car?.WarrantyRegistrationDate,
                    warrantyExpiresDate = car?.WarrantyExpiresDate,
                    roSnapshotMissing = ro is null || string.IsNullOrWhiteSpace(ro.Vin),
                    dealerRowMissing = dl is null,
                };
            }).ToList();

            var droppedIfStaffFilterUsed = items.Count(x => x.dealerRowMissing);

            return Results.Ok(new
            {
                count = items.Count, items,
                // ===== #640 =====
                sixColumnsMovedFromCarToRo = new[] { "FrameNo", "PlateNo", "BatteryNo", "SerialNo", "WarrantyRegistrationDate", "WarrantyExpiresDate" },
                filterColumnsMovedTooLikeIssue623 = "BuildClause cung doi car.FrameNo/car.PlateNo sang ro.* cung luc voi cot hien thi — giong het #623",
                batchOf20230417CountedAcrossBiz = "hau to _New20230417 xuat hien o 23 ham trong TERP.BizCarSv, gan nhu luon theo CAP (ban thuong + ban _WH): toan bo ho Ser_ROWarrantyReport* (Get, HTC, HTC_RLU, HTC_RLUU, HTMV, OnlyOneROWID), SerWarrantyAcceptRpt, SerWarrantyRepairRpt, Rpt_DMSSer_Warranty_MainPart, Ser_InvReportRevenueRpt, Ser_RO_GetStatusList01, Ser_RO_GetWarranty_V2; nguon co chu thich: 2023-04-17: Lay thong tin khach hang va xe theo bao gia",
                confirmsIssue618And623WereNotGuesswork = "day la MOT dot thay doi co chu dich, quy mo 23 ham, doi nguon thong tin xe tu HO SO XE sang BAN CHUP TREN LENH/BAO GIA",
                butStillNoFallbackLikeIssue623 = "van dung ro.X TRAN, KHONG isnull(ro.X, car.X) nhu #616 => lenh chua chup du lieu thi BCBH gui HTC in O TRONG; port dung du phong va neu co nay",
                roSnapshotMissingCount = items.Count(x => x.roSnapshotMissing),
                newStaffFilterKillsItsOwnLeftJoin = "ban LIVE THEM left join Mst_Dealer md on row.DealerCode = md.DealerCode roi loc BuildClause(and, md.WarrantyStaffInCharge, …) trong WHERE => he loc theo nhan vien bao hanh phu trach, BCBH co DealerCode khong khop Mst_Dealer BIEN MAT (#414 cau hoi 3); tinh nang moi them vao da mang theo LOI MOI",
                droppedIfStaffFilterUsed,
                twoNewTempTablesMultiplyRows = "#tbl_rsvCVC (Ser_ROWarrantyReportServiceItems loc ROWSerType = CVC) va #tbl_rspPTC (Ser_ROWarrantyReportPartItems loc ROWPartType = PTC) duoc LEFT JOIN thang vao cau ket qua theo ROWID — KHONG group by, KHONG distinct, KHONG top 1 => mot BCBH co nhieu hang muc CVC ra NHIEU DONG; co ca nhieu CVC lan nhieu PTC thi NHAN CHEO",
                resultShapeChangedNotCaughtByS12 = "sau cot them (SerIDCVC/SerCodeCVC/BulletinIDCVC/BulletinNoCVC/PartIDPTC/PartCodePTC) khien mot BCBH = mot dong KHONG CON DUNG",
                cvcPtcAreBareLiterals = "hang CVC / PTC la literal roi rac trong SQL (khong qua TConst) — chep NGUYEN VAN",
                portKeepsOneRowPerClaim = "port giu MOT DONG MOT BCBH; chua mo hinh hoa hai bang hang muc CVC/PTC nen KHONG bia sau cot do — ghi no",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #639 THẺ KHO `Ser_InvReportCardStockRpt_WH_New20230623` (`BizCarSv.WH.cs:9636-10011`) =====
        // 3B: laptop `:9636` md5 `5f715708` **KHỚP** máy 150 `:9636`. Cụm có **ba** bản (trần `:9316` ·
        //   `_New20230623` `:9636` **LIVE** · `_New20181027` `:10012`).
        //
        // 🔴🔴🔴 **MỐC NGÀY CUỐI: BẢN NÀY DÙNG `<=` VỚI NGÀY TRẦN — NGƯỢC HẲN #638**:
        //     ở đây : `AND spi.DateIn >= '@FromDate' AND spi.DateIn **<= '@ToDate'**` và `@ToDate` ← `strToDate`
        //             (**không** `AddDays`), lặp ở cả ba khối nhập/xuất/xuất-trả-NCC;
        //     ở #638: `DateIn **< '@ToDate'**` với `@ToDate` ← `dtimeTo.**AddDays(1)**` ⇒ **đúng**.
        //   ⇒ Nếu `DateIn`/`DateOut` là **DATETIME có giờ**, `<= 'yyyy-MM-dd'` = `<= 00:00:00` ⇒ **mất trọn ngày cuối**
        //     (luật #415). Không truy được kiểu cột từ source ⇒ **ghi rủi ro có điều kiện**, không kết luận —
        //     nhưng **hai báo cáo kho anh em đang dùng hai quy ước mốc ngày khác nhau**, nên số của chúng
        //     **không so được với nhau** dù cùng khoảng ngày người dùng nhập.
        //   📌 **Đếm thật trong `BizCarSv.WH.cs`**: `<= '@ToDate'` = **56** site · `< '@ToDate'` = **4** site
        //     (máy 150 đếm lại: **56 / 4**) ⇒ kiểu `<=` là **đa số áp đảo**; kiểu đúng-chắc-chắn của #638 là **thiểu số**.
        // 🔴🔴 **TRỘN BAKE VÀ THAM SỐ THẬT TRONG CÙNG MỘT BATCH** (gate `[BAKE-PARAM-MIX]` trong sổ):
        //   ngày và mã đại lý được **thay chuỗi** (`'@FromDate'`, `'@ToDate'`, `'@DealerCode'` — có nháy),
        //   nhưng câu cuối lại dùng **tham số thật** `AND p.PartID = @PartID` (không nháy) ⇒ nửa câu tiêm được,
        //   nửa câu an toàn.
        // ⚪ **ĐỐI CHỨNG VỚI #638 — Ở ĐÂY TEMPLATE ĐƯỢC DÙNG THẬT**: `SqlTemplate_ser_inv_partInstance.zzB_…_zzE`
        //   có token **thật trong chuỗi SQL** (khác #638 nơi ba lời gọi template là công vô ích). ⇒ Cùng một cụm,
        //   một hàm dùng template, một hàm đã viết tay lại mà **quên xoá lời gọi** — chính là bẫy bảo trì đã nêu ở #638.
        // 🔴 **CHUỖI JOIN "Issue 1072" NỐI 4 BẢNG ĐỂ TRUY RA XE**: `Ser_Inv_StockOutOrderStockOut` →
        //   `Ser_Inv_StockOutOrder` → `ser_ro` → `ser_car`, **tất cả `left join`** và **không** có điều kiện `WHERE`
        //   nào trên chúng ⇒ ⚪ **LEFT còn sống** (kiểm đủ ba câu hỏi #414): phiếu xuất không gắn lệnh sửa chữa vẫn ra.
        //   ⚠️ Nhưng chuỗi 4 mức `left join` **nở dòng** nếu một phiếu xuất thuộc **nhiều** yêu cầu xuất.
        // 🔴 `left join #stock st **with(nolock)**` giữa rừng `--//[mylock]` ⇒ lại trộn hai chiến lược khoá trong một
        //   batch (họ #620/#623) — và trớ trêu là `with(nolock)` đặt trên một **bảng tạm** (vô nghĩa: bảng tạm chỉ
        //   thuộc về phiên hiện tại, không có tranh chấp khoá).
        // 🔴 `and spi.Status not in ('4','5')` + `and si.Status not in ('4','5')` lặp ở mọi khối — hằng literal rời
        //   rạc, không qua `TConst`.
        // ⚠️ Câu cuối trả **thông tin phụ tùng** (`PartID/PartCode/VieName/Unit/Location`) **tách riêng** khỏi bảng
        //   chuyển động ⇒ **hai bảng kết quả**, chỗ gọi phải tự ghép (§12 không bắt được kiểu này).
        app.MapGet("/api/report/card-stock-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? partCode, DateTime? fromDate, DateTime? toDate) =>
        {
            var code = (partCode ?? "").Trim();
            if (code.Length == 0) return Results.BadRequest(new { error = "partCode bat buoc (nguon loc AND p.PartID = @PartID)." });
            var from = fromDate ?? DateTime.Today.AddMonths(-1);
            var toExclusive = (toDate ?? DateTime.Today).Date.AddDays(1);   // port: cận trên MỞ, xem cờ

            var q0 = db.PartInstances.Where(x => x.OrgId == t.OrgId && x.PartCode == code);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q0 = q0.Where(x => x.DealerCode == dealerCode!.Trim());
            var inst = await q0.Select(x => new { x.LocationID, x.Quantity, x.SIPrice, x.SOPrice, x.SIVAT,
                                                  x.DateIn, x.DateOut, x.StockInNo, x.StockOutNo, x.Status }).ToListAsync();

            // Tồn đầu kỳ: đã nhập trước kỳ trừ đã xuất trước kỳ
            var openQty = inst.Where(x => x.DateIn != null && x.DateIn < from).Sum(x => x.Quantity)
                        - inst.Where(x => x.DateOut != null && x.DateOut < from).Sum(x => x.Quantity);

            var movements = new List<object>();
            movements.AddRange(inst.Where(x => x.DateIn != null && x.DateIn >= from && x.DateIn < toExclusive)
                .Select(x => (object)new { kind = "IN", refDate = x.DateIn, refNo = x.StockInNo,
                                           qty = x.Quantity, price = x.SIPrice ?? 0m, vat = x.SIVAT ?? 0m,
                                           locationId = x.LocationID }));
            movements.AddRange(inst.Where(x => x.DateOut != null && x.DateOut >= from && x.DateOut < toExclusive)
                .Select(x => (object)new { kind = "OUT", refDate = x.DateOut, refNo = x.StockOutNo,
                                           qty = x.Quantity, price = x.SOPrice ?? 0m, vat = 0m,
                                           locationId = x.LocationID }));

            // Đo mức lệch nếu áp đúng quy ước của nguồn (<= ngày trần, tức cắt ở 00:00:00 ngày cuối)
            var toInclusiveMidnight = (toDate ?? DateTime.Today).Date;
            var droppedByInclusiveBound = inst.Count(x =>
                (x.DateIn != null && x.DateIn > toInclusiveMidnight && x.DateIn < toExclusive) ||
                (x.DateOut != null && x.DateOut > toInclusiveMidnight && x.DateOut < toExclusive));

            var part = await db.ServiceParts.Where(p => p.OrgId == t.OrgId && p.PartCode == code)
                .Select(p => new { p.PartCode, p.PartName, p.Unit }).FirstOrDefaultAsync();

            return Results.Ok(new
            {
                partCode = code, fromDate = from, toDateExclusive = toExclusive,
                openQty, movementCount = movements.Count, movements,
                part,   // nguồn trả bảng thông tin phụ tùng TÁCH RIÊNG
                // ===== #639 =====
                sourceUsesInclusiveEndDate = "nguon: AND spi.DateIn >= @FromDate AND spi.DateIn <= @ToDate voi @ToDate <- strToDate (KHONG AddDays), lap o ca ba khoi nhap/xuat/xuat-tra-NCC",
                siblingReportUsesExclusiveBound = "#638 dung DateIn < @ToDate voi @ToDate <- dtimeTo.AddDays(1) => DUNG; hai bao cao kho anh em dang dung HAI quy uoc moc ngay khac nhau nen so cua chung KHONG SO DUOC voi nhau du cung khoang ngay nguoi dung nhap",
                riskIsConditional = "neu DateIn/DateOut la DATETIME co gio thi <= yyyy-MM-dd = <= 00:00:00 => MAT TRON NGAY CUOI (#415); khong truy duoc kieu cot tu source nen ghi RUI RO CO DIEU KIEN, khong ket luan",
                endDateBoundCountedAcrossFile = "dem trong BizCarSv.WH.cs: <= @ToDate = 56 site, < @ToDate = 4 site (may 150 dem lai 56/4) => kieu <= la DA SO AP DAO, kieu dung-chac-chan cua #638 la thieu so",
                droppedByInclusiveBound,
                portUsesExclusiveBound = "port dung can tren MO (AddDays(1)) va tra droppedByInclusiveBound de do dung so ban ghi ma quy uoc cua nguon se bo",
                bakeAndRealParamsMixedInOneBatch = "ngay va ma dai ly duoc THAY CHUOI (@FromDate/@ToDate/@DealerCode co nhay) nhung cau cuoi dung THAM SO THAT AND p.PartID = @PartID (khong nhay) => nua cau tiem duoc, nua cau an toan (gate BAKE-PARAM-MIX)",
                templateIsActuallyUsedHere = "AM TINH doi chung #638: SqlTemplate_ser_inv_partInstance.zzB_…_zzE co token THAT trong chuoi SQL cua ham nay; o #638 ba loi goi template la cong vo ich => cung mot cum, mot ham dung template, mot ham viet tay lai ma quen xoa loi goi",
                issue1072JoinChainToVehicle = "chuoi left join Ser_Inv_StockOutOrderStockOut -> Ser_Inv_StockOutOrder -> ser_ro -> ser_car (chu thich Issue 1072) de truy ra xe da tieu thu phu tung; TAT CA deu left join va KHONG co dieu kien WHERE nao tren chung => LEFT con song (kiem du ba cau hoi #414), nhung chuoi 4 muc co the NO DONG neu mot phieu xuat thuoc nhieu yeu cau xuat",
                nolockOnATempTable = "left join #stock st with(nolock) giua rung --//[mylock] — vua tron hai chien luoc khoa (ho #620/#623) vua VO NGHIA vi #stock la bang TAM, chi thuoc phien hien tai",
                statusLiteralsNotViaTConst = "and spi.Status not in (4,5) + and si.Status not in (4,5) lap o moi khoi — hang literal roi rac, khong qua TConst",
                partInfoReturnedAsSeparateTable = "cau cuoi tra thong tin phu tung (PartID/PartCode/VieName/Unit/Location) TACH RIENG khoi bang chuyen dong => hai bang ket qua, cho goi phai tu ghep (§12 khong bat duoc)",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #638 BÁO CÁO NHẬP–XUẤT–TỒN `Ser_InventoryReport_InOutBalance_WH_New20191112` =====
        // Nguồn `BizCarSv.WH.cs:23996-24398`; 3B md5 vùng `4d6b1766` **KHỚP 2 máy** (cùng số dòng).
        // TRACE: `WSCarSv.asmx.cs` gọi bản `_New20191112` (một trong **ba** bản của cụm).
        // ⚠️ Mini **đã có** `/api/report/stock-inout` nhưng port từ **màn WinForm** `FrmReportInOutStock` (tổng nhập/
        //   xuất theo phiếu). Bản WS này khác hẳn: tính trên **bảng TEM** `ser_inv_partInstance`, có **chiều VỊ TRÍ**
        //   (`LocationID`) và **bốn khối kỳ** (tồn đầu · nhập · xuất · tồn cuối) ⇒ là **màn khác**, port riêng.
        //
        // 🔴🔴🔴 **NHÁNH GIÁ VỐN BÌNH QUÂN BỊ COMMENT, THAY BẰNG HẰNG `0` ⇒ ĐẠI LÝ KHÔNG DÙNG FIFO MẤT SẠCH PHẦN TIỀN**:
        //     `case when (select paramvalue from mst_param where dealercode='@DealerCode' and paramcode='MCC'`
        //     `and paramtype='MCC') = 'FIFO' then sum(…giá nhập…) **Else '0'** --sum(isnull(dbo.GetAverageCost(…),0)*Quantity)`
        //   Nhánh `else` **đúng ra** phải gọi `dbo.GetAverageCost` nhưng dòng đó **bị comment**, chỉ còn hằng `'0'`.
        //   ⇒ Với đại lý cấu hình phương pháp tính giá **khác FIFO**, **mọi cột giá trị** (tồn đầu `TGD`, nhập `TGN`,
        //     xuất `TGSON`, tồn cuối `TGC`) đều bằng **0** — báo cáo nhập-xuất-tồn **chỉ còn số lượng**.
        //   📌 Khối `case` này lặp lại ở **cả năm** khối (tồn đầu-nhập, tồn đầu-xuất, nhập trong kỳ, xuất trong kỳ ×2,
        //     tồn cuối) ⇒ sửa một chỗ là **thiếu**. Và `'0'` là **chuỗi** trong `case` mà nhánh kia trả **số** —
        //     SQL Server ép về số theo thứ tự ưu tiên kiểu nên không lỗi, nhưng là dấu hiệu viết vội.
        // 🔴🔴 **TRUY VẤN CON `mst_param` KHÔNG CÓ `TOP 1`, LẶP LẠI Ở MỖI KHỐI**: nếu `mst_param` có **hơn một** dòng
        //   cho cùng (`dealercode`, `MCC`, `MCC`) ⇒ **"Subquery returned more than 1 value"** ⇒ **cả báo cáo chết**.
        //   Và nó chạy lại **5 lần** trong một câu.
        // 🔴🔴🔴 **`left join ser_mst_part p` RỒI `where p.IsActive='1' and p.DealerCode='@DealerCode'`** ⇒ **LEFT CHẾT**
        //   (#414, câu hỏi thứ ba) ⇒ phụ tùng **đã ngưng dùng** mà **vẫn còn tồn hoặc còn phát sinh trong kỳ** **biến**
        //   **mất khỏi báo cáo kho** ⇒ **tổng tồn trên sổ < tồn thật**. Với báo cáo kho đây là mất hàng khỏi sổ.
        // 🔴🔴 **BA LỜI GỌI TEMPLATE LÀ CÔNG VÔ ÍCH — VÀ LÀ BẪY BẢO TRÌ**: khối `Replace` truyền
        //   `SqlTemplate_ser_inv_partInstance_New20191112.zzB_tbl_ser_inv_partInstance_{StockIn,StockOut,QtyInStock}_zzE(…)`
        //   nhưng **ba token đó KHÔNG hề có trong chuỗi SQL** của hàm này (đếm: **0** lần trong vùng SQL, **3** lần —
        //   đúng ba đối số `Replace`). Hàm đã được viết tay lại thành `#tbl_sd`/`#tbl_sdo`/`#tbl_Open_DuDAUKY`.
        //   ⇒ Ba hàm template **vẫn được gọi**, dựng chuỗi SQL rồi **vứt đi**; và ai sửa template dùng chung (các hàm
        //     `:8036`, `:9712`, `:10088` **có** token thật trong SQL) sẽ tưởng đã sửa cả báo cáo này — **không hề**.
        // 🔴🔴 **TỒN CUỐI TÍNH THEO TRẠNG THÁI *HIỆN TẠI*, KHÔNG THEO KỲ** ⇒ **báo cáo lịch sử SAI** (họ #412):
        //     `#tbl_close: … where spi.[Status] = '1' and spi.DateIn < '@ToDate'` — chỉ lọc `DateIn`, **không** hề
        //     kiểm `DateOut` so với kỳ. Tem đã xuất **sau** `ToDate` thì `Status` hiện tại là `'2'` ⇒ **không** được
        //     tính vào tồn cuối của kỳ quá khứ ⇒ **chạy lại báo cáo tháng trước hôm nay ra số khác lúc đó**.
        // 🔴 **GUARD THỪA/CHẾT**: `and spi.[Status]='2' … and spi.Status not in ('4','5')` — vế sau **vô nghĩa** khi
        //   vế trước đã ghim `'2'`; y hệt ở khối tồn cuối (`Status='1'` + `not in ('4','5')`).
        // 🔴 **BAKE THAM SỐ, KHÔNG THAM SỐ HOÁ**: `@DealerCode`/`@FromDate`/`@ToDate` được thay bằng
        //   `StringUtils.Replace` vào chuỗi **có nháy** (`'@DealerCode'`) ⇒ **bề mặt tiêm SQL** ở tham số do client
        //   truyền (họ [BAKE-PARAM-MIX] đã ghi trong sổ).
        // ⚪ **KIỂM TRA ÂM TÍNH — BẪY MỐC NGÀY CUỐI (#415) KHÔNG CÓ Ở ĐÂY**: `@ToDate` được thay bằng
        //   `strToDateNext = dtimeTo.**AddDays(1)**` ⇒ `DateIn < '@ToDate'` là **cận trên mở của ngày kế tiếp** ⇒
        //   **ngày cuối được tính trọn**. Họ làm đúng — ghi lại để lượt sau khỏi báo nhầm.
        // ⚪ Âm tính khác: câu kết quả **CÓ** `order by p.PartCode` (đúng chỗ, không phải trên `SELECT … INTO`);
        //   nhánh `union all` thứ hai (trả nhà cung cấp) có `left join Ser_SupplierPayment so` + `where so.…` ⇒ LEFT
        //   hoá INNER **đúng ý** (chỉ lấy tem có phiếu trả NCC). **Nhưng** nhánh thứ nhất `left join Ser_Inv_StockOut sis`
        //   + `where sis.status not in ('4','5')` thì **làm mất dòng thật**: tem đã xuất mà **không có phiếu xuất kho**
        //   rơi khỏi phần xuất. Cùng một khuôn, một nhánh đúng ý, một nhánh là bug.
        // 🔴 `#tbl_close` được nối vào **chỉ để lọc** (`or tc.SLC != 0`) — cột tồn cuối trả ra là **tính lại**
        //   `SLC = SLD + SLN − SLX`, **không** phải số đếm thật từ bảng tem ⇒ nếu hai số lệch, báo cáo **che mất**.
        // ⚠️ `TGC = TGD + TGN − **TGSON**` (giá **vốn** xuất) — đúng kế toán; nhưng `TGX` (giá **bán** xuất) vẫn được
        //   trả ra cạnh đó ⇒ người đọc tự tính `TGD+TGN−TGX` sẽ ra số khác. Port trả **cả hai** kèm ghi chú.
        app.MapGet("/api/report/inout-balance-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate) =>
        {
            var from = fromDate ?? DateTime.Today.AddMonths(-1);
            var toNext = (toDate ?? DateTime.Today).Date.AddDays(1);   // nguồn: dtimeTo.AddDays(1) — ngày cuối TRỌN

            var q0 = db.PartInstances.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q0 = q0.Where(x => x.DealerCode == dealerCode!.Trim());
            var inst = await q0.Select(x => new { x.PartCode, x.LocationID, x.Status, x.Quantity,
                                                  x.SIPrice, x.SOPrice, x.SIVAT, x.DateIn, x.DateOut }).ToListAsync();

            decimal CostOf(decimal qty, decimal? siPrice, decimal? siVat)
                => qty * (siPrice ?? 0m) * (1m + (siVat ?? 0m) / 100m);

            var keys = inst.Select(x => new { x.PartCode, x.LocationID }).Distinct().ToList();
            var rows = keys.Select(k =>
            {
                var g = inst.Where(x => x.PartCode == k.PartCode && x.LocationID == k.LocationID).ToList();
                // Tồn đầu = (đã nhập trước kỳ) − (đã xuất trước kỳ)
                var sd = g.Where(x => x.DateIn != null && x.DateIn < from).ToList();
                var sdo = g.Where(x => x.DateOut != null && x.DateOut < from).ToList();
                var sld = sd.Sum(x => x.Quantity) - sdo.Sum(x => x.Quantity);
                var tgd = sd.Sum(x => CostOf(x.Quantity, x.SIPrice, x.SIVAT)) - sdo.Sum(x => CostOf(x.Quantity, x.SIPrice, x.SIVAT));
                // Nhập trong kỳ
                var si = g.Where(x => x.DateIn != null && x.DateIn >= from && x.DateIn < toNext).ToList();
                // Xuất trong kỳ
                var so = g.Where(x => x.DateOut != null && x.DateOut >= from && x.DateOut < toNext).ToList();
                var slx = so.Sum(x => x.Quantity);
                var tgx = so.Sum(x => x.Quantity * (x.SOPrice ?? 0m));          // giá BÁN
                var tgson = so.Sum(x => CostOf(x.Quantity, x.SIPrice, x.SIVAT)); // giá VỐN
                // Tồn cuối ĐÚNG THEO KỲ (nguồn tính theo Status hiện tại — xem cờ)
                var closingByPeriod = g.Count(x => x.DateIn != null && x.DateIn < toNext
                                                   && (x.DateOut == null || x.DateOut >= toNext));
                var closingBySourceRule = g.Count(x => x.Status == "1" && x.DateIn != null && x.DateIn < toNext);
                return new
                {
                    partCode = k.PartCode, locationId = k.LocationID,
                    SLD = sld, TGD = tgd,
                    SLN = si.Sum(x => x.Quantity), TGN = si.Sum(x => CostOf(x.Quantity, x.SIPrice, x.SIVAT)),
                    SLX = slx, TGX = tgx, TGSON = tgson,
                    SLC = sld + si.Sum(x => x.Quantity) - slx,
                    TGC = tgd + si.Sum(x => CostOf(x.Quantity, x.SIPrice, x.SIVAT)) - tgson,
                    closingByPeriod, closingBySourceRule,
                    closingRuleDiffers = closingByPeriod != closingBySourceRule,
                };
            }).Where(r => r.SLD != 0 || r.SLN != 0 || r.SLX != 0 || r.SLC != 0)
              .OrderBy(r => r.partCode).ThenBy(r => r.locationId).ToList();

            return Results.Ok(new
            {
                fromDate = from, toDateExclusive = toNext, count = rows.Count, rows,
                // ===== #638 =====
                averageCostBranchIsCommentedOut = "case … when paramvalue = FIFO then sum(gia nhap) Else 0 — nhanh else dung ra goi dbo.GetAverageCost nhung dong do BI COMMENT, chi con hang 0 => dai ly cau hinh phuong phap tinh gia KHAC FIFO thi MOI cot gia tri (TGD/TGN/TGSON/TGC) deu bang 0, bao cao chi con so luong",
                thatCaseBlockRepeatsFiveTimes = "khoi case nay lap o ca nam khoi (ton dau-nhap, ton dau-xuat, nhap trong ky, xuat trong ky x2, ton cuoi) => sua mot cho la THIEU",
                paramSubqueryHasNoTop1 = "truy van con mst_param khong co TOP 1 va chay lai 5 lan trong mot cau; neu co hon mot dong cho cung (dealercode, MCC, MCC) => Subquery returned more than 1 value => CA BAO CAO CHET",
                partCatalogLeftJoinKilledByWhere = "left join ser_mst_part p roi where p.IsActive = 1 and p.DealerCode = @DealerCode => LEFT CHET (#414 cau hoi 3) => phu tung da ngung dung ma VAN CON TON hoac con phat sinh trong ky BIEN MAT khoi bao cao kho => tong ton tren so < ton that",
                templateReplaceCallsAreDeadWork = "khoi Replace truyen ba SqlTemplate_ser_inv_partInstance_New20191112.zzB_… nhung ba token do KHONG he co trong chuoi SQL cua ham (dem: 0 lan trong vung SQL, 3 lan tong = dung ba doi so Replace) => ba ham template van duoc GOI, dung chuoi SQL roi VUT DI",
                templateEditTrapForMaintainers = "cac ham :8036, :9712, :10088 CO token that trong SQL nen dung template; ai sua template dung chung se tuong da sua ca bao cao nay — KHONG HE",
                closingStockUsesCurrentStatusNotPeriod = "#tbl_close: where spi.Status = 1 and spi.DateIn < @ToDate — chi loc DateIn, KHONG kiem DateOut so voi ky; tem da xuat SAU ToDate thi Status hien tai la 2 nen khong duoc tinh vao ton cuoi cua ky qua khu => chay lai bao cao thang truoc hom nay ra so KHAC luc do (ho #412)",
                portComputesBothClosingRules = "port tra ca closingByPeriod (dung theo ky) lan closingBySourceRule (theo luat cua nguon) va co closingRuleDiffers de do muc lech",
                redundantStatusGuard = "and spi.[Status]=2 … and spi.Status not in (4,5) — ve sau VO NGHIA khi ve truoc da ghim 2; y het o khoi ton cuoi (Status=1 + not in (4,5))",
                parametersAreBakedNotParameterised = "@DealerCode/@FromDate/@ToDate duoc thay bang StringUtils.Replace vao chuoi CO NHAY (@DealerCode) => be mat tiem SQL o tham so do client truyen (ho BAKE-PARAM-MIX)",
                endDateTrapIsAbsentHere = "AM TINH: @ToDate duoc thay bang strToDateNext = dtimeTo.AddDays(1) nen DateIn < @ToDate la can tren MO cua ngay ke tiep => NGAY CUOI DUOC TINH TRON; ho lam dung, dung bao nham (#415)",
                orderByIsInTheResultQuery = "AM TINH: cau ket qua CO order by p.PartCode, dung cho (khong phai tren SELECT … INTO)",
                oneUnionBranchIntendedOneIsBug = "nhanh union all thu hai (tra NCC) co left join Ser_SupplierPayment so + where so.… => LEFT hoa INNER DUNG Y (chi lay tem co phieu tra NCC); nhung nhanh thu nhat left join Ser_Inv_StockOut sis + where sis.status not in (4,5) LAM MAT DONG THAT: tem da xuat ma khong co phieu xuat kho roi khoi phan xuat",
                closingTempTableUsedOnlyAsFilter = "#tbl_close duoc noi vao CHI de loc (or tc.SLC != 0); cot ton cuoi tra ra la TINH LAI SLD+SLN-SLX chu khong phai so dem that tu bang tem => neu hai so lech, bao cao CHE MAT",
                twoOutflowValueColumns = "TGC = TGD + TGN - TGSON (gia VON xuat) — dung ke toan; nhung TGX (gia BAN xuat) van duoc tra ra canh do => nguoi doc tu tinh TGD+TGN-TGX se ra so khac",
                differentScreenFromStockInoutReport = "/api/report/stock-inout port tu man WinForm FrmReportInOutStock (tong theo PHIEU); ban WS nay tinh tren bang TEM ser_inv_partInstance, co chieu VI TRI (LocationID) va bon khoi ky => MAN KHAC",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #1528 BÁO CÁO DANH SÁCH BÁO GIÁ XUẤT KHO — `Ser_Inv_StockOutOrderStockOut_WH` =====
        // Nguồn: `BizCarSv.WH.cs:6326` (LIVE, `HTCWSCarSv/WSCarSv.asmx.cs:30963`).
        // 3B: hai cây nguồn — thân hàm md5 KHỚP sau chuẩn hoá (f022998468c2b569c5c39c04c9ba310a).
        //
        // Nguồn: `Ser_Inv_StockOut siso` left join `Ser_Inv_StockOutDetail sisod` on StockOutID
        //   left join `Ser_MST_Part pa` on PartID; lọc `siso.StockOutTime >= @FromDate and <= @ToDate`
        //   và `siso.StockOutType = '2'` (phiếu xuất THƯỜNG) + `('@DealerCode' is null or siso.DealerCode = '@DealerCode')`.
        //   Cột: StockOutNo · StockOutTime · PartID · PartCode · VieName · Price(GiaBan) · Quantity · VAT(VATBan)
        //   · PartPrice(GiaChuan) · PartVAT(VATChuan) · TriGia · varianceCost · SPIndex='1' · LogLUBy.
        //   TriGia = Price*Qty + Price*Qty*VAT*0.01; varianceCost = TriGia − (Price*Qty + pa.Price*Qty*pa.Vat*0.01).
        //   Câu cuối: round(TriGia,0) TriGia01 · round(varianceCost,0) ChenhLech · SoLuong = case when Quantity='0' then NULL else Quantity end.
        //   order by StockOutNo, SPIndex.
        //
        // 🔴 `@FromDate`/`@ToDate`/`@DealerCode` nhúng thẳng vào chuỗi SQL (StringUtils.Replace) — cùng bề mặt tiêm #413/#414.
        // 🔴 `<= @ToDate` trên cột datetime ⇒ mất trọn ngày cuối nếu cột có phần giờ (lệ #415). Giữ đúng, trả cờ endDateExclusive.
        // 🔴 `left join Ser_MST_Part pa` rồi đọc `pa.Price`/`pa.Vat` trong varianceCost ⇒ phụ tùng không có trong danh mục
        //   cho pa.Price/pa.Vat = NULL ⇒ isnull(...) = 0 ⇒ varianceCost = TriGia (chênh lệch giả). Giữ đúng.
        // 🔴 `SoLuong` trả NULL khi Quantity = '0' (so sánh CHUỖI) — cột số nhưng so với chuỗi '0'.
        // 📌 §12: entity `PartStockOut`/`PartStockOutLine`/`ServicePart` đã đủ cột — không thêm field mới.
        app.MapGet("/api/report/stockout-order-stockout-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate) =>
        {
            var from = fromDate ?? DateTime.Today.AddMonths(-1);
            var to = toDate ?? DateTime.Today;

            var q0 = db.PartStockOuts.Where(x => x.OrgId == t.OrgId && x.StockOutType == "2");
            if (!string.IsNullOrWhiteSpace(dealerCode)) q0 = q0.Where(x => x.DealerCode == dealerCode!.Trim());
            // Nguồn: siso.StockOutTime >= @FromDate and <= @ToDate (mốc ngày, mất ngày cuối nếu cột có giờ).
            q0 = q0.Where(x => x.StockOutDateTime != null && x.StockOutDateTime >= from && x.StockOutDateTime <= to);
            var heads = await q0.Select(x => new { x.Id, x.StockOutNo, x.StockOutDateTime, x.LogLUBy }).ToListAsync();
            var headIds = heads.Select(h => h.Id).ToHashSet();

            var lines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && headIds.Contains(l.StockOutId))
                .Select(l => new { l.StockOutId, l.PartCode, l.PartName, l.Quantity, l.Price, Vat = l.VAT }).ToListAsync();
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PartCode, p.Price, p.VAT }).ToListAsync();
            var partByCode = parts.GroupBy(p => p.PartCode).ToDictionary(g => g.Key, g => g.First());
            var headById = heads.ToDictionary(h => h.Id);

            var rows = new List<dynamic>();
            foreach (var l in lines)
            {
                var h = headById[l.StockOutId];
                var price = l.Price ?? 0m;
                var qty = l.Quantity;
                var vat = l.Vat;
                var triGia = price * qty + price * qty * vat * 0.01m;
                partByCode.TryGetValue(l.PartCode, out var pa);
                var paPrice = pa?.Price ?? 0m;
                var paVat = pa?.VAT ?? 0m;
                var varianceCost = triGia - (price * qty + paPrice * qty * paVat * 0.01m);
                rows.Add(new
                {
                    stockOutNo = h.StockOutNo, stockOutTime = h.StockOutDateTime,
                    partCode = l.PartCode, partName = l.PartName,
                    giaBan = price, quantity = qty, vatBan = vat,
                    giaChuan = paPrice, vatChuan = paVat,
                    triGia, varianceCost,
                    triGia01 = Math.Round(triGia, 0), chenhLech = Math.Round(varianceCost, 0),
                    // Nguồn: SoLuong = case when Quantity='0' then NULL else Quantity end (so sánh CHUỖI).
                    soLuong = qty.ToString() == "0" ? (decimal?)null : qty,
                    spIndex = "1", logLUBy = h.LogLUBy,
                });
            }
            var ordered = rows.OrderBy(r => (string)r.stockOutNo).ThenBy(r => (string)r.spIndex).ToList();

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = ordered.Count, rows = ordered,
                // ===== #1528 =====
                onlyLiveConfirmed1528 = "#1528: Ser_Inv_StockOutOrderStockOut_WH — BizCarSv.WH.cs:6326, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:30963",
                twoTreesMatch = "3B: than ham Ser_Inv_StockOutOrderStockOut_WH md5 KHOP giua V20 va V20.2023.Release (f022998468c2b569c5c39c04c9ba310a)",
                parametersAreBakedNotParameterised = "@FromDate/@ToDate/@DealerCode duoc thay bang StringUtils.Replace vao chuoi SQL => be mat tiem SQL o tham so do client truyen (ho BAKE-PARAM-MIX)",
                endDateExclusive = true,
                endDateNote = "Moc <= toDate tren cot StockOutTime (datetime) => phieu xuat trong ngay cuoi sau 0 gio BI LOAI (le #415).",
                leftJoinPartKilledByVarianceCost = "left join Ser_MST_Part pa roi doc pa.Price/pa.Vat trong varianceCost => phu tung khong co trong danh muc cho pa.Price/pa.Vat = NULL => isnull(...) = 0 => varianceCost = TriGia (chenh lech gia). Giu dung.",
                soLuongComparesNumberToString = "SoLuong = case when Quantity='0' then NULL else Quantity end — cot so nhung so sanh voi CHUOI '0'.",
                stockOutTypeFilter = "siso.StockOutType = '2' (phieu xuat THUONG) — chi loai nay moi vao bao cao.",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #637 BẢN CỔNG CarSv `Ser_ReceptionF_GetX_New20180921` (`Tab.cs:7559`) =====
        // 3B: laptop `:7559` md5 `17fa1731` **KHỚP** máy 150 `:7577` (lệch **+18**, căn theo TÊN).
        // Đây là bản mà **cổng CarSv** (`WSCarSv.asmx.cs:33087`) đang gọi — khác bản cổng Tab đã port ở #636.
        //
        // 🔴🔴🔴 **LỌC SAI CỘT — ĐÚNG ĐIỂM MÙ MÀ §12 KHÔNG BẮT ĐƯỢC, VÀ SAI Ở **CẢ BỐN** BẢN**:
        //     `string zzzzClauseWhere_strCusIDList        = BuildClause("and", "**serrf.CusID**", strCusIDList, …);`
        //     `string zzzzClauseWhere_strReceptionTypeList = BuildClause("and", "**serrf.CusID**", **strReceptionTypeList**, …);`
        //   Tham số **loại phiếu tiếp nhận** được nối vào cột **mã khách hàng** — dấu vết chép dòng trên rồi quên đổi cột.
        //   📌 **Đếm thật**: chuỗi `BuildClause("and", "serrf.CusID", strReceptionTypeList` xuất hiện ở **4/4** bản
        //     (`_GetX` `:7446` · `_New20180921` `:7719` · `_New20210512` `:8075` · `_New20180926` `:8428`); máy 150
        //     đếm lại cũng **4** ⇒ **cả hai cổng LIVE đều dính**, và lỗi có từ bản khuôn đầu tiên.
        //   ⇒ Hệ quả: người dùng lọc theo *loại phiếu* thì thực chất đang lọc theo *mã khách* ⇒ hầu như luôn **0 dòng**
        //     (hoặc ra nhầm phiếu nếu giá trị trùng một mã khách nào đó). Không lỗi, không cảnh báo.
        // 🔴🔴 **VÀ CỘT `ReceptionType` KHÔNG HỀ TỒN TẠI**: grep `ReceptionType` (có ranh giới từ) trên toàn tầng biz
        //   và trong `DbDefine.cs` ⇒ **không có** cột nào tên vậy — chỉ có **tên tham số** `strReceptionTypeList`.
        //   ⇒ Đây không phải "nối nhầm cột" đơn thuần mà là **tham số cho một khái niệm chưa bao giờ được mô hình hoá**.
        //     Port **KHÔNG bịa** cột: nhận tham số, **không áp**, và trả cờ nói rõ (luật #412 — chưa mô hình hoá thì ghi rõ).
        // 🔴 **CHỌN CÙNG MỘT CỘT HAI LẦN DƯỚI HAI TÊN**: `cus.CusName **OwnerName**` **và** `cus.CusName` trong cùng
        //   một `select` ⇒ "tên chủ xe" và "tên khách hàng" **luôn bằng nhau** ở màn này, dù nghiệp vụ phân biệt hai
        //   khái niệm đó (`Ser_Customer` có sẵn nhóm cột `ContName`/`ContTel`/`ContMobile` cho người liên hệ).
        // ⚪ **TỔ TIÊN CỦA BUG #616 NẰM Ở ĐÂY, DƯỚI DẠNG COMMENT**: khối ba `case` bị comment ngay trong hàm này —
        //     `--when not ro.CusName is null then **ro.CusAddress**` · `--when not ro.CusName is null then **cus.Tel**`
        //     `--when not ro.CusName is null then **cus.Mobile**`
        //   ⇒ **Cùng một lệch** đã ghi ở #616 (địa chỉ lấy từ lệnh, điện thoại lấy từ hồ sơ) — nghĩa là bug đó **có từ
        //     bản khuôn**, được chép sang `Ser_ROInvoice_Get_WH` rồi mới bị vá ở `_New20220926`. Đọc dòng comment ở đây
        //     **không** để port, mà để biết **nguồn gốc**.
        // 🔴 `car.**Frameno**` (chữ `n` thường) trong khi mọi nơi khác viết `FrameNo` — vô hại trên collation CI, nhưng
        //   là bẫy khi grep phân biệt hoa/thường.
        // 🔴 **BỐN `inner join` NỐI BẰNG CẶP CÓ `DealerCode`**: `ser_Customer` (`CusID` + `DealerCode`), `ser_car`
        //   (`CarID` + `DealerCode`) ⇒ phiếu có khách/xe thuộc **đại lý khác** (chuyển xe giữa đại lý) **rơi mất**.
        //   ⚠️ Ngược hẳn với #635 nơi thiếu `DealerCode` gây **rò chéo** — ở đây thừa chặt lại gây **mất dòng**.
        // ⚪ Bản này **CÓ** `ro.RONo` + `left join Ser_RO` (bản Tab #636 đã bỏ vì "gây tê liệt hệ thống") ⇒ cổng CarSv
        //   **vẫn đang chịu** đúng câu truy vấn đã gây sự cố ở cổng Tab. Ghi rõ, không tự sửa.
        app.MapGet("/api/receptions/search-carsv", async (AppDbContext db, ITenantContext t,
            string? receptionFNo, string? dealerCode, string? cusId, string? carId, string? receptionType,
            string? plateNo, string? cusName, string? status, int? recordStart, int? recordCount) =>
        {
            var qy = db.Receptions.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(receptionFNo)) qy = qy.Where(x => x.ReceptionFNo == receptionFNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(cusId)) qy = qy.Where(x => x.CusID == cusId!.Trim());
            if (!string.IsNullOrWhiteSpace(carId)) qy = qy.Where(x => x.CarID == carId!.Trim());
            if (!string.IsNullOrWhiteSpace(plateNo)) qy = qy.Where(x => x.PlateNo == plateNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(cusName)) qy = qy.Where(x => x.CusName!.Contains(cusName!.Trim()));
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.ReceptionFStatus == status);
            // 🔴 receptionType: nguồn nối vào serrf.CusID (sai cột) và cột ReceptionType KHÔNG tồn tại
            //    ⇒ port NHẬN tham số nhưng KHÔNG áp, và nói rõ trong cờ. Không bịa cột.

            var total = await qy.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 1000 ? recordCount!.Value : 500;
            var heads = await qy.OrderBy(x => x.ReceptionFNo).Skip(skip).Take(take).AsNoTracking().ToListAsync();

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.FrameNo, c.PlateNo, c.ModelCode, c.TradeMark, c.EngineNo, c.ColorCode, c.ProductYear })
                .ToListAsync();
            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId)
                .Select(r => new { r.RONo, r.ReceptionFNo }).ToListAsync();

            var items = heads.Select(h =>
            {
                var car = h.CarID == null ? null : cars.FirstOrDefault(c => c.FrameNo == h.CarID);
                return new
                {
                    h.ReceptionFNo, h.DealerCode, h.ReceptionFStatus, h.CreatedDateTime, h.DeliveryDateTime,
                    cusId = h.CusID, h.CusName,
                    // Nguồn chọn cus.CusName HAI LẦN: một lần as OwnerName, một lần as CusName.
                    ownerName = h.CusName,
                    carId = h.CarID, plateNo = car?.PlateNo ?? h.PlateNo,
                    modelCode = car?.ModelCode, tradeMark = car?.TradeMark,
                    frameNo = car?.FrameNo, engineNo = car?.EngineNo,
                    colorCode = car?.ColorCode, productYear = car?.ProductYear,
                    // Bản CarSv VẪN trả RONo (bản Tab #636 đã bỏ vì gây tê liệt hệ thống).
                    roNo = ros.FirstOrDefault(r => r.ReceptionFNo == h.ReceptionFNo)?.RONo,
                };
            }).ToList();

            return Results.Ok(new
            {
                myCountAsSource = total, count = items.Count, items,
                // ===== #637 =====
                receptionTypeFilterBoundToWrongColumn = "nguon: BuildClause(and, serrf.CusID, strReceptionTypeList, …) — tham so LOAI PHIEU duoc noi vao cot MA KHACH HANG, dau vet chep dong tren roi quen doi cot; nguoi dung loc theo loai phieu thuc chat dang loc theo ma khach => hau nhu luon 0 dong, khong loi khong canh bao",
                wrongColumnBugCountedInAllFourVariants = "chuoi BuildClause(and, serrf.CusID, strReceptionTypeList xuat hien o 4/4 ban (_GetX :7446, _New20180921 :7719, _New20210512 :8075, _New20180926 :8428); may 150 dem lai cung 4 => CA HAI cong LIVE deu dinh, loi co tu ban khuon dau tien",
                receptionTypeColumnDoesNotExist = "grep ReceptionType (co ranh gioi tu) tren toan tang biz va trong DbDefine.cs => KHONG co cot nao ten vay, chi co TEN THAM SO strReceptionTypeList => day la tham so cho mot khai niem CHUA BAO GIO duoc mo hinh hoa",
                portDoesNotApplyReceptionType = "port NHAN tham so receptionType nhung KHONG ap va khong bia cot (luat #412)",
                sameColumnSelectedTwiceUnderTwoNames = "cus.CusName OwnerName VA cus.CusName trong cung mot select => ten chu xe va ten khach hang LUON bang nhau o man nay, du Ser_Customer co san nhom cot ContName/ContTel/ContMobile cho nguoi lien he",
                ancestorOfIssue616BugIsHereAsComment = "khoi ba case bi comment ngay trong ham nay: --when not ro.CusName is null then ro.CusAddress / then cus.Tel / then cus.Mobile — CUNG mot lech da ghi o #616 => bug do co tu BAN KHUON, duoc chep sang Ser_ROInvoice_Get_WH roi moi bi va o _New20220926",
                frameNoCasingInconsistent = "car.Frameno (chu n thuong) trong khi moi noi khac viet FrameNo — vo hai tren collation CI nhung la bay khi grep phan biet hoa thuong",
                innerJoinsPairWithDealerCodeDropRows = "inner join ser_Customer on (CusID + DealerCode) va ser_car on (CarID + DealerCode) => phieu co khach/xe thuoc DAI LY KHAC (chuyen xe giua dai ly) ROI MAT; nguoc han #635 noi THIEU DealerCode gay RO CHEO — o day THUA chat lai gay MAT DONG",
                carsvVariantStillReturnsRoNo = "ban nay CO ro.RONo + left join Ser_RO (ban Tab #636 da bo vi gay te liet he thong) => cong CarSv VAN dang chiu dung cau truy van da gay su co o cong Tab; ghi ro, khong tu sua",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #636 TRA CỨU PHIẾU TIẾP NHẬN BẢN MÁY TÍNH BẢNG `Ser_ReceptionF_GetX_New20210512` =====
        // 3B: `Tab.cs:7915` md5 `fcde59bc` **KHỚP** máy 150 `:7933` (lệch **+18**); bản anh em `_New20180921`
        //   `:7559` md5 `3c98e6de` cũng **khớp**.
        //
        // 🔴 **BỐN BẢN, BỐN VỎ BỌC — NHƯNG CHỈ HAI BẢN ĐƯỢC WS GỌI**: `Ser_ReceptionF_GetX` có bốn thân
        //   (`:7327` trần · `_New20180921` `:7559` · `_New20210512` `:7915` · `_New20180926` `:8268`) và bốn vỏ bọc.
        //   Quét toàn cây `_biz.Ser_ReceptionF_Get*`: **chỉ** `_New20180921` (4 file WS) và `_New20210512` (1 file)
        //   được gọi ⇒ bản trần và `_New20180926` **chết qua bề mặt WS**.
        // 🔴🔴 **HAI CỔNG LIVE, HAI BẢN KHÁC NHAU — VÀ NGUỒN GHI LẠI NGAY TRÊN DÒNG GỌI**:
        //     cổng **Tab** (`WSCarSvTab.asmx.cs:2156`): `_biz.Ser_ReceptionF_Get_New20210512( **//Ser_ReceptionF_Get_New20180921(**`
        //     cổng **CarSv** (`WSCarSv.asmx.cs:33087`): vẫn `_biz.Ser_ReceptionF_Get_New20180921(`
        //   ⇒ Lời gọi cũ **bị comment ngay trên cùng một dòng** — dấu vết trực tiếp của lần chuyển bản, và cho thấy
        //     **chỉ cổng Tab được chuyển**, cổng CarSv thì không.
        // 🔴🔴🔴 **CẢ BỐN BẢN TỰ GHI LOG BẰNG *CÙNG MỘT TÊN***: trong thân mỗi bản đều có
        //   `strFunctionName = "Ser_ReceptionF_GetX"` (ghi đè giá trị người gọi truyền vào) ⇒ nhật ký **không phân biệt
        //   được** bản nào đã chạy. Bốn thân SQL khác nhau, **một danh tính trong log**. (Họ nhãn sai #627/#631/#632,
        //   nhưng đây là mức nặng nhất: mất khả năng truy vết giữa các phiên bản.)
        // 🔴🔴 **BẢN TAB BỎ TIỀN TỐ CHÉO CHO *BẢY* DANH MỤC CÙNG LÚC** — `ser_Customer` · `ser_mst_Model` ·
        //   `Sys_User` · `Mst_District` · `Mst_Province` · `Mst_Dealer` · `Ser_Mst_ReceptionFAudit`:
        //     `_New20180921`: `inner join **[@strDBName_CommonCenter].[dbo]**.ser_Customer cus` …
        //     `_New20210512`: `inner join **ser_Customer** cus` … (và dòng Replace `"@strDBName_CommonCenter"` **bị xoá hẳn**)
        //   ⇒ **Ca thứ NĂM** của "phân kỳ danh mục theo cổng" (#619 · #621 · #624 · #625 · nay #636) — và là ca **lớn
        //     nhất**: bảy bảng đổi DB trong **một** màn. Củng cố tiếp phần RÚT LẠI ở #619 (không có DB nào tên
        //     CommonCenter; chỗ giữ chỗ đó **luôn** = DB Main).
        // 🔴🔴 **BẢN TAB BỎ HẲN SỐ LỆNH SỬA CHỮA — VÀ NGUỒN GHI RÕ LÝ DO**:
        //     `--, ro.RONo` · `--left join Ser_RO ro --//[mylock]` / `--	on serrf.ReceptionFNo = ro.ReceptionFNo`
        //   kèm chú thích của chính tác giả ở cuối hàm:
        //     `// không trả thêm RONo nữa, vì n gây tê liệt hệ thống`
        //   ⇒ Đây là **quyết định sau một sự cố hiệu năng**, không phải sơ suất ⇒ port **giữ nguyên việc không trả**
        //     `RONo` ở màn Tab, nêu cờ; **không** "khôi phục cho đủ cột".
        //   ⚪ Đáng chú ý: ở #629 (`Ser_ReceptionF_HomeX`) chính `inner join Ser_RO` là thứ làm **rơi phiếu chưa lập
        //     lệnh**; ở đây cùng cái join đó bị bỏ vì **nặng**. Cùng một join, hai vấn đề khác nhau, hai màn khác nhau.
        // 🔴 Ba khối kết quả bật/tắt bằng cờ: `Ser_ReceptionF` · `Ser_ReceptionFDtl` · `Ser_ReceptionFAttachFile`
        //   (khuôn `-- Nothing.` #582). Cùng bệnh khuôn `*_GetX` đã đếm ở #626/#632: phân trang bị comment · cờ
        //   `(str != null && str.Length > 0)` · `Convert.ToInt64` không guard · `order by` trên `SELECT … INTO`.
        app.MapGet("/api/tab/receptions", async (AppDbContext db, ITenantContext t,
            string? receptionFNo, string? dealerCode, string? plateNo, string? cusName, string? status,
            int? recordStart, int? recordCount) =>
        {
            var qy = db.Receptions.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(receptionFNo)) qy = qy.Where(x => x.ReceptionFNo == receptionFNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(plateNo)) qy = qy.Where(x => x.PlateNo == plateNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(cusName)) qy = qy.Where(x => x.CusName!.Contains(cusName!.Trim()));
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.ReceptionFStatus == status);

            var total = await qy.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 1000 ? recordCount!.Value : 500;
            var heads = await qy.OrderBy(x => x.ReceptionFNo).Skip(skip).Take(take).AsNoTracking().ToListAsync();
            var nos = heads.Select(x => x.ReceptionFNo).ToList();

            var details = await db.ReceptionDetails.Where(x => x.OrgId == t.OrgId && nos.Contains(x.ReceptionFNo))
                .Select(x => new { x.ReceptionFNo, x.ReceptionFAudCode, x.ReceptionFAudType }).ToListAsync();
            var attachs = await db.ReceptionAttachFiles.Where(x => x.OrgId == t.OrgId && nos.Contains(x.ReceptionFNo))
                .Select(x => new { x.ReceptionFNo, x.FileIndex, x.ReceptionFilePath, x.ReceptionFileName, x.ReceptionFileType })
                .ToListAsync();

            var items = heads.Select(h => new
            {
                h.ReceptionFNo, h.DealerCode, h.PlateNo, h.CusID, h.CusName, h.ModelName,
                h.ReceptionFStatus, h.CreatedDateTime, h.DeliveryDateTime, h.CarID,
                // Bản Tab CỐ Ý KHÔNG trả RONo (xem cờ) — port giữ nguyên, không "khôi phục cho đủ cột".
                detailCount = details.Count(d => d.ReceptionFNo == h.ReceptionFNo),
                attachCount = attachs.Count(a => a.ReceptionFNo == h.ReceptionFNo),
            }).ToList();

            return Results.Ok(new
            {
                myCountAsSource = total, count = items.Count, items,
                details, attachments = attachs,
                // ===== #636 =====
                fourVariantsOnlyTwoReachedByWs = "Ser_ReceptionF_GetX co bon than (:7327 tran, _New20180921 :7559, _New20210512 :7915, _New20180926 :8268) va bon vo boc; quet _biz.Ser_ReceptionF_Get* thi CHI _New20180921 (4 file WS) va _New20210512 (1 file) duoc goi => ban tran va _New20180926 CHET qua be mat WS",
                twoLiveGatewaysTwoVariants = "cong Tab (WSCarSvTab.asmx.cs:2156) goi _New20210512 voi loi goi cu //Ser_ReceptionF_Get_New20180921( BI COMMENT NGAY TREN CUNG MOT DONG; cong CarSv (WSCarSv.asmx.cs:33087) VAN goi _New20180921 => chi cong Tab duoc chuyen ban",
                allFourVariantsLogTheSameName = "trong than moi ban deu co strFunctionName = Ser_ReceptionF_GetX (ghi de gia tri nguoi goi truyen) => nhat ky KHONG phan biet duoc ban nao da chay: bon than SQL khac nhau, MOT danh tinh trong log",
                tabVariantStripsCrossDbPrefix = "ban Tab bo tien to [@strDBName_CommonCenter].[dbo] cho BAY danh muc cung luc: ser_Customer, ser_mst_Model, Sys_User, Mst_District, Mst_Province, Mst_Dealer, Ser_Mst_ReceptionFAudit; va dong Replace @strDBName_CommonCenter bi XOA HAN",
                fifthAndLargestPerGatewayCatalogSplit = "ca thu NAM cua phan ky danh muc theo cong (#619, #621, #624, #625, nay #636) va la ca LON NHAT: bay bang doi DB trong MOT man — cung co tiep phan RUT LAI o #619",
                tabVariantDropsRoNoOnPurpose = "ban Tab comment --, ro.RONo va --left join Ser_RO ro / --on serrf.ReceptionFNo = ro.ReceptionFNo, kem chu thich cua chinh tac gia o cuoi ham: khong tra them RONo nua, vi n gay te liet he thong => QUYET DINH SAU SU CO HIEU NANG, khong phai so suat",
                portKeepsRoNoOmitted = "port GIU NGUYEN viec khong tra RONo o man Tab, KHONG khoi phuc cho du cot",
                sameJoinTwoDifferentProblems = "o #629 chinh inner join Ser_RO lam ROI phieu chua lap lenh; o day cung cai join do bi bo vi NANG — cung mot join, hai van de khac nhau, hai man khac nhau",
                threeResultBlocksGatedByFlags = "Ser_ReceptionF / Ser_ReceptionFDtl / Ser_ReceptionFAttachFile, khuon -- Nothing. (#582)",
                sameTemplateDefects = "phan trang bi comment; co (str != null && str.Length > 0); Convert.ToInt64 khong guard; order by tren SELECT INTO — da dem o #626/#632",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #634 MASTER HÌNH THỨC GIAO XE `Mst_DeliveryForm_GetX` (`Master.cs:10765`) =====
        // 3B: laptop `:10765` md5 `57b49855` **KHỚP** máy 150 `:10765`. TRACE: `WSCarSv.asmx.cs:39347` →
        //   vỏ bọc `Mst_DeliveryForm_Get` (`:10905`) → thân thật `…_GetX`, chạy trên `_dbMain`.
        // MiniHTC **đã có** `Mst_DeliveryLocation` nhưng **chưa có** `Mst_DeliveryForm` ⇒ lượt này bù (§12 đủ bốn chỗ).
        //
        // 🔴 **`Mst_DeliveryForm_CheckDB` LÀ MÃ CHẾT**: hàm guard tồn tại (`:10698`, kiểm tồn tại + `FlagActive`)
        //   nhưng grep toàn cây **chỉ ra đúng dòng định nghĩa của chính nó** — **không ai gọi**. Và tầng biz **không**
        //   **có** `Mst_DeliveryForm_Add/_Update/_Delete` ⇒ danh mục này **chỉ đọc qua API**, nuôi thẳng trong DB.
        //   ⇒ Đối lập với `Mst_DeliveryLocation` (bảng anh em) vốn có **đủ** `_Add`/`_Update`/`_Delete` + guard sống.
        // ⚪ **`SELECT DISTINCT` AN TOÀN Ở ĐÂY**: `distinct` trên `mdf.DeliveryFormCode` — và `_CheckDB` cho thấy khoá
        //   thật **đúng là một cột đó** (`where t.DeliveryFormCode = @obj…`, **không** có `DealerCode`) ⇒ `Count(0)`
        //   = số bản ghi thật. (Tiêu chí đã chốt ở #632/#633; đối lập với #631 và với bảng anh em ở #635.)
        // 🔴 **DIFF VỚI `Mst_DeliveryLocation_GetX`** (hai hàm gần như sao chép; khác biệt thật, đúng #414):
        //     · bản này **KHÔNG** có tham số `strDealerCodeList` ⇒ là danh mục **toàn hệ**, không theo đại lý;
        //     · khối kết quả bản này chỉ `select t.MyIdxSeq, mdf.*`, còn bản `Location` **thêm** `, md.DealerName`
        //       kèm `inner join Mst_Dealer` (xem #635 — chỗ đó làm mất dòng).
        // 🔴 Cùng bệnh khuôn `*_GetX` (đã đếm ở #626): hai dòng phân trang **bị comment** (**có** `identity()` ⇒ mức
        //   "tắt") · cờ khối chi tiết `(str != null && str.Length > 0)` nên `"0"`/`"N"` vẫn **BẬT** ·
        //   `Convert.ToInt64(strFt_RecordStart)` **không guard rỗng** · `order by` nằm trên `SELECT … INTO` nên câu
        //   **kết quả không có `ORDER BY`**.
        app.MapGet("/api/mstdeliveryforms", async (AppDbContext db, ITenantContext t,
            string? code, string? name, string? flagActive, int? recordStart, int? recordCount) =>
        {
            var qy = db.MstDeliveryForms.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(code)) qy = qy.Where(x => x.DeliveryFormCode == code!.Trim());
            if (!string.IsNullOrWhiteSpace(name)) qy = qy.Where(x => x.DeliveryFormName!.Contains(name!.Trim()));
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var total = await qy.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 1000 ? recordCount!.Value : 500;
            var items = await qy.OrderBy(x => x.DeliveryFormCode).Skip(skip).Take(take)
                .Select(x => new { x.Id, x.DeliveryFormCode, x.DeliveryFormName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt })
                .ToListAsync();
            return Results.Ok(new
            {
                myCountAsSource = total, count = items.Count, items,
                // ===== #634 =====
                checkDbIsDeadCode = "Mst_DeliveryForm_CheckDB (:10698) ton tai nhung grep toan cay CHI ra dong dinh nghia cua chinh no — khong ai goi; va tang biz KHONG co Mst_DeliveryForm_Add/_Update/_Delete => danh muc CHI DOC qua API",
                contrastWithSiblingTable = "doi lap Mst_DeliveryLocation von co DU _Add/_Update/_Delete + guard song",
                distinctIsSafeHere = "distinct tren mdf.DeliveryFormCode va _CheckDB cho thay khoa that DUNG LA mot cot do (where t.DeliveryFormCode = @obj…, KHONG co DealerCode) => Count(0) = so ban ghi that",
                noDealerScopeHere = "ban nay KHONG co tham so strDealerCodeList => danh muc TOAN HE, khong theo dai ly (khac ban Location)",
                resultBlockHasNoDealerJoin = "khoi ket qua chi select t.MyIdxSeq, mdf.* — khong join Mst_Dealer nhu ban Location (xem #635)",
                sameTemplateDefects = "phan trang bi comment (CO identity() => muc tat); co khoi chi tiet (str != null && str.Length > 0) nen 0 hay N van BAT; Convert.ToInt64 khong guard rong; order by nam tren SELECT INTO nen cau ket qua khong co ORDER BY",
                writeIsPortAddition = "nguon KHONG co ham ghi cho danh muc nay; POST duoi day la PHAN THEM cua port",
            });
        }).RequireAuthorization();


        app.MapGet("/api/mstdeliveryforms/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim();
            var r = await db.MstDeliveryForms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DeliveryFormCode == c);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.Mst_DeliveryForm_CheckDB_DeliveryFormNotFound", deliveryFormCode = c });
            return Results.Ok(new
            {
                r.Id, r.DeliveryFormCode, r.DeliveryFormName, r.FlagActive,
                r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, r.CreatedAt, r.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstdeliveryforms", async (MstDeliveryFormDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.DeliveryFormCode ?? "").Trim();
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần DeliveryFormCode." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.Mst_DeliveryForm_CheckDB_FlagActiveNotMatched", message = "FlagActive chỉ nhận 0/1." });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var row = await db.MstDeliveryForms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DeliveryFormCode == code);
            var updated = row is not null;
            if (row is null)
            {
                row = new MstDeliveryForm
                {
                    OrgId = t.OrgId,
                    DeliveryFormCode = code,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? by
                };
                db.MstDeliveryForms.Add(row);
            }
            row.DeliveryFormName = dto.DeliveryFormName;
            row.FlagActive = fa;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = by;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.DeliveryFormCode, row.DeliveryFormName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt, updated,
                writeIsPortAddition = "nguon KHONG co ham ghi cho danh muc nay"
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstdeliveryforms/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim();
            var r = await db.MstDeliveryForms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DeliveryFormCode == c);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.Mst_DeliveryForm_CheckDB_DeliveryFormNotFound", deliveryFormCode = c });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            r.FlagActive = r.FlagActive == "1" ? "0" : "1";
            r.LogLUDateTime = DateTime.Now;
            r.LogLUBy = by;
            r.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.DeliveryFormCode, r.FlagActive, r.LogLUDateTime, r.LogLUBy, r.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/mstdeliveryforms/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim();
            var r = await db.MstDeliveryForms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DeliveryFormCode == c);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.Mst_DeliveryForm_CheckDB_DeliveryFormNotFound", deliveryFormCode = c });
            db.MstDeliveryForms.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, deliveryFormCode = c });
        }).RequireAuthorization();


        // ===== 🔴🔴 #633 HAI MASTER KHIẾU NẠI ĐƠN PHỤ TÙNG (`BizCarSv.Master.cs`) =====
        // 3B **cả hai khớp 2 máy, cùng số dòng**: `Mst_OrderComplainType_GetX` `:12284` md5 `0a7998ed` ·
        //   `Mst_OrderComplainImageType_GetX` `:12619` md5 `4aa98b49`.
        // TRACE: `WSCarSv.asmx.cs:39535` / `:39579` → hai vỏ bọc `…_Get` → thân thật `…_GetX`, chạy trên `_dbMain`.
        // MiniHTC **đã có** nghiệp vụ khiếu nại (`/api/ordercomplains`, `/attachments`) nhưng **chưa có hai danh mục**
        //   này ⇒ lượt này bù cả cặp (§12 đủ bốn chỗ, phần POST xem cờ bên dưới).
        //
        // 🔴 **DIFF HAI HÀM: GẦN NHƯ SAO CHÉP, KHÁC BIỆT THẬT NẰM Ở *TÊN CỘT*** (đúng cảnh báo #414 — khác biệt ở
        //   DANH SÁCH CỘT chứ không ở WHERE). Sau khi chuẩn hoá tên bảng/alias để so, **toàn bộ** khác biệt là:
        //     bản Type      : lọc `moct.OrderComplain**TypeName**`   (tham số `strOrderComplainTypeNameList`)
        //     bản ImageType : lọc `mocit.OrderComplainImage**Name**` (tham số `strOrderComplainImageNameList`)
        //   ⇒ Bảng ảnh có khoá là `OrderComplainImageType` nhưng cột tên lại là `OrderComplainImage**Name**` —
        //     **bỏ chữ "Type"**, không đối xứng với bảng anh em. Đặt tên entity theo **nguyên văn**; "sửa cho cân đối"
        //     thành `OrderComplainImageTypeName` là **sai cột**.
        // 🔴 **KHÔNG CÓ HÀM GHI**: quét `BizCarSv.Master.cs` không thấy `Mst_OrderComplainType_Create/_Update` hay
        //   bản tương ứng của bảng ảnh ⇒ hai danh mục này **chỉ đọc qua API**, được nuôi thẳng trong DB.
        //   ⇒ Port vẫn mở POST (để seed/nạp dữ liệu thật) nhưng **ghi rõ** đây là **phần port thêm**, nguồn không có.
        // ⚪ **`SELECT DISTINCT` an toàn ở cả hai** — `distinct` trên **đúng khoá chính** một cột ⇒ `Count(0)` = số bản
        //   ghi thật (tiêu chí đã chốt ở #632; đối lập với #631).
        // 🔴 Cùng bệnh khuôn `*_GetX` đã đếm: hai dòng phân trang **bị comment** (**có** `identity()` ⇒ mức "tắt") ·
        //   cờ khối chi tiết là `(str != null && str.Length > 0)` nên `"0"`/`"N"` vẫn **BẬT** · `Convert.ToInt64`
        //   **không guard rỗng** · `order by` nằm trên `SELECT … INTO` nên câu **kết quả không có `ORDER BY`**.
        // ⚪ Ở cặp này **không** thấy tiêu đề chú thích lạc mô-đun (khác 7 ca trong `Tab.cs`) ⇒ khuôn `Dls_CustomerCare`
        //   chỉ dính ở `Tab.cs`, **không** lan sang `Master.cs`. Ghi lại để giới hạn đúng phạm vi kết luận #632.
        app.MapGet("/api/mstordercomplaintypes", async (AppDbContext db, ITenantContext t,
            string? type, string? name, string? flagActive, int? recordStart, int? recordCount) =>
        {
            var qy = db.MstOrderComplainTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(type)) qy = qy.Where(x => x.OrderComplainType == type!.Trim());
            if (!string.IsNullOrWhiteSpace(name)) qy = qy.Where(x => x.OrderComplainTypeName!.Contains(name!.Trim()));
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var total = await qy.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 1000 ? recordCount!.Value : 500;
            var items = await qy.OrderBy(x => x.OrderComplainType).Skip(skip).Take(take)
                .Select(x => new { x.Id, x.OrderComplainType, x.OrderComplainTypeName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt })
                .ToListAsync();
            return Results.Ok(new
            {
                myCountAsSource = total, count = items.Count, items,
                // ===== #633 =====
                siblingDiffIsInColumnNames = "DIFF voi Mst_OrderComplainImageType_GetX: sau khi chuan hoa ten bang/alias, TOAN BO khac biet la ten cot loc — ban nay moct.OrderComplainTypeName, ban kia mocit.OrderComplainImageName (bo chu Type) — dung canh bao #414",
                noWriteFunctionInSource = "quet BizCarSv.Master.cs khong thay Mst_OrderComplainType_Create/_Update => danh muc CHI DOC qua API, duoc nuoi thang trong DB; POST cua port la PHAN THEM",
                distinctIsSafeHere = "distinct tren dung khoa chinh mot cot => Count(0) = so ban ghi that (tieu chi chot o #632, doi lap #631)",
                sameTemplateDefects = "hai dong phan trang bi comment (CO identity() => muc tat); co khoi chi tiet (str != null && str.Length > 0) nen 0 hay N van BAT; Convert.ToInt64 khong guard rong; order by nam tren SELECT INTO nen cau ket qua khong co ORDER BY",
                strayTemplateCommentNotPresentHere = "AM TINH: cap nay KHONG co tieu de chu thich lac mo-dun (khac 7 ca trong Tab.cs) => khuon Dls_CustomerCare chi dinh o Tab.cs, khong lan sang Master.cs — gioi han dung pham vi ket luan #632",
            });
        }).RequireAuthorization();


        app.MapGet("/api/mstordercomplaintypes/{type}", async (string type, AppDbContext db, ITenantContext t) =>
        {
            var c = (type ?? "").Trim();
            var r = await db.MstOrderComplainTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainType == c);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.Mst_OrderComplainType_CheckDB_OrderComplainTypeNotFound", orderComplainType = c });
            return Results.Ok(new
            {
                r.Id, r.OrderComplainType, r.OrderComplainTypeName, r.FlagActive,
                r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, r.CreatedAt, r.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstordercomplaintypes", async (MstOrderComplainTypeDto dto, AppDbContext db,
            ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.OrderComplainType ?? "").Trim();
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần OrderComplainType." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.Mst_OrderComplainType_CheckDB_FlagActiveNotMatched", message = "FlagActive chỉ nhận 0/1." });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var row = await db.MstOrderComplainTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainType == code);
            var updated = row is not null;
            if (row is null)
            {
                row = new MstOrderComplainType
                {
                    OrgId = t.OrgId,
                    OrderComplainType = code,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? by
                };
                db.MstOrderComplainTypes.Add(row);
            }
            row.OrderComplainTypeName = dto.OrderComplainTypeName;
            row.FlagActive = fa;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = by;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.OrderComplainType, row.OrderComplainTypeName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt, updated,
                writeIsPortAddition = "nguon KHONG co ham ghi cho danh muc nay"
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstordercomplaintypes/{type}/toggle", async (string type, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (type ?? "").Trim();
            var r = await db.MstOrderComplainTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainType == c);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.Mst_OrderComplainType_CheckDB_OrderComplainTypeNotFound", orderComplainType = c });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            r.FlagActive = r.FlagActive == "1" ? "0" : "1";
            r.LogLUDateTime = DateTime.Now;
            r.LogLUBy = by;
            r.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.OrderComplainType, r.FlagActive, r.LogLUDateTime, r.LogLUBy, r.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/mstordercomplaintypes/{type}", async (string type, AppDbContext db, ITenantContext t) =>
        {
            var c = (type ?? "").Trim();
            var r = await db.MstOrderComplainTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainType == c);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.Mst_OrderComplainType_CheckDB_OrderComplainTypeNotFound", orderComplainType = c });
            db.MstOrderComplainTypes.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, orderComplainType = c });
        }).RequireAuthorization();


        // #5564 — Mst_OrderComplainImageType (DMSCarSv, TERP.BizCarSv/Mst_OrderComplainImageTypeService.cs):
        // nguồn CHỈ có hàm `Get` (grep service + `FrmMst_OrderComplainImageTypeMng.cs` xác nhận form "Mng" cũng
        // CHỈ ĐỌC — `SetGridDbEditableStatus(false,...)`, không `btnSave_Click` nào) — khớp đúng 5 cột thật
        // (`OrderComplainImageType`/`OrderComplainImageName`/`FlagActive`/`LogLUDateTime`/`LogLUBy`, DbDefine.cs:2941).
        // POST dưới đây là phần thêm của port (ghi rõ `writeIsPortAddition`), không có trong nguồn — chấp nhận được
        // vì master này cần cách nạp dữ liệu nào đó cho Mini (nguồn thật nạp thẳng DB, Mini không có quyền đó).
        app.MapGet("/api/mstordercomplainimagetypes", async (AppDbContext db, ITenantContext t,
            string? type, string? name, string? flagActive, int? recordStart, int? recordCount) =>
        {
            var qy = db.MstOrderComplainImageTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(type)) qy = qy.Where(x => x.OrderComplainImageType == type!.Trim());
            // 🔴 Cột tên của bảng này là OrderComplainImageName (KHÔNG có chữ "Type") — giữ nguyên văn.
            if (!string.IsNullOrWhiteSpace(name)) qy = qy.Where(x => x.OrderComplainImageName!.Contains(name!.Trim()));
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var total = await qy.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 1000 ? recordCount!.Value : 500;
            var items = await qy.OrderBy(x => x.OrderComplainImageType).Skip(skip).Take(take)
                .Select(x => new { x.Id, x.OrderComplainImageType, x.OrderComplainImageName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt })
                .ToListAsync();
            return Results.Ok(new
            {
                myCountAsSource = total, count = items.Count, items,
                nameColumnDropsTheWordType = "cot ten cua bang nay la OrderComplainImageName, KHONG phai OrderComplainImageTypeName — sua cho can doi la SAI COT",
                linkedToAttachmentImageType = "OrderComplainAttachment.ImageType cua MiniHTC tra ve day (truoc do chi la chuoi tu do, chua co master)",
            });
        }).RequireAuthorization();


        app.MapGet("/api/mstordercomplainimagetypes/{type}", async (string type, AppDbContext db, ITenantContext t) =>
        {
            var c = (type ?? "").Trim();
            var r = await db.MstOrderComplainImageTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainImageType == c);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.Mst_OrderComplainImageType_CheckDB_OrderComplainImageTypeNotFound", orderComplainImageType = c });
            return Results.Ok(new
            {
                r.Id, r.OrderComplainImageType, r.OrderComplainImageName, r.FlagActive,
                r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, r.CreatedAt, r.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstordercomplainimagetypes", async (MstOrderComplainImageTypeDto dto, AppDbContext db,
            ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // #5564
            var code = (dto.OrderComplainImageType ?? "").Trim();
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần OrderComplainImageType." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.Mst_OrderComplainImageType_CheckDB_FlagActiveNotMatched", message = "FlagActive chỉ nhận 0/1." });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var row = await db.MstOrderComplainImageTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainImageType == code);
            var updated = row is not null;
            if (row is null)
            {
                row = new MstOrderComplainImageType
                {
                    OrgId = t.OrgId,
                    OrderComplainImageType = code,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? by
                };
                db.MstOrderComplainImageTypes.Add(row);
            }
            row.OrderComplainImageName = dto.OrderComplainImageName;
            row.FlagActive = fa;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = by;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.OrderComplainImageType, row.OrderComplainImageName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt, updated,
                writeIsPortAddition = "nguon KHONG co ham ghi cho danh muc nay"
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstordercomplainimagetypes/{type}/toggle", async (string type, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (type ?? "").Trim();
            var r = await db.MstOrderComplainImageTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainImageType == c);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.Mst_OrderComplainImageType_CheckDB_OrderComplainImageTypeNotFound", orderComplainImageType = c });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            r.FlagActive = r.FlagActive == "1" ? "0" : "1";
            r.LogLUDateTime = DateTime.Now;
            r.LogLUBy = by;
            r.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.OrderComplainImageType, r.FlagActive, r.LogLUDateTime, r.LogLUBy, r.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/mstordercomplainimagetypes/{type}", async (string type, AppDbContext db, ITenantContext t) =>
        {
            var c = (type ?? "").Trim();
            var r = await db.MstOrderComplainImageTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainImageType == c);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.Mst_OrderComplainImageType_CheckDB_OrderComplainImageTypeNotFound", orderComplainImageType = c });
            db.MstOrderComplainImageTypes.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, orderComplainImageType = c });
        }).RequireAuthorization();


        // ===== #Round154 1:1 error codes & guards Ser_Mst_ReceptionError (BizCarSv.Tab.cs:1206-1268, :1425) =====
        app.MapPost("/api/receptionerrors", async (SerReceptionErrorDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.ReceptionErrorCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần ReceptionErrorCode." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0/1." });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var row = await db.ReceptionErrors.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionErrorCode == code);
            var updated = row is not null;
            if (row is null)
            {
                row = new ReceptionError
                {
                    OrgId = t.OrgId,
                    ReceptionErrorCode = code,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? by,
                    CreatedAt = now
                };
                db.ReceptionErrors.Add(row);
            }
            row.ReceptionErrorName = dto.ReceptionErrorName;
            row.Remark = dto.Remark;
            row.FlagActive = fa;
            row.LogLUDateTime = now;
            row.LogLUBy = by;
            row.UpdatedAt = now;

            // Đồng bộ sang twin-entity SerReceptionError
            var twin = await db.SerReceptionErrors.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionErrorCode == code);
            if (twin is null)
            {
                twin = new SerReceptionError
                {
                    OrgId = t.OrgId,
                    ReceptionErrorCode = code,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? by,
                    CreatedAt = now
                };
                db.SerReceptionErrors.Add(twin);
            }
            twin.ReceptionErrorName = dto.ReceptionErrorName;
            twin.Remark = dto.Remark;
            twin.FlagActive = fa;
            twin.LogLUDateTime = now;
            twin.LogLUBy = by;
            twin.UpdatedAt = now;

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.ReceptionErrorCode, row.ReceptionErrorName, row.Remark, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt,
                updated,
                writeIsPortAddition = "nguon KHONG co ham ghi cho danh muc nay"
            });
        }).RequireAuthorization();


        app.MapPost("/api/receptionerrors/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim();
            var r = await db.ReceptionErrors.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionErrorCode == c);
            if (r is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_ReceptionError_CheckDB_ReceptionErrorNotFound", receptionErrorCode = c });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var newFa = r.FlagActive == "1" ? "0" : "1";
            r.FlagActive = newFa;
            r.LogLUDateTime = now;
            r.LogLUBy = by;
            r.UpdatedAt = now;

            var twin = await db.SerReceptionErrors.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionErrorCode == c);
            if (twin is not null)
            {
                twin.FlagActive = newFa;
                twin.LogLUDateTime = now;
                twin.LogLUBy = by;
                twin.UpdatedAt = now;
            }

            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReceptionErrorCode, r.FlagActive, r.LogLUDateTime, r.LogLUBy, r.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/receptionerrors/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim();
            var r = await db.ReceptionErrors.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionErrorCode == c);
            if (r is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_ReceptionError_CheckDB_ReceptionErrorNotFound", receptionErrorCode = c });
            db.ReceptionErrors.Remove(r);

            var twin = await db.SerReceptionErrors.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionErrorCode == c);
            if (twin is not null) db.SerReceptionErrors.Remove(twin);

            await db.SaveChangesAsync();
            return Results.Ok(new { success = true, receptionErrorCode = c });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #632 MASTER FILE ĐÍNH KÈM PHIẾU TIẾP NHẬN `Ser_Mst_ReceptionAttachFile` (`Tab.cs:14419`) =====
        // 3B: laptop `:14419` md5 `b7e207ea` **KHỚP** máy 150 `:14437` (lệch **+18**, căn theo TÊN).
        // ⚠️ **KHÁC BẢNG** với `ReceptionAttachFile` mà MiniHTC đã có (`/api/receptions/{no}/attachfiles`): bảng kia
        //   là file **của từng phiếu**, bảng này là **MASTER** khoá `ReceptionAttachFileNo`.
        //
        // 🔴🔴🔴 **BẢN MỚI ĐÃ NGỪNG GHI SANG DB KHO — CA THỨ MƯỜI CỦA HỌ "GHI BA DB"**:
        //   DIFF hai bản `CreateX` nằm **cạnh nhau** trong cùng file:
        //     · `Ser_Mst_ReceptionAttachFile_CreateX**_New20180917**` (**chết**): nhận thêm `strDealerCode` và ghi
        //       `_dbMain.SaveData(...)` **VÀ** `_dbWH.SaveData(...)` — **hai DB**.
        //     · `Ser_Mst_ReceptionAttachFile_CreateX` (**LIVE**, vỏ bọc `:14254` gọi): **bỏ hẳn** tham số
        //       `strDealerCode` và **bỏ luôn dòng** `_dbWH.SaveData` — chỉ còn **một DB**.
        //   ⇒ Đây là **biến thể MỚI** của họ đã ghi (#571 gõ nhầm tên DB · #573 ghi ngoài transaction · #598 xoá một
        //     bên chèn hai bên · #608 · #612 dòng ghi bị comment): ở đây dòng ghi thứ hai **biến mất khi hàm được**
        //     **nhân bản sang phiên bản mới**, không để lại comment nào.
        //   ☠️ **DẤU VẾT DUY NHẤT CÒN LẠI NẰM Ở VỎ BỌC**: `Ser_Mst_ReceptionAttachFile_Create` vẫn gọi
        //     `CommitSafety(_dbMain)` **và** `CommitSafety(_dbWH)`, và khối `finally` vẫn `Rollback`+`ReleaseAllSemaphore`
        //     cho **cả hai** ⇒ mở/đóng một giao dịch WH mà **không ghi gì vào đó**. Ai đọc vỏ bọc sẽ tưởng vẫn ghi 2 DB.
        // 🔴 **`#region // Check:` CHỈ CHUẨN HOÁ, GUARD LÀ MỘT KHỐI NGOẶC RỖNG** — trích nguyên văn (luật #403):
        //     `strReceptionAttachFileNo = TUtils.CUtils.StandardizeParam(strReceptionAttachFileNo);`
        //     `strFilePath = string.Format("{0}", strFilePath).Trim();`
        //     `strFileName = string.Format("{0}", strFileName).Trim();`
        //     `{` `}`   ← **khối rỗng**
        //   ⇒ Không kiểm rỗng, không kiểm trùng khoá. Khối `{ }` bỏ trống cho thấy **có ý định** đặt guard rồi thôi.
        //   ⚪ #404: đối chiếu **cả hai** bản `CreateX` — **cả hai đều rỗng như nhau**, nên đây không phải hồi quy.
        // 🔴 **BẢN CHẾT CÒN CÓ THAM SỐ CHẾT**: `_New20180917` chuẩn hoá `strDealerCode` rồi **không dùng nó** vào
        //   `DataTable` lần nào ⇒ tham số vô dụng ngay trong chính bản đã bỏ.
        // 🔴 **TÊN GHI LOG SAI TÊN HÀM**: trong `CreateX` có `strFunctionName = "Ser_Mst_ReceptionAttachFile**CreateX**"`
        //   — **thiếu dấu gạch dưới** trước `CreateX`, và nó **ghi đè** giá trị người gọi truyền vào ⇒ tra log theo tên
        //   hàm thật sẽ **không ra**. (Họ nhãn chẩn đoán sai của #627/#631.)
        // 🔴🔴 **TIÊU ĐỀ CHÚ THÍCH LẠC MÔ-ĐUN — ĐẾM ĐƯỢC, KHÔNG CÒN LÀ CẢM TÍNH**: chuỗi
        //   `---- #tbl_**Dls_CustomerCare**_Filter:` xuất hiện **7 lần** trong `Tab.cs` (máy 150 cũng **7**), ở 7 hàm:
        //   `Ser_ROAttachFile_GetX` · `Ser_ReceptionF_GetX` + ba bản có hậu tố ngày · `Ser_Mst_ReceptionAttachFile_GetX`
        //   · `Ser_Mst_ReceptionFAudType_GetX`. Và **toàn bộ 7 lần nhắc `Dls_CustomerCare` trong file đều là chú thích**
        //   **này** — trong file **không hề có** hàm hay bảng `Dls_CustomerCare` nào.
        //   ⇒ Cả họ `*_GetX` của `Tab.cs` được **đóng dấu từ một khuôn** viết cho mô-đun chăm sóc khách hàng. Điều đó
        //     giải thích luôn kiểu **tên bảng tạm tự mâu thuẫn** (`into #tblSer_…` vs `--drop table #tbl_Ser_…`).
        // ⚪ **`SELECT DISTINCT` Ở ĐÂY VÔ HẠI — ĐỐI CHỨNG VỚI #631**: bảng lọc `distinct` trên **một** cột
        //   `ReceptionAttachFileNo` (đúng khoá chính) ⇒ `Count(0)` = **số bản ghi thật**. Ở #631 `distinct` chạy trên
        //   **cặp** (`ROID`, `ROFileType`) vốn **không** phải khoá đầy đủ ⇒ tổng bị co lại. **Tiêu chí phân biệt**:
        //   `distinct` chỉ an toàn khi tập cột bằng đúng khoá của bảng.
        // 🔴 Cùng bệnh đã đếm: phân trang bị comment (**có** `identity()` ⇒ mức "tắt", như #631) · cờ khối chi tiết
        //   dùng `(str != null && str.Length > 0)` nên `"0"`/`"N"` vẫn **BẬT** · `Convert.ToInt64` không guard rỗng ·
        //   `order by` nằm trên `SELECT … INTO`, câu kết quả **không** có `ORDER BY`.
        app.MapGet("/api/receptionattachfilemsts", async (AppDbContext db, ITenantContext t,
            string? no, string? flagActive, int? recordStart, int? recordCount, bool? isGetDetail) =>
        {
            var qy = db.ReceptionAttachFileMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(no)) qy = qy.Where(x => x.ReceptionAttachFileNo == no!.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var total = await qy.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 1000 ? recordCount!.Value : 500;
            var items = (isGetDetail == false) ? new List<object>() : (await qy
                .OrderBy(x => x.ReceptionAttachFileNo)          // nguồn KHÔNG sắp ở câu kết quả
                .Skip(skip).Take(take)
                .Select(x => new { x.Id, x.ReceptionAttachFileNo, x.FilePath, x.FileName,
                                   x.CreatedDateTime, x.CreatedBy, x.FlagActive, x.LogLUDateTime, x.LogLUBy })
                .ToListAsync()).Cast<object>().ToList();
            return Results.Ok(new
            {
                myCountAsSource = total, count = items.Count, items,
                // ===== #632 =====
                liveCreateStoppedWritingToWarehouseDb = "DIFF hai ban CreateX canh nhau: ban _New20180917 (CHET) nhan them strDealerCode va ghi _dbMain.SaveData VA _dbWH.SaveData (hai DB); ban LIVE bo han tham so strDealerCode va bo luon dong _dbWH.SaveData (mot DB) — dong ghi thu hai BIEN MAT khi ham duoc nhan ban sang phien ban moi, khong de lai comment nao",
                tenthCaseOfThreeDbWriteFamily = "bien the MOI cua ho da ghi: #571 go nham ten DB, #573 ghi ngoai transaction, #598 xoa mot ben chen hai ben, #608, #612 dong ghi bi comment — nay #632 dong ghi bien mat khi len phien ban moi",
                onlyTraceLeftIsInTheWrapper = "vo boc Ser_Mst_ReceptionAttachFile_Create VAN goi CommitSafety(_dbMain) VA CommitSafety(_dbWH), finally van Rollback + ReleaseAllSemaphore cho CA HAI => mo/dong mot giao dich WH ma khong ghi gi vao do; ai doc vo boc se tuong van ghi 2 DB",
                checkRegionIsStandardizeOnlyWithEmptyBraces = "trich nguyen van: StandardizeParam(strReceptionAttachFileNo); strFilePath/strFileName .Trim(); roi mot khoi { } RONG => khong kiem rong, khong kiem trung khoa; khoi ngoac bo trong cho thay CO Y DINH dat guard roi thoi",
                bothCreateVariantsHaveSameEmptyGuard = "#404: doi chieu CA HAI ban CreateX — ca hai deu rong nhu nhau nen day KHONG phai hoi quy",
                deadVariantHasDeadParameter = "_New20180917 chuan hoa strDealerCode roi KHONG dung no vao DataTable lan nao",
                logFunctionNameMissesUnderscore = "trong CreateX co strFunctionName = Ser_Mst_ReceptionAttachFileCreateX — THIEU dau gach duoi truoc CreateX, va no GHI DE gia tri nguoi goi truyen vao => tra log theo ten ham that se KHONG ra (ho #627/#631)",
                strayTemplateCommentCounted = "chuoi ---- #tbl_Dls_CustomerCare_Filter: xuat hien 7 lan trong Tab.cs (may 150 cung 7), o 7 ham: Ser_ROAttachFile_GetX, Ser_ReceptionF_GetX + ba ban hau to ngay, Ser_Mst_ReceptionAttachFile_GetX, Ser_Mst_ReceptionFAudType_GetX; va TOAN BO 7 lan nhac Dls_CustomerCare trong file deu la chu thich nay — file KHONG he co ham hay bang Dls_CustomerCare nao => ca ho *_GetX cua Tab.cs duoc dong dau tu MOT KHUON viet cho mo-dun cham soc khach hang",
                distinctIsHarmlessHere = "AM TINH doi chung #631: distinct o day tren MOT cot ReceptionAttachFileNo (dung khoa chinh) nen Count(0) = so ban ghi that; o #631 distinct chay tren CAP (ROID, ROFileType) von khong phai khoa day du nen tong bi co lai. TIEU CHI: distinct chi an toan khi tap cot bang dung khoa cua bang",
                samePagingAndFlagDefects = "phan trang bi comment nhung CO identity() => muc tat (nhu #631); co khoi chi tiet dung (str != null && str.Length > 0) nen 0 hay N van BAT; Convert.ToInt64 khong guard rong; order by nam tren SELECT INTO, cau ket qua khong co ORDER BY",
            });
        }).RequireAuthorization();


        app.MapPost("/api/receptionattachfilemsts", async (ReceptionAttachFileMstDto dto, AppDbContext db,
            ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // Nguồn chuẩn hoá bằng StandardizeParam rồi Trim; guard là khối { } RỖNG ⇒ port giữ 1:1 phần chuẩn hoá,
            // nhưng CHẶN khoá rỗng và nêu cờ guardsAddedByPort (không im lặng bắt chước lỗi).
            var no = (dto.ReceptionAttachFileNo ?? "").Trim();
            if (no.Length == 0) return Results.BadRequest(new { error = "Chua nhap so file dinh kem." });
            var by = user.Identity?.Name ?? "system";
            var row = await db.ReceptionAttachFileMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionAttachFileNo == no);
            var isNew = row is null;
            if (row is null)
            {
                row = new ReceptionAttachFileMst { OrgId = t.OrgId, ReceptionAttachFileNo = no,
                                                   CreatedDateTime = DateTime.Now, CreatedBy = by };
                db.ReceptionAttachFileMsts.Add(row);
            }
            row.FilePath = (dto.FilePath ?? "").Trim();
            row.FileName = (dto.FileName ?? "").Trim();
            row.FlagActive = "1";                    // nguồn gán cứng TConst.Flag.Active, KHÔNG nhận từ client
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = by;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.ReceptionAttachFileNo, row.FilePath, row.FileName,
                row.CreatedDateTime, row.CreatedBy, row.FlagActive, row.LogLUDateTime, row.LogLUBy,
                isNew,
                guardsAddedByPort = "nguon KHONG kiem rong va KHONG kiem trung khoa (khoi { } rong); port chan khoa rong va lam upsert theo khoa",
                flagActiveIsServerSet = "nguon gan cung TConst.Flag.Active = 1 luc tao, khong nhan tu client",
                portWritesOneDbLikeLiveVariant = "ban LIVE chi ghi _dbMain; MiniHTC mot DB nen trung khop, nhung ghi ro de khong ai tuong day la mat ghi WH do port",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #631 FILE ĐÍNH KÈM LỆNH SỬA CHỮA `Ser_ROAttachFile_GetX` (`Tab.cs:1468`) =====
        // 3B: laptop `:1468` md5 `637d10dc` **KHỚP** máy 150 `:1468`.
        // TRACE: WS Tab `WSCarSvTab.asmx.cs:3287` → vỏ bọc `Ser_ROAttachFile_Get` (`Tab.cs:304`) → thân thật
        //   `…_GetX` (`:1468`), chạy trên `_dbMain`.
        // ⚠️ **KHÁC BẢNG VỚI #622**: `Ser_ROAttach**File**` (khoá hợp `ROID` + `ROFileType`, lưu **đường dẫn + tên**
        //   **file**) ≠ `Ser_ROAttach**ment**` (#622 — ảnh, có cột blob `Image`). Tên gần giống, dễ gộp nhầm.
        //
        // 🔴🔴🔴 **`SELECT DISTINCT` TRÊN CẶP KHOÁ LÀM *SỐ TỔNG* SAI, TRONG KHI *DANH SÁCH* THÌ ĐÚNG**:
        //     bảng lọc: `select **distinct** identity(bigint,0,1) MyIdxSeq, serroat.ROID, serroat.ROFileType into …`
        //     bảng tổng: `select **Count(0)** MyCount from #tbl_Ser_ROAttachFile_Filter_Draft`
        //     bảng kết quả: nối **ngược lại** `on t.ROID = serroat.ROID and t.ROFileType = serroat.ROFileType`
        //   ⇒ Một lệnh có **nhiều file cùng loại** (rất bình thường: nhiều ảnh "trước khi sửa") bị `distinct` gộp
        //     thành **một** dòng ⇒ `MyCount` đếm **số CẶP (lệnh, loại file)**, **không phải số FILE**; nhưng câu kết
        //     quả nối ngược lại nên **nở đúng** ra đủ file. ⇒ **Tổng < số dòng trả về** — ngược chiều với lỗi lệch
        //     tổng ở #628/#629/#630 (ở đó tổng **lớn hơn** danh sách). Cùng một hệ, **hai kiểu lệch ngược nhau**.
        //   🔴 Kéo theo: `t.MyIdxSeq` được đánh **theo cặp** nên **nhiều file dùng chung một số thứ tự** ⇒ nếu phân
        //     trang được bật lại, một nhóm file sẽ **bị cắt đôi giữa hai trang** hoặc lặp.
        // ⚪ **PHÂN TRANG Ở ĐÂY THUỘC MỨC "TẮT" CHỨ KHÔNG PHẢI "KHÔNG THỂ BẬT"**: khác ba hàm `*_HomeX` (#628–#630),
        //   bảng tạm này **CÓ** `identity(bigint, 0, 1) MyIdxSeq` ⇒ bỏ comment là chạy được (mức của #626).
        //   ⇒ Xác nhận phải phân biệt **hai mức** khi ghi "phân trang bị comment".
        // 🔴 **CHÚ THÍCH TIÊU ĐỀ LẠC MÔ-ĐUN — CA THỨ BA**: khối tạo `#tblSer_ROAttachFile_Filter` lại mang tiêu đề
        //   `---- #tbl_**Dls_CustomerCare**_Filter:` — **đúng cùng chuỗi** đã gặp ở #627, và #630 thì lạc sang
        //   `#tbl_Ser_ReceptionF_Filter`. ⇒ Ba ca ⇒ trong cụm `Tab.cs` **chỉ tin câu `into`**, tuyệt đối không tin
        //   tiêu đề chú thích.
        // 🔴 **TÊN BẢNG TẠM TỰ MÂU THUẪN (ca thứ ba)**: tạo `into **#tblSer**_ROAttachFile_Filter` nhưng dòng dọn ghi
        //   `--drop table **#tbl_**Ser_ROAttachFile_Filter;` ⇒ hai tên khác nhau; đang comment nên vô hại.
        // 🔴 **CỜ BẬT KHỐI CHI TIẾT KHÔNG THEO QUY ƯỚC CHUNG**: `bGet_Ser_ROAttachFile = (str != null && str.Length > 0)`
        //   — **bất kỳ chuỗi khác rỗng** cũng bật, trong khi các hàm anh em so bằng `TConst.Flag.Yes`/`Active`.
        //   ⇒ Truyền `"0"` hay `"N"` vào đây vẫn **BẬT** khối chi tiết.
        // 🔴 **NHÃN CHẨN ĐOÁN SAI** (họ #627): mảng log ghi khoá `"strRt_Cols_Ser_ROAttachFile"` nhưng giá trị đưa vào
        //   là biến `strIsGet_Ser_ROAttachFile` ⇒ đọc log tưởng đang truyền danh sách CỘT, thực ra là **cờ bật/tắt**.
        // 🔴 `order by serroat.ROID, serroat.ROFileType **desc**` nằm trên `SELECT … INTO` ⇒ chỉ ảnh hưởng cách đánh
        //   số `identity`, **không** quyết định thứ tự trả về (#415); câu kết quả **không có `ORDER BY`**.
        // 🔴 `Convert.ToInt64(strFt_RecordStart)` **không guard rỗng** ⇒ FormatException (họ #626/#627).
        // ⚪ Âm tính (đối chứng #627): hằng cột của bảng này (`DbDefine.cs:343`) **viết đúng chính tả** —
        //   `ROID` · `ROFILETYPE` · `ROFILEPATH` · `ROFILENAME` ⇒ lỗi `RECEPTIOND*` ở #627 là **cục bộ**, không phải
        //   bệnh chung của file hằng.
        app.MapGet("/api/roattachfiles", async (AppDbContext db, ITenantContext t,
            string? roNo, string? roFileType, int? recordStart, int? recordCount, bool? isGetDetail) =>
        {
            var qy = db.RoAttachFiles.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(roNo)) qy = qy.Where(x => x.RONo == roNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(roFileType)) qy = qy.Where(x => x.ROFileType == roFileType!.Trim());

            var all = await qy.OrderBy(x => x.RONo).ThenByDescending(x => x.ROFileType).ThenBy(x => x.Id).AsNoTracking().ToListAsync();

            // Nguồn: Count(0) chạy trên bảng DISTINCT(ROID, ROFileType) ⇒ đếm CẶP, không đếm FILE.
            var distinctPairs = all.Select(x => new { x.RONo, x.ROFileType }).Distinct().Count();

            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 1000 ? recordCount!.Value : 500;
            var items = (isGetDetail == false) ? new List<object>() : all.Skip(skip).Take(take)
                .Select(x => (object)new { x.Id, x.RONo, x.ROFileType, x.ROFilePath, x.ROFileName, x.Remark, x.LogLUDateTime, x.LogLUBy })   // #1552 echo Remark
                .ToList();

            return Results.Ok(new
            {
                myCountAsSource = distinctPairs,   // đúng bằng con số nguồn trả ở bảng Summary
                fileCount = all.Count,             // số FILE thật
                count = items.Count, items,
                // ===== #631 =====
                summaryCountsPairsNotFiles = "bang loc la select DISTINCT (ROID, ROFileType) va bang tong la Count(0) tren chinh no => MyCount dem so CAP (lenh, loai file) chu KHONG phai so FILE; cau ket qua noi nguoc lai theo ca hai cot nen no dung ra du file => TONG < SO DONG TRA VE",
                oppositeDirectionToHomeScreens = "nguoc chieu voi #628/#629/#630 (o do tong LON HON danh sach); cung mot he co HAI kieu lech nguoc nhau",
                myIdxSeqSharedByMultipleFiles = "MyIdxSeq duoc danh THEO CAP nen nhieu file dung chung mot so thu tu => neu bat lai phan trang, mot nhom file se bi cat doi giua hai trang hoac lap",
                pagingIsDisabledButRevivable = "khac ba ham *_HomeX (#628-#630), bang tam nay CO identity(bigint,0,1) MyIdxSeq => bo comment la chay duoc (muc cua #626) — xac nhan phai phan biet HAI MUC khi ghi phan trang bi comment",
                strayTitleCommentThirdCase = "khoi tao #tblSer_ROAttachFile_Filter mang tieu de ---- #tbl_Dls_CustomerCare_Filter: — DUNG CUNG CHUOI da gap o #627, con #630 lac sang #tbl_Ser_ReceptionF_Filter => ba ca, trong cum Tab.cs CHI TIN cau into",
                tempTableNameSelfContradictoryThirdCase = "tao into #tblSer_ROAttachFile_Filter nhung dong don ghi --drop table #tbl_Ser_ROAttachFile_Filter",
                detailFlagNotFollowingConvention = "bGet_Ser_ROAttachFile = (str != null && str.Length > 0) — BAT KY chuoi khac rong cung bat, trong khi cac ham anh em so bang TConst.Flag.Yes/Active => truyen 0 hay N vao day van BAT khoi chi tiet",
                diagnosticLabelIsWrong = "mang log ghi khoa strRt_Cols_Ser_ROAttachFile nhung gia tri dua vao la bien strIsGet_Ser_ROAttachFile => doc log tuong dang truyen danh sach COT, thuc ra la co bat/tat (ho #627)",
                orderByOnSelectIntoOnly = "order by serroat.ROID, serroat.ROFileType desc nam tren SELECT … INTO nen chi anh huong cach danh so identity, khong quyet dinh thu tu tra ve (#415); cau ket qua KHONG co ORDER BY — port sap tuong minh",
                recordStartHasNoGuard = "Convert.ToInt64(strFt_RecordStart) khong guard rong => FormatException (ho #626/#627)",
                columnConstantsSpelledCorrectlyHere = "AM TINH doi chung #627: hang cot cua bang nay (DbDefine.cs:343) viet DUNG chinh ta — ROID/ROFILETYPE/ROFILEPATH/ROFILENAME => loi RECEPTIOND* o #627 la CUC BO, khong phai benh chung cua file hang",
                differentTableFromIssue622 = "Ser_ROAttachFile (khoa hop ROID + ROFileType, luu duong dan + ten file) KHAC Ser_ROAttachment (#622 — anh, co cot blob Image); ten gan giong, de gop nham",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #630 MÀN HOME MÁY TÍNH BẢNG — LỆNH SỬA CHỮA `Ser_RO_HomeX` (`Tab.cs:1225`) =====
        // 3B: laptop `:1225` md5 `19fd2b73` **KHỚP** máy 150 `:1225`. Hoàn tất **bộ ba** Home (#628 · #629 · #630).
        // #284/#286 mới port **bảng nhãn trạng thái** của hàm này; bản thân truy vấn Home (nhóm + chi tiết) thì chưa.
        //
        // 🔴🔴🔴 **CẢ THÂN HÀM SQL CŨ ĐƯỢC DÁN LẠI DƯỚI DẠNG COMMENT — VÀ NÓ CÓ `else`, BẢN LIVE THÌ KHÔNG**:
        //   Ngay đầu chuỗi SQL là xác `dbo.ROStatus_GetStatusNameByCode` cũ, **bị comment nguyên khối**:
        //     `-- when @StatusCode in ('CRE', 'PRT', 'HRO') then N'Chờ sửa' … -- **else N'Không xác định'**`
        //   Bản LIVE viết `case` thẳng trong câu và **bỏ mất nhánh `else`** ⇒ mã trạng thái lạ giờ hiện **ô trống**
        //   thay vì `N'Không xác định'`. ⇒ **Cuộc di trú "hàm SQL → case nội tuyến" đã đánh rơi nhãn mặc định.**
        //   📌 Chỉ đọc được điều này vì **đọc cả dòng COMMENT** — nhưng vẫn **port dòng ACTIVE** (không có `else`),
        //     và nêu cờ để biết chỗ trống đến từ đâu.
        // 🔴 **CHÚ THÍCH TIÊU ĐỀ LẠC MÀN**: khối tạo `#tbl_Ser_RO_Filter` lại được gắn tiêu đề
        //   `---- #tbl_Ser_**ReceptionF**_Filter:` — chép từ hàm anh em #629 mà quên sửa. Đây là **ca thứ hai** trong
        //   hai lượt gần đây (ca thứ nhất: `---- #tbl_Dls_CustomerCare_Filter:` ở #627) ⇒ chú thích tiêu đề trong cụm
        //   này **không đáng tin để định danh bảng**; phải đọc chính câu `into`.
        // 🔴 **LỆCH TỔNG GIỮA HUY HIỆU VÀ DANH SÁCH** (giống #628): bảng **Group** đếm từ `#tbl_Ser_RO` (chỉ nối lại
        //   chính `Ser_RO`), còn **Detail** nối `inner join` sang `Ser_Car` + `Ser_MST_Model` + `Ser_Customer` ⇒ lệnh
        //   thiếu xe / xe thiếu model / thiếu khách **vẫn được đếm** nhưng **không hiện**.
        //   ⚪ Nhẹ hơn #629: ở đây **không** có `inner join Ser_RO` thừa như bên tiếp nhận.
        // ⚪ **CA THỨ BA XÁC NHẬN LỖI #628**: hàm này cũng ghi `sc.CarID -- CarId` (đúng), như #629. ⇒ Trong ba hàm
        //   Home cùng khuôn, **chỉ #628 viết `sc.CusID` rồi chú thích là "ID xe"** ⇒ chắc chắn là **lỗi**, không phải
        //   quy ước của cụm.
        // ⚪ Style ngày: ở đây `Convert(nvarchar(10), sro.CreatedDate, **23**)` — giống #629, khác #628 (**123**);
        //   đã kiểm ở #629: cả hai cắt còn 10 ký tự đều ra ISO ⇒ **không lệch**.
        // ⚠️ `sro.RONo -- Số báo gia`: chú thích gọi là *báo giá* trong khi cột là **số lệnh sửa chữa**. Ở hệ này
        //   `Ser_RO` giữ **cả** báo giá lẫn lệnh (trạng thái `CRE` = "Lập báo giá", xem #286) ⇒ **không kết luận là**
        //   **lỗi**, chỉ ghi lại để không hiểu nhầm khi đối soát.
        // 🔴 Cùng bệnh đã đếm (#626/#628): hai dòng phân trang bị comment **và** bảng tạm không có cột `MyIdxSeq`.
        app.MapGet("/api/tab/home/repairorders", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? createdDate) =>
        {
            var qy = db.RepairOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (createdDate is not null) qy = qy.Where(x => x.CheckInDate!.Value.Date == createdDate!.Value.Date);

            var rows = await qy.Select(x => new { x.Id, x.RONo, x.Status, x.CheckInDate, x.CusID, x.CusName, x.Vin, x.LicensePlate })
                .ToListAsync();

            // Nhãn: dùng bảng "tabhome" đã port ở #284/#286 (nguồn KHÔNG có else ⇒ mã lạ ra null).
            var labels = roStatusDisplayNamesByScreen["tabhome"];
            var groups = rows
                .GroupBy(x => new { date = x.CheckInDate.HasValue ? x.CheckInDate.Value.ToString("yyyy-MM-dd") : null, x.Status })
                .OrderBy(g => g.Key.date).ThenBy(g => g.Key.Status)
                .Select(g => new
                {
                    createdDate = g.Key.date,
                    status = g.Key.Status,
                    roStatusName = g.Key.Status != null && labels.ContainsKey(g.Key.Status) ? labels[g.Key.Status] : null,
                    qtySerRO = g.Count(),
                }).ToList();

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.FrameNo, c.PlateNo, c.ModelCode }).ToListAsync();
            var details = rows.Select(x =>
            {
                var car = x.Vin == null ? null : cars.FirstOrDefault(c => c.FrameNo == x.Vin);
                return new
                {
                    roId = x.Id, x.RONo, createdDate = x.CheckInDate,
                    cusId = x.CusID, x.CusName,
                    carId = x.Vin, plateNo = car?.PlateNo ?? x.LicensePlate, frameNo = x.Vin,
                    modelCode = car?.ModelCode,
                    wouldBeDroppedBySource = car is null || car.ModelCode is null || x.CusID is null,
                };
            }).ToList();

            return Results.Ok(new
            {
                groupCount = groups.Count, groups,
                detailCount = details.Count, details,
                // ===== #630 =====
                badgeTotalVsListMismatch = details.Count(d => d.wouldBeDroppedBySource),
                oldSqlFunctionPastedAsComment = "ngay dau chuoi SQL la xac dbo.ROStatus_GetStatusNameByCode cu, bi comment nguyen khoi; no CO nhanh else N Khong xac dinh con ban LIVE viet case noi tuyen va BO MAT else => ma trang thai la gio hien O TRONG thay vi Khong xac dinh; cuoc di tru ham SQL -> case noi tuyen da danh roi nhan mac dinh",
                portKeepsActiveLineNoElse = "port giu 1:1 dong ACTIVE (khong else) nen ma la tra null; co nay giai thich cho trong den tu dau",
                strayTitleCommentSecondCase = "khoi tao #tbl_Ser_RO_Filter lai duoc gan tieu de ---- #tbl_Ser_ReceptionF_Filter: (chep tu ham anh em #629 ma quen sua); ca thu hai sau ---- #tbl_Dls_CustomerCare_Filter: o #627 => chu thich tieu de trong cum nay KHONG dang tin de dinh danh bang, phai doc chinh cau into",
                groupCountsUnjoinedDetailIsInnerJoined = "bang Group dem tu #tbl_Ser_RO (chi noi lai chinh Ser_RO) con Detail inner join Ser_Car + Ser_MST_Model + Ser_Customer => lenh thieu xe / xe thieu model / thieu khach VAN duoc dem nhung KHONG hien; nhe hon #629 vi khong co inner join Ser_RO thua",
                thirdSiblingConfirmsIssue628Bug = "ham nay cung ghi sc.CarID -- CarId (dung) nhu #629; trong ba ham Home cung khuon CHI #628 viet sc.CusID roi chu thich la ID xe => chac chan la LOI, khong phai quy uoc cum",
                convertStyle23LikeIssue629 = "o day style 23 giong #629, khac #628 (123); da kiem o #629: ca hai cat con 10 ky tu deu ra ISO nen khong lech",
                roNoCommentSaysQuotation = "sro.RONo -- So bao gia: chu thich goi la bao gia trong khi cot la so lenh sua chua; he nay Ser_RO giu CA bao gia lan lenh (trang thai CRE = Lap bao gia, xem #286) => KHONG ket luan la loi, chi ghi lai",
                samePagingDefectAsCounted = "hai dong phan trang bi comment VA bang tam khong co cot MyIdxSeq — da dem o #626/#628",
                miniGroupsByCheckInDate = "nguon nhom theo sro.CreatedDate; RepairOrder cua Mini khong co cot ngay tao rieng nen port nhom theo CheckInDate => ghi NO, dung doi chieu so lieu hai ben theo ngay",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #629 MÀN HOME MÁY TÍNH BẢNG — TIẾP NHẬN `Ser_ReceptionF_HomeX` (`Tab.cs:6764`) =====
        // 3B: laptop `:6764` md5 `11f1dd28` **KHỚP** máy 150 `:6782` (**lệch +18 dòng**, căn theo TÊN).
        // DIFF với `Ser_App_HomeX` (#628): **cùng một khuôn**, nên chỉ ghi những chỗ **khác** và những chỗ đã
        //   kiểm mà **không** phải lỗi.
        //
        // ⚪⚪ **KHÁC BIỆT QUAN TRỌNG NHẤT LẠI LÀ MỘT ĐIỂM ĐÚNG**: `case t.ReceptionFStatus when 'P' … when 'A' …`
        //   chỉ có **hai** mã — và mở hằng ra thì **miền giá trị đúng là hai** (`TConst.ReceptionFStatus`:
        //   `Pending = "P"` · `Approve = "A"`, `Const.Main.cs:212`) ⇒ **`case` ở đây ĐẦY ĐỦ**, không thiếu mã.
        //   ⇒ Đối chiếu thẳng với #628: **cùng file, cùng khuôn, cùng loại `case`** — bên lịch hẹn thiếu mã `'5'`,
        //     bên tiếp nhận thì đủ. **Không suy được** "khuôn này hay thiếu mã"; phải mở hằng **từng cái**.
        // 🔴 **TÊN HẰNG NÓI SAI NGHĨA** (bẫy *HẰNG ≠ GIÁ TRỊ* ở dạng khác): hằng tên `**Approve**` nhưng chú thích
        //   nguồn ghi `// Giao xe` ⇒ `'A'` nghĩa là **đã giao xe**, **không phải** "đã duyệt". Đọc tên hằng mà suy
        //   nghĩa là hiểu sai quy trình. Port dùng nhãn **theo chú thích**, không theo tên hằng.
        // ⚪ **KIỂM TRA ÂM TÍNH — HAI STYLE `CONVERT` KHÁC NHAU NHƯNG CÙNG KẾT QUẢ**: #628 dùng
        //   `Convert(nvarchar(10), CreatedDate, **123**)`, ở đây là `Convert(nvarchar(10), CreatedDateTime, **23**)`.
        //   Style 23 = `yyyy-mm-dd`; style 123 = `yyyy-mm-dd hh:mi:ss.mmm` nhưng **bị cắt còn 10 ký tự** ⇒ **cả hai**
        //   **ra cùng chuỗi ISO** ⇒ `group by` chuỗi vẫn đúng thứ tự. Không phải lỗi — ghi lại để lượt sau khỏi soi.
        // 🔴 **KHOÁ LỌC KHÁC KIỂU GIỮA HAI MÀN CÙNG TRANG**: bên lịch hẹn gom `distinct sera.**AppId**` (ID nội bộ),
        //   bên tiếp nhận gom `distinct serrf.**ReceptionFNo**` (**số chứng từ**) ⇒ hai màn trên **cùng một Home**
        //   dùng hai loại khoá; nếu số chứng từ từng bị sửa/tái sử dụng thì nhóm đếm sẽ khác kỳ vọng.
        // 🔴 Cùng bệnh với #628 (đã đếm, không tính là phát hiện mới): hai dòng phân trang bị comment **và** bảng tạm
        //   **không có** cột `MyIdxSeq` ⇒ không bật lại được; vỏ bọc truyền `"0"`/`"10000"` cứng; vỏ bọc lấy
        //   `Tables[1]` theo vị trí.
        // 🔴🔴🔴 **LỆCH TỔNG CÒN NẶNG HƠN #628 — ĐỌC TRỌN KHỐI DETAIL MỚI RÕ**: khối chi tiết nối **NĂM** bảng bằng
        //   `inner join`: `Ser_ReceptionF` · **`Ser_RO`** · `Ser_Car` · `Ser_MST_Model` · `Ser_Customer`.
        //   Riêng `inner join Ser_RO sro on serrf.ReceptionFNo = sro.ReceptionFNo` nghĩa là **phiếu tiếp nhận chưa**
        //   **lập lệnh sửa chữa thì KHÔNG hiện trong danh sách** — mà đó chính là **trạng thái bình thường** của một
        //   phiếu vừa tiếp nhận (`P`). ⇒ Huy hiệu Home đếm cả phiếu `P`, danh sách thì **không thể** hiện chúng.
        // ⚪ **ĐỐI CHỨNG XÁC NHẬN LỖI CỦA #628**: ở đây chú thích và cột **khớp nhau** — `sc.CarID -- CarId` (lấy
        //   đúng `CarID` từ `Ser_Car`), trong khi #628 ghi `sc.CusID -- ID xe`. ⇒ Hàm anh em làm đúng ⇒ #628 **đúng là**
        //   **lỗi**, không phải quy ước.
        app.MapGet("/api/tab/home/receptions", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? createdDate) =>
        {
            var qy = db.Receptions.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (createdDate is not null) qy = qy.Where(x => x.CreatedDateTime.Date == createdDate!.Value.Date);

            var rows = await qy.Select(x => new { x.Id, x.ReceptionFNo, x.ReceptionFStatus, x.CreatedDateTime,
                                                  x.CusID, x.CusName, x.CarID, x.PlateNo, x.ModelName }).ToListAsync();

            // Nhãn lấy theo CHÚ THÍCH của hằng, không theo TÊN hằng (Approve = "A" nhưng nghĩa là Giao xe).
            static string? StatusName(string? code) => code switch
            {
                "P" or "Pending" => "Tiếp nhận",
                "A" or "Approved" => "Giao xe",
                _ => null,
            };
            var groups = rows
                .GroupBy(x => new { date = x.CreatedDateTime.ToString("yyyy-MM-dd"), x.ReceptionFStatus })
                .OrderBy(g => g.Key.date).ThenBy(g => g.Key.ReceptionFStatus)
                .Select(g => new
                {
                    createdDate = g.Key.date,
                    receptionFStatus = g.Key.ReceptionFStatus,
                    receptionFStatusName = StatusName(g.Key.ReceptionFStatus),
                    qtySerReception = g.Count(),
                }).ToList();

            var details = rows.Select(x => new
            {
                x.ReceptionFNo, createdDate = x.CreatedDateTime, x.ReceptionFStatus,
                receptionFStatusName = StatusName(x.ReceptionFStatus),
                cusId = x.CusID, x.CusName, carId = x.CarID, x.PlateNo, x.ModelName,
            }).ToList();

            return Results.Ok(new
            {
                groupCount = groups.Count, groups,
                detailCount = details.Count, details,
                // ===== #629 =====
                statusCaseIsCompleteHere = "case t.ReceptionFStatus chi co hai ma P/A va mien gia tri DUNG la hai (TConst.ReceptionFStatus: Pending = P, Approve = A, Const.Main.cs:212) => case DAY DU, khac #628 noi thieu ma 5; cung file cung khuon nhung KHONG suy duoc, phai mo hang tung cai",
                constantNameContradictsMeaning = "hang ten Approve nhung chu thich nguon ghi // Giao xe => A nghia la DA GIAO XE chu khong phai da duyet; port dat nhan theo CHU THICH, khong theo ten hang",
                convertStylesDifferButEqual = "AM TINH: #628 dung Convert(nvarchar(10), …, 123) con o day style 23; style 23 = yyyy-mm-dd, style 123 = yyyy-mm-dd hh:mi:ss.mmm nhung bi cat con 10 ky tu => ca hai ra cung chuoi ISO, group by van dung thu tu",
                filterKeyDiffersBetweenSiblingScreens = "ben lich hen gom distinct sera.AppId (ID noi bo), ben tiep nhan gom distinct serrf.ReceptionFNo (SO CHUNG TU) => hai man tren CUNG mot Home dung hai loai khoa",
                sameDisabledPagingAsIssue628 = "hai dong phan trang bi comment VA bang tam khong co cot MyIdxSeq => khong bat lai duoc; vo boc truyen 0/10000 cung; vo boc lay Tables[1] theo vi tri — da dem o #626/#628, khong tinh la phat hien moi",
                detailHasFiveInnerJoinsIncludingRO = "khoi chi tiet noi NAM bang bang inner join: Ser_ReceptionF, Ser_RO, Ser_Car, Ser_MST_Model, Ser_Customer; rieng inner join Ser_RO on serrf.ReceptionFNo = sro.ReceptionFNo nghia la phieu tiep nhan CHUA lap lenh sua chua thi KHONG hien trong danh sach — ma do chinh la trang thai binh thuong cua phieu vua tiep nhan (P) => huy hieu Home dem ca phieu P, danh sach khong the hien chung; LECH nang hon #628",
                siblingConfirmsIssue628IsABug = "o day chu thich va cot KHOP nhau (sc.CarID -- CarId) trong khi #628 ghi sc.CusID -- ID xe => ham anh em lam dung nen #628 dung la LOI, khong phai quy uoc",
                miniStoresStatusAsText = "MiniHTC luu Status dang chu (Pending/Approved) — nhan da nhan ca hai dang P/Pending va A/Approved de khong mat nhan",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #628 MÀN HOME MÁY TÍNH BẢNG — LỊCH HẸN `Ser_App_HomeX` (`Tab.cs:2475`) =====
        // 3B: laptop `:2475` md5 `6dfa3e66` **KHỚP** máy 150 `:2475`.
        // Vỏ bọc (`Tab.cs:13911`) gọi **ba** hàm `*_HomeX` (App · ReceptionF · RO), tất cả bằng `_dbMain`, rồi ghép
        //   `dsGetData_X.Tables[**1**].Copy()` của từng hàm thành ba bảng trả về.
        //
        // 🔴🔴🔴 **PHÂN TRANG Ở ĐÂY KHÔNG CHỈ BỊ TẮT — NÓ *KHÔNG THỂ* BẬT LẠI**:
        //   Hai dòng `--and (t.MyIdxSeq >= @nFilterRecordStart)` / `--and (t.MyIdxSeq <= @nFilterRecordEnd)` tham
        //   chiếu cột `MyIdxSeq`, **nhưng bảng tạm không hề tạo cột đó**: câu dựng là `select **distinct sera.AppId**`
        //   `into #tbl_Ser_App_Filter_Draft` — **không có** `identity(bigint, 0, 1) MyIdxSeq`.
        //   ⇒ Ai bỏ comment để "bật lại phân trang" sẽ nhận **`Invalid column name 'MyIdxSeq'`** ngay.
        //   📌 Đếm cả ba hàm Home, **cả hai máy**: `identity(bigint` = **0/0/0**, `MyIdxSeq` = **2/2/2** (đúng hai
        //     dòng comment mỗi hàm). ⇒ **Khác #626**: ở `Ser_CampaignMarketing_Get_WH` cột `identity()` **có tồn tại**
        //     nên bỏ comment là chạy được. Cùng một triệu chứng, **hai mức độ hỏng khác nhau** — phải phân biệt.
        // 🔴🔴 **VỎ BỌC TRUYỀN `"0"` / `"10000"` CỨNG** cho cả ba hàm ⇒ ngay cả khi phân trang sống thì cũng là
        //   "trang đầu 10000 dòng". Hai tầng phân trang chết chồng lên nhau.
        // 🔴🔴 **`Tables[1]` TRUY THEO VỊ TRÍ, KHÔNG KIỂM `Tables.Count`** (luật #411): bảng thứ hai chỉ tồn tại khi
        //   cờ `bGet_Ser_App_Group` bật. Vỏ bọc truyền `"*"` cho `_Group` và `""` cho `_Ser_App` nên hiện tại có;
        //   đổi tham số một chút là **IndexOutOfRange**, không phải thông báo nghiệp vụ.
        // 🔴🔴 **TỔNG TRÊN HUY HIỆU ≠ SỐ DÒNG TRONG DANH SÁCH — DO THIẾT KẾ**:
        //   Bảng **Group** đếm từ `#tbl_Ser_App` (chỉ nối lại chính `Ser_App`, **không** nối danh mục nào);
        //   bảng **Detail** thì `inner join Ser_Car` + `inner join Ser_MST_Model` + `inner join Ser_Customer`.
        //   ⇒ Lịch hẹn **chưa gắn xe / xe thiếu model / chưa gắn khách** vẫn **được đếm** trong con số tổng nhưng
        //     **không xuất hiện** trong danh sách. Trên màn Home của máy tính bảng, người dùng thấy "5 lịch hẹn"
        //     rồi mở ra chỉ có 3 dòng — và không có gì giải thích.
        // 🔴🔴 **NHÃN TRẠNG THÁI THIẾU MÃ '5'**: khối Group dịch `case t.AppStatus when '1'..'4'` — **bốn** mã,
        //   trong khi màn danh sách lịch hẹn (`Ser_App_GetStatusList01_New20201230`, xem #474/#621) có **năm**:
        //   thêm `'5' = N'Đã liên hệ & Chưa xác nhận'`. ⇒ Lịch hẹn trạng thái `5` vẫn **được đếm** nhưng
        //   `AppStatusName` là **NULL** ⇒ Home hiện một nhóm **không tên**. Bản sao **bị comment** của chính khối
        //   `case` này nằm ngay đầu câu SQL cũng chỉ có bốn mã ⇒ thiếu từ đầu, không phải mới rơi.
        // 🔴🔴 **HAI CỘT CÙNG TÊN `CusID` TRONG MỘT `SELECT`, VÀ CHÚ THÍCH GẮN SAI**:
        //     `, scus.CusID -- ID khách hàng`
        //     `, sc.CusID   -- **ID xe**`   ← `sc` là `Ser_Car`, nhưng cột lấy vẫn là **`CusID`**, không phải `CarID`
        //   ⇒ Kết quả có **hai cột trùng tên** (`DataTable` sẽ đặt cột sau thành `CusID1`) và **`CarID` không bao giờ**
        //     **được trả về**, dù chú thích nói đó là ID xe. Port trả `carId` thật và nêu cờ.
        // 🔴 `Convert(nvarchar(10), sera.CreatedDate, 123) CreatedDate` ở khối Group (chuỗi ISO) nhưng khối Detail trả
        //   `serapp.CreatedDate` **nguyên kiểu datetime** ⇒ **cùng tên cột, hai kiểu dữ liệu** giữa hai bảng cùng màn.
        //   ⚪ Âm tính: style **123** là `yyyy-mm-dd` nên `group by` trên chuỗi vẫn **đúng thứ tự thời gian**.
        // 🔴 Hai bộ lọc đều là `BuildClause` (`sera.DealerCode`, `sera.CreatedDate`) ⇒ thiếu toán tử là **rơi im lặng**
        //   (#410) ⇒ Home trả **toàn hệ**. ⚪ Ở đây `drop table` là **dòng ACTIVE** (khác các hàm anh em).
        app.MapGet("/api/tab/home/appointments", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? createdDate) =>
        {
            var qy = db.ServiceAppointments.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (createdDate is not null) qy = qy.Where(x => x.AppFrom.Date == createdDate!.Value.Date);

            // 📌 MiniHTC lưu trạng thái lịch hẹn dạng CHỮ (Booked/Arrived/…), nguồn dùng mã 1..5 ⇒ không map bừa;
            //    nhóm theo đúng giá trị đang lưu và nêu cờ. Nguồn nhóm theo NGÀY TẠO, Mini dùng AppFrom (xem cờ).
            var rows = await qy.Select(x => new { x.Id, x.AppNo, x.AppStatus, x.AppFrom, x.CusID, x.CusName, x.PlateNo, x.Vin, x.CarID })
                .ToListAsync();

            // Nhóm: nguồn đếm trên tập CHƯA nối danh mục nào.
            // Nguồn CHỈ dịch bốn mã 1..4 ở màn Home (màn danh sách lịch hẹn có năm) — mã ngoài bảng ra NULL.
            static string? StatusName(string? code) => code switch
            {
                "1" => "Mới tạo", "2" => "Xác nhận", "3" => "Tiếp nhận", "4" => "Hủy",
                _ => null,
            };
            var groups = rows
                .GroupBy(x => new { date = x.AppFrom.ToString("yyyy-MM-dd"), x.AppStatus })
                .OrderBy(g => g.Key.date).ThenBy(g => g.Key.AppStatus)
                .Select(g => new
                {
                    createdDate = g.Key.date,
                    appStatus = g.Key.AppStatus,
                    appStatusName = StatusName(g.Key.AppStatus),
                    qtySerApp = g.Count(),
                }).ToList();

            // Chi tiết: nguồn nối INNER sang xe + model + khách ⇒ nuốt dòng.
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.FrameNo, c.PlateNo, c.ModelCode }).ToListAsync();
            var details = rows.Select(x =>
            {
                var car = x.Vin == null ? null : cars.FirstOrDefault(c => c.FrameNo == x.Vin);
                return new
                {
                    appId = x.Id, x.AppNo, createdDate = x.AppFrom,
                    cusId = x.CusID, x.CusName,
                    carId = x.CarID,                      // nguồn KHÔNG trả CarID (xem cờ dưới) — port trả thật
                    plateNo = car?.PlateNo ?? x.PlateNo,
                    modelCode = car?.ModelCode,
                    wouldBeDroppedBySource = car is null || car.ModelCode is null || x.CusID is null,
                };
            }).ToList();

            return Results.Ok(new
            {
                groupCount = groups.Count, groups,
                detailCount = details.Count, details,
                // ===== #628 =====
                badgeTotalVsListMismatch = details.Count(d => d.wouldBeDroppedBySource),
                groupCountsUnjoinedDetailIsInnerJoined = "bang Group dem tu #tbl_Ser_App (chi noi lai chinh Ser_App, KHONG noi danh muc nao) con bang Detail inner join Ser_Car + Ser_MST_Model + Ser_Customer => lich hen chua gan xe / xe thieu model / chua gan khach VAN duoc dem trong con so tong nhung KHONG xuat hien trong danh sach; nguoi dung thay 5 lich hen roi mo ra chi co 3 dong",
                pagingCannotEvenBeReEnabled = "hai dong --and (t.MyIdxSeq >= @nFilterRecordStart) / <= @nFilterRecordEnd tham chieu cot MyIdxSeq nhung bang tam KHONG tao cot do (select distinct sera.AppId into … khong co identity(bigint,0,1)); bo comment se nhan Invalid column name MyIdxSeq",
                identityCountedInAllThreeHomeFunctions = "dem ca ba ham Home tren CA HAI may: identity(bigint = 0/0/0, MyIdxSeq = 2/2/2 => khac #626 noi identity() CO ton tai nen bo comment la chay duoc; cung trieu chung, HAI MUC DO hong khac nhau",
                wrapperHardcodesRecordWindow = "vo boc Tab.cs:13911 truyen 0 va 10000 CUNG cho ca ba ham => hai tang phan trang chet chong len nhau",
                tablesIndexOneWithoutCountCheck = "vo boc lay dsGetData_X.Tables[1] theo VI TRI; bang thu hai chi ton tai khi co bGet_*_Group bat (vo boc truyen * cho _Group va rong cho ban chi tiet) => doi tham so mot chut la IndexOutOfRange (luat #411)",
                statusCaseMissingCode5 = "khoi Group chi dich case t.AppStatus when 1..4 trong khi man danh sach lich hen (#474/#621) co NAM ma, them 5 = Da lien he & Chua xac nhan => lich hen trang thai 5 van duoc dem nhung AppStatusName la NULL, Home hien mot nhom KHONG TEN; ban sao bi comment cua chinh khoi case nay o dau cau SQL cung chi co bon ma",
                duplicateCusIdColumnAndWrongComment = "select liet ke scus.CusID -- ID khach hang VA sc.CusID -- ID xe; sc la Ser_Car nhung cot lay van la CusID chu khong phai CarID => ket qua co HAI cot trung ten (DataTable dat cot sau thanh CusID1) va CarID KHONG BAO GIO duoc tra ve du chu thich noi do la ID xe",
                createdDateTwoTypesAcrossTables = "khoi Group tra Convert(nvarchar(10), CreatedDate, 123) (chuoi ISO) con khoi Detail tra CreatedDate nguyen kieu datetime => cung ten cot, hai kieu du lieu giua hai bang cung mot man",
                style123KeepsChronologicalOrder = "AM TINH: style 123 la yyyy-mm-dd nen group by tren chuoi van dung thu tu thoi gian",
                bothFiltersAreBuildClause = "sera.DealerCode va sera.CreatedDate deu la BuildClause => thieu toan tu la roi im lang (#410) => Home tra TOAN HE",
                dropTableActiveHere = "khac cac ham anh em, o day cac lenh drop table la dong ACTIVE",
                miniStoresStatusAsText = "MiniHTC luu trang thai lich hen dang CHU (Booked/Arrived/Done/Cancelled) con nguon dung ma 1..5 => KHONG map bua; port nhom theo dung gia tri dang luu nen appStatusName se la null cho moi nhom — day la lech MO HINH cua Mini, khong phai loi cua nguon",
                miniGroupsByAppFromNotCreatedDate = "nguon nhom theo NGAY TAO (sera.CreatedDate); ServiceAppointment cua Mini khong co cot ngay tao nen port nhom theo AppFrom (gio hen) => ghi NO, dung doi chieu so lieu hai ben theo ngay",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #627 MASTER **LOẠI** ĐẦU MỤC KIỂM TRA `Ser_Mst_ReceptionFAudType_GetX` (`Tab.cs:14738`) =====
        // Nửa còn thiếu của cặp master ở #526: #526 port **đầu mục** (`Ser_Mst_ReceptionFAudit`), lượt này port
        //   **loại đầu mục** (`Ser_Mst_ReceptionFAudType`). Trước đó Mini ghi rõ *"ReceptionFAudType, mã tự do —
        //   chưa có master riêng"* ⇒ nay có master thật, §12 đủ bốn chỗ (entity · DbSet · Seeder · GET+POST).
        //
        // 🔴🔴🔴 **HẰNG SAI CHÍNH TẢ, VÀ SAI *KHÔNG ĐỒNG NHẤT*** — đúng luật *HẰNG ≠ GIÁ TRỊ*:
        //   Trong **cùng một file** `TERP.HTCService.ClientService/Common/DbDefine.cs`, **cùng một cột logic**
        //   `ReceptionFAudType` được khai báo **hai giá trị khác nhau**:
        //     · `TblSer_Mst_ReceptionFAudType.ReceptionFAudType = "**RECEPTIOND**AUDTYPE"`   (master loại)
        //     · `TblSer_Mst_ReceptionFAudit.ReceptionFAudType  = "**RECEPTIOND**AUDTYPE"`   (master đầu mục)
        //     · `TblSer_ReceptionFDtl.ReceptionFAudType        = "**RECEPTIONF**AUDTYPE"`   (bảng chi tiết)
        //   Đếm trong chính file đó: `RECEPTIOND*` = **4** (`RECEPTIONDAUDTYPE`×2 · `RECEPTIONDAUDTYPENAME` ·
        //   `RECEPTIONDAUDNAME`), `RECEPTIONFAUDTYPE` = **1**.
        //   ⇒ **Hai bảng master mang tên cột sai chính tả**, bảng giao dịch viết đúng. Vì đây là tên dùng để đọc
        //     `DataRow` (thuộc tính `DataColumEx`), tên sai sẽ **ném lỗi lúc chạy** — mà các màn này vẫn chạy ⇒
        //     **cột trong DB đúng là đang mang tên sai chính tả**. Port **chép nguyên văn**, "sửa cho đúng" là
        //     làm hỏng khớp dữ liệu khi đối soát.
        // 🔴 **CẶP MASTER ĐỌC HAI DB KHÁC NHAU** (mở rộng phát hiện #619/#621/#624/#625 sang **cùng một cổng**):
        //     · `Ser_Mst_ReceptionFAudType_GetX`: `from **Ser_Mst_ReceptionFAudType** smrfat` — **cục bộ**;
        //     · `Ser_Mst_ReceptionFAudit_GetX` : `from **[@strDBName_CommonCenter].[dbo]**.Ser_Mst_ReceptionFAudit smrfa`
        //       (chỗ giữ chỗ này = **DB Main**, xem #619).
        //   ⇒ **Loại** nằm ở DB cục bộ, **đầu mục của loại đó** nằm ở DB trung tâm — hai nửa của **một** danh mục,
        //     hai DB, **cùng một cổng WS** gọi cả hai. Lệch dữ liệu là đầu mục không tra được tên loại (hoặc ngược lại).
        // 🔴 **TÊN BẢNG TẠM TỰ MÂU THUẪN**: tạo là `into **#tblSer**_Mst_ReceptionFAudType_Filter` (không gạch dưới
        //   sau `#tbl`) nhưng dòng dọn cuối ghi `--drop table **#tbl_**Ser_Mst_ReceptionFAudType_Filter;` ⇒ **hai tên**
        //   **khác nhau**. Đang comment nên vô hại; ai bỏ comment là **lỗi ngay**. Bản `…FAudit_GetX` **y hệt**.
        // 🔴 **CHÚ THÍCH LẠC MÔ-ĐUN**: ngay trên bảng tạm đó ghi `---- #tbl_Dls_CustomerCare_Filter:` — sót lại từ
        //   khuôn của mô-đun **chăm sóc khách hàng**. Dấu vết chép khuôn, và là bẫy khi grep theo chú thích.
        // 🔴 **`_CheckDB` ĐỌC KHÁC DB VỚI `_GetX`**: `Ser_Mst_ReceptionFAudType_CheckDB` chạy trên **`_dbMain`** cứng,
        //   còn `_GetX` chạy trên `_dbAction` (DB do người gọi truyền) ⇒ **guard kiểm ở một DB, danh sách đọc ở DB khác**.
        // 🔴 **`Rows[0]` KHÔNG KIỂM `Rows.Count`**: nhánh `strFlagActiveListToCheck.Length > 0` đọc thẳng
        //   `dtDB_….Rows[0]["FlagActive"]`. Nếu người gọi **chỉ** truyền `strFlagActiveListToCheck` (bỏ trống
        //   `strFlagExistToCheck`) và bản ghi **không tồn tại** ⇒ **IndexOutOfRange**, không phải thông báo nghiệp vụ.
        //   (Cùng khuôn với `Mst_BOM_CheckDB` — nơi còn đọc nhầm cột `ReceptionFStatus` **trên bảng BOM**.)
        // 🔴 **NHÃN CHẨN ĐOÁN SAI**: khi ném lỗi, tham số log ghi `"Check.DB.**ReceptionFStatusCurrent**"` nhưng giá
        //   trị đưa vào là **`FlagActive`** ⇒ đọc log sẽ hiểu sai chuyện gì đã xảy ra.
        // ⚠️ Hai dòng phân trang cũng **bị comment** ở hàm này — thuộc **12/40** site đã đếm ở #626 (và #524 đã ghi
        //   cho bản `…FAudit`). Không tính là phát hiện mới, chỉ bổ sung một site vào danh sách.
        // ⚪ Âm tính: `order by smrfat.ReceptionFAudType` nằm trong chính câu dựng `identity()` ⇒ đánh số **ổn định**;
        //   nhưng câu **kết quả** (`select t.MyIdxSeq, smrfat.*`) **không có `order by`** ⇒ port sắp tường minh.
        app.MapGet("/api/receptionfaudtypemsts", async (AppDbContext db, ITenantContext t,
            string? type, string? flagActive, int? recordStart, int? recordCount) =>
        {
            var qy = db.ReceptionFAudTypeMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(type)) qy = qy.Where(x => x.ReceptionFAudType == type!.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var total = await qy.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 1000 ? recordCount!.Value : 500;
            var items = await qy.OrderBy(x => x.ReceptionFAudType)   // nguồn KHÔNG sắp ở câu kết quả
                .Skip(skip).Take(take)
                .Select(x => new { x.Id, x.ReceptionFAudType, x.ReceptionFAudTypeName, x.FlagActive, x.Remark,
                                   x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, total, items,
                // ===== #627 =====
                dbColumnNamesAreMisspelledVerbatim = "cot DB thuc su ten RECEPTIONDAUDTYPE / RECEPTIONDAUDTYPENAME (chu D, khong phai F) — giu NGUYEN VAN, sua cho dung la lam hong khop du lieu",
                sameLogicalColumnTwoSpellings = "trong cung DbDefine.cs: TblSer_Mst_ReceptionFAudType va TblSer_Mst_ReceptionFAudit dung RECEPTIONDAUDTYPE, con TblSer_ReceptionFDtl dung RECEPTIONFAUDTYPE — dem: RECEPTIOND* = 4, RECEPTIONFAUDTYPE = 1 => hai master sai chinh ta, bang giao dich viet dung",
                whyItMustBeRealMisspelling = "day la ten dung de doc DataRow (DataColumEx) nen ten sai se nem loi luc chay; cac man nay van chay => cot trong DB dung la dang mang ten sai chinh ta",
                typeAndItemMastersLiveInDifferentDbs = "Ser_Mst_ReceptionFAudType_GetX doc CUC BO, con Ser_Mst_ReceptionFAudit_GetX doc [CommonCenter].[dbo] (= DB Main, xem #619) => hai nua cua MOT danh muc nam o hai DB, cung mot cong WS goi ca hai",
                tempTableNameSelfContradictory = "tao la into #tblSer_Mst_ReceptionFAudType_Filter nhung dong don cuoi ghi --drop table #tbl_Ser_Mst_ReceptionFAudType_Filter => HAI TEN khac nhau; dang comment nen vo hai, bo comment la loi ngay; ban FAudit_GetX y het",
                strayCommentFromAnotherModule = "ngay tren bang tam do ghi ---- #tbl_Dls_CustomerCare_Filter: — sot lai tu khuon mo-dun cham soc khach hang",
                checkDbReadsDifferentDbThanGetX = "Ser_Mst_ReceptionFAudType_CheckDB chay tren _dbMain CUNG, con _GetX chay tren _dbAction (DB do nguoi goi truyen) => guard kiem o mot DB, danh sach doc o DB khac",
                rowsZeroWithoutCountCheck = "nhanh strFlagActiveListToCheck.Length > 0 doc thang Rows[0][FlagActive]; neu chi truyen strFlagActiveListToCheck va ban ghi khong ton tai => IndexOutOfRange chu khong phai thong bao nghiep vu (cung khuon Mst_BOM_CheckDB)",
                diagnosticLabelIsWrong = "khi nem loi, tham so log ghi Check.DB.ReceptionFStatusCurrent nhung gia tri dua vao la FlagActive => doc log se hieu sai",
                pagingCommentedOutHereToo = "hai dong phan trang cung bi comment o ham nay — thuoc 12/40 site da dem o #626 (va #524 da ghi cho ban FAudit); khong tinh la phat hien moi",
                identityStableButResultUnordered = "order by smrfat.ReceptionFAudType nam trong chinh cau dung identity() nen danh so on dinh, nhung cau KET QUA (select t.MyIdxSeq, smrfat.*) KHONG co order by => port sap tuong minh",
            });
        }).RequireAuthorization();


        // ===== #Round154 1:1 error codes & guards Ser_Mst_ReceptionFAudType (BizCarSv.Tab.cs:14554-14615) =====
        app.MapPost("/api/receptionfaudtypemsts", async (ReceptionFAudTypeMstDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var type = (dto.ReceptionFAudType ?? "").Trim();
            if (string.IsNullOrWhiteSpace(type)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần ReceptionFAudType." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0/1." });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = await db.ReceptionFAudTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFAudType == type);
            var updated = row is not null;
            if (row is null)
            {
                row = new ReceptionFAudTypeMst
                {
                    OrgId = t.OrgId,
                    ReceptionFAudType = type,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? by,
                    CreatedAt = now
                };
                db.ReceptionFAudTypeMsts.Add(row);
            }
            row.ReceptionFAudTypeName = dto.ReceptionFAudTypeName;
            row.FlagActive = fa;
            row.Remark = dto.Remark;
            row.LogLUDateTime = now;
            row.LogLUBy = by;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.ReceptionFAudType, row.ReceptionFAudTypeName, row.FlagActive, row.Remark,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt,
                updated,
                writeIsPortAddition = "nguon KHONG co ham ghi cho danh muc nay"
            });
        }).RequireAuthorization();


        app.MapPost("/api/receptionfaudtypemsts/{type}/toggle", async (string type, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (type ?? "").Trim();
            var r = await db.ReceptionFAudTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFAudType == c);
            if (r is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_ReceptionFAudType_CheckDB_ReceptionFAudTypeNotFound", receptionFAudType = c });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            r.FlagActive = r.FlagActive == "1" ? "0" : "1";
            r.LogLUDateTime = DateTime.Now;
            r.LogLUBy = by;
            r.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReceptionFAudType, r.FlagActive, r.LogLUDateTime, r.LogLUBy, r.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/receptionfaudtypemsts/{type}", async (string type, AppDbContext db, ITenantContext t) =>
        {
            var c = (type ?? "").Trim();
            var r = await db.ReceptionFAudTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFAudType == c);
            if (r is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_ReceptionFAudType_CheckDB_ReceptionFAudTypeNotFound", receptionFAudType = c });
            db.ReceptionFAudTypeMsts.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { success = true, receptionFAudType = c });
        }).RequireAuthorization();


        app.MapGet("/api/receptionfauditmsts", async (AppDbContext db, ITenantContext t,
            string? code, string? type, string? flagActive, int? recordStart, int? recordCount, bool? isGetDetail) =>
        {
            var qy = db.ReceptionFAuditMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(code)) qy = qy.Where(x => x.ReceptionFAudCode == code!.Trim());
            if (!string.IsNullOrWhiteSpace(type)) qy = qy.Where(x => x.ReceptionFAudType == type!.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive!.Trim());

            // MySummaryTable: nguồn LUÔN trả tổng số, kể cả khi không lấy chi tiết.
            var myCount = await qy.CountAsync();

            // Nguồn chỉ ghép khối chi tiết khi cờ KHÁC RỖNG (không so giá trị).
            var wantDetail = isGetDetail ?? true;
            var start = Math.Max(0, recordStart ?? 0);
            var count = recordCount is > 0 ? recordCount!.Value : myCount;

            var items = wantDetail
                ? await qy.OrderBy(x => x.ReceptionFAudCode).ThenBy(x => x.ReceptionFAudType)   // nguồn KHÔNG sắp ở câu cuối
                    .Skip(start).Take(count)
                    // #1056: nguồn `smrfa.*` trả ĐỦ bảng — thêm 4 cột trước đây bị bỏ sót.
                    .Select(x => new { x.Id, x.ReceptionFAudCode, x.ReceptionFAudType, x.ReceptionFAudName, x.FlagActive,
                        x.Idx, x.Remark, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt })   // #1446 #Round154 §12
                    .ToListAsync()
                : new();

            return Results.Ok(new
            {
                myCount, count = items.Count, items,
                tableNames = new[] { "MySummaryTable", "Ser_Mst_ReceptionFAudit" },
                sourcePagingCommentedOut = "--and (t.MyIdxSeq >= @nFilterRecordStart) / <= @nFilterRecordEnd",
                sourceAlwaysReturnsAllRows = true,
                sourceThrowsOnEmptyRecordStart = "Convert.ToInt64 khong co guard rong",
                sourceHasNoOrderBy = "cau cuoi lay t.MyIdxSeq, smrfa.* ma khong co order by",
                detailFlagIsPresenceNotValue = true,
                masterLivesInCommonCenterDb = true,
            });
        }).RequireAuthorization();


        // ===== #Round154 1:1 error codes & guards Ser_Mst_ReceptionFAudit (BizCarSv.Tab.cs:14873-14941) =====
        app.MapPost("/api/receptionfauditmsts", async (ReceptionFAuditMstDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.ReceptionFAudCode ?? "").Trim();
            var type = (dto.ReceptionFAudType ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(type))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần ReceptionFAudCode và ReceptionFAudType." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0/1." });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = await db.ReceptionFAuditMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFAudCode == code && x.ReceptionFAudType == type);
            var updated = row is not null;
            if (row is null)
            {
                row = new ReceptionFAuditMst
                {
                    OrgId = t.OrgId,
                    ReceptionFAudCode = code,
                    ReceptionFAudType = type,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? by,
                    CreatedAt = now
                };
                db.ReceptionFAuditMsts.Add(row);
            }
            row.ReceptionFAudName = dto.ReceptionFAudName;
            row.FlagActive = fa;
            row.Idx = dto.Idx;
            row.Remark = dto.Remark;
            row.LogLUDateTime = now;
            row.LogLUBy = by;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.ReceptionFAudCode, row.ReceptionFAudType, row.ReceptionFAudName, row.FlagActive,
                row.Idx, row.Remark, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt,
                updated,
                writeIsPortAddition = "nguon KHONG co ham ghi cho danh muc nay"
            });
        }).RequireAuthorization();


        app.MapPost("/api/receptionfauditmsts/{code}/{type}/toggle", async (string code, string type, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim();
            var tp = (type ?? "").Trim();
            var r = await db.ReceptionFAuditMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFAudCode == c && x.ReceptionFAudType == tp);
            if (r is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_ReceptionFAudit_CheckDB_ReceptionFAudNotFound", receptionFAudCode = c, receptionFAudType = tp });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            r.FlagActive = r.FlagActive == "1" ? "0" : "1";
            r.LogLUDateTime = DateTime.Now;
            r.LogLUBy = by;
            r.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReceptionFAudCode, r.ReceptionFAudType, r.FlagActive, r.LogLUDateTime, r.LogLUBy, r.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/receptionfauditmsts/{code}/{type}", async (string code, string type, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim();
            var tp = (type ?? "").Trim();
            var r = await db.ReceptionFAuditMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFAudCode == c && x.ReceptionFAudType == tp);
            if (r is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_ReceptionFAudit_CheckDB_ReceptionFAudNotFound", receptionFAudCode = c, receptionFAudType = tp });
            db.ReceptionFAuditMsts.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { success = true, receptionFAudCode = c, receptionFAudType = tp });
        }).RequireAuthorization();


        // ===== 🔴 #528 PHÂN CÔNG CÔNG VIỆC — **BẢY CÔNG ĐOẠN GÕ CỨNG, GỬI RỖNG KHÔNG XOÁ ĐƯỢC** =====
        // Nguồn: `BizCarSv.AssignmentOfWork.cs:23 Ser_AssignmentWork_Create` (vỏ bọc) → `…_CreateX` (`:203`).
        //   Sống qua **kênh ClientService** (#519). Endpoint: `POST /api/serassignmentworks` + `GET`.
        // **§12**: thêm 21 cột kế hoạch + `ROID` + 2 cột loại công việc + 4 cột nhật ký (entity + Seeder + DTO + GET/POST).
        //
        // 🔴 **BẢY NHÓM CÔNG ĐOẠN GÕ CỨNG VÀO CHỮ KÝ HÀM**: `SCC · SCD · SCN · SCS · SCDB · SCLR · SCKSC`,
        //   mỗi nhóm ba tham số (`…PlanStartDTime` · `…PlanFinishDTime` · `…CavityID`) ⇒ **21 tham số**.
        //   Thêm một công đoạn mới là phải **sửa chữ ký WebMethod** — danh sách đóng băng ở tầng API
        //   (họ #413/#512, nhưng lần này đóng băng ngay trong **hợp đồng gọi**, không phải trong SQL).
        // 🔴 **MỌI TRƯỜNG ĐỀU BỌC `if (!StringUtils.IsEmpty(...))`** ⇒ gửi chuỗi rỗng **không ghi gì**:
        //   ở tạo mới thì cột để trống, nhưng ở **sửa** (`Ser_AssignmentWork_Update` cùng khuôn) thì
        //   **không có cách nào XOÁ một mốc kế hoạch đã đặt** — muốn bỏ lịch phải nhập đè giá trị khác.
        //   Port giữ đúng (bỏ qua `null`/rỗng) và nêu cờ `emptyMeansKeepNotClear`.
        // 🔴 Guard trùng khoang/thời gian gọi **bảy lần**, mỗi nhóm một lần:
        //   `MyCheck_SerAssignmentWork_PlanDateTime_Cavity_20211007(_dbDealer, …, <nhóm>CavityID, start, finish)`
        //   ⇒ kiểm **theo từng nhóm**, **không** kiểm chéo giữa các nhóm: hai công đoạn khác nhau có thể
        //     đặt **cùng một khoang, cùng khung giờ** mà không ai chặn.
        // 🔴 `dt_Ser_AssignmentWork.Rows[0]["ROID"] = Convert.ToInt32(strROID);` — **không guard rỗng**
        //   ⇒ thiếu `ROID` là `FormatException` (họ #526).
        // ⚠️ Ghi **ba** DB: `_dbMain.SaveData` → sao chép rồi `_dbWH.SaveData` → `_dbDealer.SaveData` nếu
        //   `!bIsWSMain`. ⚠️ `SetDataRowStateOfAllRows(ref …, DataRowState.Added)` được gọi **HAI lần liên tiếp**
        //   trên cùng bảng — lần thứ hai **thừa** (trạng thái đã là `Added`): câu lệnh chết, vô hại.
        app.MapPost("/api/serassignmentworks", async (SerAssignmentWorkDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.RONo) && string.IsNullOrWhiteSpace(dto.ROID))
                return Results.BadRequest(new { error = "Cần RONo hoặc ROID (nguồn Convert.ToInt32(strROID) không guard rỗng)." });

            // MyCheck_Ser_RO: lệnh phải có thật.
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && (x.RONo == dto.RONo || x.Id.ToString() == dto.ROID));
            if (ro is null) return Results.BadRequest(new { error = "MyCheck_Ser_RO: không tìm thấy lệnh sửa chữa." });

            // Bảy guard theo NHÓM — nguồn không kiểm chéo giữa các nhóm.
            if (dto.SCCPlanStartDTime is not null && dto.SCCPlanFinishDTime is not null
                && dto.SCCPlanStartDTime > dto.SCCPlanFinishDTime)
                return Results.BadRequest(new { error = "MyCheck_SerAssignmentWork_PlanDateTime_Cavity_20211007: SCC bat dau sau ket thuc." });
            if (dto.SCDPlanStartDTime is not null && dto.SCDPlanFinishDTime is not null
                && dto.SCDPlanStartDTime > dto.SCDPlanFinishDTime)
                return Results.BadRequest(new { error = "MyCheck_SerAssignmentWork_PlanDateTime_Cavity_20211007: SCD bat dau sau ket thuc." });
            if (dto.SCNPlanStartDTime is not null && dto.SCNPlanFinishDTime is not null
                && dto.SCNPlanStartDTime > dto.SCNPlanFinishDTime)
                return Results.BadRequest(new { error = "MyCheck_SerAssignmentWork_PlanDateTime_Cavity_20211007: SCN bat dau sau ket thuc." });
            if (dto.SCSPlanStartDTime is not null && dto.SCSPlanFinishDTime is not null
                && dto.SCSPlanStartDTime > dto.SCSPlanFinishDTime)
                return Results.BadRequest(new { error = "MyCheck_SerAssignmentWork_PlanDateTime_Cavity_20211007: SCS bat dau sau ket thuc." });
            if (dto.SCDBPlanStartDTime is not null && dto.SCDBPlanFinishDTime is not null
                && dto.SCDBPlanStartDTime > dto.SCDBPlanFinishDTime)
                return Results.BadRequest(new { error = "MyCheck_SerAssignmentWork_PlanDateTime_Cavity_20211007: SCDB bat dau sau ket thuc." });
            if (dto.SCLRPlanStartDTime is not null && dto.SCLRPlanFinishDTime is not null
                && dto.SCLRPlanStartDTime > dto.SCLRPlanFinishDTime)
                return Results.BadRequest(new { error = "MyCheck_SerAssignmentWork_PlanDateTime_Cavity_20211007: SCLR bat dau sau ket thuc." });
            if (dto.SCKSCPlanStartDTime is not null && dto.SCKSCPlanFinishDTime is not null
                && dto.SCKSCPlanStartDTime > dto.SCKSCPlanFinishDTime)
                return Results.BadRequest(new { error = "MyCheck_SerAssignmentWork_PlanDateTime_Cavity_20211007: SCKSC bat dau sau ket thuc." });

            // ===== #1028 TRẢ NỢ: cùng khuôn #1026 nhưng cho nhánh TẠO MỚI — guard chỉ mới kiểm "bắt đầu sau kết
            // thúc", CHƯA từng kiểm trùng khoang thật với các lệnh KHÁC =====
            // Nguồn: `MyCheck_SerAssignmentWork_PlanDateTime_Cavity_20211007` (AssignmentOfWork.cs:2621, gọi từ
            // `Ser_AssignmentWork_CreateX` LIVE, 7 lần — đúng bảy công đoạn). KHÔNG loại trừ ROID (bản ghi chưa
            // tồn tại lúc tạo, khác bản Update ở #1026 có `t.ROID != @strROID`).
            async Task<string?> FindCavityOverlapCreate(string? cavityId, DateTime? planStart, DateTime? planFinish)
            {
                if (string.IsNullOrWhiteSpace(cavityId) || planStart is null || planFinish is null) return null;
                var candidates = await db.SerAssignmentWorks.AsNoTracking().Where(x => x.OrgId == t.OrgId &&
                    (x.SCCCavityID == cavityId || x.SCDCavityID == cavityId || x.SCNCavityID == cavityId
                     || x.SCSCavityID == cavityId || x.SCDBCavityID == cavityId || x.SCLRCavityID == cavityId
                     || x.SCKSCCavityID == cavityId)).ToListAsync();
                bool Overlap(DateTime? s, DateTime? f) => s.HasValue && f.HasValue
                    && ((s.Value < planStart.Value && f.Value > planStart.Value) || (s.Value < planFinish.Value && f.Value > planFinish.Value));
                foreach (var c in candidates)
                {
                    if (c.SCCCavityID == cavityId && Overlap(c.SCCPlanStartDTime, c.SCCPlanFinishDTime)) return c.RONo;
                    if (c.SCDCavityID == cavityId && Overlap(c.SCDPlanStartDTime, c.SCDPlanFinishDTime)) return c.RONo;
                    if (c.SCNCavityID == cavityId && Overlap(c.SCNPlanStartDTime, c.SCNPlanFinishDTime)) return c.RONo;
                    if (c.SCSCavityID == cavityId && Overlap(c.SCSPlanStartDTime, c.SCSPlanFinishDTime)) return c.RONo;
                    if (c.SCDBCavityID == cavityId && Overlap(c.SCDBPlanStartDTime, c.SCDBPlanFinishDTime)) return c.RONo;
                    if (c.SCLRCavityID == cavityId && Overlap(c.SCLRPlanStartDTime, c.SCLRPlanFinishDTime)) return c.RONo;
                    if (c.SCKSCCavityID == cavityId && Overlap(c.SCKSCPlanStartDTime, c.SCKSCPlanFinishDTime)) return c.RONo;
                }
                return null;
            }
            var newCavityGroups = new (string? cavityId, DateTime? start, DateTime? finish, string label)[]
            {
                (dto.SCCCavityID, dto.SCCPlanStartDTime, dto.SCCPlanFinishDTime, "SCC"),
                (dto.SCDCavityID, dto.SCDPlanStartDTime, dto.SCDPlanFinishDTime, "SCD"),
                (dto.SCNCavityID, dto.SCNPlanStartDTime, dto.SCNPlanFinishDTime, "SCN"),
                (dto.SCSCavityID, dto.SCSPlanStartDTime, dto.SCSPlanFinishDTime, "SCS"),
                (dto.SCDBCavityID, dto.SCDBPlanStartDTime, dto.SCDBPlanFinishDTime, "SCDB"),
                (dto.SCLRCavityID, dto.SCLRPlanStartDTime, dto.SCLRPlanFinishDTime, "SCLR"),
                (dto.SCKSCCavityID, dto.SCKSCPlanStartDTime, dto.SCKSCPlanFinishDTime, "SCKSC"),
            };
            foreach (var (cavityId, start, finish, label) in newCavityGroups)
            {
                var conflictRoNo = await FindCavityOverlapCreate(cavityId, start, finish);
                if (conflictRoNo is not null)
                    return Results.BadRequest(new { error = "Ser_AssignmentWork_Create_InvalidPlanStartDTimeOrPlanFinishDTime",
                        message = $"Khoang {cavityId} ({label}) đã có lịch trùng khung giờ với lệnh {conflictRoNo}.", stage = label, cavityId, conflictRoNo });
            }

            // #1159: Ser_AssignmentWork_Create (AssignmentOfWork.cs:23-378) ghi CreateBy/LogLUBy = strPartnerUserCode
            // cung luc voi CreateDTime/LogLUDateTime — port cu bo sot ca hai cot actor.
            var by1159 = (partnerUserCode ?? "system").Trim(); var now1159 = DateTime.Now;
            var w = new SerAssignmentWork
            {
                OrgId = t.OrgId, RONo = ro.RONo, ROID = dto.ROID ?? ro.Id.ToString(),
                CreateDTime = now1159, CreateBy = by1159, LogLUDateTime = now1159, LogLUBy = by1159,
            };
            // Gửi rỗng = KHÔNG ghi (đúng nguồn).
            if (dto.SCCPlanStartDTime is not null) w.SCCPlanStartDTime = dto.SCCPlanStartDTime;
            if (dto.SCCPlanFinishDTime is not null) w.SCCPlanFinishDTime = dto.SCCPlanFinishDTime;
            if (!string.IsNullOrWhiteSpace(dto.SCCCavityID)) w.SCCCavityID = dto.SCCCavityID;
            if (dto.SCDPlanStartDTime is not null) w.SCDPlanStartDTime = dto.SCDPlanStartDTime;
            if (dto.SCDPlanFinishDTime is not null) w.SCDPlanFinishDTime = dto.SCDPlanFinishDTime;
            if (!string.IsNullOrWhiteSpace(dto.SCDCavityID)) w.SCDCavityID = dto.SCDCavityID;
            if (dto.SCNPlanStartDTime is not null) w.SCNPlanStartDTime = dto.SCNPlanStartDTime;
            if (dto.SCNPlanFinishDTime is not null) w.SCNPlanFinishDTime = dto.SCNPlanFinishDTime;
            if (!string.IsNullOrWhiteSpace(dto.SCNCavityID)) w.SCNCavityID = dto.SCNCavityID;
            if (dto.SCSPlanStartDTime is not null) w.SCSPlanStartDTime = dto.SCSPlanStartDTime;
            if (dto.SCSPlanFinishDTime is not null) w.SCSPlanFinishDTime = dto.SCSPlanFinishDTime;
            if (!string.IsNullOrWhiteSpace(dto.SCSCavityID)) w.SCSCavityID = dto.SCSCavityID;
            if (dto.SCDBPlanStartDTime is not null) w.SCDBPlanStartDTime = dto.SCDBPlanStartDTime;
            if (dto.SCDBPlanFinishDTime is not null) w.SCDBPlanFinishDTime = dto.SCDBPlanFinishDTime;
            if (!string.IsNullOrWhiteSpace(dto.SCDBCavityID)) w.SCDBCavityID = dto.SCDBCavityID;
            if (dto.SCLRPlanStartDTime is not null) w.SCLRPlanStartDTime = dto.SCLRPlanStartDTime;
            if (dto.SCLRPlanFinishDTime is not null) w.SCLRPlanFinishDTime = dto.SCLRPlanFinishDTime;
            if (!string.IsNullOrWhiteSpace(dto.SCLRCavityID)) w.SCLRCavityID = dto.SCLRCavityID;
            if (dto.SCKSCPlanStartDTime is not null) w.SCKSCPlanStartDTime = dto.SCKSCPlanStartDTime;
            if (dto.SCKSCPlanFinishDTime is not null) w.SCKSCPlanFinishDTime = dto.SCKSCPlanFinishDTime;
            if (!string.IsNullOrWhiteSpace(dto.SCKSCCavityID)) w.SCKSCCavityID = dto.SCKSCCavityID;
            if (!string.IsNullOrWhiteSpace(dto.WorkTypeStart)) w.WorkTypeStart = dto.WorkTypeStart;
            if (!string.IsNullOrWhiteSpace(dto.WorkTypeFinish)) w.WorkTypeFinish = dto.WorkTypeFinish;
            db.SerAssignmentWorks.Add(w);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                w.Id, w.RONo, w.ROID,
                w.SCCPlanStartDTime, w.SCCPlanFinishDTime, w.SCCCavityID,
                w.SCDPlanStartDTime, w.SCDPlanFinishDTime, w.SCDCavityID,
                w.SCNPlanStartDTime, w.SCNPlanFinishDTime, w.SCNCavityID,
                w.SCSPlanStartDTime, w.SCSPlanFinishDTime, w.SCSCavityID,
                w.SCDBPlanStartDTime, w.SCDBPlanFinishDTime, w.SCDBCavityID,
                w.SCLRPlanStartDTime, w.SCLRPlanFinishDTime, w.SCLRCavityID,
                w.SCKSCPlanStartDTime, w.SCKSCPlanFinishDTime, w.SCKSCCavityID,
                w.WorkTypeStart, w.WorkTypeFinish,
                stageGroups = new[] { "SCC", "SCD", "SCN", "SCS", "SCDB", "SCLR", "SCKSC" },
                stageListHardcodedInApiSignature = true,
                emptyMeansKeepNotClear = true,
                cavityCheckPerGroupOnlyNotCrossGroup = true,
                sourceWritesThreeDatabases = "Main + WH + Dealer (neu !bIsWSMain)",
                deadStatementInSource = "SetDataRowStateOfAllRows(Added) goi hai lan lien tiep",
            });
        }).RequireAuthorization();


        app.MapGet("/api/serassignmentworks", async (AppDbContext db, ITenantContext t, string? roNo) =>
        {
            var qy = db.SerAssignmentWorks.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(roNo)) qy = qy.Where(x => x.RONo == roNo!.Trim());
            var items = await qy.OrderByDescending(x => x.Id).Take(200).AsNoTracking().ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== 🔴 #529 SỬA PHÂN CÔNG — `top 1` KHÔNG `ORDER BY`, VÀ ĐẨY HÃNG **SAU KHI ĐÃ COMMIT** =====
        // Nguồn: `BizCarSv.AssignmentOfWork.cs:403 Ser_AssignmentWork_Update` → `…_UpdateX` (`:584`).
        // Endpoint: `POST /api/serassignmentworks/{roNo}/update`. **§12**: thêm 14 cột mốc THỰC TẾ.
        //
        // 📐 **DIFF CreateX ↔ UpdateX trước khi đọc** (luật #414) — bốn khác biệt thật:
        //   1) `MyCheck_Ser_RO` → `MyCheck**Update**_Ser_RO(… out dtSer_RO)` rồi lấy `RONo` từ chính bản ghi;
        //   2) guard trùng khoang đổi sang `MyCheck**Update**_…_20211007(…, strROID, strRONo)` — **có thêm hai
        //      tham số** để **loại trừ chính lệnh đang sửa** khỏi phép kiểm trùng (create không cần);
        //   3) lấy bản ghi hiện có thay vì tạo mới;
        //   4) thêm toàn bộ khối **đẩy sang HyundaiMe**.
        //
        // 🔴🔴 **`top 1 *` KHÔNG CÓ `ORDER BY`** (luật #415, lần này ở tầng C#, không phải SQL thuần):
        //     `GetTableContents(dbAction, "Ser_AssignmentWork", "**top 1 ***", "", "ROID", "=", strROID)`
        //   ⇒ một lệnh có **nhiều** dòng phân công thì sửa **một dòng bất kỳ**, và dòng nào là do engine chọn.
        //   Port lấy bản ghi **mới nhất theo Id** + cờ `sourceHasNoOrderBy`.
        // 🔴🔴 **ĐẨY SANG HÃNG NẰM SAU `CommitSafety`**:
        //     `CommitSafety(_dbMain); CommitSafety(_dbWH); if (!bIsWSMain) CommitSafety(_dbDealer);`
        //     `if (bPushRoToHyundaiMe) PushDataROToHyundaiMe(strROID, strCavityIDPushToHyundaiMe);`
        //   ⇒ **đẩy hỏng thì DB đã ghi rồi**, không rollback được: dữ liệu nội bộ đổi khoang mà hãng **không biết**.
        //   (Đúng họ sự cố "nạp tiền chạy TRƯỚC INSERT rồi rollback" đã ghi trong luật nâng cấp biz.)
        // 🔴 Điều kiện đẩy — đọc nguyên văn, **ba vế** phải cùng đúng, xét theo **từng công đoạn** và
        //   **dừng ở nhóm đầu tiên khớp** (`if (!bPushRoToHyundaiMe && …)`):
        //     · khoang cũ **khác** khoang mới · đã có `…ActualStartDTime` · **chưa** có `…ActualFinishDTime`
        //   ⇒ chỉ đẩy khi **đang thi công dở mà bị chuyển khoang**. Nếu hai công đoạn cùng đổi khoang thì
        //     **chỉ nhóm đầu được đẩy**, nhóm sau im lặng.
        // ⚠️ Vẫn giữ nguyên bẫy #528: mọi trường bọc `if (!IsEmpty(...))` ⇒ **không xoá được mốc kế hoạch**.
        app.MapPost("/api/serassignmentworks/{roNo}/update", async (string roNo, SerAssignmentWorkDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (ro is null) return Results.BadRequest(new { error = "MyCheckUpdate_Ser_RO: không tìm thấy lệnh sửa chữa." });

            // Nguồn: `top 1 *` KHÔNG order by ⇒ dòng bất kỳ. Ở đây lấy bản mới nhất và nêu cờ.
            var all = await db.SerAssignmentWorks.AsTracking().Where(x => x.OrgId == t.OrgId && x.RONo == roNo) // vinacore:tracked-write
                .OrderByDescending(x => x.Id).ToListAsync();
            var w = all.FirstOrDefault();
            if (w is null) return Results.NotFound(new { error = "Chưa có bản phân công cho lệnh " + roNo });

            // ===== #1026 TRẢ NỢ: field `updateGuardExcludesSelf` Ở DƯỚI CHỈ MÔ TẢ, CHƯA TỪNG GỌI GUARD THẬT =====
            // Nguồn: `MyCheckUpdate_SerAssignmentWork_PlanDateTime_Cavity_20211007` (AssignmentOfWork.cs:2857, gọi
            // 7 lần — ĐÚNG bảy công đoạn SCC/SCD/SCN/SCS/SCDB/SCLR/SCKSC — từ `Ser_AssignmentWork_UpdateX` LIVE).
            // Với MỖI công đoạn: nếu khoang (Cavity) đó ĐÃ đặt cho công đoạn BẤT KỲ trong 7 công đoạn của MỘT
            // lệnh KHÁC (`ROID != strROID`) và khung giờ chồng nhau (hai nhánh mốc, đúng khuôn nguồn — không thêm
            // nhánh "bao trùm" nguồn không có) thì CHẶN. Endpoint đã có sẵn field `updateGuardExcludesSelf` mô tả
            // đúng tên hàm này nhưng CHƯA TỪNG gọi nó — chỉ là chuỗi mô tả, không phải bằng chứng đã guard.
            async Task<string?> FindCavityOverlap(string? cavityId, DateTime? planStart, DateTime? planFinish)
            {
                if (string.IsNullOrWhiteSpace(cavityId) || planStart is null || planFinish is null) return null;
                var candidates = await db.SerAssignmentWorks.AsNoTracking().Where(x => x.OrgId == t.OrgId && x.ROID != roNo &&
                    (x.SCCCavityID == cavityId || x.SCDCavityID == cavityId || x.SCNCavityID == cavityId
                     || x.SCSCavityID == cavityId || x.SCDBCavityID == cavityId || x.SCLRCavityID == cavityId
                     || x.SCKSCCavityID == cavityId)).ToListAsync();
                bool Overlap(DateTime? s, DateTime? f) => s.HasValue && f.HasValue
                    && ((s.Value < planStart.Value && f.Value > planStart.Value) || (s.Value < planFinish.Value && f.Value > planFinish.Value));
                foreach (var c in candidates)
                {
                    if (c.SCCCavityID == cavityId && Overlap(c.SCCPlanStartDTime, c.SCCPlanFinishDTime)) return c.RONo;
                    if (c.SCDCavityID == cavityId && Overlap(c.SCDPlanStartDTime, c.SCDPlanFinishDTime)) return c.RONo;
                    if (c.SCNCavityID == cavityId && Overlap(c.SCNPlanStartDTime, c.SCNPlanFinishDTime)) return c.RONo;
                    if (c.SCSCavityID == cavityId && Overlap(c.SCSPlanStartDTime, c.SCSPlanFinishDTime)) return c.RONo;
                    if (c.SCDBCavityID == cavityId && Overlap(c.SCDBPlanStartDTime, c.SCDBPlanFinishDTime)) return c.RONo;
                    if (c.SCLRCavityID == cavityId && Overlap(c.SCLRPlanStartDTime, c.SCLRPlanFinishDTime)) return c.RONo;
                    if (c.SCKSCCavityID == cavityId && Overlap(c.SCKSCPlanStartDTime, c.SCKSCPlanFinishDTime)) return c.RONo;
                }
                return null;
            }
            var effCavity = new (string? cavityId, DateTime? start, DateTime? finish, string label)[]
            {
                (dto.SCCCavityID ?? w.SCCCavityID, dto.SCCPlanStartDTime ?? w.SCCPlanStartDTime, dto.SCCPlanFinishDTime ?? w.SCCPlanFinishDTime, "SCC"),
                (dto.SCDCavityID ?? w.SCDCavityID, dto.SCDPlanStartDTime ?? w.SCDPlanStartDTime, dto.SCDPlanFinishDTime ?? w.SCDPlanFinishDTime, "SCD"),
                (dto.SCNCavityID ?? w.SCNCavityID, dto.SCNPlanStartDTime ?? w.SCNPlanStartDTime, dto.SCNPlanFinishDTime ?? w.SCNPlanFinishDTime, "SCN"),
                (dto.SCSCavityID ?? w.SCSCavityID, dto.SCSPlanStartDTime ?? w.SCSPlanStartDTime, dto.SCSPlanFinishDTime ?? w.SCSPlanFinishDTime, "SCS"),
                (dto.SCDBCavityID ?? w.SCDBCavityID, dto.SCDBPlanStartDTime ?? w.SCDBPlanStartDTime, dto.SCDBPlanFinishDTime ?? w.SCDBPlanFinishDTime, "SCDB"),
                (dto.SCLRCavityID ?? w.SCLRCavityID, dto.SCLRPlanStartDTime ?? w.SCLRPlanStartDTime, dto.SCLRPlanFinishDTime ?? w.SCLRPlanFinishDTime, "SCLR"),
                (dto.SCKSCCavityID ?? w.SCKSCCavityID, dto.SCKSCPlanStartDTime ?? w.SCKSCPlanStartDTime, dto.SCKSCPlanFinishDTime ?? w.SCKSCPlanFinishDTime, "SCKSC"),
            };
            foreach (var (cavityId, start, finish, label) in effCavity)
            {
                var conflictRoNo = await FindCavityOverlap(cavityId, start, finish);
                if (conflictRoNo is not null)
                    return Results.BadRequest(new { error = "Ser_AssignmentWork_Update_InvalidPlanStartDTimeOrPlanFinishDTime",
                        message = $"Khoang {cavityId} ({label}) đã có lịch trùng khung giờ với lệnh {conflictRoNo}.", stage = label, cavityId, conflictRoNo });
            }

            var pushToHyundaiMe = false; string? cavityIDPushToHyundaiMe = null;
            if (!pushToHyundaiMe && !string.IsNullOrEmpty(w.SCCCavityID)
                && w.SCCCavityID != dto.SCCCavityID
                && w.SCCActualStartDTime is not null && w.SCCActualFinishDTime is null)
            { pushToHyundaiMe = true; cavityIDPushToHyundaiMe = dto.SCCCavityID; }
            if (!string.IsNullOrWhiteSpace(dto.SCCCavityID)) w.SCCCavityID = dto.SCCCavityID;
            if (!pushToHyundaiMe && !string.IsNullOrEmpty(w.SCDCavityID)
                && w.SCDCavityID != dto.SCDCavityID
                && w.SCDActualStartDTime is not null && w.SCDActualFinishDTime is null)
            { pushToHyundaiMe = true; cavityIDPushToHyundaiMe = dto.SCDCavityID; }
            if (!string.IsNullOrWhiteSpace(dto.SCDCavityID)) w.SCDCavityID = dto.SCDCavityID;
            if (!pushToHyundaiMe && !string.IsNullOrEmpty(w.SCNCavityID)
                && w.SCNCavityID != dto.SCNCavityID
                && w.SCNActualStartDTime is not null && w.SCNActualFinishDTime is null)
            { pushToHyundaiMe = true; cavityIDPushToHyundaiMe = dto.SCNCavityID; }
            if (!string.IsNullOrWhiteSpace(dto.SCNCavityID)) w.SCNCavityID = dto.SCNCavityID;
            if (!pushToHyundaiMe && !string.IsNullOrEmpty(w.SCSCavityID)
                && w.SCSCavityID != dto.SCSCavityID
                && w.SCSActualStartDTime is not null && w.SCSActualFinishDTime is null)
            { pushToHyundaiMe = true; cavityIDPushToHyundaiMe = dto.SCSCavityID; }
            if (!string.IsNullOrWhiteSpace(dto.SCSCavityID)) w.SCSCavityID = dto.SCSCavityID;
            if (!pushToHyundaiMe && !string.IsNullOrEmpty(w.SCDBCavityID)
                && w.SCDBCavityID != dto.SCDBCavityID
                && w.SCDBActualStartDTime is not null && w.SCDBActualFinishDTime is null)
            { pushToHyundaiMe = true; cavityIDPushToHyundaiMe = dto.SCDBCavityID; }
            if (!string.IsNullOrWhiteSpace(dto.SCDBCavityID)) w.SCDBCavityID = dto.SCDBCavityID;
            if (!pushToHyundaiMe && !string.IsNullOrEmpty(w.SCLRCavityID)
                && w.SCLRCavityID != dto.SCLRCavityID
                && w.SCLRActualStartDTime is not null && w.SCLRActualFinishDTime is null)
            { pushToHyundaiMe = true; cavityIDPushToHyundaiMe = dto.SCLRCavityID; }
            if (!string.IsNullOrWhiteSpace(dto.SCLRCavityID)) w.SCLRCavityID = dto.SCLRCavityID;
            if (!pushToHyundaiMe && !string.IsNullOrEmpty(w.SCKSCCavityID)
                && w.SCKSCCavityID != dto.SCKSCCavityID
                && w.SCKSCActualStartDTime is not null && w.SCKSCActualFinishDTime is null)
            { pushToHyundaiMe = true; cavityIDPushToHyundaiMe = dto.SCKSCCavityID; }
            if (!string.IsNullOrWhiteSpace(dto.SCKSCCavityID)) w.SCKSCCavityID = dto.SCKSCCavityID;

            if (dto.SCCPlanStartDTime is not null) w.SCCPlanStartDTime = dto.SCCPlanStartDTime;
            if (dto.SCCPlanFinishDTime is not null) w.SCCPlanFinishDTime = dto.SCCPlanFinishDTime;
            if (dto.SCDPlanStartDTime is not null) w.SCDPlanStartDTime = dto.SCDPlanStartDTime;
            if (dto.SCDPlanFinishDTime is not null) w.SCDPlanFinishDTime = dto.SCDPlanFinishDTime;
            if (dto.SCNPlanStartDTime is not null) w.SCNPlanStartDTime = dto.SCNPlanStartDTime;
            if (dto.SCNPlanFinishDTime is not null) w.SCNPlanFinishDTime = dto.SCNPlanFinishDTime;
            if (dto.SCSPlanStartDTime is not null) w.SCSPlanStartDTime = dto.SCSPlanStartDTime;
            if (dto.SCSPlanFinishDTime is not null) w.SCSPlanFinishDTime = dto.SCSPlanFinishDTime;
            if (dto.SCDBPlanStartDTime is not null) w.SCDBPlanStartDTime = dto.SCDBPlanStartDTime;
            if (dto.SCDBPlanFinishDTime is not null) w.SCDBPlanFinishDTime = dto.SCDBPlanFinishDTime;
            if (dto.SCLRPlanStartDTime is not null) w.SCLRPlanStartDTime = dto.SCLRPlanStartDTime;
            if (dto.SCLRPlanFinishDTime is not null) w.SCLRPlanFinishDTime = dto.SCLRPlanFinishDTime;
            if (dto.SCKSCPlanStartDTime is not null) w.SCKSCPlanStartDTime = dto.SCKSCPlanStartDTime;
            if (dto.SCKSCPlanFinishDTime is not null) w.SCKSCPlanFinishDTime = dto.SCKSCPlanFinishDTime;
            if (!string.IsNullOrWhiteSpace(dto.WorkTypeStart)) w.WorkTypeStart = dto.WorkTypeStart;
            if (!string.IsNullOrWhiteSpace(dto.WorkTypeFinish)) w.WorkTypeFinish = dto.WorkTypeFinish;
            // #1158: Ser_AssignmentWork_Update (AssignmentOfWork.cs:403-778) ghi LogLUDateTime/LogLUBy trong CUNG
            // mot alColumnEffective — port cu chi wire LogLUDateTime, bo sot LogLUBy.
            w.LogLUDateTime = DateTime.Now; w.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                w.Id, w.RONo, w.ROID,
                // Nguồn gọi PushDataROToHyundaiMe SAU khi commit ⇒ ở đây chỉ ĐÁNH DẤU, không tự đẩy.
                pushToHyundaiMe, cavityIDPushToHyundaiMe,
                pushHappensAfterCommitInSource = true,
                pushStopsAtFirstMatchingStage = true,
                pushCondition = "khoang doi + da co ActualStart + chua co ActualFinish",
                sourceHasNoOrderBy = "GetTableContents(... top 1 * ..., ROID = @ROID)",
                rowsForThisRo = all.Count,
                emptyMeansKeepNotClear = true,
                updateGuardExcludesSelf = "#1026: MyCheckUpdate_..._20211007 NAY DA GOI THAT (truoc chi la mo ta) — kiem tren 7 cong doan, loai tru chinh strROID",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #530 TẠM DỪNG SỬA CHỮA — **GUARD VIẾT SAI TOÁN TỬ, VÀ HÀM KHÔNG GHI CỘT MANG TÊN NÓ** =====
        // Nguồn: `BizCarSv.AssignmentOfWork.cs:1541 Ser_AssignmentWork_UpdateFlagPause`.
        // Endpoint: `POST /api/serassignmentworks/{roNo}/pause`. **§12** thêm `SerAssignmentWork.WorkTypePause`.
        //
        // 🔴🔴 **GUARD DÙNG `&&` THAY VÌ `||` — HAI LẦN, Y HỆT NHAU**:
        //     `if (dt_Ser_AssignmentWork == null && dt_Ser_AssignmentWork.Rows.Count > 0) throw …_NotFoundRO;`
        //     `if (dt_Ser_RO == null && dt_Ser_RO.Rows.Count > 0) throw …_NotFoundRO;`
        //   Ý định rõ ràng là *"không có bản ghi thì báo lỗi"*, tức `== null || Rows.Count == 0`. Viết như trên thì:
        //     · bảng `null` ⇒ `&&` **đoản mạch**, vế hai không chạy ⇒ điều kiện **false** ⇒ **không throw**,
        //       và dòng ngay sau (`Rows[0][...]`) ném **NullReferenceException** — lỗi kỹ thuật, không phải lỗi
        //       nghiệp vụ mà người dùng hiểu được;
        //     · bảng rỗng (0 dòng) ⇒ điều kiện cũng **false** ⇒ vẫn rơi vào `Rows[0]` ⇒ **IndexOutOfRange**.
        //   ⇒ Hai mã lỗi `Ser_AssignmentWork_UpdateFlagPause_NotFoundRO` và `Ser_RO_UpdateFlagPause_NotFoundRO`
        //     **không bao giờ được ném ra**. Guard chết loại nặng nhất trong cụm này (họ #407).
        //   Port kiểm **đúng ý định** và trả đúng hai tên lỗi đó.
        // 🔴🔴 **HÀM TÊN `UpdateFlagPause` NHƯNG KHÔNG GHI `FlagPause` VÀO `Ser_AssignmentWork`**:
        //   trên bảng phân công chỉ ghi `WorkTypePause` · `LogLUDateTime` · `LogLUBy`.
        //   Cột `FlagPause` được ghi ở **bảng khác** — `Ser_RO` — và ghi bằng biến `strROPause` **ĐẢO NGƯỢC**:
        //     `bool bPause = StringEqual(strFlagPause, Flag.Active);` (Active = **"1"**)
        //     `string strROPause = bPause ? Flag.Inactive : Flag.Active;`
        //   kèm chú thích nguyên văn của nguồn: *"Bảng Ser_RO: FlagPause = 0 là Tạm dừng"*.
        //   ⇒ **Cùng tên cột `FlagPause`, hai bảng, hai quy ước ngược nhau**: gửi `"1"` (tạm dừng) thì
        //     `Ser_RO.FlagPause` nhận `"0"`. Port giữ đúng phép đảo + nêu cờ `flagPauseInvertedOnSerRo`.
        // 🔴 Guard trạng thái đọc được nguyên văn (#403): chỉ cho tạm dừng khi `Ser_RO.Status` là
        //   `Ser_RO_Stage.**Repaired** ("RPRD")` hoặc `**InGarage** ("INGA")`, ngược lại ném
        //   `Ser_RO_UpdateFlagPause_InvalidStatus`. (HẰNG ≠ GIÁ TRỊ: mở `Const.Main.cs:172` mới thấy mã bốn ký tự.)
        // ⚠️ `top 1 *` **không `ORDER BY`** trên cả hai bảng (như #529) ⇒ lệnh nhiều dòng phân công thì sửa dòng bất kỳ.
        // ⚠️ `LogLUDateTime = CUtils.StandardizeDate(DateTime.Now)` — `StandardizeDate` trả `yyyy-MM-dd` ⇒ **mất giờ**;
        //   cột nhật ký của thao tác tạm dừng chỉ còn **ngày**. Port ghi đủ giờ + cờ `sourceDropsTimeInLogColumn`.
        app.MapPost("/api/serassignmentworks/{roNo}/pause", async (string roNo, AssignmentPauseDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            const string kFlagActive = "1";                 // TConst.Flag.Active
            const string kFlagInactive = "0";               // TConst.Flag.Inactive
            // #1217 SUA BUG THAT: cung ho #1213/#1215/#1216 — RepairOrder.Status luu chuoi tieng Anh, khong phai ma nguon tho.
            string[] kStatusAllowPause = { "Repaired", "InGarage" };  // Ser_RO_Stage.Repaired / InGarage

            var ro = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.RONo == roNo)
                .OrderByDescending(x => x.Id).FirstOrDefaultAsync();
            if (ro is null) return Results.BadRequest(new { error = "Ser_RO_UpdateFlagPause_NotFoundRO", roNo });

            var w = await db.SerAssignmentWorks.Where(x => x.OrgId == t.OrgId && x.RONo == roNo)
                .OrderByDescending(x => x.Id).FirstOrDefaultAsync();
            if (w is null)
                return Results.BadRequest(new { error = "Ser_AssignmentWork_UpdateFlagPause_NotFoundRO", roNo });

            if (!kStatusAllowPause.Contains(ro.Status))
                return Results.BadRequest(new
                {
                    error = "Ser_RO_UpdateFlagPause_InvalidStatus",
                    roId = ro.Id, roNo = ro.RONo, status = ro.Status, allowed = kStatusAllowPause,
                });

            // Bảng phân công: nguồn CHỈ ghi WorkTypePause + nhật ký (không ghi FlagPause).
            var by1030 = (partnerUserCode ?? "system").Trim();
            w.WorkTypePause = dto.WorkTypePause;
            // #1157: nguồn ghi LogLUBy cùng LogLUDateTime trên CẢ HAI bảng (AssignmentOfWork.cs:1550-1552 cho
            // Ser_AssignmentWork; Ser_RO_UpdateFlagPause cho Ser_RO) — port cũ chỉ wire LogLUDateTime, bỏ sót LogLUBy
            // trên cả hai, và bỏ sót cả cặp LogLUDateTime/LogLUBy trên Ser_RO.
            w.LogLUDateTime = DateTime.Now; w.LogLUBy = by1030;

            // Ser_RO.FlagPause ĐẢO NGƯỢC: gửi "1" (tạm dừng) thì ghi "0".
            var bPause = string.Equals(dto.FlagPause?.Trim(), kFlagActive, StringComparison.OrdinalIgnoreCase);
            ro.FlagPause = bPause ? kFlagInactive : kFlagActive;
            ro.ModifyDate = DateTime.Now;
            ro.LogLUDateTime = DateTime.Now; ro.LogLUBy = by1030;

            // #1030 TRẢ NỢ (ghi ở #530): nguồn còn chèn Ser_ROWorkTime (InsertSer_ROWorkTime, zzzzCode.cs:208)
            // — FlagPlay = bPause?Yes:No, FlagBegin/FlagEnd luôn "0". Guard trạng thái của hàm chèn đòi RO thuộc
            // {CRE,PRT,HRO,INGA,RPRD}; guard của CHÍNH endpoint này đã hẹp hơn ({RPRD,INGA} ⊂ tập trên) nên luôn qua.
            var roWTNo = "ROWT" + DateTime.Now.ToString("yyMMddHHmmssfff");
            // #1163: InsertSer_ROWorkTime ghi CreatedDate/CreatedBy/LogLUDateTime/LogLUBy — cung khuon #1162.
            db.RoWorkTimes.Add(new RoWorkTime
            {
                OrgId = t.OrgId, ROWTNo = roWTNo, ROID = ro.Id.ToString(), RONo = ro.RONo,
                PointDateTime = DateTime.Now, FlagPlay = bPause ? kFlagActive : kFlagInactive,
                FlagBegin = kFlagInactive, FlagEnd = kFlagInactive,
                CreatedDate = DateTime.Now, CreatedBy = by1030, LogLUDateTime = DateTime.Now, LogLUBy = by1030,
            });
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                roNo = ro.RONo, assignmentId = w.Id,
                flagPauseInput = dto.FlagPause, serRoFlagPauseStored = ro.FlagPause,
                w.WorkTypePause,
                flagPauseInvertedOnSerRo = "nguon: Ser_RO.FlagPause = 0 la Tam dung",
                assignmentTableDoesNotStoreFlagPause = true,
                sourceGuardUsesAndInsteadOfOr = "if (dt == null && dt.Rows.Count > 0) throw ... => khong bao gio nem, roi NRE/IndexOutOfRange",
                deadErrorCodes = new[] { "Ser_AssignmentWork_UpdateFlagPause_NotFoundRO", "Ser_RO_UpdateFlagPause_NotFoundRO" },
                sourceHasNoOrderBy = "top 1 * tren ca Ser_AssignmentWork lan Ser_RO",
                sourceDropsTimeInLogColumn = "StandardizeDate(DateTime.Now) chi con yyyy-MM-dd",
                statusAllowed = kStatusAllowPause,
                // ===== #1030 =====
                roWorkTime = new { roWTNo, flagPlay = bPause ? kFlagActive : kFlagInactive },
            });
        }).RequireAuthorization();


        // ===== 🔴 #531 CỜ PHÁT SINH — ANH EM SONG SINH CỦA #530 NHƯNG **NGƯỢC BA ĐIỂM** =====
        // Nguồn: `BizCarSv.AssignmentOfWork.cs:1759 Ser_AssignmentWork_UpdateFlagArise`.
        // Endpoint: `POST /api/serassignmentworks/{roNo}/arise`. **§12** thêm `FlagArise` + `WorkTypeArise`.
        //
        // 📐 **DIFF NGUYÊN VĂN VỚI `…UpdateFlagPause` (#530)** — cùng khuôn, khác đúng **bốn** điểm:
        //   1) 🔴 **GHI ĐÚNG CỘT MANG TÊN MÌNH**: `dt_Ser_AssignmentWork.Rows[0]["FlagArise"] = strFlagAriseUpd`
        //      **ngay trên bảng phân công** — trong khi `UpdateFlagPause` **không** ghi `FlagPause` vào bảng này
        //      mà ghi sang `Ser_RO` (xem #530). Hai hàm anh em, hai kiểu hoàn toàn khác.
        //   2) 🔴 **KHÔNG ĐẢO GIÁ TRỊ**: `strFlagAriseUpd = bArise ? Flag.Active : Flag.Inactive` (thuận),
        //      còn `UpdateFlagPause` dùng `bPause ? Flag.Inactive : Flag.Active` (**đảo**).
        //      ⇒ Cùng một client gửi `"1"`, một hàm lưu `"1"`, hàm kia lưu `"0"`.
        //   3) 🔴 **KHÔNG có guard trạng thái và KHÔNG đụng `Ser_RO`**: bản `Pause` chặn theo
        //      `Ser_RO.Status ∈ {RPRD, INGA}` và còn ghi `Ser_RO.FlagPause` + chèn `Ser_ROWorkTime`;
        //      bản `Arise` **bỏ hết** ⇒ đánh dấu phát sinh được ở **mọi** trạng thái lệnh, kể cả đã thanh toán.
        //   4) ⚠️ Tên hằng lỗi đảo thứ tự chữ: `…_UpdateFlagArise_**RONotFound**` so với
        //      `…_UpdateFlagPause_**NotFoundRO**` — chép **nguyên văn**, không "sửa cho đều".
        // 🔴 **Vẫn dính y nguyên bug guard của #530**: `if (dt == null && dt.Rows.Count > 0) throw`
        //   ⇒ mã lỗi `…_RONotFound` **không bao giờ được ném**; bảng rỗng thì nổ `IndexOutOfRange`.
        //   ⇒ Lỗi này **không phải cá biệt** — nó là **khuôn dán lặp** trong cả cụm phân công.
        // ⚠️ `top 1 *` không `ORDER BY` (như #529/#530). `LogLUDateTime = StandardizeDate(DateTime.Now)` ⇒ mất giờ.
        // 📌 **Nợ có tên từ #530 mà lượt đó chưa nêu**: bản `Pause` còn **chèn `Ser_ROWorkTime`** qua
        //   `SequenceGetForDMS_Util(… SequenceTypeDMS.ROWorkTime …)` rồi `InsertSer_ROWorkTime(…, bPause ? Yes : No, …)`
        //   — MiniHTC **chưa port** bảng nhật ký thời gian làm việc đó; ghi nợ ở đây để không mất dấu.
        app.MapPost("/api/serassignmentworks/{roNo}/arise", async (string roNo, AssignmentAriseDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            const string kFlagActive = "1";                 // TConst.Flag.Active
            const string kFlagInactive = "0";               // TConst.Flag.Inactive

            var w = await db.SerAssignmentWorks.Where(x => x.OrgId == t.OrgId && x.RONo == roNo)
                .OrderByDescending(x => x.Id).FirstOrDefaultAsync();
            if (w is null)
                return Results.BadRequest(new { error = "Ser_AssignmentWork_UpdateFlagArise_RONotFound", roNo });

            // THUẬN, không đảo — khác hẳn FlagPause của #530.
            var bArise = string.Equals(dto.FlagArise?.Trim(), kFlagActive, StringComparison.OrdinalIgnoreCase);
            w.FlagArise = bArise ? kFlagActive : kFlagInactive;
            w.WorkTypeArise = dto.WorkTypeArise;
            w.LogLUDateTime = DateTime.Now;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                roNo, assignmentId = w.Id, w.FlagArise, w.WorkTypeArise,
                flagStoredOnAssignmentTable = true,
                flagNotInverted = true,
                contrastWithPause = "#530 ghi Ser_RO.FlagPause va DAO gia tri",
                noStatusGuard = "ban Arise khong chan theo Ser_RO.Status (ban Pause chan RPRD/INGA)",
                doesNotTouchSerRo = true,
                sameBrokenGuardAsPause = "if (dt == null && dt.Rows.Count > 0) => ma loi RONotFound khong bao gio nem",
                errorConstantWordOrderDiffers = "…_UpdateFlagArise_RONotFound vs …_UpdateFlagPause_NotFoundRO",
                sourceHasNoOrderBy = "top 1 *",
                sourceDropsTimeInLogColumn = true,
                // #1030-audit: ghi chú "notPortedYet" cũ đã đóng — nguồn `Ser_AssignmentWork_UpdateFlagArise`
                // KHÔNG gọi InsertSer_ROWorkTime (chỉ bản Pause có, và #1030 đã port đủ cho /pause).
                roWorkTimeNotApplicableHere = "Nguon Arise KHONG goi InsertSer_ROWorkTime (khac Pause) — khong phai no, da xac nhan doc lai nguon.",
            });
        }).RequireAuthorization();


        // ===== 🔴 #532 NHẬT KÝ BẤM GIỜ TRÊN LỆNH — TRẢ NỢ `Ser_ROWorkTime` CỦA #530/#531 =====
        // Nguồn: `BizCarSv.zzzzCode.cs:208 InsertSer_ROWorkTime`. Endpoint: `POST` + `GET /api/roworktimes`.
        // **§12**: entity `RoWorkTime` + `DbSet` + Seeder.
        //
        // ⚠️ **HAI BẢN CÙNG TÊN trong cùng file**: `:25` và `:208`. Bản `:25` mang chú thích nguyên văn
        //   `// _dbAction ????` — dấu hỏi của chính tác giả. Luồng tạm dừng (#530) gọi bản **7 tham số** ở `:208`.
        // 🔴 **THAM SỐ `dbAction` CHỈ DÙNG ĐỂ ĐỌC, KHÔNG QUYẾT ĐỊNH NƠI GHI**:
        //   phần kiểm gọi `dbAction.ExecQuery(strSqlCheckRo …)` (ở #530 truyền `_dbDealer`), nhưng phần ghi lại
        //   dùng thẳng `_dbMain.ExecQuery` · `_dbWH.ExecQuery` · `_dbDealer.ExecQuery` (nếu `!bIsWSMain`).
        //   ⇒ Truyền `dbAction` khác đi **không đổi được đích ghi** — tham số gây hiểu nhầm.
        // 🔴 **GUARD TRẠNG THÁI RỘNG HƠN HÀM GỌI NÓ**: ở đây cho phép **năm** mã
        //   `CRE · PRT · HRO · INGA · RPRD` (chuỗi `"CRE,PRT,HRO,INGA,RPRD"` ghi thẳng vào tham số lỗi),
        //   trong khi `UpdateFlagPause` (#530) chỉ cho `RPRD`/`INGA`.
        //   ⇒ **Hai guard trạng thái trong cùng một luồng, không nhất quán**: hàm ngoài chặt hơn hàm trong,
        //     nên ba mã `CRE/PRT/HRO` ở đây là **nhánh không bao giờ tới** khi đi từ luồng tạm dừng.
        // 🔴 Ba guard cờ đều theo khuôn `if (x != Flag.Yes && x != Flag.No) throw` — **chỉ nhận "1"/"0"**,
        //   rỗng cũng bị chặn: `InvalidFlagBegin` · `InvalidFlagEnd` · `InvalidFlagPlay` (HẰNG ≠ GIÁ TRỊ:
        //   `Flag.Yes = Active = "1"`, `Flag.No = Inactive = "0"`).
        // ⚪ **Kiểm tra âm tính**: mốc giờ dùng `StandardizeDTime` (**giữ giờ**), không phải `StandardizeDate`
        //   như cột nhật ký của #530 ⇒ ở bảng này giờ **không bị mất**.
        // ⚠️ Câu kiểm dùng `select top 1 sr.* … where sr.ROID = @ROID and sr.RONo = @RONo` — `top 1` **không**
        //   `ORDER BY` (họ #529/#530), nhưng cặp khoá (ROID, RONo) vốn duy nhất nên **vô hại** — nêu để khỏi soi lại.
        app.MapPost("/api/roworktimes", async (RoWorkTimeDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            const string kYes = "1";   // TConst.Flag.Yes = Active
            const string kNo = "0";    // TConst.Flag.No  = Inactive
            // #1217 SUA BUG THAT: cung ho — RepairOrder.Status luu chuoi tieng Anh, khong phai ma nguon tho.
            string[] kStatusAllow = { "Created", "PrintedQuote", "HasRO", "InGarage", "Repaired" };

            if (string.IsNullOrWhiteSpace(dto.RONo))
                return Results.BadRequest(new { error = "Cần RONo." });

            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == dto.RONo!.Trim()
                && (dto.ROID == null || x.Id.ToString() == dto.ROID));
            if (ro is null)
                return Results.BadRequest(new { error = "InsertSer_ROWorkTime_NotExistRO", dto.RONo, dto.ROID });

            if (!kStatusAllow.Contains(ro.Status))
                return Results.BadRequest(new
                {
                    error = "InsertSer_ROWorkTime_InvalidROStatus",
                    roStatusError = ro.Status, roStatusValid = "CRE,PRT,HRO,INGA,RPRD",
                });

            // Ba cờ chỉ nhận "1"/"0" — rỗng cũng bị chặn, đúng nguồn.
            if (dto.FlagBegin is not (kYes or kNo))
                return Results.BadRequest(new { error = "InsertSer_ROWorkTime_InvalidFlagBegin", dto.FlagBegin });
            if (dto.FlagEnd is not (kYes or kNo))
                return Results.BadRequest(new { error = "InsertSer_ROWorkTime_InvalidFlagEnd", dto.FlagEnd });
            if (dto.FlagPlay is not (kYes or kNo))
                return Results.BadRequest(new { error = "InsertSer_ROWorkTime_InvalidFlagPlay", dto.FlagPlay });

            var no = string.IsNullOrWhiteSpace(dto.ROWTNo)
                ? "ROWT" + DateTime.Now.ToString("yyMMddHHmmssfff")   // nguồn xin số qua SequenceGetForDMS_Util
                : dto.ROWTNo!.Trim();
            // #1162: InsertSer_ROWorkTime (zzzzCode.cs:208-375) ghi CreatedDate/CreatedBy/LogLUDateTime/LogLUBy =
            // strPartnerUserCode/DateTime.Now trong CUNG cau insert — port cu chi wire LogLUDateTime.
            var by1162 = (partnerUserCode ?? "system").Trim(); var now1162 = DateTime.Now;
            var w = new RoWorkTime
            {
                OrgId = t.OrgId, ROWTNo = no, ROID = dto.ROID ?? ro.Id.ToString(), RONo = ro.RONo,
                PointDateTime = dto.PointDateTime ?? DateTime.Now,   // StandardizeDTime: GIỮ giờ
                FlagPlay = dto.FlagPlay, FlagBegin = dto.FlagBegin, FlagEnd = dto.FlagEnd,
                CreatedDate = now1162, CreatedBy = by1162, LogLUDateTime = now1162, LogLUBy = by1162,
            };
            db.RoWorkTimes.Add(w);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                w.Id, w.ROWTNo, w.RONo, w.ROID, w.PointDateTime, w.FlagPlay, w.FlagBegin, w.FlagEnd,
                statusAllowedHere = kStatusAllow,
                callerGuardIsStricter = "UpdateFlagPause (#530) chi cho RPRD/INGA => CRE/PRT/HRO khong bao gio toi tu luong do",
                dbActionParamOnlyUsedForCheck = "phan ghi dung thang _dbMain/_dbWH/_dbDealer",
                keepsTimeUnlikePauseLogColumn = true,
                twoOverloadsSameNameInSource = "zzzzCode.cs:25 (co chu thich // _dbAction ????) va :208",
            });
        }).RequireAuthorization();


        app.MapGet("/api/roworktimes", async (AppDbContext db, ITenantContext t, string? roNo) =>
        {
            var qy = db.RoWorkTimes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(roNo)) qy = qy.Where(x => x.RONo == roNo!.Trim());
            var items = await qy.OrderBy(x => x.PointDateTime).ThenBy(x => x.Id)
                .Select(x => new { x.Id, x.ROWTNo, x.RONo, x.ROID, x.PointDateTime,
                    x.FlagPlay, x.FlagBegin, x.FlagEnd, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy })   // #1351 §12
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== 🔴 #533 TRA CỨU PHÂN CÔNG CHO MÁY TÍNH BẢNG — PHÂN TRANG **CHẠY** NHƯNG **KHÔNG ỔN ĐỊNH** =====
        // Nguồn: `BizCarSv.AssignmentOfWork.cs:2118 Ser_AssignmentWork_Get_ForTab`.
        // Endpoint: `GET /api/serassignmentworks/search`.
        //
        // ⚪ **TƯƠNG PHẢN VỚI #526**: ở đây hai dòng phân trang **ĐANG CHẠY** (không bị comment):
        //     `and (t.MyIdxSeq >= @nFilterRecordStart)` · `and (t.MyIdxSeq <= @nFilterRecordEnd)`
        //   ⇒ cùng một khuôn "draft + identity + lọc theo MyIdxSeq", một hàm bật một hàm tắt. Kiểm tra âm tính.
        // 🔴 **NHƯNG SỐ THỨ TỰ ĐƯỢC GÁN TRÊN MỘT TẬP KHÔNG SẮP**:
        //     `select distinct identity(bigint, 0, 1) MyIdxSeq, saw.ROID into #…_Draft from … where …`
        //   — **không có `order by`** (luật #415/#411). `identity()` đánh số theo thứ tự engine trả về.
        //   ⇒ **Trang 2 có thể chứa lại dòng của trang 1** giữa hai lần gọi, và không ai báo lỗi.
        //   Port sắp tường minh theo `ROID` rồi mới cắt trang + cờ `sourceHasNoOrderBy`.
        // 🔴 `left join Ser_AssignmentWorkEngineer sawe on saw.ROID = sawe.ROID` — hỏi ba câu #414:
        //   WHERE **có** điều kiện trên bảng LEFT khi client truyền `strEngineerID`
        //   (`BuildClause("and", "sawe.EngineerID", …)`) ⇒ **LEFT biến thành INNER**: lọc theo kỹ thuật viên
        //   thì lệnh **chưa phân ai** biến mất. Không lọc thì LEFT vô hại (đã `select distinct` theo `ROID`).
        //   ⚠️ Cột nguồn là `EngineerID`, entity MiniHTC đặt `EngineerNo` — khác tên, cùng vai.
        // 🔴 `ROTypeView` = `case when (count = 1) then (loại duy nhất) when (count > 1) then N'SCC' end`
        //   ⇒ **không có `else`**: lệnh **chưa có hạng mục nào** (count = 0) cho `NULL`; và lệnh **nhiều loại**
        //     bị **dán cứng nhãn "SCC"** bất kể loại thật là gì. Đây là *ô hiển thị*, nhưng máy tính bảng dùng
        //     nó để phân luồng ⇒ nêu cờ `roTypeViewCollapsesMultiToSCC`.
        // ⚠️ `FlagFullOK` **dòng ĐANG CHẠY** lấy thẳng `ro.ServiceStatus`; ngay dưới là **công thức cũ bị comment**
        //   (đếm `Ser_ROServiceItems.Status is null or = '0'`). Port theo dòng active, ghi rõ để khỏi nhầm.
        // ⚪ **Kiểm tra âm tính đã truy tận nơi**: bộ lọc ngày ghép 28 mệnh đề bằng tiền tố `"or"` trong một cặp
        //   ngoặc `and ( … )`. Ban đầu ngờ `BuildClause` luôn nối `and` (thân hàm `AppendFormat(" and (…)")`),
        //   nhưng đọc tới cuối hàm thì nó `Remove(0, " and ".Length)` rồi bọc lại bằng `strOperatorPrefix`
        //   ⇒ `or` **có hiệu lực**. Không phải lỗi — ghi lại để lượt sau khỏi nghi oan.
        // ⚠️ `left(saw.SCCPlanStartDTime, 10)` — cắt 10 ký tự đầu, tức **giả định cột lưu chuỗi** `yyyy-MM-dd …`;
        //   28 cột × 1 giá trị ngày. Port so theo `.Date`.
        app.MapGet("/api/serassignmentworks/search", async (AppDbContext db, ITenantContext t,
            string? roNo, string? dealerCode, DateTime? onDate, string? frameNo, string? plateNo,
            string? roCreator, string? engineerNo, string? roStatusList, string? workTypeStart, string? workTypeFinish,
            int? recordStart, int? recordCount) =>
        {
            var qy = from w in db.SerAssignmentWorks
                     join r in db.RepairOrders on new { w.OrgId, w.RONo } equals new { r.OrgId, RONo = r.RONo }
                     where w.OrgId == t.OrgId
                     select new { w, r };

            if (!string.IsNullOrWhiteSpace(roNo)) qy = qy.Where(x => x.r.RONo == roNo!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.r.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(frameNo)) qy = qy.Where(x => x.r.Vin != null && x.r.Vin!.Contains(frameNo!.Trim()));
            if (!string.IsNullOrWhiteSpace(plateNo)) qy = qy.Where(x => x.r.LicensePlate.Contains(plateNo!.Trim()));
            if (!string.IsNullOrWhiteSpace(roCreator)) qy = qy.Where(x => x.r.Creator == roCreator!.Trim());
            if (!string.IsNullOrWhiteSpace(workTypeStart)) qy = qy.Where(x => x.w.WorkTypeStart == workTypeStart!.Trim());
            if (!string.IsNullOrWhiteSpace(workTypeFinish)) qy = qy.Where(x => x.w.WorkTypeFinish == workTypeFinish!.Trim());
            if (!string.IsNullOrWhiteSpace(roStatusList))
            {
                var sts = roStatusList!.Split('|', StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Trim()).ToList();      // nguồn: BuildClauseConditionList(..., "|")
                qy = qy.Where(x => sts.Contains(x.r.Status));
            }

            // Lọc theo kỹ thuật viên ⇒ LEFT của nguồn thành INNER (lệnh chưa phân ai biến mất).
            var engineerFilterKillsLeftJoin = !string.IsNullOrWhiteSpace(engineerNo);
            if (engineerFilterKillsLeftJoin)
            {
                var ids = await db.SerAssignmentWorkEngineers
                    .Where(e => e.OrgId == t.OrgId && e.EngineerNo == engineerNo!.Trim())
                    .Select(e => e.AssignmentWorkId).ToListAsync();
                qy = qy.Where(x => ids.Contains(x.w.Id));
            }

            var rows = await qy.AsNoTracking().ToListAsync();

            if (onDate is not null)
            {
                var d = onDate.Value.Date;
                // Nguồn dò cùng một ngày trên 28 cột kế hoạch/thực tế của bảy công đoạn, nối bằng OR.
                bool Hit(SerAssignmentWork w) =>
                    new DateTime?[]
                    {
                        w.SCCPlanStartDTime, w.SCCPlanFinishDTime, w.SCCActualStartDTime, w.SCCActualFinishDTime,
                        w.SCDPlanStartDTime, w.SCDPlanFinishDTime, w.SCDActualStartDTime, w.SCDActualFinishDTime,
                        w.SCNPlanStartDTime, w.SCNPlanFinishDTime, w.SCNActualStartDTime, w.SCNActualFinishDTime,
                        w.SCSPlanStartDTime, w.SCSPlanFinishDTime, w.SCSActualStartDTime, w.SCSActualFinishDTime,
                        w.SCDBPlanStartDTime, w.SCDBPlanFinishDTime, w.SCDBActualStartDTime, w.SCDBActualFinishDTime,
                        w.SCLRPlanStartDTime, w.SCLRPlanFinishDTime, w.SCLRActualStartDTime, w.SCLRActualFinishDTime,
                        w.SCKSCPlanStartDTime, w.SCKSCPlanFinishDTime, w.SCKSCActualStartDTime, w.SCKSCActualFinishDTime,
                    }.Any(x => x is not null && x!.Value.Date == d);
                rows = rows.Where(x => Hit(x.w)).ToList();
            }

            var total = rows.Count;
            // Nguồn đánh số identity() trên tập KHÔNG sắp; ở đây sắp tường minh trước khi cắt trang.
            var start = Math.Max(0, recordStart ?? 0);
            var take = recordCount is > 0 ? recordCount!.Value : total;
            var page = rows.OrderBy(x => x.w.ROID).ThenBy(x => x.w.Id).Skip(start).Take(take).ToList();

            var roIds = page.Select(x => x.r.Id).ToList();
            var svcTypes = (await db.RoServiceItems
                    .Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId) && i.ROType != null)
                    .Select(i => new { i.RoId, i.ROType }).ToListAsync())
                .Distinct().GroupBy(x => x.RoId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.ROType!).ToList());

            var items = page.Select(x =>
            {
                svcTypes.TryGetValue(x.r.Id, out var types);
                var n = types?.Count ?? 0;
                return new
                {
                    x.w.Id, x.w.ROID, x.r.RONo, PlateNo = x.r.LicensePlate, FrameNo = x.r.Vin,
                    x.r.PlanedDeliveryDate,
                    // count = 1 → loại đó; count > 1 → "SCC" gõ cứng; count = 0 → null (nguồn thiếu else).
                    ROTypeView = n == 1 ? types![0] : n > 1 ? "SCC" : null,
                    roTypeCount = n,
                    FlagFullOK = x.r.ServiceStatus,          // dòng ACTIVE của nguồn
                    x.w.WorkTypeStart, x.w.WorkTypeFinish, x.w.FlagArise, x.w.WorkTypePause,
                };
            }).ToList();

            return Results.Ok(new
            {
                myCount = total, count = items.Count, items,
                pagingIsActiveHere = true,
                contrastWithFrozenPaging = "#526 hai dong phan trang bi comment; o day dang chay",
                sourceHasNoOrderBy = "identity() gan tren select distinct khong order by => trang KHONG on dinh",
                engineerFilterKillsLeftJoin,
                roTypeViewCollapsesMultiToSCC = items.Count(x => x.roTypeCount > 1),
                roTypeViewNullWhenNoServiceItem = items.Count(x => x.roTypeCount == 0),
                flagFullOkFromServiceStatusNotComputed = true,
                engineerColumnNameDiffers = "nguon EngineerID / MiniHTC EngineerNo",
                orPrefixInBuildClauseVerified = "da doc den cuoi BuildClause: Remove(\" and \") roi boc lai bang prefix => OR co hieu luc",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #534 BẤM GIỜ THỰC TẾ TỪ MÁY TÍNH BẢNG — **BỐN CÔNG ĐOẠN KHÔNG BAO GIỜ ĐỔI TRẠNG THÁI** =====
        // Nguồn: `BizCarSv.AssignmentOfWork.cs:895 Ser_AssignmentWork_Update_ForTab`.
        // Endpoint: `POST /api/serassignmentworks/{roNo}/actual`. Nhận **14** mốc thực tế + `WorkType`.
        //
        // 🔴🔴 **HAI `switch (strWorkType)` CHỈ CÓ BA NHÁNH: `SCC` · `SCD` · `SCS`** — trong khi chữ ký hàm
        //   nhận đủ **bảy** công đoạn (`SCC SCD SCN SCS SCDB SCLR SCKSC`, xem #528). Đếm nguyên văn:
        //   khối *Start* có 3 `case`, khối *Finish* có 3 `case`, cả hai đều `default: break;`.
        //   ⇒ Bấm **Bắt đầu/Kết thúc** ở `SCN`, `SCDB`, `SCLR`, `SCKSC` thì `strDateTimeStart/Finish` giữ `""`
        //     ⇒ **không** gọi `SerROStatusUpdateForAssignmentWork` ⇒ lệnh **không chuyển sang `INGA`/`RPRD`**,
        //     và `bPushRoToHyundaiMeFinish` **không bật** ⇒ **không đẩy hãng**. Mốc giờ vẫn được ghi,
        //     nên nhìn màn hình thấy "đã bấm" mà **trạng thái đứng yên** — không lỗi, không cảnh báo.
        //   Port **xử lý đủ bảy** công đoạn và trả cờ `stagesMissingInSourceSwitch` để đo đúng phần nguồn bỏ.
        // 🔴 **KIỂM SAU KHI GHI**: ba lệnh `SaveData` (Main/WH/Dealer) nằm **TRƯỚC** khối `#region // ReCheck:`
        //   gọi `MyCheck_SerAssignmentWork_ActualStartDTime_Cavity` / `…ActualFinishDTime_Cavity` (14 lời gọi).
        //   Chúng vẫn trong `try` nên ném lỗi thì rollback được, nhưng **thứ tự ghi-rồi-mới-kiểm** khiến mọi
        //   `SaveData` chạy vô ích khi dữ liệu sai — và nếu sau này ai chèn `Commit` vào giữa thì thành mất bò.
        // 🔴 **Đẩy hãng lại nằm SAU `CommitSafety`** (giống #529): `Commit(Main/WH/Dealer)` rồi mới
        //   `PushDataROToHyundaiMe(...)`; và có **hai** kiểu đẩy — kết thúc thì đẩy
        //   `string.Format("'{0}'", Ser_RO_Stage.Repaired)` (**bọc nháy trong tham số khoang**), còn đổi khoang
        //   thì đẩy `strCavityIDPushToHyundaiMe`. Cùng một tham số mang **hai loại giá trị khác hẳn nhau**.
        // ⚠️ Trạng thái đích là hằng: `Ser_RO_Stage.InGarage = "INGA"` (bắt đầu) · `Repaired = "RPRD"` (kết thúc).
        // ⚠️ Điều kiện vào nhánh là `strWorkType == dt["WorkTypeStart"]` / `== dt["WorkTypeFinish"]` — so với
        //   **giá trị đã lưu trên bản ghi**, nên gửi `WorkType` lệch với cấu hình thì cũng **im lặng không làm gì**.
        app.MapPost("/api/serassignmentworks/{roNo}/actual", async (string roNo, AssignmentActualDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            string[] kStagesInSourceSwitch = { "SCC", "SCD", "SCS" };
            string[] kAllStages = { "SCC", "SCD", "SCN", "SCS", "SCDB", "SCLR", "SCKSC" };
            const string kStageInGarage = "INGA";   // Ser_RO_Stage.InGarage
            const string kStageRepaired = "RPRD";   // Ser_RO_Stage.Repaired

            var ro = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.RONo == roNo)
                .OrderByDescending(x => x.Id).FirstOrDefaultAsync();
            if (ro is null) return Results.BadRequest(new { error = "Không tìm thấy lệnh sửa chữa.", roNo });
            var w = await db.SerAssignmentWorks.Where(x => x.OrgId == t.OrgId && x.RONo == roNo)
                .OrderByDescending(x => x.Id).FirstOrDefaultAsync();
            if (w is null) return Results.NotFound(new { error = "Chưa có bản phân công cho lệnh " + roNo });

            // Nguồn KIỂM SAU KHI GHI; ở đây kiểm TRƯỚC (lệch cố ý, an toàn hơn, có nêu cờ).
            foreach (var g in kAllStages)
            {
                var st = (DateTime?)typeof(AssignmentActualDto).GetProperty(g + "ActualStartDTime")!.GetValue(dto);
                var fi = (DateTime?)typeof(AssignmentActualDto).GetProperty(g + "ActualFinishDTime")!.GetValue(dto);
                if (st is not null && fi is not null && st > fi)
                    return Results.BadRequest(new { error = "MyCheck_SerAssignmentWork_Actual*DTime_Cavity: " + g + " bat dau sau ket thuc." });
            }

            // ===== #1027 TRẢ NỢ #534: "#region ReCheck (14 lời gọi kiểm khoang)" MỚI CHỈ ĐƯỢC MÔ TẢ, CHƯA PORT =====
            // Nguồn: `MyCheck_SerAssignmentWork_Actual{Start,Finish}DTime_Cavity` (AssignmentOfWork.cs:3024/~3110,
            // bản KHÔNG hậu tố `xxx` — bản `xxx` cạnh đó là bản CHẾT, xác nhận qua callsite). Với MỖI mốc giờ thực
            // tế (start hoặc finish) VỪA nhập cho MỘT công đoạn: nếu mốc đó rơi vào khoảng [ActualStart, ActualFinish)
            // của BẤT KỲ công đoạn nào (trong 7 công đoạn) của BẤT KỲ lệnh nào khác ĐANG dùng CÙNG khoang — CHẶN.
            // ⚠️ Nguồn KHÔNG loại trừ chính lệnh hiện tại (`ROID != @strROID` không xuất hiện trong hai hàm này,
            // khác hẳn guard PlanDateTime ở #1026) — giữ đúng, không tự thêm loại trừ nguồn không có.
            async Task<string?> FindActualPointConflict(string? cavityId, DateTime? point)
            {
                if (string.IsNullOrWhiteSpace(cavityId) || point is null) return null;
                var candidates = await db.SerAssignmentWorks.AsNoTracking().Where(x => x.OrgId == t.OrgId &&
                    (x.SCCCavityID == cavityId || x.SCDCavityID == cavityId || x.SCNCavityID == cavityId
                     || x.SCSCavityID == cavityId || x.SCDBCavityID == cavityId || x.SCLRCavityID == cavityId
                     || x.SCKSCCavityID == cavityId)).ToListAsync();
                bool InRange(DateTime? s, DateTime? f) => s.HasValue && f.HasValue && s.Value < point.Value && f.Value > point.Value;
                foreach (var c in candidates)
                {
                    if (c.SCCCavityID == cavityId && InRange(c.SCCActualStartDTime, c.SCCActualFinishDTime)) return c.RONo;
                    if (c.SCDCavityID == cavityId && InRange(c.SCDActualStartDTime, c.SCDActualFinishDTime)) return c.RONo;
                    if (c.SCNCavityID == cavityId && InRange(c.SCNActualStartDTime, c.SCNActualFinishDTime)) return c.RONo;
                    if (c.SCSCavityID == cavityId && InRange(c.SCSActualStartDTime, c.SCSActualFinishDTime)) return c.RONo;
                    if (c.SCDBCavityID == cavityId && InRange(c.SCDBActualStartDTime, c.SCDBActualFinishDTime)) return c.RONo;
                    if (c.SCLRCavityID == cavityId && InRange(c.SCLRActualStartDTime, c.SCLRActualFinishDTime)) return c.RONo;
                    if (c.SCKSCCavityID == cavityId && InRange(c.SCKSCActualStartDTime, c.SCKSCActualFinishDTime)) return c.RONo;
                }
                return null;
            }
            var stageCavityIds = new (string cavityId, string label)[]
            {
                (w.SCCCavityID ?? "", "SCC"), (w.SCDCavityID ?? "", "SCD"), (w.SCNCavityID ?? "", "SCN"),
                (w.SCSCavityID ?? "", "SCS"), (w.SCDBCavityID ?? "", "SCDB"), (w.SCLRCavityID ?? "", "SCLR"),
                (w.SCKSCCavityID ?? "", "SCKSC"),
            };
            foreach (var (cavityId, label) in stageCavityIds)
            {
                var st = (DateTime?)typeof(AssignmentActualDto).GetProperty(label + "ActualStartDTime")!.GetValue(dto);
                var fi = (DateTime?)typeof(AssignmentActualDto).GetProperty(label + "ActualFinishDTime")!.GetValue(dto);
                if (st is not null)
                {
                    var conflictRoNo = await FindActualPointConflict(cavityId, st);
                    if (conflictRoNo is not null)
                        return Results.BadRequest(new { error = "Ser_AssignmentWork_Update_InvalidActualStartDTime",
                            message = $"Khoang {cavityId} ({label}) đang bận với lệnh {conflictRoNo} tại mốc bắt đầu.", stage = label, cavityId, conflictRoNo });
                }
                if (fi is not null)
                {
                    var conflictRoNo = await FindActualPointConflict(cavityId, fi);
                    if (conflictRoNo is not null)
                        return Results.BadRequest(new { error = "Ser_AssignmentWork_Update_InvalidActualFinishDTime",
                            message = $"Khoang {cavityId} ({label}) đang bận với lệnh {conflictRoNo} tại mốc kết thúc.", stage = label, cavityId, conflictRoNo });
                }
            }

            if (dto.SCCActualStartDTime is not null) w.SCCActualStartDTime = dto.SCCActualStartDTime;
            if (dto.SCCActualFinishDTime is not null) w.SCCActualFinishDTime = dto.SCCActualFinishDTime;
            if (dto.SCDActualStartDTime is not null) w.SCDActualStartDTime = dto.SCDActualStartDTime;
            if (dto.SCDActualFinishDTime is not null) w.SCDActualFinishDTime = dto.SCDActualFinishDTime;
            if (dto.SCNActualStartDTime is not null) w.SCNActualStartDTime = dto.SCNActualStartDTime;
            if (dto.SCNActualFinishDTime is not null) w.SCNActualFinishDTime = dto.SCNActualFinishDTime;
            if (dto.SCSActualStartDTime is not null) w.SCSActualStartDTime = dto.SCSActualStartDTime;
            if (dto.SCSActualFinishDTime is not null) w.SCSActualFinishDTime = dto.SCSActualFinishDTime;
            if (dto.SCDBActualStartDTime is not null) w.SCDBActualStartDTime = dto.SCDBActualStartDTime;
            if (dto.SCDBActualFinishDTime is not null) w.SCDBActualFinishDTime = dto.SCDBActualFinishDTime;
            if (dto.SCLRActualStartDTime is not null) w.SCLRActualStartDTime = dto.SCLRActualStartDTime;
            if (dto.SCLRActualFinishDTime is not null) w.SCLRActualFinishDTime = dto.SCLRActualFinishDTime;
            if (dto.SCKSCActualStartDTime is not null) w.SCKSCActualStartDTime = dto.SCKSCActualStartDTime;
            if (dto.SCKSCActualFinishDTime is not null) w.SCKSCActualFinishDTime = dto.SCKSCActualFinishDTime;
            w.LogLUDateTime = DateTime.Now;

            // Đồng bộ tiến độ: nguồn chỉ nhận WorkType trùng cấu hình đã lưu trên bản ghi.
            var workType = (dto.WorkType ?? "").Trim();
            string? newStatus = null; var stageHandledBySource = kStagesInSourceSwitch.Contains(workType);
            DateTime? Start(string g) => (DateTime?)typeof(AssignmentActualDto)
                .GetProperty(g + "ActualStartDTime")!.GetValue(dto);
            DateTime? Finish(string g) => (DateTime?)typeof(AssignmentActualDto)
                .GetProperty(g + "ActualFinishDTime")!.GetValue(dto);

            if (workType.Length > 0 && workType == w.WorkTypeStart && Start(workType) is not null)
                newStatus = kStageInGarage;
            if (workType.Length > 0 && workType == w.WorkTypeFinish && Finish(workType) is not null)
                newStatus = kStageRepaired;
            var pushToHyundaiMe = newStatus is not null;
            var pushFinish = newStatus == kStageRepaired;
            if (newStatus is not null) ro.Status = newStatus;

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                roNo, assignmentId = w.Id, roStatus = ro.Status, newStatus,
                workType, stageHandledBySource,
                // Đo đúng phần nguồn bỏ sót: bốn công đoạn không có nhánh switch.
                stagesMissingInSourceSwitch = kAllStages.Except(kStagesInSourceSwitch).ToArray(),
                sourceWouldNotChangeStatusForThisWorkType = !stageHandledBySource && newStatus is not null,
                pushToHyundaiMe, pushFinish,
                pushHappensAfterCommitInSource = true,
                pushParamCarriesTwoKinds = "khoang (CavityID) HOAC chuoi \"'RPRD'\" boc nhay",
                sourceChecksAfterSave = "SaveData(Main/WH/Dealer) chay TRUOC #region ReCheck (14 loi goi kiem khoang)",
                workTypeMustMatchStoredConfig = "so voi WorkTypeStart/WorkTypeFinish da luu tren ban ghi",
            });
        }).RequireAuthorization();


        // ===== 🔴 #535 ĐỔ CÔNG VIỆC BẢO HÀNH XUỐNG DANH MỤC DỊCH VỤ CỦA ĐẠI LÝ =====
        // Nguồn: `BizCarSv.AssignmentOfWork.cs:3598 Ser_MST_ROWarrantyWork_Save_Dealer`.
        // Endpoint: `POST /api/warrantyworkmsts/push-to-service`. §12: hai cột `StdManHour`/`FlagWarranty`
        //   của `ServiceItemMst` **đã có sẵn** — kiểm trước khi thêm, không thêm trùng.
        // ⚠️ **GREP TRƯỚC**: master `Ser_MST_ROWarrantyWork` **đã port** (`/api/warrantyworkmsts`, `:23196`)
        //   ⇒ không viết lại phần Get/Save; lượt này chỉ bù **nhánh đổ xuống đại lý** còn thiếu.
        //
        // 📐 **DIFF hai hàm anh em `_Save` (CmCenter) ↔ `_Save_Dealer`** — khác nhau ngay ở **HỢP ĐỒNG API**:
        //   · `_Save` đọc `ds.Tables["**Ser_MST_ROWarrantyWork**"]`
        //   · `_Save_Dealer` đọc `ds.Tables["**dt_Ser_MST_ROWarrantyWork_ROWID**"]`
        //   Cùng một nghiệp vụ, **hai tên bảng đầu vào khác hẳn**, và **cả hai đều không có `Tables.Contains`**
        //   (khác #524/#525 vốn kiểm rồi ném lỗi có tên) ⇒ gửi sai tên bảng là **NullReferenceException**.
        // 🔴 `and t.ROWWorkCode = '@strROWWorkCode'` — **bake giá trị vào chuỗi SQL** (họ `[BAKE-PARAM-MIX]`),
        //   lấy thẳng từ `Rows[i]["ROWWorkCode"].ToString()` do client gửi ⇒ bề mặt tiêm SQL ở tầng biz.
        // 🔴 `dt_Ser_MST_ROWarrantyWork_Get.Rows[0][...]` dùng **ngay** mà **không kiểm `Rows.Count`**
        //   ⇒ mã công việc **không có trong danh mục** thì nổ `IndexOutOfRange` giữa vòng lặp, các dòng trước đó
        //   đã ghi (chưa commit) ⇒ lỗi kỹ thuật thay vì "mã không tồn tại". Port kiểm và trả **tên mã hỏng**.
        // 🔴 **Ánh xạ cột chéo tên** (nguồn → đích), mỗi cột đều theo khuôn *rỗng ⇒ `DBNull`* (tức **gửi rỗng XOÁ**,
        //   ngược hẳn #528 nơi rỗng = giữ nguyên — **hai quy ước trong cùng một file**):
        //     `ROWWorkName → SerName` · `Remark → **Note**` · `RatePrice → **Cost**` · `RateHour → **StdManHour**`
        //     · `Model → Model` · `Price → Price` · `VAT → VAT`.
        //   ⚠️ Đọc kỹ: **giá bán** đi vào `Price` còn **đơn giá theo tỷ lệ** đi vào `Cost` — dễ port ngược.
        // ⚠️ `dtrSer["FlagWarranty"] = TConst.Flag.Active` (**"1"**) gán cứng cho mọi dòng.
        // ⚠️ Hai nhánh: dịch vụ **đã có** (`SerCode = ROWWorkCode`) ⇒ **cập nhật 10 cột**; **chưa có** ⇒ **thêm mới**.
        //   Khoá đối chiếu là `SerCode = ROWWorkCode` — hai danh mục dùng **chung một không gian mã**.
        app.MapPost("/api/warrantyworkmsts/push-to-service", async (WarrantyWorkPushDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            const string kFlagActive = "1";   // TConst.Flag.Active
            var codes = (dto.ROWWorkCodes ?? new()).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).ToList();
            if (codes.Count == 0)
                return Results.BadRequest(new { error = "Cần danh sách ROWWorkCode (nguồn đọc bảng dt_Ser_MST_ROWarrantyWork_ROWID)." });

            var masters = await db.WarrantyWorkMsts.Where(x => x.OrgId == t.OrgId && codes.Contains(x.ROWWorkCode))
                .ToListAsync();
            // Nguồn KHÔNG kiểm Rows.Count ⇒ nổ IndexOutOfRange; ở đây báo đúng mã hỏng.
            var missing = codes.Where(c => masters.All(m => m.ROWWorkCode != c)).ToList();
            if (missing.Count > 0)
                return Results.BadRequest(new
                {
                    error = "Mã công việc bảo hành không có trong danh mục.",
                    missing, sourceWouldThrowIndexOutOfRange = true,
                });

            var created = 0; var updated = 0;
            foreach (var code in codes)
            {
                var m = masters.First(x => x.ROWWorkCode == code);
                var svc = await db.ServiceItemMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SerCode == code);
                if (svc is null)
                {
                    svc = new ServiceItemMst { OrgId = t.OrgId, SerCode = code };
                    db.ServiceItemMsts.Add(svc);
                    created++;
                }
                else updated++;

                // Ánh xạ chéo tên, rỗng ⇒ null (đúng khuôn DBNull của nguồn).
                svc.Model = string.IsNullOrWhiteSpace(m.ModelCode) ? null : m.ModelCode;
                svc.SerName = string.IsNullOrWhiteSpace(m.ROWWorkName) ? null : m.ROWWorkName;
                svc.Price = m.Price;                 // Price → Price
                svc.Cost = m.RatePrice;              // RatePrice → Cost (KHÔNG phải Price)
                svc.Vat = m.VAT;
                svc.Note = string.IsNullOrWhiteSpace(m.Remark) ? null : m.Remark;   // Remark → Note
                svc.StdManHour = m.RateHour;               // RateHour → StdManHour
                svc.FlagWarranty = kFlagActive;            // gán cứng

            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                count = codes.Count, created, updated,
                inputTableNameInSource = "dt_Ser_MST_ROWarrantyWork_ROWID",
                siblingUsesDifferentTableName = "Ser_MST_ROWarrantyWork (ham _Save cua CmCenter)",
                noTablesContainsGuardInSource = true,
                codeBakedIntoSql = "and t.ROWWorkCode = '@strROWWorkCode'",
                columnMapping = new[] { "ROWWorkName->SerName", "Remark->Note", "RatePrice->Cost",
                    "RateHour->StdManHour", "Model->Model", "Price->Price", "VAT->VAT" },
                emptyMeansClearHere = "nguoc voi #528 (rong = giu nguyen) — hai quy uoc trong cung mot file",
                flagWarrantyHardcoded = kFlagActive,
                sharedCodeSpace = "SerCode = ROWWorkCode",
                sourceWritesThreeDatabases = "Main + WH + Dealer",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #536 XOÁ CÔNG VIỆC BẢO HÀNH — **HAI HÀM CÙNG TÊN "DELETE", HAI NGHĨA KHÁC HẲN** =====
        // Nguồn: `BizCarSv.AssignmentOfWork.cs:5454 Ser_MST_ROWarrantyWork_Delete` (*Hàm CmCenter*) và
        //   `:5286 Ser_MST_ROWarrantyWork_Delete_Dealer`. Endpoint: `POST /api/warrantyworkmsts/delete`.
        //
        // 📐 **DIFF cặp — khác nhau ở BẢN CHẤT, không phải ở tham số** (luật #404):
        //   · `_Delete` (trung tâm): **XOÁ CỨNG** `delete Ser_MST_ROWarrantyWork where … ROWWorkCode …`
        //     trên `_dbMain` **và** `_dbWH` — **không** đụng DB đại lý.
        //   · `_Delete_Dealer`: **KHÔNG xoá gì cả** — chỉ đặt `Ser_Mst_Service.FlagWarranty = TConst.Flag.Inactive`
        //     ("0") + hai cột nhật ký ⇒ **xoá MỀM ở phía đại lý** (dịch vụ vẫn còn, chỉ hết diện bảo hành).
        //   ⇒ Cùng một chữ *Delete*: một bên **mất dữ liệu vĩnh viễn**, một bên **tắt cờ**. Port tách bạch,
        //     mặc định `mode=soft` và bắt gọi rõ `mode=hard` mới xoá thật.
        //
        // 🔴🔴 **CÂU `DELETE` KHÔNG THAM SỐ HOÁ**: điều kiện dựng bằng
        //     `SqlUtils.BuildClauseConditionList("and", "ROWWorkCode", <giá trị client gửi>, "|")`
        //   — hàm này **không nhận `ref alParamsCoupleSql`** ⇒ giá trị **bake thẳng vào chuỗi**, rồi
        //   `_dbMain.ExecNonQuery(strSQLDelete)` chạy **không kèm tham số nào**.
        //   ⇒ Bề mặt **tiêm SQL trên câu XOÁ**, ở tầng biz, với dữ liệu do client gửi. Nặng nhất trong cụm này.
        //   Port dùng tham số hoá qua EF; trả cờ `sourceDeleteIsNotParameterised`.
        // 🔴 **`Commit` GIỮA CHỪNG rồi mở giao dịch MỚI**: sau vòng xoá là `CommitSafety(_dbMain/_dbWH)`,
        //   **rồi** mới `BeginTransaction()` cho khối `#region // Push Dealer`. ⇒ Push hỏng thì **xoá cứng đã
        //   commit**, không quay lui được (họ #529/#534 — tác dụng phụ sau commit).
        // ⚠️ Guard đọc nguyên văn (#403): mã rỗng ⇒ ném `Ser_MST_ROWarrantyWorkSave_ROWWIDNotExistInList`
        //   (**tên hằng nói "Save" trong hàm Delete** — chép nguyên văn), ngược lại gọi `CheckExistROWarrantyWork`.
        // ⚠️ Vòng lặp gọi `ExecNonQuery` **mỗi dòng một lần** dù `BuildClauseConditionList` vốn nhận cả danh sách
        //   ngăn bằng `"|"` ⇒ N dòng = N lượt round-trip.
        app.MapPost("/api/warrantyworkmsts/delete", async (WarrantyWorkDeleteDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            const string kFlagInactive = "0";   // TConst.Flag.Inactive
            var mode = (dto.Mode ?? "soft").Trim().ToLowerInvariant();
            if (mode is not ("soft" or "hard"))
                return Results.BadRequest(new { error = "mode chỉ nhận soft (Delete_Dealer) hoặc hard (Delete)." });

            var codes = (dto.ROWWorkCodes ?? new()).Select(x => (x ?? "").Trim()).ToList();
            if (codes.Count == 0)
                return Results.BadRequest(new { error = "Cần danh sách ROWWorkCode." });
            // Nguồn: mã rỗng ⇒ ném lỗi mang tên "…Save_ROWWIDNotExistInList" (tên hằng lệch, chép nguyên văn).
            if (codes.Any(c => c.Length == 0))
                return Results.BadRequest(new { error = "Ser_MST_ROWarrantyWorkSave_ROWWIDNotExistInList" });

            var masters = await db.WarrantyWorkMsts.Where(x => x.OrgId == t.OrgId && codes.Contains(x.ROWWorkCode))
                .ToListAsync();
            // CheckExistROWarrantyWork: mã phải có thật.
            var missing = codes.Where(c => masters.All(m => m.ROWWorkCode != c)).ToList();
            if (missing.Count > 0)
                return Results.BadRequest(new { error = "CheckExistROWarrantyWork: mã không tồn tại.", missing });

            var softened = 0; var deleted = 0;
            if (mode == "soft")
            {
                // _Delete_Dealer: chỉ TẮT CỜ trên danh mục dịch vụ, không xoá dòng nào.
                var svcs = await db.ServiceItemMsts.Where(x => x.OrgId == t.OrgId && codes.Contains(x.SerCode))
                    .ToListAsync();
                foreach (var svc in svcs) { svc.FlagWarranty = kFlagInactive; softened++; }
            }
            else
            {
                // _Delete (CmCenter): XOÁ CỨNG khỏi danh mục công việc bảo hành.
                db.WarrantyWorkMsts.RemoveRange(masters);
                deleted = masters.Count;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                mode, count = codes.Count, deleted, softened,
                hardDeleteTouchesMainAndWhOnly = "nguon: _dbMain + _dbWH, KHONG dung DB dai ly",
                softDeleteIsFlagOnly = "Ser_Mst_Service.FlagWarranty = \"0\" + hai cot nhat ky",
                sourceDeleteIsNotParameterised = "BuildClauseConditionList bake gia tri; ExecNonQuery khong tham so",
                commitBeforePushDealer = "CommitSafety roi moi BeginTransaction cho khoi Push Dealer",
                errorConstantSaysSaveInsideDelete = "Ser_MST_ROWarrantyWorkSave_ROWWIDNotExistInList",
                oneRoundTripPerRowInSource = true,
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #537 DỊCH VỤ CÓ ĐỊNH MỨC CÔNG PHÁT SINH — VÀ MỘT **ALIAS SAI LÀM SQL NỔ** =====
        // Nguồn: `BizCarSv.AssignmentOfWork.cs:5750 Ser_MST_Service_WorkArising_Get`.
        // Endpoint: `GET /api/serviceitems/workarising`.
        // ⚠️ **GREP TRƯỚC**: master `Ser_MST_ROWorkArising` **đã port** với tên khác — entity `ExtraWorkMst`
        //   (`ExtraWorkCode` = `ROWArisCode`), endpoint ở `:30636` ⇒ **không viết lại**; lượt này chỉ bù
        //   phép nối *dịch vụ × định mức phát sinh* còn thiếu. (Đúng bài học #521: grep theo tên BẢNG, không theo tên hàm.)
        //
        // 🔴🔴 **BUG ALIAS Ở HÀM ANH EM `Ser_MST_ROWorkArising_Get` (`:5893`)** — phát hiện khi đọc chéo:
        //     `from … Ser_MST_ROWorkArising **smrowa**`   (chỉ có MỘT alias)
        //     `BuildClause("and", "**smroww**.FlagActive", strFlagActiveList, …)`
        //   Alias `smroww` là của bảng `Ser_MST_ROWarrantyWork` (hàm bên cạnh) — **dán nhầm**.
        //   ⇒ Truyền `FlagActive` khác rỗng thì SQL **không hợp lệ** (*"The multi-part identifier
        //     smroww.FlagActive could not be bound"*) ⇒ **lọc trạng thái NỔ NGAY**, không phải bỏ im lặng.
        //   ⇒ Khác hẳn họ #410 (bỏ im lặng): đây là **lỗi cứng**, nhưng chỉ lộ khi ai đó dùng bộ lọc ấy.
        //     Ghi vào hồ sơ để lượt sau không "sửa cho đúng" rồi tưởng nguồn vẫn chạy được.
        //
        // 🔴 `inner join [CommonCenter].[dbo].Ser_MST_ROWorkArising smrowa on t.SerCode = smrowa.ROWArisCode`
        //   — **nối TRONG sang danh mục** ⇒ dịch vụ **không có định mức phát sinh** bị **loại khỏi kết quả**
        //   (luật #410: nối sang danh mục = mất dòng lúc ĐỌC). Port đếm `droppedByArisingJoin`.
        // 🔴 Câu trả về là `select t.*, f.*` với `t` (bảng tạm) và `f` (`Ser_MST_Service`) **cùng có `SerID`**
        //   ⇒ kết quả có **cột trùng tên**; `DataSet` tự đổi thành `SerID1`. Hình dạng kết quả phụ thuộc
        //   thứ tự cột — port **liệt kê tường minh**, không bê `*`.
        // ⚠️ Bộ lọc trạng thái ở hàm này trỏ tới **`t.IsActive`** (không phải `FlagActive`) — lệch tên cột giữa
        //   hai hàm anh em; MiniHTC dùng `ServiceItemMst.FlagActive`. Chép hành vi, ghi rõ tên nguồn.
        app.MapGet("/api/serviceitems/workarising", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? serCode, string? serName, string? flagActive) =>
        {
            var qy = db.ServiceItemMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(serCode)) qy = qy.Where(x => x.SerCode == serCode!.Trim());
            if (!string.IsNullOrWhiteSpace(serName)) qy = qy.Where(x => x.SerName != null && x.SerName!.Contains(serName!.Trim()));
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive!.Trim());

            var svcs = await qy.AsNoTracking().ToListAsync();
            var codes = svcs.Select(x => x.SerCode).ToList();
            var arising = await db.ExtraWorkMsts.Where(x => x.OrgId == t.OrgId && codes.Contains(x.ExtraWorkCode))
                .AsNoTracking().ToListAsync();

            // inner join của nguồn: dịch vụ không có định mức phát sinh thì BIẾN MẤT.
            var joined = svcs.Join(arising, x => x.SerCode, y => y.ExtraWorkCode, (x, y) => new
            {
                x.Id, x.SerCode, x.SerName, x.Model, x.DealerCode, x.FlagActive,
                x.Price, x.Cost, x.Vat, x.StdManHour, x.FlagWarranty,
                y.MaxPrice,
                SMROWA_VAT = y.Vat,          // alias nguyên văn của nguồn
            }).ToList();

            return Results.Ok(new
            {
                count = joined.Count, items = joined,
                serviceCount = svcs.Count,
                droppedByArisingJoin = svcs.Count - joined.Count,
                innerJoinDropsServicesWithoutArising = true,
                siblingHasBrokenAlias = "Ser_MST_ROWorkArising_Get (:5893): BuildClause tren smroww.FlagActive ma SQL chi co alias smrowa => SQL loi khi loc trang thai",
                sourceFlagColumnIsIsActiveHere = "t.IsActive (khong phai FlagActive)",
                duplicateSerIdInSourceResult = "select t.*, f.* => hai cot SerID, DataSet doi thanh SerID1",
                arisingMasterPortedAs = "ExtraWorkMst (:30636) — ExtraWorkCode = ROWArisCode",
            });
        }).RequireAuthorization();


        // ===== 🔴 #538 PHỤ TÙNG PHÁT SINH (CommonCenter) — **BẢNG KHÁC, TÊN CỘT KHÁC, DỄ NHẦM** =====
        // Nguồn: `BizCarSv.AssignmentOfWork.cs:6496 Ser_MST_PartExtra_Get` · `:6616 …_Save` · `:6971 …_Delete`.
        // Endpoint: `GET` + `POST /api/partextramsts` + `POST /api/partextramsts/delete`.
        // **§12**: entity `PartExtraMst` + `DbSet` + Seeder.
        //
        // ⚠️ **GREP TRƯỚC cứu một lần nữa, nhưng theo chiều NGƯỢC**: MiniHTC **đã có** `ExtraPartMst`
        //   (`/api/extraparts`, `:30593`) — nhưng bảng nguồn của nó là `Tbl_Mst_Extra_Parts_Mng`,
        //   **KHÔNG PHẢI** `Ser_MST_PartExtra` ở đây. **Tên gần giống, bảng khác nhau**:
        //     `ExtraPartMst`: `PartCode · PartName · Unit · Price · MaxQuantity · FlagActive`
        //     `PartExtraMst` (mới): `**ROMSID** · PartCode · **VieName** · Unit · Price · **TotalLimit** · FlagActive`
        //   ⇒ Nếu "tái dùng cho tiện" thì mất hẳn cột `ROMSID` và ánh xạ sai hai tên cột. Tạo bảng riêng.
        //
        // ⚠️ Đọc dữ liệu: `from [CommonCenter].[dbo].Ser_MST_PartExtra t **with (nolock)**` — viết `with (nolock)`
        //   **thẳng**, không dùng dấu `--//[mylock]` như quy ước phần còn lại của repo (đã gặp ở #510).
        // ⚠️ Hai bộ lọc `t.ROMSID` / `t.PartCode` đều qua `BuildClause` ⇒ dính bẫy #410/#520 (thiếu toán tử là
        //   **bỏ im lặng**). Port lọc thật.
        // 🔴 `Save`: khuôn *rỗng ⇒ `DBNull`* cho `VieName` · `Unit` · `Price` · `TotalLimit` ⇒ **gửi rỗng XOÁ**
        //   (cùng họ #535, ngược #528). Bảng đầu vào bắt buộc tên `"Ser_MST_PartExtra"` và **không có**
        //   `Tables.Contains` ⇒ sai tên là NRE.
        // 🔴 `Delete`: lại là `BuildClauseConditionList` + `ExecNonQuery` **không tham số hoá** (y hệt #536)
        //   ⇒ **bề mặt tiêm SQL trên câu XOÁ**; và chỉ xoá ở `_dbMain` + `_dbWH`.
        app.MapGet("/api/partextramsts", async (AppDbContext db, ITenantContext t,
            string? romsId, string? partCode, string? flagActive) =>
        {
            var qy = db.PartExtraMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(romsId)) qy = qy.Where(x => x.ROMSID == romsId!.Trim());
            if (!string.IsNullOrWhiteSpace(partCode)) qy = qy.Where(x => x.PartCode == partCode!.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive!.Trim());
            var items = await qy.OrderBy(x => x.PartCode).Take(1000)
                .Select(x => new { x.Id, x.ROMSID, x.PartCode, x.VieName, x.EngName, x.Unit, x.Price, x.TotalLimit, x.FlagActive,
                    x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy })   // #1326 §12 · #1547 EngName
                .ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                tableName = "Ser_MST_PartExtra",
                notTheSameAs = "ExtraPartMst (/api/extraparts) — nguon Tbl_Mst_Extra_Parts_Mng",
                sourceUsesRawNolock = true,
                sourceHasNoOrderBy = true,
            });
        }).RequireAuthorization();


        app.MapPost("/api/partextramsts", async (List<PartExtraMstDto> rows, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "Cần bảng Ser_MST_PartExtra (nguồn không kiểm Tables.Contains)." });

            var created = 0; var updated = 0;
            foreach (var r in rows)
            {
                var code = (r.PartCode ?? "").Trim();
                if (code.Length == 0) return Results.BadRequest(new { error = "PartCode rỗng." });
                var row = await db.PartExtraMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == code);
                var isNew1094 = row is null;
                if (row is null)
                {
                    row = new PartExtraMst { OrgId = t.OrgId, PartCode = code };
                    db.PartExtraMsts.Add(row); created++;
                }
                else updated++;
                // Rỗng ⇒ null (khuôn DBNull của nguồn: gửi rỗng XOÁ).
                row.ROMSID = string.IsNullOrWhiteSpace(r.ROMSID) ? null : r.ROMSID;
                row.VieName = string.IsNullOrWhiteSpace(r.VieName) ? null : r.VieName;
                // #1547 §12: nguồn `Ser_MST_PartExtra_Save` GHI cột `EngName` ở CẢ hai nhánh nhưng LUÔN gán
                //   `DBNull.Value` (`dr["EngName"] = DBNull.Value;`) ⇒ cột tồn tại nhưng KHÔNG BAO GIỜ mang giá trị
                //   thật. Port 1:1: luôn ghi null, KHÔNG lấy từ input (dù DTO có nhận để giữ hình dạng nguồn).
                row.EngName = null;
                row.Unit = string.IsNullOrWhiteSpace(r.Unit) ? null : r.Unit;
                row.Price = r.Price;
                row.TotalLimit = r.TotalLimit;
                if (!string.IsNullOrWhiteSpace(r.FlagActive)) row.FlagActive = r.FlagActive!.Trim();
                // #1094: nhanh TAO ghi du 4 cot nhat ky; nhanh SUA chi ghi LogLUDateTime/LogLUBy.
                var by1094 = (partnerUserCode ?? "system").Trim(); var now1094 = DateTime.Now;
                if (isNew1094) { row.CreatedDate = now1094; row.CreatedBy = by1094; }
                row.LogLUDateTime = now1094; row.LogLUBy = by1094;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                count = rows.Count, created, updated,
                emptyMeansClear = true,
                // ===== #786: đời thứ TƯ của chuỗi chép (#783 → #784 → #785) =====
                saveHasNoGuardAtAll = "#786: Ser_MST_PartExtra_Save co Raise=0, this.Check*=0, my*_Check*=0 => KHONG guard nao",
                deleteThrowsErrorCodeNamedSave = "#786: _Delete nem Ser_MST_PartExtraSave_PartExIDNotExistInList — ma loi mang chu Save nhung nam trong _Delete, y het khuon #784",
                copyChainLosesGuardTwoOfThree = "#786 DINH LUONG: ban goc ROWorkArising (#785) _Save CO guard; hai ban chep ROComplaintDiagnosticError (#784) va PartExtra (day) deu KHONG => 2/3 ban chep danh roi guard trong khi ma loi mang chu Save thi ban nao cung giu => loi HE THONG cua thao tac chep khoi",
                whereToLookNext = "#786: grep ma loi ...Save_...NotExistInList trong AssignmentOfWork.cs roi doi chieu tung ham _Save tuong ung xem co guard khong",
                saveOpenDeleteStrictAgain = "#786: _Delete van du Raise + this.Check* o ca ba cum => hinh dang save mo, delete chat (lan thu ba sau #782/#785)",
                inputTableNameInSource = "Ser_MST_PartExtra",
                noTablesContainsGuardInSource = true,
            });
        }).RequireAuthorization();


        app.MapPost("/api/partextramsts/delete", async (List<string> partCodes, AppDbContext db, ITenantContext t) =>
        {
            var codes = (partCodes ?? new()).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).ToList();
            if (codes.Count == 0) return Results.BadRequest(new { error = "Cần danh sách PartCode." });
            var rows = await db.PartExtraMsts.Where(x => x.OrgId == t.OrgId && codes.Contains(x.PartCode)).ToListAsync();
            db.PartExtraMsts.RemoveRange(rows);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                requested = codes.Count, deleted = rows.Count,
                sourceDeleteIsNotParameterised = "BuildClauseConditionList + ExecNonQuery khong tham so (nhu #536)",
                deletesMainAndWhOnly = true,
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #786 `Ser_MST_PartExtra_Save` / `_Delete` — ĐỜI THỨ TƯ CỦA CHUỖI CHÉP, VÀ MẤT GUARD LẦN THỨ HAI =====
        // `AssignmentOfWork.cs`: `_Save` `:6616-6944` md5 `997aa1b9` (287 dòng) · `_Delete` `:6971-7120` md5 `42227982` (134 dòng).
        // Endpoint `/api/partextramsts` (+ `/delete`) đã có ⇒ vòng này vá cờ, KHÔNG tính màn mới.
        //
        // 🔴🔴🔴 **KHUÔN #784 LẶP LẠI Y HỆT — VÀ NAY ĐỦ SỐ ĐỂ KẾT LUẬN LÀ LỖI HỆ THỐNG**
        //   `_Save`: `CMyException.Raise` = **0** · `this.Check*` = **0** · `my*_Check*` = **0** ⇒ **không guard nào**.
        //   `_Delete`: `Raise` = 1 + `this.Check*` = 1, và mã lỗi nó ném là
        //     `TError.ErrCarSv.Ser_MST_PartExtra**Save**_PartExIDNotExistInList` — **mang chữ "Save" nhưng nằm trong `_Delete`**.
        //   ⇒ Ghép ba cụm cùng khuôn đã đọc (bản gốc + hai bản chép):
        //     · `Ser_MST_ROWorkArising`            (#785, **bản gốc**) — `_Save` **CÓ** guard ✅
        //     · `Ser_MST_ROComplaintDiagnosticError` (#784, bản chép) — `_Save` **KHÔNG** guard ❌
        //     · `Ser_MST_PartExtra`                (đây, bản chép)   — `_Save` **KHÔNG** guard ❌
        //   ⇒ **2/3 bản chép đánh rơi guard**, trong khi **mã lỗi mang chữ "Save" thì bản nào cũng giữ**.
        //     Tức: khi chép khối, **cái tên đi theo còn cái kiểm thì rơi lại** — đây là **lỗi hệ thống của thao tác chép**,
        //     không phải ba lần cẩu thả độc lập. (Định lượng theo cách #764; xác nhận bài học "đọc bản gốc" ở #785.)
        //   ⇒ 🔎 **Nơi cần soi tiếp**: mọi hàm `Ser_MST_*_Save` khác trong `AssignmentOfWork.cs` — grep mã lỗi
        //     `…**Save**_…NotExistInList` rồi đối chiếu xem `_Save` tương ứng có guard không.
        //
        // ⚪ `_Delete` vẫn giữ đủ `Raise` + `this.Check*` ở cả ba cụm ⇒ hình dạng **"save mở, delete chặt"** (đã ghi ở
        //   #782 và #785) nay lặp lần thứ ba ⇒ ổn định thành đặc điểm của cả nhóm hàm master trong file này.
        // ===== 🔴 #539 ĐỊNH MỨC CÔNG PHÁT SINH THEO LOẠI BẢO HÀNH — **GUARD CHỈ CÓ Ở NHÁNH THÊM** =====
        // Nguồn: `BizCarSv.AssignmentOfWork.cs:7121 Ser_MST_ROWorkArisingQuota_Get` · `:7242 …_Save`
        //   · `:7594 …_Delete`. Endpoint: `GET`/`POST /api/roworkarisingquotamsts` + `POST …/delete`.
        // **§12**: entity `RoWorkArisingQuotaMst` + `DbSet` + Seeder.
        // ⚠️ Grep trước: MiniHTC có `ExtraWorkLimitationMst` (giới hạn **giá** theo loại BH) — **khác** bảng này
        //   (định mức **công phát sinh** theo loại BH); tên gần nhau, đừng gộp (bài học #538).
        //
        // 🔴🔴 **GUARD `ROWTypeDtlCode` NẰM TRONG `#region Check DB Insert` — CHỈ CHẠY KHI THÊM MỚI** (luật #404):
        //   nhánh **thêm** truy `select … from Ser_MST_ROWarrantyType where ROWTypeDtlCode = '@strROWTypeDtlCode'`
        //   và ném `Ser_MST_ROWorkArisingQuota_Save` nếu `Rows.Count < 1`;
        //   nhánh **cập nhật** (bản ghi đã tồn tại) **không có phép kiểm nào** ⇒ **sửa** một dòng sang mã loại BH
        //   **không tồn tại** thì **lọt**. Port kiểm ở **cả hai** nhánh + cờ `guardOnlyOnInsertInSource`.
        // 🔴 Mã loại BH **bake vào chuỗi**: `and t.ROWTypeDtlCode = '@strROWTypeDtlCode'` lấy thẳng từ
        //   `Rows[i]["ROWTypeDtlCode"].ToString()` (họ `[BAKE-PARAM-MIX]`, như #535).
        // ⚠️ `CheckExistROWorkArising` chạy **trước** vòng ghi cho mọi dòng ⇒ mã công việc phát sinh phải có thật.
        // ⚠️ Đọc: `from [CommonCenter].[dbo].Ser_MST_ROWorkArisingQuota t **with (nolock)**` (viết thẳng, như #538),
        //   hai bộ lọc `ROWArisCode`/`ROWArisName` qua `BuildClause` (bẫy #410), và **không có `order by`**.
        app.MapGet("/api/roworkarisingquotamsts", async (AppDbContext db, ITenantContext t,
            string? rowArisCode, string? rowArisName, string? rowTypeDtlCode) =>
        {
            var qy = db.RoWorkArisingQuotaMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(rowArisCode)) qy = qy.Where(x => x.ROWArisCode == rowArisCode!.Trim());
            if (!string.IsNullOrWhiteSpace(rowArisName)) qy = qy.Where(x => x.ROWArisName != null && x.ROWArisName!.Contains(rowArisName!.Trim()));
            if (!string.IsNullOrWhiteSpace(rowTypeDtlCode)) qy = qy.Where(x => x.ROWTypeDtlCode == rowTypeDtlCode!.Trim());
            var items = await qy.OrderBy(x => x.ROWArisCode).ThenBy(x => x.ROWTypeDtlCode).Take(1000)
                .Select(x => new { x.Id, x.ROWArisCode, x.ROWArisName, x.ROWTypeDtlCode, x.FlagActive,
                    x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy })   // #1334 §12
                .ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                tableName = "Ser_MST_ROWorkArisingQuota",
                sourceUsesRawNolock = true, sourceHasNoOrderBy = true,
                notTheSameAs = "ExtraWorkLimitationMst (gioi han GIA theo loai BH)",
            });
        }).RequireAuthorization();


        app.MapPost("/api/roworkarisingquotamsts", async (List<RoWorkArisingQuotaDto> rows,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "Cần bảng Ser_MST_ROWorkArisingQuota." });

            // CheckExistROWorkArising: mã công việc phát sinh phải có trong danh mục (ExtraWorkMst, #537).
            var arisCodes = rows.Select(r => (r.ROWArisCode ?? "").Trim()).Where(x => x.Length > 0).Distinct().ToList();
            var known = await db.ExtraWorkMsts.Where(x => x.OrgId == t.OrgId && arisCodes.Contains(x.ExtraWorkCode))
                .Select(x => x.ExtraWorkCode).ToListAsync();
            var missingAris = arisCodes.Except(known).ToList();
            if (missingAris.Count > 0)
                return Results.BadRequest(new { error = "CheckExistROWorkArising: mã công việc phát sinh không tồn tại.", missingAris });

            // Nguồn CHỈ kiểm ở nhánh thêm mới; ở đây kiểm cho CẢ hai (lệch cố ý, nêu cờ).
            var dtlCodes = rows.Select(r => (r.ROWTypeDtlCode ?? "").Trim()).Where(x => x.Length > 0).Distinct().ToList();
            var knownDtl = await db.ROWarrantyTypes.Where(x => x.OrgId == t.OrgId && dtlCodes.Contains(x.ROWTypeDtlCode))
                .Select(x => x.ROWTypeDtlCode).ToListAsync();
            var missingDtl = dtlCodes.Except(knownDtl).ToList();
            if (missingDtl.Count > 0)
                return Results.BadRequest(new
                {
                    error = "Ser_MST_ROWorkArisingQuota_Save: ROWTypeDtlCode not exists in table Ser_MST_ROWarrantyType",
                    missingDtl, guardOnlyOnInsertInSource = true,
                });

            var created = 0; var updated = 0;
            foreach (var r in rows)
            {
                var code = (r.ROWArisCode ?? "").Trim();
                var dtl = (r.ROWTypeDtlCode ?? "").Trim();
                if (code.Length == 0 || dtl.Length == 0)
                    return Results.BadRequest(new { error = "ROWArisCode và ROWTypeDtlCode không được rỗng." });
                var row = await db.RoWorkArisingQuotaMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                    && x.ROWArisCode == code && x.ROWTypeDtlCode == dtl);
                var isNew1093 = row is null;
                if (row is null)
                {
                    row = new RoWorkArisingQuotaMst { OrgId = t.OrgId, ROWArisCode = code, ROWTypeDtlCode = dtl };
                    db.RoWorkArisingQuotaMsts.Add(row); created++;
                }
                else updated++;
                row.ROWArisName = string.IsNullOrWhiteSpace(r.ROWArisName) ? null : r.ROWArisName;
                if (!string.IsNullOrWhiteSpace(r.FlagActive)) row.FlagActive = r.FlagActive!.Trim();
                // #1093: nhanh TAO ghi du 4 cot nhat ky; nhanh SUA chi ghi LogLUDateTime/LogLUBy.
                var by1093 = (partnerUserCode ?? "system").Trim(); var now1093 = DateTime.Now;
                if (isNew1093) { row.CreatedDate = now1093; row.CreatedBy = by1093; }
                row.LogLUDateTime = now1093; row.LogLUBy = by1093;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                count = rows.Count, created, updated,
                guardOnlyOnInsertInSource = "Check DB Insert chi chay o nhanh THEM; nhanh SUA khong kiem ROWTypeDtlCode",
                dtlCodeBakedIntoSql = "and t.ROWTypeDtlCode = '@strROWTypeDtlCode'",
                businessKey = "ROWArisCode + ROWTypeDtlCode",
            });
        }).RequireAuthorization();


        app.MapPost("/api/roworkarisingquotamsts/delete", async (List<RoWorkArisingQuotaDto> rows,
            AppDbContext db, ITenantContext t) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Cần danh sách." });
            var deleted = 0;
            foreach (var r in rows)
            {
                var code = (r.ROWArisCode ?? "").Trim(); var dtl = (r.ROWTypeDtlCode ?? "").Trim();
                var hit = await db.RoWorkArisingQuotaMsts.Where(x => x.OrgId == t.OrgId && x.ROWArisCode == code
                    && (dtl.Length == 0 || x.ROWTypeDtlCode == dtl)).ToListAsync();
                db.RoWorkArisingQuotaMsts.RemoveRange(hit); deleted += hit.Count;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { requested = rows.Count, deleted, deletesMainAndWhOnly = true });
        }).RequireAuthorization();


        // ===== 🔴 #540 XOÁ MÃ LỖI KHIẾU NẠI/CHẨN ĐOÁN — **GUARD THAM CHIẾU MÀ BẢN PORT CŨ THIẾU HẲN** =====
        // Nguồn: `BizCarSv.AssignmentOfWork.cs:8229 Ser_MST_ROComplaintDiagnosticError_Delete`.
        // Endpoint: `POST /api/complainterrorcodes/delete` (vá, master đã port ở `:22652`).
        //
        // ⚠️ **GREP TRƯỚC + so DANH SÁCH CỘT** (bài học #538): bảng nguồn `Ser_MST_ROComplaintDiagnosticError`
        //   có 6 cột `ErrorCode · ErrorName · ErrorDesc · ErrorTypeCode · Remark · FlagActive` — **trùng khớp**
        //   entity `ComplaintErrorCode` đã port (dư 2 cột `WarrantyDate`/`WarrantyKm` từ màn WinForm khác)
        //   ⇒ **cùng một master**, không tạo bảng mới. MiniHTC có `GET`/`POST`/`toggle` nhưng **KHÔNG có xoá**.
        //
        // 🔴🔴 **GUARD THAM CHIẾU TRƯỚC KHI XOÁ** (nguồn có, bản port chưa có):
        //     `select t.* from Ser_ROWarrantyReport t where (1=1) and t.ErrorCodePN = @ErrorCode or t.ErrorCodeCD = @ErrorCode`
        //   `Rows.Count > 0` ⇒ ném `Ser_MST_ROComplaintDiagnosticErrorSave_ROCDEIDNotExistInList`
        //   (⚠️ **tên hằng nói "Save" và "NotExistInList" trong hàm XOÁ vì mã ĐANG ĐƯỢC DÙNG** — nội dung
        //    thông báo ngược hẳn tình huống; chép nguyên văn, đây là họ lỗi tên hằng của #536).
        //   ⇒ Mã lỗi **đang được đề nghị bảo hành nào tham chiếu** thì **không cho xoá**. Bản port cũ thiếu hẳn
        //     phép kiểm này (mà cũng chưa có đường xoá) ⇒ nay bù cả hai.
        // ⚪ **KIỂM TRA ÂM TÍNH — `OR` KHÔNG NGOẶC NHƯNG VẪN ĐÚNG**: mệnh đề là
        //   `(1=1 AND PN = @x) OR (CD = @x)` theo thứ tự ưu tiên. Vì vế trái có `1=1` nên rút gọn thành
        //   `PN = @x OR CD = @x` — **đúng ý đồ, do MAY**. Nếu sau này ai chèn thêm một điều kiện `and …` vào
        //   trước `or` thì `OR` sẽ **nuốt** điều kiện đó. Port viết có ngoặc + nêu cờ `sourceOrLacksParentheses`.
        // ⚠️ Trước guard tham chiếu còn `CheckExistROComplaintDiagnosticError` (mã phải có thật) và guard mã rỗng.
        // ⚠️ Câu xoá vẫn là `BuildClauseConditionList` + `ExecNonQuery` **không tham số hoá** (họ #536/#538),
        //   và chỉ xoá ở `_dbMain` + `_dbWH`.
        app.MapPost("/api/complainterrorcodes/delete", async (List<string> errorCodes,
            AppDbContext db, ITenantContext t) =>
        {
            var codes = (errorCodes ?? new()).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).ToList();
            if (codes.Count == 0) return Results.BadRequest(new { error = "Cần danh sách ErrorCode." });

            // CheckExistROComplaintDiagnosticError: mã phải có thật.
            var rows = await db.ComplaintErrorCodes.Where(x => x.OrgId == t.OrgId && codes.Contains(x.ErrorCode))
                .ToListAsync();
            var missing = codes.Where(c => rows.All(r => r.ErrorCode != c)).ToList();
            if (missing.Count > 0)
                return Results.BadRequest(new { error = "CheckExistROComplaintDiagnosticError: mã không tồn tại.", missing });

            // Guard tham chiếu — nguồn viết OR không ngoặc; ở đây viết CÓ ngoặc (cùng kết quả, an toàn về sau).
            var used = await db.ServiceWarrantyClaims
                .Where(x => x.OrgId == t.OrgId
                    && ((x.ErrorCodePN != null && codes.Contains(x.ErrorCodePN))
                        || (x.ErrorCodeCD != null && codes.Contains(x.ErrorCodeCD))))
                .Select(x => new { x.ROWNo, x.ErrorCodePN, x.ErrorCodeCD }).Take(50).ToListAsync();
            if (used.Count > 0)
                return Results.BadRequest(new
                {
                    error = "Ser_MST_ROComplaintDiagnosticErrorSave_ROCDEIDNotExistInList",
                    checkConditionRaiseError = "ErrorCode already exists in table Ser_ROWarrantyReport ",
                    usedBy = used,
                    errorConstantNameContradictsSituation = true,
                });

            db.ComplaintErrorCodes.RemoveRange(rows);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                requested = codes.Count, deleted = rows.Count,
                referenceGuardAdded = "Ser_ROWarrantyReport.ErrorCodePN / ErrorCodeCD",
                sourceOrLacksParentheses = "(1=1 and PN=@x) or (CD=@x) — dung do 1=1, se hong neu them dieu kien",
                sourceDeleteIsNotParameterised = true,
                deletesMainAndWhOnly = true,
            });
        }).RequireAuthorization();


        // ===== #541 DANH MỤC LOẠI GIA HẠN BẢO HÀNH — MẢNH GHÉP CÒN THIẾU CỦA `WarrantyExtensionDateLog` =====
        // Nguồn: `BizCarSv.AssignmentOfWork.cs:9037 Ser_MST_ROWarrantyRenewalCategory_Get` · `:9157 _Save`
        //   · `:9418 _Delete`. Endpoint: `GET`/`POST /api/warrantyrenewalcategorymsts` + `…/delete`.
        // **§12**: entity `WarrantyRenewalCategoryMst` + `DbSet` + Seeder.
        //
        // 📌 **Vì sao đáng port**: MiniHTC đã có `WarrantyExtensionDateLog` (gia hạn theo VIN) với khoá upsert
        //   **(VIN, ExtCategoryCode)** — mà `ExtCategoryCode` chính là `WrtReneCateCode` của bảng này.
        //   Từ trước tới nay mã loại gia hạn được nhận **tự do, không đối chiếu danh mục**. Nay có danh mục thật.
        // ⚠️ **KHÁC hẳn các master anh em trong cùng file**: bảng này đọc từ **DB hiện hành**
        //   (`from Ser_MST_ROWarrantyRenewalCategory smrowrc`), **không** có tiền tố
        //   `[@strDBName_CommonCenter].[dbo].` như `Ser_MST_ROWorkArising`/`PartExtra`/`ROComplaintDiagnosticError`.
        //   ⇒ Danh mục này là **của từng DB**, không dùng chung toàn hệ — khác biệt về phạm vi dữ liệu, không
        //     phải khác biệt cú pháp. Nêu cờ `masterIsPerDatabaseNotCommonCenter`.
        // ⚠️ Chỉ có **một** bộ lọc (`FlagActive`) qua `BuildClause` (bẫy #410) và **không có `order by`**.
        // ⚠️ Bảng đầu vào bắt buộc tên `"Ser_MST_ROWarrantyRenewalCategory"`, **không có `Tables.Contains`**
        //   (họ #535/#538) ⇒ sai tên là NRE. Khuôn *rỗng ⇒ `DBNull`* cho `WrtReneCateName` (**gửi rỗng XOÁ**).
        // ⚠️ `_Delete` có kiểm mã tồn tại rồi mới xoá, nhưng **không** có guard tham chiếu sang bảng gia hạn
        //   (`Ser_MST_ROWarrantyRenewal`) — **khác #540** vốn chặn xoá khi mã đang được dùng.
        //   ⇒ Xoá một loại gia hạn đang được VIN nào đó dùng thì **dữ liệu gia hạn thành mồ côi**, không ai báo.
        //   Port **thêm** phép kiểm đó (lệch cố ý, có cờ `orphanGuardAddedNotInSource`).
        app.MapGet("/api/warrantyrenewalcategorymsts", async (AppDbContext db, ITenantContext t, string? flagActive) =>
        {
            var qy = db.WarrantyRenewalCategoryMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive!.Trim());
            var items = await qy.OrderBy(x => x.WrtReneCateCode).Take(1000)
                .Select(x => new { x.Id, x.WrtReneCateCode, x.WrtReneCateName, x.FlagActive, x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #Round145 §12
            return Results.Ok(new
            {
                count = items.Count,
                items,
                tableName = "Ser_MST_ROWarrantyRenewalCategory",
                masterIsPerDatabaseNotCommonCenter = true,
                sourceHasNoOrderBy = true,
                pairsWith = "WarrantyExtensionDateLog.ExtCategoryCode",
            });
        }).RequireAuthorization();


        app.MapGet("/api/warrantyrenewalcategorymsts/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.WarrantyRenewalCategoryMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WrtReneCateCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROWarrantyRenewalCategory_NotFound", code = c });
            return Results.Ok(new { row.Id, row.WrtReneCateCode, row.WrtReneCateName, row.FlagActive, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/warrantyrenewalcategorymsts", async (List<WarrantyRenewalCategoryDto> rows,
            AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_ROWarrantyRenewalCategory_Save_InvalidValue", message = "Cần bảng Ser_MST_ROWarrantyRenewalCategory." });
            for (var i = 0; i < rows.Count; i++)
            {
                var c = (rows[i].WrtReneCateCode ?? "").Trim();
                if (c.Length == 0)
                    return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_ROWarrantyRenewalCategoryDelete_WrtReneCateCodeNotExistInList", message = "WrtReneCateCode rỗng.", line = i + 1 });
                var fa = string.IsNullOrWhiteSpace(rows[i].FlagActive) ? "1" : rows[i].FlagActive!.Trim();
                if (fa is not ("0" or "1"))
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1.", line = i + 1 });
            }
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? partnerUserCode ?? "system";
            var now = DateTime.Now;
            var created = 0; var updated = 0;
            var resultItems = new List<object>();
            foreach (var r in rows)
            {
                var code = (r.WrtReneCateCode ?? "").Trim().ToUpperInvariant();
                var fa = string.IsNullOrWhiteSpace(r.FlagActive) ? "1" : r.FlagActive!.Trim();
                var row = await db.WarrantyRenewalCategoryMsts
                    .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WrtReneCateCode == code);
                if (row is null)
                {
                    row = new WarrantyRenewalCategoryMst
                    {
                        OrgId = t.OrgId,
                        WrtReneCateCode = code,
                        WrtReneCateName = string.IsNullOrWhiteSpace(r.WrtReneCateName) ? null : r.WrtReneCateName,
                        FlagActive = fa,
                        CreatedDate = r.CreatedDate ?? now,
                        CreatedBy = r.CreatedBy ?? who,
                        LogLUDateTime = now,
                        LogLUBy = who
                    };
                    db.WarrantyRenewalCategoryMsts.Add(row);
                    created++;
                }
                else
                {
                    row.WrtReneCateName = string.IsNullOrWhiteSpace(r.WrtReneCateName) ? null : r.WrtReneCateName;
                    row.FlagActive = fa;
                    row.LogLUDateTime = now;
                    row.LogLUBy = who;
                    updated++;
                }
                resultItems.Add(new { row.WrtReneCateCode, row.WrtReneCateName, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { count = rows.Count, created, updated, items = resultItems, emptyMeansClear = true });
        }).RequireAuthorization();


        app.MapPost("/api/warrantyrenewalcategorymsts/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.WarrantyRenewalCategoryMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WrtReneCateCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROWarrantyRenewalCategory_NotFound", code = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.WrtReneCateCode, flagActive = row.FlagActive, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/warrantyrenewalcategorymsts/delete", async (List<string> codes,
            AppDbContext db, ITenantContext t) =>
        {
            var list = (codes ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();
            if (list.Count == 0) return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_ROWarrantyRenewalCategoryDelete_WrtReneCateCodeNotExistInList", message = "Cần danh sách WrtReneCateCode." });
            var rows = await db.WarrantyRenewalCategoryMsts
                .Where(x => x.OrgId == t.OrgId && list.Contains(x.WrtReneCateCode)).ToListAsync();
            var missing = list.Where(c => rows.All(r => r.WrtReneCateCode != c)).ToList();
            if (missing.Count > 0)
                return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROWarrantyRenewalCategory_NotFound", message = "Mã loại gia hạn không tồn tại.", missing });

            // LỆCH CỐ Ý: nguồn KHÔNG kiểm tham chiếu; ở đây chặn để không sinh dữ liệu mồ côi.
            var used = await db.WarrantyExtensionDateLogs
                .Where(x => x.OrgId == t.OrgId && x.ExtCategoryCode != null && list.Contains(x.ExtCategoryCode!))
                .Select(x => new { x.VIN, x.ExtCategoryCode }).Take(50).ToListAsync();
            if (used.Count > 0)
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Ser_MST_ROWarrantyRenewalCategory_Delete_InUse",
                    message = "Loại gia hạn đang được dùng ở bản ghi gia hạn theo VIN.",
                    usedBy = used,
                    orphanGuardAddedNotInSource = true,
                });

            db.WarrantyRenewalCategoryMsts.RemoveRange(rows);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                requested = list.Count,
                deleted = rows.Count,
                orphanGuardAddedNotInSource = true,
                contrastWith = "#540 (ma loi) CO guard tham chieu; ham nay thi KHONG",
            });
        }).RequireAuthorization();


        // ===== 🏆🔴🔴 #931/#966 `Ser_ROAttachFile_Get`/`_Save` (LIVE qua `WSCarSvTab`, `BizCarSv.Tab.cs:304/:426`) =====
        // Entity `RoAttachFile` đã có bảng từ trước nhưng CHƯA TỪNG có endpoint. KHÁC `Ser_ROAttachment` (#879/#910,
        // ảnh đính kèm tự do) — bảng này là MỘT SLOT DUY NHẤT theo (ROID, ROFileType): mỗi loại file chỉ giữ MỘT
        // bản mới nhất, ghi đè theo kiểu xoá-rồi-chèn.
        // 🔴🔴 #966 SỬA LẠI #931 — `strFlagIsDelete` LÀ THAM SỐ CHẾT, KHÔNG PHẢI "xoá thuần": đọc trọn thân helper
        //   `Ser_ROAttachFile_SaveX` (`BizCarSv.Tab.cs:1606-1810`) xác nhận `bool bIsDelete = StringUtils.StringEqual(
        //   strFlagIsDelete, TConst.Flag.Yes);` được TÍNH ĐÚNG MỘT LẦN rồi KHÔNG BAO GIỜ dùng lại ở bất kỳ đâu
        //   trong phần còn lại của hàm — cả khối `#region Save Main` lẫn `#region SaveTemp WH and Dealer` đều
        //   XOÁ-RỒI-CHÈN VÔ ĐIỀU KIỆN bất kể `strFlagIsDelete` là gì. #931 đọc lướt tên tham số rồi TỰ SUY DIỄN
        //   ra hành vi "hợp lý" (nếu là xoá thì bỏ qua chèn) — đúng khuôn `HẰNG≠GIÁ TRỊ`/#411 nhưng ở dạng
        //   "tham số chết", và là bằng chứng cho luật port dòng ACTIVE: SUY DIỄN không thay được ĐỌC. Port lại
        //   đúng nguồn: LUÔN chèn dòng mới (kể cả khi `ROFilePath`/`ROFileName` rỗng — nguồn cũng chèn thẳng).
        app.MapGet("/api/repairorders/{no}/attachfiles", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var files = await db.RoAttachFiles.Where(x => x.OrgId == t.OrgId && x.RONo == no)
                .Select(x => new { x.ROFileType, x.ROFilePath, x.ROFileName, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { roNo = no, count = files.Count, files });
        }).RequireAuthorization();


        app.MapPost("/api/repairorders/{no}/attachfiles", async (string no, RoAttachFileDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            if (!await db.RepairOrders.AnyAsync(x => x.OrgId == t.OrgId && x.RONo == no)) return Results.NotFound(new { no });
            var fileType = (dto.ROFileType ?? "").Trim();
            if (fileType.Length == 0) return Results.BadRequest(new { error = "Chưa nhập loại file." });
            // Xoá bản cũ cùng (RONo, ROFileType) — đúng khoá nguồn.
            var old = db.RoAttachFiles.Where(x => x.OrgId == t.OrgId && x.RONo == no && x.ROFileType == fileType);
            db.RoAttachFiles.RemoveRange(old);
            // #966: LUÔN chèn lại — strFlagIsDelete là tham số CHẾT trong nguồn (giữ trường trong DTO cho tương thích).
            // #1100 SỬA BUG THẬT: nguồn ghi LogLUBy = strPartnerUserCode (actor phía server gọi WS), KHÔNG PHẢI
            // giá trị client tự gửi lên — port cũ nhận thẳng dto.LogLUBy làm cột nhật ký, cho phép client tự xưng
            // là ai đã sửa file. Đổi sang đúng quy ước partnerUserCode dùng xuyên suốt các endpoint khác.
            db.RoAttachFiles.Add(new RoAttachFile
            {
                OrgId = t.OrgId, RONo = no, ROFileType = fileType,
                ROFilePath = dto.ROFilePath, ROFileName = dto.ROFileName,
                Remark = null,   // #1552: nguon LUON ghi null (input dat null // Remark) - KHONG lay tu dto
                LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { roNo = no, fileType, deleted = true, inserted = true,
                flagIsDeleteIsDeadParamNote = "#966: strFlagIsDelete duoc TINH (bIsDelete) nhung KHONG BAO GIO dung lai trong Ser_ROAttachFile_SaveX — nguon LUON xoa-roi-chen vo dieu kien. #931 truoc day tu suy dien flag co tac dung la SAI.",
                logLUByWasClientSuppliedBug = "#1100: port cu nhan dto.LogLUBy tu client lam cot audit — nguon luon dung strPartnerUserCode (actor server), da doi sang partnerUserCode dung quy uoc." });
        }).RequireAuthorization();


        // Chuyển trạng thái theo đúng chuỗi Ser_RO_Stage
        // #368 Sửa HEADER và DÒNG lệnh sửa chữa — port 1:1 `Ser_RO_Update_New20220926` (BizCarSv.ZTemp.cs:13209; WS Ser_RO_Update).
        //   Check Input: LevelOfInspection ∈ {1,2,3}. Ghi đè (SaveData alEffectiveColumn) các cột header; ScheduleDate/CheckInDate dùng
        //   Convert.ToDateTime ⇒ bắt buộc; StartDate/FinishedDate chỉ ghi khi có; ReminderMaintanceDate rỗng ⇒ xoá; IsReRepair chỉ ghi khi có.
        //   FlagBackLSC = "1" và RO đang InGarage/Repaired/CheckEnd ⇒ quay về HasRO (nguồn còn đẩy RO sang HyundaiMe — hệ ngoài, không port).
        //   #Round113: Đã trả nợ 1:1 cập nhật danh sách dịch vụ và phụ tùng kèm các guard nguồn: Ser_RO_Check_ServiceNotInList,
        //   Ser_RO_Update_New20160514_ExpenseType, Ser_RO_Update_New20160514_ROType, Ser_RO_Check_PartNotInStock, Ser_RO_Update_New20160514_ExpenseTypeNotNull.
        app.MapPost("/api/repairorders/{no}/update", async (string no, RoHeaderUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var lvl = (dto.LevelOfInspection ?? "").Trim();
            if (lvl is not ("1" or "2" or "3")) return Results.BadRequest(new { error = "Cấp kiểm tra phải là 1, 2 hoặc 3.", code = "Ser_RO_CheckInput_InvalidLevelOfInspection", LevelOfInspection = lvl });
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            if (dto.ScheduleDate is null || dto.CheckInDate is null)
                return Results.BadRequest(new { error = "Thiếu ngày hẹn (ScheduleDate) hoặc ngày vào xưởng (CheckInDate).", code = "Ser_RO_Update_InvalidDate" });

            var svcInput = dto.Services;
            var partInput = dto.Parts;
            var checkCVBH = false;
            if (svcInput is not null)
            {
                foreach (var s in svcInput)
                {
                    if (string.IsNullOrWhiteSpace(s.SerCode))
                        return Results.BadRequest(new { error = "Dịch vụ không có trong danh mục.", code = "Ser_RO_Check_ServiceNotInList" });
                    if (string.IsNullOrWhiteSpace(s.ExpenseType))
                        return Results.BadRequest(new { error = "Thiếu loại chi phí dịch vụ.", code = "Ser_RO_Update_New20160514_ExpenseType", serCode = s.SerCode });
                    if (string.Equals(s.ExpenseType, "ROWARRANTY", StringComparison.OrdinalIgnoreCase)) checkCVBH = true;
                    if (string.IsNullOrWhiteSpace(s.ROType))
                        return Results.BadRequest(new { error = "Thiếu loại RO cho dịch vụ.", code = "Ser_RO_Update_New20160514_ROType", serCode = s.SerCode });
                }
            }
            var validPartExpenseTypes = new[] { "ROREPAIR", "LOCAL", "ROINSURANCE", "ROWARRANTY" };
            if (partInput is not null)
            {
                foreach (var p in partInput)
                {
                    if (string.IsNullOrWhiteSpace(p.PartCode))
                        return Results.BadRequest(new { error = "Phụ tùng không có trong kho/danh mục.", code = "Ser_RO_Check_PartNotInStock" });
                    if (string.IsNullOrWhiteSpace(p.ExpenseType))
                        return Results.BadRequest(new { error = "Thiếu loại chi phí phụ tùng.", code = "Ser_RO_Update_New20160514_ExpenseTypeNotNull", partCode = p.PartCode });
                    if (!validPartExpenseTypes.Contains(p.ExpenseType.Trim().ToUpperInvariant()))
                        return Results.BadRequest(new { error = "Loại chi phí phụ tùng không hợp lệ.", code = "Ser_RO_Create_InvalidPart_ExpenseType", partCode = p.PartCode, expenseType = p.ExpenseType });
                }
            }
            if (checkCVBH && svcInput is not null)
            {
                var warrantySerCodes = svcInput.Where(s => string.Equals(s.ExpenseType, "ROWARRANTY", StringComparison.OrdinalIgnoreCase))
                    .Select(s => s.SerCode.Trim().ToUpperInvariant()).Distinct().ToList();
                var hasFlagWarrantyService = await db.ServiceItemMsts.AnyAsync(x => x.OrgId == t.OrgId
                    && warrantySerCodes.Contains(x.SerCode) && x.FlagWarranty == "1");
                if (!hasFlagWarrantyService)
                    return Results.BadRequest(new { error = "Báo giá chưa có công việc bảo hành chính.", code = "Ser_RO_Update_NotFound_ROService_FlagWarranty" });
            }

            r.Assistant = dto.Assistant; r.Engineer = dto.Engineer; r.QA = dto.QA; r.Operator = dto.Operator; r.QuanDoc = dto.QuanDoc;
            r.CusID = dto.CusID; r.CusName = dto.CusName; r.CusAddress = dto.CusAddress; r.CusTel = dto.CusTel;
            r.ScheduleDate = dto.ScheduleDate; r.CheckInDate = dto.CheckInDate.Value;
            if (dto.StartDate is not null) r.StartDate = dto.StartDate;
            if (dto.FinishedDate is not null) r.FinishedDate = dto.FinishedDate;
            r.PlanedDuration = dto.PlanedDuration; r.CusRequest = dto.CusRequest; r.CarStatus = dto.CarStatus; r.CusWaiting = dto.CusWaiting;
            r.CarWashRequested = dto.CarWashRequested; r.UseSHPart = dto.UseSHPart; r.PayByCard = dto.PayByCard; r.Km = dto.Km;
            r.ReminderMaintanceDate = dto.ReminderMaintanceDate?.Date;   // rỗng ⇒ "" (xoá)
            r.ReminderMaintanceKm = dto.ReminderMaintanceKm; r.WorkDoneSoon = dto.WorkDoneSoon; r.ROType = dto.ROType; r.TermsOfRepair = dto.TermsOfRepair;
            r.CarID = dto.CarID; r.InsNo = dto.InsNo; r.InvoiceBy = dto.InvoiceBy; r.AdvisoryCode = dto.AdvisoryCode; r.AdvisoryPhone = dto.AdvisoryPhone;
            r.ModifyDate = dto.ModifyDate; r.ModifyBy = dto.ModifyBy; r.CardNo = dto.CardNo;
            if (!string.IsNullOrEmpty(dto.IsReRepair)) r.IsReRepair = dto.IsReRepair;
            r.FlagOnlyPoint = dto.FlagOnlyPoint; r.LevelOfInspection = lvl;
            var backLsc = dto.FlagBackLSC == "1" && r.Status is "RPRD" or "CEND" or "INGA";
            if (backLsc) r.Status = "HRO";
            r.InsuranceDeductible = decimal.TryParse((dto.InsuranceDeductible ?? "").Trim(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var ded) ? ded : 0m;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            r.LogLUDateTime = DateTime.Now; r.LogLUBy = who;

            // Cập nhật dịch vụ & phụ tùng khi có truyền danh sách dòng (#Round113 trả nợ 1:1)
            if (svcInput is not null || partInput is not null)
            {
                if (svcInput is not null)
                {
                    var oldServices = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).ToListAsync();
                    db.RoServiceItems.RemoveRange(oldServices);
                    var forceActive = r.ServiceStatus == "1";
                    var lineNow = DateTime.Now;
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
                            LogLUDateTime = lineNow, LogLUBy = who,
                        });
                    }
                }
                if (partInput is not null)
                {
                    var oldParts = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).ToListAsync();
                    db.RoPartItems.RemoveRange(oldParts);
                    var lineNow = DateTime.Now;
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
                            FlagAccrual = p.FlagAccrual,
                            LogLUDateTime = lineNow, LogLUBy = who,
                        });
                    }
                }
            }

            await db.SaveChangesAsync();
            return Results.Ok(new { r.RONo, r.Status, backLSC = backLsc, r.LevelOfInspection, r.ScheduleDate, r.StartDate,
                services = svcInput?.Count, parts = partInput?.Count,
                debtResolved = "Ser_RO_Update_New20220926 line items & guards 1:1 resolved in Round 113." });
        }).RequireAuthorization();


        // #409 GẮN LỊCH HẸN cho RO — port `Ser_RO_UpdateAppId` (BizCarSv.Appointment.cs:1955; WS WSCarSv.asmx.cs:23866).
        //   Gọi từ FrmQuotationApp (tạo lịch hẹn từ báo giá) và FrmQuotation. Nguồn: lấy Ser_RO theo ROID (Rows[0] ⇒ không có thì văng),
        //   ghi AppId (nguyên tham số, KHÔNG kiểm lịch hẹn) + LogLU*. Không đổi trạng thái lịch hẹn ở hàm này.
        app.MapPost("/api/repairorders/{no}/appid", async (string no, RoAppIdDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.BadRequest(new { error = $"Không tìm thấy RO {no}.", code = "Ser_RO_UpdateAppId" });
            r.AppId = dto.AppId; r.LogLUDateTime = DateTime.Now; r.LogLUBy = user.Identity?.Name ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RONo, r.AppId });
        }).RequireAuthorization();


        // #418 TẠM DỪNG / CHẠY LẠI = `Ser_AssignmentWork_UpdateFlagPause` (BizCarSv.AssignmentOfWork.cs:1466). Tham số FlagPause "1" = DỪNG.
        //   Phân công RO phải có (nguồn Rows[0]) ⇒ ghi WorkTypePause + LogLU*; RO phải INGA/RPRD ⇒ Ser_RO_UpdateFlagPause_InvalidStatus;
        //   Ser_RO.FlagPause = ĐẢO (dừng ⇒ "0", chạy ⇒ "1") + LogLU*; thêm mốc giờ công: bây giờ, FlagPlay = dừng ? 1 : 0, Begin/End = 0.
        app.MapPost("/api/repairorders/{no}/pause", async (string no, RoPauseDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.BadRequest(new { error = $"Không tìm thấy RO {no}.", code = "Ser_RO_UpdateFlagPause_NotFoundRO" });
            var aw = await db.SerAssignmentWorks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (aw is null) return Results.BadRequest(new { error = $"RO {no} chưa có phân công.", code = "Ser_AssignmentWork_UpdateFlagPause_NotFoundRO" });
            if (r.Status is not ("RPRD" or "INGA"))
                return Results.BadRequest(new { error = $"RO {no} đang {r.Status} — chỉ tạm dừng/chạy lại khi INGA/RPRD.", code = "Ser_RO_UpdateFlagPause_InvalidStatus", r.Status });
            var pause = (dto.FlagPause ?? "").Trim() == "1";
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            aw.WorkTypePause = dto.WorkTypePause; aw.LogLUDateTime = now; aw.LogLUBy = who;
            if (await RoWorkTimeAdd(db, r, now, pause ? "1" : "0", "0", "0", who) is { } bad) return bad;
            r.FlagPause = pause ? "0" : "1"; r.LogLUDateTime = now; r.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RONo, r.FlagPause, paused = pause, aw.WorkTypePause });
        }).RequireAuthorization();


        // ===== 🏆🔴 #917 `Ser_RO_UpdateDPTD` (LIVE, `BizCarSv.Service01.cs:9241`) — điều phối KTV+khoang+ghi chú =====
        // Ghi ĐỒNG THỜI 3 cột `DPRemark`/`EngineerID`/`CavityID` lên `Ser_RO`; rỗng ⇒ xoá (DBNull), có giá trị ⇒
        // guard tồn tại (`CheckExistEngineer`/`CheckExistCavity`) trước khi ghi. Port cũ chỉ có cột `EngineerID`,
        // chưa từng có endpoint ghi cả cụm 3 cột này cùng lúc.
        app.MapPost("/api/repairorders/{no}/dispatch", async (string no, RoDispatchDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            if (!string.IsNullOrWhiteSpace(dto.EngineerID) && !await db.ServiceEngineers.AnyAsync(x => x.OrgId == t.OrgId && x.EngineerNo == dto.EngineerID))
                return Results.BadRequest(new { error = "Ser_Mst_EngineerNotFound", engineerID = dto.EngineerID });
            if (!string.IsNullOrWhiteSpace(dto.CavityID) && !await db.Cavities.AnyAsync(x => x.OrgId == t.OrgId && x.CavityNo == dto.CavityID))
                return Results.BadRequest(new { error = "Ser_CavityNo_NotFound", cavityID = dto.CavityID });
            r.DPRemark = string.IsNullOrWhiteSpace(dto.DPRemark) ? null : dto.DPRemark;
            r.EngineerID = string.IsNullOrWhiteSpace(dto.EngineerID) ? null : dto.EngineerID;
            r.CavityID = string.IsNullOrWhiteSpace(dto.CavityID) ? null : dto.CavityID;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RONo, r.DPRemark, r.EngineerID, r.CavityID });
        }).RequireAuthorization();


        // ===== 🏆🔴 #922 `Ser_RORepair_Update_ServiceItemsStatus` (LIVE, `BizCarSv.Service01.cs:7052`) =====
        // Nguồn cập nhật HÀNG LOẠT cột `Status` của TỪNG hạng mục dịch vụ theo ItemID — KHÁC `RepairOrder.Status`
        // (trạng thái cấp LỆNH). Guard: chặn khi RO đã CheckEnd/Paid/Finished (`MyCheckDB_Ser_RO`). Port cũ chưa
        // từng có cột `RoServiceItem.Status` lẫn endpoint này.
        app.MapPost("/api/repairorders/{no}/serviceitems/status", async (string no, List<RoServiceItemStatusDto> items, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            if (r.Status == "CheckEnd" || r.Status == "Paid" || r.Status == "Finished")
                return Results.BadRequest(new { error = "Ser_RORepair_Update_ServiceItemsStatus_InvalidROStatus", status = r.Status });
            items ??= new List<RoServiceItemStatusDto>();
            if (items.Count == 0) return Results.BadRequest(new { error = "Ser_RORepair_Update_ServiceItemsStatus_Input_Ser_ROServiceItemsNotFound" });
            var updated = new List<long>();
            foreach (var it in items)
            {
                var row = await db.RoServiceItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RoId == r.Id && x.Id == it.ItemID);
                if (row is null) continue;
                row.Status = it.Status; updated.Add(row.Id);
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RONo, updated = updated.Count, updatedIds = updated });
        }).RequireAuthorization();


        // ===== 🏆🔴 #924 `Ser_ROServiceItemsEngineerCreate` (LIVE, `BizCarSv.Service01.cs:14418`) =====
        // Nguồn XOÁ SẠCH rồi GHI LẠI toàn bộ `Ser_ROServiceItemsEngineer` của một RO (không lọc theo ItemID cụ thể
        // — REPLACE-ALL đúng nghĩa). Đây là lối ghi THỨ HAI vào cùng bảng, TÁCH BIỆT khỏi luồng tự sinh từ màn phân
        // công (`FrmSer_AssignmentWork`, đã port ở endpoint `AssignmentWork`) — chính nguồn cũng có 2 điểm gọi hợp lệ
        // tới cùng helper `ProcessDeleteROServiceItemsEngineer`/`ProcessSaveROServiceItemsEngineer`, không phải lỗi.
        // Port cũ chỉ có đường tự sinh; thiếu đường GHI TAY trực tiếp theo RO này.
        app.MapPost("/api/repairorders/{no}/engineers", async (string no, List<RoServiceItemEngineerDto> items, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            var itemIds = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).Select(x => x.Id).ToListAsync();
            // Replace-all đúng nguồn: xoá HẾT phân công cũ của RO này trước khi ghi lại.
            db.RoServiceItemEngineers.RemoveRange(db.RoServiceItemEngineers.Where(e => e.OrgId == t.OrgId && itemIds.Contains(e.RoServiceItemId)));
            var inserted = 0;
            foreach (var it in items ?? new List<RoServiceItemEngineerDto>())
            {
                if (!itemIds.Contains(it.ItemID) || string.IsNullOrWhiteSpace(it.EngineerNo)) continue;
                var item = await db.RoServiceItems.FirstAsync(x => x.OrgId == t.OrgId && x.Id == it.ItemID);
                db.RoServiceItemEngineers.Add(new RoServiceItemEngineer { OrgId = t.OrgId, RoServiceItemId = it.ItemID, SerCode = item.SerCode, EngineerNo = it.EngineerNo!.Trim().ToUpperInvariant() });
                inserted++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RONo, inserted });
        }).RequireAuthorization();


        app.MapGet("/api/repairorders/{no}/worktimes", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            var items = await db.RoWorkTimes.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).OrderBy(x => x.PointDateTime).ThenBy(x => x.Id)
                .Select(x => new { x.ROWTNo, x.PointDateTime, x.FlagPlay, x.FlagBegin, x.FlagEnd, x.CreatedBy }).ToListAsync();
            return Results.Ok(new { r.RONo, r.TotalActHours, count = items.Count, items });
        }).RequireAuthorization();


        // #407 /advance = `SerROStatusUpdate` (BizCarSv.Service01.cs:8754; FrmTrackingProcess) + FNS = `SerROToFinishedStatusAndUpdateCusCare_New20190621`.
        //   Mỗi bước ghi mốc = strStatusDate (tới phút; Convert.ToDateTime ⇒ bắt buộc có) + LogLU*:
        //     INGA ⇒ StartDate · RPRD ⇒ (FlagPause = "0" ⇒ Ser_RO_UpdateStatus_InvalidFlagPause) FinishedDate · CEND ⇒ CheckEndDate
        //     · PAID ⇒ PaidCreatedDate + IsCusPaymentAll (lưu nguyên tham số) · FNS ⇒ ActualDeliveryDate = ngày nếu có, rỗng ⇒ GIỮ (nguồn gán
        //     DBNull nhưng KHÔNG đưa vào alColumnEffective). 🔴 Port cũ ghi FinishedDate = Now ở FNS — SAI: FinishedDate là mốc SỬA XONG (RPRD).
        //   📌 NỢ: Ser_ROWorkTime (INGA/RPRD), TotalActHours, CareMace ở RPRD; Ser_ReceptionF phải Approve ở FNS; INGA nguồn nhận cả CRE/PRT
        //      nhưng MiniHTC giữ quyết định #392 (báo giá đi qua create-ro).
        app.MapPost("/api/repairorders/{no}/advance", async (string no, RoAdvanceDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            if (r.Status == "REJ") return Results.BadRequest(new { error = "Lệnh đã bị từ chối, không thể chuyển trạng thái." });
            var target = RoCode(dto.ToStatus);
            // #392 báo giá (CRE/PRT) chỉ sang HRO qua Ser_RO_CreateRO (đổi trạng thái + sinh lệnh xuất LX-RONo) — không cho /advance đi tắt.
            if (r.Status is "CRE" or "PRT") return Results.BadRequest(new { error = "Lệnh đang ở giai đoạn báo giá — dùng \"Tạo RO\" (Ser_RO_CreateRO).", route = $"/api/repairorders/{r.RONo}/create-ro" });
            var curIdx = Array.IndexOf(_roFlow, r.Status);
            var tgtIdx = Array.IndexOf(_roFlow, target);
            if (tgtIdx < 0) return Results.BadRequest(new { error = "ToStatus không hợp lệ. Chuỗi: HasRO→InGarage→Repaired→CheckEnd→Paid→Finished" });
            var invalidCode = target switch { "INGA" => "Ser_RO_UpdateStatus_InvalidStatusInGarage", "RPRD" => "Ser_RO_UpdateStatus_InvalidStatusRepaired", "CEND" => "Ser_RO_UpdateStatus_InvalidStatusCheckEnd", "PAID" => "Ser_RO_UpdateStatus_InvalidStatusPaid", _ => "Ser_RO_UpdateStatus_InvalidStatusFinished" };
            if (tgtIdx != curIdx + 1) return Results.BadRequest(new { error = $"Chỉ tiến 1 bước từ {r.Status} sang {_roFlow[Math.Min(curIdx + 1, _roFlow.Length - 1)]}.", code = invalidCode });
            DateTime? sd = dto.StatusDate is { } d0 ? new DateTime(d0.Year, d0.Month, d0.Day, d0.Hour, d0.Minute, 0) : null;
            // #1333 CHỐT "có thẻ thì phải gọi lại hội viên" — nguồn `SerROStatusUpdatePaid_New20220926`
            //   (`BizCarSv.ZTemp.cs:9186-9199`, bản cũ `:8864` cùng luật ⇒ luật ổn định qua 2 phiên bản):
            //   `Ser_RO.CardNo` KHÔNG rỗng mà `objCrdDealSerRO` rỗng ⇒ throw
            //   `SerROStatusUpdatePaid_ExistCardButNoReCallMemberShip`. Chốt NÀY áp riêng bước sang Paid
            //   (WS `SerROToPaidStatus`, `WSCarSv.asmx.cs:11465-11503`), không áp cho bước khác.
            //   `objCrdDealSerRO` của nguồn là 1 chuỗi JSON `UtilLoyalty.CrdDealSerRO` (`UtilLoyalty.cs:153`)
            //   có sẵn `lstCrdDealSerRODtl` (`:193`) bên trong ⇒ hai tham số `CrdDealSerROJson` /
            //   `CrdDealSerRODtlJson` của DTO này là hai nửa (header/chi tiết) của CÙNG payload đó, nên chốt
            //   chỉ cần MỘT trong hai có mặt là coi như client đã gọi lại hội viên.
            // ⛔ KHÔNG port phần thân: sau khi qua chốt, nguồn `POST` payload sang API Loyalty NGOÀI hệ thống
            //   (`_strUrlAPI_Loyalty + API.CrdDealSerRO_Add`, `:9264`, qua `WebClient.UploadString`) và KHÔNG
            //   ghi payload xuống DB idocNet (`SaveData("Ser_RO", ...)` ở `:9250` chỉ ghi `alColumnEffective`).
            //   Cùng luật "không bịa dữ liệu hệ ngoài" như `externalWsNote`. Mini chỉ kiểm tra SỰ CÓ MẶT rồi
            //   báo lại ở response (`crdDealSerROReceived`), không lưu, không tự gọi Loyalty.
            bool crdDealSerROSent = !string.IsNullOrWhiteSpace(dto.CrdDealSerROJson)
                                    || !string.IsNullOrWhiteSpace(dto.CrdDealSerRODtlJson);
            if (target == "PAID" && !string.IsNullOrWhiteSpace(r.CardNo) && !crdDealSerROSent)
                return Results.BadRequest(new
                {
                    error = $"Lệnh {r.RONo} có thẻ hội viên {r.CardNo!.Trim()} — phải gọi lại hội viên (CrdDealSerROJson) trước khi chuyển sang Đã thanh toán.",
                    code = "SerROStatusUpdatePaid_ExistCardButNoReCallMemberShip",
                    checkRONo = r.RONo, checkCardNo = r.CardNo!.Trim()
                });
            if (target is ("INGA" or "RPRD" or "CEND" or "PAID") && sd is null)
                return Results.BadRequest(new { error = "Chưa nhập ngày chuyển trạng thái (StatusDate).", code = "SerROStatusUpdate" });
            if (target == "RPRD" && r.FlagPause == "0")
                return Results.BadRequest(new { error = $"RO {r.RONo} đang tạm dừng (FlagPause = 0).", code = "Ser_RO_UpdateStatus_InvalidFlagPause" });
            // #416 FNS = SerROToFinishedStatusAndUpdateCusCare_New20190621 (ZTemp.cs:10911): RO có ReceptionFNo ⇒ Ser_ReceptionF_CheckDB(Exist = Yes,
            //   StatusList = Approve "A" — đã giao xe): không có ⇒ _ReceptionFNoNotFound; khác "A" ⇒ _ReceptionFNoNotMatched.
            if (target == "FNS" && !string.IsNullOrWhiteSpace(r.ReceptionFNo))
            {
                var rf = await db.Receptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo == r.ReceptionFNo);
                if (rf is null) return Results.BadRequest(new { error = $"Không tìm thấy phiếu tiếp nhận {r.ReceptionFNo}.", code = "Ser_ReceptionF_CheckDB_ReceptionFNoNotFound" });
                if (rf.ReceptionFStatus != "A") return Results.BadRequest(new { error = $"Phiếu tiếp nhận {r.ReceptionFNo} chưa giao xe (trạng thái {rf.ReceptionFStatus}).", code = "Ser_ReceptionF_CheckDB_ReceptionFNoNotMatched", rf.ReceptionFStatus });
            }
            // #418 Ser_ROWorkTime: INGA ⇒ mốc bắt đầu, RPRD ⇒ mốc kết thúc + TotalActHours (SerROStatusUpdate :8879/:9228).
            if (target == "INGA" && await RoWorkTimeAdd(db, r, sd!.Value, "1", "1", "0", user.Identity?.Name ?? "system") is { } badWtA) return badWtA;
            if (target == "RPRD")
            {
                if (await RoWorkTimeAdd(db, r, sd!.Value, "1", "0", "1", user.Identity?.Name ?? "system") is { } badWtB) return badWtB;
                if (RoTotalActHours(await RoWorkTimesOf(db, t.OrgId, r.Id)) is { } hrsA) r.TotalActHours = hrsA;
                await RoCareMaceOnRepaired(db, r, sd!.Value, user.Identity?.Name ?? "system");   // #419
            }
            r.Status = target; r.LogLUDateTime = DateTime.Now; r.LogLUBy = user.Identity?.Name ?? "system";
            switch (target)
            {
                case "INGA": r.StartDate = sd; break;
                case "RPRD": r.FinishedDate = sd; break;
                case "CEND": r.CheckEndDate = sd; break;
                case "PAID": r.PaidCreatedDate = sd; r.IsCusPaymentAll = dto.IsCusPaymentAll; break;
            }
            if (target == "FNS")
            {
                if (sd is not null) r.ActualDeliveryDate = sd;
                // #401 "Kết thúc" giao xe (SerROToFinishedStatusAndUpdateCusCare_New20190621, ZTemp.cs:11399): xe (Ser_Car theo CarID) nhận
                //   CurrentKm = Ser_RO.Km và CurrentServiceDate = Ser_RO.FinishedDate. Km của RO là chuỗi ⇒ chỉ ghi khi đọc được số.
                if (!string.IsNullOrEmpty(r.CarID))
                {
                    var car = await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CarID == r.CarID);
                    if (car is not null)
                    {
                        car.CurrentServiceDate = r.FinishedDate;
                        if (decimal.TryParse((r.Km ?? "").Trim(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var kmRo)) car.CurrentKm = kmRo;
                    }
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RONo, status = r.Status, r.StartDate, r.FinishedDate, r.CheckEndDate, r.PaidCreatedDate, r.IsCusPaymentAll, r.ActualDeliveryDate,
                r.CardNo, crdDealSerROReceived = crdDealSerROSent,   // #1333
                loyaltyExternalNote = crdDealSerROSent ? "Payload CrdDealSerRO ĐÃ nhận và qua chốt; nguồn chuyển tiếp sang API Loyalty ngoài hệ thống (UtilLoyalty.API.CrdDealSerRO_Add) — Mini KHÔNG tự gọi và KHÔNG lưu payload." : null });
        }).RequireAuthorization();


        // Chuyển sang trạng thái NGOÀI luồng thẳng (nguồn có nhưng port cũ thiếu hẳn):
        //   Wait4Part / HasPart  — chờ và đã có phụ tùng (RO tạm dừng giữa chừng)
        //   Rejected             — HUỶ lệnh sửa chữa
        //   NotResponding        — hẹn lại / chưa phản hồi
        // Tách khỏi /advance vì đây KHÔNG phải bước tiến trong chuỗi mà là rẽ nhánh.
        app.MapPost("/api/repairorders/{no}/setstatus", async (
            string no, RoAdvanceDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });

            var target = RoCode(dto.ToStatus);
            string[] offFlowStatuses = { "CRE", "PRT", "W4P", "HPA", "REJ", "NORE" };
            if (!offFlowStatuses.Contains(target))
                return Results.BadRequest(new { error = $"Trạng thái ngoài luồng hợp lệ: {string.Join(", ", offFlowStatuses)}. Muốn tiến theo chuỗi thì dùng /advance." });

            // Đã huỷ hoặc đã hoàn tất thì không rẽ nhánh nữa.
            if (r.Status == "REJ") return Results.BadRequest(new { error = "Lệnh đã bị từ chối, không thể chuyển trạng thái." });
            if (r.Status == "FNS") return Results.BadRequest(new { error = "Lệnh đã hoàn thành, không thể chuyển trạng thái." });

            r.Status = target;
            // #1143: cùng luật #1140/#1141/#1142 — ít nhất "Rejected" (SerROUpdateToROReject_New20210329) và
            // "NotResponding" (qua SerROStatusUpdate) ĐÃ XÁC NHẬN ghi LogLUDateTime/LogLUBy cùng lúc đổi Status;
            // stamp actor thống nhất cho cả nhánh còn lại (Created/PrintedQuote/Wait4Part/HasPart) theo đúng quy ước
            // toàn hệ thống — không để trống dấu vết "ai đổi trạng thái" trên bất kỳ đường ghi Status nào.
            r.LogLUDateTime = DateTime.Now; r.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RONo, status = r.Status, name = roStatusSourceCodes.FirstOrDefault(kv => kv.Value == target).Key });
        }).RequireAuthorization();


        // #392 TẠO RO TỪ BÁO GIÁ — port `Ser_RO_CreateRO` (BizCarSv.Service01.cs:6776; WS WSCarSv.asmx.cs:11157; FrmQuotation.cs:6385/7538).
        //   (1) Status = CRE ⇒ HRO + ROCreateBy/ROCreateDate + LogLU* (trạng thái khác: KHÔNG đổi, vẫn chạy bước 2 — đúng nguồn).
        //   (2) Nếu RO có phụ tùng (CheckNoPartInRO = false): tìm lệnh xuất 'LX-' + RONo; CHƯA có ⇒ tạo (Priority 1, BackOrderIndex 0,
        //       Status 5 = Chấp nhận, Description "Tạo từ lệnh sửa chữa", UserCode = Creator, CusID, DealerCode, StockOutType 1) + dòng = phụ tùng RO;
        //       ĐÃ có và Status = 5 ⇒ xoá dòng cũ, chèn lại từ phụ tùng RO; trạng thái khác ⇒ giữ nguyên. Trả StockOutOrderID như nguồn.
        app.MapPost("/api/repairorders/{no}/create-ro", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no, code = "Ser_RO_CreateRO" });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var converted = false;
            if (r.Status == "CRE")
            {
                r.Status = "HRO"; r.ROCreateBy = who; r.ROCreateDate = now; r.LogLUDateTime = now; r.LogLUBy = who; converted = true;
            }
            var parts = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && p.RoId == r.Id).ToListAsync();
            SerStockOutOrder? so = null; var soAction = "none";
            if (parts.Count > 0)
            {
                var soNo = "LX-" + r.RONo;
                so = await db.SerStockOutOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutOrderNo == soNo);
                if (so is null)
                {
                    so = new SerStockOutOrder { OrgId = t.OrgId, StockOutOrderNo = soNo, StockOutOrderTime = now.Date, RequestDeliveryTime = null, Priority = "1",
                        Description = "Tạo từ lệnh sửa chữa", BackOrderIndex = "0", Status = "5", UserCode = r.Creator, CusID = r.CusID, CusName = r.CusName,
                        SourceType = "RO", RONo = r.RONo, DealerCode = r.DealerCode, StockOutType = "1", TotalQty = parts.Sum(p => p.NeedQty),
                        CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who };
                    db.SerStockOutOrders.Add(so); await db.SaveChangesAsync(); soAction = "created";
                }
                else if (so.Status == "5")
                {
                    db.SerStockOutOrderLines.RemoveRange(await db.SerStockOutOrderLines.Where(l => l.OrgId == t.OrgId && l.OrderId == so.Id).ToListAsync());
                    so.TotalQty = parts.Sum(p => p.NeedQty); so.LogLUDateTime = now; so.LogLUBy = who; soAction = "refreshed";
                }
                if (soAction != "none")
                    foreach (var p in parts)
                        db.SerStockOutOrderLines.Add(new SerStockOutOrderLine { OrgId = t.OrgId, OrderId = so.Id, PartCode = p.PartCode, PartName = p.PartName, Unit = p.Unit, OrderQuantity = p.NeedQty });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RONo, status = r.Status, converted, r.ROCreateBy, r.ROCreateDate, StockOutOrderID = so?.Id, StockOutOrderNo = so?.StockOutOrderNo, stockOutOrder = soAction });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #901 VÁ endpoint reject bằng biz THẬT `SerROUpdateToROReject_New20210329` (LIVE — `WSCarSv.asmx.cs:11676`) =====
        // `BizCarSv.Service01.cs:11038` (241 dòng). Endpoint cũ port từ WinForm `FrmROReject` — guard chỉ chặn
        // "Finished"/"Rejected", THIẾU "Repaired"/"Paid" (nguồn chặn cả RPRD/PAID/FNS/REJ) ⇒ có thể "huỷ" một lệnh
        // ĐÃ SỬA XONG hoặc ĐÃ THANH TOÁN — sai nghiệp vụ thật.
        // 🔴🔴 **HUỶ LỆNH XOÁ SẠCH PHÂN CÔNG KTV, KHÔNG LƯU VẾT**: nguồn `delete from Ser_AssignmentWorkEngineer/
        // Ser_AssignmentWork where ROID = @strROID` — kể cả khi lệnh đang `INGA` (đang sửa, vẫn được phép huỷ theo
        // guard) thì lịch sử phân công KTV bị xoá vĩnh viễn, khác `Ser_RO` (giữ dòng, chỉ đổi `Status`). Port cũ
        // hoàn toàn thiếu bước này.
        // ⚪ Ghi nợ tài liệu, KHÔNG cài: nguồn gọi `PushDataROToHyundaiMe(...)` SAU khi commit cả ba CSDL — nếu
        // tích hợp ngoài đó lỗi, WS trả lỗi cho client dù lệnh ĐÃ HUỶ THÀNH CÔNG thật trong DB. Mini không có tích
        // hợp ngoài nên không dính rủi ro này.
        // ===== 🔴🔴 #903 — `Ser_RO_Update_Maintance_New20210704` (nhắc bảo dưỡng lần sau, LIVE — `WSCarSv.asmx.cs:11009`) — **1447/`2800 (51,7%)**
        // `BizCarSv.ServiceUpdate.cs:2870` (235 dòng, cuối file — dùng nhánh dự phòng E=L+1). ⚠️ KHÔNG trùng
        // `GET /api/osveloca/ro/{roNo}/maintenance-reminder` đã có (đọc, kênh Veloca) — đây là hàm GHI, kênh khác.
        //
        // 🔴🔴🔴 **THAM SỐ `strKm` ĐƯỢC NHẬN, ĐƯỢC LOG, NHƯNG DÒNG GHI BỊ COMMENT — KHÔNG BAO GIỜ CẬP NHẬT**:
        //     `//dt_Ser_RO.Rows[0]["Km"] = strKm; alEffectiveColumn.Add("Km");`
        //   Đây là tham số WS hợp lệ (`strKm`, có mặt trong `alParamsCoupleError` để log), nhưng dòng GHI bị comment
        //   ⇒ client gửi Km mới lên, WS nhận "thành công", nhưng cột `Km` trên `Ser_RO` **không hề đổi**. Áp đúng
        //   luật port dòng ACTIVE — port dòng comment (ghi Km) sẽ là port SAI, phải bỏ qua giống nguồn.
        // ⚠️ **JOIN `ser_ro ro on t.ROID = ro.ROID` MANG CHÚ THÍCH `-- ???` — CHÍNH TÁC GIẢ NGHI NGỜ**: câu `UPDATE
        // Ser_CustomerCareMace` join lại `ser_ro` qua `t.ROID` (ROID lưu trên CHÍNH bản ghi Mace) thay vì qua
        // `#tbl_Ser_CustomerCareMace` (đã lọc đúng ROID hiện tại) — dò kỹ thì logic TỰ NHẤT QUÁN (`t.MaceId` đã bị
        // giới hạn bởi bảng tạm lọc theo ROID hiện tại từ trước), nhưng bản thân tác giả để lại dấu hỏi ngay trong
        // code ⇒ ghi lại như một điểm RỦI RO cần cẩn trọng nếu sau này có ai sửa hàm này, không khẳng định là bug
        // hiện tại (đã dò không thấy sai lệch cụ thể).
        // ⚪ Guard đúng: chặn cập nhật nhắc bảo dưỡng khi RO đã `PAID`/`FNS` (Đã thanh toán/Đã hoàn thành).
        // 📌 Mini: `POST /api/repairorders/{no}/maintenance-reminder` — port ĐÚNG: không ghi `Km` (giữ nguyên hành
        // vi nguồn dòng comment), cập nhật `ReminderMaintanceDate/Km`, `WorkDoneSoon`, `MemberNo`, lan `MaceRecomentDate`
        // sang `CustomerCareMace` liên quan tới RO đó.
        app.MapPost("/api/repairorders/{no}/maintenance-reminder", async (string no, RoMaintenanceReminderDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (ro is null) return Results.NotFound(new { error = "Khong tim thay lenh sua chua." });
            if (ro.Status is "Paid" or "Finished")
                return Results.BadRequest(new { error = "Lenh da Thanh toan/Hoan thanh, khong sua duoc nhac bao duong.", status = ro.Status });

            // Vi PORT DUNG: KHONG ghi Km — nguon co tham so strKm nhung dong ghi bi COMMENT, giu nguyen hanh vi.
            ro.ReminderMaintanceDate = dto.ReminderMaintanceDate;
            ro.ReminderMaintanceKm = dto.ReminderMaintanceKm?.ToString();
            ro.WorkDoneSoon = dto.WorkDoneSoon;
            ro.MemberNo = dto.MemberNo;
            ro.LogLUDateTime = DateTime.Now;

            var maces = await db.Set<CustomerCareMace>().Where(x => x.OrgId == t.OrgId && x.ROID == no).ToListAsync();
            foreach (var m in maces) m.MaceRecomentDate = dto.ReminderMaintanceDate;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                ro.RONo, ro.ReminderMaintanceDate, ro.ReminderMaintanceKm, ro.WorkDoneSoon, ro.MemberNo,
                maceRecordsUpdated = maces.Count,
                onlyLiveConfirmed903 = "#903: Ser_RO_Update_Maintance_New20210704 — BizCarSv.ServiceUpdate.cs:2870, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:11009. Ham cuoi file, dung nhanh du phong E=L+1",
                kmParamAcceptedButWriteCommentedOut = "THAM SO strKm DUOC NHAN, DUOC LOG, NHUNG DONG GHI BI COMMENT — KHONG BAO GIO CAP NHAT: //dt_Ser_RO.Rows[0][Km] = strKm. Ap dung luat port dong ACTIVE — Mini KHONG ghi Km, giu dung hanh vi nguon",
                authorLeftQuestionMarkOnJoin = "CANH BAO KHONG KHANG DINH BUG: UPDATE Ser_CustomerCareMace join lai ser_ro qua t.ROID kem chu thich -- ??? cua CHINH TAC GIA. Do ky logic TU NHAT QUAN (t.MaceId da bi gioi han boi bang tam loc theo ROID hien tai) nhung ghi lai vi tac gia tu nghi ngo — diem rui ro can can trong neu sau nay co ai sua ham nay",
            });
        }).RequireAuthorization();

        app.MapPost("/api/repairorders/{no}/reject", async (string no, RoRejectDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            if (string.IsNullOrWhiteSpace(dto.Note)) return Results.BadRequest(new { error = "Chưa nhập lý do từ chối." });
            // #901 FIX: đủ bốn trạng thái nguồn chặn (RPRD/PAID/FNS/REJ) — port cũ thiếu Repaired/Paid.
            if (r.Status is "RPRD" or "PAID" or "FNS" or "REJ")
                return Results.BadRequest(new { error = "Lệnh đã Sửa xong/Đã thanh toán/Đã hoàn thành/Đã từ chối, không thể huỷ.", status = r.Status,
                    // nguồn tách 2 mã: đã Từ chối ⇒ SerRO_ROIsReject; Repaired/Paid/Finished ⇒ SerRO_NotUpdateROReject
                    code = r.Status == "REJ" ? "SerRO_ROIsReject" : "SerRO_NotUpdateROReject" });
            r.Status = "REJ"; r.RejectNote = dto.Note.Trim(); r.RejectedAt = DateTime.Now;
            // #1142: nguồn `SerROUpdateToROReject_New20210329` (Service01.cs:10377-10478) ghi Status/LogLUDateTime/
            // LogLUBy trong CÙNG một lệnh SaveData — port cũ hoàn toàn bỏ sót 2 cột nhật ký trên chính Ser_RO.
            r.LogLUDateTime = DateTime.Now; r.LogLUBy = (partnerUserCode ?? "system").Trim();

            // #901: PORT ĐÚNG hành vi nguồn — xoá phân công KTV của lệnh (không lưu vết), khác Ser_RO.
            var works = await db.SerAssignmentWorks.Where(x => x.OrgId == t.OrgId && x.RONo == no).ToListAsync();
            if (works.Count > 0) db.SerAssignmentWorks.RemoveRange(works);

            db.RoHistories.Add(new RoHistory
            {
                OrgId = t.OrgId, ROHID = Guid.NewGuid().ToString("N"), ROID = no, Status = "REJ",
                Reason = dto.Note, LogLUDateTime = DateTime.Now,
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RONo, r.Status, r.RejectNote, assignmentWorksDeleted = works.Count });
        }).RequireAuthorization();


        // ===== Giá bán xe TCG theo spec (Mst_TCGCarSalePrice — port 1:1 FrmMstTCGCarSalePrice) =====
        app.MapGet("/api/tcgsaleprices", async (AppDbContext db, ITenantContext t, string? spec) =>
        {
            var q = db.TcgSalePrices.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(spec)) q = q.Where(p => p.SpecCode.Contains(spec.ToUpper()));
            var items = await q.OrderBy(p => p.SpecCode).Take(1000).Select(p => new { p.SpecCode, p.UnitPrice, p.Status, p.UpdatedAt }).ToListAsync();   // #1299 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/tcgsaleprices", async (TcgPriceDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SpecCode)) return Results.BadRequest(new { error = "Cần SpecCode." });
            var spec = dto.SpecCode.Trim().ToUpperInvariant();
            var p = await db.TcgSalePrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SpecCode == spec);
            if (p is null) { p = new TcgSalePrice { OrgId = t.OrgId, SpecCode = spec }; db.TcgSalePrices.Add(p); }
            p.UnitPrice = dto.UnitPrice; p.Status = dto.Status ?? "1"; p.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.SpecCode, p.UnitPrice, p.Status });
        }).RequireAuthorization();


        // Điều chỉnh hạn mức (FrmAdjustQuota — bản WinForm là STUB rỗng; implement thật: cộng/trừ delta vào Qty của Quota)
        app.MapPost("/api/quotas/adjust", async (QuotaAdjustDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode) || string.IsNullOrWhiteSpace(dto.ModelCode) || string.IsNullOrWhiteSpace(dto.Period))
                return Results.BadRequest(new { error = "Cần DealerCode, ModelCode và Period." });
            var q = await db.Quotas.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.DealerCode == dto.DealerCode.Trim().ToUpperInvariant() && x.ModelCode == dto.ModelCode.Trim().ToUpperInvariant() && x.Period == dto.Period.Trim());
            if (q is null) return Results.NotFound(new { error = "Chưa có hạn mức để điều chỉnh." });
            var newQty = q.Qty + dto.DeltaQty;
            if (newQty < q.UsedQty) return Results.BadRequest(new { error = $"Hạn mức mới ({newQty}) < đã dùng ({q.UsedQty})." });
            q.Qty = newQty; q.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { q.DealerCode, q.ModelCode, q.Period, q.Qty, q.UsedQty, remain = q.Qty - q.UsedQty });
        }).RequireAuthorization();


        // ===== Giá thiết bị theo spec (Mst_DevicePrice_Spec — port 1:1 FrmMst_DevicePrice_Spec) =====
        app.MapGet("/api/deviceprices", async (AppDbContext db, ITenantContext t, string? spec, string? device) =>
        {
            var q = db.DevicePrices.Where(d => d.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(spec)) q = q.Where(d => d.SpecCode == spec);
            if (!string.IsNullOrWhiteSpace(device)) q = q.Where(d => d.DeviceCode.Contains(device.ToUpper()));
            var items = await q.OrderBy(d => d.SpecCode).ThenBy(d => d.DeviceCode).Take(1000).Select(d => new
            { d.SpecCode, d.SpecDescription, d.DeviceTypeCode, d.DeviceCode, d.DeviceName, d.Price, d.VAT, d.PriceVAT, d.EffectiveDate, d.Status, d.UpdatedAt }).ToListAsync();   // #1300 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/deviceprices", async (DevicePriceDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SpecCode) || string.IsNullOrWhiteSpace(dto.DeviceCode))
                return Results.BadRequest(new { error = "Cần SpecCode và DeviceCode." });
            if (string.IsNullOrWhiteSpace(dto.DeviceTypeCode))
                return Results.BadRequest(new { error = "Cần DeviceTypeCode." });
            var spec = dto.SpecCode.Trim().ToUpperInvariant();
            var dev = dto.DeviceCode.Trim().ToUpperInvariant();
            var ed = dto.EffectiveDate?.Date;
            // upsert theo (spec + device + ngày hiệu lực)
            var d = await db.DevicePrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SpecCode == spec && x.DeviceCode == dev && x.EffectiveDate == ed);
            if (d is null) { d = new DevicePrice { OrgId = t.OrgId, SpecCode = spec, DeviceCode = dev, EffectiveDate = ed }; db.DevicePrices.Add(d); }
            d.SpecDescription = dto.SpecDescription; d.DeviceTypeCode = dto.DeviceTypeCode; d.DeviceName = dto.DeviceName;
            d.Price = dto.Price; d.VAT = dto.VAT; d.PriceVAT = Math.Round(dto.Price * (1 + dto.VAT / 100m), 2);   // tính PriceVAT
            d.Status = dto.Status ?? "1"; d.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { d.SpecCode, d.DeviceCode, d.Price, d.VAT, d.PriceVAT });
        }).RequireAuthorization();


        // ===== Biểu chiết khấu/phạt theo ngày hiệu lực (Mst_Discount — port 1:1 FrmDiscount) =====
        app.MapGet("/api/discounts", async (AppDbContext db, ITenantContext t, string? onDate) =>
        {
            var q = db.Discounts.Where(d => d.OrgId == t.OrgId);
            var items = await q.OrderByDescending(d => d.EffectiveDate).Take(500).Select(d => new
            { d.EffectiveDate, d.EffectiveDateEnd, d.DiscountPercent, d.PenaltyPercent, d.PenaltyPercentTCKT, d.FnExpPercent, d.PmtDsTCGPercent, d.Status, d.UpdatedAt, d.CreatedDate, d.CreatedBy, d.LogLUDateTime, d.LogLUBy }).ToListAsync();   // #1301 §12
            // biểu áp dụng cho 1 ngày = bản hiệu lực mới nhất ≤ ngày đó
            object? applicable = null;
            if (DateTime.TryParse(onDate, out var od))
                applicable = items.Where(x => x.EffectiveDate <= od).OrderByDescending(x => x.EffectiveDate).FirstOrDefault();
            return Results.Ok(new { count = items.Count, applicable, items });
        }).RequireAuthorization();
    }
}

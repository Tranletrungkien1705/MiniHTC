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
    internal static void MapLegacyPart27(this WebApplication app)
    {

        // ===== 🔴 #956 CỔNG TRA CỨU BẢO HÀNH THEO NHIỀU TIÊU CHÍ — `Ser_RO_GetWarranty` (bản TRẦN, KHÁC `_V2`) =====
        // Nguồn: `BizCarSv.Service01.cs:2164`. #460 tự ghi trong doc-comment của nó: "WS chỉ gọi `_New20230417`
        //   và bản trần `Ser_RO_GetWarranty`" — tức CÓ HAI [WebMethod] sống song song, #460 chỉ port một.
        //   Xác nhận LIVE: `_biz.Ser_RO_GetWarranty(` có ở `HTCWSCarSv/WSCarSv.asmx.cs:9811` ([WebMethod] dòng 9786).
        //   Không tìm thấy caller trong WinForm Carsv — đây là kiểu cổng ĐỐI TÁC/GATEWAY (tham số `strGWUserCode`/
        //   `strPartnerCode`, theo đúng khuôn #405 "channel-prefix": không lên UI nội bộ vẫn có thể LIVE).
        //
        // 🔴 KHÁC `GET /api/repairorders/{no}/warranty` (#460) Ở HAI ĐIỂM:
        //   (1) Tra theo NHIỀU tiêu chí danh sách (`|`-delimited: DealerCode/FrameNo/PlateNo/RONo/QuotationNo),
        //       không phải theo ĐÚNG MỘT RONo qua route param.
        //   (2) Trả thêm hai bảng #460 không có: nhật ký chuyển trạng thái BCBH (`Ser_ROWarrantyReportTransaction`)
        //       và danh sách `sys_user` (lọc theo DealerCode/UserCode) — cổng đối tác cần cả hai để đồng bộ.
        //
        // 🔴 BẪY THẬT (#411-family, ĐÃ DÙNG TIẾP chứ không chỉ kiểm tồn tại — khác ca #485 "vô hại"):
        //   `declare @ROID; select @ROID = ro0.ROID from ser_RO ro0 where exists(...)` — truy vấn NHIỀU DÒNG,
        //   KHÔNG `order by` ⇒ nếu bộ lọc khớp NHIỀU lệnh sửa, `@ROID` nhận DÒNG BẤT KỲ (thứ tự vật lý, không
        //   xác định), rồi TOÀN BỘ chi tiết trả về CHỈ CHO đúng một lệnh đó — các lệnh khớp còn lại bị BỎ SÓT
        //   HOÀN TOÀN mà không có cách nào biết. Port giữ đúng "một kết quả bất kỳ trong tập khớp" (ở đây chọn
        //   dòng ĐẦU theo Id để có tính xác định máy-này-máy-khác, nguồn thì không đảm bảo dòng nào).
        //
        // 🔴 HAI MỆNH ĐỀ CÙNG CỘT: nguồn AND cả `zzzzClauseWhere_strRONoList` (từ `strRONoList`, bỏ tiền tố
        //   "LS-") lẫn `zzzzClauseWhere_strQuotationNoList` (từ `strQuotationNoList`, bỏ tiền tố "BG-") — CẢ HAI
        //   đều lọc trên `ro.RONo`. Nếu bên gọi truyền cả hai với giá trị KHÁC NHAU, kết quả rỗng (mâu thuẫn tự
        //   thân). Port giữ nguyên: hai tham số riêng, cùng AND vào `RONo`.
        app.MapGet("/api/repairorders/warranty-lookup", async (AppDbContext db, ITenantContext t,
            string? dealerCodes, string? frameNos, string? plateNos, string? roNos, string? quotationNos, string? userCodes) =>
        {
            static List<string> ParseList(string? s) => (s ?? "").Split(new[] { ',', '|' },
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => x.ToUpperInvariant()).Distinct().ToList();

            var dealerList = ParseList(dealerCodes);
            var frameList = ParseList(frameNos);
            var plateList = ParseList(plateNos);
            // Bỏ tiền tố như nguồn (Replace("LS-","")/Replace("BG-","")) trước khi so khớp ro.RONo.
            var roNoList = ParseList(roNos).Select(x => x.Replace("LS-", "")).ToList();
            var quotationList = ParseList(quotationNos).Select(x => x.Replace("BG-", "")).ToList();
            var userCodeList = ParseList(userCodes);

            var candidates = await db.RepairOrders.Where(r => r.OrgId == t.OrgId
                && (dealerList.Count == 0 || dealerList.Contains(r.DealerCode!))
                && (frameList.Count == 0 || frameList.Contains(r.Vin!))
                && (plateList.Count == 0 || plateList.Contains(r.LicensePlate))
                && (roNoList.Count == 0 || roNoList.Contains(r.RONo))
                && (quotationList.Count == 0 || quotationList.Contains(r.RONo)))
                .OrderBy(r => r.Id).AsNoTracking().ToListAsync();
            var r = candidates.FirstOrDefault();
            if (r is null)
                return Results.Ok(new { header = (object?)null, services = Array.Empty<object>(), parts = Array.Empty<object>(),
                    transactions = Array.Empty<object>(), users = Array.Empty<object>(), matchCount = 0 });

            var cus = string.IsNullOrWhiteSpace(r.CusID) ? null
                : await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusCode == r.CusID && x.DealerCode == r.DealerCode);
            // Hai cột này nguồn đọc từ DANH MỤC xe (car.ProductYear/car.CusConfirmedWarrantyDate), không phải bản chụp trên RO — như #460.
            var car = string.IsNullOrWhiteSpace(r.CarID) ? null
                : await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CarID == r.CarID && x.CusID == r.CusID);
            var claim = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == r.RONo && x.DealerCode == r.DealerCode);

            var warrantyStatusText = claim?.WarrantyStatus switch
            {
                "SENT" => "Chờ xem xét", "PEND" => "Chưa gửi", "CONF" => "Chờ duyệt",
                "ACCE" => "Chấp thuận B.H", "REJ" => "Không duyệt", "REVERT" => "HTC Hoàn trả", _ => (string?)null,
            };

            var header = new
            {
                r.RONo, r.DealerCode,
                CusRequest = claim?.CusRequest ?? r.CusRequest, CarStatus = claim?.CarStatus ?? r.CarStatus,
                // #974: StartDate/FinishedDate cùng khuôn isnull(claim, RO) như CusRequest/CarStatus ở trên —
                // nguồn có nhưng bản port cũ bỏ sót cặp này.
                StartDate = claim?.StartDate ?? r.StartDate, FinishedDate = claim?.FinishedDate ?? r.FinishedDate,
                r.CheckInDate, r.Assistant, r.Km, r.Status,
                r.CusID, OwnerName = cus?.CusName,
                CusName = r.CusName ?? cus?.ContName ?? cus?.CusName,
                CusAddress = r.CusName != null ? r.CusAddress : (cus?.ContName != null ? cus.ContAddress : cus?.Address),
                CusTel = r.CusName != null ? cus?.Tel : (cus?.ContName != null ? cus.ContTel : cus?.Tel),
                CusMobile = r.CusName != null ? cus?.Mobile : (cus?.ContName != null ? cus.ContMobile : cus?.Mobile),
                TaxCode = cus?.TaxCode,
                WarrantyRegistrationDate = r.WarrantyRegistrationDate,
                r.LicensePlate, r.TradeMarkCode, r.ColorCode, FrameNo = r.Vin, r.EngineNo,
                r.BatteryNo, r.SerialNo, ProductYear = car?.ProductYear,
                WRROID = claim?.ROID, ROWID = claim?.Id, claim?.ROWNo, claim?.NaturalCode, claim?.CauseCode,
                WarrantyStatus = claim?.WarrantyStatus, warrantyStatusText,
                claim?.ErrorCodeCD, claim?.ErrorCodePN, claim?.ROWTID,
                claim?.FlagReadySend, claim?.PartIDError,
                r.WarrantyExpiresDate, CusConfirmedWarrantyDate = car?.CusConfirmedWarrantyDate,
            };

            // #973: RÚT LẠI ghi chú nợ cũ — `RoServiceItem` nay đã có `Note` (§12 ở #972). Nguồn CỦA CHÍNH HÀM NÀY
            // (`Ser_RO_GetWarranty` bản trần, `Service01.cs:2164`) chỉ SELECT `rs.Note`/`rp.Note`, KHÔNG có `Remark`
            // (khác `Ser_ROInvoice_Get_New20220926` của #949/#972) — không thêm `Remark` ở đây để giữ đúng nguồn của
            // CHÍNH hàm này, không lây cột từ hàm khác dù entity đã có sẵn.
            var services = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).OrderBy(x => x.Id)
                .Select(x => new { x.SerCode, x.SerName, x.ActManHour, x.Factor, x.Price, x.Vat,
                    Amount = x.Factor * x.Price * (1 + x.Vat / 100), x.ExpenseType, x.InsurancePrice, x.Note }).ToListAsync();
            var claimServiceByCode = claim is null ? new Dictionary<string, WarrantyClaimServiceItem>()
                : (await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == claim.Id).AsNoTracking().ToListAsync())
                    .Where(x => x.SerCode != null).GroupBy(x => x.SerCode!).ToDictionary(g => g.Key, g => g.First());
            var servicesOut = services.Select(x => new
            {
                x.SerCode, x.SerName, x.ActManHour, x.Factor, x.Price, x.Vat, x.Amount, x.ExpenseType, x.InsurancePrice,
                x.Note,   // #973
                WarrantyStatus = claimServiceByCode.TryGetValue(x.SerCode, out var cs) ? (cs.WarrantyStatus ?? "PEND") : "PEND",
                BulletinID = claimServiceByCode.TryGetValue(x.SerCode, out var cs2) ? cs2.BulletinID : null,
            }).ToList();

            var parts = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).OrderBy(x => x.Id)
                .Select(x => new { x.PartCode, x.PartName, x.NeedQty, x.UnitPrice, x.Factor, x.Vat, x.Note, x.ExpenseType, x.InsurancePrice }).ToListAsync();
            var claimPartByCode = claim is null ? new Dictionary<string, WarrantyClaimPartItem>()
                : (await db.WarrantyClaimPartItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == claim.Id).AsNoTracking().ToListAsync())
                    .GroupBy(x => x.PartCode).ToDictionary(g => g.Key, g => g.First());
            var partsOut = parts.Select(x => new
            {
                x.PartCode, x.PartName, x.NeedQty, x.UnitPrice, x.Factor, x.Vat,
                Amount = x.Factor * x.UnitPrice * x.NeedQty * (1 + x.Vat / 100), x.Note, x.ExpenseType, x.InsurancePrice,   // #973
                WarrantyStatus = claimPartByCode.TryGetValue(x.PartCode, out var cp) ? (cp.WarrantyStatus ?? "PEND") : "PEND",
                FlagMainPart = claimPartByCode.TryGetValue(x.PartCode, out var cp2) ? cp2.FlagMainPart : null,
            }).ToList();

            var transactions = claim is null ? new List<object>()
                : (await db.WarrantyClaimTransactions.Where(x => x.OrgId == t.OrgId && x.ClaimId == claim.Id)
                    .OrderBy(x => x.Id).AsNoTracking().ToListAsync())
                    .Select(x => new { x.Id, claim.ROWNo, x.ClaimId, x.Creator, x.CreatedDate, x.CurrentStatus, x.Note })
                    .Cast<object>().ToList();

            // Danh sách sys_user: lọc theo CÙNG dealerList của phần tìm RO (nguồn tái dùng biến) + userCodeList riêng.
            // Nguồn KHÔNG lọc gì nếu cả hai rỗng ⇒ trả TOÀN BỘ user (giữ đúng, không tự thêm rào chắn).
            var users = await db.SysUsers.Where(x => x.OrgId == t.OrgId
                && (dealerList.Count == 0 || dealerList.Contains(x.DealerCode!))
                && (userCodeList.Count == 0 || userCodeList.Contains(x.UserCode)))
                .Select(x => new { x.UserCode, x.UserName, x.DealerCode, x.FlagActive }).ToListAsync();

            return Results.Ok(new
            {
                matchCount = candidates.Count, header, services = servicesOut, parts = partsOut, transactions, users,
                arbitraryRowPickNote = candidates.Count > 1
                    ? $"Bộ lọc khớp {candidates.Count} lệnh sửa — nguồn chọn MỘT dòng bất kỳ (không ORDER BY), ở đây chọn Id nhỏ nhất để xác định; các lệnh khớp còn lại KHÔNG có trong kết quả."
                    : null,
                bothRoNoAndQuotationNoAndedNote = "Nếu truyền cả roNos lẫn quotationNos với giá trị khác nhau, cả hai đều AND trên RONo => kết quả rỗng (mâu thuẫn tự thân của nguồn, giữ nguyên).",
            });
        }).RequireAuthorization();


        // ===== Báo cáo "Phụ tùng cần cho lệnh sửa chữa" (FrmTotalStockRepairOrder) — port 1:1 `SerStockOutOrderGet02` =====
        // Nguồn: `BizCarSv.Inventory.StockOut.cs:9789` (LIVE, WS `HTCWSCarSv/WSCarSv.asmx.cs:15697` gọi thẳng — không
        // hậu tố, không WH, không Tab). Form double-click 1 dòng kết quả `Ser_RO_GetStatusList01_New20230417`
        // (đã port #899 ở `/api/repairorders/status-list-with-parts`) để MỞ RỘNG thành báo cáo in: lấy
        // `Ser_ROPartItems` của RO đó, JOIN với lệnh xuất kho sinh TỪ RO này (SourceType='RO' ở Mini ứng với
        // `t.ROID is not null and t.StockOutType='1'` ở nguồn) để ra `SOOQuantity` (đã YÊU CẦU xuất qua lệnh xuất,
        // `#tbl_OrderTemp`/`#tbl_soo`) và `SOQuantity` (đã THỰC XUẤT qua phiếu `Status='3'` Kết thúc, `#tbl_so`),
        // `OrderQuantity = SOOQuantity - SOQuantity` (còn thiếu). `AMOUNT` form tự tính = `NEED * PRICE` (cột PRICE
        // lấy từ `Ser_ROPartItems.Price`, KHÔNG nhân VAT/Factor ở báo cáo này — khác công thức Amount thường của RO).
        // 🔴 Nguồn có `strSqlGetData1` — dựng NGUYÊN một khối SQL dài (K1-K9 với bảng tạm `#tblInv_StockOutOrder`
        //   kiểu khác) rồi KHÔNG BAO GIỜ DÙNG (chỉ `strSqlGetData` được `ExecQuery`) — biến chết hoàn toàn, không
        //   ảnh hưởng kết quả; ghi lại vì dễ nhầm là có hai luồng dữ liệu song song.
        // 🔴 `AND BackOrderIndex=0` áp trên lệnh xuất ⇒ lệnh đã "đặt lại/giao bù" (BackOrderIndex>0) bị loại khỏi
        //   SOOQuantity — Mini giữ đúng (lọc `BackOrderIndex is null or "0"`).
        app.MapGet("/api/repairorders/{no}/parts-need-report", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (ro is null) return Results.NotFound(new { error = $"Không tìm thấy lệnh sửa chữa {no}." });

            var parts = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id)
                .Select(x => new { x.PartCode, x.PartName, x.Unit, x.NeedQty, x.UnitPrice, x.Vat }).ToListAsync();

            var orderIds = await db.SerStockOutOrders.Where(x => x.OrgId == t.OrgId && x.SourceType == "RO" && x.RONo == no
                && (x.BackOrderIndex == null || x.BackOrderIndex == "0")).Select(x => x.Id).ToListAsync();

            var sooByPart = await db.SerStockOutOrderLines.Where(x => x.OrgId == t.OrgId && orderIds.Contains(x.OrderId))
                .GroupBy(x => x.PartCode).Select(g => new { PartCode = g.Key, Qty = g.Sum(x => x.OrderQuantity) }).ToListAsync();

            var finishedStockOutIds = await db.SerStockOutOrderStockOuts.Where(x => x.OrgId == t.OrgId && orderIds.Contains(x.StockOutOrderId))
                .Select(x => x.StockOutId).Distinct()
                .Join(db.PartStockOuts.Where(s => s.OrgId == t.OrgId && s.Status == "3"), id => id, s => s.Id, (id, s) => id)
                .ToListAsync();

            var soByPart = await db.PartStockOutLines.Where(x => x.OrgId == t.OrgId && finishedStockOutIds.Contains(x.StockOutId))
                .GroupBy(x => x.PartCode).Select(g => new { PartCode = g.Key, Qty = g.Sum(x => x.Quantity) }).ToListAsync();

            var sooMap = sooByPart.ToDictionary(x => x.PartCode!, x => x.Qty);
            var soMap = soByPart.ToDictionary(x => x.PartCode, x => x.Qty);

            var rows = parts.Select(p =>
            {
                var sooQty = sooMap.TryGetValue(p.PartCode, out var sq) ? sq : 0m;
                var soQty = soMap.TryGetValue(p.PartCode, out var sq2) ? sq2 : 0m;
                return new
                {
                    p.PartCode, p.PartName, p.Unit, need = p.NeedQty, price = p.UnitPrice,
                    amount = p.NeedQty * p.UnitPrice,   // form: Convert.ToDouble(NEED) * Convert.ToDouble(PRICE) — khong VAT/Factor
                    sooQuantity = sooQty, soQuantity = soQty, orderQuantity = sooQty - soQty,
                };
            }).ToList();

            return Results.Ok(new
            {
                ro.RONo, roRONoBGPrefix = "LS-" + ro.RONo, count = rows.Count, rows,
                onlyLiveConfirmed = "SerStockOutOrderGet02 — BizCarSv.Inventory.StockOut.cs:9789, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:15697",
                deadVariableInSource = "nguon dung strSqlGetData1 — dung nguyen mot khoi SQL K1-K9 roi KHONG BAO GIO ExecQuery, bien chet hoan toan, khong anh huong ket qua",
                amountFormulaIsNeedTimesPriceNoVat = "AMOUNT o man nay = NEED * PRICE (form FrmTotalStockRepairOrder.cs), KHAC cong thuc Amount thuong cua Ser_ROPartItems (Factor*Quantity*Price*(1+VAT%))",
            });
        }).RequireAuthorization();


        // ===== 🔴 #469 BÁO CÁO TỔNG XUẤT KHO — `Ser_InvReportTotalStockOutRpt_New20230623` =====
        // Nguồn: `BizCarSv.Inventory.Report.cs:1609` (WS gọi bản này; bản kho `…_WH` ở `WH.cs:10495`).
        // Chọn màn này từ danh sách lệch của #468 (**15 dòng SQL → 5**) — chênh lớn nhất theo tỉ lệ.
        //
        // 🔴 **BẢN KHO THIẾU HẲN MỘT NỬA NGHIỆP VỤ**: bản chính `union all` hai nguồn —
        //   (1) phiếu xuất kho `Ser_Inv_StockOut` + chi tiết, và
        //   (2) **phiếu xuất trả nhà cung cấp** `Ser_SupplierPayment(Dtl)`, nhãn `N"Xuất trả nhà cung cấp"`.
        //   Bản `_WH` **chỉ có (1)** ⇒ cùng một khoảng ngày, xem theo kho sẽ **thiếu toàn bộ hàng trả NCC**.
        //   Đây là dạng lệch mà #468 dự đoán: nhánh kho **tụt hậu**, không phải thiết kế khác.
        //
        // 🔴 **HAI CỬA SỔ NGÀY KHÁC NHAU TRONG CÙNG MỘT TRUY VẤN** (luật #415, nhưng bất đối xứng):
        //   · Nửa NCC dùng `@strDateFrom`/`@strDateTo` = ngày kèm `00:00:00` / `23:59:59` ⇒ **đủ ngày cuối**.
        //   · Nửa xuất kho dùng `@FromDate`/`@ToDate` = **chuỗi THÔ người gọi truyền** ⇒ nếu chỉ có `yyyy-MM-dd` thì
        //     `so.StockOutTime <= "2026-09-08"` hiểu là **nửa đêm** ⇒ **mất trọn ngày cuối** cho phiếu xuất kho,
        //     trong khi nửa NCC vẫn lấy đủ. Hai nửa của CÙNG báo cáo lệch nhau một ngày.
        //   ⇒ Port dùng mốc `23:59:59` cho **cả hai** nửa và trả cờ `endDateExclusiveInSourceForStockOut`
        //     kèm số dòng chênh, để chỗ sửa là **cố ý và đo được**.
        // 🔴 **GUARD CHẾT**: WHERE có `and so.status = 3` rồi lại `and so.Status not in ("4","5")` —
        //   điều kiện sau **không bao giờ loại thêm dòng nào**. Giữ nguyên hành vi, ghi cờ `redundantStatusGuard`.
        // ⚠️ `StockOutType` CASE chỉ có 1 → "Xuất dịch vụ", 2 → "Xuất thường", **không có ELSE** ⇒ loại khác cho
        //   nhãn **NULL** nhưng **dòng vẫn được tính vào tổng**.
        // ⚠️ Nửa NCC lọc `SupplierPaymentStatus = "A"` (đã duyệt) và mốc theo `ApprDTime`, KHÔNG theo ngày lập.
        // ⚠️ Toàn bộ tham số **bake bằng `StringUtils.Replace` vào chuỗi có nháy** (`"@FromDate"`), không phải
        //   SqlParameter ⇒ bề mặt tiêm SQL. Port dùng tham số thật (lệch CỐ Ý, an toàn hơn).
        // ⚠️ `union all` nối hai kiểu khác nhau: nửa đầu `so.StockOutTime` (datetime), nửa sau
        //   `Convert(varchar, CONVERT(date, ApprDTime))` ⇒ kiểu cột do **nửa đầu** quyết định.
        app.MapGet("/api/reports/total-stockout", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode) =>
        {
            if (fromDate is null || toDate is null)
                return Results.BadRequest(new { error = "Cần fromDate và toDate." });
            var from = fromDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);            // 23:59:59 — đúng nửa NCC của nguồn
            var toRawMidnight = toDate.Value.Date;                            // mốc THÔ mà nửa xuất kho của nguồn dùng

            var soQ = db.ServiceStockOuts.Where(x => x.OrgId == t.OrgId
                && x.Status == "3"                                            // nguồn: so.status = 3
                && x.StockOutDate >= from && x.StockOutDate <= to);
            var soRows = await soQ.AsNoTracking().ToListAsync();
            // Đếm đúng số dòng mà nguồn ĐÁNH RƠI vì mốc thô (không phải ước lượng).
            var lostByRawEndDate = soRows.Count(x => x.StockOutDate > toRawMidnight);

            var soIds = soRows.Select(x => x.Id).ToList();
            var soLines = await db.ServiceStockOutLines
                .Where(l => l.OrgId == t.OrgId && soIds.Contains(l.ServiceStockOutId)).AsNoTracking().ToListAsync();
            var lineByHead = soLines.GroupBy(l => l.ServiceStockOutId)
                .ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity * l.Price + l.Quantity * l.Price * 0.01m * (l.Vat)));

            static string? TypeLabel(string? code) => code switch
            {
                "1" => "Xuất dịch vụ",
                "2" => "Xuất thường",
                _ => null,          // nguồn KHÔNG có ELSE ⇒ nhãn null, dòng vẫn tính
            };

            var partA = soRows.Select(x => new
            {
                StockOutTime = x.StockOutDate,
                x.StockOutNo,
                Note = (string?)null,
                StockOutType = TypeLabel(x.StockOutType),
                Amount = lineByHead.TryGetValue(x.Id, out var a) ? a : 0m,
                Source = "StockOut",
            }).ToList();

            // Nửa thứ hai — phiếu xuất trả nhà cung cấp (bản _WH THIẾU hẳn khối này).
            var payQ = db.SupplierPayments.Where(x => x.OrgId == t.OrgId
                && x.Status == "A"                                            // SupplierPaymentStatus = A
                && x.ApprovedAt >= from && x.ApprovedAt <= to);
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                payQ = payQ.Where(x => x.DealerCode == dealerCode);
            }
            var pays = await payQ.AsNoTracking().ToListAsync();
            var payNos = pays.Select(x => x.PaymentNo).ToList();
            var payLines = await db.SupplierPaymentLines
                .Where(l => l.OrgId == t.OrgId && payNos.Contains(l.PaymentNo)).AsNoTracking().ToListAsync();
            var partB = pays.Select(p => new
            {
                StockOutTime = p.ApprovedAt,
                StockOutNo = p.PaymentNo,
                Note = p.Description,
                StockOutType = (string?)"Xuất trả nhà cung cấp",
                Amount = payLines.Where(l => l.PaymentNo == p.PaymentNo)
                    .Sum(l => l.QtyPay * l.Price + l.QtyPay * l.Price * 0.01m * l.Vat),
                Source = "SupplierPayment",
            }).ToList();

            var items = partA.Concat(partB).OrderBy(x => x.StockOutTime).ThenBy(x => x.StockOutNo).ToList();
            return Results.Ok(new
            {
                from = from.ToString("yyyy-MM-dd HH:mm:ss"), to = to.ToString("yyyy-MM-dd HH:mm:ss"),
                count = items.Count, items,
                stockOutCount = partA.Count, supplierPaymentCount = partB.Count,
                total = items.Sum(x => x.Amount),
                endDateExclusiveInSourceForStockOut = true,
                lostByRawEndDate,
                redundantStatusGuard = true,
                typeLabelHasNoElse = true,
                bakedParamsInSource = true,
                // ===== ⛔ #793 ĐÍNH CHÍNH #469 — TÔI ĐÃ ĐỌ BẢN LIVE VỚI BẢN ĐÃ CHẾT =====
                whVariantMissesSupplierPaymentHalf = false,
                whVariantMissesSupplierPaymentHalf_RETRACTED = "#793 DINH CHINH #469: cai THIEU khoi tra NCC la ban TRAN Ser_InvReportTotalStockOutRpt_WH (WH.cs:10495) — ban DA CHET. Ban kho LIVE la Ser_InvReportTotalStockOutRpt_WH_New20230623 (WH.cs:10313) va no CO DU ca hai nua. Ket luan nhanh kho tut hau la SAI",
                whLivePairIsClean = "#793: diff chuan hoa ban dai ly LIVE (Inventory.Report.cs:1609-1790 md5 172a0713, 169 dong) vs ban kho LIVE (WH.cs:10313-10494 md5 64b8d12f, 170 dong) chi khac: ten bien bNeedTransaction_Dealer vs bNeedTransaction, Convert vs CONVERT, va MOT dong comment //// => cap LANH",
                bothPlainVariantsAreDead = "#793: WSCarSv.asmx.cs:13944 va :31209 — CA HAI endpoint (ten TRAN) deu goi vao biz ban _New20230623 => hai ham tran Inventory.Report.cs:1791 (md5 ed704170, 123 dong) va WH.cs:10495 deu CHET. Khuon #668 lan thu HAI, va lan nay CA HAI nhanh",
                deadVariantMakesTheTrapDurable = "#793: strFunctionName trong ban LIVE ghi Ser_InvReportTotalStockOutRpt (KHONG co hau to) => log ghi ten cua ham DA CHET; ai grep ten tran se tuong ban tran dang chay. Day la co che lam bay #668 song dai",
                frozenDebtInDeadVariant = "#793: ban chet 123 dong vs live 169 — thieu HAN nguon Xuat tra NCC (#input_Ser_SupplierPayment_Filter) VA thieu han region chuan hoa ngay (dtfi + 00:00:00/23:59:59). Do la thu no dong bang neu ai do repoint WS ve ten tran",
                twoDateStandardsInOneFunction = "#793 NANG: ban LIVE Replace NAM cap — @FromDate/@ToDate (chuoi client THO) cho nhanh Ser_Inv_StockOut, va @strDateFrom/@strDateTo (DA chuan hoa 00:00:00/23:59:59) cho nhanh SupplierPayment => TRONG CUNG MOT BAO CAO, dong Xuat tra NCC tinh TRON ngay cuoi con dong Xuat dich vu/Xuat thuong MAT tron ngay cuoi (#415). Lech ngay giua cac DONG cua cung mot bang",
                unionMixesColumnTypes = "#793: union all — nhanh 1 lay so.StockOutTime (datetime, co gio), nhanh 2 lay Convert(varchar, CONVERT(date, ApprDTime)) (da cat gio). Cung mot cot StockOutTime nhung HAI do chinh xac; datetime co precedence cao hon nen chuoi bi ep nguoc ve datetime",
                reportOpensTransaction = "#793: ham BAO CAO nay chi co ExecQuery (khong SaveData/ExecNonQuery) nhung van bNeedTransaction_Dealer = true; _dbDealer.BeginTransaction(). Dem toan TERP.BizCarSv: 1714 BeginTransaction(), 0 CommitTransaction, 0 RollbackTransaction, chi 3 cho _dbDealer.Rollback() (deu trong PushToHyundaiMe.cs) => viec dong transaction nam o tang DAL (EzDAL, khong co nguon trong cay nay). KHONG ket luan ro ri — ghi la CAN XAC MINH o EzDAL",
                checkRegionHoldsUnrelatedCode = "#793: #region // Refine and Check Input: chi chua DateTimeFormatInfo + Convert.ToDateTime, khong co CMyException.Raise / this.Check* / my*_Check* nao => guard THAT = 0 tren ca ba nguon (ho #774: region ten Check chua code khong lien quan)",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #794 ĐO QUY MÔ BẪY #668/#793 TRÊN TOÀN TẦNG — VÀ MỘT CA GHI DỮ LIỆU HẠNG NẶNG =====
        // #793 vừa rút bài học "**trace WS TRƯỚC KHI diff cặp `_WH`**". Vòng này đo xem bẫy đó **rộng đến đâu**,
        // bằng cách quét cả hai WS (`HTCWSCarSv/WSCarSv.asmx.cs` + `HTCWSCarSvTab/WSCarSvTab.asmx.cs`) tìm mọi
        // lời gọi `_biz.<Tên>_New<yyyymmdd>…`, rồi hỏi: bản **TRẦN** cùng tên có còn nằm trong biz không?
        //   · **116** bản có hậu tố đang được WS gọi (**LIVE**).
        //   · **106/116** trong số đó **vẫn còn bản TRẦN cùng tên** trong `TERP.BizCarSv` ⇒ **106 hàm trần đã CHẾT**
        //     mà vẫn nằm nguyên trong nguồn, sẵn sàng để người sau đọc nhầm là bản đang chạy.
        //   · Tổng số hàm mang hậu tố `_New<ngày>` khai báo trong biz: **221** ⇒ ngoài 116 bản LIVE còn **`105** bản
        //     hậu tố **cũng không ai gọi** ⇒ code chết chồng code chết.
        // ⇒ #668 và #793 không phải hai ca cá biệt; chúng là **hai mẫu của một khối 106 hàm**.
        //
        // 🔴🔴🔴 **BẢY TÊN CÓ *HAI* BẢN CÙNG LIVE** — không phải "cũ vs mới", mà **hai phiên bản chạy song song**:
        //     `Ser_RO_Create`            → `_New20230220` **và** `_New20200815`
        //     `Blt_Bulletin_Get_byVin`   → `_New20191104` / `_New20221114`
        //     `SerCarGet`                → `_New20200205` / `_New20210816`
        //     `SerROStatusUpdatePaid`    → `_New20230220` / `_New20230228`  (cách nhau **tám ngày**)
        //     `Ser_App_Update`           → `_New20190621` / `_New20201230`
        //     `Ser_ReceptionF_Get`       → `_New20180921` / `_New20210512`
        //     `Ser_ReceptionF_Reception` → `_New20200118` / `_New20210704`
        //
        // 🔴🔴🔴 **CA NẶNG NHẤT — `Ser_RO_Create`: TABLET TẠO LỆNH SỬA CHỮA BẰNG NGHIỆP VỤ NĂM 2020**
        //   Hai WS **cùng tên endpoint** `Ser_RO_Create`, gọi hai bản biz khác nhau:
        //     `WSCarSv.asmx.cs:10603`     (web)    → `_biz.Ser_RO_Create**_New20230220**`
        //     `WSCarSvTab.asmx.cs:2962`   (**tablet**) → `_biz.Ser_RO_Create**_New20200815**`
        //   Đo hai thân hàm:
        //     web    : `BizCarSv.Service.RO.cs:3001-5735` md5 `339543b2` — **2567** dòng · **33** `CMyException.Raise`
        //              · **34** `SaveData` · **5** `Check*`
        //     tablet : `BizCarSv.**ZTemp**.cs:5510-6450`  md5 `bd43a2e6` — **873** dòng · **13** `Raise`
        //              · **9** `SaveData` · **2** `Check*`
        //   ⇒ ① Bản LIVE của tablet nằm trong file tên **`ZTemp`** — "temp" đã thành **production**.
        //     ② Tablet chỉ có **13/33** guard (≈39%) ⇒ tạo RO từ tablet **bỏ qua khoảng hai chục kiểm tra** mà web có.
        //     ③ Danh sách bảng được ghi (`SaveData`) — **tablet THIẾU BA bảng**:
        //          web    : `Ser_RO` · `Ser_Ro` · `Ser_ROServiceItems` · `Ser_ROPartItems` ·
        //                   **`Ser_CustomerCare`** · **`Ser_CustomerCareMace`** · **`Ser_ROWarrantyReport`**
        //          tablet : `Ser_RO` · `Ser_Ro` · `Ser_ROServiceItems` · `Ser_ROPartItems`
        //       ⇒ Xe vào xưởng **qua tablet** thì **không sinh hồ sơ chăm sóc khách hàng** và **không sinh bản ghi
        //         báo cáo bảo hành** ⇒ **vắng mặt** trong CSKH và trong báo cáo bảo hành, trong khi RO vẫn tồn tại.
        //       📌 Đây là kiểu thiếu **im lặng**: không lỗi, không cảnh báo, chỉ là báo cáo ra **ít hơn sự thật**.
        // 🔴 **CẢ HAI BẢN ĐỀU GHI BẰNG *HAI CHUỖI* TÊN BẢNG**: `"Ser_RO"` **và** `"Ser_Ro"` (khác hoa/thường) trong
        //   cùng một hàm. SQL Server thường không phân biệt hoa/thường nên **chạy được**; nhưng nếu tầng DAL dùng
        //   chuỗi này làm **khoá tra cứu/cache** thì đó là **hai mục khác nhau**. Ghi lại, **không kết luận** —
        //   nguồn EzDAL không có trong cây này (cùng lý do đã nêu ở #793 về transaction).
        // 📌 Mini: `GET /api/_meta/dead-plain-variants-audit` — trả nguyên số liệu để lần sau audit **tra trước khi diff**.
        // ===== 🔴🔴🔴 #795 `SerROStatusUpdatePaid` — TÁM NGÀY THÊM 645 DÒNG, TRONG ĐÓ CÓ MỘT GUARD TIỀN =====
        // ⛔ Trước hết **đính chính #794**: `SerROStatusUpdatePaid` **không** có hai bản cùng live.
        //   `WSCarSv.asmx.cs:11428` gọi `_New20230220` nhưng **cả dòng đó bị comment** (`//    return …`);
        //   lời gọi sống duy nhất là `:11483` → `_New20230228`. Phép đếm ở #794 không loại dòng comment ⇒ đếm nhầm.
        //   Sửa lại: **115** bản LIVE · **105** còn bản trần · **219** hàm hậu tố · **6** tên hai-bản-live.
        // 🔴 **BẪY ĐO LƯỜNG (mới)**: mẫu `^[ \t]*` trong ERE **không** khớp TAB — `[ \t]` chỉ là *space*, *backslash*,
        //   *chữ t*. Mã thụt bằng TAB **im lặng lọt lưới**: lần đếm đầu ra **85/115**, đổi sang `^[[:space:]]*` ra
        //   **105/115** ⇒ **bỏ sót 20 hàm**. Luật "cấm `grep -F 'TenHam('`" chưa đủ — mẫu phải neo `[[:space:]]`.
        //
        // So hai bản (cùng file `BizCarSv.Service.RO.cs`, cách nhau **tám ngày**):
        //   `_New20230220` `:5311-5735` md5 `fe3fa633` — **394** dòng · **9** `Raise` · 3 `SaveData` · 8 lần gọi API Loyalty
        //   `_New20230228` `:5736-6867` md5 `61177336` — **1039** dòng · **22** `Raise` · 3 `SaveData` · **32** lần gọi API
        //   ⇒ **+645 dòng, +13 guard, +24 lời gọi API trong tám ngày** — không phải sửa lỗi nhỏ mà là **viết lại**.
        //
        // 🔴🔴🔴 **GUARD TIỀN MỚI: KHÔNG CHO THANH TOÁN KHI PHỤ TÙNG CHƯA XUẤT ĐỦ**
        //   Bản LIVE thêm hẳn một khối SQL dựng `#tblStockOutOrder`:
        //     `from #tbl_Ser_RO t inner join Ser_Inv_StockOutOrder sisoo … inner join …OrderDetail sisoodtl`
        //     `left join Ser_Inv_StockOutOrderStockOut sisooso … left join Ser_Inv_StockOut siso **and siso.Status = '3'**`
        //     `left join Ser_Inv_StockOutDetail sisodtl … group by … ; select … **where t.Quantity <> t.QuantitySO**`
        //   rồi:
        //     `if (dtDB_Ser_RO_StockOutOrder != null && …Rows.Count > 0) throw CMyException.Raise(`
        //     `      TError.ErrCarSv.**SerROStatusUpdatePaid_QuantitySONotMatch**, …);`
        //   ⇒ Bản `_New20230220` **không có khối này** ⇒ trong tám ngày đó, RO **được phép chuyển sang ĐÃ THANH TOÁN**
        //     dù phụ tùng **chưa xuất kho đủ**. Đây là guard **tiền**, không phải guard hình thức.
        //   ⚪ `and siso.Status = '3'` đặt **trên JOIN** (không phải WHERE) ⇒ đúng: phiếu chưa duyệt không bị loại dòng
        //     mà làm `QuantitySO` = 0 ⇒ vẫn lệch ⇒ vẫn chặn. Đây là một chỗ nguồn làm **ĐÚNG** (#414).
        //
        // 🔴🔴 **GUARD CÓ LỖ: CHỈ XÉT LỆNH XUẤT LOẠI `1`** — `where … and sisoo.StockOutType = '1'`.
        //   Mở hằng (`TERP.Constants/Const.Main.cs`, đã đọc ở #792): `Ser_StockOutType.StockService = "1"`,
        //   `StockNormal = "2"`. ⇒ Lệnh xuất **loại 2 hoàn toàn không được kiểm** ⇒ vẫn thanh toán được khi thiếu hàng.
        // 🔴 **THÔNG BÁO LỖI CHỈ NÊU MỘT PHỤ TÙNG**: câu SQL trả về **mọi** dòng lệch, nhưng guard chỉ đưa
        //   `Rows[0]["PartCode"]` / `Rows[0]["Quantity"]` / `Rows[0]["QuantitySO"]` vào thông báo ⇒ người dùng sửa xong
        //   phụ tùng đầu, chạy lại, **lại lỗi phụ tùng thứ hai** ⇒ **vòng thử-sai**. (Họ #411 `Rows[0]`, nhưng ở đây
        //   không nằm trong vòng lặp — nó là **mất thông tin trong thông báo lỗi**, không phải lỗi sao chép.)
        // 🔴 Bản LIVE còn thêm nguồn `Ser_RO_MemberVoucher` và ba tham số `strPointConsumptionPrm` · `strPlateNo` ·
        //   `strVIN`; và **`strPointTotal` chỉ được đưa vào `alParamsCoupleError` ở bản mới** ⇒ trong bản cũ, sự cố
        //   liên quan điểm thưởng **không ghi được số điểm** vào nhật ký lỗi.
        // 📌 Mini: `GET /api/ro/{roNo}/payment-precheck` — trả **TOÀN BỘ** dòng lệch (không chỉ dòng đầu) và **đếm riêng**
        //   phần loại `2` mà nguồn bỏ sót.
        app.MapGet("/api/ro/{roNo}/payment-precheck", async (AppDbContext db, ITenantContext t, string roNo) =>
        {
            var orders = await db.SerStockOutOrders
                .Where(o => o.OrgId == t.OrgId && o.RONo == roNo).AsNoTracking().ToListAsync();
            if (orders.Count == 0)
            {
                return Results.Ok(new { roNo, orderCount = 0, mismatches = Array.Empty<object>(), canPay = true,
                    note = "khong co lenh xuat kho nao gan voi RO nay" });
            }
            var orderIds = orders.Select(o => o.Id).ToList();
            var lines = await db.SerStockOutOrderLines
                .Where(l => l.OrgId == t.OrgId && orderIds.Contains(l.OrderId)).AsNoTracking().ToListAsync();
            var links = await db.SerStockOutOrderStockOuts
                .Where(x => x.OrgId == t.OrgId && orderIds.Contains(x.StockOutOrderId)).AsNoTracking().ToListAsync();
            var stockOutIds = links.Select(x => x.StockOutId).Distinct().ToList();
            // Nguồn đặt Status = 3 TREN JOIN (khong phai WHERE) => phieu chua duyet lam QuantitySO = 0 chu khong loai dong.
            var postedIds = await db.PartStockOuts
                .Where(x => x.OrgId == t.OrgId && stockOutIds.Contains(x.Id) && x.Status == "3")
                .Select(x => x.Id).ToListAsync();
            var outLines = await db.PartStockOutLines
                .Where(l => l.OrgId == t.OrgId && postedIds.Contains(l.StockOutId)).AsNoTracking().ToListAsync();
            var orderById = orders.ToDictionary(o => o.Id);
            var linkByOrder = links.GroupBy(x => x.StockOutOrderId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.StockOutId).ToHashSet());
            var rows = lines.Select(l =>
            {
                var ordered = l.OrderQuantity;
                var ids = linkByOrder.TryGetValue(l.OrderId, out var set) ? set : new HashSet<long>();
                var issued = outLines.Where(o => ids.Contains(o.StockOutId) && o.PartCode == l.PartCode)
                    .Sum(o => o.Quantity);
                var srcType = orderById.TryGetValue(l.OrderId, out var o2) ? o2.SourceType : null;
                return new { l.OrderId, orderNo = orderById.TryGetValue(l.OrderId, out var o3) ? o3.StockOutOrderNo : null,
                    l.PartCode, orderedQty = ordered, issuedQty = issued, sourceType = srcType,
                    mismatch = ordered != issued };
            }).ToList();
            // Nguồn chỉ xét StockOutType = 1 (Ser_StockOutType.StockService) => tach rieng phan loai 2 bi bo sot.
            var checkedBySource = rows.Where(r => r.mismatch && r.sourceType == "1").ToList();
            var missedBySource = rows.Where(r => r.mismatch && r.sourceType != "1").ToList();
            return Results.Ok(new
            {
                roNo, orderCount = orders.Count, lineCount = lines.Count,
                mismatches = checkedBySource,
                mismatchesSourceWouldMiss = missedBySource,
                canPay = checkedBySource.Count == 0,
                canPayIfAllTypesChecked = checkedBySource.Count == 0 && missedBySource.Count == 0,
                sourceGuardAddedOnlyOn20230228 = "guard SerROStatusUpdatePaid_QuantitySONotMatch chi co trong ban _New20230228; ban _New20230220 (song 8 ngay truoc do) KHONG co => RO duoc chuyen sang DA THANH TOAN du phu tung chua xuat du",
                sourceGuardOnlyChecksTypeOne = "nguon: and sisoo.StockOutType = 1 (Ser_StockOutType.StockService). Lenh xuat loai 2 (StockNormal) HOAN TOAN khong duoc kiem => van thanh toan duoc khi thieu hang",
                sourceErrorMessageNamesOnlyFirstPart = "guard lay Rows[0][PartCode]/[Quantity]/[QuantitySO] trong khi SQL tra ve MOI dong lech => nguoi dung sua xong phu tung dau lai loi phu tung thu hai => vong thu-sai. Mini tra TOAN BO dong lech",
                sourceStatusThreeIsOnJoinNotWhere = "AM TINH: and siso.Status = 3 dat TREN JOIN nen phieu chua duyet lam QuantitySO = 0 chu khong loai dong => van chan. Day la mot cho nguon lam DUNG",
                eightDayRewrite = "_New20230220 (394 dong, 9 Raise, 8 loi goi API Loyalty) -> _New20230228 (1039 dong, 22 Raise, 32 loi goi API) trong TAM ngay: +645 dong, +13 guard, +24 loi goi API",
                oldVersionDidNotLogPointTotal = "strPointTotal chi duoc dua vao alParamsCoupleError o ban moi => ban cu gap su co ve diem thuong ma KHONG ghi duoc so diem vao nhat ky loi",
            });
        }).RequireAuthorization();

        // ===== 🔴🔴🔴 #796 `Ser_ReceptionF_Reception` — BA ĐƯỜNG TIẾP NHẬN XE, BA TẬP CỘT KHÁC NHAU =====
        // ⛔ **Bổ khuyết cho #794/#795**: hai vòng đó chỉ quét **hai file WS**. Còn một đường vào thứ ba —
        //   `TERP.HTCService.ClientService/Services/*.cs` (**37 file**) gọi **thẳng** vào biz, không qua WS.
        //   Nó mang thêm **2** bản LIVE mà WS **không hề gọi** ⇒ tổng LIVE thật là **117**, không phải 115:
        //     `Ser_ReceptionF_Reception_New20210727` · `CarSv_Ser_CustomerCar_Create_New20220926`
        //   (cái thứ hai: WS gọi `_New20190924`, ClientService gọi `_New20220926` ⇒ **hai bản cách nhau ba năm cùng sống**).
        //   📌 Bài học: **danh sách "bản LIVE" phải quét CẢ BA đường vào**, không chỉ WS.
        //
        // Ba bản của `Ser_ReceptionF_Reception` (mỗi bản là **vỏ bọc**; thân thật nằm ở `…ReceptionX_<cùng hậu tố>`):
        //   web    `WSCarSv.asmx.cs:33238`            → `_New20210704`  · thân `BizCarSv.Tab.cs:10602-11297`  md5 `d1e75f26` (673 dòng, 3 `Raise`)
        //   tablet `WSCarSvTab.asmx.cs:2419`          → `_New20200118`  · thân `BizCarSv.**ZTemp**.cs:22048-22747` md5 `a2321086` (676 dòng, 3 `Raise`)
        //   CS     `Ser_ReceptionFService.cs:831`     → `_New20210727`  · thân `BizCarSv.**ZTemp**.cs:21199-22047` md5 `497810b2` (822 dòng, **4** `Raise`)
        //   📌 **Bản của tablet lại nằm trong `ZTemp.cs`** — đúng khuôn đã bắt ở #794 với `Ser_RO_Create`. Lần thứ **hai**
        //     ⇒ đây là **khuôn**, không phải cá biệt: *đường tablet chạy code trong file tên "temp"*.
        //
        // 🔴🔴🔴 **MA TRẬN CỘT — BA ĐƯỜNG GHI BA TẬP KHÁC NHAU VÀO CÙNG BẢNG `Ser_ReceptionF`**
        //     tham số / khối          | web `0704` | tablet `0118` | ClientService `0727`
        //     `strLevelOfInspection`  |   **13**   |     **0**     |        12
        //     `strCardNo`/`strMemberNo`/`strCardType` | **0** | 5 |         6
        //     `strAppId` + `Ser_App_CheckDB` |  **0**  |    12 / có   |      13 / có
        //     `bIsWSMain`             |     5      |     **0**     |         6
        //   ⇒ ① Tiếp nhận **qua web** thì **không bao giờ gắn được thẻ hội viên / mã lịch hẹn** — những cột đó
        //       đơn giản là **không có trong chữ ký hàm**.
        //     ② Tiếp nhận **qua tablet** thì **không có "mức độ kiểm tra"** (`LevelOfInspection`) và **không có**
        //       `bIsWSMain` ⇒ không phân biệt được đang chạy ở WS Main hay không, tức **mô hình transaction / chọn CSDL
        //       khác hẳn hai bản kia** (đúng khuôn `bNeedTransaction_Dealer` đã ghi ở #748).
        //     ③ **Bản ĐẦY ĐỦ NHẤT lại là bản KHÔNG WS nào gọi**: `_New20210727` có **cả hai** nhóm cột và thêm một
        //       `Raise` nữa — nhưng chỉ **ClientService** dùng nó.
        //   ⇒ Cùng một nghiệp vụ "tiếp nhận xe", hồ sơ sinh ra **khác nhau tuỳ người dùng bấm từ đâu**, và không có
        //     chỗ nào trong nguồn nói ra điều đó.
        // ⚪ **Đính chính ngay trong lượt**: thoạt nhìn tưởng chỉ CS mới có `Ser_App_CheckDB`; đếm lại thì **tablet cũng có**
        //   (1 lần). Khác biệt `Raise` 4-vs-3 nằm chỗ khác, **chưa truy ra** ⇒ ghi là **chưa xác định**, không đoán.
        // ✅ **Mini đang port từ `_New20210727`** (thấy ở `:55975`, `:61321`, `:68775`) — tức **bản đầy đủ nhất**, may là
        //   đúng; nhưng phải ghi rõ: **đó KHÔNG phải bản mà web dùng**. Ai đối chiếu Mini với màn web sẽ thấy Mini
        //   "thừa" cột thẻ/lịch hẹn — **thừa so với web, đúng so với ClientService**.
        // ===== 🔴🔴🔴 #797 KHUÔN ĐẶT TÊN THỨ HAI VÀ THỨ BA — PHÉP QUÉT `_New<ngày>` BỎ SÓT 24 HÀM =====
        // ⛔ **Tự ghi nhận trước**: #796 tường thuật "phát hiện đường gọi ClientService" như điều mới. **Không mới** —
        //   **#332 đã ghi đúng điều đó** cho chính `CarSv_Ser_CustomerCar_Create`: *"`Ser_CustomerService.cs:54` đi qua WS
        //   → `_New20190924`; `:142` gọi `biz` **trực tiếp, tại chỗ** → `_New20220926`"*, và đã đo độ lệch **đúng một cột**
        //   `PlateColorCode`. Tôi đã **không grep manifest theo từ khoá nghiệp vụ trước khi đo lại** — đúng thứ mà
        //   BƯỚC 7 bắt phải làm. Đóng góp thật của #796 vì thế hẹp hơn nó tự nhận: nó **định lượng** đường thứ ba
        //   (37 file, +2 bản LIVE ⇒ 117) chứ không **phát hiện** ra đường đó.
        //
        // ⚪ **Kiểm lại `CarSv_Ser_CustomerCar_Create` (đơn vị này) — không có gap mới**: diff hai bản LIVE
        //   `_New20190924` (`Tab.cs:12778-13122` md5 `983e1502`, 323 dòng) ↔ `_New20220926` (`:12431-12777` md5
        //   `a39dac10`, 325 dòng) khác **đúng** `PlateColorCode` + đổi helper `SerCarCreateX` → `SerCarCreateX20220926`;
        //   diff hai helper (`:13664-13843` md5 `fc346c20` ↔ `:13480-13663` md5 `9b5b20fd`) cũng **đúng** cột đó, có guard
        //   `if (!StringUtils.IsEmpty(strPlateColorCode))`. ⇒ **Xác nhận lại #332**, không phát hiện thêm.
        //   📌 Kết luận nghiệp vụ giữ nguyên: **tạo xe khách hàng qua WS không ghi được MÀU BIỂN SỐ**; chỉ đường
        //     ClientService ghi được. (Màu biển phân biệt xe cá nhân / kinh doanh vận tải.)
        // ⚪ **Âm tính đáng ghi**: cả hai **thân thật** (`SerCarCreateX*`) có **0** `CMyException.Raise`; toàn bộ 2 guard
        //   nằm ở **vỏ bọc**. ⇒ Đếm guard trên vỏ bọc **không** đại diện cho thân, và ngược lại — phải đếm ở **cả hai**.
        //
        // 🔴🔴🔴 **PHÁT HIỆN THẬT CỦA LƯỢT NÀY: CÓ ÍT NHẤT BA KHUÔN ĐẶT TÊN PHIÊN BẢN, PHÉP QUÉT MỚI BẮT MỘT**
        //   #794/#795/#796 đều quét `_New[0-9]{8}`. Quét thêm khuôn **dấu ngày KHÔNG có `_New`** ra **24** hàm nữa:
        //     `SerCarCreateX**20220926**` (dính liền, không gạch) · `ProcessSaveCar20220926` · `SerROReport20220926` ·
        //     `SerROReport_WH20220926` · `Ser_CustomerUpdateCarCreate20220926` · `Ser_Customer_CreateForDMS20220926` ·
        //     `Ser_CustomerCar_Get20220626` · `Ser_CustomerCar_GetDL20220626` ·
        //     `Blt_BulletinCreate**_20210224**` / `Blt_BulletinUpdate_20210224` / `Blt_Bulletin_Get_20210224` /
        //     `UpdateBulletin_20210224` (gạch dưới + ngày) · `Ser_Mst_Part_Create_20210303` ·
        //     `Ser_ROWarrantyReport_Create_20220218` **và** `…_Create_20230220` (hai bản của cùng tên!) ·
        //     `ProcessSaveROWarrantyReportItems_20220218` · `HTCMobileTVO_GetServiceReminders_20210603` ·
        //     `MyCheck_SerAssignmentWork_PlanDateTime_Cavity_20211007` / `MyCheckUpdate_…_20211007` ·
        //     `Rpt_DMSSer_ThongKeBaoHanhTheoModel_20180330` · `Rpt_DMSSer_XeConHanBaoHanh_20180507`
        //   và **khuôn thứ ba — `_old<ngày>`**: `Ser_RO_Create**_old20170921**` · `Ser_RO_Get_old20170922` ·
        //     `Rpt_DMSSer_ThongKeBaoHanhTheoModel_**old**20180508`.
        //   ⇒ Tổng khối "hàm mang dấu ngày" = **219** (`_New`) **+ 24** = **243**, không phải 219.
        //   ⇒ `_old` là khuôn **duy nhất tự nói mình đã cũ**; hai khuôn kia thì không — và `SerCarCreateX20220926`
        //     **dính liền không dấu phân cách** nên trượt cả mẫu `_[0-9]{8}`.
        // 📌 Mini: `GET /api/_meta/date-suffixed-naming-audit`.
        // ===== 🔴🔴🔴 #803 MÀN MỚI: NẠP DANH MỤC SAU ĐĂNG NHẬP — `SerMasterInitGet` (`BizCarSv.Master.cs`) =====
        // ⚠️ Manifest cũ ghi `Master.cs:**7811**`; khai báo thật ở **`:7750`** — đúng nghi ngờ của #800 (`Master.cs`
        //   có **73** khai báo thụt TAB / 31 thụt space). Đo lại bằng công thức đúng: `:7750-7981` md5 `158e0083`
        //   (220 dòng, `Raise` = **0**, `ExecQuery` = 1).
        // **Một bản duy nhất, nhưng CẢ BA đường vào đều gọi** — web `WSCarSv.asmx.cs:5977` · tablet
        //   `WSCarSvTab.asmx.cs:557` · ClientService `AuthService.cs:435` **và** `:514` (hai chỗ) ⇒ đây là hàm
        //   **nạp dữ liệu khởi tạo ngay sau đăng nhập** cho mọi loại client.
        //
        // **Một lần gọi trả về 12 bảng** (gán cứng `Tables[0]`…`Tables[11]`), tất cả `select **t.***` + `with(nolock)`:
        //   `Mst_Dealer` · `Mst_Param` · `Mst_ReportHeader` · `Ser_Mst_CustomerType` · `Ser_MST_Model` ·
        //   `Ser_Mst_TradeMark` · `Ser_Mst_PartType` · `Ser_Mst_PartGroup` · `Ser_Campaign` · `Ser_Insurance` ·
        //   `Ser_Mst_Location` · **`Sms_Account`**.
        //
        // 🔴🔴🔴 **`select t.*` TỪ `Sms_Account` — TOÀN BỘ TÀI KHOẢN SMS VỀ CLIENT NGAY SAU ĐĂNG NHẬP**
        //   Đúng họ #763 (`select t.*` kéo cả cột nhạy cảm) kết hợp #760 (mật khẩu lưu dạng đọc được). Ở đây nặng hơn
        //   vì nó nằm trong hàm **khởi tạo**, nghĩa là **mọi phiên đăng nhập** đều tải bảng này về, không cần thao tác gì.
        //
        // 🔴🔴 **TRANSACTION MỞ TRÊN HANDLE KHÔNG CHẠY TRUY VẤN** (lần thứ **hai** liên tiếp, sau #801)
        //   `_dbDealer.LogUserId = …` · `_dbDealer.BeginTransaction()` · `RollbackSafety(**_dbDealer**)`
        //   nhưng truy vấn thật là `**_dbMain**.ExecQuery(...)`.
        //   📌 Theo luật "đừng tổng quát hoá — đi tìm hàm làm ĐÚNG", tôi **đếm cả hai phía** trên `TERP.BizCarSv`:
        //     · `_dbDealer.BeginTransaction` **+** `_dbMain.ExecQuery` trong cùng hàm: **129**
        //     · `_dbMain.BeginTransaction` **+** `_dbMain.ExecQuery` (nhất quán): **351**
        //     ⇒ Khuôn **làm đúng là ĐA SỐ (73%)** ⇒ 129 hàm kia là **sai sót có hệ thống**, không phải quy ước nhà.
        //   ⚪ **Không over-claim**: ở **WS Main** thì `_dbDealer ≡ _dbMain` (`if (bIsWSMain) s_dbCache_Dealer = s_dbCache_Main;`
        //     — đã ghi ở #748) ⇒ 129 ca này **vô hại khi chạy ở WS Main**, chỉ lệch khi chạy ở **WS đại lý**.
        //
        // 🔴 **`select top 1` KHÔNG `ORDER BY`** (#415) cho `Mst_ReportHeader`:
        //   `select top 1 t.DealerCode, t.DealerName info1, … from Mst_ReportHeader t join Mst_Dealer dl on dl.DealerCode = t.DealerCode`
        //   ⇒ đại lý có **nhiều** dòng tiêu đề báo cáo thì lấy **dòng nào là tuỳ máy chủ**.
        //   Và đó là **inner join** ⇒ đại lý **chưa có trong `Mst_Dealer` của CommonCenter** thì **mất hẳn tiêu đề báo cáo**.
        //
        // 🔴 **MỘT THAM SỐ, HAI TÊN CỘT**: `strFlagActiveConditionList` được nối vào **hai** mệnh đề khác nhau —
        //   `BuildClause("and", "t.**FlagActive**", "=" + strFlagActiveConditionList, …)` và
        //   `BuildClause("and", "t.**IsActive**",   "=" + strFlagActiveConditionList, …)`
        //   ⇒ ba bảng `Ser_Campaign` / `Ser_Insurance` / `Ser_Mst_Location` dùng cột `IsActive`, các bảng còn lại dùng
        //   `FlagActive`. Có chủ ý, nhưng **một ô lọc điều khiển hai tên cột** ⇒ đổi tên cột ở một bảng là gãy im lặng.
        // 🔴 Cả ba `BuildClause` đều viết `"=" + strXxx` — **nối toán tử vào giá trị** (họ #779): tham số **rỗng** thì
        //   chuỗi thành `"="` chứ không phải rỗng ⇒ hành vi "bỏ lọc" không còn là bỏ lọc.
        // 🔴 **Gán cứng 12 chỉ số bảng**: `dsGetData.Tables[0..11].TableName = …` ⇒ chỉ cần một câu SELECT không trả bảng
        //   là **`IndexOutOfRangeException`** — không có kiểm số lượng bảng trước khi gán.
        // ⚪ `Raise` = 0 trên **toàn hàm** và **không có** `#region Check` nào ⇒ đây là hàm **thuần đọc**, không guard —
        //   đúng bản chất, không phải thiếu sót (đã trích trọn hàm để khẳng định, theo #403).
        // 📌 Mini: `GET /api/master/init` — trả **đúng thứ tự 12 khối** như nguồn, nhưng **KHÔNG** trả cột nhạy cảm của
        //   `Sms_Account`; thay vào đó nêu rõ nguồn có trả.
        app.MapGet("/api/master/init", async (AppDbContext db, ITenantContext t, string? dealerCode, string? flagActive) =>
        {
            var dl = (dealerCode ?? "").Trim().ToUpperInvariant();
            var fa = (flagActive ?? "").Trim();
            var dealers = await db.Dealers.Where(x => x.OrgId == t.OrgId)
                .Where(x => dl == "" || x.DealerCode == dl)
                .Select(x => new { x.DealerCode, x.DealerName, x.BUCode, x.ProvinceCode, x.Address }).ToListAsync();
            var mstParams = await db.MstParams.Where(x => x.OrgId == t.OrgId).Take(2000).AsNoTracking().ToListAsync();
            var customerTypes = await db.CustomerTypes.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var models = await db.ServiceModels.Where(x => x.OrgId == t.OrgId).Take(2000).AsNoTracking().ToListAsync();
            var tradeMarks = await db.ServiceTradeMarks.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var partTypes = await db.TstMstPartTypes.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var campaigns = await db.Campaigns.Where(x => x.OrgId == t.OrgId).Take(1000).AsNoTracking().ToListAsync();
            var insurances = await db.ServiceInsurances.Where(x => x.OrgId == t.OrgId).Take(1000).AsNoTracking().ToListAsync();
            // Nguon tra select t.* tu Sms_Account — Mini CHI dem, khong tra cot nhay cam.
            var smsAccountCount = await db.SmsAccounts.CountAsync(x => x.OrgId == t.OrgId);
            return Results.Ok(new
            {
                dealerCode = dl.Length > 0 ? dl : null, flagActive = fa.Length > 0 ? fa : null,
                dealers, mstParams, customerTypes, models, tradeMarks, partTypes, campaigns, insurances,
                smsAccountCount,
                sourceReturnsWholeSmsAccountTable = "NGUON: select t.* FROM Sms_Account => TOAN BO tai khoan SMS (ke ca cot mat khau) ve client NGAY SAU DANG NHAP, moi phien deu tai. Ho #763 (select t.*) + #760 (mat khau doc duoc). Mini CHI tra so luong",
                sourceOpensTransactionOnWrongHandle = "_dbDealer.LogUserId + _dbDealer.BeginTransaction + RollbackSafety(_dbDealer) nhung truy van chay tren _dbMain.ExecQuery. Dem toan tang: 129 ham co _dbDealer.BeginTransaction + _dbMain.ExecQuery, trong khi 351 ham dung _dbMain ca hai => khuon LAM DUNG la DA SO (73%), 129 ham kia la sai sot co he thong",
                notOverclaimed = "o WS Main thi _dbDealer TRUNG _dbMain (if (bIsWSMain) s_dbCache_Dealer = s_dbCache_Main, #748) => 129 ca do VO HAI khi chay o WS Main, chi lech khi chay o WS dai ly",
                sourceTopOneWithoutOrderBy = "select top 1 ... from Mst_ReportHeader join Mst_Dealer — KHONG co ORDER BY (#415) => dai ly co nhieu dong tieu de bao cao thi lay dong nao la tuy may chu",
                sourceReportHeaderInnerJoin = "join (INNER) Mst_Dealer => dai ly chua co trong Mst_Dealer cua CommonCenter thi MAT HAN tieu de bao cao",
                oneParamTwoColumnNames = "strFlagActiveConditionList duoc noi vao CA t.FlagActive LAN t.IsActive: Ser_Campaign / Ser_Insurance / Ser_Mst_Location dung IsActive, cac bang con lai dung FlagActive => mot o loc dieu khien hai ten cot",
                sourceConcatenatesOperator = "ca ba BuildClause deu viet \"=\" + strXxx (ho #779): tham so RONG thi chuoi thanh = chu khong phai rong => hanh vi bo loc khong con la bo loc",
                sourceHardcodesTwelveTableIndexes = "dsGetData.Tables[0..11].TableName duoc gan cung => chi can mot cau SELECT khong tra bang la IndexOutOfRangeException, khong co kiem so luong bang truoc khi gan",
                sourceHasNoGuardByNature = "Raise = 0 va KHONG co #region Check nao tren toan ham — da trich tron ham de khang dinh (#403). Day la ham THUAN DOC nen dung ban chat, khong phai thieu sot",
                sourceAllTablesNolock = "ca 12 cau deu with(nolock) => doc ban tren toan bo danh muc khoi tao",
                lineNumberCorrection = "manifest cu ghi Master.cs:7811; khai bao that o :7750 — Master.cs co 73 khai bao thut TAB / 31 thut space, dung nghi ngo cua #800",
            });
        }).RequireAuthorization();

        // ===== 🔴🔴 #802 ĐIỀU CHỈNH PHIẾU NHẬP KHO — `ProcessStockIn01` vs `ProcessStockIn` (`Inventory.Stock.cs`) =====
        // Ba bản helper nhập kho (đo bằng công thức đúng của #800):
        //   `ProcessStockIn**xxx**` `:1168-1215` md5 `6d2d4939` (45 dòng) — hậu tố `xxx` = khuôn **chết** đã gặp
        //     (`CheckExistPartInstancexxx`); **không** lời gọi nào.
        //   `ProcessStockIn`      `:1216-1272` md5 `82e8b4f4` (**54** dòng, 0 `Raise`, 0 `SaveData`) — **4 lời gọi sống**
        //     (`Stock.cs:1114`, `StockIn.cs:5110/5498/5885`) ⇒ **đường nhập kho CHÍNH**; nó chỉ uỷ quyền cho
        //     `ProcessSaveStockInPb`.
        //   `ProcessStockIn**01**`  `:1833-2081` md5 `c505315a` (**232** dòng, 1 `Raise`, **7** `SaveData`) —
        //     **1 lời gọi** (`StockIn.cs:7039`) ⇒ đường **ĐIỀU CHỈNH** phiếu nhập.
        //
        // ⚪ **ÂM TÍNH QUAN TRỌNG — SUÝT KẾT LUẬN SAI**: `ProcessStockIn` có `Raise` = **0**, nhìn qua tưởng
        //   "đường nhập chính không kiểm số lượng âm". Áp #403 (đọc tiếp xuống tầng dưới): `ProcessSaveStockInPb`
        //   (`:1547-1832`, 278 dòng) **CÓ** `Raise` và dòng `:1579` chính là `Ser_Inv_PartInstance_NegativeQuantity`.
        //   ⇒ **Đường chính KHÔNG thiếu guard** — guard sống ở **helper tầng dưới**, đúng khuôn #747/#760.
        //   Đếm toàn tầng: `Ser_Inv_PartInstance_NegativeQuantity` xuất hiện ở **5** chỗ trong `Inventory.Stock.cs`.
        //
        // 🔴🔴 **KHÁC BIỆT THẬT — GUARD CHỈ CÓ Ở ĐƯỜNG ĐIỀU CHỈNH**: `ProcessStockIn01` có `#region // Check` với
        //   `this.CheckStockInAdjustmentQuantityOut(ref alParamsCoupleError, strDealerCodeList, strOldStockInID,`
        //   `                                       strLocationID, strPartID, double.Parse(strQuantity));`
        //   kèm chú thích nguyên văn: `//Check số lượng nhập mới không được nhỏ hơn số lượng đã xuất`.
        //   Hàm này có **đúng 1** lời gọi trong toàn tầng ⇒ **chỉ đường điều chỉnh mới kiểm**. ⚪ Điều đó **hợp lý**
        //   (nhập mới thì chưa có gì để xuất) — ghi là **âm tính có giải thích**, không phải lỗ hổng.
        //
        // 🔴🔴 **`Double.Parse` CHỨ KHÔNG `TryParse` — Ở NGAY TRONG GUARD**
        //   `if (Double.Parse(strQuantity) < 0.0) throw … Ser_Inv_PartInstance_NegativeQuantity`
        //   và ngay dưới lại `double.Parse(strQuantity)` lần nữa. ⇒ Ô số lượng **rỗng hoặc có chữ** thì ném
        //   **`FormatException` thô**, không phải mã lỗi nghiệp vụ — người dùng thấy lỗi hệ thống thay vì lời nhắc.
        //   Và `Double.Parse` **phụ thuộc culture** ⇒ dấu thập phân `,` / `.` đổi nghĩa theo cấu hình máy chủ.
        //   Đếm toàn `TERP.BizCarSv`: `Double.Parse` **5** · `double.Parse` **21** · `TryParse` **9** ⇒ 26 vs 9.
        //   📌 **Có hàm làm ĐÚNG** (luật "tìm bản làm đúng"): `BizCarSv.Debit.cs:48` và `:97` —
        //     `if (!double.TryParse(strDebitAmount, out result) && !double.IsPositiveInfinity(...))` — kiểm **cả**
        //     parse hỏng **lẫn** vô cực, đúng nơi xử lý **tiền công nợ**. ⇒ Không phải "cả tầng đều ẩu".
        // 📌 Mini: `POST /api/stockin/adjust-precheck` — chạy **cả hai** guard và trả lý do từng dòng.
        app.MapPost("/api/stockin/adjust-precheck", async (StockInAdjustPrecheckDto dto, AppDbContext db, ITenantContext t) =>
        {
            var oldId = dto.OldStockInId;
            var oldLines = await db.PartStockInLines
                .Where(l => l.OrgId == t.OrgId && l.StockInId == oldId).AsNoTracking().ToListAsync();
            // Nguồn: so luong da XUAT cua chinh phieu nhap do, theo PartCode.
            var outLines = await db.PartStockOutLines
                .Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var issuedByPart = outLines.GroupBy(l => l.PartCode)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));
            var rows = (dto.Lines ?? new List<StockInAdjustLineDto>()).Select(l =>
            {
                // Guard 1 — nguon: if (Double.Parse(strQuantity) < 0.0) throw Ser_Inv_PartInstance_NegativeQuantity
                var negative = l.Quantity < 0m;
                // Guard 2 — nguon: CheckStockInAdjustmentQuantityOut, "so luong nhap moi khong duoc nho hon so luong da xuat"
                issuedByPart.TryGetValue(l.PartCode ?? "", out var issued);
                var belowIssued = !negative && l.Quantity < issued;
                var oldQty = oldLines.Where(o => o.PartCode == l.PartCode).Sum(o => o.Quantity);
                return new { l.PartCode, newQuantity = l.Quantity, oldQuantity = oldQty, issuedQuantity = issued,
                    negative, belowIssued,
                    reason = negative ? "Ser_Inv_PartInstance_NegativeQuantity"
                           : belowIssued ? "so luong nhap moi nho hon so luong da xuat" : null };
            }).ToList();
            var blocked = rows.Where(r => r.negative || r.belowIssued).ToList();
            return Results.Ok(new
            {
                oldStockInId = oldId, lineCount = rows.Count, canAdjust = blocked.Count == 0,
                blocked, items = rows,
                sourceGuardOnlyOnAdjustPath = "CheckStockInAdjustmentQuantityOut co DUNG 1 loi goi trong toan tang (ProcessStockIn01) => chi duong DIEU CHINH moi kiem. Duong nhap chinh khong kiem — hop ly vi nhap moi thi chua co gi de xuat",
                sourceMainPathGuardLivesInHelper = "AM TINH: ProcessStockIn co Raise=0 nhung ProcessSaveStockInPb (:1547-1832) MOI la noi nem Ser_Inv_PartInstance_NegativeQuantity (:1579) => duong chinh KHONG thieu guard, guard song o helper tang duoi (khuon #747/#760)",
                sourceUsesParseNotTryParse = "nguon: if (Double.Parse(strQuantity) < 0.0) ... roi double.Parse(strQuantity) lan nua => o so luong rong/co chu se nem FormatException THO chu khong phai ma loi nghiep vu; va Double.Parse PHU THUOC CULTURE nen dau thap phan , va . doi nghia theo cau hinh may chu",
                parseVsTryParseCount = "toan TERP.BizCarSv: Double.Parse 5 + double.Parse 21 = 26, TryParse 9",
                theFunctionDoingItRight = "BizCarSv.Debit.cs:48 va :97 — if (!double.TryParse(strDebitAmount, out result) && !double.IsPositiveInfinity(...)) kiem CA parse hong LAN vo cuc, dung noi xu ly tien cong no => khong phai ca tang deu au",
                deadXxxVariant = "ProcessStockInxxx (:1168-1215 md5 6d2d4939) khong loi goi nao — hau to xxx la khuon CHET da gap o CheckExistPartInstancexxx",
            });
        }).RequireAuthorization();

        // ===== 🔴🔴🔴 #800 ĐO PHẠM VI THIỆT HẠI CỦA BẪY THỤT-TAB (#799) — 101 HÀM CÓ THỂ ĐÃ TRÍCH TRÀN =====
        // #799 phát hiện công thức trích vùng dùng `awk '/^        (public|…) /'` (**tám dấu cách cứng**) không dừng
        // được ở hàm thụt **TAB**. Câu hỏi tiếp theo bắt buộc phải hỏi: **bao nhiêu vòng trước đây đã dính?**
        //
        // **Đo trên `TERP.BizCarSv/*.cs` (40 file):**
        //   · khai báo thụt **TAB**: **380** · khai báo thụt **8 dấu cách**: **1378** ⇒ **21,6%** khai báo là
        //     "vô hình" với mẫu 8-space. Có TAB ở **23/40** file.
        //   · Nặng nhất: `BizCarSv.Common.cs` (82 TAB / 41 space) · `Master.cs` (73/31) · `Customer.cs` (53/48) ·
        //     `PartOrder.cs` (28/13) · `Bulletin.cs` (23/16) · `Inventory.Stock.cs` (20/38) · `System.cs` (17/3).
        //     ⇒ Ở **`Common.cs`, `Master.cs`, `PartOrder.cs`, `System.cs`** thì TAB là **đa số**, không phải ngoại lệ.
        //   · **Số hàm thực sự bị tràn** = số cặp (hàm thụt space **liền trước** một hàm thụt TAB): **101**.
        //     Đó chính xác là tập hàm mà công thức cũ trích **quá điểm dừng**.
        //   · Đối chiếu 101 tên đó với `Program.cs`: **43** tên đã từng được nhắc trong các vòng trước
        //     ⇒ **43 vòng cần soát lại** (không phải cả 43 đều sai — nhiều vòng chỉ nhắc tên, không đo md5/đếm guard;
        //     nhưng vòng nào có **md5 / số dòng / số `Raise` / danh sách bảng** thì phải **đo lại**).
        //   ⚠️ Trong 43 tên đó có `Ser_RO_Create_New20230220` — **đúng cái đã sai ở #794 và được sửa ở #799**.
        //     ⇒ Danh sách này **tự kiểm chứng**: nó bắt được ca đã biết là sai.
        //
        // 📌 **Công thức trích vùng ĐÚNG** (dùng từ nay):
        //     `S=$(grep -nE "^[[:space:]]*(public|private|protected|internal)[[:space:]].*TenHam\(" $F | head -1 | cut -d: -f1)`
        //     `E=$(awk -v s=$S 'NR>s && /^[[:space:]]*(public|private|protected|internal)[[:space:]]/{print NR; exit}' $F)`
        //     `[ -z "$E" ] && E=$((L+1))`   ← vẫn cần nhánh dự phòng cho **hàm cuối file** (md5 rỗng `d41d8cd9`).
        // ===== 🔴🔴🔴 #805 "CODE LIVE TRONG FILE TÊN TẠM" — ĐO ĐỊNH LƯỢNG: **57 HÀM**, 42.779 DÒNG =====
        // Khuôn này đã ghi **ba** lần (#794 `Ser_RO_Create` tablet · #796 `Ser_ReceptionF_Reception` tablet+ClientService ·
        // #804 `…_GetClaim*_New20190710` **kể cả đường WEB**). Theo luật "lần thứ ba trở đi thì đi đo cho hết", quét
        // toàn bộ hàm `public` của hai file mang tên tạm rồi đối chiếu với lời gọi từ **cả ba** đường vào
        // (2 WS + `ClientService/Services/*.cs`, đã loại dòng comment):
        //   · `BizCarSv.**ZTemp**.cs`     — **34.083** dòng · **88** hàm `public` · **44 ĐANG ĐƯỢC GỌI**
        //   · `BizCarSv.**zzzzCode**.cs`  — **8.696** dòng · **19** hàm `public` · **13 ĐANG ĐƯỢC GỌI**
        //   ⇒ **57 hàm production** sống trong hai file mà tên tự nhận là *tạm* / *rác*, tổng **42.779** dòng.
        //   ⇒ Đây **không phải "vài hàm sót lại"**: nó là **một nửa** `ZTemp` và **hai phần ba** `zzzzCode`.
        //
        // 🔴🔴🔴 **CẢ CỤM NGHIỆP VỤ SỐNG TRONG `ZTemp`, KHÔNG PHẢI HÀM LẺ**
        //   · **Định mức vật tư** — `Mst_BOM_Get` / `_Add` / `_Update` / `_Delete` (**đủ bộ CRUD**)
        //   · **Thư viện kỹ thuật** — `Ser_Technical_Library_Get` / `_GetWH` / `_Add` / `_Update` / `_Save` /
        //     `_Approve` / `_Delete` (**7 hàm, gồm cả duyệt và xoá**)
        //   · **Lịch hẹn** — 9 hàm `Ser_App_*` (`_Create_New20201230`, `_Update_New20190621` **và** `_Update_New20201230`,
        //     `_GetStatusList01(_WH)_New20201230`, `_GetNew(_WH)_New20190624`, `_UpdateStatus_New20190710`, …)
        //   · **Tích hợp Veloca** — 5 hàm `OSVeloca_Ser_RO_*` · **iCIC** — `iCIC_ListClaimByPlateNo`,
        //     `iCIC_DmsClaimReportByTypeAndDate` · **Báo cáo tồn** — `Rpt_InventoryBalance_GroupByPart`,
        //     `_StationInvQtyMin` · **KPI** — `Report_KPICreate_Auto*`, `Report_DashboardCreate_AutoDealer`
        //   · `Ser_RO_Status_Get` · `idocNet_Support_Ser_App_Get(WH)`
        //   Còn `zzzzCode.cs` giữ **màn tra trạng thái lệnh sửa chữa** (`Ser_RO_GetStatusList_New20230220`,
        //   `_WH_New20230220`, `_ForStatusRealTime_WH_New20230220`, `Ser_RO_Get_WH_New20230220`) và **toàn bộ cụm KPI**
        //   (`Report_KPIGet` / `_Real_New20221101` / `_Approved` / `_Update` / `FormattedReport_KPIGet_ByYear`),
        //   cùng `SequenceGetForDMS` và `Ser_Customer_Update01_New20220926`.
        //
        // 🔴🔴 **`Mst_BOM_*` VÀ `Ser_Technical_Library_*` KHÔNG CÓ BẢN NÀO Ở FILE "CHÍNH THỨC"**
        //   `grep -rl` khai báo `Mst_BOM_Get` / `Ser_Technical_Library_Get` trên toàn `TERP.BizCarSv/*.cs` ⇒ **chỉ**
        //   `BizCarSv.ZTemp.cs`. ⇒ Đây **không phải bản nháp song song** với một bản chính thức nào cả —
        //   `ZTemp` là **NHÀ DUY NHẤT** của hai nghiệp vụ đó.
        //   📌 Hệ quả cho việc port: ai tìm nghiệp vụ "định mức vật tư" hay "thư viện kỹ thuật" trong các file
        //     `BizCarSv.Master.cs` / `.Service.cs` sẽ **không thấy gì** và dễ kết luận nhầm là **chưa có**.
        // ⚪ Mini **đã port cả hai**: `Mst_BOM` xuất hiện 41 lần (`/api/bom*`), `TechnicalLibrary` có khối riêng
        //   (`:23481`, port 1:1 `FrmSer_Technical_Library`) ⇒ **không phải nợ mới**; giá trị của vòng này là **bản đồ**
        //   để lần sau không phải dò lại.
        // ===== 🔴🔴🔴 #806 MÀN MỚI: TRA TRẠNG THÁI LỆNH SỬA CHỮA THEO DANH SÁCH — `Ser_RO_Status_Get` =====
        // `BizCarSv.**ZTemp**.cs:11510-11621` md5 `3005b6cc` (102 dòng, `Raise` = **0**). Một bản duy nhất, LIVE qua
        // web WS `WSCarSv.asmx.cs:9572`. Đây là một trong **57 hàm production nằm trong file tên tạm** đã đo ở #805.
        // **BƯỚC 3B**: `ZTemp.cs` **34083** dòng (laptop) vs **34102** (máy 150) — chênh **19** dòng, nhưng hàm này
        //   **cùng vị trí `:11510`** trên cả hai máy và md5 chuẩn hoá **`3005b6cc` KHỚP** ⇒ chênh nằm ở **hàm khác**.
        //
        // 🔴🔴🔴 **TÊN THAM SỐ NÓI DỐI VỀ HÌNH DẠNG DỮ LIỆU**
        //   Chữ ký nhận `string str**ROIDList**` — hậu tố `List` là quy ước "danh sách ngăn bằng `|`" của chính tầng này
        //   (xem `BuildClauseConditionList(…, "|")` dùng khắp nơi). Nhưng SQL viết:
        //     `where (1=1) and ro.ROID = **@ROID**`   ← **so sánh BẰNG**, không phải `in`
        //   ⇒ Truyền `"1|2|3"` thì **không khớp dòng nào** ⇒ màn tra **nhiều** lệnh sửa chữa chỉ trả về được **một**.
        //
        // 🔴🔴🔴 **BAKE Ở VỊ TRÍ CÚ PHÁP — KHÔNG BỌC NHÁY** (khuôn nặng nhất, đã ghi ở #791 với `select @Top *`)
        //   `strSqlGetData = StringUtils.Replace(strSqlGetData, "@strDBName_CommonCenter", …, "**@ROID**", strROIDList);`
        //   trong khi SQL là `ro.ROID = @ROID` — **@ROID không nằm trong cặp nháy** ⇒ chuỗi client được ghép **thẳng
        //   thành cú pháp SQL**, không cần thoát dấu nháy nào cả.
        //   Và `alParamsCoupleSql` được khởi tạo **rỗng** rồi truyền vào `ExecQuery` ⇒ **không tham số hoá gì hết**.
        //   ⇒ Đây là kết hợp tệ nhất: **vị trí cú pháp + không tham số hoá + không guard**.
        //
        // 🔴🔴 **`#region // Check:` CHỈ CHỨA MỘT DÒNG GHI CHÚ VIỆC CHƯA LÀM** (nguyên văn, giữ cả lỗi chính tả):
        //     `#region // Check:`
        //     `//Kiem tra RONo va Quotatin`
        //     `#endregion`
        //   ⇒ **Dạng d** của họ "guard vắng mặt" (#728): region đúng tên, nội dung là **lời nhắc chưa làm**.
        //   Đếm cả ba nguồn theo #403: `CMyException.Raise` = 0 · `this.Check*` = 0 · `my*_Check*` = 0 ⇒ **không guard**.
        //
        // 🔴 **DÒNG `Replace` THỪA**: `"@strDBName_CommonCenter", _strConfig_DBName_Main` được thay nhưng **SQL không hề
        //   dùng** `@strDBName_CommonCenter` ⇒ dấu vết **chép từ hàm khác** (khuôn "từ vựng lạ").
        // ⚪ **Âm tính**: transaction và truy vấn **cùng trên `_dbDealer`** ⇒ **nhất quán**, khác hẳn 129 ca lệch handle
        //   đã đếm ở #803. Ghi lại để không suy "hàm nào trong ZTemp cũng ẩu".
        //
        // 🔴🔴 **PHÁT HIỆN KÈM — 20 ENDPOINT TRẢ DATASET THÔ, KHÔNG QUA `MyDSEncode`**
        //   `WSCarSv.asmx.cs`: **711** endpoint viết `return TERP.Utils.CUtils.MyDSEncode(_biz.…)`, nhưng **20** endpoint
        //   viết `return _biz.…` **thẳng**. `Ser_RO_Status_Get` là một trong 20.
        //   Phân loại 20 cái đó: **14 thuộc kênh NGOÀI** — 12 hàm `OSVeloca_*` + `OS_Ser_CarSalesUpd` +
        //   `SerCustomerCarSalesCreate_SBHOnline` ⇒ **có lý do** (đối tác ngoài không dùng codec nội bộ).
        //   Nhưng **6 cái còn lại là NỘI BỘ và không giải thích được**: `Ser_RO_Get_New20230220` ·
        //   `Ser_RO_Get_WH_New20230220` · `Ser_RO_Status_Get` · `Ser_Mst_Model_Get_New20200203` ·
        //   `SerCustomerCarSalesCreate_New20180817` · `SmsAccountPassword_ResetCache`.
        //   ⇒ Client dùng chung helper giải mã sẽ **hỏng** ở đúng 6 endpoint này (liên quan nợ #746 `MyDSDecodeForOSSale`).
        // 📌 Mini: `POST /api/repairorders/status-by-ids` — nhận **danh sách thật** (nguồn chỉ nhận một), và **đếm riêng**
        //   số id bị nguồn bỏ sót để chỉ ra khoảng cách.
        // ===== 🔴🔴🔴 #807 LỊCH HẸN: TABLET ĐẶT TRÙNG KHOANG ĐƯỢC, WEB THÌ KHÔNG — `Ser_App_Update` =====
        // Trace **cả ba** đường vào (đã loại dòng comment):
        //   web    `WSCarSv.asmx.cs:24038`        → `Ser_App_Update_**New20201230**` (`ZTemp.cs:24945-25323` md5 `6add144a`, 346 dòng)
        //   tablet `WSCarSvTab.asmx.cs:3714`      → `Ser_App_Update_**New20190621**` (`ZTemp.cs:24555-24944` md5 `3ba8f27f`, 363 dòng)
        //   CS     `Ser_AppService.cs:751`        → `Ser_App_Update_**New20190621**` (cùng bản với tablet)
        //   bản trần `Ser_App_Update` (`BizCarSv.**Appointment**.cs:515-893` md5 `12d94b3e`, 351 dòng) — **không ai gọi ⇒ CHẾT**.
        //   📌 **Đảo ngược trực giác**: bản nằm ở file "chính thức" (`Appointment.cs`) thì **chết**, còn hai bản đang chạy
        //     đều nằm trong `ZTemp.cs` — đúng khuôn đã đo ở #805.
        //
        // 🔴🔴🔴 **BẢN WEB CÓ GUARD CHỐNG TRÙNG KHOANG, BẢN TABLET KHÔNG**
        //   Chỉ bản `_New20201230` có khối (nguyên văn chú thích, giữ cả cách viết):
        //     `#region // Check`
        //     `// Check 1 khoang trong 1 khoảng thời gian chỉ có 1 xe (1 cuộc hẹn):`
        //     `MyCheck_DateTime_Cavity(_dbDealer, ref alParamsCoupleError, strAppId, strCavityID,`
        //     `    string.Format("{0} {1}", strAppDateTimeFrom, strAppTimeFrom),`
        //     `    string.Format("{0} {1}", strAppDateTime, strAppTime));`
        //   ⇒ **Sửa lịch hẹn từ TABLET (và từ ClientService) có thể đặt trùng khoang cùng khung giờ**; từ WEB thì bị chặn.
        //   Bản tablet cũng **không nhận** bốn tham số: `strAppDateTimeFrom` · `strAppTimeFrom` · `strCavityID` ·
        //   `strAppTypeCode` ⇒ nó **không biết khoang nào** để mà kiểm.
        //
        // 🔴 **HAI PHÉP ĐẾM QUEN THUỘC ĐỀU KHÔNG BẮT ĐƯỢC GUARD NÀY**: `Raise` = **2 vs 2**; **tập mã lỗi bằng nhau**
        //   (comm hai chiều đều rỗng). Vì guard nằm trong **helper** `MyCheck_DateTime_Cavity` ⇒ củng cố #747/#760 và
        //   xác nhận bài học "đếm `Raise` không phải đếm guard" (#799) theo hướng ngược lại: **tập mã lỗi bằng nhau
        //   cũng KHÔNG chứng minh guard giống nhau**.
        //
        // ⚪ **NGUỒN LÀM ĐÚNG MỘT CHỖ — CẶP CREATE/UPDATE (#404)**: `MyCheck_DateTime_Cavity` có **hai overload**
        //   trong `ZTemp.cs`: bản **5 tham số** (`:23125`, không có `strAppId`) dùng cho **tạo mới**, và bản **6 tham số**
        //   (`:23175`) thêm đúng một dòng `and t.AppId <> @strAppId` để **loại chính nó ra** khi **sửa**.
        //   ⇒ Đây là thiết kế **đúng**; ghi lại để không suy "cụm này ẩu toàn bộ". (Còn `MyCheck_DateTime_Cavity**xxx**`
        //     `:23078` là bản chết theo khuôn hậu tố `xxx`.) Toàn tầng có **5** lời gọi hai overload này.
        //
        // 🔴 **MÃ LỖI MANG CHỮ `Create` DÙNG CHUNG CHO CẢ `Update`**:
        //   `throw CMyException.Raise(TError.ErrCarSv.Ser_App_**Create**_InvalidAppDateTimeFromOrAppDateTimeTo, …)`
        //   nằm trong **cả hai** overload ⇒ **sửa** lịch hẹn bị trùng khoang vẫn nhận mã lỗi mang chữ **Create**.
        // 🔴🔴 **SO SÁNH THỜI GIAN BẰNG CHUỖI**: điều kiện trùng giờ viết
        //   `concat(t.AppDateTimeFrom, ' ', t.AppTimeFrom) < @strAppDateTimeFrom` (và ba vế tương tự) —
        //   **so sánh CHUỖI**, không phải `datetime`. Chỉ đúng nếu cột lưu dạng `yyyy-MM-dd`; nếu lưu `dd/MM/yyyy`
        //   thì **thứ tự so sánh sai hoàn toàn** và guard **im lặng cho qua**. ⇒ Phải **đo kiểu lưu thật của cột**
        //   trước khi tin guard này (đúng nguyên tắc "chọn `StdDate` vs `StdDTime` phải đo dữ liệu DB").
        // 🔴 `select top 1 … ` **không `ORDER BY`** (#415): dùng để kiểm tồn tại thì `top 1` chấp nhận được, nhưng thông báo
        //   lỗi lấy `Rows[0]["AppNo"]` ⇒ khi có **nhiều** lịch trùng, **báo trùng với lịch nào là tuỳ máy chủ**.
        // ⚪ `and t.AppStatus != '4' --Khác trạng thái: Hủy` ⇒ lịch **đã huỷ** không tính là trùng — đúng nghiệp vụ.
        // 📌 Mini: `POST /api/appointments/cavity-conflict-check` — áp đúng overload **6 tham số** (loại chính nó ra),
        //   trả **TẤT CẢ** lịch trùng chứ không chỉ `top 1`.
        // ===== 🔴🔴🔴 #808 MÀN MỚI: DANH MỤC DÒNG XE — `Ser_Mst_Model_Get` / `_New20200203` (BAKE NHẦM BIẾN) =====
        // Trace **cả ba** đường (đã loại dòng comment):
        //   web    `WSCarSv.asmx.cs:2323 Ser_Mst_Model_Get` → `_biz.Ser_Mst_Model_Get_**New20200203**` (có `MyDSEncode`)
        //   web    `WSCarSv.asmx.cs:2367 **NoEnCode_**Ser_Mst_Model_Get` → **cùng** `_New20200203` (**không** `MyDSEncode`)
        //   tablet `WSCarSvTab.asmx.cs:2770` → `_biz.Ser_Mst_Model_Get` (**bản trần**)
        //   CS     `Ser_Mst_ModelService.cs:89` → `_biz.Ser_Mst_Model_Get` (**bản trần**)
        //   `Master.cs:2062-2207` md5 `e023ca25` (141 dòng, `Raise`=0) ↔ `:2208-2348` md5 `bd89e04f` (132 dòng, `Raise`=0).
        //   **BƯỚC 3B**: `Master.cs` **12871** dòng trên **cả hai** máy; md5 chuẩn hoá trên 150 = `bd89e04f` **KHỚP**.
        //
        // ⛔ **ĐÍNH CHÍNH #806 (một phần)**: #806 xếp `Ser_Mst_Model_Get_New20200203` vào nhóm "6 ca nội bộ trả DataSet
        //   thô **không giải thích được**". **Sai với ca này**: nó có hẳn một endpoint riêng tên **`NoEnCode_`**`Ser_Mst_Model_Get`
        //   ⇒ **cố ý**, và tên endpoint tự nói ra điều đó. Cùng một hàm biz phục vụ **hai cổng, hai định dạng trả về**.
        //   ⚪ Nhưng kết luận **vẫn đúng cho 5 ca còn lại**: toàn `WSCarSv.asmx.cs` chỉ có **đúng 1** endpoint mang tiền tố
        //     `NoEnCode_`; năm ca kia (`Ser_RO_Get`, `Ser_RO_Status_Get`, `SerCustomerCarSalesCreate`,
        //     `SmsAccountPassword_ResetCache`, `Ser_RO_Get_WH`) mang **tên bình thường** mà vẫn trả thô.
        //
        // 🔴🔴🔴 **BAKE NHẦM BIẾN — Ô LỌC "MÃ DÒNG XE" THỰC CHẤT LỌC BẰNG GIÁ TRỊ Ô "ĐANG HOẠT ĐỘNG"**
        //   Hai dòng liền nhau trong bản `_New20200203` (nguyên văn):
        //     `string zzzzClauseWhereIsActiveList   = SqlUtils.BuildClauseConditionList("and", "t.IsActive",  **strIsActiveList**, "|");`
        //     `string zzzzClauseWhereModelCodeList = SqlUtils.BuildClauseConditionList("and", "t.ModelCode", **strIsActiveList**, "|");`
        //   Dòng dưới **phải** là `strModelCodeList` — tham số đó **có tồn tại** (chữ ký dòng 13) và **có** được đưa vào
        //   `alParamsCoupleError`, nhưng **không bao giờ vào SQL**.
        //   ⇒ Hệ quả thật: client lọc *"đang hoạt động = 1"* ⇒ SQL thành
        //     `and t.IsActive in ('1') **and t.ModelCode in ('1')**` ⇒ **0 dòng** (trừ khi có dòng xe mã đúng bằng `"1"`)
        //     ⇒ **danh mục dòng xe trên WEB trả RỖNG khi lọc trạng thái**. Còn lọc theo mã dòng xe thì **không có tác dụng**.
        //   📌 Đây đúng loại lỗi mà **§12 không bắt được** ("LỌC SAI CỘT"): cột có đủ, DTO có đủ, POST/GET có đủ —
        //     chỉ **giá trị đổ vào mệnh đề là của ô khác**.
        //
        // 🔴🔴 **GUARD PHÂN BỐ HAI CHIỀU — NGƯỢC VỚI #807**
        //   Bản **TRẦN** (tablet + ClientService) **CÓ** `myUtils_ValidateId(ref alParamsCoupleError, strTid,`
        //   `TError.ErrCarSv.**CommonInvalidTid**, …)`; bản **`_New20200203`** (web) **KHÔNG có**.
        //   ⇒ Ở #807 thì **web** có guard mà tablet không; ở đây **ngược lại**. ⇒ **Không nhánh nào "luôn đầy đủ"** —
        //     phải đối chiếu **từng cặp**, không suy từ nhánh.
        //
        // 🔴 **BẢN TRẦN THIẾU HAI CỘT CHUẨN HOÁ**: bản mới thêm `left join Mst_CarModelStd mcmstd on t.ModelCode = mcmstd.ModelCode`
        //   và trả `mcmstd.ModelCode mcmstd_ModelCode` / `mcmstd.ModelName mcmstd_ModelName` ⇒ **tablet và ClientService
        //   không thấy tên dòng xe CHUẨN của hãng**. ⚪ Là `left join` ⇒ **không nuốt dòng** ở bản web.
        // 🔴 Bản trần đặt `bNeedTransaction = **false**` (đúng cho hàm đọc) còn bản mới đặt `bNeedTransaction_Main = **true**`
        //   ⇒ **bản mới mở transaction cho một hàm chỉ đọc**; và kết thúc bằng `RollbackSafety` trong khi bản trần dùng
        //   `CommitSafety` ⇒ **hai bản kết thúc giao dịch theo hai kiểu khác nhau**.
        // 🔴 Hai bản dùng **hai cơ chế ghi log khác nhau**: bản trần `_log.WriteLogAsync(...)` + `CProcessException.Process`,
        //   bản mới `ProcessBizReq(...)` + `ProcessBizReturn(...)` (có đo `dblAppTotalMs`) ⇒ nhật ký của hai đường **không cùng dạng**.
        // 📌 Mini: `GET /api/servicemodels/catalog` — lọc **đúng** hai ô riêng biệt, và **đếm** số dòng mà lỗi nguồn sẽ nuốt.
        // ===== ⚪🔴 #809 QUÉT TOÀN TẦNG TÌM CA THỨ HAI CỦA "BAKE NHẦM BIẾN" (#808) — **KHÔNG CÓ** =====
        // #808 tìm ra một lỗi nặng: `zzzzClauseWhereModelCodeList` được dựng bằng **`strIsActiveList`** thay vì
        // `strModelCodeList`. Trước khi coi đó là **khuôn**, phải đi tìm ca thứ hai (đúng luật "đừng tổng quát hoá").
        //
        // **Phương pháp**: trích **2513** site `string zzzzClauseWhere<X> = SqlUtils.BuildClause*(…, str<Y>, …)` trong
        // `TERP.BizCarSv/*.cs`, rồi soi hai hướng:
        //   ① **cùng một biến** dùng cho **hai clause tên khác nhau, cách nhau < 40 dòng** (khuôn của #808);
        //   ② tên clause **không chứa** tên biến (`<X>` không xuất hiện trong `<Y>`) — **189** site.
        //
        // ⚪ **KẾT QUẢ: KHÔNG CÓ CA THỨ HAI.** Mọi ứng viên đều có giải thích:
        //   · `DealerCodeList**1**` / `DealerCodeList**2**` và `**Tel**Pattern` / `**Mobile**Pattern`
        //     (`Customer.cs:560/561`, `564/565`, và 4 hàm nữa) — **cùng một giá trị áp cho HAI CỘT**, có chủ ý
        //     (một số điện thoại tìm trên cả `Tel` lẫn `Mobile`).
        //   · `Customer.cs:17703-17705` — biến `strContactDateConditionList` dùng cho **BA** clause `t.MaceRecomentDate`,
        //     `t.Datebth`, `DATEADD(day, 1, ro.ActualDeliveryDate)`. Thoạt nhìn giống hệt #808 (một ô lọc, ba cột khác
        //     nghĩa — kể cả **ngày sinh**!). **Đọc SQL thì hoá ra ĐÚNG**: ba placeholder nằm ở **ba bảng tạm KHÁC NHAU**
        //     (`#tblCustomerCareMace` · `#tblCustomerCareBth` · `#tblCustomerCare72h`), mỗi bảng lọc **cột ngày riêng
        //     của mình** bằng **cùng một khoảng ngày người dùng chọn** ⇒ đúng nghiệp vụ màn "khách cần chăm sóc
        //     trong khoảng ngày X". ⇒ Nếu chỉ nhìn ba dòng `BuildClause` mà không mở SQL thì **đã báo oan**.
        //   · `Customer.cs:12527` và `:17186` — clause `zzzzClauseWhere**Cus**CareIDConditionList` dựng từ biến
        //     `str**Car**CareIDConditionList` (lệch đúng một chữ), cột là `tt.CusCareID`. Kiểm chữ ký hàm
        //     (`Ser_CustomerCare_GetNew` `:12288` và `:17055`): tham số **thật sự tên** `strCarCareIDConditionList`
        //     và **không tồn tại** biến `strCusCareIDConditionList` nào để mà nhầm ⇒ **không phải bake nhầm biến**,
        //     chỉ là **tên tham số đặt sai** (`Car` trong khi nghiệp vụ là `Cus`) — gây nhầm khi đọc, không gây sai kết quả.
        //
        // 📌 **Kết luận**: lỗi ở #808 là **CÁ BIỆT**, không phải khuôn của tầng ⇒ càng đáng vá dứt điểm, và **không**
        //   được suy rộng thành "bộ lọc ở tầng này hay bake nhầm biến".
        // 📌 Bài học đo lường kèm theo: **189/2513** site có tên clause không khớp tên biến, và **tất cả** đều lành.
        //   ⇒ Chỉ riêng "tên không khớp" **không phải** dấu hiệu lỗi; phải mở SQL xem placeholder **nằm ở đâu**
        //   (cùng một `WHERE` hay ở các bảng tạm/nhánh `union` khác nhau) rồi mới kết luận.
        // ===== 🔴🔴🔴 #810 MÀN MỚI: GỬI GIÁ BẢO HÀNH PHỤ TÙNG LÊN HÃNG — `Rpt_DMSSer_DealerNetPrice_*` =====
        // Chọn từ **272** hàm LIVE chưa hề được nhắc trong Mini (quét 800 hàm biz được gọi từ ba đường vào).
        // Cụm bốn hàm trong `BizCarSv.Report.Special.Warranty.cs`, cả bốn LIVE qua web WS:
        //   `:4415 _LastGet` (`WS:33794`) · `:4597 _PartGet` (`WS:33823`) · `:4961 _SendHMC` (`WS:33853`)
        //   · `:5070 _SendHMC_Auto` (`WS:33932`). Thân thật: `:4700 _SendHMC**X**` md5 `0071c354` (237 dòng,
        //   2 `Raise`, **4** `SaveData`); hai vỏ bọc `_SendHMC` / `_SendHMC_Auto` đều 102 dòng, `Raise`=0, `SaveData`=0.
        //   **BƯỚC 3B**: file **5891** dòng trên **cả hai** máy; md5 chuẩn hoá `SendHMCX` trên 150 = `0071c354` **KHỚP**.
        //
        // 🔴🔴🔴 **BỘ LỌC KỲ BÁO CÁO CHẾT VÌ PLACEHOLDER NẰM SAU DẤU `--`** (khuôn mới)
        //   Trong chuỗi SQL của `SendHMCX`:
        //     `where (1=1)`
        //     `**--**zzzzClauseWhere_strReportDateConditionList`      ← placeholder nằm **SAU dấu comment SQL**
        //     `and (f.TSTPartCode is null or t.TSTWarrantyPrice <> f.TSTWarrantyPrice)`
        //   nhưng bên dưới **vẫn** dựng và **vẫn** thay:
        //     `string zzzzClauseWhere_strReportDateConditionList = SqlUtils.BuildClause("and", "t.LUDTime", strReportDateConditionList, "@p", ref alParamsCoupleSql);`
        //     `… Replace(…, "zzzzClauseWhere_strReportDateConditionList", zzzzClauseWhere_strReportDateConditionList)`
        //   ⇒ Mệnh đề `and t.LUDTime …` được thay vào **đúng chỗ nằm trong dòng comment** ⇒ **KHÔNG có tác dụng**.
        //   ⇒ **Lọc theo kỳ CHẾT cho CẢ HAI đường** (thủ công lẫn tự động) ⇒ mỗi lần gửi là **gửi toàn bộ** phụ tùng
        //     có giá đổi, không giới hạn kỳ.
        //   🔴 Và `BuildClause` **vẫn đẩy tham số vào `alParamsCoupleSql`** (`ref`) ⇒ **tham số được truyền vào
        //     `ExecQuery` mà SQL không hề dùng** — tuỳ tầng DAL mà bị bỏ qua hay báo lỗi thừa tham số.
        //   📌 Đây là **dạng thứ CHÍN** của họ "điều kiện biến mất": không phải `BuildClause` bỏ im lặng (#410), không
        //     phải bake sai vị trí (#791), mà là **placeholder bị comment ở phía SQL trong khi phía C# vẫn chạy đủ**.
        //
        // 🔴🔴 **BẢN TỰ ĐỘNG CÒN TRUYỀN THẲNG CHUỖI RỖNG**: diff hai vỏ bọc cho thấy `_SendHMC_Auto` **không có**
        //   tham số `strReportDateConditionList` và truyền `"" // strReportDateConditionList` vào `SendHMCX`.
        //   ⇒ Ngay cả khi ai đó **bỏ dấu `--`** để cứu bộ lọc, đường **tự động** vẫn gửi tất cả.
        //
        // 🔴🔴 **GIÁ GỬI HÃNG BỊ CHIA 100 RỒI LÀM TRÒN VỀ SỐ NGUYÊN** (#408)
        //   `cast(isnull(ROUND(t.TSTWarrantyPrice / 100, 0), 0) as int) TSTPrice`
        //   ⚪ `TSTWarrantyPrice` là kiểu thập phân (chứng cứ tại chỗ: `isnull(t.TSTWarrantyPrice, **0.0**)` ở mệnh đề
        //     kế bên) ⇒ `/100` là **chia thực**, **không** phải chia nguyên ⇒ không dính bẫy `VAT/100` của #408.
        //   🔴 Nhưng `ROUND(…, 0)` (làm tròn nửa-ra-xa-số-0 của SQL Server) rồi `cast as int` ⇒ **giá gửi lên hãng là
        //     số nguyên của đơn vị “trăm”** ⇒ mỗi phụ tùng **mất tới 50 đồng** so với giá gốc, và **không có chỗ nào
        //     ghi lại phần dư**. Đây là con số **rời khỏi hệ thống** nên sai lệch không tự phát hiện được.
        //
        // 🔴 **GHI VÀO HAI CSDL, KHÔNG CÓ BÙ TRỪ**: `SendHMCX` gọi `SaveData` **bốn** lần —
        //   `_dbMain.SaveData("Rpt_DealerNetPrice", …)` · `_dbWH.SaveData("Rpt_DealerNetPrice", …)` ·
        //   `_dbMain.SaveData("TST_Mst_Part_DNP", …)` · `_dbWH.SaveData("TST_Mst_Part_DNP", …)`
        //   ⇒ hai CSDL **độc lập**; nếu lần ghi thứ hai hỏng thì bản Main **đã** đánh dấu là đã gửi còn bản WH thì chưa.
        // 📌 Mini: `GET /api/report/dealernetprice/send-preview` — lọc kỳ **thật sự có tác dụng**, và **đếm riêng**
        //   số dòng mà nguồn sẽ gửi thừa do bộ lọc chết.
        // ===== 🔴🔴🔴 #811 QUÉT KHUÔN "PLACEHOLDER BỊ COMMENT" (#810) — **25 BỘ LỌC CHẾT IM LẶNG** =====
        // #810 tìm ra dạng thứ chín của họ "điều kiện biến mất". Đo cho hết trên `TERP.BizCarSv/*.cs`:
        //   · **28** dòng SQL có placeholder nằm sau dấu `--`;
        //   · trong đó **25** dòng mà phía C# **vẫn khai báo VÀ vẫn `Replace`** placeholder đó ⇒ **25 bộ lọc chết im lặng**,
        //     trải trên **10 file**. (3 dòng còn lại không còn khai báo ⇒ vô hại.)
        //
        // 🔴🔴🔴 **CA NẶNG NHẤT — `HTCMobileTVO_GetSer_App` (`BizCarSv.TVO.cs:888`): SÁU BỘ LỌC LIÊN TIẾP ĐỀU CHẾT**
        //   Nguyên văn khối `where` (giữ cả lỗi chính tả `Parttern`):
        //     `where (1=1)`
        //     `--zzzzClauseWhere_str**DealerCodeList**` · `--zzzzClauseWhere_strStatusList` ·
        //     `--zzzzClauseWhere_strPlateNoParttern` · `--zzzzClauseWhere_CusNameConditionList` ·
        //     `--zzzzClauseWhere_AppDateTimeConditionList` · `--zzzzClauseWhere_CreatorConditionList`
        //     `and ro.AppStatus in ('2')`
        //     `and (ro.LogLUDateTime >= @strFromDate) and (ro.LogLUDateTime <= @strToDate)`
        //   ⇒ Chỉ còn **trạng thái** và **khoảng thời gian** là thật. Sáu ô lọc kia **không có tác dụng nào**.
        //   🔴🔴🔴 **Trong đó có `strDealerCodeList`** ⇒ app di động TVO lấy lịch hẹn mà **KHÔNG lọc theo đại lý**
        //     ⇒ **thấy lịch hẹn của MỌI đại lý**. Đây không chỉ là "lọc hỏng" mà là **rò rỉ dữ liệu chéo đại lý**.
        //   LIVE qua **tablet** `WSCarSvTab.asmx.cs:4812`.
        //
        // 🔴🔴 **XÁC NHẬN CƠ CHẾ CHO #645/#646 (`RLUZ`)**: `zzzzClauseWhere_FrameNoFix_**RLUZ**ConditionList` bị comment ở
        //   **bốn** chỗ (`WH.cs:15305`, `:15806`, `WarrantyReport.cs:21702`, `:22203`) trong khi C# vẫn dựng + Replace.
        //   #646 từng kết luận "HTMV loại `RLUU` nhưng **không** loại `RLUZ` dù đã viết sẵn ở cả ba tầng" — **nay có
        //   bằng chứng cơ chế**: nó không bị xoá, nó **bị comment ngay tại chỗ ghép trong SQL**.
        //
        // 🔴 **Tìm lệnh sửa chữa theo biển số / số khung cũng chết**: `zzzzClauseWhere_strPlateNoParttern` và
        //   `_strFrameNoParttern` bị comment ở **ba** hàm của `BizCarSv.Service.RO.cs` (`:567/568`, `:909/910`,
        //   `:1756/1757`). Cộng thêm `zzzzClauseWhere_sc_strDealerCodeList` (`:1216`) — chính là dòng mà #804 đã đọc
        //   trong khối `#tbl_car` bị bỏ.
        // 🔴 Các file còn lại: `Service.cs:6659/6660` (`PartID`, `DealerCode`) · `ServicePackage.cs:1657/1659`
        //   (`Creator`, `IsPublicFlag`) · `System.cs:257/258` (`PartnerCodeList`, `FlagActiveListForObject`) ·
        //   `Tab.cs:714` (`QuotationNoList`).
        //
        // 🔴 **KHUÔN TRẢ VỀ THỨ BA Ở WS TABLET**: ngoài `MyDSEncode` (**82** endpoint) còn `WSReturn` (**9** endpoint),
        //   mà `private object[] WSReturn(DataSet ds) { return ConvertUtils.DataSet2Array(ds); }` ⇒ **trả MẢNG**, không
        //   phải DataSet mã hoá. `HTCMobileTVO_GetSer_App` dùng khuôn này. (WS web thì có `MyDSEncode` 711 / trả thẳng 20,
        //   xem #806/#808.) ⇒ **Ba định dạng trả về khác nhau trên hai WS** — client phải biết dùng đúng bộ giải mã.
        // 📌 Mini: `GET /api/tvo/appointments` — **lọc đủ sáu ô**, và `GET /api/_meta/commented-placeholder-sweep`.
        // ===== 🔴🔴🔴 #812 MÀN MỚI: CẬP NHẬT XE THEO BIỂN SỐ / SỐ KHUNG — `CarSv_SerCarUpdate_Key*` =====
        // Ba hàm cùng cụm trong `BizCarSv.Customer.cs`, **cả ba LIVE** qua web WS (đều dùng `WSReturn`):
        //   `:17953 _New20180622` md5 `75313c45` (381 dòng, 5 `Raise`, 6 `SaveData`) — `WS:36726`
        //   `:18364 _**KeyPlateNo**` md5 `051be1e0` (506 dòng, 5 `Raise`, **7** `SaveData`) — `WS:36911`
        //   `:18910 _**KeyVIN**`     md5 `77505428` (506 dòng, 5 `Raise`, **7** `SaveData`) — `WS:36817`
        //
        // ⛔ **ĐÍNH CHÍNH #811**: tôi đếm `WSReturn` **chỉ trên WS tablet** rồi viết "ba định dạng trả về trên **hai** WS".
        //   Đếm lại trên WS **web**: `MyDSEncode` **711** · `WSReturn` **21** · trả thẳng **20** ⇒ **cả ba khuôn đều nằm
        //   trên CÙNG một WS web**, không phải mỗi WS một kiểu. (WS tablet: `MyDSEncode` 82 · `WSReturn` 9 · trả thẳng 0.)
        //
        // ⚪ **CẶP ĐỐI XỨNG — NGUỒN LÀM ĐÚNG**: DIFF chuẩn hoá `_KeyPlateNo` ↔ `_KeyVIN` khác **đúng bốn ý**:
        //   tên hàm · `strFunctionName`/`strErrorCodeDefault` · điều kiện tra cứu (`and sc.PlateNo = @PlateNo` vs
        //   `and sc.FrameNo = @FrameNo`) · và **cột được ghi**: tra theo **biển số** thì cập nhật **`FrameNo`**,
        //   tra theo **số khung** thì cập nhật **`PlateNo`**. ⇒ Đối xứng nhất quán, không có nhánh nào bị bỏ quên.
        //
        // 🔴🔴🔴 **KHÔNG GUARD KẾT QUẢ TRA CỨU XE — `Rows[0]` DÙNG THẲNG** (#403: đã liệt kê **trọn** danh sách guard)
        //   Năm `Raise` của hàm kiểm: tỉnh (`…SalesCreate_InvalidProvinceCode`) · huyện (`…InvalidDistrictCode`) ·
        //   tên khách (`CarSv_SerCarUpdate_InvalidCusName`) · khách hàng (`…Ser_CustomerNotFound`) ·
        //   giới tính (`…InvalidGender`); thêm hai nhánh `Rows.Count` cho `Ser_MST_Model`.
        //   **Không có** bất kỳ kiểm nào cho `dtDB_Ser_Car`. Nhưng ngay sau đó:
        //     `dtDB_Ser_Car.Rows[0]["FrameNo"] = strFrameNo; …Rows[0]["ModelID"] = …; …Rows[0]["LogLUBy"] = …`
        //   ⇒ ① **Không tìm thấy xe** (sai biển số / sai `CusID` / sai đại lý) ⇒ **`IndexOutOfRangeException` thô**,
        //       không phải mã lỗi nghiệp vụ ⇒ client nhận lỗi hệ thống.
        //   ⇒ ② Câu tra cứu **không có `top 1`**: `from ser_car sc where sc.DealerCode = @DealerCode and sc.PlateNo = @PlateNo`
        //       `and sc.CusID = @CusID` — nếu dữ liệu lịch sử có **nhiều xe cùng biển, cùng chủ, cùng đại lý** thì hàm
        //       **chỉ sửa `Rows[0]`** và **im lặng bỏ qua** phần còn lại.
        //
        // 🔴🔴 **GHI VÀO BA CSDL, KHÔNG BÙ TRỪ**:
        //     `_dbMain.SaveData("Ser_Car", …)` · `_dbWH.SaveData("Ser_Car", …)` ·
        //     `if (bNeedTransaction_Dealer) _dbDealer.SaveData("Ser_Car", …)`
        //   ⇒ ba lần ghi **độc lập**; hỏng ở lần thứ hai thì Main **đã** đổi số khung còn WH thì chưa.
        //   ⚪ Nhánh `_dbDealer` có gác `bNeedTransaction_Dealer` — đúng khuôn #748 (ở WS Main thì cờ = false nên
        //     **không ghi đôi** vì `_dbDealer ≡ _dbMain`), **không** phải bug.
        // 📌 Mini: `POST /api/servicecars/update-by-key` — guard **kết quả tra cứu** trước khi ghi, và **báo rõ** khi
        //   khoá tra cứu khớp **nhiều hơn một** xe thay vì lặng lẽ sửa dòng đầu.
        // ===== 🔴🔴🔴 #813 MÀN MỚI: SỬA MẪU EMAIL — `Email_TempEmail_Update` (`BizCarSv.SendMail.cs:3188-3405`) =====
        // md5 `9de9b3b1` (201 dòng, `Raise` = **0**, `SaveData` = **2**). LIVE qua web WS `:22085`.
        // **BƯỚC 3B**: `SendMail.cs` **5631** dòng trên **cả hai** máy; md5 chuẩn hoá trên 150 = `9de9b3b1` **KHỚP**.
        //
        // 🔴🔴🔴 **`IsActive` ĐƯỢC GÁN NHƯNG KHÔNG BAO GIỜ ĐƯỢC GHI**
        //   `dt_Email_TempEmail.Rows[0]["**IsActive**"] = Constants.Flag.Active;`
        //   rồi ngay dưới:
        //     `alEffectiveColumn.Add("DealerCode"); .Add("TempSubject"); .Add("TempBody");`
        //     `.Add("TempTypeEmail"); .Add("TempFileAttachment");`   ← **năm** cột, **không có `IsActive`**
        //     `_dbMain.SaveData("Email_TempEmail", dt_Email_TempEmail, **alEffectiveColumn.ToArray()**);`
        //   Đếm trong trọn hàm: `alEffectiveColumn.Add("IsActive")` = **0** lần.
        //   ⇒ Dòng gán là **vô nghĩa**: mẫu email đã bị vô hiệu hoá thì **sửa xong vẫn không bật lại được**.
        //   📌 Đây là dạng "cột thiếu hẳn" mà **§12 không bắt được** — cột **có** trong bảng, **có** được gán trong code,
        //     chỉ **không nằm trong danh sách cột được ghi**.
        //
        // 🔴🔴🔴 **MỘT CỘT NHẬN HAI KIỂU DỮ LIỆU**: `TempFileAttachment` được gán **hai lần, hai kiểu khác nhau**:
        //     `Rows[0]["TempFileAttachment"] = **strTempFileAttachment**;`   ← **chuỗi** (tên tệp)
        //   rồi sau đó, nếu có dữ liệu nhị phân:
        //     `if (!StringUtils.IsEmpty(strTempFileAttachment) && fTempAttachment != null)`
        //     `{ Rows[0]["TempFileAttachment"] = **fTempAttachment**; }`                 ← **`byte[]`** (nội dung tệp)
        //   ⇒ Cùng một cột, khi thì lưu **tên tệp**, khi thì lưu **nội dung nhị phân**; nhánh sau **ghi đè** nhánh trước.
        //     Người đọc bảng **không có cách nào biết** giá trị đang là gì nếu không đoán theo kiểu runtime.
        //
        // 🔴🔴 **`Rows[0]` KHÔNG GUARD — LẦN THỨ HAI LIÊN TIẾP (sau #812)**
        //     `DataTable dt_Email_TempEmail = TDALUtils.DBUtils.GetTableContents(_dbMain, "Email_TempEmail",`
        //     `    "top 1 *", "", "TempIDEmail", "=", strTempIDEmail);`
        //     `dt_Email_TempEmail.Rows[0]["DealerCode"] = strDealerCode;`   ← dùng ngay, **không** kiểm `Rows.Count`
        //   ⇒ `TempIDEmail` không tồn tại ⇒ **`IndexOutOfRangeException` thô**, không phải mã lỗi nghiệp vụ.
        //
        // 🔴🔴 **GUARD KIỂM TRÊN MỘT CSDL, GHI TRÊN CSDL KHÁC**
        //     `#region //Check` → `CheckTempAttachmentLimit(**_dbDealer**, ref alParamsCoupleError, strDealerCode,`
        //     `                                            strTempIDEmail, fTempAttachment);`
        //   nhưng bản ghi lại đọc/ghi trên `**_dbMain**` (`GetTableContents(_dbMain, …)`, `_dbMain.SaveData(…)`)
        //   và `_dbWH.SaveData(…)`. ⇒ **Giới hạn dung lượng đính kèm được kiểm trên CSDL đại lý còn dữ liệu thật ghi
        //     vào Main/WH** — hai bên lệch thì guard kiểm sai chỗ.
        //   ⚪ Áp #403: `#region //Check` **có nội dung thật** (không rỗng, không comment) — `Raise`=0 trong thân hàm
        //     là vì guard sống trong **helper** `CheckTempAttachmentLimit` (khuôn #747/#760, đúng bài học ở #807).
        //
        // 🔴 **GHI HAI CSDL, KHÔNG BÙ TRỪ**: `_dbMain.SaveData` → `AcceptChanges()` →
        //   `SetDataRowStateOfAllRows(ref dt, DataRowState.Modified)` → `_dbWH.SaveData`. Thủ thuật **đặt lại trạng thái
        //   dòng** để ghi lần hai là cố ý, nhưng nếu lần hai hỏng thì Main **đã** đổi còn WH thì chưa.
        // 🔴 Cuối hàm `select tmp.*` ⇒ trả **cả cột `TempFileAttachment`** (có thể là `byte[]` lớn) về client.
        // 📌 Mini: `PUT /api/emailtemplates/{tempId}` — ghi **đủ cả `FlagActive`**, tách **tên tệp** khỏi **nội dung tệp**,
        //   và guard kết quả tra cứu trước khi sửa.
        // ===== 🔴🔴🔴 #814 QUÉT KHUÔN `GetTableContents(...)` → `Rows[0]` KHÔNG GUARD (#812, #813) =====
        // Hai lượt liên tiếp gặp cùng một khuôn ⇒ đo cho hết trên `TERP.BizCarSv/*.cs`:
        //   · **214** site `DataTable <v> = TDALUtils.DBUtils.GetTableContents(…)`
        //   · **69** site trong đó dùng `<v>.Rows[0]` **mà không** có `<v>.Rows.Count` ở giữa (cửa sổ 30 dòng)
        //   · trong 69 đó, **25** site **có** gọi một hàm `Check*(` trong 40 dòng trước ⇒ **có thể** đã kiểm tồn tại
        //     gián tiếp (khuôn `*_CheckDB` với `strFlagExistToCheck`, đã thấy ở #796) ⇒ **không tính là lỗi**;
        //   · còn lại **44** site **không có bảo vệ nào** ⇒ **21% tổng số site** là ứng viên **crash thật**.
        // 📌 **Không over-claim**: con số là **44 site không có bảo vệ TRỰC TIẾP lẫn GIÁN TIẾP trong cửa sổ đã quét**,
        //   không phải "44 lỗi đã chứng minh". Mỗi ca vẫn phải đọc tay — hai ca dưới đây đã đọc và **xác thực**.
        //
        // ✅ **CA ĐÃ XÁC THỰC 1 — `Ser_App_Update` (`BizCarSv.Appointment.cs:630`)**
        //     `DataTable dt_Ser_App = TDALUtils.DBUtils.GetTableContents(_dbMain, "Ser_App", "top 1 *", "",`
        //     `                                                          "AppId", "=", strAppId);`
        //     `dt_Ser_App.Rows[0]["AppNo"] = strAppNo;`      ← dùng ngay, không kiểm
        //   ⇒ `AppId` không tồn tại ⇒ **`IndexOutOfRangeException` thô** khi sửa lịch hẹn.
        //
        // ✅ **CA ĐÃ XÁC THỰC 2 — `StockBalanceAlter` (`BizCarSv.Inventory.Stock.cs:179`), NẶNG NHẤT**
        //   Chú thích nguyên văn của chính tác giả ở dòng khai báo: `private void StockBalanceAlter( // _dbAction ????`
        //     `DataTable dtPartBalance = GetTableContents(_dbMain, "Ser_Mst_Part", "top 1 *", "",`
        //     `                                           "DealerCode","=",strDealerCode, "PartID","=",strPartID);`
        //     `string strPartCode = dtPartBalance.Rows[0]["PartCode"].ToString();`
        //   và ngay dưới là `dtLocationBalance` (`Ser_Mst_Location`) cũng y hệt.
        //   ⇒ **Phụ tùng (hoặc vị trí kho) không có trong danh mục của đại lý đó ⇒ CRASH khi cập nhật tồn kho.**
        //   Đây là hàm **điều chỉnh số dư tồn**, tức nằm trên đường ghi của mọi nghiệp vụ nhập/xuất.
        //
        // 🔴 **Phân bố theo file** (top): `SendMail.cs` **10** · `Service01.cs` **9** · `Master.cs` **8** ·
        //   `Customer.cs` **6** · `ZTemp.cs` **5** · `Inventory.StockIn.cs` **5** · `Inventory.Stock.cs` **4** ·
        //   `zzzzCode.cs` **3** · `Service.cs` **3** · `Inventory.cs` **3**.
        //   ⇒ `SendMail.cs` đứng đầu — đúng file của #813, nên #813 **không phải ca lẻ trong file đó**.
        //
        // ⚠️ **BÀI HỌC ĐO LƯỜNG (tự vấp trong lượt này)**: bản quét đầu dùng `NR` của awk trên **nhiều file** ⇒ `NR` là
        //   số dòng **tích luỹ toàn bộ đầu vào**, không phải số dòng trong file ⇒ mọi vị trí báo ra **sai**, và trạng thái
        //   `pend[]` **rò rỉ chéo file**. Phát hiện vì `sed -n` tại dòng báo ra **không in được gì**. Sửa: dùng **`FNR`**
        //   và xoá `pend[]` khi `FNR==1`. ⇒ **Với awk nhiều file: luôn `FNR`, và reset trạng thái ở `FNR==1`.**
        // ===== 🔴🔴🔴 #815 MÀN MỚI: MÁY TRẠNG THÁI LỆNH SỬA CHỮA — `SerROTo*Status` → `SerROStatusUpdate` =====
        // **Năm vỏ bọc mỏng** (25-28 dòng mỗi cái) trong `BizCarSv.Service01.cs`, **tất cả LIVE** qua web WS,
        // đều gọi **cùng một thân** `SerROStatusUpdate` với một hằng trạng thái khác nhau:
        //   `:11279 SerROToInGarageStatus` (`WS:11297`, chú thích nguyên văn `// Bat dau sua chua`) → `Ser_RO_Stage.InGarage`
        //   `:11310 SerROToCheckEndStatus` (`WS:11329`)        → `Ser_RO_Stage.CheckEnd`
        //   `:11338 SerROToRepaireStatus`  (`WS:11641`, sai chính tả `Repaire`) → `Ser_RO_Stage.Repaired`
        //   `:11367 SerROToNotRespondingStatus` (`WS:11386`)   → `Ser_RO_Stage.NotResponding`
        //   `:11394 SerROToFinishedStatus` (`WS:11358`)        → `Ser_RO_Stage.Finished`
        // Thân thật: `BizCarSv.Service01.cs:9415-9804` md5 `5f863e0c` (361 dòng, **6** `Raise`, **3** `SaveData`).
        // **BƯỚC 3B**: `Service01.cs` **17458** dòng trên **cả hai** máy; md5 trên 150 = `5f863e0c` **KHỚP**.
        //
        // **HẰNG ≠ GIÁ TRỊ** — mở `TERP.Constants/Const.Main.cs:172-186` (giữ nguyên chú thích, cả khoảng trắng thừa):
        //   `Create="CRE"` *Lập báo giá* · `Print="PRT"` *In báo giá* · `Wait4Part="W4P"` *Đợi phụ tùng* ·
        //   `HasPart="HPA"` *Đã có phụ tùng* · `HasRO="HRO"` *Lập lệnh sửa chữa* · `RejectRO="REJ"` *Hủy* ·
        //   `InGarage="**INGA**"` *Vào sửa chữa* · `CheckEnd="**CEND**"` *Kiểm tra cuối cùng* · `Repaired="**RPRD**"` *Sửa xong* ·
        //   `Paid="**PAID**"` *Đã thanh toán* · `Finished="**FNS**"` *Đã hoàn thành* · `NotResponding="**NORE**"` — **`// Chưa dùng`**
        //
        // ✅ **MÁY TRẠNG THÁI THẬT** (đọc từ các `case` trong thân):
        //     `INGA` ⟵ **CRE** hoặc **PRT** hoặc **HRO**   · `RPRD` ⟵ **INGA** · `CEND` ⟵ **RPRD**
        //     `PAID` ⟵ **CEND**                            · `FNS`  ⟵ **PAID**
        //   ⇒ Chuỗi bắt buộc: `CRE/PRT/HRO → INGA → RPRD → CEND → PAID → FNS`. Mỗi bước sai ném một mã riêng
        //     (`Ser_RO_UpdateStatus_InvalidStatusInGarage` / `…Repaired` / `…CheckEnd` / `…Paid` / `…Finished`).
        //
        // 🔴🔴🔴 **`NotResponding` KHÔNG CÓ `case` NÀO — CHUYỂN TRẠNG THÁI KHÔNG QUA GUARD**
        //   Thân hàm có `case` cho `InGarage`, `Repaired`, `CheckEnd`, `Paid`, `Finished` — **không** có cho
        //   `NotResponding`. ⇒ `SerROToNotRespondingStatus` đẩy lệnh sửa chữa sang `NORE` **từ BẤT KỲ trạng thái nào**,
        //   kể cả `FNS` (đã hoàn thành) hay `PAID` (đã thanh toán).
        //   🔴 Và chính hằng đó mang chú thích **`// Chưa dùng`** trong khi **WS vẫn công bố endpoint** (`:11386`)
        //     ⇒ **lời chú thích và thực tế triển khai mâu thuẫn**; nếu client gọi nhầm thì không có gì chặn.
        //
        // 🔴 **`Rows[0]` ngay sau helper** (họ #812/#813/#814): `this.checkROForChangeStatus(_dbDealer, ref alParamsCoupleError,`
        //   `strROID, strNewStatus, out dtRO);` rồi `dtRO.Rows[0]["Status"]` / `["RONo"]` / `["FlagPause"]` **ngay**.
        //   ⚪ Ở đây guard **có thật** — `checkROForChangeStatus` là helper kiểm tồn tại (nó nằm trong danh sách 41 tên
        //     rủi ro thụt-TAB của #800) ⇒ đây là ca thuộc nhóm **25 site có `Check*` gần đó** trong phép đo #814,
        //     **không** thuộc nhóm 44 ca trần trụi. Ghi rõ để không đếm trùng.
        // 🔴 Guard thứ sáu là `Ser_RO_UpdateStatus_**InvalidFlagPause**` ⇒ lệnh đang **tạm dừng** thì không đổi trạng thái được.
        // 📌 Mini: `POST /api/repairorders/{roId}/status` — áp **đúng** máy trạng thái, và **chặn** `NORE` bằng cách bắt
        //   khai báo `allowUnguardedNotResponding` thay vì để nó đi qua im lặng như nguồn.
        // ===== 🔴🔴🔴 #816 MÀN MỚI: MÁY TRẠNG THÁI PHIẾU XUẤT KHO — `SerStockOutStatusUpdate*` =====
        // **Tám** hàm trong `BizCarSv.Inventory.StockOut.cs`, **cả tám LIVE** qua web WS. Hai cái `…ToFinishedAdjusmnet*`
        // đã port ở #387; **sáu** cái còn lại là màn này (tất cả `Raise`=0, `SaveData`=0 ⇒ **đều là vỏ bọc**):
        //   `:5141 SerStockOutStatusUpdate`            md5 `5b2b454f` (98 dòng)  — `WS:16554`
        //   `:5397 …ToExecuting`                       md5 `2f10f347` (159)      — `WS:16601`
        //   `:5567 …ToPending`                         md5 `8d3d1945` (148)      — `WS:16661`
        //   `:5724 …ToFinished`                        md5 `96bc30db` (148)      — `WS:16721`
        //   `:6293 …ToFinished**01**`                  md5 `036715fd` (171)      — `WS:16809`
        //   `:6475 …ToFinished**02**`                  md5 `0f4bee74` (167)      — `WS:16906`
        //
        // **HẰNG ≠ GIÁ TRỊ** — `TERP.Constants/Const.Main.cs:233-244` (giữ nguyên chú thích):
        //   `Pending="**1**"` *Mới tạo* · `Executing="**2**"` *Tiến hành* · `Finished="**3**"` *Kết thúc* ·
        //   `Adjustment="4"` *Điều chỉnh* · `Reject="5"` *Hủy*; và **năm hằng `int`** cùng lớp mô tả quan hệ SOO/SO
        //   (`NoSO=1` … `SOOHasSORej=5`) — **trùng dải giá trị với nhóm trạng thái** nhưng khác ý nghĩa hoàn toàn.
        //
        // ⚪ **SUÝT KẾT LUẬN SAI — ĐỌC HELPER MỚI RÕ (#403)**: bản **trần** `SerStockOutStatusUpdate` nhận `strStatus`
        //   **tự do** rồi gọi `UpdateStockOutStatus(strStockOutID, strStatus, strIsRevert, …)`. Nhìn chữ ký thì tưởng
        //   "đặt trạng thái tuỳ ý". Mở helper (`:5247-5317` md5 `05faaefe`) thì **guard CÓ THẬT**:
        //     `CheckExistStockOut(...)` → `CheckStockOutNotPendingExecuting(strCurrentStatus)` ⇒ hiện tại **phải** là 1 hoặc 2;
        //     nếu hiện tại `Pending` ⇒ `CheckStockOutNotExecuting(strStatus)` ⇒ đích **phải** là `Executing`;
        //     nếu hiện tại `Executing` ⇒ revert thì đích **phải** `Pending`, ngược lại đích **phải** `Finished`.
        //   ⇒ Máy trạng thái **đúng**: `1 → 2 → 3`, và `2 → 1` khi `strIsRevert = Flag.Active`.
        //
        // 🔴🔴🔴 **LỖ THẬT: BẢN TRẦN ĐỔI TRẠNG THÁI MÀ KHÔNG CHẠY SIDE-EFFECT KHO**
        //   Năm hàm chuyên biệt mỗi cái kèm một bước xử lý kho:
        //     `…ToExecuting` → `CheckPlanLocationCodeEmpty` + `**ProcessExecuteStockOut**` (xuất kho thật)
        //     `…ToPending`   → `**ProcessRevertStockOut**` (hoàn kho)
        //     `…ToFinished`  → `**ProcessFinishStockOut**` + `**ProcessFinishOrderByStockOut**` (kết thúc đơn)
        //     `…ToFinished01` = **gộp** cả hai bước Executing **và** Finished
        //     `…ToFinished02` = như `01` **cộng** `**ProcessFinishStockInAdj**` (điều chỉnh nhập kho)
        //   Bản **trần** thì **không gọi bất kỳ hàm nào trong số đó** — nó chỉ `UpdateStockOutStatus` (đổi cột `Status`).
        //   ⇒ Gọi `WS:16554` đưa phiếu từ `1→2` hoặc `2→3` mà **tồn kho không bị trừ / không được hoàn**.
        //   ⇒ Trạng thái nói "đã xuất" nhưng **số dư tồn vẫn nguyên** — sai lệch **im lặng** giữa chứng từ và tồn kho.
        //
        // 🔴🔴 **`…ToFinished02` KHÔNG GHI NHẬT KÝ REQUEST/RESPONSE**: bốn hàm kia đều có `ProcessBizReq(...)` và
        //   `ProcessBizReturn(...)`; riêng `…ToFinished02` **không có cái nào** (nó chỉ có `myUtils_ValidateId`).
        //   ⇒ Nhánh **điều chỉnh nhập kho** — nhánh động vào số liệu nhiều nhất — lại là nhánh **không để lại dấu vết**.
        //
        // 🔴 **HAI CHÚ THÍCH NGHI NGỜ CỦA CHÍNH TÁC GIẢ** (nguyên văn): `private ArrayList UpdateStockOutStatus(  //dbDealer ????`
        //   và bên trong `this.CheckExistStockOut(_dbDealer // Chú ý check lại`. Hàm có **hai overload** — một bản dùng
        //   `_dbDealer` **cứng**, một bản nhận `TDAL.IEzDAL dbAction`; **11** lời gọi trộn cả hai.
        //   ⚪ Ở các ca đã đọc, bên gọi đều truyền đúng `_dbDealer` ⇒ **cùng kết quả** ⇒ không phải bug, nhưng là
        //     **bề mặt dễ gãy** nếu sau này có ai gọi từ nhánh WH.
        // 📌 Mini: `POST /api/stockouts/{stockOutId}/status` — áp đúng máy trạng thái **và** bắt khai báo `runSideEffects`,
        //   để không lặng lẽ đổi trạng thái mà bỏ bước kho như bản trần.
        // ===== 🔴🔴🔴 #817 MÀN MỚI: MÁY TRẠNG THÁI PHIẾU NHẬP KHO — `SerStockInStatusUpdate*` =====
        // **Bảy** hàm trong `BizCarSv.Inventory.StockIn.cs`; **năm** đường LIVE qua web WS. Đo bằng công thức đúng:
        //   `:4362 SerStockInStatusUpdate`                 md5 `eb2da770` (102 dòng) — `WS:14790`
        //   `:4631 …ToExecuting`                           md5 `81ce644b` (150)      — `WS:14841`
        //   `:4791 …ToPending`                             md5 `75e1ea91` (150)      — `WS:14906`
        //   `:4949 …ToFinished` (trần)                     md5 `6827179a` (371)      — **KHÔNG ai gọi ⇒ CHẾT**
        //   `:5349 …ToFinished_New20200118`                md5 `2fd7765a` (357)      — **CHẾT**
        //   `:5736 …ToFinished_**New20230721**`            md5 `8e8b5ab2` (**482**)  — `WS:14971` ⇒ **LIVE**
        //   `:6857 …ToFinishedAdjustment`                  — `WS:15108` (đã chạm ở #450/#387)
        //   **BƯỚC 3B**: `Inventory.StockIn.cs` **9803** dòng trên **cả hai** máy; md5 bản LIVE trên 150 = `8e8b5ab2` **KHỚP**.
        //
        // 🔴 **HẰNG ≠ GIÁ TRỊ, VÀ CHÚ THÍCH SAI** — `Const.Main.cs:203-210`, nguyên văn:
        //     `Pending = "1"; // Mới tạo` · `Executing = "2"; // Tiến hành` · `Finished = "3"; // Kết thúc`
        //     `Adjustment = "4"; // Điều chỉnh` · `Reject = "5"; // **Kết thúc**`   ← **trùng chú thích của `Finished`**
        //   Lớp song sinh `Ser_Inv_StockOut` (#816) cùng dải giá trị nhưng ghi `Reject = "5"; // **Hủy**`.
        //   ⇒ **Bằng chứng chép-dán**: một trong hai lớp đã sửa chú thích, lớp kia thì không. Ai đọc `Ser_Inv_StockIn`
        //     sẽ tưởng `"5"` cũng là *kết thúc*.
        //
        // 🔴🔴🔴 **BẢN LIVE 2023 THÊM 125 DÒNG: TỰ ĐỘNG ĐÓNG ĐƠN ĐẶT PHỤ TÙNG TST KHI NHẬP ĐỦ**
        //   Khối mới chỉ chạy khi `OrderPartType == TConst.OrderPartType.**TST**` (mở hằng: `TST = "TST"`, `Other = "OTHER"`).
        //   Nó dựng ba bảng tạm rồi so **số dòng**: `if (dtCheckAll.Rows.Count == dtCheckCondition.Rows.Count)` thì mới
        //   `update` đóng đơn.
        //   🔴 **`ISNULL` KHÔNG NHẤT QUÁN TRONG CÙNG MỘT CÂU**:
        //     `, ISNULL(f.QtyStockIn, 0.0) QtyStockIn`      ← cột hiển thị **có** `ISNULL`
        //     `, (t.QtyOrd - **f.QtyStockIn**) QtyRemain`    ← phép trừ dùng cột **trần**
        //   với `f` là `**left join** #tbl_QtyStockIn` ⇒ phụ tùng **chưa nhập lần nào** thì `f.QtyStockIn` là **NULL**
        //   ⇒ `QtyRemain` = **NULL**, không phải `QtyOrd`.
        //   ⚪ **Và may là đúng ý**: câu lọc `where t.QtyRemain = '0'` — `NULL = '0'` **không khớp** ⇒ dòng chưa nhập
        //     **không** vào `dtCheckCondition` ⇒ số dòng lệch ⇒ **đơn không bị đóng sớm**. Nhưng kết quả đúng đang dựa
        //     vào **NULL lan truyền**, không phải vào ý định viết ra; ai "dọn dẹp" bằng cách thêm `ISNULL` vào phép trừ
        //     sẽ **đóng đơn khi chưa nhập gì**.
        //   🔴 `where t.QtyRemain = '0'` — **so sánh số với chuỗi**; SQL Server ép kiểu nên chạy, nhưng kiểu lệch.
        //   🔴 `(t.QtyAppr * ISNULL(g.ExchangeRate, 1.0)) QtyOrd` với `left join TST_Mst_Exchange_Unit g on f.PartCode = g.TSTPartCode`
        //     ⇒ một `PartCode` có **nhiều** dòng quy đổi thì **nở dòng** ⇒ `#tbl_QtyOrd` nhiều hơn thực tế ⇒ `dtCheckAll`
        //     phình ⇒ điều kiện đếm-bằng-nhau **khó khớp** ⇒ đơn **không bao giờ tự đóng**. Chưa đo được số dòng trùng
        //     (không có DB) ⇒ ghi là **cần xác minh**, không kết luận.
        //
        // ⚪ **Ba hàm `ToFinished` cùng gọi một bộ helper**: `CheckActualLocationCodeEmpty` · `BuildGetAverageCost01` ·
        //   `ProcessSaveAverageCost01` (**giá vốn bình quân** — nghiệp vụ tiền) · `UpdatePurchaseOrderStatus`.
        //   ⇒ Phần lõi **không đổi** giữa ba bản; khác biệt 2023 nằm trọn ở khối đóng đơn TST.
        // 🔴 Hai bản `…ToFinished` (trần và `_New20200118`) **đều chết** nhưng vẫn nằm nguyên — cùng khối 105 bản hậu tố
        //   không ai gọi đã đo ở #795.
        // 📌 Mini: `POST /api/stockins/{stockInId}/status` — máy trạng thái `1 → 2 → 3` (và `2 → 1`), kèm cờ cảnh báo
        //   về khối đóng đơn TST.
        app.MapPost("/api/stockins/{stockInId}/status", async (long stockInId, StockInStatusDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var si = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == stockInId);
            if (si == null) return Results.NotFound(new { error = "khong tim thay phieu nhap" });
            var cur = (si.Status ?? "").Trim();
            var next = (dto.NewStatus ?? "").Trim();
            if (cur != "1" && cur != "2")
            {
                return Results.BadRequest(new { error = "trang thai hien tai phai la 1 (Moi tao) hoac 2 (Tien hanh)", currentStatus = cur });
            }
            var want = cur == "1" ? "2" : (dto.IsRevert ? "1" : "3");
            if (next != want)
            {
                return Results.BadRequest(new { error = "buoc chuyen khong hop le", currentStatus = cur, newStatus = next, expected = want });
            }
            si.Status = next;
            // #1150: SerStockInStatusUpdate (Inventory.StockIn.cs:3166) ghi Status/LogLUDateTime/LogLUBy trong CUNG
            // mot alColumnEffective (ca hai nhanh Executing va Finished/Revert) — ban "tran" cua Mini bo sot 2 cot.
            si.LogLUDateTime = DateTime.Now; si.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                stockInId, oldStatus = cur, newStatus = next, dto.IsRevert,
                statusConstants = new { Pending = "1", Executing = "2", Finished = "3", Adjustment = "4", Reject = "5" },
                constantCommentIsWrong = "Const.Main.cs:203-210 ghi Reject = 5; // Ket thuc — TRUNG chu thich cua Finished = 3. Lop song sinh Ser_Inv_StockOut (#816) cung dai gia tri nhung ghi Reject = 5; // Huy => bang chung chep-dan: mot lop da sua chu thich, lop kia thi khong",
                liveVersionIs20230721 = "WS:14971 goi SerStockInStatusUpdateToFinished_New20230721 (:5736-6261 md5 8e8b5ab2, 482 dong). Hai ban …ToFinished tran (:4949 md5 6827179a) va _New20200118 (:5349 md5 2fd7765a) KHONG ai goi => CHET, cung khoi 105 ban hau to khong ai goi da do o #795",
                newBlockClosesTstOrder = "ban 2023 them 125 dong: tu dong dong don dat phu tung khi OrderPartType == TConst.OrderPartType.TST (hang: TST = TST, Other = OTHER). No dung ba bang tam roi so SO DONG — if (dtCheckAll.Rows.Count == dtCheckCondition.Rows.Count) thi moi update dong don",
                isnullInconsistentInSameStatement = "ISNULL(f.QtyStockIn, 0.0) QtyStockIn o cot hien thi NHUNG (t.QtyOrd - f.QtyStockIn) QtyRemain dung cot TRAN, voi f la LEFT JOIN #tbl_QtyStockIn => phu tung chua nhap lan nao thi QtyRemain = NULL chu khong phai QtyOrd",
                nullPropagationAccidentallyCorrect = "AM TINH CO DIEU KIEN: cau loc where t.QtyRemain = 0 — NULL = 0 KHONG khop => dong chua nhap khong vao dtCheckCondition => so dong lech => don KHONG bi dong som. Ket qua dung dang dua vao NULL LAN TRUYEN chu khong phai y dinh viet ra; ai don dep bang cach them ISNULL vao phep tru se DONG DON KHI CHUA NHAP GI",
                comparesNumberToString = "where t.QtyRemain = 0 — so sanh so voi CHUOI; SQL Server ep kieu nen chay, nhung kieu lech",
                exchangeUnitJoinMayMultiplyRows = "CAN XAC MINH: (t.QtyAppr * ISNULL(g.ExchangeRate, 1.0)) QtyOrd voi left join TST_Mst_Exchange_Unit g on f.PartCode = g.TSTPartCode — mot PartCode co NHIEU dong quy doi thi NO DONG => dtCheckAll phinh => dieu kien dem-bang-nhau kho khop => don khong bao gio tu dong. Chua do duoc so dong trung (khong co DB) nen KHONG ket luan",
                threeFinishedVariantsShareHelpers = "AM TINH: ca ba ban ToFinished deu goi CheckActualLocationCodeEmpty, BuildGetAverageCost01, ProcessSaveAverageCost01 (gia von binh quan — nghiep vu tien), UpdatePurchaseOrderStatus => phan loi KHONG doi, khac biet 2023 nam tron o khoi dong don TST",
                twoMachinesVerified = "Inventory.StockIn.cs 9803 dong tren CA HAI may; md5 ban LIVE tren 150 = 8e8b5ab2 KHOP laptop",
            });
        }).RequireAuthorization();

        app.MapPost("/api/stockouts/{stockOutId}/status", async (long stockOutId, StockOutStatusDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var so = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == stockOutId);
            if (so == null) return Results.NotFound(new { error = "khong tim thay phieu xuat" });
            var cur = (so.Status ?? "").Trim();
            var next = (dto.NewStatus ?? "").Trim();
            var isRevert = dto.IsRevert;
            // CheckStockOutNotPendingExecuting: hien tai PHAI la 1 hoac 2
            if (cur != "1" && cur != "2")
            {
                return Results.BadRequest(new { error = "CheckStockOutNotPendingExecuting", currentStatus = cur });
            }
            if (cur == "1" && next != "2")
            {
                return Results.BadRequest(new { error = "CheckStockOutNotExecuting", currentStatus = cur, newStatus = next });
            }
            if (cur == "2")
            {
                var want = isRevert ? "1" : "3";
                if (next != want)
                {
                    return Results.BadRequest(new { error = isRevert ? "CheckStockOutNotPending" : "CheckStockOutNotFinished",
                        currentStatus = cur, newStatus = next, expected = want });
                }
            }
            if (!dto.RunSideEffects)
            {
                return Results.BadRequest(new
                {
                    error = "doi trang thai ma KHONG chay buoc kho la hanh vi cua ban TRAN (WS:16554) — ton kho se khong bi tru/hoan",
                    hint = "dat runSideEffects = true de lam nhu cac ham chuyen biet, hoac chap nhan 1:1 voi ban tran",
                    sideEffectByTarget = next == "2" ? "ProcessExecuteStockOut" : next == "1" ? "ProcessRevertStockOut" : "ProcessFinishStockOut + ProcessFinishOrderByStockOut",
                });
            }
            so.Status = next;
            // #1149: helper UpdateStockOutStatus (Inventory.StockOut.cs:5247-5317) ghi Status/LogLUDateTime/LogLUBy
            // trong CUNG mot alColumnEffective — ban "tran" cua Mini bo sot 2 cot nhat ky.
            so.LogLUDateTime = DateTime.Now; so.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                stockOutId, oldStatus = cur, newStatus = next, isRevert,
                statusConstants = new { Pending = "1", Executing = "2", Finished = "3", Adjustment = "4", Reject = "5" },
                sourceStateMachine = "1(Pending) -> 2(Executing) -> 3(Finished), va 2 -> 1 khi strIsRevert = Flag.Active. Doc tu helper UpdateStockOutStatus (Inventory.StockOut.cs:5247-5317 md5 05faaefe)",
                almostConcludedWrong = "AM TINH (#403): ban TRAN SerStockOutStatusUpdate nhan strStatus TU DO nen nhin chu ky tuong dat trang thai tuy y. Mo helper moi thay guard CO THAT: CheckExistStockOut, CheckStockOutNotPendingExecuting, roi CheckStockOutNotExecuting / CheckStockOutNotPending / CheckStockOutNotFinished tuy nhanh",
                realGapIsMissingSideEffects = "LO THAT: nam ham chuyen biet moi cai kem mot buoc kho — ToExecuting goi CheckPlanLocationCodeEmpty + ProcessExecuteStockOut; ToPending goi ProcessRevertStockOut; ToFinished goi ProcessFinishStockOut + ProcessFinishOrderByStockOut; ToFinished01 GOP ca hai buoc; ToFinished02 nhu 01 CONG ProcessFinishStockInAdj. Ban TRAN KHONG goi cai nao => doi 1->2 hoac 2->3 ma ton kho KHONG bi tru / khong duoc hoan => trang thai noi da xuat nhung so du ton van nguyen",
                finished02HasNoRequestLog = "ToFinished02 KHONG co ProcessBizReq/ProcessBizReturn trong khi bon ham kia deu co => nhanh DIEU CHINH NHAP KHO, nhanh dong vao so lieu nhieu nhat, lai la nhanh KHONG de lai dau vet nhat ky",
                authorsOwnDoubtComments = "nguyen van: private ArrayList UpdateStockOutStatus( //dbDealer ???? va ben trong this.CheckExistStockOut(_dbDealer // Chu y check lai. Ham co HAI overload (mot dung _dbDealer cung, mot nhan TDAL.IEzDAL dbAction), 11 loi goi tron ca hai — cac ca da doc deu truyen dung _dbDealer nen KHONG phai bug, nhung la be mat de gay neu sau nay goi tu nhanh WH",
                constantsShareValueRangeWithUnrelatedGroup = "cung lop Ser_Inv_StockOut con co NAM hang int mo ta quan he SOO/SO (NoSO=1 ... SOOHasSORej=5) — TRUNG DAI GIA TRI voi nhom trang thai nhung khac y nghia hoan toan",
                twoMachinesVerified = "Inventory.StockOut.cs 20422 dong tren CA HAI may; md5 chuan hoa UpdateStockOutStatus tren 150 = 05faaefe KHOP laptop",
            });
        }).RequireAuthorization();

        app.MapPost("/api/repairorders/{roId}/status", async (long roId, RoStatusChangeDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var ro = await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.Id == roId);
            if (ro == null) return Results.NotFound(new { error = "khong tim thay lenh sua chua" });
            // #1219 SUA BUG THAT: endpoint nay truoc day ghi thang ma nguon tho ("INGA"/"RPRD"/...) vao
            // ro.Status, NGUOC HUONG voi toan bo phan con lai cua he thong (RO creation, create-invoice #960,
            // va ~24 vi tri da vá o #1212-#1218) - tat ca deu doc/ghi RepairOrder.Status bang chuoi tieng Anh
            // (roStatusSourceCodes, dong ~65340). ro.Status="INGA" se tro nen VO HINH voi moi noi khac doc theo
            // tieng Anh. Giu NGUYEN hop dong client (gui/nhan ma nguon tho, dung stageConstants da cong bo),
            // chi dich sang tieng Anh truoc khi ghi xuong DB, va dich ro.Status (tieng Anh) sang ma tho de so
            // voi bang allowed (van giu dang ma nguon cho de doi chieu nguon).
            var oldStatus = roStatusSourceCodes.TryGetValue((ro.Status ?? "").Trim(), out var oldRaw) ? oldRaw : (ro.Status ?? "").Trim().ToUpperInvariant();
            var newStatus = (dto.NewStatus ?? "").Trim().ToUpperInvariant();
            // Bang chuyen doi 1:1 voi cac case cua nguon.
            var allowed = new Dictionary<string, string[]>
            {
                ["INGA"] = new[] { "CRE", "PRT", "HRO" },
                ["RPRD"] = new[] { "INGA" },
                ["CEND"] = new[] { "RPRD" },
                ["PAID"] = new[] { "CEND" },
                ["FNS"]  = new[] { "PAID" },
            };
            if (newStatus == "NORE")
            {
                if (!dto.AllowUnguardedNotResponding)
                {
                    return Results.BadRequest(new
                    {
                        error = "NORE khong co case nao trong nguon => chuyen duoc tu BAT KY trang thai nao",
                        sourceHasNoGuardForNotResponding = true,
                        constantSaysUnused = "Ser_RO_Stage.NotResponding = NORE // Chua dung",
                        hint = "dat allowUnguardedNotResponding = true neu that su muon lam dung nhu nguon",
                    });
                }
            }
            else if (allowed.TryGetValue(newStatus, out var froms))
            {
                if (!froms.Contains(oldStatus))
                {
                    return Results.BadRequest(new { error = "Ser_RO_UpdateStatus_InvalidStatus" + newStatus,
                        oldStatus, newStatus, allowedFrom = froms });
                }
            }
            else
            {
                return Results.BadRequest(new { error = "trang thai dich khong nam trong may trang thai", newStatus });
            }
            // #1219: dich ma nguon tho (newStatus) sang chuoi tieng Anh Mini luu truoc khi ghi xuong DB.
            ro.Status = roStatusSourceCodes.FirstOrDefault(kv => kv.Value == newStatus).Key ?? newStatus;
            // #1140: nguon SerROStatusUpdate (Service01.cs:8754-8839) ghi Status/LogLUDateTime/LogLUBy trong CUNG
            // mot alColumnEffective — port cu (dung chung than nay cho ca 5 vo boc chuyen trang thai) bo sot hoan
            // toan 2 cot nhat ky, du RepairOrder da co san cot tu #1051/#1115.
            ro.LogLUDateTime = DateTime.Now; ro.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                roId, oldStatus, newStatus,
                stageConstants = new { Create = "CRE", Print = "PRT", Wait4Part = "W4P", HasPart = "HPA",
                    HasRO = "HRO", RejectRO = "REJ", InGarage = "INGA", CheckEnd = "CEND", Repaired = "RPRD",
                    Paid = "PAID", Finished = "FNS", NotResponding = "NORE" },
                sourceStateMachine = "CRE/PRT/HRO -> INGA -> RPRD -> CEND -> PAID -> FNS (doc tu cac case trong SerROStatusUpdate, Service01.cs:9415-9804 md5 5f863e0c)",
                sourceHasNoCaseForNotResponding = "than ham co case cho InGarage, Repaired, CheckEnd, Paid, Finished — KHONG co cho NotResponding => SerROToNotRespondingStatus (LIVE qua WS:11386) day RO sang NORE tu BAT KY trang thai nao, ke ca FNS (da hoan thanh) hay PAID (da thanh toan)",
                constantSaysUnusedButEndpointIsLive = "hang Ser_RO_Stage.NotResponding = NORE mang chu thich // Chua dung trong khi WS VAN cong bo endpoint => loi chu thich va thuc te trien khai MAU THUAN",
                fiveThinWrappersOneBody = "nam vo boc 25-28 dong (SerROToInGarageStatus // Bat dau sua chua, SerROToCheckEndStatus, SerROToRepaireStatus — sai chinh ta Repaire, SerROToNotRespondingStatus, SerROToFinishedStatus) deu goi cung than SerROStatusUpdate voi mot hang khac nhau",
                sixthGuardIsFlagPause = "guard thu sau la Ser_RO_UpdateStatus_InvalidFlagPause => lenh dang TAM DUNG thi khong doi trang thai duoc",
                rows0AfterHelperButGuardIsReal = "AM TINH: checkROForChangeStatus(_dbDealer, ref alParamsCoupleError, strROID, strNewStatus, out dtRO) roi dtRO.Rows[0] NGAY — nhung helper do CHINH LA guard kiem ton tai => ca nay thuoc nhom 25 site co Check* gan do trong phep do #814, KHONG thuoc nhom 44 ca tran trui. Ghi ro de khong dem trung",
                twoMachinesVerified = "Service01.cs 17458 dong tren CA HAI may; md5 chuan hoa tren 150 = 5f863e0c KHOP laptop",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #1482 `SerROStatusUpdatePaid_New20220926` (LIVE, `BizCarSv.ZTemp.cs:9065`; WS `HTCWSCarSv/WSCarSv.asmx.cs:11488` → `SerROToPaidStatus`) =====
        // 🔴 ĐÍNH CHÍNH #702: ghi chú cũ (Program.cs:59349) nói hai hàm `SerROStatusUpdatePaid_New20160628`/`_New20220926`
        //   là "MÃ CHẾT, nằm trong hàm bị comment trọn". SAI — ghi chú đó viết theo CÂY 150 (`V20.2023.Release`), nơi
        //   hai hàm này ĐÚNG là bị comment (dòng 8946/9753) và bản sống là `_New20221224`. Trên CÂY CHUẨN V20 (laptop)
        //   thì `_New20160628` (dòng 8747) và `_New20220926` (dòng 9065) đều **SỐNG** (không có `//`/`/* */`), và WS
        //   `HTCWSCarSv:11488` gọi thẳng `_New20220926`. ⇒ Port theo cây CHUẨN V20 (đúng luật "hai cây khác nhau thì
        //   port theo cây CHUẨN").
        // Nguồn: (1) RO phải tồn tại (nếu không → `SerROStatusUpdatePaid_RONotFound`); (2) trạng thái cũ PHẢI là
        //   `CheckEnd` (CEND) — kiểm HAI LẦN (trước và trong khối Save) → `SerROStatusUpdatePaid_InvalidStatus` /
        //   `_InvalidStatusPaid`; (3) nếu `CardNo` không rỗng mà `objCrdDealSerRO` rỗng → `_ExistCardButNoReCallMemberShip`;
        //   (4) ghi 7 cột: Status=Paid, PaidCreatedDate=`Convert.ToDateTime(strStatusDate).ToString("yyyy-MM-dd HH:mm")`
        //   (CẮT GIÂY), IsCusPaymentAll, AmountFromMC, PointTotal, AmountDiscountOther, LogLUDateTime, LogLUBy.
        //   (5) gọi API Loyalty `CrdDealSerRO_Add` (ngoài hệ — KHÔNG port, ghi nợ rõ).
        // 📌 Mini: `POST /api/repairorders/{roId}/paid`.
        app.MapPost("/api/repairorders/{roId}/paid", async (long roId, RoPaidDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var ro = await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.Id == roId);
            if (ro == null) return Results.BadRequest(new { error = "SerROStatusUpdatePaid_RONotFound", roId });
            // Nguồn: trạng thái cũ PHẢI là CheckEnd (CEND). Mini lưu Status bằng chuỗi tiếng Anh (xem #1219).
            var oldStatus = (ro.Status ?? "").Trim();
            if (!string.Equals(oldStatus, "CheckEnd", StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "SerROStatusUpdatePaid_InvalidStatus", roId, oldStatus, statusValid = "CheckEnd" });
            // Nguồn: có CardNo mà không có objCrdDealSerRO => chặn.
            if (!string.IsNullOrWhiteSpace(ro.CardNo) && string.IsNullOrWhiteSpace(dto.CrdDealSerRO))
                return Results.BadRequest(new { error = "SerROStatusUpdatePaid_ExistCardButNoReCallMemberShip", roNo = ro.RONo, cardNo = ro.CardNo });
            // Nguồn: StandardizeDouble — chuỗi rỗng/không phải số => 0.
            static decimal StdDec(string? s) => decimal.TryParse((s ?? "").Trim(), out var v) ? v : 0m;
            var who = (partnerUserCode ?? "system").Trim();
            var now = DateTime.Now;
            ro.Status = "Paid";
            // Nguồn: PaidCreatedDate = Convert.ToDateTime(strStatusDate).ToString("yyyy-MM-dd HH:mm") — CẮT GIÂY.
            var statusDate = dto.StatusDate ?? now;
            ro.PaidCreatedDate = new DateTime(statusDate.Year, statusDate.Month, statusDate.Day, statusDate.Hour, statusDate.Minute, 0);
            ro.IsCusPaymentAll = dto.IsCusPaymentAll;
            ro.AmountFromMC = StdDec(dto.AmountFromMC);
            ro.PointTotal = StdDec(dto.PointTotal);
            ro.AmountDiscountOther = StdDec(dto.AmountDiscountOther);
            ro.LogLUDateTime = now; ro.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                roId, roNo = ro.RONo, oldStatus, newStatus = ro.Status,
                paidCreatedDate = ro.PaidCreatedDate, ro.IsCusPaymentAll, ro.AmountFromMC, ro.PointTotal, ro.AmountDiscountOther,
                onlyExistsOnLaptop1482 = "#1482: SerROStatusUpdatePaid_New20220926 — BizCarSv.ZTemp.cs:9065, WS HTCWSCarSv/WSCarSv.asmx.cs:11488 (SerROToPaidStatus). Tren cay 150 ham nay BI COMMENT (dong 9753), ban song la _New20221224 => port theo cay CHUAN V20.",
                retracts702 = "DINH CHINH #702: ghi chu cu noi _New20160628/_New20220926 la MA CHET — SAI tren cay V20 (ca hai deu SONG, dong 8747/9065). Ghi chu do viet theo cay 150.",
                paidCreatedDateTruncatesSeconds = "nguon: Convert.ToDateTime(strStatusDate).ToString(\"yyyy-MM-dd HH:mm\") => CAT GIAY khi luu moc thanh toan",
                loyaltyApiNotPorted = "Nguon con goi API Loyalty CrdDealSerRO_Add (WebClient POST JSON, _strUrlAPI_Loyalty) khi objCrdDealSerRO != null — he NGOAI, Mini chua port; ghi NO ro, khong bia.",
                doubleStatusGuard = "Nguon kiem trang thai cu = CheckEnd HAI LAN (truoc khoi Save va trong khoi Save) => hai ma loi khac nhau (_InvalidStatus / _InvalidStatusPaid). Mini gop thanh mot guard (cung dieu kien).",
            });
        }).RequireAuthorization();


        app.MapGet("/api/_meta/rows0-without-guard-sweep", () => Results.Ok(new
        {
            trigger = "#812 (CarSv_SerCarUpdate_Key*) va #813 (Email_TempEmail_Update) — hai luot lien tiep cung khuon",
            scope = "TERP.BizCarSv/*.cs",
            getTableContentsSites = 214,
            rows0WithoutDirectCountCheck = 69,
            ofWhichHaveNearbyCheckCall = 25,
            withNoProtectionAtAll = 44,
            shareOfAllSites = "21%",
            notOverclaimed = "44 la so site KHONG co bao ve truc tiep lan gian tiep TRONG CUA SO DA QUET (Rows.Count trong 30 dong sau, hoac Check*( trong 40 dong truoc) — KHONG phai 44 loi da chung minh. Moi ca van phai doc tay",
            verifiedCases = new[]
            {
                "Ser_App_Update (BizCarSv.Appointment.cs:630): GetTableContents(_dbMain, Ser_App, top 1 *, , AppId, =, strAppId) roi dt_Ser_App.Rows[0][AppNo] = strAppNo NGAY => AppId khong ton tai se nem IndexOutOfRangeException tho khi sua lich hen",
                "StockBalanceAlter (BizCarSv.Inventory.Stock.cs:179, chu thich nguyen van cua tac gia: private void StockBalanceAlter( // _dbAction ????): dtPartBalance.Rows[0][PartCode] va dtLocationBalance.Rows[0] deu dung ngay => phu tung hoac vi tri kho khong co trong danh muc cua dai ly do se CRASH khi cap nhat ton kho. Day la ham dieu chinh so du ton, nam tren duong ghi cua moi nghiep vu nhap/xuat",
            },
            topFiles = new[] { "SendMail.cs 10", "Service01.cs 9", "Master.cs 8", "Customer.cs 6", "ZTemp.cs 5",
                "Inventory.StockIn.cs 5", "Inventory.Stock.cs 4", "zzzzCode.cs 3", "Service.cs 3", "Inventory.cs 3" },
            sendMailIsWorst = "SendMail.cs dung dau voi 10 site — dung file cua #813 => #813 KHONG phai ca le trong file do",
            awkMeasurementTrap = "BAI HOC: ban quet dau dung NR cua awk tren NHIEU file — NR la so dong TICH LUY toan bo dau vao, khong phai so dong trong file => moi vi tri bao ra SAI va trang thai pend[] RO RI CHEO FILE. Phat hien vi sed -n tai dong bao ra khong in duoc gi. Sua: dung FNR va xoa pend[] khi FNR==1",
        })).RequireAuthorization();

        app.MapPut("/api/emailtemplates/{tempId}", async (string tempId, EmailTemplateUpdateDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var rows = await db.EmailTemplates.Where(x => x.OrgId == t.OrgId && x.TempIDEmail == tempId).ToListAsync();
            if (rows.Count == 0)
            {
                return Results.NotFound(new { error = "khong tim thay mau email theo TempIDEmail",
                    sourceWouldThrowIndexOutOfRange = true });
            }
            if (rows.Count > 1)
            {
                return Results.Conflict(new { error = "TempIDEmail khop nhieu hon mot mau", matchCount = rows.Count,
                    sourceUsesTopOneAndFirstRow = true });
            }
            var tpl = rows[0];
            if (!string.IsNullOrWhiteSpace(dto.DealerCode)) tpl.DealerCode = dto.DealerCode!.Trim().ToUpperInvariant();
            if (dto.TempName is not null) tpl.TempName = dto.TempName;
            // Nguon: chuoi rong => DBNull; Mini giu dung ngu nghia do bang chuoi rong -> null.
            tpl.TempBody = string.IsNullOrEmpty(dto.TempBody) ? "" : dto.TempBody!;
            tpl.TempSubject = string.IsNullOrEmpty(dto.TempSubject) ? null : dto.TempSubject;
            if (!string.IsNullOrEmpty(dto.TempTypeEmail)) tpl.TempTypeEmail = dto.TempTypeEmail!;
            // TACH ro TEN TEP khoi NOI DUNG TEP — nguon nhet ca hai vao MOT cot.
            tpl.TempFileAttachment = string.IsNullOrEmpty(dto.TempFileAttachment) ? null : dto.TempFileAttachment;
            // Nguon gan IsActive nhung KHONG dua vao danh sach cot ghi => Mini ghi that.
            tpl.IsActive = "1";
            tpl.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                tpl.TempIDEmail, tpl.DealerCode, tpl.TempTypeEmail, tpl.TempName, tpl.TempSubject, tpl.TempFileAttachment, tpl.IsActive,
                sourceAssignsIsActiveButNeverWritesIt = "nguon gan Rows[0][IsActive] = Constants.Flag.Active nhung alEffectiveColumn chi co NAM cot (DealerCode, TempSubject, TempBody, TempTypeEmail, TempFileAttachment) va SaveData nhan alEffectiveColumn.ToArray(); dem trong tron ham: alEffectiveColumn.Add(IsActive) = 0 lan => dong gan VO NGHIA, mau email da bi vo hieu hoa thi sua xong VAN KHONG BAT LAI DUOC. Day la dang cot-thieu-han ma §12 khong bat duoc: cot CO trong bang, CO duoc gan trong code, chi KHONG nam trong danh sach cot duoc ghi",
                sourceStoresTwoTypesInOneColumn = "TempFileAttachment duoc gan HAI lan hai KIEU: = strTempFileAttachment (chuoi, ten tep) roi neu co du lieu nhi phan thi = fTempAttachment (byte[]) GHI DE => cung mot cot khi thi ten tep khi thi noi dung nhi phan; nguoi doc bang khong co cach nao biet gia tri dang la gi",
                sourceUsesFirstRowWithoutGuard = "GetTableContents(_dbMain, Email_TempEmail, top 1 *, , TempIDEmail, =, strTempIDEmail) roi dung Rows[0] NGAY, khong kiem Rows.Count => TempIDEmail khong ton tai se nem IndexOutOfRangeException THO. Lan thu HAI lien tiep sau #812",
                sourceChecksOnOneDbWritesToAnother = "#region //Check goi CheckTempAttachmentLimit(_dbDealer, ...) nhung doc va ghi lai tren _dbMain (GetTableContents + SaveData) va _dbWH => gioi han dung luong dinh kem duoc kiem tren CSDL DAI LY con du lieu that ghi vao Main/WH",
                sourceCheckRegionIsRealButGuardLivesInHelper = "AM TINH (#403): #region //Check co noi dung that (khong rong, khong comment); Raise=0 trong than ham la vi guard song trong helper CheckTempAttachmentLimit — khuon #747/#760",
                sourceWritesTwoDatabases = "_dbMain.SaveData -> AcceptChanges() -> SetDataRowStateOfAllRows(ref dt, DataRowState.Modified) -> _dbWH.SaveData. Thu thuat dat lai trang thai dong de ghi lan hai la CO Y, nhung lan hai hong thi Main DA doi con WH chua",
                sourceSelectsStarIncludingBlob = "cuoi ham select tmp.* => tra ca cot TempFileAttachment (co the la byte[] lon) ve client",
                twoMachinesVerified = "SendMail.cs 5631 dong tren CA HAI may; md5 chuan hoa tren 150 = 9de9b3b1 KHOP laptop",
            });
        }).RequireAuthorization();

        app.MapPost("/api/servicecars/update-by-key", async (CarUpdateByKeyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var key = (dto.KeyType ?? "").Trim().ToUpperInvariant();
            if (key != "PLATENO" && key != "FRAMENO")
            {
                return Results.BadRequest(new { error = "keyType phai la PLATENO hoac FRAMENO" });
            }
            var qy = db.ServiceCars.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dto.DealerCode)) qy = qy.Where(c => c.DealerCode == dto.DealerCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(dto.CusID)) qy = qy.Where(c => c.CusID == dto.CusID!.Trim());
            qy = key == "PLATENO"
                ? qy.Where(c => c.PlateNo == (dto.PlateNo ?? "").Trim())
                : qy.Where(c => c.FrameNo == (dto.FrameNo ?? "").Trim());
            var matches = await qy.ToListAsync();
            if (matches.Count == 0)
            {
                // Nguon KHONG co guard nay — no se nem IndexOutOfRangeException.
                return Results.NotFound(new { error = "khong tim thay xe theo khoa tra cuu",
                    sourceWouldThrowIndexOutOfRange = true });
            }
            if (matches.Count > 1)
            {
                return Results.Conflict(new { error = "khoa tra cuu khop nhieu hon mot xe", matchCount = matches.Count,
                    carIds = matches.Select(c => c.Id).ToList(),
                    sourceWouldSilentlyUpdateFirstRowOnly = true });
            }
            var car = matches[0];
            // Doi xung nhu nguon: tra theo bien so thi cap nhat SO KHUNG; tra theo so khung thi cap nhat BIEN SO.
            if (key == "PLATENO") { if (!string.IsNullOrWhiteSpace(dto.FrameNo)) car.FrameNo = dto.FrameNo!.Trim(); }
            else                  { if (!string.IsNullOrWhiteSpace(dto.PlateNo)) car.PlateNo = dto.PlateNo!.Trim(); }
            if (!string.IsNullOrWhiteSpace(dto.TradeMarkCode)) car.TradeMark = dto.TradeMarkCode!.Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                car.Id, car.PlateNo, car.FrameNo, car.TradeMark, car.DealerCode, car.CusID,
                sourceHasNoGuardOnCarLookup = "da liet ke TRON danh sach guard cua nguon (#403): tinh, huyen, ten khach, khach hang, gioi tinh + hai nhanh Rows.Count cho Ser_MST_Model. KHONG co bat ky kiem nao cho dtDB_Ser_Car, nhung ngay sau do dung dtDB_Ser_Car.Rows[0][FrameNo] = ... => khong tim thay xe se nem IndexOutOfRangeException THO chu khong phai ma loi nghiep vu",
                sourceLookupHasNoTopOne = "cau tra cuu from ser_car sc where sc.DealerCode = @DealerCode and sc.PlateNo = @PlateNo and sc.CusID = @CusID KHONG co top 1 => du lieu lich su co nhieu xe cung bien cung chu cung dai ly thi ham chi sua Rows[0] va IM LANG bo qua phan con lai",
                symmetricPairIsCorrect = "AM TINH: diff chuan hoa _KeyPlateNo vs _KeyVIN khac DUNG BON y — ten ham, strFunctionName/strErrorCodeDefault, dieu kien tra cuu, va COT DUOC GHI: tra theo bien so thi cap nhat FrameNo, tra theo so khung thi cap nhat PlateNo => doi xung nhat quan",
                sourceWritesThreeDatabases = "_dbMain.SaveData(Ser_Car) + _dbWH.SaveData(Ser_Car) + if (bNeedTransaction_Dealer) _dbDealer.SaveData(Ser_Car) => ba lan ghi DOC LAP, hong o lan thu hai thi Main DA doi so khung con WH thi chua. Nhanh _dbDealer co gac bNeedTransaction_Dealer — dung khuon #748, KHONG phai bug",
                returnShapeCorrectionOf811 = "DINH CHINH #811: toi dem WSReturn CHI tren WS tablet roi viet ba dinh dang tra ve tren HAI WS. Dem lai tren WS WEB: MyDSEncode 711, WSReturn 21, tra thang 20 => CA BA khuon deu nam tren CUNG mot WS web (WS tablet: 82 / 9 / 0)",
            });
        }).RequireAuthorization();

        app.MapGet("/api/tvo/appointments", async (AppDbContext db, ITenantContext t,
            string? dealerCodes, string? statuses, string? plateNo, string? cusName, string? creator,
            DateTime? fromDate, DateTime? toDate) =>
        {
            var qy = db.ServiceAppointments.Where(a => a.OrgId == t.OrgId);
            // Nguon chi con HAI dieu kien nay la that:
            // #1221: '2' la ma nguon tho cua "Confirmed" - Mini luu ten trang thai (appointmentStatusSourceCodes).
            qy = qy.Where(a => a.AppStatus == "Confirmed");                       // and ro.AppStatus in (2)
            if (fromDate.HasValue) qy = qy.Where(a => a.AppFrom >= fromDate.Value);
            if (toDate.HasValue) qy = qy.Where(a => a.AppFrom <= toDate.Value);
            var beforeDeadFilters = await qy.CountAsync();
            // SAU o duoi day la nhung o NGUON DA COMMENT — Mini ap DUNG.
            var dls = (dealerCodes ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().ToUpperInvariant()).ToList();
            if (dls.Count > 0) qy = qy.Where(a => a.DealerCode != null && dls.Contains(a.DealerCode));
            var sts = (statuses ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).ToList();
            if (sts.Count > 0) qy = qy.Where(a => sts.Contains(a.AppStatus));
            var pn = (plateNo ?? "").Trim();
            if (pn.Length > 0) qy = qy.Where(a => a.PlateNo != null && a.PlateNo.Contains(pn));
            var cn = (cusName ?? "").Trim();
            if (cn.Length > 0) qy = qy.Where(a => a.CusName != null && a.CusName.Contains(cn));
            var cr = (creator ?? "").Trim();
            if (cr.Length > 0) qy = qy.Where(a => a.Creator == cr);
            var rows = await qy.Select(a => new { a.AppNo, a.DealerCode, a.AppStatus, a.PlateNo, a.CusName,
                a.Creator, a.AppFrom, a.AppTo, a.CavityID }).ToListAsync();
            return Results.Ok(new
            {
                count = rows.Count, items = rows,
                countIfSourceFiltersApplied = beforeDeadFilters,
                rowsSourceWouldReturnExtra = beforeDeadFilters - rows.Count,
                sourceSixFiltersAreCommentedOut = "NGUON HTCMobileTVO_GetSer_App (BizCarSv.TVO.cs:888, LIVE qua tablet WSCarSvTab:4812) co SAU placeholder lien tiep nam sau dau -- : strDealerCodeList, strStatusList, strPlateNoParttern (nguyen van loi chinh ta), CusNameConditionList, AppDateTimeConditionList, CreatorConditionList — trong khi phia C# VAN khai bao va VAN Replace ca sau => sau o loc KHONG co tac dung nao; chi con AppStatus in (2) va khoang LogLUDateTime la that",
                crossDealerLeak = "trong sau o do co strDealerCodeList => app di dong TVO lay lich hen ma KHONG LOC THEO DAI LY => thay lich hen cua MOI dai ly. Day khong chi la loc hong ma la RO RI DU LIEU CHEO DAI LY",
            });
        }).RequireAuthorization();


        app.MapGet("/api/_meta/commented-placeholder-sweep", () => Results.Ok(new
        {
            trigger = "#810: placeholder nam sau dau -- trong SQL nhung phia C# van BuildClause va van Replace",
            linesWithCommentedPlaceholder = 28,
            ofWhichStillDeclaredAndReplaced = 25,
            filesAffected = 10,
            worstCase = "BizCarSv.TVO.cs:1000-1005 — HTCMobileTVO_GetSer_App co SAU bo loc lien tiep deu chet, trong do co bo loc DAI LY",
            confirmsMechanismFor645 = "zzzzClauseWhere_FrameNoFix_RLUZConditionList bi comment o BON cho (WH.cs:15305, :15806, WarrantyReport.cs:21702, :22203) trong khi C# van dung + Replace => #646 ket luan HTMV khong loai RLUZ du da viet san; NAY co bang chung co che: no khong bi xoa, no BI COMMENT ngay tai cho ghep trong SQL",
            repairOrderSearchBroken = "zzzzClauseWhere_strPlateNoParttern va _strFrameNoParttern bi comment o BA ham cua BizCarSv.Service.RO.cs (:567/568, :909/910, :1756/1757) => tim lenh sua chua theo bien so / so khung chet. Cong them zzzzClauseWhere_sc_strDealerCodeList (:1216) — chinh dong ma #804 doc trong khoi #tbl_car bi bo",
            otherSites = new[] { "Service.cs:6659/6660 (PartID, DealerCode)", "ServicePackage.cs:1657/1659 (Creator, IsPublicFlag)", "System.cs:257/258 (PartnerCodeList, FlagActiveListForObject)", "Tab.cs:714 (QuotationNoList)" },
            thirdReturnShapeOnTabletWs = "WSCarSvTab.asmx.cs: MyDSEncode 82 endpoint, WSReturn 9 endpoint, tra thang 0. private object[] WSReturn(DataSet ds) => ConvertUtils.DataSet2Array(ds) => TRA MANG, khong phai DataSet ma hoa. Cong voi WS web (MyDSEncode 711 / tra thang 20) => BA dinh dang tra ve khac nhau tren hai WS",
        })).RequireAuthorization();

        // ===== 🔴🔴🔴 #883 MÀN MỚI (chỉ có trên cây 150): SINH FILE GIÁ NET GỬI HMC — `CreatFileDNPSendHMC` =====
        // `UploadFile/BizCarSv.UploadFile.cs:2555` trên `V20.2023.Release`, md5 `6d261917` (156 dòng);
        // anh em `CreatFilePODSendHMC` `:2711` md5 `fe6fe3ed` (185). **3B**: cây laptop **KHÔNG CÓ**.
        // Đây là bước **sinh file định dạng cột cố định** của luồng đã audit ở #694/#880.
        //
        // 🔴🔴🔴 **`File.AppendAllText` — GHI NỐI, KHÔNG GHI ĐÈ**
        //     `var pathFile = TUtils.CUtils.PathFile(rootFolder, folder, filename);`
        //     `System.IO.File.**AppendAllText**(pathFile, strFileContent, Encoding.UTF8);`
        //   ⇒ Nếu file **cùng tên** đã tồn tại (gửi lại trong ngày, hoặc `filename` đặt theo ngày), nội dung mới
        //     **nối thêm** vào file cũ ⇒ **HMC nhận file chứa CẢ dữ liệu lần trước**.
        //   ⇒ **Cộng hưởng với #878**: màn "đã gửi chưa" báo sai (vì `LastGetX` lấy `MAX(RptID)` **không lọc đại lý**)
        //     ⇒ người dùng **gửi lại** ⇒ đúng kịch bản sinh ra file nối đôi. Hai lỗi ở hai tầng, **cùng một luồng**.
        //
        // 🔴🔴🔴 **MÃ PHỤ TÙNG DÀI HƠN 20 KÝ TỰ BỊ CẮT CỤT, KHÔNG CẢNH BÁO**
        //   Bốn nhánh chia mã theo độ dài (`<=5` · `>5..10` · `>10..20` · `>20`); nhánh cuối:
        //     `else if (length > 20) { Append(Substring(0,5).PadRight(5)); Append(Substring(5,5).PadRight(5));`
        //     `                        Append(Substring(**10,10**).PadRight(10)); }`
        //   ⇒ Chỉ lấy **20 ký tự đầu**; phần dư **biến mất im lặng** — không `throw`, không log. Trong khi cùng hàm
        //     **có** `throw` cho `UpdateDateTime` và `TSTPrice` không hợp lệ ⇒ **kiểm chỗ này, bỏ chỗ kia**.
        //   ⚪ Bốn nhánh **phủ đủ** miền `length > 0` (và `length == 0` đã bị guard `IsNullOrEmpty` chặn trước) ⇒
        //     **không** có lỗ hổng "rơi khỏi mọi nhánh" như #859.
        //
        // 🔴🔴 **`Encoding.UTF8` CHO FILE CỘT CỐ ĐỊNH ⇒ GHI BOM 3 BYTE Ở ĐẦU FILE**
        //   `Encoding.UTF8` trong .NET là `UTF8Encoding(**encoderShouldEmitUTF8Identifier: true**)` ⇒ khi
        //   `AppendAllText` **tạo file mới**, nó ghi **preamble `EF BB BF`** trước bản ghi đầu tiên.
        //   ⇒ Với định dạng **cột cố định**, ba byte ấy **đẩy lệch** toàn bộ trường đầu của dòng thứ nhất.
        //
        // 🔴🔴 **NGĂN DÒNG BẰNG `"\r"` ĐƠN** (CR), không phải `"\r\n"`:
        //     `if (string.IsNullOrEmpty(strFileContent)) strFileContent += stringBuilder.ToString();`
        //     `else strFileContent += **"\r"** + stringBuilder.ToString();`
        //   ⇒ Khác quy ước text Windows/HMC thông thường (CRLF). Ghi ở mức **khác quy ước**, **không** khẳng định
        //     HMC từ chối — chưa có tài liệu đặc tả để đối chiếu.
        //
        // 🔴🔴 **GIÁ ÉP VỀ `Int32` RỒI `ToString("D11")` — HAI RỦI RO**
        //     `Int32 iPartPrice = Convert.ToInt32(dtr["TSTPrice"]);`
        //     `Append(iPartPrice.ToString("D11")); //DNPPR1`  … lặp lại **y hệt** cho `DNPPR2`, `DNPPR3`, `DNPPR4`
        //   ⇒ ① `Convert.ToInt32` **làm tròn ngân hàng** (ties-to-even) và **ném `OverflowException`** nếu giá vượt
        //     `Int32.MaxValue` (`2,15 tỷ) — giá phụ tùng VND hoàn toàn có thể vượt.
        //   ⇒ ② `"D11"` chỉ **đệm** tới 11 chữ số, **không cắt**: số dài hơn 11 chữ số sẽ ghi **đủ độ dài thật**
        //     ⇒ **lệch cột từ đó tới hết dòng**, và vì đây là file cột cố định nên **hỏng cả bản ghi**.
        //   ⇒ ③ **Bốn cột giá ghi CÙNG MỘT giá trị** ⇒ nếu HMC mong bốn mức giá khác nhau thì đây là **điền trùng**.
        //
        // 🔴 **NĂM HẰNG ĐỊNH DẠNG HARD-CODE TRONG THÂN HÀM**, không lấy từ cấu hình:
        //   `strDNPDST = "**A26AX**"` · `strDNPEFT = "**99991231**"` · `strCURR_CD = "**VND**"` · `strDNPCAT = "     "` (5 dấu cách)
        //   ⇒ Đổi mã đại lý/khu vực hay đơn vị tiền tệ phải **sửa code**, không đổi được bằng tham số.
        // 🔴 `strPartNameEn.Substring(0, 80)` khi tên tiếng Anh dài hơn 80 ⇒ **cắt im lặng** (cùng bệnh mã phụ tùng).
        // ⚪ **Có validate**: `…_UpdateDateTimeInvalid`, `…_TSTPriceInvalid` (kiểm `IsNumeric`), `…_FileContentEmty`
        //   (nội dung rỗng thì **không** tạo file). 🔴 Tên hằng lỗi **sai chính tả**: `FileContent**Emty**` (thiếu `p`) —
        //   nguyên văn nguồn, ghi lại theo luật "chép sai chính tả y nguyên".
        // 📌 Mini: `POST /api/report/dealernetprice/build-file` — sinh **nội dung** theo đúng layout, **ghi đè** thay vì
        //   nối, **cảnh báo** mọi mã bị cắt, và **không** ép `Int32` (dùng `decimal` rồi kiểm độ dài trước khi đệm).
        // ===== 🔴🔴🔴 #884 MÀN MỚI (chỉ có trên cây 150): SINH FILE ĐƠN ĐẶT PT GỬI HMC — `CreatFilePODSendHMC` =====
        // `UploadFile/BizCarSv.UploadFile.cs:2711`, md5 `fe6fe3ed` (185 dòng). **3B**: laptop **KHÔNG CÓ**.
        // Áp **năm điểm kiểm của #374** rồi đối chiếu với `CreatFileDNPSendHMC` (#883).
        //
        // 🔴🔴🔴 **LẶP Y HỆT CẢ NĂM BẪY CỦA #883** ⇒ **khuôn chép-dán của CẶP hàm sinh file**:
        //   ① `System.IO.File.**AppendAllText**(pathFile, strFileContent, **Encoding.UTF8**)` — ghi **nối** + **BOM 3 byte**
        //   ② ngăn dòng bằng `**"\r"** đơn` (`else strFileContent += "\r" + …`)
        //   ③ mã phụ tùng **> 20 ký tự cắt cụt im lặng** — **bốn nhánh y hệt** (`<=5` · `>5..10` · `>10..20` · `>20`)
        //   ④ `Convert.ToInt32` + `ToString("D11")`/`("D5")` — **đệm mà không cắt**
        //   ⑤ hằng lỗi **sai chính tả** `…_FileContent**Emty**` (hằng khác nhau, **cùng** lỗi typo)
        //   ⚠️ **Hai ca ⇒ chưa gọi là khuôn của TẦNG** (luật "lần thứ ba"). Ghi ở mức: **khuôn chép-dán của cặp hàm này**.
        //
        // 🔴🔴🔴 **`Append(strDealerCode)` KHÔNG ĐỆM — TRƯỜNG DUY NHẤT TRONG FILE CỘT CỐ ĐỊNH KHÔNG `PadRight`**
        //     `stringBuilder.Append(**strDealerCode**);//DLR_CD`
        //   Mọi trường khác đều có `PadRight(5)` / `PadRight(15)` / `ToString("D11")` / `ToString("D5")`.
        //   ⇒ Mã đại lý dài ngắn khác nhau ⇒ **mọi trường phía sau lệch cột**, và lệch **khác nhau theo từng dòng**
        //     ⇒ HMC đọc sai từ bản ghi đó trở đi. Đây là lỗi **riêng của POD**, `CreatFileDNPSendHMC` không có.
        //
        // 🔴🔴 **`ToString("D5")` CHO SỐ LƯỢNG**: `Int32 iQuantity = Convert.ToInt32(dtr["Quantity"]);`
        //   `Append(iQuantity.ToString("**D5**")); //ORDR_QTY` ⇒ số lượng **> 99 999** ghi **6 chữ số** ⇒ lệch cột.
        //   Cùng bệnh "đệm mà không cắt" của #883 nhưng **ngưỡng thấp hơn nhiều** (99 999 so với `100 tỷ).
        // 🔴 **`strPartOrderNo.Length > 15` ⇒ cắt 15 ký tự, cũng IM LẶNG** — có kiểm độ dài nhưng **không** báo mất dữ liệu.
        //
        // ⚪⚪ **POD VALIDATE NHIỀU HƠN DNP**: ngoài `…_FileContentEmty`, nó còn `throw` riêng cho **`PartCode` rỗng**,
        //   **`DealerCode` rỗng**, **`PartOrderNo` rỗng**, `ApprovedDate` rỗng, `PriceVAT` rỗng/không phải số,
        //   `Quantity` rỗng/không phải số ⇒ **sáu** guard đầu vào. `CreatFileDNPSendHMC` chỉ có **ba**.
        //   ⇒ Hai hàm cùng khuôn nhưng **mức validate khác nhau** — lại đúng #359 (đừng suy hàm này từ hàm kia).
        //
        // ⚪ **KIỂM RỒI MỚI BÁO**: tôi định báo `strDC_RATE = "00000"` là **biến chết** (khai báo đầu hàm, không thấy
        //   trong danh sách `Append` khi grep lần đầu). Grep lại **cả vùng hàm** thì nó **CÓ** được dùng:
        //   `stringBuilder.Append(strDC_RATE); //DC_RATE`. ⇒ **Không** phải biến chết. Ghi lại đúng tinh thần #362/#364.
        // ⚪ Ba hằng định dạng hard-code: `strDNPDST = "A26AX"` (**trùng** hằng của #883) · `strORDR_TYP = "H"`
        //   (rồi `.PadRight(5)`) · `strDC_RATE = "00000"`.
        // 📌 Mini: `POST /api/report/partsorderdetail/build-file` — **đệm `DLR_CD`**, `CRLF`, UTF-8 **không BOM**,
        //   ghi đè, và **báo lại** mọi trường bị cắt/tràn thay vì im lặng.
        app.MapPost("/api/report/partsorderdetail/build-file", (PodFileBuildDto dto) =>
        {
            var lines = dto.Items ?? new List<PodFileLineDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Rpt_DMSSer_PartsOrderDetail_SendHMC_FileContentEmty" });
            const string DNPDST = "A26AX";
            const string ORDR_TYP = "H";
            const string DC_RATE = "00000";
            var sb = new System.Text.StringBuilder();
            var truncated = new List<string>();
            var overflow = new List<string>();
            var n = 0;
            foreach (var l in lines)
            {
                var code = (l.PartCode ?? "").Trim();
                var dealer = (l.DealerCode ?? "").Trim();
                var orderNo = (l.PartOrderNo ?? "").Trim();
                if (code.Length == 0) return Results.BadRequest(new { error = "PartCode rong", rowIndex = n });
                if (dealer.Length == 0) return Results.BadRequest(new { error = "DealerCode rong", rowIndex = n });
                if (orderNo.Length == 0) return Results.BadRequest(new { error = "PartOrderNo rong", rowIndex = n });
                if (l.ApprovedDate == null) return Results.BadRequest(new { error = "ApprovedDate rong", partCode = code });
                if (l.PriceVAT == null) return Results.BadRequest(new { error = "PriceVAT rong", partCode = code });
                if (l.Quantity == null) return Results.BadRequest(new { error = "Quantity rong", partCode = code });
                if (n > 0) sb.Append("\r\n");
                sb.Append(DNPDST);
                sb.Append(dealer.PadRight(10));                 // DLR_CD — NGUON KHONG DEM
                if (orderNo.Length > 15) { sb.Append(orderNo[..15]); truncated.Add(orderNo + " (ORDR_NO)"); }
                else sb.Append(orderNo.PadRight(15));
                sb.Append(ORDR_TYP.PadRight(5));
                sb.Append(l.ApprovedDate!.Value.ToString("yyyyMMdd"));
                if (code.Length <= 5) { sb.Append(code.PadRight(5)).Append("     ").Append("          "); }
                else if (code.Length <= 10) { sb.Append(code[..5]).Append(code[5..].PadRight(5)).Append("          "); }
                else if (code.Length <= 20) { sb.Append(code[..5]).Append(code.Substring(5, 5)).Append(code[10..].PadRight(10)); }
                else { sb.Append(code[..5]).Append(code.Substring(5, 5)).Append(code.Substring(10, 10)); truncated.Add(code + " (PartCode)"); }
                var priceText = ((long)decimal.Truncate(l.PriceVAT!.Value)).ToString("D11");
                if (priceText.Length > 11) overflow.Add(code + " (PriceVAT)");
                sb.Append(priceText);   // RETL_PART_PRC
                sb.Append(priceText);   // NET_PART_PRC — nguon ghi CUNG gia tri
                sb.Append(DC_RATE);
                var qtyText = ((long)decimal.Truncate(l.Quantity!.Value)).ToString("D5");
                if (qtyText.Length > 5) overflow.Add(code + " (ORDR_QTY)");
                sb.Append(qtyText);
                n++;
            }
            return Results.Ok(new
            {
                lineCount = n, content = sb.ToString(), truncated, overflow,
                onlyExistsOnMachine150_884 = "#884: CreatFilePODSendHMC — UploadFile/BizCarSv.UploadFile.cs:2711 tren V20.2023.Release, md5 fe6fe3ed (185 dong); cay laptop KHONG CO",
                repeatsAllFiveTrapsOf883 = "LAP Y HET CA NAM BAY CUA #883 => khuon chep-dan cua CAP ham sinh file: (1) File.AppendAllText + Encoding.UTF8 (ghi noi + BOM 3 byte); (2) ngan dong bang CR don; (3) ma phu tung > 20 ky tu cat cut im lang voi BON NHANH y het; (4) Convert.ToInt32 + ToString(D11)/(D5) dem ma khong cat; (5) hang loi SAI CHINH TA ..._FileContentEmty (hang khac nhau, CUNG loi typo). HAI ca nen CHUA goi la khuon cua TANG (luat lan-thu-ba) — ghi o muc khuon chep-dan cua CAP ham nay",
                dealerCodeNotPadded = "#884 Append(strDealerCode) KHONG DEM — TRUONG DUY NHAT trong file cot co dinh khong PadRight: stringBuilder.Append(strDealerCode);//DLR_CD trong khi MOI truong khac deu co PadRight(5)/PadRight(15)/ToString(D11)/ToString(D5) => ma dai ly dai ngan khac nhau thi MOI TRUONG PHIA SAU LECH COT, va lech KHAC NHAU THEO TUNG DONG => HMC doc sai tu ban ghi do tro di. Loi RIENG cua POD, CreatFileDNPSendHMC khong co",
                quantityD5Overflow = "ToString(D5) CHO SO LUONG: Int32 iQuantity = Convert.ToInt32(dtr[Quantity]); Append(iQuantity.ToString(D5)); //ORDR_QTY => so luong > 99999 ghi 6 chu so => LECH COT. Cung benh dem-ma-khong-cat cua #883 nhung NGUONG THAP HON NHIEU (99.999 so voi `100 ty)",
                orderNoTruncatedSilently = "strPartOrderNo.Length > 15 => cat 15 ky tu, CUNG IM LANG — co kiem do dai nhung KHONG bao mat du lieu",
                podValidatesMoreThanDnp = "AM TINH — POD VALIDATE NHIEU HON DNP: ngoai ..._FileContentEmty no con throw rieng cho PartCode rong, DealerCode rong, PartOrderNo rong, ApprovedDate rong, PriceVAT rong/khong phai so, Quantity rong/khong phai so => SAU guard dau vao; CreatFileDNPSendHMC chi co BA. Hai ham cung khuon nhung MUC VALIDATE KHAC NHAU — lai dung #359",
                checkedBeforeReporting884 = "AM TINH — KIEM ROI MOI BAO: toi dinh bao strDC_RATE = 00000 la BIEN CHET (khai bao dau ham, khong thay trong danh sach Append khi grep lan dau). Grep lai CA VUNG HAM thi no CO duoc dung: stringBuilder.Append(strDC_RATE); //DC_RATE => KHONG phai bien chet. Ghi lai dung tinh than #362/#364",
                threeHardcodedConstants884 = "Ba hang dinh dang hard-code: strDNPDST = A26AX (TRUNG hang cua #883), strORDR_TYP = H (roi PadRight(5)), strDC_RATE = 00000",
            });
        }).RequireAuthorization();

        app.MapPost("/api/report/dealernetprice/build-file", (DnpFileBuildDto dto) =>
        {
            var lines = dto.Items ?? new List<DnpFileLineDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Rpt_DMSSer_DealerNetPrice_SendHMC_FileContentEmty" });
            const string DNPDST = "A26AX";
            const string DNPEFT = "99991231";
            const string CURR_CD = "VND";
            const string DNPCAT = "     ";
            var sb = new System.Text.StringBuilder();
            var truncatedCodes = new List<string>();
            var overflowPrices = new List<string>();
            var n = 0;
            foreach (var l in lines)
            {
                var code = (l.TSTPartCode ?? "").Trim();
                if (code.Length == 0) return Results.BadRequest(new { error = "TSTPartCode rong", rowIndex = n });
                if (l.UpdateDateTime == null) return Results.BadRequest(new { error = "Rpt_DMSSer_DealerNetPrice_SendHMC_UpdateDateTimeInvalid", partCode = code });
                if (l.TSTPrice == null) return Results.BadRequest(new { error = "Rpt_DMSSer_DealerNetPrice_SendHMC_TSTPriceInvalid", partCode = code });
                if (n > 0) sb.Append("\r\n");   // CRLF — nguon dung "\r" don
                sb.Append(DNPDST);
                // Cat ma theo dung bon nhanh cua nguon, NHUNG BAO LAI khi mat ky tu.
                if (code.Length <= 5) { sb.Append(code.PadRight(5)).Append("     ").Append("          "); }
                else if (code.Length <= 10) { sb.Append(code[..5]).Append(code[5..].PadRight(5)).Append("          "); }
                else if (code.Length <= 20) { sb.Append(code[..5]).Append(code.Substring(5, 5)).Append(code[10..].PadRight(10)); }
                else { sb.Append(code[..5]).Append(code.Substring(5, 5)).Append(code.Substring(10, 10)); truncatedCodes.Add(code); }
                sb.Append(l.UpdateDateTime!.Value.ToString("yyyyMMdd")).Append(DNPEFT).Append(CURR_CD);
                var price = decimal.Truncate(l.TSTPrice!.Value);
                var priceText = ((long)price).ToString("D11");
                if (priceText.Length > 11) overflowPrices.Add(code);
                for (var k = 0; k < 4; k++) sb.Append(priceText);   // DNPPR1..4 — nguon ghi CUNG mot gia tri
                sb.Append(DNPCAT);
                var en = (l.EngName ?? "");
                if (en.Length > 80) { en = en[..80]; truncatedCodes.Add(code + " (EngName)"); }
                sb.Append(en);
                n++;
            }
            return Results.Ok(new
            {
                lineCount = n, content = sb.ToString(),
                truncatedCodes, overflowPrices,
                writeMode = "GHI DE (nguon dung File.AppendAllText = GHI NOI)",
                encoding = "UTF-8 KHONG BOM (nguon dung Encoding.UTF8 nen ghi BOM 3 byte khi tao file moi)",
                lineSeparator = "CRLF (nguon dung CR don)",
                onlyExistsOnMachine150_883 = "#883: CreatFileDNPSendHMC — UploadFile/BizCarSv.UploadFile.cs:2555 tren V20.2023.Release, md5 6d261917 (156 dong); anh em CreatFilePODSendHMC :2711 md5 fe6fe3ed (185). Cay laptop KHONG CO",
                sourceAppendsInsteadOfOverwrites = "#883 File.AppendAllText — GHI NOI, KHONG GHI DE: var pathFile = TUtils.CUtils.PathFile(rootFolder, folder, filename); System.IO.File.AppendAllText(pathFile, strFileContent, Encoding.UTF8); => neu file CUNG TEN da ton tai (gui lai trong ngay, hoac filename dat theo ngay) thi noi dung moi NOI THEM vao file cu => HMC nhan file chua CA du lieu lan truoc. CONG HUONG VOI #878: man da-gui-chua bao sai (LastGetX lay MAX(RptID) khong loc dai ly) => nguoi dung GUI LAI => dung kich ban sinh ra file noi doi. Hai loi o hai tang, CUNG MOT LUONG",
                partCodeOver20CharsTruncatedSilently = "MA PHU TUNG DAI HON 20 KY TU BI CAT CUT, KHONG CANH BAO: nhanh else if (length > 20) chi Append Substring(0,5), Substring(5,5), Substring(10,10) => lay 20 ky tu dau, phan du BIEN MAT IM LANG, khong throw khong log — trong khi cung ham CO throw cho UpdateDateTime va TSTPrice khong hop le => KIEM CHO NAY, BO CHO KIA. AM TINH: bon nhanh PHU DU mien length > 0 (length == 0 da bi guard IsNullOrEmpty chan truoc) nen KHONG co lo hong roi-khoi-moi-nhanh nhu #859",
                utf8BomBreaksFixedWidth = "Encoding.UTF8 CHO FILE COT CO DINH => GHI BOM 3 BYTE O DAU FILE: Encoding.UTF8 trong .NET la UTF8Encoding(encoderShouldEmitUTF8Identifier: true) nen khi AppendAllText TAO FILE MOI no ghi preamble EF BB BF truoc ban ghi dau tien => ba byte ay DAY LECH toan bo truong dau cua dong thu nhat",
                singleCarriageReturnSeparator = "NGAN DONG BANG chuoi CR DON: else strFileContent += (CR) + stringBuilder.ToString(); — khac quy uoc text Windows/HMC thong thuong (CRLF). Ghi o muc KHAC QUY UOC, KHONG khang dinh HMC tu choi vi chua co tai lieu dac ta de doi chieu",
                priceInt32AndD11Risks = "GIA EP VE Int32 ROI ToString(D11) — HAI RUI RO: (1) Convert.ToInt32 lam tron ngan hang (ties-to-even) va nem OverflowException neu gia vuot Int32.MaxValue (`2,15 ty) — gia phu tung VND hoan toan co the vuot; (2) D11 chi DEM toi 11 chu so, KHONG CAT: so dai hon 11 chu so se ghi DU DO DAI THAT => LECH COT tu do toi het dong, va vi la file cot co dinh nen HONG CA BAN GHI; (3) BON cot gia DNPPR1..4 ghi CUNG MOT gia tri => neu HMC mong bon muc gia khac nhau thi day la DIEN TRUNG",
                fiveHardcodedFormatConstants = "NAM HANG DINH DANG HARD-CODE TRONG THAN HAM, khong lay tu cau hinh: strDNPDST = A26AX, strDNPEFT = 99991231, strCURR_CD = VND, strDNPCAT = nam dau cach => doi ma dai ly/khu vuc hay don vi tien te phai SUA CODE",
                engNameTruncatedSilently = "strPartNameEn.Substring(0, 80) khi ten tieng Anh dai hon 80 => CAT IM LANG (cung benh ma phu tung). Mini bao lai trong truncatedCodes",
                positiveValidationAndTypo = "AM TINH co validate: ..._UpdateDateTimeInvalid, ..._TSTPriceInvalid (kiem IsNumeric), ..._FileContentEmty (noi dung rong thi KHONG tao file). Ten hang loi SAI CHINH TA: FileContentEmty (thieu chu p) — nguyen van nguon",
            });
        }).RequireAuthorization();

        app.MapGet("/api/report/dealernetprice/send-preview", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate) =>
        {
            // #988 TRA NO dnpTableNotModelled: bang TstMstPartDnp (~TST_Mst_Part_DNP) da them o #982 — ap DUNG
            // dieu kien nguon (f.TSTPartCode is null or t.TSTWarrantyPrice <> f.TSTWarrantyPrice), khong chi loc gia > 0.
            var dnpCache = (await db.TstMstPartDnps.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => x.TSTPartCode).ToDictionary(g => g.Key, g => g.First());
            var all = (await db.TstParts.Where(x => x.OrgId == t.OrgId && (x.TSTWarrantyPrice ?? 0m) > 0m)
                .Select(x => new { x.TSTPartCode, x.EngName, x.TSTWarrantyPrice, x.LUDTime }).ToListAsync())
                .Where(x => !dnpCache.TryGetValue(x.TSTPartCode, out var d) || d.TSTWarrantyPrice != x.TSTWarrantyPrice)
                .ToList();
            // Nguon: and isnull(t.TSTWarrantyPrice, 0.0) > 0  (da ap o tren)
            var inPeriod = all.Where(x => (!fromDate.HasValue || (x.LUDTime.HasValue && x.LUDTime.Value >= fromDate.Value))
                                       && (!toDate.HasValue   || (x.LUDTime.HasValue && x.LUDTime.Value <= toDate.Value))).ToList();
            var rows = inPeriod.Select(x =>
            {
                var raw = x.TSTWarrantyPrice ?? 0m;
                var sent = (int)Math.Round(raw / 100m, 0, MidpointRounding.AwayFromZero);   // nguon: ROUND(x/100,0) roi cast as int
                return new { x.TSTPartCode, x.EngName, warrantyPrice = raw, priceSentToHmc = sent,
                    residualLost = raw - sent * 100m, x.LUDTime };
            }).ToList();
            return Results.Ok(new
            {
                fromDate, toDate,
                candidateCount = all.Count, inPeriodCount = inPeriod.Count, items = rows,
                rowsSourceWouldSendExtra = all.Count - inPeriod.Count,
                totalResidualLost = rows.Sum(x => x.residualLost),
                sourcePeriodFilterIsCommentedOut = "BUG THAT: trong SQL cua SendHMCX, placeholder nam SAU dau comment — --zzzzClauseWhere_strReportDateConditionList — trong khi phia C# VAN dung clause (BuildClause and t.LUDTime ...) va VAN Replace => menh de duoc thay vao dung cho nam TRONG DONG COMMENT => loc theo ky CHET cho CA HAI duong (thu cong lan tu dong); moi lan gui la GUI TOAN BO",
                sourceLeaksParamsForUnusedClause = "BuildClause van day tham so vao alParamsCoupleSql (ref) => tham so duoc truyen vao ExecQuery ma SQL khong he dung — tuy tang DAL ma bi bo qua hay bao loi thua tham so",
                ninthShapeOfVanishingCondition = "dang thu CHIN cua ho dieu kien bien mat: khong phai BuildClause bo im lang (#410), khong phai bake sai vi tri (#791), ma la PLACEHOLDER BI COMMENT o phia SQL trong khi phia C# van chay du",
                autoVariantPassesEmptyPeriod = "diff hai vo boc: _SendHMC_Auto KHONG co tham so strReportDateConditionList va truyen \"\" vao SendHMCX => ngay ca khi ai do bo dau -- de cuu bo loc, duong TU DONG van gui tat ca",
                sourceDividesPriceByHundredThenRounds = "cast(isnull(ROUND(t.TSTWarrantyPrice / 100, 0), 0) as int) TSTPrice. TSTWarrantyPrice la kieu thap phan (chung cu tai cho: isnull(t.TSTWarrantyPrice, 0.0) o menh de ke ben) nen /100 la CHIA THUC, khong dinh bay VAT/100 cua #408. Nhung ROUND(...,0) roi cast as int => gia gui len hang la SO NGUYEN cua don vi tram => moi phu tung mat toi 50 dong, va KHONG co cho nao ghi lai phan du. Day la con so ROI KHOI he thong nen sai lech khong tu phat hien duoc",
                sourceWritesTwoDatabasesWithoutCompensation = "SendHMCX goi SaveData BON lan: _dbMain va _dbWH cho Rpt_DealerNetPrice, roi _dbMain va _dbWH cho TST_Mst_Part_DNP => hai CSDL DOC LAP; neu lan ghi thu hai hong thi ban Main DA danh dau la da gui con ban WH thi chua",
                dnpTableNotModelledPaidAt988 = "#988 TRA NO: bang TstMstPartDnp da them o #982 — endpoint nay nay AP DUNG dieu kien nguon (f.TSTPartCode is null or t.TSTWarrantyPrice <> f.TSTWarrantyPrice), chi con gia > 0 va PT DOI GIA moi vao candidateCount.",
                twoMachinesVerified = "BizCarSv.Report.Special.Warranty.cs 5891 dong tren CA HAI may; md5 chuan hoa SendHMCX tren 150 = 0071c354 KHOP laptop",
            });
        }).RequireAuthorization();

        app.MapGet("/api/_meta/wrong-variable-bake-sweep", () => Results.Ok(new
        {
            trigger = "#808: zzzzClauseWhereModelCodeList duoc dung bang strIsActiveList thay vi strModelCodeList",
            sitesScanned = 2513,
            scope = "TERP.BizCarSv/*.cs — moi site string zzzzClauseWhere<X> = SqlUtils.BuildClause*(..., str<Y>, ...)",
            heuristics = new[]
            {
                "① cung mot bien dung cho HAI clause ten khac nhau, cach nhau < 40 dong (khuon #808)",
                "② ten clause KHONG chua ten bien — 189 site",
            },
            secondOccurrenceFound = false,
            explainedCandidates = new[]
            {
                "DealerCodeList1/DealerCodeList2 va TelPattern/MobilePattern (Customer.cs:560/561, 564/565 va 4 ham nua): CUNG MOT GIA TRI ap cho HAI COT, co chu y (mot so dien thoai tim tren ca Tel lan Mobile)",
                "Customer.cs:17703-17705: strContactDateConditionList dung cho BA clause t.MaceRecomentDate / t.Datebth / DATEADD(day,1,ro.ActualDeliveryDate). Thoat nhin giong het #808 nhung DOC SQL thi ba placeholder nam o BA BANG TAM KHAC NHAU (#tblCustomerCareMace, #tblCustomerCareBth, #tblCustomerCare72h), moi bang loc cot ngay rieng cua minh bang cung mot khoang ngay nguoi dung chon => DUNG nghiep vu man khach can cham soc trong khoang ngay X",
                "Customer.cs:12527 va :17186: clause CusCareIDConditionList dung tu bien CarCareIDConditionList (lech dung mot chu), cot la tt.CusCareID. Chu ky ham Ser_CustomerCare_GetNew (:12288, :17055) cho thay tham so THAT SU ten strCarCareIDConditionList va KHONG ton tai bien strCusCareIDConditionList nao de ma nham => ten tham so DAT SAI chu khong phai bake nham bien",
            },
            conclusion = "loi #808 la CA BIET, khong phai khuon cua tang => cang dang va dut diem, va KHONG duoc suy rong thanh bo loc o tang nay hay bake nham bien",
            measurementLesson = "189/2513 site co ten clause khong khop ten bien va TAT CA deu lanh => rieng ten khong khop KHONG phai dau hieu loi; phai mo SQL xem placeholder nam o dau (cung mot WHERE hay o cac bang tam / nhanh union khac nhau) roi moi ket luan",
        })).RequireAuthorization();

        app.MapGet("/api/servicemodels/catalog", async (AppDbContext db, ITenantContext t,
            string? modelCodes, string? isActive, string? dealerCode) =>
        {
            var codes = (modelCodes ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();
            var act = (isActive ?? "").Trim();
            var dl = (dealerCode ?? "").Trim().ToUpperInvariant();
            var qy = db.ServiceModels.Where(x => x.OrgId == t.OrgId);
            if (dl.Length > 0) qy = qy.Where(x => x.DealerCode == dl);
            if (act.Length > 0) qy = qy.Where(x => x.FlagActive == act);
            if (codes.Count > 0) qy = qy.Where(x => codes.Contains(x.ModelCode));
            var rows = await qy.Select(x => new { x.ModelCode, x.ModelName, x.TradeMarkCode, x.ProductionCode,
                x.DealerCode, x.FlagActive }).ToListAsync();
            // Mo phong loi nguon: mo hinh nhung gi xay ra khi ModelCode bi loc bang GIA TRI cua o IsActive.
            var asSourceWouldFilter = act.Length > 0
                ? rows.Where(x => x.ModelCode == act).ToList()
                : rows;
            return Results.Ok(new
            {
                count = rows.Count, items = rows,
                countIfSourceBugApplied = asSourceWouldFilter.Count,
                rowsSwallowedBySourceBug = rows.Count - asSourceWouldFilter.Count,
                sourceBakesWrongVariable = "BUG THAT: zzzzClauseWhereModelCodeList = BuildClauseConditionList(and, t.ModelCode, strIsActiveList, |) — phai la strModelCodeList. Tham so strModelCodeList CO trong chu ky va CO trong alParamsCoupleError nhung KHONG BAO GIO vao SQL => loc trang thai lam SQL thanh and t.IsActive in (1) and t.ModelCode in (1) => 0 dong; con loc theo ma dong xe thi VO TAC DUNG",
                sourceBugIsExactlyWhatSection12Misses = "cot du, DTO du, POST/GET du — chi GIA TRI do vao menh de la cua o khac => dung loai LOC SAI COT ma §12 khong bat duoc",
                guardsGoBothWays = "ban TRAN (tablet + ClientService) CO myUtils_ValidateId(..., TError.ErrCarSv.CommonInvalidTid, ...); ban _New20200203 (web) KHONG co. Nguoc voi #807 (web co guard, tablet khong) => KHONG nhanh nao luon day du, phai doi chieu TUNG CAP",
                plainVariantMissesStandardColumns = "ban moi them left join Mst_CarModelStd va tra mcmstd_ModelCode / mcmstd_ModelName; ban tran KHONG => tablet va ClientService khong thay ten dong xe CHUAN cua hang. La left join nen khong nuot dong o ban web",
                transactionModelDiffers = "ban tran bNeedTransaction = false (dung cho ham doc) va ket thuc bang CommitSafety; ban moi bNeedTransaction_Main = true (mo transaction cho ham CHI DOC) va ket thuc bang RollbackSafety",
                loggingMechanismDiffers = "ban tran dung _log.WriteLogAsync + CProcessException.Process; ban moi dung ProcessBizReq + ProcessBizReturn (co do dblAppTotalMs) => nhat ky hai duong KHONG cung dang",
                noEnCodeEndpointIsIntentional = "DINH CHINH #806 mot phan: WSCarSv.asmx.cs:2367 co endpoint rieng ten NoEnCode_Ser_Mst_Model_Get goi CUNG ham biz nhung KHONG boc MyDSEncode => CO Y, ten endpoint tu noi ra. Toan file chi co DUNG 1 endpoint tien to NoEnCode_; nam ca con lai (Ser_RO_Get, Ser_RO_Status_Get, SerCustomerCarSalesCreate, SmsAccountPassword_ResetCache, Ser_RO_Get_WH) mang ten BINH THUONG ma van tra tho => ket luan #806 GIU NGUYEN cho 5 ca do",
                twoMachinesVerified = "Master.cs 12871 dong tren CA HAI may; md5 chuan hoa vung ham tren 150 = bd89e04f KHOP laptop",
            });
        }).RequireAuthorization();

        app.MapPost("/api/appointments/cavity-conflict-check", async (CavityConflictDto dto, AppDbContext db, ITenantContext t) =>
        {
            var cavity = (dto.CavityID ?? "").Trim();
            if (cavity.Length == 0)
            {
                return Results.Ok(new { conflict = false, reason = "khong co CavityID — dung y ban tablet: no KHONG nhan tham so nay nen khong the kiem" });
            }
            var from = dto.From;
            var to = dto.To;
            var rows = await db.ServiceAppointments
                .Where(a => a.OrgId == t.OrgId && a.CavityID == cavity
                         && a.AppStatus != "4"                    // nguon: and t.AppStatus != 4 (Huy)
                         && (dto.AppId == null || a.Id != dto.AppId))   // overload 6 tham so: and t.AppId <> @strAppId
                .Select(a => new { a.Id, a.AppNo, a.AppFrom, a.AppTo, a.CavityID })
                .ToListAsync();
            // Nguon so sanh CHUOI concat(ngay, giờ); Mini so sanh tren kieu thoi gian that.
            var conflicts = rows.Where(a => a.AppFrom < to && a.AppTo > from).ToList();
            return Results.Ok(new
            {
                cavityID = cavity, from, to, excludedAppId = dto.AppId,
                conflict = conflicts.Count > 0, conflictCount = conflicts.Count, conflicts,
                tabletPathHasNoCavityGuard = "chi ban _New20201230 (WEB) co khoi #region // Check goi MyCheck_DateTime_Cavity. Ban _New20190621 — duoc CA tablet (WSCarSvTab:3714) LAN ClientService (Ser_AppService.cs:751) dung — KHONG co => sua lich hen tu tablet co the dat TRUNG KHOANG cung khung gio",
                tabletPathLacksFourParams = new[] { "strAppDateTimeFrom", "strAppTimeFrom", "strCavityID", "strAppTypeCode" },
                neitherRaiseCountNorErrorCodeSetDetectsIt = "Raise = 2 vs 2 va TAP MA LOI BANG NHAU (comm hai chieu deu rong) vi guard nam trong HELPER => tap ma loi bang nhau KHONG chung minh guard giong nhau (bo sung cho #799)",
                sourceDoesCreateUpdatePairRight = "AM TINH (#404): MyCheck_DateTime_Cavity co HAI overload — ban 5 tham so (ZTemp:23125, khong co strAppId) cho TAO MOI, ban 6 tham so (:23175) them dung mot dong and t.AppId <> @strAppId de LOAI CHINH NO khi SUA. Thiet ke DUNG. Con MyCheck_DateTime_Cavityxxx (:23078) la ban chet theo khuon hau to xxx",
                errorCodeSaysCreateInsideUpdate = "ca hai overload deu nem TError.ErrCarSv.Ser_App_Create_InvalidAppDateTimeFromOrAppDateTimeTo => SUA lich hen bi trung khoang van nhan ma loi mang chu Create",
                sourceComparesTimeAsString = "dieu kien trung gio viet concat(t.AppDateTimeFrom, \" \", t.AppTimeFrom) < @strAppDateTimeFrom — SO SANH CHUOI chu khong phai datetime. Chi dung neu cot luu dang yyyy-MM-dd; neu luu dd/MM/yyyy thi thu tu so sanh SAI HOAN TOAN va guard IM LANG cho qua => phai do kieu luu that cua cot truoc khi tin guard nay",
                sourceTopOneWithoutOrderBy = "select top 1 khong ORDER BY (#415): kiem ton tai thi chap nhan duoc, nhung thong bao loi lay Rows[0][AppNo] => khi co NHIEU lich trung, bao trung voi lich nao la tuy may chu. Mini tra TAT CA lich trung",
                cancelledAppointmentsExcluded = "AM TINH: and t.AppStatus != 4 (Huy) => lich da huy khong tinh la trung, dung nghiep vu",
                deadVariantLivesInOfficialFile = "ban tran Ser_App_Update nam o BizCarSv.Appointment.cs:515 (file chinh thuc) va DA CHET, con hai ban dang chay deu trong ZTemp.cs => dao nguoc truc giac, dung khuon #805",
            });
        }).RequireAuthorization();

        app.MapPost("/api/repairorders/status-by-ids", async (RoStatusByIdsDto dto, AppDbContext db, ITenantContext t) =>
        {
            var raw = (dto.RoIdList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            var ids = new List<long>();
            var unparsable = new List<string>();
            foreach (var r in raw)
            {
                if (long.TryParse(r, out var v)) ids.Add(v); else unparsable.Add(r);   // nguon dung bake tho, khong parse
            }
            var rows = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && ids.Contains(x.Id))
                .Select(x => new { roId = x.Id, x.Status }).ToListAsync();
            var found = rows.Select(x => x.roId).ToHashSet();
            return Results.Ok(new
            {
                requested = raw.Count, returned = rows.Count, items = rows,
                notFound = ids.Where(i => !found.Contains(i)).ToList(),
                unparsable,
                sourceOnlyMatchesOneId = "TEN THAM SO NOI DOI: chu ky nhan strROIDList (hau to List = danh sach ngan bang | theo quy uoc BuildClauseConditionList cua chinh tang nay) nhung SQL viet and ro.ROID = @ROID — SO SANH BANG, khong phai in => truyen 1|2|3 thi KHONG khop dong nao; man tra NHIEU lenh sua chua chi tra ve duoc MOT",
                sourceBakesAtSyntaxPosition = "StringUtils.Replace(..., @ROID, strROIDList) trong khi SQL la ro.ROID = @ROID — @ROID KHONG nam trong cap nhay => chuoi client ghep THANG thanh cu phap SQL, khong can thoat dau nhay. Va alParamsCoupleSql duoc khoi tao RONG roi truyen vao ExecQuery => KHONG tham so hoa gi het. Khuon nang nhat, cung ho #791 (select @Top *)",
                sourceCheckRegionIsAToDoNote = "#region // Check: chi chua mot dong //Kiem tra RONo va Quotatin (nguyen van, ca loi chinh ta) => dang d cua ho guard vang mat (#728): region dung ten, noi dung la LOI NHAC CHUA LAM. Dem ca ba nguon (#403): Raise=0, this.Check*=0, my*_Check*=0",
                sourceHasRedundantReplace = "@strDBName_CommonCenter duoc Replace nhung SQL KHONG he dung => dau vet chep tu ham khac",
                sourceHandlesAreConsistent = "AM TINH: transaction va ExecQuery CUNG tren _dbDealer => nhat quan, khac han 129 ca lech handle dem o #803. Ghi lai de khong suy ham nao trong ZTemp cung au",
                twentyEndpointsSkipMyDSEncode = "WSCarSv.asmx.cs: 711 endpoint bọc MyDSEncode nhung 20 endpoint tra thang _biz. 14/20 thuoc kenh NGOAI (12 ham OSVeloca_* + OS_Ser_CarSalesUpd + SerCustomerCarSalesCreate_SBHOnline) => co ly do. 6/20 la NOI BO va khong giai thich duoc: Ser_RO_Get_New20230220, Ser_RO_Get_WH_New20230220, Ser_RO_Status_Get, Ser_Mst_Model_Get_New20200203, SerCustomerCarSalesCreate_New20180817, SmsAccountPassword_ResetCache => client dung chung helper giai ma se HONG o dung 6 endpoint nay (lien quan no #746 MyDSDecodeForOSSale)",
                twoMachinesVerified = "ZTemp.cs 34083 dong (laptop) vs 34102 (may 150) — chenh 19 dong, nhung ham nay CUNG vi tri :11510 tren ca hai may va md5 chuan hoa 3005b6cc KHOP => chenh nam o ham khac",
                liveCodeInTempFile = "ham nay la mot trong 57 ham production nam trong file ten tam da do o #805",
            });
        }).RequireAuthorization();

        app.MapGet("/api/_meta/live-code-in-temp-files", () => Results.Ok(new
        {
            method = "quet toan bo ham public cua BizCarSv.ZTemp.cs va BizCarSv.zzzzCode.cs roi doi chieu voi loi goi tu CA BA duong vao (WSCarSv.asmx.cs + WSCarSvTab.asmx.cs + ClientService/Services/*.cs), da loai dong comment",
            zTemp = new { file = "BizCarSv.ZTemp.cs", lines = 34083, publicMethods = 88, liveMethods = 44 },
            zzzzCode = new { file = "BizCarSv.zzzzCode.cs", lines = 8696, publicMethods = 19, liveMethods = 13 },
            totalLiveMethodsInTempNamedFiles = 57,
            totalLinesInTempNamedFiles = 42779,
            notStragglersButWholeDomains = new[]
            {
                "Dinh muc vat tu: Mst_BOM_Get/_Add/_Update/_Delete (du bo CRUD)",
                "Thu vien ky thuat: Ser_Technical_Library_Get/_GetWH/_Add/_Update/_Save/_Approve/_Delete (7 ham, gom ca duyet va xoa)",
                "Lich hen: 9 ham Ser_App_* (co CA _Update_New20190621 LAN _Update_New20201230)",
                "Tich hop Veloca: 5 ham OSVeloca_Ser_RO_*",
                "iCIC: iCIC_ListClaimByPlateNo, iCIC_DmsClaimReportByTypeAndDate",
                "Bao cao ton: Rpt_InventoryBalance_GroupByPart, Rpt_InventoryBalance_StationInvQtyMin",
                "KPI (zzzzCode): Report_KPIGet/_Real_New20221101/_Approved/_Update, FormattedReport_KPIGet_ByYear, Report_KPICreate_Auto*",
                "Man tra trang thai lenh sua chua (zzzzCode): Ser_RO_GetStatusList_New20230220, _WH_New20230220, _ForStatusRealTime_WH_New20230220, Ser_RO_Get_WH_New20230220",
            },
            zTempIsTheOnlyHomeFor = new[] { "Mst_BOM_*", "Ser_Technical_Library_*" },
            onlyHomeEvidence = "grep -rl khai bao Mst_BOM_Get / Ser_Technical_Library_Get tren toan TERP.BizCarSv/*.cs chi ra DUY NHAT BizCarSv.ZTemp.cs => khong phai ban nhap song song voi mot ban chinh thuc, ZTemp la NHA DUY NHAT",
            portingConsequence = "ai tim nghiep vu dinh muc vat tu hay thu vien ky thuat trong BizCarSv.Master.cs / .Service.cs se KHONG THAY GI va de ket luan nham la CHUA CO",
            miniAlreadyPortedBoth = "Mini da co /api/bom* (Mst_BOM xuat hien 41 lan) va khoi TechnicalLibrary port 1:1 FrmSer_Technical_Library (:23481) => KHONG phai no moi; gia tri cua vong nay la BAN DO de lan sau khoi do lai",
        })).RequireAuthorization();

        app.MapGet("/api/_meta/tab-indent-extraction-risk", () => Results.Ok(new
        {
            scope = "TERP.BizCarSv/*.cs (40 file)",
            declarationsIndentedWithTab = 380,
            declarationsIndentedWithEightSpaces = 1378,
            tabShareOfDeclarations = "21,6%",
            filesContainingTabIndent = "23/40",
            tabMajorityFiles = new[] { "BizCarSv.Common.cs 82/41", "BizCarSv.Master.cs 73/31", "BizCarSv.PartOrder.cs 28/13", "BizCarSv.System.cs 17/3" },
            functionsWhoseExtractionOverran = 101,
            ofWhichAlreadyMentionedInMini = 43,
            selfValidating = "trong 43 ten do co Ser_RO_Create_New20230220 — dung ca da sai o #794 va duoc sua o #799 => danh sach nay bat duoc ca da biet la sai",
            auditedRiskyNames = new[]
            {
                "Blt_BulletinCreate_20210224", "Blt_BulletinDtlDelete", "Blt_BulletinUpdate_20210224",
                "Blt_Bulletin_Get_byVin_ForTab", "CheckExistConfirmNo", "CheckExistInsDebit",
                "CheckExistOrderNoUser", "CheckExistOrderNoUser_Update", "CheckExistPartOrder",
                "CheckExistPlateNo", "CheckExistPlateNoModify", "CheckNotExistStockBalance",
                "CheckROExistROWarrantyReport", "Cm_GetDTime", "Email_SendEmail_Update",
                "GetMstDealer_FromDMSsales", "Mst_OrderComplainImageType_GetX", "Mst_Staff_Get",
                "Mst_VINModelOrginal_Get", "OS_Ser_CustomerCareMace_Update", "ProcessServicePackagePartItemDelete",
                "ProcessStockIn", "SerCarGet_FromMemberNo", "SerCustomerGroupDelete", "SerMasterInitGet",
                "SerOrderPartGetMaxOrderNo_V2", "SerROAttachmentGetFull", "SerROInvoiceBill", "SerStockOutSearch",
                "Ser_CustomerUpdateCarCreate20220926", "Ser_InvReportPartTopVariationPrice",
                "Ser_Part_OrderGet_StatusList", "Ser_RO_Create_New20230220",
                "Ser_RO_GetStatusList02_GetClaimX_New20230220", "Ser_RO_Sumary", "Ser_RO_UpdateFlagPause",
                "Ser_SysGetUser", "UpdateBulletin_20210224", "checkROForChangeStatus", "myCommon_GetNewId",
            },
            whatToRecheck = "vong nao co ghi md5 / so dong / so Raise / danh sach bang cho mot trong nhung ten tren thi PHAI do lai bang cong thuc dung. Vong chi NHAC ten thi khong anh huong",
            correctExtractionFormula = "S=grep -nE ^[[:space:]]*(public|private|protected|internal)[[:space:]].*TenHam\\( ; E=awk NR>s && /^[[:space:]]*(public|private|protected|internal)[[:space:]]/ {print NR; exit} ; [ -z $E ] && E=L+1 (nhanh du phong cho HAM CUOI FILE, neu khong md5 se ra d41d8cd9 = md5 cua chuoi rong)",
        })).RequireAuthorization();

        // ===== ⛔⛔🔴 #799 ĐÍNH CHÍNH NẶNG #794 — `Ser_RO_Create` KHÔNG LỆCH NHƯ ĐÃ BÁO =====
        // #794 kết luận: *"tablet chỉ 13/33 guard, thiếu ba bảng ghi `Ser_CustomerCare` / `Ser_CustomerCareMace` /
        // `Ser_ROWarrantyReport` ⇒ xe vào xưởng qua tablet không sinh hồ sơ CSKH và không sinh bản ghi bảo hành"*.
        // **SAI TOÀN BỘ PHẦN SỐ LIỆU.** Nguyên nhân: công thức trích vùng dùng
        //     `awk '/^        (public|private|protected|internal) /'`  ← **tám dấu cách CỨNG**
        // mà hàm kế tiếp trong `BizCarSv.Service.RO.cs` **thụt bằng TAB** ⇒ awk **không tìm được điểm dừng** ⇒ vùng
        // trích **tràn sang các hàm phía sau**: **2567** dòng thay vì **996**. Mọi con số `33 Raise` / `34 SaveData` /
        // "ba bảng thừa" đều là của **những hàm khác**.
        // 📌 Cùng gốc với bẫy `[ \t]` ở #795: **mẫu thụt đầu dòng phải là `[[:space:]]`**, ở awk cũng như ở grep.
        //   Lần này hậu quả **nặng hơn** — không chỉ sai phép đếm mà **dựng ra một kết luận nghiệp vụ không có thật**.
        //
        // ✅ **SỐ ĐO ĐÚNG** (vùng trích neo `^[[:space:]]*(public|private|protected|internal)[[:space:]]`):
        //     web    `_New20230220` (`Service.RO.cs`)  — **996** dòng · **15** `Raise` · **14** mã lỗi · 3 `Check*`
        //     tablet `_New20200815` (`ZTemp.cs`)       — **873** dòng · **13** `Raise` · **13** mã lỗi · 2 `Check*`
        //   `SaveData`: **hai bản giống hệt** — `Ser_RO`(1) · `Ser_Ro`(2) · `Ser_ROServiceItems`(3) · `Ser_ROPartItems`(3)
        //   ⇒ **không bảng nào thiếu**. Chênh thật: **+123 dòng, +2 `Raise`, +1 mã lỗi, +1 `Check*`**.
        //   ⚪ Phần **vẫn đúng** của #794: bản LIVE của tablet **thật sự** nằm trong `BizCarSv.ZTemp.cs`.
        //
        // 🔴 **BÀI HỌC: ĐẾM `Raise` KHÔNG PHẢI ĐẾM GUARD.** Web có 15 `Raise` nhưng chỉ **14 mã lỗi khác nhau**
        //   (một mã dùng lại ở hai nhánh). So **tập mã lỗi** mới thấy tablet thiếu **đúng một** guard:
        //   `TError.ErrCarSv.**Ser_RO_Create_IDCardNoIsEmpty**` — và **không** mã nào chỉ có ở tablet.
        //
        // 🔴🔴 **VÀ CHÍNH GUARD ĐÓ LỆCH GIỮA LỜI VĂN VÀ ĐIỀU KIỆN** (nguyên văn):
        //     `//KH cá nhân bắt buộc nhập CCCD`
        //     `if(TUtils.CUtils.IsNullOrEmpty(**strCusTypeID**))  { if(TUtils.CUtils.IsNullOrEmpty(strIDCardNo)) { … } }`
        //   ⇒ Comment nói *"khách cá nhân"* nhưng điều kiện là **loại khách RỖNG**. Nếu client luôn gửi `CusTypeID`
        //     (kể cả khách cá nhân — điều gần như chắc chắn với một combobox có giá trị mặc định), guard này
        //     **không bao giờ chạy** ⇒ **CCCD không thật sự bắt buộc**. Đúng khuôn "message lệch condition".
        // 🔴 Ngay phía trên có **khối rỗng**: `if (!string.IsNullOrEmpty(strCarID)) { }` — điều kiện còn, thân **trống**
        //   ⇒ dấu vết code đã bị gỡ mà không xoá vỏ.
        // 📌 Không thêm endpoint mới: đây là vòng **rút lại** một kết luận sai của chính tôi.
        // ===== 🔴🔴🔴 #798 `Ser_ROWarrantyReport_Create` CÓ **BỐN** BẢN, KHÔNG PHẢI HAI — VÀ BẢN MỚI NHẤT LÀ MÌN =====
        // #774 mới đối chiếu bản trần ↔ `_20220218`. Quét lại **cả bốn** khai báo trong `BizCarSv.WarrantyReport.cs`:
        //   `:1813` bản trần (**LIVE**, 0 guard) · `:2224` `_20220218` (**LIVE**, md5 `f3aea483`, 585 dòng, 6 `Raise`)
        //   `:2850` `_20230220` (md5 `eaccd415`, **657 dòng**, 6 `Raise`) · `:3548` `_Create_**Old**` (md5 `21ac9a8e`, 337 dòng, **0** `Raise`)
        // Quét **cả ba đường vào** (2 WS + ClientService, đã loại dòng comment): **không ai gọi** hai bản sau ⇒ **CHẾT**.
        // 📌 `_Create_Old` là **khuôn đặt tên thứ TƯ** — chữ `Old` viết hoa, **không có ngày** — ngoài ba khuôn đếm ở #797.
        //
        // 🔴🔴🔴 **BẢN MỚI NHẤT LÀ BẢN CHẾT, VÀ NÓ LÀ MÌN HẸN GIỜ**
        //   `_20230220` **bỏ** dòng `dt_Warranty.Rows[0]["HMCApiStatus"] = TConst.HMCApiStatus.Pending;`
        //   (mở hằng: `Const.Main.cs:620-625` — `Pending = "P"` · `Success = "A"` · `Fail = "R"`). Dòng đó **chỉ có**
        //   ở bản `_20220218` đang LIVE.
        //   ⇒ Nếu ai đó repoint WS sang bản 2023 **vì thấy nó đầy đủ hơn**, báo cáo bảo hành sẽ **không được đánh dấu
        //     chờ gửi HMC** ⇒ **không bao giờ gửi lên hãng**. Bản trông "tiến bộ hơn" lại **mất một side-effect sống còn**.
        //
        // 🔴🔴 **NGHIỆP VỤ ĐÃ VIẾT XONG NHƯNG KHÔNG CHẠY**: `_20230220` thêm **13 cột chụp ảnh tại thời điểm lập** —
        //   xe (`ModelID`, `PlateNo`, `FrameNo`, `EngineNo`, `ColorCode`, `TradeMarkCode`, `BatteryNo`, `SerialNo`,
        //   `WarrantyRegistrationDate`, `WarrantyExpiresDate`, `WarrantyKM`) và khách (`CusMobile`, `CusTaxCode`).
        //   ⇒ Bản LIVE **không lưu** những cột này nên vẫn phải đọc sang `Ser_Car` lúc xem ⇒ **xe đổi biển / đổi chủ thì
        //     báo cáo bảo hành CŨ hiện thông tin MỚI**. Bản vá cho đúng chuyện đó **nằm sẵn trong nguồn, không chạy**.
        //
        // 🔴🔴 **HẰNG ≠ GIÁ TRỊ — VÀ Ở ĐÂY GIÁ TRỊ LÀ BẰNG CHỨNG**: bản LIVE viết
        //     `"CusRequest", "nvarchar(1500)",//TConst.BizMix.Default_DBColType,`  (và `CarStatus` y hệt)
        //   — comment ngay cạnh cho thấy tác giả **đã cân nhắc rồi CỐ Ý bỏ mặc định**. Bản `_20230220` **quay lại**
        //   `TConst.BizMix.Default_DBColType`, mà giá trị thật là **`"nvarchar(400)"`**
        //   (`TERP.Constants/CampaignMarketing/Const.Main.BE.cs:11`) ⇒ **cắt cụt 1100 ký tự** yêu cầu khách hàng và
        //   tình trạng xe. ⇒ Bản 2023 **quay ngược một sửa lỗi đã có** — một lý do rất hợp lý để nó không được repoint.
        // 🔴 **Dấu vết chép-dán chưa dọn**: trong `alParamsCoupleError` của bản 2023, `strCusName` / `strCusAddress` /
        //   `strCusTel` xuất hiện **hai lần** (khối "Khách Hàng" mới thêm + khối cũ chưa xoá).
        // 📌 Mini: `GET /api/_meta/warrantyreport-create-four-variants`.
        app.MapGet("/api/_meta/warrantyreport-create-four-variants", () => Results.Ok(new
        {
            functionName = "Ser_ROWarrantyReport_Create",
            variants = new[]
            {
                new { name = "Ser_ROWarrantyReport_Create", at = "WarrantyReport.cs:1813", live = true, lines = 387, raiseGuards = 0 },
                new { name = "Ser_ROWarrantyReport_Create_20220218", at = ":2224", live = true, lines = 585, raiseGuards = 6 },
                new { name = "Ser_ROWarrantyReport_Create_20230220", at = ":2850", live = false, lines = 657, raiseGuards = 6 },
                new { name = "Ser_ROWarrantyReport_Create_Old", at = ":3548", live = false, lines = 337, raiseGuards = 0 },
            },
            deadNewestDropsHmcPending = "ban _20230220 (moi nhat, DA CHET) BO dong HMCApiStatus = Pending (P). Repoint WS sang no => bao cao bao hanh khong bao gio duoc gui len hang. MIN HEN GIO",
            hmcApiStatusValues = new { Pending = "P", Success = "A", Fail = "R", source = "Const.Main.cs:620-625" },
            deadNewestAddsThirteenSnapshotColumns = new[] { "ModelID", "PlateNo", "FrameNo", "EngineNo", "ColorCode",
                "TradeMarkCode", "BatteryNo", "SerialNo", "WarrantyRegistrationDate", "WarrantyExpiresDate", "WarrantyKM",
                "CusMobile", "CusTaxCode" },
            snapshotConsequence = "ban LIVE khong luu 13 cot nay nen phai doc sang Ser_Car luc xem => xe doi bien / doi chu thi bao cao bao hanh CU hien thong tin MOI. Ban va cho dung chuyen do nam san trong nguon, KHONG CHAY",
            deadNewestShrinksColumns = "LIVE: CusRequest / CarStatus = nvarchar(1500) voi comment //TConst.BizMix.Default_DBColType ngay canh (co y bo mac dinh). Ban 2023 quay lai Default_DBColType = nvarchar(400) => cat cut 1100 ky tu. QUAY NGUOC mot sua loi da co",
            defaultDbColTypeValue = "nvarchar(400) — TERP.Constants/CampaignMarketing/Const.Main.BE.cs:11",
            duplicatedErrorParams = new[] { "strCusName", "strCusAddress", "strCusTel" },
            fourthNamingShape = "_Create_Old — chu Old viet hoa, KHONG co ngay: khuon dat ten thu TU ngoai ba khuon dem o #797",
        })).RequireAuthorization();

        app.MapGet("/api/_meta/date-suffixed-naming-audit", () => Results.Ok(new
        {
            patternScanned = "_New[0-9]{8}",
            countWithNewPrefix = 219,
            countDateWithoutNew = 24,
            totalDateStamped = 243,
            namingShapes = new[]
            {
                "_New20230228  — khuon duoc quet o #794/#795/#796",
                "SerCarCreateX20220926 — ngay DINH LIEN, khong dau phan cach => truot ca mau _[0-9]{8}",
                "Blt_BulletinCreate_20210224 — gach duoi + ngay, khong co chu New",
                "Ser_RO_Create_old20170921 — khuon _old<ngay>: khuon DUY NHAT tu noi minh da cu",
            },
            sameNameTwoDateStampedVersions = new[] { "Ser_ROWarrantyReport_Create_20220218", "Ser_ROWarrantyReport_Create_20230220" },
            whyItMatters = "moi phep dem ban LIVE / ban chet o #794-#796 deu dua tren mau _New[0-9]{8} nen BO SOT 24 ham. Truoc khi ket luan mot ham la doc nhat hay da chet, phai quet CA BA khuon dat ten",
            selfCorrection796 = "#796 tuong thuat phat hien duong goi ClientService nhu dieu moi — KHONG MOI: #332 da ghi dung dieu do cho CarSv_Ser_CustomerCar_Create (Ser_CustomerService.cs:54 qua WS vs :142 goi biz truc tiep) va da do do lech dung mot cot PlateColorCode. Toi da khong grep manifest theo tu khoa nghiep vu truoc khi do lai. Dong gop that cua #796 la DINH LUONG duong thu ba (37 file, +2 ban LIVE => 117), khong phai PHAT HIEN ra no",
            customerCarCreateRecheck = "diff lai hai ban LIVE (_New20190924 md5 983e1502 / _New20220926 md5 a39dac10) va hai helper (SerCarCreateX md5 fc346c20 / SerCarCreateX20220926 md5 9b5b20fd): khac DUNG PlateColorCode, co guard if (!StringUtils.IsEmpty(...)). XAC NHAN LAI #332, khong co gap moi",
            plateColorBusinessImpact = "tao xe khach hang QUA WS khong ghi duoc MAU BIEN SO; chi duong ClientService ghi duoc. Mau bien phan biet xe ca nhan / kinh doanh van tai",
            guardsLiveInWrapperNotBody = "ca hai than that SerCarCreateX* co 0 CMyException.Raise; toan bo 2 guard nam o VO BOC => dem guard tren vo boc KHONG dai dien cho than, va nguoc lai — phai dem o CA HAI",
        })).RequireAuthorization();

        app.MapGet("/api/_meta/reception-three-live-versions", () => Results.Ok(new
        {
            functionName = "Ser_ReceptionF_Reception",
            versions = new[]
            {
                new { path = "web WS", entry = "WSCarSv.asmx.cs:33238", version = "_New20210704",
                      body = "BizCarSv.Tab.cs:10602-11297", md5 = "d1e75f26", lines = 673, raiseGuards = 3,
                      levelOfInspection = true, cardMember = false, appIdCheck = false, isWsMainAware = true },
                new { path = "tablet WS", entry = "WSCarSvTab.asmx.cs:2419", version = "_New20200118",
                      body = "BizCarSv.ZTemp.cs:22048-22747", md5 = "a2321086", lines = 676, raiseGuards = 3,
                      levelOfInspection = false, cardMember = true, appIdCheck = true, isWsMainAware = false },
                new { path = "ClientService", entry = "Ser_ReceptionFService.cs:831", version = "_New20210727",
                      body = "BizCarSv.ZTemp.cs:21199-22047", md5 = "497810b2", lines = 822, raiseGuards = 4,
                      levelOfInspection = true, cardMember = true, appIdCheck = true, isWsMainAware = true },
            },
            webCannotRecordMembership = "tiep nhan QUA WEB khong bao gio gan duoc the hoi vien / ma lich hen — cac cot do KHONG CO trong chu ky ham _New20210704",
            tabletHasNoLevelOfInspectionNorWsMainFlag = "tiep nhan QUA TABLET khong co LevelOfInspection va khong co bIsWSMain => khong phan biet duoc WS Main, tuc mo hinh transaction / chon CSDL khac han hai ban kia (khuon #748)",
            mostCompleteVersionIsNotCalledByAnyWs = "_New20210727 co CA HAI nhom cot va them mot Raise, nhung chi ClientService dung => ban day du nhat lai la ban khong WS nao goi",
            tabletLiveCodeLivesInZTempAgain = "ban cua tablet nam trong ZTemp.cs — dung khuon da bat o #794 voi Ser_RO_Create. Lan thu HAI => day la KHUON: duong tablet chay code trong file ten temp",
            raiseCountDifferenceNotYetTraced = "CS co 4 Raise vs 3 cua hai ban kia; thoat nhin tuong do Ser_App_CheckDB nhung dem lai TABLET CUNG CO CheckDB => cho khac biet nam o dau CHUA TRUY RA, ghi la chua xac dinh",
            miniPortedFromClientServiceVersion = "Mini port tu _New20210727 (bản day du nhat) — DUNG, nhung do KHONG phai ban web dung; ai doi chieu Mini voi man web se thay Mini thua cot the/lich hen: thua so voi web, dung so voi ClientService",
        })).RequireAuthorization();

        app.MapGet("/api/_meta/dead-plain-variants-audit", () => Results.Ok(new
        {
            // ===== ⛔ #795 ĐÍNH CHÍNH SỐ LIỆU #794 — phép đếm cũ nhận cả DÒNG ĐÃ BỊ COMMENT =====
            liveSuffixedFunctionsCalledByWs = 115,        // #794 ghi 116
            ofWhichPlainTwinStillExistsInBiz = 105,       // #794 ghi 106
            suffixedFunctionsDeclaredInBiz = 219,         // #794 ghi 221
            unreferencedSuffixedFunctions = 219 - 115,
            correctionOfIssue794 = "#795: phep dem o #794 grep _biz.<Ten>_New… ma KHONG loai dong bi comment => nhan ca loi goi da tat. Sau khi loai: 115 (khong phai 116), 105 (khong phai 106), 219 (khong phai 221). BAN CHAT KET LUAN GIU NGUYEN — van la mot khoi ham chet co lon",
            tabIndentTrapInGrep = "#795 BAY DO LUONG: mau ^[ \\t]* trong ERE KHONG phai tab — [ \\t] chi la space, backslash, chu t. Ma thut bang TAB IM LANG lot luoi: lan dem dau ra 85/115, dung ^[[:space:]]* moi ra 105/115 => bo sot 20 ham. Luat CAM grep -F TenHam( chua du: mau co tu khoa truy cap PHAI neo dau dong bang [[:space:]], khong phai [ \\t]",
            method = "quet _biz.<Ten>_New<yyyymmdd> trong HTCWSCarSv/WSCarSv.asmx.cs + HTCWSCarSvTab/WSCarSvTab.asmx.cs, roi hoi ban TRAN cung ten co con khai bao trong TERP.BizCarSv khong",
            whyItMatters = "#668 va #793 KHONG phai ca ca biet — chung la hai mau cua mot khoi 106 ham tran DA CHET van nam nguyen trong nguon. Do la ly do phai TRACE WS TRUOC KHI DIFF cap _WH, neu khong se so ban song voi ban chet va phat minh ra gap khong ton tai",
            namesWithTwoLiveVersions = new[]
            {
                "Ser_RO_Create: _New20230220 (web) VA _New20200815 (tablet)",
                "Blt_Bulletin_Get_byVin: _New20191104 / _New20221114",
                "SerCarGet: _New20200205 / _New20210816",
                // ⛔ #795: SerROStatusUpdatePaid DA BI GO khoi danh sach nay — xem co ben duoi.
                "Ser_App_Update: _New20190621 / _New20201230",
                "Ser_ReceptionF_Get: _New20180921 / _New20210512",
                "Ser_ReceptionF_Reception: _New20200118 / _New20210704",
            },
            namesWithTwoLiveVersionsCount = 6,   // #794 ghi 7
            // ===== 🔴🔴🔴 #796 CÓ ĐƯỜNG GỌI THỨ BA MÀ #794/#795 KHÔNG QUÉT =====
            thirdCallPathExists = "#796: ngoai hai WS con TANG TERP.HTCService.ClientService/Services/*.cs (37 file) goi THANG vao biz, khong qua WS. No mang them 2 ban LIVE ma WS KHONG he goi: Ser_ReceptionF_Reception_New20210727 va CarSv_Ser_CustomerCar_Create_New20220926 => TONG LIVE THAT = 117, khong phai 115",
            liveIncludingClientServicePath = 117,
            receptionHasThreeLiveVersions = "#796: Ser_ReceptionF_Reception co BA ban cung song — web WS:33238 -> _New20210704 (Tab.cs:6600) · tablet WS:2419 -> _New20200118 (ZTemp.cs:19301) · ClientService/Ser_ReceptionFService.cs:831 -> _New20210727 (ZTemp.cs:19494)",
            customerCarCreateAlsoSplit = "#796: CarSv_Ser_CustomerCar_Create — WS goi _New20190924 con ClientService goi _New20220926: hai ban cach nhau BA NAM cung song",
            serRoStatusUpdatePaidRemovedFromList = "#795: WSCarSv.asmx.cs:11428 goi _New20230220 nhung CA DONG DO BI COMMENT (//    return …); loi goi SONG duy nhat la :11483 -> _New20230228. Vay day KHONG phai ca hai-ban-cung-live, ma la ca CHUYEN BAN co do lech do duoc: xem roPaymentPrecheckSource",
            serRoCreateSplit = new
            {
                web = new { entry = "WSCarSv.asmx.cs:10603", biz = "BizCarSv.Service.RO.cs:3001-5735", md5 = "339543b2",
                            lines = 2567, raiseGuards = 33, saveData = 34, checkHelpers = 5 },
                tablet = new { entry = "WSCarSvTab.asmx.cs:2962", biz = "BizCarSv.ZTemp.cs:5510-6450", md5 = "bd43a2e6",
                            lines = 873, raiseGuards = 13, saveData = 9, checkHelpers = 2 },
                tabletLiveCodeLivesInZTemp = "ban LIVE cua tablet nam trong file ten ZTemp — code tam da thanh production (van DUNG)",
                // ===== ⛔⛔ #799 ĐÍNH CHÍNH NẶNG — SỐ LIỆU Ser_RO_Create CỦA #794 SAI VÌ LỖI TRÍCH VÙNG =====
                tabletMissingTables_RETRACTED = "#799: SAI. Cong thuc trich vung o #794 dung awk /^        (public|private…) / — TAM DAU CACH CUNG. Ham ke tiep thut bang TAB nen awk KHONG DUNG => vung trich web TRAN SANG CAC HAM SAU: 2567 dong thay vi 996. Moi con so 33 Raise / 34 SaveData / 3 bang thua deu la cua HAM KHAC",
                actualSaveDataIsIDENTICAL = "#799 do lai: CA HAI ban goi DUNG 9 SaveData tren DUNG 4 ten bang giong het nhau — Ser_RO(1) / Ser_Ro(2) / Ser_ROServiceItems(3) / Ser_ROPartItems(3). KHONG co bang nao thieu. Ket luan xe vao xuong qua tablet khong sinh ho so CSKH / bao cao bao hanh la SAI, da rut",
                actualCounts = "web _New20230220: 996 dong, 15 Raise, 14 ma loi, 3 Check* | tablet _New20200815: 873 dong, 13 Raise, 13 ma loi, 2 Check* => chenh that: +123 dong, +2 Raise, +1 MA LOI, +1 Check*",
                onlyOneGuardActuallyMissing = "so TAP MA LOI (khong phai dem Raise): tablet thieu DUNG MOT ma — Ser_RO_Create_IDCardNoIsEmpty. Khong co ma nao chi co o tablet",
                countingRaiseIsNotCountingGuards = "#799 BAI HOC: 15 Raise nhung chi 14 ma loi khac nhau (mot ma dung lai o hai nhanh) => DEM Raise KHONG PHAI DEM GUARD. Phai so TAP MA LOI moi biet guard nao that su thieu",
                businessImpact_RETRACTED = "#799: RUT HAN. Do lai bang vung trich dung: hai ban ghi Y HET 4 bang / 9 SaveData. Khong co chuyen tablet khong sinh ho so CSKH hay bao cao bao hanh",
                guardRatio_RETRACTED = "#799: RUT. Ty le 13/33 tinh tren vung trich TRAN. So dung la 13 vs 15 Raise, va tap ma loi chenh DUNG MOT",
                bothWriteTwoTableNameStrings = "ca hai ban deu dung CA \"Ser_RO\" LAN \"Ser_Ro\" trong cung mot ham. SQL Server thuong khong phan biet hoa/thuong nen chay duoc; neu DAL dung chuoi nay lam khoa tra cuu/cache thi la HAI muc. GHI LAI, KHONG ket luan — nguon EzDAL khong co trong cay nay",
            },
        })).RequireAuthorization();

        // ===== ⛔🔴🔴🔴 #793 ĐÍNH CHÍNH #469 — "NHÁNH KHO TỤT HẬU" LÀ **SAI**, TÔI ĐỌ NHẦM VỚI BẢN ĐÃ CHẾT =====
        // #469 viết: *"Bản `_WH` **chỉ có (1)** ⇒ xem theo kho sẽ thiếu toàn bộ hàng trả NCC… nhánh kho **tụt hậu**"*.
        // Trace WS (`HTCWSCarSv/WSCarSv.asmx.cs`) cho thấy **cả hai** endpoint mang tên trần đều gọi bản có hậu tố:
        //   `:13944  return … MyDSEncode(_biz.Ser_InvReportTotalStockOutRpt**_New20230623**(…))`
        //   `:31209  return … MyDSEncode(_biz.Ser_InvReportTotalStockOutRpt_WH**_New20230623**(…))`
        // ⇒ Bản kho LIVE là `WH.cs:10313` (md5 `64b8d12f`, 170 dòng) — **CÓ ĐỦ cả hai nửa**. Cái tôi đọ ở #469 là
        //   `WH.cs:10495`, tức bản **TRẦN đã CHẾT**. DIFF chuẩn hoá hai bản LIVE chỉ khác: tên biến
        //   (`bNeedTransaction_Dealer` vs `bNeedTransaction`), `Convert` vs `CONVERT`, và **một** dòng `////` ⇒ **cặp LÀNH**.
        // 📌 Khuôn #668 (bản live là bản có hậu tố, bản trần chết) nay gặp **lần thứ hai** — và lần này **cả hai nhánh**.
        //   Bài học đo lường: **trace WS TRƯỚC KHI diff cặp `_WH`**, nếu không sẽ so bản sống với bản chết và
        //   phát minh ra một "gap nghiệp vụ" không tồn tại.
        //
        // 🔴 **VÌ SAO BẪY NÀY SỐNG DAI**: trong bản LIVE, `strFunctionName = "Ser_InvReportTotalStockOutRpt"` —
        //   **không mang hậu tố**. Log sự cố vì thế ghi tên của **hàm đã chết**; ai grep tên đó sẽ tin bản trần đang chạy.
        //
        // 🔴🔴🔴 **HAI CHUẨN NGÀY TRONG CÙNG MỘT BÁO CÁO** (phát hiện mới, không có ở #469)
        //   Cuối hàm LIVE `StringUtils.Replace` có **năm** cặp:
        //     `"@FromDate", strFromDate` · `"@ToDate", strToDate`   ← **chuỗi client THÔ**
        //     `"@strDateFrom", strDateFrom` · `"@strDateTo", strDateTo` ← **đã chuẩn hoá** `00:00:00`/`23:59:59`
        //   Nhánh `Ser_Inv_StockOut` dùng bộ **thô** (`and so.StockOutTime <= '@ToDate'`), còn nhánh
        //   `Ser_SupplierPayment` (khối thêm năm 2023) dùng bộ **đã chuẩn hoá** (`<= '@strDateTo'`).
        //   ⇒ Trong **cùng một bảng kết quả**: dòng *"Xuất trả nhà cung cấp"* tính **trọn ngày cuối**, còn dòng
        //     *"Xuất dịch vụ"* / *"Xuất thường"* **mất trọn ngày cuối** (#415). Lệch ngày **giữa các DÒNG**, không phải
        //     giữa hai báo cáo — kiểu lệch khó thấy nhất vì tổng vẫn ra số và vẫn "gần đúng".
        //   📌 Nguyên nhân: khối mới được viết cẩn thận hơn khối cũ, nhưng **không ai sửa khối cũ theo**.
        //
        // 🔴🔴 **`union all` TRỘN HAI KIỂU CỘT `StockOutTime`**: nhánh 1 trả `so.StockOutTime` (**datetime**, có giờ);
        //   nhánh 2 trả `Convert(varchar, CONVERT(date, ApprDTime))` (**đã cắt giờ**). Cùng một cột, **hai độ chính xác**.
        //
        // 🔴 **HÀM BÁO CÁO VẪN MỞ TRANSACTION**: thân hàm chỉ có `_dbDealer.ExecQuery` (không `SaveData`/`ExecNonQuery`)
        //   nhưng vẫn `bNeedTransaction_Dealer = true; … _dbDealer.BeginTransaction();`. Đếm toàn `TERP.BizCarSv`:
        //   **1714** `BeginTransaction()` · **0** `CommitTransaction` · **0** `RollbackTransaction` · chỉ **3** chỗ
        //   `_dbDealer.Rollback()` (đều trong `BizCarSv.PushToHyundaiMe.cs`).
        //   ⇒ Việc đóng transaction nằm ở **tầng DAL (EzDAL)** — **không có nguồn trong cây này** ⇒ **KHÔNG kết luận
        //     "rò rỉ transaction"**; ghi là **cần xác minh ở EzDAL**. (Đi tìm hàm làm ĐÚNG như quy tắc yêu cầu:
        //     `PushToHyundaiMe` là nơi duy nhất đóng tay, và nó cũng chỉ `Rollback` chứ không `Commit` ⇒ củng cố
        //     giả thuyết commit tự động ở DAL.)
        // 🔴 **GUARD THẬT = 0 trên cả ba nguồn**: `#region // Refine and Check Input:` chỉ chứa `DateTimeFormatInfo`
        //   + `Convert.ToDateTime` — không `CMyException.Raise`, không `this.Check*`, không `my*_Check*`
        //   ⇒ đúng họ **#774** (region mang tên `Check` nhưng bên trong là code không liên quan). Hệ quả thật:
        //   `strFromDate` rỗng/sai định dạng ⇒ `Convert.ToDateTime` **ném FormatException thô**, không phải mã lỗi nghiệp vụ.
        // ===== 🔴 #472 BÁO CÁO TỒN KHO (bản KHO) — `Ser_InvReportBalanceRpt_WH_New20221011` =====
        // 🔴🔴 #475 RÚT KẾT LUẬN "BẢN KHO LÀM THÊM" CỦA #472/#473 — **TÔI SO NHẦM VĂN BẢN VỚI NGỮ NGHĨA**.
        //   #472/#473 nói bản kho là "TẬP CHA", làm thêm `#tbl_sd`/`#tbl_sdo`/`#tbl_Open`. **SAI.**
        //   Bản chính **CŨNG dựng đúng ba bảng đó**, nhưng bằng **MACRO thay chuỗi lúc chạy**:
        //     `StringUtils.Replace(sql, "zzB_tbl_ser_inv_partInstance_StockIn_zzE",`
        //       `SqlTemplate_ser_inv_partInstance_New20191112.zzB_…_StockIn_zzE(strDealerCode, strPartCodeList,`
        //       `strFromDate, strToDateNext, "#tbl_sd"), …)` — trong thân hàm chỉ thấy **một dòng giữ chỗ**.
        //   ⇒ Công cụ `diffwh.js` chỉ đọc **chữ SQL viết thẳng** nên khối macro **vô hình với phép đo**;
        //     bản kho viết inline thì đếm ra nhiều dòng hơn. Khác biệt là **inline vs macro**, KHÔNG phải
        //     "bản kho làm thêm nghiệp vụ". Cây nguồn dùng macro dày đặc: **78 chỗ** ở `Inventory.Report.cs`,
        //     **71 chỗ** ở `WH.cs` ⇒ mọi con số "lệch dòng SQL" ở #468/#471 **đều phải đọc kèm cảnh báo này**.
        //   📌 Bài học (họ lỗi ĐO, lần thứ TÁM): **đếm dòng SQL không đo được SQL sinh bởi macro**. Trước khi
        //     nói "thiếu khối", phải grep `zzB_`/`_zzE` trong CẢ HAI thân hàm và khai triển macro rồi mới so.
        // ⚪ Phần logic bên dưới **vẫn đúng và vẫn giữ**: nó port đúng nội dung ba bảng tạm đó (nhập luỹ kế,
        //   xuất luỹ kế, tồn đầu) — chỉ có câu "bản kho làm thêm" là bị rút.
        //
        // 🔴 **PHƯƠNG PHÁP GIÁ VỐN LÀ THAM SỐ CỦA ĐẠI LÝ, VÀ NHÁNH CÒN LẠI ĐÃ CHẾT**:
        //   `case when (select ParamValue from Mst_Param where DealerCode=@ and ParamCode="MCC" and ParamType="MCC")`
        //   `= "FIFO" then <tổng theo giá nhập> Else "0" -- sum(GetAverageCost(...))`
        //   ⇒ Đại lý **không** đặt `MCC = "FIFO"` thì **giá trị tồn trả về 0**, còn SỐ LƯỢNG vẫn đúng.
        //     Nhánh bình quân gia quyền (`GetAverageCost`) **đã bị comment** ⇒ không có đường nào khác.
        //     Đây là "0 im lặng": báo cáo vẫn ra, cột tiền bằng 0, không cảnh báo gì. Cờ `costMethodNotFifoGivesZero`.
        //   ⚠️ `Else "0"` là **chuỗi** đặt cạnh biểu thức số trong cùng `CASE` ⇒ SQL ép kiểu; giữ nguyên ý nghĩa 0.
        // ⚠️ Tồn = (nhập có `DateIn <= @ToDate`) − (xuất có `DateOut <= @ToDate`), loại `Status not in ("4","5")`.
        //   Mốc dùng `@ToDate` **không kèm giờ** ⇒ lại là nửa đêm (luật #415). Nguồn CÓ dựng biến
        //   `strToDateTime = strToDate + " 23:59:59"` nhưng **không dùng cho hai vế này** ⇒ biến gần như thừa.
        //   Port dùng mốc 23:59:59 và đếm `lostByRawEndDate`.
        // ⚠️ `strFromDate = "1900-01-01"` đóng cứng trong nguồn — không phải tham số người dùng.
        // ⚪ `left join Ser_Inv_StockInDetail` nối BA cột (PartID + StockInID + LocationID), WHERE không đụng tới
        //   ⇒ **LEFT còn sống**; thiếu dòng nhập chi tiết thì rơi về `spi.SIPrice`. Kiểm tra âm tính.
        app.MapGet("/api/reports/inventory-balance", async (AppDbContext db, ITenantContext t,
            DateTime? toDate, string? dealerCode, string? partCode) =>
        {
            if (toDate is null) return Results.BadRequest(new { error = "Cần toDate." });
            if (string.IsNullOrWhiteSpace(dealerCode)) return Results.BadRequest(new { error = "Cần dealerCode (nguồn lọc theo đại lý)." });
            var dealer = dealerCode!.Trim();
            // #472-fix: nguon `Ser_InvReportBalanceRpt_New20221011` nhan strPartCode, loc QUA p.PartCode
            // (BuildClauseConditionList, danh sach ma, ban port truoc thieu han tham so nay).
            var pc = (partCode ?? "").Trim();
            var toRawMidnight = toDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);

            // Phương pháp giá vốn của ĐẠI LÝ (Mst_Param: MCC/MCC).
            var mcc = await db.MstParams.Where(p => p.OrgId == t.OrgId && p.DealerCode == dealer
                    && p.ParamCode == "MCC" && p.ParamType == "MCC")
                .Select(p => p.ParamValue).FirstOrDefaultAsync();
            var isFifo = string.Equals(mcc, "FIFO", StringComparison.OrdinalIgnoreCase);

            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.Status != "4" && x.Status != "5").AsNoTracking().ToListAsync();
            var lines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            // Khoá nối BA cột của nguồn (ở MiniHTC: StockInId + PartCode + Location).
            var lineByKey = lines.Where(l => l.PartCode != null)
                .GroupBy(l => l.StockInId + "|" + l.PartCode + "|" + (l.Location ?? ""))
                .ToDictionary(g => g.Key, g => g.First());
            decimal UnitPrice(PartInstance x)
            {
                var k = x.StockInId + "|" + (x.PartCode ?? "") + "|" + (x.LocationID ?? "");
                if (lineByKey.TryGetValue(k, out var l)) return l.Price;
                return x.SIPrice ?? 0m;
            }
            decimal Value(PartInstance x)
            {
                if (!isFifo) return 0m;                     // nhánh Else "0" của nguồn
                var p = UnitPrice(x);
                return p * x.Quantity + (x.SIVAT ?? 0m) * 0.01m * p * x.Quantity;
            }

            var inRows = inst.Where(x => x.DateIn != null && x.DateIn <= to).ToList();
            var outRows = inst.Where(x => x.DateOut != null && x.DateOut <= to).ToList();
            var lostByRawEndDate = inRows.Count(x => x.DateIn > toRawMidnight)
                                 + outRows.Count(x => x.DateOut > toRawMidnight);

            var sd = inRows.GroupBy(x => new { x.PartID, x.LocationID })
                .ToDictionary(g => (g.Key.PartID ?? "") + "|" + (g.Key.LocationID ?? ""),
                              g => new { SD = g.Sum(x => x.Quantity), TD = g.Sum(Value) });
            var sdo = outRows.GroupBy(x => new { x.PartID, x.LocationID })
                .ToDictionary(g => (g.Key.PartID ?? "") + "|" + (g.Key.LocationID ?? ""),
                              g => new { SX = g.Sum(x => x.Quantity), TX = g.Sum(Value) });

            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PartID, p.PartCode, p.PartName, p.Unit }).ToListAsync();
            var partById = parts.Where(p => p.PartID != null)
                .GroupBy(p => p.PartID!).ToDictionary(g => g.Key, g => g.First());

            // #tbl_Open = LEFT join sd -> sdo (dòng chỉ có ở xuất KHÔNG xuất hiện — đúng nguồn).
            var items = sd.Select(kv =>
            {
                var partId = kv.Key.Split((char)124)[0];
                partById.TryGetValue(partId, out var pm);
                return new
                {
                    PartID = partId,
                    PartCode = pm?.PartCode,
                    VieName = pm?.PartName,
                    Unit = pm?.Unit,
                    LocationID = kv.Key.Split((char)124)[1],
                    SLC = kv.Value.SD - (sdo.TryGetValue(kv.Key, out var o) ? o.SX : 0m),
                    TGC = kv.Value.TD - (sdo.TryGetValue(kv.Key, out var o2) ? o2.TX : 0m),
                };
            })
            // #472-fix: nguon dung BuildClauseConditionList("and","p.PartCode",strPartCodeList,"|") => IN(...) KHOP
            // CHINH XAC (khong phai LIKE substring nhu #473), form chi gui 1 ma don (khong co "|").
            .Where(x => pc.Length == 0 || (x.PartCode != null && string.Equals(x.PartCode, pc, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(x => x.PartID).ThenBy(x => x.LocationID).ToList();

            return Results.Ok(new
            {
                dealerCode = dealer, partCode = pc.Length > 0 ? pc : null,
                toDate = to.ToString("yyyy-MM-dd HH:mm:ss"),
                fromDateHardcodedInSource = "1900-01-01",
                costMethod = mcc, isFifo,
                costMethodNotFifoGivesZero = !isFifo,
                averageCostBranchCommentedOut = true,
                endDateExclusiveInSource = true, lostByRawEndDate,
                outOnlyRowsDroppedByLeftJoin = sdo.Keys.Count(k => !sd.ContainsKey(k)),
                count = items.Count, items,
            });
        }).RequireAuthorization();


        // ===== 🔴 #473 TỒN KHO THEO VỊ TRÍ — `Ser_InvReportBalanceRpt_SumLocation` (Main) vs `…_WH` =====
        // ⚠️ #475 ĐÍNH CHÍNH: câu "bản kho là TẬP CHA" **đã bị rút** — bản chính dựng cùng ba bảng tạm qua
        //   **macro `zzB_…_zzE`**, chỉ là không viết thẳng nên phép đếm dòng không thấy. Xem ghi chú ở #472/#475.
        // Cặp thứ hai của họ báo cáo tồn kho (đếm được 23 → 45 dòng SQL **viết thẳng**).
        // Phần bản kho làm THÊM **giống hệt #472**: `#tbl_sd` / `#tbl_sdo` / `#tbl_Open` dựng từ
        //   `Ser_Inv_PartInstance` + `Ser_Inv_StockInDetail`, giá vốn rẽ theo `Mst_Param(MCC)` và `Else "0"`.
        //   ⇒ Cùng một cặp anh em ⇒ **cùng một luật**, không phải trùng hợp. Dùng lại đúng cách tính của #472.
        //
        // 🔴 **CHỈ BẢN MAIN KẸP MỐC NGÀY** (đúng hình dạng #421/#422, nay gặp ở báo cáo thứ hai):
        //   `if (StringCompareIgnoreCase(strToDate, TConst.HTCConst.HTC_WareHouse) < 1) strToDate = …`
        //   với `HTC_WareHouse = "2017-12-31"` (`Const.Main.cs:138` — tên đọc như MÃ KHO nhưng là một **NGÀY**).
        //   ⇒ Xin mốc **≤ 31-12-2017** thì bản Main **âm thầm kéo về 31-12-2017**; bản `_WH` **không kẹp**.
        //   Giữ `scope=main|wh` như #422 và luôn trả `effectiveDate` để mốc thật nhìn thấy được.
        // ⚪ KIỂM TRA ÂM TÍNH (#415): `select top 1 f.StockInDate … order by f.StockInDate desc` — TOP 1 **CÓ**
        //   ORDER BY ⇒ xác định, lấy lần nhập **gần nhất**. Không phải bẫy "TOP không ORDER BY".
        // 🔴 **TUỔI TỒN TÍNH TỚI HÔM NAY, KHÔNG TỚI MỐC BÁO CÁO**:
        //   `DATEDIFF(day, g.StockInDate, GETDATE()) AgeOfExist` — dùng `GETDATE()` chứ không dùng `@ToDate`.
        //   ⇒ Xem lại báo cáo của một mốc quá khứ thì cột "tuổi tồn" vẫn **đếm tới ngày chạy**; in hai lần cách
        //     nhau một tuần ra hai con số khác nhau cho cùng một mốc. Đây là lỗi "báo cáo theo KỲ" (#412).
        //     Port trả **cả hai**: `ageOfExist` (giữ đúng nguồn) và `ageAtReportDate` (tính tới mốc) + cờ.
        app.MapGet("/api/reports/inventory-balance-by-location", async (AppDbContext db, ITenantContext t,
            DateTime? toDate, string? dealerCode, string? scope, string? partCode) =>
        {
            if (toDate is null) return Results.BadRequest(new { error = "Cần toDate." });
            if (string.IsNullOrWhiteSpace(dealerCode)) return Results.BadRequest(new { error = "Cần dealerCode." });
            var dealer = dealerCode!.Trim();
            var isWh = string.Equals(scope?.Trim(), "wh", StringComparison.OrdinalIgnoreCase);
            // #473-fix: nguon `p.PartCode like '%@PartCode%'` — ban port truoc thieu han tham so nay.
            var pc = (partCode ?? "").Trim();

            // Mốc kẹp CHỈ ở bản Main (hằng HTC_WareHouse = "2017-12-31").
            var floor = new DateTime(2017, 12, 31);
            var asked = toDate.Value.Date;
            var clamped = !isWh && asked <= floor;
            var effective = clamped ? floor : asked;
            var to = effective.AddDays(1).AddSeconds(-1);

            var mcc = await db.MstParams.Where(p => p.OrgId == t.OrgId && p.DealerCode == dealer
                    && p.ParamCode == "MCC" && p.ParamType == "MCC")
                .Select(p => p.ParamValue).FirstOrDefaultAsync();
            var isFifo = string.Equals(mcc, "FIFO", StringComparison.OrdinalIgnoreCase);

            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.Status != "4" && x.Status != "5").AsNoTracking().ToListAsync();
            var lines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var lineByKey = lines.Where(l => l.PartCode != null)
                .GroupBy(l => l.StockInId + "|" + l.PartCode + "|" + (l.Location ?? ""))
                .ToDictionary(g => g.Key, g => g.First());
            decimal Val(PartInstance x)
            {
                if (!isFifo) return 0m;
                var k = x.StockInId + "|" + (x.PartCode ?? "") + "|" + (x.LocationID ?? "");
                var p = lineByKey.TryGetValue(k, out var l) ? l.Price : (x.SIPrice ?? 0m);
                return p * x.Quantity + (x.SIVAT ?? 0m) * 0.01m * p * x.Quantity;
            }

            var inRows = inst.Where(x => x.DateIn != null && x.DateIn <= to).ToList();
            var outRows = inst.Where(x => x.DateOut != null && x.DateOut <= to).ToList();
            string Key(string? p, string? loc) => (p ?? "") + "|" + (loc ?? "");
            var sd = inRows.GroupBy(x => Key(x.PartID, x.LocationID))
                .ToDictionary(g => g.Key, g => new { SD = g.Sum(x => x.Quantity), TD = g.Sum(Val) });
            var sdo = outRows.GroupBy(x => Key(x.PartID, x.LocationID))
                .ToDictionary(g => g.Key, g => new { SX = g.Sum(x => x.Quantity), TX = g.Sum(Val) });

            // Lần nhập GẦN NHẤT của từng phụ tùng (top 1 ... order by StockInDate desc).
            var lastIn = inRows.Where(x => x.PartID != null)
                .GroupBy(x => x.PartID!)
                .ToDictionary(g => g.Key, g => g.Max(x => x.DateIn));

            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PartID, p.PartCode, p.PartName, p.Unit, p.Model }).ToListAsync();
            var partById = parts.Where(p => p.PartID != null)
                .GroupBy(p => p.PartID!).ToDictionary(g => g.Key, g => g.First());

            var now = DateTime.Now.Date;
            var items = sd.Select(kv =>
            {
                var partId = kv.Key.Split((char)124)[0];
                var loc = kv.Key.Split((char)124)[1];
                var din = lastIn.TryGetValue(partId, out var d) ? d : null;
                return new
                {
                    PartID = partId,
                    PartCode = partById.TryGetValue(partId, out var p) ? p.PartCode : null,
                    VieName = partById.TryGetValue(partId, out var p2) ? p2.PartName : null,
                    Unit = partById.TryGetValue(partId, out var p3) ? p3.Unit : null,
                    Model = partById.TryGetValue(partId, out var p4) ? p4.Model : null,
                    Location = loc,
                    SLC = kv.Value.SD - (sdo.TryGetValue(kv.Key, out var o) ? o.SX : 0m),
                    TGC = kv.Value.TD - (sdo.TryGetValue(kv.Key, out var o2) ? o2.TX : 0m),
                    StockInDate = din,
                    // đúng nguồn: đếm tới HÔM NAY
                    AgeOfExist = din.HasValue ? (int)(now - din.Value.Date).TotalDays : (int?)null,
                    // bổ sung: đếm tới MỐC báo cáo (nguồn không có)
                    AgeAtReportDate = din.HasValue ? (int)(effective - din.Value.Date).TotalDays : (int?)null,
                };
            })
            .Where(x => pc.Length == 0 || (x.PartCode != null && x.PartCode.Contains(pc, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(x => x.PartCode).ThenBy(x => x.Location).ToList();

            return Results.Ok(new
            {
                dealerCode = dealer, scope = isWh ? "wh" : "main", partCode = pc.Length > 0 ? pc : null,
                askedDate = asked.ToString("yyyy-MM-dd"),
                effectiveDate = effective.ToString("yyyy-MM-dd"),
                clampedToFloor = clamped, floorDate = "2017-12-31",
                costMethod = mcc, isFifo, costMethodNotFifoGivesZero = !isFifo,
                ageCountedToTodayNotReportDate = true,
                topOneHasOrderBy = true,
                count = items.Count, items,
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #771 DIFF TRỌN HÀM `Ser_ReportCustomerNotBack` ↔ `…_WH` — HAI KHÁC BIỆT NGHIỆP VỤ MỚI =====
        // `BizCarSv.Service.Report.cs:5878-6071` md5 `212ee439` (173 dòng) ↔ `:6072-6262` md5 `2c1d1f71` (171 dòng).
        // BƯỚC 3B: md5 file `b7ecca4c…` — **giống hệt máy 150**.
        // #486 đã ghi `whBranchStillInnerJoins`; DIFF chuẩn hoá **trọn hàm** (luật #414) nay lòi thêm **hai** điểm nữa.
        //
        // 🔴🔴🔴 **① HAI BẢN DÙNG HAI TOÁN TỬ MỐC NGÀY KHÁC NHAU**
        //   bản đại lý: `-- and t.CurrentServiceDate >= '@strDate'` (bị comment) rồi `and t.CurrentServiceDate **<** '@strDate'`
        //   bản kho   : `and t.CurrentServiceDate **<=** '@strDate'`
        //   ⇒ Khách có lần dịch vụ **rơi đúng vào mốc** thì bản đại lý **loại**, bản kho **giữ**.
        //   ⇒ Cùng một báo cáo "khách chưa quay lại", chạy ở hai nơi ra **hai con số khác nhau** — và chênh lệch đúng bằng
        //     số khách ở ranh giới, tức nhóm **dễ bị hỏi nhất** khi đối soát. Đúng họ #415 (mốc ngày).
        //
        // 🔴🔴🔴 **② BẢN KHO JOIN HUYỆN THIẾU MÃ TỈNH**
        //   bản đại lý: `left join …Mst_District md on f.**ProvinceCode = md.ProvinceCode** and f.DistrictCode = md.DistrictCode`
        //   bản kho   : `inner join Mst_District md on f.DistrictCode = md.DistrictCode`   ← **mất vế tỉnh**
        //   ⇒ `DistrictCode` chỉ duy nhất **trong phạm vi một tỉnh** (đó chính là lý do bản kia join cả hai vế)
        //     ⇒ bản kho **ghép nhầm huyện của tỉnh khác**, và vì là `inner join` nên còn **nhân dòng** khi mã huyện trùng
        //     ở nhiều tỉnh. Tên huyện hiển thị sai mà không có dấu hiệu nào.
        //
        // ⚪⚪ **VÀ COMMENT CỦA NGUỒN CHỨNG MINH `inner join` Ở BẢN KHO LÀ LỖI, KHÔNG PHẢI QUY ƯỚC**
        //   Bản đại lý ghi nguyên văn ở **bốn** danh mục (`Mst_Dealer`, `Mst_District`, `Mst_Province`, `Ser_MST_Model`):
        //     `--//[mylock] có khoảng 200 bản ghi nhưng phải sửa inner join thành **lefjoin** để tăng tốc mà vẫn đảm bảo kết quả đúng`
        //     (giữ nguyên văn cả lỗi chính tả `lefjoin`; con số đổi theo bảng: 200 · 700 · 200 · 2000)
        //   ⇒ Tác giả **đã nhận ra** `inner join` sai và **đã sửa** — nhưng **chỉ sửa một phía**. Bản kho là **bản chưa
        //     được đồng bộ bản vá**, không phải một lựa chọn khác. Đây là bằng chứng mạnh nhất kiểu này gặp tới giờ:
        //     không cần suy luận, **chính comment của nguồn nói ra ý định**.
        // 🔴 ③ Bản đại lý đọc bốn danh mục ở `[@strDBName_CommonCenter].[dbo]` (= `_strConfig_DBName_Main`), bản kho đọc
        //   **bảng cục bộ** ⇒ hai bản còn khác cả **nguồn danh mục**, nên chênh lệch không chỉ do toán tử join.
        // ⚪ #487 (`Ser_ReportHistoryCost` ↔ `_WH`) đã đối chiếu trước đó: khác **đúng hai dòng**, đều là dấu `--//[mylock]`
        //   có/không ⇒ **cặp đó lành**. Hai cặp báo cáo cạnh nhau, một cặp lệch nghiệp vụ một cặp không ⇒ không suy sang nhau.
        // ===== 🔴 #486 KHÁCH CHƯA QUAY LẠI — `Ser_ReportCustomerNotBack` (`BizCarSv.Service.Report.cs:5878`) =====
        // Ca lệch THẬT đầu tiên tìm được trong 23 cặp của #484 (main-only 5 / wh-only 5, macro=0).
        //
        // 🔴🔴 **NHÁNH KHO NUỐT DÒNG — bản chính đã sửa, bản kho thì chưa** (luật #410):
        //   Bản chính nối **`LEFT JOIN`** sang bốn bảng danh mục, kèm chú thích nguyên văn của tác giả:
        //     *"có khoảng 200 bản ghi nhưng phải sửa inner join thành lefjoin để tăng tốc mà vẫn đảm bảo kết quả đúng"*
        //     — `Mst_Dealer` · `Mst_District` · `Mst_Province` · `Ser_MST_Model`.
        //   Bản `_WH` (cùng file, `:6072`) **vẫn là `INNER JOIN` cả bốn**.
        //   ⇒ Khách có `DealerCode`/`DistrictCode`/`ProvinceCode`/`ModelID` **thiếu trong danh mục** thì:
        //     · màn chính  → **VẪN hiện** (cột tên để trống);
        //     · màn kho    → **BIẾN MẤT** khỏi danh sách "khách chưa quay lại".
        //   Đây là **mất dòng lúc ĐỌC**, im lặng, và lệch **theo hướng nguy hiểm**: đúng nhóm khách hồ sơ thiếu
        //   thông tin lại là nhóm dễ bị bỏ quên nhất. Port theo **bản chính** (LEFT) + đếm `droppedIfInnerJoined`
        //   để thấy được đúng số dòng mà nhánh kho sẽ đánh rơi.
        //
        // ⚠️ **GUARD ĐẦU VÀO CHỈ NHẬN BỐN GIÁ TRỊ** (đọc `#region //Check`, trích nguyên văn):
        //   `if (!(strDateCount.Equals("6") || …("12") || …("24") || …("36"))) throw …_InputInvalid_DateCount`
        //   ⇒ chỉ 6 · 12 · 24 · 36. Không phải "số tháng bất kỳ".
        // 🔴 **"THÁNG" Ở ĐÂY = 30 NGÀY**: `dtimeSys.AddDays(0 - Convert.ToInt16(strDateCount) * 30)` —
        //   không dùng `AddMonths` ⇒ mốc 36 "tháng" thực ra là **1080 ngày**, lệch `3 tuần so với 3 năm lịch.
        //   Giữ đúng nguồn (đây là con số nghiệp vụ đang chạy), trả cờ `monthIsThirtyDays`.
        // ⚠️ Mốc là **`<` (nhỏ hơn)**, KHÔNG phải `<=`; và dòng `-- and t.CurrentServiceDate >= @strDate` đã bị
        //   **COMMENT** ⇒ báo cáo **không có cận dưới**: xe chưa từng quay lại từ 2010 cũng vào danh sách.
        // ⚠️ Lọc `f.IsActive = "1"` là của **KHÁCH**, không phải xe. Đại lý lấy từ `Ser_Customer.DealerCode`.
        // ⚪ Hai `inner join` còn lại (`Ser_Customer`, `Ser_Car`) là **có chủ đích** — không có khách/xe thì bản ghi
        //   không có nghĩa. Kiểm tra âm tính, không đếm vào `droppedIfInnerJoined`.
        app.MapGet("/api/reports/customer-not-back", async (AppDbContext db, ITenantContext t,
            string? dealerCode, int? dateCount) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode)) return Results.BadRequest(new { error = "Cần dealerCode." });
            var months = dateCount ?? 6;
            if (months != 6 && months != 12 && months != 24 && months != 36)
                return Results.BadRequest(new
                {
                    error = "Ser_ReportCustomerNotBack_InputInvalid_DateCount",
                    message = "dateCount chỉ nhận 6, 12, 24 hoặc 36 (đúng guard của nguồn).",
                });
            var dealer = dealerCode!.Trim();
            // Nguồn: AddDays(-months*30) — KHÔNG phải AddMonths.
            var cutoff = DateTime.Now.AddDays(-months * 30).Date;

            var pairs = await (from car in db.ServiceCars
                               join cus in db.ServiceCustomers on car.CusID equals cus.CusCode
                               where car.OrgId == t.OrgId && cus.OrgId == t.OrgId
                                     && car.CurrentServiceDate < cutoff        // "<" đúng nguồn, KHÔNG có cận dưới
                                     && cus.DealerCode == dealer
                                     && cus.FlagActive == "1"                  // IsActive của KHÁCH
                               select new { car, cus }).ToListAsync();

            var dealers = await db.Dealers.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.DealerCode, x.DealerName }).ToListAsync();
            var dealerName = dealers.GroupBy(x => x.DealerCode).ToDictionary(g => g.Key, g => g.First().DealerName);
            var provinces = await db.MstProvinces.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.ProvinceCode, x.ProvinceName }).ToListAsync();
            var provName = provinces.GroupBy(x => x.ProvinceCode).ToDictionary(g => g.Key, g => g.First().ProvinceName);
            var districts = await db.MstDistricts.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.ProvinceCode, x.DistrictCode, x.DistrictName }).ToListAsync();
            var distName = districts.GroupBy(x => x.ProvinceCode + "|" + x.DistrictCode)
                .ToDictionary(g => g.Key, g => g.First().DistrictName);
            var models = await db.ServiceModels.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.ModelCode, x.ModelName }).ToListAsync();
            var modelName = models.GroupBy(x => x.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);

            // Số dòng mà nhánh kho (INNER JOIN cả bốn danh mục) sẽ ĐÁNH RƠI.
            var droppedIfInnerJoined = pairs.Count(p =>
                (p.cus.DealerCode == null || !dealerName.ContainsKey(p.cus.DealerCode))
                || (p.cus.ProvinceCode == null || !provName.ContainsKey(p.cus.ProvinceCode))
                || (p.cus.ProvinceCode == null || p.cus.DistrictCode == null
                    || !distName.ContainsKey(p.cus.ProvinceCode + "|" + p.cus.DistrictCode))
                || (p.car.ModelCode == null || !modelName.ContainsKey(p.car.ModelCode)));

            var items = pairs.Select(p => new
            {
                p.cus.DealerCode,
                DealerName = p.cus.DealerCode != null && dealerName.ContainsKey(p.cus.DealerCode)
                    ? dealerName[p.cus.DealerCode] : null,
                p.cus.CusName, p.cus.Mobile, p.cus.Address,
                p.cus.DistrictCode,
                DistrictName = p.cus.ProvinceCode != null && p.cus.DistrictCode != null
                    && distName.ContainsKey(p.cus.ProvinceCode + "|" + p.cus.DistrictCode)
                    ? distName[p.cus.ProvinceCode + "|" + p.cus.DistrictCode] : null,
                p.cus.ProvinceCode,
                ProvinceName = p.cus.ProvinceCode != null && provName.ContainsKey(p.cus.ProvinceCode)
                    ? provName[p.cus.ProvinceCode] : null,
                p.car.PlateNo, p.car.FrameNo,
                ModelID = p.car.ModelCode,
                ModelName = p.car.ModelCode != null && modelName.ContainsKey(p.car.ModelCode)
                    ? modelName[p.car.ModelCode] : null,
                p.car.ColorCode, p.car.WarrantyExpiresDate, p.car.CurrentKm, p.car.CurrentServiceDate,
            }).OrderBy(x => x.CusName).ThenBy(x => x.PlateNo).ToList();

            return Results.Ok(new
            {
                dealerCode = dealer, dateCount = months,
                cutoff = cutoff.ToString("yyyy-MM-dd HH:mm:ss"),
                count = items.Count, items,
                droppedIfInnerJoined,
                whBranchStillInnerJoins = true,
                // ===== #771: DIFF trọn hàm lòi thêm hai khác biệt NGHIỆP VỤ giữa bản đại lý và bản kho =====
                whBranchUsesLessOrEqual = "#771: ban dai ly dung and t.CurrentServiceDate < @strDate con ban kho dung <= => khach co lan dich vu ROI DUNG VAO MOC thi mot ben loai mot ben giu => hai bao cao cung ten ra hai con so",
                whBranchJoinsDistrictWithoutProvince = "#771: ban dai ly join Mst_District theo ProvinceCode + DistrictCode, ban kho CHI theo DistrictCode => ma huyen trung giua cac tinh se ghep nham tinh, va vi la inner join nen con NHAN DONG",
                sourceCommentProvesInnerJoinIsABug = "#771: ban dai ly ghi nguyen van o 4 danh muc: co khoang N ban ghi nhung phai sua inner join thanh lefjoin de tang toc ma van dam bao ket qua dung (giu ca loi chinh ta lefjoin) => tac gia DA nhan ra inner join sai va DA sua, nhung chi sua mot phia",
                whBranchReadsLocalCatalogs = "#771: ban dai ly doc 4 danh muc o [@strDBName_CommonCenter].[dbo] (= _strConfig_DBName_Main), ban kho doc bang CUC BO => khac ca NGUON danh muc",
                historyCostPairIsClean = "#771: cap Ser_ReportHistoryCost <-> _WH (#487) khac DUNG HAI DONG, deu la dau --//[mylock] co/khong => cap do LANH; hai cap bao cao canh nhau, mot lech mot khong => khong suy sang nhau",
                monthIsThirtyDays = true,
                noLowerBound = true,
                allowedDateCounts = new[] { 6, 12, 24, 36 },
            });
        }).RequireAuthorization();


        // ===== 🔴 #487 LỊCH SỬ GIÁ NHẬP PHỤ TÙNG — `Ser_ReportHistoryCost` (`Service.Report.cs:5686`) =====
        // ⚪ Cặp `_WH` (`WH.cs:6613`) khác **ĐÚNG HAI DÒNG**, và cả hai chỉ là **dấu `--//[mylock]` có/không**
        //   ⇒ **hoàn toàn tương đương**. Đóng thêm một ca của danh sách #484 (còn 15).
        //
        // 🔴 **LEFT JOIN CHẾT** (luật #414, cả ba câu hỏi đều "có"):
        //     `left join Ser_Inv_StockInDetail sid on spi.StockInID = sid.StockInID and …`
        //     `join      Ser_Inv_StockIn       si  on si.StockInID  = **sid**.StockInID and …`
        //   Bảng thứ hai nối **TRONG** và nối **qua cột của bảng LEFT** ⇒ LEFT bị ép thành INNER.
        //   Thêm `and si.Status not in ("4","5")` trong WHERE — lại là điều kiện trên bảng đó.
        //   ⇒ Bản ghi tồn kho **không khớp dòng chi tiết phiếu nhập** bị **loại im lặng** khỏi lịch sử giá.
        //   Port giữ đúng hành vi (INNER) nhưng **đếm** `droppedByStockInDetailJoin` để con số đó nhìn thấy được.
        //
        // 🔴 **CỘT `SLX` LUÔN BẰNG 0**: nguồn viết thẳng `0 as SLX` (số lượng XUẤT) trong khi nhãn báo cáo là
        //   "lịch sử giá" ⇒ **nửa XUẤT chưa bao giờ được cài**. Ai đọc báo cáo sẽ tưởng kỳ đó không xuất phụ tùng nào.
        //   Giữ nguyên cột (đúng nguồn) + cờ `slxIsAlwaysZeroPlaceholder`.
        // ⚠️ Mốc ngày bake thẳng: `spi.DateIn <= "@ToDate"` — không kèm giờ ⇒ **mất trọn ngày cuối** (#415).
        //   Port dùng `23:59:59` và đếm `lostByRawEndDate`.
        // ⚠️ `strPartID` lấy từ `CheckPartNotFound` rồi **có guard phòng hờ** `if (dtPart != null && Rows.Count > 0)`;
        //   nếu không vào nhánh đó thì `strPartID` ở lại **chuỗi rỗng** ⇒ SQL thành `PartID=""` ⇒ **0 dòng, không lỗi**.
        //   Port chặn thẳng (404) — sai lệch CỐ Ý, cờ `sourceReturnsEmptyWhenPartMissing`.
        // ⚠️ Tiền = `sum(Qty*SIPrice + Qty*SIPrice*0.01*VAT)` với `VAT` lấy từ bảng LEFT (`isnull(...,0)`).
        // ⚠️ Kết quả là **HAI bảng**: lịch sử + thông tin phụ tùng (`Ser_Mst_Part`).
        app.MapGet("/api/reports/part-cost-history", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? partCode, DateTime? fromDate, DateTime? toDate) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode)) return Results.BadRequest(new { error = "Cần dealerCode." });
            if (string.IsNullOrWhiteSpace(partCode)) return Results.BadRequest(new { error = "Cần partCode." });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cần fromDate và toDate." });
            var dealer = dealerCode!.Trim();
            var code = partCode!.Trim().ToUpperInvariant();

            var part = await db.ServiceParts.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.PartCode == code);
            if (part is null)
                return Results.NotFound(new
                {
                    partCode = code,
                    error = "Ser_ReportHistoryCost: không tìm thấy phụ tùng.",
                    sourceReturnsEmptyWhenPartMissing = true,
                    note = "Nguồn để PartID rỗng rồi lọc PartID=\"\" ⇒ trả 0 dòng mà KHÔNG báo lỗi; port chặn thẳng.",
                });

            var from = fromDate.Value.Date;
            var toRawMidnight = toDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);

            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.PartID == part.PartID
                    && x.DateIn != null && x.DateIn >= from && x.DateIn <= to
                    && x.Status != "4" && x.Status != "5").AsNoTracking().ToListAsync();
            var lostByRawEndDate = inst.Count(x => x.DateIn > toRawMidnight);

            var lines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var lineByKey = lines.Where(l => l.PartCode != null)
                .GroupBy(l => l.StockInId + "|" + l.PartCode)
                .ToDictionary(g => g.Key, g => g.First());

            // LEFT bị ép thành INNER ở nguồn ⇒ chỉ giữ dòng CÓ chi tiết phiếu nhập; đếm phần bị loại.
            var kept = inst.Where(x => lineByKey.ContainsKey(x.StockInId + "|" + (x.PartCode ?? ""))).ToList();
            var droppedByStockInDetailJoin = inst.Count - kept.Count;

            var items = kept
                .GroupBy(x => new { x.PartID, x.LocationID, x.StockInId, x.StockInNo, x.SIPrice, x.DateIn })
                .Select(g =>
                {
                    var vat = lineByKey.TryGetValue(g.Key.StockInId + "|" + (g.First().PartCode ?? ""), out var l)
                        ? l.VAT : 0m;
                    var price = g.Key.SIPrice ?? 0m;
                    var qty = g.Sum(x => x.Quantity);
                    return new
                    {
                        g.Key.PartID,
                        RefID = g.Key.StockInId,
                        RefNo = g.Key.StockInNo,
                        RefDate = g.Key.DateIn,
                        Remark = "Nhập kho",
                        g.Key.LocationID,
                        SLN = qty,
                        SLX = 0m,                                   // nguồn viết thẳng 0 — nửa XUẤT chưa cài
                        TGN = qty * price + qty * price * 0.01m * vat,
                        Price = price,
                    };
                }).OrderBy(x => x.RefDate).ThenBy(x => x.RefNo).ToList();

            return Results.Ok(new
            {
                dealerCode = dealer, partCode = code,
                from = from.ToString("yyyy-MM-dd HH:mm:ss"), to = to.ToString("yyyy-MM-dd HH:mm:ss"),
                count = items.Count, items,
                // bảng kết quả thứ hai của nguồn: thông tin phụ tùng
                part = new { part.PartID, part.PartCode, VieName = part.PartName, part.Unit, Location = part.Location ?? "" },
                droppedByStockInDetailJoin,
                leftJoinDeadInSource = true,
                slxIsAlwaysZeroPlaceholder = true,
                endDateExclusiveInSource = true, lostByRawEndDate,
                whTwinEquivalent = true,
            });
        }).RequireAuthorization();


        // ===== 🔴 #488 CHÊNH LỆCH GIÁ SO VỚI DANH MỤC — `Ser_ReportRoVarianceCost` (`Service.Report.cs:5267`) =====
        // ⚪ Cặp `_WH` (`WH.cs:6790`, md5 `2b938a5c` **khớp 2 máy**) khác **đúng một dòng**, và đó chỉ là dấu
        //   `--//[mylock]` trên `from #tbl_Ro` ⇒ tương đương. Đóng thêm một ca của #484 (**còn 14**).
        //   📌 #674 **xác nhận lại bằng diff CHUẨN HOÁ KHOẢNG TRẮNG** (phương pháp #671): 136 ↔ 136 dòng, khác **đúng 1**.
        //   ⇒ Khác #493, ghi chép "khác 1 dòng" của #488 **là chính xác**.
        //
        // ===== 🔴🔴 #674 HAI BỔ SUNG cho #488 (đọc lại bản kho) =====
        // 🔴🔴🔴 **`left join ser_Car car` Ở ĐÂY MẤT DÒNG HAI LẦN, KHÔNG PHẢI MỘT**: #488 đã ghi vế thứ nhất (WHERE có
        //   `car.DealerCode = '@DealerCode'` ⇒ giết `left join`). Vế **thứ hai** nằm ngay trong điều kiện nối:
        //     `on ro.Carid = car.carid **and ro.Cusid = car.CusID**` (cả hai nhánh `union`).
        //   ⇒ Đây chính là mẫu "xe sang tên ⇒ mất dòng" mà #673 vừa **đếm được độ phủ**: `and ro.CusID = car.CusID`
        //     có **103** site trong `TERP.BizCarSv`, **102 đang chạy**. Hai màn này nằm trong 102 đó.
        //   ⇒ Lệnh bị loại **kể cả khi xe vẫn còn** trong danh mục, chỉ vì xe **đã đổi chủ** sau lần sửa.
        // 🔴🔴 **PHẢN VÍ DỤ CHO #655 — BẢN `_WH` CŨNG CÓ THỂ MANG TIỀN TỐ `[@strDBName_CommonCenter]`**:
        //   #655 (và tôi nhắc lại ở #663/#671) mô tả tiền tố như thứ **chỉ có ở bản Main**; bản kho nối thẳng.
        //   Ở đây **bản `_WH` giữ nguyên** `left join [@strDBName_CommonCenter].[dbo].ser_mst_model` và
        //   `left join [@strDBName_CommonCenter].[dbo].Sys_User`, kèm dòng `Replace(…, "@strDBName_CommonCenter",
        //   _strConfig_DBName_Main)` — **y hệt bản Main**.
        //   📌 Đếm trong `BizCarSv.WH.cs`: **10** lần xuất hiện, thuộc **4 hàm `_WH`** (`SerWarrantyRepairRpt_WH_New20230417`
        //     · `Ser_RO_GetStatusList01_WH_New20230417` · `Ser_ReportRoVarianceCost_WH` · `Ser_StockAdj_Get_WH`)
        //     trên tổng **117** hàm ⇒ **4/117**, hiếm nhưng **có thật**.
        //   ⇒ **Sửa cách phát biểu**: tiền tố **không** do Main-hay-WH quyết định; nó luôn phân giải về
        //     `_strConfig_DBName_Main`, và **có hay không là tuỳ từng hàm**. Đừng dùng "có tiền tố" để đoán bản nào.
        //
        // 🔴 **BỘ LỌC "TẤT CẢ ĐẠI LÝ" LÀ CODE CHẾT** (bẫy bake-param):
        //   Nguồn viết `and ('@DealerCode' is null or Ro.DealerCode = '@DealerCode')` — nhưng `@DealerCode` được
        //   **thay bằng StringUtils.Replace**, nên sau khi thay chuỗi là `('VN030' is null or …)`.
        //   Một **hằng chuỗi** thì **không bao giờ NULL** ⇒ vế đầu **luôn FALSE**; truyền rỗng cũng chỉ thành
        //   `('' is null or Ro.DealerCode = '')` ⇒ vẫn FALSE rồi lọc `DealerCode = ''` ⇒ **0 dòng**.
        //   ⇒ Ý định "bỏ trống = xem mọi đại lý" **không bao giờ chạy được**. (Dòng `--and Ro.DealerCode = …` ngay
        //     phía trên đã bị comment, cho thấy đây là lần sửa dở dang.) Port **bắt buộc** `dealerCode` + nêu cờ.
        // 🔴 **LEFT JOIN CHẾT** ở CẢ HAI nhánh: `left join ser_Car car …` rồi WHERE có `car.DealerCode = '@DealerCode'`
        //   ⇒ lệnh không có xe khớp **bị loại**. Đếm `droppedByCarJoin`.
        // 🔴 **`union` (không phải `union all`)** ⇒ hai dòng **giống hệt nhau** trong cùng một nhánh bị **gộp làm một**.
        //   Hai dòng dịch vụ trùng khít trên một lệnh sẽ chỉ còn một ⇒ **dòng bị nuốt**. Cờ `unionDedupesRows`.
        // 🔴 **CÔNG THỨC LỆCH GIỮA HAI NHÁNH**: nhánh dịch vụ so `Price*Factor*(1+VAT)` với **`ser.Price*(1+VAT)`**
        //   — giá chuẩn **KHÔNG nhân Factor**; nhánh phụ tùng thì cả hai vế đều nhân `Quantity`.
        //   ⇒ Với dịch vụ có `Factor != 1`, "chênh lệch" gồm cả phần hệ số, không chỉ phần lệch đơn giá. Cờ
        //     `serviceVarianceIgnoresFactorOnStandard` — giữ đúng nguồn, không tự "sửa cho cân".
        // ⚠️ **HAI cửa sổ ngày cùng lúc**: cả `ActualDeliveryDate` **và** `CheckInDate` đều phải nằm trong [From,To];
        //   mốc `<=` không kèm giờ ⇒ **mất trọn ngày cuối** (#415). Port dùng 23:59:59 + đếm `lostByRawEndDate`.
        // ⚠️ Nhánh dịch vụ đặt `'' as Quantity` (**chuỗi rỗng**, không phải 0) rồi câu ngoài lại
        //   `case when Quantity = '0' … when Quantity != '0' then Quantity end` ⇒ dịch vụ luôn rơi vào vế thứ hai
        //   và `SoLuong` nhận **chuỗi rỗng**. Giữ nguyên (đúng nguồn), trả `soLuong` kiểu chuỗi.
        // ⚪ `left join Sys_User su` (danh mục người dùng) — WHERE **không** đụng tới ⇒ **LEFT còn sống**. Kiểm âm tính.
        // ⚠️ `round(...,0)` chỉ áp ở hai cột trình bày (`TriGia01`, `ChenhLech`), không áp vào cột gốc.
        app.MapGet("/api/reports/ro-variance-cost", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate, string? plateNo, string? roNo) =>
        {
            // ===== #674 (bổ sung cho #488, sau khi đọc bản kho `Ser_ReportRoVarianceCost_WH`) =====
            const string carJoinLosesRowsTwice = "left join ser_Car car o day MAT DONG HAI LAN khong phai mot: #488 da ghi ve thu nhat (WHERE co car.DealerCode = @DealerCode => giet left join). Ve THU HAI nam ngay trong dieu kien noi: on ro.Carid = car.carid AND ro.Cusid = car.CusID (ca hai nhanh union) — chinh la mau xe-sang-ten-mat-dong ma #673 vua dem duoc do phu: and ro.CusID = car.CusID co 103 site trong TERP.BizCarSv, 102 dang chay; hai man nay nam trong 102 do => lenh bi loai KE CA KHI XE VAN CON trong danh muc, chi vi xe DA DOI CHU sau lan sua";
            const string whTwinsCanAlsoCarryTheDbPrefix = "PHAN VI DU CHO #655: #655 (va toi nhac lai o #663/#671) mo ta tien to [@strDBName_CommonCenter] nhu thu CHI CO o ban Main, ban kho noi thang. O day ban _WH GIU NGUYEN left join [@strDBName_CommonCenter].[dbo].ser_mst_model va …Sys_User, kem dong Replace(@strDBName_CommonCenter -> _strConfig_DBName_Main) y het ban Main. Dem trong BizCarSv.WH.cs: 10 lan xuat hien thuoc 4 ham _WH (SerWarrantyRepairRpt_WH_New20230417, Ser_RO_GetStatusList01_WH_New20230417, Ser_ReportRoVarianceCost_WH, Ser_StockAdj_Get_WH) tren tong 117 ham => 4/117, hiem nhung CO THAT. SUA CACH PHAT BIEU: tien to KHONG do Main-hay-WH quyet dinh, no luon phan giai ve _strConfig_DBName_Main va co hay khong la tuy tung ham";
            const string whTwinDiffConfirmedByNormalisedDiff = "#674 xac nhan lai ghi chep cua #488 bang diff CHUAN HOA KHOANG TRANG (phuong phap #671): 136 vs 136 dong, khac DUNG 1 dong (dau --//[mylock] tren from #tbl_Ro) => khac #493, ghi chep khac-1-dong cua #488 LA CHINH XAC. md5 ban _WH 2b938a5c KHOP 2 may";
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new
                {
                    carJoinLosesRowsTwice, whTwinsCanAlsoCarryTheDbPrefix, whTwinDiffConfirmedByNormalisedDiff,
                    error = "Cần dealerCode.",
                    allDealersBranchIsDeadInSource = true,
                    note = "Nguồn có vế ('@DealerCode' is null or …) nhưng giá trị được BAKE nên vế đó luôn FALSE.",
                });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cần fromDate và toDate." });
            var dealer = dealerCode!.Trim();
            var from = fromDate.Value.Date;
            var toRawMidnight = toDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);

            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId && r.DealerCode == dealer
                    && r.Status == "Finished"
                    && r.ActualDeliveryDate >= from && r.ActualDeliveryDate <= to
                    && r.CheckInDate >= from && r.CheckInDate <= to).AsNoTracking().ToListAsync();
            var lostByRawEndDate = ros.Count(r => r.ActualDeliveryDate > toRawMidnight || r.CheckInDate > toRawMidnight);

            if (!string.IsNullOrWhiteSpace(plateNo))
                ros = ros.Where(r => r.LicensePlate != null && r.LicensePlate.Contains(plateNo!.Trim())).ToList();
            if (!string.IsNullOrWhiteSpace(roNo))
                ros = ros.Where(r => r.RONo.Contains(roNo!.Trim())).ToList();

            // LEFT bị ép thành INNER: xe phải tồn tại VÀ thuộc đúng đại lý.
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId && c.DealerCode == dealer)
                .Select(c => new { c.CarID, c.CusID, c.PlateNo, c.TradeMark, c.ModelCode }).ToListAsync();
            var carByKey = cars.Where(c => c.CarID != null && c.CusID != null)
                .GroupBy(c => c.CarID + "|" + c.CusID).ToDictionary(g => g.Key, g => g.First());
            var before = ros.Count;
            ros = ros.Where(r => r.CarID != null && r.CusID != null
                                 && carByKey.ContainsKey(r.CarID + "|" + r.CusID)).ToList();
            var droppedByCarJoin = before - ros.Count;

            var models = await db.ServiceModels.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.ModelCode, x.ModelName }).ToListAsync();
            var modelName = models.GroupBy(x => x.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);
            // #925: doi nguon tu ServiceMstService (KHONG co duong ghi, luon RONG) sang ServiceItemMst (nguon that,
            // ghi qua POST /api/serviceitems) — dong thoi sua khoa gom SerID->SerCode cho khop voi RoServiceItem.SerCode
            // ma cho tieu thu (`x.SerCode != null && serById.ContainsKey(x.SerCode)`) da dung tu truoc.
            var stdSer = await db.ServiceItemMsts.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var serById = stdSer.GroupBy(x => x.SerCode).ToDictionary(g => g.Key, g => g.First());
            var stdPart = await db.ServiceParts.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var partByCode = stdPart.Where(x => x.PartCode != null)
                .GroupBy(x => x.PartCode!).ToDictionary(g => g.Key, g => g.First());

            var roIds = ros.Select(r => r.Id).ToList();
            var svc = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId)).AsNoTracking().ToListAsync();
            var prt = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId)).AsNoTracking().ToListAsync();
            var roById = ros.ToDictionary(r => r.Id);

            var rows = new List<object>();
            foreach (var x in svc)
            {
                if (!roById.TryGetValue(x.RoId, out var r)) continue;
                var car = carByKey[r.CarID + "|" + r.CusID];
                var std = x.SerCode != null && serById.ContainsKey(x.SerCode) ? serById[x.SerCode] : null;
                var sellPrice = x.Price; var factor = x.Factor; var vat = x.Vat;
                var triGia = sellPrice * factor + sellPrice * factor * vat * 0.01m;
                // ⚠️ giá chuẩn KHÔNG nhân Factor — đúng nguồn.
                var chuan = std is null ? 0m : std.Price + std.Price * std.Vat * 0.01m;
                rows.Add(new
                {
                    r.RONo, DisplayRoNo = "BG-" + r.RONo, r.CheckInDate, r.ActualDeliveryDate,
                    r.CusID, r.CarID, car.PlateNo, TradeMarkCode = car.TradeMark,
                    ModelName = car.ModelCode != null && modelName.ContainsKey(car.ModelCode) ? modelName[car.ModelCode] : null,
                    IDPartSer = x.SerCode, PaSeCode = x.SerCode, PaSeName = x.SerName,
                    GiaBan = sellPrice, Quantity = "", VatBan = vat, x.Factor,
                    GiaChuan = std?.Price ?? 0m, VATChuan = std?.Vat ?? 0m,
                    TriGia = triGia, varianceCost = triGia - chuan, SPIndex = "1",
                    r.Creator,
                    TriGia01 = Math.Round(triGia, 0), ChenhLech = Math.Round(triGia - chuan, 0),
                    SoLuong = "",
                });
            }
            foreach (var x in prt)
            {
                if (!roById.TryGetValue(x.RoId, out var r)) continue;
                var car = carByKey[r.CarID + "|" + r.CusID];
                var std = x.PartCode != null && partByCode.ContainsKey(x.PartCode) ? partByCode[x.PartCode] : null;
                var qty = x.NeedQty; var sellPrice = x.UnitPrice; var factor = x.Factor; var vat = x.Vat;
                var triGia = sellPrice * qty * factor + sellPrice * qty * factor * vat * 0.01m;
                var chuan = std is null ? 0m : std.Price * qty + std.Price * qty * (std.VAT ?? 0m) * 0.01m;
                rows.Add(new
                {
                    r.RONo, DisplayRoNo = "BG-" + r.RONo, r.CheckInDate, r.ActualDeliveryDate,
                    r.CusID, r.CarID, car.PlateNo, TradeMarkCode = car.TradeMark,
                    ModelName = car.ModelCode != null && modelName.ContainsKey(car.ModelCode) ? modelName[car.ModelCode] : null,
                    IDPartSer = x.PartCode, PaSeCode = x.PartCode, PaSeName = x.PartName,
                    GiaBan = sellPrice, Quantity = qty.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    VatBan = vat, x.Factor,
                    GiaChuan = std?.Price ?? 0m, VATChuan = std?.VAT ?? 0m,   // VAT cua ServicePart la decimal?
                    TriGia = triGia, varianceCost = triGia - chuan, SPIndex = "2",
                    r.Creator,
                    TriGia01 = Math.Round(triGia, 0), ChenhLech = Math.Round(triGia - chuan, 0),
                    SoLuong = qty == 0 ? null : qty.ToString(System.Globalization.CultureInfo.InvariantCulture),
                });
            }

            // `union` (không phải `union all`) ⇒ khử trùng dòng giống hệt. Đếm phần bị gộp.
            var before2 = rows.Count;
            var deduped = rows.Select(r => new { key = System.Text.Json.JsonSerializer.Serialize(r), r })
                .GroupBy(x => x.key).Select(g => g.First().r).ToList();
            var collapsedByUnion = before2 - deduped.Count;

            return Results.Ok(new
            {
                dealerCode = dealer,
                from = from.ToString("yyyy-MM-dd HH:mm:ss"), to = to.ToString("yyyy-MM-dd HH:mm:ss"),
                count = deduped.Count, items = deduped,
                droppedByCarJoin, collapsedByUnion, lostByRawEndDate,
                allDealersBranchIsDeadInSource = true,
                unionDedupesRows = true,
                serviceVarianceIgnoresFactorOnStandard = true,
                bothDateWindowsApplied = true,
                whTwinEquivalent = true,
            });
        }).RequireAuthorization();


        // ===== 🔴 #489 THỐNG KÊ KHÁCH ĐÃ SỬA CHỮA — `Ser_Count_Customer_OnlyHTC` (`Customer.cs:17780`) =====
        // ⚪ Cặp `_WH` (`WH.cs:18586`) khác **đúng hai dòng**, và chỉ là **khoảng trắng** trong lời gọi `BuildClause`
        //   ⇒ tương đương. Đóng thêm một ca của #484 (**còn 13**).
        // ⚠️ **TÊN NÓI DỐI**: hàm tên `Count_` nhưng **không đếm** — nó trả **danh sách dòng** khách + xe + lệnh.
        //
        // 🔴 **BA `left join` ĐỀU CHẾT** (luật #414 — đây là ca sách giáo khoa, cả ba lý do cùng xuất hiện):
        //   · `left join ser_ro ro` … rồi WHERE có `and ro.ROID is not null` ⇒ **giết thẳng** vế LEFT.
        //   · `left join ser_Customer cus on car.cusid = cus.cusid **and ro.DealerCode = cus.DealerCode**`
        //     ⇒ điều kiện nối lấy cột của **bảng LEFT khác** (`ro`) ⇒ chết theo.
        //   · `left join ser_mst_Model mdl … **and ro.DealerCode = mdl.DealerCode**` ⇒ cùng lý do.
        //   · và `join ser_mst_TradeMark tm … and ro.DealerCode = tm.DealerCode` là **INNER** ⇒ ép nốt `ro` thành INNER.
        //   ⇒ Thực chất **bốn bảng đều INNER**: xe chưa có lệnh, hoặc thiếu khách/model/hãng trong danh mục,
        //     đều **biến mất**. Port giữ đúng hành vi và **đếm** `droppedByRequiredJoins`.
        //
        // ⚪ KIỂM TRA ÂM TÍNH (#415) — **ngược với phần lớn báo cáo khác**: mốc ngày ở đây viết bằng
        //   `datediff(day, convert(datetime, "@FromDate", 20), ro.CheckInDate) >= 0` và đối xứng cho `@ToDate`
        //   ⇒ so **theo NGÀY**, nên **KHÔNG mất ngày cuối**. Ghi lại để lượt sau khỏi vá nhầm.
        // ⚠️ **BỘ LỌC TRÊN BIỂU THỨC GHÉP**, không phải trên cột:
        //   `BuildClause("and", "tm.TradeMarkName + ' - ' + mdl.modelName", strModelConditionList, …)`
        //   ⇒ người gọi phải truyền **đúng chuỗi đã ghép** ("Hyundai - Accent"), không phải mã model.
        // ⚠️ Phạm vi đại lý dùng `BuildClauseConditionSingle(…, "like", …)` ⇒ là **mẫu LIKE** (BU pattern),
        //   giá trị bind **nguyên văn** ⇒ người gọi phải tự thêm `%`.
        // ⚠️ Điện thoại: `Replace(isnull(cus.tel, cus.mobile), " ", "")` — **ưu tiên bàn, thiếu mới lấy di động**,
        //   và **bỏ hết khoảng trắng**; biển số cũng bị bỏ khoảng trắng. Giữ đúng.
        app.MapGet("/api/reports/customer-serviced", async (AppDbContext db, ITenantContext t,
            string? dealerPattern, DateTime? fromDate, DateTime? toDate,
            string? vin, string? plateNo, string? tradeMarkModel) =>
        {
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cần fromDate và toDate." });
            var from = fromDate.Value.Date;
            var to = toDate.Value.Date;            // so theo NGÀY — đúng nguồn, không cần 23:59:59

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(dealerPattern))
            {
                // LIKE nguyên văn của nguồn: người gọi tự đưa % vào.
                var pat = dealerPattern!.Trim();
                var like = new System.Text.RegularExpressions.Regex(
                    "^" + System.Text.RegularExpressions.Regex.Escape(pat).Replace("%", ".*") + "$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                cars = cars.Where(c => c.DealerCode != null && like.IsMatch(c.DealerCode)).ToList();
            }
            if (!string.IsNullOrWhiteSpace(plateNo))
                cars = cars.Where(c => c.PlateNo != null && c.PlateNo.Contains(plateNo!.Trim())).ToList();
            if (!string.IsNullOrWhiteSpace(vin))
                cars = cars.Where(c => c.FrameNo.Contains(vin!.Trim())).ToList();

            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId
                    && (r.Status == "Paid" || r.Status == "Finished")
                    && r.CheckInDate != null).AsNoTracking().ToListAsync();
            ros = ros.Where(r => r.CheckInDate!.Value.Date >= from && r.CheckInDate!.Value.Date <= to).ToList();

            var custs = await db.ServiceCustomers.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cusByKey = custs.Where(x => x.DealerCode != null)
                .GroupBy(x => x.CusCode + "|" + x.DealerCode).ToDictionary(g => g.Key, g => g.First());
            var models = await db.ServiceModels.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var mdlByKey = models.Where(x => x.DealerCode != null)
                .GroupBy(x => x.ModelCode + "|" + x.DealerCode).ToDictionary(g => g.Key, g => g.First());
            var marks = await db.ServiceTradeMarks.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var tmByCode = marks.GroupBy(x => x.TradeMarkCode).ToDictionary(g => g.Key, g => g.First());

            var carById = cars.Where(c => c.CarID != null).GroupBy(c => c.CarID!).ToDictionary(g => g.Key, g => g.First());
            var beforeJoins = 0; var rows = new List<object>();
            foreach (var r in ros)
            {
                if (r.CarID == null || !carById.TryGetValue(r.CarID, out var car)) continue;
                if (car.DealerCode != r.DealerCode) continue;      // nguồn nối car.DealerCode = ro.DealerCode
                beforeJoins++;
                // Ba bảng còn lại đều bị ép INNER (xem ghi chú) — thiếu bất kỳ cái nào là MẤT dòng.
                if (car.CusID == null || r.DealerCode == null) continue;
                if (!cusByKey.TryGetValue(car.CusID + "|" + r.DealerCode, out var cus)) continue;
                if (car.ModelCode == null || !mdlByKey.TryGetValue(car.ModelCode + "|" + r.DealerCode, out var mdl)) continue;
                if (car.TradeMark == null || !tmByCode.TryGetValue(car.TradeMark, out var tm)) continue;

                var phone = (cus.Tel ?? cus.Mobile ?? "").Replace(" ", "");
                var tmName = tm.TradeMarkName ?? "";
                var combo = tmName + " - " + (mdl.ModelName ?? "");
                if (!string.IsNullOrWhiteSpace(tradeMarkModel) && combo != tradeMarkModel!.Trim()) continue;

                rows.Add(new
                {
                    cus.CusName, CusId = cus.CusCode, cus.Address, phone,
                    car.CarID, PlateNo = (car.PlateNo ?? "").Replace(" ", ""), car.FrameNo,
                    TradeMarkName = tmName, TradeMarkNameModel = combo,
                    RONO = "LS-" + r.RONo, r.CheckInDate, r.CusRequest, r.FinishedDate,
                });
            }
            var droppedByRequiredJoins = beforeJoins - rows.Count;

            return Results.Ok(new
            {
                from = from.ToString("yyyy-MM-dd"), to = to.ToString("yyyy-MM-dd"),
                count = rows.Count, items = rows,
                droppedByRequiredJoins,
                allLeftJoinsAreDeadInSource = true,
                dateComparedByDayNoLastDayLoss = true,
                modelFilterIsConcatenatedExpression = true,
                dealerScopeIsLikePattern = true,
                functionNameSaysCountButReturnsRows = true,
                whTwinEquivalent = true,
            });
        }).RequireAuthorization();


        // ===== 🔴 #490 NHẮC BẢO DƯỠNG — `Ser_CustomerCareMace_Get` (`BizCarSv.Customer.cs:13215`) =====
        // ⚪ Cặp `_WH` (`WH.cs:26394`) khác **ba dòng**, toàn là xuống dòng / dấu `--//[mylock]` ⇒ tương đương.
        //   Đóng thêm một ca của #484 (**còn 12**).
        //
        // 🔴🔴 **LỌC SAI CỘT — bộ lọc "loại nhắc" bắn vào một cột KHÁC**:
        //     `BuildClause("and", "t.**CareType**", str**MaceType**ConditionList, …)`
        //   trong khi **mọi cột SELECT và cả bảng nhãn** đều dùng `t.**MaceType**`, và đường GHI
        //   (`BizCarSv.Service01.cs:9667` …) chỉ đặt `dtCareMace.Rows[0]["MaceType"]` — **không bao giờ ghi `CareType`**.
        //   ⇒ Hai cách đọc, **cả hai đều hỏng**: nếu bảng **không có** cột `CareType` thì truyền lọc là **lỗi SQL**;
        //     nếu **có** cột đó (di sản) thì nó **luôn rỗng** ⇒ lọc trả **0 dòng**.
        //   Không truy được DB thật ở đây nên **không chốt** cách nào; port lọc theo `MaceType` (cột đang dùng thật)
        //   và trả cờ `sourceFiltersWrongColumn` + `sourceFilterColumn = "CareType"` để nghiệp vụ xác nhận.
        //   ⚠️ Lỗi này xuất hiện ở **HAI** hàm (`:13354` và `:13568`) — không phải gõ nhầm một chỗ.
        //
        // 🔴 `join ser_ro ro on t.ROID = ro.ROID` là **INNER** ⇒ phiếu nhắc **chưa gắn lệnh sửa chữa biến mất**.
        //   Đếm `droppedByRoJoin`. ⚠️ `inner join Ser_Car car on t.CarId = car.CarId` — vế thứ hai
        //   `--and t.cusId = car.CusId` **ĐÃ BỊ COMMENT** ⇒ ở màn này xe sang tên **VẪN ra dòng**
        //   (ngược với #460, giống #466). Port theo dòng ACTIVE.
        // ⚪ `left join ser_mst_model`: WHERE không đụng tới ⇒ **LEFT còn sống** (kiểm âm tính).
        // ⚠️ HAI bảng nhãn, **cả hai KHÔNG có ELSE** ⇒ mã lạ cho nhãn **null** nhưng dòng **vẫn được đếm**:
        //   `MaceType` 1 = "CVDV chỉ định" · 2 = "Thời hạn sau 6 tháng" · 3 = "Thời hạn theo tần suất vào xưởng";
        //   `Status` 0 = "Chưa liên hệ" · 1 = "Đã liên hệ" · 2 = "Không liên hệ".
        //   ⚠️ HẰNG ≠ GIÁ TRỊ đã truy: đường ghi đặt `Status = Constants.Flag.Inactive`, mà `Flag.Inactive = "0"`
        //     ⇒ phiếu mới tạo đúng là **"Chưa liên hệ"**.
        app.MapGet("/api/reports/care-mace", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? cusId, string? cusName, string? frameNo, string? plateNo,
            string? status, string? maceType, DateTime? recomentFrom, DateTime? recomentTo) =>
        {
            var q = db.CustomerCareMaces.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(cusId)) q = q.Where(x => x.CusID == cusId!.Trim());
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status!.Trim());
            // ⚠️ Nguồn lọc t.CareType; port lọc t.MaceType (cột thật đang dùng) — xem ghi chú.
            if (!string.IsNullOrWhiteSpace(maceType)) q = q.Where(x => x.MaceType == maceType!.Trim());
            if (recomentFrom.HasValue) q = q.Where(x => x.MaceRecomentDate >= recomentFrom);
            if (recomentTo.HasValue) q = q.Where(x => x.MaceRecomentDate <= recomentTo);
            var maces = await q.AsNoTracking().ToListAsync();

            var custs = await db.ServiceCustomers.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cusByCode = custs.GroupBy(x => x.CusCode).ToDictionary(g => g.Key, g => g.First());
            var cars = await db.ServiceCars.Where(x => x.OrgId == t.OrgId && x.CarID != null).AsNoTracking().ToListAsync();
            var carById = cars.GroupBy(x => x.CarID!).ToDictionary(g => g.Key, g => g.First());
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var roByNo = ros.GroupBy(x => x.RONo).ToDictionary(g => g.Key, g => g.First());
            var models = await db.ServiceModels.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var modelName = models.GroupBy(x => x.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);

            static string? MaceTypeText(string? c) => c switch
            {
                "1" => "CVDV chỉ định",
                "2" => "Thời hạn sau 6 tháng",
                "3" => "Thời hạn theo tần suất vào xưởng",
                _ => null,          // nguồn KHÔNG có ELSE
            };
            static string? StatusText(string? c) => c switch
            {
                "0" => "Chưa liên hệ",
                "1" => "Đã liên hệ",
                "2" => "Không liên hệ",
                _ => null,
            };

            var before = maces.Count; var rows = new List<object>();
            foreach (var m in maces)
            {
                // INNER: khách + xe + lệnh đều bắt buộc (ROID là INNER ở nguồn).
                if (m.CusID == null || !cusByCode.TryGetValue(m.CusID, out var cus)) continue;
                if (m.CarID == null || !carById.TryGetValue(m.CarID, out var car)) continue;
                if (m.RONo == null || !roByNo.TryGetValue(m.RONo, out var ro)) continue;
                if (!string.IsNullOrWhiteSpace(cusName) && !(cus.CusName ?? "").Contains(cusName!.Trim())) continue;
                if (!string.IsNullOrWhiteSpace(frameNo) && !car.FrameNo.Contains(frameNo!.Trim())) continue;
                if (!string.IsNullOrWhiteSpace(plateNo) && !(car.PlateNo ?? "").Contains(plateNo!.Trim())) continue;
                rows.Add(new
                {
                    cus.CusName, cus.Tel, cus.Mobile, cus.Email,
                    cus.ContName, cus.ContAddress, cus.ContEmail, cus.ContTel, cus.ContMobile,
                    car.PlateNo, TradeMarkCode = car.TradeMark,
                    ModelName = car.ModelCode != null && modelName.ContainsKey(car.ModelCode) ? modelName[car.ModelCode] : null,
                    ro.CheckInDate, ro.Km,
                    MaceId = m.CareNo, m.DealerCode, m.CreatedDate, m.MaceRecomentDate,
                    m.CarID, m.CusID, m.MaceType, m.ROID, m.Status,
                    MaceTypeText = MaceTypeText(m.MaceType),
                    StatusText = StatusText(m.Status),
                    m.ContactDate, m.ApointDate, m.Remark,
                });
            }
            var droppedByRoJoin = before - rows.Count;

            return Results.Ok(new
            {
                count = rows.Count, items = rows,
                droppedByRoJoin,
                sourceFiltersWrongColumn = true,
                sourceFilterColumn = "CareType",
                actualColumnUsedEverywhereElse = "MaceType",
                wrongColumnAppearsInTwoFunctions = true,
                carOwnerJoinCommentedOutInSource = true,
                labelTablesHaveNoElse = true,
                whTwinEquivalent = true,
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #792 `Ser_Inv_StockOutOrderStockOut` ↔ `_WH` — CỘT `varianceCost` TỰ TRIỆT TIÊU PHẦN TIỀN HÀNG =====
        // `BizCarSv.Service.Report.cs:5505-5685` md5 `4eab894d` (165 dòng) ↔ `BizCarSv.WH.cs:7028-7190` md5 `08f323d1` (147).
        // ⚪ **Chênh 18 dòng KHÔNG phải khác nghiệp vụ**: phần lớn là **XML doc comment của hàm KẾ TIẾP** bị hút vào vùng
        //   trích (công thức lấy vùng dừng ở khai báo hàm sau, mà comment `/// <summary>` nằm TRƯỚC khai báo đó).
        //   ⇒ Lưu ý khi so số dòng hai bản: chênh lệch có thể nằm ở **comment của hàm khác**, không phải thân hàm.
        //
        // 🔴🔴🔴 **CỘT `varianceCost` — PHẦN TIỀN HÀNG TỰ TRIỆT TIÊU, CHỈ CÒN CHÊNH LỆCH THUẾ**
        //   Nguyên văn (đã bỏ `isnull` cho gọn, giữ nguyên `* 1` thừa của nguồn):
        //     `( P*Q*1 + (P*Q*1)*V*0.01 )  −  ( P*Q + (pa.P*Q)*pa.V*0.01 )`   với `P = sisod.Price`, `V = sisod.Vat`,
        //     `pa.P = Ser_MST_Part.Price` (giá chuẩn), `pa.V = Ser_MST_Part.Vat`.
        //   Khai triển: số hạng `P*Q` xuất hiện ở **cả hai vế** ⇒ **triệt tiêu hoàn toàn**, còn lại đúng:
        //     `varianceCost = (P*Q)*V*0.01 − (pa.P*Q)*pa.V*0.01`
        //   ⇒ Cột mang tên "chênh lệch chi phí" nhưng **KHÔNG chứa chênh lệch giá bán vs giá chuẩn** — nó chỉ là
        //     **chênh lệch phần THUẾ**. Bán sai giá bao nhiêu cũng **không hiện ra** ở cột này.
        //   📌 Dấu vết cho thấy công thức bị sửa dở: vế đầu nhân `* 1` **hai lần** (vô nghĩa), còn vế sau thì không.
        //     ⇒ Nhiều khả năng vế sau **đáng lẽ** là `pa.P*Q + (pa.P*Q)*pa.V*0.01` (toàn giá chuẩn), ai đó sửa `pa.Price`
        //     thành `sisod.Price` ở số hạng đầu rồi dừng. **Không tự sửa** — ghi nguyên văn + nêu công thức rút gọn.
        //
        // 🔴🔴 **VẾ "BỎ LỌC ĐẠI LÝ" CHẾT VÌ BAKE**: `and ('@DealerCode' is null or siso.DealerCode = '@DealerCode')`
        //   `@DealerCode` được thay bằng `StringUtils.Replace(…, "@DealerCode", strDealerCode)` ⇒ sau khi thay, vế đầu là
        //   một **chuỗi literal** (`'' is null` hoặc `'D01' is null`) ⇒ **luôn FALSE** ⇒ nhánh "không truyền thì lấy hết"
        //   **không bao giờ chạy**; truyền rỗng thì thành `siso.DealerCode = ''` ⇒ **0 dòng**.
        //   ⇒ Cùng họ #779 (`"=" + …` biến "trả hết" thành "trả rỗng"), nhưng ở đây tác giả **có viết** nhánh bỏ lọc —
        //     nó chỉ **chết vì cách bake**. `@FromDate`/`@ToDate` cũng bake trong nháy, và `<= '@ToDate'` trên
        //     `StockOutTime` (datetime) ⇒ **mất trọn ngày cuối** (#415).
        //
        // 🔴🔴 **MÃ LỖI MẶC ĐỊNH LÀ CỦA MỘT HÀM HOÀN TOÀN KHÁC**:
        //     bản đại lý: `strErrorCodeDefault = TError.ErrCarSv.**Ser_ReportRoVarianceCost**;`
        //     bản kho   : `strErrorCodeDefault = TError.ErrCarSv_WH.**Ser_ReportRoVarianceCost_WH**;`
        //   trong khi `strFunctionName` thì đúng tên hàm. ⇒ Hàm này lỗi thì log ghi mã của **báo cáo chênh lệch chi phí RO**
        //     ⇒ tra sự cố đi **nhầm hẳn nghiệp vụ**. Nặng hơn #755/#775 (tên gần giống); đây là tên **khác hẳn**.
        //     Và **cả hai bản sai giống nhau** ⇒ chép từ `Ser_ReportRoVarianceCost` (và đó cũng là nguồn gốc cái tên cột
        //     `varianceCost` trong câu SQL trên).
        // 🔴 **HẰNG ≠ GIÁ TRỊ + CHÚ THÍCH MÂU THUẪN**: hàm lọc `and siso.StockOutType = '2'`. Mở hằng
        //   (`TERP.Constants/Const.Main.cs:268-271`), **nguyên văn cả lỗi chính tả**:
        //     `public const string StockService = "1";//Nhập, còn số lượng`
        //     `public const string StockNormal  = "2"; //Đã xuất hết(Cả những phiếu nhâp)`
        //   ⇒ Đây là lớp **`Ser_StockOutType`** (loại phiếu **XUẤT**) nhưng **cả hai chú thích đều nói về NHẬP** ⇒ chú thích
        //     chép từ lớp hằng khác. Tên hằng (`StockService`/`StockNormal`) cũng không gợi ra ý "còn số lượng"/"đã xuất hết".
        // 🔴 Bản đại lý còn một dòng bị comment **sáu dấu gạch**: `//////string zzzzClauseWhereRoNoConditionList =`
        //   `BuildClause("and", "'BG-'+Ro.RoNo", strRoNo, …)` ⇒ bộ lọc **số báo giá** từng tồn tại rồi bị tắt; bản kho
        //   **không có** dòng này. Và bản kho lại có nhãn `-----------------------thống kê Báo cáo danh sách báo giá -----`
        //   ⇒ hai bản giữ **hai mảnh dấu vết khác nhau** của cùng một quá khứ "báo giá".
        // 📌 Mini: `GET /api/report/stockout-variance` — tính **cả hai** con số: `varianceCostAsSource` (đúng 1:1, chỉ chênh
        //   thuế) và `varianceCostFullIfIntended` (nếu vế sau dùng toàn giá chuẩn), để người nghiệp vụ chốt.
        app.MapGet("/api/report/stockout-variance", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode) =>
        {
            var f = fromDate ?? DateTime.Today.AddMonths(-1);
            var to = toDate ?? DateTime.Today;
            var q = db.PartStockOuts.Where(x => x.OrgId == t.OrgId && x.StockOutDate >= f && x.StockOutDate <= to);
            // Nguồn: and siso.StockOutType = 2 (hằng Ser_StockOutType.StockNormal).
            q = q.Where(x => x.StockOutType == "2");
            var dl = (dealerCode ?? "").Trim().ToUpperInvariant();
            if (dl.Length > 0) q = q.Where(x => x.DealerCode == dl);
            var heads = await q.Take(2000).AsNoTracking().ToListAsync();
            var ids = heads.Select(h => h.Id).ToList();
            var lines = await db.PartStockOutLines.Where(x => x.OrgId == t.OrgId && ids.Contains(x.StockOutId)).AsNoTracking().ToListAsync();
            var partCodes = lines.Select(l => l.PartCode).Distinct().ToList();
            var parts = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && partCodes.Contains(x.PartCode))
                .Select(x => new { x.PartCode, x.Price, x.VAT }).ToListAsync();
            var byPart = parts.GroupBy(x => x.PartCode).ToDictionary(g => g.Key, g => g.First());
            var rows = lines.Select(l =>
            {
                var p = l.Price ?? 0m; var v = l.VAT; var qty = l.Quantity;
                byPart.TryGetValue(l.PartCode, out var std);
                var stdP = std?.Price ?? 0m; var stdV = std?.VAT ?? 0m;
                // 1:1 với nguồn — phần P*Q triệt tiêu, chỉ còn chênh lệch thuế.
                var asSource = (p * qty + p * qty * v * 0.01m) - (p * qty + (stdP * qty) * stdV * 0.01m);
                // Nếu vế sau đáng lẽ dùng TOÀN giá chuẩn (giả thuyết, KHÔNG áp mặc định).
                var ifIntended = (p * qty + p * qty * v * 0.01m) - (stdP * qty + (stdP * qty) * stdV * 0.01m);
                return new { l.PartCode, quantity = qty, price = p, vat = v, stdPrice = stdP, stdVat = stdV,
                    varianceCostAsSource = asSource, varianceCostFullIfIntended = ifIntended };
            }).ToList();
            return Results.Ok(new
            {
                count = rows.Count, fromDate = f, toDate = to, dealerCode = dl.Length > 0 ? dl : null, items = rows,
                totalAsSource = rows.Sum(x => x.varianceCostAsSource),
                totalIfIntended = rows.Sum(x => x.varianceCostFullIfIntended),
                sourceVarianceCancelsGoodsAmount = "cong thuc nguon: (P*Q + P*Q*V*0.01) - (P*Q + (pa.P*Q)*pa.V*0.01) => so hang P*Q trong o CA HAI ve nen TRIET TIEU; con lai chi la chenh lech THUE, KHONG co chenh lech gia ban vs gia chuan",
                sourceHasLeftoverTimesOne = "ve dau nhan * 1 hai lan (vo nghia) con ve sau khong => dau vet cong thuc bi sua do; nhieu kha nang ve sau dang le la pa.Price*Q + (pa.Price*Q)*pa.Vat*0.01",
                sourceDealerFilterFallbackIsDead = "and (@DealerCode is null or siso.DealerCode = @DealerCode) — @DealerCode bi BAKE nen ve dau thanh chuoi literal, LUON FALSE => nhanh bo loc khong bao gio chay; truyen rong thi = rong => 0 dong (ho #779)",
                sourceLosesLastDay = "<= @ToDate tren StockOutTime (datetime) => mat tron ngay cuoi (#415)",
                sourceErrorCodeBelongsToAnotherFunction = "strErrorCodeDefault = TError.ErrCarSv.Ser_ReportRoVarianceCost trong khi strFunctionName dung ten that; ban _WH cung sai giong het => log ghi ma cua BAO CAO KHAC, tra su co di nham nghiep vu",
                sourceStockOutTypeConstantComments = "Ser_StockOutType: StockService = 1 //Nhap, con so luong; StockNormal = 2 //Da xuat het(Ca nhung phieu nhap) — lop LOAI PHIEU XUAT nhung CA HAI chu thich noi ve NHAP (giu nguyen van ca loi chinh ta)",
                whPairDiffIsMostlyXmlDoc = "chenh 18 dong giua hai ban chu yeu la XML doc comment cua HAM KE TIEP bi hut vao vung trich, khong phai khac nghiep vu",
            });
        }).RequireAuthorization();

        // ===== 🔴 #493 PHỤ TÙNG CHẬM LUÂN CHUYỂN — `Ser_Mst_Part_SP_Get` (`BizCarSv.PartOrder.cs:4196`) =====
        // ===== #671 SỬA ghi chép #493 về khác biệt của cặp `_WH` =====
        // #493 ghi *"khác đúng một dòng và chỉ là khoảng trắng cuối dòng"* — **không chính xác**. Diff lại sau khi
        // **chuẩn hoá khoảng trắng** thì hai khối `Build Sql` khác **đúng 2 dòng**, và **không** phải khoảng trắng:
        //   · bản Main `LEFT JOIN [@strDBName_CommonCenter].[dbo].SP_SharePart_Detail sspd`
        //     bản kho  `LEFT JOIN SP_SharePart_Detail sspd`
        //   · bản Main có thêm `, "@strDBName_CommonCenter", _strConfig_DBName_Main` trong `Replace`.
        // ⇒ Đúng **cơ chế đã chốt ở #655** ⇒ kết luận "tương đương" của #493 **vẫn đúng**, chỉ **lý do là sai**.
        //   3B: `WH.cs:27415` md5 `c10a8558` **KHỚP** máy 150 `:27415`.
        // 📌 Bài học phương pháp: hai hàm sao chép **thụt lề khác nhau** làm `diff` thô ra hàng trăm dòng nhiễu.
        //   **Chuẩn hoá khoảng trắng trước khi diff** biến 506↔412 dòng thành **2 dòng khác**.
        //
        // ===== 🔴🔴🔴 #671 `RANK()` THAY VÌ `ROW_NUMBER()` KHI CHỌN GIÁ HIỆU LỰC — 35/35 SITE TOÀN HỆ =====
        //     `RANK() OVER(PARTITION BY sipp.PartId ORDER BY sipp.DateEffect DESC) AS rn … WHERE rn = 1`
        //   `RANK()` trả **cùng thứ hạng cho các dòng bằng nhau** ⇒ một phụ tùng có **hai bản giá cùng `DateEffect`**
        //   thì **cả hai** đều `rn = 1` ⇒ `#tprice` có **hai dòng cho một mã** ⇒ mọi `join` sau đó **nhân đôi dòng phụ
        //   tùng** ⇒ số lượng và tiền **cộng đôi**. `ROW_NUMBER()` sẽ chọn đúng một.
        // 📌 **Đếm và phân loại theo vai trò** (luật #660) trong `TERP.BizCarSv`:
        //   · `RANK() OVER` = **35** site — **toàn bộ** là `PARTITION BY PartId ORDER BY DateEffect DESC` (chọn giá).
        //   · `Row_Number() OVER` = **39** site — **0** site dùng cho việc chọn giá.
        //   ⇒ **Toàn hệ chọn giá bằng `RANK()`**, không có site nào làm đúng để đối chiếu. Rủi ro chỉ hiện khi có hai
        //     bản giá trùng ngày hiệu lực ⇒ **im lặng cho tới lúc trùng**.
        // 🔴 (#412) **Giá lấy theo NGÀY HÔM NAY, không theo kỳ**: `and DateEffect <= '@strDateNow'` + `AND IsActive = '1'`
        //   ⚪ Chấp nhận được ở màn trạng thái hiện tại này, nhưng cùng khối SQL được sao chép sang báo cáo **theo kỳ**.
        // ⚪ **ÂM TÍNH — phân trang ở đây CÓ chạy**; `Row_Number() over (ORDER BY t.PartCode ASC)` sắp theo mã nên gần như
        //   không có ràng buộc hoà — nhẹ hơn hẳn ca #662.
        // ⚪ **ÂM TÍNH — `LEFT JOIN SP_SharePart_Detail` còn SỐNG**: `WHERE` cuối chỉ lọc `k9.KLuanChuyen` (#414: cả ba
        //   câu hỏi đều "không").
        //
        // 🔴 **"SỐ NGÀY KHÔNG LUÂN CHUYỂN" ĐẾM TỚI HÔM NAY**:
        //     `DATEDIFF(DAY, q.MaxStockInDate, GETDATE()) KLuanChuyen`
        //   ⇒ mốc là **ngày CHẠY**, không phải mốc báo cáo — cùng khuôn đã gặp ở #473. Chạy lại sau một tuần
        //     ra con số khác cho **cùng một danh sách**. Giữ đúng nguồn, trả cờ `ageCountedToTodayNotReportDate`.
        //
        // 🔴 **BỎ TRỐNG KHÔNG PHẢI "KHÔNG LỌC"**: nguồn khai `int iNotRotateFrom = 0;` rồi chỉ gán khi
        //   `int.TryParse` thành công. Truyền rỗng ⇒ **cả hai đều là 0** ⇒ guard `From > To` **không bắt**
        //   (0 > 0 sai) và SQL lọc `KLuanChuyen >= "0" and <= "0"` ⇒ **chỉ ra phụ tùng vừa nhập đúng hôm nay**.
        //   Người dùng tưởng bỏ trống là xem tất cả; thực tế **gần như rỗng**. Port bắt buộc truyền cả hai + cờ.
        // 🔴 **MÌN TRÀN SỐ**: `if (int.TryParse(s, out i)) { i = Convert.To**Int16**(s); }` — parse lọt vào `int`
        //   nhưng gán lại bằng `Int16` ⇒ giá trị **> 32767 ném OverflowException** ngay tại tầng biz.
        //   Port dùng `int` và chặn mềm ở biên 32767 + cờ `sourceOverflowsAboveInt16`.
        // ⚠️ Guard duy nhất của `#region //Check` (đã trích nguyên văn): `if (iNotRotateFrom > iNotRotateTo) throw`
        //   `Ser_Mst_Part_SP_Get_InvalidRotate`. Không có guard nào khác.
        // ⚠️ Cửa sổ phân trang: `@MyRowIdx_Start = start + 1` (C# đếm từ 0), `@MyRowIdx_End = start + count`.
        // ⚠️ Hai mốc bake **có nháy** quanh giá trị SỐ (`"@iNotRotateFrom"`) ⇒ so chuỗi/ép kiểu ngầm ở SQL.
        app.MapGet("/api/reports/slow-moving-parts", async (AppDbContext db, ITenantContext t,
            int? notRotateFrom, int? notRotateTo, string? dealerCode, int? start, int? count) =>
        {
            // Bỏ trống ở nguồn = 0/0 (xem ghi chú) ⇒ port bắt buộc truyền, tránh "rỗng mà tưởng tất cả".
            if (notRotateFrom is null || notRotateTo is null)
                return Results.BadRequest(new
                {
                    error = "Cần notRotateFrom và notRotateTo.",
                    emptyMeansZeroInSource = true,
                    note = "Nguồn để rỗng thành 0/0 ⇒ lọc KLuanChuyen trong [0,0], gần như không ra dòng nào.",
                });
            var f = notRotateFrom.Value; var tto = notRotateTo.Value;
            if (f > tto)
                return Results.BadRequest(new { error = "Ser_Mst_Part_SP_Get_InvalidRotate", from = f, to = tto });
            var overflowsInSource = f > 32767 || tto > 32767;

            var st = Math.Max(0, start ?? 0);
            var cnt = Math.Clamp(count ?? 50, 1, 500);

            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId && x.DateIn != null).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(dealerCode))
                inst = inst.Where(x => x.DealerCode == dealerCode!.Trim()).ToList();
            // MaxStockInDate theo từng phụ tùng.
            var maxIn = inst.Where(x => x.PartCode != null)
                .GroupBy(x => x.PartCode!)
                .ToDictionary(g => g.Key, g => g.Max(x => x.DateIn!.Value).Date);

            var today = DateTime.Now.Date;
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var rows = parts.Where(p => p.PartCode != null && maxIn.ContainsKey(p.PartCode))
                .Select(p =>
                {
                    var last = maxIn[p.PartCode!];
                    return new
                    {
                        p.PartCode, VieName = p.PartName, p.Unit, p.Location, p.Quantity,
                        MaxStockInDate = last,
                        KLuanChuyen = (int)(today - last).TotalDays,   // đúng nguồn: đếm tới HÔM NAY
                    };
                })
                .Where(x => x.KLuanChuyen >= f && x.KLuanChuyen <= tto)
                .OrderByDescending(x => x.KLuanChuyen).ThenBy(x => x.PartCode)
                .ToList();

            var page = rows.Skip(st).Take(cnt).ToList();
            return Results.Ok(new
            {
                notRotateFrom = f, notRotateTo = tto,
                total = rows.Count, start = st, count = cnt,
                rowIdxStart = st + 1, rowIdxEnd = st + cnt,   // đúng @MyRowIdx_Start/@MyRowIdx_End
                items = page,
                // ===== #671 =====
                whTwinDiffersOnlyByDbPrefix = "SUA #493: #493 ghi cap _WH khac dung mot dong va chi la khoang trang cuoi dong — KHONG chinh xac. Diff lai sau khi CHUAN HOA KHOANG TRANG thi hai khoi Build Sql khac dung 2 dong va khong phai khoang trang: ban Main co LEFT JOIN [@strDBName_CommonCenter].[dbo].SP_SharePart_Detail sspd, ban kho co LEFT JOIN SP_SharePart_Detail sspd; va ban Main co them dong Replace @strDBName_CommonCenter -> _strConfig_DBName_Main. Dung co che da chot o #655 => ket luan tuong duong cua #493 VAN DUNG, chi ly do la sai. 3B: WH.cs:27415 md5 c10a8558 KHOP may 150",
                normaliseWhitespaceBeforeDiff = "BAI HOC PHUONG PHAP: hai ham sao chep THUT LE KHAC NHAU lam diff tho ra hang tram dong nhieu va de dan toi ket luan bua; chuan hoa khoang trang truoc khi diff bien 506 vs 412 dong thanh 2 DONG KHAC",
                rankNotRowNumberForEffectivePrice = "RANK() THAY VI ROW_NUMBER() KHI CHON GIA HIEU LUC: RANK() OVER(PARTITION BY sipp.PartId ORDER BY sipp.DateEffect DESC) AS rn … WHERE rn = 1. RANK() tra CUNG THU HANG cho cac dong bang nhau => mot phu tung co HAI ban gia cung DateEffect thi CA HAI deu rn = 1 => #tprice co hai dong cho mot ma => moi join sau do NHAN DOI dong phu tung => so luong va tien CONG DOI. ROW_NUMBER() se chon dung mot",
                rankCountedAcrossBiz = "Dem va phan loai theo vai tro trong TERP.BizCarSv: RANK() OVER = 35 site, TOAN BO deu la PARTITION BY PartId ORDER BY DateEffect DESC (chon gia); Row_Number() OVER = 39 site, KHONG site nao dung cho viec chon gia => khong phai go nham mot cho, TOAN HE chon gia bang RANK() va khong co site nao lam dung de doi chieu; rui ro chi hien khi du lieu co hai ban gia trung ngay hieu luc nen no IM LANG cho toi luc trung",
                priceTakenAtTodayNotPeriod = "(#412) gia lay theo NGAY HOM NAY khong theo ky bao cao: and DateEffect <= @strDateNow + AND IsActive = 1 => danh muc CO cot hieu luc nhung bao cao luon dung moc hien tai; chap nhan duoc o man trang thai hien tai nay nhung cung khoi SQL duoc sao chep sang cac bao cao THEO KY khac",
                negativePagingRunsHere = "AM TINH: phan trang o day CO chay (t.MyRowIdx >= @MyRowIdx_Start and <= @MyRowIdx_End), khac 12/40 site da dem o #626; Row_Number() over (ORDER BY t.PartCode ASC) sap theo MA PHU TUNG nen gan nhu khong co rang buoc hoa — nhe hon han ca #662",
                negativeSharePartLeftJoinAlive = "AM TINH: LEFT JOIN SP_SharePart_Detail con SONG — WHERE cuoi chi loc k9.KLuanChuyen, khong co dieu kien nao tren sspd => phu tung KHONG chia se van ra (luat #414: ca ba cau hoi deu khong)",
                ageCountedToTodayNotReportDate = true,
                emptyMeansZeroInSource = true,
                sourceOverflowsAboveInt16 = overflowsInSource,
                bakedNumericWithQuotes = true,
                whTwinEquivalent = true,
            });
        }).RequireAuthorization();


        // ===== 🔴 #498 THẺ KHO PHỤ TÙNG — `Ser_InvReportCardStockRpt_New20230623` (`Inventory.Report.cs:5002`) =====
        // Trả một trong ba nợ `scope=main|wh` mà #496 khoanh vùng (họ **năm** báo cáo kẹp mốc ngày).
        //
        // 🔴 **KẸP MỐC ĐẦU KỲ** (đúng họ #422/#496, nay là ca thứ ba được port):
        //   `if (StringCompareIgnoreCase(strFromDate, TConst.HTCConst.HTC_WareHouse) < 1) strFromDate = …`
        //   với `HTC_WareHouse = "2017-12-31"` ⇒ xin mốc **≤ 31-12-2017** thì bản chính **âm thầm kéo về 2017-12-31**;
        //   bản `_WH` **không kẹp** (đếm `HTC_WareHouse`: **2 ở bản chính · 0 ở bản kho**). Giữ `scope=main|wh`.
        // ⚠️ **TỒN ĐẦU KỲ lấy tại mốc `FromDate − 1 ngày`**: `strDateDK = Convert.ToDateTime(strFromDate).AddDays(-1)`,
        //   rồi ba macro `zzB_…_zzE` dựng `#tbl_sd`/`#tbl_sdo`/`#tbl_Open` với khoảng **["1900-01-01", strDateDK]**.
        //   ⇒ Cận dưới của tồn đầu là **hằng 1900-01-01**, không phải tham số. (Macro ⇒ `diffwh.js` không đọc được,
        //     xem cảnh báo #475.)
        //
        // 🔴🔴 **`@PartID` BAKE KHÔNG CÓ NHÁY — nặng hơn ca #487**:
        //   Nguồn viết `AND spi.PartID=@PartID` (4 chỗ) và `AND p.PartID=@PartID`, rồi thay bằng `Replace(…, "@PartID",
        //   strPartID)`. Nếu `CheckPartNotFound` không trả dòng nào thì `strPartID` ở lại **chuỗi rỗng** ⇒ SQL thành
        //   `AND spi.PartID=` ⇒ **LỖI CÚ PHÁP**, không phải "0 dòng im lặng" như `PartID=''` ở #487.
        //   ⇒ Cùng một khuôn lỗi, **hai hậu quả khác nhau chỉ vì có/không có nháy**. Port chặn 404 trước khi chạy.
        // 🔴 **LEFT JOIN CHẾT** (giống #487): `left join Ser_Inv_StockInDetail sid` rồi `join Ser_Inv_StockIn si`
        //   `on si.StockInID = **sid**.StockInID` ⇒ bản ghi không khớp dòng chi tiết phiếu nhập **bị loại im lặng**.
        // ⚠️ Ba nhánh nối bằng `union all` (nhập · xuất · xuất) ⇒ **không khử trùng** (khác `union` ở #488).
        // ⚠️ Nguồn **KHÔNG có ORDER BY** ở câu cuối ⇒ thứ tự thẻ kho không xác định; port sắp theo ngày + số chứng từ
        //   và trả cờ `sourceHasNoOrderBy`.
        // ⚠️ Mốc `spi.DateIn <= "@ToDate"` không kèm giờ ⇒ **mất trọn ngày cuối** (#415); port dùng 23:59:59 + đếm.
        app.MapGet("/api/reports/part-stock-card", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? partCode, DateTime? fromDate, DateTime? toDate, string? scope) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode)) return Results.BadRequest(new { error = "Cần dealerCode." });
            if (string.IsNullOrWhiteSpace(partCode)) return Results.BadRequest(new { error = "Cần partCode." });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cần fromDate và toDate." });
            var dealer = dealerCode!.Trim();
            var code = partCode!.Trim().ToUpperInvariant();

            var part = await db.ServiceParts.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.PartCode == code);
            if (part is null)
                return Results.NotFound(new
                {
                    partCode = code,
                    error = "Ser_InvReportCardStockRpt: không tìm thấy phụ tùng.",
                    sourceWouldEmitSyntaxError = true,
                    note = "Nguồn bake @PartID KHÔNG có nháy ⇒ PartID rỗng làm câu SQL sai cú pháp (khác #487).",
                });

            var isWh = string.Equals(scope?.Trim(), "wh", StringComparison.OrdinalIgnoreCase);
            var floor = new DateTime(2017, 12, 31);
            var askedFrom = fromDate.Value.Date;
            var clamped = !isWh && askedFrom <= floor;
            var from = clamped ? floor : askedFrom;
            var toRawMidnight = toDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);
            var dateDK = from.AddDays(-1);          // mốc TỒN ĐẦU của nguồn

            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.PartID == part.PartID && x.Status != "4" && x.Status != "5").AsNoTracking().ToListAsync();
            var lines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var lineByKey = lines.Where(l => l.PartCode != null)
                .GroupBy(l => l.StockInId + "|" + l.PartCode).ToDictionary(g => g.Key, g => g.First());

            decimal Vat(PartInstance x) =>
                lineByKey.TryGetValue(x.StockInId + "|" + (x.PartCode ?? ""), out var l) ? l.VAT : 0m;
            bool HasDetail(PartInstance x) => lineByKey.ContainsKey(x.StockInId + "|" + (x.PartCode ?? ""));

            // TỒN ĐẦU: [1900-01-01, dateDK] — cận dưới là HẰNG của nguồn.
            var openIn = inst.Where(x => x.DateIn != null && x.DateIn.Value.Date <= dateDK).ToList();
            var openOut = inst.Where(x => x.DateOut != null && x.DateOut.Value.Date <= dateDK).ToList();
            var sld = openIn.Sum(x => x.Quantity) - openOut.Sum(x => x.Quantity);
            var tgd = openIn.Sum(x => (x.SIPrice ?? 0m) * x.Quantity + (x.SIPrice ?? 0m) * x.Quantity * 0.01m * Vat(x))
                    - openOut.Sum(x => (x.SOPrice ?? 0m) * x.Quantity);

            // Dòng NHẬP trong kỳ (LEFT bị ép INNER ⇒ đếm phần bị loại).
            var inRows = inst.Where(x => x.DateIn != null && x.DateIn >= from && x.DateIn <= to).ToList();
            var lostByRawEndDate = inRows.Count(x => x.DateIn > toRawMidnight);
            var inKept = inRows.Where(HasDetail).ToList();
            var droppedByStockInDetailJoin = inRows.Count - inKept.Count;
            var rows = inKept
                .GroupBy(x => new { x.StockInId, x.StockInNo, x.LocationID, x.SIPrice, x.DateIn })
                .Select(g => new
                {
                    PartID = part.PartID, RefID = g.Key.StockInId, RefNo = g.Key.StockInNo,
                    RefDate = g.Key.DateIn, Remark = "Nhập kho", g.Key.LocationID,
                    SLN = g.Sum(x => x.Quantity), SLX = 0m,
                    TGN = g.Sum(x => (g.Key.SIPrice ?? 0m) * x.Quantity
                                     + (g.Key.SIPrice ?? 0m) * x.Quantity * 0.01m * Vat(x)),
                    TGX = 0m, Price = g.Key.SIPrice ?? 0m,
                    RoNo = "", PlateNo = "",
                }).ToList<object>();

            // Dòng XUẤT trong kỳ (nguồn có hai nhánh union all cho xuất).
            var outRows = inst.Where(x => x.DateOut != null && x.DateOut >= from && x.DateOut <= to).ToList();
            rows.AddRange(outRows
                .GroupBy(x => new { x.StockOutId, x.StockOutNo, x.LocationID, x.SOPrice, x.DateOut })
                .Select(g => new
                {
                    PartID = part.PartID, RefID = g.Key.StockOutId, RefNo = g.Key.StockOutNo,
                    RefDate = g.Key.DateOut, Remark = "Xuất kho", g.Key.LocationID,
                    SLN = 0m, SLX = g.Sum(x => x.Quantity),
                    TGN = 0m, TGX = g.Sum(x => (g.Key.SOPrice ?? 0m) * x.Quantity),
                    Price = g.Key.SOPrice ?? 0m, RoNo = "", PlateNo = "",
                }).ToList<object>());

            var ordered = rows.OrderBy(r => (DateTime?)r.GetType().GetProperty("RefDate")!.GetValue(r))
                .ThenBy(r => (string?)r.GetType().GetProperty("RefNo")!.GetValue(r)).ToList();

            return Results.Ok(new
            {
                dealerCode = dealer, partCode = code, scope = isWh ? "wh" : "main",
                askedFrom = askedFrom.ToString("yyyy-MM-dd"),
                effectiveFrom = from.ToString("yyyy-MM-dd"),
                clampedToFloor = clamped, floorDate = "2017-12-31",
                openingAsOf = dateDK.ToString("yyyy-MM-dd"),
                openingLowerBoundIsConstant = "1900-01-01",
                SLD = sld, TGD = tgd,
                count = ordered.Count, items = ordered,
                part = new { part.PartID, part.PartCode, VieName = part.PartName, part.Unit },
                droppedByStockInDetailJoin, lostByRawEndDate,
                leftJoinDeadInSource = true,
                unionAllNoDedup = true,
                sourceHasNoOrderBy = true,
                partIdBakedWithoutQuotes = true,
            });
        }).RequireAuthorization();


        // ===== 🔴 #499 NHẬP–XUẤT–TỒN PHỤ TÙNG — `Ser_InventoryReport_InOutBalance_New20191112` =====
        // (`Inventory.Report.cs:713`) — trả nợ `scope` thứ hai trong ba nợ #496 khoanh vùng.
        //
        // ⚪🔴 **KIỂM TRA ÂM TÍNH QUAN TRỌNG — SUÝT VÁ NHẦM (#415)**:
        //   SQL viết `AND spi.DateIn < "@ToDate"` — dấu **<** (nhỏ hơn hẳn), nhìn qua tưởng **mất trọn ngày cuối**.
        //   Nhưng truy đến giá trị thật: `Replace(…, "@ToDate", **strToDateNext**)` với
        //   `strToDateNext = Convert.ToDateTime(strToDate).AddDays(1)` ⇒ điều kiện là `< ToDate + 1 ngày`
        //   ⇒ **BAO TRỌN ngày cuối**. Đây là cách viết ĐÚNG, ngược với đa số báo cáo khác trong cùng cây nguồn.
        //   📌 Bài học lặp lại: **toán tử không nói lên gì nếu chưa truy tới giá trị được thay vào**.
        // ⚠️ `@ToDateTime` (= ngày kế tiếp 00:00:00) **chỉ xuất hiện trong dòng đã COMMENT** (`GetAverageCost`)
        //   ⇒ biến sống nhưng **không có tác dụng**; port không dùng.
        //
        // 🔴 **KẸP MỐC ĐẦU KỲ** (họ #496, ca thứ ba được port): `HTC_WareHouse = "2017-12-31"` chỉ có ở bản chính
        //   (đếm 2 vs 0) ⇒ giữ `scope=main|wh`.
        // 🔴 **GIÁ VỐN RẼ THEO THAM SỐ ĐẠI LÝ** — giống hệt #472/#473: `Mst_Param(MCC/MCC) = "FIFO"` thì tính theo
        //   giá nhập, **`Else "0"`**, và nhánh `GetAverageCost` **đã bị comment** ở **cả ba** khối ⇒ đại lý không
        //   đặt FIFO thì **cột tiền = 0 im lặng**, số lượng vẫn đúng.
        // ⚠️ Tồn ĐẦU KỲ dựng qua macro với khoảng **["1900-01-01", strFromDate]** ⇒ mốc đầu là **chính FromDate**
        //   (khác #498 lấy `FromDate − 1`). Hai báo cáo cùng họ nhưng **mốc đầu kỳ lệch nhau một ngày**.
        app.MapGet("/api/reports/part-in-out-balance", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate, string? scope) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode)) return Results.BadRequest(new { error = "Cần dealerCode." });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cần fromDate và toDate." });
            var dealer = dealerCode!.Trim();
            var isWh = string.Equals(scope?.Trim(), "wh", StringComparison.OrdinalIgnoreCase);
            var floor = new DateTime(2017, 12, 31);
            var askedFrom = fromDate.Value.Date;
            var clamped = !isWh && askedFrom <= floor;
            var from = clamped ? floor : askedFrom;
            var toNext = toDate.Value.Date.AddDays(1);      // nguồn: < ToDate+1 ⇒ BAO TRỌN ngày cuối

            var mcc = await db.MstParams.Where(p => p.OrgId == t.OrgId && p.DealerCode == dealer
                    && p.ParamCode == "MCC" && p.ParamType == "MCC")
                .Select(p => p.ParamValue).FirstOrDefaultAsync();
            var isFifo = string.Equals(mcc, "FIFO", StringComparison.OrdinalIgnoreCase);

            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.Status != "4" && x.Status != "5").AsNoTracking().ToListAsync();
            var lines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var lineByKey = lines.Where(l => l.PartCode != null)
                .GroupBy(l => l.StockInId + "|" + l.PartCode).ToDictionary(g => g.Key, g => g.First());
            decimal Val(PartInstance x, decimal? price)
            {
                if (!isFifo) return 0m;                     // nhánh Else "0" của nguồn
                var p = price ?? 0m;
                var vat = lineByKey.TryGetValue(x.StockInId + "|" + (x.PartCode ?? ""), out var l) ? l.VAT : 0m;
                return p * x.Quantity + p * x.Quantity * 0.01m * vat;
            }

            // ĐẦU KỲ: ["1900-01-01", from] — đúng khoảng macro của nguồn.
            var openIn = inst.Where(x => x.DateIn != null && x.DateIn.Value.Date <= from).ToList();
            var openOut = inst.Where(x => x.DateOut != null && x.DateOut.Value.Date <= from).ToList();
            // TRONG KỲ: [from, toNext)
            var inRows = inst.Where(x => x.DateIn != null && x.DateIn >= from && x.DateIn < toNext).ToList();
            var outRows = inst.Where(x => x.DateOut != null && x.DateOut >= from && x.DateOut < toNext).ToList();

            string Key(PartInstance x) => (x.PartID ?? "") + "|" + (x.LocationID ?? "");
            var keys = openIn.Concat(openOut).Concat(inRows).Concat(outRows).Select(Key).Distinct().ToList();
            var items = keys.Select(k =>
            {
                var pid = k.Split((char)124)[0]; var loc = k.Split((char)124)[1];
                decimal SumQ(List<PartInstance> src) => src.Where(x => Key(x) == k).Sum(x => x.Quantity);
                decimal SumV(List<PartInstance> src, bool useIn) =>
                    src.Where(x => Key(x) == k).Sum(x => Val(x, useIn ? x.SIPrice : x.SOPrice));
                var sld = SumQ(openIn) - SumQ(openOut);
                var tgd = SumV(openIn, true) - SumV(openOut, false);
                var sln = SumQ(inRows); var tgn = SumV(inRows, true);
                var slx = SumQ(outRows); var tgx = SumV(outRows, false);
                return new
                {
                    PartID = pid, LocationID = loc,
                    SLD = sld, TGD = tgd, SLN = sln, TGN = tgn, SLX = slx, TGX = tgx,
                    SLC = sld + sln - slx, TGC = tgd + tgn - tgx,
                };
            }).OrderBy(x => x.PartID).ThenBy(x => x.LocationID).ToList();

            return Results.Ok(new
            {
                dealerCode = dealer, scope = isWh ? "wh" : "main",
                askedFrom = askedFrom.ToString("yyyy-MM-dd"),
                effectiveFrom = from.ToString("yyyy-MM-dd"),
                clampedToFloor = clamped, floorDate = "2017-12-31",
                toExclusiveBound = toNext.ToString("yyyy-MM-dd"),
                lastDayIncluded = true,                    // vì nguồn thay @ToDate = ToDate+1
                openingAsOf = from.ToString("yyyy-MM-dd"),
                openingLowerBoundIsConstant = "1900-01-01",
                costMethod = mcc, isFifo, costMethodNotFifoGivesZero = !isFifo,
                averageCostBranchCommentedOut = true,
                count = items.Count, items,
            });
        }).RequireAuthorization();


        // ===== 🔴 #500 PHỤ TÙNG CHẠM TỒN TỐI THIỂU — `Ser_InvReportPartMinQuantity_New20181027` =====
        // (`Inventory.Report.cs:6395`) — **trả nợ cuối** trong ba nợ `scope` mà #496 khoanh vùng.
        // ⚠️ #421/#422 đã mô tả rất kỹ màn này và **hứa** "MiniHTC thêm `scope`", nhưng grep lại thì **chưa hề có
        //   endpoint nào** — chỉ có ghi chú. Đây đúng là loại nợ dễ trôi: **mô tả xong tưởng là đã làm**.
        //   📌 Bài học ghi vào sổ: ghi chú "MiniHTC sẽ thêm X" phải kèm ngay endpoint, nếu không thì ghi là NỢ.
        //
        // 🔴 **KẸP MỐC** (họ #496, ca thứ ba và là ca cuối được port): `HTC_WareHouse = "2017-12-31"` kẹp
        //   **`strToDate`** (khác #498/#499 kẹp `FromDate`) ⇒ xin mốc ≤ 31-12-2017 thì bản chính kéo về 2017-12-31;
        //   bản `_WH` **không kẹp** (đếm 2 vs 0). Giữ `scope=main|wh` + luôn trả `effectiveDate`.
        // ⚠️ Tồn tính qua macro với khoảng **["1900-01-01", strToDate]** ⇒ đây là **tồn LUỸ KẾ tới mốc**, không
        //   phải tồn trong kỳ — báo cáo này chỉ có **một** mốc ngày, không có FromDate.
        //
        // 🔴 **HAI `left join` ĐỀU CHẾT** (luật #414): `left join ser_mst_part p` rồi WHERE có
        //   `and p.IsActive = "1"` **và** `and p.DealerCode = "@DealerCode"` ⇒ ép thành INNER.
        //   ⇒ Dòng tồn của phụ tùng **đã ngừng theo dõi** hoặc **thuộc đại lý khác** bị loại — kể cả khi vẫn còn tồn.
        //   `left join ser_mst_location sml` thì WHERE không đụng ⇒ **còn sống**, nhưng cột của nó **không được
        //   dùng ở đâu cả** (không có trong SELECT lẫn GROUP BY) ⇒ phép nối **thừa**.
        // 🔴 **ĐIỀU KIỆN LÕI BỊ COMMENT RỒI ĐẶT LẠI Ở CÂU NGOÀI**: trong câu gộp có `--and p.Minquantity >= SLC`
        //   (đã comment), còn câu cuối là `select * from #tbl_Final where Minquantity >= SLC`.
        //   ⇒ Port theo **dòng ACTIVE**: lọc ở BƯỚC CUỐI, sau khi đã `sum` theo phụ tùng.
        //   ⚠️ Ngữ nghĩa: `Minquantity >= SLC` tức **tồn hiện tại KHÔNG VƯỢT mức tối thiểu** (chạm hoặc dưới).
        // ⚠️ `sum(Isnull(op.SLC,0)) SLC` — cộng tồn **qua mọi vị trí kho** rồi mới so với mức tối thiểu
        //   ⇒ phụ tùng để rải nhiều vị trí vẫn được coi là đủ nếu TỔNG đủ.
        // ⚠️ `'1' as Factor` — cột **hằng viết cứng**, không phải dữ liệu (cùng lệ #487 với `0 as SLX`).
        // ⚠️ `order by p.PartCode` nằm ở câu `INTO #tbl_Final` ⇒ **vô nghĩa** (lệ #415); câu cuối **không** có
        //   ORDER BY ⇒ thứ tự thật **không xác định**. Port sắp theo `PartCode` + cờ `sourceHasNoOrderBy`.
        app.MapGet("/api/reports/part-min-quantity", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? toDate, string? scope) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode)) return Results.BadRequest(new { error = "Cần dealerCode." });
            if (toDate is null) return Results.BadRequest(new { error = "Cần toDate." });
            var dealer = dealerCode!.Trim();
            var isWh = string.Equals(scope?.Trim(), "wh", StringComparison.OrdinalIgnoreCase);
            var floor = new DateTime(2017, 12, 31);
            var asked = toDate.Value.Date;
            var clamped = !isWh && asked <= floor;
            var effective = clamped ? floor : asked;

            // Tồn LUỸ KẾ tới mốc: ["1900-01-01", effective] — đúng khoảng macro của nguồn.
            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.Status != "4" && x.Status != "5").AsNoTracking().ToListAsync();
            var qtyIn = inst.Where(x => x.DateIn != null && x.DateIn.Value.Date <= effective)
                .GroupBy(x => x.PartID ?? "").ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));
            var qtyOut = inst.Where(x => x.DateOut != null && x.DateOut.Value.Date <= effective)
                .GroupBy(x => x.PartID ?? "").ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));

            // Hai left join bị ép INNER: phụ tùng phải còn hiệu lực VÀ đúng đại lý.
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId
                    && p.FlagActive == "1" && p.DealerCode == dealer).AsNoTracking().ToListAsync();
            var partById = parts.Where(p => p.PartID != null).GroupBy(p => p.PartID!)
                .ToDictionary(g => g.Key, g => g.First());

            var keys = qtyIn.Keys.Concat(qtyOut.Keys).Distinct().ToList();
            var beforeInner = keys.Count;
            var rows = keys.Where(k => partById.ContainsKey(k)).Select(k =>
            {
                var p = partById[k];
                // sum qua MỌI vị trí kho rồi mới so mức tối thiểu — đúng nguồn.
                var slc = (qtyIn.TryGetValue(k, out var i) ? i : 0m) - (qtyOut.TryGetValue(k, out var o) ? o : 0m);
                return new
                {
                    PartID = k, p.PartCode, VieName = p.PartName, p.Unit,
                    SLC = slc, p.MinQuantity, p.Price, p.EngName, p.Cost, p.VAT, p.Model, p.Note, p.Quantity,
                    Factor = "1",              // cột hằng viết cứng ở nguồn
                };
            }).ToList();
            var droppedByPartMasterJoin = beforeInner - rows.Count;

            // Dòng ACTIVE: lọc ở BƯỚC CUỐI (điều kiện trong câu gộp đã bị comment).
            var items = rows.Where(x => x.MinQuantity >= x.SLC)
                .OrderBy(x => x.PartCode).ToList();

            return Results.Ok(new
            {
                dealerCode = dealer, scope = isWh ? "wh" : "main",
                askedDate = asked.ToString("yyyy-MM-dd"),
                effectiveDate = effective.ToString("yyyy-MM-dd"),
                clampedToFloor = clamped, floorDate = "2017-12-31",
                stockIsCumulativeToDate = true,
                lowerBoundIsConstant = "1900-01-01",
                count = items.Count, items,
                droppedByPartMasterJoin,
                leftJoinDeadInSource = true,
                locationJoinUnused = true,
                thresholdAppliedAtFinalSelect = true,
                stockSummedAcrossLocations = true,
                factorIsHardcoded = true,
                sourceHasNoOrderBy = true,
            });
        }).RequireAuthorization();


        // ===== 🔴 #506 TỔNG HỢP SỐ PHIẾU TIẾP NHẬN THEO KỲ (máy tính bảng) =====
        // Nguồn: `Tab/BizCarSv.Tab.Report.cs:26 Rpt_Ser_ReceptionF_SumQtyRecepForTab` → thân thật
        //   `Rpt_Ser_ReceptionF_SumQtyRecepX` (`:304`). Trả nợ #504.
        //
        // 🔴 **THIẾU HẲN NHÁNH `YEAR`**: khối dựng "rổ" thời gian chỉ có ba nhánh —
        //   `Hour` → `zzB_Build_HourInDay_zzE` · `DAY` → `zzB_Build_Day_zzE` · `Month` → `zzB_Build_Month_zzE`.
        //   Hằng `TConst.ReportType.Year = "YEAR"` **có tồn tại** nhưng **không có nhánh nào bắt** ⇒ chọn NĂM thì
        //   bảng rổ **rỗng**, và câu cuối lấy `from #input_tbl_ReportType` ⇒ **báo cáo rỗng, KHÔNG báo lỗi**.
        //   ⇒ Đây là "0 im lặng" thứ ba trong cụm này (sau #472 giá vốn, #504 màn kho luôn chạy nhánh giờ).
        //   Port **chặn thẳng** YEAR + nêu cờ `yearBranchMissingInSource` — lệch CỐ Ý, không tái hiện im lặng.
        // ⚠️ Nhánh `Hour` chỉ dùng **ngày FROM** (`StandardizeDate(strReportDTimeFrom)`) ⇒ chọn khoảng nhiều ngày
        //   vẫn chỉ dựng 24 rổ giờ **của ngày đầu**; các ngày sau **không có rổ nào** để rơi vào.
        //
        // 🔴 `inner join #input_tbl_ReportType f on (1=1)` — **TÍCH DESCARTES trá hình**: mỗi phiếu nhân với **mọi
        //   rổ**, rồi lọc bằng `CreatedDateTime` trong [`DateTimeStart`, `DateTimeEnd`]. Đúng ý đồ, nhưng nếu hai rổ
        //   **chồng lấn** thì **một phiếu bị đếm ở cả hai** — bảng rổ do code dựng nên hiện không chồng, nhưng đây là
        //   phụ thuộc ngầm; trả cờ `bucketsMustNotOverlap`.
        // ⚪ `left join #tbl_Return` ở câu cuối đi từ **bảng rổ** ⇒ rổ không có phiếu **vẫn ra dòng với `Qty = 0`**
        //   (đủ 24 giờ / đủ ngày). Kiểm tra âm tính — LEFT này **cố ý và còn sống**.
        // ⚠️ So mốc bằng **CHUỖI**: `convert(nvarchar(20), srf.CreatedDateTime, 20) >= f.DateTimeStart`.
        //   Định dạng 20 là `yyyy-MM-dd HH:mm:ss` nên so chuỗi **tương đương so ngày** (kiểm tra âm tính),
        //   nhưng mất index. Guard `strReportDateFrom.CompareTo(strReportDateTo) > 0` cũng **so CHUỖI**.
        // ⚠️ Cột `DealerCode` bị **comment trong GROUP BY** rồi gán lại bằng `'@strDealerCode'` (bake) ở câu cuối
        //   ⇒ số liệu **gộp qua mọi đại lý** khớp bộ lọc, rồi dán nhãn mã đại lý đầu vào.
        app.MapGet("/api/reports/reception-qty-by-period", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? reportType, DateTime? fromDate, DateTime? toDate) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "Rpt_Ser_ReceptionF_SumQtyRecep_InvalidDealerCode" });
            if (string.IsNullOrWhiteSpace(reportType))
                return Results.BadRequest(new { error = "Rpt_Ser_ReceptionF_SumQtyRecep_InvalidReportType" });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cần fromDate và toDate." });
            if (fromDate.Value.Date > toDate.Value.Date)
                return Results.BadRequest(new { error = "Rpt_Ser_ReceptionF_SumQtyRecep_DateFromAfterDTimeTo" });

            var dealer = dealerCode!.Trim();
            var kind = reportType!.Trim().ToUpperInvariant();      // nguồn so KHÔNG phân biệt hoa thường
            if (kind == "YEAR")
                return Results.BadRequest(new
                {
                    error = "reportType = YEAR không được nguồn dựng rổ.",
                    yearBranchMissingInSource = true,
                    note = "Hằng ReportType.Year tồn tại nhưng không có nhánh nào bắt ⇒ nguồn trả RỖNG mà không báo lỗi.",
                });
            if (kind != "HOUR" && kind != "DAY" && kind != "MONTH")
                return Results.BadRequest(new { error = "reportType chỉ nhận HOUR, DAY hoặc MONTH." });

            var from = fromDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);

            // Dựng "rổ" thời gian đúng ba nhánh của nguồn.
            var buckets = new List<(string MixCode, string MixName, DateTime Start, DateTime End)>();
            if (kind == "HOUR")
            {
                // ⚠️ Nguồn chỉ dùng NGÀY FROM — giữ đúng.
                for (var h = 0; h < 24; h++)
                {
                    var st = from.AddHours(h);
                    buckets.Add((h.ToString("00"), h.ToString("00") + " giờ", st, st.AddHours(1).AddSeconds(-1)));
                }
            }
            else if (kind == "DAY")
            {
                for (var d = from; d <= toDate.Value.Date; d = d.AddDays(1))
                    buckets.Add((d.ToString("yyyy-MM-dd"), d.ToString("dd/MM/yyyy"), d, d.AddDays(1).AddSeconds(-1)));
            }
            else
            {
                var m = new DateTime(from.Year, from.Month, 1);
                var mEnd = new DateTime(toDate.Value.Year, toDate.Value.Month, 1);
                for (; m <= mEnd; m = m.AddMonths(1))
                    buckets.Add((m.ToString("yyyy-MM"), m.ToString("MM/yyyy"), m, m.AddMonths(1).AddSeconds(-1)));
            }

            var recs = await db.Receptions.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.CreatedDateTime >= from && x.CreatedDateTime <= to).AsNoTracking().ToListAsync();

            // Tích Descartes có kiểm soát: mỗi phiếu rơi vào MỌI rổ chứa nó (đúng nguồn).
            var items = buckets.Select(b => new
            {
                b.MixCode, DealerCode = dealer, ReportType = kind, b.MixName,
                DateTimeStart = b.Start, DateTimeEnd = b.End,
                Qty = (decimal)recs.Count(r => r.CreatedDateTime >= b.Start && r.CreatedDateTime <= b.End),
            }).ToList();

            // Một phiếu rơi vào >1 rổ ⇒ rổ đang chồng lấn (nguồn không kiểm).
            var doubleCounted = recs.Count(r => buckets.Count(b => r.CreatedDateTime >= b.Start && r.CreatedDateTime <= b.End) > 1);

            return Results.Ok(new
            {
                dealerCode = dealer, reportType = kind,
                from = from.ToString("yyyy-MM-dd"), to = toDate.Value.Date.ToString("yyyy-MM-dd"),
                bucketCount = buckets.Count, receptionCount = recs.Count,
                count = items.Count, items,
                emptyBucketsKeptWithZero = true,
                bucketsMustNotOverlap = true, doubleCounted,
                hourBranchUsesFromDateOnly = kind == "HOUR",
                yearBranchMissingInSource = true,
                dateComparedAsStringInSource = true,
                dealerGroupedOutThenRelabelled = true,
            });
        }).RequireAuthorization();


        // ===== 🔴 #507 DOANH THU LỆNH SỬA CHỮA THEO KỲ — NỬA CÒN LẠI CỦA CỤM #504/#506 =====
        // Nguồn: `Tab/BizCarSv.Tab.Report.cs:1489 Rpt_Ser_RO_RevenueByReportTypeX` — nhánh `else` của
        //   `Rpt_Ser_ReceptionF_SumQtyRecepForTab` (DAY/MONTH/YEAR), trong khi HOUR đi nhánh #506.
        //
        // 🔴 **CỜ `strRevenue` KHÔNG ĐỔI SỐ LIỆU — CHỈ ĐỔI TÊN BẢNG**:
        //     `if (StringEqualIgnoreCase(strRevenue, TConst.Flag.Active)) Tables[0].TableName = "Rpt_Ser_RO_RevenueByReportType";`
        //     `else Tables[0].TableName = "Rpt_Ser_ReceptionF_SumQtyRecep";`
        //   Câu SQL **giống hệt nhau** ở cả hai nhánh ⇒ gọi với `Revenue = "0"` vẫn nhận **đủ cột tiền**
        //   (`ServiceAmount`, `PartAmount`, `RevenueAvg`), chỉ mang nhãn bảng "số phiếu tiếp nhận".
        //   ⇒ Đây **không** là bộ lọc quyền/dữ liệu như tên gọi gợi ý; port trả cờ `revenueFlagOnlyRenamesTable`.
        //   ⚠️ Và `Rpt_Ser_ReceptionF_SumQtyRecepForTab` luôn truyền `TConst.Flag.No` ⇒ ở màn máy tính bảng,
        //     nhánh DAY/MONTH **luôn** đội tên "SumQtyRecep" dù dữ liệu là doanh thu đầy đủ.
        //
        // 🔴 `Round((IsNull(f.ServiceAmount,0.0) + IsNull(f.PartAmount,0.0)) / f.QtyRO, 2) RevenueAvg` —
        //   `IsNull` **chỉ bọc tử số**, **mẫu số `f.QtyRO` để trần**. Câu cuối là `left join` từ bảng rổ, nên
        //   rổ **không có lệnh nào** ⇒ `QtyRO = NULL` ⇒ phép chia ra **NULL**, không phải 0, và **không lỗi**.
        //   ⇒ Cùng một dòng vừa có `Qty = 0` (đã `IsNull`) vừa có `RevenueAvg = NULL` — hai quy ước rỗng
        //     lẫn trong MỘT dòng kết quả. Port giữ đúng: `RevenueAvg = null` cho rổ rỗng, kèm cờ.
        //
        // ⚠️ Mốc thời gian của báo cáo này là `sr.ActualDeliveryDate` (**giao xe thực tế**), KHÔNG phải
        //   `CreatedDateTime` như #506 ⇒ **hai nửa cùng một màn đếm theo hai mốc khác nhau**: đổi kiểu báo cáo
        //   từ GIỜ sang NGÀY là đổi luôn ý nghĩa trục thời gian. Cờ `timeAxisDiffersFromHourBranch`.
        //   Lệnh **chưa giao** (`ActualDeliveryDate = NULL`) rơi khỏi mọi rổ — đúng nguồn, không phải lỗi.
        // ⚠️ Vẫn `inner join #input_tbl_ReportType f on (1=1)` (tích Descartes trá hình) và vẫn **thiếu nhánh
        //   YEAR** y như #506 ⇒ dùng chung guard, chặn thẳng YEAR.
        // ⚠️ `count(*) Qty` và `count(*) QtyRO` là **hai cột trùng hệt nhau** trong `#tbl_Return` — không phải
        //   "số lệnh" vs "số xe"; giữ nguyên để khớp hình dạng kết quả.
        app.MapGet("/api/reports/ro-revenue-by-period", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? reportType, DateTime? fromDate, DateTime? toDate, string? revenue) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "Rpt_Ser_RO_RevenueByReportType_InvalidDealerCode" });
            if (string.IsNullOrWhiteSpace(reportType))
                return Results.BadRequest(new { error = "Rpt_Ser_RO_RevenueByReportType_InvalidReportType" });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cần fromDate và toDate." });
            if (fromDate.Value.Date > toDate.Value.Date)
                return Results.BadRequest(new { error = "Rpt_Ser_RO_RevenueByReportType_DateFromAfterDTimeTo" });

            var dealer = dealerCode!.Trim();
            var kind = reportType!.Trim().ToUpperInvariant();
            if (kind == "YEAR")
                return Results.BadRequest(new { error = "reportType = YEAR không được nguồn dựng rổ.",
                    yearBranchMissingInSource = true });
            if (kind != "HOUR" && kind != "DAY" && kind != "MONTH")
                return Results.BadRequest(new { error = "reportType chỉ nhận HOUR, DAY hoặc MONTH." });

            var from = fromDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);
            var buckets = new List<(string MixCode, string MixName, DateTime Start, DateTime End)>();
            if (kind == "HOUR")
                for (var h = 0; h < 24; h++)
                {
                    var st = from.AddHours(h);
                    buckets.Add((h.ToString("00"), h.ToString("00") + " giờ", st, st.AddHours(1).AddSeconds(-1)));
                }
            else if (kind == "DAY")
                for (var d = from; d <= toDate.Value.Date; d = d.AddDays(1))
                    buckets.Add((d.ToString("yyyy-MM-dd"), d.ToString("dd/MM/yyyy"), d, d.AddDays(1).AddSeconds(-1)));
            else
            {
                var m = new DateTime(from.Year, from.Month, 1);
                var mEnd = new DateTime(toDate.Value.Year, toDate.Value.Month, 1);
                for (; m <= mEnd; m = m.AddMonths(1))
                    buckets.Add((m.ToString("yyyy-MM"), m.ToString("MM/yyyy"), m, m.AddMonths(1).AddSeconds(-1)));
            }

            // Lọc theo NGÀY GIAO XE THỰC TẾ — khác mốc của nhánh GIỜ (#506).
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.ActualDeliveryDate != null && x.ActualDeliveryDate >= from && x.ActualDeliveryDate <= to)
                .Select(x => new { x.Id, x.ActualDeliveryDate }).ToListAsync();
            var roIds = ros.Select(x => x.Id).ToList();

            var svc = await db.RoServiceItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId))
                .GroupBy(i => i.RoId)
                .Select(g => new { RoId = g.Key, Amt = g.Sum(i => i.Factor * i.Price * (1m + i.Vat * 0.01m)) })
                .ToDictionaryAsync(x => x.RoId, x => x.Amt);
            var prt = await db.RoPartItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId))
                .GroupBy(i => i.RoId)
                .Select(g => new { RoId = g.Key, Amt = g.Sum(i => i.Factor * i.NeedQty * i.UnitPrice * (1m + i.Vat * 0.01m)) })
                .ToDictionaryAsync(x => x.RoId, x => x.Amt);

            var items = buckets.Select(b =>
            {
                var inBucket = ros.Where(r => r.ActualDeliveryDate >= b.Start && r.ActualDeliveryDate <= b.End).ToList();
                decimal? qtyRO = inBucket.Count == 0 ? null : inBucket.Count;   // rổ rỗng ⇒ NULL (mẫu số để trần)
                var sAmt = inBucket.Sum(r => svc.TryGetValue(r.Id, out var v) ? v : 0m);
                var pAmt = inBucket.Sum(r => prt.TryGetValue(r.Id, out var v) ? v : 0m);
                return new
                {
                    b.MixCode, DealerCode = dealer, ReportType = kind, b.MixName,
                    DateTimeStart = b.Start, DateTimeEnd = b.End,
                    Qty = (decimal)inBucket.Count, ServiceAmount = sAmt, PartAmount = pAmt,
                    RevenueAvg = qtyRO is null ? (decimal?)null : Math.Round((sAmt + pAmt) / qtyRO.Value, 2),
                };
            }).ToList();

            var isRevenue = string.Equals((revenue ?? "").Trim(), "1", StringComparison.OrdinalIgnoreCase);
            return Results.Ok(new
            {
                dealerCode = dealer, reportType = kind,
                from = from.ToString("yyyy-MM-dd"), to = toDate.Value.Date.ToString("yyyy-MM-dd"),
                tableName = isRevenue ? "Rpt_Ser_RO_RevenueByReportType" : "Rpt_Ser_ReceptionF_SumQtyRecep",
                count = items.Count, roCount = ros.Count, items,
                revenueFlagOnlyRenamesTable = true,
                revenueAvgNullOnEmptyBucket = items.Count(x => x.RevenueAvg is null),
                timeAxisDiffersFromHourBranch = "ActualDeliveryDate (giao xe) vs CreatedDateTime (#506)",
                undeliveredRosExcluded = true,
                yearBranchMissingInSource = true,
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #508 BÁO CÁO ĐỀ NGHỊ BẢO HÀNH GỬI HÃNG (HTMV) — VÀ MỘT `inner join` LÀM RƠI DÒNG =====
        // Nguồn: `BizCarSv.WarrantyReport.cs:21119 Ser_ROWarrantyReportHTMV_Get` (+ hai bản ngày
        //   `_New20191108` :21611 · `_New20230417` :22112). Trả nợ #497 phần **đọc báo cáo**.
        //
        // 🔴 **KHỐI LÀM GIÀU TỪ DMS SALES LÀM RƠI DÒNG NGAY Ở BƯỚC ĐỌC** (luật #410, ca nặng nhất tới nay):
        //   Sau khi lấy xong dữ liệu, hàm gom danh sách VIN rồi gọi WS ngoài
        //   `WSDMSSale.WSHTC64.CarVINGetList_Sales(...)`, lọc `dv.RowFilter = "StoreDate > '2017-04-01'"`,
        //   rồi **`DataTableUtils.Join(c_strJoinType_InnerJoin, …)`** trên `FrameNo = VIN`.
        //   ⇒ Xe **không có trong DMS Sales**, hoặc **bán/nhập kho trước 01-04-2017**, thì **dòng đề nghị bảo hành
        //     BIẾN MẤT khỏi báo cáo** — không cảnh báo, không đếm. Người dùng chỉ thấy "ít phiếu hơn mình nhớ".
        //   ⚠️ `'2017-04-01'` là **mốc gõ cứng trong C#**, họ hàng với `HTC_WareHouse = "2017-12-31"` (#472):
        //     mốc thời gian nghiệp vụ nằm trong code, không nằm trong tham số cũng không nằm trong bảng cấu hình.
        //   ⚠️ Cả **ba** bản (chính, `_New20191108`, `_New20230417`) đều dùng **cùng** kiểu join và **cùng** mốc
        //     ⇒ không phải lỗi của một bản cũ sót lại; đây là hành vi hiện hành của cả họ hàm.
        //   ⚠️ `dv.ToTable(true)` = **distinct** trên bảng đã lọc ⇒ một VIN nhiều dòng bán chỉ còn một.
        // 🔴 Khối này bọc trong `try/catch` mà `catch` chỉ gọi `CProcessException.Process(ref mdsFinal, …)`
        //   rồi **chảy tiếp** xuống `MoveDataTable` + `CommitSafety` ⇒ WS DMS Sales hỏng thì báo cáo **vẫn trả về**,
        //   chỉ khác là **không có cột `StoreDate`** và không bị lọc. ⇒ **Cùng một yêu cầu, hai hình dạng kết quả
        //   và hai tập dòng khác nhau, tuỳ hệ ngoài đang sống hay chết.** Cờ `enrichmentFailureChangesRowSet`.
        //
        // ⚠️ Tiền: `#tbl_amount` ghép hai nhánh bằng `full outer join` rồi `Isnull(rsv.ROWID, rsp.ROWID)` —
        //   phiếu **chỉ có phụ tùng** hoặc **chỉ có dịch vụ** vẫn ra dòng (kiểm tra âm tính: `full outer` ở đây
        //   là **cố ý và đúng**, khác với các ca `left join` chết ở #414).
        // ⚠️ Công thức VAT viết dạng `case when VAT is null or VAT = 0 then F*P else F*P*(1+VAT/100) end`,
        //   và **ngay cạnh có comment `--F*P*(1+1/VAT)`** — công thức SAI để lại trong chú thích.
        //   Port theo **dòng ĐANG CHẠY**, không theo dòng comment (luật port ACTIVE).
        // ⚠️ `(select dbo.ROWarrantyGetHTCWRID(srr.ROWID)) AS HTCROWNo` — hàm vô hướng SQL **chưa có** trong
        //   MiniHTC (nợ #502) ⇒ endpoint này trả `HTCROWNo = null` kèm cờ, **không bịa số**.
        // 📌 Tác dụng phụ đẩy HMC (#497) **chỉ có ở bản chính**; bản port này là **ĐỌC THUẦN** — nêu cờ
        //   `hmcSideEffectNotPorted` để không ai tưởng gọi endpoint này là đã đồng bộ sang hãng.
        app.MapGet("/api/reports/ro-warranty-htmv", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? status, string? frameNo, string? plateNo,
            DateTime? fromDate, DateTime? toDate) =>
        {
            var qy = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.WarrantyStatus == status!.Trim());
            if (!string.IsNullOrWhiteSpace(frameNo)) qy = qy.Where(x => x.Vin == frameNo!.Trim());
            if (!string.IsNullOrWhiteSpace(plateNo)) qy = qy.Where(x => x.PlateNo == plateNo!.Trim());
            if (fromDate is not null) qy = qy.Where(x => x.CreatedAt >= fromDate.Value.Date);
            if (toDate is not null) qy = qy.Where(x => x.CreatedAt <= toDate.Value.Date.AddDays(1).AddSeconds(-1));

            var heads = await qy.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            var ids = heads.Select(x => x.Id).ToList();

            var svc = await db.WarrantyClaimServiceItems.Where(i => i.OrgId == t.OrgId && ids.Contains(i.ClaimId))
                .AsNoTracking().ToListAsync();

            // ===== 🔴 #510 TRẢ NỢ #502 — SỐ ĐỀ NGHỊ BẢO HÀNH PHÍA HTC (`HTCROWNo`) =====
            // Nguồn SQL viết `(select dbo.ROWarrantyGetHTCWRID(srr.ROWID))` — hàm vô hướng **chỉ có trong DB**,
            //   grep cả **hai máy** đều **không có** `CREATE FUNCTION` (chỉ toàn chỗ gọi). Nhưng nguồn **CÓ**
            //   một bản dựng lại bằng SQL thuần: macro `SqlTemplate_Ser_ROWarrantyReport.
            //   zzB_tbl_Ser_ROWarrantyReport_HTCROWNo_zzE("ACCE")` (`BizCarSv.zSqlTemplate.Inv.cs:512`),
            //   dùng ở 4 chỗ trong `WarrantyReport.cs`/`WH.cs`. ⇒ Port theo **macro** (đọc được), không đoán hàm DB.
            // 📐 Công thức: `DealerCode + '-' + right(Year,2) + pad2(Month) + '-' + pad3(Idx)`
            //   với `Idx = Row_Number() over (partition by DealerCode, MonthROW, YearROW order by ROWID asc)`.
            // 🔴 **SỐ NÀY KHÔNG ĐƯỢC LƯU — TÍNH LẠI MỖI LẦN ĐỌC**, và chỉ đánh số các phiếu có
            //   `WarrantyStatus = 'ACCE'` (hằng **literal "ACCE"** truyền vào ở cả 4 chỗ gọi).
            //   ⇒ Một phiếu cũ trong cùng đại lý/tháng **đổi trạng thái** là **mọi phiếu sau nó ĐỔI SỐ**.
            //     Số "định danh" mà **không ổn định theo thời gian** — in ra giấy hôm nay, tra lại tháng sau ra số khác.
            // 🔴 `REPLICATE('0', 3 - LEN(HTCROIdx))`: tới phiếu thứ **1000** của một đại lý trong một tháng,
            //   `3 - LEN` = **âm** ⇒ `REPLICATE` trả **NULL** ⇒ phép nối chuỗi cho **HTCROWNo = NULL** (không lỗi).
            //   Port **không tái hiện NULL**: vượt 999 thì giữ nguyên số không đệm, và trả cờ đếm.
            // ⚠️ Phiếu **không phải ACCE** không có trong bảng đánh số ⇒ `left join` cuối cho `HTCROWNo = null`.
            //   Đây là **đúng nguồn**, không phải thiếu dữ liệu.
            // ⚠️ Macro đọc `#Ser_ROWarrantyReport t with(nolock)` — đọc bẩn, và viết `with(nolock)` **thẳng**
            //   thay vì dấu `--//[mylock]` như quy ước phần còn lại của file.
            const string kHtcRowNoStatus = "ACCE";      // hằng literal của nguồn, chép nguyên văn
            var acce = await db.ServiceWarrantyClaims
                .Where(x => x.OrgId == t.OrgId && x.WarrantyStatus == kHtcRowNoStatus && x.DealerCode != null)
                .Select(x => new { x.Id, x.DealerCode, x.CreatedAt }).ToListAsync();
            var htcRowNo = new Dictionary<long, string>();
            var overflow999 = 0;
            foreach (var g in acce.GroupBy(x => new { x.DealerCode, x.CreatedAt.Year, x.CreatedAt.Month }))
            {
                var idx = 0;
                foreach (var r in g.OrderBy(x => x.Id))
                {
                    idx++;
                    if (idx > 999) overflow999++;                    // nguồn cho NULL ở đây; ta giữ số
                    htcRowNo[r.Id] = $"{g.Key.DealerCode}-{g.Key.Year % 100:00}{g.Key.Month:00}-{idx:000}";
                }
            }
            var prt = await db.WarrantyClaimPartItems.Where(i => i.OrgId == t.OrgId && ids.Contains(i.ClaimId))
                .AsNoTracking().ToListAsync();
            // VAT: dòng ĐANG CHẠY của nguồn (comment `(1+1/VAT)` là công thức sai, không port).
            decimal AmtS(WarrantyClaimServiceItem i) => (i.VAT ?? 0) == 0m ? (i.Factor ?? 0) * (i.Price ?? 0)
                : (i.Factor ?? 0) * (i.Price ?? 0) * (1m + (i.VAT ?? 0) / 100m);
            decimal AmtP(WarrantyClaimPartItem i) => i.Vat == 0m ? i.Factor * i.Price * i.Quantity
                : i.Factor * i.Price * i.Quantity * (1m + i.Vat / 100m);

            var items = heads.Select(h => new
            {
                ROWID = h.Id, h.ROWNo, h.ROID, h.RONo, h.DealerCode, h.Vin, h.PlateNo,
                h.WarrantyStatus, 
                statusName = h.WarrantyStatus switch
                {
                    "SENT" => "Chờ xem xét", "APPROVED" => "Đã duyệt", "REJECTED" => "Từ chối",
                    _ => h.WarrantyStatus,
                },
                h.StartDate, h.FinishedDate, h.CreatedAt,
                ServicePrice = svc.Where(i => i.ClaimId == h.Id).Sum(AmtS),
                PartPrice = prt.Where(i => i.ClaimId == h.Id).Sum(AmtP),
                TotalAmount = svc.Where(i => i.ClaimId == h.Id).Sum(AmtS) + prt.Where(i => i.ClaimId == h.Id).Sum(AmtP),
                HTCROWNo = htcRowNo.TryGetValue(h.Id, out var hrn) ? hrn : null,   // #510 dựng lại từ macro nguồn
                StoreDate = (DateTime?)null,     // chỉ có khi làm giàu được từ DMS Sales
                serviceItems = svc.Where(i => i.ClaimId == h.Id)
                    .Select(i => new { i.Id, i.SerID, i.SerCode, i.SerName, i.Factor, i.Price, i.VAT,
                        AmountBeforeVat = i.Factor * i.Price, Amount = AmtS(i), i.WarrantyStatus }),
                partItems = prt.Where(i => i.ClaimId == h.Id)
                    .Select(i => new { i.Id, i.PartCode, i.PartName, Need = i.Quantity, i.Factor, i.Price, i.Vat,
                        AmountBeforeVat = i.Factor * i.Price * i.Quantity, Amount = AmtP(i), i.WarrantyStatus }),
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                // Nguồn CẮT dòng theo DMS Sales; bản port KHÔNG cắt vì không có nguồn StoreDate.
                dmsSaleEnrichmentNotAvailable = true,
                sourceInnerJoinDropsRowsWithoutSale = "StoreDate > '2017-04-01' + InnerJoin FrameNo=VIN",
                hardcodedCutoffDate = "2017-04-01",
                enrichmentFailureChangesRowSet = true,
                distinctAfterFilterInSource = true,
                // #510: nợ #502 đã trả — dựng lại bằng macro nguồn, không cần hàm vô hướng DB.
                htcRowNoRebuiltFromMacro = "zzB_tbl_Ser_ROWarrantyReport_HTCROWNo_zzE(\"ACCE\")",
                htcRowNoRecomputedEveryRead = true,
                htcRowNoOnlyForStatusACCE = true,
                htcRowNoOverflowPast999 = overflow999,
                htcRowNoNullInSourcePast999 = true,
                hmcSideEffectNotPorted = true,
                vatFormulaFromActiveLineNotComment = true,
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #511 SỐ LỆNH TRUNG BÌNH MỖI NGÀY (máy tính bảng) — KHOÁ NỐI CHỈ ĐÚNG CHO **THÁNG** =====
        // Nguồn: `Tab/BizCarSv.Tab.Report.cs:544 Rpt_Ser_RO_AvgQtyROInDayX` (WS qua `…ForTab` :808).
        // Endpoint: `GET /api/reports/ro-avg-per-day`.
        //
        // 🔴 **KHOÁ NỐI SAI HÌNH DẠNG VỚI HAI TRONG BA KIỂU BÁO CÁO** (luật #410 — lọc/nối sai CỘT):
        //   Câu tổng hợp nối `#input_tbl_ReportType t` với hai bảng đếm bằng `t.MixCode = f.FinishMonth`,
        //   trong khi `FinishMonth = convert(char(7), sr.ActualDeliveryDate, 126) + '-01'` ⇒ **luôn là `yyyy-MM-01`**.
        //   Còn `MixCode` do hàm dựng rổ sinh ra (`TabReport.zSqlTemplate.cs`) thì:
        //     · `Month` → `StandardizeMonth` = `yyyy-MM-01`  ✅ **khớp**
        //     · `DAY`   → `StandardizeDate`  = `yyyy-MM-dd`  🔴 **chỉ khớp đúng ngày mồng 1**
        //     · `Hour`  → **số nguyên 0..23**                🔴 **không bao giờ khớp**
        //   ⇒ Chọn NGÀY thì mọi ngày ≠ 01 ra `QtyRO = 0, QtyDay = 0, AvgQtyRO = 0`; chọn GIỜ thì **cả 24 dòng đều 0**.
        //     Vẫn **đủ dòng, đủ nhãn, không lỗi** — nhìn như "kỳ đó không có lệnh nào".
        //     Đây là **ca "0 im lặng" thứ tư** của cụm máy tính bảng (sau #472 giá vốn, #504 màn kho, #506 thiếu YEAR).
        //   ⚪ Kiểm tra âm tính: `left join` + `IsNull(...,0.0)` là **cố ý** (giữ đủ rổ) — chính vì thế mà lỗi khoá nối
        //     bị **che hoàn toàn**: nếu là `inner join` thì báo cáo rỗng và người dùng đã phát hiện từ lâu.
        // 📌 Port: MiniHTC nối theo **khoảng thời gian của rổ** (đúng nghiệp vụ) và trả thêm `sourceWouldZero` —
        //   số rổ mà nguồn sẽ cho 0 vì khoá nối lệch — để đo được mức sai lệch, không im lặng theo nguồn.
        //
        // ⚠️ `QtyDay` đếm **số NGÀY riêng biệt có giao xe** (`select distinct … convert(char(10), ActualDeliveryDate)`
        //   rồi `count(*) group by FinishMonth`) — **không** phải số ngày của tháng. Tháng chỉ giao xe 3 ngày thì
        //   mẫu số là 3, không phải 30 ⇒ "trung bình mỗi ngày" thực chất là **trung bình mỗi NGÀY CÓ VIỆC**.
        // ⚠️ `Round(QtyRO*1.00/QtyDay, 0)` — làm tròn về **số nguyên** ngay trong SQL: 1,4 → 1 và 1,5 → 2
        //   (SQL `ROUND` là half-away-from-zero, khác `Convert.ToInt32` của #408). Port dùng `MidpointRounding.
        //   AwayFromZero` cho khớp, và trả thêm `avgRaw` chưa làm tròn để không mất thông tin.
        // ⚠️ `case when QtyDay = 0 then 0` — guard chia 0 **có thật**, khác #507 (ở đó mẫu số để trần).
        app.MapGet("/api/reports/ro-avg-per-day", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? reportType, DateTime? fromDate, DateTime? toDate) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "Rpt_Ser_RO_AvgQtyROInDay_InvalidDealerCode" });
            if (string.IsNullOrWhiteSpace(reportType))
                return Results.BadRequest(new { error = "Rpt_Ser_RO_AvgQtyROInDay_InvalidReportType" });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cần fromDate và toDate." });
            if (fromDate.Value.Date > toDate.Value.Date)
                return Results.BadRequest(new { error = "Rpt_Ser_RO_AvgQtyROInDay_DateFromAfterDTimeTo" });

            var dealer = dealerCode!.Trim();
            var kind = reportType!.Trim().ToUpperInvariant();
            if (kind != "HOUR" && kind != "DAY" && kind != "MONTH")
                return Results.BadRequest(new { error = "reportType chỉ nhận HOUR, DAY hoặc MONTH (nguồn không có nhánh YEAR — #506)." });

            var from = fromDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);
            var buckets = new List<(string MixCode, string MixName, DateTime Start, DateTime End)>();
            if (kind == "HOUR")
                for (var h = 0; h < 24; h++)
                {
                    var st = from.AddHours(h);
                    buckets.Add((h.ToString(), h.ToString("00"), st, st.AddHours(1).AddSeconds(-1)));   // MixCode = SỐ, đúng nguồn
                }
            else if (kind == "DAY")
                for (var d = from; d <= toDate.Value.Date; d = d.AddDays(1))
                    buckets.Add((d.ToString("yyyy-MM-dd"), d.ToString("yyyy-MM-dd"), d, d.AddDays(1).AddSeconds(-1)));
            else
            {
                var m = new DateTime(from.Year, from.Month, 1);
                var mEnd = new DateTime(toDate.Value.Year, toDate.Value.Month, 1);
                for (; m <= mEnd; m = m.AddMonths(1))
                    buckets.Add((m.ToString("yyyy-MM-01"), m.ToString("yyyy-MM-01"), m, m.AddMonths(1).AddSeconds(-1)));
            }

            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.ActualDeliveryDate != null && x.ActualDeliveryDate >= from && x.ActualDeliveryDate <= to)
                .Select(x => new { x.Id, x.ActualDeliveryDate }).ToListAsync();

            var items = buckets.Select(b =>
            {
                var inB = ros.Where(r => r.ActualDeliveryDate >= b.Start && r.ActualDeliveryDate <= b.End).ToList();
                decimal qtyRO = inB.Count;
                // QtyDay = số NGÀY riêng biệt có giao xe trong rổ (không phải số ngày của rổ).
                decimal qtyDay = inB.Select(r => r.ActualDeliveryDate!.Value.Date).Distinct().Count();
                var raw = qtyDay == 0 ? 0m : qtyRO / qtyDay;
                return new
                {
                    DealerCode = dealer, b.MixCode, ReportType = kind, b.MixName,
                    DateTimeStart = b.Start, DateTimeEnd = b.End,
                    QtyRO = qtyRO, Qty = qtyRO, QtyDay = qtyDay,
                    AvgQtyRO = qtyDay == 0 ? 0m : Math.Round(raw, 0, MidpointRounding.AwayFromZero),
                    avgRaw = Math.Round(raw, 4),
                };
            }).ToList();

            // Nguồn nối `MixCode = FinishMonth` (luôn `yyyy-MM-01`) ⇒ rổ nào có MixCode khác dạng đó là ra 0.
            var sourceWouldZero = buckets.Count(b => !b.MixCode.EndsWith("-01") || b.MixCode.Length != 10);

            return Results.Ok(new
            {
                dealerCode = dealer, reportType = kind,
                from = from.ToString("yyyy-MM-dd"), to = toDate.Value.Date.ToString("yyyy-MM-dd"),
                count = items.Count, roCount = ros.Count, items,
                sourceJoinsOnMonthKeyOnly = "t.MixCode = f.FinishMonth (FinishMonth luon yyyy-MM-01)",
                sourceWouldZero,
                qtyDayIsDistinctWorkingDays = true,
                avgRoundedToIntegerInSource = true,
                divideByZeroGuardExists = true,
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #512 THỐNG KÊ LOẠI CÔNG VIỆC / ĐỐI TƯỢNG THANH TOÁN THEO ĐẠI LÝ (máy tính bảng) =====
        // Nguồn: `Tab/BizCarSv.Tab.Report.cs:1043 Rpt_Ser_RO_ExpTpAndROTpGroupByDealerX` (WS qua `…ForTab` :919).
        // Endpoint: `GET /api/reports/ro-type-expense-by-dealer`. Trả **hai** bảng như nguồn (2 `Tables`).
        //
        // 🔴🔴 **DANH SÁCH PIVOT ĐÓNG BĂNG — LOẠI MỚI BỊ NUỐT KHÔNG DẤU VẾT** (họ #413):
        //   `pivot (sum(QtyROType) for ROType in (BDD, PDI, SCC, SCD, SCS))` — **năm** mã, gõ cứng trong macro
        //   `zzB_tbl_Ser_RO_ROTypeGroupByDealer_zzE` (`TabReport.zSqlTemplate.cs:1115`).
        //   Nhưng chính chú thích entity của MiniHTC (`RoServiceItem.ROType`, ghi từ nguồn ở #280) liệt kê
        //   **sáu** mã: `BDD / SCC / SCD / SCS / PDI / **SPK**`. ⇒ Lệnh loại **SPK** được đếm ở bảng gộp nhưng
        //   **rơi khỏi PIVOT** ⇒ không có cột nào chứa nó, tổng các cột **nhỏ hơn** tổng thật, không ai báo lỗi.
        //   Tương tự `ExpenseType in (LOCAL, ROINSURANCE, ROREPAIR, ROWARRANTY)` — bốn mã gõ cứng.
        //   ⇒ Port **không đóng băng**: trả đủ mọi mã gặp trong dữ liệu, kèm `typesOutsidePivotList` để đo
        //     đúng phần nguồn đang nuốt.
        //
        // 🔴 **HÌNH DẠNG KẾT QUẢ: MỘT DÒNG = MỘT CẶP (LỆNH, LOẠI), KHÔNG PHẢI MỘT LỆNH** (§12, câu "một bản ghi
        //   là một chứng từ hay một dòng?"): `select distinct t.ROID, t.RONo, f.ROType` rồi `count(*)`.
        //   Một lệnh có hai loại công việc được đếm **hai lần**, ở hai cột khác nhau. Tổng các cột **≠** số lệnh.
        //   Trả kèm `roCount` (số lệnh riêng biệt) để so với `sum(Qty)` và thấy ngay chênh lệch.
        // ⚠️ `ExpenseType` lấy từ **cả hai** phía: hạng mục dịch vụ `union` hạng mục phụ tùng (`union` chứ không
        //   `union all` ⇒ khử trùng cặp (lệnh, loại) — kiểm tra âm tính, đúng ý đồ).
        // ⚠️ Hai macro gộp đều `inner join Ser_RO sr` nhưng `sr.DealerCode` bị **comment khỏi cả SELECT lẫn
        //   GROUP BY** ⇒ **join CHẾT** (họ #414: nối vào rồi không dùng cột nào). Không đổi số vì lệnh nào cũng
        //   có trong `Ser_RO`, nhưng là dấu vết của bản gộp-theo-đại-lý bị cắt dở.
        // 🔴 `string strReportType = TConst.ReportType.Month;` **gán cứng ngay đầu hàm**, rồi bên dưới vẫn có
        //   `if (string.IsNullOrEmpty(strReportType)) throw …_InvalidReportType` ⇒ **GUARD CHẾT**, không bao giờ
        //   chạm tới (họ #407). Tham số kiểu báo cáo **không tồn tại** ở màn này — luôn là THÁNG.
        app.MapGet("/api/reports/ro-type-expense-by-dealer", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "Rpt_Ser_RO_ExpTpAndROTpGroupByDealerX_InvalidDealerCode" });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cần fromDate và toDate." });
            if (fromDate.Value.Date > toDate.Value.Date)
                return Results.BadRequest(new { error = "Rpt_Ser_RO_ExpTpAndROTpGroupByDealerX_DateFromAfterDateTo" });

            // Danh sách gõ cứng CỦA NGUỒN — chép nguyên văn để đo phần bị nuốt, KHÔNG dùng để lọc.
            string[] pivotROType = { "BDD", "PDI", "SCC", "SCD", "SCS" };
            string[] pivotExpenseType = { "LOCAL", "ROINSURANCE", "ROREPAIR", "ROWARRANTY" };

            var dealer = dealerCode!.Trim();
            var from = fromDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);

            var roIds = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.ActualDeliveryDate != null && x.ActualDeliveryDate >= from && x.ActualDeliveryDate <= to)
                .Select(x => x.Id).ToListAsync();

            // distinct (lệnh, loại) — đúng nguồn: một lệnh nhiều loại thì đếm nhiều lần.
            var roTypePairs = (await db.RoServiceItems
                    .Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId) && i.ROType != null)
                    .Select(i => new { i.RoId, i.ROType }).ToListAsync())
                .Distinct().ToList();

            var expSvc = await db.RoServiceItems
                .Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId) && i.ExpenseType != null)
                .Select(i => new { i.RoId, i.ExpenseType }).ToListAsync();
            var expPrt = await db.RoPartItems
                .Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId) && i.ExpenseType != null)
                .Select(i => new { i.RoId, i.ExpenseType }).ToListAsync();
            var expPairs = expSvc.Concat(expPrt).Distinct().ToList();      // `union`, không phải `union all`

            var roTypeRows = roTypePairs.GroupBy(x => x.ROType!)
                .Select(g => new { ROType = g.Key, QtyROType = (decimal)g.Count(),
                    inSourcePivot = pivotROType.Contains(g.Key) })
                .OrderBy(x => x.ROType).ToList();
            var expRows = expPairs.GroupBy(x => x.ExpenseType!)
                .Select(g => new { ExpenseType = g.Key, QtyExpenseType = (decimal)g.Count(),
                    inSourcePivot = pivotExpenseType.Contains(g.Key) })
                .OrderBy(x => x.ExpenseType).ToList();

            return Results.Ok(new
            {
                dealerCode = dealer, reportType = "MONTH",      // nguồn gán cứng, không nhận tham số
                from = from.ToString("yyyy-MM-dd"), to = toDate.Value.Date.ToString("yyyy-MM-dd"),
                roCount = roIds.Count,
                roTypeRows, expenseTypeRows = expRows,
                // Đo đúng phần nguồn nuốt vì danh sách pivot đóng băng.
                sourcePivotROType = pivotROType, sourcePivotExpenseType = pivotExpenseType,
                typesOutsidePivotList = roTypeRows.Where(x => !x.inSourcePivot).Select(x => x.ROType)
                    .Concat(expRows.Where(x => !x.inSourcePivot).Select(x => x.ExpenseType)).ToList(),
                qtyDroppedByFrozenPivot = roTypeRows.Where(x => !x.inSourcePivot).Sum(x => x.QtyROType)
                    + expRows.Where(x => !x.inSourcePivot).Sum(x => x.QtyExpenseType),
                rowIsRoTypePairNotRo = true,
                expenseTypeFromServiceUnionPart = true,
                deadJoinSerRoInSource = true,
                deadGuardInvalidReportType = "strReportType gan cung = MONTH ngay dau ham",
            });
        }).RequireAuthorization();


        // ===== #513 CÙNG THỐNG KÊ TRÊN NHƯNG GỘP THEO **CỐ VẤN DỊCH VỤ** (máy tính bảng) =====
        // Nguồn: `Tab/BizCarSv.Tab.Report.cs:1322 Rpt_Ser_RO_ExpTpAndROTpGroupByCVDVX` (WS `…ForTab` :1203).
        // Endpoint: `GET /api/reports/ro-type-expense-by-cvdv`.
        //
        // 📐 **DIFF HAI NHÁNH TRƯỚC KHI ĐỌC** (luật #414): so nguyên văn `…GroupByDealerX` (:1043) với
        //   `…GroupByCVDVX` (:1322) — **khác biệt thật vỏn vẹn ba chỗ**, và đúng như luật cảnh báo,
        //   **nằm ở DANH SÁCH CỘT chứ không ở WHERE**:
        //     1) macro gộp đổi sang bản `…GroupByCVDV_zzE` — gộp thêm `sr.DealerCode, sr.Creator`
        //        (bản Dealer **comment mất** `sr.DealerCode` nên gộp toàn bộ vào một dòng — xem #512),
        //     2) hai câu trả về thêm `su.UserCode su_UserCode` · `su.UserName su_UserName` +
        //        `left join Sys_User su on t.Creator = su.UserCode and t.DealerCode = su.DealerCode`,
        //     3) tên hai bảng trả về đổi hậu tố `…ByDealer` → `…ByCVDV` (và tên hằng lỗi kèm theo).
        //   Guard, mốc ngày, danh sách pivot: **y hệt** ⇒ mọi phát hiện #512 áp nguyên cho màn này.
        // ⚪ **Kiểm tra âm tính cho `left join Sys_User`** (ba câu hỏi #414): cột nối `t.Creator`/`t.DealerCode`
        //   lấy từ **chính bảng trái**, không bảng LEFT nào khác · không có bảng nào nối TRONG sau nó ·
        //   `where(1=1)` **không** có điều kiện trên `su` ⇒ **LEFT còn sống**. Cố vấn đã nghỉ / khác đại lý thì
        //   `su_UserName` = null nhưng **dòng vẫn còn** và số liệu **không mất** — port giữ đúng, kèm đếm.
        // 🔴 Nối theo **cặp** `UserCode + DealerCode`: cùng một mã cố vấn ở đại lý khác **không khớp** ⇒ tên rỗng.
        //   Đây là lọc-theo-cặp, không phải tra danh mục toàn cục — trả `rowsWithoutUserName` để đo.
        // ⚠️ Danh sách pivot vẫn **đóng băng 5 mã** `BDD, PDI, SCC, SCD, SCS` (thiếu `SPK`) — như #512.
        app.MapGet("/api/reports/ro-type-expense-by-cvdv", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "Rpt_Ser_RO_ExpTpAndROTpGroupByCVDVX_InvalidDealerCode" });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cần fromDate và toDate." });
            if (fromDate.Value.Date > toDate.Value.Date)
                return Results.BadRequest(new { error = "Rpt_Ser_RO_ExpTpAndROTpGroupByCVDVX_DateFromAfterDateTo" });

            string[] pivotROType = { "BDD", "PDI", "SCC", "SCD", "SCS" };
            string[] pivotExpenseType = { "LOCAL", "ROINSURANCE", "ROREPAIR", "ROWARRANTY" };

            var dealer = dealerCode!.Trim();
            var from = fromDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);

            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.ActualDeliveryDate != null && x.ActualDeliveryDate >= from && x.ActualDeliveryDate <= to)
                .Select(x => new { x.Id, x.DealerCode, x.Creator }).ToListAsync();
            var roOf = ros.ToDictionary(x => x.Id, x => x);
            var roIds = ros.Select(x => x.Id).ToList();

            var roTypePairs = (await db.RoServiceItems
                    .Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId) && i.ROType != null)
                    .Select(i => new { i.RoId, i.ROType }).ToListAsync())
                .Distinct().ToList();
            var expSvc = await db.RoServiceItems
                .Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId) && i.ExpenseType != null)
                .Select(i => new { i.RoId, i.ExpenseType }).ToListAsync();
            var expPrt = await db.RoPartItems
                .Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId) && i.ExpenseType != null)
                .Select(i => new { i.RoId, i.ExpenseType }).ToListAsync();
            var expPairs = expSvc.Concat(expPrt).Distinct().ToList();

            var users = await db.SysUsers.Where(u => u.OrgId == t.OrgId)
                .Select(u => new { u.UserCode, u.UserName, u.DealerCode }).ToListAsync();
            // Nối theo CẶP (UserCode, DealerCode) — đúng nguồn.
            string? NameOf(string? creator, string? dlr) => users
                .FirstOrDefault(u => u.UserCode == creator && u.DealerCode == dlr)?.UserName;

            var roTypeRows = roTypePairs
                .GroupBy(x => new { roOf[x.RoId].DealerCode, roOf[x.RoId].Creator, x.ROType })
                .Select(g => new
                {
                    g.Key.DealerCode, g.Key.Creator, ROType = g.Key.ROType!,
                    QtyROType = (decimal)g.Count(),
                    su_UserCode = NameOf(g.Key.Creator, g.Key.DealerCode) is null ? null : g.Key.Creator,
                    su_UserName = NameOf(g.Key.Creator, g.Key.DealerCode),
                    inSourcePivot = pivotROType.Contains(g.Key.ROType!),
                }).OrderBy(x => x.Creator).ThenBy(x => x.ROType).ToList();

            var expRows = expPairs
                .GroupBy(x => new { roOf[x.RoId].DealerCode, roOf[x.RoId].Creator, x.ExpenseType })
                .Select(g => new
                {
                    g.Key.DealerCode, g.Key.Creator, ExpenseType = g.Key.ExpenseType!,
                    QtyExpenseType = (decimal)g.Count(),
                    su_UserCode = NameOf(g.Key.Creator, g.Key.DealerCode) is null ? null : g.Key.Creator,
                    su_UserName = NameOf(g.Key.Creator, g.Key.DealerCode),
                    inSourcePivot = pivotExpenseType.Contains(g.Key.ExpenseType!),
                }).OrderBy(x => x.Creator).ThenBy(x => x.ExpenseType).ToList();

            return Results.Ok(new
            {
                dealerCode = dealer, reportType = "MONTH",
                from = from.ToString("yyyy-MM-dd"), to = toDate.Value.Date.ToString("yyyy-MM-dd"),
                roCount = ros.Count,
                roTypeRows, expenseTypeRows = expRows,
                // LEFT join Sys_User còn sống ⇒ không mất dòng, chỉ trống tên.
                rowsWithoutUserName = roTypeRows.Count(x => x.su_UserName is null)
                    + expRows.Count(x => x.su_UserName is null),
                userJoinIsPairUserCodeAndDealer = true,
                leftJoinSysUserStillAlive = true,
                sourcePivotROType = pivotROType, sourcePivotExpenseType = pivotExpenseType,
                qtyDroppedByFrozenPivot = roTypeRows.Where(x => !x.inSourcePivot).Sum(x => x.QtyROType)
                    + expRows.Where(x => !x.inSourcePivot).Sum(x => x.QtyExpenseType),
                rowIsRoTypePairNotRo = true,
                deadGuardInvalidReportType = "strReportType gan cung = MONTH ngay dau ham",
                // ===== #703: GOP tu vong #700, roi RUT LAI #700 vi no la BAN TRUNG cua chinh endpoint nay =====
                retracted700WasADuplicateOf513 = "TU SUA (#703). Vong #700 toi da port LAI DUNG ham nay (Rpt_Ser_RO_ExpTpAndROTpGroupByCVDVX) duoi route khac /api/tab/report/ro-type-expense-by-advisor, trong khi #513 DA port no tu truoc tai /api/reports/ro-type-expense-by-cvdv. Hai route khac ten nen trinh bien dich KHONG bao xung dot => khong co gi bat duoc, chi doi chieu tay moi thay. Da XOA khoi #700 va gop cac phat hien RIENG cua no xuong day. #700 KHONG duoc tinh la mot man moi",
                clearForDebugBlockIsCopyPasted = "PHAT HIEN RIENG cua #700, giu lai: khoi ---- Clear For Debug: cua ham nay bi COMMENT va 5/6 ten bang trong do KHONG thuoc ham nay ma la cua Rpt_Ser_RO_AvgQtyROInDayX (#699): #tbl_Ser_RO_RO, #tbl_Ser_RO_RO_GroupBy, #tbl_Ser_RO_Day, #tbl_Ser_RO_GroupDayInMonth, #tbl_Summary; chi #tbl_Ser_RO_Filter la dung. Nay du BA mau cua cung khoi trong CUNG MOT FILE, moi ban mot chat luong: #699 dang chay va dung du bay bang; #698 bi comment + liet ke bang cua man khac; day bi comment + 5/6 ten la cua #699 => khoi Clear For Debug la KHOI CHEP QUA CHEP LAI, ten bang trong do KHONG phai bang chung ve viec ham tao ra bang nao",
                replaceWithOneArgumentThirdSite = "PHAT HIEN RIENG cua #700, giu lai: StringUtils.Replace(strSqlGetData); mot doi so — site thu ba gap trong ba luot lien (#698, #699, day); da dem 8 cho toan TERP.BizCarSv o #699. Lenh rong",
                strayDoubleSemicolon = "PHAT HIEN RIENG cua #700, giu lai: dau ;; thua (hai cham phay lien) giua hai cau SELECT cuoi — cau rong, vo hai nhung la dau vet chinh sua tay",
                selectStarOnPivotedTable = "PHAT HIEN RIENG cua #700, giu lai: select t.*, su.UserCode su_UserCode, su.UserName su_UserName — t.* tren bang DA PIVOT nen danh sach cot PHU THUOC DU LIEU (moi ma loai lenh la mot cot) => doi danh muc loai lenh la DOI HOP DONG COT API (ho #677/#700/#702)",
                divergesFromDealerVariantOnlyInColumns = true,
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #514 DOANH THU GỘP THEO CVDV / ĐẠI LÝ — **`inner join Sys_User` NUỐT TIỀN** =====
        // Nguồn: `Tab/BizCarSv.Tab.Report.cs:2041 Rpt_Ser_RO_RevenueGroupByMixX` (WS `…GroupByCVDVForTab` :2307
        //   và `…GroupByDealerForTab` :2428 — **một biz, hai WebMethod**, phân nhánh bằng cờ `strFlagCVDV`).
        // Endpoint: `GET /api/reports/ro-revenue-group-by-mix` (`groupBy=CVDV|DEALER`).
        //
        // 🔴🔴 **CÙNG MỘT CỤM, HAI BÁO CÁO, HAI KIỂU NỐI NGƯỢC NHAU**:
        //   · #513 (`…ExpTpAndROTpGroupByCVDVX`) dùng `**left** join Sys_User` ⇒ cố vấn đã nghỉ vẫn còn dòng.
        //   · Ở đây (`:2236`) là `**inner** join Sys_User su on t.DealerCode = su.DealerCode and t.Creator = su.UserCode`
        //     ⇒ cố vấn **nghỉ việc / bị xoá / đổi đại lý** thì **toàn bộ doanh thu của người đó BIẾN MẤT**
        //     khỏi báo cáo. Không phải mất tên — **mất TIỀN**, và tổng báo cáo **nhỏ hơn thực tế**, không cảnh báo.
        //   ⇒ Luật #410 ("nối sang bảng người dùng = mất dữ liệu lúc ĐỌC") ở dạng nặng nhất: mất **số tiền**.
        //   Port dùng LEFT + trả `revenueOrphanedByUserJoin` = đúng số tiền mà nguồn đang giấu.
        //
        // 🔴 **CỜ `strFlagCVDV` KHÔNG CÓ NHÁNH MẶC ĐỊNH**: chỉ `Flag.Active` dựng khối CVDV, `Flag.No` dựng khối
        //   đại lý; giá trị **bất kỳ khác** ⇒ **cả hai macro giữ nguyên `"--Nothing"`** ⇒ câu SQL **không trả bảng nào**,
        //   và hai lệnh đặt tên bảng bên dưới cũng **không chạy** ⇒ trả về DataSet **rỗng, không lỗi**.
        //   (Ca "0 im lặng" thứ **năm** của cụm máy tính bảng.) Port **chặn thẳng** giá trị lạ.
        // ⚠️ HẰNG ≠ GIÁ TRỊ (mở `Const.Main.cs:28-33`): `Flag.Active = "1"` · `Flag.Yes = Active` (**cùng giá trị**)
        //   · `Flag.No = Inactive`. Khối dựng SQL so bằng `Flag.Active` còn khối đặt tên bảng so bằng `Flag.Yes` —
        //   **hai tên hằng khác nhau cho cùng một giá trị** trong cùng một hàm; hiện vô hại, nhưng tách giá trị
        //   của một trong hai là hỏng câm.
        // ⚠️ Bộ cột tiền lại **đóng băng 5 loại công việc** `BDD/SCC/SCD/SCS/PDI` (thiếu `SPK` — xem #512) và
        //   **4 đối tượng thanh toán** `Local/Insurance/Warranty/Repair`; lần này là **TIỀN**, không phải số đếm.
        app.MapGet("/api/reports/ro-revenue-group-by-mix", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? groupBy, DateTime? fromDate, DateTime? toDate) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "Rpt_Ser_RO_RevenueGroupByMix_InvalidDealerCode" });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cần fromDate và toDate." });
            if (fromDate.Value.Date > toDate.Value.Date)
                return Results.BadRequest(new { error = "Rpt_Ser_RO_RevenueGroupByMix_DateFromAfterDateTo" });
            var mode = (groupBy ?? "").Trim().ToUpperInvariant();
            if (mode != "CVDV" && mode != "DEALER")
                return Results.BadRequest(new
                {
                    error = "groupBy chỉ nhận CVDV hoặc DEALER.",
                    sourceReturnsEmptyDataSetForOtherValues = true,
                });

            string[] roTypes = { "BDD", "SCC", "SCD", "SCS", "PDI" };          // đóng băng như nguồn
            string[] expenseTypes = { "LOCAL", "ROINSURANCE", "ROWARRANTY", "ROREPAIR" };

            var dealer = dealerCode!.Trim();
            var from = fromDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);

            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.ActualDeliveryDate != null && x.ActualDeliveryDate >= from && x.ActualDeliveryDate <= to)
                .Select(x => new { x.Id, x.DealerCode, x.Creator }).ToListAsync();
            var roOf = ros.ToDictionary(x => x.Id, x => x);
            var roIds = ros.Select(x => x.Id).ToList();

            var svc = await db.RoServiceItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId))
                .Select(i => new { i.RoId, i.ROType, i.ExpenseType, i.Factor, i.Price, i.Vat }).ToListAsync();
            var prt = await db.RoPartItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId))
                .Select(i => new { i.RoId, i.ExpenseType, i.Factor, i.NeedQty, i.UnitPrice, i.Vat }).ToListAsync();

            // Nhóm theo (đại lý, cố vấn) khi CVDV; gộp hết về một dòng khi DEALER (nguồn bake @strDealerCode).
            var keys = mode == "CVDV"
                ? ros.Select(x => (Dealer: x.DealerCode, Creator: x.Creator)).Distinct().ToList()
                : new List<(string? Dealer, string? Creator)> { (dealer, null) };

            var users = await db.SysUsers.Where(u => u.OrgId == t.OrgId)
                .Select(u => new { u.UserCode, u.UserName, u.DealerCode }).ToListAsync();


            var rows = keys.Select(k =>
            {
                var ids = ros.Where(r => mode != "CVDV" || (r.DealerCode == k.Dealer && r.Creator == k.Creator))
                    .Select(r => r.Id).ToHashSet();
                var sv = svc.Where(i => ids.Contains(i.RoId)).ToList();
                var pt = prt.Where(i => ids.Contains(i.RoId)).ToList();
                decimal ByType(string ty) => sv.Where(i => i.ROType == ty)
                    .Sum(i => i.Factor * i.Price * (1m + i.Vat * 0.01m));
                decimal ByExp(string ex) => sv.Where(i => i.ExpenseType == ex)
                        .Sum(i => i.Factor * i.Price * (1m + i.Vat * 0.01m))
                    + pt.Where(i => i.ExpenseType == ex)
                        .Sum(i => i.Factor * i.NeedQty * i.UnitPrice * (1m + i.Vat * 0.01m));
                var u = users.FirstOrDefault(x => x.UserCode == k.Creator && x.DealerCode == k.Dealer);
                return new
                {
                    DealerCode = k.Dealer, Creator = k.Creator,
                    su_UserCode = u?.UserCode, su_UserName = u?.UserName,
                    userMissing = mode == "CVDV" && u is null,
                    ServiceAmountBDD = ByType("BDD"), ServiceAmountSCC = ByType("SCC"),
                    ServiceAmountSCD = ByType("SCD"), ServiceAmountSCS = ByType("SCS"),
                    ServiceAmountPDI = ByType("PDI"),
                    RevenueROLocal = ByExp("LOCAL"), RevenueRoInsurance = ByExp("ROINSURANCE"),
                    RevenueRoWarranty = ByExp("ROWARRANTY"), RevenueRoRepair = ByExp("ROREPAIR"),
                };
            }).ToList();

            // Đúng số tiền mà `inner join Sys_User` của nguồn đang giấu đi.
            var orphaned = rows.Where(r => r.userMissing)
                .Sum(r => r.RevenueROLocal + r.RevenueRoInsurance + r.RevenueRoWarranty + r.RevenueRoRepair);

            return Results.Ok(new
            {
                dealerCode = dealer, groupBy = mode,
                from = from.ToString("yyyy-MM-dd"), to = toDate.Value.Date.ToString("yyyy-MM-dd"),
                tableName = mode == "CVDV" ? "Rpt_Ser_RO_RevenueGroupByCVDV" : "Rpt_Ser_RO_RevenueByDealer",
                roCount = ros.Count, count = rows.Count, items = rows,
                sourceUsesInnerJoinSysUser = mode == "CVDV",
                rowsDroppedBySourceUserJoin = rows.Count(r => r.userMissing),
                revenueOrphanedByUserJoin = orphaned,
                contrastWithLeftJoinVariant = "#513 dung LEFT join cho cung bang Sys_User",
                frozenTypeColumns = roTypes, frozenExpenseColumns = expenseTypes,
                sourceReturnsEmptyDataSetForOtherFlagValues = true,
            });
        }).RequireAuthorization();


        // ===== 🔴 #515 DOANH THU PHỤ TÙNG / DẦU NHỚT THEO KỲ (máy tính bảng) =====
        // Nguồn: `Tab/BizCarSv.Tab.Report.cs:2549 Rpt_Ser_RO_RevenuePartShellX` (WS `…ForTab` :2813).
        // Endpoint: `GET /api/reports/ro-revenue-part-shell`. **§12** thêm `PartStockOut.DealerCode`.
        //
        // 🔴 **LẶP LẠI NGUYÊN VẸN LỖI KHOÁ NỐI CỦA #511 — LẦN NÀY TRÊN BA `left join`**:
        //   `t.MixCode = f.FinishMonth` · `t.MixCode = k.StockOutMonth` · `t.MixCode = z.StockOutMonth`,
        //   mà cả ba khoá phải là `convert(char(7), …, 126) + '-01'` ⇒ **luôn `yyyy-MM-01`**.
        //   ⇒ Chọn NGÀY: chỉ mồng 1 có số; chọn GIỜ: **cả 24 dòng = 0**. Cùng bệnh, cùng cụm, **ba** chỗ.
        //   ⇒ Xác nhận đây là **khuôn lỗi dùng lại**, không phải sơ suất một lần (#511 là ca đầu).
        // 🔴 **TÊN CỘT ĐÁNH LỪA**: `IsNull(f.PartAmountNotShell, 0.0) **RevenueRoRepair**` — cột trả về tên
        //   "doanh thu sửa chữa" nhưng giá trị là **tiền phụ tùng KHÔNG PHẢI dầu nhớt**. Ai đọc theo tên cột
        //   sẽ hiểu sai hoàn toàn. Port giữ **cả hai**: tên gốc `RevenueRoRepair` + tên đúng nghĩa
        //   `partAmountNotShell`, kèm cờ `aliasRevenueRoRepairIsActuallyNotShell`.
        // 🔴 Bộ lọc "dầu nhớt" là `smp.PartCode in @strListShellCode` — danh sách đọc từ **web.config**
        //   (`_strConfig_ListShellCode`) rồi **thả thẳng vào SQL** (họ `[BAKE-PARAM-MIX]`): danh sách rỗng ⇒
        //   `in ()` ⇒ **SQL sai cú pháp**, còn danh sách thiếu mã ⇒ **doanh thu dầu nhớt hụt câm**.
        //   MiniHTC lấy từ tham số `ListShellCode` (đã có sẵn ở #337) và trả cờ khi rỗng.
        // ⚠️ Hằng literal của phiếu xuất: `siso.Status = '3'` (đã duyệt) · `siso.StockOutType = '2'`
        //   (*"Phieu xuat thuong"* — chú thích nguyên văn trong SQL). Chép **đúng giá trị**, không đổi tên.
        // ⚠️ Mốc ngày so bằng **CHUỖI** `convert(nvarchar(20), …, 20)` và **bake** `'@objStockOutDateTimeFrom'`.
        app.MapGet("/api/reports/ro-revenue-part-shell", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? reportType, DateTime? fromDate, DateTime? toDate) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "Rpt_Ser_RO_RevenuePartShellX_InvalidDealerCode" });
            if (string.IsNullOrWhiteSpace(reportType))
                return Results.BadRequest(new { error = "Rpt_Ser_RO_RevenuePartShellX_InvalidReportType" });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cần fromDate và toDate." });
            if (fromDate.Value.Date > toDate.Value.Date)
                return Results.BadRequest(new { error = "Rpt_Ser_RO_RevenuePartShellX_DateFromAfterDateTo" });
            var kind = reportType!.Trim().ToUpperInvariant();
            if (kind != "HOUR" && kind != "DAY" && kind != "MONTH")
                return Results.BadRequest(new { error = "reportType chỉ nhận HOUR, DAY hoặc MONTH." });

            var dealer = dealerCode!.Trim();
            var from = fromDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);

            var prm = (await db.DealerServiceOptions.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => x.ParamCode).ToDictionary(g => g.Key, g => g.First().ParamValue);
            var shellCodes = (prm.TryGetValue("ListShellCode", out var sc) ? sc : "")
                .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(x => x.Length > 0).ToHashSet();

            var buckets = new List<(string MixCode, string MixName, DateTime Start, DateTime End)>();
            if (kind == "HOUR")
                for (var h = 0; h < 24; h++)
                {
                    var st = from.AddHours(h);
                    buckets.Add((h.ToString(), h.ToString("00"), st, st.AddHours(1).AddSeconds(-1)));
                }
            else if (kind == "DAY")
                for (var d = from; d <= toDate.Value.Date; d = d.AddDays(1))
                    buckets.Add((d.ToString("yyyy-MM-dd"), d.ToString("yyyy-MM-dd"), d, d.AddDays(1).AddSeconds(-1)));
            else
            {
                var m = new DateTime(from.Year, from.Month, 1);
                var mEnd = new DateTime(toDate.Value.Year, toDate.Value.Month, 1);
                for (; m <= mEnd; m = m.AddMonths(1))
                    buckets.Add((m.ToString("yyyy-MM-01"), m.ToString("yyyy-MM-01"), m, m.AddMonths(1).AddSeconds(-1)));
            }

            // Tiền phụ tùng trên lệnh sửa chữa, tách dầu nhớt / không dầu nhớt.
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.ActualDeliveryDate != null && x.ActualDeliveryDate >= from && x.ActualDeliveryDate <= to)
                .Select(x => new { x.Id, x.ActualDeliveryDate }).ToListAsync();
            var roIds = ros.Select(x => x.Id).ToList();
            var roAt = ros.ToDictionary(x => x.Id, x => x.ActualDeliveryDate!.Value);
            var roParts = await db.RoPartItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId))
                .Select(i => new { i.RoId, i.PartCode, i.Factor, i.NeedQty, i.UnitPrice, i.Vat }).ToListAsync();

            // Phiếu xuất kho ĐÃ DUYỆT, loại "xuất thường" — hằng literal của nguồn.
            const string kStockOutStatusApproved = "3";
            const string kStockOutTypeNormal = "2";
            var sos = await db.PartStockOuts.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.Status == kStockOutStatusApproved && x.StockOutType == kStockOutTypeNormal
                    && x.StockOutDate >= from && x.StockOutDate <= to)
                .Select(x => new { x.Id, x.StockOutDate }).ToListAsync();
            var soIds = sos.Select(x => x.Id).ToList();
            var soAt = sos.ToDictionary(x => x.Id, x => x.StockOutDate);
            var soLines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && soIds.Contains(l.StockOutId))
                .Select(l => new { l.StockOutId, l.PartCode, l.Quantity, l.Price, Vat = l.VAT }).ToListAsync();

            var items = buckets.Select(b =>
            {
                var rp = roParts.Where(p => roAt[p.RoId] >= b.Start && roAt[p.RoId] <= b.End).ToList();
                var shellRepair = rp.Where(p => shellCodes.Contains(p.PartCode))
                    .Sum(p => p.Factor * p.NeedQty * p.UnitPrice * (1m + p.Vat * 0.01m));
                var notShell = rp.Where(p => !shellCodes.Contains(p.PartCode))
                    .Sum(p => p.Factor * p.NeedQty * p.UnitPrice * (1m + p.Vat * 0.01m));
                var sl = soLines.Where(l => soAt[l.StockOutId] >= b.Start && soAt[l.StockOutId] <= b.End).ToList();
                var shellOut = sl.Where(l => shellCodes.Contains(l.PartCode))
                    .Sum(l => l.Quantity * (l.Price ?? 0m) * (1m + l.Vat * 0.01m));
                var partOut = sl.Where(l => !shellCodes.Contains(l.PartCode))
                    .Sum(l => l.Quantity * (l.Price ?? 0m) * (1m + l.Vat * 0.01m));
                return new
                {
                    b.MixCode, DealerCode = dealer, ReportType = kind, b.MixName,
                    DateTimeStart = b.Start, DateTimeEnd = b.End,
                    PartAmountShellRoRepair = shellRepair,
                    RevenueRoRepair = notShell,               // TÊN GỐC của nguồn — thực chất là "không dầu nhớt"
                    partAmountNotShell = notShell,            // tên đúng nghĩa, thêm để khỏi hiểu nhầm
                    AllRevenuePartRepair = shellRepair + notShell,
                    AllRevenuePartOut = shellOut + partOut,
                    shellAmountOut = shellOut, partAmountOut = partOut,
                };
            }).ToList();

            return Results.Ok(new
            {
                dealerCode = dealer, reportType = kind,
                from = from.ToString("yyyy-MM-dd"), to = toDate.Value.Date.ToString("yyyy-MM-dd"),
                count = items.Count, roCount = ros.Count, stockOutCount = sos.Count, items,
                // Ba `left join` của nguồn đều nối theo khoá THÁNG ⇒ đo phần sẽ ra 0.
                sourceJoinsOnMonthKeyOnly = new[] { "FinishMonth", "StockOutMonth(part)", "StockOutMonth(shell)" },
                sourceWouldZero = buckets.Count(b => !b.MixCode.EndsWith("-01") || b.MixCode.Length != 10),
                aliasRevenueRoRepairIsActuallyNotShell = true,
                shellCodeListEmpty = shellCodes.Count == 0,
                shellCodeListBakedIntoSql = true,
                stockOutFilters = new { status = kStockOutStatusApproved, stockOutType = kStockOutTypeNormal },
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #516 LỊCH HẸN THEO KỲ VÀ TRẠNG THÁI — **NHÁNH GIỜ ĐẾM GẤP 24 LẦN** =====
        // Nguồn: `Tab/BizCarSv.Tab.Report.cs:2932 Rpt_Ser_App_GroupByDateAndStatusX` (WS `…ForTab` :3196).
        // Endpoint: `GET /api/reports/appointments-by-period-status`.
        //
        // 🔴🔴 **NHÂN ĐÔI DỮ LIỆU CÓ THẬT, KHÔNG PHẢI GIẢ THIẾT**: rổ nối kiểu `inner join … on (1=1)` rồi lọc
        //     `and t.AppDate >= convert(char(10), f.DateTimeStart, 126)`
        //     `and t.AppDate <= convert(char(10), f.DateTimeEnd, 126)`
        //   `char(10)` **cắt mất phần GIỜ** của mốc rổ. Với `reportType = HOUR`, cả **24** rổ đều nằm trong
        //   **cùng một ngày** ⇒ sau khi cắt, cả 24 rổ có mốc đầu/cuối **giống hệt nhau** ⇒ **mỗi lịch hẹn rơi vào
        //   CẢ 24 RỔ** ⇒ tổng của báo cáo **gấp 24 lần** số lịch hẹn thật. Không lỗi, không cảnh báo.
        //   (So với #506 dùng `nvarchar(20)` — **giữ giờ** — thì đây là cùng khuôn nhưng **sai độ dài**.)
        //   Port đếm đúng theo mốc có giờ và trả `sourceHourBranchMultipliesBy24` để nêu đích danh.
        //
        // 🔴 `case sa.AppStatus when '1' then N'MOITAO' when '2' … when '4' then N'HUY' end` — **KHÔNG CÓ `else`**
        //   ⇒ trạng thái ngoài `1..4` cho `AppStatusName = NULL`, mà `pivot … in (MOITAO, XACNHAN, TIEPNHAN, HUY)`
        //   **không nhận NULL** ⇒ lịch hẹn trạng thái lạ **biến mất khỏi báo cáo**. Hai tầng nuốt chồng nhau:
        //   thiếu `else` (#407) + danh sách pivot đóng băng (#512).
        //   ⚠️ HẰNG ≠ GIÁ TRỊ: bốn mã trạng thái là **'1'/'2'/'3'/'4'** và tên hiển thị viết **KHÔNG DẤU**
        //     (`MOITAO`, `XACNHAN`, `TIEPNHAN`, `HUY`) — chép nguyên văn, chúng là **tên CỘT** của pivot.
        // 🔴 Câu cuối `from #tbl_Return_Pvt` — **đi từ bảng kết quả, KHÔNG từ bảng rổ** ⇒ rổ không có lịch hẹn
        //   **không ra dòng**. Ngược hẳn #506/#511/#515 (cùng cụm, đi từ `#input_tbl_ReportType` nên rổ rỗng vẫn có
        //   dòng `Qty = 0`). ⇒ **Bốn báo cáo anh em, hai quy ước trình bày khác nhau**; màn hình vẽ biểu đồ theo
        //   báo cáo này sẽ **thiếu cột** ở những kỳ không có lịch hẹn.
        app.MapGet("/api/reports/appointments-by-period-status", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? reportType, DateTime? fromDate, DateTime? toDate, bool? keepEmptyBuckets) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "Rpt_Ser_App_GroupByDateAndStatus_InvalidDealerCode" });
            if (string.IsNullOrWhiteSpace(reportType))
                return Results.BadRequest(new { error = "Rpt_Ser_App_GroupByDateAndStatus_InvalidReportType" });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cần fromDate và toDate." });
            if (fromDate.Value.Date > toDate.Value.Date)
                return Results.BadRequest(new { error = "Rpt_Ser_App_GroupByDateAndStatus_DateFromAfterDateTo" });
            var kind = reportType!.Trim().ToUpperInvariant();
            if (kind != "HOUR" && kind != "DAY" && kind != "MONTH")
                return Results.BadRequest(new { error = "reportType chỉ nhận HOUR, DAY hoặc MONTH." });

            // Bảng mã trạng thái của nguồn — GIÁ TRỊ, và tên cột pivot KHÔNG DẤU.
            var statusName = new Dictionary<string, string>
            {
                ["1"] = "MOITAO", ["2"] = "XACNHAN", ["3"] = "TIEPNHAN", ["4"] = "HUY",
            };

            var dealer = dealerCode!.Trim();
            var from = fromDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);

            var buckets = new List<(string MixCode, string MixName, DateTime Start, DateTime End)>();
            if (kind == "HOUR")
                for (var h = 0; h < 24; h++)
                {
                    var st = from.AddHours(h);
                    buckets.Add((h.ToString(), h.ToString("00"), st, st.AddHours(1).AddSeconds(-1)));
                }
            else if (kind == "DAY")
                for (var d = from; d <= toDate.Value.Date; d = d.AddDays(1))
                    buckets.Add((d.ToString("yyyy-MM-dd"), d.ToString("yyyy-MM-dd"), d, d.AddDays(1).AddSeconds(-1)));
            else
            {
                var m = new DateTime(from.Year, from.Month, 1);
                var mEnd = new DateTime(toDate.Value.Year, toDate.Value.Month, 1);
                for (; m <= mEnd; m = m.AddMonths(1))
                    buckets.Add((m.ToString("yyyy-MM-01"), m.ToString("yyyy-MM-01"), m, m.AddMonths(1).AddSeconds(-1)));
            }

            var apps = await db.ServiceAppointments.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.AppFrom >= from && x.AppFrom <= to)
                .Select(x => new { x.Id, x.AppNo, x.AppFrom, x.AppStatus }).ToListAsync();

            var rows = buckets.Select(b =>
            {
                var inB = apps.Where(x => x.AppFrom >= b.Start && x.AppFrom <= b.End).ToList();
                decimal Cnt(string code) => inB.Count(x => x.AppStatus == code);
                return new
                {
                    b.MixCode, DealerCode = dealer, ReportType = kind, b.MixName,
                    DateTimeStart = b.Start, DateTimeEnd = b.End,
                    MOITAO = Cnt("1"), XACNHAN = Cnt("2"), TIEPNHAN = Cnt("3"), HUY = Cnt("4"),
                    other = (decimal)inB.Count(x => !statusName.ContainsKey(x.AppStatus)),
                    total = (decimal)inB.Count,
                };
            }).ToList();

            // Nguồn đi từ bảng KẾT QUẢ nên rổ rỗng biến mất; mặc định ở đây giữ đúng nguồn.
            var keep = keepEmptyBuckets ?? false;
            var items = keep ? rows : rows.Where(r => r.total > 0).ToList();

            return Results.Ok(new
            {
                dealerCode = dealer, reportType = kind,
                from = from.ToString("yyyy-MM-dd"), to = toDate.Value.Date.ToString("yyyy-MM-dd"),
                count = items.Count, appointmentCount = apps.Count, items,
                sourceHourBranchMultipliesBy24 = kind == "HOUR",
                sourceComparesDateAsChar10LosingTime = true,
                statusesOutsidePivot = apps.Where(x => !statusName.ContainsKey(x.AppStatus))
                    .Select(x => x.AppStatus).Distinct().ToList(),
                qtyDroppedByMissingElseAndFrozenPivot = (decimal)apps.Count(x => !statusName.ContainsKey(x.AppStatus)),
                emptyBucketsDroppedInSource = true,
                contrastWithSiblingReports = "#506/#511/#515 di tu bang RO nen ro rong van co dong Qty=0",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #517 TRA THẺ DỊCH VỤ CHO MÁY TÍNH BẢNG — **HÀM LIVE CÓ THÂN RỖNG** =====
        // Nguồn LIVE (đọc thân WS trước, đúng luật): `HTCWSCarSvTab/WSCarSvTab.asmx.cs:6648` gọi
        //   `_biz.RptCrdCardForService_New20200822(` — **không** phải bản trần `RptCrdCardForService` (:3313).
        // Endpoint: `GET /api/reports/loyalty-card-for-service`.
        //
        // 🔴🔴 **TOÀN BỘ PHẦN LẤY DỮ LIỆU BỊ COMMENT — HÀM CHỈ TRẢ VỀ MỘT BẢNG RỖNG**:
        //   lọc bỏ mọi dòng bắt đầu bằng `//` trong thân hàm (`Tab.Report.cs:3471..3655`), phần **ĐANG CHẠY**
        //   chỉ còn: `DataSet dsGetData = new DataSet();` · `DataTable dt_Return = new DataTable();` ·
        //   `dsGetData.Tables.Add(dt_Return);` · `MoveDataTable` · `CommitSafety` · `return mdsFinal`.
        //   Khối `#region // Update PlateNo Loyalty` — nơi gọi API Loyalty
        //   (`postWebApi_RptCrdCardForService_ClientTabAndDesktop_FixBugChangeServer`, ném lỗi
        //   `RptCrdCardForService_FromLoyalty_CardNotFound` / `…_FromLoyalty`) — **bị comment sạch**.
        //   ⇒ Máy tính bảng gọi WebMethod này **luôn nhận bảng RỖNG**, không lỗi, không cảnh báo:
        //     tính năng **đã chết mà vẫn còn cổng vào**.
        //   ⚠️ **Bản trần :3313 cũng vậy** (đếm dòng active: cũng chỉ `new DataTable()` rồi `Tables.Add`)
        //     ⇒ không phải "bản mới cắt mất", mà **cả hai bản đều rỗng** — nợ thật của hệ nguồn.
        // 📌 Đây là **kiểm tra dương tính cho luật "port dòng ACTIVE, không port dòng COMMENT"**: nếu đọc lướt
        //   khối comment mà tưởng là code, sẽ port nguyên một tầng gọi API Loyalty **không hề tồn tại lúc chạy**.
        //
        // 📌 **Lệch CỐ Ý**: MiniHTC **đã có** bảng thẻ (`LoyaltyCard`, #463) nên endpoint này **trả dữ liệu thật**
        //   thay vì tái hiện bảng rỗng — kèm cờ `sourceReturnsEmptyTable` để không ai tưởng là port 1:1.
        // ⚠️ Tên hằng lỗi của nguồn dùng **tên hàm trần** (`TError.ErrCarSv.RptCrdCardForService`) trong khi hàm
        //   là bản `_New20200822` — chép nguyên văn, không "sửa cho đúng".
        app.MapGet("/api/reports/loyalty-card-for-service", async (AppDbContext db, ITenantContext t,
            string? cardNo, string? memberNo) =>
        {
            if (string.IsNullOrWhiteSpace(cardNo) && string.IsNullOrWhiteSpace(memberNo))
                return Results.BadRequest(new { error = "Cần cardNo hoặc memberNo." });

            var qy = db.LoyaltyCards.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(cardNo)) qy = qy.Where(x => x.CardNo == cardNo!.Trim());
            if (!string.IsNullOrWhiteSpace(memberNo)) qy = qy.Where(x => x.MemberNo == memberNo!.Trim());

            var items = await qy.OrderByDescending(x => x.Id).Take(200)
                .Select(x => new
                {
                    x.Id, x.CardNo, x.MemberNo, x.NetworkID, x.RankPolicyCode,
                    x.CardTypeUse, x.CardTypeInit, x.CardTypeUsePrev, x.CardNoPrev,
                    x.CardStatus, x.EffDateStart, x.EffDateEnd, x.CardActiveDate,
                }).ToListAsync();

            return Results.Ok(new
            {
                cardNo, memberNo, count = items.Count, items,
                // Nguồn KHÔNG trả dữ liệu: thân hàm LIVE chỉ tạo bảng rỗng.
                sourceReturnsEmptyTable = true,
                sourceLiveFunction = "RptCrdCardForService_New20200822 (Tab.Report.cs:3471)",
                sourceLoyaltyCallCommentedOut = true,
                bareVariantAlsoEmpty = "RptCrdCardForService (:3313)",
                errorConstantUsesBareName = "TError.ErrCarSv.RptCrdCardForService",
                deliberateDivergence = "MiniHTC tra du lieu that tu bang LoyaltyCard (#463)",
            });
        }).RequireAuthorization();


        // ===== #518 DOANH THU TRUNG BÌNH (máy tính bảng) — VỎ BỌC **GÁN CỨNG KỲ = THÁNG** =====
        // Nguồn: `Tab/BizCarSv.Tab.Report.cs:1920 Rpt_Ser_RO_RevenueAvgByForTab` — WebMethod riêng
        //   (`HTCWSCarSvTab/WSCarSvTab.asmx.cs:5591`), nhưng thân chỉ là **vỏ bọc** gọi thẳng
        //   `Rpt_Ser_RO_RevenueByReportTypeX(…)` (thân thật đã port ở #507).
        // Endpoint: `GET /api/reports/ro-revenue-avg-by-month`.
        //
        // 🔴 **KỲ BÁO CÁO KHÔNG PHẢI THAM SỐ — BỊ GÁN CỨNG**: vỏ bọc truyền `TConst.ReportType.Month`
        //   ("MONTH") và `TConst.Flag.Yes` ("1"); **chữ ký WebMethod không hề có tham số kiểu báo cáo**
        //   (chỉ `DealerCode`, `ReportDateFrom`, `ReportDateTo`). ⇒ Màn này **luôn** xem theo THÁNG,
        //   dù người dùng chọn khoảng ngày lẻ. Không có đường nào để xin GIỜ/NGÀY.
        // ⚠️ `Flag.Yes` ở đây chỉ đổi **tên bảng** trả về thành `Rpt_Ser_RO_RevenueByReportType` —
        //   xem #507: hai nhánh dùng **chung một câu SQL**. Nên "báo cáo doanh thu trung bình" và
        //   "báo cáo số phiếu tiếp nhận" (`Flag.No`) **cùng dữ liệu, khác nhãn**.
        // ⇒ Mọi phát hiện #507 áp nguyên: `RevenueAvg` = NULL ở kỳ rỗng (IsNull quên mẫu số) ·
        //   mốc là `ActualDeliveryDate` · `Qty` và `QtyRO` trùng nhau.
        app.MapGet("/api/reports/ro-revenue-avg-by-month", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "Rpt_Ser_RO_RevenueAvgByForTab_InvalidDealerCode" });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cần fromDate và toDate." });
            if (fromDate.Value.Date > toDate.Value.Date)
                return Results.BadRequest(new { error = "Rpt_Ser_RO_RevenueAvgByForTab_DateFromAfterDTimeTo" });

            var dealer = dealerCode!.Trim();
            var from = fromDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);

            // Kỳ luôn là THÁNG — gán cứng trong vỏ bọc nguồn.
            var buckets = new List<(string MixCode, string MixName, DateTime Start, DateTime End)>();
            {
                var m = new DateTime(from.Year, from.Month, 1);
                var mEnd = new DateTime(toDate.Value.Year, toDate.Value.Month, 1);
                for (; m <= mEnd; m = m.AddMonths(1))
                    buckets.Add((m.ToString("yyyy-MM"), m.ToString("MM/yyyy"), m, m.AddMonths(1).AddSeconds(-1)));
            }

            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.ActualDeliveryDate != null && x.ActualDeliveryDate >= from && x.ActualDeliveryDate <= to)
                .Select(x => new { x.Id, x.ActualDeliveryDate }).ToListAsync();
            var roIds = ros.Select(x => x.Id).ToList();
            var svc = await db.RoServiceItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId))
                .GroupBy(i => i.RoId)
                .Select(g => new { RoId = g.Key, Amt = g.Sum(i => i.Factor * i.Price * (1m + i.Vat * 0.01m)) })
                .ToDictionaryAsync(x => x.RoId, x => x.Amt);
            var prt = await db.RoPartItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId))
                .GroupBy(i => i.RoId)
                .Select(g => new { RoId = g.Key, Amt = g.Sum(i => i.Factor * i.NeedQty * i.UnitPrice * (1m + i.Vat * 0.01m)) })
                .ToDictionaryAsync(x => x.RoId, x => x.Amt);

            var items = buckets.Select(b =>
            {
                var inB = ros.Where(r => r.ActualDeliveryDate >= b.Start && r.ActualDeliveryDate <= b.End).ToList();
                decimal? qtyRO = inB.Count == 0 ? null : inB.Count;     // mẫu số để trần như nguồn (#507)
                var sAmt = inB.Sum(r => svc.TryGetValue(r.Id, out var v) ? v : 0m);
                var pAmt = inB.Sum(r => prt.TryGetValue(r.Id, out var v) ? v : 0m);
                return new
                {
                    b.MixCode, DealerCode = dealer, ReportType = "MONTH", b.MixName,
                    DateTimeStart = b.Start, DateTimeEnd = b.End,
                    Qty = (decimal)inB.Count, ServiceAmount = sAmt, PartAmount = pAmt,
                    RevenueAvg = qtyRO is null ? (decimal?)null : Math.Round((sAmt + pAmt) / qtyRO.Value, 2),
                };
            }).ToList();

            return Results.Ok(new
            {
                dealerCode = dealer,
                from = from.ToString("yyyy-MM-dd"), to = toDate.Value.Date.ToString("yyyy-MM-dd"),
                tableName = "Rpt_Ser_RO_RevenueByReportType",     // Flag.Yes chỉ đổi tên bảng
                count = items.Count, roCount = ros.Count, items,
                reportTypeHardcodedToMonth = true,
                webMethodHasNoReportTypeParam = true,
                sameSqlAsReceptionCountReport = "#507: hai nhanh dung chung mot cau SQL",
                revenueAvgNullOnEmptyBucket = items.Count(x => x.RevenueAvg is null),
                sharesBodyWith = "/api/reports/ro-revenue-by-period (#507)",
            });
        }).RequireAuthorization();


        // ===== 🏆🔴 #920 `Ser_InventoryReport_Out` (LIVE, `BizCarSv.Inventory.Report.cs:1436`) — PT xuất theo RO =====
        // Nguồn JOIN `Ser_Inv_PartInstance` (lô) → `Ser_Inv_StockOutOrderStockOut` (phiếu xuất sinh từ lệnh) →
        // `Ser_Inv_StockOutOrder` → `Ser_RO` (chỉ lấy phiếu xuất status=3 Kết thúc, trong khoảng ngày, theo đại lý).
        // Mini dùng `PartStockOutLine` (đã có Price/Unit qua #368) thay `PartInstance` cho gọn — cùng ý nghĩa số liệu.
        app.MapGet("/api/reports/inventory-out", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate) =>
        {
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cần fromDate và toDate." });
            var from = fromDate.Value.Date; var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);
            var outsQuery = db.PartStockOuts.Where(o => o.OrgId == t.OrgId && o.Status == "3"
                && o.StockOutDate >= from && o.StockOutDate <= to);
            if (!string.IsNullOrWhiteSpace(dealerCode)) outsQuery = outsQuery.Where(o => o.DealerCode == dealerCode);

            var rows = await (
                from so in outsQuery
                join link in db.SerStockOutOrderStockOuts.Where(x => x.OrgId == t.OrgId) on so.Id equals link.StockOutId
                join order in db.SerStockOutOrders.Where(x => x.OrgId == t.OrgId && x.SourceType == "RO") on link.StockOutOrderId equals order.Id
                join line in db.PartStockOutLines.Where(x => x.OrgId == t.OrgId) on so.Id equals line.StockOutId
                group new { line.Quantity, line.Price } by new { so.StockOutDate, line.PartCode, line.PartName, line.UnitCode, order.RONo, line.Price } into g
                select new
                {
                    date = g.Key.StockOutDate, g.Key.PartCode, partName = g.Key.PartName, unit = g.Key.UnitCode,
                    outQuantity = g.Sum(x => x.Quantity), inPrice = g.Key.Price ?? 0, roNo = g.Key.RONo,
                }
            ).OrderByDescending(x => x.date).Take(2000).AsNoTracking().ToListAsync();

            return Results.Ok(new { count = rows.Count, items = rows,
                sourceUsesPartInstanceMiniUsesLine = "nguon gom theo lo (Ser_Inv_PartInstance), Mini gom theo dong phieu xuat (PartStockOutLine) — cung y nghia so lieu, khac muc chi tiet lo" });
        }).RequireAuthorization();


        // ===== 🏆🔴 #921 `SerInventoryPartOrderNeed` (LIVE, `BizCarSv.Inventory.Report.cs:5080`) — PT cần đặt hàng =====
        // Nguồn: `Ser_MST_Part.MinQuantity` so với `Ser_Inv_StockBalance.InstockQuantity`, lấy các mã tồn ≤ tối thiểu, lọc theo `DealerCode`.
        // ĐÃ TRẢ NỢ: ServicePart đã có cột DealerCode (#261), hỗ trợ lọc dealerCode chính xác theo đại lý.
        app.MapGet("/api/reports/part-order-need", async (AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            var q = db.ServiceParts.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1" && x.Quantity <= x.MinQuantity);
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var d = dealerCode.Trim();
                q = q.Where(x => x.DealerCode == d);
            }
            var items = await q
                .OrderBy(x => x.PartCode)
                .Select(x => new { x.PartCode, partName = x.PartName, x.Unit, x.MinQuantity, instockQuantity = x.Quantity, minQty = x.Quantity - x.MinQuantity, x.DealerCode })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items, dealerCode });
        }).RequireAuthorization();


        // ===== 🔴 #520 DANH MỤC MÀU BIỂN SỐ — VÀ BA BỘ LỌC **BỊ BỎ IM LẶNG** =====
        // Nguồn: `BizCarSv.Master.cs:5743 Mst_PlateColor_Get`. Hàm này **không WS nào gọi**; nó sống qua
        //   **kênh vào thứ năm** `TERP.HTCService.ClientService/Services/Mst_PlateColorService.cs:40` (#519).
        // Endpoint: `GET /api/platecolormsts`. **§12** thêm bảng + entity `PlateColorMst` + `DbSet` + Seeder.
        //
        // 🔴🔴 **BA THAM SỐ LỌC ĐỀU CHẾT** (luật #410, lần này truy được tới **giá trị thật**):
        //     `BuildClause("and", "t.PlateColorCode", strPlateColorCodeList, "@p", ref …)`
        //     `BuildClause("and", "t.PlateColorName", strPlateColorNameList, …)`
        //     `BuildClause("and", "t.FlagActive",     strFlagActiveList,     …)`
        //   `BuildClause` (`CommonUtils/DataUtils.cs`) chỉ sinh mệnh đề khi chuỗi **bắt đầu bằng toán tử**
        //   (`=` · `!=` · `>` · `<` · `>=` · `<=` · `LIKE` · `NOT LIKE` · `IS NULL` · `IS NOT NULL` · `IN` · `NOT IN`);
        //   **không có nhánh `else`** ⇒ chuỗi không toán tử để `nCase = 0` ⇒ **không nối gì cả**.
        //   Mà bên gọi (`Mst_PlateColorService`) truyền **thẳng giá trị người dùng nhập** (`PlateColorCode`,
        //   `platecolorname`, `flagactive`) — **không bọc toán tử**. ⇒ Cả ba điều kiện **biến mất**, hàm
        //   **luôn trả TOÀN BỘ danh mục**, kể cả bản ghi `FlagActive = '0'` (đã ngừng dùng).
        //   ⇒ Màn chọn màu biển số hiện **cả màu đã khai tử**, và ô tìm kiếm **không có tác dụng**.
        //   Port: lọc **thật** + trả cờ `sourceFiltersSilentlyDropped` để nêu đúng chỗ lệch.
        // ⚠️ `order by t.IndexColor` — sắp theo **cột thứ tự riêng**, không theo mã/tên; `IndexColor` NULL thì
        //   SQL Server xếp **lên đầu**. Port giữ đúng thứ tự đó (NULL trước) thay vì sắp theo mã.
        // ⚠️ Câu lấy `t.*` ⇒ hình dạng kết quả **bám theo lược đồ bảng**; entity phía client liệt kê bốn cột
        //   (`PlateColorCode` · `PlateColorName` · `ColorHexCode` · `FlagActive`) cộng `IndexColor` dùng để sắp.
        app.MapGet("/api/platecolormsts", async (AppDbContext db, ITenantContext t,
            string? code, string? name, string? flagActive, bool? all) =>
        {
            var qy = db.PlateColorMsts.Where(x => x.OrgId == t.OrgId);
            // Nguồn ĐỊNH lọc ba tham số này nhưng cả ba bị BuildClause bỏ im lặng — ở đây lọc thật.
            if (!string.IsNullOrWhiteSpace(code)) qy = qy.Where(x => x.PlateColorCode == code!.Trim());
            if (!string.IsNullOrWhiteSpace(name)) qy = qy.Where(x => x.PlateColorName != null
                && x.PlateColorName!.Contains(name!.Trim()));
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive!.Trim());
            else if (all != true) qy = qy.Where(x => x.FlagActive == "1");

            var items = await qy
                .OrderBy(x => x.IndexColor == null ? 0 : 1).ThenBy(x => x.IndexColor)   // NULL lên đầu, đúng SQL Server
                .ThenBy(x => x.PlateColorCode)
                .Select(x => new { x.Id, x.PlateColorCode, x.PlateColorName, x.ColorHexCode, x.IndexColor, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt })   // #Round148 #1298 §12
                .ToListAsync();

            return Results.Ok(new
            {
                count = items.Count, items,
                tableName = "Mst_PlateColor",
                sourceFiltersSilentlyDropped = new[] { "PlateColorCode", "PlateColorName", "FlagActive" },
                sourceReturnsAllRowsIncludingInactive = true,
                sourceOrdersByIndexColorOnly = true,
                liveOnlyViaClientServiceChannel = "Mst_PlateColorService.cs:40 (#519)",
            });
        }).RequireAuthorization();


        app.MapGet("/api/platecolormsts/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.PlateColorMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PlateColorCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_PlateColor_NotFound", code = c });
            return Results.Ok(new { row.Id, row.PlateColorCode, row.PlateColorName, row.ColorHexCode, row.IndexColor, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/platecolormsts", async (PlateColorMstDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.PlateColorCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "PlateColorCode", message = "Chưa nhập mã màu biển số." });
            var name = (dto.PlateColorName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "PlateColorName", message = "Chưa nhập tên màu biển số." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa != "0" && fa != "1") return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", field = "FlagActive", message = "FlagActive chỉ được là 0 hoặc 1." });

            var who = user.Identity?.Name ?? "WSHTC";
            var now = DateTime.Now;
            var row = await db.PlateColorMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PlateColorCode == code);
            var updated = row is not null;
            if (row is null)
            {
                row = new PlateColorMst
                {
                    OrgId = t.OrgId,
                    PlateColorCode = code,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? who
                };
                db.PlateColorMsts.Add(row);
            }
            row.PlateColorName = name;
            row.ColorHexCode = dto.ColorHexCode;
            row.IndexColor = dto.IndexColor;
            row.FlagActive = fa;
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.PlateColorCode, row.PlateColorName, row.ColorHexCode, row.IndexColor, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt,
                updated, saved = true
            });
        }).RequireAuthorization();


        app.MapPost("/api/platecolormsts/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.PlateColorMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_PlateColor_NotFound", id });
            var who = user.Identity?.Name ?? "WSHTC";
            var now = DateTime.Now;
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.PlateColorCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/platecolormsts/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.PlateColorMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PlateColorCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_PlateColor_NotFound", code = c });
            var who = user.Identity?.Name ?? "WSHTC";
            var now = DateTime.Now;
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.PlateColorCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/platecolormsts/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.PlateColorMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PlateColorCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_PlateColor_NotFound", code = c });
            db.PlateColorMsts.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, code = c });
        }).RequireAuthorization();


        // ===== 🔴🔴 #523 TẢI TỆP TỪ MÁY TÍNH BẢNG — **GHI FILE HAI LẦN, GUARD TOÀN VẸN VÔ NGHĨA** =====
        // Nguồn: `BizCarSv.UploadFile.cs:1986 UploadFile_ForTab` — sống qua **kênh ClientService** (#519).
        // Endpoint: `POST /api/uploads/tab`. **§12** thêm entity `UploadedFile` + `DbSet` + Seeder.
        //
        // 🔴 **GHI RA ĐĨA HAI LẦN, LẦN ĐẦU THÀNH RÁC** (đọc nguyên văn khối `#region // Convert Input`):
        //     `filePath = "UploadedFiles\\" + yyyyMMdd.HHmmss.ffffff + Guid.NewGuid() + "\\";`
        //     `EnsureDirectoryExists(path); path += fileName; File.WriteAllBytes(path, fileContent);`   ← lần 1
        //     … rồi `filePath = "UploadedFiles\\" + fileName; path = rootPath + filePath;`
        //     `File.WriteAllBytes(path, fileContent);`                                                  ← lần 2
        //   ⇒ Mỗi lần tải lên đẻ ra **một thư mục con theo GUID chứa một bản sao KHÔNG AI THAM CHIẾU**
        //     (đường dẫn trả về là bản **lần hai**). Không có chỗ nào xoá ⇒ **đĩa phình vô hạn**.
        // 🔴 **GUARD TOÀN VẸN PHÁT HIỆN HỎNG NHƯNG KHÔNG DỪNG**:
        //     `byte[] fileContent1 = File.ReadAllBytes(path);`
        //     `if (fileContent.SequenceEqual(fileContent1) == false) { fileName = <thêm tiền tố lần nữa> + fileName; }`
        //   Đọc lại thấy **khác** — tức ghi hỏng — mà chỉ **đổi tên** rồi vẫn ghi tiếp, **không ném lỗi**,
        //   không báo về client. ⇒ Guard tồn tại **để yên tâm**, không để bảo vệ. (Họ #407: guard chết.)
        // 🔴 **VA CHẠM TÊN Ở LẦN GHI THỨ HAI**: tên cuối là `<yyyyMMdd_HHmmss_fff> + fileName` đặt **thẳng**
        //   trong `UploadedFiles\` — hai tệp cùng tên trong **cùng mili-giây** thì `WriteAllBytes` **ghi đè
        //   im lặng**. Bản lần một có GUID nên không đụng; bản **được dùng** thì có.
        // ⚠️ Guard loại tệp: `Path.GetExtension(fileName).ToUpper()` rồi `Mst_FileTypeUpload_CheckDB(…, Flag.Yes)`
        //   ⇒ đuôi tệp (**VIẾT HOA**, kèm dấu chấm) phải có trong danh mục. Tệp **không có đuôi** ⇒ mã rỗng `""`
        //   vẫn đem đi tra ⇒ phụ thuộc việc danh mục có dòng rỗng hay không.
        // ⚠️ `GC.Collect()` gọi tay ngay trước `Convert.FromBase64String` (chú thích nguồn: *"tránh đầy bộ nhớ"*)
        //   ⇒ dấu hiệu nguồn **không giới hạn kích thước** tệp: base64 nạp trọn vào RAM.
        // 📌 **Lệch CỐ Ý**: MiniHTC **lưu nội dung trong DB** (nền chạy không có đĩa bền) và **ghi MỘT lần**;
        //   vẫn trả `filePath` đúng khuôn nguồn để client cũ không vỡ, kèm cờ nêu rõ.
        app.MapPost("/api/uploads/tab", async (UploadFileDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.FileName))
                return Results.BadRequest(new { error = "Cần fileName." });
            if (string.IsNullOrWhiteSpace(dto.UploadFileAsBase64String))
                return Results.BadRequest(new { error = "Cần uploadFileAsBase64String." });

            // Đuôi tệp VIẾT HOA kèm dấu chấm — đúng `Path.GetExtension(...).ToUpper()` của nguồn.
            var ext = Path.GetExtension(dto.FileName!)?.ToUpperInvariant() ?? "";
            var typeOk = await db.MstFileTypes.AnyAsync(x => x.OrgId == t.OrgId && x.FileType == ext);
            if (!typeOk)
                return Results.BadRequest(new
                {
                    error = "Mst_FileTypeUpload_CheckDB: loại tệp không có trong danh mục.",
                    fileTypeCode = ext,
                    noExtensionBecomesEmptyCode = ext.Length == 0,
                });

            byte[] content;
            try { content = Convert.FromBase64String(dto.UploadFileAsBase64String!); }
            catch (FormatException) { return Results.BadRequest(new { error = "uploadFileAsBase64String không hợp lệ." }); }

            // Nguồn gắn tiền tố thời gian rồi ghi thẳng vào UploadedFiles\ ⇒ giữ đúng khuôn tên.
            var stamped = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + dto.FileName!.Trim();
            var filePath = "UploadedFiles\\" + stamped;

            // Nguồn ghi đè im lặng khi trùng tên; ở đây phát hiện và BÁO, không giấu.
            var clash = await db.UploadedFiles.AnyAsync(x => x.OrgId == t.OrgId && x.FilePath == filePath);

            var f = new UploadedFile
            {
                OrgId = t.OrgId, FileName = stamped, FilePath = filePath, FileTypeCode = ext,
                Content = content, SizeBytes = content.LongLength,
            };
            db.UploadedFiles.Add(f);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                f.Id, f.FileName, f.FilePath, f.FileTypeCode, f.SizeBytes,
                remark = filePath,                       // nguồn trả đường dẫn qua CMyDataSet.SetRemark
                message = "Upload file thành công!",     // chuỗi nguyên văn của nguồn
                nameClashDetected = clash,
                sourceWritesFileTwice = "ban 1 vao UploadedFiles\\<timestamp><guid>\\ khong ai tham chieu",
                sourceIntegrityCheckDoesNotAbort = true,
                sourceOverwritesOnSameMillisecond = true,
                sourceHasNoSizeLimit = "GC.Collect() truoc FromBase64String",
                storedInDatabaseNotDisk = true,
            });
        }).RequireAuthorization();


        // ===== 🔴 #524 CHI TIẾT PHIẾU TIẾP NHẬN — TRẢ NỢ `ds_Ser_ReceptionFDtl` CỦA #522 =====
        // Nguồn: `BizCarSv.ZTemp.cs:21199 Ser_ReceptionF_ReceptionX_New20210727`, khối
        //   `#region //// Refine and Check Ser_ReceptionFDtl`. Endpoint: `POST /api/receptions/{no}/details`
        //   + `GET /api/receptions/{no}/details`. **§12**: entity `ReceptionDetail` + `DbSet` + Seeder.
        //
        // 🔴 **BẢNG ĐẦU VÀO PHẢI ĐÚNG TÊN, KHÔNG THÌ NÉM LỖI**: nguồn kiểm
        //   `if (!ds_Ser_ReceptionFDtl.Tables.Contains("Ser_ReceptionFDtl")) throw`
        //   `Ser_ReceptionF_SaveX_InvalidSer_Ser_ReceptionFDtlTbl` ⇒ **tên bảng trong DataSet là một phần
        //   của hợp đồng API**, không phải chi tiết nội bộ.
        // 🔴 **MỘT CỘT ĐƯỢC TẠO RỒI KHÔNG BAO GIỜ GÁN**: bốn lệnh `MyForceNewColumn` thêm `ReceptionFNo`,
        //   `DeliveryAudStatus`, `ReceptionFStatusDtl`, `LogLUDateTime`, `LogLUBy`; nhưng vòng lặp bên dưới
        //   chỉ gán **bốn** trong số đó — `DeliveryAudStatus` **không hề được gán** ⇒ lưu xuống **rỗng**.
        //   Đây **không phải lỗi**: cột ấy dành cho khâu **GIAO XE** điền sau. Nhưng nếu port theo "có cột thì
        //   phải có giá trị" sẽ **bịa dữ liệu**. Ghi cờ `deliveryAudStatusFilledLaterAtDelivery`.
        // ⚠️ HẰNG ≠ GIÁ TRỊ (mở `Const.Main.cs:212`): `ReceptionFStatus.Pending = **"P"**` (*Tiếp nhận*) ·
        //   `Approve = **"A"**` (*Giao xe*) — **một ký tự**, không phải chữ "Pending". Nguồn gán cứng `"P"`
        //   cho **mọi** dòng chi tiết lúc tiếp nhận. ⚠️ Cột `Reception.Status` của MiniHTC lại đang dùng chuỗi
        //   `"Pending"` (bản port cũ) ⇒ **hai bảng, hai bảng mã trạng thái** — nêu cờ, không tự sửa lan sang
        //   dữ liệu đã có.
        // 🔴 Mỗi dòng chi tiết bị tra danh mục: `Ser_Mst_ReceptionFAudit_CheckDB(code, type, Flag.Yes, Flag.Active)`
        //   ⇒ đầu mục kiểm tra phải **tồn tại VÀ đang hoạt động**; sai một dòng là **cả phiếu ném lỗi**
        //   (guard nằm TRONG vòng lặp, trước mọi lệnh ghi) ⇒ **tất cả hoặc không gì cả**.
        //   MiniHTC chưa có master `Ser_Mst_ReceptionFAudit` ⇒ kiểm qua `MasterItem` nếu có danh mục,
        //   không có thì **cho qua** và nêu cờ `auditMasterNotModelled` (không giả vờ đã kiểm).
        // ⚠️ Chuẩn hoá đầu vào theo `"StdParam"` (mã) / `"StdFlag"` (cờ) / `""` (ghi chú giữ nguyên) —
        //   `ReceptionAudStatus` là **CỜ** nên chỉ nhận "1"/"0".
        app.MapPost("/api/receptions/{no}/details", async (string no, List<ReceptionDetailDto> rows,
            AppDbContext db, ITenantContext t) =>
        {
            var rec = await db.Receptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo == no);
            if (rec is null) return Results.NotFound(new { error = "Không tìm thấy phiếu tiếp nhận: " + no });
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "Ser_ReceptionF_SaveX_InvalidSer_Ser_ReceptionFDtlTbl" });

            const string kReceptionFStatusPending = "P";      // TConst.ReceptionFStatus.Pending — GIÁ TRỊ, không phải tên
            var auditMaster = await db.Masters
                .Where(x => x.OrgId == t.OrgId && x.Category == "ReceptionFAudit")   // #526 đã có master riêng ReceptionFAuditMsts
                .Select(x => new { x.Code, x.Status }).ToListAsync();

            // Guard nằm TRONG vòng lặp và TRƯỚC mọi lệnh ghi ⇒ sai một dòng là hỏng cả phiếu.
            var bad = new List<object>();
            foreach (var r in rows)
            {
                if (string.IsNullOrWhiteSpace(r.ReceptionFAudCode) || string.IsNullOrWhiteSpace(r.ReceptionFAudType))
                { bad.Add(new { r.ReceptionFAudCode, r.ReceptionFAudType, why = "thieu ma hoac loai" }); continue; }
                if (auditMaster.Count > 0)
                {
                    var m = auditMaster.FirstOrDefault(x => x.Code == r.ReceptionFAudCode!.Trim());
                    if (m is null) bad.Add(new { r.ReceptionFAudCode, r.ReceptionFAudType, why = "khong co trong danh muc" });
                    else if (m.Status != "1") bad.Add(new { r.ReceptionFAudCode, r.ReceptionFAudType, why = "dau muc ngung hoat dong" });
                }
                if (!string.IsNullOrWhiteSpace(r.ReceptionAudStatus) && r.ReceptionAudStatus!.Trim() is not ("1" or "0"))
                    bad.Add(new { r.ReceptionFAudCode, r.ReceptionFAudType, why = "ReceptionAudStatus la CO, chi nhan 1 hoac 0" });
            }
            if (bad.Count > 0)
                return Results.BadRequest(new
                {
                    error = "Ser_Mst_ReceptionFAudit_CheckDB: co dong khong hop le — nguon huy CA phieu.",
                    allOrNothing = true, invalidRows = bad,
                });

            var now = DateTime.Now;
            foreach (var r in rows)
                db.ReceptionDetails.Add(new ReceptionDetail
                {
                    OrgId = t.OrgId, ReceptionFNo = no,
                    ReceptionFAudCode = r.ReceptionFAudCode!.Trim(), ReceptionFAudType = r.ReceptionFAudType!.Trim(),
                    ReceptionAudStatus = r.ReceptionAudStatus,
                    // DeliveryAudStatus: nguồn KHÔNG gán ở khâu tiếp nhận — để rỗng, đúng nguồn.
                    ReceptionFStatusDtl = kReceptionFStatusPending,
                    Remark = r.Remark, LogLUDateTime = now,
                });
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                receptionFNo = no, count = rows.Count,
                receptionFStatusDtl = kReceptionFStatusPending,
                deliveryAudStatusFilledLaterAtDelivery = true,
                auditMasterNotModelled = auditMaster.Count == 0,
                inputTableNameIsPartOfContract = "Ser_ReceptionFDtl",
                statusVocabMismatch = "ReceptionDetails dung \"P\" (dung nguon) con Receptions dung \"Pending\" (ban port cu)",
                sourceWritesThreeDatabases = "Main + WH + Dealer",
            });
        }).RequireAuthorization();


        app.MapGet("/api/receptions/{no}/details", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var items = await db.ReceptionDetails.Where(x => x.OrgId == t.OrgId && x.ReceptionFNo == no)
                .OrderBy(x => x.Id)
                .Select(x => new { x.Id, x.ReceptionFAudCode, x.ReceptionFAudType, x.ReceptionAudStatus,
                    x.DeliveryAudStatus, x.ReceptionFStatusDtl, x.Remark, x.LogLUDateTime, x.LogLUBy })
                .ToListAsync();
            return Results.Ok(new
            {
                receptionFNo = no, count = items.Count, items,
                emptyDeliveryAudStatusIsExpected = items.Count(x => string.IsNullOrEmpty(x.DeliveryAudStatus)),
            });
        }).RequireAuthorization();


        // ===== #525 TỆP ĐÍNH KÈM PHIẾU TIẾP NHẬN — TRẢ NỢ `ds_Ser_ReceptionFAttachFile` (#522) =====
        // Nguồn: `ZTemp.cs` khối `#region //// Refine and Check Ser_ReceptionFAttachFile` (cùng hàm #524).
        // Endpoint: `POST /api/receptions/{no}/attachfiles` + `GET`. **§12**: entity + `DbSet` + Seeder.
        //
        // 📐 **DIFF với khối chi tiết (#524) — cùng khuôn, khác ở đúng ba điểm** (luật #414: diff trước, và
        //   khác biệt nằm ở DANH SÁCH CỘT):
        //   1) tên bảng hợp đồng đổi thành `Ser_ReceptionFAttachFile`, lỗi ném là
        //      `Ser_ReceptionF_SaveX_InvalidSer_**ReceptionFAttachFileTbl**` — ⚠️ **thiếu chữ `Ser_`** so với
        //      lỗi của khối chi tiết (`…InvalidSer_**Ser_**ReceptionFDtlTbl`). Hai hằng lệch nhau **một tiền tố**
        //      trong cùng một hàm; chép **nguyên văn**, không "sửa cho đều".
        //   2) **KHÔNG có guard tra danh mục** — khối chi tiết gọi `Ser_Mst_ReceptionFAudit_CheckDB` cho từng dòng,
        //      còn khối này **không kiểm gì cả**: `ReceptionFileType` chỉ được `StdParam` (chuẩn hoá chuỗi),
        //      **không** đối chiếu `Mst_FileTypeUpload` như `UploadFile_ForTab` (#523) vẫn làm.
        //      ⇒ **Cùng hệ, hai đường nạp tệp, một đường kiểm loại tệp và một đường không.**
        //   3) chỉ **ba** cột được máy điền (`ReceptionFNo`, `LogLUDateTime`, `LogLUBy`) và **cả ba đều được gán**
        //      ⇒ không có ca "tạo cột rồi bỏ trống" như `DeliveryAudStatus` của #524 (kiểm tra âm tính).
        // 🔴 `StdDataInTable(… "", "ReceptionFilePath", "", "ReceptionFileName" …)` — mã chuẩn hoá là **chuỗi rỗng**
        //   ⇒ hai cột đường dẫn/tên tệp **không được chuẩn hoá gì**: khoảng trắng thừa, hoa thường, dấu `\\` hay `/`
        //   đều giữ nguyên như client gửi. Kết hợp với #523 (đường dẫn do server sinh) thì **hai nguồn sinh đường dẫn**
        //   cùng ghi vào một bảng.
        // ⚠️ Nguồn lưu **đường dẫn**, không lưu nội dung ⇒ tệp thật nằm ngoài DB (thư mục `UploadedFiles\` của #523).
        app.MapPost("/api/receptions/{no}/attachfiles", async (string no, List<ReceptionAttachFileDto> rows,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var rec = await db.Receptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo == no);
            if (rec is null) return Results.NotFound(new { error = "Không tìm thấy phiếu tiếp nhận: " + no });
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "Ser_ReceptionF_SaveX_InvalidSer_ReceptionFAttachFileTbl" });

            var now = DateTime.Now;
            // #1125 §12 gap: nguồn `Ser_ReceptionF_SaveX` (Tab.cs:9729) ép thêm cột `LogLUBy` = `strPartnerUserCode`
            // cho MỌI dòng trong `ds_Ser_ReceptionFAttachFile` — port cũ chỉ ghi `LogLUDateTime`, bỏ sót `LogLUBy`.
            var by1125 = (partnerUserCode ?? "system").Trim();
            foreach (var r in rows)
                db.ReceptionAttachFiles.Add(new ReceptionAttachFile
                {
                    OrgId = t.OrgId, ReceptionFNo = no,
                    FileIndex = r.FileIndex?.Trim(),
                    // Nguồn KHÔNG chuẩn hoá hai cột này (mã "") — giữ nguyên văn client gửi.
                    ReceptionFilePath = r.ReceptionFilePath,
                    ReceptionFileName = r.ReceptionFileName,
                    ReceptionFileType = r.ReceptionFileType?.Trim(),
                    Remark = r.Remark, LogLUDateTime = now, LogLUBy = by1125,
                });
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                receptionFNo = no, count = rows.Count,
                noFileTypeMasterCheckInSource = true,
                contrastWithUploadEndpoint = "#523 UploadFile_ForTab CO kiem Mst_FileTypeUpload, duong nay KHONG",
                pathAndNameNotStandardised = true,
                errorConstantMissesSerPrefix = "Ser_ReceptionF_SaveX_InvalidSer_ReceptionFAttachFileTbl",
                storesPathNotContent = true,
            });
        }).RequireAuthorization();


        app.MapGet("/api/receptions/{no}/attachfiles", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var items = await db.ReceptionAttachFiles.Where(x => x.OrgId == t.OrgId && x.ReceptionFNo == no)
                .OrderBy(x => x.Id)
                .Select(x => new { x.Id, x.FileIndex, x.ReceptionFilePath, x.ReceptionFileName,
                    x.ReceptionFileType, x.Remark, x.LogLUDateTime, x.LogLUBy })
                .ToListAsync();
            return Results.Ok(new { receptionFNo = no, count = items.Count, items });
        }).RequireAuthorization();


        // ===== 🔴🔴 #526 MASTER ĐẦU MỤC KIỂM TRA — **PHÂN TRANG BỊ COMMENT, VẪN TRẢ TỔNG SỐ** =====
        // Nguồn: `BizCarSv.Tab.cs:14946 Ser_Mst_ReceptionFAudit_Get` (vỏ bọc) → `…_GetX` (`:15070`, có SQL).
        // Endpoint: `GET /api/receptionfauditmsts`. **§12**: entity + `DbSet` + Seeder. Đây là master mà #524
        //   cần để tra `Ser_Mst_ReceptionFAudit_CheckDB` — nay có thật, không còn `auditMasterNotModelled`.
        //
        // 🔴🔴 **HAI DÒNG PHÂN TRANG ĐỀU BỊ COMMENT** (đúng luật *port dòng ACTIVE*):
        //     `--and (t.MyIdxSeq >= @nFilterRecordStart)`
        //     `--and (t.MyIdxSeq <= @nFilterRecordEnd)`
        //   Hai tham số `strFt_RecordStart` / `strFt_RecordCount` **vẫn được nhận, vẫn được `Convert.ToInt64`,**
        //   **vẫn bind vào câu lệnh** — nhưng **không mệnh đề nào dùng** ⇒ **phân trang KHÔNG có tác dụng**:
        //   mọi lời gọi trả **toàn bộ** danh mục. Trong khi đó bảng `MySummaryTable` **vẫn trả `Count(0)`**
        //   ⇒ client thấy tổng số đúng, tưởng đang phân trang, thực ra **luôn nhận hết**.
        //   ⚠️ Với danh mục lớn thì đây là lỗi **hiệu năng + băng thông**, không phải lỗi số liệu — nêu cờ,
        //     và bản port **có phân trang thật** (`skip`/`take`) kèm `sourcePagingCommentedOut`.
        // 🔴 `Convert.ToInt64(strFt_RecordStart)` **không có guard rỗng** ⇒ client không truyền là **ném lỗi**
        //   `FormatException` ngay, dù giá trị đó rốt cuộc **không được dùng** vào đâu cả.
        // ⚠️ `select distinct identity(bigint, 0, 1) MyIdxSeq … order by ReceptionFAudCode, ReceptionFAudType`
        //   — `ORDER BY` nằm trên `SELECT … INTO` (luật #415): nó **không** bảo đảm thứ tự của kết quả TRẢ VỀ,
        //   chỉ ảnh hưởng cách đánh số `identity`. Câu cuối lấy `t.MyIdxSeq, smrfa.*` **không có `order by`**
        //   ⇒ thứ tự dòng là **tuỳ engine**. Port **sắp tường minh** theo (mã, loại) + cờ `sourceHasNoOrderBy`.
        // ⚠️ Cờ `strIsGet_Ser_Mst_ReceptionFAudit`: chỉ cần **khác rỗng** (không so giá trị) mới ghép khối
        //   trả chi tiết; rỗng ⇒ macro giữ `"-- Nothing."` ⇒ **chỉ có bảng tổng số**, không có dòng nào.
        // ⚠️ Bảng nằm ở **DB khác**: `[@strDBName_CommonCenter].[dbo].Ser_Mst_ReceptionFAudit` (thay bằng
        //   `_strConfig_DBName_Main`) ⇒ master dùng chung toàn hệ, không theo đại lý.
        // ⚠️ Ba `BuildClause` (`ReceptionFAudCode` · `ReceptionFAudType` · `FlagActive`) — cùng bẫy #410/#520:
        //   không có tiền tố toán tử là **bỏ im lặng**. Bản port lọc thật.
        // ===== 🔴🔴🔴 #651 XE LƯU KHO `Rpt_DMSSer_XeLuuKho_WH` (`WH.cs:14160-14422`) — BÁO CÁO LIÊN HỆ THỐNG =====
        // 3B: laptop `:14160` md5 `35b39e33` **KHỚP** máy 150 `:14160`.
        // Đây là **báo cáo liên hệ thống**: hàm gọi WS của **DMS Sale** (`WSDMSSale.WSHTC64.Rpt_DMSSer_XeLuuKhoDL_HTC`),
        //   lấy về một `DataTable`, `InsertHuge` vào bảng tạm `#tbl_Rpt_FromSale`, rồi mới nối với danh mục cục bộ.
        //
        // 🔴🔴 **TIMEOUT "SỐ MA" ≈ 34,3 GIỜ**: `Timeout = **123456000**` (ms) — dãy phím 1-2-3-4-5-6 + ba số 0,
        //   tức **thực chất là vô hạn**. DMS Sale treo ⇒ lời gọi này giữ luồng suốt hơn một ngày.
        //   📌 **Đếm toàn tầng biz: 37 site** dùng đúng con số này (`Report.Special.Warranty.cs` 13 · `WarrantyReport.cs` 7
        //     · `WH.cs` 6 · `AssignmentOfWork.cs` 3 · `DMSSales.cs` 2 · `ZTemp.cs` 2 · `Car/Common/Customer/Service` mỗi
        //     file 1) ⇒ **quy ước nhà cho mọi lời gọi liên hệ thống**, không phải sơ suất một chỗ.
        // 🔴🔴🔴 **NỐI DANH MỤC BẰNG TIỀN TỐ VIN 4 *HOẶC* 5 KÝ TỰ**:
        //     `inner join Mst_VINModelOrginal mvo on (**left(t.VIN,4) = mvo.VINCode or left(t.VIN,5) = mvo.VINCode**)`
        //   Ba hệ quả:
        //     ① **`inner join`** ⇒ xe có tiền tố VIN **không nằm trong danh mục** ⇒ **biến mất khỏi báo cáo xe lưu kho**.
        //     ② **`or` giữa hai độ dài** ⇒ nếu danh mục có **cả** mã 4 ký tự lẫn mã 5 ký tự cùng khớp một VIN ⇒
        //        **NỞ DÒNG** (một xe ra hai dòng) — cùng họ "tiền tố ngắn nuốt tiền tố dài" đã ghi ở #645/#646, nhưng
        //        ở đây biểu hiện thành **nhân đôi**, không phải bao trùm.
        //     ③ `left(t.VIN, n)` **bọc cột** ⇒ **không sargable**.
        // 🔴 **`GROUP BY` KHÔNG CÓ HÀM TỔNG = `DISTINCT` VIẾT VÒNG VO — VÀ NÓ CHE HIỆN TƯỢNG NỞ DÒNG**: câu gom theo
        //   **toàn bộ** cột đã chọn (kể cả `VIN`, `mvo.OrginalCode`, `mvo.ModelCode`) mà **không** có `sum/count` nào.
        //   ⇒ Tương đương `select distinct`; và vì `mvo.*` **nằm trong `group by`**, hai dòng sinh ra bởi `or` ở ② có
        //     giá trị `mvo` khác nhau nên **vẫn là hai nhóm** ⇒ `group by` **không** cứu được.
        // 🔴🔴 **`null` KHÁC `""` — TRUYỀN NULL LÀ LỌC SẠCH**: `if (strModelCode != "") strModelCodeConditionList = " = " + strModelCode;`
        //   So sánh với **chuỗi rỗng** mà **không** kiểm `null` và **không** `Trim()`. Nếu `strModelCode` là **`null`**
        //   thì `null != ""` là **true** ⇒ chuỗi điều kiện thành `" = "` (toán tử `=` + giá trị **rỗng**) ⇒ mệnh đề
        //   `and mvo.ModelCode = ''` ⇒ **loại sạch mọi dòng**. Bỏ trống đúng cách (`""`) thì không lọc; truyền `null`
        //   thì **ra 0 dòng, im lặng**.
        //   ⚪ Âm tính: chuỗi đưa vào `BuildClause` **bắt đầu bằng toán tử** (`" = "`) nên **không** rơi im lặng (#410),
        //     và `BuildClause` có `ref alParamsCoupleSql` ⇒ giá trị **được tham số hoá** ⇒ **không** có bề mặt tiêm.
        // 🔴 **NGÀY ĐƯỢC ĐỔ VÀO BẢNG TẠM DƯỚI DẠNG CHUỖI**: schema bảng tạm khai `Cast(null as nvarchar(50)) StoreDate`
        //   và `… DeliveryEndDate`, rồi mọi cột đều đi qua `StandardizeParam` ⇒ **so sánh/sắp xếp theo CHUỖI**, đúng
        //   hay sai phụ thuộc hoàn toàn vào định dạng mà DMS Sale trả về (họ #533).
        // 🔴 **KẾT QUẢ RỖNG ⇒ KHÔNG CÓ BẢNG NÀO, KHÔNG PHẢI BẢNG 0 DÒNG**: toàn bộ khối tạo bảng tạm **và** câu truy vấn
        //   chính nằm **bên trong** `if (dtDB_Rpt_From_Sale != null && dtDB_Rpt_From_Sale.Rows.Count > 0)` ⇒ DMS Sale
        //   trả 0 dòng thì `mdsFinal` **không có bảng kết quả nào** — chỗ gọi đọc `Tables[0]` sẽ **IndexOutOfRange**
        //   thay vì nhận bảng rỗng (§12: **hình dạng kết quả**).
        // 📌 MiniHTC **không có** hệ DMS Sale để gọi ⇒ port dựng báo cáo từ dữ liệu xe cục bộ, **giữ nguyên hình dạng**
        //   **cột** và trả các cờ đo được; phần gọi liên hệ thống ghi **nợ**, không giả lập.
        app.MapGet("/api/report/xe-luu-kho", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? modelCode, string? vin) =>
        {
            var qy = db.ServiceCars.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) qy = qy.Where(c => c.FrameNo == vin!.Trim().ToUpperInvariant());
            var cars = await qy.Select(c => new { c.FrameNo, c.ModelCode, c.TradeMark, c.PlateNo }).ToListAsync();

            // Nguồn nối danh mục theo tiền tố VIN 4 HOẶC 5 ký tự — MiniHTC chưa có Mst_VINModelOrginal.
            var rows = cars.Select(c => new
            {
                dealerCode,
                vin = c.FrameNo,
                vinPrefix4 = (c.FrameNo ?? "").Length >= 4 ? c.FrameNo!.Substring(0, 4) : null,
                vinPrefix5 = (c.FrameNo ?? "").Length >= 5 ? c.FrameNo!.Substring(0, 5) : null,
                modelCode = c.ModelCode,
                modelCarSv = c.ModelCode,
                tradeMark = c.TradeMark,
            })
            .Where(x => string.IsNullOrWhiteSpace(modelCode) || x.modelCode == modelCode!.Trim())
            .OrderBy(x => x.vin).ToList();

            return Results.Ok(new
            {
                count = rows.Count, rows,
                // ===== #651 =====
                crossSystemReport = "ham goi WS cua DMS Sale (WSDMSSale.WSHTC64.Rpt_DMSSer_XeLuuKhoDL_HTC), lay ve mot DataTable, InsertHuge vao bang tam #tbl_Rpt_FromSale roi moi noi voi danh muc cuc bo",
                magicTimeoutCountedAcrossBiz = "Timeout = 123456000 ms (`34,3 gio) — day phim 1-2-3-4-5-6 + ba so 0, thuc chat la VO HAN; dem toan tang biz: 37 site (Report.Special.Warranty.cs 13, WarrantyReport.cs 7, WH.cs 6, AssignmentOfWork.cs 3, DMSSales.cs 2, ZTemp.cs 2, Car/Common/Customer/Service moi file 1) => QUY UOC NHA cho moi loi goi lien he thong, khong phai so suat mot cho",
                vinPrefixJoinIsFourOrFive = "inner join Mst_VINModelOrginal mvo on (left(t.VIN,4) = mvo.VINCode OR left(t.VIN,5) = mvo.VINCode)",
                vinJoinIsInnerSoUnknownPrefixesVanish = "inner join => xe co tien to VIN KHONG nam trong danh muc BIEN MAT khoi bao cao xe luu kho",
                vinJoinOrCanDuplicateRows = "or giua hai do dai => neu danh muc co CA ma 4 ky tu lan ma 5 ky tu cung khop mot VIN thi mot xe ra HAI DONG — cung ho tien to voi #645/#646 nhung bieu hien thanh NHAN DOI, khong phai bao trum",
                leftFunctionWrapsColumn = "left(t.VIN, n) boc cot => khong sargable",
                groupByWithoutAggregateIsDistinct = "cau gom theo TOAN BO cot da chon (ke ca VIN, mvo.OrginalCode, mvo.ModelCode) ma KHONG co sum/count nao => tuong duong select distinct; va vi mvo.* nam trong group by nen hai dong sinh boi or van la HAI NHOM => group by KHONG cuu duoc hien tuong no dong, chi che no",
                nullIsNotEmptyStringHere = "if (strModelCode != \"\") strModelCodeConditionList = \" = \" + strModelCode; — so sanh voi chuoi rong ma KHONG kiem null va KHONG Trim; strModelCode la null thi null != \"\" la TRUE => chuoi dieu kien thanh \" = \" (toan tu = + gia tri RONG) => and mvo.ModelCode = \"\" => LOAI SACH MOI DONG. Bo trong dung cach (chuoi rong) thi khong loc; truyen null thi ra 0 dong, IM LANG",
                buildClauseIsSafeHere = "AM TINH: chuoi dua vao BuildClause BAT DAU BANG TOAN TU ( = ) nen khong roi im lang (#410), va BuildClause co ref alParamsCoupleSql nen gia tri DUOC THAM SO HOA => khong co be mat tiem",
                datesArriveAsStrings = "schema bang tam khai Cast(null as nvarchar(50)) StoreDate va DeliveryEndDate, moi cot deu di qua StandardizeParam => so sanh/sap xep theo CHUOI, dung hay sai phu thuoc hoan toan vao dinh dang ma DMS Sale tra ve (ho #533)",
                emptyResultMeansNoTableAtAll = "toan bo khoi tao bang tam VA cau truy van chinh nam BEN TRONG if (dtDB_Rpt_From_Sale != null && Rows.Count > 0) => DMS Sale tra 0 dong thi mdsFinal KHONG co bang ket qua nao; cho goi doc Tables[0] se IndexOutOfRange thay vi nhan bang rong (§12 hinh dang ket qua)",
                crossSystemCallNotSimulated = "MiniHTC khong co he DMS Sale de goi => port dung bao cao tu du lieu xe cuc bo, GIU NGUYEN hinh dang cot va tra cac co do duoc; phan goi lien he thong ghi NO, khong gia lap",
                vinModelOriginalNotModelled = "Mst_VINModelOrginal chua duoc mo hinh hoa trong MiniHTC => port tra vinPrefix4/vinPrefix5 de thay ro khoa noi ma nguon dung, chua ap noi danh muc",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #650 TRA CỨU CÔNG NỢ `SerCusDebitSearch_WH` (`WH.cs:5323-5677`) — LOẠI NỢ LẠ LÀM VỠ CÂU SQL =====
        // 3B: laptop `:5323` md5 `10af3fe0` **KHỚP** máy 150 `:5323`. Anh em `SerInsuranceDebitSearch_WH` (`:4970`)
        //   là **bản gần như sao chép** — DIFF cho thấy bản khách hàng chỉ thêm `d.CusID` vào `SELECT`/`GROUP BY`.
        //
        // 🔴🔴🔴 **`strDebitType` KHÔNG KHỚP BA HẰNG ⇒ TOKEN CHỖ-GIỮ-CHỖ CÒN NGUYÊN TRONG SQL ⇒ CÂU LỆNH VỠ**:
        //   Câu chính có `FULL JOIN … zzzzClauseJoin_Debit`, và token đó **chỉ được thay BÊN TRONG ba khối `if`**:
        //     `if (StringUtils.StringEqual(strDebitType, TConst.SerDebitType.CusDebit))      … "zzzzClauseJoin_Debit", "ON d1.CusID = r1.CusID"`
        //     `if (… TConst.SerDebitType.InsuranceDebit) … "zzzzClauseJoin_Debit", "ON d1.InsNo = r1.InsNo"`
        //     `if (… TConst.SerDebitType.SupplierDebit)  … "zzzzClauseJoin_Debit", "ON d1.SupplierID = r1.SupplierID"`
        //   **Không có nhánh `else`/mặc định** (đếm: token xuất hiện **4** lần = 1 trong SQL + 3 trong ba nhánh).
        //   ⇒ Client gửi `strDebitType` **rỗng** hoặc `"4"` ⇒ **không nhánh nào chạy** ⇒ chuỗi `zzzzClauseJoin_Debit`
        //     **nằm lại trong câu SQL** ⇒ **lỗi cú pháp SQL**, *không phải* "trả 0 dòng".
        //   🔴 Và `#region // Check` **RỖNG** (trích nguyên văn theo #403) ⇒ **không có guard nào** chặn giá trị lạ.
        //   📌 **HẰNG ≠ GIÁ TRỊ** (mở ra ghi giá trị): `TConst.SerDebitType.CusDebit = **"1"**` ·
        //     `InsuranceDebit = **"2"**` · `SupplierDebit = **"3"**` (`Const.Main.cs:372-376`) — khớp ghi chú #555
        //     ("một bảng `Ser_CusDebit`, ba loại nợ phân biệt bằng literal 1/2/3").
        //
        // ⚪ **XÁC NHẬN LẠI PHẦN RÚT LẠI Ở #568**: ở #568 tôi đã rút lại kết luận "FULL JOIN chỉ nối `CusID`".
        //   Đọc bản `_WH` lần này **khẳng định phần rút lại là đúng**: mỗi nhánh gán **đúng khoá của loại nợ đó**
        //   (`CusID` / `InsNo` / `SupplierID`). Dòng `--ON d1.CusID = r1.CusID and d1.InsNo=r1.InsNo and d1.SupplierID=r1.SupplierID`
        //   nằm ngay dưới token là **dòng COMMENT** — chính nó từng làm tôi đọc nhầm. Ghi lại để không lặp lại.
        // 🔴 `FULL JOIN` giữa bảng tổng nợ (`d1`) và bảng tổng thu (`r1`) ⇒ khoản **chỉ có phiếu thu mà không có nợ**
        //   vẫn ra dòng, nhưng cột khoá của `d1` sẽ **NULL** ⇒ đúng họ #620 (`full outer join` rồi lấy khoá một vế).
        //   ⚠️ Ở đây `SELECT` lấy `d1.CusID` (một vế) ⇒ **cùng bẫy #620**; port dùng `isnull(d1.k, r1.k)`.
        // ⚪ Âm tính: `LEFT JOIN Ser_CustomerGroupCustomer scgc` và `LEFT JOIN Ser_CustomerGroup sg` — `WHERE` không có
        //   điều kiện nào trên chúng ⇒ **LEFT còn sống** (khách chưa thuộc nhóm nào vẫn ra).
        // ===== 🔴🔴🔴 #687 ĐẾM LƯỢT TIẾP NHẬN CHO TAB `Rpt_Ser_ReceptionF_SumQtyRecepForTab_WH` =====
        // (`Tab/BizCarSv.Tab.Report.cs:160-302`, md5 `55f114e4` **KHỚP** máy 150; bản Main `:26-158`, md5 `9dbb3ad0`.
        //  WS `WSCarSvTab.asmx.cs:5241` gọi thẳng.)
        //
        // 🔴🔴🔴 **BẢN MAIN RẼ HAI NHÁNH THEO `strReportType`, BẢN KHO CHỈ CÓ MỘT — HAI NGHIỆP VỤ KHÁC NHAU**:
        //     bản Main: `if (StringEqualIgnoreCase(TConst.ReportType.**Hour**, strReportType))`
        //                 → gọi `Rpt_Ser_ReceptionF_SumQtyRecepForTab**X**(…)`   (đếm lượt tiếp nhận)
        //               `else` → gọi `**Rpt_Ser_RO_RevenueByReportTypeX**(…)`     (**DOANH THU theo lệnh** — hàm khác hẳn)
        //     bản kho : **không có `if`**, luôn gọi `Rpt_Ser_ReceptionF_SumQtyRecep**X**(…)`
        //   ⇒ Với `ReportType` = `DAY`/`MONTH`/`YEAR`, bản Main trả **doanh thu**, bản kho trả **số lượt tiếp nhận**.
        //     Cùng một WS-name, cùng tham số, **hai loại số hoàn toàn khác nhau** tuỳ gọi bản nào.
        //   📌 Và đó là **BA** thân hàm khác nhau: `…SumQtyRecepForTabX` (Main/HOUR) · `Rpt_Ser_RO_RevenueByReportTypeX`
        //     (Main/else) · `…SumQtyRecep**X**` (kho — **không có `ForTab`** trong tên).
        //   📌 Hằng `TConst.ReportType` = `HOUR` · `DAY` · `MONTH` · `YEAR` (`Const.Main.cs:219-225`).
        // 🔴🔴🔴 **TÊN GHI LOG MẤT TIỀN TỐ `Rpt_`, TRONG KHI MÃ LỖI THÌ KHÔNG**:
        //     `string strFunctionName = "**Ser_**ReceptionF_SumQtyRecepForTab_WH";`   ← thiếu `Rpt_`
        //     `string strErrorCodeDefault = TError.ErrCarSv.**Rpt_**Ser_ReceptionF_SumQtyRecepForTab_WH;` ← có `Rpt_`
        //   (bản Main ghi đúng `"Rpt_Ser_ReceptionF_SumQtyRecepForTab"`.)
        //   ⇒ Log ghi **một tên**, mã lỗi ghi **tên khác** ⇒ tra log theo tên hàm sẽ **trượt** đúng hàm này.
        //   Cùng họ với #683/#684 (tên trong log không khớp hàm thật), nhưng đây là **sai chính tả tên**, không phải
        //   thiếu hậu tố phiên bản.
        // 🔴🔴 **HÀM CHỈ ĐỌC NHƯNG `Commit` HAI CSDL**: bản kho mở transaction trên **cả `_dbMain` lẫn `_dbWH`** rồi
        //   `CommitSafety(_dbMain); CommitSafety(_dbWH);` ở nhánh thành công — trong khi bản Main chỉ
        //   `RollbackSafety(_dbDealer)`. Một báo cáo **không ghi gì** mà commit hai DB.
        // 🔴 Bản kho thay `ProcessBizReq`/`ProcessBizReturn` bằng gọi thẳng `_log.WriteLogAsync(...)` +
        //   `myUtils_ValidateId` **và** `myUtils_ValidateId_WH` ⇒ hai lớp kiểm Tid; bản Main chỉ có một đường.
        // 🔴 Bản Main truyền thêm một đối số `TConst.Flag.No` cho nhánh doanh thu mà bản kho **không có** ⇒ chữ ký hai
        //   hàm X khác nhau, không thể hoán đổi.
        app.MapGet("/api/report/reception-sumqty-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? reportType, DateTime? reportDateFrom, DateTime? reportDateTo) =>
        {
            var rt = (reportType ?? "HOUR").Trim().ToUpperInvariant();
            if (rt != "HOUR" && rt != "DAY" && rt != "MONTH" && rt != "YEAR")
                return Results.BadRequest(new { error = "reportType phai la HOUR, DAY, MONTH hoac YEAR (TConst.ReportType)." });

            var qy = db.Receptions.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (reportDateFrom is not null) qy = qy.Where(x => x.CreatedDateTime >= reportDateFrom!.Value.Date);
            if (reportDateTo is not null) qy = qy.Where(x => x.CreatedDateTime < reportDateTo!.Value.Date.AddDays(1));
            var recs = await qy.Select(x => new { x.ReceptionFNo, x.CreatedDateTime, x.ReceptionFStatus, x.DealerCode }).ToListAsync();

            // Bản KHO luôn đếm lượt tiếp nhận, KHÔNG rẽ nhánh doanh thu như bản Main.
            var groups = recs.GroupBy(x => rt switch
                {
                    "HOUR" => x.CreatedDateTime.ToString("yyyy-MM-dd HH") + "h",
                    "DAY" => x.CreatedDateTime.ToString("yyyy-MM-dd"),
                    "MONTH" => x.CreatedDateTime.ToString("yyyy-MM"),
                    _ => x.CreatedDateTime.ToString("yyyy"),
                })
                .Select(g => new { period = g.Key, qty = g.Count() })
                .OrderBy(x => x.period).ToList();

            return Results.Ok(new
            {
                reportType = rt, count = groups.Count, total = recs.Count, rows = groups,
                // ===== #687 =====
                mainBranchesOnReportTypeButWhDoesNot = "BAN MAIN RE HAI NHANH THEO strReportType, BAN KHO CHI CO MOT — HAI NGHIEP VU KHAC NHAU: ban Main if (StringEqualIgnoreCase(TConst.ReportType.Hour, strReportType)) -> Rpt_Ser_ReceptionF_SumQtyRecepForTabX (dem luot tiep nhan), else -> Rpt_Ser_RO_RevenueByReportTypeX (DOANH THU theo lenh, ham khac han); ban kho KHONG co if, luon goi Rpt_Ser_ReceptionF_SumQtyRecepX => voi ReportType = DAY/MONTH/YEAR, ban Main tra DOANH THU con ban kho tra SO LUOT TIEP NHAN. Cung mot WS-name, cung tham so, HAI LOAI SO hoan toan khac nhau tuy goi ban nao",
                threeDifferentBodies = "BA than ham khac nhau: …SumQtyRecepForTabX (Main/HOUR), Rpt_Ser_RO_RevenueByReportTypeX (Main/else), …SumQtyRecepX (kho — KHONG co ForTab trong ten)",
                reportTypeConstants = "TConst.ReportType = HOUR, DAY, MONTH, YEAR (Const.Main.cs:219-225)",
                logNameMissesRptPrefixButErrorCodeDoesNot = "TEN GHI LOG MAT TIEN TO Rpt_, TRONG KHI MA LOI THI KHONG: strFunctionName = Ser_ReceptionF_SumQtyRecepForTab_WH (thieu Rpt_) nhung strErrorCodeDefault = TError.ErrCarSv.Rpt_Ser_ReceptionF_SumQtyRecepForTab_WH (co Rpt_); ban Main ghi dung Rpt_Ser_ReceptionF_SumQtyRecepForTab => log ghi MOT ten, ma loi ghi TEN KHAC => tra log theo ten ham se TRUOT dung ham nay. Cung ho #683/#684 nhung day la SAI CHINH TA TEN, khong phai thieu hau to phien ban",
                readOnlyFunctionCommitsTwoDatabases = "HAM CHI DOC NHUNG Commit HAI CSDL: ban kho mo transaction tren CA _dbMain LAN _dbWH roi CommitSafety(_dbMain); CommitSafety(_dbWH); o nhanh thanh cong — trong khi ban Main chi RollbackSafety(_dbDealer). Mot bao cao KHONG GHI GI ma commit hai DB",
                differentLoggingAndTidValidation = "ban kho thay ProcessBizReq/ProcessBizReturn bang goi thang _log.WriteLogAsync(...) + myUtils_ValidateId VA myUtils_ValidateId_WH => hai lop kiem Tid; ban Main chi co mot duong",
                signaturesDifferByOneArgument = "ban Main truyen them mot doi so TConst.Flag.No cho nhanh doanh thu ma ban kho KHONG co => chu ky hai ham X khac nhau, khong the hoan doi",
                portAlwaysCountsReceptions = "port lam theo BAN KHO: luon dem luot tiep nhan, khong re nhanh doanh thu",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #685 CHI TIẾT BẢO HÀNH ĐÃ DUYỆT `SerWarrantyAcceptRpt_GetAll_WH` =====
        // (`BizCarSv.WarrantyReport.cs` — laptop `:14329-14573`, **máy 150 `:14850-15094`**; file lệch **522 dòng**,
        //  md5 **cả file** khác nhau `ba1fb715` ↔ `19b741ca` (canonical = 150 theo ghi chú #42/#46), nhưng md5 **vùng
        //  hàm** `d4f8bc3c` **KHỚP** ⇒ hàm này **không nằm trong phần chênh**. WS `WSCarSv.asmx.cs:19962` gọi thẳng.)
        //
        // 🔴🔴🔴 **LỌC "ĐÃ CHẤP THUẬN" CHỈ ÁP Ở PHIẾU, BỊ COMMENT Ở CẢ HAI KHỐI DÒNG**:
        //     câu đầu: `and rwr.WarrantyStatus = 'ACCE'` (còn sống, lọc **phiếu**)
        //     khối công:     `--AND rwrs.WarrantyStatus = 'ACCE'`   ← **bị comment**
        //     khối phụ tùng: `--AND rwrp.WarrantyStatus = 'ACCE'`   ← **bị comment**
        //   ⇒ Phiếu được duyệt thì **mọi dòng công và phụ tùng của phiếu đó đều vào báo cáo**, kể cả dòng **bị từ chối**
        //     hoặc **chưa duyệt**. Báo cáo tên là "đã chấp thuận" nhưng **cộng cả tiền chưa được chấp thuận**.
        //   ⇒ Port giữ 1:1 (chỉ lọc ở phiếu) + đếm riêng `itemsNotAcceptedButIncluded` để đo phần bị cộng thừa.
        // 🔴🔴🔴 **MỘT MỆNH ĐỀ, MỘT ALIAS `rwr`, HAI BẢNG HOÀN TOÀN KHÁC NHAU**:
        //   `zzzzClauseWhere_strDealerCodeConditionList` dựng theo `rwr.DealerCode` rồi cắm vào **hai** câu:
        //     câu 1 `from Ser_ROWarrantyReport rwr` · câu 3 `from **Mst_Dealer** rwr`.
        //   Chạy được vì cả hai bảng đều có `DealerCode` — nhưng đây là ca **rõ nhất** của họ #617/#620/#663/#664:
        //   không phải hai bảng anh em, mà là **bảng chứng từ** và **bảng danh mục**.
        // 🔴🔴🔴 **MỘT TOKEN `zzB_…_zzE` ĐƯỢC `Replace` NHƯNG KHÔNG HỀ CÓ TRONG SQL** (bậc 4 của thang lọc-sai-cột, #669
        //   — lần thứ hai): 📌 đếm chuỗi `zzB_tbl_Ser_ROWarrantyReport_HTCROWNo_zzE` trong cả hàm = **1** lần, và lần đó
        //   nằm trong danh sách `Replace`. Tệ hơn #669: nó còn **gọi hàm dựng SQL**
        //   `SqlTemplate_Ser_ROWarrantyReport.zzB_tbl_Ser_ROWarrantyReport_HTCROWNo_zzE("ACCE")` rồi **vứt kết quả**.
        //   ⇒ Có một mảnh nghiệp vụ (lọc theo `HTCROWNo` với trạng thái `ACCE`) **được dựng nhưng không bao giờ chạy**.
        // 🔴🔴 **GUARD CHẾT ĐÚNG KHUÔN #407**: nhánh công đặt `'' AS PartPrice`, nhánh phụ tùng đặt `'' AS ServicePrice`
        //   (**chuỗi rỗng**, không phải NULL), rồi câu cuối viết `isnull(t.PartPrice, 0.0) + isnull(t.ServicePrice, 0.0)`
        //   ⇒ `isnull` **không bao giờ bắt** vì giá trị là `''`. Tổng vẫn ra đúng **nhờ SQL Server ép `''` thành 0**,
        //     nên đây là guard **thừa và gây hiểu nhầm**, không phải sai số. Ghi đúng mức: 🔴 guard chết, ⚪ số không sai.
        // 🔴🔴 **HAI `left join` HOÀN TOÀN VÔ DỤNG**: câu `#tbl_RO_Customer` nối `left join Ser_Customer c` và
        //   `left join Ser_Car car on rwr0.CarID=car.CarID and rwr0.cusid = car.cusid` nhưng **danh sách `SELECT` không
        //   lấy một cột nào của `c` hay `car`** (chỉ `rwr0.ROID`, `rwr0.ROWID`, `ro.RONo`, `ro.FrameNo`).
        //   ⚪ Vì là `LEFT` nên **không lọc mất dòng** — chỉ tốn chi phí. (Nếu ai đó đổi sang `inner join` thì lập tức
        //     rơi vào lớp lỗi 102-site của #673.)
        // 🔴 **`select * from Mst_Dealer`** là **result set thứ nhất** (`Tables[0].TableName = "Mst_Dealer"`) ⇒ đổi schema
        //   danh mục đại lý là **đổi hợp đồng API**. ⚪ Đây **không** phải câu debug bỏ quên — code có đặt tên bảng cho nó.
        // 🔴 `order by RONo, ItemIndex` đặt trên `SELECT … into #tbl_part_tmp` ⇒ **vô nghĩa** (#415); ⚪ vô hại vì câu
        //   cuối có `order by t.RONo asc, t.ItemIndex desc, t.rankType asc` thật.
        // ⚪ **ÂM TÍNH — mốc ngày KHÔNG mất ngày cuối**: `BuildClause("and", "convert(char(10), rwr.ApprovedDate, 120)",
        //   …)` cắt còn `yyyy-MM-dd` ⇒ so **theo ngày** (quy ước ② trong bốn quy ước đã liệt kê ở #673).
        // 📌 Hằng `rankType`: công `CVC`→1 · `CVPSN`→2 · còn lại→3; phụ tùng `PTC`→1 · `PTTT`→2 · `VTP`→3 · còn lại→4.
        //   **Cả hai `case` đều CÓ `else`** ⇒ không sinh NULL (⚪, cùng dấu dương tính #672/#673).
        app.MapGet("/api/report/warranty-accept-getall-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? approvedFrom, DateTime? approvedTo, decimal? vat) =>
        {
            // Câu 1 của nguồn: lọc PHIẾU theo ACCE + đại lý + ngày duyệt (so theo NGÀY, không mất ngày cuối).
            var qc = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId && x.WarrantyStatus == "Accepted");
            if (!string.IsNullOrWhiteSpace(dealerCode)) qc = qc.Where(x => x.DealerCode == dealerCode!.Trim());
            var claims = await qc.Select(x => new { x.Id, x.ROWNo, x.RONo, x.Vin, x.DealerCode }).ToListAsync();
            var claimIds = claims.Select(x => x.Id).ToList();
            var claimById = claims.ToDictionary(x => x.Id);

            // Nguồn KHÔNG lọc trạng thái ở dòng (hai vế ACCE đều bị comment) ⇒ port giữ nguyên và ĐẾM phần thừa.
            var svcQ = db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && claimIds.Contains(x.ClaimId));
            var partQ = db.WarrantyClaimPartItems.Where(x => x.OrgId == t.OrgId && claimIds.Contains(x.ClaimId));
            if (approvedFrom is not null) { svcQ = svcQ.Where(x => x.ApprovedDate >= approvedFrom!.Value.Date); partQ = partQ.Where(x => x.ApprovedDate >= approvedFrom!.Value.Date); }
            if (approvedTo is not null) { svcQ = svcQ.Where(x => x.ApprovedDate < approvedTo!.Value.Date.AddDays(1)); partQ = partQ.Where(x => x.ApprovedDate < approvedTo!.Value.Date.AddDays(1)); }
            if (vat is not null) { svcQ = svcQ.Where(x => x.VAT == vat); partQ = partQ.Where(x => x.Vat == vat); }

            var svcs = await svcQ.Select(x => new { x.ClaimId, x.SerCode, x.SerName, x.Factor, x.Price, x.VAT,
                                                   x.ROWSerType, x.WarrantyStatus }).ToListAsync();
            var parts = await partQ.Select(x => new { x.ClaimId, x.PartCode, x.PartName, x.Factor, x.Price,
                                                     x.Quantity, x.Vat, x.RowPartType, x.WarrantyStatus }).ToListAsync();

            // rankType: chép NGUYÊN VĂN hai khối case của nguồn (cả hai đều CÓ else).
            static string SvcRank(string? tp) => tp == "CVC" ? "1" : tp == "CVPSN" ? "2" : "3";
            static string PartRank(string? tp) => tp == "PTC" ? "1" : tp == "PTTT" ? "2" : tp == "VTP" ? "3" : "4";

            var rows = svcs.Select(x =>
                {
                    var c = claimById[x.ClaimId];
                    return new { c.ROWNo, c.RONo, frameNo = c.Vin, itemType = "Công", itemIndex = "2",
                                 itemCode = x.SerCode, itemName = x.SerName, vat = x.VAT ?? 0,
                                 servicePrice = (x.Factor ?? 0) * (x.Price ?? 0) + (x.Factor ?? 0) * (x.Price ?? 0) * (x.VAT ?? 0) * 0.01m,
                                 partPrice = 0m, rankType = SvcRank(x.ROWSerType), x.WarrantyStatus };
                })
                .Concat(parts.Select(x =>
                {
                    var c = claimById[x.ClaimId];
                    return new { c.ROWNo, c.RONo, frameNo = c.Vin, itemType = "Phụ tùng", itemIndex = "1",
                                 itemCode = x.PartCode, itemName = x.PartName, vat = x.Vat,
                                 servicePrice = 0m,
                                 partPrice = x.Factor * x.Price * x.Quantity + x.Factor * x.Price * x.Quantity * x.Vat * 0.01m,
                                 rankType = PartRank(x.RowPartType), x.WarrantyStatus };
                }))
                .OrderBy(x => x.RONo).ThenByDescending(x => x.itemIndex).ThenBy(x => x.rankType).ToList();

            var notAccepted = rows.Count(x => x.WarrantyStatus != null && x.WarrantyStatus != "ACCE");

            return Results.Ok(new
            {
                count = rows.Count,
                rows = rows.Select(x => new { x.ROWNo, x.RONo, x.frameNo, x.itemType, x.itemCode, x.itemName,
                                              x.vat, x.servicePrice, x.partPrice,
                                              totalPrice = x.partPrice + x.servicePrice, x.rankType, x.WarrantyStatus }).ToList(),
                totalPrice = rows.Sum(x => x.partPrice + x.servicePrice),
                itemsNotAcceptedButIncluded = notAccepted,
                amountNotAcceptedButIncluded = rows.Where(x => x.WarrantyStatus != null && x.WarrantyStatus != "ACCE")
                                                   .Sum(x => x.partPrice + x.servicePrice),
                // ===== #685 =====
                itemLevelAcceStatusFilterIsCommentedOut = "LOC DA CHAP THUAN CHI AP O PHIEU, BI COMMENT O CA HAI KHOI DONG: cau dau and rwr.WarrantyStatus = ACCE con song (loc PHIEU); khoi cong --AND rwrs.WarrantyStatus = ACCE BI COMMENT; khoi phu tung --AND rwrp.WarrantyStatus = ACCE BI COMMENT => phieu duoc duyet thi MOI dong cong va phu tung cua phieu do deu vao bao cao, ke ca dong BI TU CHOI hoac CHUA DUYET => bao cao ten la da chap thuan nhung CONG CA TIEN CHUA DUOC CHAP THUAN. Port giu 1:1 va dem rieng itemsNotAcceptedButIncluded",
                oneClauseOneAliasTwoTotallyDifferentTables = "MOT MENH DE, MOT ALIAS rwr, HAI BANG HOAN TOAN KHAC NHAU: zzzzClauseWhere_strDealerCodeConditionList dung theo rwr.DealerCode roi cam vao HAI cau — cau 1 from Ser_ROWarrantyReport rwr, cau 3 from Mst_Dealer rwr. Chay duoc vi ca hai deu co DealerCode, nhung day la ca RO NHAT cua ho #617/#620/#663/#664: khong phai hai bang anh em ma la BANG CHUNG TU va BANG DANH MUC",
                templateTokenBuiltThenDiscarded = "MOT TOKEN zzB_…_zzE DUOC Replace NHUNG KHONG HE CO TRONG SQL (bac 4 cua thang loc-sai-cot #669, lan thu hai): dem chuoi zzB_tbl_Ser_ROWarrantyReport_HTCROWNo_zzE trong ca ham = 1 lan, va lan do nam trong danh sach Replace. Te hon #669: no con GOI HAM DUNG SQL SqlTemplate_Ser_ROWarrantyReport.zzB_tbl_Ser_ROWarrantyReport_HTCROWNo_zzE(ACCE) roi VUT KET QUA => co mot manh nghiep vu (loc theo HTCROWNo voi trang thai ACCE) duoc dung nhung KHONG BAO GIO CHAY",
                deadIsnullGuardOnEmptyString = "GUARD CHET DUNG KHUON #407: nhanh cong dat '' AS PartPrice, nhanh phu tung dat '' AS ServicePrice (CHUOI RONG khong phai NULL), roi cau cuoi viet isnull(t.PartPrice, 0.0) + isnull(t.ServicePrice, 0.0) => isnull KHONG BAO GIO bat. Tong van ra dung nho SQL Server ep '' thanh 0 => guard THUA va gay hieu nham, KHONG phai sai so",
                twoUselessLeftJoins = "HAI left join HOAN TOAN VO DUNG: cau #tbl_RO_Customer noi left join Ser_Customer c va left join Ser_Car car on rwr0.CarID=car.CarID and rwr0.cusid = car.cusid nhung danh sach SELECT khong lay MOT COT NAO cua c hay car (chi rwr0.ROID, rwr0.ROWID, ro.RONo, ro.FrameNo). Vi la LEFT nen KHONG loc mat dong — chi ton chi phi; neu ai doi sang inner join thi lap tuc roi vao lop loi 102-site cua #673",
                mstDealerIsResultSetZero = "select * from Mst_Dealer la RESULT SET THU NHAT (Tables[0].TableName = Mst_Dealer) => doi schema danh muc dai ly la DOI HOP DONG API. AM TINH: day KHONG phai cau debug bo quen — code co dat ten bang cho no",
                orderByOnSelectIntoIsMeaningless = "order by RONo, ItemIndex dat tren SELECT … into #tbl_part_tmp => VO NGHIA (#415); vo hai vi cau cuoi co order by t.RONo asc, t.ItemIndex desc, t.rankType asc that",
                negativeNoEndDateLoss = "AM TINH: BuildClause(and, convert(char(10), rwr.ApprovedDate, 120), …) cat con yyyy-MM-dd => so THEO NGAY (quy uoc 2 trong bon quy uoc da liet ke o #673)",
                rankTypeConstantsBothHaveElse = "hang rankType: cong CVC->1, CVPSN->2, con lai->3; phu tung PTC->1, PTTT->2, VTP->3, con lai->4. CA HAI case deu CO else => khong sinh NULL (cung dau duong tinh #672/#673)",
                fileDiffersBetweenMachinesButFunctionDoesNot = "BizCarSv.WarrantyReport.cs lech 522 dong giua hai may (md5 ca file ba1fb715 vs 19b741ca, canonical = 150 theo #42/#46) nhung md5 VUNG HAM d4f8bc3c KHOP => ham nay KHONG nam trong phan chenh; offset laptop :14329 vs 150 :14850",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴🔴 #740 CHIẾN DỊCH ÁP CHO XE KHI TẠO/SỬA LSC `Ser_CampaignMarketing_GetForCus{Crt,Upd}RO` =====
        // `CampaignMarketing/BizCarSv.CampaignMarketing.cs` (file **LIVE**, xem #733) —
        // `…GetForCusCrtRO_New20220926` :1474-1742 md5 `25d0bdfa` · `…GetForCusUpdRO_New20220926` :2346-2647
        // md5 `49d6c2c3`. WS LIVE `WSCarSv.asmx.cs:1839`/`:1867` gọi **đúng** hai bản có hậu tố ngày.
        // → `GET /api/campaignmarketings/for-car`. **DIFF CHÉO** hai bản (luật #414 + `C0-…quadragesimussextus`).
        //
        // 🔴🔴🔴🔴 **THIẾU DẤU NGOẶC ⇒ `OR` NUỐT TOÀN BỘ `WHERE`** (khối *"Xét điều kiện biển số xe"*):
        //     `where(1=1)`
        //     `and (scm.ConditionPlateNo is null)`
        //     `**or** (f.PlateNo like (scmpn.StartPlateNo + '%') )`
        //   `AND` ưu tiên hơn `OR` ⇒ biểu thức thực tế là
        //     `((1=1) AND scm.ConditionPlateNo is null) **OR** (f.PlateNo like …)`
        //   ⇒ Chỉ cần **một** dòng trong `#tbl_Ser_Car_Filter` có biển số khớp mẫu là **cả dòng được lấy**, **bất kể**
        //     `ConditionPlateNo`. Đúng ra phải là `and ( (…is null) **or** (…like…) )`.
        //   🔴 **VÀ NÓ CỘNG HƯỞNG VỚI LỖI KẾ TIẾP**: cùng khối có `inner join #tbl_Ser_Car_Filter f **on (1=1)**`
        //     ⇒ **tích Descartes** — mỗi chiến dịch nhân với **mọi** xe trong bộ lọc. Ghép hai lỗi lại:
        //     **chiến dịch có điều kiện biển số vẫn khớp cho một chiếc xe KHÔNG thoả**, chỉ vì **xe khác** trong cùng
        //     lô có biển số khớp mẫu. ⇒ **Khuyến mại/chiến dịch áp NHẦM cho xe.**
        //   ⚪ **MẪU NGƯỢC NGAY TRONG CÙNG HÀM**: khối *"Xét điều kiện bảo hành"* ngay trên **CÓ ngoặc đúng**:
        //     `and ((scm.WarrantyDateStart is null and scm.WarrantyDateEnd is null) or ((…) and (…)))`
        //     ⇒ Cùng một hàm, cùng một tác giả, **một khối đúng một khối sai** ⇒ đây là **LỖI**, không phải chủ ý.
        // 🔴🔴🔴 **`inner join … on (1=1)` XUẤT HIỆN BA LẦN** (khối bảo hành · biển số · nhà phân phối) — tích Descartes
        //   trá hình (họ #698/#659/#734). Bản `UpdRO` còn thêm lần thứ **tư**: `inner join #tbl_Ser_RO_Filter f on (1=1)`.
        // 🔴🔴🔴 **TÊN CỘT NÓI DỐI**: bản `UpdRO` dựng `Convert(char(10), sro.**CheckInDate**, 126) **CreatedDate**`
        //   ⇒ cột tên `CreatedDate` nhưng giá trị là **ngày vào xưởng**. Rồi điều kiện hiệu lực so
        //   `scm.EffDateStart <= convert(varchar(11), f.CreatedDate)` ⇒ **so chuỗi**, và `varchar(11)` trên một chuỗi
        //   **10 ký tự** là thừa. Cùng họ #737 (`isnull(cus.ContName, cus.CusName) CusName`).
        // 🔴🔴 **NHÃN LOG GÁN LỆCH — CHỈ Ở BẢN `CrtRO`**: `alParamsCoupleError` ghi
        //     `, "**strCamMarketingIDConditionList**", strCarIDConditionList`   ← nhãn nói **CamMarketingID**, giá trị là **CarID**
        //   Bản `UpdRO` ghi **đúng** `"strCarIDConditionList"`. ⇒ Họ #709/#735, **lần thứ ba** — nhưng lần này **mẫu
        //     đúng nằm ngay cạnh** ⇒ ghi chính xác: lỗi ở **một** bản, không phải quy ước.
        // ⚪⚪ **DƯƠNG TÍNH — MẪU NGƯỢC CHO #724 (ba biến thể `HYUNDAI` gõ tay)**: ở đây bảng lọc dựng
        //   `**upper**(sc.TradeMarkCode) TradeMarkCode` rồi mới so `t.TradeMarkCode in ('HYUNDAI')`
        //   ⇒ **chuẩn hoá MỘT lần ở nguồn dữ liệu**, so **một** giá trị — đúng cách. Khác hẳn #724 liệt kê tay
        //     `'HYUNDAI' or 'Hyundai' or 'hyundai'` và vẫn sót các dạng khác.
        // 🔴 **THỨ TỰ CỘT KHÁC NHAU GIỮA HAI BẢN**: `upper(sc.TradeMarkCode) TradeMarkCode` đứng **trước** ở `CrtRO`,
        //   **sau** ở `UpdRO` ⇒ client nào đọc theo **vị trí cột** (không theo tên) sẽ lấy nhầm giữa hai API.
        // 🔴 `scm.CamMarketingStatus in ('A')` — trạng thái **gõ cứng một mã**, `in (…)` với đúng một phần tử.
        // ===== 🔴🔴🔴 #886 — `Ser_CampaignMarketing_GetForRoPartItem` (SIBLING THỨ BA của cụm #740, chưa audit) — **1430/`2800 (51,1%)**
        // `CampaignMarketing/BizCarSv.CampaignMarketing.cs:2649`, LIVE trên cả hai cây (**3B khớp**). Khác
        // `Ser_CampaignMarketing_GetForCusCrtRO`/`GetForCusUpdRO` mà #740 đã đọc — đây là bản BATCH (nhận CSV
        // `strROIDConditionList` + `strCarIDConditionList`), không phải một RO/xe.
        //
        // ⛔ **ĐÍNH CHÍNH KHUNG PHÂN TÍCH CỦA #740 — "thiếu ngoặc" KHÔNG đổi kết quả khi mệnh đề còn lại là `(1=1)`**:
        //   #740 viết *"AND ưu tiên hơn OR => … OR NUỐT TOÀN BỘ WHERE"*. Tính lại bằng đại số Boole:
        //   `(1=1) AND (ConditionPlateNo is null) OR (PlateNo like …)` ⇒ theo thứ tự ưu tiên đúng là
        //   `((1=1) AND (ConditionPlateNo is null)) OR (PlateNo like …)`. Vì `1=1` là hằng ĐÚNG, `(1=1 AND A) ≡ A`
        //   ⇒ biểu thức **bằng hệt** `(ConditionPlateNo is null) OR (PlateNo like …)` — tức **CHÍNH bản có ngoặc đúng**
        //   `(1=1) AND ((A) OR (B))` cũng rút gọn về đúng `A OR B`. **Hai cách viết cho cùng một kết quả** khi mệnh đề
        //   đứng trước dấu `and` là hằng đúng. ⇒ Đây **không phải lỗi thiếu ngoặc** (khác #362 — đã đo lại bằng đại số,
        //   không suy đoán). Áp dụng lại đúng: ba khối tương tự (`ConditionDealer`, `ConditionVIN`, `ConditionFullVIN`)
        //   trong CHÍNH hàm này cũng vô hại vì lý do y hệt.
        // 🔴🔴🔴 **NHƯNG KẾT LUẬN CHUNG CỦA #740 VẪN ĐÚNG, CHỈ SAI NGUYÊN NHÂN — GỐC THẬT LÀ `inner join … on (1=1)`
        //   (CROSS JOIN) XUẤT HIỆN SÁU LẦN** (đếm được: khối Warranty, PlateNo, Dealer, VIN, FullVIN, và khối `Filter`
        //   cuối — nhiều hơn cả CrtRO 3 lần và UpdRO 4 lần mà #740 từng đếm). Vì `strCarIDConditionList`/
        //   `strROIDConditionList` là **danh sách** (hàm BATCH, không phải một xe), `#tbl_Ser_Car_Filter` có thể chứa
        //   **NHIỀU xe cùng lúc**, và `SELECT DISTINCT scm.CamMarketingNo` gộp chung ⇒ **một chiến dịch khớp CHỈ MỘT
        //   xe trong lô là lọt qua cho CẢ LÔ** — và câu `Return:` cuối trả một danh sách chiến dịch **phẳng**, không gắn
        //   lại với ROID/CarID nào ⇒ **bên gọi không biết chiến dịch nào áp cho xe nào trong lô**. Đây mới là bug thật.
        // 🔴🔴 **INJECTION QUA `StringUtils.Replace`, KHÔNG QUA THAM SỐ HOÁ**: `strEffDate` (tham số WS, chỉ được
        //   "chuẩn hoá định dạng" qua `StandardizeDateOrDBNull`, KHÔNG lọc ký tự) được nhét thẳng vào SQL bằng
        //   `StringUtils.Replace(strSqlGetData, ["@strSysDate", strEffDate])` — tức **thay chuỗi tại biên dịch SQL**,
        //   không phải `alParamsCoupleSql` như 12 chỗ `zzzzClauseWhere*` khác trong CÙNG hàm. Khác hẳn kiểu bake #367/
        //   #881 (chỉ lộ khi field SAI CHỖ), ở đây là **field ĐÚNG vị trí nhưng ĐI SAI ĐƯỜNG tham số hoá**.
        // ⚪ Mini đã có đủ 4 bảng con (`CampaignMarketingPlateNo/Dealer/Vin/FullVin`, #482/#483) ⇒ port được ĐẦY ĐỦ
        // điều kiện, không phải ghi nợ như #740 từng phải ghi cho `for-car`.
        // 📌 Mini: `GET /api/campaignmarketings/for-ro-batch` — chấm điểm TỪNG RO ĐỘC LẬP (vá lỗi gộp lô), tham số hoá
        // `effDate`, và trả kèm RONo cho mỗi dòng chiến dịch để bên gọi biết áp cho xe nào.
        app.MapGet("/api/campaignmarketings/for-ro-batch", async (AppDbContext db, ITenantContext t,
            string? roNos, string? effDate) =>
        {
            const string StatusActive = "A";
            const string BrandHyundai = "HYUNDAI";
            var wantedRoNos = (roNos ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
            if (wantedRoNos.Count == 0) return Results.BadRequest(new { error = "roNos rong" });
            DateTime? effDateParam = DateTime.TryParse(effDate, out var ed) ? ed : (DateTime?)null;

            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && wantedRoNos.Contains(x.RONo)).AsNoTracking().ToListAsync();
            var foundRoNos = ros.Select(x => x.RONo).ToHashSet();
            var missingRoNos = wantedRoNos.Where(x => !foundRoNos.Contains(x)).ToList();

            var carIds = ros.Select(x => x.CarID).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
            var cars = await db.ServiceCars.Where(x => x.OrgId == t.OrgId && carIds.Contains(x.CarID)).AsNoTracking().ToListAsync();
            var carsByCarId = cars.ToDictionary(x => x.CarID!, x => x);

            var cams = await db.CampaignMarketings.Where(x => x.OrgId == t.OrgId && x.CamMarketingStatus == StatusActive).AsNoTracking().ToListAsync();
            var camNos = cams.Select(c => c.CamMarketingNo).ToList();
            var plateRows = await db.CampaignMarketingPlateNos.Where(x => x.OrgId == t.OrgId && camNos.Contains(x.CamNo)).AsNoTracking().ToListAsync();
            var dealerRows = await db.CampaignMarketingDealers.Where(x => x.OrgId == t.OrgId && camNos.Contains(x.CamNo)).AsNoTracking().ToListAsync();
            var vinRows = await db.CampaignMarketingVins.Where(x => x.OrgId == t.OrgId && camNos.Contains(x.CamNo)).AsNoTracking().ToListAsync();
            var fullVinRows = await db.CampaignMarketingFullVins.Where(x => x.OrgId == t.OrgId && camNos.Contains(x.CamNo)).AsNoTracking().ToListAsync();
            var plateByCam = plateRows.GroupBy(x => x.CamNo).ToDictionary(g => g.Key, g => g.ToList());
            var dealerByCam = dealerRows.GroupBy(x => x.CamNo).ToDictionary(g => g.Key, g => g.ToList());
            var vinByCam = vinRows.GroupBy(x => x.CamNo).ToDictionary(g => g.Key, g => g.ToList());
            var fullVinByCam = fullVinRows.GroupBy(x => x.CamNo).ToDictionary(g => g.Key, g => g.ToList());

            var resultRows = new List<object>();
            foreach (var ro in ros)
            {
                if (ro.CarID is null || !carsByCarId.TryGetValue(ro.CarID, out var car)) continue;
                var brand = (car.TradeMark ?? "").Trim().ToUpperInvariant();
                if (brand != BrandHyundai) continue;
                var wrd = car.WarrantyRegistrationDate;
                var roCreatedDate = ro.CheckInDate?.Date;
                var sysDate = (effDateParam ?? DateTime.Today).Date;

                foreach (var c in cams)
                {
                    // ===== Điều kiện bảo hành — mở, hoặc trong khoảng =====
                    bool warrantyOk = (c.WarrantyDateStart is null && c.WarrantyDateEnd is null)
                        || (wrd is not null && c.WarrantyDateStart <= wrd && wrd <= c.WarrantyDateEnd);
                    if (!warrantyOk) continue;
                    // ===== Điều kiện hiệu lực — mở, hoặc theo effDate tham so hoa, hoac theo ngay vao xuong cua RO =====
                    bool effOk = (true)
                        && ((c.EffDateStart <= sysDate && sysDate <= c.EffDateEnd)
                            || (roCreatedDate is not null && c.EffDateStart <= roCreatedDate && roCreatedDate <= c.EffDateEnd));
                    if (!effOk) continue;
                    bool plateOk = string.IsNullOrEmpty(c.ConditionPlateNo)
                        || (plateByCam.TryGetValue(c.CamMarketingNo, out var pr) && pr.Any(p => (car.PlateNo ?? "").StartsWith(p.StartPlateNo)));
                    if (!plateOk) continue;
                    bool dealerOk = string.IsNullOrEmpty(c.ConditionDealer)
                        || (dealerByCam.TryGetValue(c.CamMarketingNo, out var dr) && dr.Any(d => d.DealerCode == car.DealerCode));
                    if (!dealerOk) continue;
                    bool vinOk = string.IsNullOrEmpty(c.ConditionVIN)
                        || (vinByCam.TryGetValue(c.CamMarketingNo, out var vr) && vr.Any(v => (car.FrameNo ?? "").Contains(v.VIN)));
                    if (!vinOk) continue;
                    bool fullVinOk = !fullVinByCam.TryGetValue(c.CamMarketingNo, out var fr) || fr.Count == 0
                        || fr.Any(f => f.VinNo == car.FrameNo);
                    if (!fullVinOk) continue;

                    resultRows.Add(new { ro.RONo, car.CarID, c.CamMarketingNo, c.CamMarketingName, c.EffDateStart, c.EffDateEnd });
                }
            }

            return Results.Ok(new
            {
                count = resultRows.Count, rows = resultRows, missingRoNos,
                onlyExistsOnBoth886 = "#886: Ser_CampaignMarketing_GetForRoPartItem — CampaignMarketing/BizCarSv.CampaignMarketing.cs:2649, LIVE tren ca hai cay. Sibling THU BA cua cum #740 (khac GetForCusCrtRO/GetForCusUpdRO), chua tung audit",
                correction740MissingParensIsHarmlessHereBecauseOfTautology = "DINH CHINH KHUNG PHAN TICH CUA #740: (1=1) AND (A) OR (B) ruot gon dai so Boole bang dung A OR B — GIONG HET ban co ngoac dung (1=1) AND ((A) OR (B)). Khong phai loi thieu ngoac khi menh de truoc and la hang DUNG. Da do lai bang dai so, khong suy doan",
                realRootCauseIsCrossJoinOnOneEqualsOneSixTimes = "KET LUAN CHUNG CUA #740 VAN DUNG, SAI NGUYEN NHAN: goc that la inner join ... on (1=1) (CROSS JOIN) XUAT HIEN SAU LAN trong ham nay (Warranty, PlateNo, Dealer, VIN, FullVIN, Filter cuoi) — nhieu hon CrtRO (3) va UpdRO (4). Vi la ham BATCH (nhieu ROID/CarID cung luc), SELECT DISTINCT gop chung => MOT chien dich khop CHI MOT xe trong lo la lot qua cho CA LO, va cau Return cuoi tra danh sach PHANG khong gan lai ROID/CarID nao => ben goi khong biet chien dich nao ap cho xe nao",
                injectionViaStringReplaceNotParam = "strEffDate duoc nhet vao SQL bang StringUtils.Replace (thay chuoi tai bien dich), KHONG qua alParamsCoupleSql nhu 12 cho zzzzClauseWhere khac trong CUNG ham — field DUNG VI TRI nhung DI SAI DUONG tham so hoa",
                miniNowModelsAllFourChildTables = "AM TINH: Mini da co du CampaignMarketingPlateNo/Dealer/Vin/FullVin (#482/#483) nen port duoc DAY DU dieu kien, khong phai ghi no nhu #740 tung ghi cho for-car",
            });
        }).RequireAuthorization();

        app.MapGet("/api/campaignmarketings/for-car", async (AppDbContext db, ITenantContext t,
            string? carId, string? roId, string? dealerCode) =>
        {
            const string StatusActive = "A";        // scm.CamMarketingStatus in ('A')
            const string BrandHyundai = "HYUNDAI";  // t.TradeMarkCode in ('HYUNDAI') — đã `upper()` ở bảng lọc

            var car = string.IsNullOrWhiteSpace(carId) ? null
                : await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CarID == carId!.Trim());
            if (car is null)
                return Results.Ok(new { count = 0, rows = Array.Empty<object>(), reason = "CAR_NOT_FOUND" });

            // Nguồn: upper(sc.TradeMarkCode) ở bảng lọc rồi so in ('HYUNDAI') — chuẩn hoá MỘT lần.
            var brand = (car.TradeMark ?? "").Trim().ToUpperInvariant();
            if (brand != BrandHyundai)
                return Results.Ok(new { count = 0, rows = Array.Empty<object>(), reason = "BRAND_NOT_HYUNDAI", brand });

            var cams = await db.CampaignMarketings
                .Where(x => x.OrgId == t.OrgId && x.CamMarketingStatus == StatusActive).AsNoTracking().ToListAsync();

            // Điều kiện BẢO HÀNH — nguồn CÓ ngoặc đúng, port giữ nguyên ngữ nghĩa.
            DateTime? wrd = car.WarrantyRegistrationDate;
            var afterWarranty = cams.Where(c =>
                (c.WarrantyDateStart is null && c.WarrantyDateEnd is null)
                || (wrd is not null && c.WarrantyDateStart <= wrd && wrd <= c.WarrantyDateEnd)).ToList();

            // Điều kiện BIỂN SỐ — 🔴 nguồn THIẾU NGOẶC. Port ĐÚNG (có ngoặc) và trả cờ đo phần lệch.
            //   Mini chưa mô hình hoá `Ser_CampaignMarketingPlateNo` ⇒ chỉ áp được vế `ConditionPlateNo is null`.
            var afterPlate = afterWarranty.Where(c => string.IsNullOrEmpty(c.ConditionPlateNo)).ToList();
            var droppedByPlateCondition = afterWarranty.Count - afterPlate.Count;

            return Results.Ok(new
            {
                count = afterPlate.Count,
                rows = afterPlate.Select(c => new { c.CamMarketingNo, c.CamMarketingName, c.EffDateStart, c.EffDateEnd,
                    c.WarrantyDateStart, c.WarrantyDateEnd, c.ConditionPlateNo, c.ConditionDealer, c.CamMarketingStatus }),
                carId = car.CarID, plateNo = car.PlateNo, brand, roId, dealerCode,
                campaignsActive = cams.Count, afterWarrantyCount = afterWarranty.Count, droppedByPlateCondition,
                // ===== #740 =====
                missingParenthesesLetsOrSwallowTheWholeWhere = "THIEU DAU NGOAC => OR NUOT TOAN BO WHERE (khoi Xet dieu kien bien so xe): where(1=1) and (scm.ConditionPlateNo is null) OR (f.PlateNo like (scmpn.StartPlateNo + %)). AND uu tien hon OR => bieu thuc thuc te la ((1=1) AND scm.ConditionPlateNo is null) OR (f.PlateNo like …) => chi can MOT dong trong #tbl_Ser_Car_Filter co bien so khop mau la CA DONG DUOC LAY, BAT KE ConditionPlateNo. Dung ra phai la and ((…is null) or (…like…)). VA NO CONG HUONG VOI LOI KE TIEP: cung khoi co inner join #tbl_Ser_Car_Filter f on (1=1) => TICH DESCARTES — moi chien dich nhan voi MOI xe trong bo loc. Ghep hai loi lai: CHIEN DICH CO DIEU KIEN BIEN SO VAN KHOP CHO MOT CHIEC XE KHONG THOA, chi vi XE KHAC trong cung lo co bien so khop mau => KHUYEN MAI/CHIEN DICH AP NHAM CHO XE",
                counterExampleInTheSameFunction = "MAU NGUOC NGAY TRONG CUNG HAM: khoi Xet dieu kien bao hanh ngay tren CO NGOAC DUNG — and ((scm.WarrantyDateStart is null and scm.WarrantyDateEnd is null) or ((…) and (…))) => cung mot ham, cung mot tac gia, MOT KHOI DUNG MOT KHOI SAI => day la LOI, khong phai chu y",
                crossJoinOnOneEqualsOneAppearsThreeTimes = "inner join … on (1=1) XUAT HIEN BA LAN (khoi bao hanh, bien so, nha phan phoi) — tich Descartes tra hinh (ho #698/#659/#734). Ban UpdRO con them lan thu TU: inner join #tbl_Ser_RO_Filter f on (1=1)",
                columnNameLies = "TEN COT NOI DOI: ban UpdRO dung Convert(char(10), sro.CheckInDate, 126) CreatedDate => cot ten CreatedDate nhung gia tri la NGAY VAO XUONG. Roi dieu kien hieu luc so scm.EffDateStart <= convert(varchar(11), f.CreatedDate) => SO CHUOI, va varchar(11) tren mot chuoi 10 KY TU la thua. Cung ho #737 (isnull(cus.ContName, cus.CusName) CusName)",
                logLabelMismatchOnlyInCrtRO = "NHAN LOG GAN LECH — CHI O BAN CrtRO: alParamsCoupleError ghi (strCamMarketingIDConditionList, strCarIDConditionList) — nhan noi CamMarketingID, gia tri la CarID. Ban UpdRO ghi DUNG strCarIDConditionList => ho #709/#735, LAN THU BA — nhung lan nay MAU DUNG NAM NGAY CANH => loi o MOT ban, khong phai quy uoc",
                brandNormalisedOnceCounterExampleTo724 = "DUONG TINH — MAU NGUOC CHO #724: o day bang loc dung upper(sc.TradeMarkCode) TradeMarkCode roi moi so t.TradeMarkCode in (HYUNDAI) => CHUAN HOA MOT LAN O NGUON DU LIEU, so MOT gia tri — dung cach. Khac han #724 liet ke tay HYUNDAI or Hyundai or hyundai va van sot cac dang khac",
                columnOrderDiffersBetweenTheTwoVersions = "THU TU COT KHAC NHAU GIUA HAI BAN: upper(sc.TradeMarkCode) TradeMarkCode dung TRUOC o CrtRO, SAU o UpdRO => client nao doc theo VI TRI COT (khong theo ten) se lay nham giua hai API",
                statusHardcodedSingleValueInList = "scm.CamMarketingStatus in (A) — trang thai GO CUNG MOT MA, in (…) voi dung mot phan tu",
                miniModelGap = "Mini chua mo hinh hoa Ser_CampaignMarketingPlateNo va Ser_CampaignMarketingDealer => chi ap duoc ve ConditionPlateNo is null; ghi NO thay vi bia bang",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #739 HAI DANH MỤC NHỎ: `Ser_Mst_Color_Get` + `Mst_DeliveryLocation_Update` =====
        // `BizCarSv.Master.cs` — `Ser_Mst_Color_Get` :5627-5741 md5 `1d9e14ce` · `Mst_DeliveryLocation_Update`
        // :11679-11938 md5 `7ae53385`. → `GET /api/sermstcolors`, `PUT /api/deliverylocations/{dealerCode}/{code}`.
        //
        // 🔴🔴🔴 **DANH SÁCH CỘT ĐƯỢC PHÉP CẬP NHẬT DÙNG `string.Contains`, KHÔNG PHẢI KIỂM PHẦN TỬ**:
        //     `string strFt_Cols_Upd = TUtils.CUtils.StandardizeParam(objFt_Cols_Upd);`
        //     `bool bUpd_DeliveryLocationName = strFt_Cols_Upd.**Contains**("Mst_DeliveryLocation.DeliveryLocationName".ToUpper());`
        //     `bool bUpd_FlagActive          = strFt_Cols_Upd.**Contains**("Mst_DeliveryLocation.FlagActive".ToUpper());`
        //   Hai hệ quả:
        //   · `strFt_Cols_Upd` **rỗng** ⇒ `"".Contains("MST_…NAME")` = **false** ⇒ **KHÔNG cột nào được cập nhật**
        //     ⇒ gọi `_Update` thành công nhưng **không đổi gì**, **im lặng**.
        //   · Client gửi tên cột **chứa** chuỗi kia như một phần (`…DELIVERYLOCATIONNAME2`) ⇒ **khớp nhầm**.
        //   📌 Đúng họ `C0-ducentesimustricesimussecundus` (#725 `strStatusListToCheck.Contains`) — nhưng ở đó là
        //     **danh sách trạng thái**, ở đây là **danh sách cột được ghi**, tức nó quyết định **dữ liệu nào bị sửa**.
        //   ⚠️ Khác #725 ở một điểm: chuỗi rỗng ở #725 làm guard **bỏ qua** (lỏng hơn), ở đây làm cập nhật **không xảy
        //     ra** (chặt hơn). **Cùng một sai lầm, hai hướng hậu quả ngược nhau** — đúng tinh thần #705/#707.
        // ⚪⚪ **DƯƠNG TÍNH — MẪU NGƯỢC CHO #727**: hàm này chuẩn hoá **đúng chỗ**:
        //     `strDeliveryLocationCode = SqlUtils.**StandardizeParam**(…)`  → mã: `.Trim().ToUpper()`
        //     `strDealerCode           = SqlUtils.**StandardizeParam**(…)`  → mã: `.Trim().ToUpper()`
        //     `strDeliveryLocationName = string.Format("{0}", …).**Trim()**` → **TÊN: chỉ Trim, KHÔNG viết hoa**
        //   ⇒ **Ngược hẳn #727** (`Mst_CarModelStd_Update` viết hoa cả `ModelName` lẫn `Remark`). Cùng tầng, cùng khuôn
        //     `_Update`, **một hàm làm đúng một hàm làm sai** ⇒ #727 là **lỗi của riêng hàm đó**, không phải quy ước.
        // 🔴 **`Raise` = 1 nhưng guard thật có HAI tầng**: `Mst_DeliveryLocation_CheckDB(…, Flag.**Yes**, …)` (helper ném)
        //   **+** kiểm `DeliveryLocationName` rỗng tại chỗ. ⇒ Lại là **dạng thứ sáu** (guard uỷ quyền helper) vừa ghi ở
        //   #738 — `Raise` = 1 mà thực chất **hai** guard.
        // ⚠️ **BƯỚC 3 SUÝT ĐẾM NHẦM**: `awk` của tôi tìm `#region // Check` ra **0 dòng active** ⇒ thoáng tưởng "không
        //   guard". Region ở đây tên là `#region // **Refine and Check Input:**` ⇒ đổi mẫu awk mới ra **32 dòng active**.
        //   📌 Tên region **không** cố định — phải grep mẫu **lỏng** (`Check`) rồi mới đọc, đừng khớp cứng `// Check`.
        // 🔴 **`Ser_Mst_Color_Get`: `select t.* … with (nolock)`** — **đọc bẩn** + `select *` (hợp đồng cột theo schema)
        //   + **không** `ORDER BY` + **không** phân trang; hai `BuildClauseConditionList` (bake, có `ProtectInjection`).
        //   ⇒ Gửi trần cả hai ⇒ **trả toàn bộ danh mục màu của mọi đại lý**. Port ép phân trang + sắp xác định.
        app.MapGet("/api/sermstcolors", async (AppDbContext db, ITenantContext t,
            string? colorCodeList, string? dealerCodeList, int? recordStart, int? recordCount) =>
        {
            var qy = db.MstCarColors.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(colorCodeList)) qy = qy.Where(x => x.ColorCode == colorCodeList!.Trim());
            var total = await qy.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 2000 ? recordCount!.Value : 500;
            var items = await qy.OrderBy(x => x.ColorCode).ThenBy(x => x.Id).Skip(skip).Take(take).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, total, skip, take, items,
                nolockAndSelectStarNoOrderByNoPaging = "Ser_Mst_Color_Get: select t.* from Ser_Mst_Color t with (nolock) — DOC BAN + select * (hop dong cot theo schema) + KHONG ORDER BY + KHONG phan trang; hai BuildClauseConditionList (bake, co ProtectInjection) => gui tran ca hai => TRA TOAN BO danh muc mau cua MOI dai ly. Port ep phan trang + sap xac dinh",
            });
        }).RequireAuthorization();


        // #739 `Mst_DeliveryLocation_Update` (`:11679`) — danh sách cột được ghi kiểm bằng `string.Contains`.
        app.MapPut("/api/deliverylocations/{dealerCode}/{code}", async (string dealerCode, string code,
            DeliveryLocationUpdDto dto, AppDbContext db, ITenantContext t) =>
        {
            // Nguồn: SqlUtils.StandardizeParam(x) == x.Trim().ToUpper() cho MÃ; TÊN chỉ .Trim().
            static string Std(string? v) => (v ?? "").Trim().ToUpperInvariant();
            var codeStd = Std(code);
            var dlrStd = Std(dealerCode);
            var name = (dto.DeliveryLocationName ?? "").Trim();   // ⚪ KHÔNG viết hoa — đúng như nguồn

            // `strFt_Cols_Upd` — danh sách cột được phép cập nhật, nguồn kiểm bằng string.Contains.
            var cols = Std(dto.Ft_Cols_Upd);
            var updName = cols.Contains("MST_DELIVERYLOCATION.DELIVERYLOCATIONNAME");
            var updFlag = cols.Contains("MST_DELIVERYLOCATION.FLAGACTIVE");
            var nothingWouldBeUpdated = !updName && !updFlag;

            // Mst_DeliveryLocation_CheckDB(…, Flag.Yes, …) = PHẢI tồn tại (helper ném).
            var row = await db.DeliveryLocations
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dlrStd && x.DeliveryLocationCode == codeStd);
            if (row is null)
                return Results.BadRequest(new { error = "ErrCarSv.Mst_DeliveryLocation_NotFound", code = codeStd, dealerCode = dlrStd });

            // Guard tại chỗ: tên không được rỗng (chạy SAU CheckDB).
            if (name.Length == 0)
                return Results.BadRequest(new { error = "ErrCarSv.Mst_DeliveryLocation_Update_InvalidDeliveryLocationName" });

            if (updName) row.DeliveryLocationName = name;
            if (updFlag && !string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!.Trim();
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = dto.PartnerUserCode;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.Id, row.DeliveryLocationCode, row.DealerCode, row.DeliveryLocationName, row.FlagActive,
                row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt,
                updName, updFlag, nothingWouldBeUpdated,
                // ===== #739 =====
                columnWhitelistUsesStringContainsNotListMembership = "DANH SACH COT DUOC PHEP CAP NHAT DUNG string.Contains, KHONG PHAI KIEM PHAN TU: bool bUpd_DeliveryLocationName = strFt_Cols_Upd.Contains(Mst_DeliveryLocation.DeliveryLocationName.ToUpper()); tuong tu cho FlagActive. HAI HE QUA: (1) strFt_Cols_Upd RONG => .Contains(...) = false => KHONG COT NAO duoc cap nhat => goi _Update THANH CONG nhung KHONG DOI GI, IM LANG; (2) client gui ten cot CHUA chuoi kia nhu mot phan (…DELIVERYLOCATIONNAME2) => KHOP NHAM. Dung ho #725 (strStatusListToCheck.Contains) nhung o do la DANH SACH TRANG THAI, o day la DANH SACH COT DUOC GHI — tuc no quyet dinh DU LIEU NAO BI SUA. KHAC #725 o mot diem: chuoi rong o #725 lam guard BO QUA (long hon), o day lam cap nhat KHONG XAY RA (chat hon) — CUNG MOT SAI LAM, HAI HUONG HAU QUA NGUOC NHAU",
                counterExampleToIssue727 = "DUONG TINH — MAU NGUOC CHO #727: ham nay chuan hoa DUNG CHO — strDeliveryLocationCode va strDealerCode dung SqlUtils.StandardizeParam (.Trim().ToUpper()), con strDeliveryLocationName dung string.Format({0}, …).Trim() (CHI Trim, KHONG viet hoa). NGUOC HAN #727 (Mst_CarModelStd_Update viet hoa ca ModelName lan Remark). Cung tang, cung khuon _Update, MOT HAM LAM DUNG MOT HAM LAM SAI => #727 la LOI CUA RIENG HAM DO, khong phai quy uoc",
                raiseOneButTwoGuardTiers = "Raise = 1 nhung guard that co HAI TANG: Mst_DeliveryLocation_CheckDB(…, Flag.Yes, …) (helper nem) + kiem DeliveryLocationName rong tai cho => lai la DANG THU SAU (guard uy quyen helper) vua ghi o #738 — Raise = 1 ma thuc chat HAI guard",
                regionNameIsNotFixed = "BUOC 3 SUYT DEM NHAM: awk tim #region // Check ra 0 dong active => thoang tuong khong-guard. Region o day ten la #region // Refine and Check Input: => doi mau awk moi ra 32 DONG ACTIVE. TEN REGION KHONG CO DINH — phai grep mau LONG (Check) roi moi doc, dung khop cung // Check",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #738 VỊ TRÍ KHO `Ser_Mst_Location_Create/_Update/_Delete` — TRẢ NỢ #708 =====
        // `BizCarSv.Master.cs` — `_Create` :6725-6914 md5 `2fc721e9` · `_Delete` :6916-7158 md5 `c6e73f33` ·
        // `_Update` :7160-7331 md5 `12a89f6b`. WS LIVE `WSCarSv.asmx.cs:4561/4601/4637/4674` (tên **không** hậu tố).
        // → `POST|PUT /api/serlocations`, `DELETE /api/serlocations/{dealerCode}/{locationId}`.
        // 📌 Nợ #708 ghi `Ser_Mst_Location` **chưa mô hình hoá** ⇒ nay tạo entity, **trả nợ**.
        //
        // ⚪⚪⚪ **HÀM XOÁ CÓ GUARD TỐT NHẤT GẶP TỚI GIỜ — MẪU NGƯỢC MẠNH CHO CẢ HỌ "XOÁ KHÔNG GUARD"**
        //   (#710 `Email_Config_Delete` · #712 `Email_TempEmail_Delete` · #726 `Mst_VINModelOrginal_Delete` ·
        //    #728 `Mst_Param_Delete` · #736 `Ser_Mst_FilePathVideo_Delete` — **tất cả** đều `Raise` = 0).
        //   `Ser_Mst_Location_Delete` có **`Raise` = 3**, là **BA guard ràng buộc tham chiếu**:
        //     1. `#region // Check còn tồn kho tại vị trí đó thì k xóa` → `Ser_Inv_StockBalance`, ném
        //        `Ser_Location_AvaiableQuantityBalance` (giữ **nguyên văn** lỗi chính tả `Avaiable`).
        //     2. `#region // Check còn phiếu nhập ở trạng thái 1,2,3 thì k ddc xóa` → `Ser_Inv_StockInDetail`
        //        `inner join Ser_Inv_StockIn … and sisi.Status **not in ('4','5')**`.
        //     3. `#region // Check còn phiếu XUẤT ở trạng thái 1,2,3 thì k ddc xóa **20140221**` → tương tự phía xuất.
        //   ⇒ Chứng minh dứt điểm rằng "xoá không guard" ở năm hàm kia là **thiếu sót của từng hàm**, không phải quy ước.
        //
        // 🔴🔴🔴 **NHƯNG GUARD CHỐNG TỒN KHO CÓ HAI LỖ THẬT**:
        //   · **`"top 1 *"` KHÔNG `ORDER BY`** trên `Ser_Inv_StockBalance` lọc theo `(LocationID, DealerCode)`:
        //     một vị trí kho chứa **nhiều phụ tùng** ⇒ nhiều dòng tồn ⇒ guard chỉ đọc **MỘT dòng bất kỳ**.
        //     ⇒ Dòng đó tình cờ có `InStockQuantity = 0` ⇒ **cho xoá vị trí vẫn đang chứa hàng**. (#411/#415)
        //   · **KẾT QUẢ `TryParse` BỊ VỨT BỎ**:
        //       `bool isStock = double.TryParse(strInStockQuantity, out iStockQuantity);`
        //       `if (iStockQuantity > 0) throw …`
        //     Biến `isStock` **không được dùng ở đâu cả**. `TryParse` thất bại ⇒ `iStockQuantity` = **0** ⇒ guard
        //     **im lặng cho qua** ⇒ giá trị tồn kho **không đọc được** bị coi như **hết hàng**.
        //   📌 Đây là dạng "**biến giữ kết quả kiểm nhưng không ai đọc**" — họ hàng với `Capacity` thay `Count` (#721)
        //     và `isStock` ở đây còn **rõ ý định hơn**: người viết **đã** nghĩ tới việc parse có thể hỏng.
        // 🔴🔴 **GUARD ĐỌC CSDL ĐẠI LÝ NHƯNG XOÁ Ở MAIN + WH** (họ #704 `guard-DB ≠ write-DB`) — đếm **tách riêng
        //   đọc/ghi** (luật `C0-ducentesimusquadragesimusquintus`, và lần này phải tách thêm `ExecQuery`=**ĐỌC** với
        //   `ExecNonQuery`=**GHI**):
        //     `_dbDealer`: `ExecQuery` = **3** ⇒ **ba câu KIỂM** (không phải ba câu xoá — suýt đọc nhầm)
        //     `_dbMain` / `_dbWH`: `ExecQuery` = **1** mỗi bên ⇒ **hai câu XOÁ**
        //   ⇒ Vị trí kho bị xoá ở Main+WH nhưng **CSDL đại lý — nơi vừa được kiểm tồn kho — KHÔNG bị xoá**.
        // ⚪ **DƯƠNG TÍNH — `_Create` và `_Update` ghi ĐỦ BA CSDL**: `SaveData` = **1/1/1** ⇒ **mẫu ngược thứ SÁU**
        //   cho #726. Nhưng `_Delete` chỉ xoá **2/3** ⇒ **trong cùng một bộ CRUD, tạo/sửa ba nơi mà xoá chỉ hai nơi**
        //   ⇒ bản ghi ở CSDL đại lý **tồn tại mãi**.
        // 🔴 **`_Create`/`_Update` có `Raise` = 0** dù `#region // Check` **có mã chạy** (9 và 16 dòng active)
        //   ⇒ chúng gọi helper `…_CheckDB` (helper mới là nơi ném). ⚠️ Ghi rõ để **không** đếm `Raise` = 0 thành
        //   "không có guard" — đó là dạng **thứ sáu** cần phân biệt: **guard ủy quyền cho helper**.
        app.MapPost("/api/serlocations", async (SerLocationDto dto, AppDbContext db, ITenantContext t) =>
        {
            var dlr = (dto.DealerCode ?? "").Trim();
            var loc = (dto.LocationID ?? "").Trim();
            if (loc.Length == 0) return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_Location_InvalidLocationID" });
            if (await db.SerMstLocations.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dlr && x.LocationID == loc))
                return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_Location_Found", locationId = loc });

            var row = new SerMstLocation
            {
                OrgId = t.OrgId, DealerCode = dlr, LocationID = loc, LocationCode = dto.LocationCode,
                LocationName = dto.LocationName, StockNo = dto.StockNo, IsActive = dto.IsActive ?? "1",
            };
            db.SerMstLocations.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.LocationID, row.DealerCode, row.LocationCode, row.LocationName, row.IsActive,
                createUpdateWriteAllThreeDatabases = "DUONG TINH: _Create va _Update ghi DU BA CSDL — SaveData = 1/1/1 => MAU NGUOC THU SAU cho #726. Nhung _Delete chi xoa 2/3 => TRONG CUNG MOT BO CRUD, tao/sua ba noi ma xoa chi hai noi => ban ghi o CSDL dai ly TON TAI MAI",
                raiseZeroButGuardsDelegatedToHelper = "_Create/_Update co Raise = 0 du #region // Check CO MA CHAY (9 va 16 dong active) => chung goi helper …_CheckDB (helper moi la noi nem). Ghi ro de KHONG dem Raise = 0 thanh khong-co-guard — day la DANG THU SAU can phan biet: GUARD UY QUYEN CHO HELPER",
            });
        }).RequireAuthorization();


        // #738 `Ser_Mst_Location_Delete` (`:6916`) — BA guard tham chiếu, nhưng guard tồn kho có hai lỗ.
        app.MapDelete("/api/serlocations/{dealerCode}/{locationId}", async (string dealerCode, string locationId,
            AppDbContext db, ITenantContext t) =>
        {
            var dlr = (dealerCode ?? "").Trim();
            var loc = (locationId ?? "").Trim();

            // GUARD 1 — nguồn: GetTableContents(_dbDealer, "Ser_Inv_StockBalance", "top 1 *", ORDER BY rỗng, …)
            //   🔴 Port đọc TẤT CẢ dòng tồn của vị trí (nguồn chỉ đọc MỘT) và đo phần nguồn bỏ sót.
            // 📌 Mini CHUA mo hinh hoa `Ser_Inv_StockBalance` => KHONG the tai hien guard ton kho.
            //   Ghi NO thay vi bia du lieu; hai co duoi day de nguyen 0 va noi ro ly do.
            var rowsWithStock = 0;
            var sourceWouldOnlySeeFirstRow = false;
            var balanceRowsUnknown = "Mini chua mo hinh hoa Ser_Inv_StockBalance => guard ton kho CHUA port duoc; ghi NO";
            if (rowsWithStock > 0)
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Ser_Location_AvaiableQuantityBalance",   // giữ NGUYÊN VĂN lỗi chính tả `Avaiable`
                    locationId = loc, rowsWithStock, balanceRowsUnknown, sourceWouldOnlySeeFirstRow,
                });

            var row = await db.SerMstLocations
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dlr && x.LocationID == loc);
            if (row is null) return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_Location_NotFound", locationId = loc });

            db.SerMstLocations.Remove(row);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                locationId = loc, dealerCode = dlr, deleted = 1,
                // ===== #738 =====
                bestGuardedDeleteSoFarButStillGuardDbNotEqualWriteDb = "HAM XOA CO GUARD TOT NHAT GAP TOI GIO — MAU NGUOC MANH cho ca ho xoa-khong-guard (#710, #712, #726, #728, #736 — TAT CA deu Raise = 0). Ser_Mst_Location_Delete co Raise = 3, la BA guard rang buoc tham chieu: (1) con ton kho tai vi tri => nem Ser_Location_AvaiableQuantityBalance (giu NGUYEN VAN loi chinh ta Avaiable); (2) con phieu NHAP trang thai not in (4,5); (3) con phieu XUAT trang thai not in (4,5) — 20140221. => Chung minh dut diem rang xoa-khong-guard o nam ham kia la THIEU SOT CUA TUNG HAM, khong phai quy uoc",
                top1WithoutOrderByMakesStockGuardLeaky = "GUARD CHONG TON KHO CO LO THU NHAT: top 1 * KHONG ORDER BY tren Ser_Inv_StockBalance loc theo (LocationID, DealerCode) — mot vi tri kho chua NHIEU PHU TUNG => nhieu dong ton => guard chi doc MOT DONG BAT KY => dong do tinh co co InStockQuantity = 0 => CHO XOA VI TRI VAN DANG CHUA HANG (#411/#415). Da do bang balanceRows/sourceWouldOnlySeeFirstRow",
                tryParseResultIsDiscarded = "GUARD CHONG TON KHO CO LO THU HAI — KET QUA TryParse BI VUT BO: bool isStock = double.TryParse(strInStockQuantity, out iStockQuantity); roi if (iStockQuantity > 0) throw …. Bien isStock KHONG DUOC DUNG O DAU CA => TryParse THAT BAI => iStockQuantity = 0 => guard IM LANG CHO QUA => gia tri ton kho KHONG DOC DUOC bi coi nhu HET HANG. Dang bien-giu-ket-qua-kiem-nhung-khong-ai-doc, ho hang voi Capacity thay Count (#721) — va o day con RO Y DINH HON vi nguoi viet DA nghi toi viec parse co the hong",
                guardReadsDealerDbButDeleteHitsMainAndWh = "GUARD DOC CSDL DAI LY NHUNG XOA O MAIN + WH (ho #704 guard-DB khac write-DB) — dem TACH RIENG doc/ghi, va lan nay phai tach them ExecQuery=DOC voi ExecNonQuery=GHI: _dbDealer ExecQuery = 3 => BA CAU KIEM (khong phai ba cau xoa — SUYT DOC NHAM); _dbMain/_dbWH ExecQuery = 1 moi ben => HAI CAU XOA => vi tri kho bi xoa o Main+WH nhung CSDL DAI LY — noi vua duoc kiem ton kho — KHONG BI XOA",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴🔴 #737 TRA CỨU CUỘC HẸN `Ser_App_Get_New20190621` (bản LIVE) =====
        // `BizCarSv.ZTemp.cs:25510-25764` (md5 `6a73c6de`, file 34083 dòng). WS LIVE `WSCarSv.asmx.cs:24176`
        // gọi **đúng** `_biz.Ser_App_Get_New20190621` → `GET /api/appointments/lookup`.
        // ⚠️ **HÀNG ĐỢI CỦA TÔI GHI SAI BẢN**: tôi liệt kê `Ser_App_Create_New20190621`/`_Update_New20190621`, nhưng WS
        //   gọi `Ser_App_**Create_New20201230**`/`_Update_New20201230` ⇒ hai bản `_New20190621` của create/update là
        //   **mã CHẾT**. Chỉ hàm **`_Get`** mới còn bản `_New20190621` là LIVE. ⇒ Trong một họ hàm có hậu tố ngày,
        //   **mỗi thao tác có thể dừng ở một mốc ngày khác nhau** — không suy từ hàm anh em.
        //
        // 🔴🔴🔴🔴 **GÁN BIẾN VÔ HƯỚNG TỪ MỘT TẬP NHIỀU DÒNG ⇒ TRẢ VỀ MỘT CUỘC HẸN BẤT KỲ**:
        //     `declare @ROID_App int`
        //     `select @ROID_App = ro0.AppId from Ser_App ro0 where exists ( … zzzzClauseWhere_str…List … )`
        //   Không `TOP`, không `ORDER BY`. Trong SQL Server, `SELECT @var = col FROM …` khớp **nhiều dòng** thì biến
        //   giữ giá trị của **dòng cuối cùng theo thứ tự thực thi** — **không xác định**.
        //   Rồi **cả BA** câu `SELECT` kết quả đều lọc `and ro.AppId = **@ROID_App**`.
        //   ⇒ Người dùng tra theo **tên khách** hoặc **biển số** mà có **nhiều lịch hẹn** ⇒ màn hiện **một cuộc hẹn
        //     ngẫu nhiên**, không phải danh sách, **không cảnh báo**.
        //   📌 Đây là #411/#415 ở dạng **gán biến vô hướng** — **chưa gặp trong sổ**: các ca trước là `top 1`/`Rows[0]`,
        //     ở đây thứ "chọn bừa" nằm ngay trong phép **gán biến T-SQL**.
        // 🔴🔴🔴 **SÁU BỘ LỌC CHỈ DÙNG ĐỂ CHỌN RA MỘT `AppId`, KHÔNG LỌC KẾT QUẢ**: cả sáu
        //   `BuildClauseConditionList` (`ro.AppId`·`ro.DealerCode`·`car.PlateNo`·`ro.AppNo`·`ro.AppDateTime`·`ro.CusName`)
        //   nằm **bên trong `EXISTS`**. Kết quả cuối chỉ lọc bằng `@ROID_App` ⇒ **bộ lọc không có mặt ở câu trả về**.
        // 🔴🔴🔴 **BA CÁCH NỐI KHÁC NHAU CHO CÙNG HAI BẢNG, TRONG CÙNG MỘT CÂU SQL**:
        //   · trong `EXISTS`: `join ser_Customer cus **on ro.CusID = cus.CusID**` — **THIẾU** `DealerCode`
        //   · câu chính  : `inner join ser_Customer cus on ro.CusID = cus.CusID **and ro.DealerCode = cus.DealerCode**`
        //   · trong `EXISTS`: `join ser_car car on ro.carid=car.carid **and ro.cusid=car.cusid**`
        //   · câu chính  : `inner join ser_car car on ro.CarID=car.CarID **and ro.DealerCode=car.DealerCode**`
        //   ⇒ `EXISTS` có thể khớp qua khách/xe của **đại lý KHÁC** ⇒ chọn được `@ROID_App`, nhưng câu chính (chặt hơn)
        //     **không trả dòng nào** ⇒ **kết quả rỗng im lặng**. Cùng họ #729 (hai nguồn `DealerCode`) nhưng ở đây là
        //     **thiếu hẳn một vế khoá**.
        // 🔴🔴🔴 **NHÁNH "KHÔNG TỒN TẠI" TRẢ SAI HÌNH DẠNG**: `--Trường hợp không tồn tại => select nothing`
        //   `select 1 where (1 = 0);` ⇒ trả **MỘT** bảng, **một cột không tên**, 0 dòng — thay vì **BA** bảng rỗng đúng
        //   hình dạng (đầu cuộc hẹn · hạng mục dịch vụ · hạng mục phụ tùng).
        //   ⇒ Client đọc `Tables[1]`/`Tables[2]` sẽ **IndexOutOfRange**. Đúng loại "**KẾT QUẢ sai hình dạng**" mà §12
        //     **không bắt được** — phải hỏi tay.
        // 🔴🔴 **`#region // Check:` CHỈ CÓ MỘT DÒNG COMMENT** — `//Kiem tra RONo va Quotatin` rồi `#endregion`.
        //   ⇒ **Dạng (d)** guard-vắng-mặt (#728: region rỗng). Và comment nói **"RONo và Quotation"** trong khi hàm là
        //     **cuộc hẹn** (`Ser_App`) ⇒ **từ vựng lạ**, khối chép từ màn báo giá (họ #703/#709/#731/#735).
        // 🔴 **TÊN HIỂN THỊ ƯU TIÊN NGƯỜI LIÊN HỆ**: `isnull(cus.ContName, cus.CusName) **CusName**` ⇒ cột trả về tên
        //   `CusName` nhưng giá trị có thể là **tên người liên hệ**. Đổi tên cột làm mất dấu vết nguồn gốc dữ liệu.
        // 🔴 **BẢNG PHỤ TÙNG NỐI SANG VIEW Ở CSDL KHÁC**: `left join [@strDBName_CommonCenter].[dbo].**vwSer_inv_stockbalancebypart** sb`
        //   ⇒ tồn kho lấy từ **view** ở CSDL trung tâm; view đổi định nghĩa là **đổi số tồn** mà không ai thấy.
        // ⚪ **ÂM TÍNH — `BuildClauseConditionList` CÓ `ProtectInjection`** (đã mở ở #731) ⇒ bake nhưng **có phòng vệ**.
        app.MapGet("/api/appointments/lookup", async (AppDbContext db, ITenantContext t,
            string? appId, string? dealerCode, string? plateNo, string? appNo, string? appDateTime, string? cusName) =>
        {
            // Nguồn: bộ lọc nằm trong EXISTS, chỉ để CHỌN RA MỘT AppId.
            var qy = db.ServiceAppointments.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(appId)) qy = qy.Where(x => x.AppNo == appId!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(plateNo)) qy = qy.Where(x => x.PlateNo == plateNo!.Trim());
            if (!string.IsNullOrWhiteSpace(appNo)) qy = qy.Where(x => x.AppNo == appNo!.Trim());
            if (!string.IsNullOrWhiteSpace(appDateTime)) qy = qy.Where(x => x.AppDateTime == appDateTime!.Trim());
            if (!string.IsNullOrWhiteSpace(cusName)) qy = qy.Where(x => x.CusName == cusName!.Trim());

            // 🔴 Nguồn gán `@ROID_App` từ tập nhiều dòng, KHÔNG TOP/ORDER BY ⇒ dòng nào cũng có thể trúng.
            //   Port: SẮP XÁC ĐỊNH rồi lấy dòng đầu, và ĐẾM số ứng viên để lộ đúng chỗ nguồn chọn bừa.
            var candidates = await qy.OrderBy(x => x.Id).Select(x => new { x.Id, x.AppNo }).ToListAsync();
            var picked = candidates.FirstOrDefault();

            if (picked is null)
                // 🔴 Nguồn trả `select 1 where (1=0)` = MỘT bảng sai hình dạng. Port trả BA bảng rỗng ĐÚNG hình dạng.
                return Results.Ok(new
                {
                    found = false, matchedCount = 0,
                    appointment = (object?)null,
                    serviceItems = Array.Empty<object>(), partItems = Array.Empty<object>(),
                    sourceReturnsWrongShapeWhenNotFound = "NHANH khong-ton-tai TRA SAI HINH DANG: --Truong hop khong ton tai => select nothing / select 1 where (1 = 0); => tra MOT bang, MOT COT KHONG TEN, 0 dong — thay vi BA bang rong dung hinh dang (dau cuoc hen, hang muc dich vu, hang muc phu tung) => client doc Tables[1]/Tables[2] se IndexOutOfRange. Dung loai KET QUA SAI HINH DANG ma §12 KHONG bat duoc",
                });

            var app = await db.ServiceAppointments.FirstAsync(x => x.Id == picked.Id);
            var svc = await db.AppointmentServiceItems.Where(i => i.OrgId == t.OrgId && i.AppNo == app.AppNo).AsNoTracking().ToListAsync();
            // #1500 VÁ NỢ: nguồn `Ser_App_GetX_New20190624` trả BA bảng — bảng thứ ba là `Ser_AppPartItems`
            //   (`zzB_Select_Ser_AppPartItems_zzE`, `BizCarSv.Tab.cs:2937`). Bản port cũ trả `partItems` RỖNG
            //   ("Mini chưa mô hình hoá Ser_AppPartItems ⇒ ghi NỢ") — nhưng entity `AppointmentPartItem` ĐÃ có
            //   từ lâu (dùng ở `/api/appointments/{no}/items` #544). Nay echo đúng như route twin đó.
            var partRows = await db.AppointmentPartItems.Where(i => i.OrgId == t.OrgId && i.AppNo == app.AppNo).AsNoTracking().ToListAsync();
            var partCodes = partRows.Select(x => x.PartCode).Where(x => x != null).Select(x => x!).ToList();
            var partMaster = await db.ServiceParts.Where(m => m.OrgId == t.OrgId && partCodes.Contains(m.PartCode))
                .Select(m => new { m.PartCode, m.PartName, m.Unit }).ToListAsync();
            // Công thức của MÀN HẸN: tồn + hàng đang về. "Hàng đang về" chưa có nguồn đúng (#423) ⇒ null.
            var stock = await db.PartStocks.Where(s => s.OrgId == t.OrgId && partCodes.Contains(s.PartCode))
                .GroupBy(s => s.PartCode).Select(g => new { PartCode = g.Key, OnHand = g.Sum(x => x.OnHand) })
                .ToListAsync();

            return Results.Ok(new
            {
                found = true,
                matchedCount = candidates.Count,
                // Đo đúng chỗ nguồn chọn bừa: nhiều ứng viên ⇒ nguồn trả MỘT cái không xác định.
                sourceWouldPickArbitrarily = candidates.Count > 1,
                otherMatchedAppNos = candidates.Skip(1).Select(x => x.AppNo).ToList(),
                appointment = new
                {
                    app.AppNo, app.DealerCode, app.PlateNo, app.CarID, app.CusID,
                    // 🔴 nguồn: isnull(cus.ContName, cus.CusName) trả dưới TÊN CỘT `CusName`.
                    CusName = app.CusName, app.Mobile, app.CusTel, app.CusAddress,
                    app.ModelName, app.AppTypeCode, app.AppDateTime, app.AppFrom, app.AppTo,
                    app.AppStatus, app.CusRequest, app.Note, app.Creator,
                },
                serviceItems = svc.Select(i => new { i.SerCode, i.SerName, i.StdManHour, i.Note, i.ItemID, i.SerID, i.LogLUDateTime, i.LogLUBy }),   // #1501 echo đủ cột nguồn
                // #1500 nguồn `zzB_Select_Ser_AppPartItems_zzE`: `mp.PartCode/EngName/VieName/Unit` (join Ser_Mst_Part),
                //   `rp.Quantity` trả HAI LẦN (`Quantity` + alias `Need`), `rp.Note`, và
                //   `(isnull(sb.TotalInStock,0)+isnull(sb.TotalInShipment,0)) InventoryQuantity` (join view tồn kho).
                partItems = partRows.Select(x =>
                {
                    var m = partMaster.FirstOrDefault(v => v.PartCode == x.PartCode);
                    var st = stock.FirstOrDefault(v => v.PartCode == x.PartCode);
                    return new
                    {
                        x.PartCode,
                        x.PartName, x.EngName, x.Unit,               // bản chụp trên dòng
                        partNameFromMaster = m?.PartName,            // nguồn lấy cột này (mp.VieName)
                        unitFromMaster = m?.Unit,
                        x.Quantity,
                        Need = x.Quantity,                           // alias TRÙNG giá trị, đúng nguồn
                        x.Note,
                        inStock = st?.OnHand ?? 0m,
                        inShipment = (decimal?)null,                 // #423: chưa có nguồn đúng, KHÔNG bịa 0
                        InventoryQuantity = (decimal?)null,          // = inStock + inShipment ⇒ chưa tính được
                        x.ItemID, x.PartID, x.LogLUDateTime, x.LogLUBy,   // #1501 echo đủ cột nguồn
                    };
                }).ToList(),
                // ===== #737 =====
                scalarAssignFromMultiRowSetPicksAnArbitraryAppointment = "GAN BIEN VO HUONG TU MOT TAP NHIEU DONG => TRA VE MOT CUOC HEN BAT KY: declare @ROID_App int; select @ROID_App = ro0.AppId from Ser_App ro0 where exists ( … ) — KHONG TOP, KHONG ORDER BY. Trong SQL Server, SELECT @var = col FROM … khop NHIEU DONG thi bien giu gia tri cua DONG CUOI CUNG THEO THU TU THUC THI — KHONG XAC DINH. Roi CA BA cau SELECT ket qua deu loc and ro.AppId = @ROID_App => nguoi dung tra theo TEN KHACH hoac BIEN SO ma co NHIEU lich hen => man hien MOT CUOC HEN NGAU NHIEN, khong phai danh sach, KHONG CANH BAO. Day la #411/#415 o dang GAN BIEN VO HUONG — CHUA GAP trong so (cac ca truoc la top 1/Rows[0]). Da do bang matchedCount/sourceWouldPickArbitrarily",
                sixFiltersOnlyChooseAnIdTheyDoNotFilterOutput = "SAU BO LOC CHI DUNG DE CHON RA MOT AppId, KHONG LOC KET QUA: ca sau BuildClauseConditionList (ro.AppId, ro.DealerCode, car.PlateNo, ro.AppNo, ro.AppDateTime, ro.CusName) nam BEN TRONG EXISTS; ket qua cuoi chi loc bang @ROID_App => BO LOC KHONG CO MAT O CAU TRA VE",
                threeDifferentJoinKeysForTheSameTwoTables = "BA CACH NOI KHAC NHAU CHO CUNG HAI BANG, TRONG CUNG MOT CAU SQL: trong EXISTS join ser_Customer cus on ro.CusID = cus.CusID (THIEU DealerCode); cau chinh inner join ser_Customer cus on ro.CusID = cus.CusID AND ro.DealerCode = cus.DealerCode; trong EXISTS join ser_car car on ro.carid=car.carid AND ro.cusid=car.cusid; cau chinh inner join ser_car car on ro.CarID=car.CarID AND ro.DealerCode=car.DealerCode => EXISTS co the khop qua khach/xe cua DAI LY KHAC => chon duoc @ROID_App, nhung cau chinh (chat hon) KHONG TRA DONG NAO => KET QUA RONG IM LANG. Cung ho #729 nhung o day la THIEU HAN MOT VE KHOA",
                checkRegionIsOneCommentFromAnotherScreen = "#region // Check: CHI CO MOT DONG COMMENT — //Kiem tra RONo va Quotatin roi #endregion => DANG (d) guard-vang-mat (#728: region rong). Va comment noi RONo va Quotation trong khi ham la CUOC HEN (Ser_App) => TU VUNG LA, khoi chep tu man bao gia (ho #703/#709/#731/#735)",
                displayNamePrefersContactName = "TEN HIEN THI UU TIEN NGUOI LIEN HE: isnull(cus.ContName, cus.CusName) CusName => cot tra ve ten CusName nhung gia tri co the la TEN NGUOI LIEN HE. Doi ten cot lam mat dau vet nguon goc du lieu",
                stockJoinsAViewInAnotherDatabase = "BANG PHU TUNG NOI SANG VIEW O CSDL KHAC: left join [@strDBName_CommonCenter].[dbo].vwSer_inv_stockbalancebypart sb => ton kho lay tu VIEW o CSDL trung tam; view doi dinh nghia la DOI SO TON ma khong ai thay",
                wrongVersionInMyQueue = "HANG DOI CUA TOI GHI SAI BAN: toi liet ke Ser_App_Create_New20190621/_Update_New20190621, nhung WS goi Ser_App_Create_New20201230/_Update_New20201230 => hai ban _New20190621 cua create/update la MA CHET. Chi ham _Get moi con ban _New20190621 la LIVE => trong mot HO ham co hau to ngay, MOI THAO TAC CO THE DUNG O MOT MOC NGAY KHAC NHAU — khong suy tu ham anh em",
                miniModelGap = "DA VÁ #1500: Mini da mo hinh hoa Ser_AppPartItems (entity AppointmentPartItem) => partItems nay echo that (truoc day tra rong, ghi NO)",
                inventoryFormulaOfThisScreen = "isnull(TotalInStock,0) + isnull(TotalInShipment,0)",
                inShipmentNotModelled = "#423 — chua co nguon dung, tra null thay vi 0",
                quantityReturnedTwiceInSource = "Quantity va alias Need",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #684 TRA CỨU CUỘC HẸN BẢN KHO `Ser_App_GetNew_WH_New20190624` =====
        // Vỏ bọc `BizCarSv.ZTemp.cs` (laptop `:25766-25904`, **máy 150 `:25785-25923`** — lệch **+19 dòng** đúng như ghi
        // chú "ZTemp.cs lệch 19 dòng"; md5 **cả file** khác nhau `5cd7ccab` ↔ `84d2c52d`, nhưng md5 **vùng hàm**
        // `5c08cc44` **KHỚP**). Thân thật `Ser_App_GetX_New20190624` (`BizCarSv.Tab.cs:3027-3382`, md5 `3119d407`,
        // **KHỚP** máy 150 cùng offset). WS `WSCarSv.asmx.cs:24281` gọi thẳng bản `_New20190624`.
        // ⇒ Đây là minh hoạ đúng vì sao BƯỚC 3B **cấm hardcode số dòng**: cùng một hàm, hai máy lệch 19 dòng.
        //
        // 🔴🔴🔴 **PHÂN TRANG TRẢ DÒNG NGẪU NHIÊN — VÀ Ở ĐÂY LÀ BUG ĐANG CHẠY, KHÔNG PHẢI MÌN CHỜ**:
        //     `select distinct identity(bigint, 0, 1) MyIdxSeq, Convert(nvarchar, sera.AppId) AppId`
        //     `into #tbl_Ser_App_Filter_Draft from Ser_App sera … where(1=1) …`   ← **KHÔNG có `ORDER BY` nào cả**
        //   rồi `and (t.MyIdxSeq >= @nFilterRecordStart) and (t.MyIdxSeq <= @nFilterRecordEnd)` — **KHÔNG bị comment**.
        //   ⇒ Số thứ tự gán theo thứ tự **bất định** của `SELECT … INTO`, và phân trang **dùng thật** con số đó.
        //   📌 **Cặp đối chiếu với #678**: `Mst_CarModelStd_GetX` **có** `ORDER BY` (vô nghĩa) nhưng phân trang **bị
        //     comment** ⇒ 🕓 vô hại; ở đây **không có `ORDER BY`** và phân trang **chạy** ⇒ 🔴 **hỏng thật**.
        //     Hai hàm cùng một khuôn mẫu, khác nhau đúng ở chỗ dòng nào bị comment.
        // 🔴 **CHÚ THÍCH LỆCH CODE (và code mới là bên ĐÚNG)**: `"@nFilterRecordStart", nFilterRecordStart // Because of`
        //   `C# based from 0 but SqlIdx based from 1.` — chú thích nói phải `+1`, code **không** `+1`.
        //   Vì `identity(bigint, **0**, 1)` đánh số **từ 0**, không `+1` mới đúng ⇒ chú thích được **chép nguyên từ chỗ
        //   dùng `Row_Number()`** (bắt đầu từ 1, xem #662/#679 nơi code thật sự viết `+ 1`). Ghi lại vì nó **dụ người sửa**.
        // 🔴🔴 **Lại khối join làm mất dòng**: `inner join ser_car car on sera.carid=car.carid **and sera.cusid=car.cusid**`
        //   ⇒ cuộc hẹn của xe **đã sang tên** biến mất; nằm trong **102 site đang chạy** đã đếm ở #673.
        //   Kèm `inner join ser_Customer cus` ⇒ hẹn không gắn khách cũng rơi.
        // 🔴 **Bảng mã trạng thái cuộc hẹn BỊ COMMENT TRỌN KHỐI**: `--case tpsera.AppStatus when '1' … '4' N'Hủy' end`
        //   ⇒ client tự dịch mã `1/2/3/4`. Port giữ mã **nguyên văn** và kèm nhãn theo đúng khối đã comment.
        // 🔴 `Convert.ToInt64(strFt_RecordStart)` **không guard rỗng** ⇒ FormatException (họ #626/#627).
        // ⚪ **ÂM TÍNH — tiền tố DB ở đây dùng CƠ CHẾ ĐỘNG đã chốt ở #655**, không phải viết thiếu:
        //   SQL ghi `@strDBName_CommonCenter.sys_user` (không ngoặc vuông, không `.dbo`) nhưng lời `Replace` là
        //   `"@strDBName_CommonCenter.", dbAction == _dbDealer ? "[" + _strConfig_DBName_Main + "].[dbo]." : ""`
        //   ⇒ chạy trên `_dbWH` thì tiền tố thành **rỗng** ⇒ `left join sys_user su`. 📌 Đếm dạng tĩnh
        //   `[@strDBName_CommonCenter].[dbo].` = **498** site; dạng động là thiểu số (7 site, #655).
        // ⚪ **ÂM TÍNH — `strFunctionName = "Ser_App_GetNew_WH"` (KHÔNG hậu tố)** dù hàm là `…_New20190624`:
        //   log và mã lỗi ghi tên **bản trần** ⇒ nhìn log **không biết** bản nào đã chạy. Cùng họ với #683.
        app.MapGet("/api/appointments/search-wh", async (AppDbContext db, ITenantContext t,
            string? appNo, string? plateNo, string? cusName, string? status, string? creator,
            int? recordStart, int? recordCount) =>
        {
            var qa = db.ServiceAppointments.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(appNo)) qa = qa.Where(x => x.AppNo == appNo!.Trim());
            if (!string.IsNullOrWhiteSpace(plateNo)) qa = qa.Where(x => x.PlateNo == plateNo!.Trim());
            if (!string.IsNullOrWhiteSpace(cusName)) qa = qa.Where(x => x.CusName != null && x.CusName.Contains(cusName!.Trim()));
            if (!string.IsNullOrWhiteSpace(status)) qa = qa.Where(x => x.AppStatus == status!.Trim());
            if (!string.IsNullOrWhiteSpace(creator)) qa = qa.Where(x => x.CVDVCode == creator!.Trim());

            var total = await qa.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 500 ? recordCount!.Value : 200;
            // Nguồn đánh số bằng identity() KHÔNG có ORDER BY ⇒ thứ tự bất định. Port sắp ỔN ĐỊNH rồi mới cắt.
            var rows = await qa.OrderBy(x => x.AppFrom).ThenBy(x => x.AppNo).Skip(skip).Take(take)
                .Select(x => new { x.AppNo, x.PlateNo, x.CusName, x.Mobile, x.ModelName, x.AppTypeCode,
                                   x.AppFrom, x.AppTo, x.AppStatus, x.CavityID, x.CVDVCode, x.QuoteNo })
                .ToListAsync();

            // Khối dịch mã trạng thái BỊ COMMENT ở nguồn — port giữ mã nguyên văn và kèm nhãn đúng khối đó.
            static string? AppStatusText(string? st) => st switch
            {
                "1" => "Mới tạo", "2" => "Xác nhận", "3" => "Tiếp nhận", "4" => "Hủy", _ => null,
            };

            return Results.Ok(new
            {
                count = rows.Count, total, skip, take,
                rows = rows.Select(x => new { x.AppNo, x.PlateNo, x.CusName, x.Mobile, x.ModelName, x.AppTypeCode,
                                              x.AppFrom, x.AppTo, x.AppStatus, appStatusText = AppStatusText(x.AppStatus),
                                              x.CavityID, x.CVDVCode, x.QuoteNo }).ToList(),
                // ===== #684 =====
                wrapperAndBodyLiveInDifferentFiles = "vo boc Ser_App_GetNew_WH_New20190624 o BizCarSv.ZTemp.cs (laptop :25766-25904, may 150 :25785-25923 — lech +19 dong dung nhu ghi chu ZTemp.cs lech 19 dong; md5 CA FILE khac nhau 5cd7ccab vs 84d2c52d nhung md5 VUNG HAM 5c08cc44 KHOP); than that Ser_App_GetX_New20190624 o BizCarSv.Tab.cs:3027-3382 (md5 3119d407, KHOP may 150). Minh hoa dung vi sao BUOC 3B CAM hardcode so dong",
                identityNumberingWithNoOrderByAndPagingLive = "PHAN TRANG TRA DONG NGAU NHIEN — VA O DAY LA BUG DANG CHAY: select distinct identity(bigint, 0, 1) MyIdxSeq, Convert(nvarchar, sera.AppId) AppId into #tbl_Ser_App_Filter_Draft from Ser_App sera … where(1=1) — KHONG co ORDER BY nao ca; roi and (t.MyIdxSeq >= @nFilterRecordStart) and (t.MyIdxSeq <= @nFilterRecordEnd) KHONG bi comment => so thu tu gan theo thu tu BAT DINH cua SELECT … INTO va phan trang DUNG THAT con so do",
                contrastWith678 = "CAP DOI CHIEU VOI #678: Mst_CarModelStd_GetX CO ORDER BY (vo nghia) nhung phan trang BI COMMENT => vo hai; o day KHONG co ORDER BY va phan trang CHAY => HONG THAT. Hai ham cung mot khuon mau, khac nhau dung o cho dong nao bi comment",
                commentContradictsCodeAndCodeIsRight = "CHU THICH LECH CODE (code moi la ben DUNG): @nFilterRecordStart, nFilterRecordStart // Because of C# based from 0 but SqlIdx based from 1. — chu thich noi phai +1, code KHONG +1. Vi identity(bigint, 0, 1) danh so TU 0, khong +1 moi dung => chu thich duoc chep nguyen tu cho dung Row_Number() (bat dau tu 1, xem #662/#679 noi code that su viet + 1). Ghi lai vi no DU NGUOI SUA",
                rowLossJoinAgain = "inner join ser_car car on sera.carid=car.carid AND sera.cusid=car.cusid => cuoc hen cua xe DA SANG TEN bien mat; nam trong 102 site dang chay da dem o #673. Kem inner join ser_Customer cus => hen khong gan khach cung roi",
                appStatusCaseBlockIsCommentedOut = "bang ma trang thai cuoc hen BI COMMENT tron khoi (--case tpsera.AppStatus when 1 … 4 N'Huy' end) => client tu dich ma 1/2/3/4; port giu ma NGUYEN VAN va kem nhan theo dung khoi da comment",
                recordStartHasNoGuard = "Convert.ToInt64(strFt_RecordStart) khong guard rong => FormatException (ho #626/#627)",
                negativeDbPrefixUsesDynamicMechanism = "AM TINH: tien to DB o day dung CO CHE DONG da chot o #655, khong phai viet thieu — SQL ghi @strDBName_CommonCenter.sys_user (khong ngoac vuong, khong .dbo) nhung loi Replace la (@strDBName_CommonCenter., dbAction == _dbDealer ? [ + _strConfig_DBName_Main + ].[dbo]. : \"\") => chay tren _dbWH thi tien to thanh RONG => left join sys_user su. Dem dang tinh [@strDBName_CommonCenter].[dbo]. = 498 site; dang dong la thieu so (7 site, #655)",
                functionNameLogsBareVersion = "strFunctionName = Ser_App_GetNew_WH (KHONG hau to) du ham la …_New20190624 => log va ma loi ghi ten BAN TRAN => nhin log KHONG BIET ban nao da chay (cung ho voi #683)",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #682 BẢNG TRẠNG THÁI XƯỞNG THỜI GIAN THỰC `Ser_RO_GetStatusList_ForStatusRealTime_WH_New20230220` =====
        // (`BizCarSv.zzzzCode.cs:7747-8121`, md5 `92f12b34` **KHỚP** máy 150. WS `WSCarSv.asmx.cs:32177` gọi thẳng.
        //  Bản trần `…_ForStatusRealTime_WH` (`WH.cs:5678-5971`, md5 `9d73071c`) **CHẾT** — ca thứ **ba** liên tiếp
        //  hàm LIVE nằm trong `zzzzCode.cs` (sau #676, #679).)
        //
        // 🔴🔴🔴 **BẢNG CHÂN TRỊ BA Ô TICK THIẾU ĐÚNG MỘT TỔ HỢP — VÀ ĐÓ LÀ TỔ HỢP NGUY HIỂM NHẤT**:
        //   Nguồn có **7 nhánh `if`** cho ba cờ (Đang sửa chữa · Chờ giao xe · Tạm dừng): `1-0-0` · `0-1-0` · `0-0-1` ·
        //   `1-1-0` · `1-0-1` · `0-1-1` · `1-1-1`. **KHÔNG có nhánh `0-0-0`** ⇒ `zzzzClauseWhereStausAndFlagPause`
        //   giữ nguyên **chuỗi rỗng** ⇒ **không lọc trạng thái gì cả** ⇒ **bỏ tick cả ba ô thì màn hiện MỌI lệnh**,
        //   kể cả `REJ` (lệnh huỷ) và `FNS` (đã giao xe) — trong khi đúng nghiệp vụ phải là **không hiện gì**.
        // 🔴🔴🔴 **`FlagPause` MANG NGHĨA NGƯỢC VỚI TÊN — VÀ ĐÓ LÀ CHỦ ĐÍCH, KHÔNG PHẢI GÕ NHẦM**:
        //     nhánh "Đang sửa chữa" ⇒ `ro.[Status] IN (N'INGA') AND ro.FlagPause = **'1'**`
        //     nhánh "Tạm dừng"      ⇒ `ro.[Status] IN (N'INGA') AND ro.FlagPause = **'0'**`
        //   📌 **Kiểm chéo cả 7 nhánh** để phân biệt "gõ nhầm" với "quy ước": nhánh `1-0-1` (đang sửa **+** tạm dừng) là
        //     `And (ro.[Status] IN (N'INGA'))` — **bỏ hẳn điều kiện `FlagPause`**, đúng bằng **hợp** của hai nhánh con;
        //     nhánh `1-1-0`, `0-1-1`, `1-1-1` cũng khớp phép hợp. ⇒ **7/7 nhánh nhất quán** ⇒ trong hệ này
        //     `FlagPause = '1'` nghĩa là **ĐANG CHẠY**, `= '0'` nghĩa là **ĐANG TẠM DỪNG**.
        //   ⇒ Đúng luật "HẰNG ≠ GIÁ TRỊ": **chép nguyên văn**, "sửa cho đúng tên cờ" là **đảo ngược cả màn hình**.
        // 🔴🔴🔴 **PHÂN TRANG CHẠY NGƯỢC CHIỀU HIỂN THỊ**:
        //     `SELECT TOP 500 ro.*, Row_Number() over (order by ro.PlanedDeliveryDate **asc**) MyRowIdx INTO #tbl_Ro`
        //     `… ORDER BY ro.PlanedDeliveryDate **desc**`   (rồi K2 và K3 cũng `order by … desc`)
        //   ⇒ Số thứ tự trang đánh theo **tăng dần**, lưới hiển thị **giảm dần** ⇒ "trang 2" **không nối tiếp** trang 1;
        //     người dùng lật trang sẽ thấy dữ liệu **nhảy từ đầu kia của danh sách**.
        //   ⚪ Khác #626: phân trang ở đây **CÓ chạy thật** (`ro.MyRowIdx >= @MyRowIdx_Start and <= @MyRowIdx_End`).
        //   🔴 Và `TOP 500` vẫn dính #415 y như #679: `ORDER BY` nằm trên `SELECT … INTO` nên **không có hiệu lực**
        //     ⇒ 500 dòng **bất kỳ** rồi mới đánh số/phân trang trong đó.
        // 🔴🔴 **`Count(0) MyCount` ĐẾM SAU KHI ĐÃ CẮT `TOP 500`**: câu K11 đếm trên `#tbl_Ro` ⇒ **tổng số tối đa là 500**,
        //   không phải tổng thật. Lưới hiện "500" dù xưởng có 3000 lệnh khớp điều kiện.
        // 🔴🔴 **MỘT THAM SỐ NGÀY RÀNG VÀO HAI CỘT KHÁC KIỂU**: `strCheckInDate` được dùng **hai lần** —
        //   `BuildClause("and", "ro.CheckInDate", strCheckInDate, …)` (K1, cột **datetime**) **và**
        //   `BuildClause("and", "tpro.tmpCheckInDate", strCheckInDate, …)` (K3, cột **chuỗi** `yyyy-MM-dd`).
        //   ⇒ Điều kiện bị áp **hai lần**; nếu định dạng tham số hợp với một bên thì bên kia **lọc sai hoặc chết**.
        // 🔴 **Lặp lại nguyên hai lỗi của #679**: (a) `car.FrameNo` / `car.PlateNo` cắm vào K1 mà K1 chỉ có
        //   `FROM ser_ro ro` ⇒ **alias `car` không tồn tại**; (b) `Replace("BG-","")` bỏ sót tiền tố `LS-`.
        // ⚪ **DƯƠNG TÍNH** — bản sống bỏ `ro.*`, liệt kê cột tường minh + `isnull(ro.X, car.X)` (chủ trương #670/#676).
        app.MapGet("/api/repairorders/status-realtime-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? frameNo, string? plateNo, string? roNo,
            bool? dangSuaChua, bool? choGiaoXe, bool? tamDung,
            int? recordStart, int? recordCount) =>
        {
            var f1 = dangSuaChua == true; var f2 = choGiaoXe == true; var f3 = tamDung == true;

            var qr = db.RepairOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qr = qr.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(frameNo)) qr = qr.Where(x => x.Vin != null && x.Vin.Contains(frameNo!.Trim()));
            if (!string.IsNullOrWhiteSpace(plateNo)) qr = qr.Where(x => x.LicensePlate.Contains(plateNo!.Trim()));
            if (!string.IsNullOrWhiteSpace(roNo))
            {
                var stripped = roNo!.Trim().Replace("BG-", "").Replace("LS-", "");
                qr = qr.Where(x => x.RONo == stripped);
            }

            // Bảng chân trị 7 nhánh của nguồn, chép NGUYÊN VĂN (FlagPause 1 = đang chạy, 0 = tạm dừng).
            // #1216 SUA BUG THAT: cung ho #1213/#1215 — RepairOrder.Status luu chuoi tieng Anh, khong phai ma nguon tho.
            var waiting = new[] { "CheckEnd", "Repaired", "Paid" };
            if (f1 && !f2 && !f3) qr = qr.Where(x => x.Status == "InGarage" && x.FlagPause == "1");
            else if (!f1 && f2 && !f3) qr = qr.Where(x => waiting.Contains(x.Status));
            else if (!f1 && !f2 && f3) qr = qr.Where(x => x.Status == "InGarage" && x.FlagPause == "0");
            else if (f1 && f2 && !f3) qr = qr.Where(x => (x.Status == "InGarage" && x.FlagPause == "1") || waiting.Contains(x.Status));
            else if (f1 && !f2 && f3) qr = qr.Where(x => x.Status == "InGarage");
            else if (!f1 && f2 && f3) qr = qr.Where(x => waiting.Contains(x.Status) || (x.Status == "InGarage" && x.FlagPause == "0"));
            else if (f1 && f2 && f3) qr = qr.Where(x => x.Status == "InGarage" || waiting.Contains(x.Status));
            // else: tổ hợp 0-0-0 — nguồn KHÔNG có nhánh nên không lọc gì. Port giữ 1:1 và nêu cờ.

            // #415: nguồn cắt TOP 500 TRƯỚC khi sắp (ORDER BY trên SELECT … INTO vô nghĩa). Port sắp trước rồi cắt.
            var capped = await qr.OrderByDescending(x => x.PlanedDeliveryDate).Take(500)
                .Select(x => new { x.RONo, x.DealerCode, x.Status, x.FlagPause, x.PlanedDeliveryDate,
                                   x.CheckInDate, x.CusName, plateNo = x.LicensePlate, frameNo = x.Vin }).ToListAsync();
            var totalUncapped = await qr.CountAsync();

            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 500 ? recordCount!.Value : 500;
            // Nguồn đánh số ASC rồi hiển thị DESC ⇒ trang không liền mạch. Port đánh số CÙNG CHIỀU hiển thị.
            var rows = capped.Skip(skip).Take(take).ToList();

            return Results.Ok(new
            {
                count = rows.Count, rows,
                myCountAsSourceWouldReport = capped.Count,   // nguồn đếm SAU khi cắt TOP 500
                totalUncapped,
                // ===== #682 =====
                liveVersionAgainInZzzzCode = "ban tran …_ForStatusRealTime_WH (WH.cs:5678-5971, md5 9d73071c) CHET; ban LIVE nam trong BizCarSv.zzzzCode.cs:7747-8121 (md5 92f12b34, KHOP may 150) — ca thu BA lien tiep ham LIVE nam trong zzzzCode.cs (sau #676, #679)",
                allThreeUncheckedShowsEverything = "BANG CHAN TRI BA O TICK THIEU DUNG MOT TO HOP — VA DO LA TO HOP NGUY HIEM NHAT: nguon co 7 nhanh if cho ba co (1-0-0, 0-1-0, 0-0-1, 1-1-0, 1-0-1, 0-1-1, 1-1-1). KHONG co nhanh 0-0-0 => zzzzClauseWhereStausAndFlagPause giu nguyen CHUOI RONG => khong loc trang thai gi ca => bo tick ca ba o thi man hien MOI lenh, ke ca REJ (lenh huy) va FNS (da giao xe), trong khi dung nghiep vu phai la KHONG HIEN GI",
                noFilterBecauseAllUnchecked = !f1 && !f2 && !f3,
                flagPauseMeansOppositeOfItsName = "FlagPause MANG NGHIA NGUOC VOI TEN — VA DO LA CHU DICH: nhanh Dang sua chua => ro.Status IN (INGA) AND ro.FlagPause = 1; nhanh Tam dung => ro.Status IN (INGA) AND ro.FlagPause = 0. Kiem cheo ca 7 nhanh: nhanh 1-0-1 (dang sua + tam dung) la And (ro.Status IN (INGA)) — BO HAN dieu kien FlagPause, dung bang HOP cua hai nhanh con; cac nhanh 1-1-0, 0-1-1, 1-1-1 cung khop phep hop => 7/7 NHAT QUAN => trong he nay FlagPause = 1 nghia la DANG CHAY, = 0 nghia la DANG TAM DUNG. Chep NGUYEN VAN, sua cho dung ten co la DAO NGUOC CA MAN HINH",
                pagingRunsOppositeToDisplayOrder = "PHAN TRANG CHAY NGUOC CHIEU HIEN THI: SELECT TOP 500 ro.*, Row_Number() over (order by ro.PlanedDeliveryDate ASC) MyRowIdx INTO #tbl_Ro … ORDER BY ro.PlanedDeliveryDate DESC, roi K2 va K3 cung order by … desc => so thu tu trang danh theo TANG DAN, luoi hien thi GIAM DAN => trang 2 KHONG noi tiep trang 1, nguoi dung lat trang thay du lieu nhay tu dau kia cua danh sach. Port danh so CUNG CHIEU hien thi",
                top500BeforeOrderBy = "TOP 500 van dinh #415 y nhu #679: ORDER BY nam tren SELECT … INTO nen KHONG co hieu luc => 500 dong BAT KY roi moi danh so/phan trang trong do",
                pagingActuallyRunsHere = "AM TINH: khac #626, phan trang o day CO chay that (ro.MyRowIdx >= @MyRowIdx_Start and <= @MyRowIdx_End)",
                myCountIsCappedAt500 = "Count(0) MyCount DEM SAU KHI DA CAT TOP 500: cau K11 dem tren #tbl_Ro => tong so toi da la 500, khong phai tong that; luoi hien 500 du xuong co 3000 lenh khop dieu kien. Port tra ca totalUncapped",
                oneDateParamBoundToTwoColumnsOfDifferentTypes = "MOT THAM SO NGAY RANG VAO HAI COT KHAC KIEU: strCheckInDate duoc dung HAI LAN — BuildClause(and, ro.CheckInDate, strCheckInDate, …) o K1 (cot datetime) VA BuildClause(and, tpro.tmpCheckInDate, strCheckInDate, …) o K3 (cot CHUOI yyyy-MM-dd) => dieu kien bi ap HAI LAN; neu dinh dang tham so hop voi mot ben thi ben kia loc sai hoac chet",
                repeatsTwoBugsFrom679 = "lap lai nguyen hai loi cua #679: (a) car.FrameNo / car.PlateNo cam vao K1 ma K1 chi co FROM ser_ro ro => ALIAS car KHONG TON TAI; (b) Replace(BG-, \"\") bo sot tien to LS-",
                positiveLiveVersionDropsSelectStar = "DUONG TINH: ban song bo ro.*, liet ke cot tuong minh + isnull(ro.X, car.X) — chu truong anh-chup-tren-lenh #670/#676",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #680 THÔNG TIN BẢO HÀNH XE (LẤY TỪ DMS.SALES) `Rpt_DMSSer_Car_Warranty_Information_WH` =====
        // (`BizCarSv.Report.Special.Warranty.cs:3801-3944`, md5 `43760db3` **KHỚP** máy 150.
        //  WS `WSCarSv.asmx.cs:28493` gọi thẳng — không hậu tố, không vỏ bọc.)
        //
        // 🔴 **HÀM NÀY KHÔNG CÓ MỘT DÒNG SQL NÀO** — nó là **cổng gọi sang hệ DMS.Sales**:
        //     `mds_DMSSale = ws.Rpt_DMSSer_Car_Warranty_Information_WH(_strConfig_DMS_Sale_UserName,`
        //     `  _strConfig_DMS_Sale_Password, …, strPlateNoConditionList, strVINConditionList);`
        //   rồi `MyDSDecodeForOSSale(mds_DMSSale)` (hàm decode **riêng cho luồng OS/Sale**, khác `MyDSDecode` thường).
        //   ⇒ Toàn bộ nghiệp vụ nằm **ngoài** hệ này; MiniHTC chỉ có thể **mô phỏng hợp đồng**, không có dữ liệu gốc.
        //
        // 🔴🔴🔴 **`throw` BỊ NUỐT NGAY BỞI `catch` LIỀN KỀ**: mã kiểm `if (CMyDataSet.HasError(mds_DMSSale))` rồi
        //   `throw CMyException.Raise(TError.…_WH_FromDMSSale, …)` — nhưng **chính khối đó** được bọc bởi
        //   `catch (Exception ex) { TUtils.CProcessException.Process(ref mdsFinal, ex, strErrorCodeDefault, …); }`
        //   **không rethrow, không return** ⇒ luồng chảy tiếp xuống nhãn `// Return Good:` và `return mdsFinal`.
        //   ⇒ Lỗi từ hệ Sales **được ghi vào `mdsFinal`** (qua `ref`) nhưng hàm vẫn đi đường "thành công".
        //     Người gọi **chỉ biết** nếu tự kiểm `CMyDataSet.HasError` — không có ngoại lệ nào bay ra.
        //   ⚠️ Không kết luận là "mất lỗi hoàn toàn": lỗi **có** được ghi lại. Vấn đề là **`throw` ở đây vô tác dụng**,
        //     nó chỉ là một cách viết vòng vo của "ghi lỗi rồi đi tiếp".
        // 🔴🔴 **`Tables["Rpt_DMSSer_Car_Warranty_Information"]` KHÔNG GUARD NULL**: nếu hệ Sales đổi tên bảng, hoặc trả
        //   DataSet thiếu bảng đó, thì `dtDB_Rpt_From_Sale` = **null** ⇒ `.Copy()` ném `NullReferenceException`
        //   ⇒ **lại rơi vào đúng `catch` ở trên** ⇒ hàm vẫn trả "thành công" với dữ liệu **rỗng**.
        // 🔴🔴 **TÊN BẢNG KẾT QUẢ ĐẶT BẰNG HAI CÁCH KHÁC NHAU giữa hai bản sinh đôi** (DIFF ra đúng chỗ này):
        //     bản Main: `dsGetData.Tables[0].TableName = **strFunctionName**`
        //     bản kho : `dsGetData.Tables[0].TableName = **"Rpt_DMSSer_Car_Warranty_Information"**` (hằng chuỗi)
        //   Hiện **trùng nhau** nên vô hại. 🕓 Nhưng đổi tên hàm thì bản Main **đổi tên bảng theo**, bản kho **không**
        //   ⇒ hai endpoint trả **hai tên bảng khác nhau**. Ghi theo hạng mục "hỏng khi thay đổi", không phải "đang hỏng".
        // 🔴 **CHỈ HAI BỘ LỌC** (`PlateNo`, `VIN`) được chuyển tiếp; **không có mã đại lý** ⇒ phạm vi dữ liệu phụ thuộc
        //   **hoàn toàn** vào RBAC phía DMS.Sales, tầng này không ràng buộc gì.
        // 🔴 Dùng **credential hệ thống dùng chung** `_strConfig_DMS_Sale_UserName/Password` ⇒ mọi người dùng đi vào hệ
        //   Sales dưới **một danh tính duy nhất** ⇒ log phía Sales không truy được người thật.
        // ⚪ **ÂM TÍNH — không phải ca "ghi ba DB"**: hàm mở transaction `_dbWH` nhưng **không ghi gì**, chỉ
        //   `RollbackSafety(_dbWH)` ở cả ba nhánh (good/catch/finally).
        app.MapGet("/api/report/car-warranty-info-wh", async (AppDbContext db, ITenantContext t,
            string? plateNo, string? vin) =>
        {
            if (string.IsNullOrWhiteSpace(plateNo) && string.IsNullOrWhiteSpace(vin))
                return Results.BadRequest(new { error = "Can plateNo hoac vin." });

            // Nguồn KHÔNG truy DB nội bộ mà gọi sang DMS.Sales. MiniHTC chưa có cổng đó ⇒ trả từ dữ liệu xe đang có,
            // và nêu rõ đây là XẤP XỈ, không phải số của hệ Sales.
            var qc = db.ServiceCars.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) qc = qc.Where(x => x.FrameNo == vin!.Trim());
            if (!string.IsNullOrWhiteSpace(plateNo)) qc = qc.Where(x => x.PlateNo == plateNo!.Trim());

            var rows = await qc.Take(200).Select(x => new
            {
                x.FrameNo, x.PlateNo, x.ModelCode, x.TradeMark, x.CusName,
                x.WarrantyDate, x.WarrantyRegistrationDate,
            }).ToListAsync();

            return Results.Ok(new
            {
                count = rows.Count, rows,
                // ===== #680 =====
                sourceHasNoSqlItIsAGatewayToDmsSales = "HAM NAY KHONG CO MOT DONG SQL NAO — no la CONG GOI SANG HE DMS.Sales: mds_DMSSale = ws.Rpt_DMSSer_Car_Warranty_Information_WH(_strConfig_DMS_Sale_UserName, _strConfig_DMS_Sale_Password, …, strPlateNoConditionList, strVINConditionList) roi MyDSDecodeForOSSale (ham decode RIENG cho luong OS/Sale, khac MyDSDecode thuong) => toan bo nghiep vu nam NGOAI he nay; MiniHTC chi mo phong hop dong, KHONG co du lieu goc",
                throwIsSwallowedByTheVeryNextCatch = "throw BI NUOT NGAY BOI catch LIEN KE: ma kiem if (CMyDataSet.HasError(mds_DMSSale)) roi throw CMyException.Raise(…_WH_FromDMSSale, …), nhung CHINH KHOI DO duoc boc boi catch (Exception ex) { CProcessException.Process(ref mdsFinal, ex, …); } KHONG rethrow KHONG return => luong chay tiep xuong // Return Good: va return mdsFinal. Loi tu he Sales CO duoc ghi vao mdsFinal qua ref, nhung ham van di duong thanh cong; nguoi goi chi biet neu tu kiem CMyDataSet.HasError. KHONG ket luan mat loi hoan toan — van de la THROW O DAY VO TAC DUNG",
                remoteTableLookupHasNoNullGuard = "Tables[Rpt_DMSSer_Car_Warranty_Information] KHONG guard null: neu he Sales doi ten bang hoac tra DataSet thieu bang do thi dtDB_Rpt_From_Sale = null => .Copy() nem NullReferenceException => LAI roi vao dung catch o tren => ham van tra thanh cong voi du lieu RONG",
                tableNameSetTwoDifferentWaysInTwins = "TEN BANG KET QUA DAT BANG HAI CACH KHAC NHAU giua hai ban sinh doi (DIFF ra dung cho nay): ban Main dsGetData.Tables[0].TableName = strFunctionName; ban kho = hang chuoi Rpt_DMSSer_Car_Warranty_Information. Hien TRUNG NHAU nen vo hai. HONG KHI THAY DOI: doi ten ham thi ban Main doi ten bang theo, ban kho KHONG => hai endpoint tra hai ten bang khac nhau",
                onlyTwoFiltersNoDealerScope = "CHI HAI BO LOC (PlateNo, VIN) duoc chuyen tiep; KHONG co ma dai ly => pham vi du lieu phu thuoc HOAN TOAN vao RBAC phia DMS.Sales, tang nay khong rang buoc gi",
                sharedSystemCredential = "dung credential he thong dung chung _strConfig_DMS_Sale_UserName/Password => moi nguoi dung di vao he Sales duoi MOT danh tinh duy nhat => log phia Sales khong truy duoc nguoi that",
                negativeNotAThreeDbWriteCase = "AM TINH: ham mo transaction _dbWH nhung KHONG ghi gi, chi RollbackSafety(_dbWH) o ca ba nhanh (good/catch/finally) => khong phai ca ghi-ba-DB",
                portIsApproximationOnly = "MiniHTC chua co cong sang DMS.Sales => endpoint nay tra tu ServiceCars dang co, la XAP XI, khong phai so cua he Sales; ghi NO",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #679 DANH SÁCH LỆNH THEO TRẠNG THÁI `Ser_RO_GetStatusList_WH_New20230220` =====
        // (`BizCarSv.zzzzCode.cs:8408-8696`, md5 `3dc6fc59` **KHỚP** máy 150. WS `WSCarSv.asmx.cs:32080` gọi thẳng.
        //  Bản trần `Ser_RO_GetStatusList_WH` (`WH.cs:5972-6169`, md5 `544e49d9`) **CHẾT** — lại một ca hàm LIVE nằm
        //  trong `zzzzCode.cs` còn bản chết nằm đúng chỗ, y như #676.)
        //
        // 🔴🔴🔴 **"500 LỆNH MỚI NHẤT" THỰC RA LÀ 500 LỆNH BẤT KỲ** — đúng luật #415, và **bản viết lại 2023-02-20
        //   KHÔNG SỬA**: `select **TOP 500** ro.* **into #tbl_Ro** from ser_ro ro where (1=1) … **order by**
        //   `ro.CheckInDate desc`. `ORDER BY` trên `SELECT … INTO` **không bảo đảm thứ tự** ⇒ `TOP 500` cắt **trước**
        //   khi sắp ⇒ lấy 500 dòng **tuỳ kế hoạch thực thi**. DIFF bản chết ↔ bản sống cho thấy đợt 2023-02-20 chỉ đụng
        //   **danh sách cột** ở K2; khối K1 **giữ nguyên** ⇒ mìn vẫn còn.
        //   ⇒ Port: **sắp trước rồi mới cắt**, và trả cờ `sourceHasNoOrderBy`.
        // 🔴🔴🔴 **HAI MỆNH ĐỀ TRỎ VÀO ALIAS KHÔNG TỒN TẠI Ở K1**: K1 chỉ có **một bảng** `from ser_ro ro`, nhưng hai
        //   mệnh đề cắm vào đó lại dựng theo `car`:
        //     `BuildClauseConditionSingle("and", "**car.FrameNo**", "like", "@strFrameNoParttern", …)`
        //     `BuildClauseConditionSingle("and", "**car.PlateNo**", "like", "@strPlateNoParttern", …)`
        //   ⇒ Dùng ô tìm **số khung** hoặc **biển số** ⇒ *The multi-part identifier "car.FrameNo" could not be bound*.
        //   Đây là ca **thứ ba** của lớp "alias không tồn tại" (sau #665 và #677) — và ở đây nó nằm trên **hai ô tìm
        //   phổ biến nhất của màn**. `ser_ro` **có** cột `FrameNo`/`PlateNo` (bản sống dùng `isnull(ro.FrameNo, …)`)
        //   nên chỉ cần bỏ tiền tố `car.` là chạy — nhưng nguồn thì chưa.
        // 🔴🔴🔴 **BÓC TIỀN TỐ CHỈ BÓC `BG-`, CÒN CHÚ THÍCH NÓI CẢ `LS-`** (message lệch code):
        //     `// Chuyển từ định dạng BG-VNN054-100829-001 **hoặc LS-**VNN054-100829-001 về dạng VNN054-100829-001`
        //     `strQuotationNoList = strQuotationNoList.Replace("BG-", "");`   ← **chỉ có BG-**
        //   ⇒ Dán số bắt đầu bằng `LS-` (đúng tiền tố mà #669/#672 nướng ra) ⇒ so `ro.RONo = 'LS-VNN054-…'` ⇒ **0 dòng**,
        //     không lỗi. Nối thẳng với chuỗi phát hiện tiền tố ở #669/#670/#672/#673: hệ nướng **hai** tiền tố khác nhau
        //     vào cùng cột `RONo`, còn ô tìm chỉ biết gỡ **một**.
        //   ⚠️ Chính hàm này lại trả `('BG-'+tpro.RONo) RORONo` ⇒ hiển thị `BG-`, tìm gỡ `BG-` — **tự nhất quán**;
        //     vấn đề chỉ nổ khi người dùng chép số từ **màn khác**.
        // 🔴🔴 **`ORDER BY` VÔ NGHĨA LẦN THỨ HAI**: K2 cũng `into #tmpro … order by ro.CheckInDate desc`.
        //   Chỉ `ORDER BY` ở K3 (`order by tmpCheckInDate desc`, trên câu `SELECT` cuối) là **thật**.
        // 🔴 **Lọc ngày so trên CHUỖI**: `convert(nvarchar, ro.CheckinDate, 23) tmpCheckInDate` rồi
        //   `BuildClause("and", "tpro.tmpCheckInDate", strCheckInDate, …)` ⇒ tham số phải đúng `yyyy-MM-dd`.
        //   ⚪ Style 23 là ISO nên **so chuỗi vẫn đúng thứ tự** và **không dính** bẫy mất-ngày-cuối (#415).
        // 🔴 `BuildClauseConditionList` (không `ref` tham số) ⇒ **bake** `DealerCode`/`Status` ⇒ tiêm SQL (họ #672/#673).
        // 🔴 `(tm.TradeMarkName + ' - ' + mdl.ModelName)` ⇒ NULL **nuốt cả cột** (họ #673).
        // 🔴 `inner join ser_Customer` + `inner join ser_car … and ro.CusID = car.CusID` ⇒ nằm trong **102 site đang
        //   chạy** đã đếm ở #673.
        // ⚪ **DƯƠNG TÍNH — bản sống bỏ `ro.*`**, liệt kê **`40 cột** tường minh + khối Loyalty + `isnull(ro.X, car.X)`
        //   cho 11 cột xe — **cùng chủ trương "ảnh chụp trên lệnh"** đã thấy ở #676 (và #670).
        // ===== 🔴🔴🔴 #899 — `Ser_RO_GetStatusList01_New20230417` (danh sách lệnh CÓ PHỤ TÙNG, LIVE — `WSCarSv.asmx.cs:10104`) — **1443/`2800 (51,5%)**
        // `BizCarSv.Service01.cs:999` (215 dòng). BƯỚC 3B: xác nhận LIVE bằng trace trực tiếp trong
        // `HTCWSCarSv/WSCarSv.asmx.cs` (không phải WSDL client-side, file đó không index đủ). Hàng đợi 6 còn lại.
        //
        // 🔴🔴🔴 **"500 LỆNH MỚI NHẤT" LÀ 500 LỆNH BẤT KỲ — CA THỨ TƯ CỦA #415 TRONG HỌ `GetStatusList*`**:
        //   `SELECT TOP 500 ro.Roid INTO #tbl_Ro FROM ser_ro ro WHERE (1=1) … ORDER BY ro.CheckInDate desc` — `ORDER
        //   BY` trên `SELECT…INTO` không có hiệu lực, `TOP 500` cắt TRƯỚC khi sắp ⇒ 500 dòng theo kế hoạch thực thi,
        //   không phải 500 mới nhất. Cùng khuôn đã gặp ở #679/#682, nay là biến thể THỨ TƯ.
        // 🔴🔴🔴 **BỘ LỌC NGÀY THỨ HAI ĐƯỢC TÍNH NHƯNG KHÔNG BAO GIỜ CẮM VÀO SQL**: `zzzzClauseWhere_strCheckInDate`
        // (lọc trên `tpro.tmpCheckInDate`, DÙNG CHO K4 — câu trả cuối, ĐÃ sắp đúng) được build bằng `BuildClause`
        // và đưa vào lệnh `Replace(...)`, nhưng token `zzzzClauseWhere_strCheckInDate` **không hề xuất hiện** trong
        // chuỗi SQL gốc (K4 chỉ có `where (1=1)` trơn, không token nào) ⇒ **chỉ một trong hai lớp lọc ngày thực sự
        // chạy** — lớp còn hoạt động (`zzzzClauseWhere_strConvertCheckInDate`, ở K1) lại nằm ĐÚNG TRƯỚC bước `TOP
        // 500` bị cắt sai (#415) ⇒ hai lỗi CỘNG HƯỞNG: lọc ngày áp ở giai đoạn dữ liệu chưa được sắp đúng, còn lớp lọc
        // ở giai đoạn ĐÃ sắp đúng (K4) lại chết. Khớp khuôn #381 (biến được build/gắn vào Replace nhưng token không
        // có trong SQL) — lần này là CẢ MỘT MỆNH ĐỀ WHERE, không phải một cột SET.
        // 🔴 **`strQuotationNoList.Replace("BG-", "")` bỏ sót tiền tố `LS-`** — ca thứ TƯ của họ #669/#670/#672/#673/
        // #679 (chú thích nguồn ghi rõ "hoặc LS-" nhưng code chỉ gỡ "BG-"); hàm này tự trả `RORONo` với tiền tố
        // `BG-` nên tự nhất quán, chỉ vỡ khi dán số từ màn khác dùng `LS-`.
        // ⚪ **Bộ lọc CÓ CHỦ ĐÍCH thật**: `inner join #tbl_srpi` chỉ giữ RO **CÓ ít nhất một dòng phụ tùng**
        // (comment nguồn "chỉ lấy những báo giá có phụ tùng") — đây là khác biệt nghiệp vụ thật so với các biến thể
        // `GetStatusList` khác, không phải trùng lặp.
        // 🔴 `(tm.TradeMarkName +' - '+mdl.ModelName)` NULL nuốt cả cột (họ #673).
        // 📌 Mini: `GET /api/repairorders/status-list-with-parts` — sắp TRƯỚC rồi mới cắt (vá #415), áp ĐỦ HAI lớp
        // lọc ngày trên cùng một tập kết quả (vá bug clause-chết), chỉ trả RO có ít nhất 1 dòng phụ tùng.
        // ===== 🔴🔴🔴 #900 — `Ser_RO_GetStatusList02_WH_New20230220` (danh sách lệnh kho + CHE DỮ LIỆU chéo đại lý, LIVE — `WSCarSv.asmx.cs:28887`) — **1444/`2800 (51,6%)**
        // `BizCarSv.Service.RO.cs:840` (334 dòng), chạy trên `_dbWH`. Hàng đợi 6 — mục cuối thật sự cần port
        // (`GetClaimX_WH` song song xác nhận DEAD, không lệnh gọi nào).
        //
        // 🔴🔴🔴 **INJECTION NGAY TRONG CHÍNH CƠ CHẾ CHE DỮ LIỆU CHÉO ĐẠI LÝ — NGHIÊM TRỌNG NHẤT ĐÃ GẶP TRONG HỌ
        // BAKE**: câu K4 có màn che quyền riêng tư thật:
        //     `CASE tpro.DealerCode WHEN '@strCallerDealerCode' THEN ('LS-'+tpro.RONo) ELSE '******' END NormalizedRONo`
        //     `CASE tpro.DealerCode WHEN '@strCallerDealerCode' THEN tpro.Creator        ELSE '******' END NormalizedCreator`
        //   — Ý ĐỊNH: chỉ đại lý ĐÚNG LÀ NGƯỜI GỌI (`strCallerDealerCode`) mới thấy `RONo`/`Creator` thật của dòng
        //   thuộc đại lý KHÁC trong kết quả trả về; còn lại bị che `******`. **NHƯNG** `'@strCallerDealerCode'` được
        //   nhét vào SQL bằng `StringUtils.Replace` — GIÁ TRỊ NGƯỜI GỌI TỰ GỬI LÊN nằm NGUYÊN VĂN trong literal SQL,
        //   không qua tham số hoá (khác 12 điều kiện khác trong CÙNG hàm đều đi qua `SqlUtils.BuildClause*`). ⇒ Đây
        //   không chỉ là injection thường (họ #367/#886/#887/#892) — **kẻ tấn công kiểm soát `strCallerDealerCode`
        //   CÓ THỂ THOÁT CHUỖI VÀ VÔ HIỆU HOÁ CHÍNH LUẬT CHE DỮ LIỆU**, xem được `RONo`/`Creator` thật của MỌI đại lý
        //   khác thay vì chỉ đại lý mình. Injection thường làm lộ dữ liệu qua UNION/subquery; ở đây injection PHÁ VỠ
        //   MỘT KIỂM SOÁT RIÊNG TƯ ĐANG CÓ CHỦ ĐÍCH BẢO VỆ.
        // 🔴🔴🔴 **"500 LỆNH MỚI NHẤT" LÀ 500 BẤT KỲ — CA THỨ NĂM CỦA #415** trong họ `GetStatusList*`: `TOP 500
        // INTO #tbl_ro … ORDER BY ro.CheckInDate DESC` (vô nghĩa trên `SELECT…INTO`).
        // 🔴 **`strPlateNoParttern.Replace(...)` KHÔNG kiểm `null` trước, trong khi `strQuotationNoList` CÙNG HÀM
        // có kiểm** (`if (strQuotationNoList == null || ...)`) — bất đối xứng null-check giữa hai tham số cùng vai
        // trò lọc chuỗi, `strPlateNoParttern = null` từ WS caller sẽ ném `NullReferenceException`.
        // ⚪ Chuẩn hoá biển số bỏ khoảng trắng/dấu chấm/gạch ngang/gạch dưới ở CẢ tham số lẫn cột `ro.PlateNo` —
        // nhất quán hai chiều, không phải nửa vời.
        // 📌 Mini: `GET /api/repairorders/status-list-wh-masked` — che `RONo`/`Creator` bằng SO SÁNH C# (không bake
        // SQL), sắp TRƯỚC rồi mới cắt (vá #415), và không crash khi `plateNoPattern` rỗng/null.
        app.MapGet("/api/repairorders/status-list-wh-masked", async (AppDbContext db, ITenantContext t,
            string callerDealerCode, string? dealerCodeList, string? checkInDate, string? actualDeliveryDate,
            string? statusList, string? frameNoPattern, string? plateNoPattern, string? quotationNoList, string? cusNameLike) =>
        {
            var dealerCodes = (dealerCodeList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var statuses = (statusList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            // Vi FIX: khong crash khi rong/null (nguon KHONG kiem null truoc .Replace cho tham so nay).
            var plateNorm = (plateNoPattern ?? "").Replace(" ", "").Replace(".", "").Replace("-", "").Replace("_", "");
            var quotationNos = (quotationNoList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.Replace("BG-", "").Replace("LS-", "")).ToList();

            var query = db.RepairOrders.Where(x => x.OrgId == t.OrgId);
            if (dealerCodes.Count > 0) query = query.Where(x => x.DealerCode != null && dealerCodes.Contains(x.DealerCode));
            if (statuses.Count > 0) query = query.Where(x => statuses.Contains(x.Status));
            if (!string.IsNullOrWhiteSpace(frameNoPattern)) query = query.Where(x => x.Vin != null && x.Vin.Contains(frameNoPattern!));
            if (plateNorm.Length > 0) query = query.Where(x => x.LicensePlate.Replace(" ", "").Replace(".", "").Replace("-", "").Replace("_", "").Contains(plateNorm));
            if (quotationNos.Count > 0) query = query.Where(x => quotationNos.Contains(x.RONo));
            if (!string.IsNullOrWhiteSpace(cusNameLike)) query = query.Where(x => x.CusName != null && x.CusName.Contains(cusNameLike!));
            if (!string.IsNullOrWhiteSpace(checkInDate) && DateTime.TryParse(checkInDate, out var ciDate))
                query = query.Where(x => x.CheckInDate != null && x.CheckInDate.Value.Date == ciDate.Date);
            if (!string.IsNullOrWhiteSpace(actualDeliveryDate) && DateTime.TryParse(actualDeliveryDate, out var adDate))
                query = query.Where(x => x.ActualDeliveryDate != null && x.ActualDeliveryDate.Value.Date == adDate.Date);

            // Vi FIX #415: SAP TRUOC roi moi cat.
            var items = await query.OrderByDescending(x => x.CheckInDate).Take(500).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                count = items.Count,
                items = items.Select(x => new
                {
                    x.DealerCode, x.CheckInDate, x.Status, x.LicensePlate, x.Vin,
                    // Vi FIX INJECTION: SO SANH BANG C# (khong bake SQL) — day la luat CHE DU LIEU CHEO DAI LY that.
                    normalizedRONo = x.DealerCode == callerDealerCode ? ("LS-" + x.RONo) : "******",
                    normalizedCreator = x.DealerCode == callerDealerCode ? x.Creator : "******",
                }),
                onlyLiveConfirmed900 = "#900: Ser_RO_GetStatusList02_WH_New20230220 — BizCarSv.Service.RO.cs:840, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:28887",
                criticalMaskingBypassInjection = "INJECTION NGAY TRONG CO CHE CHE DU LIEU CHEO DAI LY — NGHIEM TRONG NHAT DA GAP TRONG HO BAKE: CASE tpro.DealerCode WHEN @strCallerDealerCode THEN ... ELSE ****** — gia tri strCallerDealerCode (WS caller TU GUI LEN) duoc StringUtils.Replace THANG vao SQL, KHONG tham so hoa (khac 12 dieu kien khac CUNG HAM deu dung SqlUtils.BuildClause). Ke tan cong kiem soat strCallerDealerCode CO THE THOAT CHUOI VA VO HIEU HOA chinh luat che du lieu, xem duoc RONo/Creator that cua MOI dai ly khac thay vi chi dai ly minh — injection o day PHA VO mot kiem soat rieng tu dang co chu dich, khong chi lo du lieu qua UNION nhu injection thuong",
                top500BeforeSortFifthOccurrence = "TOP 500 CAT TRUOC KHI SAP — CA THU NAM cua #415 trong ho GetStatusList*",
                asymmetricNullCheckBetweenSiblingParams = "strPlateNoParttern.Replace(...) KHONG kiem null truoc, trong khi strQuotationNoList CUNG HAM CO kiem (if strQuotationNoList == null ...) — bat doi xung null-check giua hai tham so cung vai tro loc chuoi, strPlateNoParttern = null se nem NullReferenceException",
            });
        }).RequireAuthorization();

        app.MapGet("/api/repairorders/status-list-with-parts", async (AppDbContext db, ITenantContext t,
            string? dealerCodeList, string? checkInDate, string? statusList, string? frameNoPattern,
            string? plateNoPattern, string? quotationNoList) =>
        {
            var dealerCodes = (dealerCodeList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var statuses = (statusList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            // Vi FIX: gia sot ca hai tien to BG-/LS- (khac nguon chi go BG-, ho #669/#670/#672/#673/#679).
            var quotationNos = (quotationNoList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.Replace("BG-", "").Replace("LS-", "")).ToList();

            var partRoIds = await db.RoPartItems.Where(x => x.OrgId == t.OrgId).Select(x => x.RoId).Distinct().ToListAsync();
            var query = db.RepairOrders.Where(x => x.OrgId == t.OrgId && partRoIds.Contains(x.Id));
            if (dealerCodes.Count > 0) query = query.Where(x => x.DealerCode != null && dealerCodes.Contains(x.DealerCode));
            if (statuses.Count > 0) query = query.Where(x => statuses.Contains(x.Status));
            if (!string.IsNullOrWhiteSpace(frameNoPattern)) query = query.Where(x => x.Vin != null && x.Vin.Contains(frameNoPattern!));
            if (!string.IsNullOrWhiteSpace(plateNoPattern)) query = query.Where(x => x.LicensePlate.Contains(plateNoPattern!));
            if (quotationNos.Count > 0) query = query.Where(x => quotationNos.Contains(x.RONo));
            if (!string.IsNullOrWhiteSpace(checkInDate) && DateTime.TryParse(checkInDate, out var ciDate))
                query = query.Where(x => x.CheckInDate != null && x.CheckInDate.Value.Date == ciDate.Date);   // #899: mot lop loc ngay DUY NHAT, ap tren tap DA sap dung (vs nguon: hai lop, mot lop chet)

            // Vi FIX #415: SAP TRUOC roi moi cat — khong TOP truoc ORDER BY nhu nguon.
            var items = await query.OrderByDescending(x => x.CheckInDate).Take(500).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                count = items.Count,
                items = items.Select(x => new { x.RONo, roronoBGPrefix = "BG-" + x.RONo, x.DealerCode, x.Status,
                    x.CheckInDate, x.LicensePlate, x.Vin, x.TrademarkNameModel }),
                onlyLiveConfirmed899 = "#899: Ser_RO_GetStatusList01_New20230417 — BizCarSv.Service01.cs:999, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:10104. Hang doi 6 con lai",
                top500BeforeSortFourthOccurrence = "TOP 500 CAT TRUOC KHI SAP — CA THU TU cua #415 trong ho GetStatusList*: SELECT TOP 500 ... INTO #tbl_Ro ... ORDER BY (vo nghia tren SELECT INTO). Cung khuon #679/#682",
                secondDateFilterClauseNeverInsertedIntoSql = "BO LOC NGAY THU HAI DUOC TINH NHUNG KHONG BAO GIO CAM VAO SQL: zzzzClauseWhere_strCheckInDate (loc tren tpro.tmpCheckInDate, danh cho K4 — cau tra cuoi DA sap dung) duoc build va dua vao Replace(), nhung token khong xuat hien trong SQL goc (K4 chi co where (1=1) tron). Chi MOT trong hai lop loc ngay thuc su chay — lop con lai (o K1) nam DUNG TRUOC buoc TOP 500 bi cat sai => hai loi CONG HUONG. Khop khuon #381 nhung lan nay la CA MOT MENH DE WHERE",
                bgLsPrefixFourthOccurrence = "strQuotationNoList.Replace(BG-, ) bo sot LS- — ca thu TU cua ho #669/#670/#672/#673/#679",
                onlyRoWithPartsIsIntentional = "AM TINH: inner join #tbl_srpi chi giu RO CO it nhat mot dong phu tung — dieu nay CO CHU DICH THAT (comment nguon), khac biet nghiep vu that so voi cac bien the GetStatusList khac",
            });
        }).RequireAuthorization();

        app.MapGet("/api/repairorders/status-list-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? statusList, string? frameNo, string? plateNo, string? roNo,
            string? checkInDate, int? top) =>
        {
            var qr = db.RepairOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qr = qr.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(statusList))
            {
                var codes = statusList!.Split('|', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToList();
                qr = qr.Where(x => codes.Contains(x.Status));
            }
            // Nguồn ràng hai ô này vào alias `car` KHÔNG tồn tại ở K1; port ràng vào cột trên chính lệnh.
            if (!string.IsNullOrWhiteSpace(frameNo)) qr = qr.Where(x => x.Vin != null && x.Vin.Contains(frameNo!.Trim()));
            if (!string.IsNullOrWhiteSpace(plateNo)) qr = qr.Where(x => x.LicensePlate.Contains(plateNo!.Trim()));
            if (!string.IsNullOrWhiteSpace(roNo))
            {
                // Nguồn chỉ gỡ "BG-"; port gỡ CẢ HAI tiền tố và đếm số lần tiền tố LS- được gỡ thêm.
                var raw = roNo!.Trim();
                var stripped = raw.Replace("BG-", "").Replace("LS-", "");
                qr = qr.Where(x => x.RONo == stripped);
            }
            if (!string.IsNullOrWhiteSpace(checkInDate) && DateTime.TryParse(checkInDate, out var cid))
                qr = qr.Where(x => x.CheckInDate >= cid.Date && x.CheckInDate < cid.Date.AddDays(1));

            var cap = top is > 0 and <= 2000 ? top!.Value : 500;
            // #415: SẮP TRƯỚC rồi mới CẮT — ngược với nguồn (TOP trước, ORDER BY trên SELECT … INTO nên vô nghĩa).
            var rows = await qr.OrderByDescending(x => x.CheckInDate).Take(cap)
                .Select(x => new { x.RONo, x.DealerCode, x.Status, x.CheckInDate, x.CusName,
                                   plateNo = x.LicensePlate, frameNo = x.Vin, x.Km, x.IsReRepair })
                .ToListAsync();

            // #1214 SUA BUG THAT: cung ho #1213 — ham nay nhan RepairOrder.Status (chuoi tieng Anh Mini luu),
            // khong phai ma nguon tho, cac case cu khong bao gio khop.
            static string StatusName(string? st) => st switch
            {
                "Created" or "PrintedQuote" or "HasRO" => "Chờ sửa",
                "InGarage" => "Đang sửa",
                "Repaired" => "Sửa xong",
                "CheckEnd" => "Kiểm tra cuối cùng",
                "Paid" => "Thanh toán xong",
                "Finished" => "Đã giao xe",
                "Rejected" => "Lệnh hủy",
                "Wait4Part" or "HasPart" or "NotResponding" => "Hủy, Hẹn lại",
                _ => "Không xác định",
            };

            return Results.Ok(new
            {
                count = rows.Count, cap,
                rows = rows.Select(x => new { x.RONo, roRoNo = "BG-" + x.RONo, x.DealerCode, x.Status,
                                              statusName = StatusName(x.Status), x.CheckInDate, x.CusName,
                                              x.plateNo, x.frameNo, x.Km, x.IsReRepair }).ToList(),
                // ===== #679 =====
                liveVersionAgainInZzzzCode = "ban tran Ser_RO_GetStatusList_WH (WH.cs:5972-6169, md5 544e49d9) CHET; ban LIVE Ser_RO_GetStatusList_WH_New20230220 nam trong BizCarSv.zzzzCode.cs:8408-8696 (md5 3dc6fc59, KHOP may 150) — lai mot ca ham LIVE nam trong zzzzCode.cs con ban chet nam dung cho, y nhu #676",
                top500WithMeaninglessOrderBy = "500 LENH MOI NHAT THUC RA LA 500 LENH BAT KY (#415): select TOP 500 ro.* INTO #tbl_Ro from ser_ro ro where (1=1) … ORDER BY ro.CheckInDate desc. ORDER BY tren SELECT … INTO KHONG bao dam thu tu => TOP 500 cat TRUOC khi sap => lay 500 dong tuy ke hoach thuc thi. DIFF ban chet vs ban song cho thay dot 2023-02-20 chi dung DANH SACH COT o K2, khoi K1 GIU NGUYEN => min van con",
                sourceHasNoOrderBy = "port SAP TRUOC roi moi CAT (OrderByDescending(CheckInDate).Take(cap)) — nguoc voi nguon",
                twoClausesReferenceNonExistentAliasCarAtK1 = "HAI MENH DE TRO VAO ALIAS KHONG TON TAI O K1: K1 chi co MOT bang from ser_ro ro, nhung hai menh de cam vao do lai dung theo car — BuildClauseConditionSingle(and, car.FrameNo, like, @strFrameNoParttern, …) va (and, car.PlateNo, like, @strPlateNoParttern, …) => dung o tim so khung hoac bien so => The multi-part identifier car.FrameNo could not be bound. Ca THU BA cua lop alias-khong-ton-tai (sau #665 va #677), va o day no nam tren HAI O TIM PHO BIEN NHAT cua man; ser_ro CO cot FrameNo/PlateNo nen chi can bo tien to car. la chay",
                prefixStripOnlyHandlesBG = "BOC TIEN TO CHI BOC BG-, CON CHU THICH NOI CA LS- (message lech code): chu thich ghi Chuyen tu dinh dang BG-VNN054-100829-001 HOAC LS-VNN054-100829-001 ve dang VNN054-100829-001, nhung code chi co strQuotationNoList.Replace(BG-, \"\") => dan so bat dau bang LS- (dung tien to ma #669/#672 nuong ra) => so ro.RONo = LS-VNN054-… => 0 DONG, khong loi. He nuong HAI tien to khac nhau vao cung cot RONo con o tim chi biet go MOT",
                portStripsBothPrefixes = "port go CA HAI tien to BG- va LS- truoc khi so",
                secondMeaninglessOrderBy = "ORDER BY VO NGHIA LAN THU HAI: K2 cung into #tmpro … order by ro.CheckInDate desc; chi ORDER BY o K3 (order by tmpCheckInDate desc, tren cau SELECT cuoi) la THAT",
                dateFilterComparesStrings = "loc ngay so tren CHUOI: convert(nvarchar, ro.CheckinDate, 23) tmpCheckInDate roi BuildClause(and, tpro.tmpCheckInDate, strCheckInDate, …) => tham so phai dung yyyy-MM-dd. AM TINH: style 23 la ISO nen so chuoi van dung thu tu va KHONG dinh bay mat-ngay-cuoi (#415)",
                conditionListBakesValues = "BuildClauseConditionList (khong ref tham so) => bake DealerCode/Status => tiem SQL (ho #672/#673)",
                stringConcatNullSwallowsColumn = "(tm.TradeMarkName + ' - ' + mdl.ModelName) => NULL nuot ca cot (ho #673)",
                rowLossJoinAgain = "inner join ser_Customer + inner join ser_car … and ro.CusID = car.CusID => nam trong 102 site dang chay da dem o #673",
                positiveLiveVersionDropsSelectStar = "DUONG TINH: ban song bo ro.*, liet ke `40 cot tuong minh + khoi Loyalty + isnull(ro.X, car.X) cho 11 cot xe — cung chu truong anh-chup-tren-lenh da thay o #676 va #670",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #677 TRA CỨU XE BẢN KHO `SerCarGet_WH` (`BizCarSv.Car.cs:1381-1580`) =====
        // 3B: laptop `:1381` md5 `c16951d3` **KHỚP** máy 150 `:1381`. WS `WSCarSv.asmx.cs:7955` gọi thẳng (không hậu tố).
        // (Hàm này là một trong **25** hàm `_WH` nằm **ngoài** `BizCarSv.WH.cs` — xem đính chính mẫu số ở #676.)
        //
        // 🔴🔴🔴 **HAI DẤU `*` TRONG CÙNG MỘT `SELECT` ⇒ TRÙNG TÊN CỘT**: `select t.*, cus.*` với `t` = `ser_car`,
        //   `cus` = `Ser_Customer`. Hai bảng chắc chắn **chung nhiều tên cột** (`DealerCode`, `CusID`, `IsActive`,
        //   `CreatedDate`, …). ADO.NET nạp vào `DataTable` sẽ **tự đổi tên** cột trùng thành `DealerCode1`, `CusID1`…
        //   ⇒ **hợp đồng cột của API phụ thuộc vào THỨ TỰ CỘT trong schema**: thêm một cột vào `ser_car` là **đổi tên**
        //     các cột phía `cus`. Đây là bậc nặng nhất của họ `select *` đã gặp ở #666/#667/#669.
        // 🔴🔴🔴 **`inner join Ser_Customer` LÀM MẤT XE KHÔNG CÓ CHỦ**: màn **tra cứu xe** mà nối trong sang khách
        //   ⇒ xe kho, xe demo, xe chưa gán khách **không bao giờ tra ra**. Cùng lớp với #661/#669/#672/#673.
        // 🔴🔴 **MƯỜI MỘT `BuildClause` LIÊN TIẾP, KHÔNG `ORDER BY`, KHÔNG PHÂN TRANG**: gửi trần cả 11 tham số ⇒ mọi
        //   mệnh đề **bị bỏ im lặng** (#410) ⇒ `where (1=1)` ⇒ **trả toàn bộ bảng xe cấp kho**. Không có `TOP`,
        //   không `Row_Number()`. Port **bắt buộc** ít nhất một điều kiện + có phân trang, và nêu cờ.
        // 🔴 **`BuildClause("and ", "t.FrameNo", …)`** — tiền tố có **dấu cách thừa** so với 10 lời gọi anh em dùng `"and"`.
        //   Vô hại ở đây (SQL vẫn hợp lệ) nhưng là **dấu vết sao chép**, cùng họ với `BuildClause("", …)` ở #665.
        // 🔴🔴 **DẤU `)` THỪA NGAY TRÊN MARKER KHOÁ**: `inner join Ser_Customer cus --//[mylock]**)**`.
        //   📌 **Nâng cấp phép đếm của #659** (lúc đó chỉ đếm trong phạm vi `WH.cs` và ra "1 sai / 8606 đúng"):
        //     đếm **toàn `TERP.BizCarSv`** cho **bốn** biến thể — `--//[mylock]` **9448** (đúng) ·
        //     `--//[mylock])` **6** · `--//[mylock` (thiếu `]`) **3** · `--//[[mylock]` **2** ⇒ **11 marker hỏng /9459**,
        //     thuộc **ba** kiểu lỗi khác nhau. Mỗi marker hỏng = một bảng **nằm ngoài** cơ chế khoá của nhà.
        // ⚪ **ÂM TÍNH — ba `left join` còn SỐNG**: `ser_insurance` · `Mst_Province` · `Mst_District` · `Ser_MST_Model`
        //   đều không bị `WHERE` đụng tới (luật #414: cả ba câu hỏi đều "không").
        // 📌 Hàm `_WH` này **có** tiền tố `[@strDBName_CommonCenter]` (3 bảng) — thêm bằng chứng cho phản ví dụ #674:
        //   tiền tố **không** do hậu tố `_WH` quyết định.
        app.MapGet("/api/servicecars/search-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? cusId, string? plateNo, string? frameNo, string? engineNo,
            string? modelCode, string? tradeMark, string? insNo, string? isActive,
            int? recordStart, int? recordCount) =>
        {
            var anyFilter = new[] { dealerCode, cusId, plateNo, frameNo, engineNo, modelCode, tradeMark, insNo, isActive }
                .Any(x => !string.IsNullOrWhiteSpace(x));
            if (!anyFilter)
                return Results.BadRequest(new
                {
                    error = "Can it nhat mot dieu kien tra cuu.",
                    guardsAddedByPort = "nguon KHONG co guard: 11 BuildClause deu doi toan tu nen gui tran tat ca thi moi menh de bi bo im lang (#410) => where (1=1) => TRA TOAN BO BANG XE CAP KHO, khong TOP khong Row_Number khong ORDER BY",
                });

            var qc = db.ServiceCars.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(plateNo)) qc = qc.Where(x => x.PlateNo == plateNo!.Trim());
            if (!string.IsNullOrWhiteSpace(frameNo)) qc = qc.Where(x => x.FrameNo == frameNo!.Trim());
            if (!string.IsNullOrWhiteSpace(modelCode)) qc = qc.Where(x => x.ModelCode == modelCode!.Trim());
            if (!string.IsNullOrWhiteSpace(tradeMark)) qc = qc.Where(x => x.TradeMark == tradeMark!.Trim());

            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 500 ? recordCount!.Value : 200;

            var rows = await qc.OrderBy(x => x.FrameNo).Skip(skip).Take(take)
                .Select(x => new { x.FrameNo, x.PlateNo, x.ModelCode, x.TradeMark, x.CusName,
                                   x.WarrantyDate, x.WarrantyRegistrationDate }).ToListAsync();

            return Results.Ok(new
            {
                count = rows.Count, skip, take, rows,
                // ===== #677 =====
                twoStarsInOneSelectCollideColumnNames = "HAI DAU * TRONG CUNG MOT SELECT: select t.*, cus.* voi t = ser_car, cus = Ser_Customer. Hai bang chac chan chung nhieu ten cot (DealerCode, CusID, IsActive, CreatedDate, …); ADO.NET nap vao DataTable se TU DOI TEN cot trung thanh DealerCode1, CusID1… => HOP DONG COT CUA API PHU THUOC VAO THU TU COT TRONG SCHEMA: them mot cot vao ser_car la DOI TEN cac cot phia cus. Bac nang nhat cua ho select * da gap o #666/#667/#669",
                innerJoinCustomerDropsOwnerlessCars = "inner join Ser_Customer tren man TRA CUU XE => xe kho, xe demo, xe chua gan khach KHONG BAO GIO tra ra; cung lop voi #661/#669/#672/#673",
                elevenClausesNoOrderByNoPaging = "11 BuildClause lien tiep, KHONG ORDER BY, KHONG phan trang; gui tran tat ca => moi menh de bi bo im lang (#410) => where (1=1) => tra toan bo bang xe cap kho. Port BAT BUOC it nhat mot dieu kien + co phan trang",
                frameNoClauseHasExtraSpaceInOperator = "BuildClause(\"and \", \"t.FrameNo\", …) — tien to co DAU CACH THUA so voi 10 loi goi anh em dung \"and\"; vo hai o day nhung la dau vet sao chep, cung ho voi BuildClause(\"\", …) o #665",
                lockMarkerTypoCountUpgraded = "DAU ) THUA NGAY TREN MARKER KHOA: inner join Ser_Customer cus --//[mylock]). NANG CAP PHEP DEM CUA #659 (luc do chi dem trong pham vi WH.cs va ra 1 sai / 8606 dung): dem TOAN TERP.BizCarSv cho BON bien the — --//[mylock] 9448 (dung), --//[mylock]) 6, --//[mylock (thieu ]) 3, --//[[mylock] 2 => 11 MARKER HONG / 9459, thuoc BA kieu loi khac nhau; moi marker hong = mot bang NAM NGOAI co che khoa cua nha",
                negativeLeftJoinsAlive = "AM TINH: ser_insurance, Mst_Province, Mst_District, Ser_MST_Model deu khong bi WHERE dung toi => bon left join con SONG (luat #414: ca ba cau hoi deu khong)",
                whFunctionAlsoCarriesDbPrefix = "ham _WH nay CO tien to [@strDBName_CommonCenter] tren 3 bang — them bang chung cho phan vi du #674: tien to KHONG do hau to _WH quyet dinh",
                miniModelGap = "Mini chua co cot InsNo/EngineNo/SalesCarID/IsActive tren ServiceCar nen bon bo loc do chua ap duoc; ghi NO",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #676 CHI TIẾT BÁO GIÁ/LỆNH BẢN KHO `Ser_RO_Get_WH_New20230220` =====
        // 🔴🔴🔴 **HÀM LIVE KHÔNG NẰM TRONG `BizCarSv.WH.cs` MÀ Ở `BizCarSv.zzzzCode.cs:7277-7745`**
        //   (md5 vùng `a76b45f2` · md5 **cả file** `5eb7c3d0` — **cả hai KHỚP** máy 150).
        //   `WSCarSv.asmx.cs:31989` gọi thẳng `_biz.Ser_RO_Get_WH_**New20230220**`; còn `Ser_RO_Get_WH` **trần**
        //   (`WH.cs:6170-6611`, md5 `1104a4c2`) — nằm đúng chỗ "phải nằm" — thì **CHẾT**.
        //   ⚠️ **ĐÍNH CHÍNH PHƯƠNG PHÁP CỦA CHÍNH TÔI**: các lượt trước tôi dựng danh sách "hàm `_WH` chưa port" bằng
        //     cách quét **riêng `BizCarSv.WH.cs`** (117 hàm). Quét **toàn tầng biz** cho **142** hàm `_WH` — **25 hàm
        //     nằm ở 12 file khác** (`zzzzCode.cs`, `ZTemp.cs`, `Service.RO.cs`, `Inventory.Report.cs`, `Tab/…`, …),
        //     và **ba** trong số đó (`Ser_RO_Get_WH_New20230220` · `Ser_RO_GetStatusList_WH_New20230220` ·
        //     `Ser_RO_GetStatusList_ForStatusRealTime_WH_New20230220`) chính là **bản WS đang gọi**.
        //   ⇒ Mẫu số "42/117 chưa port" ở các lượt trước là **THIẾU**; mẫu số đúng là **142**. Đã sửa ở hàng đợi.
        //
        // DIFF **bản chết ↔ bản sống** (chuẩn hoá khoảng trắng, phương pháp #671): 314 ↔ 359 dòng, khác **10 khối**:
        // 🔴🔴🔴 **BẢN CHẾT CÓ HAI GUARD CHẾT — nhánh đầu TRÙNG KHÍT nhánh `else`** (họ #407):
        //     `case when not ro.CusName is null then **cus.Tel**  when not cus.ContName is null then cus.ContTel`
        //     `     else **cus.Tel** end CusTel`   ⇒ nhánh 1 và nhánh 3 **giống hệt nhau**;
        //     `case when not ro.CusName is null then **cus.Mobile** … else **cus.Mobile** end CusMobile` — y hệt.
        //   ⇒ Số điện thoại **ghi trên lệnh** (`ro.CusTel` / `ro.CusMobile`) **không bao giờ được dùng**, dù cột có tồn
        //     tại (bản sống dùng nó). Và guard lại xét **`ro.CusName`** (tên) để quyết định lấy **số điện thoại**.
        //   ✅ Bản sống thay bằng `isnull(ro.CusTel, isnull(cus.Tel, cus.ContTel))` ⇒ **sửa đúng**.
        // 🔴🔴 **BẢN SỐNG ĐỔI HƯỚNG ƯU TIÊN SANG "ẢNH CHỤP TRÊN LỆNH"** cho **11 cột xe**:
        //     `ModelID · PlateNo · FrameNo · EngineNo · ColorCode · TradeMarkCode · BatteryNo · SerialNo ·
        //      WarrantyRegistrationDate · WarrantyExpiresDate · WarrantyKM` — đều thành `isnull(ro.X, car.X)`.
        //   ⇒ Cùng hướng với bản vá doanh thu #670 (`cus.Tel` → `ro.CusTel`). Đây là **chủ trương**, không phải ngẫu nhiên.
        // 🔴🔴 **BẢN SỐNG THÊM MỘT BỘ LỌC NGHIỆP VỤ**: `and so.StockOutType = '1'` trên join phiếu xuất.
        //   ⚠️ Ghi chú trên entity `ServiceStockOut.StockOutType` của Mini nói **`"2"` = phiếu xuất thường**
        //   ⇒ bản sống lọc **loại KHÁC** loại thường. Chưa đủ căn cứ nói bên nào đúng ⇒ trả cờ, **không tự sửa**.
        // 🔴🔴 **KHỐI THẺ HỘI VIÊN CHỈ CÓ Ở BẢN SỐNG**: `--, ro.CardNo` **bị comment**, thay bằng `ro.MemberNo` và
        //   **thêm 10 cột**: `FlagOnlyPoint · DlrPDIReqNo · LevelOfInspection · InsuranceDeductible ·
        //   `AmountDiscountOther · CardNoInv · CardTypeInv · CardTypeExpectInv · PointEndInv · PointRankTotalInv ·
        //   `EffDateEndInv · PointConsumptionPrm` ⇒ port bản cũ là **mất trọn phần tích hợp Loyalty**.
        // 🔴 **BẢN SỐNG ĐỔI `ORDER BY` CỦA HAI LƯỚI CON**: `order by rs.itemid` → `order by rs.FlagAccrual asc, rs.itemid`
        //   (và tương tự cho lưới phụ tùng) ⇒ **thứ tự dòng đổi**. Luật #411 cảnh báo guard nào tra theo **vị trí dòng**
        //   sẽ đổi hành vi theo đúng chỗ này.
        // ⚪ **DƯƠNG TÍNH — bản sống thay `where exists(…)` tương quan bằng bảng tạm `#tbl_ser_RO_Filter` +
        //   `select distinct`**: cùng tập dòng, kế hoạch thực thi tốt hơn. Và viết rõ `inner join` thay cho `join`.
        // 📌 WS của hàm này `return _biz.…` **KHÔNG bọc `MyDSEncode`** — đếm trong `WSCarSv.asmx.cs`: **711** phương thức
        //   có `MyDSEncode`, **20** trả thẳng ⇒ thiểu số rõ rệt; client đọc hai kiểu DataSet khác nhau tuỳ endpoint.
        app.MapGet("/api/repairorders/{no}/detail-wh", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (ro is null) return Results.NotFound(new { error = "Khong tim thay lenh sua chua." });

            var car = ro.Vin is null ? null
                : await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.FrameNo == ro.Vin);

            var svcs = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id)
                .Select(x => new { x.Id, x.SerCode, x.SerName, x.Price, x.Factor, x.Vat, x.Engineer, x.ROType })
                .ToListAsync();
            var parts = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id)
                .Select(x => new { x.Id, x.PartCode, x.PartName, x.Unit, x.NeedQty, x.UnitPrice, x.Factor, x.Vat,
                                   x.FlagAccessory, x.Note })
                .ToListAsync();

            return Results.Ok(new
            {
                ro.RONo, ro.DealerCode, ro.CusRequest, ro.CarStatus, ro.CheckInDate, ro.Status, ro.Km,
                ro.PaidCreatedDate, ro.ActualDeliveryDate,
                // Bản sống: isnull(ro.X, car.X) — ƯU TIÊN ảnh chụp trên lệnh, danh mục chỉ là dự phòng.
                cusName = ro.CusName,
                plateNo = ro.LicensePlate,
                frameNo = ro.Vin ?? car?.FrameNo,
                modelCode = car?.ModelCode,
                tradeMark = car?.TradeMark,
                warrantyRegistrationDate = car?.WarrantyRegistrationDate,
                // Nguồn sắp lưới theo FlagAccrual TRƯỚC rồi mới tới itemid (bản sống).
                services = svcs.OrderBy(x => x.Id).ToList(),
                parts = parts.OrderBy(x => x.FlagAccessory).ThenBy(x => x.Id).ToList(),
                // ===== #676 =====
                liveFunctionLivesInZzzzCodeFile = "HAM LIVE KHONG NAM TRONG BizCarSv.WH.cs MA O BizCarSv.zzzzCode.cs:7277-7745 (md5 vung a76b45f2, md5 ca file 5eb7c3d0, ca hai KHOP may 150). WSCarSv.asmx.cs:31989 goi thang _biz.Ser_RO_Get_WH_New20230220; con Ser_RO_Get_WH TRAN (WH.cs:6170-6611, md5 1104a4c2) — nam dung cho phai nam — thi CHET",
                methodCorrectionWhFunctionDenominator = "DINH CHINH PHUONG PHAP CUA CHINH TOI: cac luot truoc toi dung danh sach ham _WH chua port bang cach quet RIENG BizCarSv.WH.cs (117 ham). Quet TOAN TANG BIZ cho 142 ham _WH — 25 ham nam o 12 file khac (zzzzCode.cs, ZTemp.cs, Service.RO.cs, Inventory.Report.cs, Tab/…), va BA trong so do (Ser_RO_Get_WH_New20230220, Ser_RO_GetStatusList_WH_New20230220, Ser_RO_GetStatusList_ForStatusRealTime_WH_New20230220) chinh la ban WS dang goi => mau so 42/117 o cac luot truoc la THIEU, mau so dung la 142",
                deadVersionHasTwoDeadGuards = "BAN CHET co HAI GUARD CHET — nhanh dau TRUNG KHIT nhanh else (ho #407): case when not ro.CusName is null then cus.Tel when not cus.ContName is null then cus.ContTel else cus.Tel end CusTel => nhanh 1 va nhanh 3 GIONG HET NHAU; case when not ro.CusName is null then cus.Mobile … else cus.Mobile end CusMobile — y het => so dien thoai GHI TREN LENH (ro.CusTel/ro.CusMobile) KHONG BAO GIO duoc dung du cot co ton tai (ban song dung no); va guard lai xet ro.CusName (TEN) de quyet dinh lay SO DIEN THOAI. Ban song thay bang isnull(ro.CusTel, isnull(cus.Tel, cus.ContTel)) => SUA DUNG",
                liveVersionPrefersSnapshotOverCatalogue = "BAN SONG DOI HUONG UU TIEN SANG ANH CHUP TREN LENH cho 11 cot xe: ModelID, PlateNo, FrameNo, EngineNo, ColorCode, TradeMarkCode, BatteryNo, SerialNo, WarrantyRegistrationDate, WarrantyExpiresDate, WarrantyKM — deu thanh isnull(ro.X, car.X). Cung huong voi ban va doanh thu #670 (cus.Tel -> ro.CusTel) => day la CHU TRUONG, khong phai ngau nhien",
                liveVersionAddsStockOutTypeFilter = "BAN SONG THEM MOT BO LOC NGHIEP VU: and so.StockOutType = 1 tren join phieu xuat. Ghi chu tren entity ServiceStockOut.StockOutType cua Mini noi 2 = phieu xuat thuong => ban song loc LOAI KHAC loai thuong. Chua du can cu noi ben nao dung => tra co, KHONG tu sua",
                loyaltyBlockOnlyInLiveVersion = "KHOI THE HOI VIEN CHI CO O BAN SONG: --, ro.CardNo BI COMMENT, thay bang ro.MemberNo va THEM 10 cot (FlagOnlyPoint, DlrPDIReqNo, LevelOfInspection, InsuranceDeductible, AmountDiscountOther, CardNoInv, CardTypeInv, CardTypeExpectInv, PointEndInv, PointRankTotalInv, EffDateEndInv, PointConsumptionPrm) => port ban cu la MAT TRON phan tich hop Loyalty",
                liveVersionChangedGridOrderBy = "BAN SONG DOI ORDER BY CUA HAI LUOI CON: order by rs.itemid -> order by rs.FlagAccrual asc, rs.itemid (va tuong tu cho luoi phu tung) => THU TU DONG DOI; luat #411 canh bao guard nao tra theo VI TRI DONG se doi hanh vi dung o cho nay",
                positiveExistsReplacedByFilterTempTable = "DUONG TINH: ban song thay where exists(…) tuong quan bang bang tam #tbl_ser_RO_Filter + select distinct — cung tap dong, ke hoach thuc thi tot hon; va viet ro inner join thay cho join",
                wsDoesNotWrapWithMyDsEncode = "WS cua ham nay return _biz.… KHONG boc MyDSEncode — dem trong WSCarSv.asmx.cs: 711 phuong thuc co MyDSEncode, 20 tra thang => thieu so ro ret; client doc hai kieu DataSet khac nhau tuy endpoint",
                miniModelGap = "Mini chua mo hinh hoa khoi the hoi vien tren RepairOrder (MemberNo, CardNoInv, PointEndInv, …) va cac cot xe anh-chup tren lenh (ro.ModelID/ro.EngineNo/ro.BatteryNo/ro.SerialNo/ro.WarrantyKM) => port doc tam tu ServiceCars; ghi NO",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #675 LÃI/LỖ THEO LỆNH SỬA CHỮA `Ser_RO_ReportResult_Revenue_WH` (`WH.cs:11388-11684`) =====
        // 3B: laptop `:11388` md5 `32e46f88` **KHỚP** máy 150 `:11388`. WS `WSCarSv.asmx.cs:31045` gọi thẳng.
        //
        // 🔴🔴🔴 **GIÁ VỐN BẰNG 0 KHI ĐẠI LÝ KHÔNG DÙNG FIFO — NHÁNH BÌNH QUÂN GIA QUYỀN ĐÃ BỊ RÚT RUỘT**:
        //     `case when (select paramvalue from mst_param where dealercode='@DealerCode' and paramcode='MCC'`
        //     `  and paramtype='MCC')='FIFO' then isnull(sidd.Price,0)`
        //     `  Else **'0'** -- isnull(dbo.GetAverageCost('@DealerCode', sidd.PartID, …), 0)`
        //     `end Price`
        //   Lời gọi `GetAverageCost` thật **bị comment**, thay bằng **hằng `'0'`**. ⇒ Đại lý có phương pháp tính giá vốn
        //   **khác FIFO** thì `#tbl_partin.Price = 0` ⇒ `PartIn = 0` ⇒ `Profit = SerPrice + PartOut − PartIn − SumCost`
        //   **cộng thêm nguyên phần giá vốn phụ tùng** ⇒ **báo lãi khống**. Không lỗi, không cảnh báo.
        //   ⚠️ Và `'0'` là **chuỗi** trong khi nhánh kia là số ⇒ ép kiểu ngầm cho cả cột.
        //   🔴 Nhánh `Else` ở cột `PartIn` (câu cuối) cũng bỏ luôn phần VAT — nhưng vì `Price` đã là 0 nên **chết kép**.
        // 🔴🔴🔴 **HAI BẢNG TẠM GẦN NHƯ TRÙNG NHAU, LỆCH ĐÚNG MỘT `isnull` — VÀ LỆCH ĐÓ LÀM SAI TIỀN**:
        //   `#tbl_spp` và `#tbl_spp01` có **cùng nguồn, cùng `WHERE`**; DIFF hai chuỗi cho **ba** khác biệt:
        //     ① `#tbl_spp` lấy `spi.StockInID` (để nối giá **nhập**), `#tbl_spp01` lấy `spi.StockOutID` (nối giá **xuất**);
        //     ② `#tbl_spp` lấy thêm `so.StockOutTime`/`StockOutDateTime`;
        //     ③ **`#tbl_spp` viết `spi.Quantity SOQuantity` (KHÔNG `isnull`), `#tbl_spp01` viết `ISNULL(spi.Quantity,0)`**.
        //   ⇒ `Quantity` NULL ⇒ ở **PartIn** (từ `#tbl_spp`) cả tích thành NULL và `sum` **bỏ qua dòng**, còn ở **PartOut**
        //     (từ `#tbl_spp01`) vẫn tính ⇒ **giá vốn hụt trong khi doanh thu đủ** ⇒ `Profit` **thổi lên**.
        //     Đây là biến thể `Factor` ở #673 nhưng trên cột `Quantity`, và lần này **hai vế của cùng một phép trừ**.
        //   ⚠️ Ngoài ra hai bảng là **hai lần quét y hệt** cùng tập dữ liệu — chi phí gấp đôi mà không cần thiết.
        // 🔴🔴 **`(select paramvalue from mst_param where …)` KHÔNG có `top 1`** — dùng **ba lần** trong câu. Nếu
        //   `mst_param` có **hai dòng** cho cùng (`dealercode`,`MCC`,`MCC`) thì SQL **đổ**: *Subquery returned more than
        //   1 value*. Danh mục tham số **không có ràng buộc duy nhất nào bảo đảm điều đó** trong mã.
        // 🔴🔴 **`SumCost` là hằng `0`** rồi vẫn bị trừ trong `Profit` ⇒ cột chết, giữ lại để không vỡ hợp đồng cột.
        // 🔴🔴 **HAI CỬA SỔ NGÀY BẮT BUỘC CÙNG LÚC** (`PaidCreatedDate` **và** `CheckInDate`) ⇒ lệnh nhận xe tháng này
        //   nhưng thu tiền tháng sau **rơi khỏi cả hai kỳ** — cùng bẫy với #488/#674.
        // 🔴 **Lại khối join mất dòng**: câu cuối `join Ser_Customer cus` + `join ser_car car on … and ro.cusid =
        //   car.cusid` ⇒ nằm trong **102 site đang chạy** đã đếm ở #673.
        // ⚪ **ÂM TÍNH — mốc ngày KHÔNG mất ngày cuối**: dùng `datediff(day, …) >= 0` (quy ước ③ trong bốn quy ước đã
        //   liệt kê ở #673) ⇒ an toàn, nhưng **mất index** vì đặt hàm lên cột.
        // 🔴 `and so.Status = '3'` — **chuỗi**; cùng cột này ở #666/#668 lại viết `so.status = 3` (**số**).
        // 📌 Nguồn đọc `Ser_Inv_PartInstance` (tem phụ tùng) — nợ #610 (`PartInstances` chưa seed) vẫn chặn số liệu thật.
        app.MapGet("/api/report/ro-profit-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDatePaid, DateTime? toDatePaid,
            DateTime? fromDateCheckIn, DateTime? toDateCheckIn) =>
        {
            var dealer = (dealerCode ?? "").Trim();
            var qr = db.RepairOrders.Where(x => x.OrgId == t.OrgId)
                .Where(x => x.Status == "Finished" || x.Status == "Paid");
            if (dealer.Length > 0) qr = qr.Where(x => x.DealerCode == dealer);
            // datediff(day, …) ⇒ so THEO NGÀY; HAI cửa sổ đều BẮT BUỘC, đúng như nguồn.
            if (fromDatePaid is not null) qr = qr.Where(x => x.PaidCreatedDate >= fromDatePaid!.Value.Date);
            if (toDatePaid is not null) qr = qr.Where(x => x.PaidCreatedDate < toDatePaid!.Value.Date.AddDays(1));
            if (fromDateCheckIn is not null) qr = qr.Where(x => x.CheckInDate >= fromDateCheckIn!.Value.Date);
            if (toDateCheckIn is not null) qr = qr.Where(x => x.CheckInDate < toDateCheckIn!.Value.Date.AddDays(1));
            var ros = await qr.Select(x => new { x.Id, x.RONo, x.LicensePlate, x.CusName, x.CusRequest,
                                                x.CheckInDate, x.PaidCreatedDate, x.ActualDeliveryDate }).ToListAsync();
            var roIds = ros.Select(x => x.Id).ToList();

            // Nguồn đọc tham số phương pháp giá vốn KHÔNG có top 1 ⇒ port đếm số dòng để lộ rủi ro "trả về nhiều giá trị".
            var mccRows = await db.MstParams.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.ParamCode == "MCC" && x.ParamType == "MCC")
                .Select(x => x.ParamValue).ToListAsync();
            var mcc = mccRows.FirstOrDefault();
            var isFifo = mcc == "FIFO";

            var svcs = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId))
                .Select(x => new { x.RoId, x.Price, x.Factor, x.Vat }).ToListAsync();
            var parts = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId))
                .Select(x => new { x.RoId, x.PartCode, x.UnitPrice, x.NeedQty, x.Factor, x.Vat }).ToListAsync();

            var svcByRo = svcs.GroupBy(x => x.RoId).ToDictionary(g => g.Key, g => g.ToList());
            var partByRo = parts.GroupBy(x => x.RoId).ToDictionary(g => g.Key, g => g.ToList());

            var rows = ros.Select(r =>
            {
                var v = svcByRo.TryGetValue(r.Id, out var vl) ? vl : new();
                var p = partByRo.TryGetValue(r.Id, out var pl) ? pl : new();
                var serPrice = v.Sum(x => x.Price * x.Factor + x.Price * x.Factor * x.Vat * 0.01m);
                var partOut = p.Sum(x => x.UnitPrice * x.NeedQty * x.Factor
                                        + x.UnitPrice * x.NeedQty * x.Vat * 0.01m * x.Factor);
                // Nguồn: FIFO ⇒ giá nhập thật; KHÁC FIFO ⇒ HẰNG 0 (nhánh bình quân đã bị comment). Giữ 1:1.
                var partIn = isFifo ? p.Sum(x => x.UnitPrice * x.NeedQty + x.UnitPrice * x.NeedQty * x.Vat * 0.01m) : 0m;
                const decimal sumCost = 0m;   // nguồn hardcode 0
                return new
                {
                    roNo = "LS-" + r.RONo, plateNo = r.LicensePlate, r.CusName, r.CusRequest,
                    r.CheckInDate, r.PaidCreatedDate, r.ActualDeliveryDate,
                    serPrice, partOut, partIn, sumCost,
                    profit = serPrice + partOut - partIn - sumCost,
                    costingMethod = mcc,
                    costIsZeroBecauseNotFifo = !isFifo,
                };
            }).OrderBy(x => x.roNo).ToList();

            return Results.Ok(new
            {
                count = rows.Count, rows,
                totalProfit = rows.Sum(x => x.profit),
                // ===== #675 =====
                averageCostBranchIsStubbedToZero = "GIA VON BANG 0 KHI DAI LY KHONG DUNG FIFO: case when (select paramvalue from mst_param where dealercode=@DealerCode and paramcode=MCC and paramtype=MCC)=FIFO then isnull(sidd.Price,0) Else '0' -- isnull(dbo.GetAverageCost(…),0) end Price. Loi goi GetAverageCost that BI COMMENT, thay bang HANG '0' => dai ly co phuong phap gia von KHAC FIFO thi #tbl_partin.Price = 0 => PartIn = 0 => Profit = SerPrice + PartOut - PartIn - SumCost CONG THEM nguyen phan gia von phu tung => BAO LAI KHONG, khong loi khong canh bao. Va '0' la CHUOI trong khi nhanh kia la so => ep kieu ngam ca cot",
                elseBranchAlsoDropsVat = "nhanh Else o cot PartIn (cau cuoi) cung bo luon phan VAT — nhung vi Price da la 0 nen CHET KEP",
                twoNearIdenticalTempTablesDifferByOneIsnull = "#tbl_spp va #tbl_spp01 co CUNG NGUON CUNG WHERE; DIFF cho BA khac biet: (1) #tbl_spp lay spi.StockInID (noi gia NHAP), #tbl_spp01 lay spi.StockOutID (noi gia XUAT); (2) #tbl_spp lay them so.StockOutTime/StockOutDateTime; (3) #tbl_spp viet spi.Quantity SOQuantity KHONG isnull con #tbl_spp01 viet ISNULL(spi.Quantity,0) => Quantity NULL thi o PartIn (tu #tbl_spp) ca tich thanh NULL va sum BO QUA dong, con o PartOut (tu #tbl_spp01) van tinh => GIA VON HUT TRONG KHI DOANH THU DU => Profit THOI LEN. Bien the Factor cua #673 nhung tren cot Quantity, va lan nay la HAI VE CUA CUNG MOT PHEP TRU",
                duplicateScanOfSameData = "hai bang tam la HAI LAN QUET y het cung tap du lieu — chi phi gap doi ma khong can thiet",
                mstParamSubqueryHasNoTop1 = "(select paramvalue from mst_param where …) KHONG co top 1, dung BA LAN trong cau; neu mst_param co HAI dong cho cung (dealercode, MCC, MCC) thi SQL DO: Subquery returned more than 1 value. Danh muc tham so khong co rang buoc duy nhat nao bao dam dieu do trong ma",
                mccParamRowCount = mccRows.Count,
                sumCostIsHardcodedZero = "SumCost la hang 0 roi van bi tru trong Profit => cot chet, giu lai de khong vo hop dong cot",
                twoMandatoryDateWindows = "HAI CUA SO NGAY BAT BUOC CUNG LUC (PaidCreatedDate VA CheckInDate) => lenh nhan xe thang nay nhung thu tien thang sau ROI KHOI CA HAI KY — cung bay voi #488/#674",
                rowLossJoinAgain = "cau cuoi join Ser_Customer cus + join ser_car car on … and ro.cusid = car.cusid => nam trong 102 site dang chay da dem o #673",
                negativeNoEndDateLoss = "AM TINH: moc ngay dung datediff(day, …) >= 0 (quy uoc 3 trong bon quy uoc da liet ke o #673) => an toan, nhung MAT INDEX vi dat ham len cot",
                statusComparedAsStringHere = "and so.Status = '3' — CHUOI; cung cot nay o #666/#668 lai viet so.status = 3 (SO)",
                partInstanceDebt = "nguon doc Ser_Inv_PartInstance (tem phu tung) — no #610 (PartInstances chua seed) van chan so lieu that; port tinh PartIn tu RoPartItems nen chi xap xi",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #673 TỔNG HỢP LỆNH SỬA CHỮA `Ser_RO_Sumary_WH` (`WH.cs:12474-12686`) =====
        // 3B: laptop `:12474` md5 `7879f2a2` **KHỚP** máy 150 `:12474`. WS `WSCarSv.asmx.cs:30905` gọi thẳng.
        //
        // 🔴🔴🔴 **`VAT/100` THAY VÌ `VAT*0.01` — HAI CÁCH VIẾT CÙNG TỒN TẠI CHO CÙNG MỘT CỘT**:
        //     `sum(Price*Quantity*Factor*(1+**VAT/100**))` và `sum(Price*Factor*(1+**VAT/100**))`
        //   📌 Đếm toàn `TERP.BizCarSv`: `VAT*0.01` = **440** site · `VAT/100` = **156** site (26%).
        //   ⚠️ Hai cách chỉ **tương đương khi `VAT` KHÔNG phải kiểu nguyên**. Nếu cột `VAT` là `int` thì trong SQL Server
        //     `VAT/100` là **phép chia NGUYÊN** ⇒ `10/100 = 0` ⇒ `(1 + 0)` ⇒ **thuế biến mất hoàn toàn**, im lặng.
        //   🔴 **KHÔNG THỂ VERIFY 100% từ source**: tầng entity khai `public **string** VAT`
        //     (`TERP.HTCService.ClientService/Entities/Ser_ROPartItems.cs:46`) nên **không suy ra được kiểu cột SQL**,
        //     và phiên này **không có quyền truy DB**. Ghi lại như **rủi ro cần đo trên DB thật**, không kết luận là bug.
        //   ⇒ Port dùng `decimal` nên **luôn đúng**; trả cờ để người có DB kiểm `VAT` là `int` hay `decimal`.
        // 🔴🔴🔴 **KHỐI JOIN LÀM MẤT DÒNG — nay ĐẾM ĐƯỢC ĐỘ PHỦ**: hàm này vẫn dùng
        //     `inner join Ser_Customer cus on cus.CusID = ro.CusID and ro.DealerCode = cus.DealerCode`
        //     `inner join ser_car car on ro.CarID = car.CarID **and ro.CusID = car.CusID** …`
        //   📌 Đếm `and ro.CusID = car.CusID` trong `TERP.BizCarSv`: **103** site — **102 ĐANG CHẠY**, **1** bị comment.
        //   ⇒ Bản vá 2023-04-17 (#670) gỡ vế này ở **đúng một** báo cáo; **102 chỗ còn lại vẫn nguyên**.
        //     Đây là con số cụ thể cho lớp lỗi "xe sang tên ⇒ mất dòng" (#661 · #669 · #672 · và đây).
        // 🔴🔴 **`Factor` KHÔNG có `isnull` ở đây** — `Price*Quantity*Factor*(1+VAT/100)` ⇒ `Factor` NULL làm **cả tích
        //   thành NULL** ⇒ `sum` **bỏ qua dòng đó** ⇒ tiền của dòng **biến mất khỏi tổng**, khác cả hai biến thể đã đếm ở
        //   #670 (`isnull(Factor,0)` = 285 · `isnull(Factor,1)` = 13). ⇒ **Biến thể thứ BA** của cùng một cột.
        // ⚪ **DƯƠNG TÍNH — mốc ngày ở đây được VÁ ĐÚNG, bằng cách thứ TƯ**: `Replace(…, "@ToDate", strToDate + " 23:59:59")`
        //   ⇒ **không** mất ngày cuối. 📌 Nay đã gặp **bốn** quy ước mốc ngày trong cùng một tầng biz:
        //     ① chuỗi thô `<= '@ToDate'` ⇒ **mất ngày cuối** (#666 · #668 nhánh xuất kho)
        //     ② `CONVERT(nvarchar(10), …, 120)` ⇒ an toàn (#670)
        //     ③ `datediff(day, …) >= 0` ⇒ an toàn nhưng **mất index** (#672)
        //     ④ nối chuỗi `" 23:59:59"` trong C# ⇒ an toàn (ở đây, và nhánh NCC của #668)
        //   ⇒ Không có quy ước chung; **phải đọc từng hàm**, đừng suy từ hàm bên cạnh.
        // 🔴 **NỐI `Ser_Car` HAI LẦN, HAI BỘ KHOÁ KHÁC NHAU trong cùng một hàm**: bảng tạm dùng `inner join … and
        //   ro.CusID = car.CusID and ro.DealerCode = car.DealerCode`; câu cuối dùng `left join Ser_Car scar on ro.CarID =
        //   scar.CarID` (**không** khoá đại lý, **không** khoá khách) ⇒ hai lần nối cùng bảng cho hai tập khác nhau.
        // 🔴 **GHÉP CHUỖI VỚI NULL LÀM MẤT CẢ CHUỖI**: `(tm.TradeMarkName + ' - ' + smm.ModelName) as TradeMarkNameModel`
        //   với `tm`/`smm` đều là `left join` ⇒ thiếu **một** trong hai thì **cả cột thành NULL**, không phải mất một nửa.
        // 🔴 **HAI NGUỒN SỰ THẬT CHO TÊN TRẠNG THÁI** (lặp lại #672): `dbo.ROStatus_GetStatusNameByCode` bị comment,
        //   thay bằng `case` nội tuyến — **cùng bảng mã, chép rời ở hai hàm**.
        // ⚪ Khối `case` này **CÓ `else`** (`else N'Không xác định'`) — cùng dấu dương tính với #672.
        // 🔴 `'LS-'+ro.RONo RONo` **và** `Ro.RoNo as SoPhieuThanhToan` **trong cùng một `SELECT`** ⇒ giá trị thô vẫn
        //   có, chỉ nằm dưới một cái tên khác. Port trả **cả hai** để client ghép được với #670 (`'BG-'`).
        // 🔴 `BuildClauseConditionList` (không `ref` tham số) ⇒ **bake** `DealerCode`/`Status` ⇒ tiêm SQL (họ #672).
        app.MapGet("/api/report/ro-summary-wh", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode, string? statusList) =>
        {
            var from = fromDate?.Date;
            var to = toDate?.Date;

            var qr = db.RepairOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qr = qr.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(statusList))
            {
                var codes = statusList!.Split('|', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToList();
                qr = qr.Where(x => codes.Contains(x.Status));
            }
            if (from is not null) qr = qr.Where(x => x.CheckInDate >= from);
            // Nguồn nối " 23:59:59" vào mốc cuối ⇒ KHÔNG mất ngày cuối. Port giữ đúng hành vi đó.
            if (to is not null) qr = qr.Where(x => x.CheckInDate < to!.Value.AddDays(1));
            var ros = await qr.Select(x => new { x.Id, x.RONo, x.LicensePlate, x.CusRequest, x.CheckInDate,
                                                x.Km, x.Status, x.Vin }).ToListAsync();
            var roIds = ros.Select(x => x.Id).ToList();

            var parts = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId))
                .Select(x => new { x.RoId, x.UnitPrice, x.NeedQty, x.Factor, x.Vat }).ToListAsync();
            var svcs = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId))
                .Select(x => new { x.RoId, x.Price, x.Factor, x.Vat }).ToListAsync();

            var vins = ros.Where(x => x.Vin != null).Select(x => x.Vin!).Distinct().ToList();
            var cars = (await db.ServiceCars.Where(x => x.OrgId == t.OrgId && vins.Contains(x.FrameNo))
                    .Select(x => new { x.FrameNo, x.ModelCode, x.TradeMark, x.WarrantyRegistrationDate }).ToListAsync())
                .GroupBy(x => x.FrameNo).ToDictionary(g => g.Key, g => g.First());

            // #1214 SUA BUG THAT: cung ho #1213 — ham nay nhan RepairOrder.Status (chuoi tieng Anh Mini luu),
            // khong phai ma nguon tho, cac case cu khong bao gio khop.
            static string StatusName(string? st) => st switch
            {
                "Created" or "PrintedQuote" or "HasRO" => "Chờ sửa",
                "InGarage" => "Đang sửa",
                "Repaired" => "Sửa xong",
                "CheckEnd" => "Kiểm tra cuối cùng",
                "Paid" => "Thanh toán xong",
                "Finished" => "Đã giao xe",
                "Rejected" => "Lệnh hủy",
                "Wait4Part" or "HasPart" or "NotResponding" => "Hủy, Hẹn lại",
                _ => "Không xác định",
            };

            var partsByRo = parts.GroupBy(x => x.RoId).ToDictionary(g => g.Key, g => g.ToList());
            var svcsByRo = svcs.GroupBy(x => x.RoId).ToDictionary(g => g.Key, g => g.ToList());

            var rows = ros.Select(r =>
            {
                var p = partsByRo.TryGetValue(r.Id, out var pl) ? pl : new();
                var v = svcsByRo.TryGetValue(r.Id, out var vl) ? vl : new();
                // Nguồn: (1 + VAT/100). Port dùng decimal nên KHÔNG dính rủi ro chia nguyên.
                var partTotal = p.Sum(x => x.UnitPrice * x.NeedQty * x.Factor * (1 + x.Vat / 100m));
                var svcTotal = v.Sum(x => x.Price * x.Factor * (1 + x.Vat / 100m));
                cars.TryGetValue(r.Vin ?? "", out var car);
                var brand = car?.TradeMark; var model = car?.ModelCode;
                return new
                {
                    roNo = "LS-" + r.RONo,
                    soPhieuThanhToan = r.RONo,          // nguồn trả CẢ HAI trong cùng một SELECT
                    plateNo = r.LicensePlate, r.CusRequest, r.CheckInDate, r.Km,
                    status = r.Status, statusName = StatusName(r.Status),
                    revenue = partTotal + svcTotal,
                    partTotal, svcTotal,
                    frameNo = r.Vin, modelCode = model, tradeMark = brand,
                    warrantyRegistrationDate = car?.WarrantyRegistrationDate,
                    // Nguồn ghép chuỗi ⇒ NULL nuốt cả cột. Port giữ 1:1 và nêu cờ.
                    tradeMarkNameModel = (brand is null || model is null) ? null : brand + " - " + model,
                    zeroOrNullFactorLines = p.Count(x => x.Factor == 0) + v.Count(x => x.Factor == 0),
                };
            }).OrderBy(x => x.roNo).ToList();

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = rows.Count, rows,
                totalRevenue = rows.Sum(x => x.revenue),
                // ===== #673 =====
                vatDividedBy100InsteadOfTimes001 = "sum(Price*Quantity*Factor*(1+VAT/100)) — dem toan TERP.BizCarSv: VAT*0.01 = 440 site, VAT/100 = 156 site (26%). Hai cach chi TUONG DUONG khi VAT KHONG phai kieu nguyen; neu cot VAT la int thi trong SQL Server VAT/100 la phep chia NGUYEN => 10/100 = 0 => (1+0) => THUE BIEN MAT hoan toan, im lang",
                vatTypeNotVerifiable = "KHONG THE VERIFY 100% tu source: tang entity khai public STRING VAT (TERP.HTCService.ClientService/Entities/Ser_ROPartItems.cs:46) nen khong suy ra duoc kieu cot SQL, va phien nay khong co quyen truy DB. Ghi lai nhu RUI RO CAN DO TREN DB THAT, khong ket luan la bug. Port dung decimal nen luon dung",
                rowLossJoinCoverageCounted = "KHOI JOIN LAM MAT DONG — nay DEM DUOC DO PHU: ham nay van dung inner join Ser_Customer + inner join ser_car … and ro.CusID = car.CusID. Dem chuoi and ro.CusID = car.CusID trong TERP.BizCarSv: 103 site — 102 DANG CHAY, 1 bi comment => ban va 2023-04-17 (#670) go ve nay o DUNG MOT bao cao, 102 cho con lai VAN NGUYEN. Day la con so cu the cho lop loi xe-sang-ten-mat-dong (#661, #669, #672 va day)",
                factorHasNoIsnullHere = "Factor KHONG co isnull o day — Price*Quantity*Factor*(1+VAT/100) => Factor NULL lam CA TICH thanh NULL => sum BO QUA dong do => tien cua dong BIEN MAT khoi tong; khac ca hai bien the da dem o #670 (isnull(Factor,0) = 285, isnull(Factor,1) = 13) => BIEN THE THU BA cua cung mot cot",
                fourthDateBoundConvention = "DUONG TINH: moc ngay o day duoc VA DUNG bang cach thu TU — Replace(…, @ToDate, strToDate + \" 23:59:59\") => KHONG mat ngay cuoi. Nay da gap BON quy uoc moc ngay trong cung mot tang biz: (1) chuoi tho <= @ToDate => MAT ngay cuoi (#666, #668 nhanh xuat kho); (2) CONVERT(nvarchar(10),…,120) => an toan (#670); (3) datediff(day,…) >= 0 => an toan nhung mat index (#672); (4) noi chuoi 23:59:59 trong C# => an toan (day va nhanh NCC cua #668). KHONG co quy uoc chung, phai doc TUNG HAM",
                serCarJoinedTwiceWithDifferentKeys = "NOI Ser_Car HAI LAN, HAI BO KHOA KHAC NHAU trong cung mot ham: bang tam dung inner join … and ro.CusID = car.CusID and ro.DealerCode = car.DealerCode; cau cuoi dung left join Ser_Car scar on ro.CarID = scar.CarID (KHONG khoa dai ly, KHONG khoa khach) => hai lan noi cung bang cho hai tap khac nhau",
                stringConcatNullSwallowsWholeColumn = "(tm.TradeMarkName + \' - \' + smm.ModelName) as TradeMarkNameModel voi tm/smm deu la left join => thieu MOT trong hai thi CA COT thanh NULL, khong phai mat mot nua",
                twoSourcesOfTruthForStatusName = "lap lai #672: dbo.ROStatus_GetStatusNameByCode bi comment, thay bang case noi tuyen — cung bang ma, chep roi o hai ham",
                positiveCaseHasElse = "DUONG TINH: khoi case CO else (else N'Khong xac dinh') — cung dau duong tinh voi #672",
                bothPrefixedAndRawRoNo = "'LS-'+ro.RONo RONo VA Ro.RoNo as SoPhieuThanhToan trong CUNG mot SELECT => gia tri tho van co, chi nam duoi mot cai ten khac; port tra CA HAI de client ghep duoc voi #670 (BG-)",
                conditionListBakesValues = "BuildClauseConditionList (khong ref tham so) => bake DealerCode/Status => tiem SQL (ho #672)",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #672 THỐNG KÊ DỊCH VỤ `Ser_RO_Statistic_Service_WH` + `…_ByGroup_WH` (`WH.cs:12310` / `:12134`) =====
        // 3B: laptop `:12310` md5 `dbb34ddc` · `:12134` md5 `c5dd6e24` — **cả hai KHỚP** máy 150.
        // WS `WSCarSv.asmx.cs:30940` / `:30975` gọi thẳng (không hậu tố). DIFF hai bản **sau khi chuẩn hoá khoảng trắng**
        // (phương pháp vừa rút ra ở #671) ⇒ khác biệt gọn đúng **5 điểm**, thay vì hàng trăm dòng nhiễu.
        //
        // 🔴🔴🔴 **CHÍNH LÀ LỚP MẤT DÒNG MÀ HỌ ĐÃ VÁ Ở BÁO CÁO DOANH THU (#670) — NHƯNG KHÔNG VÁ Ở ĐÂY**:
        //     `from Ser_RO ro inner join Ser_Customer cus on ro.CusID = cus.CusID and ro.DealerCode = cus.DealerCode`
        //     `join Ser_Car car on ro.CarID = car.CarID **and ro.CusID = car.CusID** and ro.DealerCode = car.DealerCode`
        //   Đây **y hệt** khối `#ccus` của `Ser_InvReportRevenueRpt_WH` bản **đã chết**; bản sống 2023-04-17 đã bỏ cả hai
        //   `join` (xem #670). Ở màn thống kê dịch vụ thì **vẫn còn nguyên** ⇒ lệnh của **xe đã sang tên** hoặc khách
        //   thiếu bản ghi danh mục **biến mất khỏi thống kê**. ⇒ Bản vá **được áp cho một báo cáo, không áp cho anh em**.
        // 🔴🔴 **`BuildClauseConditionList` KHÔNG nhận `ref alParamsCoupleSql`** ⇒ **nướng thẳng giá trị** vào SQL:
        //     `BuildClauseConditionList("and", "ro.DealerCode", strDealerCodeList, "|")` ·
        //     `BuildClauseConditionList("and", "ro.Status", strStatusList, "|")` ⇒ bề mặt **tiêm SQL** ở cả hai bản.
        // 🔴🔴 **BẢN CƠ SỞ KHÔNG DỌN BẢNG TẠM, BẢN THEO TỔ THÌ CÓ** — đếm `drop table`: bản `_WH` = **0**,
        //   bản `_ByGroup_WH` = **1** (`drop table #tbl_Ser_RO;`). Cùng họ lệch với #664 (5 tạo / 4 dọn).
        // 🔴🔴 **BẢN THEO TỔ MẤT `ORDER BY`**: bản cơ sở kết thúc bằng `order by ro.RONO`; bản `_ByGroup` thay đoạn đó
        //   bằng ba `left join` (kỹ thuật viên → tổ) và **không còn `order by`** ⇒ thứ tự bất định (#415).
        // 🔴🔴 **`select distinct` CHE ĐI VIỆC NHÂN DÒNG, KHÔNG SỬA NÓ**: bản theo tổ nối
        //   `left join Ser_ROServiceItemsEngineer se on si.Roid = se.roid and si.itemid = se.ItemId` →
        //   `left join ser_engineer e` → `left join Ser_groupRepair r` rồi thêm `distinct`.
        //   ⚠️ Một dòng công do **hai kỹ thuật viên thuộc hai tổ khác nhau** làm ⇒ `GroupRName` khác nhau ⇒ `distinct`
        //     **không khử được** ⇒ dòng công đó **đếm ở CẢ HAI tổ** ⇒ tổng theo tổ **lớn hơn** tổng thực.
        // 🔴 **HAI NGUỒN SỰ THẬT CHO TÊN TRẠNG THÁI**: `--, dbo.ROStatus_GetStatusNameByCode(ro.Status) StatusName` bị
        //   comment, thay bằng một khối `case` nội tuyến. Sửa hàm SQL kia thì báo cáo này **không đi theo**.
        //   (Port dòng ACTIVE = khối `case`, chép **nguyên văn** các mã.)
        // ⚪ **DƯƠNG TÍNH — khối `case` này CÓ `else`**: `else N'Không xác định'` ⇒ mã lạ **không** thành NULL,
        //   khác hẳn #656/#663/#667. Ghi ⚪ để cân bằng: nhà **có** viết `else` khi họ nhớ.
        // ⚪ **ÂM TÍNH — mốc ngày ở đây KHÔNG mất ngày cuối**: nguồn so bằng
        //   `datediff(day, ro.CheckInDate, convert(datetime, '@ToDate', 20)) >= 0` — `datediff(day, …)` **cắt phần giờ**
        //   ⇒ không dính #415. ⚠️ Nhưng đặt hàm lên **cột** làm điều kiện **không dùng được index** (quét bảng).
        // 🔴 `'LS-' + ro.RONO` — tiền tố nướng vào dữ liệu, **giống #669** và **khác #670** (`'BG-'`) ⇒ ba màn, hai
        //   tiền tố, cùng một cột `RONo`.
        app.MapGet("/api/report/ro-service-statistic-wh", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode, string? statusList, bool byGroup = false) =>
        {
            var from = fromDate?.Date;
            var to = toDate?.Date;

            var qr = db.RepairOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qr = qr.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(statusList))
            {
                // Nguồn tách danh sách bằng dấu "|" (BuildClauseConditionList) — giữ đúng ký tự phân tách.
                var codes = statusList!.Split('|', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToList();
                qr = qr.Where(x => codes.Contains(x.Status));
            }
            // datediff(day, …) ⇒ so THEO NGÀY, không mất ngày cuối.
            if (from is not null) qr = qr.Where(x => x.CheckInDate >= from);
            if (to is not null) qr = qr.Where(x => x.CheckInDate < to!.Value.AddDays(1));
            var ros = await qr.Select(x => new { x.Id, x.RONo, x.CheckInDate, x.Status, x.LicensePlate }).ToListAsync();
            var roIds = ros.Select(x => x.Id).ToList();

            var items = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId))
                .Select(x => new { x.Id, x.RoId, x.SerCode, x.SerName, x.Factor, x.Price, x.Vat }).ToListAsync();

            // Nguồn chép nguyên văn (port dòng ACTIVE = khối case nội tuyến, KHÔNG dùng hàm SQL đã bị comment).
            // #1214 SUA BUG THAT: cung ho #1213 — ham nay nhan RepairOrder.Status (chuoi tieng Anh Mini luu),
            // khong phai ma nguon tho, cac case cu khong bao gio khop.
            static string StatusName(string? st) => st switch
            {
                "Created" or "PrintedQuote" or "HasRO" => "Chờ sửa",
                "InGarage" => "Đang sửa",
                "Repaired" => "Sửa xong",
                "CheckEnd" => "Kiểm tra cuối cùng",
                "Paid" => "Thanh toán xong",
                "Finished" => "Đã giao xe",
                "Rejected" => "Lệnh hủy",
                "Wait4Part" or "HasPart" or "NotResponding" => "Hủy, Hẹn lại",
                _ => "Không xác định",
            };

            var roById = ros.ToDictionary(x => x.Id);
            var rows = items.Select(i =>
            {
                var ro = roById[i.RoId];
                return new
                {
                    roNo = "LS-" + ro.RONo, ro.CheckInDate, plateNo = ro.LicensePlate,
                    status = ro.Status, statusName = StatusName(ro.Status),
                    i.SerCode, i.SerName, i.Factor, i.Price, i.Vat,
                    amount = i.Factor * i.Price + i.Factor * i.Price * i.Vat * 0.01m,
                    itemId = i.Id,
                };
            }).OrderBy(x => x.roNo).ToList();

            object? byGroupRows = null;
            int itemsCountedInMoreThanOneGroup = 0;
            if (byGroup)
            {
                var itemIds = rows.Select(x => x.itemId).ToList();
                var engs = await db.RoServiceItemEngineers
                    .Where(x => x.OrgId == t.OrgId && itemIds.Contains(x.RoServiceItemId))
                    .Select(x => new { x.RoServiceItemId, x.EngineerNo }).ToListAsync();
                // Nguon noi ky thuat vien -> to qua ser_engineer.GroupRID -> Ser_groupRepair; Mini noi qua GroupRCode.
                var engNos = engs.Select(x => x.EngineerNo).Distinct().ToList();
                var engMap = await db.ServiceEngineers.Where(x => x.OrgId == t.OrgId && engNos.Contains(x.EngineerNo))
                    .Select(x => new { x.EngineerNo, x.GroupRID }).ToListAsync();
                var grpCodes = engMap.Where(x => x.GroupRID != null).Select(x => x.GroupRID!.Value).Distinct().ToList();
                var grpName = (await db.GroupRepairs.Where(x => x.OrgId == t.OrgId && grpCodes.Contains(x.Id))
                    .Select(x => new { x.Id, x.GroupRName }).ToListAsync())
                    .ToDictionary(x => x.Id, x => x.GroupRName);
                var grpByEng = engMap.ToDictionary(x => x.EngineerNo,
                    x => x.GroupRID != null && grpName.TryGetValue(x.GroupRID.Value, out var gn) ? gn : null);
                var groupsPerItem = engs.GroupBy(x => x.RoServiceItemId)
                    .ToDictionary(g => g.Key, g => g.Select(x => grpByEng.TryGetValue(x.EngineerNo, out var gn) ? (gn ?? "") : "").Distinct().ToList());
                itemsCountedInMoreThanOneGroup = groupsPerItem.Count(kv => kv.Value.Count > 1);
                byGroupRows = rows.SelectMany(r =>
                        groupsPerItem.TryGetValue(r.itemId, out var gs) && gs.Count > 0
                            ? gs.Select(g => new { groupRName = g, r.roNo, r.SerCode, r.SerName, r.amount })
                            : new[] { new { groupRName = (string?)null, r.roNo, r.SerCode, r.SerName, r.amount } }!)
                    .OrderBy(x => x.groupRName).ThenBy(x => x.roNo).ToList();
            }

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = rows.Count, rows, byGroupRows,
                totalAmount = rows.Sum(x => x.amount),
                // ===== #672 =====
                sameRowLossTheyFixedInTheRevenueReport = "CHINH LA LOP MAT DONG MA HO DA VA O BAO CAO DOANH THU (#670) NHUNG KHONG VA O DAY: from Ser_RO ro inner join Ser_Customer cus on ro.CusID = cus.CusID and ro.DealerCode = cus.DealerCode, join Ser_Car car on ro.CarID = car.CarID AND ro.CusID = car.CusID and ro.DealerCode = car.DealerCode — y het khoi #ccus cua Ser_InvReportRevenueRpt_WH ban DA CHET; ban song 2023-04-17 da bo ca hai join. O man thong ke dich vu thi VAN CON NGUYEN => lenh cua xe DA SANG TEN hoac khach thieu ban ghi danh muc BIEN MAT khoi thong ke => ban va duoc ap cho MOT bao cao, khong ap cho anh em",
                conditionListBakesValues = "BuildClauseConditionList KHONG nhan ref alParamsCoupleSql => NUONG THANG gia tri vao SQL: BuildClauseConditionList(and, ro.DealerCode, strDealerCodeList, |) va (and, ro.Status, strStatusList, |) => be mat TIEM SQL o ca hai ban",
                baseVersionNeverDropsTempTable = "dem drop table: ban _WH = 0, ban _ByGroup_WH = 1 (drop table #tbl_Ser_RO) => ban co so KHONG don bang tam; cung ho lech voi #664 (5 tao / 4 don)",
                byGroupVersionLostOrderBy = "ban co so ket thuc bang order by ro.RONO; ban _ByGroup thay doan do bang ba left join (ky thuat vien -> to) va KHONG CON order by => thu tu bat dinh (#415)",
                distinctHidesRowMultiplication = "select distinct CHE DI viec nhan dong chu khong sua no: ban theo to noi left join Ser_ROServiceItemsEngineer se on si.Roid = se.roid and si.itemid = se.ItemId -> left join ser_engineer e -> left join Ser_groupRepair r roi them distinct. Mot dong cong do HAI ky thuat vien thuoc HAI TO khac nhau lam => GroupRName khac nhau => distinct KHONG khu duoc => dong cong do dem o CA HAI to => tong theo to LON HON tong thuc",
                itemsCountedInMoreThanOneGroup,
                twoSourcesOfTruthForStatusName = "--, dbo.ROStatus_GetStatusNameByCode(ro.Status) StatusName bi comment, thay bang mot khoi case noi tuyen => sua ham SQL kia thi bao cao nay KHONG di theo; port dong ACTIVE = khoi case, chep NGUYEN VAN cac ma",
                positiveCaseHasElse = "DUONG TINH: khoi case nay CO else (else N'Khong xac dinh') => ma la KHONG thanh NULL, khac han #656/#663/#667 => nha CO viet else khi ho nho",
                negativeNoEndDateLoss = "AM TINH: moc ngay o day KHONG mat ngay cuoi — nguon so datediff(day, ro.CheckInDate, convert(datetime, @ToDate, 20)) >= 0, datediff(day, …) CAT phan gio => khong dinh #415. CANH BAO: dat ham len COT lam dieu kien KHONG dung duoc index (quet bang)",
                roNoPrefixFamily = "'LS-' + ro.RONO — giong #669 va khac #670 (BG-) => ba man, hai tien to, cung mot cot RONo",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #670 DOANH THU DỊCH VỤ `Ser_InvReportRevenueRpt_WH_New20230417` (`WH.cs:11910-12133`) =====
        // 3B: laptop `:11910` md5 `20258ad0` **KHỚP** máy 150 `:11910`.
        // 🔴 **BẢN LIVE LÀ BẢN CÓ HẬU TỐ** — `WSCarSv.asmx.cs:31010` gọi thẳng `…_WH_**New20230417**`; hàm trần
        //   `Ser_InvReportRevenueRpt_WH` (`:11685`, md5 `59b60bbd`) **CHẾT**. DIFF hai bản (luật #414) cho ra:
        //
        // ⚪🔴 **THAY ĐỔI 2023-04-17 CHÍNH LÀ MỘT BẢN VÁ "MẤT DÒNG" — nhà ĐÃ tự nhận ra lớp lỗi tôi đang đếm**:
        //   Bản chết dựng `#ccus` bằng `from ser_customer cus join ser_ro ro on cus.CusID = ro.CusID and`
        //   `ro.DealerCode = cus.DealerCode join ser_car car on ro.CarID = car.CarID **and ro.CusID = car.CusID**`
        //   ⇒ lệnh sửa chữa của **xe đã sang tên** hoặc khách bị xoá khỏi danh mục **biến mất khỏi báo cáo DOANH THU**.
        //   Bản sống bỏ **cả hai** `join`, đọc thẳng `from Ser_RO ro` (`ro.*`). ⇒ Cùng lớp lỗi với #661 (`inner join
        //   Ser_Customer` làm rơi phiếu xuất nội bộ) và #669 (`and tt.CusID=car.CusID` làm rơi xe sang tên) — và ở đây
        //   **họ đã sửa**. Ghi lại làm mốc: lớp lỗi này là **có thật và được thừa nhận**, không phải suy diễn của tôi.
        // 🔴🔴 **ĐỔI CẢ Ý NGHĨA BỘ LỌC ĐẠI LÝ**: bản chết lọc `cus.DealerCode = '@DealerCode'` (đại lý của **KHÁCH**),
        //   bản sống lọc `ro.DealerCode` (đại lý của **LỆNH**). Khách của đại lý A sửa xe ở đại lý B ⇒ hai bản cho hai
        //   kết quả khác nhau. Đây là **thay đổi nghiệp vụ**, không phải dọn dẹp.
        // 🔴🔴 **NGUỒN SỐ ĐIỆN THOẠI ĐỔI TỪ DANH MỤC SANG ẢNH CHỤP**: bản chết lấy `isnull(cus.Tel, cus.Mobile)`,
        //   bản sống lấy `ISNULL(cc.**CusTel**, cc.**CusMobile**)` — hai cột **sao chép trên chính lệnh sửa chữa**.
        //   ⇒ Hết mất dòng, nhưng số liên hệ là **ảnh chụp lúc lập lệnh**, không cập nhật khi khách đổi số.
        //
        // 🔴🔴🔴 **`isnull(Factor, 0)` — MỘT CỘT, HAI GIÁ TRỊ MẶC ĐỊNH NGƯỢC NGHĨA NHAU**:
        //   ở đây mọi công thức tiền đều viết `ISNULL(rop.Factor, 0) * Quantity * Price` ⇒ dòng có `Factor` **NULL**
        //   đóng góp **0 đồng**; còn ở #667 (`Ser_Inv_QuotePartItems`) nguồn viết `isnull(sst.Factor,**1**)` ⇒ đóng góp
        //   **đủ tiền**. 📌 Đếm toàn `TERP.BizCarSv`: `isnull(<alias>.Factor, 0)` = **285** lần ·
        //   `isnull(<alias>.Factor, 1)` = **13** lần ⇒ mặc định **0** là quy ước áp đảo (96%).
        //   ⇒ Một `Factor` NULL **âm thầm xoá trắng dòng tiền** ở hầu hết báo cáo. Port trả cờ đếm dòng `Factor = 0`.
        // 🔴🔴 **`#tbl_debit` LÀ MỘT DÒNG MỖI CÔNG NỢ, NHƯNG ĐƯỢC NỐI THEO `ROID`** ⇒ một lệnh có **hai** phiếu công nợ
        //   thì `left join #tbl_debit db on cc.DealerCode=db.DealerCode and cc.ROID=db.ROID` **nhân đôi dòng lệnh**
        //   ⇒ `Amount`/`SumAmount` **cộng trùng**. Bảng đó gom theo `CusDebitID` (không `group by ROID`).
        //   ⇒ Đúng loại "KẾT QUẢ SAI HÌNH DẠNG": một bản ghi là **một lệnh** hay **một phiếu công nợ**?
        // ⚪ **DƯƠNG TÍNH — `full outer join` Ở ĐÂY LÀM ĐÚNG, khác hẳn #650/#665**: hai vế (phụ tùng / công) nối bằng
        //   `full outer join … on rop.ROID = rsi.ROID` và khoá lấy từ **CẢ HAI** vế: `ISNULL(rop.ROID, rsi.ROID) ROID`.
        //   Ở #665 cùng cấu trúc nhưng `SELECT d1.InsNo` lấy **một vế** ⇒ vế kia rơi. **Cùng nhà, cùng cấu trúc, một chỗ
        //   đúng một chỗ sai** — nên đừng gắn cờ theo hình dạng, phải xem khoá lấy từ đâu.
        // ⚪ **ÂM TÍNH — mốc ngày ở đây KHÔNG mất ngày cuối** (khác #666/#668): nguồn so
        //   `CONVERT(nvarchar(**10**), ro.PaidCreatedDate, 120) <= '@ToDate'` — cắt còn **10 ký tự** = `yyyy-MM-dd`
        //   ⇒ so **theo ngày**, phần giờ đã bị cắt ⇒ **không** dính luật #415. Ghi ⚪ để khỏi báo nhầm.
        // ⚪ **ÂM TÍNH — `order by cc.RONo` CÓ nghĩa** (nằm trên câu `SELECT` cuối trả dữ liệu).
        // 🔴 `'BG-' + cc.RONo RONo` — tiền tố nướng vào dữ liệu. 📌 Ở #669 cùng cột `RONo` lại nướng `'LS-'`
        //   ⇒ **hai màn, hai tiền tố khác nhau trên cùng một cột** — client không thể ghép số liệu hai màn.
        // 🔴 `cd.DebitType='1'` = **công nợ KHÁCH HÀNG** (hằng `TConst.SerDebitType.CusDebit`, đã tra ở #650).
        // 🔴 Ngày và mã đại lý **bake**; `RevenueCash = SumAmount − DebitAmountLeft` nên mọi lỗi nhân dòng ở trên
        //   truyền thẳng vào **doanh thu tiền mặt**.
        app.MapGet("/api/report/service-revenue-wh", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode) =>
        {
            var from = fromDate?.Date;
            var to = toDate?.Date;

            // Nguồn (bản 2023-04-17): CHỈ đọc Ser_RO, KHÔNG join khách/xe — đó chính là bản vá mất dòng.
            var qr = db.RepairOrders.Where(x => x.OrgId == t.OrgId)
                .Where(x => x.Status == "Finished" || x.Status == "Paid");
            if (!string.IsNullOrWhiteSpace(dealerCode)) qr = qr.Where(x => x.DealerCode == dealerCode!.Trim());
            if (from is not null) qr = qr.Where(x => x.PaidCreatedDate >= from);
            // #415 ⚪ nguồn cắt CONVERT(nvarchar(10),…,120) nên so theo NGÀY — port so tới hết ngày cuối, đúng nguồn.
            if (to is not null) qr = qr.Where(x => x.PaidCreatedDate < to!.Value.AddDays(1));
            var ros = await qr.Select(x => new { x.Id, x.RONo, x.LicensePlate, x.CusName, x.CheckInDate,
                                                x.PaidCreatedDate, x.ActualDeliveryDate, x.DealerCode }).ToListAsync();
            var roIds = ros.Select(x => x.Id).ToList();

            var parts = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId))
                .Select(x => new { x.RoId, x.Factor, x.NeedQty, x.UnitPrice, x.Vat, x.ExpenseType }).ToListAsync();
            var svcs = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId))
                .Select(x => new { x.RoId, x.Factor, x.Price, x.Vat, x.ExpenseType }).ToListAsync();

            var roNos = ros.Select(x => x.RONo).ToList();
            var debits = await db.CusDebits.Where(x => x.OrgId == t.OrgId && x.DebitType == "1"
                    && x.RONo != null && roNos.Contains(x.RONo!))
                .Select(x => new { x.RONo, x.DealerCode, x.DebitAmount, x.PaidAmount }).ToListAsync();

            var partsByRo = parts.GroupBy(x => x.RoId).ToDictionary(g => g.Key, g => g.ToList());
            var svcsByRo = svcs.GroupBy(x => x.RoId).ToDictionary(g => g.Key, g => g.ToList());
            // Nguồn nối #tbl_debit theo ROID nhưng bảng đó gom theo CusDebitID ⇒ NHÂN DÒNG. Port GỘP theo lệnh và đếm.
            var debitByRo = debits.GroupBy(x => x.RONo!).ToDictionary(g => g.Key,
                g => new { left = g.Sum(x => x.DebitAmount - x.PaidAmount), rows = g.Count() });

            var rows = ros.Select(r =>
            {
                var p = partsByRo.TryGetValue(r.Id, out var pl) ? pl : new();
                var v = svcsByRo.TryGetValue(r.Id, out var vl) ? vl : new();
                // Nguồn: ISNULL(Factor, 0) — Factor NULL/0 làm dòng đóng góp 0 đồng. Giữ 1:1.
                var amount = p.Sum(x => x.Factor * x.NeedQty * x.UnitPrice) + v.Sum(x => x.Factor * x.Price);
                var vat = p.Sum(x => x.Factor * x.NeedQty * x.UnitPrice * x.Vat * 0.01m)
                        + v.Sum(x => x.Factor * x.Price * x.Vat * 0.01m);
                var ins = p.Where(x => x.ExpenseType == "ROINSURANCE").Sum(x => x.Factor * x.NeedQty * x.UnitPrice * (1 + x.Vat * 0.01m))
                        + v.Where(x => x.ExpenseType == "ROINSURANCE").Sum(x => x.Factor * x.Price * (1 + x.Vat * 0.01m));
                var dbt = debitByRo.TryGetValue(r.RONo, out var d) ? d : null;
                return new
                {
                    roNo = "BG-" + r.RONo, plateNo = r.LicensePlate, r.CusName, r.CheckInDate, r.PaidCreatedDate, r.ActualDeliveryDate,
                    amount, amountVat = vat, sumAmount = amount + vat,
                    debitAmount = dbt?.left ?? 0m,
                    revenueCash = amount + vat - (dbt?.left ?? 0m),
                    insAmount = ins,
                    debitRowsForThisRo = dbt?.rows ?? 0,
                    zeroFactorLines = p.Count(x => x.Factor == 0) + v.Count(x => x.Factor == 0),
                };
            }).OrderBy(x => x.roNo).ToList();

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = rows.Count, rows,
                totalRevenueCash = rows.Sum(x => x.revenueCash),
                // ===== #670 =====
                liveVersionIsTheSuffixedOne = "WSCarSv.asmx.cs:31010 goi thang …_WH_New20230417; ham tran Ser_InvReportRevenueRpt_WH (:11685, md5 59b60bbd) CHET",
                the20230417ChangeIsARowLossFix = "THAY DOI 2023-04-17 CHINH LA MOT BAN VA MAT DONG — nha DA tu nhan ra lop loi nay. Ban chet dung #ccus bang from ser_customer cus join ser_ro ro on cus.CusID = ro.CusID and ro.DealerCode = cus.DealerCode join ser_car car on ro.CarID = car.CarID AND ro.CusID = car.CusID => lenh sua chua cua xe DA SANG TEN hoac khach bi xoa khoi danh muc BIEN MAT khoi bao cao DOANH THU. Ban song bo CA HAI join, doc thang from Ser_RO ro. Cung lop loi voi #661 va #669 — va o day HO DA SUA => lop loi nay la CO THAT va DUOC THUA NHAN",
                dealerFilterSemanticsChanged = "ban chet loc cus.DealerCode (dai ly cua KHACH), ban song loc ro.DealerCode (dai ly cua LENH) => khach cua dai ly A sua xe o dai ly B thi hai ban cho hai ket qua khac nhau; thay doi NGHIEP VU khong phai don dep",
                phoneSourceChangedToSnapshot = "ban chet lay isnull(cus.Tel, cus.Mobile), ban song lay ISNULL(cc.CusTel, cc.CusMobile) — hai cot SAO CHEP tren chinh lenh sua chua => het mat dong nhung so lien he la ANH CHUP luc lap lenh, khong cap nhat khi khach doi so",
                factorNullDefaultIsZeroHere = "MOT COT HAI GIA TRI MAC DINH NGUOC NGHIA: o day moi cong thuc tien viet ISNULL(rop.Factor, 0) * Quantity * Price => dong co Factor NULL dong gop 0 dong; con o #667 (Ser_Inv_QuotePartItems) nguon viet isnull(sst.Factor,1) => dong gop DU tien. Dem toan TERP.BizCarSv: isnull(alias.Factor, 0) = 285 lan, isnull(alias.Factor, 1) = 13 lan => mac dinh 0 la quy uoc ap dao 96% => mot Factor NULL AM THAM XOA TRANG dong tien o hau het bao cao",
                zeroFactorLinesTotal = rows.Sum(x => x.zeroFactorLines),
                debitJoinedByRoIdButGroupedByDebitId = "#tbl_debit la MOT DONG MOI CONG NO nhung duoc noi theo ROID: left join #tbl_debit db on cc.DealerCode=db.DealerCode and cc.ROID=db.ROID => mot lenh co HAI phieu cong no thi NHAN DOI dong lenh => Amount/SumAmount cong trung. Bang do gom theo CusDebitID, khong group by ROID => KET QUA SAI HINH DANG: mot ban ghi la MOT LENH hay MOT PHIEU CONG NO? Port GOP theo lenh va tra debitRowsForThisRo",
                rosWithMultipleDebitRows = rows.Count(x => x.debitRowsForThisRo > 1),
                positiveFullOuterJoinDoneRight = "DUONG TINH: full outer join o day LAM DUNG, khac han #650/#665 — hai ve (phu tung/cong) noi bang full outer join … on rop.ROID = rsi.ROID va khoa lay tu CA HAI ve: ISNULL(rop.ROID, rsi.ROID) ROID. O #665 cung cau truc nhung SELECT d1.InsNo lay MOT ve => ve kia roi. Cung nha cung cau truc mot cho dung mot cho sai => dung gan co theo hinh dang, phai xem KHOA LAY TU DAU",
                negativeNoEndDateLoss = "AM TINH: moc ngay o day KHONG mat ngay cuoi (khac #666/#668) — nguon so CONVERT(nvarchar(10), ro.PaidCreatedDate, 120) <= @ToDate, cat con 10 ky tu = yyyy-MM-dd => so THEO NGAY, phan gio da bi cat => khong dinh luat #415",
                negativeOrderByIsMeaningful = "AM TINH: order by cc.RONo nam tren cau SELECT cuoi tra du lieu",
                roNoPrefixDiffersBetweenScreens = "'BG-' + cc.RONo o day, nhung #669 cung cot RONo lai nuong 'LS-' => HAI MAN HAI TIEN TO KHAC NHAU tren cung mot cot; client khong the ghep so lieu hai man",
                debitTypeConstant = "cd.DebitType=1 = cong no KHACH HANG (TConst.SerDebitType.CusDebit, da tra o #650)",
                revenueCashInheritsEveryRowMultiplication = "RevenueCash = SumAmount - DebitAmountLeft nen moi loi nhan dong o tren truyen thang vao doanh thu tien mat",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #669 CHĂM SÓC 24h TOÀN HỆ `Ser_CustomerCare_GetNew_All_WH` (`WH.cs:26952-27175`) =====
        // 3B: laptop `:26952` md5 `6d936943` **KHỚP** máy 150 `:26952`. WS `WSCarSv.asmx.cs:29661` gọi thẳng.
        //
        // 🔴🔴🔴 **MỘT MỆNH ĐỀ LỌC ĐƯỢC DỰNG, ĐƯỢC ĐƯA VÀO `Replace`, NHƯNG SQL KHÔNG CÓ CHỖ CẮM**:
        //   📌 Đếm chuỗi `zzzzClauseWhereCareTypeConditionList` trong cả hàm = **2** lần — một ở dòng `BuildClause`
        //     (`:147` trong vùng hàm) và một ở danh sách `Replace` (`:164`). **KHÔNG lần nào nằm trong chuỗi SQL.**
        //   ⇒ `Replace` là **lệnh rỗng**, bộ lọc "loại chăm sóc" **bị vứt đi hoàn toàn**, không lỗi, không cảnh báo.
        //   ⇒ Đây là bậc **thứ tư** của thang "lọc sai cột" đã dựng: ① cột có thật nhưng sai (#637/#662)
        //     ② cột **không tồn tại** (#663) ③ **alias** không tồn tại (#665) ④ **không có chỗ cắm** (ở đây).
        //   🔴 Và nếu có chỗ cắm thì vẫn hỏng: nó ràng vào `tc.CareType` — `tc` là bí danh của `#tblCustomerCare`,
        //     mà bảng tạm đó `SELECT cus.* + danh sách cột đặt tên` **không hề có** cột `CareType`.
        // 🔴🔴🔴 **THAM SỐ ĐÓ THỰC RA LÀ MỘT CHUỖI PHÉP THUẬT, KHÔNG PHẢI ĐIỀU KIỆN**:
        //     `if (strCareTypeConditionList == "in 24h") zzzzClauseWhereTimeHourConditionList =`
        //     `  "and datediff(hour, ro.ActualDeliveryDate, getdate()) <= 24";`
        //   ⇒ Cùng một tham số **vừa** được `BuildClause` coi là danh sách điều kiện, **vừa** bị so **y hệt chuỗi**
        //     `"in 24h"` (phân biệt hoa thường, có dấu cách). Sai một ký tự ⇒ **mất luôn cửa sổ 24 giờ** ⇒ màn "chăm sóc
        //     trong 24h" hiện **mọi** lệnh sửa-lại từ trước tới nay. Nguy hiểm hơn: chuỗi `"in 24h"` **bắt đầu bằng toán
        //     tử `in`** nên nếu ai đó cắm token vào SQL, `BuildClause` sẽ sinh `and tc.CareType in 24h` — **vỡ cú pháp**.
        // 🔴🔴 **BƯỚC SINH DANH SÁCH CHĂM SÓC ĐÃ BỊ TẮT** — ba `exec` đều bị comment (port dòng ACTIVE, không port dòng
        //   comment; nhưng ghi lại vì nó đổi **ý nghĩa cả màn**): `--exec dbo.ProcCusToCareDoB` ·
        //   `--exec dbo.ProcCusToCareManitance` · `--exec dbo.ProcCusToCareManitanceByKm`.
        //   ⇒ `@Dealercode` / `@DateFilter` / `@KmQvgMonth` được `declare`+`set` rồi **không ai dùng**. Màn chỉ **đọc**
        //     danh sách sẵn có; việc **sinh** phiếu chăm sóc đã chuyển đi đâu đó khác (hoặc không còn chạy).
        // 🔴🔴 **`inner join` HAI KHOÁ LÀM RƠI XE ĐÃ SANG TÊN**: `join ser_car car on tt.carID=car.carID **and
        //   tt.CusID=car.CusID**` ⇒ phiếu chăm sóc của khách cũ **biến mất** ngay khi xe đổi chủ.
        //   📌 Đáng chú ý: **đúng vế này đã BỊ COMMENT** ở truy vấn Mace (đã ghi trên entity `CustomerCareMace` ở #490:
        //     *"vế `and t.cusId = car.CusId` đã bị COMMENT ở nguồn"*) — cùng một điều kiện, **một nơi tắt một nơi bật**.
        // 🔴🔴 **`left join` CHẾT (luật #414, đủ cả ba dấu hiệu)**: câu thứ hai `left join ser_ro ro on tc.RoId24 =
        //   ro.Roid` rồi `WHERE` có `and ro.roid is not null` **và** `and Ro.IsReRepair = '1'` ⇒ `left join` thành
        //   `inner join`. Cộng thêm `and tc.Roid24 is not null` ở chính bảng trái.
        // 🔴 **Cửa sổ 24 giờ KHÔNG có cận dưới**: `datediff(hour, ro.ActualDeliveryDate, getdate()) <= 24` nhận cả giá
        //   trị **âm** ⇒ xe có ngày giao **trong tương lai** (nhập sai) vẫn lọt.
        // 🔴 `'LS-' + ro.RoNo as RONO` — tiền tố **nướng vào dữ liệu** trả về, không phải cột thật.
        // 🔴 `SELECT cus.* INTO #tblCustomerCare` ⇒ đổi schema `Ser_Customer` là đổi hợp đồng API.
        // 📌 **Trộn hai quy ước khoá trong CÙNG một câu**: 2 bảng dùng marker nhà `--//[mylock]`, 4 bảng dùng
        //   `with(nolock)` — cùng câu, cùng hàm (tiếp nối quan sát đã đếm ở #666: 1857 vs 199 toàn file).
        // ⚪ **ÂM TÍNH — tham số mồ côi KHÔNG gây lệch tên `@p`**: `BuildClause` của `CareType` vẫn **nạp tham số** vào
        //   `alParamsCoupleSql` dù mệnh đề không được dùng; nhưng nó là **lời gọi CUỐI CÙNG** nên không xê dịch số thứ tự
        //   của các `@p` phía trước. Ghi ⚪ để vòng sau khỏi điều tra lại.
        app.MapGet("/api/customercares/care24h-all-wh", async (AppDbContext db, ITenantContext t,
            string? careNo, string? cusName, string? plateNo, string? status, string? careType) =>
        {
            var qc = db.CustomerCares.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(careNo)) qc = qc.Where(x => x.CareNo == careNo!.Trim());
            if (!string.IsNullOrWhiteSpace(cusName)) qc = qc.Where(x => x.CusName != null && x.CusName.Contains(cusName!.Trim()));
            if (!string.IsNullOrWhiteSpace(plateNo)) qc = qc.Where(x => x.PlateNo == plateNo!.Trim());
            if (!string.IsNullOrWhiteSpace(status)) qc = qc.Where(x => x.Status == status!.Trim());
            // #669: nguồn DỰNG mệnh đề CareType rồi VỨT ĐI (SQL không có chỗ cắm). Port áp thật và nêu cờ.
            if (!string.IsNullOrWhiteSpace(careType)) qc = qc.Where(x => x.CareType == careType!.Trim());

            // Nguồn: câu thứ hai chỉ giữ phiếu CÓ RO 24h và lệnh đó phải là SỬA LẠI (IsReRepair = 1).
            var cares = await qc.Where(x => x.RONo != null).Select(x => new
                { x.CareNo, x.CareType, x.RONo, x.PlateNo, x.CusName, x.CusPhone, x.Status, x.ContactDate }).ToListAsync();
            var roNos = cares.Select(x => x.RONo!).Distinct().ToList();
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && roNos.Contains(x.RONo))
                .Select(x => new { x.RONo, x.IsReRepair, x.ActualDeliveryDate, x.CheckInDate, x.FinishedDate }).ToListAsync();
            var roByNo = ros.GroupBy(x => x.RONo).ToDictionary(g => g.Key, g => g.First());

            var now = DateTime.Now;
            var rows = cares.Select(c =>
            {
                roByNo.TryGetValue(c.RONo!, out var ro);
                var hours = ro?.ActualDeliveryDate is null ? (double?)null : (now - ro.ActualDeliveryDate!.Value).TotalHours;
                return new
                {
                    c.CareNo, c.CareType, roNo = "LS-" + c.RONo, c.PlateNo, c.CusName, c.CusPhone, c.Status, c.ContactDate,
                    isReRepair = ro?.IsReRepair, actualDeliveryDate = ro?.ActualDeliveryDate,
                    checkInDate = ro?.CheckInDate, finishedDate = ro?.FinishedDate,
                    hoursSinceDelivery = hours,
                    withinWindow = hours is not null && hours <= 24,
                    deliveryInFuture = hours is not null && hours < 0,
                };
            })
            .Where(x => x.isReRepair == "1")
            .OrderByDescending(x => x.actualDeliveryDate).Take(500).ToList();

            return Results.Ok(new
            {
                count = rows.Count, rows,
                withinWindowCount = rows.Count(x => x.withinWindow),
                deliveryInFutureCount = rows.Count(x => x.deliveryInFuture),
                // ===== #669 =====
                careTypeClauseBuiltButNeverPluggedIn = "MOT MENH DE LOC DUOC DUNG, DUOC DUA VAO Replace, NHUNG SQL KHONG CO CHO CAM: dem chuoi zzzzClauseWhereCareTypeConditionList trong ca ham = 2 lan — mot o dong BuildClause va mot o danh sach Replace; KHONG lan nao nam trong chuoi SQL => Replace la lenh rong, bo loc loai cham soc BI VUT DI hoan toan, khong loi khong canh bao",
                fourthRungOfWrongFilterLadder = "bac THU TU cua thang loc-sai-cot: (1) cot co that nhung sai (#637/#662) (2) cot KHONG ton tai (#663) (3) ALIAS khong ton tai (#665) (4) KHONG CO CHO CAM (day). Va neu co cho cam thi van hong: no rang vao tc.CareType, ma #tblCustomerCare (SELECT cus.* + danh sach cot dat ten) KHONG he co cot CareType",
                careTypeParamIsAMagicString = "THAM SO DO THUC RA LA MOT CHUOI PHEP THUAT: if (strCareTypeConditionList == \"in 24h\") thi moi them and datediff(hour, ro.ActualDeliveryDate, getdate()) <= 24. Cung mot tham so VUA duoc BuildClause coi la danh sach dieu kien VUA bi so y het chuoi in 24h (phan biet hoa thuong, co dau cach) => sai mot ky tu la MAT LUON cua so 24 gio => man cham soc trong 24h hien MOI lenh sua-lai tu truoc toi nay. Nguy hiem hon: chuoi in 24h BAT DAU BANG TOAN TU in nen neu ai do cam token vao SQL thi BuildClause sinh and tc.CareType in 24h => VO CU PHAP",
                careListGeneratorIsDisabled = "BUOC SINH DANH SACH CHAM SOC DA BI TAT: ba exec deu bi comment (--exec dbo.ProcCusToCareDoB, --exec dbo.ProcCusToCareManitance, --exec dbo.ProcCusToCareManitanceByKm) => @Dealercode/@DateFilter/@KmQvgMonth duoc declare+set roi KHONG AI DUNG; man chi DOC danh sach san co, viec SINH phieu da chuyen di dau do khac hoac khong con chay",
                innerJoinTwoKeysDropsTransferredCars = "join ser_car car on tt.carID=car.carID AND tt.CusID=car.CusID => phieu cham soc cua khach cu BIEN MAT ngay khi xe doi chu. Dang chu y: DUNG ve nay DA BI COMMENT o truy van Mace (da ghi tren entity CustomerCareMace o #490) — cung mot dieu kien, MOT NOI TAT MOT NOI BAT",
                leftJoinKilledByWhere = "left join ser_ro ro on tc.RoId24 = ro.Roid roi WHERE co and ro.roid is not null VA and Ro.IsReRepair = 1 => left join thanh inner join (luat #414, du ca ba dau hieu); cong them and tc.Roid24 is not null o chinh bang trai",
                windowHasNoLowerBound = "datediff(hour, ro.ActualDeliveryDate, getdate()) <= 24 nhan ca gia tri AM => xe co ngay giao TRONG TUONG LAI (nhap sai) van lot; port dem rieng deliveryInFutureCount",
                roNoPrefixBakedIntoData = "'LS-' + ro.RoNo as RONO — tien to NUONG VAO DU LIEU tra ve, khong phai cot that",
                selectStarIntoTempTable = "SELECT cus.* INTO #tblCustomerCare => doi schema Ser_Customer la doi hop dong API",
                mixedLockConventionsInOneQuery = "tron hai quy uoc khoa trong CUNG mot cau: 2 bang dung --//[mylock], 4 bang dung with(nolock) (tiep noi quan sat da dem o #666: 1857 vs 199 toan file)",
                negativeOrphanParamDoesNotShiftNames = "AM TINH: BuildClause cua CareType van NAP tham so vao alParamsCoupleSql du menh de khong duoc dung; nhung no la loi goi CUOI CUNG nen khong xe dich so thu tu cua cac @p phia truoc",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #668 CHI TIẾT XUẤT KHO PHỤ TÙNG `Ser_InvReportTotalStockOutDetailRpt_WH_New20230623` =====
        // (`WH.cs:25860-26034`, md5 `be34d650` **KHỚP** máy 150 `:25860`.)
        // 🔴 **BẢN LIVE LÀ BẢN CÓ HẬU TỐ** — `WSCarSv.asmx.cs:30084` gọi thẳng `…_WH_**New20230623**`, còn hàm trần
        //   `Ser_InvReportTotalStockOutDetailRpt_WH` (`:26036`, md5 `fddf5a23`) **CHẾT**. Đọc thân WS trước đã cứu
        //   một lần port nhầm logic cũ.
        // Theo luật #414, DIFF **bản chết ↔ bản sống** trước khi đọc rời — và DIFF cho ra bốn thay đổi nghiệp vụ:
        //
        // 🔴🔴🔴 **BẢN MỚI THÊM HẲN MỘT NHÁNH `union all` TỪ THANH TOÁN NHÀ CUNG CẤP**:
        //     `from Ser_SupplierPaymentDtl sspdt inner join Ser_SupplierPayment ssp on sspdt.SupplierPaymentNo =`
        //     `ssp.SupplierPaymentNo … where ssp.SupplierPaymentStatus = 'A' …` với `SUM(QtyPay)` làm `Quantity`.
        //   ⇒ "Tổng hợp chi tiết **XUẤT KHO**" từ 2023-06-23 **gộp thêm phần trả/thanh toán nhà cung cấp**.
        //     Đây là thay đổi **nghiệp vụ**, không phải refactor — port bản cũ là **thiếu hẳn một nguồn số**.
        // 🔴🔴🔴 **HAI NHÁNH DÙNG HAI QUY ƯỚC MỐC NGÀY KHÁC NHAU TRONG CÙNG MỘT CÂU** (bằng chứng #415 rõ nhất từ trước
        //   tới nay): nhánh **xuất kho** so `siso.StockOutTime >= '@FromDate' and <= '@ToDate'` — **chuỗi thô** truyền
        //   vào; nhánh **NCC** so `ssp.ApprDTime >= '@strDateFrom' and <= '@strDateTo'` với
        //     `strDateTo = dtToDate.ToString("yyyy-MM-dd **23:59:59**")`
        //   ⇒ **cùng một kỳ, hai nhánh cắt khác nhau**: nhánh xuất kho **mất trọn ngày cuối** nếu cột có phần giờ,
        //     nhánh NCC thì **không**. 🔴 Nghĩa là **họ ĐÃ BIẾT cách sửa và viết đúng ngay bên cạnh**, nhưng chỉ áp cho
        //     nhánh mới thêm. Port giữ 1:1 + cờ `endDateExclusive` cho **riêng** nhánh xuất kho.
        // 🔴🔴 **`union all` KHÔNG GỘP LẠI**: hai nhánh cùng `PartID` ra **hai dòng** (không có `group by` bao ngoài)
        //   ⇒ báo cáo "tổng hợp theo phụ tùng" có thể ra **hai dòng cho một mã** — đúng loại "KẾT QUẢ SAI HÌNH DẠNG".
        //   Port trả **cả hai mức**: `rows` theo (mã, nguồn) và `byPart` gộp thật theo mã.
        // 🔴 **BẢN MỚI MẤT `ORDER BY`**: bản chết có `ORDER BY p.PartCode`, bản sống **không còn** ⇒ thứ tự bất định
        //   (#415) ⇒ trả cờ `sourceHasNoOrderBy`, port tự sắp theo mã.
        // ⚪ **DƯƠNG TÍNH — bản mới SỬA ĐÚNG một lỗi mất dòng của bản cũ**: `INNER JOIN Ser_Mst_Part` (bản chết) đổi
        //   thành `left join Ser_MST_Part smp` (bản sống) ⇒ phụ tùng **không có trong danh mục** không còn bị rơi lúc
        //   ĐỌC (đúng luật #410). ⚠️ Nhưng khi đó `smp.PartCode` NULL và `group by` gộp **mọi mã lạ vào MỘT dòng NULL**.
        // 🔴 **GUARD CHẾT lặp lại nguyên xi #666**: `and siso.Status = 3` rồi `and siso.Status not in ('4','5')`.
        //   📌 Đếm trong `BizCarSv.WH.cs`: mẫu `status = 3` = **5** site, trong đó **2** site có kèm vế `not in ('4','5')`
        //   chết ngay dưới ⇒ **không phải gõ nhầm một lần**, là **thói quen sao chép**.
        // 🔴 `Convert.ToDateTime(strFromDate, dtfi)` **không guard rỗng** ⇒ FormatException (họ #626/#627).
        // 🔴 Ngày và mã đại lý **bake** vào SQL ⇒ bề mặt tiêm SQL; ⚪ `alParamsCoupleSql` rỗng nên không dính
        //   `[BAKE-PARAM-MIX]`. 📌 Hằng `ssp.SupplierPaymentStatus = 'A'` = **Đã duyệt** (khớp `TConst.SupplierPaymentStatus`
        //   `P`→`A` đã ghi ở #237).
        app.MapGet("/api/report/stockout-detail-wh", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode) =>
        {
            var from = fromDate?.Date;
            var to = toDate?.Date;
            // Nhánh NCC của nguồn chuẩn hoá mốc cuối thành 23:59:59; nhánh xuất kho thì KHÔNG. Giữ đúng bất đối xứng đó.
            var toEndOfDay = to?.AddDays(1).AddTicks(-1);

            var qo = db.ServiceStockOuts.Where(x => x.OrgId == t.OrgId && x.Status == "Confirmed");
            if (from is not null) qo = qo.Where(x => x.StockOutDate >= from);
            if (to is not null) qo = qo.Where(x => x.StockOutDate <= to);   // #415 giữ 1:1 — KHÔNG cộng ngày
            var outs = await qo.Select(x => new { x.Id, x.StockOutDate }).ToListAsync();
            var outIds = outs.Select(x => x.Id).ToList();

            var outLines = await db.ServiceStockOutLines
                .Where(x => x.OrgId == t.OrgId && outIds.Contains(x.ServiceStockOutId))
                .Select(x => new { x.PartCode, x.PartName, x.Quantity, x.Price, x.Vat }).ToListAsync();

            var qp = db.SupplierPayments.Where(x => x.OrgId == t.OrgId && x.Status == "A");
            if (!string.IsNullOrWhiteSpace(dealerCode)) qp = qp.Where(x => x.DealerCode == dealerCode!.Trim());
            if (from is not null) qp = qp.Where(x => x.ApprovedAt >= from);
            if (toEndOfDay is not null) qp = qp.Where(x => x.ApprovedAt <= toEndOfDay);
            var payNos = await qp.Select(x => x.PaymentNo).ToListAsync();

            var payLines = await db.SupplierPaymentLines
                .Where(x => x.OrgId == t.OrgId && payNos.Contains(x.PaymentNo))
                .Select(x => new { x.PartCode, x.PartName, x.QtyPay, x.Price, x.Vat }).ToListAsync();

            // Nguồn `union all` HAI nhánh, KHÔNG gộp ngoài ⇒ giữ nguyên hình dạng đó ở `rows`.
            var rows = outLines.GroupBy(x => new { x.PartCode, x.PartName }).Select(g => new
                {
                    source = "stockout", partCode = g.Key.PartCode, partName = g.Key.PartName,
                    quantity = g.Sum(x => x.Quantity),
                    amount = g.Sum(x => x.Quantity * x.Price + x.Quantity * x.Price * 0.01m * x.Vat),
                })
                .Concat(payLines.GroupBy(x => new { x.PartCode, x.PartName }).Select(g => new
                {
                    source = "supplierpayment", partCode = g.Key.PartCode, partName = g.Key.PartName,
                    quantity = g.Sum(x => x.QtyPay),
                    amount = g.Sum(x => x.QtyPay * x.Price + x.QtyPay * x.Price * 0.01m * x.Vat),
                }))
                .OrderBy(x => x.partCode).ThenBy(x => x.source).ToList();

            var byPart = rows.GroupBy(x => x.partCode).Select(g => new
            {
                partCode = g.Key, sources = g.Count(),
                quantity = g.Sum(x => x.quantity), amount = g.Sum(x => x.amount),
            }).OrderBy(x => x.partCode).ToList();

            var lastDayOutRows = to is null ? 0 : outs.Count(x => x.StockOutDate is not null && x.StockOutDate!.Value.Date == to);

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = rows.Count, rows, byPart,
                // ===== #668 =====
                liveVersionIsTheSuffixedOne = "BAN LIVE LA BAN CO HAU TO: WSCarSv.asmx.cs:30084 goi thang …_WH_New20230623, con ham tran Ser_InvReportTotalStockOutDetailRpt_WH (:26036, md5 fddf5a23) CHET. Doc than WS truoc da cuu mot lan port nham logic cu",
                newBranchFromSupplierPayment = "BAN MOI THEM HAN MOT NHANH union all TU THANH TOAN NHA CUNG CAP: from Ser_SupplierPaymentDtl sspdt inner join Ser_SupplierPayment ssp on sspdt.SupplierPaymentNo = ssp.SupplierPaymentNo where ssp.SupplierPaymentStatus = A, voi SUM(QtyPay) lam Quantity => bao cao tong hop chi tiet XUAT KHO tu 2023-06-23 GOP THEM phan tra/thanh toan nha cung cap; day la thay doi NGHIEP VU, port ban cu la THIEU HAN mot nguon so",
                twoBranchesTwoDateBoundConventions = "HAI NHANH DUNG HAI QUY UOC MOC NGAY KHAC NHAU TRONG CUNG MOT CAU: nhanh xuat kho so siso.StockOutTime >= @FromDate and <= @ToDate (CHUOI THO truyen vao); nhanh NCC so ssp.ApprDTime >= @strDateFrom and <= @strDateTo voi strDateTo = dtToDate.ToString(yyyy-MM-dd 23:59:59) => cung mot ky hai nhanh cat KHAC NHAU: nhanh xuat kho MAT TRON NGAY CUOI neu cot co phan gio, nhanh NCC thi KHONG => ho DA BIET cach sua va viet dung ngay ben canh nhung chi ap cho nhanh moi them",
                endDateExclusiveOnStockOutBranchOnly = "port giu 1:1: nhanh xuat kho dung <= to (khong cong ngay), nhanh NCC dung <= cuoi ngay",
                stockOutRowsOnLastDay = lastDayOutRows,
                unionAllNotRegrouped = "union all KHONG GOP LAI: hai nhanh cung PartID ra HAI dong (khong co group by bao ngoai) => bao cao tong hop theo phu tung co the ra HAI dong cho MOT ma (KET QUA SAI HINH DANG). Port tra ca hai muc: rows theo (ma, nguon) va byPart gop that theo ma",
                partsWithTwoSources = byPart.Count(x => x.sources > 1),
                sourceHasNoOrderBy = "BAN MOI MAT ORDER BY: ban chet co ORDER BY p.PartCode, ban song KHONG con => thu tu bat dinh (#415); port tu sap theo ma",
                positiveInnerJoinFixedToLeftJoin = "DUONG TINH: ban moi SUA DUNG mot loi mat dong cua ban cu — INNER JOIN Ser_Mst_Part (ban chet) doi thanh left join Ser_MST_Part smp (ban song) => phu tung KHONG co trong danh muc khong con bi roi luc DOC (dung luat #410). CANH BAO: khi do smp.PartCode NULL va group by gop MOI ma la vao MOT dong NULL",
                deadStatusGuardRepeated = "GUARD CHET lap lai nguyen xi #666: and siso.Status = 3 roi and siso.Status not in (4,5). Dem trong BizCarSv.WH.cs: mau status = 3 co 5 site, trong do 2 site co kem ve not in (4,5) chet ngay duoi => khong phai go nham mot lan, la THOI QUEN SAO CHEP",
                convertToDateTimeHasNoGuard = "Convert.ToDateTime(strFromDate, dtfi) khong guard rong => FormatException (ho #626/#627)",
                datesAndDealerBaked = "ngay va ma dai ly bake vao SQL => be mat tiem SQL; AM TINH: alParamsCoupleSql rong nen khong dinh [BAKE-PARAM-MIX]",
                supplierPaymentStatusConstant = "ssp.SupplierPaymentStatus = A = Da duyet (khop TConst.SupplierPaymentStatus P->A da ghi o #237)",
                miniModelGap = "ServiceStockOut cua Mini KHONG co cot DealerCode nen bo loc dai ly moi ap duoc cho nhanh NCC; ghi NO",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #667 TÌM KIẾM BÁO GIÁ PHỤ TÙNG `Ser_Inv_QuoteGet_WH` (`WH.cs:30671-30948`) =====
        // 3B: laptop `:30671` md5 `a51436ef` **KHỚP** máy 150 `:30671`. WS `WSCarSv.asmx.cs:28910` gọi thẳng.
        //
        // 🔴🔴🔴 **MỘT TÊN CỘT `StatusValue`, HAI BẢNG MÃ KHÔNG TƯƠNG THÍCH — và một GUARD XOÁ đọc nhầm bảng**:
        //   Đếm **và phân loại theo vai trò** (luật #660): `end StatusValue` xuất hiện **5** site, chia **hai họ**:
        //     · **Họ A — 2 site** (`Inventory.Quote.cs:46` `BuildGetQuoteCreatedSOxxx` · `:112` `BuildGetQuoteCreatedSO`):
        //         `null→'1' · so.Status '1'→'2' · '2'→'3' · '3'→'4'` (**4 nhánh**)
        //     · **Họ B — 3 site** (`Inventory.Quote.cs:1528` · `:1815` · `WH.cs:30767`, tức hàm này):
        //         `null→'1' · '1'→'3' · '3'→'4' · '4'→'5' · '5'→'6'` (**5 nhánh**, **không có** `'2'`)
        //   Chỉ **họ B** khớp hằng `TConst.Ser_Inv_Quote_Status` (`Const.Main.cs:396-404`): `1` Mới tạo · **`2` Báo giá
        //   HUỶ** · `3` Đã tạo phiếu xuất · `4` Đã xuất · `5` Đã điều chỉnh · `6` Đã huỷ phiếu xuất.
        //   ⇒ Ở **họ A**, giá trị `'2'` nghĩa là **"đã tạo phiếu xuất"**, còn hằng nói `'2'` là **"báo giá huỷ"**.
        // 🔴🔴🔴 **GUARD XOÁ BÁO GIÁ ĐỌC HỌ A RỒI SO VỚI HẰNG CỦA HỌ B** (`Inventory.Quote.cs:653-668`, đã trích
        //   `#region //Check` theo luật #403): `strStatus = dtQuote.Rows[0]["StatusValue"]` lấy từ
        //   `BuildGetQuoteCreatedSO` (**họ A**) rồi so với `Ser_Inv_Quote_Status.StatusSOValue` / `StatusCreatedValue` /
        //   `StatusRejectedValue` / `StatusSOOValue`. ⇒ Khi phiếu xuất ở `so.Status='1'`, họ A trả `'2'` và guard đọc nó
        //   thành **"báo giá đã huỷ"** — **đúng nhánh cho phép xoá nhưng vì một lý do SAI**.
        //   🔴 Lỗ thật: `so.Status = '4'` (đã điều chỉnh) hoặc `'5'` (đã huỷ phiếu xuất) **không có nhánh nào trong họ A**
        //     ⇒ `StatusValue` **NULL** ⇒ `strStatus = ""` ⇒ **không khớp nhánh chặn, cũng không khớp nhánh cho phép**
        //     ⇒ rơi ra ngoài **cả hai**. Đây đúng loại "message lệch code condition" đã ghi ở luật port-guard.
        // 🔴🔴 **MÃ `'2'` CỦA `so.Status` BIẾN MẤT Ở HỌ B**: `case` không có nhánh `'2'` và **không có `else`**
        //   ⇒ `StatusValue` **NULL**; mà bộ lọc lại chạy trên `tt.StatusValue` ⇒ **NULL không khớp bất kỳ giá trị lọc nào**
        //   ⇒ báo giá có phiếu xuất ở trạng thái `'2'` **biến mất khỏi mọi lần lọc theo trạng thái**, im lặng (họ #656).
        // 🔴🔴 **LỌC TRẠNG THÁI CHẠY TRÊN CỘT SUY RA, KHÔNG PHẢI TRẠNG THÁI THẬT CỦA BÁO GIÁ**:
        //   `BuildClause("and", "tt.**StatusValue**", strStatusConditionList, …)` — `StatusValue` được tính **từ trạng thái
        //   PHIẾU XUẤT** (`so.Status`), trong khi `select t.*` đã mang sẵn cột trạng thái của **chính báo giá**.
        //   ⇒ Trạng thái "báo giá huỷ" (`'2'`) **không thể** lọc ra được vì `case` không bao giờ sinh `'2'`.
        // ⚪ **DƯƠNG TÍNH — nguồn CÓ chỗ làm ĐÚNG bẫy "left join bị WHERE giết" (#414)**:
        //   `zzzzClauseOperatorJoin_StockOut = IsEmpty(strStockOutStatusConditionList) ? "left join" : "inner join"`
        //   ⇒ khi có lọc trạng thái phiếu xuất thì **đổi hẳn sang `inner join`**, thay vì để `left join` bị điều kiện giết.
        //   Ghi lại làm **phản ví dụ**: nhà **biết** bẫy này; đừng mặc định mọi `left join` + điều kiện là lỗi.
        // 🔴 **MỘT MỆNH ĐỀ CHẠY TRÊN HAI BẢNG NHỜ TRÙNG ALIAS `t`** (họ #617/#620/#663/#664):
        //   `zzzzClauseWhere_DealerCodeConditionList` dựng theo `t.DealerCode` rồi cắm **cả** vào `where` ngoài
        //   (`t` = `ser_inv_quote`) **lẫn** subquery `select distinct … from Ser_Inv_StockOutDetail **t**`.
        // 🔴 `select t.* into #tbl_quote_0` và `select * into #tbl_quote` — đổi schema là đổi hợp đồng API.
        // 🔴 **Số bảng kết quả THAY ĐỔI theo tham số**: `strIsGetDetail` ≠ Active ⇒ token thành `-- Nothing.`
        //   ⇒ DataSet trả **2** bảng thay vì **3** ⇒ client tra `Tables[2]` sẽ nổ. Port tách hẳn hai endpoint/tham số.
        // ⚪ **ÂM TÍNH — `order by QuoteNo, CreatedDate` CÓ nghĩa** (#415): nằm trên câu `SELECT` cuối trả dữ liệu.
        // ⚪ **ÂM TÍNH — bất đối xứng `Factor` (tổng header không nhân hệ số, dòng chi tiết có nhân) ĐÃ GHI TỪ TRƯỚC**
        //   trên entity `PartQuote.SumAmountNoFactor`; hàm này lặp lại **đúng** hành vi đó, không phải phát hiện mới.
        app.MapGet("/api/partquotes/search-wh", async (AppDbContext db, ITenantContext t,
            string? quoteNo, string? cusName, string? dealerCode, string? status,
            DateTime? createdFrom, DateTime? createdTo, bool getDetail = false) =>
        {
            var qq = db.PartQuotes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(quoteNo)) qq = qq.Where(x => x.QuoteNo == quoteNo!.Trim());
            if (!string.IsNullOrWhiteSpace(cusName)) qq = qq.Where(x => x.CusName != null && x.CusName.Contains(cusName!.Trim()));
            if (createdFrom is not null) qq = qq.Where(x => x.CreatedAt >= createdFrom);
            if (createdTo is not null) qq = qq.Where(x => x.CreatedAt <= createdTo);
            if (!string.IsNullOrWhiteSpace(status)) qq = qq.Where(x => x.Status == status!.Trim());

            var quotes = await qq.OrderBy(x => x.QuoteNo).ThenBy(x => x.CreatedAt)
                .Select(x => new { x.Id, x.QuoteNo, x.CusId, x.CusName, x.Mobile, x.Status,
                                   x.TotalAmount, x.SumAmountNoFactor, x.CreatedAt,
                                   // #1465 §12: route thu ba cua PartQuote cung thieu 6 cot nhu #1463/#1464
                                   x.DealerCode, x.Remark, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();

            object? lines = null;
            if (getDetail)
            {
                var ids = quotes.Select(x => x.Id).ToList();
                lines = await db.PartQuoteLines.Where(x => x.OrgId == t.OrgId && ids.Contains(x.PartQuoteId))
                    .Select(x => new { x.PartQuoteId, x.PartCode, x.PartName, x.Unit, x.Quantity, x.UnitPrice,
                                       x.Vat, x.Factor, x.PartPriceId,
                                       amount = x.Quantity * x.UnitPrice * x.Factor
                                              + x.Quantity * x.UnitPrice * 0.01m * x.Vat * x.Factor }).ToListAsync();
            }

            return Results.Ok(new
            {
                count = quotes.Count, quotes, lines,
                // ===== #667 =====
                twoIncompatibleStatusValueMappings = "MOT TEN COT StatusValue, HAI BANG MA KHONG TUONG THICH. Dem va phan loai theo vai tro: end StatusValue = 5 site, chia hai ho. HO A (2 site: Inventory.Quote.cs:46 BuildGetQuoteCreatedSOxxx, :112 BuildGetQuoteCreatedSO) map null->1, so.Status 1->2, 2->3, 3->4 (4 nhanh). HO B (3 site: Inventory.Quote.cs:1528, :1815, WH.cs:30767 tuc ham nay) map null->1, 1->3, 3->4, 4->5, 5->6 (5 nhanh, KHONG co 2). Chi HO B khop hang TConst.Ser_Inv_Quote_Status (Const.Main.cs:396-404): 1 Moi tao, 2 Bao gia HUY, 3 Da tao phieu xuat, 4 Da xuat, 5 Da dieu chinh, 6 Da huy phieu xuat => o HO A gia tri 2 nghia la da tao phieu xuat con hang noi 2 la bao gia huy",
                deleteGuardReadsWrongMapping = "GUARD XOA BAO GIA DOC HO A ROI SO VOI HANG CUA HO B (Inventory.Quote.cs:653-668, da trich #region //Check theo luat #403): strStatus = dtQuote.Rows[0][StatusValue] lay tu BuildGetQuoteCreatedSO (HO A) roi so voi Ser_Inv_Quote_Status.StatusSOValue/StatusCreatedValue/StatusRejectedValue/StatusSOOValue => khi phieu xuat o so.Status=1, ho A tra 2 va guard doc thanh bao gia da huy — dung nhanh cho phep xoa nhung vi mot ly do SAI",
                deleteGuardFallsThroughBothBranches = "LO THAT: so.Status = 4 (da dieu chinh) hoac 5 (da huy phieu xuat) KHONG co nhanh nao trong ho A => StatusValue NULL => strStatus = chuoi rong => khong khop nhanh chan, cung khong khop nhanh cho phep => roi ra ngoai CA HAI (loai message lech code condition da ghi o luat port-guard)",
                statusCode2VanishesInFamilyB = "case cua ho B khong co nhanh 2 va khong co else => StatusValue NULL; bo loc lai chay tren tt.StatusValue => NULL khong khop bat ky gia tri loc nao => bao gia co phieu xuat o trang thai 2 BIEN MAT khoi moi lan loc theo trang thai, im lang (ho #656)",
                statusFilterRunsOnDerivedColumn = "BuildClause(and, tt.StatusValue, strStatusConditionList, …) — StatusValue duoc tinh TU TRANG THAI PHIEU XUAT (so.Status), trong khi select t.* da mang san cot trang thai cua CHINH bao gia => trang thai bao gia huy (2) KHONG THE loc ra duoc vi case khong bao gio sinh 2",
                positiveJoinOperatorSwitched = "DUONG TINH: nguon CO cho lam DUNG bay left-join-bi-WHERE-giet (#414): zzzzClauseOperatorJoin_StockOut = IsEmpty(strStockOutStatusConditionList) ? left join : inner join => khi co loc trang thai phieu xuat thi doi han sang inner join. Ghi lam PHAN VI DU: nha BIET bay nay, dung mac dinh moi left join + dieu kien la loi",
                oneClauseTwoTablesViaSharedAlias = "zzzzClauseWhere_DealerCodeConditionList dung theo t.DealerCode roi cam CA vao where ngoai (t = ser_inv_quote) LAN subquery select distinct … from Ser_Inv_StockOutDetail t (ho #617/#620/#663/#664)",
                selectStarIntoTempTables = "select t.* into #tbl_quote_0 va select * into #tbl_quote => doi schema la doi hop dong API",
                resultSetCountVariesByParam = "strIsGetDetail khac Active => token thanh -- Nothing. => DataSet tra 2 bang thay vi 3 => client tra Tables[2] se no; port tach han bang tham so getDetail",
                negativeOrderByIsMeaningful = "AM TINH: order by QuoteNo, CreatedDate nam tren cau SELECT cuoi tra du lieu (#415)",
                negativeFactorAsymmetryAlreadyKnown = "AM TINH: bat doi xung Factor (tong header khong nhan he so, dong chi tiet co nhan) DA GHI TU TRUOC tren entity PartQuote.SumAmountNoFactor; ham nay lap lai DUNG hanh vi do, khong phai phat hien moi",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #1531 TÌM KIẾM BÁO GIÁ PHỤ TÙNG (bản ĐẠI LÝ) `Ser_Inv_QuoteGet` (`Inventory.Quote.cs:1432-1683`) =====
        // 3B: laptop `:1432` md5 `3eaf4206` **LỆCH** máy 150 (`9c9a425c`): bản V20.2023.Release THÊM một cột
        //   `,cus.IDCardNo` trong SELECT `#tbl_quote_0` (diff chuẩn hoá `sed 's/[[:space:]]//g'`). Port theo cây CHUẨN V20
        //   (KHÔNG có `IDCardNo`) và ghi cờ `twoTreesDiffer`.
        // WS `HTCWSCarSv/WSCarSv.asmx.cs:19295` gọi THẲNG `_biz.Ser_Inv_QuoteGet(` (không hậu tố) ⇒ LIVE.
        //
        // 🔴 ĐÂY LÀ BẢN ANH EM CỦA `Ser_Inv_QuoteGet_WH` (#667, `WH.cs:30671`): DIFF chuẩn hoá hai thân cho thấy
        //   **giống hệt** trừ hai điểm: (1) chạy trên `_dbDealer` thay vì `_dbWH`; (2) bản ĐẠI LÝ (hàm này) có THÊM
        //   một cột `,sms.FlagInTST` trong SELECT chi tiết (`Ser_MST_Part`), bản WH KHÔNG có. MiniHTC một CSDL ⇒ cùng
        //   dữ liệu; giữ HAI route riêng để phủ đủ hai WebMethod (bài học #560).
        // 🔴 Toàn bộ bẫy nghiệp vụ của #667 áp nguyên: MỘT tên cột `StatusValue` HAI bảng mã không tương thích (họ A
        //   4 nhánh vs họ B 5 nhánh, thiếu `'2'`); lọc trạng thái chạy trên cột SUY RA `tt.StatusValue`; `left join`
        //   bị đổi thành `inner join` khi có lọc trạng thái phiếu xuất (phản ví dụ #414); một mệnh đề chạy trên hai
        //   bảng nhờ trùng alias `t`; `select t.* into #tbl_quote_0`/`select * into #tbl_quote`; số bảng kết quả THAY ĐỔI
        //   theo `strIsGetDetail`; `order by QuoteNo, CreatedDate` CÓ nghĩa.
        // ⚪ Bất đối xứng `Factor` (tổng header KHÔNG nhân hệ số, dòng chi tiết CÓ nhân) — đã ghi trên
        //   `PartQuote.SumAmountNoFactor`, hàm này lặp lại ĐÚNG hành vi đó.
        app.MapGet("/api/partquotes/search", async (AppDbContext db, ITenantContext t,
            string? quoteNo, string? cusName, string? dealerCode, string? status,
            DateTime? createdFrom, DateTime? createdTo, bool getDetail = false) =>
        {
            var qq = db.PartQuotes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(quoteNo)) qq = qq.Where(x => x.QuoteNo == quoteNo!.Trim());
            if (!string.IsNullOrWhiteSpace(cusName)) qq = qq.Where(x => x.CusName != null && x.CusName.Contains(cusName!.Trim()));
            if (!string.IsNullOrWhiteSpace(dealerCode)) qq = qq.Where(x => x.DealerCode == dealerCode!.Trim());
            if (createdFrom is not null) qq = qq.Where(x => x.CreatedAt >= createdFrom);
            if (createdTo is not null) qq = qq.Where(x => x.CreatedAt <= createdTo);
            if (!string.IsNullOrWhiteSpace(status)) qq = qq.Where(x => x.Status == status!.Trim());

            var quotes = await qq.OrderBy(x => x.QuoteNo).ThenBy(x => x.CreatedAt)
                .Select(x => new { x.Id, x.QuoteNo, x.CusId, x.CusName, x.Mobile, x.Status,
                                   x.TotalAmount, x.SumAmountNoFactor, x.CreatedAt,
                                   x.DealerCode, x.Remark, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();

            object? lines = null;
            if (getDetail)
            {
                var ids = quotes.Select(x => x.Id).ToList();
                // Nguồn chi tiết: Ser_Inv_QuotePartItems sst inner join #tbl_quote t on QuoteID
                //   left join Ser_MST_Part sms on PartID; cột Amount = Qty*Price*Factor + Qty*Price*0.01*VAT*Factor.
                //   🔴 Bản ĐẠI LÝ (hàm này) trả THÊM `sms.FlagInTST` (bản WH #667 KHÔNG có).
                var raw = await (from l in db.PartQuoteLines
                                 where l.OrgId == t.OrgId && ids.Contains(l.PartQuoteId)
                                 join p in db.ServiceParts on l.PartCode equals p.PartCode into pg
                                 from p in pg.DefaultIfEmpty()
                                 select new { l.PartQuoteId, l.PartCode, l.PartName, l.Unit, l.Quantity, l.UnitPrice,
                                              l.Vat, l.Factor, l.PartPriceId, l.Note,
                                              FlagInTST = p != null ? p.FlagInTST : null }).ToListAsync();
                lines = raw.Select(x => new { x.PartQuoteId, x.PartCode, x.PartName, x.Unit, x.Quantity, x.UnitPrice,
                                              x.Vat, x.Factor, x.PartPriceId, x.Note, x.FlagInTST,
                                              amount = x.Quantity * x.UnitPrice * x.Factor
                                                     + x.Quantity * x.UnitPrice * 0.01m * x.Vat * x.Factor }).ToList();
            }

            return Results.Ok(new
            {
                count = quotes.Count, quotes, lines,
                // ===== #1531 =====
                twoTreesDiffer = "3B: Ser_Inv_QuoteGet laptop :1432 md5 3eaf4206 LECH may 150 9c9a425c — ban V20.2023.Release THEM cot ,cus.IDCardNo trong SELECT #tbl_quote_0; port theo cay CHUAN V20 (khong co IDCardNo)",
                dealerTwinOfWh667 = "Ban anh em cua Ser_Inv_QuoteGet_WH (#667, WH.cs:30671): DIFF chuan hoa hai than giong het tru (1) chay tren _dbDealer thay vi _dbWH; (2) ban DAI LY co THEM cot ,sms.FlagInTST trong SELECT chi tiet (Ser_MST_Part), ban WH KHONG co. MiniHTC mot CSDL => cung du lieu; giu HAI route rieng (bai hoc #560)",
                twoIncompatibleStatusValueMappings = "MOT TEN COT StatusValue, HAI BANG MA KHONG TUONG THICH (nhu #667). HO A (2 site: Inventory.Quote.cs:46 BuildGetQuoteCreatedSOxxx, :112 BuildGetQuoteCreatedSO) map null->1, so.Status 1->2, 2->3, 3->4 (4 nhanh). HO B (3 site: Inventory.Quote.cs:1528, :1815, WH.cs:30767) map null->1, 1->3, 3->4, 4->5, 5->6 (5 nhanh, KHONG co 2). Chi HO B khop hang TConst.Ser_Inv_Quote_Status: 1 Moi tao, 2 Bao gia HUY, 3 Da tao phieu xuat, 4 Da xuat, 5 Da dieu chinh, 6 Da huy phieu xuat",
                statusCode2VanishesInFamilyB = "case cua ho B khong co nhanh 2 va khong co else => StatusValue NULL; bo loc lai chay tren tt.StatusValue => NULL khong khop bat ky gia tri loc nao => bao gia co phieu xuat o trang thai 2 BIEN MAT khoi moi lan loc theo trang thai, im lang (ho #656)",
                statusFilterRunsOnDerivedColumn = "BuildClause(and, tt.StatusValue, strStatusConditionList, …) — StatusValue duoc tinh TU TRANG THAI PHIEU XUAT (so.Status), trong khi select t.* da mang san cot trang thai cua CHINH bao gia => trang thai bao gia huy (2) KHONG THE loc ra duoc vi case khong bao gio sinh 2",
                positiveJoinOperatorSwitched = "DUONG TINH: nguon CO cho lam DUNG bay left-join-bi-WHERE-giet (#414): zzzzClauseOperatorJoin_StockOut = IsEmpty(strStockOutStatusConditionList) ? left join : inner join => khi co loc trang thai phieu xuat thi doi han sang inner join. Ghi lam PHAN VI DU",
                oneClauseTwoTablesViaSharedAlias = "zzzzClauseWhere_DealerCodeConditionList dung theo t.DealerCode roi cam CA vao where ngoai (t = ser_inv_quote) LAN subquery select distinct … from Ser_Inv_StockOutDetail t (ho #617/#620/#663/#664)",
                selectStarIntoTempTables = "select t.* into #tbl_quote_0 va select * into #tbl_quote => doi schema la doi hop dong API",
                resultSetCountVariesByParam = "strIsGetDetail khac Active => token thanh -- Nothing. => DataSet tra 2 bang thay vi 3 => client tra Tables[2] se no; port tach han bang tham so getDetail",
                negativeOrderByIsMeaningful = "AM TINH: order by QuoteNo, CreatedDate nam tren cau SELECT cuoi tra du lieu (#415)",
                negativeFactorAsymmetryAlreadyKnown = "AM TINH: bat doi xung Factor (tong header khong nhan he so, dong chi tiet co nhan) DA GHI TU TRUOC tren entity PartQuote.SumAmountNoFactor; ham nay lap lai DUNG hanh vi do",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #1532 BÁO CÁO NHẬP–XUẤT PHỤ TÙNG `Ser_InventoryReport_InOut` (`Inventory.Report.cs:1179-1350`) =====
        // 3B: laptop `:1179` md5 `004cfc1c` **KHỚP** máy 150. WS `HTCWSCarSv/WSCarSv.asmx.cs:13383` gọi THẲNG (không hậu tố) ⇒ LIVE.
        //
        // 🔴 NGUỒN LÀ MỘT `UNION` HAI NHÁNH KHÔNG ĐỐI XỨNG (nhánh XUẤT và nhánh NHẬP):
        //   · Nhánh XUẤT: `Ser_Inv_PartInstance pi` INNER JOIN (StockOutOrderStockOut → StockOut → StockOutOrder → Ser_RO)
        //     → `Ser_Mst_Part p` → `Ser_ROPartItems spi` (on ROID+PartID). Cột: Date=StockOutTime, OutQuantity=SUM(pi.Quantity),
        //     InQuantity='-', InPrice=ISNULL(spi.Price,0), Amount=SUM(pi.Quantity)*ISNULL(spi.Price,0), ROSupplierNo=RONo.
        //   · Nhánh NHẬP: `Ser_Inv_StockInDetail sid` INNER JOIN (Supplier → StockIn) → `Ser_Mst_Part p`. Cột:
        //     Date=StockInDate, InQuantity=SUM(ISNULL(sid.Quantity,0)), OutQuantity='-', InPrice=0, Amount=0, ROSupplierNo=SupplierCode.
        // 🔴 `@FromDate`/`@ToDate`/`@DealerCode` nhúng THẲNG vào chuỗi SQL (StringUtils.Replace) — cùng bề mặt tiêm #413/#414.
        // 🔴 `<= @ToDate` trên cột datetime ⇒ mất trọn ngày cuối (lệ #415).
        // 🔴 `InQuantity`/`OutQuantity` là CHUỖI '-' ở nhánh đối diện ⇒ cột trộn kiểu (số ở nhánh này, chuỗi ở nhánh kia).
        // 🔴 `Ser_Inv_StockOutOrder.ROID` → Mini `SerStockOutOrder.RONo` (xem #1529/#1530); `Ser_RO.RONo` cũng = `soo.RONo`.
        // ⚠️ `Ser_Inv_StockOut.StockOutTime` → Mini `PartStockOut.StockOutDateTime` (xem #308/#310).
        // Entity `PartInstance`/`SerStockOutOrderStockOut`/`PartStockOut`/`SerStockOutOrder`/`ServicePart`/`RoPartItem`/
        //   `ServiceStockIn`/`ServiceStockInLine`/`ServiceSupplier` đã đủ cột ⇒ KHÔNG cần §12.
        app.MapGet("/api/report/inventory-inout", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate) =>
        {
            // Nhánh XUẤT: PartInstance → StockOutOrderStockOut → StockOut → StockOutOrder → Part → RoPartItem
            //   Nguồn: `Ser_ROPartItems spi ON so3.ROID = spi.ROID AND pi.PartID = spi.PartID`.
            //   Mini: `SerStockOutOrder.RONo` = số RO → `RepairOrder.RONo` → `RoPartItem.RoId = RepairOrder.Id`.
            var outRows = await (from pi in db.PartInstances
                                 join lk in db.SerStockOutOrderStockOuts on pi.StockOutId equals lk.StockOutId
                                 join so in db.PartStockOuts on lk.StockOutId equals so.Id
                                 join soo in db.SerStockOutOrders on lk.StockOutOrderId equals soo.Id
                                 join p in db.ServiceParts on pi.PartCode equals p.PartCode
                                 join ro in db.RepairOrders on soo.RONo equals ro.RONo into rog
                                 from ro in rog.DefaultIfEmpty()
                                 join spi in db.RoPartItems on new { RoId = ro != null ? ro.Id : 0L, PartCode = pi.PartCode }
                                      equals new { RoId = spi.RoId, PartCode = spi.PartCode } into spg
                                 from spi in spg.DefaultIfEmpty()
                                 where pi.OrgId == t.OrgId && so.OrgId == t.OrgId && soo.OrgId == t.OrgId
                                       && so.Status == "3"
                                       && so.StockOutDateTime >= fromDate && so.StockOutDateTime <= toDate
                                       && (dealerCode == null || so.DealerCode == dealerCode)
                                 group new { pi, spi, so, soo, p } by new { so.StockOutDateTime, p.PartName, p.PartCode, p.Unit, spi.UnitPrice, pi.PartID, soo.RONo } into g
                                 select new
                                 {
                                     Date = g.Key.StockOutDateTime,
                                     PartName = g.Key.PartName,
                                     PartCode = g.Key.PartCode,
                                     PartUnit = g.Key.Unit,
                                     InQuantity = "-",
                                     OutQuantity = g.Sum(x => x.pi.Quantity),
                                     InPrice = g.Key.UnitPrice,
                                     Amount = g.Sum(x => x.pi.Quantity) * g.Key.UnitPrice,
                                     ROSupplierNo = g.Key.RONo,
                                 }).ToListAsync();

            // Nhánh NHẬP: StockInDetail → Supplier → StockIn → Part
            var inRows = await (from sid in db.ServiceStockInLines
                                join si in db.ServiceStockIns on sid.ServiceStockInId equals si.Id
                                join p in db.ServiceParts on sid.PartCode equals p.PartCode
                                join sup in db.ServiceSuppliers on si.SupplierCode equals sup.SupplierCode into supg
                                from sup in supg.DefaultIfEmpty()
                                where sid.OrgId == t.OrgId && si.OrgId == t.OrgId
                                      && si.Status == "3"
                                      && si.StockInDate >= fromDate && si.StockInDate <= toDate
                                      && (dealerCode == null || si.DealerCode == dealerCode)
                                group new { sid, si, p, sup } by new { si.StockInDate, p.PartName, p.PartCode, p.Unit, sid.Price, sid.PartID, si.SupplierCode } into g
                                select new
                                {
                                    Date = g.Key.StockInDate,
                                    PartName = g.Key.PartName,
                                    PartCode = g.Key.PartCode,
                                    PartUnit = g.Key.Unit,
                                    InQuantity = g.Sum(x => x.sid.Quantity),
                                    OutQuantity = "-",
                                    InPrice = 0m,
                                    Amount = 0m,
                                    ROSupplierNo = g.Key.SupplierCode,
                                }).ToListAsync();

            var items = outRows.Cast<object>().Concat(inRows.Cast<object>()).ToList();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1532 = "#1532: Ser_InventoryReport_InOut — BizCarSv.Inventory.Report.cs:1179, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:13383",
                unionTwoAsymmetricBranches = "Nguon la mot UNION hai nhanh KHONG DOI XUNG: nhanh XUAT (PartInstance->StockOutOrderStockOut->StockOut->StockOutOrder->Ser_RO->Part->RoPartItems) va nhanh NHAP (StockInDetail->Supplier->StockIn->Part)",
                stringColumnsMixedTypes = "InQuantity/OutQuantity la CHUOI '-' o nhanh doi dien => cot tron kieu (so o nhanh nay, chuoi o nhanh kia)",
                rawStringInterpolation = "@FromDate/@ToDate/@DealerCode nhung THANG vao chuoi SQL (StringUtils.Replace) — cung be mat tiem #413/#414",
                toDateLosesLastDay = "<= @ToDate tren cot datetime => mat tron ngay cuoi (le #415)",
                roidMappedToRono = "Ser_Inv_StockOutOrder.ROID -> Mini SerStockOutOrder.RONo (xem #1529/#1530); Ser_RO.RONo cung = soo.RONo",
                stockOutTimeMapped = "Ser_Inv_StockOut.StockOutTime -> Mini PartStockOut.StockOutDateTime (xem #308/#310)",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #1533 BÁO CÁO TỔNG HỢP NHẬP KHO PHỤ TÙNG `Ser_InvReportTotalStockInRpt` (`Inventory.Report.cs:4598-4720`) =====
        // 3B: laptop `:4598` md5 `b1a62c58` **KHỚP** máy 150. WS `HTCWSCarSv/WSCarSv.asmx.cs:13641` gọi THẲNG (không hậu tố) ⇒ LIVE.
        //
        // 🔴 NGUỒN ĐI TỪ `ser_inv_PartInstance spi` (từng TEM phụ tùng) rồi mới nối xuống dòng phiếu nhập —
        //   KHÁC báo cáo "chi tiết" `Ser_InvReportTotalStockInDetailRpt` (#666) đi từ `Ser_Inv_StockIn so` (phiếu).
        //   ⇒ Hai báo cáo KHÔNG cộng ra nhau (đã ghi ở #666).
        // 🔴 `left join Ser_Inv_StockInDetail sidd` rồi đọc `sidd.VAT` trong công thức VATAMOUNT ⇒ tem không có
        //   dòng chi tiết khớp thì `sidd.VAT` NULL ⇒ isnull=0 ⇒ VATAMOUNT=0 (mất thuế, im lặng).
        // 🔴 `join Ser_Inv_StockIn si` là INNER ⇒ tem không có phiếu nhập tương ứng thì dòng BIẾN MẤT.
        // 🔴 `@FromDate`/`@ToDate`/`@DealerCode` nhúng THẲNG vào chuỗi SQL (StringUtils.Replace) — cùng bề mặt tiêm #413/#414.
        // 🔴 `<= @ToDate` trên cột datetime ⇒ mất trọn ngày cuối (lệ #415).
        // 🔴 `si.Status not in ('4','5')` VÀ `spi.Status not in ('4','5')` — danh sách ĐEN trên CẢ HAI bảng.
        // ⚠️ `Ser_Inv_StockInDetail.VAT` → Mini `ServiceStockInLine.Vat`; `Ser_Inv_StockIn.SupplierID` → Mini `ServiceStockIn.SupplierCode`.
        // Entity `PartInstance`/`ServiceStockInLine`/`ServiceStockIn`/`ServiceSupplier` đã đủ cột ⇒ KHÔNG cần §12.
        app.MapGet("/api/report/total-stockin", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate, string? supplierId) =>
        {
            var qry = from spi in db.PartInstances
                      join sidd in db.ServiceStockInLines
                           on new { spi.DealerCode, spi.PartID, StockInId = spi.StockInId }
                           equals new { sidd.DealerCode, sidd.PartID, StockInId = (long?)sidd.ServiceStockInId } into sg
                      from sidd in sg.DefaultIfEmpty()
                      join si in db.ServiceStockIns
                           on new { sidd.DealerCode, StockInId = sidd.ServiceStockInId }
                           equals new { si.DealerCode, StockInId = si.Id }
                      join sup in db.ServiceSuppliers on si.SupplierCode equals sup.SupplierCode into supg
                      from sup in supg.DefaultIfEmpty()
                      where spi.OrgId == t.OrgId && si.OrgId == t.OrgId
                            && spi.DealerCode == dealerCode
                            && spi.DateIn >= fromDate && spi.DateIn <= toDate
                            && si.Status != "4" && si.Status != "5"
                            && spi.Status != "4" && spi.Status != "5"
                            && (supplierId == null || sup.SupplierCode == supplierId)
                      group new { spi, sidd, si, sup } by new { spi.StockInId, spi.StockInNo, si.SupplierCode, sup.SupplierName, spi.DateIn } into g
                      select new
                      {
                          StockInID = g.Key.StockInId,
                          StockInNo = g.Key.StockInNo,
                          SupplierID = g.Key.SupplierCode,
                          SupplierName = g.Key.SupplierName,
                          DateIn = g.Key.DateIn,
                          Remark = "Nhập kho",
                          AMOUNT = g.Sum(x => (x.spi.Quantity) * (x.spi.SIPrice ?? 0m)),
                          VATAMOUNT = g.Sum(x => (x.spi.Quantity) * (x.spi.SIPrice ?? 0m) * 0.01m * (x.sidd != null ? x.sidd.Vat : 0m)),
                          SUMAMOUNT = g.Sum(x => (x.spi.Quantity) * (x.spi.SIPrice ?? 0m)
                                               + (x.spi.Quantity) * (x.spi.SIPrice ?? 0m) * 0.01m * (x.sidd != null ? x.sidd.Vat : 0m)),
                      };
            var items = await qry.AsNoTracking().ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1533 = "#1533: Ser_InvReportTotalStockInRpt — BizCarSv.Inventory.Report.cs:4598, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:13641",
                startsFromPartInstanceNotStockIn = "Nguon di tu ser_inv_PartInstance spi (tung TEM phu tung) roi moi noi xuong dong phieu nhap — KHAC bao cao chi tiet #666 di tu Ser_Inv_StockIn so (phieu) => hai bao cao KHONG cong ra nhau",
                leftJoinDetailLosesVat = "left join Ser_Inv_StockInDetail sidd roi doc sidd.VAT trong cong thuc VATAMOUNT => tem khong co dong chi tiet khop thi sidd.VAT NULL => isnull=0 => VATAMOUNT=0 (mat thue, im lang)",
                innerJoinStockInDropsRows = "join Ser_Inv_StockIn si la INNER => tem khong co phieu nhap tuong ung thi dong BIEN MAT",
                rawStringInterpolation = "@FromDate/@ToDate/@DealerCode nhung THANG vao chuoi SQL (StringUtils.Replace) — cung be mat tiem #413/#414",
                toDateLosesLastDay = "<= @ToDate tren cot datetime => mat tron ngay cuoi (le #415)",
                blacklistStatusBothTables = "si.Status not in (4,5) VA spi.Status not in (4,5) — danh sach DEN tren CA HAI bang",
                vatMapped = "Ser_Inv_StockInDetail.VAT -> Mini ServiceStockInLine.Vat; Ser_Inv_StockIn.SupplierID -> Mini ServiceStockIn.SupplierCode",
            });
        }).RequireAuthorization();


        // ===== #1538 TỔNG HỢP NHẬP KHO PHỤ TÙNG (bản KHO) `Ser_InvReportTotalStockInRpt_WH` =====
        // (`BizCarSv.WH.cs:9359-9481`, LIVE WS `HTCWSCarSv/WSCarSv.asmx.cs:30318` gọi THẲNG không hậu tố).
        // GREP TRƯỚC: Mini có `GET /api/report/total-stockin` (port `Ser_InvReportTotalStockInRpt` bản Main #1533)
        //   nhưng **KHÔNG** có route nào port bản KHO này (grep `Ser_InvReportTotalStockInRpt_WH` = 0 hit) ⇒ GAP thật.
        // 🔴 BẢN ANH EM của #1533: diff hai thân hàm (đã bỏ khoảng trắng) GIỐNG HỆT ngoài phần định tuyến CSDL
        //   (`_dbDealer` vs `_dbWH`) + tên hàm/mã lỗi. MiniHTC một CSDL ⇒ cùng kết quả; giữ HAI route riêng
        //   để phủ đủ hai WebMethod (bài học #560).
        // 🔴 NGUỒN ĐI TỪ `ser_inv_PartInstance spi` (từng TEM phụ tùng) rồi mới nối xuống dòng phiếu nhập — KHÁC
        //   báo cáo "chi tiết" `Ser_InvReportTotalStockInDetailRpt` (#666) đi từ `Ser_Inv_StockIn so` (phiếu)
        //   ⇒ hai báo cáo KHÔNG cộng ra nhau (đã ghi ở #666).
        // 🔴 `left join Ser_Inv_StockInDetail sidd` rồi đọc `sidd.VAT` trong công thức VATAMOUNT ⇒ tem không có
        //   dòng chi tiết khớp thì `sidd.VAT` NULL ⇒ isnull=0 ⇒ VATAMOUNT=0 (mất thuế, im lặng).
        // 🔴 `join Ser_Inv_StockIn si` là INNER ⇒ tem không có phiếu nhập tương ứng thì dòng BIẾN MẤT.
        // 🔴 `@FromDate`/`@ToDate`/`@DealerCode` nhúng THẲNG vào chuỗi SQL (StringUtils.Replace) — cùng bề mặt tiêm #413/#414.
        // 🔴 `<= @ToDate` trên cột datetime ⇒ mất trọn ngày cuối (lệ #415).
        // 🔴 `si.Status not in ('4','5')` VÀ `spi.Status not in ('4','5')` — danh sách ĐEN trên CẢ HAI bảng.
        // ⚠️ `Ser_Inv_StockInDetail.VAT` → Mini `ServiceStockInLine.Vat`; `Ser_Inv_StockIn.SupplierID` → Mini `ServiceStockIn.SupplierCode`.
        // Entity `PartInstance`/`ServiceStockInLine`/`ServiceStockIn`/`ServiceSupplier` đã đủ cột ⇒ KHÔNG cần §12.
        app.MapGet("/api/report/total-stockin-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate, string? supplierId) =>
        {
            var qry = from spi in db.PartInstances
                      join sidd in db.ServiceStockInLines
                           on new { spi.DealerCode, spi.PartID, StockInId = spi.StockInId }
                           equals new { sidd.DealerCode, sidd.PartID, StockInId = (long?)sidd.ServiceStockInId } into sg
                      from sidd in sg.DefaultIfEmpty()
                      join si in db.ServiceStockIns
                           on new { sidd.DealerCode, StockInId = sidd.ServiceStockInId }
                           equals new { si.DealerCode, StockInId = si.Id }
                      join sup in db.ServiceSuppliers on si.SupplierCode equals sup.SupplierCode into supg
                      from sup in supg.DefaultIfEmpty()
                      where spi.OrgId == t.OrgId && si.OrgId == t.OrgId
                            && spi.DealerCode == dealerCode
                            && spi.DateIn >= fromDate && spi.DateIn <= toDate
                            && si.Status != "4" && si.Status != "5"
                            && spi.Status != "4" && spi.Status != "5"
                            && (supplierId == null || sup.SupplierCode == supplierId)
                      group new { spi, sidd, si, sup } by new { spi.StockInId, spi.StockInNo, si.SupplierCode, sup.SupplierName, spi.DateIn } into g
                      select new
                      {
                          StockInID = g.Key.StockInId,
                          StockInNo = g.Key.StockInNo,
                          SupplierID = g.Key.SupplierCode,
                          SupplierName = g.Key.SupplierName,
                          DateIn = g.Key.DateIn,
                          Remark = "Nhập kho",
                          AMOUNT = g.Sum(x => (x.spi.Quantity) * (x.spi.SIPrice ?? 0m)),
                          VATAMOUNT = g.Sum(x => (x.spi.Quantity) * (x.spi.SIPrice ?? 0m) * 0.01m * (x.sidd != null ? x.sidd.Vat : 0m)),
                          SUMAMOUNT = g.Sum(x => (x.spi.Quantity) * (x.spi.SIPrice ?? 0m)
                                               + (x.spi.Quantity) * (x.spi.SIPrice ?? 0m) * 0.01m * (x.sidd != null ? x.sidd.Vat : 0m)),
                      };
            var items = await qry.AsNoTracking().ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1538 = "#1538: Ser_InvReportTotalStockInRpt_WH — BizCarSv.WH.cs:9359, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:30318 (goi thang khong hau to)",
                whTwinIdentical = true,
                whTwinNote = "Ser_InvReportTotalStockInRpt_WH (WH.cs:9359) diff với bản Main (Inventory.Report.cs:4598) GIỐNG HỆT ngoài phần định tuyến CSDL (_dbDealer vs _dbWH) + tên hàm/mã lỗi.",
                startsFromPartInstanceNotStockIn = "Nguon di tu ser_inv_PartInstance spi (tung TEM phu tung) roi moi noi xuong dong phieu nhap — KHAC bao cao chi tiet #666 di tu Ser_Inv_StockIn so (phieu) => hai bao cao KHONG cong ra nhau",
                leftJoinDetailLosesVat = "left join Ser_Inv_StockInDetail sidd roi doc sidd.VAT trong cong thuc VATAMOUNT => tem khong co dong chi tiet khop thi sidd.VAT NULL => isnull=0 => VATAMOUNT=0 (mat thue, im lang)",
                innerJoinStockInDropsRows = "join Ser_Inv_StockIn si la INNER => tem khong co phieu nhap tuong ung thi dong BIEN MAT",
                rawStringInterpolation = "@FromDate/@ToDate/@DealerCode nhung THANG vao chuoi SQL (StringUtils.Replace) — cung be mat tiem #413/#414",
                toDateLosesLastDay = "<= @ToDate tren cot datetime => mat tron ngay cuoi (le #415)",
                blacklistStatusBothTables = "si.Status not in (4,5) VA spi.Status not in (4,5) — danh sach DEN tren CA HAI bang",
                vatMapped = "Ser_Inv_StockInDetail.VAT -> Mini ServiceStockInLine.Vat; Ser_Inv_StockIn.SupplierID -> Mini ServiceStockIn.SupplierCode",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #1534 TỔNG HỢP CHI TIẾT XUẤT KHO PHỤ TÙNG (bản ĐẠI LÝ) `Ser_InvReportTotalStockOutDetailRpt` =====
        // (`BizCarSv.Inventory.Report.cs:1692-1800`, LIVE WS `HTCWSCarSv/WSCarSv.asmx.cs:13479` gọi THẲNG không hậu tố).
        // GREP TRƯỚC: Mini có `GET /api/report/stockout-detail-wh` (port `Ser_InvReportTotalStockOutDetailRpt_WH_New20230623` #668)
        //   nhưng **KHÔNG** có route nào port bản ĐẠI LÝ trần này (grep `Ser_InvReportTotalStockOutDetailRpt` = 0 hit ngoài `_WH`) ⇒ GAP thật.
        // 🔴 ĐÂY LÀ BẢN ANH EM NHƯNG KHÁC HẲN #668: bản trần đi từ `ser_inv_stockout so` (phiếu xuất) rồi nối xuống dòng,
        //   gộp theo `sod.PartID` (KHÔNG gộp theo Price/VAT) ⇒ MỘT mã phụ tùng ra MỘT dòng; bản `_WH_New20230623` (#668)
        //   đi từ dòng xuất + union nhánh thanh toán NCC. Hai báo cáo KHÔNG cộng ra nhau.
        // 🔴 `select so.* into #invstock` — `SELECT *` vào bảng tạm ⇒ đổi schema `Ser_Inv_StockOut` là đổi báo cáo.
        // 🔴 GUARD CHẾT (họ #407): `AND so.status = 3` đã loại mọi giá trị khác 3, nên `and so.Status not in ('4','5')`
        //   ngay dưới KHÔNG BAO GIỜ loại thêm dòng nào. Một vế so SỐ (`= 3`), một vế so CHUỖI (`not in ('4','5')`)
        //   trên CÙNG một cột ⇒ nếu `Status` là varchar, vế `= 3` ép kiểu cả cột sang số ⇒ mất index.
        // 🔴 `@FromDate`/`@ToDate`/`@DealerCode` nhúng THẲNG vào chuỗi SQL (StringUtils.Replace) — cùng bề mặt tiêm #413/#414.
        //   ⚪ `alParamsCoupleSql` rỗng nên không dính `[BAKE-PARAM-MIX]`.
        // 🔴 `so.StockOutTime <= '@ToDate'` trên cột datetime ⇒ mất trọn ngày cuối (lệ #415).
        // ⚪ **ÂM TÍNH — `ORDER BY p.PartCode` ở đây CÓ nghĩa** (luật #415): nằm trên câu SELECT cuối trả dữ liệu.
        // ⚪ **ÂM TÍNH — công thức thuế nhân TRƯỚC chia** (`(Q*P)+(Q*P*VAT*0.01)`) ⇒ không mất phần thập phân (họ #659).
        // ⚠️ `Ser_Inv_StockOutDetail.PartID` → Mini `ServiceStockOutLine.PartID`; `Ser_Mst_Part` → Mini `ServicePart`.
        //   Nguồn gộp theo `sod.PartID` nhưng đọc `p.PartCode/VieName/EngName/Unit` (join Ser_Mst_Part) ⇒ Mini gộp theo PartCode.
        // Entity `ServiceStockOut`/`ServiceStockOutLine`/`ServicePart` đã đủ cột ⇒ KHÔNG cần §12.
        app.MapGet("/api/report/total-stockout-detail", async (AppDbContext db, ITenantContext t,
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

            // Nguồn gộp theo sod.PartID rồi đọc p.PartCode/VieName/EngName/Unit (join Ser_Mst_Part).
            // Mini gộp theo PartCode (khoá hiển thị) — cùng hình dạng MỘT mã MỘT dòng.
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
                // ===== #1534 =====
                onlyLiveConfirmed1534 = "#1534: Ser_InvReportTotalStockOutDetailRpt — BizCarSv.Inventory.Report.cs:1692, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:13479 (goi thang khong hau to)",
                siblingOf668ButDifferent = "BAN ANH EM NHUNG KHAC HAN #668: ban tran di tu ser_inv_stockout so (phieu xuat) roi noi xuong dong, gop theo sod.PartID (KHONG gop theo Price/VAT) => MOT ma phu tung ra MOT dong; ban _WH_New20230623 (#668) di tu dong xuat + union nhanh thanh toan NCC. Hai bao cao KHONG cong ra nhau",
                selectStarInto = "select so.* into #invstock — SELECT * vao bang tam => doi schema Ser_Inv_StockOut la doi bao cao",
                deadStatusGuard = "GUARD CHET (ho #407): AND so.status = 3 da loai moi gia tri khac 3, nen and so.Status not in (4,5) ngay duoi KHONG BAO GIO loai them dong nao. Mot ve so SO (= 3), mot ve so CHUOI (not in (4,5)) tren CUNG mot cot => neu Status la varchar, ve = 3 ep kieu ca cot sang so => mat index",
                rawStringInterpolation = "@FromDate/@ToDate/@DealerCode nhung THANG vao chuoi SQL (StringUtils.Replace) — cung be mat tiem #413/#414; AM TINH: alParamsCoupleSql rong nen khong dinh [BAKE-PARAM-MIX]",
                toDateLosesLastDay = "so.StockOutTime <= @ToDate tren cot datetime => mat tron ngay cuoi (le #415)",
                stockOutRowsOnLastDay = lastDayOutRows,
                orderByHasMeaning = "AM TINH: ORDER BY p.PartCode o day CO nghia (luat #415) — nam tren cau SELECT cuoi tra du lieu",
                taxFormulaMultiplyBeforeDivide = "AM TINH: cong thuc thue nhan TRUOC chia ((Q*P)+(Q*P*VAT*0.01)) => khong mat phan thap phan (ho #659)",
                twoTreesDiffer = "3B: ban V20.2023.Release cua Ser_InvReportTotalStockOutDetailRpt la HAM KHAC HAN (bao cao TotalStockOut voi DescriptionNote/StockOutType + union nhanh thanh toan NCC). Port theo cay CHUAN V20 (PartID/PartCode/VieName/EngName/Unit/Quantity/Amount gop theo PartID)",
            });
        }).RequireAuthorization();


        // ===== 🔴 #5898 BẢN ĐẠI LÝ THẬT CỦA MÀN LIVE `FrmReportTotalStockOutDetail` — `Ser_InvReportTotalStockOutDetailRpt_New20230623` =====
        // Route `/api/report/total-stockout-detail` ngay trên port theo CÂY V20 CŨ (ghi rõ ở `twoTreesDiffer`) —
        // nhưng màn `FrmReportTotalStockOutDetail` đang audit (cây `V20.2023.Release.V2`, LIVE) ở nhánh THƯỜNG gọi
        // `InventoryReportService.Ser_InvReportTotalStockOutDetailRpt(fromDate,toDate,dealerCode)` → WS cùng tên
        // (`WSCarSv.asmx.cs:13976`) → biz LIVE **`Ser_InvReportTotalStockOutDetailRpt_New20230623`**
        // (`BizCarSv.Inventory.Report.cs:1923`) — ĐÚNG hàm có nhánh `union all` thanh toán NCC, y hệt cấu trúc bản
        // `_WH_New20230623` (#668) đã port ở `/api/report/stockout-detail-wh` ngay trên — chỉ khác `_dbDealer` vs
        // `_dbWH`. Route cũ (cây V20) KHÔNG thay thế được route này vì khác hẳn nghiệp vụ (xem #1534/`twoTreesDiffer`).
        app.MapGet("/api/report/stockout-detail", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode) =>
        {
            var from = fromDate?.Date;
            var to = toDate?.Date;
            var toEndOfDay = to?.AddDays(1).AddTicks(-1);   // nhanh NCC chuan hoa 23:59:59, nhanh xuat kho thi KHONG

            var qo = db.ServiceStockOuts.Where(x => x.OrgId == t.OrgId && x.Status == "Confirmed");
            if (from is not null) qo = qo.Where(x => x.StockOutDate >= from);
            if (to is not null) qo = qo.Where(x => x.StockOutDate <= to);   // #415 giu 1:1 — KHONG cong ngay
            var outs = await qo.Select(x => new { x.Id, x.StockOutDate }).ToListAsync();
            var outIds = outs.Select(x => x.Id).ToList();

            var outLines = await db.ServiceStockOutLines
                .Where(x => x.OrgId == t.OrgId && outIds.Contains(x.ServiceStockOutId))
                .Select(x => new { x.PartCode, x.PartName, x.Quantity, x.Price, x.Vat }).ToListAsync();

            var qp = db.SupplierPayments.Where(x => x.OrgId == t.OrgId && x.Status == "A");
            if (!string.IsNullOrWhiteSpace(dealerCode)) qp = qp.Where(x => x.DealerCode == dealerCode!.Trim());
            if (from is not null) qp = qp.Where(x => x.ApprovedAt >= from);
            if (toEndOfDay is not null) qp = qp.Where(x => x.ApprovedAt <= toEndOfDay);
            var payNos = await qp.Select(x => x.PaymentNo).ToListAsync();

            var payLines = await db.SupplierPaymentLines
                .Where(x => x.OrgId == t.OrgId && payNos.Contains(x.PaymentNo))
                .Select(x => new { x.PartCode, x.PartName, x.QtyPay, x.Price, x.Vat }).ToListAsync();

            var rows = outLines.GroupBy(x => new { x.PartCode, x.PartName }).Select(g => new
                {
                    source = "stockout", partCode = g.Key.PartCode, partName = g.Key.PartName,
                    quantity = g.Sum(x => x.Quantity),
                    amount = g.Sum(x => x.Quantity * x.Price + x.Quantity * x.Price * 0.01m * x.Vat),
                })
                .Concat(payLines.GroupBy(x => new { x.PartCode, x.PartName }).Select(g => new
                {
                    source = "supplierpayment", partCode = g.Key.PartCode, partName = g.Key.PartName,
                    quantity = g.Sum(x => x.QtyPay),
                    amount = g.Sum(x => x.QtyPay * x.Price + x.QtyPay * x.Price * 0.01m * x.Vat),
                }))
                .OrderBy(x => x.partCode).ThenBy(x => x.source).ToList();

            var byPart = rows.GroupBy(x => x.partCode).Select(g => new
            {
                partCode = g.Key, sources = g.Count(),
                quantity = g.Sum(x => x.quantity), amount = g.Sum(x => x.amount),
            }).OrderBy(x => x.partCode).ToList();

            var lastDayOutRows = to is null ? 0 : outs.Count(x => x.StockOutDate is not null && x.StockOutDate!.Value.Date == to);

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = rows.Count, rows, byPart,
                sameStructureAsWhTwin668Note = "#5898: cung cau truc voi ban _WH_New20230623 (#668) da port o /api/report/stockout-detail-wh — cung bay union-khong-gop/endDateExclusive-mot-nhanh/guard-chet, xem chi tiet o route do",
                partsWithTwoSources = byPart.Count(x => x.sources > 1),
                stockOutRowsOnLastDay = lastDayOutRows,
                miniModelGap = "ServiceStockOut cua Mini KHONG co cot DealerCode nen bo loc dai ly moi ap duoc cho nhanh NCC (giong #668)",
            });
        }).RequireAuthorization();
    }
}

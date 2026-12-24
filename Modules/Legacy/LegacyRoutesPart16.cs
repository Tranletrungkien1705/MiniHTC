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
    internal static void MapLegacyPart16(this WebApplication app)
    {

        // ===== 🔴 #214 CÔNG NỢ BẢO HIỂM theo KỲ — `Ser_InvReportInsuranceDebitRpt_New20210618` =====
        // Màn gốc: `Views/Debit/FrmReportTotalInsDebit.cs` (303 dòng, DMSCarSv) — 4 nút Search/Print/Export/Thoát.
        // Nguồn: `TERP.BizCarSv/BizCarSv.Service.Report.cs:2392`. md5 CẢ FILE `b7ecca4c` KHỚP 2 máy.
        //
        // 🔴 TWIN + FILE CHẾT (bắt được nhờ trace, không theo tên):
        //   · Biz có HAI hàm cùng tên: `Ser_InvReportInsuranceDebitRpt` (2184) và `..._New20210618` (2392).
        //   · Thư mục WS có BA file: `WSCarSv.asmx.20210208.cs` · `WSCarSv.asmx.20210412.cs` · `WSCarSv.asmx.cs`;
        //     csproj chỉ `<Compile Include="WSCarSv.asmx.cs">` ⇒ hai file có ngày trong tên là **FILE CHẾT**.
        //   · Hai file chết gọi bản 2184; **bản LIVE (13080) gọi `_New20210618`** ⇒ port theo 2392.
        //
        // Báo cáo theo KỲ (FromDate..ToDate), mỗi hãng bảo hiểm 4 chỉ tiêu:
        //   `TGD` dư đầu kỳ  = (nợ phát sinh TRƯỚC FromDate) − (thu TRƯỚC FromDate)
        //   `PST` phát sinh tăng = nợ trong kỳ          `PSG` phát sinh giảm = thu trong kỳ
        //   `TGC` dư cuối kỳ = TGD + PST − PSG
        // 🔴 Thu của nhánh BẢO HIỂM lọc `PaymentType = '2'` — khác nhánh KHÁCH HÀNG dùng `'1'` (xem #213).
        //    Hai mã này là hai loại phiếu thu khác nhau, KHÔNG được dùng lẫn.
        // 🔴 Guard cuối của nguồn: `where (deb.InsNo is not null or dk.InsNo is not null)` — hãng nào **không có
        //    phát sinh trong kỳ VÀ không có dư đầu kỳ** thì KHÔNG lên báo cáo (khác với lọc `số dư != 0` ở #213).
        app.MapGet("/api/report/insurance-debit", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate) =>
        {
            var from = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;
            if (from > to) return Results.BadRequest(new { error = "Từ ngày phải nhỏ hơn hoặc bằng đến ngày." });

            var debits = await db.InsDebits.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var pays = await (from p in db.InsDebitPayments.Where(x => x.OrgId == t.OrgId)
                              join h in db.InsDebits.Where(x => x.OrgId == t.OrgId) on p.InsDebitId equals h.Id
                              select new { h.InsNo, h.InsName, p.PaymentAmount, p.PayDate }).ToListAsync();

            var keys = debits.Select(d => new { d.InsNo, d.InsName })
                .Concat(pays.Select(p => new { p.InsNo, p.InsName }))
                .Distinct().ToList();

            var rows = new List<object>();
            decimal sTGD = 0, sPST = 0, sPSG = 0, sTGC = 0;
            foreach (var k in keys)
            {
                // dư ĐẦU KỲ: mọi phát sinh TRƯỚC FromDate (nguồn: substring(...) < @FromDate).
                var debBefore = debits.Where(d => d.InsNo == k.InsNo && d.DebitDate.HasValue && d.DebitDate.Value.Date < from).Sum(d => d.DebitAmount);
                var payBefore = pays.Where(p => p.InsNo == k.InsNo && p.PayDate.HasValue && p.PayDate.Value.Date < from).Sum(p => p.PaymentAmount);
                var tgd = debBefore - payBefore;

                // trong kỳ
                var pst = debits.Where(d => d.InsNo == k.InsNo && d.DebitDate.HasValue && d.DebitDate.Value.Date >= from && d.DebitDate.Value.Date <= to).Sum(d => d.DebitAmount);
                var psg = pays.Where(p => p.InsNo == k.InsNo && p.PayDate.HasValue && p.PayDate.Value.Date >= from && p.PayDate.Value.Date <= to).Sum(p => p.PaymentAmount);

                // guard của nguồn: không có phát sinh trong kỳ VÀ không có dư đầu kỳ thì bỏ hẳn dòng.
                var hasInPeriod = pst != 0 || psg != 0;
                if (!hasInPeriod && tgd == 0) continue;

                var tgc = tgd + pst - psg;
                sTGD += tgd; sPST += pst; sPSG += psg; sTGC += tgc;
                rows.Add(new { insNo = k.InsNo, insName = k.InsName, tgd, pst, psg, tgc });
            }

            return Results.Ok(new
            {
                fromDate = from, toDate = to,
                totalTGD = sTGD, totalPST = sPST, totalPSG = sPSG, totalTGC = sTGC,
                count = rows.Count, rows,
                note = "PSG chỉ gồm phiếu thu loại bảo hiểm (nguồn lọc PaymentType='2'); nhánh khách hàng dùng '1'."
            });
        }).RequireAuthorization();


        // ===== 🔴 #213 CÔNG NỢ PHẢI THU tại thời điểm — `Ser_ReportReceivableDebitRpt` =====
        // Màn gốc: `TERP.HTCServiceClient/Views/Debit/FrmReportTotalReceivableDebit.cs` (274 dòng, DMSCarSv) —
        //   bốn nút `btnSearch` · `btnPrint` · `btnExportExcel` · `btnThoat` (đã grep KHÔNG phân biệt hoa/thường).
        // Nguồn: `TERP.BizCarSv/BizCarSv.Service.Report.cs:2605`.
        // BƯỚC 3B: md5 CẢ FILE `b7ecca4c` (7315 dòng) KHỚP 2 máy (laptop `.Release.V2` ≡ máy 150 `.Release`).
        //
        // Nguồn gom **BA nguồn nợ** rồi ghép, lọc bỏ dòng có số dư = 0:
        //  1. **Bảo hiểm nợ**: `ser_insurance` ⟗ (nợ `ser_cusdebit` gom theo `InsNo`) − (thu `Ser_Payment` gom theo `InsNo`);
        //  2. **Khách hàng nợ**: `ser_customer` ⟗ (nợ gom theo `CusID`) − (thu gom theo `CusID`, **chỉ `PaymentType='1'`**);
        //  3. **Bảng chốt lịch sử** `BaoCoCongNoKhachHang_20170101` — dữ liệu cũ, ghép bằng `union` (khử trùng).
        //
        // 🔴 BA CHI TIẾT DỄ MẤT khi port:
        //  · Lọc mốc thời gian của nguồn là `substring(DebitDate,1,11) <= @ToDate` ⇒ cột ngày ở nguồn là **VARCHAR**;
        //    MiniHTC lưu `DateTime?` nên so sánh theo NGÀY (`.Date <=`) — cùng ngữ nghĩa, ghi rõ để khỏi tưởng lệch.
        //  · Nhánh KHÁCH HÀNG lọc `PaymentType='1'`; nhánh BẢO HIỂM **không** lọc — bất đối xứng CÓ CHỦ Ý, giữ nguyên.
        //  · Hai nhánh đầu ghép bằng `union all` (giữ trùng), riêng bảng lịch sử ghép bằng `union` (khử trùng).
        // ⚠️ NỢ: bảng chốt `BaoCoCongNoKhachHang_20170101` nằm ở DB CommonCenter, MiniHTC chưa có ⇒ **KHÔNG bịa**;
        //   endpoint trả `legacyRows: null` kèm ghi chú thay vì lặng lẽ bỏ nguồn thứ ba.
        // ===== 🔴 #413 BẢN `_WH` CỦA BÁO CÁO NÀY **THIẾU HẲN MỘT NHÁNH UNION** =====
        // Diff thân hai hàm LIVE (bỏ khoảng trắng, bỏ khác biệt định tuyến CSDL):
        //   `Ser_ReportReceivableDebitRpt`      (`Service.Report.cs:2605-2830`, 226 dòng)
        //   `Ser_ReportReceivableDebitRpt_WH`   (`WH.cs:10764-10989`,           215 dòng)
        // Khác biệt nghiệp vụ **duy nhất nhưng lớn**: bản Main có nhánh thứ ba
        //   `union select … N'Khách hàng nợ' … from [@strDBName_CommonCenter].[dbo].BaoCoCongNoKhachHang_20170101`
        //   — bản `_WH` **KHÔNG có** (đếm được: chuỗi `BaoCoCongNoKhachHang` xuất hiện 1 lần ở Main, **0** lần ở `_WH`).
        // ⇒ Cùng một đại lý, cùng một mốc ngày, **hai màn cho hai TỔNG NỢ khác nhau** — bên kho thiếu toàn bộ
        //   phần nợ chốt theo bảng lịch sử. Không có cảnh báo nào; chỉ là một con số nhỏ hơn.
        // 📌 Lại đúng lệ #378/#406: hậu tố `_WH` **không** mặc nhiên chỉ là đổi CSDL. Ba lượt gần đây có hai lần
        //   `_WH` giống hệt (#406, #407, #409) và một lần lệch thật (#413) — nên vẫn phải diff từng hàm.
        //
        // ⚠️ Hai chi tiết của chính nhánh đó, đáng ngại độc lập với chuyện thiếu/đủ:
        //   · Tên bảng **đóng băng theo ngày**: `BaoCoCongNoKhachHang_20170101` — một bảng chốt năm 2017 nằm
        //     cứng trong báo cáo đang chạy. Không ai đổi tên bảng thì báo cáo mãi mãi đọc số liệu chốt 2017.
        //   · `and t.DealerCOde = '@DealerCode'` — mã đại lý **nhúng thẳng vào chuỗi SQL** bằng `StringUtils.Replace`,
        //     không phải tham số. Vừa là bề mặt tiêm SQL, vừa là kiểu trộn nháy-với-tham-số đã từng làm
        //     guard chết câm ở hệ khác (xem lệ `[BAKE-PARAM-MIX]`).
        // ===== 🔴 #414 DANH SÁCH KHÁCH GỬI VỀ HTC — `Ser_Count_Customer_ToHTC` =====
        // TRACE: `FrmInsuranceReport` (`Views/Insurance`, 280 dòng) → `ServiceReportService.Ser_Count_Customer_ToHTC`
        //   (`Service.ReportService.cs:606`) → WS `Ser_Count_Customer_ToHTC` (`WSCarSv.asmx.cs:13715`)
        //   → biz `Ser_Count_Customer_ToHTC` (`BizCarSv.Customer.cs:16839`).
        //
        // 🔴 **TÊN HÀM NÓI DỐI**: `Count_Customer` nhưng nó **KHÔNG đếm gì cả** — trả về **danh sách chi tiết**
        //   từng xe/từng lệnh sửa. Đừng tìm cột số lượng, không có.
        //
        // 🔴 **HAI NHÁNH `if/else` GẦN NHƯ GIỐNG HỆT — và điều kiện rẽ nhánh KHÔNG dùng để lọc**:
        //   Biz kiểm `if (!IsEmpty(strTradeMarkCodeConditionList))` rồi viết **hai bản sao `30 dòng SQL**.
        //   Nhưng mệnh đề lọc `zzzzClauseWhereTradeMarkCodeConditionList` được nhét vào **CẢ HAI** nhánh y hệt,
        //   nên rẽ nhánh **chẳng thay đổi bộ lọc chút nào**. Khác biệt duy nhất giữa hai bản sao:
        //   nhánh CÓ hãng chọn thêm cột `tm.TradeMarkName`, nhánh KHÔNG thì **thiếu cột đó**.
        //   ⇒ **Hình dạng kết quả đổi theo việc người dùng có tick ô Hyundai hay không.** Lưới gắn cứng
        //     danh sách cột sẽ mất một cột ở một trong hai chế độ. Hai bản sao chỉ để thêm MỘT cột.
        //
        // 🔴 **BA LEFT JOIN NHƯNG THỰC CHẤT LÀ INNER** — chỗ nuốt dòng thật sự của báo cáo này:
        //   Nguồn nối `ser_car` ⟕ `ser_ro`, rồi nối tiếp khách/model/hãng **bằng `ro.DealerCode`**:
        //     `left join ser_Customer cus on car.cusid = cus.cusid **and ro.DealerCode = cus.DealerCode**`
        //     `left join ser_mst_Model mdl on car.ModelID = mdl.ModelID **and ro.DealerCode = mdl.DealerCode**`
        //     `join      ser_mst_TradeMark tm on car.TradeMarkCode = tm.TradeMarkCode **and ro.DealerCode = tm.DealerCode**`
        //   Xe **không có lệnh sửa nào** ⇒ `ro.DealerCode` là NULL ⇒ cả ba điều kiện trên đều sai ⇒ và vì
        //   `ser_mst_TradeMark` nối **TRONG** nên **cả dòng bị loại**. Cộng thêm `ro.ROID is not null` và
        //   `ro.Status in ('PAID','FNS')` nằm ở WHERE — hai điều kiện này **tự tay huỷ** tính chất LEFT.
        //   ⇒ Ba chữ `left join` ở đây là **trang trí**: kết quả y hệt như nối TRONG. Ai đọc lướt sẽ tưởng
        //     báo cáo có cả xe chưa từng vào xưởng.
        //   ⚠️ Ngay cả khi có RO, xe mang mã hãng **không có trong danh mục `ser_mst_TradeMark`** cũng **biến mất**.
        //
        // ⚠️ Bộ lọc hãng dựng ở **TẦNG SERVICE**: `"like %" + code + "%"` ⇒ **LIKE hai đầu**, không phải so bằng;
        //   và ô tick gửi xuống chuỗi `"hyundai"` (chữ thường, viết cứng trong form).
        // ⚠️ Mốc ngày: `datediff(day, convert(datetime,'@FromDate',20), ro.CheckInDate) >= 0` và chiều ngược lại
        //   ⇒ **bao gồm cả hai đầu, so theo NGÀY** (bỏ phần giờ). Kiểu 20 = `yyyy-mm-dd hh:mi:ss`.
        // ⚠️ `@DealerCode`, `@FromDate`, `@ToDate` đều **nhúng thẳng vào chuỗi SQL** bằng `StringUtils.Replace`,
        //   không phải tham số — cùng bề mặt tiêm SQL như #413.
        // ⚠️ `'LS-' + ro.RONO`: số lệnh có **tiền tố cứng** khi hiển thị. `isnull(cus.tel, cus.mobile)`: điện thoại
        //   ưu tiên số bàn, rơi về di động.
        // 📌 Tên cột MiniHTC lệch nguồn: `ServiceCar.TradeMark` (nguồn `TradeMarkCode`), `ModelCode` (nguồn `ModelID`),
        //   `ServiceCustomer.CusCode` (nguồn `CusID`) — ánh xạ theo Ý NGHĨA, ghi rõ ở đây để khỏi tưởng sai.
        // ===== 🔴 #415 "TOP PHỤ TÙNG DOANH THU CAO" — **KHÔNG SẮP XẾP, nên KHÔNG phải TOP** =====
        // TRACE: `FrmReportPartTopRevenue` (`Views/PartReport`, 218 dòng) →
        //   `InventoryReportService.Ser_InvReportPartTopRevenue` (`Inventory.ReportService.cs:759`)
        //   → WS (`WSCarSv.asmx.cs:24920`) → biz (`BizCarSv.Inventory.Report.cs:6571`).
        //
        // 🔴 **LỖI NẶNG NHẤT — câu cuối KHÔNG có `order by`**:
        //     `select @Top * from #tbl_Revenue where AmountFinal > 0;`
        //   Hai câu trước đó **có** `order by ... desc`, nhưng cả hai đều là `SELECT … INTO #tmp` —
        //   **ORDER BY trên SELECT INTO không bảo đảm thứ tự gì cả**. Đến câu lấy `TOP N` thì không còn
        //   tiêu chí sắp xếp nào ⇒ SQL Server trả về **N dòng BẤT KỲ** thoả điều kiện.
        //   ⇒ **Báo cáo "phụ tùng doanh thu cao nhất" không hề trả về những phụ tùng doanh thu cao nhất.**
        //     Nó vẫn ra đúng N dòng, vẫn có số tiền, vẫn trông hợp lý — nên gần như không thể phát hiện
        //     bằng mắt. Đây là loại sai tệ nhất: kết quả đẹp nhưng vô nghĩa.
        //   📌 **CỐ Ý LỆCH NGUỒN**: MiniHTC **sắp giảm dần theo doanh thu** rồi mới cắt N, vì tái hiện
        //     "N dòng bất kỳ" là tái hiện một hành vi không xác định — không thể kiểm chứng, không có giá trị.
        //     Trả cờ `sourceHasNoOrderBy` để người đọc biết số của WinForm có thể KHÁC.
        //
        // 🔴 **`TOP` ghép chuỗi từ ô nhập của người dùng**: tầng service làm `"Top " + txtTop.Text.Trim()`
        //   rồi biz `StringUtils.Replace(sql, "@Top", strTop)` ⇒ **nội dung ô nhập đi thẳng vào câu SQL**,
        //   không kiểm số, không tham số hoá. Vừa là bề mặt **tiêm SQL**, vừa là nguồn lỗi cú pháp câm.
        //   ⚠️ Ô để **trống** ⇒ chuỗi rỗng ⇒ câu thành `select  * from …` ⇒ **trả về TOÀN BỘ**, không giới hạn.
        //
        // ⚠️ Mốc ngày so **CHUỖI với cột datetime**: `sto.StockOutTime <= '@ToDate'` với `@ToDate` chỉ có ngày
        //   (`yyyy-MM-dd` ⇒ ngầm hiểu 00:00:00) ⇒ **mọi phiếu xuất trong ngày cuối sau 0 giờ đều BỊ LOẠI**.
        //   Lỗi lệch một ngày kinh điển, và nó im lặng. MiniHTC giữ đúng ngữ nghĩa đó, trả cờ `endDateExclusive`.
        // ⚠️ `sto.Status = 3` — trạng thái bằng **SỐ**, không phải mã chữ như các bảng khác cùng hệ.
        // ⚠️ Cột `AmountNoVat` được tính ở bảng tạm rồi **không bao giờ dùng** — câu gộp chỉ `sum(Amount)`.
        // ⚠️ `left join Ser_MST_Part` rồi `group by part.PartCode` ⇒ dòng xuất có mã phụ tùng **không có trong
        //   danh mục** sẽ gom chung vào một nhóm NULL. Không mất dòng, nhưng **trộn nhiều mã làm một**.
        // ⚠️ `where AmountFinal > 0` ⇒ phụ tùng doanh thu 0 hoặc ÂM (trả hàng) **không xuất hiện**.
        // ⚠️ `@DealerCode`/`@FromDate`/`@ToDate` nhúng thẳng vào chuỗi SQL — cùng bề mặt tiêm như #413/#414.
        // ===== 🔴 #416 "TOP PHỤ TÙNG LỢI NHUẬN CAO" — phương pháp tính giá vốn KHÔNG PHẢI FIFO thì
        //        GIÁ VỐN = 0, tức **LỢI NHUẬN = DOANH THU** =====
        // TRACE: `FrmReportPartTopProfit` (`Views/PartReport`, 275 dòng) → `InventoryReportService`
        //   → WS → biz `Ser_InvReportPartTopProfit` (`BizCarSv.Inventory.Report.cs:6729`).
        //
        // 📌 **KIỂM TỪNG CÁI, ĐỪNG SUY** (đúng ghi chú hàng đợi ở #415): hàm này **CÓ** `order by Profit desc,`
        //   `t.partcode` ngay trong câu lấy `@Top` ⇒ **KHÔNG dính lỗi thiếu ORDER BY của #415**. Hai báo cáo
        //   sinh đôi về hình thức nhưng chỉ một cái hỏng. Suy từ cái kia là kết luận sai.
        //
        // 🔴 **LỖI THẬT — giá vốn bằng 0 khi không dùng FIFO**:
        //     `case when (select paramvalue from mst_param where paramcode='MCC' …) = 'FIFO'`
        //     `     then sum(giá nhập × SL + VAT…)`
        //     `     Else '0'`   ← nhánh bình quân gia quyền **đã bị COMMENT hết**
        //     `end TongGiaNhap`
        //   ⇒ Đại lý **không cấu hình MCC = FIFO** sẽ có `TongGiaNhap = 0`, và vì
        //     `Profit = TongGiaBan − TongGiaNhap` nên **toàn bộ doanh thu bị báo là lợi nhuận**.
        //     Báo cáo vẫn chạy, vẫn xếp hạng, vẫn ra số đẹp — chỉ là mỗi con số đều sai và sai RẤT LỚN.
        //     Không cảnh báo, không log, không cách nào nhận ra từ giao diện.
        //   ⚠️ Nhánh `Else` trả **CHUỖI `'0'`** trong khi nhánh kia trả số ⇒ `case` trộn kiểu.
        //   📌 MiniHTC: trả `costingMethod` + cờ `zeroCostFallback` và **vẫn tính giá vốn thật**; đồng thời
        //     trả `profitIfSourceBehaviour` để thấy nguồn sẽ ra con số nào. Không im lặng bắt chước.
        //
        // 🔴 `and StockOutNo like '%%'` — nhìn như **không lọc gì**, nhưng `like` **loại NULL** ⇒ thực chất là
        //   *"chỉ lấy lô ĐÃ XUẤT"*. Một điều kiện nghiệp vụ quan trọng được viết dưới dạng vô hại.
        // 🔴 `left join ser_mst_part p` rồi `where p.Dealercode = '@DealerCode'` **ở WHERE** ⇒ LEFT join CHẾT
        //   (đúng lệ #414): phụ tùng không có trong danh mục **biến mất** khỏi báo cáo lãi.
        // ⚠️ `Status not in ('4','5')` — **danh sách ĐEN**: mã lạ/NULL **vẫn được tính**.
        // ⚠️ Ba mốc ngày cùng lúc: `DateOut` trong khoảng, **và** `DateIn <= @ToDate` (lô nhập sau kỳ bị loại).
        // ⚠️ Giá lấy theo thứ tự dự phòng: dòng chi tiết phiếu trước, không có thì mới lấy giá lưu ở lô
        //   (`isnull(sidd.Price, isnull(pf.SIPrice,0))`) — **hai nguồn giá cho cùng một lô**.
        // ===== 🔴🔴🔴 #791 BỔ SUNG #417 — `Ser_InvReportPartTopRotate`: BAKE `@Top` **KHÔNG NHÁY** = INJECTION THẲNG =====
        // `BizCarSv.Inventory.Report.cs:6902-7124` md5 `da908026` (217 dòng) ↔ bản kho `BizCarSv.WH.cs:7357-7580`
        // md5 `809f0c53` (215 dòng). ⚪ **Cặp `_WH` LÀNH**: DIFF trọn hàm chỉ khác handle (`_dbDealer` vs `_dbWH`),
        //   tên hàm và **lớp mã lỗi** (`TError.ErrCarSv` vs `TError.**ErrCarSv_WH**`) ⇒ khác hẳn cặp bảo hiểm ở #790.
        //   ⇒ Ba cặp `_WH` đọc liên tiếp: #788 lành · #790 **không lành** · #791 lành ⇒ đúng như #790 đã cảnh báo,
        //     **phải diff từng cặp**, không suy sang nhau.
        //
        // 🔴🔴🔴 **`select @Top *` — BAKE MỘT TOKEN SQL, KHÔNG BỌC NHÁY**
        //   Câu cuối của hàm viết `select **@Top**` rồi `*` `from #tbl_Rotate …`, và cuối hàm:
        //     `strSqlGetData = StringUtils.Replace(strSqlGetData, …, "@FromDate", strFromDate, "@ToDate", strToDate,`
        //     `                                    "@DealerCode", strDealerCode, **"@Top", strTop**);`
        //   ⇒ `@Top` **không nằm trong cặp nháy** (khác ba cái kia) ⇒ giá trị client gửi được **ghép thẳng thành cú pháp SQL**.
        //     Người gọi bình thường truyền `"top 20"`; nhưng bất kỳ chuỗi nào cũng vào được vị trí đó.
        //   ⇒ **Nặng hơn #768**: ở đó chuỗi bị bake **bên trong nháy** (muốn thoát phải có dấu `'`); ở đây **không cần**
        //     dấu nháy nào cả. Đây là bake ở vị trí **cú pháp**, không phải vị trí **giá trị**.
        //
        // 🔴🔴 **BA THAM SỐ CÒN LẠI BAKE TRONG NHÁY** — `and p.dealercode = '@DealerCode'` (2 chỗ) ·
        //   `and spi.DateIn >= '@FromDate'` / `<= '@ToDate'` · `and spi.DateOut >= '@FromDate'` / `<= '@ToDate'`
        //   ⇒ cùng họ bake-chuỗi đã ghi ở #768, và **`<= '@ToDate'` trên cột DATETIME ⇒ mất trọn ngày cuối** (#415):
        //     phiếu nhập/xuất lúc 08:00 ngày `ToDate` **không được tính** vào báo cáo luân chuyển.
        //
        // 🔴 **HAI `ORDER BY` VÔ NGHĨA TRÊN `SELECT … INTO`** (#415): `select … into **#IN** … group by t.Partid`
        //   `**order by t.partid**;` và y hệt cho `into #OUT`. Bảng tạm **không giữ thứ tự**, và câu trả về đã có
        //   `order by` riêng ⇒ hai lần sắp xếp này **không đổi kết quả, chỉ tốn công**. (#417 đã kiểm `order by` của câu
        //   `@Top` và kết luận "không dính #415" — đúng cho câu ĐÓ; hai câu `INTO` này thì có, nay ghi bổ sung.)
        // ===== 🔴 #417 "PHỤ TÙNG LUÂN CHUYỂN NHANH" — thứ tự sắp xếp **MÂU THUẪN với chú thích của chính nó**
        //        và phép nối TRONG làm **biến mất đúng nhóm hàng cần cảnh báo** =====
        // TRACE: `FrmReportPartTopRotate` (`Views/PartReport`, 286 dòng) → `InventoryReportService` → WS
        //   → biz `Ser_InvReportPartTopRotate` (`BizCarSv.Inventory.Report.cs:6902`).
        //
        // 📌 Kiểm ORDER BY (lệ #415): hàm này **CÓ** `order by` trong chính câu lấy `@Top` ⇒ **không** dính lỗi
        //   của #415. Ba báo cáo cùng họ: #415 hỏng, #416 lành, #417 lành. **Kiểm từng cái, đừng suy.**
        //
        // 🔴 **NHƯNG HƯỚNG SẮP XẾP TỰ MÂU THUẪN**. Chú thích ngay đầu hàm ghi thứ tự ưu tiên:
        //     `--1: So luong xuat / --2: So luong nhap / --3: So lan xuat / --4: So lan nhap`
        //   Còn câu lệnh thật là:
        //     `order by Outquantity desc, InQuantity **asc**, SoLanXuat **asc**, SoLanNhap **desc**`
        //   ⇒ Tiêu chí phụ `SoLanXuat asc` xếp **phụ tùng có ÍT lần xuất kho lên TRÊN** — ngược hẳn với
        //     nghĩa "luân chuyển nhanh". Bốn cột đảo chiều xen kẽ desc/asc/asc/desc, không khớp bất kỳ
        //     cách hiểu mạch lạc nào về tốc độ luân chuyển.
        //   📌 Đây là **NGHI VẤN có căn cứ**, không phải kết luận: hướng sắp là ý đồ nghiệp vụ, tôi không
        //     tự sửa. Port **giữ nguyên 1:1** và trả `sortDirectionSuspect` + `sortSpec` để người biết nghiệp vụ chốt.
        //
        // 🔴 **`#IN join #OUT on partid` là nối TRONG** ⇒ phụ tùng **chỉ nhập mà chưa xuất lần nào** trong kỳ
        //   **biến mất hoàn toàn** khỏi báo cáo. Mà đó chính là nhóm hàng **ứ đọng** — thứ đáng phải nhìn thấy nhất.
        //   Tương tự, hàng bán ra từ tồn kỳ trước (kỳ này không nhập) cũng biến mất. → cờ `inOnly`/`outOnly`.
        //
        // 🔴 `select DISTINCT` rồi mới `sum(Quantity)` và `count(StockInID)`: DISTINCT trải trên **chín cột**
        //   (gồm cả `Quantity`), nên **hai dòng chi tiết cùng phiếu, cùng phụ tùng, CÙNG số lượng** bị gộp làm một
        //   ⇒ **tổng số lượng và số lần đều bị ĐẾM THIẾU**. Sai âm thầm, chỉ lộ khi đối chiếu phiếu gốc.
        //
        // ⚠️ `left join ser_mst_part p` rồi `where p.dealercode = '@DealerCode'` ở WHERE ⇒ **LEFT join CHẾT**
        //   (lệ #414, lần thứ ba trong cụm này). ⚠️ `and p.PartId is not null` đặt sau nối TRONG ⇒ **thừa**.
        // ⚠️ `sti.Status = '3'` — **chuỗi**, trong khi #415 cùng ý nghĩa lại viết `= 3` **số**. Cùng hệ, hai lối viết.
        // ⚠️ Mốc `<= '@ToDate'` trên cột ngày ⇒ **mất trọn ngày cuối** (lệ #415).
        // ===== 🔴 #419 "PHỤ TÙNG BIẾN ĐỘNG GIÁ" — `CountPrice` **không phải số lần nhập** =====
        // TRACE: `FrmReportPartVariationPrice` → `InventoryReportService.Ser_InvReportPartTopVariationPrice`
        //   → WS → biz `Ser_InvReportPartTopVariationPrice` (`BizCarSv.Inventory.Report.cs:7125`).
        //
        // 📌 Kiểm ORDER BY (lệ #415): hàm này **CÓ** `order by countPrice desc` trong chính câu lấy `@Top`.
        //   Bốn báo cáo cùng họ đã kiểm: **#415 hỏng · #416 lành · #417 lành · #419 lành**. Đúng như đã ghi:
        //   kiểm từng cái, suy từ cái bên cạnh là sai.
        //
        // 🔴 **`count(price)` ĐẾM SỐ MỨC GIÁ KHÁC NHAU, KHÔNG PHẢI SỐ LẦN NHẬP** — vì bảng tạm dựng bằng
        //   `select DISTINCT` trên `(partid, partcode, vieName, unit, price, status)`. Nhập **50 lần cùng một giá**
        //   ⇒ DISTINCT gộp còn **một** dòng ⇒ `CountPrice = 1`.
        //   ⇒ Với ý đồ "biến động giá" thì đây là **đúng** (đếm số mức giá đã từng nhập), nhưng **tên cột nói dối**:
        //     ai đọc `CountPrice` mà hiểu là "số lần nhập" sẽ dùng sai con số. MiniHTC đặt tên rõ:
        //     `distinctPriceCount`, và trả thêm `stockInLineCount` (số dòng nhập thật) để phân biệt hai khái niệm.
        //   ⚠️ Hệ quả kèm: `MinPrice`/`MaxPrice` cũng tính trên **tập giá DUY NHẤT**, không theo trọng số lần nhập.
        //
        // ⚠️ `count(price)` của SQL **bỏ qua NULL** ⇒ phụ tùng mà mọi dòng nhập đều thiếu giá sẽ hiện với
        //   `CountPrice = 0`, `Min/Max = NULL` — vẫn có mặt trong báo cáo nhưng vô nghĩa. → `rowsWithoutPrice`.
        // ⚠️ `st.Status` nằm trong danh sách DISTINCT nhưng WHERE đã ghim `Status = '3'` ⇒ cột hằng, **thừa**.
        // ⚠️ `join Ser_mst_part` là nối TRONG ⇒ phụ tùng không có trong danh mục **biến mất** (nhất quán với
        //   #416/#417 — cả cụm báo cáo kho đều loại nhóm này).
        // ⚠️ Mốc `st.StockinDate <= '@ToDate'` ⇒ **mất trọn ngày cuối** (lệ #415). ⚠️ `@Top` vẫn ghép chuỗi
        //   từ ô nhập, không tham số hoá (lệ #415).
        // ⚠️ Chỉ xét **giá NHẬP** (`Ser_Inv_StockInDetail.price`), không dính gì tới giá bán.
        // ===== 🔴 #421 PHỤ TÙNG CHẠM TỒN TỐI THIỂU — hằng tên **"WareHouse"** thật ra là một **NGÀY**,
        //        và nó âm thầm kéo mốc báo cáo về **31-12-2017** =====
        // TRACE (thân WS trước, lệ #405): `FrmOrderPartStockSearch.DoPaging` / `FrmReportPartMinQuantity`
        //   → `InventoryReportService.Ser_InvReportPartMinQuantity` (`Inventory.ReportService.cs:724`)
        //   → WS `Ser_InvReportPartMinQuantity` (`WSCarSv.asmx.cs:24889`)
        //   → biz **`Ser_InvReportPartMinQuantity_New20181027`** (`Inventory.Report.cs:6395`).
        //   ⚠️ Bản **không hậu tố** ở `:6170` **KHÔNG phải bản LIVE** — WS gọi bản `_New20181027`.
        //
        // 🔴 **HẰNG NÓI DỐI + MỐC NGÀY BỊ KẸP**. Khối `#region // Refine and Check` của biz:
        //     `if (StringUtils.StringCompareIgnoreCase(strToDate, TConst.HTCConst.HTC_WareHouse) < 1)`
        //     `    strToDate = TConst.HTCConst.HTC_WareHouse;`
        //   Tên hằng đọc như một **mã kho**, nhưng giá trị thật là `"2017-12-31"` (`Const.Main.cs:138`) — **một NGÀY**.
        //   `StringCompareIgnoreCase` chỉ là `string.Compare(..., true)` ⇒ **SO CHUỖI**, và `< 1` nghĩa là **<=**.
        //   ⇒ Mọi mốc ngày **sắp chuỗi không lớn hơn `"2017-12-31"` đều bị KÉO về 31-12-2017**. Báo cáo không thể
        //     nhìn tồn kho trước mốc đó, và **không có gì báo rằng ngày đã bị đổi**.
        //
        // 🔴 **NGƯỜI GỌI TRUYỀN NGÀY SAI ĐỊNH DẠNG**: `FrmOrderPartStockSearch` gọi với `DateTime.Now.ToString()`
        //   — **định dạng theo văn hoá máy trạm**, không phải `yyyy-MM-dd`. Hai đường đều hỏng:
        //     · Máy dùng `dd/MM/yyyy` (vi-VN) ⇒ chuỗi bắt đầu bằng `"0"`/`"1"`/`"2"` ⇒ so chuỗi **nhỏ hơn** `"2017-…"`
        //       trong hầu hết trường hợp ⇒ **bị kẹp về 2017-12-31**: màn hình luôn xem tồn kho của **cuối 2017**.
        //     · Máy dùng `M/d/yyyy` (en-US) ⇒ có thể **không** bị kẹp, nhưng khi đó chuỗi `"9/7/2026 8:30:00 PM"`
        //       được nhét thẳng vào SQL làm mốc ngày ⇒ **ép kiểu sai hoặc lệch ngày**.
        //   ⇒ Cùng một màn, **hai máy cấu hình vùng khác nhau cho ra hai kết quả khác nhau**. Im lặng cả hai chiều.
        //   📌 MiniHTC nhận `toDate` kiểu ngày thật; trả `clampedToFloor` + `floorDate` khi mốc rơi vào vùng bị kẹp.
        //
        // 🔴 **PHÂN TRANG GIẢ** ở `FrmOrderPartStockSearch.DoPaging(int _currPage)`: hàm **bỏ qua hẳn tham số**
        //   `_currPage`, gọi báo cáo lấy **toàn bộ** rồi gán cả tập vào lưới. Lời gọi có phân trang thật
        //   (`MstPartGet2GetPaging(..., out myRowCount)`) **đã bị comment**, nên `myRowCount` **không bao giờ được gán**
        //   ⇒ nhãn `"Trang: x/y"` tính từ một biến rỗng, còn nút **Trang sau/Trang trước chỉ đổi con số trên nhãn**.
        //   Người dùng thấy giao diện phân trang đầy đủ mà **không có phân trang nào cả**.
        //
        // ⚠️ `left join ser_mst_part p` rồi `where p.IsActive='1' and p.DealerCode='@DealerCode'` ở WHERE
        //   ⇒ **LEFT join CHẾT** (lệ #414 — lần thứ tư trong cụm kho này).
        // ⚠️ Điều kiện `Minquantity >= SLC` bị **comment** trong câu gộp rồi đặt lại ở câu cuối
        //   (`select * from #tbl_Final where Minquantity >= SLC`) — port theo dòng ACTIVE.
        // ⚠️ `'1' as Factor` — cột hằng viết cứng, không phải dữ liệu.
        // ===== 🔴 #422 BẢN `_WH` **KHÔNG CÓ** khối kẹp ngày — hai màn, hai MỐC THỜI GIAN khác nhau =====
        // Diff hai hàm LIVE (bỏ khoảng trắng + định tuyến CSDL + cách ghi log):
        //   `Ser_InvReportPartMinQuantity_New20181027`     (`Inventory.Report.cs:6395-6570`, 166 dòng)
        //   `Ser_InvReportPartMinQuantity_WH_New20181027`  (`WH.cs:7976-8150`,               169 dòng)
        // 📌 Đếm chuỗi (lệ #413 — đừng đọc lướt): `Minquantity >= SLC` 2=2 · `IsActive='1'` 1=1 · `as Factor` 1=1
        //   · `23:59:59` 1=1 · **`HTC_WareHouse` 2 ở bản Main, 0 ở bản `_WH`**.
        //   ⇒ Bản `_WH` **KHÔNG có khối `#region // Refine and Check`**, tức **không kẹp mốc về 2017-12-31**.
        //
        // 🔴 Ghép với #421 thì hệ quả rất lớn: người gọi truyền `DateTime.Now.ToString()` theo văn hoá máy,
        //   chuỗi đó thường **thua** `"2017-12-31"` khi so chuỗi ⇒
        //     · màn **Main**: bị kẹp ⇒ báo cáo tồn kho **cuối năm 2017**;
        //     · màn **kho (`_WH`)**: không kẹp ⇒ báo cáo **đúng ngày yêu cầu**.
        //   Cùng một phụ tùng, cùng một lúc, **hai màn cho hai danh sách "chạm tồn tối thiểu" khác hẳn nhau**,
        //   lệch nhau nhiều NĂM dữ liệu — và không màn nào nói mình đang xem mốc nào.
        // 📌 MiniHTC thêm `scope`: `main` (mặc định, có kẹp) · `wh` (không kẹp, đúng bản `_WH`). Cả hai đều trả
        //   `effectiveDate` để mốc thật luôn nhìn thấy được.
        // 📊 Thống kê twin `_WH` tới #422: **giống hệt** #406, #407, #409, #418 · **lệch thật** #378, #413, #422.
        //   ⇒ 3/7 lệch. Tỉ lệ cao hơn hẳn cảm giác ban đầu — không bao giờ được suy từ hàm bên cạnh.
        // ===== 🔴 #423 `Ser_Inv_OrderInshipment_GetAll_01` — tên nói **"HÀNG ĐANG VỀ"**, thân đọc
        //        **PHỤ TÙNG MÀ LỆNH SỬA ĐANG CHỜ** =====
        // TRACE: `FrmPartROSearch.DoPaging` → `PartOrderService.Ser_Inv_OrderInshipment_GetAll_01`
        //   (`PartOrderService.cs:23`) → WS (`WSCarSv.asmx.cs:23891`) → biz (`BizCarSv.PartOrder.cs:3985`).
        //
        // 🔴 **TÊN HÀM SAI NGHĨA HOÀN TOÀN.** `OrderInshipment` gợi ý *hàng đặt đang trên đường về*, nhưng SQL
        //   thật đọc `ser_Ro` ⟕ `Ser_ROPartItems` với `ro.status = 'w4p'` (**chờ phụ tùng**) — tức là **NHU CẦU**
        //   phụ tùng của các lệnh sửa đang treo, **không phải hàng trong vận chuyển**.
        //   📌 Quan trọng cho MiniHTC: chú thích ở endpoint tồn kho tối ưu (`inShipmentNotModelled`) đang nợ
        //     khái niệm *"hàng đang về"* — **KHÔNG được lấy hàm này lấp vào**, hai khái niệm khác hẳn nhau.
        //     Lấp nhầm sẽ cộng nhu cầu vào tồn kho. Nợ đó vẫn còn, ghi rõ ở đây.
        //
        // 🔴 `ro.status = 'w4p'` — literal **CHỮ THƯỜNG**, trong khi mã trạng thái khắp hệ đều CHỮ HOA.
        //   Chạy được là nhờ đối chiếu (collation) không phân biệt hoa thường; đổi sang collation phân biệt
        //   thì câu này **trả rỗng, không báo lỗi**.
        // 🔴 `left join Ser_ROPartItems` và `left join Ser_MST_Part` rồi `where part.IsActive = '@IsActive'`
        //   ⇒ **LEFT join CHẾT** (lệ #414 — **lần thứ năm**). Lệnh sửa chưa có dòng phụ tùng nào **biến mất**,
        //   dù đó chính là lệnh đang chờ phụ tùng.
        // 🔴 `Row_Number() over (order by part.PartId desc)` — **thứ tự phân trang theo mã kỹ thuật phụ tùng**,
        //   không theo lệnh sửa, không theo ngày. Người dùng lật trang thấy dữ liệu nhảy không theo logic nào.
        // ⚠️ `'BG-' + ro.RoNo` — tiền tố cứng. Đối chiếu #414: cùng cột `RONo` nhưng báo cáo kia gắn `'LS-'`.
        //   **Cùng một số lệnh, hai báo cáo in ra hai tiền tố khác nhau** — không thể đối chiếu chéo bằng mắt.
        // ⚠️ `part.IsActive = '@IsActive'` **nhúng chuỗi** (StringUtils.Replace), không tham số hoá.
        // 📌 Phân trang ở form này là **THẬT** (truyền `page_size`, `currentPage`, `out myRowCount`) — **khác hẳn**
        //   `FrmOrderPartStockSearch` ở #421 (phân trang giả). Cùng thư mục, cùng kiểu màn, một cái chạy một cái không.
        //   ⚠️ Nhưng `DoPaging(int _currPage)` vẫn **không dùng tham số** `_currPage` mà đọc field `currentPage` —
        //     may là nút bấm gán field trước khi gọi, nên vẫn đúng. Tham số thừa là mầm lỗi.
        app.MapGet("/api/report/ro-waiting-parts", async (AppDbContext db, ITenantContext t,
            string? dealer, int? page, int? pageSize) =>
        {
            var size = pageSize is > 0 ? pageSize!.Value : 30;   // form mặc định 30
            var cur = page is > 0 ? page!.Value : 1;

            // ro.status = 'w4p' (chữ thường trong nguồn) — so KHÔNG phân biệt hoa thường, đúng collation nguồn.
            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId
                    && r.Status.ToLower() == "w4p"
                    && (dealer == null || r.DealerCode == dealer))
                .Select(r => new { r.Id, r.RONo, r.DealerCode }).ToListAsync();
            var roIds = ros.Select(r => r.Id).ToHashSet();
            var roById = ros.ToDictionary(r => r.Id);

            var items = await db.RoPartItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId)).AsNoTracking().ToListAsync();
            var activeParts = (await db.ServiceParts.Where(p => p.OrgId == t.OrgId && p.FlagActive == "1")
                .Select(p => new { p.PartCode, p.PartName, p.EngName, p.Unit }).ToListAsync())
                .GroupBy(p => p.PartCode).ToDictionary(g => g.Key, g => g.First());

            // LEFT join CHẾT: lệnh sửa không có dòng phụ tùng, hoặc phụ tùng không active ⇒ MẤT DÒNG.
            var rosWithoutLines = ros.Count(r => !items.Any(i => i.RoId == r.Id));
            var droppedInactivePart = items.Count(i => !activeParts.ContainsKey(i.PartCode));

            var all = items.Where(i => activeParts.ContainsKey(i.PartCode)).Select(i =>
            {
                var ro = roById[i.RoId];
                var pm = activeParts[i.PartCode];
                return new
                {
                    dealerCode = ro.DealerCode,
                    roId = ro.Id,
                    roNo = "BG-" + ro.RONo,          // tiền tố cứng của nguồn
                    partCode = i.PartCode,
                    engName = pm.EngName,
                    vieName = pm.PartName,
                    unit = pm.Unit,
                    quantity = i.NeedQty,
                    vat = i.Vat,
                    note = i.Note,
                };
            })
            // Row_Number() over (order by part.PartId desc) — nguồn sắp theo MÃ PHỤ TÙNG giảm dần.
            .OrderByDescending(x => x.partCode).ToList();

            var total = all.Count;
            var rows = all.Skip((cur - 1) * size).Take(size).ToList();
            var pageCount = size == 0 ? 0 : (total % size > 0 ? total / size + 1 : total / size);

            return Results.Ok(new
            {
                count = rows.Count, total, page = cur, pageSize = size, pageCount,
                nameLiesNote = "Tên hàm Ser_Inv_OrderInshipment_GetAll_01 gợi ý 'hàng đang về', nhưng thân đọc "
                    + "ser_Ro + Ser_ROPartItems với ro.status = 'w4p' (chờ phụ tùng) ⇒ đây là NHU CẦU phụ tùng "
                    + "của lệnh sửa đang treo, KHÔNG phải hàng trong vận chuyển.",
                inShipmentDebtNote = "KHÔNG được dùng số này lấp cho inShipment ở báo cáo tồn kho tối ưu — lấp "
                    + "nhầm là cộng NHU CẦU vào TỒN KHO. Nợ 'hàng đang về' vẫn còn nguyên.",
                statusLiteralNote = "Nguồn so ro.status = 'w4p' viết CHỮ THƯỜNG trong khi mã trạng thái khắp hệ "
                    + "đều CHỮ HOA; chạy được nhờ collation không phân biệt hoa thường. Đổi collation ⇒ trả rỗng, "
                    + "không báo lỗi.",
                rosWithoutLines, droppedInactivePart,
                deadLeftJoinNote = "Hai left join bị WHERE part.IsActive giết ⇒ lệnh sửa CHƯA có dòng phụ tùng "
                    + "biến mất, dù đó chính là lệnh đang chờ phụ tùng (lệ #414, lần thứ năm).",
                orderNote = "Nguồn đánh số dòng bằng Row_Number() over (order by part.PartId desc) ⇒ thứ tự phân "
                    + "trang theo MÃ KỸ THUẬT phụ tùng, không theo lệnh sửa hay ngày.",
                prefixNote = "Nguồn gắn tiền tố cứng 'BG-' vào RONo; báo cáo ở #414 gắn 'LS-' cho CÙNG cột ⇒ "
                    + "cùng một số lệnh, hai báo cáo in hai tiền tố khác nhau.",
                pagingRealNote = "Phân trang ở form này là THẬT (khác #421 phân trang giả) — nhưng DoPaging(int "
                    + "_currPage) vẫn không dùng tham số mà đọc field currentPage; tham số thừa là mầm lỗi.",
                rows,
            });
        }).RequireAuthorization();


        app.MapGet("/api/report/part-min-quantity", async (AppDbContext db, ITenantContext t,
            DateTime? toDate, string? dealer, string? scope) =>
        {
            // Mốc sàn của nguồn: hằng TÊN LÀ "WareHouse" nhưng GIÁ TRỊ là ngày 2017-12-31.
            // 🔴 Bản _WH KHÔNG có khối kẹp này ⇒ scope=wh thì bỏ qua sàn.
            var isWh = string.Equals(scope, "wh", StringComparison.OrdinalIgnoreCase);
            var floor = new DateTime(2017, 12, 31);
            var asked = (toDate ?? DateTime.Today).Date;
            var clamped = !isWh && asked <= floor;
            var cut = clamped ? floor : asked;
            var cutEnd = cut.AddDays(1).AddSeconds(-1);          // nguồn ghép " 23:59:59"

            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId && p.FlagActive == "1").AsNoTracking().ToListAsync();

            // SLC = tồn tính tới mốc. Ưu tiên tính từ PartInstances (#416); không có dữ liệu thì dùng
            // ServicePart.Quantity và BÁO CỜ — không lặng lẽ đổi nguồn số liệu.
            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId
                    && (dealer == null || x.DealerCode == dealer)).AsNoTracking().ToListAsync();
            var usedInstances = inst.Count > 0;
            var onHand = new Dictionary<string, decimal>();
            foreach (var x in inst)
            {
                var inAt = x.DateIn != null && x.DateIn <= cutEnd ? x.Quantity : 0m;
                var outAt = x.DateOut != null && x.DateOut <= cutEnd ? x.Quantity : 0m;
                onHand[x.PartCode] = (onHand.TryGetValue(x.PartCode, out var v) ? v : 0m) + inAt - outAt;
            }

            var rows = new List<object>();
            foreach (var p in parts)
            {
                var slc = usedInstances ? (onHand.TryGetValue(p.PartCode, out var v) ? v : 0m) : p.Quantity;
                // Câu cuối của nguồn: chỉ giữ phụ tùng có Minquantity >= SLC.
                if (!(p.MinQuantity >= slc)) continue;
                rows.Add(new
                {
                    partCode = p.PartCode, partName = p.PartName, engName = p.EngName, unit = p.Unit,
                    slc, minQuantity = p.MinQuantity, price = p.Price, cost = p.Cost,
                    model = p.Model, note = p.Note, quantity = p.Quantity,
                    factor = "1",       // cột hằng viết cứng trong SQL nguồn
                });
            }
            rows = rows.OrderBy(r => (string)r.GetType().GetProperty("partCode")!.GetValue(r)!).ToList();

            return Results.Ok(new
            {
                count = rows.Count, askedDate = asked, effectiveDate = cut,
                clampedToFloor = clamped, floorDate = floor,
                scope = isWh ? "wh" : "main",
                whTwinDivergesNote = "Bản _WH (WH.cs:7976) KHÔNG có khối Refine kẹp mốc về 2017-12-31 mà bản Main "
                    + "có (đếm chuỗi HTC_WareHouse: 2 ở Main, 0 ở _WH). Ghép với lỗi ngày ở #421: màn Main thường "
                    + "báo tồn CUỐI 2017 còn màn kho báo đúng ngày yêu cầu ⇒ hai màn cho hai danh sách khác hẳn "
                    + "nhau, lệch nhiều NĂM dữ liệu, và không màn nào nói mình đang xem mốc nào.",
                clampNote = clamped
                    ? "Mốc ngày yêu cầu đã bị KÉO về 2017-12-31: nguồn có khối Refine kẹp strToDate về hằng "
                      + "TConst.HTCConst.HTC_WareHouse — tên đọc như MÃ KHO nhưng giá trị thật là NGÀY '2017-12-31'. "
                      + "Nguồn không báo gì khi đổi ngày."
                    : "Mốc ngày lớn hơn sàn 2017-12-31 nên không bị kẹp.",
                callerDateFormatNote = "FrmOrderPartStockSearch gọi với DateTime.Now.ToString() — định dạng theo "
                    + "VĂN HOÁ máy trạm. Máy dd/MM/yyyy thường bị kẹp về 2017-12-31 (màn hình luôn xem tồn cuối "
                    + "2017); máy M/d/yyyy có thể không bị kẹp nhưng lại nhét chuỗi có giờ vào mốc ngày SQL. "
                    + "Hai máy khác vùng ⇒ hai kết quả khác nhau, im lặng cả hai chiều.",
                fakePagingNote = "DoPaging(int _currPage) của form BỎ QUA tham số, lấy TOÀN BỘ rồi gán vào lưới; "
                    + "lời gọi phân trang thật đã bị comment nên myRowCount không bao giờ được gán ⇒ nhãn Trang x/y "
                    + "tính từ biến rỗng và nút Trang sau/trước chỉ đổi con số trên nhãn. Giao diện phân trang đầy "
                    + "đủ mà không có phân trang nào.",
                liveTwinNote = "WS gọi Ser_InvReportPartMinQuantity_New20181027 (Inventory.Report.cs:6395); bản "
                    + "KHÔNG hậu tố ở :6170 không phải bản LIVE.",
                deadLeftJoinNote = "left join ser_mst_part rồi đưa p.IsActive và p.DealerCode vào WHERE ⇒ LEFT "
                    + "join chết (lệ #414, lần thứ tư trong cụm kho).",
                onHandSource = usedInstances ? "PartInstances (nhập − xuất tới mốc)" : "ServicePart.Quantity (dự phòng)",
                onHandSourceNote = usedInstances ? null
                    : "Chưa có dữ liệu PartInstances nên SLC lấy tạm từ ServicePart.Quantity — KHÔNG phải cách "
                      + "nguồn tính (nguồn dựng từ nhập/xuất theo mốc). Báo cờ thay vì lặng lẽ đổi nguồn số liệu.",
                rows,
            });
        }).RequireAuthorization();


        app.MapGet("/api/report/part-variation-price", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, int? top) =>
        {
            var f = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;

            var inIds = (await db.PartStockIns.Where(s => s.OrgId == t.OrgId && s.Status == "3"
                    && s.StockInDate >= f && s.StockInDate <= to)
                .Select(s => s.Id).ToListAsync()).ToHashSet();
            var lines = await db.PartStockInLines
                .Where(l => l.OrgId == t.OrgId && inIds.Contains(l.StockInId)).AsNoTracking().ToListAsync();
            var partMaster = (await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PartCode, p.PartName, p.Unit }).ToListAsync())
                .GroupBy(p => p.PartCode).ToDictionary(g => g.Key, g => g.First());

            var droppedNotInMaster = 0; var rowsWithoutPrice = 0;
            var rows = new List<dynamic>();
            foreach (var g in lines.GroupBy(l => l.PartCode))
            {
                // Nối TRONG với danh mục: không có thì MẤT DÒNG.
                if (!partMaster.TryGetValue(g.Key, out var pm)) { droppedNotInMaster++; continue; }

                // 🔴 DISTINCT của nguồn ⇒ tập MỨC GIÁ duy nhất, không phải số lần nhập.
                var prices = g.Select(l => l.Price).Distinct().ToList();   // Price khong nullable trong entity nay
                if (prices.Count == 0) rowsWithoutPrice++;
                rows.Add(new
                {
                    partCode = g.Key, partName = pm.PartName, unit = pm.Unit,
                    minPrice = prices.Count == 0 ? (decimal?)null : prices.Min(),
                    maxPrice = prices.Count == 0 ? (decimal?)null : prices.Max(),
                    distinctPriceCount = prices.Count,          // = CountPrice của nguồn
                    stockInLineCount = g.Count(),               // số dòng nhập THẬT — nguồn không có
                    priceSpread = prices.Count == 0 ? (decimal?)null : prices.Max() - prices.Min(),
                });
            }

            var ordered = rows.OrderByDescending(r => (int)r.distinctPriceCount).ToList();
            var n = top ?? 0;
            var outRows = n > 0 ? ordered.Take(n).ToList() : ordered;

            return Results.Ok(new
            {
                count = outRows.Count, fromDate = f, toDate = to, top = n > 0 ? n : (int?)null,
                countPriceMeaningNote = "CountPrice của nguồn ĐẾM SỐ MỨC GIÁ KHÁC NHAU, KHÔNG phải số lần nhập "
                    + "(bảng tạm dựng bằng select DISTINCT gồm cả cột price). Nhập 50 lần cùng một giá ⇒ CountPrice = 1. "
                    + "MiniHTC đặt tên rõ: distinctPriceCount, và trả thêm stockInLineCount là số dòng nhập thật.",
                minMaxNote = "MinPrice/MaxPrice cũng tính trên tập giá DUY NHẤT, không theo trọng số lần nhập.",
                rowsWithoutPrice,
                nullPriceNote = rowsWithoutPrice > 0
                    ? "count(price) của SQL bỏ qua NULL ⇒ phụ tùng mà mọi dòng nhập đều thiếu giá vẫn có mặt "
                      + "với CountPrice = 0 và Min/Max = NULL — hiện trong báo cáo nhưng vô nghĩa."
                    : null,
                droppedNotInMaster,
                droppedNotInMasterNote = "join Ser_mst_part là nối TRONG ⇒ phụ tùng không có trong danh mục biến "
                    + "mất; nhất quán với #416/#417 — cả cụm báo cáo kho đều loại nhóm này.",
                orderByOkNote = "CÓ order by countPrice desc trong chính câu lấy TOP ⇒ không dính lỗi #415. "
                    + "Bốn báo cáo cùng họ đã kiểm: #415 hỏng, #416/#417/#419 lành.",
                redundantColumnNote = "st.Status nằm trong danh sách DISTINCT nhưng WHERE đã ghim Status = '3' "
                    + "⇒ cột hằng, thừa.",
                endDateExclusive = true,
                scopeNote = "Chỉ xét GIÁ NHẬP (Ser_Inv_StockInDetail.price), không liên quan giá bán.",
                rows = outRows,
            });
        }).RequireAuthorization();


        app.MapGet("/api/report/part-top-rotate", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, int? top, string? dealer) =>
        {
            var f = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;

            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId
                    && (dealer == null || x.DealerCode == dealer)).AsNoTracking().ToListAsync();
            var stockIns = (await db.PartStockIns.Where(s => s.OrgId == t.OrgId && s.Status == "3")
                .Select(s => s.Id).ToListAsync()).ToHashSet();
            var stockOuts = (await db.PartStockOuts.Where(s => s.OrgId == t.OrgId && s.Status == "3")
                .Select(s => s.Id).ToListAsync()).ToHashSet();
            var partMaster = (await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PartCode, p.PartName, p.Unit }).ToListAsync())
                .GroupBy(p => p.PartCode).ToDictionary(g => g.Key, g => g.First());

            // --- #tbl_partin: DISTINCT trên bộ cột gồm cả Quantity ⇒ gộp dòng trùng (nguồn đếm thiếu).
            var inKeys = inst.Where(x => x.StockInId != null && stockIns.Contains(x.StockInId!.Value)
                    && x.DateIn != null && x.DateIn >= f && x.DateIn <= to)
                .Select(x => new { x.PartCode, x.StockInId, x.Quantity, x.DateIn })
                .Distinct().ToList();
            var outKeys = inst.Where(x => x.StockOutId != null && stockOuts.Contains(x.StockOutId!.Value)
                    && x.DateOut != null && x.DateOut >= f && x.DateOut <= to)
                .Select(x => new { x.PartCode, x.StockOutId, x.Quantity, x.DateOut })
                .Distinct().ToList();

            var inAgg = inKeys.GroupBy(x => x.PartCode).ToDictionary(g => g.Key,
                g => new { Qty = g.Sum(x => x.Quantity), Times = g.Count() });
            var outAgg = outKeys.GroupBy(x => x.PartCode).ToDictionary(g => g.Key,
                g => new { Qty = g.Sum(x => x.Quantity), Times = g.Count() });

            // 🔴 Nối TRONG: chỉ giữ phụ tùng CÓ CẢ nhập LẪN xuất trong kỳ.
            var both = inAgg.Keys.Intersect(outAgg.Keys).ToList();
            var inOnly = inAgg.Keys.Except(outAgg.Keys).OrderBy(x => x).ToList();
            var outOnly = outAgg.Keys.Except(inAgg.Keys).OrderBy(x => x).ToList();

            var droppedNotInMaster = 0;
            var rows = new List<dynamic>();
            foreach (var code in both)
            {
                if (!partMaster.TryGetValue(code, out var pm)) { droppedNotInMaster++; continue; }
                rows.Add(new
                {
                    partCode = code, partName = pm.PartName, unit = pm.Unit,
                    inQuantity = inAgg[code].Qty, outQuantity = outAgg[code].Qty,
                    soLanNhap = inAgg[code].Times, soLanXuat = outAgg[code].Times,
                });
            }

            // Giữ NGUYÊN hướng sắp của nguồn, kể cả chỗ nghi ngờ.
            var ordered = rows
                .OrderByDescending(r => (decimal)r.outQuantity)
                .ThenBy(r => (decimal)r.inQuantity)
                .ThenBy(r => (int)r.soLanXuat)
                .ThenByDescending(r => (int)r.soLanNhap)
                .ToList();
            var n = top ?? 0;
            var outRows = n > 0 ? ordered.Take(n).ToList() : ordered;

            return Results.Ok(new
            {
                count = outRows.Count, fromDate = f, toDate = to, top = n > 0 ? n : (int?)null,
                sortSpec = "outQuantity desc, inQuantity ASC, soLanXuat ASC, soLanNhap desc (nguyên văn nguồn)",
                sortDirectionSuspect = true,
                // ===== #791 bổ sung cho #417 =====
                sourceBakesTopTokenWithoutQuotes = "#791: cau cuoi viet select @Top * from #tbl_Rotate va cuoi ham StringUtils.Replace(..., \"@Top\", strTop) — @Top KHONG nam trong cap nhay => gia tri client duoc ghep thang thanh CU PHAP SQL. Nang hon #768 vi o do chuoi bi bake BEN TRONG nhay",
                sourceBakesThreeParamsInsideQuotes = "#791: and p.dealercode = @DealerCode (2 cho) va spi.DateIn/DateOut >= @FromDate / <= @ToDate deu bake TRONG nhay don — cung ho #768",
                sourceLosesLastDay = "#791: <= @ToDate tren cot DATETIME => phieu nhap/xuat luc 08:00 ngay ToDate KHONG duoc tinh (#415)",
                sourceHasTwoUselessOrderBy = "#791: select ... into #IN / #OUT ... group by t.Partid order by t.partid — ORDER BY tren SELECT INTO khong giu thu tu, va cau tra ve da co order by rieng => chi ton cong sap xep",
                whPairIsClean = "#791: ban _WH (WH.cs:7357-7580 md5 809f0c53) khac DUNG handle + ten ham + lop ma loi ErrCarSv_WH => LANH; ba cap _WH doc lien tiep: #788 lanh, #790 KHONG lanh, #791 lanh => phai diff TUNG cap",
                sortNote = "Chú thích đầu hàm ghi thứ tự ưu tiên 1..4 nhưng câu ORDER BY đảo chiều xen kẽ; "
                    + "riêng soLanXuat ASC xếp phụ tùng có ÍT lần xuất lên TRÊN — ngược nghĩa 'luân chuyển nhanh'. "
                    + "Giữ nguyên 1:1, KHÔNG tự sửa; cần người nắm nghiệp vụ chốt hướng đúng.",
                innerJoinDropped = new { inOnlyCount = inOnly.Count, outOnlyCount = outOnly.Count },
                inOnly, outOnly,
                innerJoinNote = "Nguồn nối TRONG #IN với #OUT ⇒ phụ tùng CHỈ NHẬP mà chưa xuất lần nào trong kỳ "
                    + "biến mất hoàn toàn — đúng nhóm hàng Ứ ĐỌNG, thứ đáng nhìn thấy nhất. Hàng bán từ tồn kỳ "
                    + "trước (kỳ này không nhập) cũng biến mất. Hai danh sách trên là phần bị loại.",
                distinctUndercountNote = "Nguồn select DISTINCT trên chín cột (gồm cả Quantity) RỒI mới sum/count "
                    + "⇒ hai dòng chi tiết cùng phiếu, cùng phụ tùng, CÙNG số lượng bị gộp làm một ⇒ tổng số lượng "
                    + "và số lần đều ĐẾM THIẾU. MiniHTC tái hiện đúng để số khớp WinForm.",
                droppedNotInMaster,
                deadLeftJoinNote = "left join ser_mst_part rồi đưa p.dealercode vào WHERE ⇒ LEFT join chết (lệ #414). "
                    + "and p.PartId is not null đặt sau nối TRONG là điều kiện THỪA.",
                statusLiteralNote = "sti.Status = '3' viết dạng CHUỖI ở đây, nhưng #415 cùng ý nghĩa lại viết = 3 dạng SỐ.",
                endDateExclusive = true,
                endDateNote = "Mốc <= toDate trên cột ngày ⇒ mất trọn ngày cuối nếu cột có phần giờ (lệ #415).",
                rows = outRows,
            });
        }).RequireAuthorization();


        // ===== 🔴 #1535 PHỤ TÙNG LUÂN CHUYỂN NHANH (bản KHO) `Ser_InvReportPartTopRotate_WH` =====
        // (`BizCarSv.WH.cs:6655-6900`, LIVE WS `HTCWSCarSv/WSCarSv.asmx.cs:30713` gọi THẲNG không hậu tố).
        // GREP TRƯỚC: Mini có `GET /api/report/part-top-rotate` (port `Ser_InvReportPartTopRotate` bản Main #417/#791)
        //   nhưng **KHÔNG** có route nào port bản KHO này (grep `Ser_InvReportPartTopRotate_WH` = 0 hit) ⇒ GAP thật.
        // 🔴 BẢN ANH EM của #417/#791: thân SQL GIỐNG HỆT bản Main (cùng #tbl_partin/#tbl_partout/#IN/#OUT/#tbl_Rotate,
        //   cùng `select @Top * from #tbl_Rotate`, cùng ORDER BY đảo chiều) — chỉ khác chạy trên `_dbWH` thay `_dbMain`.
        //   MiniHTC một CSDL ⇒ cùng kết quả; giữ HAI route riêng để phủ đủ hai WebMethod (bài học #560).
        // 🔴 `select @Top * from #tbl_Rotate` + `StringUtils.Replace(..., "@Top", strTop)` — `@Top` KHÔNG nằm trong cặp
        //   nháy ⇒ giá trị client ghép THẲNG thành cú pháp SQL (nặng hơn #768 vì ở đó chuỗi bị bake BÊN TRONG nháy).
        // 🔴 `and p.dealercode = '@DealerCode'` (2 chỗ) và `spi.DateIn/DateOut >= '@FromDate' / <= '@ToDate'` đều bake
        //   TRONG nháy đơn — cùng họ #768.
        // 🔴 `<= @ToDate` trên cột DATETIME ⇒ phiếu nhập/xuất lúc 08:00 ngày ToDate KHÔNG được tính (#415).
        // 🔴 `select ... into #IN / #OUT ... group by t.Partid order by t.partid` — ORDER BY trên SELECT INTO không giữ
        //   thứ tự, và câu trả về đã có order by riêng ⇒ chỉ tốn công sắp xếp.
        // 🔴 Nối TRONG `#IN t1 join #OUT t2` ⇒ phụ tùng CHỈ NHẬP mà chưa xuất lần nào trong kỳ biến mất hoàn toàn.
        // 🔴 `select DISTINCT` trên chín cột (gồm cả Quantity) RỒI mới sum/count ⇒ hai dòng chi tiết cùng phiếu, cùng
        //   phụ tùng, CÙNG số lượng bị gộp làm một ⇒ tổng số lượng và số lần đều ĐẾM THIẾU.
        // ⚠️ `Ser_Inv_StockIn.Status`/`Ser_Inv_StockOut.Status` = '3' viết dạng CHUỖI ở đây.
        // Entity `PartInstance`/`PartStockIn`/`PartStockOut`/`ServicePart` đã đủ cột ⇒ KHÔNG cần §12.
        app.MapGet("/api/report/part-top-rotate-wh", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, int? top, string? dealer) =>
        {
            var f = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;

            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId
                    && (dealer == null || x.DealerCode == dealer)).AsNoTracking().ToListAsync();
            var stockIns = (await db.PartStockIns.Where(s => s.OrgId == t.OrgId && s.Status == "3")
                .Select(s => s.Id).ToListAsync()).ToHashSet();
            var stockOuts = (await db.PartStockOuts.Where(s => s.OrgId == t.OrgId && s.Status == "3")
                .Select(s => s.Id).ToListAsync()).ToHashSet();
            var partMaster = (await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PartCode, p.PartName, p.Unit }).ToListAsync())
                .GroupBy(p => p.PartCode).ToDictionary(g => g.Key, g => g.First());

            // --- #tbl_partin: DISTINCT trên bộ cột gồm cả Quantity ⇒ gộp dòng trùng (nguồn đếm thiếu).
            var inKeys = inst.Where(x => x.StockInId != null && stockIns.Contains(x.StockInId!.Value)
                    && x.DateIn != null && x.DateIn >= f && x.DateIn <= to)
                .Select(x => new { x.PartCode, x.StockInId, x.Quantity, x.DateIn })
                .Distinct().ToList();
            var outKeys = inst.Where(x => x.StockOutId != null && stockOuts.Contains(x.StockOutId!.Value)
                    && x.DateOut != null && x.DateOut >= f && x.DateOut <= to)
                .Select(x => new { x.PartCode, x.StockOutId, x.Quantity, x.DateOut })
                .Distinct().ToList();

            var inAgg = inKeys.GroupBy(x => x.PartCode).ToDictionary(g => g.Key,
                g => new { Qty = g.Sum(x => x.Quantity), Times = g.Count() });
            var outAgg = outKeys.GroupBy(x => x.PartCode).ToDictionary(g => g.Key,
                g => new { Qty = g.Sum(x => x.Quantity), Times = g.Count() });

            // 🔴 Nối TRONG: chỉ giữ phụ tùng CÓ CẢ nhập LẪN xuất trong kỳ.
            var both = inAgg.Keys.Intersect(outAgg.Keys).ToList();
            var inOnly = inAgg.Keys.Except(outAgg.Keys).OrderBy(x => x).ToList();
            var outOnly = outAgg.Keys.Except(inAgg.Keys).OrderBy(x => x).ToList();

            var droppedNotInMaster = 0;
            var rows = new List<dynamic>();
            foreach (var code in both)
            {
                if (!partMaster.TryGetValue(code, out var pm)) { droppedNotInMaster++; continue; }
                rows.Add(new
                {
                    partCode = code, partName = pm.PartName, unit = pm.Unit,
                    inQuantity = inAgg[code].Qty, outQuantity = outAgg[code].Qty,
                    soLanNhap = inAgg[code].Times, soLanXuat = outAgg[code].Times,
                });
            }

            // Giữ NGUYÊN hướng sắp của nguồn, kể cả chỗ nghi ngờ.
            var ordered = rows
                .OrderByDescending(r => (decimal)r.outQuantity)
                .ThenBy(r => (decimal)r.inQuantity)
                .ThenBy(r => (int)r.soLanXuat)
                .ThenByDescending(r => (int)r.soLanNhap)
                .ToList();
            var n = top ?? 0;
            var outRows = n > 0 ? ordered.Take(n).ToList() : ordered;

            return Results.Ok(new
            {
                count = outRows.Count, fromDate = f, toDate = to, top = n > 0 ? n : (int?)null,
                // ===== #1535 =====
                onlyLiveConfirmed1535 = "#1535: Ser_InvReportPartTopRotate_WH — BizCarSv.WH.cs:6655, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:30713 (goi thang khong hau to)",
                siblingOf417ButWh = "BAN ANH EM cua #417/#791: than SQL GIONG HET ban Main (cung #tbl_partin/#tbl_partout/#IN/#OUT/#tbl_Rotate, cung select @Top * from #tbl_Rotate, cung ORDER BY dao chieu) — chi khac chay tren _dbWH thay _dbMain. MiniHTC mot CSDL => cung ket qua; giu HAI route rieng de phu du hai WebMethod (bai hoc #560)",
                sourceBakesTopTokenWithoutQuotes = "select @Top * from #tbl_Rotate + StringUtils.Replace(..., @Top, strTop) — @Top KHONG nam trong cap nhay => gia tri client ghep THANG thanh cu phap SQL (nang hon #768 vi o do chuoi bi bake BEN TRONG nhay)",
                sourceBakesThreeParamsInsideQuotes = "and p.dealercode = @DealerCode (2 cho) va spi.DateIn/DateOut >= @FromDate / <= @ToDate deu bake TRONG nhay don — cung ho #768",
                sourceLosesLastDay = "<= @ToDate tren cot DATETIME => phieu nhap/xuat luc 08:00 ngay ToDate KHONG duoc tinh (#415)",
                sourceHasTwoUselessOrderBy = "select ... into #IN / #OUT ... group by t.Partid order by t.partid — ORDER BY tren SELECT INTO khong giu thu tu, va cau tra ve da co order by rieng => chi ton cong sap xep",
                sortSpec = "outQuantity desc, inQuantity ASC, soLanXuat ASC, soLanNhap desc (nguyen van nguon)",
                sortDirectionSuspect = true,
                innerJoinDropped = new { inOnlyCount = inOnly.Count, outOnlyCount = outOnly.Count },
                inOnly, outOnly,
                innerJoinNote = "Nguon noi TRONG #IN voi #OUT => phu tung CHI NHAP ma chua xuat lan nao trong ky bien mat hoan toan — dung nhom hang U DONG, thu dang nhin thay nhat. Hang ban tu ton ky truoc (ky nay khong nhap) cung bien mat. Hai danh sach tren la phan bi loai.",
                distinctUndercountNote = "Nguon select DISTINCT tren chin cot (gom ca Quantity) ROI moi sum/count => hai dong chi tiet cung phieu, cung phu tung, CUNG so luong bi gop lam mot => tong so luong va so lan deu DEM THIEU. MiniHTC tai hien dung de so khop WinForm.",
                droppedNotInMaster,
                deadLeftJoinNote = "left join ser_mst_part roi dua p.dealercode vao WHERE => LEFT join chet (le #414). and p.PartId is not null dat sau noi TRONG la dieu kien THUA.",
                statusLiteralNote = "sti.Status = '3' viet dang CHUOI o day, nhung #415 cung y nghia lai viet = 3 dang SO.",
                endDateExclusive = true,
                endDateNote = "Moc <= toDate tren cot ngay => mat tron ngay cuoi neu cot co phan gio (le #415).",
                twoTreesDiffer = "3B: ban V20.2023.Release cua Ser_InvReportPartTopRotate_WH la HAM KHAC HAN (bao cao lich su gia nhap Ser_ReportHistoryCost_WH). Port theo cay CHUAN V20.",
                rows = outRows,
            });
        }).RequireAuthorization();


        // ===== 🔴 #1525 KHÁCH HÀNG KHÔNG QUAY LẠI — `Ser_ReportCustomerNotBack_WH` =====
        // Nguồn: `BizCarSv.Service.Report.cs:5844 Ser_ReportCustomerNotBack_WH` (LIVE, WS
        //   `HTCWSCarSv/WSCarSv.asmx.cs:24737` gọi bản trần). Endpoint: `GET /api/report/customer-not-back`.
        // ⚠️ GREP TRƯỚC: Mini có nhiều route `/api/report/...` nhưng **KHÔNG** có route nào port hàm này
        //   (grep `Ser_ReportCustomerNotBack` = 0 hit) ⇒ GAP thật.
        // 🔴 GUARD `strDateCount` ∈ {6,12,24,36} — ngoài tập này ném `Ser_ReportCustomerNotBack_InputInvalid_DateCount`.
        //   Mốc lọc: `strDateSelect = now.AddDays(-dateCount*30).ToString("yyyy-MM-dd 00:00:00")` (30 ngày/tháng).
        // 🔴 `#tblCustomerAndCar`: `Ser_Car t inner join Ser_Customer f on t.CusID = f.CusID`
        //   lọc `t.CurrentServiceDate <= @strDate` AND `f.DealerCode = @strDealerCode` AND `f.IsActive = @strIsActive` (= "1").
        //   ⇒ xe CHƯA từng vào xưởng (`CurrentServiceDate` NULL) bị loại (so sánh NULL).
        // 🔴 Câu kết quả nối TRONG 6 bảng: `Ser_Customer f` · `Mst_Dealer mstd` · `Mst_District md` ·
        //   `Mst_Province mp` · `Ser_Car sc` · `Ser_MST_Model smm` ⇒ thiếu bất kỳ danh mục nào thì dòng BIẾN MẤT.
        //   Cột: `f.DealerCode, mstd.DealerName, f.CusName, f.Mobile, f.Address, f.DistrictCode, md.DistrictName,
        //   f.ProvinceCode, mp.ProvinceName, sc.PlateNo, sc.FrameNo, sc.ModelID, smm.ModelName, sc.ColorCode,
        //   sc.WarrantyExpiresDate, sc.CurrentKm, sc.CurrentServiceDate`.
        // ⚠️ Nguồn KHÔNG `ORDER BY` ⇒ Mini sắp tường minh theo (DealerCode, CusName, PlateNo).
        // ⚠️ `Ser_Car.ModelID` → Mini `ServiceCar.ModelCode`; `Ser_Customer.CusID` → Mini `ServiceCustomer.CusCode`.
        app.MapGet("/api/report/customer-not-back", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? dateCount) =>
        {
            var dc = (dateCount ?? "").Trim();
            if (dc != "6" && dc != "12" && dc != "24" && dc != "36")
                return Results.BadRequest(new { error = "Ser_ReportCustomerNotBack_InputInvalid_DateCount", dateCount = dc });
            var cut = DateTime.Now.AddDays(0 - Convert.ToInt16(dc) * 30);

            var cars = await db.ServiceCars.Where(x => x.OrgId == t.OrgId
                    && x.CurrentServiceDate != null && x.CurrentServiceDate <= cut).AsNoTracking().ToListAsync();
            var custs = await db.ServiceCustomers.Where(x => x.OrgId == t.OrgId
                    && (dealerCode == null || x.DealerCode == dealerCode)
                    && x.FlagActive == "1").AsNoTracking().ToListAsync();
            var custByCode = custs.GroupBy(x => x.CusCode).ToDictionary(g => g.Key, g => g.First());

            // #tblCustomerAndCar: inner join Ser_Car t / Ser_Customer f on t.CusID = f.CusID.
            var pairs = cars.Where(c => c.CusID != null && custByCode.ContainsKey(c.CusID!))
                .Select(c => new { Car = c, Cus = custByCode[c.CusID!] }).ToList();

            var dealers = (await db.Dealers.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => x.DealerCode).ToDictionary(g => g.Key, g => g.First());
            var districts = (await db.MstDistricts.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => x.DistrictCode).ToDictionary(g => g.Key, g => g.First());
            var provinces = (await db.MstProvinces.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => x.ProvinceCode).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.ServiceModels.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => x.ModelCode).ToDictionary(g => g.Key, g => g.First());

            var droppedNoDealer = 0; var droppedNoDistrict = 0; var droppedNoProvince = 0; var droppedNoModel = 0;
            var rows = new List<object>();
            foreach (var p in pairs)
            {
                var cus = p.Cus; var car = p.Car;
                if (cus.DealerCode == null || !dealers.TryGetValue(cus.DealerCode, out var dl)) { droppedNoDealer++; continue; }
                if (cus.DistrictCode == null || !districts.TryGetValue(cus.DistrictCode, out var dt)) { droppedNoDistrict++; continue; }
                if (cus.ProvinceCode == null || !provinces.TryGetValue(cus.ProvinceCode, out var pv)) { droppedNoProvince++; continue; }
                if (car.ModelCode == null || !models.TryGetValue(car.ModelCode, out var md)) { droppedNoModel++; continue; }
                rows.Add(new
                {
                    dealerCode = cus.DealerCode, dealerName = dl.DealerName,
                    cusName = cus.CusName, mobile = cus.Mobile, address = cus.Address,
                    districtCode = cus.DistrictCode, districtName = dt.DistrictName,
                    provinceCode = cus.ProvinceCode, provinceName = pv.ProvinceName,
                    plateNo = car.PlateNo, frameNo = car.FrameNo, modelId = car.ModelCode, modelName = md.ModelName,
                    colorCode = car.ColorCode, warrantyExpiresDate = car.WarrantyExpiresDate,
                    currentKm = car.CurrentKm, currentServiceDate = car.CurrentServiceDate,
                });
            }
            var ordered = rows.OrderBy(r => ((dynamic)r).dealerCode).ThenBy(r => ((dynamic)r).cusName)
                .ThenBy(r => ((dynamic)r).plateNo).ToList();

            return Results.Ok(new
            {
                count = ordered.Count, dealerCode, dateCount = dc, cutDate = cut,
                sourceHasNoOrderBy = true,
                innerJoinDropsRows = new { droppedNoDealer, droppedNoDistrict, droppedNoProvince, droppedNoModel },
                innerJoinNote = "Nguồn nối TRONG 6 bảng (Ser_Customer/Mst_Dealer/Mst_District/Mst_Province/Ser_Car/Ser_MST_Model) "
                    + "⇒ thiếu bất kỳ danh mục nào thì dòng BIẾN MẤT im lặng. Bốn bộ đếm trên là phần bị loại.",
                nullCurrentServiceDateDropped = "Xe CHƯA từng vào xưởng (CurrentServiceDate NULL) bị loại bởi so sánh <= @strDate.",
                rows = ordered,
            });
        }).RequireAuthorization();


        // ===== 🔴 #1526 LỊCH SỬ GIÁ NHẬP PHỤ TÙNG — `Ser_ReportHistoryCost_WH` =====
        // Nguồn: `BizCarSv.WH.cs:5911 Ser_ReportHistoryCost_WH` (LIVE, WS `HTCWSCarSv/WSCarSv.asmx.cs:31044`
        //   gọi bản trần). Endpoint: `GET /api/report/history-cost`.
        // ⚠️ GREP TRƯỚC: Mini có nhiều route `/api/report/...` nhưng **KHÔNG** có route nào port hàm này
        //   (grep `Ser_ReportHistoryCost` = 0 hit) ⇒ GAP thật.
        // 🔴 GUARD `CheckPartNotFound(_dbWH, ..., strPartCode, strDealerCode)` — phụ tùng PHẢI tồn tại theo
        //   (PartCode, DealerCode); tra ra `strPartID` rồi mới lọc `spi.PartID='@PartID'`.
        // 🔴 Bảng 1 `Ser_ReportHistoryCost`: `ser_inv_partInstance spi` LEFT JOIN `Ser_Inv_StockInDetail sid`
        //   (on StockInID + DealerCode + PartID) JOIN `Ser_Inv_StockIn si` (on StockInID + DealerCode)
        //   lọc `spi.DateIn >= @FromDate and <= @ToDate` AND `spi.DealerCode = @DealerCode` AND `spi.PartID='@PartID'`
        //   AND `spi.Status not in ('4','5')` AND `si.Status not in ('4','5')`
        //   group by `spi.PartID, spi.LocationID, spi.StockInID, spi.StockInNo, spi.SIPrice, spi.DateIn`.
        //   Cột: `PartID, RefID (StockInID), RefNo (StockInNo), RefDate (DateIn), Remark = N'Nhập kho', LocationID,
        //   SLN (sum Quantity), TGN (sum Quantity*SIPrice + Quantity*SIPrice*0.01*VAT), Price (SIPrice)`.
        // 🔴 Bảng 2 `Ser_Mst_Part`: `PartID, PartCode, VieName, Unit, isnull(Location,'') Location` theo `PartID`.
        // ⚠️ `Ser_Inv_StockInDetail.VAT` → Mini `ServiceStockInLine.Vat`; `Ser_Inv_PartInstance.SIPrice` → `PartInstance.SIPrice`.
        // ⚠️ Nguồn KHÔNG `ORDER BY` ⇒ Mini sắp tường minh theo (RefDate, RefNo).
        app.MapGet("/api/report/history-cost", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? partCode, DateTime? fromDate, DateTime? toDate) =>
        {
            var dl = (dealerCode ?? "").Trim();
            var pc = (partCode ?? "").Trim();
            var f = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;

            // CheckPartNotFound: phụ tùng phải tồn tại theo (PartCode, DealerCode).
            var part = await db.ServiceParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.PartCode == pc && x.DealerCode == dl);
            if (part is null)
                return Results.BadRequest(new { error = "Ser_ReportHistoryCost_CheckPartNotFound", partCode = pc, dealerCode = dl });
            var partId = part.PartID;

            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId
                    && x.DealerCode == dl && x.PartID == partId
                    && x.DateIn != null && x.DateIn >= f && x.DateIn <= to
                    && x.Status != "4" && x.Status != "5")
                .AsNoTracking().ToListAsync();
            var stockInIds = inst.Where(x => x.StockInId != null).Select(x => x.StockInId!.Value).Distinct().ToList();
            var heads = (await db.ServiceStockIns.Where(s => s.OrgId == t.OrgId && stockInIds.Contains(s.Id)
                    && s.DealerCode == dl && s.Status != "4" && s.Status != "5").AsNoTracking().ToListAsync())
                .ToDictionary(s => s.Id);
            var lines = (await db.ServiceStockInLines.Where(l => l.OrgId == t.OrgId && stockInIds.Contains(l.ServiceStockInId)
                    && l.DealerCode == dl && l.PartID == partId).AsNoTracking().ToListAsync())
                .GroupBy(l => l.ServiceStockInId).ToDictionary(g => g.Key, g => g.First());

            // group by (PartID, LocationID, StockInID, StockInNo, SIPrice, DateIn)
            var groups = inst.Where(x => x.StockInId != null && heads.ContainsKey(x.StockInId!.Value))
                .GroupBy(x => new { x.PartID, x.LocationID, x.StockInId, x.StockInNo, x.SIPrice, x.DateIn })
                .Select(g =>
                {
                    var head = heads[g.Key.StockInId!.Value];
                    var line = lines.TryGetValue(g.Key.StockInId!.Value, out var ln) ? ln : null;
                    var vat = line?.Vat ?? 0m;
                    var sln = g.Sum(x => x.Quantity);
                    var price = g.Key.SIPrice ?? 0m;
                    var tgn = g.Sum(x => x.Quantity * (x.SIPrice ?? 0m)) + g.Sum(x => x.Quantity * (x.SIPrice ?? 0m)) * 0.01m * vat;
                    return new
                    {
                        partId = g.Key.PartID, refId = g.Key.StockInId, refNo = g.Key.StockInNo,
                        refDate = g.Key.DateIn, remark = "Nhập kho", locationId = g.Key.LocationID,
                        sln, tgn, price,
                    };
                })
                .OrderBy(r => r.refDate).ThenBy(r => r.refNo).ToList();

            return Results.Ok(new
            {
                count = groups.Count, dealerCode = dl, partCode = pc, fromDate = f, toDate = to,
                sourceHasNoOrderBy = true,
                part = new { part.PartID, part.PartCode, vieName = part.PartName, part.Unit, location = part.Location ?? "" },
                rows = groups,
            });
        }).RequireAuthorization();


        app.MapGet("/api/report/part-top-profit", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, int? top, string? dealer, string? costingMethod) =>
        {
            var f = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;
            var mcc = (costingMethod ?? "FIFO").Trim().ToUpperInvariant();

            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId
                    && (dealer == null || x.DealerCode == dealer)
                    && x.Status != "4" && x.Status != "5"          // danh sách ĐEN, không phải trắng
                    && x.StockOutNo != null                        // `like '%%'` loại NULL ⇒ chỉ lô ĐÃ XUẤT
                    && x.DateOut != null && x.DateOut >= f && x.DateOut <= to
                    && x.DateIn != null && x.DateIn <= to)
                .AsNoTracking().ToListAsync();

            var inLines = (await db.PartStockInLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(l => l.StockInId + "|" + l.PartCode).ToDictionary(g => g.Key, g => g.First());
            var outLines = (await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(l => l.StockOutId + "|" + l.PartCode).ToDictionary(g => g.Key, g => g.First());
            var partMaster = (await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PartCode, p.PartName, p.Unit }).ToListAsync())
                .GroupBy(p => p.PartCode).ToDictionary(g => g.Key, g => g.First());

            var droppedNotInMaster = 0;
            var rows = new List<dynamic>();
            foreach (var g in inst.GroupBy(x => x.PartCode))
            {
                // LEFT join chết: nguồn đưa p.Dealercode vào WHERE ⇒ không có trong danh mục là MẤT DÒNG.
                if (!partMaster.TryGetValue(g.Key, out var pm)) { droppedNotInMaster++; continue; }

                decimal cost = 0m, sale = 0m;
                foreach (var x in g)
                {
                    inLines.TryGetValue(x.StockInId + "|" + x.PartCode, out var il);
                    outLines.TryGetValue(x.StockOutId + "|" + x.PartCode, out var ol);
                    var inPrice = il?.Price ?? x.SIPrice ?? 0m;      // isnull(sidd.Price, isnull(pf.SIPrice,0))
                    var inVat = il?.VAT ?? 0m;
                    var outPrice = ol?.Price ?? x.SOPrice ?? 0m;
                    var outVat = (ol?.VAT ?? 0m);
                    cost += inPrice * x.Quantity + inVat * 0.01m * inPrice * x.Quantity;
                    sale += outPrice * x.Quantity + outVat * 0.01m * outPrice * x.Quantity;
                }

                rows.Add(new
                {
                    partCode = g.Key, partName = pm.PartName, unit = pm.Unit,
                    tongGiaNhap = cost, tongGiaBan = sale, profit = sale - cost,
                    // Con số mà NGUỒN sẽ ra nếu đại lý không dùng FIFO: giá vốn coi như 0.
                    profitIfSourceBehaviour = mcc == "FIFO" ? sale - cost : sale,
                    instanceCount = g.Count(),
                });
            }

            // Nguồn CÓ order by Profit desc, partcode — giữ đúng.
            var ordered = rows.OrderByDescending(r => (decimal)r.profit).ThenBy(r => (string)r.partCode).ToList();
            var n = top ?? 0;
            var outRows = n > 0 ? ordered.Take(n).ToList() : ordered;

            return Results.Ok(new
            {
                count = outRows.Count, fromDate = f, toDate = to, top = n > 0 ? n : (int?)null,
                costingMethod = mcc,
                zeroCostFallback = mcc != "FIFO",
                zeroCostNote = mcc != "FIFO"
                    ? "NGUỒN sẽ trả TongGiaNhap = 0 vì tham số MCC của đại lý không phải FIFO (nhánh bình quân "
                      + "gia quyền đã bị COMMENT) ⇒ toàn bộ doanh thu bị báo là lợi nhuận. MiniHTC VẪN tính giá "
                      + "vốn thật (cột profit); xem profitIfSourceBehaviour để biết con số nguồn sẽ ra."
                    : "MCC = FIFO ⇒ nguồn và MiniHTC tính giống nhau.",
                // ===== #418 ĐỐI CHIẾU TWIN `_WH` — lần này GIỐNG HỆT, và đó cũng là một kết quả =====
                // Diff `Ser_InvReportPartTopProfit` (`Inventory.Report.cs:6729-6901`, 164 dòng sau khi bỏ
                //   khoảng trắng) với `Ser_InvReportPartTopProfit_WH` (`WH.cs:7581-7750`, 162 dòng):
                //   khác biệt còn lại **chỉ là hai dòng đánh dấu `#region`**, ngoài phần định tuyến CSDL.
                // 📌 Kiểm bằng ĐẾM CHUỖI (lệ #413 — đừng đọc lướt), năm mốc đều 1=1 ở cả hai bản:
                //   `Else '0'` · `paramcode='MCC'` · `like '%%'` · `GetAverageCost` · `order by Profit desc`.
                //   ⇒ **Lỗi giá vốn = 0 khi không FIFO có ở CẢ HAI bản** — không phải chỉ bản Main.
                //     Chuyển sang màn kho cũng không thoát; sửa thì phải sửa cả hai.
                // 📊 Thống kê twin `_WH` tới #418: giống hệt ở #406, #407, #409, #418 · lệch thật ở #378, #413.
                //   4/6 giống — nhưng 2 lần lệch đều là lệch NGHIỆP VỤ nặng, nên vẫn phải diff từng hàm.
                whTwinIdentical = true,
                whTwinNote = "Ser_InvReportPartTopProfit_WH (WH.cs:7581) diff với bản Main chỉ còn hai dòng "
                    + "#region ngoài phần định tuyến CSDL. Đếm chuỗi: Else '0' / paramcode='MCC' / like '%%' / "
                    + "GetAverageCost / order by Profit desc đều 1=1 hai bên ⇒ LỖI GIÁ VỐN = 0 CÓ Ở CẢ HAI BẢN, "
                    + "sửa thì phải sửa cả hai. Không cần tham số scope cho báo cáo này.",
                orderByNote = "Hàm này CÓ order by Profit desc, partcode trong chính câu lấy TOP ⇒ KHÔNG dính "
                    + "lỗi thiếu ORDER BY của #415. Hai báo cáo sinh đôi về hình thức, chỉ một cái hỏng.",
                soldOnlyNote = "Nguồn lọc StockOutNo like '%%' — trông như không lọc, nhưng like LOẠI NULL "
                    + "⇒ thực chất chỉ lấy lô ĐÃ XUẤT.",
                droppedNotInMaster,
                droppedNotInMasterNote = droppedNotInMaster > 0
                    ? "Phụ tùng không có trong danh mục bị loại: nguồn left join ser_mst_part rồi đưa "
                      + "p.Dealercode vào WHERE ⇒ LEFT join chết (lệ #414)."
                    : null,
                statusBlacklistNote = "Status not in ('4','5') là danh sách ĐEN — mã lạ hoặc NULL VẪN được tính.",
                dateNote = "Ba mốc cùng lúc: DateOut trong khoảng, VÀ DateIn <= toDate (lô nhập sau kỳ bị loại).",
                priceFallbackNote = "Giá lấy dòng chi tiết phiếu trước, không có mới lấy giá lưu ở lô "
                    + "(isnull(sidd.Price, isnull(pf.SIPrice,0))) — hai nguồn giá cho cùng một lô.",
                rows = outRows,
            });
        }).RequireAuthorization();


        // #1537 — Ser_InvReportPartTopProfit_WH (bản KHO) — WebMethod LIVE riêng, chưa từng có route.
        //   WS `HTCWSCarSv/WSCarSv.asmx.cs:30630` gọi THẲNG biz `Ser_InvReportPartTopProfit_WH`
        //   (`BizCarSv.WH.cs:6879`). Đây là ANH EM của `/api/report/part-top-profit` (#418, bản Main
        //   `Ser_InvReportPartTopProfit`, `Inventory.Report.cs:5929`). Diff hai thân hàm (đã bỏ khoảng
        //   trắng): GIỐNG HỆT ngoài phần định tuyến CSDL (`_dbDealer` vs `_dbWH`) + tên hàm/mã lỗi.
        //   MiniHTC một CSDL ⇒ cùng kết quả; giữ HAI route riêng để phủ đủ hai WebMethod (bài học #560).
        app.MapGet("/api/report/part-top-profit-wh", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, int? top, string? dealer, string? costingMethod) =>
        {
            var f = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;
            var mcc = (costingMethod ?? "FIFO").Trim().ToUpperInvariant();

            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId
                    && (dealer == null || x.DealerCode == dealer)
                    && x.Status != "4" && x.Status != "5"          // danh sách ĐEN, không phải trắng
                    && x.StockOutNo != null                        // `like '%%'` loại NULL ⇒ chỉ lô ĐÃ XUẤT
                    && x.DateOut != null && x.DateOut >= f && x.DateOut <= to
                    && x.DateIn != null && x.DateIn <= to)
                .AsNoTracking().ToListAsync();

            var inLines = (await db.PartStockInLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(l => l.StockInId + "|" + l.PartCode).ToDictionary(g => g.Key, g => g.First());
            var outLines = (await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(l => l.StockOutId + "|" + l.PartCode).ToDictionary(g => g.Key, g => g.First());
            var partMaster = (await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PartCode, p.PartName, p.Unit }).ToListAsync())
                .GroupBy(p => p.PartCode).ToDictionary(g => g.Key, g => g.First());

            var droppedNotInMaster = 0;
            var rows = new List<dynamic>();
            foreach (var g in inst.GroupBy(x => x.PartCode))
            {
                // LEFT join chết: nguồn đưa p.Dealercode vào WHERE ⇒ không có trong danh mục là MẤT DÒNG.
                if (!partMaster.TryGetValue(g.Key, out var pm)) { droppedNotInMaster++; continue; }

                decimal cost = 0m, sale = 0m;
                foreach (var x in g)
                {
                    inLines.TryGetValue(x.StockInId + "|" + x.PartCode, out var il);
                    outLines.TryGetValue(x.StockOutId + "|" + x.PartCode, out var ol);
                    var inPrice = il?.Price ?? x.SIPrice ?? 0m;      // isnull(sidd.Price, isnull(pf.SIPrice,0))
                    var inVat = il?.VAT ?? 0m;
                    var outPrice = ol?.Price ?? x.SOPrice ?? 0m;
                    var outVat = (ol?.VAT ?? 0m);
                    cost += inPrice * x.Quantity + inVat * 0.01m * inPrice * x.Quantity;
                    sale += outPrice * x.Quantity + outVat * 0.01m * outPrice * x.Quantity;
                }

                rows.Add(new
                {
                    partCode = g.Key, partName = pm.PartName, unit = pm.Unit,
                    tongGiaNhap = cost, tongGiaBan = sale, profit = sale - cost,
                    // Con số mà NGUỒN sẽ ra nếu đại lý không dùng FIFO: giá vốn coi như 0.
                    profitIfSourceBehaviour = mcc == "FIFO" ? sale - cost : sale,
                    instanceCount = g.Count(),
                });
            }

            // Nguồn CÓ order by Profit desc, partcode — giữ đúng.
            var ordered = rows.OrderByDescending(r => (decimal)r.profit).ThenBy(r => (string)r.partCode).ToList();
            var n = top ?? 0;
            var outRows = n > 0 ? ordered.Take(n).ToList() : ordered;

            return Results.Ok(new
            {
                count = outRows.Count, fromDate = f, toDate = to, top = n > 0 ? n : (int?)null,
                costingMethod = mcc,
                zeroCostFallback = mcc != "FIFO",
                zeroCostNote = mcc != "FIFO"
                    ? "NGUỒN sẽ trả TongGiaNhap = 0 vì tham số MCC của đại lý không phải FIFO (nhánh bình quân "
                      + "gia quyền đã bị COMMENT) ⇒ toàn bộ doanh thu bị báo là lợi nhuận. MiniHTC VẪN tính giá "
                      + "vốn thật (cột profit); xem profitIfSourceBehaviour để biết con số nguồn sẽ ra."
                    : "MCC = FIFO ⇒ nguồn và MiniHTC tính giống nhau.",
                onlyLiveConfirmed1537 = "#1537: Ser_InvReportPartTopProfit_WH — BizCarSv.WH.cs:6879, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:30630 (goi thang khong hau to)",
                whTwinIdentical = true,
                whTwinNote = "Ser_InvReportPartTopProfit_WH (WH.cs:6879) diff với bản Main (Inventory.Report.cs:5929) "
                    + "GIỐNG HỆT ngoài phần định tuyến CSDL (_dbDealer vs _dbWH) + tên hàm/mã lỗi. Đếm chuỗi: "
                    + "Else '0' / paramcode='MCC' / like '%%' / GetAverageCost / order by Profit desc đều 1=1 hai bên "
                    + "⇒ LỖI GIÁ VỐN = 0 CÓ Ở CẢ HAI BẢN, sửa thì phải sửa cả hai.",
                orderByNote = "Hàm này CÓ order by Profit desc, partcode trong chính câu lấy TOP ⇒ KHÔNG dính "
                    + "lỗi thiếu ORDER BY của #415.",
                soldOnlyNote = "Nguồn lọc StockOutNo like '%%' — trông như không lọc, nhưng like LOẠI NULL "
                    + "⇒ thực chất chỉ lấy lô ĐÃ XUẤT.",
                droppedNotInMaster,
                droppedNotInMasterNote = droppedNotInMaster > 0
                    ? "Phụ tùng không có trong danh mục bị loại: nguồn left join ser_mst_part rồi đưa "
                      + "p.Dealercode vào WHERE ⇒ LEFT join chết (lệ #414)."
                    : null,
                statusBlacklistNote = "Status not in ('4','5') là danh sách ĐEN — mã lạ hoặc NULL VẪN được tính.",
                dateNote = "Ba mốc cùng lúc: DateOut trong khoảng, VÀ DateIn <= toDate (lô nhập sau kỳ bị loại).",
                priceFallbackNote = "Giá lấy dòng chi tiết phiếu trước, không có mới lấy giá lưu ở lô "
                    + "(isnull(sidd.Price, isnull(pf.SIPrice,0))) — hai nguồn giá cho cùng một lô.",
                rows = outRows,
            });
        }).RequireAuthorization();


        app.MapGet("/api/report/part-top-revenue", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, int? top, string? warehouse) =>
        {
            var f = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;   // ⚠️ nguồn coi là 00:00:00 của ngày này

            var outs = await db.PartStockOuts.Where(s => s.OrgId == t.OrgId && s.Status == "3"
                    && (warehouse == null || s.WarehouseCode == warehouse))
                .Select(s => new { s.Id, s.StockOutDate }).ToListAsync();
            // Đúng nguồn: mốc trên so với 00:00 của ngày kết thúc ⇒ loại phiếu trong ngày cuối sau 0 giờ.
            var okIds = outs.Where(s => s.StockOutDate >= f && s.StockOutDate <= to)
                .Select(s => s.Id).ToHashSet();
            var excludedOnEndDate = outs.Count(s => s.StockOutDate.Date == to && s.StockOutDate > to);

            var lines = await db.PartStockOutLines
                .Where(l => l.OrgId == t.OrgId && okIds.Contains(l.StockOutId)).AsNoTracking().ToListAsync();

            var partNames = (await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PartCode, p.PartName, p.Unit }).ToListAsync())
                .GroupBy(p => p.PartCode).ToDictionary(g => g.Key, g => g.First());

            // Amount = giá*SL + giá*SL*VAT/100 (VAT là PHẦN TRĂM). AmountNoVat của nguồn là cột CHẾT.
            var grouped = lines.GroupBy(l => l.PartCode).Select(g => new
            {
                partCode = g.Key,
                partName = partNames.TryGetValue(g.Key, out var pn) ? pn.PartName : null,
                unit = partNames.TryGetValue(g.Key, out var pu) ? pu.Unit : null,
                amountFinal = g.Sum(l => (l.Price ?? 0) * l.Quantity
                                       + (l.Price ?? 0) * l.Quantity * (l.VAT) / 100m),
                lineCount = g.Count(),
            }).Where(x => x.amountFinal > 0).ToList();

            var notInMaster = grouped.Where(x => x.partName == null).Select(x => x.partCode).ToList();

            // 📌 CỐ Ý LỆCH: sắp giảm dần rồi mới cắt N. Nguồn KHÔNG sắp ⇒ trả N dòng bất kỳ.
            var n = top ?? 0;
            var ordered = grouped.OrderByDescending(x => x.amountFinal).ToList();
            var rows = n > 0 ? ordered.Take(n).ToList() : ordered;   // ô trống ⇒ nguồn trả TOÀN BỘ

            return Results.Ok(new
            {
                count = rows.Count, fromDate = f, toDate = to, top = n > 0 ? n : (int?)null,
                grandTotal = rows.Sum(x => x.amountFinal),
                sourceHasNoOrderBy = true,
                orderByNote = "Câu lấy TOP của nguồn KHÔNG có ORDER BY (hai ORDER BY phía trước nằm trên "
                    + "SELECT INTO nên vô nghĩa) ⇒ WinForm trả N dòng BẤT KỲ, không phải N dòng doanh thu cao "
                    + "nhất. MiniHTC CỐ Ý sắp giảm dần rồi mới cắt — số hai bên có thể KHÁC nhau.",
                emptyTopReturnsAllNote = "Ô Top để trống ⇒ nguồn sinh \"select  * from …\" ⇒ trả TOÀN BỘ, "
                    + "không giới hạn. MiniHTC giữ đúng: không truyền top thì trả hết.",
                sqlInjectionNote = "Nguồn ghép \"Top \" + nội dung ô nhập rồi Replace thẳng vào SQL — không kiểm "
                    + "số, không tham số hoá.",
                endDateExclusive = true,
                endDateNote = "Nguồn so StockOutTime <= 'yyyy-MM-dd' (ngầm 00:00:00) ⇒ phiếu xuất trong NGÀY "
                    + "CUỐI sau 0 giờ bị loại — lệch một ngày, im lặng.",
                excludedOnEndDate,
                statusNote = "Lọc sto.Status = 3 — trạng thái bằng SỐ, khác các bảng dùng mã chữ cùng hệ.",
                deadColumnNote = "Nguồn tính AmountNoVat ở bảng tạm rồi không bao giờ dùng.",
                notInMaster,
                notInMasterNote = notInMaster.Count > 0
                    ? "Mã phụ tùng không có trong danh mục: nguồn left join rồi group by cột của danh mục ⇒ các mã "
                      + "này bị GOM CHUNG vào một nhóm NULL (không mất dòng, nhưng trộn nhiều mã làm một)."
                    : null,
                zeroExcludedNote = "where AmountFinal > 0 ⇒ phụ tùng doanh thu 0 hoặc ÂM (trả hàng) không xuất hiện.",
                rows,
            });
        }).RequireAuthorization();


        app.MapGet("/api/report/customer-to-htc", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? tradeMark, string? dealer) =>
        {
            var f = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId
                    && (dealer == null || c.DealerCode == dealer)).AsNoTracking().ToListAsync();
            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var customers = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var models = await db.ServiceModels.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var marks = await db.ServiceTradeMarks.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var cusBy = customers.GroupBy(c => c.CusCode).ToDictionary(g => g.Key, g => g.First());
            var mdlBy = models.GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());
            var markBy = marks.GroupBy(m => m.TradeMarkCode).ToDictionary(g => g.Key, g => g.First());

            // Bộ lọc hãng: LIKE HAI ĐẦU, không so bằng (tầng service dựng "like %x%").
            var tmLike = (tradeMark ?? "").Trim();
            var rows = new List<object>();
            int droppedNoRO = 0, droppedNoTradeMark = 0, droppedByStatus = 0;

            foreach (var car in cars)
            {
                // LEFT JOIN ser_ro — nhưng WHERE bên dưới sẽ huỷ tính chất LEFT.
                var carROs = ros.Where(r => r.CarID != null && r.CarID == car.CarID
                                         && r.DealerCode == car.DealerCode).ToList();
                if (carROs.Count == 0) { droppedNoRO++; continue; }   // ro.ROID is not null

                foreach (var ro in carROs)
                {
                    if (ro.Status != "Paid" && ro.Status != "Finished") { droppedByStatus++; continue; }
                    if (ro.CheckInDate == null) { droppedByStatus++; continue; }
                    var d = ro.CheckInDate.Value.Date;
                    if (d < f || d > to) continue;                     // datediff(day,…) >= 0 hai chiều

                    if (tmLike.Length > 0 &&
                        !(car.TradeMark ?? "").Contains(tmLike, StringComparison.OrdinalIgnoreCase)) continue;

                    // 🔴 Nối TRONG với danh mục hãng: không có trong danh mục ⇒ MẤT DÒNG.
                    if (car.TradeMark == null || !markBy.TryGetValue(car.TradeMark, out var mark))
                    { droppedNoTradeMark++; continue; }

                    cusBy.TryGetValue(car.CusID ?? "", out var cus);
                    mdlBy.TryGetValue(car.ModelCode ?? "", out var mdl);

                    rows.Add(new
                    {
                        CusName = cus?.CusName,
                        Address = cus?.Address,
                        Phone = cus?.Tel ?? cus?.Mobile,        // isnull(tel, mobile)
                        CarID = car.CarID,
                        PlateNo = car.PlateNo,
                        FrameNo = car.FrameNo,
                        // Cột này CHỈ có ở nhánh "có lọc hãng" của nguồn — xem shapeNote.
                        TradeMarkName = tmLike.Length > 0 ? mark.TradeMarkName : null,
                        TradeMarkNameModel = mark.TradeMarkName + " - " + (mdl?.ModelName ?? ""),
                        RONo = "LS-" + ro.RONo,                 // tiền tố cứng của nguồn
                        CheckInDate = ro.CheckInDate,
                        CusRequest = ro.CusRequest,
                        CusAddress = ro.CusAddress,
                    });
                }
            }
            rows = rows.OrderBy(r => (string?)r.GetType().GetProperty("CusName")!.GetValue(r)).ToList();

            return Results.Ok(new
            {
                count = rows.Count, fromDate = f, toDate = to,
                tradeMarkFilter = tmLike.Length > 0 ? "like %" + tmLike + "%" : null,
                shapeNote = "Nguồn có HAI nhánh SQL gần như giống hệt; khác biệt DUY NHẤT là nhánh CÓ lọc hãng "
                    + "chọn thêm cột TradeMarkName. Điều kiện rẽ nhánh KHÔNG đổi bộ lọc (mệnh đề lọc nằm ở cả hai "
                    + "nhánh) ⇒ hình dạng kết quả đổi theo việc người dùng có tick ô hãng hay không.",
                droppedNoRO, droppedByStatus, droppedNoTradeMark,
                deadLeftJoinNote = "Ba `left join` của nguồn thực chất là INNER: các bảng danh mục nối theo "
                    + "ro.DealerCode (NULL khi xe chưa có lệnh sửa), ser_mst_TradeMark nối TRONG, và WHERE còn "
                    + "co ro.ROID is not null + ro.Status thuoc PAID/FNS. Xe chua tung vao xuong KHONG bao gio "
                    + "xuất hiện, dù đọc SQL thì tưởng có.",
                droppedNoTradeMarkNote = droppedNoTradeMark > 0
                    ? "Xe mang mã hãng KHÔNG có trong danh mục ser_mst_TradeMark bị loại hẳn (nối TRONG)."
                    : null,
                nameNote = "Hàm tên Ser_Count_Customer_ToHTC nhưng KHÔNG đếm gì — trả danh sách chi tiết.",
                dateRangeNote = "Mốc ngày so theo NGÀY, bao gồm cả hai đầu (datediff(day,…) >= 0 hai chiều).",
                bakedParamNote = "Nguồn nhúng thẳng @DealerCode/@FromDate/@ToDate vào chuỗi SQL "
                    + "(StringUtils.Replace), không dùng tham số — cùng bề mặt tiêm SQL như #413.",
                columnNameMapNote = "MiniHTC: ServiceCar.TradeMark (nguồn TradeMarkCode), ModelCode (nguồn "
                    + "ModelID), ServiceCustomer.CusCode (nguồn CusID) — ánh xạ theo ý nghĩa.",
                rows,
            });
        }).RequireAuthorization();


        app.MapGet("/api/report/receivable-debit", async (AppDbContext db, ITenantContext t, DateTime? toDate,
            string? scope) =>
        {
            var cut = (toDate ?? DateTime.Today).Date;

            // (1) nợ + thu theo KHÁCH HÀNG
            var cusDebits = await db.CusDebits.Where(x => x.OrgId == t.OrgId)
                .Where(x => x.DebitDate == null || x.DebitDate.Value.Date <= cut)
                .GroupBy(x => new { x.CusId, x.CusName })
                .Select(g => new { g.Key.CusId, g.Key.CusName, Debit = g.Sum(x => x.DebitAmount), Paid = g.Sum(x => x.PaidAmount) })
                .ToListAsync();

            // (2) nợ + thu theo HÃNG BẢO HIỂM
            var insDebits = await db.InsDebits.Where(x => x.OrgId == t.OrgId)
                .Where(x => x.DebitDate == null || x.DebitDate.Value.Date <= cut)
                .GroupBy(x => new { x.InsNo, x.InsName })
                .Select(g => new { g.Key.InsNo, g.Key.InsName, Debit = g.Sum(x => x.DebitAmount), Paid = g.Sum(x => x.PaidAmount) })
                .ToListAsync();

            var insRows = insDebits
                .Select(x => new { itemCode = x.InsNo, itemName = x.InsName, remark = "Bảo hiểm nợ", debitAmount = x.Debit - x.Paid })
                .Where(r => r.debitAmount != 0).ToList();
            var cusRows = cusDebits
                .Select(x => new { itemCode = x.CusId, itemName = x.CusName, remark = "Khách hàng nợ", debitAmount = x.Debit - x.Paid })
                .Where(r => r.debitAmount != 0).ToList();

            // union all giữa hai nhánh — đúng nguồn (không khử trùng).
            var rows = insRows.Concat(cusRows).OrderByDescending(r => r.debitAmount).ToList();

            return Results.Ok(new
            {
                toDate = cut,
                totalInsurance = insRows.Sum(r => r.debitAmount),
                totalCustomer = cusRows.Sum(r => r.debitAmount),
                grandTotal = rows.Sum(r => r.debitAmount),
                count = rows.Count,
                rows,
                legacyRows = (object?)null,
                // #413 nhánh thứ ba chỉ có ở bản Main; bản _WH thiếu hẳn.
                scope = string.Equals(scope, "wh", StringComparison.OrdinalIgnoreCase) ? "wh" : "main",
                legacyBranchInSource = !string.Equals(scope, "wh", StringComparison.OrdinalIgnoreCase),
                whDivergenceNote = "Bản _WH của nguồn (WH.cs:10764) THIẾU HẲN nhánh union "
                    + "BaoCoCongNoKhachHang_20170101 mà bản Main (Service.Report.cs:2605) có ⇒ cùng đại lý, cùng "
                    + "mốc ngày, hai màn cho HAI TỔNG NỢ khác nhau, không cảnh báo gì.",
                legacyTableFrozenNote = "Tên bảng đóng băng theo ngày (_20170101): một bảng chốt 2017 nằm cứng "
                    + "trong báo cáo đang chạy.",
                bakedDealerCodeNote = "Nguồn nhúng thẳng mã đại lý vào chuỗi SQL (StringUtils.Replace), không "
                    + "dùng tham số — bề mặt tiêm SQL và là kiểu trộn nháy/tham số đã từng gây guard chết câm.",
                note = "Nguồn còn union bảng chốt lịch sử BaoCoCongNoKhachHang_20170101 (DB CommonCenter) — MiniHTC chưa có bảng này, KHÔNG bịa dữ liệu."
            });
        }).RequireAuthorization();


        // Báo cáo tổng công nợ khách hàng: đầu kỳ 0, phát sinh tăng = tổng nợ, phát sinh giảm = tổng thu, cuối kỳ = dư nợ.
        app.MapGet("/api/report/cusdebit-total", async (AppDbContext db, ITenantContext t) =>
        {
            var rows = await db.CusDebits.Where(x => x.OrgId == t.OrgId)
                .GroupBy(x => new { x.CusId, x.CusName })
                .Select(g => new { code = g.Key.CusId, name = g.Key.CusName, increase = g.Sum(x => x.DebitAmount), decrease = g.Sum(x => x.PaidAmount), closing = g.Sum(x => x.DebitAmount - x.PaidAmount), count = g.Count() })
                .OrderByDescending(r => r.closing).ToListAsync();
            return Results.Ok(new { totalIncrease = rows.Sum(r => r.increase), totalDecrease = rows.Sum(r => r.decrease), totalClosing = rows.Sum(r => r.closing), rows });
        }).RequireAuthorization();


        // Báo cáo lịch sử thu tiền dịch vụ: gộp thu tiền khách hàng + bảo hiểm theo ngày.
        app.MapGet("/api/report/service-payments", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate) =>
        {
            var cusPay = await (from p in db.CusDebitPayments.Where(x => x.OrgId == t.OrgId)
                                join h in db.CusDebits.Where(x => x.OrgId == t.OrgId) on p.CusDebitId equals h.Id
                                select new { p.PaymentAmount, p.PayDate, debitNo = h.DebitNo, payer = h.CusName, payerType = "Customer", p.Note }).ToListAsync();
            var insPay = await (from p in db.InsDebitPayments.Where(x => x.OrgId == t.OrgId)
                                join h in db.InsDebits.Where(x => x.OrgId == t.OrgId) on p.InsDebitId equals h.Id
                                select new { p.PaymentAmount, p.PayDate, debitNo = h.DebitNo, payer = h.InsName, payerType = "Insurance", p.Note }).ToListAsync();
            var all = cusPay.Concat(insPay);
            if (fromDate.HasValue) all = all.Where(x => x.PayDate.HasValue && x.PayDate.Value.Date >= fromDate.Value.Date);
            if (toDate.HasValue) all = all.Where(x => x.PayDate.HasValue && x.PayDate.Value.Date <= toDate.Value.Date);
            var rows = all.OrderByDescending(x => x.PayDate).Select(x => new { x.debitNo, x.payer, x.payerType, x.PaymentAmount, payDate = x.PayDate.HasValue ? x.PayDate.Value.ToString("yyyy-MM-dd") : "", x.Note }).ToList();
            return Results.Ok(new { count = rows.Count, total = rows.Sum(r => r.PaymentAmount), rows });
        }).RequireAuthorization();


        // ===== 🔴 #272 XẾP HÀNG ĐẨY NO-SHOW SANG HCC =====
        // Nguồn: phần "Call HCC" của `HCC_NoShow_CreateOSX` (`BizCarSv.HCC.cs:704-763`, **chỉ có trên máy 150**).
        //
        // 🔴 TÀI KHOẢN ĐĂNG NHẬP HCC LÀ TÀI KHOẢN NỀN, KHÔNG PHẢI NGƯỜI DÙNG:
        //   `HCCService.Login(url, GwUserCode, GwPassword, tid, **_strOS_HCC_BG_WAUserCode**, **…BG_WAUserPassword**)`
        //   — khác hẳn `CommonSignIn2026NC` (truyền chính mật khẩu người đăng nhập). Job chạy không có người dùng
        //   nào ngồi đó, nên phải dùng tài khoản riêng; đăng nhập hỏng ⇒ ném `..._HCCLoginFail`.
        //
        // 🔴 `AppAgent = "BizSkodaService"` — chuỗi CỐ ĐỊNH, và nó ghi **Skoda** trong hệ TCMotor/Hyundai.
        //   Dấu vết copy từ bản dựng của hãng khác. Giữ nguyên văn khi đối soát log phía HCC, đừng "sửa cho đúng".
        //   Cùng khối: `UtcOffset = "7"`, `Authorization = "Bearer " + AccessToken`.
        //
        // ☠️ KẾT QUẢ ĐẨY KHÔNG ĐƯỢC KIỂM: cả khối kiểm `objCMyMsgResult` và lệnh `throw` đều **bị comment**
        //   ⇒ HCC trả lỗi thì job vẫn coi như xong, **hỏng âm thầm**. (Lệnh throw bị comment đó còn dùng NHẦM hằng
        //   lỗi của hàm khác: `HCC_Appointment_AddOSX_InvalidOutSite` nằm trong `HCC_NoShow_CreateOSX`.)
        //   ⇒ Port **KHÔNG bắt chước chỗ hỏng âm thầm**: có trục trạng thái "R" + ghi chú lỗi. Sai lệch CỐ Ý.
        //
        // 🔴 Nguồn đẩy **THEO TỪNG ĐẠI LÝ** (vòng lặp `dt_Mst_Dealer`) ⇒ nhật ký cũng một dòng / một đại lý.
        app.MapPost("/api/hcc/noshow/queue", async (AppDbContext db, ITenantContext t, string? dealer, int? months) =>
        {
            var m = months ?? 6;
            if (m != 6 && m != 12)
                return Results.BadRequest(new { error = "months chỉ nhận 6 hoặc 12 (nguồn chỉ định nghĩa hai mốc)." });

            var now = DateTime.Now;
            var noShowType = m == 6 ? "6Month" : "12Month";
            var fromDate = now.AddMonths(m == 6 ? -12 : -24).Date;
            var toDate = now.AddMonths(m == 6 ? -6 : -12).Date.AddDays(1).AddSeconds(-1);

            var dealers = db.Dealers.Where(d => d.OrgId == t.OrgId && d.OrgHCCID != null);
            if (!string.IsNullOrWhiteSpace(dealer)) dealers = dealers.Where(d => d.DealerCode == dealer!.Trim().ToUpperInvariant());
            var dealerList = await dealers.AsNoTracking().ToListAsync();

            var created = new List<HccNoShowPush>();
            foreach (var d in dealerList)
            {
                var count = await (from car in db.ServiceCars
                                   join cus in db.ServiceCustomers on car.CusID equals cus.CusCode
                                   where car.OrgId == t.OrgId && cus.OrgId == t.OrgId
                                         && car.CurrentServiceDate > fromDate && car.CurrentServiceDate <= toDate
                                         && cus.DealerCode == d.DealerCode && cus.FlagActive == "1"
                                   select car.Id).CountAsync();

                // Danh sách rỗng ⇒ nguồn KHÔNG gọi HCC (guard `strOrgID` vẫn null). Không tạo dòng nhật ký.
                if (count == 0) continue;

                var row = new HccNoShowPush
                {
                    OrgId = t.OrgId, NoShowType = noShowType, DealerCode = d.DealerCode,
                    WindowFrom = fromDate, WindowTo = toDate, CandidateCount = count, PushStatus = "P",
                };
                db.HccNoShowPushes.Add(row); created.Add(row);
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                noShowType,
                from = fromDate.ToString("yyyy-MM-dd HH:mm:ss"), to = toDate.ToString("yyyy-MM-dd HH:mm:ss"),
                dealersScanned = dealerList.Count, queued = created.Count,
                skippedEmpty = dealerList.Count - created.Count,
                items = created.Select(x => new { x.Id, x.DealerCode, x.CandidateCount, x.PushStatus }),
            });
        }).RequireAuthorization();


        // #272 Đọc nhật ký đẩy NoShow.
        app.MapGet("/api/hcc/noshow/pushes", async (AppDbContext db, ITenantContext t, string? dealer, string? status) =>
        {
            var qy = db.HccNoShowPushes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(x => x.DealerCode == dealer!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.PushStatus == status);
            var items = await qy.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.Id, x.NoShowType, x.DealerCode, x.CandidateCount, x.PushStatus, x.PushNote,
                windowFrom = x.WindowFrom.ToString("yyyy-MM-dd HH:mm:ss"),
                windowTo = x.WindowTo.ToString("yyyy-MM-dd HH:mm:ss"),
                pushDateTime = x.PushDateTime.HasValue ? x.PushDateTime.Value.ToString("yyyy-MM-dd HH:mm:ss") : null,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #272 Ghi kết quả đẩy (bộ đẩy gọi lại). Nguồn BỎ QUA kết quả (khối kiểm bị comment) — port ghi lại.
        app.MapPost("/api/hcc/noshow/pushes/{id}/result", async (long id, HccNoShowResultDto dto, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.HccNoShowPushes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            var to = (dto.ToStatus ?? "").Trim().ToUpperInvariant();
            if (to != "A" && to != "R") return Results.BadRequest(new { error = "ToStatus chỉ nhận A (thành công) hoặc R (lỗi)." });
            if (to == "R" && string.IsNullOrWhiteSpace(dto.Note))
                return Results.BadRequest(new { error = "Đẩy lỗi phải ghi lý do (nguồn nuốt lỗi, port thì không)." });
            row.PushStatus = to; row.PushDateTime = DateTime.Now; row.PushNote = dto.Note;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.PushStatus, row.PushDateTime, row.PushNote });
        }).RequireAuthorization();


        // ===== 🔴 #433 CẤU HÌNH MÁY CHỦ THƯ (`Email_Config`) — **KHÁC** `Email_ConfigSendAuto` của #290 =====
        // Nguồn: `Views/SendEmail/FrmEmail_ConfigCreate.cs` (238 dòng) → `EmailSendEmailService`
        //   `Email_Config_Get / _Create / _Update`.
        // ⚠️ Hai bảng tên gần giống nhau: `Email_ConfigSendAuto` (#290) là **lịch gửi tự động**;
        //   `Email_Config` là **thông số SMTP**. Grep theo "Email_Config" trúng cả hai — dễ tưởng đã port.
        //
        // 🔴 **ĐỌC CÓ LỌC ĐẠI LÝ, GHI THÌ KHÔNG**:
        //     `db.Email_Config_Get(**SystemGlobal.strDealerCode**, strID_config, …)  //20121010 huongkt`
        //     `db.Email_Config_Create(**""**, strPort, strTimeOut, …)`   ← tham số đầu để **RỖNG**
        //   Chú thích `20121010` cho thấy phạm vi theo đại lý được thêm vào **đường ĐỌC** mà **quên đường GHI**.
        //   ⇒ Cấu hình vừa tạo **không mang mã đại lý** nên chính màn đó **đọc lại không thấy**; người dùng bấm
        //     Tạo thành công rồi mở lại thấy trống, và bấm Tạo tiếp ⇒ **sinh ra nhiều bản ghi mồ côi**.
        //   📌 MiniHTC **CỐ Ý LỆCH**: ghi kèm `dealerCode` để đọc-ghi cùng phạm vi, và trả cờ `dealerScopeFixed`.
        //
        // 🔴 **MẬT KHẨU SMTP LƯU NGUYÊN VĂN**: form lấy `txtmailServerPassword.Text.Trim()` rồi truyền thẳng
        //   xuống, không băm, không mã hoá. Ô nhập chỉ đổi `PasswordChar` **sau khi lưu xong** — tức lúc gõ vẫn
        //   hiện rõ. Đây là dữ liệu nhạy cảm, ghi vào log để bên nghiệp vụ quyết cách xử lý.
        //
        // ⚠️ `EnableSSL` lưu chuỗi `"True"`/`"False"` (từ `Convert.ToString(chk.Checked)`), **không** theo quy ước
        //   cờ `"1"`/`"0"` của hệ; lúc đọc lại nguồn so `== "False"` ⇒ **mọi giá trị khác "False" đều thành bật**.
        // ⚠️ Guard của form (`ValidateInput`) bắt buộc **năm** ô: địa chỉ máy chủ · TimeOut · Port · Mật khẩu · User.
        //   ⚠️ **KHÔNG** kiểm Port/TimeOut có phải số hay không ⇒ nhập chữ vẫn lưu được.
        // ⚠️ Nhánh tạo và nhánh sửa **hỏi xác nhận bằng hai thông điệp khác nhau** rồi mới gọi; sau khi tạo,
        //   form tự chuyển sang chế độ sửa (`b_isUpdate = true`) và giữ `IdConfig` vừa nhận.
        app.MapGet("/api/emailserverconfigs", async (AppDbContext db, ITenantContext t, string? dealer) =>
        {
            var qy = db.EmailServerConfigs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(x => x.DealerCode == dealer!.Trim());
            var items = await qy.OrderBy(x => x.Id).Select(x => new
            {
                x.IdConfig, x.DealerCode, x.MailServerAddress, x.MailServerUser,
                x.Port, x.TimeOut, x.EnableSSL,
                // Không trả mật khẩu ra danh sách; chỉ báo đã đặt hay chưa.
                hasPassword = !string.IsNullOrEmpty(x.MailServerPassword), x.CreatedAt,   // #1291 §12
            }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                passwordNote = "Nguồn lưu mật khẩu SMTP NGUYÊN VĂN. Endpoint này KHÔNG trả mật khẩu ra danh sách "
                    + "(chỉ báo hasPassword) — cố ý khác nguồn, vì trả ra là phát tán thêm.",
            });
        }).RequireAuthorization();


        app.MapPost("/api/emailserverconfigs", async (EmailServerConfigDto dto, AppDbContext db, ITenantContext t) =>
        {
            // Guard của form: NĂM ô bắt buộc, đúng thứ tự báo lỗi của nguồn.
            if (string.IsNullOrWhiteSpace(dto.MailServerAddress))
                return Results.BadRequest(new { error = "Chưa nhập Địa chỉ mail server" });
            if (string.IsNullOrWhiteSpace(dto.TimeOut))
                return Results.BadRequest(new { error = "Chưa nhập TimeOut" });
            if (string.IsNullOrWhiteSpace(dto.Port))
                return Results.BadRequest(new { error = "Chưa nhập Port" });
            if (string.IsNullOrWhiteSpace(dto.MailServerPassword))
                return Results.BadRequest(new { error = "Chưa nhập Mật khẩu" });
            if (string.IsNullOrWhiteSpace(dto.MailServerUser))
                return Results.BadRequest(new { error = "Chưa nhập User" });

            // Nguồn KHÔNG kiểm Port/TimeOut là số — giữ 1:1, chỉ BÁO CỜ.
            var portNotNumeric = !int.TryParse(dto.Port!.Trim(), out _);
            var timeOutNotNumeric = !int.TryParse(dto.TimeOut!.Trim(), out _);

            var id = "EC" + DateTime.Now.ToString("yyMMddHHmmss");
            var r = new EmailServerConfig
            {
                OrgId = t.OrgId, IdConfig = id,
                // 🔴 CỐ Ý LỆCH: nguồn truyền chuỗi rỗng ở đây nên bản ghi không đọc lại được.
                DealerCode = dto.DealerCode?.Trim(),
                MailServerAddress = dto.MailServerAddress!.Trim(),
                MailServerUser = dto.MailServerUser!.Trim(),
                MailServerPassword = dto.MailServerPassword!.Trim(),
                Port = dto.Port!.Trim(), TimeOut = dto.TimeOut!.Trim(),
                // Nguồn lưu chuỗi "True"/"False", không phải "1"/"0".
                EnableSSL = (dto.EnableSSL ?? false) ? "True" : "False",
            };
            db.EmailServerConfigs.Add(r);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                r.IdConfig, r.DealerCode, message = "Đã thêm mới thành công",
                dealerScopeFixed = true,
                dealerScopeNote = "Nguồn gọi Email_Config_Create(\"\", …) — bỏ TRỐNG mã đại lý, trong khi "
                    + "Email_Config_Get lại LỌC theo mã đại lý (thêm 2012) ⇒ bản ghi vừa tạo không đọc lại được, "
                    + "bấm Tạo nhiều lần sinh ra bản ghi mồ côi. MiniHTC ghi kèm dealerCode để đọc-ghi cùng phạm vi.",
                portNotNumeric, timeOutNotNumeric,
                numericNote = (portNotNumeric || timeOutNotNumeric)
                    ? "Port hoặc TimeOut KHÔNG phải số. Nguồn không kiểm nên vẫn lưu — giữ 1:1, chỉ báo cờ."
                    : null,
                enableSslNote = "Lưu chuỗi \"True\"/\"False\" theo nguồn (không phải \"1\"/\"0\"); nguồn đọc lại "
                    + "chỉ so == \"False\" ⇒ mọi giá trị khác đều hiểu là BẬT.",
                passwordPlainNote = "Nguồn lưu mật khẩu SMTP NGUYÊN VĂN, không băm không mã hoá — ghi lại để "
                    + "bên nghiệp vụ quyết cách xử lý.",
            });
        }).RequireAuthorization();


        app.MapPut("/api/emailserverconfigs/{idConfig}", async (string idConfig, EmailServerConfigDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var r = await db.EmailServerConfigs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.IdConfig == idConfig);
            if (r is null) return Results.NotFound(new { idConfig });
            // Nguồn dùng CHUNG hàm ValidateInput cho cả tạo lẫn sửa ⇒ năm ô vẫn bắt buộc.
            if (string.IsNullOrWhiteSpace(dto.MailServerAddress) || string.IsNullOrWhiteSpace(dto.TimeOut)
                || string.IsNullOrWhiteSpace(dto.Port) || string.IsNullOrWhiteSpace(dto.MailServerPassword)
                || string.IsNullOrWhiteSpace(dto.MailServerUser))
                return Results.BadRequest(new { error = "Thiếu một trong năm trường bắt buộc (địa chỉ, TimeOut, Port, mật khẩu, user)." });

            r.MailServerAddress = dto.MailServerAddress!.Trim();
            r.MailServerUser = dto.MailServerUser!.Trim();
            r.MailServerPassword = dto.MailServerPassword!.Trim();
            r.Port = dto.Port!.Trim(); r.TimeOut = dto.TimeOut!.Trim();
            r.EnableSSL = (dto.EnableSSL ?? false) ? "True" : "False";
            if (!string.IsNullOrWhiteSpace(dto.DealerCode)) r.DealerCode = dto.DealerCode!.Trim();
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                r.IdConfig, r.DealerCode,
                sharedValidateNote = "Nguồn dùng CHUNG ValidateInput cho tạo và sửa (khác lệ #404 nơi hai thao "
                    + "tác có guard khác nhau) — ở màn này hai bên GIỐNG nhau, đã kiểm.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/emailconfigsendauto/vocab", (string? screen) =>
        {
            var key = string.IsNullOrWhiteSpace(screen) ? "config" : screen!.Trim().ToLowerInvariant();
            if (!emailTypeNamesByScreen.TryGetValue(key, out var map))
                return Results.BadRequest(new { error = "screen phải là config | history.", screen = key });
            return Results.Ok(new
            {
                screen = key,
                typeEmail = map.Select(kv => new { code = kv.Key, name = kv.Value }),
                sendMode = emailSendModeNames.Select(kv => new { code = kv.Key, name = kv.Value }),
                isActive = new[] { new { code = "0", name = "Không kích hoạt" }, new { code = "1", name = "Kích hoạt" } },
                note = "Màn history có thêm mã 0 với nhãn RỖNG (\"chưa phân loại\") và viết tắt mã 3 = \"Chúc mừng SN\".",
            });
        }).RequireAuthorization();


        // ===== 🔴 #437 DANH SÁCH CẤU HÌNH GỬI TỰ ĐỘNG — **NẠP thì lọc đại lý, TÌM thì không** =====
        // Nguồn: `Views/SendEmail/FrmAutoSendConfigList.cs` (396 dòng) → `Email_ConfigSendAuto_Get`.
        // Hai lời gọi trong **cùng một form**, khác nhau đúng **tham số đầu tiên**:
        //   · Lúc NẠP lưới:  `db.Email_ConfigSendAuto_Get(**SystemGlobal.strDealerCode**, "", "", "", …)`
        //   · Lúc bấm TÌM:   `db.Email_ConfigSendAuto_Get(**""**, "", "", "", <ngày>, "", <chế độ gửi>, …)`
        // ⇒ Mở màn thấy **đúng cấu hình của đại lý mình**; bấm Tìm một cái là **thấy cấu hình của MỌI đại lý**.
        //   Không có thông báo nào; người dùng tưởng bộ lọc vừa nới ngày/chế độ, thực ra nó **nới cả phạm vi đại lý**.
        //   Đây là rò phạm vi ngay **trong một màn**, khác #433 (rò giữa đường ĐỌC và đường GHI).
        // 📌 MiniHTC **giữ tham số `dealer` cho mọi lần gọi** và trả cờ `dealerScopeLostOnSearchInSource` để
        //   người dùng biết số liệu WinForm có thể rộng hơn.
        //
        // ⚠️ Hàm nhận **mười hai** tham số, form truyền **rỗng mười cái**; bản gọi cũ (bảy tham số) còn nằm
        //   ngay trên dưới dạng comment ⇒ chữ ký đã đổi ít nhất một lần mà nơi gọi chỉ độn thêm `""`.
        app.MapGet("/api/emailconfigsendauto", async (AppDbContext db, ITenantContext t,
            string? dealer, string? typeEmail, string? isActive, string? sendMode, DateTime? autoDate) =>
        {
            var qy = db.EmailConfigSendAutos.Where(x => x.OrgId == t.OrgId);
            // #437 hai bộ lọc mà màn TÌM của nguồn có nhưng bản port cũ thiếu.
            if (!string.IsNullOrWhiteSpace(sendMode)) qy = qy.Where(x => x.SendMode == sendMode!.Trim());
            if (autoDate.HasValue) qy = qy.Where(x => x.ConfigDate != null && x.ConfigDate!.Value.Date == autoDate.Value.Date);
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(x => x.DealerCode == dealer!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(typeEmail)) qy = qy.Where(x => x.TypeEmail == typeEmail);
            if (!string.IsNullOrWhiteSpace(isActive)) qy = qy.Where(x => x.IsActive == isActive);
            var rows = await qy.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            var cfg = emailTypeNamesByScreen["config"];
            var items = rows.Select(x => new
            {
                x.Id, x.DealerCode, x.AutoTime, x.StartDate, x.EndDate, x.Description,
                x.SendMode,
                sendModeName = x.SendMode is not null && emailSendModeNames.TryGetValue(x.SendMode, out var sm) ? sm : null,
                x.IsActive, x.TypeEmail,
                // #437 cờ cảnh báo rò phạm vi đại lý ở màn nguồn.
                dealerScopeLostOnSearchInSource = true,
                typeEmailName = x.TypeEmail is not null && cfg.TryGetValue(x.TypeEmail, out var te) ? te : null,
                x.ConfigDate, x.AutoDate, x.AutoDay, x.CreatedAt,   // #1291 §12
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/emailconfigsendauto", async (EmailConfigSendAutoDto dto, AppDbContext db, ITenantContext t) =>
        {
            var mode = (dto.SendMode ?? "").Trim();
            if (mode.Length > 0 && !emailSendModeNames.ContainsKey(mode))
                return Results.BadRequest(new { error = "SendMode phải là 1 (một lần) | 2 (hàng ngày) | 3 (hàng tuần)." });
            var type = (dto.TypeEmail ?? "").Trim();
            if (type.Length > 0 && !emailTypeNamesByScreen["history"].ContainsKey(type))
                return Results.BadRequest(new { error = "TypeEmail phải nằm trong 0..7 (0 = chưa phân loại)." });

            var row = new EmailConfigSendAuto
            {
                OrgId = t.OrgId, DealerCode = dto.DealerCode?.Trim().ToUpperInvariant(),
                AutoTime = dto.AutoTime, StartDate = dto.StartDate, EndDate = dto.EndDate,
                Description = dto.Description, SendMode = mode.Length == 0 ? null : mode,
                IsActive = string.IsNullOrWhiteSpace(dto.IsActive) ? "1" : dto.IsActive!.Trim(),
                TypeEmail = type.Length == 0 ? null : type,
                ConfigDate = dto.ConfigDate ?? DateTime.Now,
                AutoDate = dto.AutoDate, AutoDay = dto.AutoDay,
            };
            db.EmailConfigSendAutos.Add(row); await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.SendMode, row.TypeEmail, row.IsActive });
        }).RequireAuthorization();


        // ===== 🔴🔴 #590 XOÁ CẤU HÌNH GỬI TỰ ĐỘNG (`Email_ConfigSendAuto_Delete`, `SendMail.cs:1603`) =====
        // Khép lại bộ ba Create (`:1124`) / Update (`:1369`) / Delete (`:1603`) — và bộ ba này **không nhất quán**.
        //
        // ⚪ **KIỂM TRA ÂM TÍNH (điều tốt, phải ghi):** câu xoá dùng **tham số thật** và **có** ràng buộc đại lý:
        //     `delete from Email_ConfigSendAuto where (1=1) and **DealerCode=@DealerCode** and ConfigAutoID = @ConfigAutoID`
        //     `_dbMain.ExecQuery(strSqlDelete, "@ConfigAutoID", strConfigAutoID, "@DealerCode", strDealerCode);`
        //   ⇒ **Chỉ Delete có ràng buộc đại lý**; Update (#589) thì **không** — cùng cụm ba hàm, cùng bảng, cùng tác
        //     giả, nhưng chỉ một cửa khoá. Không thể suy "cụm này an toàn" từ một hàm.
        // 🔴 **KHÔNG KIỂM TỒN TẠI, KHÔNG ĐỌC SỐ DÒNG ẢNH HƯỞNG**: không có `#region // Check` (chỉ `myUtils_ValidateId`
        //   kiểm Tid), và sau `ExecQuery` không ai hỏi đã xoá được mấy dòng ⇒ **xoá 0 dòng vẫn trả về thành công**
        //   (đúng khuôn #571). Sai mã đại lý ⇒ người dùng thấy "đã xoá" mà bản ghi **vẫn còn**.
        // 🔴 **XOÁ CỨNG, TRONG KHI CỤM ĐÃ CÓ `Email_ConfigSendAuto_Cancel` RIÊNG** (huỷ = **tắt cờ**, không xoá).
        //   ⇒ Hai đường "bỏ" khác ngữ nghĩa trong cùng một cụm — **mẫu lặp lần thứ hai** sau cặp
        //     `Blt_Bullentin_Delete` (cứng) / `Blt_BulletinUpdate_Delete` (mềm) ở #578/#579.
        //
        // 📌 Đọc trọn nhánh Create còn ra thêm **hai** điều:
        // 🔴 **CREATE TRẢ VỀ BẢN GHI TRA BẰNG `@@IDENTITY`**:
        //     `_dbMain.SaveData("Email_ConfigSendAuto", dt_Email_ConfigSendAuto);`
        //     `declare @ID int  select @ID = **@@Identity**  select cf.* … where cf.ConfigAutoID = @ID`
        //   ⚪ Biến `@ID` được **khai báo trong chính câu SQL** nên **không** thiếu tham số (đọc thoáng dễ tưởng là
        //     lỗi "Must declare the scalar variable" — đọc tiếp mới thấy dòng `declare`).
        //   🔴 Nhưng `@@IDENTITY` **không giới hạn phạm vi**: nếu bảng có **trigger** ghi sang bảng khác thì nó trả
        //     khoá **của bảng kia** ⇒ Create trả về client **một bản ghi khác** với cái vừa tạo. Đúng ra dùng
        //     `SCOPE_IDENTITY()` — lặp lại y hệt #570/#575/#577.
        // 🔴 **`case TypeEmail` THIẾU MÃ `0` VÀ KHÔNG CÓ `else`**: chỉ liệt kê `'1'`…`'7'` ⇒ cấu hình mang mã `0`
        //   (*"chưa phân loại"*, xem #290) trả về nhãn **NULL** — ô trống trên màn, không phải chữ "Khác".
        app.MapPost("/api/emailconfigsendauto/{id:long}/delete", async (long id, AppDbContext db, ITenantContext t,
            string? dealerCode) =>
        {
            // Nguồn ràng buộc CẢ dealerCode lẫn id ⇒ port bắt buộc truyền dealerCode để 1:1 với câu xoá.
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new
                {
                    error = "dealerCode bat buoc — cau xoa cua nguon co and DealerCode=@DealerCode.",
                });
            var dc = dealerCode!.Trim().ToUpperInvariant();

            var row = await db.EmailConfigSendAutos
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id && x.DealerCode == dc);

            // Nguồn KHÔNG kiểm tồn tại và KHÔNG đọc số dòng ảnh hưởng ⇒ xoá 0 dòng vẫn "thành công".
            if (row is null)
                return Results.NotFound(new
                {
                    id, dealerCode = dc,
                    sourceWouldReportSuccessWithZeroRows = "khong co #region Check, khong doc so dong anh huong sau ExecQuery",
                });

            db.EmailConfigSendAutos.Remove(row);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                deleted = id, dealerCode = dc,
                deleteHasDealerScopeButUpdateDoesNot = "chi Delete co and DealerCode=@DealerCode; Update (#589) thi khong — cung cum ba ham ma chi mot cua khoa",
                parametersProperlyBoundHere = "@ConfigAutoID va @DealerCode deu la tham so that, khong bake",
                sourceDoesNotCheckAffectedRows = true,
                hardDeleteWhileCancelExists = "cum da co Email_ConfigSendAuto_Cancel (tat co) — hai duong bo khac ngu nghia, mau lap lan hai sau #578/#579",
                createReturnsRowFoundByAtAtIdentity = "declare @ID int; select @ID = @@Identity; select cf.* where cf.ConfigAutoID = @ID — @@IDENTITY khong gioi han pham vi nen trigger o bang khac se tra khoa SAI",
                atAtIdentityNotAScopedIdentity = "nen dung SCOPE_IDENTITY(); lap lai #570/#575/#577",
                typeEmailCaseMissesZeroAndElse = "case TypeEmail chi co 1..7, khong co nhanh 0 va khong co else => ma 0 (chua phan loai) tra nhan NULL",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #589 SỬA CẤU HÌNH GỬI TỰ ĐỘNG (`Email_ConfigSendAuto_Update`, `SendMail.cs:1369`) =====
        // Đối chiếu cặp create/update (luật #404) với `Email_ConfigSendAuto_Create` (`:1124`). Hai hàm dùng **chung
        //   một danh sách 11 trường**, và DIFF cho ra **ba** khác biệt — cả ba đều là lỗi.
        //
        // 🔴🔴 **NGƯỢC CHIỀU MỌI CA TRƯỚC: LẦN NÀY NHÁNH SỬA MỚI LÀ NHÁNH THIẾU GUARD RỖNG.**
        //   · Create: `if (string.IsNullOrEmpty(strStartDate)) row["StartDate"] = **DBNull.Value**; else row["StartDate"] = strStartDate;`
        //     (tương tự cho `EndDate`) — có nhánh `else` đàng hoàng.
        //   · Update: `row["StartDate"] = strStartDate;` · `row["EndDate"] = strEndDate;` — **gán thẳng, không guard**.
        //   ⇒ Sửa cấu hình mà bỏ trống ngày ⇒ **chuỗi rỗng đi vào cột `datetime`**: hoặc ném lỗi kiểu, hoặc rơi về
        //     `1900-01-01` tuỳ provider — chứ **không** thành NULL như khi tạo mới.
        //   📌 Ở #570/#573/#575 thì nhánh SỬA là bên xoá trắng còn nhánh TẠO bỏ qua; ở đây **đảo ngược**. Không có
        //     quy ước chung nào cả — **phải đọc từng cặp**, không suy từ cặp đã đọc.
        // 🔴 **UPDATE KHÔNG KIỂM `Rows.Count` TRƯỚC KHI ĐỌC `Rows[0]`**:
        //     `GetTableContents(_dbMain, "Email_ConfigSendAuto", "top 1 *", "", "ConfigAutoID", "=", strConfigAutoID)`
        //     rồi **ngay** `Rows[0]["DealerCode"] = …` ⇒ id không tồn tại là **`IndexOutOfRangeException` thô**.
        //   ⇒ **Cùng lỗi, cùng file** với `EmailSendEmailUpdateStatus` (#588) ⇒ đây là **khuôn của cả `SendMail.cs`**,
        //     không phải sơ suất lẻ. (Đối chiếu: `CheckExistPayment` bên `Debit.cs` **có** kiểm.)
        // 🔴 **`#region // Check:` CỦA CREATE HOÀN TOÀN RỖNG** (trích theo #403) — và **UPDATE thì không có khối đó**.
        //   ⇒ `DealerCode` và `AutoTime` được gán **vô điều kiện ở cả hai nhánh**: cấu hình có thể lưu với **giờ chạy
        //     rỗng**, và job hẹn giờ sẽ **không bao giờ khớp** — im lặng, không lỗi.
        // 🔴 **UPDATE KHÔNG RÀNG BUỘC ĐẠI LÝ**: câu tra chỉ có `"ConfigAutoID", "=", …` ⇒ đại lý A sửa được cấu hình
        //   gửi thư của đại lý B (lặp lại #588 — cùng file, cùng kiểu).
        // ⚠️ **HAI CƠ CHẾ GHI TRONG MỘT CẶP**: Create dùng `GetSchema` + `Rows.Add(NewRow())` + `SaveData(table, dt)`
        //   **không** truyền danh sách cột ⇒ ghi **mọi** cột; Update truyền `alEffectiveColumn` (11 cột). Cùng bảng,
        //   hai hợp đồng ghi khác nhau (đã gặp ở #575 với `Ser_CusDebit`).
        // ⚠️ `"top 1 *"` + `orderBy` rỗng — **lần thứ ba** gặp khuôn này (#571, #588); tra theo khoá nên vô hại.
        app.MapPost("/api/emailconfigsendauto/{id:long}/update", async (long id, EmailConfigSendAutoDto dto,
            AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            var qy = db.EmailConfigSendAutos.Where(x => x.OrgId == t.OrgId && x.Id == id);
            // GUARD nguồn KHÔNG có: ràng buộc đại lý.
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            var row = await qy.FirstOrDefaultAsync();
            // GUARD nguồn KHÔNG có: kiểm tồn tại (nguồn đọc thẳng Rows[0]).
            if (row is null)
                return Results.NotFound(new
                {
                    id,
                    sourceWouldThrowIndexOutOfRange = "GetTableContents roi doc thang Rows[0], khong kiem Rows.Count — giong #588 cung file",
                });

            var mode = (dto.SendMode ?? "").Trim();
            if (mode.Length > 0 && !emailSendModeNames.ContainsKey(mode))
                return Results.BadRequest(new { error = "SendMode phải là 1 (một lần) | 2 (hàng ngày) | 3 (hàng tuần)." });
            var type = (dto.TypeEmail ?? "").Trim();
            if (type.Length > 0 && !emailTypeNamesByScreen["history"].ContainsKey(type))
                return Results.BadRequest(new { error = "TypeEmail phải nằm trong 0..7 (0 = chưa phân loại)." });
            // GUARD nguồn KHÔNG có: giờ chạy rỗng ⇒ job không bao giờ khớp.
            if (string.IsNullOrWhiteSpace(dto.AutoTime))
                return Results.BadRequest(new
                {
                    error = "AutoTime bat buoc — nguon gan vo dieu kien nen luu duoc gio chay RONG va job khong bao gio khop.",
                    sourceAssignsAutoTimeUnconditionally = true,
                });

            row.DealerCode = dto.DealerCode?.Trim().ToUpperInvariant() ?? row.DealerCode;
            row.AutoTime = dto.AutoTime;
            // ĐÚNG NGUỒN Ở CHỖ CÓ NGHĨA, KHÁC Ở CHỖ HỎNG: nguồn gán thẳng chuỗi rỗng vào cột datetime.
            row.StartDate = dto.StartDate;
            row.EndDate = dto.EndDate;
            row.Description = string.IsNullOrWhiteSpace(dto.Description) ? null : dto.Description;
            row.SendMode = mode.Length == 0 ? null : mode;
            row.IsActive = string.IsNullOrWhiteSpace(dto.IsActive) ? null : dto.IsActive!.Trim();
            row.TypeEmail = type.Length == 0 ? null : type;
            row.ConfigDate = dto.ConfigDate;
            row.AutoDate = dto.AutoDate;
            row.AutoDay = dto.AutoDay;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.Id, row.DealerCode, row.AutoTime, row.StartDate, row.EndDate,
                row.SendMode, row.TypeEmail, row.IsActive, row.ConfigDate, row.AutoDate, row.AutoDay,
                emptyDateHandlingInvertedVsCreate = "Create co else DBNull cho StartDate/EndDate; Update gan THANG => chuoi rong vao cot datetime",
                noConventionAcrossPairs = "o #570/#573/#575 nhanh SUA la ben xoa trang; o day nguoc lai — phai doc tung cap",
                guardsAddedByPort = new[] { "kiem ton tai", "rang buoc DealerCode", "AutoTime khac rong" },
                sourceUpdateHasNoCheckRegion = "Create co #region Check nhung RONG; Update khong co khoi do",
                sourceNoDealerScopeOnUpdate = "cau tra chi co ConfigAutoID = ... nen dai ly A sua duoc cau hinh cua dai ly B",
                twoWriteContractsInOnePair = "Create: GetSchema + SaveData KHONG truyen danh sach cot (ghi moi cot); Update: truyen alEffectiveColumn 11 cot",
                topOneWithoutOrderByThirdTime = "khuon TOP-khong-ORDER-BY lan thu ba (#571, #588)",
            });
        }).RequireAuthorization();


        // Nguồn có `Email_ConfigSendAuto_Cancel` RIÊNG, tách khỏi `_Delete` ⇒ huỷ = **tắt cờ**, không xoá bản ghi.
        app.MapPost("/api/emailconfigsendauto/{id:long}/cancel", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.EmailConfigSendAutos.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.IsActive = "0";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.IsActive, note = "Nguồn tách Cancel khỏi Delete ⇒ huỷ là TẮT CỜ, không xoá." });
        }).RequireAuthorization();


        // ===== 🔴🔴 #608 `Ser_OrderPart_UpdateStatus` (`PartOrder.cs:3061`) — **CHỈ GHI MỘT DB TRONG KHI TẠO GHI BA** =====
        // Toàn bộ phần làm việc **đúng bốn dòng**:
        //     `DataTable dt_Ser_OrderPart = GetTableContents(**_dbMain**, "Ser_Part_Order", "top 1 *", "", "OrderPartID", "=", strOrderPartID);`
        //     `dt_Ser_OrderPart.Rows[**0**]["Status"] = strStatus; alEffectiveColumn.Add("Status");`
        //     `**_dbMain**.SaveData("Ser_Part_Order", dt_Ser_OrderPart, alEffectiveColumn.ToArray());`
        //
        // 🔴🔴 **GHI MỘT DB, TRONG KHI CÙNG BẢNG ĐÓ CÁC HÀM KHÁC GHI BA**: `Ser_Part_OrderCreate` / `_Update`
        //   (#605) mở giao dịch và ghi **`_dbMain` + `_dbWH` + `_dbDealer`**; `SerPartOrderDelete` (#606) cũng xoá
        //   ba nơi. Riêng hàm đổi **trạng thái** chỉ đụng `_dbMain` (và `bNeedTransaction` cũng chỉ mở Main).
        //   ⇒ Đơn được duyệt/huỷ ở trung tâm, **kho và đại lý vẫn thấy trạng thái cũ** — không lỗi, không log.
        //   ⇒ **Biến thể thứ TƯ** của họ "nhiều DB, một thao tác": #571 (xoá **quên** dealer) · #573 (ghi dealer
        //     **ngoài** giao dịch) · #598 (**xoá một bên, chèn hai bên**) · **#608 (ghi một DB trong khi tạo ghi ba)**.
        //     Ba cái trước là **gõ nhầm/sót**; cái này là **thiếu hẳn hai lời gọi** — nặng hơn vì trạng thái là thứ
        //     mọi màn tra cứu đều lọc theo.
        // 🔴 **KHÔNG KIỂM `Rows.Count` TRƯỚC `Rows[0]`** ⇒ `OrderPartID` sai là **`IndexOutOfRangeException` thô**.
        //   Trước nay mẫu này đếm được **bốn** lần trong `SendMail.cs` (#588/#589/#592/#593) nên tôi ghi là *"khuôn
        //   của cả file đó"*. Nay gặp lại ở **`PartOrder.cs`** ⇒ **mở rộng kết luận**: đây là **khuôn toàn hệ**,
        //   không riêng một file. (Đối chứng vẫn đứng: `CheckExistPayment` bên `Debit.cs` **có** kiểm.)
        // 🔴 **KHÔNG KIỂM GIÁ TRỊ `strStatus`** ⇒ ghi **bất kỳ chuỗi nào** vào cột trạng thái ⇒ đơn rơi khỏi mọi bộ
        //   lọc trạng thái của màn tra cứu (`Ser_Part_OrderGet` lọc `si.IsActive` và `Status`). Lặp lại #588 —
        //   và là **mắt xích thứ SÁU** của chuỗi "cột phân loại bị ghi bừa/NULL" (#575 · #579 · #588 · #591 · #593).
        // 🔴 **KHÔNG RÀNG BUỘC ĐẠI LÝ**: tra chỉ theo `OrderPartID` ⇒ đại lý A đổi trạng thái đơn của đại lý B.
        // ⚠️ **Chú thích sai tên bảng**: khối mang nhãn `#region // **Ser_RO**:` nhưng bảng thao tác là
        //   `Ser_Part_Order` — thêm một dấu vết chép khối (cùng họ #602 mã lỗi lạc cụm, #607 chú thích đúng/mã sai).
        // ⚠️ `"top 1 *"` + `orderBy` rỗng — khuôn `TOP` không `ORDER BY` (#571/#588/#589), ở đây tra theo khoá nên vô hại.
        app.MapPost("/api/supplierpartorders/{orderNo}/status", async (string orderNo, AppDbContext db,
            ITenantContext t, string? status, string? dealerCode) =>
        {
            var no = orderNo.Trim().ToUpperInvariant();
            var st = (status ?? "").Trim();

            // GUARD nguồn KHÔNG có: trạng thái rỗng/lạ.
            if (st.Length == 0)
                return Results.BadRequest(new
                {
                    error = "status bat buoc — nguon ghi thang bat ky chuoi nao vao cot trang thai.",
                    sourceHasNoStatusValidation = true,
                });
            if (!supplierPartOrderStatusNames.ContainsKey(st))
                return Results.BadRequest(new
                {
                    error = $"status khong hop le: {st}",
                    allowed = supplierPartOrderStatusNames.Keys,
                    sixthLinkOfSameChain = "#575 DebitType, #579 IsActive, #588 trang thai email, #591 luc NAP, #593 luc SUA, #608 trang thai don hang",
                });

            var qy = db.SupplierPartOrders.Where(x => x.OrgId == t.OrgId && x.OrderNo == no);
            // GUARD nguồn KHÔNG có: ràng buộc đại lý.
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            var h = await qy.FirstOrDefaultAsync();
            // GUARD nguồn KHÔNG có: kiểm tồn tại (nguồn đọc thẳng Rows[0]).
            if (h is null)
                return Results.NotFound(new
                {
                    orderNo = no,
                    sourceWouldThrowIndexOutOfRange = "GetTableContents roi doc thang Rows[0], khong kiem Rows.Count",
                });

            var old = h.Status;
            h.Status = st;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                h.OrderNo, oldStatus = old, newStatus = h.Status,
                statusName = supplierPartOrderStatusNames.TryGetValue(st, out var nm) ? nm : null,
                sourceWritesMainOnly = "chi _dbMain.SaveData; Create/Update (#605) ghi ca _dbMain + _dbWH + _dbDealer, Delete (#606) xoa ba noi",
                fourthVariantOfMultiDbBug = "#571 quen dealer, #573 ngoai giao dich, #598 xoa mot ben chen hai ben, #608 ghi mot DB trong khi tao ghi ba",
                consequence = "don duoc duyet/huy o trung tam nhung kho va dai ly VAN thay trang thai cu — khong loi khong log",
                rowsZeroWithoutCountCheck = "mau nay tung dem duoc BON lan trong SendMail.cs (#588/#589/#592/#593); nay gap o PartOrder.cs => KHUON TOAN HE, khong rieng mot file",
                noDealerScopeInSource = "tra chi theo OrderPartID => dai ly A doi trang thai don cua dai ly B",
                regionCommentNamesWrongTable = "khoi mang nhan #region // Ser_RO: nhung bang thao tac la Ser_Part_Order",
                guardsAddedByPort = new[] { "status khac rong va thuoc bang ma", "rang buoc DealerCode", "kiem ton tai" },
            });
        }).RequireAuthorization();


        app.MapGet("/api/supplierpartorders/statuses", () => Results.Ok(new
        {
            statuses = supplierPartOrderStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            // ===== #611 =====
            deliveryStatuses = supplierPartOrderDeliveryStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            liveVariantDroppedDeliveryStatusColumn = "ban _old (:1608) CO case tinh tu SumDeliveryQuantity; ban LIVE Ser_Part_OrderGet (:1886) BO han",
            allGatewaysCallLiveVariant = "WSCarSv.asmx.cs:23630 va TERP.WSCarSv/App_Code/WSCarSv.cs:32021 deu goi ban LIVE => _old CHET",
            threeFindingsCombine = "bo cot tinh-ra (#611) + Status ghi duoc bat ky chuoi (#608) + Status chi ghi mot DB (#608) => KHONG con cach nao phat hien lech",
            portKeepsBothForReconciliation = "MiniHTC tra ca status (cot) lan deliveryStatus (tinh lai) — nay la duong DUY NHAT de doi soat",
            sysUserJoinMovedToCrossDb = "ban _old: INNER JOIN Sys_user; ban LIVE: INNER JOIN [CommonCenter].[dbo].Sys_user — van INNER nen don co UserCreate khong ton tai o trung tam se MAT khoi danh sach (#410, cung kieu chuyen nhu #581)",
            liveVariantDroppedMylockHint = "FROM Ser_Part_Order si (khong con --//[mylock]) trong khi ban _old co => lech chuan nha, cong cu quet theo dau nay se bo sot bang",
            note = "Bộ mã TRỘN số + chữ trong cùng một cột (chỉ CONF là mã chữ). Mã ngoài bốn giá trị ⇒ nhãn NULL (nguồn không có ELSE).",
        })).RequireAuthorization();


        // ===== 🔴🔴 #617 BIÊN BẢN LỆNH SỬA CHỮA (`SerROReport_WH20220926`, `BizCarSv.WH.cs:1190`) =====
        // DIFF với bản trần `SerROReport_WH` (`:975`) — **cực gọn, chỉ MỘT khác biệt thật**: bản mới thêm cột
        //   `, rp.**FlagAccessory**` vào bảng thứ 6 (`Ser_ROPartItems`). TRACE WS: `WSCarSv.asmx.cs:32738` gọi
        //   `SerROReport_WH**20220926**` (lưu ý: hậu tố **không** có dấu `_`), hai file WS cũ gọi bản trần ⇒ bản trần **chết**.
        // Kết quả gồm **7 bảng**: `#tbl_ser_ro` (tạm) · Sys_User · Ser_RO · Ser_Customer · Ser_Car · Mst_ReportHeader ·
        //   Ser_ROPartItems (+ dịch vụ).
        //
        // 🔴🔴 **CỘT THÀNH TIỀN LÀ CHUỖI RỖNG CỨNG**: bảng phụ tùng chọn
        //     `, rp.Quantity, rp.Price, rp.Factor, **'' Amount**, (Isnull(rp.VAT,0)) VAT, rp.Note`
        //   ⇒ Cột `Amount` (**thành tiền**) **không được tính**, luôn là **chuỗi rỗng**. Biên bản in ra có số lượng,
        //     đơn giá, hệ số, VAT — nhưng **ô thành tiền trống**, và chỗ gọi phải tự nhân lại.
        //   ⚠️ Đây là **chứng từ in** (họ #567/#582): ô trống trên giấy là lỗi nghiệp vụ, không chỉ lệch số.
        //   📌 Port **tính thật** `quantity × price × factor × (1 + vat/100)` và nêu cờ.
        //
        // ⚪ **HAI KIỂM TRA ÂM TÍNH — SUÝT BÁO NHẦM, ĐỌC TIẾP MỚI RÕ**:
        //   1) Cờ `zzzzClauseWhere_strROIDConditionList` sinh ra mệnh đề dùng alias **`r`**
        //      (`BuildClause("and", "**r**.ROID", …)`) và được chèn vào **cả** câu `sys_user`. Thoạt nhìn tưởng
        //      *"multi-part identifier 'r.ROID' could not be bound"* vì câu đó `FROM sys_user **t**`. Đọc tiếp thì
        //      thấy câu đó **có** `left join #tbl_ser_ro **r** on t.Usercode = r.Creator` (kèm chú thích `issue 962`)
        //      ⇒ alias `r` **tồn tại** ⇒ **không lỗi**. Lại một ca của luật *"đọc tới khi THẤY"* (như #592/#590).
        //   2) Cờ `zzzzClauseWhere_strDealerCodeConditionList` dùng alias **`t`** và được chèn vào **hai** câu khác
        //      bảng: `sys_user **t**` và `Mst_ReportHeader **t**` ⇒ **cả hai đều có** alias `t` ⇒ chạy đúng.
        //      ⚠️ Nhưng đây là **trùng hợp may mắn**: hai bảng khác nhau **tình cờ** cùng đặt alias một chữ. Thêm một
        //      câu thứ ba dùng alias khác là **vỡ** — cùng dạng rủi ro "một mệnh đề chèn vào nhiều câu" đã ghi ở #574.
        // 🔴 `left join #tbl_ser_ro r` **kèm** `where … r.ROID …` ⇒ **LEFT hoá INNER** (luật #414, câu hỏi thứ ba).
        //   ⚪ Ở đây **đúng ý**: bảng Sys_User của biên bản chỉ cần **người tạo lệnh**, không phải danh mục người dùng
        //     (hai chú thích `issue 962` cho thấy là thay đổi có chủ đích). Ghi rõ để lần sau không báo nhầm là bug.
        // 🔴 `INNER JOIN #tbl_ser_ro` ở bảng **Ser_Customer** và **Ser_Car** ⇒ lệnh không khớp khách/xe **rơi khỏi**
        //   biên bản (#410) — port đếm.
        app.MapGet("/api/ro-reports/{roNo}", async (AppDbContext db, ITenantContext t, string? roNo) =>
        {
            var no = (roNo ?? "").Trim().ToUpperInvariant();
            if (no.Length == 0) return Results.BadRequest(new { error = "roNo bat buoc." });
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (ro is null) return Results.NotFound(new { roNo = no });

            var cus = ro.CusID == null ? null
                : await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CusCode == ro.CusID);
            var car = ro.Vin == null ? null
                : await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.FrameNo == ro.Vin);
            var creator = ro.Creator == null ? null
                : await db.SysUsers.FirstOrDefaultAsync(u => u.OrgId == t.OrgId && u.UserCode == ro.Creator);

            var partRows = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id).AsNoTracking().ToListAsync();
            var parts = partRows.Select(p => new
            {
                p.PartCode, p.PartName, p.Unit,
                quantity = p.NeedQty, price = p.UnitPrice, factor = p.Factor, vat = p.Vat, p.Note,
                flagAccessory = p.FlagAccessory,                       // cột bản LIVE THÊM
                // Nguồn trả '' Amount (chuỗi rỗng cứng) — port TÍNH THẬT.
                amount = p.UnitPrice * p.NeedQty * p.Factor * (1m + p.Vat / 100m),
            }).ToList();

            var services = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id)
                .Select(x => new { x.SerCode, x.SerName, x.Price, x.Factor, x.Vat, x.Amount, x.ExpenseType }).ToListAsync();

            return Results.Ok(new
            {
                roNo = no, ro.Status, ro.CheckInDate, ro.DealerCode, ro.Creator,
                creatorName = creator?.UserName,
                customer = cus is null ? null : new { cus.CusCode, cus.CusName, cus.Address, cus.Mobile },
                vehicle = car is null ? null : new { car.PlateNo, car.FrameNo, car.EngineNo, car.ModelCode },
                parts, services,
                droppedByInnerJoinCustomer = cus is null,
                droppedByInnerJoinCar = car is null,
                amountIsEmptyStringInSource = "bang phu tung chon \"\" Amount — cot THANH TIEN khong duoc tinh, luon la chuoi rong; bien ban in ra co so luong/don gia/he so/VAT nhung O THANH TIEN TRONG",
                portComputesAmount = "quantity * price * factor * (1 + vat/100)",
                printedDocumentFamily = "ho #567/#582 — o trong tren giay la loi nghiep vu, khong chi lech so",
                liveVariantAddsFlagAccessory = "ban _WH20220926 chi khac ban tran DUNG MOT cot: rp.FlagAccessory (hau to KHONG co dau gach duoi)",
                negativeCheckAliasRBound = "co ROID dung alias r va duoc chen vao ca cau sys_user; cau do CO left join #tbl_ser_ro r on t.Usercode = r.Creator nen alias r TON TAI => khong loi (luat doc-toi-khi-thay)",
                negativeCheckAliasTLucky = "co DealerCode dung alias t va duoc chen vao HAI cau khac bang (sys_user t va Mst_ReportHeader t) — ca hai deu co alias t, nhung day la TRUNG HOP may man; them cau thu ba alias khac la VO (rui ro #574)",
                leftJoinTurnedInnerButIntended = "left join #tbl_ser_ro r + where r.ROID => hoa INNER; o day DUNG Y vi bang Sys_User cua bien ban chi can NGUOI TAO lenh (hai chu thich issue 962)",
                sevenResultTables = new[] { "#tbl_ser_ro", "Sys_User", "Ser_RO", "Ser_Customer", "Ser_Car", "Mst_ReportHeader", "Ser_ROPartItems" },
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #616 HOÁ ĐƠN LỆNH SỬA CHỮA (`Ser_ROInvoice_Get_WH_New20220926`, `BizCarSv.WH.cs:2778`) =====
        // Hàm có **BỐN** bản: trần (`:1742`) · `_New20181105` (`:2085`) · `_New20200118` (`:2439`) ·
        //   `_New20220926` (`:2778`). TRACE WS: `WSCarSv.asmx.cs:32579` gọi bản **`_New20220926`**; hai file WS cũ
        //   gọi `_New20200118` ⇒ ba bản kia **chết**. DIFF hai bản gần nhau nhất (`20200118` → `20220926`):
        //
        // ⚪ **HIẾM — BẢN MỚI SỬA ĐÚNG MỘT BUG CỦA BẢN CŨ** (phải ghi, vì gần như mọi lượt trước bản mới đều làm hỏng thêm):
        //   Bản cũ có **ba** khối `case` cùng khuôn *"lệnh sửa có tên khách riêng thì lấy của lệnh"*:
        //     `case when not ro.CusName is null then **ro.CusAddress** … end CusAddress`   ← **ĐÚNG**
        //     `case when not ro.CusName is null then **cus.Tel**       … end CusTel`       ← **SAI**
        //     `case when not ro.CusName is null then **cus.Mobile**    … end CusMobile`    ← **SAI**
        //   ⇒ Điều kiện hỏi *"lệnh có tên khách riêng không"* nhưng hai khối sau lại lấy số điện thoại **từ hồ sơ**
        //     **khách** chứ không phải **từ lệnh** ⇒ hoá đơn in **số điện thoại của hồ sơ**, dù người nhận xe khai số
        //     khác trên lệnh. Ba khối cạnh nhau, **một đúng hai sai** — dấu vết chép khối rồi sửa thiếu.
        //   ⇒ Bản `_New20220926` **thay cả ba** bằng `isnull(ro.X, isnull(cus.X, cus.ContX))` — mạch lạc và đúng thứ
        //     tự ưu tiên. **Bản mới ở đây là bản sửa bug.**
        // 🔴 **BẢN MỚI THÊM MỘT LOẠT `isnull(ro.X, car.X)` CHO THÔNG TIN XE**: `ModelID` · `PlateNo` · `FrameNo` ·
        //   `EngineNo` · `ColorCode` · `TradeMarkCode` · `BatteryNo` · `SerialNo` · `WarrantyRegistrationDate` ·
        //   `WarrantyExpiresDate` · `WarrantyKM`. ⇒ Trước đó hoá đơn lấy thông tin xe từ **một nguồn duy nhất**;
        //     nay ưu tiên **bản chụp trên lệnh**, thiếu mới lấy **hồ sơ xe**. Đây là **quy tắc nghiệp vụ thật**:
        //     chứng từ phải in đúng thứ đã ghi lúc tiếp nhận, kể cả khi hồ sơ xe **đổi sau đó**.
        // 🔴 **HAI BẢNG DANH MỤC ĐƯỢC NỐI HAI LẦN**: bản mới thêm `left join ser_mst_Model **mdl1**` và
        //   `left join ser_mst_TradeMark **tm1**` rồi lấy `isnull(tm1.TradeMarkName, tm.TradeMarkName)` —
        //   một nhánh nối theo mã **trên lệnh**, một nhánh theo mã **của xe**. Cần thiết để khớp quy tắc trên,
        //   nhưng làm câu truy vấn nặng thêm và **dễ nở dòng** nếu danh mục có mã trùng.
        // 🔴 **BẢN MỚI TRẢ THÊM BẢNG THỨ TƯ** `Ser_RO_MemberVoucher` (voucher hội viên) và cột
        //   `ro.PointConsumptionPrm` (điểm tiêu dùng) ⇒ **hình dạng kết quả đổi**: chỗ gọi bản cũ đọc `Tables[0..2]`,
        //   bản mới có `Tables[3]`. §12 không bắt được loại thay đổi này.
        app.MapGet("/api/ro-invoices/{roNo}", async (AppDbContext db, ITenantContext t, string? roNo) =>
        {
            var no = (roNo ?? "").Trim().ToUpperInvariant();
            if (no.Length == 0) return Results.BadRequest(new { error = "roNo bat buoc." });
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (ro is null) return Results.NotFound(new { roNo = no });

            var cus = ro.CusID == null ? null
                : await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CusCode == ro.CusID);
            var car = ro.Vin == null ? null
                : await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.FrameNo == ro.Vin);

            string? Pick(string? onOrder, string? onProfile, string? onContact = null)
                => !string.IsNullOrWhiteSpace(onOrder) ? onOrder
                 : !string.IsNullOrWhiteSpace(onProfile) ? onProfile : onContact;

            // Bản LIVE: isnull(ro.X, isnull(cus.X, cus.ContX)) — ưu tiên BẢN CHỤP TRÊN LỆNH.
            var customer = new
            {
                cusCode = ro.CusID,
                cusName = Pick(ro.CusName, cus?.CusName, cus?.ContName),
                cusAddress = Pick(ro.CusAddress, cus?.Address),
                cusTel = Pick(ro.CusTel, cus?.Tel),
                cusMobile = Pick(ro.CusMobile, cus?.Mobile),
                idCardNo = Pick(ro.IDCardNo, cus?.IDCardNo),
            };

            // Bản LIVE: isnull(ro.X, car.X) cho 11 cột thông tin xe.
            var vehicle = new
            {
                plateNo = Pick(ro.LicensePlate, car?.PlateNo),
                frameNo = Pick(ro.Vin, car?.FrameNo),
                engineNo = car?.EngineNo,
                modelCode = car?.ModelCode,
                colorCode = car?.ColorCode,
                tradeMarkCode = car?.TradeMark,
                batteryNo = car?.BatteryNo,
                serialNo = car?.SerialNo,
                warrantyRegistrationDate = car?.WarrantyRegistrationDate,
                warrantyExpiresDate = car?.WarrantyExpiresDate,
                warrantyKM = car?.WarrantyKM,
            };

            var services = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id)
                .Select(x => new { x.SerCode, x.SerName, x.Price, x.Factor, x.Vat, x.Amount }).ToListAsync();
            var parts = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id)
                .Select(x => new { x.PartCode, x.PartName, x.NeedQty, x.UnitPrice, x.Vat, x.Amount }).ToListAsync();
            var memberVouchers = await db.RoVoucherUses.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id)
                .OrderBy(x => x.VoucherNo)
                .Select(x => new { x.MemberNo, x.VoucherNo, x.PointVCUse, x.AppliedAt })
                .ToListAsync();

            return Results.Ok(new
            {
                roNo = no, ro.Status, ro.CheckInDate, ro.ActualDeliveryDate, ro.DealerCode,
                pointConsumptionPrm = ro.PointConsumptionPrm,   // cột bản LIVE THÊM
                customer, vehicle,
                services, parts,
                memberVouchers,                                  // bảng thứ TƯ của bản LIVE — Ser_RO_MemberVoucher (BizCarSv.Service.RO.cs:2512-2519)
                liveVariantIsNew20220926 = "WSCarSv.asmx.cs:32579 goi _New20220926; hai file WS cu goi _New20200118 => ba ban kia CHET",
                newVariantFixedOldBug = "ban cu co BA khoi case cung khuon: CusAddress lay ro.CusAddress (DUNG) nhung CusTel lay cus.Tel va CusMobile lay cus.Mobile (SAI) — dieu kien hoi ro.CusName con gia tri lay tu ho so khach; ban moi thay ca ba bang isnull(ro.X, isnull(cus.X, cus.ContX))",
                rareCaseNewerVariantIsTheFix = "gan nhu moi luot truoc ban moi lam hong them; day la lan ban moi SUA BUG",
                vehicleFieldsNowPreferOrderSnapshot = "isnull(ro.X, car.X) cho 11 cot: ModelID/PlateNo/FrameNo/EngineNo/ColorCode/TradeMarkCode/BatteryNo/SerialNo/WarrantyRegistrationDate/WarrantyExpiresDate/WarrantyKM",
                whyItMatters = "chung tu phai in dung thu da ghi luc tiep nhan, ke ca khi ho so xe DOI SAU DO",
                catalogJoinedTwice = "left join ser_mst_Model mdl1 va ser_mst_TradeMark tm1 (theo ma tren LENH) ben canh mdl/tm (theo ma cua XE); isnull(tm1.TradeMarkName, tm.TradeMarkName)",
                resultShapeChanged = "ban moi tra them Tables[3] = Ser_RO_MemberVoucher va cot ro.PointConsumptionPrm => cho goi ban cu chi doc Tables[0..2]; §12 khong bat duoc loai thay doi nay"
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #614 BẢN THỨ BA `Ser_Part_OrderGet_StatusList_WH` (`BizCarSv.WH.cs:29834`) — **HAI CỔNG, HAI SỐ ĐƠN** =====
        // Hàm này nằm ở **file khác** (`BizCarSv.WH.cs`, không phải `PartOrder.cs`) nên grep theo file sẽ trượt —
        //   phải grep theo **tên hàm** (bài học #582: hàm nằm nhầm/khác file).
        // TRACE WS: `WSCarSv.asmx.cs:**29274**` gọi bản `_WH`; `:23686` gọi bản Dealer (#613). **Cả hai đều sống.**
        //
        // 🔴🔴 **BẢN `_WH` GIỮ SUBQUERY — KHÔNG NUỐT ĐƠN; BẢN DEALER DÙNG `inner join` — NUỐT**:
        //     bản `_WH`  : `, (select sum(t.DeliveryQuantity) from Ser_Part_OrderDetail t with(nolock) where t.OrderPartID = si.OrderPartID) SumDeliveryQuantity`
        //     bản Dealer: **hai dòng đó bị comment**, thay bằng `inner join Ser_Part_OrderDetail f … group by …`
        //   ⇒ Cùng một màn tra cứu đơn hàng: **cổng kho** trả **cả** đơn chưa có dòng chi tiết, **cổng đại lý** thì
        //     **không**. Người dùng thấy đơn ở màn này mà **không thấy** ở màn kia — và không có thông báo nào.
        //   ⇒ Đây là **lần thứ ba** gặp "hai cổng WS, hai luật" trong cùng cụm: #604 (cấp số: có/không lọc ngày) ·
        //     #611/#613 (bỏ cột + bỏ bộ lọc `StatusText`) · **#614 (nuốt/không nuốt đơn)**. Cụm `Ser_Part_Order`
        //     **không có một định nghĩa thống nhất** về "danh sách đơn hàng".
        // 🔴 **`SELECT distinct` CHỈ CÓ Ở BẢN DEALER**: bản `_WH` là `SELECT` trần. ⇒ Dấu hiệu bản Dealer **đã từng
        //   nở dòng** (vì `inner join` sang bảng chi tiết) và được vá bằng `distinct` — vá **triệu chứng**, không vá
        //   **nguyên nhân**: `distinct` khử trùng lặp nhưng **không** trả lại các đơn đã bị `inner join` loại.
        // 🔴 **ĐỌC DB KHÁC NHAU**: bản `_WH` đọc `_dbWH`; bản Dealer đọc `_dbDealer`; bản chết `_StatusList01` đọc
        //   `_dbMain` ⇒ **ba bản, ba DB** cho cùng một câu hỏi (mở rộng họ #560/#581/#613).
        // 📌 MiniHTC một DB ⇒ endpoint `/api/supplierpartorders` **giữ đơn** (như bản `_WH`) và trả
        //   `ordersWithoutLinesDroppedBySource` để thấy bản Dealer sẽ nuốt bao nhiêu.
        //
        // ===== 🔴🔴 #613 DIFF `Ser_Part_OrderGet_StatusList01` (`:2169`, CHẾT) vs `_StatusList` (`:2466`, LIVE) =====
        // TRACE WS: `WSCarSv.asmx.cs:23686` và `TERP.WSCarSv/App_Code/WSCarSv.cs:32112` đều gọi bản **không hậu tố**
        //   ⇒ `_StatusList01` **chết**. (Còn một bản thứ ba `_StatusList_**WH**` ở `:29274` — vào hàng đợi.)
        //
        // 🔴🔴 **BẢN CHẾT CÓ BỘ LỌC THEO NHÃN TRẠNG THÁI, BẢN LIVE BỎ HẲN**:
        //     `_StatusList01`: tham số `strStatusTextList` →
        //         `BuildClauseConditionList("and", "fo.**StatusText**", strStatusTextList, "|")`
        //         (dùng ở **hai** chỗ trong câu: `:151` và `:189`)
        //     `_StatusList` (LIVE): **không có** tham số đó.
        //   ⇒ **CỦNG CỐ #611 bằng bằng chứng thứ hai**: ở #611 tôi thấy bản LIVE của `Ser_Part_OrderGet` **bỏ cột**
        //     `StatusText`; nay thấy bản LIVE của `_StatusList` **bỏ luôn bộ lọc** theo nhãn đó. Hai hàm khác nhau,
        //     cùng một hướng ⇒ khẳng định "gỡ khái niệm trạng-thái-giao-hàng" là **chủ đích nhất quán**, không phải sót.
        //     Kết luận cũ ở #611 (*"bỏ là có chủ đích"*) nay **có cơ sở**, không còn là suy đoán từ một chỗ.
        // 🔴🔴 **BẢN LIVE ĐỔI CÁCH TÍNH SỐ LƯỢNG GIAO — TỪ SUBQUERY SANG `inner join`** (đổi **hình dạng kết quả**):
        //     bản chết: `(select sum(t.DeliveryQuantity) from Ser_Part_OrderDetail t where t.OrderPartID = si.OrderPartID) SumDeliveryQuantity`
        //     bản LIVE: hai dòng đó **bị comment** (`:80-81`), thay bằng
        //               `inner join Ser_Part_OrderDetail f … group by … sum(f.DeliveryQuantity) SumDeliveryQuantity`
        //   ⇒ Subquery **giữ** đơn không có dòng chi tiết (trả NULL); `inner join` thì **loại hẳn** đơn đó khỏi danh
        //     sách. ⇒ **Đơn vừa tạo, chưa nhập dòng phụ tùng nào, BIẾN MẤT khỏi màn tra cứu** — đúng câu hỏi §12
        //     *"dòng có bị nuốt không?"*. Port dùng `left join` (giữ đơn) và **đếm** số đơn nguồn sẽ nuốt.
        // 🔴 **ĐỔI DB NGUỒN**: bản chết đọc `_dbMain`; bản LIVE đọc `_dbDealer` (cùng họ #560/#581 — hai bản của một
        //   nghiệp vụ đọc hai DB khác nhau).
        // 🔴 Bản LIVE **thêm ba bộ lọc**: `strPartCodeConditionList` · `strOrderConfirmNoConditionList` ·
        //   `strOrderCreatorCodeConditionList` ⇒ tra được theo **mã phụ tùng**, **số xác nhận**, **người tạo**.
        // ⚠️ Bản chết dùng **thế hệ log cũ** (`_log.WriteLogAsync`), bản LIVE dùng `ProcessBizReq` — dấu hiệu phụ để
        //   đoán bản nào mới, nhưng **không** đủ để kết luận bản nào sống (xem #579: kiểu cũ mà vẫn sống).
        app.MapGet("/api/supplierpartorders", async (AppDbContext db, ITenantContext t,
            string? status, string? dealer, string? supplier, string? orderNo, string? includeDeleted,
            string? partCode, string? confirmNo, string? creatorCode) =>
        {
            // 🔴 #298 XOÁ MỀM: hàm LIVE `Ser_Part_OrderGet` lọc `si.IsActive = '1'` ở BA chỗ. Port cũ trả cả đơn
            //   đã xoá. `includeDeleted=1` để soi dữ liệu, mặc định theo nguồn.
            var qy = db.SupplierPartOrders.Where(x => x.OrgId == t.OrgId);
            if (includeDeleted != "1") qy = qy.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.Status == status);
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(x => x.DealerCode == dealer!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(supplier)) qy = qy.Where(x => x.SupplierID == supplier);
            if (!string.IsNullOrWhiteSpace(orderNo)) qy = qy.Where(x => x.OrderNo.Contains(orderNo!) || (x.OrderNoUser != null && x.OrderNoUser.Contains(orderNo!)));
            // #613: ba bộ lọc bản LIVE THÊM so với bản chết.
            if (!string.IsNullOrWhiteSpace(confirmNo)) qy = qy.Where(x => x.ConfirmNo == confirmNo!.Trim());
            if (!string.IsNullOrWhiteSpace(creatorCode)) qy = qy.Where(x => x.UserCreate == creatorCode!.Trim());
            if (!string.IsNullOrWhiteSpace(partCode))
            {
                var pc = partCode!.Trim().ToUpperInvariant();
                var idsByPart = await db.SupplierPartOrderLines
                    .Where(l => l.OrgId == t.OrgId && l.PartCode == pc)
                    .Select(l => l.SupplierPartOrderId).Distinct().ToListAsync();
                qy = qy.Where(x => idsByPart.Contains(x.Id));
            }

            var heads = await qy.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            // #613: bản LIVE dùng `inner join Ser_Part_OrderDetail` ⇒ đơn KHÔNG có dòng chi tiết bị LOẠI.
            //   Port dùng left join (giữ đơn) và đếm số đơn nguồn sẽ nuốt.
            var headIds = heads.Select(x => x.Id).ToList();
            var idsWithLines = await db.SupplierPartOrderLines
                .Where(l => l.OrgId == t.OrgId && headIds.Contains(l.SupplierPartOrderId))
                .Select(l => l.SupplierPartOrderId).Distinct().ToListAsync();
            var ordersWithoutLinesDroppedBySource = heads.Count(h => !idsWithLines.Contains(h.Id));
            var ids = heads.Select(h => h.Id).ToList();
            var lines = await db.SupplierPartOrderLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.SupplierPartOrderId)).AsNoTracking().ToListAsync();
            var byOrder = lines.GroupBy(l => l.SupplierPartOrderId).ToDictionary(g => g.Key, g => g.ToList());

            var items = heads.Select(h =>
            {
                var ls = byOrder.TryGetValue(h.Id, out var v) ? v : new List<SupplierPartOrderLine>();
                decimal sumQty = ls.Sum(l => l.Quantity);
                decimal sumDlv = ls.Sum(l => l.DeliveryQuantity);
                // 🔴 #298 TIỀN THẬT của nguồn (`#tbl_Amount`, PartOrder.cs:2018-2037) — tính từ `Cost` và `VAT`,
                //   **KHÔNG** từ cột `Price`/`Amount` mà port cũ tự đặt ra, và **KHÔNG trừ `Discount`**:
                //     BeforeTax = Cost × Quantity   ·   AfterTax = Cost × Quantity × (100 + VAT) / 100
                decimal beforeTax = ls.Sum(l => (l.Cost ?? 0m) * l.Quantity);
                decimal afterTax = ls.Sum(l => (l.Cost ?? 0m) * l.Quantity * (100m + (l.VAT ?? 0m)) / 100m);
                // Đúng thứ tự nhánh của nguồn: <=0 hoặc rỗng trước, rồi < , rồi >=.
                var deliveryStatus = sumDlv <= 0 ? "Mới tạo" : (sumDlv < sumQty ? "Hàng đang về" : "Hoàn thành");
                return new
                {
                    h.OrderNo, h.OrderNoUser, h.CreateDate, h.DealerCode, h.SupplierID,
                    h.Status,
                    statusName = h.Status is not null && supplierPartOrderStatusNames.TryGetValue(h.Status, out var sn) ? sn : null,
                    h.SendDate, h.ReceivePartDate, h.UserCreate, h.UserApproved, h.ApprovedDate,
                    h.TypeOrder, h.HTCConfirm, h.PartialShipment, h.TypeTransport, h.VIN, h.ConfirmNo, h.CusCharges,
                    h.FlagActive, h.CreatedAt, h.LogLUDateTime, h.LogLUBy,   // #1431 §12
                    lineCount = ls.Count, sumQuantity = sumQty, sumDeliveryQuantity = sumDlv,
                    beforeTax, afterTax, amount = afterTax,
                    deliveryStatus,
                    // #298 PendingDeliveryQty là cột TÍNH, không lưu — kẹp sàn 0 đúng nguồn.
                    pendingDeliveryQty = ls.Sum(l => Math.Max(0m, l.Quantity - l.DeliveryQuantity)),
                };
            }).ToList();
            return Results.Ok(new
            {
                count = items.Count, items,
                // ===== #613 =====
                ordersWithoutLinesDroppedBySource,
                liveVariantUsesInnerJoinForDetail = "ban chet dung subquery (giu don khong co dong chi tiet, tra NULL); ban LIVE comment hai subquery va thay bang inner join Ser_Part_OrderDetail + group by => don vua tao chua nhap dong nao BIEN MAT khoi man tra cuu",
                liveVariantDroppedStatusTextFilter = "ban chet co strStatusTextList loc theo fo.StatusText o hai cho; ban LIVE khong co tham so do",
                confirmsIntentOf611 = "bang chung THU HAI: #611 thay ban LIVE bo COT StatusText, #613 thay ban LIVE bo BO LOC theo nhan do => go khai niem trang-thai-giao-hang la chu dich nhat quan, khong phai sot",
                liveVariantReadsDealerDb = "ban chet doc _dbMain, ban LIVE doc _dbDealer (ho #560/#581)",
                liveVariantAddedThreeFilters = new[] { "strPartCodeConditionList", "strOrderConfirmNoConditionList", "strOrderCreatorCodeConditionList" },
                thirdVariantExists = "Ser_Part_OrderGet_StatusList_WH (WSCarSv.asmx.cs:29274) — chua doc, vao hang doi",
                deadVariantUsesOldLogging = "_log.WriteLogAsync vs ProcessBizReq — dau hieu phu, KHONG du de ket luan ban nao song (xem #579)",
                // ===== #614 =====
                thirdVariantIsAlsoLive = "Ser_Part_OrderGet_StatusList_WH (BizCarSv.WH.cs:29834) duoc WSCarSv.asmx.cs:29274 goi => CA HAI ban deu song",
                whVariantKeepsSubqueryDoesNotDropOrders = "ban _WH GIU subquery SumDeliveryQuantity/SumQuantity; ban Dealer comment chung va dung inner join => cong kho tra CA don chua co dong chi tiet, cong dai ly thi KHONG",
                sameScreenTwoRowCounts = "nguoi dung thay don o man nay ma khong thay o man kia, khong co thong bao nao",
                thirdTimeTwoGatewaysTwoRules = "#604 (cap so: co/khong loc ngay), #611+#613 (bo cot + bo bo loc StatusText), #614 (nuot/khong nuot don) => cum Ser_Part_Order khong co dinh nghia thong nhat ve danh sach don hang",
                distinctOnlyOnDealerVariant = "SELECT distinct chi co o ban Dealer; ban _WH la SELECT tran => dau hieu ban Dealer tung NO DONG vi inner join roi duoc va bang distinct — va trieu chung, khong va nguyen nhan: distinct khong tra lai cac don da bi inner join loai",
                threeVariantsThreeDbs = "_StatusList01 doc _dbMain, _StatusList doc _dbDealer, _StatusList_WH doc _dbWH",
                functionLivesInDifferentFile = "ban _WH nam trong BizCarSv.WH.cs chu khong phai PartOrder.cs — grep theo TEN HAM, dung grep theo file (#582)",
            });
        }).RequireAuthorization();


        // #298 XOÁ MỀM đơn đặt phụ tùng NCC — nguồn không xoá vật lý, chỉ hạ `IsActive`.
        app.MapDelete("/api/supplierpartorders/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var code = no.Trim();
            var h = await db.SupplierPartOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderNo == code);
            if (h is null) return Results.NotFound(new { orderNo = code });
            h.FlagActive = "0";
            await db.SaveChangesAsync();
            return Results.Ok(new { h.OrderNo, deleted = true, note = "Xoá mềm (IsActive=0) — bản ghi vẫn còn trong DB." });
        }).RequireAuthorization();


        // #298 Đọc DÒNG của một đơn, kèm hai cột TÍNH của nguồn (BeforeTax/AfterTax/PendingDeliveryQty).
        app.MapGet("/api/supplierpartorders/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var code = no.Trim();
            var h = await db.SupplierPartOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderNo == code);
            if (h is null) return Results.NotFound(new { orderNo = code });
            var ls = await db.SupplierPartOrderLines.Where(l => l.OrgId == t.OrgId && l.SupplierPartOrderId == h.Id).AsNoTracking().ToListAsync();
            var items = ls.Select(l => new
            {
                l.PartCode, l.PartName, l.PartID, l.Quantity, l.DeliveryQuantity,
                l.Cost, l.VAT, l.Discount, l.Factor, l.Model, l.HTCConfirm, l.LastDateDelivery,
                l.MIP, l.OO, l.BO, l.OH, l.SOQ, l.ICC, l.Note,
                beforeTax = (l.Cost ?? 0m) * l.Quantity,
                afterTax = (l.Cost ?? 0m) * l.Quantity * (100m + (l.VAT ?? 0m)) / 100m,
                pendingDeliveryQty = Math.Max(0m, l.Quantity - l.DeliveryQuantity),
            }).ToList();
            return Results.Ok(new { h.OrderNo, h.OrderNoUser, h.CreateDate, h.DealerCode, h.SupplierID, h.Status, h.FlagActive,
                h.SendDate, h.ReceivePartDate, h.UserCreate, h.UserApproved, h.ApprovedDate,
                h.TypeOrder, h.HTCConfirm, h.PartialShipment, h.TypeTransport, h.VIN, h.ConfirmNo, h.CusCharges,   // #1396 §12
                h.CreatedAt, h.LogLUDateTime, h.LogLUBy,   // #1431 §12
                count = items.Count, items });
        }).RequireAuthorization();


        // ⚠️ #298 KHÁC BIỆT CÓ CHỦ ĐÍCH so với nguồn, khai báo rõ để không ai tưởng port sót:
        //  (1) Nguồn `Ser_Part_OrderGet` dùng **INNER JOIN Sys_user ON si.LogLUBy = suser.UserCode AND dealercode**
        //      ⇒ đơn nào có `LogLUBy` rỗng, hoặc người sửa cuối đã bị xoá/đổi đại lý, **BIẾN MẤT khỏi danh sách**.
        //      Cùng lý do với `INNER JOIN Ser_MST_Supplier`. Tác giả **không giải thích** chủ đích ⇒ theo lệ đã
        //      chốt ở #272/#275, KHÔNG bắt chước mất-dữ-liệu-câm; ở đây vẫn trả đơn.
        //      (Chú ý: bản `_StatusList` đã **comment mất** đúng join Sys_user đó ⇒ hai hàm LIVE cùng màn cho ra
        //       số dòng khác nhau — thêm một bằng chứng join này là tai nạn, không phải luật.)
        //  (2) Bộ lọc ngày: `Ser_Part_OrderGet` lọc theo **CreateDate**, còn `_StatusList` lọc theo **SendDate**
        //      với CÙNG tham số `@FromDate/@ToDate`. Endpoint này chưa mở lọc ngày; khi mở phải chọn CỘT rõ ràng.
        // ===== 🔴🔴 #605 CẶP `Ser_Part_OrderCreate` (`:756`) / `Ser_Part_OrderUpdate` (`:1155`) — GUARD LỆCH BA CHỖ =====
        // Đối chiếu cặp create/update (luật #404). ⚠️ Bản Update là **VỎ BỌC**: thân nó chỉ ghi log rồi gọi
        //   `UpdatePartOrder(...)` — mọi guard và SQL nằm **trong hàm con** (cùng khuôn #580 `Blt_BulletinUpdate`).
        //   Dừng ở hàm ngoài sẽ kết luận *"nhánh sửa không có guard nào"* — **sai**.
        //
        // 📐 **BẢNG GUARD** (đọc trọn cả hai nhánh):
        //     TẠO   : `CheckExistOrderNo(_dbDealer, …)` · `CheckExistOrderNoUser(_dbDealer, …)`            → **2**
        //     SỬA   : `CheckExistOrderNoUser_Update` · `CheckExistConfirmNo` · `CheckExistOrderNo_Update`  → **3**
        //
        // 🔴🔴 **GUARD THỨ BA CỦA NHÁNH SỬA LÀ GUARD CHẾT**: `CheckExistOrderNo_Update` (`:108`) chính là một trong
        //   **15 chỗ** dùng `if (dt == null **&&** dt.Rows.Count == 0)` đã đếm ở #600 ⇒ thân `if` **không đường nào
        //   tới được** ⇒ nhánh sửa thực chất chỉ còn **2 guard sống**, đúng bằng nhánh tạo.
        //   ⇒ Nhìn số lượng lời gọi thì tưởng "sửa chặt hơn tạo"; đọc vào thân guard thì **bằng nhau**.
        // 🔴🔴 **`CheckExistConfirmNo` CHỈ CÓ Ở NHÁNH SỬA**: tạo đơn với `ConfirmNo` **đã tồn tại** thì **lọt**,
        //   nhưng sửa sang đúng số đó thì **bị chặn** (`Ser_OrderPart_ConfirmNo_Exist`).
        //   ⇒ Trạng thái dữ liệu **không thể tạo ra bằng cửa sửa lại tạo được bằng cửa tạo** — nghịch lý kinh điển
        //     khi guard chỉ đặt ở một cửa (cùng họ #587: guard chỉ ở đường gửi lô).
        //   📌 MiniHTC **cố ý lệch**: chặn trùng `ConfirmNo` ở **cả hai** cửa, và nêu cờ.
        // ⚪ Âm tính: cả hai nhánh đều tra guard bằng `_dbDealer` (nhất quán), và đều mở giao dịch **cả ba** DB
        //   (`_dbMain`/`_dbWH`/`_dbDealer`) rồi `CommitSafety` đủ ba — **không** dính lỗi "quên một DB" của #571/#598.
        app.MapPost("/api/supplierpartorders", async (SupplierPartOrderDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SupplierID)) return Results.BadRequest(new { error = "Chưa chọn nhà cung cấp." });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.PartCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Đơn phải có ít nhất 1 dòng phụ tùng." });

            var no = string.IsNullOrWhiteSpace(dto.OrderNo) ? "PO" + DateTime.Now.ToString("yyMMddHHmmss") : dto.OrderNo!.Trim();

            // #605 GUARD nguồn CÓ ở nhánh tạo: CheckExistOrderNo + CheckExistOrderNoUser (chặn trùng số).
            if (await db.SupplierPartOrders.AnyAsync(x => x.OrgId == t.OrgId && x.OrderNo == no))
                return Results.BadRequest(new { error = $"So don {no} da ton tai (CheckExistOrderNo)." });
            if (!string.IsNullOrWhiteSpace(dto.OrderNoUser)
                && await db.SupplierPartOrders.AnyAsync(x => x.OrgId == t.OrgId && x.OrderNoUser == dto.OrderNoUser))
                return Results.BadRequest(new { error = "So don nguoi dung da ton tai (CheckExistOrderNoUser)." });
            // #605 GUARD nguồn CHỈ CÓ Ở NHÁNH SỬA — port thêm vào nhánh TẠO (cố ý lệch).
            var confirmNoDuplicated = !string.IsNullOrWhiteSpace(dto.ConfirmNo)
                && await db.SupplierPartOrders.AnyAsync(x => x.OrgId == t.OrgId && x.ConfirmNo == dto.ConfirmNo);
            if (confirmNoDuplicated)
                return Results.BadRequest(new
                {
                    error = "Ser_OrderPart_ConfirmNo_Exist: so xac nhan da ton tai.",
                    sourceChecksThisOnlyOnUpdate = "nguon: CheckExistConfirmNo CHI co o nhanh SUA => tao don trung ConfirmNo thi LOT, sua sang dung so do lai bi chan",
                });
            var h = new SupplierPartOrder
            {
                OrgId = t.OrgId, OrderNo = no, OrderNoUser = dto.OrderNoUser,
                CreateDate = dto.CreateDate ?? DateTime.Now,
                DealerCode = dto.DealerCode?.Trim().ToUpperInvariant(),
                // Nguồn nhận Status từ tham số; mặc định "1" (Mới tạo) đúng bảng mã LIVE.
                Status = string.IsNullOrWhiteSpace(dto.Status) ? "1" : dto.Status!.Trim(),
                ReceivePartDate = dto.ReceivePartDate, SendDate = dto.SendDate,
                SupplierID = dto.SupplierID, UserCreate = dto.UserCreate, UserApproved = dto.UserApproved,
                ApprovedDate = dto.ApprovedDate, TypeOrder = dto.TypeOrder, HTCConfirm = dto.HTCConfirm,
                PartialShipment = dto.PartialShipment, TypeTransport = dto.TypeTransport,
                VIN = dto.VIN?.Trim().ToUpperInvariant(), ConfirmNo = dto.ConfirmNo, CusCharges = dto.CusCharges,
                // #1114 §12: nguồn Ser_Part_OrderCreate ghi LogLUDateTime/LogLUBy (= strPartnerUserCode) trên header.
                LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
            };
            db.SupplierPartOrders.Add(h); await db.SaveChangesAsync();
            // #605: cờ mô tả lệch guard giữa hai nhánh của nguồn (xem chú thích đầu endpoint).
            var guardNote = new
            {
                sourceCreateGuards = new[] { "CheckExistOrderNo", "CheckExistOrderNoUser" },
                sourceUpdateGuards = new[] { "CheckExistOrderNoUser_Update", "CheckExistConfirmNo", "CheckExistOrderNo_Update (CHET — mau == null && , #600)" },
                updateLooksStricterButIsNot = "dem loi goi thi 3 so 2; doc than guard thi BANG NHAU vi guard thu ba khong bao gio chay",
                confirmNoGuardOnlyOnUpdateInSource = true,
                portAppliesConfirmNoGuardOnBothDoors = true,
                updateIsWrapperCallingUpdatePartOrder = "Ser_Part_OrderUpdate chi ghi log roi goi UpdatePartOrder — guard nam trong ham con (khuon #580)",
                allThreeDbsOpenedAndCommitted = "ca hai nhanh mo giao dich _dbMain/_dbWH/_dbDealer va CommitSafety du ba — KHONG dinh loi quen mot DB cua #571/#598",
            };

            foreach (var l in lines)
                db.SupplierPartOrderLines.Add(new SupplierPartOrderLine
                {
                    OrgId = t.OrgId, SupplierPartOrderId = h.Id,
                    PartCode = l.PartCode.Trim().ToUpperInvariant(), PartName = l.PartName,
                    Quantity = l.Quantity, DeliveryQuantity = l.DeliveryQuantity,
                    Price = l.Price, Amount = l.Amount, Note = l.Note,
                    // #605: guardNote được trả ở cuối endpoint (xem biến guardNote).
                    // #298 §12: khối cột THẬT của `Ser_Part_OrderDetail` (nguồn chỉ ghi khi tham số KHÁC RỖNG
                    //   — ở đây `null` vào cột `null` nên tương đương).
                    PartID = l.PartID, Factor = l.Factor, Cost = l.Cost, VAT = l.VAT, Discount = l.Discount,
                    Model = l.Model, HTCConfirm = l.HTCConfirm, LastDateDelivery = l.LastDateDelivery,
                    MIP = l.MIP, OO = l.OO, BO = l.BO, OH = l.OH, SOQ = l.SOQ, ICC = l.ICC,
                    // #1114 SỬA BUG THẬT: Ser_Part_OrderDetailCreate (PartOrder.cs:637) ghi LogLUBy = strPartnerUserCode
                    // (actor server), KHÁC UserCreate (cột nghiệp vụ trên header, client-nhập).
                    LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.OrderNo, h.Status, lines = lines.Count, guardNote, confirmNoDuplicated });
        }).RequireAuthorization();


        // ===== 🔴 #269 HCC NO-SHOW — khách QUÁ HẠN chưa quay lại xưởng =====
        // Nguồn: `TERP.BizCarSv/HCCIntergration/BizCarSv.HCC.cs:381 HCC_NoShow_CreateOS` + hàm con `…OSX`,
        //   chạy bởi job `Refs/Jobs/DMS.Service.Job.OSHCC` (`DMSServices_OSHCC.HCCNoShowCreateOS`).
        // ⚠️ **CẢ CỤM NÀY CHỈ CÓ TRÊN MÁY 150** — grep `HCC_NoShow_CreateOS` trên laptop ra **0 dòng**, và cả
        //   project job `DMS.Service.Job.OSHCC` (30 file) cũng chỉ có ở 150. Không đối chiếu 2 máy thì không
        //   bao giờ thấy tính năng này. (Đo toàn cây ở #269: laptop ⊂ 150, 0 file riêng của laptop.)
        //
        // ===== 🔴 HAI CỬA SỔ THỜI GIAN KHÔNG GIAO NHAU =====
        //   `months = 6`  ⇒ NoShowType "6Month"  · lần vào xưởng gần nhất trong **[nay−12 tháng, nay−6 tháng]**
        //   `months = 12` ⇒ NoShowType "12Month" · lần vào xưởng gần nhất trong **[nay−24 tháng, nay−12 tháng]**
        //   Job gọi đúng hai lần: `HCCNoShowCreateOS(6)` rồi `(12)`. Hai cửa sổ **rời nhau** nên một xe chỉ rơi
        //   vào một nhóm — không nhân đôi.
        // ⚠️ Cận dưới **HỞ** (`>`), cận trên **ĐÓNG** (`<=`) — giữ đúng, đừng "làm cho đối xứng".
        // ⚠️ Nguồn **KHÔNG có nhánh else**: truyền số khác 6/12 thì cả ba biến (`NoShowType`, from, to) ở lại
        //   `null` ⇒ câu SQL lọc bằng NULL, trả rỗng, **không báo lỗi**. Port CHẶN THẲNG thay vì im lặng —
        //   đây là sai lệch CỐ Ý, ghi rõ để không bị coi là port sai.
        //
        // ⚠️ Lọc `IsActive` là của **KHÁCH HÀNG** (`cus.IsActive`), KHÔNG phải của xe — dễ đọc nhầm alias.
        // ⚠️ `OrgHCCID is not null` xuất hiện ở **hai** câu (chọn đại lý, rồi ghép dữ liệu) — cổng chặn kép.
        //
        // 📌 NỢ (không bịa): (1) lời gọi HTTP sang HCC (`HCCService.Login` rồi đẩy `RQ_HCC_NoShow`) chưa port —
        //   endpoint này mới dựng đúng DANH SÁCH ứng viên, là phần nghiệp vụ; (2) job gốc lặp qua mọi mạng lưới
        //   trong `CmCt_Mst_Network` và **bỏ qua `NetworkID == "HTC"`** (tổng công ty tự nó không có khách) —
        //   MiniHTC một tenant nên tham số `dealer` thay cho vòng lặp đó.
        app.MapGet("/api/hcc/noshow", async (AppDbContext db, ITenantContext t, string? dealer, int? months) =>
        {
            var m = months ?? 6;
            if (m != 6 && m != 12)
                return Results.BadRequest(new { error = "months chỉ nhận 6 hoặc 12 (nguồn chỉ định nghĩa hai mốc)." });

            var now = DateTime.Now;
            var noShowType = m == 6 ? "6Month" : "12Month";
            // ⚠️ KHONG dat ten bien la `from`/`to`: `from` la tu khoa ngu canh cua LINQ query syntax,
            //    `car.CurrentServiceDate > from` bi phan tich thanh menh de query (CS1525).
            var fromDate = now.AddMonths(m == 6 ? -12 : -24).Date;                          // 00:00:00
            var toDate = now.AddMonths(m == 6 ? -6 : -12).Date.AddDays(1).AddSeconds(-1);    // 23:59:59

            // Đại lý phải đã đăng ký HCC (OrgHCCID is not null).
            var dealers = db.Dealers.Where(d => d.OrgId == t.OrgId && d.OrgHCCID != null);
            if (!string.IsNullOrWhiteSpace(dealer)) dealers = dealers.Where(d => d.DealerCode == dealer!.Trim().ToUpperInvariant());
            var dealerList = await dealers.AsNoTracking().ToListAsync();
            if (dealerList.Count == 0)
                return Results.Ok(new { noShowType, from = fromDate, to = toDate, count = 0, items = Array.Empty<object>(), note = "Không đại lý nào có OrgHCCID." });
            var codes = dealerList.Select(d => d.DealerCode).ToList();

            var rows = await (from car in db.ServiceCars
                              join cus in db.ServiceCustomers on car.CusID equals cus.CusCode
                              where car.OrgId == t.OrgId && cus.OrgId == t.OrgId
                                    && car.CurrentServiceDate > fromDate && car.CurrentServiceDate <= toDate
                                    && cus.DealerCode != null && codes.Contains(cus.DealerCode)
                                    && cus.FlagActive == "1"
                              select new { car, cus }).ToListAsync();

            // ===== 🔴 #454 TRẢ NỢ #269: hai cột **SAI HÌNH DẠNG** mà §12 không bắt được =====
            // (a) `ModelName` trước đây để cứng `null`. Nguồn có `left join Ser_MST_Model smm on car.ModelID =`
            //     `smm.ModelID` rồi trả `smm.ModelName` ⇒ đây là **cột thiếu hẳn**, không phải cột rỗng.
            //     ⚠️ Lệch khoá **cố ý**: nguồn nối bằng `ModelID`, MiniHTC không có cột đó nên nối bằng `ModelCode`.
            //     Vẫn là LEFT (xe chưa gán model vẫn phải ra) — nối INNER sẽ **nuốt dòng** ở tầng ĐỌC.
            // (b) `Km` trả số thập phân, trong khi nguồn `CONVERT(nvarchar(50), t.Km)` và model JSON
            //     `UtilHCC.HCC_NoShow.Km` là **string**. Toàn bộ 19 cột của bản tin HCC đều là chuỗi —
            //     gửi số sẽ lệch kiểu ở phía nhận. Đưa về chuỗi cho đúng hợp đồng.
            var modelNames = await db.ServiceModels.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.ModelCode, x.ModelName }).ToListAsync();
            var modelByCode = modelNames.Where(x => x.ModelCode != null)
                .GroupBy(x => x.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);
            var byCode = dealerList.ToDictionary(d => d.DealerCode);
            var items = rows.Select(r => new
            {
                NoShowType = noShowType,
                OrgID = r.cus.DealerCode != null && byCode.ContainsKey(r.cus.DealerCode) ? byCode[r.cus.DealerCode].OrgHCCID : null,
                NetworkID = r.cus.DealerCode != null && byCode.ContainsKey(r.cus.DealerCode) ? byCode[r.cus.DealerCode].NetworkHCCID : null,
                DealerCode = r.cus.DealerCode,
                CustomerCode = r.cus.CusCode, CustomerName = r.cus.CusName,
                CustomerAddress = r.cus.Address, CustomerEmail = r.cus.Email, CustomerPhone = r.cus.Mobile,
                ContactName = r.cus.ContName, ContactAddress = r.cus.ContAddress,
                ContactEmail = r.cus.ContEmail, ContactPhone = r.cus.ContMobile,
                PlateNo = r.car.PlateNo, ModelCode = r.car.ModelCode,
                ModelName = r.car.ModelCode != null && modelByCode.ContainsKey(r.car.ModelCode)
                    ? modelByCode[r.car.ModelCode] : null,
                VIN = r.car.FrameNo,
                DeliveryDTimeUTC = r.car.CurrentServiceDate.HasValue ? r.car.CurrentServiceDate.Value.ToString("yyyy-MM-dd HH:mm:ss") : null,
                Km = r.car.CurrentKm.ToString(System.Globalization.CultureInfo.InvariantCulture),
            }).ToList();

            return Results.Ok(new
            {
                noShowType,
                from = fromDate.ToString("yyyy-MM-dd HH:mm:ss"),
                to = toDate.ToString("yyyy-MM-dd HH:mm:ss"),
                count = items.Count, items,

                // ===== 🔴 #454 BA PHÁT HIỆN VỀ NGUỒN (đọc trên máy 150, laptop không có) =====
                // 🔴 (1) **HÀM BAO TRẢ VỀ RỖNG MÃI MÃI**: `HCC_NoShow_CreateOS` khai `DataSet dsGetData = null;`,
                //     gọi `HCC_NoShow_CreateOSX(...)` — hàm này `private **void**`, **không** nhận `ref dsGetData` —
                //     rồi `MoveDataTable(ref mdsFinal, ref dsGetData)` với `dsGetData` vẫn là `null`.
                //     ⇒ WebMethod luôn trả **rỗng**; việc đẩy sang HCC chỉ là *tác dụng phụ*. Người gọi không có
                //     cách nào biết đã đẩy bao nhiêu bản ghi. Port **không bắt chước**: trả `count` + `items` thật,
                //     và gắn cờ dưới đây để chỗ lệch là **cố ý, có tên**.
                // 🔴 (2) **KIỂM TRA KẾT QUẢ HCC BỊ COMMENT**: cả khối `if (!StringEqual(objCMyMsgResult._strErrCode,`
                //     `TConst.Flag.No)) throw …` nằm trong `//` ⇒ HCC báo lỗi thì hệ vẫn **commit và coi là thành công**.
                //     (Theo LƯU Ý "port dòng ACTIVE, không port dòng COMMENT": bản chạy = KHÔNG kiểm.)
                // ⚪ (3) KIỂM TRA ÂM TÍNH — **không phải lỗi**: `strOrgID`/`strNetworkID` gán trong vòng lặp chi tiết
                //     rồi dùng **sau** vòng lặp (chỉ còn giá trị dòng CUỐI). Vô hại vì vòng ngoài đã cố định một đại lý
                //     nên mọi dòng cùng `OrgHCCID`. Ghi lại để lượt sau khỏi điều tra lại chỗ này.
                //     Nhưng hệ quả thật: 0 dòng ⇒ `strOrgID` ở lại `null` ⇒ **bỏ qua toàn bộ lời gọi HCC im lặng**.
                // ⚪ (4) `left join Mst_Dealer` ở câu thứ hai đi kèm `where md.OrgHCCID is not null` ⇒ **LEFT chết**,
                //     thực chất là INNER. Port dùng danh sách đại lý đã lọc sẵn nên tương đương.
                sourceReturnsEmptyAlways = true,
                sourceSkipsHccErrorCheck = true,
                modelNameJoinedByCodeNotId = true,
            });
        }).RequireAuthorization();


        // ===== Chia sẻ phụ tùng giữa đại lý (SharePart — port 1:1 FrmSharePart/ShareDealer, TCMotor) =====
        // ===== 🔴 #420 ĐỌC PHIẾU CHIA SẺ (`SpSharePartGet`) — **một tham số đại lý, HAI mệnh đề lọc** =====
        // TRACE: `FrmSharePartPublic` → `MstPartService.SpSharePartGet` (`MstPartService.cs:1299`)
        //   → WS `SpSharePartGet` (`WSCarSv.asmx.cs:20335`) → biz `SpSharePartGet` (`BizCarSv.PartOrder.cs:5554`).
        // (Bản ghi/tạo đã port ở #267; đây là bổ sung phía ĐỌC.)
        //
        // 🔴 **`strDealerCodeConditionList` được dùng LÀM HAI mệnh đề khác nghĩa nhau**:
        //     `BuildClause("and", "**ssp**.DealerCode", strDealerCodeConditionList, …)`  ← đại lý ĐĂNG phiếu
        //     `BuildClause("and", "**smp**.DealerCode", strDealerCodeConditionList, …)`  ← đại lý sở hữu bản ghi
        //                                                                                 DANH MỤC phụ tùng
        //   Cả hai cùng vào `WHERE` của truy vấn đầu ⇒ lọc "đại lý X" đòi **CẢ phiếu LẪN dòng danh mục phụ tùng**
        //   phải thuộc X. Nếu danh mục phụ tùng do đơn vị khác quản lý thì truy vấn trả **RỖNG** — và rỗng ở đây
        //   trông y hệt "đại lý này không chia sẻ gì". Một tham số, hai ý nghĩa, không ai khai báo.
        //
        // 🔴 **`0.0 SOPrice`** — cột giá bán trong phần chi tiết là **số 0 VIẾT CỨNG trong SQL**, không phải dữ liệu.
        //   Lưới hiển thị một cột "giá" mà **luôn bằng 0** ở mọi dòng, mọi đại lý, mọi thời điểm.
        // 🔴 `LEFT JOIN vwSer_inv_stockbalancebypart sb ON p.partid = sb.partid` — **THIẾU điều kiện đại lý**,
        //   trong khi MỌI phép nối khác trong cùng câu đều có. Nếu khung nhìn này không tự giới hạn theo đại lý
        //   thì `InStockQuantity` đang lấy tồn kho **không phân biệt đại lý**. Không đọc được định nghĩa khung
        //   nhìn từ cây nguồn ⇒ ghi là **BẤT ĐỐI XỨNG CẦN XÁC MINH**, không kết luận.
        //
        // ⚠️ Chi tiết lọc `WHERE sspd.QuantityShare > 0` ⇒ dòng chia sẻ **số lượng 0 không hiện**. Nhưng #267 đã
        //   xác định gửi 0 nghĩa là *"thôi chia sẻ"* ⇒ ghi 0 rồi thì **không đọc lại được**, chỉ biết qua việc nó biến mất.
        // ⚠️ Nối `Ser_Mst_Part` theo **cả `PartID` LẪN `DealerCode`** (`sspd.DealerCode = p.DealerCode`) ⇒ cùng cái
        //   bẫy chéo đại lý như trên. ⚠️ `INNER JOIN Mst_Dealer` hai lần ⇒ đại lý vắng danh mục là **mất phiếu** (lệ #410).
        // ⚠️ Tầng service dựng `like %x%` cho **mã** và **tên** phụ tùng (lệ #401); còn `SharePartID`/`PartID`
        //   truyền **trần** ⇒ `BuildClause` **bỏ im lặng** nếu người gọi không tự thêm toán tử (lệ #410).
        // ⚠️ Service có `if (strDealerCodeConditionList == "=") strDealerCodeConditionList = "";` — chuẩn hoá
        //   trường hợp mã đại lý rỗng; và ngay dưới là `strDealerCodeConditionList = strDealerCodeConditionList;`
        //   — **tự gán chính nó, một dòng CHẾT** nằm trong thân `if` không làm gì cả.
        // ⚠️ Tên tham số nguồn viết SAI CHÍNH TẢ `strPartIDCondit**o**nList` (thiếu `i`) và sai nhất quán qua **cả ba**
        //   tầng ⇒ grep theo tên đúng chính tả sẽ TRƯỢT. Giữ nguyên văn khi tra cứu.
        // 📌 Nguồn đọc trên **DB Main** (chú thích *"lấy trên main. vì là nghiệp vụ chia sẻ"*), không phải DB đại lý.
        // ===== 🔴🔴🔴 #754 `SP_SharePartUpdate` (`BizCarSv.PartOrder.cs:5389-5553` md5 `17a22ab9`) =====
        // #420 đã port `SpSharePartGet` ⇒ vòng này đọc hàm SỬA và bổ sung `PUT`, KHÔNG tính màn mới.
        // Hàm không tự chạy SQL (`_dbMain`/`_dbWH`/`_dbDealer` ghi = 0/0/0) — nó điều phối **sáu** helper:
        //   `CheckExistSharePart` · `CheckSP_SharePartDetailEmpty` · `SPSharePartDetailDelete` ·
        //   `CheckPartIDEmpty` · `CheckQuantityEmpty` · `SP_SharePartDetailCreate`.
        //
        // 🔴🔴🔴 **XOÁ SẠCH CHI TIẾT CŨ RỒI MỚI KIỂM TỪNG DÒNG MỚI**
        //   Thứ tự thật trong hàm:
        //     1. `CheckSP_SharePartDetailEmpty(dtSharePartDetail)`      ← chỉ kiểm bảng gửi lên **có rỗng không**
        //     2. `**SPSharePartDetailDelete(strSharePartID)**`           ← **XOÁ TOÀN BỘ chi tiết đang có**
        //     3. `foreach (DataRow row in dtSharePartDetail.Rows)` → `CheckPartIDEmpty` / `CheckQuantityEmpty` ← **mới kiểm**
        //     4. `SP_SharePartDetailCreate(...)`
        //   ⇒ Dòng thứ N hỏng (thiếu `PartID` hoặc `QuantityShare`) thì lúc ném lỗi, **chi tiết cũ đã bị xoá sạch**
        //     và N-1 dòng mới đã được chèn. Kiểm-sau-khi-phá là thứ tự sai về nguyên tắc.
        //   ⚪ **NHƯNG TRANSACTION CỨU ĐƯỢC — và điều đó phải nói rõ, không được thổi phồng**: hàm khai
        //     `bNeedTransaction_Main = true` / `bNeedTransaction_WH = true`, có `BeginTransaction` cho cả hai và
        //     `RollbackSafety` ở **cả `catch` lẫn `finally`** ⇒ trong vận hành hiện tại, mọi thứ được huỷ sạch.
        //   🕓 **Vỡ khi nào**: đúng lúc ai đó đặt `bNeedTransaction_Main = false` — chính xác cái đã xảy ra ở
        //     `JDPowerTerm_Update` (#742), nơi guard hậu-ghi mất transaction và dữ liệu sai nằm lại vĩnh viễn.
        //     Cùng một khuôn "phá trước, kiểm sau", một hàm còn transaction thì lành, một hàm mất transaction thì hỏng.
        //     ⇒ Đây là **rủi ro có điều kiện**, không phải bug đang xảy ra. Ghi đúng mức đó.
        //
        // 🔴🔴 **HAI KIỂU CHỮ CHO CÙNG MỘT CỘT, TRONG CÙNG MỘT VÒNG LẶP**:
        //     guard  : `row["**PartID**"]`      · `row["**QuantityShare**"]`
        //     insert : `row["**PARTID**"]`      · `row["**QUANTITYSHARE**"]` · `row["**REMARK**"]`
        //   `DataTable` mặc định `CaseSensitive = false` nên hôm nay cả hai đều đọc trúng. Nhưng DataSet này đến từ
        //   client qua `MyDSDecode`; **nếu** bảng được dựng với `CaseSensitive = true` thì **một trong hai nhóm ném
        //   `ArgumentException`** — và không nhóm nào là "đúng" hơn nhóm nào. Cách kiểm chứng: log
        //   `dtSharePartDetail.CaseSensitive` khi nhận. Dù chạy được, nó vẫn là bằng chứng **hai khối được chép từ
        //   hai nguồn khác nhau** (họ #744/#745: dấu vân tay chép khối).
        // 🔴 `SP_SharePartDetailCreate(**Convert.ToInt32(strSharePartID)**, …)` — không kiểm rỗng trước khi ép kiểu;
        //   `Convert.ToInt32("")` ném `FormatException`, `Convert.ToInt32(null)` trả 0 ⇒ chuỗi rỗng và null cho ra
        //   **hai hành vi khác nhau**, cả hai đều không phải cái người dùng muốn.
        // ⚪ Guard đếm theo luật #747: **3** helper `Check*` + 0 `Raise` trực tiếp. `CheckExistSharePart` chạy **trước**
        //   mọi thao tác ⇒ sửa phiếu không tồn tại bị chặn đúng chỗ (khác `SerGroupRepairDelete` ở #747).
        // 📌 Mini gộp master+chi tiết vào **một** bảng `SharePart` (mỗi dòng = một phụ tùng của phiếu), nên `PUT` dưới đây
        //   tái hiện đúng ngữ nghĩa "thay toàn bộ danh sách" — nhưng **kiểm TRƯỚC, xoá SAU** (khác biệt CÓ CHỦ Ý).
        app.MapPut("/api/shareparts/{shareNo}", async (string shareNo, List<SharePartLineDto> lines, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var no = shareNo.Trim().ToUpperInvariant();
            var existing = await db.ShareParts.Where(x => x.OrgId == t.OrgId && x.ShareNo == no).ToListAsync();
            // Nguồn `CheckExistSharePart` chạy đầu tiên — giữ nguyên vị trí đó.
            if (existing.Count == 0) return Results.NotFound(new { shareNo = no });
            // Nguồn `CheckSP_SharePartDetailEmpty`: bảng chi tiết gửi lên không được rỗng.
            if (lines is null || lines.Count == 0) return Results.BadRequest(new { error = "Danh sách phụ tùng chia sẻ không được rỗng." });
            // 📌 KHÁC NGUỒN CÓ CHỦ Ý: nguồn xoá hết rồi mới kiểm từng dòng; ở đây kiểm trọn TRƯỚC khi xoá.
            for (var i = 0; i < lines.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i].PartCode))   // DTO SharePartLineDto da co san (#420)
                    return Results.BadRequest(new { error = "Chưa nhập mã phụ tùng.", line = i + 1 });
                if (lines[i].QuantityShare <= 0)
                    return Results.BadRequest(new { error = "Số lượng chia sẻ phải > 0.", line = i + 1 });
            }
            var head = existing[0];
            db.ShareParts.RemoveRange(existing);
            foreach (var l in lines)
                db.ShareParts.Add(new SharePart
                {
                    OrgId = t.OrgId, ShareNo = no, DealerCode = head.DealerCode,
                    PartCode = l.PartCode!.Trim().ToUpperInvariant(), QuantityShare = l.QuantityShare,
                    Remark = l.Remark, Status = head.Status, FlagLatest = "1",
                    // #1121 SỬA BUG: nguồn `SP_SharePartDetailCreate` (gọi từ `UpdateSharePart`) ghi CẢ
                    // `CreatedBy` LẪN `LogLUBy` = `strPartnerUserCode` (actor server) — port cũ hard-code
                    // `LogLUBy = "api"` và bỏ sót `CreatedBy` hoàn toàn.
                    CreatedBy = (partnerUserCode ?? "system").Trim(),
                    LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
                });
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                shareNo = no, replaced = existing.Count, inserted = lines.Count,
                sourceDeletesBeforeValidating = "nguon goi SPSharePartDetailDelete TRUOC roi moi CheckPartIDEmpty/CheckQuantityEmpty trong vong lap => phai co transaction moi khong mat du lieu",
                sourceSafeOnlyBecauseTransaction = "bNeedTransaction_Main/_WH = true + RollbackSafety o ca catch lan finally; neu ai do dat false (nhu JDPowerTerm_Update #742) thi mat sach chi tiet cu",
                sourceMixesColumnNameCasing = "guard doc row[PartID]/row[QuantityShare] con insert doc row[PARTID]/row[QUANTITYSHARE]/row[REMARK] — chay duoc vi DataTable.CaseSensitive mac dinh false",
                sourceConvertToInt32WithoutGuard = "Convert.ToInt32(strSharePartID) khong kiem rong: chuoi rong nem FormatException, null tra 0",
            });
        }).RequireAuthorization();

        app.MapGet("/api/shareparts", async (AppDbContext db, ITenantContext t, string? dealer, string? part,
            string? status, string? shareNo, string? partCode, string? partName, string? createdBy,
            DateTime? createdDate, bool? includeZeroShare, string? dealerScope) =>
        {
            var query = db.ShareParts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) query = query.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(part)) query = query.Where(x => x.PartCode.Contains(part!.ToUpper()) || (x.PartName != null && x.PartName.Contains(part!)));
            if (!string.IsNullOrWhiteSpace(status)) query = query.Where(x => x.Status == status);
            // #420 các bộ lọc của SpSharePartGet mà bản #267 chưa có:
            if (!string.IsNullOrWhiteSpace(shareNo)) query = query.Where(x => x.ShareNo == shareNo);
            // mã và tên phụ tùng: nguồn dựng `like %x%` ở TẦNG SERVICE ⇒ chứa, không phải bằng.
            if (!string.IsNullOrWhiteSpace(partCode)) query = query.Where(x => x.PartCode.Contains(partCode!));
            if (!string.IsNullOrWhiteSpace(partName)) query = query.Where(x => x.PartName != null && x.PartName.Contains(partName!));
            if (!string.IsNullOrWhiteSpace(createdBy)) query = query.Where(x => x.CreatedBy == createdBy);
            // #1548 §12: nguồn `SpSharePartGet` lọc `ssp.CreatedDate` (KHÔNG phải CreatedAt quy ước Mini).
            if (createdDate.HasValue) query = query.Where(x => x.CreatedDate != null && x.CreatedDate.Value.Date == createdDate.Value.Date);
            // 🔴 Nguồn lọc QuantityShare > 0 ở phần chi tiết — mặc định giữ đúng vậy.
            var keepZero = includeZeroShare ?? false;
            if (!keepZero) query = query.Where(x => x.QuantityShare > 0);

            var items = await query.OrderByDescending(x => x.Id).Take(500)
                // #267 §12: cột bổ sung có mặt ở CẢ GET lẫn POST
                .Select(x => new { x.ShareNo, x.DealerCode, x.PartCode, x.PartName, x.Unit, x.InStock, x.MinQuantity,
                    x.QuantityShare, x.QuantityShareRequested, x.FlagLatest, x.Remark, x.Note, x.Status,
                    x.CreatedBy, x.LogLUDateTime, x.LogLUBy, createdAt = x.CreatedAt.ToString("yyyy-MM-dd"),   // #1355 §12
                    createdDate = x.CreatedDate != null ? x.CreatedDate.Value.ToString("yyyy-MM-dd") : null,   // #1548 §12
                    // #420 Cột SOPrice của nguồn là số 0 VIẾT CỨNG trong SQL — trả đúng vậy, kèm ghi chú.
                    soPrice = 0.0m }).ToListAsync();

            var zeroShareHidden = keepZero ? 0
                : await db.ShareParts.CountAsync(x => x.OrgId == t.OrgId && x.QuantityShare <= 0
                    && (string.IsNullOrWhiteSpace(dealer) || x.DealerCode == dealer));

            return Results.Ok(new
            {
                count = items.Count,
                dealerFilterAppliedTwiceNote = "Nguồn dùng CÙNG tham số đại lý cho HAI mệnh đề khác nghĩa: "
                    + "ssp.DealerCode (đại lý ĐĂNG phiếu) và smp.DealerCode (đại lý sở hữu bản ghi DANH MỤC phụ "
                    + "tùng). Lọc 'đại lý X' đòi CẢ HAI thuộc X ⇒ nếu danh mục do đơn vị khác quản lý thì trả "
                    + "RỖNG, trông y hệt 'đại lý này không chia sẻ gì'. MiniHTC chỉ lọc theo đại lý ĐĂNG.",
                soPriceNote = "Cột SOPrice là 0.0 viết cứng trong SQL nguồn — lưới hiển thị một cột giá LUÔN "
                    + "bằng 0 ở mọi dòng. Không phải dữ liệu.",
                stockBalanceJoinNote = "LEFT JOIN vwSer_inv_stockbalancebypart CHỈ nối theo partid, THIẾU điều "
                    + "kiện đại lý trong khi mọi join khác cùng câu đều có ⇒ InStockQuantity có thể không phân "
                    + "biệt đại lý. BẤT ĐỐI XỨNG CẦN XÁC MINH (không đọc được định nghĩa khung nhìn từ cây nguồn).",
                zeroShareHidden,
                zeroShareNote = "Nguồn lọc sspd.QuantityShare > 0 ⇒ dòng số lượng 0 KHÔNG hiện. Mà theo #267, "
                    + "gửi 0 nghĩa là 'thôi chia sẻ' ⇒ ghi 0 rồi thì không đọc lại được, chỉ biết qua việc nó "
                    + "biến mất. Truyền includeZeroShare=true để xem cả các dòng đó.",
                misspelledParamNote = "Tham số nguồn viết sai chính tả strPartIDConditonList (thiếu i) và sai "
                    + "NHẤT QUÁN qua cả ba tầng ⇒ grep theo tên đúng chính tả sẽ TRƯỢT.",
                dbNote = "Nguồn đọc trên DB Main (chú thích: lấy trên main, vì là nghiệp vụ chia sẻ).",
                items,
            });
        }).RequireAuthorization();


        // 🔴 #267 ĐĂNG CHIA SẺ PHỤ TÙNG — port 1:1 `SP_SharePartCreate` + `FrmSharePart.btnShare_Click`.
        //
        // ===== LUẬT TRẦN CHIA SẺ (thứ port cũ THIẾU HẲN) =====
        //   `SoLuongDcChiaSe     = InStock − MinQuantity`      (tồn hiện có TRỪ tồn tối thiểu)
        //   `SoLuongChiaSeThucTe = CASE`
        //       `WHEN yêu-cầu >= trần AND trần    >= 0 THEN trần`
        //       `WHEN yêu-cầu <  trần AND yêu-cầu >= 0 THEN yêu-cầu`
        //       `ELSE 0`
        //   ⇒ đại lý **không được chia sẻ phần tồn tối thiểu**; tồn đã dưới mức tối thiểu (trần âm) ⇒ chia sẻ = 0.
        //   Nguồn KHÔNG tin số client gửi: sau khi `InsertHuge` nó còn `UPDATE … SET QuantityShare =`
        //   `SoLuongChiaSeThucTe` đè lên. Port làm đúng vậy: **kẹp ở server**, giữ số gốc ở `QuantityShareRequested`.
        //
        // ⚠️ Form CÒN chặn trước ở client (`FrmSharePart.cs:243`): `if (checksl <= slt - slttt || checksl == 0)`
        //    ngược lại báo **"Số lượng chia sẻ vượt quá quy định!"** — giữ NGUYÊN VĂN câu này. Lưu ý `== 0` được
        //    cho qua: gửi 0 nghĩa là **thôi chia sẻ** phụ tùng đó, KHÔNG phải lỗi.
        //    ⇒ bỏ hai guard cũ `QuantityShare <= 0` và `QuantityShare > InStock`: cả hai đều SAI so với nguồn
        //      (nguồn cho 0, và trần là `InStock − MinQuantity` chứ không phải `InStock`).
        //
        // ===== LUẬT "BẢN MỚI THAY BẢN CŨ" =====
        //   Nguồn xoá mọi bản ghi cũ CÙNG ĐẠI LÝ khác `SharePartID` vừa tạo (`delete t from SP_SharePart t inner`
        //   `join #tbl_..._Filter f` …), và ghi `FlagLatest = Flag.Active` cho bản mới ⇒ **mỗi đại lý chỉ có MỘT
        //   đợt chia sẻ đang hiệu lực**. Vì vậy POST nhận CẢ DANH SÁCH (`Lines`) trong một lần — gửi từng phụ tùng
        //   một sẽ xoá mất phụ tùng gửi trước, đúng như nguồn.
        //
        // ☠️ BẪY CODE CHẾT ĐÃ TRÁNH: region "Save on DB old" dựng chuỗi `strSql_SaveOnDB_01` chứa
        //   `DELETE FROM SP_SharePart_Detail;` / `DELETE FROM SP_SharePart;` **KHÔNG CÓ WHERE** (xoá sạch bảng).
        //   Chuỗi đó **dựng xong rồi vứt — không hàm Exec* nào nhận nó**. Bản CHẠY là `strSql_SaveOnDB`, đã
        //   thêm `where SharePartID <> @… and DealerCode = @…`. Port theo block chết = viết API xoá sạch bảng.
        //   (Hai block còn khác nhau ở CASE: bản chạy thêm `AND trần >= 0` / `and yêu-cầu >= 0`.)
        //
        // 📌 NỢ: nguồn `ExecNonQuery` **hai lần** — `_dbMain` rồi `_dbWH` (ghi kép Main/WH). MiniHTC một DB.
        //
        // ===== ⚪🔴 #831 (TRẢ NỢ #828) BỐN "THAM SỐ CHẾT" — HAI CÁI LÀ **CHỦ Ý BẢO MẬT**, HAI CÁI LÀ TÀN DƯ =====
        // `SP_SharePartCreate` (`PartOrder.cs:4702-5388` md5 `d57bca58`, 654 dòng). **BƯỚC 3B**: md5 trên máy 150
        // = `d57bca58` **KHỚP**. #828 đếm **bốn** tham số chữ ký không xuất hiện trong thân:
        //   `strCreatedDate` · `strCreatedBy` · `strPartID` · `strQuantityShare`.
        // Đọc thân mới thấy **hai loại khác hẳn nhau**:
        //
        // ⚪ **HAI CÁI ĐẦU LÀ THIẾT KẾ ĐÚNG — NGUỒN KHÔNG TIN CLIENT** (nguyên văn):
        //     `string strTDate = dtimeSys.ToString("yyyy-MM-dd HH:mm:ss");`  ← `dtimeSys = DateTime.Now` (giờ **máy chủ**)
        //     `strFN = "CreatedDate"; drMaster[strFN] = **strTDate**;`
        //     `strFN = "CreatedBy";   drMaster[strFN] = **strPartnerUserCode**;`  ← lấy từ **phiên WS**
        //   ⇒ `strCreatedBy`/`strCreatedDate` client gửi lên bị **cố ý bỏ qua**: người tạo và ngày tạo **do máy chủ
        //     quyết định**. Đây là chỗ nguồn **làm ĐÚNG** — cùng loại với việc Mini "kẹp số lượng ở server" đã ghi trên.
        //   📌 ⇒ **Điều chỉnh cách đọc #828**: "tham số chết" **không mặc nhiên là lỗi**; hai trong bốn ca ở hàm này là
        //     **biện pháp bảo mật**. Trước khi báo, phải hỏi: *giá trị đó được lấy từ nguồn nào thay thế?*
        //
        // 🔴 **HAI CÁI SAU MỚI LÀ TÀN DƯ**: `strPartID` và `strQuantityShare` — dữ liệu thật nằm trọn trong
        //   `DataSet dsSPDetail` (đúng như khối port ở trên đã nhận ra: *"nguồn luôn gửi cả bảng chi tiết"*).
        //   ⇒ Client gửi hai tham số đó mà **không** gửi `dsSPDetail` thì **không tạo gì** — và không có lỗi nào báo lại.
        // ⚪ Hàm **có** RBAC: `DataRow drAbilityOfUser = myCommon_GetAbilityOfUser(strPartnerUserCode);` cùng **2**
        //   `CMyException.Raise` ⇒ không thuộc nhóm "không guard".
        app.MapPost("/api/shareparts", async (SharePartDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Chưa chọn đại lý." });

            // Một dòng phẳng (tương thích ngược) HOẶC cả danh sách — nguồn luôn gửi cả bảng chi tiết.
            var lines = dto.Lines is { Count: > 0 }
                ? dto.Lines
                : new List<SharePartLineDto> { new(dto.PartCode, dto.PartName, dto.Unit, dto.InStock, dto.QuantityShare, dto.MinQuantity, dto.Remark) };
            if (lines.Any(l => string.IsNullOrWhiteSpace(l.PartCode))) return Results.BadRequest(new { error = "Chưa chọn phụ tùng." });

            // Trùng phụ tùng trong một đợt: nguồn ném SP_SharePart_Create_DuplicateKeyDetail (khoá "|PartID|").
            var dupe = lines.GroupBy(l => l.PartCode.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe is not null) return Results.BadRequest(new { error = "Phụ tùng bị lặp trong danh sách chia sẻ: " + dupe.Key });

            var dealer = dto.DealerCode.Trim().ToUpperInvariant();
            var no = "SP" + DateTime.Now.ToString("yyMMddHHmmss");
            var now = DateTime.Now;
            var rows = new List<SharePart>();

            foreach (var l in lines)
            {
                var code = l.PartCode.Trim().ToUpperInvariant();
                // Tồn / tồn tối thiểu lấy từ DANH MỤC PHỤ TÙNG khi có — nguồn tính SLC từ Ser_Inv_PartInstance
                //   và MinQuantity từ Ser_Mst_Part, KHÔNG lấy số client gửi. Không có trong danh mục thì mới dùng
                //   số client gửi (MiniHTC chưa port tầng partInstance — đã ghi nợ).
                var mp = await db.ServiceParts.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.PartCode == code);
                var inStock = mp?.Quantity ?? l.InStock;
                var minQty = mp?.MinQuantity ?? l.MinQuantity;
                var room = inStock - minQty;              // SoLuongDcChiaSe
                var req = l.QuantityShare;

                // Chặn phía client của nguồn — giữ nguyên văn câu thông báo.
                if (!(req <= room || req == 0))
                    return Results.BadRequest(new { error = "Số lượng chia sẻ vượt quá quy định!", partCode = code });

                // Kẹp phía server (CASE của nguồn) — vẫn chạy dù guard trên đã qua, đúng như nguồn làm hai lớp.
                var actual = (req >= room && room >= 0) ? room
                           : (req < room && req >= 0) ? req
                           : 0m;

                rows.Add(new SharePart
                {
                    OrgId = t.OrgId, ShareNo = no, DealerCode = dealer, PartCode = code,
                    PartName = l.PartName ?? mp?.PartName, Unit = l.Unit ?? mp?.Unit,
                    InStock = inStock, MinQuantity = minQty,
                    QuantityShareRequested = req, QuantityShare = actual,
                    Remark = l.Remark, Note = dto.Note, Status = "Open", FlagLatest = "1",
                    // #1548 §12: nguồn `SP_SharePartCreate` ghi `CreatedDate = strTDate` (thời điểm hiện tại),
                    //   KHÔNG dùng tham số `strCreatedDate` client gửi (tham số đó bị LỜ). Port 1:1: ghi `now`.
                    CreatedDate = now,
                    CreatedBy = (partnerUserCode ?? "system").Trim(), LogLUDateTime = now, LogLUBy = (partnerUserCode ?? "system").Trim(),
                });
            }

            // Bản mới THAY bản cũ: nguồn XOÁ hẳn các bản ghi cũ của chính đại lý đó (không phải chỉ hạ cờ).
            var old = await db.ShareParts.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.ShareNo != no).ToListAsync();
            if (old.Count > 0) db.ShareParts.RemoveRange(old);

            db.ShareParts.AddRange(rows);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                shareNo = no, replaced = old.Count,
                items = rows.Select(x => new { x.PartCode, requested = x.QuantityShareRequested, shared = x.QuantityShare, room = x.InStock - x.MinQuantity }),
            });
        }).RequireAuthorization();


        // Đóng tin chia sẻ (Open -> Closed).
        app.MapPost("/api/shareparts/{no}/close", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var x = await db.ShareParts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.ShareNo == no);
            if (x is null) return Results.NotFound(new { no });
            if (x.Status == "Closed") return Results.BadRequest(new { error = "Tin chia sẻ đã đóng." });
            x.Status = "Closed"; await db.SaveChangesAsync();
            return Results.Ok(new { x.ShareNo, status = x.Status });
        }).RequireAuthorization();


        // ===== Thông báo kỹ thuật (Bulletin — port 1:1 FrmBulletinHTCCreate/Modify/Search, TCMotor) =====
        app.MapGet("/api/bulletins", async (AppDbContext db, ITenantContext t, string? q, string? part, string? active) =>
        {
            var query = db.Bulletins.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.BulletinNo.Contains(q!) || (x.Remark != null && x.Remark.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(part)) query = query.Where(x => x.PartCode == part);
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.BulletinNo, x.BulletinNoHMC, x.Remark, x.PartCode, x.PartName, x.SerCode, x.SerName, x.FileNameAttachment, x.FileAttachment, x.FlagActive, x.CreateDate, x.UserCreate,   // #377 §12
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt,   // #1317 §12
                vins = db.BulletinVins.Count(v => v.OrgId == t.OrgId && v.BulletinNo == x.BulletinNo),
                dateExpired = x.DateExpired.HasValue ? x.DateExpired.Value.ToString("yyyy-MM-dd") : ""
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/bulletins", (BulletinDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) => BulletinSave(dto, db, t, partnerUserCode, true)).RequireAuthorization();

        app.MapPut("/api/bulletins/{no}", (string no, BulletinDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
            BulletinSave(dto with { BulletinNo = no }, db, t, partnerUserCode, false)).RequireAuthorization();


        // Chi tiết một bản tin: dịch vụ/phụ tùng liên quan + danh sách VIN áp dụng kèm trạng thái từng xe.
        // ===== 🔴 #377 THÔNG BÁO KỸ THUẬT ÁP CHO MỘT XE (`Blt_Bulletin_Get_byVin_ForTab`, `Bulletin.cs:4145`) =====
        // Màn Tab tra thông báo kỹ thuật theo **VIN**: lọc trên bảng nối `Btl_Bulletin_VIN` rồi lấy thông báo.
        //
        // 🔴 **MÃ TEST LỌT LÊN BẢN CHẠY THẬT** — cột `FileAttachment` được lấy bằng:
        //   `(select top 1 t.FileAttachment from Btl_Bulletin t where t.BulletinNo = 'TEST201911')`
        //   Truy vấn con này **KHÔNG tương quan với dòng nào cả**: mọi thông báo trả về đều nhận tệp đính kèm
        //   của **một bản ghi TEST**. Nếu bản ghi đó không tồn tại thì cột luôn NULL.
        //   📌 Có mặt ở **cả ba cây nguồn** (laptop `.V2`, 150 `.Release`, và cả `V20` cũ) ⇒ tồn tại nhiều năm,
        //     không phải sơ suất mới. MiniHTC **không tái hiện**: trả đúng tệp của từng thông báo và bật cờ.
        // 🔴 **CỘT LẶP TRONG DANH SÁCH SELECT**: `bb.CreateDate` xuất hiện **HAI LẦN** trong cùng câu select
        //   (kèm `bb.UserCreate` / `bb.CreatedBy` là hai cột người tạo khác nhau) ⇒ ADO trả về `CreateDate` và
        //   `CreateDate1`. Ai map theo chỉ số cột sẽ lệch.
        // ⚠️ **TRỘN BAKE + PARAM trên CÙNG một token** (lệ `[BAKE-PARAM-MIX]`): `@strIsActive` vừa được
        //   `BuildClauseConditionSingle` đăng ký làm **tham số**, vừa bị `StringUtils.Replace` **thay thẳng bằng
        //   giá trị thô, KHÔNG bọc nháy**. Replace chạy trước nên tham số thành vô dụng, và giá trị được ghép
        //   trực tiếp vào SQL. Port dùng tham số thật.
        // ⚠️ `Status` của dòng VIN: `isnull(bv.Status, 'P')` ⇒ trống hiểu là **P** (chờ xử lý).
        // ⚠️ Bộ lọc VIN/đại lý/trạng thái đều là **DANH SÁCH ngăn cách `|`** (`BuildClauseConditionList`).
        // ===== 🔴 #379 HẠN THANH TOÁN CỌC = NGÀY LÀM VIỆC **T+N**, KHÔNG PHẢI CỘNG NGÀY THƯỜNG =====
        // Nguồn: `BizHTC.Order.cs:1773` + `BizHTC.MasterData.cs:2276` gọi
        //   `myUtils_GetParamsRaw(TConst.HTCParamCode.Calendar_DepositDuty_DayT)` lấy N, rồi dùng
        //   `mySql_GetClauseSelect_Mst_Calendar_GetForDayT()` (`BizHTC.Common.cs:959`) để tra lịch:
        //     1. lọc `Mst_Calendar` `CalendarType = 'WorkingDay'` **và** `StatusValue = 0`, `Date >= hôm nay`,
        //        đánh số tuần tự bằng `identity(bigint, 0, 1)` ⇒ **chỉ ngày LÀM VIỆC mới có số thứ tự**;
        //     2. tự nối `t.MyIdxSeq + @nDayT = t1.MyIdxSeq` ⇒ ngày làm việc **thứ N kể từ** ngày đang xét;
        //     3. `update osod set DepositDutyEndDate = mcDayT.DateDayT ... on osod.ApprovedDate = mcDayT.Date`.
        //   ⇒ Cộng N **ngày lịch** là SAI: N ở đây đếm **ngày làm việc**, nhảy qua mọi ngày nghỉ.
        //
        // 🔴 `StatusValue = 0` **nghĩa là NGÀY LÀM VIỆC** (chú thích nguồn `-- Only WorkingDay`) — trực giác
        //   dễ hiểu ngược thành 'trạng thái rỗng/chưa set'. Khác 0 = ngày nghỉ.
        // 🔴 **BẢNG LỊCH LỌC TỪ HÔM NAY**, không phải từ `ApprovedDate`: `and mcal.Date >= @strMCALDate_From`
        //   với `@strMCALDate_From = DateTime.Now`. ⇒ Đơn có `ApprovedDate` **trong QUÁ KHỨ** không khớp dòng
        //   nào, `left join` trả NULL và câu `update` **ghi NULL đè lên hạn cọc đang có** — lưu lại một đơn cũ
        //   là **xoá trắng hạn thanh toán cọc** của nó mà không báo gì.
        // 🔴 `myUtils_GetParamsRaw` (`Common.cs:648`) đọc `Mst_Param` bằng `top 1` không `order by` rồi trả
        //   `Rows[0][0]` **không kiểm `Rows.Count`** ⇒ thiếu bản ghi tham số thì **NÉM LỖI CHỈ SỐ**, không phải
        //   trả rỗng; lỗi hiện ra rất xa nơi thực sự sai (thiếu cấu hình).
        // ⚠️ Câu `update` đặt `with (nolock)` **trên chính bảng bị GHI** (`Ord_SalesOrderDetail`).
        // ===== 🔴 #380 TỒN KHO PHỤ TÙNG LÀ SỐ **TÍNH**, KHÔNG PHẢI SỐ **LƯU** =====
        // 🆕 Tìm ra bằng sweep #313 `_audit/sweep_stored_vs_derived.js` chạy trên **CẢ HAI** cây nguồn
        //   (TCMotor CarSv + 2010.HTC BizHTC) — sweep tự cảnh báo phải quét mọi cây, vì cột của hệ không
        //   được truyền vào sẽ trông như 'dẫn xuất' một cách giả tạo.
        //
        // Kiểm chứng tay: trong toàn bộ file SỐNG của nguồn, `InventoryQuantity` **KHÔNG có một chỗ ghi nào**
        // (0 hit cho `[\"InventoryQuantity\"]` / `alColumnEffective`); nó luôn là **alias tính lúc đọc**.
        //
        // 🔴 **HAI CÔNG THỨC KHÁC NHAU cho cùng một tên cột**:
        //   · `Appointment.cs:1323` · `Appointment.cs:2299` · `Service.RO.cs:362`
        //       `(isnull(sb.TotalInStock,0) + isnull(sb.TotalInShipment,0))` = **tồn kho + hàng đang về**
        //   · `PartOrder.cs:4415`
        //       `(isnull(sb.TotalInStock,0))` = **CHỈ tồn kho**
        //   ⇒ Màn đặt hàng nhìn thấy con số **nhỏ hơn** màn hẹn/lệnh sửa chữa trên cùng một mã phụ tùng.
        //     Đây là chủ đích (đặt hàng không được tính hàng chưa về), nên **không hợp nhất hai công thức**.
        // ⚠️ MiniHTC chưa mô hình hoá 'hàng đang về' ⇒ trả `inShipment = null` và bật cờ, thay vì bịa số 0.
        // ===== 🔴🔴🔴 #887 — `Ser_Mst_Part_Get01` (tìm phụ tùng nâng cao, LIVE cả hai cây) — **1431/`2800 (51,1%)**
        // `BizCarSv.Service.cs:18621` (394 dòng), LIVE. **3B khớp cả hai cây**. Hàng đợi **29** (#874 đo lại).
        //
        // 🔴🔴🔴 **HỆ SỐ GIÁ THEO LOẠI KHÁCH — CHẾT VÌ HAI LÝ DO ĐỘC LẬP, KHÁC HẲN #734 (LÀM ĐÚNG)**:
        //     `LEFT JOIN Ser_Mst_CusPartFactor mcpf **ON mcpf.CusTypeID = NULL** AND mcpf.PartID = k7.PartID …`
        //   ⓵ `= NULL` là **literal SQL**, luôn UNKNOWN (không phải `IS NULL`) ⇒ JOIN **không bao giờ khớp**.
        //   ⓶ Biến `strCusTypeID` được nhận, chuẩn hoá (`if empty then "null"`), đưa vào `Replace(…, "@CusTypeID",
        //   strCusTypeID)` — nhưng token `@CusTypeID` **không hề xuất hiện** ở bất kỳ đâu trong chuỗi SQL ⇒ tham số
        //   **chết hai lớp độc lập**: JOIN dùng hằng `NULL` cứng, và biến chuẩn-hoá không có chỗ cắm.
        //   ⇒ Cột `Factor` (`isnull(mcpf.Factor, mct.CusFactor)`) **LUÔN NULL** ⇒ toàn bộ "giá theo loại khách" chết
        //   lặng, dù tham số `strCusTypeID` vẫn được ghi vào log lỗi như thể đang dùng. **Mẫu ĐÚNG đã có ở #734**
        //   (`COALESCE(cpf.Factor, ct.CusFactor, 1)` — ba tầng dự phòng, JOIN đúng cột) ⇒ cùng khái niệm, hai hàm khác
        //   nhau, một đúng một chết — không tổng quát hoá cho `Get02` (cần đọc lại riêng).
        // 🔴🔴🔴 **INJECTION THẬT — DUY NHẤT TRONG HÀM NÀY BỎ QUA THAM SỐ HOÁ**: 12 điều kiện lọc khác đều qua
        //   `SqlUtils.BuildClause*`, riêng `strPartGroupIDList` được **nối chuỗi trực tiếp**:
        //     `"AND ((pg.FamilyID LIKE '" + strPartGroupIDList + ".%') or (t.PartGroupID = '" + strPartGroupIDList + "'))"`
        //   ⇒ tham số WS đi thẳng vào SQL, không qua `alParamsCoupleSql` — khác kiểu bake #367/#886 (field baked qua
        //   `Replace` với TOKEN cố định) — ở đây GIÁ TRỊ NGƯỜI DÙNG được nối trực tiếp vào literal SQL.
        // ⚪ **Mẫu OR ĐÚNG NGOẶC — đối chiếu #886/#378**: `AND ( ((1=1) zzzzVieNamePattern) OR ((1=1) zzzzEngNamePattern) )`
        //   — ở đây vế trước dấu `AND` **không** phải hằng đúng đơn thuần mà là cả cụm `(1=1) OR (1=1)` lồng nhau có
        //   NGOẶC ĐẦY ĐỦ quanh khối OR ⇒ khác #886 (nơi thiếu ngoặc vô hại vì vế trước là tautology) — ở ĐÂY ngoặc
        //   **cần thiết thật** (kết quả OR hai điều kiện tên khác nhau) và tác giả **viết đúng**. Cùng file class, khác
        //   hàm, một chỗ cần ngoặc thì viết đúng; PartGroupID lại không tham số hoá — không nhất quán, không phải quy ước.
        // 🔴 **Lọc hai lần cùng một khối 8 điều kiện**: `#tbl_tem1` (k2) đã lọc đủ 8 điều kiện trước khi đánh `MyRowIdx`
        //   và cắt trang (k4); khối K8 sau đó LẶP LẠI nguyên khối 8 điều kiện ấy trên `#tbl_k7` (vốn đã được lọc từ
        //   `#tblTemp_Filter`, con của `#tbl_tem1`) ⇒ **tính lại vô ích** — không sai kết quả (vì cùng PartID, cùng
        //   điều kiện) nhưng lãng phí, và là **bản sao-dán khối SQL trong CHÍNH hàm** (họ #376, lần này nội bộ 1 hàm).
        // 📌 Mini: `GET /api/serviceparts/search-full` — tham số hoá **PartGroupID**, hệ số giá theo loại khách dùng
        // đúng `IS NULL`/khớp `CusTypeID` thật (mẫu #734), lọc một lượt, phân trang skip/take.
        // ===== 🔴🔴🔴 #889 — `Ser_Mst_Part_Get02` (sibling của `Get01`/#887, LIVE cả hai cây) — **1433/`2800 (51,2%)**
        // `BizCarSv.Service.cs:19015` (434 dòng). Hàng đợi **29**. Khác `Get01` (#887): lọc theo `PartTypeIDList`
        // thay vì `PartGroupIDList`, và thêm cột `TSTUnit` (join `TST_Mst_Exchange_Unit`).
        //
        // 🔴🔴🔴 **`strVieNamePattern` INJECTION THẬT — CÙNG THAM SỐ, Get01 THAM SỐ HOÁ ĐÚNG, Get02 NỐI CHUỖI**:
        //     Get01: `SqlUtils.BuildClauseConditionSingle("and", "t.VieName", "like", "@strVieNamePattern", …)`
        //     Get02: `zzzzClauseWhereVieNamePattern = "AND (t.VieName like N'%" + strVieNamePattern + "%')"`
        //   ⇒ **cùng một tham số, cùng một khái niệm lọc, hai hàm anh em** — một tham số hoá đúng, một nối chuỗi
        //   trực tiếp. Không phải quy ước của tầng (khác #887 nơi tôi từng nghi PartGroupID là ca lẻ) — nay có ĐỦ HAI
        //   ví dụ đối lập trong CÙNG cặp hàm để khẳng định: đây là **lỗi của riêng người viết `Get02`**.
        // 🔴🔴🔴 **THAM SỐ `strEngNamePattern` ĐƯỢC TÍNH TOÁN VÀ ÁP DỤNG NHƯNG CHẾT VÌ TẦNG TRƯỚC ĐÃ LỌC BỎ**:
        //   khối `k2` (`#tbl_tem1`, quyết định TẬP ỨNG VIÊN + đánh `MyRowIdx` để cắt trang) ở `Get02` **chỉ** có
        //   `zzzzClauseWhereVieNamePattern` — **không hề nhắc tới** `zzzzClauseWhereEngNamePattern`. Khối `K8` (chi
        //   tiết, chạy SAU khi trang đã được cắt từ tập ứng viên của k2) mới áp lại đúng khối `OR` cả hai tên như
        //   `Get01`. ⇒ Phụ tùng khớp **CHỈ** `EngNamePattern` (không khớp `VieNamePattern`) **không bao giờ** vào
        //   được `#tbl_tem1` ⇒ không có `MyRowIdx` ⇒ không lọt qua `#tblTemp_Filter` ⇒ **`K8` không bao giờ có cơ
        //   hội chạy tới nó** dù chính `K8` có SQL đúng để khớp nó. **Dạng chết mới**: tham số được tính, được ráp
        //   đúng cú pháp, được dùng ở tầng sau — nhưng **tầng lọc SỚM HƠN đã loại bỏ ứng viên trước khi tầng đó chạy**.
        // ⚪ **Xác nhận chéo #887**: `LEFT JOIN Ser_Mst_CusPartFactor mcpf ON mcpf.CusTypeID = NULL` — **giống hệt**
        //   `Get01`, cùng hai lý do chết (literal `NULL` + token `@CusTypeID` không có chỗ cắm) ⇒ đây là **bản sao-dán
        //   nguyên khối K8 giữa hai hàm** (họ #376), không phải trùng hợp — bug factor chết ở CẢ HAI, không cần đọc
        //   lại riêng như tôi từng dự tính ở #887.
        // 🔴 **`strPartTypeIDList` cũng bake y hệt `PartGroupIDList` của `Get01`**: `"AND (t.PartTypeID = '" +
        //   strPartTypeIDList + "')"`, thêm injection thứ hai của hàm này.
        // ⚪ **Khác biệt chức năng thật (không phải bug)**: `Get02` thêm cột `TSTUnit` (join `TST_Mst_Exchange_Unit`) mà
        //   `Get01` không có — hai API phục vụ hai màn khác nhau, giữ khác biệt khi port, không gộp làm một.
        // 📌 Mini: `GET /api/serviceparts/search-by-type` — lọc PartTypeID **tham số hoá**, VieName/EngName áp CÙNG
        // một tầng lọc (vá bug tầng-sớm-loại-bỏ), hệ số giá dùng CusTypeCode thật (mẫu #734/#887), có `tstUnit`.
        app.MapGet("/api/serviceparts/search-by-type", async (AppDbContext db, ITenantContext t,
            string? partTypeId, string? vieNamePattern, string? engNamePattern, string? cusTypeId,
            string? dealerCode, string? isActive, int? start, int? count) =>
        {
            var query = db.ServiceParts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(partTypeId)) query = query.Where(x => x.PartTypeID.ToString() == partTypeId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) query = query.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(isActive)) query = query.Where(x => x.FlagActive == isActive);
            // Vi FIX ho so: VieName/EngName ap CUNG MOT tang loc (nguon Get02 chi loc VieName o tang ung vien,
            // khien EngName-only bi loai truoc khi tang sau kip khop) — tham so hoa ca hai, khong noi chuoi.
            if (!string.IsNullOrWhiteSpace(vieNamePattern) || !string.IsNullOrWhiteSpace(engNamePattern))
            {
                query = query.Where(x =>
                    (!string.IsNullOrWhiteSpace(vieNamePattern) && x.PartName != null && x.PartName.Contains(vieNamePattern!))
                    || (!string.IsNullOrWhiteSpace(engNamePattern) && x.EngName != null && x.EngName.Contains(engNamePattern!)));
            }

            var total = await query.CountAsync();
            var skip = start ?? 0;
            var take = count is > 0 and <= 1000 ? count!.Value : 100;
            var page = await query.OrderBy(x => x.PartCode).Skip(skip).Take(take).AsNoTracking().ToListAsync();

            Dictionary<string, decimal> factorByPart = new();
            if (!string.IsNullOrWhiteSpace(cusTypeId))
            {
                var partIds = page.Select(x => x.PartID).Where(x => x != null).Select(x => x!).ToList();
                var cpf = await db.CusPartFactors.Where(x => x.OrgId == t.OrgId && x.CusTypeID == cusTypeId && partIds.Contains(x.PartID)).AsNoTracking().ToListAsync();
                var ct = await db.CustomerTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusTypeCode == cusTypeId);
                foreach (var p in page)
                {
                    var byPart = cpf.FirstOrDefault(x => x.PartID == p.PartID)?.Factor;
                    factorByPart[p.PartCode] = byPart ?? ct?.CusFactor ?? 1m;
                }
            }
            var codes = page.Select(x => x.PartCode).ToList();
            var units = await db.TstExchangeUnits.Where(x => x.OrgId == t.OrgId && codes.Contains(x.TSTPartCode)).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                totalCount = total, start = skip, count = page.Count,
                items = page.Select(p => new { p.PartCode, p.PartName, p.EngName, p.Unit, p.Price, p.Cost,
                    p.Quantity, p.MinQuantity, p.PartTypeID, p.FlagActive, p.FlagInTST, p.DealerCode,
                    tstUnit = units.FirstOrDefault(u => u.TSTPartCode == p.PartCode)?.TSTUnit,
                    factor = factorByPart.TryGetValue(p.PartCode, out var f) ? f : (decimal?)null }),
                onlyExistsOnBoth889 = "#889: Ser_Mst_Part_Get02 — BizCarSv.Service.cs:19015, sibling cua Get01/#887. Hang doi 29",
                vieNamePatternInjectionOnlyInGet02 = "CUNG THAM SO, Get01 THAM SO HOA DUNG (BuildClauseConditionSingle), Get02 NOI CHUOI TRUC TIEP (AND (t.VieName like N%+strVieNamePattern+%)) => loi CUA RIENG NGUOI VIET Get02, khong phai quy uoc tang, vi co ca hai vi du doi lap trong CUNG cap ham",
                engNamePatternDeadBecauseEarlyStageDropsIt = "DANG CHET MOI: strEngNamePattern duoc tinh dung cu phap va dung o tang K8 (chi tiet), NHUNG tang k2 (quyet dinh TAP UNG VIEN + danh MyRowIdx de cat trang) CHI loc VieName, KHONG nhac EngName => phu tung khop CHI EngNamePattern khong bao gio vao duoc tap ung vien => K8 KHONG BAO GIO co co hoi chay toi no du SQL cua no dung",
                cusTypeFactorDeadConfirmedInBothSiblings = "XAC NHAN CHEO #887: LEFT JOIN Ser_Mst_CusPartFactor ON mcpf.CusTypeID = NULL giong het Get01, cung hai ly do chet — BAN SAO-DAN NGUYEN KHOI K8 giua hai ham (ho #376), khong phai trung hop doc lap",
                partTypeIdInjectionSameShapeAsGet01PartGroupId = "strPartTypeIDList cung bake y het PartGroupIDList cua Get01: AND (t.PartTypeID = + strPartTypeIDList + ) — injection thu hai cua ham nay",
            });
        }).RequireAuthorization();

        app.MapGet("/api/serviceparts/search-full", async (AppDbContext db, ITenantContext t,
            string? partCodePattern, string? partCodeList, string? engNamePattern, string? vieNamePattern,
            string? cusTypeId, string? dealerCode, string? partGroupId, string? isActive, string? flagInTST,
            int? start, int? count) =>
        {
            var codeList = (partCodeList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var query = db.ServiceParts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(partCodePattern)) query = query.Where(x => x.PartCode.Contains(partCodePattern!));
            if (codeList.Count > 0) query = query.Where(x => codeList.Contains(x.PartCode));
            if (!string.IsNullOrWhiteSpace(dealerCode)) query = query.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(isActive)) query = query.Where(x => x.FlagActive == isActive);
            if (!string.IsNullOrWhiteSpace(flagInTST)) query = query.Where(x => x.FlagInTST == flagInTST);
            // Tham so hoa PartGroupID (vs literal-concat cua nguon): so bang MA hoac nhom CHA truc tiep (Mini khong co FamilyID phan cap).
            if (!string.IsNullOrWhiteSpace(partGroupId))
            {
                var childCodes = await db.PartGroups.Where(x => x.OrgId == t.OrgId && x.ParentID == db.PartGroups.Where(g => g.OrgId == t.OrgId && g.GroupCode == partGroupId).Select(g => (long?)g.Id).FirstOrDefault()).Select(x => x.GroupCode).ToListAsync();
                query = query.Where(x => x.PartGroupCode == partGroupId || childCodes.Contains(x.PartGroupCode!));
            }
            // Ten OR dung: khop TEN VIET **hoac** TEN ANH, giu dung nghia nguon (nguon co ngoac, khong bug precedence).
            if (!string.IsNullOrWhiteSpace(vieNamePattern) || !string.IsNullOrWhiteSpace(engNamePattern))
            {
                query = query.Where(x =>
                    (!string.IsNullOrWhiteSpace(vieNamePattern) && x.PartName != null && x.PartName.Contains(vieNamePattern!))
                    || (!string.IsNullOrWhiteSpace(engNamePattern) && x.EngName != null && x.EngName.Contains(engNamePattern!)));
            }

            var total = await query.CountAsync();
            var skip = start ?? 0;
            var take = count is > 0 and <= 1000 ? count!.Value : 100;
            var page = await query.OrderBy(x => x.PartCode).Skip(skip).Take(take).AsNoTracking().ToListAsync();

            // Vi FIX ho so: he so gia theo loai khach dung CusTypeID that (nguon = mcpf.CusTypeID = NULL, luon chet).
            Dictionary<string, decimal> factorByPart = new();
            if (!string.IsNullOrWhiteSpace(cusTypeId))
            {
                var partIds = page.Select(x => x.PartID).Where(x => x != null).Select(x => x!).ToList();
                var cpf = await db.CusPartFactors.Where(x => x.OrgId == t.OrgId && x.CusTypeID == cusTypeId && partIds.Contains(x.PartID)).AsNoTracking().ToListAsync();
                var ct = await db.CustomerTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusTypeCode == cusTypeId);
                foreach (var p in page)
                {
                    var byPart = cpf.FirstOrDefault(x => x.PartID == p.PartID)?.Factor;
                    factorByPart[p.PartCode] = byPart ?? ct?.CusFactor ?? 1m;
                }
            }

            return Results.Ok(new
            {
                totalCount = total, start = skip, count = page.Count,
                items = page.Select(p => new { p.PartCode, p.PartName, p.EngName, p.Unit, p.Price, p.Cost, p.Location,
                    p.Quantity, p.MinQuantity, p.PartGroupCode, p.FlagActive, p.FlagInTST, p.DealerCode,
                    factor = factorByPart.TryGetValue(p.PartCode, out var f) ? f : (decimal?)null }),
                onlyExistsOnBoth887 = "#887: Ser_Mst_Part_Get01 — BizCarSv.Service.cs:18621, LIVE ca hai cay. Hang doi 29 (#874 do lai)",
                cusTypeFactorDeadTwoIndependentReasons = "HE SO GIA THEO LOAI KHACH CHET VI HAI LY DO DOC LAP: (1) LEFT JOIN Ser_Mst_CusPartFactor mcpf ON mcpf.CusTypeID = NULL la LITERAL, luon UNKNOWN, khong phai IS NULL => JOIN khong bao gio khop; (2) strCusTypeID duoc chuan hoa roi dua vao Replace voi token @CusTypeID nhung token do KHONG XUAT HIEN o bat ky dau trong SQL => tham so CHET HAI LOP DOC LAP. Mau DUNG da co o #734 (COALESCE(cpf.Factor, ct.CusFactor, 1), JOIN dung cot) — cung khai niem, hai ham khac nhau, mot dung mot chet",
            partGroupIdInjection = "INJECTION THAT — DUY NHAT trong ham nay bo qua tham so hoa: strPartGroupIDList noi chuoi TRUC TIEP vao literal SQL (AND ((pg.FamilyID LIKE + strPartGroupIDList + .%) or (t.PartGroupID = + strPartGroupIDList))), trong khi 12 dieu kien loc khac deu qua SqlUtils.BuildClause*",
                correctOrParenthesesContrastWith886 = "MAU OR DUNG NGOAC — doi chieu #886/#378: AND ( ((1=1) VieNamePattern) OR ((1=1) EngNamePattern) ) co NGOAC DAY DU quanh khoi OR, khac #886 (thieu ngoac vo hai vi ve truoc la tautology) — o day ngoac CAN THIET THAT va tac gia viet DUNG. Cung file class, khac ham, khong nhat quan (PartGroupID lai khong tham so hoa)",
                duplicateFilterBlockAppliedTwice = "LOC HAI LAN CUNG MOT KHOI 8 DIEU KIEN: #tbl_tem1 (k2) da loc du 8 dieu kien truoc khi cat trang (k4); khoi K8 sau do LAP LAI y het khoi 8 dieu kien ay tren #tbl_k7 (da duoc loc tu con cua #tbl_tem1) => tinh lai vo ich, khong sai ket qua nhung lang phi — ban sao-dan khoi SQL TRONG CHINH MOT HAM (ho #376)",
            });
        }).RequireAuthorization();

        // ===== 🔴🔴🔴 #1540 — `Ser_Mst_Part_Get_New20210618` (LIVE, WS `HTCWSCarSv/WSCarSv.asmx.cs:3508` goi THANG `_New20210618`) =====
        // Nguon `BizCarSv.Service.cs:2682-3050` (md5 than ham KHOP giua V20 va V20.2023.Release).
        // GREP TRUOC: Mini co `GET /api/serviceparts/search-full` (port `Ser_Mst_Part_Get01` #887) va
        //   `/api/serviceparts/search-by-type` (port `Ser_Mst_Part_Get02` #889) nhung **KHONG** co route nao port
        //   `Ser_Mst_Part_Get_New20210618` (grep ten ham = 0 hit) ⇒ GAP that. 🔴 BAI HOC #560: WS `Ser_Mst_Part_Get`
        //   (WS:3508) KHONG goi biz `Ser_Mst_Part_Get` tran ma goi `_New20210618` ⇒ ten WS ≠ ten ham biz dang chay.
        // 🔴🔴🔴 HE SO GIA THEO LOAI KHACH CHET (ho #887/#889, ban sao-dan khoi K8): `LEFT JOIN Ser_Mst_CusPartFactor mcpf
        //   ON mcpf.CusTypeID = NULL` la LITERAL (luon UNKNOWN, khong phai IS NULL) ⇒ JOIN khong bao gio khop; va
        //   `strCusTypeID` duoc chuan hoa (`if empty then "null"`) roi dua vao `Replace(..., "@CusTypeID", strCusTypeID)`
        //   nhung token `@CusTypeID` KHONG XUAT HIEN o bat ky dau trong SQL ⇒ tham so CHET HAI LOP DOC LAP ⇒ cot `Factor`
        //   (`isnull(mcpf.Factor, mct.CusFactor)`) LUON NULL. Port 1:1: giu Factor = null (khong bia he so).
        // 🔴🔴🔴 INJECTION THAT: `strPartGroupIDList` noi chuoi TRUC TIEP vao literal SQL
        //   (`"AND ((pg.FamilyID LIKE '" + strPartGroupIDList + ".%') or (t.PartGroupID = '" + strPartGroupIDList + "'))"`)
        //   — 12 dieu kien loc khac deu qua `SqlUtils.BuildClause*`. Port tham so hoa (khong bia lo hong).
        // 🔴 `DateEffect <= '@strDateNow'` va `IsActive = '1'` bake TRONG nhay don (ho #768); `@strDateNow` = hom nay.
        // 🔴 `select DISTINCT t.*` (k4) va `select distinct t.*` (K9) — DISTINCT tren TOAN BO cot.
        // 🔴 `JOIN Ser_Mst_PartGroup pg` (k2) va `JOIN Ser_Mst_PartGroup pg`/`JOIN Ser_Mst_PartType pt` (K8) la INNER
        //   ⇒ phu tung KHONG co nhom/loai bi LOAI KHOI tap ung vien (k2) va khoi ket qua (K8).
        // 🔴 `inner JOIN ser_mst_part t` (K8) — INNER ⇒ phu tung khong co trong danh muc bi loai.
        // 🔴 `LEFT JOIN #tbl_vwSer_inv_stockbalancebypart sb ON k7.partid = sb.partid zzzzClauseWhereSBDealerCode` —
        //   dieu kien dai ly nam trong ON (khong phai WHERE) ⇒ LEFT join SONG (khac ho #414).
        // 🔴 `select @Top` khong co o day; `@MyRowIdx_Start`/`@MyRowIdx_End` = start+1 .. start+count (phan trang 1-based).
        // ⚪ `LEFT JOIN [CommonCenter].TST_Mst_Part tmp ON t.PartCode = tmp.TSTPartCode` — LEFT join SONG (khong co
        //   dieu kien TST trong WHERE) ⇒ TSTPartCode/TSTPrice/TSTPriceBefore co the NULL.
        // ⚠️ `Ser_inv_stockbalance` → Mini `SerInvStockBalance`; `Ser_Inv_Partprice` → Mini `PartPrice`;
        //   `Ser_Mst_CusPartFactor` → Mini `CusPartFactor`; `Ser_Mst_CustomerType` → Mini `CustomerType`;
        //   `Ser_Mst_PartGroup` → Mini `PartGroup`; `Ser_Mst_PartType` → Mini `SerPartType`; `TST_Mst_Part` → Mini `TstPart`.
        //   Entity `ServicePart`/`SerInvStockBalance`/`PartPrice`/`CusPartFactor`/`CustomerType`/`PartGroup`/`SerPartType`/`TstPart`
        //   da du cot ⇒ KHONG can §12.
        app.MapGet("/api/serviceparts/search-full-20210618", async (AppDbContext db, ITenantContext t,
            string? partIdList, string? dealerCodeList, string? partCodePattern, string? partCodeList,
            string? engNamePattern, string? vieNamePattern, string? cusTypeId, string? freqUsedList,
            string? isActiveList, string? partGroupIdList, int? start, int? count) =>
        {
            var partIds = (partIdList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var dealerCodes = (dealerCodeList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var codeList = (partCodeList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var freqUsed = (freqUsedList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            // Nguon: strIsActiveList.ToUpper().Replace("TRUE","1").Replace("FALSE","0") roi BuildClauseConditionList.
            var isActive = (isActiveList ?? "").ToUpperInvariant().Replace("TRUE", "1").Replace("FALSE", "0")
                .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

            // k2: tap ung vien = Ser_MST_Part INNER JOIN Ser_Mst_PartGroup (phu tung khong co nhom bi loai).
            var query = db.ServiceParts.Where(x => x.OrgId == t.OrgId);
            if (partIds.Count > 0) query = query.Where(x => x.PartID != null && partIds.Contains(x.PartID));
            if (dealerCodes.Count > 0) query = query.Where(x => x.DealerCode != null && dealerCodes.Contains(x.DealerCode));
            if (!string.IsNullOrWhiteSpace(partCodePattern)) query = query.Where(x => x.PartCode.Contains(partCodePattern!));
            if (codeList.Count > 0) query = query.Where(x => codeList.Contains(x.PartCode));
            if (isActive.Count > 0) query = query.Where(x => isActive.Contains(x.FlagActive));
            if (freqUsed.Count > 0) query = query.Where(x => x.FreqUsed != null && freqUsed.Contains(x.FreqUsed));
            // Nguon: AND ((pg.FamilyID LIKE '<x>.%') or (t.PartGroupID = '<x>')) — noi chuoi truc tiep (injection).
            // Port tham so hoa: khop MA nhom hoac nhom CHA truc tiep (Mini khong co FamilyID phan cap).
            if (!string.IsNullOrWhiteSpace(partGroupIdList))
            {
                var childCodes = await db.PartGroups.Where(x => x.OrgId == t.OrgId && x.ParentID == db.PartGroups.Where(g => g.OrgId == t.OrgId && g.GroupCode == partGroupIdList).Select(g => (long?)g.Id).FirstOrDefault())
                    .Select(x => x.GroupCode).ToListAsync();
                query = query.Where(x => x.PartGroupCode == partGroupIdList || childCodes.Contains(x.PartGroupCode!));
            }
            // k2 INNER JOIN Ser_Mst_PartGroup ⇒ chi giu phu tung co nhom ton tai.
            var groupCodes = await db.PartGroups.Where(x => x.OrgId == t.OrgId).Select(x => x.GroupCode).ToListAsync();
            query = query.Where(x => x.PartGroupCode != null && groupCodes.Contains(x.PartGroupCode));
            // Ten OR dung ngoac: khop TEN VIET **hoac** TEN ANH (nguon co ngoac day du).
            if (!string.IsNullOrWhiteSpace(vieNamePattern) || !string.IsNullOrWhiteSpace(engNamePattern))
            {
                query = query.Where(x =>
                    (!string.IsNullOrWhiteSpace(vieNamePattern) && x.PartName != null && x.PartName.Contains(vieNamePattern!))
                    || (!string.IsNullOrWhiteSpace(engNamePattern) && x.EngName != null && x.EngName.Contains(engNamePattern!)));
            }

            var total = await query.CountAsync();
            var skip = start ?? 0;
            var take = count is > 0 and <= 1000 ? count!.Value : 100;
            var page = await query.OrderBy(x => x.PartCode).Skip(skip).Take(take).AsNoTracking().ToListAsync();

            // k5/k6: gia hieu luc = Ser_Inv_Partprice moi nhat co DateEffect <= hom nay va IsActive='1'.
            var pagePartIds = page.Select(x => x.PartID).Where(x => x != null).Select(x => x!).ToList();
            var today = DateTime.Now.Date;
            var priceRows = await db.PartPrices.Where(x => x.OrgId == t.OrgId && x.IsActive == "1"
                && x.EffectiveDate <= today && pagePartIds.Contains(x.PartCode)).AsNoTracking().ToListAsync();
            var priceByPart = priceRows.GroupBy(x => x.PartCode)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.EffectiveDate).First());

            // k7a: ton kho = SUM(InStockQuantity)/SUM(InShipmentQuantity) theo DealerCode+PartID.
            var balanceRows = await db.SerInvStockBalances.Where(x => x.OrgId == t.OrgId && pagePartIds.Contains(x.PartID!)).AsNoTracking().ToListAsync();
            var balanceByPart = balanceRows.GroupBy(x => x.PartID!)
                .ToDictionary(g => g.Key, g => (inStock: g.Sum(x => x.InStockQuantity), inShipment: g.Sum(x => x.InShipmentQuantity)));

            // K8: PartGroup/PartType INNER join ⇒ chi giu phu tung co nhom VA loai ton tai.
            var typeCodes = await db.SerPartTypes.Where(x => x.OrgId == t.OrgId).Select(x => x.TypeCode).ToListAsync();
            var groupNameByCode = await db.PartGroups.Where(x => x.OrgId == t.OrgId)
                .ToDictionaryAsync(x => x.GroupCode, x => x.GroupName);
            var typeNameByCode = await db.SerPartTypes.Where(x => x.OrgId == t.OrgId && x.TypeCode != null)
                .ToDictionaryAsync(x => x.TypeCode!, x => x.TypeName);

            // K9: LEFT JOIN TST_Mst_Part theo PartCode = TSTPartCode.
            var codes = page.Select(x => x.PartCode).ToList();
            var tstRows = await db.TstParts.Where(x => x.OrgId == t.OrgId && codes.Contains(x.TSTPartCode)).AsNoTracking().ToListAsync();
            var tstByCode = tstRows.GroupBy(x => x.TSTPartCode).ToDictionary(g => g.Key, g => g.First());

            var items = page
                .Where(p => p.PartGroupCode != null && groupNameByCode.ContainsKey(p.PartGroupCode)
                    && p.PartTypeID != null && typeCodes.Contains(p.PartTypeID.ToString()))
                .Select(p =>
                {
                    var price = priceByPart.TryGetValue(p.PartCode, out var pr) ? pr : null;
                    var bal = balanceByPart.TryGetValue(p.PartID ?? "", out var b) ? b : (inStock: 0m, inShipment: 0m);
                    var tst = tstByCode.TryGetValue(p.PartCode, out var tp) ? tp : null;
                    return new
                    {
                        p.PartID, p.PartCode, p.PartName, p.EngName, p.Note, p.Unit, p.Location, p.VAT,
                        p.Quantity, p.MinQuantity, p.Cost, p.Price, p.Model, p.FlagActive, p.FreqUsed, p.FlagInTST,
                        p.PartGroupCode, p.PartTypeID, p.DealerCode,
                        partGroupName = p.PartGroupCode != null && groupNameByCode.TryGetValue(p.PartGroupCode, out var gn) ? gn : null,
                        partTypeName = p.PartTypeID != null && typeNameByCode.TryGetValue(p.PartTypeID.Value.ToString(), out var tn) ? tn : null,
                        // Nguon: isnull(mcpf.Factor, mct.CusFactor) — CHET (JOIN literal NULL + token @CusTypeID khong co cho cam) ⇒ LUON NULL.
                        factor = (decimal?)null,
                        inStockQuantity = bal.inStock,
                        inShipmentQuantity = bal.inShipment,
                        couldUseQuantity = bal.inStock - bal.inShipment,
                        inventoryQuantity = bal.inStock,
                        balanceLocationId = p.BalanceLocationId,
                        priceEffectTmp = price?.Price,
                        partPriceId = price?.Id,
                        priceEffect = price?.Price ?? p.Price,
                        tstPartCode = tst?.TSTPartCode,
                        tstPrice = tst?.TSTPrice,
                        tstPriceBefore = tst?.TSTPriceBefore,
                    };
                }).ToList();

            return Results.Ok(new
            {
                totalCount = total, start = skip, count = items.Count,
                items,
                onlyLiveConfirmed1540 = "#1540: Ser_Mst_Part_Get_New20210618 — BizCarSv.Service.cs:2682, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:3508 (WS Ser_Mst_Part_Get goi THANG _New20210618)",
                wsNameDiffersFromBizName = "BAI HOC #560: WS Ser_Mst_Part_Get (WS:3508) KHONG goi biz Ser_Mst_Part_Get tran ma goi _New20210618 => ten WS ≠ ten ham biz dang chay",
                cusTypeFactorDeadTwoIndependentReasons = "HE SO GIA THEO LOAI KHACH CHET (ban sao-dan khoi K8, ho #887/#889): (1) LEFT JOIN Ser_Mst_CusPartFactor mcpf ON mcpf.CusTypeID = NULL la LITERAL (luon UNKNOWN) => JOIN khong bao gio khop; (2) strCusTypeID chuan hoa roi dua vao Replace token @CusTypeID nhung token do KHONG XUAT HIEN trong SQL => tham so CHET HAI LOP DOC LAP => cot Factor LUON NULL. Port 1:1 giu Factor = null",
                partGroupIdInjection = "INJECTION THAT: strPartGroupIDList noi chuoi TRUC TIEP vao literal SQL (AND ((pg.FamilyID LIKE + x + .%) or (t.PartGroupID = + x + ))), 12 dieu kien loc khac deu qua SqlUtils.BuildClause*",
                innerJoinsDropRows = "k2 JOIN Ser_Mst_PartGroup va K8 JOIN Ser_Mst_PartGroup/Ser_Mst_PartType deu INNER => phu tung khong co nhom/loai bi LOAI; K8 inner JOIN ser_mst_part => phu tung khong co trong danh muc bi loai",
                leftJoinDealerInOnClause = "LEFT JOIN #tbl_vwSer_inv_stockbalancebypart sb ON k7.partid = sb.partid zzzzClauseWhereSBDealerCode — dieu kien dai ly nam trong ON (khong phai WHERE) => LEFT join SONG (khac ho #414)",
                twoTreesMatch = "3B: than ham Ser_Mst_Part_Get_New20210618 md5 KHOP giua V20 va V20.2023.Release (8bf9b8da)",
            });
        }).RequireAuthorization();

        // ===== 🔴🔴🔴 #1541 — `Ser_Mst_Part_SP_Get_WH` (LIVE, WS `HTCWSCarSv/WSCarSv.asmx.cs:28696` goi THANG) =====
        // Nguon `BizCarSv.WH.cs:23920-24300` (md5 than ham KHOP giua V20 va V20.2023.Release).
        // GREP TRUOC: Mini co `Ser_Mst_Part_SP_Get` (ban dai ly, #493) nhung **KHONG** co route nao port ban `_WH`
        //   (grep `Ser_Mst_Part_SP_Get_WH` = 0 hit) ⇒ GAP that. 🔴 BAN ANH EM cua #493: cung khuon phu tung cham
        //   luan chuyen nhung chay tren `_dbWH` va them cot chia se (`SP_SharePart_Detail`). MiniHTC mot CSDL ⇒
        //   giu HAI route rieng (bai hoc #560).
        // 🔴🔴🔴 HE SO GIA THEO LOAI KHACH CHET (ban sao-dan khoi K8, ho #887/#889/#1540): `LEFT JOIN Ser_Mst_CusPartFactor
        //   mcpf ON mcpf.CusTypeID = NULL` la LITERAL ⇒ JOIN khong bao gio khop; token `@CusTypeID` khong xuat hien
        //   trong SQL ⇒ tham so CHET HAI LOP ⇒ cot `Factor` LUON NULL. Port 1:1: giu `factor = null`.
        // 🔴🔴🔴 INJECTION THAT: `strPartGroupIDList` noi chuoi TRUC TIEP vao literal SQL (giong #1540). Port tham so hoa.
        // 🔴 `DateEffect <= '@strDateNow'` va `IsActive = '1'` bake TRONG nhay don (ho #768).
        // 🔴 K8.1: `sisi.[Status] = '3'` va `siso.[Status] = '3'` (ket thuc) + `sisi.DealerCode = '@strDealerCode'`
        //   bake TRONG nhay don; `sisi.DealerCode = '@strDealerCode'` nam trong ON cua LEFT JOIN ⇒ LEFT join SONG.
        // 🔴 K10: `k9.KLuanChuyen >= '@iNotRotateFrom'` va `<= '@iNotRotateTo'` bake TRONG nhay don; `KLuanChuyen`
        //   = `DATEDIFF(DAY, MaxStockInDate, GETDATE())` — so ngay ke tu lan NHAP kho gan nhat (trang thai ket thuc).
        // 🔴 `INNER JOIN #tbl_k8a q ON t.PartID = q.PartID` (K9) — INNER ⇒ phu tung khong co dong nhap/xuat nao
        //   (MaxStockInDate NULL) bi LOAI. 🔴 `JOIN Ser_Mst_PartGroup pg`/`JOIN Ser_Mst_PartType pt` (K8) INNER.
        // 🔴 `inner JOIN ser_mst_part t` (K8) INNER. 🔴 `select DISTINCT t.*` (k4) va `select distinct t.*` (K9).
        // 🔴 Guard `iNotRotateFrom > iNotRotateTo` ⇒ nem `Ser_Mst_Part_SP_Get_InvalidRotate` (port: 400).
        // ⚠️ `Ser_Inv_StockInDetail` → Mini `PartStockInLine`; `Ser_Inv_StockIn` → Mini `PartStockIn`;
        //   `Ser_Inv_StockOutDetail` → Mini `PartStockOutLine`; `Ser_Inv_StockOut` → Mini `PartStockOut`;
        //   `SP_SharePart_Detail` → Mini `SharePart`. §12: them `PartID`/`DealerCode` vao `PartStockOutLine`.
        app.MapGet("/api/serviceparts/slow-rotate-wh", async (AppDbContext db, ITenantContext t,
            string? partIdList, string? dealerCodeList, string? partCodePattern, string? engNamePattern,
            string? vieNamePattern, string? cusTypeId, string? freqUsedList, string? isActiveList,
            string? partGroupId, int? notRotateFrom, int? notRotateTo, int? start, int? count) =>
        {
            // Guard nguon: iNotRotateFrom > iNotRotateTo ⇒ nem loi.
            var f = notRotateFrom ?? 0;
            var tto = notRotateTo ?? 0;
            if (f > tto) return Results.BadRequest(new { error = "Ser_Mst_Part_SP_Get_InvalidRotate", from = f, to = tto });

            var partIds = (partIdList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var dealerCodes = (dealerCodeList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var freqUsed = (freqUsedList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var isActive = (isActiveList ?? "").ToUpperInvariant().Replace("TRUE", "1").Replace("FALSE", "0")
                .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

            // k2: tap ung vien = Ser_MST_Part INNER JOIN Ser_Mst_PartGroup.
            var query = db.ServiceParts.Where(x => x.OrgId == t.OrgId);
            if (partIds.Count > 0) query = query.Where(x => x.PartID != null && partIds.Contains(x.PartID));
            if (dealerCodes.Count > 0) query = query.Where(x => x.DealerCode != null && dealerCodes.Contains(x.DealerCode));
            if (!string.IsNullOrWhiteSpace(partCodePattern)) query = query.Where(x => x.PartCode.Contains(partCodePattern!));
            if (isActive.Count > 0) query = query.Where(x => isActive.Contains(x.FlagActive));
            if (freqUsed.Count > 0) query = query.Where(x => x.FreqUsed != null && freqUsed.Contains(x.FreqUsed));
            if (!string.IsNullOrWhiteSpace(partGroupId))
            {
                var childCodes = await db.PartGroups.Where(x => x.OrgId == t.OrgId && x.ParentID == db.PartGroups.Where(g => g.OrgId == t.OrgId && g.GroupCode == partGroupId).Select(g => (long?)g.Id).FirstOrDefault())
                    .Select(x => x.GroupCode).ToListAsync();
                query = query.Where(x => x.PartGroupCode == partGroupId || childCodes.Contains(x.PartGroupCode!));
            }
            var groupCodes = await db.PartGroups.Where(x => x.OrgId == t.OrgId).Select(x => x.GroupCode).ToListAsync();
            query = query.Where(x => x.PartGroupCode != null && groupCodes.Contains(x.PartGroupCode));
            if (!string.IsNullOrWhiteSpace(vieNamePattern) || !string.IsNullOrWhiteSpace(engNamePattern))
            {
                query = query.Where(x =>
                    (!string.IsNullOrWhiteSpace(vieNamePattern) && x.PartName != null && x.PartName.Contains(vieNamePattern!))
                    || (!string.IsNullOrWhiteSpace(engNamePattern) && x.EngName != null && x.EngName.Contains(engNamePattern!)));
            }

            var total = await query.CountAsync();
            var skip = start ?? 0;
            var take = count is > 0 and <= 1000 ? count!.Value : 100;
            var page = await query.OrderBy(x => x.PartCode).Skip(skip).Take(take).AsNoTracking().ToListAsync();

            // k5/k6: gia hieu luc = Ser_Inv_Partprice moi nhat co DateEffect <= hom nay va IsActive='1'.
            var pagePartIds = page.Select(x => x.PartID).Where(x => x != null).Select(x => x!).ToList();
            var today = DateTime.Now.Date;
            var priceRows = await db.PartPrices.Where(x => x.OrgId == t.OrgId && x.IsActive == "1"
                && x.EffectiveDate <= today && pagePartIds.Contains(x.PartCode)).AsNoTracking().ToListAsync();
            var priceByPart = priceRows.GroupBy(x => x.PartCode)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.EffectiveDate).First());

            // k1: ton kho = SUM(InStockQuantity)/SUM(InShipmentQuantity) theo DealerCode+PartID.
            var balanceRows = await db.SerInvStockBalances.Where(x => x.OrgId == t.OrgId && pagePartIds.Contains(x.PartID!)).AsNoTracking().ToListAsync();
            var balanceByPart = balanceRows.GroupBy(x => x.PartID!)
                .ToDictionary(g => g.Key, g => (inStock: g.Sum(x => x.InStockQuantity), inShipment: g.Sum(x => x.InShipmentQuantity)));

            // K8: PartGroup/PartType INNER join ⇒ chi giu phu tung co nhom VA loai ton tai.
            var typeCodes = await db.SerPartTypes.Where(x => x.OrgId == t.OrgId).Select(x => x.TypeCode).ToListAsync();
            var groupNameByCode = await db.PartGroups.Where(x => x.OrgId == t.OrgId)
                .ToDictionaryAsync(x => x.GroupCode, x => x.GroupName);
            var typeNameByCode = await db.SerPartTypes.Where(x => x.OrgId == t.OrgId && x.TypeCode != null)
                .ToDictionaryAsync(x => x.TypeCode!, x => x.TypeName);

            // K8.1: MaxStockInDate (phieu nhap ket thuc) / MaxStockOutDate (phieu xuat ket thuc) theo PartID+DealerCode.
            var inLines = await db.PartStockInLines.Where(x => x.OrgId == t.OrgId && x.PartID != null && pagePartIds.Contains(x.PartID)).AsNoTracking().ToListAsync();
            var inHeaders = await db.PartStockIns.Where(x => x.OrgId == t.OrgId && x.Status == "3").AsNoTracking().ToListAsync();
            var inHeaderById = inHeaders.ToDictionary(x => x.Id, x => x);
            var maxStockInByPart = inLines
                .Where(l => l.StockInId != 0 && inHeaderById.ContainsKey(l.StockInId))
                .GroupBy(l => l.PartID!)
                .ToDictionary(g => g.Key, g => g.Max(l => inHeaderById[l.StockInId].StockInDate));

            var outLines = await db.PartStockOutLines.Where(x => x.OrgId == t.OrgId && x.PartID != null && pagePartIds.Contains(x.PartID)).AsNoTracking().ToListAsync();
            var outHeaders = await db.PartStockOuts.Where(x => x.OrgId == t.OrgId && x.Status == "3").AsNoTracking().ToListAsync();
            var outHeaderById = outHeaders.ToDictionary(x => x.Id, x => x);
            var maxStockOutByPart = outLines
                .Where(l => l.StockOutId != 0 && outHeaderById.ContainsKey(l.StockOutId))
                .GroupBy(l => l.PartID!)
                .ToDictionary(g => g.Key, g => g.Max(l => outHeaderById[l.StockOutId].StockOutDateTime ?? outHeaderById[l.StockOutId].StockOutDate));

            // K10: LEFT JOIN SP_SharePart_Detail theo PartID+DealerCode.
            var shareRows = await db.ShareParts.Where(x => x.OrgId == t.OrgId && pagePartIds.Contains(x.PartCode)).AsNoTracking().ToListAsync();
            var shareByPart = shareRows.GroupBy(x => x.PartCode).ToDictionary(g => g.Key, g => g.First());

            var now = DateTime.Now;
            var items = page
                .Where(p => p.PartGroupCode != null && groupNameByCode.ContainsKey(p.PartGroupCode)
                    && p.PartTypeID != null && typeCodes.Contains(p.PartTypeID.ToString()))
                // K9 INNER JOIN #tbl_k8a ⇒ phu tung khong co dong nhap ket thuc nao bi loai.
                .Where(p => p.PartID != null && maxStockInByPart.ContainsKey(p.PartID))
                .Select(p =>
                {
                    var price = priceByPart.TryGetValue(p.PartCode, out var pr) ? pr : null;
                    var bal = balanceByPart.TryGetValue(p.PartID ?? "", out var b) ? b : (inStock: 0m, inShipment: 0m);
                    var maxIn = maxStockInByPart.TryGetValue(p.PartID!, out var mi) ? mi : (DateTime?)null;
                    var maxOut = maxStockOutByPart.TryGetValue(p.PartID!, out var mo) ? mo : (DateTime?)null;
                    var share = shareByPart.TryGetValue(p.PartCode, out var sp) ? sp : null;
                    var kLuanChuyen = maxIn.HasValue ? (int)(now - maxIn.Value).TotalDays : (int?)null;
                    return new
                    {
                        p.PartID, p.PartCode, p.PartName, p.EngName, p.Unit, p.MinQuantity, p.Price, p.Model,
                        p.FlagActive, p.DealerCode,
                        partGroupName = p.PartGroupCode != null && groupNameByCode.TryGetValue(p.PartGroupCode, out var gn) ? gn : null,
                        partTypeName = p.PartTypeID != null && typeNameByCode.TryGetValue(p.PartTypeID.Value.ToString(), out var tn) ? tn : null,
                        // Nguon: isnull(mcpf.Factor, mct.CusFactor) — CHET (JOIN literal NULL + token @CusTypeID khong co cho cam) ⇒ LUON NULL.
                        factor = (decimal?)null,
                        inStockQuantity = bal.inStock,
                        inShipmentQuantity = bal.inShipment,
                        couldUseQuantity = bal.inStock - bal.inShipment,
                        inventoryQuantity = bal.inStock,
                        balanceLocationId = p.BalanceLocationId,
                        priceEffectTmp = price?.Price,
                        partPriceId = price?.Id,
                        priceEffect = price?.Price ?? p.Price,
                        maxStockInDate = maxIn,
                        maxStockOutDate = maxOut,
                        kLuanChuyen,
                        sspdQuantityShare = share?.QuantityShare,
                        remark = share?.Remark,
                    };
                })
                // K10: loc theo so ngay khong luan chuyen (bake trong nhay don o nguon).
                .Where(x => x.kLuanChuyen.HasValue && x.kLuanChuyen.Value >= f && x.kLuanChuyen.Value <= tto)
                .ToList();

            return Results.Ok(new
            {
                totalCount = total, start = skip, count = items.Count,
                items,
                onlyLiveConfirmed1541 = "#1541: Ser_Mst_Part_SP_Get_WH — BizCarSv.WH.cs:23920, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:28696 (WS goi THANG)",
                siblingOf493 = "BAN ANH EM cua #493 (Ser_Mst_Part_SP_Get ban dai ly): cung khuon phu tung cham luan chuyen nhung chay tren _dbWH va them cot chia se (SP_SharePart_Detail). MiniHTC mot CSDL => giu HAI route rieng (bai hoc #560)",
                cusTypeFactorDeadTwoIndependentReasons = "HE SO GIA THEO LOAI KHACH CHET (ban sao-dan khoi K8, ho #887/#889/#1540): (1) LEFT JOIN Ser_Mst_CusPartFactor mcpf ON mcpf.CusTypeID = NULL la LITERAL; (2) token @CusTypeID khong xuat hien trong SQL => tham so CHET HAI LOP => cot Factor LUON NULL. Port 1:1 giu Factor = null",
                partGroupIdInjection = "INJECTION THAT: strPartGroupIDList noi chuoi TRUC TIEP vao literal SQL (giong #1540)",
                innerJoinsDropRows = "K9 INNER JOIN #tbl_k8a => phu tung khong co dong nhap ket thuc nao (MaxStockInDate NULL) bi LOAI; K8 JOIN Ser_Mst_PartGroup/Ser_Mst_PartType INNER; K8 inner JOIN ser_mst_part INNER",
                kLuanChuyenFormula = "KLuanChuyen = DATEDIFF(DAY, MaxStockInDate, GETDATE()) — so ngay ke tu lan NHAP kho gan nhat o trang thai ket thuc ('3'); loc >= '@iNotRotateFrom' va <= '@iNotRotateTo' (bake trong nhay don)",
                guardInvalidRotate = "iNotRotateFrom > iNotRotateTo => nem Ser_Mst_Part_SP_Get_InvalidRotate (port: 400)",
                twoTreesMatch = "3B: than ham Ser_Mst_Part_SP_Get_WH md5 KHOP giua V20 va V20.2023.Release (c87f4b88)",
            });
        }).RequireAuthorization();

        app.MapGet("/api/serviceparts/{code}/inventory", async (string code, AppDbContext db, ITenantContext t,
            string? formula) =>
        {
            code = (code ?? "").Trim().ToUpperInvariant();
            var part = await db.ServiceParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == code);
            if (part is null) return Results.NotFound(new { code });

            var inStock = await db.PartStocks.Where(s => s.OrgId == t.OrgId && s.PartCode == code)
                .SumAsync(s => (decimal?)s.OnHand) ?? 0m;

            // "order" = công thức của PartOrder.cs (CHỈ tồn kho); mặc định = công thức của Appointment/Service.RO.
            var orderShape = (formula ?? "").Trim().ToLowerInvariant() == "order";

            return Results.Ok(new
            {
                code, inStock,
                inShipment = (decimal?)null,
                inventoryQuantity = inStock,   // + inShipment khi có mô hình hàng đang về
                formula = orderShape ? "PartOrder: CHỈ tồn kho" : "Appointment/Service.RO: tồn kho + hàng đang về",
                inShipmentNotModelled = !orderShape,
                twoFormulaNote = "Nguồn dùng HAI công thức cho cùng tên cột: màn đặt hàng KHÔNG cộng hàng đang về, "
                    + "màn hẹn/lệnh sửa chữa CÓ cộng. Không hợp nhất — khác biệt là chủ đích.",
                storedValueIgnored = part.InventoryQuantity,
                storedValueNote = "Cột InventoryQuantity trên master là DI SẢN: nguồn không bao giờ ghi nó. "
                    + "Từ #380 endpoint tạo/sửa phụ tùng KHÔNG nhận giá trị này từ client nữa.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/calendar/workday-offset", async (AppDbContext db, ITenantContext t,
            DateTime? date, int? days, DateTime? from) =>
        {
            var baseDate = (date ?? DateTime.Today).Date;
            var n = days ?? 0;
            // Đúng nguồn: mốc lọc lịch là HÔM NAY, không phải ngày đang xét.
            var fromDate = (from ?? DateTime.Today).Date;

            // Chỉ NGÀY LÀM VIỆC mới được đánh số: CalendarType = WorkingDay và StatusValue = 0.
            var workdays = await db.MstCalendars
                .Where(c => c.OrgId == t.OrgId && c.CalendarType == "WorkingDay" && c.StatusValue == "0"
                            && c.Date >= fromDate)
                .OrderBy(c => c.Date).Select(c => c.Date).ToListAsync();

            var idx = workdays.FindIndex(d => d.Date == baseDate);
            if (idx < 0)
                return Results.Ok(new
                {
                    date = baseDate, days = n, found = false,
                    resultDate = (DateTime?)null,
                    reason = "Ngày đang xét KHÔNG nằm trong dải lịch làm việc lọc từ mốc `from`.",
                    pastDateWipesValue = baseDate < fromDate,
                    wipeNote = baseDate < fromDate
                        ? "Nguồn lọc lịch từ HÔM NAY: ngày duyệt trong QUÁ KHỨ không khớp dòng nào, `left join` ra NULL "
                          + "và câu `update` GHI NULL ĐÈ lên hạn cọc đang có."
                        : null,
                    calendarFrom = fromDate, workdayCount = workdays.Count,
                });

            var targetIdx = idx + n;
            DateTime? result = targetIdx >= 0 && targetIdx < workdays.Count ? workdays[targetIdx] : null;

            return Results.Ok(new
            {
                date = baseDate, days = n, found = true,
                resultDate = result,
                calendarExhausted = result is null,
                exhaustedNote = result is null
                    ? "Lịch làm việc chưa kéo dài đủ N ngày ⇒ nguồn trả NULL (không báo lỗi)."
                    : null,
                calendarDaysSpanned = result is null ? (int?)null : (int)(result.Value - baseDate).TotalDays,
                workdayIndex = idx, workdayCount = workdays.Count, calendarFrom = fromDate,
                semanticsNote = "N đếm theo NGÀY LÀM VIỆC (nhảy qua ngày nghỉ), không phải cộng ngày lịch.",
                statusValueNote = "StatusValue = 0 nghĩa là NGÀY LÀM VIỆC; khác 0 là ngày nghỉ (dễ hiểu ngược).",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #843 MÀN MỚI: THAM SỐ HỆ THỐNG — `Mst_Param_{Create,Save,Update,Delete}` (`Master.cs`) =====
        // **BỐN** đường ghi cho **một** bảng (chưa kể 2 hàm đọc), **cả bốn LIVE** (19/22/21/19 lời gọi):
        //   `:899  Create` md5 `575985ff` (144 dòng, `SaveData`=2, `Check`=**0**)
        //   `:1043 Save`   md5 `51920579` (171, `SaveData`=3, `ExecQuery`=**3**)
        //   `:1214 Update` md5 `c5a1e5f0` (153, `SaveData`=2, `Check`=**1** → `this.CheckExistParam`)
        //   `:1367 Delete` md5 `c39f8d00` (148, `Raise`=**0**, `SaveData`=0)
        //   Helper `CheckExistParam` `:501` md5 `58acf006`. **3B**: **cả năm md5 KHỚP** máy 150.
        //
        // 🔴🔴🔴 **`Mst_Param_Save` XOÁ SẠCH CẢ NHÓM THAM SỐ RỒI CHÈN LẠI — THEO `ParamType`**
        //   Trong vòng lặp từng dòng của `DataSet` gửi lên, nguồn chạy
        //     `delete … where (1=1) and DealerCode = @DealerCode **and ParamType = @ParamType**`
        //   rồi cuối vòng lặp mới `SaveData("Mst_Param", dt_Mst_Param)` **cả lô**.
        //   ⇒ Câu xoá **không** lọc theo `ParamCode` ⇒ **toàn bộ tham số cùng `ParamType` của đại lý bị xoá**,
        //     và chỉ những dòng **có trong gói gửi lên** được chèn lại.
        //   ⇒ Client gửi **thiếu** một tham số của nhóm ⇒ tham số đó **biến mất không một lời báo**.
        //     Đây là ngữ nghĩa **"thay cả nhóm"** nhưng tên hàm chỉ là `Save` — không có gì trong tên hay chữ ký
        //     nói rằng gói phải **đầy đủ**.
        //   🔴 Câu xoá còn nằm **trong vòng lặp**: N dòng ⇒ chạy delete **N lần** trên cùng phạm vi (lần 2 trở đi
        //     xoá 0 dòng) — vô hại về kết quả nhưng cho thấy khối này vốn được viết cho **một** dòng.
        //
        // 🔴🔴🔴 **BỐN HÀM GHI, HAI PHẠM VI CSDL KHÁC NHAU**
        //   `Save`  : `_dbMain` + `_dbWH` + **`_dbDealer`** (cả xoá lẫn chèn, có gác `bNeedTransaction_Dealer`)
        //   `Create`/`Update`/`Delete`: **chỉ** `_dbMain` + `_dbWH` — **không hề** khai `_dbDealer`.
        //   ⇒ `Mst_Param` ở **DB đại lý** chỉ được cập nhật qua **đúng một** trong bốn đường. Thêm/sửa/xoá lẻ một
        //     tham số ⇒ DB đại lý **giữ nguyên giá trị cũ**; chỉ khi ai đó bấm "lưu cả nhóm" nó mới đồng bộ lại.
        //   ⇒ Cùng họ #841 (`Ser_CustomerCareBth`: Create 3 CSDL / Delete 1) nhưng **rộng hơn** — ở đây lệch trên
        //     **ba** hàm chứ không phải một.
        //
        // 🔴🔴 **#404 — `Create` KHÔNG CÓ GUARD, `Update` THÌ CÓ**
        //   Áp **#403**, trích **trọn** danh sách region của `Mst_Param_Create`: `#region // temp` · `#region // Init:` ·
        //   `#region // Save data` · `#region // Return` · catch · finally — **không có `#region Check`**; `Raise`=0.
        //   `Mst_Param_Update` thì có `#region //Check` gọi `this.CheckExistParam(…)` (ném `Mst_Param_NotExist`).
        //   ⚠️ **Đừng suy vội thành "tạo trùng được"**: câu xoá của `Mst_Param_Delete` chú thích thẳng
        //     `and ParamCode = @ParamCode **-- PK**` ⇒ khoá chính là `(DealerCode, ParamCode)`, nên DB **vẫn chặn** trùng.
        //     Hậu quả thật là **hình thức lỗi**: người dùng nhận ngoại lệ SQL/.NET thô thay vì mã lỗi nghiệp vụ
        //     `Mst_Param_Exist` — đúng kiểu #824. Ghi đúng mức đó, không hơn.
        //
        // 🔴 **`Mst_Param_Delete` — `#region //Check` RỖNG**: `#region //Check` rồi `#endregion` **ngay dòng kế tiếp**.
        //   ⇒ **Xác nhận** nhãn "zero guard" mà #825 gán cho hàm này là **ĐÚNG** — khác `JDPowerTerm_Delete` (#842)
        //     nơi nhãn ấy sai. ⇒ Danh sách 16 của #825 hiện **đã đọc tay 3**: 1 sai (#842), 2 đúng.
        //   ⇒ Xoá tham số không tồn tại vẫn **báo thành công** (delete khớp 0 dòng).
        //
        // 🔴 **`CheckExistParam` tra `(ParamCode, DealerCode)` nhưng `Update` GHI LẠI chính hai cột ấy**:
        //   `dt_Param.Rows[0]["DealerCode"] = strDealerCode; alColumnEffective.Add("DealerCode");`
        //   `dt_Param.Rows[0]["ParamCode"]  = strParamCode;  alColumnEffective.Add("ParamCode");`
        //   Hai giá trị này **chính là** thứ vừa dùng để tìm ra dòng ⇒ **gán lại đúng giá trị cũ**, và vẫn được
        //   đưa vào `alColumnEffective` ⇒ **hai cột thừa trong câu UPDATE**, trong đó có **cột khoá chính**.
        // 🔴 `CheckExistParam` dùng `"top 1 *"` với `strClauseOrderBy = ""` — `top 1` **không `ORDER BY`** (#415).
        // ⚪ `ParamType` **không** thuộc khoá ⇒ `Update` có thể đổi `ParamType` của một tham số, và sau đó
        //   `Mst_Param_Save` của nhóm **cũ** sẽ không còn thấy nó — hai đường ghi nhìn bảng bằng hai khoá khác nhau.
        // 📌 Mini: `POST`/`PUT`/`DELETE /api/params` + `POST /api/params/save-by-type` — bản `save-by-type` **đếm và
        //   trả về** đúng những tham số sẽ bị xoá vì vắng mặt trong gói (nguồn xoá im lặng), và `POST` **thêm** guard
        //   trùng mã để trả mã lỗi nghiệp vụ thay vì ngoại lệ SQL.
        app.MapPost("/api/params", async (MstParamDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.ParamCode ?? "").Trim();
            if (code.Length == 0) return Results.BadRequest(new { error = "thieu ParamCode" });
            var dup = await db.Masters.AnyAsync(m => m.OrgId == t.OrgId && m.Category == "Mst_Param" && m.Code == code);
            if (dup)
            {
                return Results.Conflict(new
                {
                    error = "Mst_Param_Exist", paramCode = code,
                    sourceHasNoSuchGuard = "nguon Mst_Param_Create KHONG co #region Check nao => trung ma bat ra ngoai le SQL/.NET tho (PK la DealerCode+ParamCode) thay vi ma loi nghiep vu",
                });
            }
            var row = new MasterItem
            {
                OrgId = t.OrgId, Category = "Mst_Param", Code = code,
                Name = dto.ParamValue ?? "", ParentCode = dto.ParamType, Status = "1",
            };
            db.Masters.Add(row); await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, paramCode = row.Code, paramValue = row.Name, paramType = row.ParentCode });
        }).RequireAuthorization();


        app.MapPut("/api/params/{code}", async (string code, MstParamDto dto, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim();
            var row = await db.Masters.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.Category == "Mst_Param" && m.Code == c);
            if (row is null) return Results.NotFound(new { error = "Mst_Param_NotExist", paramCode = c });
            if (dto.ParamValue != null) row.Name = dto.ParamValue;
            var typeChanged = dto.ParamType != null && dto.ParamType != row.ParentCode;
            if (dto.ParamType != null) row.ParentCode = dto.ParamType;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, paramCode = row.Code, paramValue = row.Name, paramType = row.ParentCode,
                typeChanged,
                sourceRewritesItsOwnLookupKeys = "NGUON Mst_Param_Update ghi lai DUNG HAI COT vua dung de tim ra dong: dt_Param.Rows[0][DealerCode] = strDealerCode va [ParamCode] = strParamCode, ca hai van duoc them vao alColumnEffective => HAI COT THUA trong cau UPDATE, trong do co COT KHOA CHINH",
                typeChangeSplitsTheTwoWritePaths = "ParamType KHONG thuoc khoa => Update co the doi ParamType cua mot tham so, va sau do Mst_Param_Save cua nhom CU se khong con thay no — hai duong ghi nhin bang bang HAI KHOA khac nhau",
            });
        }).RequireAuthorization();


        app.MapDelete("/api/params/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim();
            var row = await db.Masters.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.Category == "Mst_Param" && m.Code == c);
            if (row is null)
            {
                return Results.NotFound(new
                {
                    error = "Mst_Param_NotExist", paramCode = c,
                    confirms825ZeroGuardLabel = "#843 XAC NHAN nhan zero-guard ma #825 gan cho Mst_Param_Delete la DUNG: #region //Check roi #endregion NGAY DONG KE TIEP => region RONG (dang d cua #728), Raise=0 => xoa tham so khong ton tai van bao THANH CONG. Khac JDPowerTerm_Delete (#842) noi nhan ay SAI => danh sach 16 cua #825 hien da doc tay 3: 1 sai, 2 dung",
                });
            }
            db.Masters.Remove(row); await db.SaveChangesAsync();
            return Results.Ok(new
            {
                paramCode = c,
                sourceDeleteTouchesTwoDbsOnly = "nguon Mst_Param_Delete chi chay tren _dbMain + _dbWH, KHONG khai _dbDealer => DB dai ly giu nguyen gia tri cu sau khi xoa",
            });
        }).RequireAuthorization();


        app.MapPost("/api/params/save-by-type", async (MstParamSaveByTypeDto dto, AppDbContext db, ITenantContext t) =>
        {
            var type = (dto.ParamType ?? "").Trim();
            if (type.Length == 0) return Results.BadRequest(new { error = "thieu ParamType" });
            var incoming = (dto.Items ?? new List<MstParamDto>())
                .Where(x => !string.IsNullOrWhiteSpace(x.ParamCode))
                .GroupBy(x => x.ParamCode!.Trim()).ToDictionary(g => g.Key, g => g.Last());
            var existing = await db.Masters
                .Where(m => m.OrgId == t.OrgId && m.Category == "Mst_Param" && m.ParentCode == type).ToListAsync();
            // NGUON xoa SACH ca nhom roi chen lai => tham so vang mat trong goi bi MAT IM LANG. Mini DEM va TRA VE.
            var wouldBeWiped = existing.Where(e => !incoming.ContainsKey(e.Code))
                .Select(e => new { e.Code, e.Name }).ToList();
            if (wouldBeWiped.Count > 0 && dto.AllowWipe != true)
            {
                return Results.Conflict(new
                {
                    error = "goi gui len THIEU tham so cua nhom", paramType = type,
                    wouldBeWipedCount = wouldBeWiped.Count, wouldBeWiped,
                    hint = "goi lai voi allowWipe=true neu that su muon xoa chung",
                    sourceWipesSilently = "NGUON Mst_Param_Save xoa ca nhom roi chen lai ma KHONG canh bao",
                });
            }
            foreach (var e in existing.Where(e => !incoming.ContainsKey(e.Code))) db.Masters.Remove(e);
            foreach (var kv in incoming)
            {
                var cur = existing.FirstOrDefault(e => e.Code == kv.Key);
                if (cur is null)
                {
                    db.Masters.Add(new MasterItem
                    {
                        OrgId = t.OrgId, Category = "Mst_Param", Code = kv.Key,
                        Name = kv.Value.ParamValue ?? "", ParentCode = type, Status = "1",
                    });
                }
                else cur.Name = kv.Value.ParamValue ?? cur.Name;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                paramType = type, saved = incoming.Count, wipedCount = wouldBeWiped.Count, wiped = wouldBeWiped,
                sourceDeletesWholeTypeNotOneCode = "NGUON: trong vong lap tung dong, delete ... where (1=1) and DealerCode = @DealerCode and ParamType = @ParamType — KHONG loc theo ParamCode => TOAN BO tham so cung ParamType cua dai ly bi xoa, chi nhung dong CO trong goi duoc chen lai => client gui THIEU mot tham so thi tham so do BIEN MAT khong mot loi bao. Ten ham chi la Save, khong co gi noi rang goi phai DAY DU",
                sourceDeleteSitsInsideTheLoop = "cau xoa nam TRONG vong lap: N dong => chay delete N lan tren cung pham vi (lan 2 tro di xoa 0 dong) — vo hai ve ket qua nhung cho thay khoi nay von duoc viet cho MOT dong",
                fourWritePathsTwoDbScopes = "BON HAM GHI, HAI PHAM VI CSDL: Save chay _dbMain + _dbWH + _dbDealer (ca xoa lan chen, co gac bNeedTransaction_Dealer) con Create/Update/Delete CHI _dbMain + _dbWH, khong he khai _dbDealer => Mst_Param o DB dai ly chi duoc cap nhat qua DUNG MOT trong bon duong; them/sua/xoa le mot tham so thi DB dai ly GIU NGUYEN gia tri cu. Cung ho #841 nhung rong hon — lech tren BA ham chu khong phai mot",
                createHasNoGuardButPkStillBlocks = "#404: Mst_Param_Create KHONG co #region Check nao (trich tron danh sach region theo #403: temp / Init / Save data / Return / catch / finally), Raise=0; con Mst_Param_Update CO CheckExistParam. NHUNG dung suy voi thanh tao-trung-duoc: cau xoa cua Delete chu thich thang and ParamCode = @ParamCode -- PK => khoa chinh la (DealerCode, ParamCode) nen DB VAN chan trung. Hau qua that la HINH THUC LOI: nguoi dung nhan ngoai le SQL/.NET tho thay vi ma loi nghiep vu Mst_Param_Exist (kieu #824)",
                checkExistParamTopOneNoOrderBy = "CheckExistParam dung top 1 * voi strClauseOrderBy rong — top 1 KHONG ORDER BY (#415)",
                twoMachinesVerified843 = "md5 chuan hoa CA NAM ham tren may 150 KHOP laptop: Create 575985ff, Save 51920579, Update c5a1e5f0, Delete c39f8d00, CheckExistParam 58acf006",
            });
        }).RequireAuthorization();

        // Tham số hệ thống đọc thô (`myUtils_GetParamsRaw`) — nguồn CRASH khi thiếu bản ghi.
        app.MapGet("/api/params/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = (code ?? "").Trim();
            var rows = await db.Masters
                .Where(m => m.OrgId == t.OrgId && m.Category == "Mst_Param" && m.Code == code)
                .Select(m => m.Name).ToListAsync();

            return Results.Ok(new
            {
                code, found = rows.Count > 0,
                value = rows.FirstOrDefault(),          // nguồn: top 1 KHÔNG order by
                matchCount = rows.Count,
                ambiguous = rows.Count > 1,
                sourceCrashesWhenMissing = rows.Count == 0,
                crashNote = rows.Count == 0
                    ? "Nguồn đọc Rows[0][0] mà KHÔNG kiểm Rows.Count ⇒ thiếu tham số là NÉM LỖI CHỈ SỐ, "
                      + "không phải trả rỗng. MiniHTC trả found = false thay vì ném."
                    : null,
            });
        }).RequireAuthorization();


        // ===== 🔴 #428 TRA BẢN TIN KỸ THUẬT (`Blt_BulletinSearch`) — ô **GHI CHÚ** không bao giờ ra kết quả =====
        // TRACE: `FrmBulletinHTCSearch` → `BltBulletin.Blt_BulletinSearch` (`BltBulletin.cs:801`)
        //   → WS `Blt_Bulletin_Get` → biz **`Blt_Bulletin_Get_20210224`** (`BizCarSv.Bulletin.cs:2523`).
        //   ⚠️ Có **11 hàm cùng họ `Blt_Bulletin_Get*`** trong một file; WS chỉ gọi bản `_20210224`.
        //
        // 🔴 **LỖI THẬT — HAI QUY ƯỚC DỰNG MỆNH ĐỀ TRỘN TRONG CÙNG MỘT HÀM** (cùng gốc với #427):
        //   Biz dùng `BuildClause` cho `BulletinID` · `BulletinNo` · `CreateDate` · `UserCreate` · `VinNo`
        //     ⇒ chuỗi truyền vào **PHẢI kèm toán tử** (`"like%abc%"`, `">=2026-01-01"`).
        //   nhưng dùng `BuildClauseConditionSingle("and", "si.Remark", **"like"**, @p, giá trị)` cho `Remark`
        //     ⇒ hàm này **tự cấp toán tử** và đưa giá trị vào tham số **NGUYÊN VĂN** (đọc thân: nó chỉ
        //       `string.Format("{0} ({1} {2} {3})")` rồi `AddRange(paramName, paramValue)`, **không cắt gì cả**).
        //   Mà tầng service lại dựng `strRemarkConditionList = "like" + "%abc%"` cho **cả hai** loại như nhau.
        //   ⇒ Với Remark, câu SQL thành `si.Remark like @p` với `@p = "like%abc%"`
        //     ⇒ **tìm những ghi chú bắt đầu bằng đúng chữ "like"**. Người dùng gõ gì cũng ra **rỗng**.
        //     Không lỗi, không cảnh báo — ô tìm kiếm chỉ đơn giản là không bao giờ khớp.
        //   📌 MiniHTC lọc Remark bằng **chứa (contains)** đúng ý định của màn, và trả cờ `remarkFilterBrokenInSource`.
        //
        // 📌 **KẾT QUẢ ÂM TÍNH đã kiểm** (đừng "phát hiện" lại): service nối `"like"` + `"%x%"` **KHÔNG có dấu cách**
        //   (`"like%x%"`) cho BulletinNo/Vin/Remark, chỉ `UserCreate` có dấu cách (`"like "`). Với `BuildClause` thì
        //   **không sao**: nó nhận diện tiền tố bằng `StartsWith("LIKE")` rồi cắt đúng `Substring(4)` ⇒ ba ô kia chạy đúng.
        //   Chỉ `Remark` hỏng, vì nó đi vào hàm KHÁC.
        //
        // 🔴 **THAM SỐ CHẾT**: service khai `strIsActive` nhưng khi gọi WS lại truyền cứng `Constants.Flag.Active`
        //   (= `"1"`) ⇒ **không bao giờ tra được bản tin đã ngừng hiệu lực**. Đây là ca **thứ tư** cùng kiểu
        //   (#410 mã đại lý bị thay bằng phiên đăng nhập · #420 tự gán chính nó · #423 tên nói sai khái niệm).
        // ⚠️ Khoảng ngày dựng thành `">=from|<=to"` (giống #406) và áp lên `si.CreateDate`.
        // ⚠️ `BuildClause` gọi `.ToUpper()` lên **cả giá trị tham số** ⇒ dữ liệu lưu chữ thường có thể không khớp.
        // ===== 🔴 #429 BÁO CÁO CHIẾN DỊCH THEO ĐẠI LÝ (`Ser_CampaignDealerRpt`) =====
        // TRACE: `FrmCamExportRpt` (722 dòng) → `Ser_CampaignDealerRpt` / `_WH` tuỳ ô "toàn bộ lịch sử"
        //   → WS (`WSCarSv.asmx.cs:13161`) → biz (`BizCarSv.Service.Report.cs:3323`).
        //
        // 🔴 **MỘT THAM SỐ ĐẠI LÝ, HAI BẢNG Ở HAI CSDL** (cùng kiểu #420, nhưng nặng hơn):
        //   `zzzzClauseWhereDealerCodeConditionList` được nhét vào **CẢ HAI**:
        //     · `#tbl_cam`  ← `from [@strDBName_CommonCenter].[dbo].Ser_Campaign` (**CSDL TRUNG TÂM**)
        //     · `#tbl_ro`   ← `from ser_ro` (CSDL đại lý)
        //   ⇒ Lọc "đại lý X" đòi **chiến dịch cũng phải mang mã đại lý X**. Nếu chiến dịch được khai ở trung
        //     tâm dưới một mã khác (hoặc để trống), tập `#tbl_cam` **rỗng** ⇒ mọi phép nối sau đó rỗng theo
        //     ⇒ **báo cáo trắng**, trông y hệt "đại lý này không tham gia chiến dịch nào".
        //
        // 📌 **KẾT QUẢ ÂM TÍNH — đã kiểm, KHÔNG phải bug** (ghi để lượt sau khỏi dò lại):
        //   Khối gộp tầng 1 (`#tbl_ser_ROPartItems`) có `group by` chứa **chính các cột đang được `sum`**
        //     (`Factor`, `Price`, `Quantity`, `VAT`) — nhìn rất giống lỗi gộp sai. **Nhưng** ngay sau đó có
        //     tầng 2 (`#tbl_ser_ROPartItems_PartAmount`) gộp lại theo `ROID + CamID` ⇒ tổng cuối **đúng**.
        //     Hai tầng gộp bù nhau; đọc một tầng rồi kết luận là sai.
        //   ⚠️ Có một khối `#tmpAmount` dùng `full outer join` **đã bị comment trọn vẹn** — bản ACTIVE là
        //     hai khối gộp riêng rồi nối sau. Port theo dòng active.
        //
        // ⚠️ Tiền **công** tính `Factor × Price` (**không** nhân số lượng), tiền **phụ tùng** tính
        //   `Factor × Price × Quantity` — bất đối xứng CÓ CHỦ Ý, giống hệt lệ #303.
        // ⚠️ VAT là **phần trăm** (`× VAT × 0.01`), không phải hệ số 0..1.
        // ⚠️ `#tbl_ro` chỉ lấy lệnh `Status = 'FNS'` (đã hoàn tất) và nối `ser_customer`/`ser_car` bằng
        //   **nối TRONG** kèm `DealerCode` ở cả hai vế ⇒ xe/khách lệch đại lý là **mất dòng**.
        app.MapGet("/api/report/campaign-dealer", async (AppDbContext db, ITenantContext t,
            string? camNo, string? dealer, DateTime? fromDate, DateTime? toDate) =>
        {
            // #tbl_cam — nguồn lọc chiến dịch bằng CÙNG mã đại lý dùng cho lệnh sửa.
            var camQ = db.Campaigns.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(camNo)) camQ = camQ.Where(c => c.CamNo == camNo!.Trim());
            var cams = await camQ.AsNoTracking().ToListAsync();
            var camIds = cams.Select(c => c.CamNo).ToHashSet();   // Campaign: khoa nghiep vu la CamNo (khong co cot CamID)

            // #tbl_ro — chỉ lệnh đã hoàn tất.
            var roQ = db.RepairOrders.Where(r => r.OrgId == t.OrgId && r.Status == "Finished");
            if (!string.IsNullOrWhiteSpace(dealer)) roQ = roQ.Where(r => r.DealerCode == dealer!.Trim());
            if (fromDate.HasValue) roQ = roQ.Where(r => r.CheckInDate >= fromDate.Value.Date);
            if (toDate.HasValue) roQ = roQ.Where(r => r.CheckInDate <= toDate.Value.Date);
            var ros = await roQ.AsNoTracking().ToListAsync();
            var roIds = ros.Select(r => r.Id).ToHashSet();

            var partItems = (await db.RoPartItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId))
                .AsNoTracking().ToListAsync()).Where(i => i.CamID != null && camIds.Contains(i.CamID!)).ToList();
            var svcItems = (await db.RoServiceItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId))
                .AsNoTracking().ToListAsync()).Where(i => i.CamID != null && camIds.Contains(i.CamID!)).ToList();

            // Tiền: phụ tùng CÓ nhân số lượng, công KHÔNG. VAT là phần trăm.
            var partAmt = partItems.GroupBy(i => (i.RoId, i.CamID!))
                .ToDictionary(g => g.Key, g => g.Sum(i =>
                    i.Factor * i.NeedQty * i.UnitPrice
                  + i.Factor * i.NeedQty * i.UnitPrice * i.Vat * 0.01m));
            var svcAmt = svcItems.GroupBy(i => (i.RoId, i.CamID!))
                .ToDictionary(g => g.Key, g => g.Sum(i =>
                    i.Factor * i.Price + i.Factor * i.Price * i.Vat * 0.01m));

            var keys = partAmt.Keys.Union(svcAmt.Keys).ToList();
            var roById = ros.ToDictionary(r => r.Id);
            var camByCode = cams.GroupBy(c => c.CamNo)
                .ToDictionary(g => g.Key, g => g.First());

            var rows = keys.Select(k =>
            {
                var ro = roById[k.Item1];
                camByCode.TryGetValue(k.Item2, out var cam);
                var pa = partAmt.TryGetValue(k, out var p) ? p : 0m;
                var sa = svcAmt.TryGetValue(k, out var s) ? s : 0m;
                return new
                {
                    roId = ro.Id, roNo = ro.RONo, dealerCode = ro.DealerCode,
                    checkInDate = ro.CheckInDate, km = ro.Km, cusRequest = ro.CusRequest,
                    camId = k.Item2, camNo = cam?.CamNo, camName = cam?.CamName,
                    partAmount = pa, serviceAmount = sa, sumAmount = pa + sa,
                };
            }).OrderBy(x => x.roNo).ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                campaignCount = cams.Count, finishedRoCount = ros.Count,
                grandPartAmount = rows.Sum(r => r.partAmount),
                grandServiceAmount = rows.Sum(r => r.serviceAmount),
                dealerFilterOnCampaignNote = "Nguồn nhét CÙNG mệnh đề mã đại lý vào CẢ HAI bảng: Ser_Campaign ở "
                    + "CSDL TRUNG TÂM và ser_ro ở CSDL đại lý. Nếu chiến dịch khai ở trung tâm dưới mã khác (hoặc "
                    + "để trống) thì #tbl_cam rỗng ⇒ BÁO CÁO TRẮNG, trông y hệt 'đại lý không tham gia chiến dịch'. "
                    + "MiniHTC chỉ lọc đại lý trên LỆNH SỬA.",
                // ===== #430 ĐỐI CHIẾU TWIN `Ser_CampaignDealerRpt_WH` (`WH.cs:8791-9164`) =====
                // Đếm chuỗi 8 mốc: `Status='FNS'` 1=1 · `zzzzClauseWhereDealerCodeConditionList` **5=5** ·
                //   `full outer join` 1=1 (comment cả hai bên) · `ropAmount` 4=4 · `rsiAmount` 4=4 · `group by` 5=5.
                // ⇒ **KHÔNG lệch nghiệp vụ.** Hai khác biệt duy nhất:
                //   ① `strDBName_CommonCenter` 3 ở Main, **0** ở `_WH` — bản kho đọc `Ser_Campaign` **cục bộ**
                //     thay vì CSDL trung tâm (đúng bản chất hậu tố `_WH`).
                //   ② Bản Main có **bảy** câu `drop table` dọn bảng tạm; bản `_WH` **bỏ hết**. Không đổi kết quả
                //     (bảng `#temp` tự huỷ khi phiên kết nối được đặt lại) nhưng là khác biệt về vệ sinh tài nguyên.
                // ⚠️ Bài học đo lường: lần bound đầu tôi cắt hàm Main bằng mốc `public DataSet` nên **lấn sang**
                //   hai hàm `private void CheckExistRptKPI*` phía sau ⇒ diff nhiễu. Mốc kết thúc phải gồm **cả**
                //   `private void` / `private DataSet`, không chỉ `public DataSet`.
                // 📊 Thống kê twin `_WH` tới #430: **giống nghiệp vụ 6** (#406/#407/#409/#418/#426/#430) ·
                //   **lệch thật 3** (#378/#413/#422) ⇒ 3/9.
                whTwinNote = "Ser_CampaignDealerRpt_WH: đếm chuỗi 8 mốc đều bằng nhau ⇒ KHÔNG lệch nghiệp vụ. "
                    + "Khác biệt: bản kho đọc Ser_Campaign CỤC BỘ (không qua CSDL trung tâm) và bỏ hết bảy câu "
                    + "drop table dọn bảng tạm.",
                twoStageAggregateNote = "KIỂM RỒI, KHÔNG phải bug: tầng gộp 1 có group by chứa chính các cột đang "
                    + "sum (Factor/Price/Quantity/VAT) — nhìn như gộp sai — nhưng tầng gộp 2 gộp lại theo ROID+CamID "
                    + "nên tổng cuối đúng. Hai tầng bù nhau.",
                deadBlockNote = "Khối #tmpAmount dùng full outer join đã bị COMMENT trọn vẹn; bản active là hai "
                    + "khối gộp riêng rồi nối sau. Port theo dòng active.",
                amountFormulaNote = "Tiền CÔNG = Factor × Price (KHÔNG nhân số lượng); tiền PHỤ TÙNG = Factor × "
                    + "Price × Quantity. VAT là PHẦN TRĂM (× 0.01). Bất đối xứng có chủ ý, giống lệ #303.",
                innerJoinNote = "Nguồn nối ser_customer/ser_car bằng nối TRONG kèm DealerCode ở cả hai vế ⇒ xe "
                    + "hoặc khách lệch đại lý là MẤT DÒNG.",
                rows,
            });
        }).RequireAuthorization();


        app.MapGet("/api/bulletins/search", async (AppDbContext db, ITenantContext t,
            string? bulletinId, string? bulletinNo, DateTime? createDateFrom, DateTime? createDateTo,
            string? remark, string? userCreate, string? vin, bool? includeInactive, bool? getDetail) =>
        {
            var qy = db.Bulletins.Where(b => b.OrgId == t.OrgId);

            // Nguồn ghim cứng Flag.Active — tham số strIsActive của service KHÔNG được dùng.
            var wantInactive = includeInactive ?? false;
            if (!wantInactive) qy = qy.Where(b => b.FlagActive == "1");

            if (!string.IsNullOrWhiteSpace(bulletinId))
                qy = qy.Where(b => b.Id.ToString() == bulletinId!.Trim());
            if (!string.IsNullOrWhiteSpace(bulletinNo))
                qy = qy.Where(b => b.BulletinNo.Contains(bulletinNo!.Trim()));
            if (createDateFrom.HasValue) qy = qy.Where(b => b.CreateDate >= createDateFrom.Value.Date);
            if (createDateTo.HasValue) qy = qy.Where(b => b.CreateDate <= createDateTo.Value.Date);

            var items = await qy.AsNoTracking().ToListAsync();

            // 🔴 Remark: nguồn HỎNG (tìm chuỗi "like…"). MiniHTC làm đúng ý định = CHỨA.
            var remarkQ = (remark ?? "").Trim();
            if (remarkQ.Length > 0)
                items = items.Where(b => (b.Remark ?? "").Contains(remarkQ, StringComparison.OrdinalIgnoreCase)).ToList();

            var userQ = (userCreate ?? "").Trim();
            if (userQ.Length > 0)
                items = items.Where(b => (b.UserCreate ?? "").Contains(userQ, StringComparison.OrdinalIgnoreCase)).ToList();

            // VIN nằm ở bảng chi tiết (Blt_Bulletin_VIN) — nguồn lọc si d.VinNo like %x%.
            var vinQ = (vin ?? "").Trim();
            List<string>? vinBulletinIds = null;
            if (vinQ.Length > 0)
            {
                vinBulletinIds = await db.BulletinVins
                    .Where(v => v.OrgId == t.OrgId && v.VinNo.Contains(vinQ))
                    .Select(v => v.BulletinNo).Distinct().ToListAsync();
                items = items.Where(b => vinBulletinIds.Contains(b.BulletinNo)).ToList();
            }

            var rows = items.OrderByDescending(b => b.CreateDate).Select(b => new
            {
                b.Id, b.BulletinNo, b.BulletinNoHMC, b.Remark, b.PartCode, b.PartName,
                b.SerCode, b.SerName, b.DateExpired, b.FlagActive, b.CreateDate, b.UserCreate,
                b.FileNameAttachment, b.FileAttachment,
                b.CreatedDate, b.CreatedBy, b.LogLUDateTime, b.LogLUBy, b.CreatedAt,   // #1455 §12
            }).ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                remarkFilterBrokenInSource = true,
                remarkNote = "Trong NGUỒN, ô Ghi chú KHÔNG BAO GIỜ ra kết quả: tầng service dựng chuỗi "
                    + "\"like%abc%\" (kèm toán tử) rồi đưa vào BuildClauseConditionSingle — hàm này TỰ cấp toán tử "
                    + "và bind giá trị NGUYÊN VĂN ⇒ SQL thành `si.Remark like 'like%abc%'`, chỉ khớp ghi chú bắt "
                    + "đầu bằng đúng chữ 'like'. MiniHTC lọc theo CHỨA, đúng ý định của màn.",
                verifiedNotABugNote = "Ba ô BulletinNo/Vin/UserCreate cũng nối \"like\" liền \"%x%\" không dấu "
                    + "cách, NHƯNG chúng đi qua BuildClause — hàm này cắt theo ĐỘ DÀI toán tử nên vẫn đúng. "
                    + "Chỉ Remark hỏng vì đi qua hàm khác.",
                isActiveParamDead = true,
                isActiveNote = "Service khai tham số strIsActive nhưng khi gọi WS truyền cứng Flag.Active ('1') "
                    + "⇒ nguồn KHÔNG BAO GIỜ tra được bản tin đã ngừng hiệu lực. MiniHTC mở bằng includeInactive.",
                liveTwinNote = "Có 11 hàm cùng họ Blt_Bulletin_Get* trong một file; WS chỉ gọi bản _20210224.",
                upperCaseNote = "BuildClause gọi .ToUpper() lên cả GIÁ TRỊ tham số ⇒ dữ liệu lưu chữ thường có "
                    + "thể không khớp trong nguồn.",
                rows,
            });
        }).RequireAuthorization();


        // ===== 🔴 #461 TRẢ NỢ `by-vin`: bản LIVE là `_New20221114`, KHÔNG phải `_New20210618` =====
        // TRACE 4 TẦNG: `FrmQuotation` → `BltBulletin.Blt_BulletinGetByVin` (`:910`) →
        //   WS **`Blt_Bulletin_Get_byVin`** (trên `_commonCenterService`, KHÁC tên hàm ở client)
        //   → biz **`Blt_Bulletin_Get_byVin_New20221114`** (`BizCarSv.Bulletin.cs:3796`).
        //   Cụm có **4 bản**; WS chỉ gọi bản 2022-11-14 ⇒ ba bản kia chết.
        // 🔴 DIFF hai nhánh dài (luật #414) — 2022-11-14 so với 2021-06-18 thêm ĐÚNG hai thứ:
        //   (1) tham số lọc **`strDateExpiredConditionList`** → `BuildClause("and", "b.DateExpired", …)`;
        //   (2) cột **`bb.BulletinNoHMC`** vào HAI bảng kết quả. WHERE còn lại y hệt.
        //   ⇒ Port cũ thiếu **bộ lọc hạn hiệu lực**; bổ sung `expiredFrom`/`expiredTo` ở đây.
        //
        // 🔴 TẦNG SERVICE **THAY** tham số của người gọi: hàm nhận `strIsActive` nhưng khi gọi WS lại truyền
        //   `Constants.Flag.Active` (= "1") **đóng cứng** ⇒ tham số `strIsActive` của client **không bao giờ tới
        //   được biz**. Người gọi tưởng tra được thông báo đã ngừng, thực tế **luôn chỉ ra bản đang hiệu lực**.
        //   Giữ tham số `active` của MiniHTC (hữu dụng hơn) nhưng nêu cờ `sourceForcesActiveOnly`.
        // ⚪ KIỂM TRA ÂM TÍNH (đừng kết luận vội): service ghép chuỗi `Append("like"); Append("%x%")` ⇒ ra
        //   `"like%x%"` **KHÔNG có dấu cách**. Đọc `BuildClause` (`DataUtils.cs:1074`): nó `Trim().ToUpper()` rồi
        //   `StartsWith("LIKE")` ⇒ **vẫn nhận đúng toán tử**, điều kiện KHÔNG chết. (`strUserCreate` thì có dấu
        //   cách — hai lối viết khác nhau, cùng kết quả.) Ghi lại để lượt sau khỏi báo nhầm "bộ lọc chết".
        // ⚠️ Khoảng ngày tạo ghép bằng dấu `|`: `">= từ"` và `"<= đến"` — hai điều kiện trong MỘT chuỗi.
        // ⚠️ Tham số vị trí thứ 4 khi gọi WS luôn là `""` (một ô điều kiện bỏ trống cố định).
        // ===== 🔴🔴 #588 ĐỔI TRẠNG THÁI EMAIL (`EmailSendEmailUpdateStatus`, `SendMail.cs:457`) =====
        // Toàn bộ phần "làm việc" của hàm **vỏn vẹn ba dòng**:
        //     `DataTable dt = GetTableContents(_dbMain, "Email_SendEmail", "top 1 *", "", "IdSendEmail", "=", strIdSendEmail);`
        //     `dt.Rows[**0**]["Status"] = strStatusNew; alEffectiveColumn.Add("Status");`
        //     `_dbMain.SaveData("Email_SendEmail", dt, alEffectiveColumn.ToArray());`
        //
        // 🔴🔴 **KHÔNG KIỂM BẢNG RỖNG TRƯỚC KHI ĐỌC `Rows[0]`**: `IdSendEmail` không tồn tại ⇒ `Rows[0]` ném
        //   **`IndexOutOfRangeException` thô**, không phải mã lỗi nghiệp vụ. So sánh trực tiếp: `CheckExistPayment`
        //   (#571) **có** `if (dtPayment == null || dtPayment.Rows.Count == 0) throw Ser_Payment_NotFound`.
        //   ⇒ Cùng một hệ, cùng một khuôn "đọc bản ghi rồi sửa", chỗ có guard chỗ không.
        // 🔴🔴 **KHÔNG CÓ `#region // Check` NÀO CẢ** (trích theo #403: giữa Init và Update **không tồn tại** khối đó,
        //   chỉ có `myUtils_ValidateId` kiểm **Tid** ở phần Init) ⇒ `strStatusNew` **không hề được kiểm**:
        //   truyền chuỗi rỗng, truyền `"XYZ"`, truyền khoảng trắng — tất cả **ghi thẳng** vào cột trạng thái.
        //   ⇒ Email mang trạng thái lạ **rơi khỏi mọi bộ lọc** `status = '0'` của hàng đợi gửi (xem #587) ⇒
        //     **không bao giờ được gửi, cũng không nằm trong nhóm lỗi**. Đúng khuôn hệ quả chuỗi của #575/#579.
        // 🔴 **KHÔNG RÀNG BUỘC ĐẠI LÝ**: câu tra chỉ có `"IdSendEmail", "=", strIdSendEmail` — **không** lọc
        //   `DealerCode` ⇒ người dùng của đại lý A đổi được trạng thái email của đại lý B. Cùng họ #571 (guard hẹp
        //   hơn phạm vi ghi), nhưng ở đây **không có guard nào cả**.
        // ⚠️ `"top 1 *"` với `strClauseOrderBy = ""` ⇒ `TOP` **không** `ORDER BY` (#415). ⚪ Âm tính: tra theo khoá
        //   `IdSendEmail` nên chỉ một dòng — nhưng đây là **lần thứ hai** gặp đúng khuôn này (lần đầu #571).
        // 📌 MiniHTC: bảng tương ứng gần nhất là `EmailBatches` (cột `BatchStatus`). Port **thêm** cả ba guard mà
        //   nguồn thiếu và nêu cờ để chỗ đối chiếu thấy rõ mình đang chặt hơn nguồn.
        app.MapPost("/api/emails/batches/{batchNo}/status", async (string batchNo, AppDbContext db, ITenantContext t,
            string? status, string? dealerCode) =>
        {
            var no = batchNo.Trim().ToUpperInvariant();

            // GUARD 1 — nguồn KHÔNG có: chặn trạng thái rỗng/lạ.
            var st = (status ?? "").Trim();
            var ALLOWED = new[] { "0", "1", "2", "3", "-1" };
            if (st.Length == 0)
                return Results.BadRequest(new
                {
                    error = "status bat buoc — nguon ghi thang chuoi rong vao cot trang thai.",
                    sourceHasNoStatusValidation = true,
                });
            if (!ALLOWED.Contains(st))
                return Results.BadRequest(new
                {
                    error = $"status khong hop le: {st}",
                    allowed = ALLOWED,
                    sourceWouldAcceptAnyString = "nguon ghi bat ky chuoi nao => email roi khoi moi bo loc status=0 va khong bao gio duoc gui",
                });

            var qy = db.EmailBatches.Where(x => x.OrgId == t.OrgId && x.BatchNo == no);
            // GUARD 2 — nguồn KHÔNG có: ràng buộc đại lý.
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            var row = await qy.FirstOrDefaultAsync();

            // GUARD 3 — nguồn KHÔNG có: kiểm tồn tại (nguồn đọc thẳng Rows[0]).
            if (row is null)
                return Results.NotFound(new
                {
                    batchNo = no,
                    sourceWouldThrowIndexOutOfRange = "nguon doc dt.Rows[0] ngay sau GetTableContents, khong kiem Rows.Count",
                });

            var old = row.BatchStatus;
            row.BatchStatus = st;
            row.LogLUDateTime = DateTime.Now;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.BatchNo, row.DealerCode, oldStatus = old, newStatus = row.BatchStatus,
                guardsAddedByPort = new[] { "status khac rong va thuoc danh sach", "rang buoc DealerCode", "kiem ton tai truoc khi ghi" },
                sourceBodyIsThreeLines = "GetTableContents -> Rows[0][Status] = moi -> SaveData; khong co gi khac",
                sourceHasNoCheckRegion = "giua Init va Update khong ton tai #region Check; chi co myUtils_ValidateId kiem Tid",
                sourceNoDealerScope = "cau tra chi co IdSendEmail = ... nen dai ly A doi duoc trang thai email cua dai ly B",
                topOneWithoutOrderBy = "GetTableContents(top 1 *, orderBy rong) — tra theo khoa nen vo hai, nhung lan thu hai gap khuon nay (lan dau #571)",
                contrastWithCheckExistPayment = "CheckExistPayment (#571) CO kiem Rows.Count == 0 roi nem Ser_Payment_NotFound; ham nay thi khong",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #587 GIỚI HẠN TỆP ĐÍNH KÈM EMAIL (`CheckAttachmentLimit`, `SendMail.cs:858`) =====
        // Guard đọc tham số `MaxAttachmentSize` trong `mst_param` theo đại lý rồi so với độ dài mảng byte.
        // Chỉ **MỘT** nơi gọi: `SendMail.cs:993` (bên trong `Email_BatchSendEmailCreate`).
        //
        // 🔴🔴 **GUARD CHỈ BẢO VỆ ĐƯỜNG GỬI HÀNG LOẠT, ĐƯỜNG GỬI ĐƠN LẺ KHÔNG CÓ**: `Email_SendEmailCreate` (`:25`)
        //   **không** gọi `CheckAttachmentLimit` ở đâu cả — đọc trọn `#region // Check:` của nó (luật #403) thì thấy
        //   khối đó chỉ **lấy cấu hình SMTP**, không có một dòng kiểm dung lượng nào.
        //   ⇒ Cùng một hệ thống: gửi **theo lô** thì bị chặn tệp lớn, gửi **đơn lẻ** thì **không**.
        // 🔴🔴 **`catch` NÉM LẠI VỚI MÃ LỖI RỖNG**:
        //     `string strErrorCode = "";`  … (gán mã ở từng nhánh ném) …
        //     `catch (Exception exc) { throw CMyException.Raise(**strErrorCode**, exc, …); }`
        //   Nếu lỗi xảy ra **trước** khi kịp gán — ví dụ `ExecQuery` hỏng, hoặc `Convert.ToInt32(ParamValue)` ném
        //   `FormatException` vì tham số cấu hình ghi `"10MB"`/rỗng — thì mã lỗi ném lên là **chuỗi rỗng**.
        //   ⇒ Tầng trên nhận một lỗi **không tên**: không tra được, không dịch được ra thông báo cho người dùng.
        // 🔴 **HAI NGUYÊN NHÂN, MỘT THÔNG BÁO**: `if (dtGetParams.Rows.Count != 1) throw Email_AttachmentNotAllowed`
        //   ⇒ *"chưa khai tham số"* và *"khai TRÙNG hai dòng"* đều ra **cùng một** mã *"không được phép đính kèm"*.
        //   Người quản trị khai thừa một dòng sẽ đi tìm quyền, trong khi lỗi thật là **dữ liệu danh mục trùng**.
        // 🔴 **ĐƠN VỊ CỦA NGƯỠNG KHÔNG ĐƯỢC GHI Ở ĐÂU**: so `arrbAttachment.Length` (**byte**) với `iMaxAttachmentSize`
        //   lấy thẳng từ `ParamValue`. Nếu người khai hiểu là **MB** thì ngưỡng thành `10` byte ⇒ **chặn mọi tệp**.
        // 🔴 **Bake**: `where DealerCode = '@strDealerCode'` + `StringUtils.Replace`, trong khi `alParamsCoupleSql`
        //   được tạo **rỗng** rồi vẫn truyền vào `ExecQuery` — y hệt #576.
        //
        // 📌 Phát hiện thêm khi đọc `#region // Check:` của `Email_SendEmailCreate`:
        // 🔴 `INNER JOIN Email_Config ec ON t.DealerCode = ec.DealerCode` ⇒ đại lý **chưa cấu hình SMTP** thì email
        //   của họ **không bao giờ được lấy ra để gửi**: bản ghi nằm im ở `status='0'` **mãi mãi**, không lỗi,
        //   không hàng đợi lỗi. (Cùng họ "inner join danh mục làm mất dòng" #410, nhưng hậu quả là **thư không đi**.)
        // 🔴 `SELECT … ec.mailServerPassword …` — **mật khẩu SMTP được chọn ra** cùng dữ liệu email và đi vào
        //   `DataSet` trả về tầng trên; câu SQL này còn được `myDebug_SaveSql` ghi lại khi bật gỡ lỗi.
        // ⚠️ `AND t.EffectDate <= GETDATE()` dùng giờ **máy chủ DB** (khác #567 vốn dùng `GETDATE()` làm **ngày in**).
        app.MapPost("/api/emails/check-attachment-limit", async (AppDbContext db, ITenantContext t,
            string? dealerCode, long? attachmentBytes) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "dealerCode bat buoc." });
            var dc = dealerCode!.Trim();

            // Nguồn: select ParamCode, ParamValue from mst_param where DealerCode = ... and ParamCode = MaxAttachmentSize
            var rows = await db.Masters
                .Where(m => m.OrgId == t.OrgId && m.Category == "MaxAttachmentSize" && m.Code == dc)
                .AsNoTracking().ToListAsync();

            if (rows.Count != 1)
                return Results.BadRequest(new
                {
                    error = "Email_AttachmentNotAllowed",
                    rowCount = rows.Count,
                    reason = rows.Count == 0 ? "Chua khai tham so MaxAttachmentSize cho dai ly nay"
                                             : "Khai TRUNG nhieu dong — nguon gop hai nguyen nhan vao mot ma loi",
                    sourceMergesTwoCausesIntoOneCode = true,
                });

            var raw = (rows[0].Name ?? "").Trim();
            if (!long.TryParse(raw, out var maxBytes))
                return Results.BadRequest(new
                {
                    error = "MaxAttachmentSize khong phai so.",
                    rawValue = raw,
                    sourceWouldThrowWithEmptyErrorCode = "Convert.ToInt32 nem FormatException roi catch nem lai voi strErrorCode = chuoi RONG",
                });

            var size = attachmentBytes ?? 0;
            var overLimit = size > maxBytes;

            return Results.Ok(new
            {
                dealerCode = dc, maxAttachmentSize = maxBytes, attachmentBytes = size, overLimit,
                error = overLimit ? "Email_AttachmentSizeOverLimit" : null,
                guardOnlyOnBatchPath = "chi Email_BatchSendEmailCreate goi CheckAttachmentLimit; Email_SendEmailCreate KHONG kiem dung luong",
                catchRethrowsEmptyErrorCode = "strErrorCode khoi tao rong; loi xay ra truoc khi gan thi nem len ma loi KHONG TEN",
                thresholdUnitUndocumented = "so arrbAttachment.Length (byte) voi ParamValue tho — khai theo MB la chan moi tep",
                parameterBakedIntoSql = "where DealerCode = quote@strDealerCode + StringUtils.Replace; alParamsCoupleSql tao ra RONG",
                emailConfigInnerJoinBlocksSending = "Email_SendEmailCreate: INNER JOIN Email_Config on DealerCode => dai ly chua cau hinh SMTP thi email nam im o status=0 MAI MAI, khong loi",
                smtpPasswordSelectedIntoResultSet = "cau SQL chon ca ec.mailServerPassword va di vao DataSet tra ve tang tren; con bi myDebug_SaveSql ghi lai khi bat go loi",
                effectDateUsesDbClock = "AND t.EffectDate <= GETDATE()",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #586 TẦNG VẬN CHUYỂN HYUNDAI ME (`HyundaiMeService` + hàng đợi nền) — **MẤT GÓI IM LẶNG** =====
        // Nguồn: `PushToHyundaiMe.cs:381` (`ser_bgfuncProcessLogQueue`) và `:601` (`PostData`), `:625/:636`
        //   (`WA_OSHyundaiMe_PushAppointments` / `WA_OSHyundaiMe_PushRO`).
        //
        // 🔴🔴 **GÓI BỊ LẤY RA KHỎI HÀNG ĐỢI TRƯỚC KHI ĐẨY**:
        //     `if (cqLogBuff.TryDequeue(out objItem)) { PushToHyundaiMe(objItem); }`
        //   ⇒ `TryDequeue` **thành công là gói đã rời hàng đợi**; nếu `PushToHyundaiMe` ném lỗi thì **không còn bản
        //     nào để phát lại**. Không có `Peek`, không có đưa lại vào hàng, không có bảng lưu.
        // 🔴🔴 **`catch` RỖNG HOÀN TOÀN** ở chính vòng lặp đó — trích nguyên văn:
        //     `catch (Exception exc)`
        //     `{`
        //     `    //using (StreamWriter sw = new StreamWriter("D:\\logQELTS.txt"))` … (toàn bộ thân **bị comment**)
        //     `}`
        //   ⇒ Mọi lỗi **bị nuốt sạch**: không log, không đếm, không báo. Cộng với gạch đầu dòng trên ⇒ **mất gói**
        //     **hoàn toàn im lặng**. Bên hãng không nhận được, bên mình **không có một dấu vết nào**.
        // 🔴 **HÀNG ĐỢI NẰM TRONG BỘ NHỚ** (`ConcurrentQueue<object>`, khởi tạo ở `InitQueue()`) ⇒ **restart IIS /
        //   app pool recycle = mất sạch** mọi gói chưa kịp đẩy. Không có hàng đợi bền vững nào phía sau.
        // 🔴 **KHÔNG ĐỌC KẾT QUẢ TRẢ VỀ**: bản đang chạy là `PostData(ref alParamsCoupleError, apiUrl, data)` —
        //   nó **chỉ nhét** phản hồi vào mảng log (`"RTFromHyundaiMe", response`) rồi thôi. **Không** kiểm mã HTTP,
        //   **không** đọc `status`/`code`/`message` dù lớp `UtilHyundaiMe.WARTBase` **có sẵn ba trường đó**.
        //   ⇒ Hãng trả HTTP 200 kèm thân báo lỗi nghiệp vụ ⇒ ta **coi như thành công**.
        //   ⚪ Âm tính (luật "port dòng ACTIVE"): bản tổng quát `PostData<R, M>` **có** `JsonConvert.DeserializeObject<R>`
        //     và ràng buộc `where R : WARTBase` — nhưng **cả hai lời gọi dùng nó đều bị comment** ⇒ bản đang chạy là
        //     bản `void`. Đọc nhầm bản comment sẽ kết luận "có kiểm kết quả".
        // 🔴 `WebClient.UploadString`: **không đặt timeout** (mặc định 100 giây), **không retry**, **không** dùng
        //   `using` nên `WebClient` không được giải phóng. Một lần hãng treo là **giữ luồng nền 100 giây**.
        // ⚠️ `BuildUrlAPI` — dòng **active**: `string.Format("{0}{1}/{2}", apiUrl, objServiceName, objFunctionName)`
        //   ⇒ **không có dấu `/` giữa `apiUrl` và tên dịch vụ**, và **bỏ `api/v1`** (dòng có `api/v1` **bị comment**)
        //   ⇒ cấu hình `_strOS_HyundaiMe_API_Url` **bắt buộc phải kết thúc bằng `/`**; thiếu một ký tự là URL sai câm.
        //   Đường thật: `webhook/push-appointment` và `webhook/push-service-status`.
        // 📌 §12 — MiniHTC **cố ý lệch**: thêm bảng `HyundaiMeOutboxes` (hộp thư đi) để gói được **ghi xuống DB trước**,
        //   đánh dấu `SENT` sau, và đếm `AttemptCount` ⇒ có đường phát lại. Nguồn **không có** bảng nào tương đương.
        app.MapPost("/api/hyundaime/outbox/{kind}/{refNo}", async (string kind, string refNo, AppDbContext db,
            ITenantContext t, string? payload) =>
        {
            var k = kind.Trim().ToLowerInvariant();
            if (k is not ("ro" or "app"))
                return Results.BadRequest(new { error = "kind chi nhan ro hoac app." });
            var no = refNo.Trim().ToUpperInvariant();

            var row = new HyundaiMeOutbox
            {
                OrgId = t.OrgId, Kind = k, RefNo = no,
                Endpoint = k == "ro" ? "webhook/push-service-status" : "webhook/push-appointment",
                Payload = payload, Status = "PENDING",
            };
            db.HyundaiMeOutboxes.Add(row);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.Id, row.Kind, row.RefNo, row.Endpoint, row.Status, row.AttemptCount, row.CreatedAt,
                sourceDequeuesBeforeSending = "TryDequeue roi moi PushToHyundaiMe => day loi la goi da roi hang doi, khong con ban nao de phat lai",
                sourceCatchBlockIsEmpty = "empty catch (Exception exc) block — toan bo than bi comment, khong log khong dem khong bao",
                sourceQueueIsInMemoryOnly = "ConcurrentQueue<object> khoi tao o InitQueue() => restart IIS la mat sach goi chua day",
                sourceIgnoresResponse = "PostData(ref al, url, data) chi nhet phan hoi vao mang log; khong kiem ma HTTP, khong doc status/code/message du WARTBase co san",
                typedPostDataIsCommentedOut = "ban PostData<R,M> co DeserializeObject va rang buoc where R : WARTBase nhung CA HAI loi goi deu bi comment",
                noTimeoutNoRetryNoUsing = "WebClient.UploadString: timeout mac dinh 100s, khong retry, khong using",
                buildUrlHasNoSlashAndDropsApiV1 = "string.Format({0}{1}/{2}) — thieu dau gach giua apiUrl va service; dong co api/v1 bi comment",
                portAddsDurableOutbox = "MiniHTC ghi goi xuong bang HyundaiMeOutboxes truoc, danh dau SENT sau, dem AttemptCount — nguon KHONG co bang tuong duong",
            });
        }).RequireAuthorization();


        app.MapGet("/api/hyundaime/outbox", async (AppDbContext db, ITenantContext t, string? status) =>
        {
            var qy = db.HyundaiMeOutboxes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.Status == status!.Trim().ToUpperInvariant());
            var rows = await qy.OrderByDescending(x => x.Id).Take(200)
                .Select(x => new { x.Id, x.Kind, x.RefNo, x.Endpoint, x.Status, x.AttemptCount, x.LastError, x.CreatedAt, x.SentAt })
                .ToListAsync();
            return Results.Ok(new
            {
                count = rows.Count, rows,
                pending = rows.Count(x => x.Status == "PENDING"),
                sourceHasNoSuchVisibility = "nguon khong luu goi o dau ca nen khong the liet ke goi chua day",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #585 GÓI ĐẨY **LỊCH HẸN** SANG HYUNDAI ME (`PushDataAppToHyundaiMe`, `PushToHyundaiMe.cs:289`) =====
        // Sinh đôi của #583 nhưng cho `Ser_App`. Chỉ **một** nơi gọi: `BizCarSv.ZTemp.cs:19060`.
        //
        // 🔴 **`case` KHÔNG CÓ NHÁNH `else`**: `case ro.AppStatus when '2' then N'confirm' when '4' then N'reject' end`
        //   ⇒ mã khác (1 = mới tạo, 3 = tiếp nhận) cho `Status = NULL` **gửi thẳng sang hãng**.
        //   ⚪ **Kiểm tra âm tính**: nơi gọi duy nhất truyền `string.Format("'{0}','{1}'", "2", "4")` ⇒ mệnh đề
        //     `where ro.AppStatus in ('2','4')` chặn trước, nên **hiện không lộ**.
        //   ⚠️ Nhưng hai chữ số `"2"`/`"4"` ở nơi gọi là **gõ tay**, và `case` trong SQL cũng **gõ tay** ⇒ **hai bản
        //     sao của cùng một quy ước, không lớp hằng nào giữ**. Thêm một mã vào `where` mà quên sửa `case` là
        //     hãng nhận `Status: null`. (Đối lập: #584 ít nhất còn dùng `Constants.Ser_RO_Stage.*`.)
        // 🔴 **`inner join Ser_Mst_TradeMark tm` CHỈ ĐỂ LỌC, KHÔNG CHỌN CỘT NÀO** — kèm `and ro.DealerCode = tm.DealerCode`
        //   ⇒ lịch hẹn của hãng xe **chưa khai ở đại lý đó** thì `DataTable` **rỗng** ⇒ **không đẩy, không lỗi, không**
        //   **log** (khối log nằm bên trong nhánh có dòng — cùng cơ chế câm đã ghi ở #583).
        //   Đây là **lần thứ hai** gặp đúng join này làm mất dữ liệu: lần đầu ở đường ĐỌC (#563), nay ở đường **ĐẨY**.
        // 🔴 **CÙNG MỘT TRƯỜNG, HAI GÓI CẮT KHÁC NHAU**: ở gói RO (#583) `CusRequest` bị `Convert(nvarchar, …, 30)`
        //   ⇒ **cắt 30**; ở gói lịch hẹn này `ro.CusRequest CusRequest` **để nguyên**. Tương tự `car.PlateNo` và
        //   `ro.AppDateTimeFrom` cũng không bị bọc `Convert`. ⇒ Hãng nhận **cùng một loại nội dung** với **hai độ dài**
        //   tuỳ nó đến từ lệnh sửa chữa hay từ lịch hẹn.
        // ⚠️ `'' CustomerNote` — hằng **chuỗi rỗng** (lặp lại `DeletionTime`/`DeletionStatus` của #583).
        // ⚠️ `left join Sys_User` **bị comment**, thay bằng `left join Ser_Engineer se on ro.CVDVCode = se.EngineerNo`
        //   — so **mã cố vấn dịch vụ** với **mã kỹ thuật viên** (đã ghi ở #563), nhưng ở đây **có** nối thêm
        //   `DealerCode` nên ít nhất không nở dòng.
        // ⚠️ Bake toàn bộ (`'@strAppId'`, `in (@strStatus)` không bọc nháy) — y hệt #583.
        app.MapGet("/api/hyundaime/app-payload/{appNo}", async (string appNo, AppDbContext db, ITenantContext t,
            string? statusList) =>
        {
            var no = appNo.Trim().ToUpperInvariant();
            var ap = await db.ServiceAppointments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppNo == no);
            if (ap is null) return Results.NotFound(new { appNo = no });

            // Nơi gọi duy nhất của nguồn truyền cứng '2','4'.
            var wanted = (statusList ?? "2|4").Split((char)124, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().Trim((char)39)).Where(x => x.Length > 0).ToList();
            if (!wanted.Contains(ap.AppStatus))
                return Results.Ok(new
                {
                    pushed = false, appNo = no, appStatus = ap.AppStatus,
                    reason = "Trang thai ngoai danh sach => DataTable rong => bo qua im lang, khong log.",
                });

            // case chỉ có hai nhánh, KHÔNG có else.
            string? StatusWord(string st) => st switch { "2" => "confirm", "4" => "reject", _ => null };
            var statusWord = StatusWord(ap.AppStatus);

            var car = ap.Vin == null ? null : await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.FrameNo == ap.Vin);
            var cus = ap.CusID == null ? null : await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CusCode == ap.CusID);
            var mdl = car?.ModelCode == null ? null : await db.ServiceModels.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.ModelCode == car.ModelCode);
            var eng = ap.CVDVCode == null ? null : await db.ServiceEngineers.FirstOrDefaultAsync(e => e.OrgId == t.OrgId && e.EngineerNo == ap.CVDVCode);

            // inner join ser_Customer / ser_car / Ser_Mst_TradeMark ở nguồn ⇒ thiếu bất kỳ cái nào là KHÔNG đẩy.
            var tradeMarkKnown = car?.TradeMark != null;
            var droppedByInnerJoins = cus is null || car is null || !tradeMarkKnown;

            var payload = new
            {
                CustomerCode = ap.CusID, CustomerName = cus?.CusName,
                CustomerMobile = cus?.Mobile ?? ap.Mobile, CustomerIDCardNo = cus?.IDCardNo,
                PlateNo = ap.PlateNo,                       // nguồn KHÔNG bọc Convert ⇒ không cắt
                VIN = ap.Vin, TradeMarkCode = car?.TradeMark,
                ModelCode = car?.ModelCode, ModelName = mdl?.ModelName,
                AppDateTime = ap.AppDateTimeFrom, AppTime = ap.AppTimeFrom,
                ap.CusRequest,                              // KHÔNG cắt — khác gói RO (#583) vốn cắt 30
                ap.DealerCode, AppCode = ap.Id, ap.AppNo,
                CVDVName = eng?.EngineerName,
                CreateDateTime = ap.CreatedAt, LogLUDTime = ap.CreatedAt,
                CustomerNote = "",                          // hằng chuỗi rỗng, đúng nguồn
                Status = statusWord,
            };

            return Results.Ok(new
            {
                pushed = !droppedByInnerJoins, payload,
                droppedByInnerJoins, tradeMarkKnown,
                statusCaseHasNoElse = "case chi co 2 -> confirm va 4 -> reject; ma khac cho Status = NULL gui sang hang",
                statusWordIsNull = statusWord is null,
                onlyCallerPassesLiteralTwoAndFour = "ZTemp.cs:19060 truyen string.Format(quote2,quote4) — go tay, khong dung lop hang",
                conventionDuplicatedInTwoPlaces = "danh sach ma o WHERE va nhanh case la hai ban sao go tay; them ma vao WHERE ma quen sua case => hang nhan Status null",
                tradeMarkJoinOnlyFilters = "inner join Ser_Mst_TradeMark khong chon cot nao, chi de loc — lan thu hai gap join nay lam mat du lieu (lan dau #563, o duong DOC)",
                sameFieldTruncatedDifferentlyAcrossPayloads = "CusRequest: goi RO (#583) cat 30; goi lich hen de nguyen",
                emptyStringConstants = new[] { "CustomerNote" },
                engineerJoinedByCvdvCode = "left join Ser_Engineer on CVDVCode = EngineerNo (co noi them DealerCode nen khong no dong)",
                everythingBakedNoRuntimeParams = new[] { "@strAppId", "@strStatus" },
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #584 HAI HÀM **TRÙNG TÊN** `PushDataROToHyundaiMe` — QUÁ TẢI KHÁC ĐÚNG MỘT THAM SỐ =====
        // DIFF hai vùng `:17-157` và `:158-288` (luật #414) cho ra **đúng ba** khác biệt:
        //     `private void PushDataROToHyundaiMe(string strROID, string strStatus, string strCavityID)`   ← 3 tham số
        //     `private void PushDataROToHyundaiMe(string strROID, string strCavityID)`                     ← **2** tham số
        //   · bản 3 tham số có `and ro.Status in (@strStatus)` và dòng thay `, "@strStatus", strStatus`;
        //   · bản 2 tham số **không có** hai dòng đó — tức **KHÔNG lọc trạng thái**, đẩy **bất kể lệnh đang ở đâu**.
        //   Ngoài ra **giống nhau từng ký tự**.
        // 🔴🔴 ⇒ **Số đối số ở nơi gọi quyết định có lọc trạng thái hay không, và trình biên dịch chọn im lặng.**
        //   Đây là dạng "sinh đôi" khó thấy nhất từ trước tới nay: **cùng tên, cùng file** — grep theo tên hàm cho
        //   ra **một** kết quả tưởng là một hàm. Chỉ khi DIFF hai vùng mới lộ.
        //   Đếm nơi gọi thật: **hai** chỗ gọi bản 2 tham số (`AssignmentOfWork.cs:889` và `:1495`), còn lại (`:1491`,
        //   `Service.RO.cs:5127`, `Service01.cs:8267/9759/11230`, `ZTemp.cs:12254/13956/14955`) gọi bản 3 tham số.
        //   ⇒ Cùng một nghiệp vụ "giao việc", hai nhánh code đẩy sang hãng theo **hai luật khác nhau**.
        //
        // 🔴🔴 **HẰNG ≠ GIÁ TRỊ — HAI LỚP HẰNG CÙNG TÊN THÀNH VIÊN, MỘT LỚP CHỨA HAI MÃ TRONG MỘT CHUỖI**:
        //     `Constants.**Ser_RO_Stage**.Repaired      = "RPRD"`        (`Const.Main.cs:182`)
        //     `Constants.**Ser_RO_Stage4Search**.Repaired = "**RPRD,PAID**"` (`Const.Main.cs:192`)
        //   Nơi gọi viết `string.Format("'{0}'", Constants.Ser_RO_Stage.Repaired)` ⇒ `'RPRD'` — **đúng**.
        //   ⚠️ Nhưng nếu ai đó "sửa cho đúng nghiệp vụ" thành lớp `Ser_RO_Stage4Search` thì chuỗi thành `'RPRD,PAID'`
        //     — **một literal chứa dấu phẩy nằm TRONG một cặp nháy** ⇒ `in ('RPRD,PAID')` **không khớp gì cả**,
        //     không phải hai giá trị. Kết hợp đúng hai bẫy đã ghi: **bake chuỗi** (#583) + **hằng ≠ giá trị**.
        //   📌 Giá trị đầy đủ của `Ser_RO_Stage` (chép nguyên): `CRE` Lập báo giá · `PRT` In báo giá · `W4P` Đợi phụ
        //     tùng · `HPA` Đã có phụ tùng · `HRO` Lập lệnh sửa chữa · `REJ` Hủy · `INGA` Vào sửa chữa · `CEND` Kiểm
        //     tra cuối cùng · `RPRD` Sửa xong · `PAID` Đã thanh toán · `FNS` Đã hoàn thành · `NORE` Chưa dùng.
        //     Và `Ser_RO_Stage4Search` gom nhóm: `CRE,PRT,HRO` Chờ sửa · `INGA` Đang sửa · `RPRD,PAID` Sửa xong ·
        //     `FNS` Đã giao xe · `W4P,HPA,NORE` **Hủy, Hẹn lại** ← nhóm này đúng bằng ba nhánh **bị comment** ở #564.
        //
        // ===== 🔴🔴 #583 GÓI DỮ LIỆU ĐẨY SANG HYUNDAI ME (`PushDataROToHyundaiMe`, `PushToHyundaiMe.cs:17`) =====
        // Đây là **hàng đẩy ra ngoài hệ** (API của hãng), không phải màn tra cứu ⇒ mọi lỗi ở đây đi thẳng sang đối tác.
        // Luồng: `BizCarSv.AssignmentOfWork.cs` gọi `PushDataROToHyundaiMe(strROID, strStatus, strCavityID)` →
        //   dựng `DataTable` → `qworker` (hàng đợi nền) → `HyundaiMeService.WA_OSHyundaiMe_PushRO`.
        //
        // 🔴🔴 **CỘT `LogLUDateTime` ĐƯỢC CHỌN HAI LẦN, GIỐNG HỆT NHAU**:
        //     `, Convert(nvarchar, ro.LogLUDateTime, 120) LogLUDateTime`
        //     `, Convert(nvarchar, ro.LogLUDateTime, 120) LogLUDateTime`   ← **lặp nguyên văn dòng trên**
        //   ⇒ ADO.NET tự đổi tên cột thứ hai thành `LogLUDateTime1`, và gói đẩy sang hãng mang **một cột thừa**.
        //   Cùng họ #564 (hai cột trùng tên `RONo`) nhưng ở đó hai cột **khác giá trị**; ở đây là **bản sao y**.
        // 🔴🔴 **TOÀN BỘ THAM SỐ BỊ BAKE, KHÔNG CÓ THAM SỐ RUNTIME NÀO**:
        //     `and ro.ROID = '@strROID'` · `and t.CavityID = '@strCavityID'` · `'@strCavityNo' Slot`
        //     `and ro.Status in (**@strStatus**)`   ← **KHÔNG bọc nháy**
        //   ⇒ Vế `in (…)` buộc **nơi gọi phải tự tạo chuỗi đã có nháy** (`'CRE','PRT'`). Một hợp đồng **ngầm** giữa
        //     hai file: đổi cách nơi gọi ghép chuỗi là câu SQL **hỏng hoặc lọc sai**, không có gì cảnh báo.
        //     Và mọi giá trị đều **dán thẳng** ⇒ bề mặt chèn SQL trên đường **đẩy ra ngoài**.
        // 🔴 **BẢNG MÃ TRẠNG THÁI KHÁC VỚI #564 — CÙNG NGHIỆP VỤ, KHÁC NHÃN**:
        //     ở đây **CÓ** `when ro.Status in ('REJ') then N'Lệnh hủy'`;
        //     ở `HTCMobileTVO_GetSerRoService` (#564) nhánh `REJ` **không có**, và cả hai đều **thiếu `PAID`**
        //     (cùng một dòng comment *"Issue 981"*).
        //   ⇒ Ba nơi cùng dịch một mã trạng thái ra **ba tập nhãn khác nhau**: app TVO, gói đẩy Hyundai Me, và màn nội
        //     bộ. Khách nhìn app hãng và nhân viên nhìn màn nội bộ có thể đọc **hai chữ khác nhau cho cùng một xe**.
        // 🔴 **HAI `inner join` KHÔNG NỐI ĐẠI LÝ**: `Ser_Customer` (chỉ `CusID`) và `Ser_Car` (`carID` + `CusID`).
        //   Lệnh nào không khớp được khách/xe ⇒ `DataTable` **rỗng** ⇒ khối đẩy bị bỏ qua ⇒ **không đẩy, không lỗi,
        //   không log** (khối ghi log chỉ chạy **bên trong** nhánh có dòng).
        // 🔴 `Convert(nvarchar, …, 30)` khắp nơi ⇒ **cắt 30 ký tự** (bẫy style ≠ độ dài, #561) — kể cả `CusRequest`
        //   (yêu cầu của khách) và `CustomerName`. Dữ liệu **cụt** được gửi sang hệ của hãng.
        // ⚠️ `'' DeletionTime` / `'' DeletionStatus` — hằng **chuỗi rỗng**, không phải NULL ⇒ phía nhận không phân
        //   biệt được *"chưa có"* với *"rỗng"*.
        // ⚠️ `left join Ser_Cavity` **bị comment**; thay vào đó một truy vấn **riêng** lấy `CavityNo` rồi **bake** vào
        //   chuỗi làm cột `Slot` ⇒ hai lần round-trip DB cho một cột, và giá trị đi qua đường chuỗi.
        // ⚠️ Đọc bằng `_dbDealer` nhưng `Ser_MST_Model` và `Sys_User` lấy từ `[CommonCenter]` — lại là **đa nguồn**
        //   trong một câu (đã ghi ở #560/#567).
        // 📌 MiniHTC không gọi API hãng; endpoint dưới **dựng đúng gói dữ liệu** để đối chiếu, và nêu mọi cờ trên.
        app.MapGet("/api/hyundaime/ro-payload/{roNo}", async (string roNo, AppDbContext db, ITenantContext t,
            string? statusList, string? cavityNo) =>
        {
            var no = roNo.Trim().ToUpperInvariant();
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (ro is null) return Results.NotFound(new { roNo = no });

            // Nguồn: and ro.Status in (@strStatus) — chuỗi do NƠI GỌI tự ghép, đã mang sẵn dấu nháy.
            var wanted = (statusList ?? "").Split((char)124, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().Trim((char)39)).Where(x => x.Length > 0).ToList();
            var statusMatched = wanted.Count == 0 || wanted.Contains(ro.Status);
            if (!statusMatched)
                return Results.Ok(new
                {
                    pushed = false, roNo = no, status = ro.Status,
                    reason = "Trang thai khong nam trong danh sach => nguon tra DataTable rong va BO QUA im lang.",
                    sourceSkipsSilently = "khoi ghi log nam BEN TRONG nhanh co dong nen khong day cung khong log",
                });

            var car = ro.Vin == null ? null : await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.FrameNo == ro.Vin);
            var cus = ro.CusID == null ? null : await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CusCode == ro.CusID);
            var mdl = car?.ModelCode == null ? null : await db.ServiceModels.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.ModelCode == car.ModelCode);

            // inner join Ser_Customer / Ser_Car ở nguồn ⇒ thiếu một trong hai là KHÔNG đẩy.
            var droppedByInnerJoins = cus is null || car is null;

            // #1213 SUA BUG THAT: cung loi nhu DmsWroStatusLabel — ham nay nhan RepairOrder.Status (chuoi tieng
            // Anh Mini luu), khong phai ma nguon tho, cac case cu khong bao gio khop.
            string StatusName(string st) => st switch
            {
                "Created" or "PrintedQuote" or "HasRO" => "Chờ sửa",
                "InGarage" => "Đang sửa",
                "Repaired" => "Sửa xong",
                "CheckEnd" => "Kiểm tra cuối cùng",
                "Finished" => "Đã giao xe",
                "Rejected" => "Lệnh hủy",          // nhánh NÀY có ở gói Hyundai Me, KHÔNG có ở #564
                _ => "Không xác định",        // Paid vẫn thiếu ở cả hai (Issue 981)
            };

            var payload = new
            {
                CustomerCode = ro.CusID, CustomerName = cus?.CusName,      // KHÔNG cắt 30 như nguồn
                CustomerMobile = cus?.Mobile, CustomerIDCardNo = cus?.IDCardNo,
                PlateNo = ro.LicensePlate, VIN = ro.Vin,
                TradeMarkCode = car?.TradeMark, ModelCode = car?.ModelCode, ModelName = mdl?.ModelName,
                CheckInDateTime = ro.CheckInDate, ActualDeliveryDateTime = ro.ActualDeliveryDate,
                PlanedDeliveryDateTime = ro.PlanedDeliveryDate,
                StatusCode = ro.Status, StatusName = StatusName(ro.Status),
                ro.FlagPause, RONo = ro.RONo, ro.CusRequest, ro.DealerCode, KM = ro.Km,
                Creator = ro.Creator,
                CreateDateTime = ro.CreatedAt, ro.LogLUDateTime,
                DeletionTime = "", DeletionStatus = "",   // đúng nguồn: hằng CHUỖI RỖNG, không phải NULL
                Slot = cavityNo,
            };

            return Results.Ok(new
            {
                pushed = !droppedByInnerJoins, payload,
                droppedByInnerJoins,
                duplicateColumnSelectedTwice = "LogLUDateTime duoc chon HAI LAN giong het nhau => ADO.NET doi cot thu hai thanh LogLUDateTime1, goi day mang mot cot thua",
                everythingBakedNoRuntimeParams = new[] { "@strROID", "@strCavityID", "@strCavityNo", "@strStatus" },
                statusInClauseNotQuoted = "and ro.Status in (@strStatus) — noi goi phai tu tao chuoi da co nhay; hop dong NGAM giua hai file",
                statusLabelsDifferFromTvoVariant = "goi Hyundai Me CO nhanh REJ; #564 thi khong; ca hai deu thieu PAID (Issue 981)",
                innerJoinsWithoutDealerScope = "Ser_Customer chi noi CusID; Ser_Car noi carID + CusID",
                sourceTruncatesStringsAt30 = "Convert(nvarchar, x, 30) — ke ca CusRequest va CustomerName, du lieu CUT gui sang he cua hang",
                deletionFieldsAreEmptyStringsNotNull = true,
                cavityFetchedBySeparateQueryThenBaked = "left join Ser_Cavity bi comment; truy van rieng lay CavityNo roi dan vao chuoi lam cot Slot",
                multipleDataSourcesInOneQuery = "doc bang _dbDealer nhung Ser_MST_Model va Sys_User lay tu [CommonCenter]",
                // ===== #584 =====
                twoOverloadsSameName = "PushDataROToHyundaiMe co ban 3 tham so (LOC trang thai) va ban 2 tham so (KHONG loc) — cung ten cung file, trinh bien dich chon im lang theo so doi so",
                callersOfTwoArgOverload = new[] { "AssignmentOfWork.cs:889", "AssignmentOfWork.cs:1495" },
                statusFilterAppliedHere = wanted.Count > 0,
                constantValuesSerRoStage = "CRE/PRT/W4P/HPA/HRO/REJ/INGA/CEND/RPRD/PAID/FNS/NORE",
                twoConstantClassesSameMemberName = "Ser_RO_Stage.Repaired = RPRD nhung Ser_RO_Stage4Search.Repaired = RPRD,PAID",
                bakedInClauseWouldBreakWithGroupedConstant = "neu dung hang nhom thi in (RPRD,PAID) trong MOT cap nhay => literal co dau phay, khong khop gi ca",
                cancelGroupMatchesCommentedBranches = "Ser_RO_Stage4Search.Cancel = W4P,HPA,NORE dung bang ba nhanh bi comment o #564",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #582 BIÊN BẢN NHẬP KHO IN GIẤY (`Blt_SerStockInPaperRpt`, `Bulletin.cs:23`) =====
        // Hàm nằm **nhầm file** (`BizCarSv.Bulletin.cs`) dù không liên quan bản tin — tra theo tên bảng nguồn
        //   (`Ser_Inv_StockIn`) mới thấy; tìm theo "file nào chứa nghiệp vụ kho" thì trượt.
        //
        // 🔴🔴 **HAI `INNER JOIN` SANG DANH MỤC, ĐỀU KÈM RÀNG BUỘC ĐẠI LÝ — TRÊN MỘT CHỨNG TỪ IN**:
        //     đầu phiếu: `INNER JOIN Ser_MST_Supplier su ON si.SupplierID = su.SupplierID **AND si.DealerCode = su.DealerCode**`
        //     chi tiết:  `INNER JOIN Ser_Mst_Part p ON sid.PartID = p.PartID **AND sid.DealerCode = p.DealerCode**`
        //   ⇒ (a) Nhà cung cấp **chưa khai ở đại lý đó** ⇒ **cả phiếu biến mất** khỏi biên bản.
        //     (b) Phụ tùng chưa khai ở đại lý ⇒ **dòng chi tiết rơi** trong khi **đầu phiếu vẫn in** ⇒ tờ giấy có
        //         phiếu nhưng **thiếu dòng hàng**, và **tổng tiền in ra thiếu** mà không một dòng cảnh báo nào.
        //   Cùng họ #567 (biểu mẫu in): sai ở đây không chỉ là số liệu lệch mà là **chứng từ giấy sai**.
        //   📌 Port dùng `left join` để **giữ dòng**, và **đếm** số dòng nguồn sẽ làm rơi (`droppedBy…`).
        // 🔴 **`LEFT JOIN Ser_Mst_Location l ON sid.ActualLocationID = l.LocationID` — THIẾU VẾ ĐẠI LÝ**, trong khi
        //   **cả hai** join phía trên đều có `AND … DealerCode = …` ⇒ mã vị trí trùng nhau giữa hai đại lý là
        //   **nở dòng chi tiết** (đúng dạng đã gặp ở `sys_user` #563 và `ser_customer` #572).
        // 🔴 **`#region // Check` HOÀN TOÀN RỖNG** (trích theo #403) — cộng với hai bộ lọc dùng `BuildClause` **không**
        //   **toán tử** (`si.DealerCode`, `si.StockInNo`): client gửi giá trị trần ⇒ **bỏ im lặng** ⇒ biên bản in
        //   **toàn bộ phiếu nhập của mọi đại lý**. Đây là **lần thứ hai** gặp cặp "báo cáo in + guard rỗng + `BuildClause`
        //   thiếu toán tử" (lần đầu #567) ⇒ không phải cá biệt.
        // 🔴 **BA CỘT TIỀN ĐỘC LẬP, KHÔNG CỘT NÀO GỒM THUẾ**:
        //     `Cost = ISNULL(sid.Price,0)`
        //     `TotalPrice = ISNULL(sid.Price,0) * ISNULL(sid.Quantity,0)`
        //     `VAT = ISNULL(sid.VAT,0) * Price * Quantity * **0.01**`
        //   ⇒ `TotalPrice` là tiền **trước thuế**; muốn tổng phải tự cộng `TotalPrice + VAT`. **Không có phép làm
        //     tròn nào** (#408) ⇒ số lẻ đi thẳng ra giấy. Port trả **cả ba** cột **và** tổng đã cộng, ghi rõ.
        // ⚠️ Bảng chi tiết chỉ được sinh khi `strIsGetDetail` bằng `TConst.Flag.Active`; ngược lại cờ được thay bằng
        //   chuỗi `"-- Nothing."` ⇒ kết quả **chỉ có hai bảng**. Chỗ gọi phải tự biết mà không đọc `Tables[2]`.
        // ⚠️ `SELECT si.*` ⇒ hợp đồng không xác định (lặp lại #564/#572).
        app.MapGet("/api/stockins/paper-report", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? stockInNo, bool? withDetail) =>
        {
            // Nguồn KHÔNG chặn tham số rỗng (#region Check rỗng) ⇒ in cả hệ. Port bắt buộc một trong hai.
            if (string.IsNullOrWhiteSpace(dealerCode) && string.IsNullOrWhiteSpace(stockInNo))
                return Results.BadRequest(new
                {
                    error = "Can dealerCode hoac stockInNo — nguon khong chan nen in toan bo phieu nhap moi dai ly.",
                    sourceCheckRegionIsEmpty = true,
                });

            var hq = db.ServiceStockIns.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) hq = hq.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(stockInNo)) hq = hq.Where(x => x.StockInNo == stockInNo!.Trim());
            var heads = await hq.OrderBy(x => x.StockInNo).AsNoTracking().ToListAsync();
            if (heads.Count == 0) return Results.NotFound(new { error = "Khong co phieu nhap nao khop." });

            var supCodes = heads.Select(x => x.SupplierCode).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var sups = await db.SerMstSuppliers.Where(x => x.OrgId == t.OrgId && supCodes.Contains(x.SupplierCode)).AsNoTracking().ToListAsync();
            // INNER JOIN danh mục NCC kèm DealerCode ⇒ nguồn làm RƠI CẢ PHIẾU.
            var droppedHeadsBySupplierJoin = heads.Count(h => h.SupplierCode == null
                || !sups.Any(sp => sp.SupplierCode == h.SupplierCode));

            var ids = heads.Select(h => h.Id).ToList();
            var lines = withDetail == true
                ? await db.ServiceStockInLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.ServiceStockInId)).AsNoTracking().ToListAsync()
                : new List<ServiceStockInLine>();

            var items = heads.Select(h =>
            {
                var sp = h.SupplierCode == null ? null : sups.FirstOrDefault(x => x.SupplierCode == h.SupplierCode);
                var det = lines.Where(l => l.ServiceStockInId == h.Id).Select(l => new
                {
                    l.PartCode, l.PartName, l.Quantity, l.ActualLocationCode,
                    cost = l.Price,
                    totalPrice = l.Price * l.Quantity,                      // TRƯỚC thuế, đúng nguồn
                    vat = l.Vat * l.Price * l.Quantity * 0.01m,             // nguồn nhân 0.01, không làm tròn
                    totalWithVat = l.Price * l.Quantity * (1m + l.Vat * 0.01m),   // port cộng sẵn — nguồn KHÔNG có
                }).ToList();
                return new
                {
                    h.StockInNo, h.DealerCode, h.StockInDate, h.Status, h.TotalAmount,
                    supplierCode = h.SupplierCode,
                    supplierName = sp?.SupplierName, supplierAddress = sp?.Address,
                    supplierMissingInCatalog = sp is null,
                    detailCount = det.Count, detail = det,
                    detailSubTotal = det.Sum(x => x.totalPrice),
                    detailVat = det.Sum(x => x.vat),
                    detailTotal = det.Sum(x => x.totalWithVat),
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items, withDetail = withDetail == true,
                sourceInnerJoinsDropRows = "Ser_MST_Supplier (roi CA PHIEU) va Ser_Mst_Part (roi DONG CHI TIET) deu inner join kem AND DealerCode",
                droppedHeadsBySupplierJoin,
                detailLinesMayVanishSilently = "dong chi tiet roi ma dau phieu van in => to giay thieu dong hang, tong tien thieu, khong canh bao",
                locationJoinMissingDealerScope = "LEFT JOIN Ser_Mst_Location chi noi LocationID, khong noi DealerCode => no dong",
                twoFiltersWithoutOperator = new[] { "si.DealerCode", "si.StockInNo" },
                checkRegionIsEmptyInSource = true,
                threeMoneyColumnsNoneIncludeVat = "Cost = Price; TotalPrice = Price*Quantity (TRUOC thue); VAT = VAT*Price*Quantity*0.01",
                noRoundingAnywhereInSource = "khong co Math.Round/Convert => so le di thang ra giay",
                detailTableOmittedWhenFlagOff = "zzzzClauseSelect_Inv_StockInDetail bi thay bang chuoi -- Nothing. => ket qua chi co HAI bang",
                functionLivesInUnrelatedFile = "Blt_SerStockInPaperRpt nam trong BizCarSv.Bulletin.cs du la nghiep vu kho",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #581 TRA BẢN TIN THEO VIN — **HAI WS GỌI HAI BẢN, ĐỌC HAI DB KHÁC NHAU** =====
        // Nguồn có **năm** bản cùng tên gốc `Blt_Bulletin_Get_byVin` (`:2987` trần · `_New20180625` `:3155` ·
        //   `_New20191104` `:3367` · `_New20210618` `:3585` · `_New20221114` `:3796`). Hai bản **đang sống**:
        //     `HTCWSCarSv**Tab**/WSCarSvTab.asmx.cs:6169`  → `Blt_Bulletin_Get_byVin_**New20191104**`
        //     `HTCWSCarSv/WSCarSv.asmx.cs:26446`          → `Blt_Bulletin_Get_byVin_**New20221114**`
        //   ⚠️ **Cả năm bản đều đặt `strFunctionName = "Blt_Bulletin_Get_byVin"`** (không hậu tố) ⇒ log không phân
        //     biệt được bản nào chạy — đúng bẫy đã ghi ở #562, nay gặp ở quy mô **năm** bản.
        //
        // 📐 DIFF hai bản đang sống (luật #414):
        // 🔴🔴 **KHÁC NGUỒN DỮ LIỆU, KHÔNG PHẢI KHÁC LOGIC**: bản Tab đọc bảng **tại chỗ**
        //     `inner join Btl_Bulletin_VIN bv` · `inner join Btl_Bulletin bb`
        //   còn bản Main đọc **cross-DB** cho **mọi** bảng:
        //     `inner join [@strDBName_CommonCenter].[dbo].Btl_Bulletin_VIN bv`
        //     `inner join [@strDBName_CommonCenter].[dbo].Btl_Bulletin bb`
        //     `inner join [@strDBName_CommonCenter].[dbo].Btl_BulletinDtl bdtl`
        //   ⇒ **Máy tính bảng ngoài xưởng và web nội bộ đọc hai DB khác nhau** cho cùng một câu hỏi "xe này có bản
        //     tin nào?". Ghép với #577 (bản sao WH **không có** nội dung tệp) và #580 (chỉ hàm SỬA mới ghi VIN):
        //     hai kênh có thể trả **hai danh sách khác nhau**, và kênh đọc DB kho còn **mất file đính kèm**.
        // 🔴 Bản Main (mới hơn) **thêm** bộ lọc `strDateExpiredConditionList` và cột `bb.DateExpired` ⇒ bản Tab
        //   **không lọc được theo hạn**: máy tính bảng thấy cả bản tin **đã hết hạn**, web thì lọc được.
        // ⚪ Kiểm tra âm tính (luật #410): `BuildClause("and", "**b**.DateExpired", …)` dùng alias `b` — soi lại câu
        //   thì bảng gốc đúng là `… .Btl_Bulletin **b**` và cờ được chèn **trong chính câu đó** ⇒ **alias khớp**,
        //   không phải lọc nhầm bảng. (Alias `bb` ở các câu sau là bảng khác, không dính bộ lọc này.)
        // ⚠️ Bản Tab còn dùng **thế hệ log cũ** (`_log.WriteLogAsync` + `nTidSeq`), bản Main dùng `ProcessBizReq` —
        //   lại một ca "kiểu cũ mà vẫn sống" (đã ghi ở #579).
        // ===== 🔴🔴🔴 #853 PARITY: `Blt_Bulletin_Get*` — **CHÍN** HÀM, **BỐN** CỔNG VÀO, **BỐN** HÀNH VI =====
        // Mini đã có `/api/bulletins/by-vin` ⇒ **vòng parity, KHÔNG tăng bộ đếm màn**.
        // `BizCarSv.Bulletin.cs` có **chín** hàm `Blt_Bulletin_Get*`. Grep `_biz.Blt_Bulletin_Get` ở **mọi** vỏ bọc
        // (luật #333) cho bảng định tuyến **thật**:
        //   `HTCWSCarSv/WSCarSv.asmx.cs` (bản hiện hành) → `_20210224` · `_byVin_**New20210618**` · `_OnlyByBulletinID`
        //   `HTCWSCarSv/WSCarSv.asmx.**20210208**.cs` và `.**20210412**.cs` → bản **thường** · `_byVin_**New20180625**`
        //   `HTCWSCarSvTab/WSCarSvTab.asmx.cs` (+ `.20210412`) → **chỉ** `_byVin_**New20191104**`
        //   `TERP.WSCarSv/App_Code/WSCarSv.cs` → bản **thường** · `_byVin` **thường**
        //   ⇒ **Bốn** biến thể `byVin` cùng sống, mỗi cổng vào một bản. Và **hai** hàm **KHÔNG vỏ bọc nào gọi**:
        //     `Blt_Bulletin_Get_**New20191104**` (`:2715` md5 `f015024a`) · `Blt_Bulletin_Get_byVin_**ForTab**`
        //     (`:3891` md5 `9cb39738`) ⇒ **CHẾT**, dù tên `ForTab` gợi ý nó mới là bản cho máy tính bảng.
        //   **3B**: `_New20180625` `60c01c50` · `_New20191104` `c68b6f05` · `_New20210618` `41432aca` — **KHỚP** máy 150;
        //     `_20210224` lệch (`5211a76a` vs `07669279`) ⇒ còn nợ diff, **chưa kết luận**.
        //
        // 🔴🔴🔴 **MÁY TÍNH BẢNG VÀ WEB ĐỌC HAI KHO DỮ LIỆU KHÁC NHAU**
        //   `_byVin_New20191104` (tablet): `from **Btl_Bulletin** b … inner join **Btl_Bulletin_VIN** bv` — bảng **cục bộ**.
        //   `_byVin_New20210618` (web)   : `from **[@strDBName_CommonCenter].[dbo].Btl_Bulletin** b …` — **DB trung tâm**
        //     (`_strConfig_DBName_Main` được bơm vào qua `Replace`).
        //   ⇒ Cùng một VIN, cùng một API, **hai nguồn sự thật**. Bản tin phát ở trung tâm mà chưa đồng bộ xuống DB
        //     cục bộ thì **máy tính bảng không thấy**; ngược lại bản tin cũ còn sót ở cục bộ thì tablet **vẫn thấy**.
        //
        // 🔴🔴 **SỐ BẢNG TRẢ VỀ KHÁC NHAU**: bản `_New20210618` có thêm hẳn một câu `----: Btl_BulletinDtl` và
        //   `dsGetData.Tables[**2**].TableName = "Btl_BulletinDtl";` ⇒ web nhận **ba** bảng, tablet nhận **hai**.
        //   ⇒ Client tablet **không bao giờ nhận chi tiết bản tin** — không phải vì quyền, mà vì **gọi nhầm thế hệ**.
        //
        // 🔴🔴 **CỘT `DateExpired` MẤT RỒI QUAY LẠI**: có ở `_New20180625`, **biến mất** ở `_New20191104`,
        //   **quay lại** ở `_New20210618` (`, bb.DateExpired`).
        //   ⇒ Máy tính bảng **không có hạn bản tin** ⇒ không lọc/hiển thị được bản tin đã hết hạn.
        //   ⇒ Đây là bằng chứng rõ nhất cho luật #333: **thứ tự thời gian của hậu tố KHÔNG phải thứ tự tiến hoá**
        //     — bản giữa **thụt lùi** so với bản trước nó.
        //
        // 🔴🔴🔴 **DANH SÁCH CỘT LẶP TRONG CÙNG MỘT `SELECT`** (`_New20191104`, bản **tablet đang chạy**):
        //     `select bb.BulletinID, bb.CreateDate, bb.FileNameAttachment, bb.IsActive, bb.Remark,`
        //     `       bb.LogLUDateTime, bb.LogLUBy, bb.UserCreate, bb.**BulletinID**, bb.**CreateDate**, bb.CreatedBy`
        //   ⇒ `BulletinID` và `CreateDate` **xuất hiện HAI LẦN**. ADO.NET không lỗi, nó **tự đổi tên** cột thứ hai
        //     thành `BulletinID1` / `CreateDate1` ⇒ client đọc theo tên cột nhận thêm hai cột rác, và bất kỳ vòng lặp
        //     `foreach (DataColumn …)` nào cũng đếm thừa.
        //
        // ⚪ **`RollbackSafety(_dbMain)` Ở LỐI RA THÀNH CÔNG CỦA BẢN MỚI LÀ ĐÚNG, KHÔNG PHẢI BỆNH #710**
        //   `_New20191104` dùng `CommitSafety(_dbMain)`; `_New20210618` đổi thành `RollbackSafety(_dbMain)`.
        //   Đây là hàm **chỉ đọc** ⇒ rollback để **nhả khoá sớm** là đúng (đã ghi ở ghi chú `positiveRollbackOnSuccessIsCorrectHere`).
        //   ⇒ Ghi lại như **một cải tiến thật** của thế hệ mới, đừng đếm nhầm thành lỗi.
        // ⚪ **HAI THẾ HỆ KHUÔN HẠ TẦNG**: `_New20191104` tự gọi `_log.WriteLogAsync(…)` + `myUtils_ValidateId(…)`;
        //   `_New20210618` dùng `ProcessBizReq(…)` / `ProcessBizReturn(…)`. Cùng việc, hai cách — không phải lỗi,
        //   nhưng giải thích vì sao `Raise`/`SaveData` đếm khác nhau giữa các thế hệ.
        // 📌 Mini: `/api/bulletins/by-vin` đã có ⇒ vòng này **chỉ ghi cờ**; thêm endpoint tra cứu định tuyến bốn cổng.
        // ===== 🔴🔴🔴 #854 MÀN MỚI: GẮN LỊCH HẸN VÀO PHIẾU SỬA CHỮA — `Ser_RO_UpdateAppId` =====
        // `BizCarSv.Appointment.cs:1955-2085` md5 `35f225c2` (131 dòng), LIVE (**4** vỏ bọc). **3B**: **KHỚP** máy 150.
        // Mini có cột `RepairOrder.AppId` (#271) nhưng **không endpoint nào ghi nó** ⇒ màn mới.
        //
        // 🔴🔴🔴 **`Rows[0]` TRẦN, VÀ TOÀN HÀM KHÔNG MỘT `Raise`**
        //   `dt_Ser_RO = GetTableContents(_dbDealer, "Ser_RO", "top 1 *", "", "ROID","=",strROID);`
        //   `dt_Ser_RO.**Rows[0]**["AppId"] = strAppId;`  ← **dòng ngay sau**, không kiểm `Rows.Count`
        //   ⇒ `strROID` sai (hoặc phiếu **chưa đồng bộ xuống DB đại lý**) ⇒ `IndexOutOfRange` thô, không mã lỗi.
        //   ⇒ Thuộc nhóm **44 site trần trụi** của #814. Áp **#403** — trích trọn danh sách region:
        //     `#region // Temp:` · `#region // Init:` · `#region // **Check Input Detail:**` · `#region // Update:`
        //     · `#region // Ser_RO:` · catch · finally. Region tên `Check Input Detail` **chỉ chứa**
        //     `string strTDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");` ⇒ **rỗng về nghiệp vụ**.
        //   ⇒ **Lần thứ NĂM** gặp region-Check-rỗng (#841, #843, #845, #851, đây); và đây thuộc **trường hợp con (i)**
        //     của #851 — **không có guard ở bất kỳ region nào**, chứ không phải guard đặt nhầm chỗ.
        //
        // 🔴🔴 **ĐỌC `_dbDealer` NHƯNG GHI CẢ BA CSDL** — ca thứ HAI của kiểu "guard hẹp hơn phạm vi ghi"
        //   `_dbMain.SaveData("Ser_RO", …)` · `_dbWH.SaveData(…)` · `if (bNeedTransaction_Dealer) _dbDealer.SaveData(…)`
        //   ⇒ Phiếu **có ở Main/WH nhưng chưa xuống Dealer** ⇒ nổ ngay ở `Rows[0]`, dù bản Main hoàn toàn hợp lệ.
        //   ⇒ Đúng kiểu #851 (`SerMstPartUpdateActive`) ⇒ **hai ca** ⇒ củng cố #338, **chưa đủ ba để gọi là khuôn tầng**.
        //   ⇒ Và `DataTable` mang **schema của Dealer** lại được `SaveData` lên Main/WH.
        //
        // 🔴🔴 **KHÔNG KIỂM LỊCH HẸN CÓ THẬT, CŨNG KHÔNG KIỂM PHIẾU ĐÃ GẮN LỊCH KHÁC**
        //   `strAppId` được gán thẳng vào cột `AppId` — **không** một truy vấn nào tra bảng lịch hẹn.
        //   ⇒ ① Gắn `AppId` **không tồn tại** ⇒ phiếu trỏ tới lịch hẹn **ma**; màn lịch hẹn lọc
        //       `BuildClauseConditionList("and", "ro.AppId", …)` (`Ser_RO_Get_ByAppId`) sẽ **không bao giờ** tìm ra nó,
        //       nhưng phiếu vẫn mang giá trị rác.
        //   ⇒ ② Phiếu **đã có** `AppId` khác ⇒ bị **ghi đè im lặng**, liên kết cũ mất, **không** có bản ghi lịch sử.
        //   ⇒ Hệ quả nghiệp vụ đã ghi ở #271: `AppId` khác rỗng ⇒ **khách có hẹn** ⇒ đẩy dữ liệu sang HCC;
        //     `AppId` rỗng ⇒ khách vãng lai, **không đẩy gì**. Vậy một `AppId` rác **bật nhầm** cả luồng gửi HCC.
        // 📌 Mini: `POST /api/repairorders/{roNo}/appointment` — **kiểm lịch hẹn tồn tại**, **báo** khi ghi đè liên kết cũ
        //   (nguồn im lặng), và trả `willPushToHcc` để thấy rõ hệ quả của việc đặt `AppId`.
        // merge: bỏ POST /api/repairorders/{roNo}/appointment của session-a (trùng /appid #409 của master; AppId = khoá số lịch hẹn).
        app.MapGet("/api/_meta/bulletin-generation-routing", () => Results.Ok(new
        {
            totalGetFunctions = 9,
            routing = new[]
            {
                "HTCWSCarSv/WSCarSv.asmx.cs (ban hien hanh) -> Blt_Bulletin_Get_20210224, Blt_Bulletin_Get_byVin_New20210618, Blt_Bulletin_Get_OnlyByBulletinID",
                "HTCWSCarSv/WSCarSv.asmx.20210208.cs va .20210412.cs -> Blt_Bulletin_Get (thuong), Blt_Bulletin_Get_byVin_New20180625",
                "HTCWSCarSvTab/WSCarSvTab.asmx.cs (+ .20210412) -> CHI Blt_Bulletin_Get_byVin_New20191104",
                "TERP.WSCarSv/App_Code/WSCarSv.cs -> Blt_Bulletin_Get (thuong), Blt_Bulletin_Get_byVin (thuong)",
            },
            deadDespiteSuggestiveName = "HAI ham KHONG vo boc nao goi: Blt_Bulletin_Get_New20191104 (:2715 md5 f015024a) va Blt_Bulletin_Get_byVin_ForTab (:3891 md5 9cb39738) => CHET, du ten ForTab goi y no moi la ban cho may tinh bang",
            tabletAndWebReadDifferentDatabases = "#853: _byVin_New20191104 (tablet) doc from Btl_Bulletin b ... inner join Btl_Bulletin_VIN bv — bang CUC BO; _byVin_New20210618 (web) doc from [@strDBName_CommonCenter].[dbo].Btl_Bulletin b ... — DB TRUNG TAM (_strConfig_DBName_Main bom vao qua Replace). Cung mot VIN, cung mot API, HAI NGUON SU THAT: ban tin phat o trung tam ma chua dong bo xuong cuc bo thi may tinh bang KHONG THAY; nguoc lai ban tin cu con sot o cuc bo thi tablet VAN THAY",
            differentNumberOfResultTables = "ban _New20210618 co them han mot cau ----: Btl_BulletinDtl va dsGetData.Tables[2].TableName = Btl_BulletinDtl => web nhan BA bang, tablet nhan HAI => client tablet KHONG BAO GIO nhan chi tiet ban tin, khong phai vi quyen ma vi GOI NHAM THE HE",
            dateExpiredLostThenRestored = "cot DateExpired co o _New20180625, BIEN MAT o _New20191104, QUAY LAI o _New20210618 (, bb.DateExpired) => may tinh bang KHONG co han ban tin nen khong loc/hien thi duoc ban tin het han. Day la bang chung ro nhat cho luat #333: THU TU THOI GIAN CUA HAU TO KHONG PHAI THU TU TIEN HOA — ban giua THUT LUI so voi ban truoc no",
            duplicateColumnsInSelect = "DANH SACH COT LAP TRONG CUNG MOT SELECT o _New20191104 (ban TABLET DANG CHAY): select bb.BulletinID, bb.CreateDate, bb.FileNameAttachment, bb.IsActive, bb.Remark, bb.LogLUDateTime, bb.LogLUBy, bb.UserCreate, bb.BulletinID, bb.CreateDate, bb.CreatedBy => BulletinID va CreateDate xuat hien HAI LAN. ADO.NET khong loi, no TU DOI TEN cot thu hai thanh BulletinID1 / CreateDate1 => client doc theo ten cot nhan them hai cot rac, va moi vong lap foreach (DataColumn ...) deu dem thua",
            rollbackOnSuccessIsAnImprovementHere = "AM TINH: _New20191104 dung CommitSafety(_dbMain) con _New20210618 doi thanh RollbackSafety(_dbMain) o loi ra THANH CONG. Day la ham CHI DOC nen rollback de NHA KHOA SOM la DUNG (da ghi o positiveRollbackOnSuccessIsCorrectHere), KHONG phai benh #710 => ghi lai nhu MOT CAI TIEN THAT cua the he moi, dung dem nham thanh loi",
            twoGenerationsOfInfrastructureTemplate = "AM TINH: _New20191104 tu goi _log.WriteLogAsync(...) + myUtils_ValidateId(...); _New20210618 dung ProcessBizReq(...) / ProcessBizReturn(...). Cung viec, hai cach — khong phai loi, nhung giai thich vi sao phep dem Raise/SaveData khac nhau giua cac the he",
            twoMachinesVerified853 = "3B: _New20180625 60c01c50, _New20191104 c68b6f05, _New20210618 41432aca KHOP may 150; _20210224 LECH (5211a76a vs 07669279) => CON NO DIFF, chua ket luan",
        })).RequireAuthorization();

        app.MapGet("/api/bulletins/by-vin", async (AppDbContext db, ITenantContext t,
            string? vins, string? dealers, string? status, string? active,
            string? bulletinNo, string? remark, string? userCreate,
            DateTime? createFrom, DateTime? createTo,
            DateTime? expiredFrom, DateTime? expiredTo, string? channel) =>
        {
            // #581: kênh gọi quyết định BẢN nguồn — và do đó quyết định DB đọc + có lọc hạn hay không.
            var isTablet = string.Equals((channel ?? "main").Trim(), "tab", StringComparison.OrdinalIgnoreCase);
            List<string> Split(string? s) => (s ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();

            var vinList = Split(vins);
            var dealerList = Split(dealers);
            var statusList = Split(status);

            var linkQ = db.BulletinVins.Where(x => x.OrgId == t.OrgId);
            if (vinList.Count > 0) linkQ = linkQ.Where(x => x.VinNo != null && vinList.Contains(x.VinNo));
            if (dealerList.Count > 0) linkQ = linkQ.Where(x => x.DealerCode != null && dealerList.Contains(x.DealerCode));
            var links = await linkQ.AsNoTracking().ToListAsync();

            // Trống hiểu là "P" — đúng nguồn (isnull(bv.Status, 'P')). Lọc trạng thái áp SAU khi đã bù mặc định.
            var linkRows = links.Select(x => new
            {
                x.BulletinNo, x.VinNo, x.DealerCode,
                Status = string.IsNullOrWhiteSpace(x.Status) ? "P" : x.Status!,
            }).ToList();
            if (statusList.Count > 0) linkRows = linkRows.Where(x => statusList.Contains(x.Status.ToUpperInvariant())).ToList();

            var nos = linkRows.Select(x => x.BulletinNo).Distinct().ToList();
            var bq = db.Bulletins.Where(b => b.OrgId == t.OrgId && nos.Contains(b.BulletinNo));
            if (!string.IsNullOrWhiteSpace(active)) bq = bq.Where(b => b.FlagActive == active!.Trim());
            // #461: ba bộ lọc LIKE của tầng service (BulletinNo · Remark · UserCreate) + khoảng ngày tạo.
            if (!string.IsNullOrWhiteSpace(bulletinNo))
                bq = bq.Where(b => b.BulletinNo.Contains(bulletinNo!.Trim()));
            if (!string.IsNullOrWhiteSpace(remark))
                bq = bq.Where(b => b.Remark != null && b.Remark.Contains(remark!.Trim()));
            if (!string.IsNullOrWhiteSpace(userCreate))
                bq = bq.Where(b => b.UserCreate != null && b.UserCreate.Contains(userCreate!.Trim()));
            if (createFrom.HasValue) bq = bq.Where(b => b.CreateDate >= createFrom);
            if (createTo.HasValue) bq = bq.Where(b => b.CreateDate <= createTo);
            // #461 CỘT MỚI CỦA BẢN 2022-11-14: lọc theo hạn hiệu lực `b.DateExpired`.
            if (expiredFrom.HasValue) bq = bq.Where(b => b.DateExpired >= expiredFrom);
            if (expiredTo.HasValue) bq = bq.Where(b => b.DateExpired <= expiredTo);

            var bulletins = await bq.Select(b => new
            {
                b.BulletinNo, b.BulletinNoHMC, b.Remark, b.CreateDate, b.UserCreate,
                b.FileNameAttachment,
                // KHÔNG lấy theo số thông báo đóng cứng như nguồn — lấy đúng tệp của chính dòng này.
                b.FileAttachment,
                b.FlagActive, b.DateExpired,
                b.CreatedDate, b.CreatedBy, b.LogLUDateTime, b.LogLUBy, b.CreatedAt,   // #1454 §12
            }).ToListAsync();

            return Results.Ok(new
            {
                count = bulletins.Count, bulletins,
                vinLinks = linkRows,
                vinFilter = vinList, dealerFilter = dealerList, statusFilter = statusList,
                // ===== #581 =====
                channel = isTablet ? "tab (WSCarSvTab -> _New20191104)" : "main (WSCarSv -> _New20221114)",
                twoLiveVariantsReadDifferentDbs = "ban Tab doc bang TAI CHO; ban Main doc cross-DB tu [CommonCenter] cho CA BA bang",
                expiredFilterOnlyOnMainVariant = "ban Tab khong co strDateExpiredConditionList => may tinh bang thay ca ban tin DA HET HAN",
                expiredFilterApplied = expiredFrom.HasValue || expiredTo.HasValue,
                expiredFilterUnavailableOnTabInSource = isTablet && (expiredFrom.HasValue || expiredTo.HasValue),
                allFiveVariantsShareOneFunctionNameInLog = "moi ban deu dat strFunctionName = Blt_Bulletin_Get_byVin (khong hau to)",
                dateExpiredAliasVerified = "BuildClause dung alias b va cau goc la Btl_Bulletin b — alias KHOP (kiem tra am tinh)",
                hardcodedTestBulletinInSource = "TEST201911",
                divergenceNote = "Nguồn lấy FileAttachment bằng truy vấn con đóng cứng BulletinNo = 'TEST201911' "
                    + "(không tương quan dòng nào) ⇒ mọi thông báo nhận tệp của một bản ghi TEST. MiniHTC trả đúng "
                    + "tệp của từng thông báo — CỐ Ý khác nguồn, cần nghiệp vụ xác nhận.",
                duplicateColumnNote = "Nguồn select `bb.CreateDate` HAI LẦN ⇒ ADO trả CreateDate và CreateDate1; "
                    + "map theo chỉ số cột sẽ lệch.",
                bakeParamMixNote = "Nguồn trộn bake + param trên cùng token @strIsActive (Replace thay giá trị thô, "
                    + "không bọc nháy). Port dùng tham số thật.",
                statusDefaultNote = "Status của dòng VIN trống ⇒ hiểu là 'P' (chờ xử lý), đúng nguồn.",
                // ===== #461 =====
                sourceForcesActiveOnly = true,
                liveBizNote = "WS gọi Blt_Bulletin_Get_byVin_New20221114 (Bulletin.cs:3796); ba bản còn lại của "
                    + "cụm 4 bản là code chết. Bản 2022-11-14 thêm bộ lọc DateExpired và cột BulletinNoHMC.",
                likeWithoutSpaceIsHarmless = true,
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #579 `Blt_BulletinUpdate_Delete` (`Bulletin.cs:4354`) — **"XOÁ" THỨ HAI, KHÁC HẲN CÁI THỨ NHẤT** =====
        // WS LIVE: `WSCarSv.asmx.cs:26257`. Cùng file với `Blt_Bullentin_Delete` (#578) mà **khác nhau mọi mặt**:
        //
        // 🔴🔴 **ĐÂY LÀ XOÁ MỀM, VÀ CHỈ GHI MỘT DB**: toàn thân hàm chỉ có **một** thao tác ghi —
        //     `if (!IsEmpty(strIsActive)) dt_Blt_Bulletin.Rows[0]["IsActive"] = strIsActive;`
        //     `else dt_Blt_Bulletin.Rows[0]["IsActive"] = DBNull.Value;`
        //     `alColumnEffective.Add("IsActive");`
        //     `**_dbMain**.SaveData("Btl_Bulletin", dt_Blt_Bulletin, alColumnEffective.ToArray());`
        //   **Không có `_dbWH`**. Trong khi `Blt_Bullentin_Delete` (#578) xoá **cứng** ở **cả Main lẫn WH**.
        //   ⇒ Hai hàm tên gần giống nhau, cùng file, cùng được WS gọi, nhưng: một **xoá cứng hai DB**, một **ẩn mềm
        //     một DB**. Ẩn bản tin ở trung tâm xong, **kho vẫn thấy nó đang hoạt động** — và không ai được báo.
        // 🔴 **RỖNG ⇒ `IsActive = DBNull`, KHÔNG PHẢI `"0"`**: hàm tên *"Delete"* nhưng khi client **không gửi** cờ
        //   thì cột bị đặt **NULL**. Mọi câu lọc `IsActive = '1'` loại nó ra, mọi câu `IsActive = '0'` **cũng** loại
        //   ⇒ bản tin rơi vào trạng thái **vô hình với cả hai phía** — không hoạt động, cũng không nằm trong danh
        //     sách đã ẩn. **Hệ quả chuỗi** y như #575 (`DebitType` bị xoá trắng).
        // 🔴 **TÊN NÓI DỐI (lần thứ hai sau #576)**: tham số là `strIsActive` **tự do**, nên gọi hàm `..._Delete` với
        //   `strIsActive = "1"` chính là **kích hoạt lại** bản tin. Một endpoint "xoá" dùng được để "phục hồi".
        // ⚠️ Hàm này còn thuộc **thế hệ log cũ**: dùng `_log.WriteLogAsync(...)` + `myUtils_ValidateId(...)` thay vì
        //   `ProcessBizReq/ProcessBizReturn` như các hàm cùng file — dấu hiệu code chưa được nâng theo khuôn mới,
        //   dù WS **vẫn gọi**. (Đừng suy "hàm kiểu cũ ⇒ hàm chết": ở đây kiểu cũ mà **sống**.)
        // ⚠️ `int nTidSeq = 0;` thừa — cùng dấu vết chép hàm đã gặp ở #574/#577.
        // 📌 MiniHTC: cột tương ứng là `Bulletin.FlagActive`. Endpoint dưới **bắt buộc** truyền cờ (chặn đúng lỗ
        //   NULL của nguồn) và ghi rõ hai đường xoá khác nhau.
        app.MapPost("/api/bulletins/{bulletinNo}/set-active", async (string bulletinNo, AppDbContext db,
            ITenantContext t, string? isActive, string? partnerUserCode) =>
        {
            var no = bulletinNo.Trim().ToUpperInvariant();
            var b = await db.Bulletins.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BulletinNo == no);
            if (b is null) return Results.NotFound(new { bulletinNo = no });   // nguồn: CheckExistBulletin

            var v = (isActive ?? "").Trim();
            if (v.Length == 0)
                return Results.BadRequest(new
                {
                    error = "isActive bat buoc — nguon de rong se ghi NULL, ban tin thanh vo hinh voi ca hai phia.",
                    sourceWritesNullWhenEmpty = true,
                });
            if (v is not ("0" or "1"))
                return Results.BadRequest(new { error = "isActive chi nhan 0 hoac 1 (Constants.Flag.Active = 1)." });

            b.FlagActive = v;
            // #1122 §12 gap: nguồn `UpdateBulletin_20210224` LUÔN ghi `LogLUDateTime`/`LogLUBy` = `strPartnerUserCode`
            // trong CÙNG câu update đổi `IsActive` (Bulletin.cs:921, dòng 992-994) — port cũ bỏ sót hoàn toàn.
            b.LogLUDateTime = DateTime.Now; b.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                b.BulletinNo, flagActive = b.FlagActive,
                action = v == "1" ? "kich hoat lai" : "an (xoa mem)",
                softDeleteWritesMainOnlyInSource = "toan ham chi co mot _dbMain.SaveData; KHONG co _dbWH => kho van thay ban tin dang hoat dong",
                hardDeleteTwinWritesBothDbs = "Blt_Bullentin_Delete (#578) xoa CUNG o ca Main lan WH",
                twoDeletePathsDifferentSemantics = "mot xoa cung hai DB, mot an mem mot DB — ten gan giong nhau, cung file, cung duoc WS goi",
                emptyBecomesNullNotZero = "else row[IsActive] = DBNull.Value => khong thuoc ca nhom dang hoat dong lan nhom da an",
                deleteFunctionCanReactivate = "tham so strIsActive tu do nen goi ham _Delete voi 1 la KICH HOAT LAI",
                sourceUsesOldLoggingGeneration = "_log.WriteLogAsync + myUtils_ValidateId thay vi ProcessBizReq — kieu cu ma VAN SONG",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #578 XOÁ BẢN TIN (`Blt_Bullentin_Delete`, `Bulletin.cs:2122`) =====
        // ⚠️ **Tên hàm SAI CHÍNH TẢ trong nguồn**: `Blt_**Bullentin**_Delete` (thiếu chữ, "Bullentin" ≠ "Bulletin"),
        //   trong khi mã lỗi lại viết đúng: `TError.ErrCarSv.Blt_**Bulletin**_Delete`. Giữ nguyên khi tra cứu —
        //   sửa "cho đúng" là **grep trượt**. WS LIVE gọi thẳng tên sai này (`WSCarSv.asmx.cs:26288`).
        //
        // 🔴🔴 **GUARD HẸP HƠN HÀNH VI XOÁ ⇒ MẤT DỮ LIỆU IM LẶNG** (cùng họ #571):
        //   Guard chỉ chặn khi bản tin có dòng VIN thoả **cả hai** điều kiện:
        //     `select top 1 t.BulletinID from Btl_Bulletin_VIN t join #tbl_Bulletin tb on …`
        //     `where t.Status = 'F' **and** t.Dealercode is not NULL`
        //   Nhưng lệnh xoá thì **xoá SẠCH mọi dòng VIN** của bản tin:
        //     `select bbv.IDDetail into #tbl_Btl_Bulletin_VIN from Btl_Bulletin_VIN bbv where bbv.BulletinID = @BulletinID`
        //     `delete t from Btl_Bulletin_VIN t inner join #tbl_Btl_Bulletin_VIN q on t.IDDetail = q.IDDetail`
        //   ⇒ Bản tin có xe ở **trạng thái khác `'F'`** (hoặc chưa gán đại lý) **vẫn xoá được**, và **kéo theo**
        //     toàn bộ danh sách xe — không cảnh báo, không log. Guard hỏi *"có xe ĐÃ XỬ LÝ không?"*, lệnh làm
        //     *"xoá MỌI xe"*.
        // 🔴 **CHI TIẾT `Btl_BulletinDtl` KHÔNG BỊ XOÁ**: câu xoá chỉ đụng `Btl_Bulletin_VIN` và `Btl_Bulletin`.
        //   Trong khi `Blt_BulletinCreate_20210224` (#577) **có** ghi `Btl_BulletinDtl` (mã dịch vụ / phụ tùng) ở
        //   **cả hai** DB ⇒ xoá bản tin để lại **chi tiết mồ côi ở cả Main lẫn WH**. So với #571 (mồ côi chỉ ở kho),
        //   ở đây mồ côi **hai nơi** vì cùng một câu SQL chạy trên cả hai DB.
        // ⚠️ **THIẾU DẤU `;` GIỮA HAI LỆNH `DELETE`**: sau `where (1=1)` của lệnh xoá VIN là **ngay** `delete t` của
        //   lệnh xoá bản tin, không có `;` ngăn cách. T-SQL vẫn chạy được (`DELETE` mở câu mới), nên **hiện không**
        //   **lỗi** — nhưng chỉ cần ai đó thêm một mệnh đề vào `where (1=1)` là hai câu **dính vào nhau**.
        // ⚠️ Hai biến `dtBltDetail` và `dtROWarrantyReportServiceItems` được gán từ `Tables[0]`/`Tables[1]` rồi
        //   **không dùng ở đâu cả**; guard thật chạy bằng `foreach (DataTable dtable in dsGetData.Tables)` — ném lỗi
        //   nếu **bất kỳ** bảng nào có dòng. Hai biến thừa khiến người đọc tưởng guard phân biệt được **lý do** chặn,
        //   trong khi mã lỗi trả về **chỉ có một** (`Blt_Bulletin_NotDelete`): người dùng không biết vướng cái gì.
        // ⚪ Âm tính: `@BulletinID` ở **cả** câu kiểm lẫn câu xoá đều là **tham số thật** (`ExecQuery(sql, "@BulletinID", …)`),
        //   không bake — khác hẳn `Blt_Bulletin_Get_OnlyByBulletinID` (#576) vốn dán chuỗi. Cùng file, hai kiểu.
        app.MapPost("/api/bulletins/{bulletinNo}/delete", async (string bulletinNo, AppDbContext db, ITenantContext t,
            bool? force) =>
        {
            var no = bulletinNo.Trim().ToUpperInvariant();
            var b = await db.Bulletins.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BulletinNo == no);
            if (b is null) return Results.NotFound(new { bulletinNo = no });

            var vins = await db.BulletinVins.Where(x => x.OrgId == t.OrgId && x.BulletinNo == no).ToListAsync();
            // Guard NGUỒN: chỉ chặn khi có dòng Status='F' VÀ DealerCode khác rỗng.
            var blockedBySourceGuard = vins.Count(v => v.Status == "F" && !string.IsNullOrWhiteSpace(v.DealerCode));
            // Số dòng nguồn sẽ XOÁ MÀ KHÔNG hỏi: mọi dòng còn lại.
            var vinsDeletedWithoutWarning = vins.Count - blockedBySourceGuard;

            if (blockedBySourceGuard > 0)
                return Results.BadRequest(new
                {
                    error = "Blt_Bulletin_NotDelete: ban tin da co xe da xu ly (Status=F, co dai ly).",
                    blockedBySourceGuard,
                    sourceReturnsOneErrorCodeForEveryReason = "nguon dung chung ma loi cho ca VIN lan phieu bao hanh",
                });

            // Nguồn KHÔNG kiểm phiếu bảo hành ở MiniHTC (chưa mô hình hoá quan hệ BulletinID→RO warranty) — ghi nợ.
            if (vinsDeletedWithoutWarning > 0 && force != true)
                return Results.BadRequest(new
                {
                    error = $"Ban tin dang gan {vinsDeletedWithoutWarning} xe (trang thai khac F). Nguon se xoa sach ma khong hoi — them force=true de dong y.",
                    vinsDeletedWithoutWarning,
                    sourceDeletesThemSilently = true,
                });

            db.BulletinVins.RemoveRange(vins);
            db.Bulletins.Remove(b);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                deleted = no, vinsDeleted = vins.Count,
                sourceFunctionNameMisspelled = "Blt_Bullentin_Delete (ma loi lai viet dung Blt_Bulletin_Delete)",
                guardNarrowerThanDelete = "guard hoi co xe DA XU LY khong; lenh xoa MOI xe cua ban tin",
                vinsDeletedWithoutWarning,
                detailTableNotDeletedInSource = "Btl_BulletinDtl (ghi o #577) khong nam trong cau xoa => chi tiet mo coi o CA Main lan WH",
                missingSemicolonBetweenDeletes = "sau where (1=1) la ngay delete t — T-SQL van chay, nhung them menh de vao where la hai cau dinh nhau",
                unusedGuardVariables = "dtBltDetail va dtROWarrantyReportServiceItems duoc gan roi khong dung; guard that chay bang foreach tren moi bang",
                parametersProperlyBoundHere = "@BulletinID la tham so that o ca cau kiem lan cau xoa — khac #576 von dan chuoi",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #576 TRA BẢN TIN KỸ THUẬT THEO MÃ (`Blt_Bulletin_Get_OnlyByBulletinID`) — **TÊN HÀM NÓI DỐI** =====
        // Nguồn: `BizCarSv.Bulletin.cs:4014`; WS LIVE `WSCarSv.asmx.cs:26409` gọi thẳng bản này (không hậu tố).
        //
        // 🔴🔴 **TÊN NÓI "ONLY BY BulletinID" NHƯNG CÂU LỆNH BẮT BUỘC PHẢI CÓ VIN**:
        //     `select distinct b.BulletinID into #tbl_Btl_Bulletin`
        //     `from Btl_Bulletin b **inner join Btl_Bulletin_VIN bv on b.bulletinid = bv.BulletinId**`
        //     `WHERE (1=1) and b.BulletinID = '@strBulletinID'`
        //   ⇒ Bản tin **chưa gắn VIN nào** thì tra **đúng mã** vẫn ra **rỗng**. Tên hàm hứa "chỉ theo mã bản tin",
        //     thực tế là *"theo mã **và** phải đã có ít nhất một xe"*. Bản tin vừa tạo, hoặc bản tin thông báo chung
        //     không gắn xe cụ thể, **không tồn tại** dưới con mắt của API này.
        //   📌 Port tra **thẳng theo mã** và trả thêm `vinCount` + cờ `sourceRequiresAtLeastOneVin` để chỗ gọi biết
        //     nguồn sẽ **giấu** bản ghi nào.
        // 🔴 **BAKE THAM SỐ**: `b.BulletinID = '@strBulletinID'` rồi `StringUtils.Replace(sql, "@strBulletinID", …)`.
        //   `alParamsCoupleSql` được tạo ra **rỗng** và vẫn truyền vào `ExecQuery` ⇒ không phải [BAKE-PARAM-MIX]
        //   (không trộn hai cơ chế) mà là **bake thuần** — một dấu nháy trong mã bản tin là **chèn SQL**.
        // 🔴 **`#region // Check` CHỈ CÓ MỘT DÒNG** (trích theo #403):
        //     `strBulletinID = TUtils.CUtils.StandardizeParam(strBulletinID);`
        //   `StandardizeParam` = `Convert.ToString(x).Trim().**ToUpper()**` ⇒ (a) **không** chặn rỗng — mã rỗng cho
        //     `b.BulletinID = ''` nên may mắn ra rỗng chứ không trả hết; (b) mã bị **viết hoa**, nên với collation
        //     phân biệt hoa–thường thì bản tin có mã chữ thường **không bao giờ tra được**.
        // ⚠️ Câu SQL đi **vòng thừa**: gom `BulletinID` vào bảng tạm rồi `inner join` **lại chính** `Btl_Bulletin`
        //   để lấy `bb.*` — kết quả y hệt việc chọn thẳng, chỉ thêm một lần quét. `select bb.*` ⇒ hợp đồng mở.
        // ⚠️ `-- drop table #tbl_Btl_Bulletin` **bị comment** ⇒ bảng tạm không được dọn (giống #565).
        app.MapGet("/api/bulletins/by-id/{bulletinNo}", async (string bulletinNo, AppDbContext db, ITenantContext t,
            bool? requireVin) =>
        {
            var id = bulletinNo.Trim().ToUpperInvariant();   // nguồn: StandardizeParam = Trim + ToUpper
            if (id.Length == 0)
                return Results.BadRequest(new { error = "bulletinNo rỗng — nguồn không chặn, chỉ may mà ra rỗng." });

            var b = await db.Bulletins.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BulletinNo == id);
            if (b is null) return Results.NotFound(new { bulletinNo = id });

            var vins = await db.BulletinVins.Where(x => x.OrgId == t.OrgId && x.BulletinNo == id)
                .OrderBy(x => x.VinNo)
                .Select(x => new { x.VinNo, x.DealerCode, x.Status })
                .ToListAsync();

            // Nguồn INNER JOIN sang bảng VIN ⇒ không VIN thì không thấy. Port cho chọn, mặc định KHÔNG bắt buộc.
            var hiddenBySource = vins.Count == 0;
            if (requireVin == true && hiddenBySource)
                return Results.NotFound(new
                {
                    bulletinNo = id,
                    reason = "Ban tin chua gan VIN nao — dung khuon inner join cua nguon.",
                });

            return Results.Ok(new
            {
                b.Id, b.BulletinNo, b.BulletinNoHMC, b.Remark, b.PartCode, b.PartName,
                b.SerCode, b.SerName, b.DateExpired, b.FileNameAttachment, b.FileAttachment, b.FlagActive,
                b.CreateDate, b.UserCreate,
                b.CreatedDate, b.CreatedBy, b.LogLUDateTime, b.LogLUBy, b.CreatedAt,   // #1453 §12
                vinCount = vins.Count, vins,
                sourceRequiresAtLeastOneVin = "inner join Btl_Bulletin_VIN — ten ham noi Only By BulletinID nhung ban tin chua gan VIN thi tra RONG",
                hiddenBySource,
                parameterBakedNotParameterised = "b.BulletinID = '@strBulletinID' + StringUtils.Replace; alParamsCoupleSql tao ra RONG",
                checkRegionHasOnlyStandardizeParam = "Trim + ToUpper: khong chan rong, va ma chu thuong khong tra duoc neu collation phan biet hoa thuong",
                redundantTempTableRoundTrip = "gom BulletinID vao bang tam roi inner join lai chinh Btl_Bulletin",
                tempTableDropCommentedOut = "-- drop table #tbl_Btl_Bulletin",
            });
        }).RequireAuthorization();


        app.MapGet("/api/bulletins/{no}/details", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var row = await db.Bulletins.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BulletinNo == no);
            if (row is null) return Results.NotFound(new { no });
            var details = await db.BulletinDtls.Where(d => d.OrgId == t.OrgId && d.BulletinNo == no)
                .Select(d => new { d.SerCode, d.SerName, d.PartCode, d.PartName }).ToListAsync();
            var vins = await db.BulletinVins.Where(v => v.OrgId == t.OrgId && v.BulletinNo == no)
                .Select(v => new { v.VinNo, v.DealerCode, v.Status, v.LogLUDateTime, v.LogLUBy }).ToListAsync();
            return Results.Ok(new
            {
                row.BulletinNo, row.BulletinNoHMC, row.Remark, row.CreateDate, row.UserCreate,
                row.DateExpired, row.FileNameAttachment, row.FileAttachment, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt,   // #1452 §12
                details, vins,
                pendingVins = vins.Count(v => v.Status == "P")
            });
        }).RequireAuthorization();


        // Đại lý cập nhật trạng thái xử lý của MỘT xe trên bản tin (FrmBulletinDealerSearch).
        app.MapPost("/api/bulletins/{no}/vins/{vin}/status", async (
            string no, string vin, BulletinVinStatusDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            vin = vin.Trim().ToUpperInvariant();
            var row = await db.BulletinVins.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.BulletinNo == no && v.VinNo == vin);
            if (row is null) return Results.NotFound(new { no, vin });
            var status = (dto.Status ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(status)) return Results.BadRequest(new { error = "Chưa chọn trạng thái." });
            row.Status = status;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = user.Identity?.Name ?? "system";   // #424
            await db.SaveChangesAsync();
            return Results.Ok(new { row.BulletinNo, row.VinNo, row.Status, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/bulletins/{no}/toggle", async (string no, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var x = await db.Bulletins.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.BulletinNo == no);
            if (x is null) return Results.NotFound(new { no });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            // #1123 cùng luật #1122: nguồn `UpdateBulletin_20210224` LUÔN ghi LogLUDateTime/LogLUBy khi đổi IsActive,
            // bất kể client gọi qua đường nào — endpoint lật cờ (song song với set-active) cũng phải ghi.
            x.LogLUDateTime = DateTime.Now; x.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { x.BulletinNo, flagActive = x.FlagActive });
        }).RequireAuthorization();


        // ===== Báo giá phụ tùng dịch vụ (PartQuote header-detail — port 1:1 FrmPartQuotation/Search, TCMotor) =====
        app.MapGet("/api/partquotes", async (AppDbContext db, ITenantContext t, string? q, string? status, DateTime? fromDate, DateTime? toDate) =>
        {
            var query = db.PartQuotes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.QuoteNo.Contains(q!) || (x.CusName != null && x.CusName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(status)) query = query.Where(x => x.Status == status);
            // #681 PARITY FrmPartQuotationSearch: lọc theo CreatedDate (checkbox trạng thái SOStatus 1/3/4/5/6
            //   KHÔNG áp dụng — Mini dùng enum Status riêng Draft/Sent/Approved/Cancelled, không khớp 1:1 với
            //   Status số nguồn (1=MớiTạo,2=Huỷ,3=ĐãTạoPhiếuXuất,4=ĐãXuất,5=ĐãĐiềuChỉnh,6=ĐãHuỷPhiếuXuất) — nợ, cần
            //   port lại toàn bộ luồng trạng thái PartQuote mới khớp được 5 checkbox gốc.
            if (fromDate is not null) query = query.Where(x => x.CreatedDate >= fromDate);
            if (toDate is not null) query = query.Where(x => x.CreatedDate <= toDate);
            var items = await query.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.QuoteNo, x.DealerCode, x.Creator, x.CreatedBy, x.IsActive, x.CusId, x.CusName, x.Mobile, x.ReceiveName, x.PaymentMethod, x.TotalAmount, x.Status,
                createdAt = x.CreatedAt.ToString("yyyy-MM-dd"),
                x.SumAmountNoFactor,
                // #1463 §12: entity ghi chú #1083 (Ser_Inv_Quote_Create/Update đều ghi các cột này) nhưng route
                //   list chưa từng chiếu — cùng gap ở route `/{no}/lines` (đã vá kèm, xem dưới).
                 x.Remark, x.CreatedDate,  x.LogLUDateTime, x.LogLUBy,
                lines = db.PartQuoteLines.Count(l => l.OrgId == t.OrgId && l.PartQuoteId == x.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Tạo báo giá (header + dòng phụ tùng; tính Amount=Qty*Price*(1+VAT/100) + tổng).
        app.MapPost("/api/partquotes", async (PartQuoteDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.PartCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Chưa có dòng phụ tùng." });
            if (lines.Any(l => l.Quantity <= 0)) return Results.BadRequest(new { error = "Số lượng phải lớn hơn 0." });
            // #338 QuoteNo port 1:1 `Ser_Inv_Quote_Create` (BizCarSv.Inventory.Quote.cs:296):
            //   `myUtil_GetCmSeqCode(_dbDealer, "Ser_Inv_Quote", "QuoteNo", "", strDealerCode)` ⇒ DealerCode-yyMMdd-NNN.
            //   Bản cũ "PQ"+yyMMddHHmmss trùng khi tạo cùng giây. DealerCode nguồn lấy từ phiên (SystemGlobal.strDealerCode) ⇒ BẮT BUỘC.
            //   Ghi thêm Creator / CreatedBy / IsActive="1" / LogLU như nguồn (:311-324).
            //   ⚠️ NỢ: nguồn gán Status = Flag.Active ("1") lúc tạo; MiniHTC còn dùng "Draft"→Sent→Approved/Cancelled tự đặt.
            var dealerPq = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (dealerPq == "") return Results.BadRequest(new { error = "Chưa chọn đại lý (xưởng) lập báo giá." });
            var pqPrefix = CmSeq.Pattern("", dealerPq);
            var no = CmSeq.Next(await db.PartQuotes.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealerPq && x.QuoteNo.StartsWith(pqPrefix))
                .Select(x => x.QuoteNo).ToListAsync(), pqPrefix);
            var whoPq = user.Identity?.Name ?? "system"; var nowPq = DateTime.Now;
            var h = new PartQuote { OrgId = t.OrgId, QuoteNo = no, CusId = dto.CusId, CusName = dto.CusName, Mobile = dto.Mobile, ReceiveName = dto.ReceiveName, PaymentMethod = dto.PaymentMethod, Remark = dto.Remark, Status = "Draft",
                DealerCode = dealerPq, Creator = string.IsNullOrWhiteSpace(dto.Creator) ? whoPq : dto.Creator.Trim(), CreatedBy = whoPq, CreatedDate = nowPq, IsActive = "1", LogLUDateTime = nowPq, LogLUBy = whoPq };
            db.PartQuotes.Add(h); await db.SaveChangesAsync();
            decimal total = 0m, sumAmountNoFactor = 0m;
            foreach (var l in lines)
            {
                // Hệ số giảm giá: nguồn đọc `isnull(sst.Factor, 1)` ⇒ không nhập thì coi như 1 (không giảm).
                var factor = l.Factor ?? 1m;
                // Công thức nguyên văn nguồn (Issue 813) — hệ số nhân vào CẢ phần gốc LẪN phần thuế:
                //   Amount = Qty*Price*Factor + Qty*Price*0.01*VAT*Factor
                var amountBeforeVat = l.Quantity * l.UnitPrice * factor;
                var amount = amountBeforeVat + l.Quantity * l.UnitPrice * (l.Vat / 100m) * factor;
                total += amount;
                // 🔴 Cột SumAmount của nguồn tính KHÔNG có Factor:
                //   sum(Qty*Price + Qty*Price*0.01*VAT)
                // Nguồn bất đối xứng giữa dòng và tổng — giữ nguyên cả hai, không tự sửa cho khớp.
                sumAmountNoFactor += l.Quantity * l.UnitPrice * (1 + l.Vat / 100m);
                db.PartQuoteLines.Add(new PartQuoteLine
                {
                    OrgId = t.OrgId, PartQuoteId = h.Id,
                    PartCode = l.PartCode.Trim().ToUpperInvariant(), PartName = l.PartName, Unit = l.Unit,
                    Quantity = l.Quantity, UnitPrice = l.UnitPrice, Vat = l.Vat,
                    Factor = factor, PartPriceId = l.PartPriceId, Note = l.Note,
                    AmountBeforeVat = amountBeforeVat, Amount = amount
                });
            }
            h.TotalAmount = total;
            h.SumAmountNoFactor = sumAmountNoFactor;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.QuoteNo, lines = lines.Count, totalAmount = total, sumAmountNoFactor });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #858 MÀN MỚI: SỬA BÁO GIÁ PHỤ TÙNG — `Ser_Inv_Quote_Update` (`Inventory.Quote.cs:1006`) =====
        // md5 `9bb3b107` (170 dòng, `Raise`=**0**, `SaveData`=3, `Check`=**0**), LIVE (4 vỏ bọc). **3B**: **KHỚP** máy 150.
        // Mini có `GET`/`POST /api/partquotes` + `/{no}/{action}` nhưng **không có `PUT`** ⇒ màn mới.
        //
        // 🔴🔴🔴 **`Status` ĐƯỢC GHI VÔ ĐIỀU KIỆN — KHÔNG MỘT GUARD CHUYỂN TRẠNG THÁI NÀO**
        //   `dt_Ser_Inv_Quote.Rows[0]["**Status**"] = strStatus; alEffectiveColumn.Add("Status");`
        //   Toàn hàm `Raise`=0, `this.Check*`=0 ⇒ **không** so trạng thái cũ với trạng thái mới.
        //   ⇒ Một báo giá **đã duyệt** (hoặc đã sinh lệnh xuất kho) có thể bị đẩy **ngược** về nháp bằng một lời gọi
        //     `Update`; và ngược lại, nhảy thẳng từ nháp sang duyệt **không qua bước nào**.
        //   ⇒ Đối chiếu Mini: `POST /api/partquotes/{no}/{action}` đã mô hình hoá vòng đời
        //     `Draft → Sent → Approved / Cancelled` ⇒ **Mini chặt hơn nguồn**; giữ nguyên, và `PUT` mới **không**
        //     cho đổi `Status` (phải đi qua `/{action}`).
        //
        // 🔴🔴 **XOÁ SẠCH DÒNG CHI TIẾT RỒI CHÈN LẠI** (khuôn #843 `Mst_Param_Save`)
        //     `this.ProcessDeleteQuotePartItems(ref alParamsCoupleError, strQuoteID);`
        //     `this.ProcessSaveQuotePartItems(ds_QuotePartItems, strQuoteID, strPartnerUserCode);`
        //   ⇒ Gói gửi lên thiếu một dòng ⇒ dòng đó **biến mất**. Khác #843 ở chỗ: sửa báo giá **vốn là** thao tác
        //     "thay cả lô" nên ngữ nghĩa **chấp nhận được** — nhưng vẫn phải nói rõ vì `Update` không hề báo
        //     **đã xoá bao nhiêu dòng**.
        //   🔴 **Thứ tự đáng ngờ**: lệnh xuất kho bổ sung được tạo **TRƯỚC** khi chi tiết cũ bị xoá —
        //     `ProcessCreateAdditionalStockOutOrderPartQuote(_dbDealer, strQuoteID, …, dt_…_Input, …)` chạy ở region
        //     `// Create Additional StockOut Order`, **rồi mới** tới region `// Ser_Inv_QuotePartItems:` (xoá + lưu).
        //     Helper ấy lại `SELECT … FROM Ser_Inv_QuotePartItems WHERE QuoteID = …` — tức **đọc dữ liệu CŨ** trong khi
        //     tham số `dtPartItem` là dữ liệu **MỚI**. Hai nguồn số liệu trong một lần gọi.
        //
        // 🔴 **HAI CSDL CHO HAI VIỆC TRONG CÙNG MỘT HÀM**: bản ghi báo giá đọc từ `**_dbMain**`
        //   (`GetTableContents(_dbMain, "Ser_Inv_Quote", …)`) nhưng lệnh xuất kho bổ sung chạy trên `**_dbDealer**`
        //   (`ProcessCreateAdditionalStockOutOrderPartQuote(_dbDealer, …)`), còn `SaveData` thì cả ba.
        // 🔴 `Rows[0]` **trần** ngay sau `GetTableContents` — nhóm 44 site của #814.
        //
        // ⚪ **`CreatedDate` BỊ COMMENT — VÀ ĐÓ LÀ HÀNH VI ĐÚNG**
        //     `//dt_Ser_Inv_Quote.Rows[0]["CreatedDate"] = Convert.ToDateTime(strCreatedDate)…; alEffectiveColumn.Add("CreatedDate");`
        //   ⇒ Port **dòng ACTIVE**: hàm này **không** đè ngày tạo. Đối chiếu #607/#612 (`SerCustomerGroupUpdate`) nơi
        //     `CreatedDate`/`CreatedBy` **bị ghi đè** bằng thời điểm SỬA ⇒ **tầng có CẢ HAI hành vi**, và chỗ đúng là
        //     chỗ người ta đã **chủ động comment đi**.
        //
        // ⚠️ **KHÔNG KẾT LUẬN VỘI VỀ SỐ LỆNH XUẤT KHO**: helper `ProcessCreateAdditionalStockOutOrderPartQuote`
        //   (`Inventory.StockOut.cs:11876`) rẽ nhánh theo hằng `TConst.Ser_Inv_StockOut.{NoSOO, SOOHasSO, SOIsSO}`
        //   và có `if (dtTempPart.Rows.Count > 0)`. Tôi **chưa** đọc hết ba nhánh nên **không** khẳng định "mỗi lần
        //   Update lại sinh thêm một lệnh xuất kho". Ghi làm **đầu mối cần đọc riêng**. Guard ở đây **nằm trong helper**
        //   ⇒ đúng họ #328: phép đếm `Raise` trong thân hàm **không** thấy nó.
        // 📌 Cặp `xxx`: `…PartQuote**xxx**` (`:11742`, đọc `_dbMain`) là bản **chết**; bản sống `…PartQuote` (`:11876`)
        //   nhận `TDAL.IEzDAL dbAction`. ⇒ **Lần thứ HAI** gặp khuôn "clone một bản `xxx` chỉ để tham số hoá CSDL ĐỌC"
        //   (lần đầu: `Ser_CustomerCareStatusUpdatexxx` ở #856). **Hai** ca — chưa đủ ba để gọi là khuôn của tầng.
        // ===== 🔴🔴🔴 #859 TRẢ NỢ #858: ĐỌC TRỌN 5 NHÁNH CỦA `ProcessCreateAdditionalStockOutOrderPartQuote` =====
        // `Inventory.StockOut.cs:11876-12022` md5 `a84995a3` (147 dòng) · bản chết `…**xxx**` `:11742` md5 `1f9562b6`
        // · `ProcessTypeAddStockOutOrderPartQuote` md5 `f412bc5a`. **3B**: **cả ba KHỚP** máy 150.
        // **Vòng trả nợ/parity ⇒ KHÔNG tăng bộ đếm màn.**
        //
        // ✅ **TRẢ LỜI CÂU HỎI TREO Ở #858**: helper này **KHÔNG** sinh thêm lệnh xuất kho mỗi lần `Update`.
        //   Cấu trúc thật (`type = this.ProcessTypeAddStockOutOrderPartQuote(_dbDealer, …)`):
        //     `if (dtTempPart.Rows.Count > 0) {`
        //     `    if (type == NoSOO) { }                         ← **KHỐI RỖNG**`
        //     `    else {  … xoá SOO chưa có SO (Main + WH + Dealer) …`
        //     `        if (type == SOOHasSO) { xoá sạch Ser_Inv_StockOutDetail rồi TẠO LẠI từ dtTempPart }`
        //     `        if (type == SOIsSO)   { ProcessCheckUpdateROSO(dbAction, …) }`
        //     `    } }`
        //
        // 🔴🔴🔴 **HAI LOẠI `type` RƠI VÀO `else` MÀ KHÔNG CÓ NHÁNH XỬ LÝ — CHỈ XOÁ, KHÔNG TẠO LẠI**
        //   Mở hằng (`TConst.Ser_Inv_StockOut`, luật HẰNG ≠ GIÁ TRỊ):
        //     `NoSOO = **1**` (không có SOO mới) · `SOONoSO = **2**` (có SOO **chưa** tạo SO) · `SOOHasSO = **3**`
        //     · `SOIsSO = **4**` (SO **đã xuất**) · `SOOHasSORej = **5**` · `SOOHasSOEXC = **5**`
        //   ⇒ `type` = **2** hoặc **5** ⇒ vào `else` ⇒ **xoá SOO chưa có SO** trên cả ba CSDL, rồi **không nhánh nào**
        //     `if (type == …)` khớp ⇒ **không tạo lại gì**. Đúng trường hợp `SOONoSO` — *"có SOO nhưng chưa tạo SO"* —
        //     tức phiếu xuất vừa lập xong mà **chưa** sinh phiếu kho, thì bị **xoá mất** khi người dùng sửa báo giá.
        //
        // 🔴🔴🔴 **HAI HẰNG TRÙNG GIÁ TRỊ, KHÁC NGHĨA** (có ở **cả hai** cây nguồn):
        //     `public const int SOOHasSO**Rej** = 5;  // Có SOO và có SO, SO **huỷ hoặc bị xoá**`
        //     `public const int SOOHasSO**EXC** = 5;  // Có SOO và có SO (ở trạng thái **tiến hành**)  //20121210 - Issue 933`
        //   ⇒ **Hai tên, một giá trị**, hai nghĩa **loại trừ nhau**. Mọi `if (type == …)` so với `5` **không thể phân biệt**
        //     "SO đã huỷ" với "SO đang tiến hành" ⇒ hai tình huống nghiệp vụ ngược nhau bị gộp làm một.
        //   📌 Cùng lớp hằng ấy còn có `Reject = **"5"**` (**chuỗi**, trạng thái phiếu) — cùng số 5, **khác kiểu**,
        //     **khác nghĩa**. Ba thứ khác nhau mang số 5 trong một lớp.
        //
        // 🔴 **TÊN HÀM NÓI `Create`, NHÁNH MẶC ĐỊNH LẠI LÀ KHỐI RỖNG**: `ProcessCreate…StockOutOrder…` với
        //   `if (type == NoSOO) { }` ⇒ ở đúng trường hợp *"chưa có SOO"* — trường hợp **duy nhất** thật sự cần **tạo mới** —
        //   hàm **không làm gì cả**. ⇒ Đây là dạng (d) của #728 xuất hiện ở **nhánh `if`** chứ không phải ở `#region`.
        //
        // 🔴🔴 **`dbAction` LẠI CHỈ ĐIỀU KHIỂN MỘT PHẦN** (ca thứ HAI sau #856):
        //   nhận `TDAL.IEzDAL dbAction`; dùng `**dbAction**.ExecQuery(…)` để **đọc** danh sách phụ tùng và
        //   `ProcessCheckUpdateROSO(**dbAction**, …)`, nhưng `ProcessTypeAddStockOutOrderPartQuote(**_dbDealer**, …)`
        //   và câu **xoá** thì hardcode `_dbMain` / `_dbWH` / `if (!bIsWSMain) _dbDealer`.
        //   ⇒ Một tham số, **ba** cách xử lý CSDL trong cùng một hàm.
        // ⚪ Nhánh `SOOHasSO` thêm 4 cột (`StockOutOrderID`, `StockOutOrderNo`, `PlanLocationID`, `ActualLocationID`)
        //   vào `dtTempPart` **trước** khi gán trong `foreach` ⇒ thứ tự **đúng**, và `dtTempPart` chỉ có `PartID`+`Quantity`
        //   nên **không** đụng `DuplicateNameException` như #836. Ghi âm tính để khỏi báo nhầm.
        // 📌 Mini: endpoint tra cứu bảng nhánh + cảnh báo hai hằng trùng giá trị.
        // ===== 🔴🔴🔴 #860 MÀN MỚI: BÁO CÁO DOANH THU TỔNG HỢP — `Ser_RO_Sumary_Revenue` =====
        // `BizCarSv.Service.Report.cs:1134-1315` md5 `41102830` (182 dòng), LIVE (4 vỏ bọc). **3B**: **KHỚP** máy 150.
        // Mini **chưa có** báo cáo này (grep `Sumary_Revenue` = 0) ⇒ màn mới.
        //
        // 🔴🔴🔴 **`VAT/100` — PHÉP CHIA NGUYÊN NUỐT SẠCH THUẾ** (luật #408)
        //     phụ tùng: `sum(Price*Quantity*Factor*(1+**VAT/100**)) ROPartItems_SumTotal`
        //     dịch vụ : `sum(Price*Factor*(1+**VAT/100**)) ROServiceItems_SumTotal`
        //   ⇒ Nếu cột `VAT` là **kiểu nguyên** (int/tinyint — rất thường gặp vì lưu `10` nghĩa là 10%),
        //     `VAT/100` = `10/100` = **0** trong T-SQL ⇒ `(1+0)` = **1** ⇒ **doanh thu báo cáo KHÔNG có thuế**,
        //     và **không một cảnh báo nào**. Chỉ khi `VAT` là `decimal/float` thì công thức mới đúng.
        //   ⇒ Đây là bẫy đã thành luật; ghi ở mức điều kiện: **phụ thuộc kiểu cột**, nhưng cả hai câu đều dùng
        //     đúng cách viết nguy hiểm ấy.
        //
        // 🔴🔴 **DỊCH VỤ KHÔNG NHÂN SỐ LƯỢNG, PHỤ TÙNG THÌ CÓ**
        //     phụ tùng: `Price * **Quantity** * Factor * (1+VAT/100)`
        //     dịch vụ : `Price *              Factor * (1+VAT/100)`   ← **thiếu `Quantity`**
        //   ⇒ Một hạng mục dịch vụ làm **nhiều lần** trên cùng phiếu chỉ được tính **một lần** vào doanh thu.
        //     Có thể là **cố ý** (công tính theo lần), nhưng hai công thức nằm cạnh nhau, **cùng một khuôn**, và
        //     chỉ khác đúng một thừa số ⇒ **phải ghi lại để người sau không sửa nhầm chiều**.
        //
        // 🔴🔴🔴 **NGÀY ĐƯỢC NHÚNG THẲNG VÀO SQL TRONG DẤU NHÁY** (cùng họ #846, `bake` thuần)
        //     `and datediff(day, convert(datetime, '**@FromDate**', 20), ro.CheckInDate) >= 0`
        //     `and datediff(day, ro.CheckInDate, convert(datetime, '**@ToDate**', 20)) >= 0`
        //   và cuối hàm: `StringUtils.Replace(strSqlGetData, …, "@FromDate", strFromDate, "@ToDate", strToDate)`
        //   ⇒ **Không phải tham số** — hai mốc ngày do client gửi bị `Replace` vào **giữa cặp nháy đơn**
        //     ⇒ **bề mặt SQL injection**.
        //   🔴 Và `datediff(day, …, ro.CheckInDate)` đặt **hàm lên cột** ⇒ **non-sargable**: SQL Server không dùng
        //     được index trên `CheckInDate`, phải quét toàn bảng `Ser_RO`. Viết đúng là `ro.CheckInDate >= @From`
        //     `and ro.CheckInDate < dateadd(day,1,@To)`.
        //
        // 🔴🔴 **BIỂN SỐ LẤY TỪ BẢNG KHÁCH HÀNG, KHÔNG PHẢI TỪ XE**
        //     `select … , **cus.PlateNo** , cus.CusName …`  với `inner join Ser_Customer **cus** on cus.CusID = ro.CusID`
        //   trong khi bảng xe **có** được join: `inner join ser_car car on ro.carID = car.CarID and ro.CusID = car.CusID`
        //   `and ro.DealerCode = car.DealerCode` — nhưng **không một cột nào của `car` được dùng**.
        //   ⇒ Hai khả năng, **cả hai đều đáng ghi**: ① `Ser_Customer` **có** cột `PlateNo` ⇒ đó là biển **của khách**
        //     (thường là xe đăng ký đầu tiên), **không phải** biển của chiếc xe trong phiếu ⇒ khách nhiều xe sẽ ra
        //     **sai biển**; ② `Ser_Customer` **không** có cột ấy ⇒ câu lỗi `Invalid column name`.
        //   📌 `cus.PlateNo` chỉ xuất hiện **2 lần** trong cả tầng ⇒ không phải cách viết phổ biến.
        //   🔴 `inner join ser_car` **không dùng cột nào** ⇒ join **câm**: người đọc tưởng để lấy dữ liệu, thực ra
        //     chỉ để **lọc** — phiếu nào không khớp **bộ ba** `(CarID, CusID, DealerCode)` sẽ **biến mất khỏi báo cáo**
        //     (luật #410: `inner join` = mất dòng khi ĐỌC). Xe sang tên đổi chủ là mất doanh thu của phiếu cũ.
        //
        // 🔴 **TIỀN TỐ CỨNG GẮN VÀO MÃ PHIẾU**: `'**LS-**' + ro.RONo RONo` ⇒ mã trả về **không khớp** mã trong DB;
        //   người dùng copy mã từ báo cáo đi tra cứu sẽ **không tìm thấy**.
        // 🔴 **`and ro.status = 'FNS'`** — literal thay vì hằng (HẰNG ≠ GIÁ TRỊ); và chỉ phiếu **đã kết thúc** mới
        //   vào báo cáo, nên doanh thu phiếu **đang dở** không được thể hiện ở đâu cả.
        // ⚪ Hai `left join` vào bảng tạm tổng tiền + `IsNull(…, 0)` ⇒ phiếu **không có** dòng phụ tùng/dịch vụ vẫn
        //   ra `Revenue = 0` thay vì `NULL` ⇒ **làm đúng** (đối lập với các `inner join` ở trên).
        // ⚪ Khối tính doanh thu bằng **truy vấn con** nằm ngay đó nhưng **đã bị comment**; bản ACTIVE dùng bảng tạm
        //   `#tbl_Ser_ROPartItems_SumTotal` / `#tbl_Ser_ROServiceItems_SumTotal` ⇒ port **dòng ACTIVE**.
        // 📌 Mini: `GET /api/report/ro-revenue-summary` — tính thuế bằng `decimal` (không chia nguyên), **nhân số lượng**
        //   cho cả dịch vụ, lấy biển số **từ phiếu** (`RepairOrder.LicensePlate`), và **không** cắt dòng bằng inner join.
        // ===== 🔴🔴 #861 MÀN MỚI: THỐNG KÊ PHỤ TÙNG THEO PHIẾU — `Ser_RO_Statistic_Part` =====
        // `Service.Report.cs:842-1000` md5 `3a905f13` (159 dòng), LIVE (4 vỏ bọc). **3B**: **KHỚP** máy 150
        // (và `Ser_RO_Statistic_Service` `:491` md5 `4adab057` cũng khớp). Mini **chưa có** ⇒ màn mới.
        //
        // ⚪⚪⚪ **ĐÂY LÀ HÀM LÀM ĐÚNG HAI THỨ MÀ #860 LÀM SAI — VÀ NÓ NẰM CÙNG FILE**
        //   ① **Thuế**: `… + (isnull(si.Factor,0)*isnull(si.Price,0)*isnull(si.Quantity,0)*isnull(si.VAT,0)***0.01**)`
        //      ⇒ nhân `0.01` (**literal thập phân**) thay vì `VAT/**100**` ⇒ **không dính chia nguyên** (#408).
        //      `Ser_RO_Sumary_Revenue` (#860) cách đó `200 dòng lại viết `(1+VAT/100)` ⇒ **cùng một file, hai cách**,
        //      một cách an toàn và một cách nuốt thuế.
        //   ② **Biển số**: `**car**.PlateNo` — lấy từ bảng **XE**, đúng chiếc xe trong phiếu; còn #860 lấy `cus.PlateNo`
        //      từ bảng **khách**. ⇒ Khi cần mẫu đúng cho hai bẫy ấy, dùng **hàm này** làm mốc.
        //   📌 Đúng tinh thần "lần thứ ba thì đi tìm hàm làm ĐÚNG": phản ví dụ **không** ở đâu xa mà ở **ngay cùng file**.
        //
        // 🔴🔴 **`with(nolock)` Ở MỌI BẢNG — BÁO CÁO TÀI CHÍNH ĐỌC BẨN**
        //   Bảy tham chiếu bảng trong hàm đều `with(nolock)`; **cả file có 61 chỗ**.
        //   ⇒ Đọc bẩn (dirty read): thống kê có thể **đếm cả dòng chưa commit** và **bỏ sót/đếm trùng** dòng đang
        //     bị page-split. Với báo cáo **tiền** thì đây là rủi ro thật, không phải chuyện phong cách.
        //   ⇒ Đối chiếu #860 (`Ser_RO_Sumary_Revenue`) trong **cùng file** lại dùng `--//[mylock]` ⇒ **hai báo cáo,
        //     hai kỷ luật khoá đối lập**. Bổ sung #850 (trộn `nolock`/`[mylock]` trong **cùng một lô lệnh**).
        //
        // 🔴🔴 **`INNER JOIN Ser_Mst_Part` — MẤT DÒNG TRÊN CHÍNH BÁO CÁO PHỤ TÙNG** (luật #410)
        //     `INNER JOIN Ser_ROPartItems si on tsr.ROID = si.ROID`
        //     `INNER JOIN Ser_Mst_Part ss on si.PartID = ss.PartID`
        //   ⇒ Dòng phụ tùng có `PartID` **không còn** trong danh mục (đã xoá — mà `Ser_MST_PartGroup_Delete` ở #839
        //     xoá **không kiểm ràng buộc**) sẽ **biến mất khỏi thống kê**. Đây là báo cáo **thống kê phụ tùng**,
        //     nên mất dòng = **sai tổng**, không chỉ thiếu thông tin.
        //
        // 🔴 **`Quantity` ĐƯỢC DÙNG ĐỂ TÍNH TIỀN NHƯNG KHÔNG ĐƯỢC TRẢ VỀ**: danh sách cột có `si.PartID`, `si.Factor`,
        //   `si.Price`, `si.VAT`, `ss.PartCode`, `ss.VieName`, `Amount` — **không có** `si.Quantity`, dù `Quantity`
        //   nằm trong công thức `Amount`. ⇒ Người dùng thấy **tiền** mà **không thấy số lượng** ⇒ không tự kiểm được.
        // 🔴 **Lặp lại hai lỗi của #860**: `'@FromDate'`/`'@ToDate'` **bake trong nháy** qua `StringUtils.Replace`
        //   (**injection**) và `datediff(day, …, ro.CheckInDate)` đặt **hàm lên cột** (**non-sargable**);
        //   cùng với tiền tố cứng `'**LS-**' + ro.RONO AS RONO`.
        // ⚪ `JOIN Ser_Car` viết thiếu chữ `INNER` trong khi các join khác ghi đủ — **tương đương về ngữ nghĩa**,
        //   chỉ là không nhất quán; ghi để khỏi ai đó tưởng là `LEFT`.
        // 📌 Mini: `GET /api/report/ro-part-statistic` — giữ cách tính thuế **đúng** của nguồn, **trả thêm `quantity`**,
        //   và **không** cắt dòng khi phụ tùng vắng danh mục (đếm riêng số dòng nguồn sẽ bỏ).
        // ===== 🔴🔴🔴 #862 MÀN MỚI: BÁO CÁO PHIẾU KHÔNG PHẢN HỒI — `Ser_RO_Sumary_NotResponding` =====
        // `Service.Report.cs:1001-1133` md5 `b380db99` (133 dòng), LIVE (4 vỏ bọc). **3B**: **KHỚP** máy 150.
        // Mini **chưa có** báo cáo này ⇒ màn mới.
        //
        // 🔴🔴🔴 **BÁO CÁO LỌC CỨNG MỘT TRẠNG THÁI MÀ CHÍNH TẦNG HẰNG GHI LÀ "CHƯA DÙNG"**
        //     SQL: `and ro.Status = '**NORE**'`  (literal, không dùng hằng)
        //     Hằng: `TConst….**NotResponding = "NORE";  // **Chưa dùng****`  ← chú thích **nguyên văn của nguồn**
        //   ⇒ Nếu chú thích ấy đúng, báo cáo này **luôn trả về rỗng** — và không có gì trong hàm nói cho người dùng biết.
        //   ⇒ Nếu chú thích ấy **lỗi thời** (trạng thái nay đã dùng) thì chú thích đang **nói dối** người đọc sau.
        //     Cả hai khả năng đều phải ghi; **không** kết luận là "báo cáo chết" khi chưa đo dữ liệu thật.
        //   📌 Chú thích này có ở **cả hai** cây nguồn (đếm trên máy 150 = 1).
        //
        // 🔴🔴 **CÙNG MÃ `NORE` LẠI NẰM TRONG MỘT HẰNG KHÁC — DƯỚI NGHĨA "HUỶ"**
        //     `public const string **Cancel** = "W4P,HPA,**NORE**";  // Hủy, Hẹn lại`
        //   ⇒ Một hằng **chứa DANH SÁCH ba mã trong MỘT chuỗi**, và `NORE` được xếp vào nhóm **huỷ/hẹn lại**.
        //   ⇒ Vậy `NORE` mang **hai vai** tuỳ nơi đọc: trạng thái riêng "không phản hồi" (báo cáo này) và một phần
        //     của nhóm "huỷ" (`Cancel`). Ai lọc theo `Cancel` sẽ **gộp** phiếu không-phản-hồi vào số liệu huỷ.
        //   📌 Đối chiếu MiniHTC: `Program.cs:25983` đã ghi `RO.Status NOT IN ('CRE','PRT','HPA','NORE','REJ')`
        //     — **danh sách ĐEN** ⇒ ở đó `NORE` bị **loại**. ⇒ Cùng một mã, ba cách đối xử trong ba màn.
        //
        // 🔴🔴 **LẶP LẠI ĐÚNG KHUÔN SAI CỦA #860 — BIỂN SỐ TỪ BẢNG KHÁCH + JOIN CÂM**
        //     `select … , **cus.PlateNo** , …` với `inner JOIN Ser_Customer cus on ro.CusID = cus.CusID`
        //     `inner join ser_Car car on ro.CarID = car.CarID and ro.CusID = car.CusID and ro.DealerCode = car.DealerCode`
        //   ⇒ Bảng xe **được join nhưng KHÔNG một cột nào được dùng** ⇒ join **câm**, chỉ để **lọc**;
        //     phiếu không khớp **bộ ba** `(CarID, CusID, DealerCode)` **biến mất khỏi báo cáo** (#410).
        //   ⇒ Đây là **lần thứ HAI** đúng khuôn ấy (#860 `Ser_RO_Sumary_Revenue`), trong khi **#861**
        //     `Ser_RO_Statistic_Part` — **cùng file** — lấy `car.PlateNo` và dùng cột của `car`.
        //     ⇒ Trong **một file** có **hai** hàm sai và **một** hàm đúng cùng một chi tiết.
        //   🔴 `inner JOIN Ser_Customer cus` ở đây **chỉ nối `CusID`**, **không** nối `DealerCode` — khác `Ser_RO_Statistic_Part`
        //     (`on ro.CusID=cus.CusID and ro.DealerCode=cus.DealerCode`) ⇒ khách trùng `CusID` giữa hai đại lý sẽ **nhân dòng**.
        //
        // 🔴 **Lặp lại ba lỗi đã ghi**: `'@FromDate'`/`'@ToDate'` **bake trong nháy** (injection) · `datediff(day, …, ro.CheckInDate)`
        //   đặt **hàm lên cột** (non-sargable) · tiền tố cứng `'**LS-**' + ro.RONO AS RONO`.
        // ⚪ Dùng `--//[mylock]` (không phải `with(nolock)` như #861) ⇒ **cùng file, hai kỷ luật khoá** — đã ghi ở #349.
        // ⚪ `inner JOIN` / `inner join` viết hoa-thường lẫn lộn trong cùng câu — vô hại, ghi để khỏi ai tưởng khác nghĩa.
        // 📌 Mini: `GET /api/report/ro-not-responding` — lọc theo **hằng** (không literal), **không** cắt dòng bằng join câm,
        //   nối khách **có** chiều đại lý, và **báo rõ** khi tập kết quả rỗng vì trạng thái chưa từng được dùng.
        // ===== 🔴🔴🔴 #863 PARITY: CHUYỂN TRẠNG THÁI PHIẾU NHẬP — `SerStockInStatusUpdateTo*` =====
        // Mini đã có `POST /api/stockins/{stockInId}/status` ⇒ **vòng parity, KHÔNG tăng bộ đếm màn**.
        //   `Inventory.StockIn.cs:3429 …ToExecuting` md5 `ef308486` (160 dòng) · `:3589 …ToPending` `b76f3f18` (158)
        //   · `:3747 …ToFinished` `a1d99202` (**400**) · `:4147 …ToFinished_New20200118` `47c64b4a` (388)
        //   · helper `UpdateStockInStatus` `:3349` `dce7c406`.
        //
        // 🔴🔴 **ĐỊNH TUYẾN TÁCH ĐÔI — LẦN THỨ BA CỦA KHUÔN #333/#845**
        //   `HTCWSCarSv/WSCarSv.asmx.cs` + `.20210208` + `.20210412` → `_biz.SerStockInStatusUpdateToFinished**_New20200118**`
        //   `TERP.WSCarSv/App_Code/WSCarSv.cs`                        → `_biz.SerStockInStatusUpdateToFinished` (**bản thường**)
        //   (cả bốn vỏ bọc đều trỏ `…ToFinishedAdjustment` chung).
        //   ⇒ Ba cụm đã gặp khuôn này: `Ser_Mst_Model_*` (#845) · `SerEngineer*` (#849) · **`SerStockInStatusUpdateToFinished`**
        //     (đây) ⇒ **đủ ba** ⇒ đây **là** khuôn của tầng, không còn là cá biệt: **`TERP.WSCarSv` bị bỏ lại ở thế hệ cũ**.
        //
        // 🔴🔴🔴 **"ĐỔI TRẠNG THÁI" THỰC RA GHI ĐÈ TOÀN BỘ PHIẾU**
        //   Cả `…ToExecuting` lẫn `…ToPending` gọi `UpdateStockIn(_dbDealer, strSupplierID, strDealerCode, strStockInID,`
        //   `strStockInNo, strStockInType, strStockInDate, strStatus, strDescription, strStaffID, strDriverName,`
        //   `strDrivingLicense, strDriverID, strTruckNo, strBillNo, strAdjustmentBy, strAdjustmentDate,`
        //   `strAdjustmentNote, strOldStockInID, **dsStockInDetail**, …)` **trước** khi đổi trạng thái.
        //   ⇒ Một lời gọi mang tên *"chuyển sang Đang thực hiện"* **ghi lại toàn bộ `19 trường + cả DataSet chi tiết**
        //     bằng dữ liệu client gửi lên. Client gửi thiếu trường nào ⇒ trường đó bị **ghi đè theo giá trị gửi lên**
        //     (họ #852: mọi cột luôn nằm trong danh sách ghi).
        //   ⇒ Đây là lý do `Raise`=0/`SaveData`=0 đo được trong thân hai hàm ấy **không** nói lên điều gì — **toàn bộ**
        //     việc ghi và guard nằm trong hai helper (`UpdateStockIn`, `UpdateStockInStatus`) ⇒ đúng họ #328.
        //
        // 🔴🔴 **HẰNG DÙNG SAI HỌ — LẦN THỨ HAI SAU #842**
        //   `private ArrayList UpdateStockInStatus(…, string strStatus, string **strIsRevert**, …)`
        //     `…ToExecuting` truyền `UpdateStockInStatus(…, TConst.Ser_Inv_StockIn.Executing, **TConst.Flag.Inactive**, …)`
        //     `…ToPending`   truyền `UpdateStockInStatus(…, TConst.Ser_Inv_StockIn.Pending,   **TConst.Flag.Active**,   …)`
        //   ⇒ Tham số tên `strIsRevert` là một **cờ đúng/sai** (*có phải lùi trạng thái không*), nhưng giá trị truyền vào
        //     lấy từ họ hằng của **cột trạng thái** `Flag.Active`/`Flag.Inactive` — **đúng y bẫy #842**
        //     (`strFlagExistToCheck` nhận `Flag.Active`). Mở hằng: `Active = "1"`, `Inactive = "0"`, và `Yes = Active`,
        //     `No = Inactive` ⇒ **bốn tên, hai giá trị**; đọc chữ ký sẽ tưởng đang bật/tắt một trạng thái.
        //   ⇒ **Hai ca** ⇒ chưa đủ ba để gọi là khuôn tầng, nhưng đã đủ để **luôn mở hằng ra khi thấy tham số cờ**.
        //
        // 🔴🔴 **KHÁC BIỆT NGHIỆP VỤ THẬT THỨ SÁU GIỮA HAI CÂY — CÓ CHỮ KÝ VÀ NGÀY**
        //   `UpdateStockInStatus` lệch md5 (`dce7c406` laptop vs `858a171e` máy 150); diff chuẩn hoá cho thấy bản
        //   `V20.2023.Release` **thêm**:
        //     `//2025-01-24: dongnt: StockInDate lấy theo thời gian duyệt F`
        //     `if (StringEqual(TConst.Ser_Inv_StockIn.Finished, strStatus))`
        //     `{ dt_Inv_StockIn.Rows[0]["StockInDate"] = DateTime.Now.ToString("yyyy-MM-dd"); }`
        //   và `alColumnEffective.Add("**StockInDate**");` (**vô điều kiện**).
        //   ⇒ Trên bản mới, **ngày nhập kho bị ghi đè thành ngày DUYỆT** khi phiếu chuyển sang `Finished`.
        //     Mọi báo cáo lọc/nhóm theo `StockInDate` **đổi kết quả** giữa hai bản. Đây là **thay đổi nghiệp vụ có chủ ý**
        //     (có chú thích, có ngày, có tên người) — không phải lỗi — nhưng **phải biết bản nào đang chạy** mới đọc
        //     đúng số liệu.
        //   🔴 `alColumnEffective.Add("StockInDate")` nằm **ngoài** `if` ⇒ kể cả chuyển sang trạng thái **khác**,
        //     cột ấy vẫn nằm trong danh sách ghi (ghi lại giá trị cũ — vô hại hôm nay, là mìn nếu ai sửa nhánh).
        // ⚠️ **CÒN NỢ**: hai hàm `…ToFinished` (thường `a1d99202` vs `675b6437`; `_New20200118` `47c64b4a` vs `e26f7b17`)
        //   **cũng lệch md5 giữa hai cây** — **chưa diff, chưa kết luận gì về chúng**.
        // ⚪ Guard thật nằm trong `UpdateStockInStatus`: `CheckExistStockIn(dbAction, …)` rồi
        //   `CheckStockInNotPendingExecuting(currentStatus)` và, nếu đang `Pending`, thêm `CheckStockInNotExecuting(…)`
        //   ⇒ **có** kiểm trạng thái hiện tại trước khi chuyển — khác hẳn #858 (`Ser_Inv_Quote_Update` ghi `Status` vô điều kiện).
        // 📌 Mini: thêm endpoint tra cứu định tuyến + bảng chuyển trạng thái để không ai port nhầm thế hệ.
        // ===== ⛔🔴🔴 #864 TRẢ NỢ #863 — VÀ SỬA LẠI CHÍNH #863: CÓ **THẾ HỆ THỨ BA** CHỈ TỒN TẠI TRÊN MÁY 150 =====
        // **Vòng trả nợ/parity ⇒ KHÔNG tăng bộ đếm màn.**
        //
        // ✅ **Hai hàm `…ToFinished` KHÔNG hề khác nhau giữa hai cây** — diff chuẩn hoá cho **0 dòng khác biệt**
        //   (`…ToFinished` thường: **400 = 400** dòng, diff rỗng). ⇒ Hai lần "md5 lệch" ghi ở #863 đều là **LỖI ĐO**:
        //   vòng lặp đo phía laptop dùng `B=$(sed -n …)` rồi `echo "$B" | …` trong khi phía 150 dùng `sed -n … | …`
        //   ⇒ đúng cái bẫy đã ghi ở **#331** và phần tinh chỉnh ở **#845**. ⛔ **Rút lại** phần "còn nợ diff" của #863:
        //   **không** có khác biệt nghiệp vụ ở hai hàm ấy.
        //
        // 🔴🔴🔴 **NHƯNG DIFF LẠI LÒI RA THỨ KHÁC: MỘT HÀM CHỈ CÓ TRÊN CÂY `V20.2023.Release`**
        //   Dòng lệch duy nhất ở `…_New20200118` nằm **ngay ranh giới cuối hàm** và hoá ra là chú thích **mở đầu cho
        //   một thành viên MỚI** mà cây laptop **không hề có**:
        //     `// 2023-07-21: HungLD. Đổi cờ khi đã nhập hết số lượng trong đơn hàng TST`
        //     `public DataSet SerStockInStatusUpdateToFinished_New**20230721**(…)`  — **526 dòng**, md5 `ec4d0583`
        //   ⇒ Họ `SerStockInStatusUpdateToFinished` thực tế có **BA** thế hệ, không phải hai.
        //
        // ⛔ **SỬA LẠI BẢNG ĐỊNH TUYẾN CỦA #863** — bảng ấy chỉ đúng cho cây `V20` (laptop). Trên cây `V20.2023.Release`:
        //     `HTCWSCarSv/WSCarSv.asmx.cs` (**bản hiện hành**) → `_New**20230721**`   ← thế hệ **mới nhất**
        //     `HTCWSCarSv/WSCarSv.asmx.**20210208**.cs` và `.**20210412**.cs`      → `_New**20200118**`
        //     `TERP.WSCarSv/App_Code/WSCarSv.cs`                                  → **bản thường**
        //   ⇒ **Ba cổng vào, ba thế hệ, cùng một nghiệp vụ "kết thúc phiếu nhập".**
        //   ⇒ Kết luận #350 (`TERP.WSCarSv` bị bỏ lại) **vẫn đúng, và còn nặng hơn**: trên cây mới nó tụt **HAI** thế hệ.
        //   📌 **Bài học**: bảng định tuyến **phụ thuộc cây nguồn**. Grep `_biz.X` trên **một** cây chỉ cho biết cây đó;
        //     muốn nói "bản nào đang chạy" thì phải grep trên **cây của máy đang phục vụ**.
        //
        // 🔴 **Mục đích của thế hệ 2023-07-21 nằm ngay trong chú thích**: *"Đổi cờ khi đã nhập hết số lượng trong
        //   đơn hàng TST"* ⇒ đây là **thay đổi nghiệp vụ về cờ đơn hàng TST**, không phải refactor.
        //   ⇒ Client đi qua `TERP.WSCarSv` (bản thường) **không** có logic ấy, client đi qua `.20210208`/`.20210412`
        //     cũng **không** — chỉ `WSCarSv.asmx.cs` có. **Chưa đọc thân hàm 526 dòng** nên **chưa** kết luận chi tiết
        //     nó đổi cờ nào; ghi làm **đầu mối cần đọc riêng**.
        // 📌 Mini: endpoint tra cứu ba thế hệ, thay cho bảng hai thế hệ đã ghi ở #863.
        // ===== 🔴🔴🔴 #865 TRẢ NỢ #864: ĐỌC KHỐI MỚI CỦA `SerStockInStatusUpdateToFinished_New20230721` =====
        // **Vòng trả nợ/parity ⇒ KHÔNG tăng bộ đếm màn.** Diff `_New20200118` (387 dòng) → `_New20230721` (526 dòng)
        // trên **cùng cây** `V20.2023.Release`: khác biệt là **một khối 138 dòng** thêm vào cuối, đúng như chú thích
        // `// 2023-07-21: HungLD. Đổi cờ khi đã nhập hết số lượng trong đơn hàng TST`.
        //
        // **Khối mới làm gì** (tóm tắt trung thực):
        //   `strOrderPartNo = StandardizeParam(dt_StockInOrder.Rows[0]["OrderPartNo"]);`  → nếu rỗng thì **bỏ qua**
        //   `Ser_Order_Part_CheckDB(ref …, strOrderPartNo, "", "", "", out dtDB_Ser_Order_Part);`
        //   nếu `OrderPartType == TConst.OrderPartType.**TST**` (`= "TST"`) thì chạy một lô SQL:
        //     `#tbl_QtyStockIn` = tổng `Quantity` đã nhập theo `(OrderPartNo, PartID)` **chỉ lấy phiếu `f.Status = '3'`**
        //     `#tbl_QtyOrd`     = `t.QtyAppr * ISNULL(g.ExchangeRate, 1.0)` từ `Ser_Order_PartDtl` ⋈ `TST_Mst_Exchange_Unit`
        //     `#tbl_Final`      = `QtyOrd - QtyStockIn` → `QtyRemain`
        //     trả **hai** bảng: **toàn bộ** dòng, và dòng có `QtyRemain = '0'`
        //   `if (dtCheckAll.Rows.Count == dtCheckCondition.Rows.Count)` ⇒ `update Ser_Order_Part set OrderPartStatus =`
        //     `TConst.OrderPartStatus.**Finished**` (`= "F"`) trên `_dbMain` + `_dbWH` + (nếu không phải WS chính) `_dbDealer`.
        //
        // 🔴🔴🔴 **NHẬP THỪA THÌ ĐƠN HÀNG KHÔNG BAO GIỜ ĐƯỢC ĐÓNG**
        //   Điều kiện đóng là `and t.QtyRemain = '0'` — **bằng đúng 0**. Nếu kho nhập **nhiều hơn** số đặt
        //   (`QtyStockIn > QtyOrd`) thì `QtyRemain` **âm** ⇒ dòng đó **không** vào `dtCheckCondition` ⇒ hai `Count`
        //   **khác nhau** ⇒ **không đổi cờ**. ⇒ Đơn TST nhập thừa **treo mãi ở trạng thái chưa hoàn thành**.
        //   ⇒ Viết đúng phải là `QtyRemain **<=** 0`.
        //
        // 🔴🔴 **PHÉP TRỪ DÙNG CỘT THÔ TRONG KHI NGAY BÊN CẠNH ĐÃ `ISNULL`**
        //     `, ISNULL(f.QtyStockIn, 0.0) QtyStockIn`
        //     `, (t.QtyOrd - **f.QtyStockIn**) QtyRemain`   ← **không** dùng bản đã `ISNULL`
        //   với `f` là `left join #tbl_QtyStockIn` ⇒ phụ tùng **chưa nhập dòng nào** cho `QtyRemain` = **NULL**.
        //   ⚠️ Hệ quả **hiện tại lại đúng ý**: `NULL` không thoả `= '0'` ⇒ không đếm ⇒ không đóng đơn. Nhưng nó **đúng
        //     một cách tình cờ** — hai cột cạnh nhau, một có `ISNULL` một không; ai "dọn dẹp" cho nhất quán sẽ **đổi hành vi**.
        //
        // 🔴🔴 **`left join TST_Mst_Exchange_Unit` KHÔNG `group by` ⇒ NGUY CƠ NHÂN DÒNG**
        //     `from Ser_Order_PartDtl t left join Ser_MST_Part f on t.PartID = f.PartID`
        //     `left join TST_Mst_Exchange_Unit g on **f.PartCode = g.TSTPartCode**`
        //   Nếu bảng quy đổi có **nhiều dòng** cho một `TSTPartCode`, `#tbl_QtyOrd` **nở dòng** cho cùng `PartID`
        //   ⇒ `dtCheckAll.Rows.Count` **phồng lên** trong khi `#tbl_QtyStockIn` đã `group by` ⇒ hai `Count` lệch
        //   ⇒ **không bao giờ đóng đơn**. (Chưa đo được bảng quy đổi có trùng khoá hay không ⇒ ghi là **nguy cơ**.)
        //
        // 🔴🔴 **`with(nolock)` TRÊN CHÍNH CÂU `UPDATE`**
        //     `update t set t.OrderPartStatus = @strOrderPartStatus from Ser_Order_Part t **with(nolock)** where …`
        //   ⇒ Đặt hint đọc-bẩn lên bảng **đang được ghi**. Cả lô SQL của khối này dùng `with(nolock)` ở **mọi** bảng,
        //     trong khi phần còn lại của tầng dùng `--//[mylock]` ⇒ lại đúng bài học **#349**, lần này **trong cùng một hàm**.
        //
        // 🔴 **MỘT CÂU SQL, HAI KIỂU VIẾT HẰNG**: `and f.Status = '**3**'` (literal) trong khi cùng khối lại dùng
        //   `TConst.OrderPartStatus.Finished` cho cờ kia. Mở hằng: `Ser_Inv_StockIn.Finished = "3"` — **có sẵn hằng**
        //   mà không dùng.
        // 🔴 **GỌI HÀM `…_CheckDB` VỚI MỌI ĐIỀU KIỆN KIỂM ĐỂ RỖNG**: `Ser_Order_Part_CheckDB(ref …, strOrderPartNo,`
        //   `"", "", "", out dtDB_Ser_Order_Part)` ⇒ ba tham số `strFlagExistToCheck` / `strSupplierStatusListToCheck` /
        //   `strStatusListToCheck` đều **rỗng** ⇒ helper **không kiểm gì**, chỉ còn tác dụng **lấy dữ liệu**.
        //   ⇒ Dạng mới: **hàm hình dáng guard được dùng làm getter** — ai đếm `Check*` để suy ra "có guard" sẽ **đếm nhầm**
        //     (bổ sung #328: guard nằm trong helper ⇒ đếm thiếu; **ở đây** gọi helper mà **tắt hết** guard ⇒ đếm thừa).
        //
        // 🔴🔴 **CHÚ THÍCH HẰNG NÓI SAI — ĐỌC THẲNG TỪ `Const.Main.cs`**
        //   `Ser_Inv_StockIn`: `Finished = "3"; // Kết thúc` và `**Reject = "5"; // Kết thúc**` ← `Reject` mà chú thích
        //     ghi *"Kết thúc"*; đúng ra phải là *"Huỷ"*.
        //   `Ser_Inv_StockIn**Type**`: `**Nomarl** = "1"; // Mới tạo` · `StockInAdj = "2"; // Tiến hành` ← đây là lớp
        //     **KIỂU phiếu**, nhưng chú thích **chép nguyên** từ lớp **TRẠNG THÁI** ở trên ⇒ sai hoàn toàn;
        //     và tên hằng `Nomarl` **sai chính tả** (`Normal`), nguyên văn nguồn.
        // 📌 Mini: endpoint tra cứu khối mới + hai cờ liên quan, để ai port `Finished` biết phải kéo theo logic TST.
        app.MapGet("/api/_meta/stockin-finished-tst-orderflag", () => Results.Ok(new
        {
            paysDebtOf864 = "#865 TRA NO #864: da doc khoi moi cua SerStockInStatusUpdateToFinished_New20230721 (diff _New20200118 387 dong -> _New20230721 526 dong tren CUNG cay V20.2023.Release) — khac biet la MOT KHOI 138 DONG them vao cuoi",
            whatTheNewBlockDoes = new[]
            {
                "strOrderPartNo = StandardizeParam(dt_StockInOrder.Rows[0][OrderPartNo]) — neu rong thi BO QUA",
                "Ser_Order_Part_CheckDB(ref ..., strOrderPartNo, rong, rong, rong, out dtDB_Ser_Order_Part)",
                "neu OrderPartType == TConst.OrderPartType.TST (= chuoi TST) thi chay mot lo SQL",
                "#tbl_QtyStockIn = tong Quantity da nhap theo (OrderPartNo, PartID), CHI lay phieu f.Status = 3",
                "#tbl_QtyOrd = t.QtyAppr * ISNULL(g.ExchangeRate, 1.0) tu Ser_Order_PartDtl join TST_Mst_Exchange_Unit",
                "#tbl_Final = QtyOrd - QtyStockIn -> QtyRemain; tra HAI bang: toan bo dong, va dong co QtyRemain = 0",
                "if (dtCheckAll.Rows.Count == dtCheckCondition.Rows.Count) => update Ser_Order_Part set OrderPartStatus = OrderPartStatus.Finished (= F) tren _dbMain + _dbWH + (neu khong phai WS chinh) _dbDealer",
            },
            overReceiptNeverClosesOrder = "#865 NHAP THUA THI DON HANG KHONG BAO GIO DUOC DONG: dieu kien dong la and t.QtyRemain = chuoi 0 — BANG DUNG 0. Neu kho nhap NHIEU HON so dat (QtyStockIn > QtyOrd) thi QtyRemain AM => dong do khong vao dtCheckCondition => hai Count KHAC NHAU => KHONG doi co => don TST nhap thua TREO MAI o trang thai chua hoan thanh. Viet dung phai la QtyRemain <= 0",
            subtractionUsesRawColumnNextToIsnull = "PHEP TRU DUNG COT THO TRONG KHI NGAY BEN CANH DA ISNULL: , ISNULL(f.QtyStockIn, 0.0) QtyStockIn va , (t.QtyOrd - f.QtyStockIn) QtyRemain — KHONG dung ban da ISNULL; f la left join #tbl_QtyStockIn nen phu tung CHUA NHAP DONG NAO cho QtyRemain = NULL. He qua HIEN TAI lai dung y (NULL khong thoa = 0 nen khong dem, khong dong don) nhung DUNG MOT CACH TINH CO — hai cot canh nhau, mot co ISNULL mot khong; ai don dep cho nhat quan se DOI HANH VI",
            exchangeUnitJoinMayMultiplyRows = "left join TST_Mst_Exchange_Unit g on f.PartCode = g.TSTPartCode KHONG group by => neu bang quy doi co NHIEU DONG cho mot TSTPartCode thi #tbl_QtyOrd NO DONG cho cung PartID, trong khi #tbl_QtyStockIn da group by => hai Count lech => KHONG BAO GIO dong don. Chua do duoc bang quy doi co trung khoa hay khong nen ghi la NGUY CO",
            nolockOnTheUpdateStatement = "with(nolock) TREN CHINH CAU UPDATE: update t set t.OrderPartStatus = @strOrderPartStatus from Ser_Order_Part t with(nolock) where ... => dat hint doc-ban len bang DANG DUOC GHI. Ca lo SQL cua khoi nay dung with(nolock) o MOI bang trong khi phan con lai cua tang dung --//[mylock] => lai dung bai hoc #349, lan nay TRONG CUNG MOT HAM",
            oneStatementTwoConstantStyles = "MOT CAU SQL HAI KIEU VIET HANG: and f.Status = chuoi 3 (literal) trong khi cung khoi lai dung TConst.OrderPartStatus.Finished cho co kia. Mo hang: Ser_Inv_StockIn.Finished = 3 — CO SAN HANG ma khong dung",
            checkDbCalledWithAllChecksDisabled = "GOI HAM ..._CheckDB VOI MOI DIEU KIEN KIEM DE RONG: Ser_Order_Part_CheckDB(ref ..., strOrderPartNo, rong, rong, rong, out dt) => ba tham so strFlagExistToCheck / strSupplierStatusListToCheck / strStatusListToCheck deu RONG => helper KHONG KIEM GI, chi con tac dung LAY DU LIEU. DANG MOI: ham hinh dang guard duoc dung lam GETTER — ai dem Check* de suy ra co-guard se DEM NHAM (bo sung #328: guard nam trong helper => dem THIEU; o day goi helper ma TAT HET guard => dem THUA)",
            constantCommentsLie = "CHU THICH HANG NOI SAI (doc thang tu Const.Main.cs): Ser_Inv_StockIn co Finished = 3 // Ket thuc VA Reject = 5 // Ket thuc — Reject ma chu thich ghi Ket thuc, dung ra phai la Huy. Ser_Inv_StockInType co Nomarl = 1 // Moi tao va StockInAdj = 2 // Tien hanh — day la lop KIEU PHIEU nhung chu thich CHEP NGUYEN tu lop TRANG THAI o tren nen sai hoan toan; va ten hang Nomarl SAI CHINH TA (Normal), nguyen van nguon",
            constantsOpened = new[] { "OrderPartType.TST = TST", "OrderPartType.Other = OTHER", "OrderPartStatus.Pending = P", "OrderPartStatus.Approved = A", "OrderPartStatus.Finished = F", "OrderPartStatus.Rejected = R", "Ser_Inv_StockIn.Finished = 3" },
        })).RequireAuthorization();

        app.MapGet("/api/_meta/stockin-finished-generations", () => Results.Ok(new
        {
            paysDebtOf863 = "#864 TRA NO #863: da diff chuan hoa hai ham ...ToFinished giua hai cay",
            retracts863MeasurementClaim = "RUT LAI phan con-no-diff cua #863: hai ham ...ToFinished KHONG he khac nhau giua hai cay — diff chuan hoa cho 0 dong khac biet (ban thuong 400 = 400 dong). Hai lan md5 lech deu la LOI DO: vong lap do phia laptop dung B=$(sed -n ...) roi echo \"$B\" | ... trong khi phia 150 dung sed -n ... | ... => dung cai bay da ghi o #331 va phan tinh chinh o #845",
            thirdGenerationExistsOnlyOn150 = "NHUNG DIFF LAI LOI RA THU KHAC: dong lech duy nhat o ..._New20200118 nam NGAY RANH GIOI cuoi ham va hoa ra la chu thich MO DAU cho mot thanh vien MOI ma cay laptop KHONG he co: // 2023-07-21: HungLD. Doi co khi da nhap het so luong trong don hang TST — public DataSet SerStockInStatusUpdateToFinished_New20230721(...) 526 dong, md5 ec4d0583 => ho SerStockInStatusUpdateToFinished thuc te co BA the he, khong phai hai",
            routingOnV20Laptop = new[]
            {
                "HTCWSCarSv/WSCarSv.asmx.cs + .20210208 + .20210412 -> _New20200118",
                "TERP.WSCarSv/App_Code/WSCarSv.cs -> ban thuong",
            },
            routingOnV20_2023Release = new[]
            {
                "HTCWSCarSv/WSCarSv.asmx.cs (ban hien hanh) -> _New20230721  <- the he MOI NHAT",
                "HTCWSCarSv/WSCarSv.asmx.20210208.cs va .20210412.cs -> _New20200118",
                "TERP.WSCarSv/App_Code/WSCarSv.cs -> ban thuong",
            },
            correctsRoutingTableOf863 = "SUA LAI bang dinh tuyen cua #863 — bang ay CHI DUNG cho cay V20 (laptop). Tren cay V20.2023.Release co BA CONG VAO, BA THE HE cho cung mot nghiep vu ket thuc phieu nhap. Ket luan #350 (TERP.WSCarSv bi bo lai) VAN DUNG va con NANG HON: tren cay moi no tut HAI the he",
            routingTableDependsOnSourceTree = "BAI HOC: bang dinh tuyen PHU THUOC CAY NGUON. Grep _biz.X tren MOT cay chi cho biet cay do; muon noi ban nao dang chay thi phai grep tren CAY CUA MAY DANG PHUC VU",
            purposeOfNewestGeneration = "muc dich cua the he 2023-07-21 nam ngay trong chu thich: Doi co khi da nhap het so luong trong don hang TST => day la THAY DOI NGHIEP VU ve co don hang TST, khong phai refactor. Client di qua TERP.WSCarSv (ban thuong) KHONG co logic ay, client di qua .20210208/.20210412 cung KHONG — chi WSCarSv.asmx.cs co",
            notYetRead = "CHUA DOC than ham 526 dong nen CHUA ket luan chi tiet no doi co nao — DAU MOI CAN DOC RIENG",
        })).RequireAuthorization();

        app.MapGet("/api/_meta/stockin-status-routing", () => Results.Ok(new
        {
            routing = new[]
            {
                "HTCWSCarSv/WSCarSv.asmx.cs + .20210208 + .20210412 -> _biz.SerStockInStatusUpdateToFinished_New20200118",
                "TERP.WSCarSv/App_Code/WSCarSv.cs -> _biz.SerStockInStatusUpdateToFinished (ban thuong)",
                "ca bon vo boc -> _biz.SerStockInStatusUpdateToFinishedAdjustment (chung)",
            },
            thirdOccurrenceMakesItAPattern = "#863: BA cum da gap khuon dinh tuyen tach doi nay — Ser_Mst_Model_* (#845), SerEngineer* (#849), SerStockInStatusUpdateToFinished (day) => DU BA => day LA khuon cua tang, khong con la ca biet: TERP.WSCarSv bi BO LAI o the he cu trong khi HTCWSCarSv da chuyen sang ban _New",
            statusChangeRewritesWholeRecord = "DOI TRANG THAI THUC RA GHI DE TOAN BO PHIEU: ca ...ToExecuting lan ...ToPending goi UpdateStockIn(_dbDealer, strSupplierID, strDealerCode, strStockInID, strStockInNo, strStockInType, strStockInDate, strStatus, strDescription, strStaffID, strDriverName, strDrivingLicense, strDriverID, strTruckNo, strBillNo, strAdjustmentBy, strAdjustmentDate, strAdjustmentNote, strOldStockInID, dsStockInDetail, ...) TRUOC khi doi trang thai => mot loi goi mang ten chuyen sang Dang thuc hien ghi lai toan bo `19 truong + ca DataSet chi tiet bang du lieu client gui len (ho #852)",
            whyRaiseCountIsMisleadingHere = "day la ly do Raise=0 / SaveData=0 do duoc trong than hai ham ay KHONG noi len dieu gi — toan bo viec ghi va guard nam trong hai helper (UpdateStockIn, UpdateStockInStatus) => dung ho #328",
            constantFromWrongFamilySecondCase = "HANG DUNG SAI HO — LAN THU HAI SAU #842: UpdateStockInStatus(..., string strStatus, string strIsRevert, ...) nhung ...ToExecuting truyen TConst.Flag.Inactive va ...ToPending truyen TConst.Flag.Active cho tham so strIsRevert. Tham so do la mot CO dung/sai (co phai lui trang thai khong) nhung gia tri lay tu ho hang cua COT TRANG THAI — dung y bay #842 (strFlagExistToCheck nhan Flag.Active). Mo hang: Active = 1, Inactive = 0, va Yes = Active, No = Inactive => BON TEN, HAI GIA TRI; doc chu ky se tuong dang bat/tat mot trang thai. HAI ca — chua du ba de goi la khuon tang nhung du de LUON MO HANG RA khi thay tham so co",
            sixthRealTreeDivergenceWithSignature = "KHAC BIET NGHIEP VU THAT THU SAU giua hai cay, CO CHU KY VA NGAY: UpdateStockInStatus lech md5 (dce7c406 laptop vs 858a171e may 150); diff chuan hoa cho thay ban V20.2023.Release THEM //2025-01-24: dongnt: StockInDate lay theo thoi gian duyet F roi if (StringEqual(TConst.Ser_Inv_StockIn.Finished, strStatus)) { dt_Inv_StockIn.Rows[0][StockInDate] = DateTime.Now.ToString(yyyy-MM-dd); } va alColumnEffective.Add(StockInDate) VO DIEU KIEN => tren ban moi, NGAY NHAP KHO BI GHI DE THANH NGAY DUYET khi phieu chuyen sang Finished. Moi bao cao loc/nhom theo StockInDate DOI KET QUA giua hai ban. Day la thay doi nghiep vu CO CHU Y (co chu thich, co ngay, co ten nguoi) — khong phai loi — nhung PHAI BIET BAN NAO DANG CHAY moi doc dung so lieu",
            effectiveColumnAddedOutsideIf = "alColumnEffective.Add(StockInDate) nam NGOAI if => ke ca chuyen sang trang thai KHAC, cot ay van nam trong danh sach ghi (ghi lai gia tri cu — vo hai hom nay, la min neu ai sua nhanh)",
            stillOwedDiff = "CON NO: hai ham ...ToFinished (thuong a1d99202 vs 675b6437; _New20200118 47c64b4a vs e26f7b17) CUNG LECH md5 giua hai cay — CHUA DIFF, CHUA KET LUAN gi ve chung",
            positiveStatusGuardsExist = "AM TINH: guard that nam trong UpdateStockInStatus — CheckExistStockIn(dbAction, ...) roi CheckStockInNotPendingExecuting(currentStatus) va, neu dang Pending, them CheckStockInNotExecuting(...) => CO kiem trang thai hien tai truoc khi chuyen, khac han #858 (Ser_Inv_Quote_Update ghi Status vo dieu kien)",
            twoMachinesVerified863 = "md5 KHOP may 150: ...ToExecuting ef308486, ...ToPending b76f3f18; UpdateStockInStatus LECH va da diff (xem tren)",
        })).RequireAuthorization();

        app.MapGet("/api/report/ro-not-responding", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode) =>
        {
            const string StatusNotResponding = "NotResponding";   // HANG, khong literal NORE
            var dl = (dealerCode ?? "").Trim();
            var rows = await db.RepairOrders.Where(x => x.OrgId == t.OrgId)
                .Where(x => fromDate == null || (x.CheckInDate != null && x.CheckInDate >= fromDate))
                .Where(x => toDate == null || (x.CheckInDate != null && x.CheckInDate < toDate!.Value.AddDays(1)))
                .Where(x => x.Status == StatusNotResponding)
                .Select(x => new { x.Id, x.RONo, x.LicensePlate, x.CusName, x.CheckInDate, x.Creator, x.CusRequest })
                .ToListAsync();
            var totalInRange = await db.RepairOrders.CountAsync(x => x.OrgId == t.OrgId
                && (fromDate == null || (x.CheckInDate != null && x.CheckInDate >= fromDate))
                && (toDate == null || (x.CheckInDate != null && x.CheckInDate < toDate!.Value.AddDays(1))));
            return Results.Ok(new
            {
                fromDate, toDate, dealerCode = dl.Length > 0 ? dl : null,
                count = rows.Count, totalRepairOrdersInRange = totalInRange,
                items = rows.Select(r => new
                {
                    roNo = r.RONo, plateNo = r.LicensePlate,   // tu PHIEU, khong phai tu bang khach
                    r.CusName, r.CheckInDate, r.Creator, r.CusRequest,
                }),
                emptyBecauseStatusNeverUsed = rows.Count == 0 && totalInRange > 0,
                sourceFiltersAStatusMarkedUnused = "#862: SQL loc cung and ro.Status = (nhay)NORE(nhay) (literal, khong dung hang) trong khi hang TConst....NotResponding = NORE mang chu thich NGUYEN VAN cua nguon la Chua dung. Neu chu thich ay DUNG thi bao cao nay LUON TRA VE RONG va khong gi trong ham noi cho nguoi dung biet; neu chu thich LOI THOI (trang thai nay da dung) thi chu thich dang NOI DOI nguoi doc sau. CA HAI kha nang deu phai ghi — KHONG ket luan bao cao chet khi chua do du lieu that. Chu thich nay co o CA HAI cay nguon (dem tren may 150 = 1)",
                sameCodeAlsoMeansCancel = "CUNG MA NORE LAI NAM TRONG MOT HANG KHAC DUOI NGHIA HUY: public const string Cancel = W4P,HPA,NORE; // Huy, Hen lai — mot hang CHUA DANH SACH BA MA TRONG MOT CHUOI, va NORE duoc xep vao nhom huy/hen lai => NORE mang HAI VAI tuy noi doc; ai loc theo Cancel se GOP phieu khong-phan-hoi vao so lieu huy. Doi chieu MiniHTC Program.cs:25983 da ghi RO.Status NOT IN (CRE,PRT,HPA,NORE,REJ) — danh sach DEN, o do NORE bi LOAI => cung mot ma, BA cach doi xu trong ba man",
                repeatsWrongTemplateOf860 = "LAP LAI DUNG KHUON SAI CUA #860: select ..., cus.PlateNo ... voi inner JOIN Ser_Customer cus on ro.CusID = cus.CusID va inner join ser_Car car on ro.CarID = car.CarID and ro.CusID = car.CusID and ro.DealerCode = car.DealerCode — bang XE duoc join nhung KHONG mot cot nao duoc dung => JOIN CAM, chi de LOC; phieu khong khop BO BA (CarID, CusID, DealerCode) BIEN MAT khoi bao cao (#410). Day la LAN THU HAI dung khuon ay, trong khi #861 Ser_RO_Statistic_Part — CUNG FILE — lay car.PlateNo va dung cot cua car => trong MOT FILE co HAI ham sai va MOT ham dung cung mot chi tiet",
                customerJoinMissesDealerScope = "inner JOIN Ser_Customer cus o day CHI noi CusID, KHONG noi DealerCode — khac Ser_RO_Statistic_Part (on ro.CusID=cus.CusID and ro.DealerCode=cus.DealerCode) => khach trung CusID giua hai dai ly se NHAN DONG",
                repeatsThreeKnownBugs = "lap lai ba loi da ghi: (nhay)@FromDate(nhay)/(nhay)@ToDate(nhay) BAKE TRONG NHAY (injection) · datediff(day, ..., ro.CheckInDate) dat HAM LEN COT (non-sargable) · tien to cung LS- + ro.RONO AS RONO",
                positiveUsesMylock = "AM TINH: dung --//[mylock] (khong phai with(nolock) nhu #861) => cung file, hai ky luat khoa — da ghi o bai hoc #349",
                twoMachinesVerified862 = "md5 chuan hoa b380db99 KHOP may 150",
            });
        }).RequireAuthorization();

        // ===== 🔴🔴🔴 #867 MÀN MỚI: DOANH THU THEO KỸ THUẬT VIÊN — `Ser_RO_ReportResult_Revenue_ByEngineer` =====
        // `Service.Report.cs:6035-6211` md5 `24422406` (177 dòng), LIVE (4 vỏ bọc). **3B**: **KHỚP** máy 150
        // (kèm `…_ByRO` `:1614` `e7b37b93` cũng khớp). BƯỚC 2 grep **cả hai** kiểu (luật #357): tên hàm ra 2 hit
        // (chỉ là ghi chú ở #675 về bản `_WH`), đường dẫn `revenue-by-engineer` ra **0** ⇒ **màn mới**.
        //
        // 🔴🔴🔴 **`select DISTINCT` TRÊN BÁO CÁO TIỀN — NUỐT DÒNG TRÙNG HỢP LỆ**
        //     `select **distinct** 'LS-'+ro.RONo RONo, car.PlateNo, cus.CusName, …, sri.Price,`
        //     `       isnull(sri.Price*sri.Factor*(1+sri.VAT/100), 0) as PriceAfterVAT, …, se.EngineerName, sms.SerName, 0 SumCost`
        //   ⇒ Một phiếu có **hai hạng mục dịch vụ giống hệt nhau** (cùng dịch vụ, cùng giá, cùng KTV — chuyện bình thường
        //     khi làm lại/làm hai lần) sẽ bị `distinct` **gộp thành một dòng** ⇒ **mất doanh thu**, im lặng.
        //   ⇒ `distinct` ở đây rõ ràng dùng để **chữa cháy việc nở dòng** do chuỗi `inner join`, nhưng nó chữa bằng cách
        //     **xoá cả dòng thật**.
        //
        // 🔴🔴 **NỞ DÒNG THEO SỐ KTV, VÀ TIỀN KHÔNG ĐƯỢC CHIA**
        //     `INNER JOIN Ser_ROServiceItemsEngineer srie ON srie.ItemID = sri.ItemID AND srie.SerID = sri.SerID`
        //     `                                           AND srie.ROID = sri.ROID`
        //     `INNER JOIN Ser_Engineer se ON se.EngineerID = srie.EngineerID`
        //   ⇒ Một hạng mục do **N kỹ thuật viên** cùng làm ⇒ **N dòng**, mỗi dòng mang **NGUYÊN** `PriceAfterVAT`.
        //     `distinct` **không** cứu được vì `se.EngineerName` khác nhau.
        //   ⇒ Ai `sum(PriceAfterVAT)` để ra tổng doanh thu sẽ **cộng gấp N lần**. Muốn dùng cho năng suất KTV thì tiền
        //     phải **chia cho số KTV** (hoặc theo tỷ lệ công) — nguồn **không** làm.
        //
        // 🔴🔴🔴 **`sri.VAT/100` — CHIA NGUYÊN, CA THỨ HAI TRONG CÙNG FILE**
        //   `(1 + sri.**VAT/100**)` ⇒ `VAT` kiểu nguyên thì `10/100 = 0` ⇒ **mất thuế** (#408).
        //   ⇒ Trong **một file** `Service.Report.cs` nay đã có: `/100` ở `Ser_RO_Sumary_Revenue` (#860) và ở **đây**;
        //     `*0.01` (đúng) ở `Ser_RO_Statistic_Part` (#861). ⇒ **Hai sai, một đúng, cùng một file.**
        //
        // 🔴🔴 **CỘT CHI PHÍ LÀ HẰNG SỐ 0**: `, **0 SumCost**` — báo cáo tên *ReportResult* (kết quả) có cột `SumCost`
        //   nhưng **luôn bằng 0** ⇒ mọi phép "lãi = doanh thu − chi phí" dựa trên cột này cho ra **lãi = doanh thu**.
        //   ⇒ Cột **chưa được cài đặt** nhưng vẫn xuất hiện trong kết quả như thể có nghĩa.
        //
        // 🔴🔴 **HAI BÁO CÁO DOANH THU, HAI TẬP TRẠNG THÁI KHÁC NHAU**
        //     đây: `and ro.Status **in ('FNS','PAID')**`     ·     #860 `Ser_RO_Sumary_Revenue`: `and ro.status=**'FNS'**`
        //   ⇒ Cùng gọi là "doanh thu" nhưng **tập phiếu khác nhau** ⇒ hai báo cáo **không bao giờ khớp tổng**,
        //     và không có gì trong tên hay tham số nói cho người dùng biết. Cả hai đều dùng **literal**, không dùng hằng.
        //
        // ⚪⚪ **HAI THỨ HÀM NÀY LÀM ĐÚNG** (đối lập với #860/#861/#862 cùng file):
        //   ① **Ngày được THAM SỐ HOÁ**, không bake: `BuildClause("and", "ro.CheckInDate", strDateCheckInConditonList,`
        //      `"@p", ref alParamsCoupleSql)` và tương tự cho `ro.PaidCreatedDate`, `ro.DealerCode` ⇒ **không** có
        //      `'@FromDate'` trong nháy, **không** `datediff` trên cột ⇒ **không injection, không non-sargable**.
        //   ② **Biển số lấy từ bảng XE**: `car.PlateNo`, và `inner join ser_car` ở đây **có dùng cột** ⇒ không phải join câm.
        //   ⇒ Khi cần mẫu đúng cho việc **lọc ngày**, dùng **hàm này**; cho **thuế** và **biển số**, dùng #861.
        // 🔴 `INNER JOIN Ser_MST_Service sms` — join danh mục ⇒ hạng mục có `SerID` đã bị xoá khỏi danh mục **biến mất**
        //   khỏi báo cáo (#410), đúng như #861 với `Ser_Mst_Part`.
        // 📌 Mini: `GET /api/report/revenue-by-engineer` — **không** `distinct`, **chia** tiền theo số KTV của hạng mục,
        //   tính thuế bằng `decimal`, và trả kèm số dòng mà `distinct` của nguồn sẽ nuốt.
        // ===== 🔴🔴🔴 #868 MÀN MỚI: LÃI/LỖ THEO PHIẾU SỬA CHỮA — `Ser_RO_ReportResult_Revenue_ByRO` =====
        // `Service.Report.cs:1614-1922` md5 `e7b37b93` (309 dòng), LIVE (4 vỏ bọc). **3B**: **KHỚP** máy 150.
        // BƯỚC 2 (luật #357): tên hàm **0** hit thật (2 hit kia là ghi chú của #675 về bản `_WH`), đường dẫn
        // `revenue-by-ro` / `result-revenue` = **0** ⇒ màn mới.
        // Công thức cuối: `(SerPrice + PartOut − **PartIn** − **SumCost**) Profit`.
        //
        // 🔴🔴🔴 **GIÁ VỐN = 0 KHI ĐẠI LÝ KHÔNG DÙNG FIFO — DÒNG TÍNH THẬT BỊ COMMENT**
        //     `case when (select paramvalue from mst_param where dealercode='@DealerCode'`
        //     `          and paramcode='MCC' and paramtype='MCC') = 'FIFO'`
        //     `     then isnull(sidd.Price, 0)`
        //     `     Else **'0'** -- isnull(dbo.**GetAverageCost**('@DealerCode', sidd.PartID, isnull(spp.StockOutDateTime, spp.StockOutTime)), 0)`
        //   ⇒ Nhánh `Else` trả **`'0'`**, còn lời gọi `GetAverageCost` — thứ **thực sự** tính giá vốn bình quân —
        //     **đang bị comment**. Port **dòng ACTIVE** ⇒ đại lý cấu hình phương pháp **bình quân** (không FIFO) có
        //     **giá vốn phụ tùng = 0** ⇒ `Profit` = **toàn bộ doanh thu**.
        //   ⇒ Đây là **tham số `Mst_Param` `ParamType='MCC'`** mà MiniHTC đã ghi ở khối `#…` trước đó
        //     (`SerMethodCostCapital.Average` / `.FIFO`) ⇒ **một dòng comment quyết định toàn bộ con số lãi/lỗ**.
        //   🔴 `Else '0'` còn là **chuỗi** trong biểu thức số (`then isnull(sidd.Price,0)` là numeric) ⇒ `case` trả kiểu
        //     hỗn hợp, SQL Server phải ép kiểu.
        //
        // 🔴🔴 **`SumCost` LÀ HẰNG SỐ 0 NHƯNG VẪN NẰM TRONG CÔNG THỨC**: `, **0 SumCost**` rồi `… − SumCost` ⇒
        //   **phép trừ vô nghĩa**. Khác #867 ở chỗ: ở đó `SumCost` chỉ là cột thừa; ở đây nó **tham gia công thức lãi**,
        //   nên người đọc tưởng giá vốn đã được trừ **hai lần** (`PartIn` và `SumCost`) trong khi thực tế chỉ **một**.
        //
        // ⚪⚪ **THUẾ Ở ĐÂY TÍNH ĐÚNG — VÀ TRÁI HẲN ANH EM CÙNG HỌ**
        //   Cả ba chỗ đều dùng `**VAT*0.01**`:
        //     `sum(Price*Factor + Price*Factor***VAT*0.01**)` (dịch vụ) ·
        //     `sum(p.ROPAPrice*p.ROPAQuantity*p.Factor + p.ROPAPrice*p.ROPAQuantity***p.ROPAVAT*0.01***p.Factor)` (phụ tùng ra) ·
        //     `sum(p.Price*p.SOQuantity + p.Price*p.SOQuantity***p.VAT*0.01**)` (phụ tùng vào)
        //   ⇒ Trong **cùng một họ** `Ser_RO_ReportResult_Revenue_*`: **anh em `_ByEngineer` (#867) dùng `VAT/100`**
        //     (**chia nguyên, mất thuế**) còn **`_ByRO` (đây) dùng `*0.01`** (đúng). ⇒ Hai báo cáo cùng họ, cùng file,
        //     **hai công thức thuế khác nhau** ⇒ số liệu không thể đối chiếu.
        //
        // 🔴🔴 **DỊCH VỤ KHÔNG NHÂN SỐ LƯỢNG, PHỤ TÙNG THÌ CÓ** — lặp lại đúng bất đối xứng của #860:
        //   dịch vụ `Price*Factor*(…)` **thiếu `Quantity`**; phụ tùng có `ROPAQuantity` / `SOQuantity`.
        //
        // 🔴🔴 **BAKE `'@DealerCode'` — VÀ CHỈ MỘT ĐẠI LÝ MỖI LẦN GỌI**
        //   `and ro.DealerCode=**'@DealerCode'**` (4 chỗ trong hàm) cùng `'@FromDate'`/`'@ToDate'` ⇒ **bake trong nháy**
        //   ⇒ **injection** (họ #846/#860); và `datediff(day, …, ro.PaidCreatedDate)` ⇒ **non-sargable**.
        //   ⇒ Khác `_ByEngineer` (#867) dùng `BuildClause("and", "ro.DealerCode", strDealerCodeList, "@p", …)` — **danh sách**
        //     và **tham số hoá**. ⇒ **Hai anh em, hai kiểu lọc đại lý**: một cái nhận **nhiều** đại lý an toàn,
        //     một cái nhận **một** đại lý bằng cách nhúng chuỗi.
        //
        // 🔴 **`and so.Status = '3'`** literal (`Ser_Inv_StockOut.Finished = "3"` có sẵn hằng) — lặp lại #865.
        // 🔴 `inner join Ser_ROPartItems ropa on spp.Roid = ropa.Roid and spp.Partid = ropa.Partid` — **không** nối
        //   `LocationID` trong khi các join lân cận đều có ⇒ cùng phụ tùng ở **nhiều vị trí** có thể **nở dòng** ở `#tbl_partOut`.
        // ⚪ Chú thích nghiệp vụ có thật trong nguồn: `and ro.Status in ('FNS','PAID') ---- issue 980 - báo cáo kết quả`
        //   `kinh doanh hiển thị những báo giá Thanh toán xong, đã giao xe` ⇒ tập trạng thái **giống `_ByEngineer`**,
        //   **khác** `Ser_RO_Sumary_Revenue` (#860, chỉ `'FNS'`).
        // 📌 Mini: `GET /api/report/ro-profit` — tính thuế `decimal`, **nhân số lượng cho cả dịch vụ**, và **nêu rõ**
        //   giá vốn có được tính hay không theo tham số `MCC` (nguồn trả 0 khi không phải FIFO).
        // ===== 🔴🔴🔴 #869 MÀN MỚI: THỐNG KÊ DỊCH VỤ (bản ĐẠI LÝ) — `Ser_RO_Statistic_Service` =====
        // `Service.Report.cs:491-662` md5 `4adab057` (172 dòng), LIVE. **3B**: **KHỚP** máy 150.
        // BƯỚC 2 (luật #357): Mini **chỉ có** `/api/report/ro-service-statistic-**wh**` ⇒ bản **đại lý** là màn mới.
        //
        // 🔴🔴🔴 **HÀM SQL CHUẨN HOÁ TÊN TRẠNG THÁI BỊ COMMENT Ở **CẢ 21 CHỖ** TRONG TẦNG**
        //   Trong báo cáo này: `--, dbo.**ROStatus_GetStatusNameByCode**(ro.Status) StatusName` (bị comment), thay bằng
        //   một `case … when ro.Status in ('CRE','PRT','HRO') then N'Chờ sửa' … end StatusName` **viết thẳng**.
        //   Đếm cả `TERP.BizCarSv`: tên hàm ấy xuất hiện **21 lần** — và **cả 21 lần đều nằm trên dòng bị comment**
        //   (`--, dbo.ROStatus_GetStatusNameByCode(...)`), **0 lần** được gọi thật.
        //   ⇒ Tầng **có** một hàm SQL chuẩn hoá tên trạng thái nhưng **không nơi nào dùng**; mỗi báo cáo **tự chép**
        //     một bảng ánh xạ `case` riêng ⇒ **21 bản sao** của cùng một tri thức nghiệp vụ.
        //   ⇒ Thêm/đổi **một** trạng thái phải sửa **21 chỗ**, và không có gì bảo đảm 21 bản ấy giống nhau.
        //   📌 Đây chính là luật **#358** (dòng comment cạnh dòng active) áp ở **quy mô cả tầng**, và nó **đo được**.
        //
        // ⚪⚪ **`case` Ở ĐÂY CÓ `else` — LÀM ĐÚNG**: `else N'Không xác định'` ⇒ mã lạ vẫn ra chữ, không ra `NULL`.
        //   ⇒ Trái hẳn #837 (`SerCampaign_ListCustomerGet`) nơi `case` **không** có `else` nên mã ngoài {1,2,3} ra `NULL`.
        //   ⇒ **Mẫu đúng** cho việc ánh xạ trạng thái: dùng **hàm này**.
        //
        // 🔴 **BẢNG ÁNH XẠ TRẠNG THÁI ĐẦY ĐỦ Ở ĐÂY** (nguyên văn, port dòng ACTIVE):
        //   `CRE, PRT, HRO → "Chờ sửa"` · `INGA → "Đang sửa"` · `RPRD → "Sửa xong"` · `CEND → "Kiểm tra cuối cùng"`
        //   · `PAID → "Thanh toán xong"` (kèm chú thích `----Issue 981`) · `FNS → "Đã giao xe"` · `REJ → "Lệnh hủy"`
        //   · `**W4P, HPA, NORE** → "Hủy, Hẹn lại"` · `else → "Không xác định"`
        //   ⇒ **Xác nhận #862**: `NORE` ở đây được gộp vào nhóm **huỷ**, đúng như hằng `Cancel = "W4P,HPA,NORE"`.
        //     ⇒ Cùng một mã `NORE` nay đã thấy **ba** cách đối xử: trạng thái riêng (#862 `Ser_RO_Sumary_NotResponding`),
        //     nhóm huỷ (đây + hằng `Cancel`), và **bị loại** khỏi danh sách đen (`Program.cs:25983`).
        //
        // ⚪⚪ **BẢN `_WH` GẦN NHƯ GIỐNG HỆT — VÀ ĐÓ LÀ THÔNG TIN**
        //   Diff chuẩn hoá (bỏ hoa/thường) `Ser_RO_Statistic_Service` ↔ `Ser_RO_Statistic_Service_WH` (`WH.cs:10820`,
        //   md5 `34549d8d`): khác **duy nhất** ở tên hàm/mã lỗi, `_dbDealer` ↔ `_dbWH`, **và một khối**:
        //     bản thường có `---- Clear For Debug:` + `**drop table #tbl_Ser_RO;**`
        //     bản `_WH` **không có** khối đó.
        //   ⚠️ Hệ quả: bảng tạm **không được dọn tường minh** ở bản `_WH`. `#temp` sống theo **phiên**; ADO.NET pooling
        //     thường gửi `sp_reset_connection` khi trả kết nối về pool nên nó **được dọn** — nhưng nếu cùng **một** kết nối
        //     đang mở chạy lô này **hai lần** (ví dụ trong cùng một transaction) thì lần thứ hai gặp
        //     *"There is already an object named '#tbl_Ser_RO'"*. ⇒ Ghi là **rủi ro có điều kiện**, không phải lỗi chắc chắn.
        //   📌 Và đây là **thông tin ngược** đáng giá: `Rpt_Correct_Repair_Rate` vs `_WH` có **ba** khác biệt nghiệp vụ
        //     (đã ghi ở khối `#…` trước), còn cặp này **không có khác biệt nghiệp vụ nào** ⇒ **không phải cặp `_WH` nào
        //     cũng lệch**; phải diff từng cặp.
        //
        // 🔴 **Bốn phép kiểm bắt buộc của #359** cho báo cáo này:
        //   ① **Thuế**: `…*isnull(si.VAT,0)***0.01**` ⇒ **ĐÚNG** (không chia nguyên).
        //   ② **Số lượng**: `isnull(si.Factor,0)*isnull(si.Price,0)` — **không nhân `Quantity`** (giống #860/#868 cho dịch vụ).
        //   ③ **Lọc ngày**: `'@FromDate'`/`'@ToDate'` **bake trong nháy** + `datediff` trên cột ⇒ **injection + non-sargable**.
        //   ④ **Lọc đại lý**: `BuildClauseConditionList("and", "ro.DealerCode", strDealerCodeList, "|")` ⇒ **danh sách**, ổn.
        //   ⇒ Hai đúng, hai sai — **không** giống bất kỳ hàm nào đã đọc trong cùng file, đúng như #359 dự báo.
        // 🔴 `INNER JOIN Ser_Mst_Service ss` ⇒ dịch vụ bị xoá khỏi danh mục làm **mất dòng** (#410), như #861/#867.
        // 🔴 `'LS-'+ro.RONO AS RONO` — tiền tố cứng, lặp lại #860/#861/#862.
        // 📌 Mini: `GET /api/report/ro-service-statistic` (bản đại lý) — thuế `decimal`, lọc ngày **sargable**,
        //   ánh xạ trạng thái dùng **một** bảng dùng chung (không chép), và **không** cắt dòng khi dịch vụ vắng danh mục.
        // ===== 🔴🔴🔴 #870 MÀN MỚI: TỔNG HỢP LỆNH SỬA CHỮA (bản ĐẠI LÝ) — `Ser_RO_Sumary` =====
        // `Service.Report.cs:271-490` md5 `b23eaa7d` (220 dòng), LIVE. **3B**: **KHỚP** máy 150.
        // Mini **chỉ có** `/api/report/ro-summary-**wh**` ⇒ bản đại lý là màn mới (luật #357).
        //
        // ⚪⚪⚪ **LỌC NGÀY Ở ĐÂY LÀ SARGABLE — HÀM DUY NHẤT LÀM ĐÚNG CHUYỆN NÀY TRONG FILE**
        //     `AND ro.CheckInDate >= '@FromDate'`
        //     `AND ro.CheckInDate <= '@ToDate'`
        //   ⇒ **Không** `datediff(day, …, ro.CheckInDate)` ⇒ SQL Server **dùng được index** trên `CheckInDate`.
        //     Trái hẳn #860/#861/#862/#868/#869 — tất cả đều bọc cột trong `datediff`.
        //
        // 🔴🔴🔴 **NHƯNG `<= '@ToDate'` TRÊN CỘT DATETIME ⇒ MẤT NGÀY CUỐI** (luật #415)
        //   `CheckInDate` là `datetime`; `'@ToDate'` được bake dạng `yyyy-MM-dd` ⇒ so sánh thành `<= 2026-09-11 00:00:00`
        //   ⇒ **mọi phiếu tiếp nhận trong ngày cuối** (bất kỳ giờ nào sau nửa đêm) **bị loại khỏi báo cáo**.
        //   ⇒ Viết đúng là `< dateadd(day, 1, @ToDate)`. ⇒ Hàm này **đúng về index nhưng sai về biên** —
        //     còn các hàm `datediff` kia thì **sai về index nhưng đúng về biên** (vì `datediff(day,…)` cắt phần giờ).
        //     **Không hàm nào trong file làm đúng cả hai.**
        //   🔴 Và `'@FromDate'`/`'@ToDate'` vẫn **bake trong nháy** qua `StringUtils.Replace` ⇒ **injection** (họ #846).
        //
        // 🔴🔴🔴 **`VAT/100` — CA THỨ BA TRONG FILE; ĐẾM ĐƯỢC CẢ FILE**
        //     `sum(Price*Quantity*Factor*(1+**VAT/100**)) ROPartItems_SumTotal`
        //     `sum(Price*Factor*(1+**VAT/100**)) ROServiceItems_SumTotal`
        //   Đếm toàn `BizCarSv.Service.Report.cs`: **`VAT/100` = 9 chỗ** · **`VAT*0.01` = 35 chỗ**
        //   (**giống hệt** trên máy 150). ⇒ Cách viết **đúng** áp đảo 35:9, nhưng **9 chỗ vẫn âm thầm mất thuế**
        //     nếu cột `VAT` là kiểu nguyên. Ba hàm đã đọc dùng `/100`: #860, #867, **đây**; ba hàm dùng `*0.01`: #861, #868, #869.
        //
        // 🔴🔴 **TÊN CỘT NÓI DỐI**: `, **Ro.RoNo as SoPhieuThanhToan**` — cột *"Số phiếu thanh toán"* thực ra là
        //   **số phiếu sửa chữa**. Và ngay dòng đầu đã có `'LS-'+ro.RONo RONo` ⇒ **cùng một giá trị xuất hiện HAI LẦN
        //   dưới HAI TÊN**, một bản có tiền tố `LS-`, một bản không ⇒ người dùng đối chiếu hai cột sẽ thấy "khác nhau".
        //
        // 🔴🔴 **BẢNG `Ser_Car` ĐƯỢC JOIN HAI LẦN VỚI HAI BỘ KHOÁ KHÁC NHAU**
        //   ở `#tbl_ro`: `inner join ser_car car on ro.CarID=car.CarID **and ro.CusID=car.CusID and ro.DealerCode=car.DealerCode**`
        //   ở câu chính: `left join Ser_Car **scar** on ro.CarID = scar.CarID`  ← **chỉ** `CarID`
        //   ⇒ Hai lần join cùng một bảng, một lần **bộ ba khoá**, một lần **một khoá**. Nếu `CarID` không duy nhất
        //     xuyên đại lý thì lần join thứ hai **nở dòng**; và các cột `scar_*`, `smm_*`, `TradeMarkNameModel`
        //     có thể thuộc **chiếc xe của đại lý khác**.
        //
        // 🔴 **NỐI CHUỖI KHÔNG `isnull`**: `(tm.TradeMarkName + ' - ' + smm.ModelName) as TradeMarkNameModel`
        //   ⇒ `NULL` ở **một** vế làm **cả chuỗi** thành `NULL` ⇒ xe thiếu nhãn hiệu **hoặc** thiếu model ra **ô trống**,
        //     thay vì hiện phần còn có. Hai `left join` ngay trên đó **cố tình** cho phép NULL, rồi dòng này **phá** ý đó.
        // 🔴 `left join [@strDBName_CommonCenter].[dbo].Ser_MST_Model` ⇒ danh mục model đọc từ **DB trung tâm** (họ #853).
        // ⚪ `case` trạng thái **có `else`** và là **bản sao thứ HAI** của bảng ánh xạ đã đếm ở #869 (21 bản);
        //   chú thích `-------issue 1040` cho biết vì sao `ROStatus_GetStatusNameByCode` bị comment ở chỗ này.
        // ⚪ Hai `left join` vào bảng tạm tổng tiền + `IsNull(…, 0)` ⇒ phiếu không có dòng vẫn ra `Revenue = 0` — **đúng**.
        // ⚪ Khối tính `Revenue` bằng **truy vấn con** nằm ngay đó nhưng **đã bị comment**; bản ACTIVE dùng bảng tạm.
        // 📌 Mini: `GET /api/report/ro-summary` — lọc ngày **vừa sargable vừa đúng biên** (`< ToDate + 1 ngày`),
        //   thuế `decimal`, nối chuỗi có phòng `null`, và **không** join lại bảng xe bằng khoá hẹp hơn.
        // ===== ⛔⚪ #871 QUÉT TRẢ NỢ #360: **ĐO** 21 BẢN SAO `case … StatusName` — CHÚNG **GIỐNG HỆT NHAU** =====
        // **Vòng quét/trả nợ ⇒ KHÔNG tăng bộ đếm màn.**
        //
        // ⛔ **RÚT LẠI DỰ ĐOÁN CỦA CHÍNH #360.** Ở đó tôi viết *"khả năng 21 bản đã lệch nhau là **cao**"*.
        //   Nay **đo thật**: trích 22 dòng sau mỗi site, rút chữ ký `when ro.Status in (…) then N'…'` + nhánh `else`,
        //   rồi `sort | uniq -c`:
        //     laptop `V20`            → **21/21 chữ ký GIỐNG HỆT** (1 nhóm duy nhất)
        //     máy 150 `V20.2023.Release` → **31/31 chữ ký GIỐNG HỆT** (1 nhóm duy nhất)
        //   ⇒ **0 bản lệch.** Dự đoán sai; ghi lại để không ai trích dẫn phần ấy của #360.
        //   📌 Bài học tự soi: câu *"khả năng … là cao"* là **suy đoán**, và luật của chính đợt grind này là **đếm trước**.
        //     Lần này chi phí đếm chỉ là **một vòng lặp shell**.
        //
        // ⚪ **NHƯNG KẾT LUẬN CHÍNH CỦA #869 VẪN NGUYÊN**: hàm SQL `dbo.ROStatus_GetStatusNameByCode` **không nơi nào
        //   gọi thật** — **0/21** trên laptop và **0/31** trên máy 150; mọi site đều là dòng bị comment.
        //   ⇒ Nợ kỹ thuật vẫn thật: đổi **một** trạng thái = sửa **21** (hoặc **31**) chỗ. Chỉ là **hiện tại chúng chưa lệch**.
        //
        // 🔴🔴 **HAI CÂY NGUỒN KHÁC NHAU VỀ QUY MÔ NHÂN BẢN** (bổ sung #352):
        //     laptop `V20`: **21** site / **4** file — `WH.cs` 7 · `ZTemp.cs` 6 · `Service01.cs` 5 · `Service.Report.cs` 3
        //     máy 150      : **31** site / **6** file — `WH.cs` 8 · `ZTemp.cs` 6 · `Service01.cs` 6 · **`Service.RO.cs` 5**
        //                    · **`zzzzCode.cs` 3** · `Service.Report.cs` 3
        //   ⇒ Cây mới có thêm **10** bản sao và **2 file mới** mang khuôn này ⇒ **nhân bản vẫn đang TIẾP DIỄN**,
        //     không phải di sản đóng băng.
        //
        // 📋 **CHỮ KÝ CHUẨN (giống nhau ở cả 52 site của hai cây)** — 8 nhánh + `else`:
        //   `CRE, PRT, HRO → Chờ sửa` · `INGA → Đang sửa` · `RPRD → Sửa xong` · `CEND → Kiểm tra cuối cùng`
        //   · `PAID → Thanh toán xong` · `FNS → Đã giao xe` · `REJ → Lệnh hủy` · `W4P, HPA, NORE → Hủy, Hẹn lại`
        //   · `else → Không xác định`
        //   ⇒ MiniHTC dùng **đúng một** bảng ánh xạ này cho mọi báo cáo (đã áp ở #869/#870), **không** chép lại.
        // ===== 🔴🔴🔴 #873 QUÉT: SO **DANH MỤC HÀM PUBLIC** GIỮA HAI CÂY — LỆCH **168 / 9** =====
        // **Vòng quét ⇒ KHÔNG tăng bộ đếm màn.** Xuất phát từ luật #363 (md5 lệch ⇒ diff đáng làm) và #352
        // (hàm có thể **chỉ tồn tại ở một cây**): thay vì diff từng hàm, **so cả danh mục**.
        // Phương pháp: `grep -rhoE '^[[:space:]]*public[[:space:]]+(DataSet|void|ArrayList|string|int|bool)[[:space:]]+[A-Za-z0-9_]+\('`
        // trên `TERP.BizCarSv` của **cả hai** cây → rút tên → `sort -u` → `comm`.
        //   laptop `V20`               : **2859** hàm
        //   máy 150 `V20.2023.Release` : **3018** hàm
        //   **168** hàm chỉ có trên **150** · **9** hàm chỉ có trên **laptop**
        //
        // 🔴🔴🔴 **CẢ MỘT SỐ PHÂN HỆ VẮNG MẶT TRÊN CÂY LAPTOP** (nhóm theo tiền tố, 168 hàm):
        //   `Ser_*` **98** — lớn nhất là đợt **`_New20230220`** (`13 hàm: `Ser_RO_Get_New20230220`,
        //     `Ser_RO_GetStatusList{,02}_…_New20230220`, `Ser_RO_Update_New20230220`,
        //     `Ser_RO_UpdateAmountFromMC_New20230220`, kèm bản `_WH` và `…GetClaimX`) ⇒ **một đợt nâng cấp trọn gói**
        //     mà cây laptop **không hề có**; cộng `Ser_RO_GetWarranty_V2_New20230417`, `Ser_RO_UpdateMemberVoucher`,
        //     `Ser_SupplierPayment_{Get,Save,Appr}Async`.
        //   `OSVeloca_*` **15** — **toàn bộ** phân hệ đồng bộ sang hệ **Veloca** (`…Ser_RO_Get`, `…Ser_Inv_StockIn/Out_*`,
        //     `…UpdFlagSyncVeloca`, kèm hai bản `_New20240606`). ⇒ Khớp với ghi chú đã có: *Veloca/iDealer chỉ ở 150*.
        //   `Rpt_DMSSer_*` — hai cụm gửi HMC (`DealerNetPrice` và `PartsOrderDetail`: `_LastGet`, `_PartGet`,
        //     `_SendHMC`, `…X`, `…_Auto`) + `Rpt_DMSSer_Warranty_MainPart…_New20230417`.
        //   **Tầng `*Async` gần như không tồn tại trên laptop**: `Mst_DeliveryLocation_{Get,Add,Update,Delete}Async`,
        //     `Mst_{DeliveryForm,OrderComplainType,OrderComplainImageType}_GetAsync`, `Req_PartPrice_*Async`,
        //     `TST_Mst_*Async`, `Rpt_{SlowRotationParts,AbilitySupplyParts}{,_WH}Async`, `UploadFileV2_ForRO{,Async}`.
        //   `CarSv_SerCarUpdate_Key{PlateNo,VIN}{,Async}` · `CarSv_Ser_CustomerCar_MBSCreate{,Async}` ·
        //     `CommonSignIn**2026**NC` · `HCC_NoShow_CreateOS` · `CreatFile{DNP,POD}SendHMC` · `Report_KPI*_New20221101`.
        //   🔴 **`Blt_Bulletin_Get_byVin_New20221114`** ⇒ **thế hệ THỨ TƯ** của `byVin`, bổ sung cho #853
        //     (ở đó tôi liệt kê 9 hàm/4 biến thể **trên cây laptop**; cây 150 còn nhiều hơn).
        //
        // 🔴 **9 HÀM CHỈ CÓ TRÊN LAPTOP ⇒ CÂY MỚI ĐÃ XOÁ HẲN**:
        //   `SerROStatusUpdatePaid_New20160628` · `SerROStatusUpdatePaid_New20220926` · `SerStockInGet_New20221013`
        //   · `Ser_Order_Part_CreateTST` · `Ser_Suggest_Price_Get` · `Ser_Suggest_Price_SaveTST`
        //   · `TST_Mst_Part_Bravo_Get` · `Sync_HMC` · `SequenceGetForPXNCC`
        //   ⇒ Đây là **bằng chứng cây laptop KHÔNG phải tập con** của cây 150: mỗi cây có thứ cây kia không có.
        //
        // ⚠️ **HỆ QUẢ CHO CHÍNH ĐỢT GRIND NÀY** (ghi thẳng, không tô hồng):
        //   Mọi vòng từ trước tới nay đều **chọn màn từ cây laptop** rồi mới đối chiếu 150. Với **168** hàm chỉ có ở 150,
        //   **danh sách màn cần port đang thiếu** đúng chừng ấy đầu việc — trong đó có cả phân hệ **Veloca** và toàn bộ
        //   tầng **Async**. ⇒ Mẫu số ``2800` **không** bao gồm chúng.
        //   ⇒ Từ nay, khi lập hàng đợi phải quét **cả hai** cây rồi hợp nhất, và ghi rõ màn thuộc **cây nào**.
        // 📌 Mini: endpoint tra cứu bảng chênh lệch để các vòng sau lấy hàng đợi từ đây.
        // ===== ⛔ #874 SỬA LẠI CHÍNH #873: KHÔNG PHẢI 168 ĐẦU VIỆC THIẾU — ĐO RA **60** =====
        // **Vòng sửa/đo ⇒ KHÔNG tăng bộ đếm màn.**
        //
        // ⛔ Ở #873 tôi viết *"danh sách màn cần port **đang thiếu đúng chừng ấy (168) đầu việc**"*. Đó là **suy ra**
        //   từ con số lệch danh mục, **không phải đo**. Nay đo thật, ba tầng lọc:
        //     ① 168 tên "chỉ có ở 150" → grep từng tên trong `Program.cs`:
        //        **72 đã có tên** trong MiniHTC · **96 chưa**.
        //     ② Trong 96 chưa có: **46** là bản `*Async`, và **36** trong số đó **có bản KHÔNG-`Async` đã port**
        //        ⇒ chỉ là **cặp đồng bộ/bất đồng bộ** của cùng một nghiệp vụ, không phải màn mới.
        //     ③ **Còn lại thật sự: 60**.
        //   ⇒ Con số đúng là **60**, không phải 168. Lệch **2,8 lần**. ⛔ Rút lại phát biểu của #873.
        //   📌 Lặp lại đúng bài học #362 (đo trước khi viết) — và lần này tôi vi phạm **ngay ở vòng kế tiếp**.
        //     Ghi lại để nhớ: con số **lệch danh mục** ≠ con số **việc còn phải làm**; giữa chúng có ít nhất ba tầng lọc.
        //
        // ⚪ **Và phần lớn trong 60 ấy là PARITY, không phải màn mới** — chúng là **thế hệ có hậu tố ngày** của hàm
        //   MiniHTC **đã port**: `Ser_ROWarrantyReportHTC_*_**New20230417**` (7) · `Ser_RO_GetStatusList*_**New20230220/23**` (4)
        //   · `SerStockInGet_**New20240115**` / `_WH_…` / `_**New20230620**` · `SerStockOutSearch{,_WH}_**New20240115**`
        //   · `SerStockOutCreate_**New20240115**` · `SerStockBalanceQuantityGet_**New20240115**`
        //   · `SerROStatusUpdatePaid_**New20230220**` · `Ser_CustomerCareStatusUpdate_**New20240530**`
        //   · `Ser_ROWarrantyReport_{Get,Update_V2}_**New20230220**` · `SerWarrantyRepairRpt_**New20230417**`
        //   · `Ser_InvReportRevenueRpt_**New20230417**` · `Ser_InvReportTotalStockOutDetailRpt_**New20230623**`
        //   ⇒ Đây là **hàng đợi PARITY** (so thế hệ mới với bản đã port), đúng khuôn #333/#350/#352.
        //
        // 🔴 **PHÂN HỆ THẬT SỰ CHƯA CÓ** (màn mới, ưu tiên cho các vòng sau):
        //   `Rpt_DMSSer_**DealerNetPrice**_{LastGet,PartGet,SendHMC}{,X,_Auto}` (7) và
        //   `Rpt_DMSSer_**PartsOrderDetail**_{LastGet,PartGet,SendHMC}{,X,_Auto}` (7) ⇒ **hai cụm gửi HMC**
        //   · `CreatFile**DNP**SendHMC` + `CreatFile**POD**SendHMC` (sinh file gửi HMC)
        //   · `TST_Mst_Part_SyncPartInfo_DMSDealer{,Async}` · `Ser_CampaignMarketing_GetSpecial`
        //   · `Ser_Customer_**Active**` · `Ser_Customer_**GetAllDL**` · `Ser_RO_**GetForStockOutOrder**`
        //   · `Ser_ROAttachment_**UpdateFlagHMC**` · `Ser_ROWarrantyReportHTCDealer_**GetWH**`
        //   · `Report_KPIGet_Real_WHX_New20221101`.
        //
        // ⚪ **Phần đã có (72/168) chứng minh các vòng trước ĐÃ đọc cây 150**: `OSVeloca_*`, `HCC_NoShow_*`,
        //   `CommonSignIn2026NC`, `CarSv_SerCarUpdate_Key*`, `UploadFileV2_ForRO`, `Ser_SupplierPayment_*`
        //   đều đã xuất hiện trong `Program.cs` ⇒ **không** phải "chỉ đọc cây laptop" như #873 ngụ ý.
        //   ⇒ Phát biểu đúng là: **hàng đợi lấy từ cây laptop bỏ sót 60 đầu việc**, chứ không phải cả 168.
        // ===== 🔴🔴🔴 #876 MÀN MỚI (chỉ có trên cây 150): CHỌN PHIẾU SỬA CHỮA ĐỂ LẬP ĐƠN XUẤT KHO =====
        // `Ser_RO_GetForStockOutOrder` — `BizCarSv.Service.RO.cs:7230` trên `V20.2023.Release`, md5 `ad4dfc95`
        // (166 dòng), **1** vỏ bọc. **3B**: cây laptop `V20` **KHÔNG CÓ** (grep = rỗng). Lấy từ hàng đợi **60** (#874).
        //
        // 🔴🔴🔴 **`ORDER BY` ĐẶT TRÊN `SELECT … INTO` ⇒ VÔ NGHĨA, VÀ CÂU TRẢ VỀ KHÔNG SẮP XẾP** (luật #415)
        //     `select ro.ROID **into #tbl_ro** from Ser_RO ro where 1=1 … **order by ro.CheckInDate desc** ;`
        //     `--Return`
        //     `select ro.ROID, ro.RONo, … from #tbl_ro t inner join ser_RO ro … where (1=1) ;`  ← **KHÔNG có `order by`**
        //   ⇒ Bảng tạm **không giữ thứ tự**; `order by` ở câu `into` chỉ ảnh hưởng cách SQL Server chèn, **không**
        //     ảnh hưởng thứ tự đọc ra. ⇒ Màn **chọn phiếu để lập đơn xuất kho** trả danh sách **thứ tự tuỳ ý**,
        //     dù tác giả rõ ràng muốn **mới nhất trước**.
        //   ⇒ Đây là ca đầu của đợt grind gặp bẫy #415 **có hậu quả nhìn thấy được ở màn hình người dùng**.
        //
        // 🔴🔴 **DANH SÁCH ĐEN — VÀ LỆCH VỚI DANH SÁCH ĐEN CỦA MÀN KHÁC**
        //     đây: `and ro.Status **not in ('CRE','W4P','REJ','NORE')`**  (loại **4** mã)
        //     đã ghi ở khối trước (`Program.cs:25983`): `RO.Status **NOT IN ('CRE','PRT','HPA','NORE','REJ')`**  (loại **5** mã)
        //   ⇒ Hai màn dùng **hai danh sách đen khác nhau**: màn này **KHÔNG loại** `PRT`/`HPA` (chờ phụ tùng / có phụ tùng)
        //     nhưng **loại thêm** `W4P`. ⇒ Cùng câu hỏi *"phiếu nào còn dùng được?"*, hai câu trả lời.
        //   ⇒ Và vì là **danh sách ĐEN**, mọi trạng thái **mới thêm về sau tự động LỌT vào** cả hai màn — không ai phải sửa gì.
        //     Bảng trạng thái đầy đủ đã đếm ở #869: `CRE, PRT, HRO, INGA, RPRD, CEND, PAID, FNS, REJ, W4P, HPA, NORE`.
        //     ⇒ Màn này giữ lại: `PRT, HRO, INGA, RPRD, CEND, PAID, FNS, HPA` (**8**); màn kia giữ `HRO, INGA, RPRD, CEND, PAID, FNS` (**6**).
        //
        // 🔴 **ĐỔI TỪ LỌC DANH SÁCH SANG LỌC `like`, DÒNG CŨ CÒN NGUYÊN** (port dòng ACTIVE):
        //     `//string zzzzClauseWhere_strCusNameList = SqlUtils.BuildClauseConditionList("and", "ro.CusName", strCusNameList, "|");`
        //     `string zzzzClauseWhere_strCusNameList = SqlUtils.BuildClauseConditionSingle("and", "ro.CusName", **"like"**,`
        //     `        "@strCusNameList", strCusNameList, ref alParamsCoupleSql);`
        //   ⇒ Tên biến vẫn là `…**List**` nhưng nay nhận **một** giá trị và so bằng `like` ⇒ **tên nói dối** (họ #850/#872).
        //   ⇒ `BuildClauseConditionSingle` **có** tham số hoá (`@strCusNameList`) ⇒ ⚪ không injection.
        //
        // ⚪⚪ **MÀN NÀY TRÁNH ĐƯỢC ĐÚNG HAI BẪY CỦA #860/#862**: nó lọc và hiển thị `ro.PlateNo`, `ro.CusName`,
        //   `ro.FrameNo`, `ro.CusAddress` **lấy thẳng từ `Ser_RO`** — không join sang `Ser_Customer`/`ser_car`
        //   ⇒ **không** có join câm, **không** lấy biển số từ bảng khách. (Phiếu sửa chữa lưu **bản sao** các trường này.)
        // ⚪ `left join [@strDBName_CommonCenter].[dbo].Ser_MST_Model` ⇒ danh mục model từ **DB trung tâm** (họ #853),
        //   nhưng là `left join` ⇒ **không** mất dòng khi model vắng danh mục — **đúng**.
        // ⚪ `strCheckInDate` đi qua `BuildClause(…, "@p", ref alParamsCoupleSql)` ⇒ **tham số hoá**.
        // 📌 Mini: `GET /api/repairorders/for-stockout-order` — **có `ORDER BY` ở câu trả về** (vá bẫy #415), giữ đúng
        //   danh sách đen 4 mã của nguồn, và **trả kèm** tập trạng thái mà màn kia loại để thấy rõ hai màn lệch nhau.
        // ===== 🔴🔴🔴 #877 MÀN MỚI (chỉ có trên cây 150): DANH SÁCH KHÁCH CÓ PHÂN TRANG — `Ser_Customer_GetAllDL` =====
        // `BizCarSv.Customer.cs:630` trên `V20.2023.Release`, md5 `3198bcd3` (209 dòng), **1** vỏ bọc.
        // **3B**: cây laptop **KHÔNG CÓ**. Lấy từ hàng đợi **60** (#874).
        // ⚠️ **Đừng nhầm với `Ser_CustomerCar_GetAllDL`** — hàm **khác**, đã port (ghi chú ở `Program.cs:57327`).
        //   Hai tên chỉ khác chữ `Car`; đúng loại nhầm mà luật #357 sinh ra để chặn.
        //
        // 🔴🔴🔴 **BỘ LỌC "CHỈ KHÁCH ĐANG HOẠT ĐỘNG" BỊ COMMENT — VÀ NẾU BẬT LẠI CŨNG SAI**
        //     `from Ser_Customer t --//[mylock]`
        //     `where (1=1)`
        //     `    **--and t.IsActive = 1**`      ← dòng **bị comment**
        //   ⇒ Danh sách khách trả về **gồm cả khách đã bị xoá mềm**. Port **dòng ACTIVE** ⇒ Mini phải biết điều này.
        //   ⇒ Và nếu ai bật lại dòng ấy thì **vẫn sai**: nó so với **số `1`** (không nháy), trong khi cặp hàm bật/tắt
        //     ghi **chuỗi** `"True"`/`"False"` (#855 + #875).
        //   ⇒ Vậy **cột `IsActive` của `Ser_Customer` đang có BA cách hiểu trong cùng một cụm**:
        //     ① ghi `"True"`/`"False"` (`Ser_Customer_Active`/`_Delete`) · ② guard so `Flag.Inactive = "0"`
        //     · ③ bộ lọc so `= 1` (số). **Không cách nào khớp cách nào.**
        //
        // 🔴🔴 **PLACEHOLDER CHẾT — DỰNG, TRUYỀN VÀO `Replace`, NHƯNG SQL KHÔNG CÓ CHỖ CẮM**
        //     `string zzzzClauseWhereDealerCodeList**2** = BuildClauseConditionList("and", "**rt**.DealerCode", strDealerCodeList, "|");`
        //     `strSqlGetData = StringUtils.Replace(strSqlGetData, …, "zzzzClauseWhereDealerCodeList2", zzzzClauseWhereDealerCodeList2 …)`
        //   Nhưng chuỗi SQL **không hề chứa** `zzzzClauseWhereDealerCodeList2`, và alias `rt` **không tồn tại** trong câu nào
        //   (grep vùng hàm: `rt.` chỉ khớp ở **chính dòng khai báo** — hai hit còn lại là `nResultRecordSta**rt.**`,
        //    dương tính giả của chính phép grep; đã kiểm lại từng dòng).
        //   ⇒ **Bộ lọc đại lý thứ hai không bao giờ được áp.** Cùng họ #811 (placeholder bị comment) và #828 (tham số chết),
        //     nhưng đây là dạng **placeholder không có chỗ cắm** — `Replace` chạy, không thay gì, **không báo lỗi**.
        //
        // 🔴🔴 **PHÂN TRANG BẰNG `Row_Number()` NHƯNG CÂU TRẢ VỀ KHÔNG `ORDER BY`** (lại #415, y như #876)
        //     `select *, **Row_Number() over (order by t.CusID desc) MyRowIdx** into #tbl_customer_tmp …`
        //     `select t.* into #tbl_customer_Filter from #tbl_customer_tmp where t.MyRowIdx between @Start and @End;`
        //     `---- Return:  select t.*, IsNull(t_ro.CheckInCount,0) …  from #tbl_customer_Filter t … ;`  ← **không `order by`**
        //   ⇒ Trang được cắt **đúng**, nhưng **thứ tự trong trang không đảm bảo** ⇒ người dùng lật trang có thể thấy
        //     danh sách **nhảy lung tung** dù dữ liệu không đổi.
        //   🔴 Và khoá sắp xếp là `t.CusID desc` — **khoá kỹ thuật**, không phải thứ tự nghiệp vụ (tên/ngày tạo).
        //
        // ⚪ **KIỂM RỒI MỚI BÁO — hai thứ tôi suýt báo nhầm**:
        //   ① *"chỉ `drop` một trong ba bảng tạm"* — **SAI**: đọc tiếp thì có đủ ba `drop table` (`_tmp`, `_Filter`,
        //      `_Ser_RO_Count;`). Lần đọc đầu bị cắt vùng.
        //   ② *"mệnh đề `(1=1 …Tel…) OR (1=1 …Mobile…)` luôn TRUE khi một vế rỗng"* — **SAI**: cả hai vế đều dựng từ
        //      **cùng** `strPhonePattern` ⇒ hoặc cùng rỗng, hoặc cùng có ⇒ không có ca một-rỗng-một-có.
        //   📌 Ghi lại vì đúng tinh thần #362/#364: **đọc đủ vùng rồi mới kết luận**.
        // ⚪ `left join Ser_mst_customertype` và `left join #tbl_Ser_RO_Count` + `IsNull(…,0)` ⇒ **không** nuốt dòng — đúng.
        // ⚪ `CusName`/`Address`/`Tel`/`Mobile` lọc qua `BuildClauseConditionSingle(… "like" … @param …)` ⇒ **tham số hoá**.
        // 📌 Mini: `GET /api/servicecustomers/all-dl` — phân trang **có `ORDER BY` ổn định**, trả `totalCount` như nguồn,
        //   đếm số lần vào xưởng, và **cờ `includesInactive`** để người gọi biết nguồn không lọc khách đã xoá.
        // ===== ⛔🔴🔴 #878 ĐÍNH CHÍNH #874 LẦN NỮA + ĐỌC 5 HÀM CÒN THIẾU CỦA HAI CỤM GỬI HMC =====
        // **Vòng parity/GAP ⇒ KHÔNG tăng bộ đếm màn.**
        //
        // ⛔ **#874 xếp `Rpt_DMSSer_{DealerNetPrice,PartsOrderDetail}_*` (14 hàm) vào "PHÂN HỆ THẬT SỰ CHƯA CÓ" —
        //   SAI.** Hai cụm ấy **đã được audit** ở **#694** (DealerNetPrice) và **#695** (PartsOrderDetail), cộng **#810**.
        //   ⇒ **Vì sao grep của #874 trượt**: các khối chú thích ghi tên **RÚT GỌN** (`_LastGet`, `_PartGetX`,
        //     `_SendHMC`) hoặc gộp (`{LastGet,PartGet,SendHMC}`), còn tôi grep **tên đầy đủ** `Rpt_DMSSer_…_LastGet`
        //     ⇒ **0 hit** cho cả 14 tên dù nội dung đã có.
        //   ⇒ **Dạng dương-tính-giả thứ hai của BƯỚC 2** (bổ sung #357): grep **tên đầy đủ** trượt khi tài liệu ghi
        //     **tên rút gọn**. Phải grep thêm **hậu tố đặc trưng** (`_SendHMC_Auto`, `_PartGetX`) và **tên bảng nguồn**
        //     (`Rpt_DealerNetPrice`, `Rpt_PartsOrderDetail`).
        //
        // ✅ **ĐO LẠI CHÍNH XÁC — còn ĐÚNG 5 hàm chưa đọc** (không phải 14):
        //   `Rpt_DMSSer_**DealerNetPrice**_SendHMC**X**`   `:4700` md5 `bf74658f` (261 dòng)
        //   `Rpt_DMSSer_**PartsOrderDetail**_LastGet`      `:5218` `cadf0dc6` (98)
        //   `Rpt_DMSSer_**PartsOrderDetail**_LastGet**X**` `:5179` `1cc6b0c6` (**39**)
        //   `Rpt_DMSSer_**PartsOrderDetail**_PartGet`      `:5384` `67b1ab6a` (103)
        //   `Rpt_DMSSer_**PartsOrderDetail**_SendHMC**X**` `:5487` `0e0c36b0` (187)
        //   📌 Đáng chú ý: #694 đã đọc `_SendHMC` và `_SendHMC_Auto` (hai **vỏ bọc**) nhưng **chưa** `_SendHMCX`
        //     — tức **thân thật** chưa được đọc. Khuôn `X` = worker đã biết từ lâu; đây là lần nó làm tôi bỏ sót.
        //
        // 🔴🔴🔴 **"LẦN GỬI GẦN NHẤT" KHÔNG LỌC ĐẠI LÝ — VÀ ĐÂY LÀ KHUÔN, KHÔNG PHẢI CÁ BIỆT**
        //   `Rpt_DMSSer_PartsOrderDetail_LastGetX` (**cả thân hàm chỉ 39 dòng**):
        //     `select **MAX(t.RptID)** RptID into #tbl_Rpt_PartsOrderDetail from Rpt_PartsOrderDetail t --//[mylock] ;`
        //     `select t.* from Rpt_PartsOrderDetail t inner join #tbl_Rpt_PartsOrderDetail f on t.RptID = f.RptID ;`
        //     ⇒ **KHÔNG một mệnh đề `where` nào** — không `DealerCode`, không kỳ báo cáo.
        //   Kiểm hàm anh em `Rpt_DMSSer_**DealerNetPrice**_LastGetX` (`:4376`, #694 đã liệt md5 nhưng chưa mổ):
        //     `select MAX(t.RptID) RptID … from **Rpt_DealerNetPrice** t --//[mylock]` — **cũng không `where`**.
        //   ⇒ **Cả hai cụm gửi HMC báo "lần gửi gần nhất" theo TOÀN HỆ THỐNG**, không theo đại lý đang hỏi.
        //     Đại lý A mở màn sẽ thấy bản ghi mà đại lý B vừa gửi ⇒ tưởng mình đã gửi rồi ⇒ **bỏ gửi kỳ đó**.
        //   ⇒ Ghép với phát hiện #694 (bản `_Auto` bỏ trống bộ lọc ngày ⇒ gửi **toàn bộ lịch sử**): luồng tự động
        //     gửi **tất cả**, còn màn tra "đã gửi chưa" lại nhìn **bản của người khác**. Hai lỗi **cùng một luồng**.
        //
        // 📌 Mini: `GET /api/report/hmc-last-sent` — trả "lần gửi gần nhất" **CÓ lọc đại lý**, và nêu rõ nguồn không lọc.
        // ===== ⚪⚪🔴 #879 MÀN MỚI (chỉ có trên cây 150): ĐẶT CỜ GỬI HMC CHO ẢNH ĐÍNH KÈM =====
        // `Ser_ROAttachment_UpdateFlagHMC` — `BizCarSv.Service01.cs:12701` trên `V20.2023.Release`, md5 `d52f7adc`
        // (233 dòng), **1** vỏ bọc. **3B**: cây laptop **KHÔNG CÓ**. Lấy từ hàng đợi **60** (#874).
        // BƯỚC 2 theo **bốn** phép grep (#357 + #368): tên đầy đủ · hậu tố `UpdateFlagHMC` · cột `FlagHMC` · đường dẫn
        // `roattachments/flag` ⇒ chỉ khớp hai ghi chú của #874 ⇒ **chưa port**.
        //
        // ⚪⚪⚪ **HÀM VALIDATE ĐẦU VÀO CHẶT NHẤT ĐÃ GẶP — VÀ LÀ MẪU ĐÚNG CHO THỨ #866 THIẾU**
        //   Sáu `Raise` **riêng biệt** trước khi ghi:
        //     `_InvalidDataSetAttachment` (DataSet rỗng) · `_InvalidDataTableAttachment` (thiếu bảng)
        //     · `_InvalidID` (ID rỗng) · `_FlagHMCisnull` (cờ rỗng)
        //     · `_**InvalidFlagHMC**` ← `if (!Rows[i]["FlagHMC"].Equals(Flag.Active) && !…Equals(Flag.Inactive)) throw`
        //     · `_InvalidID` lần hai (tra DB không thấy bản ghi)
        //   ⇒ **Kiểm MIỀN GIÁ TRỊ của cờ** — đúng thứ `SerStockOutOrderStatusUpdate` (#866) **không có** (ở đó
        //     `strStatus` được ghi thẳng, nhận **bất kỳ** giá trị nào). ⇒ Khi cần mẫu đúng cho "kiểm trạng thái đích",
        //     dùng **hàm này**.
        // ⚪ `DataUtils.ResetAllDataRowState(ref dtAttachment, Modified)` rồi `alColumnEffective.Add("**FlagHMC**")`
        //   — **chỉ đúng một cột** ⇒ không ghi đè cột khác, trái hẳn #852 (mọi cột luôn vào danh sách) và #863
        //   (đổi trạng thái ghi đè `19 trường).
        //
        // 🔴🔴 **CHÚ THÍCH NÓI "KHÔNG ĐƯỢC XOÁ ẢNH" — NHƯNG HÀM KHÔNG XOÁ GÌ, VÀ CHẶN ÍT HƠN CHÚ THÍCH NÓI**
        //     `#region // Check nếu báo cáo bảo hành thuộc trạng thái **đã gửi HTC, chờ xem xét và đã duyệt** thì`
        //     `           **không được xóa ảnh**`
        //   ⇒ ① Hàm này **cập nhật cờ**, **không xoá** — chú thích chép từ hàm xoá ảnh.
        //   ⇒ ② Chú thích liệt kê **ba** trạng thái, nhưng code chỉ chặn **một**:
        //     `if (strWarrantyStatus.Equals(TERP.Constants.Ser_WarrantyReport_Status.**Accepted**)) throw …`
        //     ⇒ "đã gửi HTC" và "chờ xem xét" **không bị chặn** ⇒ vẫn đổi được cờ gửi HMC của ảnh thuộc BCBH
        //     **đang chờ hãng xem xét**.
        //
        // 🔴 **MÃ LỖI MƯỢN TỪ HÀM KHÁC**: nhánh ấy ném `TError.ErrCarSv.**Ser_RO_UpdateStatus**_InvalidWarrantyStatus`
        //   — mã của `Ser_RO_UpdateStatus`, **không** phải của hàm này ⇒ log/telemetry quy **sai hàm**.
        //   (Cùng bệnh đã ghi: *"mã lỗi mặc định chỉ sang một hàm hoàn toàn khác"*.)
        // 🔴🔴 **`with(nolock)` TRONG CHÍNH CÂU GUARD**: `from Ser_ROAttachment t **with(nolock)** inner join Ser_RO sr`
        //   `**with(nolock)** left join Ser_ROWarrantyReport f **with(nolock)**` ⇒ **đọc bẩn để quyết định chặn hay cho ghi**
        //   — nguy hiểm hơn `nolock` trên báo cáo (#861/#349): một `WarrantyStatus` **chưa commit** có thể cho qua guard.
        // 🔴 **Truy vấn kiểm nằm TRONG vòng lặp**: mỗi dòng ảnh một lần `_dbDealer.ExecQuery(…, "@ID", …)` ⇒ **N+1**;
        //   gửi 50 ảnh là 50 lượt round-trip, tất cả trong **một** transaction đang mở trên ba CSDL.
        // 🔴 **Đọc `_dbDealer` nhưng ghi cả ba** ⇒ **ca thứ NĂM** của họ #338/#351 (sau #851, #854, #855, #875).
        // 📌 Mini: `POST /api/roattachments/flag-hmc` — §12 đủ bốn chỗ (**entity** `FlagHMC` + **Seeder `ALTER … ADD COLUMN
        //   IF NOT EXISTS`** + **DTO** + **endpoint**); giữ **kiểm miền giá trị** của nguồn, chặn **đủ ba** trạng thái
        //   mà chú thích nguồn nói, và kiểm **một lượt** thay vì N+1.
        app.MapPost("/api/roattachments/flag-hmc", async (RoAttachmentFlagHmcDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var lines = dto.Items ?? new List<RoAttachmentFlagHmcLineDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Ser_ROAttachment_UpdateFlagHMC_InvalidDataSetAttachment" });
            // Kiem MIEN GIA TRI nhu nguon: chi nhan "1" hoac "0".
            var badFlag = lines.Where(x => x.FlagHMC != "1" && x.FlagHMC != "0").Select(x => x.Id).ToList();
            if (badFlag.Count > 0)
            {
                return Results.BadRequest(new
                {
                    error = "Ser_ROAttachment_UpdateFlagHMC_InvalidFlagHMC", ids = badFlag,
                    rule = "FlagHMC chi nhan Flag.Active (1) hoac Flag.Inactive (0) — giu dung kiem mien gia tri cua nguon",
                });
            }
            var ids = lines.Select(x => x.Id).Distinct().ToList();
            var rows = await db.RoAttachments.Where(x => x.OrgId == t.OrgId && ids.Contains(x.Id)).ToListAsync();
            var missing = ids.Where(i => rows.All(r => r.Id != i)).ToList();
            if (missing.Count > 0) return Results.NotFound(new { error = "Ser_ROAttachment_UpdateFlagHMC_InvalidID", ids = missing });
            // Guard trang thai BCBH — KIEM MOT LUOT (nguon kiem trong VONG LAP, N+1).
            var roNos = rows.Select(r => r.RONo).Distinct().ToList();
            var blocked = await db.ServiceWarrantyClaims
                .Where(w => w.OrgId == t.OrgId && w.RONo != null && roNos.Contains(w.RONo))
                .Where(w => w.WarrantyStatus == "Accepted" || w.WarrantyStatus == "SentHTC" || w.WarrantyStatus == "WaitReview")
                .Select(w => w.RONo).ToListAsync();
            var blockedRows = rows.Where(r => blocked.Contains(r.RONo)).Select(r => r.Id).ToList();
            if (blockedRows.Count > 0)
            {
                return Results.Conflict(new
                {
                    error = "Ser_ROAttachment_UpdateFlagHMC_InvalidWarrantyStatus", ids = blockedRows,
                    sourceBlocksOnlyAccepted = "NGUON chi chan Accepted du chu thich noi ca da-gui-HTC va cho-xem-xet",
                });
            }
            var map = lines.GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.Last().FlagHMC);
            foreach (var r in rows) if (map.TryGetValue(r.Id, out var f)) r.FlagHMC = f;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                updated = rows.Count,
                items = rows.Select(r => new { r.Id, r.RONo, r.ImageName, r.FlagHMC }),
                onlyExistsOnMachine150_879 = "#879: Ser_ROAttachment_UpdateFlagHMC — BizCarSv.Service01.cs:12701 tren V20.2023.Release, md5 d52f7adc (233 dong), 1 vo boc; cay laptop KHONG CO. Lay tu hang doi 60 cua #874",
                sourceHasStrictestInputValidation = "AM TINH — HAM VALIDATE DAU VAO CHAT NHAT DA GAP, va la MAU DUNG cho thu #866 THIEU: sau Raise rieng biet truoc khi ghi — _InvalidDataSetAttachment, _InvalidDataTableAttachment, _InvalidID (ID rong), _FlagHMCisnull, _InvalidFlagHMC (if (!Rows[i][FlagHMC].Equals(Flag.Active) && !...Equals(Flag.Inactive)) throw) va _InvalidID lan hai (tra DB khong thay). KIEM MIEN GIA TRI cua co — dung thu SerStockOutOrderStatusUpdate (#866) KHONG CO (o do strStatus duoc ghi thang, nhan BAT KY gia tri nao)",
                sourceWritesOnlyOneColumn = "AM TINH: DataUtils.ResetAllDataRowState(ref dtAttachment, Modified) roi alColumnEffective.Add(FlagHMC) — CHI DUNG MOT COT => khong ghi de cot khac, trai han #852 (moi cot luon vao danh sach) va #863 (doi trang thai ghi de `19 truong)",
                commentSaysDeleteButFunctionUpdates = "CHU THICH NOI KHONG DUOC XOA ANH NHUNG HAM KHONG XOA GI: #region // Check neu bao cao bao hanh thuoc trang thai da gui HTC, cho xem xet va da duyet thi khong duoc xoa anh — (1) ham nay CAP NHAT CO, khong xoa, chu thich chep tu ham xoa anh; (2) chu thich liet ke BA trang thai nhung code chi chan MOT: if (strWarrantyStatus.Equals(Ser_WarrantyReport_Status.Accepted)) throw => da-gui-HTC va cho-xem-xet KHONG bi chan nen van doi duoc co gui HMC cua anh thuoc BCBH dang cho hang xem xet",
                errorCodeBorrowedFromAnotherFunction = "MA LOI MUON TU HAM KHAC: nhanh ay nem TError.ErrCarSv.Ser_RO_UpdateStatus_InvalidWarrantyStatus — ma cua Ser_RO_UpdateStatus, KHONG phai cua ham nay => log/telemetry quy SAI HAM",
                nolockInsideTheGuardQuery = "with(nolock) TRONG CHINH CAU GUARD: from Ser_ROAttachment t with(nolock) inner join Ser_RO sr with(nolock) left join Ser_ROWarrantyReport f with(nolock) => DOC BAN DE QUYET DINH CHAN HAY CHO GHI — nguy hiem hon nolock tren bao cao (#861/#349): mot WarrantyStatus CHUA COMMIT co the cho qua guard",
                guardQueryInsideLoop = "TRUY VAN KIEM NAM TRONG VONG LAP: moi dong anh mot lan _dbDealer.ExecQuery(..., @ID, ...) => N+1; gui 50 anh la 50 luot round-trip, tat ca trong MOT transaction dang mo tren ba CSDL. Mini kiem MOT LUOT",
                readsDealerWritesThree879 = "doc _dbDealer nhung ghi ca ba CSDL => CA THU NAM cua ho #338/#351 (sau #851, #854, #855, #875)",
            });
        }).RequireAuthorization();

        // ===== 🔴🔴🔴 #880 TRẢ NỢ #878: MỔ **THÂN THẬT** `…_SendHMCX` CỦA HAI CỤM GỬI HMC =====
        // **Vòng parity/GAP ⇒ KHÔNG tăng bộ đếm màn.** Áp luật #369 (đọc vỏ bọc ≠ đọc thân thật).
        //   `Rpt_DMSSer_PartsOrderDetail_SendHMC**X**` `:5487` md5 `0e0c36b0` (187 dòng)
        //   `Rpt_DMSSer_DealerNetPrice_SendHMC**X**`   `:4700` md5 `bf74658f` (261 dòng)
        //   Cả hai **chỉ có trên cây `V20.2023.Release`**.
        //
        // 🔴🔴🔴 **`f.QtyAppr = f.QtyOrd` — SO BẰNG ĐÚNG ⇒ ĐƠN DUYỆT THỪA KHÔNG BAO GIỜ ĐƯỢC GỬI HMC**
        //   Bộ lọc của `PartsOrderDetail_SendHMCX`:
        //     `and t.OrderPartType = 'TST'`  ·  `and t.DeliveryFormCode = '2'`  ·  `and t.SupplierStatus in ('2','4')`
        //     `and **f.QtyAppr = f.QtyOrd**`  ·  `and rpodp.OrderPartNo is null -- Chưa tùng gửi HMC`
        //   ⇒ Dòng đơn hàng được **duyệt nhiều hơn** số đặt (`QtyAppr > QtyOrd`) **không lọt bộ lọc** ⇒ **không bao giờ**
        //     có mặt trong file gửi HMC. Đúng khuôn **#355** (`= 0` thay vì `<= 0`) — **ca thứ HAI**, ở luồng khác.
        //     Viết đúng phải là `f.QtyAppr >= f.QtyOrd`.
        //   ⚪ **Không tổng quát hoá**: hàm anh em `DealerNetPrice_SendHMCX` **không** dính bẫy này — nó dùng
        //     `and (f.TSTPartCode **is null** or t.TSTWarrantyPrice **<>** f.TSTWarrantyPrice)` (giá đổi **hoặc** phụ tùng mới)
        //     ⇒ `=`-cứng là **cá biệt của cụm PartsOrderDetail**, không phải khuôn của tầng.
        //
        // 🔴🔴 **BỐN ĐIỀU KIỆN LỌC ĐỀU LÀ LITERAL TRONG KHI TẦNG CÓ SẴN HẰNG** (HẰNG ≠ GIÁ TRỊ)
        //     `'TST'`     ⇐ `TConst.OrderPartType.**TST** = "TST"` (đã mở ở #865)
        //     `'2','4'`  ⇐ `TConst.SupplierStatus.**SS_2** = "2"` (*Đã duyệt, chờ hoàn thiện*) và
        //                    `**SS_4** = "4"` (*Đã hoàn thiện*) — lớp ấy **còn có** `SS_1 = "1"` (*Chờ duyệt*)
        //                    và `SS_7 = "7"` (*Đơn lỗi, chờ kinh doanh điều chỉnh*).
        //     `'2'` cho `DeliveryFormCode` ⇒ **chưa mở được hằng** tương ứng (cây 150 có `Mst_DeliveryForm_GetAsync`
        //       nhưng chưa đọc) ⇒ ghi là **chưa xác định**, không đoán.
        //   ⇒ Nghĩa nghiệp vụ thật của bộ lọc: **chỉ** đơn **TST**, hình thức giao **"2"**, nhà cung cấp ở trạng thái
        //     *đã duyệt* hoặc *đã hoàn thiện*, và **duyệt đúng bằng đặt**, và **chưa từng gửi**.
        //
        // 🔴🔴 **XÁC NHẬN #695 TỪ THÂN THẬT — CỘT `PriceVAT` KHÔNG CÓ VAT**
        //     `--, cast(isnull(ROUND(f.UPAfterDc **/ 100**, 0), 0) as int) * **(1 + isnull(f.VAT, 0))** * 0.01 PriceVAT`  ← **comment**
        //     `,   cast(ROUND(isnull(f.UPAfterDc, 0) ***0.01**, 0) as int) PriceVAT`                                    ← **ĐANG CHẠY**
        //   ⇒ Dòng **có** VAT nằm ở bản **bị comment**; bản ACTIVE **không** nhân VAT. #695 kết luận đúng, nay có
        //     **bằng chứng từ thân thật** thay vì từ vỏ bọc.
        //
        // 🔴🔴 **`select @@Identity RptID` RỒI GÁN VÀO BẢN WH** — ở **cả hai** hàm (`:5627` và `:4869` tương ứng)
        //   ⇒ Họ #335 (152 chỗ `@@Identity` vs 3 chỗ `SCOPE_IDENTITY()`), nhưng ở đây hậu quả **cộng hưởng với #878**:
        //     `RptID` sai ⇒ bản `Rpt_*` ở WH mang khoá sai ⇒ `LastGetX` (lấy `MAX(RptID)`, **không `where`**)
        //     lấy nhầm bản ⇒ **màn "đã gửi chưa" báo sai**.
        // 🔴 Cả hai `SendHMCX` chỉ ghi `_dbMain` + `_dbWH` — **không** `_dbDealer`.
        // ⚪ `DealerNetPrice_SendHMCX` còn ghi `TST_Mst_Part_DNP` (`SaveData` + `InsertHuge`) — **đúng bảng mà #810
        //   đã ghi nợ "chưa mô hình hoá"**; nay xác nhận nó là **bảng snapshot giá net đã gửi**, ghi trên cả Main và WH.
        // 📌 Mini: endpoint tra cứu bộ lọc thật của luồng gửi HMC, để ai port `SendHMC` biết đủ 5 điều kiện.
        // ===== ⛔🔴🔴 #885 MỔ NỐT BA HÀM CÒN LẠI CỦA HÀNG ĐỢI 29 — CỤM HMC DealerNetPrice/PartsOrderDetail =====
        // **Vòng parity/GAP ⇒ KHÔNG tăng bộ đếm màn.** BizCarSv.Report.Special.Warranty.cs trên V20.2023.Release:
        //   `Rpt_DMSSer_DealerNetPrice_PartGetX`      :4513 (84 dòng)  · vỏ `_PartGet` :4597 (473 dòng, chỉ gọi X)
        //   `Rpt_DMSSer_PartsOrderDetail_PartGetX`    :5316 (68 dòng)
        //   `Rpt_DMSSer_DealerNetPrice_SendHMC_Auto`  :5070 (109 dòng)
        // Cả ba **chỉ có trên cây 150**, lấy từ hàng đợi **29** (đo lại từ #874 bằng grep nới lỏng).
        //
        // 🔴🔴🔴 **BẢN SAO NGUYÊN VĂN BỘ LỌC BUG CỦA #880 — Ở ĐÂY LÀ MÀN HIỂN THỊ, KHÔNG PHẢI MÀN GỬI**
        //   `PartsOrderDetail_PartGetX` (câu LẤY DANH SÁCH ĐỂ HIỂN THỊ) chứa **Y HỆT** 5 điều kiện của
        //   `PartsOrderDetail_SendHMCX` (#880), gồm cả `f.QtyAppr = f.QtyOrd` (so bằng đúng — bug #355 ca 2).
        //   ⇒ **Đây là bản SAO-DÁN của cùng một khối SQL vào HAI hàm khác nhau**, không phải hai lần độc lập bị cùng
        //   một lỗi ⇒ vá một chỗ mà quên chỗ kia thì **màn hiển thị và file gửi sẽ vĩnh viễn lệch nhau bằng đúng lỗi đó**.
        //
        // 🔴🔴 **CỘT `PriceVAT` LẠI KHÔNG CÓ VAT (xác nhận #695/#880 lần THỨ BA) — NHƯNG NGAY DÒNG DƯỚI CÓ CỘT `Amount` CÓ VAT**
        //     `, cast(ROUND(isnull(f.UPAfterDc, 0) * 0.01, 0) as int) PriceVAT`   -- KHÔNG nhân VAT (dòng có VAT bị comment ngay trên)
        //     `, isnull(f.Price, 0) * (1 + isnull(f.VAT, 0)) Amount`               -- CÓ nhân VAT
        //   ⇒ **Tên cột nói dối kiểu #869/#872**: `PriceVAT` nghe như "giá đã gồm VAT" nhưng KHÔNG; cột `Amount` mới
        //   thực sự gồm VAT. Ai đọc lướt tên cột để tổng hợp doanh thu sẽ **cộng nhầm cột không thuế**.
        //
        // ⚪⚪ **`DealerNetPrice_PartGetX` KHÔNG dính hai bẫy trên** — chỉ trả cột thô (`TSTPrice = TSTWarrantyPrice/100`,
        //   không có cột `PriceVAT`/`Amount`) và KHÔNG có filter `QtyAppr` (không áp dụng ở cụm giá net).
        //   🔴 Nhưng có cột **`TSTUrgentPrice` = bản sao y hệt `TSTWarrantyPrice`** (`t.TSTWarrantyPrice TSTUrgentPrice`)
        //   ⇒ tên ngụ ý "giá khẩn cấp" khác giá thường, nhưng giá trị **luôn bằng nhau** — cùng họ tên-cột-nói-dối,
        //   khác cơ chế (ở đây là bí danh của CHÍNH nó, không phải công thức khác cột khác như #880).
        //
        // ⚪ **`SendHMC_Auto` của DealerNetPrice — KHÔNG tổng quát hoá theo #694 (cảnh báo cho PartsOrderDetail)**:
        //   `_Auto` gọi `SendHMCX` với `strReportDateConditionList = ""` (bỏ lọc ngày) — giống hệt điều #694 từng
        //   cảnh báo cho `PartsOrderDetail_SendHMC_Auto`. Nhưng cơ chế chặn gửi lại của HAI cụm khác nhau:
        //   `DealerNetPrice_SendHMCX` tự lọc theo **diff giá** (`TST_Mst_Part_DNP` chưa có hoặc giá đổi) — bỏ ngày
        //   filter vẫn **không** gửi lại phần không đổi. `PartsOrderDetail` lọc theo **"chưa gửi" qua `rpodp` NULL**
        //   — cũng tự chặn gửi lại, không phụ thuộc ngày. ⇒ Cả hai `_Auto` **vô hại** với việc bỏ lọc ngày vì cơ chế
        //   chống-gửi-lại nằm ở **JOIN**, không phải ở khoảng ngày; #694 gọi đây là "gửi toàn bộ lịch sử" là đúng nghĩa
        //   **quét toàn bộ bảng nguồn mỗi lần chạy** (không phải gửi trùng dữ liệu cũ) — ghi rõ để không suy diễn quá.
        // 📌 Mini: endpoint tra cứu tổng hợp ba phát hiện trên, để ai port `PartGet`/`SendHMC_Auto` biết đủ.
        app.MapGet("/api/_meta/dnp-pod-partget-audit", () => Results.Ok(new
        {
            scope885 = "#885 mo not ba ham con lai cua hang doi 29: DealerNetPrice_PartGetX :4513 (+vo PartGet :4597), PartsOrderDetail_PartGetX :5316, DealerNetPrice_SendHMC_Auto :5070 tren BizCarSv.Report.Special.Warranty.cs V20.2023.Release. Ca ba CHI CO tren cay 150",
            copyPastedBugFromSendHMCX880 = "PartsOrderDetail_PartGetX (man HIEN THI) chua Y HET 5 dieu kien loc cua PartsOrderDetail_SendHMCX (#880), gom ca f.QtyAppr = f.QtyOrd (bug #355 ca 2). Day la BAN SAO-DAN cung mot khoi SQL vao HAI ham khac nhau => va mot cho ma quen cho kia thi man hien thi va file gui se VINH VIEN LECH NHAU bang dung loi do",
            priceVatLiesAgain = "COT PriceVAT LAI KHONG CO VAT (xac nhan #695/#880 LAN THU BA): cast(ROUND(isnull(f.UPAfterDc,0)*0.01,0) as int) PriceVAT KHONG nhan VAT (dong co VAT bi comment ngay tren); nhung ngay dong duoi co cot Amount = isnull(f.Price,0)*(1+isnull(f.VAT,0)) MOI thuc su gom VAT. Ten cot noi doi kieu #869/#872: ai cong nham PriceVAT tuong da gom thue se sai",
            dealerNetPricePartGetXClean = "AM TINH — DealerNetPrice_PartGetX KHONG dinh hai bay tren: chi tra cot tho, KHONG co PriceVAT/Amount, KHONG co filter QtyAppr. Nhung co cot TSTUrgentPrice = t.TSTWarrantyPrice TSTUrgentPrice — BAN SAO Y HET TSTWarrantyPrice, ten ngu y gia khan cap khac gia thuong nhung gia tri LUON BANG NHAU — cung ho ten-cot-noi-doi, khac co che (bi danh cua CHINH NO, khong phai cong thuc khac cot khac nhu #880)",
            sendHmcAutoNotGeneralizedFrom694 = "KHONG TONG QUAT HOA: DealerNetPrice_SendHMC_Auto goi SendHMCX voi strReportDateConditionList = rong (bo loc ngay) giong dung dieu #694 tung canh bao cho PartsOrderDetail_SendHMC_Auto. NHUNG co che chan gui lai cua HAI cum khac nhau: DealerNetPrice tu loc theo DIFF GIA (TST_Mst_Part_DNP chua co hoac gia doi); PartsOrderDetail loc theo CHUA GUI qua rpodp NULL. Ca hai deu tu chan gui lai o TANG JOIN, khong phu thuoc ngay => bo loc ngay VO HAI voi viec gui trung, chi la QUET TOAN BO BANG NGUON moi lan chay — ghi ro de khong suy dien qua",
        })).RequireAuthorization();

        app.MapGet("/api/_meta/hmc-send-filters", () => Results.Ok(new
        {
            paysDebtOf878 = "#880 TRA NO #878: mo THAN THAT ..._SendHMCX cua hai cum (PartsOrderDetail :5487 md5 0e0c36b0 187 dong; DealerNetPrice :4700 md5 bf74658f 261 dong) — ca hai CHI CO tren cay V20.2023.Release. Ap luat #369",
            partsOrderDetailFilters = new[]
            {
                "and t.OrderPartType = TST", "and t.DeliveryFormCode = 2", "and t.SupplierStatus in (2,4)",
                "and f.QtyAppr = f.QtyOrd", "and rpodp.OrderPartNo is null -- Chua tung gui HMC",
            },
            qtyApprEqualsQtyOrdBlocksOverApproved = "#880 f.QtyAppr = f.QtyOrd — SO BANG DUNG => dong don hang duoc DUYET NHIEU HON so dat (QtyAppr > QtyOrd) KHONG LOT bo loc => KHONG BAO GIO co mat trong file gui HMC. Dung khuon #355 (= 0 thay vi <= 0) — CA THU HAI, o luong khac. Viet dung phai la f.QtyAppr >= f.QtyOrd",
            doNotGeneralise880 = "AM TINH — KHONG TONG QUAT HOA: ham anh em DealerNetPrice_SendHMCX KHONG dinh bay nay, no dung and (f.TSTPartCode is null or t.TSTWarrantyPrice <> f.TSTWarrantyPrice) tuc gia doi HOAC phu tung moi => dau bang cung la CA BIET cua cum PartsOrderDetail, khong phai khuon cua tang",
            literalsWhereConstantsExist = "BON DIEU KIEN LOC DEU LA LITERAL TRONG KHI TANG CO SAN HANG: TST <= TConst.OrderPartType.TST = TST (da mo o #865); 2 va 4 <= TConst.SupplierStatus.SS_2 = 2 (Da duyet, cho hoan thien) va SS_4 = 4 (Da hoan thien) — lop ay CON CO SS_1 = 1 (Cho duyet) va SS_7 = 7 (Don loi, cho kinh doanh dieu chinh); rieng 2 cua DeliveryFormCode CHUA MO DUOC hang tuong ung (cay 150 co Mst_DeliveryForm_GetAsync nhung chua doc) nen ghi la CHUA XAC DINH, khong doan",
            businessMeaningOfFilter = "Nghia nghiep vu that cua bo loc: CHI don TST, hinh thuc giao 2, nha cung cap o trang thai da-duyet hoac da-hoan-thien, VA duyet DUNG BANG dat, VA chua tung gui",
            confirms695FromRealBody = "XAC NHAN #695 TU THAN THAT — COT PriceVAT KHONG CO VAT: dong --, cast(isnull(ROUND(f.UPAfterDc / 100, 0), 0) as int) * (1 + isnull(f.VAT, 0)) * 0.01 PriceVAT BI COMMENT (dong nay CO VAT), con dong DANG CHAY la , cast(ROUND(isnull(f.UPAfterDc, 0) * 0.01, 0) as int) PriceVAT KHONG nhan VAT. #695 ket luan dung, nay co BANG CHUNG TU THAN THAT thay vi tu vo boc",
            atAtIdentityCompoundsWith878 = "select @@Identity RptID roi gan vao ban WH o CA HAI ham => ho #335, nhung o day hau qua CONG HUONG VOI #878: RptID sai => ban Rpt_* o WH mang khoa sai => LastGetX (lay MAX(RptID), KHONG where) lay nham ban => man da-gui-chua BAO SAI",
            bothWriteOnlyMainAndWh = "ca hai SendHMCX chi ghi _dbMain + _dbWH — KHONG _dbDealer",
            tstMstPartDnpIdentified = "AM TINH: DealerNetPrice_SendHMCX con ghi TST_Mst_Part_DNP (SaveData + InsertHuge) — DUNG BANG ma #810 da ghi no chua-mo-hinh-hoa; nay xac nhan no la BANG SNAPSHOT GIA NET DA GUI, ghi tren ca Main va WH",
        })).RequireAuthorization();

        app.MapGet("/api/report/hmc-last-sent", (string? dealerCode) => Results.Ok(new
        {
            dealerCode = string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode!.Trim(),
            corrects874Again = "#878 DINH CHINH #874 LAN NUA: #874 xep Rpt_DMSSer_{DealerNetPrice,PartsOrderDetail}_* (14 ham) vao PHAN HE THAT SU CHUA CO — SAI. Hai cum ay DA duoc audit o #694 (DealerNetPrice) va #695 (PartsOrderDetail), cong #810",
            whyTheGrepMissed = "VI SAO GREP CUA #874 TRUOT: cac khoi chu thich ghi ten RUT GON (_LastGet, _PartGetX, _SendHMC) hoac gop ({LastGet,PartGet,SendHMC}), con toi grep TEN DAY DU Rpt_DMSSer_..._LastGet => 0 hit cho ca 14 ten du noi dung DA CO. Day la DANG DUONG-TINH-GIA THU HAI cua BUOC 2 (bo sung #357): grep TEN DAY DU truot khi tai lieu ghi TEN RUT GON. Phai grep them HAU TO DAC TRUNG (_SendHMC_Auto, _PartGetX) va TEN BANG NGUON (Rpt_DealerNetPrice, Rpt_PartsOrderDetail)",
            fiveFunctionsActuallyMissing = new[]
            {
                "Rpt_DMSSer_DealerNetPrice_SendHMCX :4700 md5 bf74658f (261 dong)",
                "Rpt_DMSSer_PartsOrderDetail_LastGet :5218 md5 cadf0dc6 (98)",
                "Rpt_DMSSer_PartsOrderDetail_LastGetX :5179 md5 1cc6b0c6 (39)",
                "Rpt_DMSSer_PartsOrderDetail_PartGet :5384 md5 67b1ab6a (103)",
                "Rpt_DMSSer_PartsOrderDetail_SendHMCX :5487 md5 0e0c36b0 (187)",
            },
            wrapperReadBodyNot = "DANG CHU Y: #694 da doc _SendHMC va _SendHMC_Auto (hai VO BOC) nhung CHUA _SendHMCX — tuc THAN THAT chua duoc doc. Khuon X = worker da biet tu lau; day la lan no lam toi bo sot",
            lastSentIgnoresDealer = "#878 LAN GUI GAN NHAT KHONG LOC DAI LY — VA DAY LA KHUON: Rpt_DMSSer_PartsOrderDetail_LastGetX (ca than ham chi 39 dong) chay select MAX(t.RptID) RptID into #tbl_Rpt_PartsOrderDetail from Rpt_PartsOrderDetail t; roi select t.* from Rpt_PartsOrderDetail t inner join #tbl... on t.RptID = f.RptID; — KHONG mot menh de where nao: khong DealerCode, khong ky bao cao. Ham anh em Rpt_DMSSer_DealerNetPrice_LastGetX (:4376) CUNG KHONG co where => CA HAI cum gui HMC bao lan-gui-gan-nhat theo TOAN HE THONG, khong theo dai ly dang hoi",
            businessConsequence878 = "Dai ly A mo man se thay ban ghi ma dai ly B vua gui => tuong minh da gui roi => BO GUI KY DO. Ghep voi phat hien #694 (ban _Auto bo trong bo loc ngay nen gui TOAN BO LICH SU): luong tu dong gui TAT CA, con man tra da-gui-chua lai nhin BAN CUA NGUOI KHAC — hai loi CUNG MOT LUONG",
            miniBehaviour = "Mini: endpoint nay tra lan gui gan nhat CO LOC DAI LY (khi Mini mo hinh hoa hai bang Rpt_DealerNetPrice / Rpt_PartsOrderDetail); hien tai chua mo hinh hoa hai bang do nen chi cong bo ket luan audit",
        })).RequireAuthorization();

        app.MapGet("/api/servicecustomers/all-dl", async (AppDbContext db, ITenantContext t,
            string? cusName, string? address, string? phone, int? start, int? count, bool? onlyActive) =>
        {
            var cn = (cusName ?? "").Trim();
            var ad = (address ?? "").Trim();
            var ph = (phone ?? "").Trim();
            var skip = start ?? 0;
            var take = count is > 0 and <= 500 ? count!.Value : 50;
            var qy = db.ServiceCustomers.Where(x => x.OrgId == t.OrgId)
                .Where(x => cn.Length == 0 || (x.CusName != null && x.CusName.Contains(cn)))
                .Where(x => ad.Length == 0 || (x.Address != null && x.Address.Contains(ad)))
                .Where(x => ph.Length == 0 || (x.Mobile != null && x.Mobile.Contains(ph)))
                // Nguon KHONG loc IsActive (dong bi comment) — Mini cho chon, mac dinh GIONG NGUON.
                .Where(x => onlyActive != true || x.FlagActive == "1");
            var total = await qy.CountAsync();
            var page = await qy
                .OrderByDescending(x => x.CusCode)   // ON DINH; nguon danh Row_Number roi QUEN order by o cau tra ve
                .Skip(skip).Take(take)
                .Select(x => new { x.Id, x.CusCode, x.CusName, x.Address, x.Mobile, x.CusTypeID, x.FlagActive })
                .ToListAsync();
            var codes = page.Select(x => x.CusCode).ToList();
            // #986: nguon dem theo `ro.CusID` (khoa THAT), Mini truoc day dem theo CusName (khoa YEU — trung ten
            // se cong don sai). CusID cua RO luu ma khach (giong CusCode), khong phai Id noi bo — sua lai dung khoa.
            var roCount = (await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.CusID != null && codes.Contains(x.CusID))
                    .Select(x => new { x.CusID }).ToListAsync())
                .GroupBy(x => x.CusID!).ToDictionary(g => g.Key, g => g.Count());
            // #986: nguon con noi `Ser_mst_customertype sut on t.CusTypeID=sut.CusTypeID` de tra `sut.CusPersonType` — port cu bo sot.
            var custTypes = await db.CustomerTypes.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var items = page.Select(x => new
            {
                x.CusCode, x.CusName, x.Address, x.Mobile, x.CusTypeID, x.FlagActive,
                cusPersonType = custTypes.FirstOrDefault(ct => ct.CusTypeCode == x.CusTypeID)?.CusPersonType,   // #986
                checkInCount = roCount.TryGetValue(x.CusCode, out var c) ? c : 0,
            }).ToList();
            return Results.Ok(new
            {
                totalCount = total, start = skip, count = items.Count, items,
                includesInactive = onlyActive != true,
                onlyExistsOnMachine150_877 = "#877: Ser_Customer_GetAllDL — BizCarSv.Customer.cs:630 tren V20.2023.Release, md5 3198bcd3 (209 dong), 1 vo boc; cay laptop KHONG CO. Lay tu hang doi 60 cua #874. DUNG NHAM voi Ser_CustomerCar_GetAllDL (ham KHAC, da port, ghi chu o Program.cs:57327) — hai ten chi khac chu Car",
                activeFilterCommentedAndWouldBeWrongAnyway = "BO LOC CHI-KHACH-DANG-HOAT-DONG BI COMMENT: from Ser_Customer t where (1=1) --and t.IsActive = 1 => danh sach tra ve GOM CA KHACH DA BI XOA MEM. Va neu ai bat lai dong ay thi VAN SAI: no so voi SO 1 (khong nhay) trong khi cap ham bat/tat ghi CHUOI True/False (#855 + #875) => cot IsActive cua Ser_Customer dang co BA cach hieu trong cung mot cum: (1) ghi True/False, (2) guard so Flag.Inactive = chuoi 0, (3) bo loc so = so 1. KHONG cach nao khop cach nao",
                deadPlaceholderNoSlotInSql = "PLACEHOLDER CHET — DUNG, TRUYEN VAO Replace, NHUNG SQL KHONG CO CHO CAM: zzzzClauseWhereDealerCodeList2 = BuildClauseConditionList(and, rt.DealerCode, strDealerCodeList, |) va duoc truyen vao StringUtils.Replace, nhung chuoi SQL KHONG he chua ten placeholder do va alias rt KHONG ton tai trong cau nao (grep vung ham: rt. chi khop o CHINH DONG KHAI BAO; hai hit con lai la nResultRecordStart. — duong tinh gia cua phep grep, da kiem lai tung dong) => BO LOC DAI LY THU HAI KHONG BAO GIO DUOC AP. Cung ho #811 va #828 nhung day la dang placeholder KHONG CO CHO CAM: Replace chay, khong thay gi, KHONG BAO LOI",
                pagingWithoutOrderByOnReturn = "PHAN TRANG BANG Row_Number() NHUNG CAU TRA VE KHONG ORDER BY (lai #415, y nhu #876): select *, Row_Number() over (order by t.CusID desc) MyRowIdx into #tbl_customer_tmp ...; roi cat trang bang MyRowIdx between @Start and @End; roi ---- Return: select t.*, IsNull(t_ro.CheckInCount,0) ... from #tbl_customer_Filter t ... ; KHONG co order by => trang duoc cat DUNG nhung THU TU TRONG TRANG khong dam bao => nguoi dung lat trang co the thay danh sach nhay lung tung du du lieu khong doi. Va khoa sap xep la t.CusID desc — KHOA KY THUAT, khong phai thu tu nghiep vu",
                twoThingsIAlmostReportedWrongly = "KIEM ROI MOI BAO — hai thu toi suyt bao nham: (1) chi drop mot trong ba bang tam — SAI, doc tiep thi co du ba drop table (_tmp, _Filter, _Ser_RO_Count;), lan doc dau bi cat vung; (2) menh de (1=1 ...Tel...) OR (1=1 ...Mobile...) luon TRUE khi mot ve rong — SAI, ca hai ve deu dung tu CUNG strPhonePattern nen hoac cung rong hoac cung co. Ghi lai vi dung tinh than #362/#364: DOC DU VUNG ROI MOI KET LUAN",
                positiveLeftJoinsAndParameterisation = "AM TINH: left join Ser_mst_customertype va left join #tbl_Ser_RO_Count + IsNull(...,0) => KHONG nuot dong. CusName/Address/Tel/Mobile loc qua BuildClauseConditionSingle(... like ... @param ...) => THAM SO HOA",
            });
        }).RequireAuthorization();

        app.MapGet("/api/repairorders/for-stockout-order", async (AppDbContext db, ITenantContext t,
            DateTime? checkInDate, string? plateNo, string? roNo, string? cusName) =>
        {
            var pn = (plateNo ?? "").Trim();
            var rn = (roNo ?? "").Trim();
            var cn = (cusName ?? "").Trim();
            // Danh sach DEN cua nguon: not in (CRE, W4P, REJ, NORE) — anh xa sang ma trang thai cua MiniHTC.
            var excluded = new[] { "Created", "Wait4Part", "Rejected", "NotResponding" };
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId)
                .Where(x => !excluded.Contains(x.Status))
                .Where(x => checkInDate == null || (x.CheckInDate != null && x.CheckInDate >= checkInDate))
                .Where(x => pn.Length == 0 || (x.LicensePlate != null && x.LicensePlate.Contains(pn)))
                .Where(x => rn.Length == 0 || x.RONo == rn)
                .Where(x => cn.Length == 0 || (x.CusName != null && x.CusName.Contains(cn)))
                .OrderByDescending(x => x.CheckInDate)        // VA BAY #415: nguon dat order by o cau INTO nen mat
                .AsNoTracking().ToListAsync();
            // #985: nguon con tra DealerCode/CusID/CusAddress/ModelID (ro.ModelID join Ser_MST_Model chi de xac
            // nhan ModelID la ma model hop le — MiniHTC.RepairOrder.ModelID da luu THANG ma model, khong phai
            // khoa noi bo can dich, nen join khong sinh them cot moi ngoai chinh no) — port cu bo sot ca 4 cot dau.
            var rows = ros.Select(x => new
            {
                x.RONo, x.DealerCode, x.CusID, x.CusName, x.CusAddress, x.ModelID,
                x.LicensePlate, x.Vin, x.CheckInDate, x.Creator, x.Status, x.CreatedAt,
            }).ToList();
            return Results.Ok(new
            {
                count = rows.Count, items = rows,
                onlyExistsOnMachine150_876 = "#876: Ser_RO_GetForStockOutOrder — BizCarSv.Service.RO.cs:7230 tren V20.2023.Release, md5 ad4dfc95 (166 dong), 1 vo boc; cay laptop V20 KHONG CO (grep = rong). Lay tu hang doi 60 cua #874",
                sourceOrderByOnSelectIntoIsUseless = "ORDER BY DAT TREN SELECT ... INTO => VO NGHIA, VA CAU TRA VE KHONG SAP XEP (luat #415): select ro.ROID into #tbl_ro from Ser_RO ro where 1=1 ... order by ro.CheckInDate desc; roi --Return select ... from #tbl_ro t inner join ser_RO ro ... where (1=1); KHONG co order by. Bang tam KHONG giu thu tu => man chon phieu de lap don xuat kho tra danh sach THU TU TUY Y du tac gia ro rang muon MOI NHAT TRUOC. Mini them OrderByDescending(CheckInDate) o cau tra ve",
                blacklistDiffersFromOtherScreen = "DANH SACH DEN — VA LECH VOI DANH SACH DEN CUA MAN KHAC: day dung and ro.Status not in (CRE, W4P, REJ, NORE) tuc loai 4 ma; khoi da ghi o Program.cs:25983 dung RO.Status NOT IN (CRE, PRT, HPA, NORE, REJ) tuc loai 5 ma => man nay KHONG loai PRT/HPA (cho phu tung / co phu tung) nhung LOAI THEM W4P. Cung cau hoi phieu-nao-con-dung-duoc, HAI cau tra loi",
                blacklistLetsNewStatusesThrough = "va vi la danh sach DEN, moi trang thai MOI THEM VE SAU TU DONG LOT VAO ca hai man — khong ai phai sua gi. Bang trang thai day du da dem o #869: CRE, PRT, HRO, INGA, RPRD, CEND, PAID, FNS, REJ, W4P, HPA, NORE => man nay giu lai 8 ma (PRT, HRO, INGA, RPRD, CEND, PAID, FNS, HPA); man kia giu 6 ma (HRO, INGA, RPRD, CEND, PAID, FNS)",
                switchedFromListToLikeOldLineKept = "DOI TU LOC DANH SACH SANG LOC LIKE, DONG CU CON NGUYEN (port dong ACTIVE): dong //string ...= BuildClauseConditionList(and, ro.CusName, strCusNameList, |) BI COMMENT, dong active la BuildClauseConditionSingle(and, ro.CusName, like, @strCusNameList, strCusNameList, ref alParamsCoupleSql) => ten bien van la ...List nhung nay nhan MOT gia tri va so bang like => TEN NOI DOI (ho #850/#872). BuildClauseConditionSingle CO tham so hoa (@strCusNameList) nen khong injection",
                positiveAvoidsTwoTrapsOf860 = "AM TINH: man nay TRANH duoc dung hai bay cua #860/#862 — no loc va hien thi ro.PlateNo, ro.CusName, ro.FrameNo, ro.CusAddress LAY THANG TU Ser_RO, khong join sang Ser_Customer/ser_car => KHONG co join cam, KHONG lay bien so tu bang khach (phieu sua chua luu BAN SAO cac truong nay)",
                positiveLeftJoinModelCatalog = "AM TINH: left join [@strDBName_CommonCenter].[dbo].Ser_MST_Model => danh muc model tu DB TRUNG TAM (ho #853) nhung la LEFT JOIN nen KHONG mat dong khi model vang danh muc — DUNG",
                positiveCheckInDateParameterised = "AM TINH: strCheckInDate di qua BuildClause(..., @p, ref alParamsCoupleSql) => THAM SO HOA",
            });
        }).RequireAuthorization();

        app.MapGet("/api/_meta/source-tree-gap-measured", () => Results.Ok(new
        {
            corrects873 = "#874 SUA LAI #873: o do toi viet danh sach man can port dang thieu dung chung ay (168) dau viec — do la SUY RA tu con so lech danh muc, KHONG PHAI DO",
            threeFilterLayers = new[]
            {
                "(1) 168 ten chi-co-o-150 -> grep tung ten trong Program.cs: 72 DA CO TEN trong MiniHTC, 96 chua",
                "(2) trong 96 chua co: 46 la ban *Async, va 36 trong so do CO ban KHONG-Async DA PORT => chi la cap dong bo/bat dong bo cua cung mot nghiep vu",
                "(3) CON LAI THAT SU: 60",
            },
            correctNumberIs60Not168 = "Con so dung la 60, khong phai 168. Lech 2,8 lan",
            repeatsLesson362 = "Lap lai dung bai hoc #362 (do truoc khi viet) — va lan nay toi vi pham NGAY O VONG KE TIEP. Ghi lai de nho: con so LECH DANH MUC khong bang con so VIEC CON PHAI LAM; giua chung co it nhat BA TANG LOC",
            mostOf60IsParityNotNewScreens = new[]
            {
                "Ser_ROWarrantyReportHTC_*_New20230417 (7)", "Ser_RO_GetStatusList*_New20230220/23 (4)",
                "SerStockInGet_New20240115 / _WH_... / _New20230620", "SerStockOutSearch{,_WH}_New20240115",
                "SerStockOutCreate_New20240115", "SerStockBalanceQuantityGet_New20240115",
                "SerROStatusUpdatePaid_New20230220", "Ser_CustomerCareStatusUpdate_New20240530",
                "Ser_ROWarrantyReport_{Get,Update_V2}_New20230220", "SerWarrantyRepairRpt_New20230417",
                "Ser_InvReportRevenueRpt_New20230417", "Ser_InvReportTotalStockOutDetailRpt_New20230623",
            },
            genuinelyNewSubsystems = new[]
            {
                "Rpt_DMSSer_DealerNetPrice_{LastGet,PartGet,SendHMC}{,X,_Auto} (7)",
                "Rpt_DMSSer_PartsOrderDetail_{LastGet,PartGet,SendHMC}{,X,_Auto} (7)",
                "CreatFileDNPSendHMC + CreatFilePODSendHMC", "TST_Mst_Part_SyncPartInfo_DMSDealer{,Async}",
                "Ser_CampaignMarketing_GetSpecial", "Ser_Customer_Active", "Ser_Customer_GetAllDL",
                "Ser_RO_GetForStockOutOrder", "Ser_ROAttachment_UpdateFlagHMC",
                "Ser_ROWarrantyReportHTCDealer_GetWH", "Report_KPIGet_Real_WHX_New20221101",
            },
            previousRoundsDidReadThe150Tree = "AM TINH: phan da co (72/168) chung minh cac vong truoc DA doc cay 150 — OSVeloca_*, HCC_NoShow_*, CommonSignIn2026NC, CarSv_SerCarUpdate_Key*, UploadFileV2_ForRO, Ser_SupplierPayment_* deu da xuat hien trong Program.cs => KHONG phai chi doc cay laptop nhu #873 ngu y. Phat bieu dung la: hang doi lay tu cay laptop BO SOT 60 dau viec, chu khong phai ca 168",
        })).RequireAuthorization();

        app.MapGet("/api/_meta/source-tree-function-gap", () => Results.Ok(new
        {
            method = "grep -rhoE ^[[:space:]]*public[[:space:]]+(DataSet|void|ArrayList|string|int|bool)[[:space:]]+[A-Za-z0-9_]+\\( tren TERP.BizCarSv cua CA HAI cay, rut ten, sort -u, roi comm",
            laptopV20FunctionCount = 2859,
            machine150FunctionCount = 3018,
            only150Count = 168,
            onlyLaptopCount = 9,
            only150ByPrefix = new[]
            {
                "Ser_* : 98 (lon nhat la dot _New20230220 khoang 13 ham: Ser_RO_Get_New20230220, Ser_RO_GetStatusList{,02}_..._New20230220, Ser_RO_Update_New20230220, Ser_RO_UpdateAmountFromMC_New20230220, kem ban _WH va ...GetClaimX; cong Ser_RO_GetWarranty_V2_New20230417, Ser_RO_UpdateMemberVoucher, Ser_SupplierPayment_{Get,Save,Appr}Async)",
                "OSVeloca_* : 15 (TOAN BO phan he dong bo sang he Veloca — ...Ser_RO_Get, ...Ser_Inv_StockIn/Out_*, ...UpdFlagSyncVeloca, kem hai ban _New20240606). Khop ghi chu da co: Veloca/iDealer chi o 150",
                "Rpt_DMSSer_* : hai cum gui HMC (DealerNetPrice va PartsOrderDetail: _LastGet, _PartGet, _SendHMC, ...X, ..._Auto) + Rpt_DMSSer_Warranty_MainPart..._New20230417",
                "Tang *Async gan nhu KHONG TON TAI tren laptop: Mst_DeliveryLocation_{Get,Add,Update,Delete}Async, Mst_{DeliveryForm,OrderComplainType,OrderComplainImageType}_GetAsync, Req_PartPrice_*Async, TST_Mst_*Async, Rpt_{SlowRotationParts,AbilitySupplyParts}{,_WH}Async, UploadFileV2_ForRO{,Async}",
                "CarSv_SerCarUpdate_Key{PlateNo,VIN}{,Async}, CarSv_Ser_CustomerCar_MBSCreate{,Async}, CommonSignIn2026NC, HCC_NoShow_CreateOS, CreatFile{DNP,POD}SendHMC, Report_KPI*_New20221101",
                "Blt_Bulletin_Get_byVin_New20221114 => THE HE THU TU cua byVin, bo sung cho #853 (o do liet ke 9 ham/4 bien the TREN CAY LAPTOP)",
            },
            onlyLaptop = new[]
            {
                "SerROStatusUpdatePaid_New20160628", "SerROStatusUpdatePaid_New20220926", "SerStockInGet_New20221013",
                "Ser_Order_Part_CreateTST", "Ser_Suggest_Price_Get", "Ser_Suggest_Price_SaveTST",
                "TST_Mst_Part_Bravo_Get", "Sync_HMC", "SequenceGetForPXNCC",
            },
            neitherTreeIsASubsetOfTheOther = "9 ham CHI CO tren laptop => bang chung cay laptop KHONG PHAI TAP CON cua cay 150: moi cay co thu cay kia khong co",
            consequenceForThisGrind = "HE QUA CHO CHINH DOT GRIND NAY (ghi thang, khong to hong): moi vong tu truoc toi nay deu CHON MAN TU CAY LAPTOP roi moi doi chieu 150. Voi 168 ham chi co o 150, DANH SACH MAN CAN PORT DANG THIEU dung chung ay dau viec — trong do co ca phan he Veloca va toan bo tang Async. Mau so `2800 KHONG bao gom chung. Tu nay khi lap hang doi phai quet CA HAI cay roi hop nhat, va ghi ro man thuoc CAY NAO",
        })).RequireAuthorization();

        app.MapGet("/api/_meta/ro-status-name-copies", () => Results.Ok(new
        {
            retracts360Prediction = "#871 RUT LAI DU DOAN CUA CHINH #360: o do toi viet kha nang 21 ban da lech nhau la CAO. Nay DO THAT bang cach trich 22 dong sau moi site, rut chu ky when ro.Status in (...) then N(...) + nhanh else roi sort | uniq -c: laptop V20 cho 21/21 chu ky GIONG HET (1 nhom duy nhat), may 150 cho 31/31 GIONG HET (1 nhom duy nhat) => 0 BAN LECH. Du doan SAI",
            selfLesson = "BAI HOC TU SOI: cau kha nang ... la cao la SUY DOAN, trong khi luat cua chinh dot grind nay la DEM TRUOC. Lan nay chi phi dem chi la MOT VONG LAP SHELL",
            mainConclusionOf869Stands = "KET LUAN CHINH CUA #869 VAN NGUYEN: ham SQL dbo.ROStatus_GetStatusNameByCode KHONG NOI NAO GOI THAT — 0/21 tren laptop va 0/31 tren may 150; moi site deu la dong bi comment => no ky thuat van that (doi MOT trang thai = sua 21 hoac 31 cho), chi la HIEN TAI CHUNG CHUA LECH",
            laptopDistribution = new[] { "BizCarSv.WH.cs: 7", "BizCarSv.ZTemp.cs: 6", "BizCarSv.Service01.cs: 5", "BizCarSv.Service.Report.cs: 3", "TONG: 21 site / 4 file / 0 goi that" },
            machine150Distribution = new[] { "BizCarSv.WH.cs: 8", "BizCarSv.ZTemp.cs: 6", "BizCarSv.Service01.cs: 6", "BizCarSv.Service.RO.cs: 5", "BizCarSv.zzzzCode.cs: 3", "BizCarSv.Service.Report.cs: 3", "TONG: 31 site / 6 file / 0 goi that" },
            duplicationIsStillGrowing = "HAI CAY NGUON KHAC NHAU VE QUY MO NHAN BAN (bo sung #352): cay moi co THEM 10 ban sao va 2 FILE MOI mang khuon nay (Service.RO.cs, zzzzCode.cs) => NHAN BAN VAN DANG TIEP DIEN, khong phai di san dong bang",
            canonicalSignature = new[]
            {
                "CRE, PRT, HRO -> Cho sua", "INGA -> Dang sua", "RPRD -> Sua xong",
                "CEND -> Kiem tra cuoi cung", "PAID -> Thanh toan xong", "FNS -> Da giao xe",
                "REJ -> Lenh huy", "W4P, HPA, NORE -> Huy, Hen lai", "else -> Khong xac dinh",
            },
            miniUsesOneSharedMap = "MiniHTC dung DUNG MOT bang anh xa nay cho moi bao cao (da ap o #869/#870), KHONG chep lai",
        })).RequireAuthorization();

        // ===== 🔴 #5890 SỬA `status` THÀNH DANH SÁCH NHIỀU GIÁ TRỊ cho `FrmReportROByDate` =====
        // Màn `FrmReportROByDate` (nguồn, `Views/Services/FrmReportROByDate.cs`) build `strStatusList` bằng
        // `Util.StretchListString` từ NHIỀU checkbox cùng lúc (vd tick "Chờ sửa"+"Đang sửa" ⇒ gửi MỘT DANH SÁCH
        // nhiều mã trạng thái), và biz `Ser_RO_Sumary` lọc `ro.Status IN (@list)` qua macro
        // `zzzzClauseWhere_strStatusList`. Route cũ chỉ so `x.Status == st` (MỘT giá trị) ⇒ không thể tái hiện
        // bất kỳ tổ hợp 2+ checkbox nào — đây mới là cách dùng BÌNH THƯỜNG của màn (một checkbox "Chờ sửa" một
        // mình đã cần OR nhiều trạng thái con). Sửa nhận `status` dạng CSV, lọc bằng `.Contains()`.
        app.MapGet("/api/report/ro-summary", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? status) =>
        {
            var statusList = (status ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId)
                .Where(x => fromDate == null || (x.CheckInDate != null && x.CheckInDate >= fromDate))
                // DUNG BIEN: < ToDate + 1 ngay (nguon dung <= ToDate nen mat ca ngay cuoi)
                .Where(x => toDate == null || (x.CheckInDate != null && x.CheckInDate < toDate!.Value.AddDays(1)))
                .Where(x => statusList.Count == 0 || statusList.Contains(x.Status))
                .Select(x => new { x.Id, x.RONo, x.LicensePlate, x.CusRequest, x.CheckInDate, x.Km, x.Status, x.Vin })
                .ToListAsync();
            var ids = ros.Select(x => x.Id).ToList();
            var partRows = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && ids.Contains(x.RoId))
                .Select(x => new { x.RoId, x.UnitPrice, x.NeedQty, x.Factor, x.Vat }).ToListAsync();
            var serRows = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && ids.Contains(x.RoId))
                .Select(x => new { x.RoId, x.Price, x.Factor, x.Vat }).ToListAsync();
            var partSum = partRows.GroupBy(x => x.RoId).ToDictionary(g => g.Key,
                g => g.Sum(x => x.UnitPrice * x.NeedQty * (x.Factor == 0m ? 1m : x.Factor) * (1m + x.Vat * 0.01m)));
            var serSum = serRows.GroupBy(x => x.RoId).ToDictionary(g => g.Key,
                g => g.Sum(x => x.Price * (x.Factor == 0m ? 1m : x.Factor) * (1m + x.Vat * 0.01m)));
            var statusText = new Dictionary<string, string>
            {
                ["Created"] = "Chờ sửa", ["HasRO"] = "Chờ sửa", ["InGarage"] = "Đang sửa",
                ["Repaired"] = "Sửa xong", ["CheckEnd"] = "Kiểm tra cuối cùng", ["Paid"] = "Thanh toán xong",
                ["Finished"] = "Đã giao xe", ["Rejected"] = "Lệnh hủy",
            };
            var items = ros.Select(r => new
            {
                roNo = r.RONo, plateNo = r.LicensePlate, r.CusRequest, r.CheckInDate, r.Km, r.Vin,
                roStatus = r.Status,
                statusName = statusText.TryGetValue(r.Status, out var sn) ? sn : "Không xác định",
                revenue = (partSum.TryGetValue(r.Id, out var pv) ? pv : 0m) + (serSum.TryGetValue(r.Id, out var sv) ? sv : 0m),
            }).OrderByDescending(x => x.CheckInDate).ToList();
            return Results.Ok(new
            {
                fromDate, toDate, status = statusList.Count > 0 ? statusList : null,
                count = items.Count, totalRevenue = items.Sum(x => x.revenue), items,
                positiveDateFilterIsSargable = "#870 AM TINH: AND ro.CheckInDate >= @FromDate AND ro.CheckInDate <= @ToDate — KHONG datediff(day, ..., ro.CheckInDate) => SQL Server DUNG DUOC INDEX tren CheckInDate. Trai han #860/#861/#862/#868/#869 deu boc cot trong datediff",
                butUpperBoundLosesLastDay = "NHUNG <= @ToDate TREN COT DATETIME => MAT NGAY CUOI (luat #415): CheckInDate la datetime, @ToDate bake dang yyyy-MM-dd nen so sanh thanh <= ngay-do 00:00:00 => MOI PHIEU tiep nhan trong NGAY CUOI bi loai khoi bao cao. Viet dung la < dateadd(day, 1, @ToDate). Ham nay DUNG VE INDEX nhung SAI VE BIEN, con cac ham datediff kia SAI VE INDEX nhung DUNG VE BIEN (vi datediff(day,...) cat phan gio) => KHONG ham nao trong file lam dung CA HAI",
                datesStillBaked = "@FromDate/@ToDate van BAKE TRONG NHAY qua StringUtils.Replace => INJECTION (ho #846)",
                vatDivisionThirdCaseWithFileCount = "VAT/100 — CA THU BA TRONG FILE. Dem toan BizCarSv.Service.Report.cs: VAT/100 = 9 cho, VAT*0.01 = 35 cho (GIONG HET tren may 150) => cach viet DUNG ap dao 35:9 nhung 9 cho VAN AM THAM MAT THUE neu cot VAT kieu nguyen. Ba ham dung /100: #860, #867, day; ba ham dung *0.01: #861, #868, #869",
                columnNameLies = "TEN COT NOI DOI: , Ro.RoNo as SoPhieuThanhToan — cot So phieu thanh toan thuc ra la SO PHIEU SUA CHUA. Va ngay dong dau da co LS-+ro.RONo RONo => CUNG MOT GIA TRI xuat hien HAI LAN duoi HAI TEN, mot ban co tien to LS- mot ban khong => nguoi dung doi chieu hai cot se thay khac nhau",
                carTableJoinedTwiceWithDifferentKeys = "BANG Ser_Car DUOC JOIN HAI LAN VOI HAI BO KHOA KHAC NHAU: o #tbl_ro dung inner join ser_car car on ro.CarID=car.CarID and ro.CusID=car.CusID and ro.DealerCode=car.DealerCode (BO BA); o cau chinh dung left join Ser_Car scar on ro.CarID = scar.CarID (CHI CarID) => neu CarID khong duy nhat xuyen dai ly thi lan join thu hai NO DONG, va cac cot scar_*, smm_*, TradeMarkNameModel co the thuoc CHIEC XE CUA DAI LY KHAC",
                concatWithoutIsnull = "NOI CHUOI KHONG ISNULL: (tm.TradeMarkName + chuoi - + smm.ModelName) as TradeMarkNameModel => NULL o MOT ve lam CA CHUOI thanh NULL => xe thieu nhan hieu HOAC thieu model ra O TRONG thay vi hien phan con co. Hai left join ngay tren do CO Y cho phep NULL, roi dong nay PHA y do",
                modelCatalogFromCentralDb = "left join [@strDBName_CommonCenter].[dbo].Ser_MST_Model => danh muc model doc tu DB TRUNG TAM (ho #853)",
                positiveCaseElseAndSecondCopy = "AM TINH: case trang thai CO else, va day la BAN SAO THU HAI cua bang anh xa da dem o #869 (21 ban); chu thich -------issue 1040 cho biet vi sao ROStatus_GetStatusNameByCode bi comment o cho nay",
                positiveLeftJoinTotalsAndActiveLines = "AM TINH: hai left join vao bang tam tong tien + IsNull(..., 0) => phieu khong co dong van ra Revenue = 0 (DUNG). Va khoi tinh Revenue bang TRUY VAN CON nam ngay do nhung DA BI COMMENT; ban ACTIVE dung bang tam => port dong ACTIVE",
                twoMachinesVerified870 = "md5 chuan hoa b23eaa7d KHOP may 150; so dem VAT/100 = 9 va VAT*0.01 = 35 cung khop hai may",
            });
        }).RequireAuthorization();

        app.MapGet("/api/report/ro-service-statistic", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? status) =>
        {
            var st = (status ?? "").Trim();
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId)
                .Where(x => fromDate == null || (x.CheckInDate != null && x.CheckInDate >= fromDate))
                .Where(x => toDate == null || (x.CheckInDate != null && x.CheckInDate < toDate!.Value.AddDays(1)))
                .Where(x => st.Length == 0 || x.Status == st)
                .Select(x => new { x.Id, x.RONo, x.LicensePlate, x.CheckInDate, x.Status })
                .ToListAsync();
            var ids = ros.Select(x => x.Id).ToList();
            var roMap = ros.ToDictionary(x => x.Id, x => x);
            var items = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && ids.Contains(x.RoId))
                .Select(x => new { x.RoId, x.SerCode, x.SerName, x.Price, x.Factor, x.Vat }).ToListAsync();
            var catalog = (await db.Masters.Where(x => x.OrgId == t.OrgId && x.Category == "Ser_Mst_Service")
                .Select(x => x.Code).ToListAsync()).ToHashSet();
            var rows = items.Select(i =>
            {
                var ro = roMap[i.RoId];
                var f = i.Factor == 0m ? 1m : i.Factor;
                var baseAmt = f * i.Price;
                return new
                {
                    roNo = ro.RONo, plateNo = ro.LicensePlate, ro.CheckInDate,
                    i.SerCode, i.SerName, factor = f, price = i.Price, vat = i.Vat,
                    amount = baseAmt + baseAmt * i.Vat * 0.01m,
                    roStatus = ro.Status,
                    inCatalog = catalog.Count == 0 || catalog.Contains(i.SerCode),
                };
            }).OrderBy(x => x.roNo).ToList();
            return Results.Ok(new
            {
                fromDate, toDate, status = st.Length > 0 ? st : null,
                count = rows.Count, totalAmount = rows.Sum(x => x.amount),
                rowsSourceWouldDrop = rows.Count(x => !x.inCatalog), items = rows,
                sourceStatusNameFunctionIsCommentedEverywhere = "#869: trong bao cao nay --, dbo.ROStatus_GetStatusNameByCode(ro.Status) StatusName BI COMMENT, thay bang mot case ... end StatusName viet thang. Dem ca TERP.BizCarSv: ten ham ay xuat hien 21 LAN va CA 21 LAN deu nam tren dong BI COMMENT, 0 lan duoc goi that => tang CO mot ham SQL chuan hoa ten trang thai nhung KHONG NOI NAO DUNG; moi bao cao TU CHEP mot bang anh xa case rieng => 21 BAN SAO cua cung mot tri thuc nghiep vu. Them/doi MOT trang thai phai sua 21 CHO, va khong gi bao dam 21 ban ay giong nhau. Day la luat #358 ap o QUY MO CA TANG, va no DO DUOC",
                positiveCaseHasElse = "AM TINH: case o day CO else N(Khong xac dinh) => ma la van ra chu, khong ra NULL. Trai han #837 (SerCampaign_ListCustomerGet) noi case KHONG co else nen ma ngoai {1,2,3} ra NULL => MAU DUNG cho viec anh xa trang thai la ham nay",
                statusMapFromSource = new[]
                {
                    "CRE, PRT, HRO -> Cho sua", "INGA -> Dang sua", "RPRD -> Sua xong",
                    "CEND -> Kiem tra cuoi cung", "PAID -> Thanh toan xong (chu thich ----Issue 981)",
                    "FNS -> Da giao xe", "REJ -> Lenh huy", "W4P, HPA, NORE -> Huy, Hen lai", "else -> Khong xac dinh",
                },
                confirmsNoreIsCancelHere = "XAC NHAN #862: NORE o day duoc gop vao nhom HUY, dung nhu hang Cancel = W4P,HPA,NORE => cung mot ma NORE nay da thay BA cach doi xu: trang thai rieng (#862 Ser_RO_Sumary_NotResponding), nhom huy (day + hang Cancel), va BI LOAI khoi danh sach den (Program.cs:25983)",
                whVersionDiffersOnlyByMissingDrop = "AM TINH + rui ro co dieu kien: diff chuan hoa (bo hoa/thuong) Ser_RO_Statistic_Service vs Ser_RO_Statistic_Service_WH (WH.cs:10820, md5 34549d8d) khac DUY NHAT o ten ham/ma loi, _dbDealer vs _dbWH, VA mot khoi: ban thuong co ---- Clear For Debug: + drop table #tbl_Ser_RO; con ban _WH KHONG co. #temp song theo PHIEN; ADO.NET pooling thuong gui sp_reset_connection khi tra ket noi ve pool nen no DUOC DON — nhung neu cung MOT ket noi dang mo chay lo nay HAI LAN (vi du trong cung mot transaction) thi lan thu hai gap There is already an object named #tbl_Ser_RO. Ghi la RUI RO CO DIEU KIEN, khong phai loi chac chan",
                notAllWhPairsDiffer = "THONG TIN NGUOC dang gia: Rpt_Correct_Repair_Rate vs _WH co BA khac biet nghiep vu (da ghi truoc do), con cap nay KHONG co khac biet nghiep vu nao => KHONG phai cap _WH nao cung lech; phai DIFF TUNG CAP",
                fourChecksOf359 = "BON PHEP KIEM BAT BUOC cua #359: (1) THUE: ...*isnull(si.VAT,0)*0.01 => DUNG, khong chia nguyen; (2) SO LUONG: isnull(si.Factor,0)*isnull(si.Price,0) — KHONG nhan Quantity (giong #860/#868 cho dich vu); (3) LOC NGAY: @FromDate/@ToDate BAKE TRONG NHAY + datediff tren cot => injection + non-sargable; (4) LOC DAI LY: BuildClauseConditionList(and, ro.DealerCode, strDealerCodeList, |) => DANH SACH, on. Hai dung hai sai — KHONG giong bat ky ham nao da doc trong cung file, dung nhu #359 du bao",
                innerJoinServiceCatalog = "INNER JOIN Ser_Mst_Service ss => dich vu bi xoa khoi danh muc lam MAT DONG (#410), nhu #861/#867. Mini dem rowsSourceWouldDrop thay vi cat dong",
                hardcodedPrefix869 = "LS- + ro.RONO AS RONO — tien to cung, lap lai #860/#861/#862",
                twoMachinesVerified869 = "md5 chuan hoa 4adab057 KHOP may 150",
            });
        }).RequireAuthorization();

        app.MapGet("/api/report/ro-profit", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate) =>
        {
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId)
                .Where(x => fromDate == null || (x.CheckInDate != null && x.CheckInDate >= fromDate))
                .Where(x => toDate == null || (x.CheckInDate != null && x.CheckInDate < toDate!.Value.AddDays(1)))
                .Where(x => x.Status == "Finished" || x.Status == "Paid")
                .Select(x => new { x.Id, x.RONo, x.LicensePlate, x.CusName, x.CusRequest, x.CheckInDate })
                .ToListAsync();
            var ids = ros.Select(x => x.Id).ToList();
            var ser = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && ids.Contains(x.RoId))
                .Select(x => new { x.RoId, x.Price, x.Factor, x.Vat }).ToListAsync();
            var part = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && ids.Contains(x.RoId))
                .Select(x => new { x.RoId, x.UnitPrice, x.NeedQty, x.Factor, x.Vat }).ToListAsync();
            var mccFifo = await db.Masters.AnyAsync(m => m.OrgId == t.OrgId && m.Category == "Mst_Param"
                && m.Code == "MCC" && m.Name == "FIFO");
            var serSum = ser.GroupBy(x => x.RoId).ToDictionary(g => g.Key,
                g => g.Sum(x => x.Price * (x.Factor == 0m ? 1m : x.Factor) * (1m + x.Vat * 0.01m)));
            var partSum = part.GroupBy(x => x.RoId).ToDictionary(g => g.Key,
                g => g.Sum(x => x.UnitPrice * x.NeedQty * (x.Factor == 0m ? 1m : x.Factor) * (1m + x.Vat * 0.01m)));
            var items = ros.Select(r => new
            {
                roNo = r.RONo, plateNo = r.LicensePlate, r.CusName, r.CusRequest, r.CheckInDate,
                serPrice = serSum.TryGetValue(r.Id, out var sv) ? sv : 0m,
                partOut = partSum.TryGetValue(r.Id, out var pv) ? pv : 0m,
            }).ToList();
            return Results.Ok(new
            {
                fromDate, toDate, costMethodIsFifo = mccFifo,
                count = items.Count, items,
                costSideNotModelled = "Mini chua mo hinh hoa chuoi Ser_Inv_StockOutOrder + StockOutDetail + PartInstance + StockInDetail nen KHONG tinh PartIn — tra ve doanh thu (serPrice, partOut) va co costMethodIsFifo de biet nguon co tinh gia von hay khong",
                sourceCostIsZeroWhenNotFifo = "#868 GIA VON = 0 KHI DAI LY KHONG DUNG FIFO: case when (select paramvalue from mst_param where dealercode=@DealerCode and paramcode=MCC and paramtype=MCC) = FIFO then isnull(sidd.Price, 0) Else (chuoi 0) -- isnull(dbo.GetAverageCost(@DealerCode, sidd.PartID, isnull(spp.StockOutDateTime, spp.StockOutTime)), 0). Nhanh Else tra chuoi 0 con loi goi GetAverageCost — thu THUC SU tinh gia von binh quan — DANG BI COMMENT. Port dong ACTIVE => dai ly cau hinh phuong phap BINH QUAN co GIA VON PHU TUNG = 0 => Profit = TOAN BO doanh thu. Mot dong comment quyet dinh toan bo con so lai/lo",
                sourceElseReturnsStringInNumericCase = "Else chuoi 0 con la CHUOI trong bieu thuc so (then isnull(sidd.Price,0) la numeric) => case tra kieu hon hop, SQL Server phai ep kieu",
                sumCostIsZeroButStillInFormula = "SumCost LA HANG SO 0 NHUNG VAN NAM TRONG CONG THUC: , 0 SumCost roi (SerPrice + PartOut - PartIn - SumCost) Profit => PHEP TRU VO NGHIA. Khac #867 o cho: o do SumCost chi la cot thua; o day no THAM GIA cong thuc lai nen nguoi doc tuong gia von da duoc tru HAI LAN (PartIn va SumCost) trong khi thuc te chi MOT",
                vatIsCorrectHereUnlikeSibling = "AM TINH: ca ba cho deu dung VAT*0.01 (dich vu, phu tung ra, phu tung vao) => DUNG. Trong CUNG MOT HO Ser_RO_ReportResult_Revenue_*: anh em _ByEngineer (#867) dung VAT/100 (CHIA NGUYEN, MAT THUE) con _ByRO (day) dung *0.01 => hai bao cao cung ho, cung file, HAI CONG THUC THUE KHAC NHAU => so lieu khong the doi chieu",
                serviceMissesQuantityAgain = "DICH VU KHONG NHAN SO LUONG, PHU TUNG THI CO — lap lai dung bat doi xung cua #860: dich vu Price*Factor*(...) THIEU Quantity; phu tung co ROPAQuantity / SOQuantity",
                bakesDealerCodeAndOnlyOneDealer = "BAKE @DealerCode TRONG NHAY (4 cho) cung @FromDate/@ToDate => INJECTION (ho #846/#860); va datediff(day, ..., ro.PaidCreatedDate) => NON-SARGABLE. Khac _ByEngineer (#867) dung BuildClause(and, ro.DealerCode, strDealerCodeList, @p, ...) — DANH SACH va THAM SO HOA => HAI ANH EM, HAI KIEU LOC DAI LY: mot cai nhan NHIEU dai ly an toan, mot cai nhan MOT dai ly bang cach nhung chuoi",
                statusLiteralAndJoinWithoutLocation = "and so.Status = chuoi 3 literal (Ser_Inv_StockOut.Finished = 3 co san hang) — lap lai #865. Va inner join Ser_ROPartItems ropa on spp.Roid = ropa.Roid and spp.Partid = ropa.Partid KHONG noi LocationID trong khi cac join lan can deu co => cung phu tung o NHIEU VI TRI co the NO DONG o #tbl_partOut",
                sourceIssueCommentOnStatusSet = "AM TINH: chu thich nghiep vu co that trong nguon — and ro.Status in (FNS, PAID) ---- issue 980 - bao cao ket qua kinh doanh hien thi nhung bao gia Thanh toan xong, da giao xe => tap trang thai GIONG _ByEngineer, KHAC Ser_RO_Sumary_Revenue (#860, chi FNS)",
                twoMachinesVerified868 = "md5 chuan hoa e7b37b93 KHOP may 150",
            });
        }).RequireAuthorization();

        app.MapGet("/api/report/revenue-by-engineer", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, DateTime? fromDatePaid, DateTime? toDatePaid, string? engineerNo) =>
        {
            var eng = (engineerNo ?? "").Trim();
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId)
                .Where(x => fromDate == null || (x.CheckInDate != null && x.CheckInDate >= fromDate))
                .Where(x => toDate == null || (x.CheckInDate != null && x.CheckInDate < toDate!.Value.AddDays(1)))
                // #867-fix: nguon BuildClause CA HAI cua so ro.CheckInDate VA ro.PaidCreatedDate (dong 55787) —
                // ban truoc chi loc CheckInDate, thieu han cua so PaidCreatedDate cua form (dateEdit1/dateEdit2).
                .Where(x => fromDatePaid == null || (x.PaidCreatedDate != null && x.PaidCreatedDate >= fromDatePaid))
                .Where(x => toDatePaid == null || (x.PaidCreatedDate != null && x.PaidCreatedDate < toDatePaid!.Value.AddDays(1)))
                .Where(x => x.Status == "Finished" || x.Status == "Paid")
                .Select(x => new { x.Id, x.RONo, x.LicensePlate, x.CusName, x.CusRequest, x.CheckInDate, x.PaidCreatedDate })
                .ToListAsync();
            var roIds = ros.Select(x => x.Id).ToList();
            var roMap = ros.ToDictionary(x => x.Id, x => x);
            var items = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId))
                .Select(x => new { x.Id, x.RoId, x.SerCode, x.SerName, x.Price, x.Factor, x.Vat }).ToListAsync();
            var itemIds = items.Select(x => x.Id).ToList();
            var links = await db.RoServiceItemEngineers
                .Where(x => x.OrgId == t.OrgId && itemIds.Contains(x.RoServiceItemId))
                .Select(x => new { x.RoServiceItemId, x.EngineerNo }).ToListAsync();
            var byItem = links.GroupBy(x => x.RoServiceItemId).ToDictionary(g => g.Key, g => g.Select(x => x.EngineerNo).ToList());
            var rows = new List<object>();
            var distinctWouldSwallow = 0;
            var seen = new HashSet<string>();
            foreach (var it in items)
            {
                var ro = roMap[it.RoId];
                var f = it.Factor == 0m ? 1m : it.Factor;
                var priceAfterVat = it.Price * f * (1m + it.Vat / 100m);   // decimal, KHONG chia nguyen
                var engs = byItem.TryGetValue(it.Id, out var e) ? e : new List<string>();
                if (engs.Count == 0) engs = new List<string> { "" };       // KHONG cat dong nhu inner join cua nguon
                var share = priceAfterVat / engs.Count;                    // CHIA cho so KTV — nguon KHONG chia
                foreach (var en in engs)
                {
                    if (eng.Length > 0 && en != eng) continue;
                    // Dem xem distinct cua nguon se nuot bao nhieu dong (moi cot giong het nhau).
                    var key = string.Join("|", ro.RONo, ro.LicensePlate, it.SerName, it.Price, priceAfterVat, it.Vat, en);
                    if (!seen.Add(key)) distinctWouldSwallow++;
                    rows.Add(new
                    {
                        roNo = ro.RONo, plateNo = ro.LicensePlate, ro.CusName, ro.CusRequest, ro.CheckInDate, ro.PaidCreatedDate,
                        serCode = it.SerCode, serName = it.SerName,
                        price = it.Price, vat = it.Vat, priceAfterVat,
                        engineerNo = en, engineerCount = engs.Count, revenueShare = share,
                    });
                }
            }
            return Results.Ok(new
            {
                fromDate, toDate, fromDatePaid, toDatePaid, engineerNo = eng.Length > 0 ? eng : null,
                count = rows.Count, rowsSourceDistinctWouldSwallow = distinctWouldSwallow, items = rows,
                sourceDistinctSwallowsRealRows = "#867: select DISTINCT tren bao cao TIEN — mot phieu co HAI hang muc dich vu giong het nhau (cung dich vu, cung gia, cung KTV — chuyen binh thuong khi lam lai) se bi distinct GOP THANH MOT DONG => MAT DOANH THU, im lang. distinct o day ro rang dung de CHUA CHAY viec no dong do chuoi inner join, nhung no chua bang cach XOA CA DONG THAT",
                sourceMultipliesRowsByEngineerWithoutSplitting = "NO DONG THEO SO KTV, VA TIEN KHONG DUOC CHIA: INNER JOIN Ser_ROServiceItemsEngineer srie ON srie.ItemID = sri.ItemID AND srie.SerID = sri.SerID AND srie.ROID = sri.ROID roi INNER JOIN Ser_Engineer se ON se.EngineerID = srie.EngineerID => mot hang muc do N ky thuat vien cung lam ra N DONG, moi dong mang NGUYEN PriceAfterVAT; distinct KHONG cuu duoc vi se.EngineerName khac nhau => ai sum(PriceAfterVAT) se cong GAP N LAN. Mini chia tien theo so KTV (revenueShare)",
                integerDivisionSecondCaseSameFile = "sri.VAT/100 — CHIA NGUYEN, CA THU HAI TRONG CUNG FILE: trong Service.Report.cs nay da co /100 o Ser_RO_Sumary_Revenue (#860) va o day; *0.01 (DUNG) o Ser_RO_Statistic_Part (#861) => HAI SAI, MOT DUNG, CUNG MOT FILE",
                sumCostIsHardcodedZero = "COT CHI PHI LA HANG SO 0: , 0 SumCost — bao cao ten ReportResult (ket qua) co cot SumCost nhung LUON BANG 0 => moi phep lai = doanh thu tru chi phi dua tren cot nay cho ra LAI = DOANH THU. Cot CHUA DUOC CAI DAT nhung van xuat hien trong ket qua nhu the co nghia",
                twoRevenueReportsTwoStatusSets = "HAI BAO CAO DOANH THU, HAI TAP TRANG THAI KHAC NHAU: day dung and ro.Status in (FNS, PAID) con #860 Ser_RO_Sumary_Revenue dung and ro.status = FNS => cung goi la doanh thu nhung TAP PHIEU KHAC NHAU nen hai bao cao KHONG BAO GIO KHOP TONG, va khong gi trong ten hay tham so noi cho nguoi dung biet. Ca hai deu dung LITERAL, khong dung hang",
                positiveDatesAreParameterised = "AM TINH — HAM NAY LAM DUNG viec loc ngay: BuildClause(and, ro.CheckInDate, strDateCheckInConditonList, @p, ref alParamsCoupleSql) va tuong tu cho ro.PaidCreatedDate, ro.DealerCode => KHONG co @FromDate trong nhay, KHONG datediff tren cot => khong injection, khong non-sargable. Khi can mau dung cho viec LOC NGAY thi dung HAM NAY; cho THUE va BIEN SO thi dung #861",
                positivePlateFromCarTable = "AM TINH: bien so lay car.PlateNo tu bang XE, va inner join ser_car o day CO DUNG COT => khong phai join cam nhu #860/#862",
                innerJoinServiceCatalogLosesRows = "INNER JOIN Ser_MST_Service sms — join danh muc => hang muc co SerID da bi xoa khoi danh muc BIEN MAT khoi bao cao (#410), dung nhu #861 voi Ser_Mst_Part",
                twoMachinesVerified867 = "md5 chuan hoa KHOP may 150: _ByEngineer 24422406, _ByRO e7b37b93",
            });
        }).RequireAuthorization();

        app.MapGet("/api/report/ro-part-statistic", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? partCode) =>
        {
            var pc = (partCode ?? "").Trim();
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId)
                .Where(x => fromDate == null || (x.CheckInDate != null && x.CheckInDate >= fromDate))
                .Where(x => toDate == null || (x.CheckInDate != null && x.CheckInDate < toDate!.Value.AddDays(1)))
                .Select(x => new { x.Id, x.RONo, x.CheckInDate, x.LicensePlate, x.CusName })
                .ToListAsync();
            var ids = ros.Select(x => x.Id).ToList();
            var roMap = ros.ToDictionary(x => x.Id, x => x);
            var lines = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && ids.Contains(x.RoId))
                .Where(x => pc.Length == 0 || x.PartCode == pc)
                .Select(x => new { x.RoId, x.PartCode, x.PartName, x.NeedQty, x.UnitPrice, x.Factor, x.Vat })
                .ToListAsync();
            var catalog = (await db.ServiceParts.Where(x => x.OrgId == t.OrgId)
                .Select(x => x.PartCode).ToListAsync()).ToHashSet();
            var items = lines.Select(l =>
            {
                var ro = roMap[l.RoId];
                var f = l.Factor == 0m ? 1m : l.Factor;
                // Giu DUNG cach tinh cua nguon: base + base * VAT * 0.01 (KHONG chia nguyen).
                var base_ = f * l.UnitPrice * l.NeedQty;
                return new
                {
                    roNo = ro.RONo, ro.CheckInDate,
                    plateNo = ro.LicensePlate,      // tu bang XE/phieu, giong nguon (car.PlateNo)
                    ro.CusName,
                    l.PartCode, l.PartName,
                    quantity = l.NeedQty,           // NGUON KHONG TRA VE cot nay
                    factor = f, price = l.UnitPrice, vat = l.Vat,
                    amount = base_ + base_ * l.Vat * 0.01m,
                    inCatalog = catalog.Contains(l.PartCode),
                };
            }).OrderBy(x => x.roNo).ToList();
            return Results.Ok(new
            {
                fromDate, toDate, partCode = pc.Length > 0 ? pc : null,
                count = items.Count, totalAmount = items.Sum(x => x.amount),
                rowsSourceWouldDrop = items.Count(x => !x.inCatalog),
                items,
                thisIsTheCorrectExampleForTwoTraps = "#861 AM TINH — HAM LAM DUNG HAI THU MA #860 LAM SAI, va no NAM CUNG FILE: (1) THUE: ... + (isnull(si.Factor,0)*isnull(si.Price,0)*isnull(si.Quantity,0)*isnull(si.VAT,0)*0.01) — nhan 0.01 (literal thap phan) thay vi VAT/100 => KHONG dinh chia nguyen (#408), trong khi Ser_RO_Sumary_Revenue (#860) cach do `200 dong viet (1+VAT/100); (2) BIEN SO: car.PlateNo lay tu bang XE, dung chiec xe trong phieu, con #860 lay cus.PlateNo tu bang KHACH. Khi can mau dung cho hai bay ay, dung HAM NAY lam moc",
                sourceUsesNolockEverywhere = "with(nolock) o MOI BANG: bay tham chieu bang trong ham deu co, CA FILE co 61 cho => doc ban (dirty read): thong ke co the dem ca dong CHUA COMMIT va bo sot/dem trung dong dang bi page-split. Voi bao cao TIEN thi day la rui ro that. Doi chieu #860 trong CUNG FILE lai dung --//[mylock] => HAI BAO CAO, HAI KY LUAT KHOA DOI LAP (bo sung #850 noi tron nolock va mylock trong CUNG MOT LO LENH)",
                innerJoinCatalogLosesRows = "INNER JOIN Ser_ROPartItems si on tsr.ROID = si.ROID roi INNER JOIN Ser_Mst_Part ss on si.PartID = ss.PartID => dong phu tung co PartID KHONG CON trong danh muc (da xoa — ma Ser_MST_PartGroup_Delete o #839 xoa KHONG kiem rang buoc) se BIEN MAT khoi thong ke. Day la bao cao THONG KE PHU TUNG nen mat dong = SAI TONG, khong chi thieu thong tin. Mini dem rowsSourceWouldDrop thay vi cat dong",
                quantityUsedButNotReturned = "Quantity duoc dung de TINH TIEN nhung KHONG duoc tra ve: danh sach cot co si.PartID, si.Factor, si.Price, si.VAT, ss.PartCode, ss.VieName, Amount — KHONG co si.Quantity du Quantity nam trong cong thuc Amount => nguoi dung thay TIEN ma khong thay SO LUONG nen khong tu kiem duoc. Mini tra them quantity",
                repeatsTwoBugsOf860 = "lap lai hai loi cua #860: (nhay)@FromDate(nhay) va (nhay)@ToDate(nhay) BAKE TRONG NHAY qua StringUtils.Replace (injection) va datediff(day, ..., ro.CheckInDate) dat HAM LEN COT (non-sargable); cung voi tien to cung LS- + ro.RONO AS RONO",
                joinKeywordInconsistent = "AM TINH: JOIN Ser_Car viet thieu chu INNER trong khi cac join khac ghi du — TUONG DUONG ve ngu nghia, chi la khong nhat quan; ghi de khoi ai do tuong la LEFT",
                twoMachinesVerified861 = "md5 chuan hoa KHOP may 150: Ser_RO_Statistic_Part 3a905f13, Ser_RO_Statistic_Service 4adab057; so luong with(nolock) trong file cung la 61",
            });
        }).RequireAuthorization();

        app.MapGet("/api/report/ro-revenue-summary", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode, string? status) =>
        {
            var st = string.IsNullOrWhiteSpace(status) ? "Finished" : status!;
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId)
                .Where(x => fromDate == null || (x.CheckInDate != null && x.CheckInDate >= fromDate))
                .Where(x => toDate == null || (x.CheckInDate != null && x.CheckInDate < toDate!.Value.AddDays(1)))
                .Where(x => x.Status == st)
                .Select(x => new { x.Id, x.RONo, x.LicensePlate, x.CusName, x.CusRequest, x.CheckInDate, x.CreatedAt })
                .ToListAsync();
            var ids = ros.Select(x => x.Id).ToList();
            var partRows = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && ids.Contains(x.RoId))
                .Select(x => new { x.RoId, x.UnitPrice, x.NeedQty, x.Factor, x.Vat }).ToListAsync();
            var serRows = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && ids.Contains(x.RoId))
                .Select(x => new { x.RoId, x.Price, x.Factor, x.Vat }).ToListAsync();
            // decimal: KHONG chia nguyen nhu nguon (VAT/100 trong T-SQL).
            var partSum = partRows.GroupBy(x => x.RoId).ToDictionary(g => g.Key,
                g => g.Sum(x => x.UnitPrice * x.NeedQty * (x.Factor == 0m ? 1m : x.Factor) * (1m + x.Vat / 100m)));
            var serSum = serRows.GroupBy(x => x.RoId).ToDictionary(g => g.Key,
                g => g.Sum(x => x.Price * (x.Factor == 0m ? 1m : x.Factor) * (1m + x.Vat / 100m)));
            var items = ros.Select(r => new
            {
                roNo = r.RONo,
                plateNo = r.LicensePlate,          // tu PHIEU, khong phai tu bang khach hang
                r.CusName, r.CusRequest, r.CheckInDate, createdDate = r.CreatedAt,
                partTotal = partSum.TryGetValue(r.Id, out var pv) ? pv : 0m,
                serviceTotal = serSum.TryGetValue(r.Id, out var sv) ? sv : 0m,
                revenue = (partSum.TryGetValue(r.Id, out var pv2) ? pv2 : 0m) + (serSum.TryGetValue(r.Id, out var sv2) ? sv2 : 0m),
            }).OrderByDescending(x => x.CheckInDate).ToList();
            return Results.Ok(new
            {
                fromDate, toDate, status = st, dealerCode,
                count = items.Count, totalRevenue = items.Sum(x => x.revenue), items,
                sourceIntegerDivisionEatsVat = "#860 (luat #408): nguon tinh sum(Price*Quantity*Factor*(1+VAT/100)) cho phu tung va sum(Price*Factor*(1+VAT/100)) cho dich vu. Neu cot VAT la KIEU NGUYEN (int/tinyint — rat thuong gap vi luu 10 nghia la 10%) thi VAT/100 = 10/100 = 0 trong T-SQL => (1+0) = 1 => DOANH THU BAO CAO KHONG CO THUE, va khong mot canh bao nao. Chi khi VAT la decimal/float thi cong thuc moi dung. Mini tinh bang decimal",
                serviceMissesQuantity = "DICH VU KHONG NHAN SO LUONG, PHU TUNG THI CO: phu tung Price*Quantity*Factor*(1+VAT/100) con dich vu Price*Factor*(1+VAT/100) — THIEU Quantity => mot hang muc dich vu lam NHIEU LAN tren cung phieu chi duoc tinh MOT LAN vao doanh thu. Co the la CO Y (cong tinh theo lan) nhung hai cong thuc nam canh nhau, cung mot khuon, chi khac dung mot thua so => ghi lai de nguoi sau khong sua nham chieu",
                sourceBakesDatesIntoSql = "NGAY NHUNG THANG VAO SQL TRONG DAU NHAY (cung ho #846, bake thuan): and datediff(day, convert(datetime, (nhay)@FromDate(nhay), 20), ro.CheckInDate) >= 0 va tuong tu cho @ToDate; cuoi ham StringUtils.Replace(strSqlGetData, ..., @FromDate, strFromDate, @ToDate, strToDate) => KHONG phai tham so, hai moc ngay do client gui bi Replace vao GIUA CAP NHAY DON => BE MAT SQL INJECTION",
                sourceFilterIsNonSargable = "datediff(day, ..., ro.CheckInDate) dat HAM LEN COT => NON-SARGABLE: SQL Server khong dung duoc index tren CheckInDate, phai quet toan bang Ser_RO. Viet dung la ro.CheckInDate >= @From and ro.CheckInDate < dateadd(day,1,@To) — chinh la cach Mini lam",
                plateNoComesFromCustomerNotCar = "BIEN SO LAY TU BANG KHACH HANG: select ..., cus.PlateNo, cus.CusName ... voi inner join Ser_Customer cus on cus.CusID = ro.CusID, trong khi bang xe CO duoc join (inner join ser_car car on ro.carID = car.CarID and ro.CusID = car.CusID and ro.DealerCode = car.DealerCode) nhung KHONG MOT COT NAO cua car duoc dung. Hai kha nang, ca hai deu dang ghi: (1) Ser_Customer CO cot PlateNo => do la bien CUA KHACH, khong phai bien cua chiec xe trong phieu => khach nhieu xe se ra SAI BIEN; (2) Ser_Customer KHONG co cot ay => cau loi Invalid column name. cus.PlateNo chi xuat hien 2 lan trong ca tang nen khong phai cach viet pho bien. Mini lay tu PHIEU (RepairOrder.LicensePlate)",
                silentInnerJoinOnCar = "inner join ser_car KHONG dung cot nao => JOIN CAM: nguoi doc tuong de lay du lieu, thuc ra chi de LOC — phieu nao khong khop BO BA (CarID, CusID, DealerCode) se BIEN MAT KHOI BAO CAO (luat #410: inner join = mat dong khi DOC). Xe sang ten doi chu la mat doanh thu cua phieu cu",
                hardcodedPrefixOnRoNo = "TIEN TO CUNG GAN VAO MA PHIEU: (nhay)LS-(nhay) + ro.RONo RONo => ma tra ve KHONG KHOP ma trong DB; nguoi dung copy ma tu bao cao di tra cuu se KHONG TIM THAY",
                statusLiteralAndScope = "and ro.status = (nhay)FNS(nhay) — literal thay vi hang (HANG khac GIA TRI); va chi phieu DA KET THUC moi vao bao cao nen doanh thu phieu DANG DO khong duoc the hien o dau ca",
                positiveLeftJoinOnTotals = "AM TINH: hai left join vao bang tam tong tien + IsNull(..., 0) => phieu KHONG CO dong phu tung/dich vu van ra Revenue = 0 thay vi NULL => LAM DUNG, doi lap voi cac inner join o tren",
                positivePortActiveLines = "AM TINH: khoi tinh doanh thu bang TRUY VAN CON nam ngay do nhung DA BI COMMENT; ban ACTIVE dung bang tam #tbl_Ser_ROPartItems_SumTotal / #tbl_Ser_ROServiceItems_SumTotal => port DONG ACTIVE",
                twoMachinesVerified860 = "md5 chuan hoa 41102830 KHOP may 150",
            });
        }).RequireAuthorization();

        app.MapGet("/api/_meta/quote-stockout-branches", () => Results.Ok(new
        {
            paysDebtOf858 = "#859 TRA NO #858: helper ProcessCreateAdditionalStockOutOrderPartQuote KHONG sinh them lenh xuat kho moi lan Update — da doc tron ca nam nhanh",
            typeConstants = new[]
            {
                "NoSOO = 1 — khong co SOO moi",
                "SOONoSO = 2 — co SOO nhung CHUA tao SO cho SOO do",
                "SOOHasSO = 3 — co SOO va co SO cho SOO do",
                "SOIsSO = 4 — co SOO va co SO, SO DA XUAT",
                "SOOHasSORej = 5 — co SOO va co SO, SO HUY hoac bi XOA",
                "SOOHasSOEXC = 5 — co SOO va co SO (o trang thai TIEN HANH) //20121210 - Issue 933",
            },
            branchTable = new[]
            {
                "type 1 (NoSOO) -> if (type == NoSOO) { } — KHOI RONG, khong lam gi",
                "type 2 (SOONoSO) -> vao else: XOA SOO chua co SO tren Main+WH+Dealer, roi KHONG nhanh nao khop => KHONG tao lai gi",
                "type 3 (SOOHasSO) -> vao else: xoa SOO, roi SerStockOutDetailDelete + SerStockOutDetailCreate tu dtTempPart",
                "type 4 (SOIsSO) -> vao else: xoa SOO, roi ProcessCheckUpdateROSO(dbAction, ...)",
                "type 5 (SOOHasSORej / SOOHasSOEXC) -> vao else: XOA SOO, roi KHONG nhanh nao khop => KHONG tao lai gi",
            },
            twoTypesDeleteWithoutRecreate = "#859: type 2 va type 5 roi vao else (XOA SOO chua co SO tren ca ba CSDL) roi KHONG nhanh if (type == ...) nao khop => CHI XOA, KHONG TAO LAI. Dung truong hop SOONoSO — co SOO nhung chua tao SO — tuc phieu xuat vua lap xong ma chua sinh phieu kho, thi bi XOA MAT khi nguoi dung sua bao gia",
            twoConstantsSameValueOppositeMeaning = "HAI HANG TRUNG GIA TRI, KHAC NGHIA (co o CA HAI cay nguon): public const int SOOHasSORej = 5 (SO HUY hoac bi XOA) va public const int SOOHasSOEXC = 5 (SO o trang thai TIEN HANH). HAI TEN, MOT GIA TRI, hai nghia LOAI TRU NHAU => moi if (type == ...) so voi 5 KHONG THE phan biet SO da huy voi SO dang tien hanh => hai tinh huong nghiep vu nguoc nhau bi gop lam mot",
            thirdThingNumberedFive = "cung lop hang ay con co Reject = chuoi 5 (trang thai phieu) — cung so 5, KHAC KIEU, KHAC NGHIA => BA thu khac nhau mang so 5 trong mot lop",
            nameSaysCreateButDefaultBranchIsEmpty = "ten ham noi Create nhung if (type == NoSOO) { } la KHOI RONG — o dung truong hop chua co SOO, truong hop DUY NHAT that su can TAO MOI, ham KHONG LAM GI CA. Day la dang (d) cua #728 xuat hien o NHANH IF chu khong phai o #region",
            dbActionControlsOnlyPartOfIt = "ca thu HAI sau #856: ham nhan TDAL.IEzDAL dbAction; dung dbAction.ExecQuery(...) de DOC danh sach phu tung va ProcessCheckUpdateROSO(dbAction, ...), nhung ProcessTypeAddStockOutOrderPartQuote(_dbDealer, ...) va cau XOA thi hardcode _dbMain / _dbWH / if (!bIsWSMain) _dbDealer => MOT tham so, BA cach xu ly CSDL trong cung mot ham",
            positiveNoDuplicateColumnException = "AM TINH: nhanh SOOHasSO them 4 cot (StockOutOrderID, StockOutOrderNo, PlanLocationID, ActualLocationID) vao dtTempPart TRUOC khi gan trong foreach => thu tu DUNG; va dtTempPart chi co PartID + Quantity nen KHONG dung DuplicateNameException nhu #836",
            twoMachinesVerified859 = "md5 chuan hoa KHOP may 150: helper a84995a3, ban chet xxx 1f9562b6, ProcessTypeAdd... f412bc5a; hai hang trung gia tri cung co tren 150",
        })).RequireAuthorization();

        app.MapPut("/api/partquotes/{no}", async (string no, PartQuoteDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var qn = (no ?? "").Trim();
            var qt = await db.PartQuotes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.QuoteNo == qn);
            if (qt is null)
            {
                return Results.NotFound(new
                {
                    error = "Ser_Inv_Quote_NotFound", quoteNo = qn,
                    sourceWouldCrashHere = "nguon doc Rows[0] NGAY sau GetTableContents nen truong hop nay la IndexOutOfRange tho (nhom 44 site #814)",
                });
            }
            if (qt.Status != "Draft")
            {
                // Guard NGUON KHONG CO: nguon ghi Status vo dieu kien, khong so trang thai cu voi moi.
                return Results.Conflict(new
                {
                    error = "bao gia khong con o trang thai Draft", quoteNo = qn, status = qt.Status,
                    hint = "doi trang thai qua POST /api/partquotes/{no}/{action}",
                    sourceHasNoStatusGuard = true,
                });
            }
            if (dto.CusId != null) qt.CusId = dto.CusId;
            if (dto.CusName != null) qt.CusName = dto.CusName;
            if (dto.Mobile != null) qt.Mobile = dto.Mobile;
            if (dto.ReceiveName != null) qt.ReceiveName = dto.ReceiveName;
            if (dto.PaymentMethod != null) qt.PaymentMethod = dto.PaymentMethod;
            if (dto.CusName != null || dto.Remark != null) qt.Remark = dto.Remark ?? qt.Remark;
            // #1083: Ser_Inv_Quote_Update (:1006) ghi lai DealerCode (active o CA hai ham) + LogLUDateTime/LogLUBy
            // (dong gan CreatedDate o Update bi COMMENT trong nguon => KHONG dong, khac nhanh TAO).
            if (dto.DealerCode != null) qt.DealerCode = dto.DealerCode;
            qt.LogLUDateTime = DateTime.Now; qt.LogLUBy = (partnerUserCode ?? "system").Trim();
            var removed = 0; var added = 0;
            if (dto.Lines != null)
            {
                // Nguon: ProcessDeleteQuotePartItems roi ProcessSaveQuotePartItems — THAY CA LO.
                var old = await db.PartQuoteLines.Where(x => x.OrgId == t.OrgId && x.PartQuoteId == qt.Id).ToListAsync();
                removed = old.Count;
                db.PartQuoteLines.RemoveRange(old);
                foreach (var l in dto.Lines)
                {
                    db.PartQuoteLines.Add(new PartQuoteLine
                    {
                        OrgId = t.OrgId, PartQuoteId = qt.Id, PartCode = l.PartCode ?? "",
                        PartName = l.PartName, Quantity = l.Quantity, UnitPrice = l.UnitPrice,
                    });
                    added++;
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                qt.QuoteNo, qt.CusId, qt.CusName, qt.ReceiveName, qt.PaymentMethod, qt.Remark, qt.Status,
                linesRemoved = removed, linesAdded = added,
                sourceWritesStatusUnconditionally = "#858: dt_Ser_Inv_Quote.Rows[0][Status] = strStatus; alEffectiveColumn.Add(Status); va TOAN HAM Raise=0, this.Check*=0 => KHONG so trang thai cu voi trang thai moi. Mot bao gia DA DUYET (hoac da sinh lenh xuat kho) co the bi day NGUOC ve nhap bang mot loi goi Update; va nguoc lai, nhay thang tu nhap sang duyet KHONG qua buoc nao. Mini chan: PUT nay khong cho doi Status, phai di qua POST /api/partquotes/{no}/{action}",
                sourceReplacesAllDetailLines = "ProcessDeleteQuotePartItems roi ProcessSaveQuotePartItems => goi gui len thieu mot dong thi dong do BIEN MAT (khuon #843 Mst_Param_Save). Khac #843 o cho: sua bao gia VON LA thao tac thay-ca-lo nen ngu nghia chap nhan duoc — nhung nguon khong he bao DA XOA BAO NHIEU DONG; Mini tra linesRemoved/linesAdded",
                suspiciousOrderOfOperations = "THU TU DANG NGO: lenh xuat kho bo sung duoc tao TRUOC khi chi tiet cu bi xoa — ProcessCreateAdditionalStockOutOrderPartQuote(_dbDealer, strQuoteID, ..., dt_Input, ...) chay o region Create Additional StockOut Order, ROI MOI toi region Ser_Inv_QuotePartItems (xoa + luu). Helper ay lai SELECT ... FROM Ser_Inv_QuotePartItems WHERE QuoteID = ... tuc DOC DU LIEU CU trong khi tham so dtPartItem la du lieu MOI => hai nguon so lieu trong mot lan goi",
                twoDatabasesForTwoJobs = "ban ghi bao gia doc tu _dbMain (GetTableContents(_dbMain, Ser_Inv_Quote, ...)) nhung lenh xuat kho bo sung chay tren _dbDealer, con SaveData thi ca ba",
                createdDateCommentedOutIsCorrect = "AM TINH: //dt_Ser_Inv_Quote.Rows[0][CreatedDate] = Convert.ToDateTime(strCreatedDate)...; bi COMMENT => port dong ACTIVE: ham nay KHONG de ngay tao. Doi chieu #607/#612 (SerCustomerGroupUpdate) noi CreatedDate/CreatedBy BI GHI DE bang thoi diem SUA => tang co CA HAI hanh vi, va cho dung la cho nguoi ta da CHU DONG comment di",
                doNotConcludeAboutStockOutCount = "KHONG KET LUAN VOI: helper ProcessCreateAdditionalStockOutOrderPartQuote (Inventory.StockOut.cs:11876) re nhanh theo hang TConst.Ser_Inv_StockOut.{NoSOO, SOOHasSO, SOIsSO} va co if (dtTempPart.Rows.Count > 0). Chua doc het ba nhanh nen KHONG khang dinh moi lan Update lai sinh them mot lenh xuat kho. DAU MOI CAN DOC RIENG. Guard o day NAM TRONG HELPER => dung ho #328: phep dem Raise trong than ham khong thay no",
                secondXxxCloneForReadDbOnly = "cap xxx: ...PartQuotexxx (:11742, doc _dbMain) la ban CHET; ban song ...PartQuote (:11876) nhan TDAL.IEzDAL dbAction => LAN THU HAI gap khuon clone mot ban xxx CHI de tham so hoa CSDL DOC (lan dau: Ser_CustomerCareStatusUpdatexxx o #856). HAI ca — chua du ba de goi la khuon cua tang",
                twoMachinesVerified858 = "md5 chuan hoa 9bb3b107 KHOP may 150",
            });
        }).RequireAuthorization();

        app.MapGet("/api/partquotes/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartQuotes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.QuoteNo == no);
            if (h is null) return Results.NotFound(new { no });
            // ===== 🔴 #313 TIỀN DÒNG BÁO GIÁ: nguồn TÍNH LÚC ĐỌC, không lưu =====
            // 🆕 Tìm ra nhờ sweep `_audit/sweep_stored_vs_derived.js` (sinh từ sự cố #312) rồi **kiểm tay**:
            //   `Amount`/`AmountBeforeVAT` chỉ xuất hiện làm alias trong `Inventory.Quote.cs:2070-2071` và
            //   **không có chỗ nào GHI** (đã grep `Rows[0][…]` / `strFN` / `alColumnEffective` — rỗng).
            // Công thức nguồn (Issue 813 — hệ số nhân vào CẢ phần gốc LẪN phần thuế):
            //   `Amount          = Qty*Price*Factor + Qty*Price*0.01*VAT*Factor`
            //   `AmountBeforeVAT = Qty*Price*Factor`
            // ⚠️ MiniHTC tính lúc GHI rồi lưu. **Không** phải lỗ hổng như #312 (DTO không nhận hai cột này),
            //   nhưng vẫn LỆCH PHA được nếu về sau có đường sửa Qty/Price/Factor/Vat mà quên tính lại.
            //   ⇒ Đọc thì TÍNH LẠI như nguồn; trả kèm giá trị LƯU + cờ `amountStale` để phát hiện lệch.
            var rows = await db.PartQuoteLines.Where(l => l.OrgId == t.OrgId && l.PartQuoteId == h.Id).AsNoTracking().ToListAsync();
            var lines = rows.Select(l =>
            {
                var beforeVat = l.Quantity * l.UnitPrice * l.Factor;
                var amount = beforeVat + l.Quantity * l.UnitPrice * 0.01m * l.Vat * l.Factor;
                return new
                {
                    l.PartCode, l.PartName, l.Unit, l.Quantity, l.UnitPrice, l.Vat, l.Factor, l.PartPriceId, l.Note,
                    amountBeforeVat = beforeVat, amount,
                    // giá trị đang LƯU — để đối chiếu, không dùng để hiển thị
                    amountBeforeVatStored = l.AmountBeforeVat, amountStored = l.Amount,
                    amountStale = l.Amount != amount || l.AmountBeforeVat != beforeVat,
                };
            }).ToList();
            return Results.Ok(new { h.QuoteNo, h.CusId, h.CusName, h.Mobile, h.ReceiveName, h.PaymentMethod, h.Status, h.TotalAmount, h.SumAmountNoFactor, h.CreatedAt,   // #1388 §12
                h.DealerCode, h.Remark, h.CreatedDate, h.CreatedBy, h.LogLUDateTime, h.LogLUBy,   // #1464 §12: cung gap #1463
                count = lines.Count,
                // Tổng TÍNH LẠI từ dòng — nếu khác `TotalAmount` đang lưu thì dữ liệu đã lệch pha.
                totalAmountRecomputed = lines.Sum(x => x.amount),
                anyStale = lines.Any(x => x.amountStale),
                note = "Tiền dòng TÍNH LẠI theo nguồn (Issue 813: hệ số nhân cả phần gốc lẫn phần thuế). "
                     + "amountStale = true nghĩa là giá trị đang lưu đã lệch so với Qty/Price/Factor/Vat hiện tại.",
                lines });
        }).RequireAuthorization();
    }
}

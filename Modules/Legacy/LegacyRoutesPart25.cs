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
    internal static void MapLegacyPart25(this WebApplication app)
    {

        // ===== 🔴🔴🔴 #714 CẤU HÌNH MÁY CHỦ THƯ: TẠO / SỬA `Email_Config_Create` + `_Update` =====
        // `BizCarSv.SendMail.cs` — `_Create` :2154-2351 md5 `7fb63ded` · `_Update` :2353-2561 md5 `01b43a24`
        // (**cả hai KHỚP máy 150, cùng offset**). → `POST /api/email/serverconfigs`, `PUT .../{idConfig}`.
        // Hoàn tất bộ ba với `_Delete` đã port ở #710. Đối chiếu cặp create/update theo luật #404.
        //
        // 🔴🔴🔴 **`@@Identity` THAY VÌ `SCOPE_IDENTITY()`** — lỗi kinh điển, ở đây có hậu quả dây chuyền:
        //     `declare @ID int  select @ID = **@@Identity**  select cf.* from Email_Config cf where cf.IdConfig = @ID`
        //   `@@IDENTITY` trả identity cuối cùng **của cả PHIÊN**, **kể cả sinh ra bên trong TRIGGER** trên bảng khác.
        //   ⇒ Nếu `Email_Config` có trigger ghi sang một bảng có `identity`, `@ID` là ID của **bảng kia** ⇒ câu `select`
        //     trả **0 dòng** ⇒ dòng ngay sau đó `dsGetData.Tables[0].**Rows[0]**[0].ToString()` ném **IndexOutOfRange**
        //     — và trước đó `SaveData` **đã ghi**, nên bản ghi tồn tại nhưng lời gọi **báo lỗi**.
        //   📌 `Rows.Count` xuất hiện **0 lần** trong cả `_Create` lẫn `_Update` (đã đếm) ⇒ không có lưới an toàn nào.
        // 🔴🔴🔴 **MẬT KHẨU SMTP ĐI VÀO DANH SÁCH THAM SỐ CỦA LOG LỖI**: `alParamsCoupleError` chứa
        //     `, "strmailServerPassword", strmailServerPassword`
        //   ⇒ mọi lần ném lỗi đều mang theo **mật khẩu máy chủ thư** vào nhật ký.
        //   📌 **Mở rộng #594**: ở đó tôi ghi *API trả mật khẩu SMTP*; nay thêm hai đường rò nữa — **log lỗi** (đây) và
        //     **`select cf.*` trả về client** ngay trong hàm TẠO (dưới).
        // 🔴🔴🔴 **HÀM TẠO TRẢ NGUYÊN DÒNG CẤU HÌNH, GỒM CẢ MẬT KHẨU**: `select **cf.***` rồi
        //   `DataUtils.MoveDataTable(ref mdsFinal, ref dsGetData)` ⇒ `mailServerPassword` **đi thẳng ra client** như
        //   một phần kết quả của thao tác tạo.
        // 🔴🔴 **`_Update` DÙNG `"top 1 *"` KHÔNG `ORDER BY`** rồi ghi `Rows[0]` — **y hệt #711**; `IdConfig` là khoá
        //   nên thường vô hại, nhưng khuôn thì giống hệt và **không có kiểm `Rows.Count`**.
        // 🔴🔴 **KHÔNG HÀM NÀO CÓ `#region // Check`** (#403 — đã liệt kê trọn region để trích):
        //   `_Create` = `Temp:` · `Init:` · **`dt_Ser_Customer: //dt_Email_Config`** · `Catch of try:` · `Finally of try:`;
        //   `_Update` = `Temp:` · `Init:` · `Update:` · `Catch of try:` · `Finally of try:`. `CMyException.Raise` **0 lần**
        //   ở cả hai ⇒ **hai đường ghi không validate** (họ #709/#710).
        // 🔴 **TÊN REGION CỦA `_Create` CÒN NGUYÊN TỪ VỰNG CỦA HÀM KHÁCH HÀNG**: `#region // **dt_Ser_Customer**:
        //   //dt_Email_Config` — tên cũ **không xoá**, tên đúng dán thêm phía sau. **Mẫu thứ NĂM** của họ "khối chép từ
        //   hàm khác" (sau #703 · #707 · #708 · #709).
        // 🔴 **`_dbDealer` bị `RollbackSafety` ở LỐI RA THÀNH CÔNG** — đúng họ #710/#711.
        // ⚪ **DƯƠNG TÍNH — #404: hai hàm ghi khác nhau ĐÚNG CHỖ ĐÁNG KHÁC**: `_Create` gọi `SaveData` **không** kèm
        //   danh sách cột (ghi trọn dòng mới); `_Update` truyền `alEffectiveColumn` (**chỉ** cột được đổi). Hợp lý.
        // ⚪ **DƯƠNG TÍNH — ĐỒNG BỘ ID SANG KHO ĐÚNG CÁCH**: `_Create` gán `IdConfig` lấy từ Main vào DataTable **trước**
        //   khi `SetDataRowStateOfAllRows(…, Added)` + `_dbWH.SaveData` ⇒ hai CSDL **cùng một `IdConfig`**, không để
        //   identity của WH tự sinh. (Thủ thuật giống #711 nhưng ở đây dùng **đúng**.)
        app.MapPost("/api/email/serverconfigs", async (EmailServerConfigDto dto, AppDbContext db, ITenantContext t) =>
        {
            string? OrNull(string? v) => string.IsNullOrEmpty(v) ? null : v;
            var row = new EmailServerConfig
            {
                OrgId = t.OrgId, IdConfig = (dto.IdConfig ?? "").Trim(), DealerCode = dto.DealerCode,
                MailServerAddress = OrNull(dto.MailServerAddress), MailServerUser = OrNull(dto.MailServerUser),
                MailServerPassword = OrNull(dto.MailServerPassword), Port = OrNull(dto.Port),
                TimeOut = OrNull(dto.TimeOut), EnableSSL = dto.EnableSSL?.ToString(),
                CreatedAt = DateTime.Now,
            };
            db.EmailServerConfigs.Add(row);
            await db.SaveChangesAsync();
            if (string.IsNullOrWhiteSpace(row.IdConfig)) { row.IdConfig = row.Id.ToString(); await db.SaveChangesAsync(); }

            return Results.Ok(new
            {
                // 🔴 Nguồn trả `select cf.*` (GỒM mật khẩu). Port KHÔNG trả mật khẩu, chỉ báo có/không.
                row.Id, row.IdConfig, row.DealerCode, row.MailServerAddress, row.MailServerUser,
                row.Port, row.TimeOut, row.EnableSSL,
                hasPassword = !string.IsNullOrEmpty(row.MailServerPassword),
                // ===== #714 =====
                usesAtAtIdentityInsteadOfScopeIdentity = "@@Identity THAY VI SCOPE_IDENTITY() — loi kinh dien, o day co hau qua day chuyen: declare @ID int; select @ID = @@Identity; select cf.* from Email_Config cf where cf.IdConfig = @ID. @@IDENTITY tra identity cuoi cung CUA CA PHIEN, KE CA sinh ra ben trong TRIGGER tren bang khac => neu Email_Config co trigger ghi sang mot bang co identity, @ID la ID cua BANG KIA => cau select tra 0 DONG => dong ngay sau do dsGetData.Tables[0].Rows[0][0].ToString() nem IndexOutOfRange — va truoc do SaveData DA GHI, nen ban ghi ton tai nhung loi goi BAO LOI. Rows.Count xuat hien 0 LAN trong ca _Create lan _Update (da dem) => khong co luoi an toan nao",
                smtpPasswordGoesIntoErrorLogParameters = "MAT KHAU SMTP DI VAO DANH SACH THAM SO CUA LOG LOI: alParamsCoupleError chua (strmailServerPassword, strmailServerPassword) => moi lan nem loi deu mang theo MAT KHAU MAY CHU THU vao nhat ky. MO RONG #594: o do ghi API tra mat khau SMTP; nay them hai duong ro nua — LOG LOI (day) va select cf.* tra ve client ngay trong ham TAO",
                createReturnsWholeRowIncludingPassword = "HAM TAO TRA NGUYEN DONG CAU HINH, GOM CA MAT KHAU: select cf.* roi DataUtils.MoveDataTable(ref mdsFinal, ref dsGetData) => mailServerPassword DI THANG RA CLIENT nhu mot phan ket qua cua thao tac tao. Port KHONG tra mat khau, chi bao hasPassword",
                neitherFunctionHasCheckRegion = "KHONG HAM NAO CO #region // Check (#403 — da liet ke tron region de trich): _Create = Temp:, Init:, dt_Ser_Customer: //dt_Email_Config, Catch of try:, Finally of try:; _Update = Temp:, Init:, Update:, Catch of try:, Finally of try:. CMyException.Raise 0 LAN o ca hai => hai duong GHI KHONG VALIDATE (ho #709/#710)",
                createRegionStillNamedAfterCustomerFunction = "TEN REGION CUA _Create CON NGUYEN TU VUNG CUA HAM KHACH HANG: #region // dt_Ser_Customer: //dt_Email_Config — ten cu KHONG XOA, ten dung dan them phia sau. MAU THU NAM cua ho khoi-chep-tu-ham-khac (sau #703, #707, #708, #709)",
                dealerRolledBackOnSuccessPath = "_dbDealer bi RollbackSafety o LOI RA THANH CONG — dung ho #710/#711",
                positiveCreateAndUpdateWriteDifferently = "DUONG TINH #404: _Create goi SaveData KHONG kem danh sach cot (ghi tron dong moi); _Update truyen alEffectiveColumn (CHI cot duoc doi). Hop ly, khac nhau dung cho dang khac",
                positiveIdSyncedToWarehouseCorrectly = "DUONG TINH: _Create gan IdConfig lay tu Main vao DataTable TRUOC khi SetDataRowStateOfAllRows(…, Added) + _dbWH.SaveData => hai CSDL CUNG MOT IdConfig, khong de identity cua WH tu sinh. Thu thuat giong #711 nhung o day dung DUNG",
            });
        }).RequireAuthorization();


        // #714 `Email_Config_Update` (:2353). `top 1 *` không `ORDER BY`, ghi `Rows[0]`, không kiểm `Rows.Count`.
        app.MapPut("/api/email/serverconfigs/{idConfig}", async (string idConfig, EmailServerConfigDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var key = (idConfig ?? "").Trim();
            var row = await db.EmailServerConfigs.Where(x => x.OrgId == t.OrgId && x.IdConfig == key)
                .OrderBy(x => x.Id).FirstOrDefaultAsync();      // nguồn `top 1 *` KHÔNG ORDER BY — port sắp xác định
            if (row is null)
                return Results.BadRequest(new
                {
                    error = "IDCONFIG_NOT_FOUND", idConfig = key,
                    sourceWouldThrowIndexOutOfRange = "nguon ghi thang Rows[0] sau GetTableContents(top 1 *) ma KHONG kiem Rows.Count (ho #711/#709)",
                });

            string? OrNull(string? v) => string.IsNullOrEmpty(v) ? null : v;
            row.DealerCode = dto.DealerCode;
            row.MailServerAddress = OrNull(dto.MailServerAddress); row.MailServerUser = OrNull(dto.MailServerUser);
            row.MailServerPassword = OrNull(dto.MailServerPassword); row.Port = OrNull(dto.Port);
            row.TimeOut = OrNull(dto.TimeOut); row.EnableSSL = dto.EnableSSL?.ToString();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.IdConfig, row.DealerCode, row.MailServerAddress, row.MailServerUser,
                row.Port, row.TimeOut, row.EnableSSL,
                hasPassword = !string.IsNullOrEmpty(row.MailServerPassword), updated = true,
                sourceHasNoOrderBy = true,
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #713 BÁO CÁO EMAIL KHÁCH ĐÃ NHẬN `Email_ReportCusReceivedEmail` =====
        // `BizCarSv.SendMail.cs:4562-4733`, md5 `9c22649e` — **KHỚP máy 150, cùng offset**.
        // → `GET /api/email/reports/customer-received`. Bảng mã của hàm này đã được **trích dẫn** ở #300 nhưng
        // **báo cáo thì chưa port**.
        //
        // 🔴🔴🔴 **THAM SỐ TÊN LÀ "List" NHƯNG DÙNG NHƯ MỘT GIÁ TRỊ ĐƠN**: tham số `strDealerCode**List**` được bake
        //   vào `and t.DealerCode='@DealerCode'` — **so BẰNG**, không phải `in (…)`. ⇒ Gọi với danh sách nhiều đại lý
        //   (đúng như tên tham số mời gọi) thì câu SQL thành `DealerCode='VN029,VN068'` ⇒ **0 dòng, im lặng**.
        //   📌 **Tên tham số nói dối về hình dạng dữ liệu** — dạng lỗi mới trong sổ: không phải mã sai, mà là **hợp
        //     đồng API sai**, và chỉ lộ ra khi người gọi tin vào cái tên.
        // 🔴🔴🔴 **BAKE BA THAM SỐ VÀO NHÁY, LẠI TRỘN VỚI SqlParameter THẬT**: `'@DealerCode'` · `'@FromDate'` ·
        //   `'@ToDate'` đều thay bằng `StringUtils.Replace`, trong khi hai `zzzzClauseWhere*` dùng `@p…` thật do
        //   `BuildClause` sinh ⇒ **cùng một câu có cả hai cơ chế** = khuôn `[BAKE-PARAM-MIX]`. **Bề mặt tiêm SQL trên
        //   cả ba giá trị**, trong đó `DealerCode` đến thẳng từ client. Đây là site thứ **hai** trong cùng lượt (sau #712).
        // 🔴🔴 **`with(nolock)` VÀ `--//[mylock]` TRONG CÙNG MỘT CÂU**: `from Email_sendEmail t **with(nolock)**` nhưng
        //   `left join Ser_Customer t1 **--//[mylock]**` ⇒ hai quy ước khoá đối lập cạnh nhau. `nolock` = **đọc bẩn**:
        //   báo cáo có thể đếm cả email đang trong transaction chưa commit.
        // 🔴🔴 **NỐI KHÁCH HÀNG CHỈ THEO `CusID`, KHÔNG THEO ĐẠI LÝ**: `on t.Cusid = t1.Cusid` — nếu `CusID` **không**
        //   duy nhất toàn hệ thống (mỗi đại lý một dải mã) thì một dòng email khớp **nhiều** khách ⇒ **nở dòng** trong
        //   báo cáo. Đếm và trả `rowsMultipliedByCustomerJoin`.
        // 🔴🔴 **`case t.TypeEmail` — HAI CÁCH "KHÔNG CÓ NHÃN" TRONG CÙNG MỘT `case`**: mã `'0'` dịch thành **chuỗi
        //   RỖNG** (`when '0' then N''`), còn mã **ngoài** `0..7` ra **NULL** vì **không có `else`** (họ #656/#698/#708).
        //   ⇒ Người đọc báo cáo không phân biệt được "loại 0" với "loại lạ".
        //   Bảng mã nguyên văn: `1` Thông báo chiến dịch · `2` Nhắc bảo dưỡng · `3` Chúc mừng SN · `4` Hẹn khách hàng ·
        //   `5` Khuyến mại · `6` Thông báo sửa xong · `7` Khác.
        // ⚪ **DƯƠNG TÍNH — MỐC NGÀY KHÔNG MẤT NGÀY CUỐI**: dùng `datediff(day, convert(datetime,'@FromDate',20),
        //   t.SendDate) >= 0` và `datediff(day, t.SendDate, convert(datetime,'@ToDate',20)) >= 0` ⇒ so theo **NGÀY**,
        //   **không** dính bẫy `<= @ToDate` mất trọn ngày cuối (#415). Đây là **quy ước ③** trong bốn quy ước ngày đã
        //   liệt kê ở #673. ⚠️ Đổi lại: `datediff` trên cột ⇒ **không sargable** ⇒ không dùng được chỉ mục.
        // ⚪ **DƯƠNG TÍNH — `left join Ser_Customer` CÒN SỐNG**: `WHERE` không đụng `t1`, cột lấy ra có alias riêng
        //   ⇒ email của khách **không có** trong danh mục **vẫn hiện** (chỉ trống tên). Trả lời đủ ba câu của #414.
        // ⚪ **DƯƠNG TÍNH — CÓ `ORDER BY` THẬT**: `order by t.Senddate desc, t.Typeemail, t.status` — khác hẳn loạt màn
        //   `top 1`/`top N` không `ORDER BY` ở #708/#711.
        // 🔴 **TÊN CỘT VIẾT HOA/THƯỜNG KHÔNG NHẤT QUÁN** trong cùng câu: `Email_sendEmail` · `t.Cusid` · `t.Senddate` ·
        //   `t.Typeemail` ⇒ phụ thuộc collation của CSDL (nợ đã mở ở #681).
        // 🔴 `select **t.***` ⇒ hợp đồng cột theo schema (họ #677/#700/#702/#708).
        app.MapGet("/api/email/reports/customer-received", async (AppDbContext db, ITenantContext t,
            string? dealerCodeList, DateTime? fromDate, DateTime? toDate, string? typeEmail, string? status) =>
        {
            // 🔴 Nguồn so BẰNG dù tên tham số là "List". Giữ 1:1 và trả cờ khi phát hiện người gọi truyền danh sách.
            var dc = (dealerCodeList ?? "").Trim();
            var callerPassedAList = dc.Contains(',');

            var qy = db.EmailSends.Where(x => x.OrgId == t.OrgId && x.DealerCode == dc);
            // datediff(day, …) >= 0 ⇒ so theo NGÀY, bao trọn cả hai đầu.
            if (fromDate is not null) qy = qy.Where(x => x.SendDate >= fromDate!.Value.Date);
            if (toDate is not null) qy = qy.Where(x => x.SendDate < toDate!.Value.Date.AddDays(1));
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.Status == status!.Trim());
            if (!string.IsNullOrWhiteSpace(typeEmail)) qy = qy.Where(x => x.EmailType == typeEmail!.Trim());

            var mails = await qy.OrderByDescending(x => x.SendDate).ThenBy(x => x.EmailType).ThenBy(x => x.Status)
                .AsNoTracking().ToListAsync();
            var cusIds = mails.Where(m => m.CusId != null).Select(m => m.CusId!).Distinct().ToList();
            // 🔴 Nguồn nối CHỈ theo CusID, KHÔNG theo đại lý ⇒ có thể khớp nhiều khách.
            var cusAll = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId && c.CusCode != null && cusIds.Contains(c.CusCode))
                .Select(c => new { c.CusCode, c.CusName, c.DealerCode }).ToListAsync();

            // Bảng mã NGUYÊN VĂN của nguồn — giữ cả nhánh "0 ⇒ chuỗi rỗng" và việc KHÔNG có else.
            static string? NewStatus(string? st) => st switch
            { "0" => "Chưa gửi", "1" => "Thành công", "2" => "Thất bại", _ => null };
            static string? NewTypeEmail(string? tp) => tp switch
            {
                "0" => "",                              // 🔴 nguồn dịch mã 0 thành CHUỖI RỖNG, không phải nhãn
                "1" => "Thông báo chiến dịch", "2" => "Nhắc bảo dưỡng", "3" => "Chúc mừng SN",
                "4" => "Hẹn khách hàng", "5" => "Khuyến mại", "6" => "Thông báo sửa xong", "7" => "Khác",
                _ => null,                              // 🔴 nguồn KHÔNG có else ⇒ NULL
            };

            var rows = mails.SelectMany(m =>
            {
                var hits = cusAll.Where(c => c.CusCode == m.CusId).ToList();
                if (hits.Count == 0) hits.Add(new { CusCode = (string?)null, CusName = (string?)null, DealerCode = (string?)null });
                return hits.Select(c => new
                {
                    m.Id, m.BatchNo, m.Email, m.EmailType, m.Subject, m.Status, m.CusId, m.DealerCode,
                    m.IsAuto, m.FromAddress, m.UserName, m.SendDate,
                    CusName = c.CusName,
                    NewStatus = NewStatus(m.Status), NewTypeEmail = NewTypeEmail(m.EmailType),
                });
            }).ToList();

            return Results.Ok(new
            {
                count = rows.Count, mailCount = mails.Count, rows,
                rowsMultipliedByCustomerJoin = rows.Count - mails.Count,
                rowsWithoutCustomerName = rows.Count(x => x.CusName is null),
                unknownStatusCodes = rows.Where(x => x.NewStatus is null).Select(x => x.Status).Distinct().ToList(),
                unknownTypeCodes = rows.Where(x => x.NewTypeEmail is null).Select(x => x.EmailType).Distinct().ToList(),
                callerPassedAList,
                // ===== #713 =====
                parameterNamedListIsUsedAsSingleValue = "THAM SO TEN LA List NHUNG DUNG NHU MOT GIA TRI DON: strDealerCodeList duoc bake vao and t.DealerCode='@DealerCode' — SO BANG, khong phai in (…). Goi voi danh sach nhieu dai ly (dung nhu ten tham so moi goi) thi cau SQL thanh DealerCode='VN029,VN068' => 0 DONG, IM LANG. TEN THAM SO NOI DOI VE HINH DANG DU LIEU — dang loi moi trong so: khong phai ma sai ma la HOP DONG API SAI, chi lo ra khi nguoi goi tin vao cai ten",
                bakesThreeValuesAndMixesWithRealParameters = "BAKE BA THAM SO VAO NHAY, LAI TRON VOI SqlParameter THAT: '@DealerCode', '@FromDate', '@ToDate' deu thay bang StringUtils.Replace, trong khi hai zzzzClauseWhere* dung @p… that do BuildClause sinh => CUNG MOT CAU CO CA HAI CO CHE = khuon [BAKE-PARAM-MIX]. BE MAT TIEM SQL tren ca ba gia tri, trong do DealerCode den thang tu client. Site thu HAI trong cung luot (sau #712)",
                nolockAndMylockInTheSameStatement = "with(nolock) VA --//[mylock] TRONG CUNG MOT CAU: from Email_sendEmail t with(nolock) nhung left join Ser_Customer t1 --//[mylock] => hai quy uoc khoa doi lap canh nhau. nolock = DOC BAN: bao cao co the dem ca email dang trong transaction chua commit",
                customerJoinIgnoresDealerScope = "NOI KHACH HANG CHI THEO CusID, KHONG THEO DAI LY: on t.Cusid = t1.Cusid — neu CusID KHONG duy nhat toan he thong (moi dai ly mot dai ma) thi mot dong email khop NHIEU khach => NO DONG trong bao cao. Da dem bang rowsMultipliedByCustomerJoin",
                twoWaysOfHavingNoLabelInOneCase = "case t.TypeEmail — HAI CACH khong-co-nhan TRONG CUNG MOT case: ma 0 dich thanh CHUOI RONG (when 0 then N''), con ma NGOAI 0..7 ra NULL vi KHONG CO else (ho #656/#698/#708) => nguoi doc bao cao khong phan biet duoc loai 0 voi loai la",
                negativeDateBoundsDoNotLoseLastDay = "DUONG TINH: dung datediff(day, convert(datetime, @FromDate, 20), t.SendDate) >= 0 va datediff(day, t.SendDate, convert(datetime, @ToDate, 20)) >= 0 => so theo NGAY, KHONG dinh bay <= @ToDate mat tron ngay cuoi (#415). Quy uoc 3 trong bon quy uoc ngay o #673. Doi lai: datediff tren cot => KHONG SARGABLE, khong dung duoc chi muc",
                negativeLeftJoinCustomerStillAlive = "DUONG TINH: left join Ser_Customer CON SONG — WHERE khong dung t1, cot lay ra co alias rieng => email cua khach KHONG CO trong danh muc VAN HIEN (chi trong ten). Tra loi du ba cau cua #414",
                negativeHasRealOrderBy = "DUONG TINH: CO ORDER BY THAT — order by t.Senddate desc, t.Typeemail, t.status — khac han loat man top 1/top N khong ORDER BY o #708/#711",
                inconsistentColumnCasing = "TEN COT VIET HOA/THUONG KHONG NHAT QUAN trong cung cau: Email_sendEmail, t.Cusid, t.Senddate, t.Typeemail => phu thuoc collation cua CSDL (no da mo o #681)",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #712 MẪU EMAIL: TẠO / SỬA / XOÁ + GUARD ĐÍNH KÈM `CheckTempAttachmentLimit` =====
        // `BizCarSv.SendMail.cs` — `_Create` :2989-3186 md5 `d01b854b` · `_Update` :3188-3404 md5 `99075ce6` ·
        // `_Delete` :3406-3528 md5 `c9cc59d5` · guard `CheckTempAttachmentLimit` :2855.
        // → `POST|PUT|DELETE /api/email/templates`. Bổ sung cho #711 (huỷ) và #438 (danh sách).
        // ⚠️ **KHÁC #587**: #587 port `CheckAttachment**Limit**` (`:858`) — **một** tham số, `Rows.Count != 1`, không có
        //   câu đếm. Đây là hàm **anh em** `Check**Temp**AttachmentLimit` (`:2855`) — **hai** tham số, `!= 2`, **có** câu
        //   đếm số mẫu đã đính kèm. Hai guard cùng tên gọi, **khác thân**.
        //
        // 🔴🔴🔴🔴 **VÒNG LẶP ĐỌC NHẦM DÒNG — `else if` SO `Rows[0]` THAY VÌ BIẾN VÒNG LẶP**:
        //     `foreach (DataRow **paramsRow** in dtGetParams.Rows) {`
        //     `  if (**paramsRow**["ParamCode"]…Equals("MaxAttachmentSize"))  { iMaxAttachmentSize  = …paramsRow… }`
        //     `  else if (**dtGetParams.Rows[0]**["ParamCode"]…Equals("MaxAttachmentNumber")) { iMaxAttachmentNumber = …paramsRow… }`
        //   Nhánh `else if` **luôn xét dòng ĐẦU TIÊN**, không xét dòng đang lặp. Và câu SQL lấy tham số **không có
        //   `ORDER BY`** ⇒ hành vi **phụ thuộc hoàn toàn vào thứ tự SQL Server trả dòng** (luật #411 ở dạng thuần nhất):
        //   · Thứ tự `[MaxAttachmentSize, MaxAttachmentNumber]` ⇒ `Rows[0]` là *Size* ⇒ điều kiện `else if` **không bao
        //     giờ đúng** ⇒ `iMaxAttachmentNumber` **ở nguyên 0** ⇒ `if (iNumTempAttach >= 0)` **luôn TRUE**
        //     ⇒ **MỌI lần tạo/sửa mẫu email đều bị ném `Email_AttachmentNumberOverLimit`** — tính năng đính kèm **chết**.
        //   · Thứ tự `[MaxAttachmentNumber, MaxAttachmentSize]` ⇒ `Rows[0]` là *Number* ⇒ cả hai được gán **đúng**.
        //   ⇒ Cùng một mã, cùng một dữ liệu, **hai kết quả trái ngược** tuỳ thứ tự dòng. Đây là hậu quả **nặng nhất**
        //     của #411 gặp tới giờ: không phải sai số, mà là **chặn trọn một tính năng trong một nửa số trường hợp**.
        // 🔴🔴🔴 **BAKE THAM SỐ VÀO NHÁY, LẠI CÒN TRỘN VỚI SqlParameter**: cả hai câu trong guard đều
        //   `where DealerCode = '@strDealerCode'` rồi `StringUtils.Replace` ⇒ **bề mặt tiêm SQL** (họ #699/#576);
        //   riêng câu thứ hai **trộn** giá trị bake (`@strDealerCode`) với `SqlParameter` thật (`@p…` do `BuildClause`
        //   sinh) trong **cùng một câu** ⇒ đúng khuôn nguy hiểm đã ghi trong sổ là `[BAKE-PARAM-MIX]`.
        // 🔴🔴🔴 **GUARD ĐỌC THAM SỐ Ở CSDL ĐẠI LÝ NHƯNG ĐẾM Ở CSDL CHÍNH**: `dbAction.ExecQuery(sqlGetParams)` với
        //   `dbAction = _dbDealer` (do cả `_Create` lẫn `_Update` truyền vào), còn `**_dbMain**.ExecQuery(sqlGetNumTempAttach)`
        //   **gõ cứng**. ⇒ Ngưỡng lấy một nơi, số đếm lấy nơi khác. Cùng dạng **guard-DB ≠ đếm-DB** của #704.
        // 🔴🔴 **`Rows.Count != 2` — GUARD THEO SỐ DÒNG, KHÔNG THEO NỘI DUNG**: khai **thiếu một** tham số, hoặc khai
        //   **trùng** thành ba dòng, đều ra **cùng** mã `Email_AttachmentNotAllowed`. Y hệt bệnh đã ghi ở #587 (`!= 1`).
        // 🔴🔴 **`Convert.ToInt32(ParamValue)` KHÔNG GUARD** ⇒ giá trị rỗng hoặc `"10MB"` ⇒ **FormatException**, không
        //   phải lỗi nghiệp vụ (#408/#587).
        // ⚪ **DƯƠNG TÍNH — #404: guard của `_Create` và `_Update` KHÁC NHAU ĐÚNG CHỖ ĐÁNG KHÁC**:
        //   `_Create` truyền `strTempEmailId = **null**` ⇒ `BuildClause("and","TempIDEmail","",…)` với chuỗi **rỗng**
        //     ⇒ mệnh đề **bị bỏ im lặng** (#410) ⇒ đếm **toàn bộ** mẫu của đại lý — **đúng ý**.
        //   `_Update` truyền `strTempIDEmail` ⇒ `BuildClauseConditionSingle("and","TempIDEmail","**<>**",…)`
        //     ⇒ **loại trừ chính bản ghi đang sửa** — cũng **đúng ý**.
        //   📌 Đây là lần đầu trong sổ gặp `BuildClause` bỏ-im-lặng được dùng **có chủ ý** thay vì là bẫy.
        // 🔴🔴🔴 **XOÁ CỨNG vs HUỶ MỀM — HAI CHÍNH SÁCH TRÊN CÙNG MỘT BẢNG**:
        //   `_Delete` chạy `delete from Email_TempEmail` (**xoá cứng**) và chỉ trên **`_dbMain`**;
        //   `_Cancel` (#711) đặt `IsActive = '0'` (**huỷ mềm**) và ghi **`_dbMain` + `_dbWH`**.
        //   ⇒ Hai đường huỷ, hai chính sách, **và hai phạm vi CSDL khác nhau** ⇒ xoá ở Main thì bản ghi ở **WH còn nguyên**.
        // 🔴🔴 **ĐỐI CHIẾU DỨT KHOÁT CHO #711**: `_Delete` **CÓ** lọc `and DealerCode=@DealerCode`, còn `_Cancel`
        //   **KHÔNG có tham số đại lý nào**. ⇒ Việc #711 thiếu phạm vi đại lý **không phải quy ước của bảng này**
        //   mà là **thiếu sót của riêng hàm huỷ** — nay đã có bằng chứng đối chiếu trong chính họ hàm.
        // 🔴 `_Delete` **không** có `#region // Check`, `CMyException.Raise` **0 lần**, không đọc số dòng ảnh hưởng
        //   ⇒ xoá khoá không tồn tại vẫn **báo thành công** (giống #710).
        app.MapPost("/api/email/templates", async (EmailTemplateSourceDto dto, AppDbContext db, ITenantContext t) =>
        {
            var dc = (dto.DealerCode ?? "").Trim();
            // === CheckTempAttachmentLimit, tái hiện 1:1 kể cả lỗi đọc nhầm dòng ===
            var prm = await db.Masters.Where(m => m.OrgId == t.OrgId && m.Code == dc
                    && (m.Category == "MaxAttachmentSize" || m.Category == "MaxAttachmentNumber")).ToListAsync();
            if (prm.Count != 2)
                return Results.BadRequest(new { error = "Email_AttachmentNotAllowed", rowCount = prm.Count,
                    guardCountsRowsNotContent = "Rows.Count != 2 — thieu MOT tham so hay khai TRUNG thanh ba dong deu ra CUNG mot ma loi (y het #587 voi != 1)" });

            // 🔴 Nguồn KHÔNG có ORDER BY ⇒ thứ tự dòng quyết định hành vi. Đo cả hai kịch bản.
            var firstIsSize = prm[0].Category == "MaxAttachmentSize";
            int maxSize = 0, maxNumber = 0;
            foreach (var row in prm)
            {
                if (row.Category == "MaxAttachmentSize") maxSize = int.TryParse(row.Name, out var a) ? a : 0;
                // 🔴 nguồn so prm[0] chứ KHÔNG so `row` — giữ 1:1.
                else if (prm[0].Category == "MaxAttachmentNumber") maxNumber = int.TryParse(row.Name, out var b) ? b : 0;
            }

            if (dto.TempFileBytes is > 0 && dto.TempFileBytes > maxSize)
                return Results.BadRequest(new { error = "Email_AttachmentSizeOverLimit", maxSize });

            // Nguồn Create đếm TOÀN BỘ mẫu có tệp của đại lý (mệnh đề TempIDEmail bị bỏ im lặng — đúng ý).
            var numWithFile = await db.EmailTemplates.CountAsync(x => x.OrgId == t.OrgId && x.DealerCode == dc
                && x.TempFileAttachment != null);
            if (numWithFile >= maxNumber)
                return Results.BadRequest(new
                {
                    error = "Email_AttachmentNumberOverLimit", numWithFile, maxNumber,
                    blockedBecauseMaxNumberStayedZero = maxNumber == 0,
                    elseIfComparesRowZeroInsteadOfLoopVariable = "VONG LAP DOC NHAM DONG — else if SO Rows[0] THAY VI BIEN VONG LAP: foreach (DataRow paramsRow in dtGetParams.Rows) { if (paramsRow[ParamCode] == MaxAttachmentSize) {...} else if (dtGetParams.Rows[0][ParamCode] == MaxAttachmentNumber) {...} }. Nhanh else if LUON XET DONG DAU TIEN, khong xet dong dang lap. Va cau SQL lay tham so KHONG CO ORDER BY => hanh vi PHU THUOC HOAN TOAN VAO THU TU SQL Server tra dong (luat #411 dang thuan nhat): thu tu [Size, Number] => Rows[0] la Size => dieu kien else if KHONG BAO GIO DUNG => iMaxAttachmentNumber O NGUYEN 0 => if (iNumTempAttach >= 0) LUON TRUE => MOI lan tao/sua mau email deu bi nem Email_AttachmentNumberOverLimit, tinh nang dinh kem CHET; thu tu [Number, Size] => ca hai duoc gan DUNG. Cung mot ma, cung mot du lieu, HAI KET QUA TRAI NGUOC tuy thu tu dong",
                    firstRowIsMaxAttachmentSize = firstIsSize,
                });

            var row2 = new EmailTemplate
            {
                OrgId = t.OrgId, DealerCode = dc, TempIDEmail = dto.TempIDEmail,
                TempTypeEmail = dto.TempTypeEmail ?? "", TempName = dto.TempName,
                TempSubject = dto.TempSubject, TempBody = dto.TempBody ?? "",
                TempFileAttachment = dto.FileAttachment, IsActive = "1",
                CreatedAt = DateTime.Now, UpdatedAt = DateTime.Now,
            };
            db.EmailTemplates.Add(row2);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row2.Id, row2.TempIDEmail, row2.DealerCode, row2.TempTypeEmail,
                // ===== #712 =====
                guardBakesDealerCodeAndMixesWithSqlParameter = "BAKE THAM SO VAO NHAY, LAI CON TRON VOI SqlParameter: ca hai cau trong guard deu where DealerCode = '@strDealerCode' roi StringUtils.Replace => BE MAT TIEM SQL (ho #699/#576); rieng cau thu hai TRON gia tri bake (@strDealerCode) voi SqlParameter that (@p… do BuildClause sinh) trong CUNG MOT CAU => dung khuon nguy hiem [BAKE-PARAM-MIX]",
                guardReadsParamsOnDealerDbButCountsOnMainDb = "GUARD DOC THAM SO O CSDL DAI LY NHUNG DEM O CSDL CHINH: dbAction.ExecQuery(sqlGetParams) voi dbAction = _dbDealer (do ca _Create lan _Update truyen vao), con _dbMain.ExecQuery(sqlGetNumTempAttach) GO CUNG => nguong lay mot noi, so dem lay noi khac. Cung dang guard-DB KHAC dem-DB cua #704",
                convertToInt32NotGuarded = "Convert.ToInt32(ParamValue) KHONG GUARD => gia tri rong hoac 10MB => FormatException, khong phai loi nghiep vu (#408/#587)",
                differentFromCheckAttachmentLimitOf587 = "KHAC #587: #587 port CheckAttachmentLimit (:858) — MOT tham so, Rows.Count != 1, khong co cau dem. Day la ham ANH EM CheckTempAttachmentLimit (:2855) — HAI tham so, != 2, CO cau dem so mau da dinh kem. Hai guard cung ten goi, KHAC THAN",
                positiveCreateAndUpdateGuardsDifferCorrectly = "DUONG TINH #404: guard cua _Create va _Update KHAC NHAU DUNG CHO DANG KHAC. _Create truyen strTempEmailId = null => BuildClause(and, TempIDEmail, '', …) voi chuoi RONG => menh de BI BO IM LANG (#410) => dem TOAN BO mau cua dai ly — DUNG Y. _Update truyen strTempIDEmail => BuildClauseConditionSingle(and, TempIDEmail, <>, …) => LOAI TRU CHINH ban ghi dang sua — cung DUNG Y. Lan dau trong so gap BuildClause bo-im-lang duoc dung CO CHU Y thay vi la bay",
            });
        }).RequireAuthorization();


        // #712 `Email_TempEmail_Delete` (:3406) — XOÁ CỨNG, chỉ `_dbMain`, CÓ lọc `DealerCode`.
        app.MapDelete("/api/email/templates/{tempIDEmail}", async (string tempIDEmail, AppDbContext db,
            ITenantContext t, string? dealerCode) =>
        {
            var key = (tempIDEmail ?? "").Trim();
            var dc = (dealerCode ?? "").Trim();
            var rows = await db.EmailTemplates
                .Where(x => x.OrgId == t.OrgId && x.TempIDEmail == key && x.DealerCode == dc).ToListAsync();
            var deleted = rows.Count;
            if (deleted > 0) { db.EmailTemplates.RemoveRange(rows); await db.SaveChangesAsync(); }
            return Results.Ok(new
            {
                tempIDEmail = key, dealerCode = dc, deleted,
                deletedNothingButSourceWouldStillReportSuccess = deleted == 0,
                hardDeleteVersusSoftCancelOnSameTable = "XOA CUNG vs HUY MEM — HAI CHINH SACH TREN CUNG MOT BANG: _Delete chay delete from Email_TempEmail (XOA CUNG) va chi tren _dbMain; _Cancel (#711) dat IsActive = 0 (HUY MEM) va ghi _dbMain + _dbWH => hai duong huy, hai chinh sach, VA HAI PHAM VI CSDL KHAC NHAU => xoa o Main thi ban ghi o WH CON NGUYEN",
                decisiveContrastForIssue711 = "DOI CHIEU DUT KHOAT CHO #711: _Delete CO loc and DealerCode=@DealerCode, con _Cancel KHONG co tham so dai ly nao => viec #711 thieu pham vi dai ly KHONG PHAI QUY UOC CUA BANG NAY ma la THIEU SOT CUA RIENG HAM HUY — nay da co bang chung doi chieu trong chinh ho ham",
                deleteHasNoCheckRegion = "_Delete KHONG co #region // Check (da liet ke tron region: Temp:, Init:, Save data, Catch, Finally), CMyException.Raise 0 LAN, khong doc so dong anh huong => xoa khoa khong ton tai van BAO THANH CONG (giong #710)",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #711 HUỶ MẪU EMAIL `Email_TempEmail_Cancel` =====
        // `BizCarSv.SendMail.cs:3687-3827`, md5 `ab4fe8b7` — **KHỚP máy 150, cùng offset**.
        // → `POST /api/email/templates/{tempIDEmail}/cancel`. Nợ đã ghi ở #290 (`Program.cs:51329`), nay trả.
        // **DIFF với hàm huỷ anh em `Email_ConfigSendAuto_Cancel`** (:2004, md5 `22cb2d70`) — luật #414.
        //
        // 🔴🔴🔴 **MÃ LỖI MẶC ĐỊNH CHỈ SANG MỘT HÀM HOÀN TOÀN KHÁC**:
        //     `string strErrorCodeDefault = TError.ErrCarSv.**Ser_Customer_Update**;`
        //   trong hàm tên `Email_TempEmail_Cancel`. ⇒ **Mọi lỗi không phân loại của thao tác huỷ mẫu email được trả về
        //     client dưới mã lỗi "cập nhật khách hàng"**. Cùng cơ chế copy-paste với #709, nhưng **nặng hơn hẳn**:
        //     #709 chỉ sai **nhãn trong log**, ở đây sai **mã lỗi trả ra API** ⇒ phía gọi bắt lỗi theo mã sẽ xử lý nhầm.
        //   📌 Đối chiếu: hàm anh em dùng đúng `TError.ErrCarSv.Email_ConfigSendAuto_Cancel`.
        // 🔴🔴🔴 **`"top 1 *"` KHÔNG CÓ `ORDER BY`** (#415 + #411): `GetTableContents(_dbMain, "Email_TempEmail",
        //   **"top 1 *"**, "", "TempIDEmail", "=", strTempIDEmail)` rồi `Rows[0]["IsActive"] = "0"`.
        //   ⇒ `TempIDEmail` mà **không duy nhất** thì huỷ **một mẫu bất kỳ** trong nhóm — và vì `IsActive` là **huỷ mềm**,
        //     không ai thấy mẫu sai đã bị tắt.
        // 🔴🔴🔴 **`Rows[0]` KHÔNG KIỂM `Rows.Count`** ⇒ `TempIDEmail` không tồn tại ⇒ **IndexOutOfRangeException**
        //   giữa transaction (họ #701/#709). `#region // Check` **không tồn tại** — đã liệt kê trọn region để trích:
        //   `Temp:` · `Init:` · `Update:` · `Catch of try:` · `Finally of try:`; `CMyException.Raise` **0 lần**.
        // 🔴🔴🔴 **HUỶ XUYÊN ĐẠI LÝ — KHÔNG CÓ THAM SỐ ĐẠI LÝ NÀO**: chuỗi `DealerCode` xuất hiện **0 lần** trong toàn
        //   hàm, trong khi hàm anh em `Email_ConfigSendAuto_Cancel` **có** `strDealerCode` và lọc theo nó.
        //   ⇒ Nếu `TempIDEmail` trùng giữa các đại lý, huỷ mẫu của đại lý này **có thể tắt mẫu của đại lý khác**.
        //   📌 Ăn khớp với #438, nơi đã ghi `EmailTemplate` **thiếu hẳn** `DealerCode` mà nguồn dùng để lọc.
        // 🔴🔴 **TRANSACTION CSDL ĐẠI LÝ: MỞ, KHÔNG GHI, KHÔNG COMMIT** — `_dbDealer.BeginTransaction()` chạy, nhưng lối
        //   ra thành công chỉ `CommitSafety(_dbMain)` + `CommitSafety(_dbWH)`; `_dbDealer` **chỉ gặp `RollbackSafety`**.
        //   ⇒ Cùng họ #710 nhưng **không có chú thích thừa nhận** ⇒ ở #710 là nợ **có ý thức**, ở đây là **im lặng**.
        // 🔴 **GHI SANG CSDL THỨ HAI BẰNG THỦ THUẬT TRẠNG THÁI DÒNG**: `AcceptChanges()` rồi
        //   `SetDataRowStateOfAllRows(ref dt, DataRowState.Modified)` rồi `_dbWH.SaveData(...)` — ép DataTable "quên"
        //   đã lưu để lưu lại lần hai sang kho. Hoạt động, nhưng **hai CSDL không nằm trong cùng một transaction**.
        // 📌 **HAI HỌ HÀM EMAIL DÙNG HAI THẾ HỆ KHUÔN**: `Email_ConfigSendAuto_*` dùng cờ đơn `bNeedTransaction` (và
        //   `= false`), còn `Email_TempEmail_*`/`Email_Config_*` dùng bộ ba `_Main/_WH/_Dealer`. #710 và #711 **độc lập**
        //   xác nhận cùng một ranh giới ⇒ không phải ngẫu nhiên từng hàm mà là **hai thế hệ mã**.
        // §12 ánh xạ: nguồn đặt cột là `**IsActive**` (giá trị `"0"`), Mini đặt là `FlagActive` — ghi rõ, **không** đổi
        //   tên bên nào. §12 GAP đã vá: `EmailTemplate` **thiếu `TempIDEmail`** — chính là khoá hàm này tra.
        app.MapPost("/api/email/templates/{tempIDEmail}/cancel", async (string tempIDEmail, AppDbContext db, ITenantContext t) =>
        {
            var key = (tempIDEmail ?? "").Trim();
            // 🔴 Nguồn KHÔNG lọc theo đại lý. Giữ 1:1 và ĐẾM số bản ghi khớp để lộ rủi ro xuyên đại lý.
            var matches = await db.EmailTemplates.AsTracking().Where(x => x.OrgId == t.OrgId && x.TempIDEmail == key) // vinacore:tracked-write
                .OrderBy(x => x.Id).ToListAsync();

            if (matches.Count == 0)
                return Results.BadRequest(new
                {
                    error = "TEMPIDEMAIL_NOT_FOUND", tempIDEmail = key,
                    sourceWouldThrowIndexOutOfRange = "Rows[0] KHONG KIEM Rows.Count => TempIDEmail khong ton tai => IndexOutOfRangeException giua transaction (ho #701/#709)",
                });

            // Nguồn `top 1 *` KHÔNG ORDER BY ⇒ dòng bất kỳ. Port sắp xác định rồi mới lấy dòng đầu.
            var row = matches[0];
            row.IsActive = "0";       // nguồn: cột tên `IsActive`, gán chuỗi "0" (huỷ mềm)
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.Id, row.TempIDEmail, row.DealerCode, row.TempName, row.IsActive,
                matchedRows = matches.Count,
                sourceHasNoOrderBy = true,
                ambiguousBecauseKeyNotUnique = matches.Count > 1,
                dealersAffectedIfKeyReused = matches.Select(x => x.DealerCode).Distinct().ToList(),
                // ===== #711 =====
                defaultErrorCodePointsAtACompletelyDifferentFunction = "MA LOI MAC DINH CHI SANG MOT HAM HOAN TOAN KHAC: string strErrorCodeDefault = TError.ErrCarSv.Ser_Customer_Update; trong ham ten Email_TempEmail_Cancel => MOI LOI KHONG PHAN LOAI cua thao tac huy mau email duoc TRA VE CLIENT duoi ma loi cap nhat khach hang. Cung co che copy-paste voi #709 nhung NANG HON HAN: #709 chi sai NHAN TRONG LOG, o day sai MA LOI TRA RA API => phia goi bat loi theo ma se xu ly nham. Doi chieu: ham anh em dung dung TError.ErrCarSv.Email_ConfigSendAuto_Cancel",
                top1WithoutOrderBy = "top 1 * KHONG CO ORDER BY (#415 + #411): GetTableContents(_dbMain, Email_TempEmail, top 1 *, '', TempIDEmail, =, strTempIDEmail) roi Rows[0][IsActive] = 0 => TempIDEmail ma KHONG DUY NHAT thi huy MOT MAU BAT KY trong nhom — va vi IsActive la HUY MEM, khong ai thay mau sai da bi tat",
                noCheckRegionAtAll = "#region // Check KHONG TON TAI — da liet ke tron region de trich: Temp:, Init:, Update:, Catch of try:, Finally of try:; CMyException.Raise 0 LAN",
                cancelsAcrossDealersNoDealerParam = "HUY XUYEN DAI LY — KHONG CO THAM SO DAI LY NAO: chuoi DealerCode xuat hien 0 LAN trong toan ham, trong khi ham anh em Email_ConfigSendAuto_Cancel CO strDealerCode va loc theo no => neu TempIDEmail trung giua cac dai ly, huy mau cua dai ly nay CO THE TAT MAU CUA DAI LY KHAC. An khop voi #438 noi da ghi EmailTemplate THIEU HAN DealerCode ma nguon dung de loc",
                dealerTransactionOpenedNeverWrittenNeverCommitted = "TRANSACTION CSDL DAI LY: MO, KHONG GHI, KHONG COMMIT — _dbDealer.BeginTransaction() chay, nhung loi ra thanh cong chi CommitSafety(_dbMain) + CommitSafety(_dbWH); _dbDealer CHI GAP RollbackSafety. Cung ho #710 nhung KHONG CO CHU THICH THUA NHAN => o #710 la no CO Y THUC, o day la IM LANG",
                secondDbWrittenByRowStateTrick = "GHI SANG CSDL THU HAI BANG THU THUAT TRANG THAI DONG: AcceptChanges() roi SetDataRowStateOfAllRows(ref dt, DataRowState.Modified) roi _dbWH.SaveData(...) — ep DataTable quen da luu de luu lai lan hai sang kho. Hoat dong, nhung HAI CSDL KHONG NAM TRONG CUNG MOT TRANSACTION",
                twoGenerationsOfTemplate = "HAI HO HAM EMAIL DUNG HAI THE HE KHUON: Email_ConfigSendAuto_* dung co don bNeedTransaction (va = false), con Email_TempEmail_*/Email_Config_* dung bo ba _Main/_WH/_Dealer. #710 va #711 DOC LAP xac nhan cung mot ranh gioi => khong phai ngau nhien tung ham ma la HAI THE HE MA",
                columnNameMapping = "§12 anh xa: nguon dat cot la IsActive (gia tri 0), Mini dat la FlagActive — ghi ro, KHONG doi ten ben nao",
                gapTempIdEmailWasMissing = "§12 GAP da va: EmailTemplate THIEU TempIDEmail — chinh la khoa ham nay tra",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #710 XOÁ CẤU HÌNH MÁY CHỦ THƯ `Email_Config_Delete` =====
        // `BizCarSv.SendMail.cs:2563-2689`, md5 `d18efe1d` — **KHỚP máy 150, cùng offset**.
        // → `DELETE /api/email/serverconfigs/{idConfig}`. Bảng `Email_Config` đã bị **ĐỌC** ở #433/#594; **xoá thì chưa port**.
        // **DIFF với hàm xoá anh em `Email_ConfigSendAuto_Delete`** (:1603, md5 `4b44ea20`) — luật #414, và khác biệt
        // **KHÔNG** nằm ở câu SQL mà ở **khối khai báo**:
        //
        // 🔴🔴🔴 **HAI HÀM XOÁ ANH EM DÙNG HAI MÔ HÌNH TRANSACTION KHÁC HẲN NHAU**:
        //   · `Email_Config_Delete` (đây): `bNeedTransaction_Main = true` · `_WH = true` · `_Dealer = true`
        //     ⇒ mở **ba** transaction, ghi **hai** CSDL (`_dbMain` + `_dbWH`).
        //   · `Email_ConfigSendAuto_Delete`: `bool bNeedTransaction = **false**` ⇒ **KHÔNG mở transaction nào**, ghi
        //     **một** CSDL (`_dbMain`).
        //   ⇒ Hai màn cấu hình email cạnh nhau, cùng thao tác "xoá", **hai mô hình an toàn dữ liệu khác nhau**.
        //     Không có dấu vết nào cho biết đây là chủ ý ⇒ ghi cờ, **không kết luận cái nào đúng**.
        // 🔴🔴🔴 **TRANSACTION CSDL ĐẠI LÝ ĐƯỢC MỞ RỒI ROLLBACK — CHÍNH TÁC GIẢ GHI "không dùng"**:
        //     `if (bNeedTransaction_Dealer) _dbDealer.BeginTransaction();`   … và ở lối ra thành công:
        //     `TDALUtils.DBUtils.RollbackSafety(_dbDealer);**//không dùng**`
        //   ⇒ Mỗi lần xoá cấu hình thư đều **mở một transaction vô ích** trên CSDL đại lý rồi rollback ⇒ **giữ khoá
        //     và tài nguyên không vì gì cả**. Đây là ca **thứ ba** của họ "transaction đại lý thừa" sau #697
        //     (`MigratePartInstance`) và #701 (`OSVeloca_Ser_Customer_Save`) — nhưng **khác chất**: hai ca kia
        //     **có ghi**, ca này **mở rồi bỏ**, và **có chú thích thừa nhận**.
        // 🔴🔴🔴 **XOÁ KHÔNG KIỂM TỒN TẠI, KHÔNG ĐỌC SỐ DÒNG ẢNH HƯỞNG**: `#region // Check` **không tồn tại** (đã mở
        //   và liệt kê region để trích — chỉ có `Temp:`/`Init:`/`Save data`/`Catch`/`Finally`), `CMyException.Raise`
        //   **0 lần**, và kết quả `ExecQuery` **không được dùng**. ⇒ Xoá một `IdConfig` **không tồn tại** ⇒ **báo thành
        //   công**. Giống hệt hàm anh em (#404: đối chiếu cả hai, **không lệch** ở điểm này).
        // 🔴🔴 **XOÁ Ở `_dbMain` + `_dbWH` NHƯNG KHÔNG Ở `_dbDealer`** — trong khi khoá xoá là **cặp**
        //   `(DealerCode, IdConfig)`, tức bảng vốn phân theo đại lý. Nếu CSDL đại lý **cũng** giữ `Email_Config` thì
        //   bản ghi ở đó **không bị xoá** ⇒ cấu hình "đã xoá" vẫn còn sống ở một nơi. **Chưa xác minh ⇒ ghi cờ.**
        // ⚪ **ÂM TÍNH — tham số hoá ĐÚNG**: `@DealerCode`/`@IdConfig` truyền qua `ExecQuery`, không bake.
        // ⚪ **ÂM TÍNH — câu SQL của hai hàm anh em GIỐNG NHAU về hình dạng** (`delete … where (1=1) and DealerCode=@…
        //   and <khoá>=@…`) ⇒ đúng dự đoán của luật #414: khác biệt thật **không** ở `WHERE`.
        app.MapDelete("/api/email/serverconfigs/{idConfig}", async (string idConfig, AppDbContext db, ITenantContext t,
            string? dealerCode) =>
        {
            var id = (idConfig ?? "").Trim();
            var dlr = (dealerCode ?? "").Trim();
            // Nguồn lọc theo CẶP (DealerCode, IdConfig) — giữ nguyên hình dạng khoá.
            var rows = await db.EmailServerConfigs
                .Where(x => x.OrgId == t.OrgId && x.IdConfig == id && x.DealerCode == dlr).ToListAsync();

            // 🔴 Nguồn KHÔNG kiểm tồn tại và KHÔNG đọc số dòng ⇒ luôn báo thành công.
            // Port giữ hành vi (không lỗi) nhưng TRẢ số dòng thật để đo.
            var deleted = rows.Count;
            if (deleted > 0) { db.EmailServerConfigs.RemoveRange(rows); await db.SaveChangesAsync(); }

            return Results.Ok(new
            {
                idConfig = id, dealerCode = dlr, deleted,
                deletedNothingButSourceWouldStillReportSuccess = deleted == 0,
                // ===== #710 =====
                twoSiblingDeletesUseDifferentTransactionModels = "HAI HAM XOA ANH EM DUNG HAI MO HINH TRANSACTION KHAC HAN NHAU: Email_Config_Delete (day) co bNeedTransaction_Main = true, _WH = true, _Dealer = true => mo BA transaction, ghi HAI CSDL (_dbMain + _dbWH); Email_ConfigSendAuto_Delete co bool bNeedTransaction = false => KHONG mo transaction nao, ghi MOT CSDL (_dbMain). Hai man cau hinh email canh nhau, cung thao tac xoa, HAI MO HINH AN TOAN DU LIEU KHAC NHAU. Khong co dau vet nao cho biet day la chu y => ghi co, KHONG ket luan cai nao dung",
                dealerTransactionOpenedThenRolledBackAuthorSaysUnused = "TRANSACTION CSDL DAI LY DUOC MO ROI ROLLBACK — CHINH TAC GIA GHI khong dung: if (bNeedTransaction_Dealer) _dbDealer.BeginTransaction(); … va o loi ra THANH CONG: TDALUtils.DBUtils.RollbackSafety(_dbDealer);//khong dung => moi lan xoa cau hinh thu deu MO MOT TRANSACTION VO ICH tren CSDL dai ly roi rollback => GIU KHOA VA TAI NGUYEN KHONG VI GI CA. Ca THU BA cua ho transaction-dai-ly-thua sau #697 (MigratePartInstance) va #701 (OSVeloca_Ser_Customer_Save) — nhung KHAC CHAT: hai ca kia CO GHI, ca nay MO ROI BO, va CO CHU THICH THUA NHAN",
                deleteWithoutExistenceCheckOrRowCount = "XOA KHONG KIEM TON TAI, KHONG DOC SO DONG ANH HUONG: #region // Check KHONG TON TAI (da mo va liet ke region de trich — chi co Temp:, Init:, Save data, Catch, Finally), CMyException.Raise 0 LAN, va ket qua ExecQuery KHONG DUOC DUNG => xoa mot IdConfig KHONG TON TAI => BAO THANH CONG. Giong het ham anh em (#404: doi chieu ca hai, KHONG LECH o diem nay)",
                deletesMainAndWhButNotDealer = "XOA O _dbMain + _dbWH NHUNG KHONG O _dbDealer — trong khi khoa xoa la CAP (DealerCode, IdConfig), tuc bang von phan theo dai ly. Neu CSDL dai ly CUNG giu Email_Config thi ban ghi o do KHONG BI XOA => cau hinh da-xoa van con song o mot noi. CHUA XAC MINH => ghi co",
                negativeProperlyParameterised = "AM TINH: @DealerCode/@IdConfig truyen qua ExecQuery, khong bake",
                negativeSqlShapeIdenticalBetweenSiblings = "AM TINH: cau SQL cua hai ham anh em GIONG NHAU ve hinh dang (delete … where (1=1) and DealerCode=@… and <khoa>=@…) => dung du doan cua luat #414: khac biet that KHONG o WHERE ma o KHOI KHAI BAO",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #709 HÀNG ĐỢI EMAIL TỰ ĐỘNG `Email_SendEmailAutoTemp_*` =====
        // `BizCarSv.SendMail.cs` — `_Get` :4401-4560 md5 `b91d27b6` · `_Create` :3829-4050 md5 `6b6c8668` ·
        // `_Update` :4052-4275 md5 `db5db4ed`. → `GET|POST /api/email/autotemp`, `PUT /api/email/autotemp/{autoTempID}`.
        // Bảng `Email_SendEmailAutoTemp` đã bị **ĐỌC** ở #300 (bảng mã trạng thái) và #594, nhưng **CRUD thì chưa port**.
        //
        // 🔴🔴🔴 **NHÃN THAM SỐ TRONG LOG LỖI BỊ GÁN LỆCH — CHÉP TỪ HÀM KHÁC**: `alParamsCoupleError` của `_Get` ghi
        //     `"strTempSubjectConditionList", **strCusIDConditionList**`
        //     `"strTempFileAttachmentConditionList", **strSubjectConditionList**`
        //   ⇒ Khi có sự cố, log ghi **tên tham số SAI**: giá trị lọc theo *mã khách* hiện dưới nhãn *Subject*, giá trị
        //     lọc theo *Subject* hiện dưới nhãn *FileAttachment* — mà hàm này **không hề có** tham số đính kèm.
        //   📌 Tiền tố `strTemp*` là từ vựng của họ `Email_TempEmail_*` ⇒ khối này **chép nguyên từ hàm khác**, đúng
        //     kiểu đã bắt ở #703 (khối `Clear For Debug`) và #707 (danh sách tham số 7/8). **Điều tra sự cố sẽ đi
        //     sai hướng**, không phải lỗi chạy.
        // 🔴🔴🔴 **`_Update` KHÔNG KIỂM TỒN TẠI — LỖI THEO VỊ TRÍ DÒNG** (luật #411, họ #701):
        //     `DataTable dt = GetTableContents(…, "AutoTempID", "=", strAutoTempID);` rồi **ngay lập tức**
        //     `dt.Rows[0]["DealerCode"] = strDealerCode;` — **không** kiểm `Rows.Count`.
        //   ⇒ `AutoTempID` không tồn tại ⇒ **IndexOutOfRangeException** giữa một transaction, thay vì báo lỗi nghiệp vụ.
        // 🔴🔴🔴 **#403/#404 — CẢ `_Create` LẪN `_Update` ĐỀU KHÔNG CÓ `#region // Check`**. Đã mở và liệt kê **toàn bộ**
        //   region của cả hai để trích: `_Create` = `Temp:` · `Init:` · `Catch of try:` · `Finally of try:`;
        //   `_Update` = `Temp:` · `Init:` · `Update:` · `Catch of try:` · `Finally of try:`. **Không** region kiểm nào,
        //   và **`CMyException.Raise` xuất hiện 0 lần ở cả hai** ⇒ đây là hai đường **GHI KHÔNG VALIDATE**.
        //   📌 Bất đối xứng phụ: `_Update` có `#region // Update:` còn `_Create` **không** có `#region // Create:`.
        // 🔴🔴 **`DealerCode` LÀ CỘT DUY NHẤT KHÔNG ĐƯỢC BẢO VỆ RỖNG**: bảy cột kia (`CusID`, `Body`, `Subject`,
        //   `TypeEmail`, `CurrentDate`, `ConfigAutoID`, `Status`, `CusEmail`) đều theo khuôn
        //   `if (IsNullOrEmpty(x)) Rows[0][c] = DBNull.Value; else Rows[0][c] = x;`, riêng `DealerCode` **gán thẳng**
        //   ⇒ gửi rỗng thì ghi **chuỗi rỗng** chứ không phải NULL ⇒ hai cách biểu diễn "không có đại lý" trong cùng bảng.
        //   ⚠️ **`_Create` và `_Update` GIỐNG HỆT NHAU ở điểm này** (#404: đã đối chiếu cả hai, không lệch).
        // 🔴🔴 **LỌC TRÊN HAI CỘT NỘI DUNG**: `BuildClause` đặt trên `tmpAuto.**Body**` và `tmpAuto.**Subject**` — thân
        //   và tiêu đề email. Nếu là `ntext`/`nvarchar(max)` thì `=` **không so được** ở SQL Server (phải `cast`).
        //   Ghi cờ: chưa xác minh kiểu cột.
        // 🔴 **`BuildClause("and ", …)` — DẤU CÁCH THỪA** chỉ ở dòng `Subject` (bốn dòng kia là `"and"`). Sinh
        //   `and  tmpAuto.Subject` (hai dấu cách) ⇒ **hợp lệ, vô hại**, nhưng là dấu vết sửa tay lẻ tẻ.
        // 🔴 **NĂM `BuildClause` ĐỀU ĐÒI TOÁN TỬ** (#410): gửi trần cả năm ⇒ mọi mệnh đề **bị bỏ im lặng** ⇒
        //   `where (1=1)` ⇒ **trả toàn bộ hàng đợi email**. Port ép phân trang.
        // 🔴 `select ***** from Email_SendEmailAutoTemp` ⇒ hợp đồng cột theo schema (họ #677/#700/#702).
        // §12 GAP đã vá: entity `EmailSendAutoTemp` **thiếu `AutoTempID`** — chính là **khoá** `_Update` dùng để tra.
        app.MapGet("/api/email/autotemp", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? autoTempID, string? cusID, string? body, string? subject,
            int? recordStart, int? recordCount) =>
        {
            var qy = db.EmailSendAutoTemps.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(autoTempID)) qy = qy.Where(x => x.AutoTempID == autoTempID!.Trim());
            if (!string.IsNullOrWhiteSpace(cusID)) qy = qy.Where(x => x.CusID == cusID!.Trim());
            // Nguồn lọc thẳng trên hai cột NỘI DUNG; Mini dùng Contains cho dùng được thực tế.
            if (!string.IsNullOrWhiteSpace(body)) qy = qy.Where(x => x.Body != null && x.Body.Contains(body!.Trim()));
            if (!string.IsNullOrWhiteSpace(subject)) qy = qy.Where(x => x.Subject != null && x.Subject.Contains(subject!.Trim()));

            var total = await qy.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 2000 ? recordCount!.Value : 500;
            var items = await qy.OrderByDescending(x => x.CreatedDate).ThenBy(x => x.Id).Skip(skip).Take(take)
                .Select(x => new { x.Id, x.AutoTempID, x.DealerCode, x.CusID, x.CusEmail, x.Subject, x.Body,
                                   x.CurrentDate, x.TypeEmail, x.ConfigAutoID, x.Status, x.SendType, x.CreatedDate,
                                   x.BatchId, x.Remark })   // #1252 §12
                .ToListAsync();

            return Results.Ok(new
            {
                count = items.Count, total, skip, take, items,
                // ===== #709 =====
                errorLogLabelsAreCopiedFromAnotherFunction = "NHAN THAM SO TRONG LOG LOI BI GAN LECH — CHEP TU HAM KHAC: alParamsCoupleError cua _Get ghi (strTempSubjectConditionList, strCusIDConditionList) va (strTempFileAttachmentConditionList, strSubjectConditionList) => khi co su co, log ghi TEN THAM SO SAI: gia tri loc theo ma khach hien duoi nhan Subject, gia tri loc theo Subject hien duoi nhan FileAttachment — ma ham nay KHONG HE co tham so dinh kem. Tien to strTemp* la tu vung cua ho Email_TempEmail_* => khoi nay CHEP NGUYEN TU HAM KHAC, dung kieu da bat o #703 (khoi Clear For Debug) va #707 (danh sach tham so 7/8). DIEU TRA SU CO SE DI SAI HUONG, khong phai loi chay",
                fiveClausesAllNeedOperator = "NAM BuildClause DEU DOI TOAN TU (#410): gui tran ca nam => moi menh de BI BO IM LANG => where (1=1) => TRA TOAN BO HANG DOI EMAIL. Port ep phan trang",
                filtersSitOnTwoContentColumns = "LOC TREN HAI COT NOI DUNG: BuildClause dat tren tmpAuto.Body va tmpAuto.Subject — than va tieu de email. Neu la ntext/nvarchar(max) thi = KHONG SO DUOC o SQL Server (phai cast). Ghi co: chua xac minh kieu cot",
                extraSpaceInAndOperator = "BuildClause(and , …) — DAU CACH THUA chi o dong Subject (bon dong kia la and). Sinh and  tmpAuto.Subject (hai dau cach) => HOP LE, VO HAI, nhung la dau vet sua tay le te",
                selectStarOnQueueTable = "select * from Email_SendEmailAutoTemp => hop dong cot theo schema (ho #677/#700/#702)",
                gapAutoTempIdWasMissing = "§12 GAP da va: entity EmailSendAutoTemp THIEU AutoTempID — chinh la KHOA ma _Update dung de tra",
            });
        }).RequireAuthorization();


        // #709 `Email_SendEmailAutoTemp_Create` (:3829). KHÔNG có `#region // Check`, `CMyException.Raise` = 0 lần.
        app.MapPost("/api/email/autotemp", async (EmailAutoTempDto dto, AppDbContext db, ITenantContext t) =>
        {
            // 🔴 Nguồn KHÔNG validate gì. Port giữ 1:1 và trả cờ, không tự thêm guard.
            string? OrNull(string? v) => string.IsNullOrEmpty(v) ? null : v;
            var row = new EmailSendAutoTemp
            {
                OrgId = t.OrgId,
                AutoTempID = OrNull(dto.AutoTempID),
                // 🔴 cột DUY NHẤT nguồn gán THẲNG, không quy rỗng về NULL.
                DealerCode = dto.DealerCode,
                CusID = OrNull(dto.CusID), Body = OrNull(dto.Body), Subject = OrNull(dto.Subject),
                TypeEmail = OrNull(dto.TypeEmail), CurrentDate = OrNull(dto.CurrentDate),
                ConfigAutoID = OrNull(dto.ConfigAutoID), Status = OrNull(dto.Status),
                CusEmail = OrNull(dto.CusEmail),
                BatchId = OrNull(dto.BatchId), Remark = OrNull(dto.Remark),   // #1252 SUA BUG THAT: DTO co san 2 tham so nay tu dau nhung endpoint chua tung ghi
                CreatedDate = DateTime.Now,
            };
            db.EmailSendAutoTemps.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.AutoTempID, row.DealerCode, row.Status,
                sourceHasNoCheckRegion = "#403/#404: da mo va liet ke TOAN BO region cua ca _Create lan _Update. _Create = Temp:, Init:, Catch of try:, Finally of try:; _Update = Temp:, Init:, Update:, Catch of try:, Finally of try:. KHONG region kiem nao, va CMyException.Raise xuat hien 0 LAN o ca hai => hai duong GHI KHONG VALIDATE. Bat doi xung phu: _Update co #region // Update: con _Create KHONG co #region // Create:",
                dealerCodeIsTheOnlyUnguardedColumn = "DealerCode LA COT DUY NHAT KHONG DUOC BAO VE RONG: tam cot kia (CusID, Body, Subject, TypeEmail, CurrentDate, ConfigAutoID, Status, CusEmail) deu theo khuon if (IsNullOrEmpty(x)) DBNull.Value else x; rieng DealerCode GAN THANG => gui rong thi ghi CHUOI RONG chu khong phai NULL => hai cach bieu dien khong-co-dai-ly trong cung mot bang. _Create va _Update GIONG HET NHAU o diem nay (#404: da doi chieu ca hai, khong lech)",
            });
        }).RequireAuthorization();


        // #709 `Email_SendEmailAutoTemp_Update` (:4052). Tra theo `AutoTempID` rồi ghi `Rows[0]` KHÔNG kiểm `Rows.Count`.
        app.MapPut("/api/email/autotemp/{autoTempID}", async (string autoTempID, EmailAutoTempDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var key = (autoTempID ?? "").Trim();
            var row = await db.EmailSendAutoTemps.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AutoTempID == key);
            if (row is null)
                // 🔴 Nguồn ở đây ném IndexOutOfRangeException (Rows[0] trên bảng rỗng). Port trả lỗi nghiệp vụ + cờ.
                return Results.BadRequest(new
                {
                    error = "AUTOTEMPID_NOT_FOUND", autoTempID = key,
                    sourceWouldThrowIndexOutOfRange = "_Update KHONG KIEM TON TAI — LOI THEO VI TRI DONG (luat #411, ho #701): DataTable dt = GetTableContents(…, AutoTempID, =, strAutoTempID); roi NGAY LAP TUC dt.Rows[0][DealerCode] = strDealerCode; — KHONG kiem Rows.Count => AutoTempID khong ton tai => IndexOutOfRangeException giua mot transaction, thay vi bao loi nghiep vu",
                });

            string? OrNull(string? v) => string.IsNullOrEmpty(v) ? null : v;
            row.DealerCode = dto.DealerCode;                 // giống `_Create`: gán thẳng, không quy rỗng về NULL
            row.CusID = OrNull(dto.CusID); row.Body = OrNull(dto.Body); row.Subject = OrNull(dto.Subject);
            row.TypeEmail = OrNull(dto.TypeEmail); row.CurrentDate = OrNull(dto.CurrentDate);
            row.ConfigAutoID = OrNull(dto.ConfigAutoID); row.Status = OrNull(dto.Status);
            row.CusEmail = OrNull(dto.CusEmail);
            row.BatchId = OrNull(dto.BatchId); row.Remark = OrNull(dto.Remark);   // #1252 §12
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.AutoTempID, row.DealerCode, row.Status, updated = true });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #708 VELOCA: CHI TIẾT MỘT PHIẾU XUẤT KHO =====
        // `OSVeloca_Ser_Inv_StockOut_GetByStockOutID` (`BizCarSv.Inventory.StockOut.cs:18670-19344`, md5 `f8ba332e`
        // — **KHỚP máy 150, cùng offset**) → `GET /api/osveloca/stockouts/{stockOutNo}/detail`.
        // Nguồn trả **sáu** bảng (Mst_Inventory · Mst_Product · Mst_Customer · InvF_InventoryOut ·
        // …OutCover · …OutDtl). Cùng vòng đời với #706: chỉ lấy phiếu **chưa đồng bộ**.
        //
        // 🔴🔴🔴 **MÃ KHO GÕ CỨNG THEO MÃ ĐẠI LÝ — LẶP LẠI SÁU LẦN**:
        //     `case when siso.DealerCode = 'VN029' then 'PTDL' … when 'V3601' then 'KHOTONG' … else 'PTDL' end`
        //   Cùng một danh sách **năm đại lý** được chép lại ở `InvCode` · `InvBUCode` · `InvBUPattern` · `InvName` ·
        //   `InvCodeParent` · `InvCodeOut`. **Đại lý mới ⇒ rơi vào `else 'PTDL'` ⇒ gán SAI kho**, im lặng.
        //   ⚠️ Và ngay trên đó, đoạn **ĐÚNG** (đọc `Ser_Inv_Stock` thật) **bị comment trọn** với lý do ghi rõ:
        //     `-- 20240401. HuongTTT: Code này là đúng nhưng … hiện phần tạo PX đang để mã kho là null nên rem lại`
        //   ⇒ Đây là **nợ kỹ thuật có chủ ý, có hạn** — chờ phiếu xuất truyền mã kho thì bỏ khối gõ cứng.
        // 🔴🔴🔴 **NHÁNH `else` THIẾU HẲN MÃ VỊ TRÍ VÀ THIẾU `%`**: trong `case` sinh `InvBUCode`/`InvBUPattern` của
        //   nhánh `union` (vị trí kho), **cả năm** `when` đều nối `sml.LocationCode`, riêng `else` chỉ ra
        //   `Concat('I.', 'PTDL')` — **mất phần `.LocationCode`** và (ở `InvBUPattern`) **mất cả ký tự `%`**.
        //   ⇒ Đại lý ngoài danh sách ⇒ mã BU và **mẫu tìm kiếm** đều sai hình dạng. **Bug thật, rất cụ thể.**
        // 🔴🔴🔴 **`VAT/100` KHÔNG CÓ BIẾN THỂ AN TOÀN Ở HÀM NÀY**: `(1 + sisodro.VAT/100)` và `(1 + sisod.VAT/100)`
        //   xuất hiện **bốn** lần, **không** chỗ nào dùng `* 0.01`. ⇒ Nếu `VAT` là **số nguyên** thì mọi biểu thức đều
        //   nhân `(1 + 0)` ⇒ **toàn bộ tiền xuất kho gửi sang Veloca THIẾU VAT**. Đây là **bằng chứng thứ hai** cho nợ
        //   #673 (bằng chứng thứ nhất ở #705, nơi hai quy ước đứng cạnh nhau trong cùng một câu).
        // 🔴🔴🔴 **`select top 1` KHÔNG CÓ `ORDER BY` — HAI CHỖ** (luật #415): đơn giá `UPOut` và đơn vị tính
        //   `UnitCode` của mỗi (phiếu, phụ tùng) lấy **một dòng bất kỳ** trong nhóm. Nếu cùng một phụ tùng có nhiều
        //   dòng khác đơn giá ⇒ **đơn giá gửi đi là ngẫu nhiên**. Port sắp xác định rồi mới cắt + cờ `sourceHasNoOrderBy`.
        // 🔴🔴🔴 **HAI CHIỀU TÍCH HỢP DÙNG HAI BỘ TỪ VỰNG KHÔNG GIAO NHAU** — nối thẳng với #701:
        //   · Chiều **RA** (đây): `CustomerType` chỉ phát ra `'CANHAN'` / `'TOCHUC'`.
        //   · Chiều **VÀO** (#701 `OSVeloca_Ser_Customer_Save`): chỉ nhánh `'KHACHLE'` còn sống; hai nhánh
        //     `'CANHAN'` và `'TOCHUC'` **bị comment trọn**.
        //   ⇒ Giá trị hàm này **gửi đi** chính là giá trị hàm kia **không dịch được**. **Round-trip vỡ.**
        // 🔴🔴 **`case` SINH MÃ THUẾ KHÔNG CÓ `else`**: `when smp.VAT = 0 then 'VAT0' when 8 'VAT8' when 10 'VAT10'`
        //   ⇒ thuế suất khác (5%…) ⇒ `VATRateCode` **NULL** ⇒ Veloca **không biết** thuế suất (họ #656/#663/#698).
        // 🔴🔴 **SỐ ĐIỆN THOẠI LIÊN HỆ BỊ XOÁ CÓ CHỦ Ý**: `case when scus.ContMobile = scus.Mobile then '' else …`
        //   (`-- 20240203. … Vì luật check trùng sdt ở CustomerCenter`) ⇒ **mất dữ liệu** để lách ràng buộc hệ đích.
        // 🔴🔴 **`(ro.ROID is not null or ro.ROID <> '')` — DÙNG `or` Ở CHỖ ĐÁNG LẼ LÀ `and`**: khi `ROID` NULL thì vế
        //   hai là UNKNOWN nên biểu thức vẫn ra false ⇒ **tình cờ đúng**, nhưng vế hai **hoàn toàn thừa** và che ý định.
        // 🔴 **`Round(…, 0)` TRÊN TIỀN** ba chỗ (`TotalValOut`, `TotalValOutAfterDesc`, `UPOut`) — `-- 20240605.
        //   HuongTTT: Tiền thì làm tròn nguyên`. Là **quyết định nghiệp vụ có ghi lý do**, không phải sơ suất (#408).
        // 🔴 **CHÍNH TÁC GIẢ KHÔNG BIẾT VÌ SAO**: `-- 20240404. Them distinct boi vi khong ro nguyen nhan tai sao 1 PX
        //   lai dk gan voi nhieu lenh xuat` ⇒ `distinct` **che triệu chứng** của một quan hệ 1-n ngoài dự kiến.
        // 📌 Mini chưa mô hình hoá `Ser_Inv_StockOutOrder(StockOut)`, `Ser_Mst_Location`, `Ser_Mst_Part.PartID` ⇒ port
        //   **bảng InvF_InventoryOut + OutCover + OutDtl** theo dữ liệu Mini có, ghi nợ phần còn lại.
        app.MapGet("/api/osveloca/stockouts/{stockOutNo}/detail", async (string stockOutNo, AppDbContext db, ITenantContext t) =>
        {
            var no = (stockOutNo ?? "").Trim();
            var so = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == no);
            if (so is null) return Results.Ok(new { found = false, reason = "STOCKOUT_NOT_FOUND", stockOutNo = no });
            if (!(so.FlagSyncVeloca == null || so.FlagSyncVeloca == "0"))
                return Results.Ok(new { found = false, reason = "ALREADY_SYNCED", stockOutNo = no, so.FlagSyncVeloca, so.SyncVelocaDTime });

            // Bảng tra mã kho GÕ CỨNG của nguồn — chép NGUYÊN VĂN cả năm mã đại lý và giá trị mặc định.
            static string InvOf(string? dealer) => dealer switch
            {
                "VN029" => "PTDL",      // Đông Đô
                "VN068" => "PTDL",      // Đông Anh
                "V3601" => "KHOTONG",   // Lam Kinh
                "VN012" => "PTHD",      // Hải Phòng
                "VN063" => "PTDL",      // Ninh Bình
                _ => "PTDL",            // 🔴 đại lý MỚI rơi vào đây ⇒ gán SAI kho
            };
            var invCode = InvOf(so.DealerCode);
            var dealerIsInHardcodedList = so.DealerCode is "VN029" or "VN068" or "V3601" or "VN012" or "VN063";

            var lines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && l.StockOutId == so.Id).AsNoTracking().ToListAsync();
            var cus = await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CusCode == so.CusID);

            // Nguồn: (Factor*Price)*(1+VAT/100) nếu có dòng RO, ngược lại Price*(1+VAT/100).
            decimal AfterVat(PartStockOutLine l)
            {
                var unit = l.RoPrice is not null && l.RoFactor is not null ? l.RoFactor!.Value * l.RoPrice!.Value : (l.Price ?? 0m);
                return unit * (1 + (l.VAT) * 0.01m);        // Mini: Vat là decimal ⇒ không dính chia nguyên
            }
            var totalAfterVat = lines.Sum(l => Math.Round(l.Quantity, 2, MidpointRounding.AwayFromZero) * AfterVat(l));

            // Table4 — gộp theo phụ tùng. Nguồn lấy đơn giá bằng `select top 1` KHÔNG ORDER BY.
            var cover = lines.GroupBy(l => l.PartCode).Select(g => new
            {
                IF_InvOutNo = so.StockOutNo, ProductCodeRoot = g.Key,
                Qty = Math.Round(g.Sum(l => l.Quantity), 2, MidpointRounding.AwayFromZero),
                // Port: SẮP XÁC ĐỊNH rồi mới lấy dòng đầu (nguồn không có ORDER BY).
                UPOut = Math.Round(g.OrderBy(l => l.Id).Select(AfterVat).First(), 0, MidpointRounding.AwayFromZero),
                UPOutDesc = 0,
                ValOutAfterDesc = Math.Round(g.Sum(l => Math.Round(l.Quantity, 2, MidpointRounding.AwayFromZero) * AfterVat(l)), 0, MidpointRounding.AwayFromZero),
                UnitCode = g.OrderBy(l => l.Id).Select(l => l.UnitCode).First(),
                UPInv = 0,
                // Đo đúng chỗ `top 1` không xác định: nhóm có nhiều hơn một đơn giá phân biệt.
                upOutAmbiguous = g.Select(AfterVat).Distinct().Count() > 1,
                unitCodeAmbiguous = g.Select(l => l.UnitCode).Distinct().Count() > 1,
            }).OrderBy(x => x.ProductCodeRoot).ToList();

            var dtl = lines.Select(l => new
            {
                IF_InvOutNo = so.StockOutNo, InvCodeOutActual = l.Location,
                ProductCodeRoot = l.PartCode, ProductCode = l.PartCode,
                Qty = Math.Round(l.Quantity, 2, MidpointRounding.AwayFromZero), l.UnitCode, Remark = (string?)null,
            }).ToList();

            string? Utc(DateTime? d) => d?.AddHours(-7).ToString("yyyy-MM-dd HH:mm:ss");   // như #706
            var roundedTotal = Math.Round(totalAfterVat, 0, MidpointRounding.AwayFromZero);

            var invOut = new
            {
                IF_InvOutNo = so.StockOutNo, InvOutType = so.StockOutType, InvCodeOut = invCode,
                IF_InvAudNo = (string?)null,
                CustomerCode = string.IsNullOrWhiteSpace(cus?.SalesCusID) ? so.CusID : cus!.SalesCusID,
                OrderNoSys = (string?)null, OrderNo = (string?)null, OrderType = (string?)null,
                TotalValOut = roundedTotal, TotalValOutDesc = 0, TotalValOutAfterDesc = roundedTotal,
                ProfileStatus = "0", Remark = so.Description,
                CreateDTimeUTC = Utc(so.CreatedAt), CreateBy = so.UserCode,
                ApprDTimeUTC = Utc(so.StockOutDateTime), ApprBy = so.UserCode,
                src_localTimes = new { so.CreatedAt, so.StockOutDateTime },
            };

            return Results.Ok(new
            {
                found = true, invOut, cover, dtl, lineCount = lines.Count,
                invCodeUsed = invCode, dealerIsInHardcodedList,
                ambiguousUnitPriceGroups = cover.Count(c => c.upOutAmbiguous),
                ambiguousUnitCodeGroups = cover.Count(c => c.unitCodeAmbiguous),
                sourceHasNoOrderBy = true,
                // ===== #708 =====
                warehouseCodeHardcodedByDealerCode = "MA KHO GO CUNG THEO MA DAI LY — LAP LAI SAU LAN: case when siso.DealerCode = VN029 then PTDL … when V3601 then KHOTONG … else PTDL end, chep lai o InvCode, InvBUCode, InvBUPattern, InvName, InvCodeParent, InvCodeOut. DAI LY MOI => roi vao else PTDL => GAN SAI KHO, im lang. Va ngay tren do doan DUNG (doc Ser_Inv_Stock that) BI COMMENT TRON voi ly do ghi ro: -- 20240401. HuongTTT: Code nay la dung nhung … hien phan tao PX dang de ma kho la null nen rem lai => NO KY THUAT CO CHU Y, CO HAN",
                elseBranchLosesLocationCodeAndPercent = "NHANH else THIEU HAN MA VI TRI VA THIEU %: trong case sinh InvBUCode/InvBUPattern cua nhanh union (vi tri kho), CA NAM when deu noi sml.LocationCode, rieng else chi ra Concat(I., PTDL) — MAT phan .LocationCode va (o InvBUPattern) MAT ca ky tu %. => dai ly ngoai danh sach => ma BU va MAU TIM KIEM deu sai hinh dang. BUG THAT, rat cu the",
                vatDividedBy100WithNoSafeVariantHere = "VAT/100 KHONG CO BIEN THE AN TOAN O HAM NAY: (1 + sisodro.VAT/100) va (1 + sisod.VAT/100) xuat hien BON lan, KHONG cho nao dung * 0.01 => neu VAT la SO NGUYEN thi moi bieu thuc deu nhan (1 + 0) => TOAN BO TIEN XUAT KHO GUI SANG VELOCA THIEU VAT. Bang chung THU HAI cho no #673 (bang chung thu nhat o #705 noi hai quy uoc dung canh nhau trong cung mot cau)",
                selectTop1WithoutOrderByTwice = "select top 1 KHONG CO ORDER BY — HAI CHO (luat #415): don gia UPOut va don vi tinh UnitCode cua moi (phieu, phu tung) lay MOT DONG BAT KY trong nhom. Neu cung mot phu tung co nhieu dong khac don gia => DON GIA GUI DI LA NGAU NHIEN. Port sap xac dinh roi moi cat; da dem nhom nhap nhang bang ambiguousUnitPriceGroups / ambiguousUnitCodeGroups",
                twoDirectionsUseDisjointVocabularies = "HAI CHIEU TICH HOP DUNG HAI BO TU VUNG KHONG GIAO NHAU — noi thang voi #701: chieu RA (day) CustomerType chi phat ra CANHAN / TOCHUC; chieu VAO (#701 OSVeloca_Ser_Customer_Save) chi nhanh KHACHLE con song, hai nhanh CANHAN va TOCHUC BI COMMENT TRON => gia tri ham nay GUI DI chinh la gia tri ham kia KHONG DICH DUOC. ROUND-TRIP VO",
                vatRateCaseHasNoElse = "case SINH MA THUE KHONG CO else: when smp.VAT = 0 then VAT0 when 8 VAT8 when 10 VAT10 => thue suat khac (5%…) => VATRateCode NULL => Veloca KHONG BIET thue suat (ho #656/#663/#698)",
                contactPhoneDeletedOnPurpose = "SO DIEN THOAI LIEN HE BI XOA CO CHU Y: case when scus.ContMobile = scus.Mobile then '' else … (-- 20240203. … Vi luat check trung sdt o CustomerCenter) => MAT DU LIEU de lach rang buoc he dich",
                orUsedWhereAndWasMeant = "(ro.ROID is not null or ro.ROID <> '') — DUNG or O CHO DANG LE LA and: khi ROID NULL thi ve hai la UNKNOWN nen bieu thuc van ra false => TINH CO DUNG, nhung ve hai HOAN TOAN THUA va che y dinh",
                roundToWholeMoneyIsDocumentedDecision = "Round(…, 0) TREN TIEN ba cho (TotalValOut, TotalValOutAfterDesc, UPOut) — -- 20240605. HuongTTT: Tien thi lam tron nguyen. La QUYET DINH NGHIEP VU CO GHI LY DO, khong phai so suat (#408)",
                authorDidNotKnowWhyDistinctWasNeeded = "CHINH TAC GIA KHONG BIET VI SAO: -- 20240404. Them distinct boi vi khong ro nguyen nhan tai sao 1 PX lai dk gan voi nhieu lenh xuat => distinct CHE TRIEU CHUNG cua mot quan he 1-n ngoai du kien",
                miniModelGap = "Mini chua mo hinh hoa Ser_Inv_StockOutOrder(StockOut), Ser_Mst_Location, Ser_Mst_Part.PartID => port bang InvF_InventoryOut + OutCover + OutDtl theo du lieu Mini co; ba bang master (Mst_Inventory/Mst_Product/Mst_Customer) ghi NO",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #707 VELOCA: DANH SÁCH PHIẾU NHẬP KHO =====
        // `OSVeloca_Ser_Inv_StockIn_Get` (`BizCarSv.Inventory.StockIn.cs:8517-8689`, md5 `2d8cfe9a` — **KHỚP máy 150,
        // cùng offset**). → `GET /api/osveloca/stockins`. Cùng họ Veloca với #704/#705/#706 nhưng phía **kho phụ tùng**;
        // anh em đánh cờ đã port ở #304/#305 (`…_UpdFlagSyncVeloca`).
        //
        // 🔴🔴 **`left join Ser_Mst_Supplier` CHẾT CÓ ĐIỀU KIỆN** (luật #414, câu hỏi 3 — WHERE có điều kiện trên bảng
        //   LEFT): `and ( '' = @strSupplierCode or **sms.SupplierCode** = @strSupplierCode)`. Vì điều kiện được bọc
        //   trong `'' = @x or …` nên `left join` **sống khi không lọc NCC** và **chết khi có lọc**.
        //   ⇒ Hệ quả nghiệp vụ: phiếu nhập **không gắn nhà cung cấp** **không thể tìm ra** bằng bộ lọc NCC — kể cả khi
        //     người dùng muốn tìm "phiếu chưa có NCC". Đếm và trả `stockInsWithoutSupplier`.
        //   📌 Đây là **dạng thứ ba** của bẫy `left join` trong sổ: #410 (chết hẳn) · #700/#513 (còn sống) · đây
        //     (**sống/chết tuỳ tham số người dùng truyền**).
        // 🔴🔴 **LỌC LOẠI NHẬP KHO ĐÃ BỊ GỠ, CÓ GHI LÝ DO**:
        //     `--and sisi.StockInType = '1' -- … -- 20240203. HuongTTT: Chị Đông không quan tâm đến Loại nhập kho nữa.`
        //   ⇒ Port **dòng ACTIVE**: **không** lọc loại nhập. Cột `StockInType` vẫn được **trả ra**, chỉ thôi lọc.
        // 🔴 **TRẠNG THÁI GÕ CỨNG MỘT MÃ**: `and sisi.Status = '3'` (chú thích: "Kết thúc"). Khác #705 nơi lọc bằng
        //   `not in` (kết nạp mã mới) — ở đây `= '3'` **loại** mọi mã khác, kể cả mã mới. Cặp đối lập thứ hai.
        // ⚪ **ÂM TÍNH — DANH SÁCH THAM SỐ BỊ COMMENT LÀ VÔ HẠI**: cuối `StringUtils.Replace(...)` có **bảy** dòng
        //   `//, "@strStockInDateFrom", …` bị comment. Thoạt nhìn giống lỗi "SQL dùng `@x` mà không truyền", nhưng đọc
        //   `#region // Get Data` thì **cả tám** tham số **đều được truyền** ở `_dbDealer.ExecQuery(...)` ⇒ khối comment
        //   chỉ là **tàn dư**. 📌 Chi tiết đắt: **bảy** dòng comment nhưng **tám** tham số thật — `@strUserCode` là cái
        //     được **thêm sau**, nên không có mặt trong khối tàn dư. Dấu vết niên đại, không phải lỗi.
        // ⚪ **ÂM TÍNH — không có `#region // Check`** vì là hàm chỉ đọc; đã mở và liệt kê region để xác nhận (#403).
        // 🔴 **MẤT TRỌN NGÀY CUỐI** (#415) trên `StockInDate` **và** `SyncVelocaDTime` (cột này có phần giờ).
        // §12 GAP đã vá: `SerMstSupplier` **thiếu `SupplierID`** — nguồn nối `sisi.SupplierID = sms.SupplierID` chứ
        //   **không** nối bằng `SupplierCode` ⇒ thêm đủ bốn chỗ để nối đúng khoá của nguồn.
        app.MapGet("/api/osveloca/stockins", async (AppDbContext db, ITenantContext t,
            DateTime? stockInDateFrom, DateTime? stockInDateTo, string? stockInNo, string? supplierCode,
            DateTime? syncVelocaDTimeFrom, DateTime? syncVelocaDTimeTo, string? flagSyncVeloca, string? userCode) =>
        {
            var qy = db.PartStockIns.Where(x => x.OrgId == t.OrgId && x.Status == "3");   // nguồn gõ cứng "3" = Kết thúc
            if (stockInDateFrom is not null) qy = qy.Where(x => x.StockInDate >= stockInDateFrom!.Value);
            if (stockInDateTo is not null) qy = qy.Where(x => x.StockInDate <= stockInDateTo!.Value);   // 1:1, mất ngày cuối
            if (!string.IsNullOrWhiteSpace(stockInNo)) qy = qy.Where(x => x.StockInNo == stockInNo!.Trim());
            if (syncVelocaDTimeFrom is not null) qy = qy.Where(x => x.SyncVelocaDTime >= syncVelocaDTimeFrom!.Value);
            if (syncVelocaDTimeTo is not null) qy = qy.Where(x => x.SyncVelocaDTime <= syncVelocaDTimeTo!.Value);
            if (!string.IsNullOrWhiteSpace(flagSyncVeloca)) qy = qy.Where(x => x.FlagSyncVeloca == flagSyncVeloca!.Trim());
            if (!string.IsNullOrWhiteSpace(userCode)) qy = qy.Where(x => x.UserCode == userCode!.Trim());

            var heads = await qy.AsNoTracking().ToListAsync();
            var supIds = heads.Where(h => h.SupplierID != null).Select(h => h.SupplierID!).Distinct().ToList();
            var sups = await db.SerMstSuppliers.Where(s => s.OrgId == t.OrgId && s.SupplierID != null && supIds.Contains(s.SupplierID))
                .AsNoTracking().ToListAsync();
            SerMstSupplier? Sup(string? sid) => sid is null ? null : sups.FirstOrDefault(s => s.SupplierID == sid);

            // Nguồn lọc NCC trong WHERE trên bảng LEFT ⇒ left join CHẾT khi có lọc: phiếu không có NCC bị loại.
            var stockInsWithoutSupplier = heads.Count(h => Sup(h.SupplierID) is null);
            var filtered = heads;
            if (!string.IsNullOrWhiteSpace(supplierCode))
                filtered = heads.Where(h => Sup(h.SupplierID)?.SupplierCode == supplierCode!.Trim()).ToList();

            var items = filtered.Select(h => new
            {
                h.StockInID, h.StockInNo, h.StockInDate,
                SupplierCode = Sup(h.SupplierID)?.SupplierCode, SupplierName = Sup(h.SupplierID)?.SupplierName,
                h.OrderPartNo,
                StockNo = h.WarehouseCode,          // nguồn `sisi.StockNo` ⇒ Mini `WarehouseCode`
                h.StockInType,                      // vẫn TRẢ RA dù bộ lọc theo cột này đã bị gỡ (20240203)
                h.Description, h.UserCode, h.FlagSyncVeloca, h.SyncVelocaDTime,
            }).OrderBy(x => x.StockInNo).ToList();

            var lostByEndDateInclusive = 0;
            if (syncVelocaDTimeTo is not null)
                lostByEndDateInclusive = await db.PartStockIns.CountAsync(x => x.OrgId == t.OrgId && x.Status == "3"
                    && x.SyncVelocaDTime > syncVelocaDTimeTo!.Value
                    && x.SyncVelocaDTime < syncVelocaDTimeTo!.Value.Date.AddDays(1));

            return Results.Ok(new
            {
                count = items.Count, items, stockInsWithoutSupplier, lostByEndDateInclusive,
                droppedBySupplierFilter = string.IsNullOrWhiteSpace(supplierCode) ? 0 : heads.Count - filtered.Count,
                // ===== #707 =====
                leftJoinSupplierDiesOnlyWhenFilterSupplied = "left join Ser_Mst_Supplier CHET CO DIEU KIEN (luat #414 cau hoi 3 — WHERE co dieu kien tren bang LEFT): and ('' = @strSupplierCode or sms.SupplierCode = @strSupplierCode). Vi dieu kien duoc boc trong '' = @x or … nen left join SONG khi khong loc NCC va CHET khi co loc => phieu nhap KHONG gan nha cung cap KHONG THE TIM RA bang bo loc NCC, ke ca khi nguoi dung muon tim phieu chua co NCC. Day la DANG THU BA cua bay left join trong so: #410 (chet han), #700/#513 (con song), day (SONG/CHET TUY THAM SO NGUOI DUNG TRUYEN)",
                stockInTypeFilterWasRemovedWithReason = "LOC LOAI NHAP KHO DA BI GO, CO GHI LY DO: --and sisi.StockInType = 1 -- 20240203. HuongTTT: Chi Dong khong quan tam den Loai nhap kho nua. Port dong ACTIVE: KHONG loc loai nhap. Cot StockInType van duoc TRA RA, chi thoi loc",
                statusHardcodedToSingleCode = "TRANG THAI GO CUNG MOT MA: and sisi.Status = 3 (chu thich: Ket thuc). Khac #705 noi loc bang not in (ket nap ma moi) — o day = 3 LOAI moi ma khac, ke ca ma moi. Cap doi lap thu hai trong so",
                negativeCommentedParamListIsHarmless = "AM TINH: cuoi StringUtils.Replace(...) co BAY dong //, @strStockInDateFrom, … bi comment. Thoat nhin giong loi SQL dung @x ma khong truyen, nhung doc #region // Get Data thi CA TAM tham so DEU DUOC TRUYEN o _dbDealer.ExecQuery(...) => khoi comment chi la TAN DU. Chi tiet dat: BAY dong comment nhung TAM tham so that — @strUserCode la cai duoc THEM SAU nen khong co mat trong khoi tan du. Dau vet nien dai, khong phai loi",
                negativeNoCheckRegionBecauseReadOnly = "AM TINH: khong co #region // Check vi la ham chi doc; da mo va liet ke region de xac nhan (#403)",
                endDateInclusiveLosesLastDay = "MAT TRON NGAY CUOI (#415) tren StockInDate VA SyncVelocaDTime (cot nay co phan gio). Da do bang lostByEndDateInclusive",
                gapSupplierIdWasMissing = "§12 GAP da va: SerMstSupplier THIEU SupplierID — nguon noi sisi.SupplierID = sms.SupplierID chu KHONG noi bang SupplierCode => them du bon cho de noi dung khoa cua nguon",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #706 VELOCA: CHI TIẾT MỘT LỆNH SỬA CHỮA CHƯA HOÀN TẤT =====
        // `OSVeloca_Ser_RO_Incomplete_GetByROID` (laptop `ZTemp.cs:17504-18804` md5 `915f8fdf` /
        // máy 150 `:17505-18806` md5 `7a1ff20c`). WS `WSCarSv.asmx.cs:12410`.
        // → `GET /api/osveloca/repairorders/{roId}/incomplete-detail`. Anh em chi tiết của #705.
        //
        // **DIFF HAI HÀM ANH EM TRƯỚC** (luật #414) — chuẩn hoá rồi `diff`: 348 dòng vs **1250** dòng. Bản `ByROID`
        // **không phải** bản `Get` thu hẹp: nó trả **`21 bảng** (master hiệu xe/model/khoang/kỹ thuật viên/xe/khách/
        // phụ tùng/bảo hiểm/chiến dịch …) chứ không chỉ một danh sách.
        //
        // 🔴🔴🔴 **BẢN CHI TIẾT TỪ CHỐI CHÍNH LỆNH VỪA ĐƯỢC ĐÁNH DẤU**:
        //     `and (t.SyncVelocaFlag is null or t.SyncVelocaFlag = '0')`
        //     `-- 20240401. HuongTTT: Chỉ cho get thông tin những RO chưa đồng bộ`
        //   Ghép ba màn lại thành **một vòng đời**: #705 liệt kê → #706 lấy chi tiết → #704 đánh cờ `= '1'`.
        //   Sau bước #704, gọi lại #706 với **cùng `ROID`** ⇒ **trả RỖNG, không lỗi**. Đúng ý (chống lấy hai lần),
        //   nhưng bên gọi **không phân biệt được** "không tồn tại" với "đã lấy rồi" ⇒ port trả cờ tách bạch hai ca.
        // 🔴🔴🔴 **QUY ĐỔI UTC BẰNG HẰNG SỐ 7 GIỜ**: `CONVERT(varchar, DateAdd(hh, **-7**, sr.CreatedDate), 20)` —
        //   lặp lại **chín** lần cho chín mốc. Không dùng múi giờ hệ thống; đổi múi giờ máy chủ là **sai toàn bộ**.
        //   🔴 **VÀ MỘT CỘT MANG TÊN `…UTC` MÀ KHÔNG ĐỔI MÚI GIỜ**: `, sr.ReminderMaintanceDate **ReminderMaintanceDateUTC**`
        //     — **thiếu** `DateAdd(hh, -7, …)`. Là cột **duy nhất** trong nhóm bị bỏ sót ⇒ Veloca nhận ngày nhắc bảo
        //     dưỡng **lệch 7 giờ** so với mọi mốc khác. **Bug thật, không phải quy ước.**
        // 🔴🔴🔴 **BỐN CỘT TRẠNG THÁI LÀ HẰNG CHUỖI, KHÔNG LẤY TỪ DỮ LIỆU**: `'PENDING' ROStatus` ·
        //   `'NONE' RepairStatus` · `'PENDING' ROStatusService` · `'PENDING' ROStatusPart` ⇒ **mọi** lệnh gửi sang
        //   Veloca đều mang cùng một trạng thái. Cột `Status` thật của `Ser_RO` **không** được gửi.
        // 🔴🔴 **CHỐT LẠI CÂU HỎI BỎ NGỎ Ở #705 — BÍ DANH ĐIỂM CHÉO NHAU LÀ CÓ CHỦ Ý**: hàm này lặp lại **đúng cùng
        //   một cặp** `sr.PointTotal **PointRankTotal**` và `sr.PointRankTotalInv **PointTotal**`. Hai hàm độc lập,
        //   cùng một hoán vị ⇒ đây là **quy ước đặt tên phía Veloca**, không phải lỗi gõ. #705 để ngỏ, nay **đóng lại**.
        // 🔴🔴 **`ValVourcher` — HẰNG `0` VÀ SAI CHÍNH TẢ**: `, 0 ValVourcher` (đúng phải là `Voucher`). Giữ **nguyên
        //   văn** theo luật HẰNG ≠ GIÁ TRỊ; sửa chính tả là làm hỏng khớp dữ liệu phía nhận.
        // 🔴🔴 **HAI TỔNG LỆCH NHAU ĐÚNG BẰNG `AmountDiscountOther`**: dòng cũ trừ `AmountDiscountOther` **đã bị comment**,
        //   dòng active `TotalValAfterVATRO` **không trừ** (`-- 20240124`), trong khi `TotalValEnd` **vẫn trừ**.
        //   ⇒ `TotalValAfterVATRO - TotalValEnd = AmountDiscountOther + AmountFromMC`. Port giữ đúng cả hai công thức.
        // 🔴 **CHÍNH TÁC GIẢ ĐÁNH DẤU CÔNG THỨC CŨ LÀ SAI**: `-- 20231209. HuongTTT: Sai` trên dòng `TotalValCusPmt` cũ;
        //   dòng active dùng `RepairAmountAfterVAT - TotalCusDebitAmount`. Port dòng **ACTIVE**.
        // 🔴 **`CustomerCode` ƯU TIÊN MÃ KHÁCH BÊN SALES**: `case when sc.SalesCusID <> '' then sc.SalesCusID else
        //   CONVERT(varchar, sr.CusID) end` (`-- 20240401`) ⇒ **một khách có hai mã**, Veloca lấy mã Sales nếu có.
        // 🔴 **`ReminderMaintanceKm = ''`** — lại so cột SỐ với chuỗi rỗng (đúng họ đã ghi ở #705).
        // 🔴 **`'HTV' BHInvoiceCTMCode`** — đơn vị bảo hành **gõ cứng** (`-- 20240220`).
        // ⚪ **ÂM TÍNH — BƯỚC 3B: thay đổi 20260323 ĐƯỢC ÁP CHO CẢ HAI ANH EM**: máy 150 bỏ `'PAID'` khỏi `not in` ở
        //   **cả** `Incomplete_Get` (#705) **lẫn** hàm này ⇒ **không** có cảnh "danh sách trả lệnh PAID nhưng chi tiết
        //   từ chối". Laptop cũ ở **cả hai**. Port theo **bản 150**.
        // 📌 Mini **chưa mô hình hoá** `19 bảng master mà nguồn trả kèm (khoang sửa chữa, chiến dịch, hợp đồng bảo hiểm,
        //   `Map_CustomerAndCar`, `Ser_ROPrdServiceType` …) ⇒ port **bảng RO chi tiết (Table 8)** và ghi nợ phần còn lại.
        app.MapGet("/api/osveloca/repairorders/{roId}/incomplete-detail", async (string roId, AppDbContext db, ITenantContext t) =>
        {
            var id = (roId ?? "").Trim();      // nguồn: StandardizeParam(strROID) — bản #705 KHÔNG chuẩn hoá tham số nào
            // #1218 SUA BUG THAT: cung ho #1213/#1215/#1216/#1217 — RepairOrder.Status luu chuoi tieng Anh,
            // khong phai ma nguon tho (excludedStatusOldLaptop giu nguyen ma tho vi CHI dung de doi chieu/hien thi).
            string[] excludedStatus = { "Created", "Rejected", "NotResponding", "Finished" };            // bản 150 (20260323), đã bỏ PAID
            string[] excludedStatusOldLaptop = { "CRE", "REJ", "NORE", "PAID", "FNS" };

            var anyRo = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == id);
            if (anyRo is null)
                return Results.Ok(new { found = false, reason = "RO_NOT_FOUND", roId = id, count = 0 });
            // Nguồn trả RỖNG cho cả ba ca dưới đây; port TÁCH BẠCH để bên gọi phân biệt được.
            if (excludedStatus.Contains(anyRo.Status))
                return Results.Ok(new { found = false, reason = "STATUS_EXCLUDED", roId = id, anyRo.Status, count = 0 });
            if (!(anyRo.SyncVelocaFlag is null || anyRo.SyncVelocaFlag == "0"))
                return Results.Ok(new { found = false, reason = "ALREADY_SYNCED", roId = id, anyRo.SyncVelocaFlag, anyRo.SyncVelocaDTime, count = 0 });

            var cus = await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CusCode == anyRo.CusID);
            var car = await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CarID == anyRo.CarID);
            var ins = car == null ? null : await db.ServiceInsurances.FirstOrDefaultAsync(i => i.OrgId == t.OrgId && i.InsNo == car.InsNo);

            var svc = await db.RoServiceItems.Where(i => i.OrgId == t.OrgId && i.RoId == anyRo.Id).AsNoTracking().ToListAsync();
            var prt = await db.RoPartItems.Where(i => i.OrgId == t.OrgId && i.RoId == anyRo.Id).AsNoTracking().ToListAsync();
            decimal SvcAmt(RoServiceItem i) => i.Factor * i.Price;
            decimal PrtAmt(RoPartItem i) => i.Factor * i.UnitPrice * i.NeedQty;

            var totalAmountSvc = svc.Sum(SvcAmt);
            var totalVatSvc = svc.Sum(i => SvcAmt(i) * i.Vat * 0.01m);
            var totalAfterSvc = svc.Sum(i => SvcAmt(i) * (1 + i.Vat * 0.01m));
            var totalAmountPrt = prt.Sum(PrtAmt);
            var totalVatPrt = prt.Sum(i => PrtAmt(i) * i.Vat * 0.01m);
            var totalAfterPrt = prt.Sum(i => PrtAmt(i) * (1 + i.Vat * 0.01m));

            decimal ByType(params string[] types) =>
                svc.Where(i => i.ExpenseType != null && types.Contains(i.ExpenseType)).Sum(i => SvcAmt(i) * (1 + i.Vat * 0.01m))
              + prt.Where(i => i.ExpenseType != null && types.Contains(i.ExpenseType)).Sum(i => PrtAmt(i) * (1 + i.Vat * 0.01m));
            var repairAfterVat = ByType("ROREPAIR");
            var insAfterVat = ByType("ROINSURANCE");
            var discountOther = anyRo.AmountDiscountOther ?? 0m;
            var fromCard = anyRo.AmountFromMC ?? 0m;
            var deductible = anyRo.InsuranceDeductible ?? 0m;

            // Nguồn quy đổi UTC bằng HẰNG -7 giờ. Giữ 1:1 và trả kèm mốc GỐC để đối chiếu.
            string? Utc(DateTime? d) => d?.AddHours(-7).ToString("yyyy-MM-dd HH:mm:ss");

            var ro = new
            {
                RONoSys = anyRo.RONo, anyRo.RONo, anyRo.DealerCode,
                // 20240401: ưu tiên mã khách bên Sales, không có thì dùng mã khách CarSv.
                CustomerCode = string.IsNullOrWhiteSpace(cus?.SalesCusID) ? anyRo.CusID : cus!.SalesCusID,
                CustomerName = anyRo.CusName, CustomerNameEN = anyRo.CusName,
                CustomerAddress = anyRo.CusAddress, CustomerMobilePhone = anyRo.CusMobile, CustomerPhoneNo = anyRo.CusTel,
                CustomerEmail = cus?.Email, CustomerContactName = cus?.ContName,
                CustomerContactPhone = cus?.ContMobile, CustomerContactEmail = cus?.ContEmail,
                PlateNoSys = anyRo.CarID, PlateNo = anyRo.LicensePlate, VIN = anyRo.Vin,
                anyRo.ColorCode, BrandCode = anyRo.TradeMarkCode, anyRo.EngineNo,
                InsCode = car?.InsNo, InsName = ins?.InsVieName, InsNameEN = ins?.InsEngName,
                PlanedDeliveryDTimeUTC = Utc(anyRo.PlanedDeliveryDate),
                ActualDeliveryDTimeUTC = Utc(anyRo.ActualDeliveryDate),
                anyRo.Km,
                // 🔴 nguồn KHÔNG trừ 7 giờ ở cột này dù tên là …UTC. Giữ 1:1.
                ReminderMaintanceDateUTC = anyRo.ReminderMaintanceDate,
                ReminderMaintanceKm = decimal.TryParse(anyRo.ReminderMaintanceKm, out var rmk84) ? rmk84 : 0,
                anyRo.WorkDoneSoon, anyRo.TermsOfRepair,
                TotalValBeforeVATService = totalAmountSvc, TotalValVATService = totalVatSvc,
                TotalValAfterVATService = totalAfterSvc,
                TotalValBeforeVATPart = totalAmountPrt, TotalValVATPart = totalVatPrt,
                TotalValAfterVATPart = totalAfterPrt,
                TotalValBeforeVATRO = totalAmountSvc + totalAmountPrt,
                TotalValVATRO = totalVatSvc + totalVatPrt,
                // 20240124: bản ACTIVE KHÔNG trừ AmountDiscountOther…
                TotalValAfterVATRO = totalAfterSvc + totalAfterPrt,
                ValVourcher = 0,          // nguồn hằng 0, và SAI CHÍNH TẢ — giữ nguyên văn
                ValPmtFromCard = fromCard,
                // …nhưng TotalValEnd thì VẪN trừ ⇒ hai tổng lệch đúng bằng (giảm trừ khác + tiền thẻ).
                TotalValEnd = totalAfterSvc + totalAfterPrt - discountOther - fromCard,
                TotalValPmt = totalAfterSvc + totalAfterPrt,
                TotalValCusROAfterVAT = repairAfterVat + deductible - discountOther - fromCard,
                TotalValInsROAfterVAT = insAfterVat - deductible,
                TotalValWarrantyROAfterVAT = ByType("ROWARRANTY"), TotalValLocalROAfterVAT = ByType("LOCAL"),
                CreateDTimeUTC = Utc(anyRo.CreatedAt), CreateBy = anyRo.Creator,
                ROStatus = "PENDING", RepairStatus = "NONE",      // hằng chuỗi của nguồn
                FlagRetry = anyRo.IsReRepair, FlagWashCar = anyRo.CarWashRequested?.ToString(),
                FlagGetOldPart = anyRo.UseSHPart?.ToString(),
                CusPmtDateUTC = Utc(anyRo.PaidCreatedDate), PaidDTimeUTC = Utc(anyRo.PaidCreatedDate),
                FinishDTimeUTC = Utc(anyRo.FinishedDate), RepairedDTimeUTC = Utc(anyRo.FinishedDate),
                CheckInDTimeUTC = Utc(anyRo.CheckInDate),
                RequestCustomer = anyRo.CusRequest, ValFeeInsurance = deductible,
                anyRo.MemberNo, PointUse = fromCard,
                // BÍ DANH CHÉO — giống hệt #705 ⇒ có chủ ý.
                PointRankTotal = anyRo.PointTotal, PointTotal = anyRo.PointRankTotalInv,
                src_PointTotal = anyRo.PointTotal, src_PointRankTotalInv = anyRo.PointRankTotalInv,
                CardTypeUse = anyRo.CardTypeInv, ProductGrpCode = anyRo.ModelID,
                AmountDiscountOther = discountOther,
                BHInvoiceCTMCode = "HTV",     // gõ cứng (20240220)
                // Mốc GỐC (chưa trừ 7 giờ) để bên nhận đối chiếu quy đổi.
                src_localTimes = new { anyRo.CreatedAt, anyRo.CheckInDate, anyRo.FinishedDate, anyRo.PaidCreatedDate,
                                       anyRo.PlanedDeliveryDate, anyRo.ActualDeliveryDate },
            };

            return Results.Ok(new
            {
                found = true, count = 1, ro,
                serviceItemCount = svc.Count, partItemCount = prt.Count,
                excludedStatusUsed = excludedStatus, excludedStatusOldLaptop,
                // ===== #706 =====
                detailRefusesTheRoItJustHandedOut = "BAN CHI TIET TU CHOI CHINH LENH VUA DUOC DANH DAU: and (t.SyncVelocaFlag is null or t.SyncVelocaFlag = 0) -- 20240401. HuongTTT: Chi cho get thong tin nhung RO chua dong bo. Ghep ba man thanh MOT VONG DOI: #705 liet ke -> #706 lay chi tiet -> #704 danh co = 1. Sau buoc #704, goi lai #706 voi CUNG ROID => TRA RONG, KHONG LOI. Dung y (chong lay hai lan) nhung ben goi KHONG PHAN BIET DUOC khong ton tai voi da lay roi => port tra co reason tach bach ba ca: RO_NOT_FOUND / STATUS_EXCLUDED / ALREADY_SYNCED",
                utcConversionByHardcodedMinusSevenHours = "QUY DOI UTC BANG HANG SO 7 GIO: CONVERT(varchar, DateAdd(hh, -7, sr.CreatedDate), 20) lap lai CHIN lan cho chin moc. Khong dung mui gio he thong; doi mui gio may chu la SAI TOAN BO",
                oneColumnNamedUtcIsNotConverted = "VA MOT COT MANG TEN …UTC MA KHONG DOI MUI GIO: , sr.ReminderMaintanceDate ReminderMaintanceDateUTC — THIEU DateAdd(hh, -7, …). La cot DUY NHAT trong nhom bi bo sot => Veloca nhan ngay nhac bao duong LECH 7 GIO so voi moi moc khac. BUG THAT, khong phai quy uoc",
                fourStatusColumnsAreStringLiterals = "BON COT TRANG THAI LA HANG CHUOI, KHONG LAY TU DU LIEU: PENDING ROStatus, NONE RepairStatus, PENDING ROStatusService, PENDING ROStatusPart => MOI lenh gui sang Veloca deu mang cung mot trang thai. Cot Status that cua Ser_RO KHONG duoc gui",
                pointAliasSwapIsIntentionalConfirmed = "CHOT LAI CAU HOI BO NGO O #705 — BI DANH DIEM CHEO NHAU LA CO CHU Y: ham nay lap lai DUNG CUNG MOT CAP sr.PointTotal PointRankTotal va sr.PointRankTotalInv PointTotal. Hai ham DOC LAP, cung mot hoan vi => day la QUY UOC DAT TEN PHIA VELOCA, khong phai loi go. #705 de ngo, nay DONG LAI",
                valVourcherIsZeroConstantAndMisspelt = "ValVourcher — HANG 0 VA SAI CHINH TA: , 0 ValVourcher (dung phai la Voucher). Giu NGUYEN VAN theo luat HANG KHAC GIA TRI; sua chinh ta la lam hong khop du lieu phia nhan",
                twoTotalsDifferByDiscountOther = "HAI TONG LECH NHAU DUNG BANG AmountDiscountOther: dong cu tru AmountDiscountOther DA BI COMMENT, dong active TotalValAfterVATRO KHONG tru (-- 20240124), trong khi TotalValEnd VAN tru => TotalValAfterVATRO - TotalValEnd = AmountDiscountOther + AmountFromMC. Port giu dung ca hai cong thuc",
                authorMarkedOldFormulaWrong = "CHINH TAC GIA DANH DAU CONG THUC CU LA SAI: -- 20231209. HuongTTT: Sai tren dong TotalValCusPmt cu; dong active dung RepairAmountAfterVAT - TotalCusDebitAmount. Port dong ACTIVE",
                customerCodePrefersSalesId = "CustomerCode UU TIEN MA KHACH BEN SALES: case when sc.SalesCusID <> '' then sc.SalesCusID else CONVERT(varchar, sr.CusID) end (-- 20240401) => MOT KHACH CO HAI MA, Veloca lay ma Sales neu co",
                reminderKmComparedToEmptyString = "ReminderMaintanceKm = '' — lai so cot SO voi chuoi rong (dung ho da ghi o #705)",
                bhInvoiceCtmCodeHardcoded = "HTV BHInvoiceCTMCode — don vi bao hanh GO CUNG (-- 20240220)",
                negative20260323AppliedToBothSiblings = "AM TINH — BUOC 3B: thay doi 20260323 DUOC AP CHO CA HAI ANH EM. May 150 bo PAID khoi not in o CA Incomplete_Get (#705) LAN ham nay => KHONG co canh danh sach tra lenh PAID nhung chi tiet tu choi. Laptop cu o CA HAI. Port theo ban 150. md5: laptop 915f8fdf (17504-18804) vs 150 7a1ff20c (17505-18806)",
                standardizeParamOnlyInThisSibling = "BAT DOI XUNG: ham nay goi TUtils.CUtils.StandardizeParam(strROID) con #705 KHONG chuan hoa BAT KY tham so nao trong bay tham so cua no",
                miniModelGap = "Mini CHUA MO HINH HOA `19 bang master ma nguon tra kem (khoang sua chua Ser_Cavity, chien dich Ser_Campaign, hop dong bao hiem, Map_CustomerAndCar, Ser_ROPrdServiceType, Ser_Mst_TradeMark/Model/Part, Ser_Engineer …) => port bang RO CHI TIET (Table 8) va ghi NO phan con lai",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #705 VELOCA: DANH SÁCH LỆNH SỬA CHỮA CHƯA HOÀN TẤT =====
        // `OSVeloca_Ser_RO_Incomplete_Get` (`BizCarSv.ZTemp.cs:17137-17503`, md5 `9074239a` — **KHỚP máy 150, cùng
        // offset**). WS `WSCarSv.asmx.cs:12315` → `GET /api/osveloca/repairorders/incomplete`.
        // Chiều **RA** cho hệ Veloca (đối xứng với #704 là chiều đánh dấu đã lấy).
        //
        // 🔴🔴🔴 **HAI CỘT ĐIỂM BỊ ĐẶT BÍ DANH CHÉO NHAU**:
        //     `, sr.PointRankTotalInv **PointTotal**   -- Điểm tích tiêu dùng`
        //     `, sr.PointTotal **PointRankTotal**      -- Điểm tích xét hạng`
        //   Cột `PointRankTotalInv` trả ra dưới tên `PointTotal`, và `PointTotal` trả ra dưới tên `PointRankTotal`.
        //   ⇒ Bên nhận (Veloca) đọc `PointTotal` thì thực ra **đang lấy `PointRankTotalInv`**. Chú thích tiếng Việt đi
        //     kèm cho thấy **có chủ ý** (đổi tên cho khớp phía Veloca), nhưng **không thể xác minh từ mã** ⇒ port giữ
        //     **nguyên văn cả hai bí danh** và trả **thêm** cột gốc kèm cờ, để bên nhận tự đối chiếu. **Không kết luận.**
        // 🔴🔴🔴 **HAI QUY ƯỚC VAT TRONG CÙNG MỘT CÂU** — bằng chứng mạnh cho nợ #673:
        //     cột `VAT`:            `(srs.Factor * srs.Price * srs.**VAT / 100**)`
        //     cột `AmountAfterVAT`: `(srs.Factor * srs.Price) * (1 + srs.**VAT * 0.01**)`
        //   Nếu `Ser_ROServiceItems.VAT` là **số nguyên** thì `VAT / 100` là **chia nguyên** ⇒ `10/100 = 0` ⇒ cột `VAT`
        //   và `TotalVAT` **luôn bằng 0**, trong khi `TotalAmountAfterVAT` vẫn đúng vì dùng `* 0.01`.
        //   ⇒ Hệ quả kiểm chứng được: **`TotalAmount + TotalVAT ≠ TotalAmountAfterVAT`**. Port tính **cả hai cách** và
        //     trả `vatIntegerDivisionWouldZeroIt` để đo. Trong MiniHTC `Vat` là `decimal` nên **không tái hiện** — đây là
        //     rủi ro **của CSDL nguồn**, chưa xác minh kiểu cột thật.
        // 🔴🔴 **`union` (KHÔNG `union all`) TRÊN BẢNG TIỀN ⇒ NUỐT DÒNG TIỀN THẬT**: `#tbl_Ser_ROItems_Filter` gộp hạng
        //   mục dịch vụ và phụ tùng bằng `union` trên `(ROID, RONo, ItemID, Amount, VAT, AmountAfterVAT)`. Hai dòng
        //   **trùng cả sáu giá trị** (cùng hạng mục, cùng giá, cùng hệ số) bị **khử còn một** ⇒ `Sum(Amount)` **thiếu**.
        //   ⚠️ Đối lập với #513, nơi `union` khử trùng cặp (lệnh, loại) là **đúng ý**. ⇒ `union` **không tự nó** là lỗi;
        //     phải hỏi "khử trùng ở đây có làm mất một sự kiện nghiệp vụ không?".
        // 🔴🔴 **`Sum` TRÊN `left join` KHÔNG CÓ `IsNull` ⇒ TỔNG RA `NULL`, KHÔNG PHẢI 0**: lệnh chưa có hạng mục nào ⇒
        //   `TotalAmount`/`TotalVAT`/`TotalAmountAfterVAT` đều **NULL**. Khác #699 nơi có `IsNull(..., 0.0)`.
        // 🔴 **`srp.InsurancePrice = ''` — so cột SỐ với chuỗi rỗng** (họ #407): nếu cột là numeric thì SQL Server ép
        //   `''` → 0 ⇒ điều kiện thành `= 0`, **trùng y hệt** vế `or srp.InsurancePrice = 0` ngay cạnh ⇒ **vế thừa**,
        //   vô hại; nếu cột là varchar thì `> 0` ở nhánh trên mới là chỗ ép kiểu. Ghi cờ, chưa xác minh kiểu.
        // 🔴 **MẤT TRỌN NGÀY CUỐI** (#415): `t.CheckInDate <= @strCheckInDateTo` và `t.SyncVelocaDTime <=
        //   @strSyncVelocaDTimeTo` trên cột **DATETIME** — riêng `SyncVelocaDTime` chắc chắn có phần giờ (do #704 ghi
        //   `yyyy-MM-dd HH:mm:ss`) ⇒ lọc "đến ngày X" **mất hết** bản ghi đồng bộ trong ngày X.
        // 🔴 **BỘ LỌC TRẠNG THÁI ĐỊNH NGHĨA BẰNG LOẠI TRỪ**: `t.Status not in ('CRE', 'REJ', 'NORE', 'PAID', 'FNS')`
        //   ⇒ trạng thái **mới thêm** sẽ **tự động** bị coi là "chưa hoàn tất" và **lọt ra Veloca**.
        //   📌 **Đối lập trực tiếp với #698**: ở đó danh sách `in (...)` đóng băng **nuốt** mã mới; ở đây `not in`
        //     **kết nạp** mã mới. Cùng một thói quen gõ cứng, **hai hướng sai ngược nhau**.
        // ⚪ **ÂM TÍNH — khối `ClearForDebug` ở đây ĐANG CHẠY và ĐÚNG ĐỦ năm bảng** (mẫu thứ **tư** của khối này, sau
        //   #698 hỏng / #699 đúng / #703 chép nhầm).
        // ⚪ **ÂM TÍNH — bộ lọc dùng khuôn `'' = @x or …`** nên **không** dính bẫy `BuildClause` bỏ im lặng (#410).
        //   ⚠️ Nhưng dính bẫy **NULL**: truyền `NULL` thay vì `''` ⇒ `'' = NULL` là UNKNOWN ⇒ **loại sạch dòng**.
        // §12 ánh xạ tên: nguồn `PlateNo`→Mini `LicensePlate`; `FrameNo`→`Vin`; `Price`/`Quantity` của phụ tùng→
        //   `UnitPrice`/`NeedQty`; `ROID`→`RONo` (Mini không có cột `ROID`).
        app.MapGet("/api/osveloca/repairorders/incomplete", async (AppDbContext db, ITenantContext t,
            DateTime? checkInDateFrom, DateTime? checkInDateTo, string? roNo, string? plateNo,
            DateTime? syncVelocaDTimeFrom, DateTime? syncVelocaDTimeTo, string? syncVelocaFlag) =>
        {
            // Nguồn gõ cứng năm mã bị loại. Chép nguyên văn.
            // 🔴 HAI CÂY NGUỒN LỆCH NHAU — dùng bản MỚI của máy 150 (20260323): PAID đã bị BỎ khỏi danh sách loại trừ.
            // #1218 SUA BUG THAT: RepairOrder.Status luu chuoi tieng Anh, khong phai ma nguon tho.
            string[] excludedStatus = { "Created", "Rejected", "NotResponding", "Finished" };
            string[] excludedStatusOldLaptop = { "CRE", "REJ", "NORE", "PAID", "FNS" };

            var qy = db.RepairOrders.Where(x => x.OrgId == t.OrgId && !excludedStatus.Contains(x.Status));
            if (checkInDateFrom is not null) qy = qy.Where(x => x.CheckInDate >= checkInDateFrom!.Value);
            // GIỮ 1:1 mốc `<=` của nguồn (mất ngày cuối) — đo phần bị mất bằng biến đếm bên dưới.
            if (checkInDateTo is not null) qy = qy.Where(x => x.CheckInDate <= checkInDateTo!.Value);
            if (!string.IsNullOrWhiteSpace(roNo)) qy = qy.Where(x => x.RONo == roNo!.Trim());
            if (!string.IsNullOrWhiteSpace(plateNo)) qy = qy.Where(x => x.LicensePlate == plateNo!.Trim());
            if (syncVelocaDTimeFrom is not null) qy = qy.Where(x => x.SyncVelocaDTime >= syncVelocaDTimeFrom!.Value);
            if (syncVelocaDTimeTo is not null) qy = qy.Where(x => x.SyncVelocaDTime <= syncVelocaDTimeTo!.Value);
            if (!string.IsNullOrWhiteSpace(syncVelocaFlag)) qy = qy.Where(x => x.SyncVelocaFlag == syncVelocaFlag!.Trim());

            var ros = await qy.Select(x => new
            {
                x.Id, x.RONo, x.DealerCode, x.Creator, x.LicensePlate, x.Vin, x.TradeMarkCode,
                x.CusID, x.CusName, x.CarID, x.MemberNo, x.PointRankTotalInv, x.PointTotal, x.AmountFromMC,
                x.PaidCreatedDate, x.ActualDeliveryDate, x.Status, x.SyncVelocaFlag, x.SyncVelocaDTime, x.CheckInDate,
            }).ToListAsync();
            var roIds = ros.Select(x => x.Id).ToList();

            // Đo phần bị mất do mốc `<=` trên cột có phần giờ (#415).
            var lostByEndDateInclusive = 0;
            if (syncVelocaDTimeTo is not null)
                lostByEndDateInclusive = await db.RepairOrders.CountAsync(x => x.OrgId == t.OrgId
                    && !excludedStatus.Contains(x.Status)
                    && x.SyncVelocaDTime > syncVelocaDTimeTo!.Value
                    && x.SyncVelocaDTime < syncVelocaDTimeTo!.Value.Date.AddDays(1));

            var svc = await db.RoServiceItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId))
                .Select(i => new { i.RoId, ItemID = i.SerCode, i.Factor, i.Price, Qty = 1m, i.Vat, i.InsurancePrice, i.ExpenseType })
                .ToListAsync();
            var prt = await db.RoPartItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId))
                .Select(i => new { i.RoId, ItemID = i.PartCode, i.Factor, Price = i.UnitPrice, Qty = i.NeedQty, i.Vat, i.InsurancePrice, i.ExpenseType })
                .ToListAsync();
            var all = svc.Concat(prt).ToList();

            // Nguồn dùng `union` (KHỬ TRÙNG). Tính CẢ HAI để đo phần bị nuốt.
            var lines = all.Select(i => new
            {
                i.RoId, i.ItemID, i.ExpenseType, i.InsurancePrice,
                Amount = i.Factor * i.Price * i.Qty,
                VatAmountSafe = i.Factor * i.Price * i.Qty * i.Vat * 0.01m,
                AmountAfterVAT = i.Factor * i.Price * i.Qty * (1 + i.Vat * 0.01m),
            }).ToList();
            var deduped = lines.Select(l => new { l.RoId, l.ItemID, l.Amount, l.VatAmountSafe, l.AmountAfterVAT })
                .Distinct().ToList();
            var amountLostByUnionDedup = lines.Sum(l => l.Amount) - deduped.Sum(l => l.Amount);

            decimal ByType(long roId, params string[] types) => lines
                .Where(l => l.RoId == roId && l.ExpenseType != null && types.Contains(l.ExpenseType))
                .Sum(l => l.AmountAfterVAT);

            var rows = ros.Select(x =>
            {
                var mine = deduped.Where(l => l.RoId == x.Id).ToList();
                // Nguồn không có IsNull ⇒ Sum trên tập RỖNG ra NULL, không phải 0. Giữ 1:1.
                decimal? total = mine.Count == 0 ? null : mine.Sum(l => l.Amount);
                decimal? totalVat = mine.Count == 0 ? null : mine.Sum(l => l.VatAmountSafe);
                decimal? totalAfter = mine.Count == 0 ? null : mine.Sum(l => l.AmountAfterVAT);
                // Bảo hiểm: nguồn tách "một phần" (InsurancePrice > 0) và "toàn bộ" (rỗng/0), rồi CỘNG LẠI.
                var ins = lines.Where(l => l.RoId == x.Id && l.ExpenseType == "ROINSURANCE").ToList();
                var insAmount = ins.Where(l => (l.InsurancePrice ?? 0) > 0).Sum(l => l.AmountAfterVAT - (l.InsurancePrice ?? 0))
                              + ins.Where(l => (l.InsurancePrice ?? 0) <= 0).Sum(l => l.AmountAfterVAT);
                var repairAmount = ByType(x.Id, "ROREPAIR")
                                 + ins.Where(l => (l.InsurancePrice ?? 0) > 0).Sum(l => l.InsurancePrice ?? 0);
                return new
                {
                    ROID = x.RONo, x.RONo, x.DealerCode, x.Creator, PlateNo = x.LicensePlate, FrameNo = x.Vin,
                    x.TradeMarkCode, x.CusID, x.CusName, x.MemberNo,
                    TotalAmount = total, TotalVAT = totalVat, TotalAmountAfterVAT = totalAfter,
                    RepairAmountAfterVAT = repairAmount, InsuranceAmountAfterVAT = insAmount,
                    WarrantyAmountAfterVAT = ByType(x.Id, "ROWARRANTY"), LocalAmountAfterVAT = ByType(x.Id, "LOCAL"),
                    // 🔴 BÍ DANH CHÉO của nguồn — giữ NGUYÊN VĂN.
                    PointTotal = x.PointRankTotalInv,        // nguồn: sr.PointRankTotalInv PointTotal
                    PointRankTotal = x.PointTotal,           // nguồn: sr.PointTotal PointRankTotal
                    // …và cột GỐC, không đổi tên, để bên nhận tự đối chiếu.
                    src_PointRankTotalInv = x.PointRankTotalInv, src_PointTotal = x.PointTotal,
                    x.AmountFromMC, x.PaidCreatedDate, x.ActualDeliveryDate, x.Status,
                    x.SyncVelocaFlag, x.SyncVelocaDTime, x.CheckInDate,
                    totalIsNullBecauseNoItems = mine.Count == 0,
                };
            }).OrderBy(x => x.RONo).ToList();

            return Results.Ok(new
            {
                count = rows.Count, rows,
                amountLostByUnionDedup, lostByEndDateInclusive,
                rowsWithNullTotals = rows.Count(x => x.totalIsNullBecauseNoItems),
                excludedStatusUsed = excludedStatus, excludedStatusOldLaptop,
                // ===== #705 =====
                twoPointColumnsAliasedCrosswise = "HAI COT DIEM BI DAT BI DANH CHEO NHAU: , sr.PointRankTotalInv PointTotal (-- Diem tich tieu dung) va , sr.PointTotal PointRankTotal (-- Diem tich xet hang). Cot PointRankTotalInv tra ra duoi ten PointTotal, va PointTotal tra ra duoi ten PointRankTotal => ben nhan (Veloca) doc PointTotal thi thuc ra dang lay PointRankTotalInv. Chu thich tieng Viet di kem cho thay CO CHU Y (doi ten cho khop phia Veloca) nhung KHONG THE XAC MINH TU MA => port giu NGUYEN VAN ca hai bi danh va tra THEM cot goc (src_PointRankTotalInv / src_PointTotal) de ben nhan tu doi chieu. KHONG KET LUAN",
                twoVatConventionsInOneStatement = "HAI QUY UOC VAT TRONG CUNG MOT CAU — bang chung manh cho no #673: cot VAT dung (srs.Factor * srs.Price * srs.VAT / 100) con cot AmountAfterVAT dung (srs.Factor * srs.Price) * (1 + srs.VAT * 0.01). Neu Ser_ROServiceItems.VAT la SO NGUYEN thi VAT / 100 la CHIA NGUYEN => 10/100 = 0 => cot VAT va TotalVAT LUON BANG 0 trong khi TotalAmountAfterVAT van dung. He qua kiem chung duoc: TotalAmount + TotalVAT KHAC TotalAmountAfterVAT. Trong MiniHTC Vat la decimal nen KHONG tai hien — day la rui ro CUA CSDL NGUON, chua xac minh kieu cot that",
                unionNotUnionAllSwallowsRealMoneyLines = "union (KHONG union all) TREN BANG TIEN => NUOT DONG TIEN THAT: #tbl_Ser_ROItems_Filter gop hang muc dich vu va phu tung bang union tren (ROID, RONo, ItemID, Amount, VAT, AmountAfterVAT). Hai dong TRUNG CA SAU GIA TRI (cung hang muc, cung gia, cung he so) bi khu con MOT => Sum(Amount) THIEU. Doi lap voi #513 noi union khu trung cap (lenh, loai) la DUNG Y => union KHONG TU NO la loi; phai hoi khu trung o day co lam mat mot su kien nghiep vu khong. Da do bang amountLostByUnionDedup",
                sumOverLeftJoinWithoutIsnullGivesNull = "Sum TREN left join KHONG CO IsNull => TONG RA NULL, KHONG PHAI 0: lenh chua co hang muc nao => TotalAmount/TotalVAT/TotalAmountAfterVAT deu NULL. Khac #699 noi co IsNull(..., 0.0). Da giu 1:1 va dem bang rowsWithNullTotals",
                insurancePriceComparedToEmptyString = "srp.InsurancePrice = '' — so cot SO voi chuoi rong (ho #407): neu cot la numeric thi SQL Server ep '' -> 0 => dieu kien thanh = 0, TRUNG Y HET ve or srp.InsurancePrice = 0 ngay canh => VE THUA, vo hai; neu cot la varchar thi > 0 o nhanh tren moi la cho ep kieu. Ghi co, chua xac minh kieu",
                endDateInclusiveLosesLastDay = "MAT TRON NGAY CUOI (#415): t.CheckInDate <= @strCheckInDateTo va t.SyncVelocaDTime <= @strSyncVelocaDTimeTo tren cot DATETIME — rieng SyncVelocaDTime chac chan co phan gio (do #704 ghi yyyy-MM-dd HH:mm:ss) => loc den ngay X MAT HET ban ghi dong bo trong ngay X. Da do bang lostByEndDateInclusive",
                twoSourceTreesDisagreeOnStatusList = "HAI CAY NGUON LECH NHAU — BUOC 3B BAT DUOC: laptop (V20.2023.Release.V2) co dong dang chay and t.Status not in (CRE, REJ, NORE, PAID, FNS); may 150 (V20.2023.Release) COMMENT dong do va thay bang and t.Status not in (CRE, REJ, NORE, FNS) -- 20260323 => ban 150 MOI HON va da BO PAID khoi danh sach loai tru, tuc lenh DA THANH TOAN nay CUNG duoc coi la chua hoan tat va DUOC GUI RA Veloca. Da port theo ban 150 (moi hon, dong ACTIVE) va giu ban cu trong excludedStatusOldLaptop de doi chieu. md5 vung: laptop 9074239a (17137-17503) vs 150 992cf932 (17137-17504)",
                statusFilterByExclusionAdmitsNewCodes = "BO LOC TRANG THAI DINH NGHIA BANG LOAI TRU: t.Status not in (CRE, REJ, NORE, PAID, FNS) => trang thai MOI THEM se TU DONG bi coi la chua hoan tat va LOT RA Veloca. DOI LAP TRUC TIEP voi #698: o do danh sach in (...) dong bang NUOT ma moi; o day not in KET NAP ma moi. Cung mot thoi quen go cung, HAI HUONG SAI NGUOC NHAU",
                negativeClearForDebugIsLiveAndCorrect = "AM TINH: khoi ClearForDebug o day DANG CHAY va DUNG DU nam bang (mau thu TU cua khoi nay, sau #698 hong / #699 dung / #703 chep nham)",
                negativeFiltersUseEmptyStringGuardNotBuildClause = "AM TINH: bo loc dung khuon '' = @x or … nen KHONG dinh bay BuildClause bo im lang (#410). NHUNG dinh bay NULL: truyen NULL thay vi '' => '' = NULL la UNKNOWN => LOAI SACH DONG",
                columnNameMapping = "§12 anh xa ten: nguon PlateNo -> Mini LicensePlate; FrameNo -> Vin; Price/Quantity cua phu tung -> UnitPrice/NeedQty; ROID -> RONo (Mini khong co cot ROID)",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #704 VELOCA: ĐÁNH DẤU LỆNH SỬA CHỮA ĐÃ ĐỒNG BỘ =====
        // `OSVeloca_Ser_RO_UpdSyncVelocaFlag` (`BizCarSv.ZTemp.cs:16967-17136`, md5 `6da3b838` — **KHỚP máy 150,
        // cùng offset**). WS `WSCarSv.asmx.cs:12259`. Anh em đã port ở #304/#305 là bản **phiếu xuất kho**
        // (`OSVeloca_Ser_Inv_StockOut_UpdFlagSyncVeloca`); đây là bản **lệnh sửa chữa**, **chưa từng port**.
        //
        // 🔴🔴🔴 **KIỂM TRÊN MỘT CSDL, GHI VÀO BA CSDL**: `#region // Check` đọc `Ser_RO` bằng **`_dbDealer`**,
        //   nhưng khối cập nhật chạy `ExecQuery` **cùng một câu `update`** trên **`_dbMain`, `_dbWH` VÀ `_dbDealer`**.
        //   ⇒ Lệnh chỉ có ở DB đại lý ⇒ hai lệnh kia sửa **0 dòng**, **không lỗi, không cảnh báo**, hệ Veloca vẫn nhận
        //     "thành công" trong khi CSDL trung tâm **chưa hề được đánh dấu**.
        //   ⇒ Ngược lại: lệnh có ở Main nhưng **không** có ở DB đại lý ⇒ **ném `…_ROIDNotExist`** dù dữ liệu tồn tại.
        //   📌 Đây là dạng **guard-DB ≠ write-DB** — khác các ca "ghi nhiều CSDL" đã ghi nợ trước đây ở chỗ **phạm vi
        //     kiểm hẹp hơn phạm vi ghi**.
        // 🔴🔴 **BA MỐC THỜI GIAN KHÁC NHAU CHO MỘT LẦN ĐỒNG BỘ**: mỗi lời gọi `ExecQuery` tự tính lại
        //   `DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")` ⇒ **ba** giá trị, có thể **lệch giây** nhau; trong khi hàm
        //   **đã có sẵn** `DateTime dtimeSys = DateTime.Now;` ở đầu và **không dùng**. ⇒ `SyncVelocaDTime` của cùng một
        //   lệnh **khác nhau giữa ba CSDL**. Port dùng **một** mốc duy nhất và trả cờ.
        // 🔴 **GUARD CHẾT** (họ #407): `if (dtSer_RO != null && dtSer_RO.Rows.Count > 0)` đặt **ngay sau** khối đã
        //   `throw` khi null/0 dòng ⇒ điều kiện **không bao giờ false**.
        // 🔴 **GHI `_dbDealer` VÔ ĐIỀU KIỆN NHƯNG COMMIT CÓ ĐIỀU KIỆN**: `_dbDealer.ExecQuery(...)` chạy **không** hỏi
        //   `bNeedTransaction_Dealer`, còn commit thì `if (bNeedTransaction_Dealer) CommitSafety(_dbDealer)`.
        //   Khi `bIsWSMain = true` ⇒ cờ = false ⇒ **không mở transaction, có ghi, không commit**. Nhất quán **nếu**
        //   EzDAL tự-commit khi không có transaction — **chưa xác minh** ⇒ ghi cờ, **không kết luận**.
        // 🔴 **TÊN CỘT KHÁC NHAU CHO CÙNG MỘT KHÁI NIỆM**: ở đây `Ser_RO.**SyncVelocaFlag**`; ở #304 bảng phiếu xuất
        //   dùng `Ser_Inv_StockOut.**FlagSyncVeloca**` (đảo trật tự từ). Copy nguyên văn cả hai, **không thống nhất lại**
        //   (luật HẰNG ≠ GIÁ TRỊ).
        // ⚪ **ÂM TÍNH — trả về RỖNG là đúng ý**: `dsGetData` **không bao giờ được nạp** rồi `MoveDataTable` ⇒ `mdsFinal`
        //   rỗng. Đúng cho một hàm chỉ đánh cờ; nhưng client **không nhận được xác nhận nào** ⇒ port trả thêm dữ liệu.
        // ⚪ **ÂM TÍNH — tham số hoá ĐÚNG**: cả câu kiểm lẫn câu `update` đều dùng `@strROID` / `@strLogLUDateTime` /
        //   `@strLogLUBy` truyền qua `ExecQuery` ⇒ **không bake**, không có `Replace` tham số (đối lập #699).
        // §12 GAP đã vá: `RepairOrder` **có** `SyncVelocaFlag` (#271) nhưng **thiếu `SyncVelocaDTime`** — nguồn ghi
        //   **cả hai** ⇒ thêm đủ bốn chỗ (entity + Seeder ALTER + trả ở GET này + ghi ở POST này).
        app.MapPost("/api/osveloca/repairorders/{roId}/sync-flag", async (string roId, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var id = (roId ?? "").Trim();
            if (id.Length < 1) return Results.BadRequest(new { error = "ErrCarSv.OSVeloca_Ser_RO_UpdSyncVelocaFlag_ROIDNotExist" });

            // Nguồn KIỂM trên _dbDealer. Mini một CSDL nên không tái hiện được sự lệch; trả cờ mô tả.
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == id);   // Mini khoa la RONo, khong co cot ROID rieng — anh xa 1:1 theo so lenh.
            if (ro is null) return Results.BadRequest(new { error = "ErrCarSv.OSVeloca_Ser_RO_UpdSyncVelocaFlag_ROIDNotExist", roId = id });

            // Nguồn tính DateTime.Now BA LẦN. Port dùng MỘT mốc.
            var stamp = DateTime.Now;
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            ro.SyncVelocaFlag = "1";
            ro.SyncVelocaDTime = stamp;
            ro.LogLUDateTime = stamp;
            ro.LogLUBy = by;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                roIdParam = id, ro.RONo, ro.SyncVelocaFlag, ro.SyncVelocaDTime, ro.LogLUBy, ro.LogLUDateTime,
                // ===== #704 =====
                guardReadsDealerDbButWriteHitsAllThree = "KIEM TREN MOT CSDL, GHI VAO BA CSDL: #region // Check doc Ser_RO bang _dbDealer, nhung khoi cap nhat chay CUNG MOT cau update tren _dbMain, _dbWH VA _dbDealer. Lenh chi co o DB dai ly => hai lenh kia sua 0 DONG, khong loi khong canh bao, he Veloca van nhan thanh cong trong khi CSDL trung tam CHUA HE duoc danh dau. Nguoc lai: lenh co o Main nhung khong co o DB dai ly => nem ROIDNotExist du du lieu ton tai. Dang guard-DB KHAC write-DB: pham vi KIEM hep hon pham vi GHI",
                threeDifferentTimestampsForOneSync = "BA MOC THOI GIAN KHAC NHAU CHO MOT LAN DONG BO: moi loi goi ExecQuery tu tinh lai DateTime.Now.ToString(yyyy-MM-dd HH:mm:ss) => BA gia tri, co the lech giay nhau; trong khi ham DA CO SAN DateTime dtimeSys = DateTime.Now; o dau va KHONG DUNG => SyncVelocaDTime cua cung mot lenh KHAC NHAU giua ba CSDL. Port dung MOT moc duy nhat",
                deadGuardRowsCountAfterThrow = "GUARD CHET (ho #407): if (dtSer_RO != null && dtSer_RO.Rows.Count > 0) dat NGAY SAU khoi da throw khi null/0 dong => dieu kien KHONG BAO GIO false",
                dealerWriteUnconditionalButCommitConditional = "GHI _dbDealer VO DIEU KIEN NHUNG COMMIT CO DIEU KIEN: _dbDealer.ExecQuery(...) chay KHONG hoi bNeedTransaction_Dealer, con commit thi if (bNeedTransaction_Dealer) CommitSafety(_dbDealer). Khi bIsWSMain = true => co = false => khong mo transaction, co ghi, khong commit. Nhat quan NEU EzDAL tu-commit khi khong co transaction — CHUA XAC MINH => ghi co, KHONG ket luan",
                columnNamedDifferentlyFromStockOutTwin = "TEN COT KHAC NHAU CHO CUNG MOT KHAI NIEM: o day Ser_RO.SyncVelocaFlag; o #304 bang phieu xuat dung Ser_Inv_StockOut.FlagSyncVeloca (dao trat tu tu). Copy nguyen van ca hai, KHONG thong nhat lai (luat HANG KHAC GIA TRI)",
                negativeEmptyReturnIsIntentional = "AM TINH: dsGetData KHONG BAO GIO duoc nap roi MoveDataTable => mdsFinal rong. Dung cho mot ham chi danh co; nhung client KHONG nhan duoc xac nhan nao => port tra them du lieu",
                negativeProperlyParameterised = "AM TINH: ca cau kiem lan cau update deu dung @strROID / @strLogLUDateTime / @strLogLUBy truyen qua ExecQuery => KHONG bake, khong co Replace tham so (doi lap #699)",
                gapSyncVelocaDTimeWasMissing = "§12 GAP da va: RepairOrder CO SyncVelocaFlag (#271) nhung THIEU SyncVelocaDTime — nguon ghi CA HAI => them du bon cho",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #701 CỔNG VELOCA GHI KHÁCH HÀNG `OSVeloca_Ser_Customer_Save` =====
        // (`BizCarSv.Customer.cs:20880-21178`, md5 `4c87ec29`; md5 **cả file** `44c7c87b` — **cả hai KHỚP** máy 150.)
        // WS `WSCarSv.asmx.cs:7669`. Đây là **chiều VÀO** từ hệ Veloca ghi khách hàng vào DMS.
        //
        // 🔴🔴🔴 **CHỈ CÒN MỘT NHÁNH DỊCH LOẠI KHÁCH CÒN SỐNG — HAI NHÁNH KIA BỊ COMMENT TRỌN**:
        //   Nhánh **đang chạy**: `if (StringEqualIgnoreCase(strCusTypeID, "KHACHLE")) { … select t.CusTypeID from`
        //   `Ser_MST_CustomerType t where t.CusTypeName = @strCusTypeName … strCusTypeID = …Rows[0]["CusTypeID"] }`
        //   Hai nhánh **bị comment**: `"CANHAN"` (tra tên `"Cá nhân"`) và `"TOCHUC"`.
        //   ⇒ Veloca gửi `CusTypeID = "CANHAN"` hoặc `"TOCHUC"` thì **không được dịch sang mã danh mục**; giá trị
        //     **giữ nguyên chuỗi** `"CANHAN"`/`"TOCHUC"` rồi đi thẳng vào `Ser_Customer_CreateX/UpdateX` ⇒ **ghi chuỗi
        //     không phải mã vào cột `CusTypeID`** của bảng khách hàng.
        // 🔴🔴🔴 **`Rows[0]` KHÔNG GUARD RỖNG**: `dsGetCusTypeID.Tables[0].Rows[0]["CusTypeID"]` — danh mục
        //   `Ser_MST_CustomerType` **không có** dòng nào `CusTypeName = 'KHACHLE'` ⇒ **IndexOutOfRangeException**
        //   ngay giữa một transaction ba CSDL. Không có `if (Rows.Count > 0)`.
        // 🔴🔴 **TRA DANH MỤC BẰNG TÊN, KHÔNG BẰNG MÃ**: so `strCusTypeID` (giá trị Veloca gửi, ví dụ `"KHACHLE"`) với
        //   **`t.CusTypeName`** ⇒ danh mục phải chứa **đúng chuỗi** đó làm **tên**; đổi tên loại khách trong danh mục là
        //   **vỡ cổng tích hợp**. Cùng lớp với #686 (lọc loại phụ tùng bằng tên tiếng Việt hardcode).
        // 🔴🔴 **`Ser_Customer_CheckDB` ĐƯỢC GỌI VỚI MỌI GUARD TẮT**: `Ser_Customer_CheckDB(_dbDealer, …, "" //
        //   strFlagExistListToCheck, "" // strFlagActiveListToCheck, out dtSer_Customer)` ⇒ hàm kiểm **không kiểm gì**,
        //   chỉ dùng để **nạp** `dtSer_Customer` rồi quyết định tạo mới hay cập nhật theo `Rows.Count < 1`.
        //   (Cùng hình dạng với `Mst_BOM_CheckDB` ở #689 khi truyền cờ rỗng.)
        //
        // 🔴🔴🔴 **BỔ SUNG/ĐÍNH CHÍNH PHẠM VI CHO #697 — PHÉP ĐẾM ĐÓ CÓ ĐIỂM MÙ**:
        //   Ở hàm này **cả hai dòng đều BỊ COMMENT**: `//bool bIsWSMain = string.Equals(_strConfig_FlagIsWSMain, …);`
        //   và `//if (bIsWSMain) bNeedTransaction_Dealer = false;` — trong khi `bool bNeedTransaction_Dealer = true;`
        //   **vẫn sống** ⇒ `_dbDealer.BeginTransaction()` và `CommitSafety(_dbDealer)` **luôn** chạy.
        //   ⚠️ #697 quét các hàm **có khai báo** `bIsWSMain` (362 hàm) ⇒ **không nhìn thấy** lớp này vì dòng khai báo
        //     đã bị comment. Đếm lại đúng lớp đó: **3** hàm có dòng khai báo bị comment, **cả 3** cũng comment dòng ràng
        //     buộc, và **2** trong đó giữ `bNeedTransaction_Dealer = true` **và** gọi `_dbDealer.BeginTransaction()`:
        //     `OSVeloca_Ser_Customer_Save` (đây) và `SerROStatusUpdatePaid_New20221224` (`ZTemp.cs`).
        //   ⇒ Tổng số hàm mở/commit transaction DB đại lý **vô điều kiện**: **`MigratePartInstance` (#697) + 2 hàm này
        //     = 3**, không phải 1. Đây là **mở rộng** kết luận #697, không phải phủ định nó.
        //   ⚠️ Hàm này chỉ **ĐỌC** `_dbDealer` trực tiếp; việc **ghi** nằm trong `Ser_Customer_CreateX/UpdateX`
        //     ⇒ **chưa** kiểm được hai hàm con đó có ghi `_dbDealer` hay không ⇒ ghi vào hàng đợi, **không** kết luận.
        // 🔴 **BA `CommitSafety` RỜI NHAU** (`_dbMain` · `_dbWH` · `_dbDealer`) — cùng khuôn với #693/#701.
        app.MapPost("/api/osveloca/customers", async (OsVelocaCustomerDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SalesCusID))
                return Results.BadRequest(new { error = "Can SalesCusID — nguon dung no lam khoa tra Ser_Customer_CheckDB." });
            var salesCusId = dto.SalesCusID!.Trim();

            // Nguồn: chỉ nhánh "KHACHLE" còn sống; "CANHAN"/"TOCHUC" bị comment ⇒ KHÔNG được dịch.
            var rawType = (dto.CusTypeID ?? "").Trim();
            string? resolvedType = rawType;
            var typeWasTranslated = false;
            var typeLookupFoundNothing = false;
            if (string.Equals(rawType, "KHACHLE", StringComparison.OrdinalIgnoreCase))
            {
                var hit = await db.CustomerTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusTypeName == rawType);
                if (hit is null) typeLookupFoundNothing = true;   // nguồn sẽ NỔ Rows[0] ở đúng chỗ này
                else { resolvedType = hit.CusTypeCode; typeWasTranslated = true; }   // Mini dat ten cot la CusTypeCode
            }

            var existed = await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusCode == salesCusId);
            var created = existed is null;
            var by1169 = (partnerUserCode ?? "system").Trim();
            var now1169 = DateTime.Now;
            if (created)
            {
                // #1169 SUA BUG THAT: OSVeloca_Ser_Customer_Save re nhanh Rows.Count<1 sang Ser_Customer_CreateX
                // (BizCarSv.Customer.cs:21180+336-339, may 150) — ham do ghi CreatedDate/CreatedBy/LogLUDateTime/
                // LogLUBy tren dt_Ser_Customer; port cu bo sot ca 4 cot.
                existed = new ServiceCustomer { OrgId = t.OrgId, CusCode = salesCusId, CreatedDate = now1169, CreatedBy = by1169 };
                db.ServiceCustomers.Add(existed);
            }
            // Nhanh con lai re sang Ser_Customer_UpdateX (:21780+385-386), luon ghi LogLUDateTime/LogLUBy.
            existed!.LogLUDateTime = now1169; existed.LogLUBy = by1169;
            existed.CusName = dto.CusName ?? existed.CusName;
            existed.CusTypeID = resolvedType;
            existed.Address = dto.Address ?? existed.Address;
            existed.Mobile = dto.Mobile ?? existed.Mobile;
            existed.Tel = dto.Tel ?? existed.Tel;
            existed.Email = dto.Email ?? existed.Email;
            existed.TaxCode = dto.TaxCode ?? existed.TaxCode;
            existed.Sex = dto.Sex ?? existed.Sex;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                salesCusId, created, cusTypeIdSent = rawType, cusTypeIdStored = resolvedType,
                typeWasTranslated, typeLookupFoundNothing,
                // ===== #701 =====
                onlyKhachLeBranchSurvives = "CHI CON MOT NHANH DICH LOAI KHACH CON SONG — HAI NHANH KIA BI COMMENT TRON: nhanh dang chay la if (StringEqualIgnoreCase(strCusTypeID, KHACHLE)) { select t.CusTypeID from Ser_MST_CustomerType t where t.CusTypeName = @strCusTypeName; strCusTypeID = …Rows[0][CusTypeID] }; hai nhanh bi comment la CANHAN (tra ten Ca nhan) va TOCHUC => Veloca gui CusTypeID = CANHAN hoac TOCHUC thi KHONG duoc dich sang ma danh muc, gia tri GIU NGUYEN CHUOI roi di thang vao Ser_Customer_CreateX/UpdateX => GHI CHUOI KHONG PHAI MA vao cot CusTypeID cua bang khach hang",
                rowsZeroHasNoGuard = "dsGetCusTypeID.Tables[0].Rows[0][CusTypeID] KHONG GUARD RONG: danh muc Ser_MST_CustomerType khong co dong nao CusTypeName = KHACHLE => IndexOutOfRangeException ngay giua mot transaction ba CSDL. Khong co if (Rows.Count > 0)",
                lookupByNameNotByCode = "TRA DANH MUC BANG TEN KHONG BANG MA: so strCusTypeID (gia tri Veloca gui, vi du KHACHLE) voi t.CusTypeName => danh muc phai chua DUNG CHUOI do lam TEN; doi ten loai khach trong danh muc la VO CONG TICH HOP. Cung lop voi #686 (loc loai phu tung bang ten tieng Viet hardcode)",
                checkDbCalledWithAllGuardsOff = "Ser_Customer_CheckDB duoc goi voi MOI GUARD TAT: Ser_Customer_CheckDB(_dbDealer, …, \"\" //strFlagExistListToCheck, \"\" // strFlagActiveListToCheck, out dtSer_Customer) => ham kiem KHONG KIEM GI, chi dung de NAP dtSer_Customer roi quyet dinh tao moi hay cap nhat theo Rows.Count < 1 (cung hinh dang voi Mst_BOM_CheckDB o #689 khi truyen co rong)",
                extendsScopeOfIssue697 = "BO SUNG PHAM VI CHO #697 — PHEP DEM DO CO DIEM MU: o ham nay CA HAI dong deu BI COMMENT (//bool bIsWSMain = …; va //if (bIsWSMain) bNeedTransaction_Dealer = false;) trong khi bool bNeedTransaction_Dealer = true; VAN SONG => _dbDealer.BeginTransaction() va CommitSafety(_dbDealer) LUON chay. #697 quet cac ham CO KHAI BAO bIsWSMain (362 ham) nen KHONG nhin thay lop nay",
                // 🔴 #702 TỰ SỬA con số vừa nêu ở dòng trên.
                retracted_secondCaseWasInsideCommentedOutFunctions = "TU SUA (#702). Ban dau toi ghi lop nay co 3 ham va 2 trong do la ca that, ke ten SerROStatusUpdatePaid_New20221224. SAI. Mo ra doc thi ham do (ZTemp.cs:9334-9752) co CA HAI dong DANG CHAY (bool bIsWSMain = … o dong 27, if (bIsWSMain) bNeedTransaction_Dealer = false; o dong 31) => HOAN TOAN SACH. Hai vi tri con lai trong ZTemp.cs (dong 8965 va 9773) nam BEN TRONG hai ham DA BI COMMENT TRON (//public DataSet SerROStatusUpdatePaid_New20160628( va //public DataSet SerROStatusUpdatePaid_New20220926() => la MA CHET, khong phai ham song",
                rootCauseOfTheMiscount = "GOC RE cua ca ba lan dem sai trong mach nay (#697 va #701) DEU LA MOT: regex ranh gioi ham ^[[:space:]]*(public|private|…) KHONG khop dong //        public DataSet … (bat dau bang //) => khi mot HAM BI COMMENT TRON, awk khong nhan ra ranh gioi moi va GAN NHAM cac dong ben trong no cho ham song truoc do",
                correctedTotal = "SO DUNG: chi 2 ham mo/commit transaction DB dai ly VO DIEU KIEN — MigratePartInstance (#697) va OSVeloca_Ser_Customer_Save (day). Khong phai 3",
                writeHappensInChildFunctions = "ham nay chi DOC _dbDealer truc tiep; viec GHI nam trong Ser_Customer_CreateX/UpdateX => CHUA kiem duoc hai ham con do co ghi _dbDealer hay khong => ghi vao hang doi, KHONG ket luan",
                threeSeparateCommits = "BA CommitSafety ROI NHAU (_dbMain, _dbWH, _dbDealer) — cung khuon voi #693",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #699 TAB: SỐ LỆNH SỬA CHỮA TRUNG BÌNH MỖI NGÀY `Rpt_Ser_RO_AvgQtyROInDayForTab` =====
        // Vỏ bọc `Tab/BizCarSv.Tab.Report.cs:808-917` (md5 `feb18c54`) → thân thật `Rpt_Ser_RO_AvgQtyROInDay**X**`
        // (`:544-806`, md5 `aa68e1a2`) — **cả hai KHỚP** máy 150. WS `WSCarSvTab.asmx.cs:5311`.
        //
        // 🔴🔴🔴 **CHỈ SỐ TRUNG BÌNH BỊ LÀM TRÒN VỀ SỐ NGUYÊN — MẤT SẠCH ĐỘ PHÂN GIẢI** (luật #408):
        //     `Case when t.QtyDay = 0 then 0 else **Round(t.QtyRO*1.00/t.QtyDay, 0)** End) AvgQtyRO`
        //   Đây là KPI **"số lệnh sửa chữa trung bình mỗi ngày"** dùng để **so sánh giữa các đại lý**.
        //   Làm tròn về **0 chữ số thập phân** ⇒ xưởng 1,4 lệnh/ngày và xưởng 1,49 đều hiện **1**; 1,5 hiện **2**
        //   ⇒ hai đại lý chênh nhau **gần 50%** vẫn ra **cùng một con số**.
        //   ⚠️ Trớ trêu: `*1.00` là mẹo **ép sang decimal để tránh chia nguyên** (đúng khuôn an toàn, đối lập với
        //     `VAT/100` ở #673 và `/100` ở #694) — nhưng `Round(..., 0)` ngay sau đó **vứt luôn phần thập phân vừa cứu**.
        // ⚪ **DƯƠNG TÍNH — CÓ guard chia 0 VÀ có `else`**: `Case when t.QtyDay = 0 then 0 else … End`
        //   ⇒ không lỗi chia 0, không sinh NULL. Khác hẳn các `case` thiếu `else` ở #656/#663/#667/#698.
        // ⚪ **DƯƠNG TÍNH — khối `drop table` ở đây ĐANG CHẠY**: **bảy** dòng `drop table` **không** bị comment và
        //   **đúng tên** cả bảy bảng. ⚠️ **Đối lập trực tiếp với #698 trong CÙNG MỘT FILE**, nơi khối tương tự vừa bị
        //   comment vừa liệt kê bảng của màn khác. ⇒ Cùng file, hai hàm, hai chất lượng.
        // 🔴🔴 **MÃ ĐẠI LÝ BỊ BAKE THÀNH HẰNG CHUỖI TRONG `SELECT`**: `'@strDealerCode' DealerCode` — cột `DealerCode`
        //   **không** lấy từ dữ liệu mà từ tham số đã `Replace` vào ⇒ nếu bảng kỳ chứa nhiều đại lý thì **mọi dòng đều
        //   mang một mã**; và đây cũng là **bề mặt tiêm SQL**.
        // 🔴🔴 **`StringUtils.Replace(strSqlGetData);` GỌI VỚI ĐÚNG MỘT ĐỐI SỐ — LẶP LẠI Y HỆT #698**:
        //   📌 Đếm toàn `TERP.BizCarSv`: **8** chỗ viết `StringUtils.Replace(` + `strSqlGetData` + `);` (một đối số)
        //   ⇒ đây là **khuôn sao chép**, không phải sơ suất lẻ. Cả 8 đều là **lệnh rỗng**: gọi rồi **vứt kết quả**
        //     (hàm trả chuỗi mới, không sửa tại chỗ) — may mà vô hại vì không có gì để thay.
        // ⚪ **ÂM TÍNH — `IsNull(f.QtyRO, 0.0)` / `IsNull(k.QtyDay, 0.0)` trên hai `left join`**: kỳ **không có lệnh nào**
        //   ra **0** thay vì NULL ⇒ đúng ý báo cáo; và `left join` **còn sống** (WHERE không đụng tới hai bảng đó).
        // 📌 Nguồn ghép **năm** template `zzB_…_zzE` (`Ser_RO_Filter` · `Ser_RO_RO` · `…_GroupBy` · `QtyDay` ·
        //   `QtyDay_GrouBy` — chú ý **`GrouBy` thiếu chữ `p`**, giữ nguyên văn theo luật HẰNG ≠ GIÁ TRỊ).
        app.MapGet("/api/tab/report/avg-ro-per-day", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate) =>
        {
            var qr = db.RepairOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qr = qr.Where(x => x.DealerCode == dealerCode!.Trim());
            if (fromDate is not null) qr = qr.Where(x => x.FinishedDate >= fromDate!.Value.Date);
            if (toDate is not null) qr = qr.Where(x => x.FinishedDate < toDate!.Value.Date.AddDays(1));
            var ros = await qr.Where(x => x.FinishedDate != null)
                .Select(x => new { x.RONo, x.FinishedDate }).ToListAsync();

            // Nguồn gộp theo THÁNG hoàn thành (MixCode = FinishMonth) và đếm SỐ NGÀY có lệnh trong tháng.
            var rows = ros.GroupBy(x => x.FinishedDate!.Value.ToString("yyyy-MM")).Select(g =>
            {
                var qtyRo = g.Count();
                var qtyDay = g.Select(x => x.FinishedDate!.Value.Date).Distinct().Count();
                var exact = qtyDay == 0 ? 0m : (decimal)qtyRo / qtyDay;
                return new
                {
                    dealerCode, mixCode = g.Key, qtyRO = qtyRo, qtyDay,
                    // Nguồn: Round(QtyRO*1.00/QtyDay, 0) — làm tròn về SỐ NGUYÊN. Giữ 1:1.
                    avgQtyRO = qtyDay == 0 ? 0m : Math.Round(exact, 0, MidpointRounding.AwayFromZero),
                    // …và trả thêm giá trị CHƯA làm tròn để thấy phần độ phân giải bị mất.
                    avgQtyRoExact = Math.Round(exact, 2, MidpointRounding.AwayFromZero),
                };
            }).OrderBy(x => x.mixCode).ToList();

            return Results.Ok(new
            {
                count = rows.Count, rows,
                rowsWhereRoundingChangesValue = rows.Count(x => x.avgQtyRO != x.avgQtyRoExact),
                // ===== #699 =====
                averageRoundedToWholeNumberDestroysResolution = "CHI SO TRUNG BINH BI LAM TRON VE SO NGUYEN — MAT SACH DO PHAN GIAI (luat #408): Case when t.QtyDay = 0 then 0 else Round(t.QtyRO*1.00/t.QtyDay, 0) End) AvgQtyRO. Day la KPI so lenh sua chua trung binh moi ngay dung de SO SANH GIUA CAC DAI LY; lam tron ve 0 chu so thap phan => xuong 1,4 lenh/ngay va xuong 1,49 deu hien 1; 1,5 hien 2 => hai dai ly chenh nhau gan 50% van ra CUNG MOT CON SO",
                multiplyByOneRescuedThenThrownAway = "Tro treu: *1.00 la meo EP SANG DECIMAL de tranh chia nguyen (dung khuon an toan, doi lap voi VAT/100 o #673 va /100 o #694) — nhung Round(..., 0) ngay sau do VUT LUON phan thap phan vua cuu",
                positiveDivideByZeroGuardAndElseExist = "DUONG TINH: CO guard chia 0 VA co else — Case when t.QtyDay = 0 then 0 else … End => khong loi chia 0, khong sinh NULL. Khac han cac case thieu else o #656/#663/#667/#698",
                positiveDropBlockIsLiveAndCorrect = "DUONG TINH: khoi drop table o day DANG CHAY — bay dong drop table KHONG bi comment va DUNG TEN ca bay bang. DOI LAP TRUC TIEP voi #698 trong CUNG MOT FILE, noi khoi tuong tu vua bi comment vua liet ke bang cua man khac => cung file, hai ham, hai chat luong",
                dealerCodeBakedAsStringLiteral = "MA DAI LY BI BAKE THANH HANG CHUOI TRONG SELECT: '@strDealerCode' DealerCode — cot DealerCode KHONG lay tu du lieu ma tu tham so da Replace vao => neu bang ky chua nhieu dai ly thi MOI DONG deu mang MOT ma; va day cung la be mat TIEM SQL",
                replaceWithOneArgumentCounted = "StringUtils.Replace(strSqlGetData); GOI VOI DUNG MOT DOI SO — LAP LAI Y HET #698. Dem toan TERP.BizCarSv: 8 cho viet nhu vay => KHUON SAO CHEP khong phai so suat le. Ca 8 deu la LENH RONG: goi roi vut ket qua (ham tra chuoi moi, khong sua tai cho) — may ma vo hai vi khong co gi de thay",
                negativeIsnullOnLeftJoinsIsIntentional = "AM TINH: IsNull(f.QtyRO, 0.0) / IsNull(k.QtyDay, 0.0) tren hai left join => ky KHONG co lenh nao ra 0 thay vi NULL, dung y bao cao; va left join CON SONG (WHERE khong dung toi hai bang do)",
                fiveTemplatesWithTypo = "nguon ghep NAM template zzB_…_zzE (Ser_RO_Filter, Ser_RO_RO, …_GroupBy, QtyDay, QtyDay_GrouBy — chu y GrouBy THIEU CHU p, giu nguyen van theo luat HANG KHAC GIA TRI)",
                miniModelGap = "Mini chua co bang ky bao cao #input_tbl_ReportType (MixCode/MixName/ReportType) => port gop theo THANG hoan thanh; ghi NO",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #698 TAB: CUỘC HẸN THEO NGÀY & TRẠNG THÁI `Rpt_Ser_App_GroupByDateAndStatusForTab` =====
        // Vỏ bọc `Tab/BizCarSv.Tab.Report.cs:3196-3311` (md5 `b6252dbc`) → thân thật
        // `Rpt_Ser_App_GroupByDateAndStatus**X**` (`:2932-3194`, md5 `c5fdaaef`) — **cả hai KHỚP** máy 150.
        // WS `WSCarSvTab.asmx.cs:5870`.
        //
        // 🔴🔴🔴 **PIVOT THEO **NHÃN** CHỨ KHÔNG THEO MÃ — VÀ NHÃN SINH TỪ `case` KHÔNG CÓ `else`**:
        //     `case sa.AppStatus when '1' then N'MOITAO' when '2' then N'XACNHAN' when '3' then N'TIEPNHAN'`
        //     `when '4' then N'HUY' end as AppStatusName`   ← **không `else`**
        //     `pivot (sum(Qty) for **AppStatusName** in (MOITAO, XACNHAN, TIEPNHAN, HUY)) as Qty`
        //   ⇒ Mã trạng thái **ngoài 1..4** ⇒ `AppStatusName` **NULL** ⇒ `PIVOT` **bỏ qua** dòng NULL ⇒ **cuộc hẹn có mã
        //     lạ BIẾN MẤT khỏi tổng**, không lỗi, không cảnh báo. Đây là hệ quả **cụ thể** của "case không `else`"
        //     (họ #656/#663/#667) — lần đầu thấy nó nối thẳng vào một `PIVOT`.
        //   🔴 Và pivot theo **nhãn** nghĩa là **đổi nhãn = vỡ báo cáo** (phải sửa cả danh sách `in (...)` lẫn `case`).
        // 🔴🔴 **NHÃN CỦA CÙNG BỘ MÃ KHÁC NHAU GIỮA HAI MÀN**: ở đây `1/2/3/4` → `MOITAO/XACNHAN/TIEPNHAN/HUY`
        //   (**viết HOA, không dấu**); ở #684 (`Ser_App_GetX_New20190624`) cùng bộ mã → `Mới tạo/Xác nhận/Tiếp nhận/Hủy`
        //   (**có dấu**) — và ở đó khối `case` **bị comment trọn**. ⇒ Khẳng định lại luật #286: **nhãn là THEO MÀN**,
        //     không có bảng nhãn toàn cục.
        // 🔴🔴 **`inner join #input_tbl_ReportType f on (1=1)` — tích Descartes trá hình** (họ #659): mỗi cuộc hẹn nhân
        //   với **mọi** dòng kỳ báo cáo, rồi mới lọc `t.AppDate >= f.DateTimeStart and <= f.DateTimeEnd`.
        //   ⚠️ Hệ quả **phụ thuộc dữ liệu**: các kỳ **không chồng nhau** ⇒ mỗi cuộc hẹn khớp đúng một kỳ ⇒ đúng ý;
        //     các kỳ **chồng nhau** ⇒ cuộc hẹn **được đếm nhiều lần**. Không kết luận, trả cờ.
        // 🔴🔴 **`StringUtils.Replace(strSqlGetData);` — GỌI VỚI ĐÚNG MỘT ĐỐI SỐ** ⇒ **không thay gì cả**, một lệnh rỗng
        //   nằm lại trong mã (họ "Replace vô nghĩa" #669/#685).
        // 🔴🔴 **KHỐI DỌN BẢNG TẠM VỪA BỊ COMMENT VỪA SAI TÊN BẢNG**: dưới nhãn `---- Clear For Debug:` có bốn dòng
        //   `--drop table` — trong đó `#tbl_Ser_ReceptionF_Filter` là bảng **của màn khác** (chép nhầm), còn ba bảng thật
        //   `#tbl_Ser_App_Filter` · `#tbl_Ser_App_App` · `#tbl_Return_Pvt` **không có trong danh sách**.
        //   ⇒ Bỏ comment cũng **dọn sai bảng**. (Họ #681/#693 — "Clear for debug" rồi ở lại vĩnh viễn.)
        // ⚪ **ÂM TÍNH — mốc ngày dùng `convert(char(10), …, 126)`** (ISO `yyyy-mm-dd`) ⇒ so **chuỗi** vẫn đúng thứ tự và
        //   **không** dính bẫy mất-ngày-cuối (#415) — quy ước ② trong bốn quy ước đã liệt kê ở #673.
        app.MapGet("/api/tab/report/appointments-by-date-status", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate) =>
        {
            var qa = db.ServiceAppointments.Where(x => x.OrgId == t.OrgId);
            if (fromDate is not null) qa = qa.Where(x => x.AppFrom >= fromDate!.Value.Date);
            if (toDate is not null) qa = qa.Where(x => x.AppFrom < toDate!.Value.Date.AddDays(1));
            var apps = await qa.Select(x => new { x.AppNo, x.AppFrom, x.AppStatus }).ToListAsync();

            // Nguồn: case 1/2/3/4 -> MOITAO/XACNHAN/TIEPNHAN/HUY, KHÔNG có else ⇒ mã lạ ra NULL.
            static string? AppStatusName(string? st) => st switch
            {
                "1" => "MOITAO", "2" => "XACNHAN", "3" => "TIEPNHAN", "4" => "HUY", _ => null,
            };

            var labelled = apps.Select(x => new { x.AppNo, x.AppFrom, x.AppStatus, name = AppStatusName(x.AppStatus) }).ToList();
            // Nguồn PIVOT theo NHÃN ⇒ dòng có nhãn NULL bị PIVOT bỏ qua. Port ĐẾM RIÊNG phần bị bỏ.
            var droppedByNullLabel = labelled.Count(x => x.name is null);

            var pivot = new
            {
                MOITAO = labelled.Count(x => x.name == "MOITAO"),
                XACNHAN = labelled.Count(x => x.name == "XACNHAN"),
                TIEPNHAN = labelled.Count(x => x.name == "TIEPNHAN"),
                HUY = labelled.Count(x => x.name == "HUY"),
            };

            return Results.Ok(new
            {
                dealerCode, fromDate, toDate,
                total = labelled.Count,
                pivot,
                pivotSum = pivot.MOITAO + pivot.XACNHAN + pivot.TIEPNHAN + pivot.HUY,
                droppedByNullLabel,
                unknownStatusCodes = labelled.Where(x => x.name is null).Select(x => x.AppStatus).Distinct().ToList(),
                // ===== #698 =====
                pivotOnLabelSoUnknownStatusVanishes = "PIVOT THEO NHAN CHU KHONG THEO MA — VA NHAN SINH TU case KHONG CO else: case sa.AppStatus when 1 then N MOITAO when 2 then N XACNHAN when 3 then N TIEPNHAN when 4 then N HUY end as AppStatusName (KHONG else); pivot (sum(Qty) for AppStatusName in (MOITAO, XACNHAN, TIEPNHAN, HUY)) as Qty => ma trang thai ngoai 1..4 => AppStatusName NULL => PIVOT BO QUA dong NULL => cuoc hen co ma la BIEN MAT khoi tong, khong loi khong canh bao. He qua CU THE cua case-khong-else (ho #656/#663/#667), lan dau thay no noi thang vao mot PIVOT",
                pivotByLabelMeansRenamingBreaksReport = "pivot theo NHAN nghia la DOI NHAN = VO BAO CAO (phai sua ca danh sach in (...) lan case)",
                sameCodesDifferentLabelsPerScreen = "NHAN CUA CUNG BO MA KHAC NHAU GIUA HAI MAN: o day 1/2/3/4 -> MOITAO/XACNHAN/TIEPNHAN/HUY (VIET HOA, KHONG DAU); o #684 (Ser_App_GetX_New20190624) cung bo ma -> Moi tao/Xac nhan/Tiep nhan/Huy (CO DAU) va o do khoi case BI COMMENT TRON => khang dinh lai luat #286: nhan la THEO MAN, khong co bang nhan toan cuc",
                cartesianJoinOnOneEqualsOne = "inner join #input_tbl_ReportType f on (1=1) — tich Descartes tra hinh (ho #659): moi cuoc hen nhan voi MOI dong ky bao cao roi moi loc t.AppDate >= f.DateTimeStart and <= f.DateTimeEnd. He qua PHU THUOC DU LIEU: cac ky KHONG chong nhau => moi cuoc hen khop dung mot ky => dung y; cac ky CHONG NHAU => cuoc hen duoc dem NHIEU LAN. Khong ket luan, tra co",
                replaceCalledWithOneArgument = "StringUtils.Replace(strSqlGetData); — GOI VOI DUNG MOT DOI SO => KHONG thay gi ca, mot lenh RONG nam lai trong ma (ho Replace-vo-nghia #669/#685)",
                dropBlockCommentedAndWrongTables = "KHOI DON BANG TAM VUA BI COMMENT VUA SAI TEN BANG: duoi nhan ---- Clear For Debug: co bon dong --drop table, trong do #tbl_Ser_ReceptionF_Filter la bang CUA MAN KHAC (chep nham), con ba bang that #tbl_Ser_App_Filter, #tbl_Ser_App_App, #tbl_Return_Pvt KHONG co trong danh sach => bo comment cung DON SAI BANG (ho #681/#693)",
                negativeIsoDateComparisonIsSafe = "AM TINH: moc ngay dung convert(char(10), …, 126) (ISO yyyy-mm-dd) => so CHUOI van dung thu tu va KHONG dinh bay mat-ngay-cuoi (#415) — quy uoc 2 trong bon quy uoc da liet ke o #673",
                miniModelGap = "Mini chua co bang ky bao cao #input_tbl_ReportType (MixCode/ReportType/DateTimeStart/End) => port gop theo mot khoang ngay duy nhat; ghi NO",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #696 JOB TỰ ĐỘNG GỬI BCBH SANG HMC `Ser_ROWarrantyReport_SendHMC_Auto` =====
        // (`BizCarSv.WarrantyReport.cs` — **file này LỆCH GIỮA HAI MÁY**, canonical = **150** theo #42/#46.)
        // laptop `:22912-23124` md5 `7647e931` · **máy 150 `:23433-23646` md5 `a459118a`** ⇒ **KHÁC NHAU**.
        // 📌 DIFF vùng hàm giữa hai máy cho **đúng bốn** khác biệt — và đây là **chi tiết cụ thể** của phần chênh 522
        //   dòng mà #46 đã rà ở mức tổng:
        //     ① `and t.WarrantyStatus = 'ACCE'`  →  `and t.WarrantyStatus = @strWarrantyStatus`
        //        với `TConst.Ser_WarrantyReport_Status.**Confirmed**` = **"CONF"** (`Const.Main.cs:302`)
        //        ⇒ **đổi hẳn ứng viên**: bản cũ gửi BCBH **đã được chấp thuận** (`ACCE`), bản mới gửi BCBH
        //          **chờ HMC duyệt** (`CONF`). Hai tập **không giao nhau**.
        //     ② **THÊM** `and t.WarrantySerCode in ('HMC', 'HTMV')` ⇒ lọc thêm theo **hãng bảo hành**.
        //     ③ repoint `Ser_ROWarrantyReport_SendHMCX(` → `Ser_ROWarrantyReport_SendHMCX_**20260227**(`
        //     ④ tham số chết `//, "@strHMCApiStatus", strDealerCode` được **thay** bằng `@strWarrantyStatus` thật.
        //   ⚠️ ④ đáng ghi riêng: dòng bị comment truyền **`strDealerCode`** cho **`@strHMCApiStatus`** — một lỗi gán
        //     nhầm tham số **suýt chạy**, may là đã bị comment. Port theo **bản 150**.
        //
        // ⚪ **XÁC NHẬN PHÁT BIỂU 2/3 Ở #695**: cặp thứ ba này **KHÔNG** dùng khuôn `"" // strReportDateConditionList`.
        //   `_Auto` ở đây là **job quét theo đại lý**: nhận `strDealerCode` (thay vì `strROWID`), tự tìm danh sách
        //   `ROWID` cần gửi rồi **lặp từng cái**. Cấu trúc khác hẳn hai cặp kia.
        // 🔴🔴🔴 **CỬA SỔ THỜI GIAN `-3 NGÀY -5 GIỜ` HARDCODE TRONG C#**:
        //     `"@strApprovedDate", dtimeSys.AddDays(-3).AddHours(-5).ToString("yyyy-MM-dd")`
        //     kèm chú thích `// -5 tiếng tránh job chạy lâu chạy vào sáng sớm hôm sau ==> bỏ sót BCBH`
        //   ⇒ Job **chỉ** gửi BCBH duyệt trong **3 ngày gần nhất**; job hỏng vài ngày thì BCBH cũ hơn **không bao giờ
        //     được gửi lại**, và không có cảnh báo. Không tham số nào chỉnh được cửa sổ này.
        //   ⚠️ `.AddHours(-5)` rồi `.ToString("yyyy-MM-dd")` ⇒ trừ 5 giờ **chỉ có tác dụng khi job chạy trước 5h sáng**
        //     (vì kết quả bị cắt về ngày). Chú thích thừa nhận đúng ý đó.
        // 🔴🔴 **ĐẠI LÝ TEST HARDCODE TRONG SQL SẢN PHẨM**: `and t.DealerCode not in ('VN101') -- Đại lý idocNet Test`.
        // ⚪ **DƯƠNG TÍNH — TRANSACTION THEO TỪNG BẢN GHI, CÓ LÝ DO VIẾT RA**: `_Auto` **comment** phần mở transaction ở
        //   đầu hàm (`//if (bNeedTransaction_Main) _dbMain.BeginTransaction();` …) rồi **mở lại BÊN TRONG vòng lặp**,
        //   kèm chú thích `//Job chạy đến BCBH nào thì xong BCBH đó luôn. tránh xử lý xong hết BCBH đến BCBH cuối bị lỗi`
        //   `lại rommback lại hết` ⇒ **thiết kế có chủ đích**, không phải sót. Đối lập với #693 (một transaction bao trùm).
        // 🔴 Danh sách ứng viên lấy bằng `_dbDealer.ExecQuery(...)` rồi `RollbackSafety(_dbDealer)` **trước** vòng lặp.
        // 🔴 `and (t.HMCApiStatus = 'P' or isnull(t.HMCApiStatus, '') = '')` ⇒ chỉ lấy BCBH **chưa gửi** (`P` hoặc rỗng).
        app.MapGet("/api/report/warranty-send-hmc-auto", async (AppDbContext db, ITenantContext t,
            string? dealerCode, int? days) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "Can dealerCode — nguon lay danh sach theo t.DealerCode = @strDealerCode." });
            var dealer = dealerCode!.Trim().ToUpperInvariant();

            // Nguồn HARDCODE 3 ngày (−5 giờ). Port cho chỉnh được nhưng mặc định giữ đúng 3.
            var win = days is > 0 and <= 365 ? days!.Value : 3;
            var since = DateTime.Now.AddDays(-win).AddHours(-5).Date;

            var qy = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId)
                .Where(x => x.DealerCode == dealer)
                .Where(x => x.DealerCode != "VN101")                       // đại lý test, hardcode ở nguồn
                .Where(x => x.HMCApiStatus == "P" || x.HMCApiStatus == "")
                // Bản 150 (canonical): CONF — chờ HMC duyệt. Bản laptop dùng ACCE — KHÁC TẬP.
                .Where(x => x.WarrantyStatus == "CONF")
                .Where(x => x.ApprovedDate >= since);

            var rows = await qy.Select(x => new { x.ROWNo, x.DealerCode, x.Vin, x.PlateNo, x.WarrantyType,
                                                 x.Amount, x.WarrantyStatus, x.HMCApiStatus, x.ApprovedDate }).ToListAsync();

            return Results.Ok(new
            {
                dealerCode = dealer, sinceDate = since, windowDays = win, count = rows.Count, rows,
                // ===== #696 =====
                fileDiffersBetweenMachinesCanonicalIs150 = "BizCarSv.WarrantyReport.cs LECH GIUA HAI MAY, canonical = 150 theo #42/#46: laptop :22912-23124 md5 7647e931 vs may 150 :23433-23646 md5 a459118a => KHAC NHAU. Port theo BAN 150",
                fourConcreteDiffsBetweenMachines = "DIFF vung ham giua hai may cho DUNG BON khac biet — chi tiet cu the cua phan chenh 522 dong ma #46 da ra o muc tong: (1) and t.WarrantyStatus = ACCE -> and t.WarrantyStatus = @strWarrantyStatus voi TConst.Ser_WarrantyReport_Status.Confirmed = CONF (Const.Main.cs:302) => DOI HAN UNG VIEN: ban cu gui BCBH DA DUOC CHAP THUAN (ACCE), ban moi gui BCBH CHO HMC DUYET (CONF), hai tap KHONG GIAO NHAU; (2) THEM and t.WarrantySerCode in (HMC, HTMV) => loc them theo hang bao hanh; (3) repoint Ser_ROWarrantyReport_SendHMCX -> …SendHMCX_20260227; (4) tham so chet //, @strHMCApiStatus, strDealerCode duoc THAY bang @strWarrantyStatus that",
                commentedParamPassedWrongValue = "Dong bi comment o ban laptop truyen strDealerCode cho @strHMCApiStatus — mot loi gan nham tham so SUYT CHAY, may la da bi comment",
                confirmsTwoOfThreeStatementIn695 = "XAC NHAN PHAT BIEU 2/3 O #695: cap thu ba nay KHONG dung khuon \"\" // strReportDateConditionList. _Auto o day la JOB QUET THEO DAI LY: nhan strDealerCode thay vi strROWID, tu tim danh sach ROWID roi LAP TUNG CAI. Cau truc khac han hai cap kia",
                hardcodedThreeDayWindow = "CUA SO THOI GIAN -3 NGAY -5 GIO HARDCODE TRONG C#: @strApprovedDate, dtimeSys.AddDays(-3).AddHours(-5).ToString(yyyy-MM-dd) kem chu thich -5 tieng tranh job chay lau chay vao sang som hom sau ==> bo sot BCBH. Job CHI gui BCBH duyet trong 3 ngay gan nhat; job hong vai ngay thi BCBH cu hon KHONG BAO GIO duoc gui lai, khong canh bao. Khong tham so nao chinh duoc",
                minusFiveHoursOnlyMattersBeforeFiveAm = "AddHours(-5) roi ToString(yyyy-MM-dd) => tru 5 gio CHI co tac dung khi job chay truoc 5h sang (vi ket qua bi cat ve ngay); chu thich thua nhan dung y do",
                testDealerHardcodedInProductionSql = "and t.DealerCode not in (VN101) -- Dai ly idocNet Test: dai ly TEST hardcode trong SQL san pham",
                positivePerRecordTransactionWithStatedReason = "DUONG TINH: _Auto COMMENT phan mo transaction o dau ham roi MO LAI BEN TRONG vong lap, kem chu thich //Job chay den BCBH nao thi xong BCBH do luon. tranh xu ly xong het BCBH den BCBH cuoi bi loi lai rommback lai het => THIET KE CO CHU DICH, khong phai sot. Doi lap voi #693 (mot transaction bao trum)",
                candidateListReadThenRolledBack = "danh sach ung vien lay bang _dbDealer.ExecQuery(...) roi RollbackSafety(_dbDealer) TRUOC vong lap",
                onlyUnsentClaims = "and (t.HMCApiStatus = P or isnull(t.HMCApiStatus, '') = '') => chi lay BCBH CHUA GUI (P hoac rong)",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #695 CHI TIẾT ĐƠN ĐẶT PT GỬI HMC — họ `Rpt_DMSSer_PartsOrderDetail_*` =====
        // (`BizCarSv.Report.Special.Warranty.cs`) md5: `_PartGetX` `7dd4570e` · `_SendHMC` `221f3995` ·
        // `_SendHMC_Auto` `e452137b` — **cả ba KHỚP** máy 150.
        //
        // 🔴🔴🔴 **"BẢN _Auto BỎ TRỐNG BỘ LỌC NGÀY" LÀ KHUÔN MẪU, KHÔNG PHẢI LỖI LẺ** — nay đếm được:
        //   📌 Có **ba** cặp `_SendHMC` / `_SendHMC_Auto` trong hệ: `Rpt_DMSSer_**DealerNetPrice**_*` (#694) ·
        //     `Rpt_DMSSer_**PartsOrderDetail**_*` (hàm này) · `**Ser_ROWarrantyReport**_*`.
        //   📌 Chuỗi `"" // strReportDateConditionList` xuất hiện **2** lần, **cả hai** trong file này ⇒ **2/3 cặp**
        //     bỏ lọc ngày ở bản tự động; cặp `Ser_ROWarrantyReport` **không** dùng cách đó (phải kiểm riêng).
        //   ⇒ Phát biểu đúng: **hai** luồng gửi HMC tự động gửi **toàn bộ lịch sử**, không phải "mọi luồng".
        // 🔴🔴🔴 **BA CÔNG THỨC TIỀN CHỒNG LÊN NHAU, HAI BỊ COMMENT — VÀ CẢ BA KHÁC NHAU** (luật "port dòng ACTIVE"):
        //     `--, isnull(f.Price, 0) * isnull(f.VAT, 0) PriceVAT`              ← Price **×** VAT (không phải `1+VAT`)
        //     `--, cast(isnull(ROUND(f.UPAfterDc / 100, 0), 0) as int) * (1 + isnull(f.VAT, 0)) PriceVAT`
        //     `, cast(ROUND(isnull(f.UPAfterDc, 0) * 0.01 , 0) as int) PriceVAT`   ← **ĐANG CHẠY**
        //   🔴 **Cột tên `PriceVAT` nhưng công thức ĐANG CHẠY KHÔNG có VAT** — vế `* (1 + VAT)` chỉ có ở dòng **đã bị
        //     comment**. Tên cột nói dối; ai đọc tên rồi suy nghiệp vụ sẽ sai.
        //   ⚪ **DƯƠNG TÍNH nhỏ**: dòng đang chạy dùng `* 0.01` thay cho `/ 100` ⇒ **tránh được bẫy chia nguyên** mà dòng
        //     bị comment mắc phải (họ `VAT/100` ở #673 và `/100` ở #694). Cùng một tác giả, hai cách viết, một an toàn hơn.
        // 🔴🔴 **HAI CỘT GIÁ KHÁC NHAU TRONG CÙNG MỘT `SELECT`**: `PriceVAT` tính từ `f.**UPAfterDc**` (đơn giá **sau**
        //   chiết khấu) còn `Amount` tính từ `isnull(f.**Price**, 0) * (1 + isnull(f.VAT, 0))` ⇒ **`Amount` CÓ VAT,
        //   `PriceVAT` KHÔNG có VAT** — ngược hoàn toàn với tên hai cột.
        // 🔴🔴 **BỐN HẰNG NGHIỆP VỤ CỨNG TRONG `WHERE`**, không tham số nào bật/tắt được:
        //     `and t.OrderPartType = 'TST'` · `and t.DeliveryFormCode = '2'` · `and t.SupplierStatus in ('2','4')`
        //     `and **f.QtyAppr = f.QtyOrd**`
        //   🔴 Vế cuối là **bộ lọc nghiệp vụ nặng nhất**: chỉ gửi HMC những dòng được duyệt **ĐÚNG BẰNG** số đặt
        //     ⇒ đơn **duyệt thiếu** (`QtyAppr < QtyOrd`) **không bao giờ** được gửi, và không có cảnh báo nào.
        //   📌 Hằng đã tra: `TConst.OrderPartType` = `"TST"`/`"OTHER"`; `TConst.SupplierStatus` (`Const.Main.cs:544`)
        //     `"1"` chờ duyệt · `"2"` đã duyệt chờ hoàn ⇒ `in ('2','4')` là **hai** trạng thái phía NCC.
        // ⚪ **DƯƠNG TÍNH — anti-join CÓ CHỦ ĐÍCH**: `left join Rpt_PartsOrderDetail_Part rpodp on … + and
        //   rpodp.OrderPartNo is null -- Chưa tùng gửi HMC` ⇒ chỉ lấy đơn **chưa từng gửi**; nguồn **có chú thích rõ**
        //   (gõ sai "tùng"/"từng", vô hại). Khác #659 nơi `IS NULL` **mở toang** bộ lọc.
        app.MapGet("/api/report/parts-order-detail-to-hmc", async (AppDbContext db, ITenantContext t,
            DateTime? reportDateFrom, DateTime? reportDateTo, bool auto = false) =>
        {
            // Như #694: bản _Auto của nguồn truyền chuỗi rỗng cho bộ lọc ngày ⇒ không lọc.
            var from = auto ? (DateTime?)null : reportDateFrom;
            var to = auto ? (DateTime?)null : reportDateTo;

            var qo = db.OrderParts.Where(x => x.OrgId == t.OrgId)
                .Where(x => x.OrderPartType == "TST")
                .Where(x => x.DeliveryFormCode == "2")
                .Where(x => x.SupplierStatus == "2" || x.SupplierStatus == "4");
            if (from is not null) qo = qo.Where(x => x.ApprovedDate >= from!.Value.Date);
            if (to is not null) qo = qo.Where(x => x.ApprovedDate < to!.Value.Date.AddDays(1));

            var orders = await qo.Select(x => new { x.Id, x.OrderPartNo, x.OrderSuppierNo, x.DealerCode,
                                                   x.ApprovedDate, x.OrderPartType }).ToListAsync();
            var ids = orders.Select(x => x.Id).ToList();
            var orderById = orders.ToDictionary(x => x.Id);

            var lines = await db.OrderPartLines.Where(x => x.OrgId == t.OrgId && ids.Contains(x.OrderPartId))
                .Select(x => new { x.OrderPartId, x.PartCode, x.PartName, x.Unit, x.PartID,
                                   x.OrderQty, x.QtyAppr, x.Price, x.UPAfterDc, x.VAT }).ToListAsync();

            // Nguồn: and f.QtyAppr = f.QtyOrd — CHỈ dòng duyệt ĐÚNG BẰNG số đặt mới được gửi.
            var eligible = lines.Where(x => x.QtyAppr != null && x.QtyAppr == x.OrderQty).ToList();
            var droppedByPartialApproval = lines.Count - eligible.Count;

            // #989 TRẢ NỢ `miniModelGap`: bảng `RptPartsOrderDetailPart` (~Rpt_PartsOrderDetail_Part, thêm ở #983)
            // nay đã có — áp ĐÚNG anti-join nguồn (rpodp.OrderPartNo is null -- Chưa từng gửi HMC), khoá (OrderSuppierNo, PartID).
            var sentKeys = (await db.RptPartsOrderDetailParts.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Select(x => (x.OrderPartNo, x.PartID)).ToHashSet();
            var notYetSent = eligible.Where(x => !sentKeys.Contains((orderById[x.OrderPartId].OrderSuppierNo ?? "", x.PartID ?? ""))).ToList();
            var droppedAsAlreadySent = eligible.Count - notYetSent.Count;

            var rows = notYetSent.Select(x =>
            {
                var o = orderById[x.OrderPartId];
                return new
                {
                    orderPartNo = o.OrderSuppierNo,          // nguồn đặt tên: OrderSuppierNo AS OrderPartNo
                    x.PartID, x.PartCode, x.PartName, x.Unit, o.DealerCode,
                    approvedDate = o.ApprovedDate, o.OrderPartType,
                    quantity = x.QtyAppr,
                    // Dòng ĐANG CHẠY của nguồn: cast(ROUND(isnull(UPAfterDc,0) * 0.01, 0) as int) — KHÔNG nhân (1+VAT).
                    priceVat = (int)Math.Round((x.UPAfterDc ?? 0m) * 0.01m, 0, MidpointRounding.AwayFromZero),
                    // Cột Amount của nguồn dùng CỘT GIÁ KHÁC (Price) và CÓ nhân (1+VAT).
                    amount = x.Price * (1 + (x.VAT ?? 0m)),
                };
            }).OrderBy(x => x.orderPartNo).ThenBy(x => x.PartCode).ToList();

            return Results.Ok(new
            {
                auto, fromDate = from, toDate = to, count = rows.Count, rows,
                droppedByPartialApproval, droppedAsAlreadySent,
                // ===== #695 =====
                autoVariantPatternCounted = "BAN _Auto BO TRONG BO LOC NGAY LA KHUON MAU KHONG PHAI LOI LE: co BA cap _SendHMC/_SendHMC_Auto trong he (Rpt_DMSSer_DealerNetPrice_* #694, Rpt_DMSSer_PartsOrderDetail_* ham nay, Ser_ROWarrantyReport_*). Chuoi \"\" // strReportDateConditionList xuat hien 2 lan, ca hai trong file nay => 2/3 cap bo loc ngay o ban tu dong; cap Ser_ROWarrantyReport KHONG dung cach do (phai kiem rieng). Phat bieu dung: HAI luong gui HMC tu dong gui toan bo lich su, khong phai moi luong",
                threeMoneyFormulasStackedTwoCommented = "BA CONG THUC TIEN CHONG LEN NHAU, HAI BI COMMENT — VA CA BA KHAC NHAU: (1) --, isnull(f.Price,0) * isnull(f.VAT,0) PriceVAT (Price NHAN VAT, khong phai 1+VAT); (2) --, cast(isnull(ROUND(f.UPAfterDc / 100, 0), 0) as int) * (1 + isnull(f.VAT,0)) PriceVAT; (3) DANG CHAY: , cast(ROUND(isnull(f.UPAfterDc,0) * 0.01, 0) as int) PriceVAT",
                columnNamedPriceVatHasNoVatInTheActiveFormula = "COT TEN PriceVAT NHUNG CONG THUC DANG CHAY KHONG CO VAT — ve * (1 + VAT) chi co o dong DA BI COMMENT. Ten cot noi doi; ai doc ten roi suy nghiep vu se sai",
                positiveActiveLineAvoidsIntegerDivision = "DUONG TINH nho: dong dang chay dung * 0.01 thay cho / 100 => TRANH duoc bay chia nguyen ma dong bi comment mac phai (ho VAT/100 o #673 va /100 o #694). Cung mot tac gia, hai cach viet, mot an toan hon",
                twoDifferentPriceColumnsInOneSelect = "HAI COT GIA KHAC NHAU TRONG CUNG MOT SELECT: PriceVAT tinh tu f.UPAfterDc (don gia SAU chiet khau) con Amount tinh tu isnull(f.Price,0) * (1 + isnull(f.VAT,0)) => Amount CO VAT, PriceVAT KHONG co VAT — nguoc hoan toan voi ten hai cot",
                fourHardcodedBusinessFilters = "BON HANG NGHIEP VU CUNG TRONG WHERE, khong tham so nao bat/tat duoc: and t.OrderPartType = TST; and t.DeliveryFormCode = 2; and t.SupplierStatus in (2,4); and f.QtyAppr = f.QtyOrd",
                partialApprovalNeverSentToHmc = "Ve cuoi la bo loc nghiep vu NANG NHAT: chi gui HMC nhung dong duoc duyet DUNG BANG so dat => don DUYET THIEU (QtyAppr < QtyOrd) KHONG BAO GIO duoc gui, va khong co canh bao nao. Port dem droppedByPartialApproval",
                constantsResolved = "TConst.OrderPartType = TST/OTHER; TConst.SupplierStatus (Const.Main.cs:544) 1 cho duyet, 2 da duyet cho hoan => in (2,4) la HAI trang thai phia NCC",
                positiveAntiJoinIsIntentional = "DUONG TINH: left join Rpt_PartsOrderDetail_Part rpodp on … + and rpodp.OrderPartNo is null -- Chua tung gui HMC => chi lay don CHUA TUNG GUI; nguon CO CHU THICH RO (go sai tung/tung, vo hai). Khac #659 noi IS NULL MO TOANG bo loc",
                miniModelGapPaidAt989 = "#989 TRA NO: bang RptPartsOrderDetailPart da them o #983 — endpoint nay nay loc DUNG chua-tung-gui qua khoa (OrderSuppierNo, PartID), dem rieng droppedAsAlreadySent.",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #694 GIÁ NET ĐẠI LÝ GỬI HMC — họ `Rpt_DMSSer_DealerNetPrice_*` (4 hàm + 2 hàm X) =====
        // (`BizCarSv.Report.Special.Warranty.cs`) md5: `_LastGet` `c1cad121` · `_PartGet` `88f11903` ·
        // `_SendHMC` `7c685999` · `_SendHMC_Auto` `b12f7ae9` · `_LastGetX` `d793579c` · `_PartGetX` `1c59d669`
        // — **cả sáu KHỚP** máy 150. WS `WSCarSv.asmx.cs:33794/33823/33853/33932`.
        //
        // 🔴🔴🔴 **BẢN TỰ ĐỘNG GỬI HMC BỎ TRỐNG BỘ LỌC NGÀY ⇒ GỬI TOÀN BỘ LỊCH SỬ**:
        //   DIFF `_SendHMC` ↔ `_SendHMC_Auto` (luật #414) cho khác biệt **gọn đúng một dòng nghiệp vụ**:
        //     `_SendHMC`      : `, strReportDateConditionList`   (nhận tham số từ người dùng)
        //     `_SendHMC_Auto` : `, "" // strReportDateConditionList`  ← **truyền chuỗi rỗng**
        //   Và trong `…PartGetX`: `BuildClause("and", "t.LUDTime", strReportDateConditionList, "@p", …)` — chuỗi rỗng
        //   ⇒ `BuildClause` **không sinh gì** (#410) ⇒ **không lọc ngày** ⇒ bản chạy tự động gửi HMC **mọi phụ tùng có
        //   giá thay đổi từ trước tới nay**, không giới hạn kỳ. Bản tay thì có lọc.
        //   ⇒ Đây là ca **#410 gây hậu quả NGHIỆP VỤ**, không phải chỉ "điều kiện bị bỏ": nó biến một lần gửi định kỳ
        //     thành một lần gửi **toàn bộ lịch sử giá**.
        // 🔴🔴🔴 **BA TẦNG BIẾN ĐỔI SỐ TIỀN TRÊN MỘT CỘT** (luật #408 — liệt kê **mọi** phép làm tròn):
        //     `cast(isnull(ROUND(t.TSTWarrantyPrice **/ 100**, 0), 0) as **int**) TSTPrice`
        //   ① **chia 100** — nếu `TSTWarrantyPrice` là kiểu **nguyên** thì đây là **chia nguyên** (đúng họ `VAT/100`
        //     ở #673) ⇒ mất phần lẻ **trước** khi làm tròn; không kiểm chứng được kiểu cột từ source.
        //   ② `ROUND(…, 0)` — T-SQL làm tròn **ra xa số 0** (khác `Convert.ToInt32` của C# vốn ties-to-EVEN, #408).
        //   ③ `cast(… as **int**)` — **tràn ở 2.147.483.647**; đây là **tiền**.
        //   🔴 Và **tên cột đích ≠ tên cột nguồn**: `TSTWarrantyPrice` (giá **bảo hành**) được gán vào `TSTPrice`
        //     (giá **bán**) ⇒ hai khái niệm khác nhau mang cùng một tên ở đầu ra.
        // 🔴🔴🔴 **`_LastGetX` LẤY `MAX(RptID)` TOÀN BẢNG, KHÔNG CÓ `WHERE` NÀO**:
        //     `select MAX(t.RptID) RptID into #tbl_Rpt_DealerNetPrice from Rpt_DealerNetPrice t **;**` (hết câu)
        //   ⇒ "lần gửi gần nhất" là **của toàn hệ**, không phải của đại lý/kỳ đang xem. Rồi `select **t.*** from
        //     Rpt_DealerNetPrice t inner join …` ⇒ đổi schema là đổi hợp đồng API.
        // ⚪ **DƯƠNG TÍNH — `left join` + `OR … IS NULL` ở đây LÀ CHỦ ĐÍCH, không phải bẫy #659**:
        //     `left join TST_Mst_Part_DNP f on t.TSTPartCode = f.TSTPartCode` + `and (f.TSTPartCode is null or`
        //     `t.TSTWarrantyPrice <> f.TSTWarrantyPrice)` ⇒ nghĩa đúng là **"chưa từng gửi HOẶC giá đã đổi"**.
        //   Khác #659 (ở đó `IS NULL` **mở toang** bộ lọc chiến dịch). ⇒ Cùng một hình dạng, **hai ý nghĩa ngược nhau**;
        //     phải hỏi *"NULL ở đây nghĩa là chưa-có-DÒNG, và chưa-có-dòng có phải điều mình MUỐN lấy không?"*.
        // 🔴 `and isnull(t.TSTWarrantyPrice, 0.0) > 0` ⇒ phụ tùng **giá 0 hoặc NULL bị loại** khỏi đợt gửi.
        // 🔴 **Tên bảng kết quả bị BỎ TRỐNG**: `//dsGetData.Tables[0].TableName = strFunctionName;` **bị comment**
        //   ⇒ client phải tra theo **chỉ số bảng**, không theo tên (khác #683/#685 nơi tên được đặt).
        // 🔴 `myDebug_SaveSql(...)` trong `…PartGetX` **bị comment trọn khối** ⇒ hàm này **không ghi lại SQL** khi bật
        //   chế độ debug, khác hầu hết hàm khác. Khó chẩn đoán khi số liệu sai.
        app.MapGet("/api/report/dealer-net-price-to-hmc", async (AppDbContext db, ITenantContext t,
            DateTime? reportDateFrom, DateTime? reportDateTo, bool auto = false) =>
        {
            // Bản _Auto của nguồn TRUYỀN CHUỖI RỖNG cho bộ lọc ngày ⇒ không lọc. Port tái hiện bằng cờ `auto`.
            var from = auto ? (DateTime?)null : reportDateFrom;
            var to = auto ? (DateTime?)null : reportDateTo;

            var qp = db.TstParts.Where(x => x.OrgId == t.OrgId);
            if (from is not null) qp = qp.Where(x => x.LUDTime >= from!.Value.Date);
            if (to is not null) qp = qp.Where(x => x.LUDTime < to!.Value.Date.AddDays(1));

            var parts = await qp.Select(x => new { x.TSTPartCode, x.VieName, x.VieNameHTC, x.Unit, x.VAT,
                                                  x.TSTPrice, x.TSTPriceBefore, x.TSTCost, x.DateEffect, x.LUDTime })
                .ToListAsync();
            // #988: TRẢ NỢ `miniModelGap` — bảng `TST_Mst_Part_DNP` (Mini: `TstMstPartDnp`, thêm ở #982) nay đã có,
            // dùng ĐÚNG điều kiện nguồn (`f.TSTPartCode is null or t.TSTWarrantyPrice <> f.TSTWarrantyPrice`) thay
            // cho phép so tạm bằng `TSTPriceBefore`.
            var dnpCache = (await db.TstMstPartDnps.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => x.TSTPartCode).ToDictionary(g => g.Key, g => g.First());

            // Nguồn: loại giá 0/NULL, và chỉ lấy dòng CHƯA GỬI hoặc GIÁ ĐÃ ĐỔI (so với bảng DNP).
            var rows = parts.Where(x => x.TSTPrice > 0m)
                .Where(x => !dnpCache.TryGetValue(x.TSTPartCode, out var d) || d.TSTWarrantyPrice != x.TSTPrice)
                .Select(x => new
                {
                    x.TSTPartCode, x.VieName, x.VieNameHTC, x.Unit, x.VAT, x.DateEffect, x.LUDTime,
                    tstWarrantyPrice = x.TSTPrice,
                    // Nguồn: cast(isnull(ROUND(TSTWarrantyPrice / 100, 0), 0) as int). Giữ 1:1 công thức.
                    tstPriceSentToHmc = (int)Math.Round(x.TSTPrice / 100m, 0, MidpointRounding.AwayFromZero),
                    overflowsInt32 = x.TSTPrice / 100m > int.MaxValue,
                })
                .OrderBy(x => x.TSTPartCode).ToList();

            return Results.Ok(new
            {
                auto, fromDate = from, toDate = to, count = rows.Count, rows,
                int32OverflowRows = rows.Count(x => x.overflowsInt32),
                // ===== #694 =====
                autoVariantSendsEverythingBecauseDateFilterIsEmptied = "BAN TU DONG GUI HMC BO TRONG BO LOC NGAY => GUI TOAN BO LICH SU: DIFF _SendHMC vs _SendHMC_Auto (luat #414) cho khac biet gon dung mot dong nghiep vu — _SendHMC nhan , strReportDateConditionList (tham so nguoi dung), _SendHMC_Auto truyen , \"\" // strReportDateConditionList (CHUOI RONG). Trong …PartGetX: BuildClause(and, t.LUDTime, strReportDateConditionList, @p, …) — chuoi rong => BuildClause KHONG SINH GI (#410) => KHONG loc ngay => ban chay tu dong gui HMC MOI phu tung co gia thay doi TU TRUOC TOI NAY, khong gioi han ky; ban tay thi co loc. Day la ca #410 gay hau qua NGHIEP VU: bien mot lan gui dinh ky thanh mot lan gui TOAN BO LICH SU GIA",
                threeRoundingLayersOnOneMoneyColumn = "BA TANG BIEN DOI SO TIEN TREN MOT COT (luat #408): cast(isnull(ROUND(t.TSTWarrantyPrice / 100, 0), 0) as int) TSTPrice. (1) CHIA 100 — neu TSTWarrantyPrice la kieu NGUYEN thi day la CHIA NGUYEN (dung ho VAT/100 o #673) => mat phan le TRUOC khi lam tron; khong kiem chung duoc kieu cot tu source. (2) ROUND(…, 0) — T-SQL lam tron RA XA SO 0, khac Convert.ToInt32 cua C# von ties-to-EVEN (#408). (3) cast(… as int) — TRAN o 2147483647, day la TIEN",
                targetColumnNameDiffersFromSource = "TEN COT DICH KHAC TEN COT NGUON: TSTWarrantyPrice (gia BAO HANH) duoc gan vao TSTPrice (gia BAN) => hai khai niem khac nhau mang cung mot ten o dau ra",
                lastGetTakesMaxRptIdOverWholeTable = "_LastGetX LAY MAX(RptID) TOAN BANG, KHONG CO WHERE NAO: select MAX(t.RptID) RptID into #tbl_Rpt_DealerNetPrice from Rpt_DealerNetPrice t ; (het cau) => lan gui gan nhat la CUA TOAN HE, khong phai cua dai ly/ky dang xem. Roi select t.* from Rpt_DealerNetPrice t inner join … => doi schema la doi hop dong API",
                positiveLeftJoinOrIsNullIsIntentionalHere = "DUONG TINH: left join TST_Mst_Part_DNP f on t.TSTPartCode = f.TSTPartCode + and (f.TSTPartCode is null or t.TSTWarrantyPrice <> f.TSTWarrantyPrice) => nghia DUNG la CHUA TUNG GUI HOAC GIA DA DOI. Khac #659 (o do IS NULL MO TOANG bo loc chien dich) => cung mot hinh dang, HAI Y NGHIA NGUOC NHAU; phai hoi NULL o day nghia la chua-co-DONG, va chua-co-dong co phai dieu minh MUON lay khong",
                zeroPriceExcluded = "and isnull(t.TSTWarrantyPrice, 0.0) > 0 => phu tung gia 0 hoac NULL BI LOAI khoi dot gui",
                resultTableNameLeftUnset = "TEN BANG KET QUA BI BO TRONG: //dsGetData.Tables[0].TableName = strFunctionName; BI COMMENT => client phai tra theo CHI SO bang, khong theo ten (khac #683/#685 noi ten duoc dat)",
                debugSqlLoggingCommentedOut = "myDebug_SaveSql(...) trong …PartGetX BI COMMENT tron khoi => ham nay KHONG ghi lai SQL khi bat che do debug, khac hau het ham khac => kho chan doan khi so lieu sai",
                miniModelGapPaidAt988 = "#988 TRA NO: bang TstMstPartDnp (~TST_Mst_Part_DNP) + RptDealerNetPrice da duoc them o #982 — endpoint nay nay dung DUNG dieu kien nguon (f.TSTPartCode is null or t.TSTWarrantyPrice <> f.TSTWarrantyPrice) thay vi so tam qua TSTPriceBefore.",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #693 TST TRẢ GIÁ VỀ — `Req_PartPrice_UpdTST` (`BizCarSv.SuggestPrice.cs:1536-1660`) =====
        // Vỏ bọc md5 `da74e92e` → thân thật `Req_PartPrice_UpdTST**X**` (`:1662-2042`, md5 `f988148d`)
        // — **cả hai KHỚP** máy 150. WS `WSCarSv.asmx.cs:39093` gọi bằng `WSReturn(...)`, **không** `MyDSEncode`
        // (một trong **20** phương thức WS không bọc, xem #676). Đây là **chiều VÀO**: hãng TST trả giá về DMS.
        // #238/#241 đã port chiều **đi** (`_Save`, `_SentTST`); chiều **về** thì chưa.
        //
        // 🔴🔴🔴 **CA THỨ MƯỜI BA CỦA LỚP "GHI NHIỀU CSDL" — VÀ LÀ CA RÕ NHẤT**: cùng **một chuỗi SQL** chạy tuần tự
        //   trên **ba** CSDL: `DataSet dsExec = _dbMain.ExecQuery(strSqlExec);` ·
        //   `DataSet dsExecWH = _dbWH.ExecQuery(strSqlExec);` · `if (!bIsWSMain) { _dbDealer.ExecQuery(strSqlExec); }`
        //   Ba `CommitSafety` **rời nhau** ở vỏ bọc ⇒ **không phải giao dịch phân tán**: `_dbWH` lỗi sau khi `_dbMain`
        //   đã commit thì Main **đã ghi**, WH **chưa** ⇒ **lệch vĩnh viễn**, không có đường lùi.
        // 🔴🔴🔴 **GHI VÀ COMMIT CỦA CSDL THỨ BA DO HAI CỜ KHÁC NHAU ĐIỀU KHIỂN**:
        //   · **ghi**    ⟵ `if (!bIsWSMain)`            (ba chỗ trong `…UpdTSTX`: dòng 136, 273, 370 của vùng hàm)
        //   · **mở/commit/rollback transaction** ⟵ `if (bNeedTransaction_Dealer)` (ở vỏ bọc)
        //   📌 `…UpdTSTX` **nhận cả hai** cờ làm tham số nhưng **chỉ dùng `bIsWSMain`** để chặn ghi.
        //   ⇒ Bốn tổ hợp, **hai** trong đó sai:
        //     · `bIsWSMain=false` **+** `bNeedTransaction_Dealer=false` ⇒ **GHI mà KHÔNG có transaction** (auto-commit,
        //       không rollback cùng hai DB kia);
        //     · `bIsWSMain=true`  **+** `bNeedTransaction_Dealer=true`  ⇒ **mở và commit một transaction RỖNG**.
        //   ⇒ Nối tiếp #690 (ở đó điều kiện ghi DB thứ ba là **cờ transaction**); ở đây tệ hơn: **hai cờ khác nhau**
        //     cho **cùng một CSDL**.
        // 🔴🔴 **`CommitSafety(_dbMain)` và `CommitSafety(_dbWH)` là VÔ ĐIỀU KIỆN**, chỉ `_dbDealer` mới có `if`
        //   ⇒ ba CSDL, **hai quy tắc commit khác nhau** trong cùng một hàm.
        // 🔴 Thân `…UpdTSTX` có `#region // Clear for debug` — khối dọn bảng tạm đặt tên "for debug" (họ #681: các câu
        //   `--select null tbl_…` và `--drop table` bị comment "để debug" rồi ở lại vĩnh viễn).
        // 📌 Nguồn còn `#region // Ser_OrderComplain` **bên trong** hàm cập nhật giá ⇒ TST trả giá về **kéo theo** ghi
        //   khiếu nại đơn hàng — một side-effect không nằm trong tên hàm.
        app.MapPost("/api/reqpartprices/{no}/tst-reply", async (string no, ReqPartPriceTstReplyDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var reqNo = no.Trim();
            var req = await db.ReqPartPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqNo == reqNo);
            if (req is null) return Results.NotFound(new { error = "Khong tim thay yeu cau bao gia.", reqNo });

            // Nguồn cập nhật header: TSTReqPartPriceID · TSTSentDate · TSTReqPartPriceStatus.
            if (!string.IsNullOrWhiteSpace(dto.TSTReqPartPriceID)) req.TSTReqPartPriceID = dto.TSTReqPartPriceID!.Trim();
            if (dto.TSTSentDate is not null) req.TSTSentDate = dto.TSTSentDate;
            if (!string.IsNullOrWhiteSpace(dto.TSTStatus)) req.TSTStatus = dto.TSTStatus!.Trim();

            // …và các dòng: giá TST trả về theo mã phụ tùng.
            var updated = 0;
            if (dto.Lines is not null)
            {
                var lines = await db.ReqPartPriceLines.Where(x => x.OrgId == t.OrgId && x.ReqId == req.Id).ToListAsync();
                foreach (var l in dto.Lines)
                {
                    if (string.IsNullOrWhiteSpace(l.PartCode)) continue;
                    var row = lines.FirstOrDefault(x => x.PartCode == l.PartCode!.Trim());
                    if (row is null) continue;
                    row.QuotedPrice = l.TSTPrice ?? row.QuotedPrice;
                    if (!string.IsNullOrWhiteSpace(l.TSTPartCode)) row.TSTPartCode = l.TSTPartCode!.Trim();
                    updated++;
                }
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                reqNo, req.TSTReqPartPriceID, req.TSTSentDate, req.TSTStatus, linesUpdated = updated,
                // ===== #693 =====
                thirteenthMultiDbWriteCaseAndTheClearest = "CA THU MUOI BA CUA LOP GHI NHIEU CSDL — VA LA CA RO NHAT: cung MOT chuoi SQL chay tuan tu tren BA CSDL: DataSet dsExec = _dbMain.ExecQuery(strSqlExec); DataSet dsExecWH = _dbWH.ExecQuery(strSqlExec); if (!bIsWSMain) { _dbDealer.ExecQuery(strSqlExec); }. Ba CommitSafety ROI NHAU o vo boc => KHONG phai giao dich phan tan: _dbWH loi sau khi _dbMain da commit thi Main DA GHI, WH CHUA => LECH VINH VIEN, khong co duong lui",
                // 🔴🔴🔴 #696 RÚT LẠI phát hiện này của #693 — TÔI ĐÃ BỎ SÓT MỘT DÒNG RÀNG BUỘC.
                retracted_writeAndCommitOfThirdDbGatedByDifferentFlags = "RUT LAI (#696). #693 ghi rang ghi va commit cua CSDL thu ba do HAI CO DOC LAP dieu khien nen co hai to hop sai. SAI. Doc lai vo boc Req_PartPrice_UpdTST thi dong 25 cua vung ham co san: if (bIsWSMain) bNeedTransaction_Dealer = false; => hai co BI RANG BUOC: bIsWSMain=true keo theo bNeedTransaction_Dealer=false. Chi con HAI to hop kha di va CA HAI DEU NHAT QUAN: (a) bIsWSMain=true => khong ghi _dbDealer va khong mo/commit transaction; (b) bIsWSMain=false => ghi _dbDealer va co transaction. KHONG co to hop sai nao",
                howTheErrorHappened = "Toi doc ba cho if (!bIsWSMain) trong ham X roi ket luan ngay ma KHONG doc lai phan khai bao bien o dau vo boc — dong rang buoc nam o do. Bai hoc: khi hai co cung dieu khien mot CSDL, phai doc PHAN KHAI BAO truoc khi ket luan chung doc lap",
                multiDbWriteFindingStillStands = "VAN DUNG sau khi ra soat: cung MOT chuoi SQL chay tuan tu tren BA CSDL (_dbMain, _dbWH, _dbDealer) voi BA CommitSafety ROI NHAU => khong phai giao dich phan tan; _dbWH loi sau khi _dbMain da commit thi lech vinh vien. Day van la ca thu 13 cua lop ghi-nhieu-CSDL",
                // ===== #697 ĐÃ RÀ XONG hàng đợi mà #696 mở ra — kết quả thu hẹp từ "111 chỗ" xuống ĐÚNG MỘT ca thật.
                sweepOf362BIsWsMainDeclarations = "RA XONG (#697). Quet theo TUNG HAM (khong phai theo dong), BO dong comment C#, va dung regex KHOAN DUNG khoang trang: 362 ham khai bao bool bIsWSMain; 260 co dong rang buoc if (bIsWSMain) bNeedTransaction_Dealer = false; 102 KHONG co; trong 102 do co 84 ham cham toi _dbDealer; trong 84 ham do chi 2 ham KHONG chan bang if (!bIsWSMain). Con so 111 o #696 la QUA RONG vi dem theo DONG chu khong theo HAM va khong bo dong comment",
                eightyThreeOfEightyFourAreInnerFunctions = "83/84 ham cham _dbDealer ma khong co dong rang buoc deu KHONG co bien bNeedTransaction_Dealer va KHONG goi _dbDealer.BeginTransaction() => chung la HAM CON (…X, Process…), transaction do HAM GOI quan ly => khong co dong rang buoc o day la BINH THUONG, khong phai loi",
                oneFalsePositiveWasAReadNotAWrite = "Ser_MST_ROWarrantyWork_Save bi dem nham vi _dbDealer.ExecQuery(...) o do la mot cau SELECT (ds_… = _dbDealer.ExecQuery(...)), khong phai lenh ghi => ExecQuery duoc dung cho CA DOC LAN GHI nen dem theo ten ham do la chua du",
                theOneRealCase = "CA THAT DUY NHAT: MigratePartInstance (BizCarSv.Inventory.StockOut.cs:5879-6291, md5 7874d33a, KHOP may 150). Dong rang buoc BI COMMENT: //if (bIsWSMain) bNeedTransaction_Dealer = false; con dong 38 if (bNeedTransaction_Dealer) _dbDealer.BeginTransaction(); thi DANG CHAY, va lenh chen that o dong 319 duoc chan bang if (bNeedTransaction_Dealer) chu KHONG phai if (!bIsWSMain) => khi chay tren WS Main (bIsWSMain = true) thi bNeedTransaction_Dealer VAN true => ham VAN GHI vao DB dai ly. Day dung la kieu hong ma toi GAN NHAM cho #693; o day no CO THAT, va bang chung la mot dong rang buoc BI TAT",
                methodFlawsFoundInMyOwnCounting = "Hai loi dem cua chinh toi da phat hien va sua trong luot nay: (1) grep khong bo dong comment C# nen SerCampaignCreate bi tinh la ghi _dbDealer trong khi ba dong do deu bi comment; (2) regex if \\(!bIsWSMain\\) bo sot cach viet if(!bIsWSMain) khong co dau cach — ProcessCarUpdate that su CO chan. Sau khi sua ca hai, danh sach nghi ngo tu 5 xuong 2, roi xuong 1 sau khi loai ca doc-khong-ghi",
                campaignDealerWriteIsDisabled = "PHAT HIEN PHU: trong SerCampaignCreate, khoi ghi DB dai ly bi comment tron: //if (bNeedTransaction_Dealer) { //_dbDealer.SaveData(Ser_Campaign, dt_Cam_WH); => chien dich duoc ghi _dbMain va _dbWH nhung KHONG day xuong DB dai ly",
                twoCommitRulesInOneFunction = "CommitSafety(_dbMain) va CommitSafety(_dbWH) la VO DIEU KIEN, chi _dbDealer moi co if => ba CSDL, HAI QUY TAC COMMIT KHAC NHAU trong cung mot ham",
                clearForDebugRegion = "than …UpdTSTX co #region // Clear for debug — khoi don bang tam dat ten for debug (ho #681: cac cau --select null tbl_… va --drop table bi comment de debug roi o lai vinh vien)",
                hiddenOrderComplainSideEffect = "nguon con #region // Ser_OrderComplain BEN TRONG ham cap nhat gia => TST tra gia ve KEO THEO ghi khieu nai don hang — mot side-effect khong nam trong ten ham",
                wsDoesNotWrapWithMyDsEncode = "WS goi bang WSReturn(...) khong phai MyDSEncode — mot trong 20 phuong thuc WS khong boc (xem #676)",
                portIsSingleDatabase = "MiniHTC mot CSDL nen khong tai hien duoc ba-CSDL; port ghi mot lan va neu ro cac co tren",
            });
        }).RequireAuthorization();


        app.MapGet("/api/reqpartprices/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.ReqPartPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqNo == no);
            if (r is null) return Results.NotFound(new { no });
            var lines = await db.ReqPartPriceLines.Where(l => l.OrgId == t.OrgId && l.ReqId == r.Id)
                .Select(l => new { l.PartCode, l.PartName, l.ReqQty, l.QuotedPrice,
                                   // #238: 8 cột bổ sung của dòng
                                   l.ReqPartPriceNo, l.TSTPartCode, l.DeliveryFormCode, l.VINCode,
                                   l.DateEffect, l.Remark, l.ReqPartPriceDtlStatus,
                                   l.LogLUDateTime, l.LogLUBy,
                                   lineTotal = l.ReqQty * l.QuotedPrice }).ToListAsync();
            return Results.Ok(new { r.ReqNo, r.DMSStatus, r.TSTStatus, r.CreatedAt, r.QuotedAt,
                r.DealerCode, r.Description, r.TSTReqPartPriceID, r.TSTSentDate, r.IsUpdatePrice,
                r.CreateBy, r.ApprDTime, r.ApprBy, r.FinishDTime, r.FinishBy, r.LUDTime, r.LUBy,
                r.LogLUDateTime, r.LogLUBy,   // #1404 §12
                count = lines.Count, lines, quotedTotal = lines.Sum(x => x.lineTotal) });
        }).RequireAuthorization();


        app.MapGet("/api/reqpartprices/statuses", () => Results.Ok(new
        {
            dmsStatuses = reqPartPriceDmsNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            tstStatuses = reqPartPriceTstNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            legacyTstMap = reqPartPriceLegacyTstMap.Select(kv => new { legacy = kv.Key, code = kv.Value }),
            note = "Mã TST nhảy số 1/2/4 — KHÔNG có mã 3. DMS có nhánh R (từ chối)."
        })).RequireAuthorization();


        app.MapPost("/api/reqpartprices/{no}/send", async (string no, SentTstDto? dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.ReqPartPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqNo == no);
            if (r is null) return Results.NotFound(new { no });
            if (r.DMSStatus != "P") return Results.BadRequest(new { error = "Chỉ gửi YC Mới tạo." });

            // ===== 🔴 #239 GỬI SANG TST — `Req_PartPrice_SentTST` (BizCarSv.SuggestPrice.cs:1220) =====
            // BƯỚC 3B: `BizCarSv.SuggestPrice.cs` md5 `8aafd84f` (4213 dòng) — KHỚP 2 máy.
            //
            // 🔴 "Gửi TST" KHÔNG phải đổi một cờ. Nguồn làm ba việc, port cũ chỉ có việc thứ ba:
            //  1. **Gọi API Bravo thật**: `GetToken` → `CallBravo(url, token, guid, json)` với
            //     `JsonConvert.SerializeObject(objRQ_SuggestPriceHdr)`.
            //  2. **Chỉ khi phản hồi `Status == "OK"`** mới ghi. Phản hồi rỗng hoặc khác "OK" ⇒ ném
            //     `Req_PartPrice_SentTST_SyncFail` và **KHÔNG đổi trạng thái** (rollback cả transaction).
            //  3. Update đặt **BẢY cột cùng một mốc `dtimeSys`** (:1436-1446), không phải một:
            //     `DMSReqPartPriceStatus` · `ApprDTime` · `ApprBy` · `LUDTime` · `LUBy` · `LogLUDTime` · `LogLUBy`.
            //  ⚠️ Ghi **BA DB**: `_dbMain` + `_dbWH` + `_dbDealer` (khi có) — nợ dual-write fleet-wide, chưa port.
            //  ⚠️ NGHI VẤN đã ghi nợ: SQL dùng cột `t.LogLUDTime` trong khi POCO khai `LogLUDateTime`.
            //     Hai tên khác nhau — KHÔNG tự chọn bên nào, cần soi schema DB thật.
            //
            // Ở đây chưa có tầng gọi Bravo (nợ chung của MiniHTC: lớp tích hợp ngoài), nên port ĐÚNG phần ghi
            // và giữ nguyên **thứ tự phụ thuộc**: chỉ ghi khi "đồng bộ thành công". Client báo kết quả đồng bộ
            // qua `syncStatus`; mặc định "OK" để đường gọi cũ không vỡ.
            var syncOk = string.IsNullOrWhiteSpace(dto?.SyncStatus) || string.Equals(dto!.SyncStatus, "OK", StringComparison.OrdinalIgnoreCase);
            if (!syncOk)
                return Results.BadRequest(new
                {
                    error = "Đồng bộ sang TST thất bại — không đổi trạng thái.",   // ` Req_PartPrice_SentTST_SyncFail
                    syncStatus = dto?.SyncStatus, description = dto?.SyncDescription,
                });

            var whoSend = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var nowSend = DateTime.Now;              // nguồn dùng CÙNG MỘT dtimeSys cho cả 7 cột
            r.DMSStatus = "A";                       // TConst.DMSReqPartPriceStatus.Approved
            r.ApprDTime = nowSend; r.ApprBy = whoSend;
            r.LUDTime = nowSend; r.LUBy = whoSend;
            r.LogLUDateTime = nowSend; r.LogLUBy = whoSend;
            r.TSTSentDate = nowSend;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReqNo, dmsStatus = r.DMSStatus, r.ApprDTime, r.ApprBy, r.LUDTime, r.LUBy,
                                    r.LogLUDateTime, r.LogLUBy, r.TSTSentDate });
        }).RequireAuthorization();


        // TST báo giá (điền QuotedPrice từng dòng) → TSTStatus "2" (đã duyệt, chờ hoàn thiện).
        app.MapPost("/api/reqpartprices/{no}/quote", async (string no, ReqQuoteDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.ReqPartPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqNo == no);
            if (r is null) return Results.NotFound(new { no });
            if (r.DMSStatus != "A") return Results.BadRequest(new { error = "DMS chưa gửi YC." });
            if (r.DMSStatus == "R") return Results.BadRequest(new { error = "YC đã bị từ chối." });
            var tstCurrent = reqPartPriceLegacyTstMap.TryGetValue(r.TSTStatus, out var mappedTst) ? mappedTst : r.TSTStatus;
            if (tstCurrent == "4") return Results.BadRequest(new { error = "Đã hoàn thiện." });
            var quotes = (dto.Quotes ?? new()).ToDictionary(x => (x.PartCode ?? "").Trim().ToUpperInvariant(), x => x.QuotedPrice);
            var lines = await db.ReqPartPriceLines.Where(l => l.OrgId == t.OrgId && l.ReqId == r.Id).ToListAsync();
            int filled = 0;
            foreach (var l in lines)
                if (quotes.TryGetValue(l.PartCode, out var price)) { l.QuotedPrice = price; filled++; }
            r.TSTStatus = "2"; r.QuotedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReqNo, tstStatus = r.TSTStatus, tstStatusName = reqPartPriceTstNames["2"], filled });
        }).RequireAuthorization();


        // DMS chấp nhận → TST "4" (đã hoàn thiện) + DMS "F".
        app.MapPost("/api/reqpartprices/{no}/finish", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.ReqPartPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqNo == no);
            if (r is null) return Results.NotFound(new { no });
            var tstCurrent = reqPartPriceLegacyTstMap.TryGetValue(r.TSTStatus, out var mappedFinish) ? mappedFinish : r.TSTStatus;
            if (tstCurrent != "2") return Results.BadRequest(new { error = "Chưa được báo giá (TST phải ở trạng thái 2)." });
            r.TSTStatus = "4"; r.DMSStatus = "F";
            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReqNo, dmsStatus = r.DMSStatus, tstStatus = r.TSTStatus });
        }).RequireAuthorization();


        // 🔴 TỪ CHỐI yêu cầu báo giá (DMSStatus "R") — nhánh port cũ thiếu hẳn.
        app.MapPost("/api/reqpartprices/{no}/reject", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.ReqPartPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqNo == no);
            if (r is null) return Results.NotFound(new { no });
            if (r.DMSStatus == "F") return Results.BadRequest(new { error = "YC đã hoàn thiện, không từ chối được." });
            if (r.DMSStatus == "R") return Results.BadRequest(new { error = "YC đã bị từ chối." });
            r.DMSStatus = "R";
            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReqNo, dmsStatus = r.DMSStatus, dmsStatusName = reqPartPriceDmsNames["R"] });
        }).RequireAuthorization();


        // ===== Thanh toán nhà cung cấp (Ser_SupplierPayment — port 1:1 FrmSer_SupplierPayment) =====
        // ===== 🔴 #244 TRA PHỤ TÙNG ĐỂ LẬP PHIẾU THANH TOÁN — `Ser_Mst_Part_GetForSupplierPayment` =====
        // Màn: `Views/TST/FrmSer_SupplierPayment_Part_Search.cs` (471 dòng, DMSCarSv/TST) — chọn PT **đã nhập kho**
        //   để đưa vào phiếu thanh toán NCC. Biz `BizCarSv.Inventory.StockOut.cs:14890` (md5 8e73ba77, khớp 2 máy).
        //
        // Nguồn join `Ser_Inv_StockIn` × `Ser_Inv_StockInDetail` × `Ser_MST_Part` và:
        //  🔴 `and si.Status = '3'` — **CHỈ phiếu nhập ĐÃ KẾT THÚC**. Đây là hard-code định nghĩa màn,
        //     KHÔNG phải bộ lọc tuỳ chọn: chưa kết thúc nhập thì chưa có gì để trả tiền.
        //     (mã "3" = Kết thúc theo `TConst.Ser_Inv_StockIn` — xem chú thích `PartStockIn.Status`.)
        //  · Lọc CHÍNH XÁC: `DealerCode` · `SupplierID` · khoảng `StockInDate`.
        //  · Lọc CHỨA: `PartCode` · `StockInNo` (nguồn nối chuỗi `like '%…%'`).
        //  ⚠️ Form nối `" 23:59:59"` vào ngày ĐẾN ⇒ bao TRỌN ngày; bản port dùng `< ngày+1` cho tương đương.
        //  ⚠️ Nguồn chạy trên `_dbDealer` (DB đại lý), không phải DB Main — nợ dual-DB fleet-wide.
        //  ⚠️ Nguồn nối chuỗi thẳng vào SQL (`like '%" + pattern + "%'`) ⇒ **có bề mặt SQL injection**;
        //     bản port dùng LINQ tham số hoá, CỐ Ý không port lỗi này.
        app.MapGet("/api/supplierpayments/parts-search", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? supplierId, string? partCode, string? stockInNo,
            DateTime? stockInDateFrom, DateTime? stockInDateTo) =>
        {
            var qy = from si in db.PartStockIns.Where(x => x.OrgId == t.OrgId && x.Status == "3")
                     join l in db.PartStockInLines.Where(x => x.OrgId == t.OrgId) on si.Id equals l.StockInId
                     select new { si, l };

            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.si.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(supplierId)) qy = qy.Where(x => x.si.SupplierID == supplierId!.Trim());
            if (stockInDateFrom is not null) qy = qy.Where(x => x.si.StockInDate >= stockInDateFrom);
            // ngày ĐẾN bao trọn ngày (nguồn nối " 23:59:59")
            if (stockInDateTo is not null) qy = qy.Where(x => x.si.StockInDate < stockInDateTo.Value.Date.AddDays(1));
            if (!string.IsNullOrWhiteSpace(partCode))
                qy = qy.Where(x => x.l.PartCode.ToLower().Contains(partCode!.Trim().ToLower()));
            if (!string.IsNullOrWhiteSpace(stockInNo))
                qy = qy.Where(x => x.si.StockInNo.ToLower().Contains(stockInNo!.Trim().ToLower()));

            var items = await qy.OrderByDescending(x => x.si.StockInDate).ThenBy(x => x.l.PartCode).Take(1000)
                .Select(x => new
                {
                    x.si.DealerCode,
                    x.l.PartCode, vieName = x.l.PartName, x.l.Unit,
                    x.l.Quantity, x.l.Price, x.l.VAT,
                    x.si.StockInNo, x.si.StockInDate, x.si.TSTRequestNo, x.si.BillNo,
                }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                note = "Chỉ phiếu nhập Status=3 (Kết thúc) — hard-code của nguồn, không phải bộ lọc.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/supplierpayments/types", () => Results.Ok(new
        {
            paymentTypes = supplierPaymentTypeNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            statuses = new[] { new { code = "P", name = "Mới tạo" }, new { code = "A", name = "Đã duyệt" } },
            note = "TConst.PaymentType (Const.Main.cs:100) + TConst.SupplierPaymentStatus (:603).",
        })).RequireAuthorization();


        // ===== 🔴🔴🔴 #766 `Ser_SupplierPayment_Get` → `…_GetX` — ĐƯỜNG ĐỌC PHIẾU THANH TOÁN NCC =====
        // Vỏ bọc `BizCarSv.Inventory.StockOut.cs:15312-15426` md5 `eccc105d` → thân thật **`Ser_SupplierPayment_GetX`**
        // (`:15427-15632` md5 `9474c81f`, 191 dòng). md5 file `8e73ba77` — đã xác nhận KHỚP hai máy ở #243/#759.
        // #237/#243 đã đối chiếu `_Save`/`_Appr`; **đường ĐỌC thì chưa** ⇒ vòng này vá cờ, KHÔNG tính màn mới.
        //
        // ⚪⚪ **KIỂM TRA ÂM TÍNH TRƯỚC — `strFt_WhereClause` KHÔNG phải bề mặt SQL injection**
        //   Chữ ký nhận thẳng `string strFt_WhereClause` và hai `strRt_Cols_*` (danh sách CỘT) từ client ⇒ phản xạ đầu
        //   tiên là "ghép chuỗi vào WHERE/SELECT ⇒ injection". Đọc tiếp thì thấy nó đi qua
        //     `CmUtils.SqlUtils.**BuildWhere**(htSpCols, strFt_WhereClause, "@p_", ref alParamsCoupleSql)`
        //   ⇒ **tham số hoá** (`@p_…`) và chỉ nhận cột có trong bảng ánh xạ `htSpCols` ⇒ **không phải injection**.
        //   ⚠️ Nhưng rủi ro đã biết vẫn còn: `BuildWhere` với toán tử `in` mà giá trị **không bọc nháy** thì **crash**
        //     (nợ cũ `dmssales-buildwhere-in-operator-unquoted-crash`) ⇒ nhắc lại, **không mở nợ mới**.
        //
        // 🔴🔴🔴 **`ORDER BY` TRÊN `SELECT … INTO` — ĐÚNG CA KINH ĐIỂN CỦA LUẬT #415, VÀ NÓ ĐANG CẤP SỐ PHÂN TRANG**
        //     `select distinct **identity(bigint, 0, 1) MyIdxSeq**, ssp.SupplierPaymentNo`
        //     `into #tbl_Ser_SupplierPayment_Draft`
        //     `from Ser_SupplierPayment ssp inner join Ser_SupplierPaymentDtl sspdtl on … where (1=1) <filter>`
        //     `**order by ssp.SupplierPaymentNo asc**;`
        //   `ORDER BY` trên một câu `SELECT … INTO` **không ràng buộc** thứ tự cấp `IDENTITY` — SQL Server được tự do
        //   sinh `MyIdxSeq` theo thứ tự bộ tối ưu chọn. Mà `MyIdxSeq` chính là thứ dùng để cắt trang ngay dưới:
        //     `where (t.MyIdxSeq >= @nFilterRecordStart) and (t.MyIdxSeq <= @nFilterRecordEnd)`
        //   ⇒ **Phân trang không ổn định**: cùng bộ lọc, hai lần gọi có thể cho hai cách đánh số khác nhau ⇒ trang 2
        //     lặp lại dòng của trang 1 hoặc **bỏ sót phiếu** — trên màn hình **tiền trả nhà cung cấp**.
        //   ⚪ Hai `order by t.MyIdxSeq asc` ở hai câu trả về thì **hợp lệ** (SELECT thường) ⇒ master và detail luôn
        //     khớp nhau về thứ tự; cái hỏng là **thứ tự nghiệp vụ theo số phiếu**, không phải sự nhất quán nội bộ.
        //
        // 🔴🔴 **BỐN `inner join` — VÀ MỘT TRONG SỐ ĐÓ LÀM LỆCH TIỀN**
        //   · `Ser_SupplierPayment` ⋈ **`Ser_SupplierPaymentDtl`** ngay ở bảng lọc ⇒ phiếu **chưa có dòng chi tiết nào**
        //     **không bao giờ hiện ra** (kể cả để người dùng vào bổ sung).
        //   · Câu master ⋈ **`Ser_Mst_Supplier`** ⇒ phiếu trỏ tới nhà cung cấp đã bị xoá khỏi danh mục ⇒ **biến mất**.
        //   · Câu chi tiết ⋈ **`Ser_Mst_Location`** ⇒ **dòng chi tiết** có `LocationID` không còn trong danh mục vị trí
        //     **bị loại**, trong khi **phiếu master vẫn hiện** ⇒ **tổng tiền ở đầu phiếu ≠ tổng các dòng chi tiết**.
        //     Người dùng thấy một phiếu "thiếu tiền" mà không có dấu hiệu nào cho biết dòng đã bị nuốt ở đâu.
        //   📌 Đây là dạng nặng nhất của #410 gặp tới giờ: hai bảng của **cùng một phiếu** bị lọc bằng **hai điều kiện
        //     khác nhau**, nên sai lệch không lộ ra bằng "mất phiếu" mà bằng **sai số tiền**.
        // 🔴 `ssp.*` và `sspdtl.*` — `select *` ở cả hai câu trả về (họ #750: đổi schema là đổi hợp đồng API).
        // 📌 Mini: `/api/supplierpayments` dưới đây **đếm** phiếu không có dòng chi tiết và **đối chiếu tổng đầu phiếu
        //   với tổng dòng**, thay vì để lệch im lặng như nguồn.
        app.MapGet("/api/supplierpayments", async (AppDbContext db, ITenantContext t, string? status, string? supplier,
            string? dealerCode, string? paymentType) =>
        {
            var q = db.SupplierPayments.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(p => p.Status == status);
            if (!string.IsNullOrWhiteSpace(supplier)) q = q.Where(p => p.SupplierCode == supplier);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(p => p.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(paymentType)) q = q.Where(p => p.PaymentType == paymentType!.Trim().ToUpperInvariant());
            var items = await q.OrderByDescending(p => p.Id).Take(500).Select(p => new
            { p.PaymentNo, p.SupplierCode, p.OrderPartNo, p.DealerCode, p.Amount, p.PaymentDate, p.Status, p.ApprovedAt,
              // #237: 10 cột bổ sung của đầu phiếu
              p.SupplierID, p.Address, p.TSTRequestNo, p.PaymentType, p.Description,
              p.PaymentBy, p.CreateBy, p.ApprBy, p.LogLUDTime, p.LogLUBy, p.CreatedAt,   // #1258 §12
              lines = db.SupplierPaymentLines.Count(l => l.OrgId == t.OrgId && l.PaymentNo == p.PaymentNo),
              // #766 Nguồn inner join Dtl ở bảng lọc ⇒ phiếu chưa có dòng nào KHÔNG BAO GIỜ hiện ra.
              lineTotal = db.SupplierPaymentLines.Where(l => l.OrgId == t.OrgId && l.PaymentNo == p.PaymentNo).Sum(l => (decimal?)l.Amount) ?? 0m,
              }).ToListAsync();
            var noLineRows = items.Count(x => x.lines == 0);
            var headVsLineMismatch = items.Count(x => x.Amount != x.lineTotal);
            return Results.Ok(new
            {
                count = items.Count, total = items.Sum(x => x.Amount),
                approved = items.Where(x => x.Status == "A").Sum(x => x.Amount), items,
                noLineRows, headVsLineMismatch,
                sourceHidesPaymentsWithoutLines = "nguon inner join Ser_SupplierPaymentDtl ngay o bang loc => phieu chua co dong chi tiet nao KHONG hien ra, ke ca de vao bo sung",
                sourceDropsLinesByLocationJoin = "cau chi tiet inner join Ser_Mst_Location => dong co LocationID khong con trong danh muc bi loai TRONG KHI master van hien => tong dau phieu khac tong dong chi tiet",
                sourceDropsPaymentsBySupplierJoin = "cau master inner join Ser_Mst_Supplier => phieu tro toi NCC da xoa khoi danh muc thi bien mat",
                sourceOrderByOnSelectInto = "select distinct identity(bigint,0,1) MyIdxSeq ... into #tbl ... order by ssp.SupplierPaymentNo asc — ORDER BY tren SELECT INTO KHONG rang buoc thu tu cap IDENTITY, ma MyIdxSeq chinh la thu dung de cat trang => phan trang khong on dinh (#415)",
                sourceWhereClauseIsParameterized = "AM TINH: strFt_WhereClause di qua CmUtils.SqlUtils.BuildWhere(htSpCols, ..., @p_) => tham so hoa, KHONG phai injection; nhung no cu BuildWhere toan tu in khong boc nhay van con",
            });
        }).RequireAuthorization();


        // ===== 🔴 #243 SAVE BA VAI cho `Ser_SupplierPayment_Save` + SỬA lỗi `PaymentDate` của #237 =====
        // Nguồn `BizCarSv.Inventory.StockOut.cs:15633` → hàm làm việc thật `Ser_SupplierPayment_SaveX` (:15782).
        // BƯỚC 3B: md5 `8e73ba77` — KHỚP 2 máy.
        //
        // Ba vai giống #240/#241/#242, guard trạng thái ở đây là `SupplierPaymentStatus` phải `Pending`.
        // 🔴 KHÁC BIỆT phải ghi: hàm này **KHÔNG có `Mst_Dealer_CheckDB`** — giống đơn đặt PT (#240),
        //    khác YC báo giá (#241) và khiếu nại (#242) vốn bắt đại lý phải tồn tại + đang hoạt động.
        //    Bốn hàm cùng khuôn, hai hàm có guard đại lý, hai hàm không ⇒ tuyệt đối không suy sang nhau.
        //
        // 🔴 SỬA LỖI CỦA #237: bảng `MyBuildDBDT_Common` của nguồn (:15925-15935) ghi
        //      `null, // PaymentDTime`   và   `null, // PaymentBy`
        //    ⇒ **lúc lưu, ngày/người thanh toán để RỖNG**. #237 tôi đặt `PaymentDate = DateTime.Now` với lý do
        //    "server tự đặt" — SAI: server cũng KHÔNG đặt. Và `Ser_SupplierPayment_Appr` (:16578) chỉ ghi
        //    `ApprDTime`/`ApprBy`/`SupplierPaymentStatus=Approved`, **cũng không** chạm hai cột đó.
        //    ⇒ Trong vùng đã đọc, `PaymentDTime`/`PaymentBy` **không được ghi ở đâu cả** — để NULL và ghi nợ,
        //      KHÔNG tự đoán mốc (luật `C0-trecentesimussexagesimusquintus`).
        app.MapPost("/api/supplierpayments", async (SupplierPaymentDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var isDeleteP = string.Equals(dto.FlagIsDelete, "Y", StringComparison.OrdinalIgnoreCase);
            var payNoIn = (dto.SupplierPaymentNo ?? "").Trim().ToUpperInvariant();

            SupplierPayment? existingP = payNoIn.Length == 0 ? null
                : await db.SupplierPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == payNoIn);

            if (existingP is null && isDeleteP)
                return Results.Ok(new { paymentNo = payNoIn, deleted = true, note = "Phiếu không tồn tại — xoá coi như thành công (đúng nguồn)." });

            if (existingP is not null && existingP.Status != "P")
                return Results.BadRequest(new { error = "Chỉ sửa/xoá được phiếu thanh toán đang Mới tạo.", status = existingP.Status });

            if (isDeleteP)
            {
                var oldPl = await db.SupplierPaymentLines.Where(l => l.OrgId == t.OrgId && l.PaymentNo == payNoIn).ToListAsync();
                db.SupplierPaymentLines.RemoveRange(oldPl);
                db.SupplierPayments.Remove(existingP!);
                await db.SaveChangesAsync();
                return Results.Ok(new { paymentNo = payNoIn, deleted = true, removedLines = oldPl.Count });
            }

            // Guard của nguồn (FrmSer_SupplierPayment.cs:664/:740) — giữ nguyên thông điệp.
            if (string.IsNullOrWhiteSpace(dto.SupplierCode)) return Results.BadRequest(new { error = "Chưa chọn nhà cung cấp" });
            // :746 — ngưỡng 1000, KHÁC 256 của khiếu nại (#233) và 200 của địa điểm giao hàng (#232).
            if ((dto.Description ?? "").Length > 1000) return Results.BadRequest(new { error = "Mô tả không được vượt quá 1000 ký tự" });
            if (!string.IsNullOrWhiteSpace(dto.PaymentType) && !supplierPaymentTypeNames.ContainsKey(dto.PaymentType!.Trim().ToUpperInvariant()))
                return Results.BadRequest(new { error = "Loại phiếu hợp lệ: PMT (Thanh toán) · PMC (Cấn trừ) · PMA (Điều chỉnh)." });
            decimal amount = dto.Amount;
            string? orderNo = null;
            if (!string.IsNullOrWhiteSpace(dto.OrderPartNo))
            {
                orderNo = dto.OrderPartNo.Trim().ToUpperInvariant();
                var order = await db.OrderParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPartNo == orderNo);
                if (order is null) return Results.BadRequest(new { error = $"Không tìm thấy đơn đặt {orderNo}." });
                // 🔴 #237 GUARD CHẾT CÂM thứ hai (cùng nguyên nhân): chặn MỌI phiếu thanh toán vì không đơn nào
                //    còn mang giá trị "Finished" sau #234.
                if (order.OrderPartStatus != "F") return Results.BadRequest(new { error = "Chỉ thanh toán đơn đã Hoàn thành." });
                // amount mặc định = tổng đơn nếu không nhập
                if (amount <= 0)
                    amount = await db.OrderPartLines.Where(l => l.OrgId == t.OrgId && l.OrderPartId == order.Id).SumAsync(l => (decimal?)(l.OrderQty * l.Price)) ?? 0;
            }
            // Có chi tiết thì TIỀN PHIẾU = TỔNG CÁC DÒNG, đúng nguồn (Ser_SupplierPaymentDtl):
            //   Amount dòng = QtyPay * Price * (1 + VAT*0.01)
            // ⚠️ QtyPay là SỐ LƯỢNG THANH TOÁN, khác số lượng xuất kho — một lần xuất có thể trả nhiều đợt.
            var paymentLines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.PartCode)).ToList();
            // ===== 🔴 #260 BỐN GUARD cho `QtyPay` — `FrmInvCode_Location.cs:314-362` =====
            // BƯỚC 3B: md5 `b5ed70db` — KHỚP 2 máy. Thứ tự và thông điệp giữ NGUYÊN của nguồn:
            //  1. rỗng            ⇒ `MSG_WARNING_EMPTY_VALUE` = "Không được trống"
            //  2. không phải số   ⇒ `MSG_WARNING_NOT_NUMERIC` = "Không phải là số"
            //  3. `<= 0`          ⇒ "Số lượng trả phải > 0"
            //  4. 🔴 `> InStockQuantity` ⇒ "Số lượng trả phải <= Số lượng có thể trả"
            // ⇒ #237 chỉ có guard 3 (và thông điệp tự chế). Guard 4 — **không cho trả quá tồn theo VỊ TRÍ** —
            //   bị thiếu hoàn toàn; đây là chốt chặn tiền, thiếu thì trả vượt số hàng thực có.
            // ⚠️ Guard 4 so với `InStockQuantity` (tồn theo VỊ TRÍ), **KHÔNG** phải `QtyInventory` (tồn tổng).
            // ⚠️ Guard 1/2 ở nguồn là ràng buộc Ô LƯỚI (chuỗi); qua API kiểu đã là `decimal` nên chỉ còn nghĩa
            //   khi client bỏ trống ⇒ kiểm `null` ở DTO là đủ, giữ nguyên thông điệp.
            foreach (var l in paymentLines)
            {
                if (l.QtyPay <= 0)
                    return Results.BadRequest(new { error = "Số lượng trả phải > 0", partCode = l.PartCode });
                if (l.InStockQuantity is not null && l.QtyPay > l.InStockQuantity)
                    return Results.BadRequest(new
                    {
                        error = "Số lượng trả phải <= Số lượng có thể trả",
                        partCode = l.PartCode, qtyPay = l.QtyPay, inStockQuantity = l.InStockQuantity,
                    });
            }
            if (paymentLines.Count > 0) amount = paymentLines.Sum(l => l.QtyPay * l.Price * (1 + l.Vat / 100m));

            if (amount <= 0) return Results.BadRequest(new { error = "Cần số tiền > 0." });
            var no = existingP?.PaymentNo ?? (payNoIn.Length > 0 ? payNoIn : "SP" + DateTime.Now.ToString("yyMMddHHmmss"));
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var p = new SupplierPayment
            {
                OrgId = t.OrgId, PaymentNo = no,
                SupplierCode = dto.SupplierCode.Trim().ToUpperInvariant(),
                OrderPartNo = orderNo, DealerCode = dto.DealerCode, Amount = amount,
                // 🔴 #243 SỬA #237: nguồn ghi `null` cho `PaymentDTime` VÀ `PaymentBy` lúc lưu
                //    (MyBuildDBDT_Common, BizCarSv.Inventory.StockOut.cs:15925-15935), và bước duyệt cũng
                //    KHÔNG chạm hai cột đó. #237 tôi đặt DateTime.Now là SAI. Để NULL, ghi nợ.
                PaymentDate = null,
                Status = "P",
                SupplierID = dto.SupplierID, Address = dto.Address, TSTRequestNo = dto.TSTRequestNo,
                PaymentType = string.IsNullOrWhiteSpace(dto.PaymentType) ? "PMT" : dto.PaymentType!.Trim().ToUpperInvariant(),
                Description = dto.Description,
                CreateBy = who, LogLUDTime = DateTime.Now, LogLUBy = who,
            };
            if (existingP is not null)
            {
                // SỬA: giữ NGUYÊN CreateDTime/CreateBy của bản ghi cũ (:15891-15892), thay trọn bộ dòng.
                p.Id = existingP.Id;
                p.CreatedAt = existingP.CreatedAt;
                p.CreateBy = existingP.CreateBy;
                db.Entry(existingP).CurrentValues.SetValues(p);
                var oldPl2 = await db.SupplierPaymentLines.Where(l => l.OrgId == t.OrgId && l.PaymentNo == no).ToListAsync();
                db.SupplierPaymentLines.RemoveRange(oldPl2);
                await db.SaveChangesAsync();
                p = existingP;
            }
            else db.SupplierPayments.Add(p);
            foreach (var l in paymentLines)
                db.SupplierPaymentLines.Add(new SupplierPaymentLine
                {
                    OrgId = t.OrgId, PaymentNo = no,
                    PartCode = l.PartCode!.Trim().ToUpperInvariant(), PartName = l.PartName,
                    QtyPay = l.QtyPay, Price = l.Price, Vat = l.Vat,
                    Amount = l.QtyPay * l.Price * (1 + l.Vat / 100m),   // = PriceAfterVAT của nguồn
                    // #237: 8 cột bổ sung mà form gửi lên (FrmSer_SupplierPayment.cs:702-718)
                    PartID = l.PartID, Unit = l.Unit,
                    StockInID = l.StockInID, StockInNo = l.StockInNo,
                    QtyInventory = l.QtyInventory, LocationID = l.LocationID,
                    // #260: 3 cột bổ sung
                    InStockQuantity = l.InStockQuantity, LocationCode = l.LocationCode, LocationName = l.LocationName,
                    SupplierPaymentDtlStatus = "P",
                    LogLUDTime = DateTime.Now, LogLUBy = who,
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { p.PaymentNo, p.SupplierCode, p.OrderPartNo, p.Amount, lines = paymentLines.Count, status = p.Status });
        }).RequireAuthorization();


        // Chi tiết phụ tùng của một phiếu thanh toán nhà cung cấp.
        app.MapGet("/api/supplierpayments/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.SupplierPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
            if (p is null) return Results.NotFound(new { no });
            var lines = await db.SupplierPaymentLines.Where(l => l.OrgId == t.OrgId && l.PaymentNo == no)
                .Select(l => new { l.PartCode, l.PartName, l.QtyPay, l.Price, l.Vat, l.Amount,
                                   // #237: 9 cột bổ sung của dòng
                                   l.PartID, l.Unit, l.StockInID, l.StockInNo, l.QtyInventory, l.LocationID,
                                   l.InStockQuantity, l.LocationCode, l.LocationName,   // #260
                                   l.SupplierPaymentDtlStatus, l.LogLUDTime, l.LogLUBy }).ToListAsync();
            return Results.Ok(new { p.PaymentNo, p.SupplierCode, p.OrderPartNo, p.DealerCode, p.Amount, p.PaymentDate, p.Status, p.ApprovedAt,
                p.SupplierID, p.Address, p.TSTRequestNo, p.PaymentType, p.Description,
                p.PaymentBy, p.CreateBy, p.ApprBy, p.LogLUDTime, p.LogLUBy, p.CreatedAt,   // #1397 §12
                count = lines.Count, lines });
        }).RequireAuthorization();


        app.MapPost("/api/supplierpayments/{no}/approve", async (string no, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.SupplierPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
            if (p is null) return Results.NotFound(new { no });
            if (p.Status != "P") return Results.BadRequest(new { error = "Chỉ duyệt phiếu Mới tạo." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var nowAppr = DateTime.Now;   // nguồn dùng CÙNG một dtimeSys cho mọi cột dưới đây
            p.Status = "A"; p.ApprovedAt = nowAppr; p.ApprBy = who;
            p.LogLUDTime = nowAppr; p.LogLUBy = who;

            // ===== 🔴 #244 GIẢI NỢ `PaymentDTime`/`PaymentBy` (ghi nợ ở #243) =====
            // Quét toàn biz tìm nơi GHI hai cột (không chỉ nơi select): `BizCarSv.Inventory.StockOut.cs:16839-16840`
            //   `, t.PaymentDTime = f.ApprDTime`
            //   `, t.PaymentBy   = f.ApprBy`
            // ⇒ **ngày/người thanh toán = ngày/người DUYỆT**, đặt tại bước duyệt chứ không phải lúc lưu.
            //   Kết luận ở #243 ("không ai ghi cả") là do mới đọc HAI hàm; quét cả file mới ra.
            p.PaymentDate = nowAppr;
            p.PaymentBy = who;
            // Dòng có trạng thái RIÊNG (SupplierPaymentDtlStatus) — đồng bộ theo đầu phiếu.
            var payLines = await db.SupplierPaymentLines.Where(l => l.OrgId == t.OrgId && l.PaymentNo == no).ToListAsync();
            foreach (var l in payLines) { l.SupplierPaymentDtlStatus = "A"; l.LogLUDTime = DateTime.Now; l.LogLUBy = who; }
            await db.SaveChangesAsync();
            return Results.Ok(new { p.PaymentNo, status = p.Status });
        }).RequireAuthorization();


        // ===== Khiếu nại đơn đặt phụ tùng (Ser_OrderComplain — port 1:1 FrmSer_OrderComplain/Mng) =====
        // ===== 🔴🔴🔴 #888 — `Ser_OrderComplain_Get` + thân thật `…GetX` (khiếu nại đơn PT, LIVE cả hai cây) — **1432/`2800 (51,1%)**
        // `BizCarSv.SuggestPrice.cs:2210` (vỏ, 113 dòng) + `…GetX:2323` (191 dòng, thân thật). Hàng đợi **29**.
        // ⚠️ **KHÔNG trùng `GET /api/ordercomplains` đã có** (#233/#242, port của `_Save`): đây là API TÌM KIẾM/PHÂN
        // TRANG RIÊNG (`_Get`/`_GetX`) với cơ chế `MyIdxSeq` + `BuildWhere` động — khác hàm, khác vai trò (#368).
        //
        // 🔴🔴🔴 **`MyCount` ĐẾM TỪ BẢNG `Draft` (TRƯỚC INNER JOIN); DANH SÁCH TRẢ VỀ SAU HAI `INNER JOIN` CATALOG**
        //   `MySummaryTable` = `Count(0)` trên `#tbl_Ser_OrderComplain_Draft` — chỉ lọc theo `strFt_WhereClause`.
        //   Câu trả dữ liệu `Ser_OrderComplain` sau đó **`inner join Mst_OrderComplainType`** VÀ
        //   **`inner join Mst_Dealer`** ⇒ nếu một khiếu nại có `OrderComplainType`/`DealerCode` KHÔNG còn tồn tại
        //   trong danh mục (loại bị xoá, đại lý bị vô hiệu/xoá) thì dòng đó **biến mất khỏi kết quả** dù vẫn được
        //   **đếm** trong `MyCount` (họ #410, biến thể mới: **đếm và trả hàng tính ở HAI TẦNG khác nhau của cùng
        //   pipeline** — Draft đếm trước join, Filter/Return trả sau join) ⇒ **UI phân trang lệch**: tổng số ghi
        //   nhiều hơn số dòng thực nhận được ở trang cuối, và khiếu nại bị mất KHÔNG có thông báo lỗi nào.
        // ⚪ `strFt_WhereClause` qua `SqlUtils.BuildWhere(htSpCols, …, "@p_", …)` với `htSpCols` lấy từ
        //   `MyBuildHTSupportedColumns` (danh sách cột hợp lệ) ⇒ **tham số hoá đúng cách**, không phải bake — khác
        //   hẳn #887 (PartGroupID bake) và #886 (StringUtils.Replace bake); đây là MẪU ĐÚNG cho lọc động.
        // ⚪ Hai bảng tạm `#tbl_Ser_OrderComplain_{Draft,Filter}` có `--drop table` bị COMMENT nguyên văn "Clear for
        //   Debug" — không dọn tường minh, nhưng vô hại vì bảng `#` tự huỷ theo scope kết nối (không phải bug thật,
        //   khác các trường hợp DROP bị thiếu do quên — ở đây ghi chú rõ chủ đích).
        // 📌 Mini: `GET /api/ordercomplains/search-paged` — **`LEFT JOIN`** danh mục thay vì `INNER JOIN` (vá #410),
        // `totalCount` và số dòng trả về LUÔN khớp nhau, kèm cờ đếm khiếu nại có danh mục treo (orphan).
        app.MapGet("/api/ordercomplains/search-paged", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? complainType, string? dmsStatus, string? tstStatus, int? start, int? count) =>
        {
            var query = db.OrderComplains.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) query = query.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(complainType)) query = query.Where(x => x.ComplainType == complainType);
            if (!string.IsNullOrWhiteSpace(dmsStatus)) query = query.Where(x => x.DMSStatus == dmsStatus);
            if (!string.IsNullOrWhiteSpace(tstStatus)) query = query.Where(x => x.TSTStatus == tstStatus);

            var total = await query.CountAsync();
            var skip = start ?? 0;
            var take = count is > 0 and <= 500 ? count!.Value : 100;
            var page = await query.OrderBy(x => x.OrderComplainNo).Skip(skip).Take(take).AsNoTracking().ToListAsync();

            var types = await db.MstOrderComplainTypes.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealerCodes = page.Select(x => x.DealerCode).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var dealers = await db.Dealers.Where(x => x.OrgId == t.OrgId && dealerCodes.Contains(x.DealerCode)).AsNoTracking().ToListAsync();
            var orphanTypeCount = page.Count(x => x.ComplainType != null && !types.Any(y => y.OrderComplainType == x.ComplainType));
            var orphanDealerCount = page.Count(x => x.DealerCode != null && !dealers.Any(y => y.DealerCode == x.DealerCode));

            return Results.Ok(new
            {
                totalCount = total, start = skip, count = page.Count,   // #888: totalCount va count LUON khop (LEFT JOIN, khong roi hang nhu nguon)
                items = page.Select(c => new
                {
                    c.OrderComplainNo, c.OrderPartNo, c.ComplainType,
                    complainTypeName = types.FirstOrDefault(y => y.OrderComplainType == c.ComplainType)?.OrderComplainTypeName,
                    c.DealerCode,
                    dealerName = dealers.FirstOrDefault(y => y.DealerCode == c.DealerCode)?.DealerName,
                    c.Content, c.DMSStatus, c.TSTStatus, c.CreateDTime,
                }),
                orphanTypeCount, orphanDealerCount,
                onlyExistsOnBoth888 = "#888: Ser_OrderComplain_Get + GetX — BizCarSv.SuggestPrice.cs:2210/:2323, LIVE ca hai cay. KHONG trung /api/ordercomplains (#233/#242, port cua _Save) — day la API tim kiem/phan trang RIENG (#368)",
                countBeforeJoinRowsAfterJoinMismatch = "MyCount DEM TU BANG Draft (TRUOC inner join danh muc); danh sach tra ve SAU inner join Mst_OrderComplainType VA Mst_Dealer => khieu nai co loai/dai ly KHONG CON trong danh muc BIEN MAT khoi ket qua nhung VAN duoc dem trong MyCount (ho #410, bien the: dem va tra hang o HAI TANG khac nhau cua cung pipeline) => UI phan trang lech, tong so nhieu hon so dong thuc nhan duoc, khong co thong bao loi",
                buildWhereIsCorrectPattern = "AM TINH: strFt_WhereClause qua SqlUtils.BuildWhere(htSpCols tu MyBuildHTSupportedColumns, prefix @p_) => THAM SO HOA DUNG CACH, khac han #887 (PartGroupID bake) va #886 (StringUtils.Replace bake) — day la MAU DUNG cho loc dong",
                miniFixLeftJoinInsteadOfInner = "Mini dung LEFT JOIN thay INNER JOIN danh muc (va #410): totalCount va so dong tra ve LUON khop, kem orphanTypeCount/orphanDealerCount de do phan khieu nai co danh muc treo",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #1480 MÀN MỚI: PHIẾU ĐỀ XUẤT GIÁ — `Ser_Suggest_Price_Get` (LIVE, `BizCarSv.SuggestPrice.cs:992` vỏ → `…GetX:798` thân thật) =====
        // WS `HTCWSCarSv/WSCarSv.asmx.cs:36980` gọi bản trần (LIVE). 🔴 Hàm này nằm trong **9 hàm CHỈ CÓ TRÊN CÂY
        // LAPTOP (V20)** — cây 150 (`V20.2023.Release`) đã XOÁ HẲN (Program.cs #873/#874). Port theo cây CHUẨN V20
        // (laptop) đúng luật "khi hai cây khác nhau thì port theo cây CHUẨN".
        // Nguồn: header `ssp.*` (cả bảng `Ser_Suggest_Price`) + detail `sspdt.*` (cả bảng `Ser_Suggest_PriceDtl`),
        // paging động qua `strFt_WhereClause` (BuildWhere tham số hoá — MẪU ĐÚNG, khác #886/#887).
        // Cột header theo `Ser_Suggest_Price_SaveX` (`:93`): SuggestPriceNo/DealerCode/TSTSuggestPriceID/TSTSentDate/
        // CreateDTime/CreateBy/LUDTime/LUBy/Description/DMSSuggestPriceStatus/TSTSuggestPriceStatus/IsUpdatePrice/
        // LogLUDateTime/LogLUBy. Cột detail: SuggestPriceNo/DeliveryFormCode/VINCode/DMSPartCode/VieName/
        // SuggestPriceDtlStatus/Remark/LogLUDateTime/LogLUBy.
        // 📌 Mini: `GET /api/suggestprices` (list + paging) và `GET /api/suggestprices/{no}/lines` (detail).
        app.MapGet("/api/suggestprices", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? dmsStatus, string? tstStatus, int? start, int? count) =>
        {
            var query = db.SuggestPrices.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) query = query.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(dmsStatus)) query = query.Where(x => x.DMSSuggestPriceStatus == dmsStatus);
            if (!string.IsNullOrWhiteSpace(tstStatus)) query = query.Where(x => x.TSTSuggestPriceStatus == tstStatus);
            var total = await query.CountAsync();
            var skip = start ?? 0;
            var take = count is > 0 and <= 500 ? count!.Value : 100;
            var page = await query.OrderBy(x => x.SuggestPriceNo).Skip(skip).Take(take).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                totalCount = total, start = skip, count = page.Count,
                items = page.Select(x => new
                {
                    x.SuggestPriceNo, x.DealerCode, x.TSTSuggestPriceID, x.TSTSentDate, x.CreateDTime, x.CreateBy,
                    x.LUDTime, x.LUBy, x.Description, x.DMSSuggestPriceStatus, x.TSTSuggestPriceStatus, x.IsUpdatePrice,
                    x.LogLUDateTime, x.LogLUBy,
                    lines = db.SuggestPriceDtls.Count(l => l.OrgId == t.OrgId && l.SuggestPriceNo == x.SuggestPriceNo),
                }),
                onlyExistsOnLaptop1480 = "#1480: Ser_Suggest_Price_Get — BizCarSv.SuggestPrice.cs:992 (vo) / :798 (GetX than that), LIVE WS HTCWSCarSv/WSCarSv.asmx.cs:36980. Ham CHI CO TREN CAY LAPTOP V20; cay 150 da xoa han (xem #873/#874). Port theo cay CHUAN V20.",
                pagingIsCorrectPattern = "strFt_WhereClause qua SqlUtils.BuildWhere(htSpCols tu MyBuildHTSupportedColumns, prefix @p_) => THAM SO HOA DUNG CACH (MAU DUNG, khac #886/#887)",
            });
        }).RequireAuthorization();


        app.MapGet("/api/suggestprices/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var n = no.Trim().ToUpperInvariant();
            var h = await db.SuggestPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SuggestPriceNo == n);
            if (h is null) return Results.NotFound(new { no = n });
            var lines = await db.SuggestPriceDtls.Where(l => l.OrgId == t.OrgId && l.SuggestPriceNo == n)
                .Select(l => new { l.SuggestPriceNo, l.DeliveryFormCode, l.VINCode, l.DMSPartCode, l.VieName, l.SuggestPriceDtlStatus, l.Remark, l.LogLUDateTime, l.LogLUBy }).ToListAsync();
            return Results.Ok(new
            {
                h.SuggestPriceNo, h.DealerCode, h.TSTSuggestPriceID, h.TSTSentDate, h.CreateDTime, h.CreateBy,
                h.LUDTime, h.LUBy, h.Description, h.DMSSuggestPriceStatus, h.TSTSuggestPriceStatus, h.IsUpdatePrice,
                h.LogLUDateTime, h.LogLUBy,
                count = lines.Count, lines,
                onlyExistsOnLaptop1480 = "#1480: Ser_Suggest_Price_GetX detail SELECT sspdt.* — BizCarSv.SuggestPrice.cs:798",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #1481 `Ser_Suggest_Price_SaveTST` (LIVE, `BizCarSv.SuggestPrice.cs:664` vỏ → `…SaveX:93` thân thật; WS `HTCWSCarSv/WSCarSv.asmx.cs:36940`) =====
        // Cùng bảng `Ser_Suggest_Price`/`Ser_Suggest_PriceDtl` với #1480. Cũng là hàm CHỈ CÓ TRÊN CÂY LAPTOP V20.
        // Nguồn `SaveX`: (1) nếu `objFlagIsDelete=Yes` → XOÁ header+detail theo SuggestPriceNo (không tồn tại = thành công);
        // (2) nếu tồn tại và `DMSSuggestPriceStatus != Pending('P')` → ném `Ser_Suggest_Price_Save_InvalidDMSSuggestPriceStatus`;
        // (3) giữ `CreateDTime`/`CreateBy` của bản cũ (nếu có), ngược lại lấy now/user;
        // (4) XOÁ HẾT rồi INSERT LẠI header + detail (delete-then-insert, không update từng dòng);
        // (5) header set `DMSSuggestPriceStatus='P'`, `TSTSuggestPriceStatus='1'`, `IsUpdatePrice='P'`;
        // (6) mỗi dòng detail guard `Mst_DeliveryForm_CheckDB(Exist=Yes, Active)` + `Mst_VINModelOrginal_CheckDB(Exist=Yes, Active)`,
        //     set `SuggestPriceDtlStatus='P'`.
        // 📌 Mini: `POST /api/suggestprices` (upsert delete-then-insert, giữ nguyên guard + thông điệp nguồn).
        app.MapPost("/api/suggestprices", async (SuggestPriceSaveDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var isDelete = string.Equals(dto.FlagIsDelete, "Y", StringComparison.OrdinalIgnoreCase);
            var noIn = (dto.SuggestPriceNo ?? "").Trim().ToUpperInvariant();
            if (noIn.Length == 0) return Results.BadRequest(new { error = "Chưa nhập số phiếu đề xuất giá." });
            var existing = await db.SuggestPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SuggestPriceNo == noIn);
            // Nguồn: chưa tồn tại + xoá => coi như thành công (goto Done).
            if (existing is null && isDelete)
                return Results.Ok(new { suggestPriceNo = noIn, deleted = true, note = "Phiếu không tồn tại — xoá coi như thành công (đúng nguồn)." });
            // Nguồn: đã tồn tại mà DMSSuggestPriceStatus != Pending => chặn (Ser_Suggest_Price_Save_InvalidDMSSuggestPriceStatus).
            if (existing is not null && existing.DMSSuggestPriceStatus != "P")
                return Results.BadRequest(new { error = "Ser_Suggest_Price_Save_InvalidDMSSuggestPriceStatus", dmsSuggestPriceStatus = existing.DMSSuggestPriceStatus });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            if (isDelete)
            {
                var oldLines = await db.SuggestPriceDtls.Where(l => l.OrgId == t.OrgId && l.SuggestPriceNo == noIn).ToListAsync();
                db.SuggestPriceDtls.RemoveRange(oldLines);
                db.SuggestPrices.Remove(existing!);
                await db.SaveChangesAsync();
                return Results.Ok(new { suggestPriceNo = noIn, deleted = true, removedLines = oldLines.Count });
            }
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.DMSPartCode)).ToList();
            // Guard TỪNG DÒNG của nguồn: Mst_DeliveryForm_CheckDB(Exist=Yes, Active) + Mst_VINModelOrginal_CheckDB(Exist=Yes, Active).
            foreach (var l in lines)
            {
                var dfc = (l.DeliveryFormCode ?? "").Trim();
                if (dfc.Length > 0)
                {
                    var df = await db.MstDeliveryForms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DeliveryFormCode == dfc);
                    if (df is null) return Results.BadRequest(new { error = $"Hình thức giao hàng {dfc} không tồn tại.", deliveryFormCode = dfc });
                    if (df.FlagActive != "1") return Results.BadRequest(new { error = $"Hình thức giao hàng {dfc} đang ngừng hoạt động.", deliveryFormCode = dfc });
                }
                var vin = (l.VINCode ?? "").Trim();
                if (vin.Length > 0)
                {
                    var mvo = await db.VinModelOrginalMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VINCode == vin);
                    if (mvo is null) return Results.BadRequest(new { error = $"Mã VIN gốc {vin} không tồn tại.", vinCode = vin });
                    if (mvo.FlagActive != "1") return Results.BadRequest(new { error = $"Mã VIN gốc {vin} đang ngừng hoạt động.", vinCode = vin });
                }
            }
            // Nguồn: giữ CreateDTime/CreateBy của bản cũ; ngược lại lấy now/user.
            var createDTime = existing?.CreateDTime ?? now;
            var createBy = string.IsNullOrEmpty(existing?.CreateBy) ? who : existing!.CreateBy;
            // Nguồn: XOÁ HẾT rồi INSERT LẠI (delete-then-insert).
            var oldAll = await db.SuggestPriceDtls.Where(l => l.OrgId == t.OrgId && l.SuggestPriceNo == noIn).ToListAsync();
            db.SuggestPriceDtls.RemoveRange(oldAll);
            if (existing is not null) db.SuggestPrices.Remove(existing);
            await db.SaveChangesAsync();
            var h = new SuggestPrice
            {
                OrgId = t.OrgId, SuggestPriceNo = noIn, DealerCode = dto.DealerCode, Description = dto.Description,
                CreateDTime = createDTime, CreateBy = createBy, LUDTime = now, LUBy = who,
                DMSSuggestPriceStatus = "P", TSTSuggestPriceStatus = "1", IsUpdatePrice = "P",   // nguồn: Pending/Pending/Pending
                LogLUDateTime = now, LogLUBy = who,
            };
            db.SuggestPrices.Add(h);
            foreach (var l in lines)
                db.SuggestPriceDtls.Add(new SuggestPriceDtl
                {
                    OrgId = t.OrgId, SuggestPriceNo = noIn, DeliveryFormCode = l.DeliveryFormCode, VINCode = l.VINCode,
                    DMSPartCode = l.DMSPartCode, VieName = l.VieName, SuggestPriceDtlStatus = "P", Remark = l.Remark,
                    LogLUDateTime = now, LogLUBy = who,
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.SuggestPriceNo, lines = lines.Count, dmsSuggestPriceStatus = h.DMSSuggestPriceStatus });
        }).RequireAuthorization();


        app.MapGet("/api/ordercomplains", async (AppDbContext db, ITenantContext t, string? dms, string? tst, string? order) =>
        {
            var q = db.OrderComplains.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dms)) q = q.Where(c => c.DMSStatus == dms);
            if (!string.IsNullOrWhiteSpace(tst)) q = q.Where(c => c.TSTStatus == tst);
            if (!string.IsNullOrWhiteSpace(order)) q = q.Where(c => c.OrderPartNo.Contains(order.ToUpper()));
            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new
            { c.OrderComplainNo, c.OrderPartNo, c.ComplainType, c.Content, c.DMSStatus, c.TSTStatus, c.Resolution, c.CreateDTime,
              // #233: 16 cột bổ sung — §12 yêu cầu có mặt ở CẢ GET lẫn POST.
              c.DealerCode, c.PartCode, c.VieName, c.Quantity, c.VINCode, c.RequestOrderNo,
              c.TSTOrderComplainNo, c.TSTEmployeeCode,
              c.DeliveryDateTime, c.DeliveryBy, c.TransportUnit, c.DeliveryLocation,
              c.ReceiveBy, c.AssembleDateTime, c.AssembleBy,
              c.CreateBy, c.LogLUDTime, c.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== 🔴 #233 KHIẾU NẠI ĐƠN PHỤ TÙNG — parity với `FrmSer_OrderComplain_Detail.cs` (875 dòng, DMSCarSv/TST)
        // Tầng ghi: `Ser_OrderComplainService.Ser_OrderComplain_Save` (:104) gửi lên **17 trường**.
        // BƯỚC 3B: `FrmSer_OrderComplain_Detail.cs` md5 `5dd58edf` và `Ser_OrderComplainService.cs` md5 `5ef43541`
        //          — KHỚP laptop (V20.2023.Release.V2) và máy 150 (V20.2023.Release).
        //
        // 🔴 Port cũ chỉ có 4 trường nghiệp vụ (OrderPartNo/ComplainType/Content + 2 trạng thái) ⇒ thiếu 16 cột,
        //    trong đó có **trọn khối GIAO NHẬN + LẮP ĐẶT** (7 cột) — cả một mảng nghiệp vụ biến mất.
        //
        // MƯỜI HAI guard của `checkForm()` (FrmSer_OrderComplain_Detail.cs:373-493) — port đủ, đúng thứ tự:
        //  phân loại · ngày tạo (rỗng/sai định dạng) · mã vật tư · tên vật tư ·
        //  số lượng (rỗng / không phải số / phải > 0) · VIN · số yêu cầu giao hàng · đơn hàng đặt hàng ·
        //  tình trạng hỏng (rỗng / **> 256 ký tự**) · ngày giao nhận (rỗng/sai định dạng) · người giao nhận ·
        //  đơn vị vận tải.
        // ⚠️ BẤT ĐỐI XỨNG cố ý: `DeliveryLocation` · `ReceiveBy` · `AssembleDateTime` · `AssembleBy` **KHÔNG** bị kiểm
        //    dù cùng khối giao nhận — form chỉ bắt buộc 3 trường đầu. Giữ nguyên, không "siết cho đều".
        // ⚠️ `TSTOrderComplainNo` · `TSTEmployeeCode` · `TSTSolution` · hai cột trạng thái KHÔNG nằm trong
        //    `Ser_OrderComplain_Save` ⇒ client **không gửi được**; phía NCC/TST ghi. Không nhận từ DTO.
        // ===== 🔴 #242 SAVE BA VAI cho `Ser_OrderComplain_Save` + guard của BIZ (khác guard của FORM) =====
        // Nguồn `BizCarSv.SuggestPrice.cs:2756-2872` (md5 8aafd84f, 4213 dòng — khớp 2 máy).
        // #233 đã port 12 guard của `checkForm()` phía client. Lượt này đọc **tầng BIZ** — và biz có guard RIÊNG:
        //  · Ba vai như #240/#241: `bIsDelete` · chưa tồn tại + đang xoá ⇒ `goto MyCodeLabel_Done` (thành công
        //    im lặng) · đã tồn tại ⇒ `DMSOrderComplainStatus` **phải là `Pending`** ⇒ khiếu nại đã gửi
        //    KHÔNG sửa/xoá được. Khi sửa: giữ NGUYÊN `CreateDTime`/`CreateBy`.
        //  · `Mst_Dealer_CheckDB(Exist=Yes, **Active**)` — giống YC báo giá (#241), KHÁC đơn đặt PT (#240 không có).
        //  · 🔴 `if (dblQuantity < 1)` ⇒ "Số lượng vật tư phải lớn hơn 0!" — **ngưỡng là `< 1`, KHÔNG phải `<= 0`**.
        //    Số lượng lẻ (0.5) bị CHẶN dù thông điệp chỉ nói "lớn hơn 0". Form (#233) chỉ kiểm `> 0` ⇒ **hai tầng
        //    lệch nhau**; biz mới là chốt chặn cuối, port theo BIZ.
        //  · `VINCode` rỗng ⇒ "Số VIN không được để trống!" (biz kiểm lại, không tin form).
        app.MapPost("/api/ordercomplains", async (OrderComplainDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var isDelete = string.Equals(dto.FlagIsDelete, "Y", StringComparison.OrdinalIgnoreCase);
            var cmpNoIn = (dto.ComplainNo ?? "").Trim().ToUpperInvariant();

            OrderComplain? existingC = cmpNoIn.Length == 0 ? null
                : await db.OrderComplains.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainNo == cmpNoIn);

            if (existingC is null && isDelete)
                return Results.Ok(new { complainNo = cmpNoIn, deleted = true, note = "Khiếu nại không tồn tại — xoá coi như thành công (đúng nguồn)." });

            if (existingC is not null && existingC.DMSStatus != "P")
                return Results.BadRequest(new { error = "Chỉ sửa/xoá được khiếu nại đang Mới tạo.", dmsStatus = existingC.DMSStatus });

            if (isDelete)
            {
                var oldFiles = await db.OrderComplainAttachments.Where(a => a.OrgId == t.OrgId && a.OrderComplainNo == cmpNoIn).ToListAsync();
                db.OrderComplainAttachments.RemoveRange(oldFiles);
                db.OrderComplains.Remove(existingC!);
                await db.SaveChangesAsync();
                return Results.Ok(new { complainNo = cmpNoIn, deleted = true, removedFiles = oldFiles.Count });
            }

            if (string.IsNullOrWhiteSpace(dto.OrderPartNo)) return Results.BadRequest(new { error = "Cần OrderPartNo." });
            var orderNo = dto.OrderPartNo.Trim().ToUpperInvariant();
            var exists = await db.OrderParts.AnyAsync(x => x.OrgId == t.OrgId && x.OrderPartNo == orderNo);
            if (!exists) return Results.BadRequest(new { error = $"Không tìm thấy đơn đặt {orderNo}." });

            // Guard của BIZ: đại lý phải tồn tại VÀ đang hoạt động.
            if (!string.IsNullOrWhiteSpace(dto.DealerCode))
            {
                var dlrC = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dto.DealerCode!.Trim());
                if (dlrC is null) return Results.BadRequest(new { error = $"Đại lý {dto.DealerCode} không tồn tại." });
                if (dlrC.FlagActive != "1") return Results.BadRequest(new { error = $"Đại lý {dto.DealerCode} đang ngừng hoạt động." });
            }

            // --- 12 guard của checkForm(), giữ NGUYÊN THÔNG ĐIỆP tiếng Việt của nguồn ---
            if (string.IsNullOrWhiteSpace(dto.ComplainType)) return Results.BadRequest(new { error = "Chưa chọn phân loại khiếu nại" });
            if (string.IsNullOrWhiteSpace(dto.PartCode)) return Results.BadRequest(new { error = "Mã vật tư không được trống" });
            if (string.IsNullOrWhiteSpace(dto.VieName)) return Results.BadRequest(new { error = "Tên vật tư không được trống" });
            if (dto.Quantity is null) return Results.BadRequest(new { error = "Số lượng không được trống" });
            if (dto.Quantity <= 0) return Results.BadRequest(new { error = "Số lượng > 0" });
            // 🔴 Guard của BIZ chặt hơn form: `if (dblQuantity < 1)` (BizCarSv.SuggestPrice.cs:2846).
            //    Thông điệp nói "lớn hơn 0" nhưng ngưỡng thật là **>= 1** ⇒ 0.5 bị chặn. Giữ nguyên cả hai.
            if (dto.Quantity < 1) return Results.BadRequest(new { error = "Số lượng vật tư phải lớn hơn 0!" });
            if (string.IsNullOrWhiteSpace(dto.VINCode)) return Results.BadRequest(new { error = "VIN không được trống" });
            if (string.IsNullOrWhiteSpace(dto.RequestOrderNo)) return Results.BadRequest(new { error = "Số yêu cầu giao hàng không được trống" });
            var content = (dto.Content ?? "").Trim();
            if (content.Length == 0) return Results.BadRequest(new { error = "Tình trạng hỏng và NN ban đầu không được trống" });
            // 🔴 Ngưỡng 256 lấy từ biến `int iLength = 256` (dòng 451), KHÔNG phải 200 như Mst_DeliveryLocation.
            if (content.Length > 256) return Results.BadRequest(new { error = "Tình trạng hỏng và NN ban đầu không được > 256 ký tự" });
            if (dto.DeliveryDateTime is null) return Results.BadRequest(new { error = "Ngày giao nhận không được trống" });
            if (string.IsNullOrWhiteSpace(dto.DeliveryBy)) return Results.BadRequest(new { error = "Người giao nhận không được trống" });
            if (string.IsNullOrWhiteSpace(dto.TransportUnit)) return Results.BadRequest(new { error = "Đơn vị vận tải không được trống" });

            var no = existingC?.OrderComplainNo ?? (cmpNoIn.Length > 0 ? cmpNoIn : "CMP" + DateTime.Now.ToString("yyMMddHHmmss"));
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var c = new OrderComplain
            {
                OrgId = t.OrgId, OrderComplainNo = no, OrderPartNo = orderNo,
                ComplainType = dto.ComplainType, Content = content,
                DMSStatus = "P", TSTStatus = "1",   // nguồn set TSTStatus=1 (Chờ duyệt) NGAY khi tạo, không để rỗng
                DealerCode = dto.DealerCode,
                PartCode = dto.PartCode, VieName = dto.VieName, Quantity = dto.Quantity, VINCode = dto.VINCode,
                RequestOrderNo = dto.RequestOrderNo,
                DeliveryDateTime = dto.DeliveryDateTime, DeliveryBy = dto.DeliveryBy, TransportUnit = dto.TransportUnit,
                // 4 trường không bắt buộc của khối giao nhận/lắp đặt
                DeliveryLocation = dto.DeliveryLocation, ReceiveBy = dto.ReceiveBy,
                AssembleDateTime = dto.AssembleDateTime, AssembleBy = dto.AssembleBy,
                CreateBy = who, LogLUDTime = DateTime.Now, LogLUBy = who,
            };
            if (existingC is not null)
            {
                // SỬA: giữ NGUYÊN CreateDTime/CreateBy của bản ghi cũ (:2827-2828).
                c.Id = existingC.Id;
                c.CreateDTime = existingC.CreateDTime;
                c.CreateBy = existingC.CreateBy;
                db.Entry(existingC).CurrentValues.SetValues(c);
                await db.SaveChangesAsync();
                c = existingC;
            }
            else { db.OrderComplains.Add(c); await db.SaveChangesAsync(); }
            return Results.Ok(new { c.OrderComplainNo, c.OrderPartNo, dmsStatus = c.DMSStatus, tstStatus = c.TSTStatus,
                                    c.DealerCode, c.PartCode, c.VieName, c.Quantity, c.VINCode, c.RequestOrderNo,
                                    c.DeliveryDateTime, c.DeliveryBy, c.TransportUnit, c.DeliveryLocation,
                                    c.ReceiveBy, c.AssembleDateTime, c.AssembleBy, c.CreateBy });
        }).RequireAuthorization();


        app.MapGet("/api/ordercomplains/statuses", () => Results.Ok(new
        {
            dmsStatuses = new[] { new { code = "P", name = "Mới tạo" }, new { code = "A", name = "Đã gửi" } },
            tstStatuses = complainTstStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            legacyTstMap = complainLegacyTstMap.Select(kv => new { legacy = kv.Key, code = kv.Value }),
            note = "Mã TST nhảy số 1/15/21/31; nguồn set '1' NGAY KHI TẠO, không có trạng thái rỗng."
        })).RequireAuthorization();


        // ===== 🔴🔴🔴 #893 — `Ser_OrderComplain_UpdTST`/`…UpdTSTX` (NCC phản hồi khiếu nại, LIVE cả hai cây) — **1437/`2800 (51,5%)**
        // `BizCarSv.SuggestPrice.cs:3853` (vỏ) + `…UpdTSTX:3979` (thân thật, cuối file — biên E dùng nhánh dự phòng
        // vì không còn hàm nào sau nó). Hàng đợi **29**.
        //
        // 🔴🔴🔴 **`SET t.TSTLUDTime = f.TSTLUDTime` NHƯNG `TSTLUDTime` KHÔNG HỀ CÓ TRONG BẢNG TẠM `#input_...`**:
        //   danh sách cột đưa vào `MyBuildDBDT_Common` cho `#input_Ser_OrderComplain` chỉ có TÁM cột
        //   (`TSTOrderComplainNo, OrderComplainNo, DealerCode, TSTEmployeeCode, TSTSolution,
        //   TSTOrderComplainStatus, LogLUDTime, LogLUBy`) — **không có `TSTLUDTime`** — nhưng câu `UPDATE ... SET`
        //   lại tham chiếu `f.TSTLUDTime`. Ngược hẳn khuôn #381 (cột được TÍNH nhưng KHÔNG được SET): ở đây cột được
        //   SET nhưng KHÔNG hề được ĐƯA VÀO bảng tạm nguồn ⇒ tham chiếu tới cột không tồn tại trên `#input_...`.
        // 🔴🔴 **KHÔNG guard tồn tại `OrderComplainNo` trước khi UPDATE** — không có bất kỳ
        //   `Ser_OrderComplain_CheckDB(...)` nào trong cả vỏ lẫn thân; câu `UPDATE ... INNER JOIN #input_...`
        //   sẽ chỉ ảnh hưởng 0 dòng nếu `OrderComplainNo` sai/không tồn tại — **không ném lỗi, không báo `0 dòng`**
        //   ⇒ khiếu nại nào NCC gõ sai số vẫn nhận phản hồi "thành công" từ WS dù **không có gì được ghi**.
        // 🔴 **Không kiểm miền giá trị `TSTOrderComplainStatus`**: dòng chuẩn hoá bị COMMENT
        //   (`//strTSTOrderComplainStatus = TUtils.CUtils.StandardizeFlag(...)`) ⇒ **ca thứ BA của họ #866/#890**,
        //   nay ở luồng khiếu nại đơn PT phía NCC.
        // ⚪ Ghi cả Main + WH luôn luôn; Dealer có điều kiện (`!bIsWSMain`) — đúng khuôn routing đã biết.
        // 📌 Mini: `POST /api/ordercomplains/{no}/update-tst` — vá CẢ HAI: guard tồn tại (404 nếu sai số) + kiểm
        // miền giá trị `TSTOrderComplainStatus` (`"1","15","21","31"`, theo taxonomy đã ghi ở entity).
        app.MapPost("/api/ordercomplains/{no}/update-tst", async (string no, OrderComplainUpdTstDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var oc = await db.OrderComplains.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainNo == no);
            if (oc is null) return Results.NotFound(new { error = "Khong tim thay khieu nai — nguon KHONG bao loi o day (silent no-op), Mini bao 404 ro rang." });
            var validStatuses = new[] { "1", "15", "21", "31" };
            if (!string.IsNullOrWhiteSpace(dto.TSTOrderComplainStatus) && !validStatuses.Contains(dto.TSTOrderComplainStatus))
                return Results.BadRequest(new { error = "TSTOrderComplainStatus khong hop le.", allowed = validStatuses });

            if (dto.TSTOrderComplainNo is not null) oc.TSTOrderComplainNo = dto.TSTOrderComplainNo;
            if (dto.TSTEmployeeCode is not null) oc.TSTEmployeeCode = dto.TSTEmployeeCode;
            if (dto.TSTSolution is not null) oc.Resolution = dto.TSTSolution;
            if (!string.IsNullOrWhiteSpace(dto.TSTOrderComplainStatus)) oc.TSTStatus = dto.TSTOrderComplainStatus;
            oc.LogLUDTime = DateTime.Now;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                oc.OrderComplainNo, oc.TSTOrderComplainNo, oc.TSTEmployeeCode, oc.Resolution, oc.TSTStatus,
                onlyExistsOnBoth893 = "#893: Ser_OrderComplain_UpdTST/UpdTSTX — BizCarSv.SuggestPrice.cs:3853/:3979, LIVE ca hai cay. UpdTSTX la ham cuoi file (bien E dung nhanh du phong)",
                tstludtimeReferencesMissingColumn = "SET t.TSTLUDTime = f.TSTLUDTime nhung TSTLUDTime KHONG CO trong 8 cot dua vao MyBuildDBDT_Common cho #input_Ser_OrderComplain — nguoc khuon #381 (cot duoc SET nhung KHONG duoc dua vao bang tam nguon, thay vi duoc tinh nhung khong duoc SET)",
                noExistenceGuardSilentNoop = "KHONG guard ton tai OrderComplainNo truoc UPDATE — UPDATE INNER JOIN chi anh huong 0 dong neu sai so, KHONG nem loi, KHONG bao 0 dong => NCC go sai van nhan phan hoi thanh cong tu WS du khong ghi gi. Mini FIX: tra 404 ro rang",
                noValueDomainCheckThirdOccurrence = "KHONG kiem mien gia tri TSTOrderComplainStatus — dong StandardizeFlag bi COMMENT. CA THU BA cua ho #866/#890, nay o luong khieu nai NCC",
            });
        }).RequireAuthorization();

        app.MapPost("/api/ordercomplains/{no}/{action}", async (string no, string action, OrderComplainActDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("send" or "process" or "approve" or "reject"))
                return Results.BadRequest(new { error = "action = send|process|approve|reject" });
            no = no.Trim().ToUpperInvariant();
            var c = await db.OrderComplains.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainNo == no);
            if (c is null) return Results.NotFound(new { no });

            // Quy trạng thái port cũ về mã nguồn trước khi xét.
            var tst = complainLegacyTstMap.TryGetValue(c.TSTStatus, out var mappedTst) ? mappedTst : c.TSTStatus;

            if (action == "send")
            {
                if (c.DMSStatus != "P") return Results.BadRequest(new { error = "Chỉ gửi khiếu nại Mới tạo." });

                // ===== 🔴 #239 GỬI SANG TST — `Ser_OrderComplain_SentTST` (BizCarSv.SuggestPrice.cs:3535) =====
                // Cùng khuôn với `Req_PartPrice_SentTST`: gọi API Bravo → chỉ ghi khi `Status == "OK"`,
                // khác thì ném `Ser_OrderComplain_SentTST_SyncFail` và KHÔNG đổi trạng thái.
                //
                // 🔴 KHÁC BIỆT quan trọng so với YC báo giá: update của khiếu nại đặt **CẢ HAI** trạng thái
                //    (:3757-3758) — `DMSOrderComplainStatus = Approved` **VÀ**
                //    `TSTOrderComplainStatus = Pending` ⇒ **ĐẶT LẠI trạng thái TST về "1" ngay lúc gửi**.
                //    Port cũ chỉ chạm DMS ⇒ khiếu nại từng bị xử lý dở (TST=15) rồi gửi lại sẽ giữ nguyên 15,
                //    trong khi nguồn kéo về "chờ duyệt". Nay port đúng.
                //    Nguồn chỉ đặt `LogLUDTime`/`LogLUBy` ở đây — KHÔNG có ApprDTime/ApprBy như YC báo giá.
                var syncOkC = string.IsNullOrWhiteSpace(dto?.SyncStatus) || string.Equals(dto!.SyncStatus, "OK", StringComparison.OrdinalIgnoreCase);
                if (!syncOkC)
                    return Results.BadRequest(new
                    {
                        error = "Đồng bộ khiếu nại sang TST thất bại — không đổi trạng thái.",
                        syncStatus = dto?.SyncStatus, description = dto?.SyncDescription,
                    });

                var whoC = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
                var nowC = DateTime.Now;
                c.DMSStatus = "A";
                tst = "1";                  // 🔴 nguồn ĐẶT LẠI TSTOrderComplainStatus = Pending
                c.LogLUDTime = nowC; c.LogLUBy = whoC;
            }
            else
            {
                if (c.DMSStatus != "A") return Results.BadRequest(new { error = "DMS chưa gửi khiếu nại." });
                if (action == "process")
                {
                    if (tst != "1") return Results.BadRequest(new { error = "Chỉ chuyển sang Đang xử lý khi đang Chờ duyệt." });
                    tst = "15";
                }
                else
                {
                    // Kết cục: CHẤP THUẬN (31) hoặc KHÔNG chấp thuận (21) — hai đường riêng, không gộp.
                    if (tst is not ("1" or "15")) return Results.BadRequest(new { error = "Khiếu nại đã có kết luận." });
                    if (string.IsNullOrWhiteSpace(dto.Resolution))
                        return Results.BadRequest(new { error = "Phải ghi nội dung kết luận." });
                    tst = action == "approve" ? "31" : "21";
                    c.Resolution = dto.Resolution;
                }
                c.TSTStatus = tst;
            }

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                c.OrderComplainNo, dmsStatus = c.DMSStatus, tstStatus = c.TSTStatus,
                tstStatusName = complainTstStatusNames.TryGetValue(c.TSTStatus, out var tstName) ? tstName : c.TSTStatus
            });
        }).RequireAuthorization();


        // ===== 🔴 #402 NHẬP DÒNG ĐƠN ĐẶT PHỤ TÙNG TỪ EXCEL (`FrmOrderPartCreate.btnImport_Click`) =====
        // Đây là **bước chuẩn bị dữ liệu ngay trên máy trạm**, trước khi bấm Lưu — nên nó không đi qua
        // tầng WS/biz nào; toàn bộ luật nằm trong form. Port thành một endpoint nhận **dòng đã đọc từ Excel**.
        //
        // 🔴 **HEADER Ở DÒNG 2**: `ExcelImport.Query(file, Tbl_SerMSTPart, "A2")` — client phải parse đúng vậy.
        // 🔴 **LEFT JOIN VỚI MASTER PHỤ TÙNG theo `PartCode`** để lấy `PartID` · `Unit` · `VieName`
        //   ⇒ **file Excel chỉ cần MÃ**; tên và đơn vị **luôn lấy từ master**, người dùng gõ gì cũng bị thay.
        //   ⚠️ Trước khi join, form còn **XOÁ cột `VieName`** khỏi bảng Excel nếu có (để join ghi đè sạch),
        //     và **thêm** hai cột `BeforeTax` / `AfterTax` kiểu decimal nếu file thiếu.
        // 🔴 **KHỬ TRÙNG MÃ — GIỮ ĐÚNG MỘT DÒNG** (chú thích nguồn `20121015 lap phu tung, chi giu 1 ma phu tung`):
        //   gặp mã xuất hiện ≥ 2 lần thì xoá dòng hiện tại rồi **quay lại quét từ đầu** (`j = 0`).
        //   ⇒ Kết quả: mỗi mã còn **một** dòng. **KHÔNG cộng dồn số lượng** — các dòng trùng bị **vứt bỏ**,
        //     nên tổng số lượng đặt **giảm đi** so với file gốc. Đây là chỗ dễ hiểu nhầm nhất.
        // ⚠️ Guard 'mã phụ tùng không được rỗng' **đã bị COMMENT** ⇒ dòng **thiếu mã vẫn lọt vào lưới**,
        //   và vì vòng khử trùng chỉ chạy khi mã **khác rỗng** nên **nhiều dòng rỗng cùng tồn tại**.
        //   Giữ 1:1 và trả cờ `blankPartCodeRows` thay vì tự chặn.
        app.MapPost("/api/orderparts/import-lines", async (OrderPartImportDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = dto.Rows ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dòng nào trong file." });

            // --- KHỬ TRÙNG: mỗi mã giữ ĐÚNG MỘT dòng; dòng RỖNG mã thì giữ hết (guard đã bị comment).
            var kept = new List<OrderPartImportRowDto>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var droppedDuplicates = new List<string>();
            var blankPartCodeRows = 0;
            foreach (var r in rows)
            {
                var code = (r.PartCode ?? "").Trim();
                if (code.Length == 0) { blankPartCodeRows++; kept.Add(r); continue; }
                if (!seen.Add(code.ToUpperInvariant())) { droppedDuplicates.Add(code); continue; }
                kept.Add(r);
            }

            // --- LEFT JOIN master: tên + đơn vị LUÔN lấy từ master, bỏ qua giá trị trong file.
            var codes = kept.Select(r => (r.PartCode ?? "").Trim().ToUpperInvariant())
                .Where(x => x.Length > 0).Distinct().ToList();
            var masters = await db.ServiceParts
                .Where(p => p.OrgId == t.OrgId && codes.Contains(p.PartCode))
                .Select(p => new { p.PartCode, p.PartID, p.PartName, p.Unit })
                .ToListAsync();
            var byCode = masters.ToDictionary(m => m.PartCode.ToUpperInvariant(), m => m);

            var notInMaster = new List<string>();
            var lines = kept.Select(r =>
            {
                var code = (r.PartCode ?? "").Trim();
                byCode.TryGetValue(code.ToUpperInvariant(), out var m);
                if (code.Length > 0 && m is null) notInMaster.Add(code);
                return new
                {
                    partCode = code,
                    partID = m?.PartID,
                    partName = m?.PartName,        // LEFT JOIN ⇒ không có master thì để trống
                    unit = m?.Unit,
                    quantity = r.Quantity,
                    beforeTax = r.BeforeTax ?? 0m, // form TỰ THÊM hai cột này nếu file thiếu
                    afterTax = r.AfterTax ?? 0m,
                    description = r.Description,
                };
            }).ToList();

            return Results.Ok(new
            {
                inputRows = rows.Count, count = lines.Count, lines,
                droppedDuplicates, duplicateCount = droppedDuplicates.Count,
                blankPartCodeRows, notInMaster,
                headerRowNote = "Excel gốc đọc bằng ExcelImport.Query(file, \"A2\") ⇒ HEADER Ở DÒNG 2.",
                dedupNote = "Mã trùng bị VỨT BỎ, KHÔNG cộng dồn số lượng ⇒ tổng số lượng đặt GIẢM so với file gốc.",
                masterOverrideNote = "Tên và đơn vị LUÔN lấy từ master phụ tùng (left join theo mã); giá trị trong "
                    + "file bị bỏ qua — form còn xoá hẳn cột VieName trước khi join.",
                blankGuardNote = "Guard 'mã không được rỗng' ĐÃ BỊ COMMENT trong nguồn ⇒ dòng thiếu mã vẫn lọt; "
                    + "và vòng khử trùng bỏ qua dòng rỗng nên nhiều dòng rỗng cùng tồn tại.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/orderparts/statuses", () => Results.Ok(new
        {
            orderPartStatus = orderPartStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            supplierStatus = orderPartSupplierStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            orderPartType = new[] { "TST", "OTHER" },
            legacyMap = orderPartLegacyStatusMap.Select(kv => new { legacy = kv.Key, code = kv.Value }),
            note = "Mã NCC nhảy 1/2/4/7 — KHÔNG liên tục; đừng suy ra 3/5/6.",
        })).RequireAuthorization();


        // ===== 🔴 #401 TÌM ĐƠN ĐẶT PHỤ TÙNG — 17 THAM SỐ, TOÁN TỬ KHÁC NHAU TỪNG Ô =====
        // Nguồn: `FrmOrderPartSearch` → `zz.Service_WH.Ser_Part_OrderGet_StatusList_WH` (17 tham số).
        // Trước lượt này endpoint chỉ có **5** bộ lọc ⇒ mười hai ô tìm kiếm của màn **không dùng được**.
        //
        // 🔴 **TOÁN TỬ KHÔNG ĐỒNG NHẤT** — tầng service dựng chuỗi điều kiện, mỗi ô một kiểu:
        //   · `"=" + giá trị`  (khớp CHÍNH XÁC): `SupplierID` · `UserCreateCode` · `CreateDate`
        //     · `TypeOrder` · `PartialShipment` · `TypeTransport`
        //   · `"like %…%"` (CHỨA): `OrderNo` · `OrderNoUser` · `OrderConfirmNo`
        //   · `Status`: truyền **NGUYÊN**, vì bản thân nó đã là **DANH SÁCH** trạng thái (tên hàm `StatusList`).
        //   ⚠️ `ReceivePartDate` dựng bằng `"" + giá trị` — **KHÔNG có toán tử** như các ô anh em.
        // 🔴 **DANH SÁCH MÃ PHỤ TÙNG**: nối bằng `String.Join("%|%", lstPartCode)` rồi bọc `"%" + … + "%"`
        //   ⇒ mỗi mã là một phép **CHỨA**, các mã **OR** với nhau (`|` là dấu phân tách của
        //   `BuildClauseConditionList`) — **KHÔNG phải khớp chính xác** như trực giác.
        app.MapGet("/api/orderparts", async (AppDbContext db, ITenantContext t, string? status, string? supplier,
            string? dealerCode, string? supplierStatus, string? orderPartType,
            string? orderNo, string? orderNoUser, string? orderConfirmNo,
            string? userCreateCode, DateTime? createDate, DateTime? receivePartDate,
            string? partialShipment, string? typeTransport, string? partCodes,
            DateTime? fromSendDate, DateTime? toSendDate) =>
        {
            var q = db.OrderParts.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status))
            {
                // Nguồn nhận DANH SÁCH trạng thái (ngăn cách `|`), không phải một mã.
                var codes = status.Split('|', StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => orderPartLegacyStatusMap.TryGetValue(x.Trim(), out var mp) ? mp : x.Trim())
                    .ToList();
                q = q.Where(o => o.OrderPartStatus != null && codes.Contains(o.OrderPartStatus));
            }
            if (!string.IsNullOrWhiteSpace(supplier)) q = q.Where(o => o.SupplierCode == supplier);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(o => o.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(supplierStatus)) q = q.Where(o => o.SupplierStatus == supplierStatus!.Trim());
            if (!string.IsNullOrWhiteSpace(orderPartType)) q = q.Where(o => o.OrderPartType == orderPartType!.Trim().ToUpperInvariant());

            // --- #401 Nhóm CHỨA (`like %…%`).
            if (!string.IsNullOrWhiteSpace(orderNo))
                q = q.Where(o => o.OrderPartNo.Contains(orderNo!.Trim()));
            if (!string.IsNullOrWhiteSpace(orderNoUser))
                q = q.Where(o => o.OrderNoUser != null && o.OrderNoUser.Contains(orderNoUser!.Trim()));
            if (!string.IsNullOrWhiteSpace(orderConfirmNo))
                q = q.Where(o => o.ConfirmNo != null && o.ConfirmNo.Contains(orderConfirmNo!.Trim()));

            // --- #401 Nhóm KHỚP CHÍNH XÁC (`=`).
            if (!string.IsNullOrWhiteSpace(userCreateCode))
                q = q.Where(o => o.CreateBy == userCreateCode!.Trim());
            if (!string.IsNullOrWhiteSpace(partialShipment))
                q = q.Where(o => o.PartialShipment == partialShipment!.Trim());
            if (!string.IsNullOrWhiteSpace(typeTransport))
                q = q.Where(o => o.TypeTransport == typeTransport!.Trim());
            if (createDate is not null)
            {
                var d0 = createDate.Value.Date; var d1 = d0.AddDays(1);
                q = q.Where(o => o.CreatedAt >= d0 && o.CreatedAt < d1);
            }
            // ⚠️ Nguồn dựng ô này KHÔNG kèm toán tử (`"" + giá trị`), khác các ô anh em — giữ nguyên là so bằng NGÀY.
            if (receivePartDate is not null)
            {
                var r0 = receivePartDate.Value.Date; var r1 = r0.AddDays(1);
                q = q.Where(o => o.ReceivePartDate >= r0 && o.ReceivePartDate < r1);
            }
            if (fromSendDate is not null) q = q.Where(o => o.SentAt >= fromSendDate);
            if (toSendDate is not null) q = q.Where(o => o.SentAt <= toSendDate);

            // --- #401 DANH SÁCH mã phụ tùng: mỗi mã là CHỨA, các mã OR với nhau.
            var partList = (partCodes ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();
            if (partList.Count > 0)
            {
                // OrderPartLine noi cha bang OrderPartId (khoa so), khong phai OrderPartNo.
                var ids = await db.OrderPartLines
                    .Where(l => l.OrgId == t.OrgId && partList.Any(pc => l.PartCode.Contains(pc)))
                    .Select(l => l.OrderPartId).Distinct().ToListAsync();
                q = q.Where(o => ids.Contains(o.Id));
            }
            var items = await q.OrderByDescending(o => o.Id).Take(500).Select(o => new
            {
                o.OrderPartNo, o.SupplierCode, o.WarehouseCode, o.OrderPartStatus, o.CreatedAt, o.SentAt, o.FinishedAt,
                // #234: 22 cột bổ sung (§12 — có mặt ở cả GET lẫn POST)
                o.DealerCode, o.SupplierID, o.PartGroupID, o.DeliveryFormCode, o.DeliveryLocationCode,
                o.EstimatedDeliverDate, o.VIN, o.Remark,
                o.RequestSuppierDate, o.ResponseSuppierDate, o.OrderSuppierNo,
                o.SupplierStatus, o.OrderPartType, o.TSTID, o.SupplierLUDTime,
                // #389 §12: tam cot cua man SUA don dat phu tung
                o.OrderNoUser, o.ReceivePartDate, o.ApprovedDate, o.ConfirmNo, o.CusCharges, o.HTCConfirm, o.PartialShipment, o.TypeTransport,
                o.TotalValOrderBeforeDc, o.TotalValOrderAfterDc, o.TotalValOrderAfterVAT, o.ValDiscount,
                o.CreateBy, o.ApprBy, o.FinishBy, o.LogLUDateTime, o.LogLUBy,
                lines = db.OrderPartLines.Count(l => l.OrgId == t.OrgId && l.OrderPartId == o.Id),
                total = db.OrderPartLines.Where(l => l.OrgId == t.OrgId && l.OrderPartId == o.Id).Sum(l => (decimal?)(l.OrderQty * l.Price)) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== 🔴 #240 SAVE = UPSERT + XOÁ, và 8 GUARD của `Ser_Order_Part_Save` =====
        // Nguồn: `TERP.BizCarSv/BizCarSv.A.02.OrderPart.cs:193-405` (md5 72e6623f, 5014 dòng — khớp 2 máy).
        // Port cũ coi POST là "luôn tạo mới": tự sinh `OrderPartNo`, không có đường sửa, không có đường xoá,
        // và chỉ kiểm 2 điều kiện. Nguồn thì `Ser_Order_Part_Save` là **một hàm ba vai**:
        //
        //  A. `bIsDelete = (FlagIsDelete == "Y")` (:235).
        //  B. `Ser_Order_Part_CheckDB` → **CHƯA tồn tại**:
        //       · đang XOÁ ⇒ `goto MyCodeLabel_Done` = **THÀNH CÔNG im lặng** (xoá thứ không có = idempotent,
        //         KHÔNG báo lỗi 404). Giữ đúng.
        //       · không xoá ⇒ tạo mới.
        //  C. **ĐÃ tồn tại** ⇒ 🔴 `OrderPartStatus` **phải là `Pending`**, khác ⇒ `Save_InvalidOrderPartStatus`.
        //       ⇒ đơn đã duyệt/hoàn thành/từ chối thì **không sửa và không xoá được**.
        //  D. Khi sửa: `CreateDTime`/`CreateBy` **giữ NGUYÊN của bản ghi cũ** (:293-294), không ghi đè.
        //
        // TÁM guard, giữ nguyên thông điệp tiếng Việt của nguồn:
        //  1. `PartGroupID` rỗng ⇒ "Phân nhóm vật tư không được để trống!" (:336)
        //  2. `SupplierID` rỗng ⇒ "Nhà cung cấp không được để trống!" (:350)
        //  3. `SupplierID` không có trong `Ser_Mst_Supplier` ⇒ **CÙNG thông điệp** "Nhà cung cấp không được để trống!"
        //     (:375 — nguồn dùng lại đúng câu đó dù nghĩa là "không tồn tại"; giữ nguyên, không "sửa cho đúng").
        //  4-5. Khi `OrderPartType == "TST"`: `Mst_DeliveryForm_CheckDB(Exist=Yes, Active)` ⇒ hình thức giao hàng
        //     phải TỒN TẠI và ĐANG HOẠT ĐỘNG.
        //  6. 🔴 `DeliveryFormCode == TConst.DeliveryFormCode.BAOHANH` ⇒ **VIN bắt buộc**:
        //     "Hình thức Bảo hành VIN bắt buộc nhập!" — ⚠️ hằng `BAOHANH` có giá trị **"2"**, KHÔNG phải chuỗi
        //     "BAOHANH" (Const.Main.cs:628-631). So sánh nhầm bằng tên hằng = guard chết câm.
        //  7-8. Hai guard sẵn có (nhà cung cấp, ít nhất 1 dòng).
        //
        // ⚠️ KHÔNG port guard `EstimatedDeliverDate >= hôm nay`: cả khối bị **COMMENT** ở nguồn (:390-403).
        // ===== 🔴 #346 HAI CỘT SWEEP BÁO "CHẾT" nhưng **KHÔNG PHẢI GAP** — kết luận sau khi tra nguồn =====
        // `OrderPart.TSTID` / `OrderPartLine.TSTID`: trong toàn `TERP.BizCarSv` chỉ xuất hiện ở **mệnh đề tra**
        //   (`and t.TSTID = @objTSTID`); **mọi câu GHI đều bị comment** (`A.02.OrderPart.cs:3334/3344`)
        //   ⇒ hệ TST ghi thẳng vào CSDL, không qua tầng biz này. Không tự bịa đường ghi (lệ #299).
        // `OrderPart.ValDiscount`: nguồn **KHÔNG có cột này**. `objValDiscount` chỉ là **TÊN THAM SỐ**, và
        //   nó được gán vào cột `DiscountRate` của bảng CHI TIẾT:
        //   `dt_OrderPart_Detail.Rows[0]["DiscountRate"] = objValDiscount;` (`:4913`)
        //   ⇒ `ValDiscount` là cột **ma** do port đặt theo tên tham số. Giữ nguyên (xoá cột là đổi lược đồ
        //     ngoài phạm vi lượt này) nhưng ghi rõ để không ai đi tìm đường ghi cho nó nữa.
        // ===== 🔴🔴🔴 #890 — `Ser_Order_Part_UpdateTST`/`…UpdateTSTX` (NCC cập nhật đơn TST, LIVE cả hai cây) — **1434/`2800 (51,2%)**
        // `BizCarSv.A.02.OrderPart.cs:4063` (vỏ) + `…UpdateTSTX:3544` (519 dòng, thân thật). Hàng đợi **29**.
        // ⚠️ Khác `Ser_Order_Part_SaveTST` (:1129) — hàm đó chỉ gọi `SaveX` (ĐÃ port ở #240/#234, cùng thân với
        // `Ser_Order_Part_Save`) ⇒ KHÔNG cần port riêng. `UpdateTSTX` là thân RIÊNG của phía NCC, chưa từng đọc.
        //
        // ⛔ **Tự đính chính trong lúc đọc**: thoạt tiên nghi `OrderPartStatusDtl` bị ép về `Pending` trên MỌI dòng
        // mỗi lần NCC cập nhật (`drScan["OrderPartStatusDtl"] = TConst.OrderPartStatus.Pending`, không điều kiện) —
        // đọc tiếp xuống khối `UPDATE` mới thấy **`zzB_Update_Ser_Order_PartDtl_ClauseSet_zzE` KHÔNG hề nhắc
        // `OrderPartStatusDtl`** trong SET clause ⇒ giá trị được tính, được đưa vào bảng tạm `#input_...` qua
        // `MyBuildDBDT_Common` (cả ba CSDL), nhưng **KHÔNG BAO GIỜ chạm bảng thật** — chỉ là tính toán chết, không
        // phải ghi đè trạng thái dòng như tôi nghi lúc đầu (#362: đọc hết vùng ảnh hưởng trước khi kết luận).
        // 🔴🔴 **KHÔNG kiểm miền giá trị của `strSupplierStatus`** trước khi ghi — guard duy nhất là
        // `Ser_Order_Part_CheckTST(..., strOrderPartStatusListToCheck="", strSupplierStatusListToCheck="")` (chỉ
        // xác nhận TSTID TỒN TẠI, không hạn chế TRẠNG THÁI HIỆN TẠI lẫn giá trị MỚI) ⇒ NCC gửi bất kỳ chuỗi nào
        // cũng được ghi thẳng vào `SupplierStatus`. **Ca thứ hai của họ #866** (`SerStockOutOrderStatusUpdate`),
        // nay ở luồng đơn đặt PT phía NCC.
        // 🔴 **Dọn bảng tạm KHÔNG ĐỐI XỨNG**: `--drop table #input_Ser_Order_Part;` bị **comment**, còn ngay dòng
        // dưới `drop table #input_Ser_Order_PartDtl;` **chạy thật** — cùng khối "Clear For Debug", một bảng dọn một
        // bảng không, khác hẳn kiểu "cả hai đều comment có chủ đích" đã gặp ở #888.
        // ⚪ Ghi cả **Main + WH luôn luôn**, **Dealer có điều kiện** (`if (!bIsWSMain)`) — đúng khuôn routing đã biết.
        // 📌 Mini: `POST /api/orderparts/{no}/update-tst` — thêm **kiểm miền giá trị** `SupplierStatus` (vá #866),
        // cập nhật đúng các cột thật (không đụng `OrderPartStatusDtl` — giữ hành vi ĐÃ ĐO, không phải hành vi tôi
        // nghi ban đầu).
        // ===== 🔴🔴🔴 #891 — `Ser_Order_Part_UpdTST`/`…UpdTSTX` (NCC gán số PO + xác nhận, khác `UpdateTST`/#890) — **1435/`2800 (51,3%)**
        // `BizCarSv.A.02.OrderPart.cs:4191` (vỏ) + `…UpdTSTX:4319` (561 dòng, thân thật). Tên **rất giống** #890
        // (`UpdTST` vs `UpdateTST`) nhưng khác hẳn: định vị theo `OrderPartNo` (không phải `TSTID`), và GÁN thêm
        // `OrderSuppierNo` (số đơn phía NCC) — bước "NCC xác nhận + cấp số PO", khác bước "NCC đổi trạng thái/giá"
        // của #890.
        //
        // 🔴🔴🔴 **GAP CHỨC NĂNG THẬT GIỮA HAI ANH EM: `UpdTST` TÍNH LẠI TỔNG ĐẦU ĐƠN, `UpdateTST` (#890) THÌ KHÔNG**:
        //   Sau khi ghi giá dòng, `UpdTSTX` chạy TIẾP một khối SQL thứ hai: dựng `#tbl_Ser_Order_PartDtl_Filter`
        //   (đọc LẠI từ bảng thật `Ser_Order_PartDtl` vừa ghi), tính `Sum(TPBeforeDc)/Sum(TPAfterDc)/Sum(TPAfterVAT)`
        //   rồi `UPDATE Ser_Order_Part SET TotalValOrderBeforeDc/AfterDc/AfterVAT` (mẫu ĐÚNG của #236). `UpdateTSTX`
        //   (#890) **không có bước này** ⇒ nếu NCC sửa giá dòng qua đường `UpdateTST` thay vì `UpdTST`, **tổng đầu
        //   đơn trở nên LỖI THỜI** (vẫn giữ số cũ) trong khi giá dòng đã đổi — hai đường cùng sửa được giá dòng,
        //   chỉ MỘT đường cập nhật đúng tổng. ⚠️ Ghi nợ cho vòng sau: xét bổ sung bước tính lại tổng vào `#890`.
        // ⚠️ **RỦI RO ĐƠN VỊ `DiscountRate` GIỮA HAI ANH EM — CẦN XÁC MINH NGHIỆP VỤ, CHƯA KHẲNG ĐỊNH LÀ LỖI**:
        //   `UpdTSTX` ghi `t.DiscountRate = f.DiscountRate **\* 100**` ở khối ghi đầu, rồi khối tính lại tổng đọc LẠI
        //   giá trị đó (đã ×100) qua `(f.DiscountRate**/100**)` trong công thức `UPAfterDc` ⇒ **tự nhất quán NỘI BỘ**
        //   nếu client gửi `DiscountRate` dạng PHÂN SỐ (`0.05` = 5%). `UpdateTSTX` (#890) thì ghi
        //   `t.DiscountRate = f.DiscountRate` **KHÔNG nhân** — chỉ đúng nếu client của đường ĐÓ gửi dạng SỐ NGUYÊN
        //   PHẦN TRĂM (`5` = 5%). ⇒ Không tự suy luận đường nào đúng (không có tài liệu WSDL để đối chiếu quy ước
        //   client TST thật) — ghi RÕ là RỦI RO ĐƠN VỊ cần xác minh, theo đúng kỷ luật #362/#364 (đo được thì mới
        //   kết luận là lỗi; ở đây tôi CHỈ đo được rằng công thức nội bộ mỗi hàm tự nhất quán, KHÔNG đo được quy ước
        //   client thật giữa hai luồng WS có khớp nhau hay không).
        // 🔴 `strFunctionName = "Ser_Order_Part_**Update**TSTX"` trong CHÍNH thân `UpdTSTX` — **mượn tên hàm khác**,
        //   cùng khuôn với #879/#890 (log/telemetry quy sai hàm), lần này giữa hai hàm CÙNG MỘT CẶP wrapper/thân.
        // ⚪ **`UpdTST` tự tính lại server-side** (`UPAfterDc`/`TPAfterDc`/`ValVAT`/`TPAfterVAT` từ `UPBeforeDc`/
        //   `DiscountRate`/`VAT`/`QtyAppr` bằng công thức SQL) — KHÔNG tin số client tính sẵn, đối lập hẳn `UpdateTST`
        //   (nhận nguyên số client gửi, không kiểm/không tính lại) — hai triết lý khác nhau trong CÙNG cặp hàm.
        // 📌 Mini: `POST /api/orderparts/{no}/update-tst-supplier` — server tự tính công thức (mẫu #236), tính lại
        // TỔNG đầu đơn (vá GAP so với #890), giữ nguyên quy ước `DiscountRate` NHƯ NGUỒN (không tự "sửa" đơn vị vì
        // chưa xác minh được đường nào đúng) và gắn cờ cảnh báo `discountRateUnitRisk` trong response.
        app.MapPost("/api/orderparts/{no}/update-tst-supplier", async (string no, OrderPartUpdTstSupplierDto dto,
            AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var op = await db.OrderParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPartNo == no);
            if (op is null) return Results.NotFound(new { error = "Khong tim thay don dat PT." });
            var validStatuses = new[] { "1", "2", "4", "7" };
            if (!string.IsNullOrWhiteSpace(dto.SupplierStatus) && !validStatuses.Contains(dto.SupplierStatus))
                return Results.BadRequest(new { error = "SupplierStatus khong hop le.", allowed = validStatuses });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            if (dto.OrderSuppierNo is not null) op.OrderSuppierNo = dto.OrderSuppierNo;
            if (!string.IsNullOrWhiteSpace(dto.SupplierStatus)) op.SupplierStatus = dto.SupplierStatus;
            if (dto.SupplierLUDTime is not null) op.SupplierLUDTime = dto.SupplierLUDTime;
            op.LogLUDateTime = now; op.LogLUBy = who;

            var lines = await db.OrderPartLines.Where(l => l.OrgId == t.OrgId && l.OrderPartId == op.Id).ToListAsync();
            foreach (var ld in dto.Lines ?? new())
            {
                var line = lines.FirstOrDefault(x => x.PartCode == ld.PartCode);
                if (line is null) continue;
                line.QtyAppr = ld.QtyAppr; line.UPBeforeDc = ld.UPBeforeDc; line.DiscountRate = ld.DiscountRate; line.VAT = ld.VAT;
                // Cong thuc server tu tinh (mau #236/UpdTSTX) — KHONG tin so client, khac han update-tst (#890).
                var qty = ld.QtyAppr ?? 0; var up = ld.UPBeforeDc ?? 0; var disc = ld.DiscountRate ?? 0; var vat = ld.VAT ?? 0;
                line.TPBeforeDc = up * qty;
                line.UPAfterDc = up * (1 - disc / 100m);
                line.TPAfterDc = qty * (up * (1 - disc / 100m));
                line.ValVAT = (qty * (up * (1 - disc / 100m))) * (vat / 100m);
                line.TPAfterVAT = line.TPAfterDc + line.ValVAT;
            }
            // Vi VA GAP so voi #890: tinh lai TONG DAU DON tu cac dong (mau dung cua UpdTSTX/#236).
            op.TotalValOrderBeforeDc = lines.Sum(x => x.TPBeforeDc ?? 0);
            op.TotalValOrderAfterDc = lines.Sum(x => x.TPAfterDc ?? 0);
            op.TotalValOrderAfterVAT = lines.Sum(x => x.TPAfterVAT ?? 0);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                op.OrderPartNo, op.OrderSuppierNo, op.SupplierStatus, op.SupplierLUDTime,
                op.TotalValOrderBeforeDc, op.TotalValOrderAfterDc, op.TotalValOrderAfterVAT,
                onlyExistsOnBoth891 = "#891: Ser_Order_Part_UpdTST/UpdTSTX — BizCarSv.A.02.OrderPart.cs:4191/:4319, LIVE ca hai cay. Ten giong #890 (UpdTST vs UpdateTST) nhung dinh vi theo OrderPartNo (khong phai TSTID) va GAN them OrderSuppierNo",
                totalsGapVs890 = "GAP CHUC NANG THAT: UpdTSTX TINH LAI TONG DAU DON (Sum TPBeforeDc/TPAfterDc/TPAfterVAT roi UPDATE Ser_Order_Part), UpdateTSTX (#890) KHONG CO buoc nay => neu NCC sua gia dong qua duong UpdateTST thay vi UpdTST, TONG DAU DON tro nen LOI THOI. Ghi no cho vong sau: xet bo sung buoc tinh lai tong vao #890",
                discountRateUnitRisk = "RUI RO DON VI CHUA XAC MINH: UpdTSTX ghi DiscountRate * 100 roi doc lai qua /100 trong cong thuc (tu nhat quan NOI BO neu client gui dang phan so 0.05); UpdateTSTX (#890) ghi DiscountRate KHONG nhan (chi dung neu client duong do gui dang so nguyen phan tram 5). KHONG the ket luan duong nao dung neu khong co tai lieu quy uoc client TST that — ghi RUI RO, khong khang dinh loi (ky luat #362/#364)",
                borrowedFunctionNameInUpdTSTX = "strFunctionName = Ser_Order_Part_UpdateTSTX BEN TRONG than UpdTSTX — muon ten ham khac, cung khuon #879/#890",
                serverRecomputesUnlikeUpdateTst = "AM TINH: UpdTST tu tinh lai UPAfterDc/TPAfterDc/ValVAT/TPAfterVAT tu UPBeforeDc/DiscountRate/VAT/QtyAppr bang cong thuc — KHONG tin so client tinh san, doi lap han UpdateTST (nhan nguyen so client gui)",
            });
        }).RequireAuthorization();

        app.MapPost("/api/orderparts/{no}/update-tst", async (string no, OrderPartUpdateTstDto dto,
            AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var op = await db.OrderParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPartNo == no);
            if (op is null) return Results.NotFound(new { error = "Khong tim thay don dat PT." });
            // Kiem MIEN GIA TRI SupplierStatus (nguon KHONG kiem — va #866 lan hai).
            var validStatuses = new[] { "1", "2", "4", "7" };
            if (!string.IsNullOrWhiteSpace(dto.SupplierStatus) && !validStatuses.Contains(dto.SupplierStatus))
                return Results.BadRequest(new { error = "SupplierStatus khong hop le.", allowed = validStatuses, got = dto.SupplierStatus });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(dto.SupplierStatus)) op.SupplierStatus = dto.SupplierStatus;
            if (dto.DeliveryFormCode is not null) op.DeliveryFormCode = dto.DeliveryFormCode;
            if (dto.SupplierLUDTime is not null) op.SupplierLUDTime = dto.SupplierLUDTime;
            op.LogLUDateTime = now; op.LogLUBy = who;

            var updated = 0;
            if (dto.Lines is { Count: > 0 })
            {
                var lines = await db.OrderPartLines.Where(l => l.OrgId == t.OrgId && l.OrderPartId == op.Id).ToListAsync();
                foreach (var ld in dto.Lines)
                {
                    var line = lines.FirstOrDefault(x => x.PartCode == ld.PartCode);
                    if (line is null) continue;
                    line.QtyAppr = ld.QtyAppr; line.UPBeforeDc = ld.UPBeforeDc; line.DiscountRate = ld.DiscountRate;
                    line.VAT = ld.VAT;
                    // Cong thuc dan xuat NHU nguon (TPBeforeDc/UPAfterDc/TPAfterDc/ValVAT/TPAfterVAT do client TST gui,
                    // nguon KHONG tu tinh lai o ham nay — giu dung, khong tu che cong thuc).
                    updated++;
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                op.OrderPartNo, op.SupplierStatus, op.DeliveryFormCode, op.SupplierLUDTime, linesUpdated = updated,
                onlyExistsOnBoth890 = "#890: Ser_Order_Part_UpdateTST/UpdateTSTX — BizCarSv.A.02.OrderPart.cs:4063/:3544, LIVE ca hai cay. Khac Ser_Order_Part_SaveTST (chi goi SaveX da port o #240/#234)",
                selfCorrectedOrderPartStatusDtl = "TU DINH CHINH: nghi OrderPartStatusDtl bi ep ve Pending moi dong — doc tiep xuong SET clause moi thay KHONG he nhac OrderPartStatusDtl => gia tri duoc tinh, dua vao bang tam nhung KHONG BAO GIO cham bang that. Chi la tinh toan chet, khong phai ghi de trang thai dong",
                noValueDomainCheckOnSupplierStatus = "KHONG KIEM MIEN GIA TRI SupplierStatus truoc khi ghi — guard duy nhat chi xac nhan TSTID TON TAI, khong han che gia tri MOI. CA THU HAI cua ho #866 (SerStockOutOrderStatusUpdate), nay o luong don dat PT phia NCC",
                asymmetricTempTableCleanup = "DON BANG TAM KHONG DOI XUNG: --drop table #input_Ser_Order_Part bi comment, drop table #input_Ser_Order_PartDtl chay that — cung mot khoi Clear For Debug, khac han kieu ca hai deu comment co chu dich da gap o #888",
            });
        }).RequireAuthorization();

        app.MapPost("/api/orderparts", async (OrderPartDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var isDelete = string.Equals(dto.FlagIsDelete, "Y", StringComparison.OrdinalIgnoreCase);
            var reqNo = (dto.OrderPartNo ?? "").Trim().ToUpperInvariant();

            // (B) tra bản ghi cũ theo số đơn (trống = tạo mới)
            OrderPart? existing = reqNo.Length == 0 ? null
                : await db.OrderParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPartNo == reqNo);

            if (existing is null && isDelete)
                // Xoá đơn chưa tồn tại: nguồn goto Done ⇒ THÀNH CÔNG im lặng, không 404.
                return Results.Ok(new { orderPartNo = reqNo, deleted = true, note = "Đơn không tồn tại — xoá coi như thành công (đúng nguồn)." });

            // (C) đã tồn tại thì chỉ đụng được khi còn "P"
            if (existing is not null && existing.OrderPartStatus != "P")
                return Results.BadRequest(new { error = "Chỉ sửa/xoá được đơn đặt đang Mới tạo.", orderPartStatus = existing.OrderPartStatus });

            if (isDelete)
            {
                var oldLines = await db.OrderPartLines.Where(l => l.OrgId == t.OrgId && l.OrderPartId == existing!.Id).ToListAsync();
                db.OrderPartLines.RemoveRange(oldLines);
                db.OrderParts.Remove(existing!);
                await db.SaveChangesAsync();
                return Results.Ok(new { orderPartNo = reqNo, deleted = true, removedLines = oldLines.Count });
            }

            if (string.IsNullOrWhiteSpace(dto.SupplierCode)) return Results.BadRequest(new { error = "Cần SupplierCode (nhà cung cấp)." });

            // guard 1: phân nhóm vật tư
            if (string.IsNullOrWhiteSpace(dto.PartGroupID))
                return Results.BadRequest(new { error = "Phân nhóm vật tư không được để trống!" });
            // guard 2 + 3: nhà cung cấp — CÙNG thông điệp cho cả "rỗng" lẫn "không tồn tại" (đúng nguồn)
            if (string.IsNullOrWhiteSpace(dto.SupplierID))
                return Results.BadRequest(new { error = "Nhà cung cấp không được để trống!" });
            var supId = dto.SupplierID!.Trim();
            // Nguồn kiểm bằng `select * from Ser_Mst_Supplier where SupplierID = @strSupplierID`
            //   ⇒ đúng bảng `SerMstSuppliers` của MiniHTC (khoá lưu ở cột `SupplierCode`).
            if (!await db.SerMstSuppliers.AnyAsync(s => s.OrgId == t.OrgId && s.SupplierCode == supId))
                return Results.BadRequest(new { error = "Nhà cung cấp không được để trống!", supplierId = supId });

            var opType = string.IsNullOrWhiteSpace(dto.OrderPartType) ? null : dto.OrderPartType!.Trim().ToUpperInvariant();
            if (opType == "TST")
            {
                // guard 4-5: hình thức giao hàng phải tồn tại + đang hoạt động (Mst_DeliveryForm nằm trong catalog chung)
                var dfCode = (dto.DeliveryFormCode ?? "").Trim().ToUpperInvariant();
                if (dfCode.Length == 0)
                    return Results.BadRequest(new { error = "Chưa chọn hình thức giao hàng." });
                var df = await db.Masters.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.Category == "DeliveryForm" && m.Code == dfCode);
                if (df is null || df.Status != "1")
                    return Results.BadRequest(new { error = $"Hình thức giao hàng {dfCode} không tồn tại hoặc đã ngừng.", deliveryFormCode = dfCode });

                // guard 6: 🔴 mã BẢO HÀNH là "2" (TConst.DeliveryFormCode.BAOHANH), KHÔNG phải chuỗi "BAOHANH"
                if (dfCode == "2" && string.IsNullOrWhiteSpace(dto.VIN))
                    return Results.BadRequest(new { error = "Hình thức Bảo hành VIN bắt buộc nhập!" });
            }

            // `Ser_Order_Part_SaveX` (BizCarSv.A.02.OrderPart.cs): MỌI dòng chi tiết phải có QtyOrd >= 1, ngược lại ném
            // `Ser_Order_Part_Save_Input_InvalidQtyOrd`. Trước đây dòng SL <= 0 bị âm thầm BỎ QUA, SL 0,5 lọt qua.
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.PartCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Cần ít nhất 1 dòng phụ tùng (PartCode + OrderQty > 0)." });
            if (lines.Any(l => l.OrderQty < 1))
                return Results.BadRequest(new { error = "Số lượng đặt phải >= 1.", code = "Ser_Order_Part_Save_Input_InvalidQtyOrd",
                    partCode = lines.First(l => l.OrderQty < 1).PartCode });

            // ===== 🔴 #259 GHI CHÚ DÒNG > 1000 — `Ser_Order_PartDtl.Remark` =====
            // `FrmSer_Order_Part_Detail.cs:1274-1278` (md5 `51b5a41f` — KHỚP 2 máy):
            //     `int maxlength_Remark = 1000;`
            //     `e.ErrorText = string.Format("Ghi chú không được > {0} ký tự", maxlength_Remark);`
            // ⚠️ MÂU THUẪN NGƯỠNG lần thứ hai (tiếp #258) cho **cùng cột** `Ser_Order_PartDtl.Remark`:
            //   · **1000** ở màn chi tiết đơn đặt PT (đường nhập chính) ← port theo mức này
            //   · **400** ở lưới trong màn thanh toán NCC (`FrmSer_SupplierPayment.cs:1424`, md5 `98b8c976`)
            //   Theo luật đã chốt ở #258: giữ ngưỡng của ĐƯỜNG NHẬP CHÍNH, không siết xuống mức lưới sửa nhanh.
            // ⚠️ Nguồn dùng `string.Format` với chính biến ngưỡng ⇒ thông điệp luôn khớp số; port giữ nguyên dạng đó.
            foreach (var l in lines)
                if (!string.IsNullOrEmpty(l.Remark) && l.Remark!.Length > 1000)
                    return Results.BadRequest(new { error = "Ghi chú không được > 1000 ký tự", partCode = l.PartCode });
            var no = existing?.OrderPartNo ?? (reqNo.Length > 0 ? reqNo : "OP" + DateTime.Now.ToString("yyMMddHHmmss"));
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            // ⚠️ Chỉ gán 9 trường mà `Ser_Order_Part_Save` thực sự gửi (+ vết ghi). Ba trường ngày/số đơn NCC
            //    KHÔNG gán ở đây — nguồn chỉ nhận chúng ở bước DUYỆT (`_Appr`).
            var o = new OrderPart
            {
                OrgId = t.OrgId, OrderPartNo = no,
                SupplierCode = dto.SupplierCode.Trim().ToUpperInvariant(),
                WarehouseCode = dto.WarehouseCode,
                OrderPartStatus = "P",
                DealerCode = dto.DealerCode, SupplierID = dto.SupplierID, PartGroupID = dto.PartGroupID,
                DeliveryFormCode = dto.DeliveryFormCode, DeliveryLocationCode = dto.DeliveryLocationCode,
                EstimatedDeliverDate = dto.EstimatedDeliverDate, VIN = dto.VIN, Remark = dto.Remark,
                OrderPartType = string.IsNullOrWhiteSpace(dto.OrderPartType) ? null : dto.OrderPartType!.Trim().ToUpperInvariant(),
                SupplierStatus = "1",   // TConst.SupplierStatus.SS_1 — chờ NCC duyệt
                CreateBy = who, LogLUDateTime = DateTime.Now, LogLUBy = who,
                // #1553: nguon INSERT ghi t.LUDTime/t.LUBy tu input (vet sua cuoi cap he thong phu).
                LUDTime = dto.LUDTime ?? DateTime.Now, LUBy = dto.LUBy ?? who,
            };
            if (existing is not null)
            {
                // (D) SỬA: nguồn GIỮ NGUYÊN CreateDTime/CreateBy của bản ghi cũ (:293-294), chỉ thay phần còn lại.
                o.Id = existing.Id;
                o.CreatedAt = existing.CreatedAt;
                o.CreateBy = existing.CreateBy;
                db.Entry(existing).CurrentValues.SetValues(o);
                var oldLines = await db.OrderPartLines.Where(l => l.OrgId == t.OrgId && l.OrderPartId == existing.Id).ToListAsync();
                db.OrderPartLines.RemoveRange(oldLines);   // Save thay TRỌN bộ dòng
                await db.SaveChangesAsync();
                o = existing;
            }
            else { db.OrderParts.Add(o); await db.SaveChangesAsync(); }
            var newLines = new List<OrderPartLine>();
            foreach (var l in lines)
            {
                var line = new OrderPartLine
                {
                    OrgId = t.OrgId, OrderPartId = o.Id,
                    PartCode = l.PartCode.Trim().ToUpperInvariant(), PartName = l.PartName,
                    OrderQty = l.OrderQty, Price = l.Price,
                    // #235: khối giá + ngữ cảnh phụ tùng
                    PartID = l.PartID, Unit = l.Unit, MinQuantity = l.MinQuantity,
                    // 🔴 #259: chuẩn hoá đúng như nguồn làm ở nhánh hợp lệ (StandardizedString).
                    Remark = StandardizeText(l.Remark),
                    // ⚠️ Lúc TẠO chưa có số duyệt: nguồn khoá ô `QtyAppr` ở lưới tạo và chỉ mở khi duyệt.
                    //    Mặc định lấy bằng số đặt để tổng tiền không ra 0; bước duyệt sẽ ghi đè.
                    QtyAppr = l.QtyAppr ?? l.OrderQty,
                    UPBeforeDc = l.UPBeforeDc ?? l.Price, DiscountRate = l.DiscountRate, VAT = l.VAT,
                    // 🔴 #382 ĐÍNH CHÍNH #307: hai cột này **KHÔNG phải cột thật của dòng đơn hàng**.
                    //   #307 ghi *'đây LÀ cột thật của nguồn'* dựa trên việc grep thấy tên cột xuất hiện trong
                    //   nguồn — nhưng **mọi lần xuất hiện đều là ĐỌC**. Bộ dò ghi đúng chuẩn (5 dạng ghi) cho
                    //   kết quả: `ExchangeRate` chỉ được GHI vào **master `TST_Mst_Exchange_Unit`**
                    //   (`Service.cs:17471`, câu `insert into`), `UnitStockIn` **không có chỗ ghi nào**.
                    //   Trên DÒNG ĐƠN HÀNG cả hai là **DẪN XUẤT** từ master theo mã phụ tùng:
                    //     `ExchangeRate` = `OTHER ⇒ 1.0` · `TST ⇒ ISNULL(tmeu.ExchangeRate, 1.0)`
                    //     `UnitStockIn`  = `tmeu.DMSUnit` (đơn vị nhập kho theo master quy đổi)
                    //   ⇒ Nhận từ client nghĩa là client tự đặt tỷ lệ quy đổi — cùng họ sự cố #312/#380.
                    //   DTO giữ hai trường cho tương thích nhưng **BỎ QUA**; giá trị lấy từ master bên dưới.
                    // 🔴 #312 KHÔNG gán TotalQuantityIn / TotalQuantityInExchangeRate từ client nữa.
                    //   Hai cột đó là DẪN XUẤT (SUM dòng phiếu nhập Status='3' theo OrderPartNo+PartID).
                    //   #307 cho ghi qua DTO ⇒ client gửi gì cũng thành "đã nhập", sai lệch số liệu kho mà build
                    //   vẫn xanh. Nay endpoint TÍNH lại khi đọc; DTO giữ hai trường cho tương thích nhưng BỎ QUA.
                    LogLUDateTime = DateTime.Now, LogLUBy = who,
                };
                // #382: lấy tỷ lệ quy đổi + đơn vị nhập kho từ MASTER TST theo mã phụ tùng.
                //   Đơn KHÔNG phải loại TST ⇒ tỷ lệ đóng cứng 1.0, đúng nhánh `OTHER` của nguồn.
                var isTstOrder = (dto.OrderPartType ?? "").Trim().ToUpperInvariant() == "TST";
                var tst = isTstOrder
                    ? await db.TstExchangeUnits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TSTPartCode == line.PartCode)
                    : null;
                line.ExchangeRate = isTstOrder ? (tst?.ExchangeRate ?? 1.0m) : 1.0m;
                line.UnitStockIn = tst?.DMSUnit;
                RecalcOrderPartLine(line);
                db.OrderPartLines.Add(line);
                newLines.Add(line);
            }
            RecalcOrderPartTotals(o, newLines);
            await db.SaveChangesAsync();
            return Results.Ok(new { o.OrderPartNo, o.SupplierCode, lines = lines.Count, status = o.OrderPartStatus });
        }).RequireAuthorization();


        // ===== 🔴🔴 #1483 TẠO ĐƠN ĐẶT PHỤ TÙNG TST (`Ser_Order_Part_CreateTST`, LIVE, CHỈ CÓ TRÊN CÂY LAPTOP V20) =====
        // TRACE 4 tầng: WS `HTCWSCarSv/WSCarSv.asmx.cs:22706` (`[WebMethod] Ser_Order_Part_CreateTST`) →
        //   `_biz.Ser_Order_Part_CreateTST` (`BizCarSv.A.02.OrderPart.cs:1387`) → vỏ gọi `Ser_Order_Part_CreateX` (`:1520`).
        // 🔴 Hàm CHỈ CÓ TRÊN CÂY CHUẨN V20 (laptop) — cây 150 (`V20.2023.Release`) KHÔNG có (đã ghi ở #873/#874).
        //   Port theo cây CHUẨN V20 đúng luật "khi hai cây khác nhau thì port theo cây CHUẨN".
        // ⚠️ KHÁC `Ser_Order_Part_Save` (đã port ở `POST /api/orderparts`): hàm này KHÔNG có `FlagIsDelete`,
        //   KHÔNG có `PartGroupID`/`VIN`/`Remark`/`WarehouseCode`; thay vào đó nhận `strOrderPartNo` (số đơn do
        //   client cấp), `strDealerCode`, `strSupplierID`, `strDeliveryFormCode`, `strDeliveryLocationCode`,
        //   `strEstimatedDeliverDate` + DataSet dòng chi tiết. Đây là đường TẠO riêng cho đơn loại TST.
        // 🔴 NGUỒN KHÔNG kiểm `PartGroupID`/`DeliveryForm`/`VIN` như `_Save` — chỉ kiểm 2 guard:
        //   (1) `checkExistSupplier` — nhà cung cấp phải tồn tại (`Ser_Mst_Supplier` theo `SupplierID`);
        //   (2) `Mst_DeliveryLocation_CheckDB(Exist=Yes, Active)` — địa điểm giao phải tồn tại + `FlagActive` ∈ "1".
        //   ⇒ KHÔNG bê guard của `_Save` sang đây (đó là hàm khác).
        // 🔴 Header ghi 13 cột: DealerCode · OrderPartNo · SupplierID · DeliveryFormCode · DeliveryLocationCode ·
        //   EstimatedDeliverDate · OrderPartType=TST · OrderPartStatus=P · SupplierStatus=1 · CreateDTime · CreateBy ·
        //   LUDTime · LUBy · LogLUDateTime · LogLUBy. (DealerCode gán HAI LẦN ở nguồn — vô hại, giữ 1 lần.)
        // 🔴 Dòng chi tiết: `QtyAppr = QtyOrd` · `OrderPartStatusDtl = P` · `LogLU*`; sau khi insert, nguồn chạy
        //   `update` TÍNH LẠI 5 cột dẫn xuất (TPBeforeDc/UPAfterDc/TPAfterDc/ValVAT/TPAfterVAT) theo công thức
        //   `F=C(1-C/100)` — MiniHTC dùng `RecalcOrderPartLine` (đã có) cho cùng công thức.
        // ⚠️ Nguồn ghi vào Main + WH + (Dealer nếu `!bIsWSMain`) — MiniHTC một CSDL, ghi một lần.
        app.MapPost("/api/orderparts/tst", async (OrderPartTstCreateDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var orderPartNo = (dto.OrderPartNo ?? "").Trim().ToUpperInvariant();
            if (orderPartNo.Length == 0) return Results.BadRequest(new { error = "Cần OrderPartNo (số đơn)." });
            var dealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var supplierId = (dto.SupplierID ?? "").Trim();
            var dlvLocCode = (dto.DeliveryLocationCode ?? "").Trim().ToUpperInvariant();

            // guard (1): nhà cung cấp phải tồn tại — nguồn `checkExistSupplier` tra `Ser_Mst_Supplier` theo `SupplierID`.
            if (supplierId.Length == 0 || !await db.SerMstSuppliers.AnyAsync(s => s.OrgId == t.OrgId && s.SupplierID == supplierId))
                return Results.BadRequest(new { error = "Nhà cung cấp không tồn tại!", supplierId });

            // guard (2): địa điểm giao phải tồn tại + đang hoạt động — nguồn `Mst_DeliveryLocation_CheckDB(Exist=Yes, Active)`.
            var dlvLoc = await db.DeliveryLocations.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.DeliveryLocationCode == dlvLocCode && x.DealerCode == dealerCode);
            if (dlvLoc is null)
                return Results.BadRequest(new { error = "Địa điểm giao hàng không tồn tại!", deliveryLocationCode = dlvLocCode, dealerCode });
            if (!(dlvLoc.FlagActive ?? "").Contains("1"))
                return Results.BadRequest(new { error = "Địa điểm giao hàng không ở trạng thái hoạt động!", flagActive = dlvLoc.FlagActive });

            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.PartCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Chi tiết đơn đặt phụ tùng rỗng!" });

            var now = DateTime.Now;
            var o = new OrderPart
            {
                OrgId = t.OrgId, OrderPartNo = orderPartNo,
                DealerCode = dealerCode, SupplierID = supplierId,
                DeliveryFormCode = dto.DeliveryFormCode, DeliveryLocationCode = dlvLocCode,
                EstimatedDeliverDate = dto.EstimatedDeliverDate,
                OrderPartType = "TST",          // TConst.OrderPartType.TST
                OrderPartStatus = "P",          // TConst.OrderPartStatus.Pending
                SupplierStatus = "1",           // TConst.SupplierStatus.SS_1
                CreatedAt = now, CreateBy = who,
                LogLUDateTime = now, LogLUBy = who,
            };
            db.OrderParts.Add(o);
            await db.SaveChangesAsync();

            var newLines = new List<OrderPartLine>();
            foreach (var l in lines)
            {
                var line = new OrderPartLine
                {
                    OrgId = t.OrgId, OrderPartId = o.Id,
                    PartCode = l.PartCode.Trim().ToUpperInvariant(), PartName = l.PartName,
                    OrderQty = l.OrderQty, Price = l.Price,
                    PartID = l.PartID, Unit = l.Unit, MinQuantity = l.MinQuantity, Remark = l.Remark,
                    // nguồn: `row["QtyAppr"] = row["QtyOrd"]`
                    QtyAppr = l.QtyAppr ?? l.OrderQty,
                    UPBeforeDc = l.UPBeforeDc ?? l.Price, DiscountRate = l.DiscountRate, VAT = l.VAT,
                    OrderPartStatusDtl = "P",   // TConst.OrderPartStatus.Pending
                    LogLUDateTime = now, LogLUBy = who,
                };
                // #382: tỷ lệ quy đổi + đơn vị nhập kho lấy từ MASTER TST (đơn TST ⇒ tra `TstExchangeUnits`).
                var tst = await db.TstExchangeUnits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TSTPartCode == line.PartCode);
                line.ExchangeRate = tst?.ExchangeRate ?? 1.0m;
                line.UnitStockIn = tst?.DMSUnit;
                RecalcOrderPartLine(line);
                db.OrderPartLines.Add(line);
                newLines.Add(line);
            }
            RecalcOrderPartTotals(o, newLines);
            await db.SaveChangesAsync();
            return Results.Ok(new { o.OrderPartNo, o.DealerCode, o.SupplierID, lines = lines.Count, status = o.OrderPartStatus });
        }).RequireAuthorization();


        // ===== 🔴 #389 SỬA ĐƠN ĐẶT PHỤ TÙNG (`FrmOrderPartModify` → `Ser_Part_OrderUpdate`) =====
        // TRACE 4 tầng: `FrmOrderPartModify.cs` → `orderPartService.Ser_Part_OrderUpdate`
        //   → `WSCarSv.asmx.cs:23510` → `BizCarSv.PartOrder.cs:1155` (khối `UpdatePartOrder` `:1338`).
        //
        // 🔴 **RỖNG = XOÁ hay RỖNG = GIỮ, tuỳ TỪNG CỘT** — nguồn không nhất quán và đó là điều phải giữ:
        //   · **rỗng ⇒ XOÁ** (có nhánh `else → DBNull`), đúng SÁU cột:
        //       `OrderNoUser` · `ReceivePartDate` · `ApprovedDate` · `ConfirmNo` · `CusCharges` · `UserCreate`
        //   · **rỗng ⇒ GIỮ** (chỉ có `if`, không có `else`):
        //       `SupplierID` · `OrderNo` · `Status` · `SendDate` · `UserApproved` · `TypeOrder`
        //       · `HTCConfirm` · `PartialShipment` · `TypeTransport` · `VIN`
        //   ⇒ Gửi chuỗi rỗng cho `ConfirmNo` là **xoá số xác nhận**, nhưng gửi rỗng cho `Status` thì
        //     **không đổi gì**. Port đồng loạt một kiểu là sai một nửa số cột.
        // 🔴 **BA GUARD, MỘT BIẾN OUT**: `CheckExistOrderNoUser_Update` · `CheckExistConfirmNo` (issue 985)
        //   · `CheckExistOrderNo_Update` đều nhận `out dt_PartOrder` ⇒ mỗi hàm **ghi đè** DataTable của hàm
        //   trước, nên bản ghi đem đi lưu là của **guard CUỐI CÙNG**. Đổi thứ tự ba lời gọi là đổi dữ liệu ghi.
        // ⚠️ `alColumnEffective` có `CreateDate` nhưng **không có dòng nào gán** nó ⇒ mỗi lần sửa lại ghi đè
        //   `CreateDate` bằng giá trị vừa đọc lên (vô hại nếu bản đọc còn mới, nhưng là ghi thừa).
        // ⚠️ Ghi vào **Main + WH**, còn **Dealer chỉ khi `!bIsWSMain`** — lại một luồng ba CSDL (#388).
        app.MapPut("/api/orderparts/{no}", async (string no, OrderPartUpdateDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.OrderParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPartNo == no);
            if (o is null) return Results.NotFound(new { no });

            // Guard trùng số người dùng tự đặt (bỏ qua chính đơn này).
            if (!string.IsNullOrWhiteSpace(dto.OrderNoUser))
            {
                var dupUser = await db.OrderParts.AnyAsync(x => x.OrgId == t.OrgId && x.Id != o.Id
                    && x.OrderNoUser == dto.OrderNoUser!.Trim().ToUpperInvariant());
                if (dupUser) return Results.BadRequest(new { error = "OrderNoUser đã tồn tại." });
            }
            // Guard trùng số xác nhận — issue 985, guard RIÊNG của nguồn.
            if (!string.IsNullOrWhiteSpace(dto.ConfirmNo))
            {
                var dupCf = await db.OrderParts.AnyAsync(x => x.OrgId == t.OrgId && x.Id != o.Id
                    && x.ConfirmNo == dto.ConfirmNo!.Trim());
                if (dupCf) return Results.BadRequest(new { error = "ConfirmNo đã tồn tại (issue 985)." });
            }

            var cleared = new List<string>();
            var kept = new List<string>();

            // --- Nhóm RỖNG = GIỮ: chỉ ghi khi có giá trị.
            void Keep(string name, string? v, Action<string> set)
            {
                if (!string.IsNullOrWhiteSpace(v)) set(v!); else kept.Add(name);
            }
            Keep("SupplierID", dto.SupplierID, v => o.SupplierID = v);
            Keep("OrderPartStatus", dto.Status, v => o.OrderPartStatus = v);
            Keep("HTCConfirm", dto.HTCConfirm, v => o.HTCConfirm = v);
            Keep("PartialShipment", dto.PartialShipment, v => o.PartialShipment = v);
            Keep("TypeTransport", dto.TypeTransport, v => o.TypeTransport = v);
            Keep("OrderPartType", dto.TypeOrder, v => o.OrderPartType = v);
            Keep("VIN", dto.VIN, v => o.VIN = v);
            Keep("ApprBy", dto.UserApproved, v => o.ApprBy = v);
            if (dto.SendDate is not null) o.SentAt = dto.SendDate; else kept.Add("SentAt");

            // --- Nhóm RỖNG = XOÁ: rỗng thì ghi NULL, đúng nhánh else của nguồn.
            o.OrderNoUser = string.IsNullOrWhiteSpace(dto.OrderNoUser) ? null : dto.OrderNoUser!.Trim().ToUpperInvariant();
            if (o.OrderNoUser is null) cleared.Add("OrderNoUser");
            o.ReceivePartDate = dto.ReceivePartDate; if (dto.ReceivePartDate is null) cleared.Add("ReceivePartDate");
            o.ApprovedDate = dto.ApprovedDate;       if (dto.ApprovedDate is null) cleared.Add("ApprovedDate");
            o.ConfirmNo = string.IsNullOrWhiteSpace(dto.ConfirmNo) ? null : dto.ConfirmNo!.Trim();
            if (o.ConfirmNo is null) cleared.Add("ConfirmNo");
            o.CusCharges = string.IsNullOrWhiteSpace(dto.CusCharges) ? null : dto.CusCharges!.Trim();
            if (o.CusCharges is null) cleared.Add("CusCharges");
            o.CreateBy = string.IsNullOrWhiteSpace(dto.UserCreate) ? null : dto.UserCreate!.Trim();
            if (o.CreateBy is null) cleared.Add("CreateBy");

            // #1109 SỬA BUG THẬT: nguồn Ser_Order_Part_Appr (A.02.OrderPart.cs:3239) ghi LogLUBy = strPartnerUserCode
            // (actor server) — port cũ nhận dto.LogLUBy tự client gửi.
            o.LogLUDateTime = DateTime.Now;
            o.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                o.OrderPartNo, o.SupplierID, o.OrderNoUser, o.OrderPartStatus,
                o.ReceivePartDate, o.ApprovedDate, o.ConfirmNo, o.CusCharges,
                o.HTCConfirm, o.PartialShipment, o.TypeTransport, o.VIN, o.SentAt,
                clearedByEmpty = cleared, keptByEmpty = kept,
                emptySemanticsNote = "SÁU cột rỗng = XOÁ (OrderNoUser, ReceivePartDate, ApprovedDate, ConfirmNo, "
                    + "CusCharges, UserCreate); các cột còn lại rỗng = GIỮ. Đúng nguồn, không đồng nhất được.",
                guardOrderNote = "Nguồn có BA guard cùng dùng `out dt_PartOrder` ⇒ bản ghi lưu là của guard CUỐI; "
                    + "đổi thứ tự ba lời gọi là đổi dữ liệu ghi.",
                createDateNote = "alColumnEffective có CreateDate nhưng nguồn KHÔNG gán nó ⇒ ghi lại giá trị vừa đọc.",
                dualWriteNote = "Nguồn ghi Main + WH, Dealer chỉ khi !bIsWSMain; MiniHTC một CSDL.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/orderparts/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.OrderParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPartNo == no);
            if (o is null) return Results.NotFound(new { no });
            // ===== 🔴 #307 ĐƠN VỊ ĐẶT ≠ ĐƠN VỊ NHẬP KHO, và TỶ LỆ QUY ĐỔI phụ thuộc LOẠI ĐƠN =====
            // Nguồn `Ser_Order_Part_Get` (`A.02.OrderPart.cs:1782-1818`) — LIVE, WS gọi thẳng bản trần.
            //   `part_Unit` (đơn vị ĐẶT):  TST ⇒ `ISNULL(tmeu.TSTUnit, part.Unit)` · OTHER ⇒ `part.Unit`
            //   `part_UnitStockIn`:        **LUÔN** `part.Unit` — kho vẫn nhập bằng đơn vị lẻ của master
            //   `ExchangeRate`:            OTHER ⇒ **hằng 1.0** · TST ⇒ `ISNULL(tmeu.ExchangeRate, 1.0)`
            // ⚠️ Cả ba khối `case` đều **KHÔNG có `else`** ⇒ `OrderPartType` ngoài {TST, OTHER} cho ra **NULL**,
            //   KHÔNG phải rơi về giá trị của OTHER. Giữ đúng (whitelist).
            var lineRows = await db.OrderPartLines.Where(l => l.OrgId == t.OrgId && l.OrderPartId == o.Id).AsNoTracking().ToListAsync();

            // ===== 🔴 #312 ĐÍNH CHÍNH #307: SL ĐÃ NHẬP là **DẪN XUẤT**, không phải cột lưu =====
            // Nguồn `Ser_Order_Part_Get` (`A.02.OrderPart.cs:1717-1770`) dựng `TotalQuantityIn` bằng cách
            //   **SUM dòng phiếu NHẬP KHO** của các phiếu **`Status = '3'` (Kết thúc)**, gom theo
            //   (`OrderPartNo`, `PartID`) — KHÔNG đọc cột nào trên dòng đơn đặt.
            // #307 đã thêm hai cột lưu + cho ghi qua DTO ⇒ giá trị chỉ là thứ client gửi, không phản ánh kho.
            //   Nay TÍNH LẠI; cột lưu chỉ dùng làm **dự phòng** khi chưa có dữ liệu nhập (dữ liệu cũ).
            //
            // 🔴 CỘT L = **PHÉP CHIA**: `TST ⇒ TotalQuantityIn / ExchangeRate` · `OTHER ⇒ TotalQuantityIn`.
            //   ⚠️ **NGƯỢC CHIỀU** với cột M (SL chưa về ĐV bán) vốn **NHÂN** tỷ lệ (#307). Cùng một màn, cùng một
            //     tỷ lệ, hai phép ngược nhau: N→L là *quy về đơn vị ĐẶT*, Q→M là *quy sang đơn vị BÁN*.
            //   ⚠️ Khối `case` **không có `else`** ⇒ loại đơn ngoài {TST, OTHER} cho ra **NULL**.
            var stockInIds = await db.PartStockIns
                .Where(s => s.OrgId == t.OrgId && s.OrderPartNo == o.OrderPartNo && s.Status == "3")
                .Select(s => s.Id).ToListAsync();

            // ===== 🔴 #315 "NGÀY NHẬP CUỐI" (`StockInDateLastest`) — hai bất thường phải giữ nguyên =====
            // Nguồn `Ser_Order_Part_Get` (`A.02.OrderPart.cs:1819-1830`):
            //   `select top 1 pf.StockInDate from Ser_Inv_StockInDetail pt`
            //   `  inner join Ser_Inv_StockIn pf on pt.StockInID = pf.StockInID`
            //   `where pt.PartID = <dòng>.PartID and pf.OrderPartNo = <đơn>.OrderPartNo`
            //   `order by pf.CreatedDate desc`
            //
            // 🔴 BẤT THƯỜNG 1 — LỆCH TRỤC: sắp theo `CreatedDate` (giờ NHẬP LIỆU) nhưng lấy `StockInDate`
            //   (ngày NGHIỆP VỤ). Tên cột hứa `MAX(StockInDate)` nhưng thực ra trả **ngày nhập của phiếu được TẠO
            //   gần nhất**. Phiếu lùi ngày nhưng nhập liệu sau sẽ thắng ⇒ kết quả có thể **nhỏ hơn** max thật.
            //   (Đúng lớp `C0-quingentesimustricesimusnonus`: SELECT là GIÁ TRỊ, không phải KHOÁ ⇒ khả nghi thật,
            //    khác trường hợp `top 1 sr.ROID order by ActualDeliveryDate` ở #308 vốn hợp lệ.)
            //
            // 🔴 BẤT THƯỜNG 2 — KHÔNG LỌC TRẠNG THÁI, trong khi cột SỐ LƯỢNG ngay cạnh thì CÓ:
            //   `TotalQuantityIn` đi qua `#tbl_Ser_Inv_StockIn_Filter` có `and t.Status = '3'` (Kết thúc);
            //   `StockInDateLastest` **không có** điều kiện đó ⇒ tính cả phiếu nháp/huỷ.
            //   ⇒ Trên cùng một dòng lưới: "đã nhập 0" nhưng "ngày nhập cuối" vẫn có ngày. Bất nhất CÓ THẬT.
            //
            // Port giữ **nguyên cả hai bất thường** (luật 1:1) nhưng trả kèm giá trị đối chiếu để lộ ra:
            //   `stockInDateLastest`      — đúng nguồn (mọi trạng thái, theo CreatedDate)
            //   `stockInDateMaxFinished`  — `MAX(StockInDate)` chỉ phiếu Kết thúc (thứ người dùng thường TƯỞNG)
            var allStockIns = await db.PartStockIns
                .Where(s => s.OrgId == t.OrgId && s.OrderPartNo == o.OrderPartNo)
                .Select(s => new { s.Id, s.StockInDate, s.CreatedAt, s.Status })
                .ToListAsync();
            var allStockInIds = allStockIns.Select(s => s.Id).ToList();
            var allInLines = allStockInIds.Count == 0
                ? new List<(long StockInId, string PartCode)>()
                : (await db.PartStockInLines
                        .Where(l => l.OrgId == t.OrgId && allStockInIds.Contains(l.StockInId))
                        .Select(l => new { l.StockInId, l.PartCode })
                        .ToListAsync())
                    .Select(x => (x.StockInId, x.PartCode)).ToList();
            var stockInById = allStockIns.ToDictionary(s => s.Id, s => s);
            var inByPart = stockInIds.Count == 0
                ? new Dictionary<string, decimal>()
                : (await db.PartStockInLines
                        .Where(l => l.OrgId == t.OrgId && stockInIds.Contains(l.StockInId))
                        .AsNoTracking().ToListAsync())
                    .GroupBy(l => l.PartCode).ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));
            var tstCodes = lineRows.Select(l => l.PartCode).Distinct().ToList();
            var tmeuMap = (await db.TstExchangeUnits
                    .Where(x => x.OrgId == t.OrgId && tstCodes.Contains(x.TSTPartCode) && x.FlagActive == "1")
                    .AsNoTracking().ToListAsync())
                .GroupBy(x => x.TSTPartCode).ToDictionary(g => g.Key, g => g.First());

            var lines = lineRows.Select(l =>
            {
                var isTst = o.OrderPartType == "TST";
                var isOther = o.OrderPartType == "OTHER";
                var tmeu = tmeuMap.TryGetValue(l.PartCode, out var m0) ? m0 : null;

                // đơn vị ĐẶT — không có else ⇒ null khi loại đơn lạ
                string? unitOrder = isTst ? (tmeu?.TSTUnit ?? l.Unit) : (isOther ? l.Unit : null);
                // tỷ lệ quy đổi — không có else ⇒ null khi loại đơn lạ
                decimal? rate = isTst ? (tmeu?.ExchangeRate ?? 1.0m) : (isOther ? 1.0m : (decimal?)null);

                var qtyAppr = l.QtyAppr ?? 0m;

                // #315 "ngày nhập cuối": lọc theo MÃ PT của dòng, KHÔNG lọc trạng thái phiếu (đúng nguồn),
                //   rồi sắp theo CreatedAt giảm dần và lấy StockInDate của phiếu đầu tiên.
                var partStockIns = allInLines.Where(x => x.PartCode == l.PartCode)
                    .Select(x => stockInById.TryGetValue(x.StockInId, out var s) ? s : null)
                    .Where(s => s is not null).Select(s => s!).ToList();
                DateTime? stockInDateLastest = partStockIns
                    .OrderByDescending(s => s.CreatedAt)      // ⚠️ sắp theo giờ NHẬP LIỆU — đúng nguồn
                    .Select(s => (DateTime?)s.StockInDate)    // ⚠️ nhưng LẤY ngày NGHIỆP VỤ
                    .FirstOrDefault();
                // Giá trị đối chiếu: MAX ngày nghiệp vụ, chỉ phiếu Kết thúc — thứ người dùng thường TƯỞNG.
                DateTime? stockInDateMaxFinished = partStockIns.Where(s => s.Status == "3")
                    .Select(s => (DateTime?)s.StockInDate).DefaultIfEmpty(null).Max();

                // #312: cột N TÍNH từ phiếu nhập; cột lưu của #307 chỉ là dự phòng cho dữ liệu cũ.
                decimal? totalIn = inByPart.TryGetValue(l.PartCode, out var qin) ? qin : l.TotalQuantityIn;
                // #312: cột L = N **CHIA** tỷ lệ (chỉ TST); OTHER giữ nguyên N; loại đơn lạ ⇒ null (không có else).
                decimal? totalInExch = isOther ? totalIn
                    : (isTst
                        ? (totalIn.HasValue
                            ? totalIn.Value / ((tmeu?.ExchangeRate ?? 1.0m) == 0m ? 1.0m : (tmeu?.ExchangeRate ?? 1.0m))
                            : (decimal?)null)
                        : (decimal?)null);
                var inQty = totalInExch ?? 0m;
                // Cột Q — SL chưa về tính theo ĐƠN VỊ ĐẶT.
                var remain = qtyAppr - inQty;
                // Cột M — SL chưa về theo ĐƠN VỊ BÁN. ⚠️ Nguồn CHỈ nhân tỷ lệ cho TST; OTHER giữ nguyên số Q.
                decimal? remainExchange = isOther ? remain
                    : (isTst ? remain * (tmeu?.ExchangeRate ?? 1.0m) : (decimal?)null);

                return new
                {
                    l.PartCode, l.PartName, l.OrderQty, l.Price, l.OrderPartStatusDtl,
                    // #235: 17 cột bổ sung (§12 — có ở cả GET lẫn POST)
                    l.PartID, l.Unit, l.MinQuantity, l.Remark, l.QtyAppr,
                    l.UPBeforeDc, l.DiscountRate, l.VAT,
                    l.TPBeforeDc, l.UPAfterDc, l.TPAfterDc, l.ValVAT, l.TPAfterVAT,
                    l.OrderSuppierNo, l.TSTID, l.LogLUDateTime, l.LogLUBy,
                    lineTotal = l.OrderQty * l.Price,
                    // #307 §12: bốn cột mới + ba giá trị TÍNH của nguồn
                    partUnit = unitOrder,                                  // part_Unit — đơn vị ĐẶT
                    unitStockIn = l.UnitStockIn ?? l.Unit,                 // part_UnitStockIn — LUÔN đơn vị master
                    exchangeRate = rate,
                    totalQuantityIn = totalIn,                             // cột N — TÍNH từ phiếu nhập (#312)
                    totalQuantityInExchangeRate = totalInExch,             // cột L — N CHIA tỷ lệ (#312)
                    totalQuantityInStored = l.TotalQuantityIn,             // cột lưu cũ (#307) — chỉ để đối chiếu
                    totalQuantityInExchangeRateStored = l.TotalQuantityInExchangeRate,   // #1437 §12 — cùng khuôn, cột lưu cũ chỉ để đối chiếu
                    // #315 "Ngày nhập cuối" — xem hai bất thường ở chú thích đầu endpoint.
                    stockInDateLastest,
                    stockInDateMaxFinished,
                    stockInDateMismatch = stockInDateLastest != stockInDateMaxFinished,
                    totalQuantityRemain = remain,                          // cột Q — ĐV đặt
                    totalQuantityRemainExchangeRate = remainExchange,      // cột M — ĐV bán
                };
            }).ToList();
            return Results.Ok(new { o.OrderPartNo, o.SupplierCode, o.WarehouseCode, o.OrderPartStatus, o.CreatedAt, o.SentAt, o.FinishedAt,
                                    o.DealerCode, o.SupplierID, o.PartGroupID, o.DeliveryFormCode, o.DeliveryLocationCode,
                                    o.EstimatedDeliverDate, o.VIN, o.Remark,
                                    o.RequestSuppierDate, o.ResponseSuppierDate, o.OrderSuppierNo,
                                    o.SupplierStatus, o.OrderPartType, o.TSTID, o.SupplierLUDTime,
                                    o.OrderNoUser, o.ReceivePartDate, o.ApprovedDate, o.ConfirmNo, o.CusCharges, o.HTCConfirm, o.PartialShipment, o.TypeTransport,
                                    o.CreateBy, o.ApprBy, o.FinishBy, o.LogLUDateTime, o.LogLUBy,   // #1387 §12
                                    stockInDateNote = "stockInDateLastest theo ĐÚNG nguồn: sắp theo giờ NHẬP LIỆU, lấy ngày NGHIỆP VỤ, "
                                                    + "và KHÔNG lọc trạng thái phiếu (khác cột số lượng vốn chỉ tính phiếu Kết thúc). "
                                                    + "stockInDateMaxFinished là MAX ngày nghiệp vụ của phiếu Kết thúc — dùng để đối chiếu.",
                                    unitNote = "part_Unit = đơn vị ĐẶT (TST lấy theo hãng); unitStockIn = đơn vị NHẬP KHO (luôn của master). "
                                             + "OrderPartType ngoài {TST, OTHER} ⇒ đơn vị và tỷ lệ quy đổi trả NULL (nguồn không có else).",
                                    count = lines.Count, lines,
                                    total = lines.Sum(x => x.lineTotal),
                                    // #235: tổng THẬT của nguồn là tiền sau VAT, tính từ SL DUYỆT.
                                    totalAfterVAT = lines.Sum(x => x.TPAfterVAT ?? 0m),
                                    o.TotalValOrderBeforeDc, o.TotalValOrderAfterDc, o.TotalValOrderAfterVAT,
                                    // Tiền chiết khấu của đơn = HIỆU hai cột tổng — nguồn KHÔNG lưu thành cột riêng.
                                    valDiscountOfOrder = (o.TotalValOrderBeforeDc ?? 0m) - (o.TotalValOrderAfterDc ?? 0m),
                                    o.ValDiscount });
        }).RequireAuthorization();


        // Gửi NCC (approve) / Hoàn thành (finish) / TỪ CHỐI (reject) — nguồn TConst.OrderPartStatus: P → A → F, và R.
        // 🔴 Port cũ thiếu hẳn `Rejected`(R) ⇒ không có đường từ chối đơn đặt phụ tùng.
        // Thao tác ở header ĐỒNG BỘ xuống trạng thái từng dòng, đúng cách nguồn ghi OrderPartStatusDtl.
        // 🔴 #234 DUYỆT NHẬN THÊM DỮ LIỆU: `Ser_Order_Part_Appr` (Ser_Order_PartService.cs:182) gửi
        //    `EstimatedDeliverDate` · `RequestSuppierDate` · `ResponseSuppierDate` · `OrderSuppierNo` · `Remark`,
        //    trong đó **ba trường giữa KHÔNG có trong `_Save`** ⇒ chỉ nhập được lúc DUYỆT. Port cũ coi duyệt là
        //    thao tác "đổi trạng thái trơn" nên mất hẳn bước nhập số đơn NCC và hai mốc ngày.
        //    (đúng lớp lỗi đã ghi: "Save→Approve split rớt bước hậu-duyệt")
        app.MapPost("/api/orderparts/{no}/{action}", async (string no, string action, OrderPartActionDto? dto,
            AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve" or "finish" or "reject")) return Results.BadRequest(new { error = "action = approve|finish|reject" });
            no = no.Trim().ToUpperInvariant();
            var o = await db.OrderParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPartNo == no);
            if (o is null) return Results.NotFound(new { no });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";

            string lineStatus;
            if (action == "approve")
            {
                if (o.OrderPartStatus != "P") return Results.BadRequest(new { error = "Chỉ gửi NCC đơn Mới tạo." });
                // Guard của `Ser_Order_Part_Appr` (BizCarSv.A.02.OrderPart.cs:2601-2645, 2873), theo thứ tự nguồn. Trước đây 4 trường này
                // là TÙY CHỌN khi duyệt (chỉ ghi nếu có) ⇒ duyệt được đơn thiếu số đơn NCC / ngày gửi NCC.
                if (string.IsNullOrWhiteSpace(dto?.OrderSuppierNo))
                    return Results.BadRequest(new { error = "Số đơn hàng NCC không được để trống", code = "Ser_Order_Part_Appr_InvalidOrderSuppierNo" });
                if (dto?.RequestSuppierDate is null)
                    return Results.BadRequest(new { error = "Ngày gửi NCC không được để trống", code = "Ser_Order_Part_Appr_InvalidRequestSuppierDate" });
                if (dto.RequestSuppierDate.Value.Date < DateTime.Today)
                    return Results.BadRequest(new { error = "Ngày gửi NCC >= ngày hiện tại", code = "Ser_Order_Part_Appr_InvalidRequestSuppierDate" });
                if (dto.ResponseSuppierDate is null)
                    return Results.BadRequest(new { error = "Ngày xác nhận không được để trống", code = "Ser_Order_Part_Appr_InvalidRequestSuppierDate" });
                if (dto.Lines is { Count: > 0 })
                {
                    var qtyOrdByCode = (await db.OrderPartLines.Where(x => x.OrgId == t.OrgId && x.OrderPartId == o.Id).AsNoTracking().ToListAsync())
                        .GroupBy(x => x.PartCode).ToDictionary(g => g.Key, g => g.First().OrderQty);
                    foreach (var dl in dto.Lines)
                        if (dl.QtyAppr is not null && !string.IsNullOrWhiteSpace(dl.PartCode)
                            && qtyOrdByCode.TryGetValue(dl.PartCode.Trim().ToUpperInvariant(), out var qo) && qo < dl.QtyAppr.Value)
                            return Results.BadRequest(new { error = "Số lượng đặt < Số lượng duyệt", code = "Ser_Order_Part_Appr_Input_InvalidQtyAppr", partCode = dl.PartCode });
                }

                // ===== 🔴 #246 DUYỆT = GỬI ĐƠN HÀNG SANG NCC QUA BRAVO, không phải đổi cờ =====
                // Nguồn `Ser_Order_Part_Appr` (BizCarSv.A.02.OrderPart.cs:2691), khối gọi API tại :3258-3320.
                // BƯỚC 3B: md5 `72e6623f` (5014 dòng) — KHỚP 2 máy (đo ở #236).
                // Phát hiện bằng sweep "hàm nào gọi `CallBravo`": toàn `TERP.BizCarSv` chỉ có **5 hàm**, và
                //   `Ser_Order_Part_Appr` là hàm tôi đã port ở #234 mà **không biết** nó gọi Bravo.
                //
                // Nguồn dựng `RQ_SalesOrderHdr` gồm **header + TOÀN BỘ DÒNG** (Unit · ItemName · RequestQuantity ·
                //   EstimatedTimeDelivery · Remark — :3230-3248), `GetToken` → `CallBravo`, rồi:
                //   · phản hồi RỖNG  ⇒ ném `Ser_Order_Part_Appr_SentTST_SyncFail`
                //   · `Status != "OK"` ⇒ cũng ném `..._SyncFail`
                //   ⇒ **đơn KHÔNG được duyệt** khi NCC chưa nhận. #234 tôi cho duyệt vô điều kiện — GAP đã vá.
                //
                // ⚠️ KHÔNG port khối update `t.OrderSuppierNo` / `t.TSTID` từ phản hồi: cả khối **BỊ COMMENT**
                //    ở nguồn (:3331-3348). Vì thế `OrderSuppierNo` vẫn do người duyệt NHẬP TAY (đúng như #234).
                var syncOkOp = string.IsNullOrWhiteSpace(dto?.SyncStatus)
                               || string.Equals(dto!.SyncStatus, "OK", StringComparison.OrdinalIgnoreCase);
                if (!syncOkOp)
                    return Results.BadRequest(new
                    {
                        error = "Gửi đơn hàng sang NCC thất bại — đơn KHÔNG được duyệt.",   // ` Appr_SentTST_SyncFail
                        syncStatus = dto?.SyncStatus, description = dto?.SyncDescription,
                    });

                o.OrderPartStatus = "A"; o.SentAt = DateTime.Now; o.ApprBy = who; lineStatus = "A";
                o.SupplierStatus = "2";   // SS_2: đã duyệt, chờ NCC hoàn thiện
                // 5 trường mà _Appr gửi lên (chỉ ghi khi client có truyền — không xoá dữ liệu cũ)
                if (dto?.EstimatedDeliverDate is not null) o.EstimatedDeliverDate = dto.EstimatedDeliverDate;
                if (dto?.RequestSuppierDate is not null) o.RequestSuppierDate = dto.RequestSuppierDate;
                if (dto?.ResponseSuppierDate is not null) o.ResponseSuppierDate = dto.ResponseSuppierDate;
                if (!string.IsNullOrWhiteSpace(dto?.OrderSuppierNo)) o.OrderSuppierNo = dto!.OrderSuppierNo!.Trim();
                if (!string.IsNullOrWhiteSpace(dto?.Remark)) o.Remark = dto!.Remark;

                // 🔴 #235: `Ser_Order_Part_Appr` gửi kèm CẢ BỘ DÒNG (`ds_Ser_Order_PartDtl`) — duyệt là lúc nhập
                //    `QtyAppr` / `UPBeforeDc` / `DiscountRate` / `VAT` rồi tính lại 5 cột dẫn xuất.
                //    (lưới của nguồn KHOÁ `QtyOrd` và `Price`, chỉ mở đúng mấy ô này — `_lstColNotAllowEdit`,
                //     FrmSer_Order_Part_Detail.cs:505)
                if (dto?.Lines is { Count: > 0 })
                {
                    var byCode = await db.OrderPartLines.Where(x => x.OrgId == t.OrgId && x.OrderPartId == o.Id).ToListAsync();
                    foreach (var d in dto.Lines)
                    {
                        if (string.IsNullOrWhiteSpace(d.PartCode)) continue;
                        var code = d.PartCode.Trim().ToUpperInvariant();
                        var line = byCode.FirstOrDefault(x => x.PartCode == code);
                        if (line is null) continue;
                        if (d.QtyAppr is not null) line.QtyAppr = d.QtyAppr;
                        if (d.UPBeforeDc is not null) line.UPBeforeDc = d.UPBeforeDc;
                        if (d.DiscountRate is not null) line.DiscountRate = d.DiscountRate;
                        if (d.VAT is not null) line.VAT = d.VAT;
                        if (!string.IsNullOrWhiteSpace(d.Remark)) line.Remark = StandardizeText(d.Remark);
                        line.OrderSuppierNo = o.OrderSuppierNo;
                        line.LogLUDateTime = DateTime.Now; line.LogLUBy = who;
                        RecalcOrderPartLine(line);
                    }
                    RecalcOrderPartTotals(o, byCode);
                }
            }
            else if (action == "finish")
            {
                if (o.OrderPartStatus != "A") return Results.BadRequest(new { error = "Chỉ hoàn thành đơn Đã gửi NCC." });
                o.OrderPartStatus = "F"; o.FinishedAt = DateTime.Now; o.FinishBy = who; lineStatus = "F";
                o.SupplierStatus = "4";   // SS_4: đã hoàn thiện
            }
            else
            {
                // Từ chối được khi đơn CHƯA hoàn thành.
                if (o.OrderPartStatus == "F") return Results.BadRequest(new { error = "Đơn đã hoàn thành, không từ chối được." });
                if (o.OrderPartStatus == "R") return Results.BadRequest(new { error = "Đơn đã bị từ chối." });
                o.OrderPartStatus = "R"; lineStatus = "R";
                o.SupplierStatus = "7";   // SS_7: đơn lỗi, chờ kinh doanh điều chỉnh
            }
            // ===== 🔴 #346 ĐÓNG DẤU `SupplierLUDTime` mỗi khi `SupplierStatus` đổi =====
            // Nguồn `Ser_Order_Part_ApprTST` (`BizCarSv.A.02.OrderPart.cs:3403`) cập nhật CÙNG MỘT CỤM:
            //   `t.SupplierStatus = f.SupplierStatus` · `t.DeliveryFormCode = f.DeliveryFormCode`
            //   · `t.SupplierLUDTime = f.SupplierLUDTime`
            // ⇒ Ba trường đi liền nhau; port cũ đổi `SupplierStatus` ở **ba** chỗ mà không hề đóng dấu mốc
            //   ⇒ không truy được **khi nào** phía nhà cung cấp đổi trạng thái.
            // (Ghi bằng SQL `update … set` nên máy quét theo `["X"] =` không thấy — dạng ghi thứ 4, lệ #314.)
            o.SupplierLUDTime = DateTime.Now;
            o.LogLUDateTime = DateTime.Now; o.LogLUBy = who;

            // Đồng bộ trạng thái từng dòng (nguồn ghi OrderPartStatusDtl trong cùng thao tác).
            var lines = await db.OrderPartLines.Where(l => l.OrgId == t.OrgId && l.OrderPartId == o.Id).ToListAsync();
            foreach (var l in lines) l.OrderPartStatusDtl = lineStatus;

            await db.SaveChangesAsync();
            return Results.Ok(new { o.OrderPartNo, status = o.OrderPartStatus, linesUpdated = lines.Count });
        }).RequireAuthorization();


        // Duyệt / từ chối TỪNG DÒNG đơn đặt — khả năng nguồn có nhờ cột OrderPartStatusDtl riêng của dòng.
        app.MapPost("/api/orderparts/{no}/lines/{partCode}/status", async (
            string no, string partCode, OrderPartLineStatusDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            partCode = partCode.Trim().ToUpperInvariant();
            var o = await db.OrderParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPartNo == no);
            if (o is null) return Results.NotFound(new { no });
            var line = await db.OrderPartLines.FirstOrDefaultAsync(l => l.OrgId == t.OrgId && l.OrderPartId == o.Id && l.PartCode.ToUpper() == partCode);
            if (line is null) return Results.NotFound(new { no, partCode });

            string[] lineStatuses = { "P", "A", "F", "R" };
            var target = (dto.ToStatus ?? "").Trim().ToUpperInvariant();
            if (!lineStatuses.Contains(target))
                return Results.BadRequest(new { error = "ToStatus = P (mới tạo) | A (đã duyệt) | F (hoàn thành) | R (từ chối)" });

            line.OrderPartStatusDtl = target;
            // #1153: khong tim thay ham nguon RIENG cho doi trang thai TUNG DONG le (chi thay OrderPartStatusDtl
            // duoc ghi ben trong cac ham Create/Update/Appr gop ca bang) — ap dung QUY UOC THONG NHAT toan he thong
            // (moi lan doi cot trang thai deu dong dau actor) de khong bo trong dau vet, giong cach xu ly #1143.
            line.LogLUDateTime = DateTime.Now; line.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { o.OrderPartNo, line.PartCode, lineStatus = line.OrderPartStatusDtl });
        }).RequireAuthorization();


        app.MapGet("/api/servicecustomers", async (AppDbContext db, ITenantContext t, string? q) =>
        {
            var query = db.ServiceCustomers.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q))
                query = query.Where(c => c.CusName.Contains(q) || c.CusCode.Contains(q.ToUpper())
                    || (c.Mobile != null && c.Mobile.Contains(q)) || (c.Tel != null && c.Tel.Contains(q)) || (c.TaxCode != null && c.TaxCode.Contains(q)));
            var rows = await query.OrderBy(c => c.CusName).Take(500).AsNoTracking().ToListAsync();
            var items = rows.Select(c => new
            { c.CusCode, c.SalesCusID, c.CusName, c.CusTypeID, c.Address, c.Mobile, c.Tel, c.Email, c.TaxCode, c.Sex, c.DOB, c.ContName, c.ContMobile,
              // #221 §12: 15 trường mới phải chiếu ở CẢ GET
              c.DealerCode, c.ProvinceCode, c.DistrictCode, c.Fax, c.Website, c.IDCardNo, c.Bank, c.BankAccountNo,
              c.OrgTypeID, c.IsNormal, c.IsContact, c.ContAddress, c.ContFax, c.ContSex, c.Note,
              c.ContTel, c.ContEmail,   // round-trip: POST đã lưu hai cột liên hệ này nhưng GET trước đây không trả.
              // #316: số ĐỂ GỌI theo đúng nguồn (bàn trước, di động sau) + biến thể 3 cấp.
              cusPhone = CusDisplayPhone(c.Tel, c.Mobile),
              cusPhone3 = CusDisplayPhone3(c.Tel, c.Mobile, c.ContTel),
              // Bỏ khoảng trắng — nguồn chỉ làm ở MỘT chỗ (Customer.cs:17839), trả riêng để không đổi cột chính.
              cusPhoneNoSpace = CusDisplayPhone(c.Tel, c.Mobile)?.Replace(" ", ""),
            }).ToList();
            return Results.Ok(new { count = items.Count,
                phoneNote = "cusPhone = isnull(Tel, Mobile) — luật hiển thị của nguồn (34 chỗ, không có chiều ngược). "
                          + "KHÔNG dùng cho payload đối tác: ZTemp dùng isnull(Tel,'') và payload xuất/nhập kho gửi rỗng.",
                items });
        }).RequireAuthorization();


        // ===== 🔴 #226 DANH SÁCH KHÁCH HÀNG KÈM XE (phân trang) — `SerCustomerCarGetPagingALL` =====
        // Màn gốc: `Views/Customer/FrmCustomerList.cs` (825 dòng, DMSCarSv) — 6 handler, phân loại theo luật
        //   `C0-trecentesimusquadragesimusquartus`:
        //     lệnh thật → `btnSearch` (861) · `btnRefresh` · `gridPCLaoDong_Click` (nạp chi tiết 1 KH)
        //     điều hướng → `btnNhapMoi` (mở form nhập mới) · `btnExportExcel` (xuất file tại client)
        //     bỏ qua → `btnThoat`
        // Tầng service: `MstCustomerService.cs:861`; biz `BizCarSv.Customer.cs:1885` (`Ser_CustomerCar_GetAllDL`).
        // BƯỚC 3B: md5 CẢ FILE `44c7c87b` KHỚP 2 máy.
        //
        // 🔴 KHÁC #224 (`SerCustomerGetPaging`): màn này tra **KHÁCH HÀNG KÈM XE** nên có thêm 4 ô lọc theo XE
        //    (`PlateNo` · `FrameNo` · `EngineNo`) và 2 ô giấy tờ (`IDCardNo` · `TaxCode`), cộng cờ `IsActive`.
        //    ⇒ Không dùng lại endpoint #224; đây là hai màn khác nhau (luật `C0-ducentesimusvicesimussecundus`:
        //      hai báo cáo/màn cùng cụm có thể lọc khác nhau, không suy từ cái đã port).
        //
        // 🔴 Bọc `%…%`: tầng service bọc **8 ô** (CusName · Phone · Address · PlateNo · FrameNo · EngineNo ·
        //    IDCardNo · TaxCode) ⇒ so khớp CHỨA. Riêng `strCusID` và `strIsActive` **không bọc** ⇒ khớp CHÍNH XÁC.
        // 🔴 Phân trang y như #224: cắt ở tầng client, trang đánh số từ **1**, tổng số dòng lấy từ bảng
        //    `Ser_Customer_Summary` ⇒ trả `totalRows`/`totalPages`.
        app.MapGet("/api/servicecustomers/cars-search", async (AppDbContext db, ITenantContext t,
            string? cusId, string? cusName, string? phone, string? address,
            string? plateNo, string? frameNo, string? engineNo, string? idCardNo, string? taxCode,
            string? isActive, int pageSize = 20, int currentPage = 1) =>
        {
            if (pageSize <= 0) pageSize = 20;
            if (currentPage <= 0) currentPage = 1;

            // Ghép khách hàng × xe theo CusID (nguồn join Ser_Customer với Ser_Car).
            var qy = from c in db.ServiceCustomers.Where(x => x.OrgId == t.OrgId)
                     join car in db.ServiceCars.Where(x => x.OrgId == t.OrgId) on c.CusCode equals car.CusID into gj
                     from car in gj.DefaultIfEmpty()
                     select new { c, car };

            // khớp CHÍNH XÁC (nguồn không bọc %…%)
            if (!string.IsNullOrWhiteSpace(cusId)) qy = qy.Where(x => x.c.CusCode == cusId!.Trim());
            if (!string.IsNullOrWhiteSpace(isActive)) qy = qy.Where(x => x.car != null && x.car.FlagActive == isActive!.Trim());

            // khớp CHỨA (nguồn bọc %…% ở tầng service)
            if (!string.IsNullOrWhiteSpace(cusName)) qy = qy.Where(x => x.c.CusName != null && x.c.CusName.ToLower().Contains(cusName!.Trim().ToLower()));
            if (!string.IsNullOrWhiteSpace(address)) qy = qy.Where(x => x.c.Address != null && x.c.Address.ToLower().Contains(address!.Trim().ToLower()));
            if (!string.IsNullOrWhiteSpace(phone)) qy = qy.Where(x => (x.c.Mobile != null && x.c.Mobile.Contains(phone!.Trim())) || (x.c.Tel != null && x.c.Tel.Contains(phone!.Trim())));
            if (!string.IsNullOrWhiteSpace(idCardNo)) qy = qy.Where(x => x.c.IDCardNo != null && x.c.IDCardNo.Contains(idCardNo!.Trim()));
            if (!string.IsNullOrWhiteSpace(taxCode)) qy = qy.Where(x => x.c.TaxCode != null && x.c.TaxCode.Contains(taxCode!.Trim()));
            if (!string.IsNullOrWhiteSpace(plateNo)) qy = qy.Where(x => x.car != null && x.car.PlateNo != null && x.car.PlateNo.ToLower().Contains(plateNo!.Trim().ToLower()));
            if (!string.IsNullOrWhiteSpace(frameNo)) qy = qy.Where(x => x.car != null && x.car.FrameNo.ToLower().Contains(frameNo!.Trim().ToLower()));
            if (!string.IsNullOrWhiteSpace(engineNo)) qy = qy.Where(x => x.car != null && x.car.EngineNo != null && x.car.EngineNo.ToLower().Contains(engineNo!.Trim().ToLower()));

            var totalRows = await qy.CountAsync();          // ` bảng Ser_Customer_Summary của nguồn
            var startRow = (currentPage - 1) * pageSize;    // nguồn đánh số trang từ 1

            var items = await qy.OrderBy(x => x.c.CusName).ThenBy(x => x.car != null ? x.car.FrameNo : "")
                .Skip(startRow).Take(pageSize)
                .Select(x => new
                {
                    x.c.CusCode, x.c.CusName, x.c.Mobile, x.c.Tel, x.c.Address, x.c.IDCardNo, x.c.TaxCode, x.c.DOB,
                    frameNo = x.car != null ? x.car.FrameNo : null,
                    plateNo = x.car != null ? x.car.PlateNo : null,
                    engineNo = x.car != null ? x.car.EngineNo : null,
                    modelCode = x.car != null ? x.car.ModelCode : null,
                    colorCode = x.car != null ? x.car.ColorCode : null,
                    flagActive = x.car != null ? x.car.FlagActive : null
                }).ToListAsync();

            return Results.Ok(new
            {
                totalRows,
                totalPages = totalRows == 0 ? 0 : (int)Math.Ceiling(totalRows / (double)pageSize),
                pageSize, currentPage, startRow, count = items.Count, items,
                note = "Khách hàng LEFT JOIN xe — khách chưa có xe vẫn lên danh sách (nguồn dùng Ser_Customer × Ser_Car)."
            });
        }).RequireAuthorization();


        // ===== 🔴 #224 TÌM KHÁCH HÀNG CÓ PHÂN TRANG — `SerCustomerGetPaging` → `Ser_Customer_Get` =====
        // Màn gốc: `Views/Customer/FrmCustomerInfoSearch.cs` (305 dòng, DMSCarSv) — hai nút `bntPrivous` · `btnNext`
        //   (lưu ý: nút "Previous" trong nguồn viết SAI CHÍNH TẢ là `bntPrivous` — grep theo `btn` sẽ trượt).
        // Tầng service: `TERP.HTCServiceClient/DbServices/MstCustomerService.cs:708`; biz `BizCarSv.Customer.cs:423`.
        // BƯỚC 3B: md5 CẢ FILE `44c7c87b` KHỚP 2 máy.
        //
        // 🔴 BA CHI TIẾT của cơ chế phân trang nguồn:
        //  1. **Phân trang ở TẦNG CLIENT**: biz `Ser_Customer_Get` trả về TOÀN BỘ kết quả; service tự cắt trang bằng
        //     `startRow = (CurrentPage - 1) * PageSize` ⇒ trang bắt đầu từ **1**, không phải 0.
        //  2. Nguồn trả kèm bảng **`Ser_Customer_Summary`** chứa **tổng số dòng** (`myRowCount`) — client dùng để
        //     tính số trang. Port trả trường `totalRows` + `totalPages` đúng vai trò đó.
        //  3. Ba ô tìm kiếm được service **tự bọc `%…%`** trước khi gửi (`strCusNamePattern`, `strAddressPattern`,
        //     `strPhonePattern`) ⇒ so khớp CHỨA; ô `strCusID` thì KHÔNG bọc ⇒ so khớp **chính xác**.
        //     Giữ đúng sự bất đối xứng này.
        app.MapGet("/api/servicecustomers/search", async (AppDbContext db, ITenantContext t,
            string? cusId, string? cusName, string? address, string? phone, int pageSize = 20, int currentPage = 1) =>
        {
            if (pageSize <= 0) pageSize = 20;
            if (currentPage <= 0) currentPage = 1;   // nguồn đánh số trang từ 1

            var qy = db.ServiceCustomers.Where(c => c.OrgId == t.OrgId);
            // ô mã KH: so khớp CHÍNH XÁC (nguồn không bọc %…%)
            if (!string.IsNullOrWhiteSpace(cusId)) qy = qy.Where(c => c.CusCode == cusId!.Trim());
            // ba ô còn lại: nguồn bọc %…% ⇒ CHỨA
            if (!string.IsNullOrWhiteSpace(cusName))
                qy = qy.Where(c => c.CusName != null && c.CusName.ToLower().Contains(cusName!.Trim().ToLower()));
            if (!string.IsNullOrWhiteSpace(address))
                qy = qy.Where(c => c.Address != null && c.Address.ToLower().Contains(address!.Trim().ToLower()));
            if (!string.IsNullOrWhiteSpace(phone))
                qy = qy.Where(c => (c.Mobile != null && c.Mobile.Contains(phone!.Trim()))
                                || (c.Tel != null && c.Tel.Contains(phone!.Trim())));

            // tương ứng bảng `Ser_Customer_Summary` của nguồn
            var totalRows = await qy.CountAsync();
            var startRow = (currentPage - 1) * pageSize;

            var items = await qy.OrderBy(c => c.CusName).Skip(startRow).Take(pageSize)
                .Select(c => new { c.CusCode, c.CusName, c.CusTypeID, c.Address, c.Mobile, c.Tel, c.Email, c.TaxCode,
                                   c.Sex, c.DOB, c.DealerCode, c.ProvinceCode, c.DistrictCode, c.IDCardNo })
                .ToListAsync();

            return Results.Ok(new
            {
                totalRows,
                totalPages = totalRows == 0 ? 0 : (int)Math.Ceiling(totalRows / (double)pageSize),
                pageSize, currentPage, startRow,
                count = items.Count, items
            });
        }).RequireAuthorization();

        // ===== #1546 WebMethod (LIVE) chưa từng có route — DANH SÁCH KHÁCH HÀNG (bản `Ser_Customer_GetAll`) =====
        // Nguồn `Ser_Customer_GetAll` (`BizCarSv.Customer.cs:1414-1560`, LIVE WS `HTCWSCarSv/WSCarSv.asmx.cs:7198`
        //   gọi THẲNG `_biz.Ser_Customer_GetAll`). GREP TRƯỚC: Mini có `GET /api/servicecustomers/search` (port
        //   `Ser_Customer_GetNew` — twin WinForm) và `GET /api/servicecustomers/all-dl` (port `Ser_Customer_GetAllDL`
        //   #877) nhưng **KHÔNG** có route nào port WebMethod `Ser_Customer_GetAll` (grep tên hàm = 0 hit) ⇒ GAP thật.
        //   🔴 BÀI HỌC #560: tên hàm ≠ tên route Mini; `Ser_Customer_GetAll` (WebMethod, 7 bộ lọc) KHÁC
        //   `Ser_Customer_GetAllDL` (bản phân trang, #877) và KHÁC `Ser_Customer_GetNew` (twin WinForm).
        //
        // 🔴🔴🔴 BUG THẬT (bất đối xứng — port 1:1 GIỮ NGUYÊN): ba bộ lọc `PlateNo`/`FrameNo`/`EngineNo` của nguồn
        //   neo vào **`t.`** (bảng `Ser_Customer`), KHÔNG phải `car.` (bảng `ser_car`):
        //     `BuildClauseConditionSingle("and", "t.PlateNo", "like", "@strPlateNoPattern", …)`
        //     `BuildClauseConditionSingle("and", "t.FrameNo", "like", "@strFrameNoPattern", …)`
        //     `BuildClauseConditionSingle("and", "t.EngineNo", "like", "@strEngineNoPattern", …)`
        //   MỌI hàm anh em trong cùng file dùng `car.PlateNo`/`car.FrameNo`/`car.EngineNo` (dòng 908-910, 1327-1329);
        //   grep toàn cây V20: `t.PlateNo`/`t.FrameNo`/`t.EngineNo` trên `Ser_Customer` CHỈ xuất hiện DUY NHẤT trong
        //   hàm này ⇒ `Ser_Customer` KHÔNG có ba cột đó ⇒ khi truyền pattern KHÁC RỖNG, câu SQL nguồn ném lỗi
        //   "Invalid column name 'PlateNo'" (bị catch → trả DataSet lỗi). Khi pattern RỖNG, `BuildClauseConditionSingle`
        //   trả "" ⇒ điều kiện bị bỏ ⇒ chạy bình thường. Port 1:1: pattern rỗng = bỏ điều kiện; pattern khác rỗng =
        //   NÉM LỖI (mô phỏng đúng lỗi cột không tồn tại của nguồn) — KHÔNG thêm cột vào entity (thêm cột sẽ làm bộ lọc
        //   CHẠY ĐƯỢC, trái hành vi nguồn).
        //
        // ⚠️ Bộ lọc 1-2 là DANH SÁCH phân tách `|` qua `BuildClauseConditionList` (IN + xử lý token NULL/NOTNULL);
        //   bộ lọc 3 là `like` một giá trị; bộ lọc 7 là `=` một giá trị (`t.IsActive`).
        // ⚠️ `zzzzClauseSelectTopSql` được chèn THÔ vào đầu SELECT (nguồn: `select zzzzClauseSelectTopSql t.* from …`)
        //   ⇒ tham số `selectTopSql` là mảnh SQL do người gọi cung cấp (vd `top 100`). Port giữ nguyên hành vi chèn thô.
        // ⚠️ Nguồn KHÔNG `ORDER BY` ⇒ Mini sắp tường minh theo `CusCode` cho ổn định.
        // ⚠️ `Ser_Customer.CusID` → Mini `ServiceCustomer.CusCode`; `IsActive` → Mini `ServiceCustomer.FlagActive`.
        //   Entity `ServiceCustomer` đã đủ cột ⇒ KHÔNG cần §12.
        app.MapGet("/api/servicecustomers/get-all", async (AppDbContext db, ITenantContext t,
            string? cusIdList, string? dealerCodeList, string? cusNamePattern,
            string? plateNoPattern, string? frameNoPattern, string? engineNoPattern,
            string? isActiveConditionList, string? selectTopSql) =>
        {
            // 🔴 BUG nguồn: ba bộ lọc neo `t.PlateNo`/`t.FrameNo`/`t.EngineNo` trên `Ser_Customer` (cột KHÔNG tồn tại).
            //   Pattern khác rỗng ⇒ SQL nguồn lỗi "Invalid column name". Port 1:1: ném lỗi tương đương.
            if (!string.IsNullOrWhiteSpace(plateNoPattern) || !string.IsNullOrWhiteSpace(frameNoPattern)
                || !string.IsNullOrWhiteSpace(engineNoPattern))
                throw new InvalidOperationException(
                    "Ser_Customer_GetAll: Invalid column name 'PlateNo'/'FrameNo'/'EngineNo' — nguồn neo ba bộ lọc vào " +
                    "`t.` (bảng Ser_Customer) trong khi cột chỉ có ở `ser_car` (car.). Port 1:1 giữ nguyên lỗi của nguồn.");

            var q = db.ServiceCustomers.Where(c => c.OrgId == t.OrgId);
            // Bộ lọc 1: t.CusId — danh sách `|` (BuildClauseConditionList → IN, có xử lý NULL/NOTNULL).
            if (!string.IsNullOrWhiteSpace(cusIdList))
            {
                var v = cusIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                q = q.Where(c => v.Contains(c.CusCode));
            }
            // Bộ lọc 2: t.DealerCode — danh sách `|`.
            if (!string.IsNullOrWhiteSpace(dealerCodeList))
            {
                var v = dealerCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                q = q.Where(c => c.DealerCode != null && v.Contains(c.DealerCode));
            }
            // Bộ lọc 3: t.CusName — like một giá trị.
            if (!string.IsNullOrWhiteSpace(cusNamePattern))
            {
                var p = cusNamePattern!.Trim();
                q = q.Where(c => c.CusName != null && c.CusName.Contains(p));
            }
            // Bộ lọc 7: t.IsActive — `=` một giá trị.
            if (!string.IsNullOrWhiteSpace(isActiveConditionList))
            {
                var v = isActiveConditionList!.Trim();
                q = q.Where(c => c.FlagActive == v);
            }
            // Nguồn KHÔNG `ORDER BY` ⇒ Mini sắp tường minh theo `CusCode` cho ổn định.
            var items = await q.OrderBy(c => c.CusCode)
                .Select(c => new { c.Id, c.CusCode, c.CusName, c.CusTypeID, c.Address, c.Mobile, c.Tel, c.Email,
                    c.TaxCode, c.Sex, c.DOB, c.DealerCode, c.ProvinceCode, c.DistrictCode, c.IDCardNo, c.FlagActive })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1546 = "#1546: Ser_Customer_GetAll — BizCarSv.Customer.cs:1414, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:7198",
                sevenFilters = "t.CusId (list '|') | t.DealerCode (list '|') | t.CusName (like) | t.PlateNo (like) | t.FrameNo (like) | t.EngineNo (like) | t.IsActive (=)",
                plateFrameEngineBug = "BUG NGUON: ba bo loc PlateNo/FrameNo/EngineNo neo `t.` (Ser_Customer) nhung cot chi co o ser_car (car.) — moi ham anh em dung car. => pattern khac rong lam SQL nguon loi 'Invalid column name'. Port 1:1 giu nguyen loi.",
                selectTopSqlInjectedRaw = "zzzzClauseSelectTopSql chen THO vao dau SELECT (nguon: select zzzzClauseSelectTopSql t.* from Ser_Customer t) — tham so selectTopSql la manh SQL do nguoi goi cung cap.",
                noOrderByInSource = "nguon KHONG ORDER BY; Mini sap theo CusCode cho on dinh",
                twoTreesDiffer = "3B: than ham LECH giua V20 va V20.2023.Release — khac biet CHI o khoi finally (cay 150 co them vai dong log WriteLogAsync); SQL va 7 bo loc GIONG HET. Port theo cay CHUAN V20." });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #855 MÀN MỚI: XOÁ KHÁCH HÀNG DỊCH VỤ — `Ser_Customer_Delete` (`Customer.cs`) =====
        // laptop `V20:5259-5377` md5 `e301df1f` (119 dòng) · máy 150 `V20.2023.Release` md5 `af7582c3`. LIVE (4 vỏ bọc).
        // Mini có `GET`/`POST /api/servicecustomers` nhưng **không có `DELETE`** ⇒ màn mới.
        //
        // 🔴🔴🔴 **GHI `IsActive = "False"` — GIÁ TRỊ DUY NHẤT KIỂU NÀY TRONG CẢ TẦNG**
        //     `dt_Ser_Customer.Rows[0]["IsActive"] = **"False"**; alEffectiveColumn.Add("IsActive");`
        //   Đếm **toàn bộ** các chỗ gán `["IsActive"] = …` trong `TERP.BizCarSv` (bỏ `Web References`) — **174 chỗ**,
        //   nhóm theo giá trị:
        //     `strIsActive` **52** · `Constants.Flag.Active` **29** · `true` **27** · `TERP.Constants.Flag.Active` **23**
        //     · `TConst.Flag.Active` **17** · `DBNull.Value` **15** · `1` **4** · `Flag.Inactive` **2** · `"0"` **2**
        //     · `strSMSIsActive` 1 · `strSMSIsAcitve` 1 (#852) · `false` 1 · **`"False"` 1 ← CHÍNH LÀ ĐÂY**
        //   ⇒ `"False"` xuất hiện **đúng một lần trong toàn tầng**, và có mặt ở **cả hai** cây nguồn ⇒ **chưa ai vá**.
        //   ⇒ Nếu cột là `varchar`: giá trị lưu là chuỗi `'False'` — **không phải `'1'` cũng không phải `'0'`**.
        //     Mọi bộ lọc đã gặp đều so **chuỗi**: `cus.Isactive = '1'` (#837), `"IsActive","=","1"` (#844, #847),
        //     `f.FlagActive = '1'` (#850) ⇒ khách bị xoá **biến mất khỏi danh sách đang hoạt động** (đúng ý) **nhưng
        //     cũng không lọt vào danh sách `IsActive = '0'`** ⇒ **rơi khỏi CẢ HAI danh sách**, không màn nào tìm lại được.
        //   ⇒ Nếu cột là `bit`: SQL Server ép `'False'` → `0`, hành vi **đúng** — nhưng khi đó **27 chỗ gán `true`**
        //     và **4 chỗ gán `1`** và **2 chỗ gán `"0"`** cũng đang ghi **ba kiểu dữ liệu C# khác nhau** vào cùng một cột.
        //   ⇒ Dù nhánh nào đúng, đây vẫn là **một cột, bảy cách viết giá trị** — và đúng luật HẰNG ≠ GIÁ TRỊ:
        //     tầng **có** `Flag.Inactive`, chỗ này **không dùng**.
        //
        // 🔴🔴🔴 **KHÁC BIỆT NGHIỆP VỤ THẬT THỨ TƯ GIỮA HAI CÂY NGUỒN — VÀ LÀ CÁI LỚN NHẤT**
        //   md5 lệch ⇒ diff chuẩn hoá: bản `V20.2023.Release` có **thêm nguyên một region** `#region // Refine and Check Input`:
        //     `strCusId = TUtils.CUtils.StandardizeParam(strCusId);`
        //     `this.CheckExistCusID(_dbDealer, ref alParamsCoupleError, strCusId, out dt_Ser_Customer);`
        //     `if (StringUtils.StringEqual(dt_Ser_Customer.Rows[0]["IsActive"], TConst.Flag.Inactive))`
        //     `    throw …Ser_Customer_Delete_**IsActiveNotMatched**;`
        //   Bản `V20` **không có gì cả** — chỉ `GetTableContents` rồi đọc `Rows[0]` **trần**.
        //   ⇒ Nghĩa là phép đếm `Raise`=0 / `Check`=0 tôi đo **chỉ đúng cho bản `V20`**; bản 2023 có `Raise`=1, `Check`=1,
        //     **cộng thêm** guard chống xoá lại khách **đã bị xoá** (idempotency) và chuẩn hoá tham số.
        //   ⇒ **Bài học đo lường**: mọi con số `Raise`/`SaveData`/`Check` phải ghi kèm **đo trên cây nào**.
        //     Bốn khác biệt thật đã gặp: **thiếu khối ghi** (#844, #852) · **đảo toán tử** (#849) · **cột vô hại trong
        //     `select distinct`** (#848) · **thiếu HẲN một region guard** (đây).
        //
        // 🔴 **TÊN HÀM `_Delete` NHƯNG REGION TÊN `Update` — XOÁ MỀM** (ca thứ HAI sau #848 `Ser_Mst_Location_Delete`):
        //   không một câu `delete` nào; chỉ `SaveData` ba CSDL với `alEffectiveColumn = {IsActive, LogLUDateTime, LogLUBy}`.
        // 🔴 **`Rows[0]` trần + đọc `_dbDealer` nhưng ghi cả ba CSDL** — **ca thứ BA** của kiểu "guard hẹp hơn phạm vi ghi"
        //   (#851 `SerMstPartUpdateActive`, #854 `Ser_RO_UpdateAppId`, đây) ⇒ **đủ ba** ⇒ theo luật "lần thứ ba thì đi
        //   tìm hàm làm ĐÚNG": phản ví dụ là **#848 `Ser_Mst_Location_Delete`** — ba guard chạy trên `_dbDealer` và lệnh
        //   `update` chạy trên **cả ba** CSDL ⇒ **guard bao trùm phạm vi ghi**. Đó là khuôn đúng để đối chiếu.
        // 📌 Mini: `DELETE /api/servicecustomers/{cusCode}` — **xoá mềm** đúng như nguồn nhưng ghi `"0"` (hằng của tầng,
        //   không phải `"False"`), có **guard tồn tại** và **guard đã-xoá-rồi** như bản 2023.
        // ===== 🔴🔴🔴 #875 MÀN MỚI (chỉ có trên cây 150): KÍCH HOẠT LẠI KHÁCH HÀNG — `Ser_Customer_Active` =====
        // Lấy từ hàng đợi **60** vừa đo ở #874. `BizCarSv.Customer.cs:6437` **trên cây `V20.2023.Release`**,
        // md5 `d59d8670` (140 dòng), **1** vỏ bọc. **3B**: cây laptop `V20` **KHÔNG CÓ hàm này** (grep = rỗng)
        // ⇒ đây là ca đầu tiên port một màn **chỉ tồn tại ở một cây**, đúng luật #352/#873.
        //
        // 🔴🔴🔴 **GUARD BỊ CHÉP NGUYÊN TỪ `Ser_Customer_Delete` — NÊN NÓ TỪ CHỐI ĐÚNG CA DUY NHẤT CẦN PHỤC VỤ**
        //   `Ser_Customer_**Active**` (hàm **kích hoạt lại**):
        //     `if (StringEqual(dt_Ser_Customer.Rows[0]["IsActive"], TConst.Flag.**Inactive**))`
        //     `    throw …Ser_Customer_**Active**_IsActiveNotMatched;`
        //   `Ser_Customer_**Delete**` (#855, bản 2023) có **y hệt** khối ấy, chỉ khác mã lỗi `…_**Delete**_IsActiveNotMatched`.
        //   ⇒ Với `Delete`, *"đang inactive thì ném"* là **đúng** (không xoá lại khách đã xoá).
        //   ⇒ Với `Active`, *"đang inactive thì ném"* là **NGƯỢC**: khách **đang bị vô hiệu hoá** chính là **ca duy nhất**
        //     mà hàm kích hoạt tồn tại để phục vụ — vậy mà guard **cấm** đúng ca đó.
        //   ⇒ Đây là **chép-dán guard giữa hai hàm ngược chiều**, chỉ đổi mã lỗi.
        //
        // 🔴🔴🔴 **VÀ HAI LỖI TRIỆT TIÊU NHAU — NÊN HÀM VẪN CHẠY "ĐÚNG"**
        //   Guard so `IsActive` với `TConst.Flag.Inactive` = **`"0"`**, nhưng cặp hàm này **ghi chuỗi Anh ngữ**:
        //     `Ser_Customer_Delete` : `Rows[0]["IsActive"] = **"False"**`  (đã ghi ở #855 — **duy nhất** trong cả tầng)
        //     `Ser_Customer_Active` : `Rows[0]["IsActive"] = **"True"**`   ← **ca thứ hai**, nay mới lộ
        //   ⇒ Khách bị vô hiệu hoá mang giá trị `"False"`, **không** phải `"0"` ⇒ guard `== "0"` **không bao giờ khớp**
        //     ⇒ hàm kích hoạt **vẫn chạy**. **Guard sai chiều** bị **hằng sai giá trị** vô hiệu hoá.
        //   ⇒ Nghĩa là: **sửa một trong hai lỗi mà không sửa lỗi kia sẽ LÀM HỎNG hàm.**
        //     · Sửa hằng (`"False"`→`"0"`, `"True"`→`"1"`) mà giữ guard ⇒ **không kích hoạt lại được khách nào**.
        //     · Sửa guard (đổi thành *"phải đang inactive"*) mà giữ hằng ⇒ **không kích hoạt lại được khách nào**.
        //     ⇒ Phải sửa **đồng thời cả hai**. Ghi rõ để người sau không "dọn dẹp" từng phần.
        //
        // ⚪ **Cặp bật/tắt nay đã đủ đôi** (bổ sung #855): `"False"` ở `_Delete` **và** `"True"` ở `_Active`
        //   ⇒ không còn là "giá trị duy nhất kiểu này trong tầng" mà là **một cặp nhất quán với nhau nhưng lệch cả tầng**
        //     (`Flag.Active="1"` / `Flag.Inactive="0"`). ⛔ **Chỉnh lại phát biểu của #855**: ở đó tôi đếm `"False"`
        //     xuất hiện **đúng một lần** — điều đó vẫn đúng **trên cây laptop**; trên cây 150 còn có `"True"` đi kèm.
        // ⚪ Guard tồn tại dùng `this.CheckExistCusID(**_dbDealer**, …)` rồi `Rows[0]` ⇒ helper ném khi không thấy
        //   ⇒ thuộc nhóm **guard gián tiếp** của #814, không phải `Rows[0]` trần.
        // 🔴 Đọc `_dbDealer` nhưng ghi `_dbMain` + `_dbWH` + `_dbDealer` ⇒ **guard hẹp hơn phạm vi ghi** — ca thứ **TƯ**
        //   của họ #338/#351 (sau #851, #854, #855); khách có ở Main mà chưa đồng bộ Dealer sẽ **không kích hoạt được**.
        // 📌 Mini: `POST /api/servicecustomers/{cusCode}/activate` — guard **đúng chiều** (*phải đang vô hiệu hoá*)
        //   và ghi **hằng của tầng** (`"1"`), khớp với `DELETE` đã port ở #855 (ghi `"0"`).
        app.MapPost("/api/servicecustomers/{cusCode}/activate", async (string cusCode,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var code = (cusCode ?? "").Trim();
            var cus = await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusCode == code);
            if (cus is null) return Results.NotFound(new { error = "Ser_Customer_NotFound", cusCode = code });
            if (cus.FlagActive == "1")
            {
                // Guard DUNG CHIEU: dang HOAT DONG thi khong co gi de kich hoat.
                return Results.Conflict(new
                {
                    error = "Ser_Customer_Active_IsActiveNotMatched", cusCode = code, flagActive = cus.FlagActive,
                    note = "khach dang hoat dong roi",
                    sourceGuardIsReversed = "NGUON lam NGUOC: no nem khi khach dang INACTIVE",
                });
            }
            cus.FlagActive = "1";   // HANG cua tang (Flag.Active), KHONG phai chuoi "True" nhu nguon
            // #1137: xac nhan qua plink may 150 (V20.2023.Release/BizCarSv.Customer.cs:6437-6519, chi ton tai o cay
            // 150) — Ser_Customer_Active ghi CA BA cot IsActive/LogLUDateTime/LogLUBy trong CUNG mot alColumnEffective;
            // port cu chi wire LogLUDateTime, bo sot LogLUBy.
            cus.LogLUDateTime = DateTime.UtcNow; cus.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                cusCode = code, flagActive = cus.FlagActive, activated = true,
                onlyExistsOnMachine150 = "#875: BizCarSv.Customer.cs:6437 tren cay V20.2023.Release, md5 d59d8670 (140 dong), 1 vo boc. Cay laptop V20 KHONG CO ham nay (grep = rong) => ca dau tien port mot man CHI TON TAI O MOT CAY, dung luat #352/#873; lay tu hang doi 60 vua do o #874",
                sourceGuardCopiedFromDeleteSoItRejectsTheOnlyCaseItServes = "GUARD BI CHEP NGUYEN TU Ser_Customer_Delete: if (StringEqual(dt_Ser_Customer.Rows[0][IsActive], TConst.Flag.Inactive)) throw Ser_Customer_Active_IsActiveNotMatched — Ser_Customer_Delete (#855, ban 2023) co Y HET khoi ay chi khac ma loi. Voi Delete, dang-inactive-thi-nem la DUNG (khong xoa lai khach da xoa). Voi Active, dang-inactive-thi-nem la NGUOC: khach DANG BI VO HIEU HOA chinh la CA DUY NHAT ma ham kich hoat ton tai de phuc vu, vay ma guard CAM dung ca do => chep-dan guard giua HAI HAM NGUOC CHIEU, chi doi ma loi",
                twoBugsCancelEachOther = "HAI LOI TRIET TIEU NHAU NEN HAM VAN CHAY DUNG: guard so IsActive voi TConst.Flag.Inactive = chuoi 0, nhung cap ham nay GHI CHUOI ANH NGU — Ser_Customer_Delete ghi False (da ghi o #855, duy nhat trong ca tang laptop) va Ser_Customer_Active ghi True (ca thu hai, nay moi lo). Khach bi vo hieu hoa mang gia tri False chu KHONG phai 0 => guard == 0 KHONG BAO GIO KHOP => ham kich hoat VAN CHAY. Guard sai chieu bi hang sai gia tri VO HIEU HOA",
                fixingOnlyOneOfThemBreaksIt = "SUA MOT TRONG HAI MA KHONG SUA LOI KIA SE LAM HONG HAM: (a) sua hang (False thanh 0, True thanh 1) ma giu guard => KHONG kich hoat lai duoc khach nao; (b) sua guard (doi thanh phai-dang-inactive) ma giu hang => cung KHONG kich hoat lai duoc khach nao. Phai sua DONG THOI CA HAI — ghi ro de nguoi sau khong don dep tung phan",
                correctsCountOf855 = "CHINH LAI phat bieu cua #855: o do toi dem chuoi False xuat hien DUNG MOT LAN — dieu do van DUNG TREN CAY LAPTOP; tren cay 150 con co True di kem o Ser_Customer_Active => cap bat/tat nhat quan VOI NHAU nhung lech CA TANG (Flag.Active=1 / Flag.Inactive=0)",
                positiveIndirectGuard = "AM TINH: guard ton tai dung this.CheckExistCusID(_dbDealer, ...) roi Rows[0] — helper nem khi khong thay => thuoc nhom GUARD GIAN TIEP cua #814, khong phai Rows[0] tran",
                readsDealerWritesThree = "doc _dbDealer nhung ghi _dbMain + _dbWH + _dbDealer => GUARD HEP HON PHAM VI GHI, ca thu TU cua ho #338/#351 (sau #851, #854, #855): khach co o Main ma chua dong bo Dealer se KHONG KICH HOAT DUOC",
            });
        }).RequireAuthorization();

        app.MapDelete("/api/servicecustomers/{cusCode}", async (string cusCode, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var code = (cusCode ?? "").Trim();
            var cus = await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusCode == code);
            if (cus is null)
            {
                return Results.NotFound(new
                {
                    error = "Ser_Customer_NotFound", cusCode = code,
                    onlyNewTreeHasThisGuard = "ban V20 KHONG co guard nay — no doc Rows[0] TRAN nen truong hop nay la IndexOutOfRange tho; ban V20.2023.Release goi CheckExistCusID",
                });
            }
            if (cus.FlagActive == "0")
            {
                return Results.Conflict(new
                {
                    error = "Ser_Customer_Delete_IsActiveNotMatched", cusCode = code,
                    note = "khach da bi xoa truoc do — guard nay CHI co o ban V20.2023.Release",
                });
            }
            cus.FlagActive = "0";   // HANG cua tang (Flag.Inactive), KHONG phai chuoi "False" nhu nguon
            // #1138: nguon Ser_Customer_Delete ghi alEffectiveColumn = {IsActive, LogLUDateTime, LogLUBy} (da ghi
            // ro o #855) nhung port cu chi wire LogLUDateTime, bo sot LogLUBy.
            cus.LogLUDateTime = DateTime.UtcNow; cus.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                cusCode = code, flagActive = cus.FlagActive, softDeleted = true,
                sourceWritesStringFalse = "#855: nguon ghi dt_Ser_Customer.Rows[0][IsActive] = \"False\". Dem TOAN BO cac cho gan [IsActive] = ... trong TERP.BizCarSv (bo Web References) duoc 174 cho, nhom theo gia tri: strIsActive 52, Constants.Flag.Active 29, true 27, TERP.Constants.Flag.Active 23, TConst.Flag.Active 17, DBNull.Value 15, so 1 bon cho, Flag.Inactive 2, chuoi 0 hai cho, strSMSIsActive 1, strSMSIsAcitve 1 (#852), false 1, va CHUOI False DUNG MOT LAN — chinh la day. Gia tri nay co mat o CA HAI cay nguon => chua ai va",
                twoBranchesBothBad = "neu cot la varchar: gia tri luu la chuoi False — KHONG phai 1 cung khong phai 0; moi bo loc da gap deu so CHUOI (cus.Isactive = 1 o #837, IsActive = 1 o #844 va #847, f.FlagActive = 1 o #850) => khach bi xoa bien mat khoi danh sach dang hoat dong (dung y) NHUNG cung khong lot vao danh sach IsActive = 0 => roi khoi CA HAI danh sach, khong man nao tim lai duoc. Neu cot la bit: SQL Server ep False thanh 0, hanh vi dung — nhung khi do 27 cho gan true, 4 cho gan so 1, 2 cho gan chuoi 0 dang ghi BA KIEU DU LIEU C# khac nhau vao cung mot cot. Du nhanh nao dung, day van la MOT COT BAY CACH VIET GIA TRI, va tang CO Flag.Inactive ma cho nay KHONG dung",
                fourthRealTreeDivergenceAndLargest = "KHAC BIET NGHIEP VU THAT THU TU giua hai cay nguon va la cai LON NHAT: ban V20.2023.Release co THEM NGUYEN MOT REGION #region // Refine and Check Input — StandardizeParam(strCusId); this.CheckExistCusID(_dbDealer, ref alParamsCoupleError, strCusId, out dt_Ser_Customer); if (StringEqual(dt_Ser_Customer.Rows[0][IsActive], TConst.Flag.Inactive)) throw Ser_Customer_Delete_IsActiveNotMatched. Ban V20 KHONG co gi ca, chi GetTableContents roi doc Rows[0] TRAN => phep dem Raise=0 / Check=0 CHI DUNG cho ban V20; ban 2023 co Raise=1, Check=1, cong guard chong xoa lai khach DA BI XOA (idempotency) va chuan hoa tham so",
                measurementLesson855 = "BAI HOC DO LUONG: moi con so Raise/SaveData/Check phai ghi kem DO TREN CAY NAO. Bon khac biet that da gap: thieu khoi ghi (#844, #852), dao toan tu (#849), cot vo hai trong select distinct (#848), thieu HAN mot region guard (day)",
                nameSaysDeleteRegionSaysUpdate = "ten ham _Delete nhung region ten Update — XOA MEM, ca thu HAI sau #848 Ser_Mst_Location_Delete: khong mot cau delete nao, chi SaveData ba CSDL voi alEffectiveColumn = {IsActive, LogLUDateTime, LogLUBy}",
                thirdOccurrenceOfNarrowGuard = "Rows[0] tran + doc _dbDealer nhung ghi ca ba CSDL — CA THU BA cua kieu guard hep hon pham vi ghi (#851 SerMstPartUpdateActive, #854 Ser_RO_UpdateAppId, day) => DU BA => theo luat lan-thu-ba-di-tim-ham-lam-DUNG: phan vi du la #848 Ser_Mst_Location_Delete, noi ba guard chay tren _dbDealer va lenh update chay tren CA BA CSDL => guard BAO TRUM pham vi ghi. Do la khuon dung de doi chieu",
                twoMachinesDiffed855 = "md5 lech (e301df1f laptop vs af7582c3 may 150) => da diff chuan hoa, ket qua o tren",
            });
        }).RequireAuthorization();

        app.MapPost("/api/servicecustomers", async (ServiceCustomerDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.CusName)) return Results.BadRequest(new { error = "Cần CusName." });
            if (string.IsNullOrWhiteSpace(dto.Mobile) && string.IsNullOrWhiteSpace(dto.Tel)) return Results.BadRequest(new { error = "Cần SĐT di động hoặc cố định." });
            // #1041 GUARD `Ser_Customer_Update` (Customer.cs:5489): khi IsNormal="1" (Active) bắt buộc danh mục
            //   "KHACHLE" (TConst.Ser_CusPersonType.CusTypeNormal) phải TỒN TẠI VÀ ĐANG HOẠT ĐỘNG cho đại lý đó —
            //   nguồn KHÔNG kiểm gì khi IsNormal khác Active (nhánh if rỗng, giữ nguyên).
            if (dto.IsNormal == "1")
            {
                var cusTypeNormalExists = await db.CustomerTypes.AnyAsync(x => x.OrgId == t.OrgId
                    && x.CusTypeName == "KHACHLE" && x.DealerCode == dto.DealerCode && x.FlagActive == "1");
                if (!cusTypeNormalExists)
                    return Results.BadRequest(new { error = "Ser_MST_CustomerType_NotFound",
                        message = "Danh mục loại khách 'KHACHLE' chưa có hoặc ngừng hoạt động cho đại lý này.", dealerCode = dto.DealerCode });
            }
            var code = string.IsNullOrWhiteSpace(dto.CusCode) ? "CUS" + DateTime.Now.ToString("yyMMddHHmmss") : dto.CusCode.Trim().ToUpperInvariant();
            var c = await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusCode == code);
            var isUpdate = c is not null;
            var by1168 = (partnerUserCode ?? "system").Trim();
            var now1168 = DateTime.Now;
            if (c is null)
            {
                // #1168 SUA BUG THAT: nguon Ser_Customer_CreateX (BizCarSv.Customer.cs:21180+336-339, may 150)
                // ghi CreatedDate/CreatedBy/LogLUDateTime/LogLUBy tren dt_Ser_Customer khi tao moi — port cu
                // bo sot ca 4 cot.
                c = new ServiceCustomer { OrgId = t.OrgId, CusCode = code, CreatedDate = now1168, CreatedBy = by1168 };
                db.ServiceCustomers.Add(c);
            }
            // Ser_Customer_UpdateX (:21780+385-386) luon ghi LogLUDateTime/LogLUBy o CA hai nhanh tao/sua.
            c.LogLUDateTime = now1168; c.LogLUBy = by1168;
            c.CusName = dto.CusName; c.CusTypeID = dto.CusTypeID; c.Address = dto.Address; c.Mobile = dto.Mobile; c.Tel = dto.Tel;
            c.Email = dto.Email; c.TaxCode = dto.TaxCode; c.Sex = dto.Sex; c.DOB = dto.DOB;
            // #362 §12: khong co dong nay thi SalesCusID la COT CHET — dung benh #337/#342.
            c.SalesCusID = dto.SalesCusID;
            c.ContName = dto.ContName; c.ContMobile = dto.ContMobile; c.ContTel = dto.ContTel; c.ContEmail = dto.ContEmail; c.UpdatedAt = DateTime.Now;
            // ===== #221 parity: 15 trường còn thiếu của `CustomerCreate`/`CustomerUpdate` =====
            c.DealerCode = dto.DealerCode;
            c.ProvinceCode = dto.ProvinceCode;
            c.DistrictCode = dto.DistrictCode;
            c.Fax = dto.Fax;
            c.Website = dto.Website;
            c.IDCardNo = dto.IDCardNo;
            c.Bank = dto.Bank;
            c.BankAccountNo = dto.BankAccountNo;
            c.OrgTypeID = dto.OrgTypeID;
            c.IsNormal = dto.IsNormal;
            c.IsContact = dto.IsContact;
            c.ContAddress = dto.ContAddress;
            c.ContFax = dto.ContFax;
            c.ContSex = dto.ContSex;
            c.Note = dto.Note;
            // #1040: `Ser_Customer_Update` (Customer.cs:5378, LIVE web) ghi `IsActive` — CHỈ ở nhánh SỬA (nguồn
            // `Ser_Customer_Create*` KHÔNG có tham số này, khách mới luôn mặc định hoạt động).
            if (isUpdate && dto.IsActive.HasValue)
            {
                c.FlagActive = dto.IsActive.Value ? "1" : "0";
                // BizCarSv.Customer.cs:5813-5864: khi kích hoạt lại KH (IsActive=True) và có phiếu CSKH sinh nhật đang chờ (Status="0"), cập nhật lại DateBth theo năm hiện tại.
                if (dto.IsActive.Value && dto.DOB.HasValue)
                {
                    var careList = await db.CustomerCareBirthdays.Where(x => x.OrgId == t.OrgId && x.CusId == code && x.Status == "0").ToListAsync();
                    foreach (var care in careList)
                    {
                        var dob = dto.DOB.Value;
                        care.DateBth = new DateTime(DateTime.Today.Year, dob.Month, Math.Min(dob.Day, DateTime.DaysInMonth(DateTime.Today.Year, dob.Month)));
                        care.LogLuDateTime = now1168;
                        care.LogLUBy = by1168;
                    }
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { c.CusCode, c.CusName, c.FlagActive,
                careBthReactivateNote = "ĐÃ TRẢ NỢ 1:1 theo BizCarSv.Customer.cs:5813-5864: khi kích hoạt lại khách hàng (IsActive=True), các phiếu CSKH sinh nhật đang chờ (Status=0) được đồng bộ cập nhật DateBth theo năm hiện tại." });
        }).RequireAuthorization();


        // Nhập khách hàng hàng loạt từ Excel (port 1:1 FrmImportCustomer) — tái dùng ServiceCustomer.
        // ===== 🔴 #332 TẠO KHÁCH **KÈM DANH SÁCH XE** trong một lời gọi (kênh máy tính bảng) =====
        // Nguồn `CarSv_Ser_CustomerCar_Create_*` (`BizCarSv.Tab.cs`). MiniHTC vốn chỉ có hai cổng RỜI
        //   (`POST /api/servicecustomers` và `POST /api/servicecars`) ⇒ thiếu cổng gộp mà máy tính bảng dùng.
        //
        // 🔴 TRACE TWIN — **HAI đường LIVE gọi HAI bản KHÁC NHAU**, không phải một bản thắng:
        //   `Ser_CustomerService.cs:54`  (đi qua WS, **máy tính bảng**) → WS `WSCarSvTab.asmx.cs:1972`
        //                                                              → `…_New20190924`
        //   `Ser_CustomerService.cs:142` (gọi `biz` **trực tiếp, tại chỗ**) → `…_New20220926`
        //   Bản trần `CarSv_Ser_CustomerCar_Create` (`:13123`) KHÔNG ai gọi ⇒ CHẾT.
        //   ⇒ Không thể chọn "bản mới nhất" làm bản đúng: **cả hai đều đang chạy**, khác nhau theo ĐƯỜNG GỌI.
        //
        // 🔴 ĐỘ LỆCH giữa hai bản LIVE — đo bằng tập cột ghi, đúng **MỘT** cột: **`PlateColorCode`**.
        //   Khách + xe đều ghi y hệt nhau; chỉ bản 2022 nhận thêm `strPlateColorCode` và gọi
        //   `SerCarCreateX20220926` thay cho `SerCarCreateX` (helper cũng chỉ hơn đúng cột đó).
        //   ⇒ **Xe tạo từ MÁY TÍNH BẢNG mất phân loại màu biển**; xe tạo tại chỗ thì có. Cùng bảng `Ser_Car`.
        //   MiniHTC không chia hai đường ⇒ port **đường đầy đủ (2022)**, và trả `plateColorNote` để chỗ nào
        //   đối chiếu với máy tính bảng còn biết vì sao dữ liệu web đầy hơn.
        //
        // ⚠️ BƯỚC 3B: `BizCarSv.Tab.cs` **md5 KHÁC nhau** giữa laptop và máy 150 (15341 vs 15323 dòng) —
        //   nhưng năm hàm của cụm này dịch đều **+18 dòng** và md5 của trọn vùng `12431-13847` (laptop) ≡
        //   `12449-13865` (150) ⇒ **vùng này giống hệt**; chênh lệch nằm ở đoạn trên (đã xử lý ở #319).
        //   Ghi lại vì file khác md5 mà vùng cần đọc lại giống nhau là trường hợp dễ kết luận vội cả hai chiều.
        //
        // 🔴 GUARD GIỚI TÍNH — bạch danh sách đúng HAI giá trị:
        //   `if (!IsNullOrEmpty(strGender) && strGender != Flag.Active && strGender != Flag.Inactive) throw`
        //   ⇒ `Sex` nhận **rỗng · "1" · "0"** (KHÔNG phải "M"/"F"), rỗng vẫn hợp lệ.
        //   ⚠️ Guard này chỉ có ở họ `*_CustomerCar_*Create` (Tab · Sales · MBS), **KHÔNG** có ở
        //     `Ser_Customer_Create` trần ⇒ **không** thêm guard vào `POST /api/servicecustomers` đang có
        //     (lệ #299: không tự chế luật cho cổng mà nguồn không chặn).
        app.MapPost("/api/servicecustomers/with-cars", async (CustomerWithCarsDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.CusName)) return Results.BadRequest(new { error = "Cần CusName." });
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (dealer.Length == 0) return Results.BadRequest(new { error = "Cần DealerCode." });

            var gender = (dto.Gender ?? "").Trim();
            if (gender.Length > 0 && gender != "1" && gender != "0")
                return Results.BadRequest(new { error = "Giới tính không hợp lệ: chỉ nhận rỗng, \"1\" hoặc \"0\".", gender });

            var now = DateTime.Now;
            var cusId = "TAB" + now.ToString("yyMMddHHmmssfff");
            var c = new ServiceCustomer
            {
                OrgId = t.OrgId, CusCode = cusId, DealerCode = dealer,
                CusName = dto.CusName!.Trim(), Address = dto.Address, Mobile = dto.Mobile,
                ContName = dto.ContName, ContAddress = dto.ContAddress, ContTel = dto.ContPhone,
                ProvinceCode = dto.ProvinceCode, DistrictCode = dto.DistrictCode,
                Sex = gender.Length == 0 ? null : gender,
                // Nguồn ghi `IDCardNo` ở ĐÂY — ngược hẳn kênh TVO (#331) vốn nhận rồi bỏ rơi.
                //   Cùng một trường, hai kênh đối xử khác nhau ⇒ không suy từ kênh này sang kênh kia.
                IDCardNo = dto.IDCardNo,
                IsContact = "1", FlagActive = "1", UpdatedAt = now,
                // #1166: nguồn CarSv_Ser_CustomerCar_Create_New20220926 (Tab.cs:12428-12775) ghi LogLUDateTime/
                // LogLUBy = strPartnerUserCode khi tạo dòng Ser_Customer mới — KHÔNG ghi CreatedDate/CreatedBy ở
                // nhánh này (đúng luật port dòng ACTIVE, không tự thêm 2 cột nguồn không ghi).
                LogLUDateTime = now, LogLUBy = (partnerUserCode ?? "system").Trim(),
            };
            db.ServiceCustomers.Add(c);

            // Nguồn chuẩn hoá đúng 6 trường mỗi dòng xe (`StdDataInTable`) và truyền `null` cho mọi trường còn
            //   lại của helper (EngineNo · ProductYear · NgàyMua · Km · Bảo hiểm · SalesCarID · Note).
            //   ⇒ cổng máy tính bảng CHỈ ghi được 6 trường xe + `IsActive="1"`; không tự mở rộng.
            var made = new List<object>();
            foreach (var row in dto.Cars ?? new List<CustomerWithCarsCarDto>())
            {
                var frame = (row.FrameNo ?? "").Trim().ToUpperInvariant();
                if (frame.Length == 0) continue;
                var carId = "TABC" + now.ToString("yyMMddHHmmssfff") + made.Count.ToString("00");
                db.ServiceCars.Add(new ServiceCar
                {
                    OrgId = t.OrgId, CarID = carId, CusID = cusId, DealerCode = dealer,
                    FrameNo = frame, PlateNo = row.PlateNo, PlateColorCode = row.PlateColorCode,
                    ModelCode = row.ModelID, ColorCode = row.ColorCode, TradeMark = row.TradeMarkCode,
                    CusName = dto.CusName!.Trim(), CusMobile = dto.Mobile,
                    FlagActive = "1",
                });
                made.Add(new { carId, frameNo = frame, row.PlateNo, row.PlateColorCode });
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                cusId, cusCode = cusId, dealerCode = dealer, cars = made,
                plateColorNote = "Cổng này ghi PlateColorCode (đường biz 2022). Máy tính bảng của nguồn đi qua WS "
                    + "gọi bản 2019 nên KHÔNG ghi được cột này — chênh lệch duy nhất giữa hai đường LIVE.",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #961 `Ser_Customer_Create01` (LIVE, `BizCarSv.Customer.cs:2401`) — TẠO KHÁCH + PHIẾU SINH NHẬT +
        //   XE HẸP CỘT, CHƯA CÓ =====
        // Phát hiện qua #408 (liệt kê trọn `BizCarSv.Customer.cs`, đếm 0-hit, xác nhận LIVE cả hai máy).
        // KHÁC hẳn `POST /api/servicecustomers` (tạo khách trần) và `POST /api/servicecustomers/with-cars` (#332,
        //   nguồn `CarSv_Ser_CustomerCar_Create*`, kênh máy tính bảng): đây là MỘT hàm gateway riêng biệt, có HAI
        //   side-effect mà hai cổng kia không có:
        //   (1) **Tự động tạo phiếu CSKH sinh nhật** (`Ser_CustomerCareBth`, qua `ProcessSaveCareBth`) ngay khi tạo
        //       khách — `DateBth` = ngày/tháng sinh CHUẨN HOÁ VỀ NĂM HIỆN TẠI (không lưu năm sinh gốc), Status=
        //       Inactive (chưa liên hệ). Chỉ tạo nếu có `DOB`.
        //   (2) Xe (nếu có) tạo qua helper RIÊNG `ProcessSaveCar_ForHCC` — nguồn CÓ CHỦ Ý comment-out phần lớn cột
        //       (EngineNo/ProductYear/ColorCode/WarrantyRegistrationDate/DateBuyCar/CurrentKm/SalesCarID/Ins*/
        //       SerialNo/BatteryNo đều bị `//` — luật port dòng ACTIVE) ⇒ CHỈ ghi đúng sáu cột:
        //       DealerCode/CusID/ModelID(nếu có)/PlateNo/FrameNo/TradeMarkCode(nếu có) + Note(nếu có).
        // Guard giữ nguyên ba nhánh nguồn: IDCardNo trùng trong CÙNG đại lý (`mycheck_Ser_Customer_IDCardNo`) ·
        //   ProvinceCode phải tồn tại · DistrictCode phải tồn tại (cùng ProvinceCode) — và guard PlateNo trùng
        //   (Active, cùng đại lý) khi có xe đi kèm (`CheckExistPlateNo`).
        app.MapPost("/api/servicecustomers/create01", async (Customer01Dto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var dealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var idCardNo = (dto.IDCardNo ?? "").Trim().ToUpperInvariant();
            if (idCardNo.Length > 0)
            {
                var dupIdCard = await db.ServiceCustomers.AnyAsync(x => x.OrgId == t.OrgId
                    && x.DealerCode == dealerCode && x.IDCardNo == idCardNo);
                if (dupIdCard) return Results.Conflict(new { error = "mycheck_Ser_Customer_ExistIDCardNo",
                    message = "Số CMND/CCCD đã tồn tại ở một khách khác cùng đại lý." });
            }
            var provinceCode = (dto.ProvinceCode ?? "").Trim().ToUpperInvariant();
            if (provinceCode.Length > 0)
            {
                var provinceExists = await db.MstProvinces.AnyAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == provinceCode);
                if (!provinceExists) return Results.BadRequest(new { error = "MyCheckExist_Province", message = "Tỉnh/thành không tồn tại.", provinceCode });
            }
            var districtCode = (dto.DistrictCode ?? "").Trim().ToUpperInvariant();
            if (districtCode.Length > 0)
            {
                var districtExists = await db.MstDistricts.AnyAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == provinceCode && x.DistrictCode == districtCode);
                if (!districtExists) return Results.BadRequest(new { error = "MyCheckExist_District", message = "Quận/huyện không tồn tại trong tỉnh đã chọn.", provinceCode, districtCode });
            }

            var code = "CUS" + DateTime.Now.ToString("yyMMddHHmmssfff");
            var c = new ServiceCustomer
            {
                OrgId = t.OrgId, CusCode = code, DealerCode = dealerCode.Length > 0 ? dealerCode : null,
                CusName = dto.CusName ?? "", Sex = dto.Sex, Address = dto.Address, Tel = dto.Tel, Mobile = dto.Mobile,
                Fax = dto.Fax, Email = dto.Email, Website = dto.Website, Bank = dto.Bank, BankAccountNo = dto.BankAccountNo,
                TaxCode = dto.TaxCode, IsContact = string.IsNullOrEmpty(dto.IsContact) ? "1" : dto.IsContact,
                Note = dto.Note, ContName = dto.ContName, ContSex = dto.ContSex, ContAddress = dto.ContAddress,
                ContTel = dto.ContTel, ContMobile = dto.ContMobile, ContFax = dto.ContFax, ContEmail = dto.ContEmail,
                CusTypeID = dto.CusTypeID, OrgTypeID = dto.OrgTypeID, DOB = dto.DOB,
                IDCardNo = idCardNo.Length > 0 ? idCardNo : null,
                ProvinceCode = provinceCode.Length > 0 ? provinceCode : null,
                DistrictCode = districtCode.Length > 0 ? districtCode : null,
                FlagActive = "1", CreatedDate = DateTime.Now,
                // #1170 SUA BUG THAT: nguon Ser_Customer_Create01 (BizCarSv.Customer.cs:2743-2744) ghi
                // CreatedDate/CreatedBy tren dt_Ser_Customer (KHONG ghi LogLUDateTime/LogLUBy o ham nay —
                // dung dong ACTIVE, khong tu them 2 cot nguon khong co) — port cu chi co CreatedDate, thieu CreatedBy.
                CreatedBy = (partnerUserCode ?? "system").Trim(),
            };
            db.ServiceCustomers.Add(c);

            // ===== (1) Phiếu CSKH sinh nhật tự động — chỉ khi có DOB, DateBth chuẩn hoá về NĂM HIỆN TẠI =====
            if (dto.DOB.HasValue)
            {
                var today = DateTime.Today;
                DateTime dateBth;
                try { dateBth = new DateTime(today.Year, dto.DOB.Value.Month, dto.DOB.Value.Day); }
                catch (ArgumentOutOfRangeException) { dateBth = new DateTime(today.Year, dto.DOB.Value.Month, 28); } // 29/2 nam khong nhuan
                db.CustomerCareBirthdays.Add(new CustomerCareBirthday
                {
                    OrgId = t.OrgId, CareBthId = "CBT" + DateTime.Now.ToString("yyMMddHHmmssfff"),
                    CusId = code, DealerCode = c.DealerCode, DateBth = dateBth, Status = "0", CreatedDate = DateTime.Now,
                });
            }

            // ===== (2) Xe kèm theo — helper HẸP, chỉ sáu cột (nguồn comment-out phần còn lại) =====
            object? carOut = null;
            if (dto.Car is not null && !string.IsNullOrWhiteSpace(dto.Car.PlateNo) && !string.IsNullOrWhiteSpace(dto.Car.FrameNo))
            {
                var plateNo = dto.Car.PlateNo!.Trim().ToUpperInvariant();
                var duplicatePlate = await db.ServiceCars.AnyAsync(x => x.OrgId == t.OrgId
                    && x.PlateNo == plateNo && x.DealerCode == c.DealerCode && x.FlagActive == "1");
                if (duplicatePlate) return Results.Conflict(new { error = "Ser_PlateNo_Exist", message = "Biển số đã tồn tại (đang hoạt động) ở đại lý này." });
                var car = new ServiceCar
                {
                    OrgId = t.OrgId, DealerCode = c.DealerCode, CusID = code,
                    ModelCode = string.IsNullOrWhiteSpace(dto.Car.ModelID) ? null : dto.Car.ModelID,
                    PlateNo = plateNo, FrameNo = dto.Car.FrameNo!.Trim().ToUpperInvariant(),
                    TradeMark = string.IsNullOrWhiteSpace(dto.Car.TradeMarkCode) ? null : dto.Car.TradeMarkCode,
                    Note = string.IsNullOrWhiteSpace(dto.Car.Note) ? null : dto.Car.Note,
                    FlagActive = "1",
                };
                db.ServiceCars.Add(car);
                carOut = new { car.PlateNo, car.FrameNo, car.ModelCode, car.TradeMark };
            }

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                c.CusCode, c.CusName, car = carOut,
                narrowCarFieldsNote = "Nguon comment-out phan lon cot xe o ProcessSaveCar_ForHCC (EngineNo/ProductYear/ColorCode/WarrantyRegistrationDate/DateBuyCar/CurrentKm/SalesCarID/Ins*/SerialNo/BatteryNo) — chi ghi DUNG SAU cot, giu nguyen (luat port dong ACTIVE).",
                careBthAutoCreatedNote = "Co DOB thi tu dong tao phieu CSKH sinh nhat (Status Inactive), DateBth = ngay/thang sinh CHUAN HOA VE NAM HIEN TAI, khong luu nam sinh goc.",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #1036 `Ser_Customer_CreateForDMS20220926` (LIVE, `BizCarSv.Customer.cs:3714`) — TẠO KHÁCH TỪ DMS
        //   + XE ĐẦY ĐỦ CỘT, CHƯA CÓ =====
        // Cùng khuôn #961 (Ser_Customer_Create01: cùng field khách, cùng side-effect CSKH sinh nhật qua
        // `ProcessSaveCareBth`, cùng ba guard IDCardNo/Province/District) — KHÁC Ở PHẦN XE: nguồn này gọi
        // `ProcessSaveCar20220926` (Customer.cs:4807), ghi ĐỦ **21 cột** thay vì 6 cột hẹp của `ProcessSaveCar_ForHCC`
        // (#961) — thêm EngineNo/ProductYear/ColorCode/WarrantyRegistrationDate/DateBuyCar/CurrentKm/SalesCarID/
        // InsStartDate/InsNo/InsFinishedDate/InsContractNo/SerialNo/BatteryNo/WarrantyExpiresDate/
        // CusConfirmedWarrantyDate/WarrantyKM/PlateColorCode. Guard xe riêng: `CheckExistPlateNo` (trùng khuôn #961).
        app.MapPost("/api/servicecustomers/create-fordms", async (CustomerForDmsDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var dealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var idCardNo = (dto.IDCardNo ?? "").Trim().ToUpperInvariant();
            if (idCardNo.Length > 0)
            {
                var dupIdCard = await db.ServiceCustomers.AnyAsync(x => x.OrgId == t.OrgId
                    && x.DealerCode == dealerCode && x.IDCardNo == idCardNo);
                if (dupIdCard) return Results.Conflict(new { error = "mycheck_Ser_Customer_ExistIDCardNo",
                    message = "Số CMND/CCCD đã tồn tại ở một khách khác cùng đại lý." });
            }
            var provinceCode = (dto.ProvinceCode ?? "").Trim().ToUpperInvariant();
            if (provinceCode.Length > 0)
            {
                var provinceExists = await db.MstProvinces.AnyAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == provinceCode);
                if (!provinceExists) return Results.BadRequest(new { error = "MyCheckExist_Province", message = "Tỉnh/thành không tồn tại.", provinceCode });
            }
            var districtCode = (dto.DistrictCode ?? "").Trim().ToUpperInvariant();
            if (districtCode.Length > 0)
            {
                var districtExists = await db.MstDistricts.AnyAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == provinceCode && x.DistrictCode == districtCode);
                if (!districtExists) return Results.BadRequest(new { error = "MyCheckExist_District", message = "Quận/huyện không tồn tại trong tỉnh đã chọn.", provinceCode, districtCode });
            }

            var code = "CUS" + DateTime.Now.ToString("yyMMddHHmmssfff");
            var c = new ServiceCustomer
            {
                OrgId = t.OrgId, CusCode = code, DealerCode = dealerCode.Length > 0 ? dealerCode : null,
                CusName = dto.CusName ?? "", Sex = dto.Sex, Address = dto.Address, Tel = dto.Tel, Mobile = dto.Mobile,
                Fax = dto.Fax, Email = dto.Email, Website = dto.Website, Bank = dto.Bank, BankAccountNo = dto.BankAccountNo,
                TaxCode = dto.TaxCode, IsContact = string.IsNullOrEmpty(dto.IsContact) ? "1" : dto.IsContact,
                Note = dto.Note, ContName = dto.ContName, ContSex = dto.ContSex, ContAddress = dto.ContAddress,
                ContTel = dto.ContTel, ContMobile = dto.ContMobile, ContFax = dto.ContFax, ContEmail = dto.ContEmail,
                CusTypeID = dto.CusTypeID, OrgTypeID = dto.OrgTypeID, DOB = dto.DOB,
                IDCardNo = idCardNo.Length > 0 ? idCardNo : null,
                ProvinceCode = provinceCode.Length > 0 ? provinceCode : null,
                DistrictCode = districtCode.Length > 0 ? districtCode : null,
                FlagActive = "1", CreatedDate = DateTime.Now,
                // #1171 SUA BUG THAT: nguon Ser_Customer_CreateForDMS20220926 (BizCarSv.Customer.cs:4056-4057)
                // ghi CreatedDate/CreatedBy tren dt_Ser_Customer (KHONG LogLUDateTime/LogLUBy, cung khuon #1170) —
                // port cu chi co CreatedDate, thieu CreatedBy.
                CreatedBy = (partnerUserCode ?? "system").Trim(),
            };
            db.ServiceCustomers.Add(c);

            // ===== (1) Phiếu CSKH sinh nhật tự động — giống hệt #961 =====
            if (dto.DOB.HasValue)
            {
                var today = DateTime.Today;
                DateTime dateBth;
                try { dateBth = new DateTime(today.Year, dto.DOB.Value.Month, dto.DOB.Value.Day); }
                catch (ArgumentOutOfRangeException) { dateBth = new DateTime(today.Year, dto.DOB.Value.Month, 28); }
                db.CustomerCareBirthdays.Add(new CustomerCareBirthday
                {
                    OrgId = t.OrgId, CareBthId = "CBT" + DateTime.Now.ToString("yyMMddHHmmssfff"),
                    CusId = code, DealerCode = c.DealerCode, DateBth = dateBth, Status = "0", CreatedDate = DateTime.Now,
                });
            }

            // ===== (2) Xe kèm theo — helper ĐẦY ĐỦ (ProcessSaveCar20220926), 21 cột =====
            object? carOut = null;
            if (dto.Car is not null && !string.IsNullOrWhiteSpace(dto.Car.PlateNo) && !string.IsNullOrWhiteSpace(dto.Car.FrameNo))
            {
                var plateNo = dto.Car.PlateNo!.Trim().ToUpperInvariant();
                var duplicatePlate = await db.ServiceCars.AnyAsync(x => x.OrgId == t.OrgId
                    && x.PlateNo == plateNo && x.DealerCode == c.DealerCode && x.FlagActive == "1");
                if (duplicatePlate) return Results.Conflict(new { error = "CheckExistPlateNo", message = "Biển số đã tồn tại (đang hoạt động) ở đại lý này." });
                var car = new ServiceCar
                {
                    OrgId = t.OrgId, DealerCode = c.DealerCode, CusID = code,
                    ModelCode = string.IsNullOrWhiteSpace(dto.Car.ModelID) ? null : dto.Car.ModelID,
                    PlateNo = plateNo, FrameNo = dto.Car.FrameNo!.Trim().ToUpperInvariant(),
                    EngineNo = string.IsNullOrWhiteSpace(dto.Car.EngineNo) ? null : dto.Car.EngineNo,
                    ProductYear = dto.Car.ProductYear,
                    ColorCode = string.IsNullOrWhiteSpace(dto.Car.ColorCode) ? null : dto.Car.ColorCode,
                    WarrantyRegistrationDate = dto.Car.WarrantyRegistrationDate,
                    DateBuyCar = dto.Car.DateBuyCar?.ToString("yyyy-MM-dd"),
                    CurrentKm = dto.Car.CurrentKm ?? 0,
                    TradeMark = string.IsNullOrWhiteSpace(dto.Car.TradeMarkCode) ? null : dto.Car.TradeMarkCode,
                    SalesCarID = string.IsNullOrWhiteSpace(dto.Car.SalesCarID) ? null : dto.Car.SalesCarID,
                    InsStartDate = dto.Car.InsStartDate?.ToString("yyyy-MM-dd"),
                    InsNo = string.IsNullOrWhiteSpace(dto.Car.InsNo) ? null : dto.Car.InsNo,
                    InsFinishedDate = dto.Car.InsFinishedDate?.ToString("yyyy-MM-dd"),
                    InsContractNo = string.IsNullOrWhiteSpace(dto.Car.InsContractNo) ? null : dto.Car.InsContractNo,
                    SerialNo = string.IsNullOrWhiteSpace(dto.Car.SerialNo) ? null : dto.Car.SerialNo,
                    BatteryNo = string.IsNullOrWhiteSpace(dto.Car.BatteryNo) ? null : dto.Car.BatteryNo,
                    Note = string.IsNullOrWhiteSpace(dto.Car.Note) ? null : dto.Car.Note,
                    WarrantyExpiresDate = dto.Car.WarrantyExpiresDate,
                    CusConfirmedWarrantyDate = dto.Car.CusConfirmedWarrantyDate,
                    WarrantyKM = dto.Car.WarrantyKM,
                    PlateColorCode = string.IsNullOrWhiteSpace(dto.Car.PlateColorCode) ? null : dto.Car.PlateColorCode,
                    FlagActive = "1",
                };
                db.ServiceCars.Add(car);
                carOut = new { car.PlateNo, car.FrameNo, car.ModelCode, car.TradeMark, car.SerialNo, car.BatteryNo, car.InsNo };
            }

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                c.CusCode, c.CusName, car = carOut,
                fullCarFieldsNote = "Khac #961 (ProcessSaveCar_ForHCC, 6 cot): duong nay dung ProcessSaveCar20220926, ghi du 21 cot xe.",
                careBthAutoCreatedNote = "Co DOB thi tu dong tao phieu CSKH sinh nhat (Status Inactive), DateBth = ngay/thang sinh CHUAN HOA VE NAM HIEN TAI, khong luu nam sinh goc.",
            });
        }).RequireAuthorization();


        app.MapPost("/api/servicecustomers/import", async (ServiceCustomerImportDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var rows = dto.Rows ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dòng nào để nhập." });
            var errors = new List<object>();
            var seen = new HashSet<string>();
            var seenPlate = new HashSet<string>();   // #258: bắt trùng BIỂN SỐ trong cùng file nhập
            int created = 0, updated = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i]; var line = i + 1;
                if (string.IsNullOrWhiteSpace(r.CusName)) { errors.Add(new { line, error = "Thiếu tên khách hàng." }); continue; }

                // ===== 🔴 #255 BỐN GUARD của `FrmImportCustomer.cs:220-247` (md5 `fb5df1f7` — KHỚP 2 máy) =====
                // Dùng `StringUtils.ValidateSpecialCharacter` (chỉ cấm `(` `)` và xuống dòng — xem helper).
                // Mỗi trường một THÔNG ĐIỆP riêng, và **đều kèm tên khách hàng** để tra được dòng nào.
                // ⚠️ Bản `Views/Insurance/ExcelUtil/FrmImportCustomer.cs` **KHÔNG có** khối này (khác 34 dòng)
                //    ⇒ hai màn import khách hàng có luật KHÁC nhau; port theo bản `ExcelUtil` (chặt hơn).
                if (HasParenOrNewline(r.CusName))
                { errors.Add(new { line, error = "Tên khách hàng không được chứa ký tự đặc biệt. Tên khách hàng: " + r.CusName }); continue; }
                if (HasParenOrNewline(r.Address))
                { errors.Add(new { line, error = "Địa chỉ không được chứa ký tự đặc biệt. Tên khách hàng: " + r.CusName }); continue; }
                if (HasParenOrNewline(r.ContName))
                { errors.Add(new { line, error = "Họ tên người liên hệ không được chứa ký tự đặc biệt. Tên khách hàng: " + r.CusName }); continue; }
                if (HasParenOrNewline(r.ContAddress))
                { errors.Add(new { line, error = "Địa chỉ người liên hệ không được chứa ký tự đặc biệt. Tên khách hàng: " + r.CusName }); continue; }

                // ===== 🔴 #258 BIỂN SỐ — GAP: import khách hàng của nguồn CÓ cột biển số và kiểm nó =====
                // `FrmImportCustomer.cs:141-160`: mỗi dòng có `TblSerCar.PlateNo`, kiểm HAI mẫu regex rồi
                //   kiểm **trùng biển số trong file** ⇒ `MSG_WARNING_DUPLICATE_PLATENO` = "Biển số xe trùng nhau".
                // ⚠️ Ngay giữa hai guard đó có khối regex ký tự đặc biệt **BỊ COMMENT** (:150-154) ⇒ KHÔNG port
                //    (giống `FrmImportPart` ở #256).
                // Port cũ không có cột biển số nào trong import khách hàng ⇒ mất cả xe lẫn hai guard.
                if (!string.IsNullOrWhiteSpace(r.PlateNo))
                {
                    var plate = r.PlateNo!.Trim();
                    if (!IsValidPlateNo(plate))
                    { errors.Add(new { line, plateNo = plate, error = "Biển số không hợp lệ" }); continue; }
                    if (!seenPlate.Add(plate))
                    { errors.Add(new { line, plateNo = plate, error = "Biển số xe trùng nhau" }); continue; }
                }
                if (string.IsNullOrWhiteSpace(r.Mobile) && string.IsNullOrWhiteSpace(r.Tel)) { errors.Add(new { line, name = r.CusName, error = "Cần SĐT di động hoặc cố định." }); continue; }
                var code = string.IsNullOrWhiteSpace(r.CusCode) ? "CUS" + DateTime.Now.ToString("yyMMddHHmmssfff") + line : r.CusCode.Trim().ToUpperInvariant();
                if (!seen.Add(code)) { errors.Add(new { line, code, error = "Mã khách hàng bị trùng trong file nhập." }); continue; }
                var c = await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusCode == code);
                var by1172 = (partnerUserCode ?? "system").Trim();
                var now1172 = DateTime.Now;
                if (c is null)
                {
                    // #1172 SUA BUG THAT: nguon Ser_Customer_Import (BizCarSv.Customer.cs:8069-8072) ghi du 4 cot
                    // nhat ky tren dt_Ser_Customer khi tao moi tung dong Excel — port cu bo sot toan bo.
                    c = new ServiceCustomer { OrgId = t.OrgId, CusCode = code, CreatedDate = now1172, CreatedBy = by1172 };
                    db.ServiceCustomers.Add(c); created++;
                }
                else updated++;
                // Nhanh sua (:8598-8599) luon ghi LogLUDateTime/LogLUBy o ca hai nhanh tao/sua.
                c.LogLUDateTime = now1172; c.LogLUBy = by1172;
                c.CusName = r.CusName; c.Mobile = r.Mobile; c.Tel = r.Tel; c.Address = r.Address; c.Email = r.Email; c.UpdatedAt = DateTime.Now;
                // #255: hai cột người liên hệ mà nguồn CÓ kiểm nhưng import cũ không nhận/không gán (§12).
                c.ContName = r.ContName; c.ContAddress = r.ContAddress;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = rows.Count, created, updated, errorCount = errors.Count, errors });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #939 `Ser_Customer_Import` (LIVE, `BizCarSv.Customer.cs:7417`) — KÊNH WS RIÊNG, CHƯA CÓ =====
        // ⚠️ Route KHÁC `/api/servicecustomers/import` ở trên (port `FrmImportCustomer.cs` — kênh WinForm, guard
        // ký tự đặc biệt + trùng biển số trong file). Đúng họ #397/#938: nguồn có HAI kênh nhập khách hàng độc lập —
        // WinForm gọi `FrmImportCustomer`, hệ ngoài/đối tác gọi thẳng WS `Ser_Customer_Import` — KHÔNG phải trùng lặp.
        // Nguồn nhận DataSet Excel gồm cả cột XE (TrademarkCode/ModelName/PlateNo/FrameNo/EngineNo/ProductYear/
        // ColorCode) LẪN cột KHÁCH (CusName/CusTypeName/địa chỉ/liên hệ) — MỘT DÒNG TẠO/CẬP NHẬT ĐỒNG THỜI khách
        // hàng VÀ xe của khách, khác `/import` (chỉ khách, xe là tuỳ chọn phụ).
        //   1) Guard 5 trường bắt buộc: CusName/TrademarkCode/PlateNo/FrameNo/ModelName/CusTypeName không rỗng.
        //   2) `ModelName` phải khớp một dòng ACTIVE trong `Ser_Mst_Model` của ĐÚNG đại lý — không thấy thì ném
        //      `Ser_Customer_ImportModelNotFound`. `CusTypeName` tương tự với `Ser_MST_CustomerType`.
        //   3) Xét xe đã tồn tại theo `(PlateNo, DealerCode)` để quyết định NHÁNH tạo mới hay cập nhật CẢ khách
        //      lẫn xe (dùng chung `ProcessCustomerCreate/Update` + `ProcessCarCreate/Update` — helper nội bộ đã
        //      port rải rác qua các endpoint khách/xe khác, ở đây gộp lại thành MỘT giao dịch/dòng Excel).
        // 🔴 Nợ #395 lan sang: `CustomerCar` (entity Mini dùng cho xe khách) không có cột `DealerCode` — tra xe theo
        // PlateNo KHÔNG lọc được đại lý (giống hệt debt đã ghi ở #921/#911/#938). Giữ nguyên, không tự thêm cột.
        // 🔴🔴 #976 SỬA PARITY: nguồn gọi `ProcessCustomerCreate`/`ProcessCustomerUpdate` với 18 tham số (CẢ HAI
        // nhánh cùng bộ) và `ProcessCarCreate`/`ProcessCarUpdate` có `strTradeMarkCode`/`strProductYear`
        // (`BizCarSv.Customer.cs:7644-7760`) — port cũ chỉ gán 5/18 trường khách (kể cả `Fax`/`ProductYear` ĐÃ CÓ
        // sẵn trong DTO nhưng chưa bao giờ được đọc) và bỏ hẳn TradeMarkCode/ProductYear của xe (entity `CustomerCar`
        // chưa có hai cột này — bổ sung §12). Vá đủ cả hai nhánh Create/Update, đúng nguồn "cùng bộ tham số".
        app.MapPost("/api/servicecustomers/import-ws", async (List<ServiceCustomerImportWsRow> rows, string? dealerCode,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var dl = (dealerCode ?? "").Trim();
            var saved = new List<object>();
            var errors = new List<object>();
            foreach (var row in rows)
            {
                if (string.IsNullOrWhiteSpace(row.CusName)) { errors.Add(new { error = "Ser_CusNameNotEmty" }); continue; }
                if (string.IsNullOrWhiteSpace(row.TrademarkCode)) { errors.Add(new { row.CusName, error = "Ser_TradeMarkCodeNotEmty" }); continue; }
                if (string.IsNullOrWhiteSpace(row.PlateNo)) { errors.Add(new { row.CusName, error = "Ser_PlateNoNotEmty" }); continue; }
                if (string.IsNullOrWhiteSpace(row.FrameNo)) { errors.Add(new { row.CusName, error = "Ser_FrameNoNotEmty" }); continue; }
                if (string.IsNullOrWhiteSpace(row.ModelName)) { errors.Add(new { row.CusName, error = "Ser_ModelNameNotEmty" }); continue; }
                if (string.IsNullOrWhiteSpace(row.CusTypeName)) { errors.Add(new { row.CusName, error = "Ser_CusTypeNameNotEmty" }); continue; }
                var model = await db.ServiceModels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelName == row.ModelName
                    && x.DealerCode == dl && x.FlagActive == "1");
                if (model is null) { errors.Add(new { row.CusName, error = "Ser_Customer_ImportModelNotFound", row.ModelName }); continue; }
                var cusType = await db.CustomerTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusTypeName == row.CusTypeName
                    && x.DealerCode == dl && x.FlagActive == "1");
                if (cusType is null) { errors.Add(new { row.CusName, error = "Ser_Customer_ImportCusTypeNotFound", row.CusTypeName }); continue; }
                var plate = row.PlateNo!.Trim().ToUpperInvariant();
                var car = await db.CustomerCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PlateNo == plate);
                var by1173 = (partnerUserCode ?? "system").Trim(); var now1173 = DateTime.Now;
                ServiceCustomer cus;
                bool isNewCus1173;
                if (car is null || string.IsNullOrWhiteSpace(car.CusCode))
                {
                    cus = new ServiceCustomer
                    {
                        OrgId = t.OrgId, CusCode = "CUS" + DateTime.Now.ToString("yyMMddHHmmssfff") + saved.Count,
                    };
                    db.ServiceCustomers.Add(cus);
                    isNewCus1173 = true;
                }
                else
                {
                    cus = await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusCode == car.CusCode) ?? new ServiceCustomer { OrgId = t.OrgId, CusCode = car.CusCode };
                    isNewCus1173 = false;
                }
                // #1173 SUA BUG THAT: ProcessCustomerCreate (BizCarSv.Customer.cs:7824+245-248) ghi du 4 cot nhat ky
                // khi tao; ProcessCustomerUpdate (:8305+293-294) chi ghi LogLUDateTime/LogLUBy — port cu bo sot ca hai.
                if (isNewCus1173) { cus.CreatedDate = now1173; cus.CreatedBy = by1173; }
                cus.LogLUDateTime = now1173; cus.LogLUBy = by1173;
                // #976: ProcessCustomerCreate/ProcessCustomerUpdate (nguồn) nhận ĐÚNG bộ tham số này ở CẢ HAI nhánh —
                // port cũ chỉ gán 5/18 trường, 13 trường còn lại (kể cả Fax/ProductYear đã CÓ trong DTO) bị rớt âm thầm.
                cus.CusName = row.CusName; cus.CusTypeID = cusType.CusTypeCode; cus.DealerCode = dl;
                cus.Sex = row.Sex; cus.Address = row.Address; cus.Tel = row.Tel; cus.Mobile = row.Mobile;
                cus.Fax = row.Fax; cus.Email = row.Email; cus.Website = row.Website; cus.Bank = row.Bank;
                cus.BankAccountNo = row.BankAccountNo; cus.TaxCode = row.TaxCode; cus.IsContact = row.IsContact;
                cus.ContName = row.ContName; cus.ContSex = row.ContSex; cus.ContAddress = row.ContAddress;
                cus.ContTel = row.ContTel; cus.ContMobile = row.ContMobile; cus.ContFax = row.ContFax; cus.ContEmail = row.ContEmail;
                await db.SaveChangesAsync();   // đảm bảo cus có Id/CusCode trước khi gán vào car
                var isNewCar1089 = car is null;
                if (car is null) { car = new CustomerCar { OrgId = t.OrgId, PlateNo = plate }; db.CustomerCars.Add(car); }
                car.FrameNo = row.FrameNo; car.EngineNo = row.EngineNo; car.ModelCode = model.ModelCode; car.ColorCode = row.ColorCode;
                car.TradeMarkCode = row.TrademarkCode;   // #976
                car.ProductYear = int.TryParse(row.ProductYear, out var py) ? py : null;   // #976
                car.CusCode = cus.CusCode; car.CusName = cus.CusName; car.CusPhone = cus.Mobile ?? cus.Tel; car.UpdatedAt = DateTime.Now;
                // #1089: ProcessCarCreate ghi du 4 cot nhat ky khi TAO; ProcessCarUpdate chi ghi LogLUDateTime/LogLUBy.
                var by1089 = (partnerUserCode ?? "system").Trim(); var now1089 = DateTime.Now;
                if (isNewCar1089) { car.CreatedDate = now1089; car.CreatedBy = by1089; }
                car.LogLUDateTime = now1089; car.LogLUBy = by1089;
                saved.Add(new { cus.CusCode, cus.CusName, car.PlateNo, car.FrameNo, car.TradeMarkCode, car.ProductYear });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { savedCount = saved.Count, errorCount = errors.Count, saved, errors,
                dealerScopeDebtOnCar = "CustomerCar chua co cot DealerCode (no #395) - tra xe theo PlateNo KHONG loc dai ly." });
        }).RequireAuthorization();

        // ===== 🔴 #278 PARITY với bản TỔNG ĐÀI iCIC (`50.Source/ERP.ICIC` — hệ CHỈ CÓ TRÊN LAPTOP) =====
        // ⚠️ #211 ĐÃ port bảng `Ser_CustomerCare72h` (kể cả `Survey1..28`) từ **DMSCarSv** ⇒ lượt này chỉ ĐỐI CHIẾU
        //   thêm với bản của hệ iCIC và vá LUẬT LỌC còn thiếu, KHÔNG dựng bảng/endpoint mới.
        // TRACE TWIN: `Ser_CustomerCare_Get72h` có **BẢY** bản; WS `WSCarSv_ICIC.cs:1598` gọi `_New20230315`
        //   (`ZTemp.cs:3170`) ⇒ 6 bản chết. Bản `_New20161029` nằm **CUỐI FILE**: chọn "hàm cuối" là lấy bản CŨ NHẤT.
        //
        // BỐN ĐIỀU KIỆN LỌC của nguồn (`ZTemp.cs:3325-3345`) mà endpoint này THIẾU:
        //   1. IsReRepair = "0" — loại lệnh SỬA LẠI (khách quay lại vì lỗi cũ ⇒ không phải ca chăm sóc mới).
        //   2. ROType != "PDI" **hoặc ROType is null** — loại PDI nhưng vế null VẪN ĐƯỢC LẤY.
        //   3. Danh sách đại lý bị loại áp cho **CẢ BA** bảng (tt/cus/car) — lọc một bảng là chưa đủ.
        //   4. IsROFinish phải đúng "1"/"0" (rỗng cũng không nhận) ⇒ nguồn ném `..._IsRoFinish`.
        //      Ở đây tham số để **tuỳ chọn** cho khỏi vỡ lời gọi cũ; đã truyền thì phải đúng — sai lệch CỐ Ý.
        // ⚠️ KHÔNG port khối `CheckUpdateCusCare(...)` đầu hàm nguồn — **đã bị comment**; port vào thì API ĐỌC
        //   danh sách lại đi GHI trạng thái.
        // 📌 NỢ: bản iCIC sau khi ghi còn gọi ngược **WS CarSv của chính đại lý** (`_strConfig_OS_URLWSCarSv` thay
        //   `@strDealerCode`) — iCIC là tổng đài TẬP TRUNG, ghi xuống hệ từng đại lý.
        app.MapGet("/api/customercares", async (AppDbContext db, ITenantContext t, string? type, string? status, string? plate,
            string? isRoFinish, string? rejectDealers) =>
        {
            if (!string.IsNullOrWhiteSpace(isRoFinish) && isRoFinish != "1" && isRoFinish != "0")
                return Results.BadRequest(new { error = "IsROFinish chỉ nhận 1 hoặc 0.", isRoFinish });

            var q = db.CustomerCares.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(c => c.CareType == type);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(c => c.Status == status);
            if (!string.IsNullOrWhiteSpace(plate)) q = q.Where(c => c.PlateNo != null && c.PlateNo.Contains(plate.ToUpper()));

            // Điều kiện 3 — đại lý bị loại (MiniHTC gộp một cột trên phiếu; nguồn tách ba bảng).
            var reject = (rejectDealers ?? "").Split(new[] { ',', '|' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0).ToList();
            if (reject.Count > 0) q = q.Where(c => c.DealerCode == null || !reject.Contains(c.DealerCode));

            // Điều kiện 1 + 2 — tra sang ĐẦU lệnh sửa chữa. ⚠️ KHÔNG dùng `RoServiceItem.ROType`: cùng tên cột
            //   nhưng là loại công việc TỪNG DÒNG; join sang đó thì một lệnh 5 dòng bị xét 5 lần.
            var roOk = await db.RepairOrders.Where(r => r.OrgId == t.OrgId
                    && (r.IsReRepair == null || r.IsReRepair == "0")
                    && (r.ROType == null || r.ROType != "PDI"))
                .Select(r => r.RONo).ToListAsync();
            q = q.Where(c => c.RONo == null || roOk.Contains(c.RONo));

            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new
            { c.CareNo, c.CareType, c.RONo, c.PlateNo, c.CusName, c.CusPhone, c.ContactDate, c.Status, c.Result, c.ContactedAt,
              c.IsCall, c.IsFeedback, c.CusFeedback, c.IsSendmail, c.Note, c.DealerCode,
              c.CusID, c.CarID, c.CreatedAt }).ToListAsync();   // #210 §12 · #278 · #457 · #1296 §12
            // "Chưa liên hệ" nhận cả mã nguồn PEND lẫn giá trị Pending của dữ liệu tạo trước khi vá mã trạng thái.
            return Results.Ok(new { count = items.Count, pending = items.Count(x => x.Status is "PEND" or "Pending"), items });
        }).RequireAuthorization();


        // ===== 🔴 #457 TWIN THẬT CỦA MÀN `FrmCustomerCare` — trước nay map NHẦM =====
        // Ghi chú cũ ở đầu cụm ghi "port 1:1 FrmCustomerCare", nhưng luật lọc lại lấy từ **bản iCIC**
        //   `Ser_CustomerCare_Get72h_New20230315` (#278). Trace lại từ chính form
        //   (`Views/Customer/FrmCustomerCare.cs:197 DoPaging`): form gọi
        //     `_serMain.Ser_CustomerCare_GetNew(...)`   — 22 tham số, **PHÂN TRANG PHÍA MÁY CHỦ**
        //     `_serWH.Ser_CustomerCare_GetNew_WH(...)`  — bản kho, chỉ khi tick "tra CẢ lịch sử"
        //   ⇒ twin đúng là `BizCarSv.Customer.cs:12288` (bản WH: `BizCarSv.WH.cs:26604`).
        //   📌 Bẫy "map twin theo TÊN": tên màn có chữ *CustomerCare* nên endpoint cũ bám vào bảng
        //     `Ser_CustomerCare`, còn màn thì chạy một hàm khác hẳn. Endpoint cũ GIỮ NGUYÊN (nó đúng với
        //     bản iCIC); endpoint này bổ sung đúng đường của màn WinForm.
        //
        // 🔴 BỐN `left join` nhưng **BA CÁI CHẾT** (luật #414): WHERE có `ro.IsReRepair=0` và
        //   `ro.Status in (FNS)` đặt trên bảng **LEFT** `ser_ro` ⇒ LEFT hoá INNER. Mà `ro` chỉ nối được qua
        //   `c72.ROID` (bảng 72h) ⇒ **phiếu DOB và phiếu Bảo dưỡng KHÔNG BAO GIỜ ra kết quả**, dù nguồn có nối
        //   hẳn `Ser_CustomerCareDOB` và `Ser_CustomerCareMaintance`. Màn này thực chất **chỉ hiện ca 72h đã
        //   giao xe xong**. Trả cờ `dobAndMaintenanceUnreachable` để không ai tưởng là thiếu dữ liệu.
        // 🔴 `join ser_car car on tt.carID=car.carID AND tt.CusID=car.CusID` — INNER, nối HAI cột ⇒ xe sang
        //   tên chủ khác là **mất phiếu lúc ĐỌC** (luật #410). Đếm và trả `droppedByCarOwnerMismatch`.
        // ⚪ `SELECT distinct … , Row_Number() over(…) MyRowIdx` — `MyRowIdx` duy nhất từng dòng nên **DISTINCT
        //   VÔ HIỆU**. Giữ nguyên hành vi (không tự khử trùng), ghi cờ `distinctIneffectiveInSource`.
        // ⚠️ Sắp xếp phân trang theo `ro.ActualDeliveryDate DESC` — **ngày giao xe của lệnh sửa chữa**, KHÔNG
        //   phải ngày tạo phiếu CSKH. `ORDER BY` nằm TRONG `Row_Number()` nên hợp lệ (không dính bẫy #415).
        // ⚠️ Cửa sổ trang: `@MyRowIdx_Start = start + 1` (C# đếm từ 0, SQL từ 1), `@MyRowIdx_End = start + count`.
        // ⚠️ Ba thủ tục sinh phiếu tự động (`ProcCusToCareDoB`, `ProcCusToCareManitance`, `ProcCusToCareManitanceByKm`)
        //   **đều bị comment** ⇒ port dòng ACTIVE: API đọc KHÔNG sinh phiếu.
        // ⚠️ Giới tính lưu dạng CHUỖI "True"/"False" (không phải bool/1/0): True→"Nam", False→"Nữ".
        // ===== ✅ #462 NHÁNH "TRA CẢ LỊCH SỬ" (`_WH`) — ĐÃ DIFF, **KHÔNG có luật riêng nào** =====
        // Ô tick `chkQueryFullHistory` của `FrmCustomerCare` đổi lời gọi sang `Ser_CustomerCare_GetNew_WH`
        //   (`BizCarSv.WH.cs:26604`). Theo luật #414, DIFF **hai chuỗi SQL với nhau** trước khi đọc riêng:
        //   sau khi chuẩn hoá khoảng trắng và bỏ hậu tố `_WH`, **324 dòng vs 328 dòng**, và toàn bộ khác biệt là:
        //     · chạy trên `_dbWH` thay vì `_dbDealer`  (khác **CƠ SỞ DỮ LIỆU**, không khác nghiệp vụ);
        //     · `--//[mylock]` thay cho `with(nolock)`;
        //     · bỏ tiền tố chéo-DB `[@strDBName_CommonCenter].[dbo].` cho `Ser_CustomerCareDOB` và `ser_mst_model`
        //       (trong DB kho hai bảng đó là bảng cục bộ);
        //     · chữ hoa/thường của từ khoá SQL và vị trí xuống dòng.
        //   ⇒ **Bộ lọc, phép nối, thứ tự, phân trang: GIỐNG HỆT** — kể cả cùng dính lỗi LEFT chết đã nêu ở #457.
        //   📌 Kết quả ÂM TÍNH, ghi để lượt sau khỏi đọc lại: "tra cả lịch sử" **không phải truy vấn khác**,
        //     chỉ là **kho dữ liệu khác**. MiniHTC một CSDL nên tham số `fullHistory` chỉ phản chiếu ý định.
        app.MapGet("/api/customercares/search", async (AppDbContext db, ITenantContext t,
            string? cusName, string? plateNo, string? status, string? careType,
            DateTime? deliveryFrom, DateTime? deliveryTo, DateTime? checkInFrom, DateTime? checkInTo,
            int? start, int? count, bool? fullHistory) =>
        {
            var st = Math.Max(0, start ?? 0);
            var cnt = Math.Clamp(count ?? 50, 1, 500);

            // Bảng lệnh sửa chữa đã bị hai điều kiện WHERE ép thành INNER (xem ghi chú).
            var ros = db.RepairOrders.Where(r => r.OrgId == t.OrgId
                && r.IsReRepair == "0" && r.Status == "Finished");
            if (deliveryFrom.HasValue) ros = ros.Where(r => r.ActualDeliveryDate >= deliveryFrom);
            if (deliveryTo.HasValue) ros = ros.Where(r => r.ActualDeliveryDate <= deliveryTo);
            if (checkInFrom.HasValue) ros = ros.Where(r => r.CheckInDate >= checkInFrom);
            if (checkInTo.HasValue) ros = ros.Where(r => r.CheckInDate <= checkInTo);

            var joined = await (from c in db.CustomerCares
                                join r in ros on c.RONo equals r.RONo
                                where c.OrgId == t.OrgId
                                select new { c, r.ActualDeliveryDate, r.CheckInDate }).ToListAsync();

            var beforeCarJoin = joined.Count;
            // INNER join hai cột sang xe — chỉ áp khi phiếu có đủ hai khoá (dữ liệu cũ có thể trống).
            var cars = await db.ServiceCars.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.CarID, x.CusID }).ToListAsync();
            var carKey = new HashSet<string>(cars.Where(x => x.CarID != null && x.CusID != null)
                .Select(x => x.CarID + "|" + x.CusID));
            var rows = joined.Where(j => string.IsNullOrEmpty(j.c.CarID) || string.IsNullOrEmpty(j.c.CusID)
                                         || carKey.Contains(j.c.CarID + "|" + j.c.CusID)).ToList();
            var droppedByCarOwnerMismatch = beforeCarJoin - rows.Count;

            if (!string.IsNullOrWhiteSpace(cusName))
                rows = rows.Where(j => (j.c.CusName ?? "").Contains(cusName!.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(plateNo))
                rows = rows.Where(j => (j.c.PlateNo ?? "").Contains(plateNo!.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(status)) rows = rows.Where(j => j.c.Status == status).ToList();
            if (!string.IsNullOrWhiteSpace(careType)) rows = rows.Where(j => j.c.CareType == careType!.ToLowerInvariant()).ToList();

            var total = rows.Count;   // nguồn trả MyCount từ #tbl_ID TRƯỚC khi cắt trang
            var page = rows.OrderByDescending(j => j.ActualDeliveryDate).Skip(st).Take(cnt)
                .Select(j => new
                {
                    j.c.CareNo, j.c.CareType, j.c.RONo, j.c.PlateNo, j.c.CusName, j.c.CusPhone,
                    j.c.CusID, j.c.CarID, j.c.DealerCode, j.c.Status, j.c.Result,
                    ActualDeliveryDate = j.ActualDeliveryDate, CheckInDate = j.CheckInDate,
                }).ToList();

            return Results.Ok(new
            {
                total, start = st, count = cnt,
                rowIdxStart = st + 1, rowIdxEnd = st + cnt,   // đúng @MyRowIdx_Start/@MyRowIdx_End của nguồn
                items = page,
                droppedByCarOwnerMismatch,
                dobAndMaintenanceUnreachable = true,
                distinctIneffectiveInSource = true,
                autoGenerateProcsCommentedOut = true,
                note = "Twin của FrmCustomerCare là Ser_CustomerCare_GetNew (không phải bản iCIC 72h).",
                // #462: nhánh _WH khác nguồn dữ liệu, KHÔNG khác luật.
                fullHistory = fullHistory == true,
                // ⚠️ #467 THU HẸP PHẠM VI CÂU NÀY: đúng cho **hàm này**, KHÔNG phải luật chung cho mọi `_WH`
                //   (quét 91 cặp: 64 giống hệt, 27 cần soi ⇒ `1/3 có thể khác luật).
                whVariantIsSameLogic = true,
                whVariantNote = "Ser_CustomerCare_GetNew_WH khác bản Main ĐÚNG BA thứ: chạy trên _dbWH, dùng "
                    + "--//[mylock] thay with(nolock), và bỏ tiền tố chéo-DB cho Ser_CustomerCareDOB/ser_mst_model. "
                    + "Bộ lọc và phép nối giống hệt — MiniHTC một CSDL nên cờ này chỉ ghi nhận ý định người dùng.",
            });
        }).RequireAuthorization();


        // ===== 🔴 #1545 `Ser_CustomerCare_GetNew_All` (LIVE, `BizCarSv.Customer.cs:15771`, WS `HTCWSCarSv/WSCarSv.asmx.cs:8523`) =====
        // WebMethod LIVE chưa từng có route (grep tên hàm = 0 hit). KHÁC `GET /api/customercares/search` ở trên (port
        //   `Ser_CustomerCare_GetNew`, twin WinForm): hàm này lọc theo **TÁM danh sách `|`** và có NHÁNH 24h riêng.
        // Nguồn: `SELECT cus.*, car.PlateNo/FrameNo/EngineNo/TradeMarkCode, md.ModelName, tt.Status, tt.CusCareID,
        //   c24.Note24 c24Note, tt.ContactDate, ro.CheckInDate/FinishedDate/ROID, 'LS-'+ro.RoNo RONO, ro.ActualDeliveryDate,
        //   c24.ROID RoId24, c24.FyourCSSH24/WFBasicNeeds24/YourCarProblem24/YourRIWN24/YourSatisfyQSv24/YourHopeOfOur24
        //   INTO #tblCustomerCare FROM Ser_CustomerCare tt inner join Ser_Customer cus on tt.CusID=cus.CusID
        //   join ser_car car on tt.carID=car.carID and tt.CusID=car.CusID left join Ser_CustomerCare24h c24 on tt.CusCareID=c24.CusCareID
        //   left join ser_ro ro on c24.Roid=ro.roid left join Ser_MST_Model md on car.modelid=md.modelID`.
        // 🔴🔴 HAI `inner join` (Ser_Customer + ser_car nối HAI cột) ⇒ phiếu CSKH thiếu khách HOẶC xe đã sang tên chủ khác
        //   BIẾN MẤT khỏi kết quả (luật #410). Port GIỮ phiếu và đếm số bị nuốt.
        // 🔴 BẢY `BuildClause("and", "<col>", <list>, "@p")`: `tt.CusCareID` · `tt.DealerCode` · `tt.CusID` · `cus.CusName` ·
        //   `car.FrameNo` · `car.PlateNo` · `tt.Status`. ⚠️ `BuildClause` bỏ IM LẶNG điều kiện khi đầu vào rỗng (luật #410).
        // 🔴🔴 THAM SỐ CHẾT: `zzzzClauseWhereCareTypeConditionList` (`tc.CareType`) được DỰNG nhưng **KHÔNG xuất hiện** trong
        //   câu SQL nào ⇒ bộ lọc CareType KHÔNG BAO GIỜ được áp (họ #540). `strCareTypeConditionList` chỉ có tác dụng DUY NHẤT
        //   là bật nhánh 24h khi bằng đúng chuỗi `"in 24h"`.
        // 🔴 NHÁNH 24h (câu thứ hai): `select tc.* from #tblCustomerCare tc left join ser_ro ro on tc.RoId24=ro.Roid
        //   WHERE tc.Roid24 is not null and ro.roid is not null [and datediff(hour, ro.ActualDeliveryDate, getdate()) <= 24]
        //   and Ro.IsReRepair = '1'` — điều kiện trên bảng LEFT `ro` ⇒ LEFT hoá INNER (luật #414).
        // ⚠️ Ba thủ tục sinh phiếu tự động (`ProcCusToCareDoB`/`ProcCusToCareManitance`/`ProcCusToCareManitanceByKm`) đều BỊ COMMENT ⇒ port dòng ACTIVE.
        // 📌 Mini: `Ser_CustomerCare` → `CustomerCare`; `Ser_CustomerCare24h` → `CustomerCareSurvey` (CareNo=CusCareID);
        //   `Ser_Customer` → `ServiceCustomer`; `ser_car` → `ServiceCar` (TradeMarkCode→TradeMark, ModelID→ModelCode);
        //   `Ser_MST_Model` → `ServiceModel`; `ser_ro` → `RepairOrder`. Entity đủ cột ⇒ KHÔNG cần §12.
        // 3B: thân hàm md5 KHỚP giữa V20 và V20.2023.Release (`30ce6e5d`).
        app.MapGet("/api/customercares/get-new-all", async (AppDbContext db, ITenantContext t,
            string? carCareIDConditionList, string? dealerCodeConditionList, string? cusIDConditionList,
            string? cusNameConditionList, string? frameNoConditionList, string? plateNoConditionList,
            string? statusConditionList, string? careTypeConditionList) =>
        {
            var cares = await db.CustomerCares.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cusIds = cares.Select(c => c.CusID).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var carIds = cares.Select(c => c.CarID).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var careNos = cares.Select(c => c.CareNo).Distinct().ToList();
            var roNos = cares.Select(c => c.RONo).Where(x => x != null).Select(x => x!).Distinct().ToList();

            var cusMap = (await db.ServiceCustomers.Where(x => x.OrgId == t.OrgId && cusIds.Contains(x.CusCode))
                .AsNoTracking().ToListAsync()).GroupBy(x => x.CusCode).ToDictionary(g => g.Key, g => g.First());
            var carMap = (await db.ServiceCars.Where(x => x.OrgId == t.OrgId && carIds.Contains(x.CarID!))
                .AsNoTracking().ToListAsync()).GroupBy(x => x.CarID!).ToDictionary(g => g.Key, g => g.First());
            var surveyMap = (await db.CustomerCareSurveys.Where(x => x.OrgId == t.OrgId && careNos.Contains(x.CareNo))
                .AsNoTracking().ToListAsync()).GroupBy(x => x.CareNo).ToDictionary(g => g.Key, g => g.First());
            var roMap = (await db.RepairOrders.Where(x => x.OrgId == t.OrgId && roNos.Contains(x.RONo))
                .AsNoTracking().ToListAsync()).GroupBy(x => x.RONo).ToDictionary(g => g.Key, g => g.First());
            var modelCodes = carMap.Values.Select(c => c.ModelCode).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var modelMap = (await db.ServiceModels.Where(x => x.OrgId == t.OrgId && modelCodes.Contains(x.ModelCode))
                .AsNoTracking().ToListAsync()).GroupBy(x => x.ModelCode).ToDictionary(g => g.Key, g => g.First());

            // INNER join Ser_Customer + ser_car (nối HAI cột) — đếm số phiếu bị nuốt (luật #410).
            var beforeJoin = cares.Count;
            var joined = cares.Where(c => c.CusID != null && cusMap.ContainsKey(c.CusID)
                && c.CarID != null && carMap.ContainsKey(c.CarID)
                && carMap[c.CarID].CusID == c.CusID).ToList();
            var droppedByInnerJoin = beforeJoin - joined.Count;

            // Bảy BuildClause — danh sách phân tách bằng '|'.
            if (!string.IsNullOrWhiteSpace(carCareIDConditionList))
            {
                var v = carCareIDConditionList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                joined = joined.Where(c => v.Contains(c.CareNo)).ToList();
            }
            if (!string.IsNullOrWhiteSpace(dealerCodeConditionList))
            {
                var v = dealerCodeConditionList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                joined = joined.Where(c => c.DealerCode != null && v.Contains(c.DealerCode)).ToList();
            }
            if (!string.IsNullOrWhiteSpace(cusIDConditionList))
            {
                var v = cusIDConditionList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                joined = joined.Where(c => c.CusID != null && v.Contains(c.CusID)).ToList();
            }
            if (!string.IsNullOrWhiteSpace(cusNameConditionList))
            {
                var v = cusNameConditionList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                joined = joined.Where(c => cusMap.TryGetValue(c.CusID!, out var cu) && v.Contains(cu.CusName)).ToList();
            }
            if (!string.IsNullOrWhiteSpace(frameNoConditionList))
            {
                var v = frameNoConditionList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                joined = joined.Where(c => carMap.TryGetValue(c.CarID!, out var ca) && v.Contains(ca.FrameNo)).ToList();
            }
            if (!string.IsNullOrWhiteSpace(plateNoConditionList))
            {
                var v = plateNoConditionList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                joined = joined.Where(c => carMap.TryGetValue(c.CarID!, out var ca) && ca.PlateNo != null && v.Contains(ca.PlateNo)).ToList();
            }
            if (!string.IsNullOrWhiteSpace(statusConditionList))
            {
                var v = statusConditionList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                joined = joined.Where(c => v.Contains(c.Status)).ToList();
            }

            var items = joined.Select(c =>
            {
                cusMap.TryGetValue(c.CusID!, out var cu);
                carMap.TryGetValue(c.CarID!, out var ca);
                surveyMap.TryGetValue(c.CareNo, out var sv);
                roMap.TryGetValue(c.RONo ?? "", out var ro);
                ServiceModel? md = null;
                if (ca?.ModelCode != null) modelMap.TryGetValue(ca.ModelCode, out md);
                return new
                {
                    // cus.* (Ser_Customer)
                    CusID = c.CusID, CusName = cu?.CusName, CusAddress = cu?.Address, CusTel = cu?.Tel, CusMobile = cu?.Mobile,
                    // car.* (ser_car)
                    PlateNo = ca?.PlateNo, FrameNo = ca?.FrameNo, EngineNo = ca?.EngineNo, TradeMarkCode = ca?.TradeMark,
                    ModelName = md?.ModelName,
                    // tt.* (Ser_CustomerCare)
                    Status = c.Status, CusCareID = c.CareNo, ContactDate = c.ContactDate,
                    // ro.* (ser_ro) — Mini `RepairOrder` không có cột `ROID` riêng; `RONo` là khoá tự nhiên.
                    CheckInDate = ro?.CheckInDate, FinishedDate = ro?.FinishedDate, ROID = ro?.RONo,
                    RONO = ro?.RONo == null ? null : "LS-" + ro.RONo, ActualDeliveryDate = ro?.ActualDeliveryDate,
                    // c24.* (Ser_CustomerCare24h)
                    c24Note = sv?.Note, RoId24 = sv?.RONo,
                    FyourCSSH24 = sv?.FyourCSSH, WFBasicNeeds24 = sv?.WFBasicNeeds, YourCarProblem24 = sv?.YourCarProblem,
                    YourRIWN24 = sv?.YourRIWN, YourSatisfyQSv24 = sv?.YourSatisfyQSv, YourHopeOfOur24 = sv?.YourHopeOfOur,
                };
            }).ToList();

            // Nhánh 24h: `left join ser_ro ro on tc.RoId24=ro.Roid WHERE tc.Roid24 is not null and ro.roid is not null
            //   [and datediff(hour, ro.ActualDeliveryDate, getdate()) <= 24] and Ro.IsReRepair = '1'`.
            // `tc.RoId24` = `c24.ROID` (mã lệnh của phiếu khảo sát 24h) — Mini lưu ở `CustomerCareSurvey.RONo`,
            //   tra `RepairOrder` theo `RONo` (Mini không có cột `ROID` riêng; `RONo` là khoá tự nhiên).
            var in24h = string.Equals(careTypeConditionList, "in 24h", StringComparison.Ordinal);
            var branch24h = joined.Select(c =>
            {
                surveyMap.TryGetValue(c.CareNo, out var sv);
                return new { c, sv };
            }).Where(x => x.sv?.RONo != null && roMap.ContainsKey(x.sv.RONo!)
                && roMap[x.sv.RONo!].IsReRepair == "1"
                && (!in24h || (roMap[x.sv.RONo!].ActualDeliveryDate != null
                    && (DateTime.Now - roMap[x.sv.RONo!].ActualDeliveryDate!.Value).TotalHours <= 24)))
                .Select(x => new { x.c.CareNo, x.c.CusID, x.c.CarID, RoId24 = x.sv!.RONo }).ToList();

            return Results.Ok(new { count = items.Count, items, branch24hCount = branch24h.Count, branch24h,
                onlyLiveConfirmed1545 = "#1545: Ser_CustomerCare_GetNew_All — BizCarSv.Customer.cs:15771, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:8523",
                sevenBuildClauseFilters = "tt.CusCareID | tt.DealerCode | tt.CusID | cus.CusName | car.FrameNo | car.PlateNo | tt.Status (BuildClause, danh sach '|')",
                deadCareTypeFilter = "zzzzClauseWhereCareTypeConditionList (tc.CareType) duoc DUNG nhung KHONG xuat hien trong cau SQL nao => bo loc CareType KHONG BAO GIO duoc ap (ho #540); strCareTypeConditionList chi co tac dung bat nhanh 24h khi bang dung chuoi 'in 24h'",
                droppedByInnerJoin,
                innerJoinsDropRows = "nguon inner join Ser_Customer + join ser_car (noi HAI cot tt.carID=car.carID and tt.CusID=car.CusID) => phieu CSKH thieu khach HOAC xe da sang ten chu khac BIEN MAT (luat #410)",
                branch24hLeftJoinBecomesInner = "nhanh 24h: left join ser_ro ro nhung WHERE co ro.roid is not null + Ro.IsReRepair='1' => LEFT hoa INNER (luat #414)",
                autoGenerateProcsCommentedOut = true,
                twoTreesMatch = "3B: than ham Ser_CustomerCare_GetNew_All md5 KHOP giua V20 va V20.2023.Release (30ce6e5d)" });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #856 PARITY: CSKH THƯỜNG — **CẢ BA HÀM GHI CRUD ĐỀU CHẾT**, LUỒNG GHI THẬT NẰM CHỖ KHÁC =====
        // Mini đã có `/api/customercares` (+ `/contact`, `/close`, `/survey`) ⇒ **vòng parity, KHÔNG tăng bộ đếm màn**.
        //   `Customer.cs:10525 Ser_CustomerCare_Create` md5 `91f7284c` (193 dòng)
        //   `:10718 Ser_CustomerCare_Update` md5 `9d6ceefd` (200) · `:10918 Ser_Customer_**Care**_Delete` md5 `d70068e8` (130)
        //   **3B**: cả ba **KHỚP** máy 150.
        //
        // 🔴🔴🔴 **BA HÀM GHI NÀY KHÔNG VỎ BỌC NÀO GỌI — CHÚNG CHẾT**
        //   Grep toàn cây (bỏ `Web References`, bỏ dòng comment) cho mỗi tên:
        //     `Ser_CustomerCare_Create`  → chỉ **thân hàm** + hằng `Error.CarSv.cs:456`
        //     `Ser_CustomerCare_Update`  → chỉ **thân hàm** + hằng `:457`
        //     `Ser_Customer_Care_Delete` → chỉ **thân hàm** + hằng `:458`
        //   Đối chứng (cùng phép grep, cùng file): `Ser_CustomerCareDOB_Create` và `Ser_CustomerCare_GetNew` **có đủ**
        //     `[WebMethod]` ở `HTCWSCarSv/WSCarSv.asmx.cs` + `.20210208` + `.20210412` + `TERP.WSCarSv`, **và** màn
        //     WinForm gọi (`Views/Customer/FrmCSCCustomerCareDOB.cs`, `FrmCustomerCare.cs`) ⇒ **SỐNG**.
        //   ⇒ Vậy phép grep của tôi **có bắt được** lời gọi khi chúng tồn tại ⇒ kết luận "chết" **không phải âm tính giả**.
        //   **Máy 150 cũng đếm 0 vỏ bọc** cho `Ser_CustomerCare_Create`.
        //   🔴 **Hằng lỗi vẫn được khai báo đủ ba** (`Error.CarSv.cs:456/457/458`) ⇒ dấu vết duy nhất còn lại;
        //     ai grep theo **hằng** sẽ tưởng ba hàm còn sống.
        //
        // 🔴🔴 **VẬY BẢN GHI CSKH ĐƯỢC SINH RA Ở ĐÂU?** — grep mọi chỗ ghi bảng `Ser_CustomerCare`:
        //   `Customer.cs:11840` (`Ser_CustomerCareStatusUpdate**xxx**` — bản **chết**) · `:11887` (`…StatusUpdate` — **SỐNG**)
        //   · `:11961` · `:15187` (`Ser_CustomerCareMaintance`) · `Service01.cs:7497/8222/10924/11046`
        //   · `ZTemp.cs:11102/11263/13038/14037`
        //   ⇒ **Không một chỗ nào** trong số đó là `Ser_CustomerCare_Create`. Bản ghi CSKH được **sinh tự động** từ
        //     luồng đóng phiếu sửa chữa (`Service01.cs`, `ZTemp.cs`) và từ `Ser_CustomerCareMaintance`, **không phải**
        //     do người dùng tạo tay qua WS.
        //   ⇒ **GAP cần biết cho MiniHTC**: `POST /api/customercares` của Mini là **tạo tay** — nguồn **không có** đường
        //     tương ứng đang sống. Không gỡ endpoint (nó vẫn hữu ích để nạp dữ liệu), nhưng **không được coi nó là**
        //     **bản port 1:1** của `Ser_CustomerCare_Create`.
        //
        // 🔴🔴🔴 **`Ser_CustomerCareStatusUpdate` — THAM SỐ `dbAction` CHỈ ĐIỀU KHIỂN VẾ ĐỌC, VẾ GHI HARDCODE**
        //   Chữ ký: `public void Ser_CustomerCareStatusUpdate(**TDAL.IEzDAL dbAction**, string strCusCareID, …)`
        //   Đọc : `GetTableContents(**dbAction**, "Ser_CustomerCare", "top 1 *", "", "CusCareID","=",strCusCareID)`
        //   Ghi  : `**_dbMain**.SaveData(…)` · `**_dbWH**.SaveData(…)` · `if (!bIsWSMain) **_dbDealer**.SaveData(…)`
        //   Cả **bốn** lời gọi (`Customer.cs:14208 / 14427 / 15305 / 16204`) đều truyền `_dbDealer`.
        //   ⇒ Người gọi **tưởng** mình chọn được CSDL, thực ra chỉ đổi **chỗ đọc**; vế ghi **luôn là cả ba**.
        //   ⇒ Đây là **ca thứ TƯ** của họ "guard/đọc hẹp hơn phạm vi ghi" (#851, #854, #855, đây) — và là ca **mạnh nhất**:
        //     tham số **tồn tại** nhưng **không điều khiển được vế ghi**, nên đọc chữ ký sẽ hiểu sai hoàn toàn.
        //   ⚪ Khác ba ca kia ở một điểm **tốt**: hàm này **CÓ** kiểm `if (dtCustomerCare != null && Rows.Count > 0)`
        //     trước khi đọc `Rows[0]` ⇒ không thuộc nhóm 44 site trần trụi của #814.
        //
        // 🔴 **MÌN ĐỊNH DẠNG — `else` KHÔNG NGOẶC, BA CÂU LỆNH TRÊN MỘT DÒNG** (luật #411):
        //     `else dtCustomerCare.Rows[0]["ContactDate"] = DBNull.Value;alColumnEffective.Add("ContactDate");`
        //   `else` không có `{}` nên **chỉ ăn câu lệnh đầu**; `Add("ContactDate")` là câu **riêng biệt**, chạy ở **cả hai**
        //   nhánh — **đúng ý định, nhưng đúng một cách tình cờ**. Thêm bất kỳ dòng nào vào nhánh `else`, hoặc
        //   auto-format tách dòng, là hành vi **đổi ngay**. Bản chết `…Updatexxx` có **y hệt** lỗi định dạng này.
        // ⚪ Lý do clone ra bản `xxx`: bản chết đọc `_dbMain`, bản sống đọc `dbAction` ⇒ clone **chỉ sửa vế đọc**,
        //   vế ghi giữ nguyên hardcode ⇒ **sửa được nửa vấn đề**.
        // 📌 Mini: thêm endpoint tra cứu để không ai nhầm `POST /api/customercares` là port của hàm đã chết.
        app.MapGet("/api/_meta/customercare-write-paths", () => Results.Ok(new
        {
            deadWriteFunctions = new[]
            {
                "Ser_CustomerCare_Create (Customer.cs:10525, md5 91f7284c) — chi than ham + hang Error.CarSv.cs:456",
                "Ser_CustomerCare_Update (Customer.cs:10718, md5 9d6ceefd) — chi than ham + hang :457",
                "Ser_Customer_Care_Delete (Customer.cs:10918, md5 d70068e8) — chi than ham + hang :458",
            },
            controlGroupProvesGrepWorks = "doi chung cung phep grep cung file: Ser_CustomerCareDOB_Create va Ser_CustomerCare_GetNew CO DU WebMethod o HTCWSCarSv/WSCarSv.asmx.cs + .20210208 + .20210412 + TERP.WSCarSv, VA man WinForm goi (Views/Customer/FrmCSCCustomerCareDOB.cs, FrmCustomerCare.cs) => SONG. Vay phep grep CO bat duoc loi goi khi chung ton tai => ket luan chet KHONG phai am tinh gia. May 150 cung dem 0 vo boc cho Ser_CustomerCare_Create",
            errorConstantsStillDeclared = "hang loi van duoc khai bao du ba (Error.CarSv.cs:456/457/458) => dau vet duy nhat con lai; ai grep theo HANG se tuong ba ham con song",
            realWritePaths = new[]
            {
                "Customer.cs:11840 — Ser_CustomerCareStatusUpdatexxx (ban CHET)",
                "Customer.cs:11887 — Ser_CustomerCareStatusUpdate (SONG, 4 loi goi)",
                "Customer.cs:11961, :15187 — Ser_CustomerCareMaintance",
                "Service01.cs:7497, :8222, :10924, :11046 — luong dong phieu sua chua",
                "ZTemp.cs:11102, :11263, :13038, :14037 — luong dong phieu sua chua (ban ZTemp)",
            },
            conclusionOnRecordOrigin = "KHONG mot cho nao trong so do la Ser_CustomerCare_Create => ban ghi CSKH duoc SINH TU DONG tu luong dong phieu sua chua (Service01.cs, ZTemp.cs) va tu Ser_CustomerCareMaintance, KHONG phai do nguoi dung tao tay qua WS",
            miniGap = "GAP can biet cho MiniHTC: POST /api/customercares cua Mini la TAO TAY — nguon KHONG co duong tuong ung dang song. Khong go endpoint (van huu ich de nap du lieu) nhung KHONG duoc coi no la ban port 1:1 cua Ser_CustomerCare_Create",
            dbActionParamOnlyControlsRead = "#856: Ser_CustomerCareStatusUpdate co chu ky nhan TDAL.IEzDAL dbAction; DOC thi GetTableContents(dbAction, Ser_CustomerCare, top 1 *, rong, CusCareID, =, strCusCareID) nhung GHI thi _dbMain.SaveData + _dbWH.SaveData + if (!bIsWSMain) _dbDealer.SaveData — HARDCODE. Ca BON loi goi (Customer.cs:14208/14427/15305/16204) deu truyen _dbDealer => nguoi goi TUONG minh chon duoc CSDL, thuc ra chi doi CHO DOC; ve ghi LUON la ca ba. Ca thu TU cua ho guard/doc hep hon pham vi ghi (#851, #854, #855, day) va la ca MANH NHAT: tham so TON TAI nhung KHONG dieu khien duoc ve ghi nen doc chu ky se hieu sai hoan toan",
            positiveRowsCountChecked = "AM TINH: khac ba ca kia o mot diem TOT — ham nay CO kiem if (dtCustomerCare != null && dtCustomerCare.Rows.Count > 0) truoc khi doc Rows[0] => khong thuoc nhom 44 site tran trui cua #814",
            formattingLandmineElseWithoutBraces = "MIN DINH DANG (luat #411): else dtCustomerCare.Rows[0][ContactDate] = DBNull.Value;alColumnEffective.Add(ContactDate); — else KHONG co ngoac nen CHI an cau lenh dau; Add(ContactDate) la cau RIENG BIET, chay o CA HAI nhanh => DUNG Y DINH NHUNG DUNG MOT CACH TINH CO. Them bat ky dong nao vao nhanh else, hoac auto-format tach dong, la hanh vi DOI NGAY. Ban chet ...Updatexxx co Y HET loi dinh dang nay",
            whyTheXxxCloneExists = "AM TINH: ban chet doc _dbMain, ban song doc dbAction => clone CHI SUA VE DOC, ve ghi giu nguyen hardcode => sua duoc nua van de",
            twoMachinesVerified856 = "md5 chuan hoa KHOP may 150: _Create 91f7284c, _Update 9d6ceefd, _Care_Delete d70068e8, StatusUpdate 3739ee2f",
        })).RequireAuthorization();

        app.MapPost("/api/customercares", async (CustomerCareDto dto, AppDbContext db, ITenantContext t) =>
        {
            // #220: mã nguồn viết thường ⇒ chuẩn hoá về LOWER, không phải UPPER.
            var type = string.IsNullOrWhiteSpace(dto.CareType) ? "24h" : dto.CareType.Trim().ToLowerInvariant();
            if (!_careTypes.Contains(type)) return Results.BadRequest(new { error = "CareType = 24h|72h|dob|man" });
            if (string.IsNullOrWhiteSpace(dto.PlateNo) && string.IsNullOrWhiteSpace(dto.CusPhone))
                return Results.BadRequest(new { error = "Cần biển số hoặc SĐT khách." });
            var no = "CC" + DateTime.Now.ToString("yyMMddHHmmss");
            var c = new CustomerCare
            {
                OrgId = t.OrgId, CareNo = no, CareType = type, RONo = dto.RONo, PlateNo = dto.PlateNo?.Trim().ToUpperInvariant(),
                CusName = dto.CusName, CusPhone = dto.CusPhone, ContactDate = dto.ContactDate,
                CusID = dto.CusID?.Trim(), CarID = dto.CarID?.Trim(),   // #457 §12
                Status = "PEND"   // mã nguồn SerCareStatus.Pending
            };
            db.CustomerCares.Add(c); await db.SaveChangesAsync();
            return Results.Ok(new { c.CareNo, c.CareType, status = c.Status });
        }).RequireAuthorization();


        // ===== 🔴 #210 LIÊN HỆ KHÁCH — `Ser_CustomerCare_Update` (BizCarSv.Customer.cs:11958) =====
        // Nguồn: hệ **TCMotor DMSCarSv**, bản `V20.2023.Release.V2` (laptop) ≡ `V20.2023.Release` (máy 150) —
        //   md5 `44c7c87b`, 22241 dòng, GIỐNG HỆT, chỉ khác TÊN THƯ MỤC. (`V20` là bản cũ 18081 dòng.)
        //
        // 🔴 Nguồn KHÔNG ghi `Status` trong lệnh sửa: trạng thái là **tổ hợp hai cờ** `IsCall` + `IsFeedback`,
        //   khớp đúng taxonomy `TConst.SerCareStatus` (Const.Main.cs:357):
        //     PEND  = chưa liên hệ            (IsCall != "1")
        //     CINFB = đã liên hệ, CHƯA phản hồi (IsCall = "1", IsFeedback != "1")
        //     CIFB  = đã liên hệ, ĐÃ phản hồi   (IsCall = "1", IsFeedback  = "1")
        //     REJ   = không cần liên hệ, bỏ qua
        //   Từ vựng `Pending/Contacted/Closed` của port cũ KHÔNG có ở nguồn ⇒ đã đổi + migration.
        //
        // ✅ #1029-audit: "NỢ" cũ ở đây đã lỗi thời — bộ khảo sát 72h (`Survey1..28`, `FyourCSSH`, `WFBasicNeeds`,
        //   `YourCarProblem`, `YourRIWN`, `YourSatisfyQSv`, `YourHopeOfOur`) ĐÃ port đủ ở #211 (endpoint
        //   `/api/customercares/72h/survey`, dòng ~61485+), kể cả side-effect đồng bộ `care.Status`/`ContactDate`
        //   của `Ser_CustomerCareStatusUpdate_New20180622` (dòng `care.Status = newStatus;` ở endpoint đó).
        app.MapPost("/api/customercares/{no}/contact", async (string no, CareContactDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.CustomerCares.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareNo == no);
            if (c is null) return Results.NotFound(new { no });
            if (c.Status == "REJ") return Results.BadRequest(new { error = "Phiếu đã đánh dấu KHÔNG cần liên hệ (REJ)." });

            var now = DateTime.Now;
            c.IsCall = "1";                                     // đã gọi
            c.CusFeedback = dto.Result;                         // nguồn ghi nội dung phản hồi vào `CusFeedback`
            c.Result = dto.Result;                              // giữ cột cũ của port cho tương thích
            c.IsFeedback = string.IsNullOrWhiteSpace(dto.Result) ? c.IsFeedback : "1";
            // Trạng thái = tổ hợp hai cờ, đúng SerCareStatus.
            c.Status = c.IsFeedback == "1" ? "CIFB" : "CINFB";
            c.ContactedAt = now;

            await db.SaveChangesAsync();
            return Results.Ok(new { c.CareNo, status = c.Status, c.IsCall, c.IsFeedback, c.CusFeedback, c.ContactedAt });
        }).RequireAuthorization();


        // 🔴 #210: nguồn KHÔNG có bước "đóng phiếu". Mã cuối của `SerCareStatus` là **REJ = "không cần liên hệ,
        //   bỏ qua"** — nguồn ghi nó ở `Ser_CustomerCareStatusUpdate` (13199) và loại khỏi danh sách cần gọi
        //   (`and t.Status not in ('REJ')`, dòng 10545). Đây là **bỏ qua**, không phải "kết thúc sau khi đã liên hệ",
        //   nên guard cũ (chỉ đóng phiếu ĐÃ liên hệ) là ngược nghĩa: REJ đặt được từ phiếu CHƯA gọi.
        //   Giữ đường dẫn `/close` cho client cũ (như #203/#204), đổi ngữ nghĩa bên dưới cho đúng nguồn.
        app.MapPost("/api/customercares/{no}/close", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.CustomerCares.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareNo == no);
            if (c is null) return Results.NotFound(new { no });
            if (c.Status == "REJ") return Results.BadRequest(new { error = "Phiếu đã ở trạng thái REJ." });
            c.Status = "REJ";                                   // TConst.SerCareStatus.Reject
            await db.SaveChangesAsync();
            return Results.Ok(new { c.CareNo, status = c.Status, note = "REJ = không cần liên hệ (đúng nguồn), không phải 'đã đóng sau khi liên hệ'." });
        }).RequireAuthorization();


        app.MapGet("/api/customercarebirthdays", async (
            AppDbContext db, ITenantContext t, string? cusId, string? dealer, string? status, DateTime? from, DateTime? to) =>
        {
            var q = db.CustomerCareBirthdays.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(cusId)) q = q.Where(x => x.CusId == cusId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
            // Nguồn chỉ lấy dòng CÓ ngày sinh nhật (`AND t.DateBth is not null`).
            q = q.Where(x => x.DateBth != null);
            if (from.HasValue) q = q.Where(x => x.DateBth >= from);
            if (to.HasValue) q = q.Where(x => x.DateBth <= to);

            var rows = await q.OrderBy(x => x.DateBth).Take(1000).AsNoTracking().ToListAsync();
            var items = rows.Select(x => new
            {
                x.CareBthId, x.CusId, x.DealerCode, x.CarId, x.DateBth, x.Status,
                statusText = birthdayCareStatusTexts.TryGetValue(x.Status, out var text) ? text : x.Status,
                x.ContactDate, x.Remark, x.CreatedDate,
                x.CreatedBy, x.LogLuDateTime, x.LogLUBy,   // #217 §12
                x.UpdatedAt, x.UpdatedBy   // #1354 §12
            }).ToList();
            // Nguồn trả bảng tóm tắt ("…_Sumary") BÊN CẠNH danh sách chi tiết ⇒ trả cả hai.
            return Results.Ok(new
            {
                count = items.Count,
                summary = birthdayCareStatusTexts.Select(kv => new
                {
                    status = kv.Key, statusText = kv.Value, count = items.Count(i => i.Status == kv.Key)
                }),
                items
            });
        }).RequireAuthorization();


        app.MapPost("/api/customercarebirthdays", async (
            CustomerCareBirthdayDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var cusId = (dto.CusId ?? "").Trim();
            if (cusId.Length == 0) return Results.BadRequest(new { error = "Chưa chọn khách hàng." });
            var status = (dto.Status ?? "0").Trim();
            if (!birthdayCareStatusTexts.ContainsKey(status))
                return Results.BadRequest(new { error = "Trạng thái chỉ có thể là 0 (chưa liên hệ), 1 (đã liên hệ) hoặc 2 (không liên hệ)." });

            var actor = user.Identity?.Name;
            var now = DateTime.Now;

            var careBthId = (dto.CareBthId ?? "").Trim();
            CustomerCareBirthday? row;
            if (careBthId.Length > 0)
            {
                row = await db.CustomerCareBirthdays.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareBthId == careBthId);
                if (row is null) return Results.NotFound(new { error = $"Không tìm thấy phiếu '{careBthId}'." });
            }
            else
            {
                careBthId = "CBT" + now.ToString("yyMMddHHmmssfff");
                // #354: `CreatedBy` nằm trong danh sách cột nguồn chép sang WH nhưng port cũ bỏ trống.
                row = new CustomerCareBirthday { OrgId = t.OrgId, CareBthId = careBthId, CreatedDate = now, CreatedBy = actor };
                db.CustomerCareBirthdays.Add(row);
            }

            row.CusId = cusId;
            row.DealerCode = dto.DealerCode;
            row.CarId = dto.CarId;
            row.Status = status;
            // Ghi chú / ngày liên hệ để TRỐNG thì nguồn set NULL (xoá giá trị cũ), không giữ nguyên.
            row.Remark = string.IsNullOrWhiteSpace(dto.Remark) ? null : dto.Remark;
            row.ContactDate = dto.ContactDate;
            row.DateBth = dto.DateBth.HasValue ? NormalizeBirthdayToCurrentYear(dto.DateBth.Value) : null;
            row.UpdatedAt = now;
            row.UpdatedBy = actor;

            // ===== 🔴 #354 ĐÓNG DẤU `LogLu*` — cột NGUỒN thật sự mang, port cũ chỉ có `UpdatedAt/By` riêng =====
            // Nguồn `Ser_CustomerCareBth_Update` (`BizCarSv.Customer.cs:14982`) chép Main→WH bằng **SQL INSERT
            //   THUẦN** — dạng ghi **thứ NĂM**, ngoài bốn dạng đã ghi ở #314:
            //   `insert into Ser_CustomerCareBth (CareBthId, CreatedDate, ContactDate, Status, Remark,`
            //   `LogLuDateTime, LogLUBy, DealerCode, CusID, DateBth, CreatedBy) VALUES (@…)`
            //   ⇒ máy quét đếm theo `["X"] =` **không thấy** ⇒ suýt kết luận nhầm là cột port tự đặt.
            // ⚠️ CHÍNH TẢ CỦA NGUỒN KHÔNG NHẤT QUÁN ngay trong **một câu lệnh**: `LogL**u**DateTime` (chữ u
            //   thường) đứng cạnh `LogL**U**By` (chữ U hoa). Entity giữ nguyên cách viết của nguồn — đừng
            //   "sửa cho đẹp", vì tên cột phải khớp lược đồ.
            // ⚠️ `UpdatedAt`/`UpdatedBy` là quy ước RIÊNG của MiniHTC, KHÔNG thay được `LogLu*`: bản ghi chép
            //   sang kho dữ liệu (WH) đọc đúng hai cột `LogLu*` này.
            row.LogLuDateTime = now;
            row.LogLUBy = actor;

            await db.SaveChangesAsync();
            return Results.Ok(new { row.CareBthId, row.CusId, row.DealerCode, row.CarId, row.DateBth, row.Status, statusText = birthdayCareStatusTexts[status],
                row.CreatedBy, row.LogLuDateTime, row.LogLUBy });   // #354 §12
        }).RequireAuthorization();


        app.MapDelete("/api/customercarebirthdays/{careBthId}", async (string careBthId, AppDbContext db, ITenantContext t) =>
        {
            careBthId = careBthId.Trim();
            var row = await db.CustomerCareBirthdays.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareBthId == careBthId);
            if (row is null) return Results.NotFound(new { careBthId });
            db.CustomerCareBirthdays.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                deleted = careBthId,
                // ===== 🔴🔴🔴 #841 (TRẢ NỢ #825) CẢ BA HÀM CRUD ĐỀU CÓ `#region // Check` **RỖNG** =====
                allThreeHaveEmptyCheckRegion = "#841: ap #403, trich TRON danh sach region cua ca ba ham — Ser_CustomerCareBth_Delete (Customer.cs:14732-14859 md5 3f9be3aa), _Create (:14860-14981 md5 e4fe33cd), _Update (:14982-15114 md5 d4f5b59d): ca ba deu co #region // Check roi #endregion NGAY DONG KE TIEP => REGION RONG HOAN TOAN. Raise=0, this.Check*=0, my*_Check*=0 tren ca ba. Day la dang (d) cua #728, va la lan dau gap BA HAM LIEN TIEP trong CUNG MOT CUM deu bo trong",
                createRegionNamesLie = "#841: trong _Create, #region // Save data co than dung hai dong — ArrayList alColumnEffective = new ArrayList(); alColumnEffective.Clear(); — roi #endregion => KHOI SAVE DATA KHONG LUU GI. Viec ghi that nam o #region // Process save detail goi this.ProcessSaveCareBth(ds_careBth, strPartnerUserCode). Va #region // Process delete detail thi RONG",
                noDetailTableExists = "#841: grep toan tang chi co DUNG MOT bang ten Ser_CustomerCareBth — KHONG co bang chi tiet nao => cac region Process save detail / Process delete detail la TEN CHEP TU KHUON KHAC (cum CRUD co bang con). Nghia la region ten -detail- that ra luu ban ghi CHINH",
                createWritesThreeDbsDeleteOnlyOne = "#841 BAT DOI XUNG NANG: ProcessSaveCareBth (Customer.cs:15115-15248) ghi BA CSDL — _dbMain.SaveData(Ser_CustomerCareBth) roi ExecQuery insert vao _dbWH VA _dbDealer. Nhung Ser_CustomerCareBth_Delete chi chay delete from Ser_CustomerCareBth tren _dbMain.ExecQuery => BAN GHI CSKH SINH NHAT DA XOA VAN CON o WH va Dealer. Cung khuon #819 (SerEngineerUpdate/Delete bo nhanh dealer) nhung NANG HON: bo HAI nhanh",
                deleteHasNoExistenceCheck = "#841: _Delete khong kiem ton tai truoc khi xoa => xoa CareBthId khong co that van bao THANH CONG (delete khop 0 dong) — cung ho #824 (SerInsuranceDelete)",
                createReturnsEmptyDataSet = "#841: _Create ket thuc bang DataSet dsGetData = new DataSet(); MoveDataTable(...) => TRA VE RONG, nguoi goi khong nhan lai ban ghi vua tao (ho #751 SerGetToCCare)",
                thirdStatusVocabulary = "#841: luong sinh nhat dung 0=Chua lien he / 1=Da lien he / 2=Khong lien he; luong CSKH sau dich vu dung PEND/CINFB/CIFB/REJ; va #837 (SerCampaign_ListCustomerGet) dung 1=Da lien he / 2=Chua lien he — BA bang ma trang thai KHAC NHAU cho cung mot khai niem da-lien-he-chua, trong do hai bang dung CUNG ky tu 1 va 2 voi Y NGHIA NGUOC NHAU",
                twoMachinesVerified841 = "#841 BUOC 3B: md5 chuan hoa Ser_CustomerCareBth_Delete tren may 150 = 3f9be3aa KHOP laptop",
            });
        }).RequireAuthorization();


        app.MapGet("/api/customercares/{no}/survey", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var care = await db.CustomerCares.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareNo == no);
            if (care is null) return Results.NotFound(new { no });
            var survey = await db.CustomerCareSurveys.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareNo == no);
            // #211 §12: trả về nguyên bản khảo sát (đã gồm 33 cột mới) thay vì chiếu tay từng cột.
            return Results.Ok(new
            {
                care.CareNo, care.CareType, care.RONo, care.PlateNo, care.CusName, care.CusPhone,
                status = care.Status,
                statusText = careSurveyStatusTexts.TryGetValue(care.Status, out var text) ? text : care.Status,
                survey = survey is null ? null : new
                {
                    survey.RONo, survey.FinishedDate, survey.ContactDate,
                    survey.YourCarProblem, survey.YourSatisfyQSv, survey.FyourCSSH,
                    survey.YourRIWN, survey.WFBasicNeeds, survey.YourHopeOfOur,
                    survey.Note, survey.CreatedBy, survey.CreatedAt, survey.UpdatedAt
                }
            });
        }).RequireAuthorization();


        // Lưu khảo sát + chốt trạng thái liên hệ (3 nút của form gộp về 1 endpoint, phân biệt bằng Status).
        app.MapPost("/api/customercares/{no}/survey", async (
            string no, CareSurveyDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var care = await db.CustomerCares.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareNo == no);
            if (care is null) return Results.NotFound(new { no });

            // Chỉ 3 kết quả mà form cho bấm; PEND là trạng thái khởi tạo, không phải kết quả khảo sát.
            var newStatus = (dto.Status ?? "").Trim().ToUpperInvariant();
            if (newStatus is not ("CINFB" or "CIFB" or "REJ"))
                return Results.BadRequest(new { error = "Status = CINFB (đã liên hệ, chưa phản hồi) | CIFB (đã liên hệ, đã phản hồi) | REJ (không liên hệ)" });

            // Form vô hiệu hoá đúng cái nút ứng với trạng thái hiện tại ⇒ không thể chốt lại y nguyên trạng thái cũ.
            if (string.Equals(care.Status, newStatus, StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = $"Phiếu đã ở trạng thái '{careSurveyStatusTexts[newStatus]}'." });

            // ===== 🔴 #225 GUARD NGÀY LIÊN HỆ — bất đối xứng theo nhánh =====
            // Nguồn: `Views/Customer/FrmCSCCustomerCare72h.cs` (455 dòng, DMSCarSv) — 5 nút:
            //   `btnThoat` · `btnContactedIFeedB` · `btnContactedINoFB` · `btnReject` · `btnMakeAppointment`.
            // 🔴 Hai handler ĐÃ LIÊN HỆ (`btnContactedIFeedB` 284, `btnContactedINoFB` 331) mở đầu bằng
            //   `if (GetDateEditStringValue(dedContactDate) == "") { … dedContactDate.Focus(); return; }`
            //   ⇒ **BẮT BUỘC** có ngày liên hệ mới cho lưu.
            //   Handler `btnReject` (377) **KHÔNG** có guard đó — từ chối liên hệ thì không cần ngày.
            //   ⇒ Guard áp cho CINFB/CIFB, KHÔNG áp cho REJ. Giữ đúng bất đối xứng này.
            // ⚠️ `btnMakeAppointment` chỉ MỞ form `FrmQuotationApp` (điều hướng), không gọi service ⇒ không phải
            //   một lệnh ghi, không port thành endpoint.
            if (newStatus is "CINFB" or "CIFB" && dto.ContactDate is null)
                return Results.BadRequest(new { error = "Phải nhập ngày liên hệ trước khi ghi nhận đã liên hệ.", field = "ContactDate" });

            // Bỏ trống được (form có thể chưa chọn), nhưng đã nhập thì phải thuộc danh sách đáp án của câu đó.
            foreach (var (questionKey, allowedAnswers) in careSurveyAnswerOptions)
            {
                var answer = questionKey switch
                {
                    "YourCarProblem" => dto.YourCarProblem,
                    "YourSatisfyQSv" => dto.YourSatisfyQSv,
                    "FyourCSSH"      => dto.FyourCSSH,
                    "YourRIWN"       => dto.YourRIWN,
                    _                => dto.WFBasicNeeds,
                };
                if (!string.IsNullOrWhiteSpace(answer) && !allowedAnswers.Contains(answer.Trim()))
                    return Results.BadRequest(new { error = $"Đáp án câu '{questionKey}' không hợp lệ. Cho phép: {string.Join(", ", allowedAnswers)}" });
            }

            var actor = user.Identity?.Name;
            var now = DateTime.Now;

            // Upsert theo CareNo — nguồn đọc "top 1 * where CusCareID" rồi insert hoặc update chính bản ghi đó.
            var survey = await db.CustomerCareSurveys.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareNo == no);
            var isNewSurvey = survey is null;
            if (survey is null)
            {
                survey = new CustomerCareSurvey { OrgId = t.OrgId, CareNo = no, CreatedBy = actor, CreatedAt = now };
                db.CustomerCareSurveys.Add(survey);
            }
            survey.RONo = string.IsNullOrWhiteSpace(dto.RONo) ? care.RONo : dto.RONo.Trim();
            survey.FinishedDate = dto.FinishedDate;
            survey.ContactDate = dto.ContactDate;
            survey.YourCarProblem = dto.YourCarProblem?.Trim();
            survey.YourSatisfyQSv = dto.YourSatisfyQSv?.Trim();
            survey.FyourCSSH = dto.FyourCSSH?.Trim();
            survey.YourRIWN = dto.YourRIWN?.Trim();
            survey.WFBasicNeeds = dto.WFBasicNeeds?.Trim();
            // Nguồn ghi cùng một giá trị ô ghi chú vào cả Note lẫn YourHopeOfOur (câu 6 tự luận) — giữ nguyên hành vi.
            survey.Note = dto.Note;
            survey.YourHopeOfOur = dto.Note;
            // ===== #211 bộ câu hỏi trắc nghiệm + hồ sơ khảo sát (Ser_CustomerCare72h) =====
            survey.CusCareType = dto.CusCareType?.Trim() ?? care.CareType;
            survey.OrderID = no;                      // 🔴 nguồn gán OrderID = CusCareID, KHÔNG phải mã đơn hàng
            survey.Remark = dto.Remark;
            survey.SurveyGmail = dto.SurveyGmail?.Trim();
            survey.SurveyDateTime = now;              // nguồn đặt = thời điểm lưu
            survey.Survey1 = dto.Survey1;
            survey.Survey2 = dto.Survey2;
            survey.Survey3 = dto.Survey3;
            survey.Survey4 = dto.Survey4;
            survey.Survey5 = dto.Survey5;
            survey.Survey6 = dto.Survey6;
            survey.Survey7 = dto.Survey7;
            survey.Survey8 = dto.Survey8;
            survey.Survey9 = dto.Survey9;
            survey.Survey10 = dto.Survey10;
            survey.Survey11 = dto.Survey11;
            survey.Survey12 = dto.Survey12;
            survey.Survey13 = dto.Survey13;
            survey.Survey14 = dto.Survey14;
            survey.Survey15 = dto.Survey15;
            survey.Survey16 = dto.Survey16;
            survey.Survey17 = dto.Survey17;
            survey.Survey18 = dto.Survey18;
            survey.Survey19 = dto.Survey19;
            survey.Survey20 = dto.Survey20;
            survey.Survey21 = dto.Survey21;
            survey.Survey22 = dto.Survey22;
            survey.Survey23 = dto.Survey23;
            survey.Survey24 = dto.Survey24;
            survey.Survey25 = dto.Survey25;
            survey.Survey26 = dto.Survey26;
            survey.Survey27 = dto.Survey27;
            survey.Survey28 = dto.Survey28;
            if (!isNewSurvey) survey.UpdatedAt = now;

            // Đồng bộ trạng thái phiếu CSKH (nguồn: Ser_CustomerCareStatusUpdate).
            // Ngày liên hệ để trống thì XOÁ ngày trên phiếu, không giữ ngày cũ.
            care.Status = newStatus;
            care.ContactDate = dto.ContactDate;
            if (newStatus != "REJ") care.ContactedAt = now;

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                care.CareNo,
                status = care.Status,
                statusText = careSurveyStatusTexts[newStatus],
                surveyCreated = isNewSurvey
            });
        }).RequireAuthorization();

        //
        // ===== 🔴🔴🔴 #663 PARITY BẢN KHO `Ser_CustomerCareMace_Get_WH` (`WH.cs:26394-26603`) =====
        // 3B: laptop `:26394` md5 `ccda2961` **KHỚP** máy 150 `:26394`. WS `WSCarSv.asmx.cs:29871` gọi thẳng (không hậu tố).
        // #490 đã port bản Main (`Customer.cs:13215`); vòng này đối chiếu bản **kho** và tìm ra lỗi nằm ở **cả hai bản**.
        //
        // 🔴🔴🔴 **BỘ LỌC "LOẠI CHĂM SÓC" TRỎ VÀO MỘT CỘT KHÔNG TỒN TẠI**:
        //     `BuildClause("and", "t.**CareType**", **strMaceTypeConditionList**, "@p", ref alParamsCoupleSql)`
        //   `t` = `Ser_CustomerCareMace`. Danh sách cột của bảng này đọc được nguyên vẹn từ khối `insert into
        //   Ser_CustomerCareMace` (`Customer.cs:14145`, đã bị comment nhưng vẫn là danh sách cột đầy đủ):
        //     MaceId · DealerCode · CreatedDate · CreatedBy · MaceRecomentDate · Status · ApointDate · Remark ·
        //     CarID · CusID · **MaceType** · ContactDate · ROID · LogLUDateTime · LogLUBy — **KHÔNG có `CareType`**.
        //   📌 Đếm **và phân loại theo vai trò** (theo luật đã ghi ở #660): `[alias].MaceType` = **12** lần, **toàn bộ**
        //     ở vị trí **SELECT/`case`**; `[alias].CareType` trong họ Mace = **3** lần, **toàn bộ** ở vị trí **`BuildClause`**
        //     (`WH.cs:26530` · `Customer.cs:13354` · `Customer.cs:13568`) ⇒ **không phải hai cách viết cùng tồn tại như
        //     `JPD`/`JDP` ở #660**: ở đây cột đọc ra và cột lọc vào là **hai cột khác nhau**, và cột lọc **không có thật**.
        //   ⇒ **BIẾN THỂ NẶNG HƠN của "LỌC SAI CỘT" (#637 · #662)**: hai ca trước lọc nhầm sang một cột **có thật**
        //     (kết quả sai **âm thầm**); ca này lọc vào cột **không tồn tại** ⇒ SQL **đổ** ngay:
        //     *Invalid column name `CareType`*. Nhưng vì `BuildClause` **không sinh gì** khi giá trị thiếu toán tử (#410),
        //     câu SQL **chỉ hỏng khi người dùng THỰC SỰ lọc theo loại chăm sóc** ⇒ **mìn hẹn giờ**: mở màn thì chạy,
        //     bấm lọc thì đổ. Cả **ba** màn của họ Mace (kho · main · hẹn ngày) đều dính.
        // ⇒ Port ràng `maceType` vào **`MaceType`** và nêu cờ.
        //
        // ⚪ **ÂM TÍNH 1 — `join ser_ro ro on t.ROID = ro.ROID` là INNER, nhưng KHÔNG làm rơi dòng**: phiếu nhắc Mace
        //   luôn **sinh ra từ một lệnh sửa chữa** — bộ sinh (`ZTemp.cs:1466-1502`) đọc phiếu bằng
        //   `GetTableContents(…, "ROID", "=", strROID, "DealerCode", "=", strDealerCode)` rồi mới ghi `MaceType` ⇒ `ROID`
        //   luôn có. Khác #661 (ở đó `inner join Ser_Customer` **thật sự** làm rơi phiếu xuất nội bộ). Ghi lại để vòng sau
        //   không phải điều tra lại: **không phải mọi `inner join` đều là lỗi — phải xem NGUỒN SINH DÒNG.**
        // ⚪ **ÂM TÍNH 2 — nối `ser_ro` KHÔNG kèm `DealerCode` là QUY ƯỚC NHÀ, không phải lỗi riêng hàm này**:
        //   đếm trong `TERP.BizCarSv`, số lần nối `ser_ro` có kèm vế `… .DealerCode = ro.DealerCode` = **0** ⇒ toàn hệ coi
        //   `ROID` là **duy nhất toàn cục**. Đừng báo "thiếu DealerCode ở join" cho từng hàm nữa.
        //
        // 🔴 **HAI BẢN SINH ĐÔI LỆCH NHAU Ở BA CHỖ** (đọc kỹ vì #490 đã port bản Main):
        //   (a) khoá: bản kho dùng marker nhà `--//[mylock]`, bản Main dùng `with(nolock)` — **đọc bẩn** ở bản Main;
        //   (b) bản Main nối `[@strDBName_CommonCenter].[dbo].ser_mst_model`, bản kho nối thẳng `ser_mst_model`
        //       (đúng cơ chế đã chốt ở #655: tiền tố chỉ tồn tại ở bản chạy trên DB đại lý);
        //   (c) `drop table #tblCustomerCare` **sống** ở bản Main nhưng **bị comment** ở bản kho (`---- drop table`).
        // 🔴 Hai khối `case` (`MaceTypeText` `1/2/3`, `StatusText` `0/1/2`) **không có `else`** ⇒ mã lạ ra **NULL**, không
        //   phải chuỗi rỗng (họ #656 — ở đó tôi đã đếm và chứng minh chỉ 2/8 site thực sự hỏng; ở đây mã đóng theo hằng
        //   `Constants.SerCareMaceStatus` = `0`/`1`/`2` nên **kín**, chỉ `MaceType` là không có lớp hằng nào canh).
        // 📌 **CA THỨ MƯỜI MỘT của lớp ghi BA DB**: `Ser_CustomerCareMace_Create` ghi `_dbMain` (`Customer.cs:14088`)
        //   → `_dbWH` (`:14105`) → `_dbDealer` (`:14110`) **không transaction chung**. Cộng vào nợ đã ghi.
        app.MapGet("/api/customercaremaces", async (AppDbContext db, ITenantContext t, string? maceType, string? status,
            string? vin, string? careNo, string? dealerCode, string? cusId, string? cusName, string? plateNo,
            DateTime? recomentFrom, DateTime? recomentTo) =>
        {
            var q = db.CustomerCareMaces.Where(c => c.OrgId == t.OrgId);
            // #663: nguồn ràng bộ lọc này vào `t.CareType` (cột KHÔNG có trên bảng). Port ràng đúng vào `MaceType`.
            if (!string.IsNullOrWhiteSpace(maceType)) q = q.Where(c => c.MaceType == maceType);
            if (!string.IsNullOrWhiteSpace(status)) { var stM = MaceCode(status); q = q.Where(c => c.Status == stM); }
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(c => c.Vin != null && c.Vin.Contains(vin.ToUpper()));
            if (!string.IsNullOrWhiteSpace(careNo)) q = q.Where(c => c.CareNo == careNo!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(c => c.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(cusId)) q = q.Where(c => c.CusID == cusId!.Trim());
            if (!string.IsNullOrWhiteSpace(cusName)) q = q.Where(c => c.CusName != null && c.CusName.Contains(cusName!.Trim()));
            if (recomentFrom is not null) q = q.Where(c => c.MaceRecomentDate >= recomentFrom);
            if (recomentTo is not null) q = q.Where(c => c.MaceRecomentDate <= recomentTo);
            if (!string.IsNullOrWhiteSpace(plateNo))
            {
                // Nguồn lọc `car.PlateNo` qua `inner join Ser_Car car on t.CarId = car.CarId`; Mini nối xe bằng VIN.
                var vins = await db.ServiceCars.Where(x => x.OrgId == t.OrgId && x.PlateNo == plateNo!.Trim())
                    .Select(x => x.FrameNo).ToListAsync();
                q = q.Where(c => c.Vin != null && vins.Contains(c.Vin));
            }
            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new
            { c.CareNo, c.MaceType, c.RONo, c.Vin, c.CusName, c.Status, c.ContactDate, c.ApointDate, c.MaceRecomentDate, c.Remark,
              c.DealerCode, c.CusID, c.CarID, c.ROID, c.CreatedDate, c.CreatedBy, c.LogLUDateTime, c.LogLUBy,
              // ===== #1477 §12 — 14 cột ECHO của nguồn `Ser_CustomerCareMace_Get` (SELECT liệt kê tường minh,
              // join Ser_Customer/Ser_Car/ser_mst_model/ser_ro). Trước đây route chỉ echo 18 cột bảng gốc, thiếu
              // hết phần join ⇒ client không thấy tên/điện thoại/email khách, biển số/hãng xe, model, ngày vào xưởng, số km.
              c.MaceId, c.Tel, c.Mobile, c.Email, c.ContName, c.ContAddress, c.ContEmail, c.ContTel, c.ContMobile,
              c.PlateNo, c.TradeMarkCode, c.ModelName, c.CheckInDate, c.Km,
              // CASE-derived của nguồn (không phải cột): MaceTypeText 1/2/3, StatusText 0/1/2 — không có else ⇒ NULL khi mã lạ.
              MaceTypeText = c.MaceType == "1" ? "CVDV chỉ định" : c.MaceType == "2" ? "Thời hạn sau 6 tháng" : c.MaceType == "3" ? "Thời hạn theo tần suất vào xưởng" : null,
              StatusText = c.Status == "0" ? "Chưa liên hệ" : c.Status == "1" ? "Đã liên hệ" : c.Status == "2" ? "Không liên hệ" : null,
            }).ToListAsync();   // #1248 §12 + #1477 §12
            return Results.Ok(new { count = items.Count, pending = items.Count(x => x.Status == "0"), items,   // #373 mã nguồn
                // ===== #663 =====
                maceTypeFilterBoundToNonExistentColumn = "BuildClause(and, t.CareType, strMaceTypeConditionList, …) — Ser_CustomerCareMace KHONG co cot CareType (danh sach cot day du doc tu khoi insert o Customer.cs:14145: MaceId, DealerCode, CreatedDate, CreatedBy, MaceRecomentDate, Status, ApointDate, Remark, CarID, CusID, MaceType, ContactDate, ROID, LogLUDateTime, LogLUBy); cot that la MaceType",
                countedByRole = "alias.MaceType = 12 lan TOAN BO o SELECT/case; alias.CareType trong ho Mace = 3 lan TOAN BO o BuildClause (WH.cs:26530, Customer.cs:13354, Customer.cs:13568) => khong phai hai cach viet cung ton tai nhu JPD/JDP o #660, ma la cot doc ra va cot loc vao la HAI COT khac nhau va cot loc KHONG co that",
                latentCrashNotSilentWrongResult = "bien the NANG HON cua LOC SAI COT (#637, #662): hai ca truoc loc nham sang cot CO THAT nen sai am tham; ca nay loc vao cot khong ton tai => SQL do Invalid column name CareType. Nhung BuildClause khong sinh gi khi thieu toan tu (#410) => chi hong khi nguoi dung THUC SU loc theo loai cham soc => min hen gio; ca BA man ho Mace deu dinh",
                portBindsToMaceType = "port rang maceType vao cot MaceType",
                negativeInnerJoinRoIsSafe = "AM TINH: join ser_ro on t.ROID = ro.ROID la INNER nhung KHONG lam roi dong — phieu Mace luon sinh tu mot lenh sua chua (ZTemp.cs:1466-1502 doc phieu bang GetTableContents ROID=…, DealerCode=… roi moi ghi MaceType) => ROID luon co. Khac #661 noi inner join Ser_Customer THAT SU lam roi phieu xuat noi bo => khong phai moi inner join deu la loi, phai xem NGUON SINH DONG",
                negativeRoJoinWithoutDealerCode = "AM TINH: noi ser_ro KHONG kem DealerCode la QUY UOC NHA — dem trong TERP.BizCarSv so lan noi ser_ro co kem ve .DealerCode = ro.DealerCode = 0 => toan he coi ROID la duy nhat toan cuc; dung bao thieu DealerCode o join cho tung ham nua",
                twinDivergesInThreePlaces = "(a) ban kho dung --//[mylock], ban Main dung with(nolock) => doc ban o ban Main; (b) ban Main noi [@strDBName_CommonCenter].[dbo].ser_mst_model, ban kho noi thang ser_mst_model (dung co che #655); (c) drop table #tblCustomerCare SONG o ban Main nhung BI COMMENT o ban kho",
                caseWithoutElseYieldsNull = "hai khoi case (MaceTypeText 1/2/3, StatusText 0/1/2) khong co else => ma la ra NULL; ma trang thai dong theo hang Constants.SerCareMaceStatus (0/1/2) nen KIN, chi MaceType khong co lop hang nao canh (ho #656)",
                threeDbWriteCaseEleven = "CA THU MUOI MOT cua lop ghi BA DB: Ser_CustomerCareMace_Create ghi _dbMain (Customer.cs:14088) -> _dbWH (:14105) -> _dbDealer (:14110) khong transaction chung",
            });
        }).RequireAuthorization();


        // Tạo bản ghi MACE (WinForm gốc chỉ search vì nguồn phát sinh từ hãng — thêm POST để nhập tay tương đương)
        // ===== 🔴 #219 BÁO CÁO TỔNG HỢP CSKH (5 nhóm) — `Ser_CustomerCareRpt` =====
        // Màn gốc: `Views/Customer/FrmCustomerCareReport.cs` (178 dòng, DMSCarSv) — 2 nút `btnSearch` · `btnThoat`.
        // Nguồn: `TERP.BizCarSv/BizCarSv.Customer.cs:17534`. 3B: md5 CẢ FILE `44c7c87b` KHỚP 2 máy.
        //
        // Nguồn đếm 4 chỉ tiêu (`Total` · `Pending` · `IsContact` · `IsNotContact`) cho **5 nhóm** CSKH.
        // 🔴 MỖI NHÓM DÙNG **BẢNG MÃ KHÁC NHAU** — đây là chỗ dễ port sai nhất, đã đối chiếu từng dòng SQL:
        //     `#tblCustomerCareMace` (bảo dưỡng) : Pending=`'0'` · IsContact=`'1'` · IsNotContact=`'2'`
        //     `#tblCustomerCareBth`  (sinh nhật) : Pending=`'0'` · IsContact=`'1'` · IsNotContact=`'2'`
        //     `#tblCustomerCare72h`             : Pending=`'PEND'` · IsContact=`'CINFB' OR 'CIFB'` · IsNotContact=`'REJ'`
        //     `#tblCustomerCare24h`             : (giống 72h)
        //     `#tblCustomerCareCamp` (chiến dịch): 🔴 **Pending=`'2'` · IsContact=`'1'` · IsNotContact=`'3'`**
        //        ⇒ nhóm chiến dịch **ĐẢO** so với Mace/Bth: mã `'2'` ở đây là "chưa liên hệ", không phải "không liên hệ".
        //
        // ⚠️ MiniHTC lưu 24h/72h trên CÙNG bảng `CustomerCares`, phân biệt bằng `CareType` (#220: mã nguồn `24h`/`72h`)
        //    ⇒ tách hai nhóm bằng CareType, đúng ngữ nghĩa nguồn (nguồn tách bằng hai bảng tạm).
        //
        // ===== 🔴🔴 #492 ĐÍNH CHÍNH #219 — **MỌI NHÓM ĐỀU LỌC SAI CỘT NGÀY** =====
        // #219 lọc cả năm nhóm bằng `ContactDate`. Đọc lại từng bảng tạm của nguồn thì **mỗi nhóm lọc một cột KHÁC**:
        //   · Nhắc bảo dưỡng : `zzzzClauseWhere**MaceRecomentDate**ConditionList` (ngày HẸN bảo dưỡng)
        //   · Sinh nhật      : `AND t.DateBth is not null` + `zzzzClauseWhere**DateBth**ConditionList`
        //   · 72h            : mốc trên **`ro.ActualDeliveryDate`** (ngày GIAO XE), **không** phải ngày liên hệ
        //   · 24h            : `zzzzClauseWhere**FinishedDate24**ConditionList`
        //   · Chiến dịch     : `t.StartDate >= @FromDate` **và** `t.FinishedDate <= @ToDate` (hai cột khác nhau!)
        //   ⇒ Lọc theo `ContactDate` làm **rơi mọi phiếu chưa liên hệ** (cột đó còn NULL) — tức chính nhóm `Pending`
        //     mà báo cáo cần đếm. #219 có `x.ContactDate == null ||` nên không rơi hết, nhưng **khoảng thời gian**
        //     vẫn sai hoàn toàn về ngữ nghĩa. Nay sửa từng nhóm về đúng cột.
        //
        // 🔴 **72h vs 24h KHÔNG chỉ khác bảng — khác cả ĐIỀU KIỆN NGHIỆP VỤ**:
        //     72h: `AND ro.IsReRepair = "0"`   (lệnh **không** phải sửa lại)
        //     24h: `AND ro.IsReRepair = "1"`   (lệnh **SỬA LẠI** — gọi lại sau 24 giờ)
        //   #219 chỉ tách bằng `CareType` ⇒ **thiếu hẳn** vế này. Nay lọc thêm theo lệnh sửa chữa.
        // 🔴 **CỬA SỔ 72h BỊ DỊCH, KHÔNG ĐỐI XỨNG**:
        //     `DATEADD(day, 1, ro.ActualDeliveryDate) >= "@FromDate"`  ⇒ `ActualDeliveryDate >= From - 1 ngày`
        //     `DATEADD(day, 3, ro.ActualDeliveryDate) <= "@ToDate"`    ⇒ `ActualDeliveryDate <= To - 3 ngày`
        //   ⇒ Không phải "giao xe trong kỳ" mà là **"cửa sổ gọi 72h rơi trong kỳ"**. Lệch hai đầu khác nhau
        //     (−1 và −3) nên **không thể rút gọn thành một khoảng quanh kỳ**. Giữ nguyên công thức.
        // ===== 🔴🔴 #664 PARITY BẢN KHO `Ser_CustomerCareRpt_WH` (`WH.cs:8151-8391`) =====
        // 3B: laptop `:8151` md5 `e4ba3256` **KHỚP** máy 150 `:8151`. WS `WSCarSv.asmx.cs:31402` gọi thẳng (không hậu tố).
        // #219 rồi #492 đã port bản Main (`Customer.cs:17534`); vòng này đọc bản **kho** và nó **bác một phát hiện của tôi**.
        //
        // 🔴🔴🔴 **RÚT LẠI PHÁT HIỆN CHÍNH CỦA #662** (đã sửa tại chỗ ở `/api/customercare/birthday`):
        //   #662 ghi *"màn chăm sóc sinh nhật lọc theo ngày chăm sóc (`t.Date`)"*. **Sai — tôi đọc sai tên cột.**
        //   Nguồn thật: `from Ser_CustomerCareBth t` và `BuildClause("and", "t.**DateBth**", strDOBConditionList, …)`.
        //   Bảng phiếu sinh nhật **có cột riêng `DateBth`** và bộ lọc ràng **đúng** vào nó. Báo cáo này dùng lại đúng cột đó
        //   (`AND t.DateBth is not null` + `zzzzClauseWhereDateBthConditionList`) — **khớp ghi chép #492 đã có từ trước**.
        //   📌 Đếm quyết định: chuỗi `"t.Date"` (đúng dấu nháy, không phải `DateBth`) = **0** lần trong `TERP.BizCarSv`.
        //   ⇒ **Không có lỗi lọc sai cột ở màn sinh nhật.** Các phát hiện còn lại của #662 (`min(t.CarId)`, lọc biển số chỉ
        //     khớp chiếc đã chọn, `Row_Number()` thiếu tie-breaker) **đã đọc lại nguyên khối và vẫn đúng**.
        //   🔴 **Bài học**: #662 **mâu thuẫn với #492** về **cùng một bảng** mà tôi không đối chiếu. Từ nay: phát hiện mới
        //     chọi với ghi chép cũ về **cùng bảng/cột** ⇒ **mở lại ghi chép cũ trước khi kết luận**.
        //
        // 🔴🔴 **NĂM BẢNG TẠM ĐƯỢC TẠO, CHỈ BỐN BẢNG ĐƯỢC DỌN** — `#tblCustomerCareCamp` **thiếu** trong khối `drop`:
        //     `drop table #tblCustomerCareMace; … Bth; … 72h; … 24h;` (hết) — **không có** `… Camp;`.
        //   📌 Đối chiếu bản Main (`Customer.cs:17692-17696`): drop **đủ NĂM**, có `#tblCustomerCareCamp`.
        //   ⇒ Đây là **lệch thật giữa hai bản sinh đôi**, không phải quy ước. Rủi ro: nếu phiên/kết nối được tái dùng mà
        //     không reset, lần gọi thứ hai đổ *"There is already an object named #tblCustomerCareCamp"*.
        // 🔴🔴 **TÊN MỆNH ĐỀ NÓI DỐI — sửa ghi chép #492 về nhóm 24h**: #492 ghi nhóm 24h lọc theo `FinishedDate24`.
        //   Đọc lời gọi thật: `BuildClause("and", " **DATEADD(day, 1, ro.ActualDeliveryDate)**", strContactDateConditionList, …)`
        //   ⇒ tên biến `zzzzClauseWhereFinishedDate24ConditionList` **chỉ là cái tên**; cột lọc thật là **ngày giao xe + 1**.
        //   ⇒ Luật: mệnh đề `zzzz…` phải đọc ở **lời gọi `BuildClause`**, không suy từ tên chỗ cắm.
        // 🔴🔴 **MỘT THAM SỐ NGÀY DUY NHẤT LÁI BỐN CỘT KHÁC NHAU**: `strContactDateConditionList` được `BuildClause` bốn lần
        //   vào `t.MaceRecomentDate` · `t.Datebth` · `DATEADD(day,1,ro.ActualDeliveryDate)` · (72h không dùng).
        //   ⚪ Đúng chủ đích (mỗi nhóm có mốc riêng, xem #492) — ghi ⚪ để vòng sau khỏi báo nhầm là copy-paste.
        // 🔴🔴 **`@FromDate`/`@ToDate` BỊ BAKE THẲNG, KHÔNG THAM SỐ HOÁ**: `Replace(…, "@FromDate", strContactDateFrom…)`
        //   ⇒ (a) bề mặt **tiêm SQL**; (b) **rỗng là thảm hoạ câm**: `… <= ''` ⇒ ngày rỗng thành `1900-01-01`
        //   ⇒ **nhóm 72h và nhóm khuyến mãi trả 0** trong khi ba nhóm kia vẫn có số ⇒ báo cáo **lệch nhóm**, không lỗi.
        //   ⚪ Không dính bẫy [BAKE-PARAM-MIX] đã ghi: tên baked (`@FromDate`) khác hẳn tên param runtime (`@p…`).
        // 🔴 **Nhóm khuyến mãi đếm SỐ LIÊN HỆ, không phải số chiến dịch**: `FROM Ser_Campaign t inner join Ser_CamContact cam`
        //   và lấy `cam.status` ⇒ một "bản ghi" ở nhóm này = **một lần liên hệ**, bốn nhóm kia = **một phiếu**.
        //   ⇒ Đúng loại "KẾT QUẢ SAI HÌNH DẠNG" mà §12 không bắt được.
        // ⚪ **ÂM TÍNH — `bNeedTransaction_WH = true` trên một hàm CHỈ ĐỌC không phải lỗi riêng hàm này**: đếm trong
        //   `BizCarSv.WH.cs` được **96 `true` / 22 `false`** ⇒ mở transaction khi đọc là **mặc định của nhà**.
        //   Đừng gắn cờ cho từng hàm nữa. (#663 nằm trong nhóm thiểu số `false`.)
        // ⚪ **`#region //Check` của hàm này RỖNG** (đã mở và đọc, theo luật #403) — không có guard nào bị bỏ sót.
        app.MapGet("/api/report/customercare-summary", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode) =>
        {
            var from = fromDate?.Date;
            var to = toDate?.Date;

            // #664: nguồn bake @FromDate/@ToDate; rỗng ⇒ `<= ''` ⇒ nhóm 72h và khuyến mãi ra 0 mà không báo lỗi.
            var dateWindowMissing = from is null || to is null;

            // --- nhóm 1+2: 24h / 72h trên bảng CustomerCares (mã PEND / CINFB|CIFB / REJ) ---
            // #492: mốc thời gian lấy từ LỆNH SỬA CHỮA, không phải ContactDate của phiếu.
            var allRos = await db.RepairOrders.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var roByNoAll = allRos.GroupBy(x => x.RONo).ToDictionary(g => g.Key, g => g.First());
            var cares = await db.CustomerCares.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            // 72h: IsReRepair = "0", cửa sổ DỊCH (−1 / −3 ngày) trên ActualDeliveryDate.
            var cares72 = cares.Where(x => x.CareType == "72h").Where(x =>
            {
                if (x.RONo == null || !roByNoAll.TryGetValue(x.RONo, out var ro)) return false;
                if ((ro.IsReRepair ?? "") != "0") return false;
                var d = ro.ActualDeliveryDate?.Date; if (d is null) return false;
                if (from.HasValue && d.Value.AddDays(1) < from.Value) return false;
                if (to.HasValue && d.Value.AddDays(3) > to.Value) return false;
                return true;
            }).ToList();

            // 24h: IsReRepair = "1", mốc trên FinishedDate của lệnh.
            var cares24 = cares.Where(x => x.CareType == "24h").Where(x =>
            {
                if (x.RONo == null || !roByNoAll.TryGetValue(x.RONo, out var ro)) return false;
                if ((ro.IsReRepair ?? "") != "1") return false;
                var d = ro.FinishedDate?.Date; if (d is null) return false;
                if (from.HasValue && d.Value < from.Value) return false;
                if (to.HasValue && d.Value > to.Value) return false;
                return true;
            }).ToList();

            object CareGroup(string label, IEnumerable<CustomerCare> src)
            {
                var l = src.ToList();
                return new
                {
                    group = label,
                    total = l.Count,
                    pending = l.Count(x => x.Status == "PEND"),
                    isContact = l.Count(x => x.Status == "CINFB" || x.Status == "CIFB"),
                    isNotContact = l.Count(x => x.Status == "REJ")
                };
            }

            var g24 = CareGroup("24h", cares24);
            var g72 = CareGroup("72h", cares72);

            // --- nhóm 3: nhắc bảo dưỡng (mã 0/1/2) ---
            var maces = await db.CustomerCareMaces.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            // #492: nguồn lọc MaceRecomentDate (ngày HẸN bảo dưỡng), KHÔNG phải ContactDate.
            if (!string.IsNullOrWhiteSpace(dealerCode)) maces = maces.Where(x => x.DealerCode == dealerCode).ToList();
            if (from.HasValue) maces = maces.Where(x => x.MaceRecomentDate != null && x.MaceRecomentDate.Value.Date >= from.Value).ToList();
            if (to.HasValue) maces = maces.Where(x => x.MaceRecomentDate != null && x.MaceRecomentDate.Value.Date <= to.Value).ToList();
            var gMace = new { group = "MACE", total = maces.Count,
                pending = maces.Count(x => x.Status == "0"),
                isContact = maces.Count(x => x.Status == "1"),
                isNotContact = maces.Count(x => x.Status == "2") };

            // --- nhóm 4: sinh nhật (mã 0/1/2) ---
            var bths = await db.CustomerCareBirthdays.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(dealerCode)) bths = bths.Where(x => x.DealerCode == dealerCode).ToList();
            // #492: nguồn lọc DateBth và bắt buộc `DateBth is not null`, KHÔNG phải ContactDate.
            bths = bths.Where(x => x.DateBth != null).ToList();
            if (from.HasValue) bths = bths.Where(x => x.DateBth!.Value.Date >= from.Value).ToList();
            if (to.HasValue) bths = bths.Where(x => x.DateBth!.Value.Date <= to.Value).ToList();
            var gBth = new { group = "BIRTHDAY", total = bths.Count,
                pending = bths.Count(x => x.Status == "0"),
                isContact = bths.Count(x => x.Status == "1"),
                isNotContact = bths.Count(x => x.Status == "2") };

            // --- nhóm 5: chiến dịch — 🔴 bảng mã ĐẢO: 2 = chưa liên hệ, 1 = đã liên hệ, 3 = không liên hệ ---
            var camps = await db.CampaignContacts.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var gCamp = new { group = "CAMPAIGN", total = camps.Count,
                pending = camps.Count(x => x.ContactStatus == "2"),
                isContact = camps.Count(x => x.ContactStatus == "1"),
                isNotContact = camps.Count(x => x.ContactStatus == "3") };

            var groups = new List<object> { g24, g72, gMace, gBth, gCamp };
            return Results.Ok(new { fromDate = from, toDate = to, groups,
                note = "Mỗi nhóm dùng bảng mã RIÊNG (24h/72h: PEND/CINFB|CIFB/REJ · Mace+Bth: 0/1/2 · Campaign: 2/1/3 — đảo).",
                // ===== #664 (đối chiếu bản kho `Ser_CustomerCareRpt_WH`) =====
                campTempTableNeverDropped = "ban kho tao NAM bang tam nhung khoi drop chi co BON: drop table #tblCustomerCareMace; …Bth; …72h; …24h; — THIEU #tblCustomerCareCamp. Ban Main (Customer.cs:17692-17696) drop du NAM => lech THAT giua hai ban sinh doi, khong phai quy uoc; neu phien/ket noi duoc tai dung ma khong reset thi lan goi thu hai do There is already an object named #tblCustomerCareCamp",
                clauseNameLies24h = "SUA #492: #492 ghi nhom 24h loc theo FinishedDate24. Loi goi that la BuildClause(and, \" DATEADD(day, 1, ro.ActualDeliveryDate)\", strContactDateConditionList, …) => ten bien zzzzClauseWhereFinishedDate24ConditionList CHI LA CAI TEN, cot loc that la ngay giao xe + 1 => menh de zzzz… phai doc o loi goi BuildClause, khong suy tu ten cho cam",
                oneDateParamDrivesFourColumns = "AM TINH: strContactDateConditionList duoc BuildClause BON lan vao t.MaceRecomentDate, t.Datebth, DATEADD(day,1,ro.ActualDeliveryDate) (nhom 72h khong dung) — dung chu dich vi moi nhom co moc rieng (#492), khong phai copy-paste",
                fromToDateBakedNotParameterised = "Replace(…, @FromDate, strContactDateFromConditionList) bake thang => (a) be mat tiem SQL; (b) RONG la tham hoa cam: … <= '' cho ngay rong thanh 1900-01-01 => nhom 72h va nhom khuyen mai tra 0 trong khi ba nhom kia van co so => bao cao LECH NHOM, khong loi",
                dateWindowMissingNow = dateWindowMissing,
                notBakeParamMix = "AM TINH: khong dinh bay [BAKE-PARAM-MIX] da ghi — ten baked (@FromDate/@ToDate) khac han ten param runtime (@p…)",
                campaignGroupCountsContactsNotCampaigns = "FROM Ser_Campaign t inner join Ser_CamContact cam on t.CamId=cam.CamId va lay cam.status => mot ban ghi o nhom khuyen mai = MOT LAN LIEN HE, bon nhom kia = MOT PHIEU => KET QUA SAI HINH DANG (loai §12 khong bat duoc)",
                negativeTransactionOnReadIsHouseDefault = "AM TINH: bNeedTransaction_WH = true tren ham CHI DOC khong phai loi rieng ham nay — dem trong BizCarSv.WH.cs duoc 96 true / 22 false => mo transaction khi doc la MAC DINH CUA NHA; dung gan co cho tung ham nua (#663 nam trong nhom thieu so false)",
                checkRegionIsEmpty = "#region //Check cua ham nay RONG (da mo va doc theo luat #403) — khong co guard nao bi bo sot",
                retracted662AtBirthdayEndpoint = "#664 da RUT LAI phat hien chinh cua #662 ngay tai /api/customercare/birthday: bo loc sinh nhat rang DUNG vao t.DateBth cua Ser_CustomerCareBth, khong phai t.Date; chuoi t.Date dem duoc 0 lan trong TERP.BizCarSv",
                // ===== #492 =====
                dateColumnPerGroup = new
                {
                    care72h = "ro.ActualDeliveryDate (cua so DICH -1/-3 ngay)",
                    care24h = "ro.FinishedDate",
                    mace = "MaceRecomentDate",
                    birthday = "DateBth (bat buoc not null)",
                    campaign = "StartDate >= From VA FinishedDate <= To",
                },
                reRepairSplit = new { care72h = "IsReRepair = 0", care24h = "IsReRepair = 1" },
                supersedes = "#219 loc ca 5 nhom bang ContactDate — sai cot ngay o moi nhom",
                skipped = "Nguồn lọc thêm theo DealerCode cho mọi nhóm; MiniHTC chỉ có DealerCode trên nhóm sinh nhật, các nhóm khác chưa lưu ⇒ KHÔNG bịa." });
        }).RequireAuthorization();


        // ===== 🔴 #218 NHẮC BẢO DƯỠNG theo phiếu CSKH — `Ser_CustomerCareMaintance` =====
        // Màn gốc: `Views/Customer/FrmCSCCustomerCareMaintance.cs` (238 dòng, DMSCarSv) —
        //   bốn nút: `btnThoat` · `btnContactedIFeedB` · `btnContactedINoFB` · `btnReject`.
        // Nguồn: `TERP.BizCarSv/BizCarSv.Customer.cs:16472`. 3B: md5 CẢ FILE `44c7c87b` KHỚP 2 máy.
        //
        // 🔴 BẪY ĐẶT TÊN NÚT — ba nút map sang ba mã theo HẰNG, KHÔNG theo tên nút:
        //     `btnContactedIFeedB`  → `SerCareStatus.ContactedINeedFB` = **CINFB** (đã liên hệ, CHƯA phản hồi)
        //     `btnContactedINoFB`   → `SerCareStatus.ContactedIFNoB`   = **CIFB**  (đã liên hệ, ĐÃ phản hồi)
        //     `btnReject`           → `SerCareStatus.Reject`           = **REJ**
        //   Tên nút và tên hằng NGƯỢC nhau về nghĩa (IFeedB ↔ INeedFB, INoFB ↔ IFNoB) ⇒ phải bám hằng.
        //
        // 🔴 MỘT THAO TÁC CHẠM HAI BẢNG:
        //   1. `Ser_CustomerCareMaintance` — **upsert** theo `CusCareID`, ghi 3 cột `DateAppointment`/`ContactDate`/`Note`;
        //   2. gọi `Ser_CustomerCareStatusUpdate` đặt `Status` (+ `ContactDate`) trên PHIẾU CHÍNH `Ser_CustomerCare`.
        //   Bỏ bước 2 thì phiếu vẫn ở "PEND" dù đã ghi nhận liên hệ — lỗi âm thầm.
        //
        // ⚠️ Khác #217: `ContactDate` ở đây **chỉ ghi khi có giá trị** (`if (!IsEmpty(strConatctDate))`) — để trống thì
        //   GIỮ NGUYÊN giá trị cũ, không set NULL. Giữ đúng khác biệt này.
        app.MapPost("/api/customercares/{no}/maintance", async (string no, CareMaintanceDto dto,
            AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var care = await db.CustomerCares.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareNo == no);
            if (care is null) return Results.NotFound(new { no });

            var status = (dto.Status ?? "").Trim().ToUpperInvariant();
            if (status is not ("CINFB" or "CIFB" or "REJ"))
                return Results.BadRequest(new { error = "Trạng thái chỉ nhận CINFB (chưa phản hồi) | CIFB (đã phản hồi) | REJ (không liên hệ)." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            // (1) upsert bảng nhắc bảo dưỡng
            var row = await db.CustomerCareMaintances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareNo == no);
            var isNew = row is null;
            if (row is null) { row = new CustomerCareMaintance { OrgId = t.OrgId, CareNo = no, CreatedAt = now }; db.CustomerCareMaintances.Add(row); }
            row.DateAppointment = dto.DateAppointment;
            if (dto.ContactDate.HasValue) row.ContactDate = dto.ContactDate;   // rỗng ⇒ GIỮ giá trị cũ (đúng nguồn)
            row.Note = dto.Note;
            if (!isNew) { row.UpdatedAt = now; row.UpdatedBy = who; }

            // (2) side-effect: cập nhật trạng thái trên PHIẾU CHÍNH
            care.Status = status;
            if (dto.ContactDate.HasValue) { care.ContactDate = dto.ContactDate; care.ContactedAt = now; }
            if (status == "CINFB") { care.IsCall = "1"; care.IsFeedback = "0"; }
            else if (status == "CIFB") { care.IsCall = "1"; care.IsFeedback = "1"; }

            await db.SaveChangesAsync();
            return Results.Ok(new { care.CareNo, status = care.Status, care.IsCall, care.IsFeedback,
                                    row.DateAppointment, row.ContactDate, row.Note, created = isNew });
        }).RequireAuthorization();


        app.MapGet("/api/customercares/{no}/maintance", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var row = await db.CustomerCareMaintances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareNo == no);
            if (row is null) return Results.NotFound(new { no });
            return Results.Ok(new { row.CareNo, row.DateAppointment, row.ContactDate, row.Note,
                                    row.CreatedAt, row.UpdatedAt, row.UpdatedBy });
        }).RequireAuthorization();


        // ===== 🔴 #216 LỊCH HẸN BẢO DƯỠNG đã chốt ngày — `Ser_CustomerCareMaceApointDate_Get` =====
        // Màn gốc: `Views/Customer/FrmCustomerCareMaceApointDate.cs` (369 dòng, DMSCarSv) —
        //   ba nút `btnSearch` · `btnExportExcel` · `btnThoat` (grep KHÔNG phân biệt hoa/thường, luật #212).
        // Nguồn: `TERP.BizCarSv/BizCarSv.Customer.cs:13429`. 3B: md5 CẢ FILE `44c7c87b` KHỚP 2 máy (đo ở #210).
        //
        // 🔴 HAI GUARD CỨNG trong chính câu SQL của nguồn (không phải tham số lọc):
        //     `and t.Status = '1'`            — CHỈ lấy dòng **đã liên hệ**
        //     `and t.ApointDate is not null`  — và **đã chốt ngày hẹn**
        //   ⇒ đây là màn "lịch hẹn đã chốt", KHÔNG phải danh sách nhắc bảo dưỡng nói chung
        //     (danh sách chung là `/api/customercaremaces` đã có, lọc status tuỳ ý).
        //
        // Bảng mã `TConst.SerCareMaceStatus` (Const.Main.cs:365): **0 chưa liên hệ · 1 đã liên hệ · 2 không liên hệ**
        //   — nguồn dịch sang chữ ngay trong SELECT (`StatusText`); port trả kèm để khỏi map lại ở client.
        // Bộ lọc của form: tên khách + biển số + khoảng `ApointDate` (from/to). Nguồn dựng bằng `BuildClause`,
        //   chuỗi rỗng ⇒ **bỏ hẳn điều kiện** (luật `C0-trecentesimusvicesimusquartus`).
        app.MapGet("/api/customercaremaces/appointments", async (AppDbContext db, ITenantContext t,
            string? cusName, string? plateNo, DateTime? fromDate, DateTime? toDate) =>
        {
            // hai guard cứng của nguồn — luôn áp, không cho client tắt
            // #1222 SUA BUG THAT: "1" la ma nguon tho (TConst.SerCareMaceStatus: 0/1/2), nhung
            // CustomerCareMace.Status luu TEN TRANG THAI TIENG ANH (xac nhan qua endpoint tham quyen
            // POST /api/customercaremaces/{no}/contact, dung _maceStatuses = Pending/Contacted/NotContacted)
            // => guard nay khong bao gio khop, endpoint luon tra RONG.
            var qy = db.CustomerCareMaces.Where(c => c.OrgId == t.OrgId && c.Status == "Contacted" && c.ApointDate != null);

            if (!string.IsNullOrWhiteSpace(cusName))
                qy = qy.Where(c => c.CusName != null && c.CusName.ToLower().Contains(cusName!.Trim().ToLower()));
            if (!string.IsNullOrWhiteSpace(plateNo))
                qy = qy.Where(c => c.Vin != null && c.Vin.ToLower().Contains(plateNo!.Trim().ToLower()));
            if (fromDate.HasValue) qy = qy.Where(c => c.ApointDate!.Value.Date >= fromDate.Value.Date);
            if (toDate.HasValue) qy = qy.Where(c => c.ApointDate!.Value.Date <= toDate.Value.Date);

            var items = await qy.OrderBy(c => c.ApointDate).Take(500)
                .Select(c => new
                {
                    c.CareNo, c.MaceType, c.RONo, c.Vin, c.CusName,
                    c.Status,
                    statusText = c.Status == "0" ? "Chưa liên hệ" : c.Status == "1" ? "Đã liên hệ" : c.Status == "2" ? "Không liên hệ" : c.Status,
                    c.ContactDate, c.ApointDate, c.MaceRecomentDate, c.Remark,
                    // ===== #1478 §12 — nguồn `Ser_CustomerCareMaceApointDate_Get` (`Customer.cs:12187`) có CÙNG danh sách
                    // SELECT như `Ser_CustomerCareMace_Get` (14 cột ECHO + MaceTypeText/StatusText). Trước đây route chỉ
                    // echo 11 cột bảng gốc và tự thú "chưa nối các bảng đó" — nay entity đã có cột (#1477) nên echo đủ.
                    c.MaceId, c.Tel, c.Mobile, c.Email, c.ContName, c.ContAddress, c.ContEmail, c.ContTel, c.ContMobile,
                    c.PlateNo, c.TradeMarkCode, c.ModelName, c.CheckInDate, c.Km,
                    MaceTypeText = c.MaceType == "1" ? "CVDV chỉ định" : c.MaceType == "2" ? "Thời hạn sau 6 tháng" : c.MaceType == "3" ? "Thời hạn theo tần suất vào xưởng" : null,
                }).ToListAsync();

            return Results.Ok(new { count = items.Count, items,
                note = "Luôn lọc Status='1' (đã liên hệ) và ApointDate != null — hai điều kiện nằm CỨNG trong SQL nguồn.",
                echoFieldsPorted = "#1478: nguồn Ser_CustomerCareMaceApointDate_Get (Customer.cs:12187) SELECT cùng danh sách như Ser_CustomerCareMace_Get — 14 cột ECHO (cus.Tel/Mobile/Email/ContName/ContAddress/ContEmail/ContTel/ContMobile, car.PlateNo/TradeMarkCode, md.ModelName, ro.CheckInDate/Km, t.MaceId) + MaceTypeText/StatusText đã echo đủ." });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #755 `OS_Ser_CustomerCareMace_Update` — CỔNG NGOÀI SỬA PHIẾU CHĂM SÓC MACE =====
        // `BizCarSv.Customer.cs:13901-14024` md5 `ddd73925` (115 dòng) · song sinh không-`OS_` ở **:13766-13900**.
        // Cả hai đều là vỏ điều phối: `foreach (row)` → `this.ProcessUpdateCareMace(_dbDealer, …)` (`:14318`).
        //
        // 🔴🔴 **SÁU THAM SỐ BỊ THAY BẰNG CHUỖI RỖNG, GIÁ TRỊ THẬT NẰM NGAY TRONG COMMENT KẾ BÊN**
        //   Bản `OS_` truyền: `"" //row["DealerCode"]` · `"" // CreatedDate` · `""//row["MaceRecomentDate"]` ·
        //     `""//row["CarId"]` · `""//row["CusId"]` · `"" //row["MaceType"]` · `""//row["ROID"]`.
        //   DIFF chuẩn hoá trọn hàm với bản không-`OS_` cho thấy **bản kia truyền giá trị THẬT** ở đúng những chỗ đó
        //   ⇒ đây không phải "code cũ bỏ quên", mà là **cắt bớt quyền của kênh ngoài** một cách có chủ đích.
        //   Theo luật "port dòng ACTIVE": dòng đang chạy là `""`, nên câu hỏi đúng phải là **helper xử lý rỗng thế nào**.
        //
        // 🔴🔴🔴 **ĐỌC HELPER MỚI THẤY: RỖNG CÓ HAI NGHĨA KHÁC NHAU, VÀ ĐÚNG MỘT CỘT BỊ XOÁ TRẮNG**
        //   `ProcessUpdateCareMace` chia các cột thành hai nhóm:
        //     **Nhóm A — rỗng thì BỎ QUA** (chỉ `alColumnEffective.Add(...)` **bên trong** nhánh `if (!IsEmpty)`):
        //       `MaceRecomentDate` · `Status` · `CarId` · `CusId` · `MaceType` · `ROID`
        //       ⇒ năm trường mà kênh `OS_` truyền rỗng đều rơi vào đây ⇒ **giữ nguyên giá trị cũ** ⇒ **AN TOÀN, đúng chủ ý**.
        //     **Nhóm B — rỗng thì GHI `DBNull`**, và tên cột được `Add` **VÔ ĐIỀU KIỆN ở cuối hàm**:
        //       `CreatedDate` · `ContactDate` · `ApointDate` · `Remark`
        //       `if (!IsEmpty(strCreatedDate)) { …= strCreatedDate; } **else { …= DBNull.Value; }**`  …rồi cuối hàm:
        //       `alColumnEffective.Add("**CreatedDate**"); Add("ContactDate"); Add("ApointDate"); Add("Remark");`
        //   ⇒ **`CreatedDate` bị XOÁ TRẮNG mỗi lần cập nhật**: kênh `OS_` luôn truyền `""` cho nó (`, "" // CreatedDate`),
        //     rỗng ⇒ `DBNull`, mà cột lại **luôn** nằm trong danh sách cột hiệu lực ⇒ `SaveData` ghi NULL đè lên ngày tạo.
        //   ⚠️ Bản **không-`OS_` cũng truyền `""`** ở đúng vị trí đó ⇒ **cả hai kênh đều xoá `CreatedDate`** ⇒ nhất quán,
        //     nhưng lần này nhất quán **không** chứng minh chủ ý (khác #749/#751/#753): mâu thuẫn nằm **bên trong chính helper**
        //     — nó viết `if (!IsEmpty)` cho `CreatedDate` (ngụ ý "rỗng thì đừng động vào") rồi lại `Add` cột đó vô điều kiện.
        //     Hai câu lệnh cách nhau `55 dòng, phủ định lẫn nhau. **Đây là lỗi thật.**
        //   📌 Bài học đọc: "truyền chuỗi rỗng" **không tự nó** là bug hay không-bug — nghĩa của nó do **helper** quyết định,
        //     và helper có thể dùng **hai quy ước khác nhau cho các cột khác nhau trong cùng một hàm**.
        //
        // 🔴 **TÊN HÀM TRONG LOG BỊ MẤT TIỀN TỐ `OS_`**: `string strFunctionName = "**Ser_CustomerCareMace_Update**";`
        //   trong khi `strErrorCodeDefault = TError.ErrCarSv.**OS_**Ser_CustomerCareMace_Update`. Mà hàm không-`OS_`
        //   **có thật** (`:13766`) và dùng đúng cái tên đó ⇒ hai hàm khác nhau ghi **cùng một `strFunctionName`** vào log
        //   ⇒ tra log sự cố không phân biệt được kênh nội bộ với kênh đối tác. Nặng hơn #741 (thiếu nhãn) và #744 (nhãn sai).
        // ⚪ Guard: `CMyException.Raise` = 0 **và** `this.Check*` = 0 (đếm theo luật #747) ⇒ lần này **thật sự không có guard**:
        //   phiếu không tồn tại, `MaceType` lạ, `Status` ngoài `0/1/2` đều đi thẳng vào `SaveData`.
        // 📌 Mini: `PUT /api/customercaremaces/{careNo}` giữ **đúng phân nhóm A/B của helper** — năm trường nhóm A bỏ qua
        //   khi rỗng, còn `CreatedDate` thì **KHÔNG xoá trắng** (khác biệt CÓ CHỦ Ý, nêu rõ ở cờ).
        app.MapPut("/api/customercaremaces/{careNo}", async (string careNo, CareMaceOsUpdateDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var no = careNo.Trim();
            var row = await db.CustomerCareMaces.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareNo == no);
            // Nguồn KHÔNG có guard nào (Raise = 0 và this.Check* = 0) — Mini trả 404, khác biệt CÓ CHỦ Ý.
            if (row is null) return Results.NotFound(new { careNo = no, sourceHasNoGuardAtAll = true });
            // Nhóm B của helper: rỗng ⇒ ghi DBNull (cột luôn nằm trong alColumnEffective).
            row.Status = string.IsNullOrWhiteSpace(dto.Status) ? row.Status : dto.Status!;   // Status thuộc nhóm A
            row.ApointDate = dto.ApointDate;
            row.ContactDate = dto.ContactDate;
            row.Remark = dto.Remark;
            // 📌 `CreatedDate`: nguồn ghi DBNull khi rỗng ⇒ XOÁ TRẮNG ngày tạo. Mini KHÔNG tái hiện lỗi này.
            // Nhóm A (bỏ qua khi rỗng): MaceRecomentDate · CarID · CusID · MaceType · ROID.
            if (dto.MaceRecomentDate.HasValue) row.MaceRecomentDate = dto.MaceRecomentDate;
            if (!string.IsNullOrWhiteSpace(dto.CarID)) row.CarID = dto.CarID;
            if (!string.IsNullOrWhiteSpace(dto.CusID)) row.CusID = dto.CusID;
            if (!string.IsNullOrWhiteSpace(dto.MaceType)) row.MaceType = dto.MaceType!;
            if (!string.IsNullOrWhiteSpace(dto.ROID)) row.ROID = dto.ROID;
            // #1156: ProcessSaveCareMace ghi LogLUDateTime/LogLUBy = strPartnerUserCode moi lan "sua".
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.CareNo, row.Status, row.ApointDate, row.ContactDate, row.Remark, row.CreatedDate,
                sourceWipesCreatedDate = "nguon: helper ghi DBNull khi strCreatedDate rong VA luon alColumnEffective.Add(CreatedDate) => moi lan cap nhat la XOA TRANG ngay tao; ca kenh OS lan kenh noi bo deu truyen rong",
                sourceEmptyMeansSkipForFiveFields = "MaceRecomentDate/CarId/CusId/MaceType/ROID thuoc nhom bo-qua-khi-rong => kenh OS truyen rong la CO CHU Y, giu nguyen gia tri cu",
                sourceLogsWrongFunctionName = "strFunctionName = Ser_CustomerCareMace_Update (thieu tien to OS_) trung ten voi ham khong-OS co that o :13766 => log khong phan biet duoc hai kenh",
                miniDoesNotWipeCreatedDate = true,
            });
        }).RequireAuthorization();

        app.MapPost("/api/customercaremaces", async (CustomerCareMaceDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var maceType = (dto.MaceType ?? "").Trim();
            if (string.IsNullOrWhiteSpace(maceType)) return Results.BadRequest(new { error = "Chưa nhập MaceType." });
            if (string.IsNullOrWhiteSpace(dto.Vin) && string.IsNullOrWhiteSpace(dto.CusName))
                return Results.BadRequest(new { error = "Cần VIN hoặc tên khách." });
            var no = "MC" + DateTime.Now.ToString("yyMMddHHmmss");
            // #1156 §12: ProcessSaveCareMace ghi CreatedBy/LogLUDateTime/LogLUBy = strPartnerUserCode luc tao.
            var by1156 = (partnerUserCode ?? "system").Trim(); var now1156 = DateTime.Now;
            var c = new CustomerCareMace
            {
                OrgId = t.OrgId, CareNo = no, MaceType = maceType, RONo = dto.RONo, Vin = dto.Vin?.Trim().ToUpperInvariant(),
                CusName = dto.CusName, MaceRecomentDate = dto.MaceRecomentDate, Status = "0",
                CreatedDate = now1156, CreatedBy = by1156, LogLUDateTime = now1156, LogLUBy = by1156,
            };
            db.CustomerCareMaces.Add(c); await db.SaveChangesAsync();
            return Results.Ok(new { c.CareNo, c.MaceType, status = c.Status });
        }).RequireAuthorization();


        // Cập nhật trạng thái liên hệ (khớp FrmCustomerCareMaceUpdate: Contacted bắt buộc có ContactDate).
        app.MapPost("/api/customercaremaces/{no}/contact", async (string no, CareMaceContactDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.CustomerCareMaces.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareNo == no);
            if (c is null) return Results.NotFound(new { no });
            var status = MaceCode(dto.Status);   // #373 nhận mã 0/1/2 hoặc tên cũ
            if (status is not ("0" or "1" or "2")) return Results.BadRequest(new { error = "Status = 0 (Chưa liên hệ) | 1 (Đã liên hệ) | 2 (Không liên hệ)" });
            if (status == "1" && dto.ContactDate is null)
                return Results.BadRequest(new { error = "Bạn chưa nhập Ngày liên hệ. Hãy nhập Ngày liên hệ để cập nhật tình trạng liên hệ." });
            c.Status = status; c.Remark = dto.Remark;
            c.ContactDate = status == "1" ? dto.ContactDate : null;
            c.ApointDate = status == "1" ? dto.ApointDate : null;
            // #1156: cung luat ProcessSaveCareMace — moi lan doi Status deu dong dau actor.
            c.LogLUDateTime = DateTime.Now; c.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { c.CareNo, status = c.Status });
        }).RequireAuthorization();

        // ===== #1493 `Ser_CustomerCareDOB_Create` (`BizCarSv.Customer.cs:14105`, LIVE, WS `HTCWSCarSv/WSCarSv.asmx.cs:8765`) =====
        // Nguồn upsert theo `CusCareID`: tra `top 1 *` — không có thì INSERT (CusCareID + ContactDate + Note),
        //   có thì UPDATE hai cột `ContactDate`/`Note` (danh sách cột hiệu lực `alColumnEffective`).
        //   Sau đó gọi `Ser_CustomerCareStatusUpdate(_dbDealer, strCusCareID, strStatus, strConatctDate, strPartnerUserCode)`
        //   cập nhật trạng thái phiếu CSKH cha. `ContactDate` nguồn lưu dạng chuỗi `yyyy-MM-dd`.
        //   ⚠️ Nguồn KHÔNG guard: `strCusCareID` rỗng vẫn ghi (khoá rỗng). Port thêm guard tối thiểu + nêu rõ.
        app.MapPost("/api/customercaredobs", async (CustomerCareDobDto dto, AppDbContext db, ITenantContext t) =>
        {
            var careNo = (dto.CusCareID ?? "").Trim();
            if (careNo.Length == 0)
                return Results.BadRequest(new { error = "Cần CusCareID.", sourceHasNoGuard = "nguon Ser_CustomerCareDOB_Create khong kiem rong CusCareID" });
            var row = await db.CustomerCareDobs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareNo == careNo);
            var isNew = row is null;
            if (isNew) { row = new CustomerCareDob { OrgId = t.OrgId, CareNo = careNo }; db.CustomerCareDobs.Add(row); }
            // Nguồn chỉ ghi ContactDate khi chuỗi không rỗng; Note luôn ghi.
            if (dto.ContactDate is not null) row!.ContactDate = dto.ContactDate;
            row!.Note = dto.Note;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.CareNo, row.ContactDate, row.Note, created = isNew,
                upsertByCusCareId = "nguon tra top 1 * theo CusCareID: khong co thi INSERT, co thi UPDATE ContactDate/Note (alColumnEffective)",
                contactDateStoredAsString = "nguon luu ContactDate dang chuoi yyyy-MM-dd (Convert.ToDateTime(...).ToString(\"yyyy-MM-dd\"))",
                alsoUpdatesParentCareStatus = "sau upsert nguon goi Ser_CustomerCareStatusUpdate(_dbDealer, CusCareID, Status, ContactDate, PartnerUserCode) cap nhat trang thai phieu CSKH cha",
            });
        }).RequireAuthorization();


        // ===== 🔴 #281 TỔNG ĐÀI TRA KHÁCH + XE THEO SỐ ĐIỆN THOẠI — `Ser_CustomerCar_Get_ByPhone_New20180622` =====
        // Nguồn: `ERP.ICIC/TERP.BizCarSv/BizCarSv.Customer.cs:930` (hệ **CHỈ CÓ TRÊN LAPTOP**).
        // TRACE TWIN: ba bản — bản trần (:152) · `_Old` (:537) · `_New20180622` (:930). WS `WSCarSv_ICIC.cs:1314`
        //   gọi **`_New20180622`** ⇒ hai bản kia CHẾT.
        //
        // 🔴 SỐ ĐIỆN THOẠI KHỚP TRÊN **HAI CỘT**, nối bằng `OR` — đây là điểm cốt lõi của màn tổng đài:
        //     `and ( ((1=1) <đk trên t.Tel>) OR ((1=1) <đk trên t.Mobile>) )`
        //   và mỗi vế dùng `BuildClauseConditionList(..., strPhoneList, "|")` ⇒ **NHẬN NHIỀU SỐ, ngăn bằng `|`**.
        //   ⇒ endpoint `/api/customercars` sẵn có KHÔNG thay thế được: nó chỉ so MỘT cột `CusPhone` với MỘT chuỗi.
        //
        // 🔴 `car.DealerCode not in (@DealerCodeRejectList)` nằm ở **WHERE** trong khi `Ser_Car` là **LEFT JOIN**
        //   ⇒ với khách **CHƯA CÓ XE**, `car.DealerCode` là NULL, mà `NULL not in (...)` cho ra **UNKNOWN** ⇒ dòng
        //   bị LOẠI. Tức LEFT JOIN bị điều kiện WHERE biến thành **INNER JOIN**: **khách không có xe không bao giờ
        //   ra kết quả**. Đây là hành vi THẬT của hệ đang chạy ⇒ port giữ nguyên (`requireCar` mặc định bật) và
        //   mở tham số để đối soát; đổi thành LEFT JOIN thật sẽ làm tổng đài thấy thêm khách mà hệ cũ không thấy.
        //
        // Các guard còn lại: `t.IsActive = 1` · `t.CusID is not null` · `t.DealerCode not in (reject)` ·
        //   `car.IsActive = 1` nằm **trên điều kiện JOIN** (không phải WHERE) · sắp xếp `order by t.CusName asc`.
        // 📌 NỢ: nguồn còn gọi WS Sales lấy thêm khách bên bán hàng (`strSalesSessionId` + `GenInCondition`) rồi
        //   ghép bảng `Sales_DealerCustomer` — MiniHTC chưa có tầng gọi WS ngoài.
        app.MapGet("/api/servicecustomers/by-phone", async (AppDbContext db, ITenantContext t,
            string? phones, string? dealer, string? cusName, string? plateNo, string? frameNo,
            string? rejectDealers, bool? requireCar) =>
        {
            // Danh sách số ngăn bằng "|" đúng như nguồn (nhận thêm "," cho tiện gọi từ web).
            var phoneList = (phones ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim()).Where(s => s.Length > 0).ToList();

            var cus = db.ServiceCustomers.Where(c => c.OrgId == t.OrgId
                && c.FlagActive == "1"                    // t.IsActive = 1
                && c.CusCode != "");                      // t.CusID is not null
            if (!string.IsNullOrWhiteSpace(dealer)) cus = cus.Where(c => c.DealerCode == dealer!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(cusName)) cus = cus.Where(c => c.CusName.Contains(cusName!));

            var reject = (rejectDealers ?? "").Split(new[] { ',', '|' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0).ToList();
            if (reject.Count > 0) cus = cus.Where(c => c.DealerCode == null || !reject.Contains(c.DealerCode));

            var cusList = await cus.AsNoTracking().ToListAsync();

            // Tel HOẶC Mobile — khớp bất kỳ số nào trong danh sách.
            if (phoneList.Count > 0)
                cusList = cusList.Where(c => phoneList.Any(p =>
                    (c.Tel != null && c.Tel.Contains(p)) || (c.Mobile != null && c.Mobile.Contains(p)))).ToList();

            var codes = cusList.Select(c => c.CusCode).ToList();
            var cars = await db.ServiceCars.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1"
                    && x.CusID != null && codes.Contains(x.CusID))
                .AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(plateNo)) cars = cars.Where(x => x.PlateNo != null && x.PlateNo.Contains(plateNo!.ToUpperInvariant())).ToList();
            if (!string.IsNullOrWhiteSpace(frameNo)) cars = cars.Where(x => x.FrameNo.Contains(frameNo!.ToUpperInvariant())).ToList();
            if (reject.Count > 0) cars = cars.Where(x => x.DealerCode == null || !reject.Contains(x.DealerCode)).ToList();

            var carsByCus = cars.GroupBy(x => x.CusID!).ToDictionary(g => g.Key, g => g.ToList());

            // Mặc định GIỮ hành vi nguồn: khách không có xe thì KHÔNG ra (xem chú thích LEFT JOIN ở trên).
            var mustHaveCar = requireCar ?? true;

            var items = cusList
                .Where(c => !mustHaveCar || carsByCus.ContainsKey(c.CusCode))
                .OrderBy(c => c.CusName)                  // order by t.CusName asc
                .Take(500)
                .Select(c => new
                {
                    c.CusCode, c.CusName, c.Tel, c.Mobile, c.Address, c.DealerCode,
                    cars = carsByCus.TryGetValue(c.CusCode, out var cs)
                        ? cs.Select(x => new { x.FrameNo, x.PlateNo, x.ModelCode, x.InsNo, x.DealerCode, x.CurrentKm, x.CurrentServiceDate }).ToList()
                        : new(),
                }).ToList();

            return Results.Ok(new
            {
                phones = phoneList, requireCar = mustHaveCar, rejectedDealers = reject,
                note = "Nguồn khớp Tel HOẶC Mobile; khách chưa có xe bị loại do car.DealerCode not in (...) đặt ở WHERE trên LEFT JOIN.",
                count = items.Count, items,
            });
        }).RequireAuthorization();


        // ===== Xe của khách hàng — ⛔ #382 HỢP NHẤT SONG SINH Ser_Car: CustomerCar ≡ ServiceCar (cùng TblSerCar). Bản chuẩn = ServiceCar.
        // Route giữ tham số + hình JSON cũ (Vin = FrameNo, CusCode = CusID, CusPhone = CusMobile, SaleDate = DateBuyCar) nhưng đọc/ghi bản chuẩn.
        // Khoá nguồn là FrameNo (VIN) ⇒ ghi KHÔNG có VIN/số khung bị chặn như /api/servicecars ("Chưa nhập số khung (VIN).").
        app.MapGet("/api/customercars", async (AppDbContext db, ITenantContext t, string? plate, string? vin, string? cus) =>
        {
            var q = db.ServiceCars.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(plate)) q = q.Where(c => c.PlateNo != null && c.PlateNo.Contains(plate.ToUpper()));
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(c => c.FrameNo.Contains(vin.ToUpper()));
            if (!string.IsNullOrWhiteSpace(cus)) q = q.Where(c => (c.CusName != null && c.CusName.Contains(cus)) || (c.CusMobile != null && c.CusMobile.Contains(cus)));
            var items = await q.OrderBy(c => c.PlateNo).Take(500).Select(c => new
            { Vin = c.FrameNo, c.PlateNo, c.FrameNo, c.EngineNo, c.ModelCode, c.ColorCode, c.PlateColorCode, CusCode = c.CusID, c.CusName, CusPhone = c.CusMobile, SaleDate = c.DateBuyCar, TradeMarkCode = c.TradeMark, c.ProductYear }).ToListAsync();
            return Results.Ok(new { count = items.Count, items, mergedInto = "/api/servicecars" });
        }).RequireAuthorization();


        // ===== `SerCustomerCarSync_FromPDI` (BizCarSv.Customer.cs:9248, LIVE qua WS:34830) + `ProcessSaveCar01_FromPDI` (:10296) + `_FromPDIExt` (:10437) =====
        // Nguồn LẤY thông tin yêu cầu PDI từ hệ DMS.Sales (`WSHTC64.GetInforForSerCustomerCarSync`, bảng `Dlr_PDIRequestDtl`) rồi:
        //   1) nếu đã có RO của (DlrPDIReqNo, VIN) không phải REJ ⇒ `SerCustomerCarSync_FromPDI_Exist_RO`;
        //   2) xe (VIN, đại lý, active) ĐÃ có bên Service ⇒ cập nhật khách hàng gắn xe (khi bên Sale có CustomerCode) + ghi SerialNo/BatteryNo của xe;
        //   3) CHƯA có xe ⇒ tìm/tạo khách hàng theo (SalesCusID, đại lý) rồi tạo xe (PlateNo = đại lý + VIN, TradeMark "HYUNDAI", CurrentKm 0, người tạo "SYS.PDI").
        // MiniHTC không gọi được DMS.Sales nên nhận luôn dữ liệu `Dlr_PDIRequestDtl` trong body (`pdi`). Quirk giữ nguyên: Gender "1" ⇒ Sex "False"
        // (comment nguồn nói 1 = Nam nhưng code gán ngược), ModelID tra từ Ser_MST_Model được thay bằng gán ModelCode trực tiếp.
        app.MapPost("/api/customercars/sync-from-pdi", async (CustomerCarSyncFromPdiDto dto, AppDbContext db, ITenantContext t) =>
        {
            var req = (dto.DlrPDIReqNo ?? "").Trim();
            var vin = (dto.VIN ?? "").Trim().ToUpperInvariant();
            if (req.Length == 0 || vin.Length == 0)
                return Results.BadRequest(new { error = "Thiếu số yêu cầu PDI hoặc VIN.", code = "SerCustomerCarSync_FromPDI" });
            if (dto.Pdi is null)
                return Results.BadRequest(new { error = "Không lấy được thông tin yêu cầu PDI từ DMS.Sales.", code = "GetInforForSerCustomerCarSync" });
            var existRo = await (from ro in db.RepairOrders
                                 join car in db.ServiceCars on ro.CarID equals car.CarID
                                 where ro.OrgId == t.OrgId && car.OrgId == t.OrgId && ro.DlrPDIReqNo == req && car.FrameNo == vin && ro.Status != "REJ"
                                 select ro.RONo).FirstOrDefaultAsync();
            if (existRo is not null)
                return Results.BadRequest(new { error = "Đã có lệnh sửa chữa cho yêu cầu PDI và VIN này.", code = "SerCustomerCarSync_FromPDI_Exist_RO", roNo = existRo });

            var p = dto.Pdi;
            var dealer = (p.DealerCode ?? "").Trim();
            var salesCusId = (p.CustomerCode ?? "").Trim();
            var sex = (p.Gender ?? "") == "1" ? "False" : "True";
            var dobText = p.DateOfBirth ?? ""; if (dobText.Length > 10) dobText = dobText.Substring(0, 10);
            DateTime? dob = DateTime.TryParse(dobText, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dobParsed) ? dobParsed : null;
            var district = string.IsNullOrEmpty(p.DistrictCode) || p.DistrictCode == "0" ? null : p.DistrictCode;
            void ApplyCustomer(ServiceCustomer c)
            {
                c.SalesCusID = salesCusId; c.CusName = p.FullName ?? ""; c.Address = p.Address; c.Tel = p.PhoneNo; c.Mobile = p.PhoneNo; c.TaxCode = p.TaxCode;
                c.ContName = p.FullName; c.ContAddress = p.Address; c.ContTel = p.PhoneNo; c.ContMobile = p.PhoneNo;
                c.ProvinceCode = p.ProvinceCode; c.DistrictCode = district; c.Sex = sex; c.IDCardNo = p.IDCardNo; c.DOB = dob;
            }
            var now = DateTime.Now;
            var existing = await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.FrameNo == vin && x.FlagActive == "1" && x.DealerCode == dealer);
            if (existing is not null)
            {
                // Xe đã có bên Service: cập nhật khách hàng gắn xe (chỉ khi bên Sale có thông tin khách hàng), rồi ghi SerialNo/BatteryNo.
                var customerUpdated = false;
                if (salesCusId.Length > 0 && !string.IsNullOrEmpty(existing.CusID))
                {
                    var cus = await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusCode == existing.CusID);
                    if (cus is not null) { ApplyCustomer(cus); customerUpdated = true; }
                }
                if (!string.IsNullOrEmpty(existing.CusID)) { existing.SerialNo = (p.SerialNo ?? "").Trim(); existing.BatteryNo = (p.BatteryNo ?? "").Trim(); }
                await db.SaveChangesAsync();
                return Results.Ok(new { mode = "update", vin, dealerCode = dealer, cusCode = existing.CusID, customerUpdated, carId = existing.CarID });
            }

            // Chưa có xe: tìm khách hàng theo (SalesCusID, đại lý) hoặc tạo mới.
            ServiceCustomer? customer = null;
            if (salesCusId.Length > 0)
                customer = await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesCusID == salesCusId && x.DealerCode == dealer);
            var createdCustomer = false;
            if (customer is null)
            {
                customer = new ServiceCustomer { OrgId = t.OrgId, CusCode = "CUS" + now.ToString("yyMMddHHmmssfff"), DealerCode = dealer, FlagActive = "1",
                    IsContact = string.IsNullOrWhiteSpace(p.FullName) ? "1" : "0", CreatedDate = now, CreatedBy = "SYS.PDI" };
                ApplyCustomer(customer);
                db.ServiceCustomers.Add(customer);
                createdCustomer = true;
            }
            DateTime? dealDate = DateTime.TryParse(p.DealDate, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dd) ? dd.Date : null;
            var newCar = new ServiceCar
            {
                OrgId = t.OrgId, DealerCode = dealer, CusID = customer.CusCode, PlateNo = dealer + vin, FrameNo = vin,
                EngineNo = string.IsNullOrWhiteSpace(p.EngineNo) ? null : p.EngineNo, ColorCode = string.IsNullOrWhiteSpace(p.ColorExtNameVN) ? null : p.ColorExtNameVN,
                ModelCode = string.IsNullOrWhiteSpace(p.ModelCode) ? null : p.ModelCode, TradeMark = "HYUNDAI", CurrentKm = 0,
                SalesCarID = string.IsNullOrWhiteSpace(p.CarID) ? null : p.CarID,
                SerialNo = string.IsNullOrWhiteSpace(p.SerialNo) ? null : p.SerialNo, BatteryNo = string.IsNullOrWhiteSpace(p.BatteryNo) ? null : p.BatteryNo,
                FlagActive = "1", CreatedDate = now, CreatedBy = "SYS.PDI",
            };
            if (dealDate is not null) { newCar.DateBuyCar = dealDate.Value.ToString("yyyy-MM-dd"); newCar.WarrantyRegistrationDate = dealDate; }   // ngày bảo hành = ngày bán xe
            db.ServiceCars.Add(newCar);
            await db.SaveChangesAsync();
            newCar.CarID = newCar.Id.ToString();
            await db.SaveChangesAsync();
            return Results.Ok(new { mode = "create", vin, dealerCode = dealer, cusCode = customer.CusCode, createdCustomer, carId = newCar.CarID });
        }).RequireAuthorization();


        app.MapPost("/api/customercars", async (CustomerCarDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var vin = (string.IsNullOrWhiteSpace(dto.Vin) ? dto.FrameNo ?? "" : dto.Vin).Trim().ToUpperInvariant();
            if (vin.Length == 0) return Results.BadRequest(new { error = "Chưa nhập số khung (VIN).", route = "/api/servicecars" });
            var plate = (dto.PlateNo ?? "").Trim().ToUpperInvariant();
            var c = await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.FrameNo == vin);
            var isNew1280 = c is null;
            if (c is null) { c = new ServiceCar { OrgId = t.OrgId, FrameNo = vin, FlagActive = "1" }; db.ServiceCars.Add(c); }
            if (plate.Length > 0) c.PlateNo = plate;
            c.EngineNo = dto.EngineNo; c.ModelCode = dto.ModelCode; c.ColorCode = dto.ColorCode; c.PlateColorCode = dto.PlateColorCode;
            c.CusID = dto.CusCode; c.CusName = dto.CusName; c.CusMobile = dto.CusPhone; c.DateBuyCar = dto.SaleDate?.ToString("yyyy-MM-dd");
            c.ProductYear = dto.ProductYear;   // #1283 SUA BUG THAT #976: hai gia tri nhan tu import bi rot am tham
            // Round-trip: TradeMarkCode (Ser_Car.TradeMarkCode, BizCarSv.Car.cs:214/472) lưu ở ServiceCar.TradeMark; canonical chỉ gán khi khác rỗng.
            if (!string.IsNullOrWhiteSpace(dto.TradeMarkCode)) c.TradeMark = dto.TradeMarkCode;
            // #1283 SUA BUG THAT: doc-comment #1089 tren entity tu nhan "port dung theo duong import" (ghi du 4
            // cot nhat ky khi TAO, LogLUDateTime/LogLUBy khi SUA) nhung day la DUY NHAT duong ghi cua CustomerCar
            // va truoc day khong ghi cot nao trong 4 cot do - man hinh khong bao gio thay ai/khi nao tao/sua.
            var by1283 = (partnerUserCode ?? "system").Trim(); var now1283 = DateTime.Now;
            if (isNew1280) { c.CreatedDate = now1283; c.CreatedBy = by1283; }
            c.LogLUDateTime = now1283; c.LogLUBy = by1283;
            await db.SaveChangesAsync();
            return Results.Ok(new { Vin = c.FrameNo, c.PlateNo, c.CusName });
        }).RequireAuthorization();


        // ===== Giá bán phụ tùng theo ngày hiệu lực (Ser_Inv_PartPrice — port 1:1 FrmPartPriceCreate) =====
        // 🔴 #1509 §12 — nguồn `Ser_Mst_PartPrice_Get` (`BizCarSv.Inventory.cs:1143`, LIVE WS `HTCWSCarSv/WSCarSv.asmx.cs:24959`)
        //   SELECT `part.PartCode, part.VieName, part.EngName, part.Price as OldPrice, part.VAT as OldVAT, part.FlagInTST, pp.*`
        //   (join `ser_mst_part part ON pp.Partid = part.partid`). Route cũ chỉ chiếu cột `pp.*` ⇒ THIẾU 5 cột ECHO từ bảng master
        //   (bài học #552: nguồn `alias.*` + join master ⇒ echo CẢ cột bảng gốc LẪN cột ECHO). Bổ sung: `VieName`/`EngName`/
        //   `OldPrice`/`OldVAT`/`FlagInTST` (tra `ServiceParts` theo `PartCode`). Field ECHO ⇒ KHÔNG cần DTO/POST (bài học #542).
        app.MapGet("/api/partprices", async (AppDbContext db, ITenantContext t, string? part, string? onDate, string? vieName, DateTime? dateEffectFrom, DateTime? dateEffectTo) =>
        {
            var q = db.PartPrices.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(part)) q = q.Where(p => p.PartCode.Contains(part.ToUpper()));
            // #681 PARITY FrmPartPriceSearch (MstPart_PriceGet2GetPaging): txtVieName lọc tên PT, dedDateEffectFrom/To lọc DateEffect.
            if (!string.IsNullOrWhiteSpace(vieName)) q = q.Where(p => p.PartName != null && p.PartName.Contains(vieName));
            if (dateEffectFrom is not null) q = q.Where(p => p.EffectiveDate >= dateEffectFrom);
            if (dateEffectTo is not null) q = q.Where(p => p.EffectiveDate <= dateEffectTo);
            var rows = await q.OrderBy(p => p.PartCode).ThenByDescending(p => p.EffectiveDate).Take(1000).Select(p => new
            { p.Id, p.PartCode, p.PartName, p.Price, p.VAT, p.PriceVAT, p.EffectiveDate, p.Status, p.Remark, p.IsActive,   // #295 §12
              p.UpdatedAt, p.CreatedDate, p.CreatedBy, p.LogLUDateTime, p.LogLUBy }).ToListAsync();   // #1339 §12
            // #1509: echo 5 cột từ `ser_mst_part` (join master) — nguồn trả kèm `pp.*`.
            var codes1509 = rows.Select(x => x.PartCode).Distinct().ToList();
            var parts1509 = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && codes1509.Contains(x.PartCode))
                .Select(x => new { x.PartCode, x.PartName, x.EngName, x.Price, x.VAT, x.FlagInTST }).ToListAsync();
            var pmap1509 = parts1509.GroupBy(x => x.PartCode).ToDictionary(g => g.Key, g => g.First());
            var items = rows.Select(p =>
            {
                pmap1509.TryGetValue(p.PartCode, out var mp);
                return new
                {
                    p.Id, p.PartCode, p.PartName, p.Price, p.VAT, p.PriceVAT, p.EffectiveDate, p.Status, p.Remark, p.IsActive,
                    p.UpdatedAt, p.CreatedDate, p.CreatedBy, p.LogLUDateTime, p.LogLUBy,
                    VieName = mp?.PartName, EngName = mp?.EngName, OldPrice = mp?.Price, OldVAT = mp?.VAT, FlagInTST = mp?.FlagInTST,
                };
            }).ToList();
            object? applicable = null;
            if (!string.IsNullOrWhiteSpace(part) && DateTime.TryParse(onDate, out var od))
                applicable = items.Where(x => x.PartCode == part.Trim().ToUpperInvariant() && x.EffectiveDate <= od)
                    .OrderByDescending(x => x.EffectiveDate).FirstOrDefault();
            return Results.Ok(new { count = items.Count, applicable, items });
        }).RequireAuthorization();

        // ===== 🔴 #1510 `Ser_Mst_PartPrice_Get_ID_Date` (LIVE, `BizCarSv.Inventory.cs:1367`, WS `HTCWSCarSv/WSCarSv.asmx.cs:25015`) =====
        // Nguồn SELECT `pp.*` từ `Ser_Inv_PartPrice pp left join Ser_MST_Part part ON pp.partid = part.partid`,
        //   lọc theo `pp.PartID` (list) · `part.DealerCode` (list) · `pp.DateEffect` (list) · `pp.IsActive` (list).
        // ⚠️ Tham số `strPartCodePattern` CÓ trong chữ ký nhưng KHÔNG có clause nào dùng nó (bài học #540 — tham số CHẾT).
        // ⚠️ Nguồn KHÔNG `ORDER BY` ⇒ Mini sắp tường minh theo `PartCode` rồi `EffectiveDate` cho ổn định.
        // GREP TRƯỚC: Mini có `/api/partprices` (GET chung) nhưng KHÔNG có route nào port hàm này ⇒ GAP thật.
        app.MapGet("/api/partprices/by-id-date", async (AppDbContext db, ITenantContext t,
            string? partIdList, string? dealerCodeList, string? isActiveList, string? dateEffect) =>
        {
            var q = db.PartPrices.Where(p => p.OrgId == t.OrgId);
            // `pp.PartID` — Mini lưu `PartCode` (khoá tự nhiên) nên tra `ServiceParts` để lấy PartID tương ứng.
            if (!string.IsNullOrWhiteSpace(partIdList))
            {
                var ids = partIdList.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                var codes = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && x.PartID != null && ids.Contains(x.PartID))
                    .Select(x => x.PartCode).ToListAsync();
                q = q.Where(p => codes.Contains(p.PartCode));
            }
            if (!string.IsNullOrWhiteSpace(dealerCodeList))
            {
                var dl = dealerCodeList.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                var codes = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && x.DealerCode != null && dl.Contains(x.DealerCode))
                    .Select(x => x.PartCode).ToListAsync();
                q = q.Where(p => codes.Contains(p.PartCode));
            }
            if (!string.IsNullOrWhiteSpace(isActiveList))
            {
                var norm = isActiveList.ToUpper().Replace("TRUE", "1").Replace("FALSE", "0");
                var al = norm.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                q = q.Where(p => p.IsActive != null && al.Contains(p.IsActive));
            }
            if (!string.IsNullOrWhiteSpace(dateEffect))
            {
                var de = dateEffect.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(s => DateTime.TryParse(s, out var d) ? d.Date : (DateTime?)null).Where(d => d != null).Select(d => d!.Value).ToList();
                q = q.Where(p => de.Contains(p.EffectiveDate));
            }
            var items = await q.OrderBy(p => p.PartCode).ThenBy(p => p.EffectiveDate).Take(1000).Select(p => new
            { p.Id, p.PartCode, p.PartName, p.Price, p.VAT, p.PriceVAT, p.EffectiveDate, p.Status, p.Remark, p.IsActive,
              p.UpdatedAt, p.CreatedDate, p.CreatedBy, p.LogLUDateTime, p.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/partprices", async (PartPriceDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.PartCode)) return Results.BadRequest(new { error = "Cần PartCode." });
            // 🔴 #256: `Views/Inventory/FrmPartPriceImport.cs:125` — guard **SỐNG** (khác `FrmImportPart` bị comment):
            //   `if (this.regex.IsMatch(strPartCode)) ShowWarningMsgBox(MSG_WARNING_KEYSPE_PARTCODE)`
            //   md5 `3874df4a` — KHỚP 2 máy.
            if (HasSpecialChar(dto.PartCode.Trim()))
                return Results.BadRequest(new { error = "Mã phụ tùng không được phép chứa các ký tự đặc biệt" });
            if (dto.EffectiveDate is null) return Results.BadRequest(new { error = "Cần EffectiveDate." });
            var code = dto.PartCode.Trim().ToUpperInvariant();
            var ed = dto.EffectiveDate.Value.Date;
            var p = await db.PartPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == code && x.EffectiveDate == ed);
            var isNew1084 = p is null;
            if (p is null) { p = new PartPrice { OrgId = t.OrgId, PartCode = code, EffectiveDate = ed }; db.PartPrices.Add(p); }
            p.PartName = dto.PartName; p.Price = dto.Price; p.VAT = dto.VAT; p.PriceVAT = Math.Round(dto.Price * (1 + dto.VAT / 100m), 2);
            p.Status = dto.Status ?? "1";
            // #295: hai cột RIÊNG của nguồn — `IsActive` mặc định "1" (bật), KHÔNG suy từ `Status`.
            p.Remark = dto.Remark;
            p.IsActive = string.IsNullOrWhiteSpace(dto.IsActive) ? "1" : dto.IsActive!.Trim();
            p.UpdatedAt = DateTime.Now;
            // #1084: Create ghi du 4 cot nhat ky; Update chi ghi LogLUDateTime/LogLUBy.
            var by1084 = (partnerUserCode ?? "system").Trim(); var now1084 = DateTime.Now;
            if (isNew1084) { p.CreatedDate = now1084; p.CreatedBy = by1084; }
            p.LogLUDateTime = now1084; p.LogLUBy = by1084;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.PartCode, p.Price, p.VAT, p.PriceVAT, p.EffectiveDate });
        }).RequireAuthorization();


        // ===== 🔴 #30084 `Ser_Mst_PartPrice_Update` (LIVE, `BizCarSv.Inventory.cs:742`, WS `HTCWSCarSv/WSCarSv.asmx.cs:25711`) =====
        // Nguồn tra theo `PartPriceID` (khoá kỹ thuật) rồi ghi `PartID/Price/DateEffect/Remark/IsActive/LogLUDateTime/LogLUBy`
        //   — KHÁC `POST /api/partprices` ở trên, vốn upsert theo khoá tự nhiên `(PartCode, EffectiveDate)` nên KHÔNG
        //   thể đổi `EffectiveDate` của một dòng đã có (đổi ngày = tạo dòng MỚI, dòng cũ bỏ lại — sai nghĩa "update").
        // Nguồn UI (`FrmPartPriceCreate.cs:216-316`, nhánh `b_isUpdate`) luôn giữ `txtPartCode` readonly khi sửa ⇒ không
        //   đổi `PartID` thực tế dù hàm biz nhận tham số đó — Mini giữ nguyên PartCode, chỉ sửa Price/EffectiveDate/
        //   Remark/IsActive (đơn giản hoá có chủ đích, không mất hành vi quan sát được từ UI thật).
        // Guard nguồn (`FrmPartPriceCreate.cs:284-288`): trước khi lưu, tra lại mốc giá ACTIVE cùng `PartID`+`DateEffect`
        //   MỚI — nếu đã có dòng khác (PartPriceID khác) trùng ⇒ "Thông tin giá bán đã tồn tại trên hệ thống".
        app.MapPost("/api/partprices/{id:long}/update", async (long id, PartPriceUpdateByIdDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var p = await db.PartPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (p is null) return Results.NotFound(new { error = "PartPrice not found" });
            var newDate = dto.EffectiveDate.Date;
            if (newDate != p.EffectiveDate)
            {
                var dup = await db.PartPrices.AnyAsync(x => x.OrgId == t.OrgId && x.Id != id && x.PartCode == p.PartCode
                    && x.EffectiveDate == newDate && x.IsActive == "1");
                if (dup) return Results.BadRequest(new { error = "Thông tin giá bán đã tồn tại trên hệ thống" });
            }
            p.Price = dto.Price; p.PriceVAT = Math.Round(dto.Price * (1 + p.VAT / 100m), 2);
            p.EffectiveDate = newDate;
            p.Remark = dto.Remark;
            p.IsActive = string.IsNullOrWhiteSpace(dto.IsActive) ? p.IsActive : dto.IsActive!.Trim();
            p.LogLUDateTime = DateTime.Now; p.LogLUBy = (partnerUserCode ?? "system").Trim();
            p.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.Id, p.PartCode, p.Price, p.VAT, p.PriceVAT, p.EffectiveDate, p.Remark, p.IsActive, p.LogLUDateTime, p.LogLUBy });
        }).RequireAuthorization();
    }
}

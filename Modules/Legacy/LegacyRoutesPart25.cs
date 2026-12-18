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

        // ===== đŸ”´đŸ”´đŸ”´ #714 Cáº¤U HĂŒNH MĂY CHá»¦ THÆ¯: Táº O / Sá»¬A `Email_Config_Create` + `_Update` =====
        // `BizCarSv.SendMail.cs` â€” `_Create` :2154-2351 md5 `7fb63ded` Â· `_Update` :2353-2561 md5 `01b43a24`
        // (**cáº£ hai KHá»P mĂ¡y 150, cĂ¹ng offset**). â†’ `POST /api/email/serverconfigs`, `PUT .../{idConfig}`.
        // HoĂ n táº¥t bá»™ ba vá»›i `_Delete` Ä‘Ă£ port á»Ÿ #710. Äá»‘i chiáº¿u cáº·p create/update theo luáº­t #404.
        //
        // đŸ”´đŸ”´đŸ”´ **`@@Identity` THAY VĂŒ `SCOPE_IDENTITY()`** â€” lá»—i kinh Ä‘iá»ƒn, á»Ÿ Ä‘Ă¢y cĂ³ háº­u quáº£ dĂ¢y chuyá»n:
        //     `declare @ID int  select @ID = **@@Identity**  select cf.* from Email_Config cf where cf.IdConfig = @ID`
        //   `@@IDENTITY` tráº£ identity cuá»‘i cĂ¹ng **cá»§a cáº£ PHIĂN**, **ká»ƒ cáº£ sinh ra bĂªn trong TRIGGER** trĂªn báº£ng khĂ¡c.
        //   â‡’ Náº¿u `Email_Config` cĂ³ trigger ghi sang má»™t báº£ng cĂ³ `identity`, `@ID` lĂ  ID cá»§a **báº£ng kia** â‡’ cĂ¢u `select`
        //     tráº£ **0 dĂ²ng** â‡’ dĂ²ng ngay sau Ä‘Ă³ `dsGetData.Tables[0].**Rows[0]**[0].ToString()` nĂ©m **IndexOutOfRange**
        //     â€” vĂ  trÆ°á»›c Ä‘Ă³ `SaveData` **Ä‘Ă£ ghi**, nĂªn báº£n ghi tá»“n táº¡i nhÆ°ng lá»i gá»i **bĂ¡o lá»—i**.
        //   đŸ“Œ `Rows.Count` xuáº¥t hiá»‡n **0 láº§n** trong cáº£ `_Create` láº«n `_Update` (Ä‘Ă£ Ä‘áº¿m) â‡’ khĂ´ng cĂ³ lÆ°á»›i an toĂ n nĂ o.
        // đŸ”´đŸ”´đŸ”´ **Máº¬T KHáº¨U SMTP ÄI VĂ€O DANH SĂCH THAM Sá» Cá»¦A LOG Lá»–I**: `alParamsCoupleError` chá»©a
        //     `, "strmailServerPassword", strmailServerPassword`
        //   â‡’ má»i láº§n nĂ©m lá»—i Ä‘á»u mang theo **máº­t kháº©u mĂ¡y chá»§ thÆ°** vĂ o nháº­t kĂ½.
        //   đŸ“Œ **Má»Ÿ rá»™ng #594**: á»Ÿ Ä‘Ă³ tĂ´i ghi *API tráº£ máº­t kháº©u SMTP*; nay thĂªm hai Ä‘Æ°á»ng rĂ² ná»¯a â€” **log lá»—i** (Ä‘Ă¢y) vĂ 
        //     **`select cf.*` tráº£ vá» client** ngay trong hĂ m Táº O (dÆ°á»›i).
        // đŸ”´đŸ”´đŸ”´ **HĂ€M Táº O TRáº¢ NGUYĂN DĂ’NG Cáº¤U HĂŒNH, Gá»’M Cáº¢ Máº¬T KHáº¨U**: `select **cf.***` rá»“i
        //   `DataUtils.MoveDataTable(ref mdsFinal, ref dsGetData)` â‡’ `mailServerPassword` **Ä‘i tháº³ng ra client** nhÆ°
        //   má»™t pháº§n káº¿t quáº£ cá»§a thao tĂ¡c táº¡o.
        // đŸ”´đŸ”´ **`_Update` DĂ™NG `"top 1 *"` KHĂ”NG `ORDER BY`** rá»“i ghi `Rows[0]` â€” **y há»‡t #711**; `IdConfig` lĂ  khoĂ¡
        //   nĂªn thÆ°á»ng vĂ´ háº¡i, nhÆ°ng khuĂ´n thĂ¬ giá»‘ng há»‡t vĂ  **khĂ´ng cĂ³ kiá»ƒm `Rows.Count`**.
        // đŸ”´đŸ”´ **KHĂ”NG HĂ€M NĂ€O CĂ“ `#region // Check`** (#403 â€” Ä‘Ă£ liá»‡t kĂª trá»n region Ä‘á»ƒ trĂ­ch):
        //   `_Create` = `Temp:` Â· `Init:` Â· **`dt_Ser_Customer: //dt_Email_Config`** Â· `Catch of try:` Â· `Finally of try:`;
        //   `_Update` = `Temp:` Â· `Init:` Â· `Update:` Â· `Catch of try:` Â· `Finally of try:`. `CMyException.Raise` **0 láº§n**
        //   á»Ÿ cáº£ hai â‡’ **hai Ä‘Æ°á»ng ghi khĂ´ng validate** (há» #709/#710).
        // đŸ”´ **TĂN REGION Cá»¦A `_Create` CĂ’N NGUYĂN Tá»ª Vá»°NG Cá»¦A HĂ€M KHĂCH HĂ€NG**: `#region // **dt_Ser_Customer**:
        //   //dt_Email_Config` â€” tĂªn cÅ© **khĂ´ng xoĂ¡**, tĂªn Ä‘Ăºng dĂ¡n thĂªm phĂ­a sau. **Máº«u thá»© NÄ‚M** cá»§a há» "khá»‘i chĂ©p tá»«
        //   hĂ m khĂ¡c" (sau #703 Â· #707 Â· #708 Â· #709).
        // đŸ”´ **`_dbDealer` bá»‹ `RollbackSafety` á»Ÿ Lá»I RA THĂ€NH CĂ”NG** â€” Ä‘Ăºng há» #710/#711.
        // âª **DÆ¯Æ NG TĂNH â€” #404: hai hĂ m ghi khĂ¡c nhau ÄĂNG CHá»– ÄĂNG KHĂC**: `_Create` gá»i `SaveData` **khĂ´ng** kĂ¨m
        //   danh sĂ¡ch cá»™t (ghi trá»n dĂ²ng má»›i); `_Update` truyá»n `alEffectiveColumn` (**chá»‰** cá»™t Ä‘Æ°á»£c Ä‘á»•i). Há»£p lĂ½.
        // âª **DÆ¯Æ NG TĂNH â€” Äá»’NG Bá»˜ ID SANG KHO ÄĂNG CĂCH**: `_Create` gĂ¡n `IdConfig` láº¥y tá»« Main vĂ o DataTable **trÆ°á»›c**
        //   khi `SetDataRowStateOfAllRows(â€¦, Added)` + `_dbWH.SaveData` â‡’ hai CSDL **cĂ¹ng má»™t `IdConfig`**, khĂ´ng Ä‘á»ƒ
        //   identity cá»§a WH tá»± sinh. (Thá»§ thuáº­t giá»‘ng #711 nhÆ°ng á»Ÿ Ä‘Ă¢y dĂ¹ng **Ä‘Ăºng**.)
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
                // đŸ”´ Nguá»“n tráº£ `select cf.*` (Gá»’M máº­t kháº©u). Port KHĂ”NG tráº£ máº­t kháº©u, chá»‰ bĂ¡o cĂ³/khĂ´ng.
                row.Id, row.IdConfig, row.DealerCode, row.MailServerAddress, row.MailServerUser,
                row.Port, row.TimeOut, row.EnableSSL,
                hasPassword = !string.IsNullOrEmpty(row.MailServerPassword),
                // ===== #714 =====
                usesAtAtIdentityInsteadOfScopeIdentity = "@@Identity THAY VI SCOPE_IDENTITY() â€” loi kinh dien, o day co hau qua day chuyen: declare @ID int; select @ID = @@Identity; select cf.* from Email_Config cf where cf.IdConfig = @ID. @@IDENTITY tra identity cuoi cung CUA CA PHIEN, KE CA sinh ra ben trong TRIGGER tren bang khac => neu Email_Config co trigger ghi sang mot bang co identity, @ID la ID cua BANG KIA => cau select tra 0 DONG => dong ngay sau do dsGetData.Tables[0].Rows[0][0].ToString() nem IndexOutOfRange â€” va truoc do SaveData DA GHI, nen ban ghi ton tai nhung loi goi BAO LOI. Rows.Count xuat hien 0 LAN trong ca _Create lan _Update (da dem) => khong co luoi an toan nao",
                smtpPasswordGoesIntoErrorLogParameters = "MAT KHAU SMTP DI VAO DANH SACH THAM SO CUA LOG LOI: alParamsCoupleError chua (strmailServerPassword, strmailServerPassword) => moi lan nem loi deu mang theo MAT KHAU MAY CHU THU vao nhat ky. MO RONG #594: o do ghi API tra mat khau SMTP; nay them hai duong ro nua â€” LOG LOI (day) va select cf.* tra ve client ngay trong ham TAO",
                createReturnsWholeRowIncludingPassword = "HAM TAO TRA NGUYEN DONG CAU HINH, GOM CA MAT KHAU: select cf.* roi DataUtils.MoveDataTable(ref mdsFinal, ref dsGetData) => mailServerPassword DI THANG RA CLIENT nhu mot phan ket qua cua thao tac tao. Port KHONG tra mat khau, chi bao hasPassword",
                neitherFunctionHasCheckRegion = "KHONG HAM NAO CO #region // Check (#403 â€” da liet ke tron region de trich): _Create = Temp:, Init:, dt_Ser_Customer: //dt_Email_Config, Catch of try:, Finally of try:; _Update = Temp:, Init:, Update:, Catch of try:, Finally of try:. CMyException.Raise 0 LAN o ca hai => hai duong GHI KHONG VALIDATE (ho #709/#710)",
                createRegionStillNamedAfterCustomerFunction = "TEN REGION CUA _Create CON NGUYEN TU VUNG CUA HAM KHACH HANG: #region // dt_Ser_Customer: //dt_Email_Config â€” ten cu KHONG XOA, ten dung dan them phia sau. MAU THU NAM cua ho khoi-chep-tu-ham-khac (sau #703, #707, #708, #709)",
                dealerRolledBackOnSuccessPath = "_dbDealer bi RollbackSafety o LOI RA THANH CONG â€” dung ho #710/#711",
                positiveCreateAndUpdateWriteDifferently = "DUONG TINH #404: _Create goi SaveData KHONG kem danh sach cot (ghi tron dong moi); _Update truyen alEffectiveColumn (CHI cot duoc doi). Hop ly, khac nhau dung cho dang khac",
                positiveIdSyncedToWarehouseCorrectly = "DUONG TINH: _Create gan IdConfig lay tu Main vao DataTable TRUOC khi SetDataRowStateOfAllRows(â€¦, Added) + _dbWH.SaveData => hai CSDL CUNG MOT IdConfig, khong de identity cua WH tu sinh. Thu thuat giong #711 nhung o day dung DUNG",
            });
        }).RequireAuthorization();


        // #714 `Email_Config_Update` (:2353). `top 1 *` khĂ´ng `ORDER BY`, ghi `Rows[0]`, khĂ´ng kiá»ƒm `Rows.Count`.
        app.MapPut("/api/email/serverconfigs/{idConfig}", async (string idConfig, EmailServerConfigDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var key = (idConfig ?? "").Trim();
            var row = await db.EmailServerConfigs.Where(x => x.OrgId == t.OrgId && x.IdConfig == key)
                .OrderBy(x => x.Id).FirstOrDefaultAsync();      // nguá»“n `top 1 *` KHĂ”NG ORDER BY â€” port sáº¯p xĂ¡c Ä‘á»‹nh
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


        // ===== đŸ”´đŸ”´đŸ”´ #713 BĂO CĂO EMAIL KHĂCH ÄĂƒ NHáº¬N `Email_ReportCusReceivedEmail` =====
        // `BizCarSv.SendMail.cs:4562-4733`, md5 `9c22649e` â€” **KHá»P mĂ¡y 150, cĂ¹ng offset**.
        // â†’ `GET /api/email/reports/customer-received`. Báº£ng mĂ£ cá»§a hĂ m nĂ y Ä‘Ă£ Ä‘Æ°á»£c **trĂ­ch dáº«n** á»Ÿ #300 nhÆ°ng
        // **bĂ¡o cĂ¡o thĂ¬ chÆ°a port**.
        //
        // đŸ”´đŸ”´đŸ”´ **THAM Sá» TĂN LĂ€ "List" NHÆ¯NG DĂ™NG NHÆ¯ Má»˜T GIĂ TRá» ÄÆ N**: tham sá»‘ `strDealerCode**List**` Ä‘Æ°á»£c bake
        //   vĂ o `and t.DealerCode='@DealerCode'` â€” **so Báº°NG**, khĂ´ng pháº£i `in (â€¦)`. â‡’ Gá»i vá»›i danh sĂ¡ch nhiá»u Ä‘áº¡i lĂ½
        //   (Ä‘Ăºng nhÆ° tĂªn tham sá»‘ má»i gá»i) thĂ¬ cĂ¢u SQL thĂ nh `DealerCode='VN029,VN068'` â‡’ **0 dĂ²ng, im láº·ng**.
        //   đŸ“Œ **TĂªn tham sá»‘ nĂ³i dá»‘i vá» hĂ¬nh dáº¡ng dá»¯ liá»‡u** â€” dáº¡ng lá»—i má»›i trong sá»•: khĂ´ng pháº£i mĂ£ sai, mĂ  lĂ  **há»£p
        //     Ä‘á»“ng API sai**, vĂ  chá»‰ lá»™ ra khi ngÆ°á»i gá»i tin vĂ o cĂ¡i tĂªn.
        // đŸ”´đŸ”´đŸ”´ **BAKE BA THAM Sá» VĂ€O NHĂY, Láº I TRá»˜N Vá»I SqlParameter THáº¬T**: `'@DealerCode'` Â· `'@FromDate'` Â·
        //   `'@ToDate'` Ä‘á»u thay báº±ng `StringUtils.Replace`, trong khi hai `zzzzClauseWhere*` dĂ¹ng `@pâ€¦` tháº­t do
        //   `BuildClause` sinh â‡’ **cĂ¹ng má»™t cĂ¢u cĂ³ cáº£ hai cÆ¡ cháº¿** = khuĂ´n `[BAKE-PARAM-MIX]`. **Bá» máº·t tiĂªm SQL trĂªn
        //   cáº£ ba giĂ¡ trá»‹**, trong Ä‘Ă³ `DealerCode` Ä‘áº¿n tháº³ng tá»« client. ÄĂ¢y lĂ  site thá»© **hai** trong cĂ¹ng lÆ°á»£t (sau #712).
        // đŸ”´đŸ”´ **`with(nolock)` VĂ€ `--//[mylock]` TRONG CĂ™NG Má»˜T CĂ‚U**: `from Email_sendEmail t **with(nolock)**` nhÆ°ng
        //   `left join Ser_Customer t1 **--//[mylock]**` â‡’ hai quy Æ°á»›c khoĂ¡ Ä‘á»‘i láº­p cáº¡nh nhau. `nolock` = **Ä‘á»c báº©n**:
        //   bĂ¡o cĂ¡o cĂ³ thá»ƒ Ä‘áº¿m cáº£ email Ä‘ang trong transaction chÆ°a commit.
        // đŸ”´đŸ”´ **Ná»I KHĂCH HĂ€NG CHá»ˆ THEO `CusID`, KHĂ”NG THEO Äáº I LĂ**: `on t.Cusid = t1.Cusid` â€” náº¿u `CusID` **khĂ´ng**
        //   duy nháº¥t toĂ n há»‡ thá»‘ng (má»—i Ä‘áº¡i lĂ½ má»™t dáº£i mĂ£) thĂ¬ má»™t dĂ²ng email khá»›p **nhiá»u** khĂ¡ch â‡’ **ná»Ÿ dĂ²ng** trong
        //   bĂ¡o cĂ¡o. Äáº¿m vĂ  tráº£ `rowsMultipliedByCustomerJoin`.
        // đŸ”´đŸ”´ **`case t.TypeEmail` â€” HAI CĂCH "KHĂ”NG CĂ“ NHĂƒN" TRONG CĂ™NG Má»˜T `case`**: mĂ£ `'0'` dá»‹ch thĂ nh **chuá»—i
        //   Rá»–NG** (`when '0' then N''`), cĂ²n mĂ£ **ngoĂ i** `0..7` ra **NULL** vĂ¬ **khĂ´ng cĂ³ `else`** (há» #656/#698/#708).
        //   â‡’ NgÆ°á»i Ä‘á»c bĂ¡o cĂ¡o khĂ´ng phĂ¢n biá»‡t Ä‘Æ°á»£c "loáº¡i 0" vá»›i "loáº¡i láº¡".
        //   Báº£ng mĂ£ nguyĂªn vÄƒn: `1` ThĂ´ng bĂ¡o chiáº¿n dá»‹ch Â· `2` Nháº¯c báº£o dÆ°á»¡ng Â· `3` ChĂºc má»«ng SN Â· `4` Háº¹n khĂ¡ch hĂ ng Â·
        //   `5` Khuyáº¿n máº¡i Â· `6` ThĂ´ng bĂ¡o sá»­a xong Â· `7` KhĂ¡c.
        // âª **DÆ¯Æ NG TĂNH â€” Má»C NGĂ€Y KHĂ”NG Máº¤T NGĂ€Y CUá»I**: dĂ¹ng `datediff(day, convert(datetime,'@FromDate',20),
        //   t.SendDate) >= 0` vĂ  `datediff(day, t.SendDate, convert(datetime,'@ToDate',20)) >= 0` â‡’ so theo **NGĂ€Y**,
        //   **khĂ´ng** dĂ­nh báº«y `<= @ToDate` máº¥t trá»n ngĂ y cuá»‘i (#415). ÄĂ¢y lĂ  **quy Æ°á»›c â‘¢** trong bá»‘n quy Æ°á»›c ngĂ y Ä‘Ă£
        //   liá»‡t kĂª á»Ÿ #673. â ï¸ Äá»•i láº¡i: `datediff` trĂªn cá»™t â‡’ **khĂ´ng sargable** â‡’ khĂ´ng dĂ¹ng Ä‘Æ°á»£c chá»‰ má»¥c.
        // âª **DÆ¯Æ NG TĂNH â€” `left join Ser_Customer` CĂ’N Sá»NG**: `WHERE` khĂ´ng Ä‘á»¥ng `t1`, cá»™t láº¥y ra cĂ³ alias riĂªng
        //   â‡’ email cá»§a khĂ¡ch **khĂ´ng cĂ³** trong danh má»¥c **váº«n hiá»‡n** (chá»‰ trá»‘ng tĂªn). Tráº£ lá»i Ä‘á»§ ba cĂ¢u cá»§a #414.
        // âª **DÆ¯Æ NG TĂNH â€” CĂ“ `ORDER BY` THáº¬T**: `order by t.Senddate desc, t.Typeemail, t.status` â€” khĂ¡c háº³n loáº¡t mĂ n
        //   `top 1`/`top N` khĂ´ng `ORDER BY` á»Ÿ #708/#711.
        // đŸ”´ **TĂN Cá»˜T VIáº¾T HOA/THÆ¯á»œNG KHĂ”NG NHáº¤T QUĂN** trong cĂ¹ng cĂ¢u: `Email_sendEmail` Â· `t.Cusid` Â· `t.Senddate` Â·
        //   `t.Typeemail` â‡’ phá»¥ thuá»™c collation cá»§a CSDL (ná»£ Ä‘Ă£ má»Ÿ á»Ÿ #681).
        // đŸ”´ `select **t.***` â‡’ há»£p Ä‘á»“ng cá»™t theo schema (há» #677/#700/#702/#708).
        app.MapGet("/api/email/reports/customer-received", async (AppDbContext db, ITenantContext t,
            string? dealerCodeList, DateTime? fromDate, DateTime? toDate, string? typeEmail, string? status) =>
        {
            // đŸ”´ Nguá»“n so Báº°NG dĂ¹ tĂªn tham sá»‘ lĂ  "List". Giá»¯ 1:1 vĂ  tráº£ cá» khi phĂ¡t hiá»‡n ngÆ°á»i gá»i truyá»n danh sĂ¡ch.
            var dc = (dealerCodeList ?? "").Trim();
            var callerPassedAList = dc.Contains(',');

            var qy = db.EmailSends.Where(x => x.OrgId == t.OrgId && x.DealerCode == dc);
            // datediff(day, â€¦) >= 0 â‡’ so theo NGĂ€Y, bao trá»n cáº£ hai Ä‘áº§u.
            if (fromDate is not null) qy = qy.Where(x => x.SendDate >= fromDate!.Value.Date);
            if (toDate is not null) qy = qy.Where(x => x.SendDate < toDate!.Value.Date.AddDays(1));
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.Status == status!.Trim());
            if (!string.IsNullOrWhiteSpace(typeEmail)) qy = qy.Where(x => x.EmailType == typeEmail!.Trim());

            var mails = await qy.OrderByDescending(x => x.SendDate).ThenBy(x => x.EmailType).ThenBy(x => x.Status)
                .AsNoTracking().ToListAsync();
            var cusIds = mails.Where(m => m.CusId != null).Select(m => m.CusId!).Distinct().ToList();
            // đŸ”´ Nguá»“n ná»‘i CHá»ˆ theo CusID, KHĂ”NG theo Ä‘áº¡i lĂ½ â‡’ cĂ³ thá»ƒ khá»›p nhiá»u khĂ¡ch.
            var cusAll = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId && c.CusCode != null && cusIds.Contains(c.CusCode))
                .Select(c => new { c.CusCode, c.CusName, c.DealerCode }).ToListAsync();

            // Báº£ng mĂ£ NGUYĂN VÄ‚N cá»§a nguá»“n â€” giá»¯ cáº£ nhĂ¡nh "0 â‡’ chuá»—i rá»—ng" vĂ  viá»‡c KHĂ”NG cĂ³ else.
            static string? NewStatus(string? st) => st switch
            { "0" => "ChÆ°a gá»­i", "1" => "ThĂ nh cĂ´ng", "2" => "Tháº¥t báº¡i", _ => null };
            static string? NewTypeEmail(string? tp) => tp switch
            {
                "0" => "",                              // đŸ”´ nguá»“n dá»‹ch mĂ£ 0 thĂ nh CHUá»–I Rá»–NG, khĂ´ng pháº£i nhĂ£n
                "1" => "ThĂ´ng bĂ¡o chiáº¿n dá»‹ch", "2" => "Nháº¯c báº£o dÆ°á»¡ng", "3" => "ChĂºc má»«ng SN",
                "4" => "Háº¹n khĂ¡ch hĂ ng", "5" => "Khuyáº¿n máº¡i", "6" => "ThĂ´ng bĂ¡o sá»­a xong", "7" => "KhĂ¡c",
                _ => null,                              // đŸ”´ nguá»“n KHĂ”NG cĂ³ else â‡’ NULL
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
                parameterNamedListIsUsedAsSingleValue = "THAM SO TEN LA List NHUNG DUNG NHU MOT GIA TRI DON: strDealerCodeList duoc bake vao and t.DealerCode='@DealerCode' â€” SO BANG, khong phai in (â€¦). Goi voi danh sach nhieu dai ly (dung nhu ten tham so moi goi) thi cau SQL thanh DealerCode='VN029,VN068' => 0 DONG, IM LANG. TEN THAM SO NOI DOI VE HINH DANG DU LIEU â€” dang loi moi trong so: khong phai ma sai ma la HOP DONG API SAI, chi lo ra khi nguoi goi tin vao cai ten",
                bakesThreeValuesAndMixesWithRealParameters = "BAKE BA THAM SO VAO NHAY, LAI TRON VOI SqlParameter THAT: '@DealerCode', '@FromDate', '@ToDate' deu thay bang StringUtils.Replace, trong khi hai zzzzClauseWhere* dung @pâ€¦ that do BuildClause sinh => CUNG MOT CAU CO CA HAI CO CHE = khuon [BAKE-PARAM-MIX]. BE MAT TIEM SQL tren ca ba gia tri, trong do DealerCode den thang tu client. Site thu HAI trong cung luot (sau #712)",
                nolockAndMylockInTheSameStatement = "with(nolock) VA --//[mylock] TRONG CUNG MOT CAU: from Email_sendEmail t with(nolock) nhung left join Ser_Customer t1 --//[mylock] => hai quy uoc khoa doi lap canh nhau. nolock = DOC BAN: bao cao co the dem ca email dang trong transaction chua commit",
                customerJoinIgnoresDealerScope = "NOI KHACH HANG CHI THEO CusID, KHONG THEO DAI LY: on t.Cusid = t1.Cusid â€” neu CusID KHONG duy nhat toan he thong (moi dai ly mot dai ma) thi mot dong email khop NHIEU khach => NO DONG trong bao cao. Da dem bang rowsMultipliedByCustomerJoin",
                twoWaysOfHavingNoLabelInOneCase = "case t.TypeEmail â€” HAI CACH khong-co-nhan TRONG CUNG MOT case: ma 0 dich thanh CHUOI RONG (when 0 then N''), con ma NGOAI 0..7 ra NULL vi KHONG CO else (ho #656/#698/#708) => nguoi doc bao cao khong phan biet duoc loai 0 voi loai la",
                negativeDateBoundsDoNotLoseLastDay = "DUONG TINH: dung datediff(day, convert(datetime, @FromDate, 20), t.SendDate) >= 0 va datediff(day, t.SendDate, convert(datetime, @ToDate, 20)) >= 0 => so theo NGAY, KHONG dinh bay <= @ToDate mat tron ngay cuoi (#415). Quy uoc 3 trong bon quy uoc ngay o #673. Doi lai: datediff tren cot => KHONG SARGABLE, khong dung duoc chi muc",
                negativeLeftJoinCustomerStillAlive = "DUONG TINH: left join Ser_Customer CON SONG â€” WHERE khong dung t1, cot lay ra co alias rieng => email cua khach KHONG CO trong danh muc VAN HIEN (chi trong ten). Tra loi du ba cau cua #414",
                negativeHasRealOrderBy = "DUONG TINH: CO ORDER BY THAT â€” order by t.Senddate desc, t.Typeemail, t.status â€” khac han loat man top 1/top N khong ORDER BY o #708/#711",
                inconsistentColumnCasing = "TEN COT VIET HOA/THUONG KHONG NHAT QUAN trong cung cau: Email_sendEmail, t.Cusid, t.Senddate, t.Typeemail => phu thuoc collation cua CSDL (no da mo o #681)",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #712 MáºªU EMAIL: Táº O / Sá»¬A / XOĂ + GUARD ÄĂNH KĂˆM `CheckTempAttachmentLimit` =====
        // `BizCarSv.SendMail.cs` â€” `_Create` :2989-3186 md5 `d01b854b` Â· `_Update` :3188-3404 md5 `99075ce6` Â·
        // `_Delete` :3406-3528 md5 `c9cc59d5` Â· guard `CheckTempAttachmentLimit` :2855.
        // â†’ `POST|PUT|DELETE /api/email/templates`. Bá»• sung cho #711 (huá»·) vĂ  #438 (danh sĂ¡ch).
        // â ï¸ **KHĂC #587**: #587 port `CheckAttachment**Limit**` (`:858`) â€” **má»™t** tham sá»‘, `Rows.Count != 1`, khĂ´ng cĂ³
        //   cĂ¢u Ä‘áº¿m. ÄĂ¢y lĂ  hĂ m **anh em** `Check**Temp**AttachmentLimit` (`:2855`) â€” **hai** tham sá»‘, `!= 2`, **cĂ³** cĂ¢u
        //   Ä‘áº¿m sá»‘ máº«u Ä‘Ă£ Ä‘Ă­nh kĂ¨m. Hai guard cĂ¹ng tĂªn gá»i, **khĂ¡c thĂ¢n**.
        //
        // đŸ”´đŸ”´đŸ”´đŸ”´ **VĂ’NG Láº¶P Äá»ŒC NHáº¦M DĂ’NG â€” `else if` SO `Rows[0]` THAY VĂŒ BIáº¾N VĂ’NG Láº¶P**:
        //     `foreach (DataRow **paramsRow** in dtGetParams.Rows) {`
        //     `  if (**paramsRow**["ParamCode"]â€¦Equals("MaxAttachmentSize"))  { iMaxAttachmentSize  = â€¦paramsRowâ€¦ }`
        //     `  else if (**dtGetParams.Rows[0]**["ParamCode"]â€¦Equals("MaxAttachmentNumber")) { iMaxAttachmentNumber = â€¦paramsRowâ€¦ }`
        //   NhĂ¡nh `else if` **luĂ´n xĂ©t dĂ²ng Äáº¦U TIĂN**, khĂ´ng xĂ©t dĂ²ng Ä‘ang láº·p. VĂ  cĂ¢u SQL láº¥y tham sá»‘ **khĂ´ng cĂ³
        //   `ORDER BY`** â‡’ hĂ nh vi **phá»¥ thuá»™c hoĂ n toĂ n vĂ o thá»© tá»± SQL Server tráº£ dĂ²ng** (luáº­t #411 á»Ÿ dáº¡ng thuáº§n nháº¥t):
        //   Â· Thá»© tá»± `[MaxAttachmentSize, MaxAttachmentNumber]` â‡’ `Rows[0]` lĂ  *Size* â‡’ Ä‘iá»u kiá»‡n `else if` **khĂ´ng bao
        //     giá» Ä‘Ăºng** â‡’ `iMaxAttachmentNumber` **á»Ÿ nguyĂªn 0** â‡’ `if (iNumTempAttach >= 0)` **luĂ´n TRUE**
        //     â‡’ **Má»ŒI láº§n táº¡o/sá»­a máº«u email Ä‘á»u bá»‹ nĂ©m `Email_AttachmentNumberOverLimit`** â€” tĂ­nh nÄƒng Ä‘Ă­nh kĂ¨m **cháº¿t**.
        //   Â· Thá»© tá»± `[MaxAttachmentNumber, MaxAttachmentSize]` â‡’ `Rows[0]` lĂ  *Number* â‡’ cáº£ hai Ä‘Æ°á»£c gĂ¡n **Ä‘Ăºng**.
        //   â‡’ CĂ¹ng má»™t mĂ£, cĂ¹ng má»™t dá»¯ liá»‡u, **hai káº¿t quáº£ trĂ¡i ngÆ°á»£c** tuá»³ thá»© tá»± dĂ²ng. ÄĂ¢y lĂ  háº­u quáº£ **náº·ng nháº¥t**
        //     cá»§a #411 gáº·p tá»›i giá»: khĂ´ng pháº£i sai sá»‘, mĂ  lĂ  **cháº·n trá»n má»™t tĂ­nh nÄƒng trong má»™t ná»­a sá»‘ trÆ°á»ng há»£p**.
        // đŸ”´đŸ”´đŸ”´ **BAKE THAM Sá» VĂ€O NHĂY, Láº I CĂ’N TRá»˜N Vá»I SqlParameter**: cáº£ hai cĂ¢u trong guard Ä‘á»u
        //   `where DealerCode = '@strDealerCode'` rá»“i `StringUtils.Replace` â‡’ **bá» máº·t tiĂªm SQL** (há» #699/#576);
        //   riĂªng cĂ¢u thá»© hai **trá»™n** giĂ¡ trá»‹ bake (`@strDealerCode`) vá»›i `SqlParameter` tháº­t (`@pâ€¦` do `BuildClause`
        //   sinh) trong **cĂ¹ng má»™t cĂ¢u** â‡’ Ä‘Ăºng khuĂ´n nguy hiá»ƒm Ä‘Ă£ ghi trong sá»• lĂ  `[BAKE-PARAM-MIX]`.
        // đŸ”´đŸ”´đŸ”´ **GUARD Äá»ŒC THAM Sá» á» CSDL Äáº I LĂ NHÆ¯NG Äáº¾M á» CSDL CHĂNH**: `dbAction.ExecQuery(sqlGetParams)` vá»›i
        //   `dbAction = _dbDealer` (do cáº£ `_Create` láº«n `_Update` truyá»n vĂ o), cĂ²n `**_dbMain**.ExecQuery(sqlGetNumTempAttach)`
        //   **gĂµ cá»©ng**. â‡’ NgÆ°á»¡ng láº¥y má»™t nÆ¡i, sá»‘ Ä‘áº¿m láº¥y nÆ¡i khĂ¡c. CĂ¹ng dáº¡ng **guard-DB â‰  Ä‘áº¿m-DB** cá»§a #704.
        // đŸ”´đŸ”´ **`Rows.Count != 2` â€” GUARD THEO Sá» DĂ’NG, KHĂ”NG THEO Ná»˜I DUNG**: khai **thiáº¿u má»™t** tham sá»‘, hoáº·c khai
        //   **trĂ¹ng** thĂ nh ba dĂ²ng, Ä‘á»u ra **cĂ¹ng** mĂ£ `Email_AttachmentNotAllowed`. Y há»‡t bá»‡nh Ä‘Ă£ ghi á»Ÿ #587 (`!= 1`).
        // đŸ”´đŸ”´ **`Convert.ToInt32(ParamValue)` KHĂ”NG GUARD** â‡’ giĂ¡ trá»‹ rá»—ng hoáº·c `"10MB"` â‡’ **FormatException**, khĂ´ng
        //   pháº£i lá»—i nghiá»‡p vá»¥ (#408/#587).
        // âª **DÆ¯Æ NG TĂNH â€” #404: guard cá»§a `_Create` vĂ  `_Update` KHĂC NHAU ÄĂNG CHá»– ÄĂNG KHĂC**:
        //   `_Create` truyá»n `strTempEmailId = **null**` â‡’ `BuildClause("and","TempIDEmail","",â€¦)` vá»›i chuá»—i **rá»—ng**
        //     â‡’ má»‡nh Ä‘á» **bá»‹ bá» im láº·ng** (#410) â‡’ Ä‘áº¿m **toĂ n bá»™** máº«u cá»§a Ä‘áº¡i lĂ½ â€” **Ä‘Ăºng Ă½**.
        //   `_Update` truyá»n `strTempIDEmail` â‡’ `BuildClauseConditionSingle("and","TempIDEmail","**<>**",â€¦)`
        //     â‡’ **loáº¡i trá»« chĂ­nh báº£n ghi Ä‘ang sá»­a** â€” cÅ©ng **Ä‘Ăºng Ă½**.
        //   đŸ“Œ ÄĂ¢y lĂ  láº§n Ä‘áº§u trong sá»• gáº·p `BuildClause` bá»-im-láº·ng Ä‘Æ°á»£c dĂ¹ng **cĂ³ chá»§ Ă½** thay vĂ¬ lĂ  báº«y.
        // đŸ”´đŸ”´đŸ”´ **XOĂ Cá»¨NG vs HUá»¶ Má»€M â€” HAI CHĂNH SĂCH TRĂN CĂ™NG Má»˜T Báº¢NG**:
        //   `_Delete` cháº¡y `delete from Email_TempEmail` (**xoĂ¡ cá»©ng**) vĂ  chá»‰ trĂªn **`_dbMain`**;
        //   `_Cancel` (#711) Ä‘áº·t `IsActive = '0'` (**huá»· má»m**) vĂ  ghi **`_dbMain` + `_dbWH`**.
        //   â‡’ Hai Ä‘Æ°á»ng huá»·, hai chĂ­nh sĂ¡ch, **vĂ  hai pháº¡m vi CSDL khĂ¡c nhau** â‡’ xoĂ¡ á»Ÿ Main thĂ¬ báº£n ghi á»Ÿ **WH cĂ²n nguyĂªn**.
        // đŸ”´đŸ”´ **Äá»I CHIáº¾U Dá»¨T KHOĂT CHO #711**: `_Delete` **CĂ“** lá»c `and DealerCode=@DealerCode`, cĂ²n `_Cancel`
        //   **KHĂ”NG cĂ³ tham sá»‘ Ä‘áº¡i lĂ½ nĂ o**. â‡’ Viá»‡c #711 thiáº¿u pháº¡m vi Ä‘áº¡i lĂ½ **khĂ´ng pháº£i quy Æ°á»›c cá»§a báº£ng nĂ y**
        //   mĂ  lĂ  **thiáº¿u sĂ³t cá»§a riĂªng hĂ m huá»·** â€” nay Ä‘Ă£ cĂ³ báº±ng chá»©ng Ä‘á»‘i chiáº¿u trong chĂ­nh há» hĂ m.
        // đŸ”´ `_Delete` **khĂ´ng** cĂ³ `#region // Check`, `CMyException.Raise` **0 láº§n**, khĂ´ng Ä‘á»c sá»‘ dĂ²ng áº£nh hÆ°á»Ÿng
        //   â‡’ xoĂ¡ khoĂ¡ khĂ´ng tá»“n táº¡i váº«n **bĂ¡o thĂ nh cĂ´ng** (giá»‘ng #710).
        app.MapPost("/api/email/templates", async (EmailTemplateSourceDto dto, AppDbContext db, ITenantContext t) =>
        {
            var dc = (dto.DealerCode ?? "").Trim();
            // === CheckTempAttachmentLimit, tĂ¡i hiá»‡n 1:1 ká»ƒ cáº£ lá»—i Ä‘á»c nháº§m dĂ²ng ===
            var prm = await db.Masters.Where(m => m.OrgId == t.OrgId && m.Code == dc
                    && (m.Category == "MaxAttachmentSize" || m.Category == "MaxAttachmentNumber")).ToListAsync();
            if (prm.Count != 2)
                return Results.BadRequest(new { error = "Email_AttachmentNotAllowed", rowCount = prm.Count,
                    guardCountsRowsNotContent = "Rows.Count != 2 â€” thieu MOT tham so hay khai TRUNG thanh ba dong deu ra CUNG mot ma loi (y het #587 voi != 1)" });

            // đŸ”´ Nguá»“n KHĂ”NG cĂ³ ORDER BY â‡’ thá»© tá»± dĂ²ng quyáº¿t Ä‘á»‹nh hĂ nh vi. Äo cáº£ hai ká»‹ch báº£n.
            var firstIsSize = prm[0].Category == "MaxAttachmentSize";
            int maxSize = 0, maxNumber = 0;
            foreach (var row in prm)
            {
                if (row.Category == "MaxAttachmentSize") maxSize = int.TryParse(row.Name, out var a) ? a : 0;
                // đŸ”´ nguá»“n so prm[0] chá»© KHĂ”NG so `row` â€” giá»¯ 1:1.
                else if (prm[0].Category == "MaxAttachmentNumber") maxNumber = int.TryParse(row.Name, out var b) ? b : 0;
            }

            if (dto.TempFileBytes is > 0 && dto.TempFileBytes > maxSize)
                return Results.BadRequest(new { error = "Email_AttachmentSizeOverLimit", maxSize });

            // Nguá»“n Create Ä‘áº¿m TOĂ€N Bá»˜ máº«u cĂ³ tá»‡p cá»§a Ä‘áº¡i lĂ½ (má»‡nh Ä‘á» TempIDEmail bá»‹ bá» im láº·ng â€” Ä‘Ăºng Ă½).
            var numWithFile = await db.EmailTemplates.CountAsync(x => x.OrgId == t.OrgId && x.DealerCode == dc
                && x.TempFileAttachment != null);
            if (numWithFile >= maxNumber)
                return Results.BadRequest(new
                {
                    error = "Email_AttachmentNumberOverLimit", numWithFile, maxNumber,
                    blockedBecauseMaxNumberStayedZero = maxNumber == 0,
                    elseIfComparesRowZeroInsteadOfLoopVariable = "VONG LAP DOC NHAM DONG â€” else if SO Rows[0] THAY VI BIEN VONG LAP: foreach (DataRow paramsRow in dtGetParams.Rows) { if (paramsRow[ParamCode] == MaxAttachmentSize) {...} else if (dtGetParams.Rows[0][ParamCode] == MaxAttachmentNumber) {...} }. Nhanh else if LUON XET DONG DAU TIEN, khong xet dong dang lap. Va cau SQL lay tham so KHONG CO ORDER BY => hanh vi PHU THUOC HOAN TOAN VAO THU TU SQL Server tra dong (luat #411 dang thuan nhat): thu tu [Size, Number] => Rows[0] la Size => dieu kien else if KHONG BAO GIO DUNG => iMaxAttachmentNumber O NGUYEN 0 => if (iNumTempAttach >= 0) LUON TRUE => MOI lan tao/sua mau email deu bi nem Email_AttachmentNumberOverLimit, tinh nang dinh kem CHET; thu tu [Number, Size] => ca hai duoc gan DUNG. Cung mot ma, cung mot du lieu, HAI KET QUA TRAI NGUOC tuy thu tu dong",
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
                guardBakesDealerCodeAndMixesWithSqlParameter = "BAKE THAM SO VAO NHAY, LAI CON TRON VOI SqlParameter: ca hai cau trong guard deu where DealerCode = '@strDealerCode' roi StringUtils.Replace => BE MAT TIEM SQL (ho #699/#576); rieng cau thu hai TRON gia tri bake (@strDealerCode) voi SqlParameter that (@pâ€¦ do BuildClause sinh) trong CUNG MOT CAU => dung khuon nguy hiem [BAKE-PARAM-MIX]",
                guardReadsParamsOnDealerDbButCountsOnMainDb = "GUARD DOC THAM SO O CSDL DAI LY NHUNG DEM O CSDL CHINH: dbAction.ExecQuery(sqlGetParams) voi dbAction = _dbDealer (do ca _Create lan _Update truyen vao), con _dbMain.ExecQuery(sqlGetNumTempAttach) GO CUNG => nguong lay mot noi, so dem lay noi khac. Cung dang guard-DB KHAC dem-DB cua #704",
                convertToInt32NotGuarded = "Convert.ToInt32(ParamValue) KHONG GUARD => gia tri rong hoac 10MB => FormatException, khong phai loi nghiep vu (#408/#587)",
                differentFromCheckAttachmentLimitOf587 = "KHAC #587: #587 port CheckAttachmentLimit (:858) â€” MOT tham so, Rows.Count != 1, khong co cau dem. Day la ham ANH EM CheckTempAttachmentLimit (:2855) â€” HAI tham so, != 2, CO cau dem so mau da dinh kem. Hai guard cung ten goi, KHAC THAN",
                positiveCreateAndUpdateGuardsDifferCorrectly = "DUONG TINH #404: guard cua _Create va _Update KHAC NHAU DUNG CHO DANG KHAC. _Create truyen strTempEmailId = null => BuildClause(and, TempIDEmail, '', â€¦) voi chuoi RONG => menh de BI BO IM LANG (#410) => dem TOAN BO mau cua dai ly â€” DUNG Y. _Update truyen strTempIDEmail => BuildClauseConditionSingle(and, TempIDEmail, <>, â€¦) => LOAI TRU CHINH ban ghi dang sua â€” cung DUNG Y. Lan dau trong so gap BuildClause bo-im-lang duoc dung CO CHU Y thay vi la bay",
            });
        }).RequireAuthorization();


        // #712 `Email_TempEmail_Delete` (:3406) â€” XOĂ Cá»¨NG, chá»‰ `_dbMain`, CĂ“ lá»c `DealerCode`.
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
                hardDeleteVersusSoftCancelOnSameTable = "XOA CUNG vs HUY MEM â€” HAI CHINH SACH TREN CUNG MOT BANG: _Delete chay delete from Email_TempEmail (XOA CUNG) va chi tren _dbMain; _Cancel (#711) dat IsActive = 0 (HUY MEM) va ghi _dbMain + _dbWH => hai duong huy, hai chinh sach, VA HAI PHAM VI CSDL KHAC NHAU => xoa o Main thi ban ghi o WH CON NGUYEN",
                decisiveContrastForIssue711 = "DOI CHIEU DUT KHOAT CHO #711: _Delete CO loc and DealerCode=@DealerCode, con _Cancel KHONG co tham so dai ly nao => viec #711 thieu pham vi dai ly KHONG PHAI QUY UOC CUA BANG NAY ma la THIEU SOT CUA RIENG HAM HUY â€” nay da co bang chung doi chieu trong chinh ho ham",
                deleteHasNoCheckRegion = "_Delete KHONG co #region // Check (da liet ke tron region: Temp:, Init:, Save data, Catch, Finally), CMyException.Raise 0 LAN, khong doc so dong anh huong => xoa khoa khong ton tai van BAO THANH CONG (giong #710)",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #711 HUá»¶ MáºªU EMAIL `Email_TempEmail_Cancel` =====
        // `BizCarSv.SendMail.cs:3687-3827`, md5 `ab4fe8b7` â€” **KHá»P mĂ¡y 150, cĂ¹ng offset**.
        // â†’ `POST /api/email/templates/{tempIDEmail}/cancel`. Ná»£ Ä‘Ă£ ghi á»Ÿ #290 (`Program.cs:51329`), nay tráº£.
        // **DIFF vá»›i hĂ m huá»· anh em `Email_ConfigSendAuto_Cancel`** (:2004, md5 `22cb2d70`) â€” luáº­t #414.
        //
        // đŸ”´đŸ”´đŸ”´ **MĂƒ Lá»–I Máº¶C Äá»NH CHá»ˆ SANG Má»˜T HĂ€M HOĂ€N TOĂ€N KHĂC**:
        //     `string strErrorCodeDefault = TError.ErrCarSv.**Ser_Customer_Update**;`
        //   trong hĂ m tĂªn `Email_TempEmail_Cancel`. â‡’ **Má»i lá»—i khĂ´ng phĂ¢n loáº¡i cá»§a thao tĂ¡c huá»· máº«u email Ä‘Æ°á»£c tráº£ vá»
        //     client dÆ°á»›i mĂ£ lá»—i "cáº­p nháº­t khĂ¡ch hĂ ng"**. CĂ¹ng cÆ¡ cháº¿ copy-paste vá»›i #709, nhÆ°ng **náº·ng hÆ¡n háº³n**:
        //     #709 chá»‰ sai **nhĂ£n trong log**, á»Ÿ Ä‘Ă¢y sai **mĂ£ lá»—i tráº£ ra API** â‡’ phĂ­a gá»i báº¯t lá»—i theo mĂ£ sáº½ xá»­ lĂ½ nháº§m.
        //   đŸ“Œ Äá»‘i chiáº¿u: hĂ m anh em dĂ¹ng Ä‘Ăºng `TError.ErrCarSv.Email_ConfigSendAuto_Cancel`.
        // đŸ”´đŸ”´đŸ”´ **`"top 1 *"` KHĂ”NG CĂ“ `ORDER BY`** (#415 + #411): `GetTableContents(_dbMain, "Email_TempEmail",
        //   **"top 1 *"**, "", "TempIDEmail", "=", strTempIDEmail)` rá»“i `Rows[0]["IsActive"] = "0"`.
        //   â‡’ `TempIDEmail` mĂ  **khĂ´ng duy nháº¥t** thĂ¬ huá»· **má»™t máº«u báº¥t ká»³** trong nhĂ³m â€” vĂ  vĂ¬ `IsActive` lĂ  **huá»· má»m**,
        //     khĂ´ng ai tháº¥y máº«u sai Ä‘Ă£ bá»‹ táº¯t.
        // đŸ”´đŸ”´đŸ”´ **`Rows[0]` KHĂ”NG KIá»‚M `Rows.Count`** â‡’ `TempIDEmail` khĂ´ng tá»“n táº¡i â‡’ **IndexOutOfRangeException**
        //   giá»¯a transaction (há» #701/#709). `#region // Check` **khĂ´ng tá»“n táº¡i** â€” Ä‘Ă£ liá»‡t kĂª trá»n region Ä‘á»ƒ trĂ­ch:
        //   `Temp:` Â· `Init:` Â· `Update:` Â· `Catch of try:` Â· `Finally of try:`; `CMyException.Raise` **0 láº§n**.
        // đŸ”´đŸ”´đŸ”´ **HUá»¶ XUYĂN Äáº I LĂ â€” KHĂ”NG CĂ“ THAM Sá» Äáº I LĂ NĂ€O**: chuá»—i `DealerCode` xuáº¥t hiá»‡n **0 láº§n** trong toĂ n
        //   hĂ m, trong khi hĂ m anh em `Email_ConfigSendAuto_Cancel` **cĂ³** `strDealerCode` vĂ  lá»c theo nĂ³.
        //   â‡’ Náº¿u `TempIDEmail` trĂ¹ng giá»¯a cĂ¡c Ä‘áº¡i lĂ½, huá»· máº«u cá»§a Ä‘áº¡i lĂ½ nĂ y **cĂ³ thá»ƒ táº¯t máº«u cá»§a Ä‘áº¡i lĂ½ khĂ¡c**.
        //   đŸ“Œ Ä‚n khá»›p vá»›i #438, nÆ¡i Ä‘Ă£ ghi `EmailTemplate` **thiáº¿u háº³n** `DealerCode` mĂ  nguá»“n dĂ¹ng Ä‘á»ƒ lá»c.
        // đŸ”´đŸ”´ **TRANSACTION CSDL Äáº I LĂ: Má», KHĂ”NG GHI, KHĂ”NG COMMIT** â€” `_dbDealer.BeginTransaction()` cháº¡y, nhÆ°ng lá»‘i
        //   ra thĂ nh cĂ´ng chá»‰ `CommitSafety(_dbMain)` + `CommitSafety(_dbWH)`; `_dbDealer` **chá»‰ gáº·p `RollbackSafety`**.
        //   â‡’ CĂ¹ng há» #710 nhÆ°ng **khĂ´ng cĂ³ chĂº thĂ­ch thá»«a nháº­n** â‡’ á»Ÿ #710 lĂ  ná»£ **cĂ³ Ă½ thá»©c**, á»Ÿ Ä‘Ă¢y lĂ  **im láº·ng**.
        // đŸ”´ **GHI SANG CSDL THá»¨ HAI Báº°NG THá»¦ THUáº¬T TRáº NG THĂI DĂ’NG**: `AcceptChanges()` rá»“i
        //   `SetDataRowStateOfAllRows(ref dt, DataRowState.Modified)` rá»“i `_dbWH.SaveData(...)` â€” Ă©p DataTable "quĂªn"
        //   Ä‘Ă£ lÆ°u Ä‘á»ƒ lÆ°u láº¡i láº§n hai sang kho. Hoáº¡t Ä‘á»™ng, nhÆ°ng **hai CSDL khĂ´ng náº±m trong cĂ¹ng má»™t transaction**.
        // đŸ“Œ **HAI Há»Œ HĂ€M EMAIL DĂ™NG HAI THáº¾ Há»† KHUĂ”N**: `Email_ConfigSendAuto_*` dĂ¹ng cá» Ä‘Æ¡n `bNeedTransaction` (vĂ 
        //   `= false`), cĂ²n `Email_TempEmail_*`/`Email_Config_*` dĂ¹ng bá»™ ba `_Main/_WH/_Dealer`. #710 vĂ  #711 **Ä‘á»™c láº­p**
        //   xĂ¡c nháº­n cĂ¹ng má»™t ranh giá»›i â‡’ khĂ´ng pháº£i ngáº«u nhiĂªn tá»«ng hĂ m mĂ  lĂ  **hai tháº¿ há»‡ mĂ£**.
        // Â§12 Ă¡nh xáº¡: nguá»“n Ä‘áº·t cá»™t lĂ  `**IsActive**` (giĂ¡ trá»‹ `"0"`), Mini Ä‘áº·t lĂ  `FlagActive` â€” ghi rĂµ, **khĂ´ng** Ä‘á»•i
        //   tĂªn bĂªn nĂ o. Â§12 GAP Ä‘Ă£ vĂ¡: `EmailTemplate` **thiáº¿u `TempIDEmail`** â€” chĂ­nh lĂ  khoĂ¡ hĂ m nĂ y tra.
        app.MapPost("/api/email/templates/{tempIDEmail}/cancel", async (string tempIDEmail, AppDbContext db, ITenantContext t) =>
        {
            var key = (tempIDEmail ?? "").Trim();
            // đŸ”´ Nguá»“n KHĂ”NG lá»c theo Ä‘áº¡i lĂ½. Giá»¯ 1:1 vĂ  Äáº¾M sá»‘ báº£n ghi khá»›p Ä‘á»ƒ lá»™ rá»§i ro xuyĂªn Ä‘áº¡i lĂ½.
            var matches = await db.EmailTemplates.AsTracking().Where(x => x.OrgId == t.OrgId && x.TempIDEmail == key) // vinacore:tracked-write
                .OrderBy(x => x.Id).ToListAsync();

            if (matches.Count == 0)
                return Results.BadRequest(new
                {
                    error = "TEMPIDEMAIL_NOT_FOUND", tempIDEmail = key,
                    sourceWouldThrowIndexOutOfRange = "Rows[0] KHONG KIEM Rows.Count => TempIDEmail khong ton tai => IndexOutOfRangeException giua transaction (ho #701/#709)",
                });

            // Nguá»“n `top 1 *` KHĂ”NG ORDER BY â‡’ dĂ²ng báº¥t ká»³. Port sáº¯p xĂ¡c Ä‘á»‹nh rá»“i má»›i láº¥y dĂ²ng Ä‘áº§u.
            var row = matches[0];
            row.IsActive = "0";       // nguá»“n: cá»™t tĂªn `IsActive`, gĂ¡n chuá»—i "0" (huá»· má»m)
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
                top1WithoutOrderBy = "top 1 * KHONG CO ORDER BY (#415 + #411): GetTableContents(_dbMain, Email_TempEmail, top 1 *, '', TempIDEmail, =, strTempIDEmail) roi Rows[0][IsActive] = 0 => TempIDEmail ma KHONG DUY NHAT thi huy MOT MAU BAT KY trong nhom â€” va vi IsActive la HUY MEM, khong ai thay mau sai da bi tat",
                noCheckRegionAtAll = "#region // Check KHONG TON TAI â€” da liet ke tron region de trich: Temp:, Init:, Update:, Catch of try:, Finally of try:; CMyException.Raise 0 LAN",
                cancelsAcrossDealersNoDealerParam = "HUY XUYEN DAI LY â€” KHONG CO THAM SO DAI LY NAO: chuoi DealerCode xuat hien 0 LAN trong toan ham, trong khi ham anh em Email_ConfigSendAuto_Cancel CO strDealerCode va loc theo no => neu TempIDEmail trung giua cac dai ly, huy mau cua dai ly nay CO THE TAT MAU CUA DAI LY KHAC. An khop voi #438 noi da ghi EmailTemplate THIEU HAN DealerCode ma nguon dung de loc",
                dealerTransactionOpenedNeverWrittenNeverCommitted = "TRANSACTION CSDL DAI LY: MO, KHONG GHI, KHONG COMMIT â€” _dbDealer.BeginTransaction() chay, nhung loi ra thanh cong chi CommitSafety(_dbMain) + CommitSafety(_dbWH); _dbDealer CHI GAP RollbackSafety. Cung ho #710 nhung KHONG CO CHU THICH THUA NHAN => o #710 la no CO Y THUC, o day la IM LANG",
                secondDbWrittenByRowStateTrick = "GHI SANG CSDL THU HAI BANG THU THUAT TRANG THAI DONG: AcceptChanges() roi SetDataRowStateOfAllRows(ref dt, DataRowState.Modified) roi _dbWH.SaveData(...) â€” ep DataTable quen da luu de luu lai lan hai sang kho. Hoat dong, nhung HAI CSDL KHONG NAM TRONG CUNG MOT TRANSACTION",
                twoGenerationsOfTemplate = "HAI HO HAM EMAIL DUNG HAI THE HE KHUON: Email_ConfigSendAuto_* dung co don bNeedTransaction (va = false), con Email_TempEmail_*/Email_Config_* dung bo ba _Main/_WH/_Dealer. #710 va #711 DOC LAP xac nhan cung mot ranh gioi => khong phai ngau nhien tung ham ma la HAI THE HE MA",
                columnNameMapping = "Â§12 anh xa: nguon dat cot la IsActive (gia tri 0), Mini dat la FlagActive â€” ghi ro, KHONG doi ten ben nao",
                gapTempIdEmailWasMissing = "Â§12 GAP da va: EmailTemplate THIEU TempIDEmail â€” chinh la khoa ham nay tra",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #710 XOĂ Cáº¤U HĂŒNH MĂY CHá»¦ THÆ¯ `Email_Config_Delete` =====
        // `BizCarSv.SendMail.cs:2563-2689`, md5 `d18efe1d` â€” **KHá»P mĂ¡y 150, cĂ¹ng offset**.
        // â†’ `DELETE /api/email/serverconfigs/{idConfig}`. Báº£ng `Email_Config` Ä‘Ă£ bá»‹ **Äá»ŒC** á»Ÿ #433/#594; **xoĂ¡ thĂ¬ chÆ°a port**.
        // **DIFF vá»›i hĂ m xoĂ¡ anh em `Email_ConfigSendAuto_Delete`** (:1603, md5 `4b44ea20`) â€” luáº­t #414, vĂ  khĂ¡c biá»‡t
        // **KHĂ”NG** náº±m á»Ÿ cĂ¢u SQL mĂ  á»Ÿ **khá»‘i khai bĂ¡o**:
        //
        // đŸ”´đŸ”´đŸ”´ **HAI HĂ€M XOĂ ANH EM DĂ™NG HAI MĂ” HĂŒNH TRANSACTION KHĂC Háº²N NHAU**:
        //   Â· `Email_Config_Delete` (Ä‘Ă¢y): `bNeedTransaction_Main = true` Â· `_WH = true` Â· `_Dealer = true`
        //     â‡’ má»Ÿ **ba** transaction, ghi **hai** CSDL (`_dbMain` + `_dbWH`).
        //   Â· `Email_ConfigSendAuto_Delete`: `bool bNeedTransaction = **false**` â‡’ **KHĂ”NG má»Ÿ transaction nĂ o**, ghi
        //     **má»™t** CSDL (`_dbMain`).
        //   â‡’ Hai mĂ n cáº¥u hĂ¬nh email cáº¡nh nhau, cĂ¹ng thao tĂ¡c "xoĂ¡", **hai mĂ´ hĂ¬nh an toĂ n dá»¯ liá»‡u khĂ¡c nhau**.
        //     KhĂ´ng cĂ³ dáº¥u váº¿t nĂ o cho biáº¿t Ä‘Ă¢y lĂ  chá»§ Ă½ â‡’ ghi cá», **khĂ´ng káº¿t luáº­n cĂ¡i nĂ o Ä‘Ăºng**.
        // đŸ”´đŸ”´đŸ”´ **TRANSACTION CSDL Äáº I LĂ ÄÆ¯á»¢C Má» Rá»’I ROLLBACK â€” CHĂNH TĂC GIáº¢ GHI "khĂ´ng dĂ¹ng"**:
        //     `if (bNeedTransaction_Dealer) _dbDealer.BeginTransaction();`   â€¦ vĂ  á»Ÿ lá»‘i ra thĂ nh cĂ´ng:
        //     `TDALUtils.DBUtils.RollbackSafety(_dbDealer);**//khĂ´ng dĂ¹ng**`
        //   â‡’ Má»—i láº§n xoĂ¡ cáº¥u hĂ¬nh thÆ° Ä‘á»u **má»Ÿ má»™t transaction vĂ´ Ă­ch** trĂªn CSDL Ä‘áº¡i lĂ½ rá»“i rollback â‡’ **giá»¯ khoĂ¡
        //     vĂ  tĂ i nguyĂªn khĂ´ng vĂ¬ gĂ¬ cáº£**. ÄĂ¢y lĂ  ca **thá»© ba** cá»§a há» "transaction Ä‘áº¡i lĂ½ thá»«a" sau #697
        //     (`MigratePartInstance`) vĂ  #701 (`OSVeloca_Ser_Customer_Save`) â€” nhÆ°ng **khĂ¡c cháº¥t**: hai ca kia
        //     **cĂ³ ghi**, ca nĂ y **má»Ÿ rá»“i bá»**, vĂ  **cĂ³ chĂº thĂ­ch thá»«a nháº­n**.
        // đŸ”´đŸ”´đŸ”´ **XOĂ KHĂ”NG KIá»‚M Tá»’N Táº I, KHĂ”NG Äá»ŒC Sá» DĂ’NG áº¢NH HÆ¯á»NG**: `#region // Check` **khĂ´ng tá»“n táº¡i** (Ä‘Ă£ má»Ÿ
        //   vĂ  liá»‡t kĂª region Ä‘á»ƒ trĂ­ch â€” chá»‰ cĂ³ `Temp:`/`Init:`/`Save data`/`Catch`/`Finally`), `CMyException.Raise`
        //   **0 láº§n**, vĂ  káº¿t quáº£ `ExecQuery` **khĂ´ng Ä‘Æ°á»£c dĂ¹ng**. â‡’ XoĂ¡ má»™t `IdConfig` **khĂ´ng tá»“n táº¡i** â‡’ **bĂ¡o thĂ nh
        //   cĂ´ng**. Giá»‘ng há»‡t hĂ m anh em (#404: Ä‘á»‘i chiáº¿u cáº£ hai, **khĂ´ng lá»‡ch** á»Ÿ Ä‘iá»ƒm nĂ y).
        // đŸ”´đŸ”´ **XOĂ á» `_dbMain` + `_dbWH` NHÆ¯NG KHĂ”NG á» `_dbDealer`** â€” trong khi khoĂ¡ xoĂ¡ lĂ  **cáº·p**
        //   `(DealerCode, IdConfig)`, tá»©c báº£ng vá»‘n phĂ¢n theo Ä‘áº¡i lĂ½. Náº¿u CSDL Ä‘áº¡i lĂ½ **cÅ©ng** giá»¯ `Email_Config` thĂ¬
        //   báº£n ghi á»Ÿ Ä‘Ă³ **khĂ´ng bá»‹ xoĂ¡** â‡’ cáº¥u hĂ¬nh "Ä‘Ă£ xoĂ¡" váº«n cĂ²n sá»‘ng á»Ÿ má»™t nÆ¡i. **ChÆ°a xĂ¡c minh â‡’ ghi cá».**
        // âª **Ă‚M TĂNH â€” tham sá»‘ hoĂ¡ ÄĂNG**: `@DealerCode`/`@IdConfig` truyá»n qua `ExecQuery`, khĂ´ng bake.
        // âª **Ă‚M TĂNH â€” cĂ¢u SQL cá»§a hai hĂ m anh em GIá»NG NHAU vá» hĂ¬nh dáº¡ng** (`delete â€¦ where (1=1) and DealerCode=@â€¦
        //   and <khoĂ¡>=@â€¦`) â‡’ Ä‘Ăºng dá»± Ä‘oĂ¡n cá»§a luáº­t #414: khĂ¡c biá»‡t tháº­t **khĂ´ng** á»Ÿ `WHERE`.
        app.MapDelete("/api/email/serverconfigs/{idConfig}", async (string idConfig, AppDbContext db, ITenantContext t,
            string? dealerCode) =>
        {
            var id = (idConfig ?? "").Trim();
            var dlr = (dealerCode ?? "").Trim();
            // Nguá»“n lá»c theo Cáº¶P (DealerCode, IdConfig) â€” giá»¯ nguyĂªn hĂ¬nh dáº¡ng khoĂ¡.
            var rows = await db.EmailServerConfigs
                .Where(x => x.OrgId == t.OrgId && x.IdConfig == id && x.DealerCode == dlr).ToListAsync();

            // đŸ”´ Nguá»“n KHĂ”NG kiá»ƒm tá»“n táº¡i vĂ  KHĂ”NG Ä‘á»c sá»‘ dĂ²ng â‡’ luĂ´n bĂ¡o thĂ nh cĂ´ng.
            // Port giá»¯ hĂ nh vi (khĂ´ng lá»—i) nhÆ°ng TRáº¢ sá»‘ dĂ²ng tháº­t Ä‘á»ƒ Ä‘o.
            var deleted = rows.Count;
            if (deleted > 0) { db.EmailServerConfigs.RemoveRange(rows); await db.SaveChangesAsync(); }

            return Results.Ok(new
            {
                idConfig = id, dealerCode = dlr, deleted,
                deletedNothingButSourceWouldStillReportSuccess = deleted == 0,
                // ===== #710 =====
                twoSiblingDeletesUseDifferentTransactionModels = "HAI HAM XOA ANH EM DUNG HAI MO HINH TRANSACTION KHAC HAN NHAU: Email_Config_Delete (day) co bNeedTransaction_Main = true, _WH = true, _Dealer = true => mo BA transaction, ghi HAI CSDL (_dbMain + _dbWH); Email_ConfigSendAuto_Delete co bool bNeedTransaction = false => KHONG mo transaction nao, ghi MOT CSDL (_dbMain). Hai man cau hinh email canh nhau, cung thao tac xoa, HAI MO HINH AN TOAN DU LIEU KHAC NHAU. Khong co dau vet nao cho biet day la chu y => ghi co, KHONG ket luan cai nao dung",
                dealerTransactionOpenedThenRolledBackAuthorSaysUnused = "TRANSACTION CSDL DAI LY DUOC MO ROI ROLLBACK â€” CHINH TAC GIA GHI khong dung: if (bNeedTransaction_Dealer) _dbDealer.BeginTransaction(); â€¦ va o loi ra THANH CONG: TDALUtils.DBUtils.RollbackSafety(_dbDealer);//khong dung => moi lan xoa cau hinh thu deu MO MOT TRANSACTION VO ICH tren CSDL dai ly roi rollback => GIU KHOA VA TAI NGUYEN KHONG VI GI CA. Ca THU BA cua ho transaction-dai-ly-thua sau #697 (MigratePartInstance) va #701 (OSVeloca_Ser_Customer_Save) â€” nhung KHAC CHAT: hai ca kia CO GHI, ca nay MO ROI BO, va CO CHU THICH THUA NHAN",
                deleteWithoutExistenceCheckOrRowCount = "XOA KHONG KIEM TON TAI, KHONG DOC SO DONG ANH HUONG: #region // Check KHONG TON TAI (da mo va liet ke region de trich â€” chi co Temp:, Init:, Save data, Catch, Finally), CMyException.Raise 0 LAN, va ket qua ExecQuery KHONG DUOC DUNG => xoa mot IdConfig KHONG TON TAI => BAO THANH CONG. Giong het ham anh em (#404: doi chieu ca hai, KHONG LECH o diem nay)",
                deletesMainAndWhButNotDealer = "XOA O _dbMain + _dbWH NHUNG KHONG O _dbDealer â€” trong khi khoa xoa la CAP (DealerCode, IdConfig), tuc bang von phan theo dai ly. Neu CSDL dai ly CUNG giu Email_Config thi ban ghi o do KHONG BI XOA => cau hinh da-xoa van con song o mot noi. CHUA XAC MINH => ghi co",
                negativeProperlyParameterised = "AM TINH: @DealerCode/@IdConfig truyen qua ExecQuery, khong bake",
                negativeSqlShapeIdenticalBetweenSiblings = "AM TINH: cau SQL cua hai ham anh em GIONG NHAU ve hinh dang (delete â€¦ where (1=1) and DealerCode=@â€¦ and <khoa>=@â€¦) => dung du doan cua luat #414: khac biet that KHONG o WHERE ma o KHOI KHAI BAO",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #709 HĂ€NG Äá»¢I EMAIL Tá»° Äá»˜NG `Email_SendEmailAutoTemp_*` =====
        // `BizCarSv.SendMail.cs` â€” `_Get` :4401-4560 md5 `b91d27b6` Â· `_Create` :3829-4050 md5 `6b6c8668` Â·
        // `_Update` :4052-4275 md5 `db5db4ed`. â†’ `GET|POST /api/email/autotemp`, `PUT /api/email/autotemp/{autoTempID}`.
        // Báº£ng `Email_SendEmailAutoTemp` Ä‘Ă£ bá»‹ **Äá»ŒC** á»Ÿ #300 (báº£ng mĂ£ tráº¡ng thĂ¡i) vĂ  #594, nhÆ°ng **CRUD thĂ¬ chÆ°a port**.
        //
        // đŸ”´đŸ”´đŸ”´ **NHĂƒN THAM Sá» TRONG LOG Lá»–I Bá» GĂN Lá»†CH â€” CHĂ‰P Tá»ª HĂ€M KHĂC**: `alParamsCoupleError` cá»§a `_Get` ghi
        //     `"strTempSubjectConditionList", **strCusIDConditionList**`
        //     `"strTempFileAttachmentConditionList", **strSubjectConditionList**`
        //   â‡’ Khi cĂ³ sá»± cá»‘, log ghi **tĂªn tham sá»‘ SAI**: giĂ¡ trá»‹ lá»c theo *mĂ£ khĂ¡ch* hiá»‡n dÆ°á»›i nhĂ£n *Subject*, giĂ¡ trá»‹
        //     lá»c theo *Subject* hiá»‡n dÆ°á»›i nhĂ£n *FileAttachment* â€” mĂ  hĂ m nĂ y **khĂ´ng há» cĂ³** tham sá»‘ Ä‘Ă­nh kĂ¨m.
        //   đŸ“Œ Tiá»n tá»‘ `strTemp*` lĂ  tá»« vá»±ng cá»§a há» `Email_TempEmail_*` â‡’ khá»‘i nĂ y **chĂ©p nguyĂªn tá»« hĂ m khĂ¡c**, Ä‘Ăºng
        //     kiá»ƒu Ä‘Ă£ báº¯t á»Ÿ #703 (khá»‘i `Clear For Debug`) vĂ  #707 (danh sĂ¡ch tham sá»‘ 7/8). **Äiá»u tra sá»± cá»‘ sáº½ Ä‘i
        //     sai hÆ°á»›ng**, khĂ´ng pháº£i lá»—i cháº¡y.
        // đŸ”´đŸ”´đŸ”´ **`_Update` KHĂ”NG KIá»‚M Tá»’N Táº I â€” Lá»–I THEO Vá» TRĂ DĂ’NG** (luáº­t #411, há» #701):
        //     `DataTable dt = GetTableContents(â€¦, "AutoTempID", "=", strAutoTempID);` rá»“i **ngay láº­p tá»©c**
        //     `dt.Rows[0]["DealerCode"] = strDealerCode;` â€” **khĂ´ng** kiá»ƒm `Rows.Count`.
        //   â‡’ `AutoTempID` khĂ´ng tá»“n táº¡i â‡’ **IndexOutOfRangeException** giá»¯a má»™t transaction, thay vĂ¬ bĂ¡o lá»—i nghiá»‡p vá»¥.
        // đŸ”´đŸ”´đŸ”´ **#403/#404 â€” Cáº¢ `_Create` LáºªN `_Update` Äá»€U KHĂ”NG CĂ“ `#region // Check`**. ÄĂ£ má»Ÿ vĂ  liá»‡t kĂª **toĂ n bá»™**
        //   region cá»§a cáº£ hai Ä‘á»ƒ trĂ­ch: `_Create` = `Temp:` Â· `Init:` Â· `Catch of try:` Â· `Finally of try:`;
        //   `_Update` = `Temp:` Â· `Init:` Â· `Update:` Â· `Catch of try:` Â· `Finally of try:`. **KhĂ´ng** region kiá»ƒm nĂ o,
        //   vĂ  **`CMyException.Raise` xuáº¥t hiá»‡n 0 láº§n á»Ÿ cáº£ hai** â‡’ Ä‘Ă¢y lĂ  hai Ä‘Æ°á»ng **GHI KHĂ”NG VALIDATE**.
        //   đŸ“Œ Báº¥t Ä‘á»‘i xá»©ng phá»¥: `_Update` cĂ³ `#region // Update:` cĂ²n `_Create` **khĂ´ng** cĂ³ `#region // Create:`.
        // đŸ”´đŸ”´ **`DealerCode` LĂ€ Cá»˜T DUY NHáº¤T KHĂ”NG ÄÆ¯á»¢C Báº¢O Vá»† Rá»–NG**: báº£y cá»™t kia (`CusID`, `Body`, `Subject`,
        //   `TypeEmail`, `CurrentDate`, `ConfigAutoID`, `Status`, `CusEmail`) Ä‘á»u theo khuĂ´n
        //   `if (IsNullOrEmpty(x)) Rows[0][c] = DBNull.Value; else Rows[0][c] = x;`, riĂªng `DealerCode` **gĂ¡n tháº³ng**
        //   â‡’ gá»­i rá»—ng thĂ¬ ghi **chuá»—i rá»—ng** chá»© khĂ´ng pháº£i NULL â‡’ hai cĂ¡ch biá»ƒu diá»…n "khĂ´ng cĂ³ Ä‘áº¡i lĂ½" trong cĂ¹ng báº£ng.
        //   â ï¸ **`_Create` vĂ  `_Update` GIá»NG Há»†T NHAU á»Ÿ Ä‘iá»ƒm nĂ y** (#404: Ä‘Ă£ Ä‘á»‘i chiáº¿u cáº£ hai, khĂ´ng lá»‡ch).
        // đŸ”´đŸ”´ **Lá»ŒC TRĂN HAI Cá»˜T Ná»˜I DUNG**: `BuildClause` Ä‘áº·t trĂªn `tmpAuto.**Body**` vĂ  `tmpAuto.**Subject**` â€” thĂ¢n
        //   vĂ  tiĂªu Ä‘á» email. Náº¿u lĂ  `ntext`/`nvarchar(max)` thĂ¬ `=` **khĂ´ng so Ä‘Æ°á»£c** á»Ÿ SQL Server (pháº£i `cast`).
        //   Ghi cá»: chÆ°a xĂ¡c minh kiá»ƒu cá»™t.
        // đŸ”´ **`BuildClause("and ", â€¦)` â€” Dáº¤U CĂCH THá»ªA** chá»‰ á»Ÿ dĂ²ng `Subject` (bá»‘n dĂ²ng kia lĂ  `"and"`). Sinh
        //   `and  tmpAuto.Subject` (hai dáº¥u cĂ¡ch) â‡’ **há»£p lá»‡, vĂ´ háº¡i**, nhÆ°ng lĂ  dáº¥u váº¿t sá»­a tay láº» táº».
        // đŸ”´ **NÄ‚M `BuildClause` Äá»€U ÄĂ’I TOĂN Tá»¬** (#410): gá»­i tráº§n cáº£ nÄƒm â‡’ má»i má»‡nh Ä‘á» **bá»‹ bá» im láº·ng** â‡’
        //   `where (1=1)` â‡’ **tráº£ toĂ n bá»™ hĂ ng Ä‘á»£i email**. Port Ă©p phĂ¢n trang.
        // đŸ”´ `select ***** from Email_SendEmailAutoTemp` â‡’ há»£p Ä‘á»“ng cá»™t theo schema (há» #677/#700/#702).
        // Â§12 GAP Ä‘Ă£ vĂ¡: entity `EmailSendAutoTemp` **thiáº¿u `AutoTempID`** â€” chĂ­nh lĂ  **khoĂ¡** `_Update` dĂ¹ng Ä‘á»ƒ tra.
        app.MapGet("/api/email/autotemp", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? autoTempID, string? cusID, string? body, string? subject,
            int? recordStart, int? recordCount) =>
        {
            var qy = db.EmailSendAutoTemps.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(autoTempID)) qy = qy.Where(x => x.AutoTempID == autoTempID!.Trim());
            if (!string.IsNullOrWhiteSpace(cusID)) qy = qy.Where(x => x.CusID == cusID!.Trim());
            // Nguá»“n lá»c tháº³ng trĂªn hai cá»™t Ná»˜I DUNG; Mini dĂ¹ng Contains cho dĂ¹ng Ä‘Æ°á»£c thá»±c táº¿.
            if (!string.IsNullOrWhiteSpace(body)) qy = qy.Where(x => x.Body != null && x.Body.Contains(body!.Trim()));
            if (!string.IsNullOrWhiteSpace(subject)) qy = qy.Where(x => x.Subject != null && x.Subject.Contains(subject!.Trim()));

            var total = await qy.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 2000 ? recordCount!.Value : 500;
            var items = await qy.OrderByDescending(x => x.CreatedDate).ThenBy(x => x.Id).Skip(skip).Take(take)
                .Select(x => new { x.Id, x.AutoTempID, x.DealerCode, x.CusID, x.CusEmail, x.Subject, x.Body,
                                   x.CurrentDate, x.TypeEmail, x.ConfigAutoID, x.Status, x.SendType, x.CreatedDate,
                                   x.BatchId, x.Remark })   // #1252 Â§12
                .ToListAsync();

            return Results.Ok(new
            {
                count = items.Count, total, skip, take, items,
                // ===== #709 =====
                errorLogLabelsAreCopiedFromAnotherFunction = "NHAN THAM SO TRONG LOG LOI BI GAN LECH â€” CHEP TU HAM KHAC: alParamsCoupleError cua _Get ghi (strTempSubjectConditionList, strCusIDConditionList) va (strTempFileAttachmentConditionList, strSubjectConditionList) => khi co su co, log ghi TEN THAM SO SAI: gia tri loc theo ma khach hien duoi nhan Subject, gia tri loc theo Subject hien duoi nhan FileAttachment â€” ma ham nay KHONG HE co tham so dinh kem. Tien to strTemp* la tu vung cua ho Email_TempEmail_* => khoi nay CHEP NGUYEN TU HAM KHAC, dung kieu da bat o #703 (khoi Clear For Debug) va #707 (danh sach tham so 7/8). DIEU TRA SU CO SE DI SAI HUONG, khong phai loi chay",
                fiveClausesAllNeedOperator = "NAM BuildClause DEU DOI TOAN TU (#410): gui tran ca nam => moi menh de BI BO IM LANG => where (1=1) => TRA TOAN BO HANG DOI EMAIL. Port ep phan trang",
                filtersSitOnTwoContentColumns = "LOC TREN HAI COT NOI DUNG: BuildClause dat tren tmpAuto.Body va tmpAuto.Subject â€” than va tieu de email. Neu la ntext/nvarchar(max) thi = KHONG SO DUOC o SQL Server (phai cast). Ghi co: chua xac minh kieu cot",
                extraSpaceInAndOperator = "BuildClause(and , â€¦) â€” DAU CACH THUA chi o dong Subject (bon dong kia la and). Sinh and  tmpAuto.Subject (hai dau cach) => HOP LE, VO HAI, nhung la dau vet sua tay le te",
                selectStarOnQueueTable = "select * from Email_SendEmailAutoTemp => hop dong cot theo schema (ho #677/#700/#702)",
                gapAutoTempIdWasMissing = "Â§12 GAP da va: entity EmailSendAutoTemp THIEU AutoTempID â€” chinh la KHOA ma _Update dung de tra",
            });
        }).RequireAuthorization();


        // #709 `Email_SendEmailAutoTemp_Create` (:3829). KHĂ”NG cĂ³ `#region // Check`, `CMyException.Raise` = 0 láº§n.
        app.MapPost("/api/email/autotemp", async (EmailAutoTempDto dto, AppDbContext db, ITenantContext t) =>
        {
            // đŸ”´ Nguá»“n KHĂ”NG validate gĂ¬. Port giá»¯ 1:1 vĂ  tráº£ cá», khĂ´ng tá»± thĂªm guard.
            string? OrNull(string? v) => string.IsNullOrEmpty(v) ? null : v;
            var row = new EmailSendAutoTemp
            {
                OrgId = t.OrgId,
                AutoTempID = OrNull(dto.AutoTempID),
                // đŸ”´ cá»™t DUY NHáº¤T nguá»“n gĂ¡n THáº²NG, khĂ´ng quy rá»—ng vá» NULL.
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


        // #709 `Email_SendEmailAutoTemp_Update` (:4052). Tra theo `AutoTempID` rá»“i ghi `Rows[0]` KHĂ”NG kiá»ƒm `Rows.Count`.
        app.MapPut("/api/email/autotemp/{autoTempID}", async (string autoTempID, EmailAutoTempDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var key = (autoTempID ?? "").Trim();
            var row = await db.EmailSendAutoTemps.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AutoTempID == key);
            if (row is null)
                // đŸ”´ Nguá»“n á»Ÿ Ä‘Ă¢y nĂ©m IndexOutOfRangeException (Rows[0] trĂªn báº£ng rá»—ng). Port tráº£ lá»—i nghiá»‡p vá»¥ + cá».
                return Results.BadRequest(new
                {
                    error = "AUTOTEMPID_NOT_FOUND", autoTempID = key,
                    sourceWouldThrowIndexOutOfRange = "_Update KHONG KIEM TON TAI â€” LOI THEO VI TRI DONG (luat #411, ho #701): DataTable dt = GetTableContents(â€¦, AutoTempID, =, strAutoTempID); roi NGAY LAP TUC dt.Rows[0][DealerCode] = strDealerCode; â€” KHONG kiem Rows.Count => AutoTempID khong ton tai => IndexOutOfRangeException giua mot transaction, thay vi bao loi nghiep vu",
                });

            string? OrNull(string? v) => string.IsNullOrEmpty(v) ? null : v;
            row.DealerCode = dto.DealerCode;                 // giá»‘ng `_Create`: gĂ¡n tháº³ng, khĂ´ng quy rá»—ng vá» NULL
            row.CusID = OrNull(dto.CusID); row.Body = OrNull(dto.Body); row.Subject = OrNull(dto.Subject);
            row.TypeEmail = OrNull(dto.TypeEmail); row.CurrentDate = OrNull(dto.CurrentDate);
            row.ConfigAutoID = OrNull(dto.ConfigAutoID); row.Status = OrNull(dto.Status);
            row.CusEmail = OrNull(dto.CusEmail);
            row.BatchId = OrNull(dto.BatchId); row.Remark = OrNull(dto.Remark);   // #1252 Â§12
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.AutoTempID, row.DealerCode, row.Status, updated = true });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #708 VELOCA: CHI TIáº¾T Má»˜T PHIáº¾U XUáº¤T KHO =====
        // `OSVeloca_Ser_Inv_StockOut_GetByStockOutID` (`BizCarSv.Inventory.StockOut.cs:18670-19344`, md5 `f8ba332e`
        // â€” **KHá»P mĂ¡y 150, cĂ¹ng offset**) â†’ `GET /api/osveloca/stockouts/{stockOutNo}/detail`.
        // Nguá»“n tráº£ **sĂ¡u** báº£ng (Mst_Inventory Â· Mst_Product Â· Mst_Customer Â· InvF_InventoryOut Â·
        // â€¦OutCover Â· â€¦OutDtl). CĂ¹ng vĂ²ng Ä‘á»i vá»›i #706: chá»‰ láº¥y phiáº¿u **chÆ°a Ä‘á»“ng bá»™**.
        //
        // đŸ”´đŸ”´đŸ”´ **MĂƒ KHO GĂ• Cá»¨NG THEO MĂƒ Äáº I LĂ â€” Láº¶P Láº I SĂU Láº¦N**:
        //     `case when siso.DealerCode = 'VN029' then 'PTDL' â€¦ when 'V3601' then 'KHOTONG' â€¦ else 'PTDL' end`
        //   CĂ¹ng má»™t danh sĂ¡ch **nÄƒm Ä‘áº¡i lĂ½** Ä‘Æ°á»£c chĂ©p láº¡i á»Ÿ `InvCode` Â· `InvBUCode` Â· `InvBUPattern` Â· `InvName` Â·
        //   `InvCodeParent` Â· `InvCodeOut`. **Äáº¡i lĂ½ má»›i â‡’ rÆ¡i vĂ o `else 'PTDL'` â‡’ gĂ¡n SAI kho**, im láº·ng.
        //   â ï¸ VĂ  ngay trĂªn Ä‘Ă³, Ä‘oáº¡n **ÄĂNG** (Ä‘á»c `Ser_Inv_Stock` tháº­t) **bá»‹ comment trá»n** vá»›i lĂ½ do ghi rĂµ:
        //     `-- 20240401. HuongTTT: Code nĂ y lĂ  Ä‘Ăºng nhÆ°ng â€¦ hiá»‡n pháº§n táº¡o PX Ä‘ang Ä‘á»ƒ mĂ£ kho lĂ  null nĂªn rem láº¡i`
        //   â‡’ ÄĂ¢y lĂ  **ná»£ ká»¹ thuáº­t cĂ³ chá»§ Ă½, cĂ³ háº¡n** â€” chá» phiáº¿u xuáº¥t truyá»n mĂ£ kho thĂ¬ bá» khá»‘i gĂµ cá»©ng.
        // đŸ”´đŸ”´đŸ”´ **NHĂNH `else` THIáº¾U Háº²N MĂƒ Vá» TRĂ VĂ€ THIáº¾U `%`**: trong `case` sinh `InvBUCode`/`InvBUPattern` cá»§a
        //   nhĂ¡nh `union` (vá»‹ trĂ­ kho), **cáº£ nÄƒm** `when` Ä‘á»u ná»‘i `sml.LocationCode`, riĂªng `else` chá»‰ ra
        //   `Concat('I.', 'PTDL')` â€” **máº¥t pháº§n `.LocationCode`** vĂ  (á»Ÿ `InvBUPattern`) **máº¥t cáº£ kĂ½ tá»± `%`**.
        //   â‡’ Äáº¡i lĂ½ ngoĂ i danh sĂ¡ch â‡’ mĂ£ BU vĂ  **máº«u tĂ¬m kiáº¿m** Ä‘á»u sai hĂ¬nh dáº¡ng. **Bug tháº­t, ráº¥t cá»¥ thá»ƒ.**
        // đŸ”´đŸ”´đŸ”´ **`VAT/100` KHĂ”NG CĂ“ BIáº¾N THá»‚ AN TOĂ€N á» HĂ€M NĂ€Y**: `(1 + sisodro.VAT/100)` vĂ  `(1 + sisod.VAT/100)`
        //   xuáº¥t hiá»‡n **bá»‘n** láº§n, **khĂ´ng** chá»— nĂ o dĂ¹ng `* 0.01`. â‡’ Náº¿u `VAT` lĂ  **sá»‘ nguyĂªn** thĂ¬ má»i biá»ƒu thá»©c Ä‘á»u
        //   nhĂ¢n `(1 + 0)` â‡’ **toĂ n bá»™ tiá»n xuáº¥t kho gá»­i sang Veloca THIáº¾U VAT**. ÄĂ¢y lĂ  **báº±ng chá»©ng thá»© hai** cho ná»£
        //   #673 (báº±ng chá»©ng thá»© nháº¥t á»Ÿ #705, nÆ¡i hai quy Æ°á»›c Ä‘á»©ng cáº¡nh nhau trong cĂ¹ng má»™t cĂ¢u).
        // đŸ”´đŸ”´đŸ”´ **`select top 1` KHĂ”NG CĂ“ `ORDER BY` â€” HAI CHá»–** (luáº­t #415): Ä‘Æ¡n giĂ¡ `UPOut` vĂ  Ä‘Æ¡n vá»‹ tĂ­nh
        //   `UnitCode` cá»§a má»—i (phiáº¿u, phá»¥ tĂ¹ng) láº¥y **má»™t dĂ²ng báº¥t ká»³** trong nhĂ³m. Náº¿u cĂ¹ng má»™t phá»¥ tĂ¹ng cĂ³ nhiá»u
        //   dĂ²ng khĂ¡c Ä‘Æ¡n giĂ¡ â‡’ **Ä‘Æ¡n giĂ¡ gá»­i Ä‘i lĂ  ngáº«u nhiĂªn**. Port sáº¯p xĂ¡c Ä‘á»‹nh rá»“i má»›i cáº¯t + cá» `sourceHasNoOrderBy`.
        // đŸ”´đŸ”´đŸ”´ **HAI CHIá»€U TĂCH Há»¢P DĂ™NG HAI Bá»˜ Tá»ª Vá»°NG KHĂ”NG GIAO NHAU** â€” ná»‘i tháº³ng vá»›i #701:
        //   Â· Chiá»u **RA** (Ä‘Ă¢y): `CustomerType` chá»‰ phĂ¡t ra `'CANHAN'` / `'TOCHUC'`.
        //   Â· Chiá»u **VĂ€O** (#701 `OSVeloca_Ser_Customer_Save`): chá»‰ nhĂ¡nh `'KHACHLE'` cĂ²n sá»‘ng; hai nhĂ¡nh
        //     `'CANHAN'` vĂ  `'TOCHUC'` **bá»‹ comment trá»n**.
        //   â‡’ GiĂ¡ trá»‹ hĂ m nĂ y **gá»­i Ä‘i** chĂ­nh lĂ  giĂ¡ trá»‹ hĂ m kia **khĂ´ng dá»‹ch Ä‘Æ°á»£c**. **Round-trip vá»¡.**
        // đŸ”´đŸ”´ **`case` SINH MĂƒ THUáº¾ KHĂ”NG CĂ“ `else`**: `when smp.VAT = 0 then 'VAT0' when 8 'VAT8' when 10 'VAT10'`
        //   â‡’ thuáº¿ suáº¥t khĂ¡c (5%â€¦) â‡’ `VATRateCode` **NULL** â‡’ Veloca **khĂ´ng biáº¿t** thuáº¿ suáº¥t (há» #656/#663/#698).
        // đŸ”´đŸ”´ **Sá» ÄIá»†N THOáº I LIĂN Há»† Bá» XOĂ CĂ“ CHá»¦ Ă**: `case when scus.ContMobile = scus.Mobile then '' else â€¦`
        //   (`-- 20240203. â€¦ VĂ¬ luáº­t check trĂ¹ng sdt á»Ÿ CustomerCenter`) â‡’ **máº¥t dá»¯ liá»‡u** Ä‘á»ƒ lĂ¡ch rĂ ng buá»™c há»‡ Ä‘Ă­ch.
        // đŸ”´đŸ”´ **`(ro.ROID is not null or ro.ROID <> '')` â€” DĂ™NG `or` á» CHá»– ÄĂNG Láº¼ LĂ€ `and`**: khi `ROID` NULL thĂ¬ váº¿
        //   hai lĂ  UNKNOWN nĂªn biá»ƒu thá»©c váº«n ra false â‡’ **tĂ¬nh cá» Ä‘Ăºng**, nhÆ°ng váº¿ hai **hoĂ n toĂ n thá»«a** vĂ  che Ă½ Ä‘á»‹nh.
        // đŸ”´ **`Round(â€¦, 0)` TRĂN TIá»€N** ba chá»— (`TotalValOut`, `TotalValOutAfterDesc`, `UPOut`) â€” `-- 20240605.
        //   HuongTTT: Tiá»n thĂ¬ lĂ m trĂ²n nguyĂªn`. LĂ  **quyáº¿t Ä‘á»‹nh nghiá»‡p vá»¥ cĂ³ ghi lĂ½ do**, khĂ´ng pháº£i sÆ¡ suáº¥t (#408).
        // đŸ”´ **CHĂNH TĂC GIáº¢ KHĂ”NG BIáº¾T VĂŒ SAO**: `-- 20240404. Them distinct boi vi khong ro nguyen nhan tai sao 1 PX
        //   lai dk gan voi nhieu lenh xuat` â‡’ `distinct` **che triá»‡u chá»©ng** cá»§a má»™t quan há»‡ 1-n ngoĂ i dá»± kiáº¿n.
        // đŸ“Œ Mini chÆ°a mĂ´ hĂ¬nh hoĂ¡ `Ser_Inv_StockOutOrder(StockOut)`, `Ser_Mst_Location`, `Ser_Mst_Part.PartID` â‡’ port
        //   **báº£ng InvF_InventoryOut + OutCover + OutDtl** theo dá»¯ liá»‡u Mini cĂ³, ghi ná»£ pháº§n cĂ²n láº¡i.
        app.MapGet("/api/osveloca/stockouts/{stockOutNo}/detail", async (string stockOutNo, AppDbContext db, ITenantContext t) =>
        {
            var no = (stockOutNo ?? "").Trim();
            var so = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == no);
            if (so is null) return Results.Ok(new { found = false, reason = "STOCKOUT_NOT_FOUND", stockOutNo = no });
            if (!(so.FlagSyncVeloca == null || so.FlagSyncVeloca == "0"))
                return Results.Ok(new { found = false, reason = "ALREADY_SYNCED", stockOutNo = no, so.FlagSyncVeloca, so.SyncVelocaDTime });

            // Báº£ng tra mĂ£ kho GĂ• Cá»¨NG cá»§a nguá»“n â€” chĂ©p NGUYĂN VÄ‚N cáº£ nÄƒm mĂ£ Ä‘áº¡i lĂ½ vĂ  giĂ¡ trá»‹ máº·c Ä‘á»‹nh.
            static string InvOf(string? dealer) => dealer switch
            {
                "VN029" => "PTDL",      // ÄĂ´ng ÄĂ´
                "VN068" => "PTDL",      // ÄĂ´ng Anh
                "V3601" => "KHOTONG",   // Lam Kinh
                "VN012" => "PTHD",      // Háº£i PhĂ²ng
                "VN063" => "PTDL",      // Ninh BĂ¬nh
                _ => "PTDL",            // đŸ”´ Ä‘áº¡i lĂ½ Má»I rÆ¡i vĂ o Ä‘Ă¢y â‡’ gĂ¡n SAI kho
            };
            var invCode = InvOf(so.DealerCode);
            var dealerIsInHardcodedList = so.DealerCode is "VN029" or "VN068" or "V3601" or "VN012" or "VN063";

            var lines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && l.StockOutId == so.Id).AsNoTracking().ToListAsync();
            var cus = await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CusCode == so.CusID);

            // Nguá»“n: (Factor*Price)*(1+VAT/100) náº¿u cĂ³ dĂ²ng RO, ngÆ°á»£c láº¡i Price*(1+VAT/100).
            decimal AfterVat(PartStockOutLine l)
            {
                var unit = l.RoPrice is not null && l.RoFactor is not null ? l.RoFactor!.Value * l.RoPrice!.Value : (l.Price ?? 0m);
                return unit * (1 + (l.VAT) * 0.01m);        // Mini: Vat lĂ  decimal â‡’ khĂ´ng dĂ­nh chia nguyĂªn
            }
            var totalAfterVat = lines.Sum(l => Math.Round(l.Quantity, 2, MidpointRounding.AwayFromZero) * AfterVat(l));

            // Table4 â€” gá»™p theo phá»¥ tĂ¹ng. Nguá»“n láº¥y Ä‘Æ¡n giĂ¡ báº±ng `select top 1` KHĂ”NG ORDER BY.
            var cover = lines.GroupBy(l => l.PartCode).Select(g => new
            {
                IF_InvOutNo = so.StockOutNo, ProductCodeRoot = g.Key,
                Qty = Math.Round(g.Sum(l => l.Quantity), 2, MidpointRounding.AwayFromZero),
                // Port: Sáº®P XĂC Äá»NH rá»“i má»›i láº¥y dĂ²ng Ä‘áº§u (nguá»“n khĂ´ng cĂ³ ORDER BY).
                UPOut = Math.Round(g.OrderBy(l => l.Id).Select(AfterVat).First(), 0, MidpointRounding.AwayFromZero),
                UPOutDesc = 0,
                ValOutAfterDesc = Math.Round(g.Sum(l => Math.Round(l.Quantity, 2, MidpointRounding.AwayFromZero) * AfterVat(l)), 0, MidpointRounding.AwayFromZero),
                UnitCode = g.OrderBy(l => l.Id).Select(l => l.UnitCode).First(),
                UPInv = 0,
                // Äo Ä‘Ăºng chá»— `top 1` khĂ´ng xĂ¡c Ä‘á»‹nh: nhĂ³m cĂ³ nhiá»u hÆ¡n má»™t Ä‘Æ¡n giĂ¡ phĂ¢n biá»‡t.
                upOutAmbiguous = g.Select(AfterVat).Distinct().Count() > 1,
                unitCodeAmbiguous = g.Select(l => l.UnitCode).Distinct().Count() > 1,
            }).OrderBy(x => x.ProductCodeRoot).ToList();

            var dtl = lines.Select(l => new
            {
                IF_InvOutNo = so.StockOutNo, InvCodeOutActual = l.Location,
                ProductCodeRoot = l.PartCode, ProductCode = l.PartCode,
                Qty = Math.Round(l.Quantity, 2, MidpointRounding.AwayFromZero), l.UnitCode, Remark = (string?)null,
            }).ToList();

            string? Utc(DateTime? d) => d?.AddHours(-7).ToString("yyyy-MM-dd HH:mm:ss");   // nhÆ° #706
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
                warehouseCodeHardcodedByDealerCode = "MA KHO GO CUNG THEO MA DAI LY â€” LAP LAI SAU LAN: case when siso.DealerCode = VN029 then PTDL â€¦ when V3601 then KHOTONG â€¦ else PTDL end, chep lai o InvCode, InvBUCode, InvBUPattern, InvName, InvCodeParent, InvCodeOut. DAI LY MOI => roi vao else PTDL => GAN SAI KHO, im lang. Va ngay tren do doan DUNG (doc Ser_Inv_Stock that) BI COMMENT TRON voi ly do ghi ro: -- 20240401. HuongTTT: Code nay la dung nhung â€¦ hien phan tao PX dang de ma kho la null nen rem lai => NO KY THUAT CO CHU Y, CO HAN",
                elseBranchLosesLocationCodeAndPercent = "NHANH else THIEU HAN MA VI TRI VA THIEU %: trong case sinh InvBUCode/InvBUPattern cua nhanh union (vi tri kho), CA NAM when deu noi sml.LocationCode, rieng else chi ra Concat(I., PTDL) â€” MAT phan .LocationCode va (o InvBUPattern) MAT ca ky tu %. => dai ly ngoai danh sach => ma BU va MAU TIM KIEM deu sai hinh dang. BUG THAT, rat cu the",
                vatDividedBy100WithNoSafeVariantHere = "VAT/100 KHONG CO BIEN THE AN TOAN O HAM NAY: (1 + sisodro.VAT/100) va (1 + sisod.VAT/100) xuat hien BON lan, KHONG cho nao dung * 0.01 => neu VAT la SO NGUYEN thi moi bieu thuc deu nhan (1 + 0) => TOAN BO TIEN XUAT KHO GUI SANG VELOCA THIEU VAT. Bang chung THU HAI cho no #673 (bang chung thu nhat o #705 noi hai quy uoc dung canh nhau trong cung mot cau)",
                selectTop1WithoutOrderByTwice = "select top 1 KHONG CO ORDER BY â€” HAI CHO (luat #415): don gia UPOut va don vi tinh UnitCode cua moi (phieu, phu tung) lay MOT DONG BAT KY trong nhom. Neu cung mot phu tung co nhieu dong khac don gia => DON GIA GUI DI LA NGAU NHIEN. Port sap xac dinh roi moi cat; da dem nhom nhap nhang bang ambiguousUnitPriceGroups / ambiguousUnitCodeGroups",
                twoDirectionsUseDisjointVocabularies = "HAI CHIEU TICH HOP DUNG HAI BO TU VUNG KHONG GIAO NHAU â€” noi thang voi #701: chieu RA (day) CustomerType chi phat ra CANHAN / TOCHUC; chieu VAO (#701 OSVeloca_Ser_Customer_Save) chi nhanh KHACHLE con song, hai nhanh CANHAN va TOCHUC BI COMMENT TRON => gia tri ham nay GUI DI chinh la gia tri ham kia KHONG DICH DUOC. ROUND-TRIP VO",
                vatRateCaseHasNoElse = "case SINH MA THUE KHONG CO else: when smp.VAT = 0 then VAT0 when 8 VAT8 when 10 VAT10 => thue suat khac (5%â€¦) => VATRateCode NULL => Veloca KHONG BIET thue suat (ho #656/#663/#698)",
                contactPhoneDeletedOnPurpose = "SO DIEN THOAI LIEN HE BI XOA CO CHU Y: case when scus.ContMobile = scus.Mobile then '' else â€¦ (-- 20240203. â€¦ Vi luat check trung sdt o CustomerCenter) => MAT DU LIEU de lach rang buoc he dich",
                orUsedWhereAndWasMeant = "(ro.ROID is not null or ro.ROID <> '') â€” DUNG or O CHO DANG LE LA and: khi ROID NULL thi ve hai la UNKNOWN nen bieu thuc van ra false => TINH CO DUNG, nhung ve hai HOAN TOAN THUA va che y dinh",
                roundToWholeMoneyIsDocumentedDecision = "Round(â€¦, 0) TREN TIEN ba cho (TotalValOut, TotalValOutAfterDesc, UPOut) â€” -- 20240605. HuongTTT: Tien thi lam tron nguyen. La QUYET DINH NGHIEP VU CO GHI LY DO, khong phai so suat (#408)",
                authorDidNotKnowWhyDistinctWasNeeded = "CHINH TAC GIA KHONG BIET VI SAO: -- 20240404. Them distinct boi vi khong ro nguyen nhan tai sao 1 PX lai dk gan voi nhieu lenh xuat => distinct CHE TRIEU CHUNG cua mot quan he 1-n ngoai du kien",
                miniModelGap = "Mini chua mo hinh hoa Ser_Inv_StockOutOrder(StockOut), Ser_Mst_Location, Ser_Mst_Part.PartID => port bang InvF_InventoryOut + OutCover + OutDtl theo du lieu Mini co; ba bang master (Mst_Inventory/Mst_Product/Mst_Customer) ghi NO",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #707 VELOCA: DANH SĂCH PHIáº¾U NHáº¬P KHO =====
        // `OSVeloca_Ser_Inv_StockIn_Get` (`BizCarSv.Inventory.StockIn.cs:8517-8689`, md5 `2d8cfe9a` â€” **KHá»P mĂ¡y 150,
        // cĂ¹ng offset**). â†’ `GET /api/osveloca/stockins`. CĂ¹ng há» Veloca vá»›i #704/#705/#706 nhÆ°ng phĂ­a **kho phá»¥ tĂ¹ng**;
        // anh em Ä‘Ă¡nh cá» Ä‘Ă£ port á»Ÿ #304/#305 (`â€¦_UpdFlagSyncVeloca`).
        //
        // đŸ”´đŸ”´ **`left join Ser_Mst_Supplier` CHáº¾T CĂ“ ÄIá»€U KIá»†N** (luáº­t #414, cĂ¢u há»i 3 â€” WHERE cĂ³ Ä‘iá»u kiá»‡n trĂªn báº£ng
        //   LEFT): `and ( '' = @strSupplierCode or **sms.SupplierCode** = @strSupplierCode)`. VĂ¬ Ä‘iá»u kiá»‡n Ä‘Æ°á»£c bá»c
        //   trong `'' = @x or â€¦` nĂªn `left join` **sá»‘ng khi khĂ´ng lá»c NCC** vĂ  **cháº¿t khi cĂ³ lá»c**.
        //   â‡’ Há»‡ quáº£ nghiá»‡p vá»¥: phiáº¿u nháº­p **khĂ´ng gáº¯n nhĂ  cung cáº¥p** **khĂ´ng thá»ƒ tĂ¬m ra** báº±ng bá»™ lá»c NCC â€” ká»ƒ cáº£ khi
        //     ngÆ°á»i dĂ¹ng muá»‘n tĂ¬m "phiáº¿u chÆ°a cĂ³ NCC". Äáº¿m vĂ  tráº£ `stockInsWithoutSupplier`.
        //   đŸ“Œ ÄĂ¢y lĂ  **dáº¡ng thá»© ba** cá»§a báº«y `left join` trong sá»•: #410 (cháº¿t háº³n) Â· #700/#513 (cĂ²n sá»‘ng) Â· Ä‘Ă¢y
        //     (**sá»‘ng/cháº¿t tuá»³ tham sá»‘ ngÆ°á»i dĂ¹ng truyá»n**).
        // đŸ”´đŸ”´ **Lá»ŒC LOáº I NHáº¬P KHO ÄĂƒ Bá» Gá» , CĂ“ GHI LĂ DO**:
        //     `--and sisi.StockInType = '1' -- â€¦ -- 20240203. HuongTTT: Chá»‹ ÄĂ´ng khĂ´ng quan tĂ¢m Ä‘áº¿n Loáº¡i nháº­p kho ná»¯a.`
        //   â‡’ Port **dĂ²ng ACTIVE**: **khĂ´ng** lá»c loáº¡i nháº­p. Cá»™t `StockInType` váº«n Ä‘Æ°á»£c **tráº£ ra**, chá»‰ thĂ´i lá»c.
        // đŸ”´ **TRáº NG THĂI GĂ• Cá»¨NG Má»˜T MĂƒ**: `and sisi.Status = '3'` (chĂº thĂ­ch: "Káº¿t thĂºc"). KhĂ¡c #705 nÆ¡i lá»c báº±ng
        //   `not in` (káº¿t náº¡p mĂ£ má»›i) â€” á»Ÿ Ä‘Ă¢y `= '3'` **loáº¡i** má»i mĂ£ khĂ¡c, ká»ƒ cáº£ mĂ£ má»›i. Cáº·p Ä‘á»‘i láº­p thá»© hai.
        // âª **Ă‚M TĂNH â€” DANH SĂCH THAM Sá» Bá» COMMENT LĂ€ VĂ” Háº I**: cuá»‘i `StringUtils.Replace(...)` cĂ³ **báº£y** dĂ²ng
        //   `//, "@strStockInDateFrom", â€¦` bá»‹ comment. Thoáº¡t nhĂ¬n giá»‘ng lá»—i "SQL dĂ¹ng `@x` mĂ  khĂ´ng truyá»n", nhÆ°ng Ä‘á»c
        //   `#region // Get Data` thĂ¬ **cáº£ tĂ¡m** tham sá»‘ **Ä‘á»u Ä‘Æ°á»£c truyá»n** á»Ÿ `_dbDealer.ExecQuery(...)` â‡’ khá»‘i comment
        //   chá»‰ lĂ  **tĂ n dÆ°**. đŸ“Œ Chi tiáº¿t Ä‘áº¯t: **báº£y** dĂ²ng comment nhÆ°ng **tĂ¡m** tham sá»‘ tháº­t â€” `@strUserCode` lĂ  cĂ¡i
        //     Ä‘Æ°á»£c **thĂªm sau**, nĂªn khĂ´ng cĂ³ máº·t trong khá»‘i tĂ n dÆ°. Dáº¥u váº¿t niĂªn Ä‘áº¡i, khĂ´ng pháº£i lá»—i.
        // âª **Ă‚M TĂNH â€” khĂ´ng cĂ³ `#region // Check`** vĂ¬ lĂ  hĂ m chá»‰ Ä‘á»c; Ä‘Ă£ má»Ÿ vĂ  liá»‡t kĂª region Ä‘á»ƒ xĂ¡c nháº­n (#403).
        // đŸ”´ **Máº¤T TRá»ŒN NGĂ€Y CUá»I** (#415) trĂªn `StockInDate` **vĂ ** `SyncVelocaDTime` (cá»™t nĂ y cĂ³ pháº§n giá»).
        // Â§12 GAP Ä‘Ă£ vĂ¡: `SerMstSupplier` **thiáº¿u `SupplierID`** â€” nguá»“n ná»‘i `sisi.SupplierID = sms.SupplierID` chá»©
        //   **khĂ´ng** ná»‘i báº±ng `SupplierCode` â‡’ thĂªm Ä‘á»§ bá»‘n chá»— Ä‘á»ƒ ná»‘i Ä‘Ăºng khoĂ¡ cá»§a nguá»“n.
        app.MapGet("/api/osveloca/stockins", async (AppDbContext db, ITenantContext t,
            DateTime? stockInDateFrom, DateTime? stockInDateTo, string? stockInNo, string? supplierCode,
            DateTime? syncVelocaDTimeFrom, DateTime? syncVelocaDTimeTo, string? flagSyncVeloca, string? userCode) =>
        {
            var qy = db.PartStockIns.Where(x => x.OrgId == t.OrgId && x.Status == "3");   // nguá»“n gĂµ cá»©ng "3" = Káº¿t thĂºc
            if (stockInDateFrom is not null) qy = qy.Where(x => x.StockInDate >= stockInDateFrom!.Value);
            if (stockInDateTo is not null) qy = qy.Where(x => x.StockInDate <= stockInDateTo!.Value);   // 1:1, máº¥t ngĂ y cuá»‘i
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

            // Nguá»“n lá»c NCC trong WHERE trĂªn báº£ng LEFT â‡’ left join CHáº¾T khi cĂ³ lá»c: phiáº¿u khĂ´ng cĂ³ NCC bá»‹ loáº¡i.
            var stockInsWithoutSupplier = heads.Count(h => Sup(h.SupplierID) is null);
            var filtered = heads;
            if (!string.IsNullOrWhiteSpace(supplierCode))
                filtered = heads.Where(h => Sup(h.SupplierID)?.SupplierCode == supplierCode!.Trim()).ToList();

            var items = filtered.Select(h => new
            {
                h.StockInID, h.StockInNo, h.StockInDate,
                SupplierCode = Sup(h.SupplierID)?.SupplierCode, SupplierName = Sup(h.SupplierID)?.SupplierName,
                h.OrderPartNo,
                StockNo = h.WarehouseCode,          // nguá»“n `sisi.StockNo` â‡’ Mini `WarehouseCode`
                h.StockInType,                      // váº«n TRáº¢ RA dĂ¹ bá»™ lá»c theo cá»™t nĂ y Ä‘Ă£ bá»‹ gá»¡ (20240203)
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
                leftJoinSupplierDiesOnlyWhenFilterSupplied = "left join Ser_Mst_Supplier CHET CO DIEU KIEN (luat #414 cau hoi 3 â€” WHERE co dieu kien tren bang LEFT): and ('' = @strSupplierCode or sms.SupplierCode = @strSupplierCode). Vi dieu kien duoc boc trong '' = @x or â€¦ nen left join SONG khi khong loc NCC va CHET khi co loc => phieu nhap KHONG gan nha cung cap KHONG THE TIM RA bang bo loc NCC, ke ca khi nguoi dung muon tim phieu chua co NCC. Day la DANG THU BA cua bay left join trong so: #410 (chet han), #700/#513 (con song), day (SONG/CHET TUY THAM SO NGUOI DUNG TRUYEN)",
                stockInTypeFilterWasRemovedWithReason = "LOC LOAI NHAP KHO DA BI GO, CO GHI LY DO: --and sisi.StockInType = 1 -- 20240203. HuongTTT: Chi Dong khong quan tam den Loai nhap kho nua. Port dong ACTIVE: KHONG loc loai nhap. Cot StockInType van duoc TRA RA, chi thoi loc",
                statusHardcodedToSingleCode = "TRANG THAI GO CUNG MOT MA: and sisi.Status = 3 (chu thich: Ket thuc). Khac #705 noi loc bang not in (ket nap ma moi) â€” o day = 3 LOAI moi ma khac, ke ca ma moi. Cap doi lap thu hai trong so",
                negativeCommentedParamListIsHarmless = "AM TINH: cuoi StringUtils.Replace(...) co BAY dong //, @strStockInDateFrom, â€¦ bi comment. Thoat nhin giong loi SQL dung @x ma khong truyen, nhung doc #region // Get Data thi CA TAM tham so DEU DUOC TRUYEN o _dbDealer.ExecQuery(...) => khoi comment chi la TAN DU. Chi tiet dat: BAY dong comment nhung TAM tham so that â€” @strUserCode la cai duoc THEM SAU nen khong co mat trong khoi tan du. Dau vet nien dai, khong phai loi",
                negativeNoCheckRegionBecauseReadOnly = "AM TINH: khong co #region // Check vi la ham chi doc; da mo va liet ke region de xac nhan (#403)",
                endDateInclusiveLosesLastDay = "MAT TRON NGAY CUOI (#415) tren StockInDate VA SyncVelocaDTime (cot nay co phan gio). Da do bang lostByEndDateInclusive",
                gapSupplierIdWasMissing = "Â§12 GAP da va: SerMstSupplier THIEU SupplierID â€” nguon noi sisi.SupplierID = sms.SupplierID chu KHONG noi bang SupplierCode => them du bon cho de noi dung khoa cua nguon",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #706 VELOCA: CHI TIáº¾T Má»˜T Lá»†NH Sá»¬A CHá»®A CHÆ¯A HOĂ€N Táº¤T =====
        // `OSVeloca_Ser_RO_Incomplete_GetByROID` (laptop `ZTemp.cs:17504-18804` md5 `915f8fdf` /
        // mĂ¡y 150 `:17505-18806` md5 `7a1ff20c`). WS `WSCarSv.asmx.cs:12410`.
        // â†’ `GET /api/osveloca/repairorders/{roId}/incomplete-detail`. Anh em chi tiáº¿t cá»§a #705.
        //
        // **DIFF HAI HĂ€M ANH EM TRÆ¯á»C** (luáº­t #414) â€” chuáº©n hoĂ¡ rá»“i `diff`: 348 dĂ²ng vs **1250** dĂ²ng. Báº£n `ByROID`
        // **khĂ´ng pháº£i** báº£n `Get` thu háº¹p: nĂ³ tráº£ **`21 báº£ng** (master hiá»‡u xe/model/khoang/ká»¹ thuáº­t viĂªn/xe/khĂ¡ch/
        // phá»¥ tĂ¹ng/báº£o hiá»ƒm/chiáº¿n dá»‹ch â€¦) chá»© khĂ´ng chá»‰ má»™t danh sĂ¡ch.
        //
        // đŸ”´đŸ”´đŸ”´ **Báº¢N CHI TIáº¾T Tá»ª CHá»I CHĂNH Lá»†NH Vá»ªA ÄÆ¯á»¢C ÄĂNH Dáº¤U**:
        //     `and (t.SyncVelocaFlag is null or t.SyncVelocaFlag = '0')`
        //     `-- 20240401. HuongTTT: Chá»‰ cho get thĂ´ng tin nhá»¯ng RO chÆ°a Ä‘á»“ng bá»™`
        //   GhĂ©p ba mĂ n láº¡i thĂ nh **má»™t vĂ²ng Ä‘á»i**: #705 liá»‡t kĂª â†’ #706 láº¥y chi tiáº¿t â†’ #704 Ä‘Ă¡nh cá» `= '1'`.
        //   Sau bÆ°á»›c #704, gá»i láº¡i #706 vá»›i **cĂ¹ng `ROID`** â‡’ **tráº£ Rá»–NG, khĂ´ng lá»—i**. ÄĂºng Ă½ (chá»‘ng láº¥y hai láº§n),
        //   nhÆ°ng bĂªn gá»i **khĂ´ng phĂ¢n biá»‡t Ä‘Æ°á»£c** "khĂ´ng tá»“n táº¡i" vá»›i "Ä‘Ă£ láº¥y rá»“i" â‡’ port tráº£ cá» tĂ¡ch báº¡ch hai ca.
        // đŸ”´đŸ”´đŸ”´ **QUY Äá»”I UTC Báº°NG Háº°NG Sá» 7 GIá»œ**: `CONVERT(varchar, DateAdd(hh, **-7**, sr.CreatedDate), 20)` â€”
        //   láº·p láº¡i **chĂ­n** láº§n cho chĂ­n má»‘c. KhĂ´ng dĂ¹ng mĂºi giá» há»‡ thá»‘ng; Ä‘á»•i mĂºi giá» mĂ¡y chá»§ lĂ  **sai toĂ n bá»™**.
        //   đŸ”´ **VĂ€ Má»˜T Cá»˜T MANG TĂN `â€¦UTC` MĂ€ KHĂ”NG Äá»”I MĂI GIá»œ**: `, sr.ReminderMaintanceDate **ReminderMaintanceDateUTC**`
        //     â€” **thiáº¿u** `DateAdd(hh, -7, â€¦)`. LĂ  cá»™t **duy nháº¥t** trong nhĂ³m bá»‹ bá» sĂ³t â‡’ Veloca nháº­n ngĂ y nháº¯c báº£o
        //     dÆ°á»¡ng **lá»‡ch 7 giá»** so vá»›i má»i má»‘c khĂ¡c. **Bug tháº­t, khĂ´ng pháº£i quy Æ°á»›c.**
        // đŸ”´đŸ”´đŸ”´ **Bá»N Cá»˜T TRáº NG THĂI LĂ€ Háº°NG CHUá»–I, KHĂ”NG Láº¤Y Tá»ª Dá»® LIá»†U**: `'PENDING' ROStatus` Â·
        //   `'NONE' RepairStatus` Â· `'PENDING' ROStatusService` Â· `'PENDING' ROStatusPart` â‡’ **má»i** lá»‡nh gá»­i sang
        //   Veloca Ä‘á»u mang cĂ¹ng má»™t tráº¡ng thĂ¡i. Cá»™t `Status` tháº­t cá»§a `Ser_RO` **khĂ´ng** Ä‘Æ°á»£c gá»­i.
        // đŸ”´đŸ”´ **CHá»T Láº I CĂ‚U Há»I Bá» NGá» á» #705 â€” BĂ DANH ÄIá»‚M CHĂ‰O NHAU LĂ€ CĂ“ CHá»¦ Ă**: hĂ m nĂ y láº·p láº¡i **Ä‘Ăºng cĂ¹ng
        //   má»™t cáº·p** `sr.PointTotal **PointRankTotal**` vĂ  `sr.PointRankTotalInv **PointTotal**`. Hai hĂ m Ä‘á»™c láº­p,
        //   cĂ¹ng má»™t hoĂ¡n vá»‹ â‡’ Ä‘Ă¢y lĂ  **quy Æ°á»›c Ä‘áº·t tĂªn phĂ­a Veloca**, khĂ´ng pháº£i lá»—i gĂµ. #705 Ä‘á»ƒ ngá», nay **Ä‘Ă³ng láº¡i**.
        // đŸ”´đŸ”´ **`ValVourcher` â€” Háº°NG `0` VĂ€ SAI CHĂNH Táº¢**: `, 0 ValVourcher` (Ä‘Ăºng pháº£i lĂ  `Voucher`). Giá»¯ **nguyĂªn
        //   vÄƒn** theo luáº­t Háº°NG â‰  GIĂ TRá»; sá»­a chĂ­nh táº£ lĂ  lĂ m há»ng khá»›p dá»¯ liá»‡u phĂ­a nháº­n.
        // đŸ”´đŸ”´ **HAI Tá»”NG Lá»†CH NHAU ÄĂNG Báº°NG `AmountDiscountOther`**: dĂ²ng cÅ© trá»« `AmountDiscountOther` **Ä‘Ă£ bá»‹ comment**,
        //   dĂ²ng active `TotalValAfterVATRO` **khĂ´ng trá»«** (`-- 20240124`), trong khi `TotalValEnd` **váº«n trá»«**.
        //   â‡’ `TotalValAfterVATRO - TotalValEnd = AmountDiscountOther + AmountFromMC`. Port giá»¯ Ä‘Ăºng cáº£ hai cĂ´ng thá»©c.
        // đŸ”´ **CHĂNH TĂC GIáº¢ ÄĂNH Dáº¤U CĂ”NG THá»¨C CÅ¨ LĂ€ SAI**: `-- 20231209. HuongTTT: Sai` trĂªn dĂ²ng `TotalValCusPmt` cÅ©;
        //   dĂ²ng active dĂ¹ng `RepairAmountAfterVAT - TotalCusDebitAmount`. Port dĂ²ng **ACTIVE**.
        // đŸ”´ **`CustomerCode` Æ¯U TIĂN MĂƒ KHĂCH BĂN SALES**: `case when sc.SalesCusID <> '' then sc.SalesCusID else
        //   CONVERT(varchar, sr.CusID) end` (`-- 20240401`) â‡’ **má»™t khĂ¡ch cĂ³ hai mĂ£**, Veloca láº¥y mĂ£ Sales náº¿u cĂ³.
        // đŸ”´ **`ReminderMaintanceKm = ''`** â€” láº¡i so cá»™t Sá» vá»›i chuá»—i rá»—ng (Ä‘Ăºng há» Ä‘Ă£ ghi á»Ÿ #705).
        // đŸ”´ **`'HTV' BHInvoiceCTMCode`** â€” Ä‘Æ¡n vá»‹ báº£o hĂ nh **gĂµ cá»©ng** (`-- 20240220`).
        // âª **Ă‚M TĂNH â€” BÆ¯á»C 3B: thay Ä‘á»•i 20260323 ÄÆ¯á»¢C ĂP CHO Cáº¢ HAI ANH EM**: mĂ¡y 150 bá» `'PAID'` khá»i `not in` á»Ÿ
        //   **cáº£** `Incomplete_Get` (#705) **láº«n** hĂ m nĂ y â‡’ **khĂ´ng** cĂ³ cáº£nh "danh sĂ¡ch tráº£ lá»‡nh PAID nhÆ°ng chi tiáº¿t
        //   tá»« chá»‘i". Laptop cÅ© á»Ÿ **cáº£ hai**. Port theo **báº£n 150**.
        // đŸ“Œ Mini **chÆ°a mĂ´ hĂ¬nh hoĂ¡** `19 báº£ng master mĂ  nguá»“n tráº£ kĂ¨m (khoang sá»­a chá»¯a, chiáº¿n dá»‹ch, há»£p Ä‘á»“ng báº£o hiá»ƒm,
        //   `Map_CustomerAndCar`, `Ser_ROPrdServiceType` â€¦) â‡’ port **báº£ng RO chi tiáº¿t (Table 8)** vĂ  ghi ná»£ pháº§n cĂ²n láº¡i.
        app.MapGet("/api/osveloca/repairorders/{roId}/incomplete-detail", async (string roId, AppDbContext db, ITenantContext t) =>
        {
            var id = (roId ?? "").Trim();      // nguá»“n: StandardizeParam(strROID) â€” báº£n #705 KHĂ”NG chuáº©n hoĂ¡ tham sá»‘ nĂ o
            // #1218 SUA BUG THAT: cung ho #1213/#1215/#1216/#1217 â€” RepairOrder.Status luu chuoi tieng Anh,
            // khong phai ma nguon tho (excludedStatusOldLaptop giu nguyen ma tho vi CHI dung de doi chieu/hien thi).
            string[] excludedStatus = { "Created", "Rejected", "NotResponding", "Finished" };            // báº£n 150 (20260323), Ä‘Ă£ bá» PAID
            string[] excludedStatusOldLaptop = { "CRE", "REJ", "NORE", "PAID", "FNS" };

            var anyRo = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == id);
            if (anyRo is null)
                return Results.Ok(new { found = false, reason = "RO_NOT_FOUND", roId = id, count = 0 });
            // Nguá»“n tráº£ Rá»–NG cho cáº£ ba ca dÆ°á»›i Ä‘Ă¢y; port TĂCH Báº CH Ä‘á»ƒ bĂªn gá»i phĂ¢n biá»‡t Ä‘Æ°á»£c.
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

            // Nguá»“n quy Ä‘á»•i UTC báº±ng Háº°NG -7 giá». Giá»¯ 1:1 vĂ  tráº£ kĂ¨m má»‘c Gá»C Ä‘á»ƒ Ä‘á»‘i chiáº¿u.
            string? Utc(DateTime? d) => d?.AddHours(-7).ToString("yyyy-MM-dd HH:mm:ss");

            var ro = new
            {
                RONoSys = anyRo.RONo, anyRo.RONo, anyRo.DealerCode,
                // 20240401: Æ°u tiĂªn mĂ£ khĂ¡ch bĂªn Sales, khĂ´ng cĂ³ thĂ¬ dĂ¹ng mĂ£ khĂ¡ch CarSv.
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
                // đŸ”´ nguá»“n KHĂ”NG trá»« 7 giá» á»Ÿ cá»™t nĂ y dĂ¹ tĂªn lĂ  â€¦UTC. Giá»¯ 1:1.
                ReminderMaintanceDateUTC = anyRo.ReminderMaintanceDate,
                ReminderMaintanceKm = decimal.TryParse(anyRo.ReminderMaintanceKm, out var rmk84) ? rmk84 : 0,
                anyRo.WorkDoneSoon, anyRo.TermsOfRepair,
                TotalValBeforeVATService = totalAmountSvc, TotalValVATService = totalVatSvc,
                TotalValAfterVATService = totalAfterSvc,
                TotalValBeforeVATPart = totalAmountPrt, TotalValVATPart = totalVatPrt,
                TotalValAfterVATPart = totalAfterPrt,
                TotalValBeforeVATRO = totalAmountSvc + totalAmountPrt,
                TotalValVATRO = totalVatSvc + totalVatPrt,
                // 20240124: báº£n ACTIVE KHĂ”NG trá»« AmountDiscountOtherâ€¦
                TotalValAfterVATRO = totalAfterSvc + totalAfterPrt,
                ValVourcher = 0,          // nguá»“n háº±ng 0, vĂ  SAI CHĂNH Táº¢ â€” giá»¯ nguyĂªn vÄƒn
                ValPmtFromCard = fromCard,
                // â€¦nhÆ°ng TotalValEnd thĂ¬ VáºªN trá»« â‡’ hai tá»•ng lá»‡ch Ä‘Ăºng báº±ng (giáº£m trá»« khĂ¡c + tiá»n tháº»).
                TotalValEnd = totalAfterSvc + totalAfterPrt - discountOther - fromCard,
                TotalValPmt = totalAfterSvc + totalAfterPrt,
                TotalValCusROAfterVAT = repairAfterVat + deductible - discountOther - fromCard,
                TotalValInsROAfterVAT = insAfterVat - deductible,
                TotalValWarrantyROAfterVAT = ByType("ROWARRANTY"), TotalValLocalROAfterVAT = ByType("LOCAL"),
                CreateDTimeUTC = Utc(anyRo.CreatedAt), CreateBy = anyRo.Creator,
                ROStatus = "PENDING", RepairStatus = "NONE",      // háº±ng chuá»—i cá»§a nguá»“n
                FlagRetry = anyRo.IsReRepair, FlagWashCar = anyRo.CarWashRequested?.ToString(),
                FlagGetOldPart = anyRo.UseSHPart?.ToString(),
                CusPmtDateUTC = Utc(anyRo.PaidCreatedDate), PaidDTimeUTC = Utc(anyRo.PaidCreatedDate),
                FinishDTimeUTC = Utc(anyRo.FinishedDate), RepairedDTimeUTC = Utc(anyRo.FinishedDate),
                CheckInDTimeUTC = Utc(anyRo.CheckInDate),
                RequestCustomer = anyRo.CusRequest, ValFeeInsurance = deductible,
                anyRo.MemberNo, PointUse = fromCard,
                // BĂ DANH CHĂ‰O â€” giá»‘ng há»‡t #705 â‡’ cĂ³ chá»§ Ă½.
                PointRankTotal = anyRo.PointTotal, PointTotal = anyRo.PointRankTotalInv,
                src_PointTotal = anyRo.PointTotal, src_PointRankTotalInv = anyRo.PointRankTotalInv,
                CardTypeUse = anyRo.CardTypeInv, ProductGrpCode = anyRo.ModelID,
                AmountDiscountOther = discountOther,
                BHInvoiceCTMCode = "HTV",     // gĂµ cá»©ng (20240220)
                // Má»‘c Gá»C (chÆ°a trá»« 7 giá») Ä‘á»ƒ bĂªn nháº­n Ä‘á»‘i chiáº¿u quy Ä‘á»•i.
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
                oneColumnNamedUtcIsNotConverted = "VA MOT COT MANG TEN â€¦UTC MA KHONG DOI MUI GIO: , sr.ReminderMaintanceDate ReminderMaintanceDateUTC â€” THIEU DateAdd(hh, -7, â€¦). La cot DUY NHAT trong nhom bi bo sot => Veloca nhan ngay nhac bao duong LECH 7 GIO so voi moi moc khac. BUG THAT, khong phai quy uoc",
                fourStatusColumnsAreStringLiterals = "BON COT TRANG THAI LA HANG CHUOI, KHONG LAY TU DU LIEU: PENDING ROStatus, NONE RepairStatus, PENDING ROStatusService, PENDING ROStatusPart => MOI lenh gui sang Veloca deu mang cung mot trang thai. Cot Status that cua Ser_RO KHONG duoc gui",
                pointAliasSwapIsIntentionalConfirmed = "CHOT LAI CAU HOI BO NGO O #705 â€” BI DANH DIEM CHEO NHAU LA CO CHU Y: ham nay lap lai DUNG CUNG MOT CAP sr.PointTotal PointRankTotal va sr.PointRankTotalInv PointTotal. Hai ham DOC LAP, cung mot hoan vi => day la QUY UOC DAT TEN PHIA VELOCA, khong phai loi go. #705 de ngo, nay DONG LAI",
                valVourcherIsZeroConstantAndMisspelt = "ValVourcher â€” HANG 0 VA SAI CHINH TA: , 0 ValVourcher (dung phai la Voucher). Giu NGUYEN VAN theo luat HANG KHAC GIA TRI; sua chinh ta la lam hong khop du lieu phia nhan",
                twoTotalsDifferByDiscountOther = "HAI TONG LECH NHAU DUNG BANG AmountDiscountOther: dong cu tru AmountDiscountOther DA BI COMMENT, dong active TotalValAfterVATRO KHONG tru (-- 20240124), trong khi TotalValEnd VAN tru => TotalValAfterVATRO - TotalValEnd = AmountDiscountOther + AmountFromMC. Port giu dung ca hai cong thuc",
                authorMarkedOldFormulaWrong = "CHINH TAC GIA DANH DAU CONG THUC CU LA SAI: -- 20231209. HuongTTT: Sai tren dong TotalValCusPmt cu; dong active dung RepairAmountAfterVAT - TotalCusDebitAmount. Port dong ACTIVE",
                customerCodePrefersSalesId = "CustomerCode UU TIEN MA KHACH BEN SALES: case when sc.SalesCusID <> '' then sc.SalesCusID else CONVERT(varchar, sr.CusID) end (-- 20240401) => MOT KHACH CO HAI MA, Veloca lay ma Sales neu co",
                reminderKmComparedToEmptyString = "ReminderMaintanceKm = '' â€” lai so cot SO voi chuoi rong (dung ho da ghi o #705)",
                bhInvoiceCtmCodeHardcoded = "HTV BHInvoiceCTMCode â€” don vi bao hanh GO CUNG (-- 20240220)",
                negative20260323AppliedToBothSiblings = "AM TINH â€” BUOC 3B: thay doi 20260323 DUOC AP CHO CA HAI ANH EM. May 150 bo PAID khoi not in o CA Incomplete_Get (#705) LAN ham nay => KHONG co canh danh sach tra lenh PAID nhung chi tiet tu choi. Laptop cu o CA HAI. Port theo ban 150. md5: laptop 915f8fdf (17504-18804) vs 150 7a1ff20c (17505-18806)",
                standardizeParamOnlyInThisSibling = "BAT DOI XUNG: ham nay goi TUtils.CUtils.StandardizeParam(strROID) con #705 KHONG chuan hoa BAT KY tham so nao trong bay tham so cua no",
                miniModelGap = "Mini CHUA MO HINH HOA `19 bang master ma nguon tra kem (khoang sua chua Ser_Cavity, chien dich Ser_Campaign, hop dong bao hiem, Map_CustomerAndCar, Ser_ROPrdServiceType, Ser_Mst_TradeMark/Model/Part, Ser_Engineer â€¦) => port bang RO CHI TIET (Table 8) va ghi NO phan con lai",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #705 VELOCA: DANH SĂCH Lá»†NH Sá»¬A CHá»®A CHÆ¯A HOĂ€N Táº¤T =====
        // `OSVeloca_Ser_RO_Incomplete_Get` (`BizCarSv.ZTemp.cs:17137-17503`, md5 `9074239a` â€” **KHá»P mĂ¡y 150, cĂ¹ng
        // offset**). WS `WSCarSv.asmx.cs:12315` â†’ `GET /api/osveloca/repairorders/incomplete`.
        // Chiá»u **RA** cho há»‡ Veloca (Ä‘á»‘i xá»©ng vá»›i #704 lĂ  chiá»u Ä‘Ă¡nh dáº¥u Ä‘Ă£ láº¥y).
        //
        // đŸ”´đŸ”´đŸ”´ **HAI Cá»˜T ÄIá»‚M Bá» Äáº¶T BĂ DANH CHĂ‰O NHAU**:
        //     `, sr.PointRankTotalInv **PointTotal**   -- Äiá»ƒm tĂ­ch tiĂªu dĂ¹ng`
        //     `, sr.PointTotal **PointRankTotal**      -- Äiá»ƒm tĂ­ch xĂ©t háº¡ng`
        //   Cá»™t `PointRankTotalInv` tráº£ ra dÆ°á»›i tĂªn `PointTotal`, vĂ  `PointTotal` tráº£ ra dÆ°á»›i tĂªn `PointRankTotal`.
        //   â‡’ BĂªn nháº­n (Veloca) Ä‘á»c `PointTotal` thĂ¬ thá»±c ra **Ä‘ang láº¥y `PointRankTotalInv`**. ChĂº thĂ­ch tiáº¿ng Viá»‡t Ä‘i
        //     kĂ¨m cho tháº¥y **cĂ³ chá»§ Ă½** (Ä‘á»•i tĂªn cho khá»›p phĂ­a Veloca), nhÆ°ng **khĂ´ng thá»ƒ xĂ¡c minh tá»« mĂ£** â‡’ port giá»¯
        //     **nguyĂªn vÄƒn cáº£ hai bĂ­ danh** vĂ  tráº£ **thĂªm** cá»™t gá»‘c kĂ¨m cá», Ä‘á»ƒ bĂªn nháº­n tá»± Ä‘á»‘i chiáº¿u. **KhĂ´ng káº¿t luáº­n.**
        // đŸ”´đŸ”´đŸ”´ **HAI QUY Æ¯á»C VAT TRONG CĂ™NG Má»˜T CĂ‚U** â€” báº±ng chá»©ng máº¡nh cho ná»£ #673:
        //     cá»™t `VAT`:            `(srs.Factor * srs.Price * srs.**VAT / 100**)`
        //     cá»™t `AmountAfterVAT`: `(srs.Factor * srs.Price) * (1 + srs.**VAT * 0.01**)`
        //   Náº¿u `Ser_ROServiceItems.VAT` lĂ  **sá»‘ nguyĂªn** thĂ¬ `VAT / 100` lĂ  **chia nguyĂªn** â‡’ `10/100 = 0` â‡’ cá»™t `VAT`
        //   vĂ  `TotalVAT` **luĂ´n báº±ng 0**, trong khi `TotalAmountAfterVAT` váº«n Ä‘Ăºng vĂ¬ dĂ¹ng `* 0.01`.
        //   â‡’ Há»‡ quáº£ kiá»ƒm chá»©ng Ä‘Æ°á»£c: **`TotalAmount + TotalVAT â‰  TotalAmountAfterVAT`**. Port tĂ­nh **cáº£ hai cĂ¡ch** vĂ 
        //     tráº£ `vatIntegerDivisionWouldZeroIt` Ä‘á»ƒ Ä‘o. Trong MiniHTC `Vat` lĂ  `decimal` nĂªn **khĂ´ng tĂ¡i hiá»‡n** â€” Ä‘Ă¢y lĂ 
        //     rá»§i ro **cá»§a CSDL nguá»“n**, chÆ°a xĂ¡c minh kiá»ƒu cá»™t tháº­t.
        // đŸ”´đŸ”´ **`union` (KHĂ”NG `union all`) TRĂN Báº¢NG TIá»€N â‡’ NUá»T DĂ’NG TIá»€N THáº¬T**: `#tbl_Ser_ROItems_Filter` gá»™p háº¡ng
        //   má»¥c dá»‹ch vá»¥ vĂ  phá»¥ tĂ¹ng báº±ng `union` trĂªn `(ROID, RONo, ItemID, Amount, VAT, AmountAfterVAT)`. Hai dĂ²ng
        //   **trĂ¹ng cáº£ sĂ¡u giĂ¡ trá»‹** (cĂ¹ng háº¡ng má»¥c, cĂ¹ng giĂ¡, cĂ¹ng há»‡ sá»‘) bá»‹ **khá»­ cĂ²n má»™t** â‡’ `Sum(Amount)` **thiáº¿u**.
        //   â ï¸ Äá»‘i láº­p vá»›i #513, nÆ¡i `union` khá»­ trĂ¹ng cáº·p (lá»‡nh, loáº¡i) lĂ  **Ä‘Ăºng Ă½**. â‡’ `union` **khĂ´ng tá»± nĂ³** lĂ  lá»—i;
        //     pháº£i há»i "khá»­ trĂ¹ng á»Ÿ Ä‘Ă¢y cĂ³ lĂ m máº¥t má»™t sá»± kiá»‡n nghiá»‡p vá»¥ khĂ´ng?".
        // đŸ”´đŸ”´ **`Sum` TRĂN `left join` KHĂ”NG CĂ“ `IsNull` â‡’ Tá»”NG RA `NULL`, KHĂ”NG PHáº¢I 0**: lá»‡nh chÆ°a cĂ³ háº¡ng má»¥c nĂ o â‡’
        //   `TotalAmount`/`TotalVAT`/`TotalAmountAfterVAT` Ä‘á»u **NULL**. KhĂ¡c #699 nÆ¡i cĂ³ `IsNull(..., 0.0)`.
        // đŸ”´ **`srp.InsurancePrice = ''` â€” so cá»™t Sá» vá»›i chuá»—i rá»—ng** (há» #407): náº¿u cá»™t lĂ  numeric thĂ¬ SQL Server Ă©p
        //   `''` â†’ 0 â‡’ Ä‘iá»u kiá»‡n thĂ nh `= 0`, **trĂ¹ng y há»‡t** váº¿ `or srp.InsurancePrice = 0` ngay cáº¡nh â‡’ **váº¿ thá»«a**,
        //   vĂ´ háº¡i; náº¿u cá»™t lĂ  varchar thĂ¬ `> 0` á»Ÿ nhĂ¡nh trĂªn má»›i lĂ  chá»— Ă©p kiá»ƒu. Ghi cá», chÆ°a xĂ¡c minh kiá»ƒu.
        // đŸ”´ **Máº¤T TRá»ŒN NGĂ€Y CUá»I** (#415): `t.CheckInDate <= @strCheckInDateTo` vĂ  `t.SyncVelocaDTime <=
        //   @strSyncVelocaDTimeTo` trĂªn cá»™t **DATETIME** â€” riĂªng `SyncVelocaDTime` cháº¯c cháº¯n cĂ³ pháº§n giá» (do #704 ghi
        //   `yyyy-MM-dd HH:mm:ss`) â‡’ lá»c "Ä‘áº¿n ngĂ y X" **máº¥t háº¿t** báº£n ghi Ä‘á»“ng bá»™ trong ngĂ y X.
        // đŸ”´ **Bá»˜ Lá»ŒC TRáº NG THĂI Äá»NH NGHÄ¨A Báº°NG LOáº I TRá»ª**: `t.Status not in ('CRE', 'REJ', 'NORE', 'PAID', 'FNS')`
        //   â‡’ tráº¡ng thĂ¡i **má»›i thĂªm** sáº½ **tá»± Ä‘á»™ng** bá»‹ coi lĂ  "chÆ°a hoĂ n táº¥t" vĂ  **lá»t ra Veloca**.
        //   đŸ“Œ **Äá»‘i láº­p trá»±c tiáº¿p vá»›i #698**: á»Ÿ Ä‘Ă³ danh sĂ¡ch `in (...)` Ä‘Ă³ng bÄƒng **nuá»‘t** mĂ£ má»›i; á»Ÿ Ä‘Ă¢y `not in`
        //     **káº¿t náº¡p** mĂ£ má»›i. CĂ¹ng má»™t thĂ³i quen gĂµ cá»©ng, **hai hÆ°á»›ng sai ngÆ°á»£c nhau**.
        // âª **Ă‚M TĂNH â€” khá»‘i `ClearForDebug` á»Ÿ Ä‘Ă¢y ÄANG CHáº Y vĂ  ÄĂNG Äá»¦ nÄƒm báº£ng** (máº«u thá»© **tÆ°** cá»§a khá»‘i nĂ y, sau
        //   #698 há»ng / #699 Ä‘Ăºng / #703 chĂ©p nháº§m).
        // âª **Ă‚M TĂNH â€” bá»™ lá»c dĂ¹ng khuĂ´n `'' = @x or â€¦`** nĂªn **khĂ´ng** dĂ­nh báº«y `BuildClause` bá» im láº·ng (#410).
        //   â ï¸ NhÆ°ng dĂ­nh báº«y **NULL**: truyá»n `NULL` thay vĂ¬ `''` â‡’ `'' = NULL` lĂ  UNKNOWN â‡’ **loáº¡i sáº¡ch dĂ²ng**.
        // Â§12 Ă¡nh xáº¡ tĂªn: nguá»“n `PlateNo`â†’Mini `LicensePlate`; `FrameNo`â†’`Vin`; `Price`/`Quantity` cá»§a phá»¥ tĂ¹ngâ†’
        //   `UnitPrice`/`NeedQty`; `ROID`â†’`RONo` (Mini khĂ´ng cĂ³ cá»™t `ROID`).
        app.MapGet("/api/osveloca/repairorders/incomplete", async (AppDbContext db, ITenantContext t,
            DateTime? checkInDateFrom, DateTime? checkInDateTo, string? roNo, string? plateNo,
            DateTime? syncVelocaDTimeFrom, DateTime? syncVelocaDTimeTo, string? syncVelocaFlag) =>
        {
            // Nguá»“n gĂµ cá»©ng nÄƒm mĂ£ bá»‹ loáº¡i. ChĂ©p nguyĂªn vÄƒn.
            // đŸ”´ HAI CĂ‚Y NGUá»’N Lá»†CH NHAU â€” dĂ¹ng báº£n Má»I cá»§a mĂ¡y 150 (20260323): PAID Ä‘Ă£ bá»‹ Bá» khá»i danh sĂ¡ch loáº¡i trá»«.
            // #1218 SUA BUG THAT: RepairOrder.Status luu chuoi tieng Anh, khong phai ma nguon tho.
            string[] excludedStatus = { "Created", "Rejected", "NotResponding", "Finished" };
            string[] excludedStatusOldLaptop = { "CRE", "REJ", "NORE", "PAID", "FNS" };

            var qy = db.RepairOrders.Where(x => x.OrgId == t.OrgId && !excludedStatus.Contains(x.Status));
            if (checkInDateFrom is not null) qy = qy.Where(x => x.CheckInDate >= checkInDateFrom!.Value);
            // GIá»® 1:1 má»‘c `<=` cá»§a nguá»“n (máº¥t ngĂ y cuá»‘i) â€” Ä‘o pháº§n bá»‹ máº¥t báº±ng biáº¿n Ä‘áº¿m bĂªn dÆ°á»›i.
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

            // Äo pháº§n bá»‹ máº¥t do má»‘c `<=` trĂªn cá»™t cĂ³ pháº§n giá» (#415).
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

            // Nguá»“n dĂ¹ng `union` (KHá»¬ TRĂ™NG). TĂ­nh Cáº¢ HAI Ä‘á»ƒ Ä‘o pháº§n bá»‹ nuá»‘t.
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
                // Nguá»“n khĂ´ng cĂ³ IsNull â‡’ Sum trĂªn táº­p Rá»–NG ra NULL, khĂ´ng pháº£i 0. Giá»¯ 1:1.
                decimal? total = mine.Count == 0 ? null : mine.Sum(l => l.Amount);
                decimal? totalVat = mine.Count == 0 ? null : mine.Sum(l => l.VatAmountSafe);
                decimal? totalAfter = mine.Count == 0 ? null : mine.Sum(l => l.AmountAfterVAT);
                // Báº£o hiá»ƒm: nguá»“n tĂ¡ch "má»™t pháº§n" (InsurancePrice > 0) vĂ  "toĂ n bá»™" (rá»—ng/0), rá»“i Cá»˜NG Láº I.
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
                    // đŸ”´ BĂ DANH CHĂ‰O cá»§a nguá»“n â€” giá»¯ NGUYĂN VÄ‚N.
                    PointTotal = x.PointRankTotalInv,        // nguá»“n: sr.PointRankTotalInv PointTotal
                    PointRankTotal = x.PointTotal,           // nguá»“n: sr.PointTotal PointRankTotal
                    // â€¦vĂ  cá»™t Gá»C, khĂ´ng Ä‘á»•i tĂªn, Ä‘á»ƒ bĂªn nháº­n tá»± Ä‘á»‘i chiáº¿u.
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
                twoVatConventionsInOneStatement = "HAI QUY UOC VAT TRONG CUNG MOT CAU â€” bang chung manh cho no #673: cot VAT dung (srs.Factor * srs.Price * srs.VAT / 100) con cot AmountAfterVAT dung (srs.Factor * srs.Price) * (1 + srs.VAT * 0.01). Neu Ser_ROServiceItems.VAT la SO NGUYEN thi VAT / 100 la CHIA NGUYEN => 10/100 = 0 => cot VAT va TotalVAT LUON BANG 0 trong khi TotalAmountAfterVAT van dung. He qua kiem chung duoc: TotalAmount + TotalVAT KHAC TotalAmountAfterVAT. Trong MiniHTC Vat la decimal nen KHONG tai hien â€” day la rui ro CUA CSDL NGUON, chua xac minh kieu cot that",
                unionNotUnionAllSwallowsRealMoneyLines = "union (KHONG union all) TREN BANG TIEN => NUOT DONG TIEN THAT: #tbl_Ser_ROItems_Filter gop hang muc dich vu va phu tung bang union tren (ROID, RONo, ItemID, Amount, VAT, AmountAfterVAT). Hai dong TRUNG CA SAU GIA TRI (cung hang muc, cung gia, cung he so) bi khu con MOT => Sum(Amount) THIEU. Doi lap voi #513 noi union khu trung cap (lenh, loai) la DUNG Y => union KHONG TU NO la loi; phai hoi khu trung o day co lam mat mot su kien nghiep vu khong. Da do bang amountLostByUnionDedup",
                sumOverLeftJoinWithoutIsnullGivesNull = "Sum TREN left join KHONG CO IsNull => TONG RA NULL, KHONG PHAI 0: lenh chua co hang muc nao => TotalAmount/TotalVAT/TotalAmountAfterVAT deu NULL. Khac #699 noi co IsNull(..., 0.0). Da giu 1:1 va dem bang rowsWithNullTotals",
                insurancePriceComparedToEmptyString = "srp.InsurancePrice = '' â€” so cot SO voi chuoi rong (ho #407): neu cot la numeric thi SQL Server ep '' -> 0 => dieu kien thanh = 0, TRUNG Y HET ve or srp.InsurancePrice = 0 ngay canh => VE THUA, vo hai; neu cot la varchar thi > 0 o nhanh tren moi la cho ep kieu. Ghi co, chua xac minh kieu",
                endDateInclusiveLosesLastDay = "MAT TRON NGAY CUOI (#415): t.CheckInDate <= @strCheckInDateTo va t.SyncVelocaDTime <= @strSyncVelocaDTimeTo tren cot DATETIME â€” rieng SyncVelocaDTime chac chan co phan gio (do #704 ghi yyyy-MM-dd HH:mm:ss) => loc den ngay X MAT HET ban ghi dong bo trong ngay X. Da do bang lostByEndDateInclusive",
                twoSourceTreesDisagreeOnStatusList = "HAI CAY NGUON LECH NHAU â€” BUOC 3B BAT DUOC: laptop (V20.2023.Release.V2) co dong dang chay and t.Status not in (CRE, REJ, NORE, PAID, FNS); may 150 (V20.2023.Release) COMMENT dong do va thay bang and t.Status not in (CRE, REJ, NORE, FNS) -- 20260323 => ban 150 MOI HON va da BO PAID khoi danh sach loai tru, tuc lenh DA THANH TOAN nay CUNG duoc coi la chua hoan tat va DUOC GUI RA Veloca. Da port theo ban 150 (moi hon, dong ACTIVE) va giu ban cu trong excludedStatusOldLaptop de doi chieu. md5 vung: laptop 9074239a (17137-17503) vs 150 992cf932 (17137-17504)",
                statusFilterByExclusionAdmitsNewCodes = "BO LOC TRANG THAI DINH NGHIA BANG LOAI TRU: t.Status not in (CRE, REJ, NORE, PAID, FNS) => trang thai MOI THEM se TU DONG bi coi la chua hoan tat va LOT RA Veloca. DOI LAP TRUC TIEP voi #698: o do danh sach in (...) dong bang NUOT ma moi; o day not in KET NAP ma moi. Cung mot thoi quen go cung, HAI HUONG SAI NGUOC NHAU",
                negativeClearForDebugIsLiveAndCorrect = "AM TINH: khoi ClearForDebug o day DANG CHAY va DUNG DU nam bang (mau thu TU cua khoi nay, sau #698 hong / #699 dung / #703 chep nham)",
                negativeFiltersUseEmptyStringGuardNotBuildClause = "AM TINH: bo loc dung khuon '' = @x or â€¦ nen KHONG dinh bay BuildClause bo im lang (#410). NHUNG dinh bay NULL: truyen NULL thay vi '' => '' = NULL la UNKNOWN => LOAI SACH DONG",
                columnNameMapping = "Â§12 anh xa ten: nguon PlateNo -> Mini LicensePlate; FrameNo -> Vin; Price/Quantity cua phu tung -> UnitPrice/NeedQty; ROID -> RONo (Mini khong co cot ROID)",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #704 VELOCA: ÄĂNH Dáº¤U Lá»†NH Sá»¬A CHá»®A ÄĂƒ Äá»’NG Bá»˜ =====
        // `OSVeloca_Ser_RO_UpdSyncVelocaFlag` (`BizCarSv.ZTemp.cs:16967-17136`, md5 `6da3b838` â€” **KHá»P mĂ¡y 150,
        // cĂ¹ng offset**). WS `WSCarSv.asmx.cs:12259`. Anh em Ä‘Ă£ port á»Ÿ #304/#305 lĂ  báº£n **phiáº¿u xuáº¥t kho**
        // (`OSVeloca_Ser_Inv_StockOut_UpdFlagSyncVeloca`); Ä‘Ă¢y lĂ  báº£n **lá»‡nh sá»­a chá»¯a**, **chÆ°a tá»«ng port**.
        //
        // đŸ”´đŸ”´đŸ”´ **KIá»‚M TRĂN Má»˜T CSDL, GHI VĂ€O BA CSDL**: `#region // Check` Ä‘á»c `Ser_RO` báº±ng **`_dbDealer`**,
        //   nhÆ°ng khá»‘i cáº­p nháº­t cháº¡y `ExecQuery` **cĂ¹ng má»™t cĂ¢u `update`** trĂªn **`_dbMain`, `_dbWH` VĂ€ `_dbDealer`**.
        //   â‡’ Lá»‡nh chá»‰ cĂ³ á»Ÿ DB Ä‘áº¡i lĂ½ â‡’ hai lá»‡nh kia sá»­a **0 dĂ²ng**, **khĂ´ng lá»—i, khĂ´ng cáº£nh bĂ¡o**, há»‡ Veloca váº«n nháº­n
        //     "thĂ nh cĂ´ng" trong khi CSDL trung tĂ¢m **chÆ°a há» Ä‘Æ°á»£c Ä‘Ă¡nh dáº¥u**.
        //   â‡’ NgÆ°á»£c láº¡i: lá»‡nh cĂ³ á»Ÿ Main nhÆ°ng **khĂ´ng** cĂ³ á»Ÿ DB Ä‘áº¡i lĂ½ â‡’ **nĂ©m `â€¦_ROIDNotExist`** dĂ¹ dá»¯ liá»‡u tá»“n táº¡i.
        //   đŸ“Œ ÄĂ¢y lĂ  dáº¡ng **guard-DB â‰  write-DB** â€” khĂ¡c cĂ¡c ca "ghi nhiá»u CSDL" Ä‘Ă£ ghi ná»£ trÆ°á»›c Ä‘Ă¢y á»Ÿ chá»— **pháº¡m vi
        //     kiá»ƒm háº¹p hÆ¡n pháº¡m vi ghi**.
        // đŸ”´đŸ”´ **BA Má»C THá»œI GIAN KHĂC NHAU CHO Má»˜T Láº¦N Äá»’NG Bá»˜**: má»—i lá»i gá»i `ExecQuery` tá»± tĂ­nh láº¡i
        //   `DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")` â‡’ **ba** giĂ¡ trá»‹, cĂ³ thá»ƒ **lá»‡ch giĂ¢y** nhau; trong khi hĂ m
        //   **Ä‘Ă£ cĂ³ sáºµn** `DateTime dtimeSys = DateTime.Now;` á»Ÿ Ä‘áº§u vĂ  **khĂ´ng dĂ¹ng**. â‡’ `SyncVelocaDTime` cá»§a cĂ¹ng má»™t
        //   lá»‡nh **khĂ¡c nhau giá»¯a ba CSDL**. Port dĂ¹ng **má»™t** má»‘c duy nháº¥t vĂ  tráº£ cá».
        // đŸ”´ **GUARD CHáº¾T** (há» #407): `if (dtSer_RO != null && dtSer_RO.Rows.Count > 0)` Ä‘áº·t **ngay sau** khá»‘i Ä‘Ă£
        //   `throw` khi null/0 dĂ²ng â‡’ Ä‘iá»u kiá»‡n **khĂ´ng bao giá» false**.
        // đŸ”´ **GHI `_dbDealer` VĂ” ÄIá»€U KIá»†N NHÆ¯NG COMMIT CĂ“ ÄIá»€U KIá»†N**: `_dbDealer.ExecQuery(...)` cháº¡y **khĂ´ng** há»i
        //   `bNeedTransaction_Dealer`, cĂ²n commit thĂ¬ `if (bNeedTransaction_Dealer) CommitSafety(_dbDealer)`.
        //   Khi `bIsWSMain = true` â‡’ cá» = false â‡’ **khĂ´ng má»Ÿ transaction, cĂ³ ghi, khĂ´ng commit**. Nháº¥t quĂ¡n **náº¿u**
        //   EzDAL tá»±-commit khi khĂ´ng cĂ³ transaction â€” **chÆ°a xĂ¡c minh** â‡’ ghi cá», **khĂ´ng káº¿t luáº­n**.
        // đŸ”´ **TĂN Cá»˜T KHĂC NHAU CHO CĂ™NG Má»˜T KHĂI NIá»†M**: á»Ÿ Ä‘Ă¢y `Ser_RO.**SyncVelocaFlag**`; á»Ÿ #304 báº£ng phiáº¿u xuáº¥t
        //   dĂ¹ng `Ser_Inv_StockOut.**FlagSyncVeloca**` (Ä‘áº£o tráº­t tá»± tá»«). Copy nguyĂªn vÄƒn cáº£ hai, **khĂ´ng thá»‘ng nháº¥t láº¡i**
        //   (luáº­t Háº°NG â‰  GIĂ TRá»).
        // âª **Ă‚M TĂNH â€” tráº£ vá» Rá»–NG lĂ  Ä‘Ăºng Ă½**: `dsGetData` **khĂ´ng bao giá» Ä‘Æ°á»£c náº¡p** rá»“i `MoveDataTable` â‡’ `mdsFinal`
        //   rá»—ng. ÄĂºng cho má»™t hĂ m chá»‰ Ä‘Ă¡nh cá»; nhÆ°ng client **khĂ´ng nháº­n Ä‘Æ°á»£c xĂ¡c nháº­n nĂ o** â‡’ port tráº£ thĂªm dá»¯ liá»‡u.
        // âª **Ă‚M TĂNH â€” tham sá»‘ hoĂ¡ ÄĂNG**: cáº£ cĂ¢u kiá»ƒm láº«n cĂ¢u `update` Ä‘á»u dĂ¹ng `@strROID` / `@strLogLUDateTime` /
        //   `@strLogLUBy` truyá»n qua `ExecQuery` â‡’ **khĂ´ng bake**, khĂ´ng cĂ³ `Replace` tham sá»‘ (Ä‘á»‘i láº­p #699).
        // Â§12 GAP Ä‘Ă£ vĂ¡: `RepairOrder` **cĂ³** `SyncVelocaFlag` (#271) nhÆ°ng **thiáº¿u `SyncVelocaDTime`** â€” nguá»“n ghi
        //   **cáº£ hai** â‡’ thĂªm Ä‘á»§ bá»‘n chá»— (entity + Seeder ALTER + tráº£ á»Ÿ GET nĂ y + ghi á»Ÿ POST nĂ y).
        app.MapPost("/api/osveloca/repairorders/{roId}/sync-flag", async (string roId, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var id = (roId ?? "").Trim();
            if (id.Length < 1) return Results.BadRequest(new { error = "ErrCarSv.OSVeloca_Ser_RO_UpdSyncVelocaFlag_ROIDNotExist" });

            // Nguá»“n KIá»‚M trĂªn _dbDealer. Mini má»™t CSDL nĂªn khĂ´ng tĂ¡i hiá»‡n Ä‘Æ°á»£c sá»± lá»‡ch; tráº£ cá» mĂ´ táº£.
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == id);   // Mini khoa la RONo, khong co cot ROID rieng â€” anh xa 1:1 theo so lenh.
            if (ro is null) return Results.BadRequest(new { error = "ErrCarSv.OSVeloca_Ser_RO_UpdSyncVelocaFlag_ROIDNotExist", roId = id });

            // Nguá»“n tĂ­nh DateTime.Now BA Láº¦N. Port dĂ¹ng Má»˜T má»‘c.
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
                dealerWriteUnconditionalButCommitConditional = "GHI _dbDealer VO DIEU KIEN NHUNG COMMIT CO DIEU KIEN: _dbDealer.ExecQuery(...) chay KHONG hoi bNeedTransaction_Dealer, con commit thi if (bNeedTransaction_Dealer) CommitSafety(_dbDealer). Khi bIsWSMain = true => co = false => khong mo transaction, co ghi, khong commit. Nhat quan NEU EzDAL tu-commit khi khong co transaction â€” CHUA XAC MINH => ghi co, KHONG ket luan",
                columnNamedDifferentlyFromStockOutTwin = "TEN COT KHAC NHAU CHO CUNG MOT KHAI NIEM: o day Ser_RO.SyncVelocaFlag; o #304 bang phieu xuat dung Ser_Inv_StockOut.FlagSyncVeloca (dao trat tu tu). Copy nguyen van ca hai, KHONG thong nhat lai (luat HANG KHAC GIA TRI)",
                negativeEmptyReturnIsIntentional = "AM TINH: dsGetData KHONG BAO GIO duoc nap roi MoveDataTable => mdsFinal rong. Dung cho mot ham chi danh co; nhung client KHONG nhan duoc xac nhan nao => port tra them du lieu",
                negativeProperlyParameterised = "AM TINH: ca cau kiem lan cau update deu dung @strROID / @strLogLUDateTime / @strLogLUBy truyen qua ExecQuery => KHONG bake, khong co Replace tham so (doi lap #699)",
                gapSyncVelocaDTimeWasMissing = "Â§12 GAP da va: RepairOrder CO SyncVelocaFlag (#271) nhung THIEU SyncVelocaDTime â€” nguon ghi CA HAI => them du bon cho",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #701 Cá»”NG VELOCA GHI KHĂCH HĂ€NG `OSVeloca_Ser_Customer_Save` =====
        // (`BizCarSv.Customer.cs:20880-21178`, md5 `4c87ec29`; md5 **cáº£ file** `44c7c87b` â€” **cáº£ hai KHá»P** mĂ¡y 150.)
        // WS `WSCarSv.asmx.cs:7669`. ÄĂ¢y lĂ  **chiá»u VĂ€O** tá»« há»‡ Veloca ghi khĂ¡ch hĂ ng vĂ o DMS.
        //
        // đŸ”´đŸ”´đŸ”´ **CHá»ˆ CĂ’N Má»˜T NHĂNH Dá»CH LOáº I KHĂCH CĂ’N Sá»NG â€” HAI NHĂNH KIA Bá» COMMENT TRá»ŒN**:
        //   NhĂ¡nh **Ä‘ang cháº¡y**: `if (StringEqualIgnoreCase(strCusTypeID, "KHACHLE")) { â€¦ select t.CusTypeID from`
        //   `Ser_MST_CustomerType t where t.CusTypeName = @strCusTypeName â€¦ strCusTypeID = â€¦Rows[0]["CusTypeID"] }`
        //   Hai nhĂ¡nh **bá»‹ comment**: `"CANHAN"` (tra tĂªn `"CĂ¡ nhĂ¢n"`) vĂ  `"TOCHUC"`.
        //   â‡’ Veloca gá»­i `CusTypeID = "CANHAN"` hoáº·c `"TOCHUC"` thĂ¬ **khĂ´ng Ä‘Æ°á»£c dá»‹ch sang mĂ£ danh má»¥c**; giĂ¡ trá»‹
        //     **giá»¯ nguyĂªn chuá»—i** `"CANHAN"`/`"TOCHUC"` rá»“i Ä‘i tháº³ng vĂ o `Ser_Customer_CreateX/UpdateX` â‡’ **ghi chuá»—i
        //     khĂ´ng pháº£i mĂ£ vĂ o cá»™t `CusTypeID`** cá»§a báº£ng khĂ¡ch hĂ ng.
        // đŸ”´đŸ”´đŸ”´ **`Rows[0]` KHĂ”NG GUARD Rá»–NG**: `dsGetCusTypeID.Tables[0].Rows[0]["CusTypeID"]` â€” danh má»¥c
        //   `Ser_MST_CustomerType` **khĂ´ng cĂ³** dĂ²ng nĂ o `CusTypeName = 'KHACHLE'` â‡’ **IndexOutOfRangeException**
        //   ngay giá»¯a má»™t transaction ba CSDL. KhĂ´ng cĂ³ `if (Rows.Count > 0)`.
        // đŸ”´đŸ”´ **TRA DANH Má»¤C Báº°NG TĂN, KHĂ”NG Báº°NG MĂƒ**: so `strCusTypeID` (giĂ¡ trá»‹ Veloca gá»­i, vĂ­ dá»¥ `"KHACHLE"`) vá»›i
        //   **`t.CusTypeName`** â‡’ danh má»¥c pháº£i chá»©a **Ä‘Ăºng chuá»—i** Ä‘Ă³ lĂ m **tĂªn**; Ä‘á»•i tĂªn loáº¡i khĂ¡ch trong danh má»¥c lĂ 
        //   **vá»¡ cá»•ng tĂ­ch há»£p**. CĂ¹ng lá»›p vá»›i #686 (lá»c loáº¡i phá»¥ tĂ¹ng báº±ng tĂªn tiáº¿ng Viá»‡t hardcode).
        // đŸ”´đŸ”´ **`Ser_Customer_CheckDB` ÄÆ¯á»¢C Gá»ŒI Vá»I Má»ŒI GUARD Táº®T**: `Ser_Customer_CheckDB(_dbDealer, â€¦, "" //
        //   strFlagExistListToCheck, "" // strFlagActiveListToCheck, out dtSer_Customer)` â‡’ hĂ m kiá»ƒm **khĂ´ng kiá»ƒm gĂ¬**,
        //   chá»‰ dĂ¹ng Ä‘á»ƒ **náº¡p** `dtSer_Customer` rá»“i quyáº¿t Ä‘á»‹nh táº¡o má»›i hay cáº­p nháº­t theo `Rows.Count < 1`.
        //   (CĂ¹ng hĂ¬nh dáº¡ng vá»›i `Mst_BOM_CheckDB` á»Ÿ #689 khi truyá»n cá» rá»—ng.)
        //
        // đŸ”´đŸ”´đŸ”´ **Bá»” SUNG/ÄĂNH CHĂNH PHáº M VI CHO #697 â€” PHĂ‰P Äáº¾M ÄĂ“ CĂ“ ÄIá»‚M MĂ™**:
        //   á» hĂ m nĂ y **cáº£ hai dĂ²ng Ä‘á»u Bá» COMMENT**: `//bool bIsWSMain = string.Equals(_strConfig_FlagIsWSMain, â€¦);`
        //   vĂ  `//if (bIsWSMain) bNeedTransaction_Dealer = false;` â€” trong khi `bool bNeedTransaction_Dealer = true;`
        //   **váº«n sá»‘ng** â‡’ `_dbDealer.BeginTransaction()` vĂ  `CommitSafety(_dbDealer)` **luĂ´n** cháº¡y.
        //   â ï¸ #697 quĂ©t cĂ¡c hĂ m **cĂ³ khai bĂ¡o** `bIsWSMain` (362 hĂ m) â‡’ **khĂ´ng nhĂ¬n tháº¥y** lá»›p nĂ y vĂ¬ dĂ²ng khai bĂ¡o
        //     Ä‘Ă£ bá»‹ comment. Äáº¿m láº¡i Ä‘Ăºng lá»›p Ä‘Ă³: **3** hĂ m cĂ³ dĂ²ng khai bĂ¡o bá»‹ comment, **cáº£ 3** cÅ©ng comment dĂ²ng rĂ ng
        //     buá»™c, vĂ  **2** trong Ä‘Ă³ giá»¯ `bNeedTransaction_Dealer = true` **vĂ ** gá»i `_dbDealer.BeginTransaction()`:
        //     `OSVeloca_Ser_Customer_Save` (Ä‘Ă¢y) vĂ  `SerROStatusUpdatePaid_New20221224` (`ZTemp.cs`).
        //   â‡’ Tá»•ng sá»‘ hĂ m má»Ÿ/commit transaction DB Ä‘áº¡i lĂ½ **vĂ´ Ä‘iá»u kiá»‡n**: **`MigratePartInstance` (#697) + 2 hĂ m nĂ y
        //     = 3**, khĂ´ng pháº£i 1. ÄĂ¢y lĂ  **má»Ÿ rá»™ng** káº¿t luáº­n #697, khĂ´ng pháº£i phá»§ Ä‘á»‹nh nĂ³.
        //   â ï¸ HĂ m nĂ y chá»‰ **Äá»ŒC** `_dbDealer` trá»±c tiáº¿p; viá»‡c **ghi** náº±m trong `Ser_Customer_CreateX/UpdateX`
        //     â‡’ **chÆ°a** kiá»ƒm Ä‘Æ°á»£c hai hĂ m con Ä‘Ă³ cĂ³ ghi `_dbDealer` hay khĂ´ng â‡’ ghi vĂ o hĂ ng Ä‘á»£i, **khĂ´ng** káº¿t luáº­n.
        // đŸ”´ **BA `CommitSafety` Rá»œI NHAU** (`_dbMain` Â· `_dbWH` Â· `_dbDealer`) â€” cĂ¹ng khuĂ´n vá»›i #693/#701.
        app.MapPost("/api/osveloca/customers", async (OsVelocaCustomerDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SalesCusID))
                return Results.BadRequest(new { error = "Can SalesCusID â€” nguon dung no lam khoa tra Ser_Customer_CheckDB." });
            var salesCusId = dto.SalesCusID!.Trim();

            // Nguá»“n: chá»‰ nhĂ¡nh "KHACHLE" cĂ²n sá»‘ng; "CANHAN"/"TOCHUC" bá»‹ comment â‡’ KHĂ”NG Ä‘Æ°á»£c dá»‹ch.
            var rawType = (dto.CusTypeID ?? "").Trim();
            string? resolvedType = rawType;
            var typeWasTranslated = false;
            var typeLookupFoundNothing = false;
            if (string.Equals(rawType, "KHACHLE", StringComparison.OrdinalIgnoreCase))
            {
                var hit = await db.CustomerTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusTypeName == rawType);
                if (hit is null) typeLookupFoundNothing = true;   // nguá»“n sáº½ Ná»” Rows[0] á»Ÿ Ä‘Ăºng chá»— nĂ y
                else { resolvedType = hit.CusTypeCode; typeWasTranslated = true; }   // Mini dat ten cot la CusTypeCode
            }

            var existed = await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusCode == salesCusId);
            var created = existed is null;
            var by1169 = (partnerUserCode ?? "system").Trim();
            var now1169 = DateTime.Now;
            if (created)
            {
                // #1169 SUA BUG THAT: OSVeloca_Ser_Customer_Save re nhanh Rows.Count<1 sang Ser_Customer_CreateX
                // (BizCarSv.Customer.cs:21180+336-339, may 150) â€” ham do ghi CreatedDate/CreatedBy/LogLUDateTime/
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
                onlyKhachLeBranchSurvives = "CHI CON MOT NHANH DICH LOAI KHACH CON SONG â€” HAI NHANH KIA BI COMMENT TRON: nhanh dang chay la if (StringEqualIgnoreCase(strCusTypeID, KHACHLE)) { select t.CusTypeID from Ser_MST_CustomerType t where t.CusTypeName = @strCusTypeName; strCusTypeID = â€¦Rows[0][CusTypeID] }; hai nhanh bi comment la CANHAN (tra ten Ca nhan) va TOCHUC => Veloca gui CusTypeID = CANHAN hoac TOCHUC thi KHONG duoc dich sang ma danh muc, gia tri GIU NGUYEN CHUOI roi di thang vao Ser_Customer_CreateX/UpdateX => GHI CHUOI KHONG PHAI MA vao cot CusTypeID cua bang khach hang",
                rowsZeroHasNoGuard = "dsGetCusTypeID.Tables[0].Rows[0][CusTypeID] KHONG GUARD RONG: danh muc Ser_MST_CustomerType khong co dong nao CusTypeName = KHACHLE => IndexOutOfRangeException ngay giua mot transaction ba CSDL. Khong co if (Rows.Count > 0)",
                lookupByNameNotByCode = "TRA DANH MUC BANG TEN KHONG BANG MA: so strCusTypeID (gia tri Veloca gui, vi du KHACHLE) voi t.CusTypeName => danh muc phai chua DUNG CHUOI do lam TEN; doi ten loai khach trong danh muc la VO CONG TICH HOP. Cung lop voi #686 (loc loai phu tung bang ten tieng Viet hardcode)",
                checkDbCalledWithAllGuardsOff = "Ser_Customer_CheckDB duoc goi voi MOI GUARD TAT: Ser_Customer_CheckDB(_dbDealer, â€¦, \"\" //strFlagExistListToCheck, \"\" // strFlagActiveListToCheck, out dtSer_Customer) => ham kiem KHONG KIEM GI, chi dung de NAP dtSer_Customer roi quyet dinh tao moi hay cap nhat theo Rows.Count < 1 (cung hinh dang voi Mst_BOM_CheckDB o #689 khi truyen co rong)",
                extendsScopeOfIssue697 = "BO SUNG PHAM VI CHO #697 â€” PHEP DEM DO CO DIEM MU: o ham nay CA HAI dong deu BI COMMENT (//bool bIsWSMain = â€¦; va //if (bIsWSMain) bNeedTransaction_Dealer = false;) trong khi bool bNeedTransaction_Dealer = true; VAN SONG => _dbDealer.BeginTransaction() va CommitSafety(_dbDealer) LUON chay. #697 quet cac ham CO KHAI BAO bIsWSMain (362 ham) nen KHONG nhin thay lop nay",
                // đŸ”´ #702 Tá»° Sá»¬A con sá»‘ vá»«a nĂªu á»Ÿ dĂ²ng trĂªn.
                retracted_secondCaseWasInsideCommentedOutFunctions = "TU SUA (#702). Ban dau toi ghi lop nay co 3 ham va 2 trong do la ca that, ke ten SerROStatusUpdatePaid_New20221224. SAI. Mo ra doc thi ham do (ZTemp.cs:9334-9752) co CA HAI dong DANG CHAY (bool bIsWSMain = â€¦ o dong 27, if (bIsWSMain) bNeedTransaction_Dealer = false; o dong 31) => HOAN TOAN SACH. Hai vi tri con lai trong ZTemp.cs (dong 8965 va 9773) nam BEN TRONG hai ham DA BI COMMENT TRON (//public DataSet SerROStatusUpdatePaid_New20160628( va //public DataSet SerROStatusUpdatePaid_New20220926() => la MA CHET, khong phai ham song",
                rootCauseOfTheMiscount = "GOC RE cua ca ba lan dem sai trong mach nay (#697 va #701) DEU LA MOT: regex ranh gioi ham ^[[:space:]]*(public|private|â€¦) KHONG khop dong //        public DataSet â€¦ (bat dau bang //) => khi mot HAM BI COMMENT TRON, awk khong nhan ra ranh gioi moi va GAN NHAM cac dong ben trong no cho ham song truoc do",
                correctedTotal = "SO DUNG: chi 2 ham mo/commit transaction DB dai ly VO DIEU KIEN â€” MigratePartInstance (#697) va OSVeloca_Ser_Customer_Save (day). Khong phai 3",
                writeHappensInChildFunctions = "ham nay chi DOC _dbDealer truc tiep; viec GHI nam trong Ser_Customer_CreateX/UpdateX => CHUA kiem duoc hai ham con do co ghi _dbDealer hay khong => ghi vao hang doi, KHONG ket luan",
                threeSeparateCommits = "BA CommitSafety ROI NHAU (_dbMain, _dbWH, _dbDealer) â€” cung khuon voi #693",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #699 TAB: Sá» Lá»†NH Sá»¬A CHá»®A TRUNG BĂŒNH Má»–I NGĂ€Y `Rpt_Ser_RO_AvgQtyROInDayForTab` =====
        // Vá» bá»c `Tab/BizCarSv.Tab.Report.cs:808-917` (md5 `feb18c54`) â†’ thĂ¢n tháº­t `Rpt_Ser_RO_AvgQtyROInDay**X**`
        // (`:544-806`, md5 `aa68e1a2`) â€” **cáº£ hai KHá»P** mĂ¡y 150. WS `WSCarSvTab.asmx.cs:5311`.
        //
        // đŸ”´đŸ”´đŸ”´ **CHá»ˆ Sá» TRUNG BĂŒNH Bá» LĂ€M TRĂ’N Vá»€ Sá» NGUYĂN â€” Máº¤T Sáº CH Äá»˜ PHĂ‚N GIáº¢I** (luáº­t #408):
        //     `Case when t.QtyDay = 0 then 0 else **Round(t.QtyRO*1.00/t.QtyDay, 0)** End) AvgQtyRO`
        //   ÄĂ¢y lĂ  KPI **"sá»‘ lá»‡nh sá»­a chá»¯a trung bĂ¬nh má»—i ngĂ y"** dĂ¹ng Ä‘á»ƒ **so sĂ¡nh giá»¯a cĂ¡c Ä‘áº¡i lĂ½**.
        //   LĂ m trĂ²n vá» **0 chá»¯ sá»‘ tháº­p phĂ¢n** â‡’ xÆ°á»Ÿng 1,4 lá»‡nh/ngĂ y vĂ  xÆ°á»Ÿng 1,49 Ä‘á»u hiá»‡n **1**; 1,5 hiá»‡n **2**
        //   â‡’ hai Ä‘áº¡i lĂ½ chĂªnh nhau **gáº§n 50%** váº«n ra **cĂ¹ng má»™t con sá»‘**.
        //   â ï¸ Trá»› trĂªu: `*1.00` lĂ  máº¹o **Ă©p sang decimal Ä‘á»ƒ trĂ¡nh chia nguyĂªn** (Ä‘Ăºng khuĂ´n an toĂ n, Ä‘á»‘i láº­p vá»›i
        //     `VAT/100` á»Ÿ #673 vĂ  `/100` á»Ÿ #694) â€” nhÆ°ng `Round(..., 0)` ngay sau Ä‘Ă³ **vá»©t luĂ´n pháº§n tháº­p phĂ¢n vá»«a cá»©u**.
        // âª **DÆ¯Æ NG TĂNH â€” CĂ“ guard chia 0 VĂ€ cĂ³ `else`**: `Case when t.QtyDay = 0 then 0 else â€¦ End`
        //   â‡’ khĂ´ng lá»—i chia 0, khĂ´ng sinh NULL. KhĂ¡c háº³n cĂ¡c `case` thiáº¿u `else` á»Ÿ #656/#663/#667/#698.
        // âª **DÆ¯Æ NG TĂNH â€” khá»‘i `drop table` á»Ÿ Ä‘Ă¢y ÄANG CHáº Y**: **báº£y** dĂ²ng `drop table` **khĂ´ng** bá»‹ comment vĂ 
        //   **Ä‘Ăºng tĂªn** cáº£ báº£y báº£ng. â ï¸ **Äá»‘i láº­p trá»±c tiáº¿p vá»›i #698 trong CĂ™NG Má»˜T FILE**, nÆ¡i khá»‘i tÆ°Æ¡ng tá»± vá»«a bá»‹
        //   comment vá»«a liá»‡t kĂª báº£ng cá»§a mĂ n khĂ¡c. â‡’ CĂ¹ng file, hai hĂ m, hai cháº¥t lÆ°á»£ng.
        // đŸ”´đŸ”´ **MĂƒ Äáº I LĂ Bá» BAKE THĂ€NH Háº°NG CHUá»–I TRONG `SELECT`**: `'@strDealerCode' DealerCode` â€” cá»™t `DealerCode`
        //   **khĂ´ng** láº¥y tá»« dá»¯ liá»‡u mĂ  tá»« tham sá»‘ Ä‘Ă£ `Replace` vĂ o â‡’ náº¿u báº£ng ká»³ chá»©a nhiá»u Ä‘áº¡i lĂ½ thĂ¬ **má»i dĂ²ng Ä‘á»u
        //   mang má»™t mĂ£**; vĂ  Ä‘Ă¢y cÅ©ng lĂ  **bá» máº·t tiĂªm SQL**.
        // đŸ”´đŸ”´ **`StringUtils.Replace(strSqlGetData);` Gá»ŒI Vá»I ÄĂNG Má»˜T Äá»I Sá» â€” Láº¶P Láº I Y Há»†T #698**:
        //   đŸ“Œ Äáº¿m toĂ n `TERP.BizCarSv`: **8** chá»— viáº¿t `StringUtils.Replace(` + `strSqlGetData` + `);` (má»™t Ä‘á»‘i sá»‘)
        //   â‡’ Ä‘Ă¢y lĂ  **khuĂ´n sao chĂ©p**, khĂ´ng pháº£i sÆ¡ suáº¥t láº». Cáº£ 8 Ä‘á»u lĂ  **lá»‡nh rá»—ng**: gá»i rá»“i **vá»©t káº¿t quáº£**
        //     (hĂ m tráº£ chuá»—i má»›i, khĂ´ng sá»­a táº¡i chá»—) â€” may mĂ  vĂ´ háº¡i vĂ¬ khĂ´ng cĂ³ gĂ¬ Ä‘á»ƒ thay.
        // âª **Ă‚M TĂNH â€” `IsNull(f.QtyRO, 0.0)` / `IsNull(k.QtyDay, 0.0)` trĂªn hai `left join`**: ká»³ **khĂ´ng cĂ³ lá»‡nh nĂ o**
        //   ra **0** thay vĂ¬ NULL â‡’ Ä‘Ăºng Ă½ bĂ¡o cĂ¡o; vĂ  `left join` **cĂ²n sá»‘ng** (WHERE khĂ´ng Ä‘á»¥ng tá»›i hai báº£ng Ä‘Ă³).
        // đŸ“Œ Nguá»“n ghĂ©p **nÄƒm** template `zzB_â€¦_zzE` (`Ser_RO_Filter` Â· `Ser_RO_RO` Â· `â€¦_GroupBy` Â· `QtyDay` Â·
        //   `QtyDay_GrouBy` â€” chĂº Ă½ **`GrouBy` thiáº¿u chá»¯ `p`**, giá»¯ nguyĂªn vÄƒn theo luáº­t Háº°NG â‰  GIĂ TRá»).
        app.MapGet("/api/tab/report/avg-ro-per-day", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate) =>
        {
            var qr = db.RepairOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qr = qr.Where(x => x.DealerCode == dealerCode!.Trim());
            if (fromDate is not null) qr = qr.Where(x => x.FinishedDate >= fromDate!.Value.Date);
            if (toDate is not null) qr = qr.Where(x => x.FinishedDate < toDate!.Value.Date.AddDays(1));
            var ros = await qr.Where(x => x.FinishedDate != null)
                .Select(x => new { x.RONo, x.FinishedDate }).ToListAsync();

            // Nguá»“n gá»™p theo THĂNG hoĂ n thĂ nh (MixCode = FinishMonth) vĂ  Ä‘áº¿m Sá» NGĂ€Y cĂ³ lá»‡nh trong thĂ¡ng.
            var rows = ros.GroupBy(x => x.FinishedDate!.Value.ToString("yyyy-MM")).Select(g =>
            {
                var qtyRo = g.Count();
                var qtyDay = g.Select(x => x.FinishedDate!.Value.Date).Distinct().Count();
                var exact = qtyDay == 0 ? 0m : (decimal)qtyRo / qtyDay;
                return new
                {
                    dealerCode, mixCode = g.Key, qtyRO = qtyRo, qtyDay,
                    // Nguá»“n: Round(QtyRO*1.00/QtyDay, 0) â€” lĂ m trĂ²n vá» Sá» NGUYĂN. Giá»¯ 1:1.
                    avgQtyRO = qtyDay == 0 ? 0m : Math.Round(exact, 0, MidpointRounding.AwayFromZero),
                    // â€¦vĂ  tráº£ thĂªm giĂ¡ trá»‹ CHÆ¯A lĂ m trĂ²n Ä‘á»ƒ tháº¥y pháº§n Ä‘á»™ phĂ¢n giáº£i bá»‹ máº¥t.
                    avgQtyRoExact = Math.Round(exact, 2, MidpointRounding.AwayFromZero),
                };
            }).OrderBy(x => x.mixCode).ToList();

            return Results.Ok(new
            {
                count = rows.Count, rows,
                rowsWhereRoundingChangesValue = rows.Count(x => x.avgQtyRO != x.avgQtyRoExact),
                // ===== #699 =====
                averageRoundedToWholeNumberDestroysResolution = "CHI SO TRUNG BINH BI LAM TRON VE SO NGUYEN â€” MAT SACH DO PHAN GIAI (luat #408): Case when t.QtyDay = 0 then 0 else Round(t.QtyRO*1.00/t.QtyDay, 0) End) AvgQtyRO. Day la KPI so lenh sua chua trung binh moi ngay dung de SO SANH GIUA CAC DAI LY; lam tron ve 0 chu so thap phan => xuong 1,4 lenh/ngay va xuong 1,49 deu hien 1; 1,5 hien 2 => hai dai ly chenh nhau gan 50% van ra CUNG MOT CON SO",
                multiplyByOneRescuedThenThrownAway = "Tro treu: *1.00 la meo EP SANG DECIMAL de tranh chia nguyen (dung khuon an toan, doi lap voi VAT/100 o #673 va /100 o #694) â€” nhung Round(..., 0) ngay sau do VUT LUON phan thap phan vua cuu",
                positiveDivideByZeroGuardAndElseExist = "DUONG TINH: CO guard chia 0 VA co else â€” Case when t.QtyDay = 0 then 0 else â€¦ End => khong loi chia 0, khong sinh NULL. Khac han cac case thieu else o #656/#663/#667/#698",
                positiveDropBlockIsLiveAndCorrect = "DUONG TINH: khoi drop table o day DANG CHAY â€” bay dong drop table KHONG bi comment va DUNG TEN ca bay bang. DOI LAP TRUC TIEP voi #698 trong CUNG MOT FILE, noi khoi tuong tu vua bi comment vua liet ke bang cua man khac => cung file, hai ham, hai chat luong",
                dealerCodeBakedAsStringLiteral = "MA DAI LY BI BAKE THANH HANG CHUOI TRONG SELECT: '@strDealerCode' DealerCode â€” cot DealerCode KHONG lay tu du lieu ma tu tham so da Replace vao => neu bang ky chua nhieu dai ly thi MOI DONG deu mang MOT ma; va day cung la be mat TIEM SQL",
                replaceWithOneArgumentCounted = "StringUtils.Replace(strSqlGetData); GOI VOI DUNG MOT DOI SO â€” LAP LAI Y HET #698. Dem toan TERP.BizCarSv: 8 cho viet nhu vay => KHUON SAO CHEP khong phai so suat le. Ca 8 deu la LENH RONG: goi roi vut ket qua (ham tra chuoi moi, khong sua tai cho) â€” may ma vo hai vi khong co gi de thay",
                negativeIsnullOnLeftJoinsIsIntentional = "AM TINH: IsNull(f.QtyRO, 0.0) / IsNull(k.QtyDay, 0.0) tren hai left join => ky KHONG co lenh nao ra 0 thay vi NULL, dung y bao cao; va left join CON SONG (WHERE khong dung toi hai bang do)",
                fiveTemplatesWithTypo = "nguon ghep NAM template zzB_â€¦_zzE (Ser_RO_Filter, Ser_RO_RO, â€¦_GroupBy, QtyDay, QtyDay_GrouBy â€” chu y GrouBy THIEU CHU p, giu nguyen van theo luat HANG KHAC GIA TRI)",
                miniModelGap = "Mini chua co bang ky bao cao #input_tbl_ReportType (MixCode/MixName/ReportType) => port gop theo THANG hoan thanh; ghi NO",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #698 TAB: CUá»˜C Háº¸N THEO NGĂ€Y & TRáº NG THĂI `Rpt_Ser_App_GroupByDateAndStatusForTab` =====
        // Vá» bá»c `Tab/BizCarSv.Tab.Report.cs:3196-3311` (md5 `b6252dbc`) â†’ thĂ¢n tháº­t
        // `Rpt_Ser_App_GroupByDateAndStatus**X**` (`:2932-3194`, md5 `c5fdaaef`) â€” **cáº£ hai KHá»P** mĂ¡y 150.
        // WS `WSCarSvTab.asmx.cs:5870`.
        //
        // đŸ”´đŸ”´đŸ”´ **PIVOT THEO **NHĂƒN** CHá»¨ KHĂ”NG THEO MĂƒ â€” VĂ€ NHĂƒN SINH Tá»ª `case` KHĂ”NG CĂ“ `else`**:
        //     `case sa.AppStatus when '1' then N'MOITAO' when '2' then N'XACNHAN' when '3' then N'TIEPNHAN'`
        //     `when '4' then N'HUY' end as AppStatusName`   â† **khĂ´ng `else`**
        //     `pivot (sum(Qty) for **AppStatusName** in (MOITAO, XACNHAN, TIEPNHAN, HUY)) as Qty`
        //   â‡’ MĂ£ tráº¡ng thĂ¡i **ngoĂ i 1..4** â‡’ `AppStatusName` **NULL** â‡’ `PIVOT` **bá» qua** dĂ²ng NULL â‡’ **cuá»™c háº¹n cĂ³ mĂ£
        //     láº¡ BIáº¾N Máº¤T khá»i tá»•ng**, khĂ´ng lá»—i, khĂ´ng cáº£nh bĂ¡o. ÄĂ¢y lĂ  há»‡ quáº£ **cá»¥ thá»ƒ** cá»§a "case khĂ´ng `else`"
        //     (há» #656/#663/#667) â€” láº§n Ä‘áº§u tháº¥y nĂ³ ná»‘i tháº³ng vĂ o má»™t `PIVOT`.
        //   đŸ”´ VĂ  pivot theo **nhĂ£n** nghÄ©a lĂ  **Ä‘á»•i nhĂ£n = vá»¡ bĂ¡o cĂ¡o** (pháº£i sá»­a cáº£ danh sĂ¡ch `in (...)` láº«n `case`).
        // đŸ”´đŸ”´ **NHĂƒN Cá»¦A CĂ™NG Bá»˜ MĂƒ KHĂC NHAU GIá»®A HAI MĂ€N**: á»Ÿ Ä‘Ă¢y `1/2/3/4` â†’ `MOITAO/XACNHAN/TIEPNHAN/HUY`
        //   (**viáº¿t HOA, khĂ´ng dáº¥u**); á»Ÿ #684 (`Ser_App_GetX_New20190624`) cĂ¹ng bá»™ mĂ£ â†’ `Má»›i táº¡o/XĂ¡c nháº­n/Tiáº¿p nháº­n/Há»§y`
        //   (**cĂ³ dáº¥u**) â€” vĂ  á»Ÿ Ä‘Ă³ khá»‘i `case` **bá»‹ comment trá»n**. â‡’ Kháº³ng Ä‘á»‹nh láº¡i luáº­t #286: **nhĂ£n lĂ  THEO MĂ€N**,
        //     khĂ´ng cĂ³ báº£ng nhĂ£n toĂ n cá»¥c.
        // đŸ”´đŸ”´ **`inner join #input_tbl_ReportType f on (1=1)` â€” tĂ­ch Descartes trĂ¡ hĂ¬nh** (há» #659): má»—i cuá»™c háº¹n nhĂ¢n
        //   vá»›i **má»i** dĂ²ng ká»³ bĂ¡o cĂ¡o, rá»“i má»›i lá»c `t.AppDate >= f.DateTimeStart and <= f.DateTimeEnd`.
        //   â ï¸ Há»‡ quáº£ **phá»¥ thuá»™c dá»¯ liá»‡u**: cĂ¡c ká»³ **khĂ´ng chá»“ng nhau** â‡’ má»—i cuá»™c háº¹n khá»›p Ä‘Ăºng má»™t ká»³ â‡’ Ä‘Ăºng Ă½;
        //     cĂ¡c ká»³ **chá»“ng nhau** â‡’ cuá»™c háº¹n **Ä‘Æ°á»£c Ä‘áº¿m nhiá»u láº§n**. KhĂ´ng káº¿t luáº­n, tráº£ cá».
        // đŸ”´đŸ”´ **`StringUtils.Replace(strSqlGetData);` â€” Gá»ŒI Vá»I ÄĂNG Má»˜T Äá»I Sá»** â‡’ **khĂ´ng thay gĂ¬ cáº£**, má»™t lá»‡nh rá»—ng
        //   náº±m láº¡i trong mĂ£ (há» "Replace vĂ´ nghÄ©a" #669/#685).
        // đŸ”´đŸ”´ **KHá»I Dá»ŒN Báº¢NG Táº M Vá»ªA Bá» COMMENT Vá»ªA SAI TĂN Báº¢NG**: dÆ°á»›i nhĂ£n `---- Clear For Debug:` cĂ³ bá»‘n dĂ²ng
        //   `--drop table` â€” trong Ä‘Ă³ `#tbl_Ser_ReceptionF_Filter` lĂ  báº£ng **cá»§a mĂ n khĂ¡c** (chĂ©p nháº§m), cĂ²n ba báº£ng tháº­t
        //   `#tbl_Ser_App_Filter` Â· `#tbl_Ser_App_App` Â· `#tbl_Return_Pvt` **khĂ´ng cĂ³ trong danh sĂ¡ch**.
        //   â‡’ Bá» comment cÅ©ng **dá»n sai báº£ng**. (Há» #681/#693 â€” "Clear for debug" rá»“i á»Ÿ láº¡i vÄ©nh viá»…n.)
        // âª **Ă‚M TĂNH â€” má»‘c ngĂ y dĂ¹ng `convert(char(10), â€¦, 126)`** (ISO `yyyy-mm-dd`) â‡’ so **chuá»—i** váº«n Ä‘Ăºng thá»© tá»± vĂ 
        //   **khĂ´ng** dĂ­nh báº«y máº¥t-ngĂ y-cuá»‘i (#415) â€” quy Æ°á»›c â‘¡ trong bá»‘n quy Æ°á»›c Ä‘Ă£ liá»‡t kĂª á»Ÿ #673.
        app.MapGet("/api/tab/report/appointments-by-date-status", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate) =>
        {
            var qa = db.ServiceAppointments.Where(x => x.OrgId == t.OrgId);
            if (fromDate is not null) qa = qa.Where(x => x.AppFrom >= fromDate!.Value.Date);
            if (toDate is not null) qa = qa.Where(x => x.AppFrom < toDate!.Value.Date.AddDays(1));
            var apps = await qa.Select(x => new { x.AppNo, x.AppFrom, x.AppStatus }).ToListAsync();

            // Nguá»“n: case 1/2/3/4 -> MOITAO/XACNHAN/TIEPNHAN/HUY, KHĂ”NG cĂ³ else â‡’ mĂ£ láº¡ ra NULL.
            static string? AppStatusName(string? st) => st switch
            {
                "1" => "MOITAO", "2" => "XACNHAN", "3" => "TIEPNHAN", "4" => "HUY", _ => null,
            };

            var labelled = apps.Select(x => new { x.AppNo, x.AppFrom, x.AppStatus, name = AppStatusName(x.AppStatus) }).ToList();
            // Nguá»“n PIVOT theo NHĂƒN â‡’ dĂ²ng cĂ³ nhĂ£n NULL bá»‹ PIVOT bá» qua. Port Äáº¾M RIĂNG pháº§n bá»‹ bá».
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
                pivotOnLabelSoUnknownStatusVanishes = "PIVOT THEO NHAN CHU KHONG THEO MA â€” VA NHAN SINH TU case KHONG CO else: case sa.AppStatus when 1 then N MOITAO when 2 then N XACNHAN when 3 then N TIEPNHAN when 4 then N HUY end as AppStatusName (KHONG else); pivot (sum(Qty) for AppStatusName in (MOITAO, XACNHAN, TIEPNHAN, HUY)) as Qty => ma trang thai ngoai 1..4 => AppStatusName NULL => PIVOT BO QUA dong NULL => cuoc hen co ma la BIEN MAT khoi tong, khong loi khong canh bao. He qua CU THE cua case-khong-else (ho #656/#663/#667), lan dau thay no noi thang vao mot PIVOT",
                pivotByLabelMeansRenamingBreaksReport = "pivot theo NHAN nghia la DOI NHAN = VO BAO CAO (phai sua ca danh sach in (...) lan case)",
                sameCodesDifferentLabelsPerScreen = "NHAN CUA CUNG BO MA KHAC NHAU GIUA HAI MAN: o day 1/2/3/4 -> MOITAO/XACNHAN/TIEPNHAN/HUY (VIET HOA, KHONG DAU); o #684 (Ser_App_GetX_New20190624) cung bo ma -> Moi tao/Xac nhan/Tiep nhan/Huy (CO DAU) va o do khoi case BI COMMENT TRON => khang dinh lai luat #286: nhan la THEO MAN, khong co bang nhan toan cuc",
                cartesianJoinOnOneEqualsOne = "inner join #input_tbl_ReportType f on (1=1) â€” tich Descartes tra hinh (ho #659): moi cuoc hen nhan voi MOI dong ky bao cao roi moi loc t.AppDate >= f.DateTimeStart and <= f.DateTimeEnd. He qua PHU THUOC DU LIEU: cac ky KHONG chong nhau => moi cuoc hen khop dung mot ky => dung y; cac ky CHONG NHAU => cuoc hen duoc dem NHIEU LAN. Khong ket luan, tra co",
                replaceCalledWithOneArgument = "StringUtils.Replace(strSqlGetData); â€” GOI VOI DUNG MOT DOI SO => KHONG thay gi ca, mot lenh RONG nam lai trong ma (ho Replace-vo-nghia #669/#685)",
                dropBlockCommentedAndWrongTables = "KHOI DON BANG TAM VUA BI COMMENT VUA SAI TEN BANG: duoi nhan ---- Clear For Debug: co bon dong --drop table, trong do #tbl_Ser_ReceptionF_Filter la bang CUA MAN KHAC (chep nham), con ba bang that #tbl_Ser_App_Filter, #tbl_Ser_App_App, #tbl_Return_Pvt KHONG co trong danh sach => bo comment cung DON SAI BANG (ho #681/#693)",
                negativeIsoDateComparisonIsSafe = "AM TINH: moc ngay dung convert(char(10), â€¦, 126) (ISO yyyy-mm-dd) => so CHUOI van dung thu tu va KHONG dinh bay mat-ngay-cuoi (#415) â€” quy uoc 2 trong bon quy uoc da liet ke o #673",
                miniModelGap = "Mini chua co bang ky bao cao #input_tbl_ReportType (MixCode/ReportType/DateTimeStart/End) => port gop theo mot khoang ngay duy nhat; ghi NO",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #696 JOB Tá»° Äá»˜NG Gá»¬I BCBH SANG HMC `Ser_ROWarrantyReport_SendHMC_Auto` =====
        // (`BizCarSv.WarrantyReport.cs` â€” **file nĂ y Lá»†CH GIá»®A HAI MĂY**, canonical = **150** theo #42/#46.)
        // laptop `:22912-23124` md5 `7647e931` Â· **mĂ¡y 150 `:23433-23646` md5 `a459118a`** â‡’ **KHĂC NHAU**.
        // đŸ“Œ DIFF vĂ¹ng hĂ m giá»¯a hai mĂ¡y cho **Ä‘Ăºng bá»‘n** khĂ¡c biá»‡t â€” vĂ  Ä‘Ă¢y lĂ  **chi tiáº¿t cá»¥ thá»ƒ** cá»§a pháº§n chĂªnh 522
        //   dĂ²ng mĂ  #46 Ä‘Ă£ rĂ  á»Ÿ má»©c tá»•ng:
        //     â‘  `and t.WarrantyStatus = 'ACCE'`  â†’  `and t.WarrantyStatus = @strWarrantyStatus`
        //        vá»›i `TConst.Ser_WarrantyReport_Status.**Confirmed**` = **"CONF"** (`Const.Main.cs:302`)
        //        â‡’ **Ä‘á»•i háº³n á»©ng viĂªn**: báº£n cÅ© gá»­i BCBH **Ä‘Ă£ Ä‘Æ°á»£c cháº¥p thuáº­n** (`ACCE`), báº£n má»›i gá»­i BCBH
        //          **chá» HMC duyá»‡t** (`CONF`). Hai táº­p **khĂ´ng giao nhau**.
        //     â‘¡ **THĂM** `and t.WarrantySerCode in ('HMC', 'HTMV')` â‡’ lá»c thĂªm theo **hĂ£ng báº£o hĂ nh**.
        //     â‘¢ repoint `Ser_ROWarrantyReport_SendHMCX(` â†’ `Ser_ROWarrantyReport_SendHMCX_**20260227**(`
        //     â‘£ tham sá»‘ cháº¿t `//, "@strHMCApiStatus", strDealerCode` Ä‘Æ°á»£c **thay** báº±ng `@strWarrantyStatus` tháº­t.
        //   â ï¸ â‘£ Ä‘Ă¡ng ghi riĂªng: dĂ²ng bá»‹ comment truyá»n **`strDealerCode`** cho **`@strHMCApiStatus`** â€” má»™t lá»—i gĂ¡n
        //     nháº§m tham sá»‘ **suĂ½t cháº¡y**, may lĂ  Ä‘Ă£ bá»‹ comment. Port theo **báº£n 150**.
        //
        // âª **XĂC NHáº¬N PHĂT BIá»‚U 2/3 á» #695**: cáº·p thá»© ba nĂ y **KHĂ”NG** dĂ¹ng khuĂ´n `"" // strReportDateConditionList`.
        //   `_Auto` á»Ÿ Ä‘Ă¢y lĂ  **job quĂ©t theo Ä‘áº¡i lĂ½**: nháº­n `strDealerCode` (thay vĂ¬ `strROWID`), tá»± tĂ¬m danh sĂ¡ch
        //   `ROWID` cáº§n gá»­i rá»“i **láº·p tá»«ng cĂ¡i**. Cáº¥u trĂºc khĂ¡c háº³n hai cáº·p kia.
        // đŸ”´đŸ”´đŸ”´ **Cá»¬A Sá»” THá»œI GIAN `-3 NGĂ€Y -5 GIá»œ` HARDCODE TRONG C#**:
        //     `"@strApprovedDate", dtimeSys.AddDays(-3).AddHours(-5).ToString("yyyy-MM-dd")`
        //     kĂ¨m chĂº thĂ­ch `// -5 tiáº¿ng trĂ¡nh job cháº¡y lĂ¢u cháº¡y vĂ o sĂ¡ng sá»›m hĂ´m sau ==> bá» sĂ³t BCBH`
        //   â‡’ Job **chá»‰** gá»­i BCBH duyá»‡t trong **3 ngĂ y gáº§n nháº¥t**; job há»ng vĂ i ngĂ y thĂ¬ BCBH cÅ© hÆ¡n **khĂ´ng bao giá»
        //     Ä‘Æ°á»£c gá»­i láº¡i**, vĂ  khĂ´ng cĂ³ cáº£nh bĂ¡o. KhĂ´ng tham sá»‘ nĂ o chá»‰nh Ä‘Æ°á»£c cá»­a sá»• nĂ y.
        //   â ï¸ `.AddHours(-5)` rá»“i `.ToString("yyyy-MM-dd")` â‡’ trá»« 5 giá» **chá»‰ cĂ³ tĂ¡c dá»¥ng khi job cháº¡y trÆ°á»›c 5h sĂ¡ng**
        //     (vĂ¬ káº¿t quáº£ bá»‹ cáº¯t vá» ngĂ y). ChĂº thĂ­ch thá»«a nháº­n Ä‘Ăºng Ă½ Ä‘Ă³.
        // đŸ”´đŸ”´ **Äáº I LĂ TEST HARDCODE TRONG SQL Sáº¢N PHáº¨M**: `and t.DealerCode not in ('VN101') -- Äáº¡i lĂ½ idocNet Test`.
        // âª **DÆ¯Æ NG TĂNH â€” TRANSACTION THEO Tá»ªNG Báº¢N GHI, CĂ“ LĂ DO VIáº¾T RA**: `_Auto` **comment** pháº§n má»Ÿ transaction á»Ÿ
        //   Ä‘áº§u hĂ m (`//if (bNeedTransaction_Main) _dbMain.BeginTransaction();` â€¦) rá»“i **má»Ÿ láº¡i BĂN TRONG vĂ²ng láº·p**,
        //   kĂ¨m chĂº thĂ­ch `//Job cháº¡y Ä‘áº¿n BCBH nĂ o thĂ¬ xong BCBH Ä‘Ă³ luĂ´n. trĂ¡nh xá»­ lĂ½ xong háº¿t BCBH Ä‘áº¿n BCBH cuá»‘i bá»‹ lá»—i`
        //   `láº¡i rommback láº¡i háº¿t` â‡’ **thiáº¿t káº¿ cĂ³ chá»§ Ä‘Ă­ch**, khĂ´ng pháº£i sĂ³t. Äá»‘i láº­p vá»›i #693 (má»™t transaction bao trĂ¹m).
        // đŸ”´ Danh sĂ¡ch á»©ng viĂªn láº¥y báº±ng `_dbDealer.ExecQuery(...)` rá»“i `RollbackSafety(_dbDealer)` **trÆ°á»›c** vĂ²ng láº·p.
        // đŸ”´ `and (t.HMCApiStatus = 'P' or isnull(t.HMCApiStatus, '') = '')` â‡’ chá»‰ láº¥y BCBH **chÆ°a gá»­i** (`P` hoáº·c rá»—ng).
        app.MapGet("/api/report/warranty-send-hmc-auto", async (AppDbContext db, ITenantContext t,
            string? dealerCode, int? days) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "Can dealerCode â€” nguon lay danh sach theo t.DealerCode = @strDealerCode." });
            var dealer = dealerCode!.Trim().ToUpperInvariant();

            // Nguá»“n HARDCODE 3 ngĂ y (âˆ’5 giá»). Port cho chá»‰nh Ä‘Æ°á»£c nhÆ°ng máº·c Ä‘á»‹nh giá»¯ Ä‘Ăºng 3.
            var win = days is > 0 and <= 365 ? days!.Value : 3;
            var since = DateTime.Now.AddDays(-win).AddHours(-5).Date;

            var qy = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId)
                .Where(x => x.DealerCode == dealer)
                .Where(x => x.DealerCode != "VN101")                       // Ä‘áº¡i lĂ½ test, hardcode á»Ÿ nguá»“n
                .Where(x => x.HMCApiStatus == "P" || x.HMCApiStatus == "")
                // Báº£n 150 (canonical): CONF â€” chá» HMC duyá»‡t. Báº£n laptop dĂ¹ng ACCE â€” KHĂC Táº¬P.
                .Where(x => x.WarrantyStatus == "CONF")
                .Where(x => x.ApprovedDate >= since);

            var rows = await qy.Select(x => new { x.ROWNo, x.DealerCode, x.Vin, x.PlateNo, x.WarrantyType,
                                                 x.Amount, x.WarrantyStatus, x.HMCApiStatus, x.ApprovedDate }).ToListAsync();

            return Results.Ok(new
            {
                dealerCode = dealer, sinceDate = since, windowDays = win, count = rows.Count, rows,
                // ===== #696 =====
                fileDiffersBetweenMachinesCanonicalIs150 = "BizCarSv.WarrantyReport.cs LECH GIUA HAI MAY, canonical = 150 theo #42/#46: laptop :22912-23124 md5 7647e931 vs may 150 :23433-23646 md5 a459118a => KHAC NHAU. Port theo BAN 150",
                fourConcreteDiffsBetweenMachines = "DIFF vung ham giua hai may cho DUNG BON khac biet â€” chi tiet cu the cua phan chenh 522 dong ma #46 da ra o muc tong: (1) and t.WarrantyStatus = ACCE -> and t.WarrantyStatus = @strWarrantyStatus voi TConst.Ser_WarrantyReport_Status.Confirmed = CONF (Const.Main.cs:302) => DOI HAN UNG VIEN: ban cu gui BCBH DA DUOC CHAP THUAN (ACCE), ban moi gui BCBH CHO HMC DUYET (CONF), hai tap KHONG GIAO NHAU; (2) THEM and t.WarrantySerCode in (HMC, HTMV) => loc them theo hang bao hanh; (3) repoint Ser_ROWarrantyReport_SendHMCX -> â€¦SendHMCX_20260227; (4) tham so chet //, @strHMCApiStatus, strDealerCode duoc THAY bang @strWarrantyStatus that",
                commentedParamPassedWrongValue = "Dong bi comment o ban laptop truyen strDealerCode cho @strHMCApiStatus â€” mot loi gan nham tham so SUYT CHAY, may la da bi comment",
                confirmsTwoOfThreeStatementIn695 = "XAC NHAN PHAT BIEU 2/3 O #695: cap thu ba nay KHONG dung khuon \"\" // strReportDateConditionList. _Auto o day la JOB QUET THEO DAI LY: nhan strDealerCode thay vi strROWID, tu tim danh sach ROWID roi LAP TUNG CAI. Cau truc khac han hai cap kia",
                hardcodedThreeDayWindow = "CUA SO THOI GIAN -3 NGAY -5 GIO HARDCODE TRONG C#: @strApprovedDate, dtimeSys.AddDays(-3).AddHours(-5).ToString(yyyy-MM-dd) kem chu thich -5 tieng tranh job chay lau chay vao sang som hom sau ==> bo sot BCBH. Job CHI gui BCBH duyet trong 3 ngay gan nhat; job hong vai ngay thi BCBH cu hon KHONG BAO GIO duoc gui lai, khong canh bao. Khong tham so nao chinh duoc",
                minusFiveHoursOnlyMattersBeforeFiveAm = "AddHours(-5) roi ToString(yyyy-MM-dd) => tru 5 gio CHI co tac dung khi job chay truoc 5h sang (vi ket qua bi cat ve ngay); chu thich thua nhan dung y do",
                testDealerHardcodedInProductionSql = "and t.DealerCode not in (VN101) -- Dai ly idocNet Test: dai ly TEST hardcode trong SQL san pham",
                positivePerRecordTransactionWithStatedReason = "DUONG TINH: _Auto COMMENT phan mo transaction o dau ham roi MO LAI BEN TRONG vong lap, kem chu thich //Job chay den BCBH nao thi xong BCBH do luon. tranh xu ly xong het BCBH den BCBH cuoi bi loi lai rommback lai het => THIET KE CO CHU DICH, khong phai sot. Doi lap voi #693 (mot transaction bao trum)",
                candidateListReadThenRolledBack = "danh sach ung vien lay bang _dbDealer.ExecQuery(...) roi RollbackSafety(_dbDealer) TRUOC vong lap",
                onlyUnsentClaims = "and (t.HMCApiStatus = P or isnull(t.HMCApiStatus, '') = '') => chi lay BCBH CHUA GUI (P hoac rong)",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #695 CHI TIáº¾T ÄÆ N Äáº¶T PT Gá»¬I HMC â€” há» `Rpt_DMSSer_PartsOrderDetail_*` =====
        // (`BizCarSv.Report.Special.Warranty.cs`) md5: `_PartGetX` `7dd4570e` Â· `_SendHMC` `221f3995` Â·
        // `_SendHMC_Auto` `e452137b` â€” **cáº£ ba KHá»P** mĂ¡y 150.
        //
        // đŸ”´đŸ”´đŸ”´ **"Báº¢N _Auto Bá» TRá»NG Bá»˜ Lá»ŒC NGĂ€Y" LĂ€ KHUĂ”N MáºªU, KHĂ”NG PHáº¢I Lá»–I Láºº** â€” nay Ä‘áº¿m Ä‘Æ°á»£c:
        //   đŸ“Œ CĂ³ **ba** cáº·p `_SendHMC` / `_SendHMC_Auto` trong há»‡: `Rpt_DMSSer_**DealerNetPrice**_*` (#694) Â·
        //     `Rpt_DMSSer_**PartsOrderDetail**_*` (hĂ m nĂ y) Â· `**Ser_ROWarrantyReport**_*`.
        //   đŸ“Œ Chuá»—i `"" // strReportDateConditionList` xuáº¥t hiá»‡n **2** láº§n, **cáº£ hai** trong file nĂ y â‡’ **2/3 cáº·p**
        //     bá» lá»c ngĂ y á»Ÿ báº£n tá»± Ä‘á»™ng; cáº·p `Ser_ROWarrantyReport` **khĂ´ng** dĂ¹ng cĂ¡ch Ä‘Ă³ (pháº£i kiá»ƒm riĂªng).
        //   â‡’ PhĂ¡t biá»ƒu Ä‘Ăºng: **hai** luá»“ng gá»­i HMC tá»± Ä‘á»™ng gá»­i **toĂ n bá»™ lá»‹ch sá»­**, khĂ´ng pháº£i "má»i luá»“ng".
        // đŸ”´đŸ”´đŸ”´ **BA CĂ”NG THá»¨C TIá»€N CHá»’NG LĂN NHAU, HAI Bá» COMMENT â€” VĂ€ Cáº¢ BA KHĂC NHAU** (luáº­t "port dĂ²ng ACTIVE"):
        //     `--, isnull(f.Price, 0) * isnull(f.VAT, 0) PriceVAT`              â† Price **Ă—** VAT (khĂ´ng pháº£i `1+VAT`)
        //     `--, cast(isnull(ROUND(f.UPAfterDc / 100, 0), 0) as int) * (1 + isnull(f.VAT, 0)) PriceVAT`
        //     `, cast(ROUND(isnull(f.UPAfterDc, 0) * 0.01 , 0) as int) PriceVAT`   â† **ÄANG CHáº Y**
        //   đŸ”´ **Cá»™t tĂªn `PriceVAT` nhÆ°ng cĂ´ng thá»©c ÄANG CHáº Y KHĂ”NG cĂ³ VAT** â€” váº¿ `* (1 + VAT)` chá»‰ cĂ³ á»Ÿ dĂ²ng **Ä‘Ă£ bá»‹
        //     comment**. TĂªn cá»™t nĂ³i dá»‘i; ai Ä‘á»c tĂªn rá»“i suy nghiá»‡p vá»¥ sáº½ sai.
        //   âª **DÆ¯Æ NG TĂNH nhá»**: dĂ²ng Ä‘ang cháº¡y dĂ¹ng `* 0.01` thay cho `/ 100` â‡’ **trĂ¡nh Ä‘Æ°á»£c báº«y chia nguyĂªn** mĂ  dĂ²ng
        //     bá»‹ comment máº¯c pháº£i (há» `VAT/100` á»Ÿ #673 vĂ  `/100` á»Ÿ #694). CĂ¹ng má»™t tĂ¡c giáº£, hai cĂ¡ch viáº¿t, má»™t an toĂ n hÆ¡n.
        // đŸ”´đŸ”´ **HAI Cá»˜T GIĂ KHĂC NHAU TRONG CĂ™NG Má»˜T `SELECT`**: `PriceVAT` tĂ­nh tá»« `f.**UPAfterDc**` (Ä‘Æ¡n giĂ¡ **sau**
        //   chiáº¿t kháº¥u) cĂ²n `Amount` tĂ­nh tá»« `isnull(f.**Price**, 0) * (1 + isnull(f.VAT, 0))` â‡’ **`Amount` CĂ“ VAT,
        //   `PriceVAT` KHĂ”NG cĂ³ VAT** â€” ngÆ°á»£c hoĂ n toĂ n vá»›i tĂªn hai cá»™t.
        // đŸ”´đŸ”´ **Bá»N Háº°NG NGHIá»†P Vá»¤ Cá»¨NG TRONG `WHERE`**, khĂ´ng tham sá»‘ nĂ o báº­t/táº¯t Ä‘Æ°á»£c:
        //     `and t.OrderPartType = 'TST'` Â· `and t.DeliveryFormCode = '2'` Â· `and t.SupplierStatus in ('2','4')`
        //     `and **f.QtyAppr = f.QtyOrd**`
        //   đŸ”´ Váº¿ cuá»‘i lĂ  **bá»™ lá»c nghiá»‡p vá»¥ náº·ng nháº¥t**: chá»‰ gá»­i HMC nhá»¯ng dĂ²ng Ä‘Æ°á»£c duyá»‡t **ÄĂNG Báº°NG** sá»‘ Ä‘áº·t
        //     â‡’ Ä‘Æ¡n **duyá»‡t thiáº¿u** (`QtyAppr < QtyOrd`) **khĂ´ng bao giá»** Ä‘Æ°á»£c gá»­i, vĂ  khĂ´ng cĂ³ cáº£nh bĂ¡o nĂ o.
        //   đŸ“Œ Háº±ng Ä‘Ă£ tra: `TConst.OrderPartType` = `"TST"`/`"OTHER"`; `TConst.SupplierStatus` (`Const.Main.cs:544`)
        //     `"1"` chá» duyá»‡t Â· `"2"` Ä‘Ă£ duyá»‡t chá» hoĂ n â‡’ `in ('2','4')` lĂ  **hai** tráº¡ng thĂ¡i phĂ­a NCC.
        // âª **DÆ¯Æ NG TĂNH â€” anti-join CĂ“ CHá»¦ ÄĂCH**: `left join Rpt_PartsOrderDetail_Part rpodp on â€¦ + and
        //   rpodp.OrderPartNo is null -- ChÆ°a tĂ¹ng gá»­i HMC` â‡’ chá»‰ láº¥y Ä‘Æ¡n **chÆ°a tá»«ng gá»­i**; nguá»“n **cĂ³ chĂº thĂ­ch rĂµ**
        //   (gĂµ sai "tĂ¹ng"/"tá»«ng", vĂ´ háº¡i). KhĂ¡c #659 nÆ¡i `IS NULL` **má»Ÿ toang** bá»™ lá»c.
        app.MapGet("/api/report/parts-order-detail-to-hmc", async (AppDbContext db, ITenantContext t,
            DateTime? reportDateFrom, DateTime? reportDateTo, bool auto = false) =>
        {
            // NhÆ° #694: báº£n _Auto cá»§a nguá»“n truyá»n chuá»—i rá»—ng cho bá»™ lá»c ngĂ y â‡’ khĂ´ng lá»c.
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

            // Nguá»“n: and f.QtyAppr = f.QtyOrd â€” CHá»ˆ dĂ²ng duyá»‡t ÄĂNG Báº°NG sá»‘ Ä‘áº·t má»›i Ä‘Æ°á»£c gá»­i.
            var eligible = lines.Where(x => x.QtyAppr != null && x.QtyAppr == x.OrderQty).ToList();
            var droppedByPartialApproval = lines.Count - eligible.Count;

            // #989 TRáº¢ Ná»¢ `miniModelGap`: báº£ng `RptPartsOrderDetailPart` (~Rpt_PartsOrderDetail_Part, thĂªm á»Ÿ #983)
            // nay Ä‘Ă£ cĂ³ â€” Ă¡p ÄĂNG anti-join nguá»“n (rpodp.OrderPartNo is null -- ChÆ°a tá»«ng gá»­i HMC), khoĂ¡ (OrderSuppierNo, PartID).
            var sentKeys = (await db.RptPartsOrderDetailParts.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Select(x => (x.OrderPartNo, x.PartID)).ToHashSet();
            var notYetSent = eligible.Where(x => !sentKeys.Contains((orderById[x.OrderPartId].OrderSuppierNo ?? "", x.PartID ?? ""))).ToList();
            var droppedAsAlreadySent = eligible.Count - notYetSent.Count;

            var rows = notYetSent.Select(x =>
            {
                var o = orderById[x.OrderPartId];
                return new
                {
                    orderPartNo = o.OrderSuppierNo,          // nguá»“n Ä‘áº·t tĂªn: OrderSuppierNo AS OrderPartNo
                    x.PartID, x.PartCode, x.PartName, x.Unit, o.DealerCode,
                    approvedDate = o.ApprovedDate, o.OrderPartType,
                    quantity = x.QtyAppr,
                    // DĂ²ng ÄANG CHáº Y cá»§a nguá»“n: cast(ROUND(isnull(UPAfterDc,0) * 0.01, 0) as int) â€” KHĂ”NG nhĂ¢n (1+VAT).
                    priceVat = (int)Math.Round((x.UPAfterDc ?? 0m) * 0.01m, 0, MidpointRounding.AwayFromZero),
                    // Cá»™t Amount cá»§a nguá»“n dĂ¹ng Cá»˜T GIĂ KHĂC (Price) vĂ  CĂ“ nhĂ¢n (1+VAT).
                    amount = x.Price * (1 + (x.VAT ?? 0m)),
                };
            }).OrderBy(x => x.orderPartNo).ThenBy(x => x.PartCode).ToList();

            return Results.Ok(new
            {
                auto, fromDate = from, toDate = to, count = rows.Count, rows,
                droppedByPartialApproval, droppedAsAlreadySent,
                // ===== #695 =====
                autoVariantPatternCounted = "BAN _Auto BO TRONG BO LOC NGAY LA KHUON MAU KHONG PHAI LOI LE: co BA cap _SendHMC/_SendHMC_Auto trong he (Rpt_DMSSer_DealerNetPrice_* #694, Rpt_DMSSer_PartsOrderDetail_* ham nay, Ser_ROWarrantyReport_*). Chuoi \"\" // strReportDateConditionList xuat hien 2 lan, ca hai trong file nay => 2/3 cap bo loc ngay o ban tu dong; cap Ser_ROWarrantyReport KHONG dung cach do (phai kiem rieng). Phat bieu dung: HAI luong gui HMC tu dong gui toan bo lich su, khong phai moi luong",
                threeMoneyFormulasStackedTwoCommented = "BA CONG THUC TIEN CHONG LEN NHAU, HAI BI COMMENT â€” VA CA BA KHAC NHAU: (1) --, isnull(f.Price,0) * isnull(f.VAT,0) PriceVAT (Price NHAN VAT, khong phai 1+VAT); (2) --, cast(isnull(ROUND(f.UPAfterDc / 100, 0), 0) as int) * (1 + isnull(f.VAT,0)) PriceVAT; (3) DANG CHAY: , cast(ROUND(isnull(f.UPAfterDc,0) * 0.01, 0) as int) PriceVAT",
                columnNamedPriceVatHasNoVatInTheActiveFormula = "COT TEN PriceVAT NHUNG CONG THUC DANG CHAY KHONG CO VAT â€” ve * (1 + VAT) chi co o dong DA BI COMMENT. Ten cot noi doi; ai doc ten roi suy nghiep vu se sai",
                positiveActiveLineAvoidsIntegerDivision = "DUONG TINH nho: dong dang chay dung * 0.01 thay cho / 100 => TRANH duoc bay chia nguyen ma dong bi comment mac phai (ho VAT/100 o #673 va /100 o #694). Cung mot tac gia, hai cach viet, mot an toan hon",
                twoDifferentPriceColumnsInOneSelect = "HAI COT GIA KHAC NHAU TRONG CUNG MOT SELECT: PriceVAT tinh tu f.UPAfterDc (don gia SAU chiet khau) con Amount tinh tu isnull(f.Price,0) * (1 + isnull(f.VAT,0)) => Amount CO VAT, PriceVAT KHONG co VAT â€” nguoc hoan toan voi ten hai cot",
                fourHardcodedBusinessFilters = "BON HANG NGHIEP VU CUNG TRONG WHERE, khong tham so nao bat/tat duoc: and t.OrderPartType = TST; and t.DeliveryFormCode = 2; and t.SupplierStatus in (2,4); and f.QtyAppr = f.QtyOrd",
                partialApprovalNeverSentToHmc = "Ve cuoi la bo loc nghiep vu NANG NHAT: chi gui HMC nhung dong duoc duyet DUNG BANG so dat => don DUYET THIEU (QtyAppr < QtyOrd) KHONG BAO GIO duoc gui, va khong co canh bao nao. Port dem droppedByPartialApproval",
                constantsResolved = "TConst.OrderPartType = TST/OTHER; TConst.SupplierStatus (Const.Main.cs:544) 1 cho duyet, 2 da duyet cho hoan => in (2,4) la HAI trang thai phia NCC",
                positiveAntiJoinIsIntentional = "DUONG TINH: left join Rpt_PartsOrderDetail_Part rpodp on â€¦ + and rpodp.OrderPartNo is null -- Chua tung gui HMC => chi lay don CHUA TUNG GUI; nguon CO CHU THICH RO (go sai tung/tung, vo hai). Khac #659 noi IS NULL MO TOANG bo loc",
                miniModelGapPaidAt989 = "#989 TRA NO: bang RptPartsOrderDetailPart da them o #983 â€” endpoint nay nay loc DUNG chua-tung-gui qua khoa (OrderSuppierNo, PartID), dem rieng droppedAsAlreadySent.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #694 GIĂ NET Äáº I LĂ Gá»¬I HMC â€” há» `Rpt_DMSSer_DealerNetPrice_*` (4 hĂ m + 2 hĂ m X) =====
        // (`BizCarSv.Report.Special.Warranty.cs`) md5: `_LastGet` `c1cad121` Â· `_PartGet` `88f11903` Â·
        // `_SendHMC` `7c685999` Â· `_SendHMC_Auto` `b12f7ae9` Â· `_LastGetX` `d793579c` Â· `_PartGetX` `1c59d669`
        // â€” **cáº£ sĂ¡u KHá»P** mĂ¡y 150. WS `WSCarSv.asmx.cs:33794/33823/33853/33932`.
        //
        // đŸ”´đŸ”´đŸ”´ **Báº¢N Tá»° Äá»˜NG Gá»¬I HMC Bá» TRá»NG Bá»˜ Lá»ŒC NGĂ€Y â‡’ Gá»¬I TOĂ€N Bá»˜ Lá»CH Sá»¬**:
        //   DIFF `_SendHMC` â†” `_SendHMC_Auto` (luáº­t #414) cho khĂ¡c biá»‡t **gá»n Ä‘Ăºng má»™t dĂ²ng nghiá»‡p vá»¥**:
        //     `_SendHMC`      : `, strReportDateConditionList`   (nháº­n tham sá»‘ tá»« ngÆ°á»i dĂ¹ng)
        //     `_SendHMC_Auto` : `, "" // strReportDateConditionList`  â† **truyá»n chuá»—i rá»—ng**
        //   VĂ  trong `â€¦PartGetX`: `BuildClause("and", "t.LUDTime", strReportDateConditionList, "@p", â€¦)` â€” chuá»—i rá»—ng
        //   â‡’ `BuildClause` **khĂ´ng sinh gĂ¬** (#410) â‡’ **khĂ´ng lá»c ngĂ y** â‡’ báº£n cháº¡y tá»± Ä‘á»™ng gá»­i HMC **má»i phá»¥ tĂ¹ng cĂ³
        //   giĂ¡ thay Ä‘á»•i tá»« trÆ°á»›c tá»›i nay**, khĂ´ng giá»›i háº¡n ká»³. Báº£n tay thĂ¬ cĂ³ lá»c.
        //   â‡’ ÄĂ¢y lĂ  ca **#410 gĂ¢y háº­u quáº£ NGHIá»†P Vá»¤**, khĂ´ng pháº£i chá»‰ "Ä‘iá»u kiá»‡n bá»‹ bá»": nĂ³ biáº¿n má»™t láº§n gá»­i Ä‘á»‹nh ká»³
        //     thĂ nh má»™t láº§n gá»­i **toĂ n bá»™ lá»‹ch sá»­ giĂ¡**.
        // đŸ”´đŸ”´đŸ”´ **BA Táº¦NG BIáº¾N Äá»”I Sá» TIá»€N TRĂN Má»˜T Cá»˜T** (luáº­t #408 â€” liá»‡t kĂª **má»i** phĂ©p lĂ m trĂ²n):
        //     `cast(isnull(ROUND(t.TSTWarrantyPrice **/ 100**, 0), 0) as **int**) TSTPrice`
        //   â‘  **chia 100** â€” náº¿u `TSTWarrantyPrice` lĂ  kiá»ƒu **nguyĂªn** thĂ¬ Ä‘Ă¢y lĂ  **chia nguyĂªn** (Ä‘Ăºng há» `VAT/100`
        //     á»Ÿ #673) â‡’ máº¥t pháº§n láº» **trÆ°á»›c** khi lĂ m trĂ²n; khĂ´ng kiá»ƒm chá»©ng Ä‘Æ°á»£c kiá»ƒu cá»™t tá»« source.
        //   â‘¡ `ROUND(â€¦, 0)` â€” T-SQL lĂ m trĂ²n **ra xa sá»‘ 0** (khĂ¡c `Convert.ToInt32` cá»§a C# vá»‘n ties-to-EVEN, #408).
        //   â‘¢ `cast(â€¦ as **int**)` â€” **trĂ n á»Ÿ 2.147.483.647**; Ä‘Ă¢y lĂ  **tiá»n**.
        //   đŸ”´ VĂ  **tĂªn cá»™t Ä‘Ă­ch â‰  tĂªn cá»™t nguá»“n**: `TSTWarrantyPrice` (giĂ¡ **báº£o hĂ nh**) Ä‘Æ°á»£c gĂ¡n vĂ o `TSTPrice`
        //     (giĂ¡ **bĂ¡n**) â‡’ hai khĂ¡i niá»‡m khĂ¡c nhau mang cĂ¹ng má»™t tĂªn á»Ÿ Ä‘áº§u ra.
        // đŸ”´đŸ”´đŸ”´ **`_LastGetX` Láº¤Y `MAX(RptID)` TOĂ€N Báº¢NG, KHĂ”NG CĂ“ `WHERE` NĂ€O**:
        //     `select MAX(t.RptID) RptID into #tbl_Rpt_DealerNetPrice from Rpt_DealerNetPrice t **;**` (háº¿t cĂ¢u)
        //   â‡’ "láº§n gá»­i gáº§n nháº¥t" lĂ  **cá»§a toĂ n há»‡**, khĂ´ng pháº£i cá»§a Ä‘áº¡i lĂ½/ká»³ Ä‘ang xem. Rá»“i `select **t.*** from
        //     Rpt_DealerNetPrice t inner join â€¦` â‡’ Ä‘á»•i schema lĂ  Ä‘á»•i há»£p Ä‘á»“ng API.
        // âª **DÆ¯Æ NG TĂNH â€” `left join` + `OR â€¦ IS NULL` á»Ÿ Ä‘Ă¢y LĂ€ CHá»¦ ÄĂCH, khĂ´ng pháº£i báº«y #659**:
        //     `left join TST_Mst_Part_DNP f on t.TSTPartCode = f.TSTPartCode` + `and (f.TSTPartCode is null or`
        //     `t.TSTWarrantyPrice <> f.TSTWarrantyPrice)` â‡’ nghÄ©a Ä‘Ăºng lĂ  **"chÆ°a tá»«ng gá»­i HOáº¶C giĂ¡ Ä‘Ă£ Ä‘á»•i"**.
        //   KhĂ¡c #659 (á»Ÿ Ä‘Ă³ `IS NULL` **má»Ÿ toang** bá»™ lá»c chiáº¿n dá»‹ch). â‡’ CĂ¹ng má»™t hĂ¬nh dáº¡ng, **hai Ă½ nghÄ©a ngÆ°á»£c nhau**;
        //     pháº£i há»i *"NULL á»Ÿ Ä‘Ă¢y nghÄ©a lĂ  chÆ°a-cĂ³-DĂ’NG, vĂ  chÆ°a-cĂ³-dĂ²ng cĂ³ pháº£i Ä‘iá»u mĂ¬nh MUá»N láº¥y khĂ´ng?"*.
        // đŸ”´ `and isnull(t.TSTWarrantyPrice, 0.0) > 0` â‡’ phá»¥ tĂ¹ng **giĂ¡ 0 hoáº·c NULL bá»‹ loáº¡i** khá»i Ä‘á»£t gá»­i.
        // đŸ”´ **TĂªn báº£ng káº¿t quáº£ bá»‹ Bá» TRá»NG**: `//dsGetData.Tables[0].TableName = strFunctionName;` **bá»‹ comment**
        //   â‡’ client pháº£i tra theo **chá»‰ sá»‘ báº£ng**, khĂ´ng theo tĂªn (khĂ¡c #683/#685 nÆ¡i tĂªn Ä‘Æ°á»£c Ä‘áº·t).
        // đŸ”´ `myDebug_SaveSql(...)` trong `â€¦PartGetX` **bá»‹ comment trá»n khá»‘i** â‡’ hĂ m nĂ y **khĂ´ng ghi láº¡i SQL** khi báº­t
        //   cháº¿ Ä‘á»™ debug, khĂ¡c háº§u háº¿t hĂ m khĂ¡c. KhĂ³ cháº©n Ä‘oĂ¡n khi sá»‘ liá»‡u sai.
        app.MapGet("/api/report/dealer-net-price-to-hmc", async (AppDbContext db, ITenantContext t,
            DateTime? reportDateFrom, DateTime? reportDateTo, bool auto = false) =>
        {
            // Báº£n _Auto cá»§a nguá»“n TRUYá»€N CHUá»–I Rá»–NG cho bá»™ lá»c ngĂ y â‡’ khĂ´ng lá»c. Port tĂ¡i hiá»‡n báº±ng cá» `auto`.
            var from = auto ? (DateTime?)null : reportDateFrom;
            var to = auto ? (DateTime?)null : reportDateTo;

            var qp = db.TstParts.Where(x => x.OrgId == t.OrgId);
            if (from is not null) qp = qp.Where(x => x.LUDTime >= from!.Value.Date);
            if (to is not null) qp = qp.Where(x => x.LUDTime < to!.Value.Date.AddDays(1));

            var parts = await qp.Select(x => new { x.TSTPartCode, x.VieName, x.VieNameHTC, x.Unit, x.VAT,
                                                  x.TSTPrice, x.TSTPriceBefore, x.TSTCost, x.DateEffect, x.LUDTime })
                .ToListAsync();
            // #988: TRáº¢ Ná»¢ `miniModelGap` â€” báº£ng `TST_Mst_Part_DNP` (Mini: `TstMstPartDnp`, thĂªm á»Ÿ #982) nay Ä‘Ă£ cĂ³,
            // dĂ¹ng ÄĂNG Ä‘iá»u kiá»‡n nguá»“n (`f.TSTPartCode is null or t.TSTWarrantyPrice <> f.TSTWarrantyPrice`) thay
            // cho phĂ©p so táº¡m báº±ng `TSTPriceBefore`.
            var dnpCache = (await db.TstMstPartDnps.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => x.TSTPartCode).ToDictionary(g => g.Key, g => g.First());

            // Nguá»“n: loáº¡i giĂ¡ 0/NULL, vĂ  chá»‰ láº¥y dĂ²ng CHÆ¯A Gá»¬I hoáº·c GIĂ ÄĂƒ Äá»”I (so vá»›i báº£ng DNP).
            var rows = parts.Where(x => x.TSTPrice > 0m)
                .Where(x => !dnpCache.TryGetValue(x.TSTPartCode, out var d) || d.TSTWarrantyPrice != x.TSTPrice)
                .Select(x => new
                {
                    x.TSTPartCode, x.VieName, x.VieNameHTC, x.Unit, x.VAT, x.DateEffect, x.LUDTime,
                    tstWarrantyPrice = x.TSTPrice,
                    // Nguá»“n: cast(isnull(ROUND(TSTWarrantyPrice / 100, 0), 0) as int). Giá»¯ 1:1 cĂ´ng thá»©c.
                    tstPriceSentToHmc = (int)Math.Round(x.TSTPrice / 100m, 0, MidpointRounding.AwayFromZero),
                    overflowsInt32 = x.TSTPrice / 100m > int.MaxValue,
                })
                .OrderBy(x => x.TSTPartCode).ToList();

            return Results.Ok(new
            {
                auto, fromDate = from, toDate = to, count = rows.Count, rows,
                int32OverflowRows = rows.Count(x => x.overflowsInt32),
                // ===== #694 =====
                autoVariantSendsEverythingBecauseDateFilterIsEmptied = "BAN TU DONG GUI HMC BO TRONG BO LOC NGAY => GUI TOAN BO LICH SU: DIFF _SendHMC vs _SendHMC_Auto (luat #414) cho khac biet gon dung mot dong nghiep vu â€” _SendHMC nhan , strReportDateConditionList (tham so nguoi dung), _SendHMC_Auto truyen , \"\" // strReportDateConditionList (CHUOI RONG). Trong â€¦PartGetX: BuildClause(and, t.LUDTime, strReportDateConditionList, @p, â€¦) â€” chuoi rong => BuildClause KHONG SINH GI (#410) => KHONG loc ngay => ban chay tu dong gui HMC MOI phu tung co gia thay doi TU TRUOC TOI NAY, khong gioi han ky; ban tay thi co loc. Day la ca #410 gay hau qua NGHIEP VU: bien mot lan gui dinh ky thanh mot lan gui TOAN BO LICH SU GIA",
                threeRoundingLayersOnOneMoneyColumn = "BA TANG BIEN DOI SO TIEN TREN MOT COT (luat #408): cast(isnull(ROUND(t.TSTWarrantyPrice / 100, 0), 0) as int) TSTPrice. (1) CHIA 100 â€” neu TSTWarrantyPrice la kieu NGUYEN thi day la CHIA NGUYEN (dung ho VAT/100 o #673) => mat phan le TRUOC khi lam tron; khong kiem chung duoc kieu cot tu source. (2) ROUND(â€¦, 0) â€” T-SQL lam tron RA XA SO 0, khac Convert.ToInt32 cua C# von ties-to-EVEN (#408). (3) cast(â€¦ as int) â€” TRAN o 2147483647, day la TIEN",
                targetColumnNameDiffersFromSource = "TEN COT DICH KHAC TEN COT NGUON: TSTWarrantyPrice (gia BAO HANH) duoc gan vao TSTPrice (gia BAN) => hai khai niem khac nhau mang cung mot ten o dau ra",
                lastGetTakesMaxRptIdOverWholeTable = "_LastGetX LAY MAX(RptID) TOAN BANG, KHONG CO WHERE NAO: select MAX(t.RptID) RptID into #tbl_Rpt_DealerNetPrice from Rpt_DealerNetPrice t ; (het cau) => lan gui gan nhat la CUA TOAN HE, khong phai cua dai ly/ky dang xem. Roi select t.* from Rpt_DealerNetPrice t inner join â€¦ => doi schema la doi hop dong API",
                positiveLeftJoinOrIsNullIsIntentionalHere = "DUONG TINH: left join TST_Mst_Part_DNP f on t.TSTPartCode = f.TSTPartCode + and (f.TSTPartCode is null or t.TSTWarrantyPrice <> f.TSTWarrantyPrice) => nghia DUNG la CHUA TUNG GUI HOAC GIA DA DOI. Khac #659 (o do IS NULL MO TOANG bo loc chien dich) => cung mot hinh dang, HAI Y NGHIA NGUOC NHAU; phai hoi NULL o day nghia la chua-co-DONG, va chua-co-dong co phai dieu minh MUON lay khong",
                zeroPriceExcluded = "and isnull(t.TSTWarrantyPrice, 0.0) > 0 => phu tung gia 0 hoac NULL BI LOAI khoi dot gui",
                resultTableNameLeftUnset = "TEN BANG KET QUA BI BO TRONG: //dsGetData.Tables[0].TableName = strFunctionName; BI COMMENT => client phai tra theo CHI SO bang, khong theo ten (khac #683/#685 noi ten duoc dat)",
                debugSqlLoggingCommentedOut = "myDebug_SaveSql(...) trong â€¦PartGetX BI COMMENT tron khoi => ham nay KHONG ghi lai SQL khi bat che do debug, khac hau het ham khac => kho chan doan khi so lieu sai",
                miniModelGapPaidAt988 = "#988 TRA NO: bang TstMstPartDnp (~TST_Mst_Part_DNP) + RptDealerNetPrice da duoc them o #982 â€” endpoint nay nay dung DUNG dieu kien nguon (f.TSTPartCode is null or t.TSTWarrantyPrice <> f.TSTWarrantyPrice) thay vi so tam qua TSTPriceBefore.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #693 TST TRáº¢ GIĂ Vá»€ â€” `Req_PartPrice_UpdTST` (`BizCarSv.SuggestPrice.cs:1536-1660`) =====
        // Vá» bá»c md5 `da74e92e` â†’ thĂ¢n tháº­t `Req_PartPrice_UpdTST**X**` (`:1662-2042`, md5 `f988148d`)
        // â€” **cáº£ hai KHá»P** mĂ¡y 150. WS `WSCarSv.asmx.cs:39093` gá»i báº±ng `WSReturn(...)`, **khĂ´ng** `MyDSEncode`
        // (má»™t trong **20** phÆ°Æ¡ng thá»©c WS khĂ´ng bá»c, xem #676). ÄĂ¢y lĂ  **chiá»u VĂ€O**: hĂ£ng TST tráº£ giĂ¡ vá» DMS.
        // #238/#241 Ä‘Ă£ port chiá»u **Ä‘i** (`_Save`, `_SentTST`); chiá»u **vá»** thĂ¬ chÆ°a.
        //
        // đŸ”´đŸ”´đŸ”´ **CA THá»¨ MÆ¯á»œI BA Cá»¦A Lá»P "GHI NHIá»€U CSDL" â€” VĂ€ LĂ€ CA RĂ• NHáº¤T**: cĂ¹ng **má»™t chuá»—i SQL** cháº¡y tuáº§n tá»±
        //   trĂªn **ba** CSDL: `DataSet dsExec = _dbMain.ExecQuery(strSqlExec);` Â·
        //   `DataSet dsExecWH = _dbWH.ExecQuery(strSqlExec);` Â· `if (!bIsWSMain) { _dbDealer.ExecQuery(strSqlExec); }`
        //   Ba `CommitSafety` **rá»i nhau** á»Ÿ vá» bá»c â‡’ **khĂ´ng pháº£i giao dá»‹ch phĂ¢n tĂ¡n**: `_dbWH` lá»—i sau khi `_dbMain`
        //   Ä‘Ă£ commit thĂ¬ Main **Ä‘Ă£ ghi**, WH **chÆ°a** â‡’ **lá»‡ch vÄ©nh viá»…n**, khĂ´ng cĂ³ Ä‘Æ°á»ng lĂ¹i.
        // đŸ”´đŸ”´đŸ”´ **GHI VĂ€ COMMIT Cá»¦A CSDL THá»¨ BA DO HAI Cá»œ KHĂC NHAU ÄIá»€U KHIá»‚N**:
        //   Â· **ghi**    âŸµ `if (!bIsWSMain)`            (ba chá»— trong `â€¦UpdTSTX`: dĂ²ng 136, 273, 370 cá»§a vĂ¹ng hĂ m)
        //   Â· **má»Ÿ/commit/rollback transaction** âŸµ `if (bNeedTransaction_Dealer)` (á»Ÿ vá» bá»c)
        //   đŸ“Œ `â€¦UpdTSTX` **nháº­n cáº£ hai** cá» lĂ m tham sá»‘ nhÆ°ng **chá»‰ dĂ¹ng `bIsWSMain`** Ä‘á»ƒ cháº·n ghi.
        //   â‡’ Bá»‘n tá»• há»£p, **hai** trong Ä‘Ă³ sai:
        //     Â· `bIsWSMain=false` **+** `bNeedTransaction_Dealer=false` â‡’ **GHI mĂ  KHĂ”NG cĂ³ transaction** (auto-commit,
        //       khĂ´ng rollback cĂ¹ng hai DB kia);
        //     Â· `bIsWSMain=true`  **+** `bNeedTransaction_Dealer=true`  â‡’ **má»Ÿ vĂ  commit má»™t transaction Rá»–NG**.
        //   â‡’ Ná»‘i tiáº¿p #690 (á»Ÿ Ä‘Ă³ Ä‘iá»u kiá»‡n ghi DB thá»© ba lĂ  **cá» transaction**); á»Ÿ Ä‘Ă¢y tá»‡ hÆ¡n: **hai cá» khĂ¡c nhau**
        //     cho **cĂ¹ng má»™t CSDL**.
        // đŸ”´đŸ”´ **`CommitSafety(_dbMain)` vĂ  `CommitSafety(_dbWH)` lĂ  VĂ” ÄIá»€U KIá»†N**, chá»‰ `_dbDealer` má»›i cĂ³ `if`
        //   â‡’ ba CSDL, **hai quy táº¯c commit khĂ¡c nhau** trong cĂ¹ng má»™t hĂ m.
        // đŸ”´ ThĂ¢n `â€¦UpdTSTX` cĂ³ `#region // Clear for debug` â€” khá»‘i dá»n báº£ng táº¡m Ä‘áº·t tĂªn "for debug" (há» #681: cĂ¡c cĂ¢u
        //   `--select null tbl_â€¦` vĂ  `--drop table` bá»‹ comment "Ä‘á»ƒ debug" rá»“i á»Ÿ láº¡i vÄ©nh viá»…n).
        // đŸ“Œ Nguá»“n cĂ²n `#region // Ser_OrderComplain` **bĂªn trong** hĂ m cáº­p nháº­t giĂ¡ â‡’ TST tráº£ giĂ¡ vá» **kĂ©o theo** ghi
        //   khiáº¿u náº¡i Ä‘Æ¡n hĂ ng â€” má»™t side-effect khĂ´ng náº±m trong tĂªn hĂ m.
        app.MapPost("/api/reqpartprices/{no}/tst-reply", async (string no, ReqPartPriceTstReplyDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var reqNo = no.Trim();
            var req = await db.ReqPartPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqNo == reqNo);
            if (req is null) return Results.NotFound(new { error = "Khong tim thay yeu cau bao gia.", reqNo });

            // Nguá»“n cáº­p nháº­t header: TSTReqPartPriceID Â· TSTSentDate Â· TSTReqPartPriceStatus.
            if (!string.IsNullOrWhiteSpace(dto.TSTReqPartPriceID)) req.TSTReqPartPriceID = dto.TSTReqPartPriceID!.Trim();
            if (dto.TSTSentDate is not null) req.TSTSentDate = dto.TSTSentDate;
            if (!string.IsNullOrWhiteSpace(dto.TSTStatus)) req.TSTStatus = dto.TSTStatus!.Trim();

            // â€¦vĂ  cĂ¡c dĂ²ng: giĂ¡ TST tráº£ vá» theo mĂ£ phá»¥ tĂ¹ng.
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
                thirteenthMultiDbWriteCaseAndTheClearest = "CA THU MUOI BA CUA LOP GHI NHIEU CSDL â€” VA LA CA RO NHAT: cung MOT chuoi SQL chay tuan tu tren BA CSDL: DataSet dsExec = _dbMain.ExecQuery(strSqlExec); DataSet dsExecWH = _dbWH.ExecQuery(strSqlExec); if (!bIsWSMain) { _dbDealer.ExecQuery(strSqlExec); }. Ba CommitSafety ROI NHAU o vo boc => KHONG phai giao dich phan tan: _dbWH loi sau khi _dbMain da commit thi Main DA GHI, WH CHUA => LECH VINH VIEN, khong co duong lui",
                // đŸ”´đŸ”´đŸ”´ #696 RĂT Láº I phĂ¡t hiá»‡n nĂ y cá»§a #693 â€” TĂ”I ÄĂƒ Bá» SĂ“T Má»˜T DĂ’NG RĂ€NG BUá»˜C.
                retracted_writeAndCommitOfThirdDbGatedByDifferentFlags = "RUT LAI (#696). #693 ghi rang ghi va commit cua CSDL thu ba do HAI CO DOC LAP dieu khien nen co hai to hop sai. SAI. Doc lai vo boc Req_PartPrice_UpdTST thi dong 25 cua vung ham co san: if (bIsWSMain) bNeedTransaction_Dealer = false; => hai co BI RANG BUOC: bIsWSMain=true keo theo bNeedTransaction_Dealer=false. Chi con HAI to hop kha di va CA HAI DEU NHAT QUAN: (a) bIsWSMain=true => khong ghi _dbDealer va khong mo/commit transaction; (b) bIsWSMain=false => ghi _dbDealer va co transaction. KHONG co to hop sai nao",
                howTheErrorHappened = "Toi doc ba cho if (!bIsWSMain) trong ham X roi ket luan ngay ma KHONG doc lai phan khai bao bien o dau vo boc â€” dong rang buoc nam o do. Bai hoc: khi hai co cung dieu khien mot CSDL, phai doc PHAN KHAI BAO truoc khi ket luan chung doc lap",
                multiDbWriteFindingStillStands = "VAN DUNG sau khi ra soat: cung MOT chuoi SQL chay tuan tu tren BA CSDL (_dbMain, _dbWH, _dbDealer) voi BA CommitSafety ROI NHAU => khong phai giao dich phan tan; _dbWH loi sau khi _dbMain da commit thi lech vinh vien. Day van la ca thu 13 cua lop ghi-nhieu-CSDL",
                // ===== #697 ÄĂƒ RĂ€ XONG hĂ ng Ä‘á»£i mĂ  #696 má»Ÿ ra â€” káº¿t quáº£ thu háº¹p tá»« "111 chá»—" xuá»‘ng ÄĂNG Má»˜T ca tháº­t.
                sweepOf362BIsWsMainDeclarations = "RA XONG (#697). Quet theo TUNG HAM (khong phai theo dong), BO dong comment C#, va dung regex KHOAN DUNG khoang trang: 362 ham khai bao bool bIsWSMain; 260 co dong rang buoc if (bIsWSMain) bNeedTransaction_Dealer = false; 102 KHONG co; trong 102 do co 84 ham cham toi _dbDealer; trong 84 ham do chi 2 ham KHONG chan bang if (!bIsWSMain). Con so 111 o #696 la QUA RONG vi dem theo DONG chu khong theo HAM va khong bo dong comment",
                eightyThreeOfEightyFourAreInnerFunctions = "83/84 ham cham _dbDealer ma khong co dong rang buoc deu KHONG co bien bNeedTransaction_Dealer va KHONG goi _dbDealer.BeginTransaction() => chung la HAM CON (â€¦X, Processâ€¦), transaction do HAM GOI quan ly => khong co dong rang buoc o day la BINH THUONG, khong phai loi",
                oneFalsePositiveWasAReadNotAWrite = "Ser_MST_ROWarrantyWork_Save bi dem nham vi _dbDealer.ExecQuery(...) o do la mot cau SELECT (ds_â€¦ = _dbDealer.ExecQuery(...)), khong phai lenh ghi => ExecQuery duoc dung cho CA DOC LAN GHI nen dem theo ten ham do la chua du",
                theOneRealCase = "CA THAT DUY NHAT: MigratePartInstance (BizCarSv.Inventory.StockOut.cs:5879-6291, md5 7874d33a, KHOP may 150). Dong rang buoc BI COMMENT: //if (bIsWSMain) bNeedTransaction_Dealer = false; con dong 38 if (bNeedTransaction_Dealer) _dbDealer.BeginTransaction(); thi DANG CHAY, va lenh chen that o dong 319 duoc chan bang if (bNeedTransaction_Dealer) chu KHONG phai if (!bIsWSMain) => khi chay tren WS Main (bIsWSMain = true) thi bNeedTransaction_Dealer VAN true => ham VAN GHI vao DB dai ly. Day dung la kieu hong ma toi GAN NHAM cho #693; o day no CO THAT, va bang chung la mot dong rang buoc BI TAT",
                methodFlawsFoundInMyOwnCounting = "Hai loi dem cua chinh toi da phat hien va sua trong luot nay: (1) grep khong bo dong comment C# nen SerCampaignCreate bi tinh la ghi _dbDealer trong khi ba dong do deu bi comment; (2) regex if \\(!bIsWSMain\\) bo sot cach viet if(!bIsWSMain) khong co dau cach â€” ProcessCarUpdate that su CO chan. Sau khi sua ca hai, danh sach nghi ngo tu 5 xuong 2, roi xuong 1 sau khi loai ca doc-khong-ghi",
                campaignDealerWriteIsDisabled = "PHAT HIEN PHU: trong SerCampaignCreate, khoi ghi DB dai ly bi comment tron: //if (bNeedTransaction_Dealer) { //_dbDealer.SaveData(Ser_Campaign, dt_Cam_WH); => chien dich duoc ghi _dbMain va _dbWH nhung KHONG day xuong DB dai ly",
                twoCommitRulesInOneFunction = "CommitSafety(_dbMain) va CommitSafety(_dbWH) la VO DIEU KIEN, chi _dbDealer moi co if => ba CSDL, HAI QUY TAC COMMIT KHAC NHAU trong cung mot ham",
                clearForDebugRegion = "than â€¦UpdTSTX co #region // Clear for debug â€” khoi don bang tam dat ten for debug (ho #681: cac cau --select null tbl_â€¦ va --drop table bi comment de debug roi o lai vinh vien)",
                hiddenOrderComplainSideEffect = "nguon con #region // Ser_OrderComplain BEN TRONG ham cap nhat gia => TST tra gia ve KEO THEO ghi khieu nai don hang â€” mot side-effect khong nam trong ten ham",
                wsDoesNotWrapWithMyDsEncode = "WS goi bang WSReturn(...) khong phai MyDSEncode â€” mot trong 20 phuong thuc WS khong boc (xem #676)",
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
                                   // #238: 8 cá»™t bá»• sung cá»§a dĂ²ng
                                   l.ReqPartPriceNo, l.TSTPartCode, l.DeliveryFormCode, l.VINCode,
                                   l.DateEffect, l.Remark, l.ReqPartPriceDtlStatus,
                                   l.LogLUDateTime, l.LogLUBy,
                                   lineTotal = l.ReqQty * l.QuotedPrice }).ToListAsync();
            return Results.Ok(new { r.ReqNo, r.DMSStatus, r.TSTStatus, r.CreatedAt, r.QuotedAt,
                r.DealerCode, r.Description, r.TSTReqPartPriceID, r.TSTSentDate, r.IsUpdatePrice,
                r.CreateBy, r.ApprDTime, r.ApprBy, r.FinishDTime, r.FinishBy, r.LUDTime, r.LUBy,
                r.LogLUDateTime, r.LogLUBy,   // #1404 Â§12
                count = lines.Count, lines, quotedTotal = lines.Sum(x => x.lineTotal) });
        }).RequireAuthorization();


        app.MapGet("/api/reqpartprices/statuses", () => Results.Ok(new
        {
            dmsStatuses = reqPartPriceDmsNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            tstStatuses = reqPartPriceTstNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            legacyTstMap = reqPartPriceLegacyTstMap.Select(kv => new { legacy = kv.Key, code = kv.Value }),
            note = "MĂ£ TST nháº£y sá»‘ 1/2/4 â€” KHĂ”NG cĂ³ mĂ£ 3. DMS cĂ³ nhĂ¡nh R (tá»« chá»‘i)."
        })).RequireAuthorization();


        app.MapPost("/api/reqpartprices/{no}/send", async (string no, SentTstDto? dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.ReqPartPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqNo == no);
            if (r is null) return Results.NotFound(new { no });
            if (r.DMSStatus != "P") return Results.BadRequest(new { error = "Chá»‰ gá»­i YC Má»›i táº¡o." });

            // ===== đŸ”´ #239 Gá»¬I SANG TST â€” `Req_PartPrice_SentTST` (BizCarSv.SuggestPrice.cs:1220) =====
            // BÆ¯á»C 3B: `BizCarSv.SuggestPrice.cs` md5 `8aafd84f` (4213 dĂ²ng) â€” KHá»P 2 mĂ¡y.
            //
            // đŸ”´ "Gá»­i TST" KHĂ”NG pháº£i Ä‘á»•i má»™t cá». Nguá»“n lĂ m ba viá»‡c, port cÅ© chá»‰ cĂ³ viá»‡c thá»© ba:
            //  1. **Gá»i API Bravo tháº­t**: `GetToken` â†’ `CallBravo(url, token, guid, json)` vá»›i
            //     `JsonConvert.SerializeObject(objRQ_SuggestPriceHdr)`.
            //  2. **Chá»‰ khi pháº£n há»“i `Status == "OK"`** má»›i ghi. Pháº£n há»“i rá»—ng hoáº·c khĂ¡c "OK" â‡’ nĂ©m
            //     `Req_PartPrice_SentTST_SyncFail` vĂ  **KHĂ”NG Ä‘á»•i tráº¡ng thĂ¡i** (rollback cáº£ transaction).
            //  3. Update Ä‘áº·t **Báº¢Y cá»™t cĂ¹ng má»™t má»‘c `dtimeSys`** (:1436-1446), khĂ´ng pháº£i má»™t:
            //     `DMSReqPartPriceStatus` Â· `ApprDTime` Â· `ApprBy` Â· `LUDTime` Â· `LUBy` Â· `LogLUDTime` Â· `LogLUBy`.
            //  â ï¸ Ghi **BA DB**: `_dbMain` + `_dbWH` + `_dbDealer` (khi cĂ³) â€” ná»£ dual-write fleet-wide, chÆ°a port.
            //  â ï¸ NGHI Váº¤N Ä‘Ă£ ghi ná»£: SQL dĂ¹ng cá»™t `t.LogLUDTime` trong khi POCO khai `LogLUDateTime`.
            //     Hai tĂªn khĂ¡c nhau â€” KHĂ”NG tá»± chá»n bĂªn nĂ o, cáº§n soi schema DB tháº­t.
            //
            // á» Ä‘Ă¢y chÆ°a cĂ³ táº§ng gá»i Bravo (ná»£ chung cá»§a MiniHTC: lá»›p tĂ­ch há»£p ngoĂ i), nĂªn port ÄĂNG pháº§n ghi
            // vĂ  giá»¯ nguyĂªn **thá»© tá»± phá»¥ thuá»™c**: chá»‰ ghi khi "Ä‘á»“ng bá»™ thĂ nh cĂ´ng". Client bĂ¡o káº¿t quáº£ Ä‘á»“ng bá»™
            // qua `syncStatus`; máº·c Ä‘á»‹nh "OK" Ä‘á»ƒ Ä‘Æ°á»ng gá»i cÅ© khĂ´ng vá»¡.
            var syncOk = string.IsNullOrWhiteSpace(dto?.SyncStatus) || string.Equals(dto!.SyncStatus, "OK", StringComparison.OrdinalIgnoreCase);
            if (!syncOk)
                return Results.BadRequest(new
                {
                    error = "Äá»“ng bá»™ sang TST tháº¥t báº¡i â€” khĂ´ng Ä‘á»•i tráº¡ng thĂ¡i.",   // ` Req_PartPrice_SentTST_SyncFail
                    syncStatus = dto?.SyncStatus, description = dto?.SyncDescription,
                });

            var whoSend = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var nowSend = DateTime.Now;              // nguá»“n dĂ¹ng CĂ™NG Má»˜T dtimeSys cho cáº£ 7 cá»™t
            r.DMSStatus = "A";                       // TConst.DMSReqPartPriceStatus.Approved
            r.ApprDTime = nowSend; r.ApprBy = whoSend;
            r.LUDTime = nowSend; r.LUBy = whoSend;
            r.LogLUDateTime = nowSend; r.LogLUBy = whoSend;
            r.TSTSentDate = nowSend;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReqNo, dmsStatus = r.DMSStatus, r.ApprDTime, r.ApprBy, r.LUDTime, r.LUBy,
                                    r.LogLUDateTime, r.LogLUBy, r.TSTSentDate });
        }).RequireAuthorization();


        // TST bĂ¡o giĂ¡ (Ä‘iá»n QuotedPrice tá»«ng dĂ²ng) â†’ TSTStatus "2" (Ä‘Ă£ duyá»‡t, chá» hoĂ n thiá»‡n).
        app.MapPost("/api/reqpartprices/{no}/quote", async (string no, ReqQuoteDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.ReqPartPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqNo == no);
            if (r is null) return Results.NotFound(new { no });
            if (r.DMSStatus != "A") return Results.BadRequest(new { error = "DMS chÆ°a gá»­i YC." });
            if (r.DMSStatus == "R") return Results.BadRequest(new { error = "YC Ä‘Ă£ bá»‹ tá»« chá»‘i." });
            var tstCurrent = reqPartPriceLegacyTstMap.TryGetValue(r.TSTStatus, out var mappedTst) ? mappedTst : r.TSTStatus;
            if (tstCurrent == "4") return Results.BadRequest(new { error = "ÄĂ£ hoĂ n thiá»‡n." });
            var quotes = (dto.Quotes ?? new()).ToDictionary(x => (x.PartCode ?? "").Trim().ToUpperInvariant(), x => x.QuotedPrice);
            var lines = await db.ReqPartPriceLines.Where(l => l.OrgId == t.OrgId && l.ReqId == r.Id).ToListAsync();
            int filled = 0;
            foreach (var l in lines)
                if (quotes.TryGetValue(l.PartCode, out var price)) { l.QuotedPrice = price; filled++; }
            r.TSTStatus = "2"; r.QuotedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReqNo, tstStatus = r.TSTStatus, tstStatusName = reqPartPriceTstNames["2"], filled });
        }).RequireAuthorization();


        // DMS cháº¥p nháº­n â†’ TST "4" (Ä‘Ă£ hoĂ n thiá»‡n) + DMS "F".
        app.MapPost("/api/reqpartprices/{no}/finish", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.ReqPartPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqNo == no);
            if (r is null) return Results.NotFound(new { no });
            var tstCurrent = reqPartPriceLegacyTstMap.TryGetValue(r.TSTStatus, out var mappedFinish) ? mappedFinish : r.TSTStatus;
            if (tstCurrent != "2") return Results.BadRequest(new { error = "ChÆ°a Ä‘Æ°á»£c bĂ¡o giĂ¡ (TST pháº£i á»Ÿ tráº¡ng thĂ¡i 2)." });
            r.TSTStatus = "4"; r.DMSStatus = "F";
            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReqNo, dmsStatus = r.DMSStatus, tstStatus = r.TSTStatus });
        }).RequireAuthorization();


        // đŸ”´ Tá»ª CHá»I yĂªu cáº§u bĂ¡o giĂ¡ (DMSStatus "R") â€” nhĂ¡nh port cÅ© thiáº¿u háº³n.
        app.MapPost("/api/reqpartprices/{no}/reject", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.ReqPartPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqNo == no);
            if (r is null) return Results.NotFound(new { no });
            if (r.DMSStatus == "F") return Results.BadRequest(new { error = "YC Ä‘Ă£ hoĂ n thiá»‡n, khĂ´ng tá»« chá»‘i Ä‘Æ°á»£c." });
            if (r.DMSStatus == "R") return Results.BadRequest(new { error = "YC Ä‘Ă£ bá»‹ tá»« chá»‘i." });
            r.DMSStatus = "R";
            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReqNo, dmsStatus = r.DMSStatus, dmsStatusName = reqPartPriceDmsNames["R"] });
        }).RequireAuthorization();


        // ===== Thanh toĂ¡n nhĂ  cung cáº¥p (Ser_SupplierPayment â€” port 1:1 FrmSer_SupplierPayment) =====
        // ===== đŸ”´ #244 TRA PHá»¤ TĂ™NG Äá»‚ Láº¬P PHIáº¾U THANH TOĂN â€” `Ser_Mst_Part_GetForSupplierPayment` =====
        // MĂ n: `Views/TST/FrmSer_SupplierPayment_Part_Search.cs` (471 dĂ²ng, DMSCarSv/TST) â€” chá»n PT **Ä‘Ă£ nháº­p kho**
        //   Ä‘á»ƒ Ä‘Æ°a vĂ o phiáº¿u thanh toĂ¡n NCC. Biz `BizCarSv.Inventory.StockOut.cs:14890` (md5 8e73ba77, khá»›p 2 mĂ¡y).
        //
        // Nguá»“n join `Ser_Inv_StockIn` Ă— `Ser_Inv_StockInDetail` Ă— `Ser_MST_Part` vĂ :
        //  đŸ”´ `and si.Status = '3'` â€” **CHá»ˆ phiáº¿u nháº­p ÄĂƒ Káº¾T THĂC**. ÄĂ¢y lĂ  hard-code Ä‘á»‹nh nghÄ©a mĂ n,
        //     KHĂ”NG pháº£i bá»™ lá»c tuá»³ chá»n: chÆ°a káº¿t thĂºc nháº­p thĂ¬ chÆ°a cĂ³ gĂ¬ Ä‘á»ƒ tráº£ tiá»n.
        //     (mĂ£ "3" = Káº¿t thĂºc theo `TConst.Ser_Inv_StockIn` â€” xem chĂº thĂ­ch `PartStockIn.Status`.)
        //  Â· Lá»c CHĂNH XĂC: `DealerCode` Â· `SupplierID` Â· khoáº£ng `StockInDate`.
        //  Â· Lá»c CHá»¨A: `PartCode` Â· `StockInNo` (nguá»“n ná»‘i chuá»—i `like '%â€¦%'`).
        //  â ï¸ Form ná»‘i `" 23:59:59"` vĂ o ngĂ y Äáº¾N â‡’ bao TRá»ŒN ngĂ y; báº£n port dĂ¹ng `< ngĂ y+1` cho tÆ°Æ¡ng Ä‘Æ°Æ¡ng.
        //  â ï¸ Nguá»“n cháº¡y trĂªn `_dbDealer` (DB Ä‘áº¡i lĂ½), khĂ´ng pháº£i DB Main â€” ná»£ dual-DB fleet-wide.
        //  â ï¸ Nguá»“n ná»‘i chuá»—i tháº³ng vĂ o SQL (`like '%" + pattern + "%'`) â‡’ **cĂ³ bá» máº·t SQL injection**;
        //     báº£n port dĂ¹ng LINQ tham sá»‘ hoĂ¡, Cá» Ă khĂ´ng port lá»—i nĂ y.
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
            // ngĂ y Äáº¾N bao trá»n ngĂ y (nguá»“n ná»‘i " 23:59:59")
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
                note = "Chá»‰ phiáº¿u nháº­p Status=3 (Káº¿t thĂºc) â€” hard-code cá»§a nguá»“n, khĂ´ng pháº£i bá»™ lá»c.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/supplierpayments/types", () => Results.Ok(new
        {
            paymentTypes = supplierPaymentTypeNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            statuses = new[] { new { code = "P", name = "Má»›i táº¡o" }, new { code = "A", name = "ÄĂ£ duyá»‡t" } },
            note = "TConst.PaymentType (Const.Main.cs:100) + TConst.SupplierPaymentStatus (:603).",
        })).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #766 `Ser_SupplierPayment_Get` â†’ `â€¦_GetX` â€” ÄÆ¯á»œNG Äá»ŒC PHIáº¾U THANH TOĂN NCC =====
        // Vá» bá»c `BizCarSv.Inventory.StockOut.cs:15312-15426` md5 `eccc105d` â†’ thĂ¢n tháº­t **`Ser_SupplierPayment_GetX`**
        // (`:15427-15632` md5 `9474c81f`, 191 dĂ²ng). md5 file `8e73ba77` â€” Ä‘Ă£ xĂ¡c nháº­n KHá»P hai mĂ¡y á»Ÿ #243/#759.
        // #237/#243 Ä‘Ă£ Ä‘á»‘i chiáº¿u `_Save`/`_Appr`; **Ä‘Æ°á»ng Äá»ŒC thĂ¬ chÆ°a** â‡’ vĂ²ng nĂ y vĂ¡ cá», KHĂ”NG tĂ­nh mĂ n má»›i.
        //
        // âªâª **KIá»‚M TRA Ă‚M TĂNH TRÆ¯á»C â€” `strFt_WhereClause` KHĂ”NG pháº£i bá» máº·t SQL injection**
        //   Chá»¯ kĂ½ nháº­n tháº³ng `string strFt_WhereClause` vĂ  hai `strRt_Cols_*` (danh sĂ¡ch Cá»˜T) tá»« client â‡’ pháº£n xáº¡ Ä‘áº§u
        //   tiĂªn lĂ  "ghĂ©p chuá»—i vĂ o WHERE/SELECT â‡’ injection". Äá»c tiáº¿p thĂ¬ tháº¥y nĂ³ Ä‘i qua
        //     `CmUtils.SqlUtils.**BuildWhere**(htSpCols, strFt_WhereClause, "@p_", ref alParamsCoupleSql)`
        //   â‡’ **tham sá»‘ hoĂ¡** (`@p_â€¦`) vĂ  chá»‰ nháº­n cá»™t cĂ³ trong báº£ng Ă¡nh xáº¡ `htSpCols` â‡’ **khĂ´ng pháº£i injection**.
        //   â ï¸ NhÆ°ng rá»§i ro Ä‘Ă£ biáº¿t váº«n cĂ²n: `BuildWhere` vá»›i toĂ¡n tá»­ `in` mĂ  giĂ¡ trá»‹ **khĂ´ng bá»c nhĂ¡y** thĂ¬ **crash**
        //     (ná»£ cÅ© `dmssales-buildwhere-in-operator-unquoted-crash`) â‡’ nháº¯c láº¡i, **khĂ´ng má»Ÿ ná»£ má»›i**.
        //
        // đŸ”´đŸ”´đŸ”´ **`ORDER BY` TRĂN `SELECT â€¦ INTO` â€” ÄĂNG CA KINH ÄIá»‚N Cá»¦A LUáº¬T #415, VĂ€ NĂ“ ÄANG Cáº¤P Sá» PHĂ‚N TRANG**
        //     `select distinct **identity(bigint, 0, 1) MyIdxSeq**, ssp.SupplierPaymentNo`
        //     `into #tbl_Ser_SupplierPayment_Draft`
        //     `from Ser_SupplierPayment ssp inner join Ser_SupplierPaymentDtl sspdtl on â€¦ where (1=1) <filter>`
        //     `**order by ssp.SupplierPaymentNo asc**;`
        //   `ORDER BY` trĂªn má»™t cĂ¢u `SELECT â€¦ INTO` **khĂ´ng rĂ ng buá»™c** thá»© tá»± cáº¥p `IDENTITY` â€” SQL Server Ä‘Æ°á»£c tá»± do
        //   sinh `MyIdxSeq` theo thá»© tá»± bá»™ tá»‘i Æ°u chá»n. MĂ  `MyIdxSeq` chĂ­nh lĂ  thá»© dĂ¹ng Ä‘á»ƒ cáº¯t trang ngay dÆ°á»›i:
        //     `where (t.MyIdxSeq >= @nFilterRecordStart) and (t.MyIdxSeq <= @nFilterRecordEnd)`
        //   â‡’ **PhĂ¢n trang khĂ´ng á»•n Ä‘á»‹nh**: cĂ¹ng bá»™ lá»c, hai láº§n gá»i cĂ³ thá»ƒ cho hai cĂ¡ch Ä‘Ă¡nh sá»‘ khĂ¡c nhau â‡’ trang 2
        //     láº·p láº¡i dĂ²ng cá»§a trang 1 hoáº·c **bá» sĂ³t phiáº¿u** â€” trĂªn mĂ n hĂ¬nh **tiá»n tráº£ nhĂ  cung cáº¥p**.
        //   âª Hai `order by t.MyIdxSeq asc` á»Ÿ hai cĂ¢u tráº£ vá» thĂ¬ **há»£p lá»‡** (SELECT thÆ°á»ng) â‡’ master vĂ  detail luĂ´n
        //     khá»›p nhau vá» thá»© tá»±; cĂ¡i há»ng lĂ  **thá»© tá»± nghiá»‡p vá»¥ theo sá»‘ phiáº¿u**, khĂ´ng pháº£i sá»± nháº¥t quĂ¡n ná»™i bá»™.
        //
        // đŸ”´đŸ”´ **Bá»N `inner join` â€” VĂ€ Má»˜T TRONG Sá» ÄĂ“ LĂ€M Lá»†CH TIá»€N**
        //   Â· `Ser_SupplierPayment` â‹ˆ **`Ser_SupplierPaymentDtl`** ngay á»Ÿ báº£ng lá»c â‡’ phiáº¿u **chÆ°a cĂ³ dĂ²ng chi tiáº¿t nĂ o**
        //     **khĂ´ng bao giá» hiá»‡n ra** (ká»ƒ cáº£ Ä‘á»ƒ ngÆ°á»i dĂ¹ng vĂ o bá»• sung).
        //   Â· CĂ¢u master â‹ˆ **`Ser_Mst_Supplier`** â‡’ phiáº¿u trá» tá»›i nhĂ  cung cáº¥p Ä‘Ă£ bá»‹ xoĂ¡ khá»i danh má»¥c â‡’ **biáº¿n máº¥t**.
        //   Â· CĂ¢u chi tiáº¿t â‹ˆ **`Ser_Mst_Location`** â‡’ **dĂ²ng chi tiáº¿t** cĂ³ `LocationID` khĂ´ng cĂ²n trong danh má»¥c vá»‹ trĂ­
        //     **bá»‹ loáº¡i**, trong khi **phiáº¿u master váº«n hiá»‡n** â‡’ **tá»•ng tiá»n á»Ÿ Ä‘áº§u phiáº¿u â‰  tá»•ng cĂ¡c dĂ²ng chi tiáº¿t**.
        //     NgÆ°á»i dĂ¹ng tháº¥y má»™t phiáº¿u "thiáº¿u tiá»n" mĂ  khĂ´ng cĂ³ dáº¥u hiá»‡u nĂ o cho biáº¿t dĂ²ng Ä‘Ă£ bá»‹ nuá»‘t á»Ÿ Ä‘Ă¢u.
        //   đŸ“Œ ÄĂ¢y lĂ  dáº¡ng náº·ng nháº¥t cá»§a #410 gáº·p tá»›i giá»: hai báº£ng cá»§a **cĂ¹ng má»™t phiáº¿u** bá»‹ lá»c báº±ng **hai Ä‘iá»u kiá»‡n
        //     khĂ¡c nhau**, nĂªn sai lá»‡ch khĂ´ng lá»™ ra báº±ng "máº¥t phiáº¿u" mĂ  báº±ng **sai sá»‘ tiá»n**.
        // đŸ”´ `ssp.*` vĂ  `sspdtl.*` â€” `select *` á»Ÿ cáº£ hai cĂ¢u tráº£ vá» (há» #750: Ä‘á»•i schema lĂ  Ä‘á»•i há»£p Ä‘á»“ng API).
        // đŸ“Œ Mini: `/api/supplierpayments` dÆ°á»›i Ä‘Ă¢y **Ä‘áº¿m** phiáº¿u khĂ´ng cĂ³ dĂ²ng chi tiáº¿t vĂ  **Ä‘á»‘i chiáº¿u tá»•ng Ä‘áº§u phiáº¿u
        //   vá»›i tá»•ng dĂ²ng**, thay vĂ¬ Ä‘á»ƒ lá»‡ch im láº·ng nhÆ° nguá»“n.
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
              // #237: 10 cá»™t bá»• sung cá»§a Ä‘áº§u phiáº¿u
              p.SupplierID, p.Address, p.TSTRequestNo, p.PaymentType, p.Description,
              p.PaymentBy, p.CreateBy, p.ApprBy, p.LogLUDTime, p.LogLUBy, p.CreatedAt,   // #1258 Â§12
              lines = db.SupplierPaymentLines.Count(l => l.OrgId == t.OrgId && l.PaymentNo == p.PaymentNo),
              // #766 Nguá»“n inner join Dtl á»Ÿ báº£ng lá»c â‡’ phiáº¿u chÆ°a cĂ³ dĂ²ng nĂ o KHĂ”NG BAO GIá»œ hiá»‡n ra.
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
                sourceOrderByOnSelectInto = "select distinct identity(bigint,0,1) MyIdxSeq ... into #tbl ... order by ssp.SupplierPaymentNo asc â€” ORDER BY tren SELECT INTO KHONG rang buoc thu tu cap IDENTITY, ma MyIdxSeq chinh la thu dung de cat trang => phan trang khong on dinh (#415)",
                sourceWhereClauseIsParameterized = "AM TINH: strFt_WhereClause di qua CmUtils.SqlUtils.BuildWhere(htSpCols, ..., @p_) => tham so hoa, KHONG phai injection; nhung no cu BuildWhere toan tu in khong boc nhay van con",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #243 SAVE BA VAI cho `Ser_SupplierPayment_Save` + Sá»¬A lá»—i `PaymentDate` cá»§a #237 =====
        // Nguá»“n `BizCarSv.Inventory.StockOut.cs:15633` â†’ hĂ m lĂ m viá»‡c tháº­t `Ser_SupplierPayment_SaveX` (:15782).
        // BÆ¯á»C 3B: md5 `8e73ba77` â€” KHá»P 2 mĂ¡y.
        //
        // Ba vai giá»‘ng #240/#241/#242, guard tráº¡ng thĂ¡i á»Ÿ Ä‘Ă¢y lĂ  `SupplierPaymentStatus` pháº£i `Pending`.
        // đŸ”´ KHĂC BIá»†T pháº£i ghi: hĂ m nĂ y **KHĂ”NG cĂ³ `Mst_Dealer_CheckDB`** â€” giá»‘ng Ä‘Æ¡n Ä‘áº·t PT (#240),
        //    khĂ¡c YC bĂ¡o giĂ¡ (#241) vĂ  khiáº¿u náº¡i (#242) vá»‘n báº¯t Ä‘áº¡i lĂ½ pháº£i tá»“n táº¡i + Ä‘ang hoáº¡t Ä‘á»™ng.
        //    Bá»‘n hĂ m cĂ¹ng khuĂ´n, hai hĂ m cĂ³ guard Ä‘áº¡i lĂ½, hai hĂ m khĂ´ng â‡’ tuyá»‡t Ä‘á»‘i khĂ´ng suy sang nhau.
        //
        // đŸ”´ Sá»¬A Lá»–I Cá»¦A #237: báº£ng `MyBuildDBDT_Common` cá»§a nguá»“n (:15925-15935) ghi
        //      `null, // PaymentDTime`   vĂ    `null, // PaymentBy`
        //    â‡’ **lĂºc lÆ°u, ngĂ y/ngÆ°á»i thanh toĂ¡n Ä‘á»ƒ Rá»–NG**. #237 tĂ´i Ä‘áº·t `PaymentDate = DateTime.Now` vá»›i lĂ½ do
        //    "server tá»± Ä‘áº·t" â€” SAI: server cÅ©ng KHĂ”NG Ä‘áº·t. VĂ  `Ser_SupplierPayment_Appr` (:16578) chá»‰ ghi
        //    `ApprDTime`/`ApprBy`/`SupplierPaymentStatus=Approved`, **cÅ©ng khĂ´ng** cháº¡m hai cá»™t Ä‘Ă³.
        //    â‡’ Trong vĂ¹ng Ä‘Ă£ Ä‘á»c, `PaymentDTime`/`PaymentBy` **khĂ´ng Ä‘Æ°á»£c ghi á»Ÿ Ä‘Ă¢u cáº£** â€” Ä‘á»ƒ NULL vĂ  ghi ná»£,
        //      KHĂ”NG tá»± Ä‘oĂ¡n má»‘c (luáº­t `C0-trecentesimussexagesimusquintus`).
        app.MapPost("/api/supplierpayments", async (SupplierPaymentDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var isDeleteP = string.Equals(dto.FlagIsDelete, "Y", StringComparison.OrdinalIgnoreCase);
            var payNoIn = (dto.SupplierPaymentNo ?? "").Trim().ToUpperInvariant();

            SupplierPayment? existingP = payNoIn.Length == 0 ? null
                : await db.SupplierPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == payNoIn);

            if (existingP is null && isDeleteP)
                return Results.Ok(new { paymentNo = payNoIn, deleted = true, note = "Phiáº¿u khĂ´ng tá»“n táº¡i â€” xoĂ¡ coi nhÆ° thĂ nh cĂ´ng (Ä‘Ăºng nguá»“n)." });

            if (existingP is not null && existingP.Status != "P")
                return Results.BadRequest(new { error = "Chá»‰ sá»­a/xoĂ¡ Ä‘Æ°á»£c phiáº¿u thanh toĂ¡n Ä‘ang Má»›i táº¡o.", status = existingP.Status });

            if (isDeleteP)
            {
                var oldPl = await db.SupplierPaymentLines.Where(l => l.OrgId == t.OrgId && l.PaymentNo == payNoIn).ToListAsync();
                db.SupplierPaymentLines.RemoveRange(oldPl);
                db.SupplierPayments.Remove(existingP!);
                await db.SaveChangesAsync();
                return Results.Ok(new { paymentNo = payNoIn, deleted = true, removedLines = oldPl.Count });
            }

            // Guard cá»§a nguá»“n (FrmSer_SupplierPayment.cs:664/:740) â€” giá»¯ nguyĂªn thĂ´ng Ä‘iá»‡p.
            if (string.IsNullOrWhiteSpace(dto.SupplierCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n nhĂ  cung cáº¥p" });
            // :746 â€” ngÆ°á»¡ng 1000, KHĂC 256 cá»§a khiáº¿u náº¡i (#233) vĂ  200 cá»§a Ä‘á»‹a Ä‘iá»ƒm giao hĂ ng (#232).
            if ((dto.Description ?? "").Length > 1000) return Results.BadRequest(new { error = "MĂ´ táº£ khĂ´ng Ä‘Æ°á»£c vÆ°á»£t quĂ¡ 1000 kĂ½ tá»±" });
            if (!string.IsNullOrWhiteSpace(dto.PaymentType) && !supplierPaymentTypeNames.ContainsKey(dto.PaymentType!.Trim().ToUpperInvariant()))
                return Results.BadRequest(new { error = "Loáº¡i phiáº¿u há»£p lá»‡: PMT (Thanh toĂ¡n) Â· PMC (Cáº¥n trá»«) Â· PMA (Äiá»u chá»‰nh)." });
            decimal amount = dto.Amount;
            string? orderNo = null;
            if (!string.IsNullOrWhiteSpace(dto.OrderPartNo))
            {
                orderNo = dto.OrderPartNo.Trim().ToUpperInvariant();
                var order = await db.OrderParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPartNo == orderNo);
                if (order is null) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y Ä‘Æ¡n Ä‘áº·t {orderNo}." });
                // đŸ”´ #237 GUARD CHáº¾T CĂ‚M thá»© hai (cĂ¹ng nguyĂªn nhĂ¢n): cháº·n Má»ŒI phiáº¿u thanh toĂ¡n vĂ¬ khĂ´ng Ä‘Æ¡n nĂ o
                //    cĂ²n mang giĂ¡ trá»‹ "Finished" sau #234.
                if (order.OrderPartStatus != "F") return Results.BadRequest(new { error = "Chá»‰ thanh toĂ¡n Ä‘Æ¡n Ä‘Ă£ HoĂ n thĂ nh." });
                // amount máº·c Ä‘á»‹nh = tá»•ng Ä‘Æ¡n náº¿u khĂ´ng nháº­p
                if (amount <= 0)
                    amount = await db.OrderPartLines.Where(l => l.OrgId == t.OrgId && l.OrderPartId == order.Id).SumAsync(l => (decimal?)(l.OrderQty * l.Price)) ?? 0;
            }
            // CĂ³ chi tiáº¿t thĂ¬ TIá»€N PHIáº¾U = Tá»”NG CĂC DĂ’NG, Ä‘Ăºng nguá»“n (Ser_SupplierPaymentDtl):
            //   Amount dĂ²ng = QtyPay * Price * (1 + VAT*0.01)
            // â ï¸ QtyPay lĂ  Sá» LÆ¯á»¢NG THANH TOĂN, khĂ¡c sá»‘ lÆ°á»£ng xuáº¥t kho â€” má»™t láº§n xuáº¥t cĂ³ thá»ƒ tráº£ nhiá»u Ä‘á»£t.
            var paymentLines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.PartCode)).ToList();
            // ===== đŸ”´ #260 Bá»N GUARD cho `QtyPay` â€” `FrmInvCode_Location.cs:314-362` =====
            // BÆ¯á»C 3B: md5 `b5ed70db` â€” KHá»P 2 mĂ¡y. Thá»© tá»± vĂ  thĂ´ng Ä‘iá»‡p giá»¯ NGUYĂN cá»§a nguá»“n:
            //  1. rá»—ng            â‡’ `MSG_WARNING_EMPTY_VALUE` = "KhĂ´ng Ä‘Æ°á»£c trá»‘ng"
            //  2. khĂ´ng pháº£i sá»‘   â‡’ `MSG_WARNING_NOT_NUMERIC` = "KhĂ´ng pháº£i lĂ  sá»‘"
            //  3. `<= 0`          â‡’ "Sá»‘ lÆ°á»£ng tráº£ pháº£i > 0"
            //  4. đŸ”´ `> InStockQuantity` â‡’ "Sá»‘ lÆ°á»£ng tráº£ pháº£i <= Sá»‘ lÆ°á»£ng cĂ³ thá»ƒ tráº£"
            // â‡’ #237 chá»‰ cĂ³ guard 3 (vĂ  thĂ´ng Ä‘iá»‡p tá»± cháº¿). Guard 4 â€” **khĂ´ng cho tráº£ quĂ¡ tá»“n theo Vá» TRĂ** â€”
            //   bá»‹ thiáº¿u hoĂ n toĂ n; Ä‘Ă¢y lĂ  chá»‘t cháº·n tiá»n, thiáº¿u thĂ¬ tráº£ vÆ°á»£t sá»‘ hĂ ng thá»±c cĂ³.
            // â ï¸ Guard 4 so vá»›i `InStockQuantity` (tá»“n theo Vá» TRĂ), **KHĂ”NG** pháº£i `QtyInventory` (tá»“n tá»•ng).
            // â ï¸ Guard 1/2 á»Ÿ nguá»“n lĂ  rĂ ng buá»™c Ă” LÆ¯á»I (chuá»—i); qua API kiá»ƒu Ä‘Ă£ lĂ  `decimal` nĂªn chá»‰ cĂ²n nghÄ©a
            //   khi client bá» trá»‘ng â‡’ kiá»ƒm `null` á»Ÿ DTO lĂ  Ä‘á»§, giá»¯ nguyĂªn thĂ´ng Ä‘iá»‡p.
            foreach (var l in paymentLines)
            {
                if (l.QtyPay <= 0)
                    return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng tráº£ pháº£i > 0", partCode = l.PartCode });
                if (l.InStockQuantity is not null && l.QtyPay > l.InStockQuantity)
                    return Results.BadRequest(new
                    {
                        error = "Sá»‘ lÆ°á»£ng tráº£ pháº£i <= Sá»‘ lÆ°á»£ng cĂ³ thá»ƒ tráº£",
                        partCode = l.PartCode, qtyPay = l.QtyPay, inStockQuantity = l.InStockQuantity,
                    });
            }
            if (paymentLines.Count > 0) amount = paymentLines.Sum(l => l.QtyPay * l.Price * (1 + l.Vat / 100m));

            if (amount <= 0) return Results.BadRequest(new { error = "Cáº§n sá»‘ tiá»n > 0." });
            var no = existingP?.PaymentNo ?? (payNoIn.Length > 0 ? payNoIn : "SP" + DateTime.Now.ToString("yyMMddHHmmss"));
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var p = new SupplierPayment
            {
                OrgId = t.OrgId, PaymentNo = no,
                SupplierCode = dto.SupplierCode.Trim().ToUpperInvariant(),
                OrderPartNo = orderNo, DealerCode = dto.DealerCode, Amount = amount,
                // đŸ”´ #243 Sá»¬A #237: nguá»“n ghi `null` cho `PaymentDTime` VĂ€ `PaymentBy` lĂºc lÆ°u
                //    (MyBuildDBDT_Common, BizCarSv.Inventory.StockOut.cs:15925-15935), vĂ  bÆ°á»›c duyá»‡t cÅ©ng
                //    KHĂ”NG cháº¡m hai cá»™t Ä‘Ă³. #237 tĂ´i Ä‘áº·t DateTime.Now lĂ  SAI. Äá»ƒ NULL, ghi ná»£.
                PaymentDate = null,
                Status = "P",
                SupplierID = dto.SupplierID, Address = dto.Address, TSTRequestNo = dto.TSTRequestNo,
                PaymentType = string.IsNullOrWhiteSpace(dto.PaymentType) ? "PMT" : dto.PaymentType!.Trim().ToUpperInvariant(),
                Description = dto.Description,
                CreateBy = who, LogLUDTime = DateTime.Now, LogLUBy = who,
            };
            if (existingP is not null)
            {
                // Sá»¬A: giá»¯ NGUYĂN CreateDTime/CreateBy cá»§a báº£n ghi cÅ© (:15891-15892), thay trá»n bá»™ dĂ²ng.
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
                    Amount = l.QtyPay * l.Price * (1 + l.Vat / 100m),   // = PriceAfterVAT cá»§a nguá»“n
                    // #237: 8 cá»™t bá»• sung mĂ  form gá»­i lĂªn (FrmSer_SupplierPayment.cs:702-718)
                    PartID = l.PartID, Unit = l.Unit,
                    StockInID = l.StockInID, StockInNo = l.StockInNo,
                    QtyInventory = l.QtyInventory, LocationID = l.LocationID,
                    // #260: 3 cá»™t bá»• sung
                    InStockQuantity = l.InStockQuantity, LocationCode = l.LocationCode, LocationName = l.LocationName,
                    SupplierPaymentDtlStatus = "P",
                    LogLUDTime = DateTime.Now, LogLUBy = who,
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { p.PaymentNo, p.SupplierCode, p.OrderPartNo, p.Amount, lines = paymentLines.Count, status = p.Status });
        }).RequireAuthorization();


        // Chi tiáº¿t phá»¥ tĂ¹ng cá»§a má»™t phiáº¿u thanh toĂ¡n nhĂ  cung cáº¥p.
        app.MapGet("/api/supplierpayments/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.SupplierPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
            if (p is null) return Results.NotFound(new { no });
            var lines = await db.SupplierPaymentLines.Where(l => l.OrgId == t.OrgId && l.PaymentNo == no)
                .Select(l => new { l.PartCode, l.PartName, l.QtyPay, l.Price, l.Vat, l.Amount,
                                   // #237: 9 cá»™t bá»• sung cá»§a dĂ²ng
                                   l.PartID, l.Unit, l.StockInID, l.StockInNo, l.QtyInventory, l.LocationID,
                                   l.InStockQuantity, l.LocationCode, l.LocationName,   // #260
                                   l.SupplierPaymentDtlStatus, l.LogLUDTime, l.LogLUBy }).ToListAsync();
            return Results.Ok(new { p.PaymentNo, p.SupplierCode, p.OrderPartNo, p.DealerCode, p.Amount, p.PaymentDate, p.Status, p.ApprovedAt,
                p.SupplierID, p.Address, p.TSTRequestNo, p.PaymentType, p.Description,
                p.PaymentBy, p.CreateBy, p.ApprBy, p.LogLUDTime, p.LogLUBy, p.CreatedAt,   // #1397 Â§12
                count = lines.Count, lines });
        }).RequireAuthorization();


        app.MapPost("/api/supplierpayments/{no}/approve", async (string no, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.SupplierPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
            if (p is null) return Results.NotFound(new { no });
            if (p.Status != "P") return Results.BadRequest(new { error = "Chá»‰ duyá»‡t phiáº¿u Má»›i táº¡o." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var nowAppr = DateTime.Now;   // nguá»“n dĂ¹ng CĂ™NG má»™t dtimeSys cho má»i cá»™t dÆ°á»›i Ä‘Ă¢y
            p.Status = "A"; p.ApprovedAt = nowAppr; p.ApprBy = who;
            p.LogLUDTime = nowAppr; p.LogLUBy = who;

            // ===== đŸ”´ #244 GIáº¢I Ná»¢ `PaymentDTime`/`PaymentBy` (ghi ná»£ á»Ÿ #243) =====
            // QuĂ©t toĂ n biz tĂ¬m nÆ¡i GHI hai cá»™t (khĂ´ng chá»‰ nÆ¡i select): `BizCarSv.Inventory.StockOut.cs:16839-16840`
            //   `, t.PaymentDTime = f.ApprDTime`
            //   `, t.PaymentBy   = f.ApprBy`
            // â‡’ **ngĂ y/ngÆ°á»i thanh toĂ¡n = ngĂ y/ngÆ°á»i DUYá»†T**, Ä‘áº·t táº¡i bÆ°á»›c duyá»‡t chá»© khĂ´ng pháº£i lĂºc lÆ°u.
            //   Káº¿t luáº­n á»Ÿ #243 ("khĂ´ng ai ghi cáº£") lĂ  do má»›i Ä‘á»c HAI hĂ m; quĂ©t cáº£ file má»›i ra.
            p.PaymentDate = nowAppr;
            p.PaymentBy = who;
            // DĂ²ng cĂ³ tráº¡ng thĂ¡i RIĂNG (SupplierPaymentDtlStatus) â€” Ä‘á»“ng bá»™ theo Ä‘áº§u phiáº¿u.
            var payLines = await db.SupplierPaymentLines.Where(l => l.OrgId == t.OrgId && l.PaymentNo == no).ToListAsync();
            foreach (var l in payLines) { l.SupplierPaymentDtlStatus = "A"; l.LogLUDTime = DateTime.Now; l.LogLUBy = who; }
            await db.SaveChangesAsync();
            return Results.Ok(new { p.PaymentNo, status = p.Status });
        }).RequireAuthorization();


        // ===== Khiáº¿u náº¡i Ä‘Æ¡n Ä‘áº·t phá»¥ tĂ¹ng (Ser_OrderComplain â€” port 1:1 FrmSer_OrderComplain/Mng) =====
        // ===== đŸ”´đŸ”´đŸ”´ #888 â€” `Ser_OrderComplain_Get` + thĂ¢n tháº­t `â€¦GetX` (khiáº¿u náº¡i Ä‘Æ¡n PT, LIVE cáº£ hai cĂ¢y) â€” **1432/`2800 (51,1%)**
        // `BizCarSv.SuggestPrice.cs:2210` (vá», 113 dĂ²ng) + `â€¦GetX:2323` (191 dĂ²ng, thĂ¢n tháº­t). HĂ ng Ä‘á»£i **29**.
        // â ï¸ **KHĂ”NG trĂ¹ng `GET /api/ordercomplains` Ä‘Ă£ cĂ³** (#233/#242, port cá»§a `_Save`): Ä‘Ă¢y lĂ  API TĂŒM KIáº¾M/PHĂ‚N
        // TRANG RIĂNG (`_Get`/`_GetX`) vá»›i cÆ¡ cháº¿ `MyIdxSeq` + `BuildWhere` Ä‘á»™ng â€” khĂ¡c hĂ m, khĂ¡c vai trĂ² (#368).
        //
        // đŸ”´đŸ”´đŸ”´ **`MyCount` Äáº¾M Tá»ª Báº¢NG `Draft` (TRÆ¯á»C INNER JOIN); DANH SĂCH TRáº¢ Vá»€ SAU HAI `INNER JOIN` CATALOG**
        //   `MySummaryTable` = `Count(0)` trĂªn `#tbl_Ser_OrderComplain_Draft` â€” chá»‰ lá»c theo `strFt_WhereClause`.
        //   CĂ¢u tráº£ dá»¯ liá»‡u `Ser_OrderComplain` sau Ä‘Ă³ **`inner join Mst_OrderComplainType`** VĂ€
        //   **`inner join Mst_Dealer`** â‡’ náº¿u má»™t khiáº¿u náº¡i cĂ³ `OrderComplainType`/`DealerCode` KHĂ”NG cĂ²n tá»“n táº¡i
        //   trong danh má»¥c (loáº¡i bá»‹ xoĂ¡, Ä‘áº¡i lĂ½ bá»‹ vĂ´ hiá»‡u/xoĂ¡) thĂ¬ dĂ²ng Ä‘Ă³ **biáº¿n máº¥t khá»i káº¿t quáº£** dĂ¹ váº«n Ä‘Æ°á»£c
        //   **Ä‘áº¿m** trong `MyCount` (há» #410, biáº¿n thá»ƒ má»›i: **Ä‘áº¿m vĂ  tráº£ hĂ ng tĂ­nh á»Ÿ HAI Táº¦NG khĂ¡c nhau cá»§a cĂ¹ng
        //   pipeline** â€” Draft Ä‘áº¿m trÆ°á»›c join, Filter/Return tráº£ sau join) â‡’ **UI phĂ¢n trang lá»‡ch**: tá»•ng sá»‘ ghi
        //   nhiá»u hÆ¡n sá»‘ dĂ²ng thá»±c nháº­n Ä‘Æ°á»£c á»Ÿ trang cuá»‘i, vĂ  khiáº¿u náº¡i bá»‹ máº¥t KHĂ”NG cĂ³ thĂ´ng bĂ¡o lá»—i nĂ o.
        // âª `strFt_WhereClause` qua `SqlUtils.BuildWhere(htSpCols, â€¦, "@p_", â€¦)` vá»›i `htSpCols` láº¥y tá»«
        //   `MyBuildHTSupportedColumns` (danh sĂ¡ch cá»™t há»£p lá»‡) â‡’ **tham sá»‘ hoĂ¡ Ä‘Ăºng cĂ¡ch**, khĂ´ng pháº£i bake â€” khĂ¡c
        //   háº³n #887 (PartGroupID bake) vĂ  #886 (StringUtils.Replace bake); Ä‘Ă¢y lĂ  MáºªU ÄĂNG cho lá»c Ä‘á»™ng.
        // âª Hai báº£ng táº¡m `#tbl_Ser_OrderComplain_{Draft,Filter}` cĂ³ `--drop table` bá»‹ COMMENT nguyĂªn vÄƒn "Clear for
        //   Debug" â€” khĂ´ng dá»n tÆ°á»ng minh, nhÆ°ng vĂ´ háº¡i vĂ¬ báº£ng `#` tá»± huá»· theo scope káº¿t ná»‘i (khĂ´ng pháº£i bug tháº­t,
        //   khĂ¡c cĂ¡c trÆ°á»ng há»£p DROP bá»‹ thiáº¿u do quĂªn â€” á»Ÿ Ä‘Ă¢y ghi chĂº rĂµ chá»§ Ä‘Ă­ch).
        // đŸ“Œ Mini: `GET /api/ordercomplains/search-paged` â€” **`LEFT JOIN`** danh má»¥c thay vĂ¬ `INNER JOIN` (vĂ¡ #410),
        // `totalCount` vĂ  sá»‘ dĂ²ng tráº£ vá» LUĂ”N khá»›p nhau, kĂ¨m cá» Ä‘áº¿m khiáº¿u náº¡i cĂ³ danh má»¥c treo (orphan).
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
                onlyExistsOnBoth888 = "#888: Ser_OrderComplain_Get + GetX â€” BizCarSv.SuggestPrice.cs:2210/:2323, LIVE ca hai cay. KHONG trung /api/ordercomplains (#233/#242, port cua _Save) â€” day la API tim kiem/phan trang RIENG (#368)",
                countBeforeJoinRowsAfterJoinMismatch = "MyCount DEM TU BANG Draft (TRUOC inner join danh muc); danh sach tra ve SAU inner join Mst_OrderComplainType VA Mst_Dealer => khieu nai co loai/dai ly KHONG CON trong danh muc BIEN MAT khoi ket qua nhung VAN duoc dem trong MyCount (ho #410, bien the: dem va tra hang o HAI TANG khac nhau cua cung pipeline) => UI phan trang lech, tong so nhieu hon so dong thuc nhan duoc, khong co thong bao loi",
                buildWhereIsCorrectPattern = "AM TINH: strFt_WhereClause qua SqlUtils.BuildWhere(htSpCols tu MyBuildHTSupportedColumns, prefix @p_) => THAM SO HOA DUNG CACH, khac han #887 (PartGroupID bake) va #886 (StringUtils.Replace bake) â€” day la MAU DUNG cho loc dong",
                miniFixLeftJoinInsteadOfInner = "Mini dung LEFT JOIN thay INNER JOIN danh muc (va #410): totalCount va so dong tra ve LUON khop, kem orphanTypeCount/orphanDealerCount de do phan khieu nai co danh muc treo",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #1480 MĂ€N Má»I: PHIáº¾U Äá»€ XUáº¤T GIĂ â€” `Ser_Suggest_Price_Get` (LIVE, `BizCarSv.SuggestPrice.cs:992` vá» â†’ `â€¦GetX:798` thĂ¢n tháº­t) =====
        // WS `HTCWSCarSv/WSCarSv.asmx.cs:36980` gá»i báº£n tráº§n (LIVE). đŸ”´ HĂ m nĂ y náº±m trong **9 hĂ m CHá»ˆ CĂ“ TRĂN CĂ‚Y
        // LAPTOP (V20)** â€” cĂ¢y 150 (`V20.2023.Release`) Ä‘Ă£ XOĂ Háº²N (Program.cs #873/#874). Port theo cĂ¢y CHUáº¨N V20
        // (laptop) Ä‘Ăºng luáº­t "khi hai cĂ¢y khĂ¡c nhau thĂ¬ port theo cĂ¢y CHUáº¨N".
        // Nguá»“n: header `ssp.*` (cáº£ báº£ng `Ser_Suggest_Price`) + detail `sspdt.*` (cáº£ báº£ng `Ser_Suggest_PriceDtl`),
        // paging Ä‘á»™ng qua `strFt_WhereClause` (BuildWhere tham sá»‘ hoĂ¡ â€” MáºªU ÄĂNG, khĂ¡c #886/#887).
        // Cá»™t header theo `Ser_Suggest_Price_SaveX` (`:93`): SuggestPriceNo/DealerCode/TSTSuggestPriceID/TSTSentDate/
        // CreateDTime/CreateBy/LUDTime/LUBy/Description/DMSSuggestPriceStatus/TSTSuggestPriceStatus/IsUpdatePrice/
        // LogLUDateTime/LogLUBy. Cá»™t detail: SuggestPriceNo/DeliveryFormCode/VINCode/DMSPartCode/VieName/
        // SuggestPriceDtlStatus/Remark/LogLUDateTime/LogLUBy.
        // đŸ“Œ Mini: `GET /api/suggestprices` (list + paging) vĂ  `GET /api/suggestprices/{no}/lines` (detail).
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
                onlyExistsOnLaptop1480 = "#1480: Ser_Suggest_Price_Get â€” BizCarSv.SuggestPrice.cs:992 (vo) / :798 (GetX than that), LIVE WS HTCWSCarSv/WSCarSv.asmx.cs:36980. Ham CHI CO TREN CAY LAPTOP V20; cay 150 da xoa han (xem #873/#874). Port theo cay CHUAN V20.",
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
                onlyExistsOnLaptop1480 = "#1480: Ser_Suggest_Price_GetX detail SELECT sspdt.* â€” BizCarSv.SuggestPrice.cs:798",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #1481 `Ser_Suggest_Price_SaveTST` (LIVE, `BizCarSv.SuggestPrice.cs:664` vá» â†’ `â€¦SaveX:93` thĂ¢n tháº­t; WS `HTCWSCarSv/WSCarSv.asmx.cs:36940`) =====
        // CĂ¹ng báº£ng `Ser_Suggest_Price`/`Ser_Suggest_PriceDtl` vá»›i #1480. CÅ©ng lĂ  hĂ m CHá»ˆ CĂ“ TRĂN CĂ‚Y LAPTOP V20.
        // Nguá»“n `SaveX`: (1) náº¿u `objFlagIsDelete=Yes` â†’ XOĂ header+detail theo SuggestPriceNo (khĂ´ng tá»“n táº¡i = thĂ nh cĂ´ng);
        // (2) náº¿u tá»“n táº¡i vĂ  `DMSSuggestPriceStatus != Pending('P')` â†’ nĂ©m `Ser_Suggest_Price_Save_InvalidDMSSuggestPriceStatus`;
        // (3) giá»¯ `CreateDTime`/`CreateBy` cá»§a báº£n cÅ© (náº¿u cĂ³), ngÆ°á»£c láº¡i láº¥y now/user;
        // (4) XOĂ Háº¾T rá»“i INSERT Láº I header + detail (delete-then-insert, khĂ´ng update tá»«ng dĂ²ng);
        // (5) header set `DMSSuggestPriceStatus='P'`, `TSTSuggestPriceStatus='1'`, `IsUpdatePrice='P'`;
        // (6) má»—i dĂ²ng detail guard `Mst_DeliveryForm_CheckDB(Exist=Yes, Active)` + `Mst_VINModelOrginal_CheckDB(Exist=Yes, Active)`,
        //     set `SuggestPriceDtlStatus='P'`.
        // đŸ“Œ Mini: `POST /api/suggestprices` (upsert delete-then-insert, giá»¯ nguyĂªn guard + thĂ´ng Ä‘iá»‡p nguá»“n).
        app.MapPost("/api/suggestprices", async (SuggestPriceSaveDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var isDelete = string.Equals(dto.FlagIsDelete, "Y", StringComparison.OrdinalIgnoreCase);
            var noIn = (dto.SuggestPriceNo ?? "").Trim().ToUpperInvariant();
            if (noIn.Length == 0) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ phiáº¿u Ä‘á» xuáº¥t giĂ¡." });
            var existing = await db.SuggestPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SuggestPriceNo == noIn);
            // Nguá»“n: chÆ°a tá»“n táº¡i + xoĂ¡ => coi nhÆ° thĂ nh cĂ´ng (goto Done).
            if (existing is null && isDelete)
                return Results.Ok(new { suggestPriceNo = noIn, deleted = true, note = "Phiáº¿u khĂ´ng tá»“n táº¡i â€” xoĂ¡ coi nhÆ° thĂ nh cĂ´ng (Ä‘Ăºng nguá»“n)." });
            // Nguá»“n: Ä‘Ă£ tá»“n táº¡i mĂ  DMSSuggestPriceStatus != Pending => cháº·n (Ser_Suggest_Price_Save_InvalidDMSSuggestPriceStatus).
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
            // Guard Tá»ªNG DĂ’NG cá»§a nguá»“n: Mst_DeliveryForm_CheckDB(Exist=Yes, Active) + Mst_VINModelOrginal_CheckDB(Exist=Yes, Active).
            foreach (var l in lines)
            {
                var dfc = (l.DeliveryFormCode ?? "").Trim();
                if (dfc.Length > 0)
                {
                    var df = await db.MstDeliveryForms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DeliveryFormCode == dfc);
                    if (df is null) return Results.BadRequest(new { error = $"HĂ¬nh thá»©c giao hĂ ng {dfc} khĂ´ng tá»“n táº¡i.", deliveryFormCode = dfc });
                    if (df.FlagActive != "1") return Results.BadRequest(new { error = $"HĂ¬nh thá»©c giao hĂ ng {dfc} Ä‘ang ngá»«ng hoáº¡t Ä‘á»™ng.", deliveryFormCode = dfc });
                }
                var vin = (l.VINCode ?? "").Trim();
                if (vin.Length > 0)
                {
                    var mvo = await db.VinModelOrginalMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VINCode == vin);
                    if (mvo is null) return Results.BadRequest(new { error = $"MĂ£ VIN gá»‘c {vin} khĂ´ng tá»“n táº¡i.", vinCode = vin });
                    if (mvo.FlagActive != "1") return Results.BadRequest(new { error = $"MĂ£ VIN gá»‘c {vin} Ä‘ang ngá»«ng hoáº¡t Ä‘á»™ng.", vinCode = vin });
                }
            }
            // Nguá»“n: giá»¯ CreateDTime/CreateBy cá»§a báº£n cÅ©; ngÆ°á»£c láº¡i láº¥y now/user.
            var createDTime = existing?.CreateDTime ?? now;
            var createBy = string.IsNullOrEmpty(existing?.CreateBy) ? who : existing!.CreateBy;
            // Nguá»“n: XOĂ Háº¾T rá»“i INSERT Láº I (delete-then-insert).
            var oldAll = await db.SuggestPriceDtls.Where(l => l.OrgId == t.OrgId && l.SuggestPriceNo == noIn).ToListAsync();
            db.SuggestPriceDtls.RemoveRange(oldAll);
            if (existing is not null) db.SuggestPrices.Remove(existing);
            await db.SaveChangesAsync();
            var h = new SuggestPrice
            {
                OrgId = t.OrgId, SuggestPriceNo = noIn, DealerCode = dto.DealerCode, Description = dto.Description,
                CreateDTime = createDTime, CreateBy = createBy, LUDTime = now, LUBy = who,
                DMSSuggestPriceStatus = "P", TSTSuggestPriceStatus = "1", IsUpdatePrice = "P",   // nguá»“n: Pending/Pending/Pending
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
              // #233: 16 cá»™t bá»• sung â€” Â§12 yĂªu cáº§u cĂ³ máº·t á»Ÿ Cáº¢ GET láº«n POST.
              c.DealerCode, c.PartCode, c.VieName, c.Quantity, c.VINCode, c.RequestOrderNo,
              c.TSTOrderComplainNo, c.TSTEmployeeCode,
              c.DeliveryDateTime, c.DeliveryBy, c.TransportUnit, c.DeliveryLocation,
              c.ReceiveBy, c.AssembleDateTime, c.AssembleBy,
              c.CreateBy, c.LogLUDTime, c.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== đŸ”´ #233 KHIáº¾U Náº I ÄÆ N PHá»¤ TĂ™NG â€” parity vá»›i `FrmSer_OrderComplain_Detail.cs` (875 dĂ²ng, DMSCarSv/TST)
        // Táº§ng ghi: `Ser_OrderComplainService.Ser_OrderComplain_Save` (:104) gá»­i lĂªn **17 trÆ°á»ng**.
        // BÆ¯á»C 3B: `FrmSer_OrderComplain_Detail.cs` md5 `5dd58edf` vĂ  `Ser_OrderComplainService.cs` md5 `5ef43541`
        //          â€” KHá»P laptop (V20.2023.Release.V2) vĂ  mĂ¡y 150 (V20.2023.Release).
        //
        // đŸ”´ Port cÅ© chá»‰ cĂ³ 4 trÆ°á»ng nghiá»‡p vá»¥ (OrderPartNo/ComplainType/Content + 2 tráº¡ng thĂ¡i) â‡’ thiáº¿u 16 cá»™t,
        //    trong Ä‘Ă³ cĂ³ **trá»n khá»‘i GIAO NHáº¬N + Láº®P Äáº¶T** (7 cá»™t) â€” cáº£ má»™t máº£ng nghiá»‡p vá»¥ biáº¿n máº¥t.
        //
        // MÆ¯á»œI HAI guard cá»§a `checkForm()` (FrmSer_OrderComplain_Detail.cs:373-493) â€” port Ä‘á»§, Ä‘Ăºng thá»© tá»±:
        //  phĂ¢n loáº¡i Â· ngĂ y táº¡o (rá»—ng/sai Ä‘á»‹nh dáº¡ng) Â· mĂ£ váº­t tÆ° Â· tĂªn váº­t tÆ° Â·
        //  sá»‘ lÆ°á»£ng (rá»—ng / khĂ´ng pháº£i sá»‘ / pháº£i > 0) Â· VIN Â· sá»‘ yĂªu cáº§u giao hĂ ng Â· Ä‘Æ¡n hĂ ng Ä‘áº·t hĂ ng Â·
        //  tĂ¬nh tráº¡ng há»ng (rá»—ng / **> 256 kĂ½ tá»±**) Â· ngĂ y giao nháº­n (rá»—ng/sai Ä‘á»‹nh dáº¡ng) Â· ngÆ°á»i giao nháº­n Â·
        //  Ä‘Æ¡n vá»‹ váº­n táº£i.
        // â ï¸ Báº¤T Äá»I Xá»¨NG cá»‘ Ă½: `DeliveryLocation` Â· `ReceiveBy` Â· `AssembleDateTime` Â· `AssembleBy` **KHĂ”NG** bá»‹ kiá»ƒm
        //    dĂ¹ cĂ¹ng khá»‘i giao nháº­n â€” form chá»‰ báº¯t buá»™c 3 trÆ°á»ng Ä‘áº§u. Giá»¯ nguyĂªn, khĂ´ng "siáº¿t cho Ä‘á»u".
        // â ï¸ `TSTOrderComplainNo` Â· `TSTEmployeeCode` Â· `TSTSolution` Â· hai cá»™t tráº¡ng thĂ¡i KHĂ”NG náº±m trong
        //    `Ser_OrderComplain_Save` â‡’ client **khĂ´ng gá»­i Ä‘Æ°á»£c**; phĂ­a NCC/TST ghi. KhĂ´ng nháº­n tá»« DTO.
        // ===== đŸ”´ #242 SAVE BA VAI cho `Ser_OrderComplain_Save` + guard cá»§a BIZ (khĂ¡c guard cá»§a FORM) =====
        // Nguá»“n `BizCarSv.SuggestPrice.cs:2756-2872` (md5 8aafd84f, 4213 dĂ²ng â€” khá»›p 2 mĂ¡y).
        // #233 Ä‘Ă£ port 12 guard cá»§a `checkForm()` phĂ­a client. LÆ°á»£t nĂ y Ä‘á»c **táº§ng BIZ** â€” vĂ  biz cĂ³ guard RIĂNG:
        //  Â· Ba vai nhÆ° #240/#241: `bIsDelete` Â· chÆ°a tá»“n táº¡i + Ä‘ang xoĂ¡ â‡’ `goto MyCodeLabel_Done` (thĂ nh cĂ´ng
        //    im láº·ng) Â· Ä‘Ă£ tá»“n táº¡i â‡’ `DMSOrderComplainStatus` **pháº£i lĂ  `Pending`** â‡’ khiáº¿u náº¡i Ä‘Ă£ gá»­i
        //    KHĂ”NG sá»­a/xoĂ¡ Ä‘Æ°á»£c. Khi sá»­a: giá»¯ NGUYĂN `CreateDTime`/`CreateBy`.
        //  Â· `Mst_Dealer_CheckDB(Exist=Yes, **Active**)` â€” giá»‘ng YC bĂ¡o giĂ¡ (#241), KHĂC Ä‘Æ¡n Ä‘áº·t PT (#240 khĂ´ng cĂ³).
        //  Â· đŸ”´ `if (dblQuantity < 1)` â‡’ "Sá»‘ lÆ°á»£ng váº­t tÆ° pháº£i lá»›n hÆ¡n 0!" â€” **ngÆ°á»¡ng lĂ  `< 1`, KHĂ”NG pháº£i `<= 0`**.
        //    Sá»‘ lÆ°á»£ng láº» (0.5) bá»‹ CHáº¶N dĂ¹ thĂ´ng Ä‘iá»‡p chá»‰ nĂ³i "lá»›n hÆ¡n 0". Form (#233) chá»‰ kiá»ƒm `> 0` â‡’ **hai táº§ng
        //    lá»‡ch nhau**; biz má»›i lĂ  chá»‘t cháº·n cuá»‘i, port theo BIZ.
        //  Â· `VINCode` rá»—ng â‡’ "Sá»‘ VIN khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!" (biz kiá»ƒm láº¡i, khĂ´ng tin form).
        app.MapPost("/api/ordercomplains", async (OrderComplainDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var isDelete = string.Equals(dto.FlagIsDelete, "Y", StringComparison.OrdinalIgnoreCase);
            var cmpNoIn = (dto.ComplainNo ?? "").Trim().ToUpperInvariant();

            OrderComplain? existingC = cmpNoIn.Length == 0 ? null
                : await db.OrderComplains.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainNo == cmpNoIn);

            if (existingC is null && isDelete)
                return Results.Ok(new { complainNo = cmpNoIn, deleted = true, note = "Khiáº¿u náº¡i khĂ´ng tá»“n táº¡i â€” xoĂ¡ coi nhÆ° thĂ nh cĂ´ng (Ä‘Ăºng nguá»“n)." });

            if (existingC is not null && existingC.DMSStatus != "P")
                return Results.BadRequest(new { error = "Chá»‰ sá»­a/xoĂ¡ Ä‘Æ°á»£c khiáº¿u náº¡i Ä‘ang Má»›i táº¡o.", dmsStatus = existingC.DMSStatus });

            if (isDelete)
            {
                var oldFiles = await db.OrderComplainAttachments.Where(a => a.OrgId == t.OrgId && a.OrderComplainNo == cmpNoIn).ToListAsync();
                db.OrderComplainAttachments.RemoveRange(oldFiles);
                db.OrderComplains.Remove(existingC!);
                await db.SaveChangesAsync();
                return Results.Ok(new { complainNo = cmpNoIn, deleted = true, removedFiles = oldFiles.Count });
            }

            if (string.IsNullOrWhiteSpace(dto.OrderPartNo)) return Results.BadRequest(new { error = "Cáº§n OrderPartNo." });
            var orderNo = dto.OrderPartNo.Trim().ToUpperInvariant();
            var exists = await db.OrderParts.AnyAsync(x => x.OrgId == t.OrgId && x.OrderPartNo == orderNo);
            if (!exists) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y Ä‘Æ¡n Ä‘áº·t {orderNo}." });

            // Guard cá»§a BIZ: Ä‘áº¡i lĂ½ pháº£i tá»“n táº¡i VĂ€ Ä‘ang hoáº¡t Ä‘á»™ng.
            if (!string.IsNullOrWhiteSpace(dto.DealerCode))
            {
                var dlrC = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dto.DealerCode!.Trim());
                if (dlrC is null) return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {dto.DealerCode} khĂ´ng tá»“n táº¡i." });
                if (dlrC.FlagActive != "1") return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {dto.DealerCode} Ä‘ang ngá»«ng hoáº¡t Ä‘á»™ng." });
            }

            // --- 12 guard cá»§a checkForm(), giá»¯ NGUYĂN THĂ”NG ÄIá»†P tiáº¿ng Viá»‡t cá»§a nguá»“n ---
            if (string.IsNullOrWhiteSpace(dto.ComplainType)) return Results.BadRequest(new { error = "ChÆ°a chá»n phĂ¢n loáº¡i khiáº¿u náº¡i" });
            if (string.IsNullOrWhiteSpace(dto.PartCode)) return Results.BadRequest(new { error = "MĂ£ váº­t tÆ° khĂ´ng Ä‘Æ°á»£c trá»‘ng" });
            if (string.IsNullOrWhiteSpace(dto.VieName)) return Results.BadRequest(new { error = "TĂªn váº­t tÆ° khĂ´ng Ä‘Æ°á»£c trá»‘ng" });
            if (dto.Quantity is null) return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng khĂ´ng Ä‘Æ°á»£c trá»‘ng" });
            if (dto.Quantity <= 0) return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng > 0" });
            // đŸ”´ Guard cá»§a BIZ cháº·t hÆ¡n form: `if (dblQuantity < 1)` (BizCarSv.SuggestPrice.cs:2846).
            //    ThĂ´ng Ä‘iá»‡p nĂ³i "lá»›n hÆ¡n 0" nhÆ°ng ngÆ°á»¡ng tháº­t lĂ  **>= 1** â‡’ 0.5 bá»‹ cháº·n. Giá»¯ nguyĂªn cáº£ hai.
            if (dto.Quantity < 1) return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng váº­t tÆ° pháº£i lá»›n hÆ¡n 0!" });
            if (string.IsNullOrWhiteSpace(dto.VINCode)) return Results.BadRequest(new { error = "VIN khĂ´ng Ä‘Æ°á»£c trá»‘ng" });
            if (string.IsNullOrWhiteSpace(dto.RequestOrderNo)) return Results.BadRequest(new { error = "Sá»‘ yĂªu cáº§u giao hĂ ng khĂ´ng Ä‘Æ°á»£c trá»‘ng" });
            var content = (dto.Content ?? "").Trim();
            if (content.Length == 0) return Results.BadRequest(new { error = "TĂ¬nh tráº¡ng há»ng vĂ  NN ban Ä‘áº§u khĂ´ng Ä‘Æ°á»£c trá»‘ng" });
            // đŸ”´ NgÆ°á»¡ng 256 láº¥y tá»« biáº¿n `int iLength = 256` (dĂ²ng 451), KHĂ”NG pháº£i 200 nhÆ° Mst_DeliveryLocation.
            if (content.Length > 256) return Results.BadRequest(new { error = "TĂ¬nh tráº¡ng há»ng vĂ  NN ban Ä‘áº§u khĂ´ng Ä‘Æ°á»£c > 256 kĂ½ tá»±" });
            if (dto.DeliveryDateTime is null) return Results.BadRequest(new { error = "NgĂ y giao nháº­n khĂ´ng Ä‘Æ°á»£c trá»‘ng" });
            if (string.IsNullOrWhiteSpace(dto.DeliveryBy)) return Results.BadRequest(new { error = "NgÆ°á»i giao nháº­n khĂ´ng Ä‘Æ°á»£c trá»‘ng" });
            if (string.IsNullOrWhiteSpace(dto.TransportUnit)) return Results.BadRequest(new { error = "ÄÆ¡n vá»‹ váº­n táº£i khĂ´ng Ä‘Æ°á»£c trá»‘ng" });

            var no = existingC?.OrderComplainNo ?? (cmpNoIn.Length > 0 ? cmpNoIn : "CMP" + DateTime.Now.ToString("yyMMddHHmmss"));
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var c = new OrderComplain
            {
                OrgId = t.OrgId, OrderComplainNo = no, OrderPartNo = orderNo,
                ComplainType = dto.ComplainType, Content = content,
                DMSStatus = "P", TSTStatus = "1",   // nguá»“n set TSTStatus=1 (Chá» duyá»‡t) NGAY khi táº¡o, khĂ´ng Ä‘á»ƒ rá»—ng
                DealerCode = dto.DealerCode,
                PartCode = dto.PartCode, VieName = dto.VieName, Quantity = dto.Quantity, VINCode = dto.VINCode,
                RequestOrderNo = dto.RequestOrderNo,
                DeliveryDateTime = dto.DeliveryDateTime, DeliveryBy = dto.DeliveryBy, TransportUnit = dto.TransportUnit,
                // 4 trÆ°á»ng khĂ´ng báº¯t buá»™c cá»§a khá»‘i giao nháº­n/láº¯p Ä‘áº·t
                DeliveryLocation = dto.DeliveryLocation, ReceiveBy = dto.ReceiveBy,
                AssembleDateTime = dto.AssembleDateTime, AssembleBy = dto.AssembleBy,
                CreateBy = who, LogLUDTime = DateTime.Now, LogLUBy = who,
            };
            if (existingC is not null)
            {
                // Sá»¬A: giá»¯ NGUYĂN CreateDTime/CreateBy cá»§a báº£n ghi cÅ© (:2827-2828).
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
            dmsStatuses = new[] { new { code = "P", name = "Má»›i táº¡o" }, new { code = "A", name = "ÄĂ£ gá»­i" } },
            tstStatuses = complainTstStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            legacyTstMap = complainLegacyTstMap.Select(kv => new { legacy = kv.Key, code = kv.Value }),
            note = "MĂ£ TST nháº£y sá»‘ 1/15/21/31; nguá»“n set '1' NGAY KHI Táº O, khĂ´ng cĂ³ tráº¡ng thĂ¡i rá»—ng."
        })).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #893 â€” `Ser_OrderComplain_UpdTST`/`â€¦UpdTSTX` (NCC pháº£n há»“i khiáº¿u náº¡i, LIVE cáº£ hai cĂ¢y) â€” **1437/`2800 (51,5%)**
        // `BizCarSv.SuggestPrice.cs:3853` (vá») + `â€¦UpdTSTX:3979` (thĂ¢n tháº­t, cuá»‘i file â€” biĂªn E dĂ¹ng nhĂ¡nh dá»± phĂ²ng
        // vĂ¬ khĂ´ng cĂ²n hĂ m nĂ o sau nĂ³). HĂ ng Ä‘á»£i **29**.
        //
        // đŸ”´đŸ”´đŸ”´ **`SET t.TSTLUDTime = f.TSTLUDTime` NHÆ¯NG `TSTLUDTime` KHĂ”NG Há»€ CĂ“ TRONG Báº¢NG Táº M `#input_...`**:
        //   danh sĂ¡ch cá»™t Ä‘Æ°a vĂ o `MyBuildDBDT_Common` cho `#input_Ser_OrderComplain` chá»‰ cĂ³ TĂM cá»™t
        //   (`TSTOrderComplainNo, OrderComplainNo, DealerCode, TSTEmployeeCode, TSTSolution,
        //   TSTOrderComplainStatus, LogLUDTime, LogLUBy`) â€” **khĂ´ng cĂ³ `TSTLUDTime`** â€” nhÆ°ng cĂ¢u `UPDATE ... SET`
        //   láº¡i tham chiáº¿u `f.TSTLUDTime`. NgÆ°á»£c háº³n khuĂ´n #381 (cá»™t Ä‘Æ°á»£c TĂNH nhÆ°ng KHĂ”NG Ä‘Æ°á»£c SET): á»Ÿ Ä‘Ă¢y cá»™t Ä‘Æ°á»£c
        //   SET nhÆ°ng KHĂ”NG há» Ä‘Æ°á»£c ÄÆ¯A VĂ€O báº£ng táº¡m nguá»“n â‡’ tham chiáº¿u tá»›i cá»™t khĂ´ng tá»“n táº¡i trĂªn `#input_...`.
        // đŸ”´đŸ”´ **KHĂ”NG guard tá»“n táº¡i `OrderComplainNo` trÆ°á»›c khi UPDATE** â€” khĂ´ng cĂ³ báº¥t ká»³
        //   `Ser_OrderComplain_CheckDB(...)` nĂ o trong cáº£ vá» láº«n thĂ¢n; cĂ¢u `UPDATE ... INNER JOIN #input_...`
        //   sáº½ chá»‰ áº£nh hÆ°á»Ÿng 0 dĂ²ng náº¿u `OrderComplainNo` sai/khĂ´ng tá»“n táº¡i â€” **khĂ´ng nĂ©m lá»—i, khĂ´ng bĂ¡o `0 dĂ²ng`**
        //   â‡’ khiáº¿u náº¡i nĂ o NCC gĂµ sai sá»‘ váº«n nháº­n pháº£n há»“i "thĂ nh cĂ´ng" tá»« WS dĂ¹ **khĂ´ng cĂ³ gĂ¬ Ä‘Æ°á»£c ghi**.
        // đŸ”´ **KhĂ´ng kiá»ƒm miá»n giĂ¡ trá»‹ `TSTOrderComplainStatus`**: dĂ²ng chuáº©n hoĂ¡ bá»‹ COMMENT
        //   (`//strTSTOrderComplainStatus = TUtils.CUtils.StandardizeFlag(...)`) â‡’ **ca thá»© BA cá»§a há» #866/#890**,
        //   nay á»Ÿ luá»“ng khiáº¿u náº¡i Ä‘Æ¡n PT phĂ­a NCC.
        // âª Ghi cáº£ Main + WH luĂ´n luĂ´n; Dealer cĂ³ Ä‘iá»u kiá»‡n (`!bIsWSMain`) â€” Ä‘Ăºng khuĂ´n routing Ä‘Ă£ biáº¿t.
        // đŸ“Œ Mini: `POST /api/ordercomplains/{no}/update-tst` â€” vĂ¡ Cáº¢ HAI: guard tá»“n táº¡i (404 náº¿u sai sá»‘) + kiá»ƒm
        // miá»n giĂ¡ trá»‹ `TSTOrderComplainStatus` (`"1","15","21","31"`, theo taxonomy Ä‘Ă£ ghi á»Ÿ entity).
        app.MapPost("/api/ordercomplains/{no}/update-tst", async (string no, OrderComplainUpdTstDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var oc = await db.OrderComplains.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainNo == no);
            if (oc is null) return Results.NotFound(new { error = "Khong tim thay khieu nai â€” nguon KHONG bao loi o day (silent no-op), Mini bao 404 ro rang." });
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
                onlyExistsOnBoth893 = "#893: Ser_OrderComplain_UpdTST/UpdTSTX â€” BizCarSv.SuggestPrice.cs:3853/:3979, LIVE ca hai cay. UpdTSTX la ham cuoi file (bien E dung nhanh du phong)",
                tstludtimeReferencesMissingColumn = "SET t.TSTLUDTime = f.TSTLUDTime nhung TSTLUDTime KHONG CO trong 8 cot dua vao MyBuildDBDT_Common cho #input_Ser_OrderComplain â€” nguoc khuon #381 (cot duoc SET nhung KHONG duoc dua vao bang tam nguon, thay vi duoc tinh nhung khong duoc SET)",
                noExistenceGuardSilentNoop = "KHONG guard ton tai OrderComplainNo truoc UPDATE â€” UPDATE INNER JOIN chi anh huong 0 dong neu sai so, KHONG nem loi, KHONG bao 0 dong => NCC go sai van nhan phan hoi thanh cong tu WS du khong ghi gi. Mini FIX: tra 404 ro rang",
                noValueDomainCheckThirdOccurrence = "KHONG kiem mien gia tri TSTOrderComplainStatus â€” dong StandardizeFlag bi COMMENT. CA THU BA cua ho #866/#890, nay o luong khieu nai NCC",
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

            // Quy tráº¡ng thĂ¡i port cÅ© vá» mĂ£ nguá»“n trÆ°á»›c khi xĂ©t.
            var tst = complainLegacyTstMap.TryGetValue(c.TSTStatus, out var mappedTst) ? mappedTst : c.TSTStatus;

            if (action == "send")
            {
                if (c.DMSStatus != "P") return Results.BadRequest(new { error = "Chá»‰ gá»­i khiáº¿u náº¡i Má»›i táº¡o." });

                // ===== đŸ”´ #239 Gá»¬I SANG TST â€” `Ser_OrderComplain_SentTST` (BizCarSv.SuggestPrice.cs:3535) =====
                // CĂ¹ng khuĂ´n vá»›i `Req_PartPrice_SentTST`: gá»i API Bravo â†’ chá»‰ ghi khi `Status == "OK"`,
                // khĂ¡c thĂ¬ nĂ©m `Ser_OrderComplain_SentTST_SyncFail` vĂ  KHĂ”NG Ä‘á»•i tráº¡ng thĂ¡i.
                //
                // đŸ”´ KHĂC BIá»†T quan trá»ng so vá»›i YC bĂ¡o giĂ¡: update cá»§a khiáº¿u náº¡i Ä‘áº·t **Cáº¢ HAI** tráº¡ng thĂ¡i
                //    (:3757-3758) â€” `DMSOrderComplainStatus = Approved` **VĂ€**
                //    `TSTOrderComplainStatus = Pending` â‡’ **Äáº¶T Láº I tráº¡ng thĂ¡i TST vá» "1" ngay lĂºc gá»­i**.
                //    Port cÅ© chá»‰ cháº¡m DMS â‡’ khiáº¿u náº¡i tá»«ng bá»‹ xá»­ lĂ½ dá»Ÿ (TST=15) rá»“i gá»­i láº¡i sáº½ giá»¯ nguyĂªn 15,
                //    trong khi nguá»“n kĂ©o vá» "chá» duyá»‡t". Nay port Ä‘Ăºng.
                //    Nguá»“n chá»‰ Ä‘áº·t `LogLUDTime`/`LogLUBy` á»Ÿ Ä‘Ă¢y â€” KHĂ”NG cĂ³ ApprDTime/ApprBy nhÆ° YC bĂ¡o giĂ¡.
                var syncOkC = string.IsNullOrWhiteSpace(dto?.SyncStatus) || string.Equals(dto!.SyncStatus, "OK", StringComparison.OrdinalIgnoreCase);
                if (!syncOkC)
                    return Results.BadRequest(new
                    {
                        error = "Äá»“ng bá»™ khiáº¿u náº¡i sang TST tháº¥t báº¡i â€” khĂ´ng Ä‘á»•i tráº¡ng thĂ¡i.",
                        syncStatus = dto?.SyncStatus, description = dto?.SyncDescription,
                    });

                var whoC = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
                var nowC = DateTime.Now;
                c.DMSStatus = "A";
                tst = "1";                  // đŸ”´ nguá»“n Äáº¶T Láº I TSTOrderComplainStatus = Pending
                c.LogLUDTime = nowC; c.LogLUBy = whoC;
            }
            else
            {
                if (c.DMSStatus != "A") return Results.BadRequest(new { error = "DMS chÆ°a gá»­i khiáº¿u náº¡i." });
                if (action == "process")
                {
                    if (tst != "1") return Results.BadRequest(new { error = "Chá»‰ chuyá»ƒn sang Äang xá»­ lĂ½ khi Ä‘ang Chá» duyá»‡t." });
                    tst = "15";
                }
                else
                {
                    // Káº¿t cá»¥c: CHáº¤P THUáº¬N (31) hoáº·c KHĂ”NG cháº¥p thuáº­n (21) â€” hai Ä‘Æ°á»ng riĂªng, khĂ´ng gá»™p.
                    if (tst is not ("1" or "15")) return Results.BadRequest(new { error = "Khiáº¿u náº¡i Ä‘Ă£ cĂ³ káº¿t luáº­n." });
                    if (string.IsNullOrWhiteSpace(dto.Resolution))
                        return Results.BadRequest(new { error = "Pháº£i ghi ná»™i dung káº¿t luáº­n." });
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


        // ===== đŸ”´ #402 NHáº¬P DĂ’NG ÄÆ N Äáº¶T PHá»¤ TĂ™NG Tá»ª EXCEL (`FrmOrderPartCreate.btnImport_Click`) =====
        // ÄĂ¢y lĂ  **bÆ°á»›c chuáº©n bá»‹ dá»¯ liá»‡u ngay trĂªn mĂ¡y tráº¡m**, trÆ°á»›c khi báº¥m LÆ°u â€” nĂªn nĂ³ khĂ´ng Ä‘i qua
        // táº§ng WS/biz nĂ o; toĂ n bá»™ luáº­t náº±m trong form. Port thĂ nh má»™t endpoint nháº­n **dĂ²ng Ä‘Ă£ Ä‘á»c tá»« Excel**.
        //
        // đŸ”´ **HEADER á» DĂ’NG 2**: `ExcelImport.Query(file, Tbl_SerMSTPart, "A2")` â€” client pháº£i parse Ä‘Ăºng váº­y.
        // đŸ”´ **LEFT JOIN Vá»I MASTER PHá»¤ TĂ™NG theo `PartCode`** Ä‘á»ƒ láº¥y `PartID` Â· `Unit` Â· `VieName`
        //   â‡’ **file Excel chá»‰ cáº§n MĂƒ**; tĂªn vĂ  Ä‘Æ¡n vá»‹ **luĂ´n láº¥y tá»« master**, ngÆ°á»i dĂ¹ng gĂµ gĂ¬ cÅ©ng bá»‹ thay.
        //   â ï¸ TrÆ°á»›c khi join, form cĂ²n **XOĂ cá»™t `VieName`** khá»i báº£ng Excel náº¿u cĂ³ (Ä‘á»ƒ join ghi Ä‘Ă¨ sáº¡ch),
        //     vĂ  **thĂªm** hai cá»™t `BeforeTax` / `AfterTax` kiá»ƒu decimal náº¿u file thiáº¿u.
        // đŸ”´ **KHá»¬ TRĂ™NG MĂƒ â€” GIá»® ÄĂNG Má»˜T DĂ’NG** (chĂº thĂ­ch nguá»“n `20121015 lap phu tung, chi giu 1 ma phu tung`):
        //   gáº·p mĂ£ xuáº¥t hiá»‡n â‰¥ 2 láº§n thĂ¬ xoĂ¡ dĂ²ng hiá»‡n táº¡i rá»“i **quay láº¡i quĂ©t tá»« Ä‘áº§u** (`j = 0`).
        //   â‡’ Káº¿t quáº£: má»—i mĂ£ cĂ²n **má»™t** dĂ²ng. **KHĂ”NG cá»™ng dá»“n sá»‘ lÆ°á»£ng** â€” cĂ¡c dĂ²ng trĂ¹ng bá»‹ **vá»©t bá»**,
        //     nĂªn tá»•ng sá»‘ lÆ°á»£ng Ä‘áº·t **giáº£m Ä‘i** so vá»›i file gá»‘c. ÄĂ¢y lĂ  chá»— dá»… hiá»ƒu nháº§m nháº¥t.
        // â ï¸ Guard 'mĂ£ phá»¥ tĂ¹ng khĂ´ng Ä‘Æ°á»£c rá»—ng' **Ä‘Ă£ bá»‹ COMMENT** â‡’ dĂ²ng **thiáº¿u mĂ£ váº«n lá»t vĂ o lÆ°á»›i**,
        //   vĂ  vĂ¬ vĂ²ng khá»­ trĂ¹ng chá»‰ cháº¡y khi mĂ£ **khĂ¡c rá»—ng** nĂªn **nhiá»u dĂ²ng rá»—ng cĂ¹ng tá»“n táº¡i**.
        //   Giá»¯ 1:1 vĂ  tráº£ cá» `blankPartCodeRows` thay vĂ¬ tá»± cháº·n.
        app.MapPost("/api/orderparts/import-lines", async (OrderPartImportDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = dto.Rows ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng nĂ o trong file." });

            // --- KHá»¬ TRĂ™NG: má»—i mĂ£ giá»¯ ÄĂNG Má»˜T dĂ²ng; dĂ²ng Rá»–NG mĂ£ thĂ¬ giá»¯ háº¿t (guard Ä‘Ă£ bá»‹ comment).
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

            // --- LEFT JOIN master: tĂªn + Ä‘Æ¡n vá»‹ LUĂ”N láº¥y tá»« master, bá» qua giĂ¡ trá»‹ trong file.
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
                    partName = m?.PartName,        // LEFT JOIN â‡’ khĂ´ng cĂ³ master thĂ¬ Ä‘á»ƒ trá»‘ng
                    unit = m?.Unit,
                    quantity = r.Quantity,
                    beforeTax = r.BeforeTax ?? 0m, // form Tá»° THĂM hai cá»™t nĂ y náº¿u file thiáº¿u
                    afterTax = r.AfterTax ?? 0m,
                    description = r.Description,
                };
            }).ToList();

            return Results.Ok(new
            {
                inputRows = rows.Count, count = lines.Count, lines,
                droppedDuplicates, duplicateCount = droppedDuplicates.Count,
                blankPartCodeRows, notInMaster,
                headerRowNote = "Excel gá»‘c Ä‘á»c báº±ng ExcelImport.Query(file, \"A2\") â‡’ HEADER á» DĂ’NG 2.",
                dedupNote = "MĂ£ trĂ¹ng bá»‹ Vá»¨T Bá», KHĂ”NG cá»™ng dá»“n sá»‘ lÆ°á»£ng â‡’ tá»•ng sá»‘ lÆ°á»£ng Ä‘áº·t GIáº¢M so vá»›i file gá»‘c.",
                masterOverrideNote = "TĂªn vĂ  Ä‘Æ¡n vá»‹ LUĂ”N láº¥y tá»« master phá»¥ tĂ¹ng (left join theo mĂ£); giĂ¡ trá»‹ trong "
                    + "file bá»‹ bá» qua â€” form cĂ²n xoĂ¡ háº³n cá»™t VieName trÆ°á»›c khi join.",
                blankGuardNote = "Guard 'mĂ£ khĂ´ng Ä‘Æ°á»£c rá»—ng' ÄĂƒ Bá» COMMENT trong nguá»“n â‡’ dĂ²ng thiáº¿u mĂ£ váº«n lá»t; "
                    + "vĂ  vĂ²ng khá»­ trĂ¹ng bá» qua dĂ²ng rá»—ng nĂªn nhiá»u dĂ²ng rá»—ng cĂ¹ng tá»“n táº¡i.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/orderparts/statuses", () => Results.Ok(new
        {
            orderPartStatus = orderPartStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            supplierStatus = orderPartSupplierStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            orderPartType = new[] { "TST", "OTHER" },
            legacyMap = orderPartLegacyStatusMap.Select(kv => new { legacy = kv.Key, code = kv.Value }),
            note = "MĂ£ NCC nháº£y 1/2/4/7 â€” KHĂ”NG liĂªn tá»¥c; Ä‘á»«ng suy ra 3/5/6.",
        })).RequireAuthorization();


        // ===== đŸ”´ #401 TĂŒM ÄÆ N Äáº¶T PHá»¤ TĂ™NG â€” 17 THAM Sá», TOĂN Tá»¬ KHĂC NHAU Tá»ªNG Ă” =====
        // Nguá»“n: `FrmOrderPartSearch` â†’ `zz.Service_WH.Ser_Part_OrderGet_StatusList_WH` (17 tham sá»‘).
        // TrÆ°á»›c lÆ°á»£t nĂ y endpoint chá»‰ cĂ³ **5** bá»™ lá»c â‡’ mÆ°á»i hai Ă´ tĂ¬m kiáº¿m cá»§a mĂ n **khĂ´ng dĂ¹ng Ä‘Æ°á»£c**.
        //
        // đŸ”´ **TOĂN Tá»¬ KHĂ”NG Äá»’NG NHáº¤T** â€” táº§ng service dá»±ng chuá»—i Ä‘iá»u kiá»‡n, má»—i Ă´ má»™t kiá»ƒu:
        //   Â· `"=" + giĂ¡ trá»‹`  (khá»›p CHĂNH XĂC): `SupplierID` Â· `UserCreateCode` Â· `CreateDate`
        //     Â· `TypeOrder` Â· `PartialShipment` Â· `TypeTransport`
        //   Â· `"like %â€¦%"` (CHá»¨A): `OrderNo` Â· `OrderNoUser` Â· `OrderConfirmNo`
        //   Â· `Status`: truyá»n **NGUYĂN**, vĂ¬ báº£n thĂ¢n nĂ³ Ä‘Ă£ lĂ  **DANH SĂCH** tráº¡ng thĂ¡i (tĂªn hĂ m `StatusList`).
        //   â ï¸ `ReceivePartDate` dá»±ng báº±ng `"" + giĂ¡ trá»‹` â€” **KHĂ”NG cĂ³ toĂ¡n tá»­** nhÆ° cĂ¡c Ă´ anh em.
        // đŸ”´ **DANH SĂCH MĂƒ PHá»¤ TĂ™NG**: ná»‘i báº±ng `String.Join("%|%", lstPartCode)` rá»“i bá»c `"%" + â€¦ + "%"`
        //   â‡’ má»—i mĂ£ lĂ  má»™t phĂ©p **CHá»¨A**, cĂ¡c mĂ£ **OR** vá»›i nhau (`|` lĂ  dáº¥u phĂ¢n tĂ¡ch cá»§a
        //   `BuildClauseConditionList`) â€” **KHĂ”NG pháº£i khá»›p chĂ­nh xĂ¡c** nhÆ° trá»±c giĂ¡c.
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
                // Nguá»“n nháº­n DANH SĂCH tráº¡ng thĂ¡i (ngÄƒn cĂ¡ch `|`), khĂ´ng pháº£i má»™t mĂ£.
                var codes = status.Split('|', StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => orderPartLegacyStatusMap.TryGetValue(x.Trim(), out var mp) ? mp : x.Trim())
                    .ToList();
                q = q.Where(o => o.OrderPartStatus != null && codes.Contains(o.OrderPartStatus));
            }
            if (!string.IsNullOrWhiteSpace(supplier)) q = q.Where(o => o.SupplierCode == supplier);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(o => o.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(supplierStatus)) q = q.Where(o => o.SupplierStatus == supplierStatus!.Trim());
            if (!string.IsNullOrWhiteSpace(orderPartType)) q = q.Where(o => o.OrderPartType == orderPartType!.Trim().ToUpperInvariant());

            // --- #401 NhĂ³m CHá»¨A (`like %â€¦%`).
            if (!string.IsNullOrWhiteSpace(orderNo))
                q = q.Where(o => o.OrderPartNo.Contains(orderNo!.Trim()));
            if (!string.IsNullOrWhiteSpace(orderNoUser))
                q = q.Where(o => o.OrderNoUser != null && o.OrderNoUser.Contains(orderNoUser!.Trim()));
            if (!string.IsNullOrWhiteSpace(orderConfirmNo))
                q = q.Where(o => o.ConfirmNo != null && o.ConfirmNo.Contains(orderConfirmNo!.Trim()));

            // --- #401 NhĂ³m KHá»P CHĂNH XĂC (`=`).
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
            // â ï¸ Nguá»“n dá»±ng Ă´ nĂ y KHĂ”NG kĂ¨m toĂ¡n tá»­ (`"" + giĂ¡ trá»‹`), khĂ¡c cĂ¡c Ă´ anh em â€” giá»¯ nguyĂªn lĂ  so báº±ng NGĂ€Y.
            if (receivePartDate is not null)
            {
                var r0 = receivePartDate.Value.Date; var r1 = r0.AddDays(1);
                q = q.Where(o => o.ReceivePartDate >= r0 && o.ReceivePartDate < r1);
            }
            if (fromSendDate is not null) q = q.Where(o => o.SentAt >= fromSendDate);
            if (toSendDate is not null) q = q.Where(o => o.SentAt <= toSendDate);

            // --- #401 DANH SĂCH mĂ£ phá»¥ tĂ¹ng: má»—i mĂ£ lĂ  CHá»¨A, cĂ¡c mĂ£ OR vá»›i nhau.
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
                // #234: 22 cá»™t bá»• sung (Â§12 â€” cĂ³ máº·t á»Ÿ cáº£ GET láº«n POST)
                o.DealerCode, o.SupplierID, o.PartGroupID, o.DeliveryFormCode, o.DeliveryLocationCode,
                o.EstimatedDeliverDate, o.VIN, o.Remark,
                o.RequestSuppierDate, o.ResponseSuppierDate, o.OrderSuppierNo,
                o.SupplierStatus, o.OrderPartType, o.TSTID, o.SupplierLUDTime,
                // #389 Â§12: tam cot cua man SUA don dat phu tung
                o.OrderNoUser, o.ReceivePartDate, o.ApprovedDate, o.ConfirmNo, o.CusCharges, o.HTCConfirm, o.PartialShipment, o.TypeTransport,
                o.TotalValOrderBeforeDc, o.TotalValOrderAfterDc, o.TotalValOrderAfterVAT, o.ValDiscount,
                o.CreateBy, o.ApprBy, o.FinishBy, o.LogLUDateTime, o.LogLUBy,
                lines = db.OrderPartLines.Count(l => l.OrgId == t.OrgId && l.OrderPartId == o.Id),
                total = db.OrderPartLines.Where(l => l.OrgId == t.OrgId && l.OrderPartId == o.Id).Sum(l => (decimal?)(l.OrderQty * l.Price)) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== đŸ”´ #240 SAVE = UPSERT + XOĂ, vĂ  8 GUARD cá»§a `Ser_Order_Part_Save` =====
        // Nguá»“n: `TERP.BizCarSv/BizCarSv.A.02.OrderPart.cs:193-405` (md5 72e6623f, 5014 dĂ²ng â€” khá»›p 2 mĂ¡y).
        // Port cÅ© coi POST lĂ  "luĂ´n táº¡o má»›i": tá»± sinh `OrderPartNo`, khĂ´ng cĂ³ Ä‘Æ°á»ng sá»­a, khĂ´ng cĂ³ Ä‘Æ°á»ng xoĂ¡,
        // vĂ  chá»‰ kiá»ƒm 2 Ä‘iá»u kiá»‡n. Nguá»“n thĂ¬ `Ser_Order_Part_Save` lĂ  **má»™t hĂ m ba vai**:
        //
        //  A. `bIsDelete = (FlagIsDelete == "Y")` (:235).
        //  B. `Ser_Order_Part_CheckDB` â†’ **CHÆ¯A tá»“n táº¡i**:
        //       Â· Ä‘ang XOĂ â‡’ `goto MyCodeLabel_Done` = **THĂ€NH CĂ”NG im láº·ng** (xoĂ¡ thá»© khĂ´ng cĂ³ = idempotent,
        //         KHĂ”NG bĂ¡o lá»—i 404). Giá»¯ Ä‘Ăºng.
        //       Â· khĂ´ng xoĂ¡ â‡’ táº¡o má»›i.
        //  C. **ÄĂƒ tá»“n táº¡i** â‡’ đŸ”´ `OrderPartStatus` **pháº£i lĂ  `Pending`**, khĂ¡c â‡’ `Save_InvalidOrderPartStatus`.
        //       â‡’ Ä‘Æ¡n Ä‘Ă£ duyá»‡t/hoĂ n thĂ nh/tá»« chá»‘i thĂ¬ **khĂ´ng sá»­a vĂ  khĂ´ng xoĂ¡ Ä‘Æ°á»£c**.
        //  D. Khi sá»­a: `CreateDTime`/`CreateBy` **giá»¯ NGUYĂN cá»§a báº£n ghi cÅ©** (:293-294), khĂ´ng ghi Ä‘Ă¨.
        //
        // TĂM guard, giá»¯ nguyĂªn thĂ´ng Ä‘iá»‡p tiáº¿ng Viá»‡t cá»§a nguá»“n:
        //  1. `PartGroupID` rá»—ng â‡’ "PhĂ¢n nhĂ³m váº­t tÆ° khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!" (:336)
        //  2. `SupplierID` rá»—ng â‡’ "NhĂ  cung cáº¥p khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!" (:350)
        //  3. `SupplierID` khĂ´ng cĂ³ trong `Ser_Mst_Supplier` â‡’ **CĂ™NG thĂ´ng Ä‘iá»‡p** "NhĂ  cung cáº¥p khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!"
        //     (:375 â€” nguá»“n dĂ¹ng láº¡i Ä‘Ăºng cĂ¢u Ä‘Ă³ dĂ¹ nghÄ©a lĂ  "khĂ´ng tá»“n táº¡i"; giá»¯ nguyĂªn, khĂ´ng "sá»­a cho Ä‘Ăºng").
        //  4-5. Khi `OrderPartType == "TST"`: `Mst_DeliveryForm_CheckDB(Exist=Yes, Active)` â‡’ hĂ¬nh thá»©c giao hĂ ng
        //     pháº£i Tá»’N Táº I vĂ  ÄANG HOáº T Äá»˜NG.
        //  6. đŸ”´ `DeliveryFormCode == TConst.DeliveryFormCode.BAOHANH` â‡’ **VIN báº¯t buá»™c**:
        //     "HĂ¬nh thá»©c Báº£o hĂ nh VIN báº¯t buá»™c nháº­p!" â€” â ï¸ háº±ng `BAOHANH` cĂ³ giĂ¡ trá»‹ **"2"**, KHĂ”NG pháº£i chuá»—i
        //     "BAOHANH" (Const.Main.cs:628-631). So sĂ¡nh nháº§m báº±ng tĂªn háº±ng = guard cháº¿t cĂ¢m.
        //  7-8. Hai guard sáºµn cĂ³ (nhĂ  cung cáº¥p, Ă­t nháº¥t 1 dĂ²ng).
        //
        // â ï¸ KHĂ”NG port guard `EstimatedDeliverDate >= hĂ´m nay`: cáº£ khá»‘i bá»‹ **COMMENT** á»Ÿ nguá»“n (:390-403).
        // ===== đŸ”´ #346 HAI Cá»˜T SWEEP BĂO "CHáº¾T" nhÆ°ng **KHĂ”NG PHáº¢I GAP** â€” káº¿t luáº­n sau khi tra nguá»“n =====
        // `OrderPart.TSTID` / `OrderPartLine.TSTID`: trong toĂ n `TERP.BizCarSv` chá»‰ xuáº¥t hiá»‡n á»Ÿ **má»‡nh Ä‘á» tra**
        //   (`and t.TSTID = @objTSTID`); **má»i cĂ¢u GHI Ä‘á»u bá»‹ comment** (`A.02.OrderPart.cs:3334/3344`)
        //   â‡’ há»‡ TST ghi tháº³ng vĂ o CSDL, khĂ´ng qua táº§ng biz nĂ y. KhĂ´ng tá»± bá»‹a Ä‘Æ°á»ng ghi (lá»‡ #299).
        // `OrderPart.ValDiscount`: nguá»“n **KHĂ”NG cĂ³ cá»™t nĂ y**. `objValDiscount` chá»‰ lĂ  **TĂN THAM Sá»**, vĂ 
        //   nĂ³ Ä‘Æ°á»£c gĂ¡n vĂ o cá»™t `DiscountRate` cá»§a báº£ng CHI TIáº¾T:
        //   `dt_OrderPart_Detail.Rows[0]["DiscountRate"] = objValDiscount;` (`:4913`)
        //   â‡’ `ValDiscount` lĂ  cá»™t **ma** do port Ä‘áº·t theo tĂªn tham sá»‘. Giá»¯ nguyĂªn (xoĂ¡ cá»™t lĂ  Ä‘á»•i lÆ°á»£c Ä‘á»“
        //     ngoĂ i pháº¡m vi lÆ°á»£t nĂ y) nhÆ°ng ghi rĂµ Ä‘á»ƒ khĂ´ng ai Ä‘i tĂ¬m Ä‘Æ°á»ng ghi cho nĂ³ ná»¯a.
        // ===== đŸ”´đŸ”´đŸ”´ #890 â€” `Ser_Order_Part_UpdateTST`/`â€¦UpdateTSTX` (NCC cáº­p nháº­t Ä‘Æ¡n TST, LIVE cáº£ hai cĂ¢y) â€” **1434/`2800 (51,2%)**
        // `BizCarSv.A.02.OrderPart.cs:4063` (vá») + `â€¦UpdateTSTX:3544` (519 dĂ²ng, thĂ¢n tháº­t). HĂ ng Ä‘á»£i **29**.
        // â ï¸ KhĂ¡c `Ser_Order_Part_SaveTST` (:1129) â€” hĂ m Ä‘Ă³ chá»‰ gá»i `SaveX` (ÄĂƒ port á»Ÿ #240/#234, cĂ¹ng thĂ¢n vá»›i
        // `Ser_Order_Part_Save`) â‡’ KHĂ”NG cáº§n port riĂªng. `UpdateTSTX` lĂ  thĂ¢n RIĂNG cá»§a phĂ­a NCC, chÆ°a tá»«ng Ä‘á»c.
        //
        // â›” **Tá»± Ä‘Ă­nh chĂ­nh trong lĂºc Ä‘á»c**: thoáº¡t tiĂªn nghi `OrderPartStatusDtl` bá»‹ Ă©p vá» `Pending` trĂªn Má»ŒI dĂ²ng
        // má»—i láº§n NCC cáº­p nháº­t (`drScan["OrderPartStatusDtl"] = TConst.OrderPartStatus.Pending`, khĂ´ng Ä‘iá»u kiá»‡n) â€”
        // Ä‘á»c tiáº¿p xuá»‘ng khá»‘i `UPDATE` má»›i tháº¥y **`zzB_Update_Ser_Order_PartDtl_ClauseSet_zzE` KHĂ”NG há» nháº¯c
        // `OrderPartStatusDtl`** trong SET clause â‡’ giĂ¡ trá»‹ Ä‘Æ°á»£c tĂ­nh, Ä‘Æ°á»£c Ä‘Æ°a vĂ o báº£ng táº¡m `#input_...` qua
        // `MyBuildDBDT_Common` (cáº£ ba CSDL), nhÆ°ng **KHĂ”NG BAO GIá»œ cháº¡m báº£ng tháº­t** â€” chá»‰ lĂ  tĂ­nh toĂ¡n cháº¿t, khĂ´ng
        // pháº£i ghi Ä‘Ă¨ tráº¡ng thĂ¡i dĂ²ng nhÆ° tĂ´i nghi lĂºc Ä‘áº§u (#362: Ä‘á»c háº¿t vĂ¹ng áº£nh hÆ°á»Ÿng trÆ°á»›c khi káº¿t luáº­n).
        // đŸ”´đŸ”´ **KHĂ”NG kiá»ƒm miá»n giĂ¡ trá»‹ cá»§a `strSupplierStatus`** trÆ°á»›c khi ghi â€” guard duy nháº¥t lĂ 
        // `Ser_Order_Part_CheckTST(..., strOrderPartStatusListToCheck="", strSupplierStatusListToCheck="")` (chá»‰
        // xĂ¡c nháº­n TSTID Tá»’N Táº I, khĂ´ng háº¡n cháº¿ TRáº NG THĂI HIá»†N Táº I láº«n giĂ¡ trá»‹ Má»I) â‡’ NCC gá»­i báº¥t ká»³ chuá»—i nĂ o
        // cÅ©ng Ä‘Æ°á»£c ghi tháº³ng vĂ o `SupplierStatus`. **Ca thá»© hai cá»§a há» #866** (`SerStockOutOrderStatusUpdate`),
        // nay á»Ÿ luá»“ng Ä‘Æ¡n Ä‘áº·t PT phĂ­a NCC.
        // đŸ”´ **Dá»n báº£ng táº¡m KHĂ”NG Äá»I Xá»¨NG**: `--drop table #input_Ser_Order_Part;` bá»‹ **comment**, cĂ²n ngay dĂ²ng
        // dÆ°á»›i `drop table #input_Ser_Order_PartDtl;` **cháº¡y tháº­t** â€” cĂ¹ng khá»‘i "Clear For Debug", má»™t báº£ng dá»n má»™t
        // báº£ng khĂ´ng, khĂ¡c háº³n kiá»ƒu "cáº£ hai Ä‘á»u comment cĂ³ chá»§ Ä‘Ă­ch" Ä‘Ă£ gáº·p á»Ÿ #888.
        // âª Ghi cáº£ **Main + WH luĂ´n luĂ´n**, **Dealer cĂ³ Ä‘iá»u kiá»‡n** (`if (!bIsWSMain)`) â€” Ä‘Ăºng khuĂ´n routing Ä‘Ă£ biáº¿t.
        // đŸ“Œ Mini: `POST /api/orderparts/{no}/update-tst` â€” thĂªm **kiá»ƒm miá»n giĂ¡ trá»‹** `SupplierStatus` (vĂ¡ #866),
        // cáº­p nháº­t Ä‘Ăºng cĂ¡c cá»™t tháº­t (khĂ´ng Ä‘á»¥ng `OrderPartStatusDtl` â€” giá»¯ hĂ nh vi ÄĂƒ ÄO, khĂ´ng pháº£i hĂ nh vi tĂ´i
        // nghi ban Ä‘áº§u).
        // ===== đŸ”´đŸ”´đŸ”´ #891 â€” `Ser_Order_Part_UpdTST`/`â€¦UpdTSTX` (NCC gĂ¡n sá»‘ PO + xĂ¡c nháº­n, khĂ¡c `UpdateTST`/#890) â€” **1435/`2800 (51,3%)**
        // `BizCarSv.A.02.OrderPart.cs:4191` (vá») + `â€¦UpdTSTX:4319` (561 dĂ²ng, thĂ¢n tháº­t). TĂªn **ráº¥t giá»‘ng** #890
        // (`UpdTST` vs `UpdateTST`) nhÆ°ng khĂ¡c háº³n: Ä‘á»‹nh vá»‹ theo `OrderPartNo` (khĂ´ng pháº£i `TSTID`), vĂ  GĂN thĂªm
        // `OrderSuppierNo` (sá»‘ Ä‘Æ¡n phĂ­a NCC) â€” bÆ°á»›c "NCC xĂ¡c nháº­n + cáº¥p sá»‘ PO", khĂ¡c bÆ°á»›c "NCC Ä‘á»•i tráº¡ng thĂ¡i/giĂ¡"
        // cá»§a #890.
        //
        // đŸ”´đŸ”´đŸ”´ **GAP CHá»¨C NÄ‚NG THáº¬T GIá»®A HAI ANH EM: `UpdTST` TĂNH Láº I Tá»”NG Äáº¦U ÄÆ N, `UpdateTST` (#890) THĂŒ KHĂ”NG**:
        //   Sau khi ghi giĂ¡ dĂ²ng, `UpdTSTX` cháº¡y TIáº¾P má»™t khá»‘i SQL thá»© hai: dá»±ng `#tbl_Ser_Order_PartDtl_Filter`
        //   (Ä‘á»c Láº I tá»« báº£ng tháº­t `Ser_Order_PartDtl` vá»«a ghi), tĂ­nh `Sum(TPBeforeDc)/Sum(TPAfterDc)/Sum(TPAfterVAT)`
        //   rá»“i `UPDATE Ser_Order_Part SET TotalValOrderBeforeDc/AfterDc/AfterVAT` (máº«u ÄĂNG cá»§a #236). `UpdateTSTX`
        //   (#890) **khĂ´ng cĂ³ bÆ°á»›c nĂ y** â‡’ náº¿u NCC sá»­a giĂ¡ dĂ²ng qua Ä‘Æ°á»ng `UpdateTST` thay vĂ¬ `UpdTST`, **tá»•ng Ä‘áº§u
        //   Ä‘Æ¡n trá»Ÿ nĂªn Lá»–I THá»œI** (váº«n giá»¯ sá»‘ cÅ©) trong khi giĂ¡ dĂ²ng Ä‘Ă£ Ä‘á»•i â€” hai Ä‘Æ°á»ng cĂ¹ng sá»­a Ä‘Æ°á»£c giĂ¡ dĂ²ng,
        //   chá»‰ Má»˜T Ä‘Æ°á»ng cáº­p nháº­t Ä‘Ăºng tá»•ng. â ï¸ Ghi ná»£ cho vĂ²ng sau: xĂ©t bá»• sung bÆ°á»›c tĂ­nh láº¡i tá»•ng vĂ o `#890`.
        // â ï¸ **Rá»¦I RO ÄÆ N Vá» `DiscountRate` GIá»®A HAI ANH EM â€” Cáº¦N XĂC MINH NGHIá»†P Vá»¤, CHÆ¯A KHáº²NG Äá»NH LĂ€ Lá»–I**:
        //   `UpdTSTX` ghi `t.DiscountRate = f.DiscountRate **\* 100**` á»Ÿ khá»‘i ghi Ä‘áº§u, rá»“i khá»‘i tĂ­nh láº¡i tá»•ng Ä‘á»c Láº I
        //   giĂ¡ trá»‹ Ä‘Ă³ (Ä‘Ă£ Ă—100) qua `(f.DiscountRate**/100**)` trong cĂ´ng thá»©c `UPAfterDc` â‡’ **tá»± nháº¥t quĂ¡n Ná»˜I Bá»˜**
        //   náº¿u client gá»­i `DiscountRate` dáº¡ng PHĂ‚N Sá» (`0.05` = 5%). `UpdateTSTX` (#890) thĂ¬ ghi
        //   `t.DiscountRate = f.DiscountRate` **KHĂ”NG nhĂ¢n** â€” chá»‰ Ä‘Ăºng náº¿u client cá»§a Ä‘Æ°á»ng ÄĂ“ gá»­i dáº¡ng Sá» NGUYĂN
        //   PHáº¦N TRÄ‚M (`5` = 5%). â‡’ KhĂ´ng tá»± suy luáº­n Ä‘Æ°á»ng nĂ o Ä‘Ăºng (khĂ´ng cĂ³ tĂ i liá»‡u WSDL Ä‘á»ƒ Ä‘á»‘i chiáº¿u quy Æ°á»›c
        //   client TST tháº­t) â€” ghi RĂ• lĂ  Rá»¦I RO ÄÆ N Vá» cáº§n xĂ¡c minh, theo Ä‘Ăºng ká»· luáº­t #362/#364 (Ä‘o Ä‘Æ°á»£c thĂ¬ má»›i
        //   káº¿t luáº­n lĂ  lá»—i; á»Ÿ Ä‘Ă¢y tĂ´i CHá»ˆ Ä‘o Ä‘Æ°á»£c ráº±ng cĂ´ng thá»©c ná»™i bá»™ má»—i hĂ m tá»± nháº¥t quĂ¡n, KHĂ”NG Ä‘o Ä‘Æ°á»£c quy Æ°á»›c
        //   client tháº­t giá»¯a hai luá»“ng WS cĂ³ khá»›p nhau hay khĂ´ng).
        // đŸ”´ `strFunctionName = "Ser_Order_Part_**Update**TSTX"` trong CHĂNH thĂ¢n `UpdTSTX` â€” **mÆ°á»£n tĂªn hĂ m khĂ¡c**,
        //   cĂ¹ng khuĂ´n vá»›i #879/#890 (log/telemetry quy sai hĂ m), láº§n nĂ y giá»¯a hai hĂ m CĂ™NG Má»˜T Cáº¶P wrapper/thĂ¢n.
        // âª **`UpdTST` tá»± tĂ­nh láº¡i server-side** (`UPAfterDc`/`TPAfterDc`/`ValVAT`/`TPAfterVAT` tá»« `UPBeforeDc`/
        //   `DiscountRate`/`VAT`/`QtyAppr` báº±ng cĂ´ng thá»©c SQL) â€” KHĂ”NG tin sá»‘ client tĂ­nh sáºµn, Ä‘á»‘i láº­p háº³n `UpdateTST`
        //   (nháº­n nguyĂªn sá»‘ client gá»­i, khĂ´ng kiá»ƒm/khĂ´ng tĂ­nh láº¡i) â€” hai triáº¿t lĂ½ khĂ¡c nhau trong CĂ™NG cáº·p hĂ m.
        // đŸ“Œ Mini: `POST /api/orderparts/{no}/update-tst-supplier` â€” server tá»± tĂ­nh cĂ´ng thá»©c (máº«u #236), tĂ­nh láº¡i
        // Tá»”NG Ä‘áº§u Ä‘Æ¡n (vĂ¡ GAP so vá»›i #890), giá»¯ nguyĂªn quy Æ°á»›c `DiscountRate` NHÆ¯ NGUá»’N (khĂ´ng tá»± "sá»­a" Ä‘Æ¡n vá»‹ vĂ¬
        // chÆ°a xĂ¡c minh Ä‘Æ°á»£c Ä‘Æ°á»ng nĂ o Ä‘Ăºng) vĂ  gáº¯n cá» cáº£nh bĂ¡o `discountRateUnitRisk` trong response.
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
                // Cong thuc server tu tinh (mau #236/UpdTSTX) â€” KHONG tin so client, khac han update-tst (#890).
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
                onlyExistsOnBoth891 = "#891: Ser_Order_Part_UpdTST/UpdTSTX â€” BizCarSv.A.02.OrderPart.cs:4191/:4319, LIVE ca hai cay. Ten giong #890 (UpdTST vs UpdateTST) nhung dinh vi theo OrderPartNo (khong phai TSTID) va GAN them OrderSuppierNo",
                totalsGapVs890 = "GAP CHUC NANG THAT: UpdTSTX TINH LAI TONG DAU DON (Sum TPBeforeDc/TPAfterDc/TPAfterVAT roi UPDATE Ser_Order_Part), UpdateTSTX (#890) KHONG CO buoc nay => neu NCC sua gia dong qua duong UpdateTST thay vi UpdTST, TONG DAU DON tro nen LOI THOI. Ghi no cho vong sau: xet bo sung buoc tinh lai tong vao #890",
                discountRateUnitRisk = "RUI RO DON VI CHUA XAC MINH: UpdTSTX ghi DiscountRate * 100 roi doc lai qua /100 trong cong thuc (tu nhat quan NOI BO neu client gui dang phan so 0.05); UpdateTSTX (#890) ghi DiscountRate KHONG nhan (chi dung neu client duong do gui dang so nguyen phan tram 5). KHONG the ket luan duong nao dung neu khong co tai lieu quy uoc client TST that â€” ghi RUI RO, khong khang dinh loi (ky luat #362/#364)",
                borrowedFunctionNameInUpdTSTX = "strFunctionName = Ser_Order_Part_UpdateTSTX BEN TRONG than UpdTSTX â€” muon ten ham khac, cung khuon #879/#890",
                serverRecomputesUnlikeUpdateTst = "AM TINH: UpdTST tu tinh lai UPAfterDc/TPAfterDc/ValVAT/TPAfterVAT tu UPBeforeDc/DiscountRate/VAT/QtyAppr bang cong thuc â€” KHONG tin so client tinh san, doi lap han UpdateTST (nhan nguyen so client gui)",
            });
        }).RequireAuthorization();

        app.MapPost("/api/orderparts/{no}/update-tst", async (string no, OrderPartUpdateTstDto dto,
            AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var op = await db.OrderParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPartNo == no);
            if (op is null) return Results.NotFound(new { error = "Khong tim thay don dat PT." });
            // Kiem MIEN GIA TRI SupplierStatus (nguon KHONG kiem â€” va #866 lan hai).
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
                    // nguon KHONG tu tinh lai o ham nay â€” giu dung, khong tu che cong thuc).
                    updated++;
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                op.OrderPartNo, op.SupplierStatus, op.DeliveryFormCode, op.SupplierLUDTime, linesUpdated = updated,
                onlyExistsOnBoth890 = "#890: Ser_Order_Part_UpdateTST/UpdateTSTX â€” BizCarSv.A.02.OrderPart.cs:4063/:3544, LIVE ca hai cay. Khac Ser_Order_Part_SaveTST (chi goi SaveX da port o #240/#234)",
                selfCorrectedOrderPartStatusDtl = "TU DINH CHINH: nghi OrderPartStatusDtl bi ep ve Pending moi dong â€” doc tiep xuong SET clause moi thay KHONG he nhac OrderPartStatusDtl => gia tri duoc tinh, dua vao bang tam nhung KHONG BAO GIO cham bang that. Chi la tinh toan chet, khong phai ghi de trang thai dong",
                noValueDomainCheckOnSupplierStatus = "KHONG KIEM MIEN GIA TRI SupplierStatus truoc khi ghi â€” guard duy nhat chi xac nhan TSTID TON TAI, khong han che gia tri MOI. CA THU HAI cua ho #866 (SerStockOutOrderStatusUpdate), nay o luong don dat PT phia NCC",
                asymmetricTempTableCleanup = "DON BANG TAM KHONG DOI XUNG: --drop table #input_Ser_Order_Part bi comment, drop table #input_Ser_Order_PartDtl chay that â€” cung mot khoi Clear For Debug, khac han kieu ca hai deu comment co chu dich da gap o #888",
            });
        }).RequireAuthorization();

        app.MapPost("/api/orderparts", async (OrderPartDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var isDelete = string.Equals(dto.FlagIsDelete, "Y", StringComparison.OrdinalIgnoreCase);
            var reqNo = (dto.OrderPartNo ?? "").Trim().ToUpperInvariant();

            // (B) tra báº£n ghi cÅ© theo sá»‘ Ä‘Æ¡n (trá»‘ng = táº¡o má»›i)
            OrderPart? existing = reqNo.Length == 0 ? null
                : await db.OrderParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPartNo == reqNo);

            if (existing is null && isDelete)
                // XoĂ¡ Ä‘Æ¡n chÆ°a tá»“n táº¡i: nguá»“n goto Done â‡’ THĂ€NH CĂ”NG im láº·ng, khĂ´ng 404.
                return Results.Ok(new { orderPartNo = reqNo, deleted = true, note = "ÄÆ¡n khĂ´ng tá»“n táº¡i â€” xoĂ¡ coi nhÆ° thĂ nh cĂ´ng (Ä‘Ăºng nguá»“n)." });

            // (C) Ä‘Ă£ tá»“n táº¡i thĂ¬ chá»‰ Ä‘á»¥ng Ä‘Æ°á»£c khi cĂ²n "P"
            if (existing is not null && existing.OrderPartStatus != "P")
                return Results.BadRequest(new { error = "Chá»‰ sá»­a/xoĂ¡ Ä‘Æ°á»£c Ä‘Æ¡n Ä‘áº·t Ä‘ang Má»›i táº¡o.", orderPartStatus = existing.OrderPartStatus });

            if (isDelete)
            {
                var oldLines = await db.OrderPartLines.Where(l => l.OrgId == t.OrgId && l.OrderPartId == existing!.Id).ToListAsync();
                db.OrderPartLines.RemoveRange(oldLines);
                db.OrderParts.Remove(existing!);
                await db.SaveChangesAsync();
                return Results.Ok(new { orderPartNo = reqNo, deleted = true, removedLines = oldLines.Count });
            }

            if (string.IsNullOrWhiteSpace(dto.SupplierCode)) return Results.BadRequest(new { error = "Cáº§n SupplierCode (nhĂ  cung cáº¥p)." });

            // guard 1: phĂ¢n nhĂ³m váº­t tÆ°
            if (string.IsNullOrWhiteSpace(dto.PartGroupID))
                return Results.BadRequest(new { error = "PhĂ¢n nhĂ³m váº­t tÆ° khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!" });
            // guard 2 + 3: nhĂ  cung cáº¥p â€” CĂ™NG thĂ´ng Ä‘iá»‡p cho cáº£ "rá»—ng" láº«n "khĂ´ng tá»“n táº¡i" (Ä‘Ăºng nguá»“n)
            if (string.IsNullOrWhiteSpace(dto.SupplierID))
                return Results.BadRequest(new { error = "NhĂ  cung cáº¥p khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!" });
            var supId = dto.SupplierID!.Trim();
            // Nguá»“n kiá»ƒm báº±ng `select * from Ser_Mst_Supplier where SupplierID = @strSupplierID`
            //   â‡’ Ä‘Ăºng báº£ng `SerMstSuppliers` cá»§a MiniHTC (khoĂ¡ lÆ°u á»Ÿ cá»™t `SupplierCode`).
            if (!await db.SerMstSuppliers.AnyAsync(s => s.OrgId == t.OrgId && s.SupplierCode == supId))
                return Results.BadRequest(new { error = "NhĂ  cung cáº¥p khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!", supplierId = supId });

            var opType = string.IsNullOrWhiteSpace(dto.OrderPartType) ? null : dto.OrderPartType!.Trim().ToUpperInvariant();
            if (opType == "TST")
            {
                // guard 4-5: hĂ¬nh thá»©c giao hĂ ng pháº£i tá»“n táº¡i + Ä‘ang hoáº¡t Ä‘á»™ng (Mst_DeliveryForm náº±m trong catalog chung)
                var dfCode = (dto.DeliveryFormCode ?? "").Trim().ToUpperInvariant();
                if (dfCode.Length == 0)
                    return Results.BadRequest(new { error = "ChÆ°a chá»n hĂ¬nh thá»©c giao hĂ ng." });
                var df = await db.Masters.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.Category == "DeliveryForm" && m.Code == dfCode);
                if (df is null || df.Status != "1")
                    return Results.BadRequest(new { error = $"HĂ¬nh thá»©c giao hĂ ng {dfCode} khĂ´ng tá»“n táº¡i hoáº·c Ä‘Ă£ ngá»«ng.", deliveryFormCode = dfCode });

                // guard 6: đŸ”´ mĂ£ Báº¢O HĂ€NH lĂ  "2" (TConst.DeliveryFormCode.BAOHANH), KHĂ”NG pháº£i chuá»—i "BAOHANH"
                if (dfCode == "2" && string.IsNullOrWhiteSpace(dto.VIN))
                    return Results.BadRequest(new { error = "HĂ¬nh thá»©c Báº£o hĂ nh VIN báº¯t buá»™c nháº­p!" });
            }

            // `Ser_Order_Part_SaveX` (BizCarSv.A.02.OrderPart.cs): Má»ŒI dĂ²ng chi tiáº¿t pháº£i cĂ³ QtyOrd >= 1, ngÆ°á»£c láº¡i nĂ©m
            // `Ser_Order_Part_Save_Input_InvalidQtyOrd`. TrÆ°á»›c Ä‘Ă¢y dĂ²ng SL <= 0 bá»‹ Ă¢m tháº§m Bá» QUA, SL 0,5 lá»t qua.
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.PartCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Cáº§n Ă­t nháº¥t 1 dĂ²ng phá»¥ tĂ¹ng (PartCode + OrderQty > 0)." });
            if (lines.Any(l => l.OrderQty < 1))
                return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng Ä‘áº·t pháº£i >= 1.", code = "Ser_Order_Part_Save_Input_InvalidQtyOrd",
                    partCode = lines.First(l => l.OrderQty < 1).PartCode });

            // ===== đŸ”´ #259 GHI CHĂ DĂ’NG > 1000 â€” `Ser_Order_PartDtl.Remark` =====
            // `FrmSer_Order_Part_Detail.cs:1274-1278` (md5 `51b5a41f` â€” KHá»P 2 mĂ¡y):
            //     `int maxlength_Remark = 1000;`
            //     `e.ErrorText = string.Format("Ghi chĂº khĂ´ng Ä‘Æ°á»£c > {0} kĂ½ tá»±", maxlength_Remark);`
            // â ï¸ MĂ‚U THUáºªN NGÆ¯á» NG láº§n thá»© hai (tiáº¿p #258) cho **cĂ¹ng cá»™t** `Ser_Order_PartDtl.Remark`:
            //   Â· **1000** á»Ÿ mĂ n chi tiáº¿t Ä‘Æ¡n Ä‘áº·t PT (Ä‘Æ°á»ng nháº­p chĂ­nh) â† port theo má»©c nĂ y
            //   Â· **400** á»Ÿ lÆ°á»›i trong mĂ n thanh toĂ¡n NCC (`FrmSer_SupplierPayment.cs:1424`, md5 `98b8c976`)
            //   Theo luáº­t Ä‘Ă£ chá»‘t á»Ÿ #258: giá»¯ ngÆ°á»¡ng cá»§a ÄÆ¯á»œNG NHáº¬P CHĂNH, khĂ´ng siáº¿t xuá»‘ng má»©c lÆ°á»›i sá»­a nhanh.
            // â ï¸ Nguá»“n dĂ¹ng `string.Format` vá»›i chĂ­nh biáº¿n ngÆ°á»¡ng â‡’ thĂ´ng Ä‘iá»‡p luĂ´n khá»›p sá»‘; port giá»¯ nguyĂªn dáº¡ng Ä‘Ă³.
            foreach (var l in lines)
                if (!string.IsNullOrEmpty(l.Remark) && l.Remark!.Length > 1000)
                    return Results.BadRequest(new { error = "Ghi chĂº khĂ´ng Ä‘Æ°á»£c > 1000 kĂ½ tá»±", partCode = l.PartCode });
            var no = existing?.OrderPartNo ?? (reqNo.Length > 0 ? reqNo : "OP" + DateTime.Now.ToString("yyMMddHHmmss"));
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            // â ï¸ Chá»‰ gĂ¡n 9 trÆ°á»ng mĂ  `Ser_Order_Part_Save` thá»±c sá»± gá»­i (+ váº¿t ghi). Ba trÆ°á»ng ngĂ y/sá»‘ Ä‘Æ¡n NCC
            //    KHĂ”NG gĂ¡n á»Ÿ Ä‘Ă¢y â€” nguá»“n chá»‰ nháº­n chĂºng á»Ÿ bÆ°á»›c DUYá»†T (`_Appr`).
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
                SupplierStatus = "1",   // TConst.SupplierStatus.SS_1 â€” chá» NCC duyá»‡t
                CreateBy = who, LogLUDateTime = DateTime.Now, LogLUBy = who,
                // #1553: nguon INSERT ghi t.LUDTime/t.LUBy tu input (vet sua cuoi cap he thong phu).
                LUDTime = dto.LUDTime ?? DateTime.Now, LUBy = dto.LUBy ?? who,
            };
            if (existing is not null)
            {
                // (D) Sá»¬A: nguá»“n GIá»® NGUYĂN CreateDTime/CreateBy cá»§a báº£n ghi cÅ© (:293-294), chá»‰ thay pháº§n cĂ²n láº¡i.
                o.Id = existing.Id;
                o.CreatedAt = existing.CreatedAt;
                o.CreateBy = existing.CreateBy;
                db.Entry(existing).CurrentValues.SetValues(o);
                var oldLines = await db.OrderPartLines.Where(l => l.OrgId == t.OrgId && l.OrderPartId == existing.Id).ToListAsync();
                db.OrderPartLines.RemoveRange(oldLines);   // Save thay TRá»ŒN bá»™ dĂ²ng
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
                    // #235: khá»‘i giĂ¡ + ngá»¯ cáº£nh phá»¥ tĂ¹ng
                    PartID = l.PartID, Unit = l.Unit, MinQuantity = l.MinQuantity,
                    // đŸ”´ #259: chuáº©n hoĂ¡ Ä‘Ăºng nhÆ° nguá»“n lĂ m á»Ÿ nhĂ¡nh há»£p lá»‡ (StandardizedString).
                    Remark = StandardizeText(l.Remark),
                    // â ï¸ LĂºc Táº O chÆ°a cĂ³ sá»‘ duyá»‡t: nguá»“n khoĂ¡ Ă´ `QtyAppr` á»Ÿ lÆ°á»›i táº¡o vĂ  chá»‰ má»Ÿ khi duyá»‡t.
                    //    Máº·c Ä‘á»‹nh láº¥y báº±ng sá»‘ Ä‘áº·t Ä‘á»ƒ tá»•ng tiá»n khĂ´ng ra 0; bÆ°á»›c duyá»‡t sáº½ ghi Ä‘Ă¨.
                    QtyAppr = l.QtyAppr ?? l.OrderQty,
                    UPBeforeDc = l.UPBeforeDc ?? l.Price, DiscountRate = l.DiscountRate, VAT = l.VAT,
                    // đŸ”´ #382 ÄĂNH CHĂNH #307: hai cá»™t nĂ y **KHĂ”NG pháº£i cá»™t tháº­t cá»§a dĂ²ng Ä‘Æ¡n hĂ ng**.
                    //   #307 ghi *'Ä‘Ă¢y LĂ€ cá»™t tháº­t cá»§a nguá»“n'* dá»±a trĂªn viá»‡c grep tháº¥y tĂªn cá»™t xuáº¥t hiá»‡n trong
                    //   nguá»“n â€” nhÆ°ng **má»i láº§n xuáº¥t hiá»‡n Ä‘á»u lĂ  Äá»ŒC**. Bá»™ dĂ² ghi Ä‘Ăºng chuáº©n (5 dáº¡ng ghi) cho
                    //   káº¿t quáº£: `ExchangeRate` chá»‰ Ä‘Æ°á»£c GHI vĂ o **master `TST_Mst_Exchange_Unit`**
                    //   (`Service.cs:17471`, cĂ¢u `insert into`), `UnitStockIn` **khĂ´ng cĂ³ chá»— ghi nĂ o**.
                    //   TrĂªn DĂ’NG ÄÆ N HĂ€NG cáº£ hai lĂ  **DáºªN XUáº¤T** tá»« master theo mĂ£ phá»¥ tĂ¹ng:
                    //     `ExchangeRate` = `OTHER â‡’ 1.0` Â· `TST â‡’ ISNULL(tmeu.ExchangeRate, 1.0)`
                    //     `UnitStockIn`  = `tmeu.DMSUnit` (Ä‘Æ¡n vá»‹ nháº­p kho theo master quy Ä‘á»•i)
                    //   â‡’ Nháº­n tá»« client nghÄ©a lĂ  client tá»± Ä‘áº·t tá»· lá»‡ quy Ä‘á»•i â€” cĂ¹ng há» sá»± cá»‘ #312/#380.
                    //   DTO giá»¯ hai trÆ°á»ng cho tÆ°Æ¡ng thĂ­ch nhÆ°ng **Bá» QUA**; giĂ¡ trá»‹ láº¥y tá»« master bĂªn dÆ°á»›i.
                    // đŸ”´ #312 KHĂ”NG gĂ¡n TotalQuantityIn / TotalQuantityInExchangeRate tá»« client ná»¯a.
                    //   Hai cá»™t Ä‘Ă³ lĂ  DáºªN XUáº¤T (SUM dĂ²ng phiáº¿u nháº­p Status='3' theo OrderPartNo+PartID).
                    //   #307 cho ghi qua DTO â‡’ client gá»­i gĂ¬ cÅ©ng thĂ nh "Ä‘Ă£ nháº­p", sai lá»‡ch sá»‘ liá»‡u kho mĂ  build
                    //   váº«n xanh. Nay endpoint TĂNH láº¡i khi Ä‘á»c; DTO giá»¯ hai trÆ°á»ng cho tÆ°Æ¡ng thĂ­ch nhÆ°ng Bá» QUA.
                    LogLUDateTime = DateTime.Now, LogLUBy = who,
                };
                // #382: láº¥y tá»· lá»‡ quy Ä‘á»•i + Ä‘Æ¡n vá»‹ nháº­p kho tá»« MASTER TST theo mĂ£ phá»¥ tĂ¹ng.
                //   ÄÆ¡n KHĂ”NG pháº£i loáº¡i TST â‡’ tá»· lá»‡ Ä‘Ă³ng cá»©ng 1.0, Ä‘Ăºng nhĂ¡nh `OTHER` cá»§a nguá»“n.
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


        // ===== đŸ”´đŸ”´ #1483 Táº O ÄÆ N Äáº¶T PHá»¤ TĂ™NG TST (`Ser_Order_Part_CreateTST`, LIVE, CHá»ˆ CĂ“ TRĂN CĂ‚Y LAPTOP V20) =====
        // TRACE 4 táº§ng: WS `HTCWSCarSv/WSCarSv.asmx.cs:22706` (`[WebMethod] Ser_Order_Part_CreateTST`) â†’
        //   `_biz.Ser_Order_Part_CreateTST` (`BizCarSv.A.02.OrderPart.cs:1387`) â†’ vá» gá»i `Ser_Order_Part_CreateX` (`:1520`).
        // đŸ”´ HĂ m CHá»ˆ CĂ“ TRĂN CĂ‚Y CHUáº¨N V20 (laptop) â€” cĂ¢y 150 (`V20.2023.Release`) KHĂ”NG cĂ³ (Ä‘Ă£ ghi á»Ÿ #873/#874).
        //   Port theo cĂ¢y CHUáº¨N V20 Ä‘Ăºng luáº­t "khi hai cĂ¢y khĂ¡c nhau thĂ¬ port theo cĂ¢y CHUáº¨N".
        // â ï¸ KHĂC `Ser_Order_Part_Save` (Ä‘Ă£ port á»Ÿ `POST /api/orderparts`): hĂ m nĂ y KHĂ”NG cĂ³ `FlagIsDelete`,
        //   KHĂ”NG cĂ³ `PartGroupID`/`VIN`/`Remark`/`WarehouseCode`; thay vĂ o Ä‘Ă³ nháº­n `strOrderPartNo` (sá»‘ Ä‘Æ¡n do
        //   client cáº¥p), `strDealerCode`, `strSupplierID`, `strDeliveryFormCode`, `strDeliveryLocationCode`,
        //   `strEstimatedDeliverDate` + DataSet dĂ²ng chi tiáº¿t. ÄĂ¢y lĂ  Ä‘Æ°á»ng Táº O riĂªng cho Ä‘Æ¡n loáº¡i TST.
        // đŸ”´ NGUá»’N KHĂ”NG kiá»ƒm `PartGroupID`/`DeliveryForm`/`VIN` nhÆ° `_Save` â€” chá»‰ kiá»ƒm 2 guard:
        //   (1) `checkExistSupplier` â€” nhĂ  cung cáº¥p pháº£i tá»“n táº¡i (`Ser_Mst_Supplier` theo `SupplierID`);
        //   (2) `Mst_DeliveryLocation_CheckDB(Exist=Yes, Active)` â€” Ä‘á»‹a Ä‘iá»ƒm giao pháº£i tá»“n táº¡i + `FlagActive` âˆˆ "1".
        //   â‡’ KHĂ”NG bĂª guard cá»§a `_Save` sang Ä‘Ă¢y (Ä‘Ă³ lĂ  hĂ m khĂ¡c).
        // đŸ”´ Header ghi 13 cá»™t: DealerCode Â· OrderPartNo Â· SupplierID Â· DeliveryFormCode Â· DeliveryLocationCode Â·
        //   EstimatedDeliverDate Â· OrderPartType=TST Â· OrderPartStatus=P Â· SupplierStatus=1 Â· CreateDTime Â· CreateBy Â·
        //   LUDTime Â· LUBy Â· LogLUDateTime Â· LogLUBy. (DealerCode gĂ¡n HAI Láº¦N á»Ÿ nguá»“n â€” vĂ´ háº¡i, giá»¯ 1 láº§n.)
        // đŸ”´ DĂ²ng chi tiáº¿t: `QtyAppr = QtyOrd` Â· `OrderPartStatusDtl = P` Â· `LogLU*`; sau khi insert, nguá»“n cháº¡y
        //   `update` TĂNH Láº I 5 cá»™t dáº«n xuáº¥t (TPBeforeDc/UPAfterDc/TPAfterDc/ValVAT/TPAfterVAT) theo cĂ´ng thá»©c
        //   `F=C(1-C/100)` â€” MiniHTC dĂ¹ng `RecalcOrderPartLine` (Ä‘Ă£ cĂ³) cho cĂ¹ng cĂ´ng thá»©c.
        // â ï¸ Nguá»“n ghi vĂ o Main + WH + (Dealer náº¿u `!bIsWSMain`) â€” MiniHTC má»™t CSDL, ghi má»™t láº§n.
        app.MapPost("/api/orderparts/tst", async (OrderPartTstCreateDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var orderPartNo = (dto.OrderPartNo ?? "").Trim().ToUpperInvariant();
            if (orderPartNo.Length == 0) return Results.BadRequest(new { error = "Cáº§n OrderPartNo (sá»‘ Ä‘Æ¡n)." });
            var dealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var supplierId = (dto.SupplierID ?? "").Trim();
            var dlvLocCode = (dto.DeliveryLocationCode ?? "").Trim().ToUpperInvariant();

            // guard (1): nhĂ  cung cáº¥p pháº£i tá»“n táº¡i â€” nguá»“n `checkExistSupplier` tra `Ser_Mst_Supplier` theo `SupplierID`.
            if (supplierId.Length == 0 || !await db.SerMstSuppliers.AnyAsync(s => s.OrgId == t.OrgId && s.SupplierID == supplierId))
                return Results.BadRequest(new { error = "NhĂ  cung cáº¥p khĂ´ng tá»“n táº¡i!", supplierId });

            // guard (2): Ä‘á»‹a Ä‘iá»ƒm giao pháº£i tá»“n táº¡i + Ä‘ang hoáº¡t Ä‘á»™ng â€” nguá»“n `Mst_DeliveryLocation_CheckDB(Exist=Yes, Active)`.
            var dlvLoc = await db.DeliveryLocations.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.DeliveryLocationCode == dlvLocCode && x.DealerCode == dealerCode);
            if (dlvLoc is null)
                return Results.BadRequest(new { error = "Äá»‹a Ä‘iá»ƒm giao hĂ ng khĂ´ng tá»“n táº¡i!", deliveryLocationCode = dlvLocCode, dealerCode });
            if (!(dlvLoc.FlagActive ?? "").Contains("1"))
                return Results.BadRequest(new { error = "Äá»‹a Ä‘iá»ƒm giao hĂ ng khĂ´ng á»Ÿ tráº¡ng thĂ¡i hoáº¡t Ä‘á»™ng!", flagActive = dlvLoc.FlagActive });

            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.PartCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Chi tiáº¿t Ä‘Æ¡n Ä‘áº·t phá»¥ tĂ¹ng rá»—ng!" });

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
                    // nguá»“n: `row["QtyAppr"] = row["QtyOrd"]`
                    QtyAppr = l.QtyAppr ?? l.OrderQty,
                    UPBeforeDc = l.UPBeforeDc ?? l.Price, DiscountRate = l.DiscountRate, VAT = l.VAT,
                    OrderPartStatusDtl = "P",   // TConst.OrderPartStatus.Pending
                    LogLUDateTime = now, LogLUBy = who,
                };
                // #382: tá»· lá»‡ quy Ä‘á»•i + Ä‘Æ¡n vá»‹ nháº­p kho láº¥y tá»« MASTER TST (Ä‘Æ¡n TST â‡’ tra `TstExchangeUnits`).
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


        // ===== đŸ”´ #389 Sá»¬A ÄÆ N Äáº¶T PHá»¤ TĂ™NG (`FrmOrderPartModify` â†’ `Ser_Part_OrderUpdate`) =====
        // TRACE 4 táº§ng: `FrmOrderPartModify.cs` â†’ `orderPartService.Ser_Part_OrderUpdate`
        //   â†’ `WSCarSv.asmx.cs:23510` â†’ `BizCarSv.PartOrder.cs:1155` (khá»‘i `UpdatePartOrder` `:1338`).
        //
        // đŸ”´ **Rá»–NG = XOĂ hay Rá»–NG = GIá»®, tuá»³ Tá»ªNG Cá»˜T** â€” nguá»“n khĂ´ng nháº¥t quĂ¡n vĂ  Ä‘Ă³ lĂ  Ä‘iá»u pháº£i giá»¯:
        //   Â· **rá»—ng â‡’ XOĂ** (cĂ³ nhĂ¡nh `else â†’ DBNull`), Ä‘Ăºng SĂU cá»™t:
        //       `OrderNoUser` Â· `ReceivePartDate` Â· `ApprovedDate` Â· `ConfirmNo` Â· `CusCharges` Â· `UserCreate`
        //   Â· **rá»—ng â‡’ GIá»®** (chá»‰ cĂ³ `if`, khĂ´ng cĂ³ `else`):
        //       `SupplierID` Â· `OrderNo` Â· `Status` Â· `SendDate` Â· `UserApproved` Â· `TypeOrder`
        //       Â· `HTCConfirm` Â· `PartialShipment` Â· `TypeTransport` Â· `VIN`
        //   â‡’ Gá»­i chuá»—i rá»—ng cho `ConfirmNo` lĂ  **xoĂ¡ sá»‘ xĂ¡c nháº­n**, nhÆ°ng gá»­i rá»—ng cho `Status` thĂ¬
        //     **khĂ´ng Ä‘á»•i gĂ¬**. Port Ä‘á»“ng loáº¡t má»™t kiá»ƒu lĂ  sai má»™t ná»­a sá»‘ cá»™t.
        // đŸ”´ **BA GUARD, Má»˜T BIáº¾N OUT**: `CheckExistOrderNoUser_Update` Â· `CheckExistConfirmNo` (issue 985)
        //   Â· `CheckExistOrderNo_Update` Ä‘á»u nháº­n `out dt_PartOrder` â‡’ má»—i hĂ m **ghi Ä‘Ă¨** DataTable cá»§a hĂ m
        //   trÆ°á»›c, nĂªn báº£n ghi Ä‘em Ä‘i lÆ°u lĂ  cá»§a **guard CUá»I CĂ™NG**. Äá»•i thá»© tá»± ba lá»i gá»i lĂ  Ä‘á»•i dá»¯ liá»‡u ghi.
        // â ï¸ `alColumnEffective` cĂ³ `CreateDate` nhÆ°ng **khĂ´ng cĂ³ dĂ²ng nĂ o gĂ¡n** nĂ³ â‡’ má»—i láº§n sá»­a láº¡i ghi Ä‘Ă¨
        //   `CreateDate` báº±ng giĂ¡ trá»‹ vá»«a Ä‘á»c lĂªn (vĂ´ háº¡i náº¿u báº£n Ä‘á»c cĂ²n má»›i, nhÆ°ng lĂ  ghi thá»«a).
        // â ï¸ Ghi vĂ o **Main + WH**, cĂ²n **Dealer chá»‰ khi `!bIsWSMain`** â€” láº¡i má»™t luá»“ng ba CSDL (#388).
        app.MapPut("/api/orderparts/{no}", async (string no, OrderPartUpdateDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.OrderParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPartNo == no);
            if (o is null) return Results.NotFound(new { no });

            // Guard trĂ¹ng sá»‘ ngÆ°á»i dĂ¹ng tá»± Ä‘áº·t (bá» qua chĂ­nh Ä‘Æ¡n nĂ y).
            if (!string.IsNullOrWhiteSpace(dto.OrderNoUser))
            {
                var dupUser = await db.OrderParts.AnyAsync(x => x.OrgId == t.OrgId && x.Id != o.Id
                    && x.OrderNoUser == dto.OrderNoUser!.Trim().ToUpperInvariant());
                if (dupUser) return Results.BadRequest(new { error = "OrderNoUser Ä‘Ă£ tá»“n táº¡i." });
            }
            // Guard trĂ¹ng sá»‘ xĂ¡c nháº­n â€” issue 985, guard RIĂNG cá»§a nguá»“n.
            if (!string.IsNullOrWhiteSpace(dto.ConfirmNo))
            {
                var dupCf = await db.OrderParts.AnyAsync(x => x.OrgId == t.OrgId && x.Id != o.Id
                    && x.ConfirmNo == dto.ConfirmNo!.Trim());
                if (dupCf) return Results.BadRequest(new { error = "ConfirmNo Ä‘Ă£ tá»“n táº¡i (issue 985)." });
            }

            var cleared = new List<string>();
            var kept = new List<string>();

            // --- NhĂ³m Rá»–NG = GIá»®: chá»‰ ghi khi cĂ³ giĂ¡ trá»‹.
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

            // --- NhĂ³m Rá»–NG = XOĂ: rá»—ng thĂ¬ ghi NULL, Ä‘Ăºng nhĂ¡nh else cá»§a nguá»“n.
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

            // #1109 Sá»¬A BUG THáº¬T: nguá»“n Ser_Order_Part_Appr (A.02.OrderPart.cs:3239) ghi LogLUBy = strPartnerUserCode
            // (actor server) â€” port cÅ© nháº­n dto.LogLUBy tá»± client gá»­i.
            o.LogLUDateTime = DateTime.Now;
            o.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                o.OrderPartNo, o.SupplierID, o.OrderNoUser, o.OrderPartStatus,
                o.ReceivePartDate, o.ApprovedDate, o.ConfirmNo, o.CusCharges,
                o.HTCConfirm, o.PartialShipment, o.TypeTransport, o.VIN, o.SentAt,
                clearedByEmpty = cleared, keptByEmpty = kept,
                emptySemanticsNote = "SĂU cá»™t rá»—ng = XOĂ (OrderNoUser, ReceivePartDate, ApprovedDate, ConfirmNo, "
                    + "CusCharges, UserCreate); cĂ¡c cá»™t cĂ²n láº¡i rá»—ng = GIá»®. ÄĂºng nguá»“n, khĂ´ng Ä‘á»“ng nháº¥t Ä‘Æ°á»£c.",
                guardOrderNote = "Nguá»“n cĂ³ BA guard cĂ¹ng dĂ¹ng `out dt_PartOrder` â‡’ báº£n ghi lÆ°u lĂ  cá»§a guard CUá»I; "
                    + "Ä‘á»•i thá»© tá»± ba lá»i gá»i lĂ  Ä‘á»•i dá»¯ liá»‡u ghi.",
                createDateNote = "alColumnEffective cĂ³ CreateDate nhÆ°ng nguá»“n KHĂ”NG gĂ¡n nĂ³ â‡’ ghi láº¡i giĂ¡ trá»‹ vá»«a Ä‘á»c.",
                dualWriteNote = "Nguá»“n ghi Main + WH, Dealer chá»‰ khi !bIsWSMain; MiniHTC má»™t CSDL.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/orderparts/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.OrderParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPartNo == no);
            if (o is null) return Results.NotFound(new { no });
            // ===== đŸ”´ #307 ÄÆ N Vá» Äáº¶T â‰  ÄÆ N Vá» NHáº¬P KHO, vĂ  Tá»¶ Lá»† QUY Äá»”I phá»¥ thuá»™c LOáº I ÄÆ N =====
            // Nguá»“n `Ser_Order_Part_Get` (`A.02.OrderPart.cs:1782-1818`) â€” LIVE, WS gá»i tháº³ng báº£n tráº§n.
            //   `part_Unit` (Ä‘Æ¡n vá»‹ Äáº¶T):  TST â‡’ `ISNULL(tmeu.TSTUnit, part.Unit)` Â· OTHER â‡’ `part.Unit`
            //   `part_UnitStockIn`:        **LUĂ”N** `part.Unit` â€” kho váº«n nháº­p báº±ng Ä‘Æ¡n vá»‹ láº» cá»§a master
            //   `ExchangeRate`:            OTHER â‡’ **háº±ng 1.0** Â· TST â‡’ `ISNULL(tmeu.ExchangeRate, 1.0)`
            // â ï¸ Cáº£ ba khá»‘i `case` Ä‘á»u **KHĂ”NG cĂ³ `else`** â‡’ `OrderPartType` ngoĂ i {TST, OTHER} cho ra **NULL**,
            //   KHĂ”NG pháº£i rÆ¡i vá» giĂ¡ trá»‹ cá»§a OTHER. Giá»¯ Ä‘Ăºng (whitelist).
            var lineRows = await db.OrderPartLines.Where(l => l.OrgId == t.OrgId && l.OrderPartId == o.Id).AsNoTracking().ToListAsync();

            // ===== đŸ”´ #312 ÄĂNH CHĂNH #307: SL ÄĂƒ NHáº¬P lĂ  **DáºªN XUáº¤T**, khĂ´ng pháº£i cá»™t lÆ°u =====
            // Nguá»“n `Ser_Order_Part_Get` (`A.02.OrderPart.cs:1717-1770`) dá»±ng `TotalQuantityIn` báº±ng cĂ¡ch
            //   **SUM dĂ²ng phiáº¿u NHáº¬P KHO** cá»§a cĂ¡c phiáº¿u **`Status = '3'` (Káº¿t thĂºc)**, gom theo
            //   (`OrderPartNo`, `PartID`) â€” KHĂ”NG Ä‘á»c cá»™t nĂ o trĂªn dĂ²ng Ä‘Æ¡n Ä‘áº·t.
            // #307 Ä‘Ă£ thĂªm hai cá»™t lÆ°u + cho ghi qua DTO â‡’ giĂ¡ trá»‹ chá»‰ lĂ  thá»© client gá»­i, khĂ´ng pháº£n Ă¡nh kho.
            //   Nay TĂNH Láº I; cá»™t lÆ°u chá»‰ dĂ¹ng lĂ m **dá»± phĂ²ng** khi chÆ°a cĂ³ dá»¯ liá»‡u nháº­p (dá»¯ liá»‡u cÅ©).
            //
            // đŸ”´ Cá»˜T L = **PHĂ‰P CHIA**: `TST â‡’ TotalQuantityIn / ExchangeRate` Â· `OTHER â‡’ TotalQuantityIn`.
            //   â ï¸ **NGÆ¯á»¢C CHIá»€U** vá»›i cá»™t M (SL chÆ°a vá» ÄV bĂ¡n) vá»‘n **NHĂ‚N** tá»· lá»‡ (#307). CĂ¹ng má»™t mĂ n, cĂ¹ng má»™t
            //     tá»· lá»‡, hai phĂ©p ngÆ°á»£c nhau: Nâ†’L lĂ  *quy vá» Ä‘Æ¡n vá»‹ Äáº¶T*, Qâ†’M lĂ  *quy sang Ä‘Æ¡n vá»‹ BĂN*.
            //   â ï¸ Khá»‘i `case` **khĂ´ng cĂ³ `else`** â‡’ loáº¡i Ä‘Æ¡n ngoĂ i {TST, OTHER} cho ra **NULL**.
            var stockInIds = await db.PartStockIns
                .Where(s => s.OrgId == t.OrgId && s.OrderPartNo == o.OrderPartNo && s.Status == "3")
                .Select(s => s.Id).ToListAsync();

            // ===== đŸ”´ #315 "NGĂ€Y NHáº¬P CUá»I" (`StockInDateLastest`) â€” hai báº¥t thÆ°á»ng pháº£i giá»¯ nguyĂªn =====
            // Nguá»“n `Ser_Order_Part_Get` (`A.02.OrderPart.cs:1819-1830`):
            //   `select top 1 pf.StockInDate from Ser_Inv_StockInDetail pt`
            //   `  inner join Ser_Inv_StockIn pf on pt.StockInID = pf.StockInID`
            //   `where pt.PartID = <dĂ²ng>.PartID and pf.OrderPartNo = <Ä‘Æ¡n>.OrderPartNo`
            //   `order by pf.CreatedDate desc`
            //
            // đŸ”´ Báº¤T THÆ¯á»œNG 1 â€” Lá»†CH TRá»¤C: sáº¯p theo `CreatedDate` (giá» NHáº¬P LIá»†U) nhÆ°ng láº¥y `StockInDate`
            //   (ngĂ y NGHIá»†P Vá»¤). TĂªn cá»™t há»©a `MAX(StockInDate)` nhÆ°ng thá»±c ra tráº£ **ngĂ y nháº­p cá»§a phiáº¿u Ä‘Æ°á»£c Táº O
            //   gáº§n nháº¥t**. Phiáº¿u lĂ¹i ngĂ y nhÆ°ng nháº­p liá»‡u sau sáº½ tháº¯ng â‡’ káº¿t quáº£ cĂ³ thá»ƒ **nhá» hÆ¡n** max tháº­t.
            //   (ÄĂºng lá»›p `C0-quingentesimustricesimusnonus`: SELECT lĂ  GIĂ TRá», khĂ´ng pháº£i KHOĂ â‡’ kháº£ nghi tháº­t,
            //    khĂ¡c trÆ°á»ng há»£p `top 1 sr.ROID order by ActualDeliveryDate` á»Ÿ #308 vá»‘n há»£p lá»‡.)
            //
            // đŸ”´ Báº¤T THÆ¯á»œNG 2 â€” KHĂ”NG Lá»ŒC TRáº NG THĂI, trong khi cá»™t Sá» LÆ¯á»¢NG ngay cáº¡nh thĂ¬ CĂ“:
            //   `TotalQuantityIn` Ä‘i qua `#tbl_Ser_Inv_StockIn_Filter` cĂ³ `and t.Status = '3'` (Káº¿t thĂºc);
            //   `StockInDateLastest` **khĂ´ng cĂ³** Ä‘iá»u kiá»‡n Ä‘Ă³ â‡’ tĂ­nh cáº£ phiáº¿u nhĂ¡p/huá»·.
            //   â‡’ TrĂªn cĂ¹ng má»™t dĂ²ng lÆ°á»›i: "Ä‘Ă£ nháº­p 0" nhÆ°ng "ngĂ y nháº­p cuá»‘i" váº«n cĂ³ ngĂ y. Báº¥t nháº¥t CĂ“ THáº¬T.
            //
            // Port giá»¯ **nguyĂªn cáº£ hai báº¥t thÆ°á»ng** (luáº­t 1:1) nhÆ°ng tráº£ kĂ¨m giĂ¡ trá»‹ Ä‘á»‘i chiáº¿u Ä‘á»ƒ lá»™ ra:
            //   `stockInDateLastest`      â€” Ä‘Ăºng nguá»“n (má»i tráº¡ng thĂ¡i, theo CreatedDate)
            //   `stockInDateMaxFinished`  â€” `MAX(StockInDate)` chá»‰ phiáº¿u Káº¿t thĂºc (thá»© ngÆ°á»i dĂ¹ng thÆ°á»ng TÆ¯á»NG)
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

                // Ä‘Æ¡n vá»‹ Äáº¶T â€” khĂ´ng cĂ³ else â‡’ null khi loáº¡i Ä‘Æ¡n láº¡
                string? unitOrder = isTst ? (tmeu?.TSTUnit ?? l.Unit) : (isOther ? l.Unit : null);
                // tá»· lá»‡ quy Ä‘á»•i â€” khĂ´ng cĂ³ else â‡’ null khi loáº¡i Ä‘Æ¡n láº¡
                decimal? rate = isTst ? (tmeu?.ExchangeRate ?? 1.0m) : (isOther ? 1.0m : (decimal?)null);

                var qtyAppr = l.QtyAppr ?? 0m;

                // #315 "ngĂ y nháº­p cuá»‘i": lá»c theo MĂƒ PT cá»§a dĂ²ng, KHĂ”NG lá»c tráº¡ng thĂ¡i phiáº¿u (Ä‘Ăºng nguá»“n),
                //   rá»“i sáº¯p theo CreatedAt giáº£m dáº§n vĂ  láº¥y StockInDate cá»§a phiáº¿u Ä‘áº§u tiĂªn.
                var partStockIns = allInLines.Where(x => x.PartCode == l.PartCode)
                    .Select(x => stockInById.TryGetValue(x.StockInId, out var s) ? s : null)
                    .Where(s => s is not null).Select(s => s!).ToList();
                DateTime? stockInDateLastest = partStockIns
                    .OrderByDescending(s => s.CreatedAt)      // â ï¸ sáº¯p theo giá» NHáº¬P LIá»†U â€” Ä‘Ăºng nguá»“n
                    .Select(s => (DateTime?)s.StockInDate)    // â ï¸ nhÆ°ng Láº¤Y ngĂ y NGHIá»†P Vá»¤
                    .FirstOrDefault();
                // GiĂ¡ trá»‹ Ä‘á»‘i chiáº¿u: MAX ngĂ y nghiá»‡p vá»¥, chá»‰ phiáº¿u Káº¿t thĂºc â€” thá»© ngÆ°á»i dĂ¹ng thÆ°á»ng TÆ¯á»NG.
                DateTime? stockInDateMaxFinished = partStockIns.Where(s => s.Status == "3")
                    .Select(s => (DateTime?)s.StockInDate).DefaultIfEmpty(null).Max();

                // #312: cá»™t N TĂNH tá»« phiáº¿u nháº­p; cá»™t lÆ°u cá»§a #307 chá»‰ lĂ  dá»± phĂ²ng cho dá»¯ liá»‡u cÅ©.
                decimal? totalIn = inByPart.TryGetValue(l.PartCode, out var qin) ? qin : l.TotalQuantityIn;
                // #312: cá»™t L = N **CHIA** tá»· lá»‡ (chá»‰ TST); OTHER giá»¯ nguyĂªn N; loáº¡i Ä‘Æ¡n láº¡ â‡’ null (khĂ´ng cĂ³ else).
                decimal? totalInExch = isOther ? totalIn
                    : (isTst
                        ? (totalIn.HasValue
                            ? totalIn.Value / ((tmeu?.ExchangeRate ?? 1.0m) == 0m ? 1.0m : (tmeu?.ExchangeRate ?? 1.0m))
                            : (decimal?)null)
                        : (decimal?)null);
                var inQty = totalInExch ?? 0m;
                // Cá»™t Q â€” SL chÆ°a vá» tĂ­nh theo ÄÆ N Vá» Äáº¶T.
                var remain = qtyAppr - inQty;
                // Cá»™t M â€” SL chÆ°a vá» theo ÄÆ N Vá» BĂN. â ï¸ Nguá»“n CHá»ˆ nhĂ¢n tá»· lá»‡ cho TST; OTHER giá»¯ nguyĂªn sá»‘ Q.
                decimal? remainExchange = isOther ? remain
                    : (isTst ? remain * (tmeu?.ExchangeRate ?? 1.0m) : (decimal?)null);

                return new
                {
                    l.PartCode, l.PartName, l.OrderQty, l.Price, l.OrderPartStatusDtl,
                    // #235: 17 cá»™t bá»• sung (Â§12 â€” cĂ³ á»Ÿ cáº£ GET láº«n POST)
                    l.PartID, l.Unit, l.MinQuantity, l.Remark, l.QtyAppr,
                    l.UPBeforeDc, l.DiscountRate, l.VAT,
                    l.TPBeforeDc, l.UPAfterDc, l.TPAfterDc, l.ValVAT, l.TPAfterVAT,
                    l.OrderSuppierNo, l.TSTID, l.LogLUDateTime, l.LogLUBy,
                    lineTotal = l.OrderQty * l.Price,
                    // #307 Â§12: bá»‘n cá»™t má»›i + ba giĂ¡ trá»‹ TĂNH cá»§a nguá»“n
                    partUnit = unitOrder,                                  // part_Unit â€” Ä‘Æ¡n vá»‹ Äáº¶T
                    unitStockIn = l.UnitStockIn ?? l.Unit,                 // part_UnitStockIn â€” LUĂ”N Ä‘Æ¡n vá»‹ master
                    exchangeRate = rate,
                    totalQuantityIn = totalIn,                             // cá»™t N â€” TĂNH tá»« phiáº¿u nháº­p (#312)
                    totalQuantityInExchangeRate = totalInExch,             // cá»™t L â€” N CHIA tá»· lá»‡ (#312)
                    totalQuantityInStored = l.TotalQuantityIn,             // cá»™t lÆ°u cÅ© (#307) â€” chá»‰ Ä‘á»ƒ Ä‘á»‘i chiáº¿u
                    totalQuantityInExchangeRateStored = l.TotalQuantityInExchangeRate,   // #1437 Â§12 â€” cĂ¹ng khuĂ´n, cá»™t lÆ°u cÅ© chá»‰ Ä‘á»ƒ Ä‘á»‘i chiáº¿u
                    // #315 "NgĂ y nháº­p cuá»‘i" â€” xem hai báº¥t thÆ°á»ng á»Ÿ chĂº thĂ­ch Ä‘áº§u endpoint.
                    stockInDateLastest,
                    stockInDateMaxFinished,
                    stockInDateMismatch = stockInDateLastest != stockInDateMaxFinished,
                    totalQuantityRemain = remain,                          // cá»™t Q â€” ÄV Ä‘áº·t
                    totalQuantityRemainExchangeRate = remainExchange,      // cá»™t M â€” ÄV bĂ¡n
                };
            }).ToList();
            return Results.Ok(new { o.OrderPartNo, o.SupplierCode, o.WarehouseCode, o.OrderPartStatus, o.CreatedAt, o.SentAt, o.FinishedAt,
                                    o.DealerCode, o.SupplierID, o.PartGroupID, o.DeliveryFormCode, o.DeliveryLocationCode,
                                    o.EstimatedDeliverDate, o.VIN, o.Remark,
                                    o.RequestSuppierDate, o.ResponseSuppierDate, o.OrderSuppierNo,
                                    o.SupplierStatus, o.OrderPartType, o.TSTID, o.SupplierLUDTime,
                                    o.OrderNoUser, o.ReceivePartDate, o.ApprovedDate, o.ConfirmNo, o.CusCharges, o.HTCConfirm, o.PartialShipment, o.TypeTransport,
                                    o.CreateBy, o.ApprBy, o.FinishBy, o.LogLUDateTime, o.LogLUBy,   // #1387 Â§12
                                    stockInDateNote = "stockInDateLastest theo ÄĂNG nguá»“n: sáº¯p theo giá» NHáº¬P LIá»†U, láº¥y ngĂ y NGHIá»†P Vá»¤, "
                                                    + "vĂ  KHĂ”NG lá»c tráº¡ng thĂ¡i phiáº¿u (khĂ¡c cá»™t sá»‘ lÆ°á»£ng vá»‘n chá»‰ tĂ­nh phiáº¿u Káº¿t thĂºc). "
                                                    + "stockInDateMaxFinished lĂ  MAX ngĂ y nghiá»‡p vá»¥ cá»§a phiáº¿u Káº¿t thĂºc â€” dĂ¹ng Ä‘á»ƒ Ä‘á»‘i chiáº¿u.",
                                    unitNote = "part_Unit = Ä‘Æ¡n vá»‹ Äáº¶T (TST láº¥y theo hĂ£ng); unitStockIn = Ä‘Æ¡n vá»‹ NHáº¬P KHO (luĂ´n cá»§a master). "
                                             + "OrderPartType ngoĂ i {TST, OTHER} â‡’ Ä‘Æ¡n vá»‹ vĂ  tá»· lá»‡ quy Ä‘á»•i tráº£ NULL (nguá»“n khĂ´ng cĂ³ else).",
                                    count = lines.Count, lines,
                                    total = lines.Sum(x => x.lineTotal),
                                    // #235: tá»•ng THáº¬T cá»§a nguá»“n lĂ  tiá»n sau VAT, tĂ­nh tá»« SL DUYá»†T.
                                    totalAfterVAT = lines.Sum(x => x.TPAfterVAT ?? 0m),
                                    o.TotalValOrderBeforeDc, o.TotalValOrderAfterDc, o.TotalValOrderAfterVAT,
                                    // Tiá»n chiáº¿t kháº¥u cá»§a Ä‘Æ¡n = HIá»†U hai cá»™t tá»•ng â€” nguá»“n KHĂ”NG lÆ°u thĂ nh cá»™t riĂªng.
                                    valDiscountOfOrder = (o.TotalValOrderBeforeDc ?? 0m) - (o.TotalValOrderAfterDc ?? 0m),
                                    o.ValDiscount });
        }).RequireAuthorization();


        // Gá»­i NCC (approve) / HoĂ n thĂ nh (finish) / Tá»ª CHá»I (reject) â€” nguá»“n TConst.OrderPartStatus: P â†’ A â†’ F, vĂ  R.
        // đŸ”´ Port cÅ© thiáº¿u háº³n `Rejected`(R) â‡’ khĂ´ng cĂ³ Ä‘Æ°á»ng tá»« chá»‘i Ä‘Æ¡n Ä‘áº·t phá»¥ tĂ¹ng.
        // Thao tĂ¡c á»Ÿ header Äá»’NG Bá»˜ xuá»‘ng tráº¡ng thĂ¡i tá»«ng dĂ²ng, Ä‘Ăºng cĂ¡ch nguá»“n ghi OrderPartStatusDtl.
        // đŸ”´ #234 DUYá»†T NHáº¬N THĂM Dá»® LIá»†U: `Ser_Order_Part_Appr` (Ser_Order_PartService.cs:182) gá»­i
        //    `EstimatedDeliverDate` Â· `RequestSuppierDate` Â· `ResponseSuppierDate` Â· `OrderSuppierNo` Â· `Remark`,
        //    trong Ä‘Ă³ **ba trÆ°á»ng giá»¯a KHĂ”NG cĂ³ trong `_Save`** â‡’ chá»‰ nháº­p Ä‘Æ°á»£c lĂºc DUYá»†T. Port cÅ© coi duyá»‡t lĂ 
        //    thao tĂ¡c "Ä‘á»•i tráº¡ng thĂ¡i trÆ¡n" nĂªn máº¥t háº³n bÆ°á»›c nháº­p sá»‘ Ä‘Æ¡n NCC vĂ  hai má»‘c ngĂ y.
        //    (Ä‘Ăºng lá»›p lá»—i Ä‘Ă£ ghi: "Saveâ†’Approve split rá»›t bÆ°á»›c háº­u-duyá»‡t")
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
                if (o.OrderPartStatus != "P") return Results.BadRequest(new { error = "Chá»‰ gá»­i NCC Ä‘Æ¡n Má»›i táº¡o." });
                // Guard cá»§a `Ser_Order_Part_Appr` (BizCarSv.A.02.OrderPart.cs:2601-2645, 2873), theo thá»© tá»± nguá»“n. TrÆ°á»›c Ä‘Ă¢y 4 trÆ°á»ng nĂ y
                // lĂ  TĂ™Y CHá»ŒN khi duyá»‡t (chá»‰ ghi náº¿u cĂ³) â‡’ duyá»‡t Ä‘Æ°á»£c Ä‘Æ¡n thiáº¿u sá»‘ Ä‘Æ¡n NCC / ngĂ y gá»­i NCC.
                if (string.IsNullOrWhiteSpace(dto?.OrderSuppierNo))
                    return Results.BadRequest(new { error = "Sá»‘ Ä‘Æ¡n hĂ ng NCC khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng", code = "Ser_Order_Part_Appr_InvalidOrderSuppierNo" });
                if (dto?.RequestSuppierDate is null)
                    return Results.BadRequest(new { error = "NgĂ y gá»­i NCC khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng", code = "Ser_Order_Part_Appr_InvalidRequestSuppierDate" });
                if (dto.RequestSuppierDate.Value.Date < DateTime.Today)
                    return Results.BadRequest(new { error = "NgĂ y gá»­i NCC >= ngĂ y hiá»‡n táº¡i", code = "Ser_Order_Part_Appr_InvalidRequestSuppierDate" });
                if (dto.ResponseSuppierDate is null)
                    return Results.BadRequest(new { error = "NgĂ y xĂ¡c nháº­n khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng", code = "Ser_Order_Part_Appr_InvalidRequestSuppierDate" });
                if (dto.Lines is { Count: > 0 })
                {
                    var qtyOrdByCode = (await db.OrderPartLines.Where(x => x.OrgId == t.OrgId && x.OrderPartId == o.Id).AsNoTracking().ToListAsync())
                        .GroupBy(x => x.PartCode).ToDictionary(g => g.Key, g => g.First().OrderQty);
                    foreach (var dl in dto.Lines)
                        if (dl.QtyAppr is not null && !string.IsNullOrWhiteSpace(dl.PartCode)
                            && qtyOrdByCode.TryGetValue(dl.PartCode.Trim().ToUpperInvariant(), out var qo) && qo < dl.QtyAppr.Value)
                            return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng Ä‘áº·t < Sá»‘ lÆ°á»£ng duyá»‡t", code = "Ser_Order_Part_Appr_Input_InvalidQtyAppr", partCode = dl.PartCode });
                }

                // ===== đŸ”´ #246 DUYá»†T = Gá»¬I ÄÆ N HĂ€NG SANG NCC QUA BRAVO, khĂ´ng pháº£i Ä‘á»•i cá» =====
                // Nguá»“n `Ser_Order_Part_Appr` (BizCarSv.A.02.OrderPart.cs:2691), khá»‘i gá»i API táº¡i :3258-3320.
                // BÆ¯á»C 3B: md5 `72e6623f` (5014 dĂ²ng) â€” KHá»P 2 mĂ¡y (Ä‘o á»Ÿ #236).
                // PhĂ¡t hiá»‡n báº±ng sweep "hĂ m nĂ o gá»i `CallBravo`": toĂ n `TERP.BizCarSv` chá»‰ cĂ³ **5 hĂ m**, vĂ 
                //   `Ser_Order_Part_Appr` lĂ  hĂ m tĂ´i Ä‘Ă£ port á»Ÿ #234 mĂ  **khĂ´ng biáº¿t** nĂ³ gá»i Bravo.
                //
                // Nguá»“n dá»±ng `RQ_SalesOrderHdr` gá»“m **header + TOĂ€N Bá»˜ DĂ’NG** (Unit Â· ItemName Â· RequestQuantity Â·
                //   EstimatedTimeDelivery Â· Remark â€” :3230-3248), `GetToken` â†’ `CallBravo`, rá»“i:
                //   Â· pháº£n há»“i Rá»–NG  â‡’ nĂ©m `Ser_Order_Part_Appr_SentTST_SyncFail`
                //   Â· `Status != "OK"` â‡’ cÅ©ng nĂ©m `..._SyncFail`
                //   â‡’ **Ä‘Æ¡n KHĂ”NG Ä‘Æ°á»£c duyá»‡t** khi NCC chÆ°a nháº­n. #234 tĂ´i cho duyá»‡t vĂ´ Ä‘iá»u kiá»‡n â€” GAP Ä‘Ă£ vĂ¡.
                //
                // â ï¸ KHĂ”NG port khá»‘i update `t.OrderSuppierNo` / `t.TSTID` tá»« pháº£n há»“i: cáº£ khá»‘i **Bá» COMMENT**
                //    á»Ÿ nguá»“n (:3331-3348). VĂ¬ tháº¿ `OrderSuppierNo` váº«n do ngÆ°á»i duyá»‡t NHáº¬P TAY (Ä‘Ăºng nhÆ° #234).
                var syncOkOp = string.IsNullOrWhiteSpace(dto?.SyncStatus)
                               || string.Equals(dto!.SyncStatus, "OK", StringComparison.OrdinalIgnoreCase);
                if (!syncOkOp)
                    return Results.BadRequest(new
                    {
                        error = "Gá»­i Ä‘Æ¡n hĂ ng sang NCC tháº¥t báº¡i â€” Ä‘Æ¡n KHĂ”NG Ä‘Æ°á»£c duyá»‡t.",   // ` Appr_SentTST_SyncFail
                        syncStatus = dto?.SyncStatus, description = dto?.SyncDescription,
                    });

                o.OrderPartStatus = "A"; o.SentAt = DateTime.Now; o.ApprBy = who; lineStatus = "A";
                o.SupplierStatus = "2";   // SS_2: Ä‘Ă£ duyá»‡t, chá» NCC hoĂ n thiá»‡n
                // 5 trÆ°á»ng mĂ  _Appr gá»­i lĂªn (chá»‰ ghi khi client cĂ³ truyá»n â€” khĂ´ng xoĂ¡ dá»¯ liá»‡u cÅ©)
                if (dto?.EstimatedDeliverDate is not null) o.EstimatedDeliverDate = dto.EstimatedDeliverDate;
                if (dto?.RequestSuppierDate is not null) o.RequestSuppierDate = dto.RequestSuppierDate;
                if (dto?.ResponseSuppierDate is not null) o.ResponseSuppierDate = dto.ResponseSuppierDate;
                if (!string.IsNullOrWhiteSpace(dto?.OrderSuppierNo)) o.OrderSuppierNo = dto!.OrderSuppierNo!.Trim();
                if (!string.IsNullOrWhiteSpace(dto?.Remark)) o.Remark = dto!.Remark;

                // đŸ”´ #235: `Ser_Order_Part_Appr` gá»­i kĂ¨m Cáº¢ Bá»˜ DĂ’NG (`ds_Ser_Order_PartDtl`) â€” duyá»‡t lĂ  lĂºc nháº­p
                //    `QtyAppr` / `UPBeforeDc` / `DiscountRate` / `VAT` rá»“i tĂ­nh láº¡i 5 cá»™t dáº«n xuáº¥t.
                //    (lÆ°á»›i cá»§a nguá»“n KHOĂ `QtyOrd` vĂ  `Price`, chá»‰ má»Ÿ Ä‘Ăºng máº¥y Ă´ nĂ y â€” `_lstColNotAllowEdit`,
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
                if (o.OrderPartStatus != "A") return Results.BadRequest(new { error = "Chá»‰ hoĂ n thĂ nh Ä‘Æ¡n ÄĂ£ gá»­i NCC." });
                o.OrderPartStatus = "F"; o.FinishedAt = DateTime.Now; o.FinishBy = who; lineStatus = "F";
                o.SupplierStatus = "4";   // SS_4: Ä‘Ă£ hoĂ n thiá»‡n
            }
            else
            {
                // Tá»« chá»‘i Ä‘Æ°á»£c khi Ä‘Æ¡n CHÆ¯A hoĂ n thĂ nh.
                if (o.OrderPartStatus == "F") return Results.BadRequest(new { error = "ÄÆ¡n Ä‘Ă£ hoĂ n thĂ nh, khĂ´ng tá»« chá»‘i Ä‘Æ°á»£c." });
                if (o.OrderPartStatus == "R") return Results.BadRequest(new { error = "ÄÆ¡n Ä‘Ă£ bá»‹ tá»« chá»‘i." });
                o.OrderPartStatus = "R"; lineStatus = "R";
                o.SupplierStatus = "7";   // SS_7: Ä‘Æ¡n lá»—i, chá» kinh doanh Ä‘iá»u chá»‰nh
            }
            // ===== đŸ”´ #346 ÄĂ“NG Dáº¤U `SupplierLUDTime` má»—i khi `SupplierStatus` Ä‘á»•i =====
            // Nguá»“n `Ser_Order_Part_ApprTST` (`BizCarSv.A.02.OrderPart.cs:3403`) cáº­p nháº­t CĂ™NG Má»˜T Cá»¤M:
            //   `t.SupplierStatus = f.SupplierStatus` Â· `t.DeliveryFormCode = f.DeliveryFormCode`
            //   Â· `t.SupplierLUDTime = f.SupplierLUDTime`
            // â‡’ Ba trÆ°á»ng Ä‘i liá»n nhau; port cÅ© Ä‘á»•i `SupplierStatus` á»Ÿ **ba** chá»— mĂ  khĂ´ng há» Ä‘Ă³ng dáº¥u má»‘c
            //   â‡’ khĂ´ng truy Ä‘Æ°á»£c **khi nĂ o** phĂ­a nhĂ  cung cáº¥p Ä‘á»•i tráº¡ng thĂ¡i.
            // (Ghi báº±ng SQL `update â€¦ set` nĂªn mĂ¡y quĂ©t theo `["X"] =` khĂ´ng tháº¥y â€” dáº¡ng ghi thá»© 4, lá»‡ #314.)
            o.SupplierLUDTime = DateTime.Now;
            o.LogLUDateTime = DateTime.Now; o.LogLUBy = who;

            // Äá»“ng bá»™ tráº¡ng thĂ¡i tá»«ng dĂ²ng (nguá»“n ghi OrderPartStatusDtl trong cĂ¹ng thao tĂ¡c).
            var lines = await db.OrderPartLines.Where(l => l.OrgId == t.OrgId && l.OrderPartId == o.Id).ToListAsync();
            foreach (var l in lines) l.OrderPartStatusDtl = lineStatus;

            await db.SaveChangesAsync();
            return Results.Ok(new { o.OrderPartNo, status = o.OrderPartStatus, linesUpdated = lines.Count });
        }).RequireAuthorization();


        // Duyá»‡t / tá»« chá»‘i Tá»ªNG DĂ’NG Ä‘Æ¡n Ä‘áº·t â€” kháº£ nÄƒng nguá»“n cĂ³ nhá» cá»™t OrderPartStatusDtl riĂªng cá»§a dĂ²ng.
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
                return Results.BadRequest(new { error = "ToStatus = P (má»›i táº¡o) | A (Ä‘Ă£ duyá»‡t) | F (hoĂ n thĂ nh) | R (tá»« chá»‘i)" });

            line.OrderPartStatusDtl = target;
            // #1153: khong tim thay ham nguon RIENG cho doi trang thai TUNG DONG le (chi thay OrderPartStatusDtl
            // duoc ghi ben trong cac ham Create/Update/Appr gop ca bang) â€” ap dung QUY UOC THONG NHAT toan he thong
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
              // #221 Â§12: 15 trÆ°á»ng má»›i pháº£i chiáº¿u á»Ÿ Cáº¢ GET
              c.DealerCode, c.ProvinceCode, c.DistrictCode, c.Fax, c.Website, c.IDCardNo, c.Bank, c.BankAccountNo,
              c.OrgTypeID, c.IsNormal, c.IsContact, c.ContAddress, c.ContFax, c.ContSex, c.Note,
              c.ContTel, c.ContEmail,   // round-trip: POST Ä‘Ă£ lÆ°u hai cá»™t liĂªn há»‡ nĂ y nhÆ°ng GET trÆ°á»›c Ä‘Ă¢y khĂ´ng tráº£.
              // #316: sá»‘ Äá»‚ Gá»ŒI theo Ä‘Ăºng nguá»“n (bĂ n trÆ°á»›c, di Ä‘á»™ng sau) + biáº¿n thá»ƒ 3 cáº¥p.
              cusPhone = CusDisplayPhone(c.Tel, c.Mobile),
              cusPhone3 = CusDisplayPhone3(c.Tel, c.Mobile, c.ContTel),
              // Bá» khoáº£ng tráº¯ng â€” nguá»“n chá»‰ lĂ m á»Ÿ Má»˜T chá»— (Customer.cs:17839), tráº£ riĂªng Ä‘á»ƒ khĂ´ng Ä‘á»•i cá»™t chĂ­nh.
              cusPhoneNoSpace = CusDisplayPhone(c.Tel, c.Mobile)?.Replace(" ", ""),
            }).ToList();
            return Results.Ok(new { count = items.Count,
                phoneNote = "cusPhone = isnull(Tel, Mobile) â€” luáº­t hiá»ƒn thá»‹ cá»§a nguá»“n (34 chá»—, khĂ´ng cĂ³ chiá»u ngÆ°á»£c). "
                          + "KHĂ”NG dĂ¹ng cho payload Ä‘á»‘i tĂ¡c: ZTemp dĂ¹ng isnull(Tel,'') vĂ  payload xuáº¥t/nháº­p kho gá»­i rá»—ng.",
                items });
        }).RequireAuthorization();


        // ===== đŸ”´ #226 DANH SĂCH KHĂCH HĂ€NG KĂˆM XE (phĂ¢n trang) â€” `SerCustomerCarGetPagingALL` =====
        // MĂ n gá»‘c: `Views/Customer/FrmCustomerList.cs` (825 dĂ²ng, DMSCarSv) â€” 6 handler, phĂ¢n loáº¡i theo luáº­t
        //   `C0-trecentesimusquadragesimusquartus`:
        //     lá»‡nh tháº­t â†’ `btnSearch` (861) Â· `btnRefresh` Â· `gridPCLaoDong_Click` (náº¡p chi tiáº¿t 1 KH)
        //     Ä‘iá»u hÆ°á»›ng â†’ `btnNhapMoi` (má»Ÿ form nháº­p má»›i) Â· `btnExportExcel` (xuáº¥t file táº¡i client)
        //     bá» qua â†’ `btnThoat`
        // Táº§ng service: `MstCustomerService.cs:861`; biz `BizCarSv.Customer.cs:1885` (`Ser_CustomerCar_GetAllDL`).
        // BÆ¯á»C 3B: md5 Cáº¢ FILE `44c7c87b` KHá»P 2 mĂ¡y.
        //
        // đŸ”´ KHĂC #224 (`SerCustomerGetPaging`): mĂ n nĂ y tra **KHĂCH HĂ€NG KĂˆM XE** nĂªn cĂ³ thĂªm 4 Ă´ lá»c theo XE
        //    (`PlateNo` Â· `FrameNo` Â· `EngineNo`) vĂ  2 Ă´ giáº¥y tá» (`IDCardNo` Â· `TaxCode`), cá»™ng cá» `IsActive`.
        //    â‡’ KhĂ´ng dĂ¹ng láº¡i endpoint #224; Ä‘Ă¢y lĂ  hai mĂ n khĂ¡c nhau (luáº­t `C0-ducentesimusvicesimussecundus`:
        //      hai bĂ¡o cĂ¡o/mĂ n cĂ¹ng cá»¥m cĂ³ thá»ƒ lá»c khĂ¡c nhau, khĂ´ng suy tá»« cĂ¡i Ä‘Ă£ port).
        //
        // đŸ”´ Bá»c `%â€¦%`: táº§ng service bá»c **8 Ă´** (CusName Â· Phone Â· Address Â· PlateNo Â· FrameNo Â· EngineNo Â·
        //    IDCardNo Â· TaxCode) â‡’ so khá»›p CHá»¨A. RiĂªng `strCusID` vĂ  `strIsActive` **khĂ´ng bá»c** â‡’ khá»›p CHĂNH XĂC.
        // đŸ”´ PhĂ¢n trang y nhÆ° #224: cáº¯t á»Ÿ táº§ng client, trang Ä‘Ă¡nh sá»‘ tá»« **1**, tá»•ng sá»‘ dĂ²ng láº¥y tá»« báº£ng
        //    `Ser_Customer_Summary` â‡’ tráº£ `totalRows`/`totalPages`.
        app.MapGet("/api/servicecustomers/cars-search", async (AppDbContext db, ITenantContext t,
            string? cusId, string? cusName, string? phone, string? address,
            string? plateNo, string? frameNo, string? engineNo, string? idCardNo, string? taxCode,
            string? isActive, int pageSize = 20, int currentPage = 1) =>
        {
            if (pageSize <= 0) pageSize = 20;
            if (currentPage <= 0) currentPage = 1;

            // GhĂ©p khĂ¡ch hĂ ng Ă— xe theo CusID (nguá»“n join Ser_Customer vá»›i Ser_Car).
            var qy = from c in db.ServiceCustomers.Where(x => x.OrgId == t.OrgId)
                     join car in db.ServiceCars.Where(x => x.OrgId == t.OrgId) on c.CusCode equals car.CusID into gj
                     from car in gj.DefaultIfEmpty()
                     select new { c, car };

            // khá»›p CHĂNH XĂC (nguá»“n khĂ´ng bá»c %â€¦%)
            if (!string.IsNullOrWhiteSpace(cusId)) qy = qy.Where(x => x.c.CusCode == cusId!.Trim());
            if (!string.IsNullOrWhiteSpace(isActive)) qy = qy.Where(x => x.car != null && x.car.FlagActive == isActive!.Trim());

            // khá»›p CHá»¨A (nguá»“n bá»c %â€¦% á»Ÿ táº§ng service)
            if (!string.IsNullOrWhiteSpace(cusName)) qy = qy.Where(x => x.c.CusName != null && x.c.CusName.ToLower().Contains(cusName!.Trim().ToLower()));
            if (!string.IsNullOrWhiteSpace(address)) qy = qy.Where(x => x.c.Address != null && x.c.Address.ToLower().Contains(address!.Trim().ToLower()));
            if (!string.IsNullOrWhiteSpace(phone)) qy = qy.Where(x => (x.c.Mobile != null && x.c.Mobile.Contains(phone!.Trim())) || (x.c.Tel != null && x.c.Tel.Contains(phone!.Trim())));
            if (!string.IsNullOrWhiteSpace(idCardNo)) qy = qy.Where(x => x.c.IDCardNo != null && x.c.IDCardNo.Contains(idCardNo!.Trim()));
            if (!string.IsNullOrWhiteSpace(taxCode)) qy = qy.Where(x => x.c.TaxCode != null && x.c.TaxCode.Contains(taxCode!.Trim()));
            if (!string.IsNullOrWhiteSpace(plateNo)) qy = qy.Where(x => x.car != null && x.car.PlateNo != null && x.car.PlateNo.ToLower().Contains(plateNo!.Trim().ToLower()));
            if (!string.IsNullOrWhiteSpace(frameNo)) qy = qy.Where(x => x.car != null && x.car.FrameNo.ToLower().Contains(frameNo!.Trim().ToLower()));
            if (!string.IsNullOrWhiteSpace(engineNo)) qy = qy.Where(x => x.car != null && x.car.EngineNo != null && x.car.EngineNo.ToLower().Contains(engineNo!.Trim().ToLower()));

            var totalRows = await qy.CountAsync();          // ` báº£ng Ser_Customer_Summary cá»§a nguá»“n
            var startRow = (currentPage - 1) * pageSize;    // nguá»“n Ä‘Ă¡nh sá»‘ trang tá»« 1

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
                note = "KhĂ¡ch hĂ ng LEFT JOIN xe â€” khĂ¡ch chÆ°a cĂ³ xe váº«n lĂªn danh sĂ¡ch (nguá»“n dĂ¹ng Ser_Customer Ă— Ser_Car)."
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #224 TĂŒM KHĂCH HĂ€NG CĂ“ PHĂ‚N TRANG â€” `SerCustomerGetPaging` â†’ `Ser_Customer_Get` =====
        // MĂ n gá»‘c: `Views/Customer/FrmCustomerInfoSearch.cs` (305 dĂ²ng, DMSCarSv) â€” hai nĂºt `bntPrivous` Â· `btnNext`
        //   (lÆ°u Ă½: nĂºt "Previous" trong nguá»“n viáº¿t SAI CHĂNH Táº¢ lĂ  `bntPrivous` â€” grep theo `btn` sáº½ trÆ°á»£t).
        // Táº§ng service: `TERP.HTCServiceClient/DbServices/MstCustomerService.cs:708`; biz `BizCarSv.Customer.cs:423`.
        // BÆ¯á»C 3B: md5 Cáº¢ FILE `44c7c87b` KHá»P 2 mĂ¡y.
        //
        // đŸ”´ BA CHI TIáº¾T cá»§a cÆ¡ cháº¿ phĂ¢n trang nguá»“n:
        //  1. **PhĂ¢n trang á»Ÿ Táº¦NG CLIENT**: biz `Ser_Customer_Get` tráº£ vá» TOĂ€N Bá»˜ káº¿t quáº£; service tá»± cáº¯t trang báº±ng
        //     `startRow = (CurrentPage - 1) * PageSize` â‡’ trang báº¯t Ä‘áº§u tá»« **1**, khĂ´ng pháº£i 0.
        //  2. Nguá»“n tráº£ kĂ¨m báº£ng **`Ser_Customer_Summary`** chá»©a **tá»•ng sá»‘ dĂ²ng** (`myRowCount`) â€” client dĂ¹ng Ä‘á»ƒ
        //     tĂ­nh sá»‘ trang. Port tráº£ trÆ°á»ng `totalRows` + `totalPages` Ä‘Ăºng vai trĂ² Ä‘Ă³.
        //  3. Ba Ă´ tĂ¬m kiáº¿m Ä‘Æ°á»£c service **tá»± bá»c `%â€¦%`** trÆ°á»›c khi gá»­i (`strCusNamePattern`, `strAddressPattern`,
        //     `strPhonePattern`) â‡’ so khá»›p CHá»¨A; Ă´ `strCusID` thĂ¬ KHĂ”NG bá»c â‡’ so khá»›p **chĂ­nh xĂ¡c**.
        //     Giá»¯ Ä‘Ăºng sá»± báº¥t Ä‘á»‘i xá»©ng nĂ y.
        app.MapGet("/api/servicecustomers/search", async (AppDbContext db, ITenantContext t,
            string? cusId, string? cusName, string? address, string? phone, int pageSize = 20, int currentPage = 1) =>
        {
            if (pageSize <= 0) pageSize = 20;
            if (currentPage <= 0) currentPage = 1;   // nguá»“n Ä‘Ă¡nh sá»‘ trang tá»« 1

            var qy = db.ServiceCustomers.Where(c => c.OrgId == t.OrgId);
            // Ă´ mĂ£ KH: so khá»›p CHĂNH XĂC (nguá»“n khĂ´ng bá»c %â€¦%)
            if (!string.IsNullOrWhiteSpace(cusId)) qy = qy.Where(c => c.CusCode == cusId!.Trim());
            // ba Ă´ cĂ²n láº¡i: nguá»“n bá»c %â€¦% â‡’ CHá»¨A
            if (!string.IsNullOrWhiteSpace(cusName))
                qy = qy.Where(c => c.CusName != null && c.CusName.ToLower().Contains(cusName!.Trim().ToLower()));
            if (!string.IsNullOrWhiteSpace(address))
                qy = qy.Where(c => c.Address != null && c.Address.ToLower().Contains(address!.Trim().ToLower()));
            if (!string.IsNullOrWhiteSpace(phone))
                qy = qy.Where(c => (c.Mobile != null && c.Mobile.Contains(phone!.Trim()))
                                || (c.Tel != null && c.Tel.Contains(phone!.Trim())));

            // tÆ°Æ¡ng á»©ng báº£ng `Ser_Customer_Summary` cá»§a nguá»“n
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

        // ===== #1546 WebMethod (LIVE) chÆ°a tá»«ng cĂ³ route â€” DANH SĂCH KHĂCH HĂ€NG (báº£n `Ser_Customer_GetAll`) =====
        // Nguá»“n `Ser_Customer_GetAll` (`BizCarSv.Customer.cs:1414-1560`, LIVE WS `HTCWSCarSv/WSCarSv.asmx.cs:7198`
        //   gá»i THáº²NG `_biz.Ser_Customer_GetAll`). GREP TRÆ¯á»C: Mini cĂ³ `GET /api/servicecustomers/search` (port
        //   `Ser_Customer_GetNew` â€” twin WinForm) vĂ  `GET /api/servicecustomers/all-dl` (port `Ser_Customer_GetAllDL`
        //   #877) nhÆ°ng **KHĂ”NG** cĂ³ route nĂ o port WebMethod `Ser_Customer_GetAll` (grep tĂªn hĂ m = 0 hit) â‡’ GAP tháº­t.
        //   đŸ”´ BĂ€I Há»ŒC #560: tĂªn hĂ m â‰  tĂªn route Mini; `Ser_Customer_GetAll` (WebMethod, 7 bá»™ lá»c) KHĂC
        //   `Ser_Customer_GetAllDL` (báº£n phĂ¢n trang, #877) vĂ  KHĂC `Ser_Customer_GetNew` (twin WinForm).
        //
        // đŸ”´đŸ”´đŸ”´ BUG THáº¬T (báº¥t Ä‘á»‘i xá»©ng â€” port 1:1 GIá»® NGUYĂN): ba bá»™ lá»c `PlateNo`/`FrameNo`/`EngineNo` cá»§a nguá»“n
        //   neo vĂ o **`t.`** (báº£ng `Ser_Customer`), KHĂ”NG pháº£i `car.` (báº£ng `ser_car`):
        //     `BuildClauseConditionSingle("and", "t.PlateNo", "like", "@strPlateNoPattern", â€¦)`
        //     `BuildClauseConditionSingle("and", "t.FrameNo", "like", "@strFrameNoPattern", â€¦)`
        //     `BuildClauseConditionSingle("and", "t.EngineNo", "like", "@strEngineNoPattern", â€¦)`
        //   Má»ŒI hĂ m anh em trong cĂ¹ng file dĂ¹ng `car.PlateNo`/`car.FrameNo`/`car.EngineNo` (dĂ²ng 908-910, 1327-1329);
        //   grep toĂ n cĂ¢y V20: `t.PlateNo`/`t.FrameNo`/`t.EngineNo` trĂªn `Ser_Customer` CHá»ˆ xuáº¥t hiá»‡n DUY NHáº¤T trong
        //   hĂ m nĂ y â‡’ `Ser_Customer` KHĂ”NG cĂ³ ba cá»™t Ä‘Ă³ â‡’ khi truyá»n pattern KHĂC Rá»–NG, cĂ¢u SQL nguá»“n nĂ©m lá»—i
        //   "Invalid column name 'PlateNo'" (bá»‹ catch â†’ tráº£ DataSet lá»—i). Khi pattern Rá»–NG, `BuildClauseConditionSingle`
        //   tráº£ "" â‡’ Ä‘iá»u kiá»‡n bá»‹ bá» â‡’ cháº¡y bĂ¬nh thÆ°á»ng. Port 1:1: pattern rá»—ng = bá» Ä‘iá»u kiá»‡n; pattern khĂ¡c rá»—ng =
        //   NĂ‰M Lá»–I (mĂ´ phá»ng Ä‘Ăºng lá»—i cá»™t khĂ´ng tá»“n táº¡i cá»§a nguá»“n) â€” KHĂ”NG thĂªm cá»™t vĂ o entity (thĂªm cá»™t sáº½ lĂ m bá»™ lá»c
        //   CHáº Y ÄÆ¯á»¢C, trĂ¡i hĂ nh vi nguá»“n).
        //
        // â ï¸ Bá»™ lá»c 1-2 lĂ  DANH SĂCH phĂ¢n tĂ¡ch `|` qua `BuildClauseConditionList` (IN + xá»­ lĂ½ token NULL/NOTNULL);
        //   bá»™ lá»c 3 lĂ  `like` má»™t giĂ¡ trá»‹; bá»™ lá»c 7 lĂ  `=` má»™t giĂ¡ trá»‹ (`t.IsActive`).
        // â ï¸ `zzzzClauseSelectTopSql` Ä‘Æ°á»£c chĂ¨n THĂ” vĂ o Ä‘áº§u SELECT (nguá»“n: `select zzzzClauseSelectTopSql t.* from â€¦`)
        //   â‡’ tham sá»‘ `selectTopSql` lĂ  máº£nh SQL do ngÆ°á»i gá»i cung cáº¥p (vd `top 100`). Port giá»¯ nguyĂªn hĂ nh vi chĂ¨n thĂ´.
        // â ï¸ Nguá»“n KHĂ”NG `ORDER BY` â‡’ Mini sáº¯p tÆ°á»ng minh theo `CusCode` cho á»•n Ä‘á»‹nh.
        // â ï¸ `Ser_Customer.CusID` â†’ Mini `ServiceCustomer.CusCode`; `IsActive` â†’ Mini `ServiceCustomer.FlagActive`.
        //   Entity `ServiceCustomer` Ä‘Ă£ Ä‘á»§ cá»™t â‡’ KHĂ”NG cáº§n Â§12.
        app.MapGet("/api/servicecustomers/get-all", async (AppDbContext db, ITenantContext t,
            string? cusIdList, string? dealerCodeList, string? cusNamePattern,
            string? plateNoPattern, string? frameNoPattern, string? engineNoPattern,
            string? isActiveConditionList, string? selectTopSql) =>
        {
            // đŸ”´ BUG nguá»“n: ba bá»™ lá»c neo `t.PlateNo`/`t.FrameNo`/`t.EngineNo` trĂªn `Ser_Customer` (cá»™t KHĂ”NG tá»“n táº¡i).
            //   Pattern khĂ¡c rá»—ng â‡’ SQL nguá»“n lá»—i "Invalid column name". Port 1:1: nĂ©m lá»—i tÆ°Æ¡ng Ä‘Æ°Æ¡ng.
            if (!string.IsNullOrWhiteSpace(plateNoPattern) || !string.IsNullOrWhiteSpace(frameNoPattern)
                || !string.IsNullOrWhiteSpace(engineNoPattern))
                throw new InvalidOperationException(
                    "Ser_Customer_GetAll: Invalid column name 'PlateNo'/'FrameNo'/'EngineNo' â€” nguá»“n neo ba bá»™ lá»c vĂ o " +
                    "`t.` (báº£ng Ser_Customer) trong khi cá»™t chá»‰ cĂ³ á»Ÿ `ser_car` (car.). Port 1:1 giá»¯ nguyĂªn lá»—i cá»§a nguá»“n.");

            var q = db.ServiceCustomers.Where(c => c.OrgId == t.OrgId);
            // Bá»™ lá»c 1: t.CusId â€” danh sĂ¡ch `|` (BuildClauseConditionList â†’ IN, cĂ³ xá»­ lĂ½ NULL/NOTNULL).
            if (!string.IsNullOrWhiteSpace(cusIdList))
            {
                var v = cusIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                q = q.Where(c => v.Contains(c.CusCode));
            }
            // Bá»™ lá»c 2: t.DealerCode â€” danh sĂ¡ch `|`.
            if (!string.IsNullOrWhiteSpace(dealerCodeList))
            {
                var v = dealerCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                q = q.Where(c => c.DealerCode != null && v.Contains(c.DealerCode));
            }
            // Bá»™ lá»c 3: t.CusName â€” like má»™t giĂ¡ trá»‹.
            if (!string.IsNullOrWhiteSpace(cusNamePattern))
            {
                var p = cusNamePattern!.Trim();
                q = q.Where(c => c.CusName != null && c.CusName.Contains(p));
            }
            // Bá»™ lá»c 7: t.IsActive â€” `=` má»™t giĂ¡ trá»‹.
            if (!string.IsNullOrWhiteSpace(isActiveConditionList))
            {
                var v = isActiveConditionList!.Trim();
                q = q.Where(c => c.FlagActive == v);
            }
            // Nguá»“n KHĂ”NG `ORDER BY` â‡’ Mini sáº¯p tÆ°á»ng minh theo `CusCode` cho á»•n Ä‘á»‹nh.
            var items = await q.OrderBy(c => c.CusCode)
                .Select(c => new { c.Id, c.CusCode, c.CusName, c.CusTypeID, c.Address, c.Mobile, c.Tel, c.Email,
                    c.TaxCode, c.Sex, c.DOB, c.DealerCode, c.ProvinceCode, c.DistrictCode, c.IDCardNo, c.FlagActive })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1546 = "#1546: Ser_Customer_GetAll â€” BizCarSv.Customer.cs:1414, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:7198",
                sevenFilters = "t.CusId (list '|') | t.DealerCode (list '|') | t.CusName (like) | t.PlateNo (like) | t.FrameNo (like) | t.EngineNo (like) | t.IsActive (=)",
                plateFrameEngineBug = "BUG NGUON: ba bo loc PlateNo/FrameNo/EngineNo neo `t.` (Ser_Customer) nhung cot chi co o ser_car (car.) â€” moi ham anh em dung car. => pattern khac rong lam SQL nguon loi 'Invalid column name'. Port 1:1 giu nguyen loi.",
                selectTopSqlInjectedRaw = "zzzzClauseSelectTopSql chen THO vao dau SELECT (nguon: select zzzzClauseSelectTopSql t.* from Ser_Customer t) â€” tham so selectTopSql la manh SQL do nguoi goi cung cap.",
                noOrderByInSource = "nguon KHONG ORDER BY; Mini sap theo CusCode cho on dinh",
                twoTreesDiffer = "3B: than ham LECH giua V20 va V20.2023.Release â€” khac biet CHI o khoi finally (cay 150 co them vai dong log WriteLogAsync); SQL va 7 bo loc GIONG HET. Port theo cay CHUAN V20." });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #855 MĂ€N Má»I: XOĂ KHĂCH HĂ€NG Dá»CH Vá»¤ â€” `Ser_Customer_Delete` (`Customer.cs`) =====
        // laptop `V20:5259-5377` md5 `e301df1f` (119 dĂ²ng) Â· mĂ¡y 150 `V20.2023.Release` md5 `af7582c3`. LIVE (4 vá» bá»c).
        // Mini cĂ³ `GET`/`POST /api/servicecustomers` nhÆ°ng **khĂ´ng cĂ³ `DELETE`** â‡’ mĂ n má»›i.
        //
        // đŸ”´đŸ”´đŸ”´ **GHI `IsActive = "False"` â€” GIĂ TRá» DUY NHáº¤T KIá»‚U NĂ€Y TRONG Cáº¢ Táº¦NG**
        //     `dt_Ser_Customer.Rows[0]["IsActive"] = **"False"**; alEffectiveColumn.Add("IsActive");`
        //   Äáº¿m **toĂ n bá»™** cĂ¡c chá»— gĂ¡n `["IsActive"] = â€¦` trong `TERP.BizCarSv` (bá» `Web References`) â€” **174 chá»—**,
        //   nhĂ³m theo giĂ¡ trá»‹:
        //     `strIsActive` **52** Â· `Constants.Flag.Active` **29** Â· `true` **27** Â· `TERP.Constants.Flag.Active` **23**
        //     Â· `TConst.Flag.Active` **17** Â· `DBNull.Value` **15** Â· `1` **4** Â· `Flag.Inactive` **2** Â· `"0"` **2**
        //     Â· `strSMSIsActive` 1 Â· `strSMSIsAcitve` 1 (#852) Â· `false` 1 Â· **`"False"` 1 â† CHĂNH LĂ€ ÄĂ‚Y**
        //   â‡’ `"False"` xuáº¥t hiá»‡n **Ä‘Ăºng má»™t láº§n trong toĂ n táº§ng**, vĂ  cĂ³ máº·t á»Ÿ **cáº£ hai** cĂ¢y nguá»“n â‡’ **chÆ°a ai vĂ¡**.
        //   â‡’ Náº¿u cá»™t lĂ  `varchar`: giĂ¡ trá»‹ lÆ°u lĂ  chuá»—i `'False'` â€” **khĂ´ng pháº£i `'1'` cÅ©ng khĂ´ng pháº£i `'0'`**.
        //     Má»i bá»™ lá»c Ä‘Ă£ gáº·p Ä‘á»u so **chuá»—i**: `cus.Isactive = '1'` (#837), `"IsActive","=","1"` (#844, #847),
        //     `f.FlagActive = '1'` (#850) â‡’ khĂ¡ch bá»‹ xoĂ¡ **biáº¿n máº¥t khá»i danh sĂ¡ch Ä‘ang hoáº¡t Ä‘á»™ng** (Ä‘Ăºng Ă½) **nhÆ°ng
        //     cÅ©ng khĂ´ng lá»t vĂ o danh sĂ¡ch `IsActive = '0'`** â‡’ **rÆ¡i khá»i Cáº¢ HAI danh sĂ¡ch**, khĂ´ng mĂ n nĂ o tĂ¬m láº¡i Ä‘Æ°á»£c.
        //   â‡’ Náº¿u cá»™t lĂ  `bit`: SQL Server Ă©p `'False'` â†’ `0`, hĂ nh vi **Ä‘Ăºng** â€” nhÆ°ng khi Ä‘Ă³ **27 chá»— gĂ¡n `true`**
        //     vĂ  **4 chá»— gĂ¡n `1`** vĂ  **2 chá»— gĂ¡n `"0"`** cÅ©ng Ä‘ang ghi **ba kiá»ƒu dá»¯ liá»‡u C# khĂ¡c nhau** vĂ o cĂ¹ng má»™t cá»™t.
        //   â‡’ DĂ¹ nhĂ¡nh nĂ o Ä‘Ăºng, Ä‘Ă¢y váº«n lĂ  **má»™t cá»™t, báº£y cĂ¡ch viáº¿t giĂ¡ trá»‹** â€” vĂ  Ä‘Ăºng luáº­t Háº°NG â‰  GIĂ TRá»:
        //     táº§ng **cĂ³** `Flag.Inactive`, chá»— nĂ y **khĂ´ng dĂ¹ng**.
        //
        // đŸ”´đŸ”´đŸ”´ **KHĂC BIá»†T NGHIá»†P Vá»¤ THáº¬T THá»¨ TÆ¯ GIá»®A HAI CĂ‚Y NGUá»’N â€” VĂ€ LĂ€ CĂI Lá»N NHáº¤T**
        //   md5 lá»‡ch â‡’ diff chuáº©n hoĂ¡: báº£n `V20.2023.Release` cĂ³ **thĂªm nguyĂªn má»™t region** `#region // Refine and Check Input`:
        //     `strCusId = TUtils.CUtils.StandardizeParam(strCusId);`
        //     `this.CheckExistCusID(_dbDealer, ref alParamsCoupleError, strCusId, out dt_Ser_Customer);`
        //     `if (StringUtils.StringEqual(dt_Ser_Customer.Rows[0]["IsActive"], TConst.Flag.Inactive))`
        //     `    throw â€¦Ser_Customer_Delete_**IsActiveNotMatched**;`
        //   Báº£n `V20` **khĂ´ng cĂ³ gĂ¬ cáº£** â€” chá»‰ `GetTableContents` rá»“i Ä‘á»c `Rows[0]` **tráº§n**.
        //   â‡’ NghÄ©a lĂ  phĂ©p Ä‘áº¿m `Raise`=0 / `Check`=0 tĂ´i Ä‘o **chá»‰ Ä‘Ăºng cho báº£n `V20`**; báº£n 2023 cĂ³ `Raise`=1, `Check`=1,
        //     **cá»™ng thĂªm** guard chá»‘ng xoĂ¡ láº¡i khĂ¡ch **Ä‘Ă£ bá»‹ xoĂ¡** (idempotency) vĂ  chuáº©n hoĂ¡ tham sá»‘.
        //   â‡’ **BĂ i há»c Ä‘o lÆ°á»ng**: má»i con sá»‘ `Raise`/`SaveData`/`Check` pháº£i ghi kĂ¨m **Ä‘o trĂªn cĂ¢y nĂ o**.
        //     Bá»‘n khĂ¡c biá»‡t tháº­t Ä‘Ă£ gáº·p: **thiáº¿u khá»‘i ghi** (#844, #852) Â· **Ä‘áº£o toĂ¡n tá»­** (#849) Â· **cá»™t vĂ´ háº¡i trong
        //     `select distinct`** (#848) Â· **thiáº¿u Háº²N má»™t region guard** (Ä‘Ă¢y).
        //
        // đŸ”´ **TĂN HĂ€M `_Delete` NHÆ¯NG REGION TĂN `Update` â€” XOĂ Má»€M** (ca thá»© HAI sau #848 `Ser_Mst_Location_Delete`):
        //   khĂ´ng má»™t cĂ¢u `delete` nĂ o; chá»‰ `SaveData` ba CSDL vá»›i `alEffectiveColumn = {IsActive, LogLUDateTime, LogLUBy}`.
        // đŸ”´ **`Rows[0]` tráº§n + Ä‘á»c `_dbDealer` nhÆ°ng ghi cáº£ ba CSDL** â€” **ca thá»© BA** cá»§a kiá»ƒu "guard háº¹p hÆ¡n pháº¡m vi ghi"
        //   (#851 `SerMstPartUpdateActive`, #854 `Ser_RO_UpdateAppId`, Ä‘Ă¢y) â‡’ **Ä‘á»§ ba** â‡’ theo luáº­t "láº§n thá»© ba thĂ¬ Ä‘i
        //   tĂ¬m hĂ m lĂ m ÄĂNG": pháº£n vĂ­ dá»¥ lĂ  **#848 `Ser_Mst_Location_Delete`** â€” ba guard cháº¡y trĂªn `_dbDealer` vĂ  lá»‡nh
        //   `update` cháº¡y trĂªn **cáº£ ba** CSDL â‡’ **guard bao trĂ¹m pháº¡m vi ghi**. ÄĂ³ lĂ  khuĂ´n Ä‘Ăºng Ä‘á»ƒ Ä‘á»‘i chiáº¿u.
        // đŸ“Œ Mini: `DELETE /api/servicecustomers/{cusCode}` â€” **xoĂ¡ má»m** Ä‘Ăºng nhÆ° nguá»“n nhÆ°ng ghi `"0"` (háº±ng cá»§a táº§ng,
        //   khĂ´ng pháº£i `"False"`), cĂ³ **guard tá»“n táº¡i** vĂ  **guard Ä‘Ă£-xoĂ¡-rá»“i** nhÆ° báº£n 2023.
        // ===== đŸ”´đŸ”´đŸ”´ #875 MĂ€N Má»I (chá»‰ cĂ³ trĂªn cĂ¢y 150): KĂCH HOáº T Láº I KHĂCH HĂ€NG â€” `Ser_Customer_Active` =====
        // Láº¥y tá»« hĂ ng Ä‘á»£i **60** vá»«a Ä‘o á»Ÿ #874. `BizCarSv.Customer.cs:6437` **trĂªn cĂ¢y `V20.2023.Release`**,
        // md5 `d59d8670` (140 dĂ²ng), **1** vá» bá»c. **3B**: cĂ¢y laptop `V20` **KHĂ”NG CĂ“ hĂ m nĂ y** (grep = rá»—ng)
        // â‡’ Ä‘Ă¢y lĂ  ca Ä‘áº§u tiĂªn port má»™t mĂ n **chá»‰ tá»“n táº¡i á»Ÿ má»™t cĂ¢y**, Ä‘Ăºng luáº­t #352/#873.
        //
        // đŸ”´đŸ”´đŸ”´ **GUARD Bá» CHĂ‰P NGUYĂN Tá»ª `Ser_Customer_Delete` â€” NĂN NĂ“ Tá»ª CHá»I ÄĂNG CA DUY NHáº¤T Cáº¦N PHá»¤C Vá»¤**
        //   `Ser_Customer_**Active**` (hĂ m **kĂ­ch hoáº¡t láº¡i**):
        //     `if (StringEqual(dt_Ser_Customer.Rows[0]["IsActive"], TConst.Flag.**Inactive**))`
        //     `    throw â€¦Ser_Customer_**Active**_IsActiveNotMatched;`
        //   `Ser_Customer_**Delete**` (#855, báº£n 2023) cĂ³ **y há»‡t** khá»‘i áº¥y, chá»‰ khĂ¡c mĂ£ lá»—i `â€¦_**Delete**_IsActiveNotMatched`.
        //   â‡’ Vá»›i `Delete`, *"Ä‘ang inactive thĂ¬ nĂ©m"* lĂ  **Ä‘Ăºng** (khĂ´ng xoĂ¡ láº¡i khĂ¡ch Ä‘Ă£ xoĂ¡).
        //   â‡’ Vá»›i `Active`, *"Ä‘ang inactive thĂ¬ nĂ©m"* lĂ  **NGÆ¯á»¢C**: khĂ¡ch **Ä‘ang bá»‹ vĂ´ hiá»‡u hoĂ¡** chĂ­nh lĂ  **ca duy nháº¥t**
        //     mĂ  hĂ m kĂ­ch hoáº¡t tá»“n táº¡i Ä‘á»ƒ phá»¥c vá»¥ â€” váº­y mĂ  guard **cáº¥m** Ä‘Ăºng ca Ä‘Ă³.
        //   â‡’ ÄĂ¢y lĂ  **chĂ©p-dĂ¡n guard giá»¯a hai hĂ m ngÆ°á»£c chiá»u**, chá»‰ Ä‘á»•i mĂ£ lá»—i.
        //
        // đŸ”´đŸ”´đŸ”´ **VĂ€ HAI Lá»–I TRIá»†T TIĂU NHAU â€” NĂN HĂ€M VáºªN CHáº Y "ÄĂNG"**
        //   Guard so `IsActive` vá»›i `TConst.Flag.Inactive` = **`"0"`**, nhÆ°ng cáº·p hĂ m nĂ y **ghi chuá»—i Anh ngá»¯**:
        //     `Ser_Customer_Delete` : `Rows[0]["IsActive"] = **"False"**`  (Ä‘Ă£ ghi á»Ÿ #855 â€” **duy nháº¥t** trong cáº£ táº§ng)
        //     `Ser_Customer_Active` : `Rows[0]["IsActive"] = **"True"**`   â† **ca thá»© hai**, nay má»›i lá»™
        //   â‡’ KhĂ¡ch bá»‹ vĂ´ hiá»‡u hoĂ¡ mang giĂ¡ trá»‹ `"False"`, **khĂ´ng** pháº£i `"0"` â‡’ guard `== "0"` **khĂ´ng bao giá» khá»›p**
        //     â‡’ hĂ m kĂ­ch hoáº¡t **váº«n cháº¡y**. **Guard sai chiá»u** bá»‹ **háº±ng sai giĂ¡ trá»‹** vĂ´ hiá»‡u hoĂ¡.
        //   â‡’ NghÄ©a lĂ : **sá»­a má»™t trong hai lá»—i mĂ  khĂ´ng sá»­a lá»—i kia sáº½ LĂ€M Há»NG hĂ m.**
        //     Â· Sá»­a háº±ng (`"False"`â†’`"0"`, `"True"`â†’`"1"`) mĂ  giá»¯ guard â‡’ **khĂ´ng kĂ­ch hoáº¡t láº¡i Ä‘Æ°á»£c khĂ¡ch nĂ o**.
        //     Â· Sá»­a guard (Ä‘á»•i thĂ nh *"pháº£i Ä‘ang inactive"*) mĂ  giá»¯ háº±ng â‡’ **khĂ´ng kĂ­ch hoáº¡t láº¡i Ä‘Æ°á»£c khĂ¡ch nĂ o**.
        //     â‡’ Pháº£i sá»­a **Ä‘á»“ng thá»i cáº£ hai**. Ghi rĂµ Ä‘á»ƒ ngÆ°á»i sau khĂ´ng "dá»n dáº¹p" tá»«ng pháº§n.
        //
        // âª **Cáº·p báº­t/táº¯t nay Ä‘Ă£ Ä‘á»§ Ä‘Ă´i** (bá»• sung #855): `"False"` á»Ÿ `_Delete` **vĂ ** `"True"` á»Ÿ `_Active`
        //   â‡’ khĂ´ng cĂ²n lĂ  "giĂ¡ trá»‹ duy nháº¥t kiá»ƒu nĂ y trong táº§ng" mĂ  lĂ  **má»™t cáº·p nháº¥t quĂ¡n vá»›i nhau nhÆ°ng lá»‡ch cáº£ táº§ng**
        //     (`Flag.Active="1"` / `Flag.Inactive="0"`). â›” **Chá»‰nh láº¡i phĂ¡t biá»ƒu cá»§a #855**: á»Ÿ Ä‘Ă³ tĂ´i Ä‘áº¿m `"False"`
        //     xuáº¥t hiá»‡n **Ä‘Ăºng má»™t láº§n** â€” Ä‘iá»u Ä‘Ă³ váº«n Ä‘Ăºng **trĂªn cĂ¢y laptop**; trĂªn cĂ¢y 150 cĂ²n cĂ³ `"True"` Ä‘i kĂ¨m.
        // âª Guard tá»“n táº¡i dĂ¹ng `this.CheckExistCusID(**_dbDealer**, â€¦)` rá»“i `Rows[0]` â‡’ helper nĂ©m khi khĂ´ng tháº¥y
        //   â‡’ thuá»™c nhĂ³m **guard giĂ¡n tiáº¿p** cá»§a #814, khĂ´ng pháº£i `Rows[0]` tráº§n.
        // đŸ”´ Äá»c `_dbDealer` nhÆ°ng ghi `_dbMain` + `_dbWH` + `_dbDealer` â‡’ **guard háº¹p hÆ¡n pháº¡m vi ghi** â€” ca thá»© **TÆ¯**
        //   cá»§a há» #338/#351 (sau #851, #854, #855); khĂ¡ch cĂ³ á»Ÿ Main mĂ  chÆ°a Ä‘á»“ng bá»™ Dealer sáº½ **khĂ´ng kĂ­ch hoáº¡t Ä‘Æ°á»£c**.
        // đŸ“Œ Mini: `POST /api/servicecustomers/{cusCode}/activate` â€” guard **Ä‘Ăºng chiá»u** (*pháº£i Ä‘ang vĂ´ hiá»‡u hoĂ¡*)
        //   vĂ  ghi **háº±ng cá»§a táº§ng** (`"1"`), khá»›p vá»›i `DELETE` Ä‘Ă£ port á»Ÿ #855 (ghi `"0"`).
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
            // 150) â€” Ser_Customer_Active ghi CA BA cot IsActive/LogLUDateTime/LogLUBy trong CUNG mot alColumnEffective;
            // port cu chi wire LogLUDateTime, bo sot LogLUBy.
            cus.LogLUDateTime = DateTime.UtcNow; cus.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                cusCode = code, flagActive = cus.FlagActive, activated = true,
                onlyExistsOnMachine150 = "#875: BizCarSv.Customer.cs:6437 tren cay V20.2023.Release, md5 d59d8670 (140 dong), 1 vo boc. Cay laptop V20 KHONG CO ham nay (grep = rong) => ca dau tien port mot man CHI TON TAI O MOT CAY, dung luat #352/#873; lay tu hang doi 60 vua do o #874",
                sourceGuardCopiedFromDeleteSoItRejectsTheOnlyCaseItServes = "GUARD BI CHEP NGUYEN TU Ser_Customer_Delete: if (StringEqual(dt_Ser_Customer.Rows[0][IsActive], TConst.Flag.Inactive)) throw Ser_Customer_Active_IsActiveNotMatched â€” Ser_Customer_Delete (#855, ban 2023) co Y HET khoi ay chi khac ma loi. Voi Delete, dang-inactive-thi-nem la DUNG (khong xoa lai khach da xoa). Voi Active, dang-inactive-thi-nem la NGUOC: khach DANG BI VO HIEU HOA chinh la CA DUY NHAT ma ham kich hoat ton tai de phuc vu, vay ma guard CAM dung ca do => chep-dan guard giua HAI HAM NGUOC CHIEU, chi doi ma loi",
                twoBugsCancelEachOther = "HAI LOI TRIET TIEU NHAU NEN HAM VAN CHAY DUNG: guard so IsActive voi TConst.Flag.Inactive = chuoi 0, nhung cap ham nay GHI CHUOI ANH NGU â€” Ser_Customer_Delete ghi False (da ghi o #855, duy nhat trong ca tang laptop) va Ser_Customer_Active ghi True (ca thu hai, nay moi lo). Khach bi vo hieu hoa mang gia tri False chu KHONG phai 0 => guard == 0 KHONG BAO GIO KHOP => ham kich hoat VAN CHAY. Guard sai chieu bi hang sai gia tri VO HIEU HOA",
                fixingOnlyOneOfThemBreaksIt = "SUA MOT TRONG HAI MA KHONG SUA LOI KIA SE LAM HONG HAM: (a) sua hang (False thanh 0, True thanh 1) ma giu guard => KHONG kich hoat lai duoc khach nao; (b) sua guard (doi thanh phai-dang-inactive) ma giu hang => cung KHONG kich hoat lai duoc khach nao. Phai sua DONG THOI CA HAI â€” ghi ro de nguoi sau khong don dep tung phan",
                correctsCountOf855 = "CHINH LAI phat bieu cua #855: o do toi dem chuoi False xuat hien DUNG MOT LAN â€” dieu do van DUNG TREN CAY LAPTOP; tren cay 150 con co True di kem o Ser_Customer_Active => cap bat/tat nhat quan VOI NHAU nhung lech CA TANG (Flag.Active=1 / Flag.Inactive=0)",
                positiveIndirectGuard = "AM TINH: guard ton tai dung this.CheckExistCusID(_dbDealer, ...) roi Rows[0] â€” helper nem khi khong thay => thuoc nhom GUARD GIAN TIEP cua #814, khong phai Rows[0] tran",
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
                    onlyNewTreeHasThisGuard = "ban V20 KHONG co guard nay â€” no doc Rows[0] TRAN nen truong hop nay la IndexOutOfRange tho; ban V20.2023.Release goi CheckExistCusID",
                });
            }
            if (cus.FlagActive == "0")
            {
                return Results.Conflict(new
                {
                    error = "Ser_Customer_Delete_IsActiveNotMatched", cusCode = code,
                    note = "khach da bi xoa truoc do â€” guard nay CHI co o ban V20.2023.Release",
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
                sourceWritesStringFalse = "#855: nguon ghi dt_Ser_Customer.Rows[0][IsActive] = \"False\". Dem TOAN BO cac cho gan [IsActive] = ... trong TERP.BizCarSv (bo Web References) duoc 174 cho, nhom theo gia tri: strIsActive 52, Constants.Flag.Active 29, true 27, TERP.Constants.Flag.Active 23, TConst.Flag.Active 17, DBNull.Value 15, so 1 bon cho, Flag.Inactive 2, chuoi 0 hai cho, strSMSIsActive 1, strSMSIsAcitve 1 (#852), false 1, va CHUOI False DUNG MOT LAN â€” chinh la day. Gia tri nay co mat o CA HAI cay nguon => chua ai va",
                twoBranchesBothBad = "neu cot la varchar: gia tri luu la chuoi False â€” KHONG phai 1 cung khong phai 0; moi bo loc da gap deu so CHUOI (cus.Isactive = 1 o #837, IsActive = 1 o #844 va #847, f.FlagActive = 1 o #850) => khach bi xoa bien mat khoi danh sach dang hoat dong (dung y) NHUNG cung khong lot vao danh sach IsActive = 0 => roi khoi CA HAI danh sach, khong man nao tim lai duoc. Neu cot la bit: SQL Server ep False thanh 0, hanh vi dung â€” nhung khi do 27 cho gan true, 4 cho gan so 1, 2 cho gan chuoi 0 dang ghi BA KIEU DU LIEU C# khac nhau vao cung mot cot. Du nhanh nao dung, day van la MOT COT BAY CACH VIET GIA TRI, va tang CO Flag.Inactive ma cho nay KHONG dung",
                fourthRealTreeDivergenceAndLargest = "KHAC BIET NGHIEP VU THAT THU TU giua hai cay nguon va la cai LON NHAT: ban V20.2023.Release co THEM NGUYEN MOT REGION #region // Refine and Check Input â€” StandardizeParam(strCusId); this.CheckExistCusID(_dbDealer, ref alParamsCoupleError, strCusId, out dt_Ser_Customer); if (StringEqual(dt_Ser_Customer.Rows[0][IsActive], TConst.Flag.Inactive)) throw Ser_Customer_Delete_IsActiveNotMatched. Ban V20 KHONG co gi ca, chi GetTableContents roi doc Rows[0] TRAN => phep dem Raise=0 / Check=0 CHI DUNG cho ban V20; ban 2023 co Raise=1, Check=1, cong guard chong xoa lai khach DA BI XOA (idempotency) va chuan hoa tham so",
                measurementLesson855 = "BAI HOC DO LUONG: moi con so Raise/SaveData/Check phai ghi kem DO TREN CAY NAO. Bon khac biet that da gap: thieu khoi ghi (#844, #852), dao toan tu (#849), cot vo hai trong select distinct (#848), thieu HAN mot region guard (day)",
                nameSaysDeleteRegionSaysUpdate = "ten ham _Delete nhung region ten Update â€” XOA MEM, ca thu HAI sau #848 Ser_Mst_Location_Delete: khong mot cau delete nao, chi SaveData ba CSDL voi alEffectiveColumn = {IsActive, LogLUDateTime, LogLUBy}",
                thirdOccurrenceOfNarrowGuard = "Rows[0] tran + doc _dbDealer nhung ghi ca ba CSDL â€” CA THU BA cua kieu guard hep hon pham vi ghi (#851 SerMstPartUpdateActive, #854 Ser_RO_UpdateAppId, day) => DU BA => theo luat lan-thu-ba-di-tim-ham-lam-DUNG: phan vi du la #848 Ser_Mst_Location_Delete, noi ba guard chay tren _dbDealer va lenh update chay tren CA BA CSDL => guard BAO TRUM pham vi ghi. Do la khuon dung de doi chieu",
                twoMachinesDiffed855 = "md5 lech (e301df1f laptop vs af7582c3 may 150) => da diff chuan hoa, ket qua o tren",
            });
        }).RequireAuthorization();

        app.MapPost("/api/servicecustomers", async (ServiceCustomerDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.CusName)) return Results.BadRequest(new { error = "Cáº§n CusName." });
            if (string.IsNullOrWhiteSpace(dto.Mobile) && string.IsNullOrWhiteSpace(dto.Tel)) return Results.BadRequest(new { error = "Cáº§n SÄT di Ä‘á»™ng hoáº·c cá»‘ Ä‘á»‹nh." });
            // #1041 GUARD `Ser_Customer_Update` (Customer.cs:5489): khi IsNormal="1" (Active) báº¯t buá»™c danh má»¥c
            //   "KHACHLE" (TConst.Ser_CusPersonType.CusTypeNormal) pháº£i Tá»’N Táº I VĂ€ ÄANG HOáº T Äá»˜NG cho Ä‘áº¡i lĂ½ Ä‘Ă³ â€”
            //   nguá»“n KHĂ”NG kiá»ƒm gĂ¬ khi IsNormal khĂ¡c Active (nhĂ¡nh if rá»—ng, giá»¯ nguyĂªn).
            if (dto.IsNormal == "1")
            {
                var cusTypeNormalExists = await db.CustomerTypes.AnyAsync(x => x.OrgId == t.OrgId
                    && x.CusTypeName == "KHACHLE" && x.DealerCode == dto.DealerCode && x.FlagActive == "1");
                if (!cusTypeNormalExists)
                    return Results.BadRequest(new { error = "Ser_MST_CustomerType_NotFound",
                        message = "Danh má»¥c loáº¡i khĂ¡ch 'KHACHLE' chÆ°a cĂ³ hoáº·c ngá»«ng hoáº¡t Ä‘á»™ng cho Ä‘áº¡i lĂ½ nĂ y.", dealerCode = dto.DealerCode });
            }
            var code = string.IsNullOrWhiteSpace(dto.CusCode) ? "CUS" + DateTime.Now.ToString("yyMMddHHmmss") : dto.CusCode.Trim().ToUpperInvariant();
            var c = await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusCode == code);
            var isUpdate = c is not null;
            var by1168 = (partnerUserCode ?? "system").Trim();
            var now1168 = DateTime.Now;
            if (c is null)
            {
                // #1168 SUA BUG THAT: nguon Ser_Customer_CreateX (BizCarSv.Customer.cs:21180+336-339, may 150)
                // ghi CreatedDate/CreatedBy/LogLUDateTime/LogLUBy tren dt_Ser_Customer khi tao moi â€” port cu
                // bo sot ca 4 cot.
                c = new ServiceCustomer { OrgId = t.OrgId, CusCode = code, CreatedDate = now1168, CreatedBy = by1168 };
                db.ServiceCustomers.Add(c);
            }
            // Ser_Customer_UpdateX (:21780+385-386) luon ghi LogLUDateTime/LogLUBy o CA hai nhanh tao/sua.
            c.LogLUDateTime = now1168; c.LogLUBy = by1168;
            c.CusName = dto.CusName; c.CusTypeID = dto.CusTypeID; c.Address = dto.Address; c.Mobile = dto.Mobile; c.Tel = dto.Tel;
            c.Email = dto.Email; c.TaxCode = dto.TaxCode; c.Sex = dto.Sex; c.DOB = dto.DOB;
            // #362 Â§12: khong co dong nay thi SalesCusID la COT CHET â€” dung benh #337/#342.
            c.SalesCusID = dto.SalesCusID;
            c.ContName = dto.ContName; c.ContMobile = dto.ContMobile; c.ContTel = dto.ContTel; c.ContEmail = dto.ContEmail; c.UpdatedAt = DateTime.Now;
            // ===== #221 parity: 15 trÆ°á»ng cĂ²n thiáº¿u cá»§a `CustomerCreate`/`CustomerUpdate` =====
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
            // #1040: `Ser_Customer_Update` (Customer.cs:5378, LIVE web) ghi `IsActive` â€” CHá»ˆ á»Ÿ nhĂ¡nh Sá»¬A (nguá»“n
            // `Ser_Customer_Create*` KHĂ”NG cĂ³ tham sá»‘ nĂ y, khĂ¡ch má»›i luĂ´n máº·c Ä‘á»‹nh hoáº¡t Ä‘á»™ng).
            if (isUpdate && dto.IsActive.HasValue)
            {
                c.FlagActive = dto.IsActive.Value ? "1" : "0";
                // BizCarSv.Customer.cs:5813-5864: khi kĂ­ch hoáº¡t láº¡i KH (IsActive=True) vĂ  cĂ³ phiáº¿u CSKH sinh nháº­t Ä‘ang chá» (Status="0"), cáº­p nháº­t láº¡i DateBth theo nÄƒm hiá»‡n táº¡i.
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
                careBthReactivateNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo BizCarSv.Customer.cs:5813-5864: khi kĂ­ch hoáº¡t láº¡i khĂ¡ch hĂ ng (IsActive=True), cĂ¡c phiáº¿u CSKH sinh nháº­t Ä‘ang chá» (Status=0) Ä‘Æ°á»£c Ä‘á»“ng bá»™ cáº­p nháº­t DateBth theo nÄƒm hiá»‡n táº¡i." });
        }).RequireAuthorization();


        // Nháº­p khĂ¡ch hĂ ng hĂ ng loáº¡t tá»« Excel (port 1:1 FrmImportCustomer) â€” tĂ¡i dĂ¹ng ServiceCustomer.
        // ===== đŸ”´ #332 Táº O KHĂCH **KĂˆM DANH SĂCH XE** trong má»™t lá»i gá»i (kĂªnh mĂ¡y tĂ­nh báº£ng) =====
        // Nguá»“n `CarSv_Ser_CustomerCar_Create_*` (`BizCarSv.Tab.cs`). MiniHTC vá»‘n chá»‰ cĂ³ hai cá»•ng Rá»œI
        //   (`POST /api/servicecustomers` vĂ  `POST /api/servicecars`) â‡’ thiáº¿u cá»•ng gá»™p mĂ  mĂ¡y tĂ­nh báº£ng dĂ¹ng.
        //
        // đŸ”´ TRACE TWIN â€” **HAI Ä‘Æ°á»ng LIVE gá»i HAI báº£n KHĂC NHAU**, khĂ´ng pháº£i má»™t báº£n tháº¯ng:
        //   `Ser_CustomerService.cs:54`  (Ä‘i qua WS, **mĂ¡y tĂ­nh báº£ng**) â†’ WS `WSCarSvTab.asmx.cs:1972`
        //                                                              â†’ `â€¦_New20190924`
        //   `Ser_CustomerService.cs:142` (gá»i `biz` **trá»±c tiáº¿p, táº¡i chá»—**) â†’ `â€¦_New20220926`
        //   Báº£n tráº§n `CarSv_Ser_CustomerCar_Create` (`:13123`) KHĂ”NG ai gá»i â‡’ CHáº¾T.
        //   â‡’ KhĂ´ng thá»ƒ chá»n "báº£n má»›i nháº¥t" lĂ m báº£n Ä‘Ăºng: **cáº£ hai Ä‘á»u Ä‘ang cháº¡y**, khĂ¡c nhau theo ÄÆ¯á»œNG Gá»ŒI.
        //
        // đŸ”´ Äá»˜ Lá»†CH giá»¯a hai báº£n LIVE â€” Ä‘o báº±ng táº­p cá»™t ghi, Ä‘Ăºng **Má»˜T** cá»™t: **`PlateColorCode`**.
        //   KhĂ¡ch + xe Ä‘á»u ghi y há»‡t nhau; chá»‰ báº£n 2022 nháº­n thĂªm `strPlateColorCode` vĂ  gá»i
        //   `SerCarCreateX20220926` thay cho `SerCarCreateX` (helper cÅ©ng chá»‰ hÆ¡n Ä‘Ăºng cá»™t Ä‘Ă³).
        //   â‡’ **Xe táº¡o tá»« MĂY TĂNH Báº¢NG máº¥t phĂ¢n loáº¡i mĂ u biá»ƒn**; xe táº¡o táº¡i chá»— thĂ¬ cĂ³. CĂ¹ng báº£ng `Ser_Car`.
        //   MiniHTC khĂ´ng chia hai Ä‘Æ°á»ng â‡’ port **Ä‘Æ°á»ng Ä‘áº§y Ä‘á»§ (2022)**, vĂ  tráº£ `plateColorNote` Ä‘á»ƒ chá»— nĂ o
        //   Ä‘á»‘i chiáº¿u vá»›i mĂ¡y tĂ­nh báº£ng cĂ²n biáº¿t vĂ¬ sao dá»¯ liá»‡u web Ä‘áº§y hÆ¡n.
        //
        // â ï¸ BÆ¯á»C 3B: `BizCarSv.Tab.cs` **md5 KHĂC nhau** giá»¯a laptop vĂ  mĂ¡y 150 (15341 vs 15323 dĂ²ng) â€”
        //   nhÆ°ng nÄƒm hĂ m cá»§a cá»¥m nĂ y dá»‹ch Ä‘á»u **+18 dĂ²ng** vĂ  md5 cá»§a trá»n vĂ¹ng `12431-13847` (laptop) â‰¡
        //   `12449-13865` (150) â‡’ **vĂ¹ng nĂ y giá»‘ng há»‡t**; chĂªnh lá»‡ch náº±m á»Ÿ Ä‘oáº¡n trĂªn (Ä‘Ă£ xá»­ lĂ½ á»Ÿ #319).
        //   Ghi láº¡i vĂ¬ file khĂ¡c md5 mĂ  vĂ¹ng cáº§n Ä‘á»c láº¡i giá»‘ng nhau lĂ  trÆ°á»ng há»£p dá»… káº¿t luáº­n vá»™i cáº£ hai chiá»u.
        //
        // đŸ”´ GUARD GIá»I TĂNH â€” báº¡ch danh sĂ¡ch Ä‘Ăºng HAI giĂ¡ trá»‹:
        //   `if (!IsNullOrEmpty(strGender) && strGender != Flag.Active && strGender != Flag.Inactive) throw`
        //   â‡’ `Sex` nháº­n **rá»—ng Â· "1" Â· "0"** (KHĂ”NG pháº£i "M"/"F"), rá»—ng váº«n há»£p lá»‡.
        //   â ï¸ Guard nĂ y chá»‰ cĂ³ á»Ÿ há» `*_CustomerCar_*Create` (Tab Â· Sales Â· MBS), **KHĂ”NG** cĂ³ á»Ÿ
        //     `Ser_Customer_Create` tráº§n â‡’ **khĂ´ng** thĂªm guard vĂ o `POST /api/servicecustomers` Ä‘ang cĂ³
        //     (lá»‡ #299: khĂ´ng tá»± cháº¿ luáº­t cho cá»•ng mĂ  nguá»“n khĂ´ng cháº·n).
        app.MapPost("/api/servicecustomers/with-cars", async (CustomerWithCarsDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.CusName)) return Results.BadRequest(new { error = "Cáº§n CusName." });
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (dealer.Length == 0) return Results.BadRequest(new { error = "Cáº§n DealerCode." });

            var gender = (dto.Gender ?? "").Trim();
            if (gender.Length > 0 && gender != "1" && gender != "0")
                return Results.BadRequest(new { error = "Giá»›i tĂ­nh khĂ´ng há»£p lá»‡: chá»‰ nháº­n rá»—ng, \"1\" hoáº·c \"0\".", gender });

            var now = DateTime.Now;
            var cusId = "TAB" + now.ToString("yyMMddHHmmssfff");
            var c = new ServiceCustomer
            {
                OrgId = t.OrgId, CusCode = cusId, DealerCode = dealer,
                CusName = dto.CusName!.Trim(), Address = dto.Address, Mobile = dto.Mobile,
                ContName = dto.ContName, ContAddress = dto.ContAddress, ContTel = dto.ContPhone,
                ProvinceCode = dto.ProvinceCode, DistrictCode = dto.DistrictCode,
                Sex = gender.Length == 0 ? null : gender,
                // Nguá»“n ghi `IDCardNo` á»Ÿ ÄĂ‚Y â€” ngÆ°á»£c háº³n kĂªnh TVO (#331) vá»‘n nháº­n rá»“i bá» rÆ¡i.
                //   CĂ¹ng má»™t trÆ°á»ng, hai kĂªnh Ä‘á»‘i xá»­ khĂ¡c nhau â‡’ khĂ´ng suy tá»« kĂªnh nĂ y sang kĂªnh kia.
                IDCardNo = dto.IDCardNo,
                IsContact = "1", FlagActive = "1", UpdatedAt = now,
                // #1166: nguá»“n CarSv_Ser_CustomerCar_Create_New20220926 (Tab.cs:12428-12775) ghi LogLUDateTime/
                // LogLUBy = strPartnerUserCode khi táº¡o dĂ²ng Ser_Customer má»›i â€” KHĂ”NG ghi CreatedDate/CreatedBy á»Ÿ
                // nhĂ¡nh nĂ y (Ä‘Ăºng luáº­t port dĂ²ng ACTIVE, khĂ´ng tá»± thĂªm 2 cá»™t nguá»“n khĂ´ng ghi).
                LogLUDateTime = now, LogLUBy = (partnerUserCode ?? "system").Trim(),
            };
            db.ServiceCustomers.Add(c);

            // Nguá»“n chuáº©n hoĂ¡ Ä‘Ăºng 6 trÆ°á»ng má»—i dĂ²ng xe (`StdDataInTable`) vĂ  truyá»n `null` cho má»i trÆ°á»ng cĂ²n
            //   láº¡i cá»§a helper (EngineNo Â· ProductYear Â· NgĂ yMua Â· Km Â· Báº£o hiá»ƒm Â· SalesCarID Â· Note).
            //   â‡’ cá»•ng mĂ¡y tĂ­nh báº£ng CHá»ˆ ghi Ä‘Æ°á»£c 6 trÆ°á»ng xe + `IsActive="1"`; khĂ´ng tá»± má»Ÿ rá»™ng.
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
                plateColorNote = "Cá»•ng nĂ y ghi PlateColorCode (Ä‘Æ°á»ng biz 2022). MĂ¡y tĂ­nh báº£ng cá»§a nguá»“n Ä‘i qua WS "
                    + "gá»i báº£n 2019 nĂªn KHĂ”NG ghi Ä‘Æ°á»£c cá»™t nĂ y â€” chĂªnh lá»‡ch duy nháº¥t giá»¯a hai Ä‘Æ°á»ng LIVE.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #961 `Ser_Customer_Create01` (LIVE, `BizCarSv.Customer.cs:2401`) â€” Táº O KHĂCH + PHIáº¾U SINH NHáº¬T +
        //   XE Háº¸P Cá»˜T, CHÆ¯A CĂ“ =====
        // PhĂ¡t hiá»‡n qua #408 (liá»‡t kĂª trá»n `BizCarSv.Customer.cs`, Ä‘áº¿m 0-hit, xĂ¡c nháº­n LIVE cáº£ hai mĂ¡y).
        // KHĂC háº³n `POST /api/servicecustomers` (táº¡o khĂ¡ch tráº§n) vĂ  `POST /api/servicecustomers/with-cars` (#332,
        //   nguá»“n `CarSv_Ser_CustomerCar_Create*`, kĂªnh mĂ¡y tĂ­nh báº£ng): Ä‘Ă¢y lĂ  Má»˜T hĂ m gateway riĂªng biá»‡t, cĂ³ HAI
        //   side-effect mĂ  hai cá»•ng kia khĂ´ng cĂ³:
        //   (1) **Tá»± Ä‘á»™ng táº¡o phiáº¿u CSKH sinh nháº­t** (`Ser_CustomerCareBth`, qua `ProcessSaveCareBth`) ngay khi táº¡o
        //       khĂ¡ch â€” `DateBth` = ngĂ y/thĂ¡ng sinh CHUáº¨N HOĂ Vá»€ NÄ‚M HIá»†N Táº I (khĂ´ng lÆ°u nÄƒm sinh gá»‘c), Status=
        //       Inactive (chÆ°a liĂªn há»‡). Chá»‰ táº¡o náº¿u cĂ³ `DOB`.
        //   (2) Xe (náº¿u cĂ³) táº¡o qua helper RIĂNG `ProcessSaveCar_ForHCC` â€” nguá»“n CĂ“ CHá»¦ Ă comment-out pháº§n lá»›n cá»™t
        //       (EngineNo/ProductYear/ColorCode/WarrantyRegistrationDate/DateBuyCar/CurrentKm/SalesCarID/Ins*/
        //       SerialNo/BatteryNo Ä‘á»u bá»‹ `//` â€” luáº­t port dĂ²ng ACTIVE) â‡’ CHá»ˆ ghi Ä‘Ăºng sĂ¡u cá»™t:
        //       DealerCode/CusID/ModelID(náº¿u cĂ³)/PlateNo/FrameNo/TradeMarkCode(náº¿u cĂ³) + Note(náº¿u cĂ³).
        // Guard giá»¯ nguyĂªn ba nhĂ¡nh nguá»“n: IDCardNo trĂ¹ng trong CĂ™NG Ä‘áº¡i lĂ½ (`mycheck_Ser_Customer_IDCardNo`) Â·
        //   ProvinceCode pháº£i tá»“n táº¡i Â· DistrictCode pháº£i tá»“n táº¡i (cĂ¹ng ProvinceCode) â€” vĂ  guard PlateNo trĂ¹ng
        //   (Active, cĂ¹ng Ä‘áº¡i lĂ½) khi cĂ³ xe Ä‘i kĂ¨m (`CheckExistPlateNo`).
        app.MapPost("/api/servicecustomers/create01", async (Customer01Dto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var dealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var idCardNo = (dto.IDCardNo ?? "").Trim().ToUpperInvariant();
            if (idCardNo.Length > 0)
            {
                var dupIdCard = await db.ServiceCustomers.AnyAsync(x => x.OrgId == t.OrgId
                    && x.DealerCode == dealerCode && x.IDCardNo == idCardNo);
                if (dupIdCard) return Results.Conflict(new { error = "mycheck_Ser_Customer_ExistIDCardNo",
                    message = "Sá»‘ CMND/CCCD Ä‘Ă£ tá»“n táº¡i á»Ÿ má»™t khĂ¡ch khĂ¡c cĂ¹ng Ä‘áº¡i lĂ½." });
            }
            var provinceCode = (dto.ProvinceCode ?? "").Trim().ToUpperInvariant();
            if (provinceCode.Length > 0)
            {
                var provinceExists = await db.MstProvinces.AnyAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == provinceCode);
                if (!provinceExists) return Results.BadRequest(new { error = "MyCheckExist_Province", message = "Tá»‰nh/thĂ nh khĂ´ng tá»“n táº¡i.", provinceCode });
            }
            var districtCode = (dto.DistrictCode ?? "").Trim().ToUpperInvariant();
            if (districtCode.Length > 0)
            {
                var districtExists = await db.MstDistricts.AnyAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == provinceCode && x.DistrictCode == districtCode);
                if (!districtExists) return Results.BadRequest(new { error = "MyCheckExist_District", message = "Quáº­n/huyá»‡n khĂ´ng tá»“n táº¡i trong tá»‰nh Ä‘Ă£ chá»n.", provinceCode, districtCode });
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
                // CreatedDate/CreatedBy tren dt_Ser_Customer (KHONG ghi LogLUDateTime/LogLUBy o ham nay â€”
                // dung dong ACTIVE, khong tu them 2 cot nguon khong co) â€” port cu chi co CreatedDate, thieu CreatedBy.
                CreatedBy = (partnerUserCode ?? "system").Trim(),
            };
            db.ServiceCustomers.Add(c);

            // ===== (1) Phiáº¿u CSKH sinh nháº­t tá»± Ä‘á»™ng â€” chá»‰ khi cĂ³ DOB, DateBth chuáº©n hoĂ¡ vá» NÄ‚M HIá»†N Táº I =====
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

            // ===== (2) Xe kĂ¨m theo â€” helper Háº¸P, chá»‰ sĂ¡u cá»™t (nguá»“n comment-out pháº§n cĂ²n láº¡i) =====
            object? carOut = null;
            if (dto.Car is not null && !string.IsNullOrWhiteSpace(dto.Car.PlateNo) && !string.IsNullOrWhiteSpace(dto.Car.FrameNo))
            {
                var plateNo = dto.Car.PlateNo!.Trim().ToUpperInvariant();
                var duplicatePlate = await db.ServiceCars.AnyAsync(x => x.OrgId == t.OrgId
                    && x.PlateNo == plateNo && x.DealerCode == c.DealerCode && x.FlagActive == "1");
                if (duplicatePlate) return Results.Conflict(new { error = "Ser_PlateNo_Exist", message = "Biá»ƒn sá»‘ Ä‘Ă£ tá»“n táº¡i (Ä‘ang hoáº¡t Ä‘á»™ng) á»Ÿ Ä‘áº¡i lĂ½ nĂ y." });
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
                narrowCarFieldsNote = "Nguon comment-out phan lon cot xe o ProcessSaveCar_ForHCC (EngineNo/ProductYear/ColorCode/WarrantyRegistrationDate/DateBuyCar/CurrentKm/SalesCarID/Ins*/SerialNo/BatteryNo) â€” chi ghi DUNG SAU cot, giu nguyen (luat port dong ACTIVE).",
                careBthAutoCreatedNote = "Co DOB thi tu dong tao phieu CSKH sinh nhat (Status Inactive), DateBth = ngay/thang sinh CHUAN HOA VE NAM HIEN TAI, khong luu nam sinh goc.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #1036 `Ser_Customer_CreateForDMS20220926` (LIVE, `BizCarSv.Customer.cs:3714`) â€” Táº O KHĂCH Tá»ª DMS
        //   + XE Äáº¦Y Äá»¦ Cá»˜T, CHÆ¯A CĂ“ =====
        // CĂ¹ng khuĂ´n #961 (Ser_Customer_Create01: cĂ¹ng field khĂ¡ch, cĂ¹ng side-effect CSKH sinh nháº­t qua
        // `ProcessSaveCareBth`, cĂ¹ng ba guard IDCardNo/Province/District) â€” KHĂC á» PHáº¦N XE: nguá»“n nĂ y gá»i
        // `ProcessSaveCar20220926` (Customer.cs:4807), ghi Äá»¦ **21 cá»™t** thay vĂ¬ 6 cá»™t háº¹p cá»§a `ProcessSaveCar_ForHCC`
        // (#961) â€” thĂªm EngineNo/ProductYear/ColorCode/WarrantyRegistrationDate/DateBuyCar/CurrentKm/SalesCarID/
        // InsStartDate/InsNo/InsFinishedDate/InsContractNo/SerialNo/BatteryNo/WarrantyExpiresDate/
        // CusConfirmedWarrantyDate/WarrantyKM/PlateColorCode. Guard xe riĂªng: `CheckExistPlateNo` (trĂ¹ng khuĂ´n #961).
        app.MapPost("/api/servicecustomers/create-fordms", async (CustomerForDmsDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var dealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var idCardNo = (dto.IDCardNo ?? "").Trim().ToUpperInvariant();
            if (idCardNo.Length > 0)
            {
                var dupIdCard = await db.ServiceCustomers.AnyAsync(x => x.OrgId == t.OrgId
                    && x.DealerCode == dealerCode && x.IDCardNo == idCardNo);
                if (dupIdCard) return Results.Conflict(new { error = "mycheck_Ser_Customer_ExistIDCardNo",
                    message = "Sá»‘ CMND/CCCD Ä‘Ă£ tá»“n táº¡i á»Ÿ má»™t khĂ¡ch khĂ¡c cĂ¹ng Ä‘áº¡i lĂ½." });
            }
            var provinceCode = (dto.ProvinceCode ?? "").Trim().ToUpperInvariant();
            if (provinceCode.Length > 0)
            {
                var provinceExists = await db.MstProvinces.AnyAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == provinceCode);
                if (!provinceExists) return Results.BadRequest(new { error = "MyCheckExist_Province", message = "Tá»‰nh/thĂ nh khĂ´ng tá»“n táº¡i.", provinceCode });
            }
            var districtCode = (dto.DistrictCode ?? "").Trim().ToUpperInvariant();
            if (districtCode.Length > 0)
            {
                var districtExists = await db.MstDistricts.AnyAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == provinceCode && x.DistrictCode == districtCode);
                if (!districtExists) return Results.BadRequest(new { error = "MyCheckExist_District", message = "Quáº­n/huyá»‡n khĂ´ng tá»“n táº¡i trong tá»‰nh Ä‘Ă£ chá»n.", provinceCode, districtCode });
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
                // ghi CreatedDate/CreatedBy tren dt_Ser_Customer (KHONG LogLUDateTime/LogLUBy, cung khuon #1170) â€”
                // port cu chi co CreatedDate, thieu CreatedBy.
                CreatedBy = (partnerUserCode ?? "system").Trim(),
            };
            db.ServiceCustomers.Add(c);

            // ===== (1) Phiáº¿u CSKH sinh nháº­t tá»± Ä‘á»™ng â€” giá»‘ng há»‡t #961 =====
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

            // ===== (2) Xe kĂ¨m theo â€” helper Äáº¦Y Äá»¦ (ProcessSaveCar20220926), 21 cá»™t =====
            object? carOut = null;
            if (dto.Car is not null && !string.IsNullOrWhiteSpace(dto.Car.PlateNo) && !string.IsNullOrWhiteSpace(dto.Car.FrameNo))
            {
                var plateNo = dto.Car.PlateNo!.Trim().ToUpperInvariant();
                var duplicatePlate = await db.ServiceCars.AnyAsync(x => x.OrgId == t.OrgId
                    && x.PlateNo == plateNo && x.DealerCode == c.DealerCode && x.FlagActive == "1");
                if (duplicatePlate) return Results.Conflict(new { error = "CheckExistPlateNo", message = "Biá»ƒn sá»‘ Ä‘Ă£ tá»“n táº¡i (Ä‘ang hoáº¡t Ä‘á»™ng) á»Ÿ Ä‘áº¡i lĂ½ nĂ y." });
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
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng nĂ o Ä‘á»ƒ nháº­p." });
            var errors = new List<object>();
            var seen = new HashSet<string>();
            var seenPlate = new HashSet<string>();   // #258: báº¯t trĂ¹ng BIá»‚N Sá» trong cĂ¹ng file nháº­p
            int created = 0, updated = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i]; var line = i + 1;
                if (string.IsNullOrWhiteSpace(r.CusName)) { errors.Add(new { line, error = "Thiáº¿u tĂªn khĂ¡ch hĂ ng." }); continue; }

                // ===== đŸ”´ #255 Bá»N GUARD cá»§a `FrmImportCustomer.cs:220-247` (md5 `fb5df1f7` â€” KHá»P 2 mĂ¡y) =====
                // DĂ¹ng `StringUtils.ValidateSpecialCharacter` (chá»‰ cáº¥m `(` `)` vĂ  xuá»‘ng dĂ²ng â€” xem helper).
                // Má»—i trÆ°á»ng má»™t THĂ”NG ÄIá»†P riĂªng, vĂ  **Ä‘á»u kĂ¨m tĂªn khĂ¡ch hĂ ng** Ä‘á»ƒ tra Ä‘Æ°á»£c dĂ²ng nĂ o.
                // â ï¸ Báº£n `Views/Insurance/ExcelUtil/FrmImportCustomer.cs` **KHĂ”NG cĂ³** khá»‘i nĂ y (khĂ¡c 34 dĂ²ng)
                //    â‡’ hai mĂ n import khĂ¡ch hĂ ng cĂ³ luáº­t KHĂC nhau; port theo báº£n `ExcelUtil` (cháº·t hÆ¡n).
                if (HasParenOrNewline(r.CusName))
                { errors.Add(new { line, error = "TĂªn khĂ¡ch hĂ ng khĂ´ng Ä‘Æ°á»£c chá»©a kĂ½ tá»± Ä‘áº·c biá»‡t. TĂªn khĂ¡ch hĂ ng: " + r.CusName }); continue; }
                if (HasParenOrNewline(r.Address))
                { errors.Add(new { line, error = "Äá»‹a chá»‰ khĂ´ng Ä‘Æ°á»£c chá»©a kĂ½ tá»± Ä‘áº·c biá»‡t. TĂªn khĂ¡ch hĂ ng: " + r.CusName }); continue; }
                if (HasParenOrNewline(r.ContName))
                { errors.Add(new { line, error = "Há» tĂªn ngÆ°á»i liĂªn há»‡ khĂ´ng Ä‘Æ°á»£c chá»©a kĂ½ tá»± Ä‘áº·c biá»‡t. TĂªn khĂ¡ch hĂ ng: " + r.CusName }); continue; }
                if (HasParenOrNewline(r.ContAddress))
                { errors.Add(new { line, error = "Äá»‹a chá»‰ ngÆ°á»i liĂªn há»‡ khĂ´ng Ä‘Æ°á»£c chá»©a kĂ½ tá»± Ä‘áº·c biá»‡t. TĂªn khĂ¡ch hĂ ng: " + r.CusName }); continue; }

                // ===== đŸ”´ #258 BIá»‚N Sá» â€” GAP: import khĂ¡ch hĂ ng cá»§a nguá»“n CĂ“ cá»™t biá»ƒn sá»‘ vĂ  kiá»ƒm nĂ³ =====
                // `FrmImportCustomer.cs:141-160`: má»—i dĂ²ng cĂ³ `TblSerCar.PlateNo`, kiá»ƒm HAI máº«u regex rá»“i
                //   kiá»ƒm **trĂ¹ng biá»ƒn sá»‘ trong file** â‡’ `MSG_WARNING_DUPLICATE_PLATENO` = "Biá»ƒn sá»‘ xe trĂ¹ng nhau".
                // â ï¸ Ngay giá»¯a hai guard Ä‘Ă³ cĂ³ khá»‘i regex kĂ½ tá»± Ä‘áº·c biá»‡t **Bá» COMMENT** (:150-154) â‡’ KHĂ”NG port
                //    (giá»‘ng `FrmImportPart` á»Ÿ #256).
                // Port cÅ© khĂ´ng cĂ³ cá»™t biá»ƒn sá»‘ nĂ o trong import khĂ¡ch hĂ ng â‡’ máº¥t cáº£ xe láº«n hai guard.
                if (!string.IsNullOrWhiteSpace(r.PlateNo))
                {
                    var plate = r.PlateNo!.Trim();
                    if (!IsValidPlateNo(plate))
                    { errors.Add(new { line, plateNo = plate, error = "Biá»ƒn sá»‘ khĂ´ng há»£p lá»‡" }); continue; }
                    if (!seenPlate.Add(plate))
                    { errors.Add(new { line, plateNo = plate, error = "Biá»ƒn sá»‘ xe trĂ¹ng nhau" }); continue; }
                }
                if (string.IsNullOrWhiteSpace(r.Mobile) && string.IsNullOrWhiteSpace(r.Tel)) { errors.Add(new { line, name = r.CusName, error = "Cáº§n SÄT di Ä‘á»™ng hoáº·c cá»‘ Ä‘á»‹nh." }); continue; }
                var code = string.IsNullOrWhiteSpace(r.CusCode) ? "CUS" + DateTime.Now.ToString("yyMMddHHmmssfff") + line : r.CusCode.Trim().ToUpperInvariant();
                if (!seen.Add(code)) { errors.Add(new { line, code, error = "MĂ£ khĂ¡ch hĂ ng bá»‹ trĂ¹ng trong file nháº­p." }); continue; }
                var c = await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusCode == code);
                var by1172 = (partnerUserCode ?? "system").Trim();
                var now1172 = DateTime.Now;
                if (c is null)
                {
                    // #1172 SUA BUG THAT: nguon Ser_Customer_Import (BizCarSv.Customer.cs:8069-8072) ghi du 4 cot
                    // nhat ky tren dt_Ser_Customer khi tao moi tung dong Excel â€” port cu bo sot toan bo.
                    c = new ServiceCustomer { OrgId = t.OrgId, CusCode = code, CreatedDate = now1172, CreatedBy = by1172 };
                    db.ServiceCustomers.Add(c); created++;
                }
                else updated++;
                // Nhanh sua (:8598-8599) luon ghi LogLUDateTime/LogLUBy o ca hai nhanh tao/sua.
                c.LogLUDateTime = now1172; c.LogLUBy = by1172;
                c.CusName = r.CusName; c.Mobile = r.Mobile; c.Tel = r.Tel; c.Address = r.Address; c.Email = r.Email; c.UpdatedAt = DateTime.Now;
                // #255: hai cá»™t ngÆ°á»i liĂªn há»‡ mĂ  nguá»“n CĂ“ kiá»ƒm nhÆ°ng import cÅ© khĂ´ng nháº­n/khĂ´ng gĂ¡n (Â§12).
                c.ContName = r.ContName; c.ContAddress = r.ContAddress;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = rows.Count, created, updated, errorCount = errors.Count, errors });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #939 `Ser_Customer_Import` (LIVE, `BizCarSv.Customer.cs:7417`) â€” KĂNH WS RIĂNG, CHÆ¯A CĂ“ =====
        // â ï¸ Route KHĂC `/api/servicecustomers/import` á»Ÿ trĂªn (port `FrmImportCustomer.cs` â€” kĂªnh WinForm, guard
        // kĂ½ tá»± Ä‘áº·c biá»‡t + trĂ¹ng biá»ƒn sá»‘ trong file). ÄĂºng há» #397/#938: nguá»“n cĂ³ HAI kĂªnh nháº­p khĂ¡ch hĂ ng Ä‘á»™c láº­p â€”
        // WinForm gá»i `FrmImportCustomer`, há»‡ ngoĂ i/Ä‘á»‘i tĂ¡c gá»i tháº³ng WS `Ser_Customer_Import` â€” KHĂ”NG pháº£i trĂ¹ng láº·p.
        // Nguá»“n nháº­n DataSet Excel gá»“m cáº£ cá»™t XE (TrademarkCode/ModelName/PlateNo/FrameNo/EngineNo/ProductYear/
        // ColorCode) LáºªN cá»™t KHĂCH (CusName/CusTypeName/Ä‘á»‹a chá»‰/liĂªn há»‡) â€” Má»˜T DĂ’NG Táº O/Cáº¬P NHáº¬T Äá»’NG THá»œI khĂ¡ch
        // hĂ ng VĂ€ xe cá»§a khĂ¡ch, khĂ¡c `/import` (chá»‰ khĂ¡ch, xe lĂ  tuá»³ chá»n phá»¥).
        //   1) Guard 5 trÆ°á»ng báº¯t buá»™c: CusName/TrademarkCode/PlateNo/FrameNo/ModelName/CusTypeName khĂ´ng rá»—ng.
        //   2) `ModelName` pháº£i khá»›p má»™t dĂ²ng ACTIVE trong `Ser_Mst_Model` cá»§a ÄĂNG Ä‘áº¡i lĂ½ â€” khĂ´ng tháº¥y thĂ¬ nĂ©m
        //      `Ser_Customer_ImportModelNotFound`. `CusTypeName` tÆ°Æ¡ng tá»± vá»›i `Ser_MST_CustomerType`.
        //   3) XĂ©t xe Ä‘Ă£ tá»“n táº¡i theo `(PlateNo, DealerCode)` Ä‘á»ƒ quyáº¿t Ä‘á»‹nh NHĂNH táº¡o má»›i hay cáº­p nháº­t Cáº¢ khĂ¡ch
        //      láº«n xe (dĂ¹ng chung `ProcessCustomerCreate/Update` + `ProcessCarCreate/Update` â€” helper ná»™i bá»™ Ä‘Ă£
        //      port ráº£i rĂ¡c qua cĂ¡c endpoint khĂ¡ch/xe khĂ¡c, á»Ÿ Ä‘Ă¢y gá»™p láº¡i thĂ nh Má»˜T giao dá»‹ch/dĂ²ng Excel).
        // đŸ”´ Ná»£ #395 lan sang: `CustomerCar` (entity Mini dĂ¹ng cho xe khĂ¡ch) khĂ´ng cĂ³ cá»™t `DealerCode` â€” tra xe theo
        // PlateNo KHĂ”NG lá»c Ä‘Æ°á»£c Ä‘áº¡i lĂ½ (giá»‘ng há»‡t debt Ä‘Ă£ ghi á»Ÿ #921/#911/#938). Giá»¯ nguyĂªn, khĂ´ng tá»± thĂªm cá»™t.
        // đŸ”´đŸ”´ #976 Sá»¬A PARITY: nguá»“n gá»i `ProcessCustomerCreate`/`ProcessCustomerUpdate` vá»›i 18 tham sá»‘ (Cáº¢ HAI
        // nhĂ¡nh cĂ¹ng bá»™) vĂ  `ProcessCarCreate`/`ProcessCarUpdate` cĂ³ `strTradeMarkCode`/`strProductYear`
        // (`BizCarSv.Customer.cs:7644-7760`) â€” port cÅ© chá»‰ gĂ¡n 5/18 trÆ°á»ng khĂ¡ch (ká»ƒ cáº£ `Fax`/`ProductYear` ÄĂƒ CĂ“
        // sáºµn trong DTO nhÆ°ng chÆ°a bao giá» Ä‘Æ°á»£c Ä‘á»c) vĂ  bá» háº³n TradeMarkCode/ProductYear cá»§a xe (entity `CustomerCar`
        // chÆ°a cĂ³ hai cá»™t nĂ y â€” bá»• sung Â§12). VĂ¡ Ä‘á»§ cáº£ hai nhĂ¡nh Create/Update, Ä‘Ăºng nguá»“n "cĂ¹ng bá»™ tham sá»‘".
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
                // khi tao; ProcessCustomerUpdate (:8305+293-294) chi ghi LogLUDateTime/LogLUBy â€” port cu bo sot ca hai.
                if (isNewCus1173) { cus.CreatedDate = now1173; cus.CreatedBy = by1173; }
                cus.LogLUDateTime = now1173; cus.LogLUBy = by1173;
                // #976: ProcessCustomerCreate/ProcessCustomerUpdate (nguá»“n) nháº­n ÄĂNG bá»™ tham sá»‘ nĂ y á»Ÿ Cáº¢ HAI nhĂ¡nh â€”
                // port cÅ© chá»‰ gĂ¡n 5/18 trÆ°á»ng, 13 trÆ°á»ng cĂ²n láº¡i (ká»ƒ cáº£ Fax/ProductYear Ä‘Ă£ CĂ“ trong DTO) bá»‹ rá»›t Ă¢m tháº§m.
                cus.CusName = row.CusName; cus.CusTypeID = cusType.CusTypeCode; cus.DealerCode = dl;
                cus.Sex = row.Sex; cus.Address = row.Address; cus.Tel = row.Tel; cus.Mobile = row.Mobile;
                cus.Fax = row.Fax; cus.Email = row.Email; cus.Website = row.Website; cus.Bank = row.Bank;
                cus.BankAccountNo = row.BankAccountNo; cus.TaxCode = row.TaxCode; cus.IsContact = row.IsContact;
                cus.ContName = row.ContName; cus.ContSex = row.ContSex; cus.ContAddress = row.ContAddress;
                cus.ContTel = row.ContTel; cus.ContMobile = row.ContMobile; cus.ContFax = row.ContFax; cus.ContEmail = row.ContEmail;
                await db.SaveChangesAsync();   // Ä‘áº£m báº£o cus cĂ³ Id/CusCode trÆ°á»›c khi gĂ¡n vĂ o car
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

        // ===== đŸ”´ #278 PARITY vá»›i báº£n Tá»”NG ÄĂ€I iCIC (`50.Source/ERP.ICIC` â€” há»‡ CHá»ˆ CĂ“ TRĂN LAPTOP) =====
        // â ï¸ #211 ÄĂƒ port báº£ng `Ser_CustomerCare72h` (ká»ƒ cáº£ `Survey1..28`) tá»« **DMSCarSv** â‡’ lÆ°á»£t nĂ y chá»‰ Äá»I CHIáº¾U
        //   thĂªm vá»›i báº£n cá»§a há»‡ iCIC vĂ  vĂ¡ LUáº¬T Lá»ŒC cĂ²n thiáº¿u, KHĂ”NG dá»±ng báº£ng/endpoint má»›i.
        // TRACE TWIN: `Ser_CustomerCare_Get72h` cĂ³ **Báº¢Y** báº£n; WS `WSCarSv_ICIC.cs:1598` gá»i `_New20230315`
        //   (`ZTemp.cs:3170`) â‡’ 6 báº£n cháº¿t. Báº£n `_New20161029` náº±m **CUá»I FILE**: chá»n "hĂ m cuá»‘i" lĂ  láº¥y báº£n CÅ¨ NHáº¤T.
        //
        // Bá»N ÄIá»€U KIá»†N Lá»ŒC cá»§a nguá»“n (`ZTemp.cs:3325-3345`) mĂ  endpoint nĂ y THIáº¾U:
        //   1. IsReRepair = "0" â€” loáº¡i lá»‡nh Sá»¬A Láº I (khĂ¡ch quay láº¡i vĂ¬ lá»—i cÅ© â‡’ khĂ´ng pháº£i ca chÄƒm sĂ³c má»›i).
        //   2. ROType != "PDI" **hoáº·c ROType is null** â€” loáº¡i PDI nhÆ°ng váº¿ null VáºªN ÄÆ¯á»¢C Láº¤Y.
        //   3. Danh sĂ¡ch Ä‘áº¡i lĂ½ bá»‹ loáº¡i Ă¡p cho **Cáº¢ BA** báº£ng (tt/cus/car) â€” lá»c má»™t báº£ng lĂ  chÆ°a Ä‘á»§.
        //   4. IsROFinish pháº£i Ä‘Ăºng "1"/"0" (rá»—ng cÅ©ng khĂ´ng nháº­n) â‡’ nguá»“n nĂ©m `..._IsRoFinish`.
        //      á» Ä‘Ă¢y tham sá»‘ Ä‘á»ƒ **tuá»³ chá»n** cho khá»i vá»¡ lá»i gá»i cÅ©; Ä‘Ă£ truyá»n thĂ¬ pháº£i Ä‘Ăºng â€” sai lá»‡ch Cá» Ă.
        // â ï¸ KHĂ”NG port khá»‘i `CheckUpdateCusCare(...)` Ä‘áº§u hĂ m nguá»“n â€” **Ä‘Ă£ bá»‹ comment**; port vĂ o thĂ¬ API Äá»ŒC
        //   danh sĂ¡ch láº¡i Ä‘i GHI tráº¡ng thĂ¡i.
        // đŸ“Œ Ná»¢: báº£n iCIC sau khi ghi cĂ²n gá»i ngÆ°á»£c **WS CarSv cá»§a chĂ­nh Ä‘áº¡i lĂ½** (`_strConfig_OS_URLWSCarSv` thay
        //   `@strDealerCode`) â€” iCIC lĂ  tá»•ng Ä‘Ă i Táº¬P TRUNG, ghi xuá»‘ng há»‡ tá»«ng Ä‘áº¡i lĂ½.
        app.MapGet("/api/customercares", async (AppDbContext db, ITenantContext t, string? type, string? status, string? plate,
            string? isRoFinish, string? rejectDealers) =>
        {
            if (!string.IsNullOrWhiteSpace(isRoFinish) && isRoFinish != "1" && isRoFinish != "0")
                return Results.BadRequest(new { error = "IsROFinish chá»‰ nháº­n 1 hoáº·c 0.", isRoFinish });

            var q = db.CustomerCares.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(c => c.CareType == type);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(c => c.Status == status);
            if (!string.IsNullOrWhiteSpace(plate)) q = q.Where(c => c.PlateNo != null && c.PlateNo.Contains(plate.ToUpper()));

            // Äiá»u kiá»‡n 3 â€” Ä‘áº¡i lĂ½ bá»‹ loáº¡i (MiniHTC gá»™p má»™t cá»™t trĂªn phiáº¿u; nguá»“n tĂ¡ch ba báº£ng).
            var reject = (rejectDealers ?? "").Split(new[] { ',', '|' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0).ToList();
            if (reject.Count > 0) q = q.Where(c => c.DealerCode == null || !reject.Contains(c.DealerCode));

            // Äiá»u kiá»‡n 1 + 2 â€” tra sang Äáº¦U lá»‡nh sá»­a chá»¯a. â ï¸ KHĂ”NG dĂ¹ng `RoServiceItem.ROType`: cĂ¹ng tĂªn cá»™t
            //   nhÆ°ng lĂ  loáº¡i cĂ´ng viá»‡c Tá»ªNG DĂ’NG; join sang Ä‘Ă³ thĂ¬ má»™t lá»‡nh 5 dĂ²ng bá»‹ xĂ©t 5 láº§n.
            var roOk = await db.RepairOrders.Where(r => r.OrgId == t.OrgId
                    && (r.IsReRepair == null || r.IsReRepair == "0")
                    && (r.ROType == null || r.ROType != "PDI"))
                .Select(r => r.RONo).ToListAsync();
            q = q.Where(c => c.RONo == null || roOk.Contains(c.RONo));

            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new
            { c.CareNo, c.CareType, c.RONo, c.PlateNo, c.CusName, c.CusPhone, c.ContactDate, c.Status, c.Result, c.ContactedAt,
              c.IsCall, c.IsFeedback, c.CusFeedback, c.IsSendmail, c.Note, c.DealerCode,
              c.CusID, c.CarID, c.CreatedAt }).ToListAsync();   // #210 Â§12 Â· #278 Â· #457 Â· #1296 Â§12
            // "ChÆ°a liĂªn há»‡" nháº­n cáº£ mĂ£ nguá»“n PEND láº«n giĂ¡ trá»‹ Pending cá»§a dá»¯ liá»‡u táº¡o trÆ°á»›c khi vĂ¡ mĂ£ tráº¡ng thĂ¡i.
            return Results.Ok(new { count = items.Count, pending = items.Count(x => x.Status is "PEND" or "Pending"), items });
        }).RequireAuthorization();


        // ===== đŸ”´ #457 TWIN THáº¬T Cá»¦A MĂ€N `FrmCustomerCare` â€” trÆ°á»›c nay map NHáº¦M =====
        // Ghi chĂº cÅ© á»Ÿ Ä‘áº§u cá»¥m ghi "port 1:1 FrmCustomerCare", nhÆ°ng luáº­t lá»c láº¡i láº¥y tá»« **báº£n iCIC**
        //   `Ser_CustomerCare_Get72h_New20230315` (#278). Trace láº¡i tá»« chĂ­nh form
        //   (`Views/Customer/FrmCustomerCare.cs:197 DoPaging`): form gá»i
        //     `_serMain.Ser_CustomerCare_GetNew(...)`   â€” 22 tham sá»‘, **PHĂ‚N TRANG PHĂA MĂY CHá»¦**
        //     `_serWH.Ser_CustomerCare_GetNew_WH(...)`  â€” báº£n kho, chá»‰ khi tick "tra Cáº¢ lá»‹ch sá»­"
        //   â‡’ twin Ä‘Ăºng lĂ  `BizCarSv.Customer.cs:12288` (báº£n WH: `BizCarSv.WH.cs:26604`).
        //   đŸ“Œ Báº«y "map twin theo TĂN": tĂªn mĂ n cĂ³ chá»¯ *CustomerCare* nĂªn endpoint cÅ© bĂ¡m vĂ o báº£ng
        //     `Ser_CustomerCare`, cĂ²n mĂ n thĂ¬ cháº¡y má»™t hĂ m khĂ¡c háº³n. Endpoint cÅ© GIá»® NGUYĂN (nĂ³ Ä‘Ăºng vá»›i
        //     báº£n iCIC); endpoint nĂ y bá»• sung Ä‘Ăºng Ä‘Æ°á»ng cá»§a mĂ n WinForm.
        //
        // đŸ”´ Bá»N `left join` nhÆ°ng **BA CĂI CHáº¾T** (luáº­t #414): WHERE cĂ³ `ro.IsReRepair=0` vĂ 
        //   `ro.Status in (FNS)` Ä‘áº·t trĂªn báº£ng **LEFT** `ser_ro` â‡’ LEFT hoĂ¡ INNER. MĂ  `ro` chá»‰ ná»‘i Ä‘Æ°á»£c qua
        //   `c72.ROID` (báº£ng 72h) â‡’ **phiáº¿u DOB vĂ  phiáº¿u Báº£o dÆ°á»¡ng KHĂ”NG BAO GIá»œ ra káº¿t quáº£**, dĂ¹ nguá»“n cĂ³ ná»‘i
        //   háº³n `Ser_CustomerCareDOB` vĂ  `Ser_CustomerCareMaintance`. MĂ n nĂ y thá»±c cháº¥t **chá»‰ hiá»‡n ca 72h Ä‘Ă£
        //   giao xe xong**. Tráº£ cá» `dobAndMaintenanceUnreachable` Ä‘á»ƒ khĂ´ng ai tÆ°á»Ÿng lĂ  thiáº¿u dá»¯ liá»‡u.
        // đŸ”´ `join ser_car car on tt.carID=car.carID AND tt.CusID=car.CusID` â€” INNER, ná»‘i HAI cá»™t â‡’ xe sang
        //   tĂªn chá»§ khĂ¡c lĂ  **máº¥t phiáº¿u lĂºc Äá»ŒC** (luáº­t #410). Äáº¿m vĂ  tráº£ `droppedByCarOwnerMismatch`.
        // âª `SELECT distinct â€¦ , Row_Number() over(â€¦) MyRowIdx` â€” `MyRowIdx` duy nháº¥t tá»«ng dĂ²ng nĂªn **DISTINCT
        //   VĂ” HIá»†U**. Giá»¯ nguyĂªn hĂ nh vi (khĂ´ng tá»± khá»­ trĂ¹ng), ghi cá» `distinctIneffectiveInSource`.
        // â ï¸ Sáº¯p xáº¿p phĂ¢n trang theo `ro.ActualDeliveryDate DESC` â€” **ngĂ y giao xe cá»§a lá»‡nh sá»­a chá»¯a**, KHĂ”NG
        //   pháº£i ngĂ y táº¡o phiáº¿u CSKH. `ORDER BY` náº±m TRONG `Row_Number()` nĂªn há»£p lá»‡ (khĂ´ng dĂ­nh báº«y #415).
        // â ï¸ Cá»­a sá»• trang: `@MyRowIdx_Start = start + 1` (C# Ä‘áº¿m tá»« 0, SQL tá»« 1), `@MyRowIdx_End = start + count`.
        // â ï¸ Ba thá»§ tá»¥c sinh phiáº¿u tá»± Ä‘á»™ng (`ProcCusToCareDoB`, `ProcCusToCareManitance`, `ProcCusToCareManitanceByKm`)
        //   **Ä‘á»u bá»‹ comment** â‡’ port dĂ²ng ACTIVE: API Ä‘á»c KHĂ”NG sinh phiáº¿u.
        // â ï¸ Giá»›i tĂ­nh lÆ°u dáº¡ng CHUá»–I "True"/"False" (khĂ´ng pháº£i bool/1/0): Trueâ†’"Nam", Falseâ†’"Ná»¯".
        // ===== âœ… #462 NHĂNH "TRA Cáº¢ Lá»CH Sá»¬" (`_WH`) â€” ÄĂƒ DIFF, **KHĂ”NG cĂ³ luáº­t riĂªng nĂ o** =====
        // Ă” tick `chkQueryFullHistory` cá»§a `FrmCustomerCare` Ä‘á»•i lá»i gá»i sang `Ser_CustomerCare_GetNew_WH`
        //   (`BizCarSv.WH.cs:26604`). Theo luáº­t #414, DIFF **hai chuá»—i SQL vá»›i nhau** trÆ°á»›c khi Ä‘á»c riĂªng:
        //   sau khi chuáº©n hoĂ¡ khoáº£ng tráº¯ng vĂ  bá» háº­u tá»‘ `_WH`, **324 dĂ²ng vs 328 dĂ²ng**, vĂ  toĂ n bá»™ khĂ¡c biá»‡t lĂ :
        //     Â· cháº¡y trĂªn `_dbWH` thay vĂ¬ `_dbDealer`  (khĂ¡c **CÆ  Sá» Dá»® LIá»†U**, khĂ´ng khĂ¡c nghiá»‡p vá»¥);
        //     Â· `--//[mylock]` thay cho `with(nolock)`;
        //     Â· bá» tiá»n tá»‘ chĂ©o-DB `[@strDBName_CommonCenter].[dbo].` cho `Ser_CustomerCareDOB` vĂ  `ser_mst_model`
        //       (trong DB kho hai báº£ng Ä‘Ă³ lĂ  báº£ng cá»¥c bá»™);
        //     Â· chá»¯ hoa/thÆ°á»ng cá»§a tá»« khoĂ¡ SQL vĂ  vá»‹ trĂ­ xuá»‘ng dĂ²ng.
        //   â‡’ **Bá»™ lá»c, phĂ©p ná»‘i, thá»© tá»±, phĂ¢n trang: GIá»NG Há»†T** â€” ká»ƒ cáº£ cĂ¹ng dĂ­nh lá»—i LEFT cháº¿t Ä‘Ă£ nĂªu á»Ÿ #457.
        //   đŸ“Œ Káº¿t quáº£ Ă‚M TĂNH, ghi Ä‘á»ƒ lÆ°á»£t sau khá»i Ä‘á»c láº¡i: "tra cáº£ lá»‹ch sá»­" **khĂ´ng pháº£i truy váº¥n khĂ¡c**,
        //     chá»‰ lĂ  **kho dá»¯ liá»‡u khĂ¡c**. MiniHTC má»™t CSDL nĂªn tham sá»‘ `fullHistory` chá»‰ pháº£n chiáº¿u Ă½ Ä‘á»‹nh.
        app.MapGet("/api/customercares/search", async (AppDbContext db, ITenantContext t,
            string? cusName, string? plateNo, string? status, string? careType,
            DateTime? deliveryFrom, DateTime? deliveryTo, DateTime? checkInFrom, DateTime? checkInTo,
            int? start, int? count, bool? fullHistory) =>
        {
            var st = Math.Max(0, start ?? 0);
            var cnt = Math.Clamp(count ?? 50, 1, 500);

            // Báº£ng lá»‡nh sá»­a chá»¯a Ä‘Ă£ bá»‹ hai Ä‘iá»u kiá»‡n WHERE Ă©p thĂ nh INNER (xem ghi chĂº).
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
            // INNER join hai cá»™t sang xe â€” chá»‰ Ă¡p khi phiáº¿u cĂ³ Ä‘á»§ hai khoĂ¡ (dá»¯ liá»‡u cÅ© cĂ³ thá»ƒ trá»‘ng).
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

            var total = rows.Count;   // nguá»“n tráº£ MyCount tá»« #tbl_ID TRÆ¯á»C khi cáº¯t trang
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
                rowIdxStart = st + 1, rowIdxEnd = st + cnt,   // Ä‘Ăºng @MyRowIdx_Start/@MyRowIdx_End cá»§a nguá»“n
                items = page,
                droppedByCarOwnerMismatch,
                dobAndMaintenanceUnreachable = true,
                distinctIneffectiveInSource = true,
                autoGenerateProcsCommentedOut = true,
                note = "Twin cá»§a FrmCustomerCare lĂ  Ser_CustomerCare_GetNew (khĂ´ng pháº£i báº£n iCIC 72h).",
                // #462: nhĂ¡nh _WH khĂ¡c nguá»“n dá»¯ liá»‡u, KHĂ”NG khĂ¡c luáº­t.
                fullHistory = fullHistory == true,
                // â ï¸ #467 THU Háº¸P PHáº M VI CĂ‚U NĂ€Y: Ä‘Ăºng cho **hĂ m nĂ y**, KHĂ”NG pháº£i luáº­t chung cho má»i `_WH`
                //   (quĂ©t 91 cáº·p: 64 giá»‘ng há»‡t, 27 cáº§n soi â‡’ `1/3 cĂ³ thá»ƒ khĂ¡c luáº­t).
                whVariantIsSameLogic = true,
                whVariantNote = "Ser_CustomerCare_GetNew_WH khĂ¡c báº£n Main ÄĂNG BA thá»©: cháº¡y trĂªn _dbWH, dĂ¹ng "
                    + "--//[mylock] thay with(nolock), vĂ  bá» tiá»n tá»‘ chĂ©o-DB cho Ser_CustomerCareDOB/ser_mst_model. "
                    + "Bá»™ lá»c vĂ  phĂ©p ná»‘i giá»‘ng há»‡t â€” MiniHTC má»™t CSDL nĂªn cá» nĂ y chá»‰ ghi nháº­n Ă½ Ä‘á»‹nh ngÆ°á»i dĂ¹ng.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #1545 `Ser_CustomerCare_GetNew_All` (LIVE, `BizCarSv.Customer.cs:15771`, WS `HTCWSCarSv/WSCarSv.asmx.cs:8523`) =====
        // WebMethod LIVE chÆ°a tá»«ng cĂ³ route (grep tĂªn hĂ m = 0 hit). KHĂC `GET /api/customercares/search` á»Ÿ trĂªn (port
        //   `Ser_CustomerCare_GetNew`, twin WinForm): hĂ m nĂ y lá»c theo **TĂM danh sĂ¡ch `|`** vĂ  cĂ³ NHĂNH 24h riĂªng.
        // Nguá»“n: `SELECT cus.*, car.PlateNo/FrameNo/EngineNo/TradeMarkCode, md.ModelName, tt.Status, tt.CusCareID,
        //   c24.Note24 c24Note, tt.ContactDate, ro.CheckInDate/FinishedDate/ROID, 'LS-'+ro.RoNo RONO, ro.ActualDeliveryDate,
        //   c24.ROID RoId24, c24.FyourCSSH24/WFBasicNeeds24/YourCarProblem24/YourRIWN24/YourSatisfyQSv24/YourHopeOfOur24
        //   INTO #tblCustomerCare FROM Ser_CustomerCare tt inner join Ser_Customer cus on tt.CusID=cus.CusID
        //   join ser_car car on tt.carID=car.carID and tt.CusID=car.CusID left join Ser_CustomerCare24h c24 on tt.CusCareID=c24.CusCareID
        //   left join ser_ro ro on c24.Roid=ro.roid left join Ser_MST_Model md on car.modelid=md.modelID`.
        // đŸ”´đŸ”´ HAI `inner join` (Ser_Customer + ser_car ná»‘i HAI cá»™t) â‡’ phiáº¿u CSKH thiáº¿u khĂ¡ch HOáº¶C xe Ä‘Ă£ sang tĂªn chá»§ khĂ¡c
        //   BIáº¾N Máº¤T khá»i káº¿t quáº£ (luáº­t #410). Port GIá»® phiáº¿u vĂ  Ä‘áº¿m sá»‘ bá»‹ nuá»‘t.
        // đŸ”´ Báº¢Y `BuildClause("and", "<col>", <list>, "@p")`: `tt.CusCareID` Â· `tt.DealerCode` Â· `tt.CusID` Â· `cus.CusName` Â·
        //   `car.FrameNo` Â· `car.PlateNo` Â· `tt.Status`. â ï¸ `BuildClause` bá» IM Láº¶NG Ä‘iá»u kiá»‡n khi Ä‘áº§u vĂ o rá»—ng (luáº­t #410).
        // đŸ”´đŸ”´ THAM Sá» CHáº¾T: `zzzzClauseWhereCareTypeConditionList` (`tc.CareType`) Ä‘Æ°á»£c Dá»°NG nhÆ°ng **KHĂ”NG xuáº¥t hiá»‡n** trong
        //   cĂ¢u SQL nĂ o â‡’ bá»™ lá»c CareType KHĂ”NG BAO GIá»œ Ä‘Æ°á»£c Ă¡p (há» #540). `strCareTypeConditionList` chá»‰ cĂ³ tĂ¡c dá»¥ng DUY NHáº¤T
        //   lĂ  báº­t nhĂ¡nh 24h khi báº±ng Ä‘Ăºng chuá»—i `"in 24h"`.
        // đŸ”´ NHĂNH 24h (cĂ¢u thá»© hai): `select tc.* from #tblCustomerCare tc left join ser_ro ro on tc.RoId24=ro.Roid
        //   WHERE tc.Roid24 is not null and ro.roid is not null [and datediff(hour, ro.ActualDeliveryDate, getdate()) <= 24]
        //   and Ro.IsReRepair = '1'` â€” Ä‘iá»u kiá»‡n trĂªn báº£ng LEFT `ro` â‡’ LEFT hoĂ¡ INNER (luáº­t #414).
        // â ï¸ Ba thá»§ tá»¥c sinh phiáº¿u tá»± Ä‘á»™ng (`ProcCusToCareDoB`/`ProcCusToCareManitance`/`ProcCusToCareManitanceByKm`) Ä‘á»u Bá» COMMENT â‡’ port dĂ²ng ACTIVE.
        // đŸ“Œ Mini: `Ser_CustomerCare` â†’ `CustomerCare`; `Ser_CustomerCare24h` â†’ `CustomerCareSurvey` (CareNo=CusCareID);
        //   `Ser_Customer` â†’ `ServiceCustomer`; `ser_car` â†’ `ServiceCar` (TradeMarkCodeâ†’TradeMark, ModelIDâ†’ModelCode);
        //   `Ser_MST_Model` â†’ `ServiceModel`; `ser_ro` â†’ `RepairOrder`. Entity Ä‘á»§ cá»™t â‡’ KHĂ”NG cáº§n Â§12.
        // 3B: thĂ¢n hĂ m md5 KHá»P giá»¯a V20 vĂ  V20.2023.Release (`30ce6e5d`).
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

            // INNER join Ser_Customer + ser_car (ná»‘i HAI cá»™t) â€” Ä‘áº¿m sá»‘ phiáº¿u bá»‹ nuá»‘t (luáº­t #410).
            var beforeJoin = cares.Count;
            var joined = cares.Where(c => c.CusID != null && cusMap.ContainsKey(c.CusID)
                && c.CarID != null && carMap.ContainsKey(c.CarID)
                && carMap[c.CarID].CusID == c.CusID).ToList();
            var droppedByInnerJoin = beforeJoin - joined.Count;

            // Báº£y BuildClause â€” danh sĂ¡ch phĂ¢n tĂ¡ch báº±ng '|'.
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
                    // ro.* (ser_ro) â€” Mini `RepairOrder` khĂ´ng cĂ³ cá»™t `ROID` riĂªng; `RONo` lĂ  khoĂ¡ tá»± nhiĂªn.
                    CheckInDate = ro?.CheckInDate, FinishedDate = ro?.FinishedDate, ROID = ro?.RONo,
                    RONO = ro?.RONo == null ? null : "LS-" + ro.RONo, ActualDeliveryDate = ro?.ActualDeliveryDate,
                    // c24.* (Ser_CustomerCare24h)
                    c24Note = sv?.Note, RoId24 = sv?.RONo,
                    FyourCSSH24 = sv?.FyourCSSH, WFBasicNeeds24 = sv?.WFBasicNeeds, YourCarProblem24 = sv?.YourCarProblem,
                    YourRIWN24 = sv?.YourRIWN, YourSatisfyQSv24 = sv?.YourSatisfyQSv, YourHopeOfOur24 = sv?.YourHopeOfOur,
                };
            }).ToList();

            // NhĂ¡nh 24h: `left join ser_ro ro on tc.RoId24=ro.Roid WHERE tc.Roid24 is not null and ro.roid is not null
            //   [and datediff(hour, ro.ActualDeliveryDate, getdate()) <= 24] and Ro.IsReRepair = '1'`.
            // `tc.RoId24` = `c24.ROID` (mĂ£ lá»‡nh cá»§a phiáº¿u kháº£o sĂ¡t 24h) â€” Mini lÆ°u á»Ÿ `CustomerCareSurvey.RONo`,
            //   tra `RepairOrder` theo `RONo` (Mini khĂ´ng cĂ³ cá»™t `ROID` riĂªng; `RONo` lĂ  khoĂ¡ tá»± nhiĂªn).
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
                onlyLiveConfirmed1545 = "#1545: Ser_CustomerCare_GetNew_All â€” BizCarSv.Customer.cs:15771, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:8523",
                sevenBuildClauseFilters = "tt.CusCareID | tt.DealerCode | tt.CusID | cus.CusName | car.FrameNo | car.PlateNo | tt.Status (BuildClause, danh sach '|')",
                deadCareTypeFilter = "zzzzClauseWhereCareTypeConditionList (tc.CareType) duoc DUNG nhung KHONG xuat hien trong cau SQL nao => bo loc CareType KHONG BAO GIO duoc ap (ho #540); strCareTypeConditionList chi co tac dung bat nhanh 24h khi bang dung chuoi 'in 24h'",
                droppedByInnerJoin,
                innerJoinsDropRows = "nguon inner join Ser_Customer + join ser_car (noi HAI cot tt.carID=car.carID and tt.CusID=car.CusID) => phieu CSKH thieu khach HOAC xe da sang ten chu khac BIEN MAT (luat #410)",
                branch24hLeftJoinBecomesInner = "nhanh 24h: left join ser_ro ro nhung WHERE co ro.roid is not null + Ro.IsReRepair='1' => LEFT hoa INNER (luat #414)",
                autoGenerateProcsCommentedOut = true,
                twoTreesMatch = "3B: than ham Ser_CustomerCare_GetNew_All md5 KHOP giua V20 va V20.2023.Release (30ce6e5d)" });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #856 PARITY: CSKH THÆ¯á»œNG â€” **Cáº¢ BA HĂ€M GHI CRUD Äá»€U CHáº¾T**, LUá»’NG GHI THáº¬T Náº°M CHá»– KHĂC =====
        // Mini Ä‘Ă£ cĂ³ `/api/customercares` (+ `/contact`, `/close`, `/survey`) â‡’ **vĂ²ng parity, KHĂ”NG tÄƒng bá»™ Ä‘áº¿m mĂ n**.
        //   `Customer.cs:10525 Ser_CustomerCare_Create` md5 `91f7284c` (193 dĂ²ng)
        //   `:10718 Ser_CustomerCare_Update` md5 `9d6ceefd` (200) Â· `:10918 Ser_Customer_**Care**_Delete` md5 `d70068e8` (130)
        //   **3B**: cáº£ ba **KHá»P** mĂ¡y 150.
        //
        // đŸ”´đŸ”´đŸ”´ **BA HĂ€M GHI NĂ€Y KHĂ”NG Vá» Bá»ŒC NĂ€O Gá»ŒI â€” CHĂNG CHáº¾T**
        //   Grep toĂ n cĂ¢y (bá» `Web References`, bá» dĂ²ng comment) cho má»—i tĂªn:
        //     `Ser_CustomerCare_Create`  â†’ chá»‰ **thĂ¢n hĂ m** + háº±ng `Error.CarSv.cs:456`
        //     `Ser_CustomerCare_Update`  â†’ chá»‰ **thĂ¢n hĂ m** + háº±ng `:457`
        //     `Ser_Customer_Care_Delete` â†’ chá»‰ **thĂ¢n hĂ m** + háº±ng `:458`
        //   Äá»‘i chá»©ng (cĂ¹ng phĂ©p grep, cĂ¹ng file): `Ser_CustomerCareDOB_Create` vĂ  `Ser_CustomerCare_GetNew` **cĂ³ Ä‘á»§**
        //     `[WebMethod]` á»Ÿ `HTCWSCarSv/WSCarSv.asmx.cs` + `.20210208` + `.20210412` + `TERP.WSCarSv`, **vĂ ** mĂ n
        //     WinForm gá»i (`Views/Customer/FrmCSCCustomerCareDOB.cs`, `FrmCustomerCare.cs`) â‡’ **Sá»NG**.
        //   â‡’ Váº­y phĂ©p grep cá»§a tĂ´i **cĂ³ báº¯t Ä‘Æ°á»£c** lá»i gá»i khi chĂºng tá»“n táº¡i â‡’ káº¿t luáº­n "cháº¿t" **khĂ´ng pháº£i Ă¢m tĂ­nh giáº£**.
        //   **MĂ¡y 150 cÅ©ng Ä‘áº¿m 0 vá» bá»c** cho `Ser_CustomerCare_Create`.
        //   đŸ”´ **Háº±ng lá»—i váº«n Ä‘Æ°á»£c khai bĂ¡o Ä‘á»§ ba** (`Error.CarSv.cs:456/457/458`) â‡’ dáº¥u váº¿t duy nháº¥t cĂ²n láº¡i;
        //     ai grep theo **háº±ng** sáº½ tÆ°á»Ÿng ba hĂ m cĂ²n sá»‘ng.
        //
        // đŸ”´đŸ”´ **Váº¬Y Báº¢N GHI CSKH ÄÆ¯á»¢C SINH RA á» ÄĂ‚U?** â€” grep má»i chá»— ghi báº£ng `Ser_CustomerCare`:
        //   `Customer.cs:11840` (`Ser_CustomerCareStatusUpdate**xxx**` â€” báº£n **cháº¿t**) Â· `:11887` (`â€¦StatusUpdate` â€” **Sá»NG**)
        //   Â· `:11961` Â· `:15187` (`Ser_CustomerCareMaintance`) Â· `Service01.cs:7497/8222/10924/11046`
        //   Â· `ZTemp.cs:11102/11263/13038/14037`
        //   â‡’ **KhĂ´ng má»™t chá»— nĂ o** trong sá»‘ Ä‘Ă³ lĂ  `Ser_CustomerCare_Create`. Báº£n ghi CSKH Ä‘Æ°á»£c **sinh tá»± Ä‘á»™ng** tá»«
        //     luá»“ng Ä‘Ă³ng phiáº¿u sá»­a chá»¯a (`Service01.cs`, `ZTemp.cs`) vĂ  tá»« `Ser_CustomerCareMaintance`, **khĂ´ng pháº£i**
        //     do ngÆ°á»i dĂ¹ng táº¡o tay qua WS.
        //   â‡’ **GAP cáº§n biáº¿t cho MiniHTC**: `POST /api/customercares` cá»§a Mini lĂ  **táº¡o tay** â€” nguá»“n **khĂ´ng cĂ³** Ä‘Æ°á»ng
        //     tÆ°Æ¡ng á»©ng Ä‘ang sá»‘ng. KhĂ´ng gá»¡ endpoint (nĂ³ váº«n há»¯u Ă­ch Ä‘á»ƒ náº¡p dá»¯ liá»‡u), nhÆ°ng **khĂ´ng Ä‘Æ°á»£c coi nĂ³ lĂ **
        //     **báº£n port 1:1** cá»§a `Ser_CustomerCare_Create`.
        //
        // đŸ”´đŸ”´đŸ”´ **`Ser_CustomerCareStatusUpdate` â€” THAM Sá» `dbAction` CHá»ˆ ÄIá»€U KHIá»‚N Váº¾ Äá»ŒC, Váº¾ GHI HARDCODE**
        //   Chá»¯ kĂ½: `public void Ser_CustomerCareStatusUpdate(**TDAL.IEzDAL dbAction**, string strCusCareID, â€¦)`
        //   Äá»c : `GetTableContents(**dbAction**, "Ser_CustomerCare", "top 1 *", "", "CusCareID","=",strCusCareID)`
        //   Ghi  : `**_dbMain**.SaveData(â€¦)` Â· `**_dbWH**.SaveData(â€¦)` Â· `if (!bIsWSMain) **_dbDealer**.SaveData(â€¦)`
        //   Cáº£ **bá»‘n** lá»i gá»i (`Customer.cs:14208 / 14427 / 15305 / 16204`) Ä‘á»u truyá»n `_dbDealer`.
        //   â‡’ NgÆ°á»i gá»i **tÆ°á»Ÿng** mĂ¬nh chá»n Ä‘Æ°á»£c CSDL, thá»±c ra chá»‰ Ä‘á»•i **chá»— Ä‘á»c**; váº¿ ghi **luĂ´n lĂ  cáº£ ba**.
        //   â‡’ ÄĂ¢y lĂ  **ca thá»© TÆ¯** cá»§a há» "guard/Ä‘á»c háº¹p hÆ¡n pháº¡m vi ghi" (#851, #854, #855, Ä‘Ă¢y) â€” vĂ  lĂ  ca **máº¡nh nháº¥t**:
        //     tham sá»‘ **tá»“n táº¡i** nhÆ°ng **khĂ´ng Ä‘iá»u khiá»ƒn Ä‘Æ°á»£c váº¿ ghi**, nĂªn Ä‘á»c chá»¯ kĂ½ sáº½ hiá»ƒu sai hoĂ n toĂ n.
        //   âª KhĂ¡c ba ca kia á»Ÿ má»™t Ä‘iá»ƒm **tá»‘t**: hĂ m nĂ y **CĂ“** kiá»ƒm `if (dtCustomerCare != null && Rows.Count > 0)`
        //     trÆ°á»›c khi Ä‘á»c `Rows[0]` â‡’ khĂ´ng thuá»™c nhĂ³m 44 site tráº§n trá»¥i cá»§a #814.
        //
        // đŸ”´ **MĂŒN Äá»NH Dáº NG â€” `else` KHĂ”NG NGOáº¶C, BA CĂ‚U Lá»†NH TRĂN Má»˜T DĂ’NG** (luáº­t #411):
        //     `else dtCustomerCare.Rows[0]["ContactDate"] = DBNull.Value;alColumnEffective.Add("ContactDate");`
        //   `else` khĂ´ng cĂ³ `{}` nĂªn **chá»‰ Äƒn cĂ¢u lá»‡nh Ä‘áº§u**; `Add("ContactDate")` lĂ  cĂ¢u **riĂªng biá»‡t**, cháº¡y á»Ÿ **cáº£ hai**
        //   nhĂ¡nh â€” **Ä‘Ăºng Ă½ Ä‘á»‹nh, nhÆ°ng Ä‘Ăºng má»™t cĂ¡ch tĂ¬nh cá»**. ThĂªm báº¥t ká»³ dĂ²ng nĂ o vĂ o nhĂ¡nh `else`, hoáº·c
        //   auto-format tĂ¡ch dĂ²ng, lĂ  hĂ nh vi **Ä‘á»•i ngay**. Báº£n cháº¿t `â€¦Updatexxx` cĂ³ **y há»‡t** lá»—i Ä‘á»‹nh dáº¡ng nĂ y.
        // âª LĂ½ do clone ra báº£n `xxx`: báº£n cháº¿t Ä‘á»c `_dbMain`, báº£n sá»‘ng Ä‘á»c `dbAction` â‡’ clone **chá»‰ sá»­a váº¿ Ä‘á»c**,
        //   váº¿ ghi giá»¯ nguyĂªn hardcode â‡’ **sá»­a Ä‘Æ°á»£c ná»­a váº¥n Ä‘á»**.
        // đŸ“Œ Mini: thĂªm endpoint tra cá»©u Ä‘á»ƒ khĂ´ng ai nháº§m `POST /api/customercares` lĂ  port cá»§a hĂ m Ä‘Ă£ cháº¿t.
        app.MapGet("/api/_meta/customercare-write-paths", () => Results.Ok(new
        {
            deadWriteFunctions = new[]
            {
                "Ser_CustomerCare_Create (Customer.cs:10525, md5 91f7284c) â€” chi than ham + hang Error.CarSv.cs:456",
                "Ser_CustomerCare_Update (Customer.cs:10718, md5 9d6ceefd) â€” chi than ham + hang :457",
                "Ser_Customer_Care_Delete (Customer.cs:10918, md5 d70068e8) â€” chi than ham + hang :458",
            },
            controlGroupProvesGrepWorks = "doi chung cung phep grep cung file: Ser_CustomerCareDOB_Create va Ser_CustomerCare_GetNew CO DU WebMethod o HTCWSCarSv/WSCarSv.asmx.cs + .20210208 + .20210412 + TERP.WSCarSv, VA man WinForm goi (Views/Customer/FrmCSCCustomerCareDOB.cs, FrmCustomerCare.cs) => SONG. Vay phep grep CO bat duoc loi goi khi chung ton tai => ket luan chet KHONG phai am tinh gia. May 150 cung dem 0 vo boc cho Ser_CustomerCare_Create",
            errorConstantsStillDeclared = "hang loi van duoc khai bao du ba (Error.CarSv.cs:456/457/458) => dau vet duy nhat con lai; ai grep theo HANG se tuong ba ham con song",
            realWritePaths = new[]
            {
                "Customer.cs:11840 â€” Ser_CustomerCareStatusUpdatexxx (ban CHET)",
                "Customer.cs:11887 â€” Ser_CustomerCareStatusUpdate (SONG, 4 loi goi)",
                "Customer.cs:11961, :15187 â€” Ser_CustomerCareMaintance",
                "Service01.cs:7497, :8222, :10924, :11046 â€” luong dong phieu sua chua",
                "ZTemp.cs:11102, :11263, :13038, :14037 â€” luong dong phieu sua chua (ban ZTemp)",
            },
            conclusionOnRecordOrigin = "KHONG mot cho nao trong so do la Ser_CustomerCare_Create => ban ghi CSKH duoc SINH TU DONG tu luong dong phieu sua chua (Service01.cs, ZTemp.cs) va tu Ser_CustomerCareMaintance, KHONG phai do nguoi dung tao tay qua WS",
            miniGap = "GAP can biet cho MiniHTC: POST /api/customercares cua Mini la TAO TAY â€” nguon KHONG co duong tuong ung dang song. Khong go endpoint (van huu ich de nap du lieu) nhung KHONG duoc coi no la ban port 1:1 cua Ser_CustomerCare_Create",
            dbActionParamOnlyControlsRead = "#856: Ser_CustomerCareStatusUpdate co chu ky nhan TDAL.IEzDAL dbAction; DOC thi GetTableContents(dbAction, Ser_CustomerCare, top 1 *, rong, CusCareID, =, strCusCareID) nhung GHI thi _dbMain.SaveData + _dbWH.SaveData + if (!bIsWSMain) _dbDealer.SaveData â€” HARDCODE. Ca BON loi goi (Customer.cs:14208/14427/15305/16204) deu truyen _dbDealer => nguoi goi TUONG minh chon duoc CSDL, thuc ra chi doi CHO DOC; ve ghi LUON la ca ba. Ca thu TU cua ho guard/doc hep hon pham vi ghi (#851, #854, #855, day) va la ca MANH NHAT: tham so TON TAI nhung KHONG dieu khien duoc ve ghi nen doc chu ky se hieu sai hoan toan",
            positiveRowsCountChecked = "AM TINH: khac ba ca kia o mot diem TOT â€” ham nay CO kiem if (dtCustomerCare != null && dtCustomerCare.Rows.Count > 0) truoc khi doc Rows[0] => khong thuoc nhom 44 site tran trui cua #814",
            formattingLandmineElseWithoutBraces = "MIN DINH DANG (luat #411): else dtCustomerCare.Rows[0][ContactDate] = DBNull.Value;alColumnEffective.Add(ContactDate); â€” else KHONG co ngoac nen CHI an cau lenh dau; Add(ContactDate) la cau RIENG BIET, chay o CA HAI nhanh => DUNG Y DINH NHUNG DUNG MOT CACH TINH CO. Them bat ky dong nao vao nhanh else, hoac auto-format tach dong, la hanh vi DOI NGAY. Ban chet ...Updatexxx co Y HET loi dinh dang nay",
            whyTheXxxCloneExists = "AM TINH: ban chet doc _dbMain, ban song doc dbAction => clone CHI SUA VE DOC, ve ghi giu nguyen hardcode => sua duoc nua van de",
            twoMachinesVerified856 = "md5 chuan hoa KHOP may 150: _Create 91f7284c, _Update 9d6ceefd, _Care_Delete d70068e8, StatusUpdate 3739ee2f",
        })).RequireAuthorization();

        app.MapPost("/api/customercares", async (CustomerCareDto dto, AppDbContext db, ITenantContext t) =>
        {
            // #220: mĂ£ nguá»“n viáº¿t thÆ°á»ng â‡’ chuáº©n hoĂ¡ vá» LOWER, khĂ´ng pháº£i UPPER.
            var type = string.IsNullOrWhiteSpace(dto.CareType) ? "24h" : dto.CareType.Trim().ToLowerInvariant();
            if (!_careTypes.Contains(type)) return Results.BadRequest(new { error = "CareType = 24h|72h|dob|man" });
            if (string.IsNullOrWhiteSpace(dto.PlateNo) && string.IsNullOrWhiteSpace(dto.CusPhone))
                return Results.BadRequest(new { error = "Cáº§n biá»ƒn sá»‘ hoáº·c SÄT khĂ¡ch." });
            var no = "CC" + DateTime.Now.ToString("yyMMddHHmmss");
            var c = new CustomerCare
            {
                OrgId = t.OrgId, CareNo = no, CareType = type, RONo = dto.RONo, PlateNo = dto.PlateNo?.Trim().ToUpperInvariant(),
                CusName = dto.CusName, CusPhone = dto.CusPhone, ContactDate = dto.ContactDate,
                CusID = dto.CusID?.Trim(), CarID = dto.CarID?.Trim(),   // #457 Â§12
                Status = "PEND"   // mĂ£ nguá»“n SerCareStatus.Pending
            };
            db.CustomerCares.Add(c); await db.SaveChangesAsync();
            return Results.Ok(new { c.CareNo, c.CareType, status = c.Status });
        }).RequireAuthorization();


        // ===== đŸ”´ #210 LIĂN Há»† KHĂCH â€” `Ser_CustomerCare_Update` (BizCarSv.Customer.cs:11958) =====
        // Nguá»“n: há»‡ **TCMotor DMSCarSv**, báº£n `V20.2023.Release.V2` (laptop) â‰¡ `V20.2023.Release` (mĂ¡y 150) â€”
        //   md5 `44c7c87b`, 22241 dĂ²ng, GIá»NG Há»†T, chá»‰ khĂ¡c TĂN THÆ¯ Má»¤C. (`V20` lĂ  báº£n cÅ© 18081 dĂ²ng.)
        //
        // đŸ”´ Nguá»“n KHĂ”NG ghi `Status` trong lá»‡nh sá»­a: tráº¡ng thĂ¡i lĂ  **tá»• há»£p hai cá»** `IsCall` + `IsFeedback`,
        //   khá»›p Ä‘Ăºng taxonomy `TConst.SerCareStatus` (Const.Main.cs:357):
        //     PEND  = chÆ°a liĂªn há»‡            (IsCall != "1")
        //     CINFB = Ä‘Ă£ liĂªn há»‡, CHÆ¯A pháº£n há»“i (IsCall = "1", IsFeedback != "1")
        //     CIFB  = Ä‘Ă£ liĂªn há»‡, ÄĂƒ pháº£n há»“i   (IsCall = "1", IsFeedback  = "1")
        //     REJ   = khĂ´ng cáº§n liĂªn há»‡, bá» qua
        //   Tá»« vá»±ng `Pending/Contacted/Closed` cá»§a port cÅ© KHĂ”NG cĂ³ á»Ÿ nguá»“n â‡’ Ä‘Ă£ Ä‘á»•i + migration.
        //
        // âœ… #1029-audit: "Ná»¢" cÅ© á»Ÿ Ä‘Ă¢y Ä‘Ă£ lá»—i thá»i â€” bá»™ kháº£o sĂ¡t 72h (`Survey1..28`, `FyourCSSH`, `WFBasicNeeds`,
        //   `YourCarProblem`, `YourRIWN`, `YourSatisfyQSv`, `YourHopeOfOur`) ÄĂƒ port Ä‘á»§ á»Ÿ #211 (endpoint
        //   `/api/customercares/72h/survey`, dĂ²ng ~61485+), ká»ƒ cáº£ side-effect Ä‘á»“ng bá»™ `care.Status`/`ContactDate`
        //   cá»§a `Ser_CustomerCareStatusUpdate_New20180622` (dĂ²ng `care.Status = newStatus;` á»Ÿ endpoint Ä‘Ă³).
        app.MapPost("/api/customercares/{no}/contact", async (string no, CareContactDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.CustomerCares.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareNo == no);
            if (c is null) return Results.NotFound(new { no });
            if (c.Status == "REJ") return Results.BadRequest(new { error = "Phiáº¿u Ä‘Ă£ Ä‘Ă¡nh dáº¥u KHĂ”NG cáº§n liĂªn há»‡ (REJ)." });

            var now = DateTime.Now;
            c.IsCall = "1";                                     // Ä‘Ă£ gá»i
            c.CusFeedback = dto.Result;                         // nguá»“n ghi ná»™i dung pháº£n há»“i vĂ o `CusFeedback`
            c.Result = dto.Result;                              // giá»¯ cá»™t cÅ© cá»§a port cho tÆ°Æ¡ng thĂ­ch
            c.IsFeedback = string.IsNullOrWhiteSpace(dto.Result) ? c.IsFeedback : "1";
            // Tráº¡ng thĂ¡i = tá»• há»£p hai cá», Ä‘Ăºng SerCareStatus.
            c.Status = c.IsFeedback == "1" ? "CIFB" : "CINFB";
            c.ContactedAt = now;

            await db.SaveChangesAsync();
            return Results.Ok(new { c.CareNo, status = c.Status, c.IsCall, c.IsFeedback, c.CusFeedback, c.ContactedAt });
        }).RequireAuthorization();


        // đŸ”´ #210: nguá»“n KHĂ”NG cĂ³ bÆ°á»›c "Ä‘Ă³ng phiáº¿u". MĂ£ cuá»‘i cá»§a `SerCareStatus` lĂ  **REJ = "khĂ´ng cáº§n liĂªn há»‡,
        //   bá» qua"** â€” nguá»“n ghi nĂ³ á»Ÿ `Ser_CustomerCareStatusUpdate` (13199) vĂ  loáº¡i khá»i danh sĂ¡ch cáº§n gá»i
        //   (`and t.Status not in ('REJ')`, dĂ²ng 10545). ÄĂ¢y lĂ  **bá» qua**, khĂ´ng pháº£i "káº¿t thĂºc sau khi Ä‘Ă£ liĂªn há»‡",
        //   nĂªn guard cÅ© (chá»‰ Ä‘Ă³ng phiáº¿u ÄĂƒ liĂªn há»‡) lĂ  ngÆ°á»£c nghÄ©a: REJ Ä‘áº·t Ä‘Æ°á»£c tá»« phiáº¿u CHÆ¯A gá»i.
        //   Giá»¯ Ä‘Æ°á»ng dáº«n `/close` cho client cÅ© (nhÆ° #203/#204), Ä‘á»•i ngá»¯ nghÄ©a bĂªn dÆ°á»›i cho Ä‘Ăºng nguá»“n.
        app.MapPost("/api/customercares/{no}/close", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.CustomerCares.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareNo == no);
            if (c is null) return Results.NotFound(new { no });
            if (c.Status == "REJ") return Results.BadRequest(new { error = "Phiáº¿u Ä‘Ă£ á»Ÿ tráº¡ng thĂ¡i REJ." });
            c.Status = "REJ";                                   // TConst.SerCareStatus.Reject
            await db.SaveChangesAsync();
            return Results.Ok(new { c.CareNo, status = c.Status, note = "REJ = khĂ´ng cáº§n liĂªn há»‡ (Ä‘Ăºng nguá»“n), khĂ´ng pháº£i 'Ä‘Ă£ Ä‘Ă³ng sau khi liĂªn há»‡'." });
        }).RequireAuthorization();


        app.MapGet("/api/customercarebirthdays", async (
            AppDbContext db, ITenantContext t, string? cusId, string? dealer, string? status, DateTime? from, DateTime? to) =>
        {
            var q = db.CustomerCareBirthdays.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(cusId)) q = q.Where(x => x.CusId == cusId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
            // Nguá»“n chá»‰ láº¥y dĂ²ng CĂ“ ngĂ y sinh nháº­t (`AND t.DateBth is not null`).
            q = q.Where(x => x.DateBth != null);
            if (from.HasValue) q = q.Where(x => x.DateBth >= from);
            if (to.HasValue) q = q.Where(x => x.DateBth <= to);

            var rows = await q.OrderBy(x => x.DateBth).Take(1000).AsNoTracking().ToListAsync();
            var items = rows.Select(x => new
            {
                x.CareBthId, x.CusId, x.DealerCode, x.CarId, x.DateBth, x.Status,
                statusText = birthdayCareStatusTexts.TryGetValue(x.Status, out var text) ? text : x.Status,
                x.ContactDate, x.Remark, x.CreatedDate,
                x.CreatedBy, x.LogLuDateTime, x.LogLUBy,   // #217 Â§12
                x.UpdatedAt, x.UpdatedBy   // #1354 Â§12
            }).ToList();
            // Nguá»“n tráº£ báº£ng tĂ³m táº¯t ("â€¦_Sumary") BĂN Cáº NH danh sĂ¡ch chi tiáº¿t â‡’ tráº£ cáº£ hai.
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
            if (cusId.Length == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n khĂ¡ch hĂ ng." });
            var status = (dto.Status ?? "0").Trim();
            if (!birthdayCareStatusTexts.ContainsKey(status))
                return Results.BadRequest(new { error = "Tráº¡ng thĂ¡i chá»‰ cĂ³ thá»ƒ lĂ  0 (chÆ°a liĂªn há»‡), 1 (Ä‘Ă£ liĂªn há»‡) hoáº·c 2 (khĂ´ng liĂªn há»‡)." });

            var actor = user.Identity?.Name;
            var now = DateTime.Now;

            var careBthId = (dto.CareBthId ?? "").Trim();
            CustomerCareBirthday? row;
            if (careBthId.Length > 0)
            {
                row = await db.CustomerCareBirthdays.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareBthId == careBthId);
                if (row is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y phiáº¿u '{careBthId}'." });
            }
            else
            {
                careBthId = "CBT" + now.ToString("yyMMddHHmmssfff");
                // #354: `CreatedBy` náº±m trong danh sĂ¡ch cá»™t nguá»“n chĂ©p sang WH nhÆ°ng port cÅ© bá» trá»‘ng.
                row = new CustomerCareBirthday { OrgId = t.OrgId, CareBthId = careBthId, CreatedDate = now, CreatedBy = actor };
                db.CustomerCareBirthdays.Add(row);
            }

            row.CusId = cusId;
            row.DealerCode = dto.DealerCode;
            row.CarId = dto.CarId;
            row.Status = status;
            // Ghi chĂº / ngĂ y liĂªn há»‡ Ä‘á»ƒ TRá»NG thĂ¬ nguá»“n set NULL (xoĂ¡ giĂ¡ trá»‹ cÅ©), khĂ´ng giá»¯ nguyĂªn.
            row.Remark = string.IsNullOrWhiteSpace(dto.Remark) ? null : dto.Remark;
            row.ContactDate = dto.ContactDate;
            row.DateBth = dto.DateBth.HasValue ? NormalizeBirthdayToCurrentYear(dto.DateBth.Value) : null;
            row.UpdatedAt = now;
            row.UpdatedBy = actor;

            // ===== đŸ”´ #354 ÄĂ“NG Dáº¤U `LogLu*` â€” cá»™t NGUá»’N tháº­t sá»± mang, port cÅ© chá»‰ cĂ³ `UpdatedAt/By` riĂªng =====
            // Nguá»“n `Ser_CustomerCareBth_Update` (`BizCarSv.Customer.cs:14982`) chĂ©p Mainâ†’WH báº±ng **SQL INSERT
            //   THUáº¦N** â€” dáº¡ng ghi **thá»© NÄ‚M**, ngoĂ i bá»‘n dáº¡ng Ä‘Ă£ ghi á»Ÿ #314:
            //   `insert into Ser_CustomerCareBth (CareBthId, CreatedDate, ContactDate, Status, Remark,`
            //   `LogLuDateTime, LogLUBy, DealerCode, CusID, DateBth, CreatedBy) VALUES (@â€¦)`
            //   â‡’ mĂ¡y quĂ©t Ä‘áº¿m theo `["X"] =` **khĂ´ng tháº¥y** â‡’ suĂ½t káº¿t luáº­n nháº§m lĂ  cá»™t port tá»± Ä‘áº·t.
            // â ï¸ CHĂNH Táº¢ Cá»¦A NGUá»’N KHĂ”NG NHáº¤T QUĂN ngay trong **má»™t cĂ¢u lá»‡nh**: `LogL**u**DateTime` (chá»¯ u
            //   thÆ°á»ng) Ä‘á»©ng cáº¡nh `LogL**U**By` (chá»¯ U hoa). Entity giá»¯ nguyĂªn cĂ¡ch viáº¿t cá»§a nguá»“n â€” Ä‘á»«ng
            //   "sá»­a cho Ä‘áº¹p", vĂ¬ tĂªn cá»™t pháº£i khá»›p lÆ°á»£c Ä‘á»“.
            // â ï¸ `UpdatedAt`/`UpdatedBy` lĂ  quy Æ°á»›c RIĂNG cá»§a MiniHTC, KHĂ”NG thay Ä‘Æ°á»£c `LogLu*`: báº£n ghi chĂ©p
            //   sang kho dá»¯ liá»‡u (WH) Ä‘á»c Ä‘Ăºng hai cá»™t `LogLu*` nĂ y.
            row.LogLuDateTime = now;
            row.LogLUBy = actor;

            await db.SaveChangesAsync();
            return Results.Ok(new { row.CareBthId, row.CusId, row.DealerCode, row.CarId, row.DateBth, row.Status, statusText = birthdayCareStatusTexts[status],
                row.CreatedBy, row.LogLuDateTime, row.LogLUBy });   // #354 Â§12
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
                // ===== đŸ”´đŸ”´đŸ”´ #841 (TRáº¢ Ná»¢ #825) Cáº¢ BA HĂ€M CRUD Äá»€U CĂ“ `#region // Check` **Rá»–NG** =====
                allThreeHaveEmptyCheckRegion = "#841: ap #403, trich TRON danh sach region cua ca ba ham â€” Ser_CustomerCareBth_Delete (Customer.cs:14732-14859 md5 3f9be3aa), _Create (:14860-14981 md5 e4fe33cd), _Update (:14982-15114 md5 d4f5b59d): ca ba deu co #region // Check roi #endregion NGAY DONG KE TIEP => REGION RONG HOAN TOAN. Raise=0, this.Check*=0, my*_Check*=0 tren ca ba. Day la dang (d) cua #728, va la lan dau gap BA HAM LIEN TIEP trong CUNG MOT CUM deu bo trong",
                createRegionNamesLie = "#841: trong _Create, #region // Save data co than dung hai dong â€” ArrayList alColumnEffective = new ArrayList(); alColumnEffective.Clear(); â€” roi #endregion => KHOI SAVE DATA KHONG LUU GI. Viec ghi that nam o #region // Process save detail goi this.ProcessSaveCareBth(ds_careBth, strPartnerUserCode). Va #region // Process delete detail thi RONG",
                noDetailTableExists = "#841: grep toan tang chi co DUNG MOT bang ten Ser_CustomerCareBth â€” KHONG co bang chi tiet nao => cac region Process save detail / Process delete detail la TEN CHEP TU KHUON KHAC (cum CRUD co bang con). Nghia la region ten -detail- that ra luu ban ghi CHINH",
                createWritesThreeDbsDeleteOnlyOne = "#841 BAT DOI XUNG NANG: ProcessSaveCareBth (Customer.cs:15115-15248) ghi BA CSDL â€” _dbMain.SaveData(Ser_CustomerCareBth) roi ExecQuery insert vao _dbWH VA _dbDealer. Nhung Ser_CustomerCareBth_Delete chi chay delete from Ser_CustomerCareBth tren _dbMain.ExecQuery => BAN GHI CSKH SINH NHAT DA XOA VAN CON o WH va Dealer. Cung khuon #819 (SerEngineerUpdate/Delete bo nhanh dealer) nhung NANG HON: bo HAI nhanh",
                deleteHasNoExistenceCheck = "#841: _Delete khong kiem ton tai truoc khi xoa => xoa CareBthId khong co that van bao THANH CONG (delete khop 0 dong) â€” cung ho #824 (SerInsuranceDelete)",
                createReturnsEmptyDataSet = "#841: _Create ket thuc bang DataSet dsGetData = new DataSet(); MoveDataTable(...) => TRA VE RONG, nguoi goi khong nhan lai ban ghi vua tao (ho #751 SerGetToCCare)",
                thirdStatusVocabulary = "#841: luong sinh nhat dung 0=Chua lien he / 1=Da lien he / 2=Khong lien he; luong CSKH sau dich vu dung PEND/CINFB/CIFB/REJ; va #837 (SerCampaign_ListCustomerGet) dung 1=Da lien he / 2=Chua lien he â€” BA bang ma trang thai KHAC NHAU cho cung mot khai niem da-lien-he-chua, trong do hai bang dung CUNG ky tu 1 va 2 voi Y NGHIA NGUOC NHAU",
                twoMachinesVerified841 = "#841 BUOC 3B: md5 chuan hoa Ser_CustomerCareBth_Delete tren may 150 = 3f9be3aa KHOP laptop",
            });
        }).RequireAuthorization();


        app.MapGet("/api/customercares/{no}/survey", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var care = await db.CustomerCares.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareNo == no);
            if (care is null) return Results.NotFound(new { no });
            var survey = await db.CustomerCareSurveys.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareNo == no);
            // #211 Â§12: tráº£ vá» nguyĂªn báº£n kháº£o sĂ¡t (Ä‘Ă£ gá»“m 33 cá»™t má»›i) thay vĂ¬ chiáº¿u tay tá»«ng cá»™t.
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


        // LÆ°u kháº£o sĂ¡t + chá»‘t tráº¡ng thĂ¡i liĂªn há»‡ (3 nĂºt cá»§a form gá»™p vá» 1 endpoint, phĂ¢n biá»‡t báº±ng Status).
        app.MapPost("/api/customercares/{no}/survey", async (
            string no, CareSurveyDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var care = await db.CustomerCares.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareNo == no);
            if (care is null) return Results.NotFound(new { no });

            // Chá»‰ 3 káº¿t quáº£ mĂ  form cho báº¥m; PEND lĂ  tráº¡ng thĂ¡i khá»Ÿi táº¡o, khĂ´ng pháº£i káº¿t quáº£ kháº£o sĂ¡t.
            var newStatus = (dto.Status ?? "").Trim().ToUpperInvariant();
            if (newStatus is not ("CINFB" or "CIFB" or "REJ"))
                return Results.BadRequest(new { error = "Status = CINFB (Ä‘Ă£ liĂªn há»‡, chÆ°a pháº£n há»“i) | CIFB (Ä‘Ă£ liĂªn há»‡, Ä‘Ă£ pháº£n há»“i) | REJ (khĂ´ng liĂªn há»‡)" });

            // Form vĂ´ hiá»‡u hoĂ¡ Ä‘Ăºng cĂ¡i nĂºt á»©ng vá»›i tráº¡ng thĂ¡i hiá»‡n táº¡i â‡’ khĂ´ng thá»ƒ chá»‘t láº¡i y nguyĂªn tráº¡ng thĂ¡i cÅ©.
            if (string.Equals(care.Status, newStatus, StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = $"Phiáº¿u Ä‘Ă£ á»Ÿ tráº¡ng thĂ¡i '{careSurveyStatusTexts[newStatus]}'." });

            // ===== đŸ”´ #225 GUARD NGĂ€Y LIĂN Há»† â€” báº¥t Ä‘á»‘i xá»©ng theo nhĂ¡nh =====
            // Nguá»“n: `Views/Customer/FrmCSCCustomerCare72h.cs` (455 dĂ²ng, DMSCarSv) â€” 5 nĂºt:
            //   `btnThoat` Â· `btnContactedIFeedB` Â· `btnContactedINoFB` Â· `btnReject` Â· `btnMakeAppointment`.
            // đŸ”´ Hai handler ÄĂƒ LIĂN Há»† (`btnContactedIFeedB` 284, `btnContactedINoFB` 331) má»Ÿ Ä‘áº§u báº±ng
            //   `if (GetDateEditStringValue(dedContactDate) == "") { â€¦ dedContactDate.Focus(); return; }`
            //   â‡’ **Báº®T BUá»˜C** cĂ³ ngĂ y liĂªn há»‡ má»›i cho lÆ°u.
            //   Handler `btnReject` (377) **KHĂ”NG** cĂ³ guard Ä‘Ă³ â€” tá»« chá»‘i liĂªn há»‡ thĂ¬ khĂ´ng cáº§n ngĂ y.
            //   â‡’ Guard Ă¡p cho CINFB/CIFB, KHĂ”NG Ă¡p cho REJ. Giá»¯ Ä‘Ăºng báº¥t Ä‘á»‘i xá»©ng nĂ y.
            // â ï¸ `btnMakeAppointment` chá»‰ Má» form `FrmQuotationApp` (Ä‘iá»u hÆ°á»›ng), khĂ´ng gá»i service â‡’ khĂ´ng pháº£i
            //   má»™t lá»‡nh ghi, khĂ´ng port thĂ nh endpoint.
            if (newStatus is "CINFB" or "CIFB" && dto.ContactDate is null)
                return Results.BadRequest(new { error = "Pháº£i nháº­p ngĂ y liĂªn há»‡ trÆ°á»›c khi ghi nháº­n Ä‘Ă£ liĂªn há»‡.", field = "ContactDate" });

            // Bá» trá»‘ng Ä‘Æ°á»£c (form cĂ³ thá»ƒ chÆ°a chá»n), nhÆ°ng Ä‘Ă£ nháº­p thĂ¬ pháº£i thuá»™c danh sĂ¡ch Ä‘Ă¡p Ă¡n cá»§a cĂ¢u Ä‘Ă³.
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
                    return Results.BadRequest(new { error = $"ÄĂ¡p Ă¡n cĂ¢u '{questionKey}' khĂ´ng há»£p lá»‡. Cho phĂ©p: {string.Join(", ", allowedAnswers)}" });
            }

            var actor = user.Identity?.Name;
            var now = DateTime.Now;

            // Upsert theo CareNo â€” nguá»“n Ä‘á»c "top 1 * where CusCareID" rá»“i insert hoáº·c update chĂ­nh báº£n ghi Ä‘Ă³.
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
            // Nguá»“n ghi cĂ¹ng má»™t giĂ¡ trá»‹ Ă´ ghi chĂº vĂ o cáº£ Note láº«n YourHopeOfOur (cĂ¢u 6 tá»± luáº­n) â€” giá»¯ nguyĂªn hĂ nh vi.
            survey.Note = dto.Note;
            survey.YourHopeOfOur = dto.Note;
            // ===== #211 bá»™ cĂ¢u há»i tráº¯c nghiá»‡m + há»“ sÆ¡ kháº£o sĂ¡t (Ser_CustomerCare72h) =====
            survey.CusCareType = dto.CusCareType?.Trim() ?? care.CareType;
            survey.OrderID = no;                      // đŸ”´ nguá»“n gĂ¡n OrderID = CusCareID, KHĂ”NG pháº£i mĂ£ Ä‘Æ¡n hĂ ng
            survey.Remark = dto.Remark;
            survey.SurveyGmail = dto.SurveyGmail?.Trim();
            survey.SurveyDateTime = now;              // nguá»“n Ä‘áº·t = thá»i Ä‘iá»ƒm lÆ°u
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

            // Äá»“ng bá»™ tráº¡ng thĂ¡i phiáº¿u CSKH (nguá»“n: Ser_CustomerCareStatusUpdate).
            // NgĂ y liĂªn há»‡ Ä‘á»ƒ trá»‘ng thĂ¬ XOĂ ngĂ y trĂªn phiáº¿u, khĂ´ng giá»¯ ngĂ y cÅ©.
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
        // ===== đŸ”´đŸ”´đŸ”´ #663 PARITY Báº¢N KHO `Ser_CustomerCareMace_Get_WH` (`WH.cs:26394-26603`) =====
        // 3B: laptop `:26394` md5 `ccda2961` **KHá»P** mĂ¡y 150 `:26394`. WS `WSCarSv.asmx.cs:29871` gá»i tháº³ng (khĂ´ng háº­u tá»‘).
        // #490 Ä‘Ă£ port báº£n Main (`Customer.cs:13215`); vĂ²ng nĂ y Ä‘á»‘i chiáº¿u báº£n **kho** vĂ  tĂ¬m ra lá»—i náº±m á»Ÿ **cáº£ hai báº£n**.
        //
        // đŸ”´đŸ”´đŸ”´ **Bá»˜ Lá»ŒC "LOáº I CHÄ‚M SĂ“C" TRá» VĂ€O Má»˜T Cá»˜T KHĂ”NG Tá»’N Táº I**:
        //     `BuildClause("and", "t.**CareType**", **strMaceTypeConditionList**, "@p", ref alParamsCoupleSql)`
        //   `t` = `Ser_CustomerCareMace`. Danh sĂ¡ch cá»™t cá»§a báº£ng nĂ y Ä‘á»c Ä‘Æ°á»£c nguyĂªn váº¹n tá»« khá»‘i `insert into
        //   Ser_CustomerCareMace` (`Customer.cs:14145`, Ä‘Ă£ bá»‹ comment nhÆ°ng váº«n lĂ  danh sĂ¡ch cá»™t Ä‘áº§y Ä‘á»§):
        //     MaceId Â· DealerCode Â· CreatedDate Â· CreatedBy Â· MaceRecomentDate Â· Status Â· ApointDate Â· Remark Â·
        //     CarID Â· CusID Â· **MaceType** Â· ContactDate Â· ROID Â· LogLUDateTime Â· LogLUBy â€” **KHĂ”NG cĂ³ `CareType`**.
        //   đŸ“Œ Äáº¿m **vĂ  phĂ¢n loáº¡i theo vai trĂ²** (theo luáº­t Ä‘Ă£ ghi á»Ÿ #660): `[alias].MaceType` = **12** láº§n, **toĂ n bá»™**
        //     á»Ÿ vá»‹ trĂ­ **SELECT/`case`**; `[alias].CareType` trong há» Mace = **3** láº§n, **toĂ n bá»™** á»Ÿ vá»‹ trĂ­ **`BuildClause`**
        //     (`WH.cs:26530` Â· `Customer.cs:13354` Â· `Customer.cs:13568`) â‡’ **khĂ´ng pháº£i hai cĂ¡ch viáº¿t cĂ¹ng tá»“n táº¡i nhÆ°
        //     `JPD`/`JDP` á»Ÿ #660**: á»Ÿ Ä‘Ă¢y cá»™t Ä‘á»c ra vĂ  cá»™t lá»c vĂ o lĂ  **hai cá»™t khĂ¡c nhau**, vĂ  cá»™t lá»c **khĂ´ng cĂ³ tháº­t**.
        //   â‡’ **BIáº¾N THá»‚ Náº¶NG HÆ N cá»§a "Lá»ŒC SAI Cá»˜T" (#637 Â· #662)**: hai ca trÆ°á»›c lá»c nháº§m sang má»™t cá»™t **cĂ³ tháº­t**
        //     (káº¿t quáº£ sai **Ă¢m tháº§m**); ca nĂ y lá»c vĂ o cá»™t **khĂ´ng tá»“n táº¡i** â‡’ SQL **Ä‘á»•** ngay:
        //     *Invalid column name `CareType`*. NhÆ°ng vĂ¬ `BuildClause` **khĂ´ng sinh gĂ¬** khi giĂ¡ trá»‹ thiáº¿u toĂ¡n tá»­ (#410),
        //     cĂ¢u SQL **chá»‰ há»ng khi ngÆ°á»i dĂ¹ng THá»°C Sá»° lá»c theo loáº¡i chÄƒm sĂ³c** â‡’ **mĂ¬n háº¹n giá»**: má»Ÿ mĂ n thĂ¬ cháº¡y,
        //     báº¥m lá»c thĂ¬ Ä‘á»•. Cáº£ **ba** mĂ n cá»§a há» Mace (kho Â· main Â· háº¹n ngĂ y) Ä‘á»u dĂ­nh.
        // â‡’ Port rĂ ng `maceType` vĂ o **`MaceType`** vĂ  nĂªu cá».
        //
        // âª **Ă‚M TĂNH 1 â€” `join ser_ro ro on t.ROID = ro.ROID` lĂ  INNER, nhÆ°ng KHĂ”NG lĂ m rÆ¡i dĂ²ng**: phiáº¿u nháº¯c Mace
        //   luĂ´n **sinh ra tá»« má»™t lá»‡nh sá»­a chá»¯a** â€” bá»™ sinh (`ZTemp.cs:1466-1502`) Ä‘á»c phiáº¿u báº±ng
        //   `GetTableContents(â€¦, "ROID", "=", strROID, "DealerCode", "=", strDealerCode)` rá»“i má»›i ghi `MaceType` â‡’ `ROID`
        //   luĂ´n cĂ³. KhĂ¡c #661 (á»Ÿ Ä‘Ă³ `inner join Ser_Customer` **tháº­t sá»±** lĂ m rÆ¡i phiáº¿u xuáº¥t ná»™i bá»™). Ghi láº¡i Ä‘á»ƒ vĂ²ng sau
        //   khĂ´ng pháº£i Ä‘iá»u tra láº¡i: **khĂ´ng pháº£i má»i `inner join` Ä‘á»u lĂ  lá»—i â€” pháº£i xem NGUá»’N SINH DĂ’NG.**
        // âª **Ă‚M TĂNH 2 â€” ná»‘i `ser_ro` KHĂ”NG kĂ¨m `DealerCode` lĂ  QUY Æ¯á»C NHĂ€, khĂ´ng pháº£i lá»—i riĂªng hĂ m nĂ y**:
        //   Ä‘áº¿m trong `TERP.BizCarSv`, sá»‘ láº§n ná»‘i `ser_ro` cĂ³ kĂ¨m váº¿ `â€¦ .DealerCode = ro.DealerCode` = **0** â‡’ toĂ n há»‡ coi
        //   `ROID` lĂ  **duy nháº¥t toĂ n cá»¥c**. Äá»«ng bĂ¡o "thiáº¿u DealerCode á»Ÿ join" cho tá»«ng hĂ m ná»¯a.
        //
        // đŸ”´ **HAI Báº¢N SINH ÄĂ”I Lá»†CH NHAU á» BA CHá»–** (Ä‘á»c ká»¹ vĂ¬ #490 Ä‘Ă£ port báº£n Main):
        //   (a) khoĂ¡: báº£n kho dĂ¹ng marker nhĂ  `--//[mylock]`, báº£n Main dĂ¹ng `with(nolock)` â€” **Ä‘á»c báº©n** á»Ÿ báº£n Main;
        //   (b) báº£n Main ná»‘i `[@strDBName_CommonCenter].[dbo].ser_mst_model`, báº£n kho ná»‘i tháº³ng `ser_mst_model`
        //       (Ä‘Ăºng cÆ¡ cháº¿ Ä‘Ă£ chá»‘t á»Ÿ #655: tiá»n tá»‘ chá»‰ tá»“n táº¡i á»Ÿ báº£n cháº¡y trĂªn DB Ä‘áº¡i lĂ½);
        //   (c) `drop table #tblCustomerCare` **sá»‘ng** á»Ÿ báº£n Main nhÆ°ng **bá»‹ comment** á»Ÿ báº£n kho (`---- drop table`).
        // đŸ”´ Hai khá»‘i `case` (`MaceTypeText` `1/2/3`, `StatusText` `0/1/2`) **khĂ´ng cĂ³ `else`** â‡’ mĂ£ láº¡ ra **NULL**, khĂ´ng
        //   pháº£i chuá»—i rá»—ng (há» #656 â€” á»Ÿ Ä‘Ă³ tĂ´i Ä‘Ă£ Ä‘áº¿m vĂ  chá»©ng minh chá»‰ 2/8 site thá»±c sá»± há»ng; á»Ÿ Ä‘Ă¢y mĂ£ Ä‘Ă³ng theo háº±ng
        //   `Constants.SerCareMaceStatus` = `0`/`1`/`2` nĂªn **kĂ­n**, chá»‰ `MaceType` lĂ  khĂ´ng cĂ³ lá»›p háº±ng nĂ o canh).
        // đŸ“Œ **CA THá»¨ MÆ¯á»œI Má»˜T cá»§a lá»›p ghi BA DB**: `Ser_CustomerCareMace_Create` ghi `_dbMain` (`Customer.cs:14088`)
        //   â†’ `_dbWH` (`:14105`) â†’ `_dbDealer` (`:14110`) **khĂ´ng transaction chung**. Cá»™ng vĂ o ná»£ Ä‘Ă£ ghi.
        app.MapGet("/api/customercaremaces", async (AppDbContext db, ITenantContext t, string? maceType, string? status,
            string? vin, string? careNo, string? dealerCode, string? cusId, string? cusName, string? plateNo,
            DateTime? recomentFrom, DateTime? recomentTo) =>
        {
            var q = db.CustomerCareMaces.Where(c => c.OrgId == t.OrgId);
            // #663: nguá»“n rĂ ng bá»™ lá»c nĂ y vĂ o `t.CareType` (cá»™t KHĂ”NG cĂ³ trĂªn báº£ng). Port rĂ ng Ä‘Ăºng vĂ o `MaceType`.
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
                // Nguá»“n lá»c `car.PlateNo` qua `inner join Ser_Car car on t.CarId = car.CarId`; Mini ná»‘i xe báº±ng VIN.
                var vins = await db.ServiceCars.Where(x => x.OrgId == t.OrgId && x.PlateNo == plateNo!.Trim())
                    .Select(x => x.FrameNo).ToListAsync();
                q = q.Where(c => c.Vin != null && vins.Contains(c.Vin));
            }
            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new
            { c.CareNo, c.MaceType, c.RONo, c.Vin, c.CusName, c.Status, c.ContactDate, c.ApointDate, c.MaceRecomentDate, c.Remark,
              c.DealerCode, c.CusID, c.CarID, c.ROID, c.CreatedDate, c.CreatedBy, c.LogLUDateTime, c.LogLUBy,
              // ===== #1477 Â§12 â€” 14 cá»™t ECHO cá»§a nguá»“n `Ser_CustomerCareMace_Get` (SELECT liá»‡t kĂª tÆ°á»ng minh,
              // join Ser_Customer/Ser_Car/ser_mst_model/ser_ro). TrÆ°á»›c Ä‘Ă¢y route chá»‰ echo 18 cá»™t báº£ng gá»‘c, thiáº¿u
              // háº¿t pháº§n join â‡’ client khĂ´ng tháº¥y tĂªn/Ä‘iá»‡n thoáº¡i/email khĂ¡ch, biá»ƒn sá»‘/hĂ£ng xe, model, ngĂ y vĂ o xÆ°á»Ÿng, sá»‘ km.
              c.MaceId, c.Tel, c.Mobile, c.Email, c.ContName, c.ContAddress, c.ContEmail, c.ContTel, c.ContMobile,
              c.PlateNo, c.TradeMarkCode, c.ModelName, c.CheckInDate, c.Km,
              // CASE-derived cá»§a nguá»“n (khĂ´ng pháº£i cá»™t): MaceTypeText 1/2/3, StatusText 0/1/2 â€” khĂ´ng cĂ³ else â‡’ NULL khi mĂ£ láº¡.
              MaceTypeText = c.MaceType == "1" ? "CVDV chá»‰ Ä‘á»‹nh" : c.MaceType == "2" ? "Thá»i háº¡n sau 6 thĂ¡ng" : c.MaceType == "3" ? "Thá»i háº¡n theo táº§n suáº¥t vĂ o xÆ°á»Ÿng" : null,
              StatusText = c.Status == "0" ? "ChÆ°a liĂªn há»‡" : c.Status == "1" ? "ÄĂ£ liĂªn há»‡" : c.Status == "2" ? "KhĂ´ng liĂªn há»‡" : null,
            }).ToListAsync();   // #1248 Â§12 + #1477 Â§12
            return Results.Ok(new { count = items.Count, pending = items.Count(x => x.Status == "0"), items,   // #373 mĂ£ nguá»“n
                // ===== #663 =====
                maceTypeFilterBoundToNonExistentColumn = "BuildClause(and, t.CareType, strMaceTypeConditionList, â€¦) â€” Ser_CustomerCareMace KHONG co cot CareType (danh sach cot day du doc tu khoi insert o Customer.cs:14145: MaceId, DealerCode, CreatedDate, CreatedBy, MaceRecomentDate, Status, ApointDate, Remark, CarID, CusID, MaceType, ContactDate, ROID, LogLUDateTime, LogLUBy); cot that la MaceType",
                countedByRole = "alias.MaceType = 12 lan TOAN BO o SELECT/case; alias.CareType trong ho Mace = 3 lan TOAN BO o BuildClause (WH.cs:26530, Customer.cs:13354, Customer.cs:13568) => khong phai hai cach viet cung ton tai nhu JPD/JDP o #660, ma la cot doc ra va cot loc vao la HAI COT khac nhau va cot loc KHONG co that",
                latentCrashNotSilentWrongResult = "bien the NANG HON cua LOC SAI COT (#637, #662): hai ca truoc loc nham sang cot CO THAT nen sai am tham; ca nay loc vao cot khong ton tai => SQL do Invalid column name CareType. Nhung BuildClause khong sinh gi khi thieu toan tu (#410) => chi hong khi nguoi dung THUC SU loc theo loai cham soc => min hen gio; ca BA man ho Mace deu dinh",
                portBindsToMaceType = "port rang maceType vao cot MaceType",
                negativeInnerJoinRoIsSafe = "AM TINH: join ser_ro on t.ROID = ro.ROID la INNER nhung KHONG lam roi dong â€” phieu Mace luon sinh tu mot lenh sua chua (ZTemp.cs:1466-1502 doc phieu bang GetTableContents ROID=â€¦, DealerCode=â€¦ roi moi ghi MaceType) => ROID luon co. Khac #661 noi inner join Ser_Customer THAT SU lam roi phieu xuat noi bo => khong phai moi inner join deu la loi, phai xem NGUON SINH DONG",
                negativeRoJoinWithoutDealerCode = "AM TINH: noi ser_ro KHONG kem DealerCode la QUY UOC NHA â€” dem trong TERP.BizCarSv so lan noi ser_ro co kem ve .DealerCode = ro.DealerCode = 0 => toan he coi ROID la duy nhat toan cuc; dung bao thieu DealerCode o join cho tung ham nua",
                twinDivergesInThreePlaces = "(a) ban kho dung --//[mylock], ban Main dung with(nolock) => doc ban o ban Main; (b) ban Main noi [@strDBName_CommonCenter].[dbo].ser_mst_model, ban kho noi thang ser_mst_model (dung co che #655); (c) drop table #tblCustomerCare SONG o ban Main nhung BI COMMENT o ban kho",
                caseWithoutElseYieldsNull = "hai khoi case (MaceTypeText 1/2/3, StatusText 0/1/2) khong co else => ma la ra NULL; ma trang thai dong theo hang Constants.SerCareMaceStatus (0/1/2) nen KIN, chi MaceType khong co lop hang nao canh (ho #656)",
                threeDbWriteCaseEleven = "CA THU MUOI MOT cua lop ghi BA DB: Ser_CustomerCareMace_Create ghi _dbMain (Customer.cs:14088) -> _dbWH (:14105) -> _dbDealer (:14110) khong transaction chung",
            });
        }).RequireAuthorization();


        // Táº¡o báº£n ghi MACE (WinForm gá»‘c chá»‰ search vĂ¬ nguá»“n phĂ¡t sinh tá»« hĂ£ng â€” thĂªm POST Ä‘á»ƒ nháº­p tay tÆ°Æ¡ng Ä‘Æ°Æ¡ng)
        // ===== đŸ”´ #219 BĂO CĂO Tá»”NG Há»¢P CSKH (5 nhĂ³m) â€” `Ser_CustomerCareRpt` =====
        // MĂ n gá»‘c: `Views/Customer/FrmCustomerCareReport.cs` (178 dĂ²ng, DMSCarSv) â€” 2 nĂºt `btnSearch` Â· `btnThoat`.
        // Nguá»“n: `TERP.BizCarSv/BizCarSv.Customer.cs:17534`. 3B: md5 Cáº¢ FILE `44c7c87b` KHá»P 2 mĂ¡y.
        //
        // Nguá»“n Ä‘áº¿m 4 chá»‰ tiĂªu (`Total` Â· `Pending` Â· `IsContact` Â· `IsNotContact`) cho **5 nhĂ³m** CSKH.
        // đŸ”´ Má»–I NHĂ“M DĂ™NG **Báº¢NG MĂƒ KHĂC NHAU** â€” Ä‘Ă¢y lĂ  chá»— dá»… port sai nháº¥t, Ä‘Ă£ Ä‘á»‘i chiáº¿u tá»«ng dĂ²ng SQL:
        //     `#tblCustomerCareMace` (báº£o dÆ°á»¡ng) : Pending=`'0'` Â· IsContact=`'1'` Â· IsNotContact=`'2'`
        //     `#tblCustomerCareBth`  (sinh nháº­t) : Pending=`'0'` Â· IsContact=`'1'` Â· IsNotContact=`'2'`
        //     `#tblCustomerCare72h`             : Pending=`'PEND'` Â· IsContact=`'CINFB' OR 'CIFB'` Â· IsNotContact=`'REJ'`
        //     `#tblCustomerCare24h`             : (giá»‘ng 72h)
        //     `#tblCustomerCareCamp` (chiáº¿n dá»‹ch): đŸ”´ **Pending=`'2'` Â· IsContact=`'1'` Â· IsNotContact=`'3'`**
        //        â‡’ nhĂ³m chiáº¿n dá»‹ch **Äáº¢O** so vá»›i Mace/Bth: mĂ£ `'2'` á»Ÿ Ä‘Ă¢y lĂ  "chÆ°a liĂªn há»‡", khĂ´ng pháº£i "khĂ´ng liĂªn há»‡".
        //
        // â ï¸ MiniHTC lÆ°u 24h/72h trĂªn CĂ™NG báº£ng `CustomerCares`, phĂ¢n biá»‡t báº±ng `CareType` (#220: mĂ£ nguá»“n `24h`/`72h`)
        //    â‡’ tĂ¡ch hai nhĂ³m báº±ng CareType, Ä‘Ăºng ngá»¯ nghÄ©a nguá»“n (nguá»“n tĂ¡ch báº±ng hai báº£ng táº¡m).
        //
        // ===== đŸ”´đŸ”´ #492 ÄĂNH CHĂNH #219 â€” **Má»ŒI NHĂ“M Äá»€U Lá»ŒC SAI Cá»˜T NGĂ€Y** =====
        // #219 lá»c cáº£ nÄƒm nhĂ³m báº±ng `ContactDate`. Äá»c láº¡i tá»«ng báº£ng táº¡m cá»§a nguá»“n thĂ¬ **má»—i nhĂ³m lá»c má»™t cá»™t KHĂC**:
        //   Â· Nháº¯c báº£o dÆ°á»¡ng : `zzzzClauseWhere**MaceRecomentDate**ConditionList` (ngĂ y Háº¸N báº£o dÆ°á»¡ng)
        //   Â· Sinh nháº­t      : `AND t.DateBth is not null` + `zzzzClauseWhere**DateBth**ConditionList`
        //   Â· 72h            : má»‘c trĂªn **`ro.ActualDeliveryDate`** (ngĂ y GIAO XE), **khĂ´ng** pháº£i ngĂ y liĂªn há»‡
        //   Â· 24h            : `zzzzClauseWhere**FinishedDate24**ConditionList`
        //   Â· Chiáº¿n dá»‹ch     : `t.StartDate >= @FromDate` **vĂ ** `t.FinishedDate <= @ToDate` (hai cá»™t khĂ¡c nhau!)
        //   â‡’ Lá»c theo `ContactDate` lĂ m **rÆ¡i má»i phiáº¿u chÆ°a liĂªn há»‡** (cá»™t Ä‘Ă³ cĂ²n NULL) â€” tá»©c chĂ­nh nhĂ³m `Pending`
        //     mĂ  bĂ¡o cĂ¡o cáº§n Ä‘áº¿m. #219 cĂ³ `x.ContactDate == null ||` nĂªn khĂ´ng rÆ¡i háº¿t, nhÆ°ng **khoáº£ng thá»i gian**
        //     váº«n sai hoĂ n toĂ n vá» ngá»¯ nghÄ©a. Nay sá»­a tá»«ng nhĂ³m vá» Ä‘Ăºng cá»™t.
        //
        // đŸ”´ **72h vs 24h KHĂ”NG chá»‰ khĂ¡c báº£ng â€” khĂ¡c cáº£ ÄIá»€U KIá»†N NGHIá»†P Vá»¤**:
        //     72h: `AND ro.IsReRepair = "0"`   (lá»‡nh **khĂ´ng** pháº£i sá»­a láº¡i)
        //     24h: `AND ro.IsReRepair = "1"`   (lá»‡nh **Sá»¬A Láº I** â€” gá»i láº¡i sau 24 giá»)
        //   #219 chá»‰ tĂ¡ch báº±ng `CareType` â‡’ **thiáº¿u háº³n** váº¿ nĂ y. Nay lá»c thĂªm theo lá»‡nh sá»­a chá»¯a.
        // đŸ”´ **Cá»¬A Sá»” 72h Bá» Dá»CH, KHĂ”NG Äá»I Xá»¨NG**:
        //     `DATEADD(day, 1, ro.ActualDeliveryDate) >= "@FromDate"`  â‡’ `ActualDeliveryDate >= From - 1 ngĂ y`
        //     `DATEADD(day, 3, ro.ActualDeliveryDate) <= "@ToDate"`    â‡’ `ActualDeliveryDate <= To - 3 ngĂ y`
        //   â‡’ KhĂ´ng pháº£i "giao xe trong ká»³" mĂ  lĂ  **"cá»­a sá»• gá»i 72h rÆ¡i trong ká»³"**. Lá»‡ch hai Ä‘áº§u khĂ¡c nhau
        //     (âˆ’1 vĂ  âˆ’3) nĂªn **khĂ´ng thá»ƒ rĂºt gá»n thĂ nh má»™t khoáº£ng quanh ká»³**. Giá»¯ nguyĂªn cĂ´ng thá»©c.
        // ===== đŸ”´đŸ”´ #664 PARITY Báº¢N KHO `Ser_CustomerCareRpt_WH` (`WH.cs:8151-8391`) =====
        // 3B: laptop `:8151` md5 `e4ba3256` **KHá»P** mĂ¡y 150 `:8151`. WS `WSCarSv.asmx.cs:31402` gá»i tháº³ng (khĂ´ng háº­u tá»‘).
        // #219 rá»“i #492 Ä‘Ă£ port báº£n Main (`Customer.cs:17534`); vĂ²ng nĂ y Ä‘á»c báº£n **kho** vĂ  nĂ³ **bĂ¡c má»™t phĂ¡t hiá»‡n cá»§a tĂ´i**.
        //
        // đŸ”´đŸ”´đŸ”´ **RĂT Láº I PHĂT HIá»†N CHĂNH Cá»¦A #662** (Ä‘Ă£ sá»­a táº¡i chá»— á»Ÿ `/api/customercare/birthday`):
        //   #662 ghi *"mĂ n chÄƒm sĂ³c sinh nháº­t lá»c theo ngĂ y chÄƒm sĂ³c (`t.Date`)"*. **Sai â€” tĂ´i Ä‘á»c sai tĂªn cá»™t.**
        //   Nguá»“n tháº­t: `from Ser_CustomerCareBth t` vĂ  `BuildClause("and", "t.**DateBth**", strDOBConditionList, â€¦)`.
        //   Báº£ng phiáº¿u sinh nháº­t **cĂ³ cá»™t riĂªng `DateBth`** vĂ  bá»™ lá»c rĂ ng **Ä‘Ăºng** vĂ o nĂ³. BĂ¡o cĂ¡o nĂ y dĂ¹ng láº¡i Ä‘Ăºng cá»™t Ä‘Ă³
        //   (`AND t.DateBth is not null` + `zzzzClauseWhereDateBthConditionList`) â€” **khá»›p ghi chĂ©p #492 Ä‘Ă£ cĂ³ tá»« trÆ°á»›c**.
        //   đŸ“Œ Äáº¿m quyáº¿t Ä‘á»‹nh: chuá»—i `"t.Date"` (Ä‘Ăºng dáº¥u nhĂ¡y, khĂ´ng pháº£i `DateBth`) = **0** láº§n trong `TERP.BizCarSv`.
        //   â‡’ **KhĂ´ng cĂ³ lá»—i lá»c sai cá»™t á»Ÿ mĂ n sinh nháº­t.** CĂ¡c phĂ¡t hiá»‡n cĂ²n láº¡i cá»§a #662 (`min(t.CarId)`, lá»c biá»ƒn sá»‘ chá»‰
        //     khá»›p chiáº¿c Ä‘Ă£ chá»n, `Row_Number()` thiáº¿u tie-breaker) **Ä‘Ă£ Ä‘á»c láº¡i nguyĂªn khá»‘i vĂ  váº«n Ä‘Ăºng**.
        //   đŸ”´ **BĂ i há»c**: #662 **mĂ¢u thuáº«n vá»›i #492** vá» **cĂ¹ng má»™t báº£ng** mĂ  tĂ´i khĂ´ng Ä‘á»‘i chiáº¿u. Tá»« nay: phĂ¡t hiá»‡n má»›i
        //     chá»i vá»›i ghi chĂ©p cÅ© vá» **cĂ¹ng báº£ng/cá»™t** â‡’ **má»Ÿ láº¡i ghi chĂ©p cÅ© trÆ°á»›c khi káº¿t luáº­n**.
        //
        // đŸ”´đŸ”´ **NÄ‚M Báº¢NG Táº M ÄÆ¯á»¢C Táº O, CHá»ˆ Bá»N Báº¢NG ÄÆ¯á»¢C Dá»ŒN** â€” `#tblCustomerCareCamp` **thiáº¿u** trong khá»‘i `drop`:
        //     `drop table #tblCustomerCareMace; â€¦ Bth; â€¦ 72h; â€¦ 24h;` (háº¿t) â€” **khĂ´ng cĂ³** `â€¦ Camp;`.
        //   đŸ“Œ Äá»‘i chiáº¿u báº£n Main (`Customer.cs:17692-17696`): drop **Ä‘á»§ NÄ‚M**, cĂ³ `#tblCustomerCareCamp`.
        //   â‡’ ÄĂ¢y lĂ  **lá»‡ch tháº­t giá»¯a hai báº£n sinh Ä‘Ă´i**, khĂ´ng pháº£i quy Æ°á»›c. Rá»§i ro: náº¿u phiĂªn/káº¿t ná»‘i Ä‘Æ°á»£c tĂ¡i dĂ¹ng mĂ 
        //     khĂ´ng reset, láº§n gá»i thá»© hai Ä‘á»• *"There is already an object named #tblCustomerCareCamp"*.
        // đŸ”´đŸ”´ **TĂN Má»†NH Äá»€ NĂ“I Dá»I â€” sá»­a ghi chĂ©p #492 vá» nhĂ³m 24h**: #492 ghi nhĂ³m 24h lá»c theo `FinishedDate24`.
        //   Äá»c lá»i gá»i tháº­t: `BuildClause("and", " **DATEADD(day, 1, ro.ActualDeliveryDate)**", strContactDateConditionList, â€¦)`
        //   â‡’ tĂªn biáº¿n `zzzzClauseWhereFinishedDate24ConditionList` **chá»‰ lĂ  cĂ¡i tĂªn**; cá»™t lá»c tháº­t lĂ  **ngĂ y giao xe + 1**.
        //   â‡’ Luáº­t: má»‡nh Ä‘á» `zzzzâ€¦` pháº£i Ä‘á»c á»Ÿ **lá»i gá»i `BuildClause`**, khĂ´ng suy tá»« tĂªn chá»— cáº¯m.
        // đŸ”´đŸ”´ **Má»˜T THAM Sá» NGĂ€Y DUY NHáº¤T LĂI Bá»N Cá»˜T KHĂC NHAU**: `strContactDateConditionList` Ä‘Æ°á»£c `BuildClause` bá»‘n láº§n
        //   vĂ o `t.MaceRecomentDate` Â· `t.Datebth` Â· `DATEADD(day,1,ro.ActualDeliveryDate)` Â· (72h khĂ´ng dĂ¹ng).
        //   âª ÄĂºng chá»§ Ä‘Ă­ch (má»—i nhĂ³m cĂ³ má»‘c riĂªng, xem #492) â€” ghi âª Ä‘á»ƒ vĂ²ng sau khá»i bĂ¡o nháº§m lĂ  copy-paste.
        // đŸ”´đŸ”´ **`@FromDate`/`@ToDate` Bá» BAKE THáº²NG, KHĂ”NG THAM Sá» HOĂ**: `Replace(â€¦, "@FromDate", strContactDateFromâ€¦)`
        //   â‡’ (a) bá» máº·t **tiĂªm SQL**; (b) **rá»—ng lĂ  tháº£m hoáº¡ cĂ¢m**: `â€¦ <= ''` â‡’ ngĂ y rá»—ng thĂ nh `1900-01-01`
        //   â‡’ **nhĂ³m 72h vĂ  nhĂ³m khuyáº¿n mĂ£i tráº£ 0** trong khi ba nhĂ³m kia váº«n cĂ³ sá»‘ â‡’ bĂ¡o cĂ¡o **lá»‡ch nhĂ³m**, khĂ´ng lá»—i.
        //   âª KhĂ´ng dĂ­nh báº«y [BAKE-PARAM-MIX] Ä‘Ă£ ghi: tĂªn baked (`@FromDate`) khĂ¡c háº³n tĂªn param runtime (`@pâ€¦`).
        // đŸ”´ **NhĂ³m khuyáº¿n mĂ£i Ä‘áº¿m Sá» LIĂN Há»†, khĂ´ng pháº£i sá»‘ chiáº¿n dá»‹ch**: `FROM Ser_Campaign t inner join Ser_CamContact cam`
        //   vĂ  láº¥y `cam.status` â‡’ má»™t "báº£n ghi" á»Ÿ nhĂ³m nĂ y = **má»™t láº§n liĂªn há»‡**, bá»‘n nhĂ³m kia = **má»™t phiáº¿u**.
        //   â‡’ ÄĂºng loáº¡i "Káº¾T QUáº¢ SAI HĂŒNH Dáº NG" mĂ  Â§12 khĂ´ng báº¯t Ä‘Æ°á»£c.
        // âª **Ă‚M TĂNH â€” `bNeedTransaction_WH = true` trĂªn má»™t hĂ m CHá»ˆ Äá»ŒC khĂ´ng pháº£i lá»—i riĂªng hĂ m nĂ y**: Ä‘áº¿m trong
        //   `BizCarSv.WH.cs` Ä‘Æ°á»£c **96 `true` / 22 `false`** â‡’ má»Ÿ transaction khi Ä‘á»c lĂ  **máº·c Ä‘á»‹nh cá»§a nhĂ **.
        //   Äá»«ng gáº¯n cá» cho tá»«ng hĂ m ná»¯a. (#663 náº±m trong nhĂ³m thiá»ƒu sá»‘ `false`.)
        // âª **`#region //Check` cá»§a hĂ m nĂ y Rá»–NG** (Ä‘Ă£ má»Ÿ vĂ  Ä‘á»c, theo luáº­t #403) â€” khĂ´ng cĂ³ guard nĂ o bá»‹ bá» sĂ³t.
        app.MapGet("/api/report/customercare-summary", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode) =>
        {
            var from = fromDate?.Date;
            var to = toDate?.Date;

            // #664: nguá»“n bake @FromDate/@ToDate; rá»—ng â‡’ `<= ''` â‡’ nhĂ³m 72h vĂ  khuyáº¿n mĂ£i ra 0 mĂ  khĂ´ng bĂ¡o lá»—i.
            var dateWindowMissing = from is null || to is null;

            // --- nhĂ³m 1+2: 24h / 72h trĂªn báº£ng CustomerCares (mĂ£ PEND / CINFB|CIFB / REJ) ---
            // #492: má»‘c thá»i gian láº¥y tá»« Lá»†NH Sá»¬A CHá»®A, khĂ´ng pháº£i ContactDate cá»§a phiáº¿u.
            var allRos = await db.RepairOrders.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var roByNoAll = allRos.GroupBy(x => x.RONo).ToDictionary(g => g.Key, g => g.First());
            var cares = await db.CustomerCares.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            // 72h: IsReRepair = "0", cá»­a sá»• Dá»CH (âˆ’1 / âˆ’3 ngĂ y) trĂªn ActualDeliveryDate.
            var cares72 = cares.Where(x => x.CareType == "72h").Where(x =>
            {
                if (x.RONo == null || !roByNoAll.TryGetValue(x.RONo, out var ro)) return false;
                if ((ro.IsReRepair ?? "") != "0") return false;
                var d = ro.ActualDeliveryDate?.Date; if (d is null) return false;
                if (from.HasValue && d.Value.AddDays(1) < from.Value) return false;
                if (to.HasValue && d.Value.AddDays(3) > to.Value) return false;
                return true;
            }).ToList();

            // 24h: IsReRepair = "1", má»‘c trĂªn FinishedDate cá»§a lá»‡nh.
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

            // --- nhĂ³m 3: nháº¯c báº£o dÆ°á»¡ng (mĂ£ 0/1/2) ---
            var maces = await db.CustomerCareMaces.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            // #492: nguá»“n lá»c MaceRecomentDate (ngĂ y Háº¸N báº£o dÆ°á»¡ng), KHĂ”NG pháº£i ContactDate.
            if (!string.IsNullOrWhiteSpace(dealerCode)) maces = maces.Where(x => x.DealerCode == dealerCode).ToList();
            if (from.HasValue) maces = maces.Where(x => x.MaceRecomentDate != null && x.MaceRecomentDate.Value.Date >= from.Value).ToList();
            if (to.HasValue) maces = maces.Where(x => x.MaceRecomentDate != null && x.MaceRecomentDate.Value.Date <= to.Value).ToList();
            var gMace = new { group = "MACE", total = maces.Count,
                pending = maces.Count(x => x.Status == "0"),
                isContact = maces.Count(x => x.Status == "1"),
                isNotContact = maces.Count(x => x.Status == "2") };

            // --- nhĂ³m 4: sinh nháº­t (mĂ£ 0/1/2) ---
            var bths = await db.CustomerCareBirthdays.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(dealerCode)) bths = bths.Where(x => x.DealerCode == dealerCode).ToList();
            // #492: nguá»“n lá»c DateBth vĂ  báº¯t buá»™c `DateBth is not null`, KHĂ”NG pháº£i ContactDate.
            bths = bths.Where(x => x.DateBth != null).ToList();
            if (from.HasValue) bths = bths.Where(x => x.DateBth!.Value.Date >= from.Value).ToList();
            if (to.HasValue) bths = bths.Where(x => x.DateBth!.Value.Date <= to.Value).ToList();
            var gBth = new { group = "BIRTHDAY", total = bths.Count,
                pending = bths.Count(x => x.Status == "0"),
                isContact = bths.Count(x => x.Status == "1"),
                isNotContact = bths.Count(x => x.Status == "2") };

            // --- nhĂ³m 5: chiáº¿n dá»‹ch â€” đŸ”´ báº£ng mĂ£ Äáº¢O: 2 = chÆ°a liĂªn há»‡, 1 = Ä‘Ă£ liĂªn há»‡, 3 = khĂ´ng liĂªn há»‡ ---
            var camps = await db.CampaignContacts.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var gCamp = new { group = "CAMPAIGN", total = camps.Count,
                pending = camps.Count(x => x.ContactStatus == "2"),
                isContact = camps.Count(x => x.ContactStatus == "1"),
                isNotContact = camps.Count(x => x.ContactStatus == "3") };

            var groups = new List<object> { g24, g72, gMace, gBth, gCamp };
            return Results.Ok(new { fromDate = from, toDate = to, groups,
                note = "Má»—i nhĂ³m dĂ¹ng báº£ng mĂ£ RIĂNG (24h/72h: PEND/CINFB|CIFB/REJ Â· Mace+Bth: 0/1/2 Â· Campaign: 2/1/3 â€” Ä‘áº£o).",
                // ===== #664 (Ä‘á»‘i chiáº¿u báº£n kho `Ser_CustomerCareRpt_WH`) =====
                campTempTableNeverDropped = "ban kho tao NAM bang tam nhung khoi drop chi co BON: drop table #tblCustomerCareMace; â€¦Bth; â€¦72h; â€¦24h; â€” THIEU #tblCustomerCareCamp. Ban Main (Customer.cs:17692-17696) drop du NAM => lech THAT giua hai ban sinh doi, khong phai quy uoc; neu phien/ket noi duoc tai dung ma khong reset thi lan goi thu hai do There is already an object named #tblCustomerCareCamp",
                clauseNameLies24h = "SUA #492: #492 ghi nhom 24h loc theo FinishedDate24. Loi goi that la BuildClause(and, \" DATEADD(day, 1, ro.ActualDeliveryDate)\", strContactDateConditionList, â€¦) => ten bien zzzzClauseWhereFinishedDate24ConditionList CHI LA CAI TEN, cot loc that la ngay giao xe + 1 => menh de zzzzâ€¦ phai doc o loi goi BuildClause, khong suy tu ten cho cam",
                oneDateParamDrivesFourColumns = "AM TINH: strContactDateConditionList duoc BuildClause BON lan vao t.MaceRecomentDate, t.Datebth, DATEADD(day,1,ro.ActualDeliveryDate) (nhom 72h khong dung) â€” dung chu dich vi moi nhom co moc rieng (#492), khong phai copy-paste",
                fromToDateBakedNotParameterised = "Replace(â€¦, @FromDate, strContactDateFromConditionList) bake thang => (a) be mat tiem SQL; (b) RONG la tham hoa cam: â€¦ <= '' cho ngay rong thanh 1900-01-01 => nhom 72h va nhom khuyen mai tra 0 trong khi ba nhom kia van co so => bao cao LECH NHOM, khong loi",
                dateWindowMissingNow = dateWindowMissing,
                notBakeParamMix = "AM TINH: khong dinh bay [BAKE-PARAM-MIX] da ghi â€” ten baked (@FromDate/@ToDate) khac han ten param runtime (@pâ€¦)",
                campaignGroupCountsContactsNotCampaigns = "FROM Ser_Campaign t inner join Ser_CamContact cam on t.CamId=cam.CamId va lay cam.status => mot ban ghi o nhom khuyen mai = MOT LAN LIEN HE, bon nhom kia = MOT PHIEU => KET QUA SAI HINH DANG (loai Â§12 khong bat duoc)",
                negativeTransactionOnReadIsHouseDefault = "AM TINH: bNeedTransaction_WH = true tren ham CHI DOC khong phai loi rieng ham nay â€” dem trong BizCarSv.WH.cs duoc 96 true / 22 false => mo transaction khi doc la MAC DINH CUA NHA; dung gan co cho tung ham nua (#663 nam trong nhom thieu so false)",
                checkRegionIsEmpty = "#region //Check cua ham nay RONG (da mo va doc theo luat #403) â€” khong co guard nao bi bo sot",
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
                supersedes = "#219 loc ca 5 nhom bang ContactDate â€” sai cot ngay o moi nhom",
                skipped = "Nguá»“n lá»c thĂªm theo DealerCode cho má»i nhĂ³m; MiniHTC chá»‰ cĂ³ DealerCode trĂªn nhĂ³m sinh nháº­t, cĂ¡c nhĂ³m khĂ¡c chÆ°a lÆ°u â‡’ KHĂ”NG bá»‹a." });
        }).RequireAuthorization();


        // ===== đŸ”´ #218 NHáº®C Báº¢O DÆ¯á» NG theo phiáº¿u CSKH â€” `Ser_CustomerCareMaintance` =====
        // MĂ n gá»‘c: `Views/Customer/FrmCSCCustomerCareMaintance.cs` (238 dĂ²ng, DMSCarSv) â€”
        //   bá»‘n nĂºt: `btnThoat` Â· `btnContactedIFeedB` Â· `btnContactedINoFB` Â· `btnReject`.
        // Nguá»“n: `TERP.BizCarSv/BizCarSv.Customer.cs:16472`. 3B: md5 Cáº¢ FILE `44c7c87b` KHá»P 2 mĂ¡y.
        //
        // đŸ”´ BáºªY Äáº¶T TĂN NĂT â€” ba nĂºt map sang ba mĂ£ theo Háº°NG, KHĂ”NG theo tĂªn nĂºt:
        //     `btnContactedIFeedB`  â†’ `SerCareStatus.ContactedINeedFB` = **CINFB** (Ä‘Ă£ liĂªn há»‡, CHÆ¯A pháº£n há»“i)
        //     `btnContactedINoFB`   â†’ `SerCareStatus.ContactedIFNoB`   = **CIFB**  (Ä‘Ă£ liĂªn há»‡, ÄĂƒ pháº£n há»“i)
        //     `btnReject`           â†’ `SerCareStatus.Reject`           = **REJ**
        //   TĂªn nĂºt vĂ  tĂªn háº±ng NGÆ¯á»¢C nhau vá» nghÄ©a (IFeedB â†” INeedFB, INoFB â†” IFNoB) â‡’ pháº£i bĂ¡m háº±ng.
        //
        // đŸ”´ Má»˜T THAO TĂC CHáº M HAI Báº¢NG:
        //   1. `Ser_CustomerCareMaintance` â€” **upsert** theo `CusCareID`, ghi 3 cá»™t `DateAppointment`/`ContactDate`/`Note`;
        //   2. gá»i `Ser_CustomerCareStatusUpdate` Ä‘áº·t `Status` (+ `ContactDate`) trĂªn PHIáº¾U CHĂNH `Ser_CustomerCare`.
        //   Bá» bÆ°á»›c 2 thĂ¬ phiáº¿u váº«n á»Ÿ "PEND" dĂ¹ Ä‘Ă£ ghi nháº­n liĂªn há»‡ â€” lá»—i Ă¢m tháº§m.
        //
        // â ï¸ KhĂ¡c #217: `ContactDate` á»Ÿ Ä‘Ă¢y **chá»‰ ghi khi cĂ³ giĂ¡ trá»‹** (`if (!IsEmpty(strConatctDate))`) â€” Ä‘á»ƒ trá»‘ng thĂ¬
        //   GIá»® NGUYĂN giĂ¡ trá»‹ cÅ©, khĂ´ng set NULL. Giá»¯ Ä‘Ăºng khĂ¡c biá»‡t nĂ y.
        app.MapPost("/api/customercares/{no}/maintance", async (string no, CareMaintanceDto dto,
            AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var care = await db.CustomerCares.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareNo == no);
            if (care is null) return Results.NotFound(new { no });

            var status = (dto.Status ?? "").Trim().ToUpperInvariant();
            if (status is not ("CINFB" or "CIFB" or "REJ"))
                return Results.BadRequest(new { error = "Tráº¡ng thĂ¡i chá»‰ nháº­n CINFB (chÆ°a pháº£n há»“i) | CIFB (Ä‘Ă£ pháº£n há»“i) | REJ (khĂ´ng liĂªn há»‡)." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            // (1) upsert báº£ng nháº¯c báº£o dÆ°á»¡ng
            var row = await db.CustomerCareMaintances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareNo == no);
            var isNew = row is null;
            if (row is null) { row = new CustomerCareMaintance { OrgId = t.OrgId, CareNo = no, CreatedAt = now }; db.CustomerCareMaintances.Add(row); }
            row.DateAppointment = dto.DateAppointment;
            if (dto.ContactDate.HasValue) row.ContactDate = dto.ContactDate;   // rá»—ng â‡’ GIá»® giĂ¡ trá»‹ cÅ© (Ä‘Ăºng nguá»“n)
            row.Note = dto.Note;
            if (!isNew) { row.UpdatedAt = now; row.UpdatedBy = who; }

            // (2) side-effect: cáº­p nháº­t tráº¡ng thĂ¡i trĂªn PHIáº¾U CHĂNH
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


        // ===== đŸ”´ #216 Lá»CH Háº¸N Báº¢O DÆ¯á» NG Ä‘Ă£ chá»‘t ngĂ y â€” `Ser_CustomerCareMaceApointDate_Get` =====
        // MĂ n gá»‘c: `Views/Customer/FrmCustomerCareMaceApointDate.cs` (369 dĂ²ng, DMSCarSv) â€”
        //   ba nĂºt `btnSearch` Â· `btnExportExcel` Â· `btnThoat` (grep KHĂ”NG phĂ¢n biá»‡t hoa/thÆ°á»ng, luáº­t #212).
        // Nguá»“n: `TERP.BizCarSv/BizCarSv.Customer.cs:13429`. 3B: md5 Cáº¢ FILE `44c7c87b` KHá»P 2 mĂ¡y (Ä‘o á»Ÿ #210).
        //
        // đŸ”´ HAI GUARD Cá»¨NG trong chĂ­nh cĂ¢u SQL cá»§a nguá»“n (khĂ´ng pháº£i tham sá»‘ lá»c):
        //     `and t.Status = '1'`            â€” CHá»ˆ láº¥y dĂ²ng **Ä‘Ă£ liĂªn há»‡**
        //     `and t.ApointDate is not null`  â€” vĂ  **Ä‘Ă£ chá»‘t ngĂ y háº¹n**
        //   â‡’ Ä‘Ă¢y lĂ  mĂ n "lá»‹ch háº¹n Ä‘Ă£ chá»‘t", KHĂ”NG pháº£i danh sĂ¡ch nháº¯c báº£o dÆ°á»¡ng nĂ³i chung
        //     (danh sĂ¡ch chung lĂ  `/api/customercaremaces` Ä‘Ă£ cĂ³, lá»c status tuá»³ Ă½).
        //
        // Báº£ng mĂ£ `TConst.SerCareMaceStatus` (Const.Main.cs:365): **0 chÆ°a liĂªn há»‡ Â· 1 Ä‘Ă£ liĂªn há»‡ Â· 2 khĂ´ng liĂªn há»‡**
        //   â€” nguá»“n dá»‹ch sang chá»¯ ngay trong SELECT (`StatusText`); port tráº£ kĂ¨m Ä‘á»ƒ khá»i map láº¡i á»Ÿ client.
        // Bá»™ lá»c cá»§a form: tĂªn khĂ¡ch + biá»ƒn sá»‘ + khoáº£ng `ApointDate` (from/to). Nguá»“n dá»±ng báº±ng `BuildClause`,
        //   chuá»—i rá»—ng â‡’ **bá» háº³n Ä‘iá»u kiá»‡n** (luáº­t `C0-trecentesimusvicesimusquartus`).
        app.MapGet("/api/customercaremaces/appointments", async (AppDbContext db, ITenantContext t,
            string? cusName, string? plateNo, DateTime? fromDate, DateTime? toDate) =>
        {
            // hai guard cá»©ng cá»§a nguá»“n â€” luĂ´n Ă¡p, khĂ´ng cho client táº¯t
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
                    statusText = c.Status == "0" ? "ChÆ°a liĂªn há»‡" : c.Status == "1" ? "ÄĂ£ liĂªn há»‡" : c.Status == "2" ? "KhĂ´ng liĂªn há»‡" : c.Status,
                    c.ContactDate, c.ApointDate, c.MaceRecomentDate, c.Remark,
                    // ===== #1478 Â§12 â€” nguá»“n `Ser_CustomerCareMaceApointDate_Get` (`Customer.cs:12187`) cĂ³ CĂ™NG danh sĂ¡ch
                    // SELECT nhÆ° `Ser_CustomerCareMace_Get` (14 cá»™t ECHO + MaceTypeText/StatusText). TrÆ°á»›c Ä‘Ă¢y route chá»‰
                    // echo 11 cá»™t báº£ng gá»‘c vĂ  tá»± thĂº "chÆ°a ná»‘i cĂ¡c báº£ng Ä‘Ă³" â€” nay entity Ä‘Ă£ cĂ³ cá»™t (#1477) nĂªn echo Ä‘á»§.
                    c.MaceId, c.Tel, c.Mobile, c.Email, c.ContName, c.ContAddress, c.ContEmail, c.ContTel, c.ContMobile,
                    c.PlateNo, c.TradeMarkCode, c.ModelName, c.CheckInDate, c.Km,
                    MaceTypeText = c.MaceType == "1" ? "CVDV chá»‰ Ä‘á»‹nh" : c.MaceType == "2" ? "Thá»i háº¡n sau 6 thĂ¡ng" : c.MaceType == "3" ? "Thá»i háº¡n theo táº§n suáº¥t vĂ o xÆ°á»Ÿng" : null,
                }).ToListAsync();

            return Results.Ok(new { count = items.Count, items,
                note = "LuĂ´n lá»c Status='1' (Ä‘Ă£ liĂªn há»‡) vĂ  ApointDate != null â€” hai Ä‘iá»u kiá»‡n náº±m Cá»¨NG trong SQL nguá»“n.",
                echoFieldsPorted = "#1478: nguá»“n Ser_CustomerCareMaceApointDate_Get (Customer.cs:12187) SELECT cĂ¹ng danh sĂ¡ch nhÆ° Ser_CustomerCareMace_Get â€” 14 cá»™t ECHO (cus.Tel/Mobile/Email/ContName/ContAddress/ContEmail/ContTel/ContMobile, car.PlateNo/TradeMarkCode, md.ModelName, ro.CheckInDate/Km, t.MaceId) + MaceTypeText/StatusText Ä‘Ă£ echo Ä‘á»§." });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #755 `OS_Ser_CustomerCareMace_Update` â€” Cá»”NG NGOĂ€I Sá»¬A PHIáº¾U CHÄ‚M SĂ“C MACE =====
        // `BizCarSv.Customer.cs:13901-14024` md5 `ddd73925` (115 dĂ²ng) Â· song sinh khĂ´ng-`OS_` á»Ÿ **:13766-13900**.
        // Cáº£ hai Ä‘á»u lĂ  vá» Ä‘iá»u phá»‘i: `foreach (row)` â†’ `this.ProcessUpdateCareMace(_dbDealer, â€¦)` (`:14318`).
        //
        // đŸ”´đŸ”´ **SĂU THAM Sá» Bá» THAY Báº°NG CHUá»–I Rá»–NG, GIĂ TRá» THáº¬T Náº°M NGAY TRONG COMMENT Káº¾ BĂN**
        //   Báº£n `OS_` truyá»n: `"" //row["DealerCode"]` Â· `"" // CreatedDate` Â· `""//row["MaceRecomentDate"]` Â·
        //     `""//row["CarId"]` Â· `""//row["CusId"]` Â· `"" //row["MaceType"]` Â· `""//row["ROID"]`.
        //   DIFF chuáº©n hoĂ¡ trá»n hĂ m vá»›i báº£n khĂ´ng-`OS_` cho tháº¥y **báº£n kia truyá»n giĂ¡ trá»‹ THáº¬T** á»Ÿ Ä‘Ăºng nhá»¯ng chá»— Ä‘Ă³
        //   â‡’ Ä‘Ă¢y khĂ´ng pháº£i "code cÅ© bá» quĂªn", mĂ  lĂ  **cáº¯t bá»›t quyá»n cá»§a kĂªnh ngoĂ i** má»™t cĂ¡ch cĂ³ chá»§ Ä‘Ă­ch.
        //   Theo luáº­t "port dĂ²ng ACTIVE": dĂ²ng Ä‘ang cháº¡y lĂ  `""`, nĂªn cĂ¢u há»i Ä‘Ăºng pháº£i lĂ  **helper xá»­ lĂ½ rá»—ng tháº¿ nĂ o**.
        //
        // đŸ”´đŸ”´đŸ”´ **Äá»ŒC HELPER Má»I THáº¤Y: Rá»–NG CĂ“ HAI NGHÄ¨A KHĂC NHAU, VĂ€ ÄĂNG Má»˜T Cá»˜T Bá» XOĂ TRáº®NG**
        //   `ProcessUpdateCareMace` chia cĂ¡c cá»™t thĂ nh hai nhĂ³m:
        //     **NhĂ³m A â€” rá»—ng thĂ¬ Bá» QUA** (chá»‰ `alColumnEffective.Add(...)` **bĂªn trong** nhĂ¡nh `if (!IsEmpty)`):
        //       `MaceRecomentDate` Â· `Status` Â· `CarId` Â· `CusId` Â· `MaceType` Â· `ROID`
        //       â‡’ nÄƒm trÆ°á»ng mĂ  kĂªnh `OS_` truyá»n rá»—ng Ä‘á»u rÆ¡i vĂ o Ä‘Ă¢y â‡’ **giá»¯ nguyĂªn giĂ¡ trá»‹ cÅ©** â‡’ **AN TOĂ€N, Ä‘Ăºng chá»§ Ă½**.
        //     **NhĂ³m B â€” rá»—ng thĂ¬ GHI `DBNull`**, vĂ  tĂªn cá»™t Ä‘Æ°á»£c `Add` **VĂ” ÄIá»€U KIá»†N á»Ÿ cuá»‘i hĂ m**:
        //       `CreatedDate` Â· `ContactDate` Â· `ApointDate` Â· `Remark`
        //       `if (!IsEmpty(strCreatedDate)) { â€¦= strCreatedDate; } **else { â€¦= DBNull.Value; }**`  â€¦rá»“i cuá»‘i hĂ m:
        //       `alColumnEffective.Add("**CreatedDate**"); Add("ContactDate"); Add("ApointDate"); Add("Remark");`
        //   â‡’ **`CreatedDate` bá»‹ XOĂ TRáº®NG má»—i láº§n cáº­p nháº­t**: kĂªnh `OS_` luĂ´n truyá»n `""` cho nĂ³ (`, "" // CreatedDate`),
        //     rá»—ng â‡’ `DBNull`, mĂ  cá»™t láº¡i **luĂ´n** náº±m trong danh sĂ¡ch cá»™t hiá»‡u lá»±c â‡’ `SaveData` ghi NULL Ä‘Ă¨ lĂªn ngĂ y táº¡o.
        //   â ï¸ Báº£n **khĂ´ng-`OS_` cÅ©ng truyá»n `""`** á»Ÿ Ä‘Ăºng vá»‹ trĂ­ Ä‘Ă³ â‡’ **cáº£ hai kĂªnh Ä‘á»u xoĂ¡ `CreatedDate`** â‡’ nháº¥t quĂ¡n,
        //     nhÆ°ng láº§n nĂ y nháº¥t quĂ¡n **khĂ´ng** chá»©ng minh chá»§ Ă½ (khĂ¡c #749/#751/#753): mĂ¢u thuáº«n náº±m **bĂªn trong chĂ­nh helper**
        //     â€” nĂ³ viáº¿t `if (!IsEmpty)` cho `CreatedDate` (ngá»¥ Ă½ "rá»—ng thĂ¬ Ä‘á»«ng Ä‘á»™ng vĂ o") rá»“i láº¡i `Add` cá»™t Ä‘Ă³ vĂ´ Ä‘iá»u kiá»‡n.
        //     Hai cĂ¢u lá»‡nh cĂ¡ch nhau `55 dĂ²ng, phá»§ Ä‘á»‹nh láº«n nhau. **ÄĂ¢y lĂ  lá»—i tháº­t.**
        //   đŸ“Œ BĂ i há»c Ä‘á»c: "truyá»n chuá»—i rá»—ng" **khĂ´ng tá»± nĂ³** lĂ  bug hay khĂ´ng-bug â€” nghÄ©a cá»§a nĂ³ do **helper** quyáº¿t Ä‘á»‹nh,
        //     vĂ  helper cĂ³ thá»ƒ dĂ¹ng **hai quy Æ°á»›c khĂ¡c nhau cho cĂ¡c cá»™t khĂ¡c nhau trong cĂ¹ng má»™t hĂ m**.
        //
        // đŸ”´ **TĂN HĂ€M TRONG LOG Bá» Máº¤T TIá»€N Tá» `OS_`**: `string strFunctionName = "**Ser_CustomerCareMace_Update**";`
        //   trong khi `strErrorCodeDefault = TError.ErrCarSv.**OS_**Ser_CustomerCareMace_Update`. MĂ  hĂ m khĂ´ng-`OS_`
        //   **cĂ³ tháº­t** (`:13766`) vĂ  dĂ¹ng Ä‘Ăºng cĂ¡i tĂªn Ä‘Ă³ â‡’ hai hĂ m khĂ¡c nhau ghi **cĂ¹ng má»™t `strFunctionName`** vĂ o log
        //   â‡’ tra log sá»± cá»‘ khĂ´ng phĂ¢n biá»‡t Ä‘Æ°á»£c kĂªnh ná»™i bá»™ vá»›i kĂªnh Ä‘á»‘i tĂ¡c. Náº·ng hÆ¡n #741 (thiáº¿u nhĂ£n) vĂ  #744 (nhĂ£n sai).
        // âª Guard: `CMyException.Raise` = 0 **vĂ ** `this.Check*` = 0 (Ä‘áº¿m theo luáº­t #747) â‡’ láº§n nĂ y **tháº­t sá»± khĂ´ng cĂ³ guard**:
        //   phiáº¿u khĂ´ng tá»“n táº¡i, `MaceType` láº¡, `Status` ngoĂ i `0/1/2` Ä‘á»u Ä‘i tháº³ng vĂ o `SaveData`.
        // đŸ“Œ Mini: `PUT /api/customercaremaces/{careNo}` giá»¯ **Ä‘Ăºng phĂ¢n nhĂ³m A/B cá»§a helper** â€” nÄƒm trÆ°á»ng nhĂ³m A bá» qua
        //   khi rá»—ng, cĂ²n `CreatedDate` thĂ¬ **KHĂ”NG xoĂ¡ tráº¯ng** (khĂ¡c biá»‡t CĂ“ CHá»¦ Ă, nĂªu rĂµ á»Ÿ cá»).
        app.MapPut("/api/customercaremaces/{careNo}", async (string careNo, CareMaceOsUpdateDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var no = careNo.Trim();
            var row = await db.CustomerCareMaces.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareNo == no);
            // Nguá»“n KHĂ”NG cĂ³ guard nĂ o (Raise = 0 vĂ  this.Check* = 0) â€” Mini tráº£ 404, khĂ¡c biá»‡t CĂ“ CHá»¦ Ă.
            if (row is null) return Results.NotFound(new { careNo = no, sourceHasNoGuardAtAll = true });
            // NhĂ³m B cá»§a helper: rá»—ng â‡’ ghi DBNull (cá»™t luĂ´n náº±m trong alColumnEffective).
            row.Status = string.IsNullOrWhiteSpace(dto.Status) ? row.Status : dto.Status!;   // Status thuá»™c nhĂ³m A
            row.ApointDate = dto.ApointDate;
            row.ContactDate = dto.ContactDate;
            row.Remark = dto.Remark;
            // đŸ“Œ `CreatedDate`: nguá»“n ghi DBNull khi rá»—ng â‡’ XOĂ TRáº®NG ngĂ y táº¡o. Mini KHĂ”NG tĂ¡i hiá»‡n lá»—i nĂ y.
            // NhĂ³m A (bá» qua khi rá»—ng): MaceRecomentDate Â· CarID Â· CusID Â· MaceType Â· ROID.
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
            if (string.IsNullOrWhiteSpace(maceType)) return Results.BadRequest(new { error = "ChÆ°a nháº­p MaceType." });
            if (string.IsNullOrWhiteSpace(dto.Vin) && string.IsNullOrWhiteSpace(dto.CusName))
                return Results.BadRequest(new { error = "Cáº§n VIN hoáº·c tĂªn khĂ¡ch." });
            var no = "MC" + DateTime.Now.ToString("yyMMddHHmmss");
            // #1156 Â§12: ProcessSaveCareMace ghi CreatedBy/LogLUDateTime/LogLUBy = strPartnerUserCode luc tao.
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


        // Cáº­p nháº­t tráº¡ng thĂ¡i liĂªn há»‡ (khá»›p FrmCustomerCareMaceUpdate: Contacted báº¯t buá»™c cĂ³ ContactDate).
        app.MapPost("/api/customercaremaces/{no}/contact", async (string no, CareMaceContactDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.CustomerCareMaces.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareNo == no);
            if (c is null) return Results.NotFound(new { no });
            var status = MaceCode(dto.Status);   // #373 nháº­n mĂ£ 0/1/2 hoáº·c tĂªn cÅ©
            if (status is not ("0" or "1" or "2")) return Results.BadRequest(new { error = "Status = 0 (ChÆ°a liĂªn há»‡) | 1 (ÄĂ£ liĂªn há»‡) | 2 (KhĂ´ng liĂªn há»‡)" });
            if (status == "1" && dto.ContactDate is null)
                return Results.BadRequest(new { error = "Báº¡n chÆ°a nháº­p NgĂ y liĂªn há»‡. HĂ£y nháº­p NgĂ y liĂªn há»‡ Ä‘á»ƒ cáº­p nháº­t tĂ¬nh tráº¡ng liĂªn há»‡." });
            c.Status = status; c.Remark = dto.Remark;
            c.ContactDate = status == "1" ? dto.ContactDate : null;
            c.ApointDate = status == "1" ? dto.ApointDate : null;
            // #1156: cung luat ProcessSaveCareMace â€” moi lan doi Status deu dong dau actor.
            c.LogLUDateTime = DateTime.Now; c.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { c.CareNo, status = c.Status });
        }).RequireAuthorization();

        // ===== #1493 `Ser_CustomerCareDOB_Create` (`BizCarSv.Customer.cs:14105`, LIVE, WS `HTCWSCarSv/WSCarSv.asmx.cs:8765`) =====
        // Nguá»“n upsert theo `CusCareID`: tra `top 1 *` â€” khĂ´ng cĂ³ thĂ¬ INSERT (CusCareID + ContactDate + Note),
        //   cĂ³ thĂ¬ UPDATE hai cá»™t `ContactDate`/`Note` (danh sĂ¡ch cá»™t hiá»‡u lá»±c `alColumnEffective`).
        //   Sau Ä‘Ă³ gá»i `Ser_CustomerCareStatusUpdate(_dbDealer, strCusCareID, strStatus, strConatctDate, strPartnerUserCode)`
        //   cáº­p nháº­t tráº¡ng thĂ¡i phiáº¿u CSKH cha. `ContactDate` nguá»“n lÆ°u dáº¡ng chuá»—i `yyyy-MM-dd`.
        //   â ï¸ Nguá»“n KHĂ”NG guard: `strCusCareID` rá»—ng váº«n ghi (khoĂ¡ rá»—ng). Port thĂªm guard tá»‘i thiá»ƒu + nĂªu rĂµ.
        app.MapPost("/api/customercaredobs", async (CustomerCareDobDto dto, AppDbContext db, ITenantContext t) =>
        {
            var careNo = (dto.CusCareID ?? "").Trim();
            if (careNo.Length == 0)
                return Results.BadRequest(new { error = "Cáº§n CusCareID.", sourceHasNoGuard = "nguon Ser_CustomerCareDOB_Create khong kiem rong CusCareID" });
            var row = await db.CustomerCareDobs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareNo == careNo);
            var isNew = row is null;
            if (isNew) { row = new CustomerCareDob { OrgId = t.OrgId, CareNo = careNo }; db.CustomerCareDobs.Add(row); }
            // Nguá»“n chá»‰ ghi ContactDate khi chuá»—i khĂ´ng rá»—ng; Note luĂ´n ghi.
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


        // ===== đŸ”´ #281 Tá»”NG ÄĂ€I TRA KHĂCH + XE THEO Sá» ÄIá»†N THOáº I â€” `Ser_CustomerCar_Get_ByPhone_New20180622` =====
        // Nguá»“n: `ERP.ICIC/TERP.BizCarSv/BizCarSv.Customer.cs:930` (há»‡ **CHá»ˆ CĂ“ TRĂN LAPTOP**).
        // TRACE TWIN: ba báº£n â€” báº£n tráº§n (:152) Â· `_Old` (:537) Â· `_New20180622` (:930). WS `WSCarSv_ICIC.cs:1314`
        //   gá»i **`_New20180622`** â‡’ hai báº£n kia CHáº¾T.
        //
        // đŸ”´ Sá» ÄIá»†N THOáº I KHá»P TRĂN **HAI Cá»˜T**, ná»‘i báº±ng `OR` â€” Ä‘Ă¢y lĂ  Ä‘iá»ƒm cá»‘t lĂµi cá»§a mĂ n tá»•ng Ä‘Ă i:
        //     `and ( ((1=1) <Ä‘k trĂªn t.Tel>) OR ((1=1) <Ä‘k trĂªn t.Mobile>) )`
        //   vĂ  má»—i váº¿ dĂ¹ng `BuildClauseConditionList(..., strPhoneList, "|")` â‡’ **NHáº¬N NHIá»€U Sá», ngÄƒn báº±ng `|`**.
        //   â‡’ endpoint `/api/customercars` sáºµn cĂ³ KHĂ”NG thay tháº¿ Ä‘Æ°á»£c: nĂ³ chá»‰ so Má»˜T cá»™t `CusPhone` vá»›i Má»˜T chuá»—i.
        //
        // đŸ”´ `car.DealerCode not in (@DealerCodeRejectList)` náº±m á»Ÿ **WHERE** trong khi `Ser_Car` lĂ  **LEFT JOIN**
        //   â‡’ vá»›i khĂ¡ch **CHÆ¯A CĂ“ XE**, `car.DealerCode` lĂ  NULL, mĂ  `NULL not in (...)` cho ra **UNKNOWN** â‡’ dĂ²ng
        //   bá»‹ LOáº I. Tá»©c LEFT JOIN bá»‹ Ä‘iá»u kiá»‡n WHERE biáº¿n thĂ nh **INNER JOIN**: **khĂ¡ch khĂ´ng cĂ³ xe khĂ´ng bao giá»
        //   ra káº¿t quáº£**. ÄĂ¢y lĂ  hĂ nh vi THáº¬T cá»§a há»‡ Ä‘ang cháº¡y â‡’ port giá»¯ nguyĂªn (`requireCar` máº·c Ä‘á»‹nh báº­t) vĂ 
        //   má»Ÿ tham sá»‘ Ä‘á»ƒ Ä‘á»‘i soĂ¡t; Ä‘á»•i thĂ nh LEFT JOIN tháº­t sáº½ lĂ m tá»•ng Ä‘Ă i tháº¥y thĂªm khĂ¡ch mĂ  há»‡ cÅ© khĂ´ng tháº¥y.
        //
        // CĂ¡c guard cĂ²n láº¡i: `t.IsActive = 1` Â· `t.CusID is not null` Â· `t.DealerCode not in (reject)` Â·
        //   `car.IsActive = 1` náº±m **trĂªn Ä‘iá»u kiá»‡n JOIN** (khĂ´ng pháº£i WHERE) Â· sáº¯p xáº¿p `order by t.CusName asc`.
        // đŸ“Œ Ná»¢: nguá»“n cĂ²n gá»i WS Sales láº¥y thĂªm khĂ¡ch bĂªn bĂ¡n hĂ ng (`strSalesSessionId` + `GenInCondition`) rá»“i
        //   ghĂ©p báº£ng `Sales_DealerCustomer` â€” MiniHTC chÆ°a cĂ³ táº§ng gá»i WS ngoĂ i.
        app.MapGet("/api/servicecustomers/by-phone", async (AppDbContext db, ITenantContext t,
            string? phones, string? dealer, string? cusName, string? plateNo, string? frameNo,
            string? rejectDealers, bool? requireCar) =>
        {
            // Danh sĂ¡ch sá»‘ ngÄƒn báº±ng "|" Ä‘Ăºng nhÆ° nguá»“n (nháº­n thĂªm "," cho tiá»‡n gá»i tá»« web).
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

            // Tel HOáº¶C Mobile â€” khá»›p báº¥t ká»³ sá»‘ nĂ o trong danh sĂ¡ch.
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

            // Máº·c Ä‘á»‹nh GIá»® hĂ nh vi nguá»“n: khĂ¡ch khĂ´ng cĂ³ xe thĂ¬ KHĂ”NG ra (xem chĂº thĂ­ch LEFT JOIN á»Ÿ trĂªn).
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
                note = "Nguá»“n khá»›p Tel HOáº¶C Mobile; khĂ¡ch chÆ°a cĂ³ xe bá»‹ loáº¡i do car.DealerCode not in (...) Ä‘áº·t á»Ÿ WHERE trĂªn LEFT JOIN.",
                count = items.Count, items,
            });
        }).RequireAuthorization();


        // ===== Xe cá»§a khĂ¡ch hĂ ng â€” â›” #382 Há»¢P NHáº¤T SONG SINH Ser_Car: CustomerCar â‰¡ ServiceCar (cĂ¹ng TblSerCar). Báº£n chuáº©n = ServiceCar.
        // Route giá»¯ tham sá»‘ + hĂ¬nh JSON cÅ© (Vin = FrameNo, CusCode = CusID, CusPhone = CusMobile, SaleDate = DateBuyCar) nhÆ°ng Ä‘á»c/ghi báº£n chuáº©n.
        // KhoĂ¡ nguá»“n lĂ  FrameNo (VIN) â‡’ ghi KHĂ”NG cĂ³ VIN/sá»‘ khung bá»‹ cháº·n nhÆ° /api/servicecars ("ChÆ°a nháº­p sá»‘ khung (VIN).").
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
        // Nguá»“n Láº¤Y thĂ´ng tin yĂªu cáº§u PDI tá»« há»‡ DMS.Sales (`WSHTC64.GetInforForSerCustomerCarSync`, báº£ng `Dlr_PDIRequestDtl`) rá»“i:
        //   1) náº¿u Ä‘Ă£ cĂ³ RO cá»§a (DlrPDIReqNo, VIN) khĂ´ng pháº£i REJ â‡’ `SerCustomerCarSync_FromPDI_Exist_RO`;
        //   2) xe (VIN, Ä‘áº¡i lĂ½, active) ÄĂƒ cĂ³ bĂªn Service â‡’ cáº­p nháº­t khĂ¡ch hĂ ng gáº¯n xe (khi bĂªn Sale cĂ³ CustomerCode) + ghi SerialNo/BatteryNo cá»§a xe;
        //   3) CHÆ¯A cĂ³ xe â‡’ tĂ¬m/táº¡o khĂ¡ch hĂ ng theo (SalesCusID, Ä‘áº¡i lĂ½) rá»“i táº¡o xe (PlateNo = Ä‘áº¡i lĂ½ + VIN, TradeMark "HYUNDAI", CurrentKm 0, ngÆ°á»i táº¡o "SYS.PDI").
        // MiniHTC khĂ´ng gá»i Ä‘Æ°á»£c DMS.Sales nĂªn nháº­n luĂ´n dá»¯ liá»‡u `Dlr_PDIRequestDtl` trong body (`pdi`). Quirk giá»¯ nguyĂªn: Gender "1" â‡’ Sex "False"
        // (comment nguá»“n nĂ³i 1 = Nam nhÆ°ng code gĂ¡n ngÆ°á»£c), ModelID tra tá»« Ser_MST_Model Ä‘Æ°á»£c thay báº±ng gĂ¡n ModelCode trá»±c tiáº¿p.
        app.MapPost("/api/customercars/sync-from-pdi", async (CustomerCarSyncFromPdiDto dto, AppDbContext db, ITenantContext t) =>
        {
            var req = (dto.DlrPDIReqNo ?? "").Trim();
            var vin = (dto.VIN ?? "").Trim().ToUpperInvariant();
            if (req.Length == 0 || vin.Length == 0)
                return Results.BadRequest(new { error = "Thiáº¿u sá»‘ yĂªu cáº§u PDI hoáº·c VIN.", code = "SerCustomerCarSync_FromPDI" });
            if (dto.Pdi is null)
                return Results.BadRequest(new { error = "KhĂ´ng láº¥y Ä‘Æ°á»£c thĂ´ng tin yĂªu cáº§u PDI tá»« DMS.Sales.", code = "GetInforForSerCustomerCarSync" });
            var existRo = await (from ro in db.RepairOrders
                                 join car in db.ServiceCars on ro.CarID equals car.CarID
                                 where ro.OrgId == t.OrgId && car.OrgId == t.OrgId && ro.DlrPDIReqNo == req && car.FrameNo == vin && ro.Status != "REJ"
                                 select ro.RONo).FirstOrDefaultAsync();
            if (existRo is not null)
                return Results.BadRequest(new { error = "ÄĂ£ cĂ³ lá»‡nh sá»­a chá»¯a cho yĂªu cáº§u PDI vĂ  VIN nĂ y.", code = "SerCustomerCarSync_FromPDI_Exist_RO", roNo = existRo });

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
                // Xe Ä‘Ă£ cĂ³ bĂªn Service: cáº­p nháº­t khĂ¡ch hĂ ng gáº¯n xe (chá»‰ khi bĂªn Sale cĂ³ thĂ´ng tin khĂ¡ch hĂ ng), rá»“i ghi SerialNo/BatteryNo.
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

            // ChÆ°a cĂ³ xe: tĂ¬m khĂ¡ch hĂ ng theo (SalesCusID, Ä‘áº¡i lĂ½) hoáº·c táº¡o má»›i.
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
            if (dealDate is not null) { newCar.DateBuyCar = dealDate.Value.ToString("yyyy-MM-dd"); newCar.WarrantyRegistrationDate = dealDate; }   // ngĂ y báº£o hĂ nh = ngĂ y bĂ¡n xe
            db.ServiceCars.Add(newCar);
            await db.SaveChangesAsync();
            newCar.CarID = newCar.Id.ToString();
            await db.SaveChangesAsync();
            return Results.Ok(new { mode = "create", vin, dealerCode = dealer, cusCode = customer.CusCode, createdCustomer, carId = newCar.CarID });
        }).RequireAuthorization();


        app.MapPost("/api/customercars", async (CustomerCarDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var vin = (string.IsNullOrWhiteSpace(dto.Vin) ? dto.FrameNo ?? "" : dto.Vin).Trim().ToUpperInvariant();
            if (vin.Length == 0) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ khung (VIN).", route = "/api/servicecars" });
            var plate = (dto.PlateNo ?? "").Trim().ToUpperInvariant();
            var c = await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.FrameNo == vin);
            var isNew1280 = c is null;
            if (c is null) { c = new ServiceCar { OrgId = t.OrgId, FrameNo = vin, FlagActive = "1" }; db.ServiceCars.Add(c); }
            if (plate.Length > 0) c.PlateNo = plate;
            c.EngineNo = dto.EngineNo; c.ModelCode = dto.ModelCode; c.ColorCode = dto.ColorCode; c.PlateColorCode = dto.PlateColorCode;
            c.CusID = dto.CusCode; c.CusName = dto.CusName; c.CusMobile = dto.CusPhone; c.DateBuyCar = dto.SaleDate?.ToString("yyyy-MM-dd");
            c.ProductYear = dto.ProductYear;   // #1283 SUA BUG THAT #976: hai gia tri nhan tu import bi rot am tham
            // Round-trip: TradeMarkCode (Ser_Car.TradeMarkCode, BizCarSv.Car.cs:214/472) lÆ°u á»Ÿ ServiceCar.TradeMark; canonical chá»‰ gĂ¡n khi khĂ¡c rá»—ng.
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


        // ===== GiĂ¡ bĂ¡n phá»¥ tĂ¹ng theo ngĂ y hiá»‡u lá»±c (Ser_Inv_PartPrice â€” port 1:1 FrmPartPriceCreate) =====
        // đŸ”´ #1509 Â§12 â€” nguá»“n `Ser_Mst_PartPrice_Get` (`BizCarSv.Inventory.cs:1143`, LIVE WS `HTCWSCarSv/WSCarSv.asmx.cs:24959`)
        //   SELECT `part.PartCode, part.VieName, part.EngName, part.Price as OldPrice, part.VAT as OldVAT, part.FlagInTST, pp.*`
        //   (join `ser_mst_part part ON pp.Partid = part.partid`). Route cÅ© chá»‰ chiáº¿u cá»™t `pp.*` â‡’ THIáº¾U 5 cá»™t ECHO tá»« báº£ng master
        //   (bĂ i há»c #552: nguá»“n `alias.*` + join master â‡’ echo Cáº¢ cá»™t báº£ng gá»‘c LáºªN cá»™t ECHO). Bá»• sung: `VieName`/`EngName`/
        //   `OldPrice`/`OldVAT`/`FlagInTST` (tra `ServiceParts` theo `PartCode`). Field ECHO â‡’ KHĂ”NG cáº§n DTO/POST (bĂ i há»c #542).
        app.MapGet("/api/partprices", async (AppDbContext db, ITenantContext t, string? part, string? onDate, string? vieName, DateTime? dateEffectFrom, DateTime? dateEffectTo) =>
        {
            var q = db.PartPrices.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(part)) q = q.Where(p => p.PartCode.Contains(part.ToUpper()));
            // #681 PARITY FrmPartPriceSearch (MstPart_PriceGet2GetPaging): txtVieName lá»c tĂªn PT, dedDateEffectFrom/To lá»c DateEffect.
            if (!string.IsNullOrWhiteSpace(vieName)) q = q.Where(p => p.PartName != null && p.PartName.Contains(vieName));
            if (dateEffectFrom is not null) q = q.Where(p => p.EffectiveDate >= dateEffectFrom);
            if (dateEffectTo is not null) q = q.Where(p => p.EffectiveDate <= dateEffectTo);
            var rows = await q.OrderBy(p => p.PartCode).ThenByDescending(p => p.EffectiveDate).Take(1000).Select(p => new
            { p.Id, p.PartCode, p.PartName, p.Price, p.VAT, p.PriceVAT, p.EffectiveDate, p.Status, p.Remark, p.IsActive,   // #295 Â§12
              p.UpdatedAt, p.CreatedDate, p.CreatedBy, p.LogLUDateTime, p.LogLUBy }).ToListAsync();   // #1339 Â§12
            // #1509: echo 5 cá»™t tá»« `ser_mst_part` (join master) â€” nguá»“n tráº£ kĂ¨m `pp.*`.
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

        // ===== đŸ”´ #1510 `Ser_Mst_PartPrice_Get_ID_Date` (LIVE, `BizCarSv.Inventory.cs:1367`, WS `HTCWSCarSv/WSCarSv.asmx.cs:25015`) =====
        // Nguá»“n SELECT `pp.*` tá»« `Ser_Inv_PartPrice pp left join Ser_MST_Part part ON pp.partid = part.partid`,
        //   lá»c theo `pp.PartID` (list) Â· `part.DealerCode` (list) Â· `pp.DateEffect` (list) Â· `pp.IsActive` (list).
        // â ï¸ Tham sá»‘ `strPartCodePattern` CĂ“ trong chá»¯ kĂ½ nhÆ°ng KHĂ”NG cĂ³ clause nĂ o dĂ¹ng nĂ³ (bĂ i há»c #540 â€” tham sá»‘ CHáº¾T).
        // â ï¸ Nguá»“n KHĂ”NG `ORDER BY` â‡’ Mini sáº¯p tÆ°á»ng minh theo `PartCode` rá»“i `EffectiveDate` cho á»•n Ä‘á»‹nh.
        // GREP TRÆ¯á»C: Mini cĂ³ `/api/partprices` (GET chung) nhÆ°ng KHĂ”NG cĂ³ route nĂ o port hĂ m nĂ y â‡’ GAP tháº­t.
        app.MapGet("/api/partprices/by-id-date", async (AppDbContext db, ITenantContext t,
            string? partIdList, string? dealerCodeList, string? isActiveList, string? dateEffect) =>
        {
            var q = db.PartPrices.Where(p => p.OrgId == t.OrgId);
            // `pp.PartID` â€” Mini lÆ°u `PartCode` (khoĂ¡ tá»± nhiĂªn) nĂªn tra `ServiceParts` Ä‘á»ƒ láº¥y PartID tÆ°Æ¡ng á»©ng.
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
            if (string.IsNullOrWhiteSpace(dto.PartCode)) return Results.BadRequest(new { error = "Cáº§n PartCode." });
            // đŸ”´ #256: `Views/Inventory/FrmPartPriceImport.cs:125` â€” guard **Sá»NG** (khĂ¡c `FrmImportPart` bá»‹ comment):
            //   `if (this.regex.IsMatch(strPartCode)) ShowWarningMsgBox(MSG_WARNING_KEYSPE_PARTCODE)`
            //   md5 `3874df4a` â€” KHá»P 2 mĂ¡y.
            if (HasSpecialChar(dto.PartCode.Trim()))
                return Results.BadRequest(new { error = "MĂ£ phá»¥ tĂ¹ng khĂ´ng Ä‘Æ°á»£c phĂ©p chá»©a cĂ¡c kĂ½ tá»± Ä‘áº·c biá»‡t" });
            if (dto.EffectiveDate is null) return Results.BadRequest(new { error = "Cáº§n EffectiveDate." });
            var code = dto.PartCode.Trim().ToUpperInvariant();
            var ed = dto.EffectiveDate.Value.Date;
            var p = await db.PartPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == code && x.EffectiveDate == ed);
            var isNew1084 = p is null;
            if (p is null) { p = new PartPrice { OrgId = t.OrgId, PartCode = code, EffectiveDate = ed }; db.PartPrices.Add(p); }
            p.PartName = dto.PartName; p.Price = dto.Price; p.VAT = dto.VAT; p.PriceVAT = Math.Round(dto.Price * (1 + dto.VAT / 100m), 2);
            p.Status = dto.Status ?? "1";
            // #295: hai cá»™t RIĂNG cá»§a nguá»“n â€” `IsActive` máº·c Ä‘á»‹nh "1" (báº­t), KHĂ”NG suy tá»« `Status`.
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


        // ===== đŸ”´ #30084 `Ser_Mst_PartPrice_Update` (LIVE, `BizCarSv.Inventory.cs:742`, WS `HTCWSCarSv/WSCarSv.asmx.cs:25711`) =====
        // Nguá»“n tra theo `PartPriceID` (khoĂ¡ ká»¹ thuáº­t) rá»“i ghi `PartID/Price/DateEffect/Remark/IsActive/LogLUDateTime/LogLUBy`
        //   â€” KHĂC `POST /api/partprices` á»Ÿ trĂªn, vá»‘n upsert theo khoĂ¡ tá»± nhiĂªn `(PartCode, EffectiveDate)` nĂªn KHĂ”NG
        //   thá»ƒ Ä‘á»•i `EffectiveDate` cá»§a má»™t dĂ²ng Ä‘Ă£ cĂ³ (Ä‘á»•i ngĂ y = táº¡o dĂ²ng Má»I, dĂ²ng cÅ© bá» láº¡i â€” sai nghÄ©a "update").
        // Nguá»“n UI (`FrmPartPriceCreate.cs:216-316`, nhĂ¡nh `b_isUpdate`) luĂ´n giá»¯ `txtPartCode` readonly khi sá»­a â‡’ khĂ´ng
        //   Ä‘á»•i `PartID` thá»±c táº¿ dĂ¹ hĂ m biz nháº­n tham sá»‘ Ä‘Ă³ â€” Mini giá»¯ nguyĂªn PartCode, chá»‰ sá»­a Price/EffectiveDate/
        //   Remark/IsActive (Ä‘Æ¡n giáº£n hoĂ¡ cĂ³ chá»§ Ä‘Ă­ch, khĂ´ng máº¥t hĂ nh vi quan sĂ¡t Ä‘Æ°á»£c tá»« UI tháº­t).
        // Guard nguá»“n (`FrmPartPriceCreate.cs:284-288`): trÆ°á»›c khi lÆ°u, tra láº¡i má»‘c giĂ¡ ACTIVE cĂ¹ng `PartID`+`DateEffect`
        //   Má»I â€” náº¿u Ä‘Ă£ cĂ³ dĂ²ng khĂ¡c (PartPriceID khĂ¡c) trĂ¹ng â‡’ "ThĂ´ng tin giĂ¡ bĂ¡n Ä‘Ă£ tá»“n táº¡i trĂªn há»‡ thá»‘ng".
        app.MapPost("/api/partprices/{id:long}/update", async (long id, PartPriceUpdateByIdDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var p = await db.PartPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (p is null) return Results.NotFound(new { error = "PartPrice not found" });
            var newDate = dto.EffectiveDate.Date;
            if (newDate != p.EffectiveDate)
            {
                var dup = await db.PartPrices.AnyAsync(x => x.OrgId == t.OrgId && x.Id != id && x.PartCode == p.PartCode
                    && x.EffectiveDate == newDate && x.IsActive == "1");
                if (dup) return Results.BadRequest(new { error = "ThĂ´ng tin giĂ¡ bĂ¡n Ä‘Ă£ tá»“n táº¡i trĂªn há»‡ thá»‘ng" });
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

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
            if (type.Length < 1) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n SalesType." });
            var group = (dto.SalesGroupType ?? "").Trim();
            if (group.Length < 1) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n SalesGroupType." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstDealerSalesTypeNotMatch", message = "FlagActive chá»‰ nháº­n 0/1." });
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


        // ===== GĂ¡n VĂ™NG THá» TRÆ¯á»œNG cho Ä‘áº¡i lĂ½ (Mst_Dealer_UpdateMRKAMCode â€” port 1:1
        // `Mst_Dealer_UpdateMRKAMCode_New20181115`, 2010.HTC BizHTC.Marketing.cs:12035).
        // TWIN: WSHTC.cs:37369 vĂ  WSHTC.64:50350. =====
        // Nguá»“n chá»‰ ghi ÄĂNG Má»˜T cá»™t `MRKAMCode` cá»§a `Mst_Dealer` (alColumnEffective chá»‰ cĂ³ cá»™t nĂ y),
        // sau khi kiá»ƒm Ä‘áº¡i lĂ½ tá»“n táº¡i vĂ  vĂ¹ng thá»‹ trÆ°á»ng tá»“n táº¡i (`MRK_Mst_AreaMarket_CheckDB`).
        app.MapPost("/api/dealers/update-mrkamcode", async (DealerMrkamCodeDto dto, AppDbContext db, ITenantContext t) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim();
            var code = (dto.MRKAMCode ?? "").Trim();
            var row = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer);
            if (row is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ Ä‘áº¡i lĂ½ {dealer}." });
            // #5556 â€” Guard nguá»“n: vĂ¹ng thá»‹ trÆ°á»ng pháº£i tá»“n táº¡i trong MRK_Mst_AreaMarket.
            if (!await db.MrkMstAreaMarkets.AnyAsync(x => x.OrgId == t.OrgId && x.MRKAMCode == code))
                return Results.BadRequest(new { error = $"VĂ¹ng thá»‹ trÆ°á»ng {code} khĂ´ng tá»“n táº¡i." });
            row.MRKAMCode = code;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.DealerCode, row.MRKAMCode });
        }).RequireAuthorization();


        app.MapPost("/api/seqcommon/get", async (SeqCommonDto dto, AppDbContext db, ITenantContext t) =>
        {
            var type = (dto.SequenceType ?? "").Trim();
            if (!seqMap.TryGetValue(type, out var map))
                return Results.BadRequest(new { error = $"Loáº¡i mĂ£ khĂ´ng há»£p lá»‡. Cho phĂ©p: {string.Join(", ", seqMap.Keys)}." });

            // Nguá»“n mÆ°á»£n IDENTITY cá»§a SQL Server; á»Ÿ Ä‘Ă¢y tÄƒng bá»™ Ä‘áº¿m theo tĂªn báº£ng Seq_* tÆ°Æ¡ng á»©ng.
            var counter = await db.SeqCounters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SeqTableName == map.Table);
            if (counter is null)
            {
                counter = new SeqCounter { OrgId = t.OrgId, SeqTableName = map.Table, LastValue = 0 };
                db.SeqCounters.Add(counter);
            }
            counter.LastValue += 1;
            await db.SaveChangesAsync();

            // MĂ£ ngĂ y {3}: kĂ½ tá»±[nÄƒm-2010] + kĂ½ tá»±[thĂ¡ng] + kĂ½ tá»±[ngĂ y] trĂªn báº£ng 36 kĂ½ tá»±.
            const string enc = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
            var now = DateTime.Now;
            var yIdx = now.Year - 2010; // TConst.BizMix.Default_RootYear
            if (yIdx < 0 || yIdx >= enc.Length)
                return Results.BadRequest(new { error = $"NÄƒm {now.Year} náº±m ngoĂ i báº£ng mĂ£ 36 kĂ½ tá»± cá»§a nguá»“n." });
            var dateCode = $"{enc[yIdx]}{enc[now.Month]}{enc[now.Day]}";

            var seq = counter.LastValue % map.MaxSeq; // đŸ”´ láº¥y DÆ¯ â€” mĂ£ quay vĂ²ng khi vÆ°á»£t ngÆ°á»¡ng
            var code = string.Format(map.Format, dto.ParamPrefix ?? "", seq, dto.ParamPostfix ?? "", dateCode);
            return Results.Ok(new { sequenceType = type, seqTable = map.Table, seq, dateCode, code });
        }).RequireAuthorization();


        // Xem bá»™ Ä‘áº¿m hiá»‡n táº¡i (khĂ´ng cáº¥p sá»‘ má»›i) â€” tiá»‡n cho váº­n hĂ nh, nguá»“n khĂ´ng cĂ³ hĂ m tÆ°Æ¡ng á»©ng.
        app.MapGet("/api/seqcommon", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.SeqCounters.Where(x => x.OrgId == t.OrgId)
                .OrderBy(x => x.SeqTableName).Select(x => new { x.SeqTableName, x.LastValue }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== Master cá»§a module Marketing (port 1:1 cĂ¡c hĂ m `*_Get` trong BizHTC.Marketing.cs:
        // Mst_KPI(7662) Â· Mst_KPIType(7949) Â· MRK_Mst_AreaMarket(11828) Â· Mst_DocType(12238) Â·
        // Mst_EvenType(12490) Â· Mst_Quater(12749) Â· Mst_FileType(13008) Â· Mst_Disbursment(13256) Â·
        // Mst_Doc Get(13515)/Create(13726)/Delete(13904)). TWIN: cáº£ WS 32-bit láº«n 64-bit. =====
        // đŸ”´ Ba master Mst_KPI / Mst_KPIType / MRK_Mst_AreaMarket dĂ¹ng cá»™t cá» tĂªn `FlagAcitve` â€”
        //    SAI CHĂNH Táº¢ NGUYĂN VÄ‚N trong DB nguá»“n (dĂ²ng 7808 / 8080 / 11961). Giá»¯ nguyĂªn, khĂ´ng "sá»­a".
        // ÄĂ¢y lĂ  cĂ¡c master mĂ  nhá»¯ng lÆ°á»£t trÆ°á»›c pháº£i ghi ná»£ vĂ¬ MiniHTC chÆ°a cĂ³
        // (Mst_KPI #112 Â· Mst_Quater #110 Â· Mst_EvenType + Mst_FileType #111).
        // ===== đŸ”´ #329 BĂO CĂO KPI XÆ¯á»NG Dá»CH Vá»¤ (`Report_KPI`) â€” MiniHTC chÆ°a cĂ³ báº£n ghi bĂ¡o cĂ¡o =====
        // Cá»¥m lá»‡ch Lá»N NHáº¤T cá»§a sweep #320 (**44 cá»™t**). TRACE TWIN: WS `:27809` gá»i
        //   `Report_KPICreate_New20221101` (**100 cá»™t**) â‡’ báº£n tráº§n (56 cá»™t) CHáº¾T.
        // â ï¸ Cáº£ hai báº£n náº±m trong `BizCarSv.zzzzCode.cs` â€” tĂªn file gá»£i Ă½ "code rĂ¡c" nhÆ°ng **báº£n LIVE á»Ÿ Ä‘Ă³**.
        //   BĂ i há»c: **Ä‘á»«ng loáº¡i hĂ m theo tĂªn file**, chá»‰ WS má»›i quyáº¿t Ä‘á»‹nh (cĂ¹ng lá»‡ "Ä‘á»«ng loáº¡i theo tĂªn hĂ m").
        // đŸ“Œ Bá» máº·t KPI cá»§a nguá»“n cĂ³ **9 WebMethod**: Create Â· Update Â· Approved Â· Get Â· Get_Real Â· Get_WH Â·
        //   Get_Real_WH Â· Create_AutoAllDealer Â· Create_AutoDealer. LÆ°á»£t nĂ y port **báº£n ghi + Create/Get**;
        //   duyá»‡t (`Approved`) vĂ  hai job tá»± sinh theo Ä‘áº¡i lĂ½ lĂ  **Ná»¢ ÄĂƒ KHAI**.
        // ===== đŸ”´ #5774 Sá»¬A Láº I TWIN #410: trace cÅ© bĂ¡m mĂ n ÄĂƒ CHáº¾T, khĂ´ng pháº£i mĂ n Mini Ä‘ang port =====
        // PhĂ¡t hiá»‡n qua 3 agent Ä‘á»c toĂ n vÄƒn (2026-10-06): khá»‘i `#410` gá»‘c trace `FrmReportDisplay_KPI` â†’
        //   `DBSerReportKPI.RptKPIGet` â†’ báº£ng `Rpt_KPI` (khuĂ´n GJ/BP). NhÆ°ng `FrmMain.cs:583-586` (Cáº¢ `V20` vĂ 
        //   `V20.2023.Release.V2`) CHO THáº¤Y `MDI_ID_REPORTCREATE_KPI`/`REPORTDISPLAY_KPI`/... bá»‹ **COMMENT Háº¾T**
        //   khá»i menu â€” switch-case cĂ²n (`:1374-1390`) nhÆ°ng KHĂ”NG AI CHáº M Tá»I Ä‘Æ°á»£c tá»« UI â‡’ **CHáº¾T**. Menu CĂ’N
        //   Sá»NG duy nháº¥t (`:587`, `MDI_ID_REPORT_KPI_NEW`) má»Ÿ `FrmReportKPI` â€” mĂ n DĂ™NG Báº¢NG `Report_KPI`
        //   (khuĂ´n BDD/SCC/SCD/SCS, ÄĂNG khuĂ´n entity `ReportKpi` Mini Ä‘ang cĂ³ ~90 cá»™t). Twin #410 gá»‘c SAI MĂ€N.
        // TWIN ÄĂNG: `FrmReportKPI.cs:914/919` â†’ `ReportKPIService.cs:83-115` (`Report_KPIGet`) â†’ WS
        //   `Report_KPIGet` (`WSCarSv.asmx.cs:27986`) â†’ biz `Report_KPIGet` (`BizCarSv.zzzzCode.cs:4460`, vá» bá»c)
        //   â†’ **`Report_KPIGet_WithParams_New20221101`** (`:4132-4459`, SQL tháº­t). (`FrmReportKPI` cĂ²n gá»i
        //   `Report_KPIGet_Real_New20221101` á»Ÿ nhĂ¡nh khĂ¡c â€” hĂ m Ä‘Ă³ TĂNH TRá»°C TIáº¾P tá»« Ser_RO/Ser_Engineer/
        //   Ser_Cavity/Mst_Param, KHĂ”NG Ä‘á»¥ng báº£ng `Report_KPI` â€” khĂ´ng Ă¡p dá»¥ng cho entity nĂ y, khĂ´ng port.)
        // Äá»‘i chiáº¿u láº¡i 5 Ä‘iá»ƒm cá»§a twin cÅ© vá»›i TWIN ÄĂNG (xem toĂ n SQL `zzzzCode.cs:4178-4389`):
        //   (a) **Lá»c tráº¡ng thĂ¡i**: cÆ¡ cháº¿ KHĂC â€” form KHĂ”NG truyá»n `Flag.Active="1"` tráº§n, mĂ  truyá»n tháº³ng `""`
        //       (`FrmReportKPI.cs:914/919`) â‡’ `BuildClause` nháº­n chuá»—i rá»—ng, tá»± tráº£ `""` ngay tá»« Ä‘áº§u (khĂ´ng pháº£i
        //       do khĂ´ng khá»›p toĂ¡n tá»­). **Káº¿t quáº£ giá»‘ng nhau**: lá»c tráº¡ng thĂ¡i KHĂ”NG BAO GIá»œ cháº¡y á»Ÿ mĂ n sá»‘ng â€”
        //       khĂ´ng pháº£i bug, mĂ  lĂ  mĂ n chÆ°a tá»«ng cho ngÆ°á»i dĂ¹ng lá»c theo tráº¡ng thĂ¡i. Port giá»¯ nguyĂªn: máº·c Ä‘á»‹nh
        //       KHĂ”NG lá»c (Ä‘Ăºng nguá»“n), `status=...` lĂ  tiá»‡n Ă­ch THĂM cá»§a Mini (nguá»“n UI khĂ´ng cĂ³), `statusFilter`
        //       khĂ´ng cĂ²n Ă½ nghÄ©a phĂ¢n nhĂ¡nh nguá»“n/Mini vĂ¬ chá»‰ cĂ³ 1 hĂ nh vi nguá»“n â€” bá» khá»i API phĂ­a dÆ°á»›i.
        //   (b) Ná»‘i áº©n `mst_Dealer.FlagDealerHTC='1'`: **CĂ“ THáº¬T** á»Ÿ twin Ä‘Ăºng (`:4384`) â€” giá»¯ nguyĂªn hĂ nh vi Mini.
        //   (c) Ná»‘i TRONG áº©n `sys_user` theo `(CreatedBy=UserCode, DealerCode=DealerCode)`: **CĂ“ THáº¬T** á»Ÿ twin Ä‘Ăºng
        //       (`:4380-4382`, cá»™t nguá»“n lĂ  `CreatedBy` khĂ´ng pháº£i `RptBy`) â€” giá»¯ nguyĂªn hĂ nh vi Mini.
        //   (d) âŒ **KHĂ”NG CĂ’N ĂP Dá»¤NG**: twin Ä‘Ăºng KHĂ”NG CĂ“ `order by`/`CAST(RptMonth AS INT)` nĂ o (Ä‘á»c háº¿t SQL
        //       `:4178-4389`, 0 ORDER BY) â€” thĂ¡ng láº¥y báº±ng `CONVERT(INT, SUBSTRING(DateReport,6,2))` trong SELECT,
        //       khĂ´ng pháº£i order-by nĂªn khĂ´ng cĂ³ rá»§i ro "nĂ©m lá»—i cáº£ truy váº¥n". Bug mĂ´ táº£ thuá»™c mĂ n ÄĂƒ CHáº¾T. Viá»‡c
        //       Mini tá»± sáº¯p theo nÄƒm/thĂ¡ng + Ä‘áº©y thĂ¡ng khĂ´ng-pháº£i-sá»‘ xuá»‘ng cuá»‘i lĂ  TIá»†N ĂCH Tá»° THĂM (nguá»“n khĂ´ng
        //       sáº¯p gĂ¬ cáº£) â€” giá»¯ láº¡i vĂ¬ há»£p lĂ½, chá»‰ sá»­a láº¡i báº£n cháº¥t: khĂ´ng pháº£i "tĂ¡i hiá»‡n Ä‘Ăºng nguá»“n".
        //   (e) `.ToUpper()` trong `BuildClause`: **CĂ“ THáº¬T** á»Ÿ twin Ä‘Ăºng (cĂ¹ng `DataUtils.cs:1084`, Ă¡p dá»¥ng khi
        //       lá»c dealer/khĂ¡c) â€” giá»¯ nguyĂªn hĂ nh vi Mini.
        //   (f) `isnull(...,0)` phá»§ má»i chá»‰ tiĂªu sá»‘: **CĂ“ THáº¬T** á»Ÿ twin Ä‘Ăºng (`:4198-4366`) â€” giá»¯ nguyĂªn ghi chĂº.
        //   (g) âŒ **KHĂ”NG CĂ’N ĂP Dá»¤NG**: `strDealerCode` á»Ÿ twin Ä‘Ăºng **ĂP Dá»¤NG ÄĂNG** qua
        //       `strDealerCodeConditionList`/`BuildClause` (`:4392`) â€” KHĂ”NG pháº£i tham sá»‘ cháº¿t. Ghi chĂº "tham sá»‘
        //       cháº¿t" cÅ© sai do bá»‹ gĂ¡n nháº§m tá»« mĂ n khĂ¡c (tháº­t ra `Report_KPIGet_Real` cĂ³ 1 tham sá»‘ cháº¿t khĂ¡c,
        //       `strListShellCode` bá»‹ ghi Ä‘Ă¨ bá»Ÿi config session á»Ÿ `:2628` â€” nhÆ°ng hĂ m Ä‘Ă³ khĂ´ng liĂªn quan báº£ng
        //       `Report_KPI`/entity nĂ y, khĂ´ng Ă¡p dá»¥ng á»Ÿ Ä‘Ă¢y).
        // đŸ“Œ BĂ i há»c: khi 1 cá»¥m WinForm cĂ³ "Create/Display pair" trĂ¹ng tĂªn nhĂ³m, PHáº¢I tá»± kiá»ƒm `FrmMain.cs` cĂ²n
        //   menu-case Sá»NG hay bá»‹ comment-out TRÆ¯á»C khi trace sĂ¢u â€” tĂªn nghe "má»›i hÆ¡n" khĂ´ng Ä‘áº£m báº£o lĂ  báº£n cháº¡y.
        app.MapGet("/api/reportkpis", async (AppDbContext db, ITenantContext t, string? dealer, string? status,
            long? autoId, string? year, string? month) =>
        {
            var qy = db.ReportKpis.Where(x => x.OrgId == t.OrgId);
            if (autoId.HasValue) qy = qy.Where(x => x.Id == autoId.Value);
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(x => x.DealerCode == dealer!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(year)) qy = qy.Where(x => x.RptYear == year!.Trim());
            if (!string.IsNullOrWhiteSpace(month)) qy = qy.Where(x => x.RptMonth == month!.Trim());
            // #5774: mĂ n sá»‘ng (`FrmReportKPI`) luĂ´n truyá»n tráº¡ng thĂ¡i Rá»–NG cho biz â‡’ KHĂ”NG BAO GIá»œ lá»c theo tráº¡ng
            // thĂ¡i á»Ÿ nguá»“n (khĂ´ng pháº£i bug BuildClause nhÆ° twin #410 cÅ© tÆ°á»Ÿng â€” xem comment phĂ­a trĂªn). `status`
            // dÆ°á»›i Ä‘Ă¢y lĂ  TIá»†N ĂCH MINI THĂM (nguá»“n UI khĂ´ng cĂ³ lá»±a chá»n nĂ y), khĂ´ng pháº£i tĂ¡i hiá»‡n hĂ nh vi nguá»“n.
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.Status == status);

            var all = await qy.AsNoTracking().ToListAsync();
            var beforeJoins = all.Count;

            // --- PhĂ©p ná»‘i áº©n 1: chá»‰ Ä‘áº¡i lĂ½ thuá»™c máº¡ng lÆ°á»›i HTC.
            var htcDealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagDealerHTC == "1")
                .Select(d => d.DealerCode).ToListAsync()).ToHashSet();
            var afterDealer = all.Where(x => x.DealerCode != null && htcDealers.Contains(x.DealerCode)).ToList();
            var droppedByDealerFlag = beforeJoins - afterDealer.Count;

            // --- PhĂ©p ná»‘i áº©n 2: ngÆ°á»i láº­p pháº£i cĂ²n trong sys_user VĂ€ váº«n thuá»™c Ä‘Ăºng Ä‘áº¡i lĂ½ Ä‘Ă³.
            var users = await db.SysUsers.Where(u => u.OrgId == t.OrgId)
                .Select(u => new { u.UserCode, u.DealerCode, u.UserName }).ToListAsync();
            var userKey = users.Where(u => u.DealerCode != null)
                .GroupBy(u => u.UserCode + "\u0001" + u.DealerCode)
                .ToDictionary(g => g.Key, g => g.First().UserName);
            var kept = afterDealer.Where(x => x.RptBy != null && x.DealerCode != null
                && userKey.ContainsKey(x.RptBy + "\u0001" + x.DealerCode)).ToList();
            var droppedByAuthorJoin = afterDealer.Count - kept.Count;

            // --- Thá»© tá»± nguá»“n: nÄƒm tÄƒng, rá»“i THĂNG Sáº®P THEO Sá» (nguá»“n CAST(RptMonth AS INT)).
            var nonNumericMonths = kept.Where(x => !int.TryParse((x.RptMonth ?? "").Trim(), out _))
                .Select(x => x.RptMonth).Distinct().ToList();
            var items = kept
                .OrderBy(x => x.RptYear)
                .ThenBy(x => int.TryParse((x.RptMonth ?? "").Trim(), out var mi) ? mi : int.MaxValue)
                .Take(500).Select(x => new
            {
                // #410 Cá»™t dáº«n xuáº¥t do SQL nguá»“n tĂ­nh, khĂ´ng lÆ°u trong báº£ng.
                UserName = x.RptBy != null && x.DealerCode != null
                    && userKey.TryGetValue(x.RptBy + "\u0001" + x.DealerCode, out var un) ? un : null,
                RptMonthText = x.RptMonth == null ? null : "ThĂ¡ng " + x.RptMonth,
                EmployeeNumber = (x.EnginerNumber ?? 0) + (x.AdvisoryNumber ?? 0)
                               + (x.EnginerBP ?? 0) + (x.StaffOrther ?? 0),
                CavityNumber = (x.CavityRONumber ?? 0) + (x.CavityBPNumber ?? 0) + (x.CavityParkingNumber ?? 0),
                x.Id,
                // #403 Â§12 ky bao cao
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
                x.CountPDI,   // #335 Â§12
                x.CountPDIRoRepair,   // #335 Â§12
                x.CountPDILocal,   // #335 Â§12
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
                x.ServiceAmountPDIRoRepair,   // #336 Â§12
                x.ServiceAmountPDILocal,   // #336 Â§12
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
                    ? "Bá»‹ loáº¡i vĂ¬ Ä‘áº¡i lĂ½ KHĂ”NG cĂ³ FlagDealerHTC = '1'. Nguá»“n ná»‘i mst_Dealer kĂ¨m Ä‘iá»u kiá»‡n nĂ y "
                      + "nĂªn bĂ¡o cĂ¡o cá»§a Ä‘áº¡i lĂ½ ngoĂ i máº¡ng lÆ°á»›i HTC tá»“n táº¡i trong báº£ng nhÆ°ng khĂ´ng bao giá» hiá»‡n."
                    : null,
                droppedByAuthorJoin,
                droppedByAuthorJoinNote = droppedByAuthorJoin > 0
                    ? "Bá»‹ loáº¡i vĂ¬ ngÆ°á»i láº­p (RptBy) khĂ´ng cĂ²n trong sys_user, HOáº¶C Ä‘Ă£ chuyá»ƒn sang Ä‘áº¡i lĂ½ khĂ¡c "
                      + "(nguá»“n ná»‘i TRONG theo cáº£ UserCode LáºªN DealerCode). BĂ¡o cĂ¡o váº«n náº±m trong CSDL, chá»‰ lĂ  "
                      + "khĂ´ng ai nhĂ¬n tháº¥y ná»¯a â€” máº¥t dá»¯ liá»‡u lĂºc Äá»ŒC, khĂ´ng pháº£i lĂºc ghi."
                    : null,
                statusFilterApplied = !string.IsNullOrWhiteSpace(status),
                statusFilterNote = "#5774: mĂ n sá»‘ng (`FrmReportKPI`) luĂ´n truyá»n tráº¡ng thĂ¡i Rá»–NG cho biz â‡’ KHĂ”NG "
                    + "BAO GIá»œ lá»c theo tráº¡ng thĂ¡i á»Ÿ nguá»“n tháº­t (khĂ´ng pháº£i bug BuildClause â€” ghi chĂº cÅ© bĂ¡m "
                    + "nháº§m mĂ n `FrmReportDisplay_KPI` Ä‘Ă£ CHáº¾T, bá»‹ comment khá»i menu `FrmMain.cs`). Tham sá»‘ "
                    + "`status` á»Ÿ Ä‘Ă¢y lĂ  tiá»‡n Ă­ch Mini thĂªm, khĂ´ng pháº£i tĂ¡i hiá»‡n lá»±a chá»n nguá»“n (nguá»“n khĂ´ng cĂ³).",
                nonNumericMonths,
                nonNumericMonthNote = nonNumericMonths.Count > 0
                    ? "CĂ³ RptMonth khĂ´ng pháº£i sá»‘. #5774: twin Ä‘Ăºng (`Report_KPIGet_WithParams_New20221101`) KHĂ”NG "
                      + "cĂ³ order-by nĂ o theo RptMonth (láº¥y thĂ¡ng báº±ng CONVERT/SUBSTRING(DateReport) trong SELECT, "
                      + "khĂ´ng sáº¯p) â€” rá»§i ro 'CAST nĂ©m lá»—i cáº£ truy váº¥n' thuá»™c mĂ n ÄĂƒ CHáº¾T, khĂ´ng Ă¡p dá»¥ng á»Ÿ Ä‘Ă¢y. "
                      + "Thá»© tá»± nÄƒm/thĂ¡ng dÆ°á»›i Ä‘Ă¢y lĂ  tiá»‡n Ă­ch Mini tá»± thĂªm (nguá»“n khĂ´ng sáº¯p gĂ¬)."
                    : null,
                derivedComputed = new[] { "EmployeeNumber", "CavityNumber", "RptMonthText", "UserName" },
                derivedNotApplicableNote = "#5774: nguá»“n CĂ“ 9 cá»™t tá»•ng GJ/BP (CountCarGJ/CountCarBP/AmountGJ/"
                    + "AmountBP/AmountService/AmountPart/AmountWork/HourWork) nhÆ°ng chĂºng thuá»™c báº£ng `Rpt_KPI` "
                    + "(khuĂ´n GJ/BP) cá»§a mĂ n `FrmReportCreate_KPI`/`FrmReportDisplay_KPI` â€” cáº·p mĂ n nĂ y bá»‹ COMMENT "
                    + "khá»i menu (`FrmMain.cs:583-586`, cáº£ 2 release TCMotor) â‡’ KHĂ”NG ĂP Dá»¤NG cho entity `ReportKpi` "
                    + "(khuĂ´n báº£ng `Report_KPI` cá»§a mĂ n Sá»NG `FrmReportKPI`). KhĂ´ng ghi ná»£ khung â€” khĂ´ng cĂ³ gĂ¬ Ä‘á»ƒ port.",
                nullFlattenedNote = "Nguá»“n bá»c isnull(...,0) má»i chá»‰ tiĂªu â‡’ NULL vĂ  0 tráº£ vá» GIá»NG Há»†T NHAU. "
                    + "KhĂ¡c biá»‡t NULL-hay-0 giá»¯a lá»‡nh Táº O (#403) vĂ  Sá»¬A (#404) KHĂ”NG nhĂ¬n tháº¥y qua endpoint nĂ y.",
                items,
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #330 DUYá»†T BĂO CĂO KPI (`Report_KPIApproved`, `zzzzCode.cs:1635`) =====
        // đŸ”´ "DUYá»†T" á» ÄĂ‚Y **KHĂ”NG Äá»”I TRáº NG THĂI** â€” chá»‰ Ä‘Ă³ng dáº¥u ngÆ°á»i/thá»i Ä‘iá»ƒm:
        //   `Report_KPICreate` Ä‘Ă£ Ä‘áº·t `Status = Stage.Finished` (**"F"**) **NGAY LĂC Táº O** (`zzzzCode.cs:`1285`);
        //   `Report_KPIApproved` Ä‘áº·t láº¡i **Ä‘Ăºng giĂ¡ trá»‹ Ä‘Ă³** rá»“i ghi `ApprovedDate` / `ApprovedBy` / LogLU*.
        //   â‡’ KhĂ´ng cĂ³ luá»“ng Pendingâ†’Approved cho bĂ¡o cĂ¡o KPI, dĂ¹ tĂªn hĂ m gá»£i Ă½ tháº¿. Port giá»¯ Ä‘Ăºng: khĂ´ng dá»±ng
        //     tráº¡ng thĂ¡i trung gian, chá»‰ Ä‘Ă³ng dáº¥u.
        // â ï¸ KHOĂ tra lĂ  **cáº·p (DealerCode, DateReport)**, KHĂ”NG pháº£i Id.
        // â ï¸ `ApprovedDate` dĂ¹ng `"yyyy-MM-dd HH:mm:ss"` â‡’ **GIá»® GIĂ‚Y** â€” khĂ¡c cĂ¡c má»‘c cá»§a lá»‡nh sá»­a chá»¯a vá»‘n cáº¯t
        //   tá»›i PHĂT (#321/#328). Äá»™ chĂ­nh xĂ¡c thá»i gian **khĂ´ng Ä‘á»“ng nháº¥t** giá»¯a cĂ¡c mĂ n; port theo tá»«ng chá»—.
        app.MapPost("/api/reportkpis/approve", async (ReportKpiApproveDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (dealer.Length == 0 || dto.DateReport is null)
                return Results.BadRequest(new { error = "Cáº§n DealerCode vĂ  DateReport (khoĂ¡ tra cá»§a nguá»“n)." });

            var rows = await db.ReportKpis.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                && x.DateReport == dto.DateReport).ToListAsync();
            if (rows.Count == 0) return Results.NotFound(new { dealer, dto.DateReport });

            var now = DateTime.Now;   // giá»¯ GIĂ‚Y, Ä‘Ăºng nguá»“n
            // #1103 Sá»¬A BUG THáº¬T: nguá»“n `Report_KPIApproved` (zzzzCode.cs:1636) KHĂ”NG cĂ³ tham sá»‘ client cho ngÆ°á»i
            // duyá»‡t â€” cáº£ `ApprovedBy` láº«n `LogLUBy` Ä‘á»u gĂ¡n tá»« `strPartnerUserCode` (actor server). Port cÅ© nháº­n
            // tháº³ng `dto.ApprovedBy` tá»« client, cho phĂ©p client tá»± xÆ°ng lĂ  ai Ä‘Ă£ duyá»‡t.
            var approver1103 = (partnerUserCode ?? "system").Trim();
            foreach (var r in rows)
            {
                r.Status = "F";                 // Stage.Finished â€” vá»‘n Ä‘Ă£ lĂ  "F" tá»« lĂºc táº¡o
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
                note = "Duyá»‡t KPI chá»‰ Ä‘Ă³ng dáº¥u ApprovedDate/ApprovedBy â€” Status Ä‘Ă£ lĂ  \"F\" tá»« lĂºc Táº O, khĂ´ng Ä‘á»•i.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #330 SINH BĂO CĂO KPI Tá»° Äá»˜NG â€” hai job LIVE, **ghi KHĂC Sá» Cá»˜T** =====
        // TRACE TWIN cáº£ hai (WS `:30350` vĂ  `:30418`) rá»“i láº§n tiáº¿p xuá»‘ng hĂ m chĂºng gá»i:
        //   `Report_KPICreate_AutoAllDealer`        (LIVE) â†’ gá»i `Report_KPICreateX`            â‡’ **61 cá»™t**
        //   `Report_KPICreate_AutoDealer_New20221101` (LIVE) â†’ gá»i `Report_KPICreateX_New20221101` â‡’ **105 cá»™t**
        //   (`Report_KPICreate_AutoDealer` báº£n tráº§n KHĂ”NG Ä‘Æ°á»£c WS gá»i â‡’ cháº¿t.)
        // đŸ”´ â‡’ **Cháº¡y job "Táº¤T Cáº¢ Ä‘áº¡i lĂ½" ghi 61 cá»™t; cháº¡y job "Má»˜T Ä‘áº¡i lĂ½" ghi 105 cá»™t â€” cĂ¹ng báº£ng `Report_KPI`.**
        //   BĂ¡o cĂ¡o sinh hĂ ng loáº¡t **thiáº¿u 44 cá»™t** so vá»›i sinh láº». ÄĂ¢y lĂ  báº¥t nháº¥t CĂ“ THáº¬T trong nguá»“n,
        //   khĂ´ng pháº£i port sĂ³t â€” tráº£ cá» `columnSetNote` Ä‘á»ƒ ngÆ°á»i Ä‘á»‘i chiáº¿u tháº¥y ngay.
        //
        // â ï¸ GUARD NGĂ€Y BĂO CĂO (chá»‰ cĂ³ á»Ÿ `AutoAllDealer`):
        //   `if (strDateReport.CompareTo(DateTime.Now.ToString("yyyy-MM-01")) > 0) throw â€¦_InvalidDateReport`
        //   â‡’ **so CHUá»–I**, khĂ´ng pháº£i so ngĂ y: chá»‰ cho sinh bĂ¡o cĂ¡o cho **ká»³ â‰¤ ngĂ y 1 thĂ¡ng hiá»‡n táº¡i**.
        //   Port so chuá»—i y há»‡t Ä‘á»ƒ biĂªn giá»›i trĂ¹ng khá»›p vá»›i nguá»“n.
        app.MapPost("/api/reportkpis/auto", async (ReportKpiAutoDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.DateReport is null) return Results.BadRequest(new { error = "Cáº§n DateReport." });
            var dateStr = dto.DateReport.Value.ToString("yyyy-MM-dd");
            var boundary = DateTime.Now.ToString("yyyy-MM-01");
            // so CHUá»–I Ä‘Ăºng nhÆ° nguá»“n (CompareTo trĂªn chuá»—i "yyyy-MM-dd")
            if (string.CompareOrdinal(dateStr, boundary) > 0)
                return Results.BadRequest(new
                {
                    error = "Ká»³ bĂ¡o cĂ¡o khĂ´ng há»£p lá»‡: chá»‰ sinh cho ká»³ â‰¤ ngĂ y 1 thĂ¡ng hiá»‡n táº¡i.",
                    dateReport = dateStr, boundary,
                });

            // ===== đŸ”´ #335 Lá»ŒC Äáº I LĂ â€” #330 port THIáº¾U Háº²N, Ä‘Ă¢y lĂ  GAP cá»§a chĂ­nh lÆ°á»£t trÆ°á»›c =====
            // Nguá»“n (`ZTemp.cs`, trong cáº£ hai job auto):
            //   `from Mst_Dealer t where t.DealerCode not in ('VN101') -- Äáº¡i lĂ½ idocNet Test`
            //   `and t.FlagActive = '1' and t.FlagDealerHTC = '1'`
            // #330 dĂ¹ng `db.Dealers.Where(d => d.OrgId == t.OrgId)` â€” **khĂ´ng lá»c gĂ¬** â‡’ sáº½ sinh bĂ¡o cĂ¡o KPI cho
            //   Ä‘áº¡i lĂ½ Ä‘Ă£ ngá»«ng hoáº¡t Ä‘á»™ng, Ä‘áº¡i lĂ½ KHĂ”NG thuá»™c HTC, vĂ  cáº£ **Ä‘áº¡i lĂ½ TEST VN101**. Nay vĂ¡ Ä‘á»§ ba Ä‘iá»u kiá»‡n.
            var oneDealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var allDealers = oneDealer.Length == 0;

            var dq = db.Dealers.Where(d => d.OrgId == t.OrgId
                && d.DealerCode != "VN101"          // Ä‘áº¡i lĂ½ idocNet Test â€” nguá»“n loáº¡i Ä‘Ă­ch danh
                && d.FlagActive == "1"
                && d.FlagDealerHTC == "1");
            if (!allDealers) dq = dq.Where(d => d.DealerCode == oneDealer);
            var dealers = await dq.Select(d => d.DealerCode).ToListAsync();

            // ===== đŸ”´ #335 Cá»¬A Sá»” Ká»² BĂO CĂO â€” nguá»“n tĂ­nh tá»« `strDateReport` =====
            //   `strDateFrom = dtimeReport.ToString("yyyy-MM-01")`  (mĂ¹ng 1 cá»§a thĂ¡ng ká»³)
            //   `strDateTo   = dtimeReport.AddMonths(1).ToString("yyyy-MM-01") rá»“i AddDays(-1)` (ngĂ y cuá»‘i thĂ¡ng)
            var rp = dto.DateReport!.Value;
            var dateFrom = new DateTime(rp.Year, rp.Month, 1);
            var dateTo = dateFrom.AddMonths(1).AddDays(-1);

            // ===== đŸ”´ #335 QUáº¦N THá»‚ Lá»†NH Ä‘Æ°á»£c tĂ­nh (`#tbl_Ser_RO`) =====
            //   `and sr.ActualDeliveryDate >= @strDateFrom and sr.ActualDeliveryDate <= @strDateTo`
            //   `and sr.[status] in ('FNS')`
            // â ï¸ Má»‘c lá»c lĂ  **ActualDeliveryDate (giá» giao xe thá»±c táº¿)**, KHĂ”NG pháº£i ngĂ y láº­p lá»‡nh hay
            //   `FinishedDate` â‡’ lá»‡nh hoĂ n táº¥t cuá»‘i thĂ¡ng trÆ°á»›c mĂ  giao xe thĂ¡ng nĂ y thĂ¬ tĂ­nh vĂ o **thĂ¡ng nĂ y**.
            // â ï¸ `'FNS'` lĂ  tá»« vá»±ng cá»§a nguá»“n; MiniHTC dĂ¹ng nhĂ£n `"Finished"` cho cĂ¹ng tráº¡ng thĂ¡i Ä‘Ă³.
            var roIds = await db.RepairOrders
                .Where(r => r.OrgId == t.OrgId && r.Status == "Finished"
                    && r.ActualDeliveryDate != null
                    && r.ActualDeliveryDate >= dateFrom && r.ActualDeliveryDate <= dateTo)
                .Select(r => new { r.Id, r.DealerCode, r.ActualDeliveryDate }).ToListAsync();

            // #336: thĂªm Factor/Price/Vat Ä‘á»ƒ tĂ­nh DOANH THU TIá»€N CĂ”NG, ngoĂ i phĂ¢n loáº¡i Ä‘á»ƒ Äáº¾M LÆ¯á»¢T (#335).
            var items = await db.RoServiceItems.Where(i => i.OrgId == t.OrgId)
                .Select(i => new { i.RoId, i.ROType, i.ExpenseType, i.Factor, i.Price, i.Vat }).ToListAsync();

            // ===== đŸ”´ #336 THAM Sá» ÄÆ N GIĂ CĂ”NG â€” nguá»“n Ä‘á»c `#tbl_Mst_Param` theo `ParamCode` =====
            // `UnitPriceBDN` Â· `UnitPriceSCC` Â· `UnitPriceSCD` Â· `UnitPriceSCS` (Ä‘Ă£ cĂ³ sáºµn trong catalog
            //   `DealerServiceOptCatalog` cá»§a MiniHTC).
            // â ï¸ **BDD dĂ¹ng tham sá»‘ tĂªn BDN**: loáº¡i cĂ´ng viá»‡c lĂ  `BDD` (Báº£o DÆ°á»¡ng) nhÆ°ng Ä‘Æ¡n giĂ¡ tra báº±ng
            //   `UnitPrice**BDN**` (Báº£o DÆ°á»¡ng Nhanh). Lá»‡ch tĂªn CĂ“ THáº¬T trong nguá»“n â€” khĂ´ng pháº£i gĂµ nháº§m á»Ÿ Ä‘Ă¢y.
            var prm = (await db.DealerServiceOptions.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => x.ParamCode).ToDictionary(g => g.Key, g => g.First().ParamValue);
            decimal Prm(string code) => prm.TryGetValue(code, out var v)
                && decimal.TryParse(v, out var d) ? d : 0m;
            var upBDN = Prm("UnitPriceBDN"); var upSCC = Prm("UnitPriceSCC");
            var upSCD = Prm("UnitPriceSCD"); var upSCS = Prm("UnitPriceSCS");

            // ===== đŸ”´ #337 DOANH THU PHá»¤ TĂ™NG =====
            // Danh sĂ¡ch mĂ£ **dáº§u nhá»›t** â€” nguá»“n Ä‘á»c tá»« web.config; á»Ÿ Ä‘Ă¢y lĂ  tham sá»‘ `ListShellCode`.
            var shellCodes = (prm.TryGetValue("ListShellCode", out var sc) ? sc : "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.ToUpperInvariant()).ToHashSet();

            // â ï¸ Nguá»“n `inner join Ser_Mst_Part smp` â‡’ dĂ²ng phá»¥ tĂ¹ng **khĂ´ng cĂ³ trong danh má»¥c** bá»‹ LOáº I khá»i
            //   doanh thu (khĂ´ng pháº£i cá»™ng 0 â€” mĂ  biáº¿n máº¥t). Giá»¯ Ä‘Ăºng: lá»c theo táº­p mĂ£ cĂ³ trong danh má»¥c.
            var partMaster = (await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => p.PartCode).ToListAsync()).ToHashSet();

            var parts = await db.RoPartItems.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.RoId, p.PartCode, p.ExpenseType, p.FlagAccessory,
                    p.Factor, p.NeedQty, p.UnitPrice, p.Vat }).ToListAsync();

            // ===== đŸ”´ #338 DANH Má»¤C KTV vĂ  KHOANG â€” cĂ¹ng Má»˜T vá»‹ tá»« hiá»‡u lá»±c theo ngĂ y =====
            // Nguá»“n (cho cáº£ `Ser_Engineer` láº«n `Ser_Cavity`): `Isactive = '1'` **vĂ ** ba nhĂ¡nh
            //   `(Start is null and Finish is null)`
            //   `or (Start <= @strDateTo and Finish is null)`
            //   `or (Start <= @strDateTo and Finish >= @strDateTo)`
            // đŸ”´ Ngay phĂ­a trĂªn lĂ  **báº£n CÅ¨ bá»‹ comment** dĂ¹ng `@strDateFrom`, kĂ¨m chĂº thĂ­ch
            //   *"20221220. HuongTTT. Ms ÄĂ´ng confirm luáº­t cÅ© lĂ  sai. ÄĂºng lĂ  láº¥y nhá»¯ng KTV cĂ³ NgĂ y báº¯t Ä‘áº§u
            //   trong thĂ¡ng tĂ¬m kiáº¿m"* â‡’ port **báº£n ACTIVE (má»‘c dateTo)**, khĂ´ng port dĂ²ng comment.
            // â ï¸ NhĂ¡nh 3 Ä‘Ă²i `Finish >= dateTo` â‡’ **KTV nghá»‰ giá»¯a thĂ¡ng bá»‹ loáº¡i Háº²N** khá»i ká»³ Ä‘Ă³
            //   (khĂ´ng tĂ­nh theo tá»‰ lá»‡ ngĂ y cĂ´ng). ÄĂ³ lĂ  luáº­t cá»§a nguá»“n, giá»¯ nguyĂªn.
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
                // KhĂ´ng sinh trĂ¹ng ká»³ cho cĂ¹ng Ä‘áº¡i lĂ½.
                if (await db.ReportKpis.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == d
                        && x.DateReport == dto.DateReport)) continue;

                var ro = roIds.Where(r => r.DealerCode == d).Select(r => r.Id).ToHashSet();
                // ===== đŸ”´ #335 CĂCH Äáº¾M: Ä‘áº¿m **Lá»†NH (lÆ°á»£t xe)**, KHĂ”NG Ä‘áº¿m dĂ²ng dá»‹ch vá»¥ =====
                //   `select count(0) from #tbl_Ser_RO q where q.ROID in (select t.ROID from items where â€¦)`
                //   â‡’ má»™t lá»‡nh cĂ³ 5 dĂ²ng SCC váº«n chá»‰ tĂ­nh **1 lÆ°á»£t**. Äáº¿m dĂ²ng dá»‹ch vá»¥ lĂ  SAI.
                //   â‡’ cÅ©ng vĂ¬ tháº¿ `CountSCC` **KHĂ”NG** báº±ng tá»•ng 4 mĂ£ nguá»“n tiá»n: má»™t lá»‡nh vá»«a cĂ³ dĂ²ng
                //     khĂ¡ch tráº£ tiá»n vá»«a cĂ³ dĂ²ng báº£o hĂ nh sáº½ Ä‘Æ°á»£c Ä‘áº¿m á»Ÿ **cáº£ hai**.
                int N(string type, string? exp = null) => items
                    .Where(i => ro.Contains(i.RoId) && i.ROType == type
                        && (exp == null || i.ExpenseType == exp))
                    .Select(i => i.RoId).Distinct().Count();

                // ===== đŸ”´ #336 DOANH THU TIá»€N CĂ”NG theo cáº·p loáº¡iĂ—nguá»“n-tiá»n =====
                //   `SUM(isnull(sri.Factor,0) * isnull(sri.Price,0) * (1 + (sri.VAT * 0.01)))`
                //   â‡’ **ÄĂƒ Gá»’M VAT**; `Factor` lĂ  há»‡ sá»‘ giá» cĂ´ng. KhĂ´ng cĂ³ `distinct`: tĂ­nh Tá»ªNG DĂ’NG dá»‹ch vá»¥
                //     (khĂ¡c nhĂ³m Äáº¾M á»Ÿ #335 vá»‘n `distinct` theo lá»‡nh) â€” hai nhĂ³m chá»‰ tiĂªu, hai Ä‘Æ¡n vá»‹.
                decimal A(string type, string exp) => items
                    .Where(i => ro.Contains(i.RoId) && i.ROType == type && i.ExpenseType == exp)
                    .Sum(i => i.Factor * i.Price * (1m + i.Vat * 0.01m));

                var aBDD = A("BDD", "ROREPAIR") + A("BDD", "LOCAL");
                var aSCC = A("SCC", "ROREPAIR") + A("SCC", "ROWARRANTY") + A("SCC", "ROINSURANCE") + A("SCC", "LOCAL");
                var aSCD = A("SCD", "ROREPAIR") + A("SCD", "ROWARRANTY") + A("SCD", "ROINSURANCE") + A("SCD", "LOCAL");
                var aSCS = A("SCS", "ROREPAIR") + A("SCS", "ROWARRANTY") + A("SCS", "ROINSURANCE") + A("SCS", "LOCAL");

                // ===== đŸ”´ #336 GIá»œ CĂ”NG = DOANH THU Ă· ÄÆ N GIĂ CĂ”NG (khĂ´ng pháº£i giá» báº¥m mĂ¡y) =====
                //   `case when UnitPriceX = 0 then 0 else Round(round(<doanh thu>, 0) / UnitPriceX, 1) end`
                //   â ï¸ LĂ m trĂ²n **HAI BÆ¯á»C**: doanh thu vá» 0 sá»‘ láº» TRÆ¯á»C khi chia, thÆ°Æ¡ng vá» 1 sá»‘ láº».
                //   â ï¸ ÄÆ¡n giĂ¡ = 0 â‡’ tráº£ 0, KHĂ”NG chia (guard chia-cho-khĂ´ng cá»§a nguá»“n).
                decimal WH(decimal amount, decimal unitPrice) => unitPrice == 0m ? 0m
                    : Math.Round(Math.Round(amount, 0, MidpointRounding.AwayFromZero) / unitPrice, 1,
                        MidpointRounding.AwayFromZero);
                var whBDN = WH(aBDD, upBDN); var whSCC = WH(aSCC, upSCC);
                var whSCD = WH(aSCD, upSCD); var whSCS = WH(aSCS, upSCS);

                // ===== đŸ”´ #336 Sá» NGĂ€Y LĂ€M VIá»†C â€” chĂº thĂ­ch nguá»“n MĂ‚U THUáºªN vá»›i code =====
                //   ChĂº thĂ­ch: *"Báº±ng tá»•ng sá»‘ ngĂ y **táº¡o RO** trong thĂ¡ng"*
                //   Code:      `group by t.DealerCode, t.**ActualDeliveryFormatDate**` rá»“i Ä‘áº¿m nhĂ³m
                //   â‡’ thá»±c cháº¥t lĂ  **sá»‘ ngĂ y CĂ“ GIAO XE** phĂ¢n biá»‡t, KHĂ”NG pháº£i ngĂ y táº¡o lá»‡nh.
                //     Port theo **CODE** (lá»‡: nguá»“n sá»± tháº­t lĂ  cĂ¢u lá»‡nh Ä‘ang cháº¡y, khĂ´ng pháº£i chĂº thĂ­ch).
                var workDayQty = roIds.Where(r => r.DealerCode == d && r.ActualDeliveryDate != null)
                    .Select(r => r.ActualDeliveryDate!.Value.Date).Distinct().Count();

                // ===== đŸ”´ #338 Äáº¾M KTV / KHOANG theo Ä‘áº¡i lĂ½, rá»“i ra giá» cĂ´ng hĂ nh chĂ­nh vĂ  cĂ¡c tá»‰ lá»‡ =====
                int NE(string type) => engineers.Count(e => e.DealerCode == d && e.IsEngineer == type);
                int NC(string type) => cavities.Count(c => c.DealerCode == d && c.CavityType == type);

                // A.I â€” sá»‘ lÆ°á»£ng nhĂ¢n sá»± theo vai trĂ² (Ä‘áº¿m tá»« danh má»¥c, KHĂ”NG do ngÆ°á»i dĂ¹ng khai).
                var advisoryNumber = NE("CVDV");     // cá»‘ váº¥n dá»‹ch vá»¥
                var enginerNumber = NE("SCC");       // KTV sá»­a chá»¯a chung

                // A.II â€” sá»‘ khoang theo loáº¡i. MĂ£ loáº¡i khoang: BDN Â· SCC Â· KHAC Â· KD (Ä‘á»“ng) Â· KS (sÆ¡n) Â· BS (buá»“ng sÆ¡n).
                var cavMaintain = NC("BDN"); var cavRO = NC("SCC"); var cavOther = NC("KHAC");
                var cavCopper = NC("KD"); var cavBP = NC("KS"); var cabinetPaint = NC("BS");

                // A.I â€” bá»‘n vai trĂ² cĂ²n láº¡i. Báº£y mĂ£ `IsEngineer` cá»§a nguá»“n phá»§ Ä‘á»§ á»Ÿ Ä‘Ă¢y:
                //   CVDV (cá»‘ váº¥n) Â· BDN Â· SCC Â· KTVD (Ä‘á»“ng) Â· KTVS (sÆ¡n) Â· NVPT (phá»¥ tĂ¹ng) Â· KHAC.
                var serviceTechQty = NE("BDN");      // KTV báº£o dÆ°á»¡ng nhanh
                var enginerBP = NE("KTVD");          // KTV Ä‘á»“ng
                var paintingTechQty = NE("KTVS");    // KTV sÆ¡n
                var sparePartsStaff = NE("NVPT");    // nhĂ¢n viĂªn phá»¥ tĂ¹ng
                var staffOrther = NE("KHAC");        // nhĂ¢n viĂªn khĂ¡c (rá»­a xe, thu ngĂ¢nâ€¦)

                // A.IV.2 â€” giá» cĂ´ng HĂ€NH CHĂNH = (sá»‘ KTV 4 loáº¡i) Ă— sá»‘ ngĂ y lĂ m viá»‡c Ă— 8.
                // â ï¸ Nguá»“n cĂ³ **HAI cĂ´ng thá»©c cÅ© bá»‹ comment** dĂ¹ng táº­p loáº¡i KTV khĂ¡c háº³n
                //   (KTVD/KTVS/NVPT/KHAC, vĂ  má»™t báº£n Ä‘áº¿m theo KHOANG) â€” chá»‰ port báº£n **Ä‘ang cháº¡y**:
                //   `BDN + SCC + KTVD + KTVS`.
                var ktvCount = NE("BDN") + NE("SCC") + NE("KTVD") + NE("KTVS");
                var workHourQty = (decimal)ktvCount * workDayQty * 8m;

                // Tá»‰ lá»‡ â€” máº«u chung: `<tá»­> / <máº«u1> / <máº«u2>`, lĂ m trĂ²n 1 sá»‘ láº»,
                //   guard `khi máº«u nĂ o = 0 thĂ¬ tráº£ 0` (khĂ´ng chia).
                // Máº«u Má»˜T máº«u sá»‘ (nguá»“n: `case when <máº«u> = 0 then 0 else Round(tá»­/máº«u, 1) end`).
                decimal Ratio1(decimal num, decimal den) =>
                    den == 0m ? 0m : Math.Round(num / den, 1, MidpointRounding.AwayFromZero);

                decimal Ratio(decimal num, decimal den1, decimal den2) =>
                    den1 == 0m || den2 == 0m ? 0m
                    : Math.Round(num / den1 / den2, 1, MidpointRounding.AwayFromZero);

                // ===== đŸ”´ #337 DOANH THU PHá»¤ TĂ™NG theo nguá»“n tiá»n =====
                //   `SUM(isnull(Factor,0) * isnull(Quantity,0) * isnull(Price,0) * (1 + VAT*0.01))`
                //   â ï¸ CĂ´ng thá»©c phá»¥ tĂ¹ng cĂ³ **THĂM `Quantity`** so vá»›i cĂ´ng thá»©c tiá»n cĂ´ng (#336) â€”
                //     tiá»n cĂ´ng chá»‰ `Factor Ă— Price Ă— (1+VAT)`. Bá»‘n thá»«a sá»‘, khĂ´ng pháº£i ba.
                //   Bá»™ lá»c chung: `ExpenseType = <mĂ£>` **vĂ ** `FlagAccessory = '0'` (loáº¡i phá»¥ kiá»‡n)
                //     **vĂ ** `PartCode NOT IN <danh sĂ¡ch dáº§u nhá»›t>` **vĂ ** cĂ³ trong danh má»¥c phá»¥ tĂ¹ng.
                decimal PA(string exp) => parts
                    .Where(p => ro.Contains(p.RoId) && p.ExpenseType == exp
                        && p.FlagAccessory == "0"
                        && !shellCodes.Contains(p.PartCode.ToUpperInvariant())
                        && partMaster.Contains(p.PartCode))
                    .Sum(p => p.Factor * p.NeedQty * p.UnitPrice * (1m + p.Vat * 0.01m));

                // đŸ”´ NHĂ“M Dáº¦U NHá»T Lá»ŒC **KHĂC Háº²N** bá»‘n nhĂ³m trĂªn: chá»‰ `PartCode IN <danh sĂ¡ch>` â€”
                //   **KHĂ”NG** lá»c `ExpenseType`, **KHĂ”NG** lá»c `FlagAccessory`. Báº¥t Ä‘á»‘i xá»©ng CĂ“ THáº¬T trong nguá»“n
                //   â‡’ má»™t dĂ²ng dáº§u nhá»›t lĂ  phá»¥ kiá»‡n, hoáº·c thuá»™c nguá»“n tiá»n báº¥t ká»³, váº«n Ä‘Æ°á»£c cá»™ng vĂ o Ä‘Ă¢y.
                var paShell = parts
                    .Where(p => ro.Contains(p.RoId)
                        && shellCodes.Contains(p.PartCode.ToUpperInvariant())
                        && partMaster.Contains(p.PartCode))
                    .Sum(p => p.Factor * p.NeedQty * p.UnitPrice * (1m + p.Vat * 0.01m));

                db.ReportKpis.Add(new ReportKpi
                {
                    OrgId = t.OrgId, DealerCode = d, DateReport = dto.DateReport,

                    // #337 doanh thu phá»¥ tĂ¹ng â€” nguá»“n `round(..., 0)` khi ghi ra bĂ¡o cĂ¡o.
                    PartAmountRoRepair = Math.Round(PA("ROREPAIR"), 0, MidpointRounding.AwayFromZero),
                    PartAmountRoWarranty = Math.Round(PA("ROWARRANTY"), 0, MidpointRounding.AwayFromZero),
                    PartAmountRoInsurance = Math.Round(PA("ROINSURANCE"), 0, MidpointRounding.AwayFromZero),
                    PartAmountLocal = Math.Round(PA("LOCAL"), 0, MidpointRounding.AwayFromZero),
                    PartAmountShell = Math.Round(paShell, 0, MidpointRounding.AwayFromZero),

                    // #336 doanh thu tiá»n cĂ´ng â€” 18 cáº·p, Ä‘Ăºng bá»™ mĂ  `Report_KPICreateX_New20221101` ghi.
                    ServiceAmountBDDRoRepair = A("BDD", "ROREPAIR"), ServiceAmountBDDLocal = A("BDD", "LOCAL"),
                    ServiceAmountSCCRoRepair = A("SCC", "ROREPAIR"), ServiceAmountSCCRoWarranty = A("SCC", "ROWARRANTY"),
                    ServiceAmountSCCRoInsurance = A("SCC", "ROINSURANCE"), ServiceAmountSCCLocal = A("SCC", "LOCAL"),
                    ServiceAmountSCDRoRepair = A("SCD", "ROREPAIR"), ServiceAmountSCDRoWarranty = A("SCD", "ROWARRANTY"),
                    ServiceAmountSCDRoInsurance = A("SCD", "ROINSURANCE"), ServiceAmountSCDLocal = A("SCD", "LOCAL"),
                    ServiceAmountSCSRoRepair = A("SCS", "ROREPAIR"), ServiceAmountSCSRoWarranty = A("SCS", "ROWARRANTY"),
                    ServiceAmountSCSRoInsurance = A("SCS", "ROINSURANCE"), ServiceAmountSCSLocal = A("SCS", "LOCAL"),
                    ServiceAmountSPKRoRepair = A("SPK", "ROREPAIR"), ServiceAmountSPKLocal = A("SPK", "LOCAL"),
                    ServiceAmountPDIRoRepair = A("PDI", "ROREPAIR"), ServiceAmountPDILocal = A("PDI", "LOCAL"),

                    // #336 giá» cĂ´ng quy tá»« doanh thu + tá»•ng giá» cĂ´ng cĂ³ tĂ­nh phĂ­ (= tá»•ng 4 nhĂ³m).
                    WorkHourBDNQty = whBDN, WorkHourSCCQty = whSCC,
                    WorkHourSCDQty = whSCD, WorkHourSCSQty = whSCS,
                    WorkHourFeeQty = whBDN + whSCC + whSCD + whSCS,
                    WorkDayQty = workDayQty,

                    // #338 nhĂ¢n sá»± / khoang / giá» cĂ´ng hĂ nh chĂ­nh.
                    AdvisoryNumber = advisoryNumber, EnginerNumber = enginerNumber,
                    CavityMaintainNumber = cavMaintain, CavityRONumber = cavRO, CavityOtherNumber = cavOther,
                    CavityCopperNumber = cavCopper, CavityBPNumber = cavBP, CabinetPaintNumber = cabinetPaint,
                    WorkHourQty = workHourQty,

                    // #338 tá»‰ lá»‡ khai thĂ¡c â€” lÆ°á»£t xe / nguá»“n lá»±c / ngĂ y.
                    // #339 sá»‘ lÆ°á»£ng nhĂ¢n sá»± theo vai trĂ².
                    ServiceTechnicianQty = serviceTechQty, EnginerBP = enginerBP,
                    PaintingTechnicianQty = paintingTechQty, SparePartsStaff = sparePartsStaff,
                    StaffOrther = staffOrther,

                    // ===== đŸ”´ #339 CHá»¤P Láº I THAM Sá» vĂ o chĂ­nh báº£n bĂ¡o cĂ¡o =====
                    // Nguá»“n ghi tháº³ng `SerProfitRate`/`PartProfitRate`/`UnitPrice*` vĂ o `Report_KPI`.
                    // â‡’ BĂ¡o cĂ¡o giá»¯ **áº£nh chá»¥p** tham sá»‘ táº¡i thá»i Ä‘iá»ƒm sinh; sá»­a tham sá»‘ sau Ä‘Ă³ **khĂ´ng**
                    //   lĂ m Ä‘á»•i bĂ¡o cĂ¡o cÅ©. Nhá» váº­y má»›i truy ngÆ°á»£c Ä‘Æ°á»£c vĂ¬ sao giá» cĂ´ng thĂ¡ng trÆ°á»›c ra tháº¿.
                    SerProfitRate = Prm("SerProfitRate"), PartProfitRate = Prm("PartProfitRate"),
                    UnitPriceBDN = upBDN, UnitPriceSCC = upSCC, UnitPriceSCD = upSCD, UnitPriceSCS = upSCS,

                    // #339 doanh thu tiá»n cĂ´ng bĂ¬nh quĂ¢n Ä‘áº§u KTV â€” má»—i loáº¡i chia cho ÄĂNG vai trĂ² cá»§a nĂ³.
                    RevenuePerKTVBDN = Ratio1(aBDD, serviceTechQty),
                    RevenuePerKTVSCC = Ratio1(aSCC, enginerNumber),
                    RevenuePerKTVSCD = Ratio1(aSCD, enginerBP),
                    RevenuePerKTVSCS = Ratio1(aSCS, paintingTechQty),

                    // #339 nÄƒng suáº¥t xÆ°á»Ÿng = giá» cĂ´ng CĂ“ TĂNH PHĂ / giá» cĂ´ng HĂ€NH CHĂNH.
                    ServiceProductivity = Ratio1(whBDN + whSCC + whSCD + whSCS, workHourQty),
                    // #339 sá»‘ khoang BDN+SCC trĂªn má»—i KTV BDN+SCC.
                    CavityQtyPerEngineerBDNSCC = Ratio1(cavMaintain + cavRO, serviceTechQty + enginerNumber),

                    CarPerAdviserDay = Ratio(ro.Count, advisoryNumber, workDayQty),
                    CountBDDPerCavityMaintain = Ratio(N("BDD"), cavMaintain, workDayQty),
                    CountSCCPerCavityRO = Ratio(N("SCC"), cavRO, workDayQty),
                    CountSCDPerCavityCopper = Ratio(N("SCD"), cavCopper, workDayQty),
                    CountSCSPerCavityBP = Ratio(N("SCS"), cavBP, workDayQty),
                    CountSCSPerCabinetPaint = Ratio(N("SCS"), cabinetPaint, workDayQty),
                    Status = "F",                       // nguá»“n Ä‘áº·t Finished ngay lĂºc táº¡o
                    CreatedBy = dto.CreatedBy,

                    // I. Tá»•ng sá»‘ lÆ°á»£t xe dá»‹ch vá»¥ = Ä‘áº¿m TOĂ€N Bá»˜ lá»‡nh trong ká»³ (khĂ´ng lá»c theo loáº¡i).
                    CountCarService = ro.Count,

                    // 1. Báº£o dÆ°á»¡ng â€” chá»‰ cĂ³ ROREPAIR vĂ  LOCAL (khĂ´ng cĂ³ báº£o hĂ nh/báº£o hiá»ƒm).
                    CountBDD = N("BDD"), CountBDDRoRepair = N("BDD", "ROREPAIR"), CountBDDLocal = N("BDD", "LOCAL"),
                    // 2. Sá»­a chá»¯a chung â€” Ä‘á»§ bá»‘n nguá»“n tiá»n.
                    CountSCC = N("SCC"), CountSCCRoRepair = N("SCC", "ROREPAIR"),
                    CountSCCRoWarranty = N("SCC", "ROWARRANTY"), CountSCCRoInsurance = N("SCC", "ROINSURANCE"),
                    CountSCCLocal = N("SCC", "LOCAL"),
                    // 3. Sá»­a chá»¯a Ä‘á»“ng.
                    CountSCD = N("SCD"), CountSCDRoRepair = N("SCD", "ROREPAIR"),
                    CountSCDRoWarranty = N("SCD", "ROWARRANTY"), CountSCDRoInsurance = N("SCD", "ROINSURANCE"),
                    CountSCDLocal = N("SCD", "LOCAL"),
                    // 4. Sá»­a chá»¯a sÆ¡n.
                    CountSCS = N("SCS"), CountSCSRoRepair = N("SCS", "ROREPAIR"),
                    CountSCSRoWarranty = N("SCS", "ROWARRANTY"), CountSCSRoInsurance = N("SCS", "ROINSURANCE"),
                    CountSCSLocal = N("SCS", "LOCAL"),
                    // 5. Phá»¥ kiá»‡n â€” chá»‰ ROREPAIR vĂ  LOCAL.
                    CountSPK = N("SPK"), CountSPKRoRepair = N("SPK", "ROREPAIR"), CountSPKLocal = N("SPK", "LOCAL"),
                    // 6. PDI â€” chá»‰ ROREPAIR vĂ  LOCAL.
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
                // đŸ“Œ #335: Ä‘Ă£ port **nhĂ³m Äáº¾M LÆ¯á»¢T** (25 chá»‰ tiĂªu: tá»•ng lÆ°á»£t xe + 6 tá»•ng theo loáº¡i + 18 cáº·p
                //   loáº¡iĂ—nguá»“n-tiá»n). CĂ¡c nhĂ³m cĂ²n láº¡i cá»§a nguá»“n **CHÆ¯A** port â‡’ khai rĂµ, khĂ´ng nháº­n vÆ¡:
                //   â€“ doanh thu tiá»n cĂ´ng `ServiceAmount*` (SUM FactorĂ—PriceĂ—(1+VAT/100) theo 18 cáº·p)
                //   â€“ giá» cĂ´ng `WorkHour*` (= doanh thu Ă· tham sá»‘ Ä‘Æ¡n giĂ¡ `UnitPrice{BDN,SCC,SCD,SCS}`)
                //   â€“ cĂ¡c tá»‰ lá»‡ /khoang /CVDV /ngĂ y, doanh thu phá»¥ tĂ¹ng, lá»£i nhuáº­n gá»™p
                computedFigures = "counts+amounts+feehours",
                computedGroups = new[]
                {
                    "CountCarService", "Count<Loáº¡i>", "Count<Loáº¡i><Nguá»“nTiá»n>",           // #335
                    "ServiceAmount<Loáº¡i><Nguá»“nTiá»n> (18 cáº·p)",                            // #336
                    "WorkHour{BDN,SCC,SCD,SCS}Qty", "WorkHourFeeQty", "WorkDayQty",       // #336
                    "PartAmount{RoRepair,RoWarranty,RoInsurance,Local,Shell}",            // #337
                    "AdvisoryNumber/EnginerNumber", "Cavity*Number/CabinetPaintNumber",   // #338
                    "WorkHourQty", "CarPerAdviserDay", "Count<Loáº¡i>Per<Khoang>",          // #338
                    "ServiceTechnicianQty/EnginerBP/PaintingTechnicianQty/SparePartsStaff/StaffOrther", // #339
                    "SerProfitRate/PartProfitRate/UnitPrice* (áº£nh chá»¥p tham sá»‘)",         // #339
                    "RevenuePerKTV*", "ServiceProductivity", "CavityQtyPerEngineerBDNSCC",// #339
                },
                // đŸ”´ #338 `CavityParkingNumber`: nguá»“n cĂ³ cá»™t nhÆ°ng **cĂ¢u tĂ­nh Ä‘Ă£ bá»‹ COMMENT**
                //   (`--, (select count(0) â€¦ CavityType='BS') CavityParkingNumber`) â‡’ **luĂ´n rá»—ng trong Má»ŒI
                //   bĂ¡o cĂ¡o**, giá»‘ng há» `Count*Local_SCL` á»Ÿ #335. KhĂ´ng tĂ­nh, vĂ  nĂ³i rĂµ vĂ¬ sao.
                alwaysEmptyInSource = new[] { "CavityParkingNumber" },
                // đŸ”´ #337 Danh sĂ¡ch mĂ£ dáº§u nhá»›t CHÆ¯A khai â‡’ `PartAmountShell` = 0 vĂ  bá»‘n nhĂ³m kia **khĂ´ng loáº¡i**
                //   dáº§u nhá»›t ra, nĂªn bá»‹ cá»™ng dÆ°. Tráº£ cá» Ä‘á»ƒ phĂ¢n biá»‡t "chÆ°a cáº¥u hĂ¬nh" vá»›i "khĂ´ng cĂ³ sá»‘ liá»‡u".
                shellCodeConfigured = shellCodes.Count > 0,
                // CĂ²n láº¡i â€” váº«n CHÆ¯A port, cáº§n dá»¯ liá»‡u MiniHTC hiá»‡n chÆ°a cĂ³:
                //   `WorkHourQty` cáº§n **danh má»¥c KTV theo loáº¡i** (`Ser_Engineer.IsEngineer` âˆˆ BDN/SCC/KTVD/KTVS);
                //   `WorkHourActualQty` cáº§n **phĂºt sá»­a chá»¯a thá»±c táº¿ tá»«ng lá»‡nh** (trá»« thá»i gian táº¡m dá»«ng);
                //   `PartAmount*` cáº§n dĂ²ng phá»¥ tĂ¹ng theo nguá»“n tiá»n; cĂ¡c tá»‰ lá»‡ /khoang /CVDV /ngĂ y Äƒn theo hai cĂ¡i trĂªn.
                // `PartAmountOut` CHÆ¯A port: nguá»“n láº¥y tá»« **phiáº¿u XUáº¤T KHO** (`Ser_Inv_StockOut` + chi tiáº¿t),
                //   khĂ´ng pháº£i dĂ²ng phá»¥ tĂ¹ng cá»§a lá»‡nh; láº¡i lá»c báº±ng `smpt.TypeName <> N'Phá»¥ kiá»‡n'` â€”
                //   **so khá»›p theo TĂN loáº¡i phá»¥ tĂ¹ng**, khĂ´ng theo mĂ£ â‡’ Ä‘á»•i tĂªn danh má»¥c lĂ  há»ng bá»™ lá»c.
                // CĂ²n láº¡i Ä‘á»u cáº§n dá»¯ liá»‡u MiniHTC chÆ°a theo dĂµi: `WorkHourActualQty` (phĂºt sá»­a chá»¯a thá»±c táº¿,
                //   trá»« thá»i gian táº¡m dá»«ng) â€” vĂ  `WorkHourPerCarRO` Äƒn theo nĂ³; `PartAmountOut` (phiáº¿u xuáº¥t kho).
                // CĂ²n láº¡i Ä‘á»u **cháº·n bá»Ÿi dá»¯ liá»‡u**, khĂ´ng pháº£i bá»Ÿi cĂ´ng thá»©c:
                //   `WorkHourActualQty` (phĂºt sá»­a chá»¯a thá»±c táº¿, trá»« táº¡m dá»«ng) â€” vĂ  `WorkHourPerCarRO`,
                //     `LaborProductivity`, `EmploymentRate` Ä‘á»u chia cho nĂ³ nĂªn cĂ¹ng bá»‹ cháº·n;
                //   `PartAmountOut` Â· `ShellAmountOut` Â· `AccessoryAmountOut` Â· `AccessoryAmountAfterVAT`
                //     láº¥y tá»« **phiáº¿u xuáº¥t kho**, vĂ  `RevenuePerAdviser` cá»™ng chĂºng qua `AllPartAmount`
                //     â‡’ tĂ­nh bĂ¢y giá» sáº½ ra sá»‘ **THáº¤P HÆ N thá»±c táº¿**, nĂªn KHĂ”NG tĂ­nh, thĂ  Ä‘á»ƒ trá»‘ng.
                pendingGroups = new[] { "WorkHourActualQty", "WorkHourPerCarRO", "LaborProductivity", "EmploymentRate",
                    "PartAmountOut", "ShellAmountOut", "AccessoryAmountOut", "AccessoryAmountAfterVAT", "RevenuePerAdviser" },
                unitPrices = new { upBDN, upSCC, upSCD, upSCS },
                // đŸ”´ ÄÆ¡n giĂ¡ = 0 â‡’ má»i giá» cĂ´ng cá»§a nhĂ³m Ä‘Ă³ báº±ng 0 (guard cá»§a nguá»“n), KHĂ”NG pháº£i lá»—i tĂ­nh.
                unitPriceMissing = new[] { upBDN, upSCC, upSCD, upSCS }.Count(v => v == 0m),
                // đŸ”´ Nguá»“n ÄĂ“NG Cá»¨NG 0 cho cĂ¡c chá»‰ tiĂªu tĂ¡ch ná»™i bá»™: `, 0 CountSCCLocal_SCL` vĂ 
                //   `, 0 CountSCCLocal_Khac` (láº·p cho BDD/SCD/SCS) â‡’ "sá»‘ lÆ°á»£t sá»­a chá»¯a láº¡i" vĂ  "khĂ¡c
                //   (PDI, xe lÆ°u kho, xe lĂ¡i thá»­)" **luĂ´n báº±ng 0 trong Má»ŒI bĂ¡o cĂ¡o**, khĂ´ng pháº£i do thiáº¿u dá»¯ liá»‡u.
                alwaysZeroInSource = new[] { "Count*Local_SCL", "Count*Local_Khac" },
                columnSetNote = allDealers
                    ? "Nguá»“n: job Táº¤T Cáº¢ Ä‘áº¡i lĂ½ gá»i Report_KPICreateX (61 cá»™t) â€” THIáº¾U 44 cá»™t so vá»›i job má»™t Ä‘áº¡i lĂ½."
                    : "Nguá»“n: job Má»˜T Ä‘áº¡i lĂ½ gá»i Report_KPICreateX_New20221101 (105 cá»™t) â€” bá»™ Ä‘áº§y Ä‘á»§.",
                note = "Guard ká»³ bĂ¡o cĂ¡o so CHUá»–I vá»›i ngĂ y 1 thĂ¡ng hiá»‡n táº¡i, Ä‘Ăºng nhÆ° nguá»“n.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #403 ÄĂNH CHĂNH: nguá»“n CĂ“ guard duy nháº¥t (Ä‘áº¡i lĂ½, nÄƒm, thĂ¡ng) =====
        // TRACE 4 táº§ng cá»§a mĂ n `FrmReportCreate_KPI`: form â†’ `DBSerReportKPI.RptKPICreate` (37 tham sá»‘)
        //   â†’ WS `RptKPICreate` â†’ biz `RptKPICreate` (`BizCarSv.Service.Report.cs:3759`).
        //
        // đŸ”´ ChĂº thĂ­ch cÅ© á»Ÿ Ä‘Ă¢y ghi *"Nguá»“n khĂ´ng cháº·n trÆ°á»ng nĂ o á»Ÿ má»©c biz"* â€” **SAI**. Äá»c biz tháº¥y khá»‘i
        //   `#region //Check` gá»i `CheckExistRptKPIYearMonth(DealerCode, RptYear, RptMonth)`
        //   â‡’ **má»™t Ä‘áº¡i lĂ½ chá»‰ cĂ³ Má»˜T bĂ¡o cĂ¡o KPI cho má»—i cáº·p (nÄƒm, thĂ¡ng)**. Thiáº¿u guard nĂ y thĂ¬ má»—i láº§n
        //     báº¥m Táº¡o láº¡i sinh thĂªm má»™t báº£n trĂ¹ng ká»³, vĂ  má»i bĂ¡o cĂ¡o tá»•ng há»£p Ä‘áº¿m hai láº§n.
        // â ï¸ Nguá»“n gĂ¡n **luĂ´n luĂ´n** nÄƒm cá»™t khung: `DealerCode` Â· `RptYear` Â· `RptMonth` Â· `RptBy` Â· `Status`;
        //   cĂ²n **má»i chá»‰ tiĂªu sá»‘** chá»‰ gĂ¡n khi **khĂ¡c rá»—ng** (`if (!StringUtils.IsEmpty(...))`) â‡’ Ă´ Ä‘á»ƒ trá»‘ng
        //   thĂ nh **NULL**, khĂ´ng pháº£i 0. Giá»¯ Ä‘Ăºng: DTO dĂ¹ng kiá»ƒu nullable, khĂ´ng Ă©p vá» 0.
        // â ï¸ Ghi báº±ng `_dbMain.SaveData("Rpt_KPI", dt_KPI)` â€” **dáº¡ng HAI THAM Sá»**, tá»©c ghi má»i cá»™t cá»§a
        //   DataTable (lá»‡ Ä‘Ă£ Ä‘o á»Ÿ #374/#381), vĂ  chá»‰ ghi trĂªn **DB Main** (khĂ´ng WH/Dealer).
        // ===== đŸ”´ #404 Sá»¬A BĂO CĂO KPI (`RptKPIUpdate`, `Service.Report.cs:4096`) =====
        // CĂ¹ng mĂ n `FrmReportCreate_KPI` vá»›i #403, nhÆ°ng **hai thao tĂ¡c cÆ° xá»­ KHĂC NHAU** á»Ÿ hai Ä‘iá»ƒm:
        //
        // đŸ”´ 1. **GUARD KHĂC NHAU** â€” vĂ  Ä‘Ă¢y lĂ  má»™t lá»— há»•ng cá»§a nguá»“n:
        //    Â· Táº O   dĂ¹ng `CheckExistRptKPIYearMonth(DealerCode, RptYear, RptMonth)` â‡’ **chá»‘ng trĂ¹ng ká»³**.
        //    Â· Sá»¬A   dĂ¹ng `CheckExistRptKPI(strAutoID)` â‡’ **chá»‰ kiá»ƒm báº£n ghi cĂ³ tá»“n táº¡i**.
        //    â‡’ Sá»­a **Ä‘Æ°á»£c phĂ©p dá»i bĂ¡o cĂ¡o sang má»™t ká»³ Ä‘Ă£ cĂ³ bĂ¡o cĂ¡o khĂ¡c** â€” khĂ´ng ai cháº·n. Cá»­a sau Ä‘Ăºng
        //      vĂ o cĂ¡i mĂ  guard lĂºc táº¡o cá»‘ ngÄƒn. Port giá»¯ 1:1 vĂ  **bĂ¡o cá»** khi phĂ¡t hiá»‡n trĂ¹ng ká»³.
        // đŸ”´ 2. **Ă” Äá»‚ TRá»NG mang HAI nghÄ©a tuá»³ THAO TĂC**:
        //    Â· Táº O: chá»‰ gĂ¡n khi khĂ¡c rá»—ng (`14` Ă´) â‡’ Ä‘á»ƒ trá»‘ng thĂ nh **NULL**.
        //    Â· Sá»¬A: `if (IsEmpty(x)) x = TConst.Flag.Inactive` vá»›i `Inactive = "0"` (`26` Ă´)
        //           â‡’ Ä‘á»ƒ trá»‘ng thĂ nh **Sá» 0**.
        //    â‡’ CĂ¹ng má»™t Ă´ trĂªn cĂ¹ng má»™t form: táº¡o xong Ä‘á»ƒ trá»‘ng thĂ¬ cá»™t NULL, sá»­a xong Ä‘á»ƒ trá»‘ng thĂ¬ cá»™t 0.
        //      BĂ¡o cĂ¡o tá»•ng há»£p phĂ¢n biá»‡t NULL vá»›i 0 sáº½ ra hai káº¿t quáº£ khĂ¡c nhau tuá»³ ngÆ°á»i dĂ¹ng báº¥m gĂ¬.
        // â ï¸ `alColumnEffective` cá»§a Sá»¬A **cĂ³ liá»‡t kĂª cá»™t** (khĂ¡c lá»‡nh Táº O dĂ¹ng `SaveData` hai tham sá»‘).
        // ===== đŸ”´ #405 Sá» KPI **THá»°C Táº¾** (`RptKPIGetReal`) â€” vĂ  má»™t Báº¤T Äá»’NG MĂƒ HOĂ nguy hiá»ƒm =====
        // TRACE (theo lá»‡ #400, Ä‘á»c thĂ¢n tá»«ng táº§ng): form `FrmReportCreate_KPI` â†’ `DBSerReportKPI.RptKPIGetReal`
        //   â†’ WS `RptKPIGetReal` â†’ biz **`RptKPIGetReal_New20160602`** (`CampaignMarketing/BizCarSv.ZTemp.cs:2438`).
        //   â ï¸ CĂ³ báº£n `RptKPIGetReal` **khĂ´ng háº­u tá»‘** á»Ÿ `Service.Report.cs:4758` â€” **KHĂ”NG pháº£i báº£n LIVE**;
        //     Ä‘á»c nháº§m báº£n Ä‘Ă³ lĂ  chuyá»‡n suĂ½t xáº£y ra á»Ÿ chĂ­nh lÆ°á»£t nĂ y.
        //
        // đŸ”´ **CĂ™NG Má»˜T Cá»˜T, HAI Báº¢NG MĂƒ KHĂC NHAU** trong cĂ¹ng cĂ¢y nguá»“n:
        //   Â· Báº£n LIVE (2016) Ä‘áº¿m nhĂ¢n sá»± báº±ng **Sá»**: `IsEngineer=1` (cá»‘ váº¥n DV) Â· `=2` (KTV) Â· `=3` (KTV Ä‘á»“ng sÆ¡n)
        //     Â· `=4` (nhĂ¢n viĂªn khĂ¡c); vĂ  khoang báº±ng `CavityType=1/2/3`.
        //   Â· CĂ¡c hĂ m má»›i hÆ¡n (vĂ­ dá»¥ `Report_KPIGet_Real_WH_New20221101`, 2022) so cĂ¹ng cá»™t Ä‘Ă³ vá»›i **CHUá»–I**:
        //     `'CVDV'` Â· `'KTVD'` Â· `'KTVS'` Â· `'BDN'` Â· `'SCC'` Â· `'KHAC'` Â· `'NVPT'` (Ä‘o Ä‘Æ°á»£c: 20 chá»— dĂ¹ng sá»‘, 45 chá»— dĂ¹ng chuá»—i).
        //   â‡’ Náº¿u dá»¯ liá»‡u hiá»‡n dĂ¹ng mĂ£ CHá»® thĂ¬ **bá»‘n chá»‰ tiĂªu nhĂ¢n sá»± cá»§a mĂ n KPI luĂ´n báº±ng 0** â€” Ä‘Ăºng kiá»ƒu
        //     'sá»‘ 0 cĂ¢m': bĂ¡o cĂ¡o váº«n cháº¡y, váº«n ra káº¿t quáº£, chá»‰ lĂ  sai.
        // đŸ“Œ MiniHTC lÆ°u mĂ£ CHá»® (`ServiceEngineer.EngineerType`, `Cavity.CavityType`) â‡’ endpoint Ä‘áº¿m theo mĂ£ chá»¯
        //   vĂ  tráº£ kĂ¨m **phĂ¢n bá»‘ mĂ£ thá»±c cĂ³** Ä‘á»ƒ ngÆ°á»i dĂ¹ng tá»± Ä‘á»‘i chiáº¿u, thay vĂ¬ im láº·ng tráº£ 0.
        // ===== đŸ”´ #411 GUARD "Äá»¦ 12 THĂNG" TRÆ¯á»C KHI Káº¾T XUáº¤T â€” kiá»ƒm tra báº±ng **Vá» TRĂ DĂ’NG** =====
        // Nguá»“n: `FrmReportDisplay_KPI.exportToExcelByXML` (`:331`). TrÆ°á»›c khi ghi file, form báº¯t buá»™c
        //   **má»i thĂ¡ng tá»« 1 Ä‘áº¿n thĂ¡ng hiá»‡n táº¡i** cá»§a nÄƒm Ä‘ang xem pháº£i cĂ³ bĂ¡o cĂ¡o KPI Ä‘Ă£ lÆ°u.
        //
        // đŸ”´ CĂ¡ch kiá»ƒm tra **KHĂ”NG tra theo thĂ¡ng, mĂ  tra theo CHá»ˆ Sá» DĂ’NG**:
        //     `if (iMonth != Convert.ToInt16(dt.Rows[iMonth - 1][RptMonth])) { cáº£nh bĂ¡o; return; }`
        //   Tá»©c nĂ³ **giáº£ Ä‘á»‹nh dĂ²ng thá»© i-1 chĂ­nh lĂ  thĂ¡ng i**. Äiá»u Ä‘Ă³ chá»‰ Ä‘Ăºng nhá» `order by t.RptYear,`
        //   `CAST(t.RptMonth AS INT)` á»Ÿ biz (#410) â€” má»™t **phá»¥ thuá»™c ngáº§m giá»¯a hai táº§ng**: Ä‘á»•i ORDER BY cá»§a
        //   truy váº¥n lĂ  guard nĂ y sai ngay, mĂ  khĂ´ng ai sá»­a dĂ²ng nĂ o á»Ÿ form.
        //   â ï¸ Truy váº¥n lá»c theo NÄ‚M láº¥y tá»« Ă´ `txtNam`. Ă” Ä‘Ă³ **Ä‘á»ƒ trá»‘ng** thĂ¬ khĂ´ng cĂ³ má»‡nh Ä‘á» nÄƒm â‡’ dĂ²ng cá»§a
        //     **nhiá»u nÄƒm** trá»™n vĂ o nhau, `Rows[0]` lĂ  thĂ¡ng 1 cá»§a nÄƒm CÅ¨ NHáº¤T â‡’ guard so nháº§m nÄƒm mĂ  váº«n
        //     cĂ³ thá»ƒ **PASS**. Káº¿t xuáº¥t ra file vá»›i dá»¯ liá»‡u nÄƒm khĂ¡c.
        //
        // â ï¸ `catch { cáº£nh bĂ¡o "thĂ¡ng N chÆ°a lÆ°u"; return; }` **nuá»‘t Má»ŒI ngoáº¡i lá»‡**, khĂ´ng riĂªng thiáº¿u dĂ²ng.
        //   Lá»—i Ă©p kiá»ƒu (thĂ¡ng chá»©a chá»¯) cÅ©ng bá»‹ bĂ¡o thĂ nh *"thĂ¡ng N chÆ°a Ä‘Æ°á»£c lÆ°u"* â‡’ **cháº©n Ä‘oĂ¡n sai**,
        //   ngÆ°á»i dĂ¹ng Ä‘i táº¡o láº¡i bĂ¡o cĂ¡o Ä‘Ă£ cĂ³ sáºµn.
        // â ï¸ Má»‘c trĂªn lĂ  `iMonth < GetServerDateTime().Month + 1` â‡’ thĂ¡ng 1..thĂ¡ng HIá»†N Táº I **theo giá» SERVER**,
        //   khĂ´ng theo nÄƒm Ä‘ang xem: xem nÄƒm cÅ© vĂ o thĂ¡ng 3 thĂ¬ chá»‰ Ä‘Ă²i 3 thĂ¡ng, xem vĂ o thĂ¡ng 12 thĂ¬ Ä‘Ă²i 12.
        // â ï¸ Máº«u file cá»©ng á»Ÿ `C://DMSTemp//Tmp.KPI.xml` (`File.Copy`) â€” khĂ´ng cĂ³ máº«u thĂ¬ nĂ©m lá»—i. KhĂ´ng port Ä‘Æ°á»£c.
        app.MapGet("/api/reportkpis/export-check", async (AppDbContext db, ITenantContext t,
            string? dealer, string? year, int? upToMonth) =>
        {
            if (string.IsNullOrWhiteSpace(dealer))
                return Results.BadRequest(new { error = "Thiáº¿u mĂ£ Ä‘áº¡i lĂ½." });

            var y = (year ?? "").Trim();
            var rows = await db.ReportKpis
                .Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer!.Trim().ToUpperInvariant())
                .Select(x => new { x.RptYear, x.RptMonth }).ToListAsync();
            // Ă” nÄƒm Ä‘á»ƒ TRá»NG â‡’ nguá»“n KHĂ”NG lá»c nÄƒm. Giá»¯ 1:1 vĂ  bĂ¡o cá».
            var yearFilterMissing = y.Length == 0;
            if (!yearFilterMissing) rows = rows.Where(x => x.RptYear == y).ToList();

            // Thá»© tá»± nguá»“n (#410): nÄƒm tÄƒng, rá»“i thĂ¡ng theo Sá».
            var ordered = rows
                .OrderBy(x => x.RptYear)
                .ThenBy(x => int.TryParse((x.RptMonth ?? "").Trim(), out var mi) ? mi : int.MaxValue)
                .ToList();

            var last = upToMonth ?? DateTime.Now.Month;   // nguá»“n: thĂ¡ng hiá»‡n táº¡i theo giá» SERVER
            string? firstMissingReason = null;
            int? firstMissingMonth = null;
            for (var m = 1; m <= last; m++)
            {
                // đŸ”´ TRA THEO Vá» TRĂ, Ä‘Ăºng nguá»“n: dĂ²ng thá»© m-1 pháº£i lĂ  thĂ¡ng m.
                if (ordered.Count < m)
                {
                    firstMissingMonth = m; firstMissingReason = "thiáº¿u dĂ²ng á»Ÿ vá»‹ trĂ­ " + (m - 1); break;
                }
                if (!int.TryParse((ordered[m - 1].RptMonth ?? "").Trim(), out var got))
                {
                    firstMissingMonth = m;
                    firstMissingReason = "RptMonth khĂ´ng pháº£i sá»‘ ('" + ordered[m - 1].RptMonth + "') â€” nguá»“n nĂ©m "
                        + "lá»—i Ă©p kiá»ƒu rá»“i BĂO NHáº¦M thĂ nh 'thĂ¡ng chÆ°a lÆ°u'";
                    break;
                }
                if (got != m)
                {
                    firstMissingMonth = m;
                    firstMissingReason = "vá»‹ trĂ­ " + (m - 1) + " Ä‘ang lĂ  thĂ¡ng " + got + ", khĂ´ng pháº£i thĂ¡ng " + m;
                    break;
                }
            }

            var ok = firstMissingMonth == null;
            var yearsPresent = ordered.Select(x => x.RptYear).Distinct().ToList();
            return Results.Ok(new
            {
                dealer, year = y, upToMonth = last, canExport = ok,
                firstMissingMonth, firstMissingReason,
                message = ok ? null : $"Dá»¯ liá»‡u bĂ¡o cĂ¡o KPI cá»§a thĂ¡ng {firstMissingMonth} chÆ°a Ä‘Æ°á»£c lÆ°u.",
                monthsFound = ordered.Select(x => x.RptMonth).ToList(),
                positionalCheckNote = "Nguá»“n KHĂ”NG tra theo thĂ¡ng mĂ  tra theo Vá» TRĂ DĂ’NG (Rows[i-1] pháº£i lĂ  "
                    + "thĂ¡ng i) â€” chá»‰ Ä‘Ăºng nhá» ORDER BY cá»§a biz. Äá»•i ORDER BY lĂ  guard sai ngay, khĂ´ng ai sá»­a form.",
                yearFilterMissing,
                yearFilterMissingNote = yearFilterMissing
                    ? "KHĂ”NG truyá»n nÄƒm â‡’ nguá»“n khĂ´ng lá»c nÄƒm â‡’ dĂ²ng NHIá»€U NÄ‚M trá»™n vĂ o nhau, vá»‹ trĂ­ 0 lĂ  thĂ¡ng 1 "
                      + "cá»§a nÄƒm CÅ¨ NHáº¤T â‡’ guard cĂ³ thá»ƒ PASS nháº§m vĂ  káº¿t xuáº¥t dá»¯ liá»‡u nÄƒm khĂ¡c."
                    : null,
                yearsPresent,
                serverMonthNote = "Má»‘c trĂªn láº¥y theo thĂ¡ng HIá»†N Táº I cá»§a server, khĂ´ng theo nÄƒm Ä‘ang xem: xem nÄƒm "
                    + "cÅ© vĂ o thĂ¡ng 3 thĂ¬ chá»‰ Ä‘Ă²i 3 thĂ¡ng, xem vĂ o thĂ¡ng 12 thĂ¬ Ä‘Ă²i Ä‘á»§ 12.",
                templateNote = "Nguá»“n cĂ²n File.Copy máº«u cá»©ng C://DMSTemp//Tmp.KPI.xml â€” pháº§n dá»±ng file XML khĂ´ng "
                    + "port Ä‘Æ°á»£c sang API.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #432 CHá»T ÄÆ¯á»¢C CĂ‚U Há»I TREO Tá»ª #405: `IsEngineer` lÆ°u **MĂƒ CHá»®**, khĂ´ng pháº£i sá»‘ =====
        // Báº±ng chá»©ng náº±m trong `SerEmployeeGetStatus` (`BizCarSv.Service.cs:12368`) â€” hĂ m náº¡p danh sĂ¡ch nhĂ¢n sá»±
        // cho mĂ n bĂ¡o giĂ¡ lá»‹ch háº¹n (`FrmQuotationApp`, báº£n 2023):
        //     `LEFT JOIN [@strDBName_CommonCenter].[dbo].Mst_Staff ms ON sp.**IsEngineer = ms.StaffCode**`
        //     `SELECT â€¦ ms.StaffName TypeEngineer`
        // â‡’ `IsEngineer` **lĂ  khoĂ¡ ngoáº¡i trá» tá»›i `Mst_Staff.StaffCode`** â€” má»™t **mĂ£ loáº¡i nhĂ¢n sá»±** á»Ÿ danh má»¥c
        //   trung tĂ¢m, vĂ  tĂªn loáº¡i láº¥y tá»« `StaffName`. KhĂ´ng pháº£i cá» sá»‘ 1..4.
        // â‡’ ThĂªm báº±ng chá»©ng tá»« nÆ¡i Gá»ŒI: `FrmQuotationApp` truyá»n tháº³ng chuá»—i `"CVDV"` vĂ o tham sá»‘ `strIsEngineer`.
        //
        // đŸ“Œ **Káº¾T LUáº¬N cho #405/#412**: dá»¯ liá»‡u hiá»‡n dĂ¹ng **mĂ£ chá»¯** â‡’ hĂ m KPI 2016
        //   (`RptKPIGetReal_New20160602`) so `IsEngineer = 1..4` sáº½ **khĂ´ng khá»›p dĂ²ng nĂ o** â‡’ bá»‘n chá»‰ tiĂªu nhĂ¢n sá»±
        //   cá»§a mĂ n KPI **luĂ´n báº±ng 0**. ÄĂ¢y chĂ­nh lĂ  "sá»‘ 0 cĂ¢m" Ä‘Ă£ cáº£nh bĂ¡o á»Ÿ #405 â€” nay cĂ³ cÄƒn cá»©, khĂ´ng cĂ²n lĂ 
        //   giáº£ thuyáº¿t. MiniHTC Ä‘ang Ä‘áº¿m theo mĂ£ chá»¯ â‡’ **Ä‘Ăºng hÆ°á»›ng**; `mappingUnverifiedNote` váº«n giá»¯ vĂ¬ báº£ng Ă¡nh
        //   xáº¡ sá»‘â†’chá»¯ (1â†”CVDVâ€¦) thĂ¬ chÆ°a cĂ³ nguá»“n nĂ o xĂ¡c nháº­n, chá»‰ suy tá»« chĂº thĂ­ch.
        //
        // đŸ”´ **VĂ€ Má»˜T Lá»–I Sá»NG PHĂT HIá»†N KĂˆM** (cĂ¹ng gá»‘c #427/#428 â€” láº§n thá»© BA):
        //   Táº§ng service dá»±ng `strIsEngineerConditionList = "=" + strIsEngineer` â‡’ `"=CVDV"`,
        //   nhÆ°ng biz Ä‘Æ°a nĂ³ vĂ o `SqlUtils.BuildClauseConditionList("and", "sp.IsEngineer", â€¦, "|")` â€”
        //   hĂ m **KHĂ”NG Ä‘á»c toĂ¡n tá»­**, má»i token Ä‘á»u thĂ nh GIĂ TRá» â‡’ SQL thĂ nh `sp.IsEngineer in (N'=CVDV')`
        //   â‡’ **khĂ´ng khá»›p gĂ¬**. NghÄ©a lĂ  danh sĂ¡ch **cá»‘ váº¥n dá»‹ch vá»¥ trĂªn mĂ n bĂ¡o giĂ¡ lá»‹ch háº¹n lĂ  Rá»–NG**.
        //   Ba Ă´ lá»c khĂ¡c cĂ¹ng hĂ m (`EngineerID`, `EngineerNo`, `EngineerName`) Ä‘i qua `BuildClause` nĂªn **cháº¡y Ä‘Ăºng**.
        //
        // đŸ“Œ **Káº¾T QUáº¢ Ă‚M TĂNH Ä‘Ă£ kiá»ƒm**: `strStatus` truyá»n **tráº§n** `"1"` â€” theo lá»‡ #410 tÆ°á»Ÿng cháº¿t cĂ¢m, **nhÆ°ng**
        //   biz **khĂ´ng** Ä‘Æ°a nĂ³ qua `BuildClause` mĂ  tá»± viáº¿t tay `if (strStatusConditionList == "1") â€¦` â‡’ **cháº¡y Ä‘Ăºng**.
        //
        // đŸ”´ **HAI Äá»NH NGHÄ¨A "ÄANG LĂ€M VIá»†C" KHĂC NHAU trong cĂ¹ng há»‡**:
        //   Â· `SerEmployeeGetStatus` (tráº¡ng thĂ¡i "1"): `StartWorkDate is null **or** = ''` **VáºªN TĂNH LĂ€ ÄANG LĂ€M**;
        //   Â· `RptKPIGetReal_New20160602` (#412): Ä‘Ă²i `substring(StartWorkDate,1,7) <= ká»³` â‡’ ngĂ y trá»‘ng **Bá» LOáº I**.
        //   â‡’ NhĂ¢n sá»± chÆ°a khai ngĂ y vĂ o lĂ m **cĂ³ máº·t á»Ÿ mĂ n bĂ¡o giĂ¡ nhÆ°ng biáº¿n máº¥t khá»i KPI**. CĂ¹ng má»™t ngÆ°á»i,
        //     hai mĂ n tráº£ lá»i khĂ¡c nhau cĂ¢u há»i "Ä‘ang lĂ m viá»‡c?".
        // #5822 Bá»” SUNG BA Ă” Lá»ŒC CĂ’N THIáº¾U cá»§a `FrmEmployeeSearch` (`Views/Admin/FrmEmployeeSearch.cs:261`,
        //   `SerEmployeeGetStatus(groupRepair, engineerNo, engineerName, â€¦)`) â€” route nĂ y trÆ°á»›c chá»‰ phá»¥c vá»¥ Ä‘Ăºng
        //   bá»™ tham sá»‘ cá»§a `FrmQuotationApp` (engineerType/status/dealer); CĂ™NG má»™t hĂ m biz, khĂ¡c mĂ n gá»i, khĂ¡c
        //   táº­p tham sá»‘ dĂ¹ng tá»›i â€” khĂ´ng pháº£i route má»›i, chá»‰ thĂªm filter cĂ²n thiáº¿u (Ä‘Ăºng luáº­t "route cĂ³ nhÆ°ng
        //   thiáº¿u filter khĂ´ng pháº£i CHUA_CO").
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

            // Lá»c theo MĂƒ LOáº I NHĂ‚N Sá»° (mĂ£ chá»¯, khoĂ¡ ngoáº¡i tá»›i Mst_Staff.StaffCode).
            var typeQ = (engineerType ?? "").Trim();
            var byType = typeQ.Length == 0 ? all
                : all.Where(e => string.Equals(e.IsEngineer, typeQ, StringComparison.OrdinalIgnoreCase)).ToList();

            // Tráº¡ng thĂ¡i lĂ m viá»‡c â€” nguá»“n tá»± viáº¿t tay SQL, KHĂ”NG qua BuildClause.
            var now = DateTime.Now;
            bool Working(ServiceEngineer e)
                => e.StartWorkDate == null                                   // đŸ”´ ngĂ y trá»‘ng = ÄANG LĂ€M (theo mĂ n nĂ y)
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
                isEngineerIsCodeNote = "CHá»T #405: IsEngineer lĂ  KHOĂ NGOáº I tá»›i Mst_Staff.StaffCode (mĂ£ CHá»®), "
                    + "báº±ng chá»©ng: LEFT JOIN Mst_Staff ms ON sp.IsEngineer = ms.StaffCode, vĂ  mĂ n FrmQuotationApp "
                    + "truyá»n tháº³ng chuá»—i \"CVDV\". â‡’ HĂ m KPI 2016 so IsEngineer = 1..4 KHĂ”NG khá»›p dĂ²ng nĂ o â‡’ bá»‘n "
                    + "chá»‰ tiĂªu nhĂ¢n sá»± cá»§a mĂ n KPI luĂ´n báº±ng 0.",
                sourceTypeFilterBroken = true,
                sourceTypeFilterNote = "Trong NGUá»’N, bá»™ lá»c loáº¡i nhĂ¢n sá»± Há»NG: service dá»±ng \"=CVDV\" rá»“i Ä‘Æ°a vĂ o "
                    + "BuildClauseConditionList (hĂ m KHĂ”NG Ä‘á»c toĂ¡n tá»­) â‡’ SQL thĂ nh sp.IsEngineer in (N'=CVDV') "
                    + "â‡’ khĂ´ng khá»›p gĂ¬ â‡’ danh sĂ¡ch cá»‘ váº¥n dá»‹ch vá»¥ trĂªn mĂ n bĂ¡o giĂ¡ lá»‹ch háº¹n lĂ  Rá»–NG. Ba Ă´ lá»c khĂ¡c "
                    + "cĂ¹ng hĂ m Ä‘i qua BuildClause nĂªn cháº¡y Ä‘Ăºng. ÄĂ¢y lĂ  láº§n thá»© BA cá»§a cĂ¹ng má»™t gá»‘c (#427/#428).",
                statusFilterOkNote = "Káº¾T QUáº¢ Ă‚M TĂNH: strStatus truyá»n tráº§n \"1\" â€” tÆ°á»Ÿng cháº¿t cĂ¢m theo lá»‡ #410, "
                    + "nhÆ°ng biz KHĂ”NG dĂ¹ng BuildClause mĂ  tá»± viáº¿t tay if (strStatusConditionList == \"1\") â‡’ cháº¡y Ä‘Ăºng.",
                noStartDate,
                workingDefinitionConflictNote = "HAI Ä‘á»‹nh nghÄ©a 'Ä‘ang lĂ m viá»‡c' khĂ¡c nhau: mĂ n nĂ y coi "
                    + "StartWorkDate rá»—ng LĂ€ ÄANG LĂ€M; cĂ²n RptKPIGetReal (#412) Ä‘Ă²i StartWorkDate <= ká»³ nĂªn ngĂ y "
                    + "trá»‘ng Bá» LOáº I â‡’ nhĂ¢n sá»± chÆ°a khai ngĂ y vĂ o lĂ m cĂ³ máº·t á»Ÿ mĂ n bĂ¡o giĂ¡ nhÆ°ng biáº¿n máº¥t khá»i KPI.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/reportkpis/real", async (AppDbContext db, ITenantContext t,
            string? dealer, string? year, string? month) =>
        {
            if (string.IsNullOrWhiteSpace(dealer))
                return Results.BadRequest(new { error = "Thiáº¿u mĂ£ Ä‘áº¡i lĂ½." });

            // ===== đŸ”´ #412 ÄĂNH CHĂNH #405: nhĂ¢n sá»± pháº£i Ä‘áº¿m **Táº I THá»œI ÄIá»‚M Cá»¦A Ká»²**, khĂ´ng pháº£i hiá»‡n táº¡i =====
            // Äá»c láº¡i thĂ¢n `RptKPIGetReal_New20160602` (`ZTemp.cs:2438`) cho pháº§n tĂ´i bá» sĂ³t á»Ÿ #405:
            //   `or ((substring(e.StartWorkDate,1,7) <= '@RptMonth' and e.FinishWorkDate is null))`
            //   `or ((substring(e.StartWorkDate,1,7) <= '@RptMonth' and substring(e.FinishWorkDate,1,7) >= '@RptMonth'))`
            //   vĂ  y há»‡t cho khoang vá»›i `StartUseDate`/`FinishUseDate`.
            // â‡’ ÄĂ¢y lĂ  **áº£nh chá»¥p NHĂ‚N Sá»° Cá»¦A THĂNG ÄĂ“**: ngÆ°á»i vĂ o sau ká»³ **khĂ´ng** Ä‘Æ°á»£c tĂ­nh, ngÆ°á»i Ä‘Ă£ nghá»‰
            //   trÆ°á»›c ká»³ **khĂ´ng** Ä‘Æ°á»£c tĂ­nh, ngÆ°á»i cĂ²n lĂ m (`FinishWorkDate is null`) thĂ¬ tĂ­nh.
            // đŸ”´ Báº£n #405 Ä‘áº¿m **toĂ n bá»™ nhĂ¢n sá»± hiá»‡n táº¡i** â‡’ má»Ÿ láº¡i bĂ¡o cĂ¡o KPI cá»§a má»™t ká»³ CÅ¨ sáº½ ra **sá»‘ cá»§a hĂ´m
            //   nay**, khĂ´ng pháº£i sá»‘ cá»§a ká»³ Ä‘Ă³. BĂ¡o cĂ¡o quĂ¡ khá»© **tá»± Ä‘á»•i giĂ¡ trá»‹ theo thá»i gian** â€” sai cĂ¢m.
            // â ï¸ Nguá»“n so báº±ng `substring(...,1,7)` â‡’ **so CHUá»–I `yyyy-MM`**, giá»¯ nguyĂªn cĂ¡ch so Ä‘Ă³.
            // â ï¸ Nguá»“n Ä‘á»‡m sá»‘ 0 cho thĂ¡ng má»™t chá»¯ sá»‘ báº±ng `TConst.Flag.Inactive` â€” má»™t háº±ng tĂªn lĂ  **"Inactive"**
            //   dĂ¹ng lĂ m **kĂ½ tá»± sá»‘ 0**. TĂªn háº±ng nĂ³i má»™t Ä‘áº±ng, cĂ´ng dá»¥ng má»™t náº»o.
            // â ï¸ `strRptYear.Substring(2, 2)` â‡’ nÄƒm dÆ°á»›i 4 kĂ½ tá»± lĂ  **nĂ©m lá»—i**; vĂ  mĂ£ ká»³ ghĂ©p láº¡i (`"2609"`)
            //   Ä‘Æ°á»£c dĂ¹ng Ä‘á»ƒ lá»c `t.rono like '%-@RptYearMonth%'` â€” tá»©c **lá»c ká»³ báº±ng cĂ¡ch bĂ³c chuá»—i Sá» RO**,
            //   khĂ´ng pháº£i báº±ng cá»™t ngĂ y. Äá»•i quy táº¯c Ä‘Ă¡nh sá»‘ RO lĂ  há»ng toĂ n bá»™ bĂ¡o cĂ¡o nĂ y.
            var mm = (month ?? "").Trim();
            if (mm.Length == 1) mm = "0" + mm;              // Ä‘Ăºng nguá»“n: Ä‘á»‡m 0 cho thĂ¡ng má»™t chá»¯ sá»‘
            var yy = (year ?? "").Trim();
            var periodKey = yy.Length == 4 && mm.Length == 2 ? yy + "-" + mm : null;   // "yyyy-MM"
            var yearTooShort = yy.Length > 0 && yy.Length < 4;
            var roYearMonth = yy.Length >= 4 && mm.Length == 2 ? yy.Substring(2, 2) + mm : null;

            // Cá»­a sá»• hiá»‡u lá»±c: báº¯t Ä‘áº§u <= ká»³, VĂ€ (chÆ°a káº¿t thĂºc HOáº¶C káº¿t thĂºc >= ká»³). So CHUá»–I yyyy-MM.
            bool InPeriod(string? start, string? finish)
            {
                if (periodKey == null) return true;                       // khĂ´ng Ä‘á»§ ká»³ â‡’ khĂ´ng lá»c (Ä‘Ăºng nguá»“n)
                var s = (start ?? "");
                if (s.Length < 7 || string.CompareOrdinal(s.Substring(0, 7), periodKey) > 0) return false;
                var f = (finish ?? "");
                if (f.Length < 7) return true;                            // FinishDate is null â‡’ cĂ²n hiá»‡u lá»±c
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

            // ===== đŸ”´ #5876 Â§12 PHáº¦N CĂ’N THIáº¾U Cá»¦A CHĂNH `RptKPIGetReal_New20160602` (ZTemp.cs:2438-2933):
            // #412/#405 chá»‰ port 7 chá»‰ tiĂªu nhĂ¢n sá»±/khoang á»Ÿ trĂªn â€” hĂ m nguá»“n cĂ²n 19 chá»‰ tiĂªu Sá» LÆ¯á»¢T/DOANH THU/GIá»œ
            // CĂ”NG tĂ­nh TRá»°C TIáº¾P tá»« `Ser_RO`+`Ser_ROPartItems`+`Ser_ROServiceItems`+`Ser_Inv_StockOut(Detail)`,
            // lá»c theo `t.rono like '%-@RptYearMonth%'` (giá»‘ng `roYearMonth` Ä‘Ă£ cĂ³ á»Ÿ trĂªn, TĂI DĂ™NG Ä‘Ăºng biáº¿n).
            // Nguá»“n JOIN `ser_mst_part` chá»‰ Ä‘á»ƒ láº¥y `PartCode` â€” MiniHTC lÆ°u PartCode tháº³ng trĂªn dĂ²ng, khĂ´ng cáº§n JOIN.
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

            // #tblCountService nguá»“n: UNION ALL (dĂ²ng phá»¥ tĂ¹ng, dĂ²ng cĂ´ng) rá»“i DISTINCT theo (roId, ExpenseType)
            // â€” ROType/IsReRepair láº¥y tá»« HEADER cá»§a chĂ­nh roId Ä‘Ă³ nĂªn khĂ´ng cáº§n Ä‘Æ°a vĂ o khoĂ¡ distinct riĂªng.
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

            // Danh má»¥c mĂ£ dáº§u nhá»›t Shell (nguá»“n: literal 10 mĂ£ trong SQL, KHĂ”NG pháº£i danh má»¥c tra báº£ng).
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

            // Doanh thu phá»¥ tĂ¹ng sá»­a chá»¯a/dáº§u nhá»›t RO: nguá»“n KHĂ”NG lá»c theo ROType (JOIN tháº³ng #tblserRO, khĂ´ng
            // thĂªm Ä‘iá»u kiá»‡n ro.ROType) â€” Ă¡p dá»¥ng cho Má»ŒI RO trong ká»³, cáº£ GJ láº«n BP.
            decimal PartAmtAnyRoType(IEnumerable<string> codes, bool exclude) =>
                partLines.Where(p => roById.ContainsKey(p.RoId) && (exclude ? !codes.Contains(p.PartCode) : codes.Contains(p.PartCode)))
                    .Sum(p => p.Factor * p.NeedQty * p.UnitPrice * (1 + p.Vat / 100m));

            return Results.Ok(new
            {
                dealer, year, month,
                // Bá»‘n chá»‰ tiĂªu NHĂ‚N Sá»° â€” nguá»“n LIVE Ä‘áº¿m báº±ng sá»‘ 1..4, MiniHTC Ä‘áº¿m báº±ng mĂ£ chá»¯ tÆ°Æ¡ng á»©ng.
                advisoryNumber = NE("CVDV"),
                enginerNumber = NE("KTVD"),
                enginerBP = NE("KTVS"),
                staffOrther = NE("NVPT", "KHAC"),
                // Ba chá»‰ tiĂªu KHOANG â€” nguá»“n LIVE Ä‘áº¿m báº±ng CavityType 1/2/3.
                cavityRONumber = NC("SCC"),
                cavityBPNumber = NC("BS"),
                cavityParkingNumber = NC("KD"),
                // ===== #5876 19 chá»‰ tiĂªu Sá» LÆ¯á»¢T/DOANH THU/GIá»œ CĂ”NG cĂ²n láº¡i cá»§a RptKPIGetReal_New20160602 =====
                // GJ = sá»­a chá»¯a chung (ROType='1') Â· BP = Ä‘á»“ng sÆ¡n (ROType='2').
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
                roNumberFilterAppliedNote = "19 chá»‰ tiĂªu SL/DT/giá» cĂ´ng NĂ€Y lá»c ká»³ báº±ng RONo LIKE '%-<yyMM>%' + "
                    + "StockOutNo LIKE '%-<yyMM>%' (Ä‘Ăºng nguá»“n) â€” KHĂC báº£y chá»‰ tiĂªu nhĂ¢n sá»±/khoang á»Ÿ trĂªn (lá»c theo "
                    + "cá»­a sá»• StartWorkDate/FinishWorkDate, khĂ´ng Ä‘á»¥ng RONo).",
                countDistinctByExpenseTypeNote = "Nguá»“n DISTINCT theo (roId, ExpenseType) rá»“i COUNT(*) â€” má»™t RO cĂ³ "
                    + "NHIá»€U dĂ²ng khĂ¡c ExpenseType (vd vá»«a ROREPAIR vá»«a ROWARRANTY) bá»‹ Ä‘áº¿m vĂ o Cáº¢ HAI chá»‰ tiĂªu, "
                    + "khĂ´ng pháº£i Ä‘áº¿m Ä‘áº§u xe duy nháº¥t. Giá»¯ nguyĂªn hĂ nh vi nĂ y, khĂ´ng tá»± Ă½ thĂªm DISTINCT theo RO.",
                partRevenueScopeNote = "amountPartRO/amountOill KHĂ”NG lá»c theo ROType (nguá»“n JOIN tháº³ng #tblserRO, "
                    + "khĂ´ng thĂªm ro.ROType) â€” tĂ­nh trĂªn Má»ŒI RO khá»›p ká»³, gá»“m cáº£ GJ láº«n BP.",
                oilPartCodeListNote = "Danh sĂ¡ch mĂ£ dáº§u nhá»›t Shell lĂ  LITERAL 10 mĂ£ trong SQL nguá»“n (D001-D008 + "
                    + "0510000441 + 0520000611), khĂ´ng pháº£i danh má»¥c tra báº£ng â€” giá»¯ nguyĂªn literal.",
                // PhĂ¢n bá»‘ mĂ£ THá»°C CĂ“ trong dá»¯ liá»‡u â€” Ä‘á»ƒ Ä‘á»‘i chiáº¿u, khĂ´ng Ä‘oĂ¡n.
                engineerTypeDistribution = engineers.GroupBy(e => e.IsEngineer ?? "(null)")
                    .Select(g => new { code = g.Key, count = g.Count() }).OrderByDescending(x => x.count),
                cavityTypeDistribution = cavities.GroupBy(c => c.CavityType ?? "(null)")
                    .Select(g => new { code = g.Key, count = g.Count() }).OrderByDescending(x => x.count),
                // #412 cĂ¡c cá» vá» Cá»¬A Sá»” HIá»†U Lá»°C theo ká»³
                periodKey, engineersExcludedByPeriod, cavitiesExcludedByPeriod,
                periodScopeNote = periodKey == null
                    ? "KHĂ”NG Ä‘á»§ (nÄƒm 4 chá»¯ sá»‘ + thĂ¡ng) â‡’ khĂ´ng lá»c theo ká»³, Ä‘áº¿m toĂ n bá»™ â€” giá»‘ng nguá»“n khi thiáº¿u tham sá»‘."
                    : "Chá»‰ Ä‘áº¿m nhĂ¢n sá»±/khoang CĂ“ HIá»†U Lá»°C trong ká»³ " + periodKey + " (báº¯t Ä‘áº§u <= ká»³, vĂ  chÆ°a káº¿t "
                      + "thĂºc hoáº·c káº¿t thĂºc >= ká»³). Báº£n #405 Ä‘áº¿m toĂ n bá»™ hiá»‡n táº¡i â‡’ bĂ¡o cĂ¡o ká»³ cÅ© tá»± Ä‘á»•i sá»‘ theo "
                      + "thá»i gian; nay Ä‘Ă£ sá»­a.",
                yearTooShort,
                yearTooShortNote = yearTooShort
                    ? "NÄƒm dÆ°á»›i 4 kĂ½ tá»±: nguá»“n gá»i strRptYear.Substring(2,2) â‡’ NĂ‰M Lá»–I. MiniHTC khĂ´ng nĂ©m, chá»‰ bĂ¡o cá»."
                    : null,
                roYearMonth,
                roNumberFilterNote = "Nguá»“n cĂ²n lá»c ká»³ báº±ng t.rono like '%-<yyMM>%' â€” BĂ“C CHUá»–I Sá» RO chá»© khĂ´ng "
                    + "dĂ¹ng cá»™t ngĂ y. Äá»•i quy táº¯c Ä‘Ă¡nh sá»‘ RO lĂ  há»ng toĂ n bá»™ bĂ¡o cĂ¡o nĂ y. MiniHTC chÆ°a mĂ´ hĂ¬nh hoĂ¡ "
                    + "quy táº¯c Ä‘Ă¡nh sá»‘ RO nĂªn KHĂ”NG Ă¡p bá»™ lá»c Ä‘Ă³ â€” ghi rĂµ thay vĂ¬ giáº£ vá» Ä‘á»§.",
                padConstantNote = "Nguá»“n Ä‘á»‡m 0 cho thĂ¡ng má»™t chá»¯ sá»‘ báº±ng háº±ng TConst.Flag.Inactive â€” háº±ng tĂªn "
                    + "'Inactive' dĂ¹ng lĂ m KĂ Tá»° Sá» 0.",
                encodingConflict = true,
                encodingNote = "CĂ¹ng cá»™t IsEngineer/CavityType: báº£n LIVE (2016) so vá»›i Sá» 1..4, cĂ¡c hĂ m 2022 so vá»›i "
                    + "CHUá»–I (CVDV/KTVD/KTVS/BDN/SCC/KHAC/NVPT). Äo Ä‘Æ°á»£c 20 chá»— dĂ¹ng sá»‘, 45 chá»— dĂ¹ng chuá»—i.",
                zeroRiskNote = "Náº¿u dá»¯ liá»‡u dĂ¹ng mĂ£ CHá»® thĂ¬ bá»‘n chá»‰ tiĂªu nhĂ¢n sá»± cá»§a báº£n LIVE luĂ´n báº±ng 0 â€” bĂ¡o cĂ¡o "
                    + "váº«n cháº¡y, chá»‰ lĂ  sai. Xem *Distribution Ä‘á»ƒ biáº¿t mĂ£ thá»±c táº¿ Ä‘ang cĂ³.",
                mappingUnverifiedNote = "Ănh xáº¡ sá»‘â†’chá»¯ (1â†”CVDV, 2â†”KTVD, 3â†”KTVS, 4â†”NVPT/KHAC; khoang 1â†”SCC, 2â†”BS, "
                    + "3â†”KD) suy tá»« chĂº thĂ­ch nguá»“n, CHÆ¯A Ä‘á»‘i chiáº¿u Ä‘Æ°á»£c vá»›i dá»¯ liá»‡u tháº­t â€” cáº§n nghiá»‡p vá»¥ xĂ¡c nháº­n.",
                liveTwinNote = "Báº£n LIVE lĂ  RptKPIGetReal_New20160602 (ZTemp.cs:2438); báº£n khĂ´ng háº­u tá»‘ á»Ÿ "
                    + "Service.Report.cs:4758 KHĂ”NG pháº£i báº£n WS gá»i.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #1060 BĂO CĂO DASHBOARD Äáº I LĂ THEO KHOáº¢NG NGĂ€Y (`Report_KPIGet_Real_New20221101`) =====
        // KHĂC Háº²N endpoint trĂªn: nguá»“n LIVE `Report_KPIGet_Real_New20221101` (BizCarSv.zzzzCode.cs:2954-4688,
        // _biz gá»i táº¡i WSCarSv.asmx.cs:27137, cá»•ng WS RIĂNG `Report_KPIGet_Real` â€” khĂ´ng pháº£i `RptKPIGetReal`),
        // nháº­n `strDateFrom`/`strDateTo` (khoáº£ng ngĂ y trá»±c tiáº¿p) thay vĂ¬ nÄƒm/thĂ¡ng, vĂ  dĂ¹ng MĂƒ CHá»® luĂ´n (khĂ´ng cĂ³
        // báº¥t nháº¥t sá»‘/chá»¯ nhÆ° báº£n 2016). HĂ m nguá»“n dĂ i ~1734 dĂ²ng, tráº£ HĂ€NG TRÄ‚M cá»™t dashboard (má»¥c La MĂ£ A/B) â€”
        // port TOĂ€N Bá»˜ trong má»™t láº§n lĂ  quĂ¡ lá»›n (Ä‘Ă£ ghi á»Ÿ manifest); lÆ°á»£t nĂ y CHá»ˆ port ÄĂNG A.I "NhĂ¢n sá»±" +
        // A.II "Tá»•ng sá»‘ khoang" (Ä‘á»c ZTemp.cs:3050-3069 cho cá»­a sá»• hiá»‡u lá»±c nhĂ¢n sá»±/khoang, :3621-3641 cho cĂ´ng
        // thá»©c Ä‘áº¿m) â€” cĂ¡c má»¥c A.III trá»Ÿ Ä‘i CHÆ¯A port, ghi rĂµ cá» Ä‘á»ƒ fire sau tiáº¿p tá»¥c Ä‘Ăºng vá»‹ trĂ­.
        app.MapGet("/api/reportkpis/dealerdashboard", async (AppDbContext db, ITenantContext t,
            string? dealer, DateTime? dateFrom, DateTime? dateTo, string? shellCodes) =>
        {
            // #1064: `strListShellCode` cá»§a nguá»“n â€” danh sĂ¡ch mĂ£ phá»¥ tĂ¹ng "dáº§u nhá»›t" do client truyá»n, phĂ¢n
            // cĂ¡ch báº±ng dáº¥u pháº©y (khá»›p quy Æ°á»›c tham sá»‘ danh sĂ¡ch phá»• biáº¿n cá»§a MiniHTC).
            var shellCodeSet = (shellCodes ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => s.ToUpperInvariant()).ToHashSet();
            if (string.IsNullOrWhiteSpace(dealer)) return Results.BadRequest(new { error = "Thiáº¿u mĂ£ Ä‘áº¡i lĂ½." });
            if (dateFrom is null || dateTo is null) return Results.BadRequest(new { error = "Thiáº¿u strDateFrom/strDateTo." });

            // ===== Cá»­a sá»• hiá»‡u lá»±c NHĂ‚N Sá»°/KHOANG (ZTemp.cs:3062-3068/3081-3087) â€” KHĂC endpoint /real á»Ÿ trĂªn:
            //   so `StartWorkDate <= @strDateFrom` (má»‘c Äáº¦U ká»³, khĂ´ng pháº£i cuá»‘i) â€” nghÄ©a lĂ  chá»‰ tĂ­nh ngÆ°á»i/khoang
            //   ÄĂƒ Tá»’N Táº I Tá»ª TRÆ¯á»C ká»³ vĂ  (chÆ°a nghá»‰ HOáº¶C nghá»‰ sau khi ká»³ Ä‘Ă£ káº¿t thĂºc `>= @strDateTo`).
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
            // StartUseDate/FinishUseDate cá»§a Cavity lÆ°u dáº¡ng CHUá»–I (#296) â€” parse best-effort, rá»—ng/khĂ´ng parse
            // Ä‘Æ°á»£c coi nhÆ° null (Ä‘Ăºng nguá»“n: `is null or = ''`).
            DateTime? ParseOrNull(string? s) => DateTime.TryParse(s, out var d) ? d : null;
            var engInWindow = engineers.Where(e => InWindow(e.StartWorkDate, e.FinishWorkDate)).ToList();
            var cavInWindow = cavities.Where(c => InWindow(ParseOrNull(c.StartUseDateTime), ParseOrNull(c.FinishUseDateTime))).ToList();
            int NE(params string[] codes) => engInWindow.Count(e => e.IsEngineer != null && codes.Contains(e.IsEngineer));
            int NC(params string[] codes) => cavInWindow.Count(c => c.CavityType != null && codes.Contains(c.CavityType));

            // ===== #1061 A.III ÄÆ¡n giĂ¡ nhĂ¢n cĂ´ng (ZTemp.cs:3644-3661) â€” tra `#tbl_Mst_Param` (Mst_Param lá»c theo
            // DealerCode, ZTemp.cs:3090-3100), má»—i ParamCode má»™t dĂ²ng, KHĂ”NG group theo gĂ¬ khĂ¡c.
            var paramMap = await db.MstParams.Where(p => p.OrgId == t.OrgId && p.DealerCode == dealer)
                .ToDictionaryAsync(p => p.ParamCode, p => p.ParamValue);
            double ParamF(string code) => paramMap.TryGetValue(code, out var v) && double.TryParse(v, out var d) ? d : 0;
            var unitPriceBDN = ParamF("UnitPriceBDN"); var unitPriceSCC = ParamF("UnitPriceSCC");
            var unitPriceSCD = ParamF("UnitPriceSCD"); var unitPriceSCS = ParamF("UnitPriceSCS");
            // ===== #1061 A.V Tá»· lá»‡ lá»£i nhuáº­n gá»™p (ZTemp.cs:3732-3737) â€” cĂ¹ng cÆ¡ cháº¿ tra Mst_Param.
            var serProfitRate = ParamF("SerProfitRate"); var partProfitRate = ParamF("PartProfitRate");

            // ===== #1062 B.I Tá»•ng sá»‘ lÆ°á»£t xe dá»‹ch vá»¥ (ZTemp.cs:3102-3114/3740-3779) â€” #tbl_Ser_RO lá»c
            // ActualDeliveryDate trong khoáº£ng + Status='FNS'; #tbl_Ser_ROServiceItems join theo ROID láº¥y ROTYpe/
            // ExpenseType. Äáº¿m PHĂ‚N BIá»†T theo RO (khá»›p nguá»“n: `q.ROID in (select t.ROID from ...)`, khĂ´ng Ä‘áº¿m dĂ²ng).
            var rosInPeriod = await db.RepairOrders.Where(r => r.OrgId == t.OrgId && r.DealerCode == dealer
                    && r.Status == "Finished" && r.ActualDeliveryDate >= dateFrom && r.ActualDeliveryDate <= dateTo)
                .Select(r => new { r.Id, r.ActualDeliveryDate, r.StartDate, r.FinishedDate }).ToListAsync();
            var roIdsInPeriod = rosInPeriod.Select(r => r.Id).ToList();
            var roServiceRows = await db.RoServiceItems.Where(s => s.OrgId == t.OrgId && roIdsInPeriod.Contains(s.RoId))
                .Select(s => new { s.RoId, s.ROType, s.ExpenseType, s.Factor, s.Price, s.Vat }).ToListAsync();
            int CountRO(string roType, string? expenseType = null) => roServiceRows
                .Where(s => s.ROType == roType && (expenseType == null || s.ExpenseType == expenseType))
                .Select(s => s.RoId).Distinct().Count();
            // ===== #1063 B.II Tá»•ng doanh thu tiá»n cĂ´ng dá»‹ch vá»¥ (ZTemp.cs:3192-3431 khá»‘i SUM, :3783-3827 tá»•ng há»£p)
            // â€” SUM(isnull(Factor,0)*isnull(Price,0)*(1+VAT*0.01)) theo Tá»ªNG dĂ²ng (khĂ´ng distinct theo RO, khĂ¡c B.I).
            decimal ServiceAmount(string roType, string? expenseType = null) => roServiceRows
                .Where(s => s.ROType == roType && (expenseType == null || s.ExpenseType == expenseType))
                .Sum(s => s.Factor * s.Price * (1 + s.Vat / 100m));

            // ===== #1064 B.III Tá»•ng doanh thu phá»¥ tĂ¹ng, dáº§u nhá»›t (pháº§n 1: PART_* â€” ZTemp.cs:3433-3506, dĂ²ng
            // sá»­a chá»¯a) â€” KHĂC B.II: nhĂ³m THEO ExpenseType (khĂ´ng theo ROType), vĂ  LOáº I mĂ£ "dáº§u nhá»›t"
            // (`smp.PartCode Not in @strListShellCode`) khá»i 4 nhĂ³m ROREPAIR/ROWARRANTY/ROINSURANCE/LOCAL â€”
            // PART_SHELL cá»™ng RIĂNG cho Ä‘Ăºng nhá»¯ng mĂ£ CĂ“ trong danh sĂ¡ch Ä‘Ă³ (`in @strListShellCode`).
            var roPartRows = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && roIdsInPeriod.Contains(p.RoId))
                .Select(p => new { p.PartCode, p.ExpenseType, p.NeedQty, p.Factor, p.UnitPrice, p.Vat, p.FlagAccessory }).ToListAsync();
            decimal PartAmount(string? expenseType, bool shell) => roPartRows
                .Where(p => (expenseType == null || p.ExpenseType == expenseType)
                    && (shell == shellCodeSet.Contains((p.PartCode ?? "").ToUpperInvariant())))
                .Sum(p => p.Factor * p.NeedQty * p.UnitPrice * (1 + p.Vat / 100m));
            var partRoRepair = PartAmount("ROREPAIR", false); var partRoWarranty = PartAmount("ROWARRANTY", false);
            var partRoInsurance = PartAmount("ROINSURANCE", false); var partLocal = PartAmount("LOCAL", false);
            var partShell = PartAmount(null, true);
            // ===== #1067 B.III pháº§n 2a "Doanh thu phá»¥ kiá»‡n" (ZTemp.cs:3168-3190, `#tbl_Ser_ROPartItemsIsAccessory*`)
            // â€” Lá»ŒC `FlagAccessory='1'` (KHĂC PART_* dĂ¹ng `FlagAccessory` máº·c Ä‘á»‹nh â€” khĂ´ng lá»c gĂ¬).
            // â ï¸ Háº°NGâ‰ GIĂ TRá»: cĂ´ng thá»©c KHĂ”NG nhĂ¢n `Factor` (nguá»“n nguyĂªn vÄƒn `Price*Quantity*(1+VAT*0.01)`,
            // khĂ¡c 5 cĂ´ng thá»©c PART_* á»Ÿ trĂªn Ä‘á»u CĂ“ `Factor`) â€” port ÄĂNG dĂ²ng active, khĂ´ng tá»•ng quĂ¡t hoĂ¡.
            var accessoryAmountAfterVAT = roPartRows.Where(p => p.FlagAccessory == "1")
                .Sum(p => p.NeedQty * p.UnitPrice * (1 + p.Vat / 100m));

            // ===== #1068 B.III pháº§n 2b-i "Doanh thu phá»¥ kiá»‡n BĂN RA NGOĂ€I" (ZTemp.cs:3509-3557, `AccessoryAmountOut`)
            // â€” nguá»“n: `Ser_Inv_StockOut` (Status='3'â‰ˆConfirmed, StockOutType='2') INNER JOIN
            // `Ser_Inv_StockOutOrderStockOut` (báº¯t buá»™c phiáº¿u xuáº¥t PHáº¢I sinh tá»« Má»˜T Lá»†NH XUáº¤T, khĂ´ng tĂ­nh phiáº¿u láº»)
            // rá»“i lá»c theo `Ser_MST_PartType.TypeName = N'Phá»¥ kiá»‡n'` (so khá»›p TĂN danh má»¥c, khĂ´ng theo mĂ£).
            // â ï¸ CĂ´ng thá»©c KHĂ”NG nhĂ¢n Factor (giá»‘ng #1067): `Quantity*Price*(1+VAT*0.01)`.
            var stockOutOrderIds = (await db.SerStockOutOrderStockOuts.Where(j => j.OrgId == t.OrgId)
                .Select(j => j.StockOutId).ToListAsync()).ToHashSet();
            var confirmedStockOutIds = await db.ServiceStockOuts.Where(o => o.OrgId == t.OrgId && o.DealerCode == dealer
                    && o.Status == "Confirmed" && o.StockOutType == "2"
                    && o.StockOutDate >= dateFrom && o.StockOutDate <= dateTo && stockOutOrderIds.Contains(o.Id))
                .Select(o => o.Id).ToListAsync();
            var accessoryPartTypeIds = (await db.SerPartTypes.Where(pt => pt.OrgId == t.OrgId && pt.TypeName == "Phá»¥ kiá»‡n")
                .Select(pt => pt.Id.ToString()).ToListAsync()).ToHashSet();
            var accessoryPartCodes = (await db.ServiceParts.Where(p => p.OrgId == t.OrgId
                    && p.PartTypeID != null && accessoryPartTypeIds.Contains(p.PartTypeID!.Value.ToString()))
                .Select(p => p.PartCode).ToListAsync()).ToHashSet();
            var accessoryAmountOut = await db.ServiceStockOutLines.Where(l => l.OrgId == t.OrgId
                    && confirmedStockOutIds.Contains(l.ServiceStockOutId) && accessoryPartCodes.Contains(l.PartCode))
                .SumAsync(l => l.Quantity * l.Price * (1 + l.Vat / 100m));

            // ===== #1069 B.III pháº§n 2b-ii "PartAmountOut"/"ShellAmountOut" (ZTemp.cs:3559-3615) â€” nguá»“n INNER JOIN
            // `Ser_ROPartItems f on t.ROID=f.ROID and t.PartID=f.PartID where f.FlagAccessory='0'`: dĂ²ng xuáº¥t kho
            // CHá»ˆ tĂ­nh khi khá»›p ÄĂNG (RO, PartCode) vá»›i má»™t dĂ²ng phá»¥ tĂ¹ng KHĂ”NG PHáº¢I phá»¥ kiá»‡n cá»§a RO Ä‘Ă³ â€” dĂ²ng
            // khĂ´ng khá»›p bá»‹ LOáº I Háº²N (INNER JOIN, khĂ´ng pháº£i LEFT). Chuá»—i liĂªn káº¿t: StockOut â†’ (junction) â†’
            // StockOutOrder.RONo â†’ RepairOrder.Id â†’ RoPartItems(RoId, PartCode, FlagAccessory).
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

            // ===== #1065 A.IV Sá»‘ giá» lĂ m viá»‡c cá»§a KTV (ZTemp.cs:3663-3727) â€” dĂ¹ng láº¡i `ServiceAmount`/`unitPrice*`
            // Ä‘Ă£ cĂ³ tá»« #1061/#1063 (Ä‘Ăºng Ä‘á» xuáº¥t lesson #460: má»Ÿ rá»™ng, khĂ´ng tĂ­nh láº¡i).
            // 1. Tá»•ng sá»‘ ngĂ y lĂ m viá»‡c = sá»‘ NGĂ€Y (theo lá»‹ch) riĂªng biá»‡t cĂ³ RO giao xe trong ká»³.
            var workDayQty = rosInPeriod.Where(r => r.ActualDeliveryDate.HasValue)
                .Select(r => r.ActualDeliveryDate!.Value.Date).Distinct().Count();
            // 2. Tá»•ng sá»‘ giá» cĂ´ng hĂ nh chĂ­nh = (KTVD+KTVS+NVPT+KHAC) * WorkDayQty * 8.
            var workHourQty = (NE("KTVD") + NE("KTVS") + NE("NVPT") + NE("KHAC")) * workDayQty * 8;
            // 3. Tá»•ng sá»‘ giá» cĂ´ng cĂ³ tĂ­nh phĂ­ = SUM 4 nhĂ³m, má»—i nhĂ³m Round(Round(ServiceAmountNhĂ³m,0)/ÄÆ¡nGiĂ¡, 1),
            //    0 náº¿u Ä‘Æ¡n giĂ¡ = 0 (trĂ¡nh chia 0, Ä‘Ăºng nguá»“n `case when ... = 0 then 0`).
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
            // 4. Tá»•ng sá»‘ giá» cĂ´ng lao Ä‘á»™ng thá»±c táº¿ = Round(SUM(DATEDIFF(MINUTE,StartDate,FinishedDate))/60, 1).
            var workMinuteROQty = rosInPeriod.Where(r => r.StartDate.HasValue && r.FinishedDate.HasValue)
                .Sum(r => (decimal)(r.FinishedDate!.Value - r.StartDate!.Value).TotalMinutes);
            var workHourActualQty = Math.Round(workMinuteROQty / 60m, 1);

            // ===== A.I/A.II/B.I biáº¿n dĂ¹ng chung cho Cáº¢ B.IV láº«n khá»‘i tráº£ vá» (tĂ­nh Má»˜T Láº¦N, Ä‘Ăºng lesson #460).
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

            // ===== #1066 B.IV Quáº£n lĂ½ hoáº¡t Ä‘á»™ng xÆ°á»Ÿng dá»‹ch vá»¥ (ZTemp.cs:3970-4066) â€” 4 cá»™t `CountWorkTime*`
            // nguá»“n HARDCODE 0 (chÆ°a cĂ i cĂ´ng thá»©c, giá»¯ nguyĂªn â€” port dĂ²ng ACTIVE); 16 chá»‰ sá»‘ 5-20 lĂ  Tá»¶ Sá»
            // thuáº§n tuĂ½ trĂªn cĂ¡c giĂ¡ trá»‹ ÄĂƒ TĂNH á»Ÿ A.I-A.V/B.I-B.III (khĂ´ng cáº§n query thĂªm) â€” má»—i tá»· sá»‘ nguá»“n
            // `case when <máº«u sá»‘>=0 then 0 else Round(tá»­/máº«u,1) end` (trĂ¡nh chia 0).
            decimal SafeDiv(decimal numerator, decimal denominator) => denominator == 0 ? 0 : Math.Round(numerator / denominator, 1);
            // â ï¸ AllPartAmount nguá»“n CĂ’N Cá»˜NG PartAmountOut/ShellAmountOut/AccessoryAmountAfterVAT/AccessoryAmountOut
            // (khá»‘i StockOut/phá»¥ kiá»‡n â€” B.III pháº§n 2, CHÆ¯A port) â€” á»Ÿ Ä‘Ă¢y chá»‰ cĂ³ pháº§n "dĂ²ng sá»­a chá»¯a" (B.III pháº§n 1).
            // III. Tá»•ng doanh thu phá»¥ tĂ¹ng, dáº§u nhá»›t â€” Äá»¦ Cáº¢ 8 sá»‘ háº¡ng nguá»“n (ZTemp.cs:3831-3832).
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
                // ===== A.I NhĂ¢n sá»± bá»™ pháº­n dá»‹ch vá»¥, phá»¥ tĂ¹ng (ZTemp.cs:3622-3629) =====
                employeeNumber, advisoryNumber, serviceTechnicianQty, enginerNumber, enginerBP, paintingTechnicianQty, sparePartsStaff, staffOrther,
                // ===== A.II Tá»•ng sá»‘ khoang (ZTemp.cs:3633-3641) =====
                cavityNumber, cavityMaintainNumber, cavityRONumber, cavityOtherNumber, cavityCopperNumber, cavityBPNumber, cabinetPaintNumber, cavityParkingNumber,
                // ===== A.III ÄÆ¡n giĂ¡ nhĂ¢n cĂ´ng =====
                unitPrice = unitPriceBDN + unitPriceSCC + unitPriceSCD + unitPriceSCS,   // Tá»•ng 1+2+3+4
                unitPriceBDN, unitPriceSCC, unitPriceSCD, unitPriceSCS,
                // ===== A.IV Sá»‘ giá» lĂ m viá»‡c cá»§a KTV =====
                workHourKTV = workDayQty + workHourQty + workHourFeeQty + workHourActualQty,   // Tá»•ng 1+2+3+4 (nguyĂªn vÄƒn nguá»“n)
                workDayQty, workHourQty, workHourFeeQty, workHourBDNQty, workHourSCCQty, workHourSCDQty, workHourSCSQty, workHourActualQty,
                // ===== A.V Tá»· lá»‡ lá»£i nhuáº­n gá»™p =====
                profitRate = serProfitRate + partProfitRate,   // Tá»•ng 1+2 (nguyĂªn vÄƒn nguá»“n: "cĂ´ng thá»©c gĂ¢y khĂ³ hiá»ƒu")
                serProfitRate, partProfitRate,
                // ===== B.I Tá»•ng sá»‘ lÆ°á»£t xe dá»‹ch vá»¥ =====
                countCarService, countBDD, countBDDRoRepair, countBDDLocal,
                countSCC, countSCCRoRepair, countSCCRoWarranty, countSCCRoInsurance, countSCCLocal,
                countSCD, countSCDRoRepair, countSCDRoWarranty, countSCDRoInsurance, countSCDLocal,
                countSCS, countSCSRoRepair, countSCSRoWarranty, countSCSRoInsurance, countSCSLocal,
                countPDI, countPDIRoRepair, countPDILocal, countSPK, countSPKRoRepair, countSPKLocal,
                // ===== B.II Tá»•ng doanh thu tiá»n cĂ´ng dá»‹ch vá»¥ =====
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
                // ===== B.III Tá»•ng doanh thu phá»¥ tĂ¹ng, dáº§u nhá»›t (PHáº¦N 1 dĂ²ng sá»­a chá»¯a + PHáº¦N 2a phá»¥ kiá»‡n tá»« RO;
                // PHáº¦N 2b bĂ¡n ra ngoĂ i qua StockOut váº«n CHÆ¯A port, xem notPortedYet) =====
                allPartAmount = Math.Round(allPartAmountTotal),   // III. Tá»•ng â€” Äá»¦ cáº£ 8 sá»‘ háº¡ng nguá»“n
                partAmountNotShell = Math.Round(partRoRepair + partRoWarranty + partRoInsurance + partLocal),
                partAmountRoRepair = Math.Round(partRoRepair), partAmountRoWarranty = Math.Round(partRoWarranty),
                partAmountRoInsurance = Math.Round(partRoInsurance), partAmountLocal = Math.Round(partLocal),
                partAmountShell = Math.Round(partShell),
                accessoryAmountAfterVAT = Math.Round(accessoryAmountAfterVAT),
                accessoryAmountOut = Math.Round(accessoryAmountOut),
                partAmountOut = Math.Round(partAmountOut), shellAmountOut = Math.Round(shellAmountOut),
                // ===== B.IV Quáº£n lĂ½ hoáº¡t Ä‘á»™ng xÆ°á»Ÿng dá»‹ch vá»¥ (4 cá»™t Ä‘áº§u HARDCODE 0 Ä‘Ăºng nguá»“n; 16 chá»‰ sá»‘ sau
                // lĂ  Tá»¶ Sá» suy ra tá»« dá»¯ liá»‡u Ä‘Ă£ tĂ­nh á»Ÿ trĂªn) =====
                countWorkTime = 0, countWorkTime_DBD = 0, countWorkTime_SCC = 0, countWorkTime_SCD = 0, countWorkTime_SCS = 0,
                carPerAdviserDay, workHourPerCarRO, cavityQtyPerEngineerBDNSCC,
                countBDDPerCavityMaintain, countSCCPerCavityRO, countSCDPerCavityCopper, countSCSPerCavityBP, countSCSPerCabinetPaint,
                revenuePerAdviser, revenuePerKTVBDN, revenuePerKTVSCC, revenuePerKTVSCD, revenuePerKTVSCS,
                laborProductivity, serviceProductivity, employmentRate,
                portComplete = "#1069: Äá»¦ 8/8 má»¥c La MĂ£ cá»§a Report_KPIGet_Real_New20221101 (A.I-A.V, B.I-B.IV) â€” "
                    + "port xong toĂ n bá»™ hĂ m nguá»“n ~1734 dĂ²ng qua cĂ¡c fire #1060/#1061/#1062/#1063/#1064/#1065/"
                    + "#1066/#1067/#1068/#1069. 4 cá»™t `CountWorkTime*` giá»¯ HARDCODE 0 Ä‘Ăºng nguá»“n (chÆ°a cĂ i cĂ´ng thá»©c "
                    + "á»Ÿ chĂ­nh nguá»“n, khĂ´ng pháº£i MiniHTC thiáº¿u).",
                liveTwinNote = "Report_KPIGet_Real_New20221101 (zzzzCode.cs:2954) â€” KHĂC Háº²N /api/reportkpis/real "
                    + "(dĂ¹ng RptKPIGetReal_New20160602, nÄƒm/thĂ¡ng). Cá»•ng WS: Report_KPIGet_Real (WSCarSv.asmx.cs:27120).",
            });
        }).RequireAuthorization();


        app.MapPut("/api/reportkpis/{id:long}", async (long id, ReportKpiDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var r = await db.ReportKpis.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (r is null) return Results.NotFound(new { id });

            // Bá»‘n cá»™t khung: Sá»¬A gĂ¡n VĂ” ÄIá»€U KIá»†N (náº±m Ä‘áº§u alColumnEffective cá»§a nguá»“n).
            r.RptYear = dto.RptYear; r.RptMonth = dto.RptMonth; r.RptBy = dto.RptBy;
            if (!string.IsNullOrWhiteSpace(dto.Status)) r.Status = dto.Status;
            if (!string.IsNullOrWhiteSpace(dto.DealerCode)) r.DealerCode = dto.DealerCode;

            // đŸ”´ Ă” Ä‘á»ƒ trá»‘ng â‡’ Sá» 0 (khĂ¡c lá»‡nh Táº O Ä‘á»ƒ NULL). Ăp cho Má»ŒI chá»‰ tiĂªu sá»‘.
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

            // Nguá»“n KHĂ”NG cháº·n trĂ¹ng ká»³ khi sá»­a â€” váº«n lÆ°u, nhÆ°ng ta bĂ¡o ra.
            var periodClash = !string.IsNullOrWhiteSpace(r.DealerCode)
                && !string.IsNullOrWhiteSpace(r.RptYear) && !string.IsNullOrWhiteSpace(r.RptMonth)
                && await db.ReportKpis.AnyAsync(x => x.OrgId == t.OrgId && x.Id != r.Id
                    && x.DealerCode == r.DealerCode && x.RptYear == r.RptYear && x.RptMonth == r.RptMonth);

            // #1104 Sá»¬A BUG THáº¬T: nguá»“n `Report_KPIUpdate` (zzzzCode.cs:1388) ghi `LogLUBy = strPartnerUserCode`
            // (actor server) â€” KHĂ”NG liĂªn quan `RptBy` (cá»™t nghiá»‡p vá»¥ "ngÆ°á»i bĂ¡o cĂ¡o"). Port cÅ© tĂ¡i dĂ¹ng dto.RptBy
            // cho cáº£ cá»™t audit, lĂ m máº¥t dáº¥u váº¿t actor tháº­t khi RptBy khĂ¡c ngÆ°á»i Ä‘ang thao tĂ¡c.
            r.LogLUDateTime = DateTime.Now; r.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                r.Id, r.DealerCode, r.RptYear, r.RptMonth, r.Status,
                figuresCopied = copied, figuresZeroed = zeroed.Count,
                emptyMeansZeroNote = "Khi Sá»¬A, Ă´ Ä‘á»ƒ trá»‘ng thĂ nh Sá» 0 (nguá»“n: `if (IsEmpty(x)) x = Flag.Inactive`, "
                    + "Inactive = \"0\"). KhĂ¡c lá»‡nh Táº O â€” á»Ÿ Ä‘Ă³ Ă´ trá»‘ng Ä‘á»ƒ NULL.",
                periodClash,
                periodClashNote = periodClash
                    ? "Ká»³ nĂ y ÄĂƒ CĂ“ bĂ¡o cĂ¡o khĂ¡c. Nguá»“n KHĂ”NG cháº·n khi sá»­a (guard lĂºc sá»­a chá»‰ kiá»ƒm báº£n ghi tá»“n táº¡i) "
                      + "â‡’ giá»¯ 1:1 vĂ  chá»‰ bĂ¡o cá»; Ä‘Ă¢y lĂ  cá»­a sau vĂ²ng qua guard chá»‘ng trĂ¹ng ká»³ lĂºc táº¡o."
                    : null,
                guardDiffNote = "Táº O dĂ¹ng CheckExistRptKPIYearMonth (chá»‘ng trĂ¹ng ká»³); Sá»¬A dĂ¹ng CheckExistRptKPI "
                    + "(chá»‰ kiá»ƒm tá»“n táº¡i) â€” hai thao tĂ¡c, hai guard khĂ¡c nhau.",
            });
        }).RequireAuthorization();


        app.MapPost("/api/reportkpis", async (ReportKpiDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // đŸ”´ #403 Guard cá»§a nguá»“n: KHĂ”NG cho hai bĂ¡o cĂ¡o cĂ¹ng (Ä‘áº¡i lĂ½, nÄƒm, thĂ¡ng).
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
                        message = "Äáº¡i lĂ½ nĂ y Ä‘Ă£ cĂ³ bĂ¡o cĂ¡o KPI cho ká»³ (nÄƒm, thĂ¡ng) Ä‘Ă³.",
                        dto.DealerCode, dto.RptYear, dto.RptMonth,
                    });
            }

            var r = new ReportKpi
            {
                OrgId = t.OrgId,
                // #403 Â§12 ká»³ bĂ¡o cĂ¡o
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
                // #1105 Sá»¬A BUG THáº¬T: nguá»“n `Report_KPICreate`/`_New20221101` (zzzzCode.cs:956/1151) ghi Cáº¢
                // `CreatedBy` LáºªN `LogLUBy` tá»« `strPartnerUserCode` (actor server) â€” port cÅ© nháº­n `dto.CreatedBy`
                // tá»« client vĂ  bá» sĂ³t háº³n LogLUDateTime/LogLUBy.
                CreatedBy = (partnerUserCode ?? "system").Trim(),
                LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
            };
            db.ReportKpis.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.Id, r.DealerCode, r.DateReport, r.Status });
        }).RequireAuthorization();


        // #5652 â€” Mst_KPI (`BizHTC.Marketing.cs:7589-7835`). Nguá»“n CHá»ˆ cĂ³ Get/CheckDB, khĂ´ng Save/Add â€” master
        // chá»‰ DBA náº¡p (cĂ¹ng máº«u #5556/#5564/#5636/#5644). `Mst_KPI_Get` join sang `Mst_KPIType` láº¥y thĂªm
        // `KPITypeName` â€” cá»™t tháº­t thuá»™c `MstKpiType`, Mini trÆ°á»›c Ä‘Ă¢y thiáº¿u (Ä‘Ă£ bá»• sung, xem `/api/mstkpitypes`).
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


        // #5652 â€” KPITypeName lĂ  cá»™t tháº­t cá»§a Mst_KPIType, Mini trÆ°á»›c Ä‘Ă¢y thiáº¿u (xem comment á»Ÿ /api/mstkpis).
        app.MapGet("/api/mstkpitypes", async (AppDbContext db, ITenantContext t, string? kpiType, string? flagAcitve) =>
        {
            var qy = db.MstKpiTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(kpiType)) qy = qy.Where(x => x.KPIType == kpiType);
            if (!string.IsNullOrWhiteSpace(flagAcitve)) qy = qy.Where(x => x.FlagAcitve == flagAcitve);
            var items = await qy.OrderBy(x => x.KPIType).Select(x => new { x.KPIType, x.KPITypeName, x.FlagAcitve }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #5556 â€” nguá»“n chá»‰ cĂ³ Get/CheckDB, khĂ´ng cĂ³ Save/CRUD riĂªng nĂ o cho master nĂ y (DBA náº¡p trá»±c tiáº¿p).
        app.MapGet("/api/mrkareamarkets", async (AppDbContext db, ITenantContext t, string? mrkamCode, string? flagAcitve) =>
        {
            var qy = db.MrkMstAreaMarkets.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(mrkamCode)) qy = qy.Where(x => x.MRKAMCode == mrkamCode);
            if (!string.IsNullOrWhiteSpace(flagAcitve)) qy = qy.Where(x => x.FlagAcitve == flagAcitve);
            var items = await qy.OrderBy(x => x.MRKAMCode).Select(x => new { x.MRKAMCode, x.MRKAMName, x.FlagAcitve }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Nguá»“n sáº¯p xáº¿p theo `Seq`, khĂ´ng theo mĂ£.
        app.MapGet("/api/mstdoctypes", async (AppDbContext db, ITenantContext t, string? docType) =>
        {
            var qy = db.MstDocTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(docType)) qy = qy.Where(x => x.DocType == docType);
            var items = await qy.OrderBy(x => x.Seq).Select(x => new { x.DocType, x.Seq }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #5644 â€” Mst_EvenType (`BizHTC.Marketing.cs:12438-12647`). Nguá»“n CHá»ˆ cĂ³ `_Get` (select `met.*`) +
        // `_CheckDB` (dĂ¹ng lĂ m guard FK, vd `MRK_Campaign_Save`) â€” KHĂ”NG hĂ m Save/Add, master chá»‰ DBA náº¡p
        // (cĂ¹ng máº«u `#5556`/`#5564`/`#5636`). XĂ¡c nháº­n Ä‘Ăºng 2 cá»™t tháº­t `EvenType`+`DocType`, khĂ´ng cĂ³ cá»™t nĂ o
        // khĂ¡c (grep toĂ n bá»™ usage khĂ´ng tháº¥y cá»™t thá»© 3). â ï¸ Quirk nguá»“n: lá»c theo `EvenType` nhÆ°ng select ra
        // `DocType` â€” giá»¯ cáº£ hai cá»™t.
        app.MapGet("/api/msteventypes", async (AppDbContext db, ITenantContext t, string? evenType) =>
        {
            var qy = db.MstEvenTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(evenType)) qy = qy.Where(x => x.EvenType == evenType);
            var items = await qy.OrderBy(x => x.EvenType).Select(x => new { x.EvenType, x.DocType }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #5668 â€” Mst_Quater (`BizHTC.Marketing.cs:12697-12906`). Nguá»“n CHá»ˆ cĂ³ `_Get`+`_CheckDB`, khĂ´ng Save â€”
        // master DBA náº¡p (cĂ¹ng máº«u `#5556`/`#5564`/`#5636`/`#5644`). ToĂ n bá»™ `BizHTC.Marketing.cs` chá»‰ tham
        // chiáº¿u Ä‘Ăºng 1 cá»™t `QuaterCode` (grep xĂ¡c nháº­n) â€” khĂ´ng cĂ³ Name/StartDate/EndDate nĂ o bá»‹ bá» sĂ³t.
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


        // #5636 â€” Master nguá»“n chi (Mst_Disbursment, `BizHTC.Marketing.cs:13204-13413`). Nguá»“n CHá»ˆ cĂ³
        // `Mst_Disbursment_Get` + `_CheckDB` (guard tá»“n táº¡i/active), KHĂ”NG cĂ³ hĂ m Save/Add nĂ o â€” master nĂ y chá»‰
        // Ä‘Æ°á»£c DBA náº¡p trá»±c tiáº¿p, khĂ´ng qua UI (cĂ¹ng máº«u MrkMstAreaMarket #5556/MstOrderComplainImageType #5564).
        // GET-only khá»›p Ä‘Ăºng. â ï¸ Lá»‡ch chĂ­nh táº£ ná»™i bá»™ nguá»“n (khĂ´ng pháº£i lá»—i Mini): cá»™t SQL tháº­t lĂ 
        // `DisburmentCode` (thiáº¿u chá»¯ "s") nhÆ°ng tham sá»‘ Ä‘iá»u kiá»‡n lĂ  `strMDDisbursmentCodeConditionList` (Ä‘á»§
        // "s") â€” Mini theo tĂªn tham sá»‘, khĂ´ng theo tĂªn cá»™t thĂ´, khĂ´ng cĂ³ cá»™t Name/mĂ´ táº£ nĂ o khĂ¡c bá»‹ bá» sĂ³t.
        app.MapGet("/api/mstdisbursments", async (AppDbContext db, ITenantContext t, string? disbursmentCode) =>
        {
            var qy = db.MstDisbursments.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(disbursmentCode)) qy = qy.Where(x => x.DisbursmentCode == disbursmentCode);
            var items = await qy.OrderBy(x => x.DisbursmentCode).Select(x => new { x.DisbursmentCode }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== #149: TĂ i liá»‡u marketing (MstDoc â€” port 1:1 FrmMstDoc / Mst_Doc_Get/Create/Delete, 2010.HTC BizHTC.Marketing.cs:13464-13964) =====
        app.MapGet("/api/mstdocs", async (AppDbContext db, ITenantContext t, string? docType, string? flagActive) =>
        {
            var qy = db.MstDocs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(docType)) qy = qy.Where(x => x.DocType == docType);
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var items = await qy.OrderByDescending(x => x.Id)
                .Select(x => new { x.Id, x.DocName, x.DocType, x.FileNameActual, x.FilePath, x.FlagActive, x.Remark, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt })
                .ToListAsync();   // #149 Â§12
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
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest(new { error = "ErrHTC.Mst_Doc_Create_InvalidDocName", field = "DocName", message = "TĂªn tĂ i liá»‡u rá»—ng." });
            if (string.IsNullOrWhiteSpace(docType)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "DocType", message = "ChÆ°a chá»n loáº¡i tĂ i liá»‡u." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0 hoáº·c 1." });

            // Guard nguá»“n Mst_DocType_CheckDB: loáº¡i tĂ i liá»‡u pháº£i tá»“n táº¡i.
            if (await db.MstDocTypes.AnyAsync(x => x.OrgId == t.OrgId) && !await db.MstDocTypes.AnyAsync(x => x.OrgId == t.OrgId && x.DocType == docType))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstDocTypeNotFound", field = "DocType", message = $"Loáº¡i tĂ i liá»‡u {docType} khĂ´ng tá»“n táº¡i." });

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
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest(new { error = "ErrHTC.Mst_Doc_Create_InvalidDocName", field = "DocName", message = "TĂªn tĂ i liá»‡u rá»—ng." });
            if (string.IsNullOrWhiteSpace(docType)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "DocType", message = "ChÆ°a chá»n loáº¡i tĂ i liá»‡u." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0 hoáº·c 1." });

            if (await db.MstDocTypes.AnyAsync(x => x.OrgId == t.OrgId) && !await db.MstDocTypes.AnyAsync(x => x.OrgId == t.OrgId && x.DocType == docType))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstDocTypeNotFound", field = "DocType", message = $"Loáº¡i tĂ i liá»‡u {docType} khĂ´ng tá»“n táº¡i." });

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
            db.MstDocs.Remove(row); // nguá»“n XOĂ THáº¬T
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


        // ===== Chiáº¿n dá»‹ch Äáº I LĂ theo quĂ½ (MRK_CampaignDL â€” port 1:1 cá»¥m 7 hĂ m: Get(8517) / Save(9042) /
        // Update(10724) / Approve(10368) + 3 hĂ m Ä‘á»c chi tiáº¿t RegisterDtl(10989) / ActualDtl(11252) /
        // QuarterKPI(11516), 2010.HTC BizHTC.Marketing.cs). TWIN: 7/7, cáº£ WS 32-bit láº«n 64-bit. =====
        // đŸ”´ Cá»¥m Lá»N NHáº¤T module: Má»˜T lá»‡nh Save ghi SĂU báº£ng. KhoĂ¡ nghiá»‡p vá»¥ = bá»™ BA
        //    (DealerCode, MRKCamDLYear, MRKCamDLQuarter).
        // đŸ”´ Tráº¡ng thĂ¡i dĂ¹ng CHUNG `TConst.MRKCampaignStatus` vá»›i cá»¥m MRK_Campaign (#111) â€” chá»‰ "P"/"A" â€”
        //    nhÆ°ng tĂªn Cá»˜T má»—i báº£ng má»™t khĂ¡c: MRKCamDLStatus / â€¦StatusRegister / â€¦StatusRegisterDtl /
        //    â€¦StatusActual / â€¦StatusActualDtl / â€¦StatusQKPI.
        // đŸ”´ Approve Ä‘á»“ng bá»™ xuá»‘ng Cáº¢ NÄ‚M báº£ng con.
        // đŸ”´ Update CHá»ˆ sá»­a BA trÆ°á»ng: BonusPoint, ObligationKPI, KPIRank. CĂ¡c cá»™t Ä‘iá»ƒm cĂ²n láº¡i do há»‡ thá»‘ng
        //    tĂ­nh (nguá»“n Ä‘á»c láº¡i tá»« DB rá»“i ghi nguyĂªn) â€” ngÆ°á»i dĂ¹ng khĂ´ng sá»­a Ä‘Æ°á»£c.
        // â ï¸ Cá»™t `CreateDateTime`/`CreateBy` á»Ÿ báº£ng nĂ y KHĂ”NG cĂ³ chá»¯ d, khĂ¡c má»i cá»¥m khĂ¡c trong cĂ¹ng file.
        // â ï¸ Guard `Mst_KPI_CheckDB` chÆ°a port â€” MiniHTC khĂ´ng cĂ³ master Mst_KPI.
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


        // Ba hĂ m Ä‘á»c chi tiáº¿t riĂªng cá»§a nguá»“n â€” giá»¯ nguyĂªn thĂ nh ba endpoint riĂªng.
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


        // đŸ”´ Save: cá» FlagIsDelete = "1" thĂ¬ xoĂ¡ Cáº¢ SĂU báº£ng; ngÆ°á»£c láº¡i xoĂ¡ rá»“i chĂ¨n láº¡i cáº£ sĂ¡u.
        app.MapPost("/api/mrkcampaigndls/save", async (MrkCampaignDLSaveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim();
            var year = (dto.MRKCamDLYear ?? "").Trim();
            var quarter = (dto.MRKCamDLQuarter ?? "").Trim();
            if (dealer.Length < 1) return Results.BadRequest(new { error = "MĂ£ Ä‘áº¡i lĂ½ rá»—ng." });
            if (year.Length < 1) return Results.BadRequest(new { error = "NÄƒm rá»—ng." });
            if (quarter.Length < 1) return Results.BadRequest(new { error = "QuĂ½ rá»—ng." });

            var isDelete = (dto.FlagIsDelete ?? "").Trim() == "1";
            if (!isDelete)
            {
                // 1:1 guard: MRKCamDLYear < SysDate (BizHTC.Marketing.cs:9206-9217)
                if (int.TryParse(year.Length >= 4 ? year.Substring(0, 4) : year, out var yVal) && yVal < DateTime.Now.Year)
                    return Results.BadRequest(new { error = "NÄƒm chiáº¿n dá»‹ch Ä‘áº¡i lĂ½ khĂ´ng Ä‘Æ°á»£c nhá» hÆ¡n nÄƒm hiá»‡n táº¡i (MRK_CampaignDL_Save_InvalidMRKCamDLYearAfterSysDate)." });
                // 1:1 guard: MRK_CampaignDLRegisterTableBlank (BizHTC.Marketing.cs:9295)
                if (dto.Registers is null || dto.Registers.Count == 0)
                    return Results.BadRequest(new { error = "Danh sĂ¡ch Ä‘Äƒng kĂ½ chiáº¿n dá»‹ch Ä‘áº¡i lĂ½ khĂ´ng Ä‘Æ°á»£c rá»—ng (MRK_CampaignDL_Save_MRKCampaignDLRegisterTableBlank)." });
            }

            var cur = await db.MrkCampaignDLs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.DealerCode == dealer && x.MRKCamDLYear == year && x.MRKCamDLQuarter == quarter);
            if (cur is not null && cur.MRKCamDLStatus != "P")
                return Results.BadRequest(new { error = $"Chiáº¿n dá»‹ch Ä‘áº¡i lĂ½ Ä‘ang {cur.MRKCamDLStatus}, chá»‰ sá»­a/xoĂ¡ Ä‘Æ°á»£c khi 'P'." });

            // Gom sáºµn báº£n ghi cÅ© cá»§a cáº£ sĂ¡u báº£ng theo khoĂ¡ ba.
            var oldReg = await db.MrkCampaignDLRegisters.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.MRKCamDLYear == year && x.MRKCamDLQuarter == quarter).ToListAsync();
            var oldRegDtl = await db.MrkCampaignDLRegisterDtls.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.MRKCamDLYear == year && x.MRKCamDLQuarter == quarter).ToListAsync();
            var oldAct = await db.MrkCampaignDLActuals.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.MRKCamDLYear == year && x.MRKCamDLQuarter == quarter).ToListAsync();
            var oldActDtl = await db.MrkCampaignDLActualDtls.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.MRKCamDLYear == year && x.MRKCamDLQuarter == quarter).ToListAsync();
            var oldQKPI = await db.MrkCampaignDLQuarterKPIs.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.MRKCamDLYear == year && x.MRKCamDLQuarter == quarter).ToListAsync();

            if (isDelete && cur is null)
                return Results.Ok(new { deleted = 0, note = "KhĂ´ng cĂ³ báº£n ghi â€” nguá»“n coi lĂ  thĂ nh cĂ´ng." });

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


        // đŸ”´ Update CHá»ˆ sá»­a ba trÆ°á»ng; cĂ¡c cá»™t Ä‘iá»ƒm do há»‡ thá»‘ng tĂ­nh nĂªn KHĂ”NG nháº­n tá»« client.
        app.MapPost("/api/mrkcampaigndls/update", async (MrkCampaignDLUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim();
            var year = (dto.MRKCamDLYear ?? "").Trim();
            var quarter = (dto.MRKCamDLQuarter ?? "").Trim();
            var row = await db.MrkCampaignDLs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.DealerCode == dealer && x.MRKCamDLYear == year && x.MRKCamDLQuarter == quarter);
            if (row is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ chiáº¿n dá»‹ch Ä‘áº¡i lĂ½ {dealer}/{year}/{quarter} (MRK_CampaignDL_CheckDB_MRKCampaignDLNotFound)." });
            if (row.MRKCamDLStatus != "P")
                return Results.BadRequest(new { error = $"Äang {row.MRKCamDLStatus}, chá»‰ sá»­a Ä‘Æ°á»£c khi 'P' (MRK_CampaignDL_CheckDB_InvalidMRKCampaignStatusNotMatch)." });

            row.BonusPoint = dto.BonusPoint;
            row.ObligationKPI = dto.ObligationKPI;
            row.KPIRank = dto.KPIRank;
            if (dto.Remark != null) row.Remark = dto.Remark;

            // ===== đŸ”´ #345 TĂNH Láº I 5 Cá»˜T Tá»”NG Há»¢P â€” port cÅ© chá»‰ ghi 3 trÆ°á»ng ngÆ°á»i dĂ¹ng nháº­p =====
            // Nguá»“n `myMRK_CampaignDL_Update` (`BizHTC.Marketing.cs:8365`, báº£n canonical `.Release.2025`,
            //   md5 giá»‘ng há»‡t 2 mĂ¡y). NÄƒm cá»™t nĂ y Ä‘Æ°á»£c ghi báº±ng **SQL `update â€¦ set`** (dáº¡ng ghi thá»© 4,
            //   lá»‡ #314) nĂªn mĂ¡y quĂ©t Ä‘áº¿m theo `["X"] =` **khĂ´ng tháº¥y** â€” pháº£i grep thĂªm `t.Col = f.Col`.
            //
            // Nguá»“n sá»‘ liá»‡u: `MRK_CampaignDLQuarterKPI` cá»§a **Ä‘Ăºng** (Ä‘áº¡i lĂ½, nÄƒm, quĂ½), tĂ¡ch theo `KPIType`:
            //   `SalePromotionPoint` = SUM(`ActualPoint`) khi `KPIType = 'SALEPROMOTION'`
            //   `BrandingPoint`      = SUM(`ActualPoint`) khi `KPIType = 'BRANDING'`
            //   `TotalRegisterPoint` = SUM(`RegisterStandardPoint`) â€” **KHĂ”NG lá»c KPIType** (cáº£ hai loáº¡i)
            //   `TotalRealPoint`     = SalePromotion + Branding + **BonusPoint**
            //   `DegreeCompletionKPI`= TotalRealPoint / TotalRegisterPoint
            // â ï¸ `BonusPoint` vá»«a Ä‘Æ°á»£c ngÆ°á»i dĂ¹ng sá»­a á»Ÿ ngay trĂªn vĂ  lĂ  **Ä‘áº§u vĂ o** cá»§a `TotalRealPoint`
            //   â‡’ báº¯t buá»™c tĂ­nh láº¡i SAU khi gĂ¡n, khĂ´ng pháº£i trÆ°á»›c.
            var kpis = await db.MrkCampaignDLQuarterKPIs
                .Where(k => k.OrgId == t.OrgId && k.DealerCode == dealer
                    && k.MRKCamDLYear == year && k.MRKCamDLQuarter == quarter)
                .Select(k => new { k.KPIType, k.ActualPoint, k.RegisterStandardPoint }).ToListAsync();

            row.SalePromotionPoint = kpis.Where(k => k.KPIType == "SALEPROMOTION").Sum(k => k.ActualPoint);
            row.BrandingPoint = kpis.Where(k => k.KPIType == "BRANDING").Sum(k => k.ActualPoint);
            row.TotalRegisterPoint = kpis.Sum(k => k.RegisterStandardPoint);
            row.TotalRealPoint = row.SalePromotionPoint + row.BrandingPoint + row.BonusPoint;

            // đŸ”´ Lá»†CH CĂ“ CHá»¦ ÄĂCH: nguá»“n chia THáº²NG, **khĂ´ng guard máº«u = 0**:
            //   `((f.SalePromotionPoint + f.BrandingPoint + t.BonusPoint) / f.TotalRegisterPoint) DegreeCompletionKPI`
            //   â‡’ Ä‘áº¡i lĂ½ chÆ°a Ä‘Äƒng kĂ½ Ä‘iá»ƒm nĂ o (`TotalRegisterPoint = 0`) sáº½ lĂ m **Cáº¢ CĂ‚U UPDATE nĂ©m lá»—i**
            //     chia-cho-khĂ´ng, há»ng luĂ´n nhá»¯ng Ä‘áº¡i lĂ½ khĂ¡c trong cĂ¹ng máº». KhĂ¡c háº³n cĂ¡c tá»‰ lá»‡ KPI xÆ°á»Ÿng
            //     dá»‹ch vá»¥ (#338) vá»‘n Ä‘á»u cĂ³ `case when <máº«u> = 0 then 0`.
            //   â‡’ KhĂ´ng báº¯t chÆ°á»›c (lá»‡ #272/#275): tráº£ 0 vĂ  **bĂ¡o cá»** Ä‘á»ƒ chá»— Ä‘á»‘i chiáº¿u biáº¿t vĂ¬ sao web cĂ³ sá»‘
            //     mĂ  WinForm thĂ¬ lá»—i.
            var noRegisterPoint = row.TotalRegisterPoint == 0m;
            row.DegreeCompletionKPI = noRegisterPoint ? 0m : row.TotalRealPoint / row.TotalRegisterPoint;
            row.LUDateTime = DateTime.Now;
            row.LUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.LogLUDateTime = row.LUDateTime.Value; row.LogLUBy = row.LUBy;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                dealer, year, quarter, row.BonusPoint, row.ObligationKPI, row.KPIRank,
                // #345 Â§12: nÄƒm cá»™t tá»•ng há»£p vá»«a tĂ­nh láº¡i pháº£i NHĂŒN THáº¤Y ÄÆ¯á»¢C á»Ÿ káº¿t quáº£.
                row.SalePromotionPoint, row.BrandingPoint, row.TotalRegisterPoint,
                row.TotalRealPoint, row.DegreeCompletionKPI,
                // đŸ”´ Äáº¡i lĂ½ chÆ°a Ä‘Äƒng kĂ½ Ä‘iá»ƒm nĂ o: nguá»“n CHIA CHO 0 â‡’ cáº£ cĂ¢u update nĂ©m lá»—i;
                //   web tráº£ 0 vĂ  báº­t cá» nĂ y Ä‘á»ƒ lá»‡ch lĂ  lá»‡ch nhĂ¬n tháº¥y Ä‘Æ°á»£c.
                noRegisterPoint,
                degreeNote = noRegisterPoint
                    ? "TotalRegisterPoint = 0 â‡’ web tráº£ DegreeCompletionKPI = 0; nguá»“n sáº½ Lá»–I chia-cho-khĂ´ng."
                    : null,
            });
        }).RequireAuthorization();


        // đŸ”´ Approve Ä‘á»“ng bá»™ tráº¡ng thĂ¡i xuá»‘ng Cáº¢ NÄ‚M báº£ng con.
        app.MapPost("/api/mrkcampaigndls/approve", async (MrkCampaignDLKeyDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim();
            var year = (dto.MRKCamDLYear ?? "").Trim();
            var quarter = (dto.MRKCamDLQuarter ?? "").Trim();
            var row = await db.MrkCampaignDLs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.DealerCode == dealer && x.MRKCamDLYear == year && x.MRKCamDLQuarter == quarter);
            if (row is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ chiáº¿n dá»‹ch Ä‘áº¡i lĂ½ {dealer}/{year}/{quarter} (MRK_CampaignDL_CheckDB_MRKCampaignDLNotFound)." });
            if (row.MRKCamDLStatus != "P")
                return Results.BadRequest(new { error = $"Äang {row.MRKCamDLStatus}, chá»‰ duyá»‡t Ä‘Æ°á»£c khi 'P' (MRK_CampaignDL_CheckDB_InvalidMRKCampaignStatusNotMatch)." });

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


        // ===== Chiáº¿n dá»‹ch marketing (MRK_Campaign â€” port 1:1 cá»¥m 3 hĂ m Get(15916) / Save(16167) /
        // Approve(16628), 2010.HTC BizHTC.Marketing.cs). TWIN: 3/3, cáº£ WS 32-bit láº«n 64-bit. =====
        // đŸ”´ Háº±ng tráº¡ng thĂ¡i riĂªng `TConst.MRKCampaignStatus` (Const.Main.cs:832): chá»‰ "P" vĂ  "A".
        // đŸ”´ `Save` mang cá» `strFlagIsDelete` (luáº­t C0-centesimusdecimus): "1" thĂ¬ CHá»ˆ XOĂ; ngÆ°á»£c láº¡i UPSERT.
        //    Sá»­a báº£n ghi Ä‘Ă£ cĂ³ thĂ¬ nĂ³ pháº£i Ä‘ang "P".
        // đŸ”´ `Approve` cáº­p nháº­t Cáº¢ HAI báº£ng: Ä‘áº§u + Ä‘á»“ng bá»™ `MRKCampaignStatusDetail` tá»«ng dĂ²ng.
        // â ï¸ Guard `Mst_EvenType_CheckDB` vĂ  `Mst_FileType_CheckDB` chÆ°a port â€” MiniHTC chÆ°a cĂ³ hai master Ä‘Ă³.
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
            if (no.Length < 1) return Results.BadRequest(new { error = "Sá»‘ chiáº¿n dá»‹ch rá»—ng (MRK_Campaign_Save_InvalidMRKCampaignNo)." });
            var cur = await db.MrkCampaigns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MRKCampaignNo == no);

            // đŸ”´ NhĂ¡nh XOĂ: nguá»“n khĂ´ng Ä‘Ă²i báº£ng chi tiáº¿t; khĂ´ng cĂ³ báº£n ghi thĂ¬ coi lĂ  thĂ nh cĂ´ng.
            if ((dto.FlagIsDelete ?? "").Trim() == "1")
            {
                if (cur is null) return Results.Ok(new { deleted = 0, no, note = "KhĂ´ng cĂ³ báº£n ghi â€” nguá»“n coi lĂ  thĂ nh cĂ´ng." });
                if (cur.MRKCampaignStatus != "P")
                    return Results.BadRequest(new { error = $"Chiáº¿n dá»‹ch {no} Ä‘ang {cur.MRKCampaignStatus}, chá»‰ xoĂ¡ Ä‘Æ°á»£c khi 'P' (MRK_Campaign_Save_InvalidMRKCampaignStatus)." });
                var curDtls = await db.MrkCampaignDetails.Where(d => d.OrgId == t.OrgId && d.MRKCampaignNo == no).ToListAsync();
                db.MrkCampaignDetails.RemoveRange(curDtls);
                db.MrkCampaigns.Remove(cur);
                await db.SaveChangesAsync();
                return Results.Ok(new { deleted = 1, detailsDeleted = curDtls.Count, no });
            }

            var name = (dto.MRKCampaignName ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim();
            if (name.Length < 1) return Results.BadRequest(new { error = "TĂªn chiáº¿n dá»‹ch rá»—ng." });
            if (dealer.Length < 1) return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½." });

            // 1:1 guard: StartDate > EndDate (BizHTC.Marketing.cs:16315-16326)
            if (dto.StartDate.HasValue && dto.EndDate.HasValue && dto.StartDate.Value > dto.EndDate.Value)
                return Results.BadRequest(new { error = "NgĂ y báº¯t Ä‘áº§u khĂ´ng Ä‘Æ°á»£c lá»›n hÆ¡n ngĂ y káº¿t thĂºc (MRK_Campaign_Save_InvalidStartDateAfterEndDate)." });

            // 1:1 guard: TableBlank (BizHTC.Marketing.cs:16396)
            if (dto.Details is null || dto.Details.Count == 0)
                return Results.BadRequest(new { error = "Báº£ng chi tiáº¿t chiáº¿n dá»‹ch khĂ´ng Ä‘Æ°á»£c rá»—ng (MRK_Campaign_Save_TableBlank)." });

            var createdAt = DateTime.Now;
            var createdBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (cur is not null)
            {
                if (cur.MRKCampaignStatus != "P")
                    return Results.BadRequest(new { error = $"Chiáº¿n dá»‹ch {no} Ä‘ang {cur.MRKCampaignStatus}, chá»‰ sá»­a Ä‘Æ°á»£c khi 'P' (MRK_Campaign_Save_InvalidMRKCampaignStatus)." });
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
            if (row is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ chiáº¿n dá»‹ch {no} (MRK_Campaign_CheckDB_MRKCampaignNotFound)." });
            if (row.MRKCampaignStatus != "P")
                return Results.BadRequest(new { error = $"Chiáº¿n dá»‹ch Ä‘ang {row.MRKCampaignStatus}, chá»‰ duyá»‡t Ä‘Æ°á»£c khi 'P' (MRK_Campaign_CheckDB_InvalidMRKCampaignStatusNotMatch)." });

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
            if (year.Length < 1) return Results.BadRequest(new { error = "NÄƒm rá»—ng." });
            if (quater.Length < 1) return Results.BadRequest(new { error = "MĂ£ quĂ½ rá»—ng." });
            if (dealer.Length < 1) return Results.BadRequest(new { error = "MĂ£ Ä‘áº¡i lĂ½ rá»—ng." });
            // So sĂ¡nh KHĂ”NG phĂ¢n biá»‡t hoa thÆ°á»ng, Ä‘Ăºng nhÆ° `StringEqualIgnoreCase` cá»§a nguá»“n.
            var matched = MrkKpiDisbTypes.FirstOrDefault(x => string.Equals(x, type, StringComparison.OrdinalIgnoreCase));
            if (matched is null)
                return Results.BadRequest(new { error = $"Loáº¡i KPI/giáº£i ngĂ¢n khĂ´ng há»£p lá»‡ (MRK_KPIDisbursment_Save_InvalidKPIDisburmentType). Cho phĂ©p: {string.Join(", ", MrkKpiDisbTypes)}." });

            // KhoĂ¡ bá»‘n â€” dĂ¹ng chung cho cáº£ nhĂ¡nh xoĂ¡ láº«n nhĂ¡nh upsert.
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
            // Giá»¯ nguyĂªn dáº¥u váº¿t táº¡o cá»§a báº£n ghi cÅ©, Ä‘Ăºng nhÆ° nguá»“n Ä‘á»c láº¡i CreatedDateTime/CreatedBy trÆ°á»›c khi xoĂ¡.
            var createdAt = old.Count > 0 ? old[0].CreatedDateTime : now;
            var createdBy = old.Count > 0 ? (old[0].CreatedBy ?? who) : who;
            db.MrkKpiDisbursments.RemoveRange(old);
            db.MrkKpiDisbursments.Add(new MrkKpiDisbursment
            {
                OrgId = t.OrgId, KPIDisbursmentYear = year, QuaterCode = quater,
                DealerCode = dealer, KPIDisbursmentType = matched,
                FileNameActual = dto.FileNameActual, FilePath = dto.FilePath,
                FlagActive = "1", // nguá»“n luĂ´n ghi Flag.Active khi lÆ°u
                CreatedDateTime = createdAt, CreatedBy = createdBy,
                LogLUDateTime = now, LogLUBy = who,
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { saved = 1, replaced = old.Count, year, quater, dealer, type = matched });
        }).RequireAuthorization();


        // ===== Háº¡n má»©c ngĂ¢n sĂ¡ch marketing theo nÄƒm (MRK_ScopeLimit â€” port 1:1 cá»¥m 4 hĂ m
        // Get(14570) / Save(14092) / Approve(14808) / Detail_Get(15031), 2010.HTC BizHTC.Marketing.cs).
        // TWIN: 4/4 hĂ m, cáº£ WS 32-bit láº«n 64-bit. =====
        // đŸ”´ Cá»¥m nĂ y dĂ¹ng háº±ng tráº¡ng thĂ¡i RIĂNG `TConst.MRKScopLimitStatus` (tĂªn háº±ng thiáº¿u chá»¯ e) â€” chá»‰
        //    "P" (chá» duyá»‡t) vĂ  "A" (Ä‘Ă£ duyá»‡t). KHĂ”NG cĂ³ "R"/"F"/"M" nhÆ° cá»¥m chi phĂ­ marketing.
        // đŸ”´ 4 QUĂ háº¡n má»©c nhÆ°ng 6 Äá»¢T giáº£i ngĂ¢n â€” báº¥t Ä‘á»‘i xá»©ng Ä‘Ăºng theo nghiá»‡p vá»¥, khĂ´ng pháº£i lá»—i.
        //    TĂªn cá»™t giá»¯ nguyĂªn chĂ­nh táº£ nguá»“n: `Quater` (Quarter) vĂ  `Disbursment` (Disbursement).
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


        // TÆ°Æ¡ng á»©ng `MRK_ScopeLimitDetail_Get` â€” nguá»“n tĂ¡ch thĂ nh hĂ m Ä‘á»c riĂªng cho pháº§n chi tiáº¿t.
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


        // đŸ”´ Save = XOĂ TRáº®NG rá»“i INSERT láº¡i cáº£ Ä‘áº§u láº«n chi tiáº¿t. Báº£n ghi Ä‘Ă£ cĂ³ thĂ¬ PHáº¢I Ä‘ang "P",
        //    vĂ  `CreatedDateTime`/`CreatedBy` gá»‘c Ä‘Æ°á»£c GIá»® NGUYĂN (nguá»“n Ä‘á»c láº¡i tá»« DB trÆ°á»›c khi xoĂ¡).
        app.MapPost("/api/mrkscopelimits/save", async (MrkScopeLimitSaveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = (dto.MRKScopeLimitNo ?? "").Trim();
            var year = (dto.MRKScopeLimitYear ?? "").Trim();
            if (no.Length < 1) return Results.BadRequest(new { error = "Sá»‘ háº¡n má»©c rá»—ng (MRK_ScopeLimit_Save_InvalidMRKScopeLimitNo)." });
            if (year.Length < 1) return Results.BadRequest(new { error = "NÄƒm háº¡n má»©c rá»—ng (MRK_ScopeLimit_Save_InvalidMRKScopeLimitYear)." });
            // đŸ”´ Cá» `FlagIsDelete` cá»§a nguá»“n (`strFlagIsDelete == "1"`): CHá»ˆ XOĂ, khĂ´ng Ä‘Ă²i báº£ng chi tiáº¿t.
            // Báº£n ghi khĂ´ng tá»“n táº¡i thĂ¬ nguá»“n `goto MyCodeLabel_Done` â€” coi lĂ  THĂ€NH CĂ”NG, khĂ´ng bĂ¡o lá»—i.
            if ((dto.FlagIsDelete ?? "").Trim() == "1")
            {
                var cur = await db.MrkScopeLimits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MRKScopeLimitNo == no);
                if (cur is null) return Results.Ok(new { deleted = 0, no, note = "KhĂ´ng cĂ³ báº£n ghi â€” nguá»“n coi lĂ  thĂ nh cĂ´ng." });
                if (cur.MRKScopeLimitStatus != "P")
                    return Results.BadRequest(new { error = $"Háº¡n má»©c {no} Ä‘ang {cur.MRKScopeLimitStatus}, chá»‰ xoĂ¡ Ä‘Æ°á»£c khi 'P' (MRK_ScopeLimit_Save_InvalidMRKScopeLimitStatus)." });
                var curDtls = await db.MrkScopeLimitDetails.Where(d => d.OrgId == t.OrgId && d.MRKScopeLimitNo == no).ToListAsync();
                db.MrkScopeLimitDetails.RemoveRange(curDtls);
                db.MrkScopeLimits.Remove(cur);
                await db.SaveChangesAsync();
                return Results.Ok(new { deleted = 1, detailsDeleted = curDtls.Count, no });
            }

            var rows = (dto.Details ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DealerCode)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Báº£ng chi tiáº¿t rá»—ng (MRK_ScopeLimit_Save_TableBlank)." });

            var seen = new HashSet<string>();
            foreach (var r in rows)
            {
                if (!seen.Add(r.DealerCode!.Trim()))
                    return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {r.DealerCode} bá»‹ láº·p trong báº£ng chi tiáº¿t." });
                // Guard nguá»“n: cáº£ 10 sá»‘ tiá»n Ä‘á»u khĂ´ng Ä‘Æ°á»£c Ă¢m (má»™t mĂ£ lá»—i chung).
                if (r.Amount1QuaterScopeLimit < 0m || r.Amount2QuaterScopeLimit < 0m || r.Amount3QuaterScopeLimit < 0m || r.Amount4QuaterScopeLimit < 0m || r.Amount1DisbursmentCash < 0m || r.Amount2DisbursmentCash < 0m || r.Amount3DisbursmentCash < 0m || r.Amount4DisbursmentCash < 0m || r.Amount5DisbursmentCash < 0m || r.Amount6DisbursmentCash < 0m)
                    return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {r.DealerCode}: cĂ³ sá»‘ tiá»n Ă¢m (MRK_ScopeLimit_Save_InvalidAmount)." });
            }

            var old = await db.MrkScopeLimits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MRKScopeLimitNo == no);
            var createdAt = DateTime.Now;
            var createdBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (old is not null)
            {
                if (old.MRKScopeLimitStatus != "P")
                    return Results.BadRequest(new { error = $"Háº¡n má»©c {no} Ä‘ang {old.MRKScopeLimitStatus}, chá»‰ sá»­a Ä‘Æ°á»£c khi 'P' (MRK_ScopeLimit_Save_InvalidMRKScopeLimitStatus)." });
                // Giá»¯ nguyĂªn dáº¥u váº¿t táº¡o ban Ä‘áº§u.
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


        // đŸ”´ Duyá»‡t cáº­p nháº­t Cáº¢ HAI báº£ng: pháº§n Ä‘áº§u vĂ  Ä‘á»“ng bá»™ xuá»‘ng MRKScopeLimitStatusDetail cá»§a tá»«ng dĂ²ng.
        app.MapPost("/api/mrkscopelimits/approve", async (MrkScopeLimitKeyDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = (dto.MRKScopeLimitNo ?? "").Trim();
            var row = await db.MrkScopeLimits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MRKScopeLimitNo == no);
            if (row is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ háº¡n má»©c {no} (MRK_ScopeLimit_CheckDB_MRKScopeLimitNotFound)." });
            if (row.MRKScopeLimitStatus != "P")
                return Results.BadRequest(new { error = $"Háº¡n má»©c Ä‘ang {row.MRKScopeLimitStatus}, chá»‰ duyá»‡t Ä‘Æ°á»£c khi 'P' (MRK_ScopeLimit_CheckDB_InvalidMRKScopeLimitStatusNotMatch)." });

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


        // Ná»™p há»“ sÆ¡ Má»˜T loáº¡i: thay tháº¿ trá»n bá»™ file cá»§a Ä‘Ăºng loáº¡i Ä‘Ă³.
        app.MapPost("/api/mktfeeattaches/save", async (MktFeeAttachSaveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // #5530
            var code = (dto.MKTFeeCode ?? "").Trim();
            var act = (dto.MKTActivityCode ?? "").Trim();
            var kind = (dto.FileAttachType ?? "").Trim().ToUpperInvariant();
            if (!MktAttachTypes.Contains(kind))
                return Results.BadRequest(new { error = $"Loáº¡i há»“ sÆ¡ khĂ´ng há»£p lá»‡. Cho phĂ©p: {string.Join(", ", MktAttachTypes)}." });

            var fee = await db.MktFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code);
            if (fee is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ phiáº¿u {code}." });
            if (fee.MKTStatus != "P" && fee.MKTStatus != "A")
                return Results.BadRequest(new { error = $"Phiáº¿u Ä‘ang {fee.MKTStatus}, chá»‰ ná»™p há»“ sÆ¡ khi 'P' hoáº·c 'A'." });
            var row = await db.MktFeeDetails.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.MKTFeeCode == code && d.MKTActivityCode == act);
            if (row is null) return Results.NotFound(new { error = $"Phiáº¿u {code} khĂ´ng cĂ³ dĂ²ng {act}." });
            if (row.MKTFeeDetailStatus != "P" && row.MKTFeeDetailStatus != "A")
                return Results.BadRequest(new { error = $"DĂ²ng Ä‘ang {row.MKTFeeDetailStatus}, chá»‰ ná»™p há»“ sÆ¡ khi 'P' hoáº·c 'A'." });

            var files = (dto.Files ?? new()).ToList();
            // đŸ”´ Guard nguá»“n: loáº¡i há»“ sÆ¡ Ä‘Ă£ Ä‘Æ°á»£c duyá»‡t thĂ¬ khĂ´ng ná»™p láº¡i Ä‘Æ°á»£c ná»¯a.
            var curStatus = kind switch
            {
                "DESIGNIMAGE" => row.StatusDesignImage,
                "ACTUALIMAGE" => row.StatusActualImage,
                "CONTRACT" => row.StatusContract,
                _ => row.StatusInvoice,
            };
            if (files.Count > 0 && curStatus == "A")
                return Results.BadRequest(new { error = "Há»“ sÆ¡ loáº¡i nĂ y Ä‘Ă£ Ä‘Æ°á»£c duyá»‡t, khĂ´ng ná»™p láº¡i Ä‘Æ°á»£c." });

            var seen = new HashSet<string>();
            foreach (var f in files)
            {
                if (string.IsNullOrWhiteSpace(f.FilePath)) return Results.BadRequest(new { error = "CĂ³ file thiáº¿u Ä‘Æ°á»ng dáº«n." });
                if (!seen.Add($"|{code}||{act}||{kind}||{f.Idx}|"))
                    return Results.BadRequest(new { error = $"Sá»‘ thá»© tá»± file {f.Idx} bá»‹ láº·p trong loáº¡i {kind}." });
            }

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            // XoĂ¡ rá»“i chĂ¨n láº¡i â€” CHá»ˆ Ä‘Ăºng loáº¡i há»“ sÆ¡ nĂ y.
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

            // CĂ³ ná»™p file thĂ¬ tráº¡ng thĂ¡i loáº¡i Ä‘Ă³ vá» "P" kĂ¨m ghi chĂº cá»§a Ä‘áº¡i lĂ½.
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


        // Duyá»‡t / tráº£ láº¡i há»“ sÆ¡ má»™t loáº¡i. đŸ”´ TRáº¢ Láº I ghi "M" (Modify), KHĂ”NG pháº£i "R".
        app.MapPost("/api/mktfeeattaches/approve", async (MktFeeAttachDecisionDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await MktAttachDecide(dto, "A", db, t, user)).RequireAuthorization();


        app.MapPost("/api/mktfeeattaches/reject", async (MktFeeAttachDecisionDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await MktAttachDecide(dto, "M", db, t, user)).RequireAuthorization();


        // ===== DĂ²ng chi phĂ­ marketing (MKT_MarketingFeeDetail â€” port 1:1 cá»¥m 6 hĂ m
        // Create(4157) / Update(3858) / UpdateHTCLimit(3608) / Approved(4555) / Rejected(4696) / Delete(4400),
        // 2010.HTC BizHTC.Marketing.cs). TWIN: 6/6 hĂ m, cáº£ WS 32-bit láº«n 64-bit. =====
        // đŸ”´ Tráº¡ng thĂ¡i PHIáº¾U mĂ  má»—i lá»‡nh Ä‘Ă²i há»i KHĂC NHAU, Ä‘á»c ká»¹ káº»o port láº«n:
        //    Â· Create / Update / Delete dĂ²ng: phiáº¿u á»Ÿ **"P" HOáº¶C "A"** (váº«n thĂªm/sá»­a/xoĂ¡ Ä‘Æ°á»£c sau khi phiáº¿u Ä‘Ă£ duyá»‡t);
        //    Â· Approved / Rejected / UpdateHTCLimit: phiáº¿u pháº£i **"A"**.
        //    CĂ²n TRáº NG THĂI DĂ’NG thĂ¬: Create/Update/Delete/Approved/Rejected Ä‘Ă²i dĂ²ng **"P"**;
        //    riĂªng UpdateHTCLimit Ä‘Ă²i dĂ²ng **"A"**.
        // đŸ”´ Approved vĂ  Rejected ghi CHUNG hai cá»™t `ApprovedDetailDate`/`ApprovedDetailBy` â€” cá»™t tĂªn "Approved"
        //    nhÆ°ng cÅ©ng lÆ°u dáº¥u váº¿t Tá»ª CHá»I. Äá»«ng suy tráº¡ng thĂ¡i tá»« viá»‡c hai cá»™t nĂ y cĂ³ giĂ¡ trá»‹.
        // â ï¸ Xem `### C0-bug7`: cáº£ Approved láº«n Rejected cá»§a nguá»“n gĂ¡n `LogLUDateTime = strPartnerUserCode`
        //    (ghi MĂƒ NGÆ¯á»œI DĂ™NG vĂ o cá»™t NGĂ€Y GIá»œ). Port ghi Ä‘Ăºng thá»i gian, khĂ´ng nhĂ¢n báº£n lá»—i.
        app.MapPost("/api/mktfeedetails/create", async (MktFeeDetailCreateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.MKTFeeCode ?? "").Trim();
            var act = (dto.MKTActivityCode ?? "").Trim();
            var fee = await db.MktFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code);
            if (fee is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ phiáº¿u {code} (MKT_MarketingFee_CheckDB_MKT_MarketingFeeNotFound)." });
            // Nguá»“n: strMKTStatusListToCheck = "P,A" â€” thĂªm dĂ²ng Ä‘Æ°á»£c cáº£ khi phiáº¿u ÄĂƒ duyá»‡t.
            if (fee.MKTStatus != "P" && fee.MKTStatus != "A")
                return Results.BadRequest(new { error = $"Phiáº¿u Ä‘ang {fee.MKTStatus}, chá»‰ thĂªm dĂ²ng khi 'P' hoáº·c 'A' (MKT_MarketingFee_CheckDB_MKTStatusNotMatched)." });
            if (dto.Qty is null) return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng rá»—ng (MKT_MarketingFeeDetailUpdate_InvalidQty)." });
            if (dto.Qty < 0) return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng < 0 (MKT_MarketingFeeDetailUpdate_InvalidQty01)." });
            if (dto.Qty == 0) return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng pháº£i > 0 (MKT_MarketingFeeDetailUpdate_InvalidQty01)." });
            if (dto.Price is null) return Results.BadRequest(new { error = "ÄÆ¡n giĂ¡ rá»—ng (MKT_MarketingFeeDetailUpdate_InvalidPrice)." });
            if (dto.Price < 0m) return Results.BadRequest(new { error = "ÄÆ¡n giĂ¡ < 0 (MKT_MarketingFeeDetailUpdate_InvalidPrice01)." });
            if (dto.Price == 0m) return Results.BadRequest(new { error = "ÄÆ¡n giĂ¡ pháº£i > 0." });
            if (!await db.MktActivities.AnyAsync(x => x.OrgId == t.OrgId && x.MKTActivityCode == act && x.FlagActive == "1"))
                return Results.BadRequest(new { error = $"Hoáº¡t Ä‘á»™ng {act} khĂ´ng tá»“n táº¡i hoáº·c Ä‘Ă£ ngÆ°ng." });
            if (await db.MktFeeDetails.AnyAsync(d => d.OrgId == t.OrgId && d.MKTFeeCode == code && d.MKTActivityCode == act))
                return Results.BadRequest(new { error = $"Phiáº¿u {code} Ä‘Ă£ cĂ³ dĂ²ng cho hoáº¡t Ä‘á»™ng {act} (MKT_MarketingFeeDetail_CheckDB_MKTFeeDetailExist)." });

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
            if (fee is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ phiáº¿u {code} (MKT_MarketingFee_CheckDB_MKT_MarketingFeeNotFound)." });
            if (fee.MKTStatus != "P" && fee.MKTStatus != "A")
                return Results.BadRequest(new { error = $"Phiáº¿u Ä‘ang {fee.MKTStatus}, chá»‰ sá»­a dĂ²ng khi 'P' hoáº·c 'A' (MKT_MarketingFee_CheckDB_MKTStatusNotMatched)." });
            var row = await db.MktFeeDetails.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.MKTFeeCode == code && d.MKTActivityCode == act);
            if (row is null) return Results.NotFound(new { error = $"Phiáº¿u {code} khĂ´ng cĂ³ dĂ²ng {act} (MKT_MarketingFeeDetail_CheckDB_MKTFeeDetailNotFound)." });
            if (row.MKTFeeDetailStatus != "P")
                return Results.BadRequest(new { error = $"DĂ²ng Ä‘ang {row.MKTFeeDetailStatus}, chá»‰ sá»­a Ä‘Æ°á»£c khi 'P' (MKT_MarketingFeeDetail_CheckDB_MKTFeeDetaukStatusNotMatched)." });
            if (dto.Qty is null) return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng rá»—ng (MKT_MarketingFeeDetailUpdate_InvalidQty)." });
            if (dto.Qty < 0) return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng < 0 (MKT_MarketingFeeDetailUpdate_InvalidQty01)." });
            if (dto.Qty == 0) return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng pháº£i > 0 (MKT_MarketingFeeDetailUpdate_InvalidQty01)." });
            if (dto.Price is null) return Results.BadRequest(new { error = "ÄÆ¡n giĂ¡ rá»—ng (MKT_MarketingFeeDetailUpdate_InvalidPrice)." });
            if (dto.Price < 0m) return Results.BadRequest(new { error = "ÄÆ¡n giĂ¡ < 0 (MKT_MarketingFeeDetailUpdate_InvalidPrice01)." });
            if (dto.Price == 0m) return Results.BadRequest(new { error = "ÄÆ¡n giĂ¡ pháº£i > 0." });

            row.Qty = dto.Qty!.Value; row.Price = dto.Price!.Value; row.Remark = dto.Remark;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { code, act, row.Qty, row.Price });
        }).RequireAuthorization();


        // đŸ”´ Nháº­p TIá»€N HTC Há»– TRá»¢: nguá»“n chá»‰ cho khi phiáº¿u "A", dĂ²ng "A", VĂ€ â€” náº¿u sá»‘ tiá»n > 0 â€” báº¯t buá»™c
        //    Ä‘Ă£ cĂ³ file Ä‘Ă­nh kĂ¨m loáº¡i HOĂ ÄÆ N vá»›i `StatusInvoice = "A"`. Sá»‘ tiá»n = 0 thĂ¬ khĂ´ng Ä‘Ă²i há»“ sÆ¡.
        app.MapPost("/api/mktfeedetails/updatehtclimit", async (MktFeeDetailLimitDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.MKTFeeCode ?? "").Trim();
            var act = (dto.MKTActivityCode ?? "").Trim();
            var fee = await db.MktFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code);
            if (fee is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ phiáº¿u {code} (MKT_MarketingFee_CheckDB_MKT_MarketingFeeNotFound)." });
            if (fee.MKTStatus != "A") return Results.BadRequest(new { error = $"Phiáº¿u Ä‘ang {fee.MKTStatus}, chá»‰ nháº­p tiá»n há»— trá»£ khi phiáº¿u 'A' (MKT_MarketingFee_CheckDB_MKTStatusNotMatched)." });
            var row = await db.MktFeeDetails.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.MKTFeeCode == code && d.MKTActivityCode == act);
            if (row is null) return Results.NotFound(new { error = $"Phiáº¿u {code} khĂ´ng cĂ³ dĂ²ng {act} (MKT_MarketingFeeDetail_CheckDB_MKTFeeDetailNotFound)." });
            if (row.MKTFeeDetailStatus != "A") return Results.BadRequest(new { error = $"DĂ²ng Ä‘ang {row.MKTFeeDetailStatus}, chá»‰ nháº­p tiá»n há»— trá»£ khi dĂ²ng 'A' (MKT_MarketingFeeDetail_CheckDB_MKTFeeDetailStatusNotMatched)." });

            if (dto.TotalHTCSuport < 0m)
                return Results.BadRequest(new { error = "Tiá»n há»— trá»£ khĂ´ng Ä‘Æ°á»£c Ă¢m (MKT_MarketingFeeDetailUpdateHTCLimit_InvalidPrice01)." });
            var total = dto.TotalHTCSuport ?? 0m;
            if (total > 0m && row.StatusInvoice != "A")
                return Results.BadRequest(new { error = "Chá»‰ nháº­p Ä‘Æ°á»£c tiá»n há»— trá»£ khi hoĂ¡ Ä‘Æ¡n Ä‘Ă­nh kĂ¨m Ä‘Ă£ Ä‘Æ°á»£c duyá»‡t (MKT_MarketingFeeDetailUpdateHTCLimit_InvalidTotalHTCSuport_StatusInvoiceNotMatch)." });
            row.TotalHTCSuport = total;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { code, act, row.TotalHTCSuport });
        }).RequireAuthorization();


        // Duyá»‡t / tá»« chá»‘i Má»˜T dĂ²ng. Nguá»“n tĂ¡ch thĂ nh hai hĂ m riĂªng nhÆ°ng thĂ¢n giá»‘ng há»‡t, chá»‰ khĂ¡c giĂ¡ trá»‹ Ä‘Ă­ch.
        app.MapPost("/api/mktfeedetails/approve", async (MktFeeDetailKeyDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await MktFeeDetailSetStatus(dto, "A", db, t, user)).RequireAuthorization();


        app.MapPost("/api/mktfeedetails/reject", async (MktFeeDetailKeyDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await MktFeeDetailSetStatus(dto, "R", db, t, user)).RequireAuthorization();


        app.MapPost("/api/mktfeedetails/delete", async (MktFeeDetailKeyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.MKTFeeCode ?? "").Trim();
            var act = (dto.MKTActivityCode ?? "").Trim();
            var fee = await db.MktFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code);
            if (fee is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ phiáº¿u {code} (MKT_MarketingFee_CheckDB_MKT_MarketingFeeNotFound)." });
            if (fee.MKTStatus != "P" && fee.MKTStatus != "A")
                return Results.BadRequest(new { error = $"Phiáº¿u Ä‘ang {fee.MKTStatus}, chá»‰ xoĂ¡ dĂ²ng khi 'P' hoáº·c 'A' (MKT_MarketingFee_CheckDB_MKTStatusNotMatched)." });
            var row = await db.MktFeeDetails.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.MKTFeeCode == code && d.MKTActivityCode == act);
            if (row is null) return Results.NotFound(new { error = $"Phiáº¿u {code} khĂ´ng cĂ³ dĂ²ng {act} (MKT_MarketingFeeDetail_CheckDB_MKTFeeDetailNotFound)." });
            if (row.MKTFeeDetailStatus != "P")
                return Results.BadRequest(new { error = $"DĂ²ng Ä‘ang {row.MKTFeeDetailStatus}, chá»‰ xoĂ¡ Ä‘Æ°á»£c khi 'P' (MKT_MarketingFeeDetailDelete_InvalidStatus)." });
            var attaches = await db.MktFeeDetailAttaches.Where(a => a.OrgId == t.OrgId && a.MKTFeeCode == code && a.MKTActivityCode == act).ToListAsync();
            db.MktFeeDetailAttaches.RemoveRange(attaches);
            db.MktFeeDetails.Remove(row); // nguá»“n XOĂ THáº¬T
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = $"{code}/{act}" });
        }).RequireAuthorization();


        // ===== Phiáº¿u chi phĂ­ marketing (MKT_MarketingFee â€” port 1:1 cá»¥m 7 hĂ m
        // Get/Create/Update/Finished/Delete/ForceDelete/Approve_New20181115, 2010.HTC BizHTC.Marketing.cs
        // 6764 / 6259 / 6582 / 2981 / 7037 / 7235 / 7395). TWIN: 7/7 hĂ m, cáº£ WS 32-bit láº«n 64-bit. =====
        // đŸ”´ VĂ²ng Ä‘á»i MKTStatus: "P" táº¡o â†’ "A" duyá»‡t / "R" tá»« chá»‘i â†’ "F" káº¿t thĂºc.
        // đŸ”´ HAI cĂ¡ch xoĂ¡ KHĂC Háº²N: Delete chá»‰ khi "P" (vĂ  cháº·n náº¿u cĂ³ dĂ²ng Ä‘Ă£ "A");
        //    ForceDelete chá»‰ khi "A", cĂ³ RBAC CheckHTCDirect, vĂ  xoĂ¡ dĂ¢y chuyá»n Attach + Detail trÆ°á»›c.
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
            if (code.Length < 1) return Results.BadRequest(new { error = "MĂ£ phiáº¿u chi phĂ­ rá»—ng (MKT_MarketingFeeCreate_InvalidMKTFeeCode)." });
            if (await db.MktFees.AnyAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code))
                return Results.BadRequest(new { error = $"Phiáº¿u {code} Ä‘Ă£ tá»“n táº¡i (MKT_MarketingFee_CheckDB_MKT_MarketingFeeExist)." });
            if (name.Length < 1) return Results.BadRequest(new { error = "TĂªn phiáº¿u chi phĂ­ rá»—ng (MKT_MarketingFeeCreate_InvalidMKTFeeName)." });
            if (dealer.Length < 1) return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½." });
            // đŸ”´ #B213 VĂ GUARD NGĂ€Y theo nguá»“n `MKT_MarketingFeeCreate_New20181115`
            //   (`BizHTC.Marketing.cs:6259`, 3B `6259,6581 / 4b5006d5ff4d9ac4a45e12796e914389`, khá»›p cáº£ 2 mĂ¡y):
            //   `if (Convert.ToDateTime(strDateStart).Date > Convert.ToDateTime(strDateEnd).Date)
            //       throw â€¦_InvalidDate;`
            //   â‡’ NgĂ y báº¯t Ä‘áº§u **khĂ´ng Ä‘Æ°á»£c sau** ngĂ y káº¿t thĂºc. Báº£n port trÆ°á»›c **thiáº¿u háº³n** guard nĂ y â‡’ táº¡o
            //     Ä‘Æ°á»£c phiáº¿u chi phĂ­ cĂ³ ká»³ **ngÆ°á»£c**, má»i bĂ¡o cĂ¡o cá»™ng theo ká»³ sáº½ **bá» sĂ³t** phiáº¿u Ä‘Ă³.
            //   â ï¸ Nguá»“n so **theo NGĂ€Y** (`.Date`), nĂªn `Start == End` (cĂ¹ng ngĂ y) lĂ  **há»£p lá»‡**.
            if (dto.DateStart is not null && dto.DateEnd is not null
                && dto.DateStart.Value.Date > dto.DateEnd.Value.Date)
                return Results.BadRequest(new
                {
                    error = "MKT_MarketingFeeCreate_InvalidDate",
                    check = new { dto.DateStart, dto.DateEnd },
                    note = "Nguon: if (Convert.ToDateTime(strDateStart).Date > Convert.ToDateTime(strDateEnd).Date) throw _InvalidDate. So THEO NGAY nen Start == End la HOP LE."
                });

            var rows = dto.Details ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Báº£ng chi tiáº¿t rá»—ng (MKT_MarketingFeeCreate_TableMKTFeeDetailBeBlank)." });
            // Nguá»“n dá»±ng khoĂ¡ "|MKTFeeCode||MKTActivityCode|" Ä‘á»ƒ báº¯t TRĂ™NG ngay trong báº£ng Ä‘áº§u vĂ o.
            var seen = new HashSet<string>();
            foreach (var r in rows)
            {
                var act = (r.MKTActivityCode ?? "").Trim();
                if (!seen.Add($"|{code}||{act}|"))
                    return Results.BadRequest(new { error = $"Hoáº¡t Ä‘á»™ng {act} bá»‹ láº·p trong phiáº¿u (MKT_MarketingFeeCreate_DuplicateKeyMKTFeeDetail)." });
                if (r.Qty is null) return Results.BadRequest(new { error = $"Hoáº¡t Ä‘á»™ng {act}: Sá»‘ lÆ°á»£ng rá»—ng (MKT_MarketingFeeCreate_InvalidMKTFeeDetailQty)." });
                if (r.Qty <= 0) return Results.BadRequest(new { error = $"Hoáº¡t Ä‘á»™ng {act}: Sá»‘ lÆ°á»£ng pháº£i > 0 (MKT_MarketingFeeCreate_InvalidMKTFeeDetailQty1)." });
                if (r.Price is null) return Results.BadRequest(new { error = $"Hoáº¡t Ä‘á»™ng {act}: ÄÆ¡n giĂ¡ rá»—ng (MKT_MarketingFeeCreate_InvalidMKTFeeDetailPrice)." });
                if (r.Price < 0m) return Results.BadRequest(new { error = $"Hoáº¡t Ä‘á»™ng {act}: ÄÆ¡n giĂ¡ pháº£i >= 0 (MKT_MarketingFeeCreate_InvalidMKTFeeDetailPrice1)." });
                // Guard nguá»“n: hoáº¡t Ä‘á»™ng pháº£i tá»“n táº¡i VĂ€ Ä‘ang Active ("1").
                var ok = await db.MktActivities.AnyAsync(x => x.OrgId == t.OrgId && x.MKTActivityCode == act && x.FlagActive == "1");
                if (!ok) return Results.BadRequest(new { error = $"Hoáº¡t Ä‘á»™ng {act} khĂ´ng tá»“n táº¡i hoáº·c Ä‘Ă£ ngÆ°ng." });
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


        // Sá»­a pháº§n Ä‘áº§u: nguá»“n chá»‰ cho khi phiáº¿u cĂ²n "P", vĂ  luĂ´n ghi 4 cá»™t Name/DateStart/DateEnd/Remark.
        app.MapPost("/api/mktfees/update", async (MktFeeUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.MKTFeeCode ?? "").Trim();
            var row = await db.MktFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code);
            if (row is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ phiáº¿u {code} (MKT_MarketingFee_CheckDB_MKT_MarketingFeeNotFound)." });
            if (row.MKTStatus != "P") return Results.BadRequest(new { error = $"Phiáº¿u Ä‘ang {row.MKTStatus}, chá»‰ sá»­a Ä‘Æ°á»£c khi 'P' (MKT_MarketingFee_CheckDB_MKTStatusNotMatched)." });
            var name = (dto.MKTFeeName ?? "").Trim();
            if (name.Length < 1) return Results.BadRequest(new { error = "TĂªn phiáº¿u chi phĂ­ rá»—ng (MKT_MarketingFeeUpdate_InvalidMKTFeeName)." });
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


        // Duyá»‡t / tá»« chá»‘i: nguá»“n dĂ¹ng CHUNG má»™t hĂ m, cá» `bApprove` quyáº¿t Ä‘á»‹nh "A" hay "R".
        app.MapPost("/api/mktfees/approve", async (MktFeeApproveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.MKTFeeCode ?? "").Trim();
            var row = await db.MktFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code);
            if (row is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ phiáº¿u {code} (MKT_MarketingFee_CheckDB_MKT_MarketingFeeNotFound)." });
            if (row.MKTStatus != "P") return Results.BadRequest(new { error = $"Phiáº¿u Ä‘ang {row.MKTStatus}, chá»‰ duyá»‡t Ä‘Æ°á»£c khi 'P' (MKT_MarketingFee_CheckDB_MKTStatusNotMatched)." });
            var dtls = await db.MktFeeDetails.Where(d => d.OrgId == t.OrgId && d.MKTFeeCode == code).AsNoTracking().ToListAsync();
            // Guard nguá»“n: má»i dĂ²ng chi tiáº¿t pháº£i cĂ²n "P" (dĂ²ng Ä‘á»ƒ trá»‘ng tráº¡ng thĂ¡i thĂ¬ bá» qua).
            var bad = dtls.Where(d => !string.IsNullOrWhiteSpace(d.MKTFeeDetailStatus) && d.MKTFeeDetailStatus != "P")
                          .Select(d => d.MKTActivityCode).ToList();
            if (bad.Count > 0) return Results.BadRequest(new { error = $"DĂ²ng chi tiáº¿t khĂ´ng á»Ÿ 'P' (MKT_MarketingFeeApprove_InvalidMKTFeeDetailStatus): {string.Join(", ", bad.Take(10))}." });

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.MKTStatus = dto.Approve == false ? "R" : "A";
            row.ApprovedDate = now; row.ApprovedBy = who; row.LogLUDateTime = now; row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.MKTFeeCode, row.MKTStatus });
        }).RequireAuthorization();


        // Káº¿t thĂºc phiáº¿u: "A" â†’ "F".
        // đŸ”´ C0-bug6 â€” nguá»“n viáº¿t guard "A hoáº·c R" thĂ nh `!= "A" || != "R"`, biá»ƒu thá»©c LUĂ”N ÄĂNG nĂªn hĂ m
        //    Finished cá»§a legacy khĂ´ng bao giá» cháº¡y lá»t. á» Ä‘Ă¢y port theo **Ă Äá»NH ghi trong comment nguá»“n**
        //    ("Check táº¥t cáº£ HÄ tráº¡ng thĂ¡i lĂ  A hoáº·c R") â€” tá»©c `&&`. KhĂ¡c biá»‡t cĂ³ chá»§ Ä‘Ă­ch, Ä‘Ă£ ghi sá»• Ä‘á»ƒ ngÆ°á»i quyáº¿t.
        app.MapPost("/api/mktfees/finish", async (MktFeeKeyDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.MKTFeeCode ?? "").Trim();
            var row = await db.MktFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code);
            if (row is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ phiáº¿u {code} (MKT_MarketingFee_CheckDB_MKT_MarketingFeeNotFound)." });
            if (row.MKTStatus != "A") return Results.BadRequest(new { error = $"Phiáº¿u Ä‘ang {row.MKTStatus}, chá»‰ káº¿t thĂºc Ä‘Æ°á»£c khi 'A' (MKT_MarketingFee_CheckDB_MKTStatusNotMatched)." });
            var dtls = await db.MktFeeDetails.Where(d => d.OrgId == t.OrgId && d.MKTFeeCode == code).ToListAsync();
            if (dtls.Count == 0) return Results.BadRequest(new { error = "Phiáº¿u khĂ´ng cĂ³ dĂ²ng chi tiáº¿t nĂ o (MKT_MarketingFeeFinished_MKTDetailTableBlank)." });

            var acts = dtls.Select(d => d.MKTActivityCode).ToList();
            var actMap = await db.MktActivities.Where(x => x.OrgId == t.OrgId && acts.Contains(x.MKTActivityCode))
                .ToDictionaryAsync(x => x.MKTActivityCode);
            foreach (var d in dtls)
            {
                if (d.MKTFeeDetailStatus != "A" && d.MKTFeeDetailStatus != "R")
                    return Results.BadRequest(new { error = $"DĂ²ng {d.MKTActivityCode} chÆ°a chá»‘t (tráº¡ng thĂ¡i {d.MKTFeeDetailStatus}), pháº£i lĂ  'A' hoáº·c 'R' (MKT_MarketingFeeFinished_InvalidMKTFeeDetailStatus)." });
                if (d.MKTFeeDetailStatus != "A") continue; // chá»‰ dĂ²ng Ä‘Æ°á»£c duyá»‡t má»›i bá»‹ soi há»“ sÆ¡
                actMap.TryGetValue(d.MKTActivityCode, out var act);
                // Ba cá» há»“ sÆ¡ chá»‰ báº¯t buá»™c khi hoáº¡t Ä‘á»™ng báº­t cá» = "1"â€¦
                if (act?.FlagDesignImage == "1" && d.StatusDesignImage != "A")
                    return Results.BadRequest(new { error = $"DĂ²ng {d.MKTActivityCode}: áº£nh thiáº¿t káº¿ chÆ°a Ä‘Æ°á»£c duyá»‡t (MKT_MarketingFeeFinished_InvalidStatusDesignImage)." });
                if (act?.FlagActualImage == "1" && d.StatusActualImage != "A")
                    return Results.BadRequest(new { error = $"DĂ²ng {d.MKTActivityCode}: áº£nh thá»±c táº¿ chÆ°a Ä‘Æ°á»£c duyá»‡t (MKT_MarketingFeeFinished_InvalidStatusActualImage)." });
                if (act?.FlagContract == "1" && d.StatusContract != "A")
                    return Results.BadRequest(new { error = $"DĂ²ng {d.MKTActivityCode}: há»£p Ä‘á»“ng chÆ°a Ä‘Æ°á»£c duyá»‡t (MKT_MarketingFeeFinished_InvalidStatusContract)." });
                // â€¦riĂªng hoĂ¡ Ä‘Æ¡n KHĂ”NG cĂ³ cá» gate, nguá»“n LUĂ”N báº¯t buá»™c "A".
                if (d.StatusInvoice != "A")
                    return Results.BadRequest(new { error = $"DĂ²ng {d.MKTActivityCode}: hoĂ¡ Ä‘Æ¡n chÆ°a Ä‘Æ°á»£c duyá»‡t (MKT_MarketingFeeFinished_InvalidStatusInvoice)." });
            }
            row.MKTStatus = "F";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.MKTFeeCode, row.MKTStatus });
        }).RequireAuthorization();


        // XoĂ¡ thÆ°á»ng: chá»‰ khi "P", vĂ  CHáº¶N náº¿u Ä‘Ă£ cĂ³ dĂ²ng chi tiáº¿t Ä‘Æ°á»£c duyá»‡t.
        app.MapPost("/api/mktfees/delete", async (MktFeeKeyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.MKTFeeCode ?? "").Trim();
            var row = await db.MktFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code);
            if (row is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ phiáº¿u {code} (MKT_MarketingFee_CheckDB_MKT_MarketingFeeNotFound)." });
            if (row.MKTStatus != "P") return Results.BadRequest(new { error = $"Phiáº¿u Ä‘ang {row.MKTStatus}, chá»‰ xoĂ¡ Ä‘Æ°á»£c khi 'P' (MKT_MarketingFee_CheckDB_MKTStatusNotMatched)." });
            var dtls = await db.MktFeeDetails.Where(d => d.OrgId == t.OrgId && d.MKTFeeCode == code).ToListAsync();
            var approved = dtls.Where(d => d.MKTFeeDetailStatus == "A").Select(d => d.MKTActivityCode).ToList();
            if (approved.Count > 0)
                return Results.BadRequest(new { error = $"ÄĂ£ cĂ³ dĂ²ng Ä‘Æ°á»£c duyá»‡t, khĂ´ng xoĂ¡ Ä‘Æ°á»£c (MKT_MarketingFeeDelete_InvalidStatus): {string.Join(", ", approved.Take(10))}." });
            var attaches = await db.MktFeeDetailAttaches.Where(a => a.OrgId == t.OrgId && a.MKTFeeCode == code).ToListAsync();
            db.MktFeeDetailAttaches.RemoveRange(attaches);
            db.MktFeeDetails.RemoveRange(dtls);
            db.MktFees.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        // XoĂ¡ cÆ°á»¡ng cháº¿: NGÆ¯á»¢C Láº I â€” chá»‰ khi phiáº¿u ÄĂƒ DUYá»†T ("A"), xoĂ¡ dĂ¢y chuyá»n Attach + Detail rá»“i má»›i xoĂ¡ Ä‘áº§u.
        // â ï¸ Nguá»“n cĂ²n má»™t cĂ¢u xoĂ¡ `MKT_MarketingFeeAttach` nhÆ°ng ÄANG Bá» COMMENT â€” báº£ng Ä‘Ă³ chÆ°a port, ghi ná»£.
        // â ï¸ RBAC `myCommon_CheckHTCDirect` cá»§a nguá»“n chÆ°a port (ná»£ chung toĂ n fleet).
        app.MapPost("/api/mktfees/forcedelete", async (MktFeeKeyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.MKTFeeCode ?? "").Trim();
            var row = await db.MktFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code);
            if (row is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ phiáº¿u {code} (MKT_MarketingFee_CheckDB_MKT_MarketingFeeNotFound)." });
            if (row.MKTStatus != "A") return Results.BadRequest(new { error = $"XoĂ¡ cÆ°á»¡ng cháº¿ chá»‰ Ă¡p dá»¥ng cho phiáº¿u Ä‘Ă£ duyá»‡t ('A'), phiáº¿u Ä‘ang {row.MKTStatus} (MKT_MarketingFee_CheckDB_MKTStatusNotMatched)." });
            var dtls = await db.MktFeeDetails.Where(d => d.OrgId == t.OrgId && d.MKTFeeCode == code).ToListAsync();
            var attaches = await db.MktFeeDetailAttaches.Where(a => a.OrgId == t.OrgId && a.MKTFeeCode == code).ToListAsync();
            db.MktFeeDetailAttaches.RemoveRange(attaches);
            db.MktFeeDetails.RemoveRange(dtls);
            db.MktFees.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { forceDeleted = code, detailsRemoved = dtls.Count, attachesRemoved = attaches.Count });
        }).RequireAuthorization();


        // ===== Master LOáº I hoáº¡t Ä‘á»™ng marketing (Mst_MarketingActivityType â€” port 1:1 cá»¥m 4 hĂ m
        // Get/_Create/_Update/_Delete_New20181115, 2010.HTC BizHTC.Marketing.cs 90/260/416/579) =====
        // đŸ”´ Delete cá»§a nguá»“n lĂ  XOĂ THáº¬T (DataRow.Delete()), KHĂ”NG pháº£i háº¡ FlagActive â€” vĂ  nguá»“n KHĂ”NG
        //    kiá»ƒm tra loáº¡i nĂ y cĂ²n hoáº¡t Ä‘á»™ng nĂ o Ä‘ang dĂ¹ng. Port giá»¯ nguyĂªn hĂ nh vi, chá»‰ tráº£ kĂ¨m sá»‘ hoáº¡t Ä‘á»™ng
        //    sáº½ bá»‹ má»“ cĂ´i Ä‘á»ƒ ngÆ°á»i dĂ¹ng tháº¥y (`orphaned`), khĂ´ng tá»± Ă½ thĂªm guard nguá»“n khĂ´ng cĂ³.
        // đŸ”´ FlagActive theo TConst.Flag: "1" = Active, "0" = Inactive (KHĂ”NG pháº£i "Y"/"N").
        // â ï¸ RBAC nguá»“n CheckHTCDirect chÆ°a port â€” ná»£ chung toĂ n fleet.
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
            if (code.Length < 1) return Results.BadRequest(new { error = "MĂ£ loáº¡i hoáº¡t Ä‘á»™ng rá»—ng." });
            if (name.Length < 1) return Results.BadRequest(new { error = "TĂªn loáº¡i hoáº¡t Ä‘á»™ng rá»—ng." });
            // Guard nguá»“n CheckDB vá»›i FlagExistToCheck = Flag.No: mĂ£ PHáº¢I chÆ°a tá»“n táº¡i.
            if (await db.MktActivityTypes.AnyAsync(x => x.OrgId == t.OrgId && x.MKTActivityTypeCode == code))
                return Results.BadRequest(new { error = $"Loáº¡i hoáº¡t Ä‘á»™ng {code} Ä‘Ă£ tá»“n táº¡i." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            db.MktActivityTypes.Add(new MktActivityType
            {
                OrgId = t.OrgId, MKTActivityTypeCode = code, MKTActivityTypeName = name,
                FlagActive = "1", // nguá»“n luĂ´n táº¡o á»Ÿ tráº¡ng thĂ¡i Active
                Remark = dto.Remark, CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who,
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { code, flagActive = "1" });
        }).RequireAuthorization();


        // Nguá»“n dĂ¹ng `Ft_Cols_Upd` â€” danh sĂ¡ch cá»™t Ä‘Æ°á»£c phĂ©p sá»­a; cá»™t khĂ´ng cĂ³ trong danh sĂ¡ch thĂ¬ GIá»® NGUYĂN.
        app.MapPost("/api/mktactivitytypes/update", async (MktActivityTypeUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.MKTActivityTypeCode ?? "").Trim();
            var row = await db.MktActivityTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTActivityTypeCode == code);
            if (row is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ loáº¡i hoáº¡t Ä‘á»™ng {code}." });
            var cols = (dto.Cols ?? new()).Select(c => c.Trim().ToUpperInvariant()).ToHashSet();
            // đŸ”´ #B85 Sá»¬A Lá»†CH PARITY: nguá»“n so `strFt_Cols_Upd.Contains("<Báº£ng>.<Cá»™t>".ToUpper())` â€”
            //    **so CHUá»–I CON trĂªn tĂªn Äáº¦Y Äá»¦ `Báº£ng.Cá»™t`**, khĂ´ng pháº£i so pháº§n tá»­ theo tĂªn cá»™t tráº§n.
            //    Port cÅ© dĂ¹ng `cols.Contains(<tĂªn cá»™t tráº§n>)` â‡’ client gá»­i Ä‘Ăºng Ä‘á»‹nh dáº¡ng cá»§a nguá»“n
            //    (`"Mst_MarketingActivityType.MKTActivityTypeName"`) sáº½ **KHĂ”NG khá»›p** vĂ  endpoint
            //    **chá»‰ ghi `LogLU*` rá»“i tráº£ 200** â€” sá»­a khĂ´ng Äƒn, khĂ´ng bĂ¡o lá»—i.
            //    Nay cháº¥p nháº­n **cáº£ hai** dáº¡ng: tĂªn tráº§n vĂ  tĂªn Ä‘áº§y Ä‘á»§ `Báº£ng.Cá»™t` (so chuá»—i con nhÆ° nguá»“n).
            bool Upd(string c)
            {
                var u = c.ToUpperInvariant();
                return cols.Any(x => x == u || x.EndsWith("." + u, StringComparison.Ordinal) || x.Contains(u, StringComparison.Ordinal));
            }

            if (Upd("MKTActivityTypeName"))
            {
                var name = (dto.MKTActivityTypeName ?? "").Trim();
                if (name.Length < 1) return Results.BadRequest(new { error = "TĂªn loáº¡i hoáº¡t Ä‘á»™ng rá»—ng." });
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
            if (row is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ loáº¡i hoáº¡t Ä‘á»™ng {code}." });
            // Nguá»“n XOĂ THáº¬T vĂ  KHĂ”NG cháº·n khi cĂ²n hoáº¡t Ä‘á»™ng tham chiáº¿u â€” chá»‰ bĂ¡o láº¡i sá»‘ bá»‹ má»“ cĂ´i.
            var orphaned = await db.MktActivities.CountAsync(x => x.OrgId == t.OrgId && x.MKTActivityTypeCode == code);
            db.MktActivityTypes.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code, orphaned });
        }).RequireAuthorization();


        // ===== Master HOáº T Äá»˜NG marketing (Mst_MarketingActivity â€” port 1:1 cá»¥m 4 hĂ m, BizHTC.Marketing.cs
        // 766 / 977 / 1164 / 1359; hĂ m Update cá»§a nguá»“n viáº¿t thÆ°á»ng chá»¯ n: `_Update_new20181115`) =====
        // đŸ”´ Guard FK: MKTActivityTypeCode PHáº¢I tá»“n táº¡i trong Mst_MarketingActivityType â€” kiá»ƒm á»Ÿ Cáº¢ Create LáºªN Update.
        // đŸ”´ Ba cá» há»“ sÆ¡: FlagDesignImage (áº£nh thiáº¿t káº¿) / FlagActualImage (áº£nh thá»±c táº¿) / FlagContract (há»£p Ä‘á»“ng).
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
            if (code.Length < 1) return Results.BadRequest(new { error = "MĂ£ hoáº¡t Ä‘á»™ng rá»—ng." });
            if (name.Length < 1) return Results.BadRequest(new { error = "TĂªn hoáº¡t Ä‘á»™ng rá»—ng." });
            if (await db.MktActivities.AnyAsync(x => x.OrgId == t.OrgId && x.MKTActivityCode == code))
                return Results.BadRequest(new { error = $"Hoáº¡t Ä‘á»™ng {code} Ä‘Ă£ tá»“n táº¡i." });
            // đŸ”´ Guard FK cá»§a nguá»“n: loáº¡i hoáº¡t Ä‘á»™ng pháº£i cĂ³ tháº­t.
            if (!await db.MktActivityTypes.AnyAsync(x => x.OrgId == t.OrgId && x.MKTActivityTypeCode == typeCode))
                return Results.BadRequest(new { error = $"Loáº¡i hoáº¡t Ä‘á»™ng {typeCode} khĂ´ng tá»“n táº¡i." });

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
            if (row is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ hoáº¡t Ä‘á»™ng {code}." });
            var cols = (dto.Cols ?? new()).Select(c => c.Trim().ToUpperInvariant()).ToHashSet();
            // đŸ”´ #B85 Sá»¬A Lá»†CH PARITY: nguá»“n so `strFt_Cols_Upd.Contains("<Báº£ng>.<Cá»™t>".ToUpper())` â€”
            //    **so CHUá»–I CON trĂªn tĂªn Äáº¦Y Äá»¦ `Báº£ng.Cá»™t`**, khĂ´ng pháº£i so pháº§n tá»­ theo tĂªn cá»™t tráº§n.
            //    Port cÅ© dĂ¹ng `cols.Contains(<tĂªn cá»™t tráº§n>)` â‡’ client gá»­i Ä‘Ăºng Ä‘á»‹nh dáº¡ng cá»§a nguá»“n
            //    (`"Mst_MarketingActivityType.MKTActivityTypeName"`) sáº½ **KHĂ”NG khá»›p** vĂ  endpoint
            //    **chá»‰ ghi `LogLU*` rá»“i tráº£ 200** â€” sá»­a khĂ´ng Äƒn, khĂ´ng bĂ¡o lá»—i.
            //    Nay cháº¥p nháº­n **cáº£ hai** dáº¡ng: tĂªn tráº§n vĂ  tĂªn Ä‘áº§y Ä‘á»§ `Báº£ng.Cá»™t` (so chuá»—i con nhÆ° nguá»“n).
            bool Upd(string c)
            {
                var u = c.ToUpperInvariant();
                return cols.Any(x => x == u || x.EndsWith("." + u, StringComparison.Ordinal) || x.Contains(u, StringComparison.Ordinal));
            }

            if (Upd("MKTActivityName"))
            {
                var name = (dto.MKTActivityName ?? "").Trim();
                if (name.Length < 1) return Results.BadRequest(new { error = "TĂªn hoáº¡t Ä‘á»™ng rá»—ng." });
                row.MKTActivityName = name;
            }
            if (Upd("MKTActivityTypeCode"))
            {
                var typeCode = (dto.MKTActivityTypeCode ?? "").Trim();
                // đŸ”´ Nguá»“n kiá»ƒm FK láº¡i á»Ÿ Update, khĂ´ng chá»‰ á»Ÿ Create.
                if (!await db.MktActivityTypes.AnyAsync(x => x.OrgId == t.OrgId && x.MKTActivityTypeCode == typeCode))
                    return Results.BadRequest(new { error = $"Loáº¡i hoáº¡t Ä‘á»™ng {typeCode} khĂ´ng tá»“n táº¡i." });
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
            if (row is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ hoáº¡t Ä‘á»™ng {code}." });
            db.MktActivities.Remove(row); // nguá»“n XOĂ THáº¬T
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        app.MapGet("/api/rptmarketing", async (AppDbContext db, ITenantContext t, string? mktYear, string? dealerCode, string? rptStatus) =>
        {
            // #4578 (tag láº·p láº¡i trong thĂ¢n route â€” header cá»¥m bá»‹ helper MktYearValid cháº¯n khá»i backward-scan)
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
            if (!MktYearValid(year)) return Results.BadRequest(new { error = "NÄƒm khĂ´ng há»£p lá»‡ (4 chá»¯ sá»‘, 1900..2100)." });
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DealerCode)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Báº£ng Rpt_Marketing Ä‘áº§u vĂ o rá»—ng." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            foreach (var r in rows)
            {
                var neg = MktNegative(r);
                if (neg is not null) return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {r.DealerCode}: {neg}" });
                // đŸ”´ Guard nguá»“n Rpt_MarketingActive_CheckDB vá»›i FlagExistToCheck = "N": cáº·p (nÄƒm, Ä‘áº¡i lĂ½) PHáº¢I CHÆ¯A cĂ³.
                var dup = await db.RptMarketings.AnyAsync(x => x.OrgId == t.OrgId && x.MKTYear == year && x.DealerCode == r.DealerCode);
                if (dup) return Results.BadRequest(new { error = $"NÄƒm {year} Ä‘Ă£ cĂ³ dĂ²ng cho Ä‘áº¡i lĂ½ {r.DealerCode}." });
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


        // đŸ”´ Nguá»“n XOĂ TRáº®NG cáº£ nÄƒm rá»“i insert láº¡i â€” thay tháº¿ toĂ n bá»™, khĂ´ng merge theo Ä‘áº¡i lĂ½.
        app.MapPost("/api/rptmarketing/updatemulti", async (RptMarketingCreateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var year = (dto.MKTYear ?? "").Trim();
            if (!MktYearValid(year)) return Results.BadRequest(new { error = "NÄƒm khĂ´ng há»£p lá»‡ (4 chá»¯ sá»‘, 1900..2100)." });
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DealerCode)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Báº£ng Rpt_Marketing Ä‘áº§u vĂ o rá»—ng." });
            foreach (var r in rows)
            {
                var neg = MktNegative(r);
                if (neg is not null) return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {r.DealerCode}: {neg}" });
            }
            var old = await db.RptMarketings.Where(x => x.OrgId == t.OrgId && x.MKTYear == year).ToListAsync();
            // Guard nguá»“n Rpt_MarketingActive_CheckDB_Year: cáº£ nÄƒm pháº£i Ä‘ang chá» duyá»‡t.
            var notPending = old.Where(x => x.RptStatus != "P").Select(x => x.DealerCode).Distinct().ToList();
            if (notPending.Count > 0)
                return Results.BadRequest(new { error = $"NÄƒm {year} Ä‘Ă£ duyá»‡t/khoĂ¡ á»Ÿ cĂ¡c Ä‘áº¡i lĂ½: {string.Join(", ", notPending.Take(10))}." });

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


        // Sá»­a Má»˜T dĂ²ng: nguá»“n chá»‰ ghi cá»™t cĂ³ giĂ¡ trá»‹ parse Ä‘Æ°á»£c (alColumnEffective); Remark luĂ´n ghi Ä‘Ă¨.
        app.MapPost("/api/rptmarketing/update", async (RptMarketingUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var year = (dto.MKTYear ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim();
            var row = await db.RptMarketings.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTYear == year && x.DealerCode == dealer);
            if (row is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ dĂ²ng marketing nÄƒm {year} cho Ä‘áº¡i lĂ½ {dealer}." });
            // Guard nguá»“n: chá»‰ sá»­a Ä‘Æ°á»£c khi cĂ²n chá» duyá»‡t.
            if (row.RptStatus != "P") return Results.BadRequest(new { error = $"DĂ²ng Ä‘ang á»Ÿ tráº¡ng thĂ¡i {row.RptStatus}, chá»‰ sá»­a Ä‘Æ°á»£c khi 'P'." });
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
            row.Remark = dto.Remark; // nguá»“n luĂ´n ghi Remark, ká»ƒ cáº£ rá»—ng
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.MKTYear, row.DealerCode, row.RptStatus });
        }).RequireAuthorization();


        // đŸ”´ Duyá»‡t Cáº¢ NÄ‚M má»™t phĂ¡t (nguá»“n: update â€¦ where MKTYear = @strMKTYear), khĂ´ng nháº­n DealerCode.
        app.MapPost("/api/rptmarketing/approve", async (RptMarketingApproveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var year = (dto.MKTYear ?? "").Trim();
            if (!MktYearValid(year)) return Results.BadRequest(new { error = "NÄƒm khĂ´ng há»£p lá»‡ (4 chá»¯ sá»‘, 1900..2100)." });
            var rows = await db.RptMarketings.Where(x => x.OrgId == t.OrgId && x.MKTYear == year).ToListAsync();
            if (rows.Count == 0) return Results.BadRequest(new { error = $"NÄƒm {year} chÆ°a cĂ³ dĂ²ng marketing nĂ o." });
            var notPending = rows.Where(x => x.RptStatus != "P").Select(x => x.DealerCode).Distinct().ToList();
            if (notPending.Count > 0)
                return Results.BadRequest(new { error = $"NÄƒm {year} cĂ³ dĂ²ng khĂ´ng á»Ÿ tráº¡ng thĂ¡i 'P': {string.Join(", ", notPending.Take(10))}." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            foreach (var r in rows) { r.RptStatus = "A"; r.LogLUDateTime = now; r.LogLUBy = who; }
            await db.SaveChangesAsync();
            return Results.Ok(new { approved = rows.Count, mktYear = year, rptStatus = "A" });
        }).RequireAuthorization();


        // #5597 â€” Nháº­t kĂ½ gá»i API SBHOnline (OS_SBHOnline_Log â€” port 1:1 OS_SBHOnline_Log_Create,
        // 2010.HTC BizHTC.DealerSales.cs:4433; 17 Ä‘iá»ƒm gá»i á»Ÿ Biz.HTC.WH.cs + Biz.HTC.WH.hkt.cs) =====
        // đŸ”´ HAI trá»¥c tĂªn khĂ¡c nhau: `FuncCall` = hĂ m nghiá»‡p vá»¥ ERP kĂ­ch hoáº¡t (DealerSalesDealCreate /
        //    DealerSalesDealUpdateMulti / DealerSalesDealDelete); `FuncCode` = lá»‡nh API SBHOnline
        //    (fleet_owner_create / fleet_owner_update / fleet_create / fleet_update / fleet_car_id).
        // đŸ”´ `ErrCode` KHĂ”NG pháº£i mĂ£ sá»‘: "0" = thĂ nh cĂ´ng, ngÆ°á»£c láº¡i lĂ  THĂ”NG ÄIá»†P lá»—i nguyĂªn vÄƒn
        //    (`response.errorMessage`, hoáº·c `ex.Message + "/" + response.errorMessage`).
        // đŸ”´ Nguá»“n KHĂ”NG cĂ³ guard nĂ o (`#region // Check` Rá»–NG, xĂ¡c nháº­n láº¡i táº¡i chá»—) vĂ  catch nuá»‘t trá»n
        //    (khĂ´ng rollback, khĂ´ng tráº£ lá»—i ra ngoĂ i) â‡’ POST khĂ´ng bao giá» tráº£ 4xx vĂ¬ lĂ½ do nghiá»‡p vá»¥ â€” Ä‘Ă¢y lĂ 
        //    log ghi-vĂ -quĂªn, lá»—i khi GHI LOG khĂ´ng Ä‘Æ°á»£c phĂ©p lĂ m há»ng giao dá»‹ch nghiá»‡p vá»¥ chĂ­nh Ä‘ang gá»i nĂ³.
        app.MapGet("/api/sbhonlineapilogs", async (AppDbContext db, ITenantContext t, string? dealNo, string? carId, string? funcCall, string? funcCode, string? createdBy, bool? onlyError) =>
        {
            // #5597
            var qy = db.SbhOnlineApiLogs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo)) qy = qy.Where(x => x.DealNo == dealNo);
            if (!string.IsNullOrWhiteSpace(carId)) qy = qy.Where(x => x.CarId == carId);
            if (!string.IsNullOrWhiteSpace(funcCall)) qy = qy.Where(x => x.FuncCall == funcCall);
            if (!string.IsNullOrWhiteSpace(funcCode)) qy = qy.Where(x => x.FuncCode == funcCode);
            if (!string.IsNullOrWhiteSpace(createdBy)) qy = qy.Where(x => x.CreatedBy == createdBy);
            // `ErrCode` khĂ¡c "0" nghÄ©a lĂ  lá»—i â€” báº£n thĂ¢n nĂ³ CHĂNH LĂ€ thĂ´ng Ä‘iá»‡p lá»—i.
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
            // #5597 â€” Nguá»“n khĂ´ng kiá»ƒm tra gĂ¬ cáº£ (region Check rá»—ng) â€” giá»¯ nguyĂªn, chá»‰ chuáº©n hoĂ¡ khoáº£ng tráº¯ng.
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


        // ===== Nháº­t kĂ½ Ä‘áº©y xe Ä‘Ă£ bĂ¡n sang CarService (DLS_LogCarSv â€” port 1:1 DSL_LogCarSvCreate,
        // 2010.HTC BizHTC.DealerSales.cs:3974 / DSL_LogCarSvGet_New20181115:4104).
        // TWIN: cáº£ WSHTC 32-bit (WSHTC.cs:26209) láº«n 64-bit Ä‘á»u gá»i cĂ¹ng báº£n `_New20181115`. =====
        // đŸ”´ `ErrCode = "0"` lĂ  THĂ€NH CĂ”NG; khĂ¡c "0" lĂ  mĂ£ lá»—i CarService tráº£ vá».
        // đŸ”´ `FuncCode`: nhĂ¡nh thĂ nh cĂ´ng ghi tĂªn lá»‡nh (`SerCustomerCarSalesCreate`, `OS_Ser_CarSalesUpd`,
        //    `OS_Ser_CarSalesDelX`); nhĂ¡nh lá»—i ghi `PVal` â€” function code nÆ¡i phĂ¡t sinh lá»—i.
        // đŸ”´ Nguá»“n NUá»T lá»—i (catch chá»‰ rollback, khĂ´ng nĂ©m): ghi log há»ng KHĂ”NG Ä‘Æ°á»£c lĂ m há»ng luá»“ng bĂ¡n xe.
        //    VĂ¬ váº­y POST dÆ°á»›i Ä‘Ă¢y tráº£ 200 kĂ¨m `logged=false` + `reason` thay vĂ¬ 400.
        // â ï¸ Nguá»“n lá»c thĂªm theo `Mst_Dealer.BUCode like @strBUPatternOfUser` (RBAC) â€” ná»£ chung toĂ n fleet.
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
            // Tiá»‡n dá»¥ng: chá»‰ láº¥y cĂ¡c láº§n Ä‘áº©y Lá»–I (ErrCode khĂ¡c "0").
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
            // đŸ”´ Guard nguá»“n, nhÆ°ng tháº¥t báº¡i thĂ¬ NUá»T (khĂ´ng nĂ©m) â€” Ä‘Ăºng nhÆ° `catch` cá»§a `DSL_LogCarSvCreate`.
            // MinLengthCode = 5 (TConst.HTCConst, Const.Main.cs:322).
            string? reason = null;
            if (dealNo.Length < 5) reason = "DealNo ngáº¯n hÆ¡n MinLengthCode (5).";
            else if (vin.Length < 1) reason = "VIN rá»—ng.";
            else if (carId.Length < 1) reason = "CarId rá»—ng.";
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


        // ===== Nháº­t kĂ½ gá»i API GPS (GPS_LogGPS â€” port 1:1 GPS_LogGPS_Add,
        // 2010.HTC StorageFG/BizHTC.ConnGPSVelocaDMS.cs:1476) ===== #4217
        // đŸ”´ Má»—i láº§n gá»i API ghi HAI dĂ²ng chung má»™t `LogId`: "RQ" trÆ°á»›c khi gá»­i (Status rá»—ng á»Ÿ lá»i gá»i, nhÆ°ng
        //    nguá»“n CHUáº¨N HOĂ rá»—ngâ†’"NOTDATA" ngay trong GPS_LogGPS_Add:1503 trÆ°á»›c khi lÆ°u DB) vĂ 
        //    "RS" sau khi nháº­n (Status = káº¿t quáº£, hoáº·c "FALSE" khi lá»—i). Endpoint dÆ°á»›i Ä‘Ă¢y phÆ¡i Ä‘Ăºng mĂ´ hĂ¬nh Ä‘Ă³.
        // đŸ”´ `FunctionType` theo `TConst.TypeCallGPS`: MAPVIN Â· OUTSTO Â· GETADDRESSONLINE Â· SEARCHADDRESSS Â·
        //    DMSUNMAPVIN (giá»¯ nguyĂªn "SEARCHADDRESSS" thá»«a má»™t chá»¯ S cá»§a nguá»“n).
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


        // Ghi má»™t dĂ²ng nháº­t kĂ½ (dĂ¹ng cho cáº£ RQ láº«n RS â€” Ä‘Ăºng nhÆ° nguá»“n gá»i cĂ¹ng má»™t hĂ m `GPS_LogGPS_Add`).
        app.MapPost("/api/gpscalllogs", async (GpsCallLogDto dto, AppDbContext db, ITenantContext t) =>
        {
            var logType = (dto.LogType ?? "RQ").Trim().ToUpperInvariant();
            if (logType is not ("RQ" or "RS")) return Results.BadRequest(new { error = "LogType = RQ | RS (TConst.LogTypeGPS)." });
            var fnType = string.IsNullOrWhiteSpace(dto.FunctionType) ? null : dto.FunctionType!.Trim().ToUpperInvariant();
            string[] okTypes = { "MAPVIN", "OUTSTO", "GETADDRESSONLINE", "SEARCHADDRESSS", "DMSUNMAPVIN" };
            if (fnType is not null && !okTypes.Contains(fnType))
                return Results.BadRequest(new { error = $"FunctionType khĂ´ng há»£p lá»‡. Cho phĂ©p: {string.Join(", ", okTypes)}." });
            var logId = string.IsNullOrWhiteSpace(dto.LogId) ? Guid.NewGuid().ToString("N") : dto.LogId!.Trim();
            // #4217 â€” nguá»“n StandardizeParam(Status) rá»“i Ă©p "NOTDATA" náº¿u rá»—ng (ConnGPSVelocaDMS.cs:1502-1503), KHĂ”NG Ä‘á»ƒ rá»—ng nhÆ° port cÅ©.
            var status = logType == "RQ" ? "" : (dto.Status ?? "");
            if (string.IsNullOrEmpty(status)) status = "NOTDATA";
            var row = new GpsCallLog
            {
                OrgId = t.OrgId, LogId = logId, LogType = logType,
                Status = status,
                Exception = dto.Exception, DataSend = dto.DataSend, DataResponse = dto.DataResponse,
                IDMSKey = dto.IDMSKey, FunctionName = dto.FunctionName, FunctionType = fnType,
                Trycount = string.IsNullOrWhiteSpace(dto.Trycount) ? "1" : dto.Trycount, // nguá»“n luĂ´n truyá»n "1"
                Url = dto.Url, Remark = dto.Remark,
            };
            db.GpsCallLogs.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.LogId, row.LogType, row.FunctionType, row.Status });
        }).RequireAuthorization();


        // Tra má»™t láº§n gá»i trá»n váº¹n: ghĂ©p cáº·p RQ + RS theo LogId.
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


        // ===== Káº¿ hoáº¡ch bĂ¡n láº» theo thĂ¡ng (Rpt_PlanRetail â€” port 1:1 Rpt_PlanRetail_Create/Approve/Cancel/Update,
        // 2010.HTC BizHTC.Report.cs:33001/33644/33900/34417-35072). TWIN: chá»‰ `TERP.WSHTC.64` (95765/95832/95901). =====
        // đŸ”´ Tráº¡ng thĂ¡i `TConst.PRStatus`: "P" má»›i táº¡o Â· "A" duyá»‡t Â· "C" tá»« chá»‘i.
        // â ï¸ Guard pháº£n trá»±c giĂ¡c: **duyá»‡t vĂ o tá»« "P" HOáº¶C "C"** (báº£n Ä‘Ă£ tá»« chá»‘i duyá»‡t láº¡i Ä‘Æ°á»£c);
        //    **tá»« chá»‘i chá»‰ vĂ o tá»« "P"**.
        // đŸ“Œ #30085 (Round 73) â€” `Rpt_PlanRetail_Update` (`FrmRpt_PlanRetailDtl.cs:544` â†’ `BizHTC.Report.cs:34417-35072`):
        // Carry-forward theo CASE trĂªn `PlanTimes` (1-6): má»—i láº§n sá»­a chá»‰ Ă´ `QtyPlanNth` khá»›p Ä‘Ăºng `PlanTimes` hiá»‡n táº¡i
        // láº¥y giĂ¡ trá»‹ Má»I tá»« client, cĂ¡c Ă´ `nth` NHá» HÆ N Ä‘Æ°á»£c chĂ©p láº¡i tá»« dĂ²ng `PlanTimes` ngay trÆ°á»›c Ä‘Ă³ (join `#tbl_Rpt_PlanRetailDtl_Previous`,
        // chá»‰ khi plan trÆ°á»›c Ä‘Ă£ `PRStatus='A'`), kĂ¨m tĂ­nh tá»± Ä‘á»™ng cĂ¡c cá»™t tá»· lá»‡ `QtyNewSignPerTarget`, `QtyRetailedPerPlan`, `QtyRetailAndCtrPerPlan`.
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


        // ===== #30086 (Round 75): Táº¡o káº¿ hoáº¡ch bĂ¡n láº» vĂ  tá»± Ä‘á»™ng Ä‘á»“ng bá»™ Rpt_PlanRetailModel =====
        app.MapPost("/api/planretails", async (PlanRetailDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.PlanMonth)) return Results.BadRequest(new { error = "Cáº§n PlanMonth (YYYY-MM)." });
            if (string.IsNullOrWhiteSpace(dto.PlanTimes)) return Results.BadRequest(new { error = "Cáº§n PlanTimes (láº§n láº­p trong thĂ¡ng)." });
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Cáº§n DealerCode." });
            var month = dto.PlanMonth.Trim(); var times = dto.PlanTimes.Trim(); var dealer = dto.DealerCode.Trim().ToUpperInvariant();
            // KhoĂ¡ nghiá»‡p vá»¥ cá»§a nguá»“n: PlanMonth + PlanTimes + DealerCode.
            if (await db.PlanRetails.AnyAsync(x => x.OrgId == t.OrgId && x.PlanMonth == month && x.PlanTimes == times && x.DealerCode == dealer))
                return Results.BadRequest(new { error = $"Káº¿ hoáº¡ch {month} láº§n {times} cá»§a Ä‘áº¡i lĂ½ {dealer} Ä‘Ă£ tá»“n táº¡i!" });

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
            // Nguá»“n ghi CĂ™NG LĂC báº£ng gá»™p theo model (Rpt_PlanRetailModel) â€” gá»™p tá»« chi tiáº¿t.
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


        // #30086 â€” Báº£ng tá»•ng há»£p model cá»§a káº¿ hoáº¡ch bĂ¡n láº» (Rpt_PlanRetailModel: DealerCode, PlanMonth, PlanTimes, BusinessPlanCode, ModelCode, QtyPlan)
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
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Cáº§n DealerCode." });
            if (string.IsNullOrWhiteSpace(dto.PlanMonth)) return Results.BadRequest(new { error = "Cáº§n PlanMonth." });
            if (string.IsNullOrWhiteSpace(dto.PlanTimes)) return Results.BadRequest(new { error = "Cáº§n PlanTimes." });
            var month = dto.PlanMonth.Trim();
            if (month.Length > 7 && month.EndsWith("-01")) month = month.Substring(0, 7);
            var times = dto.PlanTimes.Trim();
            var dealer = dto.DealerCode.Trim().ToUpperInvariant();
            var h = await db.PlanRetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && (x.PlanMonth == month || x.PlanMonth == dto.PlanMonth.Trim()) && x.PlanTimes == times && x.DealerCode == dealer);
            if (h is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y káº¿ hoáº¡ch {dto.PlanMonth} láº§n {times} cá»§a Ä‘áº¡i lĂ½ {dealer}." });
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
                // Guard nguá»“n `Rpt_PlanRetail_Approve`: strPRStatusListToCheck = "P, C".
                if (h.PRStatus is not ("P" or "C"))
                    return Results.BadRequest(new { error = $"Káº¿ hoáº¡ch Ä‘ang á»Ÿ '{h.PRStatus}' â€” chá»‰ duyá»‡t khi má»›i táº¡o (P) hoáº·c Ä‘Ă£ tá»« chá»‘i (C)." });
                h.PRStatus = "A"; h.ApprovedDate = DateTime.Now; h.ApprovedBy = who;
            }
            else
            {
                // Guard nguá»“n `Rpt_PlanRetail_Cancel`: PRStatus.Pending â‡’ CHá»ˆ tá»« "P".
                if (h.PRStatus != "P")
                    return Results.BadRequest(new { error = $"Káº¿ hoáº¡ch Ä‘ang á»Ÿ '{h.PRStatus}' â€” chá»‰ tá»« chá»‘i khi cĂ²n má»›i táº¡o (P)." });
                h.PRStatus = "C"; h.CancelDate = DateTime.Now; h.CancelBy = who;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, status = h.PRStatus });
        }).RequireAuthorization();


        // Tra Lá»CH Sá»¬ Ä‘áº©y SBH online (`Rpt_PushSBHOnline_History`). #4697
        // Re-verify: SBHOnline_HistoryCreate/Rpt_PushSBHOnline_History tá»“n táº¡i tháº­t trong
        // TERP.BizHTC/DataWH/Biz.HTC.WH.cs + BizHTC.DealerSales.cs â€” khá»›p citation á»Ÿ 2 Ä‘iá»ƒm ghi (dĂ²ng dÆ°á»›i).
        app.MapGet("/api/sbhonline/push-history", async (AppDbContext db, ITenantContext t, string? vin, string? dealNo) =>
        {
            var qy = db.SbhOnlinePushHistories.Where(h => h.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) qy = qy.Where(h => h.VIN == vin.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(dealNo)) qy = qy.Where(h => h.DealNo == dealNo);
            var items = await qy.OrderByDescending(h => h.Id).Take(500)
                .Select(h => new { h.VIN, h.CarId, h.DealNo, h.PushDate, h.PushBy, h.PushTo, h.PushStatus, h.FlagSucsess }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== Äáº©y Sá»• Báº£o HĂ nh online (SbhOnline â€” port 1:1 Frm_RePostSBHOnline, SalesDealer) =====
        app.MapGet("/api/sbhonline", async (AppDbContext db, ITenantContext t, string? dealNo, string? vin, string? status) =>
        {
            var q = db.SbhOnlines.Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo)) q = q.Where(s => s.DealNo.Contains(dealNo!));
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(s => s.VIN.Contains(vin!.ToUpper()));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(s => s.PostStatus == status);
            var items = await q.OrderByDescending(s => s.Id).Take(500)
                .Select(s => new { s.VIN, s.CarId, s.DealNo, s.DealerCode, s.DeliveryDate, s.WarrantyExpiresDate, s.PostStatus, s.PushCount, s.LastPushAt, s.CreatedAt }).ToListAsync();   // #1254 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/sbhonline", async (SbhOnlineDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.VIN)) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ khung (VIN)." });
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


        // Äáº©y / Ä‘áº©y láº¡i SBH lĂªn online: Pending->Posted (hoáº·c Posted->Posted = Ä‘áº©y láº¡i), tÄƒng PushCount.
        app.MapPost("/api/sbhonline/{vin}/push", async (string vin, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            vin = vin.Trim().ToUpperInvariant();
            var s = await db.SbhOnlines.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin);
            if (s is null) return Results.NotFound(new { vin });
            // đŸ”´ Guard nguá»“n `RePush_SBHOnline` (Biz.HTC.WH.hkt.cs:5867): xe KHĂ”NG cĂ³ ngĂ y háº¿t háº¡n báº£o hĂ nh
            //    thĂ¬ cháº·n Ä‘áº©y (`RePush_SBHOnline_InvalidWarrantyExpiresDate`).
            if (s.WarrantyExpiresDate is null)
                return Results.BadRequest(new { error = $"Xe {vin} chÆ°a cĂ³ ngĂ y háº¿t háº¡n báº£o hĂ nh â€” khĂ´ng Ä‘áº©y Ä‘Æ°á»£c SBH online." });
            var wasRepush = s.PostStatus == "Posted";
            var now = DateTime.Now;
            s.PostStatus = "Posted"; s.PushCount += 1; s.LastPushAt = now;
            // đŸ”´ Nguá»“n ghi lá»‹ch sá»­ má»—i láº§n Ä‘áº©y (`SBHOnline_HistoryCreate` â†’ `Rpt_PushSBHOnline_History`) â€”
            //    port cÅ© chá»‰ tÄƒng bá»™ Ä‘áº¿m, khĂ´ng lÆ°u ai Ä‘áº©y / Ä‘áº©y Ä‘i Ä‘Ă¢u / káº¿t quáº£ ra sao.
            db.SbhOnlinePushHistories.Add(new SbhOnlinePushHistory
            {
                OrgId = t.OrgId, DealNo = s.DealNo, CarId = s.CarId, VIN = s.VIN,
                PushDate = now, PushBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system",
                PushTo = "SBHOnline", PushStatus = s.PostStatus, FlagSucsess = "1",
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { s.VIN, status = s.PostStatus, s.PushCount, rePush = wasRepush, message = "Äáº©y thĂ nh cĂ´ng!" });
        }).RequireAuthorization();
    }
}

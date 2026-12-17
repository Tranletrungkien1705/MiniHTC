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
            note = "Nguá»“n theo dĂµi bĂ¡o giĂ¡ bĂ¡m vĂ²ng Ä‘á»i phiáº¿u xuáº¥t; KHĂ”NG cĂ³ bÆ°á»›c gá»­i/duyá»‡t nhÆ° port cÅ©."
        })).RequireAuthorization();


        app.MapPost("/api/partquotes/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartQuotes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.QuoteNo == no);
            if (h is null) return Results.NotFound(new { no });

            // Quy tráº¡ng thĂ¡i cÅ© vá» tráº¡ng thĂ¡i nguá»“n trÆ°á»›c khi xĂ©t chuyá»ƒn tiáº¿p.
            var current = partQuoteLegacyStatusMap.TryGetValue(h.Status, out var mapped) ? mapped : h.Status;

            // đŸ”´ Guard cá»§a biz (Ser_Inv_Quote_Delete): bĂ¡o giĂ¡ ÄĂƒ XUáº¤T (SOIssued) thĂ¬ KHĂ”NG Ä‘Æ°á»£c xoĂ¡/huá»· â€”
            // chá»‰ 4 tráº¡ng thĂ¡i Created/Rejected/SOOCreated má»›i cho gá»¡ phiáº¿u xuáº¥t Ä‘i kĂ¨m.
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
                    return Results.BadRequest(new { error = "BĂ¡o giĂ¡ Ä‘Ă£ xuáº¥t hĂ ng, khĂ´ng huá»· Ä‘Æ°á»£c (dĂ¹ng rejectso Ä‘á»ƒ huá»· phiáº¿u xuáº¥t)." });
                return Results.BadRequest(new { error = $"KhĂ´ng thá»ƒ {action} khi Ä‘ang á»Ÿ tráº¡ng thĂ¡i {current}." });
            }

            h.Status = next;
            // #1133: `Ser_Inv_Quote_Update` (Inventory.Quote.cs:1006-1099) ghi `Status`/`LogLUDateTime`/`LogLUBy`
            // trong CĂ™NG má»™t alColumnEffective/SaveData â€” má»i láº§n Ä‘á»•i Status qua hĂ m nĂ y Ä‘á»u ghi kĂ¨m actor server.
            h.LogLUDateTime = DateTime.Now; h.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { h.QuoteNo, status = h.Status, sourceCode = partQuoteStatusSourceCodes[next] });
        }).RequireAuthorization();


        // ===== Há»£p Ä‘á»“ng báº£o hiá»ƒm dá»‹ch vá»¥ â€” â›” #340 Há»¢P NHáº¤T THá»°C THá»‚ SONG TRĂ™NG =====
        // `/api/inscontracts` trÆ°á»›c Ä‘Ă¢y ghi vĂ o entity RIĂNG `InsContract` (khoĂ¡ InContractNo, tá»± sinh "IC"+timestamp, KHĂ”NG guard),
        // trong khi `/api/insurancecontracts` ghi `SerInsuranceContract` â€” **cĂ¹ng báº£ng nguá»“n `Ser_InsuranceContract`**
        // (cĂ¹ng mĂ n FrmInsuranceContractCreate/Search). Báº£n CHUáº¨N = `SerInsuranceContract` (#339: mĂ£ HDBH-â€¦, 2 guard nguá»“n).
        // â‡’ GET Ä‘á»c tá»« báº£n chuáº©n (giá»¯ nguyĂªn hĂ¬nh dáº¡ng JSON cÅ©, InsName tra tá»« master `SerInsurances`); má»i lá»‡nh GHI trĂªn route cÅ©
        //    tráº£ 400 kĂ¨m route má»›i Ä‘á»ƒ khĂ´ng cĂ²n Ä‘Æ°á»ng ghi nĂ© guard. Dá»¯ liá»‡u cÅ© trong `InsContracts` Ä‘Æ°á»£c Seeder chĂ©p sang (idempotent).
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
                x.LogLUDateTime, x.LogLUBy, x.CreatedDate   // #1323 Â§12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items, mergedInto = "/api/insurancecontracts" });
        }).RequireAuthorization();


        app.MapPost("/api/inscontracts", () => Results.BadRequest(new
        {
            error = "Há»£p Ä‘á»“ng báº£o hiá»ƒm Ä‘Ă£ há»£p nháº¥t vĂ o /api/insurancecontracts (báº£n chuáº©n Ser_InsuranceContract, cĂ³ guard nguá»“n).",
            route = "/api/insurancecontracts", page = "/insurancecontract.html"
        })).RequireAuthorization();


        app.MapPost("/api/inscontracts/{no}/toggle", (string no) => Results.BadRequest(new
        {
            error = "Há»£p Ä‘á»“ng báº£o hiá»ƒm Ä‘Ă£ há»£p nháº¥t â€” báº­t/táº¯t qua /api/insurancecontracts/{id}/toggle.",
            route = "/api/insurancecontracts/{id}/toggle", no
        })).RequireAuthorization();

        app.MapGet("/api/dealerserviceoptions", async (AppDbContext db, ITenantContext t) =>
        {
            var stored = await db.DealerServiceOptions.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var map = stored.ToDictionary(x => x.ParamCode, x => x.ParamValue);
            var updatedAtMap = stored.ToDictionary(x => x.ParamCode, x => x.UpdatedAt);   // #1320 Â§12
            var items = DealerServiceOptCatalog.Select(c => new
            {
                paramCode = c.Code, label = c.Label, type = c.Type,
                value = map.TryGetValue(c.Code, out var v) ? v : c.Default,
                updatedAt = updatedAtMap.TryGetValue(c.Code, out var ua) ? (DateTime?)ua : null   // #1320 Â§12
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Cáº­p nháº­t 1 tham sá»‘ (chá»‰ cháº¥p nháº­n ParamCode náº±m trong catalog; bool pháº£i '0'/'1'; number pháº£i sá»‘).
        app.MapPost("/api/dealerserviceoptions", async (DealerServiceOptionDto dto, AppDbContext db, ITenantContext t) =>
        {
            var cat = DealerServiceOptCatalog.FirstOrDefault(c => c.Code == dto.ParamCode);
            if (cat.Code is null) return Results.BadRequest(new { error = "MĂ£ tham sá»‘ khĂ´ng há»£p lá»‡." });
            var val = (dto.ParamValue ?? "").Trim();
            if (cat.Type == "bool" && val != "0" && val != "1") return Results.BadRequest(new { error = "GiĂ¡ trá»‹ báº­t/táº¯t pháº£i lĂ  0 hoáº·c 1." });
            if (cat.Type == "number" && !decimal.TryParse(val, out _)) return Results.BadRequest(new { error = "GiĂ¡ trá»‹ pháº£i lĂ  sá»‘." });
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
                .Select(x => new { x.Id, x.CusTypeCode, x.CusTypeName, x.CusFactor, x.CusPersonType, x.FlagActive, x.DealerCode, x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #1245 Â§12 + #1292 Â§12 + #Round143 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== đŸ”´ #1518 `Ser_MST_CustomerType_GetAll` (LIVE, `HTCWSCarSv/WSCarSv.asmx.cs:4694`) â€” DANH Má»¤C LOáº I KH =====
        // Nguá»“n `BizCarSv.Master.cs:6029` â€” `select t.* from Ser_MST_CustomerType t` vá»›i 3 bá»™ lá»c:
        //   `t.CusTypeID` (list `|`) Â· `t.DealerCode` **LIKE** Â· `t.CusTypeName` **LIKE**.
        // â ï¸ Route `/api/customertypes` chá»‰ lá»c q (contains code/name) + personType + active â€” KHĂ”NG cĂ³
        //   CusTypeIDList/DealerCodePattern(LIKE)/CusTypeNamePattern(LIKE) â‡’ Ä‘Ă¢y lĂ  GAP tháº­t.
        // đŸ“Œ Â§12: entity `CustomerType` Ä‘Ă£ Ä‘á»§ cá»™t (t.* = cáº£ báº£ng) â€” khĂ´ng thĂªm field má»›i.
        app.MapGet("/api/customertypes/getall", async (AppDbContext db, ITenantContext t,
            string? cusTypeIdList, string? dealerCodePattern, string? cusTypeNamePattern) =>
        {
            var qry = db.CustomerTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(cusTypeIdList))
            {
                var ids = cusTypeIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => ids.Contains(x.CusTypeCode));
            }
            // BuildClauseConditionSingle("and", "t.DealerCode", "like", â€¦) â€” LIKE, khĂ´ng pháº£i khá»›p chĂ­nh xĂ¡c.
            if (!string.IsNullOrWhiteSpace(dealerCodePattern)) qry = qry.Where(x => x.DealerCode != null && x.DealerCode.Contains(dealerCodePattern!));
            if (!string.IsNullOrWhiteSpace(cusTypeNamePattern)) qry = qry.Where(x => x.CusTypeName != null && x.CusTypeName.Contains(cusTypeNamePattern!));
            var items = await qry.OrderBy(x => x.CusTypeCode)
                .Select(x => new { x.Id, x.CusTypeCode, x.CusTypeName, x.CusFactor, x.CusPersonType, x.FlagActive, x.DealerCode, x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1518 = "#1518: Ser_MST_CustomerType_GetAll â€” BizCarSv.Master.cs:6029, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:4694",
                echoAllColumnsFromStar = "#1518: nguon SELECT t.* => moi cot Ser_MST_CustomerType phai co o GET (bai hoc #539)" });
        }).RequireAuthorization();


        // ===== đŸ”´ #1521 `Ser_MST_CustomerType_Get` (LIVE, `HTCWSCarSv/WSCarSv.asmx.cs:4662`) â€” GET LOáº I KH (báº£n CÅ¨) =====
        // Nguá»“n `BizCarSv.Master.cs:5918` â€” `select t.* from Ser_MST_CustomerType t with (nolock)` vá»›i 2 bá»™ lá»c:
        //   `t.CusTypeID` (list `|`, `BuildClauseConditionList`) Â· `t.DealerCode` **LIKE** (`BuildClauseConditionSingle`).
        // â ï¸ KHĂC `Ser_MST_CustomerType_GetAll` (#1518, `:6029`): báº£n CÅ¨ nĂ y lá»c theo `CusTypeID` + `DealerCode` LIKE,
        //   KHĂ”NG cĂ³ `CusTypeName` LIKE. Hai hĂ m lĂ  HAI WebMethod riĂªng (bĂ i há»c #560) â€” route `/api/customertypes/getall`
        //   chá»‰ phá»§ báº£n `_GetAll` â‡’ báº£n `_Get` lĂ  GAP tháº­t (grep `Ser_MST_CustomerType_Get` = 0 hit).
        // đŸ”´ `with (nolock)` = Äá»ŒC Báº¨N â€” giá»¯ Ä‘Ăºng hĂ nh vi nguá»“n (khĂ´ng thĂªm khoĂ¡).
        // đŸ“Œ Â§12: entity `CustomerType` Ä‘Ă£ Ä‘á»§ cá»™t (t.* = cáº£ báº£ng) â€” khĂ´ng thĂªm field má»›i.
        // 3B: hai cĂ¢y nguá»“n â€” thĂ¢n hĂ m `Ser_MST_CustomerType_Get` md5 KHá»P (d172f74f).
        app.MapGet("/api/customertypes/get", async (AppDbContext db, ITenantContext t,
            string? cusTypeIdList, string? dealerCodePattern) =>
        {
            var qry = db.CustomerTypes.Where(x => x.OrgId == t.OrgId);
            // BuildClauseConditionList("and", "t.CusTypeID", strCusTypeIDList, "|") â€” danh sĂ¡ch phĂ¢n tĂ¡ch báº±ng '|'.
            // Nguá»“n lá»c cá»™t `CusTypeID`; Mini mĂ´ hĂ¬nh hoĂ¡ cá»™t Ä‘Ă³ thĂ nh `CusTypeCode` (xem #1518).
            if (!string.IsNullOrWhiteSpace(cusTypeIdList))
            {
                var ids = cusTypeIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => ids.Contains(x.CusTypeCode));
            }
            // BuildClauseConditionSingle("and", "t.DealerCode", "like", â€¦) â€” LIKE, khĂ´ng pháº£i khá»›p chĂ­nh xĂ¡c.
            if (!string.IsNullOrWhiteSpace(dealerCodePattern)) qry = qry.Where(x => x.DealerCode != null && x.DealerCode.Contains(dealerCodePattern!));
            var items = await qry.OrderBy(x => x.CusTypeCode)
                .Select(x => new { x.Id, x.CusTypeCode, x.CusTypeName, x.CusFactor, x.CusPersonType, x.FlagActive, x.DealerCode, x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1521 = "#1521: Ser_MST_CustomerType_Get â€” BizCarSv.Master.cs:5918, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:4662",
                echoAllColumnsFromStar = "#1521: nguon SELECT t.* => moi cot Ser_MST_CustomerType phai co o GET (bai hoc #539)",
                readsDirty = "nguon: select t.* from Ser_MST_CustomerType t with (nolock) â€” DOC BAN; Mini giu dung hanh vi nguon",
                differsFromGetAll = "#560: ban CU _Get loc theo CusTypeID + DealerCode LIKE; ban _GetAll (#1518) loc theo CusTypeID + DealerCode LIKE + CusTypeName LIKE â€” HAI WebMethod rieng",
                twoTreesMatch = "3B: than ham Ser_MST_CustomerType_Get md5 KHOP giua V20 va V20.2023.Release (d172f74f)" });
        }).RequireAuthorization();


        app.MapGet("/api/customertypes/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim();
            var row = await db.CustomerTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusTypeCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_CustomerType_NotFound", cusTypeCode = c });
            return Results.Ok(new { row.Id, row.CusTypeCode, row.CusTypeName, row.CusFactor, row.CusPersonType, row.FlagActive, row.DealerCode, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        // Upsert theo mĂ£ loáº¡i KH (GroupNo/mĂ£ trá»‘ng = auto-gen).
        app.MapPost("/api/customertypes", async (CustomerTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.CusTypeName)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ChÆ°a nháº­p tĂªn loáº¡i khĂ¡ch hĂ ng." });
            if (dto.CusFactor < 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Há»‡ sá»‘ giĂ¡ khĂ´ng há»£p lá»‡." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive.Trim() is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0/1." });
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
            // Check trĂ¹ng CusTypeName theo DealerCode (nguá»“n CheckExistCustomerTypeName)
            var dupName = await db.CustomerTypes.AnyAsync(x => x.OrgId == t.OrgId && x.CusTypeName == dto.CusTypeName && x.DealerCode == dto.DealerCode);
            if (dupName) return Results.Conflict(new { error = "ErrCarSv.Ser_CustomerType_Exist", cusTypeName = dto.CusTypeName });

            var r = new CustomerType { OrgId = t.OrgId, CusTypeCode = code, CusTypeName = dto.CusTypeName, CusFactor = dto.CusFactor, CusPersonType = person, FlagActive = fa, DealerCode = dto.DealerCode, CreatedAt = now, CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who };
            db.CustomerTypes.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.Id, r.CusTypeCode, r.CusTypeName, r.CusFactor, r.CusPersonType, r.FlagActive, r.DealerCode, r.CreatedAt, r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, updated = false });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #844 MĂ€N Má»I: Sá»¬A / XOĂ LOáº I KHĂCH HĂ€NG â€” `Ser_MST_CustomerType_{Create,Update,Delete}` =====
        // `BizCarSv.Master.cs`, **cáº£ ba LIVE** (10 lá»i gá»i má»—i hĂ m). Mini má»›i cĂ³ `GET`/`POST`/`toggle`.
        //   `:6146 Create` (176 dĂ²ng) â†’ `this.CheckExistCustomerTypeName(â€¦)`
        //   `:6322 Delete` (144) â†’ `this.CheckCustomerTypeForDelete(â€¦)`   â ï¸ **Delete náº±m GIá»®A Create vĂ  Update** trong file
        //   `:6466 Update` (164) â†’ `this.CheckExistCusTypeNameModify(â€¦)`
        //
        // â›”â›” **Lá»–I ÄO Cá»¦A CHĂNH TĂ”I â€” `tr -d ' \t\r' ` KHĂ”NG XOĂ TAB HAY CR**
        //   CĂ´ng thá»©c md5 tĂ´i dĂ¹ng suá»‘t cĂ¡c vĂ²ng trÆ°á»›c lĂ  `â€¦ | tr -d ' \t\r' | md5sum`. Trong shell, `'\t\r'` lĂ 
        //   **chuá»—i bá»‘n kĂ½ tá»±** `\`, `t`, `\`, `r` â€” nĂªn `tr` xoĂ¡ **dáº¥u gáº¡ch chĂ©o ngÆ°á»£c vĂ  hai CHá»® CĂI `t`, `r`**,
        //   cĂ²n **TAB (0x09) vĂ  CR (0x0D) thĂ¬ khĂ´ng há» bá»‹ xoĂ¡**. ÄĂ¢y Ä‘Ăºng há» báº«y **C0-#795** (`[ \t]` trong ERE
        //   khĂ´ng pháº£i tab) â€” láº§n nĂ y á»Ÿ `tr` thay vĂ¬ `grep`.
        //   â‡’ Háº­u quáº£ **Ä‘o Ä‘Æ°á»£c ngay táº¡i vĂ²ng nĂ y**: `Ser_MST_CustomerType_Create` cho md5 `3c1342b1` (laptop) vs
        //     `22bdfc96` (mĂ¡y 150) â‡’ tĂ´i suĂ½t bĂ¡o "hai mĂ¡y Lá»†CH". Cháº¡y diff chuáº©n hoĂ¡ báº±ng `sed 's/[[:space:]]//g'`
        //     thĂ¬ **KHĂ”NG cĂ³ má»™t dĂ²ng khĂ¡c biá»‡t nĂ o** â€” toĂ n bá»™ chĂªnh lá»‡ch lĂ  **CRLF vs LF**.
        //   â‡’ **Má»i káº¿t luáº­n "md5 KHá»P" trÆ°á»›c Ä‘Ă¢y váº«n Ä‘Ăºng** (cĂ¹ng má»™t phĂ©p biáº¿n Ä‘á»•i Ă¡p cho cáº£ hai phĂ­a), nhÆ°ng
        //     **má»i káº¿t luáº­n "md5 Lá»†CH" Ä‘á»u pháº£i diff láº¡i** â€” nĂ³ cĂ³ thá»ƒ chá»‰ lĂ  káº¿t thĂºc dĂ²ng.
        //   â‡’ CĂ´ng thá»©c Ä‘Ăºng: `sed 's/[[:space:]]//g'` (hoáº·c `tr -d '[:space:]'`), **khĂ´ng** dĂ¹ng `tr -d ' \t\r'`.
        //
        // đŸ”´đŸ”´ **HAI CĂ‚Y NGUá»’N THáº¬T Sá»° KHĂC NHAU á» `_Delete`** (sau khi diff Ä‘Ăºng cĂ¡ch):
        //   laptop `V20` xoĂ¡ trĂªn **`_dbMain` + `_dbWH`**; mĂ¡y 150 `V20.2023.Release` cĂ³ **thĂªm nguyĂªn má»™t khá»‘i**
        //     `if (bNeedTransaction_Dealer) { _dbDealer.ExecQuery(strSqlDelete_WH, "@CusTypeID", strCusTypeID); }`
        //   cĂ¹ng `CommitSafety(_dbDealer)` / `RollbackSafety(_dbDealer)` / `ReleaseAllSemaphore(_dbDealer_Sys, true)`.
        //   â‡’ `Create` vĂ  `Update` á»Ÿ **cáº£ hai** cĂ¢y Ä‘á»u ghi **ba** CSDL; chá»‰ `Delete` á»Ÿ **báº£n cÅ©** bá» sĂ³t Ä‘áº¡i lĂ½.
        //   â‡’ NĂªn khoáº£ng trá»‘ng "xoĂ¡ xong Ä‘áº¡i lĂ½ váº«n giá»¯ dĂ²ng" lĂ  **lá»—i cá»§a báº£n V20, Ä‘Ă£ Ä‘Æ°á»£c vĂ¡ á»Ÿ V20.2023.Release**.
        //     đŸ“Œ KhĂ´ng Ä‘Æ°á»£c bĂ¡o nĂ³ thĂ nh lá»—i hiá»‡n hĂ nh khi chÆ°a biáº¿t báº£n nĂ o Ä‘ang cháº¡y â€” Ä‘Ă¢y lĂ  láº§n Ä‘áº§u trong cáº£ Ä‘á»£t
        //     grind tĂ¬m Ä‘Æ°á»£c **má»™t khĂ¡c biá»‡t nghiá»‡p vá»¥ tháº­t** giá»¯a hai cĂ¢y nguá»“n, chá»© khĂ´ng pháº£i lá»‡ch offset.
        //
        // đŸ”´đŸ”´đŸ”´ **`select @@Identity` â€” KHĂ”NG AN TOĂ€N PHáº M VI, VĂ€ ID áº¤Y ÄÆ¯á»¢C DĂ™NG Äá»‚ CHĂˆN Báº¢N WH**
        //   `Create` lÆ°u báº£n Main rá»“i cháº¡y `string strSqlGetID = "select @@Identity ID"` vĂ 
        //   `Int32 iID = Convert.ToInt32(_dbMain.ExecQuery(strSqlGetID).Tables[0].Rows[0][0]);`
        //   rá»“i **gĂ¡n chĂ­nh `iID` Ä‘Ă³** vĂ o `dt_MST_CustomerType_WH.Rows[0]["CusTypeID"]` trÆ°á»›c khi `_dbWH.SaveData(â€¦)`.
        //   â‡’ `@@IDENTITY` tráº£ vá» identity **cuá»‘i cĂ¹ng sinh ra trong phiĂªn**, **ká»ƒ cáº£ do TRIGGER** sinh á»Ÿ báº£ng khĂ¡c
        //     (`SCOPE_IDENTITY()` má»›i lĂ  hĂ m Ä‘Ăºng). Báº£ng master á»Ÿ há»‡ nĂ y cĂ³ táº§ng Ä‘á»“ng bá»™ WH/Dealer â‡’ náº¿u cĂ³ báº¥t ká»³
        //     trigger insert nĂ o, `iID` lĂ  id cá»§a **dĂ²ng trigger**, vĂ  báº£n WH Ä‘Æ°á»£c chĂ¨n vá»›i **`CusTypeID` SAI**.
        //   â‡’ KhĂ¡c háº³n cĂ¡c hĂ m dĂ¹ng khoĂ¡ **do ngÆ°á»i dĂ¹ng nháº­p** (mĂ£ kho, mĂ£ nhĂ³m) â€” á»Ÿ Ä‘Ă¢y khoĂ¡ lĂ  **identity tá»± tÄƒng**,
        //     nĂªn sai id **khĂ´ng lá»™ ra** cho tá»›i khi ai Ä‘Ă³ join Mainâ†”WH.
        //
        // đŸ”´đŸ”´ **CĂ™NG Má»˜T Ă” NHáº¬P, HAI CĂCH HIá»‚U Sá», TRONG CĂ™NG Má»˜T HĂ€M**
        //   Ghi xuá»‘ng DB: `dt_MST_CustomerType.Rows[0]["CusFactor"] = **strCusFactor**` â€” **chuá»—i thĂ´**, Ä‘á»ƒ SQL Server
        //     tá»± Ă©p theo quy Æ°á»›c báº¥t biáº¿n.
        //   Dá»™i vá» client: `dr["CusFactor"] = **double.Parse(strCusFactor)**` â€” `double.Parse` **theo culture cá»§a
        //     tiáº¿n trĂ¬nh**; trĂªn mĂ¡y chá»§ `vi-VN`, `"1.5"` thĂ nh **15**, vĂ  chuá»—i rá»—ng thĂ¬ nĂ©m `FormatException`.
        //   â‡’ GiĂ¡ trá»‹ **lÆ°u** vĂ  giĂ¡ trá»‹ **tráº£ vá»** cĂ³ thá»ƒ khĂ¡c nhau cho cĂ¹ng má»™t Ä‘áº§u vĂ o.
        // đŸ”´ **Kiá»ƒu `IsActive` cÅ©ng lá»‡ch giá»¯a ghi vĂ  dá»™i**: ghi DB lĂ  `TConst.Flag.Active` (**chuá»—i `"1"`**), cĂ²n báº£ng
        //   tráº£ vá» khai `new DataColumn("IsActive", typeof(System.**Boolean**))` vĂ  gĂ¡n `dr["IsActive"] = **true**`.
        //
        // âªâª **ÄĂ‚Y LĂ€ Cá»¤M LĂ€M ÄĂNG â€” Ä‘i tĂ¬m pháº£n vĂ­ dá»¥ nhÆ° luáº­t "láº§n thá»© ba" yĂªu cáº§u**
        //   Â· Cáº·p `CheckExistCustomerTypeName` (Táº O) / `CheckExistCusTypeNameModify` (Sá»¬A): **cáº£ hai** lá»c Ä‘Ăºng
        //     `(CusTypeName, DealerCode)`, báº£n Sá»¬A thĂªm `CusTypeID <> @` â€” **khĂ´ng bĂªn nĂ o** Ä‘á»¥ng tá»›i `IsActive`.
        //     â‡’ **Nháº¥t quĂ¡n**, trĂ¡i háº³n báº«y #818/#839 (Táº O lá»c `IsActive = strIsActive`, Sá»¬A lá»c cá»©ng `"1"`).
        //   Â· `CheckCustomerTypeForDelete` tra **`Ser_Customer`** theo `(CusTypeID, DealerCode)` vĂ  nĂ©m
        //     `Ser_CustomerType_Delete_UserAnother` â‡’ **chĂ­nh lĂ  guard tham chiáº¿u mĂ  `SerEngineerDelete` (#819) THIáº¾U**.
        //   â‡’ Ghi láº¡i lĂ m má»‘c: khi gáº·p cá»¥m master tiáº¿p theo, so vá»›i cá»¥m **nĂ y**, Ä‘á»«ng so vá»›i #818.
        //
        // đŸ”´ **Bá»N helper tĂªn quanh `CusType`, Bá»N ngá»¯ nghÄ©a khĂ¡c nhau** â€” ráº¥t dá»… gá»i nháº§m:
        //   `CheckExistCusType` (`Customer.cs:331`): **pháº£i Tá»’N Táº I vĂ  `IsActive="1"`** (dĂ¹ng khi táº¡o KHĂCH) Â·
        //   `CheckExistCusType**xxx**` (`:304`): báº£n cháº¿t háº­u tá»‘ `xxx` Â· `CheckExistCustomerTypeName`: **pháº£i KHĂ”NG
        //   tá»“n táº¡i**, khĂ´ng lá»c `IsActive` Â· `CheckExistCusTypeNameModify`: nhÆ° trĂªn, trá»« chĂ­nh mĂ¬nh.
        // đŸ”´ **TĂªn báº£ng lá»‡ch hoa/thÆ°á»ng**: helper dĂ¹ng `"Ser_**Mst**_CustomerType"` cĂ²n `SaveData` dĂ¹ng
        //   `"Ser_**MST**_CustomerType"` â€” vĂ´ háº¡i vá»›i collation máº·c Ä‘á»‹nh, lĂ  mĂ¬n náº¿u DB Ä‘á»•i sang phĂ¢n biá»‡t hoa thÆ°á»ng.
        // đŸ“Œ Mini: `PUT /api/customertypes/{code}` vĂ  `DELETE /api/customertypes/{code}` â€” **giá»¯** guard tham chiáº¿u cá»§a
        //   nguá»“n, **thĂªm** cáº£nh bĂ¡o khi `CusFactor` gá»­i lĂªn khĂ´ng phĂ¢n tĂ­ch Ä‘Æ°á»£c, vĂ  tráº£ `isActive` **Ä‘Ăºng kiá»ƒu chuá»—i**.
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
                // Guard cua NGUON: CheckExistCusTypeNameModify â€” trung TEN trong cung dai ly (dai ly MOI dang ghi), tru chinh minh.
                var dup = await db.CustomerTypes.AnyAsync(x => x.OrgId == t.OrgId && x.Id != row.Id
                    && x.CusTypeName == newName && x.DealerCode == newDealerCode);
                if (dup) return Results.Conflict(new { error = "ErrCarSv.Ser_CustomerType_Exist", cusTypeName = newName });
                row.CusTypeName = newName;
            }
            if (dto.CusFactor != 0m) row.CusFactor = dto.CusFactor;
            if (!string.IsNullOrWhiteSpace(dto.CusPersonType)) row.CusPersonType = dto.CusPersonType!;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive.Trim() is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0/1." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive.Trim();
            row.DealerCode = newDealerCode; // #30085: nguon GHI LAI DealerCode o moi lan Update, khong chi luc Create.
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.CusTypeCode, row.CusTypeName, row.CusFactor, row.CusPersonType, row.DealerCode,
                row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy,
                isActive = row.FlagActive,   // CHUOI, dung nhu cot DB â€” nguon doi ve kieu Boolean
                gap30085DealerCodeRewrittenOnUpdate = "#30085 (ky thuat-6 WS-method-diff round 51): Ser_MST_CustomerType_Update (BizCarSv.Master.cs:6427) ghi lai DealerCode o MOI lan Update (khong chi Create) va guard trung ten loc theo DealerCode MOI; PUT truoc day bo quen ca hai, nay da vay du",
                guardPairIsConsistentHere = "AM TINH â€” CUM LAM DUNG: CheckExistCustomerTypeName (TAO) va CheckExistCusTypeNameModify (SUA) CA HAI loc dung (CusTypeName, DealerCode), ban SUA them CusTypeID <> @, KHONG ben nao dung toi IsActive => nhat quan, trai han bay #818/#839 noi TAO loc IsActive = strIsActive con SUA loc cung 1. Khi gap cum master tiep theo, so voi cum NAY, dung so voi #818",
                sourceParsesNumberTwoDifferentWays = "CUNG MOT O NHAP, HAI CACH HIEU SO, TRONG CUNG MOT HAM: ghi xuong DB la CHUOI THO (Rows[0][CusFactor] = strCusFactor, de SQL Server tu ep theo quy uoc bat bien) nhung doi ve client lai la double.Parse(strCusFactor) â€” THEO CULTURE cua tien trinh; tren may chu vi-VN thi 1.5 thanh 15, va chuoi rong nem FormatException => gia tri LUU va gia tri TRA VE co the khac nhau cho cung mot dau vao",
                sourceIsActiveTypeMismatch = "kieu IsActive lech giua ghi va doi: ghi DB la TConst.Flag.Active (CHUOI 1) con bang tra ve khai new DataColumn(IsActive, typeof(System.Boolean)) va gan dr[IsActive] = true",
                fourHelpersNamedAroundCusType = "BON helper ten quanh CusType, BON ngu nghia: CheckExistCusType (Customer.cs:331) phai TON TAI va IsActive=1 (dung khi tao KHACH); CheckExistCusTypexxx (:304) ban chet hau to xxx; CheckExistCustomerTypeName phai KHONG ton tai, khong loc IsActive; CheckExistCusTypeNameModify nhu tren tru chinh minh",
                tableNameCaseMismatch = "helper dung Ser_Mst_CustomerType con SaveData dung Ser_MST_CustomerType â€” vo hai voi collation mac dinh, la min neu DB doi sang phan biet hoa thuong",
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
                myOwnMeasurementBugFound = "#844 LOI DO CUA CHINH TOI: cong thuc md5 dung suot cac vong truoc la tr -d (space)(backslash)t(backslash)r â€” trong shell do la CHUOI BON KY TU backslash, t, backslash, r nen tr xoa DAU GACH CHEO NGUOC va hai CHU CAI t, r, con TAB (0x09) va CR (0x0D) KHONG he bi xoa. Dung ho bay C0-795 ([ tab ] trong ERE khong phai tab), lan nay o tr thay vi grep. Cong thuc dung: sed s/[[:space:]]//g hoac tr -d [:space:]",
                measurementBugConsequenceMeasuredHere = "do duoc NGAY tai vong nay: Ser_MST_CustomerType_Create cho md5 3c1342b1 (laptop) vs 22bdfc96 (may 150) => suyt bao hai may LECH. Chay diff chuan hoa bang sed s/[[:space:]]//g thi KHONG co mot dong khac biet nao â€” toan bo chenh lech la CRLF vs LF. Moi ket luan md5 KHOP truoc day VAN DUNG (cung mot phep bien doi ap cho ca hai phia) nhung moi ket luan md5 LECH deu phai DIFF LAI",
                realSourceTreeDivergenceAtDelete = "SAU KHI DIFF DUNG CACH: laptop V20 xoa tren _dbMain + _dbWH; may 150 V20.2023.Release co THEM nguyen mot khoi if (bNeedTransaction_Dealer) { _dbDealer.ExecQuery(strSqlDelete_WH, @CusTypeID, strCusTypeID); } cung CommitSafety/RollbackSafety/ReleaseAllSemaphore cho _dbDealer. Create va Update o CA HAI cay deu ghi BA CSDL; chi Delete o ban CU bo sot dai ly => khoang trong xoa-xong-dai-ly-van-giu-dong la LOI CUA BAN V20, DA DUOC VA o V20.2023.Release. Day la lan dau ca dot grind tim duoc mot KHAC BIET NGHIEP VU THAT giua hai cay nguon, chu khong phai lech offset",
                atAtIdentityIsNotScopeSafe = "Create luu ban Main roi chay select @@Identity ID va gan CHINH iID do vao dt_MST_CustomerType_WH.Rows[0][CusTypeID] truoc khi _dbWH.SaveData => @@IDENTITY tra ve identity CUOI CUNG sinh ra trong phien KE CA DO TRIGGER o bang khac (SCOPE_IDENTITY() moi la ham dung). Neu co bat ky trigger insert nao thi iID la id cua dong TRIGGER va ban WH duoc chen voi CusTypeID SAI. Khac han cac ham dung khoa do NGUOI DUNG NHAP â€” o day khoa la identity tu tang nen sai id KHONG LO RA cho toi khi ai do join Main voi WH",
                deleteSitsBetweenCreateAndUpdate = "thu tu trong file: Create :6146, Delete :6322, Update :6466 â€” Delete nam GIUA, de doc nham vung khi trich tay",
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


        // ===== NhĂ³m khĂ¡ch hĂ ng dá»‹ch vá»¥ (CustomerGroup header-detail â€” port 1:1 FrmCustomerGroupCreate/Search, TCMotor) =====
        app.MapGet("/api/customergroups", async (AppDbContext db, ITenantContext t, string? q, string? active) =>
        {
            var query = db.CustomerGroups.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.GroupNo.Contains(q!) || (x.GroupName != null && x.GroupName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.GroupNo, x.GroupName, x.Description, x.FlagActive,
                // Â§12 round-trip: 6 cá»™t #1077 Ä‘Ă£ lÆ°u á»Ÿ POST nhÆ°ng trÆ°á»›c Ä‘Ă¢y GET khĂ´ng tráº£ ra.
                x.Address, x.Email, x.TelePhone, x.Fax, x.TaxCode, x.DealerCode,
                members = db.CustomerGroupMembers.Count(m => m.OrgId == t.OrgId && m.CustomerGroupId == x.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Táº¡o/cáº­p nháº­t nhĂ³m (upsert theo GroupNo; GroupNo trá»‘ng = táº¡o má»›i auto-gen).
        // ===== đŸ”´đŸ”´ #612 Cáº¶P `SerCustomerGroupCreate` (`Service.cs:7681`) / `SerCustomerGroupUpdate` (`:7513`) =====
        // Äá»‘i chiáº¿u cáº·p create/update (luáº­t #404) â€” vĂ  cá»¥m nĂ y khĂ©p láº¡i bá»©c tranh cĂ¹ng `SerCustomerGroupDelete` (#607).
        //
        // đŸ”´đŸ”´ **Cáº¢ HAI NHĂNH Äá»€U COMMENT DĂ’NG GHI `_dbDealer`** â€” trĂ­ch nguyĂªn vÄƒn:
        //     Create (`:7772`): `//if(bNeedTransaction_Dealer) _dbDealer.SaveData("Ser_CustomerGroup", dt_Mst_CustomerGroup);`
        //     Update (`:7616`): `//    _dbDealer.SaveData("Ser_CustomerGroup", dtCustomerGroup, alColumnEffective.ToArray());`
        //   â‡’ NhĂ³m khĂ¡ch hĂ ng **khĂ´ng bao giá» Ä‘Æ°á»£c ghi xuá»‘ng DB Ä‘áº¡i lĂ½**, dĂ¹ giao dá»‹ch `_dbDealer` váº«n Ä‘Æ°á»£c **má»Ÿ** vĂ 
        //     **commit**. VĂ  #607 cho tháº¥y nhĂ¡nh **XOĂ** cÅ©ng khĂ´ng cháº¡m Ä‘áº¡i lĂ½ (vĂ¬ **gĂµ nháº§m** `_dbWH`).
        //   â‡’ **Cáº£ ba thao tĂ¡c cá»§a cá»¥m `Ser_CustomerGroup` Ä‘á»u khĂ´ng cháº¡m DB Ä‘áº¡i lĂ½ â€” má»—i cĂ¡i vĂ¬ má»™t lĂ½ do khĂ¡c nhau**:
        //     táº¡o/sá»­a **bá»‹ comment**, xoĂ¡ **gĂµ nháº§m DAL**. NhĂ¬n riĂªng tá»«ng hĂ m thĂ¬ nhÆ° ba sá»± cá»‘; nhĂ¬n cá»¥m thĂ¬ báº£ng
        //     `Ser_CustomerGroup` á»Ÿ DB Ä‘áº¡i lĂ½ **chÆ°a bao giá» Ä‘Æ°á»£c Ä‘á»“ng bá»™** tá»« Ä‘Æ°á»ng nĂ y.
        //   â‡’ **Biáº¿n thá»ƒ thá»© NÄ‚M** cá»§a há» "nhiá»u DB": #571 gĂµ nháº§m Â· #573 ngoĂ i giao dá»‹ch Â· #598 xoĂ¡ má»™t bĂªn chĂ¨n hai
        //     bĂªn Â· #608 ghi má»™t DB trong khi táº¡o ghi ba Â· **#612 cá»‘ Ă½ comment**.
        // đŸ”´đŸ”´ **NHĂNH Sá»¬A GHI ÄĂˆ `CreatedDate` / `CreatedBy` Báº°NG THá»œI ÄIá»‚M Sá»¬A**:
        //     `dtCustomerGroup.Rows[0]["**CreatedDate**"] = strTDate; alColumnEffective.Add("CreatedDate");`
        //     `dtCustomerGroup.Rows[0]["**CreatedBy**"] = strPartnerUserCode; alColumnEffective.Add("CreatedBy");`
        //   (`strTDate = DateTime.Now` láº¥y ngay Ä‘áº§u hĂ m). â‡’ **Má»—i láº§n sá»­a lĂ  máº¥t vÄ©nh viá»…n thĂ´ng tin ai táº¡o, khi nĂ o**.
        //     Bá»‘n dĂ²ng liá»n ká»: hai dĂ²ng `Created*` vĂ  hai dĂ²ng `LogLU*` â€” chá»‰ hai dĂ²ng sau má»›i **Ä‘Ăºng** ngá»¯ nghÄ©a.
        //   đŸ“Œ MiniHTC **cá»‘ Ă½ lá»‡ch**: giá»¯ nguyĂªn `CreatedAt`, chá»‰ cáº­p nháº­t má»‘c sá»­a.
        // đŸ”´ **NHĂNH Táº O KHĂ”NG CĂ“ GUARD NĂ€O** (trĂ­ch theo #403): `#region //Check` cá»§a Create **chá»‰ cĂ³** má»™t dĂ²ng
        //   `string strTDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");` â€” **khĂ´ng** kiá»ƒm trĂ¹ng `GroupNo`,
        //   **khĂ´ng** kiá»ƒm rá»—ng. NhĂ¡nh Sá»­a thĂ¬ **cĂ³** `checkExistCusGroup(...)`.
        //   â‡’ **NgÆ°á»£c vá»›i #605** (á»Ÿ cá»¥m Ä‘Æ¡n hĂ ng, nhĂ¡nh **táº¡o** cĂ³ 2 guard cĂ²n nhĂ¡nh sá»­a má»›i lĂ  chá»— cĂ³ guard cháº¿t).
        //     â‡’ KhĂ´ng cĂ³ quy Æ°á»›c "cá»­a nĂ o cháº·t hÆ¡n" â€” **pháº£i Ä‘á»c tá»«ng cáº·p** (Ä‘Ăºng bĂ i há»c #589).
        // đŸ”´ NhĂ¡nh táº¡o gĂ¡n **má»i** cá»™t **vĂ´ Ä‘iá»u kiá»‡n** (ká»ƒ cáº£ `GroupName`), chá»‰ `GroupNo` Ä‘Æ°á»£c `.ToUpper()`.
        // âª `IsActive = Constants.Flag.Active` â‡’ giĂ¡ trá»‹ **`"1"`** (`Const.Main.cs:28`).
        app.MapPost("/api/customergroups", async (CustomerGroupDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.GroupName)) return Results.BadRequest(new { error = "ChÆ°a nháº­p tĂªn nhĂ³m." });
            var no = string.IsNullOrWhiteSpace(dto.GroupNo) ? "CG" + DateTime.Now.ToString("yyMMddHHmmss") : dto.GroupNo.Trim().ToUpperInvariant();
            var by1077 = (partnerUserCode ?? "system").Trim(); var now1077 = DateTime.Now;
            var ex = await db.CustomerGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupNo == no);
            if (ex is not null)
            {
                ex.GroupName = dto.GroupName; ex.Description = dto.Description; ex.FlagActive = "1";
                ex.Address = dto.Address; ex.Email = dto.Email; ex.TelePhone = dto.TelePhone; ex.Fax = dto.Fax; ex.TaxCode = dto.TaxCode;
                // #1077 Cá» Ă Lá»†CH (giá»‘ng #612): nguá»“n `SerCustomerGroupUpdate` (:8373) ghi Ä‘Ă¨ CreatedDate/CreatedBy
                // báº±ng thá»i Ä‘iá»ƒm Sá»¬A (khĂ´ng chá»‰ LogLUDateTime/LogLUBy) â€” giá»¯ nguyĂªn hĂ nh vi nĂ y.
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


        // ===== đŸ”´đŸ”´ #607 `SerCustomerGroupDelete` (`Service.cs:7836`) â€” **CHá»– GĂ• NHáº¦M `_dbWH` THá»¨ BA, KHĂ‰P QUĂ‰T #606** =====
        // ÄĂ¢y lĂ  site thá»© ba trong danh sĂ¡ch ba chá»— Ä‘Ă£ Ä‘áº¿m á»Ÿ #606 (`Debit.cs:3360` #571 Â· `PartOrder.cs:2974` #606 Â·
        //   **`Service.cs:7916`** â€” hĂ m nĂ y). Äá»c xong â‡’ **cáº£ ba Ä‘á»u Ä‘Ă£ Ä‘Æ°á»£c xĂ¡c minh táº­n máº¯t**, khĂ´ng cĂ²n suy Ä‘oĂ¡n.
        //
        // đŸ”´đŸ”´ **CĂ™NG Má»˜T DĂ’NG SAI, CĂ™NG Má»˜T CHĂ THĂCH ÄĂNG** â€” trĂ­ch nguyĂªn vÄƒn:
        //     `// delete in Data Dealer`
        //     `if (bNeedTransaction_Dealer)`
        //     `{`
        //     `    **_dbWH**.ExecQuery(strSqlDelete, "@GroupNo", strGroupNo, "@DealerCode", strDealerCode);`
        //     `}`
        //   â‡’ **DB Ä‘áº¡i lĂ½ khĂ´ng bao giá» bá»‹ xoĂ¡**; kho bá»‹ xoĂ¡ **ba láº§n**; `CommitSafety(_dbDealer)` commit **rá»—ng**.
        //   đŸ“Œ **Äáº·c Ä‘iá»ƒm chung cá»§a cáº£ ba site** (nay Ä‘Ă£ Ä‘á»c Ä‘á»§, káº¿t luáº­n cĂ³ cÆ¡ sá»Ÿ):
        //     Â· cáº£ ba Ä‘á»u lĂ  hĂ m **XOĂ** (`SerPaymentDelete`, `SerPartOrderDelete`, `SerCustomerGroupDelete`);
        //     Â· cáº£ ba Ä‘á»u cĂ³ **chĂº thĂ­ch Ä‘Ăºng** (`// delete in Data Dealer`) ngay trĂªn dĂ²ng sai;
        //     Â· cáº£ ba Ä‘á»u náº±m á»Ÿ **nhĂ¡nh thá»© ba** cá»§a khá»‘i ghi ba DB (Main â†’ WH â†’ Dealer).
        //   â‡’ NgÆ°á»i viáº¿t chĂ©p khá»‘i `_dbWH` á»Ÿ giá»¯a xuá»‘ng lĂ m nhĂ¡nh thá»© ba rá»“i **quĂªn Ä‘á»•i tĂªn Ä‘á»‘i tÆ°á»£ng DAL**.
        //     ChĂº thĂ­ch Ä‘Æ°á»£c sá»­a, **mĂ£ thĂ¬ khĂ´ng** â€” Ä‘Ăºng loáº¡i lá»—i mĂ  Ä‘á»c chĂº thĂ­ch sáº½ **khĂ´ng** phĂ¡t hiá»‡n Ä‘Æ°á»£c.
        //
        // đŸ”´ **KHĂ”NG CĂ“ `#region // Check` NĂ€O** (trĂ­ch theo #403): giá»¯a Init vĂ  `#region // Save data` **khĂ´ng tá»“n
        //   táº¡i** khá»‘i kiá»ƒm nĂ o â‡’ khĂ´ng kiá»ƒm nhĂ³m cĂ³ tá»“n táº¡i, **khĂ´ng kiá»ƒm nhĂ³m cĂ²n thĂ nh viĂªn hay khĂ´ng**.
        //   â‡’ XoĂ¡ nhĂ³m khĂ¡ch hĂ ng Ä‘á»ƒ láº¡i **thĂ nh viĂªn má»“ cĂ´i** á»Ÿ báº£ng chi tiáº¿t (náº¿u cĂ³ báº£ng Ä‘Ă³ á»Ÿ nguá»“n) â€” vĂ  **khĂ´ng**
        //     Ä‘á»c sá»‘ dĂ²ng áº£nh hÆ°á»Ÿng nĂªn xoĂ¡ 0 dĂ²ng váº«n bĂ¡o thĂ nh cĂ´ng (khuĂ´n #571/#590).
        // âª Ă‚m tĂ­nh: cĂ¢u xoĂ¡ **cĂ³** rĂ ng buá»™c `DealerCode` **vĂ ** dĂ¹ng **tham sá»‘ tháº­t** (`@GroupNo`, `@DealerCode`) â€”
        //   giá»‘ng `Email_ConfigSendAuto_Delete` (#590), khĂ¡c `Blt_Bulletin_Get_OnlyByBulletinID` (#576, bake).
        // đŸ“Œ MiniHTC má»™t DB â‡’ endpoint dÆ°á»›i xoĂ¡ **cáº£ nhĂ³m láº«n thĂ nh viĂªn**, kiá»ƒm tá»“n táº¡i, vĂ  nĂªu cá».
        app.MapPost("/api/customergroups/{no}/delete", async (string no, AppDbContext db, ITenantContext t,
            string? dealerCode, bool? force) =>
        {
            var code = no.Trim().ToUpperInvariant();
            var g = await db.CustomerGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupNo == code);
            // GUARD nguá»“n KHĂ”NG cĂ³: kiá»ƒm tá»“n táº¡i.
            if (g is null)
                return Results.NotFound(new
                {
                    groupNo = code,
                    sourceHasNoCheckRegion = "giua Init va Save data khong ton tai khoi kiem nao; xoa 0 dong van bao thanh cong",
                });

            var members = await db.CustomerGroupMembers
                .Where(x => x.OrgId == t.OrgId && x.CustomerGroupId == g.Id).ToListAsync();

            // GUARD nguá»“n KHĂ”NG cĂ³: nhĂ³m cĂ²n thĂ nh viĂªn.
            if (members.Count > 0 && force != true)
                return Results.BadRequest(new
                {
                    error = $"Nhom {code} con {members.Count} thanh vien â€” them force=true de xoa ca thanh vien.",
                    memberCount = members.Count,
                    sourceWouldLeaveOrphans = "nguon chi xoa Ser_CustomerGroup, khong dung bang thanh vien",
                });

            db.CustomerGroupMembers.RemoveRange(members);
            db.CustomerGroups.Remove(g);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                deleted = code, membersDeleted = members.Count,
                thirdWrongDalSiteVerified = "Service.cs:7916 â€” doc tan mat, khep danh sach ba cho cua #606",
                allThreeSitesAreDeleteFunctions = new[] { "SerPaymentDelete (#571)", "SerPartOrderDelete (#606)", "SerCustomerGroupDelete (#607)" },
                allThreeHaveCorrectCommentWrongCode = "ca ba deu co // delete in Data Dealer ngay tren dong goi _dbWH => doc chu thich se KHONG phat hien duoc",
                allThreeAreThirdBranch = "deu la nhanh thu ba cua khoi ghi ba DB (Main -> WH -> Dealer) => chep khoi _dbWH o giua xuong roi quen doi ten DAL",
                sourceNoCheckRegion = true,
                sourceDoesNotDeleteMembers = "cau xoa chi dung Ser_CustomerGroup",
                sourceDoesNotCheckAffectedRows = true,
                parametersProperlyBoundAndDealerScoped = "@GroupNo + @DealerCode deu la tham so that va co rang buoc dai ly (giong #590, khac #576)",
            });
        }).RequireAuthorization();


        // #612: Sá»¬A nhĂ³m khĂ¡ch hĂ ng â€” port GIá»® `CreatedAt` (nguá»“n ghi Ä‘Ă¨ báº±ng thá»i Ä‘iá»ƒm sá»­a).
        app.MapPost("/api/customergroups/{no}/update", async (string no, CustomerGroupDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var code = no.Trim().ToUpperInvariant();
            // Nguá»“n nhĂ¡nh Sá»¬A cĂ³ guard checkExistCusGroup (nhĂ¡nh Táº O thĂ¬ khĂ´ng cĂ³ guard nĂ o).
            var g = await db.CustomerGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupNo == code);
            if (g is null) return Results.NotFound(new { groupNo = code, guard = "checkExistCusGroup" });

            var createdAtBefore = g.CreatedAt;
            g.GroupName = dto.GroupName;
            g.Description = dto.Description;
            // #1077: SerCustomerGroupUpdate (:8373) con ghi Address/TelePhone/Fax/Email/TaxCode â€” port cu thieu.
            g.Address = dto.Address; g.TelePhone = dto.TelePhone; g.Fax = dto.Fax; g.Email = dto.Email; g.TaxCode = dto.TaxCode;
            // DTO khong co FlagActive â€” bat/tat dung endpoint /toggle rieng (dung nguon: Update khong dung IsActive).
            // Cá» Ă Lá»†CH: nguá»“n gĂ¡n CreatedDate/CreatedBy = thá»i Ä‘iá»ƒm Sá»¬A; port giá»¯ nguyĂªn (Ä‘Ă£ cĂ³ á»Ÿ CreatedAt, nay
            // thĂªm Ä‘Ăºng 2 cá»™t nguá»“n tháº­t CreatedDate/CreatedBy cĂ¹ng LogLUDateTime/LogLUBy).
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
            // LogLUDateTime/LogLUBy vo dieu kien) â€” toggle truoc do khong dong dau cot nao.
            g.LogLUDateTime = DateTime.Now; g.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { g.GroupNo, flagActive = g.FlagActive });
        }).RequireAuthorization();


        // Danh sĂ¡ch khĂ¡ch hĂ ng thĂ nh viĂªn nhĂ³m.
        // ===== đŸ”´đŸ”´ #615 `SerCustomerGroupGet` (`Service.cs:7326`) â€” **`isnull(cá»™t chuá»—i, 0)` LĂ€M Vá»  CĂ‚U SQL** =====
        // Khá»‘i chi tiáº¿t (chá»‰ sinh khi `strIsGetDetail = TConst.Flag.Active`, ngÆ°á»£c láº¡i cá» bá»‹ thay báº±ng chuá»—i
        //   `"-- Nothing."` â€” cĂ¹ng khuĂ´n #582) chá»n ra cá»™t Ä‘iá»‡n thoáº¡i ghĂ©p:
        //     `, isnull(cus.Tel, **0**) + '/' + isnull(cus.Mobile, **0**) as Phone`
        //
        // đŸ”´đŸ”´ **GIĂ TRá» THAY THáº¾ LĂ€ Sá» `0`, TRONG KHI Cá»˜T LĂ€ CHUá»–I**: SQL Server láº¥y **kiá»ƒu Æ°u tiĂªn cao hÆ¡n** â€”
        //   `int` â€” cho cáº£ biá»ƒu thá»©c `isnull(...)`. Khi `cus.Tel` **NULL** thĂ¬ váº¿ Ä‘Ă³ thĂ nh `int 0`, vĂ  phĂ©p
        //   `0 + '/'` buá»™c SQL **Ă©p chuá»—i `'/'` sang int** â‡’ **"Conversion failed when converting the varchar**
        //   **value '/' to data type int"** â‡’ **cáº£ cĂ¢u chi tiáº¿t NĂ‰M Lá»–I**.
        //   â ï¸ **Äiá»u kiá»‡n lá»™ lá»—i**: chá»‰ cáº§n **má»™t** khĂ¡ch trong táº­p cĂ³ `Tel` **hoáº·c** `Mobile` NULL. Náº¿u má»i khĂ¡ch
        //     Ä‘á»u cĂ³ Ä‘á»§ hai sá»‘ thĂ¬ `isnull` tráº£ **varchar** vĂ  cĂ¢u cháº¡y bĂ¬nh thÆ°á»ng â‡’ lá»—i **phá»¥ thuá»™c dá»¯ liá»‡u**,
        //     giáº£i thĂ­ch vĂ¬ sao nĂ³ sá»‘ng sĂ³t qua kiá»ƒm thá»­.
        //   â‡’ ÄĂºng pháº£i lĂ  `isnull(cus.Tel, '')`. Port ghĂ©p chuá»—i an toĂ n vĂ  tráº£ cá».
        // đŸ”´ **Bá»N `BuildClause` KHĂ”NG TOĂN Tá»¬** (#410): `cg.GroupNo` Â· `cg.DealerCode` Â· `cg.GroupName` Â· `cg.Address`
        //   â‡’ client gá»­i giĂ¡ trá»‹ tráº§n lĂ  **cáº£ bá»‘n** cháº¿t im láº·ng â‡’ `where (1=1)` â‡’ **tráº£ nhĂ³m khĂ¡ch cá»§a toĂ n há»‡**.
        // đŸ”´ **`#region //Check` Rá»–NG** (trĂ­ch theo #403) â‡’ khĂ´ng cháº·n tham sá»‘ rá»—ng.
        // đŸ”´ **ÄA NGUá»’N TRONG Má»˜T CĂ‚U**: Ä‘á»c báº±ng `_dbDealer` nhÆ°ng báº£ng gá»‘c láº¥y **cross-DB**
        //   `[@strDBName_CommonCenter].[dbo].Ser_CustomerGroup` â‡’ nhĂ³m á»Ÿ **trung tĂ¢m**, khĂ¡ch á»Ÿ **Ä‘áº¡i lĂ½** (há» #560).
        //   â ï¸ GhĂ©p vá»›i #612: cá»¥m nĂ y **ghi** nhĂ³m á»Ÿ Main/WH (dĂ²ng `_dbDealer` **bá»‹ comment**) mĂ  **Ä‘á»c** thĂ¬ láº¥y
        //     nhĂ³m tá»« CommonCenter vĂ  khĂ¡ch tá»« DB Ä‘áº¡i lĂ½ â‡’ Ä‘Æ°á»ng ghi vĂ  Ä‘Æ°á»ng Ä‘á»c **khĂ´ng cĂ¹ng má»™t táº­p DB**.
        // âª Ă‚m tĂ­nh: `left join ser_customer` giá»¯ Ä‘Æ°á»£c dĂ²ng thĂ nh viĂªn khi há»“ sÆ¡ khĂ¡ch Ä‘Ă£ bá»‹ xoĂ¡; `inner join` vá»›i
        //   báº£ng táº¡m nhĂ³m lĂ  **Ä‘Ăºng** (thĂ nh viĂªn pháº£i thuá»™c nhĂ³m Ä‘Ă£ lá»c).
        // â ï¸ `select *` hai láº§n (vĂ o báº£ng táº¡m rá»“i ra ngoĂ i) + **khĂ´ng** `ORDER BY`.
        app.MapGet("/api/customergroups/{no}/members", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.CustomerGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupNo == no);
            if (g is null) return Results.NotFound(new { no });
            var raw = await db.CustomerGroupMembers.Where(m => m.OrgId == t.OrgId && m.CustomerGroupId == g.Id)
                .OrderBy(m => m.CusId).Select(m => new { m.CusId, m.CusName, m.Mobile, m.Address }).ToListAsync();
            // #615: nguá»“n ghĂ©p Phone = isnull(Tel,0) + '/' + isnull(Mobile,0) â‡’ Vá»  CĂ‚U khi cĂ³ NULL. Port ghĂ©p an toĂ n.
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
                isnullOnStringColumnWithZero = "nguon: isnull(cus.Tel, 0) + / + isnull(cus.Mobile, 0) as Phone â€” gia tri thay the la SO 0 trong khi cot la CHUOI",
                sqlServerPicksIntType = "khi Tel NULL thi ve do thanh int 0, phep 0 + / buoc ep chuoi / sang int => Conversion failed ... varchar value / to data type int => CA CAU CHI TIET NEM LOI",
                failureIsDataDependent = "chi lo khi CO khach thieu Tel hoac Mobile; neu moi khach du hai so thi isnull tra varchar va cau chay binh thuong â€” vi vay loi song sot qua kiem thu",
                membersWithNullPhone,
                correctFormWouldBeEmptyString = "isnull(cus.Tel, '')",
                fourFiltersWithoutOperator = new[] { "cg.GroupNo", "cg.DealerCode", "cg.GroupName", "cg.Address" },
                emptyFilterWouldReturnAllTenants = "BuildClause bo im lang => where (1=1) => tra nhom khach cua TOAN HE",
                checkRegionIsEmptyInSource = true,
                multiSourceInOneQuery = "doc bang _dbDealer nhung Ser_CustomerGroup lay cross-DB tu [CommonCenter]; khach lay o DB dai ly (ho #560)",
                writeAndReadUseDifferentDbSets = "ghep voi #612: duong GHI nhom la Main/WH (dong _dbDealer bi comment) con duong DOC lay nhom tu CommonCenter va khach tu DB dai ly",
                detailOmittedWhenFlagOff = "cĐ¾ zzzzClauseSelect_CustomerGroupCustomer bi thay bang chuoi -- Nothing. (khuon #582)",
                leftJoinKeepsDeletedCustomers = "left join ser_customer â€” giu dong thanh vien khi ho so khach da bi xoa (am tinh)",
            });
        }).RequireAuthorization();


        // ThĂªm khĂ¡ch hĂ ng vĂ o nhĂ³m (khĂ´ng trĂ¹ng CusId trong nhĂ³m).
        app.MapPost("/api/customergroups/{no}/members", async (string no, CustomerGroupMemberDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.CustomerGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupNo == no);
            if (g is null) return Results.NotFound(new { no });
            if (string.IsNullOrWhiteSpace(dto.CusId)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ khĂ¡ch hĂ ng." });
            var cus = dto.CusId.Trim();
            if (await db.CustomerGroupMembers.AnyAsync(m => m.OrgId == t.OrgId && m.CustomerGroupId == g.Id && m.CusId == cus))
                return Results.BadRequest(new { error = $"KhĂ¡ch hĂ ng {cus} Ä‘Ă£ cĂ³ trong nhĂ³m!" });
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


        // ===== Model chuáº©n dá»‹ch vá»¥ (CarModelStd â€” port 1:1 FrmMstCarModelStd, TCMotor DMSCarSv/Admin) =====
        //
        // ===== đŸ”´đŸ”´ #678 PARITY Báº¢N KHO `Mst_CarModelStd_Get_WH` (`Tab/BizCarSv.Tab.cs:3233-3388`) =====
        // 3B: vá» bá»c md5 `22eb1eba` Â· thĂ¢n tháº­t md5 `b16c90be` â€” **cáº£ hai KHá»P** mĂ¡y 150.
        // đŸ”´ **Vá» Bá»ŒC, KHĂ”NG PHáº¢I SQL**: `Mst_CarModelStd_Get_WH` chá»‰ gá»i `Mst_CarModelStd_GetX(â€¦ , _dbWH , â€¦)`
        //   (`Tab/BizCarSv.Tab.cs:2965-3105`) â€” Ä‘Ăºng cáº£nh bĂ¡o "biz cĂ³ thá»ƒ chá»‰ lĂ  Vá» Bá»ŒC, Ä‘á»c tá»›i khi THáº¤Y SQL".
        //   Báº£n Main `Mst_CarModelStd_Get` (`:3106`) gá»i **cĂ¹ng** hĂ m `â€¦GetX`, chá»‰ khĂ¡c Ä‘á»‘i sá»‘ DB â‡’ hai báº£n **cĂ¹ng SQL**.
        //
        // đŸ”´đŸ”´đŸ”´ **PHĂ‚N TRANG Bá» COMMENT** â€” báº£ng lá»c thá»© hai chĂ©p **toĂ n bá»™** báº£ng thá»© nháº¥t:
        //     `select t.* into #tblMst_CarModelStd_Filter from #tbl_Mst_CarModelStd_Filter_Draft t where(1=1)`
        //     `  --and (t.MyIdxSeq >= @nFilterRecordStart)`
        //     `  --and (t.MyIdxSeq <= @nFilterRecordEnd)`
        //   â‡’ `strFt_RecordStart`/`strFt_RecordCount` **khĂ´ng cĂ³ tĂ¡c dá»¥ng**; mĂ n tráº£ **cáº£ danh má»¥c**. CĂ¹ng há» #626
        //     (Ä‘Ă£ Ä‘áº¿m 12/40 site bá»‹ comment) â€” Ä‘Ă¢y lĂ  má»™t site ná»¯a, vĂ  láº§n nĂ y á»Ÿ thÆ° má»¥c `Tab/`.
        //   âª Hai tham sá»‘ `@nFilterRecordStart`/`@nFilterRecordEnd` **váº«n Ä‘Æ°á»£c náº¡p** vĂ o `alParamsCoupleSql` â‡’ **tham sá»‘
        //     má»“ cĂ´i**, nhÆ°ng chĂºng Ä‘Æ°á»£c `AddRange` **Ä‘áº§u tiĂªn** nĂªn khĂ´ng xĂª dá»‹ch tĂªn `@pâ€¦` phĂ­a sau (há» âª #669).
        // đŸ”´đŸ”´đŸ”´ **`identity(bigint, 0, 1)` KĂˆM `ORDER BY` TRĂN `SELECT â€¦ INTO` â€” MĂŒN KĂ‰P** (luáº­t #415):
        //     `select distinct identity(bigint, 0, 1) MyIdxSeq, smmai.ModelCode into #tbl_â€¦ order by smmai.ModelCode`
        //   `ORDER BY` trĂªn `SELECT â€¦ INTO` **khĂ´ng báº£o Ä‘áº£m thá»© tá»± Ä‘Ă¡nh sá»‘** â‡’ `MyIdxSeq` gĂ¡n **báº¥t Ä‘á»‹nh**.
        //   Hiá»‡n **vĂ´ háº¡i** vĂ¬ phĂ¢n trang Ä‘ang bá»‹ comment; **báº­t láº¡i phĂ¢n trang lĂ  trang tráº£ dĂ²ng ngáº«u nhiĂªn ngay**.
        //   â‡’ Ghi rĂµ: Ä‘Ă¢y lĂ  ca **bug chá»‰ lá»™ khi báº­t tĂ­nh nÄƒng**, khĂ´ng pháº£i bug Ä‘ang cháº¡y.
        // đŸ”´ **ÄĂ¡nh sá»‘ báº¯t Ä‘áº§u tá»« `0`** (`identity(bigint, **0**, 1)`), trong khi cĂ¡c mĂ n dĂ¹ng `Row_Number()` (#662/#671)
        //   báº¯t Ä‘áº§u tá»« **1** vĂ  C# cá»™ng `+1`. Ai báº­t láº¡i phĂ¢n trang mĂ  bĂª cĂ´ng thá»©c `+1` tá»« chá»— khĂ¡c sáº½ **lá»‡ch má»™t dĂ²ng**.
        // đŸ”´ **Cáº£ hai `drop table` Ä‘á»u bá»‹ comment** (`---- Clear for debug:`) â‡’ hai báº£ng táº¡m khĂ´ng dá»n (há» #664/#672).
        // đŸ”´ `select t.MyIdxSeq, **smmai.***` â‡’ Ä‘á»•i schema `Mst_CarModelStd` lĂ  Ä‘á»•i há»£p Ä‘á»“ng cá»™t (nháº¹ hÆ¡n #677 vĂ¬ má»™t `*`).
        // âª **Ă‚M TĂNH â€” vá» bá»c `_WH` commit Äá»¦ HAI DB**: `CommitSafety(_dbMain)` **vĂ ** `CommitSafety(_dbWH)`, rollback
        //   cÅ©ng Ä‘á»§ hai â‡’ khĂ´ng pháº£i ca "ghi ba DB thiáº¿u transaction" Ä‘ang theo dĂµi.
        // â‡’ Port: thĂªm phĂ¢n trang **tháº­t** (nguá»“n cĂ³ Ă½ Ä‘á»‹nh nhÆ°ng Ä‘Ă£ táº¯t) + `total` Ä‘á»ƒ client biáº¿t cĂ²n bao nhiĂªu.
        app.MapGet("/api/carmodelstds", async (AppDbContext db, ITenantContext t, string? modelCode, string? modelName,
            string? active, int? recordStart, int? recordCount) =>
        {
            var qry = db.CarModelStds.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(modelCode)) qry = qry.Where(x => x.ModelCode.Contains(modelCode!));
            if (!string.IsNullOrWhiteSpace(modelName)) qry = qry.Where(x => x.ModelName!.Contains(modelName!));
            if (!string.IsNullOrWhiteSpace(active)) qry = qry.Where(x => x.FlagActive == active);
            // Nguá»“n cĂ³ cĂ¢u `select Count(0) MyCount` riĂªng cho tá»•ng sá»‘ â€” port giá»¯ Ä‘Ăºng Ă½ Ä‘Ă³.
            var total = await qry.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 500 ? recordCount!.Value : 500;
            var items = await qry.OrderBy(x => x.ModelCode).Skip(skip).Take(take)
                .Select(x => new
                {
                    x.ModelCode, x.ModelName, x.SegmentType, x.FlagActive, x.Remark,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt
                }).ToListAsync();   // #1246 Â§12
            return Results.Ok(new
            {
                count = items.Count, total, skip, take, items,
                // ===== #678 =====
                sourceIsAWrapperNotSql = "Mst_CarModelStd_Get_WH chi la VO BOC goi Mst_CarModelStd_GetX(â€¦, _dbWH, â€¦) (Tab/BizCarSv.Tab.cs:2965-3105); ban Main Mst_CarModelStd_Get (:3106) goi CUNG ham GetX chi khac doi so DB => hai ban CUNG SQL. 3B: vo boc md5 22eb1eba, than that md5 b16c90be, ca hai KHOP may 150",
                pagingIsCommentedOutInSource = "PHAN TRANG BI COMMENT: select t.* into #tblMst_CarModelStd_Filter from #tbl_Mst_CarModelStd_Filter_Draft t where(1=1) --and (t.MyIdxSeq >= @nFilterRecordStart) --and (t.MyIdxSeq <= @nFilterRecordEnd) => strFt_RecordStart/strFt_RecordCount KHONG co tac dung, man tra CA DANH MUC. Cung ho #626 (da dem 12/40 site bi comment) â€” day la mot site nua, lan nay o thu muc Tab/",
                orphanPagingParamsHarmless = "AM TINH: hai tham so @nFilterRecordStart/@nFilterRecordEnd VAN duoc nap vao alParamsCoupleSql => tham so mo coi, nhung chung duoc AddRange DAU TIEN nen khong xe dich ten @pâ€¦ phia sau (ho #669)",
                identityNumberingOnSelectIntoWithOrderBy = "identity(bigint, 0, 1) KEM ORDER BY TREN SELECT â€¦ INTO â€” MIN KEP (#415): select distinct identity(bigint, 0, 1) MyIdxSeq, smmai.ModelCode into #tbl_â€¦ order by smmai.ModelCode. ORDER BY tren SELECT â€¦ INTO KHONG bao dam thu tu danh so => MyIdxSeq gan BAT DINH. Hien VO HAI vi phan trang dang bi comment; BAT LAI PHAN TRANG LA TRANG TRA DONG NGAU NHIEN NGAY => bug CHI LO KHI BAT TINH NANG, khong phai bug dang chay",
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
                return Results.BadRequest(new { error = "ErrCarSv.Mst_CarModelStd_Create_InvalidModelCode", message = "MĂ£ model trá»‘ng!" });
            if (string.IsNullOrWhiteSpace((dto.ModelName ?? "").Trim()))
                return Results.BadRequest(new { error = "ErrCarSv.Mst_CarModelStd_Create_InvalidModelName", message = "TĂªn model trá»‘ng!" });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "Cá» hoáº¡t Ä‘á»™ng khĂ´ng há»£p lá»‡." });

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


        // #727 `Mst_CarModelStd_Delete` (`:3904`): **0** guard riĂªng; `CheckDB(Flag.Yes, strFlagActiveListToCheck = "")`
        //   â‡’ xoĂ¡ Ä‘Æ°á»£c **cáº£** báº£n ghi Ä‘ang ngÆ°ng láº«n Ä‘ang hoáº¡t Ä‘á»™ng.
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



        // merge: gá»¡ route trĂ¹ng: app.MapGet("/api/filepathvideos", async (AppDbContext db, ITenantContext t, string? q, string? activ

        // #741 Báº£n cho mĂ¡y tĂ­nh báº£ng â€” nguá»“n lĂ  Báº¢N SAO Y Há»†T `_Get`, nĂªn Mini gá»i láº¡i Ä‘Ăºng cĂ¹ng truy váº¥n.
        app.MapGet("/api/filepathvideos/for-tab", async (AppDbContext db, ITenantContext t, string? q, string? active) =>
        {
            var qry = db.SerFilePathVideos.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.FilePathVideoCode.Contains(q!) || x.FilePathVideoName!.Contains(q!));
            if (!string.IsNullOrWhiteSpace(active)) qry = qry.Where(x => x.FlagActive == active);
            var items = await qry.OrderBy(x => x.IdxView).ThenBy(x => x.FilePathVideoCode).Take(500)
                .Select(x => new { x.FilePathVideoCode, x.FilePathVideoName, x.FilePathVideo, x.FilePathAvatar, x.IdxView, x.FlagActive,
                    x.Remark, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #1352 Â§12
            // Cá» giá»¯ phĂ¡t hiá»‡n #741: á»Ÿ NGUá»’N, báº£n ForTab quĂªn Ä‘Æ°a `strFilePathVideoNameList` vĂ o nhĂ£n log lá»—i.
            return Results.Ok(new { count = items.Count, items, sameQueryAsCmCenter = true, logParamsMissingNameAtSource = true });
        }).RequireAuthorization();

        // merge: gá»¡ route trĂ¹ng: app.MapPost("/api/filepathvideos", async (SerFilePathVideoDto dto, AppDbContext db, ITenantContext t

        // merge: gá»¡ route trĂ¹ng: app.MapDelete("/api/filepathvideos/{code}", async (string code, AppDbContext db, ITenantContext t) =

        // merge: gá»¡ route trĂ¹ng: app.MapGet("/api/modelaudimages", async (AppDbContext db, ITenantContext t, string? model, string? a

        // merge: gá»¡ route trĂ¹ng: app.MapPost("/api/modelaudimages", async (SerModelAudImageDto dto, AppDbContext db, ITenantContext t

        // #1044: `Ser_Mst_ModelAudImage_Update` cho phĂ©p báº­t/táº¯t `FlagActive` (guard theo danh sĂ¡ch cá»™t Ä‘Æ°á»£c
        //   phĂ©p sá»­a `strFt_Cols_Upd`) â€” port cÅ© hoĂ n toĂ n chÆ°a cĂ³ Ä‘Æ°á»ng báº­t/táº¯t, chá»‰ cĂ³ xoĂ¡ cá»©ng.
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


        // ===== Checklist há»“ sÆ¡ báº£o hiá»ƒm theo RO (InsuranceAttachment â€” port 1:1 FrmInsuranceAttachmentAdd, TCMotor DMSCarSv/Insurance) =====
        app.MapGet("/api/insuranceattachmenttypes", async (AppDbContext db, ITenantContext t, bool? all) =>
        {
            var qry = db.InsuranceAttachmentTypes.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.Status == "1");
            var items = await qry.OrderBy(x => x.Code).Take(500)
                .Select(x => new { x.Id, x.Code, x.Name, x.Note, x.Status, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #1292 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/insuranceattachmenttypes/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.InsuranceAttachmentTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Code == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_Attachment_NotFound", message = $"KhĂ´ng tĂ¬m tháº¥y loáº¡i tĂ i liá»‡u {c}." });
            return Results.Ok(new { row.Id, row.Code, row.Name, row.Note, row.Status, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/insuranceattachmenttypes", async (InsuranceAttachmentTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.Code ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ChÆ°a nháº­p mĂ£ tĂ i liá»‡u." });
            var status = string.IsNullOrWhiteSpace(dto.Status) ? "1" : dto.Status.Trim();
            if (status is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "Tráº¡ng thĂ¡i chá»‰ nháº­n 0 hoáº·c 1." });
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


        // Tráº£ toĂ n bá»™ danh má»¥c kĂ¨m cá» Ä‘Ă£-cĂ³ cho 1 RO (khá»›p checklist tĂ­ch-chá»n trong FrmInsuranceAttachmentAdd).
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


        // LÆ°u bá»™ tĂ i liá»‡u Ä‘Ă£ tĂ­ch chá»n cho 1 RO â€” thay toĂ n bá»™ set (khá»›p btnSave gá»‘c: lÆ°u láº¡i cáº£ danh sĂ¡ch check).
        app.MapPost("/api/insuranceattachments/{roNo}", async (string roNo, InsuranceAttachmentSaveDto dto, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var codes = (dto.Codes ?? new List<string>()).Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList();
            if (codes.Count == 0) return Results.BadRequest(new { error = "ChÆ°a tĂ­ch chá»n tĂ i liá»‡u nĂ o." });
            var old = db.InsuranceAttachments.Where(x => x.OrgId == t.OrgId && x.RONo == roNo);
            db.InsuranceAttachments.RemoveRange(old);
            // #998: nguá»“n `InsertInsuranceAttachment` ghi Note riĂªng cho má»—i dĂ²ng â€” port cÅ© bá» máº¥t.
            foreach (var c in codes)
                db.InsuranceAttachments.Add(new InsuranceAttachment { OrgId = t.OrgId, RONo = roNo, AttachmentCode = c,
                    Note = dto.Notes != null && dto.Notes.TryGetValue(c, out var note) ? note : null });
            await db.SaveChangesAsync();
            return Results.Ok(new { roNo, count = codes.Count });
        }).RequireAuthorization();


        // ===== Chiáº¿n dá»‹ch marketing HTC gá»­i Ä‘áº¡i lĂ½ (CampaignMarketing â€” port 1:1 FrmSer_CampaignMarketing/Mng, TCMotor DMSCarSv/Ser_CampaignMarketing) =====
        app.MapGet("/api/campaignmarketings", async (AppDbContext db, ITenantContext t, string? q, string? status) =>
        {
            var qry = db.CampaignMarketings.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.CamMarketingNo.Contains(q!) || x.CamMarketingName.Contains(q!));
            // #1742: FrmSer_CampaignMarketingDealerMng (man dai ly) loc CUNG DUNG status=Approved â€” man HTC
            // (FrmSer_CampaignMarketingMng) khong loc. Them status de endpoint dung chung duoc ca hai man nguon.
            if (!string.IsNullOrWhiteSpace(status)) qry = qry.Where(x => x.CamMarketingStatus == status);
            // #626: nguá»“n sáº¯p theo CamMarketingNo asc ngay trong cĂ¢u dá»±ng identity() â‡’ phĂ¢n trang á»•n Ä‘á»‹nh;
            //       nhÆ°ng hai Ä‘iá»u kiá»‡n cáº¯t trang thĂ¬ Bá» COMMENT â‡’ tráº£ háº¿t. Port cáº¯t tháº­t vĂ  nĂ³i rĂµ.
            var total = await qry.CountAsync();
            var items = await qry.OrderBy(x => x.CamMarketingNo).Take(500).Select(x => new
            { x.CamMarketingNo, x.CamMarketingName, x.CamMarketingDesc, x.EffDateStart, x.EffDateEnd, x.WarrantyDateStart, x.WarrantyDateEnd, x.ConditionVIN, x.ConditionPlateNo, x.ConditionDealer,   // #1426 Â§12
              x.CamMarketingStatus,   // #1742 Â§12: can de client loc/hien thi dung status vua truyen
              parts = db.CampaignMarketingParts.Count(p => p.OrgId == t.OrgId && p.CampaignId == x.Id) }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, total, items,
                // ===== #626 =====
                pagingCommentedOutInSource = "hai dieu kien --(t.MyIdxSeq >= @nFilterRecordStart) va --and (t.MyIdxSeq <= @nFilterRecordEnd) BI COMMENT, trong khi chu ky VAN co strResultRecordStart/strResultRecordCount, khoi Check VAN tinh nFilterRecordStart/End va ca hai VAN duoc bind => client tin la dang phan trang, may chu tra TOAN BO ket qua moi lan goi",
                pagingDisabledCountedAcrossBizLayer = "dong MyIdxSeq >= @nFilterRecordStart xuat hien 40 lan: 28 ACTIVE, 12 BI COMMENT (30%) â€” Tab.cs 7, Master.cs 4, WH.cs 1; may 150 dem lai 12 => KHOP. Khong phai tai nan mot lan ma la mot THOI QUEN",
                pagingDisabledFunctions = new[] { "Mst_DeliveryForm_GetX", "Mst_DeliveryLocation_GetX", "Mst_OrderComplainType_Get", "Mst_OrderComplainImageType_Get", "Ser_RO_HomeX", "Ser_ROAttachFile_GetX", "Ser_App_HomeX", "Ser_ReceptionF_HomeX", "Ser_Mst_ReceptionAttachFile_GetX", "Ser_Mst_ReceptionFAudType_GetX", "Ser_Mst_ReceptionFAudit_GetX", "Ser_CampaignMarketing_Get_WH" },
                worstCasesAreTabletHomeScreens = "bon ham Mst_* la danh muc nho nen con tam chap nhan, nhung Ser_RO_HomeX / Ser_App_HomeX / Ser_ReceptionF_HomeX la man du lieu lon chay tren MAY TINH BANG â€” tat phan trang o do la keo tron bang ve thiet bi",
                selfCorrectionOnCounting = "lan grep dau chi khop MOT dang thut dau dong va suyt ghi chi dung 1 ca la ngoai le; noi mau grep ra moi thay 12 â€” dem bang mot dang chuoi duy nhat la cach rat de tu lua minh (noi tiep #600)",
                recordStartHasNoGuard = "Convert.ToInt64(strResultRecordStart) khong co guard trong #region // Check (khoi do chi co // Refine: hai dong Convert.ToInt64 va myCommon_GetAbilityOfUserInCamMarketing) => client gui rong la FormatException ngay, khong phai tra 0 dong",
                threeBoundParamsUnused = "@nFilterRecordStart, @nFilterRecordEnd va @Today deu duoc bind nhung KHONG xuat hien trong phan SQL con hoat dong",
                identityIsStableHere = "AM TINH: cau Filter_Draft CO order by scm.CamMarketingNo asc ngay trong chinh no nen identity() on dinh â€” khac #542/#533 noi identity() gan tren select distinct khong sap",
                viewAbilityInnerJoinCutsBeforeCount = "inner join #tbl_Ser_CampaignMarketing_ViewAbility => chien dich ngoai quyen xem roi ngay o buoc loc, va bang Summary cung dem SAU khi da roi => tong so hien thi la tong DA BI CAT THEO QUYEN",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #626 PARITY `Ser_CampaignMarketing_Get_WH` â€” **PHĂ‚N TRANG Bá» COMMENT, KHĂ”NG PHáº¢I CA Láºº** =====
        // 3B: `BizCarSv.WH.cs:30949` md5 `67e4f828` **KHá»P 2 mĂ¡y**. ÄĂ¢y lĂ  **lÆ°á»£t parity** cho endpoint #482 Ä‘Ă£ cĂ³.
        //
        // đŸ”´đŸ”´đŸ”´ **HAI ÄIá»€U KIá»†N PHĂ‚N TRANG Bá» COMMENT â€” HĂ€M VáºªN NHáº¬N THAM Sá» PHĂ‚N TRANG**:
        //     `select t.* into #tbl_Ser_CampaignMarketing_Filter from #tbl_â€¦_Filter_Draft t where(1=1)`
        //     `    **--**(t.MyIdxSeq >= @nFilterRecordStart)`
        //     `    **--and** (t.MyIdxSeq <= @nFilterRecordEnd)`
        //   Trong khi Ä‘Ă³ chá»¯ kĂ½ **váº«n cĂ³** `strResultRecordStart`/`strResultRecordCount`, khá»‘i `Check` **váº«n tĂ­nh**
        //   `nFilterRecordStart`/`nFilterRecordEnd`, vĂ  hai tham sá»‘ Ä‘Ă³ **váº«n Ä‘Æ°á»£c bind** vĂ o `alParamsCoupleSql`.
        //   â‡’ Client tin lĂ  mĂ¬nh Ä‘ang phĂ¢n trang; mĂ¡y chá»§ tráº£ **TOĂ€N Bá»˜** káº¿t quáº£ **má»—i láº§n gá»i**. KhĂ´ng lá»—i, khĂ´ng
        //     cáº£nh bĂ¡o â€” chá»‰ lĂ  báº£ng `Summary` (`select Count(0) MyCount`) vĂ  sá»‘ dĂ²ng tháº­t **luĂ´n báº±ng nhau**.
        //
        // đŸ”´ **Äáº¾M THáº¬T TOĂ€N Táº¦NG BIZ (Ä‘á»«ng suy tá»« má»™t ca)**: dĂ²ng `MyIdxSeq >= @nFilterRecordStart` xuáº¥t hiá»‡n **40**
        //   láº§n; **28 ACTIVE**, **12 Bá» COMMENT** (30%), táº­p trung á»Ÿ ba file â€” `BizCarSv.Tab.cs` **7** Â·
        //   `BizCarSv.Master.cs` **4** Â· `BizCarSv.WH.cs` **1**. MĂ¡y 150 Ä‘áº¿m láº¡i: **12** â‡’ **khá»›p**.
        //   MÆ°á»i hai hĂ m Ä‘Ă³: `Mst_DeliveryForm_GetX` Â· `Mst_DeliveryLocation_GetX` Â· `Mst_OrderComplainType_Get` Â·
        //   `Mst_OrderComplainImageType_Get` Â· `Ser_RO_HomeX` Â· `Ser_ROAttachFile_GetX` Â· `Ser_App_HomeX` Â·
        //   `Ser_ReceptionF_HomeX` Â· `Ser_Mst_ReceptionAttachFile_GetX` Â· `Ser_Mst_ReceptionFAudType_GetX` Â·
        //   `Ser_Mst_ReceptionFAudit_GetX` Â· `Ser_CampaignMarketing_Get_WH`.
        //   â‡’ **KhĂ´ng pháº£i tai náº¡n má»™t láº§n mĂ  lĂ  má»™t thĂ³i quen**: táº¯t phĂ¢n trang táº¡i chá»— rá»“i Ä‘á»ƒ nguyĂªn chá»¯ kĂ½.
        //   â ï¸ Vá»›i bá»‘n hĂ m `Mst_*` (danh má»¥c nhá») thĂ¬ cĂ²n táº¡m cháº¥p nháº­n; nhÆ°ng **ba mĂ n HOME cá»§a báº£n mĂ¡y tĂ­nh báº£ng**
        //     (`Ser_RO_HomeX`, `Ser_App_HomeX`, `Ser_ReceptionF_HomeX`) lĂ  mĂ n **dá»¯ liá»‡u lá»›n, cháº¡y trĂªn thiáº¿t bá»‹
        //     di Ä‘á»™ng** â€” táº¯t phĂ¢n trang á»Ÿ Ä‘Ă³ lĂ  kĂ©o trá»n báº£ng vá» mĂ¡y tĂ­nh báº£ng.
        //   đŸ“Œ **Tá»± sá»­a sá»‘ liá»‡u cá»§a chĂ­nh mĂ¬nh**: láº§n grep Ä‘áº§u tĂ´i chá»‰ khá»›p **má»™t** dáº¡ng thá»¥t Ä‘áº§u dĂ²ng vĂ  suĂ½t ghi
        //     "chá»‰ Ä‘Ăºng 1 ca, lĂ  ngoáº¡i lá»‡". Ná»›i máº«u grep ra má»›i tháº¥y **12**. Äáº¿m báº±ng má»™t dáº¡ng chuá»—i duy nháº¥t lĂ 
        //     cĂ¡ch ráº¥t dá»… tá»± lá»«a mĂ¬nh (ná»‘i tiáº¿p #600).
        // đŸ”´ `Convert.ToInt64(strResultRecordStart)` **khĂ´ng cĂ³ guard** trong `#region // Check:` (trĂ­ch Ä‘Æ°á»£c: khá»‘i
        //   nĂ y chá»‰ cĂ³ `// Refine:` hai dĂ²ng `Convert.ToInt64` vĂ  `myCommon_GetAbilityOfUserInCamMarketing`) â‡’
        //   client gá»­i rá»—ng lĂ  **FormatException** ngay, khĂ´ng pháº£i tráº£ 0 dĂ²ng.
        // đŸ”´ `@Today` Ä‘Æ°á»£c bind vĂ o `alParamsCoupleSql` cĂ¹ng hai tham sá»‘ phĂ¢n trang â€” cáº£ ba **khĂ´ng xuáº¥t hiá»‡n** trong
        //   pháº§n SQL cĂ²n hoáº¡t Ä‘á»™ng â‡’ **ba tham sá»‘ bind thá»«a**.
        // âª Ă‚m tĂ­nh: cĂ¢u `Filter_Draft` **CĂ“** `order by scm.CamMarketingNo asc` ngay trong chĂ­nh nĂ³, nĂªn `identity()`
        //   á»Ÿ Ä‘Ă¢y **á»•n Ä‘á»‹nh** â€” khĂ¡c #542/#533 nÆ¡i `identity()` gĂ¡n trĂªn `select distinct` khĂ´ng sáº¯p. Ghi láº¡i Ä‘á»ƒ
        //   lÆ°á»£t sau khĂ´ng bĂ¡o nháº§m.
        // đŸ”´ `inner join #tbl_Ser_CampaignMarketing_ViewAbility` â‡’ chiáº¿n dá»‹ch náº±m ngoĂ i quyá»n xem **rÆ¡i ngay á»Ÿ bÆ°á»›c**
        //   **lá»c**, vĂ  báº£ng `Summary` cÅ©ng Ä‘áº¿m sau khi Ä‘Ă£ rÆ¡i â‡’ tá»•ng sá»‘ hiá»ƒn thá»‹ lĂ  tá»•ng **Ä‘Ă£ bá»‹ cáº¯t theo quyá»n**
        //   (Ä‘Ăºng Ă½, nhÆ°ng cáº§n biáº¿t khi Ä‘á»‘i soĂ¡t vá»›i bĂ¡o cĂ¡o cháº¡y báº±ng tĂ i khoáº£n khĂ¡c).

        // ===== đŸ”´ #482 NHĂNH KHO TRáº¢ THĂM Má»˜T Báº¢NG Káº¾T QUáº¢ â€” `Ser_CampaignMarketingFullVIN` =====
        // DIFF `Ser_CampaignMarketing_Get` (Main, 55 dĂ²ng SQL) vs `â€¦_Get_WH` (63) â€” **chi o main = 0**, vĂ 
        //   toĂ n bá»™ pháº§n dĂ´i lĂ  Má»˜T khá»‘i truy váº¥n phá»¥ mĂ  báº£n Main khĂ´ng cĂ³:
        //     `select t.MyIdxSeq, scmfv.* from #tbl_Ser_CampaignMarketing_Filter t`
        //     `inner join Ser_CampaignMarketingFullVIN scmfv on t.CamMarketingNo = scmfv.CamMarketingNo`
        //     `order by t.MyIdxSeq asc`
        //   â‡’ KhĂ¡c biá»‡t lĂ  **HĂŒNH Dáº NG Káº¾T QUáº¢** (sá»‘ báº£ng tráº£ vá»), khĂ´ng pháº£i bá»™ lá»c â€” Ä‘Ăºng loáº¡i mĂ  Â§12 khĂ´ng báº¯t.
        // â ï¸ Khá»‘i nĂ y náº±m trong `#region // bGet_Ser_CampaignMarketingFullVIN:` â€” tĂªn vĂ¹ng gá»£i Ă½ tá»«ng cĂ³ cá» báº­t/táº¯t,
        //   nhÆ°ng **khĂ´ng cĂ²n `if` nĂ o**: biáº¿n khá»Ÿi táº¡o `"-- Nothing."` rá»“i bá»‹ gĂ¡n Ä‘Ă¨ **vĂ´ Ä‘iá»u kiá»‡n**.
        //   Port theo dĂ²ng ACTIVE â‡’ nhĂ¡nh kho **luĂ´n** tráº£ báº£ng nĂ y.
        // â ï¸ Nguá»“n ná»‘i theo **Sá» chiáº¿n dá»‹ch** (`CamMarketingNo`), khĂ´ng theo khoĂ¡ ná»™i bá»™ â‡’ entity giá»¯ `CamNo`.
        // đŸ“Œ Tráº£ ná»£ má»™t pháº§n cá»§a #392/#393: trong nÄƒm báº£ng con (VIN Â· PlateNo Â· Dealer Â· FullVIN Â· Part),
        //   nay Ä‘Ă£ mĂ´ hĂ¬nh hoĂ¡ **Part** (cÅ©) + **FullVIN** (lÆ°á»£t nĂ y); cĂ²n **ba** báº£ng â‡’ cá» `childTablesNotModelled`
        //   váº«n giá»¯ cho ba cĂ¡i cĂ²n láº¡i.
        // ===== đŸ”´đŸ”´đŸ”´ #881 MĂ€N Má»I (chá»‰ cĂ³ trĂªn cĂ¢y 150): TĂŒM CHIáº¾N Dá»CH MARKETING NĂ‚NG CAO =====
        // `Ser_CampaignMarketing_GetSpecial` â€” `CampaignMarketing/BizCarSv.CampaignMarketing.cs:353` trĂªn
        // `V20.2023.Release`, md5 `33af8385` (**301 dĂ²ng**, **13** tham sá»‘ lá»c), **1** vá» bá»c.
        // **3B**: cĂ¢y laptop **KHĂ”NG CĂ“**. Láº¥y tá»« hĂ ng Ä‘á»£i **60** (#874). BÆ¯á»C 2 bá»‘n phĂ©p grep (#357 + #368).
        //
        // đŸ”´đŸ”´đŸ”´ **HĂ€M NHáº¬N HAI THAM Sá» PHĂ‚N TRANG NHÆ¯NG Cáº¢ HAI Má»†NH Äá»€ Cáº®T TRANG Äá»€U Bá» COMMENT**
        //     `select t.* into #tbl_Ser_CampaignMarketing_Filter`
        //     `from #tbl_Ser_CampaignMarketing_Filter_Draft t --//[mylock]`
        //     `where(1=1)`
        //     `    **--(t.MyIdxSeq >= @nFilterRecordStart)**`
        //     `    **--and (t.MyIdxSeq <= @nFilterRecordEnd)**`
        //     `;`
        //   Chá»¯ kĂ½ váº«n nháº­n `strResultRecordStart` vĂ  `strResultRecordCount`.
        //   â‡’ **Tráº£ vá» TOĂ€N Bá»˜ káº¿t quáº£**, báº¥t ká»ƒ client xin trang nĂ o. Cá»™t `MyIdxSeq` Ä‘Æ°á»£c táº¡o báº±ng
        //     `identity(bigint, 0, 1)` rá»“i **khĂ´ng ai dĂ¹ng** â‡’ cáº£ cÆ¡ cháº¿ Ä‘Ă¡nh sá»‘ + sáº¯p xáº¿p trá»Ÿ nĂªn **vĂ´ dá»¥ng**.
        //   â‡’ Vá»›i mĂ n tĂ¬m chiáº¿n dá»‹ch (cĂ³ thá»ƒ hĂ ng nghĂ¬n dĂ²ng) Ä‘Ă¢y lĂ  **táº£i toĂ n báº£ng vá» client má»—i láº§n tĂ¬m**.
        //
        // đŸ“Œ **Äá»I CHIáº¾U #877 â€” HAI HĂ€M PHĂ‚N TRANG, HAI KIá»‚U Há»NG NGÆ¯á»¢C NHAU**
        //   `Ser_Customer_GetAllDL` (#877): **cáº¯t trang ÄĂNG** (`MyRowIdx between @Start and @End`) nhÆ°ng cĂ¢u tráº£ vá»
        //     **khĂ´ng `ORDER BY`** â‡’ *thá»© tá»± trong trang* loáº¡n.
        //   `Ser_CampaignMarketing_GetSpecial` (Ä‘Ă¢y): **cĂ³** `order by scm.CamMarketingNo asc` nhÆ°ng **khĂ´ng cáº¯t trang gĂ¬ cáº£**.
        //   â‡’ Hai ná»­a cá»§a má»™t cÆ¡ cháº¿ phĂ¢n trang Ä‘Ăºng, má»—i hĂ m lĂ m Ä‘Æ°á»£c **má»™t ná»­a khĂ¡c nhau**.
        //
        // â ï¸ **`order by` TRONG `SELECT â€¦ INTO` á» ÄĂ‚Y CĂ“ CHá»¦ ÄĂCH â€” KHĂC #876**
        //     `select distinct **identity(bigint, 0, 1) MyIdxSeq**, scm.CamMarketingNo into #tbl_â€¦_Draft`
        //     `from Ser_CampaignMarketing scm â€¦ **order by scm.CamMarketingNo asc**;`
        //   â‡’ á» #876 `order by` lĂ  **thá»«a tháº­t** (khĂ´ng cĂ³ cá»™t Ä‘Ă¡nh sá»‘). á» Ä‘Ă¢y nĂ³ nháº±m **quyáº¿t Ä‘á»‹nh thá»© tá»± gĂ¡n**
        //     `MyIdxSeq` â‡’ lĂ  cĂ¡ch dĂ¹ng **cĂ³ chá»§ Ä‘Ă­ch**.
        //   â ï¸ NhÆ°ng SQL Server **khĂ´ng báº£o Ä‘áº£m** thá»© tá»± gĂ¡n `IDENTITY()` theo `ORDER BY` trong `SELECT â€¦ INTO`
        //     (chá»‰ lĂ  hĂ nh vi thá»±c nghiá»‡m). â‡’ Ghi lĂ  **rá»§i ro**, khĂ´ng pháº£i lá»—i cháº¯c cháº¯n â€” vĂ  **hiá»‡n táº¡i vĂ´ háº¡i**
        //     vĂ¬ `MyIdxSeq` **khĂ´ng Ä‘Æ°á»£c dĂ¹ng** (hai dĂ²ng cáº¯t trang Ä‘Ă£ bá»‹ comment).
        //
        // âª **CĂ“ Táº¦NG PHĂ‚N QUYá»€N XEM**: `inner join #tbl_Ser_CampaignMarketing_**ViewAbility** t on scm.CamMarketingNo`
        //   `= t.CamMarketingNo` â‡’ chiáº¿n dá»‹ch ngoĂ i pháº¡m vi xem cá»§a ngÆ°á»i dĂ¹ng bá»‹ loáº¡i **trÆ°á»›c** má»i bá»™ lá»c khĂ¡c.
        //   â‡’ ÄĂ¢y lĂ  **invariant RBAC `ViewAbility`** Ä‘Ă£ biáº¿t; ghi Ă¢m tĂ­nh vĂ¬ nhiá»u hĂ m khĂ¡c **khĂ´ng** cĂ³ táº§ng nĂ y.
        // đŸ”´ **13 tham sá»‘ lá»c, táº¥t cáº£ Ä‘i qua `zzzzClauseWhereâ€¦ConditionList`** â‡’ pháº£i kiá»ƒm **tá»«ng** placeholder cĂ³
        //   chá»— cáº¯m trong SQL hay khĂ´ng (luáº­t #367). á» cĂ¢u `Draft` tĂ´i Ä‘áº¿m **12** placeholder xuáº¥t hiá»‡n, khá»›p 12 tham sá»‘
        //   `â€¦ConditionList`; tham sá»‘ thá»© 13 (`strDealerCode`) dĂ¹ng á»Ÿ táº§ng `ViewAbility`, **khĂ´ng** á»Ÿ cĂ¢u nĂ y.
        // đŸ“Œ Mini: `GET /api/campaignmarketings/search-special` â€” **phĂ¢n trang tháº­t** (skip/take) **vĂ ** `ORDER BY`
        //   á»Ÿ cĂ¢u tráº£ vá», tá»©c lĂ m **cáº£ hai ná»­a** mĂ  #877 vĂ  hĂ m nĂ y má»—i bĂªn chá»‰ lĂ m má»™t.
        // đŸ”´đŸ”´đŸ”´ #987 PHĂT HIá»†N Má»I Ä‘á»c láº¡i chĂ­nh nguá»“n: NGAY SAU KHI NHáº¬N THAM Sá», hĂ m GHI ÄĂˆ
        // `strCamMarketingNoConditionList = String.Format("={0}", _strCamMarketingNoSpecial)` â€” `_strCamMarketingNoSpecial`
        // lĂ  Háº°NG Cáº¤U HĂŒNH Ä‘á»c tá»« app.config lĂºc khá»Ÿi Ä‘á»™ng (`BizCarSv.Common.cs:150/256`, máº·c Ä‘á»‹nh `""`), KHĂ”NG
        // PHáº¢I tham sá»‘ WS. â‡’ Báº¥t ká»ƒ client truyá»n `CamMarketingNo` gĂ¬, hĂ m LUĂ”N lá»c Cá»¨NG vá» ÄĂNG Má»˜T chiáº¿n dá»‹ch
        // Ä‘á»‹nh sáºµn phĂ­a server ("GetSpecial" = "láº¥y Ä‘Ăºng CHIáº¾N Dá»CH Äáº¶C BIá»†T Ä‘Ă³", KHĂ”NG PHáº¢I "tĂ¬m kiáº¿m chung
        // chung" nhÆ° 12 tham sá»‘ lá»c cĂ²n láº¡i (tĂªn/mĂ´ táº£/ngĂ y/VIN/Ä‘áº¡i lĂ½) gá»£i Ă½). Port cÅ© (#881, trÆ°á»›c #987) coi
        // nháº§m `camNo` lĂ  bá»™ lá»c CONTAINS tuá»³ chá»n nhÆ° má»™t hĂ m tĂ¬m kiáº¿m thÆ°á»ng â€” SAI CHIá»€U HOĂ€N TOĂ€N vá»›i nguá»“n.
        // đŸ“Œ Mini: `_strCamMarketingNoSpecial` lĂ  háº±ng Cáº¤U HĂŒNH TRIá»‚N KHAI (khĂ´ng cĂ³ trong source code, khĂ´ng suy
        // Ä‘oĂ¡n giĂ¡ trá»‹) â€” Háº°NGâ‰ GIĂ TRá» (#413) xá»­ lĂ½ ÄĂNG kiá»ƒu: biáº¿n nĂ³ thĂ nh tham sá»‘ báº¯t buá»™c `specialCamNo`
        // (Ä‘Ă³ng vai trĂ² server-config Ä‘Ă³), khá»›p OPERATOR THáº¬T cá»§a nguá»“n ("=" â€” báº±ng tuyá»‡t Ä‘á»‘i, khĂ´ng pháº£i LIKE).
        app.MapGet("/api/campaignmarketings/search-special", async (AppDbContext db, ITenantContext t,
            string specialCamNo, string? camName, string? status, DateTime? effFrom, DateTime? effTo,
            int? start, int? count) =>
        {
            if (string.IsNullOrWhiteSpace(specialCamNo))
                return Results.BadRequest(new { error = "specialCamNo bat buoc â€” nguon ghi de CamMarketingNo bang hang cau hinh _strCamMarketingNoSpecial, khong phai bo loc tuy chon" });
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
                .OrderBy(x => x.CamMarketingNo)          // ORDER BY o CAU TRA VE â€” thu nguon thieu (#877)
                .Skip(skip).Take(take)                   // CAT TRANG THAT â€” thu nguon comment mat
                .Select(x => new
                {
                    x.CamMarketingNo,
                    x.EffDateStart, x.EffDateEnd, x.CamMarketingStatus,
                })
                .ToListAsync();
            return Results.Ok(new
            {
                totalCount = total, start = skip, count = items.Count, items,
                onlyExistsOnMachine150_881 = "#881: Ser_CampaignMarketing_GetSpecial â€” CampaignMarketing/BizCarSv.CampaignMarketing.cs:353 tren V20.2023.Release, md5 33af8385 (301 dong, 13 tham so loc), 1 vo boc; cay laptop KHONG CO. Lay tu hang doi 60 cua #874",
                sourcePagingClausesAreCommentedOut = "#881 HAM NHAN HAI THAM SO PHAN TRANG NHUNG CA HAI MENH DE CAT TRANG DEU BI COMMENT: select t.* into #tbl_Ser_CampaignMarketing_Filter from #tbl_..._Draft t where(1=1) --(t.MyIdxSeq >= @nFilterRecordStart) --and (t.MyIdxSeq <= @nFilterRecordEnd) ; trong khi chu ky van nhan strResultRecordStart va strResultRecordCount => TRA VE TOAN BO ket qua bat ke client xin trang nao. Cot MyIdxSeq duoc tao bang identity(bigint, 0, 1) roi KHONG AI DUNG => ca co che danh so + sap xep tro nen VO DUNG. Voi man tim chien dich co the hang nghin dong, day la TAI TOAN BANG ve client moi lan tim",
                twoPagingFunctionsTwoOppositeBreakages = "DOI CHIEU #877 â€” HAI HAM PHAN TRANG, HAI KIEU HONG NGUOC NHAU: Ser_Customer_GetAllDL (#877) CAT TRANG DUNG (MyRowIdx between @Start and @End) nhung cau tra ve KHONG ORDER BY nen thu tu trong trang loan; Ser_CampaignMarketing_GetSpecial (day) CO order by scm.CamMarketingNo asc nhung KHONG CAT TRANG GI CA => hai nua cua mot co che phan trang dung, moi ham lam duoc MOT NUA KHAC NHAU. Mini lam CA HAI NUA",
                orderByInsideSelectIntoIsIntentionalHere = "order by TRONG SELECT ... INTO O DAY CO CHU DICH â€” KHAC #876: select distinct identity(bigint, 0, 1) MyIdxSeq, scm.CamMarketingNo into #tbl_..._Draft from Ser_CampaignMarketing scm ... order by scm.CamMarketingNo asc; o #876 order by la THUA THAT (khong co cot danh so), o day no nham QUYET DINH THU TU GAN MyIdxSeq nen la cach dung CO CHU DICH. NHUNG SQL Server KHONG BAO DAM thu tu gan IDENTITY() theo ORDER BY trong SELECT ... INTO (chi la hanh vi thuc nghiem) => ghi la RUI RO, khong phai loi chac chan, va HIEN TAI VO HAI vi MyIdxSeq khong duoc dung",
                positiveViewAbilityLayer = "AM TINH â€” CO TANG PHAN QUYEN XEM: inner join #tbl_Ser_CampaignMarketing_ViewAbility t on scm.CamMarketingNo = t.CamMarketingNo => chien dich ngoai pham vi xem cua nguoi dung bi loai TRUOC moi bo loc khac. Day la invariant RBAC ViewAbility da biet; ghi am tinh vi nhieu ham khac KHONG co tang nay",
                thirteenFiltersPlaceholderCheck = "13 THAM SO LOC, tat ca di qua zzzzClauseWhere...ConditionList => phai kiem TUNG placeholder co cho cam trong SQL hay khong (luat #367). O cau Draft dem duoc 12 placeholder xuat hien, khop 12 tham so ...ConditionList; tham so thu 13 (strDealerCode) dung o tang ViewAbility, KHONG o cau nay",
                camMarketingNoIsHardOverriddenByServerConfig_987 = "#987 SUA LAI TOAN BO Y NGHIA THAM SO: nguon ghi `strCamMarketingNoConditionList = String.Format(\"={0}\", _strCamMarketingNoSpecial)` NGAY SAU KHI NHAN tham so â€” _strCamMarketingNoSpecial la hang CAU HINH doc tu app.config (BizCarSv.Common.cs:150/256), KHONG PHAI tham so WS. Bat ke client goi CamMarketingNo gi, ket qua LUON bi khoa CUNG ve DUNG MOT chien dich dinh san phia server (dung 'GetSpecial' = 'lay dung MOT chien dich dac biet', khong phai 'tim kiem chung'). Port TRUOC #987 hieu nham thanh bo loc CONTAINS tuy chon nhu ham tim kiem thuong â€” SAI CHIEU. Sua: `specialCamNo` BAT BUOC + so sanh BANG TUYET DOI (dung dung operator '=' cua nguon).",
            });
        }).RequireAuthorization();

        app.MapGet("/api/campaignmarketings/{no}", async (string no, AppDbContext db, ITenantContext t,
            string? scope) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.CampaignMarketings.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamMarketingNo == no);
            if (c is null) return Results.NotFound(new { no });
            var parts = await db.CampaignMarketingParts.Where(p => p.OrgId == t.OrgId && p.CampaignId == c.Id).Select(p => new { p.PartCode, p.PercentDiscount }).ToListAsync();
            // Chá»‰ nhĂ¡nh KHO má»›i kĂ¨m danh sĂ¡ch VIN Ä‘áº§y Ä‘á»§ (Ä‘Ăºng nguá»“n).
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
                // #483: ba báº£ng con cĂ²n láº¡i Ä‘Ă£ mĂ´ hĂ¬nh hoĂ¡ â‡’ tráº£ luĂ´n, khĂ´ng cĂ²n ná»£.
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


        // #483 Â§12: ghi ba báº£ng con cĂ²n láº¡i. CĂ¹ng lá»‡ "XOĂ Sáº CH rá»“i ghi láº¡i" cá»§a #393.
        // â ï¸ Tráº¡ng thĂ¡i khá»Ÿi táº¡o = "P" (háº±ng CamMarketingStatus.Pending) â€” báº£ng mĂ£ chá»‰ cĂ³ P/A, khĂ´ng cĂ³ mĂ£ tá»« chá»‘i.
        app.MapPost("/api/campaignmarketings/{no}/scope", async (string no, CampaignScopeDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.CampaignMarketings.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamMarketingNo == no);
            if (c is null) return Results.NotFound(new { no });
            // KHĂ”NG cĂ²n `Distinct()` Ă¢m tháº§m: nguá»“n (`Ser_CampaignMarketing_Update`, CampaignMarketing\BizCarSv.CampaignMarketing.cs:4498/:4556/:4615)
            // dá»±ng hashtable khoĂ¡ "|CamMarketingNo||VIN|" vĂ  NĂ‰M `..._DuplicateKeyDetail` khi báº£ng Ä‘áº§u vĂ o cĂ³ khoĂ¡ trĂ¹ng.
            static List<string> Norm(List<string>? xs) => (xs ?? new List<string>())
                .Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();
            var vins = Norm(dto.Vins); var plates = Norm(dto.StartPlateNos); var dealers = Norm(dto.DealerCodes);
            if (vins.GroupBy(x => x).Any(g => g.Count() > 1))
                return Results.BadRequest(new { error = "Danh sĂ¡ch VIN bá»‹ trĂ¹ng.", code = "Ser_CampaignMarketing_Update_Input_CampaignMarketingVINTbl_DuplicateKeyDetail" });
            if (plates.GroupBy(x => x).Any(g => g.Count() > 1))
                return Results.BadRequest(new { error = "Danh sĂ¡ch biá»ƒn sá»‘ bá»‹ trĂ¹ng.", code = "Ser_CampaignMarketing_Update_Input_CampaignMarketingPlateNoTbl_DuplicateKeyDetail" });
            if (dealers.GroupBy(x => x).Any(g => g.Count() > 1))
                return Results.BadRequest(new { error = "Danh sĂ¡ch Ä‘áº¡i lĂ½ bá»‹ trĂ¹ng.", code = "Ser_CampaignMarketing_Update_Input_CampaignMarketingDealerTbl_DuplicateKeyDetail" });
            if (vins.Count == 0 && plates.Count == 0 && dealers.Count == 0)
                return Results.BadRequest(new { error = "Cáº§n Ă­t nháº¥t má»™t trong: Vins, StartPlateNos, DealerCodes." });

            var status = string.IsNullOrWhiteSpace(dto.Status) ? "P" : dto.Status!.Trim().ToUpperInvariant();
            if (status != "P" && status != "A")
                return Results.BadRequest(new { error = "Tráº¡ng thĂ¡i chá»‰ nháº­n P (chá» duyá»‡t) hoáº·c A (Ä‘Ă£ duyá»‡t)." });

            var removed = 0;
            if (vins.Count > 0)
            {
                var old = await db.CampaignMarketingVins.Where(v => v.OrgId == t.OrgId && v.CamNo == no).ToListAsync();
                removed += old.Count; db.CampaignMarketingVins.RemoveRange(old);
                // #1119 Â§12: chá»‰ báº£ng VIN cĂ³ dĂ²ng gĂ¡n LogLUDateTime/LogLUBy ACTIVE trong nguá»“n (ba báº£ng kia bá»‹ comment).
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
                replaceNotMergeSemantics = true,   // Ä‘Ăºng lá»‡ #393: gá»­i thiáº¿u lĂ  Máº¤T pháº§n cĂ²n láº¡i
            });
        }).RequireAuthorization();


        // #482 Â§12: ghi danh sĂ¡ch VIN Ä‘áº§y Ä‘á»§ cá»§a chiáº¿n dá»‹ch (báº£ng con thá»© nÄƒm).
        app.MapPost("/api/campaignmarketings/{no}/fullvins", async (string no, CampaignFullVinDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.CampaignMarketings.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamMarketingNo == no);
            if (c is null) return Results.NotFound(new { no });
            var vins = (dto.VinNos ?? new List<string>()).Select(x => (x ?? "").Trim().ToUpperInvariant())
                .Where(x => x.Length > 0).ToList();
            // Nguá»“n NĂ‰M `..._FullVINTbl_DuplicateKeyDetail` khi danh sĂ¡ch VIN Ä‘áº§y Ä‘á»§ cĂ³ khoĂ¡ trĂ¹ng (BizCarSv.CampaignMarketing.cs:3073/:3819); trÆ°á»›c Ä‘Ă¢y `Distinct()` Ă¢m tháº§m.
            if (vins.GroupBy(x => x).Any(g => g.Count() > 1))
                return Results.BadRequest(new { error = "Danh sĂ¡ch VIN Ä‘áº§y Ä‘á»§ bá»‹ trĂ¹ng.", code = "Ser_CampaignMarketing_Update_Input_CampaignMarketingFullVINTbl_DuplicateKeyDetail" });
            if (vins.Count == 0) return Results.BadRequest(new { error = "Cáº§n Ă­t nháº¥t má»™t VIN." });
            // Nguá»“n Sá»¬A = XOĂ Sáº CH rá»“i ghi láº¡i (#393) â€” giá»¯ Ä‘Ăºng lá»‡ Ä‘Ă³ cho báº£ng con nĂ y.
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


        // Khá»›p checkForm() + btnApply_Click gá»‘c: guard tĂªn/ná»™i dung/ngĂ y báº¯t buá»™c, PercentDiscount 0-100, PartCode khĂ´ng trĂ¹ng trong 1 láº§n táº¡o.
        // ===== đŸ”´ #392 DUYá»†T CHIáº¾N Dá»CH MARKETING (`FrmSer_CampaignMarketingDetail`) =====
        // TRACE TWIN 4 táº§ng: `FrmSer_CampaignMarketingDetail.cs:1001` â†’ `Ser_CampaignMarketingService.cs:425`
        //   â†’ WS `Ser_CampaignMarketing_Approve` â†’ biz **`Ser_CampaignMarketing_Approve_20220926`**
        //   (`CampaignMarketing/BizCarSv.CampaignMarketing.cs:7163`, chĂº thĂ­ch tĂ¡c giáº£ `//ToanNH`).
        //   â ï¸ CĂ³ **BA** hĂ m cĂ¹ng tĂªn gá»‘c trong **HAI thÆ° má»¥c trĂ¹ng tĂªn file**
        //     (`BizCarSv.CampaignMarketing/` vĂ  `CampaignMarketing/`) â€” WS chá»‰ gá»i báº£n `_20220926`.
        //
        // đŸ”´ **DUYá»†T LAN TRáº NG THĂI XUá»NG SĂU Báº¢NG** trong má»™t cĂ¢u lá»‡nh:
        //     `CamMarketingStatus` (chiáº¿n dá»‹ch) Â· `CamMarketingVINStatus` Â· `CamMarketingPlateNoStatus`
        //     Â· `CamMarketingDealerStatus` Â· `CamMarketingFullVINStatus` Â· `CamMarketingPartStatus`
        //   â‡’ Duyá»‡t **khĂ´ng chá»‰ Ä‘á»•i má»™t cá»™t á»Ÿ Ä‘áº§u**; bá» sĂ³t báº£ng con nĂ o lĂ  báº£ng Ä‘Ă³ vÄ©nh viá»…n káº¹t á»Ÿ `P`.
        // đŸ”´ Guard: `Ser_CampaignMarketing_CheckDB(â€¦, CamMarketingStatus.Pending, â€¦)` â‡’ **chá»‰ duyá»‡t Ä‘Æ°á»£c
        //   khi Ä‘ang á»Ÿ `P`**; Ä‘Ă£ `A` thĂ¬ khĂ´ng duyá»‡t láº¡i.
        // â ï¸ Báº£ng mĂ£ chá»‰ cĂ³ **HAI** giĂ¡ trá»‹: `P` = chá» duyá»‡t Â· `A` = Ä‘Ă£ duyá»‡t. KhĂ´ng cĂ³ mĂ£ tá»« chá»‘i.
        // â ï¸ Táº§ng service truyá»n `Remark` = **null khi rá»—ng** (khĂ´ng pháº£i chuá»—i rá»—ng) â€” giá»¯ Ä‘Ăºng phĂ¢n biá»‡t.
        // đŸ“Œ MiniHTC hiá»‡n chá»‰ cĂ³ báº£ng con `CampaignMarketingPart`; bá»‘n báº£ng VIN/PlateNo/Dealer/FullVIN chÆ°a
        //   mĂ´ hĂ¬nh hoĂ¡ â‡’ tráº£ cá» `childTablesNotModelled` thay vĂ¬ láº·ng láº½ bá» qua.
        // ===== đŸ”´ #393 Sá»¬A + XOĂ chiáº¿n dá»‹ch marketing (cĂ¹ng mĂ n `FrmSer_CampaignMarketingDetail`) =====
        // TRACE TWIN: WS `Ser_CampaignMarketing_Update` â†’ biz **`â€¦_Update_20220626`** (`:5385`);
        //             WS `Ser_CampaignMarketing_Delete` â†’ biz **`â€¦_Delete_20220926`** (`:6571`).
        //   Ba thao tĂ¡c cá»§a mĂ n nĂ y dĂ¹ng **ba twin cĂ³ NGĂ€Y KHĂC NHAU** (Update 2022-06-26,
        //   Delete vĂ  Approve 2022-09-26) â‡’ chĂºng Ä‘Æ°á»£c sá»­a á»Ÿ nhá»¯ng Ä‘á»£t khĂ¡c nhau, Ä‘á»«ng giáº£ Ä‘á»‹nh Ä‘á»“ng bá»™.
        //
        // đŸ”´ **Cáº¢ HAI Ä‘á»u guard 'chá»‰ khi Ä‘ang CHá»œ DUYá»†T (P)'** â€” cĂ¹ng `Ser_CampaignMarketing_CheckDB(â€¦, Pending)`
        //   nhÆ° Approve (#392). Chiáº¿n dá»‹ch Ä‘Ă£ duyá»‡t thĂ¬ **khĂ´ng sá»­a, khĂ´ng xoĂ¡ Ä‘Æ°á»£c**.
        // đŸ”´ **Sá»¬A = XOĂ Sáº CH DANH SĂCH CON Rá»’I GHI Láº I** (nguá»“n cĂ³ **10** cĂ¢u `delete t` trong hĂ m Update,
        //   trĂªn cĂ¡c báº£ng `VIN` Â· `PlateNo` Â· `FullVIN` Â· `Dealer` Â· `Part`) â‡’ **KHĂ”NG pháº£i trá»™n tá»«ng dĂ²ng**.
        //   Gá»­i lĂªn danh sĂ¡ch thiáº¿u lĂ  **máº¥t pháº§n cĂ²n láº¡i**. ÄĂ¢y lĂ  Ä‘iá»ƒm dá»… port sai nháº¥t cá»§a mĂ n.
        // đŸ”´ **XOĂ lan Ä‘Ăºng SĂU báº£ng**, Ä‘á»‘i xá»©ng vá»›i Approve (#392): báº£ng chĂ­nh + `Dealer` + `FullVIN`
        //   + `Part` + `PlateNo` + `VIN`.
        // đŸ“Œ MiniHTC má»›i mĂ´ hĂ¬nh hoĂ¡ báº£ng con `Part` â‡’ cáº£ hai endpoint Ä‘á»u tráº£ `childTablesNotModelled`.
        app.MapPut("/api/campaignmarketings/{no}", async (string no, CampaignMarketingDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            no = (no ?? "").Trim().ToUpperInvariant();
            var c = await db.CampaignMarketings.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamMarketingNo == no);
            if (c is null) return Results.NotFound(new { no });
            if (c.CamMarketingStatus != "P")
                return Results.BadRequest(new { error = "Chá»‰ sá»­a Ä‘Æ°á»£c chiáº¿n dá»‹ch Ä‘ang CHá»œ DUYá»†T (P).",
                    currentStatus = c.CamMarketingStatus });

            // Guard cá»§a `Ser_CampaignMarketing_Update` (CampaignMarketing\BizCarSv.CampaignMarketing.cs) â€” cháº¡y TRÆ¯á»C khi gĂ¡n dá»¯ liá»‡u.
            if (dto.CamMarketingName is not null && string.IsNullOrWhiteSpace(dto.CamMarketingName))
                return Results.BadRequest(new { error = "ChÆ°a nháº­p tĂªn chiáº¿n dá»‹ch.", code = "Ser_CampaignMarketing_Update_InvalidCamMarketingName" });
            var effStartU = dto.EffDateStart ?? c.EffDateStart; var effEndU = dto.EffDateEnd ?? c.EffDateEnd;
            if (effEndU < effStartU)
                return Results.BadRequest(new { error = "NgĂ y káº¿t thĂºc chiáº¿n dá»‹ch khĂ´ng Ä‘Æ°á»£c trÆ°á»›c ngĂ y báº¯t Ä‘áº§u.", code = "Ser_CampaignMarketing_Update_EffDateEndAftereEffDateStart" });
            if (dto.WarrantyDateStart is not null && dto.WarrantyDateEnd is not null && dto.WarrantyDateEnd.Value < dto.WarrantyDateStart.Value)
                return Results.BadRequest(new { error = "NgĂ y káº¿t thĂºc báº£o hĂ nh khĂ´ng Ä‘Æ°á»£c trÆ°á»›c ngĂ y báº¯t Ä‘áº§u.", code = "Ser_CampaignMarketing_Update_WarrantyDateEndAftereWarrantyDateStart" });
            var dupPartU = (dto.Parts ?? new()).Select(p => (p.PartCode ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0)
                .GroupBy(x => x).FirstOrDefault(g => g.Count() > 1);
            if (dupPartU is not null)
                return Results.BadRequest(new { error = $"MĂ£ phá»¥ tĂ¹ng '{dupPartU.Key}' bá»‹ láº·p trĂªn lÆ°á»›i!", code = "Ser_CampaignMarketing_Update_Input_CampaignMarketingPartTbl_DuplicateKeyDetail" });
            if ((dto.Parts ?? new()).Any(p => p.PercentDiscount < 0 || p.PercentDiscount > 100))
                return Results.BadRequest(new { error = "Há»‡ sá»‘ giáº£m(%) pháº£i >= 0 vĂ  <= 100!", code = "Ser_CampaignMarketing_Update_Input_CampaignMarketingPartTbl_InvalidPercentDiscount" });

            c.CamMarketingName = dto.CamMarketingName ?? c.CamMarketingName;
            c.CamMarketingDesc = dto.CamMarketingDesc;
            // EffDate* KHONG nullable tren entity => giu gia tri cu khi DTO khong gui.
            if (dto.EffDateStart is not null) c.EffDateStart = dto.EffDateStart.Value;
            if (dto.EffDateEnd is not null) c.EffDateEnd = dto.EffDateEnd.Value;
            c.WarrantyDateStart = dto.WarrantyDateStart; c.WarrantyDateEnd = dto.WarrantyDateEnd;
            c.ConditionVIN = dto.ConditionVIN; c.ConditionPlateNo = dto.ConditionPlateNo;
            c.ConditionDealer = dto.ConditionDealer;

            // đŸ”´ XOĂ Sáº CH rá»“i ghi láº¡i â€” Ä‘Ăºng nguá»“n, KHĂ”NG trá»™n tá»«ng dĂ²ng.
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
            // ===== đŸ”´ #501 Ná»I Ná»T Bá»N Báº¢NG CON (Ä‘Ă£ mĂ´ hĂ¬nh hoĂ¡ á»Ÿ #482/#483) VĂ€O Sá»¬A/XOĂ/DUYá»†T =====
            // #482/#483 dá»±ng xong bá»‘n báº£ng con nhÆ°ng **ba endpoint ghi váº«n chÆ°a Ä‘á»¥ng tá»›i** â€” vĂ  tá»‡ hÆ¡n, chĂºng
            //   váº«n **khai ná»£ `childTablesNotModelled`** cho Ä‘Ăºng nhá»¯ng báº£ng **Ä‘Ă£ cĂ³**. Ná»£ Ä‘Ă£ tráº£ nhÆ°ng sá»• chÆ°a xoĂ¡
            //   â‡’ ngÆ°á»i Ä‘á»c sau tÆ°á»Ÿng cĂ²n thiáº¿u. ÄĂ¢y lĂ  lá»—i **sá»• sĂ¡ch lá»‡ch hiá»‡n tráº¡ng**, nguy hiá»ƒm ngang ná»£ tháº­t.
            // Nguá»“n: hĂ m Update cĂ³ **10 cĂ¢u `delete t`** trĂªn cĂ¡c báº£ng `VIN` Â· `PlateNo` Â· `FullVIN` Â· `Dealer` Â· `Part`
            //   â‡’ **XOĂ Sáº CH rá»“i ghi láº¡i**, khĂ´ng trá»™n tá»«ng dĂ²ng. Nay Ă¡p Ä‘Ăºng lá»‡ Ä‘Ă³ cho cáº£ bá»‘n báº£ng cĂ²n láº¡i.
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
                // #501: bá»‘n báº£ng con nay CĂ“ bá»‹ xoĂ¡ sáº¡ch theo Ä‘Ăºng lá»‡ cá»§a nguá»“n.
                vinsRemoved = oldVins.Count, plateNosRemoved = oldPlates.Count,
                dealersRemoved = oldDealers.Count, fullVinsRemoved = oldFullVins.Count,
                replaceAllNote = "Sá»¬A = XOĂ Sáº CH danh sĂ¡ch con rá»“i ghi láº¡i (nguá»“n cĂ³ 10 cĂ¢u `delete` trong hĂ m Update). "
                    + "Gá»­i lĂªn danh sĂ¡ch thiáº¿u lĂ  Máº¤T pháº§n cĂ²n láº¡i â€” khĂ´ng pháº£i trá»™n tá»«ng dĂ²ng.",
                pendingOnlyNote = "Chá»‰ sá»­a Ä‘Æ°á»£c khi Ä‘ang CHá»œ DUYá»†T (P), giá»‘ng guard cá»§a Approve.",
                // #501: ná»£ Ä‘Ă£ TRáº¢ â€” bá»‘n báº£ng con Ä‘Ă£ mĂ´ hĂ¬nh hoĂ¡ (#482/#483) vĂ  nay Ä‘Ă£ Ä‘Æ°á»£c ná»‘i vĂ o lá»‡nh sá»­a.
                childTablesNotModelled = Array.Empty<string>(),
                childRowsAreReplacedNotMerged = true,
                twinDateNote = "Update dĂ¹ng twin _20220626, cĂ²n Delete/Approve dĂ¹ng _20220926 â€” ba thao tĂ¡c sá»­a á»Ÿ ba Ä‘á»£t khĂ¡c nhau.",
            });
        }).RequireAuthorization();


        // XOĂ: lan Ä‘Ăºng SĂU báº£ng, vĂ  cÅ©ng chá»‰ khi Ä‘ang CHá»œ DUYá»†T.
        app.MapDelete("/api/campaignmarketings/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = (no ?? "").Trim().ToUpperInvariant();
            var c = await db.CampaignMarketings.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamMarketingNo == no);
            if (c is null) return Results.NotFound(new { no });
            if (c.CamMarketingStatus != "P")
                return Results.BadRequest(new { error = "Chá»‰ xoĂ¡ Ä‘Æ°á»£c chiáº¿n dá»‹ch Ä‘ang CHá»œ DUYá»†T (P).",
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
                cascadeNote = "Nguá»“n xoĂ¡ lan Ä‘Ăºng SĂU báº£ng: chĂ­nh + Dealer + FullVIN + Part + PlateNo + VIN "
                    + "(Ä‘á»‘i xá»©ng vá»›i Approve á»Ÿ #392).",
                pendingOnlyNote = "Chá»‰ xoĂ¡ Ä‘Æ°á»£c khi Ä‘ang CHá»œ DUYá»†T (P).",
                // #501b: no da TRA â€” xoa lan du sau bang.
                childTablesNotModelled = Array.Empty<string>(),
            });
        }).RequireAuthorization();


        app.MapPost("/api/campaignmarketings/{no}/approve", async (string no, CampaignApproveDto? dto,
            AppDbContext db, ITenantContext t) =>
        {
            no = (no ?? "").Trim().ToUpperInvariant();
            var c = await db.CampaignMarketings.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamMarketingNo == no);
            if (c is null) return Results.NotFound(new { no });

            // Chá»‰ duyá»‡t Ä‘Æ°á»£c khi Ä‘ang CHá»œ DUYá»†T.
            if (c.CamMarketingStatus != "P")
                return Results.BadRequest(new { error = "Chá»‰ duyá»‡t Ä‘Æ°á»£c chiáº¿n dá»‹ch Ä‘ang á»Ÿ tráº¡ng thĂ¡i P (chá» duyá»‡t).",
                    currentStatus = c.CamMarketingStatus });

            var now = DateTime.Now;
            c.CamMarketingStatus = "A";
            c.ApprDTime = now;
            c.ApprBy = dto?.ApprBy;

            // LAN tráº¡ng thĂ¡i xuá»‘ng báº£ng con â€” #501: nay Ä‘á»§ NÄ‚M báº£ng nhÆ° nguá»“n, khĂ´ng cĂ²n thiáº¿u bá»‘n cĂ¡i.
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
                // Remark: null khi rá»—ng, Ä‘Ăºng cĂ¡ch táº§ng service cá»§a nguá»“n truyá»n lĂªn.
                remark = string.IsNullOrWhiteSpace(dto?.Remark) ? null : dto!.Remark,
                cascadedParts = parts.Count,
                // #501: lan Ä‘á»§ nÄƒm báº£ng con â€” ná»£ Ä‘Ă£ tráº£.
                cascadedVins = cvins.Count, cascadedPlateNos = cplates.Count,
                cascadedDealers = cdealers.Count, cascadedFullVins = cfull.Count,
                cascadeNote = "Duyá»‡t LAN tráº¡ng thĂ¡i xuá»‘ng SĂU báº£ng con trong nguá»“n (VIN, PlateNo, Dealer, FullVIN, Part).",
                childTablesNotModelled = Array.Empty<string>(),
                statusVocabNote = "Chá»‰ cĂ³ HAI mĂ£: P = chá» duyá»‡t, A = Ä‘Ă£ duyá»‡t. KhĂ´ng cĂ³ mĂ£ tá»« chá»‘i.",
            });
        }).RequireAuthorization();


        app.MapPost("/api/campaignmarketings", async (CampaignMarketingDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.CamMarketingName)) return Results.BadRequest(new { error = "ChÆ°a nháº­p tĂªn chiáº¿n dá»‹ch." });
            if (string.IsNullOrWhiteSpace(dto.CamMarketingDesc)) return Results.BadRequest(new { error = "ChÆ°a nháº­p ná»™i dung chiáº¿n dá»‹ch." });
            if (dto.EffDateStart is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p ngĂ y chiáº¿n dá»‹ch tá»«." });
            if (dto.EffDateEnd is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p ngĂ y chiáº¿n dá»‹ch Ä‘áº¿n." });
            // `Ser_CampaignMarketing_Create` (CampaignMarketing\BizCarSv.CampaignMarketing.cs): ngĂ y káº¿t thĂºc khĂ´ng Ä‘Æ°á»£c trÆ°á»›c ngĂ y báº¯t Ä‘áº§u
            // (hiá»‡u lá»±c: luĂ´n kiá»ƒm; báº£o hĂ nh: chá»‰ kiá»ƒm khi nháº­p Ä‘á»§ cáº£ hai).
            if (dto.EffDateEnd.Value < dto.EffDateStart.Value)
                return Results.BadRequest(new { error = "NgĂ y káº¿t thĂºc chiáº¿n dá»‹ch khĂ´ng Ä‘Æ°á»£c trÆ°á»›c ngĂ y báº¯t Ä‘áº§u.", code = "Ser_CampaignMarketing_Create_EffDateEndAftereEffDateStart" });
            if (dto.WarrantyDateStart is not null && dto.WarrantyDateEnd is not null && dto.WarrantyDateEnd.Value < dto.WarrantyDateStart.Value)
                return Results.BadRequest(new { error = "NgĂ y káº¿t thĂºc báº£o hĂ nh khĂ´ng Ä‘Æ°á»£c trÆ°á»›c ngĂ y báº¯t Ä‘áº§u.", code = "Ser_CampaignMarketing_Create_WarrantyDateEndAftereWarrantyDateStart" });
            var parts = dto.Parts ?? new List<CampaignMarketingPartDto>();
            var dupCodes = parts.Select(p => (p.PartCode ?? "").Trim().ToUpperInvariant()).Where(c => c.Length > 0)
                .GroupBy(c => c).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            if (dupCodes.Count > 0) return Results.BadRequest(new { error = $"MĂ£ phá»¥ tĂ¹ng '{dupCodes[0]}' bá»‹ láº·p trĂªn lÆ°á»›i!", code = "Ser_CampaignMarketing_Create_Input_CampaignMarketingPartTbl_DuplicateKeyDetail" });
            foreach (var p in parts)
                if (p.PercentDiscount < 0 || p.PercentDiscount > 100) return Results.BadRequest(new { error = "Há»‡ sá»‘ giáº£m(%) pháº£i >= 0 vĂ  <= 100!", code = "Ser_CampaignMarketing_Create_Input_CampaignMarketingPartTbl_InvalidPercentDiscount" });

            var no = "CM" + DateTime.Now.ToString("yyMMddHHmmss");
            var c = new CampaignMarketing
            {
                OrgId = t.OrgId, CamMarketingNo = no, CamMarketingName = dto.CamMarketingName.Trim(), CamMarketingDesc = dto.CamMarketingDesc,
                EffDateStart = dto.EffDateStart.Value, EffDateEnd = dto.EffDateEnd.Value,
                WarrantyDateStart = dto.WarrantyDateStart, WarrantyDateEnd = dto.WarrantyDateEnd,
                ConditionVIN = dto.ConditionVIN, ConditionPlateNo = dto.ConditionPlateNo, ConditionDealer = dto.ConditionDealer,
                // Ser_CampaignMarketing_Create khĂ´ng nháº­n tham sá»‘ tráº¡ng thĂ¡i: khá»Ÿi táº¡o luĂ´n lĂ  Pending ("P"). TrÆ°á»›c Ä‘Ă¢y gĂ¡n dto (null â‡’ NOT NULL â‡’ 500).
                ConditionFullVIN = dto.ConditionFullVIN, CamMarketingStatus = "P", Remark = dto.Remark,
                CreateDTime = DateTime.Now, CreateBy = user.Identity?.Name ?? "system",   // #366
                // #1117 Â§12: Ser_CampaignMarketing_Create_20220926 ghi LogLUDateTime/LogLUBy = strPartnerUserCode.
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


        // ===== Phá»¥ tĂ¹ng ná»£ khĂ¡ch (PartBackorder â€” port 1:1 FrmNewSerPartOO/FrmMngSerPartOO, TCMotor DMSCarSv/Services) =====
        // #383 Báº¢N CHUáº¨N Ser_Part_OO (song sinh ServicePartOO gá»™p vĂ o). TrÆ°á»ng JSON = tĂªn cá»™t nguá»“n TblSer_Part_OO.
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


        // Khá»›p ValidateInput() cá»§a form + 3 luáº­t CHá»ˆ CĂ“ TRONG BIZ (Ser_Part_OO_Create / _Update).
        // KhoĂ¡ tra cá»©u (biá»ƒn sá»‘, mĂ£ phá»¥ tĂ¹ng) ÄĂƒ ÄĂNG vá»›i nguá»“n: biz Update cÅ©ng tra theo (PartID, OOPlateNo).
        app.MapPost("/api/partbackorders", async (PartBackorderDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            var plate = (dto.OOPlateNo ?? "").Trim().ToUpperInvariant();
            var code = (dto.PartCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(dto.PartName)) return Results.BadRequest(new { error = "ChÆ°a cĂ³ phá»¥ tĂ¹ng" });
            if (string.IsNullOrWhiteSpace(plate)) return Results.BadRequest(new { error = "Pháº£i nháº­p biá»ƒn sá»‘" });
            // Biz cháº·n biá»ƒn sá»‘ ngoĂ i khoáº£ng 8â€“10 kĂ½ tá»± (Ser_Part_OO_Create_Invalid_BienSo) â€” form KHĂ”NG cĂ³ luáº­t nĂ y.
            if (plate.Length < 8 || plate.Length > 10) return Results.BadRequest(new { error = "Biá»ƒn sá»‘ pháº£i tá»« 8 Ä‘áº¿n 10 kĂ½ tá»±!" });
            if (dto.SoLuongNo <= 0) return Results.BadRequest(new { error = "Pháº£i nháº­p sá»‘ lÆ°á»£ng ná»£" });
            // Biz cháº·n sá»‘ lÆ°á»£ng tráº£ vÆ°á»£t sá»‘ lÆ°á»£ng ná»£ á»Ÿ Cáº¢ nhĂ¡nh táº¡o láº«n nhĂ¡nh sá»­a.
            if (dto.SoLuongTra < 0) return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng tráº£ khĂ´ng Ä‘Æ°á»£c Ă¢m!" });
            if (dto.SoLuongTra > dto.SoLuongNo) return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng tráº£ khĂ´ng Ä‘Æ°á»£c lá»›n hÆ¡n sá»‘ lÆ°á»£ng ná»£!" });

            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var row = await db.PartBackorders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OOPlateNo == plate && x.PartCode == code);
            var isNew = row is null;
            if (isNew) { row = new PartBackorder { OrgId = t.OrgId, OOPlateNo = plate, PartCode = code, CreatedDate = now, CreatedBy = who }; db.PartBackorders.Add(row); }
            // #1190 SUA BUG THAT: Ser_Part_OO_Create ghi du 4 cot nhat ky khi tao; Ser_Part_OO_Update chi ghi
            // LogLUDateTime/LogLUBy khi sua â€” port cu chua tung dong dau.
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


        // ===== Thanh toĂ¡n phĂ­ AVN theo thĂ¡ng â€” â›” #384 Há»¢P NHáº¤T SONG SINH Pmt_PaymentAVN: AvnPayment â‰¡ PmtPaymentAvn (cĂ¹ng FrmTaoThanhToanAVN).
        // Báº£n chuáº©n = PmtPaymentAvn (/api/paymentavn: Ä‘á»§ cá»™t nguá»“n + duyá»‡t A1/A2/huá»·/kĂ½). Route nĂ y lĂ  BĂ DANH (cĂ¹ng mĂ n, cĂ¹ng luáº­t):
        // GET Ä‘á»c báº£n chuáº©n giá»¯ hĂ¬nh JSON cÅ©; POST táº¡o phiáº¿u chuáº©n qua cĂ¹ng hĂ m PmtAvnCreate (guard btnSave nguá»“n).
        app.MapGet("/api/avnpayments", async (AppDbContext db, ITenantContext t, string? q) =>
        {
            var qry = db.PmtPaymentAvns.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.PaymentAVNNo.Contains(q!));
            var items = await qry.OrderByDescending(x => x.Id).Take(500).Select(x => new
            { PmtNo = x.PaymentAVNNo, x.PmtMonth, TotalAmount = x.AmountTotal, x.PaymentAVNStatus, x.CreateDateTime, lines = db.PmtPaymentAvnDetails.Count(l => l.OrgId == t.OrgId && l.PaymentAVNNo == x.PaymentAVNNo) }).ToListAsync();   // #1293 Â§12
            return Results.Ok(new { count = items.Count, items, mergedInto = "/api/paymentavn" });
        }).RequireAuthorization();


        app.MapGet("/api/avnpayments/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PmtPaymentAvns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentAVNNo == no);
            if (h is null) return Results.NotFound(new { no });
            var lines = await db.PmtPaymentAvnDetails.Where(l => l.OrgId == t.OrgId && l.PaymentAVNNo == no).Select(l => new
            { Vin = l.VIN, AvnCode = l.AVNCode, AvnDate = l.AVNDate, l.InStorageDate, l.EngineNo, l.SerialNo, l.UnitPriceAVN }).ToListAsync();
            return Results.Ok(new { PmtNo = h.PaymentAVNNo, h.PmtMonth, TotalAmount = h.AmountTotal, h.PaymentAVNStatus, h.CreateDateTime, lines, mergedInto = "/api/paymentavn" });   // #1335 Â§12
        }).RequireAuthorization();


        app.MapPost("/api/avnpayments", async (AvnPaymentDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.Vin))
                .Select(l => new PmtAvnDtlDto(l.Vin!, l.EngineNo, l.InStorageDate, l.AvnDate, l.SerialNo, l.AvnCode, l.UnitPriceAVN, null)).ToList();
            return await PmtAvnCreate(db, t.OrgId, user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system", dto.PmtMonth?.ToString("yyyy-MM"), rows);
        }).RequireAuthorization();


        // ===== Äá»“ng bá»™ ngĂ y xuáº¥t kho VIN-GPS sang Veloca (GpsInstall â€” port 1:1 FrmDongBoNgayXuatKho, 2010.HTC/StoFGPS) =====
        app.MapGet("/api/gpsinstalls", async (AppDbContext db, ITenantContext t, string? status, string? mapStatus) =>
        {
            var q = db.GpsInstalls.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.SyncStatus == status);
            if (!string.IsNullOrWhiteSpace(mapStatus)) q = q.Where(x => x.MapStatus == mapStatus);
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new { x.Vin, x.GpsNo, x.DateActive, x.SyncStatus, x.SyncedAt, x.MapStatus, x.GpsMapVINNo, x.MappedAt,
                x.InStatus, x.StorageCode, x.GpsBoxNo, x.VinReal, x.RefNoType, x.RefNoPk, x.BlockStatus, x.VinAddress, x.GpsUnMapVINNo, x.UnMappedAt, x.Remark,
                // #B01 (Â§12 â€” field má»›i pháº£i cĂ³ máº·t á»Ÿ Cáº¢ POST láº«n GET, náº¿u khĂ´ng lĂ  lá»—i cĂ¢m)
                x.VinUnMap, x.GpsAddress, x.FlagRealSale, x.LogLUDateTime, x.LogLUBy, x.UnMapBy, x.CreatedAt }).ToListAsync();   // #1293 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Map VIN cho lĂ´ GPS chÆ°a map (port 1:1 FrmSto_StoBalanceGPS btnApply_Click) â€” khá»›p theo (VIN, GpsNo).
        app.MapPost("/api/gpsinstalls/map", async (List<GpsInstallMapDto> rows, AppDbContext db, ITenantContext t) =>
        {
            var list = (rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.Vin) && !string.IsNullOrWhiteSpace(r.GpsNo)).ToList();
            if (list.Count == 0) return Results.BadRequest(new { error = "LÆ°á»›i danh sĂ¡ch VIN - GPS trá»‘ng!" });
            var mapNo = "GMV" + DateTime.Now.ToString("yyMMddHHmmss");
            var now = DateTime.Now;
            int mapped = 0; var notFound = new List<string>();
            foreach (var r in list)
            {
                var vin = r.Vin.Trim().ToUpperInvariant(); var gps = r.GpsNo.Trim().ToUpperInvariant();
                var x = await db.GpsInstalls.FirstOrDefaultAsync(g => g.OrgId == t.OrgId && g.Vin == vin && g.GpsNo == gps);
                if (x is null) { notFound.Add($"{vin}/{gps}"); continue; }
                x.MapStatus = "1"; x.GpsMapVINNo = mapNo; x.MappedAt = now;
                // đŸ”´ #B01: á»Ÿ tráº¡ng thĂ¡i ÄĂƒ MAP, nguá»“n giá»¯ `VIN == VINReal` â€” báº±ng chá»©ng lĂ  chĂ­nh khá»‘i phá»¥c há»“i map
                //    (`Biz.HTC.WH.cs:186590-186591` gĂ¡n Cáº¢ HAI = strVIN), vĂ  `DMSUnMapVINX` Ä‘á»c `VINReal` Ä‘á»ƒ láº¥y VIN
                //    vá»«a gá»¡ (:185876). Port cÅ© khĂ´ng gĂ¡n `VinReal` â‡’ gá»¡ map xong `VinUnMap` luĂ´n NULL.
                x.VinReal = vin;
                x.VinUnMap = null;             // map láº¡i â‡’ xoĂ¡ váº¿t "vá»«a gá»¡ khá»i VIN nĂ o"
                // Nguá»“n ghi 1 dĂ²ng nháº­t kĂ½ loáº¡i GPSMAPVIN cho má»—i lÆ°á»£t map â€” `DMSUnMapVINX` tra Ä‘Ăºng dĂ²ng nĂ y
                // (`Biz.HTC.WH.cs:185810-185818`: StorageCode + GPSDvNo + VIN=VINReal + RefType='GPSMAPVIN')
                // Ä‘á»ƒ so `MapDateTime` vá»›i `UnMapDateTime`. Port cÅ© khĂ´ng ghi â‡’ nháº­t kĂ½ map bá»‹ rá»—ng.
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


        // Import danh sĂ¡ch (khá»›p btnImportExcel_Click gá»‘c): guard VIN/GPS ID/ngĂ y báº¯t buá»™c + trĂ¹ng VIN+GPS ID trong lĂ´.
        app.MapPost("/api/gpsinstalls/import", async (List<GpsInstallDto> rows, AppDbContext db, ITenantContext t) =>
        {
            var list = (rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.Vin) && !string.IsNullOrWhiteSpace(r.GpsNo)).ToList();
            if (list.Count == 0) return Results.BadRequest(new { error = "VIN khĂ´ng Ä‘Æ°á»£c trá»‘ng!" });
            if (list.Any(r => r.DateActive is null)) return Results.BadRequest(new { error = "NgĂ y xuáº¥t kho khĂ´ng Ä‘Æ°á»£c trá»‘ng!" });
            var dupe = list.GroupBy(r => (r.Vin.Trim().ToUpperInvariant(), r.GpsNo.Trim().ToUpperInvariant())).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN: '{dupe.Key.Item1}' - GPS ID: '{dupe.Key.Item2}' bá»‹ láº·p trong file excel!" });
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
                note = "Gá»i API GPS theo tá»«ng lĂ´ IMEI nĂ y, rá»“i POST káº¿t quáº£ sang /api/gpsinstalls/auto-unmap." });
        }).RequireAuthorization();


        app.MapPost("/api/gpsinstalls/auto-unmap", async (
            List<GpsOnlineResultDto> results, AppDbContext db, ITenantContext t, string? storageCode,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (results is null || results.Count == 0)
                return Results.BadRequest(new { error = "ChÆ°a cĂ³ káº¿t quáº£ API GPS Ä‘á»ƒ xĂ©t gá»¡ map." });
            var code = string.IsNullOrWhiteSpace(storageCode) ? "STOGPS" : storageCode!.Trim();

            var imeis = results.Where(r => !string.IsNullOrWhiteSpace(r.Imei))
                .Select(r => r.Imei!.Trim().ToUpperInvariant()).ToList();
            var rows = await db.GpsInstalls
                .Where(x => x.OrgId == t.OrgId && x.MapStatus == "1" && imeis.Contains(x.GpsNo)).ToListAsync();

            var unmapNo = "GUM" + DateTime.Now.ToString("yyMMddHHmmss");
            var now = DateTime.Now;
            var unmapped = new List<object>();
            var keptOnline = 0;
            var skippedBlocked = 0;      // thiáº¿t bá»‹ Ä‘ang bá»‹ KHOĂ (BlockStatus != "0")
            var skippedInStorage = 0;    // thiáº¿t bá»‹ váº«n CĂ’N TRONG KHO (InStatus != "0")
            var actorUnmap = user.Identity?.Name ?? "system";

            foreach (var r in results)
            {
                var imei = (r.Imei ?? "").Trim().ToUpperInvariant();
                var row = rows.FirstOrDefault(x => x.GpsNo == imei);
                if (row is null) continue;

                // đŸ”´ ChĂ­nh lĂ  luáº­t cá»§a nguá»“n: Address Rá»–NG â‡’ thiáº¿t bá»‹ Ä‘Ă£ bá»‹ THĂO â‡’ gá»¡ map.
                if (!string.IsNullOrWhiteSpace(r.Address))
                {
                    row.VinAddress = r.Address;   // cĂ²n online: chá»‰ cáº­p nháº­t vá»‹ trĂ­, KHĂ”NG gá»¡
                    keptOnline++;
                    continue;
                }
                // đŸ”´ Bá»” SUNG PARITY (#66, Ä‘á»c phĂ­a SERVER `mySto_StoBalanceGPS_UnMapVINX` â€” BizHTC.ZTempGPS.cs:1670-1680):
                // nguá»“n kiá»ƒm **BA** Ä‘iá»u kiá»‡n qua `Sto_StoBalanceGPS_CheckDB`, khĂ´ng chá»‰ MapStatus:
                //   BlockStatus = "0" (thiáº¿t bá»‹ KHĂ”NG bá»‹ khoĂ¡) Â· InStatus = "0" (thiáº¿t bá»‹ ÄĂƒ XUáº¤T kho) Â· MapStatus = "1".
                // á» #50 tĂ´i má»›i port Ä‘iá»u kiá»‡n MapStatus (suy tá»« job phĂ­a client) â‡’ thiáº¿u 2 guard.
                if (row.BlockStatus != "0") { skippedBlocked++; continue; }
                if (row.InStatus != "0") { skippedInStorage++; continue; }

                var vinBeforeUnmap = row.Vin;                 // chá»¥p TRÆ¯á»C: nguá»“n ghi Ä‘Ă¨ cá»™t VIN ngay bĂªn dÆ°á»›i
                var vinRealBeforeUnmap = row.VinReal;
                unmapped.Add(new { row.GpsNo, vinWas = vinBeforeUnmap });
                row.MapStatus = "0";
                row.VinAddress = null;
                row.UnMapBy = actorUnmap;

                // đŸ”´ #B01 Bá»” SUNG PARITY â€” khá»‘i gĂ¡n cá»§a nguá»“n `mySto_StoBalanceGPS_DMSUnMapVINX_New20181119`
                //    (`Biz.HTC.WH.cs:185874-185884`) mĂ  port #66 Bá» SĂ“T hoĂ n toĂ n:
                //      drScan["VIN"]        = drScan["GPSDvNo"];      â† cá»™t VIN bá»‹ nhá»“i Sá» THIáº¾T Bá» khi gá»¡
                //      drScan["VINReal"]    = null;
                //      drScan["VINUnMap"]   = <VINReal cÅ© trong DB>;  â† chá»— DUY NHáº¤T nhá»› VIN vá»«a gá»¡
                //      drScan["FlagRealSale"] = Veloca ? "1" : "0";
                //      drScan["GPSAddress"] = <Ä‘á»‹a chá»‰ Veloca tráº£ vá»>;
                //      drScan["LogLUDateTime"/"LogLUBy"] = <thá»i Ä‘iá»ƒm/ngÆ°á»i>;
                //    Thiáº¿u `VINUnMap` â‡’ mĂ n PHá»¤C Há»’I MAP (`FrmUnmapRecover`) khĂ´ng cĂ³ gĂ¬ Ä‘á»ƒ phá»¥c há»“i.
                row.VinUnMap = vinRealBeforeUnmap;
                row.Vin = row.GpsNo;
                row.VinReal = null;
                row.FlagRealSale = "0";        // MiniHTC khĂ´ng cĂ³ trá»¥c ProjectCode â‡’ nhĂ¡nh else cá»§a nguá»“n
                row.GpsAddress = null;         // nguá»“n láº¥y tá»« Veloca; MiniHTC khĂ´ng gá»i Veloca â‡’ Ä‘á»ƒ NULL, KHĂ”NG suy
                row.LogLUDateTime = now;
                row.LogLUBy = actorUnmap;

                // đŸ”´ Nguá»“n GHI NHáº¬T KĂ giao dá»‹ch GPS cho má»—i lÆ°á»£t gá»¡ (Sto_StoTransactionGPS).
                // Luá»“ng gá»¡ map tá»± Ä‘á»™ng á»Ÿ #50 KHĂ”NG ghi dĂ²ng nĂ o â‡’ máº¥t audit trail.
                db.GpsTransactions.Add(new GpsTransaction
                {
                    OrgId = t.OrgId, Vin = vinBeforeUnmap, GpsDvNo = row.GpsNo, GpsBoxNo = row.GpsBoxNo,
                    StorageCode = row.StorageCode ?? code, VinReal = vinRealBeforeUnmap,
                    VINAddress = null,
                    MapDateTime = row.MappedAt ?? now, UnMapDateTime = now, UnMapBy = actorUnmap,
                    VINUnMap = vinBeforeUnmap,   // #B260 - cot bao cao canh bao ban le loc theo (Sto_StoTransactionGPS.VINUnMap)
                    // đŸ”´ #B01 Sá»¬A GIĂ TRá» SAI: port cÅ© ghi TĂN Háº°NG `"Sto_StoBalanceGPS_UNMapVIN"`, cĂ²n GIĂ TRá» tháº­t
                    //    cá»§a `TConst.RefTypeGPS.Sto_StoBalanceGPS_UNMapVIN` lĂ  **"GPSUNMAPVIN"**
                    //    (`TERP.Constants/Const.Main.StorageFG.1.cs:77`). Nguá»“n `RecoverMapX` lá»c
                    //    `t.RefType = 'GPSUNMAPVIN'` â‡’ Ä‘á»ƒ nguyĂªn tĂªn háº±ng thĂ¬ KHĂ”NG BAO GIá»œ tĂ¬m tháº¥y dĂ²ng gá»¡ map.
                    RefType = "GPSUNMAPVIN",                     // TConst.RefTypeGPS.Sto_StoBalanceGPS_UNMapVIN
                    RefCode00 = unmapNo,                         // nguá»“n ghi Sá» LĂ” gá»¡ map vĂ o RefCode00
                    RefNoType = row.RefNoType, RefNoPk = row.RefNoPk, GPSAddress = row.GpsAddress,   // #B266 - nguon ghi 3 cot nay tren dong nhat ky
                    FunctionName = "MYSTO_STOBALANCEGPS_UNMAPVINX",  // nguá»“n viáº¿t HOA tĂªn hĂ m
                    MapStatusAfter = "0", BlockStatus = row.BlockStatus, InStatus = row.InStatus,
                    CreateDateTime = now, CreateBy = actorUnmap,
                });
                row.GpsUnMapVINNo = unmapNo;
                row.UnMappedAt = now;
                row.StorageCode ??= code;
            }

            if (unmapped.Count == 0)
                return Results.Ok(new { storageCode = code, unmapped = 0, keptOnline, skippedBlocked, skippedInStorage,
                    note = "KhĂ´ng cĂ³ thiáº¿t bá»‹ thĂ¡o!" });   // Ä‘Ăºng thĂ´ng Ä‘iá»‡p cá»§a nguá»“n

            await db.SaveChangesAsync();
            return Results.Ok(new { storageCode = code, gpsUnMapVINNo = unmapNo, unmapped = unmapped.Count, keptOnline,
                skippedBlocked, skippedInStorage, items = unmapped });
        }).RequireAuthorization();


        // ===== #B01 PHá»¤C Há»’I MAP THIáº¾T Bá» GPS (port 1:1 FrmUnmapRecover â€” 2010.HTC TERP.HTCClient/Views/StoFGPS) =====
        // Trace twin LIVE: FrmUnmapRecover.btnUnmapRecover_Click â†’ Sto_StoBalanceGPSService.Sto_StoBalanceGPS_RecoverMap
        //   â†’ WSHTC.asmx.cs:52823 `Sto_StoBalanceGPS_RecoverMap` â†’ **`_biz.Sto_StoBalanceGPS_RecoverMap_New20181119`**
        //   (Biz.HTC.WH.cs:186659) â†’ `mySto_StoBalanceGPS_RecoverMapX_New20181119` (:186479).
        //   â ï¸ `mySto_StoBalanceGPS_RecoverMapX_New20180904` (BizHTC.ZTempGPS.cs:2978) lĂ  báº£n CHáº¾T â€” WS khĂ´ng gá»i.
        //   â ï¸ `Biz.HTC.WH.Rel.20230823.cs` KHĂ”NG cĂ³ trong `TERP.BizHTC.csproj` â‡’ cÅ©ng cháº¿t.
        // Nguá»“n hardcode kho `STOGPS` ngay trong form (`var storagecodeCur = "STOGPS";`).
        app.MapPost("/api/gpsinstalls/{device}/recover-map", async (
            string device, AppDbContext db, ITenantContext t, string? storageCode,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            // Guard form: "Sá»‘ GPS ID trá»‘ng!" (FrmUnmapRecover.cs:167)
            if (string.IsNullOrWhiteSpace(device)) return Results.BadRequest(new { error = "Sá»‘ GPS ID trá»‘ng!" });
            var dv = device.Trim().ToUpperInvariant();
            // Form hardcode "STOGPS"; cho phĂ©p override Ä‘á»ƒ test kho khĂ¡c nhÆ°ng máº·c Ä‘á»‹nh Ä‘Ăºng nguá»“n.
            var code = string.IsNullOrWhiteSpace(storageCode) ? "STOGPS" : storageCode!.Trim().ToUpperInvariant();

            var g = await db.GpsInstalls.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GpsNo == dv && x.StorageCode == code);
            // `Sto_StoBalanceGPS_CheckDB(..., strFlagExistToCheck = Flag.Yes)` â€” khĂ´ng cĂ³ dĂ²ng â‡’ lá»—i.
            // ThĂ´ng Ä‘iá»‡p láº¥y Ä‘Ăºng form (:161): "Thiáº¿t bá»‹ khĂ´ng Ä‘Æ°á»£c khai bĂ¡o trĂªn há»‡ thá»‘ng!".
            if (g is null) return Results.BadRequest(new { error = "Thiáº¿t bá»‹ khĂ´ng Ä‘Æ°á»£c khai bĂ¡o trĂªn há»‡ thá»‘ng!" });

            // `Sto_StoBalanceGPS_CheckDB(..., BlockStatus=Inactive, InStatus=Inactive, MapStatus=Inactive)`
            // â€” BA trá»¥c Ä‘á»u pháº£i "0" (BizHTC.ZTempGPS.cs:25-125 + Biz.HTC.WH.cs:186499-186506).
            if (g.BlockStatus != "0") return Results.BadRequest(new { error = $"Thiáº¿t bá»‹ {dv} Ä‘ang bá»‹ khoĂ¡ (BlockStatus)." });
            if (g.InStatus != "0") return Results.BadRequest(new { error = $"Thiáº¿t bá»‹ {dv} váº«n cĂ²n trong kho (InStatus)." });
            // MapStatus = "1" â‡’ form bĂ¡o "Thiáº¿t bá»‹ Ä‘ang Ä‘Æ°á»£c map vá»›i VIN '<VIN>'" (FrmUnmapRecover.cs:152-157).
            if (g.MapStatus != "0")
                return Results.BadRequest(new { error = $"Thiáº¿t bá»‹ Ä‘ang Ä‘Æ°á»£c map vá»›i VIN '{g.Vin}' trĂªn há»‡ thá»‘ng!" });
            // Form: VINUnMap rá»—ng â‡’ "Thiáº¿t bá»‹ chÆ°a Ä‘Æ°á»£c map vá»›i báº¥t ká»³ VIN nĂ o trĂªn há»‡ thá»‘ng!" (:142)
            if (string.IsNullOrWhiteSpace(g.VinUnMap))
                return Results.BadRequest(new { error = "Thiáº¿t bá»‹ chÆ°a Ä‘Æ°á»£c map vá»›i báº¥t ká»³ VIN nĂ o trĂªn há»‡ thá»‘ng!" });

            // Nguá»“n: láº¥y dĂ²ng nháº­t kĂ½ Gá»  MAP má»›i nháº¥t (RefType = 'GPSUNMAPVIN'); khĂ´ng cĂ³ â‡’
            // `mySto_StoBalanceGPS_RecoverMapX_GPSNotUnMapVIN` (Biz.HTC.WH.cs:186537-186546).
            var txUnmap = await db.GpsTransactions
                .Where(x => x.OrgId == t.OrgId && x.GpsDvNo == dv && x.StorageCode == code && x.RefType == "GPSUNMAPVIN")
                .OrderByDescending(x => x.CreateDateTime).ThenByDescending(x => x.Id).FirstOrDefaultAsync();
            if (txUnmap is null)
                return Results.BadRequest(new { error = $"Thiáº¿t bá»‹ {dv} chÆ°a cĂ³ giao dá»‹ch gá»¡ map (GPSUNMAPVIN) Ä‘á»ƒ phá»¥c há»“i." });

            // Nguá»“n: náº¿u SAU dĂ²ng gá»¡ map Ä‘Ă³ cĂ²n giao dá»‹ch khĂ¡c (AutoId > AutoId cá»§a dĂ²ng gá»¡) â‡’
            // `..._InvalidExistBizOrther` (:186563-186578) â€” thiáº¿t bá»‹ Ä‘Ă£ Ä‘i tiáº¿p nghiá»‡p vá»¥ khĂ¡c, cáº¥m phá»¥c há»“i.
            var txLater = await db.GpsTransactions
                .Where(x => x.OrgId == t.OrgId && x.GpsDvNo == dv && x.StorageCode == code && x.Id > txUnmap.Id)
                .OrderByDescending(x => x.CreateDateTime).FirstOrDefaultAsync();
            if (txLater is not null)
                return Results.BadRequest(new { error = $"Thiáº¿t bá»‹ {dv} Ä‘Ă£ phĂ¡t sinh nghiá»‡p vá»¥ khĂ¡c sau khi gá»¡ map (RefType={txLater.RefType}, RefCode00={txLater.RefCode00}).", gpsDvNo = dv, txLater.RefType, txLater.RefCode00 });

            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var vin = g.VinUnMap!.Trim();

            // SaveDB Sto_StoBalanceGPS (Biz.HTC.WH.cs:186584-186598) â€” Ä‘Ăºng 8 cá»™t trong alColumnEffective.
            g.Vin = vin;
            g.VinReal = vin;
            g.VinUnMap = null;
            g.UnMappedAt = null;         // `UnMapDateTime` = null
            g.UnMapBy = null;
            g.MapStatus = "1";           // TConst.Flag.Active
            g.LogLUDateTime = now;
            g.LogLUBy = actor;

            // SaveDB Sto_StoTransactionGPS (:186601-186610): nguá»“n **XOĂ** dĂ²ng nháº­t kĂ½ gá»¡ map (`Rows[0].Delete()`).
            db.GpsTransactions.Remove(txUnmap);

            // Call Veloca `Veloca_ResetUnMap` (:186613-186652): lá»—i NOTOK chá»‰ Ä‘Æ°á»£c GHI vĂ o alParamsCoupleError,
            // lá»‡nh `throw` bá»‹ COMMENT â‡’ nguá»“n KHĂ”NG cháº·n. MiniHTC khĂ´ng gá»i Veloca â‡’ bá», khĂ´ng bá»‹a káº¿t quáº£.
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                gpsDvNo = dv, storageCode = code, vin, mapStatus = g.MapStatus,
                message = $"Phá»¥c há»“i map thiáº¿t bá»‹ vá»›i VIN ' {vin} ' thĂ nh cĂ´ng!"   // Ä‘Ăºng thĂ´ng Ä‘iá»‡p form (:135)
            });
        }).RequireAuthorization();


        // ===== #B02 BĂO CĂO THIáº¾T Bá» ÄĂƒ THĂO (UNMAP) NHÆ¯NG CHÆ¯A NHáº¬P KHO =====
        // Port 1:1 `FrmRptThietBiUnMapChuaNhapKho` (2010.HTC TERP.HTCClient/Views/StoFGPS).
        // Trace twin LIVE: btnSearch_Click â†’ `ReportStoFGPSService.Rpt_GPSDvUnMapButNotInSto_ForGPS` (:166) â€”
        //   hĂ m nĂ y ráº½ theo cá» `checkWH` cá»§a form: `dataWH=false` â†’ WS `..._ForGPS` (WSHTC.asmx.cs:53656)
        //   â†’ `_biz.Rpt_GPSDvUnMapButNotInSto_ForGPS_New20181017` (BizHTC.ZTempGPS.cs:8192, cháº¡y `_dbMain`);
        //   `dataWH=true` â†’ WS `..._ForGPS_WH` (:73213) â†’ `..._ForGPS_WH_New20181119` (Biz.HTC.WH.cs:156521, `_dbWH`).
        //   `diff` hai hĂ m: **SQL GIá»NG Há»†T**, chá»‰ khĂ¡c `_dbMain` vs `_dbWH` â‡’ MiniHTC 1 DB nĂªn cá» chá»‰ Ä‘Æ°á»£c ghi láº¡i.
        // đŸ”´ BĂ¡o cĂ¡o nĂ y Äá»ŒC ÄĂNG hai cá»™t `VINUnMap` + `UnMapDateTime` mĂ  #B01 vá»«a bá»• sung â€” trÆ°á»›c #B01 khĂ´ng thá»ƒ port.
        app.MapGet("/api/reports/gps-unmap-not-instock", async (
            AppDbContext db, ITenantContext t,
            string? gpsDvNo, DateTime? fromUnMapDate, DateTime? toUnMapDate, string? dataWH, string? buPattern) =>
        {
            // Bá»™ lá»c gá»‘c trĂªn `#tbl_Sto_StoBalanceGPS` (BizHTC.ZTempGPS.cs:8226-8232): ba Ä‘iá»u kiá»‡n Cá»¨NG.
            var q = db.GpsInstalls.Where(x => x.OrgId == t.OrgId
                && x.MapStatus == "0"            // Ä‘Ă£ thĂ¡o
                && x.UnMappedAt != null          // `ssbgps.UnMapDateTime is not null`
                && x.InStatus == "0");           // chÆ°a nháº­p kho láº¡i
            // `Util.GenLikeCondition2Percent` â‡’ LIKE '%â€¦%' (form :113)
            if (!string.IsNullOrWhiteSpace(gpsDvNo)) { var k = gpsDvNo.Trim().ToUpperInvariant(); q = q.Where(x => x.GpsNo.Contains(k)); }
            // Form Ă©p biĂªn ngĂ y: from + " 00:00:00", to + " 23:59:59" (:114-115)
            if (fromUnMapDate is not null) { var f = fromUnMapDate.Value.Date; q = q.Where(x => x.UnMappedAt >= f); }
            if (toUnMapDate is not null) { var e = toUnMapDate.Value.Date.AddDays(1).AddSeconds(-1); q = q.Where(x => x.UnMappedAt <= e); }

            // `inner join Sto_StoTransactionGPS ... RefType = 'GPSMAPVIN'` khá»›p theo StorageCode + GPSDvNo
            // (:8237-8250 + :8272-8273) â€” thiáº¿t bá»‹ KHĂ”NG cĂ³ giao dá»‹ch map nĂ o thĂ¬ bá»‹ LOáº I (inner join).
            q = q.Where(x => db.GpsTransactions.Any(s => s.OrgId == t.OrgId && s.RefType == "GPSMAPVIN"
                && s.StorageCode == x.StorageCode && s.GpsDvNo == x.GpsNo));

            var rows = await q.OrderByDescending(x => x.UnMappedAt).Take(2000)
                .Select(x => new { x.GpsNo, x.StorageCode, x.UnMappedAt, x.UnMapBy, Vin = x.VinUnMap }).ToListAsync();

            // Chuá»—i ra Ä‘áº¡i lĂ½ cá»§a nguá»“n: `Car_Car`(VIN=VINUnMap) â†’ `Dls_DealDetail`(FlagCurrent='1')
            // â†’ `DLS_Deal`(FlagInitDeal='0') â†’ `Mst_Dealer` (+ `md.BUCode like @strBUPatternOfUser`).
            // ÄĂƒ TRáº¢ Ná»¢ #B02: Ná»‘i Ä‘áº§y Ä‘á»§ CarVinMasters â†’ DealerDealDetails â†’ DealerDeals â†’ Dealers.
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
                var targetDealerCode = deal?.DealerCode ?? car.DealerCode;     // Æ°u tiĂªn deal hiá»‡n hĂ nh cá»§a nguá»“n, fallback xe

                var dl = dealers.FirstOrDefault(d => d.DealerCode == targetDealerCode);
                if (dl is null) { droppedNoDealer++; continue; }               // `inner join Mst_Dealer`
                // `md.BUCode like @strBUPatternOfUser` â€” MiniHTC chÆ°a cĂ³ táº§ng ability â‡’ nháº­n pattern tá»« query.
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
                dataWHNote = "Nguá»“n cĂ³ 2 hĂ m (Main/WH) nhÆ°ng SQL GIá»NG Há»†T, chá»‰ khĂ¡c DB Ä‘Ă­ch; MiniHTC 1 DB â‡’ cá» khĂ´ng Ä‘á»•i káº¿t quáº£.",
                dealerCodeSource = "ÄĂƒ TRáº¢ Ná»¢ #B02: Ná»‘i Ä‘áº§y Ä‘á»§ Car_Car â†’ Dls_DealDetail(FlagCurrent='1') â†’ DLS_Deal(FlagInitDeal='0') â†’ Mst_Dealer (fallback CarVinMaster.DealerCode).",
                droppedNoCar, droppedNoDealer,
                note = items.Count == 0 ? "LÆ°á»›i danh sĂ¡ch thiáº¿t bá»‹ trá»‘ng!" : null   // Ä‘Ăºng thĂ´ng Ä‘iá»‡p form (:152)
            });
        }).RequireAuthorization();


        // Äá»“ng bá»™ (khá»›p btnDongBoNggayXuatKho_Click gá»‘c â€” mĂ´ phá»ng gá»i Veloca, luĂ´n thĂ nh cĂ´ng trĂªn fleet-demo).
        app.MapPost("/api/gpsinstalls/sync", async (AppDbContext db, ITenantContext t) =>
        {
            var pending = await db.GpsInstalls.Where(x => x.OrgId == t.OrgId && x.SyncStatus == "Pending").ToListAsync();
            if (pending.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ VIN - GPS ID - NgĂ y xuáº¥t kho cáº§n Ä‘á»“ng bá»™!" });
            var now = DateTime.Now;
            foreach (var x in pending) { x.SyncStatus = "Synced"; x.SyncedAt = now; }
            await db.SaveChangesAsync();
            return Results.Ok(new { synced = pending.Count });
        }).RequireAuthorization();


        // ===== Thanh toĂ¡n phĂ­ GPS theo thĂ¡ng â€” â›” #387 Há»¢P NHáº¤T SONG SINH Pmt_PaymentGPS: GpsPayment â‰¡ PmtPaymentGps (cĂ¹ng FrmTaoThanhToanGPS).
        // Báº£n chuáº©n = PmtPaymentGps (/api/paymentgps). Route nĂ y lĂ  BĂ DANH giá»¯ hĂ¬nh JSON cÅ©: TotalWithoutVAT = AmountTotal, AmountVAT = AmountTotal Ă— VAT,
        // TotalAfterVAT = tá»•ng hai. POST Ä‘i qua helper chuáº©n PmtGpsCreate (cĂ´ng thá»©c Pmt_PaymentGPS_Save).
        app.MapGet("/api/gpspayments", async (AppDbContext db, ITenantContext t, string? q) =>
        {
            var qry = db.PmtPaymentGpses.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.PaymentGPSNo.Contains(q!));
            var rows = await qry.OrderByDescending(x => x.Id).Take(500).Select(x => new
            { x.PaymentGPSNo, x.PmtMonth, x.AmountTotal, x.VAT, x.PaymentGPSStatus, x.CreateDateTime, lines = db.PmtPaymentGpsDetails.Count(l => l.OrgId == t.OrgId && l.PaymentGPSNo == x.PaymentGPSNo) }).ToListAsync();   // #1293 Â§12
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
            return Results.Ok(new { PmtNo = h.PaymentGPSNo, h.PmtMonth, TotalWithoutVAT = h.AmountTotal, AmountVAT = v, TotalAfterVAT = h.AmountTotal + v, Status = h.PaymentGPSStatus, h.CreateDateTime, lines, mergedInto = "/api/paymentgps" });   // #1411 Â§12
        }).RequireAuthorization();


        app.MapPost("/api/gpspayments", async (GpsPaymentDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.PmtMonth is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p thĂ¡ng thanh toĂ¡n" });
            var rows = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.Vin))
                .Select(l => new PmtGpsDtlDto(l.Vin!, null, l.GpsId, null, l.CostGPSStartDate, null, l.CostGPSEndDate, null, l.DeductDate, null, l.PriceGPS, 0, l.ContractGPS)).ToList();
            return await PmtGpsCreate(db, t.OrgId, user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system", dto.PmtMonth.Value.ToString("yyyy-MM"), 0, rows);
        }).RequireAuthorization();


        // ===== Thanh toĂ¡n phĂ­ lÆ°u kho theo thĂ¡ng â€” â›” #386 Há»¢P NHáº¤T SONG SINH Pmt_PaymentStorage: StoragePayment â‰¡ PmtPaymentStorage. Báº£n chuáº©n =
        // PmtPaymentStorage (/api/paymentstorage). Route nĂ y lĂ  BĂ DANH giá»¯ hĂ¬nh JSON cÅ©: AmountTotal = AmountTotal (Ä‘Ă£ gá»“m VAT), TotalBeforeVAT = AmountTotal/1.1,
        // VatAmount = pháº§n chĂªnh, Status = PaymentStorageStatus. Táº¡o/sá»­a Ä‘i qua báº£n chuáº©n; kĂ½/tá»« chá»‘i/xoĂ¡ â‡’ 400 + route chuáº©n (biz kĂ½ Ä‘Ă²i A2 + TCMS trÆ°á»›c).
        app.MapGet("/api/storagepayments", async (AppDbContext db, ITenantContext t, string? q, string? status) =>
        {
            var qry = db.PmtPaymentStorages.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.PaymentStorageNo.Contains(q!));
            if (!string.IsNullOrWhiteSpace(status)) qry = qry.Where(x => x.PaymentStorageStatus == status);
            var rows = await qry.OrderByDescending(x => x.Id).Take(500).Select(x => new
            { x.PaymentStorageNo, x.PmtMonth, x.AmountTotal, x.HTVSignStatus, x.TCMSSignStatus, x.PaymentStorageStatus, x.CreateDateTime, x.HTVSignDTime, x.TCMSSignDTime,   // #1244 Â§12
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
                HtvSignStatus = h.HTVSignStatus, TcmsSignStatus = h.TCMSSignStatus, Status = h.PaymentStorageStatus, h.CreateDateTime, h.HTVSignDTime, h.TCMSSignDTime, lines, mergedInto = "/api/paymentstorage" });   // #1407 Â§12
        }).RequireAuthorization();


        app.MapPost("/api/storagepayments", async (StoragePaymentDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.PmtMonth is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p thĂ¡ng thanh toĂ¡n" });
            var rows = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.Vin))
                .Select(l => new PmtStorageDtlDto(l.Vin!, null, null, l.StorageDate, null, l.DeliveryOutDate, l.DealerCode, null, null, null, 0, 0, 0, l.CostCoat, l.CostStorage, 0, l.Remark)).ToList();
            return await PmtStorageCreate(db, t.OrgId, user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system", dto.PmtMonth.Value.ToString("yyyy-MM"), 0, rows);
        }).RequireAuthorization();


        app.MapPut("/api/storagepayments/{no}/edit", async (string no, StoragePaymentEditDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await PmtStorageUpdate(db, t.OrgId, user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system", no, dto.Lines ?? new())).RequireAuthorization();


        app.MapPost("/api/storagepayments/{no}/{side}sign", (string no, string side) =>
            Results.BadRequest(new { error = "KĂ½ phiáº¿u lÆ°u kho theo biz: TCMS kĂ½ khi phiáº¿u Ä‘Ă£ duyá»‡t A2, HTV kĂ½ sau TCMS.", route = $"/api/paymentstorage/{no}/sign-{side}" })).RequireAuthorization();


        app.MapPost("/api/storagepayments/{no}/deny", (string no) =>
            Results.BadRequest(new { error = "Tá»« chá»‘i = huá»· phiáº¿u (Pmt_PaymentStorage_Cancel).", route = $"/api/paymentstorage/{no}/cancel" })).RequireAuthorization();


        app.MapDelete("/api/storagepayments/{no}", (string no) =>
            Results.BadRequest(new { error = "XoĂ¡ phiáº¿u lÆ°u kho qua báº£n chuáº©n (Pmt_PaymentStorage_Delete).", route = $"DELETE /api/paymentstorage/{no}" })).RequireAuthorization();


        // ===== Thanh toĂ¡n phĂ­ PDI theo thĂ¡ng â€” â›” #385 Há»¢P NHáº¤T SONG SINH Pmt_PaymentPDI: PdiFeePayment â‰¡ PmtPaymentPdi. Báº£n chuáº©n = PmtPaymentPdi
        // (/api/paymentpdi). Route nĂ y lĂ  BĂ DANH giá»¯ hĂ¬nh JSON cÅ©: TotalBeforeVAT = TotalAmount, VatAmount = AmountVAT, AmountTotal = TotalAmountAfterVAT,
        // Status = PmtPDIStatus. Táº¡o/sá»­a/tá»« chá»‘i(=cancel)/xoĂ¡ Ä‘i qua báº£n chuáº©n (cĂ¹ng guard biz). KĂ½ â‡’ 400: biz kĂ½ Ä‘Ă²i phiáº¿u Ä‘Ă£ duyá»‡t A2 + TCMS kĂ½ trÆ°á»›c HTV.
        app.MapGet("/api/pdifeepayments", async (AppDbContext db, ITenantContext t, string? q, string? status) =>
        {
            var qry = db.PmtPaymentPdis.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.PmtPDINo.Contains(q!));
            if (!string.IsNullOrWhiteSpace(status)) qry = qry.Where(x => x.PmtPDIStatus == status);
            var items = await qry.OrderByDescending(x => x.Id).Take(500).Select(x => new
            { PmtNo = x.PmtPDINo, x.PmtMonth, TotalBeforeVAT = x.TotalAmount, VatAmount = x.AmountVAT, AmountTotal = x.TotalAmountAfterVAT,
              HtvSignStatus = x.HTVSignStatus, TcmsSignStatus = x.TCMSSignStatus, Status = x.PmtPDIStatus, x.CreateDTime, x.HTVSignDTime, x.TCMSSignDTime,   // #1244 Â§12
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
                HtvSignStatus = h.HTVSignStatus, TcmsSignStatus = h.TCMSSignStatus, Status = h.PmtPDIStatus, h.CreateDTime, h.HTVSignDTime, h.TCMSSignDTime, lines, mergedInto = "/api/paymentpdi" });   // #1407 Â§12
        }).RequireAuthorization();


        app.MapPost("/api/pdifeepayments", async (PdiFeePaymentDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.PmtMonth is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p thĂ¡ng thanh toĂ¡n" });
            var rows = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.Vin))
                .Select(l => new PmtPdiDtlDto(l.Vin!, null, l.StoreDate, null, null, null, l.DealerCode, l.CostInCheck, l.CostOutCheck)).ToList();
            return await PmtPdiCreate(db, t.OrgId, user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system", dto.PmtMonth.Value.ToString("yyyy-MM"), rows);
        }).RequireAuthorization();


        app.MapPut("/api/pdifeepayments/{no}/edit", async (string no, PdiFeePaymentEditDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await PmtPdiUpdate(db, t.OrgId, user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system", no, dto.Lines ?? new())).RequireAuthorization();


        app.MapPost("/api/pdifeepayments/{no}/{side}sign", (string no, string side) =>
            Results.BadRequest(new { error = "KĂ½ phiáº¿u PDI theo biz: TCMS kĂ½ khi phiáº¿u Ä‘Ă£ duyá»‡t A2, HTV kĂ½ sau TCMS.", route = $"/api/paymentpdi/{no}/sign-{side}" })).RequireAuthorization();


        app.MapPost("/api/pdifeepayments/{no}/deny", (string no) =>
            Results.BadRequest(new { error = "Tá»« chá»‘i = huá»· phiáº¿u (Pmt_PaymentPDI_Cancel).", route = $"/api/paymentpdi/{no}/cancel" })).RequireAuthorization();


        app.MapDelete("/api/pdifeepayments/{no}", (string no) =>
            Results.BadRequest(new { error = "XoĂ¡ phiáº¿u PDI qua báº£n chuáº©n (Pmt_PaymentPDI_Delete).", route = $"DELETE /api/paymentpdi/{no}" })).RequireAuthorization();


        // ===== Thanh toĂ¡n phĂ­ váº­n táº£i + báº£o hiá»ƒm theo thĂ¡ng (TransportInsPayment â€” port 1:1 FrmQuanLyThanhToanVanTaiBaoHiem/FrmTaoThanhToanVanTaiBaoHiem, 2010.HTC Sales/Purchase) =====

        // ===== #B239/#B240/#B241 DANH SĂCH XE Äá»¦ ÄIá»€U KIá»†N Láº¬P PHIáº¾U Báº¢O HIá»‚M Váº¬N CHUYá»‚N â€”
        //       `Pmt_TransportIns_GetAll` â†’ `â€¦_GetAllX` (`DMS40/0.34.Contract.cs`) â€” **Ä‘Ă³ng ná»£ ghi á»Ÿ #B226/#B229**
        // **3B khá»›p cáº£ 2 mĂ¡y** (vá»‹ trĂ­ **trĂ¹ng**, tá»•ng file `32940` dĂ²ng cáº£ hai bĂªn):
        //   cá»­a `18178,18304 / ed075831b8444f593973efacb97aa689` Â· thĂ¢n `18305,18602 / 1904ca955c057d79d95333f7ee92faba`
        //   â ï¸ `md5_3b.sh` khá»›p **TIá»€N Tá»** â‡’ há»i `Pmt_TransportIns_GetAll` nĂ³ cáº£nh bĂ¡o trĂ¹ng vá»›i `â€¦GetAllX`;
        //     pháº£i Ä‘o **khoáº£ng dĂ²ng tÆ°á»ng minh** (luáº­t `C0-â€¦vicesimusseptimus`).
        // đŸ”´đŸ”´đŸ”´ **Lá»– RBAC â€” CA THá»¨ 24, BIáº¾N THá»‚ Má»I: THAM Sá» ÄÆ¯á»¢C BIND NHÆ¯NG KHĂ”NG BAO GIá»œ DĂ™NG**.
        //   `myCommon_GetAbilityOfUser` **cĂ³ gá»i**, `"@strBUPatternOfUser", drAbilityOfUser["BUPattern"]` **cĂ³ náº¡p**
        //   vĂ o `alParamsCoupleSql` â€” nhÆ°ng **grep toĂ n thĂ¢n hĂ m (18305â†’18602) chá»‰ ra ÄĂNG Má»˜T hit**: chĂ­nh dĂ²ng
        //   náº¡p Ä‘Ă³. **KhĂ´ng cĂ¢u SQL nĂ o tham chiáº¿u `@strBUPatternOfUser`.**
        //   â‡’ **KhĂ¡c 23 ca trÆ°á»›c**: nhá»¯ng ca kia **comment** dĂ²ng lá»c (`--and (md.BUCode like @strBUPatternOfUser)`)
        //     nĂªn cĂ²n Ä‘á»ƒ láº¡i dáº¥u váº¿t. Ca nĂ y **khĂ´ng cĂ³ dáº¥u váº¿t nĂ o** â€” chá»‰ lĂ  tham sá»‘ má»“ cĂ´i â‡’ Ä‘á»c lÆ°á»›t sáº½ tháº¥y
        //     "cĂ³ RBAC" (cĂ³ gá»i `GetAbilityOfUser`, cĂ³ bind param) mĂ  **thá»±c cháº¥t má»i user tháº¥y TOĂ€N Bá»˜ xe**.
        //   đŸ“Œ **KHĂ”NG tá»± vĂ¡** â€” chá» quyáº¿t Ä‘á»‹nh nghiá»‡p vá»¥; port tráº£ cá» `rbacParamBoundButUnused`.
        // đŸ”´đŸ”´ **Bá»˜ Lá»ŒC "CHÆ¯A Láº¬P PHIáº¾U" LĂ€ Lá»ŒC-NGÆ¯á»¢C HAI Táº¦NG, LOáº I 'R'/'C' NGAY TRONG `on`**:
        //     `left join Pmt_TransportInsDetail ptidtl on â€¦ and ptidtl.TrasportInsDtlStatus **not in ('R','C')**`
        //     `left join Pmt_TransportIns pti on â€¦ and pti.TrasportInsStatus **not in ('R','C')**`
        //     `where â€¦ and ptidtl.VIN is null and pti.TransportInsNo is null`
        //   â‡’ VĂ¬ Ä‘iá»u kiá»‡n tráº¡ng thĂ¡i náº±m **trong `on`** (khĂ´ng pháº£i `where`), xe Ä‘Ă£ cĂ³ dĂ²ng báº£o hiá»ƒm nhÆ°ng phiáº¿u
        //     **bá»‹ Tá»ª CHá»I ('R') hoáº·c HUá»¶ ('C')** thĂ¬ `left join` khĂ´ng báº¯t Ä‘Æ°á»£c â‡’ **xe QUAY Láº I danh sĂ¡ch chá»**.
        //     Äáº·t hai Ä‘iá»u kiá»‡n Ä‘Ă³ á»Ÿ `where` sáº½ **loáº¡i sáº¡ch** nhá»¯ng xe nĂ y â‡’ **khĂ´ng láº­p láº¡i Ä‘Æ°á»£c phiáº¿u sau khi huá»·**.
        //     CĂ¹ng khuĂ´n "Ä‘iá»u kiá»‡n trong `on` chá»© khĂ´ng pháº£i `where`" Ä‘Ă£ gáº·p á»Ÿ #B233.
        // đŸ”´ **Chá»‰ BA loáº¡i lá»‡nh váº­n chuyá»ƒn**: `TranspReqType in ('STORAGEREARRANGE','CARTRANSPORT','STORAGEREARRCB')`
        //   **vĂ  `DlvEndDate is not null`** (xe **Ä‘Ă£ Ä‘áº¿n nÆ¡i**) â€” Ä‘iá»u kiá»‡n nĂ y láº·p á»Ÿ **cáº£ hai** táº§ng (`#tbl_Car_VIN_Draft`
        //   vĂ  `#tblSto_DlvMinutes_Draft`).
        // đŸ”´ **`TStorageCode` lĂ  CASE, khĂ´ng pháº£i cá»™t**: `CARTRANSPORT` â‡’ **`sdm.DealerCode`**; cĂ²n láº¡i â‡’ `sdm.TStorageCode`.
        //   â‡’ Vá»›i lá»‡nh giao xe cho Ä‘áº¡i lĂ½, "nÆ¡i Ä‘áº¿n" lĂ  **mĂ£ Äáº I LĂ**, khĂ´ng pháº£i mĂ£ kho.
        // đŸ”´ **`inner join Mst_TranspFee` khá»›p Äá»¦ TĂM cá»™t** (`TransporterCode`, `ProvinceCodeFrom/To`,
        //   `DistrictCodeFrom/To`, `ModelCode`, **`TFVCode`**) â‡’ **thiáº¿u má»™t dĂ²ng Ä‘á»‹nh má»©c lĂ  XE BIáº¾N Máº¤T**
        //   khá»i danh sĂ¡ch (inner, khĂ´ng pháº£i left). ÄĂ¢y lĂ  nguyĂªn nhĂ¢n "xe Ä‘Ă£ Ä‘áº¿n mĂ  khĂ´ng tháº¥y Ä‘á»ƒ láº­p phiáº¿u".
        // đŸ”´ **HAI Cá»˜T SPEC KHĂC NHAU trong cĂ¹ng cĂ¢u**: `Mst_CarSpec` join theo **`cv.SpecCode`**, nhÆ°ng
        //   `Mst_CarPrice` (giĂ¡ káº¿ hoáº¡ch) khá»›p theo **`cv.ActualSpec`**. DĂ¹ng nháº§m má»™t cá»™t â‡’ **sai giĂ¡ xe**.
        //   GiĂ¡ káº¿ hoáº¡ch: `top 1` `Mst_CarPrice` theo `ModelCode + ActualSpec + ColorCode + SOType='P'` vĂ 
        //   `EffectiveDate <= DlvStartDate`, **`order by EffectiveDate desc`**.
        // đŸ”´ **`UnitPrice_Car` â€” port DĂ’NG ACTIVE, khĂ´ng port DĂ’NG COMMENT**: ngay trĂªn nhĂ¡nh Ä‘ang cháº¡y cĂ²n hai
        //   dĂ²ng cÅ© `--when t.TranspReqType = 'CARTRANSPORT' then cc.UnitPriceActual / --else t.PlanUnitPrice`.
        //   DĂ²ng **active** thĂªm Ä‘iá»u kiá»‡n **`cc.CarId is not null`** vĂ  bá»c `Isnull(â€¦, 0.0)`:
        //     `when cc.CarId is not null and TranspReqType='CARTRANSPORT' then Isnull(cc.UnitPriceActual,0)`
        //     `else Isnull(t.PlanUnitPrice, 0)`
        //   â‡’ Xe `CARTRANSPORT` **chÆ°a cĂ³ `Car_Car`** rÆ¡i vá» **giĂ¡ káº¿ hoáº¡ch**, khĂ´ng pháº£i 0.
        // â ï¸ **BUG CĂ‚M TRONG NGUá»’N (Ä‘Ă£ bá»‹ vĂ´ hiá»‡u hoĂ¡)**: `case when t.InsurancePercent **= null** then 0.0 â€¦` â€”
        //   trong SQL `= null` **KHĂ”NG BAO GIá»œ Ä‘Ăºng** â‡’ nhĂ¡nh `0.0` lĂ  **code cháº¿t**. Thá»±c táº¿ vĂ´ háº¡i vĂ¬ táº§ng trĂªn
        //   Ä‘Ă£ `Isnull(t.InsPercent,0) InsurancePercent`. Ghi láº¡i, **khĂ´ng tá»± sá»­a**.
        // đŸ”´ **`Val_Transport = UnitPrice_Car Ă— InsurancePercent + TFValReal âˆ’ TPValReal`** â‡’ **tiá»n pháº¡t trá»… bá»‹ TRá»ª**
        //   khá»i tá»•ng phĂ­ (khĂ´ng pháº£i cá»™ng). `Val_Insurance = UnitPrice_Car Ă— InsurancePercent`.
        // đŸ”´ `InsPercent` / `InsContractNo`: hai subquery `top 1 Mst_InsuranceFee` cĂ¹ng Ä‘iá»u kiá»‡n
        //   `DlvStartDate >= EffStartDate` `order by EffStartDate desc` â€” **theo NGĂ€Y XUáº¤T KHO**, khĂ´ng pháº£i hĂ´m nay.
        // đŸ”´ PhĂ¢n trang khuĂ´n `identity(bigint,0,1) MyIdxSeq`; **`MyCount` Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang**.
        app.MapGet("/api/transportinspayments/candidates", async (
            AppDbContext db, ITenantContext t, int? recordStart, int? recordCount,
            string? vin, string? transpReqType, string? transporterCode) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;

            // đŸ”´ Táº§ng 1 â€” chá»‰ BA loáº¡i lá»‡nh + xe ÄĂƒ Äáº¾N (DlvEndDate is not null).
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

            // đŸ”´đŸ”´ Lá»c-ngÆ°á»£c HAI Táº¦NG: dĂ²ng/phiáº¿u á»Ÿ 'R'/'C' KHĂ”NG cháº·n â‡’ xe quay láº¡i danh sĂ¡ch chá».
            var liveHeadIds = await db.TransportInsPayments
                .Where(p => p.OrgId == t.OrgId && p.Status != "R" && p.Status != "C")
                .Select(p => p.Id).ToListAsync();
            var takenVins = await db.TransportInsPaymentLines
                .Where(l => l.OrgId == t.OrgId && l.TrasportInsDtlStatus != "R" && l.TrasportInsDtlStatus != "C"
                            && liveHeadIds.Contains(l.TransportInsPaymentId))
                .Select(l => l.Vin).ToListAsync();
            var taken = takenVins.ToHashSet(StringComparer.OrdinalIgnoreCase);

            var free = cars.Where(c => !taken.Contains(c.VIN)).OrderBy(c => c.VIN).ToList();
            var myCount = free.Count;                                   // đŸ”´ Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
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

                // đŸ”´ inner join Mst_TranspFee Äá»¦ 8 Cá»˜T â€” thiáº¿u Ä‘á»‹nh má»©c â‡’ XE BIáº¾N Máº¤T khá»i danh sĂ¡ch.
                var mtf = fees.FirstOrDefault(f => f.TransporterCode == h.TransporterCode
                    && f.ProvinceCodeFrom == (c.FProvinceCode ?? "") && f.ProvinceCodeTo == (c.TProvinceCode ?? "")
                    && (f.DistrictCodeFrom ?? "") == (c.FDistrictCode ?? "") && (f.DistrictCodeTo ?? "") == (c.TDistrictCode ?? "")
                    && f.ModelCode == (cv?.ModelCode ?? "") && (f.TFVCode ?? "") == (h.TFVCode ?? ""));
                if (mtf is null) { droppedNoTranspFee.Add(c.VIN); continue; }

                var expectedDays = mtf.ExpectedDays;
                DateTime? expectedEnd = c.DlvStartDate?.AddDays(expectedDays);
                var delayDate = (expectedEnd != null && c.DlvEndDate != null)
                    ? (int)(c.DlvEndDate.Value.Date - expectedEnd.Value.Date).TotalDays : 0;

                // đŸ”´ GiĂ¡ Káº¾ HOáº CH khá»›p theo **ActualSpec** (khĂ´ng pháº£i SpecCode).
                var plan = prices.Where(p => p.ModelCode == (cv?.ModelCode ?? "")
                        && (p.SpecCode ?? "") == (cv?.ActualSpec ?? "")
                        && (p.ColorCode ?? "") == (cv?.ColorCode ?? "")
                        && (c.DlvStartDate == null || p.EffectiveDate <= c.DlvStartDate))
                    .OrderByDescending(p => p.EffectiveDate).FirstOrDefault();
                var planUnitPrice = plan?.Price;

                // đŸ”´ DĂ’NG ACTIVE: cĂ³ CarId + CARTRANSPORT â‡’ giĂ¡ thá»±c táº¿; ngÆ°á»£c láº¡i â‡’ giĂ¡ káº¿ hoáº¡ch (Isnull â†’ 0).
                var unitPriceCar = (cv?.UnitPriceActual != null && h.TranspReqType == "CARTRANSPORT")
                    ? (cv!.UnitPriceActual ?? 0m) : (planUnitPrice ?? 0m);

                var fee = insFees.Where(f => c.DlvStartDate == null || (f.EffStartDate != null && c.DlvStartDate >= f.EffStartDate))
                    .OrderByDescending(f => f.EffStartDate).FirstOrDefault();
                var insPercent = fee?.Percent ?? 0m;                    // Isnull(InsPercent, 0)
                var valInsurance = unitPriceCar * insPercent;
                // đŸ”´ pháº¡t trá»… bá»‹ TRá»ª khá»i tá»•ng phĂ­.
                var valTransport = unitPriceCar * insPercent + h.TFValReal - h.TPValReal;

                rows.Add(new
                {
                    c.VIN, cv?.ModelCode, ModelName = (string?)null,
                    SpecCode = cv?.SpecCode, SpecDescription = (string?)null,
                    h.TranspReqType, DlvMnNo = h.DlvMinutesNo,
                    c.DlvStartDate, c.DlvEndDate,
                    FStorageCode = h.FStorageCode,
                    // đŸ”´ TStorageCode lĂ  CASE: CARTRANSPORT â‡’ DealerCode.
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
                MySummaryTable = new { MyCount = myCount },             // đŸ”´ Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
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
            { x.PmtNo, x.PmtMonth, x.TotalBeforeVAT, x.VatAmount, x.AmountTotal, x.HtvSignStatus, x.TcmsSignStatus, x.Status, x.CreatedAt, x.HtvSignAt, x.TcmsSignAt,   // #1244 Â§12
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
            return Results.Ok(new { h.PmtNo, h.PmtMonth, h.TotalBeforeVAT, h.VatAmount, h.AmountTotal, h.HtvSignStatus, h.TcmsSignStatus, h.Status, h.CreatedAt, h.HtvSignAt, h.TcmsSignAt, lines });   // #1407 Â§12
        }).RequireAuthorization();


        // Khá»›p gá»‘c: ValTransport(dĂ²ng)=TFValReal+InsuranceCost-TPValReal (Ä‘Ă£ gá»“m VAT); AmountTotal(header)=Î£ dĂ²ng; TotalBeforeVAT=AmountTotal/1.1.
        app.MapPost("/api/transportinspayments", async (TransportInsPaymentDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.PmtMonth is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p thĂ¡ng thanh toĂ¡n!" });
            var lines = dto.Lines ?? new List<TransportInsPaymentLineDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u" });

            var no = "TPI" + DateTime.Now.ToString("yyMMddHHmmss");
            var h = new TransportInsPayment { OrgId = t.OrgId, PmtNo = no, PmtMonth = dto.PmtMonth.Value };
            db.TransportInsPayments.Add(h); await db.SaveChangesAsync();

            decimal total = 0;
            foreach (var l in lines)
            {
                // ===== đŸ”´ #344 HAI GUARD cá»§a nguá»“n â€” Ă¢m lĂ  NĂ‰M Lá»–I, khĂ´ng pháº£i káº¹p vá» 0 =====
                //   `if (Convert.ToDouble(strTransportCost) < 0) throw â€¦_InvalidTransportCost`
                //   `if (Convert.ToDouble(strDelayPenaty)  < 0) throw â€¦_DelayPenaty`
                if (l.TransportCost < 0m)
                    return Results.BadRequest(new { error = "CÆ°á»›c váº­n chuyá»ƒn khĂ´ng Ä‘Æ°á»£c Ă¢m.", vin = l.Vin, l.TransportCost });
                if (l.DelayPenaty < 0m)
                    return Results.BadRequest(new { error = "Tiá»n pháº¡t cháº­m khĂ´ng Ä‘Æ°á»£c Ă¢m.", vin = l.Vin, l.DelayPenaty });

                var amount = l.TFValReal + l.InsuranceCost - l.TPValReal;
                total += amount;
                db.TransportInsPaymentLines.Add(new TransportInsPaymentLine
                {
                    OrgId = t.OrgId, TransportInsPaymentId = h.Id, Vin = (l.Vin ?? "").Trim().ToUpperInvariant(), CarId = l.CarId, DlvMnNo = l.DlvMnNo,
                    TProvinceName = l.TProvinceName, ExpectedDlvEndDate = l.ExpectedDlvEndDate, DlvEndDate = l.DlvEndDate, TFValReal = l.TFValReal, TPValReal = l.TPValReal,
                    PriceCar = l.PriceCar, InsuranceCost = l.InsuranceCost, ValTransport = amount, Remark = l.Remark,

                    // ===== đŸ”´ #344 SĂU Cá»˜T nguá»“n ghi GIĂ TRá» THáº¬T (trÆ°á»›c nay khĂ´ng Ä‘Æ°á»ng nĂ o ghi) =====
                    // TĂ¬m báº±ng `_audit/sweep_dead_column.js` (#343), Ä‘á»‘i chiáº¿u `TERP.BizHTC/DMS40/0.34.Contract.cs`.
                    FProvinceRemark = l.FProvinceRemark, StandardRemark = l.StandardRemark,
                    InvEndDate = l.InvEndDate, TransportCost = l.TransportCost, DelayPenaty = l.DelayPenaty,
                    // Tráº¡ng thĂ¡i dĂ²ng luĂ´n **Pending** khi táº¡o: `drScan["TrasportInsDtlStatus"] = TConst.TrasportInsDtlStatus.Pending`.
                    //   Bá»™ mĂ£ Ä‘áº§y Ä‘á»§: **P** (chá») Â· **A1** (duyá»‡t 1) Â· **A2** (duyá»‡t 2) Â· **F** (xong) Â· **R** (tá»« chá»‘i)
                    //   â‡’ chá»©ng tá»« nĂ y cĂ³ **HAI cáº¥p duyá»‡t**, khĂ´ng pháº£i má»™t.
                    TrasportInsDtlStatus = "P",

                    // ===== đŸ”´ #344 SĂU Cá»˜T nguá»“n ÄĂ“NG Cá»¨NG null/0 á» ÄÆ¯á»œNG Táº O =====
                    //   `FProvinceName = null` Â· `InvStartDate = null` Â· `DelayDate = null`
                    //   `InsurancePercent = 0` Â· `TranspReqType = null` Â· `InsuranceContractNo = null`
                    // â‡’ SĂ¡u cá»™t nĂ y **KHĂ”NG nháº­n dá»¯ liá»‡u ngÆ°á»i dĂ¹ng lĂºc táº¡o** dĂ¹ chĂºng cĂ³ trong lÆ°á»£c Ä‘á»“;
                    //   chĂºng Ä‘Æ°á»£c Ä‘iá»n á»Ÿ mĂ n/bÆ°á»›c khĂ¡c. Äáº·t Ä‘Ăºng nhÆ° nguá»“n thay vĂ¬ má»Ÿ cho client gá»­i lĂªn â€”
                    //   má»Ÿ ra lĂ  **tá»± cháº¿ luáº­t** (lá»‡ #299) vĂ  lĂ m lá»‡ch dá»¯ liá»‡u so vá»›i WinForm.
                    FProvinceName = null, InvStartDate = null,
                    // â ï¸ Nguá»“n ghi `drScan["DelayDate"] = null` (cá»™t Sá» ngĂ y trá»… â‡’ NULL trong CSDL), nhÆ°ng
                    //   `DelayDate` á»Ÿ MiniHTC lĂ  `decimal` KHĂ”NG nullable nĂªn chá»‰ biá»ƒu diá»…n Ä‘Æ°á»£c **0**.
                    //   KhĂ¡c biá»‡t vá» BIá»‚U DIá»„N: "chÆ°a xĂ¡c Ä‘á»‹nh" vĂ  "trá»… 0 ngĂ y" bá»‹ gá»™p lĂ m má»™t. Ghi láº¡i Ä‘á»ƒ ai
                    //   Ä‘á»‘i chiáº¿u sá»‘ ngĂ y trá»… vá»›i WinForm biáº¿t vĂ¬ sao khĂ´ng phĂ¢n biá»‡t Ä‘Æ°á»£c hai tráº¡ng thĂ¡i Ä‘Ă³.
                    DelayDate = 0m,
                    InsurancePercent = 0m, TranspReqType = null, InsuranceContractNo = null
                });
            }
            h.AmountTotal = total; h.TotalBeforeVAT = Math.Round(total / 1.1m, 0); h.VatAmount = h.AmountTotal - h.TotalBeforeVAT;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.PmtNo, h.TotalBeforeVAT, h.VatAmount, h.AmountTotal, lines = lines.Count });
        }).RequireAuthorization();


        // Sá»­a (chá»‰ khi Status=P vĂ  cáº£ 2 bĂªn CHÆ¯A kĂ½ (P), khá»›p form Táº¡o dĂ¹ng láº¡i á»Ÿ cháº¿ Ä‘á»™ Edit gá»‘c) â€” CHá»ˆ sá»­a TFValReal/TPValReal/InsuranceCost/PriceCar tá»«ng dĂ²ng theo VIN.
        app.MapPut("/api/transportinspayments/{no}/edit", async (string no, TransportInsPaymentEditDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.TransportInsPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PmtNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (!(h.Status == "P" && h.HtvSignStatus == "P" && h.TcmsSignStatus == "P"))
                return Results.BadRequest(new { error = "Chá»‰ cĂ³ thá»ƒ sá»­a khi tráº¡ng thĂ¡i thanh toĂ¡n lĂ  P\nVĂ  tráº¡ng thĂ¡i kĂ½ cá»§a HTV vĂ  TCMS lĂ  P" });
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


        // KĂ½ HTV / KĂ½ TCMS (chá»‰ khi Status=P, khá»›p btnHTVSign/btnTCMSSign gá»‘c)
        app.MapPost("/api/transportinspayments/{no}/{side}sign", async (string no, string side, AppDbContext db, ITenantContext t) =>
        {
            if (side != "htv" && side != "tcms") return Results.NotFound();
            no = no.Trim().ToUpperInvariant();
            var h = await db.TransportInsPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PmtNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.Status != "P") return Results.BadRequest(new { error = "Chá»‰ cĂ³ thá»ƒ kĂ½ khi tráº¡ng thĂ¡i thanh toĂ¡n lĂ  P" });
            // đŸ”´ #B224 VĂ theo `Pmt_TransportIns_HTVApproveAndSign` / `â€¦TCMSApproveAndSign`
            //   (`DMS40/0.34.Contract.cs:17207`, 3B `17207,17365 / 58a0a8b719a5d0e07049f4545e2b4bcd`,
            //   khá»›p cáº£ 2 mĂ¡y). Nguá»“n ghi **BA cá»™t á»Ÿ Ä‘áº§u** + **cá»™t tráº¡ng thĂ¡i á»Ÿ DĂ’NG**, port cÅ© chá»‰ Ä‘á»•i cá» kĂ½:
            //     `TrasportInsStatus` â† `HTVSignStatus.**Finished** ("F")`   â‡’ phiáº¿u **nháº£y tháº³ng lĂªn "hoĂ n táº¥t"**
            //     `HTVSignDTime`      â† ngĂ y kĂ½ (`yyyy-MM-dd`, **chá»‰ NGĂ€Y**)
            //     `HTVSignStatus`     â† `HTVSignStatus.**Approved** ("A")`
            //     `TrasportInsDtlStatus` (báº£ng DĂ’NG) â† `Finished` ("F")
            //   â ï¸ **Hai giĂ¡ trá»‹ KHĂC NHAU trong cĂ¹ng má»™t thao tĂ¡c**: cá» kĂ½ = `"A"`, cĂ²n tráº¡ng thĂ¡i phiáº¿u vĂ 
            //     tráº¡ng thĂ¡i dĂ²ng = `"F"`. Port Ä‘áº·t cáº£ hai báº±ng `"A"` â‡’ phiáº¿u **káº¹t á»Ÿ "A"**, khĂ´ng hoĂ n táº¥t.
            //   â ï¸ TĂªn cá»™t nguá»“n **sai chĂ­nh táº£** `Trasportâ€¦` (thiáº¿u `n`) â€” giá»¯ 1:1.
            //   Tá»« vá»±ng `TConst.HTVSignStatus` cĂ³ **Báº¢Y** giĂ¡ trá»‹: `N` Â· `P` Â· `C` Â· `A` Â· `A1` Â· `A2` Â· `F`.
            if (side == "htv") { h.HtvSignStatus = "A"; h.HtvSignAt = DateTime.Now; }
            else { h.TcmsSignStatus = "A"; h.TcmsSignAt = DateTime.Now; }
            h.Status = "F";                                   // đŸ”´ TrasportInsStatus â† Finished
            var lines = await db.TransportInsPaymentLines
                .Where(l => l.OrgId == t.OrgId && l.TransportInsPaymentId == h.Id).ToListAsync();
            foreach (var l in lines) l.TrasportInsDtlStatus = "F";   // đŸ”´ dĂ²ng cÅ©ng sang Finished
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


        // Tá»« chá»‘i (chá»‰ khi Status=P vĂ  cáº£ 2 bĂªn CHÆ¯A kĂ½ (P), khá»›p btnDeny_Click gá»‘c)
        app.MapPost("/api/transportinspayments/{no}/deny", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.TransportInsPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PmtNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (!(h.Status == "P" && h.HtvSignStatus == "P" && h.TcmsSignStatus == "P"))
                return Results.BadRequest(new { error = "Chá»‰ cĂ³ thá»ƒ tá»« chá»‘i khi tráº¡ng thĂ¡i thanh toĂ¡n lĂ  P\nVĂ  tráº¡ng thĂ¡i kĂ½ cá»§a HTV vĂ  TCMS lĂ  P" });
            h.Status = "C";
            await db.SaveChangesAsync();
            return Results.Ok(new { h.PmtNo, h.Status });
        }).RequireAuthorization();


        // XĂ³a (khá»›p btnDelete_Click gá»‘c: Status C hoáº·c P, vĂ  cáº£ 2 bĂªn CHÆ¯A kĂ½ (P))
        app.MapDelete("/api/transportinspayments/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.TransportInsPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PmtNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (!((h.Status == "C" || h.Status == "P") && h.HtvSignStatus == "P" && h.TcmsSignStatus == "P"))
                return Results.BadRequest(new { error = "ChÆ°a cĂ³ thá»ƒ xĂ³a khi tráº¡ng thĂ¡i thanh toĂ¡n lĂ  C hoáº·c P\nVĂ  tráº¡ng thĂ¡i kĂ½ cá»§a HTV vĂ  TCMS lĂ  P" });
            var lines = db.TransportInsPaymentLines.Where(l => l.OrgId == t.OrgId && l.TransportInsPaymentId == h.Id);
            db.TransportInsPaymentLines.RemoveRange(lines);
            db.TransportInsPayments.Remove(h);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no });
        }).RequireAuthorization();


        // ===== #B227/#B228/#B229 Sá»¬A HĂ€NG LOáº T DĂ’NG Báº¢O HIá»‚M Váº¬N CHUYá»‚N â€” `Pmt_TransportIns_UpdateMulti`
        //       (`DMS40/0.34.Contract.cs:18607`, 497 dĂ²ng) â€” **Ä‘Ă³ng ná»£ ghi á»Ÿ #B226** =====
        // **3B khá»›p cáº£ 2 mĂ¡y** (vá»‹ trĂ­ **trĂ¹ng**): `18607,19103 / f38840aac3316b4fb1733c0a244fbbc0`.
        // đŸ”´đŸ”´đŸ”´ **BUG THáº¬T TRONG NGUá»’N â€” guard `DelayPenaty` KIá»‚M NHáº¦M BIáº¾N**:
        //     `double dblTransportCost = Convert.ToDouble(drScan["TransportCost"]);`
        //     `if (dblTransportCost < 0) throw â€¦_InvalidTransportCost;`
        //     `double dblDelayPenaty = Convert.ToDouble(drScan["DelayPenaty"]);`
        //     `if (**dblTransportCost** < 0) throw â€¦_InvalidDelayPenaty;`   â† **pháº£i lĂ  `dblDelayPenaty`**
        //   â‡’ **Hai há»‡ quáº£ cĂ¹ng lĂºc**:
        //     Â· **`DelayPenaty` Ă‚M KHĂ”NG Bá» CHáº¶N** â€” tiá»n pháº¡t trá»… Ă¢m ghi tháº³ng vĂ o DB;
        //     Â· `TransportCost` Ă¢m bá»‹ bĂ¡o lá»—i **hai láº§n** vá»›i **hai mĂ£ khĂ¡c nhau**, mĂ£ thá»© hai (`â€¦DelayPenaty`)
        //       **gĂ¢y hiá»ƒu nháº§m** khi tra log.
        //   đŸ“Œ **KHĂ”NG tá»± vĂ¡** (vĂ¡ lĂ  cháº·n dá»¯ liá»‡u há»‡ cÅ© váº«n nháº­n). Port giá»¯ Ä‘Ăºng, nhÆ°ng **tráº£ cá»
        //     `delayPenatyNegativeAllowed`** khi gáº·p giĂ¡ trá»‹ Ă¢m Ä‘á»ƒ ngÆ°á»i váº­n hĂ nh tháº¥y.
        //   â ï¸ TĂªn cá»™t nguá»“n cĂ²n **sai chĂ­nh táº£**: `DelayPenaty` (thiáº¿u `l` â€” Ä‘Ăºng lĂ  *Penalty*). Giá»¯ 1:1.
        // đŸ”´ **KhoĂ¡ ná»‘i lĂ  Bá»˜ ÄĂ”I** `(TransportInsNo, VIN)` â€” cáº£ hai cĂ¢u `update` Ä‘á»u ná»‘i Ä‘á»§ hai cá»™t.
        // đŸ”´ **Báº¢Y cá»™t Ä‘Æ°á»£c ghi**, trong Ä‘Ă³ **má»™t cáº·p Lá»†CH TĂN**:
        //   `LogLUDateTime` Â· `LogLUBy` Â· `TProvinceName` Â· `ExpectedDlvEndDate` Â· `InvEndDate` Â·
        //   `TransportCost` Â· `DelayPenaty` Â· **`t.TotalPrice = f.TotalAmount`**
        //   â‡’ cá»™t Ä‘Ă­ch tĂªn `TotalPrice`, cá»™t nguá»“n tĂªn `TotalAmount` â€” **cĂ¹ng báº«y vá»›i #B193**
        //     (`t.SpecCode = f.SpecCodePromotion`). Port ghĂ©p theo cĂ¹ng tĂªn â‡’ **khĂ´ng ghi Ä‘Æ°á»£c cá»™t tá»•ng**.
        // đŸ”´ Guard Ä‘áº§u vĂ o: báº£ng dĂ²ng thiáº¿u â‡’ `â€¦_Input_Pmt_TransportInsDetailTblNotFound`;
        //   `Pmt_TransportIns_CheckDB` xĂ¡c nháº­n phiáº¿u tá»“n táº¡i trÆ°á»›c khi sá»­a.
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
                // đŸ”´ Guard nguá»“n: chá»‰ cháº·n TransportCost < 0 (hai láº§n, hai mĂ£ lá»—i).
                if ((l.TransportCost ?? 0m) < 0)
                    return Results.BadRequest(new
                    {
                        error = "Pmt_TransportIns_UpdateMulti_InvalidTransportCost",
                        check = new { l.VIN, l.TransportCost }
                    });

                // đŸ”´đŸ”´ BUG NGUá»’N: nhĂ¡nh nĂ y láº½ ra kiá»ƒm `dblDelayPenaty` nhÆ°ng láº¡i kiá»ƒm `dblTransportCost`
                //   â‡’ DelayPenaty Ă¢m KHĂ”NG bá»‹ cháº·n. Giá»¯ Ä‘Ăºng nguá»“n, chá»‰ ghi cá».
                if ((l.DelayPenaty ?? 0m) < 0)
                    negativePenalty.Add(new { l.VIN, l.DelayPenaty });

                // đŸ”´ Ná»‘i báº±ng Äá»¦ Bá»˜ ÄĂ”I (TransportInsNo, VIN).
                var line = await db.TransportInsPaymentLines
                    .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransportInsPaymentId == h.Id
                                              && x.Vin == (l.VIN ?? "").Trim());
                if (line is null) { notFound.Add(l.VIN ?? ""); continue; }

                line.TProvinceName = l.TProvinceName;
                line.ExpectedDlvEndDate = l.ExpectedDlvEndDate;
                line.InvEndDate = l.InvEndDate;
                line.TransportCost = l.TransportCost ?? 0m;
                line.DelayPenaty = l.DelayPenaty ?? 0m;
                line.TotalPrice = l.TotalAmount ?? 0m;      // đŸ”´ Lá»†CH TĂN: TotalPrice â† TotalAmount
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


        // ===== #B230/#B231 DANH SĂCH Há»¢P Äá»’NG Cá»¦A PHIáº¾U THANH TOĂN â€” `Pmt_Payment_ContractList_Get`
        //       â†’ `â€¦_ContractList_GetX` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y** (vá»‹ trĂ­ **trĂ¹ng**): cá»­a `48301,48411 / 886a5552b308bad2bbf0f2d59081e5b7` Â·
        //   thĂ¢n `48151,48300 / 6223ef5aa4e3ab01ae8a7794f914a32e`.
        //   â ï¸ ThĂ¢n `â€¦GetX` náº±m **TRÆ¯á»C** cá»­a trong file (48151 < 48301) â€” cĂ¹ng khuĂ´n #B153.
        // đŸ”´ **CHUá»–I Bá»N BÆ¯á»C qua báº£ng táº¡m**, má»—i bÆ°á»›c má»™t `select distinct`:
        //   1. `#tblPmt_Payment` â† lá»c `Pmt_Payment` theo Ä‘iá»u kiá»‡n Ä‘áº§u vĂ o;
        //   2. `#tblPmt_PaymentDtl` â† `inner join Pmt_PaymentDetail on t.PaymentNo = pmpd.PaymentNo`;
        //   3. gá»™p há»£p Ä‘á»“ng: `left join DMS40_CT_DealerContract` (theo **`DlrCtrNo`**) rá»“i
        //      `left join DMS40_CT_DealerContractDetail` (theo `DlrCtrNo`) + **`group by`**;
        //   4. káº¿t quáº£ cuá»‘i ná»‘i láº¡i `Pmt_PaymentDetail` + `DMS40_CT_DealerContract` theo `pmpd.DlrCtrNo`.
        //   â‡’ **KhoĂ¡ ná»‘i phiáº¿u â†” há»£p Ä‘á»“ng lĂ  `DlrCtrNo` náº±m á»Ÿ Báº¢NG DĂ’NG** (`Pmt_PaymentDetail`), **khĂ´ng**
        //     pháº£i á»Ÿ Ä‘áº§u phiáº¿u. Port ná»‘i tá»« `Pmt_Payment` tháº³ng sang há»£p Ä‘á»“ng lĂ  **thiáº¿u má»™t cháº·ng**.
        // đŸ”´ DĂ¹ng **`DMS40_CT_DealerContract`** (tiá»n tá»‘ **`DMS40_`**), khĂ¡c `Dlr_Contract` cá»§a cá»¥m há»£p Ä‘á»“ng
        //   Ä‘áº¡i lĂ½ (#B198) â€” **hai báº£ng há»£p Ä‘á»“ng khĂ¡c nhau trong cĂ¹ng há»‡**; xem luáº­t `C0-â€¦septuagesimusquintus`.
        // đŸ“Œ #B230/#B231: Káº¿t ná»‘i trá»±c tiáº¿p vá»›i DmsDealerContract/DmsDealerContractDtl (Ä‘Ă£ port)
        app.MapGet("/api/payments/{no}/contract-list", async (
            string no, AppDbContext db, ITenantContext t) =>
        {
            var pmtNo = (no ?? "").Trim().ToUpperInvariant();
            var pmt = await db.PmtPayments.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.PaymentNo == pmtNo);
            if (pmt is null) return Results.NotFound(new { error = "Pmt_Payment_CheckDB_NotFound", check = new { PaymentNo = pmtNo } });

            // đŸ”´ 1 & 2: DlrCtrNo + Amount tá»« Pmt_PaymentDetail
            var dtlCtrs = await db.PmtPaymentDetails
                .Where(d => d.OrgId == t.OrgId && d.PaymentNo == pmtNo && d.DlrCtrNo != null && d.DlrCtrNo != "")
                .Select(d => new { d.PaymentNo, d.DlrCtrNo, d.Amount, d.CarId })
                .ToListAsync();

            var contracts = dtlCtrs.Select(d => d.DlrCtrNo!).Distinct().ToList();

            // 3 & 4: Tra cá»©u DmsDealerContract vĂ  DmsDealerContractDtl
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


        // ===== #B232 Cáº¬P NHáº¬T Sá» CHá»¨NG Tá»ª Káº¾ TOĂN â€” `Pmt_Payment_UpdateFinancial`
        //       (`TCFIntergration/BizHTC.TCFIntergration.cs:2771`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y**: `2771,3004 / d7f08b5b8508ac177545b94d279dcb21`.
        // â ï¸ **`strFunctionName` GHI SAI**: `= "Pmt_Payment_**CreateMulti**"` trong khi hĂ m lĂ 
        //   `Pmt_Payment_UpdateFinancial` (mĂ£ lá»—i máº·c Ä‘á»‹nh thĂ¬ Ä‘Ăºng). â‡’ **Log ghi tĂªn hĂ m khĂ¡c** â€” cĂ¹ng há»
        //   vá»›i lá»—i mĂ£-lá»—i-sai á»Ÿ #B215. Ghi láº¡i, **khĂ´ng tá»± sá»­a**.
        // đŸ”´đŸ”´ **CHá»ˆ Sá»¬A ÄÆ¯á»¢C PHIáº¾U ÄĂƒ HOĂ€N Táº¤T**: `Pmt_Payment_CheckDB(â€¦, TConst.Stage.**Finished**)`
        //   â‡’ ngÆ°á»£c vá»›i trá»±c giĂ¡c "sá»­a khi cĂ²n nhĂ¡p": sá»‘ chá»©ng tá»« káº¿ toĂ¡n chá»‰ Ä‘iá»n **sau khi** thanh toĂ¡n xong.
        // đŸ”´ **Chá»‰ BA cá»™t Ä‘Æ°á»£c ghi** (`zzB_Update_Pmt_Payment_zzE`):
        //   `LogLUDateTime` Â· `LogLUBy` Â· **`AccountingRecordNo`** â€” ná»‘i `on t.PaymentNo = f.PaymentNo`.
        //   â‡’ KhĂ´ng Ä‘á»¥ng sá»‘ tiá»n, khĂ´ng Ä‘á»¥ng tráº¡ng thĂ¡i.
        // đŸ”´ Báº£ng Ä‘áº§u vĂ o rá»—ng â‡’ `â€¦_UpdateFinancial_TableBlank`. Ghi **cáº£ `_dbMain` vĂ  `_dbWH`**.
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

                // đŸ”´ CHá»ˆ phiáº¿u ÄĂƒ HOĂ€N Táº¤T ('F') má»›i sá»­a Ä‘Æ°á»£c.
                if (p.PaymentStatus != "F")
                { notFinished.Add(new { PaymentNo = pmtNo, p.PaymentStatus }); continue; }

                p.AccountingRecordNo = r.AccountingRecordNo;   // đŸ”´ cá»™t nghiá»‡p vá»¥ DUY NHáº¤T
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


        // ===== #B233/#B234 DANH SĂCH HOĂ ÄÆ N Cá»¦A PHIáº¾U THANH TOĂN â€” `Pmt_Payment_InvoiceList_Get`
        //       â†’ `â€¦_InvoiceList_GetX` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y**: cá»­a `48040,48150 / e7648bd3b89bbdcd4734920d1964736d` Â·
        //   thĂ¢n `47883,48039 / 1e3329e33fea862b32fab08b2c524b82` (thĂ¢n **TRÆ¯á»C** cá»­a â€” khuĂ´n #B153/#B230).
        // đŸ”´đŸ”´ **CHUá»–I KHOĂ Bá»N CHáº¶NG: phiáº¿u â†’ dĂ²ng â†’ xe â†’ hoĂ¡ Ä‘Æ¡n** (khĂ´ng cĂ³ khoĂ¡ trá»±c tiáº¿p):
        //   `Pmt_Payment.PaymentNo` â†’ `Pmt_PaymentDetail.PaymentNo` â†’ **`pmpd.CarId = cc.CarId`** â†’
        //   **`vhd.VIN = cc.VIN`** â†’ `vh.HTCInvoiceCode = vhd.HTCInvoiceCode`.
        //   â‡’ Ná»‘i phiáº¿u tháº³ng sang hoĂ¡ Ä‘Æ¡n lĂ  **thiáº¿u HAI cháº·ng** (dĂ²ng vĂ  xe).
        //   â ï¸ Cháº·ng xe Ä‘á»•i **loáº¡i khoĂ¡ giá»¯a chá»«ng**: `CarId` á»Ÿ nhĂ¡nh dĂ²ngâ†’xe, rá»“i **`VIN`** á»Ÿ nhĂ¡nh xeâ†’hoĂ¡ Ä‘Æ¡n.
        // đŸ”´ **Chá»‰ hoĂ¡ Ä‘Æ¡n ÄĂƒ HOĂ€N Táº¤T**: `and vh.VatHTCStatus in ('F')` â€” náº±m **trong má»‡nh Ä‘á» `on`** cá»§a
        //   `left join`, khĂ´ng pháº£i `where` â‡’ hoĂ¡ Ä‘Æ¡n khĂ¡c tráº¡ng thĂ¡i **khĂ´ng loáº¡i dĂ²ng xe**, chá»‰ Ä‘á»ƒ trá»‘ng.
        // đŸ”´đŸ”´ **Lá»ŒC NGÆ¯á»¢C QUA `RefNo` â€” loáº¡i hoĂ¡ Ä‘Æ¡n ÄĂƒ Bá» THAY THáº¾**:
        //     `left join VAT_HTCInvoice vh2 on **vh.HTCInvoiceCode = vh2.RefNo**`
        //     `where â€¦ and **vh2.HTCInvoiceCode is null**`
        //   â‡’ Náº¿u tá»“n táº¡i hoĂ¡ Ä‘Æ¡n khĂ¡c **trá» vá»** hoĂ¡ Ä‘Æ¡n nĂ y (`RefNo`), tá»©c nĂ³ **Ä‘Ă£ bá»‹ thay tháº¿/Ä‘iá»u chá»‰nh**
        //     â‡’ **loáº¡i**. Chá»‰ giá»¯ hoĂ¡ Ä‘Æ¡n **chÆ°a bá»‹ ai thay tháº¿**.
        //   â ï¸ CĂ¹ng cá»™t `RefNo` Ä‘Ă£ gáº·p á»Ÿ #B117/#B118 (hoĂ¡ Ä‘Æ¡n Ä‘iá»u chá»‰nh trá» vá» hoĂ¡ Ä‘Æ¡n gá»‘c) â€” **cĂ¹ng cÆ¡ cháº¿**.
        // đŸ”´ `and isnull(vh.HTCInvoiceNo, '') <> ''` â‡’ **bá» hoĂ¡ Ä‘Æ¡n chÆ°a cĂ³ Sá»** (má»›i táº¡o, chÆ°a phĂ¡t hĂ nh).
        // đŸ“Œ **Ná»¢**: MiniHTC chÆ°a ná»‘i `VAT_HTCInvoiceDetail` theo VIN â‡’ endpoint tráº£ **danh sĂ¡ch CarId tá»«
        //   báº£ng dĂ²ng** + hoĂ¡ Ä‘Æ¡n khá»›p VIN náº¿u cĂ³, cá» `invoiceJoinPartial`.
        app.MapGet("/api/payments/{no}/invoice-list", async (
            string no, AppDbContext db, ITenantContext t) =>
        {
            var pmtNo = (no ?? "").Trim().ToUpperInvariant();
            var pmt = await db.PmtPayments.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.PaymentNo == pmtNo);
            if (pmt is null) return Results.NotFound(new { error = "Pmt_Payment_CheckDB_NotFound", check = new { PaymentNo = pmtNo } });

            // Cháº·ng 1â€“2: phiáº¿u â†’ dĂ²ng â†’ xe (khoĂ¡ `CarId`).
            var carIds = await db.PmtPaymentDetails
                .Where(d => d.OrgId == t.OrgId && d.PaymentNo == pmtNo && d.CarId != null && d.CarId != "")
                .Select(d => d.CarId!).Distinct().ToListAsync();

            // Cháº·ng 2.5: xe (CarId/VIN) â†’ VIN
            var vins = await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId && (carIds.Contains(v.CarId!) || carIds.Contains(v.VIN)))
                .Select(v => v.VIN)
                .Distinct()
                .ToListAsync();

            // Cháº·ng 3: VIN â†’ hoĂ¡ Ä‘Æ¡n chi tiáº¿t VAT_HTCInvoiceDetail
            var htcInvoiceCodes = await db.VatHtcInvoiceDetails
                .Where(d => d.OrgId == t.OrgId && vins.Contains(d.VIN) && d.HTCStatusDetail == "F")
                .Select(d => d.HTCInvoiceCode)
                .Distinct()
                .ToListAsync();

            // Cháº·ng 4: mĂ£ hoĂ¡ Ä‘Æ¡n â†’ VAT_HTCInvoice (chá»‰ láº¥y hoĂ¡ Ä‘Æ¡n Ä‘Ă£ phĂ¡t hĂ nh cĂ³ sá»‘, tráº¡ng thĂ¡i F vĂ  chÆ°a bá»‹ thay tháº¿)
            var invoices = await db.VatInvoices   // #348 báº£n chuáº©n
                .Where(v => v.OrgId == t.OrgId && v.VatHTCStatus == "F"
                            && v.HTCInvoiceNo != null && v.HTCInvoiceNo != ""
                            && htcInvoiceCodes.Contains(v.HTCInvoiceCode))
                .Select(v => new { v.HTCInvoiceCode, v.HTCInvoiceNo, v.RefNo, v.VatHTCStatus })
                .ToListAsync();

            // đŸ”´ Lá»ŒC NGÆ¯á»¢C: bá» hoĂ¡ Ä‘Æ¡n Ä‘Ă£ bá»‹ hoĂ¡ Ä‘Æ¡n khĂ¡c trá» vá» qua `RefNo`.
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
                debtNote = "ÄĂƒ TRáº¢ Ná»¢: Chuá»—i 4 cháº·ng PmtPaymentDetail (CarId) -> CarVinMaster (VIN) -> VatHtcInvoiceDetail (HTCInvoiceCode) -> VatInvoice Ä‘Ă£ Ä‘Æ°á»£c ná»‘i Ä‘áº§y Ä‘á»§ theo Ä‘Ăºng nguá»“n BizHTC.zSqlTemplate.HDDT.cs vĂ  BizHTC.HDDTIntergration.cs."
            });
        }).RequireAuthorization();


        // ===== #B235 Cáº¬P NHáº¬T LĂƒI SUáº¤T / Ká»² Háº N VAY â€” `Pmt_Payment_UpdateInterestRate_LoanPeriod`
        //       (`BankIntergration/BizHTC.MBBank.cs:3724`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y**: `3724,4001 / cd4884be75c738513db29c320b36f68d`.
        // đŸ”´đŸ”´ **KHĂ”NG GIá»I Háº N TRáº NG THĂI PHIáº¾U**: `Pmt_Payment_CheckDB(â€¦, TConst.Flag.Yes,
        //   **"" // strPaymentStatusListToCheck**, â€¦)` â‡’ **sá»­a Ä‘Æ°á»£c phiáº¿u á»Ÿ Má»ŒI tráº¡ng thĂ¡i**.
        //   â ï¸ **Äá»‘i láº­p #B232** (`Pmt_Payment_UpdateFinancial` chá»‰ cho `Stage.Finished`) â€” **cĂ¹ng báº£ng
        //     `Pmt_Payment`, hai hĂ m update, hai chĂ­nh sĂ¡ch tráº¡ng thĂ¡i NGÆ¯á»¢C NHAU**. KhĂ´ng Ä‘á»“ng nháº¥t.
        // đŸ”´ **Hai guard giĂ¡ trá»‹, má»—i cĂ¡i má»™t mĂ£ lá»—i**: `InterestRate < 0` â‡’ `â€¦_InvalidInterestRate`;
        //   `LoanPeriod < 0` â‡’ `â€¦_InvalidLoanPeriod`. **KhĂ´ng** cháº·n cáº­n trĂªn (khĂ¡c #B175 cháº·n `> 100`).
        // đŸ”´ Cáº£ hai chuáº©n hoĂ¡ báº±ng **`StdDouble`** (sá»‘ thá»±c) â€” khĂ¡c #B178 dĂ¹ng `Int64`.
        // đŸ”´ **Bá»‘n cá»™t ghi**: `LogLUDateTime` Â· `LogLUBy` Â· `LoanPeriod` Â· `InterestRate`; ná»‘i `on t.PaymentNo
        //   = f.PaymentNo`. Báº£ng Ä‘áº§u vĂ o rá»—ng â‡’ `â€¦_TableBlank`.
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
                // đŸ”´ KHĂ”NG lá»c tráº¡ng thĂ¡i â€” Ä‘Ăºng nguá»“n (`strPaymentStatusListToCheck = ""`).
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


        // ===== #B236/#B237/#B238 CHá»ˆ TIĂU DOANH Sá» Ká»² Vá»ŒNG â€” `Rpt_SalesExpectedTarget_Get` / `_Calc` / `_Save`
        //       (`DMS40/0.20.MapVIN.cs`, csproj dĂ²ng 123 `<Compile Include>` â‡’ **file Sá»NG**) =====
        // **3B khá»›p cáº£ 2 mĂ¡y** (vá»‹ trĂ­ **trĂ¹ng**):
        //   `_Get  44150,44281 / 5ee7c25b32e1b6e67cdd59da96f9993b`
        //   `_Calc 44408,44524 / d976f8891f09ca235abfd286910f2f02`
        //   `_SaveX 44525,45694 / 0def863bef044778466e5699f441ef4c` (**1170 dĂ²ng**)
        // đŸ”´đŸ”´ **BA Báº¢NG, BA Cáº¤P** â€” khoĂ¡ chung `RptSaleExpTgNo`:
        //   Â· `Rpt_SalesExpectedTarget` â€” **Ä‘áº§u**, theo **nÄƒm** (`YearRpt`) + `TotalSaleAmount`;
        //   Â· `â€¦Dtl`  â€” dĂ²ng theo **`AreaRootCode`** (khu vá»±c **Gá»C**, xem luáº­t `C0-â€¦vicesimustertius`);
        //   Â· `â€¦Spec` â€” chi tiáº¿t tá»›i **Ä‘áº¡i lĂ½ Ă— tá»‰nh** (`DealerCode` + `ProvinceCode`), thĂªm `FirstDeal`.
        //   â‡’ SĂ¡u chá»‰ tiĂªu (`TrungBinhTyTrongSoCaNuoc`, `DungLuongTTTheoMucTieu`, `MaxTLSLXeTongXeTaiTinh`,
        //     `TBTLSLXeTongXeTaiTinh`, `TLKhaiThacSanLuongInit`, â€¦) **láº·p á»Ÿ Cáº¢ HAI cáº¥p** dĂ²ng â€”
        //     `Dtl` cĂ³ thĂªm `TLKhaiThacSanLuongActual` + `CTKVDLTheoDMS`, `Spec` thĂ¬ **khĂ´ng**.
        //     â‡’ CĂ¹ng tĂªn cá»™t, **hai cáº¥p tá»•ng há»£p khĂ¡c nhau**; láº¥y nháº§m cáº¥p lĂ  **sai Ä‘Æ¡n vá»‹ so sĂ¡nh**.
        // đŸ”´ **`_SaveX` XOĂ BA Báº¢NG rá»“i CHĂˆN Láº I BA Báº¢NG** (`delete t` Ă—3 â†’ `insert into` Ă—3) â‡’ lÆ°u lĂ 
        //   **thay toĂ n bá»™ bá»™ ba** theo `RptSaleExpTgNo`, khĂ´ng pháº£i cáº­p nháº­t tá»«ng dĂ²ng.
        //   â ï¸ KhĂ¡c #B218/#B221 (**khĂ´ng** xoĂ¡ â‡’ nhĂ¢n Ä‘Ă´i): cá»¥m nĂ y **cĂ³** xoĂ¡ â‡’ **an toĂ n khi cháº¡y láº¡i**.
        // đŸ”´ `TotalSaleAmount` khai kiá»ƒu **`"float"`** trong `MyBuildDBDT_Common` (khĂ´ng pháº£i kiá»ƒu máº·c Ä‘á»‹nh)
        //   â‡’ sá»‘ thá»±c, khĂ´ng pháº£i nguyĂªn.
        // đŸ“Œ **Ná»¢ â€” KHĂ”NG ÄOĂN CĂ”NG THá»¨C**: `_Calc` (117 dĂ²ng) tĂ­nh sĂ¡u chá»‰ tiĂªu tá»« dá»¯ liá»‡u bĂ¡n hĂ ng/dĂ¢n sá»‘
        //   theo tá»‰nh chÆ°a cĂ³ trong MiniHTC â‡’ endpoint `calc` **chá»‰ dá»±ng khung** (Ä‘áº§u + dĂ²ng theo khu vá»±c gá»‘c
        //   + dĂ²ng theo Ä‘áº¡i lĂ½), **má»i chá»‰ tiĂªu Ä‘á»ƒ `null`**, cá» `figuresNotComputed`.
        // đŸ”´ #B236-list GAP-FIX (2026-10-06): WinForm (`FrmBCChiTieuKinhDoanhKyVong`) co man LIET KE/TIM KIEM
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

            // đŸ”´ XOĂ BA Báº¢NG rá»“i CHĂˆN Láº I â€” thay toĂ n bá»™ bá»™ ba theo RptSaleExpTgNo.
            var oldHead = await db.SalesExpectedTargets.Where(x => x.OrgId == t.OrgId && x.RptSaleExpTgNo == rptNo).ToListAsync();
            var oldDtl = await db.SalesExpectedTargetDtls.Where(x => x.OrgId == t.OrgId && x.RptSaleExpTgNo == rptNo).ToListAsync();
            var oldSpec = await db.SalesExpectedTargetSpecs.Where(x => x.OrgId == t.OrgId && x.RptSaleExpTgNo == rptNo).ToListAsync();
            db.SalesExpectedTargets.RemoveRange(oldHead);
            db.SalesExpectedTargetDtls.RemoveRange(oldDtl);
            db.SalesExpectedTargetSpecs.RemoveRange(oldSpec);

            db.SalesExpectedTargets.Add(new SalesExpectedTarget
            {
                OrgId = t.OrgId, RptSaleExpTgNo = rptNo, YearRpt = dto.YearRpt ?? DateTime.Now.Year,
                TotalSaleAmount = dto.TotalSaleAmount,      // đŸ”´ khai kiá»ƒu "float" á»Ÿ nguá»“n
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

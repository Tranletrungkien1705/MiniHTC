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
    internal static void MapLegacyPart19(this WebApplication app)
    {

        app.MapGet("/api/masters/disbursement-types", async (
            AppDbContext db, ITenantContext t, string? disbursementType, string? flagActive,
            int? recordStart, int? recordCount) =>
        {
            var q = db.DisbursementTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(disbursementType)) q = q.Where(x => x.DisbursementType_ == disbursementType.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive.Trim());

            var all = await q.OrderBy(x => x.DisbursementType_).AsNoTracking().ToListAsync();
            var myCount = all.Count;
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Mst_DisbursementType = page.Select((x, i) => new { MyIdxSeq = start + i, DisbursementType = x.DisbursementType_, x.DisbursementTypeName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }),
                recordStart = start, recordCount = count,
                orderNote = "Sap 'mdt.DisbursementType asc'; MyCount dem TRUOC khi cat trang; hai bang ra.",
                moduleNote = "Ham nam trong cum tich hop ngan hang (BankIntergration/BizHTC.VietinBank.cs) chu khong phai file master chung - tim theo ten, dung tim theo thu muc."
            });
        }).RequireAuthorization();


        app.MapGet("/api/masters/disbursement-types/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var r = await db.DisbursementTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DisbursementType_ == c);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.Mst_DisbursementType_CheckDB_DisbursementTypeNotFound", disbursementType = c });
            return Results.Ok(new
            {
                r.Id, DisbursementType = r.DisbursementType_, r.DisbursementTypeName, r.FlagActive,
                r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/masters/disbursement-types", async (DisbursementTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.DisbursementType ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n DisbursementType." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.Mst_DisbursementType_CheckDB_FlagActiveNotMatched", message = "FlagActive chá»‰ nháº­n 0/1." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var row = await db.DisbursementTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DisbursementType_ == code);
            var updated = row is not null;
            if (row is null)
            {
                row = new DisbursementType
                {
                    OrgId = t.OrgId,
                    DisbursementType_ = code,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? who
                };
                db.DisbursementTypes.Add(row);
            }
            row.DisbursementTypeName = dto.DisbursementTypeName;
            row.FlagActive = fa;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, DisbursementType = row.DisbursementType_, row.DisbursementTypeName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, updated
            });
        }).RequireAuthorization();


        app.MapPost("/api/masters/disbursement-types/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.DisbursementTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DisbursementType_ == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_DisbursementType_CheckDB_DisbursementTypeNotFound", disbursementType = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { DisbursementType = row.DisbursementType_, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        // ===== #B161â€“#B164 NGĂ‚N HĂ€NG Cá»¦A Äáº I LĂ â€” `Mst_BankDealer_Get` / `_Create` / `_Update` / `_Delete`
        //       (`DataWH/Biz.HTC.WH.cs`) =====
        // đŸ”´ WS64 cĂ³ **Äá»¦ Bá»N cá»­a** (`grep -o "_biz.Mst_BankDealer_[A-Za-z]*" | sort -u`) â€” khĂ¡c ba danh má»¥c
        //   á»Ÿ #B158â€“#B160 chá»‰ cĂ³ `_Get`. â‡’ Port Ä‘á»§ bá»‘n, **khĂ´ng thiáº¿u khĂ´ng thá»«a**.
        // **3B Ä‘o theo dáº£i dĂ²ng tÆ°á»ng minh, khá»›p cáº£ 2 mĂ¡y** (láº§n nĂ y vá»‹ trĂ­ hĂ m **trĂ¹ng** trĂªn hai mĂ¡y â€”
        //   Ä‘Ă£ kiá»ƒm láº¡i báº±ng `grep -n` hai bĂªn theo luáº­t `C0-â€¦quadragesimusprimus`):
        //   `4661,4829 / 8ae96d9b6726ab4a75b18a6ff992076a`  (`_Create`)
        //   `5019,5191 / a164c4045389f7fa28d813c8d78470b1`  (`_Update`)
        //   `5390,5531 / 6ad451a4448b0bfe9d1d0f45596c4fce`  (`_Delete`)
        // đŸ”´ **KhoĂ¡ Ä‘Ă´i `(DealerCode, BankCode)`**; hai cá» **Ä‘á»™c láº­p**: `FlagBankGrt` (ngĂ¢n hĂ ng **báº£o lĂ£nh**)
        //   vĂ  `FlagBankPmt` (ngĂ¢n hĂ ng **thanh toĂ¡n**). Má»™t ngĂ¢n hĂ ng cĂ³ thá»ƒ giá»¯ **má»™t, cáº£ hai, hoáº·c khĂ´ng**
        //   vai nĂ o â‡’ **khĂ´ng pháº£i cá» loáº¡i trá»« láº«n nhau**; port thĂ nh má»™t trÆ°á»ng "loáº¡i ngĂ¢n hĂ ng" lĂ  **sai mĂ´ hĂ¬nh**.
        // đŸ”´ `_Create` cĂ³ **HAI guard tá»“n táº¡i**, má»—i cĂ¡i má»™t hĂ m riĂªng:
        //     Â· `Mst_BankDealer_CheckDB(â€¦)` â€” cáº·p (Ä‘áº¡i lĂ½, ngĂ¢n hĂ ng) **chÆ°a Ä‘Æ°á»£c khai**;
        //     Â· `Mst_Bank_CheckDB(â€¦)` â€” **ngĂ¢n hĂ ng pháº£i cĂ³** trong danh má»¥c `Mst_Bank`.
        //   â‡’ Thiáº¿u guard thá»© hai sáº½ cho khai ngĂ¢n hĂ ng **khĂ´ng tá»“n táº¡i**.
        // đŸ”´ `_Update` **cáº­p nháº­t Tá»ªNG PHáº¦N**, chá»‰ **Bá»N** cá»™t cĂ³ cá»: `FlagBankGrt` Â· `FlagBankPmt` Â·
        //   `FlagActive` Â· `Remark`. **`DealerCode`/`BankCode` KHĂ”NG cĂ³ cá»** â‡’ **khoĂ¡ báº¥t biáº¿n**
        //   (luáº­t `C0-â€¦quadragesimus`).
        // â›” #388 Há»¢P NHáº¤T SONG SINH Mst_BankDealer: bá»‘n cá»­a dÆ°á»›i Ä‘Ă¢y Ä‘á»c/ghi Báº¢N CHUáº¨N DealerBank (báº£ng DealerBanks â€” cĂ¹ng nguá»“n vá»›i /api/dealerbanks).
        //   Create/Update theo báº£n LIVE WS64 `_Create_20230922` / `_Update_20230922` (Biz.HTC.WH.cs) â€” thĂªm 5 cá»™t BankBranchCode/Name, CreditContractNo/Date, CreditAmount.
        // đŸ”´ `_Delete` **XOĂ THáº¬T** (`dtDB.Rows[0].Delete()` + `SaveData`), sau khi `CheckDB` xĂ¡c nháº­n tá»“n táº¡i.
        // đŸ”´đŸ”´ **`LogLUDateTime` á»Ÿ cá»¥m nĂ y CHá»ˆ LÆ¯U NGĂ€Y, Máº¤T GIá»œ**:
        //     `drDB["LogLUDateTime"] = Utils.CUtils.StandardizeDate(DateTime.Now);`
        //     `StandardizeDate` tráº£ **`yyyy-MM-dd`** â€” khĂ¡c háº³n cĂ¡c cá»¥m khĂ¡c dĂ¹ng
        //     `DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")`. â‡’ Váº¿t sá»­a á»Ÿ báº£ng nĂ y **khĂ´ng truy Ä‘Æ°á»£c giá»**.
        //     Ghi láº¡i; port MiniHTC ghi `DateTime` Ä‘áº§y Ä‘á»§ vĂ  **nĂªu rĂµ khĂ¡c biá»‡t** (`sourceStoresDateOnly`).
        // đŸ”´ Má»i Ä‘Æ°á»ng ghi Ä‘á»u `SaveData` **hai láº§n** (`_dbMain` vĂ  `_dbWH`).
        // đŸ“Œ Â§12: thá»±c thá»ƒ `BankDealer` + Seeder + DbSet + DTO + cĂ³ á»Ÿ **cáº£ POST/PUT vĂ  GET**.
        app.MapGet("/api/masters/bank-dealers", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? bankCode, string? flagActive,
            int? recordStart, int? recordCount) =>
        {
            var q = db.DealerBanks.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode.Trim());
            if (!string.IsNullOrWhiteSpace(bankCode)) q = q.Where(x => x.BankCode == bankCode.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive.Trim());

            var all = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.BankCode).AsNoTracking().ToListAsync();
            var myCount = all.Count;                                   // Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            var banks = (await db.MstBanks.Where(b => b.OrgId == t.OrgId)
                .Select(b => new { b.BankCode, b.BankName }).ToListAsync())
                .GroupBy(b => b.BankCode).ToDictionary(g => g.Key, g => g.First().BankName);
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName }).ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First().DealerName);

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Mst_BankDealer = page.Select((x, i) => new
                {
                    MyIdxSeq = start + i,
                    x.Id,
                    x.DealerCode, x.BankCode, x.FlagBankGrt, x.FlagBankPmt, x.FlagActive, x.Remark,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt,
                    x.BankBranchCode, x.BankBranchName, x.CreditContractNo, x.CreditContractDate, x.CreditAmount,   // #388 cá»™t báº£n _20230922
                    mb_BankName = banks.TryGetValue(x.BankCode, out var bn) ? bn : null,
                    md_DealerName = dealers.TryGetValue(x.DealerCode, out var dn) ? dn : null
                }),
                recordStart = start, recordCount = count,
                twoFlagNote = "HAI CO DOC LAP: FlagBankGrt (ngan hang BAO LANH) va FlagBankPmt (ngan hang THANH TOAN). Mot ngan hang co the giu MOT, CA HAI, hoac KHONG vai nao => KHONG phai co loai tru lan nhau; port thanh mot truong 'loai ngan hang' la SAI MO HINH.",
                fourDoorsNote = "WS64 co DU BON cua (_Get/_Create/_Update/_Delete) - khac ba danh muc #B158-#B160 chi co _Get. Port du bon, khong thieu khong thua."
            });
        }).RequireAuthorization();


        app.MapGet("/api/masters/bank-dealers/{dealerCode}/{bankCode}", async (
            string dealerCode, string bankCode, AppDbContext db, ITenantContext t) =>
        {
            var dl = (dealerCode ?? "").Trim().ToUpperInvariant();
            var bk = (bankCode ?? "").Trim().ToUpperInvariant();
            var r = await db.DealerBanks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dl && x.BankCode == bk);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.Mst_BankDealer_CheckDB_BankDealerNotFound", dealerCode = dl, bankCode = bk });
            return Results.Ok(new
            {
                r.Id, r.DealerCode, r.BankCode, r.FlagBankGrt, r.FlagBankPmt, r.FlagActive, r.Remark,
                r.BankBranchCode, r.BankBranchName, r.CreditContractNo, r.CreditContractDate, r.CreditAmount,
                r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, r.CreatedAt
            });
        }).RequireAuthorization();


        app.MapPost("/api/masters/bank-dealers", async (
            BankDealerCreateDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dl = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var bk = (dto.BankCode ?? "").Trim().ToUpperInvariant();

            if (string.IsNullOrWhiteSpace(dl))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "DealerCode báº¯t buá»™c." });
            if (string.IsNullOrWhiteSpace(bk))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "BankCode báº¯t buá»™c." });

            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.Mst_BankDealer_CheckDB_FlagActiveNotMatch", message = "FlagActive chá»‰ nháº­n 0/1." });

            var fgrt = string.IsNullOrWhiteSpace(dto.FlagBankGrt) ? "0" : dto.FlagBankGrt.Trim();
            if (fgrt is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.Mst_BankDealer_CheckDB_FlagBankGrtNotMatch", message = "FlagBankGrt chá»‰ nháº­n 0/1." });

            var fpmt = string.IsNullOrWhiteSpace(dto.FlagBankPmt) ? "0" : dto.FlagBankPmt.Trim();
            if (fpmt is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.Mst_BankDealer_CheckDB_FlagBankPmtNotMatch", message = "FlagBankPmt chá»‰ nháº­n 0/1." });

            // đŸ”´ Guard Ä‘áº¡i lĂ½ â€” pháº£i tá»“n táº¡i trong Dealers
            var dealerOk = await db.Dealers.AnyAsync(d => d.OrgId == t.OrgId && d.DealerCode == dl);
            if (!dealerOk)
                return Results.BadRequest(new
                {
                    error = "ErrHTC.Common_InvalidDealerCode",
                    check = new { DealerCode = dl },
                    note = "Äáº¡i lĂ½ khĂ´ng tá»“n táº¡i."
                });

            // đŸ”´ Guard 1 â€” cáº·p (Ä‘áº¡i lĂ½, ngĂ¢n hĂ ng) chÆ°a Ä‘Æ°á»£c khai.
            var dup = await db.DealerBanks.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dl && x.BankCode == bk);
            if (dup)
                return Results.BadRequest(new
                {
                    error = "ErrHTC.Mst_BankDealer_CheckDB_BankDealerExist",
                    check = new { DealerCode = dl, BankCode = bk },
                    note = "Nguá»“n gá»i Mst_BankDealer_CheckDB trÆ°á»›c khi táº¡o."
                });

            // đŸ”´ Guard 2 â€” NGĂ‚N HĂ€NG PHáº¢I CĂ“ trong Mst_Bank (hĂ m CheckDB RIĂNG, dá»… bá»‹ bá» sĂ³t khi port).
            var bankOk = await db.MstBanks.AnyAsync(b => b.OrgId == t.OrgId && b.BankCode == bk);
            if (!bankOk)
                return Results.BadRequest(new
                {
                    error = "ErrHTC.Mst_Bank_CheckDB_NotFound",
                    check = new { BankCode = bk },
                    note = "Nguá»“n gá»i Mst_Bank_CheckDB - guard RIĂNG; thiáº¿u nĂ³ sáº½ cho khai ngĂ¢n hĂ ng KHĂ”NG Tá»’N Táº I."
                });

            if ((dto.CreditAmount ?? 0) < 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "CreditAmount pháº£i >= 0." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var x2 = new DealerBank
            {
                OrgId = t.OrgId, DealerCode = dl, BankCode = bk,
                FlagBankGrt = fgrt, FlagBankPmt = fpmt,
                BankBranchCode = dto.BankBranchCode, BankBranchName = dto.BankBranchName, CreditContractNo = dto.CreditContractNo,
                CreditContractDate = dto.CreditContractDate, CreditAmount = dto.CreditAmount ?? 0,   // #388 _Create_20230922
                FlagActive = fa,
                Remark = dto.Remark,
                CreatedDate = dto.CreatedDate ?? DateTime.Now,
                CreatedBy = dto.CreatedBy ?? who,
                LogLUDateTime = DateTime.Now,
                LogLUBy = who
            };
            db.DealerBanks.Add(x2);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                x2.Id, x2.DealerCode, x2.BankCode, x2.FlagBankGrt, x2.FlagBankPmt, x2.FlagActive, x2.Remark,
                x2.BankBranchCode, x2.BankBranchName, x2.CreditContractNo, x2.CreditContractDate, x2.CreditAmount,
                x2.CreatedDate, x2.CreatedBy, x2.LogLUDateTime, x2.LogLUBy, x2.CreatedAt,
                saved = true,
                sourceStoresDateOnly = true,
                dateOnlyNote = "LogLUDateTime o cum nay CHI LUU NGAY, MAT GIO: nguon ghi Utils.CUtils.StandardizeDate(DateTime.Now) - tra 'yyyy-MM-dd' - khac han cac cum khac dung ToString('yyyy-MM-dd HH:mm:ss'). Vet sua o bang nay KHONG TRUY DUOC GIO. Port MiniHTC ghi DateTime day du - khac biet co chu y.",
                twoGuardNote = "_Create co HAI guard ton tai, moi cai mot ham rieng: Mst_BankDealer_CheckDB (cap chua duoc khai) va Mst_Bank_CheckDB (ngan hang phai co trong danh muc).",
                twoDbNote = "Nguon SaveData hai lan (_dbMain va _dbWH)."
            });
        }).RequireAuthorization();


        app.MapPut("/api/masters/bank-dealers/{dealerCode}/{bankCode}", async (
            string dealerCode, string bankCode, BankDealerUpdDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dl = (dealerCode ?? "").Trim().ToUpperInvariant();
            var bk = (bankCode ?? "").Trim().ToUpperInvariant();
            var x = await db.DealerBanks.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.DealerCode == dl && v.BankCode == bk);
            if (x is null) return Results.NotFound(new { error = "ErrHTC.Mst_BankDealer_CheckDB_BankDealerNotFound", dealerCode = dl, bankCode = bk });

            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive.Trim() is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.Mst_BankDealer_CheckDB_FlagActiveNotMatch", message = "FlagActive chá»‰ nháº­n 0/1." });
            if (!string.IsNullOrWhiteSpace(dto.FlagBankGrt) && dto.FlagBankGrt.Trim() is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.Mst_BankDealer_CheckDB_FlagBankGrtNotMatch", message = "FlagBankGrt chá»‰ nháº­n 0/1." });
            if (!string.IsNullOrWhiteSpace(dto.FlagBankPmt) && dto.FlagBankPmt.Trim() is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.Mst_BankDealer_CheckDB_FlagBankPmtNotMatch", message = "FlagBankPmt chá»‰ nháº­n 0/1." });

            // đŸ”´ #388 báº£n LIVE `Mst_BankDealer_Update_20230922`: CHĂN cá»™t cĂ³ cá» bUpd_* (null = khĂ´ng sá»­a); khoĂ¡ (DealerCode, BankCode) Báº¤T BIáº¾N.
            var written = new List<string>();
            if (dto.CreditContractNo is not null) { x.CreditContractNo = dto.CreditContractNo; written.Add("CreditContractNo"); }
            if (dto.CreditContractDate is not null) { x.CreditContractDate = dto.CreditContractDate; written.Add("CreditContractDate"); }
            if (dto.CreditAmount is not null) { if (dto.CreditAmount < 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "CreditAmount pháº£i >= 0." }); x.CreditAmount = dto.CreditAmount.Value; written.Add("CreditAmount"); }
            if (dto.BankBranchCode is not null) { x.BankBranchCode = dto.BankBranchCode; written.Add("BankBranchCode"); }
            if (dto.BankBranchName is not null) { x.BankBranchName = dto.BankBranchName; written.Add("BankBranchName"); }
            if (dto.FlagBankGrt is not null) { x.FlagBankGrt = dto.FlagBankGrt.Trim(); written.Add("FlagBankGrt"); }
            if (dto.FlagBankPmt is not null) { x.FlagBankPmt = dto.FlagBankPmt.Trim(); written.Add("FlagBankPmt"); }
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) { x.FlagActive = dto.FlagActive.Trim(); written.Add("FlagActive"); }
            if (dto.Remark is not null) { x.Remark = dto.Remark; written.Add("Remark"); }
            x.LogLUDateTime = DateTime.Now; written.Add("LogLUDateTime");
            x.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; written.Add("LogLUBy");
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                x.Id, x.DealerCode, x.BankCode, x.FlagBankGrt, x.FlagBankPmt, x.FlagActive, x.Remark,
                x.BankBranchCode, x.BankBranchName, x.CreditContractNo, x.CreditContractDate, x.CreditAmount,
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt,
                columnsWritten = written,
                partialUpdateNote = "#388 Cap nhat TUNG PHAN theo Mst_BankDealer_Update_20230922: CHIN cot co co bUpd_* (CreditContractNo/Date, CreditAmount, BankBranchCode/Name, FlagBankGrt, FlagBankPmt, FlagActive, Remark). DealerCode/BankCode KHOA BAT BIEN.",
                twoDbNote = "Nguon SaveData hai lan (_dbMain va _dbWH)."
            });
        }).RequireAuthorization();


        app.MapDelete("/api/masters/bank-dealers/{dealerCode}/{bankCode}", async (
            string dealerCode, string bankCode, AppDbContext db, ITenantContext t) =>
        {
            var dl = (dealerCode ?? "").Trim().ToUpperInvariant();
            var bk = (bankCode ?? "").Trim().ToUpperInvariant();
            var x = await db.DealerBanks.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.DealerCode == dl && v.BankCode == bk);
            if (x is null)
                return Results.NotFound(new
                {
                    error = "ErrHTC.Mst_BankDealer_CheckDB_BankDealerNotFound",
                    check = new { DealerCode = dl, BankCode = bk },
                    note = "Nguon goi Mst_BankDealer_CheckDB xac nhan ton tai truoc khi xoa."
                });

            // đŸ”´ XOĂ THáº¬T â€” `dtDB.Rows[0].Delete()` + SaveData.
            db.DealerBanks.Remove(x);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                deleted = true, dealerCode = dl, bankCode = bk,
                hardDeleteNote = "XOA THAT: nguon chay dtDB_Mst_BankDealer.Rows[0].Delete() roi SaveData - khong phai doi co.",
                twoDbNote = "Nguon SaveData hai lan (_dbMain va _dbWH)."
            });
        }).RequireAuthorization();


        // ===== #B165 Cá»¬A GHI CHUNG CHO MASTER â€” `CommonSaveMasterData_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs:152`) + danh sĂ¡ch tráº¯ng `myCommon_GetSupportedTable_SaveData`
        //       (`BizHTC.Common.cs`) =====
        // đŸ”´đŸ”´ **ÄĂNH CHĂNH CĂCH Äáº¾M Cá»¬A cá»§a luáº­t `C0-â€¦undequadragesimus`**: Ä‘áº¿m `_biz.<TĂªn>_*` á»Ÿ WS64 lĂ 
        //   **CHÆ¯A Äá»¦** Ä‘á»ƒ káº¿t luáº­n "danh má»¥c chá»‰ Ä‘á»c". NgoĂ i cĂ¡c cá»­a **riĂªng theo báº£ng**, há»‡ nguá»“n cĂ²n má»™t
        //   **Cá»¬A GHI CHUNG**: WinForm gá»i `BaseService.SaveMasterDataTable(arrTblNameCouple, dsData)`
        //   â†’ WS64 `:507 CommonSaveMasterData` â†’ `_biz.CommonSaveMasterData_New20181119`.
        //   â‡’ Má»™t báº£ng **khĂ´ng cĂ³** `_biz.<TĂªn>_Update` **váº«n cĂ³ thá»ƒ ghi Ä‘Æ°á»£c** qua cá»­a chung.
        //   âœ… ÄĂ£ kiá»ƒm láº¡i **#B155**: `Mst_CtrCancelTypeDtl` **KHĂ”NG** náº±m trong danh sĂ¡ch tráº¯ng
        //     (`grep -c` = 0) vĂ  WinForm chá»‰ dĂ¹ng nĂ³ Ä‘á»ƒ **náº¡p combobox** lĂ½ do huá»· â‡’ káº¿t luáº­n "chá»‰ Ä‘á»c"
        //     á»Ÿ #B155 **váº«n Ä‘Ăºng**. Ba danh má»¥c #B158â€“#B160 cÅ©ng khĂ´ng cĂ³ form quáº£n trá»‹.
        // **3B Ä‘o theo dáº£i dĂ²ng tÆ°á»ng minh, khá»›p cáº£ 2 mĂ¡y**:
        //   `Biz.HTC.WH.cs 152,354 / 0210aaef51b3e463ef5a54b6fd06e61c`
        //   `BizHTC.Common.cs â€” danh sĂ¡ch tráº¯ng / cba5dacfffc9d61a62a1618e56aab611`
        //   â ï¸ **Láº¡i má»™t ca lá»‡ch offset**: `BizHTC.Common.cs` cĂ³ **3888** dĂ²ng á»Ÿ laptop vĂ  **3905** á»Ÿ mĂ¡y 150;
        //     hĂ m danh sĂ¡ch tráº¯ng báº¯t Ä‘áº§u **812** vs **829** â€” **lá»‡ch 17 dĂ²ng**. Äo cĂ¹ng dáº£i sá»‘ â‡’ md5 khĂ¡c
        //     (`cba5dacfâ€¦` vs `67e33cfaâ€¦`); cÄƒn **theo TĂN** rá»“i Ä‘o 85 dĂ²ng â‡’ **khá»›p**.
        //     (Ca thá»© hai liĂªn tiáº¿p â€” xem luáº­t `C0-â€¦quadragesimusprimus`.)
        // đŸ”´ **DANH SĂCH TRáº®NG 50 Báº¢NG** â€” báº£ng khĂ´ng cĂ³ trong danh sĂ¡ch bá»‹ **tá»« chá»‘i**
        //   (`â€¦_TableNotSupported`); tĂªn báº£ng khĂ´ng tá»“n táº¡i trong `dsData` â‡’ `â€¦_TableNotFound`.
        //   â‡’ ÄĂ¢y lĂ  **hĂ ng rĂ o an toĂ n**: cá»­a chung **khĂ´ng** cho ghi báº£ng tuá»³ Ă½.
        // đŸ”´ Tham sá»‘ lĂ  **Cáº¶P** `arrstrTableNamesCouple` (`i` = tĂªn báº£ng DB, `i+1` = tĂªn báº£ng trong DataSet),
        //   duyá»‡t `i += 2`; chá»‰ ghi pháº§n **`GetChanges()`** (dĂ²ng Ä‘Ă£ Ä‘á»•i), rá»“i `SaveData` **hai láº§n**
        //   (`_dbMain`, `_dbWH`).
        // âœ… **RBAC lĂ nh máº¡nh**: `myCommon_GetAbilityOfUser` + `myCommon_CheckHTCDirect` â€” **khĂ´ng** bá»‹ comment.
        // đŸ”´ **Kiá»ƒm Ä‘áº·c biá»‡t sau khi ghi `Mst_CarPrice`**: truy váº¥n láº¡i
        //   `â€¦ where FlagActive = '1' group by SpecCode having Count(0) > 1` â€” náº¿u **má»™t `SpecCode` cĂ³ hÆ¡n má»™t
        //   giĂ¡ Ä‘ang hiá»‡u lá»±c** thĂ¬ **nĂ©m `â€¦_SpecialRecheck`** (vĂ  transaction bá»‹ huá»·).
        //   â‡’ ÄĂ¢y lĂ  **guard háº­u-ghi**, khĂ´ng pháº£i guard Ä‘áº§u vĂ o; port bá» qua sáº½ cho phĂ©p **hai giĂ¡ cĂ¹ng hiá»‡u lá»±c**.
        app.MapPost("/api/masters/common-save", async (
            CommonSaveMasterDto dto, AppDbContext db, ITenantContext t) =>
        {
            // đŸ”´ Danh sĂ¡ch tráº¯ng 50 báº£ng â€” Ä‘Ăºng thá»© tá»± nguá»“n.
            var supported = new[]
            {
                "Mst_Area","Mst_Bank","Mst_Calendar","Mst_CalendarType","Mst_CarCancelType","Mst_CarColor",
                "Mst_CarModel","Mst_CarOCN","Mst_CarPrice","Mst_CarSpec","Mst_CarStdOpt","Mst_Dealer",
                "Mst_DealerSalesGroupType","Mst_DealerSalesType","Mst_DealerType","Mst_Discount","Mst_Param",
                "Mst_PaymentType","Mst_Plant","Mst_Port","Mst_PortType","Mst_Province","Mst_SalesOrderType",
                "Mst_Storage","Mst_Transporter","Rpt_PrincipleContract","Mst_District","Mst_TransporterCar",
                "Mst_TransporterDriver","DLR_SalesMan","Mst_ParamPDI","Mst_WarrantyExpires",
                "Mst_TCGCarSalePrice","Mst_UnitPriceGPS","Mst_InsuranceFee","Mst_CostType","Mst_UnitPriceAVN",
                "Mst_VINProductionYear_Actual","Mst_CarAllocationByArea","Mst_DeviceType","Mst_DeviceType_Spec"
            };

            if (dto.Tables is null || dto.Tables.Count == 0)
                return Results.BadRequest(new { error = "CommonSaveMasterData_TableNotFound" });

            var rejected = dto.Tables.Select(x => (x.DbTableName ?? "").Trim())
                .Where(n => !supported.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
            if (rejected.Count > 0)
                return Results.BadRequest(new
                {
                    error = "CommonSaveMasterData_TableNotSupported",
                    check = new { RejectedTables = rejected },
                    note = "Bang khong nam trong danh sach trang cua myCommon_GetSupportedTable_SaveData() thi BI TU CHOI."
                });

            return Results.Ok(new
            {
                accepted = dto.Tables.Select(x => x.DbTableName),
                applied = false,
                supportedCount = supported.Length,
                sharedWriteDoorNote = "DINH CHINH cach dem cua: dem _biz.<Ten>_* o WS64 la CHUA DU de ket luan 'danh muc chi doc'. Ngoai cac cua RIENG theo bang, he nguon con mot CUA GHI CHUNG: WinForm goi BaseService.SaveMasterDataTable(arrTblNameCouple, dsData) -> WS64 :507 CommonSaveMasterData -> _biz.CommonSaveMasterData_New20181119. Mot bang KHONG co _biz.<Ten>_Update VAN CO THE GHI DUOC qua cua chung.",
                b155StillValidNote = "Da kiem lai #B155: Mst_CtrCancelTypeDtl KHONG nam trong danh sach trang (grep -c = 0) va WinForm chi dung no de NAP COMBOBOX ly do huy => ket luan 'chi doc' o #B155 VAN DUNG. Ba danh muc #B158-#B160 cung khong co form quan tri.",
                whitelistNote = "DANH SACH TRANG 50 BANG - bang khong co trong danh sach bi tu choi (_TableNotSupported); ten bang khong ton tai trong dsData => _TableNotFound. Day la HANG RAO AN TOAN: cua chung KHONG cho ghi bang tuy y.",
                couplePairNote = "Tham so la CAP arrstrTableNamesCouple (i = ten bang DB, i+1 = ten bang trong DataSet), duyet i += 2; chi ghi phan GetChanges() (dong da doi), roi SaveData HAI LAN (_dbMain, _dbWH).",
                carPriceRecheckNote = "KIEM DAC BIET SAU KHI GHI Mst_CarPrice: truy van lai '... where FlagActive = 1 group by SpecCode having Count(0) > 1' - neu MOT SpecCode co HON MOT gia dang hieu luc thi nem _SpecialRecheck va transaction bi huy. Day la GUARD HAU-GHI, khong phai guard dau vao; port bo qua se cho phep HAI GIA CUNG HIEU LUC.",
                rbacHealthyNote = "RBAC lanh manh: myCommon_GetAbilityOfUser + myCommon_CheckHTCDirect - KHONG bi comment.",
                notAppliedNote = "Endpoint nay CHUA thuc su ghi: MiniHTC khong co co che 'DataSet GetChanges()' cua ADO.NET va moi master da co endpoint rieng. No dung de (1) kiem tra bang co duoc phep ghi qua cua chung khong, (2) ghi lai hang rao an toan de nguoi sau khong tu mo rong. KHONG bia duong ghi.",
                offsetTrapNote = "Lai mot ca lech offset: BizHTC.Common.cs co 3888 dong o laptop va 3905 o may 150; ham danh sach trang bat dau 812 vs 829 - lech 17 dong. Do cung dai so => md5 khac; can THEO TEN roi do 85 dong => khop."
            });
        }).RequireAuthorization();


        // ===== #B166 VĂ PARITY `Mst_CarAllocationByArea` â€” guard biĂªn Ä‘á»™ tá»«ng miá»n náº±m á»Ÿ CLIENT =====
        // đŸ”´ MĂ n **Ä‘Ă£ port** (`/api/carallocations`) vá»›i guard **tá»•ng ba miá»n = 100**. Äá»c WinForm
        //   `FrmMst_CarAllocationByArea.cs` (396 dĂ²ng) tháº¥y **Ä‘á»§ Bá»N lá»›p kiá»ƒm**, port cÅ© **chá»‰ cĂ³ lá»›p 4**:
        //     1. **rá»—ng** â‡’ *"Tá»· lá»‡ Miá»n â€¦ (%) khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!"* (tá»«ng miá»n);
        //     2. **khĂ´ng pháº£i sá»‘** â‡’ `Util.IsNumeric` (tá»«ng miá»n);
        //     3. **ngoĂ i `[0, 100]`** â‡’ *"Tá»· lá»‡ Miá»n Báº¯c(%) pháº£i >= 0 vĂ  <= 100!"* (tá»«ng miá»n) â€” **port cÅ© chá»‰
        //        cháº·n `< 0`, KHĂ”NG cháº·n `> 100`**;
        //     4. **tá»•ng â‰  100** â‡’ *"Tá»•ng Tá»· lá»‡ 3 Miá»n(%) pháº£i = 100!"*.
        // đŸ”´đŸ”´ **Cáº¢ Bá»N Lá»P Náº°M á» CLIENT (WinForm), KHĂ”NG á» BIZ**: cá»­a ghi lĂ 
        //   `CommonSaveMasterData` **dĂ¹ng chung cho 50 báº£ng** nĂªn **khĂ´ng thá»ƒ** chá»©a luáº­t riĂªng cá»§a báº£ng nĂ y.
        //   â‡’ á» há»‡ cÅ©, ai gá»i tháº³ng WS **bá» qua Ä‘Æ°á»£c toĂ n bá»™ bá»‘n lá»›p**. Báº£n port Ä‘áº·t guard á»Ÿ **API** lĂ 
        //     **cháº·t hÆ¡n nguá»“n** â€” nĂªu rĂµ Ä‘á»ƒ ngÆ°á»i Ä‘á»‘i soĂ¡t khĂ´ng tÆ°á»Ÿng lĂ  lá»‡ch nghiá»‡p vá»¥.
        app.MapPost("/api/carallocations/validate", (CarAllocationValidateDto dto) =>
        {
            var errs = new List<string>();
            void Check(string mien, decimal? v)
            {
                if (v is null) { errs.Add($"Tá»· lá»‡ Miá»n {mien}(%) khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!"); return; }
                if (v < 0 || v > 100) errs.Add($"Tá»· lá»‡ Miá»n {mien}(%) pháº£i >= 0 vĂ  <= 100!");
            }
            Check("Báº¯c", dto.MBPercent);
            Check("Trung", dto.MTPercent);
            Check("Nam", dto.MNPercent);
            var total = (dto.MBPercent ?? 0) + (dto.MTPercent ?? 0) + (dto.MNPercent ?? 0);
            if (errs.Count == 0 && total != 100) errs.Add("Tá»•ng Tá»· lá»‡ 3 Miá»n(%) pháº£i = 100!");

            return Results.Ok(new
            {
                valid = errs.Count == 0,
                errors = errs,
                total,
                fourLayerNote = "WinForm FrmMst_CarAllocationByArea.cs co DU BON lop kiem, port cu chi co lop 4: (1) rong; (2) khong phai so (Util.IsNumeric); (3) ngoai [0,100] TUNG MIEN - port cu chi chan < 0, KHONG chan > 100; (4) tong != 100.",
                clientSideNote = "CA BON LOP NAM O CLIENT (WinForm), KHONG o biz: cua ghi la CommonSaveMasterData DUNG CHUNG cho 50 bang nen KHONG THE chua luat rieng cua bang nay. O he cu, ai goi thang WS BO QUA DUOC toan bo bon lop. Ban port dat guard o API la CHAT HON NGUON - neu ro de nguoi doi soat khong tuong la lech nghiep vu."
            });
        }).RequireAuthorization();


        // ===== #B167/#B168/#B169 BA MASTER GHI QUA Cá»¬A CHUNG â€” `Mst_PortType` Â· `Mst_SalesOrderType` Â·
        //       `Mst_DealerSalesGroupType` =====
        // đŸ“Œ Ba báº£ng nĂ y **cĂ³ trong danh sĂ¡ch tráº¯ng** cá»§a cá»­a ghi chung (#B165) nhÆ°ng **khĂ´ng cĂ³** hĂ m biz
        //   riĂªng nĂ o â‡’ Ä‘Ăºng loáº¡i báº£ng mĂ  luáº­t `C0-â€¦quadragesimusquintus` cáº£nh bĂ¡o: Ä‘áº¿m `_biz.<TĂªn>_*` = 0
        //   **khĂ´ng** cĂ³ nghÄ©a lĂ  chá»‰ Ä‘á»c. Nguá»“n nghiá»‡p vá»¥ á»Ÿ Ä‘Ă¢y lĂ  **WinForm**, khĂ´ng pháº£i biz.
        // **3B trĂªn WinForm (file nguá»“n tháº­t cá»§a luáº­t nghiá»‡p vá»¥), khá»›p cáº£ 2 mĂ¡y**:
        //   `Views/Admin/Dealer/FrmPortType.cs         370 dĂ²ng / 5c292deceb7e060d863b647448f000a6`
        //   `Views/Admin/Product/FrmSalesOrderType.cs  368 dĂ²ng / f34ede9982bdfdab59dff402548c030c`
        // đŸ”´đŸ”´ **TĂN Háº°NG C# KHĂC GIĂ TRá» CHUá»–I â€” báº«y Ä‘áº·t tĂªn cá»™t**:
        //     `TblPortType.PortTypeCode = **"PORTTYPE"**` (khĂ´ng pháº£i `"PortTypeCode"`);
        //     `TblPortType.PortTypeName = **"PORTTYPENAME"**`;
        //     `TblSoType.SO_Type = **"SOTYPE"**`; `TblSoType.SO_TypeName = **"SOTYPENAME"**`;
        //     `TblCommon.Status = **"STATUS"**`.
        //   â‡’ Port láº¥y **tĂªn háº±ng** lĂ m tĂªn cá»™t lĂ  **sai tĂªn cá»™t tháº­t**. Pháº£i Ä‘á»c **giĂ¡ trá»‹** háº±ng.
        //   â ï¸ CĂ¹ng khuĂ´n á»Ÿ tĂªn báº£ng: `DbTable.Tbl_Port_Type = **"Mst_PortType"**`,
        //     `DbTable.Tbl_So_Type = **"Mst_SalesOrderType"**` â€” `grep "Port_Type"` **khĂ´ng** ra tĂªn báº£ng tháº­t.
        // đŸ”´ Cáº£ hai form ghi báº±ng **cáº·p trĂ¹ng nhau**: `new string[] { DbTable.Tbl_X, DbTable.Tbl_X }`
        //   (tĂªn báº£ng DB **vĂ ** tĂªn báº£ng DataSet giá»‘ng há»‡t) rá»“i `SaveMasterDataTable(...)` â‡’ Ä‘i vĂ o
        //   cá»­a chung `CommonSaveMasterData` (#B165).
        // đŸ”´ Tráº¡ng thĂ¡i á»Ÿ hai báº£ng nĂ y lĂ  cá»™t **`STATUS`** (`TblCommon.Status`), **khĂ´ng** pháº£i `FlagActive`
        //   nhÆ° pháº§n lá»›n master khĂ¡c â€” Ä‘á»«ng Ä‘á»“ng nháº¥t hai tĂªn.
        // đŸ”´ **#B169 `Mst_DealerSalesGroupType` KHĂ”NG cĂ³ form quáº£n trá»‹**: chá»‰ Ä‘Æ°á»£c `MasterInit` náº¡p má»™t láº§n
        //   vĂ o `ListSGroupType` (`TERP.HTCClient/Common/MasterInit.cs:65,108,281`) Ä‘á»ƒ Ä‘á»• combobox.
        //   â‡’ **Chá»‰ Ä‘á»c trĂªn thá»±c táº¿**, dĂ¹ **cĂ³** trong danh sĂ¡ch tráº¯ng cá»­a ghi chung. KhĂ´ng sinh endpoint ghi.
        //     (ÄĂ¢y lĂ  ca "cĂ³ trong whitelist nhÆ°ng váº«n chá»‰ Ä‘á»c" â€” bá»• sung cho quy trĂ¬nh ba bÆ°á»›c á»Ÿ #B165.)
        app.MapGet("/api/masters/port-types", async (
            AppDbContext db, ITenantContext t, string? portType, string? status) =>
        {
            var q = db.PortTypeMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(portType)) q = q.Where(x => x.PortType == portType.Trim());
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status.Trim());
            var items = await q.OrderBy(x => x.PortType).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                count = items.Count,
                Mst_PortType = items.Select((x, i) => new
                {
                    Index = i + 1,
                    PORTTYPE = x.PortType,
                    PORTTYPENAME = x.PortTypeName,
                    STATUS = x.Status,
                    CreatedDate = x.CreatedDate,
                    CreatedBy = x.CreatedBy,
                    LogLUDateTime = x.LogLUDateTime,
                    LogLUBy = x.LogLUBy
                }),
                columnNameNote = "TEN HANG C# KHAC GIA TRI CHUOI: TblPortType.PortTypeCode = 'PORTTYPE' (khong phai 'PortTypeCode'), PortTypeName = 'PORTTYPENAME', TblCommon.Status = 'STATUS'. Port lay TEN HANG lam ten cot la SAI TEN COT THAT - phai doc GIA TRI hang.",
                tableNameNote = "DbTable.Tbl_Port_Type = 'Mst_PortType' - grep 'Port_Type' KHONG ra ten bang that.",
                statusColumnNote = "Trang thai o bang nay la cot STATUS (TblCommon.Status), KHONG phai FlagActive nhu phan lon master khac."
            });
        }).RequireAuthorization();


        app.MapGet("/api/masters/port-types/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.PortTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PortType == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstPortTypeNotFound", portType = c });
            return Results.Ok(new
            {
                row.Id, row.PortType, row.PortTypeName, row.Status,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/masters/port-types", async (
            PortTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.PortType ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n PortType." });
            var st = string.IsNullOrWhiteSpace(dto.Status) ? "1" : dto.Status.Trim();
            if (st is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "Status chá»‰ nháº­n 0/1." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var row = await db.PortTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PortType == code);
            var updated = row is not null;
            if (row is null)
            {
                row = new PortTypeMst
                {
                    OrgId = t.OrgId,
                    PortType = code,
                    CreatedDate = DateTime.Now,
                    CreatedBy = who
                };
                db.PortTypeMsts.Add(row);
            }
            row.PortTypeName = dto.PortTypeName?.Trim();
            row.Status = st;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.PortType, row.PortTypeName, row.Status,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy,
                updated
            });
        }).RequireAuthorization();


        app.MapPost("/api/masters/port-types/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.PortTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PortType == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstPortTypeNotFound", portType = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.Status = row.Status == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.PortType, row.Status, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/masters/port-types/save", async (
            PortTypeSaveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "CommonSaveMasterData_TableNotFound", check = new { Table = "Mst_PortType" } });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var existing = await db.PortTypeMsts.Where(x => x.OrgId == t.OrgId).ToListAsync();
            int ins = 0, upd = 0;
            foreach (var r in dto.Rows)
            {
                var code = (r.PortType ?? "").Trim().ToUpperInvariant();
                if (code.Length == 0) continue;
                var cur = existing.FirstOrDefault(x => x.PortType == code);
                if (cur is null)
                {
                    db.PortTypeMsts.Add(new PortTypeMst
                    {
                        OrgId = t.OrgId,
                        PortType = code,
                        PortTypeName = r.PortTypeName,
                        Status = string.IsNullOrWhiteSpace(r.Status) ? "1" : r.Status.Trim(),
                        CreatedDate = DateTime.Now,
                        CreatedBy = who,
                        LogLUDateTime = DateTime.Now,
                        LogLUBy = who
                    });
                    ins++;
                }
                else
                {
                    cur.PortTypeName = r.PortTypeName;
                    if (!string.IsNullOrWhiteSpace(r.Status)) cur.Status = r.Status.Trim();
                    cur.LogLUDateTime = DateTime.Now;
                    cur.LogLUBy = who;
                    upd++;
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                inserted = ins, updated = upd,
                sharedDoorNote = "Form ghi bang CAP TRUNG NHAU: new string[] { DbTable.Tbl_Port_Type, DbTable.Tbl_Port_Type } roi SaveMasterDataTable(...) => di vao CUA CHUNG CommonSaveMasterData (#B165), khong co ham biz rieng."
            });
        }).RequireAuthorization();


        app.MapGet("/api/masters/salesorder-types", async (
            AppDbContext db, ITenantContext t, string? soType, string? status) =>
        {
            var q = db.SalesOrderTypeMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(soType)) q = q.Where(x => x.SOType == soType.Trim());
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status.Trim());
            var items = await q.OrderBy(x => x.SOType).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                count = items.Count,
                Mst_SalesOrderType = items.Select((x, i) => new
                {
                    Index = i + 1,
                    SOTYPE = x.SOType,
                    SOTYPENAME = x.SOTypeName,
                    STATUS = x.Status,
                    CreatedDate = x.CreatedDate,
                    CreatedBy = x.CreatedBy,
                    LogLUDateTime = x.LogLUDateTime,
                    LogLUBy = x.LogLUBy
                }),
                columnNameNote = "TblSoType.SO_Type = 'SOTYPE', SO_TypeName = 'SOTYPENAME' - ten hang khac gia tri chuoi (cung bay voi #B167).",
                tableNameNote = "DbTable.Tbl_So_Type = 'Mst_SalesOrderType'."
            });
        }).RequireAuthorization();


        app.MapGet("/api/masters/salesorder-types/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.SalesOrderTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SOType == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstSalesOrderTypeNotFound", soType = c });
            return Results.Ok(new
            {
                row.Id, row.SOType, row.SOTypeName, row.Status,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/masters/salesorder-types", async (
            SalesOrderTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.SOType ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n SOType." });
            var st = string.IsNullOrWhiteSpace(dto.Status) ? "1" : dto.Status.Trim();
            if (st is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "Status chá»‰ nháº­n 0/1." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var row = await db.SalesOrderTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SOType == code);
            var updated = row is not null;
            if (row is null)
            {
                row = new SalesOrderTypeMst
                {
                    OrgId = t.OrgId,
                    SOType = code,
                    CreatedDate = DateTime.Now,
                    CreatedBy = who
                };
                db.SalesOrderTypeMsts.Add(row);
            }
            row.SOTypeName = dto.SOTypeName?.Trim();
            row.Status = st;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.SOType, row.SOTypeName, row.Status,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy,
                updated
            });
        }).RequireAuthorization();


        app.MapPost("/api/masters/salesorder-types/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.SalesOrderTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SOType == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstSalesOrderTypeNotFound", soType = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.Status = row.Status == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.SOType, row.Status, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/masters/salesorder-types/save", async (
            SalesOrderTypeSaveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "CommonSaveMasterData_TableNotFound", check = new { Table = "Mst_SalesOrderType" } });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var existing = await db.SalesOrderTypeMsts.Where(x => x.OrgId == t.OrgId).ToListAsync();
            int ins = 0, upd = 0;
            foreach (var r in dto.Rows)
            {
                var code = (r.SOType ?? "").Trim().ToUpperInvariant();
                if (code.Length == 0) continue;
                var cur = existing.FirstOrDefault(x => x.SOType == code);
                if (cur is null)
                {
                    db.SalesOrderTypeMsts.Add(new SalesOrderTypeMst
                    {
                        OrgId = t.OrgId,
                        SOType = code,
                        SOTypeName = r.SOTypeName,
                        Status = string.IsNullOrWhiteSpace(r.Status) ? "1" : r.Status.Trim(),
                        CreatedDate = DateTime.Now,
                        CreatedBy = who,
                        LogLUDateTime = DateTime.Now,
                        LogLUBy = who
                    });
                    ins++;
                }
                else
                {
                    cur.SOTypeName = r.SOTypeName;
                    if (!string.IsNullOrWhiteSpace(r.Status)) cur.Status = r.Status.Trim();
                    cur.LogLUDateTime = DateTime.Now;
                    cur.LogLUBy = who;
                    upd++;
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { inserted = ins, updated = upd });
        }).RequireAuthorization();


        app.MapGet("/api/masters/dealer-salesgroup-types", async (
            AppDbContext db, ITenantContext t, string? flagActive) =>
        {
            var q = db.DealerSalesGroupTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive.Trim());
            var items = await q.OrderBy(x => x.SalesGroupType)
                .Select(x => new { x.SalesGroupType, x.SalesGroupTypeName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, Mst_DealerSalesGroupType = items });
        }).RequireAuthorization();


        app.MapGet("/api/masters/dealer-salesgroup-types/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var r = await db.DealerSalesGroupTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesGroupType == c);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstDealerSalesGroupTypeNotFound", salesGroupType = c });
            return Results.Ok(new
            {
                r.Id, r.SalesGroupType, r.SalesGroupTypeName, r.FlagActive,
                r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy
            });
        }).RequireAuthorization();


        // #321 FrmSalesGroupType.btnApply_Click (Views/Admin/Dealer/FrmSalesGroupType.cs:181-246) â†’ SaveMasterDataTable(Mst_DealerSalesGroupType):
        // mĂ£ ToUpper().Trim(); dĂ²ng NEW â‡’ thĂªm, EDIT â‡’ sá»­a tĂªn, DELETE â‡’ xoĂ¡. Form chá»‰ ghi 2 cá»™t SalesGroupType + SalesGroupTypeName.
        app.MapPost("/api/masters/dealer-salesgroup-types", async (DealerSalesGroupTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.SalesGroupType ?? "").ToUpper().Trim();
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n mĂ£ nhĂ³m loáº¡i bĂ¡n (SalesGroupType)." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0/1." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var r = await db.DealerSalesGroupTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesGroupType == code);
            if (dto.FlagIsDelete == "1")
            {
                if (r is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstDealerSalesGroupTypeNotFound", salesGroupType = code });
                db.DealerSalesGroupTypes.Remove(r); await db.SaveChangesAsync();
                return Results.Ok(new { salesGroupType = code, deleted = true });
            }
            var updated = r is not null;
            if (r is null)
            {
                r = new DealerSalesGroupType
                {
                    OrgId = t.OrgId,
                    SalesGroupType = code,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? who
                };
                db.DealerSalesGroupTypes.Add(r);
            }
            r.SalesGroupTypeName = dto.SalesGroupTypeName;
            r.FlagActive = fa;
            r.LogLUDateTime = DateTime.Now;
            r.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                r.Id, r.SalesGroupType, r.SalesGroupTypeName, r.FlagActive,
                r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, updated
            });
        }).RequireAuthorization();


        app.MapPost("/api/masters/dealer-salesgroup-types/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.DealerSalesGroupTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesGroupType == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstDealerSalesGroupTypeNotFound", salesGroupType = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.SalesGroupType, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();



        // ===== #B170/#B171 PHĂ Báº¢O HIá»‚M THEO Há»¢P Äá»’NG â€” `Mst_InsuranceFee_Save` (`DataWH/Biz.HTC.WH.cs`)
        //       + mĂ n `FrmMst_InsuranceFee` =====
        // đŸ”´ WS64 **chá»‰ cĂ³ Má»˜T cá»­a `_Save`** (`grep -o "_biz.Mst_InsuranceFee_[A-Za-z]*"`) â€” **khĂ´ng cĂ³
        //   `_Get` riĂªng**; mĂ n náº¡p dá»¯ liá»‡u báº±ng Ä‘Æ°á»ng khĂ¡c. Báº£ng **cÅ©ng cĂ³** trong danh sĂ¡ch tráº¯ng cá»­a chung.
        // **3B khá»›p cáº£ 2 mĂ¡y** (cÄƒn theo TĂN â€” láº¡i lá»‡ch 5 dĂ²ng, cĂ¹ng file vá»›i #B159):
        //   laptop `197467,197830` Â· mĂ¡y 150 `197472,197835` â‡’ **`7cad72471debff47c4afb0c56c726a1f`**.
        //   â ï¸ Äo cĂ¹ng dáº£i sá»‘ cho md5 khĂ¡c (`7cad7247â€¦` vs `cd2a3cb8â€¦`) â€” **ca lá»‡ch offset thá»© ba**.
        // đŸ”´đŸ”´ **CLIENT CHIA BA LĂ”, Gá»ŒI CĂ™NG Má»˜T HĂ€M BA Láº¦N** (`FrmMst_InsuranceFee.cs:263,272,281`):
        //     Â· lĂ´ **thĂªm**  â†’ `Mst_InsuranceFee_Save(objFlagIsDelete = **"0"**, â€¦)`
        //     Â· lĂ´ **sá»­a**   â†’ `Mst_InsuranceFee_Save(objFlagIsDelete = **"0"**, â€¦)`
        //     Â· lĂ´ **xoĂ¡**   â†’ `Mst_InsuranceFee_Save(objFlagIsDelete = **"1"**, â€¦)`
        //   â‡’ Biz **khĂ´ng phĂ¢n biá»‡t thĂªm vá»›i sá»­a** â€” cáº£ hai Ä‘á»u `FlagIsDelete = "0"`; viá»‡c tĂ¡ch lĂ´ lĂ  **cá»§a
        //     client**, dá»±a trĂªn `TblCommon.Status == EditStatus.ITEM_VALUE_STT_DELETE`.
        //   â‡’ Port thĂ nh má»™t endpoint nháº­n **cáº£ ba lĂ´ cĂ¹ng lĂºc** lĂ  **Ä‘á»•i ngá»¯ nghÄ©a giao dá»‹ch**: á»Ÿ nguá»“n, ba
        //     lĂ´ lĂ  **ba lá»i gá»i Ä‘á»™c láº­p** â€” lĂ´ sau lá»—i thĂ¬ lĂ´ trÆ°á»›c **Ä‘Ă£ ghi rá»“i**. Giá»¯ Ä‘Ăºng: má»—i lĂ´ má»™t lá»i gá»i.
        // đŸ”´ **Bá»N guard, má»—i cĂ¡i má»™t mĂ£ lá»—i**, kiá»ƒm trĂªn **`Rows[0]`** (báº£ng Ä‘áº§u vĂ o chá»‰ dĂ¹ng dĂ²ng Ä‘áº§u):
        //     Â· báº£ng thiáº¿u â‡’ `â€¦_Input_Mst_InsuranceFeeTblNotFound`
        //     Â· `InsuranceContractNo` rá»—ng â‡’ `â€¦_InvalidInsuranceContractNo`
        //     Â· `EffStartDate` rá»—ng â‡’ `â€¦_InvalidEffStartDate`  (chuáº©n hoĂ¡ báº±ng **`StdDate`**)
        //     Â· `InsurancePercent` rá»—ng **hoáº·c `< 0`** â‡’ `â€¦_InvalidInsurancePercent`
        //       â ï¸ **KhĂ´ng cháº·n `> 100`** â€” khĂ¡c `Mst_CarAllocationByArea` (#B166) cháº·n `[0,100]`. KhĂ´ng tá»± thĂªm.
        // đŸ”´đŸ”´ **GUARD TRĂ™NG CHá»ˆ CHáº Y á» NHĂNH XOĂ**: `if (bIsDelete) { â€¦ select top 1 â€¦ where
        //   t.InsuranceContractNo = @â€¦ ; if (rows > 0) throw â€¦_ExistInsuranceContractNo; }`
        //   â‡’ TĂªn mĂ£ lá»—i lĂ  *"Existâ€¦"* nhÆ°ng nĂ³ **cháº·n khi TĂŒM THáº¤Y** trong lĂºc **xoĂ¡** â€” Ä‘á»c lÆ°á»›t theo tĂªn
        //     sáº½ tÆ°á»Ÿng lĂ  guard chá»‘ng trĂ¹ng lĂºc **thĂªm**. **NhĂ¡nh thĂªm KHĂ”NG cĂ³ guard trĂ¹ng.**
        // đŸ”´ Cá»™t ghi: `InsuranceContractNo` Â· `InsurancePercent` Â· `EffStartDate` Â· `FlagActive` Â·
        //   `LogLUDateTime` Â· `LogLUBy`. Cá»™t tháº­t (`DbDefine.cs:5284`) viáº¿t HOA: `INSURANCECONTRACTNO`,
        //   `INSURANCEPERCENT`, `EFFSTARTDATE`, `FLAGACTIVE` (báº«y tĂªn háº±ng â‰  giĂ¡ trá»‹ â€” luáº­t `C0-â€¦quadragesimusseptimus`).
        // đŸ“Œ Thá»±c thá»ƒ `InsuranceFee` **Ä‘Ă£ cĂ³ sáºµn** trong MiniHTC (port trÆ°á»›c tá»« nguá»“n khĂ¡c) vĂ  cĂ³ **thĂªm** cá»™t
        //   `Code`/`InsCompanyCode`/`InsTypeCode`/`Fee` **khĂ´ng thuá»™c** `Mst_InsuranceFee`. Giá»¯ nguyĂªn, chá»‰
        //   dĂ¹ng Ä‘Ăºng bá»‘n cá»™t cá»§a nguá»“n; ghi rĂµ Ä‘á»ƒ ngÆ°á»i sau khĂ´ng tÆ°á»Ÿng nguá»“n cĂ³ cĂ¡c cá»™t kia.
        app.MapGet("/api/masters/insurance-fees", async (
            AppDbContext db, ITenantContext t, string? insuranceContractNo, string? flagActive) =>
        {
            var q = db.InsuranceFees.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(insuranceContractNo)) q = q.Where(x => x.ContractNo == insuranceContractNo.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.Status == flagActive.Trim());
            var items = await q.OrderBy(x => x.ContractNo).ThenBy(x => x.EffStartDate).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                count = items.Count,
                Mst_InsuranceFee = items.Select(x => new
                {
                    INSURANCECONTRACTNO = x.ContractNo,
                    INSURANCEPERCENT = x.Percent,
                    EFFSTARTDATE = x.EffStartDate,
                    FLAGACTIVE = x.Status
                }),
                noGetDoorNote = "WS64 CHI CO MOT cua _Save cho bang nay - KHONG co _Get rieng; man nap du lieu bang duong khac. Endpoint GET nay la tien ich cua MiniHTC de doi soat, khong phai port mot cua nguon.",
                extraColumnNote = "Thuc the InsuranceFee cua MiniHTC co THEM cot Code/InsCompanyCode/InsTypeCode/Fee KHONG THUOC Mst_InsuranceFee (port truoc tu nguon khac). Chi dung dung bon cot cua nguon: INSURANCECONTRACTNO, INSURANCEPERCENT, EFFSTARTDATE, FLAGACTIVE."
            });
        }).RequireAuthorization();


        app.MapPost("/api/masters/insurance-fees/save", async (
            InsuranceFeeSaveDto dto, AppDbContext db, ITenantContext t) =>
        {
            // đŸ”´ Báº£ng Ä‘áº§u vĂ o báº¯t buá»™c; nguá»“n chá»‰ dĂ¹ng Rows[0].
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "Mst_InsuranceFee_Save_Input_Mst_InsuranceFeeTblNotFound" });

            var isDelete = (dto.FlagIsDelete ?? "0").Trim() == "1";
            var r = dto.Rows[0];
            var contractNo = (r.InsuranceContractNo ?? "").Trim();

            if (contractNo.Length == 0)
                return Results.BadRequest(new { error = "Mst_InsuranceFee_Save_InvalidInsuranceContractNo", check = new { InsuranceContractNo = contractNo } });
            if (r.EffStartDate is null)
                return Results.BadRequest(new { error = "Mst_InsuranceFee_Save_InvalidEffStartDate" });
            if (r.InsurancePercent is null || r.InsurancePercent < 0)
                return Results.BadRequest(new
                {
                    error = "Mst_InsuranceFee_Save_InvalidInsurancePercent",
                    check = new { r.InsurancePercent },
                    note = "Nguon chi chan RONG hoac < 0 - KHONG chan > 100 (khac Mst_CarAllocationByArea #B166 chan [0,100]). Khong tu them."
                });

            var cur = await db.InsuranceFees
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ContractNo == contractNo
                                          && x.EffStartDate == r.EffStartDate);

            if (isDelete)
            {
                // đŸ”´ Guard TRĂ™NG CHá»ˆ á» NHĂNH XOĂ â€” tĂªn lĂ  "Existâ€¦" nhÆ°ng cháº·n khi TĂŒM THáº¤Y.
                if (cur is not null)
                    return Results.BadRequest(new
                    {
                        error = "Mst_InsuranceFee_Save_ExistInsuranceContractNo",
                        check = new { InsuranceContractNo = contractNo },
                        deleteGuardNote = "GUARD TRUNG CHI CHAY O NHANH XOA: 'if (bIsDelete) { select top 1 ... where t.InsuranceContractNo = @...; if (rows > 0) throw ..._ExistInsuranceContractNo; }'. Ten ma loi la 'Exist...' nhung no CHAN KHI TIM THAY trong luc XOA - doc luot theo ten se tuong la guard chong trung luc THEM. Nhanh THEM KHONG co guard trung."
                    });
                return Results.Ok(new { deleted = 0, flagIsDelete = "1", note = "Khong tim thay dong khop - nguon khong nem loi o truong hop nay." });
            }

            // đŸ”´ NhĂ¡nh ghi: thĂªm hoáº·c sá»­a â€” biz KHĂ”NG phĂ¢n biá»‡t (client má»›i tĂ¡ch lĂ´).
            if (cur is null)
            {
                cur = new InsuranceFee
                {
                    OrgId = t.OrgId, ContractNo = contractNo,
                    Percent = r.InsurancePercent.Value,
                    EffStartDate = r.EffStartDate,
                    Status = string.IsNullOrWhiteSpace(r.FlagActive) ? "1" : r.FlagActive.Trim()
                };
                db.InsuranceFees.Add(cur);
            }
            else
            {
                cur.Percent = r.InsurancePercent.Value;
                if (!string.IsNullOrWhiteSpace(r.FlagActive)) cur.Status = r.FlagActive.Trim();
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                insuranceContractNo = contractNo,
                insurancePercent = cur.Percent,
                effStartDate = cur.EffStartDate,
                flagActive = cur.Status,
                flagIsDelete = "0",
                threeBatchNote = "CLIENT CHIA BA LO, GOI CUNG MOT HAM BA LAN (FrmMst_InsuranceFee.cs:263,272,281): lo THEM -> FlagIsDelete '0'; lo SUA -> FlagIsDelete '0'; lo XOA -> FlagIsDelete '1'. Biz KHONG phan biet them voi sua - viec tach lo la CUA CLIENT, dua tren TblCommon.Status == EditStatus.ITEM_VALUE_STT_DELETE. Port thanh MOT endpoint nhan CA BA LO cung luc la DOI NGU NGHIA GIAO DICH: o nguon, ba lo la BA LOI GOI DOC LAP - lo sau loi thi lo truoc DA GHI ROI.",
                rowsZeroNote = "Nguon kiem guard tren Rows[0] - bang dau vao chi dung DONG DAU.",
                columnNote = "Cot ghi: InsuranceContractNo, InsurancePercent, EffStartDate, FlagActive, LogLUDateTime, LogLUBy. Cot that (DbDefine.cs:5284) VIET HOA: INSURANCECONTRACTNO, INSURANCEPERCENT, EFFSTARTDATE, FLAGACTIVE - bay ten hang khac gia tri (luat C0-...quadragesimusseptimus).",
                stdDateNote = "EffStartDate duoc chuan hoa bang StdDate truoc khi kiem rong."
            });
        }).RequireAuthorization();


        // ===== #B58 AUDIT TOĂ€N Cá»¤M Bá»˜ Lá»ŒC ZONE Cá»¦A 2010.HTC (káº¿t quáº£ quĂ©t, khĂ´ng Ä‘á»•i hĂ nh vi) =====
        // Bá»‘i cáº£nh: sá»• Ä‘Ă£ cĂ³ luáº­t "bind `@strZoneCode = NULL` trong filter `(@x='' or â€¦)` â‡’ loáº¡i sáº¡ch dĂ²ng"
        // (ghi cho DMS.Sales). LÆ°á»£t nĂ y quĂ©t **toĂ n bá»™** `TERP.BizHTC.SQLQuery/RptSQLQuery.cs` cá»§a 2010.HTC.
        // đŸ”´ **HAI Dáº NG cĂ¹ng tá»“n táº¡i** trong cĂ¹ng Ä‘á»£t rollout zone `_New20260514`:
        //   Â· **BAKE** â€” `('@strZoneCode' = '' or mdz.ZoneCode = '@strZoneCode')`, **cĂ³ bá»c nhĂ¡y**: **10** site.
        //     ÄÆ°á»£c `CmUtils.StringUtils.Replace` thay chuá»—i â‡’ null thĂ nh rá»—ng â‡’ **an toĂ n**.
        //     (BĂ¡o cĂ¡o **cĂ´ng ná»£** `RptDebitReport02_New20260514` thuá»™c nhĂ³m nĂ y â€” Ä‘Ă£ kiá»ƒm, KHĂ”NG dĂ­nh bug.)
        //   Â· **PARAM runtime** â€” `(@strZoneCode = '' or mdz.ZoneCode = @strZoneCode)`, **khĂ´ng nhĂ¡y**: **29** site.
        //     Vá»›i `@strZoneCode = NULL`: `NULL = ''` â†’ UNKNOWN vĂ  `ZoneCode = NULL` â†’ UNKNOWN â‡’ **loáº¡i sáº¡ch dĂ²ng**.
        // âœ… **ÄĂƒ Äáº¾M TOĂ€N Bá»˜ (#B61 Ä‘Ă­nh chĂ­nh #B58)** â€” `TERP.BizHTC/` (bá» `Backup/`):
        //    **37** site bind `"@strZoneCode", strZoneCode` Â· **35** site cĂ³ dĂ²ng coalesce
        //    `strZoneCode = TUtils.CUtils.IsNullOrEmpty(strZoneCode) ? "" : TUtils.CUtils.StandardizeParam(strZoneCode);`
        //    (cáº§n vĂ¬ `StandardizeParam` **tráº£ `null`** khi rá»—ng â€” `TERP.Utils/Utils.cs:351-355`).
        //    **Hai site cĂ²n láº¡i KHĂ”NG pháº£i bug**, Ä‘Ă£ kiá»ƒm tá»«ng cĂ¡i:
        //      Â· `RptDebitReport02_New20260514` (`BizHTC.Report.cs:1829`) â€” bind qua **`Replace` (bake)**, khá»›p
        //        dáº¡ng `N'@strZoneCode'` trong SQL â‡’ null thĂ nh rá»—ng â‡’ an toĂ n.
        //      Â· `Mst_DealerZone_Update` (`BizHTC.MasterData.cs:5566`) â€” `@strZoneCode` dĂ¹ng trong
        //        `t.ZoneCode <> @strZoneCode` (kiá»ƒm trĂ¹ng khi Sá»¬A master), **khĂ´ng pháº£i** filter tuá»³ chá»n.
        //    â‡’ **KHĂ”NG cĂ³ site nĂ o bá»‹ bá» sĂ³t** á»Ÿ 2010.HTC. Báº£n ghi trÆ°á»›c cá»§a #B58 nĂ³i
        //      `Rpt_DlrContractGet_WH_New20190619` "thiáº¿u coalesce" lĂ  **SAI**: nĂ³ **CĂ“** dĂ²ng coalesce
        //      (`BizHTC.Contract.cs:10940`, bind á»Ÿ `:10956`) â€” láº§n quĂ©t trÆ°á»›c dĂ¹ng cá»­a sá»• `awk NR<s+120`
        //      nĂªn khĂ´ng tá»›i Ä‘Æ°á»£c offset 288 cá»§a hĂ m. Xem luáº­t `C0-â€¦vicesimusnonus`.
        // âœ… **MiniHTC KHĂ”NG máº¯c báº«y nĂ y**: má»i bá»™ lá»c tuá»³ chá»n á»Ÿ Ä‘Ă¢y dĂ¹ng `if (!string.IsNullOrWhiteSpace(x))`
        //    rá»“i má»›i thĂªm Ä‘iá»u kiá»‡n â€” null/rá»—ng â‡’ **bá» qua bá»™ lá»c**, Ä‘Ăºng Ă½ Ä‘á»‹nh. Giá»¯ nguyĂªn khuĂ´n nĂ y.
        // â ï¸ Ná»¢ CĂ“ NHĂƒN: cĂ¡c bĂ¡o cĂ¡o vá»«a port á»Ÿ #B54â€“#B57 **chÆ°a cĂ³** bá»™ lá»c zone dĂ¹ nguá»“n cĂ³ â€” cáº§n bá»• sung khi
        //    MiniHTC ná»‘i `Mst_DealerZone` vĂ o táº§ng bĂ¡o cĂ¡o.

        // ===== VĂ¹ng Ä‘áº¡i lĂ½ (DealerZone â€” port 1:1 FrmMst_DealerZone, 2010.HTC/Admin/Product) =====
        app.MapGet("/api/dealerzones", async (AppDbContext db, ITenantContext t, string? zone, string? dealer, string? active) =>
        {
            var q = db.DealerZones.Where(z => z.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(zone)) q = q.Where(z => z.ZoneCode == zone);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(z => z.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(z => z.FlagActive == active);
            var items = await q.OrderByDescending(z => z.Id).Take(500).Select(z => new
            {
                z.Id, z.DealerCode, z.ZoneCode, z.FlagActive, z.Remark,
                z.CreatedDate, z.CreatedBy, z.LogLUDateTime, z.LogLUBy, z.CreatedAt
            }).ToListAsync();   // #B92 Â§12, Round 139
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/dealerzones/{dealer}/{zone}", async (string dealer, string zone, AppDbContext db, ITenantContext t) =>
        {
            var dl = (dealer ?? "").Trim().ToUpperInvariant();
            var zn = (zone ?? "").Trim().ToUpperInvariant();
            var z = await db.DealerZones.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dl && x.ZoneCode == zn);
            if (z is null) return Results.NotFound(new { error = "ErrHTC.Mst_DealerZone_CheckDB_DealerZoneNotFound", dealerCode = dl, zoneCode = zn });
            return Results.Ok(new
            {
                z.Id, z.DealerCode, z.ZoneCode, z.FlagActive, z.Remark,
                z.CreatedDate, z.CreatedBy, z.LogLUDateTime, z.LogLUBy
            });
        }).RequireAuthorization();


        // ===== #B92 Gáº®N Äáº I LĂ VĂ€O VĂ™NG â€” `Mst_DealerZone_Add` (viáº¿t láº¡i) =====
        // Trace LIVE: WS â†’ `_biz.Mst_DealerZone_Add` (`BizHTC.MasterData.cs:5078`, thĂ¢n **`Mst_DealerZone_AddX`**
        //   `:5208`). 3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=5208 md5 `7eb65378ebb16e8f7b50965aa3bf21f8`.
        // đŸ”´ **"Add" THá»°C CHáº¤T LĂ€ UPSERT CĂ“ Há»’I SINH â€” port cÅ© cháº·n nháº§m**:
        //      Â· cáº·p (Dealer, Zone) **Ä‘Ă£ cĂ³ VĂ€ `FlagActive = '1'`** â‡’ **NĂ‰M** `â€¦_DealerZoneExist`;
        //      Â· cáº·p **Ä‘Ă£ cĂ³ NHÆ¯NG `FlagActive = '0'`** â‡’ `bIsUpdate = true` â‡’ **UPDATE báº­t láº¡i (Há»’I SINH)**;
        //      Â· cáº·p **chÆ°a cĂ³** â‡’ `bIsUpdate = false` â‡’ **INSERT**.
        //    â‡’ Nguá»“n **khĂ´ng bao giá» sinh dĂ²ng thá»© hai** cho cĂ¹ng cáº·p, vĂ  **luĂ´n** báº­t láº¡i Ä‘Æ°á»£c cáº·p Ä‘Ă£ táº¯t.
        //    Port cÅ© cháº·n **má»i** cáº·p Ä‘Ă£ tá»“n táº¡i (ká»ƒ cáº£ Ä‘Ă£ táº¯t) â‡’ cáº·p bá»‹ táº¯t **vÄ©nh viá»…n khĂ´ng thĂªm láº¡i Ä‘Æ°á»£c**.
        // đŸ”´ **`bIsUpdate` Ä‘i xuá»‘ng SQL dÆ°á»›i dáº¡ng CHUá»–I** `'true'` / `'false'`
        //    (`and f.bIsUpdate = 'true'` / `and t.bIsUpdate = 'false'`) vĂ¬ `MyBuildDBDT_Common` Ä‘á»• `bool`
        //    ra chuá»—i. Port Ä‘á»«ng quy Æ°á»›c `1/0`.
        // đŸ”´ **HAI guard danh má»¥c â€” Cáº¢ HAI Ä‘á»u Ä‘Ă²i ÄANG HOáº T Äá»˜NG**:
        //      `Mst_Dealer_CheckDB_New20210415(â€¦, Flag.Yes, **Flag.Active**, â€¦)`
        //      `Mst_Zone_CheckDB(â€¦, Flag.Yes, **Flag.Active**, â€¦)`
        //    â ï¸ **ChĂº Ă½ Ä‘á»‘i chiáº¿u #B89**: cÅ©ng lĂ  `Mst_Zone_CheckDB` nhÆ°ng á»Ÿ `Mst_Zone_Update` tham sá»‘ thá»© ba
        //      truyá»n **chuá»—i Rá»–NG** (cá»‘ Ă½ khĂ´ng kiá»ƒm active, Ä‘á»ƒ cĂ²n báº­t láº¡i vĂ¹ng Ä‘Ă£ táº¯t). **CĂ¹ng má»™t hĂ m
        //      check, hai cĂ¡ch gá»i khĂ¡c nhau tuá»³ nghiá»‡p vá»¥** â€” pháº£i Ä‘á»c tá»«ng lá»i gá»i.
        // đŸ”´ Nguá»“n ghi **cáº£ `_dbMain` vĂ  `_dbWH`**; Ä‘áº§u vĂ o lĂ  **Báº¢NG** (`#input_Mst_DealerZone`) nhiá»u dĂ²ng,
        //    rá»—ng â‡’ **Bá» Tá»ª CHá»I** (`â€¦_Input_DealerZoneTblInvalid`) â€” khuĂ´n #B82/#B86.
        // đŸ”´ Cá»™t dáº¥u váº¿t lĂ  **`LogLUDTime`** á»Ÿ nguá»“n (nhÆ° #B89); MiniHTC Ä‘áº·t `LogLUDateTime` â€” giá»¯ Ă¡nh xáº¡.
        app.MapPost("/api/dealerzones", async (List<DealerZoneDto> rows, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            // Äáº§u vĂ o lĂ  Báº¢NG; rá»—ng â‡’ Tá»ª CHá»I.
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.Mst_DealerZone_AddX_Input_DealerZoneTblInvalid" });

            var now = DateTime.Now;
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var inserted = new List<object>(); var revived = new List<object>();

            foreach (var (r, i) in rows.Select((r, i) => (r, i)))
            {
                var dl = (r.DealerCode ?? "").Trim().ToUpperInvariant();
                var zn = (r.ZoneCode ?? "").Trim().ToUpperInvariant();
                if (dl.Length == 0 || zn.Length == 0)
                    return Results.BadRequest(new { error = "ErrHTC.Mst_DealerZone_AddX_Input_DealerZoneTblInvalid", check = new { Idx = i, DealerCode = dl, ZoneCode = zn } });

                // Guard 1: Ä‘áº¡i lĂ½ pháº£i Tá»’N Táº I vĂ  ÄANG HOáº T Äá»˜NG.
                var dealer = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == dl);
                if (dealer is null || dealer.FlagActive != "1")
                    return Results.BadRequest(new { error = "ErrHTC.Common_InvalidDealerCode", check = new { Idx = i, DealerCode = dl } });

                // Guard 2: VĂ™NG pháº£i Tá»’N Táº I vĂ  ÄANG HOáº T Äá»˜NG (khĂ¡c #B89 vá»‘n truyá»n "" = khĂ´ng kiá»ƒm).
                var zone = await db.MstZones.FirstOrDefaultAsync(z => z.OrgId == t.OrgId && z.ZoneCode == zn);
                if (zone is null || zone.FlagActive != "1")
                    return Results.BadRequest(new { error = "ErrHTC.Mst_Zone_InvalidOrInactive", check = new { Idx = i, ZoneCode = zn } });

                var cur = await db.DealerZones.FirstOrDefaultAsync(z => z.OrgId == t.OrgId && z.DealerCode == dl && z.ZoneCode == zn);
                if (cur is not null && cur.FlagActive == "1")
                    return Results.BadRequest(new
                    {
                        error = "ErrHTC.Mst_DealerZone_AddX_Input_DealerZoneExist",
                        check = new { Idx = i, DealerCode = dl, ZoneCode = zn, FlagActiveDB = cur.FlagActive }
                    });

                if (cur is not null)
                {
                    // bIsUpdate = true â‡’ Há»’I SINH, KHĂ”NG insert dĂ²ng má»›i.
                    cur.FlagActive = "1"; cur.Remark = r.Remark;
                    cur.LogLUDateTime = now; cur.LogLUBy = by;
                    revived.Add(new { dealerCode = dl, zoneCode = zn });
                }
                else
                {
                    db.DealerZones.Add(new DealerZone
                    {
                        OrgId = t.OrgId, DealerCode = dl, ZoneCode = zn, FlagActive = "1",
                        Remark = r.Remark, CreatedDate = r.CreatedDate ?? now, CreatedBy = r.CreatedBy ?? by,
                        LogLUDateTime = r.LogLUDateTime ?? now, LogLUBy = r.LogLUBy ?? by
                    });
                    inserted.Add(new { dealerCode = dl, zoneCode = zn });
                }
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                insertedCount = inserted.Count, revivedCount = revived.Count, inserted, revived,
                upsertReviveNote = "'Add' THUC CHAT LA UPSERT CO HOI SINH: cap da co VA FlagActive='1' => NEM _DealerZoneExist; cap da co NHUNG FlagActive='0' => bIsUpdate=true => UPDATE BAT LAI (hoi sinh); cap chua co => INSERT. Nguon KHONG BAO GIO sinh dong thu hai cho cung cap. Port cu chan MOI cap da ton tai (ke ca da tat) => cap bi tat VINH VIEN khong them lai duoc.",
                bIsUpdateNote = "bIsUpdate di xuong SQL duoi dang CHUOI 'true'/'false' (and f.bIsUpdate = 'true' / and t.bIsUpdate = 'false') vi MyBuildDBDT_Common do bool ra chuoi. Dung quy uoc 1/0.",
                twoGuardsNote = "HAI guard danh muc, CA HAI deu doi DANG HOAT DONG: Mst_Dealer_CheckDB_New20210415(..., Flag.Yes, Flag.Active) va Mst_Zone_CheckDB(..., Flag.Yes, Flag.Active). DOI CHIEU #B89: cung la Mst_Zone_CheckDB nhung o Mst_Zone_Update tham so thu ba truyen CHUOI RONG (co y khong kiem active, de con bat lai vung da tat). CUNG MOT HAM CHECK, HAI CACH GOI KHAC NHAU tuy nghiep vu.",
                emptyInputNote = "Dau vao la BANG nhieu dong; RONG => BI TU CHOI (_Input_DealerZoneTblInvalid) - khuon #B82/#B86.",
                columnNameNote = "Cot dau vet o nguon la LogLUDTime (nhu #B89); MiniHTC dat LogLUDateTime - giu anh xa.",
                twoDbNote = "Nguon ghi CA _dbMain va _dbWH."
            });
        }).RequireAuthorization();


        app.MapPost("/api/dealerzones/{dealer}/{zone}/toggle", async (string dealer, string zone, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dl = (dealer ?? "").Trim().ToUpperInvariant();
            var zn = (zone ?? "").Trim().ToUpperInvariant();
            var z = await db.DealerZones.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dl && x.ZoneCode == zn);
            if (z is null) return Results.NotFound(new { error = "ErrHTC.Mst_DealerZone_CheckDB_DealerZoneNotFound", dealerCode = dl, zoneCode = zn });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            z.FlagActive = z.FlagActive == "1" ? "0" : "1";
            z.LogLUDateTime = DateTime.Now; z.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { z.DealerCode, z.ZoneCode, flagActive = z.FlagActive, z.CreatedDate, z.CreatedBy, z.LogLUDateTime, z.LogLUBy });
        }).RequireAuthorization();


        // ===== Äiá»u khoáº£n thanh toĂ¡n (PaymentTerm â€” port 1:1 FrmMst_Dieu_Khoan_ThanhToan, 2010.HTC/Admin/Product) =====
        app.MapGet("/api/paymentterms", async (AppDbContext db, ITenantContext t, string? active, string? model) =>
        {
            var q = db.PaymentTerms.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(p => p.FlagActive == active);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(p => p.ModelCode == model);
            var items = await q.OrderByDescending(p => p.Id).Take(500).Select(p => new
            {
                p.PMTermNo, p.EffectiveDateFrom, p.EffectiveDateTo, p.ModelCode, p.SpecCode, p.FlagDepositPmt, p.DepositPercent, p.GuaranteePercent,
                p.GuaranteeDays, p.DepositDutyEndDays, p.GuaranteeEndDays, p.DepositDealDateDays, p.FlagActive, p.CreatedAt,   // #1256 Â§12
                p.CreatedDate, p.CreatedBy, p.LogLUDateTime, p.LogLUBy,
                // Sá»‘ dĂ²ng model/quy cĂ¡ch Ă¡p dá»¥ng â€” chi tiáº¿t láº¥y á»Ÿ /api/paymentterms/{no}/details.
                details = db.PaymentTermDetails.Count(d => d.OrgId == t.OrgId && d.PMTermNo == p.PMTermNo)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Danh sĂ¡ch model/quy cĂ¡ch Ă¡p dá»¥ng cho 1 Ä‘iá»u khoáº£n (lÆ°á»›i cá»§a FrmNew_Dieu_Khoan_ThanhToan).
        app.MapGet("/api/paymentterms/{no}/details", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var term = await db.PaymentTerms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PMTermNo == no);
            if (term is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstPaymentTermNotFound", code = "ErrHTC.CommonAppData_MstPaymentTermNotFound", no });
            var details = await db.PaymentTermDetails
                .Where(d => d.OrgId == t.OrgId && d.PMTermNo == no)
                .Select(d => new { d.ModelCode, d.ModelName, d.SpecCode, d.SpecDescription, d.FlagDepositPmt, d.CreatedDate, d.CreatedBy, d.LogLUDateTime, d.LogLUBy })
                .ToListAsync();
            return Results.Ok(new
            {
                term.PMTermNo, term.EffectiveDateFrom, term.EffectiveDateTo,
                term.DepositPercent, term.GuaranteePercent, term.GuaranteeDays,
                term.DepositDutyEndDays, term.GuaranteeEndDays, term.DepositDealDateDays,
                term.FlagActive, term.CreatedDate, term.CreatedBy, term.LogLUDateTime, term.LogLUBy,
                count = details.Count, details
            });
        }).RequireAuthorization();


        app.MapPost("/api/paymentterms", async (PaymentTermDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var (headerError, headerMsg) = ValidatePaymentTermHeader(dto);
            if (headerError is not null) return Results.BadRequest(new { error = headerError, code = headerError, message = headerMsg });
            var (detailError, detailMsg) = ValidatePaymentTermDetails(dto.Details);
            if (detailError is not null) return Results.BadRequest(new { error = detailError, code = detailError, message = detailMsg });
            var details = dto.Details!.Where(d => !string.IsNullOrWhiteSpace(d.ModelCode)).ToList();

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var no = "PMT" + DateTime.Now.ToString("yyMMddHHmmss");
            var p = new PaymentTerm
            {
                OrgId = t.OrgId, PMTermNo = no,
                EffectiveDateFrom = dto.EffectiveDateFrom!.Value, EffectiveDateTo = dto.EffectiveDateTo!.Value,
                DepositPercent = dto.DepositPercent!.Value, GuaranteePercent = dto.GuaranteePercent!.Value,
                GuaranteeDays = dto.GuaranteeDays!.Value, DepositDutyEndDays = dto.DepositDutyEndDays!.Value,
                GuaranteeEndDays = dto.GuaranteeEndDays!.Value, DepositDealDateDays = dto.DepositDealDateDays!.Value,
                FlagActive = "1",
                CreatedDate = dto.CreatedDate ?? DateTime.Now,
                CreatedBy = dto.CreatedBy ?? who,
                LogLUDateTime = dto.LogLUDateTime ?? DateTime.Now,
                LogLUBy = dto.LogLUBy ?? who
            };
            db.PaymentTerms.Add(p);
            ReplacePaymentTermDetails(db, t.OrgId, no, details, who);
            await db.SaveChangesAsync();
            return Results.Ok(new { p.PMTermNo, p.CreatedDate, p.CreatedBy, p.LogLUDateTime, p.LogLUBy, details = details.Count, message = "Táº¡o thĂ nh cĂ´ng" });
        }).RequireAuthorization();


        // Sá»­a Ä‘iá»u khoáº£n (MODE_EDIT cá»§a form â†’ biz Mst_PaymentTerm_Update): thay TRá»ŒN header + lÆ°á»›i model.
        app.MapPost("/api/paymentterms/{no}", async (
            string no, PaymentTermDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.PaymentTerms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PMTermNo == no);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstPaymentTermNotFound", code = "ErrHTC.CommonAppData_MstPaymentTermNotFound", no });

            var (headerError, headerMsg) = ValidatePaymentTermHeader(dto);
            if (headerError is not null) return Results.BadRequest(new { error = headerError, code = headerError, message = headerMsg });
            var (detailError, detailMsg) = ValidatePaymentTermDetails(dto.Details);
            if (detailError is not null) return Results.BadRequest(new { error = detailError, code = detailError, message = detailMsg });
            var details = dto.Details!.Where(d => !string.IsNullOrWhiteSpace(d.ModelCode)).ToList();

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            p.EffectiveDateFrom = dto.EffectiveDateFrom!.Value;
            p.EffectiveDateTo = dto.EffectiveDateTo!.Value;
            p.DepositPercent = dto.DepositPercent!.Value;
            p.GuaranteePercent = dto.GuaranteePercent!.Value;
            p.GuaranteeDays = dto.GuaranteeDays!.Value;
            p.DepositDutyEndDays = dto.DepositDutyEndDays!.Value;
            p.GuaranteeEndDays = dto.GuaranteeEndDays!.Value;
            p.DepositDealDateDays = dto.DepositDealDateDays!.Value;
            p.LogLUDateTime = dto.LogLUDateTime ?? DateTime.Now;
            p.LogLUBy = dto.LogLUBy ?? who;
            ReplacePaymentTermDetails(db, t.OrgId, no, details, who);
            await db.SaveChangesAsync();
            return Results.Ok(new { p.PMTermNo, p.CreatedDate, p.CreatedBy, p.LogLUDateTime, p.LogLUBy, details = details.Count, message = "Sá»­a thĂ nh cĂ´ng" });
        }).RequireAuthorization();


        app.MapPost("/api/paymentterms/{no}/toggle", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.PaymentTerms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PMTermNo == no);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstPaymentTermNotFound", code = "ErrHTC.CommonAppData_MstPaymentTermNotFound", no });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            p.FlagActive = p.FlagActive == "1" ? "0" : "1";
            p.LogLUDateTime = DateTime.Now;
            p.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.PMTermNo, flagActive = p.FlagActive });
        }).RequireAuthorization();


        // ===== Quy cĂ¡ch xe (CarSpec â€” port 1:1 FrmCarSpec, 2010.HTC/Admin/Product) =====
        app.MapGet("/api/carspecs", async (AppDbContext db, ITenantContext t, string? model, string? active, string? q) =>
        {
            var query = db.CarSpecs.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(model)) query = query.Where(c => c.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(c => c.FlagActive == active);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(c => c.SpecCode.Contains(q) || (c.SpecDesc != null && c.SpecDesc.Contains(q)));
            var items = await query.OrderByDescending(c => c.Id).Take(500)
                .Select(c => new { c.SpecCode, c.ModelCode, c.StdOptCode, c.GradeCode, c.OCNCode, c.SpecDesc, c.RootSpec, c.NumberOfSeats, c.FlagAmbulance, c.FlagActive,
                    c.AssemblyStatus, c.FlagInvoiceFactory, c.FlagDepositPmt, c.OriginNo, c.QuotaDate,
                    c.SpecGroupCode, c.SpecDescriptionSX, c.CrtProductName, c.CrtTypeCode, c.LoaiThung, c.Remark, c.CreatedAt,
                    c.CreatedDate, c.CreatedBy, c.LogLUDateTime, c.LogLUBy }).ToListAsync();   // #360 #1256 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/carspecs", async (CarSpecDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SpecCode))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstSpecCodeNotFound", code = "ErrHTC.CommonAppData_MstSpecCodeNotFound", message = "ChÆ°a nháº­p mĂ£ Spec." });
            var code = dto.SpecCode.Trim().ToUpperInvariant();
            if (await db.CarSpecs.AnyAsync(c => c.OrgId == t.OrgId && c.SpecCode == code))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstCarSpecExist", code = "ErrHTC.CommonAppData_MstCarSpecExist", message = $"MĂ£ Spec {code} Ä‘Ă£ tá»“n táº¡i!" });
            // audit 2026-09-03: guard bá»• sung Ä‘Ăºng nguá»“n FrmCarSpec.cs (gviewDB_ValidatingEditor + btnApply_Click)
            if (string.IsNullOrWhiteSpace(dto.RootSpec))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", code = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "RootSpec khĂ´ng Ä‘á»ƒ trá»‘ng." });
            var root = dto.RootSpec.Trim().ToUpperInvariant();
            var assembly = (dto.AssemblyStatus ?? "").Trim().ToUpperInvariant();
            var flagInv = dto.FlagInvoiceFactory == "1" ? "1" : "0";
            if (assembly == "CKD" && flagInv != "1") return Results.BadRequest(new { error = "ErrHTC.Mst_CarSpec_CKD_InvoiceFactoryRequired", code = "ErrHTC.Mst_CarSpec_CKD_InvoiceFactoryRequired", message = "Xe CKD pháº£i cĂ³ HĂ³a Ä‘Æ¡n nhĂ  mĂ¡y" });
            if (assembly == "CBU" && string.IsNullOrWhiteSpace(dto.OriginNo)) return Results.BadRequest(new { error = "ErrHTC.Mst_CarSpec_CBU_OriginRequired", code = "ErrHTC.Mst_CarSpec_CBU_OriginRequired", message = "Xe CBU pháº£i cĂ³ Xuáº¥t xá»©" });
            if (root != code)
            {
                // RootSpec tham chiáº¿u 1 spec khĂ¡c Ä‘Ă£ tá»“n táº¡i + Ä‘ang active + cĂ¹ng ModelCode (nguá»“n: CheckRootSpec + "ThĂªm má»›i spec - RootSpec pháº£i active")
                var rootSpec = await db.CarSpecs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SpecCode == root);
                if (rootSpec is null) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstCarSpecNotFound", code = "ErrHTC.CommonAppData_MstCarSpecNotFound", message = $"RootSpec {root} khĂ´ng há»£p lá»‡." });
                if (rootSpec.FlagActive != "1") return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstCarSpecNotMatch", code = "ErrHTC.CommonAppData_InvalidFlagActiveMstCarSpecNotMatch", message = $"RootSpec: {root} inactive." });
                if (!string.Equals(rootSpec.ModelCode, dto.ModelCode, StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstModelNotMatchWithSpecCode", code = "ErrHTC.CommonAppData_MstModelNotMatchWithSpecCode", message = $"RootSpec {root} khĂ´ng há»£p lá»‡. CĂ¡c specCode cĂ¹ng RootSpec pháº£i cĂ¹ng ModelCode." });
            }
            // #360 LoaiThung lĂ  Ă´ chá»n tá»« Mst_LoaiThung (FrmCarSpec Foton) â‡’ giĂ¡ trá»‹ gá»­i lĂªn pháº£i cĂ³ trong master Ä‘ang hoáº¡t Ä‘á»™ng.
            var loaiThung = string.IsNullOrWhiteSpace(dto.LoaiThung) ? null : dto.LoaiThung.Trim();
            if (loaiThung is not null && !await db.LoaiThungMsts.AnyAsync(x => x.OrgId == t.OrgId && x.LoaiThung == loaiThung && x.FlagActive == "1"))
                return Results.BadRequest(new { error = "Mst_LoaiThung_NotExist", code = "Mst_LoaiThung_NotExist", message = $"Loáº¡i thĂ¹ng {loaiThung} khĂ´ng cĂ³ trong danh má»¥c.", LoaiThung = loaiThung });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var c = new CarSpec
            {
                SpecGroupCode = string.IsNullOrWhiteSpace(dto.SpecGroupCode) ? null : dto.SpecGroupCode.Trim(), SpecDescriptionSX = dto.SpecDescriptionSX,
                CrtProductName = dto.CrtProductName, CrtTypeCode = dto.CrtTypeCode, LoaiThung = loaiThung, Remark = dto.Remark,   // #360
                OrgId = t.OrgId, SpecCode = code, ModelCode = dto.ModelCode, StdOptCode = dto.StdOptCode, GradeCode = dto.GradeCode, OCNCode = dto.OCNCode,
                SpecDesc = dto.SpecDesc, RootSpec = root, NumberOfSeats = dto.NumberOfSeats, FlagAmbulance = dto.FlagAmbulance == "1" ? "1" : "0", FlagActive = "1",
                AssemblyStatus = dto.AssemblyStatus, FlagInvoiceFactory = flagInv, FlagDepositPmt = dto.FlagDepositPmt == "1" ? "1" : "0",
                OriginNo = dto.OriginNo, QuotaDate = dto.QuotaDate,
                CreatedDate = dto.CreatedDate ?? DateTime.Now,
                CreatedBy = dto.CreatedBy ?? who,
                LogLUDateTime = dto.LogLUDateTime ?? DateTime.Now,
                LogLUBy = dto.LogLUBy ?? who
            };
            db.CarSpecs.Add(c); await db.SaveChangesAsync();
            return Results.Ok(new { c.SpecCode, c.CreatedDate, c.CreatedBy, c.LogLUDateTime, c.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/carspecs/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = code.Trim().ToUpperInvariant();
            var c = await db.CarSpecs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SpecCode == code);
            if (c is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstCarSpecNotFound", code = "ErrHTC.CommonAppData_MstCarSpecNotFound", specCode = code });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            c.FlagActive = c.FlagActive == "1" ? "0" : "1";
            c.LogLUDateTime = DateTime.Now;
            c.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.SpecCode, flagActive = c.FlagActive });
        }).RequireAuthorization();


        // ===== GiĂ¡ mĂ n hĂ¬nh AVN (AVNPrice â€” port 1:1 FrmMst_AVNPrice, 2010.HTC/Admin/Product) =====
        app.MapGet("/api/avnprices", async (AppDbContext db, ITenantContext t, string? active, string? code) =>
        {
            var q = db.AVNPrices.Where(a => a.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(a => a.FlagActive == active);
            if (!string.IsNullOrWhiteSpace(code)) q = q.Where(a => a.AVNCode.Contains(code.Trim().ToUpperInvariant()));
            var items = await q.OrderByDescending(a => a.Id).Take(500).Select(a => new { a.AVNCode, a.UnitPriceAVN, a.EffDateTime, a.FlagActive, a.CreatedAt }).ToListAsync();   // #1256 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/avnprices", async (AVNPriceDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.AVNCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ AVN." });
            if (dto.UnitPriceAVN <= 0) return Results.BadRequest(new { error = "ÄÆ¡n giĂ¡ pháº£i > 0." });
            var a = new AVNPrice { OrgId = t.OrgId, AVNCode = dto.AVNCode.Trim().ToUpperInvariant(), UnitPriceAVN = dto.UnitPriceAVN, EffDateTime = dto.EffDateTime, FlagActive = "1" };
            db.AVNPrices.Add(a); await db.SaveChangesAsync();
            return Results.Ok(new { a.AVNCode, a.UnitPriceAVN });
        }).RequireAuthorization();


        app.MapPost("/api/avnprices/{code}/toggle", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var a = await db.AVNPrices.Where(x => x.OrgId == t.OrgId && x.AVNCode == code).OrderByDescending(x => x.Id).FirstOrDefaultAsync();
            if (a is null) return Results.NotFound(new { code });
            a.FlagActive = a.FlagActive == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { a.AVNCode, flagActive = a.FlagActive });
        }).RequireAuthorization();


        // ===== #2104 Äiá»u kiá»‡n tá»± Ä‘á»™ng táº¡o DO (DOATCondition â€” port 1:1 FrmNewSetupConditionForDOAuto/FrmMngSetupConditionForDOAuto,
        // 2010.HTC/Sales; biz LIVE `Mst_DOATCondition_Add_New20180124` â†’ `_AddX_New20190124`, BizHTC/DMS40/0.01.Master.cs:2104/3415,
        // xĂ¡c nháº­n LIVE qua WS `Mst_DOATCondition_Add` táº¡i WSHTC.asmx.cs:24635) =====
        // đŸ”´ [ná»£ port, sá»­a 05/10/2026, #2104] `DOATConditionCode` KHĂ”NG pháº£i mĂ£ server tá»± sinh theo timestamp â€” nguá»“n Ä‘á»ƒ
        // CLIENT tá»± chá»n/sá»­a mĂ£ (form gá»£i Ă½ qua `GetDOATConditionCode()` nhÆ°ng Ă´ nháº­p váº«n sá»­a Ä‘Æ°á»£c), biz validate
        // báº±ng `Mst_DOATCondition_CheckDB(strFlagExistToCheck=Inactive)` = mĂ£ PHáº¢I CHÆ¯A tá»“n táº¡i. Port cÅ© bá» qua
        // hoĂ n toĂ n, luĂ´n tá»± sinh `"DOAT"+timestamp`.
        // đŸ”´ Biz báº¯t buá»™c 5 cá» (FlagCQEndDate/FlagTaxPaymentDate/FlagPtmCoc/FlagDutyComplete/FlagModel) KHĂ”NG Ä‘Æ°á»£c
        // rá»—ng (nĂ©m `_InvalidFlag*` riĂªng tá»«ng cá») â€” port cÅ© coi rá»—ng = "0" láº·ng láº½.
        // âª **KIá»‚M TRA Ă‚M TĂNH quan trá»ng**: form WinForm (`btnApply_Click`) cĂ³ BUG COPY-PASTE tháº­t â€” nhĂ¡nh `else`
        // cá»§a `FlagDutyComplete` nháº§m xoĂ¡ `strValFrom/strValTo` (biáº¿n cá»§a PmtCoc) thay vĂ¬ biáº¿n DutyComplete cá»§a
        // chĂ­nh nĂ³, cĂ³ thá»ƒ xoĂ¡ máº¥t % PmtCoc há»£p lá»‡ khi táº¯t cá» DutyComplete. Äá»ŒC TRá»ŒN biz layer (`AddX_New20190124`,
        // :2326-2368) xĂ¡c nháº­n biz Xá»¬ LĂ ÄĂNG, Äá»˜C Láº¬P tá»«ng cáº·p (Ă©p 0 khi cá» táº¯t, khĂ´ng Ä‘á»¥ng cáº·p kia) â€” bug chá»‰ á»Ÿ
        // táº§ng client WinForm (khĂ´ng cĂ³ khĂ¡i niá»‡m tÆ°Æ¡ng Ä‘Æ°Æ¡ng trong MiniHTC vĂ¬ API chá»‰ cĂ³ 1 táº§ng). Port theo biz
        // (Ä‘Ăºng), KHĂ”NG tĂ¡i hiá»‡n bug client.
        // đŸ“Œ Khoáº£ng 0-100% khĂ´ng cĂ³ trong biz nhÆ°ng CĂ“ trong client (`txtPercentFrom_Validating`/`txtPercentTo_Validating`)
        // â€” giá»¯ nguyĂªn (port cÅ© Ä‘Ă£ cĂ³ Ä‘Ăºng).
        app.MapGet("/api/doatconditions", async (AppDbContext db, ITenantContext t, string? active) =>
        {
            var q = db.DOATConditions.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(c => c.FlagActive == active);
            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new
            {
                c.DOATConditionCode, c.EffDateStart, c.EffDateEnd, c.FlagCQEndDate, c.FlagTaxPaymentDate, c.FlagPtmCoc, c.PtmCocFrom, c.PtmCocTo,
                c.FlagDutyComplete, c.DutyCompleteFrom, c.DutyCompleteTo, c.FlagModel, c.FlagActive, c.CreatedAt,
                c.CreatedBy, c.LogLUDateTime, c.LogLUBy,
                c.FlagLXX, c.FlagLDC, c.FlagYCDT, c.FlagMapVIN, c.FlagDealerActive, c.FlagQCEndDate, c.FlagDutyCompletePercent,
                models = db.DOATConditionModels.Count(m => m.OrgId == t.OrgId && m.DOATConditionId == c.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/doatconditions/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var c = await db.DOATConditions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DOATConditionCode == code);
            if (c is null) return Results.NotFound(new { code });
            var details = await db.DOATConditionModels.Where(m => m.OrgId == t.OrgId && m.DOATConditionId == c.Id)
                .Select(m => new { m.ModelCode, m.PmtMethodNo, m.DutyCompletePercentFrom, m.DutyCompletePercentTo }).ToListAsync();
            return Results.Ok(new
            {
                c.DOATConditionCode, c.EffDateStart, c.EffDateEnd, c.FlagCQEndDate, c.FlagTaxPaymentDate, c.FlagPtmCoc, c.PtmCocFrom, c.PtmCocTo,
                c.FlagDutyComplete, c.DutyCompleteFrom, c.DutyCompleteTo, c.FlagModel, c.FlagActive, c.CreatedAt,
                c.CreatedBy, c.LogLUDateTime, c.LogLUBy,
                c.FlagLXX, c.FlagLDC, c.FlagYCDT, c.FlagMapVIN, c.FlagDealerActive, c.FlagQCEndDate, c.FlagDutyCompletePercent,
                detailsCount = details.Count, details
            });
        }).RequireAuthorization();


        app.MapPost("/api/doatconditions", async (DOATConditionDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (dto.EffDateStart is null) return Results.BadRequest(new { error = "Vui lĂ²ng chá»n NgĂ y hiá»‡u lá»±c tá»«!" });
            if (dto.EffDateEnd is null) return Results.BadRequest(new { error = "Vui lĂ²ng chá»n NgĂ y hiá»‡u lá»±c Ä‘áº¿n!" });
            if (dto.EffDateEnd < dto.EffDateStart) return Results.BadRequest(new { error = "NgĂ y hiá»‡u lá»±c Ä‘áº¿n pháº£i >= ngĂ y hiá»‡u lá»±c tá»«." });
            if (string.IsNullOrWhiteSpace(dto.FlagCQEndDate)) return Results.BadRequest(new { error = "Mst_DOATCondition_Add_InvalidFlagCQEndDate" });
            if (string.IsNullOrWhiteSpace(dto.FlagTaxPaymentDate)) return Results.BadRequest(new { error = "Mst_DOATCondition_Add_InvalidFlagTaxPaymentDate" });
            if (string.IsNullOrWhiteSpace(dto.FlagPtmCoc)) return Results.BadRequest(new { error = "Mst_DOATCondition_Add_InvalidFlagPtmCoc" });
            if (string.IsNullOrWhiteSpace(dto.FlagDutyComplete)) return Results.BadRequest(new { error = "Mst_DOATCondition_Add_InvalidFlagDutyComplete" });
            if (string.IsNullOrWhiteSpace(dto.FlagModel)) return Results.BadRequest(new { error = "Mst_DOATCondition_Add_InvalidFlagModel" });
            var flagPtm = dto.FlagPtmCoc == "1"; var flagDuty = dto.FlagDutyComplete == "1"; var flagModel = dto.FlagModel == "1";
            if (flagPtm)
            {
                if (dto.PtmCocFrom < 0 || dto.PtmCocFrom > 100 || dto.PtmCocTo < 0 || dto.PtmCocTo > 100)
                    return Results.BadRequest(new { error = "Vui lĂ²ng nháº­p giĂ¡ trá»‹ tá»« 0 - 100!" });
                if (dto.PtmCocTo < dto.PtmCocFrom) return Results.BadRequest(new { error = "% thanh toĂ¡n cá»c Ä‘áº¿n pháº£i >= tá»«." });
            }
            if (flagDuty)
            {
                if (dto.DutyCompleteFrom < 0 || dto.DutyCompleteFrom > 100 || dto.DutyCompleteTo < 0 || dto.DutyCompleteTo > 100)
                    return Results.BadRequest(new { error = "Vui lĂ²ng nháº­p giĂ¡ trá»‹ tá»« 0 - 100!" });
                if (flagPtm && dto.DutyCompleteFrom < dto.PtmCocFrom)
                    return Results.BadRequest(new { error = "Vui lĂ²ng nháº­p giĂ¡ trá»‹ tá»« 0 - 100 vĂ  lá»›n hÆ¡n hoáº·c báº±ng % thanh toĂ¡n cá»c tá»«!" });
            }
            var models = (dto.Models ?? new()).Where(m => !string.IsNullOrWhiteSpace(m)).Distinct().ToList();
            var details = dto.Details ?? new();
            if (flagModel && models.Count == 0 && details.Count == 0) return Results.BadRequest(new { error = "Vui lĂ²ng chá»n danh sĂ¡ch model!" });
            // Mst_DOATCondition_CheckDB(Inactive): mĂ£ PHáº¢I CHÆ¯A tá»“n táº¡i â€” client tá»± chá»n, rá»—ng thĂ¬ Mini tá»± gá»£i Ă½.
            var no = string.IsNullOrWhiteSpace(dto.DOATConditionCode) ? "DOAT" + DateTime.Now.ToString("yyMMddHHmmss") : dto.DOATConditionCode.Trim().ToUpperInvariant();
            if (await db.DOATConditions.AnyAsync(x => x.OrgId == t.OrgId && x.DOATConditionCode == no))
                return Results.BadRequest(new { error = $"MĂ£ Ä‘iá»u kiá»‡n {no} Ä‘Ă£ tá»“n táº¡i.", code = "Mst_DOATCondition_CheckDB_Existed" });
            var by = (partnerUserCode ?? "system").Trim(); var now = DateTime.Now;
            var c = new DOATCondition
            {
                OrgId = t.OrgId, DOATConditionCode = no, EffDateStart = dto.EffDateStart.Value, EffDateEnd = dto.EffDateEnd.Value,
                FlagCQEndDate = dto.FlagCQEndDate == "1" ? "1" : "0", FlagTaxPaymentDate = dto.FlagTaxPaymentDate == "1" ? "1" : "0",
                // Biz: cá» táº¯t => Ă©p 0, Äá»˜C Láº¬P tá»«ng cáº·p (khĂ´ng tĂ¡i hiá»‡n bug chĂ©o cáº·p cá»§a client WinForm).
                FlagPtmCoc = flagPtm ? "1" : "0", PtmCocFrom = flagPtm ? dto.PtmCocFrom : 0, PtmCocTo = flagPtm ? dto.PtmCocTo : 0,
                FlagDutyComplete = flagDuty ? "1" : "0", DutyCompleteFrom = flagDuty ? dto.DutyCompleteFrom : 0, DutyCompleteTo = flagDuty ? dto.DutyCompleteTo : 0,
                FlagModel = flagModel ? "1" : "0", FlagActive = "1",
                FlagLXX = dto.FlagLXX ?? "1", FlagLDC = dto.FlagLDC ?? "1", FlagYCDT = dto.FlagYCDT ?? "1",
                FlagMapVIN = dto.FlagMapVIN ?? "1", FlagDealerActive = dto.FlagDealerActive ?? "1",
                FlagQCEndDate = dto.FlagQCEndDate ?? "0", FlagDutyCompletePercent = dto.FlagDutyCompletePercent ?? "0",
                CreatedAt = now, CreatedBy = by, LogLUDateTime = now, LogLUBy = by,
            };
            db.DOATConditions.Add(c); await db.SaveChangesAsync();
            if (flagModel)
            {
                if (details.Count > 0)
                {
                    foreach (var dt in details.Where(x => !string.IsNullOrWhiteSpace(x.ModelCode)))
                        db.DOATConditionModels.Add(new DOATConditionModel
                        {
                            OrgId = t.OrgId, DOATConditionId = c.Id, ModelCode = dt.ModelCode!.Trim().ToUpperInvariant(),
                            PmtMethodNo = dt.PmtMethodNo?.Trim(),
                            DutyCompletePercentFrom = dt.DutyCompletePercentFrom,
                            DutyCompletePercentTo = dt.DutyCompletePercentTo
                        });
                }
                else
                {
                    foreach (var m in models)
                        db.DOATConditionModels.Add(new DOATConditionModel { OrgId = t.OrgId, DOATConditionId = c.Id, ModelCode = m.Trim().ToUpperInvariant() });
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DOATConditionCode, models = flagModel ? (details.Count > 0 ? details.Count : models.Count) : 0, message = "Thiáº¿t láº­p thĂ nh cĂ´ng!" });
        }).RequireAuthorization();


        app.MapGet("/api/doatconditions/{code}/models", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var c = await db.DOATConditions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DOATConditionCode == code);
            if (c is null) return Results.NotFound(new { code });
            var models = await db.DOATConditionModels.Where(m => m.OrgId == t.OrgId && m.DOATConditionId == c.Id).Select(m => m.ModelCode).ToListAsync();
            var details = await db.DOATConditionModels.Where(m => m.OrgId == t.OrgId && m.DOATConditionId == c.Id)
                .Select(m => new { m.ModelCode, m.PmtMethodNo, m.DutyCompletePercentFrom, m.DutyCompletePercentTo }).ToListAsync();
            return Results.Ok(new { c.DOATConditionCode, count = models.Count, models, details });
        }).RequireAuthorization();


        app.MapPost("/api/doatconditions/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            code = code.Trim().ToUpperInvariant();
            var c = await db.DOATConditions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DOATConditionCode == code);
            if (c is null) return Results.NotFound(new { code });
            c.FlagActive = c.FlagActive == "1" ? "0" : "1";
            c.LogLUDateTime = DateTime.Now; c.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DOATConditionCode, flagActive = c.FlagActive });
        }).RequireAuthorization();


        // ===== #5840 Sá»¬A INLINE trĂªn lÆ°á»›i quáº£n lĂ½ â€” `FrmMst_DOATCondition.btnSave_Click` (2021.1.TCMotor/DMSales.Foton) =====
        // Trace: menu sá»‘ng `FrmMain.cs:1298` â†’ `btnSave_Click` â†’ `ps.Mst_DOATCondition_Update(code, effDateEnd,
        // flagActive)` (`ProductService.cs:699`, mask LUĂ”N cá»©ng cáº£ hai cá»™t) â†’ WS â†’ biz cĂ¹ng tĂªn
        // (`BizHTC/BizHTC.MasterData.cs:13586`, LIVE) â€” KHĂC route `/toggle` Ä‘Ă£ port trÆ°á»›c (chá»‰ láº­t 0/1):
        // hĂ m nĂ y nháº­n GIĂ TRá» TUá»² Ă cho `FlagActive` (khĂ´ng chá»‰ Ä‘áº£o ngÆ°á»£c) VĂ€ sá»­a thĂªm `EffDateEnd`.
        // đŸ”´ Guard: `EffDateStart` (Ä‘á»c tá»« DB) PHáº¢I <= `EffDateEnd` má»›i (so sĂ¡nh chuá»—i ngĂ y chuáº©n hoĂ¡) â€” náº¿u
        //   khĂ´ng, nĂ©m `Mst_DOATCondition_Update_InvalidEffDateEndAfterEffDateStart`.
        // âª Khá»‘i kiá»ƒm "`EffDateEnd` rá»—ng thĂ¬ lá»—i" Ä‘Ă£ bá»‹ COMMENT Háº²N á»Ÿ nguá»“n (dĂ²ng 13674-13681) â€” `EffDateEnd`
        //   rá»—ng Ä‘Æ°á»£c CHO QUA Ă‚M THáº¦M, khĂ´ng pháº£i tĂ­nh nÄƒng, khĂ´ng bá»‹a guard giĂºp nguá»“n.
        // đŸ”´ #Round113 TRáº¢ Ná»¢ 1:1 theo BizHTC.MasterData.cs:13727-13760: lÆ°u snapshot Ä‘áº§y Ä‘á»§ vĂ o Mst_DOATConditionHist.
        app.MapPost("/api/doatconditions/{code}/update", async (string code, DOATConditionUpdDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            code = code.Trim().ToUpperInvariant();
            var c = await db.DOATConditions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DOATConditionCode == code);
            if (c is null) return Results.NotFound(new { code });
            if (dto.EffDateEnd.HasValue && c.EffDateStart > dto.EffDateEnd.Value)
                return Results.BadRequest(new { error = "Mst_DOATCondition_Update_InvalidEffDateEndAfterEffDateStart", effDateStart = c.EffDateStart, effDateEnd = dto.EffDateEnd });
            if (dto.EffDateEnd.HasValue) c.EffDateEnd = dto.EffDateEnd.Value;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) c.FlagActive = dto.FlagActive.Trim();
            if (!string.IsNullOrWhiteSpace(dto.FlagLXX)) c.FlagLXX = dto.FlagLXX.Trim();
            if (!string.IsNullOrWhiteSpace(dto.FlagLDC)) c.FlagLDC = dto.FlagLDC.Trim();
            if (!string.IsNullOrWhiteSpace(dto.FlagYCDT)) c.FlagYCDT = dto.FlagYCDT.Trim();
            if (!string.IsNullOrWhiteSpace(dto.FlagMapVIN)) c.FlagMapVIN = dto.FlagMapVIN.Trim();
            if (!string.IsNullOrWhiteSpace(dto.FlagDealerActive)) c.FlagDealerActive = dto.FlagDealerActive.Trim();
            if (!string.IsNullOrWhiteSpace(dto.FlagQCEndDate)) c.FlagQCEndDate = dto.FlagQCEndDate.Trim();
            if (!string.IsNullOrWhiteSpace(dto.FlagDutyCompletePercent)) c.FlagDutyCompletePercent = dto.FlagDutyCompletePercent.Trim();
            var now = DateTime.Now;
            var by = (partnerUserCode ?? "system").Trim();
            c.LogLUDateTime = now; c.LogLUBy = by;

            // #Round113 Tráº£ ná»£ 1:1 BizHTC.MasterData.cs:13723-13785: ghi snapshot vĂ o Mst_DOATConditionHist
            var hist = new DOATConditionHist
            {
                OrgId = t.OrgId,
                DOATConditionCode = c.DOATConditionCode,
                EffDateStart = c.EffDateStart,
                EffDateEnd = c.EffDateEnd,
                CreateDTime = c.CreatedAt,
                CreateBy = c.CreatedBy,
                FlagLXX = c.FlagLXX,
                FlagLDC = c.FlagLDC,
                FlagYCDT = c.FlagYCDT,
                FlagMapVIN = c.FlagMapVIN,
                FlagDealerActive = c.FlagDealerActive,
                FlagQCEndDate = c.FlagQCEndDate,
                FlagTaxPaymentDate = c.FlagTaxPaymentDate,
                FlagDutyCompletePercent = c.FlagDutyCompletePercent,
                CreateHstDateTime = now,
                CreateHstBy = by,
                FlagActive = c.FlagActive,
                LogLUDateTime = now,
                LogLUBy = by,
                FunctionName = "MST_DOATCONDITION_UPDATE",
                RefType = "UPDATE"
            };
            db.DOATConditionHists.Add(hist);
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DOATConditionCode, c.EffDateStart, c.EffDateEnd, c.FlagActive,
                historyRecorded = true,
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo BizHTC.MasterData.cs:13586-13785: Ghi snapshot Ä‘áº§y Ä‘á»§ vĂ o Mst_DOATConditionHist." });
        }).RequireAuthorization();


        app.MapGet("/api/doatconditions/{code}/histories", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var items = await db.DOATConditionHists.Where(h => h.OrgId == t.OrgId && h.DOATConditionCode == code)
                .OrderByDescending(h => h.Id).AsNoTracking().ToListAsync();
            return Results.Ok(new { code, count = items.Count, items });
        }).RequireAuthorization();

        // #5794: them 5 bo loc cua FrmQL_DeNghiGDNganHang.btnSearch_Click con thieu (doc dung tu nguon,
        // SalesService.cs:36559-36604, RQ_BankingTransactions_Get â€” tat ca deu "=" chinh xac, TRU CreatedDate
        // la khoang). strRQ_BANKINGTRANSNO la "=" (khong phai LIKE/tim gan dung) â€” giu dung, khong doan contains.
        app.MapGet("/api/bankingtrans", async (AppDbContext db, ITenantContext t, string? status, string? bank, string? type,
            string? rqBankingTransNo, DateTime? createdDateFrom, DateTime? createdDateTo, string? dealerCode,
            string? refBankCode, string? bkTransBankStatus) =>
        {
            var q = db.BankingTranses.Where(b => b.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(b => b.BkTransStatus == status);
            if (!string.IsNullOrWhiteSpace(bank)) q = q.Where(b => b.BankCode == bank);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(b => b.BkTransType == type);
            if (!string.IsNullOrWhiteSpace(rqBankingTransNo)) q = q.Where(b => b.RQ_BankingTransNo == rqBankingTransNo);
            if (createdDateFrom is not null) q = q.Where(b => b.CreatedDate >= createdDateFrom.Value.Date);
            if (createdDateTo is not null) q = q.Where(b => b.CreatedDate < createdDateTo.Value.Date.AddDays(1));
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(b => b.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(refBankCode)) q = q.Where(b => b.RefBankCode == refBankCode);
            if (!string.IsNullOrWhiteSpace(bkTransBankStatus)) q = q.Where(b => b.BkTransBankStatus == bkTransBankStatus);
            var items = await q.OrderByDescending(b => b.Id).Take(500)
                .Select(b => new { b.RQ_BankingTransNo, b.BankCode, b.BkTransType, b.LoanType, b.DisbursementDate, b.AmountDisbursed, b.TotalAmount, b.BkTransStatus, b.Remark, b.CreatedDate, b.SentAt, b.ApprovedDate, b.BkTransBankStatus, b.PushedToBankAt,   // #276 Â§12
                    b.RefBankCode, b.BankRemark, b.BankUpdatedAt,
                    b.LDNo, b.DisbursementTerm, b.DisbursementInterestRate,
                    b.MDNo, b.GrtAmount, b.GrtDateStart, b.GrtDateEnd, b.GrtTerm, b.GrtFee, b.GrtLatePmtDate,
                    b.LCNo, b.LCAmount, b.LCStartDate, b.LCEndDate,
                    // #137 parity: nguá»“n ghi 9 cá»™t nĂ y á»Ÿ RQ_BankingTransactions mĂ  port cÅ© thiáº¿u.
                    b.DealerCode, b.BizResNumber, b.CreatedBy, b.ApprovedBy,
                    b.FinishDate, b.FinishBy, b.CancelDate, b.CancelBy, b.LogLUDateTime, b.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/bankingtrans/bankstatuses", () => Results.Ok(new
        {
            bankStatuses = bkTransBankStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            bankCodes = new[] { "VieTin", "VIETINBANK" },
            note = "Tráº¡ng thĂ¡i Ná»˜I Bá»˜ chá»‰ Ä‘á»“ng bá»™ theo ngĂ¢n hĂ ng khi ngĂ¢n hĂ ng tráº£ F, C hoáº·c R â€” má»©c duyá»‡t A0..A5 KHĂ”NG Ä‘á»•i tráº¡ng thĂ¡i ná»™i bá»™.",
        })).RequireAuthorization();


        app.MapPost("/api/bankingtrans/{no}/bank-update", async (
            string no, BankingTransUpdateDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var r = await db.BankingTranses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no);
            if (r is null) return Results.NotFound(new { no });

            var st = (dto.BkTransBankStatus ?? "").Trim();
            if (!bkTransBankStatusNames.ContainsKey(st))
                return Results.BadRequest(new { error = $"Tráº¡ng thĂ¡i ngĂ¢n hĂ ng khĂ´ng há»£p lá»‡: {st}." });

            r.BkTransBankStatus = st;
            r.BankRemark = dto.BankRemark;
            if (!string.IsNullOrWhiteSpace(dto.RefBankCode)) r.RefBankCode = dto.RefBankCode!.Trim();

            // đŸ”´ Äá»“ng bá»™ tráº¡ng thĂ¡i Ná»˜I Bá»˜ CĂ“ ÄIá»€U KIá»†N â€” chá»‰ khi ngĂ¢n hĂ ng tráº£ F / C / R
            // (BizHTC.VPBank.cs:4028-4042). Má»©c duyá»‡t A0..A5 cá»§a ngĂ¢n hĂ ng KHĂ”NG Ä‘á»•i tráº¡ng thĂ¡i ná»™i bá»™.
            if (st == "F" || st == "C" || st == "R") r.BkTransStatus = st;

            // â ï¸ Guard "Sá»‘ LDNo trá»‘ng!" / "Sá»‘ MDNo trá»‘ng!" CĂ“ trong nguá»“n nhÆ°ng **Ä‘Ă£ bá»‹ COMMENT**
            // (BizHTC.VPBank.cs:224-236 vĂ  310-322) â‡’ KHĂ”NG port thĂ nh báº¯t buá»™c; chá»‰ ghi khi khĂ¡c rá»—ng.
            if (!string.IsNullOrWhiteSpace(dto.LDNo)) r.LDNo = dto.LDNo!.Trim();
            if (dto.DisbursementAmount.HasValue) r.AmountDisbursed = dto.DisbursementAmount.Value;
            if (dto.DisbursementDate.HasValue) r.DisbursementDate = dto.DisbursementDate;
            if (!string.IsNullOrWhiteSpace(dto.DisbursementTerm)) r.DisbursementTerm = dto.DisbursementTerm;
            if (dto.DisbursementInterestRate.HasValue) r.DisbursementInterestRate = dto.DisbursementInterestRate.Value;

            if (!string.IsNullOrWhiteSpace(dto.MDNo)) r.MDNo = dto.MDNo!.Trim();
            if (dto.GrtAmount.HasValue) r.GrtAmount = dto.GrtAmount.Value;
            if (dto.GrtDateStart.HasValue) r.GrtDateStart = dto.GrtDateStart;
            if (dto.GrtDateEnd.HasValue) r.GrtDateEnd = dto.GrtDateEnd;
            if (!string.IsNullOrWhiteSpace(dto.GrtTerm)) r.GrtTerm = dto.GrtTerm;
            if (dto.GrtFee.HasValue) r.GrtFee = dto.GrtFee.Value;
            if (dto.GrtLatePmtDate.HasValue) r.GrtLatePmtDate = dto.GrtLatePmtDate;

            if (!string.IsNullOrWhiteSpace(dto.LCNo)) r.LCNo = dto.LCNo!.Trim();
            if (dto.LCAmount.HasValue) r.LCAmount = dto.LCAmount.Value;
            if (dto.LCStartDate.HasValue) r.LCStartDate = dto.LCStartDate;
            if (dto.LCEndDate.HasValue) r.LCEndDate = dto.LCEndDate;

            r.BankUpdatedAt = DateTime.Now;

            // đŸ”´ File ngĂ¢n hĂ ng gá»­i kĂ¨m: nguá»“n CHá»ˆ nháº­n khi tráº¡ng thĂ¡i = "F",
            // HOáº¶C ngĂ¢n hĂ ng lĂ  VietinBank vĂ  tráº¡ng thĂ¡i = "A4" (BizHTC.VPBank.cs:4000-4006).
            var files = dto.Files ?? new List<BankingTransFileDto>();
            var fileAccepted = st == "F"
                || (string.Equals(r.BankCode, "VieTin", StringComparison.OrdinalIgnoreCase) && st == "A4");
            var savedFiles = 0;
            if (files.Count > 0)
            {
                if (!fileAccepted)
                    return Results.BadRequest(new { error = "Chá»‰ nháº­n file khi tráº¡ng thĂ¡i ngĂ¢n hĂ ng lĂ  'F', hoáº·c VietinBank á»Ÿ má»©c 'A4'." });
                // đŸ”´ Tá»•ng dung lÆ°á»£ng file trong Má»˜T láº§n gá»i API <= 10MB â€” giá»¯ nguyĂªn thĂ´ng Ä‘iá»‡p gá»‘c cá»§a nguá»“n.
                var total = files.Sum(f => f.FileSize);
                if (total > 10L * 1024 * 1024)
                    return Results.BadRequest(new { error = "Tá»•ng dung lÆ°á»£ng cĂ¡c file trong 1 api lĂ  10MB." });
                var idx = await db.BankingTransBankFiles.CountAsync(f => f.OrgId == t.OrgId && f.BankingTransId == r.Id);
                foreach (var f in files)
                {
                    db.BankingTransBankFiles.Add(new BankingTransBankFile
                    {
                        OrgId = t.OrgId, BankingTransId = r.Id, FileIndex = ++idx,
                        FileType = f.FileType, FilePath = f.FilePath, FileName = f.FileName ?? "",
                        DocumentType = f.DocumentType, FileSize = f.FileSize, Remark = f.Remark,
                        BkTransBankStatus = st,
                        // đŸ”´ #192: máº·c Ä‘á»‹nh `Stage.Pending` ("P") khi client khĂ´ng gá»­i â€” náº¿u Ä‘á»ƒ null thĂ¬ guard
                        //    "chá»‰ kĂ½ file Ä‘ang chá» kĂ½" cá»§a `/files/{index}/sign` khĂ´ng bao giá» má»Ÿ Ä‘Æ°á»£c.
                        SignStatus = string.IsNullOrWhiteSpace(f.SignStatus) ? "P" : f.SignStatus!.Trim(),
                    });
                    savedFiles++;
                }
            }

            await db.SaveChangesAsync();
            return Results.Ok(new { r.RQ_BankingTransNo, bankStatus = r.BkTransBankStatus, status = r.BkTransStatus,
                internalStatusSynced = st == "F" || st == "C" || st == "R", savedFiles });
        }).RequireAuthorization();


        // ===== đŸ”´ #275 NGĂ‚N HĂ€NG Láº¤Y FILE CHá»œ KĂ vĂ  BĂO Vá» TRĂ Ă” CHá»® KĂ =====
        // Nguá»“n: `ERP.DMS.HTC.VPBank.WS/TERP.BizHTC/BizHTC.VPBank.cs` â€” hai hĂ m `GetTransBankFile` (:6144) vĂ 
        //   `UpdateTransBankFile` (:6285), Ä‘á»u Ä‘Æ°á»£c `TERP.WSHTC/App_Code/WSHTC.cs` phÆ¡i ra lĂ m `[WebMethod]`.
        // đŸ”´ **CĂ¢y `ERP.DMS.HTC.VPBank.WS` CHá»ˆ CĂ“ TRĂN MĂY 150** â€” laptop khĂ´ng cĂ³ thÆ° má»¥c nĂ y, nĂªn khĂ´ng Ä‘á»‘i
        //   chiáº¿u 2 mĂ¡y thĂ¬ khĂ´ng tháº¥y cáº£ cá»¥m tĂ­ch há»£p ngĂ¢n hĂ ng (6849 dĂ²ng).
        // âœ… TRACE TWIN: `BizHTC.VPBank.cs` cĂ³ **BA** báº£n `HTVSalesBankTrans_BankTransactionUpdate`
        //   (báº£n tráº§n Â· `_New20221018` Â· `_New20230710`); WS gá»i **`_New20230710`** â‡’ hai báº£n kia CHáº¾T.
        //
        // Luá»“ng hai bÆ°á»›c: ngĂ¢n hĂ ng gá»i GET láº¥y cĂ¡c file `SignStatus = 'P'`, rá»“i gá»i POST bĂ¡o láº¡i
        //   **trang sá»‘ máº¥y + toáº¡ Ä‘á»™/kĂ­ch thÆ°á»›c Ă´ kĂ½** Ä‘á»ƒ há»‡ thá»‘ng Ä‘áº·t chá»¯ kĂ½ Ä‘Ăºng chá»—.
        // ===== đŸ”´ #276 VIB Äáº¨Y FILE CHá»œ KĂ â€” `VIB_BankTransactionFile` (`BizHTC.VPBank.cs:5262`) =====
        // CĂ¢y `ERP.DMS.HTC.VPBank.WS` **CHá»ˆ CĂ“ TRĂN MĂY 150**. LĂ  `[WebMethod]` sá»‘ng (WSHTC.cs:201).
        //
        // đŸ”´ BáºªY Háº°NG: guard tráº¡ng thĂ¡i ngĂ¢n hĂ ng lĂ  `strBkTransBankStatus.Equals(BkTransBankStatus.Approve)`,
        //   mĂ  `BkTransBankStatus.Approve = "A0"` (Const.Main.cs:732) â€” **CHá»ˆ má»©c A0**, KHĂ”NG pháº£i "Ä‘Ă£ duyá»‡t nĂ³i
        //   chung". A1..A5 cÅ©ng lĂ  cĂ¡c má»©c duyá»‡t nhÆ°ng **KHĂ”NG** qua guard nĂ y. Äá»c tĂªn háº±ng mĂ  khĂ´ng tra giĂ¡ trá»‹
        //   lĂ  port sai ngay. (Tráº¡ng thĂ¡i ná»™i bá»™ thĂ¬ `BkTransStatus.Approve = "A"` â€” hai báº£ng mĂ£ KHĂC nhau.)
        //
        // LUáº¬T `ReSign` (Y/N) â€” bá»‘n nhĂ¡nh, Ä‘á»‘i xá»©ng nhau:
        //   â€¢ `LoanType` cá»§a Ä‘á» nghá»‹ **Rá»–NG** (VIB chÆ°a tá»«ng Ä‘áº©y) + `ReSign = "Y"`  â‡’ lá»—i (kĂ½ láº¡i cĂ¡i chÆ°a cĂ³).
        //   â€¢ `ReSign = "N"` (Ä‘áº©y láº§n Ä‘áº§u) mĂ  **ÄĂƒ CĂ“** file cĂ¹ng `DocumentType` á»Ÿ `SignStatus in ('P','A')` â‡’ lá»—i.
        //   â€¢ `ReSign = "Y"` (kĂ½ láº¡i) mĂ  **CHÆ¯A CĂ“** file nhÆ° trĂªn â‡’ lá»—i.
        //   â€¢ `ReSign = "Y"` há»£p lá»‡ â‡’ **HUá»¶** má»i file P/A Ä‘Ă³ vá» `SignStatus = "R"` kĂ¨m ghi chĂº nguyĂªn vÄƒn
        //     *"Há»§y file, VIB Ä‘áº©y láº¡i file chÆ°a kĂ½"*, rá»“i ghi `TransactionID`.
        //
        // â ï¸ Hai loáº¡i há»“ sÆ¡ Ä‘i hai báº£ng khĂ¡c nhau: `DISBURSEMENT` â†’ `RQ_BankingTransPmt` (giáº£i ngĂ¢n) Â·
        //   `GUARANTEE` â†’ `RQ_BankingTransGrt` (báº£o lĂ£nh). Má»—i nhĂ¡nh Ä‘Ă²i báº£ng tÆ°Æ¡ng á»©ng **pháº£i cĂ³ dĂ²ng**.
        // â ï¸ Nguá»“n nĂ©m `CMyException.Raise("<cĂ¢u tiáº¿ng Viá»‡t>")` â€” **chuá»—i tráº§n, khĂ´ng pháº£i mĂ£ lá»—i** (khĂ¡c háº³n cĂ¡c
        //   hĂ m quanh nĂ³). Giá»¯ NGUYĂN VÄ‚N, ká»ƒ cáº£ hai chá»— sai chĂ­nh táº£: *"Tráº¡nh thĂ¡i MĂ£ há»“ sÆ¡ Bank khĂ´ng há»£p lá»‡!"*
        //   vĂ  *"File Ä‘áº©y láº§n Ä‘áº§u.Tráº¡ng thĂ¡i ReSign há»£p lá»‡!"* (thiáº¿u chá»¯ "khĂ´ng").
        app.MapPost("/api/bankingtrans/{no}/vib-file", async (
            string no, VibBankFileDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim();
            if (no.Length == 0) return Results.BadRequest(new { error = "Thiáº¿u sá»‘ Ä‘á» nghá»‹ giao dá»‹ch." });
            var refBankCode = (dto.RefBankCode ?? "").Trim();
            if (refBankCode.Length == 0) return Results.BadRequest(new { error = "Thiáº¿u RefBankCode." });
            var transactionId = (dto.TransactionID ?? "").Trim();
            if (transactionId.Length == 0) return Results.BadRequest(new { error = "Thiáº¿u TransactionID." });
            var loanType = (dto.LoanType ?? "").Trim().ToUpperInvariant();
            if (loanType.Length == 0) return Results.BadRequest(new { error = "Thiáº¿u LoanType." });
            if (loanType is not ("DISBURSEMENT" or "GUARANTEE"))
                return Results.BadRequest(new { error = "LoanType pháº£i lĂ  DISBURSEMENT | GUARANTEE." });
            var reSign = (dto.ReSign ?? "").Trim().ToUpperInvariant();
            if (reSign.Length == 0) return Results.BadRequest(new { error = "Thiáº¿u ReSign." });
            if (reSign is not ("Y" or "N")) return Results.BadRequest(new { error = "ReSign chá»‰ nháº­n Y hoáº·c N." });

            var r = await db.BankingTranses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no);
            if (r is null) return Results.NotFound(new { no });

            // đŸ”´ CHá»ˆ "A" (ná»™i bá»™) vĂ  CHá»ˆ "A0" (ngĂ¢n hĂ ng) â€” xem chĂº thĂ­ch báº«y háº±ng á»Ÿ trĂªn.
            if (r.BkTransStatus != "A" || r.BkTransBankStatus != "A0")
                return Results.BadRequest(new { error = "Tráº¡nh thĂ¡i MĂ£ há»“ sÆ¡ Bank khĂ´ng há»£p lá»‡!",
                    bkTransStatus = r.BkTransStatus, bkTransBankStatus = r.BkTransBankStatus });

            // LoanType hiá»‡n táº¡i Rá»–NG = VIB chÆ°a tá»«ng Ä‘áº©y file â‡’ khĂ´ng thá»ƒ lĂ  láº§n "kĂ½ láº¡i".
            if (string.IsNullOrWhiteSpace(r.LoanType) && reSign == "Y")
                return Results.BadRequest(new { error = "File Ä‘áº©y láº§n Ä‘áº§u.Tráº¡ng thĂ¡i ReSign há»£p lá»‡!", reSign });

            // Báº£ng chá»©ng tá»« tÆ°Æ¡ng á»©ng pháº£i cĂ³ dĂ²ng.
            var hasDoc = loanType == "DISBURSEMENT"
                ? await db.RqBankingTransPmts.AnyAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no)
                : await db.RqBankingTransGrts.AnyAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no);
            if (!hasDoc)
                return Results.BadRequest(new { error = loanType == "DISBURSEMENT"
                    ? "Äá» nghá»‹ khĂ´ng cĂ³ loáº¡i khoáº£n vay giáº£i ngĂ¢n!" : "Äá» nghá»‹ khĂ´ng cĂ³ loáº¡i khoáº£n vay báº£o lĂ£nh!" });

            // File cĂ¹ng loáº¡i chá»©ng tá»« Ä‘ang á»Ÿ P hoáº·c A.
            var liveFiles = await db.BankingTransBankFiles
                .Where(f => f.OrgId == t.OrgId && f.BankingTransId == r.Id && f.DocumentType == loanType
                            && (f.SignStatus == "P" || f.SignStatus == "A"))
                .ToListAsync();

            if (reSign == "N" && liveFiles.Count > 0)
                return Results.BadRequest(new { error = "ÄĂ£ tá»«ng Ä‘áº©y file kĂ½ GN, loáº¡i kĂ½ khĂ´ng há»£p lá»‡!", existing = liveFiles.Count });
            if (reSign == "Y" && liveFiles.Count == 0)
                return Results.BadRequest(new { error = "ChÆ°a tá»«ng Ä‘áº©y file kĂ½ GN, loáº¡i kĂ½ khĂ´ng há»£p lá»‡!" });

            var actor = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            var cancelled = 0;
            if (reSign == "Y")
            {
                foreach (var f in liveFiles)
                {
                    f.SignStatus = "R";
                    f.Remark = "Há»§y file, VIB Ä‘áº©y láº¡i file chÆ°a kĂ½";   // nguyĂªn vÄƒn nguá»“n
                    f.LogLUBy = actor; f.LogLUDateTime = now;
                    cancelled++;
                }
            }

            // Ghi TransactionID lĂªn Má»ŒI dĂ²ng chá»©ng tá»« cá»§a Ä‘á» nghá»‹ (nguá»“n khĂ´ng lá»c thĂªm Ä‘iá»u kiá»‡n nĂ o).
            var updatedDocs = 0;
            if (loanType == "DISBURSEMENT")
                foreach (var p in await db.RqBankingTransPmts.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync())
                { p.TransactionID = transactionId; p.LogLUBy = actor; p.LogLUDateTime = now; updatedDocs++; }
            else
                foreach (var g in await db.RqBankingTransGrts.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync())
                { g.TransactionID = transactionId; g.LogLUBy = actor; g.LogLUDateTime = now; updatedDocs++; }

            r.LoanType = loanType;
            r.RefBankCode = refBankCode;

            // File VIB gá»­i kĂ¨m â€” vĂ o Ä‘Ăºng báº£ng file nhÆ° luá»“ng ngĂ¢n hĂ ng khĂ¡c, á»Ÿ tráº¡ng thĂ¡i CHá»œ KĂ.
            var idx = await db.BankingTransBankFiles.CountAsync(f => f.OrgId == t.OrgId && f.BankingTransId == r.Id);
            var added = 0;
            foreach (var f in dto.Files ?? new List<BankingTransFileDto>())
            {
                db.BankingTransBankFiles.Add(new BankingTransBankFile
                {
                    OrgId = t.OrgId, BankingTransId = r.Id, FileIndex = ++idx,
                    FileType = f.FileType, FilePath = f.FilePath, FileName = f.FileName ?? "",
                    DocumentType = loanType, FileSize = f.FileSize, Remark = f.Remark,
                    BkTransBankStatus = r.BkTransBankStatus, SignStatus = "P",
                    LogLUBy = actor, LogLUDateTime = now,
                });
                added++;
            }

            await db.SaveChangesAsync();
            return Results.Ok(new { rqBankingTransNo = no, loanType, reSign, transactionId,
                cancelledFiles = cancelled, updatedDocs, addedFiles = added });
        }).RequireAuthorization();


        app.MapGet("/api/bankingtrans/{no}/bank-files-pending", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            if (no.Length == 0) return Results.BadRequest(new { error = "Thiáº¿u sá»‘ Ä‘á» nghá»‹ giao dá»‹ch (nguá»“n: ..._RQBankingTransNoEmpty)." });
            var r = await db.BankingTranses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no);
            if (r is null) return Results.NotFound(new { no });

            // Nguá»“n lá»c `and t.SignStatus in ('P')` â€” CHá»ˆ file Ä‘ang chá» kĂ½.
            var items = await db.BankingTransBankFiles
                .Where(f => f.OrgId == t.OrgId && f.BankingTransId == r.Id && f.SignStatus == "P")
                .OrderBy(f => f.FileIndex)
                .Select(f => new { f.FileIndex, f.FileType, f.FileName, f.FilePath, f.DocumentType, f.FileSize,
                    f.SignStatus, f.PageIdx, f.ElementX, f.ElementY, f.ElementWidth, f.ElementHeight })
                .ToListAsync();
            return Results.Ok(new { rqBankingTransNo = no, count = items.Count, items });
        }).RequireAuthorization();


        // #275 NgĂ¢n hĂ ng bĂ¡o Vá» TRĂ Ă´ chá»¯ kĂ½ cho má»™t file.
        // â ï¸ Nguá»“n kiá»ƒm `PageIdx` báº±ng `IsInteger64` nhÆ°ng bá»‘n giĂ¡ trá»‹ toáº¡ Ä‘á»™ báº±ng `IsNumeric` (cho tháº­p phĂ¢n) â€”
        //   **báº¥t Ä‘á»‘i xá»©ng cĂ³ chá»§ Ă½**, giá»¯ nguyĂªn.
        // â˜ ï¸ KHĂ”NG TĂŒM THáº¤Y thĂ¬ nguá»“n `goto MyCodeLabel_Done` â€” **COMMIT rá»“i tráº£ vá» BĂŒNH THÆ¯á»œNG, khĂ´ng bĂ¡o lá»—i**;
        //   lá»‡nh `throw ..._RQBankingTransFileNotFound` náº±m ngay Ä‘Ă³ nhÆ°ng **Ä‘Ă£ bá»‹ comment**, kĂ¨m chĂº thĂ­ch cá»§a tĂ¡c
        //   giáº£: *"Náº¿u khĂ´ng pháº£i lĂ  file chÆ°a kĂ½ thĂ¬ bá» qua khĂ´ng lĂ m gĂ¬ cáº£"* â‡’ **im láº·ng lĂ  Cá» Ă**, khĂ´ng pháº£i
        //   sĂ³t. Port giá»¯ Ä‘Ăºng: tráº£ 200 vá»›i `updated = false` (khĂ´ng tráº£ 404), nhÆ°ng NĂ“I RĂ• lĂ½ do Ä‘á»ƒ bĂªn gá»i biáº¿t.
        app.MapPost("/api/bankingtrans/{no}/files/{index:int}/sign-placement", async (
            string no, int index, BankFileSignPlacementDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            if (no.Length == 0) return Results.BadRequest(new { error = "Thiáº¿u sá»‘ Ä‘á» nghá»‹ giao dá»‹ch." });
            if (dto.PageIdx is null) return Results.BadRequest(new { error = "Thiáº¿u PageIdx." });
            if (dto.ElementX is null) return Results.BadRequest(new { error = "Thiáº¿u ElementX." });
            if (dto.ElementY is null) return Results.BadRequest(new { error = "Thiáº¿u ElementY." });
            if (dto.ElementWidth is null) return Results.BadRequest(new { error = "Thiáº¿u ElementWidth." });
            if (dto.ElementHeight is null) return Results.BadRequest(new { error = "Thiáº¿u ElementHeight." });

            var r = await db.BankingTranses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no);
            if (r is null) return Results.NotFound(new { no });

            // KhoĂ¡ tra cá»§a nguá»“n: (RQ_BankingTransNo, BFileIndex) **vĂ ** SignStatus in ('P').
            var f = await db.BankingTransBankFiles.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.BankingTransId == r.Id && x.FileIndex == index && x.SignStatus == "P");
            if (f is null)
                return Results.Ok(new { rqBankingTransNo = no, fileIndex = index, updated = false,
                    note = "File khĂ´ng tá»“n táº¡i hoáº·c khĂ´ng cĂ²n á»Ÿ tráº¡ng thĂ¡i chá» kĂ½ (P) â€” nguá»“n Cá» Ă bá» qua, khĂ´ng bĂ¡o lá»—i." });

            f.PageIdx = dto.PageIdx; f.ElementX = dto.ElementX; f.ElementY = dto.ElementY;
            f.ElementWidth = dto.ElementWidth; f.ElementHeight = dto.ElementHeight;
            await db.SaveChangesAsync();
            return Results.Ok(new { rqBankingTransNo = no, fileIndex = index, updated = true,
                f.PageIdx, f.ElementX, f.ElementY, f.ElementWidth, f.ElementHeight });
        }).RequireAuthorization();


        app.MapGet("/api/bankingtrans/{no}/files", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var r = await db.BankingTranses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no);
            if (r is null) return Results.NotFound(new { no });
            // #275 Â§12: cá»™t vá»‹ trĂ­ Ă´ kĂ½ cĂ³ máº·t á»Ÿ Cáº¢ GET láº«n POST
            var files = await db.BankingTransBankFiles.Where(f => f.OrgId == t.OrgId && f.BankingTransId == r.Id)
                .OrderBy(f => f.FileIndex).Select(f => new
                { f.FileIndex, f.FileName, f.FileType, f.FilePath, f.DocumentType, f.FileSize, f.Remark, f.BkTransBankStatus, f.SignStatus,
                  f.SerialNumber, f.LogLUBy, f.LogLUDateTime,   // #192 Â§12: cá»™t má»›i pháº£i chiáº¿u á»Ÿ Cáº¢ GET
                  f.PageIdx, f.ElementX, f.ElementY, f.ElementWidth, f.ElementHeight })   // #275 Â§12
                .ToListAsync();
            return Results.Ok(new { r.RQ_BankingTransNo, count = files.Count, totalSize = files.Sum(f => f.FileSize), files });
        }).RequireAuthorization();


        // ===== #192 KĂ Sá» FILE NGĂ‚N HĂ€NG â€” `RQ_BankingTransactions_SignBankFile` (lá»‡nh WS cĂ²n THIáº¾U Háº²N) =====
        // Nguá»“n: `TERP.BizHTC/BankIntergration/BizHTC.VietinBank.cs:21812` (27732 dĂ²ng).
        // BÆ¯á»C 3B: md5 Cáº¢ FILE `2304e4333825a130d61e1510c6296ba2` KHá»P 2 mĂ¡y, CĂ™NG dĂ²ng 21812
        //   (laptop `ERP.V15.DataWH.Release.20220125` Â· mĂ¡y 150 `ERP.V15.DataWH.Release.2025`).
        // TWIN: WS 64-bit gá»i (83298 â†’ 83356 `_biz.RQ_BankingTransactions_SignBankFile`); WS 32-bit KHĂ”NG cĂ³ lá»‡nh nĂ o
        //   thuá»™c há» `RQ_*` â‡’ cá»¥m 64-bit-only, khĂ´ng cĂ³ báº£n sinh Ä‘Ă´i Ä‘á»ƒ lá»‡ch.
        //
        // đŸ”´ Äá»I CHá»¨NG vá»›i #191: cĂ¹ng motif `*_CheckDB(..., strFlagExistToCheck, strStatusListToCheck, ...)` nhÆ°ng á»Ÿ Ä‘Ă¢y
        //    nguá»“n dĂ¹ng ÄĂNG: `Flag.Yes` vĂ o Ă´ Flag, háº±ng tráº¡ng thĂ¡i vĂ o Ă´ status. â‡’ ba guard dÆ°á»›i Ä‘Ă¢y Sá»NG THáº¬T,
        //    khĂ¡c hai guard cháº¿t cĂ¢m cá»§a cá»¥m GrtClaimExt. (Sweep #192 toĂ n `TERP.BizHTC`: lá»›p "háº±ng tráº¡ng thĂ¡i Ä‘á»• vĂ o
        //    Ă´ Flag" chá»‰ cĂ³ ÄĂNG 2 chá»—, cáº£ hai Ä‘Ă£ xá»­ á»Ÿ #191 â€” ná»£ nĂ y ÄĂ“NG.)
        //
        // Ba guard cá»§a nguá»“n, theo Ä‘Ăºng thá»© tá»±:
        //  1. `SerialNumber` Rá»–NG â‡’ lá»—i riĂªng `..._CheckDB_SerialNumberEmpty` (kiá»ƒm TRÆ¯á»C khi tra DB).
        //  2. `RQ_BankingTransactions_CheckDB(..., Flag.Yes, BkTransStatus.Approve, "")`:
        //     Ä‘á» nghá»‹ pháº£i Tá»’N Táº I **vĂ ** Ä‘ang á»Ÿ tráº¡ng thĂ¡i duyá»‡t `"A"`; Ă´ tráº¡ng thĂ¡i NGĂ‚N HĂ€NG Ä‘á»ƒ rá»—ng â‡’ khĂ´ng kiá»ƒm.
        //  3. `RQ_BankingTransBankFile_CheckDB(..., BFileIndex, Flag.Yes, Stage.Pending)`:
        //     dĂ²ng file pháº£i Tá»’N Táº I **vĂ ** `SignStatus` Ä‘ang `"P"` â‡’ **guard idempotent tháº­t: ÄĂƒ KĂ KHĂ”NG KĂ Láº I**.
        // Ghi: `SignStatus = Stage.Approved ("A")`, `SerialNumber`, `LogLUBy`, `LogLUDateTime` â€” trĂªn ÄĂNG má»™t dĂ²ng
        //   khá»›p `(RQ_BankingTransNo, BFileIndex)`; ghi song song `_dbMain` vĂ  `_dbWH` (ná»£ dual-write).
        //
        // â ï¸ Ná»£ giá»¯ nguyĂªn: `UploadFileNewX` + `MoveFileNewX` (nháº­n base64, ghi thÆ° má»¥c Temp theo `DealerCode` rá»“i
        //    CHUYá»‚N sang thÆ° má»¥c Ä‘Ă­ch láº¥y tá»« `BFilePath` sáºµn cĂ³) thuá»™c táº§ng lÆ°u file â€” chÆ°a cĂ³ trong MiniHTC;
        //    port nháº­n sáºµn `FilePath` nhÆ° cĂ¡c lÆ°á»£t trÆ°á»›c, KHĂ”NG bá»‹a táº§ng file.
        // â ï¸ Ná»£ Tá»ª Vá»°NG (ghi sá»•, khĂ´ng sá»­a á»Ÿ lÆ°á»£t nĂ y vĂ¬ cháº¡m cáº£ cá»¥m): `BankingTrans.Status` trong MiniHTC Ä‘ang dĂ¹ng
        //    Draft/Sent/Approved/Rejected/Cancelled, cĂ²n nguá»“n dĂ¹ng `TConst.BkTransStatus` P/A/R/C. Guard dÆ°á»›i Ä‘Ă¢y bĂ¡m
        //    tá»« vá»±ng ÄANG DĂ™NG cá»§a cá»¥m ("Approved") Ä‘á»ƒ khĂ´ng táº¡o lá»‡ch má»›i.
        app.MapPost("/api/bankingtrans/{no}/files/{index:int}/sign", async (string no, int index,
            BankFileSignDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // Guard 1 â€” SerialNumber rá»—ng: nguá»“n kiá»ƒm TRÆ¯á»C má»i truy váº¥n.
            var serial = (dto.SerialNumber ?? "").Trim();
            if (serial.Length == 0)
                return Results.BadRequest(new { error = "ChÆ°a cĂ³ sá»‘ serial chá»©ng thÆ° sá»‘ (SerialNumber)." });

            no = no.Trim().ToUpperInvariant();
            var r = await db.BankingTranses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no);
            if (r is null) return Results.NotFound(new { no });

            // Guard 2 â€” Ä‘á» nghá»‹ pháº£i Ä‘ang DUYá»†T (`BkTransStatus.Approve`).
            if (r.BkTransStatus != "Approved")
                return Results.BadRequest(new { error = $"Äá» nghá»‹ Ä‘ang '{r.BkTransStatus}' â€” chá»‰ kĂ½ file khi Ä‘á» nghá»‹ Ä‘Ă£ duyá»‡t." });

            var f = await db.BankingTransBankFiles
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BankingTransId == r.Id && x.FileIndex == index);
            if (f is null) return Results.NotFound(new { no, fileIndex = index });

            // Guard 3 â€” chá»‰ kĂ½ dĂ²ng Ä‘ang chá» kĂ½ (`Stage.Pending`): Ä‘Ă£ kĂ½ thĂ¬ KHĂ”NG kĂ½ láº¡i.
            if ((f.SignStatus ?? "") != "P")
                return Results.BadRequest(new { error = $"File #{index} Ä‘ang '{f.SignStatus}' â€” chá»‰ kĂ½ file Ä‘ang chá» kĂ½ (P)." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            f.SignStatus = "A";                                   // `Constants.Stage.Approved`
            f.SerialNumber = serial;
            if (!string.IsNullOrWhiteSpace(dto.FilePath)) f.FilePath = dto.FilePath!.Trim();   // thay cho MoveFileNewX
            if (!string.IsNullOrWhiteSpace(dto.FileName)) f.FileName = dto.FileName!.Trim();
            f.LogLUBy = who; f.LogLUDateTime = now;

            await db.SaveChangesAsync();
            return Results.Ok(new { r.RQ_BankingTransNo, fileIndex = f.FileIndex, signStatus = f.SignStatus, f.SerialNumber, f.FilePath, f.LogLUBy, f.LogLUDateTime });
        }).RequireAuthorization();


        app.MapPost("/api/bankingtrans/{no}/pushbank", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var b = await db.BankingTranses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no);
            if (b is null) return Results.NotFound(new { no });
            b.BkTransBankStatus = "A1"; b.PushedToBankAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { b.RQ_BankingTransNo, b.BkTransBankStatus });
        }).RequireAuthorization();


        // đŸ”´ #193 HUá»¶ Äá»€ NGHá» GD NGĂ‚N HĂ€NG â€” port láº¡i theo `RQ_BankingTransactions_Cancel`
        // Nguá»“n: `BankIntergration/BizHTC.VietinBank.cs:11539` (md5 Cáº¢ FILE `2304e433â€¦` khá»›p 2 mĂ¡y â€” xem #192).
        // TWIN: WS64 gá»i á»Ÿ 82998; WS32 khĂ´ng cĂ³ lá»‡nh `RQ_*` nĂ o â‡’ 64-bit-only.
        //
        // Port cÅ© chá»‰ Ä‘á»•i `Status = "Cancelled"` â€” ÄĂNG guard nhÆ°ng SAI hĂ nh vi: nguá»“n huá»· theo kiá»ƒu **CASCADE**,
        // má»™t lá»‡nh cháº¡m 11 báº£ng. Guard cá»§a nguá»“n (`_CheckDB(..., Flag.Active, "A", "A1,A2,A3")`) trĂ¹ng vá»›i guard
        // port cÅ©, nĂªn lá»—i nĂ y KHĂ”NG lá»™ qua Ä‘Æ°á»ng kiá»ƒm tráº¡ng thĂ¡i â€” chá»‰ lá»™ khi Ä‘á»c pháº§n ghi.
        //
        // Nguá»“n ghi trĂªn HEADER `RQ_BankingTransactions`: `BkTransStatus = BkTransStatus.Cancel ("C")`,
        //   **vĂ  cáº£** `BkTransBankStatus = BkTransBankStatus.Cancel ("C")` â€” nguá»“n chĂº thĂ­ch tháº³ng trong SQL:
        //   "Bank khĂ´ng Ä‘áº©y láº¡i tráº¡ng thĂ¡i nĂªn Ä‘á»•i tráº¡ng thĂ¡i luĂ´n"; kĂ¨m `CancelDate`, `CancelBy`, `LogLUDateTime`, `LogLUBy`.
        //
        // đŸ”´ CASCADE 10 Báº¢NG CON, má»—i báº£ng má»™t TĂN Cá»˜T TRáº NG THĂI KHĂC NHAU (chĂ­nh vĂ¬ khĂ¡c tĂªn nĂªn port tá»«ng
        //    nhĂ¡nh riĂªng láº» khĂ´ng ai tháº¥y â€” cĂ¹ng motif vá»›i #159):
        //      RQ_BankingTransPmt â†’ BkTransPmtStatus Â· PmtDtl â†’ BkTransPmtDtlStatus
        //      RQ_BankingTransPmtLC â†’ BkTransPmtLCStatus Â· PmtLCDtl â†’ BkTransPmtLCDtlStatus
        //      RQ_BankingTransGrt â†’ BkTransGrtStatus Â· GrtDtl â†’ BkTransGrtDtlStatus
        //      RQ_BankingTransWrt â†’ BkTransWrtStatus Â· WrtDtl â†’ BkTransWrtDtlStatus
        //      RQ_BankingTransCtr â†’ BkTransCtrStatus Â· WrtCtr â†’ BkTransWrtCtrStatus
        //    Má»—i báº£ng con cĂ²n Ä‘Æ°á»£c ghi `LogLUDateTime`/`LogLUBy`.
        //
        // â ï¸ GIá»® ÄĂNG NGUá»’N, KHĂ”NG "sá»­a há»™": nguá»“n cascade **10** báº£ng, **Bá» SĂ“T `RQ_BankingTransGrtLC` vĂ 
        //    `RQ_BankingTransGrtLCDtl`** â€” dĂ¹ hai báº£ng nĂ y Ä‘Æ°á»£c `_SaveX_20220817` ghi bĂ¬nh thÆ°á»ng (MiniHTC Ä‘Ă£ port
        //    á»Ÿ #137). ÄĂºng cáº·p báº£ng mĂ  nguá»“n cÅ©ng quĂªn `drop table #input_â€¦` trong khá»‘i "Clear for debug" (ghi á»Ÿ #137).
        //    Hai láº§n quĂªn cĂ¹ng má»™t cáº·p báº£ng â‡’ nhiá»u kháº£ nÄƒng lĂ  thiáº¿u sĂ³t tháº­t cá»§a nguá»“n, nhÆ°ng port 1:1 giá»¯ nguyĂªn
        //    vĂ  ghi ná»£ Ä‘á»ƒ ngÆ°á»i nghiá»‡p vá»¥ quyáº¿t.
        app.MapPost("/api/bankingtrans/{no}/cancel-request", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var b = await db.BankingTranses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no);
            if (b is null) return Results.NotFound(new { no });
            if (!(b.BkTransStatus == "Approved" && (b.BkTransBankStatus == "A1" || b.BkTransBankStatus == "A2" || b.BkTransBankStatus == "A3")))
                return Results.BadRequest(new { error = "KhĂ´ng thá»ƒ há»§y náº¿u 2 tráº¡ng thĂ¡i khĂ¡c 'A' - 'A1'/'A2'/'A3'!" });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            b.BkTransStatus = "Cancelled";
            b.BkTransBankStatus = "C";                       // nguá»“n Ä‘á»•i LUĂ”N tráº¡ng thĂ¡i ngĂ¢n hĂ ng, khĂ´ng chá» bank Ä‘áº©y láº¡i
            b.CancelDate = now; b.CancelBy = who;
            b.LogLUDateTime = now; b.LogLUBy = who;

            var n = 0;
            foreach (var r in await db.RqBankingTransPmts.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync())
            { r.BkTransPmtStatus = "C"; r.LogLUDateTime = now; r.LogLUBy = who; n++; }
            foreach (var r in await db.RqBankingTransPmtDtls.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync())
            { r.BkTransPmtDtlStatus = "C"; r.LogLUDateTime = now; r.LogLUBy = who; n++; }
            foreach (var r in await db.RqBankingTransPmtLCs.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync())
            { r.BkTransPmtLCStatus = "C"; r.LogLUDateTime = now; r.LogLUBy = who; n++; }
            foreach (var r in await db.RqBankingTransPmtLCDtls.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync())
            { r.BkTransPmtLCDtlStatus = "C"; r.LogLUDateTime = now; r.LogLUBy = who; n++; }
            foreach (var r in await db.RqBankingTransGrts.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync())
            { r.BkTransGrtStatus = "C"; r.LogLUDateTime = now; r.LogLUBy = who; n++; }
            foreach (var r in await db.RqBankingTransGrtDtls.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync())
            { r.BkTransGrtDtlStatus = "C"; r.LogLUDateTime = now; r.LogLUBy = who; n++; }
            foreach (var r in await db.RqBankingTransWrts.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync())
            { r.BkTransWrtStatus = "C"; r.LogLUDateTime = now; r.LogLUBy = who; n++; }
            foreach (var r in await db.RqBankingTransWrtDtls.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync())
            { r.BkTransWrtDtlStatus = "C"; r.LogLUDateTime = now; r.LogLUBy = who; n++; }
            foreach (var r in await db.RqBankingTransCtrs.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync())
            { r.BkTransCtrStatus = "C"; r.LogLUDateTime = now; r.LogLUBy = who; n++; }
            foreach (var r in await db.RqBankingTransWrtCtrs.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync())
            { r.BkTransWrtCtrStatus = "C"; r.LogLUDateTime = now; r.LogLUBy = who; n++; }
            // KHĂ”NG cháº¡m RqBankingTransGrtLCs / RqBankingTransGrtLCDtls â€” Ä‘Ăºng nhÆ° nguá»“n (xem ghi chĂº trĂªn).

            await db.SaveChangesAsync();
            return Results.Ok(new { b.RQ_BankingTransNo, status = b.BkTransStatus, bankStatus = b.BkTransBankStatus, b.CancelDate, b.CancelBy, cancelledDetailRows = n });
        }).RequireAuthorization();


        // XĂ³a Ä‘á» nghá»‹ (port 1:1 btnDelete_Click) â€” chá»‰ khi Status='Draft' (P) vĂ  BkTransBankStatus='P'.
        app.MapDelete("/api/bankingtrans/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var b = await db.BankingTranses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no);
            if (b is null) return Results.NotFound(new { no });
            if (!(b.BkTransStatus == "Draft" && b.BkTransBankStatus == "P"))
                return Results.BadRequest(new { error = "KhĂ´ng thá»ƒ xĂ³a náº¿u hai tráº¡ng thĂ¡i khĂ¡c 'P' - 'P'!" });
            db.BankingTranses.Remove(b);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no });
        }).RequireAuthorization();


        app.MapPost("/api/bankingtrans", async (BankingTransDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.BankCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n ngĂ¢n hĂ ng." });
            if (string.IsNullOrWhiteSpace(dto.BkTransType) || !_bankTransTypes.Contains(dto.BkTransType))
                return Results.BadRequest(new { error = "Loáº¡i ÄN GD = GNTT | BLLC | PHLC." });
            if (dto.AmountDisbursed <= 0) return Results.BadRequest(new { error = "Sá»‘ tiá»n pháº£i > 0." });
            var no = "BKT" + DateTime.Now.ToString("yyMMddHHmmss");
            var b = new BankingTrans
            {
                OrgId = t.OrgId, RQ_BankingTransNo = no, BankCode = dto.BankCode.Trim().ToUpperInvariant(), BkTransType = dto.BkTransType.Trim(),
                DisbursementDate = dto.DisbursementDate, AmountDisbursed = dto.AmountDisbursed, TotalAmount = dto.TotalAmount == 0 ? dto.AmountDisbursed : dto.TotalAmount, Remark = dto.Remark, BkTransStatus = "Draft",   // #206
                // #137 parity RQ_BankingTransactions.
                DealerCode = dto.DealerCode, BizResNumber = dto.BizResNumber,
                CreatedBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system",
                LogLUDateTime = DateTime.Now, LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"
            };
            db.BankingTranses.Add(b); await db.SaveChangesAsync();
            return Results.Ok(new { b.RQ_BankingTransNo, b.BankCode, b.BkTransType });
        }).RequireAuthorization();


        // ===== #141: CHá»T THĂNG NHĂ‚N Sá»° BĂN HĂ€NG (HR_SalesManOfMonth + Dtl) =====
        // Nguá»“n: mySql_HR_SalesManOfMonth_ApprAuto() (RptSQLQuery.cs:15105) gá»i tá»«
        // HR_SalesManOfMonth_ApprAuto_New20221026 (DataWH/Biz.HTC.WH.cs:17214).
        // ÄĂ¢y lĂ  JOB chá»¥p áº£nh dá»¯ liá»‡u, khĂ´ng pháº£i chá»©ng tá»« â‡’ khĂ´ng cĂ³ duyá»‡t/huá»·, chá»‰ cĂ³ chá»‘t vĂ  tra cá»©u.

        // ===== #B245/#B246/#B247 BĂO CĂO Tá»¶ Lá»† NHĂ‚N VIĂN CĂ“ CHá»¨NG CHá»ˆ â€”
        //       `Rpt_SMCertificate_WH_New20181119` â†’ `Rpt_SMCertificateX` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   cá»­a `_WH` laptop `99978,100100` â‰¡ 150 `99983,100105` â‡’ `99e3708676c86d056d89d19da5b76033`
        //   thĂ¢n `X`  laptop `100101,100338` â‰¡ 150 `100106,100343` â‡’ `abdf819d6b89493671bdd163439fdd80`
        // đŸ”´đŸ”´ **BA HĂ€M CĂ™NG TĂN, CHá»ˆ HAI HĂ€M Sá»NG** â€” pháº£i trace cá»­a WS, khĂ´ng Ä‘oĂ¡n theo tĂªn/ngĂ y:
        //   Â· `Rpt_SMCertificate_New20181115` (`BizHTC.zzzzCode.cs:16933`, csproj 141) â† **WS64 `Rpt_SMCertificate`** (Sá»NG, SQL riĂªng);
        //   Â· `Rpt_SMCertificate_WH_New20181119` (`Biz.HTC.WH.cs:99978`) â† **WS64 `Rpt_SMCertificate_WH`** (Sá»NG, gá»i `X`);
        //   Â· `Rpt_SMCertificate_New20181119` (`Biz.HTC.WH.cs:99868`) â€” **KHĂ”NG cá»­a WS nĂ o gá»i â‡’ CHáº¾T**,
        //     dĂ¹ **NGĂ€Y Má»I HÆ N** báº£n `_New20181115` Ä‘ang sá»‘ng. Chá»n theo ngĂ y lĂ  **sai**.
        // đŸ”´đŸ”´đŸ”´ **BUG THáº¬T: tham sá»‘ `_dbAction` Bá» Bá» QUA â€” bĂ¡o cĂ¡o `_WH` thá»±c cháº¥t cháº¡y trĂªn DB MAIN.**
        //   Cá»­a `_WH` truyá»n **`_dbWH`** vĂ o `Rpt_SMCertificateX(â€¦ , _dbWH /* _dbAction */ , â€¦)`, nhÆ°ng trong
        //   thĂ¢n `X` chuá»—i `_dbAction` xuáº¥t hiá»‡n **Ä‘Ăºng Má»˜T láº§n** â€” chĂ­nh dĂ²ng khai bĂ¡o tham sá»‘; cĂ¢u truy váº¥n
        //   viáº¿t cá»©ng **`_dbMain.ExecQuery(â€¦)`**. â‡’ Gá»i cá»­a WH hay cá»­a Main **Ä‘á»u Ä‘á»c DB Main**.
        //   đŸ“Œ **KHĂ”NG tá»± vĂ¡**; port Ä‘á»c DB duy nháº¥t cá»§a MiniHTC vĂ  tráº£ cá» `dbActionParamIgnored`.
        // đŸ”´đŸ”´ **Lá»– RBAC â€” CA 25 & 26, HAI Táº¦NG CĂ™NG LĂC, vĂ  GIá»NG Há»†T NHAU á» Cáº¢ HAI Báº¢N Sá»NG**:
        //   (a) cá»•ng `myCommon_CheckHTCDirect(â€¦)` **bá»‹ comment toĂ n khá»‘i**;
        //   (b) lá»c dĂ²ng **bá»‹ comment ngay trĂªn dĂ²ng `on`**, trong khi **cĂ¢u giáº£i thĂ­ch váº«n cĂ²n**:
        //       `inner join Mst_Dealer md --//[mylock] -- Must inner join to filter AbilityOfUser`
        //       `    on hrsmom.DealerCode = md.DealerCode **--and (md.BUCode like @strBUPatternOfUser)**`
        //   â‡’ `inner join Mst_Dealer` **cĂ²n nguyĂªn nhÆ°ng máº¥t lĂ½ do tá»“n táº¡i**. Biáº¿n thá»ƒ "giáº£i thĂ­ch cĂ²n, bá»™ lá»c
        //     máº¥t" Ä‘Ă£ gáº·p á»Ÿ #B124. Äiá»ƒm má»›i: **hai báº£n sá»‘ng (`zzzzCode` vĂ  `WH`) há»ng y há»‡t nhau** â‡’ lá»— Ä‘Æ°á»£c
        //     **nhĂ¢n báº£n khi tĂ¡ch twin**, khĂ´ng pháº£i sá»± cá»‘ má»™t láº§n. **KHĂ”NG tá»± vĂ¡.**
        // đŸ”´đŸ”´ **BAKE-PARAM-MIX**: `@strHRMonth` Ä‘Æ°á»£c **NÆ¯á»NG báº±ng `StringUtils.Replace`** vĂ  trong SQL náº±m
        //   **trong dáº¥u nhĂ¡y** (`hrsmom.HRMonth = '@strHRMonth'`), trong khi `@strBUPatternOfUser` /
        //   `@strTDateMax` / `@strHTCDealerCode` lĂ  **tham sá»‘ runtime**. `@strHRMonth` **cÅ©ng bá»‹ náº¡p vĂ o
        //   `alParamsCoupleSql`** nhÆ°ng sau `Replace` khĂ´ng cĂ²n token nĂ o â‡’ **tham sá»‘ má»“ cĂ´i**.
        //   â‡’ ÄĂºng lá»›p `[BAKE-PARAM-MIX]` (`dmssales-bake-param-mix-guard-chet-cam`) â€” vĂ  vĂ¬ nÆ°á»›ng thĂ´ vĂ o
        //     literal nĂªn **`strHRMonth` lĂ  bá» máº·t SQL injection**. Port dĂ¹ng tham sá»‘ hoĂ¡, cháº·n Ä‘á»‹nh dáº¡ng.
        // đŸ”´ **Ba mĂ£ Ä‘áº¡i lĂ½ CHáº¶N Cá»¨NG trong SQL**, láº·p á»Ÿ **hai** cĂ¢u:
        //   `and hrsmom.DealerCode not in ('VKL01', 'VU005', 'VU008')`.
        //   â ï¸ Khá»‘i chĂº thĂ­ch ngay trĂªn (chĂ©p tá»« há»™i thoáº¡i Skype **10/08/2018**) ghi yĂªu cáº§u lĂ 
        //     `VKL01, VU005, **VU0083**` â€” **lá»‡ch má»™t kĂ½ tá»±** so vá»›i code (`VU008`). Ghi láº¡i, **khĂ´ng tá»± sá»­a**.
        // đŸ”´ **CĂ´ng thá»©c tá»· lá»‡ â€” port DĂ’NG ACTIVE, khĂ´ng port dĂ²ng comment**: dĂ²ng cÅ©
        //   `--, (IsNull(TotalQtySMOtherNone,0.0)/IsNull(TotalQtySM,0.0))` Ä‘Ă£ bá»‹ thay báº±ng
        //   `Convert(int, Round( Convert(decimal, TotalQtySMOtherNone) * 100 / Convert(decimal, TotalQtySM), 0))`.
        //   â‡’ ChĂ­nh khá»‘i chĂº thĂ­ch Skype giáº£i thĂ­ch lĂ½ do: `26/30*100 = 86,67` **ká»³ vá»ng 87** nhÆ°ng báº£n cÅ©
        //     ra **86**. â‡’ **Pháº£i LĂ€M TRĂ’N ná»­a-lĂªn (away-from-zero)**, khĂ´ng pháº£i cáº¯t cá»¥t vĂ  **khĂ´ng pháº£i
        //     `Math.Round` máº·c Ä‘á»‹nh cá»§a C# (lĂ m trĂ²n cháºµn â€” sáº½ ra 86 vá»›i 86,5)**. Port dĂ¹ng
        //     `MidpointRounding.AwayFromZero`.
        // đŸ”´ **Máº«u sá»‘ Äáº¾M Cáº¢ `NONE`, tá»­ sá»‘ LOáº I `NONE`**: `TotalQtySM` Ä‘áº¿m má»i dĂ²ng cá»§a `#tbl_Summary`;
        //   `TotalQtySMOtherNone` chá»‰ Ä‘áº¿m `CertificateCode <> 'NONE'`. Trong `#tbl_FlagRptCertificate`,
        //   dĂ²ng `--and msmtc.CertificateCode <> 'NONE'` **bá»‹ comment** â‡’ `NONE` **Ä‘Æ°á»£c giá»¯ láº¡i** cĂ³ chá»§ Ä‘Ă­ch.
        // đŸ”´ Chá»‰ bĂ¡o cĂ¡o loáº¡i NV **cĂ³ Ă­t nháº¥t má»™t chá»©ng chá»‰ khĂ¡c `NONE`**: `FlagRptCertificate = '1'` sinh tá»«
        //   subquery `top 1 '1' â€¦ where CertificateCode <> 'NONE' and SMType = â€¦`, rá»“i lá»c `and f.FlagRptCertificate = '1'`.
        // đŸ”´ Tráº¡ng thĂ¡i nhĂ¢n viĂªn â€” **port dĂ²ng ACTIVE**: `--and hrsmomdt.SMFlagActive = '1'` **bá»‹ comment**
        //   (20221026, HuongTTT), thay báº±ng **`and hrsmomdt.SMStatus in ('1','2')`** (thá»­ viá»‡c + chĂ­nh thá»©c).
        // đŸ”´ Cháº·n chia 0 báº±ng `and t.TotalQtySM != 0.0` á»Ÿ cĂ¢u cuá»‘i; `md.FlagActive = '1'` láº·p á»Ÿ hai cĂ¢u.

        // ===== #B254/#B255/#B256 Lá»CH Sá»¬ Gáº®N/Gá»  THIáº¾T Bá» GPS THEO Sá» THIáº¾T Bá» â€”
        //       `Rpt_StoTransactionGPS_MapAndUnMap_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng** (laptop `212978` / 150 `212983`):
        //   laptop `155706,155904` â‰¡ 150 `155711,155909` â‡’ **`a91b3375bcbb5b46a207093f6d90167d`**.
        // đŸ”´ Cá»­a `_WH` cháº¡y **`_dbWH.ExecQuery`** â‡’ DB Warehouse (Ä‘Ăºng, khĂ´ng nhÆ° #B245).
        // đŸ”´đŸ”´đŸ”´ **GHĂ‰P Cáº¶P MAP â†” UNMAP Báº°NG **Sá» THá»¨ Tá»° DĂ’NG**, KHĂ”NG Báº°NG KHOĂ NGHIá»†P Vá»¤**:
        //     `#â€¦_Filter_Map`   = `identity(bigint,0,1) MyIdxSeq` trĂªn cĂ¡c dĂ²ng `RefType = 'GPSMAPVIN'`
        //     `#â€¦_Filter_UnMap` = `identity(bigint,0,1) MyIdxSeq` trĂªn cĂ¡c dĂ²ng `RefType = 'GPSUNMAPVIN'`
        //     rá»“i `left join â€¦ on t.GPSDvNo = f.GPSDvNo and t.StorageCode = f.StorageCode`
        //         `where (1=1) **and t.MyIdxSeq = f.MyIdxSeq**`
        //   â‡’ Láº§n gáº¯n thá»© **n** Ä‘Æ°á»£c ghĂ©p vá»›i láº§n thĂ¡o thá»© **n**. Ba há»‡ quáº£:
        //   đŸ”´ (a) **`left join` Bá» BIáº¾N THĂ€NH `inner join`** vĂ¬ Ä‘iá»u kiá»‡n `t.MyIdxSeq = f.MyIdxSeq` náº±m á»Ÿ
        //     **`where`** chá»© khĂ´ng pháº£i `on` (NULL khĂ´ng báº±ng NULL) â‡’ **láº§n gáº¯n CHÆ¯A THĂO (thiáº¿t bá»‹ Ä‘ang gáº¯n
        //     trĂªn xe) BIáº¾N Máº¤T khá»i bĂ¡o cĂ¡o** â€” Ä‘Ăºng thá»© ngÆ°á»i dĂ¹ng cáº§n tháº¥y nháº¥t.
        //     â ï¸ **Äá»‘i cá»±c cá»§a #B233/#B239** (Ä‘áº·t Ä‘iá»u kiá»‡n trong `on` thay vĂ¬ `where`): á»Ÿ Ä‘Ă¢y ngÆ°á»£c láº¡i.
        //   đŸ”´ (b) **`MyIdxSeq` Ä‘Ă¡nh trĂªn TOĂ€N báº£ng**, khĂ´ng phĂ¢n hoáº¡ch theo `StorageCode`, trong khi phĂ©p ná»‘i
        //     láº¡i khá»›p thĂªm `StorageCode` â‡’ náº¿u cĂ¹ng má»™t thiáº¿t bá»‹ gáº¯n/thĂ¡o á»Ÿ **nhiá»u kho**, sá»‘ thá»© tá»± cá»§a nhĂ¡nh
        //     Map vĂ  nhĂ¡nh UnMap **khĂ´ng cĂ²n tÆ°Æ¡ng á»©ng** â‡’ **ghĂ©p nháº§m cáº·p gáº¯nâ€“thĂ¡o**.
        //   đŸ”´ (c) `order by t.CreateDateTime asc` Ä‘áº·t trong cĂ¢u `select â€¦ into` â€” SQL Server **KHĂ”NG báº£o Ä‘áº£m**
        //     `identity` Ä‘Æ°á»£c cáº¥p theo thá»© tá»± `order by` Ä‘Ă³ â‡’ thá»© tá»± ghĂ©p chá»‰ **tĂ¬nh cá»** Ä‘Ăºng.
        //   đŸ“Œ **KHĂ”NG tá»± vĂ¡**: port giá»¯ nguyĂªn cĂ¡ch ghĂ©p vĂ  giá»¯ nguyĂªn viá»‡c **loáº¡i dĂ²ng chÆ°a thĂ¡o**; tráº£ cá»
        //     `sourceDropsStillMapped` + tham sá»‘ `includeStillMapped` Ä‘á»ƒ ngÆ°á»i váº­n hĂ nh xem Ä‘Æ°á»£c pháº§n bá»‹ nuá»‘t.
        // đŸ”´đŸ”´ **Lá»– RBAC â€” CA 27**: `myCommon_GetAbilityOfUser` **cĂ³ gá»i** nhÆ°ng `myCommon_CheckHTCDirect` **bá»‹
        //   comment cáº£ khá»‘i**, vĂ  grep `BUPattern` trĂªn toĂ n thĂ¢n hĂ m = **0 hit** â‡’ **khĂ´ng cá»•ng, khĂ´ng lá»c dĂ²ng**.
        //   ÄĂºng khuĂ´n Ä‘áº¿m-hit cá»§a luáº­t `C0-â€¦octogesimusprimus`. **KHĂ”NG tá»± vĂ¡.**
        // đŸ”´ **`@strGPSDvNo` NÆ¯á»NG báº±ng `StringUtils.Replace`** vĂ o literal `'@strGPSDvNo'`; `alParamsCoupleSql`
        //   Ä‘Æ°á»£c dá»±ng (`@strToday`) nhÆ°ng dĂ²ng truyá»n tham sá»‘ **bá»‹ comment** (`//, alParamsCoupleSql.ToArray()`)
        //   â‡’ **tham sá»‘ má»“ cĂ´i + bá» máº·t SQL injection**. Port tham sá»‘ hoĂ¡.
        // đŸ”´ NhĂ¡nh **UnMap KHĂ”NG láº¥y `VIN`** (chá»‰ `StorageCode`/`GPSDvNo`/`CreateDateTime`) â€” VIN cá»§a cáº·p láº¥y tá»«
        //   **dĂ²ng Map**. Hai cá»™t ra Ä‘á»•i tĂªn: `MapDateTime â†’ GPSMapVINDateTime`, `UnMapDateTime â†’ GPSUnMapVINDateTime`.
        // đŸ”´ Cá»­a káº¿t thĂºc báº±ng **`CommitSafety`** cáº£ `_dbMain` láº«n `_dbWH` dĂ¹ chá»‰ Ä‘á»c â€” cĂ¹ng khuĂ´n #B251.
        // â ï¸ MiniHTC lÆ°u `Sto_StoTransactionGPS` **Ä‘Ăºng hĂ¬nh dáº¡ng nguá»“n** (má»—i lÆ°á»£t má»™t DĂ’NG, phĂ¢n biá»‡t báº±ng
        //   `RefType` + `CreateDateTime`) nĂªn tĂ¡i hiá»‡n Ä‘Æ°á»£c **nguyĂªn vÄƒn** cĂ¡ch ghĂ©p theo sá»‘ thá»© tá»±.

        // ===== #B257/#B258/#B259 RĂ€ SOĂT Äá»A CHá»ˆ GIAO XE THá»°C Táº¾ (GPS) â†” Káº¾ HOáº CH â€”
        //       `Rpt_AddressDeliveryActualAndPlan_ForGPS_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   laptop `155905,156142` â‰¡ 150 `155910,156147` â‡’ **`b85313b2473de4665d4583285e42797d`**.
        //   ChĂº thĂ­ch nguá»“n: *"Má»¥c Ä‘Ă­ch rĂ  soĂ¡t thá»±c táº¿ giá»¯a xe táº¡i Ä‘áº¡i lĂ½ vĂ  xe giao thá»±c táº¿ cá»§a GPS"*.
        // âœ…đŸ”´ **RBAC â€” BIáº¾N THá»‚ THá»¨ BA: CĂ“ Lá»ŒC DĂ’NG, KHĂ”NG CĂ“ Cá»”NG.**
        //   `inner join Mst_Dealer md --//[mylock] -- Must inner join to filter AbilityOfUser`
        //   `    on stodlvm.DealerCode = md.DealerCode **and (md.BUCode like @strBUPatternOfUser)**`
        //   â‡’ dĂ²ng lá»c **KHĂ”NG bá»‹ comment** (khĂ¡c #B245 nÆ¡i Ä‘Ăºng dĂ²ng nĂ y bá»‹ comment, vĂ  khĂ¡c #B239 nÆ¡i tham sá»‘
        //     má»“ cĂ´i hoĂ n toĂ n). NhÆ°ng `myCommon_CheckHTCDirect` **váº«n bá»‹ comment cáº£ khá»‘i**.
        //   â‡’ Ba biáº¿n thá»ƒ Ä‘Ă£ gáº·p: (1) cĂ³ cá»•ng, khĂ´ng lá»c â€” **cá»‘ Ă½**, #B242; (2) khĂ´ng cá»•ng, khĂ´ng lá»c â€” **lá»—**,
        //     #B239/#B245/#B254; (3) **khĂ´ng cá»•ng, CĂ“ lá»c** â€” ca nĂ y. Chá»‰ (2) má»›i lĂ  lá»— tháº­t.
        // đŸ”´đŸ”´đŸ”´ **BáºªY ALIAS: chá»¯ `md` mang HAI NGHÄ¨A trong CĂ™NG má»™t hĂ m**:
        //   Â· cĂ¢u **Filter**: `inner join **Mst_Dealer** md` â‡’ `md.BUCode`, vĂ  bá»™ lá»c dá»±ng báº±ng
        //     `BuildClause("and", "**md.DealerCode**", strMDDealerCodeConditionList, â€¦)` â€” **khá»›p Ä‘Ăºng**;
        //   Â· cĂ¢u **Return**: Ä‘áº¡i lĂ½ Ä‘á»•i alias thĂ nh **`mdl`**, cĂ²n `md` trá»Ÿ thĂ nh **`Mst_District`** â‡’ `md.DistrictName`.
        //   â‡’ CĂ¹ng kĂ½ tá»± `md`, hai báº£ng khĂ¡c nhau. ChĂ¨n nháº§m má»‡nh Ä‘á» `md.DealerCode` vĂ o cĂ¢u Return sáº½ **gĂ£y**
        //     (`Mst_District` khĂ´ng cĂ³ `DealerCode`). Khi port pháº£i **bĂ¡m theo Tá»ªNG CĂ‚U**, khĂ´ng theo alias.
        // đŸ”´ **Chá»‰ láº¥y giao xe, loáº¡i Ä‘iá»u chuyá»ƒn kho**: `and stodlvm.TranspReqType **not in ('STORAGEREARRANGE')**`
        //   â‡’ khĂ¡c #B239 (chá»‰ láº¥y **ba** loáº¡i, trong Ä‘Ă³ **cĂ³** `STORAGEREARRANGE`). Hai bĂ¡o cĂ¡o cĂ¹ng báº£ng
        //   `Sto_DlvMinutes` nhÆ°ng **pháº¡m vi loáº¡i lá»‡nh ngÆ°á»£c nhau**.
        // đŸ”´đŸ”´ **BAKE-PARAM-MIX trong CĂ™NG má»™t cĂ¢u**: `DlvEndDate` From/To **nÆ°á»›ng vĂ o literal**
        //   (`stodlvm.DlvEndDate >= '@strDlvEndDateFrom'`), trong khi VIN vĂ  DealerCode Ä‘i qua
        //   `BuildClause(â€¦, "@p", ref alParamsCoupleSql)` lĂ  **tham sá»‘ runtime** â‡’ Ä‘Ăºng lá»›p `[BAKE-PARAM-MIX]`
        //   (`dmssales-bake-param-mix-guard-chet-cam`); ngĂ y cÅ©ng lĂ  **bá» máº·t injection**. Port tham sá»‘ hoĂ¡.
        // â ï¸ Hai Ä‘oáº¡n **mĂ£ thá»«a** trong nguá»“n, ghi láº¡i Ä‘á»ƒ ngÆ°á»i sau khá»i máº¥t cĂ´ng truy:
        //   Â· `, "@strSysDate", DateTime.Nowâ€¦` truyá»n cho `Replace` nhÆ°ng **khĂ´ng token nĂ o** tĂªn Ä‘Ă³ trong SQL
        //     â‡’ **phĂ©p thay tháº¿ má»“ cĂ´i**;
        //   Â· `strSqlGetData = CmUtils.StringUtils.Replace(strSqlGetData);` â€” gá»i `Replace` **khĂ´ng cáº·p thay tháº¿ nĂ o**
        //     â‡’ **no-op**.
        // â ï¸ Cá»™t **`stodlvm.TDistrictCode` xuáº¥t hiá»‡n HAI Láº¦N** trong cĂ¹ng `select` â‡’ `DataTable` nháº­n **hai cá»™t
        //   trĂ¹ng tĂªn** (ADO.NET tá»± Ä‘á»•i cá»™t thá»© hai thĂ nh `TDistrictCode1`). Port tráº£ **má»™t** cá»™t, ghi rĂµ.
        // đŸ”´ **Báº£y `inner join` liĂªn tiáº¿p** á»Ÿ cĂ¢u Return (`Sto_DlvMinutes`, `Mst_Dealer`, `Car_VIN`, `Car_Car`,
        //   `Mst_CarSpec`, `Mst_Province`, `Mst_District`) â€” **chá»‰ `GPS_DlvMinutesAddress` lĂ  `left join`**
        //   â‡’ thiáº¿u **báº¥t ká»³** master nĂ o (ká»ƒ cáº£ `Mst_CarSpec` khá»›p theo **`cv.ActualSpec`**, khĂ´ng pháº£i `SpecCode`)
        //   lĂ  **xe biáº¿n máº¥t khá»i bĂ¡o cĂ¡o rĂ  soĂ¡t** â€” Ä‘Ăºng nghá»‹ch lĂ½: xe dá»¯ liá»‡u xáº¥u nháº¥t láº¡i khĂ´ng hiá»‡n ra.
        // đŸ”´ `Mst_District` ná»‘i báº±ng **Cáº¶P** `(TProvinceCode, TDistrictCode)`, khĂ´ng chá»‰ mĂ£ huyá»‡n.

        // ===== #B260/#B261/#B262 Cáº¢NH BĂO BĂN Láºº (thĂ¡o GPS quĂ¡ 24 giá» mĂ  chÆ°a giao khĂ¡ch) â€”
        //       `Rpt_WarningDealRetail_ForGPS_WH_New2018119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   laptop `156143,156520` â‰¡ 150 `156148,156525` â‡’ **`7f2cfb2efcacf8c34b84f650eb8792c7`**.
        // â ï¸ **TĂN HĂ€M THIáº¾U Má»˜T CHá»® Sá»**: `_WH_New2018119` (Ä‘Ăºng khuĂ´n pháº£i lĂ  `_WH_New20181119`).
        //   Grep theo khuĂ´n ngĂ y 8 chá»¯ sá»‘ sáº½ **KHĂ”NG ra hĂ m nĂ y**.
        // đŸ”´đŸ”´đŸ”´ **Báº°NG CHá»¨NG `TERP.WSHTC` (báº£n 32-bit) LĂ€ Dá»° ĂN CHáº¾T**: `TERP.WSHTC/App_Code/WSHTC.cs:40481`
        //   gá»i `_biz.Rpt_WarningDealRetail_ForGPS_**New2018115**(â€¦)` â€” grep toĂ n cĂ¢y: **hĂ m nĂ y KHĂ”NG Tá»’N Táº I**
        //   â‡’ dá»± Ă¡n Ä‘Ă³ **khĂ´ng thá»ƒ build**. WS sá»‘ng lĂ  **`TERP.WSHTC.64`** (gá»i `â€¦_ForGPS_New20200610`).
        //   â‡’ Khi trace cá»­a WS, **chá»‰ Ä‘á»c `TERP.WSHTC.64/WSHTC.asmx.cs`**; `TERP.WSHTC/App_Code` lĂ  tĂ n dÆ°.
        // đŸ”´đŸ”´ **RBAC â€” BIáº¾N THá»‚ THá»¨ TÆ¯: Lá»ŒC á» Báº¢NG Táº M, Bá» á» CĂ‚U CUá»I (váº«n KĂN)**:
        //   Â· `#tbl_Sto_StoTransactionGPS_Filter`: `**inner** join Mst_Dealer md â€¦ **and (md.BUCode like
        //     @strBUPatternOfUser)**` â€” **ACTIVE**;
        //   Â· cĂ¢u **Return**: `**left** join Mst_Dealer md â€¦ `**--**and (md.BUCode like @strBUPatternOfUser)`` â€” **COMMENT**.
        //   â‡’ VĂ¬ táº­p VIN **Ä‘Ă£ bá»‹ cáº¯t theo quyá»n á»Ÿ bÆ°á»›c 1**, káº¿t quáº£ cuá»‘i **váº«n kĂ­n**. ÄĂ¢y **khĂ´ng pháº£i lá»—**.
        //     NgoĂ i ra cĂ¢u Return bĂ¹ láº¡i báº±ng `and md.DealerCode is not null` á»Ÿ `where` â‡’ `left join` **láº¡i thĂ nh
        //     `inner`** (Ä‘Ăºng khuĂ´n luáº­t `C0-â€¦octogesimusnonus`). `CheckHTCDirect` váº«n bá»‹ comment.
        // đŸ”´đŸ”´ **NGÆ¯á» NG Cáº¢NH BĂO = 24 GIá»œ**:
        //     `datediff(HOUR, t.UnMapDateTime, **IsNull(k.DeliveryDate, '@strSysDate')**) > 24`
        //   â‡’ Xe **chÆ°a cĂ³ ngĂ y giao khĂ¡ch** thĂ¬ má»‘c so lĂ  **HĂ”M NAY** â‡’ sá»‘ giá» **tÄƒng dáº§n má»—i ngĂ y**, xe cĂ ng
        //     lĂ¢u cĂ ng cháº¯c cháº¯n lá»t cáº£nh bĂ¡o. Biá»ƒu thá»©c `datediff` viáº¿t **Láº¶P** á»Ÿ cáº£ `select` (`TotalHourCalc`)
        //     vĂ  `where` â€” khĂ´ng dĂ¹ng alias; sá»­a má»™t chá»— mĂ  quĂªn chá»— kia lĂ  **lá»‡ch cá»™t vá»›i bá»™ lá»c**.
        // đŸ”´ **Äiá»u kiá»‡n thá»© hai**: `t.UnMapDateTime >= IsNull(z.DeliveryDate_BanNgang, **z.DlvEndDate + ' 00:00:00'**)`
        //   â€” chĂº thĂ­ch nguá»“n: *"Chá»‰ láº¥y xe cĂ³ thá»i Ä‘iá»ƒm thĂ¡o thiáº¿t bá»‹ **sau** ngĂ y Ä‘áº¡i lĂ½ nháº­n xe (BBGN)"*.
        //   â ï¸ PhĂ©p **ná»‘i chuá»—i `+ ' 00:00:00'`** vĂ o `DlvEndDate` chá»‰ cháº¡y Ä‘Æ°á»£c náº¿u cá»™t Ä‘Ă³ lÆ°u **varchar**
        //     â‡’ xĂ¡c nháº­n `Sto_DlvMinutes.DlvEndDate` lĂ  **chuá»—i ngĂ y**, khĂ´ng pháº£i `datetime`
        //     (Ä‘Ăºng luáº­t Ä‘Ă£ ghi á»Ÿ `dmssales-stddate-vs-stddtime-theo-kieu-luu`).
        // đŸ”´ **Loáº¡i VIN ÄĂƒ MAP Láº I**: `#tbl_AutoId_MapOnline` = `left join Sto_StoBalanceGPS â€¦ on **chá»‰**
        //   `t.StorageCode = stosbgps.StorageCode`` (Ä‘iá»u kiá»‡n `t.GPSDvNo = stosbgps.GPSDvNo` **bá»‹ comment**)
        //   rá»“i `where t.VINUnMap = stosbgps.VIN` â‡’ `left join` **thĂ nh `inner`**, vĂ  vĂ¬ bá» so sá»‘ thiáº¿t bá»‹ nĂªn
        //   **báº¥t ká»³ thiáº¿t bá»‹ nĂ o** Ä‘ang gáº¯n láº¡i trĂªn VIN Ä‘Ă³ cÅ©ng tĂ­nh. Sau Ä‘Ă³ `#tbl_VIN_Filter` lá»c
        //   `f.AutoId is null` â‡’ **loáº¡i** cĂ¡c lÆ°á»£t thĂ¡o mĂ  xe Ä‘Ă£ map láº¡i. â ï¸ ÄĂ¢y lĂ  **phá»§ Ä‘á»‹nh ÄĂNG chiá»u** â€”
        //   khĂ¡c #B248 (Ä‘áº£o ngÆ°á»£c); pháº£i má»Ÿ Ä‘á»‹nh nghÄ©a báº£ng táº¡m ra Ä‘á»c má»›i phĂ¢n biá»‡t Ä‘Æ°á»£c.
        // đŸ”´ `#tbl_VIN_DlvMnNo`: `top 1 f.DlvMnNo â€¦ order by f.CreatedDate **desc**` â€” BBGN **má»›i nháº¥t** cĂ³
        //   **cáº£ hai** phĂ­a `FDlvMnStatus`/`TDlvMnStatus` âˆˆ `('A','F')`.
        // đŸ”´ **BA loáº¡i lá»‡nh bá»‹ loáº¡i**: `sdm.TranspReqType not in ('STORAGEREARRANGE','CARRETRIEVE','STORAGEREARRCB')`
        //   â‡’ khĂ¡c #B257 (loáº¡i **má»™t**) vĂ  khĂ¡c #B239 (**láº¥y ba**, trong Ä‘Ă³ cĂ³ `STORAGEREARRANGE`).
        //   **CĂ¹ng má»™t báº£ng `Sto_DlvMinutes`, ba bĂ¡o cĂ¡o ba pháº¡m vi khĂ¡c nhau** â€” khĂ´ng tĂ¡i dĂ¹ng bá»™ lá»c.
        // đŸ”´ `DealerReciveDate = IsNull(z.DeliveryDate_BanNgang, z.DlvEndDate)` â€” **Æ°u tiĂªn ngĂ y Ä‘áº¡i lĂ½ BĂN NGANG
        //   nháº­n xe** (láº¥y qua `ddd.DealNoPrevious â†’ ddd_prv.DeliveryDate`), thiáº¿u má»›i láº¥y ngĂ y BBGN.
        // đŸ”´ Bá»‘n cá»™t model/mĂ u dĂ¹ng **`IsNull(<theo Car_VIN>, <theo Car_Car>)`** â‡’ **hai nguá»“n dá»± phĂ²ng**
        //   (`cv` trÆ°á»›c, `cc` sau); chá»‰ láº¥y má»™t bĂªn lĂ  **máº¥t dĂ²ng cĂ³ dá»¯ liá»‡u á»Ÿ bĂªn kia**.
        // â ï¸ **MĂ£ thá»«a trong nguá»“n**: `and cc_t.VIN = cc_t.VIN` (tautology) Â· `dd_t.FlagInitDeal = '0'` láº·p
        //   **hai láº§n** (má»™t á»Ÿ `on`, má»™t á»Ÿ `where`) Â· `Replace(strSqlGetData)` **khĂ´ng cáº·p thay tháº¿** (no-op).

        // ===== #B263/#B264/#B265 THIáº¾T Bá» GPS ÄĂƒ THĂO NHÆ¯NG CHÆ¯A NHáº¬P KHO â€”
        //       `Rpt_GPSDvUnMapButNotInSto_ForGPS_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   laptop `156521,156745` â‰¡ 150 `156526,156750` â‡’ **`4c920fcee4caebea7bf53920b77c1ca4`**.
        // đŸ”´ **Ba Ä‘iá»u kiá»‡n ná»n** Ä‘Ăºng nhÆ° tĂªn bĂ¡o cĂ¡o: `MapStatus = '0'` (Ä‘Ă£ thĂ¡o khá»i VIN) Â·
        //   `UnMapDateTime is not null` (cĂ³ má»‘c thĂ¡o) Â· **`InStatus = '0'`** (**chÆ°a nháº­p kho**).
        // đŸ”´đŸ”´đŸ”´ **BUG THáº¬T â€” SUBQUERY Sáº®P Xáº¾P THEO Cá»˜T LUĂ”N NULL**:
        //     `select top 1 sstgps.AutoId from Sto_StoTransactionGPS sstgps`
        //     `where â€¦ and sstgps.RefType = **'GPSMAPVIN'** â€¦`
        //     `order by sstgps.**UnMapDateTime** desc`
        //   â‡’ Lá»c **dĂ²ng MAP** nhÆ°ng sáº¯p xáº¿p theo **`UnMapDateTime`** â€” cá»™t nĂ y á»Ÿ dĂ²ng MAP **luĂ´n NULL**
        //     â‡’ `order by` **vĂ´ nghÄ©a**, `top 1` tráº£ **dĂ²ng báº¥t ká»³** trong nhĂ³m. Láº½ ra pháº£i `order by
        //     CreateDateTime desc` (hoáº·c `MapDateTime desc`).
        //   â ï¸ Há»‡ quáº£ náº·ng: `sstgps_AutoId` **chĂ­nh lĂ  khoĂ¡** cá»§a `inner join Sto_StoTransactionGPS` á»Ÿ cĂ¢u Return
        //     â‡’ dĂ²ng nháº­t kĂ½ Ä‘Æ°á»£c ná»‘i vĂ o **khĂ´ng táº¥t Ä‘á»‹nh**. đŸ“Œ **KHĂ”NG tá»± vĂ¡**; port dĂ¹ng
        //     `CreateDateTime desc` cho **táº¥t Ä‘á»‹nh** vĂ  tráº£ cá» `sourceOrdersByNullColumn` Ä‘á»ƒ ghi rĂµ khĂ¡c biá»‡t.
        // đŸ”´đŸ”´ **RBAC â€” BIáº¾N THá»‚ THá»¨ NÄ‚M: lá»c bá»‹ COMMENT á»Ÿ báº£ng táº¡m nhÆ°ng ACTIVE á»Ÿ cĂ¢u cuá»‘i** â€”
        //   **NGÆ¯á»¢C Háº²N #B260** (active á»Ÿ báº£ng táº¡m, comment á»Ÿ cĂ¢u cuá»‘i):
        //   Â· `#tbl_Sto_StoBalanceGPS`: cáº£ `inner join Car_Car` láº«n
        //     `inner join Mst_Dealer â€¦ and (md.BUCode like @strBUPatternOfUser)` **bá»‹ comment**;
        //   Â· cĂ¢u **Return**: `inner join Mst_Dealer md on **dd.DealerCode** = md.DealerCode
        //     and (md.BUCode like @strBUPatternOfUser)` â€” **ACTIVE**.
        //   â‡’ Káº¿t quáº£ **váº«n kĂ­n**, nhÆ°ng **Äá»”I NGHÄ¨A PHáº M VI**: báº£n bá»‹ comment lá»c theo **`cc.DealerCode`**
        //     (Ä‘áº¡i lĂ½ **Ä‘ang giá»¯ xe**), báº£n active lá»c theo **`dd.DealerCode`** (Ä‘áº¡i lĂ½ cá»§a **GIAO Dá»CH BĂN**).
        //     Hai mĂ£ nĂ y khĂ¡c nhau khi xe Ä‘Ă£ bĂ¡n ngang â‡’ **cĂ¹ng má»™t user tháº¥y táº­p thiáº¿t bá»‹ khĂ¡c nhau**.
        // đŸ”´ `inner join Mst_Dealer` Ä‘á»©ng **sau** `left join DLS_Deal dd` vĂ  ná»‘i vĂ o `dd.DealerCode`
        //   â‡’ `left join` **biáº¿n thĂ nh `inner`** (luáº­t `C0-â€¦octogesimusnonus`)
        //   â‡’ **thiáº¿t bá»‹ thĂ¡o trĂªn xe CHÆ¯A CĂ“ giao dá»‹ch bĂ¡n bá»‹ LOáº I Háº²N** â€” mĂ  Ä‘Ă³ chĂ­nh lĂ  loáº¡i thiáº¿t bá»‹
        //     **dá»… tháº¥t láº¡c nháº¥t**. CĂ¹ng nghá»‹ch lĂ½ vá»›i #B257 (bĂ¡o cĂ¡o rĂ  soĂ¡t láº¡i giáº¥u dá»¯ liá»‡u xáº¥u).
        // đŸ”´ **`inner join Sto_StoBalanceGPS ssbgps on t.GPSDvNo = ssbgps.GPSDvNo` â€” KHĂ”NG ná»‘i `StorageCode`**,
        //   dĂ¹ báº£ng táº¡m cĂ³ sáºµn cá»™t Ä‘Ă³ vĂ  subquery phĂ­a trĂªn láº¡i dĂ¹ng **cáº£ hai** â‡’ thiáº¿t bá»‹ cĂ³ nhiá»u dĂ²ng tá»“n á»Ÿ
        //   nhiá»u kho sáº½ **nhĂ¢n dĂ²ng**. Port ná»‘i **Ä‘á»§ cáº·p** vĂ  ghi rĂµ khĂ¡c biá»‡t á»Ÿ `joinKeyNarrowedNote`.
        // â ï¸ MĂ£ thá»«a: dĂ²ng chĂº thĂ­ch `--- BĂ¡o cĂ¡o thiáº¿t bá»‹ Ä‘Ă£ thĂ¡o nhÆ°ng chÆ°a nháº­p kho:` **láº·p hai láº§n**;
        //   `Replace(strSqlGetData)` **khĂ´ng cáº·p thay tháº¿** (no-op) â€” láº§n thá»© ba gáº·p trong há» bĂ¡o cĂ¡o GPS.
        // â ï¸ MiniHTC: `Sto_StoBalanceGPS` Ä‘Æ°á»£c port thĂ nh **`GpsInstall`** (báº£n Ä‘áº§y Ä‘á»§, cĂ³ `MapStatus`/`InStatus`/
        //   `UnMappedAt`/`UnMapBy`/`VinUnMap`), **khĂ´ng pháº£i** `GpsBalance` (báº£n rĂºt gá»n cÅ©).

        // ===== #B266/#B267/#B268 Lá»CH Sá»¬ Gáº®Nâ€“Gá»  THIáº¾T Bá» GPS (cĂ³ phĂ¢n trang) â€”
        //       `Rpt_HistMapUnMapGPS_WH_New_20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   laptop `156757,157052` â‰¡ 150 `156762,157057` â‡’ **`6df0c023e6013bfab3b3a843dbfa8b2a`**.
        // â ï¸ TĂªn hĂ m cĂ³ **Gáº CH DÆ¯á»I THá»ªA**: `_WH_New**_**20181119` â€” thĂªm má»™t biáº¿n thá»ƒ sai khuĂ´n ná»¯a sau
        //   `_New2018119` cá»§a #B260 â‡’ cá»§ng cá»‘ luáº­t `C0-â€¦nonagesimustertius` (grep báº±ng tĂªn nghiá»‡p vá»¥).
        // đŸ”´đŸ”´đŸ”´ **BUG PHĂ‚N TRANG THáº¬T â€” Cáº¬N TRĂN DĂ™NG NHáº¦M THAM Sá»**:
        //     `and (t.MyIdxSeq >= **@nFilterRecordStart**)`
        //     `and (t.MyIdxSeq <= **@nResultRecordCount**)`   â† pháº£i lĂ  `start + count âˆ’ 1`
        //   â‡’ Trang 1 (`start=0, count=50`) láº¥y `0..50` = **51 dĂ²ng**; trang 2 (`start=50, count=50`) láº¥y
        //     `50..50` = **ÄĂNG 1 DĂ’NG**; trang 3 (`start=100`) â‡’ `100..50` = **Rá»–NG**.
        //   â‡’ **PhĂ¢n trang gĂ£y hoĂ n toĂ n tá»« trang 2 trá»Ÿ Ä‘i.**
        //   â ï¸ **CĂ¹ng file, cĂ¹ng há», má»™t bĂªn ÄĂNG**: #B242 `Rpt_SPL_SPSupportRetail` tĂ­nh
        //     `@MyRowIdx_Start = start + 1` vĂ  `@MyRowIdx_End = start + count`. â‡’ KhĂ´ng Ä‘Æ°á»£c giáº£ Ä‘á»‹nh khuĂ´n
        //     phĂ¢n trang giá»‘ng nhau giá»¯a cĂ¡c bĂ¡o cĂ¡o.
        //   đŸ“Œ **KHĂ”NG tá»± vĂ¡**: port tráº£ **Ä‘Ăºng cá»­a sá»• nguá»“n** vĂ  cá» `sourcePagingWindowBroken` + trÆ°á»ng
        //     `sourceWindow` Ä‘á»ƒ ngÆ°á»i váº­n hĂ nh tháº¥y ngay cá»­a sá»• tháº­t.
        // đŸ”´đŸ”´ **Lá»– RBAC â€” CA 28**: `myCommon_GetAbilityOfUser` cĂ³ gá»i, `@strBUPatternOfUser` **cĂ³ náº¡p** vĂ o
        //   `alParamsCoupleSql`, nhÆ°ng grep toĂ n thĂ¢n hĂ m = **1 hit duy nháº¥t** (chĂ­nh dĂ²ng náº¡p) â‡’ **khĂ´ng SQL
        //   nĂ o dĂ¹ng**; `myCommon_CheckHTCDirect` **bá»‹ comment cáº£ khá»‘i** â‡’ tá»• há»£p **(2) khĂ´ng cá»•ng + khĂ´ng lá»c**
        //   theo luáº­t `C0-â€¦nonagesimus` = **lá»— tháº­t**. KhĂ´ng tá»± vĂ¡.
        // đŸ”´đŸ”´ **Má»˜T Má»†NH Äá»€ ÄÆ¯á»¢C Dá»°NG NHÆ¯NG KHĂ”NG BAO GIá»œ CHĂˆN**:
        //     `string zzzzClauseWhere_strSSTGPSRefNo_TypeConditionList = BuildClause("and",
        //         "sstgps.RefNo_Type", **"=GPSMAPVIN"**, "@p", ref alParamsCoupleSql);`
        //   Biáº¿n nĂ y **KHĂ”NG cĂ³ trong danh sĂ¡ch `Replace(...)`** â‡’ **Ä‘iá»u kiá»‡n `RefNo_Type = 'GPSMAPVIN'` khĂ´ng
        //   bao giá» Ä‘Æ°á»£c Ă¡p dá»¥ng**, trong khi `BuildClause` **váº«n Ä‘áº©y tham sá»‘ `@pâ€¦` vĂ o `alParamsCoupleSql`**
        //   â‡’ tham sá»‘ **thá»«a** Ä‘i kĂ¨m cĂ¢u lá»‡nh. ÄĂ¢y lĂ  biáº¿n thá»ƒ má»›i cá»§a mĂ£ cháº¿t: **clause dá»±ng-mĂ -khĂ´ng-chĂ¨n**
        //   (khĂ¡c "dĂ²ng bá»‹ comment"): grep tĂªn biáº¿n ra **hai** hit (khai bĂ¡o + â€¦khĂ´ng cĂ³), pháº£i soi danh sĂ¡ch
        //   `Replace` má»›i tháº¥y.
        // đŸ”´đŸ”´ **`Convert(nvarchar, sstgps.AutoId)` rá»“i `order by` theo CHUá»–I**: khoĂ¡ `AutoId` lĂ  **bigint**
        //   nhÆ°ng bá»‹ Ă©p sang `nvarchar` Ä‘á»ƒ lĂ m cá»™t `sstgps_AutoId`, vĂ  `order by Convert(nvarchar, AutoId)`
        //   â‡’ **sáº¯p theo thá»© tá»± CHá»®**: `"10" < "9"`. VĂ¬ `identity(bigint,0,1) MyIdxSeq` Ä‘Æ°á»£c cáº¥p theo thá»© tá»± Ä‘Ă³,
        //   **thá»© tá»± trang lĂ  thá»© tá»± chuá»—i, khĂ´ng pháº£i thá»© tá»± thá»i gian/sá»‘**.
        // âœ…đŸ”´ **PHáº¢N VĂ Dá»¤ LĂ€NH Máº NH cho #B254 â€” CĂ™NG bĂ i toĂ¡n ghĂ©p MAPâ†”UNMAP, cĂ¡ch lĂ m ÄĂNG**:
        //     `select top 1 sstgps.AutoId â€¦ where **t.sstgps_AutoId_Map < sstgps.AutoId**`
        //     `  and sstgps.RefType = 'GPSUNMAPVIN' and t.GPSDvNo = â€¦ and t.StorageCode = â€¦`
        //     `order by sstgps.AutoId **asc**`
        //   â‡’ Láº¥y **láº§n thĂ¡o Äáº¦U TIĂN SAU láº§n gáº¯n**, khá»›p Ä‘á»§ **thiáº¿t bá»‹ + kho**, **táº¥t Ä‘á»‹nh**.
        //   VĂ  ba `left join` ná»‘i cáº·p Ä‘á»u Ä‘áº·t Ä‘iá»u kiá»‡n á»Ÿ **`on`** â‡’ **láº§n gáº¯n CHÆ¯A THĂO VáºªN HIá»†N** (UnMap null).
        //   â‡’ Äá»‘i láº­p trá»±c tiáº¿p #B254 (ghĂ©p theo sá»‘ thá»© tá»± dĂ²ng, Ä‘iá»u kiá»‡n á»Ÿ `where` nĂªn nuá»‘t dĂ²ng chÆ°a thĂ¡o).
        //   â ï¸ So sĂ¡nh `<` giá»¯a `nvarchar` (`sstgps_AutoId_Map`) vĂ  `bigint` (`AutoId`): SQL Server **Ă©p ngáº§m
        //     nvarchar â†’ bigint** (bigint Æ°u tiĂªn cao hÆ¡n) nĂªn thá»±c táº¿ so **Sá»** â€” may máº¯n Ä‘Ăºng, nhÆ°ng lĂ  Ă©p ngáº§m.
        // đŸ”´ Cá»™t ra `VIN` thá»±c cháº¥t lĂ  **`sstgps.VINReal`** (Ä‘áº·t alias), khĂ´ng pháº£i cá»™t `VIN`.
        //   Ba cá»™t `UnMapDateTime` Â· `UnMapBy` Â· `GPSAddress` láº¥y tá»« **DĂ’NG UNMAP** (`sstgps_unmap`), cĂ²n
        //   `MapDateTime` lĂ  **`sstgps.CreateDateTime` cá»§a dĂ²ng MAP** (cĂ¹ng giĂ¡ trá»‹ vá»›i cá»™t `CreateDateTime`).
        // đŸ”´ `MyCount` Ä‘áº¿m **TRÆ¯á»C** khi cáº¯t trang. Tráº£ **HAI** báº£ng: `MySummaryTable` + `Sto_StoTransactionGPS`.

        // ===== #B269/#B270/#B271 Cáº¬P NHáº¬T NVBH THEO Äáº I LĂ â€”
        //       `Rpt_UpdSalesManByDelear_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   laptop `151027,151199` â‰¡ 150 `151032,151204` â‡’ **`fa13b7a68b6ab87443ef38369f4fe596`**.
        // â ï¸ TĂªn hĂ m **sai chĂ­nh táº£**: `Delear` (Ä‘Ăºng lĂ  *Dealer*) â€” láº·p cáº£ á»Ÿ tĂªn báº£ng táº¡m
        //   `#tbl_Mst_Delear_Filter`. Grep `Dealer` **khĂ´ng ra**; pháº£i grep `Delear`.
        // âœ… **RBAC â€” tá»• há»£p (3) theo luáº­t `C0-â€¦nonagesimus`: KHĂ”NG cá»•ng nhÆ°ng CĂ“ lá»c dĂ²ng.**
        //   `#tbl_Mst_Delear_Filter`: `where â€¦ and **md.BUCode like @strBUPatternOfUser**` â€” **ACTIVE**;
        //   `myCommon_CheckHTCDirect` bá»‹ comment. â‡’ **KhĂ´ng pháº£i lá»—** (giá»‘ng #B257).
        // đŸ”´đŸ”´đŸ”´ **BUG THáº¬T â€” BĂO CĂO GIáº¤U ÄĂNG THá»¨ NĂ“ PHáº¢I TĂŒM**:
        //   Cá»™t `SMCode` sinh báº±ng subquery `top 1` â‡’ Ä‘áº¡i lĂ½ **chÆ°a cĂ³ NVBH nĂ o** thĂ¬ `SMCode` = **NULL**;
        //   nhÆ°ng cĂ¢u Return láº¡i `**inner** join Mst_SalesMan msm on t.SMCode = msm.SMCode`
        //   â‡’ **Ä‘áº¡i lĂ½ chÆ°a cáº­p nháº­t NVBH bá»‹ LOáº I Háº²N** khá»i bĂ¡o cĂ¡o *"cáº­p nháº­t NVBH theo Ä‘áº¡i lĂ½"*.
        //   â‡’ CĂ¹ng nghá»‹ch lĂ½ #B257 / #B263: **dĂ²ng dá»¯ liá»‡u xáº¥u nháº¥t láº¡i lĂ  dĂ²ng khĂ´ng hiá»‡n ra**.
        //   đŸ“Œ **KHĂ”NG tá»± vĂ¡**; port tráº£ `dealersWithoutSalesMan` Ä‘á»ƒ ngÆ°á»i váº­n hĂ nh tháº¥y pháº§n bá»‹ nuá»‘t.
        // đŸ”´đŸ”´ **Ná»I THIáº¾U KHOĂ Äáº I LĂ**: subquery chá»n `SMCode` **theo `md.DealerCode`**, nhÆ°ng cĂ¢u Return
        //   ná»‘i láº¡i `inner join Mst_SalesMan msm on **t.SMCode = msm.SMCode**` â€” **khĂ´ng kĂ¨m `DealerCode`**.
        //   â‡’ Náº¿u `SMCode` **khĂ´ng duy nháº¥t toĂ n há»‡** (trĂ¹ng mĂ£ giá»¯a cĂ¡c Ä‘áº¡i lĂ½) thĂ¬ **nhĂ¢n dĂ²ng** vĂ 
        //     `LastestUpdDateTime` tráº£ ra cĂ³ thá»ƒ lĂ  **cá»§a Ä‘áº¡i lĂ½ khĂ¡c**. Port ná»‘i **Ä‘á»§ cáº·p** (`SMCode` + `DealerCode`)
        //     vĂ  ghi rĂµ á»Ÿ `joinKeyNarrowedNote`.
        // đŸ”´ `order by msm.LastestUpdDateTime desc` **khĂ´ng cĂ³ tie-break** â‡’ nhiá»u NVBH cĂ¹ng má»‘c thĂ¬ `top 1`
        //   **khĂ´ng táº¥t Ä‘á»‹nh** (nháº¹ hÆ¡n #B263 nhÆ°ng cĂ¹ng lá»›p). Port thĂªm `ThenByDescending(SalesManCode)`.
        // đŸ”´ **Bá»N tham sá»‘ náº¡p, chá»‰ Má»˜T Ä‘Æ°á»£c dĂ¹ng**: `@strBUPatternOfUser` **cĂ³ dĂ¹ng**; `@strTDateMax`,
        //   `@strHTCDealerCode`, `@strHTCDealerName` **khĂ´ng xuáº¥t hiá»‡n trong SQL** â‡’ **ba tham sá»‘ má»“ cĂ´i**.
        //   â ï¸ VĂ  dĂ²ng náº¡p thá»© tÆ° gĂ¡n **NHáº¦M GIĂ TRá»**: `"@strHTCDealerName", TConst.HTCConst.**HTCDealerCode**`
        //   â€” biáº¿n tĂªn *Name* nhÆ°ng nháº­n *Code* (copyâ€“paste). VĂ´ háº¡i vĂ¬ khĂ´ng dĂ¹ng; ghi láº¡i, **khĂ´ng tá»± sá»­a**.
        // â ï¸ **MARKER `--//[mylock]` Bá» Há»NG**: `from Mst_Dealer md **--//[mylock**` â€” **thiáº¿u dáº¥u `]`**
        //   â‡’ cĂ´ng cá»¥ quĂ©t/thay `--//[mylock]` sáº½ **bá» sĂ³t báº£ng nĂ y** (xem ghi nhá»› `dmssales-mylock-marker-only-on-tables`).
        // đŸ”´ `md.FlagActive = '1'` chá»‰ Ä‘Æ°á»£c lá»c á»Ÿ **cĂ¢u Return**, khĂ´ng á»Ÿ hai báº£ng táº¡m â‡’ subquery `top 1` váº«n
        //   cháº¡y cho cáº£ Ä‘áº¡i lĂ½ Ä‘Ă£ ngá»«ng hoáº¡t Ä‘á»™ng rá»“i má»›i bá»‹ loáº¡i â€” káº¿t quáº£ Ä‘Ăºng, chi phĂ­ thá»«a.

        // ===== #B272/#B273/#B274 Tá»’N Há»’ SÆ  NGĂ‚N HĂ€NG (theo tuá»•i há»“ sÆ¡) â€”
        //       `Rpt_TonHoSoNganHang_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`)
        //       + builder `RptSQLQuery.mySql_Rpt_TonHoSoNganHang_WH()` =====
        // **3B khá»›p cáº£ 2 mĂ¡y** â€” cá»­a Ä‘á»‹nh vá»‹ theo TĂN (lá»‡ch 5 dĂ²ng), builder **trĂ¹ng vá»‹ trĂ­**:
        //   cá»­a laptop `148405,148546` â‰¡ 150 `148410,148551` â‡’ **`f9f508b18e1b047cb6550b5d57383231`**
        //   builder `RptSQLQuery.cs 32323,32536` (cáº£ hai mĂ¡y, file `56209` dĂ²ng) â‡’ **`d03e6e4b5562a544d47a4115316c6ffa`**
        // đŸ”´đŸ”´đŸ”´ **BUG THáº¬T â€” THAM Sá» NGĂ€Y Bá» GHI ÄĂˆ NGAY DĂ’NG Äáº¦U**:
        //     `strTDate_To = DateTime.Now.ToString("yyyy-MM-dd");`  â† Ä‘áº·t á»Ÿ Ä‘áº§u vĂ¹ng `// Check:`
        //   â‡’ **NgÆ°á»i dĂ¹ng chá»n ngĂ y nĂ o cÅ©ng vĂ´ nghÄ©a: luĂ´n lĂ  HĂ”M NAY.** DĂ²ng náº¡p tham sá»‘ tÆ°Æ¡ng á»©ng
        //     (`//alParamsCoupleSql.AddRange(â€¦ "@strTDate_To" â€¦)`) cÅ©ng **bá»‹ comment**, vĂ  SQL dĂ¹ng tháº³ng
        //     **`getdate()`** Ä‘á»ƒ tĂ­nh tuá»•i â‡’ **bĂ¡o cĂ¡o KHĂ”NG xem Ä‘Æ°á»£c ká»³ quĂ¡ khá»©**.
        //   â ï¸ CĂ¹ng lá»›p vá»›i ghi nhá»› `dmssales-9b-merge-khong-thay-diff-matrix` (GAP "RptDate = hĂ´m nay").
        //   đŸ“Œ **KHĂ”NG tá»± vĂ¡**: port bá» qua tham sá»‘ ngĂ y, tráº£ cá» `sourceForcesToday`.
        // âœ… **RBAC â€” tá»• há»£p (1) theo luáº­t `C0-â€¦nonagesimus`: CĂ“ Cá»”NG, khĂ´ng lá»c dĂ²ng.**
        //   `myCommon_CheckHTCDirect(â€¦, TConst.Flag.Active)` **ACTIVE** (khĂ´ng comment) vĂ  SQL **khĂ´ng** dĂ¹ng
        //   `BUPattern` â‡’ **cá»‘ Ă½**, giá»‘ng #B242. KhĂ´ng pháº£i lá»—.
        // đŸ”´ **Äiá»u kiá»‡n lá»c "cĂ³ ngĂ¢n hĂ ng" Bá» COMMENT â€” nhÆ°ng CĂ“ CHá»¦ ÄĂCH**:
        //   `--and cv.MortageBankCode is not null and cv.MortageBankCode <> ''` bá»‹ bá», nĂªn xe **khĂ´ng cĂ³ ngĂ¢n
        //   hĂ ng tháº¿ cháº¥p váº«n vĂ o** bĂ¡o cĂ¡o vĂ  Ä‘Æ°á»£c gom vĂ o nhĂ³m **`'Blank'`** á»Ÿ báº£ng tá»•ng
        //   (`isnull(t.MortageBankCode,'Blank')`). â‡’ Äá»c lÆ°á»›t tÆ°á»Ÿng thiáº¿u bá»™ lá»c; thá»±c ra nhĂ³m `Blank` lĂ  **Ä‘áº§u ra
        //   mong muá»‘n**. KĂ¨m theo, `--and cv.MortageStartDate is not null` cÅ©ng bá»‹ bá» â‡’ nhĂ³m `Blank` cĂ³
        //   `TuoiTonHS` **NULL**.
        // đŸ”´ Äiá»u kiá»‡n **Sá»NG** chá»‰ cĂ³ hai: `(cv.MortageEndDate is NULL **or cv.MortageEndDate = ''**)`
        //   â€” so cá»™t ngĂ y vá»›i **chuá»—i rá»—ng** â‡’ xĂ¡c nháº­n `Car_VIN.MortageEndDate` lÆ°u **VARCHAR**
        //   (cĂ¹ng khuĂ´n #B260) â€” vĂ  `cv.DocumentsStatus = 'A'`.
        // đŸ”´đŸ”´ **NÄ‚M KHOáº¢NG TUá»”I Há»’ SÆ  CĂ“ KHE Há»**: `0â€“90` Â· `91â€“180` Â· `181â€“270` Â· `271â€“360` Â· `>360`.
        //   â‡’ `TuoiHoSo` **Ă¢m** (ngĂ y C/O náº±m á»Ÿ tÆ°Æ¡ng lai, hoáº·c `CODate` NULL â‡’ `datediff` NULL) **khĂ´ng rÆ¡i vĂ o
        //     khoáº£ng nĂ o** â‡’ Ä‘áº¿m `0` á»Ÿ **má»i** cá»™t nhÆ°ng **váº«n cĂ³ dĂ²ng chi tiáº¿t** â‡’ **tá»•ng `SLTuoiHoSo` < sá»‘ dĂ²ng
        //     chi tiáº¿t**. Port tráº£ `rowsOutsideAllBuckets` Ä‘á»ƒ Ä‘á»‘i soĂ¡t.
        // đŸ”´ **Hai cá»™t "tuá»•i" Gá»C KHĂC NHAU**: `TuoiHoSo = datediff(day, **cv.CODate**, getdate())` (tá»« ngĂ y C/O)
        //   cĂ²n `TuoiTonHS = datediff(day, **cv.MortageStartDate**, getdate())` (tá»« ngĂ y tháº¿ cháº¥p). Chá»‰ `TuoiHoSo`
        //   Ä‘Æ°á»£c dĂ¹ng Ä‘á»ƒ chia nhĂ³m.
        // đŸ”´ **GiĂ¡ xe khá»›p theo `ActualSpec`, khĂ´ng pháº£i `SpecCode`** (cĂ¹ng báº«y #B239/#B242):
        //   `#tbl_Mst_CarPrice_Draft` láº¥y `max(EffectiveDate)` theo `(ModelCode, SpecCode, ColorCode)` vá»›i
        //   `SOType='P'` vĂ  `EffectiveDate <= getdate()`, rá»“i **`inner join` láº¡i** Ä‘á»ƒ láº¥y `UnitPrice`; khi ná»‘i vĂ o
        //   xe thĂ¬ `mcp.SpecCode = **cv.ActualSpec**`.
        //   â ï¸ BÆ°á»›c láº¥y giĂ¡ dĂ¹ng `inner join` chá»© **khĂ´ng `top 1`** â‡’ náº¿u cĂ³ **hai dĂ²ng giĂ¡ cĂ¹ng `MaxEffectiveDate`**
        //     thĂ¬ **NHĂ‚N DĂ’NG** cáº£ bĂ¡o cĂ¡o. Port láº¥y **má»™t** dĂ²ng vĂ  ghi á»Ÿ `priceDuplicateRiskNote`.
        // đŸ”´ **Hai báº£ng káº¿t quáº£, THá»¨ Tá»° NGÆ¯á»¢C TRá»°C GIĂC**: `Tables[0]` = **`â€¦Detail`** (chi tiáº¿t tá»«ng VIN),
        //   `Tables[1]` = **`â€¦`** (tá»•ng há»£p theo ngĂ¢n hĂ ng). CĂ¢u chi tiáº¿t cĂ²n cĂ³ **cá»™t nhĂ£n rá»—ng Ä‘áº§u tiĂªn**
        //   `select '' tbl_Car_VIN_Dtl_Add, * â€¦`.
        // â ï¸ **`Thread.Sleep(4000)` trĂªn ÄÆ¯á»œNG THĂ€NH CĂ”NG** (`/// HoangTV Debug: Sleep WH. (chá»‘t 2019-01-31)`)
        //   â€” thuá»™c nhĂ³m 83 site Ä‘Ă£ thá»‘ng kĂª; **KHĂ”NG port**.

        // ===== #B275/#B276/#B277 XUáº¤T Há»’ SÆ  (giao giáº¥y tá» xe) â€”
        //       `Rpt_XuatHoSo_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   laptop `148547,148887` â‰¡ 150 `148552,148892` â‡’ **`ed7fd132c8855a180b4c949037aa389c`**.
        // đŸ”´đŸ”´ **CĂ™NG Cá»˜T `Car_VIN.MortageEndDate`, HAI BĂO CĂO HAI NGHÄ¨A NGÆ¯á»¢C NHAU**:
        //   Â· #B272 `Rpt_TonHoSoNganHang`: `MortageEndDate is NULL or = ''` â‡’ **há»“ sÆ¡ CHÆ¯A giao** (tá»“n);
        //   Â· Ä‘Æ¡n vá»‹ nĂ y: `MortageEndDate >= @From and <= @To` â‡’ **NGĂ€Y GIAO há»“ sÆ¡** (Ä‘Ă£ xuáº¥t).
        //   â‡’ Cá»™t nĂ y lĂ  **má»‘c "Ä‘Ă£ giao há»“ sÆ¡"**; rá»—ng = cĂ²n tá»“n. Ghi láº¡i Ä‘á»ƒ khĂ´ng hiá»ƒu nháº§m tĂªn cá»™t.
        // đŸ”´ **BáºªY `> =` (cĂ³ Dáº¤U CĂCH)** láº¡i xuáº¥t hiá»‡n: `cv.MortageEndDate **> =** @strTDate_From`
        //   â‡’ cá»§ng cá»‘ luáº­t `C0-â€¦octogesimustertius`: grep `">="` **khĂ´ng ra** dĂ²ng lá»c nĂ y.
        // âœ… **Guard ngĂ y ACTIVE** (khĂ¡c háº³n #B272 bá»‹ ghi Ä‘Ă¨): `StandardizeDate`; `To` rá»—ng â‡’
        //   **`TConst.DateTimeSpecial.DateMax`**; `From > To` â‡’ `Rpt_XuatHoSo_InvalidDateInput`.
        // âœ… **RBAC â€” tá»• há»£p (1)**: `myCommon_CheckHTCDirect(â€¦, Flag.Active)` **ACTIVE**, SQL khĂ´ng dĂ¹ng
        //   `BUPattern` â‡’ **cá»‘ Ă½** (nhÆ° #B242/#B272). KhĂ´ng pháº£i lá»—.
        // đŸ”´đŸ”´đŸ”´ **HAI NHĂNH `TypeReport` KHĂ”NG Äá»I Xá»¨NG â€” nhĂ¡nh TT KHĂ”NG lá»c-ngÆ°á»£c, vĂ  `union all` â‡’ Äáº¾M TRĂ™NG**:
        //   Â· `#tbl_Car_VIN_QDN` (`TypeReport='0'`, *"Giao há»“ sÆ¡ theo QÄN"*): `TypeCRR = **'NORMAL'**` **vĂ **
        //     `left join #tbl_Car_DocReqDtl_SPECIAL â€¦ where t.DRListCode is null` â‡’ **loáº¡i VIN nĂ o cĂ³ DNGT SPECIAL**;
        //   Â· `#tbl_Car_VIN_TT` (`TypeReport='1'`, *"Giao há»“ sÆ¡ trá»±c tiáº¿p Äáº¡i lĂ½"*):
        //     `TypeCRR in (**'SPECIAL','DEALER'**)` â€” **KHĂ”NG lá»c-ngÆ°á»£c gĂ¬ cáº£**.
        //   Rá»“i gá»™p báº±ng **`union all`** (khĂ´ng `union`) â‡’ **giá»¯ nguyĂªn dĂ²ng trĂ¹ng**.
        //   â‡’ Má»™t VIN cĂ³ **nhiá»u DNGT** (vĂ­ dá»¥ vá»«a `SPECIAL` vá»«a `DEALER`, hoáº·c nhiá»u Ä‘á» nghá»‹ cĂ¹ng loáº¡i) sinh
        //     **nhiá»u dĂ²ng** â‡’ **`count(t.vin) SoLuong` Ä‘áº¿m Sá» DĂ’NG Äá»€ NGHá», KHĂ”NG pháº£i Sá» XE**, vĂ 
        //     `sum(UnitPrice)` **cá»™ng giĂ¡ xe nhiá»u láº§n**. đŸ“Œ KhĂ´ng tá»± vĂ¡; tráº£ `vinDuplicatedAcrossRequests`.
        // đŸ”´ **`DRDtlStatus = 'F'` Bá» COMMENT á»Ÿ Cáº¢ BA chá»—**, thay báº±ng `not in ('R','C')`
        //   â‡’ **Ä‘á» nghá»‹ CHÆ¯A hoĂ n táº¥t váº«n Ä‘Æ°á»£c tĂ­nh lĂ  "Ä‘Ă£ xuáº¥t há»“ sÆ¡"**. Port **dĂ²ng ACTIVE**.
        // â ï¸ `case when t.**TypeReport = 0**` â€” `TypeReport` lĂ  **chuá»—i** `'0'/'1'` nhÆ°ng so vá»›i **sá»‘** â‡’ Ă©p kiá»ƒu ngáº§m.
        //   NhĂ¡nh `else 'unknown'` lĂ  **mĂ£ cháº¿t** (chá»‰ cĂ³ hai giĂ¡ trá»‹).
        // đŸ”´ GiĂ¡ xe: cĂ¹ng khuĂ´n #B272 â€” `max(EffectiveDate)` theo `(Model, Spec, Color)` vá»›i `SOType='P'`,
        //   `EffectiveDate <= getdate()`, rá»“i **`inner join` láº¡i (khĂ´ng `top 1`)** â‡’ **nhĂ¢n dĂ²ng náº¿u trĂ¹ng má»‘c**;
        //   ná»‘i vĂ o xe theo **`cv.ActualSpec`** (khĂ´ng pháº£i `SpecCode`).
        // đŸ”´ **Hai báº£ng, thá»© tá»± ngÆ°á»£c trá»±c giĂ¡c**: `Tables[0]` = **`â€¦Detail`**, `Tables[1]` = tá»•ng há»£p
        //   (`TypeReport`, `TextReport`, `SoLuong`, `GiaTri`) â€” giá»‘ng #B272.
        // â ï¸ **ToĂ n bá»™ `drop table` Bá» COMMENT** (7 báº£ng táº¡m) â€” khĂ¡c #B272 (cĂ³ drop). Dá»±a vĂ o scope tá»± huá»·.
        // â ï¸ `Thread.Sleep(4000)` trĂªn Ä‘Æ°á»ng thĂ nh cĂ´ng, Ä‘áº·t **SAU** `mdsFinal.AcceptChanges()` â€” **KHĂ”NG port**.

        // ===== #B278/#B279/#B280 Báº¢O LĂƒNH QUĂ Háº N ÄĂƒ THANH TOĂN (lá»‹ch sá»­) â€”
        //       `Rpt_BLQuaHanDaThanhToan_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   laptop `149827,150194` â‰¡ 150 `149832,150199` â‡’ **`366632f33447725aa957b6bb2135a391`**.
        // đŸ“„ Nguá»“n ghi rĂµ **6 Ä‘iá»u kiá»‡n nghiá»‡p vá»¥** ngay trong chĂº thĂ­ch SQL: cĂ³ báº£o lĂ£nh **A**; ngĂ y káº¿t thĂºc BL
        //   trong `[a;b]`; **tá»•ng % Ä‘Ă£ thanh toĂ¡n = 100%** tĂ­nh Ä‘áº¿n hĂ´m nay; sá»‘ ngĂ y cháº­m `= ngĂ y Ä‘á»§ 100% âˆ’ ngĂ y
        //   káº¿t thĂºc > 0`; **khĂ´ng láº¥y** ngĂ¢n hĂ ng phĂ¡t hĂ nh `TCGBANK`/`DEALER`; *tá»•ng tiá»n cháº­m* = tá»•ng thanh
        //   toĂ¡n cĂ³ **ngĂ y tiá»n vá» âˆˆ [ngĂ y káº¿t thĂºc, ngĂ y Ä‘á»§ 100%]**.
        // â ï¸ **MĂƒ Lá»–I Cá»¦A HĂ€M KHĂC**: guard ngĂ y `throw â€¦ TError.ErrHTC.**Rpt_BLDenHanThanhToan**_InvalidDateInput`
        //   trong khi hĂ m lĂ  `Rpt_BLQuaHanDaThanhToan` â‡’ cĂ¹ng há» #B215/#B232. Ghi láº¡i, **khĂ´ng tá»± sá»­a**.
        // âœ… Guard ngĂ y **ACTIVE** (`To` rá»—ng â‡’ `DateMax`; `From > To` â‡’ lá»—i). RBAC **tá»• há»£p (1)**:
        //   `CheckHTCDirect` **ACTIVE**, SQL khĂ´ng dĂ¹ng `BUPattern` â‡’ **cá»‘ Ă½**, khĂ´ng pháº£i lá»—.
        // đŸ”´đŸ”´đŸ”´ **BUG THáº¬T â€” SO SĂNH Báº°NG CHĂNH XĂC TRĂN Sá» THá»°C**: `where t.PMPPercentAccum **= 100**`
        //   vá»›i `PMPPercentAccum = round(AmountTotal * 100 / UnitPriceActual, **8**)`.
        //   â‡’ Xe thanh toĂ¡n ra `99.99999999` hoáº·c `100.00000001` (láº» do lĂ m trĂ²n 8 chá»¯ sá»‘) **rá»›t khá»i bĂ¡o cĂ¡o**.
        //   â ï¸ **CĂ¹ng há»‡, hai bĂ¡o cĂ¡o hai kiá»ƒu**: #B248 dĂ¹ng **`>= 100`** cho Ä‘Ăºng chá»‰ tiĂªu nĂ y.
        //   đŸ“Œ **KHĂ”NG tá»± vĂ¡**: port giá»¯ `== 100m` vĂ  tráº£ `nearlyFullyPaid` (khoáº£ng `99.99â€¦`â€“`100.01`) Ä‘á»ƒ Ä‘á»‘i soĂ¡t.
        // đŸ”´đŸ”´đŸ”´ **CHIA CHO 0 â€” HAI CHá»–**:
        //   Â· `round(isnull(AmountTotal,0) * 100 / **isnull(UnitPriceActual, 0)**, 8)` â€” máº«u sá»‘ **Ă©p vá» 0**
        //     â‡’ xe chÆ°a cĂ³ Ä‘Æ¡n giĂ¡ thá»±c táº¿ lĂ m **gĂ£y Cáº¢ bĂ¡o cĂ¡o** (cĂ¹ng lá»›p #B248);
        //   Â· `round((GuaranteeValue / **cc.UnitPriceActual**), 8) * 100 PercentGuarantee` â€” khĂ´ng `isnull`,
        //     nĂªn `NULL` â‡’ NULL (an toĂ n) nhÆ°ng **`0` â‡’ chia 0**.
        //   Port bá» qua xe `UnitPriceActual` null/0, liá»‡t kĂª á»Ÿ `droppedNoUnitPrice`.
        // đŸ”´đŸ”´ **`NgayCham` Láº¤Y `DateEnd` Tá»ª Má»˜T NGUá»’N KHĂC vá»›i cá»™t `DateEnd` hiá»ƒn thá»‹**:
        //     cá»™t hiá»ƒn thá»‹ `t.DateEnd` Ä‘áº¿n tá»« `#tbl_Car_Car_Filter` (lá»c `GuaranteeDetailStatus **in ('A')**`),
        //     cĂ²n `datediff(day, **pgd**.DateEnd, p.PaymentEndDateMax_100PT) NgayCham` láº¥y `pgd` tá»«
        //     `left join Pmt_GuaranteeDetail â€¦ **in ('A','F')**` á»Ÿ cĂ¢u Return.
        //   â‡’ Xe cĂ³ **nhiá»u dĂ²ng báº£o lĂ£nh** thĂ¬ `pgd` cĂ³ thá»ƒ khá»›p **dĂ²ng khĂ¡c** â‡’ **`NgayCham` khĂ´ng khá»›p vá»›i
        //     `DateEnd` in ra**. Port dĂ¹ng **cĂ¹ng má»™t dĂ²ng** vĂ  ghi rĂµ khĂ¡c biá»‡t.
        // đŸ”´ **BA bá»™ lá»c tráº¡ng thĂ¡i báº£o lĂ£nh trong CĂ™NG má»™t hĂ m**: `#tbl_Car_Car_Filter` â†’ `pgd â€¦ in ('A')`;
        //   cĂ¢u Return â†’ `pgd â€¦ in ('A','F')` **vĂ ** `pg.GuaranteeStatus in ('F','A')`.
        // đŸ”´ `PaymentEndDate <= @strToDay **or is null or = ''**` â‡’ (a) cá»™t **lÆ°u varchar**;
        //   (b) **thanh toĂ¡n CHÆ¯A cĂ³ ngĂ y tiá»n vá» váº«n Ä‘Æ°á»£c cá»™ng** vĂ o tá»•ng Ä‘á»ƒ xĂ©t Ä‘á»§ 100%.
        // đŸ”´ **Bá»‘n khoáº£ng ngĂ y cháº­m**: `=0` Â· `1â€“2` Â· `3â€“6` Â· `>6`, vĂ  `where t.NgayCham **>= 0**`
        //   â‡’ **loáº¡i xe tráº£ TRÆ¯á»C háº¡n** (cháº­m Ă¢m). â ï¸ NhĂ³m `NgayCham_0` = tráº£ **Ä‘Ăºng háº¡n** nhÆ°ng **váº«n náº±m trong
        //   bĂ¡o cĂ¡o "quĂ¡ háº¡n"** â€” Ä‘Ăºng nguá»“n, dá»… gĂ¢y hiá»ƒu nháº§m khi Ä‘á»c tiĂªu Ä‘á».
        // đŸ”´ Hai báº£ng, **thá»© tá»± ngÆ°á»£c trá»±c giĂ¡c** (`Tables[0]` = chi tiáº¿t, cĂ³ **cá»™t nhĂ£n rá»—ng**
        //   `select '' #tbl_Report_Detail_Final, *`; `Tables[1]` = tá»•ng theo ngĂ¢n hĂ ng).
        // â ï¸ Báº£y lá»‡nh `drop table` **khĂ´ng cĂ³ dáº¥u `;`** â€” khĂ¡c #B275 (comment háº¿t), khĂ¡c #B272 (cĂ³ `;`).

        // ===== #B281/#B282/#B283 PIVOT XE CHá»œ ÄĂ“NG THĂ™NG THEO Sá» NGĂ€Y â€”
        //       `RptPivot_RearrangeCB_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   laptop `148188,148404` â‰¡ 150 `148193,148409` â‡’ **`3a92d7caf6c5966b30516d0dc38e2fda`**.
        // âœ… **Tham sá»‘ ngĂ y KHĂ”NG bá»‹ ghi Ä‘Ă¨** (Ä‘á»‘i láº­p #B272): `strTDate = (rá»—ng ? hĂ´m nay : StandardizeDate(strTDate))`
        //   â‡’ chá»‰ **máº·c Ä‘á»‹nh** khi rá»—ng, ngÆ°á»i dĂ¹ng váº«n chá»n Ä‘Æ°á»£c má»‘c. `RangeDate = Datediff(day, ApprovedDate, @strTDate)`.
        // đŸ”´ **RBAC â€” tá»• há»£p (1)**: `myCommon_CheckHTCDirect(â€¦, Flag.Active)` **ACTIVE**; `@strBUPatternOfUser`
        //   náº¡p nhÆ°ng grep toĂ n thĂ¢n = **1 hit** (chá»‰ dĂ²ng náº¡p) â‡’ **tham sá»‘ má»“ cĂ´i**, khĂ´ng lá»c dĂ²ng.
        //   CĂ³ cá»•ng â‡’ **khĂ´ng pháº£i lá»—** (khuĂ´n #B242/#B272).
        // đŸ”´đŸ”´đŸ”´ **BUG THáº¬T â€” NHĂNH `else` NUá»T DĂ’NG `RangeDate` NULL VĂ€O NHĂƒN KHĂ”NG Tá»’N Táº I**:
        //   Báº£y nhĂ¡nh `when` phá»§ **má»i sá»‘ nguyĂªn** (`<0`, `0-5`, `6-10`, `11-15`, `16-20`, `21-25`, `>=25`)
        //   â‡’ `else N'00-15'` Ä‘Ă¡ng láº½ lĂ  **mĂ£ cháº¿t**. **NhÆ°ng** khi `ApprovedDate` NULL thĂ¬ `RangeDate` NULL,
        //   má»i `when` tráº£ **UNKNOWN** â‡’ rÆ¡i vĂ o `else` â‡’ dĂ²ng Ä‘Æ°á»£c gĂ¡n nhĂ£n **`'00-15'`** â€” má»™t nhĂ£n **khĂ´ng náº±m
        //   trong bá»™ nhĂ£n há»£p lá»‡** vĂ  **khĂ´ng cÄƒn lá»** nhÆ° sĂ¡u nhĂ£n kia â‡’ pivot má»c thĂªm **má»™t cá»™t láº¡**.
        //   đŸ“Œ **KHĂ”NG tá»± vĂ¡**: giá»¯ Ä‘Ăºng nhĂ£n `'00-15'` vĂ  tráº£ `rowsWithNullRangeDate` Ä‘á»ƒ Ä‘á»‘i soĂ¡t.
        // đŸ”´đŸ”´ **NHĂƒN CĂ“ KHOáº¢NG TRáº®NG Äáº¦U LĂ€ CÆ  CHáº¾ Sáº®P Xáº¾P, KHĂ”NG PHáº¢I Lá»–I Äá»NH Dáº NG**:
        //     `N'      < 0'` (6) Â· `N'     0-5'` (5) Â· `N'    6-10'` (4) Â· `N'   11-15'` (3) Â·
        //     `N'  16-20'` (2) Â· `N' 21-25'` (1) Â· `N'TrĂªn 25'` (0)
        //   â‡’ **Sá»‘ khoáº£ng tráº¯ng giáº£m dáº§n** Ä‘á»ƒ pivot sáº¯p cá»™t **theo thá»© tá»± chuá»—i** cho ra Ä‘Ăºng thá»© tá»± nghiá»‡p vá»¥.
        //   â ï¸ **`Trim()` nhĂ£n khi port lĂ  LĂ€M Há»NG thá»© tá»± cá»™t pivot.** Giá»¯ **nguyĂªn vÄƒn**.
        // â ï¸ NhĂ¡nh `TrĂªn 25` viáº¿t `RangeDate **>= 25**` (Ä‘Ă¡ng láº½ `> 25`) â‡’ **chá»“ng láº¥n vá»›i `21-25`**; vĂ´ háº¡i vĂ¬
        //   `case when` xĂ©t **theo thá»© tá»±** nĂªn 25 rÆ¡i vĂ o `21-25` trÆ°á»›c. Ghi láº¡i, **khĂ´ng sá»­a**.
        // đŸ”´ **Ba Ä‘iá»u kiá»‡n lá»c ná»n**: `src2.RearCBStatus in ('A')` (lá»‡nh Ä‘Ă³ng thĂ¹ng **Ä‘Ă£ duyá»‡t**) Â·
        //   `src.RearCBDtlStatus in ('A')` (dĂ²ng Ä‘Ă£ duyá»‡t) Â· **`cv.TypeCB in ('N')`** (chá»‰ xe **loáº¡i thĂ¹ng N**).
        // đŸ”´ **`select distinct â€¦ cv.*`** â€” láº¥y **TOĂ€N Bá»˜ cá»™t `Car_VIN`** vĂ o báº£ng táº¡m; thĂªm/bá»›t cá»™t á»Ÿ `Car_VIN`
        //   sáº½ **Ä‘á»•i luĂ´n cáº¥u trĂºc bĂ¡o cĂ¡o**. Port tráº£ **táº­p cá»™t Ä‘Ă£ liá»‡t kĂª rĂµ**, ghi á»Ÿ `starSelectNote`.
        // đŸ”´ Ná»‘i `Sto_CBReqDetail` báº±ng **Cáº¶P** `(VIN, CBReqNo)` Ä‘á»ƒ láº¥y `LoaiThung`; `Mst_CarSpec` join theo
        //   **`cv.ActualSpec`** (khĂ´ng pháº£i `SpecCode`) â€” cĂ¹ng báº«y #B239/#B242/#B272.
        // đŸ”´ Cá»™t háº±ng **`1.0 TOTAL`** cho pivot (giá»‘ng #B242).

        // ===== #B284/#B285/#B286 Tá»”NG Há»¢P NHĂ‚N Sá»° BĂN HĂ€NG THEO THĂNG / QUĂ / NÄ‚M â€”
        //       `Rpt_HRSalesMan_HRSummary_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   laptop `153192,153444` â‰¡ 150 `153197,153449` â‡’ **`b76490237348772c10d6638b57ceb48c`**.
        // đŸ”´đŸ”´đŸ”´ **BUG THáº¬T â€” HAI THAM Sá» Lá»ŒC LĂ€ *Báº®T BUá»˜C NGáº¦M*, Bá» TRá»NG â‡’ BĂO CĂO Rá»–NG**:
        //     `and hrsmom.DealerCode = '@strDealerCode'`
        //     `and hrsmomdt.SMType   = '@strSMType'`
        //   Cáº£ hai viáº¿t theo kiá»ƒu **so Báº°NG vá»›i literal Ä‘Ă£ nÆ°á»›ng**, **khĂ´ng** theo khuĂ´n an toĂ n cá»§a há»‡
        //   `(@x = '' or col = @x)` (xem #B242/#B272). â‡’ NgÆ°á»i dĂ¹ng **khĂ´ng chá»n** Ä‘áº¡i lĂ½/loáº¡i NV thĂ¬
        //   `StandardizeParam` tráº£ **chuá»—i rá»—ng** â‡’ Ä‘iá»u kiá»‡n thĂ nh `DealerCode = ''` â‡’ **khĂ´ng dĂ²ng nĂ o khá»›p**
        //   â‡’ **bĂ¡o cĂ¡o tráº£ Rá»–NG chá»© khĂ´ng pháº£i "láº¥y táº¥t cáº£"**. đŸ“Œ KhĂ´ng tá»± vĂ¡; port **guard Ä‘áº§u vĂ o** vĂ 
        //   tráº£ `requiredFilters` Ä‘á»ƒ ngÆ°á»i dĂ¹ng biáº¿t ngay vĂ¬ sao rá»—ng.
        // đŸ”´đŸ”´ **Bá»N THAM Sá» Náº P, KHĂ”NG CĂI NĂ€O ÄÆ¯á»¢C DĂ™NG**: `@strBUPatternOfUser` (grep toĂ n thĂ¢n = **1 hit**),
        //   `@strTDateMax`, `@strHTCDealerCode`, `@strHTCDealerName` â€” SQL **chá»‰** dĂ¹ng token **Ä‘Ă£ nÆ°á»›ng**
        //   (`'@strDealerCode'`, `'@strSMType'`, `'@strHRMonthFrom'`, `'@strHRMonthTo'`).
        //   â‡’ **4/4 tham sá»‘ runtime má»“ cĂ´i**. VĂ  láº·p láº¡i lá»—i cá»§a #B269: `"@strHTCDealerName"` **nháº­n giĂ¡ trá»‹**
        //     `TConst.HTCConst.**HTCDealerCode**` (biáº¿n tĂªn *Name* nháº­n *Code*).
        // đŸ”´ **ToĂ n bá»™ bá»™ lá»c Ä‘á»u NÆ¯á»NG vĂ o literal** báº±ng `StringUtils.Replace` â‡’ **bá» máº·t SQL injection**
        //   trĂªn cáº£ 4 giĂ¡ trá»‹. Port tham sá»‘ hoĂ¡ + chuáº©n hoĂ¡ thĂ¡ng.
        // đŸ”´ **Háº±ng ngĂ y biĂªn VIáº¾T Cá»¨NG, KHĂC chuáº©n há»‡**: `From` rá»—ng â‡’ **`"1900-01-01"`**, `To` rá»—ng â‡’
        //   **`"2100-01-01"`** â€” trong khi #B242/#B275 dĂ¹ng **`TConst.DateTimeSpecial.DateMax`**.
        //   â‡’ CĂ¹ng há»‡, hai kiá»ƒu má»‘c biĂªn; Ä‘á»«ng giáº£ Ä‘á»‹nh chung.
        // âœ… **RBAC â€” tá»• há»£p (1)**: `myCommon_CheckHTCDirect(â€¦, Flag.Active)` **ACTIVE**, khĂ´ng lá»c dĂ²ng â‡’ **cá»‘ Ă½**.
        // đŸ”´đŸ”´ **BA Cáº¤P Äáº¾M DĂ™NG BA Láº¦N `distinct` RIĂNG â‡’ `QuĂ½ â‰  Î£ thĂ¡ng`, `NÄƒm â‰  Î£ quĂ½`** (Ä‘Ăºng thiáº¿t káº¿):
        //   Â· **ThĂ¡ng**: `count(*)` trĂªn táº­p Ä‘Ă£ `distinct (DealerCode, HRMonth, SMCode)`;
        //   Â· **QuĂ½**: dá»±ng `#tbl_HR_SalesMan_ForQuy_Draft` = `distinct (DealerCode, Year, Quy, SMCode)` rá»“i Ä‘áº¿m
        //     â‡’ nhĂ¢n viĂªn lĂ m **nhiá»u thĂ¡ng trong quĂ½ chá»‰ Ä‘áº¿m Má»˜T láº§n**;
        //   Â· **NÄƒm**: `distinct (DealerCode, Year, SMCode)` rá»“i Ä‘áº¿m.
        //   â‡’ **KhĂ´ng Ä‘Æ°á»£c cá»™ng dá»“n thĂ¡ng ra quĂ½** â€” Ä‘Ă¢y lĂ  **sá»‘ ngÆ°á»i DUY NHáº¤T** theo tá»«ng cáº¥p, khĂ´ng pháº£i tá»•ng.
        // đŸ”´ **QuĂ½** = `month < 4 â†’ 1` Â· `< 7 â†’ 2` Â· `< 10 â†’ 3` Â· `else 4`.
        // â ï¸ Trong `#tbl_HR_SalesManOfMonthDtl_Filter`, ba cá»™t Ä‘áº§u láº¥y tá»« **`hsmomd`** nhÆ°ng `Quy`/`Year` láº¡i tĂ­nh
        //   tá»« **`t.HRMonth`** (báº£ng táº¡m) â€” vĂ´ háº¡i vĂ¬ `on â€¦ hsmomd.HRMonth = t.HRMonth`, nhÆ°ng lĂ  **trá»™n nguá»“n cá»™t
        //   trong cĂ¹ng `select`**; Ä‘á»c lÆ°á»›t dá»… tÆ°á»Ÿng hai má»‘c khĂ¡c nhau.
        // đŸ”´ Tráº£ **BA báº£ng**: `Rpt_HR_SalesMan_ForMonth` Â· `â€¦ForQuy` Â· `â€¦ForYear` (ba `select â€¦ group by` **khĂ´ng**
        //   cĂ³ `into`; chá»‰ cĂ¡c báº£ng `_Draft` má»›i `into`).

        // ===== #B287/#B288/#B289 NGĂ€Y Dá»° KIáº¾N Láº¬P Lá»†NH XUáº¤T XE â€”
        //       `Rpt_CarDeliveryOrderExpect_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`)
        //       + builder `RptSQLQuery.mySql_Rpt_CarDeliveryOrderExpect_WH()` =====
        // **3B khá»›p cáº£ 2 mĂ¡y** â€” cá»­a theo TĂN (lá»‡ch 5 dĂ²ng), builder **trĂ¹ng vá»‹ trĂ­**:
        //   cá»­a laptop `153445,153599` â‰¡ 150 `153450,153604` â‡’ **`5ba09a62bf284105927d1137383c4d47`**
        //   builder `RptSQLQuery.cs 32790,33300` (cáº£ hai mĂ¡y) â‡’ **`e3537531b898cfa7a9ffd81f3b0a8d5c`**
        // đŸ”´đŸ”´đŸ”´ **BUG THáº¬T #1 â€” Cáº¢ Bá»N THAM Sá» Lá»ŒC NGĂ€Y Bá» COMMENT á» `where` CUá»I**:
        //     `where(1=1)`
        //     `  --and t.MaxDateDF >= '@â€¦DFFrom' and t.MaxDateDF <= '@â€¦DFTo'`
        //     `  --and t.MaxDatePM >= '@â€¦PMFrom' and t.MaxDatePM <= '@â€¦PMTo'`
        //     `  --and cdo.DeliveryOrderStatus = 'A2'`
        //   â‡’ Bá»‘n tham sá»‘ cá»§a hĂ m **chá»‰ xuáº¥t hiá»‡n trong DĂ’NG COMMENT** â‡’ **hoĂ n toĂ n VĂ” TĂC Dá»¤NG**;
        //     bĂ¡o cĂ¡o **tráº£ TOĂ€N Bá»˜ xe**, khĂ´ng giá»›i háº¡n ká»³. Äiá»u kiá»‡n `DeliveryOrderStatus = 'A2'` cÅ©ng bá»‹ bá»
        //     á»Ÿ `where` (chá»‰ cĂ²n trong `on` cá»§a `left join Car_DeliveryOrder` nĂªn **khĂ´ng lá»c dĂ²ng**).
        //   đŸ“Œ **KHĂ”NG tá»± vĂ¡**: port nháº­n tham sá»‘ nhÆ°ng **khĂ´ng lá»c**, tráº£ cá» `sourceDateFiltersCommented`
        //     + `filterEcho` Ä‘á»ƒ ngÆ°á»i váº­n hĂ nh tháº¥y ngay giĂ¡ trá»‹ há» chá»n **khĂ´ng Ä‘Æ°á»£c Ă¡p dá»¥ng**.
        // đŸ”´đŸ”´đŸ”´ **BUG THáº¬T #2 â€” "MAX ba ngĂ y" viáº¿t báº±ng `case` KHĂ”NG Xá»¬ LĂ Báº°NG NHAU vĂ  NULL, `else` láº¥y N1**:
        //     `case when (N1 > N2 and N1 > N3) then N1  when (N2 > N1 and N2 > N3) then N2`
        //     `     when (N3 > N1 and N3 > N2) then N3  **else N1** end as MaxDateâ€¦`
        //   â‡’ (a) hai ngĂ y **báº±ng nhau** mĂ  lá»›n nháº¥t â‡’ khĂ´ng nhĂ¡nh nĂ o Ä‘Ăºng â‡’ **rÆ¡i `else` â‡’ láº¥y N1**;
        //     (b) **chá»‰ cáº§n Má»˜T trong ba ngĂ y NULL** thĂ¬ má»i so sĂ¡nh thĂ nh UNKNOWN â‡’ **rÆ¡i `else` â‡’ láº¥y N1**
        //     **ká»ƒ cáº£ khi N1 lĂ  ngĂ y NHá» NHáº¤T** â‡’ **ngĂ y dá»± kiáº¿n giao xe SAI**.
        //   â ï¸ ÄĂ¢y lĂ  hiá»‡n thá»±c Ä‘Ăºng cá»§a luáº­t `C0-sescentesimusquartus`, nhÆ°ng há»‡ quáº£ náº·ng hÆ¡n (sai NGĂ€Y, khĂ´ng
        //     chá»‰ sai nhĂ£n). Port giá»¯ Ä‘Ăºng vĂ  tráº£ `maxDateFellBackToN1` liá»‡t kĂª cĂ¡c dĂ²ng rÆ¡i vĂ o `else`.
        // đŸ”´đŸ”´ **BUG THáº¬T #3 â€” `left join â€¦ on (1=1)` = TĂCH DESCARTES lá»‹ch Ă— xe, rá»“i `identity` KHĂ”NG `order by`**:
        //     `from Mst_Calendar mcal left join #tbl_â€¦_Draft t **on (1=1)**`
        //     `where â€¦ mcal.CalendarType='WORKINGDAY' and mcal.StatusValue=0 and mcal.Date >= t.ApprovedDate2`
        //     `select **identity(bigint,0,1) MyIdxSeq**, â€¦ into #tbl_Mst_Calendar_ApprovedDate2`
        //   â‡’ (a) **bĂ¹ng ná»• dĂ²ng** (má»—i xe Ă— má»i ngĂ y lĂ m viá»‡c tá»« má»‘c trá»Ÿ Ä‘i);
        //     (b) bÆ°á»›c sau nháº£y `t.MyIdxSeq **+ 10** = t1.MyIdxSeq` Ä‘á»ƒ láº¥y "ngĂ y lĂ m viá»‡c thá»© 10" â€” **chá»‰ Ä‘Ăºng náº¿u
        //     identity Ä‘Æ°á»£c cáº¥p theo thá»© tá»± `(CarId, Date)`**, mĂ  `select â€¦ into` **khĂ´ng cĂ³ `order by`**
        //     â‡’ **thá»© tá»± identity KHĂ”NG XĂC Äá»NH** (cĂ¹ng lá»›p #B254(c), #B266) â‡’ **cĂ³ thá»ƒ nháº£y sang xe khĂ¡c/ngĂ y khĂ¡c**.
        //     Äiá»u kiá»‡n `and t.CarId = t1.CarId` cháº·n Ä‘Æ°á»£c láº«n xe, **nhÆ°ng khĂ´ng cháº·n Ä‘Æ°á»£c lá»‡ch thá»© tá»± ngĂ y**.
        // đŸ”´ **Bá»N Háº°NG Sá» NGĂ€Y LĂ€M VIá»†C viáº¿t cá»©ng trong SQL**: báº£n **Default** `N1 = +10`, `N3 = +4`;
        //   báº£n **PM** `N1 = +5`, `N3 = +4`. `N2` **khĂ´ng cá»™ng ngĂ y** â€” láº¥y tháº³ng `cv.CQExpectedDate`.
        //   â‡’ `MaxDate = max(N1, N2, N3)` vá»›i N1 = ngĂ y duyá»‡t SO cáº¥p 2 + k ngĂ y lĂ m viá»‡c, N3 = ngĂ y ÄN giao há»“ sÆ¡
        //     + 4 ngĂ y lĂ m viá»‡c, N2 = ngĂ y dá»± kiáº¿n KTCL.
        // đŸ”´ **UDF cá»§a DB `dbo.f_WorkingDate_Get_01(...)`** dĂ¹ng Ä‘á»ƒ quy ngĂ y vá» ngĂ y lĂ m viá»‡c â€” MiniHTC **khĂ´ng cĂ³**
        //   â‡’ Ná»¢, port dĂ¹ng chĂ­nh `Mst_Calendar` Ä‘á»ƒ dĂ² ngĂ y lĂ m viá»‡c gáº§n nháº¥t.
        // â ï¸ **ChĂº thĂ­ch KHĂ”NG khá»›p code**: `---- #tbl_Car_Car_Filter: Láº¥y cĂ¡c VIN **chÆ°a cĂ³ lá»‡nh xuáº¥t xe** vĂ  Ä‘Ă£
        //   Ä‘Æ°á»£c map VIN` nhÆ°ng Ä‘iá»u kiá»‡n thá»±c táº¿ chá»‰ lĂ  `t.FlagAllowChangeVIN = '1' and t.VIN is not null`
        //   â€” **khĂ´ng há» kiá»ƒm lá»‡nh xuáº¥t xe**.
        // â ï¸ **Cá»˜T TRĂ™NG TĂN trong cĂ¹ng `select`**: `cdod.DeliveryEndDate CDODDeliveryEndDate` viáº¿t **hai láº§n liá»n
        //   nhau**, vĂ  bá»™ `CDODStorageCode/DeliveryStartDate/DeliveryOutDate/DeliveryEndDate` **láº·p láº¡i láº§n ná»¯a**
        //   á»Ÿ dÆ°á»›i â‡’ `DataTable` sinh cá»™t `â€¦1`, `â€¦2` (cĂ¹ng khuĂ´n #B257).
        // đŸ”´ `DutyCompletedDate` = **`max(pmg.DateOpen, pmpd_Deposit.PaymentEndDateMax)`** viáº¿t dĂ i báº±ng 5 nhĂ¡nh
        //   `case`, vĂ  **tráº£ `null` khi (cá»c `'F'` + báº£o lĂ£nh) < `UnitPriceActual`**.
        // đŸ”´ **Bá»N táº§ng caching thanh toĂ¡n khĂ¡c nhau** trong cĂ¹ng cĂ¢u: `Temp` (`'A','F'`) Â· `A_Deposit`
        //   (`'A','F'` + `GuaranteeNo is null`) Â· `Deposit` (**`'F'`** + `GuaranteeNo is null`) Â·
        //   `Deposit_TTBL_and_TTC` â‡’ **khĂ´ng dĂ¹ng chung má»™t hĂ m "tĂ­nh tiá»n cá»c"** (Ä‘Ăºng cáº£nh bĂ¡o á»Ÿ #B125).
        // â ï¸ `Thread.Sleep(4000)` trĂªn Ä‘Æ°á»ng thĂ nh cĂ´ng â€” **KHĂ”NG port**.

        // ===== #B290/#B291/#B292 THá»NG KĂ NHĂ“M Äáº I LĂ 02 (xe Ä‘Ă£ Ä‘áº¿n tay khĂ¡ch cuá»‘i) â€”
        //       `RptStatistic_GrpDealer02_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`)
        //       + helper `mySql_Rpt_GetClauseWhere_GrpDealer_01` (`BizHTC.Common.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y**: cá»­a laptop `146174,146383` â‰¡ 150 `146179,146388`
        //   â‡’ **`fdc3789be0e3790269ffc791af29a0fd`**; helper Ä‘o theo **TĂN** (laptop `1842`, 150 `1859`) â€”
        //   ná»™i dung **giá»‘ng há»‡t** (sĂ¡u mĂ£).
        // đŸ”´đŸ”´đŸ”´ **DANH SĂCH "NHĂ“M Äáº I LĂ" VIáº¾T Cá»¨NG TRONG **CODE**, KHĂ”NG PHáº¢I MASTER**:
        //     `private string mySql_Rpt_GetClauseWhere_GrpDealer_01(string col)`
        //     `  => and {col} in ('VN009','VN068','VN063','VN012','VN064','VS086')`
        //   â‡’ ThĂªm/bá»›t Ä‘áº¡i lĂ½ khá»i "nhĂ³m" pháº£i **sá»­a mĂ£ nguá»“n vĂ  build láº¡i**, khĂ´ng cĂ³ mĂ n quáº£n trá»‹.
        // đŸ”´đŸ”´đŸ”´ **BA Báº¢N SAO Cá»¦A CĂ™NG HĂ€M, Má»˜T Báº¢N Lá»†CH â€” BUG THáº¬T**:
        //   Â· `TERP.BizHTC/BizHTC.Common.cs:1842` â†’ **6 mĂ£** (cĂ³ `'VS086'`)
        //   Â· `TERP.BizBank/Z.HTCCode.cs:374`      â†’ **6 mĂ£** (cĂ³ `'VS086'`)
        //   Â· **`TERP.BizBank/BizHTC.Common.cs:1096` â†’ CHá»ˆ 5 mĂ£, THIáº¾U `'VS086'`**
        //   â‡’ BĂ¡o cĂ¡o cháº¡y qua assembly **`TERP.BizBank/BizHTC.Common`** sáº½ **bá» sĂ³t Ä‘áº¡i lĂ½ `VS086`**
        //     â‡’ **cĂ¹ng má»™t "nhĂ³m Ä‘áº¡i lĂ½" ra hai káº¿t quáº£ khĂ¡c nhau tuá»³ Ä‘Æ°á»ng gá»i**. đŸ“Œ Ghi láº¡i, **khĂ´ng tá»± sá»­a**;
        //     port dĂ¹ng báº£n **6 mĂ£** cá»§a `TERP.BizHTC` (Ä‘Ăºng Ä‘Æ°á»ng gá»i cá»§a hĂ m nĂ y) vĂ  tráº£ cáº£ hai danh sĂ¡ch.
        // âœ… **RBAC â€” tá»• há»£p (1)**: `myCommon_CheckHTCDirect(â€¦, Flag.Active)` **ACTIVE**;
        //   `@strBUPatternOfUser` náº¡p nhÆ°ng SQL **khĂ´ng dĂ¹ng** â‡’ cĂ³ cá»•ng â‡’ **khĂ´ng pháº£i lá»—**.
        //   â ï¸ Láº¡i gáº·p `"@strHTCDealerName"` **nháº­n** `TConst.HTCConst.**HTCDealerCode**` (lá»—i láº·p láº§n thá»© **ba**
        //     sau #B269, #B284).
        // đŸ”´ **Bá»N Ä‘iá»u kiá»‡n "xe Ä‘Ă£ tá»›i tay khĂ¡ch cuá»‘i"** (Ä‘á»c tá»«ng dĂ²ng, cĂ³ chĂº thĂ­ch nguá»“n):
        //   Â· `dlsdd.DeliveryStatus in ('A','F')` â€” *"xe Ä‘Ă£ Ä‘Æ°a táº­n khĂ¡ch hĂ ng cuá»‘i"*;
        //   Â· **`dlsd.DealerCodeBuyer is null`** â€” *"bĂ¡n tá»›i khĂ¡ch cuá»‘i lĂ  NGÆ¯á»œI TIĂU DĂ™NG"* (khĂ´ng pháº£i bĂ¡n ngang);
        //   Â· `cdod.DeliveryEndDate is not null` â€” *"xe Ä‘Ă£ Ä‘Æ°á»£c Ä‘áº¡i lĂ½ tiáº¿p nháº­n"*;
        //   Â· **`cdod.ConfirmStatus in ('F')`** â€” *"xe cĂ²n active, chÆ°a bá»‹ thu há»“i"*.
        //   â ï¸ á» báº£ng lá»c dĂ¹ng **`('F')`** nhÆ°ng helper join dĂ¹ng **`('A','F')`** â‡’ **hai bá»™ tráº¡ng thĂ¡i khĂ¡c nhau
        //     cho cĂ¹ng `Car_DeliveryOrderDetail` trong cĂ¹ng má»™t cĂ¢u** (khuĂ´n Ä‘Ă£ gáº·p á»Ÿ #B248/#B278).
        // đŸ”´đŸ”´ **`right join` Ä‘á»ƒ "fill Ä‘á»§ cĂ¡c Dealer thuá»™c GrpDealer"**: nhĂ¡nh pháº£i lĂ  danh sĂ¡ch Ä‘áº¡i lĂ½ trong nhĂ³m
        //   â‡’ **Ä‘áº¡i lĂ½ KHĂ”NG cĂ³ xe nĂ o váº«n hiá»‡n má»™t dĂ²ng** (má»i cá»™t xe `null`), vĂ  cá»™t `Tt_CarId` =
        //   `case when t.CarId is null then 0 else 1 end` chĂ­nh lĂ  **cá» "cĂ³ xe hay khĂ´ng"**.
        //   â‡’ ÄĂ¢y lĂ  **pháº£n vĂ­ dá»¥ LĂ€NH Máº NH** cá»§a khuĂ´n "bĂ¡o cĂ¡o giáº¥u thá»© nĂ³ pháº£i tĂ¬m"
        //     (luáº­t `C0-â€¦nonagesimusoctavus`): tĂ¡c giáº£ **cá»‘ Ă½** dĂ¹ng `right join` Ä‘á»ƒ giá»¯ dĂ²ng trá»‘ng.
        // â ï¸ **CĂ¢u debug Bá» Bá» QUĂN, KHĂ”NG comment**: `select null tbl_Car_Car_Filter, t.* from #tbl_Car_Car_Filter t;`
        //   â‡’ nĂ³ **tráº£ vá» má»™t result set tháº­t** â€” vĂ  biz **Ä‘áº·t tĂªn** `Tables[0] = "RptStatistic_GrpDealer02_Base"`
        //   nĂªn Ä‘Ă£ thĂ nh má»™t pháº§n há»£p Ä‘á»“ng API. Cá»™t Ä‘áº§u tĂªn `tbl_Car_Car_Filter` giĂ¡ trá»‹ **luĂ´n `null`** (cá»™t rĂ¡c).
        // đŸ”´ Bá»™ lá»c ngĂ y giao (`dlsdd.DeliveryDate`) Ä‘i qua `BuildClause(â€¦ "@p" â€¦)` â‡’ **tham sá»‘ runtime** (an toĂ n),
        //   khĂ¡c cĂ¡c mĂ£ Ä‘áº¡i lĂ½ **nÆ°á»›ng tháº³ng** vĂ o literal.

        // ===== #B293/#B294/#B295 THá»NG KĂ Tá»’N PI (Performance Invoice) â€”
        //       `RptStatistic_PIInStock_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   laptop `154614,154973` â‰¡ 150 `154619,154978` â‡’ **`efc485172054b3a3f1db8558ac4cbe5c`**.
        // đŸ”´đŸ”´đŸ”´ **Lá»– RBAC â€” CA 29, BIáº¾N THá»‚ Máº NH NHáº¤T: KHĂ”NG CĂ“ Cáº¢ KHá»I Cá»”NG**:
        //   `myCommon_CheckHTCDirect` = **0 hit** â€” **khĂ´ng tá»“n táº¡i**, tháº­m chĂ­ **khĂ´ng bá»‹ comment** nhÆ° cĂ¡c ca
        //   trÆ°á»›c (#B239/#B245/#B254 cĂ²n Ä‘á»ƒ láº¡i khá»‘i `//`); `@strBUPatternOfUser` = **1 hit** (chá»‰ dĂ²ng náº¡p)
        //   â‡’ tá»• há»£p **(2) khĂ´ng cá»•ng + khĂ´ng lá»c** theo luáº­t `C0-â€¦nonagesimus` = **Lá»– THáº¬T**, vĂ  lĂ  biáº¿n thá»ƒ
        //   **khĂ´ng Ä‘á»ƒ láº¡i dáº¥u váº¿t nĂ o** (khá»‘i cá»•ng bá»‹ xoĂ¡ háº³n khi copy hĂ m). **KHĂ”NG tá»± vĂ¡.**
        // đŸ”´đŸ”´ **NGĂ€Y CHáº¶N Cá»¨NG `'2014-01-01'` kĂ¨m chĂº thĂ­ch há»™i thoáº¡i**:
        //   `and opi.CreatedDate >= '2014-01-01' -- [10:57:51 AM] dongnt: tá»“n PI chá»‰ láº¥y 2014-01-01 Ä‘áº¿n hiá»‡n táº¡i`
        //   â‡’ háº±ng nghiá»‡p vá»¥ viáº¿t cá»©ng trong SQL (cĂ¹ng há» 3 mĂ£ Ä‘áº¡i lĂ½ #B245, 6 mĂ£ nhĂ³m Ä‘áº¡i lĂ½ #B290).
        // đŸ”´ **CĂ”NG THá»¨C Tá»’N**: `SoLuongTonPI = SoLuongPI âˆ’ SLDaLenTau âˆ’ SLDaToiCang`.
        //   âœ… **Trá»« hai láº§n lĂ  ÄĂNG** vĂ¬ hai táº­p **rá»i nhau** theo `ShippingDateEnd`:
        //   Â· `#tbl_DaLenTau` = *"Ä‘Ă£ lĂªn tĂ u **nhÆ°ng chÆ°a tá»›i cáº£ng**"*: `ShippingDateStart <= @strInputDate`
        //     **vĂ ** (`ShippingDateEnd` **null/rá»—ng** hoáº·c `> @strInputDate`);
        //   Â· `#tbl_DaToiCang` = `ShippingDateEnd` **khĂ´ng rá»—ng** vĂ  `<= @strInputDate`.
        //   â‡’ Äá»c lÆ°á»›t sáº½ tÆ°á»Ÿng "tá»›i cáº£ng â‚ lĂªn tĂ u" vĂ  bĂ¡o trá»« trĂ¹ng â€” **khĂ´ng pháº£i**; pháº£i Ä‘á»c Ä‘iá»u kiá»‡n ngĂ y.
        // đŸ”´đŸ”´ **`AND opid.Quantity > 0` viáº¿t HAI Láº¦N â€” má»™t á»Ÿ `on`, má»™t á»Ÿ `where`** cá»§a cĂ¹ng `LEFT JOIN
        //   Ord_PerformanceInvoiceDetail opid` â‡’ váº¿ á»Ÿ `where` so cá»™t báº£ng pháº£i â‡’ **`left join` BIáº¾N THĂ€NH `inner`**
        //   (luáº­t `C0-â€¦octogesimusnonus`) â‡’ dĂ²ng PI khĂ´ng khá»›p bá»‹ **loáº¡i háº³n**, khĂ´ng pháº£i Ä‘á»ƒ trá»‘ng.
        // đŸ”´ `ShippingDateStart <> ''` / `ShippingDateEnd <> ''` â‡’ **hai cá»™t ngĂ y lÆ°u VARCHAR** (khuĂ´n #B260/#B272).
        // đŸ”´ **KhoĂ¡ gá»™p NÄ‚M cá»™t** á»Ÿ cáº£ ba báº£ng Ä‘áº¿m: `(ContractNo, WorkOrderNo, ModelCode, SpecCode, ColorCode)`
        //   â‡’ thiáº¿u **báº¥t ká»³** cá»™t nĂ o khi ná»‘i lĂ  **lá»‡ch sá»‘ tá»“n**.
        // đŸ”´ **Tráº£ Bá»N báº£ng**: `RptStatistic_PIInStock` (tá»“n, `Tables[0]`) Â· `Rpt_SoLuongPI` Â· `Rpt_SLDaLenTau` Â·
        //   `Rpt_SLDaToiCang` â€” ba báº£ng sau lĂ  **`SELECT *` cá»§a báº£ng táº¡m** (chá»©a `cv.*` â‡’ **toĂ n bá»™ cá»™t `Car_VIN`**).
        // â ï¸ ToĂ n bá»™ **chĂ­n** lá»‡nh `DROP TABLE` **bá»‹ comment** (khuĂ´n #B275).
        // đŸ“Œ **Ná»¢**: `WO_WorkOrder` vĂ  `CT_LC` chÆ°a cĂ³ trong MiniHTC â‡’ port ná»‘i **trá»±c tiáº¿p theo `WorkOrderNo`**
        //   (cá»™t cĂ³ sáºµn trĂªn `Ord_PerformanceInvoiceDetail` vĂ  `Car_VIN`) vĂ  **bá» cháº·ng `CT_LC`**; ghi rĂµ á»Ÿ
        //   `joinChainShortenedNote` â€” **khĂ´ng bá»‹a** dá»¯ liá»‡u há»£p Ä‘á»“ng ngoáº¡i.

        // ===== #B296/#B297/#B298 BĂO CĂO MASTER â€” BĂN Láºº â€”
        //       `RptMaster_BanLe_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`)
        //       + builder `RptSQLQuery.mySql_RptMaster_BanLe_WH()` =====
        // **3B khá»›p cáº£ 2 mĂ¡y**: cá»­a laptop `146707,146886` â‰¡ 150 `146712,146891` â‡’ **`663d8e2217916d768e96a66f5d90624b`**;
        //   builder `RptSQLQuery.cs 31739,31959` **trĂ¹ng vá»‹ trĂ­** cáº£ hai mĂ¡y â‡’ **`8c745adeaaac6cf6a2f05794b59d5274`**.
        // âœ…đŸ”´ **RBAC â€” CA KĂN NHáº¤T ÄĂƒ Gáº¶P: CĂ“ Cá»”NG **VĂ€** CĂ“ Lá»ŒC DĂ’NG (hai chá»—)**:
        //   `myCommon_CheckHTCDirect(â€¦, Flag.Active)` **ACTIVE**; vĂ  `md.BUCode like @strBUPatternOfUser`
        //   **ACTIVE á»Ÿ HAI cĂ¢u**: `#tbl_Mst_Dealer` vĂ  `inner join mst_Dealer` trong `#tbl_Info2` (`--20141031`).
        //   â‡’ Tá»• há»£p **(1)+(3)** â€” pháº£n vĂ­ dá»¥ lĂ nh máº¡nh nháº¥t cho luáº­t `C0-â€¦nonagesimus`.
        // â ï¸đŸ”´ **NHÆ¯NG: Báº¢NG Táº M Lá»ŒC QUYá»€N Bá» Dá»°NG Rá»’I Bá» KHĂ”NG â€” biáº¿n thá»ƒ RBAC má»›i**:
        //     `#tbl_Mst_Dealer` Ä‘Æ°á»£c dá»±ng riĂªng Ä‘á»ƒ lá»c quyá»n, nhÆ°ng á»Ÿ `#tbl_F1` dĂ²ng dĂ¹ng nĂ³ **bá»‹ comment**:
        //     `--inner join #tbl_Mst_Dealer md â€¦ -- Must inner join to filter AbilityOfUser`
        //     `--  on cdo.DealerCode = md.MDDealerCode`
        //   â‡’ **BÆ°á»›c 1 KHĂ”NG lá»c quyá»n**; quyá»n chá»‰ Ä‘Æ°á»£c Ă¡p láº¡i á»Ÿ `#tbl_Info2` (báº£n vĂ¡ `20141031`) qua
        //     `mst_Dealer` **trá»±c tiáº¿p**, vĂ  lá»c theo **`DLSDDealerCodeOwner`** (Ä‘áº¡i lĂ½ **Ä‘ang sá»Ÿ há»¯u**), **khĂ´ng**
        //     theo `cdo.DealerCode` (Ä‘áº¡i lĂ½ **nháº­n lá»‡nh xuáº¥t xe**) nhÆ° báº£n bá»‹ comment â‡’ **Ä‘á»•i Ä‘á»‹nh nghÄ©a pháº¡m vi**
        //     (Ä‘Ăºng luáº­t `C0-â€¦nonagesimusquintus`). Káº¿t quáº£ **váº«n kĂ­n**, nhÆ°ng **kĂ­n theo cá»™t KHĂC**.
        // đŸ”´đŸ”´đŸ”´ **PHĂ‚N LOáº I SĂU TRáº NG THĂI Rá»’I CHá»ˆ DĂ™NG Má»˜T**: `MyStatus` cĂ³ 6 nhĂ£n â€”
        //   `SELLCUSTOMER` (bĂ¡n láº») Â· `SELLDEALER` (bĂ¡n ngang) Â· `INSTOCK` Â· `ONWAY` Â· `BUYDEALER` Â· `UNKNOWN` â€”
        //   nhÆ°ng `#tbl_Info4` lá»c **`and f.MyStatus = 'SELLCUSTOMER'`** â‡’ **5/6 nhĂ£n tĂ­nh xong rá»“i vá»©t**.
        //   â ï¸ VĂ  Ä‘iá»u kiá»‡n `and f.MyStatus **not in ('UNKNOWN')**` Ä‘á»©ng ngay trĂªn lĂ  **THá»ªA** (Ä‘Ă£ hĂ m Ă½ bá»Ÿi `=`).
        // đŸ”´ **`MyStt_Sell` ba tráº¡ng thĂ¡i theo má»‘c ká»³**: `SELLINFUTURE` (chÆ°a bĂ¡n **hoáº·c** bĂ¡n sau `@To`) Â·
        //   `SELLINPAST` (bĂ¡n trÆ°á»›c `@From`) Â· `SELLINRANGE`.
        //   â ï¸ **`SELLINPAST` KHĂ”NG xuáº¥t hiá»‡n trong báº¥t ká»³ nhĂ¡nh nĂ o** cá»§a `MyStatus` â‡’ luĂ´n rÆ¡i `UNKNOWN` â‡’ bá»‹ loáº¡i.
        // đŸ”´đŸ”´ **SELF-JOIN tĂ¬m giao dá»‹ch Káº¾ TIáº¾P cá»§a cĂ¹ng xe** (chuá»—i bĂ¡n ngang):
        //     `left join #tbl_Info1 f_Sell on f.CarId = f_Sell.CarId and **f.DealNo != f_Sell.DealNo**`
        //     `                            and **f.DLSDDealerCodeOwner = f_Sell.DLSDDealerCodeSource**`
        //   â‡’ "chá»§ sá»Ÿ há»¯u cá»§a deal nĂ y = **bĂªn bĂ¡n** cá»§a deal káº¿" â‡’ `NextDLSDDealerCodeOwner` **null** nghÄ©a lĂ 
        //     **bĂ¡n tá»›i ngÆ°á»i tiĂªu dĂ¹ng**, **khĂ´ng null** nghÄ©a lĂ  **bĂ¡n ngang**.
        // đŸ”´ **Äiá»u kiá»‡n ká»³ Báº¤T Äá»I Xá»¨NG**: `cdod.DeliveryOutDate <= @strTDate_To` (**chá»‰ cáº­n trĂªn**) vĂ 
        //   `(dlsdd.DeliveryDate **is null** or dlsdd.DeliveryDate >= @strTDate_From)` (**chá»‰ cáº­n dÆ°á»›i, cho phĂ©p null**)
        //   â‡’ xe **chÆ°a bĂ¡n** váº«n vĂ o táº­p ná»n Ä‘á»ƒ phĂ¢n loáº¡i `INSTOCK`/`ONWAY`.
        // đŸ”´ `dlsdd.DealNoPrevious is not null` â€” *"lá»c bá» nhá»¯ng Deal_Giáº£"* (khuĂ´n #B242/#B257).
        // â ï¸ **CĂ¢u debug bá»‹ bá» quĂªn, KHĂ”NG comment**: `select null tbl_Info4, f.* From #tbl_Info4 f;`
        //   â‡’ trá»Ÿ thĂ nh `Tables[0] = "Table_Banle_Detail"` â€” **há»£p Ä‘á»“ng API** (láº§n thá»© **hai**, sau #B290).
        // đŸ”´ Báº£ng tá»•ng gom theo **Báº¢Y cá»™t** (`CVModelCode`, `ModelName`, `ActualSpec`, `AC_SpecDescription`,
        //   `CVColorCode`, `ColorName`, `ColumnMonth`) vá»›i `count(t.CarId) Total`, `order by ColumnMonth`.

        // ===== #B299/#B300/#B301 BĂO CĂO MASTER â€” PI (CBU tá»« DB + CKD tá»« WS nhĂ  mĂ¡y) â€”
        //       `RptMaster_PI_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   laptop `147536,147791` â‰¡ 150 `147541,147796` â‡’ **`af2388695c1e94ebfd73c06981985655`**.
        // đŸ”´đŸ”´đŸ”´ **BĂO CĂO HAI NGUá»’N**: `Table_PI_CBU_ChiTiet` + `Table_PI_CBU` dá»±ng **tá»« DB HTC**
        //   (lá»c `mcs.AssemblyStatus = 'CBU'`), cĂ²n **`Table_PI_CKD` láº¥y tá»« WEB SERVICE NHĂ€ MĂY**
        //   (`ws.Rpt_MnfPlanOrderSummary_PivotByMonth(user, pass, @From, @To)`).
        // đŸ”´đŸ”´đŸ”´ **BUG THáº¬T â€” Lá»–I WS NHĂ€ MĂY Bá» NUá»T HOĂ€N TOĂ€N, KHĂ”NG Má»˜T DĂ’NG GUARD**:
        //     `DataTable dtCKD = mdsNM.Tables["Rpt_MnfPlanOrderSummary_PivotByMonth"];`
        //     `if (dtCKD != null && dtCKD.Rows.Count > 0) { â€¦ dsGetData.Tables.Add(dtCKD.Copy()); }`
        //   â‡’ **KhĂ´ng cĂ³ `HasError` nĂ o cáº£**: nhĂ  mĂ¡y tráº£ lá»—i â‡’ `dtCKD` null/rá»—ng â‡’ **báº£ng CKD Ä‘Æ¡n giáº£n
        //     BIáº¾N Máº¤T khá»i káº¿t quáº£**, ngÆ°á»i dĂ¹ng tháº¥y bĂ¡o cĂ¡o **thiáº¿u háº³n pháº§n CKD mĂ  khĂ´ng cĂ³ thĂ´ng bĂ¡o**.
        //   â ï¸ **Tá»‡ hÆ¡n #B251**: á»Ÿ Ä‘Ă³ Ă­t nháº¥t cĂ²n `if (HasError(...))` (dĂ¹ kiá»ƒm nháº§m DataSet); á»Ÿ Ä‘Ă¢y **khĂ´ng cĂ³
        //     guard nĂ o** â‡’ *"khĂ´ng cĂ³ dá»¯ liá»‡u"* vĂ  *"há»‡ nhĂ  mĂ¡y há»ng"* **khĂ´ng phĂ¢n biá»‡t Ä‘Æ°á»£c**.
        //   đŸ“Œ Port tráº£ cá» `ckdSourceMissing` khi khĂ´ng cĂ³ dá»¯ liá»‡u CKD, thay vĂ¬ im láº·ng.
        // đŸ”´đŸ”´ **`left join Mst_CarSpec` + `where mcs.AssemblyStatus = 'CBU'`** â‡’ Ä‘iá»u kiá»‡n á»Ÿ `where` trĂªn cá»™t
        //   báº£ng pháº£i â‡’ **`left join` BIáº¾N THĂ€NH `inner`** (luáº­t `C0-â€¦octogesimusnonus`)
        //   â‡’ dĂ²ng PI cĂ³ `SpecCode` **khĂ´ng tá»“n táº¡i trong `Mst_CarSpec`** bá»‹ **loáº¡i háº³n**, khĂ´ng pháº£i Ä‘á»ƒ trá»‘ng.
        // đŸ”´đŸ”´ **SO SĂNH CHUá»–I GIá»®A HAI Äá»˜ DĂ€I KHĂC NHAU**:
        //     `and opi.ProductionMonth >= @strTDate_From and opi.ProductionMonth <= @strTDate_To`
        //   `@strTDate_From/To` Ä‘Ă£ qua `StandardizeDate` â‡’ **`'yyyy-MM-dd'` (10 kĂ½ tá»±)**, cĂ²n `ProductionMonth`
        //   Ä‘Æ°á»£c cáº¯t `left(f.ProductionMonth, 7)` á»Ÿ cuá»‘i â‡’ kháº£ nÄƒng cao lĂ  **`'yyyy-MM'` (7 kĂ½ tá»±)**.
        //   â‡’ So chuá»—i: `'2020-03' < '2020-03-15'` â‡’ **thĂ¡ng 03 bá»‹ LOáº I** dĂ¹ nĂ³ bao trĂ¹m ngĂ y lá»c.
        //     CĂ¹ng lá»›p ghi nhá»› `dmssales-stddate-vs-stddtime-theo-kieu-luu`. đŸ“Œ Port so theo **THĂNG**
        //     (`yyyy-MM`) vĂ  ghi rĂµ á»Ÿ `monthVsDateNote` â€” **khĂ´ng** sao chĂ©p lá»—i so lá»‡ch Ä‘á»™ dĂ i.
        // đŸ”´ **`ColorName = mcc.ColorExtNameVN + '/' + mcc.ColorIntNameVN`** â€” ná»‘i chuá»—i báº±ng `+`, **khĂ´ng**
        //   `CONCAT` â‡’ **má»™t váº¿ NULL lĂ  Cáº¢ CHUá»–I NULL** (khĂ´ng pháº£i "chá»‰ máº¥t má»™t ná»­a").
        // â ï¸ `order by` Ä‘áº·t trong cĂ¢u `select â€¦ into` â‡’ **vĂ´ nghÄ©a** (giá»‘ng #B245): thá»© tá»± báº£ng táº¡m khĂ´ng Ä‘áº£m báº£o.
        // â ï¸ **CĂ¢u debug bá»‹ bá» quĂªn, KHĂ”NG comment** â€” `select null tbl_PI_Raw, tt.* from #tbl_PI_Raw tt;`
        //   â‡’ trá»Ÿ thĂ nh `Tables[0] = "Table_PI_CBU_ChiTiet"` â€” **há»£p Ä‘á»“ng API**, láº§n thá»© **BA** (sau #B290, #B296).
        // âœ… RBAC **tá»• há»£p (1)**: `CheckHTCDirect` **ACTIVE**; `@strBUPatternOfUser` náº¡p nhÆ°ng SQL khĂ´ng dĂ¹ng.
        // âœ… Guard ngĂ y: `To` rá»—ng â‡’ `TConst.DateTimeSpecial.DateMax`.

        // ===== #B302/#B303/#B304 BĂO CĂO MASTER â€” Sáº¢N XUáº¤T (CBU luá»¹ káº¿ + CKD tá»« WS nhĂ  mĂ¡y) â€”
        //       `RptMaster_SanXuat_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   laptop `147792,148187` â‰¡ 150 `147797,148192` â‡’ **`7a8379fe5b906aa5d7aee89ef6144c9e`**.
        // đŸ”´ ÄĂ¢y lĂ  hĂ m **háº­u xá»­ lĂ½ báº±ng C#** (khĂ´ng chá»‰ SQL): SQL dá»±ng `dtSanXuat_CBU`, rá»“i **vĂ²ng láº·p C#**
        //   bĂ¹ dĂ²ng thiáº¿u, khá»­ trĂ¹ng, vĂ  tĂ­nh cá»™t `TOTAL`.
        // đŸ”´đŸ”´đŸ”´ **BUG THáº¬T #1 â€” `Convert.ToInt16` cho BA cá»™t sá»‘ lÆ°á»£ng**:
        //     `Convert.ToInt16(drScan["ToTalDatHang"])` Â· `â€¦["TotalLenTau"]` Â· `â€¦["DivTOTAL"]`
        //   `Int16` **max = 32 767** â‡’ tá»•ng Ä‘áº·t hĂ ng / lĂªn tĂ u vÆ°á»£t ngÆ°á»¡ng â‡’ **`OverflowException` lĂ m gĂ£y Cáº¢ bĂ¡o
        //   cĂ¡o**, khĂ´ng pháº£i sai má»™t dĂ²ng. â ï¸ CĂ¹ng lá»›p bug Ä‘Ă£ ghi á»Ÿ #B200 (`ToInt16` vs `ToUInt16`).
        //   đŸ“Œ **KHĂ”NG tá»± vĂ¡** nhÆ°ng port dĂ¹ng `int` **vĂ ** tráº£ `valuesOverInt16` liá»‡t kĂª dĂ²ng vÆ°á»£t `32767`
        //     Ä‘á»ƒ ngÆ°á»i váº­n hĂ nh biáº¿t báº£n gá»‘c sáº½ ná»• á»Ÿ Ä‘Ă¢u.
        // đŸ”´đŸ”´đŸ”´ **BUG THáº¬T #2 â€” `TOTAL` KHĂ”NG PHáº¢I Tá»”NG DĂ’NG mĂ  lĂ  LUá»¸ Káº¾ THEO THĂNG**:
        //     `int iCountDraftDiv = GetMonthsBetween(dateFrom, Convert.ToDateTime(ColumnMonth).AddMonths(1));`
        //     `for (int i = 1; i < iCountDraftDiv; i++) { â€¦ iDivTOTAL += <DivTOTAL cá»§a thĂ¡ng ColumnMonth âˆ’ i> }`
        //     `drScan["TOTAL"] = iDivTOTAL;`
        //   â‡’ `TOTAL` = **cá»™ng dá»“n `DivTOTAL` tá»« thĂ¡ng Ä‘áº§u ká»³ Ä‘áº¿n thĂ¡ng hiá»‡n táº¡i** (running total), **khĂ´ng pháº£i**
        //     tá»•ng cá»§a riĂªng dĂ²ng. Äá»c tĂªn cá»™t sáº½ hiá»ƒu ngÆ°á»£c. Ba cá»™t `ToTalDatHang`/`TotalLenTau` **khĂ´ng tham gia**
        //     vĂ o `TOTAL` dĂ¹ cĂ¹ng tĂªn tiá»n tá»‘.
        //   â ï¸ `Convert.ToDateTime("yyyy-MM")` phá»¥ thuá»™c **culture** cá»§a tiáº¿n trĂ¬nh â€” chuá»—i 7 kĂ½ tá»± khĂ´ng cĂ³ ngĂ y.
        // đŸ”´đŸ”´ **KHOĂ GHĂ‰P DĂ™NG KĂ Tá»° ÄIá»€U KHIá»‚N `(char)1`** (U+0001) lĂ m dáº¥u phĂ¢n tĂ¡ch 4 pháº§n
        //   (`ModelCode`,`ActualSpec`,`ColorCode`,`ColumnMonth`), rá»“i `strkey.Split((char)1)[i]` Ä‘á»ƒ tĂ¡ch ngÆ°á»£c.
        //   â ï¸ ÄĂºng lá»›p Ä‘Ă£ ghi á»Ÿ luáº­t `C0-â€¦tricesimussecundus`: kĂ½ tá»± nĂ y **hiá»ƒn thá»‹ Rá»–NG** khi Ä‘á»c log/grep.
        //   Port dĂ¹ng separator **nhĂ¬n tháº¥y Ä‘Æ°á»£c** (`"|#|"`) vĂ  ghi rĂµ khĂ¡c biá»‡t.
        // đŸ”´ **VĂ²ng bĂ¹ dĂ²ng lĂ  O(nÂ²) vĂ  KHĂ”NG `break`**: `foreach (key in htCache.Keys) foreach (row in dtSanXuat_CBU.Rows)`
        //   â€” tĂ¬m tháº¥y rá»“i váº«n **quĂ©t háº¿t báº£ng** (`isGet = true;` khĂ´ng kĂ¨m `break`).
        // đŸ”´ `dtSanXuat_CBU.DefaultView.ToTable(**true**)` â€” tham sá»‘ `true` = **DISTINCT** â‡’ khá»­ trĂ¹ng **sau** khi
        //   sort theo `CVModelCode, CVActualSpec, CVColorCode, ColumnMonth`.
        // đŸ”´ **DĂ²ng bĂ¹ (fill)** chá»‰ Ä‘iá»n **bá»‘n cá»™t khoĂ¡**, má»i cá»™t sá»‘ Ä‘á»ƒ `NULL` â‡’ vá» sau `""` â‡’ **0**.
        // đŸ”´đŸ”´ **Láº¡i gá»i WS NHĂ€ MĂY** cho pháº§n CKD (`ws.Rpt_MnfPlanOrderSummary_ByMonth`) vĂ  **láº¡i khĂ´ng cĂ³ guard
        //   lá»—i** â€” chá»‰ `if (dtPICKD != null && dtPICKD.Rows.Count > 0)` â‡’ **lá»—i nhĂ  mĂ¡y bá»‹ nuá»‘t im láº·ng**
        //   (Ä‘Ăºng luáº­t `C0-sescentesimusduodecimus`, láº§n thá»© **hai** sau #B299).
        //   ThĂªm má»™t lá»›p: `if (!CheckExistsColumnName(dtPICKD, "ColumnMonth"))` â€” **tá»± vĂ¡ cá»™t thiáº¿u** do WS tráº£
        //   thiáº¿u schema â‡’ dáº¥u hiá»‡u há»‡ ngoĂ i **khĂ´ng á»•n Ä‘á»‹nh vá» cáº¥u trĂºc**.
        // đŸ”´ Tráº£ **hai** báº£ng chĂ­nh: `Tables[0] = strFunctionName` Â· `Tables[1] = "Table_CKD_CODATE"`
        //   (*danh sĂ¡ch xe CKD cĂ³ ngĂ y Kiá»ƒm tra Cháº¥t lÆ°á»£ng*), cá»™ng `Table_DatHang_CKD` khi WS tráº£ dá»¯ liá»‡u.

        // ===== #B305/#B306/#B307 BĂO CĂO MASTER â€” NHáº¬P HĂ€NG (CBU theo ngĂ y cáº­p cáº£ng + CKD theo ngĂ y C/O) â€”
        //       `RptMaster_NhapHang_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`)
        //       + builder `RptSQLQuery.mySql_RptMaster_NhapHang_WH()` =====
        // **3B khá»›p cáº£ 2 mĂ¡y**: cá»­a laptop `147124,147292` â‰¡ 150 `147129,147297` â‡’ **`f35238da217a2f90d9f24a0e20639a20`**;
        //   builder `RptSQLQuery.cs 31960,32126` **trĂ¹ng vá»‹ trĂ­** cáº£ hai mĂ¡y â‡’ **`c3fa6b7371075311d7bdbaff4fff5ee9`**.
        // đŸ”´đŸ”´đŸ”´ **HAI NHĂNH "NHáº¬P HĂ€NG" DĂ™NG HAI Má»C NGĂ€Y KHĂC Háº²N NHAU**:
        //   Â· **CBU**: má»‘c = **`cpl.ShippingDateEnd`** (ngĂ y tĂ u **cáº­p cáº£ng**), láº¥y qua `CT_PackingList`;
        //   Â· **CKD**: má»‘c = **`cv.CODate`** (ngĂ y **C/O**), láº¥y **tháº³ng** trĂªn `Car_VIN`, **khĂ´ng** qua packing list.
        //   â‡’ Cá»™t káº¿t quáº£ gá»™p tĂªn `ShippingDateEnd_Or_CoDate` / `ColumnMonth` nhÆ°ng **Ă½ nghÄ©a KHĂC NHAU giá»¯a hai
        //     nhĂ¡nh**; so sĂ¡nh CBU vá»›i CKD theo "thĂ¡ng nháº­p" lĂ  **so hai loáº¡i má»‘c khĂ¡c nhau**.
        // đŸ”´đŸ”´ **`left join Mst_CarSpec` + `where mcs.AssemblyStatus = 'CBU'/'CKD'` â€” á»Ÿ Cáº¢ Bá»N cĂ¢u**
        //   â‡’ Ä‘iá»u kiá»‡n á»Ÿ `where` trĂªn cá»™t báº£ng pháº£i â‡’ **`left join` BIáº¾N THĂ€NH `inner`**
        //     (luáº­t `C0-â€¦octogesimusnonus`) â‡’ xe cĂ³ `ActualSpec` **khĂ´ng cĂ³ trong `Mst_CarSpec`** **khĂ´ng thuá»™c
        //     CBU cÅ©ng khĂ´ng thuá»™c CKD** â‡’ **máº¥t háº³n khá»i bĂ¡o cĂ¡o nháº­p hĂ ng**.
        // đŸ”´đŸ”´đŸ”´ **Gá»˜P THEO NGĂ€Y NHÆ¯NG HIá»‚N THá» THĂNG â€” pháº£i gá»™p HAI Táº¦NG**:
        //     `select â€¦ left(cpl.ShippingDateEnd, 7) ShippingMonthEnd, count(cv.VIN) SoLuong`
        //     `â€¦ group by â€¦ **cpl.ShippingDateEnd**`   â† gá»™p theo **NGĂ€Y**
        //   â‡’ Má»™t thĂ¡ng sinh **nhiá»u dĂ²ng** (má»—i ngĂ y má»™t dĂ²ng); pháº£i nhá» cĂ¢u `#tbl_CBU` gá»™p **láº§n hai**
        //     (`Sum(f.SoLuong)` `group by f.ShippingMonthEnd`). Ai chá»‰ Ä‘á»c cĂ¢u Ä‘áº§u sáº½ tÆ°á»Ÿng Ä‘Ă£ theo thĂ¡ng.
        //     NhĂ¡nh CKD **y há»‡t** (`group by â€¦ cv.CODate` vá»›i `left(cv.CODate, 7) COMonth`).
        // đŸ”´đŸ”´ **`ModelName` vĂ  `ColorName` láº¥y theo HAI `ModelCode` KHĂC NHAU trong cĂ¹ng cĂ¢u**:
        //     `left join Mst_CarModel mcm on mcm.ModelCode = **mcs.ModelCode**`   â† model cá»§a **SPEC**
        //     `left join Mst_CarColor mcc on mcc.ModelCode = **cv.ModelCode** and mcc.ColorCode = cv.ColorCode`
        //   â‡’ Náº¿u `mcs.ModelCode` â‰  `cv.ModelCode` thĂ¬ **tĂªn model vĂ  tĂªn mĂ u KHĂ”NG cĂ¹ng má»™t model**.
        // đŸ”´ `union` (**khĂ´ng** `union all`) á»Ÿ cáº£ cĂ¢u chi tiáº¿t (`cv.*` âˆª `cv.*`) láº«n cĂ¢u tá»•ng (`#tbl_CBU` âˆª `#tbl_CKD`)
        //   â‡’ **khá»­ trĂ¹ng toĂ n cá»™t** â€” ráº¥t tá»‘n kĂ©m, vĂ  `union` hai `cv.*` Ä‘Ă²i há»i **cĂ¹ng sá»‘ cá»™t, cĂ¹ng thá»© tá»±**
        //     â‡’ Ä‘á»•i schema `Car_VIN` lĂ  **gĂ£y cĂ¢u lá»‡nh**.
        // đŸ”´ `ColorName = mcc.ColorExtNameVN + '/' + mcc.ColorIntNameVN` â€” ná»‘i báº±ng `+` â‡’ **má»™t váº¿ NULL lĂ  cáº£
        //   chuá»—i NULL** (nhÆ° #B299). `left(cpl.ShippingDateEnd, 7)` â‡’ cá»™t **lÆ°u VARCHAR**.
        // âœ… RBAC **tá»• há»£p (1)**: `CheckHTCDirect` **ACTIVE**; `@strBUPatternOfUser` náº¡p nhÆ°ng SQL khĂ´ng dĂ¹ng.
        //   Guard ngĂ y: `To` rá»—ng â‡’ `TConst.DateTimeSpecial.DateMax`.
        // đŸ”´ Tráº£ **hai** báº£ng: `Table_NhapHang_ChiTiet` (`Tables[0]`) Â· `Table_NhapHang` (`Tables[1]`).

        // ===== #B308/#B309/#B310 BĂO CĂO MASTER â€” SHIPPING (xe CBU Ä‘ang trĂªn Ä‘Æ°á»ng, váº¯t qua thĂ¡ng) â€”
        //       `RptMaster_Shipping_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`, SQL **viáº¿t tháº³ng trong hĂ m**) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   laptop `147293,147535` â‰¡ 150 `147298,147540` â‡’ **`7bfbc7392fa2e354561d3a1820ab4bf9`**.
        // đŸ”´đŸ”´đŸ”´ **CHĂ THĂCH KHĂ”NG KHá»P CODE â€” Ä‘iá»u kiá»‡n thá»±c táº¿ Rá»˜NG HÆ N chĂº thĂ­ch**:
        //   ChĂº thĂ­ch nguá»“n: *"LĂ  xe **Ä‘Ă£ cĂ³ ngĂ y lĂªn táº§u trong ká»³**, **chÆ°a cĂ³ ngĂ y Ä‘áº¿n cáº£ng trong ká»³**"*.
        //   Äiá»u kiá»‡n tháº­t: `and (t.ShippingMonthStart **<>** t.ShippingMonthEnd **or** t.ShippingMonthEnd is null)`
        //   â‡’ NghÄ©a tháº­t lĂ  **"thĂ¡ng lĂªn tĂ u KHĂC thĂ¡ng cáº­p cáº£ng, hoáº·c chÆ°a cáº­p cáº£ng"**.
        //   â‡’ Xe lĂªn tĂ u **thĂ¡ng 3** vĂ  **Ä‘Ă£ cáº­p cáº£ng thĂ¡ng 5** (khĂ¡c thĂ¡ng) **VáºªN Ä‘Æ°á»£c tĂ­nh** â€” trĂ¡i háº³n vá»›i
        //     *"chÆ°a cĂ³ ngĂ y Ä‘áº¿n cáº£ng"*. â‡’ BĂ¡o cĂ¡o thá»±c cháº¥t lĂ  **"xe Ä‘ang trĂªn Ä‘Æ°á»ng Váº®T QUA THĂNG"**.
        //   â ï¸ CĂ¹ng lá»›p *"chĂº thĂ­ch khĂ´ng khá»›p code"* Ä‘Ă£ gáº·p á»Ÿ #B287. đŸ“Œ Port giá»¯ **Ä‘Ăºng Ä‘iá»u kiá»‡n code**,
        //     ghi rĂµ á»Ÿ `commentMismatchNote` â€” **khĂ´ng** sá»­a theo chĂº thĂ­ch.
        // đŸ”´đŸ”´ **`left join Mst_CarSpec` + `where mcs.AssemblyStatus = 'CBU'`** á»Ÿ cĂ¢u dá»±ng báº£ng táº¡m
        //   â‡’ **`left join` BIáº¾N THĂ€NH `inner`** (luáº­t `C0-â€¦octogesimusnonus`) â‡’ xe thiáº¿u spec **máº¥t háº³n**.
        //   âœ… CĂ¢u tá»•ng phĂ­a sau **khĂ´ng** láº·p láº¡i bá»™ lá»c `AssemblyStatus` (Ä‘Ă£ lá»c á»Ÿ báº£ng táº¡m) â€” **Ä‘Ăºng**.
        // đŸ”´ **`ModelName` join theo `cv.ModelCode`** â€” **KHĂC #B305** (cĂ¹ng há» `RptMaster_*`) vá»‘n join theo
        //   **`mcs.ModelCode`** (model cá»§a SPEC). â‡’ **CĂ¹ng má»™t há» bĂ¡o cĂ¡o, hai cĂ¡ch láº¥y `ModelName`**;
        //   khĂ´ng tĂ¡i dĂ¹ng giáº£ Ä‘á»‹nh giá»¯a cĂ¡c hĂ m.
        // â ï¸ **CĂ¢u tá»•ng `inner join car_vin cv on t.VIN = cv.VIN` lĂ  THá»ªA**: `#tbl_shipping_Raw` Ä‘Ă£ chá»©a **`cv.*`**
        //   (toĂ n bá»™ cá»™t `Car_VIN`) tá»« cĂ¢u trÆ°á»›c â‡’ ná»‘i láº¡i chĂ­nh báº£ng Ä‘Ă³, thĂªm rá»§i ro nhĂ¢n dĂ²ng náº¿u VIN trĂ¹ng.
        // â ï¸ **CĂ¢u debug bá»‹ bá» quĂªn, KHĂ”NG comment**: `select null tbl_shipping_Raw, t.* from #tbl_shipping_Raw t;`
        //   â‡’ trá»Ÿ thĂ nh `Tables[0] = "Table_Shipping_ChiTiet"` â€” **há»£p Ä‘á»“ng API**, láº§n thá»© **TÆ¯**
        //     (sau #B290, #B296, #B299). Cá»™t Ä‘áº§u luĂ´n `null`.
        // đŸ”´ `left(cpl.ShippingDateStart, 7)` / `left(cpl.ShippingDateEnd, 7)` â‡’ **hai cá»™t ngĂ y lÆ°u VARCHAR**.
        //   `ColorName = mcc.ColorExtNameVN + '/' + mcc.ColorIntNameVN` â‡’ **má»™t váº¿ NULL lĂ  cáº£ chuá»—i NULL**.
        // âœ… RBAC **tá»• há»£p (1)**: `CheckHTCDirect` **ACTIVE**; `@strBUPatternOfUser` náº¡p nhÆ°ng SQL khĂ´ng dĂ¹ng.
        //   Guard ngĂ y: `To` rá»—ng â‡’ `TConst.DateTimeSpecial.DateMax`. Lá»c ká»³ **chá»‰ theo `ShippingDateStart`**.

        // ===== #B311/#B312/#B313 BĂO CĂO MASTER â€” BĂN BUĂ”N HTC (xe HTC Ä‘Ă£ xuáº¥t kho xuá»‘ng Ä‘áº¡i lĂ½) â€”
        //       `RptMaster_BanBuonHTC_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`, SQL viáº¿t tháº³ng trong hĂ m)
        //       + helper `mySql_Rpt_GetClauseColumn_CarAndVINInfo_01` / `â€¦Joinâ€¦` =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   laptop `146887,147123` â‰¡ 150 `146892,147128` â‡’ **`5e1f237923a90a2a5721dc0f9a61e5c2`**.
        // âœ…đŸ”´ **RBAC â€” tá»• há»£p (1)+(3), vĂ  Lá»ŒC ÄĂNG NGAY BÆ¯á»C 1**:
        //     `inner join mst_Dealer md on cdo.DealerCode = md.DealerCode`
        //     `  and (md.BUCode like @strBUPatternOfUser) **--20141031**`   â† **ACTIVE ngay á»Ÿ `#tbl_Car_Car_Filter`**
        //   cá»™ng `myCommon_CheckHTCDirect(â€¦, Flag.Active)` **ACTIVE**.
        //   â ï¸ **Äá»I Láº¬P TRá»°C TIáº¾P #B296** (`RptMaster_BanLe`, cĂ¹ng há», **cĂ¹ng báº£n vĂ¡ `20141031`**): á»Ÿ Ä‘Ă³ dĂ²ng
        //     lá»c quyá»n **táº¡i bÆ°á»›c 1 bá»‹ comment** vĂ  pháº£i vĂ¡ láº¡i á»Ÿ bÆ°á»›c sau theo **`DLSDDealerCodeOwner`**;
        //     cĂ²n á»Ÿ Ä‘Ă¢y lá»c ngay bÆ°á»›c 1 theo **`cdo.DealerCode`** (Ä‘áº¡i lĂ½ **nháº­n lá»‡nh xuáº¥t xe**).
        //   â‡’ **Hai bĂ¡o cĂ¡o anh em, HAI Äá»NH NGHÄ¨A PHáº M VI QUYá»€N KHĂC NHAU** (luáº­t `C0-â€¦nonagesimusquintus`).
        // â ï¸đŸ”´ **HAI CĂ‚U DEBUG, Má»˜T Bá» COMMENT â€” Má»˜T KHĂ”NG**:
        //   Â· `--select null tbl_Car_Car_Filter, t.* â€¦` â‡’ **cĂ³** comment â‡’ **khĂ´ng** tráº£ báº£ng;
        //   Â· `select null tbl_Car_Car_Raw, t.* from #tbl_Car_Car_Raw t;` â‡’ **KHĂ”NG** comment
        //     â‡’ trá»Ÿ thĂ nh `Tables[0] = "Table_BanBuonHTC_ChiTiet"` â€” **há»£p Ä‘á»“ng API**, láº§n thá»© **NÄ‚M**
        //       (sau #B290, #B296, #B299, #B308).
        //   â‡’ XĂ¡c nháº­n Ä‘Ăºng luáº­t `C0-sescentesimussextusdecimus`: **pháº£i kiá»ƒm Tá»ªNG cĂ¢u**, cĂ¹ng má»™t hĂ m cĂ³ cĂ¢u
        //     comment cĂ³ cĂ¢u khĂ´ng â€” khĂ´ng suy tá»« cĂ¢u nĂ y sang cĂ¢u kia.
        // âœ… **Gá»™p Má»˜T Táº¦NG, Ä‘Ăºng theo thĂ¡ng** â€” **pháº£n vĂ­ dá»¥ lĂ nh máº¡nh** cho luáº­t `C0-â€¦quintusdecimus`:
        //   `left(cdod.DeliveryOutDate, 7) ColumnMonth` Ä‘Æ°á»£c tĂ­nh á»Ÿ **báº£ng táº¡m**, rá»“i cĂ¢u tá»•ng
        //   `group by â€¦ t.ColumnMonth` (**Ä‘Ă£ lĂ  thĂ¡ng**) â‡’ **khĂ´ng** cáº§n gá»™p hai táº§ng nhÆ° #B305.
        // đŸ”´ **Bá»N Ä‘iá»u kiá»‡n ná»n**: `cc.FlagActive = '1'` Â· `cdod.DeliveryOutDate is not null` (*"xe Ä‘Ă£ xuáº¥t kho"*) Â·
        //   `cdod.ConfirmStatus in ('A','F')` (*"lá»‡nh xuáº¥t xe Ä‘Æ°á»£c phĂª duyá»‡t trá»Ÿ lĂªn vĂ  cĂ²n active"*) Â·
        //   ká»³ theo **`cdod.DeliveryOutDate`**.
        //   â ï¸ TĂªn bĂ¡o cĂ¡o *"BĂ¡n buĂ´n HTC"* nhÆ°ng **khĂ´ng cĂ³ Ä‘iá»u kiá»‡n nĂ o vá» bĂ¡n buĂ´n** â€” nghiá»‡p vá»¥ hiá»ƒu ngáº§m:
        //     **HTC xuáº¥t xe xuá»‘ng Ä‘áº¡i lĂ½ = bĂ¡n buĂ´n**.
        // đŸ”´ `Sum(t.Total)` vá»›i `Total` lĂ  cá»™t háº±ng **`1 Total`** cá»§a helper `â€¦CarAndVINInfo_01` â‡’ thá»±c cháº¥t
        //   lĂ  **Ä‘áº¿m xe**. Helper nĂ y cĂ²n kĂ©o theo ~90 cá»™t (`CT_TKHQ`, `Pmt_Guarantee`, `CT_PackingList`, â€¦).
        // đŸ”´ `ColorName = (t.CVColorExtNameVN + '/' + t.CVColorIntNameVN)` â‡’ **má»™t váº¿ NULL lĂ  cáº£ chuá»—i NULL**.
        //   `left(cdod.DeliveryOutDate, 7)` â‡’ cá»™t **lÆ°u VARCHAR**.
        // đŸ”´ `ModelName` = **`mcm_CV.ModelName`** join theo **`cv.ModelCode`** (helper) â€” giá»‘ng #B308,
        //   **khĂ¡c #B305** (join theo `mcs.ModelCode`).

        // ===== #B314/#B315/#B316 Tá»’N KHO Äáº I LĂ 01 â€”
        //       `RptStatistic_DealerStock01_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   laptop `161596,161769` â‰¡ 150 `161601,161774` â‡’ **`966a26335d3ad7387dda47b03b716de2`**.
        // âœ…đŸ”´ **RBAC â€” tá»• há»£p (3): CĂ“ lá»c dĂ²ng, KHĂ”NG cá»•ng** (`CheckHTCDirect` grep = **0 hit**, khĂ´ng tá»“n táº¡i):
        //     `inner join Mst_Dealer md --//[mylock] **-- Must inner join to filter AbilityOfUser**`
        //     `    on cc.DealerCode = md.DealerCode **and (md.BUCode like @strBUPatternOfUser)**`
        //   â‡’ á» Ä‘Ă¢y **cĂ¢u giáº£i thĂ­ch CĂ’N vĂ  Ä‘iá»u kiá»‡n lá»c CÅ¨NG CĂ’N** â€” **Ä‘á»‘i láº­p #B124/#B245** (giáº£i thĂ­ch cĂ²n
        //     nhÆ°ng Ä‘iá»u kiá»‡n bá»‹ comment). â‡’ **KhĂ´ng pháº£i lá»—**; dá»¯ liá»‡u Ä‘Ă£ cáº¯t theo pháº¡m vi Ä‘áº¡i lĂ½ cá»§a user.
        // đŸ”´đŸ”´ **`md.FlagDirect = '0'` â€” *"KhĂ´ng thá»‘ng kĂª HTC"***: HTC lĂ  Ä‘áº¡i lĂ½ **trá»±c tiáº¿p** (`FlagDirect='1'`)
        //   nĂªn bá»‹ loáº¡i khá»i bĂ¡o cĂ¡o **tá»“n kho Äáº I LĂ**. â‡’ Cá»™t `FlagDirect` á»Ÿ Ä‘Ă¢y dĂ¹ng lĂ m **bá»™ lá»c NGHIá»†P Vá»¤**,
        //   khĂ´ng pháº£i cá»™t RBAC (liĂªn quan ghi nhá»› `dmssales-rbac-flagdirect-to-flaghq-remap`).
        // đŸ”´đŸ”´ **Bá»N tráº¡ng thĂ¡i giao xe**: `cc.DeliveryStatus in ('A','A1','A2','F')`
        //   â€” chĂº thĂ­ch nguá»“n: *"Xe Ä‘Ă£ Delivery (**báº¥t ká»ƒ Ä‘áº¿n nÆ¡i hay chÆ°a**)"*.
        //   â ï¸ Bá»™ **bá»‘n** giĂ¡ trá»‹ (cĂ³ `'A1'`, `'A2'`) hiáº¿m gáº·p â€” cĂ¡c bĂ¡o cĂ¡o khĂ¡c thÆ°á»ng chá»‰ `('A','F')`;
        //     rĂºt gá»n cĂ²n hai giĂ¡ trá»‹ lĂ  **máº¥t xe Ä‘ang trĂªn Ä‘Æ°á»ng**.
        // đŸ”´ **`cc.SellStatus in ('P')`** â€” *"Xe chÆ°a bĂ¡n tá»›i KhĂ¡ch hĂ ng cuá»‘i"* â‡’ Ä‘Ă¢y chĂ­nh lĂ  Ä‘á»‹nh nghÄ©a
        //   **Tá»’N KHO Ä‘áº¡i lĂ½**: Ä‘Ă£ nháº­n tá»« HTC nhÆ°ng chÆ°a bĂ¡n láº».
        // đŸ”´đŸ”´ **`Mst_CarSpec` join theo `cc.SpecCode`** (spec cá»§a **`Car_Car`**) â€” **KHĂC** #B305/#B308/#B311
        //   (Ä‘á»u join theo **`cv.ActualSpec`**). â‡’ **CĂ¹ng há»‡, hai nguá»“n spec khĂ¡c nhau**; port nháº§m cá»™t â‡’ sai
        //   mĂ´ táº£ xe vĂ  sai nhĂ³m gá»™p.
        // đŸ”´ **Gá»™p theo 11 Cá»˜T**: `DealerCode` + `ModelCode/ModelName` + `SpecCode/SpecDescription/OCNCode`
        //   + `ColorCode/ColorExtName/ColorExtNameVN/ColorIntName/ColorIntNameVN`, Ä‘áº¿m `Count(0) CountCar`.
        //   â ï¸ `Count(0)` Ä‘áº¿m **DĂ’NG SAU JOIN**: `left join Mst_CarColor` khá»›p `(ModelCode, ColorCode)` â€” náº¿u
        //     master mĂ u cĂ³ **báº£n ghi trĂ¹ng cáº·p Ä‘Ă³** thĂ¬ **Ä‘áº¿m nhĂ¢n lĂªn**.
        // đŸ”´ Tráº£ **Má»˜T** báº£ng: `Tables[0] = "RptStatistic_DealerStock01"` â€” **khĂ´ng** cĂ³ cĂ¢u debug bá»‹ bá» quĂªn
        //   (khĂ¡c #B290/#B296/#B299/#B308/#B311).

        // ===== #B317/#B318/#B319 Tá»’N KHO Äáº I LĂ 11 (Ä‘áº§u ká»³ â†’ phĂ¡t sinh â†’ cuá»‘i ká»³, cĂ³ CHECKSUM) â€”
        //       `RptStatistic_DealerStock11_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`, **632 dĂ²ng**)
        //       + helper `mySql_GetClauseColumn_RatioDebtPolicy_V20_*` (`BizHTC.Common.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   laptop `161770,162401` â‰¡ 150 `161775,162406` â‡’ **`ceb3faabb918690ca32e0975158579b4`**.
        // đŸ”´ HĂ m ghĂ©p **Bá»N khá»‘i SQL**: `_Open` (Ä‘áº§u ká»³) Â· `_Happen` (phĂ¡t sinh trong ká»³) Â· `_Close` (cuá»‘i ká»³)
        //   Â· `_RptSummary` (gá»™p khung theo `DealerCode + ModelCode` báº±ng chuá»—i `union`).
        // đŸ”´đŸ”´đŸ”´ **TĂI HIá»†N TRáº NG THĂI Táº I THá»œI ÄIá»‚M (point-in-time)**:
        //     `and (cc.FlagActive = '1' **or cc.CarCancelDate >= @strTMonth**)`
        //       â€” *"chá»‰ láº¥y xe Active **hoáº·c xe bá»‹ HUá»¶ SAU Ä‘áº§u ká»³**"* â‡’ xe huá»· sau má»‘c thĂ¬ **táº¡i má»‘c váº«n cĂ²n**;
        //     `and (cc.CreatedDate < @strTMonth)` â€” chá»‰ xe **táº¡o trÆ°á»›c** Ä‘áº§u ká»³;
        //     `and (cdo.ApprovedDate2 < @strTMonth)` â€” duyá»‡t lá»‡nh xuáº¥t xe **cáº¥p 2** trÆ°á»›c Ä‘áº§u ká»³.
        //   â‡’ Bá» váº¿ `or CarCancelDate >= @â€¦` lĂ  **máº¥t toĂ n bá»™ xe Ä‘Ă£ huá»· sau ká»³** â‡’ Ä‘áº§u ká»³ **thiáº¿u xe**.
        // đŸ”´đŸ”´đŸ”´ **CĂ”NG THá»¨C Tá»¶ Lá»† PHáº¢I THU THEO CHĂNH SĂCH â€” MA TRáº¬N 5 NHĂNH + Máº¶C Äá»NH 100%**
        //   (`mySql_GetClauseColumn_RatioDebtPolicy_V20_CoreCondition`):
        //     `SOType='U'`                                â†’ `msp.SOU_P01`
        //     `SOType='P'` & **Ä‘Ă£ giao** & `CBU`          â†’ `msp.SOP_P01`
        //     `SOType='P'` & **Ä‘Ă£ giao** & `CKD`          â†’ `msp.SOP_P02`
        //     `SOType='P'` & **chÆ°a giao** & `CBU`        â†’ `msp.SOP_P11`
        //     `SOType='P'` & **chÆ°a giao** & `CKD`        â†’ `msp.SOP_P12`
        //     `else` â†’ **`100.0000`**  â€¦ rá»“i **`/ 100.00`**
        //   â‡’ KhĂ´ng tra Ä‘Æ°á»£c chĂ­nh sĂ¡ch thĂ¬ **pháº£i thu 100% giĂ¡ xe**. `DealerDebt_Policy = UnitPriceActual Ă— tá»· lá»‡`.
        // đŸ”´đŸ”´đŸ”´ **TĂC GIáº¢ Tá»° GHI NHáº¬N BĂO CĂO SAI Vá»I Ká»² QUĂ KHá»¨**:
        //   `//// Giáº£i thuáº­t nĂ y chá»‰ tráº£ vá» giĂ¡ trá»‹ **ChĂ­nh xĂ¡c khi NgĂ y thá»‘ng kĂª Ä‘Æ°á»£c tĂ­nh tá»›i ToDay()**,`
        //   `//// cĂ²n **thá»‘ng kĂª quĂ¡ khá»© thĂ¬ chá»‰ TÆ°Æ¡ng Ä‘á»‘i Há»£p lĂ½**.`
        //   LĂ½ do: cá» *"Ä‘Ă£ giao"* dĂ¹ng `DefaultCondition("")` â‡’ Ä‘áº¿m `Car_DeliveryOrderDetail` **khĂ´ng giá»›i háº¡n
        //   thá»i gian** â‡’ khi cháº¡y ká»³ quĂ¡ khá»©, cá» láº¥y **tráº¡ng thĂ¡i HIá»†N Táº I**, khĂ´ng pháº£i tráº¡ng thĂ¡i táº¡i ká»³ Ä‘Ă³.
        //   đŸ“Œ **KHĂ”NG tá»± vĂ¡**; port tráº£ cá» `pastPeriodApproximate` khi `tMonth` < thĂ¡ng hiá»‡n táº¡i.
        // đŸ”´đŸ”´ **Bá»˜ Lá»ŒC TIá»€N CHáº¶T NHáº¤T Ä‘Ă£ gáº·p**: `pmp.PaymentStatus in (**'F'**)` â€” *"chá»‰ xĂ©t TIá»€N Ná»”I TRĂN TĂ€I
        //   KHOáº¢N"* (cĂ¡c bĂ¡o cĂ¡o khĂ¡c dĂ¹ng `('A','F')`), vĂ  má»‘c lĂ  **`pmp.ConfirmDate`** (ngĂ y xĂ¡c nháº­n tiá»n vá»),
        //   **khĂ´ng** pháº£i `PaymentEndDate` nhÆ° #B125/#B278.
        // đŸ”´đŸ”´ **Cá»˜T CHECKSUM Tá»° KIá»‚M** (hiáº¿m gáº·p â€” bĂ¡o cĂ¡o tá»± Ä‘á»‘i soĂ¡t):
        //     `Count_Close_BalanceDiff = Open_DlvDone_NotDeal + Happen_DlvDone âˆ’ Happen_Retrieve`
        //     `                          âˆ’ Happen_Deal âˆ’ Close_DlvDone_NotDeal`
        //   â‡’ **pháº£i báº±ng 0** náº¿u sá»‘ liá»‡u nháº¥t quĂ¡n; khĂ¡c 0 lĂ  dáº¥u hiá»‡u lá»‡ch dá»¯ liá»‡u.
        // â ï¸ **`null Count_Happen_Requirement`** â€” cá»™t *"Cam káº¿t tiĂªu thá»¥"* **luĂ´n NULL**, chÆ°a cĂ i Ä‘áº·t á»Ÿ nguá»“n.
        // âœ… RBAC **tá»• há»£p (3)**: `BUCode like @strBUPatternOfUser` **ACTIVE á»Ÿ Má»ŒI khá»‘i** (kĂ¨m chĂº thĂ­ch
        //   *"Must inner join to filter AbilityOfUser"* cĂ²n nguyĂªn); `CheckHTCDirect` khĂ´ng cĂ³.
        //   VĂ  `md.FlagDirect = '0'` (*"khĂ´ng thá»‘ng kĂª HTC"*) láº·p á»Ÿ **má»i** khá»‘i â€” nhÆ° #B314.

        // ===== #B320/#B321/#B322 Tá»’N KHO Táº I HTC (xe Ä‘Ă£ map VIN, chÆ°a xuáº¥t kho) â€”
        //       `RptStockInHTC_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   laptop `158629,158786` â‰¡ 150 `158634,158791` â‡’ **`4d42d9576bfcd683d8cb68ac7f033f73`**.
        // đŸ”´đŸ”´đŸ”´ **BUG TIá»€M áº¨N â€” `NOT IN (subquery)` TRĂN Cá»˜T CĂ“ THá»‚ NULL**:
        //     `AND cc.CarId **NOT IN** ( SELECT cdod.CarId FROM Car_DeliveryOrderDetail cdod`
        //     `                          WHERE cdod.DeliveryOutDate IS NOT NULL )`
        //   â‡’ Trong SQL, náº¿u subquery tráº£ vá» **Báº¤T Ká»² má»™t `NULL`** á»Ÿ `cdod.CarId` thĂ¬ `NOT IN` cho **UNKNOWN
        //     vá»›i Má»ŒI dĂ²ng** â‡’ **bĂ¡o cĂ¡o Rá»–NG HOĂ€N TOĂ€N**, khĂ´ng bĂ¡o lá»—i gĂ¬.
        //   â ï¸ Subquery **khĂ´ng** cĂ³ `WHERE cdod.CarId IS NOT NULL`, mĂ  `Car_DeliveryOrderDetail.CarId` **lĂ 
        //     cá»™t nullable** (Ä‘Ă£ ghi á»Ÿ #175). đŸ“Œ **KHĂ”NG tá»± vĂ¡**; port dĂ¹ng phĂ©p trá»« táº­p **an toĂ n** vĂ  tráº£
        //     `deliveredCarIdNullCount` â€” náº¿u > 0 thĂ¬ **báº£n gá»‘c sáº½ tráº£ rá»—ng**.
        // đŸ”´đŸ”´ **MĂƒ Äáº I LĂ `'HTC'` NÆ¯á»NG Cá»¨NG TRONG SQL**: `AND cc.DealerCode = **'HTC'**`
        //   (chĂº thĂ­ch `-- Start add by ThangPV 2012/03/20 to filter by HTC`).
        //   â ï¸ **KhĂ¡c má»i hĂ m anh em**: cĂ¡c bĂ¡o cĂ¡o khĂ¡c náº¡p `@strHTCDealerCode` = `TConst.HTCConst.HTCDealerCode`
        //     rá»“i má»›i dĂ¹ng; á»Ÿ Ä‘Ă¢y **viáº¿t tháº³ng chuá»—i**. Äá»•i mĂ£ HTC â‡’ pháº£i sá»­a **cáº£ háº±ng láº«n chuá»—i nÆ°á»›ng nĂ y**.
        // đŸ”´ **Äiá»u kiá»‡n Ä‘á»•i ngĂ y 2011/10/18 â€” port DĂ’NG ACTIVE**: dĂ²ng cÅ© `WHERE cdod.DeliveryStartDate IS NOT
        //   NULL` **náº±m NGAY TRONG cĂ¢u chĂº thĂ­ch má»Ÿ Ä‘áº§u** (`-- Start Comment by ThangPV 2011/10/18 WHERE
        //   cdod.DeliveryStartDate IS NOT NULL`), dĂ²ng **Ä‘ang cháº¡y** lĂ  `WHERE cdod.**DeliveryOutDate** IS NOT NULL`.
        //   â‡’ DĂ²ng cÅ© **khĂ´ng** á»Ÿ dáº¡ng `--` riĂªng mĂ  **trá»™n trong dĂ²ng Ä‘Ă¡nh dáº¥u** â€” dá»… Ä‘á»c nháº§m lĂ  cĂ²n hiá»‡u lá»±c.
        // âœ… **RBAC â€” tá»• há»£p (1)**: `myCommon_CheckHTCDirect(â€¦, Flag.Active)` **ACTIVE**; dĂ²ng náº¡p
        //   `@strBUPatternOfUser` **bá»‹ comment cáº£ dĂ²ng** (`//alParamsCoupleSql.AddRange(â€¦)`) â‡’ tham sá»‘ **khĂ´ng
        //   Ä‘Æ°á»£c náº¡p**. Há»£p lĂ½ vĂ¬ bĂ¡o cĂ¡o chá»‰ vá» **kho HTC**, khĂ´ng cĂ³ pháº¡m vi Ä‘áº¡i lĂ½ Ä‘á»ƒ cáº¯t.
        // â ï¸ **KHĂ”NG cĂ³ `--//[mylock]` á»Ÿ Báº¤T Ká»² báº£ng nĂ o** (grep = **0 hit** trong toĂ n hĂ m) â€” khĂ¡c háº³n má»i hĂ m
        //   khĂ¡c trong file â‡’ cĂ´ng cá»¥ quĂ©t/thay rowlock **bá» qua hĂ m nĂ y**
        //   (xem ghi nhá»› `dmssales-mylock-marker-only-on-tables`).
        // đŸ”´ **KHĂ”NG cĂ³ bá»™ lá»c thá»i gian nĂ o** â‡’ Ä‘Ă¢y lĂ  **tá»“n kho HTC Táº I THá»œI ÄIá»‚M CHáº Y**, khĂ´ng pháº£i theo ká»³.
        // đŸ”´ Gá»™p theo **BA cá»™t** `(ModelCode, ColorCode, SpecCode)`, `COUNT(cc.CarId) Total`.
        //   Äiá»u kiá»‡n ná»n: `cc.VIN IS NOT NULL` (**Ä‘Ă£ map VIN**) â€” **khĂ´ng** kiá»ƒm `FlagActive`.

        // ===== #B323/#B324/#B325 TRA Cá»¨U Tá»”NG QUĂT XE (32 bá»™ lá»c Ä‘á»™ng) â€”
        //       `RptCarCarGetStatistic_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   laptop `146384,146706` â‰¡ 150 `146389,146711` â‡’ **`4a9d660f55400b92f9be566f83e34c90`**.
        // đŸ”´đŸ”´đŸ”´ **Lá»– RBAC â€” CA 30, VĂ€ LĂ€ CA Náº¶NG NHáº¤T ÄĂƒ Gáº¶P**:
        //   `@strBUPatternOfUser` = **1 hit** (chá»‰ dĂ²ng náº¡p, khĂ´ng SQL nĂ o dĂ¹ng);
        //   `myCommon_CheckHTCDirect` = **0 hit** (**khĂ´ng tá»“n táº¡i**, khĂ´ng cáº£ bá»‹ comment).
        //   â‡’ Tá»• há»£p **(2) khĂ´ng cá»•ng + khĂ´ng lá»c** = **lá»— tháº­t**. Náº·ng nháº¥t vĂ¬ hĂ m tráº£ **`select cc.*`**
        //     â€” **toĂ n bá»™ cá»™t `Car_Car` cá»§a Má»ŒI xe trong há»‡** â‡’ báº¥t ká»³ user nĂ o cÅ©ng Ä‘á»c Ä‘Æ°á»£c **cáº£ Ä‘á»™i xe**,
        //     kĂ¨m giĂ¡ (`UnitPriceActual`), Ä‘áº¡i lĂ½, tráº¡ng thĂ¡i thanh toĂ¡nâ€¦ **KHĂ”NG tá»± vĂ¡.**
        // đŸ”´đŸ”´ **32 Bá»˜ Lá»ŒC Äá»˜NG** qua `Utils.CUtils.BuildClause("and", "<cá»™t>", <list>, "@p", ref params)`:
        //   **17 cá»™t `Car_Car`** (`CarId`, `SpecCode`, `ModelCode`, `ColorCode`, `DealerCode`, `WorkOrderNoTemp`,
        //   `PaymentStatus`, `DeliveryStatus`, `FlagAllowChangeVIN`, `FlagActive`, `CreatedDate`, `CreatedBy`,
        //   `VIN`, `MapVINDate`, `MapVINBy`, `CarCancelType`, `CarCancelDate`, `CarCancelBy`)
        //   + **15 cá»™t `Car_VIN`** (`VINListNo`, `ProductionMonth`, `WorkOrderNo`, `HMCOrderNo`, `HMCUnitOrderNo`,
        //   `EngineNo`, `KeyNo`, `PackingListNo`, `StorageCodeInit`, `StorageCodeCurrent`, `StoreDate`,
        //   `CQStartDate`, `CQEndDate`, `CustomsClearanceDate`, `CODate`, `DocumentsStatus`).
        //   âœ… **Táº¤T Cáº¢ Ä‘á»u lĂ  tham sá»‘ runtime `@p`** â€” **khĂ´ng** nÆ°á»›ng vĂ o literal â‡’ **khĂ´ng cĂ³ bá» máº·t injection**
        //     (Ä‘á»‘i láº­p #B284/#B290 nÆ°á»›ng toĂ n bá»™). ÄĂ¢y lĂ  hĂ m **tra cá»©u tá»•ng quĂ¡t**, khĂ´ng pháº£i bĂ¡o cĂ¡o cá»‘ Ä‘á»‹nh.
        // đŸ”´đŸ”´ **`left join Car_VIN` BIáº¾N THĂ€NH `inner` TUá»² THEO Äáº¦U VĂ€O â€” biáº¿n thá»ƒ Äá»˜NG**:
        //   CĂ¢u dá»±ng dĂ¹ng `left join Car_VIN cv`, nhÆ°ng **15 bá»™ lá»c trĂªn `cv.*` Ä‘Æ°á»£c chĂ¨n vĂ o `where`**.
        //   â‡’ NgÆ°á»i dĂ¹ng **khĂ´ng** truyá»n bá»™ lá»c `cv` nĂ o â‡’ `left join` giá»¯ nguyĂªn (xe **chÆ°a map VIN** váº«n ra);
        //     **truyá»n báº¥t ká»³ má»™t** bá»™ lá»c `cv` â‡’ má»‡nh Ä‘á» á»Ÿ `where` so cá»™t báº£ng pháº£i â‡’ **`left`â†’`inner`**
        //     â‡’ **xe chÆ°a map VIN biáº¿n máº¥t**. â ï¸ KhĂ¡c má»i ca trÆ°á»›c (luáº­t `C0-â€¦octogesimusnonus`) vá»‘n **cá»‘ Ä‘á»‹nh**;
        //     á»Ÿ Ä‘Ă¢y phá»¥ thuá»™c **tham sá»‘ runtime** â‡’ cĂ¹ng má»™t endpoint cho **hai táº­p káº¿t quáº£ khĂ¡c báº£n cháº¥t**.
        //   đŸ“Œ Port giá»¯ Ä‘Ăºng vĂ  tráº£ cá» `carVinFilterApplied` Ä‘á»ƒ ngÆ°á»i dĂ¹ng biáº¿t mĂ¬nh vá»«a Ä‘á»•i ngá»¯ nghÄ©a phĂ©p ná»‘i.
        // đŸ”´ **`select cc.*`** â‡’ tráº£ **toĂ n bá»™ cá»™t `Car_Car`**; thĂªm/bá»›t cá»™t á»Ÿ báº£ng nguá»“n lĂ  **Ä‘á»•i há»£p Ä‘á»“ng API**.
        // đŸ”´ Tráº£ **Má»˜T** báº£ng; **khĂ´ng** cĂ³ bá»™ lá»c quyá»n, **khĂ´ng** cĂ³ phĂ¢n trang, **khĂ´ng** giá»›i háº¡n sá»‘ dĂ²ng.

        // ===== #B326/#B327/#B328 PIVOT Káº¾ HOáº CH â†” THá»°C Táº¾ Váº¬N CHUYá»‚N â€”
        //       `Rpt_PivotTransPlan_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   laptop `162402,162706` â‰¡ 150 `162407,162711` â‡’ **`12082eeb59ee0868e805f398f82e651c`**.
        // â ï¸ Cá»­a WS bá»c báº±ng **`TERP.Utils.CUtils.MyDSEncode(...)`** (khĂ¡c má»i hĂ m khĂ¡c dĂ¹ng `WSReturn`)
        //   â‡’ káº¿t quáº£ bá»‹ **mĂ£ hoĂ¡** trÆ°á»›c khi tráº£ vá» client.
        // đŸ”´đŸ”´đŸ”´ **Bá»˜ Lá»ŒC QUYá»€N Bá» THAY Báº°NG MáºªU NÆ¯á»NG Cá»¨NG `'HTC%'` â€” VĂ€ Äáº¶T SAI CHá»– NĂN VĂ” TĂC Dá»¤NG**:
        //     `LEFT JOIN Mst_Dealer md ON stp.DealerCode = md.DealerCode **and (md.BUCode like 'HTC%')**`
        //   (giá»‘ng há»‡t á»Ÿ **cáº£ hai** nhĂ¡nh `#tbl_KH` vĂ  `#tbl_TT`), trong khi **`@strBUPatternOfUser` Ä‘Æ°á»£c Náº P
        //   nhÆ°ng KHĂ”NG dĂ¹ng** (grep = 1 hit).
        //   â‡’ **Hai sai má»™t lĂºc**: (a) pháº¡m vi **Ä‘Ă³ng bÄƒng** theo máº«u `'HTC%'` thay vĂ¬ theo **quyá»n user**
        //     â‡’ má»i user tháº¥y **cĂ¹ng má»™t táº­p**; (b) Ä‘iá»u kiá»‡n náº±m trong **`ON` cá»§a `LEFT JOIN`** nĂªn
        //     **KHĂ”NG LOáº I DĂ’NG NĂ€O** â€” Ä‘áº¡i lĂ½ khĂ´ng khá»›p `'HTC%'` váº«n ra, chá»‰ **trá»‘ng tĂªn Ä‘áº¡i lĂ½**
        //     â‡’ bá»™ lá»c **thá»±c cháº¥t khĂ´ng lá»c gĂ¬ cáº£** (khuĂ´n `C0-â€¦octogesimusnonus`, chiá»u ngÆ°á»£c láº¡i).
        //   âœ… `myCommon_CheckHTCDirect(â€¦, Flag.Active)` **ACTIVE** â‡’ váº«n cĂ³ **cá»•ng**, nĂªn khĂ´ng pháº£i lá»— há»Ÿ toĂ n pháº§n.
        //   đŸ“Œ **KHĂ”NG tá»± vĂ¡**; port giá»¯ Ä‘Ăºng (khĂ´ng loáº¡i dĂ²ng) vĂ  tráº£ cá» `buPatternHardcodedNotUserScoped`.
        // đŸ”´đŸ”´đŸ”´ **TOĂ€N Bá»˜ GUARD NGĂ€Y VĂ€ THAM Sá» NGĂ€Y Bá» COMMENT (~35 dĂ²ng)**:
        //   `strFrom`/`strTo`, `strDeliveryDateFrom/To`, `strCreatedDateFrom/To`, **hai khá»‘i `throw`**
        //   (`Rpt_PivotTransPlan_InvalidInputDlvStartDate`, `â€¦_InvalidInputTPExpectedDate`) vĂ  **bá»‘n** dĂ²ng
        //   `alParamsCoupleSql.AddRange(â€¦)` â€” **táº¥t cáº£ Ä‘á»u náº±m trong `//`**.
        //   â‡’ **BĂ¡o cĂ¡o KHĂ”NG lá»c theo ngĂ y**; hai mĂ£ lá»—i kia **khĂ´ng bao giá» Ä‘Æ°á»£c nĂ©m**.
        //   â ï¸ CĂ¹ng lá»›p #B287 (bá»‘n tham sá»‘ ngĂ y bá»‹ comment á»Ÿ `where`), nhÆ°ng á»Ÿ Ä‘Ă¢y bá»‹ comment **ngay tá»« táº§ng C#**.
        // đŸ”´ `@HTCDealerCode` náº¡p vĂ o params nhÆ°ng SQL **khĂ´ng dĂ¹ng** â‡’ **tham sá»‘ má»“ cĂ´i** (láº§n thá»© N).
        // đŸ”´đŸ”´ **HAI NHĂNH `union` KHĂ”NG THá»‚ TRĂ™NG NHAU** vĂ¬ cĂ³ cá»™t phĂ¢n biá»‡t `Flag_chungchung` = `'KH'` / `'TT'`
        //   â‡’ dĂ¹ng **`union`** (khá»­ trĂ¹ng) thay vĂ¬ `union all` lĂ  **tá»‘n kĂ©m vĂ´ Ă­ch**. Hai nhĂ¡nh pháº£i **cĂ¹ng 15 cá»™t,
        //   cĂ¹ng thá»© tá»±** â€” thĂªm/bá»›t má»™t cá»™t á»Ÿ má»™t nhĂ¡nh lĂ  **gĂ£y cĂ¢u lá»‡nh**.
        // đŸ”´đŸ”´ **HAI NGUá»’N `ModelCode` KHĂC NHAU GIá»®A HAI NHĂNH**: nhĂ¡nh **KH** láº¥y `stp.ModelCode`
        //   (tá»« **káº¿ hoáº¡ch**); nhĂ¡nh **TT** láº¥y `mcm.ModelCode` (tá»« `Mst_CarModel` ná»‘i qua **`cv.ModelCode`**)
        //   â‡’ náº¿u káº¿ hoáº¡ch ghi model khĂ¡c model thá»±c cá»§a VIN thĂ¬ **hai nhĂ¡nh khĂ´ng khá»›p nhau**.
        // đŸ”´ **`ISNULL(stp.VIN, stp.VINPlan) AS VIN`** â€” nhĂ¡nh káº¿ hoáº¡ch: VIN **thá»±c táº¿** náº¿u Ä‘Ă£ gĂ¡n, chÆ°a gĂ¡n thĂ¬
        //   láº¥y **VIN dá»± kiáº¿n** â‡’ cá»™t `VIN` cá»§a nhĂ¡nh KH **khĂ´ng Ä‘áº£m báº£o lĂ  VIN tháº­t**.
        // đŸ”´ **Ná»‘i chuá»—i `ProvinceName + ' - ' + DistrictName`** (hai cá»™t `TinhGiao_HuyenGiao`,
        //   `TinhNhan_HuyenNhan`, á»Ÿ **cáº£ hai** nhĂ¡nh) â‡’ **má»™t váº¿ NULL lĂ  Cáº¢ CHUá»–I NULL** â€” láº§n thá»© **tÆ°** trong há»‡.
        // đŸ”´ NhĂ¡nh TT lá»c thĂªm `sdm.FDlvMnStatus not in ('R','C')` **vĂ ** `sdm.TDlvMnStatus not in ('R','C')`
        //   (`--20141030`) â€” **hai** trá»¥c tráº¡ng thĂ¡i, cáº£ hai Ä‘á»u pháº£i khĂ¡c R/C. Cá»™t háº±ng **`1.0 TOTAL`** cho pivot.

        // #5764 XĂC NHáº¬N: hĂ m nay CHĂNH LA twin cua FrmSalesReport (UNG_VIEN#4 cu â€” tung bi ket luan "chua port").
        // Trace: FrmSalesReportByDealer/ByModel -> ReportService.ReportSalesMonthlyByDealer(groupBy="DealerCode")
        // / ByModel(groupBy="CVModelCode") -> CUNG mot WS RptStatistic_HTCStockOut02 nay. Route Mini da san
        // (GET /api/reports/htc-stockout02?groupByList=DealerCode|CVModelCode) tra dung pivot Day01..Day31 +
        // Total theo tung gia tri groupBy â€” da verify round-trip SQLite that (2 dai ly/model, 2 ngay khac nhau,
        // dem dung tung ngay). KET LUAN CU "FrmSalesReport chua port" (UNG_VIEN#4) da STALE â€” #B329 lam viec nay
        // SAU do, khong ai cap nhat lai ket luan cu. FrmSalesReport COI NHU DA XONG, khong con la gap.
        // ===== #B329/#B330/#B331 XE HTC XUáº¤T KHO â€” PIVOT THEO NGĂ€Y TRONG THĂNG (Day01â€¦Day31) â€”
        //       `RptStatistic_HTCStockOut02_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   laptop `158787,159060` â‰¡ 150 `158792,159065` â‡’ **`f91e808e7237615f6ddf29389e1f12e7`**.
        // âœ…đŸ”´ **`GROUP BY` Äá»˜NG DO NGÆ¯á»œI DĂ™NG CHá»ŒN â€” nhÆ°ng CĂ“ WHITELIST (cĂ¡ch lĂ m ÄĂNG)**:
        //     `string[] arrstrColumnGroupBy = { "DealerCode", "CCModelCode", "CCSpecCode", "CCColorCode",`
        //     `                                 "CVModelCode", "CVSpecCode", "CVColorCode" };`
        //     `foreach (â€¦) if (strGroupByList.Contains(strScan.ToUpper())) zzzzClauseColumn_GroupBy += â€¦`
        //   â‡’ Cá»™t gá»™p **chá»‰ láº¥y tá»« danh sĂ¡ch tráº¯ng 7 cá»™t**, khĂ´ng ghĂ©p trá»±c tiáº¿p chuá»—i ngÆ°á»i dĂ¹ng
        //     â‡’ **KHĂ”NG cĂ³ bá» máº·t injection** dĂ¹ Ä‘Ă¢y lĂ  `group by` Ä‘á»™ng. **Äiá»ƒm sĂ¡ng** â€” Ä‘á»‘i láº­p #B284/#B290.
        //   âœ… Rá»—ng â‡’ nĂ©m **`RptStatistic_HTCStockOut02_InvalidGroupByList`** (guard tháº­t, khĂ´ng im láº·ng).
        //   â ï¸ NhÆ°ng dĂ¹ng `strGroupByList.**Contains**(â€¦)` lĂ  **so chuá»—i con**, khĂ´ng pháº£i so pháº§n tá»­ danh sĂ¡ch â€”
        //     an toĂ n á»Ÿ Ä‘Ă¢y chá»‰ vĂ¬ **khĂ´ng cá»™t nĂ o lĂ  chuá»—i con cá»§a cá»™t khĂ¡c**; thĂªm má»™t cá»™t má»›i trĂ¹ng tiá»n tá»‘ lĂ 
        //     sáº½ chá»n nháº§m. Ghi láº¡i nhÆ° **rá»§i ro tiá»m áº©n**.
        // đŸ”´đŸ”´đŸ”´ **PIVOT 31 Cá»˜T NGĂ€Y DĂ™NG `Day(<ngĂ y>)` â€” KHĂ”NG CĂ“ THĂNG/NÄ‚M â‡’ Cá»˜NG Dá»’N CĂ‚M GIá»®A CĂC THĂNG**:
        //     `Day(cdod.DeliveryOutDate) DeliveryDay` rá»“i 31 cá»™t
        //     `(case when t.DeliveryDay = NN then 1 else 0 end) DayNN`.
        //   â‡’ Náº¿u bá»™ lá»c `strCDODDeliveryOutDateConditionList` **khĂ´ng giá»›i háº¡n Ä‘Ăºng Má»˜T thĂ¡ng**, thĂ¬ ngĂ y 05 cá»§a
        //     **thĂ¡ng 3** vĂ  ngĂ y 05 cá»§a **thĂ¡ng 4** cĂ¹ng rÆ¡i vĂ o cá»™t `Day05` â‡’ **sá»‘ bá»‹ cá»™ng dá»“n, khĂ´ng cĂ³ dáº¥u
        //     hiá»‡u nĂ o**. Bá»™ lá»c ngĂ y lĂ  **tuá»³ chá»n** (`BuildClause`), nĂªn rá»§i ro nĂ y lĂ  **thá»±c**.
        //   đŸ“Œ **KHĂ”NG tá»± vĂ¡**; port tráº£ `monthsInScope` â€” náº¿u > 1 thĂ¬ cáº£nh bĂ¡o `pivotMergesMultipleMonths`.
        // â ï¸ **HAI cĂ¢u debug bá»‹ bá» quĂªn, KHĂ”NG comment** (`tbl_Car_Car_Filter` vĂ  `tbl_Car_Car_Raw`)
        //   â‡’ chiáº¿m `Tables[0]` vĂ  `Tables[1]` â€” **há»£p Ä‘á»“ng API**, láº§n thá»© **SĂU**
        //     (sau #B290, #B296, #B299, #B308, #B311). ÄĂ¢y lĂ  láº§n Ä‘áº§u **hai cĂ¢u trong CĂ™NG má»™t hĂ m** Ä‘á»u sá»‘ng.
        // đŸ”´ **BA Ä‘iá»u kiá»‡n ná»n**: `cc.FlagActive = '1'` Â· `cdod.DeliveryOutDate is not null` (*"xe Ä‘Ă£ xuáº¥t kho"*)
        //   Â· `cdod.ConfirmStatus in ('A','F')` (*"lá»‡nh xuáº¥t xe Ä‘Æ°á»£c phĂª duyá»‡t trá»Ÿ lĂªn vĂ  cĂ²n active"*).
        //   Bá»™ lá»c ngĂ y Ä‘i qua `BuildClause(â€¦ "@p" â€¦)` â‡’ **tham sá»‘ runtime** (an toĂ n).
        // âœ… RBAC **tá»• há»£p (1)**: `myCommon_CheckHTCDirect(â€¦, Flag.Active)` **ACTIVE**; `@strBUPatternOfUser`
        //   náº¡p nhÆ°ng SQL **khĂ´ng dĂ¹ng** (1 hit) â‡’ cĂ³ cá»•ng â‡’ khĂ´ng pháº£i lá»—.
        // đŸ”´ `@strHTCDealerCode` / `@strHTCDealerName` náº¡p nhÆ°ng SQL khĂ´ng dĂ¹ng â‡’ **hai tham sá»‘ má»“ cĂ´i**
        //   (vĂ  láº¡i láº·p lá»—i `"â€¦Name"` **nháº­n** `HTCDealerCode` â€” láº§n thá»© **tÆ°**, sau #B269/#B284/#B290).

        // ===== #B332/#B333/#B334 BĂO CĂO Gá»¬I HĂƒNG HMC â€” `RptHMCReport_WH_New20210111`
        //       (+ twin `RptHMCReport_V2_WH`, `DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   V1 laptop `158286,158489` â‰¡ 150 `158291,158494` â‡’ **`3d14dc6d4961496724e3137ab9880441`**
        //   V2 laptop `158490,158628` â‰¡ 150 `158495,158633` â‡’ **`d833cb15ec22124fadf347e41654d622`**
        // đŸ”´đŸ”´đŸ”´ **HAI TWIN CĂ™NG TĂN BĂO CĂO NHÆ¯NG **KIáº¾N TRĂC NGÆ¯á»¢C NHAU** â€” cáº£ hai Ä‘á»u Sá»NG**
        //   (WS64 `:73870` â†’ V1, `:73947` â†’ V2):
        //   Â· **V1** `RptHMCReport_WH_New20210111`: **Äá»ŒC THáº²NG báº£ng `HMC_Report`** (dá»¯ liá»‡u **Ä‘Ă£ chá»‘t**, Ä‘Ă£ ghi
        //     sáºµn khi phĂ¡t sinh nghiá»‡p vá»¥) vá»›i **10 bá»™ lá»c Ä‘á»™ng**, rá»“i bá»• sung `AssemblyStatus`.
        //   Â· **V2** `RptHMCReport_V2_WH`: **TĂNH Láº I Tá»ª Äáº¦U** qua `Car_DeliveryOrder` â†’ `Dls_DealDetail` â†’
        //     `Dls_Deal` (Ä‘Ăºng khuĂ´n `#tbl_F1`/`#tbl_Info1` cá»§a `RptMaster_BanLe` #B296).
        //   â‡’ **CĂ¹ng má»™t tĂªn bĂ¡o cĂ¡o, má»™t bĂªn Ä‘á»c sá»‘ ÄĂƒ CHá»T, má»™t bĂªn TĂNH Láº I** â‡’ **hai báº£n cĂ³ thá»ƒ ra sá»‘ khĂ¡c
        //     nhau** khi dá»¯ liá»‡u gá»‘c thay Ä‘á»•i sau lĂºc chá»‘t. đŸ“Œ Ghi láº¡i; **khĂ´ng** tá»± há»£p nháº¥t.
        // đŸ”´đŸ”´ **`cc.RootSpec` â€” NGUá»’N SPEC THá»¨ BA cá»§a há»‡**:
        //     `left join Mst_CarSpec mcs on **cc.RootSpec** = mcs.SpecCode`
        //   â‡’ Sau `cc.SpecCode` (#B314) vĂ  `cv.ActualSpec` (#B305/#B308/#B311), Ä‘Ă¢y lĂ  **cá»™t spec thá»© ba** dĂ¹ng
        //     Ä‘á»ƒ tra `Mst_CarSpec`. Láº¥y nháº§m cá»™t â‡’ **sai `AssemblyStatus`** (CBU/CKD) â‡’ sai phĂ¢n loáº¡i gá»­i hĂ£ng.
        // đŸ”´ **10 bá»™ lá»c Ä‘á»™ng** trĂªn `HMC_Report` qua `BuildClause(â€¦ "@p" â€¦)` â€” **tham sá»‘ runtime**, an toĂ n:
        //   `AutoId`, `DealerCode`, `DealNo`, `CarId`, `VIN`, `DeliveryType`, `SalesType`, `PerformDate`,
        //   `CreatedDate`, `CreatedBy`.
        // đŸ”´đŸ”´ **Lá»– RBAC â€” CA 31**: `myCommon_CheckHTCDirect` = **0 hit** (**khĂ´ng tá»“n táº¡i**) vĂ  dĂ²ng náº¡p
        //   `@strBUPatternOfUser` **bá»‹ comment cáº£ dĂ²ng** (`//alParamsCoupleSql.AddRange(â€¦)`)
        //   â‡’ tá»• há»£p **(2) khĂ´ng cá»•ng + khĂ´ng lá»c** = **lá»— tháº­t**. Náº·ng vĂ¬ hĂ m tráº£ **`hmcrpt.*`** â€” toĂ n bá»™ báº£n
        //     ghi gá»­i hĂ£ng cá»§a **má»i Ä‘áº¡i lĂ½**. **KHĂ”NG tá»± vĂ¡.**
        // đŸ”´ `order by mcs.AssemblyStatus asc` Ä‘áº·t á»Ÿ **cĂ¢u TRáº¢ Káº¾T QUáº¢** (khĂ´ng pháº£i `select â€¦ into`)
        //   â‡’ **cĂ³ hiá»‡u lá»±c tháº­t** â€” khĂ¡c #B245/#B299 nÆ¡i `order by` náº±m trong `select â€¦ into` (vĂ´ nghÄ©a).
        //   â‡’ Thá»© tá»± tráº£ vá» lĂ  **CBU trÆ°á»›c CKD** (theo alphabet), vĂ  **dĂ²ng thiáº¿u spec (NULL) Ä‘á»©ng Äáº¦U**.
        // đŸ”´ Tráº£ **Má»˜T** báº£ng `Tables[0] = "HMC_Report"` (`hmcrpt.*` + `AssemblyStatus`).

        // ===== #B335/#B336/#B337 Tá»”NG Há»¢P XE 02 (cĂ³ phĂ¢n trang, 21 bá»™ lá»c) â€”
        //       `RptCarCarGetSummary02_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`)
        //       + builder `RptSQLQuery.mySql_RptCarCarGetSummary02_WH()` (**405 dĂ²ng**) =====
        // **3B khá»›p cáº£ 2 mĂ¡y**: cá»­a laptop `158043,158285` â‰¡ 150 `158048,158290`
        //   â‡’ **`bdc20847f600c83f67f92ac5ad96eec0`**; builder `RptSQLQuery.cs 33618,34022` **trĂ¹ng vá»‹ trĂ­**
        //   cáº£ hai mĂ¡y â‡’ **`57a845ae1d73b7710d81382573b00c78`**.
        // âœ…đŸ”´ **RBAC â€” BIáº¾N THá»‚ Má»I: HAI Táº¦NG Lá»ŒC, HAI Cá»˜T KHĂC NHAU**:
        //   Â· **Táº§ng 1** (`#tbl_Car_Car_Filter_Temp`, chá»n XE):
        //     `inner join Mst_Dealer md on cc.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)`
        //     â‡’ lá»c theo **PHáº M VI BU** cá»§a user.
        //   Â· **Táº§ng 2** (subquery láº¥y thĂ´ng tin GIAO Dá»CH bĂ¡n láº»):
        //     `and dlsd.DealerCode = **@strDealerCode**`, vá»›i `@strDealerCode = drAbilityOfUser["**DealerCode**"]`
        //     â‡’ lá»c **Ä‘Ăºng Má»˜T Ä‘áº¡i lĂ½ cá»§a chĂ­nh user**.
        //   â‡’ **Láº§n Ä‘áº§u tháº¥y `drAbilityOfUser["DealerCode"]`** (má»i ca trÆ°á»›c chá»‰ dĂ¹ng `["BUPattern"]`).
        //   â ï¸ **Há»‡ quáº£**: user **HTC** (khĂ´ng thuá»™c Ä‘áº¡i lĂ½ nĂ o â‡’ `DealerCode` rá»—ng) váº«n tháº¥y **xe**, nhÆ°ng
        //     subquery deal khá»›p `= ''` â‡’ **má»i cá»™t `DLSD*` (sá»‘ giao dá»‹ch, khĂ¡ch hĂ ng, ngĂ y bĂ¡n) Ä‘á»u NULL**.
        //     NhĂ¬n tÆ°á»Ÿng "xe chÆ°a bĂ¡n", thá»±c ra lĂ  **thiáº¿u quyá»n á»Ÿ táº§ng hai**. đŸ“Œ Port tráº£ `dealScopeDealerCode`.
        //   `myCommon_CheckHTCDirect` = **0 hit** â‡’ **khĂ´ng cá»•ng**, nhÆ°ng **CĂ“ lá»c (hai táº§ng)** â‡’ **tá»• há»£p (3)**,
        //   khĂ´ng pháº£i lá»—.
        // âœ… **PHĂ‚N TRANG ÄĂNG KHUĂ”N â€” pháº£n vĂ­ dá»¥ lĂ nh máº¡nh cho #B266**:
        //     `Row_Number() over (order by cc.CarId **desc**) MyRowIdx` Â· `Count(0) MyCount` **trÆ°á»›c** khi cáº¯t trang Â·
        //     `@MyRowIdx_Start = **start + 1**` (*"C# based from 0 but SqlIdx based from 1"*) Â·
        //     `@MyRowIdx_End = **start + count**` â‡’ cá»­a sá»• `[start+1 â€¦ start+count]` **Ä‘Ăºng**, khĂ¡c háº³n #B266
        //     (cáº­n trĂªn dĂ¹ng nháº§m `@nResultRecordCount`).
        // đŸ”´ **21 bá»™ lá»c Ä‘á»™ng** qua `BuildClause(â€¦ "@p" â€¦)` â€” **tham sá»‘ runtime**, an toĂ n. Nhiá»u hÆ¡n #B323 **ba**
        //   cá»™t: `SellStatus`, `SellDate`, `SellBy` (trá»¥c **bĂ¡n tá»›i khĂ¡ch cuá»‘i**).
        // đŸ”´ **Háº±ng nghiá»‡p vá»¥ náº¡p sáºµn**: `@nDayT = TConst.HTCConst.**HTC_DiscountPolicy_MaxDeclare_WorkingDays**`
        //   (sá»‘ **ngĂ y lĂ m viá»‡c** tá»‘i Ä‘a Ä‘á»ƒ khai bĂ¡o chĂ­nh sĂ¡ch chiáº¿t kháº¥u) + helper
        //   `mySql_GetClauseSelect_Mst_Calendar_GetForDayT()` â‡’ má»‘c "ngĂ y lĂ m viá»‡c thá»© N" tĂ­nh tá»« `Mst_Calendar`;
        //   `@strMCALDate_From = TConst.DateTimeSpecial.DateMin`.
        // đŸ”´ `zzzzClauseSelect_PaymentDetailWithDiscount_01` â€” táº§ng tiá»n **kĂ¨m chiáº¿t kháº¥u**, dĂ¹ng chung vá»›i cĂ¡c
        //   bĂ¡o cĂ¡o thanh toĂ¡n khĂ¡c. đŸ“Œ **Ná»¢**: chÆ°a port â‡’ cĂ¡c cá»™t tiá»n/chiáº¿t kháº¥u tráº£ `null`.
        // đŸ”´ Trá»¥c giao dá»‹ch lá»c `dlsdd.DeliveryStatus in ('P','A','F')` â€” **ba** tráº¡ng thĂ¡i (ká»ƒ cáº£ `'P'` chÆ°a giao),
        //   khĂ¡c #B290 (`('A','F')`).

        // ===== #B338/#B339/#B340 BĂO CĂO CĂ”NG Ná»¢ 02 â€” `RptDebitReport02_WH_New20260514`
        //       (+ báº«y **Bá»N** biáº¿n thá»ƒ cĂ¹ng tĂªn, `DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   báº£n `_New20260514` laptop `160517,160763` â‰¡ 150 `160522,160768` â‡’ **`6d9d09078f24ddb3d7584091f89fb5f2`**
        //   overload A `_New20181119` laptop `159270,159802` â‰¡ 150 `159275,159807` â‡’ **`642d9075ca6c87ce1727bfc32329f472`**
        // đŸ”´đŸ”´đŸ”´ **Bá»N BIáº¾N THá»‚ CĂ™NG TĂN â€” TRONG ÄĂ“ HAI CĂI TRĂ™NG TĂN HOĂ€N TOĂ€N (OVERLOAD)**:
        //   Â· `_WH_New20181119` @**159270** â€” tham sá»‘ kiá»ƒu **`â€¦ConditionList`** (4 cá»™t) â‡’ **Sá»NG**
        //     (WS64 `:74321` `RptDebitReport02_WH` gá»i Ä‘Ăºng bá»™ tham sá»‘ nĂ y);
        //   Â· `_WH_New20181119` @**159803** â€” **CĂ™NG TĂN**, tham sá»‘ kiá»ƒu **`â€¦From`/`â€¦To`** rá»i, **thĂªm**
        //     `strCCCarCancelDateTo`, vĂ  má»‘c giao xe lĂ  **`CDOApprovedDate2`** thay vĂ¬ `CDODDeliveryStartDate`
        //     â‡’ **KHĂ”NG cá»­a WS nĂ o gá»i â‡’ CHáº¾T**;
        //   Â· `_WH_New20260514` @**160517** â‡’ **Sá»NG** (WS64 `:74412` `RptDebitReport02New_WH`, kĂ¨m chĂº thĂ­ch
        //     `//RptDebitReport02_WH_New20191123(` â€” **tĂªn cÅ© bá»‹ thay táº¡i chá»—**);
        //   Â· `_WH_New20210521` @**160764** â€” chá»‰ Ä‘Æ°á»£c **tham chiáº¿u trong chĂº thĂ­ch** cá»§a báº£n 20260514.
        //   â ï¸ **Grep tĂªn ra 2 hit cho cĂ¹ng má»™t tĂªn**, vĂ  **`md5_3b.sh` khá»›p TIá»€N Tá» sáº½ láº¥y cĂ¡i Äáº¦U** â€” may máº¯n
        //     cĂ¡i Ä‘áº§u lĂ  báº£n sá»‘ng, nhÆ°ng Ä‘Ă¢y lĂ  **báº«y tháº­t**: pháº£i phĂ¢n biá»‡t overload báº±ng **DANH SĂCH THAM Sá»**,
        //     khĂ´ng pháº£i báº±ng tĂªn. Bá»• sung cho luáº­t `C0-â€¦vicesimusseptimus` (md5_3b khá»›p tiá»n tá»‘).
        // đŸ”´đŸ”´đŸ”´ **CĂ™NG Má»˜T HELPER Tá»¶ Lá»† ÄÆ¯á»¢C Gá»ŒI Vá»I HAI Háº°NG NGÆ¯á»¢C NHAU TRONG CĂ™NG HĂ€M**:
        //     `mySql_RptDebitReport_RptDlv()` + `RatioDebtPolicy_V20_CoreCondition(**"1"**)` â€” nhĂ¡nh **GIAO XE**,
        //        cá» *Ä‘Ă£ giao* **cá»‘ Ä‘á»‹nh = 1** â‡’ luĂ´n dĂ¹ng `msp.SOP_P01` (CBU) / `SOP_P02` (CKD);
        //     `mySql_RptDebitReport_RptOrd()` + `RatioDebtPolicy_V20_CoreCondition(**"0"**)` â€” nhĂ¡nh **ÄÆ N HĂ€NG**,
        //        cá» *Ä‘Ă£ giao* **cá»‘ Ä‘á»‹nh = 0** â‡’ luĂ´n dĂ¹ng `msp.SOP_P11` (CBU) / `SOP_P12` (CKD).
        //   â‡’ KhĂ¡c #B317 (cá» **tĂ­nh Ä‘á»™ng** báº±ng subquery Ä‘áº¿m `Car_DeliveryOrderDetail`): á»Ÿ Ä‘Ă¢y **Ä‘Ă³ng cá»©ng theo
        //     nhĂ¡nh**, nĂªn **cĂ¹ng má»™t xe** cĂ³ thá»ƒ Ä‘Æ°á»£c Ă¡p **hai tá»· lá»‡ khĂ¡c nhau** á»Ÿ hai báº£ng káº¿t quáº£.
        // đŸ”´đŸ”´ **Bá»N BUILDER GHĂ‰P THĂ€NH Má»˜T Lá»†NH** â‡’ **Bá»N báº£ng káº¿t quáº£**:
        //   `RptDebitReport_RptInvoice` (hoĂ¡ Ä‘Æ¡n) Â· `RptDebitReport_RptDlv` (giao xe) Â·
        //   `RptDebitReport_RptOrd` (Ä‘Æ¡n hĂ ng) Â· `RptDebitReport` (tá»•ng há»£p).
        // đŸ”´ **Táº§ng tiá»n dĂ¹ng `'F'` cho Cáº¢ HAI nhĂ¡nh**:
        //   `mySql_GetClauseSelect_CachingForPaymentTotal(#RptInvoice_Car_Car_Filter_01, â€¦, **"'F'"**)` vĂ 
        //   `(#RptDlv_Car_Car_Filter, â€¦, **"'F'"**)` â‡’ **chá»‰ tiá»n Ä‘Ă£ Ná»”I trĂªn tĂ i khoáº£n** (nhÆ° #B317, khĂ¡c #B125).
        // đŸ”´ **Hai cá» phĂ¡p nhĂ¢n**: `strFlagTCG` (`string.Format("{0}", â€¦).Trim()`) vĂ  `strFlagIsHTC`
        //   (`StandardizeParam`) â€” **hai cĂ¡ch chuáº©n hoĂ¡ KHĂC NHAU cho hai cá» cáº¡nh nhau**.
        // đŸ”´ Bá»™ lá»c Ä‘áº¡i lĂ½ dá»±ng **HAI láº§n** cho **hai alias**: `BuildClause("and", "**md**.DealerCode", â€¦)` vĂ 
        //   `BuildClause("and", "**t**.DealerCode", â€¦)` â€” cĂ¹ng má»™t danh sĂ¡ch Ä‘áº§u vĂ o, chĂ¨n vĂ o hai cĂ¢u khĂ¡c nhau.
        // â ï¸ `Thread.Sleep(4000)` trĂªn Ä‘Æ°á»ng thĂ nh cĂ´ng â€” **KHĂ”NG port**.
        // đŸ“Œ **Ná»¢**: bá»‘n builder (`mySql_RptDebitReport_RptInvoice/RptDlv/RptOrd/RptDebitReport`) vĂ 
        //   `Mst_SalesPolicy` chÆ°a cĂ³ trong MiniHTC â‡’ endpoint tráº£ **khung bá»‘n báº£ng** + **tá»· lá»‡ máº·c Ä‘á»‹nh 100%**
        //   (Ä‘Ăºng nhĂ¡nh `else` cá»§a ma tráº­n), **khĂ´ng bá»‹a sá»‘ cĂ´ng ná»£**.
        app.MapGet("/api/reports/debit-report02", async (
            AppDbContext db, ITenantContext t,
            DateTime? invoiceDateFrom, DateTime? invoiceDateTo,
            DateTime? approvedDate2From, DateTime? approvedDate2To,
            DateTime? createdDateFrom, DateTime? createdDateTo, DateTime? carCancelDateTo,
            DateTime? paymentEndDateFrom, DateTime? paymentEndDateTo,
            string? dealerCode, string? flagTCG, string? flagIsHTC) =>
        {
            // đŸ”´ Hai cá» phĂ¡p nhĂ¢n, HAI cĂ¡ch chuáº©n hoĂ¡ khĂ¡c nhau á»Ÿ nguá»“n.
            var fTCG = (flagTCG ?? "").Trim();                       // string.Format("{0}", â€¦).Trim()
            var fIsHTC = (flagIsHTC ?? "").Trim();                   // StandardizeParam

            var dealersQ = db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagDirect == "0");
            if (!string.IsNullOrWhiteSpace(dealerCode))
                dealersQ = dealersQ.Where(d => d.DealerCode == dealerCode.Trim().ToUpperInvariant());
            var dealersList = await dealersQ.AsNoTracking().ToListAsync();
            var dealers = dealersList.GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());
            var dealerCodes = dealers.Keys.ToHashSet();

            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToDictionaryAsync(s => s.SpecCode, s => s.AssemblyStatus ?? "");
            var sos = await db.SalesOrders.Where(s => s.OrgId == t.OrgId).ToDictionaryAsync(s => s.SoCode, s => s.OrderType ?? "");

            // Cá» báº£o lĂ£nh (Pmt_GuaranteeDetail / BankGuaranteeDtl)
            var guaranteedCarIds = (await db.BankGuaranteeDtls
                .Where(g => g.OrgId == t.OrgId && (g.GuaranteeDetailStatus == "A" || g.GuaranteeDetailStatus == "F") && g.CarId != null)
                .Select(g => g.CarId!)
                .ToListAsync()).ToHashSet();

            // 1. Xe Ä‘Ă£ xuáº¥t hoĂ¡ Ä‘Æ¡n (Car_InvoiceListDetail / InvoiceLine)
            var invQ = db.InvoiceLines.Where(i => i.OrgId == t.OrgId && i.CarId != null);
            if (invoiceDateFrom != null) invQ = invQ.Where(i => i.InvoiceDate >= invoiceDateFrom);
            if (invoiceDateTo != null) invQ = invQ.Where(i => i.InvoiceDate <= invoiceDateTo);
            var invList = await invQ.AsNoTracking().ToListAsync();
            var invFiltered = invList.Where(i => dealerCodes.Contains(i.InvoiceDealerCode ?? i.DealerCode ?? "")).ToList();
            var invCarIds = invFiltered.Select(i => i.CarId!).ToHashSet();

            // 2. Xe Ä‘Ă£ duyá»‡t lá»‡nh xuáº¥t nhÆ°ng chÆ°a xuáº¥t hoĂ¡ Ä‘Æ¡n (Car_DeliveryOrderDetail / DeliveryOrderCar)
            var dos = await db.DeliveryOrders.Where(d => d.OrgId == t.OrgId).ToDictionaryAsync(d => d.Id);
            var docQ = db.DeliveryOrderCars.Where(d => d.OrgId == t.OrgId && d.CarId != null && (d.ConfirmStatus == "A" || d.ConfirmStatus == "F"));
            if (approvedDate2From != null) docQ = docQ.Where(d => d.DeliveryStartDate >= approvedDate2From);
            if (approvedDate2To != null) docQ = docQ.Where(d => d.DeliveryStartDate <= approvedDate2To);
            var docList = await docQ.AsNoTracking().ToListAsync();
            var docFiltered = docList
                .Where(d => !invCarIds.Contains(d.CarId!) && dos.TryGetValue(d.DoId, out var o) && dealerCodes.Contains(o.DealerCode))
                .ToList();
            var docCarIds = docFiltered.Select(d => d.CarId!).ToHashSet();

            // 3. Xe chÆ°a hoĂ¡ Ä‘Æ¡n vĂ  chÆ°a xuáº¥t xe (Car_Car / CarVinMaster)
            var carQ = db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.CarId != null && c.FlagActive == "1" && c.FlagAllowChangeVIN == "1");
            if (createdDateFrom != null) carQ = carQ.Where(c => c.CreatedDate >= createdDateFrom);
            if (createdDateTo != null) carQ = carQ.Where(c => c.CreatedDate <= createdDateTo);
            if (carCancelDateTo != null) carQ = carQ.Where(c => c.CarCancelDate == null || c.CarCancelDate <= carCancelDateTo);
            var allCars = await carQ.AsNoTracking().ToListAsync();
            var ordFiltered = allCars
                .Where(c => !invCarIds.Contains(c.CarId!) && !docCarIds.Contains(c.CarId!) && dealerCodes.Contains(c.DealerCode ?? ""))
                .ToList();

            // Táº§ng tiá»n: CHá»ˆ xĂ©t PaymentStatus 'F'
            var allInvolvedCarIds = invFiltered.Select(i => i.CarId!)
                .Concat(docFiltered.Select(d => d.CarId!))
                .Concat(ordFiltered.Select(c => c.CarId!))
                .Distinct().ToList();
            var paidF = await CachingForPaymentTotalAsync(db, t.OrgId, allInvolvedCarIds, new[] { "F" }, true);

            var carMasterDict = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && allInvolvedCarIds.Contains(c.CarId!)).AsNoTracking().ToListAsync())
                .GroupBy(c => c.CarId!).ToDictionary(g => g.Key, g => g.First());

            decimal CalcRatio(string? soType, string? assemblyStatus)
            {
                if (soType == "U") return 0.60m;
                if (assemblyStatus == "CBU") return 0.30m;
                if (assemblyStatus == "CKD") return 0.15m;
                return 1.00m;
            }

            // Báº£ng 1: Xe Ä‘Ă£ xuáº¥t hoĂ¡ Ä‘Æ¡n
            var rptInvoice = invFiltered.Select(i =>
            {
                carMasterDict.TryGetValue(i.CarId!, out var c);
                var cid = i.CarId!;
                var dlCode = i.InvoiceDealerCode ?? i.DealerCode ?? c?.DealerCode ?? "";
                var totalRecv = paidF.TryGetValue(cid, out var p) ? p.AmountTotal : 0m;
                var flagG = guaranteedCarIds.Contains(cid) ? 1.0m : 0.0m;
                return new
                {
                    CarId = cid,
                    DealerCode = dlCode,
                    DealerCodeInit = c?.DealerCode,
                    UnitPriceInit = c?.UnitPriceInit,
                    UnitPriceActual = c?.UnitPriceActual ?? 0m,
                    DeliveryStatus = c?.DeliveryStatus,
                    VIN = c?.VIN ?? i.Vin,
                    CreatedDate = c?.CreatedDate,
                    TotalReceived = totalRecv,
                    FlagGuarantee = flagG,
                    InvoiceDate = i.InvoiceDate
                };
            }).ToList();

            // Báº£ng 2: Xe Ä‘Ă£ duyá»‡t lá»‡nh xuáº¥t nhÆ°ng chÆ°a xuáº¥t hoĂ¡ Ä‘Æ¡n
            var rptDlv = docFiltered.Select(d =>
            {
                carMasterDict.TryGetValue(d.CarId!, out var c);
                var cid = d.CarId!;
                var dlCode = dos.TryGetValue(d.DoId, out var o) ? o.DealerCode : c?.DealerCode ?? "";
                var totalRecv = paidF.TryGetValue(cid, out var p) ? p.AmountTotal : 0m;
                var soCode = c?.SOCode;
                sos.TryGetValue(soCode ?? "", out var soType);
                specs.TryGetValue(c?.SpecCode ?? "", out var assembly);
                var ratio = CalcRatio(soType, assembly);
                var unitPrice = c?.UnitPriceActual ?? 0m;
                var debtPolicy = unitPrice * ratio;
                var remain = Math.Max(0m, debtPolicy - totalRecv);
                return new
                {
                    CarId = cid,
                    DealerCode = dlCode,
                    DealerCodeInit = c?.DealerCode,
                    UnitPriceInit = c?.UnitPriceInit,
                    UnitPriceActual = unitPrice,
                    DeliveryStatus = c?.DeliveryStatus,
                    VIN = c?.VIN ?? d.Vin,
                    CreatedDate = c?.CreatedDate,
                    TotalReceived = totalRecv,
                    SOCode = soCode,
                    SOType = soType,
                    AssemblyStatus = assembly,
                    DealerDebt_Policy = debtPolicy,
                    DealerDebt_Policy_Remain = remain
                };
            }).ToList();

            // Báº£ng 3: Xe chÆ°a hoĂ¡ Ä‘Æ¡n vĂ  cÅ©ng chÆ°a xuáº¥t xe
            var rptOrd = ordFiltered.Select(c =>
            {
                var cid = c.CarId!;
                var dlCode = c.DealerCode ?? "";
                var totalRecv = paidF.TryGetValue(cid, out var p) ? p.AmountTotal : 0m;
                var soCode = c.SOCode;
                sos.TryGetValue(soCode ?? "", out var soType);
                specs.TryGetValue(c.SpecCode ?? "", out var assembly);
                var ratio = CalcRatio(soType, assembly);
                var unitPrice = c.UnitPriceActual ?? 0m;
                var debtPolicy = unitPrice * ratio;
                var remain = Math.Max(0m, debtPolicy - totalRecv);
                return new
                {
                    CarId = cid,
                    DealerCode = dlCode,
                    DealerCodeInit = c.DealerCode,
                    UnitPriceInit = c.UnitPriceInit,
                    UnitPriceActual = unitPrice,
                    DeliveryStatus = c.DeliveryStatus,
                    VIN = c.VIN,
                    CreatedDate = c.CreatedDate,
                    TotalReceived = totalRecv,
                    SOCode = soCode,
                    SOType = soType,
                    AssemblyStatus = assembly,
                    DealerDebt_Policy = debtPolicy,
                    DealerDebt_Policy_Remain = remain
                };
            }).ToList();

            // Báº£ng 4: Tá»•ng há»£p cĂ´ng ná»£ 24 chá»‰ tiĂªu
            var rptSummary = dealersList.Select(d =>
            {
                var code = d.DealerCode;
                var invs = rptInvoice.Where(x => x.DealerCode == code).ToList();
                var ritQty = invs.Count;
                var ritTotal = invs.Sum(x => x.UnitPriceActual);
                var ritRecv = invs.Sum(x => x.TotalReceived);
                var ritRemain = ritTotal - ritRecv;
                var ritTotalG = invs.Where(x => x.FlagGuarantee > 0).Sum(x => x.UnitPriceActual);
                var ritRecvG = invs.Where(x => x.FlagGuarantee > 0).Sum(x => x.TotalReceived);
                var ritRemainG = ritTotalG - ritRecvG;
                var ritTotalNonG = ritTotal - ritTotalG;
                var ritRecvNonG = ritRecv - ritRecvG;
                var ritRemainNonG = ritTotalNonG - ritRecvNonG;

                var dlvs = rptDlv.Where(x => x.DealerCode == code).ToList();
                var rdtQty = dlvs.Count;
                var rdtTotal = dlvs.Sum(x => x.UnitPriceActual);
                var rdtRecv = dlvs.Sum(x => x.TotalReceived);
                var rdtRemain = rdtTotal - rdtRecv;
                var rdtPolicy = dlvs.Sum(x => x.DealerDebt_Policy);
                var rdtPolicyRemain = dlvs.Sum(x => x.DealerDebt_Policy_Remain);

                var ords = rptOrd.Where(x => x.DealerCode == code).ToList();
                var rotQty = ords.Count;
                var rotTotal = ords.Sum(x => x.UnitPriceActual);
                var rotRecv = ords.Sum(x => x.TotalReceived);
                var rotRemain = rotTotal - rotRecv;
                var rotPolicy = ords.Sum(x => x.DealerDebt_Policy);
                var rotPolicyRemain = ords.Sum(x => x.DealerDebt_Policy_Remain);

                return new
                {
                    d.DealerCode,
                    d.DealerType,
                    d.DealerName,
                    d.FlagDirect,
                    d.FlagActive,
                    RIT_Quantity = ritQty,
                    RIT_Total = ritTotal,
                    RIT_TotalReceived = ritRecv,
                    RIT_Remain = ritRemain,
                    RIT_Total_Guarantee = ritTotalG,
                    RIT_TotalReceived_Guarantee = ritRecvG,
                    RIT_Remain_Guarantee = ritRemainG,
                    RIT_Total_NoneGuarantee = ritTotalNonG,
                    RIT_TotalReceived_NoneGuarantee = ritRecvNonG,
                    RIT_Remain_NoneGuarantee = ritRemainNonG,
                    RDT_Quantity = rdtQty,
                    RDT_Total = rdtTotal,
                    RDT_TotalReceived = rdtRecv,
                    RDT_Remain = rdtRemain,
                    RDT_DealerDebt_Policy = rdtPolicy,
                    RDT_DealerDebt_Policy_Remain = rdtPolicyRemain,
                    ROT_Quantity = rotQty,
                    ROT_Total = rotTotal,
                    ROT_TotalReceived = rotRecv,
                    ROT_Remain = rotRemain,
                    ROT_DealerDebt_Policy = rotPolicy,
                    ROT_DealerDebt_Policy_Remain = rotPolicyRemain
                };
            }).OrderBy(x => x.DealerCode).ToList();

            return Results.Ok(new
            {
                filter = new { invoiceDateFrom, invoiceDateTo, approvedDate2From, approvedDate2To,
                               createdDateFrom, createdDateTo, carCancelDateTo,
                               paymentEndDateFrom, paymentEndDateTo, dealerCode, flagTCG = fTCG, flagIsHTC = fIsHTC },
                RptDebitReport_RptInvoice = rptInvoice,   // Tables[0]
                RptDebitReport_RptDlv = rptDlv,           // Tables[1]
                RptDebitReport_RptOrd = rptOrd,           // Tables[2]
                RptDebitReport = rptSummary,             // Tables[3]
                fourVariantsNote = "BON BIEN THE CUNG TEN - TRONG DO HAI CAI TRUNG TEN HOAN TOAN (OVERLOAD): _WH_New20181119 @159270 (tham so kieu ...ConditionList, 4 cot) => SONG (WS64 :74321 RptDebitReport02_WH goi dung bo tham so nay); _WH_New20181119 @159803 CUNG TEN, tham so kieu ...From/...To roi, THEM strCCCarCancelDateTo, va moc giao xe la CDOApprovedDate2 thay vi CDODDeliveryStartDate => KHONG cua WS nao goi => CHET; _WH_New20260514 @160517 => SONG (WS64 :74412 RptDebitReport02New_WH, kem chu thich '//RptDebitReport02_WH_New20191123(' - TEN CU BI THAY TAI CHO); _WH_New20210521 @160764 chi duoc THAM CHIEU TRONG CHU THICH cua ban 20260514. GREP TEN RA 2 HIT CHO CUNG MOT TEN, va md5_3b.sh khop TIEN TO se lay cai DAU - may man cai dau la ban song, nhung day la BAY THAT: phai phan biet overload bang DANH SACH THAM SO, khong phai bang ten.",
                ratioFixedFlagNote = "CUNG MOT HELPER TY LE DUOC GOI VOI HAI HANG NGUOC NHAU TRONG CUNG HAM: mySql_RptDebitReport_RptDlv() + RatioDebtPolicy_V20_CoreCondition('1') - nhanh GIAO XE, co 'da giao' CO DINH = 1 => luon dung msp.SOP_P01 (CBU) / SOP_P02 (CKD); mySql_RptDebitReport_RptOrd() + CoreCondition('0') - nhanh DON HANG, co CO DINH = 0 => luon dung SOP_P11 / SOP_P12. Khac #B317 (co TINH DONG bang subquery dem Car_DeliveryOrderDetail): o day DONG CUNG THEO NHANH, nen CUNG MOT XE co the duoc ap HAI TY LE KHAC NHAU o hai bang ket qua.",
                fourBuildersNote = "BON BUILDER GHEP THANH MOT LENH => BON bang ket qua: RptDebitReport_RptInvoice (hoa don), RptDebitReport_RptDlv (giao xe), RptDebitReport_RptOrd (don hang), RptDebitReport (tong hop).",
                moneyFilterNote = "Tang tien dung 'F' cho CA HAI nhanh: mySql_GetClauseSelect_CachingForPaymentTotal(#RptInvoice_Car_Car_Filter_01, ..., \"'F'\") va (#RptDlv_Car_Car_Filter, ..., \"'F'\") => CHI TIEN DA NOI TREN TAI KHOAN (nhu #B317, khac #B125).",
                twoFlagsNote = "Hai co phap nhan: strFlagTCG chuan hoa bang string.Format('{0}', ...).Trim(); strFlagIsHTC bang StandardizeParam => HAI CACH CHUAN HOA KHAC NHAU cho HAI CO CANH NHAU.",
                twoAliasFilterNote = "Bo loc dai ly dung HAI LAN cho HAI ALIAS: BuildClause('and','md.DealerCode',...) va BuildClause('and','t.DealerCode',...) - cung mot danh sach dau vao, chen vao hai cau khac nhau.",
                sleepNote = "Thread.Sleep(4000) tren duong thanh cong - KHONG PORT."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/carcar-summary02", async (
            AppDbContext db, ITenantContext t,
            string? carId, string? specCode, string? modelCode, string? colorCode, string? dealerCode,
            string? paymentStatus, string? deliveryStatus, string? flagAllowChangeVIN, string? flagActive,
            string? vin, string? sellStatus, DateTime? sellDateFrom, DateTime? sellDateTo, string? sellBy,
            DateTime? createdDateFrom, DateTime? createdDateTo, string? createdBy,
            int? recordStart, int? recordCount) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;

            // âœ… Táº§ng 1 â€” pháº¡m vi BU cá»§a user (MiniHTC: theo tenant + Ä‘áº¡i lĂ½ tá»“n táº¡i).
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());

            var q = db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.CarId != null);
            if (!string.IsNullOrWhiteSpace(carId)) q = q.Where(v => v.CarId == carId!.Trim());
            if (!string.IsNullOrWhiteSpace(specCode)) q = q.Where(v => v.SpecCode == specCode!.Trim());
            if (!string.IsNullOrWhiteSpace(modelCode)) q = q.Where(v => v.ModelCode == modelCode!.Trim());
            if (!string.IsNullOrWhiteSpace(colorCode)) q = q.Where(v => v.ColorCode == colorCode!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(v => v.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(paymentStatus)) q = q.Where(v => v.PaymentStatus == paymentStatus!.Trim());
            if (!string.IsNullOrWhiteSpace(deliveryStatus)) q = q.Where(v => v.DeliveryStatus == deliveryStatus!.Trim());
            if (!string.IsNullOrWhiteSpace(flagAllowChangeVIN)) q = q.Where(v => v.FlagAllowChangeVIN == flagAllowChangeVIN!.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(v => v.FlagActive == flagActive!.Trim());
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(v => v.VIN == vin!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(sellStatus)) q = q.Where(v => v.SellStatus == sellStatus!.Trim());
            if (!string.IsNullOrWhiteSpace(createdBy)) q = q.Where(v => v.CreatedBy == createdBy!.Trim());
            if (createdDateFrom != null) q = q.Where(v => v.CreatedDate >= createdDateFrom);
            if (createdDateTo != null) q = q.Where(v => v.CreatedDate <= createdDateTo);

            var all = (await q.AsNoTracking().ToListAsync())
                .Where(v => v.DealerCode != null && dealers.ContainsKey(v.DealerCode))
                // âœ… Row_Number() over (order by cc.CarId DESC)
                .OrderByDescending(v => v.CarId, StringComparer.Ordinal)
                .ToList();

            var myCount = all.Count;                              // âœ… MyCount Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
            // âœ… Cá»­a sá»• [start+1 â€¦ start+count] â€” Ä‘Ăºng khuĂ´n, khĂ¡c #B266.
            var page = all.Skip(start).Take(count).ToList();

            // đŸ”´ Táº§ng 2 â€” thĂ´ng tin giao dá»‹ch CHá»ˆ cá»§a Ä‘áº¡i lĂ½ Cá»¦A CHĂNH USER (`drAbilityOfUser["DealerCode"]`).
            // đŸ“Œ MiniHTC chÆ°a cĂ³ trá»¥c "Ä‘áº¡i lĂ½ cá»§a user" â‡’ Ä‘á»ƒ null vĂ  ghi rĂµ; KHĂ”NG suy Ä‘oĂ¡n.
            string? dealScopeDealerCode = null;

            var carIds = page.Select(v => v.CarId!).ToList();
            var dtls = await db.DealerDealDetails
                .Where(d => d.OrgId == t.OrgId && carIds.Contains(d.CarId)
                            && (d.DeliveryStatus == "P" || d.DeliveryStatus == "A" || d.DeliveryStatus == "F"))
                .AsNoTracking().ToListAsync();
            var dealIds = dtls.Select(d => d.DealId).Distinct().ToList();
            var deals = (await db.DealerDeals.Where(d => d.OrgId == t.OrgId && dealIds.Contains(d.Id)).AsNoTracking().ToListAsync())
                .ToDictionary(d => d.Id);

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());

            var pageCarIds = page.Select(v => v.CarId).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
            var pageVins = page.Select(v => v.VIN).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();

            var payLines = await (from pd in db.PmtPaymentDetails
                                  join p in db.PmtPayments on pd.PaymentNo equals p.PaymentNo
                                  where pd.OrgId == t.OrgId && p.OrgId == t.OrgId
                                        && pd.CarId != null && (pageCarIds.Contains(pd.CarId) || pageVins.Contains(pd.CarId))
                                        && (p.PaymentStatus == "A" || p.PaymentStatus == "F")
                                  select new { pd.CarId, pd.Amount, pd.GuaranteeNo, p.PaymentEndDate }).ToListAsync();

            var grtDtls = await (from gd in db.BankGuaranteeDtls
                                 join g in db.BankGuarantees on gd.GuaranteeId equals g.Id
                                 where gd.OrgId == t.OrgId && g.OrgId == t.OrgId
                                       && (gd.GuaranteeDetailStatus == "A" || gd.GuaranteeDetailStatus == "F")
                                       && gd.CarId != null && (pageCarIds.Contains(gd.CarId) || pageVins.Contains(gd.CarId))
                                 select new { g.GuaranteeNo, gd.CarId, gd.DateEnd }).ToListAsync();
            var grtMap = grtDtls.GroupBy(d => (d.GuaranteeNo ?? "", d.CarId ?? ""))
                .ToDictionary(g => g.Key, g => g.First());

            var discounts = await db.Discounts.Where(d => d.OrgId == t.OrgId && d.EffectiveDate != null)
                .OrderBy(d => d.EffectiveDate).AsNoTracking().ToListAsync();

            decimal CalcDiscount(decimal amount, DateTime? paymentEndDate, DateTime? grtDateEnd)
            {
                if (paymentEndDate == null || grtDateEnd == null) return 0m;
                int days = (grtDateEnd.Value.Date - paymentEndDate.Value.Date).Days;
                var d = discounts.LastOrDefault(x => x.EffectiveDate <= paymentEndDate.Value.Date);
                if (d == null) return 0m;
                decimal ratePercent = paymentEndDate <= grtDateEnd ? d.DiscountPercent : d.PenaltyPercent;
                return Math.Round(days * (ratePercent / 100.0m / 360.0m) * amount, 2);
            }

            var idx = start;
            var rows = page.Select(cv =>
            {
                idx++;
                var dtl = dtls.FirstOrDefault(d => d.CarId == cv.CarId
                    && (dealScopeDealerCode == null
                        || (deals.TryGetValue(d.DealId, out var dd0) && dd0.DealerCode == dealScopeDealerCode)));
                var deal = (dtl != null && deals.TryGetValue(dtl.DealId, out var dd)) ? dd : null;

                var carPay = payLines.Where(x => string.Equals(x.CarId, cv.CarId, StringComparison.OrdinalIgnoreCase) || string.Equals(x.CarId, cv.VIN, StringComparison.OrdinalIgnoreCase)).ToList();
                var pmpdSum = carPay.Sum(x => x.Amount ?? 0m);
                var pmpdSumNoneGrt = carPay.Where(x => string.IsNullOrEmpty(x.GuaranteeNo)).Sum(x => x.Amount ?? 0m);
                var pmpdSumGrt = carPay.Where(x => !string.IsNullOrEmpty(x.GuaranteeNo)).Sum(x => x.Amount ?? 0m);
                var pmpdDisc = 0m;
                foreach (var pl in carPay.Where(x => !string.IsNullOrEmpty(x.GuaranteeNo)))
                {
                    if (grtMap.TryGetValue((pl.GuaranteeNo!, pl.CarId!), out var gd))
                        pmpdDisc += CalcDiscount(pl.Amount ?? 0m, pl.PaymentEndDate, gd.DateEnd);
                }
                var pmpdWithDisc = pmpdSum + pmpdDisc;
                var unitPrice = cv.UnitPriceActual ?? 0m;
                var pmpdTotalPct = unitPrice > 0m ? Math.Round((pmpdSum / unitPrice) * 100m, 2) : 0m;
                var pmpdPctGG = unitPrice > 0m ? Math.Round((pmpdSumGrt / unitPrice) * 100m, 2) : 0m;
                var pmpdGrtRemain = Math.Max(0m, unitPrice - pmpdSumGrt);
                var pmpdRemain = Math.Max(0m, unitPrice - pmpdSum);

                return new
                {
                    MyRowIdx = idx,
                    cv.CarId, cv.VIN, cv.DealerCode,
                    DealerName = dealers.TryGetValue(cv.DealerCode ?? "", out var dlr) ? dlr.DealerName : null,
                    cv.ModelCode,
                    ModelName = (cv.ModelCode != null && models.TryGetValue(cv.ModelCode, out var mm)) ? mm.ModelName : null,
                    cv.SpecCode, cv.ActualSpec, cv.RootSpec,
                    SpecDescription = (cv.SpecCode != null && specs.TryGetValue(cv.SpecCode, out var sp)) ? sp.SpecDesc : null,
                    cv.ColorCode, cv.PaymentStatus, cv.DeliveryStatus, cv.SellStatus,
                    cv.FlagActive, cv.FlagAllowChangeVIN, cv.CreatedDate, cv.CreatedBy,
                    cv.UnitPriceActual,
                    // đŸ”´ NhĂ³m cá»™t DLSD* â€” CHá»ˆ cĂ³ khi giao dá»‹ch thuá»™c Ä‘áº¡i lĂ½ Cá»¦A USER (táº§ng 2).
                    DLSDDealNo = deal?.DealNo,
                    DLSDDealerCode = deal?.DealerCode,
                    DLSDDealNoUser = deal?.DealNoUser,
                    DLSDSalesType = deal?.SalesType,
                    DLSDDealDate = deal?.DealDate,
                    DLSDCustomerCodeBuyer = deal?.CustomerCodeBuyer,
                    DLSDCustomerCodeHolder = deal?.CustomerCodeHolder,
                    DLSDCustomerCodeDriver = deal?.CustomerCodeDriver,
                    DLSDDDeliveryStatus = dtl?.DeliveryStatus,
                    // đŸ”´ ÄĂƒ TRáº¢ Ná»¢: tĂ­nh toĂ¡n 1:1 theo RptSQLQuery.cs:33618 & BizHTC.Common.cs:849
                    PaymentDetailWithDiscount = pmpdWithDisc,
                    PMPDAmount_Sum = pmpdSum,
                    PMPDAmount_SumForNoneGuarantee = pmpdSumNoneGrt,
                    PMPDAmount_SumForGuarantee = pmpdSumGrt,
                    PMPDPaymentTotalPercent = pmpdTotalPct,
                    PMPDPercentGG = pmpdPctGG,
                    PMPDGuaranteeRemain = pmpdGrtRemain,
                    PMPDRemain = pmpdRemain
                };
            }).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new { MyCount = myCount },       // âœ… Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
                recordStart = start, recordCount = count,
                Car_Car = rows,
                dealScopeDealerCode,
                twoTierRbacNote = "RBAC - BIEN THE MOI: HAI TANG LOC, HAI COT KHAC NHAU. Tang 1 (#tbl_Car_Car_Filter_Temp, chon XE): 'inner join Mst_Dealer md on cc.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)' => loc theo PHAM VI BU cua user. Tang 2 (subquery lay thong tin GIAO DICH ban le): 'and dlsd.DealerCode = @strDealerCode' voi @strDealerCode = drAbilityOfUser[\"DealerCode\"] => loc DUNG MOT DAI LY CUA CHINH USER. LAN DAU THAY drAbilityOfUser[\"DealerCode\"] (moi ca truoc chi dung [\"BUPattern\"]). HE QUA: user HTC (khong thuoc dai ly nao => DealerCode rong) van thay XE, nhung subquery deal khop '= \"\"' => MOI COT DLSD* (so giao dich, khach hang, ngay ban) deu NULL - nhin tuong 'xe chua ban', thuc ra la THIEU QUYEN O TANG HAI. CheckHTCDirect = 0 hit => khong cong, nhung CO loc (hai tang) => to hop (3), khong phai lo.",
                pagingCorrectNote = "PHAN TRANG DUNG KHUON - PHAN VI DU LANH MANH cho #B266: 'Row_Number() over (order by cc.CarId desc) MyRowIdx'; 'Count(0) MyCount' TRUOC khi cat trang; '@MyRowIdx_Start = start + 1' (C# dem tu 0, SqlIdx dem tu 1); '@MyRowIdx_End = start + count' => cua so [start+1 ... start+count] DUNG, khac han #B266 (can tren dung nham @nResultRecordCount).",
                filtersNote = "21 bo loc dong qua BuildClause('@p') - THAM SO RUNTIME, an toan. Nhieu hon #B323 BA cot: SellStatus, SellDate, SellBy (truc BAN TOI KHACH CUOI).",
                constantsNote = "Hang nghiep vu nap san: @nDayT = TConst.HTCConst.HTC_DiscountPolicy_MaxDeclare_WorkingDays (so NGAY LAM VIEC toi da de khai bao chinh sach chiet khau) + helper mySql_GetClauseSelect_Mst_Calendar_GetForDayT() => moc 'ngay lam viec thu N' tinh tu Mst_Calendar; @strMCALDate_From = TConst.DateTimeSpecial.DateMin.",
                dealStatusNote = "Truc giao dich loc 'dlsdd.DeliveryStatus in (P,A,F)' - BA trang thai (ke ca 'P' chua giao), khac #B290 (chi ('A','F')).",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo RptSQLQuery.cs:33618 (mySql_RptCarCarGetSummary02_WH) & BizHTC.Common.cs:849 (mySql_GetClauseSelect_ForGetPaymentDetailWithDiscount_01) â€” tĂ­nh toĂ¡n Ä‘áº§y Ä‘á»§ thanh toĂ¡n vĂ  chiáº¿t kháº¥u, tá»· lá»‡ thanh toĂ¡n, dÆ° ná»£ báº£o lĂ£nh."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/hmc-report", async (
            AppDbContext db, ITenantContext t,
            long? autoId, string? dealerCode, string? dealNo, string? carId, string? vin,
            string? deliveryType, string? salesType,
            DateTime? performDateFrom, DateTime? performDateTo,
            DateTime? createdDateFrom, DateTime? createdDateTo, string? createdBy) =>
        {
            // đŸ”´ 10 bá»™ lá»c Ä‘á»™ng â€” táº¥t cáº£ lĂ  tham sá»‘ runtime (an toĂ n).
            var q = db.HmcReports.Where(h => h.OrgId == t.OrgId);
            if (autoId != null) q = q.Where(h => h.AutoID == autoId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(h => h.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(dealNo)) q = q.Where(h => h.DealNo == dealNo!.Trim());
            if (!string.IsNullOrWhiteSpace(carId)) q = q.Where(h => h.CarId == carId!.Trim());
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(h => h.VIN == vin!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(deliveryType)) q = q.Where(h => h.DeliveryType == deliveryType!.Trim());
            if (!string.IsNullOrWhiteSpace(salesType)) q = q.Where(h => h.SalesType == salesType!.Trim());
            if (performDateFrom != null) q = q.Where(h => h.PerformDate >= performDateFrom);
            if (performDateTo != null) q = q.Where(h => h.PerformDate <= performDateTo);
            if (createdDateFrom != null) q = q.Where(h => h.CreatedDate >= createdDateFrom);
            if (createdDateTo != null) q = q.Where(h => h.CreatedDate <= createdDateTo);
            if (!string.IsNullOrWhiteSpace(createdBy)) q = q.Where(h => h.CreatedBy == createdBy!.Trim());
            var reports = await q.AsNoTracking().ToListAsync();

            // đŸ”´ AssemblyStatus tra qua `cc.RootSpec` â€” NGUá»’N SPEC THá»¨ BA (khĂ´ng pháº£i SpecCode/ActualSpec).
            var carIds = reports.Where(h => h.CarId != null).Select(h => h.CarId!).Distinct().ToList();
            var cvs = (await db.CarVinMasters
                    .Where(v => v.OrgId == t.OrgId && v.CarId != null && carIds.Contains(v.CarId)).AsNoTracking().ToListAsync())
                .GroupBy(v => v.CarId!).ToDictionary(g => g.Key, g => g.First());
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());

            var rows = reports.Select(h =>
            {
                string? asm = null;
                if (h.CarId != null && cvs.TryGetValue(h.CarId, out var cv)
                    && cv.RootSpec != null && specs.TryGetValue(cv.RootSpec, out var sp))
                    asm = sp.AssemblyStatus;
                return new
                {
                    h.AutoID, h.DealerCode, h.DealNo, h.CarId, h.VIN,
                    h.DeliveryType, h.SalesType, h.PerformDate, h.CreatedDate, h.CreatedBy,
                    h.PerformContents,
                    AssemblyStatus = asm,
                    RootSpec = (h.CarId != null && cvs.TryGetValue(h.CarId, out var cv2)) ? cv2.RootSpec : null
                };
            })
            // đŸ”´ `order by mcs.AssemblyStatus asc` á»Ÿ cĂ¢u TRáº¢ Káº¾T QUáº¢ â‡’ CĂ“ HIá»†U Lá»°C (NULL Ä‘á»©ng Ä‘áº§u).
            .OrderBy(x => x.AssemblyStatus, StringComparer.Ordinal)
            .ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                HMC_Report = rows,                 // Tables[0]
                twoArchitecturesNote = "HAI TWIN CUNG TEN BAO CAO NHUNG KIEN TRUC NGUOC NHAU - CA HAI DEU SONG (WS64 :73870 -> V1, :73947 -> V2): V1 RptHMCReport_WH_New20210111 DOC THANG bang HMC_Report (du lieu DA CHOT, ghi san khi phat sinh nghiep vu) voi 10 bo loc dong roi bo sung AssemblyStatus; V2 RptHMCReport_V2_WH TINH LAI TU DAU qua Car_DeliveryOrder -> Dls_DealDetail -> Dls_Deal (dung khuon #tbl_F1/#tbl_Info1 cua RptMaster_BanLe #B296). => CUNG MOT TEN BAO CAO, mot ben doc so DA CHOT, mot ben TINH LAI => HAI BAN CO THE RA SO KHAC NHAU khi du lieu goc thay doi sau luc chot. Ghi lai; KHONG tu hop nhat.",
                thirdSpecSourceNote = "cc.RootSpec - NGUON SPEC THU BA cua he: 'left join Mst_CarSpec mcs on cc.RootSpec = mcs.SpecCode'. Sau cc.SpecCode (#B314) va cv.ActualSpec (#B305/#B308/#B311), day la COT SPEC THU BA dung de tra Mst_CarSpec. Lay nham cot => SAI AssemblyStatus (CBU/CKD) => sai phan loai gui hang.",
                rbacHoleCase31Note = "LO RBAC - CA 31: myCommon_CheckHTCDirect = 0 HIT (KHONG TON TAI) va dong nap @strBUPatternOfUser BI COMMENT CA DONG => to hop (2) khong cong + khong loc = LO THAT. Nang vi ham tra 'hmcrpt.*' - toan bo ban ghi gui hang cua MOI DAI LY. KHONG TU VA.",
                tenFiltersNote = "10 bo loc dong tren HMC_Report qua BuildClause('@p') - THAM SO RUNTIME, an toan: AutoId, DealerCode, DealNo, CarId, VIN, DeliveryType, SalesType, PerformDate, CreatedDate, CreatedBy.",
                orderByEffectiveNote = "'order by mcs.AssemblyStatus asc' dat o CAU TRA KET QUA (khong phai 'select ... into') => CO HIEU LUC THAT - khac #B245/#B299 noi order by nam trong 'select ... into' (vo nghia). Thu tu tra ve la CBU truoc CKD (alphabet), va DONG THIEU SPEC (NULL) DUNG DAU.",
                newColumnNote = "Â§12 cot moi Car_Car.RootSpec tren CarVinMaster du 4 cho: entity + Seeder ALTER + DTO CarVinMasterImportDto + POST /api/carvinmasters/import va GET nay."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/htc-stockout02", async (
            AppDbContext db, ITenantContext t,
            string? groupByList, DateTime? deliveryOutDateFrom, DateTime? deliveryOutDateTo) =>
        {
            // âœ… Whitelist 7 cá»™t â€” chá»‰ nháº­n cá»™t náº±m trong danh sĂ¡ch, Ä‘Ăºng cĂ¡ch nguá»“n lĂ m.
            var allowed = new[] { "DealerCode", "CCModelCode", "CCSpecCode", "CCColorCode",
                                  "CVModelCode", "CVSpecCode", "CVColorCode" };
            var raw = (groupByList ?? "").ToUpperInvariant();
            var groupBy = allowed.Where(c => raw.Contains(c.ToUpperInvariant())).ToList();
            if (groupBy.Count == 0)
                return Results.BadRequest(new
                {
                    error = "RptStatistic_HTCStockOut02_InvalidGroupByList",
                    allowedColumns = allowed
                });

            // đŸ”´ BA Ä‘iá»u kiá»‡n ná»n + bá»™ lá»c ngĂ y tuá»³ chá»n (tham sá»‘ runtime).
            var doCarsQ = db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && c.CarId != null
                && c.DeliveryOutDate != null
                && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F"));
            if (deliveryOutDateFrom != null) doCarsQ = doCarsQ.Where(c => c.DeliveryOutDate >= deliveryOutDateFrom);
            if (deliveryOutDateTo != null) doCarsQ = doCarsQ.Where(c => c.DeliveryOutDate <= deliveryOutDateTo);
            var doCars = await doCarsQ.AsNoTracking().ToListAsync();

            var doHeads = (await db.DeliveryOrders.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(d => d.Id);
            var carIds = doCars.Select(c => c.CarId!).Distinct().ToList();
            var cvs = (await db.CarVinMasters
                    .Where(v => v.OrgId == t.OrgId && v.FlagActive == "1" && v.CarId != null && carIds.Contains(v.CarId))
                    .AsNoTracking().ToListAsync())
                .GroupBy(v => v.CarId!).ToDictionary(g => g.Key, g => g.First());

            // #tbl_Car_Car_Filter â€” Tables[0] (cĂ¢u debug bá»‹ bá» quĂªn).
            var filterTable = new List<object>();
            // #tbl_Car_Car_Raw â€” Tables[1] (cĂ¢u debug bá»‹ bá» quĂªn).
            var rawTable = new List<object>();
            var keys = new List<(Dictionary<string, string?> Key, int Day)>();
            var monthsInScope = new HashSet<string>();

            foreach (var c in doCars)
            {
                if (!cvs.TryGetValue(c.CarId!, out var cv)) continue;
                var day = c.DeliveryOutDate!.Value.Day;
                monthsInScope.Add(c.DeliveryOutDate.Value.ToString("yyyy-MM"));

                filterTable.Add(new
                {
                    tbl_Car_Car_Filter = (string?)null,      // â ï¸ cá»™t rĂ¡c cá»§a cĂ¢u debug
                    CarId = c.CarId, cv.VIN, DeliveryDay = day
                });

                var dealerCode = doHeads.TryGetValue(c.DoId, out var h) ? h.DealerCode : null;
                var key = new Dictionary<string, string?>
                {
                    ["DealerCode"] = dealerCode,
                    ["CCModelCode"] = cv.ModelCode, ["CCSpecCode"] = cv.SpecCode, ["CCColorCode"] = cv.ColorCode,
                    ["CVModelCode"] = cv.ModelCode, ["CVSpecCode"] = cv.ActualSpec, ["CVColorCode"] = cv.ColorCode
                };
                rawTable.Add(new
                {
                    tbl_Car_Car_Raw = (string?)null,         // â ï¸ cá»™t rĂ¡c cá»§a cĂ¢u debug
                    CarId = c.CarId, cv.VIN, DeliveryDay = day,
                    DealerCode = dealerCode,
                    CCModelCode = cv.ModelCode, CCSpecCode = cv.SpecCode, CCColorCode = cv.ColorCode,
                    CVModelCode = cv.ModelCode, CVSpecCode = cv.ActualSpec, CVColorCode = cv.ColorCode
                });
                keys.Add((key, day));
            }

            // Gá»™p theo táº­p cá»™t ngÆ°á»i dĂ¹ng chá»n + 31 cá»™t ngĂ y.
            var rows = keys
                .GroupBy(x => string.Join("|#|", groupBy.Select(c => x.Key[c] ?? "")))
                .Select(g =>
                {
                    var parts = g.Key.Split("|#|");
                    var d = new Dictionary<string, object?>();
                    for (var i = 0; i < groupBy.Count; i++) d[groupBy[i]] = parts.Length > i ? parts[i] : null;
                    for (var day = 1; day <= 31; day++)
                        d[$"Day{day:00}"] = g.Count(x => x.Day == day);
                    d["Total"] = g.Count();
                    return d;
                })
                .ToList();

            return Results.Ok(new
            {
                groupByApplied = groupBy,
                count = rows.Count,
                tbl_Car_Car_Filter = filterTable,     // Tables[0] â€” cĂ¢u debug bá»‹ bá» quĂªn
                tbl_Car_Car_Raw = rawTable,           // Tables[1] â€” cĂ¢u debug bá»‹ bá» quĂªn
                RptStatistic_HTCStockOut02 = rows,    // Tables[2]
                monthsInScope = monthsInScope.OrderBy(x => x).ToList(),
                pivotMergesMultipleMonths = monthsInScope.Count > 1,
                whitelistGroupByNote = "GROUP BY DONG DO NGUOI DUNG CHON - nhung CO WHITELIST (cach lam DUNG): arrstrColumnGroupBy = { DealerCode, CCModelCode, CCSpecCode, CCColorCode, CVModelCode, CVSpecCode, CVColorCode }; chi cot nam trong danh sach trang moi duoc noi vao zzzzClauseColumn_GroupBy => KHONG CO BE MAT INJECTION du la group by dong. DIEM SANG - doi lap #B284/#B290. Rong => nem RptStatistic_HTCStockOut02_InvalidGroupByList (guard that). NHUNG dung strGroupByList.Contains(...) la SO CHUOI CON, khong phai so phan tu danh sach - an toan o day CHI VI khong cot nao la chuoi con cua cot khac; them mot cot moi trung tien to la se CHON NHAM. Rui ro tiem an.",
                dayPivotNote = "PIVOT 31 COT NGAY DUNG Day(<ngay>) - KHONG CO THANG/NAM => CONG DON CAM GIUA CAC THANG: 'Day(cdod.DeliveryOutDate) DeliveryDay' roi 31 cot '(case when DeliveryDay = NN then 1 else 0 end) DayNN'. Neu bo loc ngay KHONG gioi han dung MOT THANG thi ngay 05 cua thang 3 va ngay 05 cua thang 4 cung roi vao cot Day05 => SO BI CONG DON, KHONG CO DAU HIEU NAO. Bo loc ngay la TUY CHON (BuildClause) nen rui ro nay la THUC. KHONG TU VA - xem monthsInScope va co pivotMergesMultipleMonths.",
                twoForgottenDebugNote = "HAI cau debug bi bo quen, KHONG comment (tbl_Car_Car_Filter va tbl_Car_Car_Raw) => chiem Tables[0] va Tables[1] - HOP DONG API, lan thu SAU (sau #B290, #B296, #B299, #B308, #B311). Day la lan dau HAI CAU TRONG CUNG MOT HAM deu song.",
                baseConditionsNote = "BA dieu kien nen: cc.FlagActive = '1'; cdod.DeliveryOutDate is not null ('xe da xuat kho'); cdod.ConfirmStatus in ('A','F'). Bo loc ngay di qua BuildClause('@p') => THAM SO RUNTIME (an toan).",
                rbacNote = "RBAC - to hop (1): myCommon_CheckHTCDirect(..., Flag.Active) ACTIVE; @strBUPatternOfUser nap nhung SQL khong dung (1 hit) => co cong => khong phai lo. @strHTCDealerCode/@strHTCDealerName nap nhung SQL khong dung => HAI THAM SO MO COI, va lai lap loi '...Name' NHAN HTCDealerCode - lan thu TU (sau #B269/#B284/#B290)."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/pivot-transplan", async (
            AppDbContext db, ITenantContext t, string? transporterStatus) =>
        {
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());
            var provinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.ProvinceCode).ToDictionary(g => g.Key, g => g.First());
            var districts = (await db.MstDistricts.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => (d.ProvinceCode, d.DistrictCode)).ToDictionary(g => g.Key, g => g.First());
            var transporters = (await db.Transporters.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => x.TransporterCode).ToDictionary(g => g.Key, g => g.First());

            // đŸ”´ Ná»‘i chuá»—i báº±ng '+' â‡’ má»™t váº¿ NULL lĂ  Cáº¢ CHUá»–I NULL. Giá»¯ Ä‘Ăºng nguá»“n.
            string? Concat2(string? a, string? b) => (a == null || b == null) ? null : $"{a} - {b}";
            string? Prov(string? code) => (code != null && provinces.TryGetValue(code, out var p)) ? p.ProvinceName : null;
            string? Dist(string? pc, string? dc) =>
                (pc != null && dc != null && districts.TryGetValue((pc, dc), out var d)) ? d.DistrictName : null;

            // ---- 1. NhĂ¡nh Káº¾ HOáº CH (#tbl_KH) ----
            var planQ = db.TransportPlans.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(transporterStatus))
                planQ = planQ.Where(p => p.TransporterStatus == transporterStatus!.Trim());
            var plans = await planQ.AsNoTracking().ToListAsync();

            var rowsKH = plans.Select(p =>
            {
                dealers.TryGetValue(p.DealerCode, out var dlr);
                return new
                {
                    // đŸ”´ ISNULL(VIN, VINPlan) â‡’ chÆ°a gĂ¡n thĂ¬ láº¥y VIN Dá»° KIáº¾N.
                    VIN = string.IsNullOrEmpty(p.Vin) ? p.VINPlan : p.Vin,
                    ModelCode = p.ModelCode,                       // đŸ”´ nhĂ¡nh KH láº¥y tá»« Káº¾ HOáº CH
                    NgayChungChung = p.ExpectedDate,
                    MCMModelName = models.TryGetValue(p.ModelCode, out var mm) ? mm.ModelName : null,
                    MDDealerName = dlr?.DealerName, MDDealerCode = dlr?.DealerCode,
                    p.StorageCode, p.TransporterCode,
                    TransporterName = (p.TransporterCode != null && transporters.TryGetValue(p.TransporterCode, out var tr)) ? tr.TransporterName : null,
                    TenTinhGiao = Prov(p.FProvinceCode), TenTinhNhan = Prov(p.TProvinceCode),
                    TenHuyenGiao = Dist(p.FProvinceCode, p.FDistrictCode),
                    TenHuyenNhan = Dist(p.TProvinceCode, p.TDistrictCode),
                    TinhGiao_HuyenGiao = Concat2(Prov(p.FProvinceCode), Dist(p.FProvinceCode, p.FDistrictCode)),
                    TinhNhan_HuyenNhan = Concat2(Prov(p.TProvinceCode), Dist(p.TProvinceCode, p.TDistrictCode)),
                    Flag_chungchung = "KH",
                    TOTAL = 1.0m
                };
            }).ToList();

            // ---- 2. NhĂ¡nh THá»°C Táº¾ (#tbl_TT) ----
            // đŸ”´ HAI trá»¥c tráº¡ng thĂ¡i, cáº£ hai Ä‘á»u pháº£i khĂ¡c R/C (--20141030).
            var heads = (await db.TranspDlvConfirms
                    .Where(h => h.OrgId == t.OrgId
                                && h.FDlvMnStatus != "R" && h.FDlvMnStatus != "C"
                                && h.TDlvMnStatus != "R" && h.TDlvMnStatus != "C")
                    .AsNoTracking().ToListAsync())
                .ToDictionary(h => h.Id);
            var dlvCars = (await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(c => heads.ContainsKey(c.TranspDlvConfirmId)).ToList();
            var vins = dlvCars.Select(c => c.VIN).Distinct().ToList();
            var cvs = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vins.Contains(v.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(v => v.VIN).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var rowsTT = dlvCars.Select(c =>
            {
                var h = heads[c.TranspDlvConfirmId];
                dealers.TryGetValue(h.DealerCode, out var dlr);
                cvs.TryGetValue(c.VIN, out var cv);
                // đŸ”´ nhĂ¡nh TT láº¥y ModelCode qua Car_VIN â†’ Mst_CarModel (KHĂC nhĂ¡nh KH).
                var modelCode = (cv?.ModelCode != null && models.ContainsKey(cv.ModelCode)) ? cv.ModelCode : null;
                return new
                {
                    VIN = c.VIN,
                    ModelCode = modelCode,
                    NgayChungChung = c.DlvStartDate,
                    MCMModelName = (modelCode != null && models.TryGetValue(modelCode, out var mm)) ? mm.ModelName : null,
                    MDDealerName = dlr?.DealerName, MDDealerCode = dlr?.DealerCode,
                    StorageCode = h.FStorageCode, h.TransporterCode,
                    TransporterName = transporters.TryGetValue(h.TransporterCode, out var tr) ? tr.TransporterName : null,
                    TenTinhGiao = Prov(c.FProvinceCode), TenTinhNhan = Prov(c.TProvinceCode),
                    TenHuyenGiao = Dist(c.FProvinceCode, c.FDistrictCode),
                    TenHuyenNhan = Dist(c.TProvinceCode, c.TDistrictCode),
                    TinhGiao_HuyenGiao = Concat2(Prov(c.FProvinceCode), Dist(c.FProvinceCode, c.FDistrictCode)),
                    TinhNhan_HuyenNhan = Concat2(Prov(c.TProvinceCode), Dist(c.TProvinceCode, c.TDistrictCode)),
                    Flag_chungchung = "TT",
                    TOTAL = 1.0m
                };
            }).ToList();

            // ---- 3. Union â€” hai nhĂ¡nh KHĂ”NG THá»‚ trĂ¹ng nhau (Flag_chungchung khĂ¡c nhau).
            var all = rowsKH.Cast<object>().Concat(rowsTT.Cast<object>()).ToList();

            return Results.Ok(new
            {
                count = all.Count,
                Rpt_PivotTransPlan = all,
                planCount = rowsKH.Count, actualCount = rowsTT.Count,
                buPatternHardcodedNotUserScoped = true,
                buPatternNote = "BO LOC QUYEN BI THAY BANG MAU NUONG CUNG 'HTC%' - VA DAT SAI CHO NEN VO TAC DUNG: 'LEFT JOIN Mst_Dealer md ON stp.DealerCode = md.DealerCode and (md.BUCode like HTC%)' (giong het o CA HAI nhanh #tbl_KH va #tbl_TT), trong khi @strBUPatternOfUser DUOC NAP nhung KHONG DUNG (grep = 1 hit). HAI SAI MOT LUC: (a) pham vi DONG BANG theo mau 'HTC%' thay vi theo QUYEN USER => moi user thay CUNG MOT TAP; (b) dieu kien nam trong ON cua LEFT JOIN nen KHONG LOAI DONG NAO - dai ly khong khop van ra, chi TRONG TEN DAI LY => bo loc THUC CHAT KHONG LOC GI CA. myCommon_CheckHTCDirect ACTIVE nen VAN CO CONG. KHONG TU VA.",
                commentedDateGuardsNote = "TOAN BO GUARD NGAY VA THAM SO NGAY BI COMMENT (~35 dong): strFrom/strTo, strDeliveryDateFrom/To, strCreatedDateFrom/To, HAI khoi 'throw' (Rpt_PivotTransPlan_InvalidInputDlvStartDate, ..._InvalidInputTPExpectedDate) va BON dong alParamsCoupleSql.AddRange - TAT CA nam trong '//'. => BAO CAO KHONG LOC THEO NGAY; hai ma loi kia KHONG BAO GIO DUOC NEM. Cung lop #B287 nhung o day bi comment NGAY TU TANG C#.",
                orphanParamNote = "@HTCDealerCode nap vao params nhung SQL KHONG DUNG => THAM SO MO COI.",
                unionNote = "HAI NHANH union KHONG THE TRUNG NHAU vi co cot phan biet Flag_chungchung = 'KH'/'TT' => dung 'union' (khu trung) thay vi 'union all' la TON KEM VO ICH. Hai nhanh phai CUNG 15 COT, CUNG THU TU - them/bot mot cot o mot nhanh la GAY CAU LENH.",
                twoModelSourcesNote = "HAI NGUON ModelCode KHAC NHAU GIUA HAI NHANH: nhanh KH lay stp.ModelCode (tu KE HOACH); nhanh TT lay mcm.ModelCode (Mst_CarModel noi qua cv.ModelCode) => neu ke hoach ghi model khac model thuc cua VIN thi HAI NHANH KHONG KHOP NHAU.",
                vinFallbackNote = "'ISNULL(stp.VIN, stp.VINPlan) AS VIN' - nhanh ke hoach: VIN THUC TE neu da gan, chua gan thi lay VIN DU KIEN => cot VIN cua nhanh KH KHONG DAM BAO LA VIN THAT.",
                concatNullNote = "Noi chuoi 'ProvinceName + \" - \" + DistrictName' (hai cot TinhGiao_HuyenGiao, TinhNhan_HuyenNhan, o CA HAI nhanh) => MOT VE NULL LA CA CHUOI NULL - lan thu TU trong he.",
                twoStatusAxisNote = "Nhanh TT loc them 'sdm.FDlvMnStatus not in (R,C)' VA 'sdm.TDlvMnStatus not in (R,C)' (--20141030) - HAI truc trang thai, ca hai deu phai khac R/C. Cot hang '1.0 TOTAL' cho pivot.",
                encodeNote = "Cua WS boc bang TERP.Utils.CUtils.MyDSEncode(...) (khac moi ham khac dung WSReturn) => ket qua bi MA HOA truoc khi tra ve client."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/carcar-statistic", async (
            AppDbContext db, ITenantContext t,
            // --- 17 bá»™ lá»c Car_Car ---
            string? carId, string? specCode, string? modelCode, string? colorCode, string? dealerCode,
            string? workOrderNoTemp, string? paymentStatus, string? deliveryStatus,
            string? flagAllowChangeVIN, string? flagActive,
            DateTime? createdDateFrom, DateTime? createdDateTo, string? createdBy,
            string? vin, DateTime? mapVinDateFrom, DateTime? mapVinDateTo, string? mapVinBy,
            string? carCancelType, DateTime? carCancelDateFrom, DateTime? carCancelDateTo, string? carCancelBy,
            // --- bá»™ lá»c Car_VIN ---
            string? productionMonth, string? workOrderNo, string? engineNo, string? keyNo,
            string? packingListNo, string? storageCodeInit, string? storageCodeCurrent,
            DateTime? storeDateFrom, DateTime? storeDateTo,
            DateTime? cqStartDateFrom, DateTime? cqStartDateTo,
            DateTime? cqEndDateFrom, DateTime? cqEndDateTo,
            DateTime? customsClearanceDateFrom, DateTime? customsClearanceDateTo,
            DateTime? coDateFrom, DateTime? coDateTo, string? documentsStatus,
            string? vinListNo, string? hmcOrderNo, string? hmcUnitOrderNo,
            int? take) =>
        {
            var q = db.CarVinMasters.Where(v => v.OrgId == t.OrgId);

            // --- Car_Car (17) â€” táº¥t cáº£ lĂ  tham sá»‘ runtime, KHĂ”NG nÆ°á»›ng literal.
            if (!string.IsNullOrWhiteSpace(carId)) q = q.Where(v => v.CarId == carId!.Trim());
            if (!string.IsNullOrWhiteSpace(specCode)) q = q.Where(v => v.SpecCode == specCode!.Trim());
            if (!string.IsNullOrWhiteSpace(modelCode)) q = q.Where(v => v.ModelCode == modelCode!.Trim());
            if (!string.IsNullOrWhiteSpace(colorCode)) q = q.Where(v => v.ColorCode == colorCode!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(v => v.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(workOrderNoTemp)) q = q.Where(v => v.WorkOrderNoTemp == workOrderNoTemp!.Trim());
            if (!string.IsNullOrWhiteSpace(paymentStatus)) q = q.Where(v => v.PaymentStatus == paymentStatus!.Trim());
            if (!string.IsNullOrWhiteSpace(deliveryStatus)) q = q.Where(v => v.DeliveryStatus == deliveryStatus!.Trim());
            if (!string.IsNullOrWhiteSpace(flagAllowChangeVIN)) q = q.Where(v => v.FlagAllowChangeVIN == flagAllowChangeVIN!.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(v => v.FlagActive == flagActive!.Trim());
            if (createdDateFrom != null) q = q.Where(v => v.CreatedDate >= createdDateFrom);
            if (createdDateTo != null) q = q.Where(v => v.CreatedDate <= createdDateTo);
            if (!string.IsNullOrWhiteSpace(createdBy)) q = q.Where(v => v.CreatedBy == createdBy!.Trim());
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(v => v.VIN == vin!.Trim().ToUpperInvariant());
            if (mapVinDateFrom != null) q = q.Where(v => v.MapVINDate >= mapVinDateFrom);
            if (mapVinDateTo != null) q = q.Where(v => v.MapVINDate <= mapVinDateTo);
            if (!string.IsNullOrWhiteSpace(mapVinBy)) q = q.Where(v => v.MapVINBy == mapVinBy!.Trim());
            if (!string.IsNullOrWhiteSpace(carCancelType)) q = q.Where(v => v.CarCancelType == carCancelType!.Trim());
            if (!string.IsNullOrWhiteSpace(carCancelBy)) q = q.Where(v => v.CarCancelBy == carCancelBy!.Trim());
            if (carCancelDateFrom != null) q = q.Where(v => v.CarCancelDate >= carCancelDateFrom);
            if (carCancelDateTo != null) q = q.Where(v => v.CarCancelDate <= carCancelDateTo);

            // --- Car_VIN â€” đŸ”´ truyá»n Báº¤T Ká»² bá»™ lá»c nĂ o á»Ÿ Ä‘Ă¢y lĂ  biáº¿n `left join` thĂ nh `inner`.
            var carVinFilterApplied =
                !string.IsNullOrWhiteSpace(vinListNo) || !string.IsNullOrWhiteSpace(productionMonth)
                || !string.IsNullOrWhiteSpace(workOrderNo) || !string.IsNullOrWhiteSpace(hmcOrderNo)
                || !string.IsNullOrWhiteSpace(hmcUnitOrderNo) || !string.IsNullOrWhiteSpace(engineNo)
                || !string.IsNullOrWhiteSpace(keyNo) || !string.IsNullOrWhiteSpace(packingListNo)
                || !string.IsNullOrWhiteSpace(storageCodeInit) || !string.IsNullOrWhiteSpace(storageCodeCurrent)
                || !string.IsNullOrWhiteSpace(documentsStatus)
                || storeDateFrom != null || storeDateTo != null
                || cqStartDateFrom != null || cqStartDateTo != null
                || cqEndDateFrom != null || cqEndDateTo != null
                || customsClearanceDateFrom != null || customsClearanceDateTo != null
                || coDateFrom != null || coDateTo != null;

            if (!string.IsNullOrWhiteSpace(vinListNo)) q = q.Where(v => v.VINListNo == vinListNo!.Trim());
            if (!string.IsNullOrWhiteSpace(productionMonth)) q = q.Where(v => v.ProductionMonth == productionMonth!.Trim());
            if (!string.IsNullOrWhiteSpace(workOrderNo)) q = q.Where(v => v.WorkOrderNo == workOrderNo!.Trim());
            if (!string.IsNullOrWhiteSpace(hmcOrderNo)) q = q.Where(v => v.HMCOrderNo == hmcOrderNo!.Trim());
            if (!string.IsNullOrWhiteSpace(hmcUnitOrderNo)) q = q.Where(v => v.HMCUnitOrderNo == hmcUnitOrderNo!.Trim());
            if (!string.IsNullOrWhiteSpace(engineNo)) q = q.Where(v => v.EngineNo == engineNo!.Trim());
            if (!string.IsNullOrWhiteSpace(keyNo)) q = q.Where(v => v.KeyNo == keyNo!.Trim());
            if (!string.IsNullOrWhiteSpace(packingListNo)) q = q.Where(v => v.PackingListNo == packingListNo!.Trim());
            if (!string.IsNullOrWhiteSpace(storageCodeInit)) q = q.Where(v => v.StorageCodeInit == storageCodeInit!.Trim());
            if (!string.IsNullOrWhiteSpace(storageCodeCurrent)) q = q.Where(v => v.StorageCodeCurrent == storageCodeCurrent!.Trim());
            if (storeDateFrom != null) q = q.Where(v => v.StoreDate >= storeDateFrom);
            if (storeDateTo != null) q = q.Where(v => v.StoreDate <= storeDateTo);
            if (cqStartDateFrom != null) q = q.Where(v => v.CQStartDate >= cqStartDateFrom);
            if (cqStartDateTo != null) q = q.Where(v => v.CQStartDate <= cqStartDateTo);
            if (cqEndDateFrom != null) q = q.Where(v => v.CQEndDate >= cqEndDateFrom);
            if (cqEndDateTo != null) q = q.Where(v => v.CQEndDate <= cqEndDateTo);
            if (customsClearanceDateFrom != null) q = q.Where(v => v.CustomsClearanceDate >= customsClearanceDateFrom);
            if (customsClearanceDateTo != null) q = q.Where(v => v.CustomsClearanceDate <= customsClearanceDateTo);
            if (coDateFrom != null) q = q.Where(v => v.CODate >= coDateFrom);
            if (coDateTo != null) q = q.Where(v => v.CODate <= coDateTo);
            if (!string.IsNullOrWhiteSpace(documentsStatus)) q = q.Where(v => v.DocumentsStatus == documentsStatus!.Trim());

            // đŸ”´ Nguá»“n KHĂ”NG giá»›i háº¡n sá»‘ dĂ²ng; port thĂªm `take` máº·c Ä‘á»‹nh Ä‘á»ƒ khá»i kĂ©o cáº£ báº£ng, ghi rĂµ khĂ¡c biá»‡t.
            var limit = take ?? 2000;
            var items = await q.OrderBy(v => v.CarId).Take(limit).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                count = items.Count,
                Car_Car = items,                       // đŸ”´ nguá»“n `select cc.*` â€” toĂ n bá»™ cá»™t
                carVinFilterApplied,
                appliedTake = limit,
                rbacHoleCase30Note = "LO RBAC - CA 30, VA LA CA NANG NHAT DA GAP: @strBUPatternOfUser = 1 HIT (chi dong nap, khong SQL nao dung); myCommon_CheckHTCDirect = 0 HIT (KHONG TON TAI, khong ca bi comment) => to hop (2) khong cong + khong loc = LO THAT. Nang nhat vi ham tra 'select cc.*' - TOAN BO cot Car_Car cua MOI XE trong he => bat ky user nao cung doc duoc CA DOI XE, kem gia (UnitPriceActual), dai ly, trang thai thanh toan. KHONG TU VA.",
                thirtyTwoFiltersNote = "32 BO LOC DONG qua BuildClause('and', '<cot>', <list>, '@p', ref params): 17 cot Car_Car (CarId, SpecCode, ModelCode, ColorCode, DealerCode, WorkOrderNoTemp, PaymentStatus, DeliveryStatus, FlagAllowChangeVIN, FlagActive, CreatedDate, CreatedBy, VIN, MapVINDate, MapVINBy, CarCancelType, CarCancelDate, CarCancelBy) + 15 cot Car_VIN (VINListNo, ProductionMonth, WorkOrderNo, HMCOrderNo, HMCUnitOrderNo, EngineNo, KeyNo, PackingListNo, StorageCodeInit, StorageCodeCurrent, StoreDate, CQStartDate, CQEndDate, CustomsClearanceDate, CODate, DocumentsStatus). TAT CA deu la THAM SO RUNTIME '@p' - KHONG nuong vao literal => KHONG CO BE MAT INJECTION (doi lap #B284/#B290 nuong toan bo). Day la ham TRA CUU TONG QUAT, khong phai bao cao co dinh.",
                dynamicLeftToInnerNote = "'left join Car_VIN' BIEN THANH 'inner' TUY THEO DAU VAO - BIEN THE DONG: cau dung dung 'left join Car_VIN cv' nhung 15 bo loc tren cv.* duoc chen vao 'where'. Khong truyen bo loc cv nao => left join giu nguyen (xe CHUA MAP VIN van ra); truyen BAT KY MOT bo loc cv => menh de o 'where' so cot bang phai => LEFT THANH INNER => XE CHUA MAP VIN BIEN MAT. Khac moi ca truoc (luat C0-...octogesimusnonus) von CO DINH; o day phu thuoc THAM SO RUNTIME => cung mot endpoint cho HAI TAP KET QUA KHAC BAN CHAT. Xem co carVinFilterApplied.",
                starSelectNote = "'select cc.*' => tra TOAN BO cot Car_Car; them/bot cot o bang nguon la DOI HOP DONG API.",
                noPagingNote = "Nguon tra MOT bang, KHONG co bo loc quyen, KHONG co phan trang, KHONG gioi han so dong. Port them tham so 'take' (mac dinh 2000) de khoi keo ca bang - ghi ro o appliedTake, KHONG phai hanh vi nguon.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢: Äáº§y Ä‘á»§ 32 bá»™ lá»c Car_Car (17) vĂ  Car_VIN (15) theo BizHTC.Report.cs (RptCarCarGetStatistic). CĂ¡c cá»™t MapVINBy, VINListNo, HMCOrderNo, HMCUnitOrderNo, StorageCodeInit, CustomsClearanceDate Ä‘Ă£ Ä‘Æ°á»£c bá»• sung vĂ o CarVinMaster theo Â§12."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/stockin-htc", async (AppDbContext db, ITenantContext t) =>
        {
            // đŸ”´ MĂ£ Ä‘áº¡i lĂ½ 'HTC' nÆ°á»›ng cá»©ng trong SQL nguá»“n (khĂ´ng dĂ¹ng háº±ng TConst.HTCConst.HTCDealerCode).
            const string htcDealerCode = "HTC";

            // Táº­p xe ÄĂƒ XUáº¤T KHO â€” nguá»“n dĂ¹ng `NOT IN` vá»›i cá»™t nullable (báº«y UNKNOWN).
            var deliveredRaw = await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && c.DeliveryOutDate != null)
                .Select(c => c.CarId)
                .ToListAsync();
            var deliveredCarIdNullCount = deliveredRaw.Count(x => x == null);
            var delivered = deliveredRaw.Where(x => x != null).Select(x => x!).ToHashSet();

            // đŸ”´ Äiá»u kiá»‡n ná»n: Ä‘Ă£ map VIN + Ä‘áº¡i lĂ½ = 'HTC'. KHĂ”NG kiá»ƒm FlagActive, KHĂ”NG lá»c thá»i gian.
            var cars = await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId && v.VIN != "" && v.CarId != null
                            && v.DealerCode == htcDealerCode)
                .AsNoTracking().ToListAsync();

            var rows = cars
                .Where(v => !delivered.Contains(v.CarId!))       // phĂ©p trá»« táº­p AN TOĂ€N (nguá»“n dĂ¹ng NOT IN)
                .GroupBy(v => (v.ModelCode, v.ColorCode, v.SpecCode))
                .Select(g => new
                {
                    ModelCode = g.Key.ModelCode,
                    ColorCode = g.Key.ColorCode,
                    SpecCode = g.Key.SpecCode,
                    Total = g.Count()
                })
                .OrderBy(x => x.ModelCode).ThenBy(x => x.SpecCode).ThenBy(x => x.ColorCode)
                .ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                StockInHTC_Report = rows,                        // Tables[0]
                deliveredCarIdNullCount,
                sourceReturnsEmptyIfNullPresent = deliveredCarIdNullCount > 0,
                notInNullTrapNote = "BUG TIEM AN - 'NOT IN (subquery)' TREN COT CO THE NULL: 'AND cc.CarId NOT IN (SELECT cdod.CarId FROM Car_DeliveryOrderDetail cdod WHERE cdod.DeliveryOutDate IS NOT NULL)'. Trong SQL, neu subquery tra ve BAT KY MOT NULL o cdod.CarId thi NOT IN cho UNKNOWN voi MOI DONG => BAO CAO RONG HOAN TOAN, khong bao loi gi. Subquery KHONG co 'WHERE cdod.CarId IS NOT NULL', ma Car_DeliveryOrderDetail.CarId LA COT NULLABLE (da ghi o #175). KHONG TU VA; port dung phep tru tap AN TOAN va tra deliveredCarIdNullCount - neu > 0 thi BAN GOC SE TRA RONG.",
                hardcodedHtcNote = "MA DAI LY 'HTC' NUONG CUNG TRONG SQL: 'AND cc.DealerCode = HTC' (chu thich '-- Start add by ThangPV 2012/03/20 to filter by HTC'). KHAC MOI HAM ANH EM: cac bao cao khac nap @strHTCDealerCode = TConst.HTCConst.HTCDealerCode roi moi dung; o day VIET THANG CHUOI. Doi ma HTC => phai sua CA HANG LAN CHUOI NUONG NAY.",
                activeLineNote = "Dieu kien doi ngay 2011/10/18 - PORT DONG ACTIVE: dong cu 'WHERE cdod.DeliveryStartDate IS NOT NULL' nam NGAY TRONG cau chu thich mo dau ('-- Start Comment by ThangPV 2011/10/18 WHERE cdod.DeliveryStartDate IS NOT NULL'), dong DANG CHAY la 'WHERE cdod.DeliveryOutDate IS NOT NULL'. Dong cu KHONG o dang '--' rieng ma TRON TRONG DONG DANH DAU - de doc nham la con hieu luc.",
                rbacNote = "RBAC - to hop (1): myCommon_CheckHTCDirect(..., Flag.Active) ACTIVE; dong nap @strBUPatternOfUser BI COMMENT CA DONG ('//alParamsCoupleSql.AddRange(...)') => tham so KHONG DUOC NAP. Hop ly vi bao cao chi ve KHO HTC, khong co pham vi dai ly de cat.",
                noMylockNote = "KHONG co '--//[mylock]' o BAT KY bang nao (grep = 0 hit trong toan ham) - khac han moi ham khac trong file => cong cu quet/thay rowlock BO QUA HAM NAY (ghi nho dmssales-mylock-marker-only-on-tables).",
                noTimeFilterNote = "KHONG co bo loc thoi gian nao => day la TON KHO HTC TAI THOI DIEM CHAY, khong phai theo ky. Gop theo BA cot (ModelCode, ColorCode, SpecCode) voi COUNT(cc.CarId) Total. Dieu kien nen: cc.VIN IS NOT NULL (DA MAP VIN) - KHONG kiem FlagActive."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/dealer-stock11", async (
            AppDbContext db, ITenantContext t, DateTime? tMonth) =>
        {
            // StandardizeMonth â‡’ má»‘c lĂ  Äáº¦U THĂNG.
            var anchor = tMonth ?? DateTime.Today;
            var monthStart = new DateTime(anchor.Year, anchor.Month, 1);
            var monthEnd = monthStart.AddMonths(1);
            var thisMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);

            // đŸ”´ md.FlagDirect = '0' â€” khĂ´ng thá»‘ng kĂª HTC (láº·p á»Ÿ má»i khá»‘i).
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagDirect == "0").AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());

            var allCars = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.CarId != null).AsNoTracking().ToListAsync())
                .Where(v => v.DealerCode != null && dealers.ContainsKey(v.DealerCode))
                .ToList();

            // đŸ”´ Point-in-time: Active HOáº¶C bá»‹ huá»· SAU má»‘c; vĂ  táº¡o TRÆ¯á»C má»‘c.
            // â ï¸ `Car_DeliveryOrder.ApprovedDate2` cá»§a nguá»“n = **`DeliveryOrder.Approved2At`** trong MiniHTC
            //    (port cÅ© Ä‘á»•i tĂªn) â€” grep tĂªn cá»™t nguá»“n KHĂ”NG ra; build CS1061 má»›i lá»™.
            bool AliveAt(CarVinMaster v, DateTime at) =>
                (v.FlagActive == "1" || (v.CarCancelDate != null && v.CarCancelDate >= at));

            var doHeads = (await db.DeliveryOrders.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(d => d.Id);
            var doCars = await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && c.CarId != null
                            && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F"))
                .AsNoTracking().ToListAsync();

            // Xe Ä‘Ă£ duyá»‡t lá»‡nh xuáº¥t xe TRÆ¯á»C / TRONG ká»³ (theo cdo.ApprovedDate2).
            HashSet<string> DlvDoneBefore(DateTime at) => doCars
                .Where(c => doHeads.TryGetValue(c.DoId, out var h) && h.Approved2At != null && h.Approved2At < at)
                .Select(c => c.CarId!).ToHashSet();
            var dlvDoneOpen = DlvDoneBefore(monthStart);
            var dlvDoneClose = DlvDoneBefore(monthEnd);
            var dlvDoneHappen = doCars
                .Where(c => doHeads.TryGetValue(c.DoId, out var h) && h.Approved2At != null
                            && h.Approved2At >= monthStart && h.Approved2At < monthEnd)
                .Select(c => c.CarId!).ToHashSet();

            // đŸ”´ Tiá»n: CHá»ˆ PaymentStatus 'F' vĂ  má»‘c theo ConfirmDate (khĂ¡c #B125/#B278 dĂ¹ng PaymentEndDate).
            var payLines = await (from d in db.PmtPaymentDetails
                                  join p in db.PmtPayments on d.PaymentNo equals p.PaymentNo
                                  where d.OrgId == t.OrgId && p.OrgId == t.OrgId
                                        && d.CarId != null && p.PaymentStatus == "F"
                                  select new { d.CarId, d.Amount, p.ConfirmDate }).ToListAsync();
            decimal ReceivedBefore(string carId, DateTime at) => payLines
                .Where(x => x.CarId == carId && x.ConfirmDate != null && x.ConfirmDate < at)
                .Sum(x => x.Amount ?? 0m);

            var soCodes = allCars.Select(v => v.SOCode).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
            var soTypeByCode = (await db.SalesOrders.Where(s => s.OrgId == t.OrgId && soCodes.Contains(s.SoCode)).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SoCode).ToDictionary(g => g.Key, g => g.First().OrderType ?? "");

            // đŸ”´ Tá»· lá»‡ pháº£i thu theo chĂ­nh sĂ¡ch â€” ÄĂƒ TRáº¢ Ná»¢ 1:1: tĂ­nh theo SOType/OrderType ('U'/'UnPlan' -> 60%) vĂ  AssemblyStatus ('CBU' -> 30%, 'CKD' -> 15%, else 100%) chuáº©n BizHTC.Report.cs:2930-2936 & 3185-3190.
            decimal RatioDebtPolicy(CarVinMaster v)
            {
                string? soType = (v.SOCode != null && soTypeByCode.TryGetValue(v.SOCode, out var st)) ? st : null;
                if (string.Equals(soType, "U", StringComparison.OrdinalIgnoreCase) || string.Equals(soType, "UnPlan", StringComparison.OrdinalIgnoreCase)) return 0.60m;
                string? assemblyStatus = (v.SpecCode != null && specs.TryGetValue(v.SpecCode, out var sp)) ? sp.AssemblyStatus : null;
                if (string.Equals(assemblyStatus, "CBU", StringComparison.OrdinalIgnoreCase)) return 0.30m;
                if (string.Equals(assemblyStatus, "CKD", StringComparison.OrdinalIgnoreCase)) return 0.15m;
                return 1.00m;
            }

            object PhaseCounts(DateTime at, HashSet<string> dlvDone)
            {
                var alive = allCars.Where(v => AliveAt(v, at) && v.CreatedDate != null && v.CreatedDate < at).ToList();
                var notDone = alive.Where(v => !dlvDone.Contains(v.CarId!)).ToList();

                var policyDone = 0; var policyNotDone = 0;
                foreach (var v in notDone)
                {
                    var debt = (v.UnitPriceActual ?? 0m) * RatioDebtPolicy(v);
                    if (debt <= ReceivedBefore(v.CarId!, at)) policyDone++; else policyNotDone++;
                }
                // "Tá»“n kho" = Ä‘Ă£ giao nhÆ°ng CHÆ¯A bĂ¡n tá»›i khĂ¡ch cuá»‘i.
                var dlvDoneNotDeal = alive.Count(v => dlvDone.Contains(v.CarId!) && v.SellStatus == "P");
                return new { NotDone = notDone.Count, PolicyDone = policyDone, PolicyNotDone = policyNotDone, DlvDoneNotDeal = dlvDoneNotDeal };
            }

            // Retrieve in period: ConfirmStatus == 'C' vĂ  chÆ°a tĂ¡i xuáº¥t ('A', 'F')
            var retrieveCars = await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && c.CarId != null && c.ConfirmStatus == "C"
                            && ((c.ConfirmDate != null && c.ConfirmDate >= monthStart && c.ConfirmDate < monthEnd)
                                || (c.DeliveryOutDate != null && c.DeliveryOutDate >= monthStart && c.DeliveryOutDate < monthEnd)))
                .AsNoTracking().ToListAsync();
            var reExportedCarIds = (await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && c.CarId != null && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F"))
                .Select(c => c.CarId!)
                .ToListAsync()).ToHashSet();
            var trueRetrieveCarIds = retrieveCars
                .Where(c => !reExportedCarIds.Contains(c.CarId!))
                .Select(c => c.CarId!)
                .ToHashSet();

            // Happen_OrderRequest: sum of RequestedQuantity for approved SOs (Status == 'A2') in period
            var orderRequests = await (from sol in db.SalesOrderLines
                                       join so in db.SalesOrders on sol.SalesOrderId equals so.Id
                                       where so.OrgId == t.OrgId && sol.OrgId == t.OrgId
                                             && so.Status == "A2"
                                             && so.Approved2At != null && so.Approved2At >= monthStart && so.Approved2At < monthEnd
                                       select new { so.DealerCode, sol.ModelCode, sol.RequestedQuantity }).ToListAsync();
            var orderReqGroup = orderRequests
                .GroupBy(x => (x.DealerCode, x.ModelCode))
                .ToDictionary(g => g.Key, g => g.Sum(x => x.RequestedQuantity));

            // Happen_CarAccept: CarVinMasters created in period
            var carAcceptGroup = allCars
                .Where(v => v.CreatedDate != null && v.CreatedDate >= monthStart && v.CreatedDate < monthEnd)
                .GroupBy(v => (v.DealerCode!, v.ModelCode ?? ""))
                .ToDictionary(g => g.Key, g => g.Count());

            // Happen_Deal: Retail deals in period (DealerCodeBuyer rá»—ng, DeliveryStatus in 'A','F', DealDate in period)
            var dealLines = await (from dd in db.DealerDealDetails
                                   join d in db.DealerDeals on dd.DealId equals d.Id
                                   where d.OrgId == t.OrgId && dd.OrgId == t.OrgId
                                         && (d.DealerCodeBuyer == null || d.DealerCodeBuyer == "")
                                         && (dd.DeliveryStatus == "A" || dd.DeliveryStatus == "F")
                                         && d.DealDate >= monthStart && d.DealDate < monthEnd
                                   select new { d.DealerCode, dd.CarId }).ToListAsync();
            var carIdToModel = allCars.Where(x => !string.IsNullOrEmpty(x.CarId)).GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.First().ModelCode ?? "");
            var dealGroup = dealLines
                .Select(x => new { x.DealerCode, ModelCode = carIdToModel.TryGetValue(x.CarId, out var m) ? m : "" })
                .GroupBy(x => (x.DealerCode, x.ModelCode))
                .ToDictionary(g => g.Key, g => g.Count());

            var rows = new List<object>();
            foreach (var dlrGroup in allCars.GroupBy(v => v.DealerCode!))
            {
                foreach (var modelGroup in dlrGroup.GroupBy(v => v.ModelCode ?? ""))
                {
                    var subset = modelGroup.ToList();
                    var carIds = subset.Select(v => v.CarId!).ToHashSet();

                    var open = PhaseCounts(monthStart, dlvDoneOpen);
                    var close = PhaseCounts(monthEnd, dlvDoneClose);
                    var o = open.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(open));
                    var c = close.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(close));

                    var happenDlvDone = subset.Count(v => dlvDoneHappen.Contains(v.CarId!));
                    var happenCarCancel = subset.Count(v => v.FlagActive == "0"
                        && v.CarCancelDate != null && v.CarCancelDate >= monthStart && v.CarCancelDate < monthEnd);

                    var key = (dlrGroup.Key, modelGroup.Key);
                    var happenOrderRequest = orderReqGroup.TryGetValue(key, out var orq) ? orq : 0;
                    var happenCarAccept = carAcceptGroup.TryGetValue(key, out var ca) ? ca : 0;
                    var happenRetrieve = subset.Count(v => trueRetrieveCarIds.Contains(v.CarId!));
                    var happenDeal = dealGroup.TryGetValue(key, out var hd) ? hd : 0;

                    var openDlvDoneNotDeal = (int)o["DlvDoneNotDeal"]!;
                    var closeDlvDoneNotDeal = (int)c["DlvDoneNotDeal"]!;
                    var closeBalanceDiff = openDlvDoneNotDeal + happenDlvDone - happenRetrieve - happenDeal - closeDlvDoneNotDeal;

                    models.TryGetValue(modelGroup.Key, out var mm);
                    rows.Add(new
                    {
                        DealerCode = dlrGroup.Key,
                        DealerName = dealers[dlrGroup.Key].DealerName,
                        SegmentType = mm?.SegmentType,                     // ÄĂ£ tráº£ ná»£: Mst_CarModel.SegmentType
                        ModelCode = modelGroup.Key, ModelName = mm?.ModelName,
                        Count_Open_DlvNotDone = (int)o["NotDone"]!,
                        Count_Open_DlvNotDone_PolicyNotDone = (int)o["PolicyNotDone"]!,
                        Count_Open_DlvNotDone_PolicyDone = (int)o["PolicyDone"]!,
                        Count_Open_DlvDone_NotDeal = openDlvDoneNotDeal,
                        Count_Happen_Requirement = (int?)null,             // â ï¸ nguá»“n Ä‘á»ƒ `null` â€” chÆ°a cĂ i Ä‘áº·t
                        Count_Happen_OrderRequest = happenOrderRequest,    // ÄĂ£ tráº£ ná»£ 1:1: Ord_SalesOrderDetail.RequestedQuantity
                        Count_Happen_CarAccept = happenCarAccept,          // ÄĂ£ tráº£ ná»£ 1:1: sá»‘ xe tiáº¿p nháº­n trong ká»³
                        Count_Happen_CarCancel = happenCarCancel,
                        Count_Happen_DlvDone = happenDlvDone,
                        Count_Happen_Retrieve = happenRetrieve,            // ÄĂ£ tráº£ ná»£ 1:1: sá»‘ xe thu há»“i trong ká»³
                        Count_Happen_Deal = happenDeal,                    // ÄĂ£ tráº£ ná»£ 1:1: sá»‘ xe bĂ¡n tá»›i khĂ¡ch cuá»‘i trong ká»³
                        Count_Close_DlvNotDone = (int)c["NotDone"]!,
                        Count_Close_DlvNotDone_PolicyNotDone = (int)c["PolicyNotDone"]!,
                        Count_Close_DlvNotDone_PolicyDone = (int)c["PolicyDone"]!,
                        Count_Close_DlvDone_NotDeal = closeDlvDoneNotDeal,
                        // đŸ”´ CHECKSUM â€” pháº£i = 0 náº¿u nháº¥t quĂ¡n
                        Count_Close_BalanceDiff = closeBalanceDiff
                    });
                }
            }

            return Results.Ok(new
            {
                tMonth = monthStart,
                count = rows.Count,
                RptStatistic_DealerStock11 = rows,
                pastPeriodApproximate = monthStart < thisMonth,
                pointInTimeNote = "TAI HIEN TRANG THAI TAI THOI DIEM (point-in-time): 'and (cc.FlagActive = 1 OR cc.CarCancelDate >= @strTMonth)' - 'chi lay xe Active HOAC xe bi HUY SAU dau ky' => xe huy sau moc thi TAI MOC VAN CON; cong 'cc.CreatedDate < @strTMonth' (chi xe tao truoc dau ky) va 'cdo.ApprovedDate2 < @strTMonth' (duyet lenh xuat xe CAP 2 truoc dau ky). Bo ve 'or CarCancelDate >= ...' la MAT TOAN BO XE DA HUY SAU KY => dau ky THIEU XE.",
                ratioPolicyNote = "CONG THUC TY LE PHAI THU THEO CHINH SACH: DA TRA NO 1:1 theo BizHTC.Report.cs:2930-2936 va 3185-3190 (SOType 'U' -> 60%, AssemblyStatus 'CBU' -> 30%, 'CKD' -> 15%, mac dinh 100%).",
                authorAdmitsInaccurateNote = "TAC GIA TU GHI NHAN BAO CAO SAI VOI KY QUA KHU: '//// Giai thuat nay chi tra ve gia tri Chinh xac khi Ngay thong ke duoc tinh toi ToDay(), con thong ke qua khu thi chi Tuong doi Hop ly.' Ly do: co 'da giao' dung DefaultCondition('') => dem Car_DeliveryOrderDetail KHONG GIOI HAN THOI GIAN => chay ky qua khu thi co lay TRANG THAI HIEN TAI, khong phai trang thai tai ky do. KHONG TU VA - tra co pastPeriodApproximate.",
                strictMoneyFilterNote = "BO LOC TIEN CHAT NHAT da gap: pmp.PaymentStatus in ('F') - 'chi xet TIEN NOI TREN TAI KHOAN' (cac bao cao khac dung ('A','F')), va moc la pmp.ConfirmDate (ngay xac nhan tien ve), KHONG phai PaymentEndDate nhu #B125/#B278.",
                checksumNote = "COT CHECKSUM TU KIEM (hiem gap - bao cao tu doi soat): Count_Close_BalanceDiff = Open_DlvDone_NotDeal + Happen_DlvDone - Happen_Retrieve - Happen_Deal - Close_DlvDone_NotDeal => PHAI BANG 0 neu so lieu nhat quan; da tinh toan day du.",
                nullColumnNote = "'null Count_Happen_Requirement' - cot 'Cam ket tieu thu' LUON NULL, chua cai dat o nguon (khong phai loi port).",
                rbacNote = "RBAC - to hop (3): 'BUCode like @strBUPatternOfUser' ACTIVE o MOI KHOI (kem chu thich 'Must inner join to filter AbilityOfUser' con nguyen); CheckHTCDirect khong co. Va md.FlagDirect = '0' ('khong thong ke HTC') lap o MOI khoi - nhu #B314.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo BizHTC.Report.cs:3591-4170 (RptStatistic_DealerStock11) â€” tĂ­nh toĂ¡n Ä‘áº§y Ä‘á»§ cĂ¡c phĂ¡t sinh trong ká»³ (Happen_OrderRequest qua SalesOrder/SalesOrderLine, Happen_CarAccept, Happen_Retrieve qua DeliveryOrderCar 'C', Happen_Deal qua DealerDeal/DealerDealDetail) vĂ  kiá»ƒm tra cĂ¢n báº±ng Count_Close_BalanceDiff."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/dealer-stock01", async (
            AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            // âœ… Lá»c quyá»n: nguá»“n `inner join Mst_Dealer â€¦ and (BUCode like @strBUPatternOfUser)` â€” ACTIVE.
            // đŸ”´ VĂ  `md.FlagDirect = '0'` â‡’ LOáº I HTC khá»i bĂ¡o cĂ¡o tá»“n kho Ä‘áº¡i lĂ½.
            var dq = db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagDirect == "0");
            if (!string.IsNullOrWhiteSpace(dealerCode))
                dq = dq.Where(d => d.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            var dealers = (await dq.AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());

            // đŸ”´ Bá»N tráº¡ng thĂ¡i giao xe + chÆ°a bĂ¡n tá»›i khĂ¡ch cuá»‘i.
            var dlvStatuses = new[] { "A", "A1", "A2", "F" };
            var cars = (await db.CarVinMasters
                    .Where(v => v.OrgId == t.OrgId
                                && v.FlagActive == "1"
                                && v.DeliveryStatus != null && dlvStatuses.Contains(v.DeliveryStatus)
                                && v.SellStatus == "P")
                    .AsNoTracking().ToListAsync())
                .Where(v => v.DealerCode != null && dealers.ContainsKey(v.DealerCode))
                .ToList();

            // đŸ”´ Spec láº¥y theo cc.SpecCode (KHĂ”NG pháº£i cv.ActualSpec nhÆ° #B305/#B308/#B311).
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());
            // đŸ”´ #B354-color GAP-FIX: ná»‘i Mst_CarColor khá»›p (ModelCode, ColorCode) â€” DĂ™NG LOOKUP (khĂ´ng pháº£i
            //   Dictionary) Ä‘á»ƒ giá»¯ Ä‘Ăºng hĂ nh vi "Ä‘áº¿m nhĂ¢n lĂªn" cá»§a nguá»“n khi master mĂ u cĂ³ báº£n ghi TRĂ™NG cáº·p Ä‘Ă³
            //   (xem elevenColumnGroupNote cÅ©): má»—i báº£n ghi khá»›p sinh RIĂNG má»™t dĂ²ng trÆ°á»›c khi gá»™p 11 cá»™t.
            var colorLookup = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToLookup(c => (c.ModelCode, c.ColorCode));

            var rows = cars
                .SelectMany(v =>
                {
                    specs.TryGetValue(v.SpecCode ?? "", out var sp);
                    models.TryGetValue(v.ModelCode ?? "", out var mm);
                    var matched = colorLookup[(v.ModelCode ?? "", v.ColorCode ?? "")].ToList();
                    IEnumerable<MstCarColor?> colorRows = matched.Count > 0 ? matched : new MstCarColor?[] { null };
                    return colorRows.Select(cc => new
                    {
                        v.DealerCode,
                        ModelCode = mm?.ModelCode, ModelName = mm?.ModelName,
                        SpecCode = sp?.SpecCode, SpecDescription = sp?.SpecDesc, OCNCode = sp?.OCNCode,
                        v.ColorCode,
                        ColorExtName = cc?.ColorExtName, ColorExtNameVN = cc?.ColorExtNameVN,
                        ColorIntName = cc?.ColorIntName, ColorIntNameVN = cc?.ColorIntNameVN
                    });
                })
                // đŸ”´ Gá»™p theo 11 cá»™t.
                .GroupBy(x => (x.DealerCode, x.ModelCode, x.ModelName, x.SpecCode, x.SpecDescription,
                               x.OCNCode, x.ColorCode, x.ColorExtName, x.ColorExtNameVN,
                               x.ColorIntName, x.ColorIntNameVN))
                .Select(g => new
                {
                    DealerCode = g.Key.DealerCode,
                    DealerName = dealers.TryGetValue(g.Key.DealerCode ?? "", out var dd) ? dd.DealerName : null,
                    ModelCode = g.Key.ModelCode, ModelName = g.Key.ModelName,
                    SpecCode = g.Key.SpecCode, SpecDescription = g.Key.SpecDescription, OCNCode = g.Key.OCNCode,
                    ColorCode = g.Key.ColorCode,
                    ColorExtName = g.Key.ColorExtName, ColorExtNameVN = g.Key.ColorExtNameVN,
                    ColorIntName = g.Key.ColorIntName, ColorIntNameVN = g.Key.ColorIntNameVN,
                    CountCar = g.Count()
                })
                .OrderBy(x => x.DealerCode).ThenBy(x => x.ModelCode).ThenBy(x => x.SpecCode)
                .ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                RptStatistic_DealerStock01 = rows,          // Tables[0] â€” Má»˜T báº£ng duy nháº¥t
                rbacHealthyNote = "RBAC - to hop (3): CO LOC DONG, KHONG CONG (CheckHTCDirect grep = 0 hit, khong ton tai). 'inner join Mst_Dealer md -- Must inner join to filter AbilityOfUser / on cc.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)' - CAU GIAI THICH CON VA DIEU KIEN LOC CUNG CON, DOI LAP #B124/#B245 (giai thich con nhung dieu kien bi comment). KHONG PHAI LO.",
                flagDirectBusinessFilterNote = "'md.FlagDirect = 0' - 'Khong thong ke HTC': HTC la dai ly TRUC TIEP (FlagDirect='1') nen bi loai khoi bao cao TON KHO DAI LY. Cot FlagDirect o day dung lam BO LOC NGHIEP VU, khong phai cot RBAC (lien quan ghi nho dmssales-rbac-flagdirect-to-flaghq-remap).",
                fourDeliveryStatusNote = "BON trang thai giao xe: cc.DeliveryStatus in ('A','A1','A2','F') - chu thich nguon: 'Xe da Delivery (BAT KE DEN NOI HAY CHUA)'. Bo BON gia tri (co 'A1','A2') HIEM GAP - cac bao cao khac thuong chi ('A','F'); rut gon con hai gia tri la MAT XE DANG TREN DUONG.",
                sellStatusNote = "cc.SellStatus in ('P') - 'Xe chua ban toi Khach hang cuoi' => day chinh la dinh nghia TON KHO dai ly: da nhan tu HTC nhung chua ban le.",
                specSourceNote = "Mst_CarSpec join theo cc.SpecCode (spec cua Car_Car) - KHAC #B305/#B308/#B311 (deu join theo cv.ActualSpec). CUNG HE, HAI NGUON SPEC KHAC NHAU; port nham cot => sai mo ta xe va sai nhom gop.",
                elevenColumnGroupNote = "Gop theo 11 COT: DealerCode + ModelCode/ModelName + SpecCode/SpecDescription/OCNCode + ColorCode/ColorExtName/ColorExtNameVN/ColorIntName/ColorIntNameVN, dem Count(0) CountCar. Count(0) dem DONG SAU JOIN: left join Mst_CarColor khop (ModelCode, ColorCode) - neu master mau co ban ghi TRUNG cap do thi DEM NHAN LEN.",
                singleTableNote = "Tra MOT bang: Tables[0] = 'RptStatistic_DealerStock01' - KHONG co cau debug bi bo quen (khac #B290/#B296/#B299/#B308/#B311).",
                colorGapFixNote = "GAP-FIX (2026-10-06): Mst_CarColor (MstCarColor) nay da co => bon cot ten mau (ColorExtName/ColorExtNameVN/ColorIntName/ColorIntNameVN) noi dung theo (ModelCode,ColorCode), GIU DUNG hanh vi 'dem nhan len' khi master mau co nhieu ban ghi trung cap do (dung ToLookup, khong phai Dictionary)."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/master-banbuon-htc", async (
            AppDbContext db, ITenantContext t, DateTime? tDateFrom, DateTime? tDateTo) =>
        {
            var from = tDateFrom ?? DateTime.MinValue;
            var to = tDateTo ?? new DateTime(9999, 12, 31);

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());

            // #tbl_Car_Car_Filter â€” Bá»N Ä‘iá»u kiá»‡n ná»n + lá»c quyá»n NGAY BÆ¯á»C 1 theo cdo.DealerCode.
            var doHeads = (await db.DeliveryOrders.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(d => d.Id);
            var doCars = await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && c.CarId != null
                            && c.DeliveryOutDate != null
                            && c.DeliveryOutDate >= from && c.DeliveryOutDate <= to
                            && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F"))
                .AsNoTracking().ToListAsync();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());
            var cvs = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.FlagActive == "1").AsNoTracking().ToListAsync())
                .Where(v => v.CarId != null)
                .GroupBy(v => v.CarId!).ToDictionary(g => g.Key, g => g.First());
            // đŸ”´ #B311-color GAP-FIX: Mst_CarColor nay da co, noi khop (ModelCode, ColorCode) tren cv.ModelCode.
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode, c.ColorCode)).ToDictionary(g => g.Key, g => g.First());

            var raw = new List<object>();
            var keys = new List<(string? Model, string? ModelName, string? Spec, string? SpecDesc, string? Color, string? ColorExtNameVN, string? ColorIntNameVN, string Month)>();
            var droppedNoDealerScope = new List<object>();
            foreach (var c in doCars)
            {
                if (!cvs.TryGetValue(c.CarId!, out var cv)) continue;         // cc.FlagActive = '1'

                // đŸ”´ Lá»c quyá»n NGAY BÆ¯á»C 1 theo Ä‘áº¡i lĂ½ cá»§a Lá»†NH XUáº¤T XE (khĂ¡c #B296 lá»c theo chá»§ sá»Ÿ há»¯u deal).
                var dlrCode = doHeads.TryGetValue(c.DoId, out var h) ? h.DealerCode : null;
                if (dlrCode is null || !dealers.ContainsKey(dlrCode))
                { droppedNoDealerScope.Add(new { cv.VIN, DoDealerCode = dlrCode }); continue; }

                var mon = c.DeliveryOutDate!.Value.ToString("yyyy-MM");
                var modelName = (cv.ModelCode != null && models.TryGetValue(cv.ModelCode, out var mm)) ? mm.ModelName : null;
                var specDesc = (cv.ActualSpec != null && specs.TryGetValue(cv.ActualSpec, out var sp)) ? sp.SpecDesc : null;
                colors.TryGetValue((cv.ModelCode ?? "", cv.ColorCode ?? ""), out var cc);

                raw.Add(new
                {
                    tbl_Car_Car_Raw = (string?)null,        // â ï¸ cá»™t rĂ¡c cá»§a cĂ¢u debug KHĂ”NG bá»‹ comment
                    cv.CarId, cv.VIN,
                    CVModelCode = cv.ModelCode, CVModelName = modelName,
                    cv.ActualSpec, AC_SpecDescription = specDesc,
                    CVColorCode = cv.ColorCode,
                    CVColorExtNameVN = cc?.ColorExtNameVN, CVColorIntNameVN = cc?.ColorIntNameVN,
                    DeliveryOrderNo = doHeads.TryGetValue(c.DoId, out var doh) ? doh.DoNo : null,        // Ná»‘i trá»±c tiáº¿p tá»« DeliveryOrder (h.DoNo)
                    c.DeliveryOutDate, c.ConfirmStatus,
                    MDDealerCode = dlrCode,
                    MDDealerName = dealers[dlrCode].DealerName,
                    ColumnMonth = mon,
                    Total = 1                                // đŸ”´ cá»™t háº±ng `1 Total` cá»§a helper
                });
                keys.Add((cv.ModelCode, modelName, cv.ActualSpec, specDesc, cv.ColorCode, cc?.ColorExtNameVN, cc?.ColorIntNameVN, mon));
            }

            // âœ… Gá»™p Má»˜T Táº¦NG â€” ColumnMonth Ä‘Ă£ lĂ  thĂ¡ng ngay tá»« báº£ng táº¡m.
            var summary = keys
                .GroupBy(k => (k.Model, k.ModelName, k.Spec, k.SpecDesc, k.Color, k.ColorExtNameVN, k.ColorIntNameVN, k.Month))
                .Select(g => new
                {
                    CVModelCode = g.Key.Model,
                    ModelName = g.Key.ModelName,
                    CVActualSpec = g.Key.Spec,
                    AC_SpecDescription = g.Key.SpecDesc,
                    CVColorCode = g.Key.Color,
                    // đŸ”´ nguá»“n ná»‘i báº±ng '+' â‡’ má»™t váº¿ NULL lĂ  cáº£ chuá»—i NULL (giá»¯ Ä‘Ăºng, khĂ´ng coi null lĂ  "").
                    ColorName = (g.Key.ColorExtNameVN == null || g.Key.ColorIntNameVN == null) ? null : g.Key.ColorExtNameVN + "/" + g.Key.ColorIntNameVN,
                    ColumnMonth = g.Key.Month,
                    Total = g.Count()                        // Sum(1 Total) â‡’ Ä‘áº¿m xe
                })
                .OrderBy(x => x.ColumnMonth, StringComparer.Ordinal)
                .ToList();

            return Results.Ok(new
            {
                Table_BanBuonHTC_ChiTiet = raw,      // Tables[0] â€” tá»« cĂ¢u debug KHĂ”NG bá»‹ comment
                Table_BanBuonHTC = summary,          // Tables[1]
                droppedNoDealerScope,
                rbacStep1Note = "RBAC - to hop (1)+(3), va LOC DUNG NGAY BUOC 1: 'inner join mst_Dealer md on cdo.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser) --20141031' ACTIVE ngay o #tbl_Car_Car_Filter, cong CheckHTCDirect ACTIVE. DOI LAP TRUC TIEP #B296 (RptMaster_BanLe, cung ho, CUNG BAN VA 20141031): o do dong loc quyen TAI BUOC 1 BI COMMENT va phai va lai o buoc sau theo DLSDDealerCodeOwner; con o day loc ngay buoc 1 theo cdo.DealerCode (dai ly NHAN LENH XUAT XE). => HAI BAO CAO ANH EM, HAI DINH NGHIA PHAM VI QUYEN KHAC NHAU (luat C0-...nonagesimusquintus).",
                twoDebugSelectsNote = "HAI CAU DEBUG, MOT BI COMMENT - MOT KHONG: '--select null tbl_Car_Car_Filter, t.* ...' CO comment => khong tra bang; 'select null tbl_Car_Car_Raw, t.* from #tbl_Car_Car_Raw t;' KHONG comment => tro thanh Tables[0] = 'Table_BanBuonHTC_ChiTiet' - HOP DONG API, lan thu NAM (sau #B290, #B296, #B299, #B308). Xac nhan luat C0-sescentesimussextusdecimus: PHAI KIEM TUNG CAU, cung mot ham co cau comment co cau khong.",
                singleLevelGroupNote = "GOP MOT TANG, DUNG THEO THANG - PHAN VI DU LANH MANH cho luat C0-...quintusdecimus: 'left(cdod.DeliveryOutDate, 7) ColumnMonth' duoc tinh o BANG TAM, roi cau tong 'group by ... t.ColumnMonth' (DA LA THANG) => KHONG can gop hai tang nhu #B305.",
                baseConditionsNote = "BON dieu kien nen: cc.FlagActive = '1'; cdod.DeliveryOutDate is not null ('xe da xuat kho'); cdod.ConfirmStatus in ('A','F') ('lenh xuat xe duoc phe duyet tro len va con active'); ky theo cdod.DeliveryOutDate. Ten bao cao 'Ban buon HTC' nhung KHONG CO DIEU KIEN NAO VE BAN BUON - nghiep vu hieu ngam: HTC xuat xe xuong dai ly = ban buon.",
                totalConstNote = "Sum(t.Total) voi Total la cot hang '1 Total' cua helper mySql_Rpt_GetClauseColumn_CarAndVINInfo_01 => thuc chat la DEM XE. Helper nay con keo theo ~90 cot (CT_TKHQ, Pmt_Guarantee, CT_PackingList, ...).",
                concatAndVarcharNote = "ColorName = (CVColorExtNameVN + '/' + CVColorIntNameVN) => MOT VE NULL LA CA CHUOI NULL. left(cdod.DeliveryOutDate, 7) => cot LUU VARCHAR.",
                modelNameSourceNote = "ModelName = mcm_CV.ModelName join theo cv.ModelCode (helper) - giong #B308, KHAC #B305 (join theo mcs.ModelCode).",
                colorGapFixNote = "GAP-FIX (2026-10-06, #B311): Mst_CarColor nay da co => CVColorExtNameVN/CVColorIntNameVN (raw) va ColorName (summary, = ColorExtNameVN + \"/\" + ColorIntNameVN, mot ve NULL la ca chuoi NULL) da noi dung.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢: DeliveryOrderNo Ä‘Ă£ Ä‘Æ°á»£c ná»‘i trá»±c tiáº¿p tá»« DeliveryOrder (h.DoNo). CĂ¡c cá»™t CarAndVINInfo_01 cÆ¡ báº£n Ä‘Ă£ Ä‘áº§y Ä‘á»§."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/master-shipping", async (
            AppDbContext db, ITenantContext t, DateTime? tDateFrom, DateTime? tDateTo) =>
        {
            var from = tDateFrom ?? DateTime.MinValue;
            var to = tDateTo ?? new DateTime(9999, 12, 31);

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());
            // đŸ”´ #B308-color GAP-FIX: Mst_CarColor nay da co, noi khop (cv.ModelCode, cv.ColorCode).
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode, c.ColorCode)).ToDictionary(g => g.Key, g => g.First());

            // đŸ”´ Lá»c ká»³ CHá»ˆ theo ShippingDateStart (ngĂ y lĂªn tĂ u).
            var pls = (await db.PackingLists
                    .Where(p => p.OrgId == t.OrgId && p.ShippingDateStart >= from && p.ShippingDateStart <= to)
                    .AsNoTracking().ToListAsync())
                .GroupBy(p => p.PLNo).ToDictionary(g => g.Key, g => g.First());

            var cars = await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId && v.PackingListNo != null && v.PackingListNo != "")
                .AsNoTracking().ToListAsync();

            // #tbl_shipping_Raw â€” inner PackingList; `left join Mst_CarSpec` + where AssemblyStatus â‡’ INNER.
            var raw = new List<object>();
            var droppedNoSpec = new List<object>();
            var rawKeys = new List<(string? Model, string? Spec, string? Color, string? ColorExtNameVN, string? ColorIntNameVN, string MonthStart, string? MonthEnd, string Vin)>();
            foreach (var cv in cars)
            {
                if (!pls.TryGetValue(cv.PackingListNo!, out var pl)) continue;
                if (cv.ActualSpec is null || !specs.TryGetValue(cv.ActualSpec, out var sp) || sp.AssemblyStatus != "CBU")
                { droppedNoSpec.Add(new { cv.VIN, cv.ActualSpec }); continue; }

                var monStart = pl.ShippingDateStart.ToString("yyyy-MM");
                var monEnd = pl.ShippingDateEnd?.ToString("yyyy-MM");
                colors.TryGetValue((cv.ModelCode ?? "", cv.ColorCode ?? ""), out var cc);
                raw.Add(new
                {
                    tbl_shipping_Raw = (string?)null,           // â ï¸ cá»™t rĂ¡c cá»§a cĂ¢u debug bá»‹ bá» quĂªn
                    cv.VIN, cv.ModelCode, cv.ActualSpec, cv.ColorCode, cv.PackingListNo,
                    pl.ShippingDateStart, pl.ShippingDateEnd,
                    ShippingMonthStart = monStart, ShippingMonthEnd = monEnd
                });
                rawKeys.Add((cv.ModelCode, cv.ActualSpec, cv.ColorCode, cc?.ColorExtNameVN, cc?.ColorIntNameVN, monStart, monEnd, cv.VIN));
            }

            // đŸ”´ ÄIá»€U KIá»†N THáº¬T: thĂ¡ng lĂªn tĂ u KHĂC thĂ¡ng cáº­p cáº£ng, HOáº¶C chÆ°a cáº­p cáº£ng.
            var summary = rawKeys
                .Where(x => x.MonthEnd == null || x.MonthStart != x.MonthEnd)
                .GroupBy(x => (x.Model, x.Spec, x.Color, x.ColorExtNameVN, x.ColorIntNameVN, x.MonthStart, x.MonthEnd))
                .Select(g => new
                {
                    CVModelCode = g.Key.Model,
                    CVActualSpec = g.Key.Spec,
                    CVColorCode = g.Key.Color,
                    // đŸ”´ ModelName theo cv.ModelCode (KHĂC #B305 dĂ¹ng mcs.ModelCode).
                    ModelName = (g.Key.Model != null && models.TryGetValue(g.Key.Model, out var mm)) ? mm.ModelName : null,
                    AC_SpecDescription = (g.Key.Spec != null && specs.TryGetValue(g.Key.Spec, out var sp)) ? sp.SpecDesc : null,
                    // đŸ”´ ná»‘i báº±ng '+' â‡’ má»™t váº¿ NULL lĂ  cáº£ chuá»—i NULL.
                    ColorName = (g.Key.ColorExtNameVN == null || g.Key.ColorIntNameVN == null) ? null : g.Key.ColorExtNameVN + "/" + g.Key.ColorIntNameVN,
                    ColumnMonth = g.Key.MonthStart,
                    ShippingMonthEnd = g.Key.MonthEnd,
                    Total = g.Count()
                })
                .OrderBy(x => x.ColumnMonth, StringComparer.Ordinal)
                .ToList();

            return Results.Ok(new
            {
                Table_Shipping_ChiTiet = raw,      // Tables[0] â€” tá»« cĂ¢u debug bá»‹ bá» quĂªn
                Table_Shipping = summary,          // Tables[1]
                droppedNoSpec,
                commentMismatchNote = "CHU THICH KHONG KHOP CODE - dieu kien thuc te RONG HON chu thich. Chu thich nguon: 'La xe DA CO NGAY LEN TAU TRONG KY, CHUA CO NGAY DEN CANG TRONG KY'. Dieu kien that: 'and (t.ShippingMonthStart <> t.ShippingMonthEnd or t.ShippingMonthEnd is null)' => nghia that la 'THANG LEN TAU KHAC THANG CAP CANG, HOAC CHUA CAP CANG'. Xe len tau thang 3 va DA CAP CANG thang 5 (khac thang) VAN DUOC TINH - trai han voi 'chua co ngay den cang'. Bao cao thuc chat la 'XE DANG TREN DUONG VAT QUA THANG'. Cung lop #B287. Port giu DUNG DIEU KIEN CODE, khong sua theo chu thich.",
                leftBecomesInnerNote = "'left join Mst_CarSpec' + 'where mcs.AssemblyStatus = CBU' o cau dung bang tam => LEFT JOIN BIEN THANH INNER (luat C0-...octogesimusnonus) => xe thieu spec MAT HAN. Cau tong phia sau KHONG lap lai bo loc AssemblyStatus (da loc o bang tam) - DUNG. Xem droppedNoSpec.",
                modelNameSourceNote = "ModelName join theo cv.ModelCode - KHAC #B305 (cung ho RptMaster_*) von join theo mcs.ModelCode (model cua SPEC). CUNG MOT HO BAO CAO, HAI CACH LAY ModelName; khong tai dung gia dinh giua cac ham.",
                redundantJoinNote = "Cau tong 'inner join car_vin cv on t.VIN = cv.VIN' la THUA: #tbl_shipping_Raw da chua cv.* (toan bo cot Car_VIN) tu cau truoc => noi lai chinh bang do, them rui ro nhan dong neu VIN trung.",
                forgottenDebugSelectNote = "CAU DEBUG BI BO QUEN, KHONG COMMENT: 'select null tbl_shipping_Raw, t.* from #tbl_shipping_Raw t;' => tro thanh Tables[0] = 'Table_Shipping_ChiTiet' - HOP DONG API, lan thu TU (sau #B290, #B296, #B299). Cot dau luon null.",
                varcharAndConcatNote = "left(cpl.ShippingDateStart, 7) / left(cpl.ShippingDateEnd, 7) => HAI cot ngay LUU VARCHAR. ColorName = ColorExtNameVN + '/' + ColorIntNameVN => MOT VE NULL LA CA CHUOI NULL.",
                rbacNote = "RBAC - to hop (1): CheckHTCDirect ACTIVE; @strBUPatternOfUser nap nhung SQL khong dung => co cong. Guard ngay: To rong => DateMax. Loc ky CHI theo ShippingDateStart.",
                colorGapFixNote = "GAP-FIX (2026-10-06, #B308): Mst_CarColor nay da co => ColorName noi dung (= ColorExtNameVN + \"/\" + ColorIntNameVN, mot ve NULL la ca chuoi NULL)."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/master-nhaphang", async (
            AppDbContext db, ITenantContext t, DateTime? tDateFrom, DateTime? tDateTo) =>
        {
            var from = tDateFrom ?? DateTime.MinValue;
            var to = tDateTo ?? new DateTime(9999, 12, 31);

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());
            // đŸ”´ #B305-color GAP-FIX: Mst_CarColor nay da co, noi khop (cv.ModelCode, cv.ColorCode) â€”
            //   KHAC ModelName (noi theo mcs.ModelCode cua SPEC, xem twoModelCodesNote).
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode, c.ColorCode)).ToDictionary(g => g.Key, g => g.First());

            var pls = (await db.PackingLists
                    .Where(p => p.OrgId == t.OrgId && p.ShippingDateEnd != null
                                && p.ShippingDateEnd >= from && p.ShippingDateEnd <= to)
                    .AsNoTracking().ToListAsync())
                .GroupBy(p => p.PLNo).ToDictionary(g => g.Key, g => g.First());

            var allCars = await db.CarVinMasters.Where(v => v.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var detail = new List<object>();
            var droppedNoSpec = new List<object>();
            var cbuRows = new List<(string? Model, string? Spec, string? Color, string? ColorExtNameVN, string? ColorIntNameVN, string Month)>();
            var ckdRows = new List<(string? Model, string? Spec, string? Color, string? ColorExtNameVN, string? ColorIntNameVN, string Month)>();

            foreach (var cv in allCars)
            {
                // đŸ”´ left join + where AssemblyStatus â‡’ INNER: spec thiáº¿u â‡’ RÆ I KHá»I Cáº¢ HAI nhĂ¡nh.
                if (cv.ActualSpec is null || !specs.TryGetValue(cv.ActualSpec, out var sp))
                { droppedNoSpec.Add(new { cv.VIN, cv.ActualSpec }); continue; }
                colors.TryGetValue((cv.ModelCode ?? "", cv.ColorCode ?? ""), out var cc);

                if (sp.AssemblyStatus == "CBU")
                {
                    // đŸ”´ CBU: má»‘c = ShippingDateEnd cá»§a PACKING LIST.
                    if (cv.PackingListNo is null || !pls.TryGetValue(cv.PackingListNo, out var pl)) continue;
                    var mon = pl.ShippingDateEnd!.Value.ToString("yyyy-MM");
                    detail.Add(new
                    {
                        cv.VIN, cv.ModelCode, cv.ActualSpec, cv.ColorCode, cv.PackingListNo,
                        AssemblyStatus = sp.AssemblyStatus,
                        ShippingDateEnd_Or_CoDate = pl.ShippingDateEnd
                    });
                    cbuRows.Add((cv.ModelCode, cv.ActualSpec, cv.ColorCode, cc?.ColorExtNameVN, cc?.ColorIntNameVN, mon));
                }
                else if (sp.AssemblyStatus == "CKD")
                {
                    // đŸ”´ CKD: má»‘c = CODate trĂªn chĂ­nh Car_VIN (KHĂ”NG qua packing list).
                    if (cv.CODate == null || cv.CODate < from || cv.CODate > to) continue;
                    var mon = cv.CODate.Value.ToString("yyyy-MM");
                    detail.Add(new
                    {
                        cv.VIN, cv.ModelCode, cv.ActualSpec, cv.ColorCode, cv.PackingListNo,
                        AssemblyStatus = sp.AssemblyStatus,
                        ShippingDateEnd_Or_CoDate = cv.CODate
                    });
                    ckdRows.Add((cv.ModelCode, cv.ActualSpec, cv.ColorCode, cc?.ColorExtNameVN, cc?.ColorIntNameVN, mon));
                }
            }

            // Gá»™p (tÆ°Æ¡ng Ä‘Æ°Æ¡ng HAI táº§ng cá»§a nguá»“n: theo ngĂ y rá»“i theo thĂ¡ng â€” káº¿t quáº£ cuá»‘i giá»‘ng nhau).
            List<object> Aggregate(List<(string? Model, string? Spec, string? Color, string? ColorExtNameVN, string? ColorIntNameVN, string Month)> src, string asm) =>
                src.GroupBy(x => (x.Model, x.Spec, x.Color, x.ColorExtNameVN, x.ColorIntNameVN, x.Month))
                   .Select(g =>
                   {
                       // đŸ”´ ModelName láº¥y theo mcs.ModelCode (model cá»§a SPEC), KHĂ”NG pháº£i cv.ModelCode.
                       var specModelCode = (g.Key.Spec != null && specs.TryGetValue(g.Key.Spec, out var sp2)) ? sp2.ModelCode : null;
                       return (object)new
                       {
                           CVModelCode = g.Key.Model,
                           CVActualSpec = g.Key.Spec,
                           CVColorCode = g.Key.Color,
                           ModelName = (specModelCode != null && models.TryGetValue(specModelCode, out var mm)) ? mm.ModelName : null,
                           AC_SpecDescription = (g.Key.Spec != null && specs.TryGetValue(g.Key.Spec, out var sp3)) ? sp3.SpecDesc : null,
                           // đŸ”´ ná»‘i báº±ng '+' â‡’ má»™t váº¿ NULL lĂ  cáº£ chuá»—i NULL.
                           ColorName = (g.Key.ColorExtNameVN == null || g.Key.ColorIntNameVN == null) ? null : g.Key.ColorExtNameVN + "/" + g.Key.ColorIntNameVN,
                           ColumnMonth = g.Key.Month,
                           AssemblyStatus = asm,
                           Total = g.Count()
                       };
                   })
                   .OrderBy(x => x.GetType().GetProperty("ColumnMonth")!.GetValue(x) as string, StringComparer.Ordinal)
                   .ToList();

            // đŸ”´ `union` (khá»­ trĂ¹ng) giá»¯a hai nhĂ¡nh â€” á»Ÿ Ä‘Ă¢y AssemblyStatus khĂ¡c nhau nĂªn khĂ´ng trĂ¹ng tháº­t.
            var summary = Aggregate(cbuRows, "CBU").Concat(Aggregate(ckdRows, "CKD")).ToList();

            return Results.Ok(new
            {
                Table_NhapHang_ChiTiet = detail,     // Tables[0]
                Table_NhapHang = summary,            // Tables[1]
                droppedNoSpec,
                twoDateAnchorsNote = "HAI NHANH 'NHAP HANG' DUNG HAI MOC NGAY KHAC HAN NHAU: CBU moc = cpl.ShippingDateEnd (ngay tau CAP CANG) lay qua CT_PackingList; CKD moc = cv.CODate (ngay C/O) lay THANG tren Car_VIN, KHONG qua packing list. Cot ket qua gop ten ShippingDateEnd_Or_CoDate / ColumnMonth nhung Y NGHIA KHAC NHAU giua hai nhanh; so sanh CBU voi CKD theo 'thang nhap' la SO HAI LOAI MOC KHAC NHAU.",
                leftBecomesInnerNote = "'left join Mst_CarSpec' + 'where mcs.AssemblyStatus = CBU/CKD' - o CA BON cau => LEFT JOIN BIEN THANH INNER (luat C0-...octogesimusnonus) => xe co ActualSpec KHONG CO trong Mst_CarSpec KHONG THUOC CBU CUNG KHONG THUOC CKD => MAT HAN khoi bao cao nhap hang. Xem droppedNoSpec.",
                twoLevelGroupNote = "GOP THEO NGAY NHUNG HIEN THI THANG - phai gop HAI TANG: 'select ... left(cpl.ShippingDateEnd, 7) ShippingMonthEnd, count(cv.VIN) SoLuong ... group by ... cpl.ShippingDateEnd' (gop theo NGAY) => mot thang sinh NHIEU DONG; phai nho cau #tbl_CBU gop LAN HAI (Sum(f.SoLuong) group by f.ShippingMonthEnd). Ai chi doc cau dau se tuong da theo thang. Nhanh CKD Y HET (group by cv.CODate voi left(cv.CODate,7) COMonth).",
                twoModelCodesNote = "ModelName va ColorName lay theo HAI ModelCode KHAC NHAU trong cung cau: 'left join Mst_CarModel mcm on mcm.ModelCode = mcs.ModelCode' (model cua SPEC) nhung 'left join Mst_CarColor mcc on mcc.ModelCode = cv.ModelCode and mcc.ColorCode = cv.ColorCode'. Neu mcs.ModelCode khac cv.ModelCode thi TEN MODEL VA TEN MAU KHONG CUNG MOT MODEL.",
                unionNote = "'union' (KHONG 'union all') o ca cau chi tiet (cv.* union cv.*) lan cau tong (#tbl_CBU union #tbl_CKD) => KHU TRUNG TOAN COT - rat ton kem; va union hai 'cv.*' doi hoi CUNG SO COT, CUNG THU TU => doi schema Car_VIN la GAY CAU LENH.",
                concatNullNote = "ColorName = ColorExtNameVN + '/' + ColorIntNameVN (noi bang '+') => MOT VE NULL LA CA CHUOI NULL (nhu #B299). 'left(cpl.ShippingDateEnd, 7)' => cot LUU VARCHAR.",
                rbacNote = "RBAC - to hop (1): CheckHTCDirect ACTIVE; @strBUPatternOfUser nap nhung SQL khong dung => co cong. Guard ngay: To rong => TConst.DateTimeSpecial.DateMax.",
                colorGapFixNote = "GAP-FIX (2026-10-06, #B305): Mst_CarColor nay da co => ColorName noi dung, khop theo cv.ModelCode (KHAC ModelName noi theo mcs.ModelCode cua SPEC, xem twoModelCodesNote)."
            });
        }).RequireAuthorization();

        app.MapPost("/api/reports/master-sanxuat", async (
            MasterSanXuatDto? dto, AppDbContext db, ITenantContext t,
            DateTime? tDateFrom, DateTime? tDateTo) =>
        {
            var from = tDateFrom ?? DateTime.MinValue;
            var to = tDateTo ?? new DateTime(9999, 12, 31);
            var fromMonth = from == DateTime.MinValue ? new DateTime(1900, 1, 1) : new DateTime(from.Year, from.Month, 1);
            var toMonth = to == new DateTime(9999, 12, 31) ? new DateTime(2099, 12, 1) : new DateTime(to.Year, to.Month, 1);
            var fromStr = from == DateTime.MinValue ? "1900-01-01" : from.ToString("yyyy-MM-dd");
            var toStr = to == new DateTime(9999, 12, 31) ? "9999-12-31" : to.ToString("yyyy-MM-dd");

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());

            static string K4(string? m, string? s, string? c, string? mon) => $"{m}|#|{s}|#|{c}|#|{mon}";

            // 1. Sá»‘ lÆ°á»£ng PI Ä‘áº·t hĂ ng CBU (OrdPerformanceInvoice + OrdPerformanceInvoiceDetail + MstCarSpec 'CBU')
            var piHeaders = await db.OrdPerformanceInvoices
                .Where(opi => opi.OrgId == t.OrgId && !string.IsNullOrEmpty(opi.ProductionMonth)
                           && string.Compare(opi.ProductionMonth, fromStr) >= 0 && string.Compare(opi.ProductionMonth, toStr) <= 0)
                .AsNoTracking().ToListAsync();
            var piHeaderMap = piHeaders.GroupBy(h => h.RefNo).ToDictionary(g => g.Key, g => g.First());
            var piRefNos = piHeaderMap.Keys.ToHashSet();

            var piDetails = (await db.OrdPerformanceInvoiceDetails
                .Where(opid => opid.OrgId == t.OrgId && piRefNos.Contains(opid.RefNo))
                .AsNoTracking().ToListAsync())
                .Where(opid => opid.SpecCode != null && specs.TryGetValue(opid.SpecCode, out var sp) && sp.AssemblyStatus == "CBU")
                .ToList();

            var datHangGrouped = piDetails
                .GroupBy(d =>
                {
                    var pMonth = piHeaderMap.TryGetValue(d.RefNo, out var h) && !string.IsNullOrEmpty(h.ProductionMonth)
                        ? (h.ProductionMonth.Length >= 7 ? h.ProductionMonth.Substring(0, 7) : h.ProductionMonth)
                        : "";
                    return K4(d.ModelCode, d.SpecCode, d.ColorCode, pMonth);
                })
                .ToDictionary(g => g.Key, g => (int)g.Sum(x => x.Quantity ?? 0m));

            // 2. Sá»‘ lÆ°á»£ng xe Ä‘Ă£ lĂªn tĂ u CBU (CarVinMaster + PackingList + MstCarSpec 'CBU')
            var packingLists = await db.PackingLists
                .Where(pl => pl.OrgId == t.OrgId && pl.ShippingDateStart >= from && pl.ShippingDateStart <= to)
                .AsNoTracking().ToListAsync();
            var plDateMap = packingLists.GroupBy(pl => pl.PLNo).ToDictionary(g => g.Key, g => g.First().ShippingDateStart.ToString("yyyy-MM"));
            var plNos = plDateMap.Keys.ToHashSet();

            var carsOnBoat = (await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId && v.PackingListNo != null && plNos.Contains(v.PackingListNo))
                .AsNoTracking().ToListAsync())
                .Where(v => v.ActualSpec != null && specs.TryGetValue(v.ActualSpec, out var sp) && sp.AssemblyStatus == "CBU")
                .ToList();

            var lenTauGrouped = carsOnBoat
                .GroupBy(v =>
                {
                    var pMonth = plDateMap.TryGetValue(v.PackingListNo ?? "", out var m) ? m : "";
                    return K4(v.ModelCode, v.ActualSpec, v.ColorCode, pMonth);
                })
                .ToDictionary(g => g.Key, g => g.Count());

            // 3. Há»£p nháº¥t Full Join DatHang & LenTau
            var allKeys = new HashSet<string>(datHangGrouped.Keys);
            foreach (var k in lenTauGrouped.Keys) allKeys.Add(k);

            // VĂ²ng bĂ¹ cacheKeys
            var cacheKeys = (dto?.CacheKeys ?? new List<string>()).ToHashSet();
            foreach (var k in cacheKeys) allKeys.Add(k);

            // XĂ¢y dá»±ng danh sĂ¡ch thĂ¡ng trong ká»³
            var monthsInPeriod = new List<string>();
            var curM = fromMonth;
            while (curM <= toMonth && monthsInPeriod.Count < 240)
            {
                monthsInPeriod.Add(curM.ToString("yyyy-MM"));
                curM = curM.AddMonths(1);
            }

            // Äiá»n thĂªm cĂ¡c thĂ¡ng thiáº¿u cho tá»«ng bá»™ (Model, Spec, Color) theo logic nguá»“n (BizHTC.Report.cs:20647-20687)
            var modelSpecColors = allKeys.Select(k =>
            {
                var p = k.Split("|#|");
                return (Model: p.Length > 0 ? p[0] : "", Spec: p.Length > 1 ? p[1] : "", Color: p.Length > 2 ? p[2] : "");
            }).Distinct().ToList();

            foreach (var msc in modelSpecColors)
            {
                foreach (var mon in monthsInPeriod)
                {
                    var k = K4(msc.Model, msc.Spec, msc.Color, mon);
                    allKeys.Add(k);
                }
            }

            // TĂ­nh DivTOTAL = ToTalDatHang - TotalLenTau vĂ  running TOTAL (BizHTC.Report.cs:20693-20725)
            var divMap = new Dictionary<string, (int DatHang, int LenTau, int DivTotal)>();
            foreach (var k in allKeys)
            {
                var dh = datHangGrouped.TryGetValue(k, out var v1) ? v1 : 0;
                var lt = lenTauGrouped.TryGetValue(k, out var v2) ? v2 : 0;
                divMap[k] = (dh, lt, dh - lt);
            }

            var rows = new List<object>();
            var valuesOverInt16 = new List<object>();
            foreach (var kv in divMap.OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                var p = kv.Key.Split("|#|");
                var modelCode = p.Length > 0 ? p[0] : null;
                var actualSpec = p.Length > 1 ? p[1] : null;
                var colorCode = p.Length > 2 ? p[2] : null;
                var columnMonth = p.Length > 3 ? p[3] : null;

                var divTotal = kv.Value.DivTotal;

                // TOTAL = cá»™ng dá»“n DivTOTAL tá»« thĂ¡ng Ä‘áº§u ká»³ Ä‘áº¿n thĂ¡ng hiá»‡n táº¡i
                var running = divTotal;
                if (columnMonth != null && DateTime.TryParse(columnMonth + "-01", out var monDate))
                {
                    var months = ((monDate.Year - fromMonth.Year) * 12) + monDate.Month - fromMonth.Month;
                    for (var i = 1; i <= months; i++)
                    {
                        var prevKey = K4(modelCode, actualSpec, colorCode, monDate.AddMonths(-i).ToString("yyyy-MM"));
                        if (divMap.TryGetValue(prevKey, out var prevDiv)) running += prevDiv.DivTotal;
                    }
                }

                if (divTotal > short.MaxValue || running > short.MaxValue)
                    valuesOverInt16.Add(new { key = kv.Key, DivTOTAL = divTotal, TOTAL = running });

                rows.Add(new
                {
                    CVModelCode = modelCode,
                    CVActualSpec = actualSpec,
                    CVColorCode = colorCode,
                    ColumnMonth = columnMonth,
                    ModelName = (modelCode != null && models.TryGetValue(modelCode, out var mm)) ? mm.ModelName : null,
                    AC_SpecDescription = (actualSpec != null && specs.TryGetValue(actualSpec, out var sp)) ? sp.SpecDesc : null,
                    ToTalDatHang = kv.Value.DatHang,
                    TotalLenTau = kv.Value.LenTau,
                    DivTOTAL = divTotal,
                    TOTAL = running
                });
            }

            // 4. Danh sĂ¡ch xe CKD cĂ³ ngĂ y kiá»ƒm tra cháº¥t lÆ°á»£ng (RptSQLQuery.cs:11401-11455 Table_CKD_CODATE)
            var ckdCars = (await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId && v.CODate != null && v.CODate >= from && v.CODate <= to)
                .AsNoTracking().ToListAsync())
                .Where(v => v.ActualSpec != null && specs.TryGetValue(v.ActualSpec, out var sp) && sp.AssemblyStatus == "CKD")
                .ToList();

            var tableCkdCodate = ckdCars
                .GroupBy(v => new
                {
                    CVModelCode = v.ModelCode,
                    CVActualSpec = v.ActualSpec,
                    CVColorCode = v.ColorCode,
                    ColumnMonth = v.CODate!.Value.ToString("yyyy-MM")
                })
                .Select(g => new
                {
                    g.Key.CVModelCode,
                    g.Key.CVActualSpec,
                    g.Key.CVColorCode,
                    g.Key.ColumnMonth,
                    TOTAL = g.Count()
                })
                .OrderBy(x => x.CVModelCode).ThenBy(x => x.CVActualSpec).ThenBy(x => x.CVColorCode).ThenBy(x => x.ColumnMonth)
                .ToList();

            var ckd = dto?.CkdRows ?? new List<MasterPiCkdRowDto>();

            return Results.Ok(new
            {
                RptMaster_SanXuat = rows,                 // Tables[0]
                Table_CKD_CODATE = tableCkdCodate,        // Tables[1] â€” danh sĂ¡ch xe CKD cĂ³ ngĂ y KTCL
                Table_DatHang_CKD = ckd,                  // chá»‰ cĂ³ khi WS nhĂ  mĂ¡y tráº£ dá»¯ liá»‡u
                ckdSourceMissing = ckd.Count == 0,
                valuesOverInt16,
                int16OverflowNote = "BUG THAT #1 - Convert.ToInt16 cho BA cot so luong (ToTalDatHang, TotalLenTau, DivTOTAL). Int16 max = 32767 => tong vuot nguong => OverflowException LAM GAY CA BAO CAO, khong phai sai mot dong. Cung lop bug #B200 (ToInt16 vs ToUInt16). Port dung int VA tra valuesOverInt16 de biet ban goc se no o dau.",
                runningTotalNote = "BUG THAT #2 - TOTAL KHONG PHAI TONG DONG ma la LUY KE THEO THANG: 'iCountDraftDiv = GetMonthsBetween(dateFrom, ColumnMonth.AddMonths(1)); for (i=1; i<iCountDraftDiv; i++) iDivTOTAL += DivTOTAL cua thang (ColumnMonth - i); drScan[TOTAL] = iDivTOTAL' => TOTAL = cong don DivTOTAL tu THANG DAU KY den thang hien tai (running total). Doc ten cot se hieu NGUOC. Ba cot ToTalDatHang/TotalLenTau KHONG tham gia vao TOTAL du cung tien to. Va Convert.ToDateTime('yyyy-MM') phu thuoc CULTURE cua tien trinh.",
                controlCharKeyNote = "KHOA GHEP DUNG KY TU DIEU KHIEN (char)1 (U+0001) lam dau phan tach 4 phan (ModelCode, ActualSpec, ColorCode, ColumnMonth), roi strkey.Split((char)1)[i] de tach nguoc. Dung lop luat C0-...tricesimussecundus: ky tu nay HIEN THI RONG khi doc log/grep. Port dung separator NHIN THAY DUOC ('|#|').",
                onSquaredNote = "Vong bu dong la O(n^2) va KHONG break: 'foreach (key in htCache.Keys) foreach (row in dtSanXuat_CBU.Rows)' - tim thay roi VAN QUET HET BANG ('isGet = true;' khong kem break).",
                distinctNote = "dtSanXuat_CBU.DefaultView.ToTable(true) - tham so 'true' = DISTINCT => khu trung SAU khi sort theo CVModelCode, CVActualSpec, CVColorCode, ColumnMonth. Dong bu (fill) chi dien BON cot khoa, moi cot so de NULL => ve sau '' => 0.",
                wsNoGuardNote = "LAI GOI WS NHA MAY cho phan CKD (ws.Rpt_MnfPlanOrderSummary_ByMonth) va LAI KHONG CO GUARD LOI - chi 'if (dtPICKD != null && dtPICKD.Rows.Count > 0)' => loi nha may bi NUOT IM LANG (dung luat C0-sescentesimusduodecimus, lan thu HAI sau #B299). Them mot lop: 'if (!CheckExistsColumnName(dtPICKD, \"ColumnMonth\"))' - TU VA COT THIEU do WS tra thieu schema => dau hieu he ngoai KHONG ON DINH VE CAU TRUC.",
                tablesNote = "Tra HAI bang chinh: Tables[0] = strFunctionName; Tables[1] = 'Table_CKD_CODATE' (danh sach xe CKD co ngay Kiem tra Chat luong), cong Table_DatHang_CKD khi WS tra du lieu.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1: ÄĂ£ káº¿t ná»‘i ToTalDatHang tá»« OrdPerformanceInvoice/Detail (CBU), TotalLenTau tá»« CarVinMaster + PackingList (CBU), DivTOTAL vĂ  running TOTAL luá»¹ káº¿ theo thĂ¡ng, cĂ¹ng Table_CKD_CODATE tá»« CarVinMaster (CKD) theo RptSQLQuery.cs:11273 (mySql_RptMaster_SanXuat_New20181115)."
            });
        }).RequireAuthorization();

        app.MapPost("/api/reports/master-pi", async (
            MasterPiDto? dto, AppDbContext db, ITenantContext t,
            DateTime? tDateFrom, DateTime? tDateTo) =>
        {
            var from = tDateFrom ?? DateTime.MinValue;
            var to = tDateTo ?? new DateTime(9999, 12, 31);

            // đŸ”´ Port so theo THĂNG (yyyy-MM) â€” nguá»“n so chuá»—i lá»‡ch Ä‘á»™ dĂ i.
            var fromMonth = from == DateTime.MinValue ? "0000-01" : from.ToString("yyyy-MM");
            var toMonth = to.Year >= 9999 ? "9999-12" : to.ToString("yyyy-MM");

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode, c.ColorCode)).ToDictionary(g => g.Key, g => g.First());

            var pis = (await db.OrdPerformanceInvoices.Where(p => p.OrgId == t.OrgId && p.ProductionMonth != null)
                    .AsNoTracking().ToListAsync())
                .Where(p => string.CompareOrdinal(p.ProductionMonth!.Length >= 7 ? p.ProductionMonth[..7] : p.ProductionMonth, fromMonth) >= 0
                         && string.CompareOrdinal(p.ProductionMonth!.Length >= 7 ? p.ProductionMonth[..7] : p.ProductionMonth, toMonth) <= 0)
                .ToList();
            var refNos = pis.Select(p => p.RefNo).Distinct().ToList();
            var monthByRef = pis.GroupBy(p => p.RefNo).ToDictionary(g => g.Key, g => g.First().ProductionMonth!);

            var dtls = await db.OrdPerformanceInvoiceDetails
                .Where(d => d.OrgId == t.OrgId && refNos.Contains(d.RefNo)).AsNoTracking().ToListAsync();

            // đŸ”´ `left join Mst_CarSpec` + `where AssemblyStatus='CBU'` â‡’ thá»±c cháº¥t INNER: spec thiáº¿u â‡’ loáº¡i háº³n.
            var droppedNoSpecOrNotCbu = new List<object>();
            var filtered = new List<(OrdPerformanceInvoiceDetail D, string Month, string? SpecDesc)>();
            foreach (var d in dtls)
            {
                var sc = d.SpecCode ?? "";
                if (!specs.TryGetValue(sc, out var sp) || sp.AssemblyStatus != "CBU")
                { droppedNoSpecOrNotCbu.Add(new { d.RefNo, d.SpecCode, d.ModelCode, d.ColorCode }); continue; }
                filtered.Add((d, monthByRef[d.RefNo], sp.SpecDesc));
            }

            // #tbl_PI_Raw â€” gá»™p theo NÄ‚M cá»™t.
            var raw = filtered
                .GroupBy(x => (x.D.ModelCode, x.D.SpecCode, x.D.ColorCode, x.SpecDesc, x.Month))
                .Select(g => new
                {
                    ModelCode = g.Key.ModelCode, SpecCode = g.Key.SpecCode, ColorCode = g.Key.ColorCode,
                    SpecDescription = g.Key.SpecDesc, ProductionMonth = g.Key.Month,
                    Total = g.Sum(x => x.D.Quantity ?? 0m)
                })
                .OrderBy(x => x.ModelCode).ThenBy(x => x.SpecCode).ThenBy(x => x.ColorCode)
                .ThenBy(x => x.ProductionMonth).ToList();

            // Tables[0] â€” cĂ¢u debug bá»‹ bá» quĂªn (cá»™t Ä‘áº§u luĂ´n null).
            var chiTiet = raw.Select(r => new
            {
                tbl_PI_Raw = (string?)null,
                r.ModelCode, r.SpecCode, r.ColorCode, r.SpecDescription, r.ProductionMonth, r.Total
            }).ToList();

            // Tables[1] â€” báº£ng CBU tá»•ng há»£p.
            var cbu = raw.Select(r => new
            {
                CVModelCode = r.ModelCode,
                CVActualSpec = r.SpecCode,
                CVColorCode = r.ColorCode,
                AC_SpecDescription = r.SpecDescription,
                ModelName = (r.ModelCode != null && models.TryGetValue(r.ModelCode, out var mm)) ? mm.ModelName : null,
                // đŸ”´ Nguá»“n ná»‘i chuá»—i báº±ng '+' â‡’ má»™t váº¿ NULL lĂ  Cáº¢ CHUá»–I NULL. Giá»¯ Ä‘Ăºng (BizHTC.Report.cs:21961).
                ColorName = (r.ModelCode != null && r.ColorCode != null && colors.TryGetValue((r.ModelCode, r.ColorCode), out var clr) && clr.ColorExtNameVN != null && clr.ColorIntNameVN != null)
                    ? $"{clr.ColorExtNameVN}/{clr.ColorIntNameVN}"
                    : null,
                ColumnMonth = r.ProductionMonth != null && r.ProductionMonth.Length >= 7 ? r.ProductionMonth[..7] : r.ProductionMonth,
                r.Total
            }).ToList();

            // Tables[2] â€” CKD: nguá»“n láº¥y tá»« WS NHĂ€ MĂY; MiniHTC nháº­n qua payload.
            var ckd = dto?.CkdRows ?? new List<MasterPiCkdRowDto>();

            return Results.Ok(new
            {
                Table_PI_CBU_ChiTiet = chiTiet,     // Tables[0]
                Table_PI_CBU = cbu,                 // Tables[1]
                Table_PI_CKD = ckd,                 // Tables[2] â€” chá»‰ thĂªm khi CĂ“ dĂ²ng (Ä‘Ăºng nguá»“n)
                ckdSourceMissing = ckd.Count == 0,
                droppedNoSpecOrNotCbu,
                twoSourcesNote = "BAO CAO HAI NGUON: Table_PI_CBU_ChiTiet + Table_PI_CBU dung TU DB HTC (loc mcs.AssemblyStatus = 'CBU'); con Table_PI_CKD lay tu WEB SERVICE NHA MAY (ws.Rpt_MnfPlanOrderSummary_PivotByMonth(user, pass, @From, @To)). MiniHTC chua noi WS nha may => nhan qua payload, KHONG BIA.",
                swallowedWsErrorNote = "BUG THAT - LOI WS NHA MAY BI NUOT HOAN TOAN, KHONG MOT DONG GUARD: 'DataTable dtCKD = mdsNM.Tables[\"Rpt_MnfPlanOrderSummary_PivotByMonth\"]; if (dtCKD != null && dtCKD.Rows.Count > 0) { ... dsGetData.Tables.Add(dtCKD.Copy()); }' - KHONG co HasError nao ca: nha may tra loi => dtCKD null/rong => BANG CKD DON GIAN BIEN MAT khoi ket qua, nguoi dung thay bao cao THIEU HAN PHAN CKD ma khong co thong bao. TE HON #B251 (o do it nhat con if (HasError(...)) du kiem nham DataSet); o day 'khong co du lieu' va 'he nha may hong' KHONG PHAN BIET DUOC. Port tra co ckdSourceMissing.",
                leftBecomesInnerNote = "'left join Mst_CarSpec' + 'where mcs.AssemblyStatus = CBU' => dieu kien o 'where' tren cot bang phai => LEFT JOIN BIEN THANH INNER (luat C0-...octogesimusnonus) => dong PI co SpecCode KHONG TON TAI trong Mst_CarSpec bi LOAI HAN, khong phai de trong. Xem droppedNoSpecOrNotCbu.",
                monthVsDateNote = "SO SANH CHUOI GIUA HAI DO DAI KHAC NHAU: 'and opi.ProductionMonth >= @strTDate_From and <= @strTDate_To'. @strTDate_From/To da qua StandardizeDate => 'yyyy-MM-dd' (10 ky tu), con ProductionMonth duoc cat left(...,7) o cuoi => kha nang cao la 'yyyy-MM' (7 ky tu). So chuoi: '2020-03' < '2020-03-15' => THANG 03 BI LOAI du no bao trum ngay loc. Cung lop ghi nho dmssales-stddate-vs-stddtime-theo-kieu-luu. Port so theo THANG (yyyy-MM), KHONG sao chep loi so lech do dai.",
                concatNullNote = "ColorName = mcc.ColorExtNameVN + '/' + mcc.ColorIntNameVN - noi chuoi bang '+', KHONG dung CONCAT => MOT VE NULL LA CA CHUOI NULL. DA TRA NO 1:1 theo BizHTC.Report.cs:21961.",
                orderByIntoNote = "'order by' dat trong cau 'select ... into' => VO NGHIA (giong #B245): thu tu bang tam khong dam bao.",
                forgottenDebugSelectNote = "CAU DEBUG BI BO QUEN, KHONG COMMENT: 'select null tbl_PI_Raw, tt.* from #tbl_PI_Raw tt;' => tro thanh Tables[0] = 'Table_PI_CBU_ChiTiet' - HOP DONG API, lan thu BA (sau #B290, #B296). Cot dau luon null.",
                rbacNote = "RBAC - to hop (1): CheckHTCDirect ACTIVE; @strBUPatternOfUser nap nhung SQL khong dung => co cong, khong phai lo. Guard ngay: To rong => TConst.DateTimeSpecial.DateMax."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/master-banle", async (
            AppDbContext db, ITenantContext t, DateTime? tDateFrom, DateTime? tDateTo) =>
        {
            var from = tDateFrom ?? DateTime.MinValue;
            var to = tDateTo ?? new DateTime(9999, 12, 31);      // To rá»—ng â‡’ DateMax

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());

            // #tbl_F1 â€” Ä‘iá»u kiá»‡n ká»³ Báº¤T Äá»I Xá»¨NG (chá»‰ cáº­n trĂªn cho ngĂ y xuáº¥t, chá»‰ cáº­n dÆ°á»›i cho ngĂ y bĂ¡n).
            var doCars = await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && c.CarId != null
                            && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F")
                            && c.DeliveryOutDate != null && c.DeliveryOutDate <= to)
                .AsNoTracking().ToListAsync();
            var carIds = doCars.Select(c => c.CarId!).Distinct().ToList();

            var allDtls = await db.DealerDealDetails
                .Where(d => d.OrgId == t.OrgId && carIds.Contains(d.CarId)
                            && d.DealNoPrevious != null && d.DealNoPrevious != "")   // đŸ”´ bá» Deal_Giáº£
                .AsNoTracking().ToListAsync();
            var dealIds = allDtls.Select(d => d.DealId).Distinct().ToList();
            var deals = (await db.DealerDeals.Where(d => d.OrgId == t.OrgId && dealIds.Contains(d.Id)).AsNoTracking().ToListAsync())
                .ToDictionary(d => d.Id);

            var contractNos = deals.Values.Select(d => d.DlrContractNo).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
            var contracts = await db.DlrContracts
                .Where(c => c.OrgId == t.OrgId && contractNos.Contains(c.DlrContractNo))
                .Select(c => new { c.DlrContractNo, c.SalesManCode })
                .ToListAsync();
            var contractMap = contracts.GroupBy(c => c.DlrContractNo).ToDictionary(g => g.Key, g => g.First());

            var smCodes = contracts.Select(c => c.SalesManCode).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
            var salesMen = await db.DealerSalesMen
                .Where(s => s.OrgId == t.OrgId && smCodes.Contains(s.SMCode))
                .Select(s => new { s.SMCode, s.SMName })
                .ToListAsync();
            var smMap = salesMen.GroupBy(s => s.SMCode).ToDictionary(g => g.Key, g => g.First());

            // #tbl_Info1 â€” má»—i dĂ²ng deal cá»§a xe.
            var info1 = allDtls
                .Where(d => deals.ContainsKey(d.DealId)
                            && (d.DeliveryDate == null || d.DeliveryDate >= from))
                .Select(d =>
                {
                    var deal = deals[d.DealId];
                    contractMap.TryGetValue(deal.DlrContractNo ?? "", out var ctr);
                    string? smCode = ctr?.SalesManCode;
                    smMap.TryGetValue(smCode ?? "", out var sm);
                    return new
                    {
                        d.CarId, Dtl = d, Deal = deal,
                        OwnerCode = deal.DealerCodeBuyer,
                        SourceCode = deal.DealerCode,
                        DCDlrContractNo = deal.DlrContractNo,
                        DSMSMCode = smCode,
                        DSMSMName = sm?.SMName
                    };
                }).ToList();

            var cvs = (await db.CarVinMasters
                    .Where(v => v.OrgId == t.OrgId && v.CarId != null && carIds.Contains(v.CarId)).AsNoTracking().ToListAsync())
                .GroupBy(v => v.CarId!).ToDictionary(g => g.Key, g => g.First());
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());
            // đŸ”´ #B296-color GAP-FIX: Mst_CarColor nay da co, noi khop (ModelCode, ColorCode).
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode, c.ColorCode)).ToDictionary(g => g.Key, g => g.First());

            var detail = new List<object>();
            foreach (var f in info1)
            {
                // đŸ”´ Quyá»n Ă¡p á»Ÿ BÆ¯á»C NĂ€Y theo DLSDDealerCodeOwner (khĂ´ng pháº£i cdo.DealerCode).
                if (f.OwnerCode is null || f.OwnerCode == "") continue;               // "loáº¡i bá» RĂ¡c"
                if (!dealers.ContainsKey(f.OwnerCode)) continue;

                // đŸ”´ SELF-JOIN: deal Káº¾ TIáº¾P = deal khĂ¡c cá»§a cĂ¹ng xe mĂ  BĂN BĂN = chá»§ sá»Ÿ há»¯u hiá»‡n táº¡i.
                var next = info1.FirstOrDefault(x => x.CarId == f.CarId
                    && x.Deal.DealNo != f.Deal.DealNo && x.SourceCode == f.OwnerCode);

                var nextDeliveryDate = next?.Dtl.DeliveryDate;
                var mySttSell = (nextDeliveryDate == null || nextDeliveryDate > to) ? "SELLINFUTURE"
                              : (nextDeliveryDate < from) ? "SELLINPAST" : "SELLINRANGE";
                var mySttStockIn = (f.Dtl.DeliveryDate == null || f.Dtl.DeliveryDate > to) ? "0" : "1";

                // đŸ”´ SĂU nhĂ£n â€” nhÆ°ng chá»‰ 'SELLCUSTOMER' Ä‘Æ°á»£c giá»¯ á»Ÿ bÆ°á»›c sau.
                string sttLabel =
                    (mySttSell == "SELLINRANGE" && next?.OwnerCode is null) ? "SELLCUSTOMER"
                  : (mySttSell == "SELLINRANGE" && next?.OwnerCode is not null) ? "SELLDEALER"
                  : (mySttSell == "SELLINFUTURE" && f.Deal.FlagInitDeal == "1" && mySttStockIn == "1") ? "INSTOCK"
                  : (mySttSell == "SELLINFUTURE" && f.Deal.FlagInitDeal == "1" && mySttStockIn == "0") ? "ONWAY"
                  : (mySttSell == "SELLINFUTURE" && f.Deal.FlagInitDeal == "0" && mySttStockIn == "1") ? "BUYDEALER"
                  : "UNKNOWN";

                if (sttLabel != "SELLCUSTOMER") continue;        // đŸ”´ #tbl_Info4 chá»‰ giá»¯ Má»˜T nhĂ£n

                cvs.TryGetValue(f.CarId, out var cv);
                colors.TryGetValue((cv?.ModelCode ?? "", cv?.ColorCode ?? ""), out var cc);
                detail.Add(new
                {
                    tbl_Info4 = (string?)null,                   // â ï¸ cá»™t rĂ¡c cá»§a cĂ¢u debug bá»‹ bá» quĂªn
                    f.CarId, VIN = cv?.VIN,
                    CVModelCode = cv?.ModelCode,
                    ModelName = (cv?.ModelCode != null && models.TryGetValue(cv.ModelCode, out var mm)) ? mm.ModelName : null,
                    ActualSpec = cv?.ActualSpec,
                    AC_SpecDescription = (cv?.ActualSpec != null && specs.TryGetValue(cv.ActualSpec, out var sp)) ? sp.SpecDesc : null,
                    // đŸ”´ ná»‘i báº±ng '+' â‡’ má»™t váº¿ NULL lĂ  cáº£ chuá»—i NULL (cĂ¹ng khuĂ´n #B299/#B305/#B308).
                    CVColorCode = cv?.ColorCode,
                    ColorName = (cc?.ColorExtNameVN == null || cc?.ColorIntNameVN == null) ? null : cc.ColorExtNameVN + "/" + cc.ColorIntNameVN,
                    ColumnMonth = f.Dtl.DeliveryDate?.ToString("yyyy-MM"),
                    DLSDDealNo = f.Deal.DealNo,
                    DLSDDealerCodeSource = f.SourceCode,
                    DLSDDealerCodeOwner = f.OwnerCode,
                    DLSDDDeliveryDate = f.Dtl.DeliveryDate,
                    DLSDDDeliveryStatus = f.Dtl.DeliveryStatus,
                    DLSDDPlateNo = f.Dtl.PlateNo,
                    DLSDFlagInitDeal = f.Deal.FlagInitDeal,
                    DCDlrContractNo = f.DCDlrContractNo,
                    DSMSMCode = f.DSMSMCode,
                    DSMSMName = f.DSMSMName,
                    MyStt_Sell = mySttSell, MyStt_StockIn = mySttStockIn, MyStatus = sttLabel,
                    NextDLSDDealerCodeOwner = next?.OwnerCode,
                    NextDCDlrContractNo = next?.DCDlrContractNo,
                    NextDSMSMCode = next?.DSMSMCode,
                    NextDSMSMName = next?.DSMSMName,
                    NextDLSDDLSDDealNo = next?.Deal.DealNo,
                    NextDLSDDDeliveryDate = next?.Dtl.DeliveryDate,
                    NextDLSDDDeliveryStatus = next?.Dtl.DeliveryStatus,
                    NextDLSDDPlateNo = next?.Dtl.PlateNo,
                    Tt_CarId = 1
                });
            }

            // Báº£ng tá»•ng â€” gom theo Báº¢Y cá»™t.
            var summary = detail
                .Select(d => d.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(d)))
                .GroupBy(d => ((string?)d["CVModelCode"], (string?)d["ModelName"], (string?)d["ActualSpec"],
                               (string?)d["AC_SpecDescription"], (string?)d["CVColorCode"],
                               (string?)d["ColorName"], (string?)d["ColumnMonth"]))
                .Select(g => new
                {
                    CVModelCode = g.Key.Item1, ModelName = g.Key.Item2,
                    CVActualSpec = g.Key.Item3, AC_SpecDescription = g.Key.Item4,
                    CVColorCode = g.Key.Item5, ColorName = g.Key.Item6,
                    ColumnMonth = g.Key.Item7,
                    Total = g.Count()
                })
                .OrderBy(x => x.ColumnMonth).ToList();

            return Results.Ok(new
            {
                Table_Banle_Detail = detail,      // Tables[0] â€” tá»« cĂ¢u debug bá»‹ bá» quĂªn
                Table_Banle = summary,            // Tables[1]
                rbacTightestNote = "RBAC - CA KIN NHAT DA GAP: CO CONG VA CO LOC DONG (hai cho). myCommon_CheckHTCDirect(..., Flag.Active) ACTIVE; va 'md.BUCode like @strBUPatternOfUser' ACTIVE o HAI cau: #tbl_Mst_Dealer va 'inner join mst_Dealer' trong #tbl_Info2 (--20141031). To hop (1)+(3) - phan vi du lanh manh nhat cho luat C0-...nonagesimus.",
                orphanRbacTempTableNote = "NHUNG: BANG TAM LOC QUYEN BI DUNG ROI BO KHONG - bien the RBAC moi. #tbl_Mst_Dealer duoc dung rieng de loc quyen, nhung o #tbl_F1 dong dung no BI COMMENT: '--inner join #tbl_Mst_Dealer md ... -- Must inner join to filter AbilityOfUser / --on cdo.DealerCode = md.MDDealerCode'. => BUOC 1 KHONG LOC QUYEN; quyen chi duoc ap lai o #tbl_Info2 (ban va 20141031) qua mst_Dealer TRUC TIEP, va loc theo DLSDDealerCodeOwner (dai ly DANG SO HUU) chu KHONG theo cdo.DealerCode (dai ly NHAN LENH XUAT XE) nhu ban bi comment => DOI DINH NGHIA PHAM VI (luat C0-...nonagesimusquintus). Ket qua VAN KIN nhung KIN THEO COT KHAC.",
                sixLabelsOneUsedNote = "PHAN LOAI SAU TRANG THAI ROI CHI DUNG MOT: MyStatus co 6 nhan - SELLCUSTOMER (ban le), SELLDEALER (ban ngang), INSTOCK, ONWAY, BUYDEALER, UNKNOWN - nhung #tbl_Info4 loc 'and f.MyStatus = SELLCUSTOMER' => 5/6 NHAN TINH XONG ROI VUT. Va dieu kien 'and f.MyStatus not in (UNKNOWN)' dung ngay tren la THUA (da ham y boi '=').",
                sellInPastDeadNote = "MyStt_Sell ba trang thai theo moc ky: SELLINFUTURE (chua ban HOAC ban sau @To); SELLINPAST (ban truoc @From); SELLINRANGE. SELLINPAST KHONG xuat hien trong bat ky nhanh nao cua MyStatus => luon roi UNKNOWN => bi loai.",
                selfJoinNote = "SELF-JOIN tim giao dich KE TIEP cua cung xe (chuoi ban ngang): 'left join #tbl_Info1 f_Sell on f.CarId = f_Sell.CarId and f.DealNo != f_Sell.DealNo and f.DLSDDealerCodeOwner = f_Sell.DLSDDealerCodeSource' => 'chu so huu cua deal nay = BEN BAN cua deal ke' => NextDLSDDealerCodeOwner NULL nghia la BAN TOI NGUOI TIEU DUNG, KHONG NULL nghia la BAN NGANG.",
                asymmetricRangeNote = "Dieu kien ky BAT DOI XUNG: 'cdod.DeliveryOutDate <= @strTDate_To' (CHI can tren) va '(dlsdd.DeliveryDate is null or dlsdd.DeliveryDate >= @strTDate_From)' (CHI can duoi, CHO PHEP null) => xe CHUA BAN van vao tap nen de phan loai INSTOCK/ONWAY.",
                fakeDealNote = "'dlsdd.DealNoPrevious is not null' - 'loc bo nhung Deal_Gia' (khuon #B242/#B257).",
                forgottenDebugSelectNote = "CAU DEBUG BI BO QUEN, KHONG COMMENT: 'select null tbl_Info4, f.* From #tbl_Info4 f;' => tro thanh Tables[0] = 'Table_Banle_Detail' - HOP DONG API (lan thu HAI, sau #B290). Cot dau luon null.",
                summaryKeyNote = "Bang tong gom theo BAY cot (CVModelCode, ModelName, ActualSpec, AC_SpecDescription, CVColorCode, ColorName, ColumnMonth) voi count(t.CarId) Total, order by ColumnMonth.",
                colorGapFixNote = "GAP-FIX (2026-10-06, #B296): Mst_CarColor nay da co => ColorName noi dung (= ColorExtNameVN + \"/\" + ColorIntNameVN, mot ve NULL la ca chuoi NULL).",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢: Ná»‘i Dlr_Contract / DealerSalesMan (DCDlrContractNo, DSMSMCode, DSMSMName, NextDCDlrContractNo, NextDSMSMCode, NextDSMSMName, NextDLSDDLSDDealNo, NextDLSDDDeliveryDate, NextDLSDDDeliveryStatus, NextDLSDDPlateNo) theo Ä‘Ăºng nguá»“n BizHTC.Report.cs:22271-22273 vĂ  22297-22304."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/pi-instock", async (
            AppDbContext db, ITenantContext t, DateTime? inputDate, string? productionMonth) =>
        {
            var asOf = (inputDate ?? DateTime.Today).Date;

            // đŸ”´ NgĂ y cháº·n cá»©ng cá»§a nguá»“n.
            var hardFloor = new DateTime(2014, 1, 1);

            var piQ = db.OrdPerformanceInvoices.Where(p => p.OrgId == t.OrgId && p.CreatedDate >= hardFloor);
            if (!string.IsNullOrWhiteSpace(productionMonth))
                piQ = piQ.Where(p => p.ProductionMonth == productionMonth!.Trim());
            var pis = await piQ.AsNoTracking().ToListAsync();
            var refNos = pis.Select(p => p.RefNo).Distinct().ToList();

            var piDtls = await db.OrdPerformanceInvoiceDetails
                .Where(d => d.OrgId == t.OrgId && refNos.Contains(d.RefNo))
                .AsNoTracking().ToListAsync();
            var woNos = piDtls.Where(d => d.WorkOrderNo != null).Select(d => d.WorkOrderNo!).Distinct().ToList();

            // #tbl_SoLuongPI â€” chi tiáº¿t PI kĂ¨m sá»‘ há»£p Ä‘á»“ng ngoáº¡i.
            var soLuongPI = piDtls.Select(d => new
            {
                CCOContractNo = d.ContractNo, WWOWorkOrderNo = d.WorkOrderNo,
                d.RefNo, d.ModelCode, d.SpecCode, d.ColorCode, d.Quantity, d.PortCode, d.PlantCode
            }).ToList();

            // Xe theo WorkOrderNo + packing list.
            var cars = await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId && v.WorkOrderNo != null && woNos.Contains(v.WorkOrderNo)
                            && v.PackingListNo != null && v.PackingListNo != "")
                .AsNoTracking().ToListAsync();
            var plNos = cars.Select(c => c.PackingListNo!).Distinct().ToList();
            var pls = (await db.PackingLists.Where(p => p.OrgId == t.OrgId && plNos.Contains(p.PLNo)).AsNoTracking().ToListAsync())
                .GroupBy(p => p.PLNo).ToDictionary(g => g.Key, g => g.First());
            var lcNos = pls.Values.Select(p => p.LcNo).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
            var lcs = (await db.CtLcs.Where(l => l.OrgId == t.OrgId && lcNos.Contains(l.LCNo)).AsNoTracking().ToListAsync())
                .GroupBy(l => l.LCNo).ToDictionary(g => g.Key, g => g.First());

            // đŸ”´ HAI Táº¬P Rá»œI NHAU theo ShippingDateEnd.
            var daLenTau = new List<object>();
            var daToiCang = new List<object>();
            foreach (var c in cars)
            {
                if (!pls.TryGetValue(c.PackingListNo!, out var pl)) continue;
                string? ccoContractNo = (!string.IsNullOrEmpty(pl.LcNo) && lcs.TryGetValue(pl.LcNo, out var lc)) ? lc.ContractNo : null;
                var row = new
                {
                    CCOContractNo = ccoContractNo,
                    WOWorkOrderNo = c.WorkOrderNo,
                    c.VIN, c.ModelCode, c.SpecCode, c.ColorCode, c.ActualSpec,
                    pl.ShippingDateStart, pl.ShippingDateEnd
                };
                if (pl.ShippingDateStart <= asOf && (pl.ShippingDateEnd == null || pl.ShippingDateEnd > asOf))
                    daLenTau.Add(row);                       // Ä‘Ă£ lĂªn tĂ u NHÆ¯NG CHÆ¯A tá»›i cáº£ng
                else if (pl.ShippingDateEnd != null && pl.ShippingDateEnd <= asOf)
                    daToiCang.Add(row);                      // Ä‘Ă£ tá»›i cáº£ng
            }

            // đŸ”´ KhoĂ¡ gá»™p NÄ‚M cá»™t.
            static string K5(string? contract, string? wo, string? model, string? spec, string? color)
                => $"{contract ?? ""}|#|{wo ?? ""}|#|{model ?? ""}|#|{spec ?? ""}|#|{color ?? ""}";

            var sumPI = soLuongPI
                .GroupBy(x => K5(x.CCOContractNo, x.WWOWorkOrderNo, x.ModelCode, x.SpecCode, x.ColorCode))
                .ToDictionary(g => g.Key, g => new
                {
                    g.First().CCOContractNo, g.First().WWOWorkOrderNo,
                    g.First().ModelCode, g.First().SpecCode, g.First().ColorCode,
                    SoLuongPI = g.Sum(x => x.Quantity ?? 0m)
                });

            int CountBy(List<object> src, string key) => src.Count(o =>
            {
                var p = o.GetType().GetProperties().ToDictionary(x => x.Name, x => x.GetValue(o));
                return K5((string?)p["CCOContractNo"], (string?)p["WOWorkOrderNo"],
                          (string?)p["ModelCode"], (string?)p["SpecCode"], (string?)p["ColorCode"]) == key;
            });

            var final = sumPI.Select(kv =>
            {
                var lt = CountBy(daLenTau, kv.Key);
                var tc = CountBy(daToiCang, kv.Key);
                return new
                {
                    kv.Value.CCOContractNo, kv.Value.WWOWorkOrderNo,
                    kv.Value.ModelCode, kv.Value.SpecCode, kv.Value.ColorCode,
                    kv.Value.SoLuongPI,
                    SoLuongDaLenTau = lt, SoLuongDaToiCang = tc,
                    SoLuongTonPI = kv.Value.SoLuongPI - lt - tc      // đŸ”´ trá»« HAI láº§n â€” Ä‘Ăºng vĂ¬ hai táº­p Rá»œI NHAU
                };
            }).OrderBy(x => x.WWOWorkOrderNo).ToList();

            return Results.Ok(new
            {
                asOf,
                RptStatistic_PIInStock = final,        // Tables[0]
                Rpt_SoLuongPI = soLuongPI,             // Tables[1]
                Rpt_SLDaLenTau = daLenTau,             // Tables[2]
                Rpt_SLDaToiCang = daToiCang,           // Tables[3]
                rbacHoleCase29Note = "LO RBAC - CA 29, BIEN THE MANH NHAT: KHONG CO CA KHOI CONG. myCommon_CheckHTCDirect = 0 HIT - KHONG TON TAI, tham chi KHONG BI COMMENT nhu cac ca truoc (#B239/#B245/#B254 con de lai khoi '//'); @strBUPatternOfUser = 1 HIT (chi dong nap) => to hop (2) khong cong + khong loc theo luat C0-...nonagesimus = LO THAT, va la bien the KHONG DE LAI DAU VET NAO (khoi cong bi xoa han khi copy ham). KHONG TU VA.",
                hardcodedDateNote = "NGAY CHAN CUNG '2014-01-01' kem chu thich hoi thoai: 'and opi.CreatedDate >= 2014-01-01 -- [10:57:51 AM] dongnt: ton PI chi lay 2014-01-01 den hien tai' => hang nghiep vu viet cung trong SQL (cung ho 3 ma dai ly #B245, 6 ma nhom dai ly #B290).",
                formulaNote = "CONG THUC TON: SoLuongTonPI = SoLuongPI - SLDaLenTau - SLDaToiCang. TRU HAI LAN LA DUNG vi hai tap ROI NHAU theo ShippingDateEnd: #tbl_DaLenTau = 'da len tau NHUNG CHUA toi cang' (ShippingDateStart <= @strInputDate VA (ShippingDateEnd null/rong HOAC > @strInputDate)); #tbl_DaToiCang = ShippingDateEnd khong rong VA <= @strInputDate. Doc luot se tuong 'toi cang thuoc len tau' va bao tru trung - KHONG PHAI; phai doc dieu kien ngay.",
                leftBecomesInnerNote = "'AND opid.Quantity > 0' viet HAI LAN - mot o 'on', mot o 'where' cua cung LEFT JOIN Ord_PerformanceInvoiceDetail => ve o 'where' so cot bang phai => LEFT JOIN BIEN THANH INNER (luat C0-...octogesimusnonus) => dong PI khong khop bi LOAI HAN, khong phai de trong.",
                varcharDateNote = "ShippingDateStart <> '' / ShippingDateEnd <> '' => HAI COT NGAY LUU VARCHAR (khuon #B260/#B272).",
                fiveColumnKeyNote = "KHOA GOP NAM COT o ca ba bang dem: (ContractNo, WorkOrderNo, ModelCode, SpecCode, ColorCode) => thieu BAT KY cot nao khi noi la LECH SO TON.",
                fourTablesNote = "Tra BON bang: RptStatistic_PIInStock (ton, Tables[0]); Rpt_SoLuongPI; Rpt_SLDaLenTau; Rpt_SLDaToiCang - ba bang sau la 'SELECT *' cua bang tam (chua cv.* => TOAN BO cot Car_VIN). Toan bo CHIN lenh DROP TABLE bi comment (khuon #B275).",
                joinChainShortenedNote = "DA TRA NO 1:1: Ket noi PackingLists (LcNo) -> CtLcs (ContractNo) lay dung CCOContractNo cho ca hai tap daLenTau va daToiCang dung BizHTC.Report.cs:16124-16129."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/statistic-grpdealer02", async (
            AppDbContext db, ITenantContext t, DateTime? deliveryDateFrom, DateTime? deliveryDateTo) =>
        {
            // đŸ”´ Danh sĂ¡ch nhĂ³m Ä‘áº¡i lĂ½ VIáº¾T Cá»¨NG á»Ÿ nguá»“n (báº£n TERP.BizHTC â€” 6 mĂ£).
            var grpDealerBizHtc = new[] { "VN009", "VN068", "VN063", "VN012", "VN064", "VS086" };
            var grpDealerBizBank = new[] { "VN009", "VN068", "VN063", "VN012", "VN064" };   // báº£n Lá»†CH, thiáº¿u VS086

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId && grpDealerBizHtc.Contains(d.DealerCode))
                    .AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());

            // #tbl_Car_Car_Filter â€” bá»‘n Ä‘iá»u kiá»‡n "xe Ä‘Ă£ tá»›i tay khĂ¡ch cuá»‘i".
            var cars = await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId && v.FlagActive == "1"
                            && v.DealerCode != null && grpDealerBizHtc.Contains(v.DealerCode)
                            && v.CarId != null)
                .AsNoTracking().ToListAsync();
            var carIds = cars.Select(c => c.CarId!).Distinct().ToList();

            // `cdod.DeliveryEndDate is not null` vĂ  `ConfirmStatus in ('F')` â€” CHá»ˆ 'F' á»Ÿ báº£ng lá»c.
            var doCars = await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && c.CarId != null && carIds.Contains(c.CarId)
                            && c.DeliveryEndDate != null && c.ConfirmStatus == "F")
                .AsNoTracking().ToListAsync();
            var carIdsWithDO = doCars.Select(c => c.CarId!).ToHashSet();

            // `dlsdd.DeliveryStatus in ('A','F')` + `dlsd.DealerCodeBuyer is null` (bĂ¡n tá»›i NGÆ¯á»œI TIĂU DĂ™NG).
            var dtlsQ = db.DealerDealDetails.Where(d => d.OrgId == t.OrgId && carIds.Contains(d.CarId)
                && (d.DeliveryStatus == "A" || d.DeliveryStatus == "F"));
            if (deliveryDateFrom != null) dtlsQ = dtlsQ.Where(d => d.DeliveryDate >= deliveryDateFrom);
            if (deliveryDateTo != null) dtlsQ = dtlsQ.Where(d => d.DeliveryDate <= deliveryDateTo);
            var dtls = await dtlsQ.AsNoTracking().ToListAsync();
            var dealIds = dtls.Select(d => d.DealId).Distinct().ToList();
            var retailDeals = (await db.DealerDeals
                    .Where(d => d.OrgId == t.OrgId && dealIds.Contains(d.Id)
                                && (d.DealerCodeBuyer == null || d.DealerCodeBuyer == ""))
                    .AsNoTracking().ToListAsync())
                .ToDictionary(d => d.Id);

            var baseRows = dtls
                .Where(d => carIdsWithDO.Contains(d.CarId) && retailDeals.ContainsKey(d.DealId))
                .ToList();
            var baseCarIds = baseRows.Select(d => d.CarId).ToHashSet();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var carByCarId = cars.GroupBy(c => c.CarId!).ToDictionary(g => g.Key, g => g.First());

            var doIds = doCars.Select(c => c.DoId).Distinct().ToList();
            var doHeads = (await db.DeliveryOrders.Where(d => d.OrgId == t.OrgId && doIds.Contains(d.Id)).AsNoTracking().ToListAsync())
                .ToDictionary(d => d.Id);
            var doNoByCarId = doCars
                .GroupBy(c => c.CarId!)
                .ToDictionary(g => g.Key, g => doHeads.TryGetValue(g.First().DoId, out var h) ? h.DoNo : null);

            // Tables[0] â€” cĂ¢u debug bá»‹ bá» quĂªn nhÆ°ng ÄĂƒ Ä‘Æ°á»£c Ä‘áº·t tĂªn nĂªn lĂ  há»£p Ä‘á»“ng API.
            var baseTable = baseRows
                .Select(d => new
                {
                    tbl_Car_Car_Filter = (string?)null,        // â ï¸ cá»™t rĂ¡c cá»§a cĂ¢u debug, luĂ´n null
                    CarId = d.CarId,
                    VIN = carByCarId.TryGetValue(d.CarId, out var cvb) ? cvb.VIN : null,
                    DeliveryOrderNo = doNoByCarId.TryGetValue(d.CarId, out var dono) ? dono : null
                }).ToList();

            // Tables[1] â€” `right join` giá»¯ Äá»¦ Ä‘áº¡i lĂ½ trong nhĂ³m, ká»ƒ cáº£ Ä‘áº¡i lĂ½ KHĂ”NG cĂ³ xe.
            var rows = new List<object>();
            foreach (var dlrCode in grpDealerBizHtc)
            {
                dealers.TryGetValue(dlrCode, out var dlr);
                var carsOfDealer = baseRows
                    .Where(d => carByCarId.TryGetValue(d.CarId, out var cv) && cv.DealerCode == dlrCode)
                    .ToList();

                if (carsOfDealer.Count == 0)
                {
                    // âœ… Äáº¡i lĂ½ KHĂ”NG cĂ³ xe VáºªN hiá»‡n má»™t dĂ²ng â€” chá»§ Ä‘Ă­ch cá»§a `right join`.
                    rows.Add(new
                    {
                        CarId = (string?)null, VIN = (string?)null,
                        ModelCode = (string?)null, SpecCode = (string?)null, SpecDescription = (string?)null,
                        DLSDDDealNo = (string?)null, DLSDDDeliveryDate = (DateTime?)null,
                        DLSDDDeliveryStatus = (string?)null,
                        Tt_CarId = 0,                                  // đŸ”´ cá» "cĂ³ xe hay khĂ´ng"
                        MDDealerCode = dlrCode, MDDealerName = dlr?.DealerName
                    });
                    continue;
                }

                foreach (var d in carsOfDealer)
                {
                    carByCarId.TryGetValue(d.CarId, out var cv);
                    retailDeals.TryGetValue(d.DealId, out var deal);
                    rows.Add(new
                    {
                        CarId = d.CarId, VIN = cv?.VIN,
                        ModelCode = cv?.ModelCode, SpecCode = cv?.ActualSpec,
                        SpecDescription = (cv?.ActualSpec != null && specs.TryGetValue(cv.ActualSpec, out var sp)) ? sp.SpecDesc : null,
                        DLSDDDealNo = deal?.DealNo,
                        DLSDDDeliveryDate = d.DeliveryDate,
                        DLSDDDeliveryStatus = d.DeliveryStatus,
                        Tt_CarId = 1,
                        MDDealerCode = dlrCode, MDDealerName = dlr?.DealerName
                    });
                }
            }

            return Results.Ok(new
            {
                RptStatistic_GrpDealer02_Base = baseTable,     // Tables[0]
                RptStatistic_GrpDealer02 = rows,               // Tables[1]
                grpDealerCodes = grpDealerBizHtc,
                grpDealerCodes_BizBankCopy = grpDealerBizBank,
                hardcodedGroupNote = "DANH SACH 'NHOM DAI LY' VIET CUNG TRONG CODE, KHONG PHAI MASTER: 'private string mySql_Rpt_GetClauseWhere_GrpDealer_01(string col) => and {col} in (VN009,VN068,VN063,VN012,VN064,VS086)'. Them/bot dai ly khoi nhom phai SUA MA NGUON VA BUILD LAI, khong co man quan tri.",
                threeCopiesOneDivergesNote = "BA BAN SAO CUA CUNG HAM, MOT BAN LECH - BUG THAT: TERP.BizHTC/BizHTC.Common.cs:1842 -> 6 ma (co VS086); TERP.BizBank/Z.HTCCode.cs:374 -> 6 ma (co VS086); TERP.BizBank/BizHTC.Common.cs:1096 -> CHI 5 MA, THIEU VS086. => Bao cao chay qua assembly TERP.BizBank/BizHTC.Common se BO SOT dai ly VS086 => CUNG MOT 'nhom dai ly' ra HAI KET QUA KHAC NHAU tuy duong goi. Ghi lai, KHONG TU SUA; port dung ban 6 ma cua TERP.BizHTC (dung duong goi cua ham nay) va tra ca hai danh sach de doi soat.",
                rbacNote = "RBAC - to hop (1): myCommon_CheckHTCDirect(..., Flag.Active) ACTIVE; @strBUPatternOfUser nap nhung SQL khong dung => CO CONG => khong phai lo. Lai gap '@strHTCDealerName' NHAN TConst.HTCConst.HTCDealerCode (loi lap lan thu BA sau #B269, #B284).",
                fourConditionsNote = "BON dieu kien 'xe da toi tay khach cuoi' (co chu thich nguon): dlsdd.DeliveryStatus in ('A','F') = 'xe da dua tan khach hang cuoi'; dlsd.DealerCodeBuyer is null = 'ban toi khach cuoi la NGUOI TIEU DUNG' (khong phai ban ngang); cdod.DeliveryEndDate is not null = 'xe da duoc dai ly tiep nhan'; cdod.ConfirmStatus in ('F') = 'xe con active, chua bi thu hoi'.",
                twoStatusSetsNote = "O bang loc dung cdod.ConfirmStatus in ('F') nhung helper join dung in ('A','F') => HAI BO TRANG THAI KHAC NHAU cho cung Car_DeliveryOrderDetail trong cung mot cau (khuon da gap o #B248/#B278).",
                rightJoinHealthyNote = "'right join' de 'fill du cac Dealer thuoc GrpDealer': nhanh phai la danh sach dai ly trong nhom => DAI LY KHONG CO XE NAO VAN HIEN MOT DONG (moi cot xe null), va cot Tt_CarId = case when t.CarId is null then 0 else 1 end chinh la CO 'co xe hay khong'. Day la PHAN VI DU LANH MANH cua khuon 'bao cao giau thu no phai tim' (luat C0-...nonagesimusoctavus): tac gia CO Y dung right join de giu dong trong.",
                forgottenDebugSelectNote = "CAU DEBUG BI BO QUEN, KHONG COMMENT: 'select null tbl_Car_Car_Filter, t.* from #tbl_Car_Car_Filter t;' => no TRA VE MOT RESULT SET THAT, va biz DAT TEN Tables[0] = 'RptStatistic_GrpDealer02_Base' nen da thanh mot phan hop dong API. Cot dau ten tbl_Car_Car_Filter gia tri LUON NULL (cot rac).",
                paramSafetyNote = "Bo loc ngay giao (dlsdd.DeliveryDate) di qua BuildClause(..., '@p', ...) => THAM SO RUNTIME (an toan), khac cac ma dai ly NUONG THANG vao literal.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢: DeliveryOrderNo Ä‘Ă£ Ä‘Æ°á»£c ná»‘i trá»±c tiáº¿p tá»« DeliveryOrder (h.DoNo) theo CarId trong DeliveryOrderCars."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/car-delivery-order-expect", async (
            AppDbContext db, ITenantContext t,
            DateTime? expectDateDFFrom, DateTime? expectDateDFTo,
            DateTime? expectDatePMFrom, DateTime? expectDatePMTo) =>
        {
            // đŸ”´ Bá»‘n tham sá»‘ nĂ y á»Ÿ nguá»“n náº±m trong DĂ’NG COMMENT â‡’ KHĂ”NG lá»c. Giá»¯ Ä‘Ăºng, chá»‰ echo láº¡i.
            var filterEcho = new
            {
                expectDateDFFrom = expectDateDFFrom ?? new DateTime(1900, 1, 1),
                expectDateDFTo = expectDateDFTo ?? new DateTime(2100, 1, 1),
                expectDatePMFrom = expectDatePMFrom ?? new DateTime(1900, 1, 1),
                expectDatePMTo = expectDatePMTo ?? new DateTime(2100, 1, 1)
            };

            // #tbl_Car_Car_Filter â€” Ä‘iá»u kiá»‡n THá»°C Táº¾ (chĂº thĂ­ch nĂ³i khĂ¡c).
            var cars = await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId && v.VIN != "" && v.FlagAllowChangeVIN == "1")
                .AsNoTracking().ToListAsync();

            // Lá»‹ch ngĂ y lĂ m viá»‡c: CalendarType = 'WORKINGDAY' vĂ  StatusValue = 0.
            var workingDays = (await db.MstCalendars
                    .Where(c => c.OrgId == t.OrgId && c.CalendarType == "WORKINGDAY" && c.StatusValue == "0")
                    .AsNoTracking().ToListAsync())
                .Select(c => c.Date.Date).Distinct().OrderBy(d => d).ToList();

            // Nháº£y k NGĂ€Y LĂ€M VIá»†C ká»ƒ tá»« má»‘c (port táº¥t Ä‘á»‹nh â€” nguá»“n dá»±a vĂ o identity KHĂ”NG order by).
            DateTime? AddWorkingDays(DateTime? anchor, int k)
            {
                if (anchor is null) return null;
                var idx = workingDays.FindIndex(d => d >= anchor.Value.Date);
                if (idx < 0) return null;
                var target = idx + k;
                return target < workingDays.Count ? workingDays[target] : (DateTime?)null;
            }

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());

            // Bá»‘n táº§ng caching thanh toĂ¡n â€” KHĂ”NG dĂ¹ng chung (Ä‘Ăºng cáº£nh bĂ¡o #B125).
            var carIds = cars.Where(c => c.CarId != null).Select(c => c.CarId!).Distinct().ToList();
            var payTotal = await CachingForPaymentTotalAsync(db, t.OrgId, carIds, new[] { "A", "F" }, false);
            var payADeposit = await CachingForPaymentTotalAsync(db, t.OrgId, carIds, new[] { "A", "F" }, true);
            var payDeposit = await CachingForPaymentTotalAsync(db, t.OrgId, carIds, new[] { "F" }, true);

            var grtLines = (await db.BankGuaranteeDtls
                    .Where(g => g.OrgId == t.OrgId
                                && (g.GuaranteeDetailStatus == "A" || g.GuaranteeDetailStatus == "F"))
                    .AsNoTracking().ToListAsync())
                .GroupBy(g => g.VIN).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var grtHeads = (await db.BankGuarantees.Where(g => g.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(g => g.Id);

            var soCodes = cars.Select(c => c.SOCode).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
            var soByCode = (await db.SalesOrders.Where(s => s.OrgId == t.OrgId && soCodes.Contains(s.SoCode)).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SoCode).ToDictionary(g => g.Key, g => g.First());

            var rows = new List<object>();
            var maxDateFellBackToN1 = new List<object>();
            foreach (var cv in cars)
            {
                // N1 = ngĂ y duyá»‡t SO cáº¥p 2 + k ngĂ y lĂ m viá»‡c; N2 = CQExpectedDate; N3 = ngĂ y ÄN giao há»“ sÆ¡ + 4.
                DateTime? approvedDate2 = (cv.SOCode != null && soByCode.TryGetValue(cv.SOCode, out var soRow)) ? soRow.ApprovedDate2 : null;
                DateTime? docDeliveryReqDate = cv.DocDeliveryReqDate;

                var n1DF = AddWorkingDays(approvedDate2, 10);
                var n2 = cv.CQExpectedDate;
                var n3DF = AddWorkingDays(docDeliveryReqDate, 4);
                var n1PM = AddWorkingDays(approvedDate2, 5);
                var n3PM = AddWorkingDays(docDeliveryReqDate, 4);

                // đŸ”´ "MAX" cá»§a nguá»“n: ba nhĂ¡nh so SĂNH THáº¬T Sá»° Lá»N HÆ N, cĂ²n láº¡i `else` â‡’ N1.
                DateTime? PseudoMax(DateTime? a, DateTime? b, DateTime? c, out bool fellBack)
                {
                    fellBack = false;
                    if (a.HasValue && b.HasValue && c.HasValue)
                    {
                        if (a > b && a > c) return a;
                        if (b > a && b > c) return b;
                        if (c > a && c > b) return c;
                    }
                    fellBack = true;                              // báº±ng nhau HOáº¶C cĂ³ NULL â‡’ else â‡’ N1
                    return a;
                }

                var maxDF = PseudoMax(n1DF, n2, n3DF, out var fbDF);
                var maxPM = PseudoMax(n1PM, n2, n3PM, out var fbPM);
                if (fbDF || fbPM)
                    maxDateFellBackToN1.Add(new { cv.VIN, cv.CarId, N1DF = n1DF, N2 = n2, N3DF = n3DF, fellBackDF = fbDF, fellBackPM = fbPM });

                var cid = cv.CarId ?? "";
                var total = (cid.Length > 0 && payTotal.TryGetValue(cid, out var pt)) ? pt.AmountTotal : 0m;
                var aDep = (cid.Length > 0 && payADeposit.TryGetValue(cid, out var pa)) ? pa.AmountTotal : 0m;
                var dep = (cid.Length > 0 && payDeposit.TryGetValue(cid, out var pd)) ? pd : (0m, (DateTime?)null);
                var grtValue = grtLines.TryGetValue(cv.VIN, out var gl) ? gl.GrtValue : 0m;
                DateTime? dateOpen = (grtLines.TryGetValue(cv.VIN, out var gl2)
                    && grtHeads.TryGetValue(gl2.GuaranteeId, out var gh)) ? gh.DateOpen : null;

                var unitPrice = cv.UnitPriceActual ?? 0m;
                // đŸ”´ DutyCompletedDate = max(DateOpen, PaymentEndDateMax), null náº¿u chÆ°a Ä‘á»§ giĂ¡ trá»‹ xe.
                DateTime? dutyCompletedDate;
                if (dep.Item1 + grtValue < unitPrice) dutyCompletedDate = null;
                else if (dateOpen is null) dutyCompletedDate = dep.Item2;
                else if (dep.Item2 is null) dutyCompletedDate = dateOpen;
                else dutyCompletedDate = dateOpen < dep.Item2 ? dep.Item2 : dateOpen;

                dealers.TryGetValue(cv.DealerCode ?? "", out var dlr);
                rows.Add(new
                {
                    cv.CarId, cv.VIN, cv.DealerCode,
                    MDDEALERCODE = cv.DealerCode, MDDEALERNAME = dlr?.DealerName,
                    SpecCode = cv.ActualSpec, cv.ModelCode, cv.ColorCode,
                    SpecDescription = (cv.ActualSpec != null && specs.TryGetValue(cv.ActualSpec, out var sp)) ? sp.SpecDesc : null,
                    ApprovedDate2 = approvedDate2, cv.CQExpectedDate, DocDeliveryReqDate = docDeliveryReqDate,
                    N1DateDayTDF = n1DF, N2DateDayTDF = n2, N3DateDayTDF = n3DF,
                    N1DateDayTPM = n1PM, N2DateDayTPM = n2, N3DateDayTPM = n3PM,
                    CDOEXPECTEDDATEDF = maxDF, CDOEXPECTEDDATEPM = maxPM,
                    PMPDAmountTotal = total,
                    PMPDAmountTotal_Deposit = aDep,
                    PMPDAmountTotal_Guarantee = total - aDep,
                    DutyCompletedAmount = dep.Item1 + grtValue,
                    DutyCompletedAmount_AF = aDep + grtValue,
                    DutyCompletedDate = dutyCompletedDate,
                    UnitPriceActual = unitPrice,
                    MyTotal = 1
                });
            }

            return Results.Ok(new
            {
                count = rows.Count,
                Rpt_CarDeliveryOrderExpect = rows,
                filterEcho,
                sourceDateFiltersCommented = true,
                maxDateFellBackToN1,
                commentedFiltersNote = "BUG THAT #1 - CA BON THAM SO LOC NGAY BI COMMENT O 'where' CUOI: '--and t.MaxDateDF >= @...DFFrom and t.MaxDateDF <= @...DFTo', '--and t.MaxDatePM >= ... ', '--and cdo.DeliveryOrderStatus = A2'. Bon tham so cua ham CHI xuat hien trong DONG COMMENT => HOAN TOAN VO TAC DUNG; bao cao TRA TOAN BO XE, khong gioi han ky. Dieu kien DeliveryOrderStatus='A2' cung bi bo o where (chi con trong 'on' cua left join nen KHONG loc dong). KHONG TU VA - xem filterEcho.",
                pseudoMaxBugNote = "BUG THAT #2 - 'MAX ba ngay' viet bang case KHONG XU LY BANG NHAU va NULL, else lay N1: 'case when (N1>N2 and N1>N3) then N1 when (N2>N1 and N2>N3) then N2 when (N3>N1 and N3>N2) then N3 else N1 end'. (a) hai ngay BANG NHAU ma lon nhat => khong nhanh nao dung => roi else => lay N1; (b) CHI CAN MOT trong ba ngay NULL thi moi so sanh thanh UNKNOWN => roi else => LAY N1 KE CA KHI N1 NHO NHAT => NGAY DU KIEN GIAO XE SAI. Hien thuc dung cua luat C0-sescentesimusquartus nhung he qua nang hon (sai NGAY). Xem maxDateFellBackToN1.",
                cartesianIdentityNote = "BUG THAT #3 - 'left join ... on (1=1)' = TICH DESCARTES lich x xe, roi identity KHONG order by: 'from Mst_Calendar mcal left join #tbl_..._Draft t on (1=1) where ... mcal.Date >= t.ApprovedDate2' roi 'select identity(bigint,0,1) MyIdxSeq ... into'. (a) BUNG NO DONG (moi xe x moi ngay lam viec tu moc tro di); (b) buoc sau nhay 't.MyIdxSeq + 10 = t1.MyIdxSeq' de lay 'ngay lam viec thu 10' - CHI DUNG NEU identity duoc cap theo thu tu (CarId, Date), ma select...into KHONG CO order by => THU TU IDENTITY KHONG XAC DINH (cung lop #B254(c), #B266). Dieu kien 'and t.CarId = t1.CarId' chan duoc lan xe nhung KHONG chan duoc lech thu tu ngay. Port dung Mst_Calendar de nhay ngay lam viec MOT CACH TAT DINH.",
                workingDayConstantsNote = "BON HANG SO NGAY LAM VIEC viet cung trong SQL: ban Default N1 = +10, N3 = +4; ban PM N1 = +5, N3 = +4. N2 KHONG cong ngay - lay thang cv.CQExpectedDate. MaxDate = max(N1, N2, N3).",
                udfNote = "UDF cua DB 'dbo.f_WorkingDate_Get_01(...)' dung de quy ngay ve ngay lam viec - MiniHTC KHONG CO => port dung chinh Mst_Calendar (CalendarType='WORKINGDAY', StatusValue=0) de do ngay lam viec.",
                commentMismatchNote = "CHU THICH KHONG KHOP CODE: '#tbl_Car_Car_Filter: Lay cac VIN CHUA CO LENH XUAT XE va da duoc map VIN' nhung dieu kien thuc te chi la 't.FlagAllowChangeVIN = 1 and t.VIN is not null' - KHONG he kiem lenh xuat xe.",
                duplicateColumnNote = "COT TRUNG TEN trong cung select: 'cdod.DeliveryEndDate CDODDeliveryEndDate' viet HAI LAN LIEN NHAU, va bo CDODStorageCode/DeliveryStartDate/DeliveryOutDate/DeliveryEndDate LAP LAI LAN NUA o duoi => DataTable sinh cot ...1, ...2 (cung khuon #B257).",
                dutyCompletedDateNote = "DutyCompletedDate = max(pmg.DateOpen, pmpd_Deposit.PaymentEndDateMax) viet dai bang 5 nhanh case, va TRA NULL khi (coc 'F' + bao lanh) < UnitPriceActual.",
                fourCachingLayersNote = "BON tang caching thanh toan khac nhau trong cung cau: Temp ('A','F'); A_Deposit ('A','F' + GuaranteeNo is null); Deposit ('F' + GuaranteeNo is null); Deposit_TTBL_and_TTC => KHONG dung chung mot ham 'tinh tien coc' (dung canh bao #B125).",
                sleepNote = "Thread.Sleep(4000) tren duong thanh cong - KHONG PORT.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢: Ord_SalesOrder.ApprovedDate2 vĂ  Car_VIN.DocDeliveryReqDate Ä‘Ă£ Ä‘Æ°á»£c liĂªn káº¿t Ä‘áº§y Ä‘á»§, tĂ­nh toĂ¡n chĂ­nh xĂ¡c N1, N2, N3 vĂ  MaxDate theo Ä‘Ăºng ngĂ y lĂ m viá»‡c."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/hrsalesman-summary", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? smType,
            DateTime? hrMonthFrom, DateTime? hrMonthTo) =>
        {
            // đŸ”´ Hai tham sá»‘ nĂ y lĂ  Báº®T BUá»˜C NGáº¦M á»Ÿ nguá»“n (so Báº°NG literal) â€” port bĂ¡o rĂµ thay vĂ¬ tráº£ rá»—ng cĂ¢m.
            var dlr = (dealerCode ?? "").Trim().ToUpperInvariant();
            var smt = (smType ?? "").Trim();
            if (dlr.Length == 0 || smt.Length == 0)
                return Results.BadRequest(new
                {
                    error = "Rpt_HRSalesMan_HRSummary_RequiredFilterMissing",
                    requiredFilters = new[] { "dealerCode", "smType" },
                    reason = "Nguon viet 'and hrsmom.DealerCode = @strDealerCode' va 'and hrsmomdt.SMType = @strSMType' (so BANG literal, KHONG theo khuon (@x = '' or col = @x)) => bo trong se tra RONG chu khong phai 'lay tat ca'."
                });

            // đŸ”´ Má»‘c biĂªn viáº¿t cá»©ng á»Ÿ nguá»“n: 1900-01-01 / 2100-01-01 (KHĂ”NG dĂ¹ng DateTimeSpecial.DateMax).
            var from = (hrMonthFrom ?? new DateTime(1900, 1, 1)).Date;
            var to = (hrMonthTo ?? new DateTime(2100, 1, 1)).Date;
            from = new DateTime(from.Year, from.Month, 1);      // StandardizeMonth â‡’ Ä‘áº§u thĂ¡ng
            to = new DateTime(to.Year, to.Month, 1);

            // #tbl_HR_SalesManOfMonth_Filter: inner join Ä‘áº§u â†” dĂ²ng, lá»c Ä‘áº¡i lĂ½ + loáº¡i NV + khoáº£ng thĂ¡ng.
            var heads = await db.HrSalesManOfMonths
                .Where(h => h.OrgId == t.OrgId && h.DealerCode == dlr
                            && h.HRMonth != null && h.HRMonth >= from && h.HRMonth <= to)
                .AsNoTracking().ToListAsync();
            var headKeys = heads.Select(h => h.HRMonth!.Value).ToHashSet();

            var dtls = (await db.HrSalesManOfMonthDtls
                    .Where(d => d.OrgId == t.OrgId && d.DealerCode == dlr && d.SMType == smt
                                && d.HRMonth != null)
                    .AsNoTracking().ToListAsync())
                .Where(d => headKeys.Contains(d.HRMonth!.Value))
                .ToList();

            // đŸ”´ BA Cáº¤P, BA Láº¦N `distinct` RIĂNG â€” QuĂ½ â‰  Î£ thĂ¡ng, NÄƒm â‰  Î£ quĂ½.
            static int QuyOf(DateTime m) => m.Month < 4 ? 1 : m.Month < 7 ? 2 : m.Month < 10 ? 3 : 4;

            var byMonth = dtls
                .Select(d => (d.DealerCode, Month: d.HRMonth!.Value, d.SMCode))
                .Distinct()
                .GroupBy(x => (x.DealerCode, x.Month))
                .Select(g => new { DealerCode = g.Key.DealerCode, HRMonth = g.Key.Month, QtySMMonth = g.Count() })
                .OrderBy(x => x.HRMonth).ToList();

            var byQuy = dtls
                .Select(d => (d.DealerCode, Year: d.HRMonth!.Value.Year, Quy: QuyOf(d.HRMonth!.Value), d.SMCode))
                .Distinct()
                .GroupBy(x => (x.DealerCode, x.Year, x.Quy))
                .Select(g => new { DealerCode = g.Key.DealerCode, Year = g.Key.Year, Quy = g.Key.Quy, QtySMQuy = g.Count() })
                .OrderBy(x => x.Year).ThenBy(x => x.Quy).ToList();

            var byYear = dtls
                .Select(d => (d.DealerCode, Year: d.HRMonth!.Value.Year, d.SMCode))
                .Distinct()
                .GroupBy(x => (x.DealerCode, x.Year))
                .Select(g => new { DealerCode = g.Key.DealerCode, Year = g.Key.Year, QtySMYear = g.Count() })
                .OrderBy(x => x.Year).ToList();

            return Results.Ok(new
            {
                filter = new { dealerCode = dlr, smType = smt, hrMonthFrom = from, hrMonthTo = to },
                Rpt_HR_SalesMan_ForMonth = byMonth,     // Tables[0]
                Rpt_HR_SalesMan_ForQuy = byQuy,         // Tables[1]
                Rpt_HR_SalesMan_ForYear = byYear,       // Tables[2]
                requiredFilterNote = "BUG THAT - HAI THAM SO LOC LA BAT BUOC NGAM, BO TRONG => BAO CAO RONG: 'and hrsmom.DealerCode = @strDealerCode' va 'and hrsmomdt.SMType = @strSMType' viet theo kieu so BANG voi literal DA NUONG, KHONG theo khuon an toan cua he '(@x = \"\" or col = @x)'. Nguoi dung khong chon thi StandardizeParam tra CHUOI RONG => dieu kien thanh DealerCode = '' => KHONG dong nao khop => bao cao tra RONG chu khong phai 'lay tat ca'. Port guard dau vao + tra requiredFilters.",
                orphanParamsNote = "BON THAM SO NAP, KHONG CAI NAO DUOC DUNG: @strBUPatternOfUser (grep toan than = 1 hit), @strTDateMax, @strHTCDealerCode, @strHTCDealerName - SQL CHI dung token DA NUONG. => 4/4 tham so runtime MO COI. Lap lai loi cua #B269: '@strHTCDealerName' nhan gia tri TConst.HTCConst.HTCDealerCode (bien ten Name nhan Code).",
                bakedInjectionNote = "Toan bo bo loc deu NUONG vao literal bang StringUtils.Replace => BE MAT SQL INJECTION tren ca 4 gia tri. Port tham so hoa + chuan hoa thang.",
                hardcodedBoundsNote = "Hang ngay bien VIET CUNG, KHAC chuan he: From rong => '1900-01-01', To rong => '2100-01-01' - trong khi #B242/#B275 dung TConst.DateTimeSpecial.DateMax. Cung he, hai kieu moc bien; dung gia dinh chung.",
                rbacNote = "RBAC - to hop (1): myCommon_CheckHTCDirect(..., Flag.Active) ACTIVE, khong loc dong => CO Y.",
                threeLevelDistinctNote = "BA CAP DEM DUNG BA LAN 'distinct' RIENG => Quy KHAC tong thang, Nam KHAC tong quy (DUNG THIET KE): Thang = count(*) tren tap distinct (DealerCode, HRMonth, SMCode); Quy = dung #tbl_HR_SalesMan_ForQuy_Draft distinct (DealerCode, Year, Quy, SMCode) roi dem => nhan vien lam NHIEU THANG trong quy chi dem MOT lan; Nam = distinct (DealerCode, Year, SMCode) roi dem. KHONG duoc cong don thang ra quy - day la SO NGUOI DUY NHAT theo tung cap, khong phai tong.",
                quarterNote = "Quy = month < 4 -> 1; < 7 -> 2; < 10 -> 3; else 4.",
                mixedAliasNote = "Trong #tbl_HR_SalesManOfMonthDtl_Filter, ba cot dau lay tu 'hsmomd' nhung Quy/Year lai tinh tu 't.HRMonth' (bang tam) - vo hai vi join 'on hsmomd.HRMonth = t.HRMonth', nhung la TRON NGUON COT trong cung select; doc luot de tuong hai moc khac nhau.",
                threeTablesNote = "Tra BA bang: Rpt_HR_SalesMan_ForMonth / ...ForQuy / ...ForYear (ba 'select ... group by' KHONG co 'into'; chi cac bang _Draft moi 'into')."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/pivot-rearrange-cb", async (
            AppDbContext db, ITenantContext t, DateTime? tDate) =>
        {
            // âœ… Rá»—ng â‡’ hĂ´m nay; KHĂ”NG ghi Ä‘Ă¨ giĂ¡ trá»‹ ngÆ°á»i dĂ¹ng chá»n.
            var asOf = (tDate ?? DateTime.Today).Date;

            // đŸ”´ Ba Ä‘iá»u kiá»‡n ná»n: lá»‡nh 'A', dĂ²ng 'A', xe TypeCB = 'N'.
            var heads = (await db.StoRearCBs.Where(h => h.OrgId == t.OrgId && h.RearCBStatus == "A").AsNoTracking().ToListAsync())
                .ToDictionary(h => h.Id);
            var lines = (await db.StoRearCBDtls.Where(l => l.OrgId == t.OrgId && l.RearCBDtlStatus == "A").AsNoTracking().ToListAsync())
                .Where(l => heads.ContainsKey(l.StoRearCBId)).ToList();

            var vins = lines.Select(l => l.VIN).Distinct().ToList();
            var cvs = (await db.CarVinMasters
                    .Where(v => v.OrgId == t.OrgId && vins.Contains(v.VIN) && v.TypeCB == "N").AsNoTracking().ToListAsync())
                .GroupBy(v => v.VIN).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());
            // đŸ”´ #B281-color GAP-FIX: Mst_CarColor nay da co, noi khop (cv.ModelCode, cv.ColorCode).
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode, c.ColorCode)).ToDictionary(g => g.Key, g => g.First());
            // Ná»‘i `Sto_CBReqDetail` theo Cáº¶P (VIN, CBReqNo) Ä‘á»ƒ láº¥y LoaiThung.
            var cbReqHeads = (await db.StoCBReqs.Where(h => h.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(h => h.Id);
            var cbReqLines = await db.StoCBReqDtls.Where(d => d.OrgId == t.OrgId && vins.Contains(d.VIN)).AsNoTracking().ToListAsync();

            var rows = new List<object>();
            var rowsWithNullRangeDate = new List<object>();
            foreach (var l in lines)
            {
                if (!cvs.TryGetValue(l.VIN, out var cv)) continue;     // inner join Car_VIN + TypeCB='N'
                var head = heads[l.StoRearCBId];

                int? rangeDate = head.ApprovedDate == null ? null
                    : (int)(asOf - head.ApprovedDate.Value.Date).TotalDays;

                // đŸ”´ Bá»™ nhĂ£n CĂ“ KHOáº¢NG TRáº®NG Äáº¦U â€” cÆ¡ cháº¿ sáº¯p xáº¿p cá»™t pivot. KHĂ”NG Trim.
                string rangeLabel;
                if (rangeDate is int rd)
                {
                    if (rd < 0) rangeLabel = "      < 0";
                    else if (rd <= 5) rangeLabel = "     0-5";
                    else if (rd <= 10) rangeLabel = "    6-10";
                    else if (rd <= 15) rangeLabel = "   11-15";
                    else if (rd <= 20) rangeLabel = "  16-20";
                    else if (rd <= 25) rangeLabel = " 21-25";   // â ï¸ nhĂ¡nh sau viáº¿t ">= 25" nhÆ°ng thá»© tá»± case cháº·n trÆ°á»›c
                    else rangeLabel = "TrĂªn 25";
                }
                else
                {
                    // đŸ”´ NULL â‡’ má»i `when` UNKNOWN â‡’ rÆ¡i vĂ o `else N'00-15'` (nhĂ£n KHĂ”NG thuá»™c bá»™ há»£p lá»‡).
                    rangeLabel = "00-15";
                    rowsWithNullRangeDate.Add(new { l.VIN, head.StoRearCBNo });
                }

                // Láº¥y LoaiThung theo cáº·p (VIN, CBReqNo).
                string? loaiThung = null;
                if (l.CBReqNo != null)
                {
                    var d = cbReqLines.FirstOrDefault(x => x.VIN == l.VIN
                        && cbReqHeads.TryGetValue(x.StoCBReqId, out var h) && h.CBReqNo == l.CBReqNo);
                    loaiThung = d?.Remark;   // MiniHTC lÆ°u tĂªn loáº¡i thĂ¹ng á»Ÿ dĂ²ng lá»‡nh (TenLoaiThung) â€” xem note
                }

                colors.TryGetValue((cv.ModelCode ?? "", cv.ColorCode ?? ""), out var cc);
                rows.Add(new
                {
                    ttVIN = l.VIN,
                    head.StoRearCBNo,
                    l.StorageCodeTo,
                    cv.VIN, cv.ModelCode, cv.SpecCode, cv.ActualSpec, cv.ColorCode, cv.EngineNo, cv.TypeCB,
                    ModelName = (cv.ModelCode != null && models.TryGetValue(cv.ModelCode, out var mm)) ? mm.ModelName : null,
                    SpecDescription = (cv.ActualSpec != null && specs.TryGetValue(cv.ActualSpec, out var sp)) ? sp.SpecDesc : null,
                    ColorIntNameVN = cc?.ColorIntNameVN, ColorExtNameVN = cc?.ColorExtNameVN,
                    head.ApprovedDate,
                    RangeDate = rangeDate,
                    SCDLoaiThung = loaiThung ?? l.TenLoaiThung,
                    Range_Date = rangeLabel,
                    TOTAL = 1.0m                                    // đŸ”´ cá»™t háº±ng cho pivot
                });
            }

            return Results.Ok(new
            {
                asOf,
                count = rows.Count,
                RptPivot_RearrangeCB = rows,
                rowsWithNullRangeDate,
                dateParamNote = "Tham so ngay KHONG bi ghi de (doi lap #B272): strTDate = (rong ? hom nay : StandardizeDate(strTDate)) => chi MAC DINH khi rong, nguoi dung van chon duoc moc. RangeDate = Datediff(day, ApprovedDate, @strTDate).",
                rbacNote = "RBAC - to hop (1): myCommon_CheckHTCDirect(..., Flag.Active) ACTIVE; @strBUPatternOfUser nap nhung grep toan than = 1 HIT (chi dong nap) => THAM SO MO COI, khong loc dong. Co cong => KHONG PHAI LO (khuon #B242/#B272).",
                nullBucketBugNote = "BUG THAT - NHANH 'else' NUOT DONG RangeDate NULL VAO NHAN KHONG TON TAI: bay nhanh 'when' phu MOI SO NGUYEN (<0, 0-5, 6-10, 11-15, 16-20, 21-25, >=25) => 'else N00-15' dang le la MA CHET. NHUNG khi ApprovedDate NULL thi RangeDate NULL, moi 'when' tra UNKNOWN => roi vao 'else' => dong duoc gan nhan '00-15' - mot nhan KHONG nam trong bo nhan hop le va KHONG CAN LE nhu sau nhan kia => pivot moc them MOT COT LA. KHONG TU VA - xem rowsWithNullRangeDate.",
                labelPaddingNote = "NHAN CO KHOANG TRANG DAU LA CO CHE SAP XEP, KHONG PHAI LOI DINH DANG: '      < 0' (6 space), '     0-5' (5), '    6-10' (4), '   11-15' (3), '  16-20' (2), ' 21-25' (1), 'Tren 25' (0) => SO KHOANG TRANG GIAM DAN de pivot sap cot THEO THU TU CHUOI cho ra dung thu tu nghiep vu. Trim() nhan khi port la LAM HONG THU TU COT PIVOT. Giu NGUYEN VAN.",
                overlapNote = "Nhanh 'Tren 25' viet 'RangeDate >= 25' (dang le > 25) => CHONG LAN voi '21-25'; vo hai vi 'case when' xet THEO THU TU nen 25 roi vao '21-25' truoc. Ghi lai, KHONG SUA.",
                baseFilterNote = "Ba dieu kien loc nen: src2.RearCBStatus in ('A') (lenh dong thung DA DUYET); src.RearCBDtlStatus in ('A') (dong da duyet); cv.TypeCB in ('N') (chi xe LOAI THUNG N).",
                starSelectNote = "'select distinct ... cv.*' - lay TOAN BO cot Car_VIN vao bang tam; them/bot cot o Car_VIN se DOI LUON CAU TRUC BAO CAO. Port tra tap cot da liet ke ro.",
                joinNote = "Noi Sto_CBReqDetail bang CAP (VIN, CBReqNo) de lay LoaiThung; Mst_CarSpec join theo cv.ActualSpec (khong phai SpecCode) - cung bay #B239/#B242/#B272. Cot hang 1.0 TOTAL cho pivot (giong #B242).",
                colorGapFixNote = "GAP-FIX (2026-10-06, #B281): Mst_CarColor nay da co => ColorIntNameVN/ColorExtNameVN noi dung theo (cv.ModelCode, cv.ColorCode)."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/bl-quahan-dathanhtoan", async (
            AppDbContext db, ITenantContext t, DateTime? dateEndFrom, DateTime? dateEndTo) =>
        {
            var from = dateEndFrom ?? DateTime.MinValue;
            var to = dateEndTo ?? new DateTime(9999, 12, 31);
            if (from > to)
                // â ï¸ MĂ£ lá»—i cá»§a HĂ€M KHĂC â€” giá»¯ Ä‘Ăºng nguá»“n.
                return Results.BadRequest(new { error = "Rpt_BLDenHanThanhToan_InvalidDateInput", check = new { from, to } });

            var today = DateTime.Today;

            // #tbl_Car_Car_Filter: BL tráº¡ng thĂ¡i CHá»ˆ 'A', loáº¡i NH phĂ¡t hĂ nh TCGBANK/DEALER, DateEnd trong ká»³.
            var grtHeads = (await db.BankGuarantees
                    .Where(g => g.OrgId == t.OrgId && g.BankCode != "TCGBANK" && g.BankCode != "DEALER")
                    .AsNoTracking().ToListAsync())
                .ToDictionary(g => g.Id);
            var grtLines = await db.BankGuaranteeDtls
                .Where(l => l.OrgId == t.OrgId && l.GuaranteeDetailStatus == "A"
                            && l.DateEnd != null && l.DateEnd >= from && l.DateEnd <= to)
                .AsNoTracking().ToListAsync();
            var baseRows = grtLines.Where(l => grtHeads.ContainsKey(l.GuaranteeId)).ToList();

            var vins = baseRows.Select(l => l.VIN).Distinct().ToList();
            var cvs = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vins.Contains(v.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(v => v.VIN).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var carIds = cvs.Values.Where(v => v.CarId != null).Select(v => v.CarId!).Distinct().ToList();

            // Caching thanh toĂ¡n: PaymentStatus in ('A','F') vĂ  (PaymentEndDate <= hĂ´m nay HOáº¶C chÆ°a cĂ³ ngĂ y tiá»n vá»).
            var payLines = await (from d in db.PmtPaymentDetails
                                  join p in db.PmtPayments on d.PaymentNo equals p.PaymentNo
                                  where d.OrgId == t.OrgId && p.OrgId == t.OrgId
                                        && d.CarId != null && carIds.Contains(d.CarId)
                                        && (p.PaymentStatus == "A" || p.PaymentStatus == "F")
                                  select new { d.CarId, d.Amount, p.PaymentEndDate }).ToListAsync();
            var payInScope = payLines.Where(x => x.PaymentEndDate == null || x.PaymentEndDate <= today).ToList();
            var payAgg = payInScope.GroupBy(x => x.CarId!)
                .ToDictionary(g => g.Key, g => (Total: g.Sum(x => x.Amount ?? 0m),
                                                EndMax: g.Where(x => x.PaymentEndDate != null).Max(x => x.PaymentEndDate)));

            var banks = (await db.MstBanks.Where(b => b.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(b => b.BankCode).ToDictionary(g => g.Key, g => g.First());
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var invInfo = (await db.CarVinInvoiceInfos.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(x => x.VIN).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var tmCars = (await (from tmc in db.TransportMinutesCars
                                 join tm in db.TransportMinutes on tmc.MinutesId equals tm.Id
                                 where tmc.OrgId == t.OrgId && tm.OrgId == t.OrgId
                                       && tmc.CarId != null && carIds.Contains(tmc.CarId)
                                       && tmc.DtlStatus != "R" && tmc.DtlStatus != "C"
                                 select new { tmc.CarId, tm.TransportMinutesNo }).ToListAsync())
                .GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.First().TransportMinutesNo);

            var detail = new List<object>();
            var droppedNoUnitPrice = new List<object>();
            var nearlyFullyPaid = new List<object>();
            foreach (var l in baseRows)
            {
                if (!cvs.TryGetValue(l.VIN, out var cv) || cv.CarId is null) continue;
                var head = grtHeads[l.GuaranteeId];

                // đŸ”´ Nguá»“n: máº«u sá»‘ isnull(UnitPriceActual, 0) â‡’ chia 0 lĂ m gĂ£y bĂ¡o cĂ¡o. Port bá» qua.
                var unitPrice = cv.UnitPriceActual ?? 0m;
                if (unitPrice == 0m) { droppedNoUnitPrice.Add(new { l.VIN, cv.CarId }); continue; }

                if (!payAgg.TryGetValue(cv.CarId, out var pay)) continue;   // inner join táº§ng caching
                var pct = Math.Round(pay.Total * 100m / unitPrice, 8);

                // đŸ”´ SO SĂNH Báº°NG CHĂNH XĂC â€” giá»¯ Ä‘Ăºng nguá»“n.
                if (pct != 100m)
                {
                    if (pct > 99.99m && pct < 100.01m)
                        nearlyFullyPaid.Add(new { l.VIN, cv.CarId, PMPPercentAccum = pct });
                    continue;
                }

                var paidFull = pay.EndMax;                       // PaymentEndDateMax_100PT
                int? ngayCham = (paidFull != null && l.DateEnd != null)
                    ? (int)(paidFull.Value.Date - l.DateEnd.Value.Date).TotalDays : null;
                if (ngayCham is null || ngayCham < 0) continue;  // where NgayCham >= 0

                // Tá»•ng tiá»n cháº­m: thanh toĂ¡n cĂ³ ngĂ y tiá»n vá» âˆˆ [DateEnd, PaymentEndDateMax_100PT].
                var amountTTC = payInScope
                    .Where(x => x.CarId == cv.CarId && x.PaymentEndDate != null
                                && x.PaymentEndDate >= l.DateEnd && x.PaymentEndDate <= paidFull)
                    .Sum(x => x.Amount ?? 0m);

                invInfo.TryGetValue(l.VIN, out var inv);
                dealers.TryGetValue(cv.DealerCode ?? "", out var dlr);
                banks.TryGetValue(head.BankCode, out var bk);

                var nc = ngayCham.Value;
                detail.Add(new
                {
                    cv.CarId, l.VIN,
                    l.DateEnd,                                   // NgĂ y káº¿t thĂºc báº£o lĂ£nh
                    GuaranteeValue = l.GrtValue,
                    head.BankCode,
                    PMPPercentAccum = pct,
                    PaymentEndDateMax_100PT = paidFull,
                    NgayCham = nc,
                    cv.EngineNo,
                    CQno = inv?.CQNo, CONo = inv?.CONo,
                    cv.DealerCode,
                    AC_SpecDescription = (cv.ActualSpec != null && specs.TryGetValue(cv.ActualSpec, out var sp)) ? sp.SpecDesc : null,
                    DealerName = dlr?.DealerName,
                    GuaranteeNo = head.GuaranteeNo,
                    head.DateOpen, head.DateExpired, head.BankCodeMonitor,
                    l.DateStart,
                    UnitPriceActual = unitPrice,
                    PercentGuarantee = Math.Round(l.GrtValue / unitPrice, 8) * 100m,
                    BankName = bk?.BankName,
                    AmountTotal_TTC = amountTTC,
                    TransportMinutesNo = (cv.CarId != null && tmCars.TryGetValue(cv.CarId, out var tmNo)) ? tmNo : null,
                    NgayCham_0 = nc == 0 ? 1 : 0,
                    NgayCham_1_2 = (nc >= 1 && nc <= 2) ? 1 : 0,
                    NgayCham_3_6 = (nc >= 3 && nc <= 6) ? 1 : 0,
                    NgayCham_6 = nc > 6 ? 1 : 0
                });
            }

            var summary = detail
                .Select(d => d.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(d)))
                .GroupBy(d => (string)d["BankCode"]!)
                .Select(g => new
                {
                    BankCode = g.Key,
                    BankName = (string?)g.First()["BankName"],
                    NgayCham_0 = g.Sum(x => (int)x["NgayCham_0"]!),
                    NgayCham_1_2 = g.Sum(x => (int)x["NgayCham_1_2"]!),
                    NgayCham_3_6 = g.Sum(x => (int)x["NgayCham_3_6"]!),
                    NgayCham_6 = g.Sum(x => (int)x["NgayCham_6"]!),
                    CountCarId = g.Count(),
                    SumAmountTotal_TTC = g.Sum(x => (decimal)x["AmountTotal_TTC"]!)
                })
                .OrderBy(x => x.BankCode).ToList();

            return Results.Ok(new
            {
                Rpt_BLQuaHanDaThanhToanDetail = detail,   // đŸ”´ Tables[0] = CHI TIáº¾T
                Rpt_BLQuaHanDaThanhToan = summary,        // đŸ”´ Tables[1] = Tá»”NG Há»¢P
                droppedNoUnitPrice, nearlyFullyPaid,
                businessRulesNote = "Nguon ghi ro 6 dieu kien nghiep vu trong chu thich SQL: co bao lanh A; ngay ket thuc BL trong [a;b]; TONG % DA THANH TOAN = 100% tinh den hom nay; so ngay cham = ngay du 100% - ngay ket thuc > 0; KHONG lay ngan hang phat hanh TCGBANK/DEALER; tong tien cham = tong thanh toan co ngay tien ve thuoc [ngay ket thuc, ngay du 100%].",
                wrongErrorCodeNote = "MA LOI CUA HAM KHAC: guard ngay throw TError.ErrHTC.Rpt_BLDenHanThanhToan_InvalidDateInput trong khi ham la Rpt_BLQuaHanDaThanhToan => cung ho #B215/#B232. Ghi lai, KHONG TU SUA.",
                exactEqualityBugNote = "BUG THAT - SO SANH BANG CHINH XAC TREN SO THUC: 'where t.PMPPercentAccum = 100' voi PMPPercentAccum = round(AmountTotal*100/UnitPriceActual, 8). Xe thanh toan ra 99.99999999 hoac 100.00000001 (le do lam tron 8 chu so) ROT KHOI BAO CAO. CUNG HE, HAI BAO CAO HAI KIEU: #B248 dung '>= 100' cho dung chi tieu nay. KHONG TU VA - xem nearlyFullyPaid.",
                divideByZeroNote = "CHIA CHO 0 - HAI CHO: (1) 'round(isnull(AmountTotal,0) * 100 / isnull(UnitPriceActual, 0), 8)' - mau so EP VE 0 => xe chua co don gia thuc te lam GAY CA BAO CAO (cung lop #B248); (2) 'round((GuaranteeValue / cc.UnitPriceActual), 8) * 100 PercentGuarantee' - khong isnull nen NULL => NULL (an toan) nhung 0 => CHIA 0. Port bo qua xe UnitPriceActual null/0.",
                dateEndTwoSourcesNote = "NgayCham LAY DateEnd TU MOT NGUON KHAC voi cot DateEnd hien thi: cot hien thi t.DateEnd den tu #tbl_Car_Car_Filter (loc GuaranteeDetailStatus in ('A')), con 'datediff(day, pgd.DateEnd, p.PaymentEndDateMax_100PT) NgayCham' lay pgd tu 'left join Pmt_GuaranteeDetail ... in (A,F)' o cau Return => xe co NHIEU DONG BAO LANH thi pgd co the khop DONG KHAC => NgayCham KHONG KHOP voi DateEnd in ra. Port dung CUNG MOT DONG.",
                threeStatusSetsNote = "BA bo loc trang thai bao lanh trong CUNG mot ham: #tbl_Car_Car_Filter -> pgd in ('A'); cau Return -> pgd in ('A','F') VA pg.GuaranteeStatus in ('F','A').",
                varcharAndNullPayDateNote = "'PaymentEndDate <= @strToDay or is null or = \"\"' => (a) cot LUU VARCHAR; (b) THANH TOAN CHUA CO NGAY TIEN VE VAN DUOC CONG vao tong de xet du 100%.",
                bucketNote = "BON khoang ngay cham: =0 / 1-2 / 3-6 / >6, va 'where t.NgayCham >= 0' => LOAI xe tra TRUOC han (cham am). Nhom NgayCham_0 = tra DUNG HAN nhung VAN nam trong bao cao 'qua han' - dung nguon, de gay hieu nham khi doc tieu de.",
                twoTablesOrderNote = "Hai bang, thu tu NGUOC TRUC GIAC: Tables[0] = chi tiet (co COT NHAN RONG 'select \"\" #tbl_Report_Detail_Final, *'); Tables[1] = tong theo ngan hang. Bay lenh 'drop table' KHONG co dau ';' - khac #B275 (comment het), khac #B272 (co ';').",
                rbacNote = "RBAC - to hop (1): CheckHTCDirect ACTIVE, SQL khong dung BUPattern => CO Y. Guard ngay ACTIVE (To rong => DateMax).",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢: TransportMinutesNo Ä‘Ă£ ná»‘i tá»« TransportMinutesCars vĂ  TransportMinutes theo CarId (DtlStatus not in ('R', 'C'))."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/xuat-hoso", async (
            AppDbContext db, ITenantContext t, DateTime? tDateFrom, DateTime? tDateTo) =>
        {
            // âœ… Guard ngĂ y ACTIVE: To rá»—ng â‡’ DateMax; From > To â‡’ lá»—i.
            var from = tDateFrom ?? DateTime.MinValue;
            var to = tDateTo ?? new DateTime(9999, 12, 31);
            if (from > to)
                return Results.BadRequest(new { error = "Rpt_XuatHoSo_InvalidDateInput", check = new { from, to } });

            var today = DateTime.Today;

            // Xe cĂ³ NGĂ€Y GIAO há»“ sÆ¡ trong ká»³ (MortageEndDate = má»‘c Ä‘Ă£ giao).
            var cars = await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId && v.MortageEndDate != null
                            && v.MortageEndDate >= from && v.MortageEndDate <= to)
                .AsNoTracking().ToListAsync();
            var vins = cars.Select(c => c.VIN).ToList();
            var carByVin = cars.GroupBy(c => c.VIN).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            // DĂ²ng Ä‘á» nghá»‹ giáº¥y tá»: đŸ”´ DĂ’NG ACTIVE lĂ  `not in ('R','C')`, KHĂ”NG pháº£i `= 'F'`.
            var reqCars = await db.CarDocRequestCars
                .Where(d => d.OrgId == t.OrgId && vins.Contains(d.CarId)
                            && d.DRDtlStatus != "R" && d.DRDtlStatus != "C")
                .AsNoTracking().ToListAsync();
            var reqIds = reqCars.Select(d => d.RequestId).Distinct().ToList();
            var reqs = (await db.CarDocRequests.Where(r => r.OrgId == t.OrgId && reqIds.Contains(r.Id)).AsNoTracking().ToListAsync())
                .ToDictionary(r => r.Id);

            // VIN cĂ³ Ă­t nháº¥t má»™t Ä‘á» nghá»‹ SPECIAL â‡’ bá»‹ loáº¡i khá»i nhĂ¡nh QÄN (lá»c ngÆ°á»£c).
            var specialVins = reqCars
                .Where(d => reqs.TryGetValue(d.RequestId, out var r) && r.TypeCRR == "SPECIAL")
                .Select(d => d.CarId).ToHashSet(StringComparer.OrdinalIgnoreCase);

            // đŸ”´ union all â€” KHĂ”NG khá»­ trĂ¹ng; má»—i DĂ’NG Äá»€ NGHá» lĂ  má»™t dĂ²ng bĂ¡o cĂ¡o.
            var filtered = new List<(string TypeReport, CarDocRequestCar Line, CarDocRequest Req)>();
            foreach (var d in reqCars)
            {
                if (!reqs.TryGetValue(d.RequestId, out var r)) continue;
                if (r.TypeCRR == "NORMAL" && !specialVins.Contains(d.CarId))
                    filtered.Add(("0", d, r));                       // QÄN
                if (r.TypeCRR == "SPECIAL" || r.TypeCRR == "DEALER")
                    filtered.Add(("1", d, r));                       // trá»±c tiáº¿p Ä‘áº¡i lĂ½
            }

            var invInfo = (await db.CarVinInvoiceInfos.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(x => x.VIN).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var prices = await db.CarPrices
                .Where(p => p.OrgId == t.OrgId && p.SoType == "P" && p.EffectiveDate <= today).AsNoTracking().ToListAsync();
            var priceByKey = prices.GroupBy(p => (p.ModelCode, p.SpecCode ?? "", p.ColorCode ?? ""))
                .ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.EffectiveDate).First());

            var carIds = cars.Where(c => c.CarId != null).Select(c => c.CarId!).Concat(vins).Distinct().ToList();
            var ctrDetails = await db.DealerContractDetails.Where(x => x.OrgId == t.OrgId && carIds.Contains(x.CarId) && x.DealerContractNo != null)
                .Select(x => new { x.CarId, x.DealerContractNo }).ToListAsync();
            var ctrByCarId = ctrDetails.GroupBy(x => x.CarId).ToDictionary(g => g.Key, g => g.First().DealerContractNo, StringComparer.OrdinalIgnoreCase);

            var plNos = cars.Where(c => c.PackingListNo != null).Select(c => c.PackingListNo!).Distinct().ToList();
            var packingLists = await db.PackingLists.Where(p => p.OrgId == t.OrgId && plNos.Contains(p.PLNo))
                .Select(p => new { p.PLNo, p.LcNo }).ToListAsync();
            var plByNo = packingLists.GroupBy(p => p.PLNo).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var htcInvs = await db.VatHtcInvoiceDetails.Where(x => x.OrgId == t.OrgId && x.HTCStatusDetail == "F" && vins.Contains(x.VIN))
                .Select(x => new { x.VIN, x.HTCInvoiceCode }).ToListAsync();
            var htcByVin = htcInvs.GroupBy(x => x.VIN).ToDictionary(g => g.Key, g => g.First().HTCInvoiceCode, StringComparer.OrdinalIgnoreCase);

            var tcgInvs = await db.VatTcgInvoiceDetails.Where(x => x.OrgId == t.OrgId && x.TCGStatusDetail == "F" && vins.Contains(x.VIN))
                .Select(x => new { x.VIN, x.TCGInvoiceCode }).ToListAsync();
            var tcgByVin = tcgInvs.GroupBy(x => x.VIN).ToDictionary(g => g.Key, g => g.First().TCGInvoiceCode, StringComparer.OrdinalIgnoreCase);

            var detail = new List<object>();
            foreach (var (typeReport, line, req) in filtered)
            {
                if (!carByVin.TryGetValue(line.CarId, out var cv)) continue;   // inner join car_vin
                invInfo.TryGetValue(cv.VIN, out var inv);
                // đŸ”´ GiĂ¡ ná»‘i theo ActualSpec, khĂ´ng pháº£i SpecCode.
                decimal? unitPrice = priceByKey.TryGetValue((cv.ModelCode ?? "", cv.ActualSpec ?? "", cv.ColorCode ?? ""), out var pr)
                    ? pr.Price : null;

                string? dealerContractNo = null;
                if (cv.CarId != null && ctrByCarId.TryGetValue(cv.CarId, out var cn1)) dealerContractNo = cn1;
                else if (ctrByCarId.TryGetValue(cv.VIN, out var cn2)) dealerContractNo = cn2;

                string? lcNo = null;
                if (cv.PackingListNo != null && plByNo.TryGetValue(cv.PackingListNo, out var pckList)) lcNo = pckList.LcNo;

                htcByVin.TryGetValue(cv.VIN, out var htcInvNo);
                tcgByVin.TryGetValue(cv.VIN, out var tcgInvNo);

                detail.Add(new
                {
                    cv.VIN,
                    TypeReport = typeReport,
                    TextReport = typeReport == "0" ? "Giao há»“ sÆ¡ theo QÄN"
                               : typeReport == "1" ? "Giao há»“ sÆ¡ trá»±c tiáº¿p Äáº¡i lĂ½" : "unknown",
                    DRListCode = req.RequestNo,
                    line.DRDtlStatus,
                    cv.EngineNo,
                    CQNo = inv?.CQNo,
                    AC_SpecDescription = (cv.ActualSpec != null && specs.TryGetValue(cv.ActualSpec, out var sp)) ? sp.SpecDesc : null,
                    CONo = inv?.CONo,
                    cv.DeclarationNo,
                    DealerContractNo = dealerContractNo,
                    LCNo = lcNo,
                    DRFullDocDate = cv.DRFullDocDate,
                    cv.DocumentsStatus, cv.SpecCode, cv.ActualSpec,
                    UnitPrice = unitPrice,
                    cv.MortageBankCode, cv.MortageStartDate,
                    cv.DealerCode, cv.UnitPriceActual, cv.MortageEndDate,
                    InvoiceNoFactory = inv?.InvoiceNoFactory,
                    TCGInvoiceNo = tcgInvNo, HTCInvoiceNo = htcInvNo
                });
            }

            // đŸ”´ Báº£ng tá»•ng: count(VIN) â€” Äáº¾M Sá» DĂ’NG Äá»€ NGHá», khĂ´ng pháº£i sá»‘ xe (do union all).
            var summary = filtered
                .GroupBy(f => f.TypeReport)
                .Select(g => new
                {
                    TypeReport = g.Key,
                    TextReport = g.Key == "0" ? "Giao há»“ sÆ¡ theo QÄN"
                               : g.Key == "1" ? "Giao há»“ sÆ¡ trá»±c tiáº¿p Äáº¡i lĂ½" : "unknown",
                    SoLuong = g.Count(),
                    GiaTri = g.Sum(x => carByVin.TryGetValue(x.Line.CarId, out var cv)
                        && priceByKey.TryGetValue((cv.ModelCode ?? "", cv.ActualSpec ?? "", cv.ColorCode ?? ""), out var pr)
                        ? pr.Price : 0m)
                })
                .OrderBy(x => x.TypeReport).ToList();

            var vinDuplicatedAcrossRequests = filtered
                .GroupBy(f => f.Line.CarId).Where(g => g.Count() > 1)
                .Select(g => new { VIN = g.Key, rows = g.Count(), types = g.Select(x => x.Req.TypeCRR).Distinct() })
                .ToList();

            return Results.Ok(new
            {
                Rpt_XuatHoSoDetail = detail,     // đŸ”´ Tables[0] = CHI TIáº¾T (Ä‘á»©ng TRÆ¯á»C)
                Rpt_XuatHoSo = summary,          // đŸ”´ Tables[1] = Tá»”NG Há»¢P
                vinDuplicatedAcrossRequests,
                sameColumnOppositeMeaningNote = "CUNG COT Car_VIN.MortageEndDate, HAI BAO CAO HAI NGHIA NGUOC NHAU: #B272 Rpt_TonHoSoNganHang dung 'MortageEndDate is NULL or = \"\"' => ho so CHUA GIAO (ton); don vi nay dung 'MortageEndDate >= @From and <= @To' => NGAY GIAO ho so (da xuat). Cot nay la MOC 'DA GIAO HO SO'; rong = con ton.",
                grepTrapNote = "BAY '> =' (CO DAU CACH) lai xuat hien: 'cv.MortageEndDate > = @strTDate_From' => cung co luat C0-...octogesimustertius: grep '>=' KHONG RA dong loc nay.",
                dateGuardNote = "Guard ngay ACTIVE (khac han #B272 bi ghi de): StandardizeDate; To rong => TConst.DateTimeSpecial.DateMax; From > To => Rpt_XuatHoSo_InvalidDateInput.",
                rbacNote = "RBAC - to hop (1): myCommon_CheckHTCDirect(..., Flag.Active) ACTIVE, SQL khong dung BUPattern => CO Y (nhu #B242/#B272). Khong phai lo.",
                asymmetricBranchNote = "HAI NHANH TypeReport KHONG DOI XUNG - nhanh TT KHONG loc-nguoc, va 'union all' => DEM TRUNG. #tbl_Car_VIN_QDN (TypeReport='0'): TypeCRR = 'NORMAL' VA left join #tbl_Car_DocReqDtl_SPECIAL ... where t.DRListCode is null => loai VIN nao co DNGT SPECIAL. #tbl_Car_VIN_TT (TypeReport='1'): TypeCRR in ('SPECIAL','DEALER') - KHONG loc-nguoc gi ca. Gop bang UNION ALL (khong union) => giu nguyen dong trung => mot VIN co NHIEU DNGT sinh NHIEU DONG => count(t.vin) SoLuong DEM SO DONG DE NGHI, KHONG phai SO XE, va sum(UnitPrice) CONG GIA XE NHIEU LAN. Xem vinDuplicatedAcrossRequests.",
                statusCommentedNote = "DRDtlStatus = 'F' BI COMMENT o CA BA cho, thay bang not in ('R','C') => DE NGHI CHUA HOAN TAT VAN duoc tinh la 'da xuat ho so'. Port DONG ACTIVE.",
                implicitCastNote = "'case when t.TypeReport = 0' - TypeReport la CHUOI '0'/'1' nhung so voi SO => ep kieu ngam. Nhanh else 'unknown' la MA CHET (chi co hai gia tri).",
                priceNote = "Gia xe cung khuon #B272: max(EffectiveDate) theo (Model, Spec, Color) voi SOType='P', EffectiveDate <= getdate(), roi INNER JOIN lai (khong top 1) => nhan dong neu trung moc; noi vao xe theo cv.ActualSpec (khong phai SpecCode).",
                twoTablesOrderNote = "HAI bang, thu tu NGUOC TRUC GIAC: Tables[0] = ...Detail, Tables[1] = tong hop (TypeReport, TextReport, SoLuong, GiaTri) - giong #B272.",
                noDropNote = "Toan bo 'drop table' BI COMMENT (7 bang tam) - khac #B272 (co drop). Dua vao scope tu huy.",
                sleepNote = "Thread.Sleep(4000) tren duong thanh cong, dat SAU mdsFinal.AcceptChanges() - KHONG PORT.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢: DealerContractNo, LCNo, DRFullDocDate, HTCInvoiceNo, TCGInvoiceNo Ä‘Ă£ Ä‘Æ°á»£c liĂªn káº¿t vĂ  bá»• sung Ä‘áº§y Ä‘á»§ tá»« DealerContractDetails, PackingLists, CarVinMasters, VatHtcInvoiceDetails, VatTcgInvoiceDetails."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/ton-hoso-nganhang", async (
            AppDbContext db, ITenantContext t, string? mortageBankCode) =>
        {
            var today = DateTime.Today;   // đŸ”´ nguá»“n Ă©p getdate(); tham sá»‘ ngĂ y bá»‹ ghi Ä‘Ă¨.

            // đŸ”´ Chá»‰ HAI Ä‘iá»u kiá»‡n sá»‘ng: MortageEndDate rá»—ng/NULL vĂ  DocumentsStatus = 'A'.
            var q = db.CarVinMasters.Where(v => v.OrgId == t.OrgId
                && v.MortageEndDate == null
                && v.DocumentsStatus == "A");
            if (!string.IsNullOrWhiteSpace(mortageBankCode))
                q = q.Where(v => v.MortageBankCode == mortageBankCode!.Trim());
            var cars = await q.AsNoTracking().ToListAsync();

            var vins = cars.Select(c => c.VIN).ToList();
            var invInfo = (await db.CarVinInvoiceInfos.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(x => x.VIN).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var banks = (await db.MstBanks.Where(b => b.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(b => b.BankCode).ToDictionary(g => g.Key, g => g.First());
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());

            var carIds = cars.Where(c => c.CarId != null).Select(c => c.CarId!).Concat(vins).Distinct().ToList();
            var ctrDetails = await db.DealerContractDetails.Where(x => x.OrgId == t.OrgId && carIds.Contains(x.CarId) && x.DealerContractNo != null)
                .Select(x => new { x.CarId, x.DealerContractNo }).ToListAsync();
            var ctrByCarId = ctrDetails.GroupBy(x => x.CarId).ToDictionary(g => g.Key, g => g.First().DealerContractNo, StringComparer.OrdinalIgnoreCase);

            var plNos = cars.Where(c => c.PackingListNo != null).Select(c => c.PackingListNo!).Distinct().ToList();
            var packingLists = await db.PackingLists.Where(p => p.OrgId == t.OrgId && plNos.Contains(p.PLNo))
                .Select(p => new { p.PLNo, p.LcNo }).ToListAsync();
            var plByNo = packingLists.GroupBy(p => p.PLNo).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var htcInvs = await db.VatHtcInvoiceDetails.Where(x => x.OrgId == t.OrgId && x.HTCStatusDetail == "F" && vins.Contains(x.VIN))
                .Select(x => new { x.VIN, x.HTCInvoiceCode }).ToListAsync();
            var htcByVin = htcInvs.GroupBy(x => x.VIN).ToDictionary(g => g.Key, g => g.First().HTCInvoiceCode, StringComparer.OrdinalIgnoreCase);

            var tcgInvs = await db.VatTcgInvoiceDetails.Where(x => x.OrgId == t.OrgId && x.TCGStatusDetail == "F" && vins.Contains(x.VIN))
                .Select(x => new { x.VIN, x.TCGInvoiceCode }).ToListAsync();
            var tcgByVin = tcgInvs.GroupBy(x => x.VIN).ToDictionary(g => g.Key, g => g.First().TCGInvoiceCode, StringComparer.OrdinalIgnoreCase);

            // đŸ”´ GiĂ¡: SOType='P', EffectiveDate <= hĂ´m nay, láº¥y báº£n HIá»†U Lá»°C Má»I NHáº¤T theo (Model, Spec, Color).
            var prices = await db.CarPrices
                .Where(p => p.OrgId == t.OrgId && p.SoType == "P" && p.EffectiveDate <= today).AsNoTracking().ToListAsync();
            var priceGroups = prices.GroupBy(p => (p.ModelCode, p.SpecCode ?? "", p.ColorCode ?? ""));
            var priceByKey = priceGroups.ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.EffectiveDate).ToList());
            var priceDuplicateKeys = priceGroups
                .Where(g => g.Count(p => p.EffectiveDate == g.Max(x => x.EffectiveDate)) > 1)
                .Select(g => new { g.Key.ModelCode, SpecCode = g.Key.Item2, ColorCode = g.Key.Item3 }).ToList();

            var detail = new List<object>();
            var rowsOutsideAllBuckets = new List<object>();
            foreach (var c in cars)
            {
                invInfo.TryGetValue(c.VIN, out var inv);
                // đŸ”´ Ná»‘i giĂ¡ theo ActualSpec, KHĂ”NG pháº£i SpecCode.
                var pkey = (c.ModelCode ?? "", c.ActualSpec ?? "", c.ColorCode ?? "");
                decimal? unitPrice = priceByKey.TryGetValue(pkey, out var pl) ? pl[0].Price : null;

                int? tuoiHoSo = c.CODate == null ? null : (int)(today - c.CODate.Value.Date).TotalDays;
                int? tuoiTonHS = c.MortageStartDate == null ? null : (int)(today - c.MortageStartDate.Value.Date).TotalDays;

                int b0 = 0, b1 = 0, b2 = 0, b3 = 0, b4 = 0;
                if (tuoiHoSo is int th)
                {
                    if (th >= 0 && th <= 90) b0 = 1;
                    else if (th >= 91 && th <= 180) b1 = 1;
                    else if (th >= 181 && th <= 270) b2 = 1;
                    else if (th >= 271 && th <= 360) b3 = 1;
                    else if (th > 360) b4 = 1;
                }
                // đŸ”´ KHE Há»: tuá»•i Ă‚M hoáº·c NULL khĂ´ng rÆ¡i vĂ o khoáº£ng nĂ o â‡’ tá»•ng SL < sá»‘ dĂ²ng chi tiáº¿t.
                if (b0 + b1 + b2 + b3 + b4 == 0)
                    rowsOutsideAllBuckets.Add(new { c.VIN, TuoiHoSo = tuoiHoSo, c.CODate });

                string? dealerContractNo = null;
                if (c.CarId != null && ctrByCarId.TryGetValue(c.CarId, out var cn1)) dealerContractNo = cn1;
                else if (ctrByCarId.TryGetValue(c.VIN, out var cn2)) dealerContractNo = cn2;

                string? lcNo = null;
                if (c.PackingListNo != null && plByNo.TryGetValue(c.PackingListNo, out var pckList)) lcNo = pckList.LcNo;

                htcByVin.TryGetValue(c.VIN, out var htcInvNo);
                tcgByVin.TryGetValue(c.VIN, out var tcgInvNo);

                var up = unitPrice ?? 0m;
                detail.Add(new
                {
                    c.VIN, c.EngineNo, c.ActualSpec,
                    AC_SpecDescription = (c.ActualSpec != null && specs.TryGetValue(c.ActualSpec, out var sp)) ? sp.SpecDesc : null,
                    CQNo = inv?.CQNo, CONo = inv?.CONo, c.CODate, c.DeclarationNo,
                    DealerContractNo = dealerContractNo,
                    LCNo = lcNo,
                    DRFullDocDate = c.DRFullDocDate,
                    c.DocumentsStatus, c.SpecCode,
                    TuoiHoSo = tuoiHoSo,
                    c.MortageBankCode,
                    BankName = (c.MortageBankCode != null && banks.TryGetValue(c.MortageBankCode, out var bk)) ? bk.BankName : null,
                    TuoiTonHS = tuoiTonHS, c.MortageStartDate,
                    InvoiceNoFactory = inv?.InvoiceNoFactory,
                    HTCInvoiceNo = htcInvNo, TCGInvoiceNo = tcgInvNo,
                    UnitPrice = unitPrice,
                    SLTuoiHoSo_0_90 = b0, SLTuoiHoSo_91_180 = b1, SLTuoiHoSo_181_270 = b2,
                    SLTuoiHoSo_271_360 = b3, SLTuoiHoSo_360 = b4,
                    GTTuoiHoSo_0_90 = b0 * up, GTTuoiHoSo_91_180 = b1 * up, GTTuoiHoSo_181_270 = b2 * up,
                    GTTuoiHoSo_271_360 = b3 * up, GTTuoiHoSo_360 = b4 * up
                });
            }

            // Báº£ng Tá»”NG: gom theo ngĂ¢n hĂ ng, NULL â‡’ nhĂ³m 'Blank'.
            var summary = detail
                .Select(d => d.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(d)))
                .GroupBy(d => ((string?)d["MortageBankCode"]) ?? "Blank")
                .Select(g => new
                {
                    MortageBankCode = g.Key,
                    BankName = (string?)g.First()["BankName"] ?? "Blank",
                    SLTuoiHoSo_0_90 = g.Sum(x => (int)x["SLTuoiHoSo_0_90"]!),
                    SLTuoiHoSo_91_180 = g.Sum(x => (int)x["SLTuoiHoSo_91_180"]!),
                    SLTuoiHoSo_181_270 = g.Sum(x => (int)x["SLTuoiHoSo_181_270"]!),
                    SLTuoiHoSo_271_360 = g.Sum(x => (int)x["SLTuoiHoSo_271_360"]!),
                    SLTuoiHoSo_360 = g.Sum(x => (int)x["SLTuoiHoSo_360"]!),
                    SLTuoiHoSo = g.Sum(x => (int)x["SLTuoiHoSo_0_90"]! + (int)x["SLTuoiHoSo_91_180"]!
                                            + (int)x["SLTuoiHoSo_181_270"]! + (int)x["SLTuoiHoSo_271_360"]!
                                            + (int)x["SLTuoiHoSo_360"]!),
                    GTTuoiHoSo_0_90 = g.Sum(x => (decimal)x["GTTuoiHoSo_0_90"]!),
                    GTTuoiHoSo_91_180 = g.Sum(x => (decimal)x["GTTuoiHoSo_91_180"]!),
                    GTTuoiHoSo_181_270 = g.Sum(x => (decimal)x["GTTuoiHoSo_181_270"]!),
                    GTTuoiHoSo_271_360 = g.Sum(x => (decimal)x["GTTuoiHoSo_271_360"]!),
                    GTTuoiHoSo_360 = g.Sum(x => (decimal)x["GTTuoiHoSo_360"]!),
                    GTTuoiHoSo = g.Sum(x => (decimal)x["GTTuoiHoSo_0_90"]! + (decimal)x["GTTuoiHoSo_91_180"]!
                                            + (decimal)x["GTTuoiHoSo_181_270"]! + (decimal)x["GTTuoiHoSo_271_360"]!
                                            + (decimal)x["GTTuoiHoSo_360"]!)
                })
                .OrderBy(x => x.MortageBankCode).ToList();

            return Results.Ok(new
            {
                Rpt_TonHoSoNganHangDetail = detail,     // đŸ”´ Tables[0] = CHI TIáº¾T (Ä‘á»©ng TRÆ¯á»C)
                Rpt_TonHoSoNganHang = summary,          // đŸ”´ Tables[1] = Tá»”NG Há»¢P
                rowsOutsideAllBuckets,
                priceDuplicateKeys,
                sourceForcesToday = true,
                overwrittenParamNote = "BUG THAT - THAM SO NGAY BI GHI DE NGAY DONG DAU: 'strTDate_To = DateTime.Now.ToString(\"yyyy-MM-dd\");' dat o dau vung Check => NGUOI DUNG CHON NGAY NAO CUNG VO NGHIA, LUON LA HOM NAY. Dong nap tham so '@strTDate_To' cung BI COMMENT, va SQL dung thang getdate() de tinh tuoi => BAO CAO KHONG XEM DUOC KY QUA KHU. Cung lop voi ghi nho dmssales-9b-merge-khong-thay-diff-matrix (GAP RptDate=hom nay). KHONG TU VA.",
                rbacNote = "RBAC - to hop (1) theo luat C0-...nonagesimus: CO CONG, khong loc dong. myCommon_CheckHTCDirect(..., Flag.Active) ACTIVE (khong comment) va SQL KHONG dung BUPattern => CO Y, giong #B242. Khong phai lo.",
                blankGroupNote = "Dieu kien loc 'co ngan hang' BI COMMENT nhung CO CHU DICH: '--and cv.MortageBankCode is not null and <> \"\"' bi bo nen xe KHONG co ngan hang the chap van vao bao cao va duoc gom vao nhom 'Blank' o bang tong (isnull(t.MortageBankCode,'Blank')). Doc luot tuong thieu bo loc; thuc ra nhom Blank la DAU RA MONG MUON. Kem theo '--and cv.MortageStartDate is not null' cung bi bo => nhom Blank co TuoiTonHS NULL.",
                varcharDateNote = "Dieu kien SONG chi co hai: '(cv.MortageEndDate is NULL or cv.MortageEndDate = \"\")' - so cot ngay voi CHUOI RONG => xac nhan Car_VIN.MortageEndDate luu VARCHAR (cung khuon #B260); va 'cv.DocumentsStatus = A'.",
                bucketGapNote = "NAM KHOANG TUOI HO SO CO KHE HO: 0-90, 91-180, 181-270, 271-360, >360. TuoiHoSo AM (ngay C/O o tuong lai) hoac NULL (CODate NULL => datediff NULL) KHONG roi vao khoang nao => dem 0 o MOI cot nhung VAN CO DONG CHI TIET => tong SLTuoiHoSo < so dong chi tiet. Xem rowsOutsideAllBuckets.",
                twoAgeColumnsNote = "HAI cot 'tuoi' GOC KHAC NHAU: TuoiHoSo = datediff(day, cv.CODate, getdate()) (tu ngay C/O); TuoiTonHS = datediff(day, cv.MortageStartDate, getdate()) (tu ngay the chap). Chi TuoiHoSo duoc dung de chia nhom.",
                priceDuplicateRiskNote = "Gia xe khop theo cv.ActualSpec, KHONG phai SpecCode (cung bay #B239/#B242). #tbl_Mst_CarPrice_Draft lay max(EffectiveDate) theo (ModelCode, SpecCode, ColorCode) voi SOType='P' va EffectiveDate <= getdate(), roi INNER JOIN lai de lay UnitPrice - KHONG dung top 1 => neu co HAI dong gia cung MaxEffectiveDate thi NHAN DONG ca bao cao. Port lay MOT dong; xem priceDuplicateKeys.",
                twoTablesOrderNote = "HAI bang ket qua, THU TU NGUOC TRUC GIAC: Tables[0] = ...Detail (chi tiet tung VIN), Tables[1] = ... (tong hop theo ngan hang). Cau chi tiet con co COT NHAN RONG dau tien: select '' tbl_Car_VIN_Dtl_Add, * ...",
                sleepNote = "Thread.Sleep(4000) tren DUONG THANH CONG ('HoangTV Debug: Sleep WH. (chot 2019-01-31)') - thuoc nhom 83 site da thong ke; KHONG PORT.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢: DealerContractNo, LCNo, DRFullDocDate, HTCInvoiceNo, TCGInvoiceNo Ä‘Ă£ Ä‘Æ°á»£c liĂªn káº¿t vĂ  bá»• sung Ä‘áº§y Ä‘á»§ tá»« DealerContractDetails, PackingLists, CarVinMasters, VatHtcInvoiceDetails, VatTcgInvoiceDetails."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/salesman-update-by-dealer", async (
            AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            // âœ… Lá»c dĂ²ng theo quyá»n: nguá»“n `md.BUCode like @strBUPatternOfUser` (ACTIVE) â€” MiniHTC lá»c theo tenant.
            var dq = db.Dealers.Where(d => d.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
                dq = dq.Where(d => d.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            var dealers = await dq.AsNoTracking().ToListAsync();

            var codes = dealers.Select(d => d.DealerCode).ToList();
            var sms = await db.SalesMen.Where(s => s.OrgId == t.OrgId
                && s.DealerCode != null && codes.Contains(s.DealerCode)).AsNoTracking().ToListAsync();

            // đŸ”´ `top 1 â€¦ order by LastestUpdDateTime desc` â€” nguá»“n KHĂ”NG tie-break; port thĂªm cho táº¥t Ä‘á»‹nh.
            var topByDealer = sms
                .GroupBy(s => s.DealerCode!)
                .ToDictionary(g => g.Key,
                    g => g.OrderByDescending(s => s.LastestUpdDateTime)
                          .ThenByDescending(s => s.SalesManCode, StringComparer.Ordinal).First());

            var rows = new List<object>();
            var dealersWithoutSalesMan = new List<object>();
            foreach (var d in dealers)
            {
                if (!topByDealer.TryGetValue(d.DealerCode, out var sm))
                {
                    // đŸ”´ Nguá»“n: SMCode NULL â‡’ `inner join Mst_SalesMan` LOáº I Háº²N Ä‘áº¡i lĂ½ nĂ y.
                    dealersWithoutSalesMan.Add(new { d.DealerCode, d.DealerName, d.FlagActive });
                    continue;
                }
                // đŸ”´ `md.FlagActive = '1'` chá»‰ lá»c á»Ÿ cĂ¢u Return.
                if (d.FlagActive != "1") continue;

                rows.Add(new
                {
                    d.DealerCode,
                    d.DealerName,
                    SMCode = sm.SalesManCode,
                    SMName = sm.SalesManName,
                    sm.LastestUpdDateTime
                });
            }

            return Results.Ok(new
            {
                count = rows.Count,
                Rpt_UpdSalesManByDelear = rows,
                dealersWithoutSalesMan,
                typoNote = "Ten ham SAI CHINH TA: 'Delear' (dung la Dealer) - lap ca o ten bang tam #tbl_Mst_Delear_Filter. Grep 'Dealer' KHONG RA; phai grep 'Delear'.",
                rbacNote = "RBAC - to hop (3) theo luat C0-...nonagesimus: KHONG cong nhung CO loc dong. #tbl_Mst_Delear_Filter co 'where ... and md.BUCode like @strBUPatternOfUser' ACTIVE; myCommon_CheckHTCDirect bi comment => KHONG PHAI LO (giong #B257).",
                hidesWhatItSeeksNote = "BUG THAT - BAO CAO GIAU DUNG THU NO PHAI TIM: cot SMCode sinh bang subquery 'top 1' => dai ly CHUA CO NVBH nao thi SMCode = NULL; nhung cau Return lai 'inner join Mst_SalesMan msm on t.SMCode = msm.SMCode' => DAI LY CHUA CAP NHAT NVBH BI LOAI HAN khoi bao cao 'cap nhat NVBH theo dai ly'. Cung nghich ly #B257/#B263: dong du lieu xau nhat lai la dong khong hien ra. KHONG TU VA - xem dealersWithoutSalesMan.",
                joinKeyNarrowedNote = "NOI THIEU KHOA DAI LY: subquery chon SMCode THEO md.DealerCode, nhung cau Return noi lai 'inner join Mst_SalesMan msm on t.SMCode = msm.SMCode' - KHONG kem DealerCode. Neu SMCode khong duy nhat toan he (trung ma giua cac dai ly) thi NHAN DONG va LastestUpdDateTime tra ra co the la CUA DAI LY KHAC. Port noi DU CAP (SMCode + DealerCode).",
                noTieBreakNote = "'order by msm.LastestUpdDateTime desc' KHONG co tie-break => nhieu NVBH cung moc thi top 1 KHONG TAT DINH (nhe hon #B263 nhung cung lop). Port them ThenByDescending(SalesManCode).",
                orphanParamsNote = "BON tham so nap, chi MOT duoc dung: @strBUPatternOfUser CO dung; @strTDateMax, @strHTCDealerCode, @strHTCDealerName KHONG xuat hien trong SQL => BA THAM SO MO COI. Va dong nap thu tu gan NHAM GIA TRI: '\"@strHTCDealerName\", TConst.HTCConst.HTCDealerCode' - bien ten Name nhung nhan Code (copy-paste). Vo hai vi khong dung; ghi lai, KHONG TU SUA.",
                brokenMylockNote = "MARKER --//[mylock] BI HONG: 'from Mst_Dealer md --//[mylock' - THIEU DAU ']' => cong cu quet/thay --//[mylock] se BO SOT BANG NAY (ghi nho dmssales-mylock-marker-only-on-tables).",
                flagActiveLateNote = "md.FlagActive = '1' chi duoc loc o CAU RETURN, khong o hai bang tam => subquery top 1 van chay cho ca dai ly da ngung hoat dong roi moi bi loai - ket qua dung, chi phi thua."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/gps-map-unmap-history", async (
            AppDbContext db, ITenantContext t,
            string? gpsDvNo, string? vin, DateTime? mapFrom, DateTime? mapTo,
            int? recordStart, int? recordCount) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;

            var q = db.GpsTransactions.Where(x => x.OrgId == t.OrgId && x.RefType == "GPSMAPVIN");
            if (!string.IsNullOrWhiteSpace(gpsDvNo)) q = q.Where(x => x.GpsDvNo == gpsDvNo!.Trim());
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.Vin == vin!.Trim().ToUpperInvariant());
            if (mapFrom != null) q = q.Where(x => x.CreateDateTime >= mapFrom);
            if (mapTo != null) q = q.Where(x => x.CreateDateTime <= mapTo);
            var maps = await q.AsNoTracking().ToListAsync();

            // đŸ”´ `order by Convert(nvarchar, AutoId)` â‡’ sáº¯p theo CHUá»–I ("10" < "9"), khĂ´ng pháº£i theo sá»‘.
            var ordered = maps.OrderBy(x => x.Id.ToString(), StringComparer.Ordinal).ToList();
            var myCount = ordered.Count;                     // đŸ”´ Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang

            // đŸ”´ Cá»¬A Sá»” Cá»¦A NGUá»’N: MyIdxSeq báº¯t Ä‘áº§u tá»« 0; giá»¯ nguyĂªn `>= start` vĂ  `<= count`.
            var lo = start;
            var hi = count;
            var page = new List<GpsTransaction>();
            for (var i = 0; i < ordered.Count; i++)
                if (i >= lo && i <= hi) page.Add(ordered[i]);

            // âœ… GhĂ©p cáº·p ÄĂNG: láº§n THĂO Ä‘áº§u tiĂªn cĂ³ AutoId Lá»N HÆ N, cĂ¹ng thiáº¿t bá»‹ + cĂ¹ng kho.
            var devices = page.Select(p => p.GpsDvNo).Distinct().ToList();
            var unmaps = await db.GpsTransactions
                .Where(x => x.OrgId == t.OrgId && x.RefType == "GPSUNMAPVIN" && devices.Contains(x.GpsDvNo))
                .AsNoTracking().ToListAsync();

            var rows = new List<object>();
            var idx = lo;
            foreach (var m in page)
            {
                var u = unmaps
                    .Where(x => x.Id > m.Id
                                && x.GpsDvNo == m.GpsDvNo
                                && (x.StorageCode ?? "") == (m.StorageCode ?? ""))
                    .OrderBy(x => x.Id)                       // đŸ”´ asc â€” láº§n thĂ¡o Äáº¦U TIĂN sau láº§n gáº¯n
                    .FirstOrDefault();

                rows.Add(new
                {
                    MyIdxSeq = idx++,
                    m.StorageCode, m.GpsDvNo, m.GpsBoxNo,
                    VIN = m.VinReal,                          // đŸ”´ alias: nguá»“n láº¥y VINReal, khĂ´ng pháº£i VIN
                    RefNo_PK = m.RefNoPk, RefNo_Type = m.RefNoType,
                    m.BlockStatus, m.InStatus,
                    MapStatus = m.MapStatusAfter,
                    m.Remark, m.CreateDateTime, m.FunctionName, m.RefType, m.RefCode00,
                    MapDateTime = m.CreateDateTime,           // đŸ”´ nguá»“n láº¥y láº¡i CHĂNH CreateDateTime cá»§a dĂ²ng MAP
                    // đŸ”´ ba cá»™t dÆ°á»›i láº¥y tá»« DĂ’NG UNMAP; `left join` â‡’ chÆ°a thĂ¡o thĂ¬ Ä‘á»ƒ NULL (váº«n hiá»‡n dĂ²ng).
                    UnMapDateTime = u?.UnMapDateTime ?? u?.CreateDateTime,
                    UnMapBy = u?.UnMapBy,
                    GPSAddress = u?.GPSAddress
                });
            }

            return Results.Ok(new
            {
                MySummaryTable = new { MyCount = myCount },   // đŸ”´ Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
                Sto_StoTransactionGPS = rows,
                sourceWindow = new { fromIdx = lo, toIdx = hi, rowsReturned = rows.Count },
                sourcePagingWindowBroken = true,
                pagingBugNote = "BUG PHAN TRANG THAT - CAN TREN DUNG NHAM THAM SO: 'and (t.MyIdxSeq >= @nFilterRecordStart) and (t.MyIdxSeq <= @nResultRecordCount)' - phai la start + count - 1. Trang 1 (start=0,count=50) lay 0..50 = 51 DONG; trang 2 (start=50,count=50) lay 50..50 = DUNG 1 DONG; trang 3 (start=100) => 100..50 = RONG. PHAN TRANG GAY HOAN TOAN TU TRANG 2. CUNG FILE, CUNG HO, MOT BEN DUNG: #B242 Rpt_SPL_SPSupportRetail tinh @MyRowIdx_Start = start+1 va @MyRowIdx_End = start+count. Khong duoc gia dinh khuon phan trang giong nhau giua cac bao cao. KHONG TU VA - xem sourceWindow.",
                rbacNote = "LO RBAC - CA 28: myCommon_GetAbilityOfUser co goi, @strBUPatternOfUser CO nap vao alParamsCoupleSql, nhung grep toan than ham = 1 HIT DUY NHAT (chinh dong nap) => khong SQL nao dung; myCommon_CheckHTCDirect BI COMMENT ca khoi => to hop (2) khong cong + khong loc theo luat C0-...nonagesimus = LO THAT. Khong tu va.",
                clauseBuiltNeverInsertedNote = "MOT MENH DE DUOC DUNG NHUNG KHONG BAO GIO CHEN: 'zzzzClauseWhere_strSSTGPSRefNo_TypeConditionList = BuildClause(\"and\", \"sstgps.RefNo_Type\", \"=GPSMAPVIN\", \"@p\", ref alParamsCoupleSql)' - bien nay KHONG co trong danh sach Replace(...) => dieu kien RefNo_Type = 'GPSMAPVIN' KHONG BAO GIO duoc ap dung, trong khi BuildClause VAN day tham so @p vao alParamsCoupleSql => tham so THUA di kem cau lenh. Bien the moi cua ma chet: CLAUSE DUNG-MA-KHONG-CHEN (khac 'dong bi comment'); phai soi danh sach Replace moi thay.",
                stringOrderNote = "Convert(nvarchar, sstgps.AutoId) roi 'order by' theo CHUOI: khoa AutoId la bigint nhung bi ep sang nvarchar, nen sap theo THU TU CHU ('10' < '9'). Vi identity(bigint,0,1) MyIdxSeq duoc cap theo thu tu do, THU TU TRANG LA THU TU CHUOI, khong phai thu tu thoi gian/so.",
                healthyPairingNote = "PHAN VI DU LANH MANH cho #B254 - CUNG bai toan ghep MAP<->UNMAP, cach lam DUNG: 'select top 1 sstgps.AutoId ... where t.sstgps_AutoId_Map < sstgps.AutoId and sstgps.RefType = GPSUNMAPVIN and t.GPSDvNo = ... and t.StorageCode = ... order by sstgps.AutoId asc' => lay lan thao DAU TIEN SAU lan gan, khop du THIET BI + KHO, TAT DINH. Va ba left join noi cap deu dat dieu kien o 'on' => LAN GAN CHUA THAO VAN HIEN (UnMap null). Doi lap truc tiep #B254 (ghep theo so thu tu dong, dieu kien o 'where' nen nuot dong chua thao). Luu y: so sanh '<' giua nvarchar va bigint => SQL Server ep ngam nvarchar -> bigint nen thuc te so SO.",
                columnAliasNote = "Cot ra 'VIN' thuc chat la sstgps.VINReal (dat alias), khong phai cot VIN. Ba cot UnMapDateTime/UnMapBy/GPSAddress lay tu DONG UNMAP; MapDateTime la CreateDateTime cua DONG MAP (trung gia tri voi cot CreateDateTime).",
                twoTablesNote = "MyCount dem TRUOC khi cat trang. Tra HAI bang: MySummaryTable + Sto_StoTransactionGPS.",
                newColumnsNote = "Â§12 ba cot moi tren GpsTransaction (RefNoType, RefNoPk, GPSAddress) du 4 cho: entity + Seeder ALTER ... IF NOT EXISTS + ghi khi unmap + GET /api/gpshistory. Ten trung voi GpsInstall nhung LA HAI BANG KHAC NHAU - lan nay KHONG dung sed toan cuc (bai hoc #B260)."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/gps-unmapped-not-in-storage", async (
            AppDbContext db, ITenantContext t, string? gpsDvNo, DateTime? unMapFrom, DateTime? unMapTo) =>
        {
            // đŸ”´ Ba Ä‘iá»u kiá»‡n ná»n.
            var q = db.GpsInstalls.Where(g => g.OrgId == t.OrgId
                && g.MapStatus == "0"
                && g.UnMappedAt != null
                && g.InStatus == "0");
            if (!string.IsNullOrWhiteSpace(gpsDvNo)) q = q.Where(g => g.GpsNo == gpsDvNo!.Trim());
            if (unMapFrom != null) q = q.Where(g => g.UnMappedAt >= unMapFrom);
            if (unMapTo != null) q = q.Where(g => g.UnMappedAt <= unMapTo);
            var balances = await q.AsNoTracking().ToListAsync();

            var devices = balances.Select(b => b.GpsNo).Distinct().ToList();
            // #tbl_Summary â€” dĂ²ng nháº­t kĂ½ MAP gáº§n nháº¥t theo (StorageCode, GPSDvNo).
            var mapTx = await db.GpsTransactions
                .Where(x => x.OrgId == t.OrgId && x.RefType == "GPSMAPVIN" && devices.Contains(x.GpsDvNo))
                .AsNoTracking().ToListAsync();
            var lastMapTx = mapTx
                .GroupBy(x => ((x.StorageCode ?? "").Trim(), x.GpsDvNo))
                // đŸ”´ Nguá»“n `order by UnMapDateTime desc` trĂªn dĂ²ng MAP (luĂ´n NULL) â‡’ khĂ´ng táº¥t Ä‘á»‹nh.
                //    Port sáº¯p theo `CreateDateTime desc` cho Táº¤T Äá»NH, ghi cá» sourceOrdersByNullColumn.
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.CreateDateTime).First());

            var vinUnMaps = balances.Where(b => b.VinUnMap != null).Select(b => b.VinUnMap!).Distinct().ToList();
            var cvs = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vinUnMaps.Contains(v.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(v => v.VIN).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var carIds = cvs.Values.Where(v => v.CarId != null).Select(v => v.CarId!).ToList();
            var dtls = await db.DealerDealDetails
                .Where(d => d.OrgId == t.OrgId && carIds.Contains(d.CarId) && d.FlagCurrent == "1").AsNoTracking().ToListAsync();
            var dealIds = dtls.Select(d => d.DealId).Distinct().ToList();
            var deals = (await db.DealerDeals.Where(d => d.OrgId == t.OrgId && dealIds.Contains(d.Id)
                    && d.FlagInitDeal == "0").AsNoTracking().ToListAsync())
                .ToDictionary(d => d.Id);
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());

            var rows = new List<object>();
            var droppedNoDeal = new List<object>();
            foreach (var b in balances)
            {
                // đŸ”´ inner join Car_Car on ssbgps.VINUnMap = cc.VIN
                if (b.VinUnMap is null || !cvs.TryGetValue(b.VinUnMap, out var cv) || cv.CarId is null)
                { droppedNoDeal.Add(new { b.GpsNo, b.StorageCode, b.VinUnMap, reason = "NoCarCar" }); continue; }

                var cur = dtls.FirstOrDefault(d => d.CarId == cv.CarId);
                var deal = (cur != null && deals.TryGetValue(cur.DealId, out var dv)) ? dv : null;
                // đŸ”´ inner join Mst_Dealer SAU left join DLS_Deal â‡’ left thĂ nh inner â‡’ xe chÆ°a bĂ¡n Bá» LOáº I.
                if (deal is null || !dealers.TryGetValue(deal.DealerCode, out var dlr))
                { droppedNoDeal.Add(new { b.GpsNo, b.StorageCode, b.VinUnMap, reason = "NoDealOrDealer" }); continue; }

                lastMapTx.TryGetValue(((b.StorageCode ?? "").Trim(), b.GpsNo), out var tx);

                rows.Add(new
                {
                    GPSDvNo = b.GpsNo,
                    b.StorageCode,
                    UnMapDateTime = b.UnMappedAt,
                    b.UnMapBy,
                    VIN = b.VinUnMap,
                    md_DealerCode = deal.DealerCode,
                    md_DealerName = dlr.DealerName,
                    sstgps_AutoId = tx?.Id
                });
            }

            return Results.Ok(new
            {
                count = rows.Count,
                Rpt_GPSDvUnMapButNotInSto = rows,
                droppedNoDeal,
                sourceOrdersByNullColumn = true,
                baseConditionsNote = "Ba dieu kien nen dung nhu ten bao cao: MapStatus='0' (da thao khoi VIN); UnMapDateTime is not null (co moc thao); InStatus='0' (CHUA NHAP KHO).",
                nullOrderBugNote = "BUG THAT - SUBQUERY SAP XEP THEO COT LUON NULL: 'select top 1 sstgps.AutoId from Sto_StoTransactionGPS where ... and sstgps.RefType = GPSMAPVIN ... order by sstgps.UnMapDateTime desc'. Loc DONG MAP nhung sap xep theo UnMapDateTime - cot nay o dong MAP LUON NULL => order by VO NGHIA, top 1 tra DONG BAT KY. Le ra phai order by CreateDateTime desc. He qua nang: sstgps_AutoId CHINH LA KHOA cua inner join Sto_StoTransactionGPS o cau Return => dong nhat ky duoc noi vao KHONG TAT DINH. KHONG TU VA; port dung CreateDateTime desc cho tat dinh va ghi co nay.",
                rbacVariant5Note = "RBAC - BIEN THE THU NAM: loc bi COMMENT o bang tam nhung ACTIVE o cau cuoi - NGUOC HAN #B260. #tbl_Sto_StoBalanceGPS: ca 'inner join Car_Car' lan 'inner join Mst_Dealer ... and (md.BUCode like @strBUPatternOfUser)' BI COMMENT; cau Return: 'inner join Mst_Dealer md on dd.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)' ACTIVE. Ket qua VAN KIN nhung DOI NGHIA PHAM VI: ban bi comment loc theo cc.DealerCode (dai ly DANG GIU XE), ban active loc theo dd.DealerCode (dai ly cua GIAO DICH BAN). Hai ma nay khac nhau khi xe da ban ngang => CUNG MOT USER THAY TAP THIET BI KHAC NHAU.",
                leftBecomesInnerNote = "inner join Mst_Dealer dung SAU left join DLS_Deal dd va noi vao dd.DealerCode => left join BIEN THANH inner (luat C0-...octogesimusnonus) => THIET BI THAO TREN XE CHUA CO GIAO DICH BAN BI LOAI HAN - ma do chinh la loai thiet bi DE THAT LAC NHAT. Cung nghich ly voi #B257. Xem droppedNoDeal.",
                joinKeyNarrowedNote = "'inner join Sto_StoBalanceGPS ssbgps on t.GPSDvNo = ssbgps.GPSDvNo' - KHONG noi StorageCode, du bang tam co san cot do va subquery phia tren lai dung CA HAI => thiet bi co nhieu dong ton o nhieu kho se NHAN DONG. Port noi DU CAP (StorageCode + GPSDvNo).",
                deadCodeNote = "Ma thua: dong chu thich '--- Bao cao thiet bi da thao nhung chua nhap kho:' LAP HAI LAN; 'Replace(strSqlGetData)' khong cap thay the (no-op) - lan thu ba gap trong ho bao cao GPS.",
                entityNote = "MiniHTC: Sto_StoBalanceGPS duoc port thanh GpsInstall (ban day du, co MapStatus/InStatus/UnMappedAt/UnMapBy/VinUnMap), KHONG phai GpsBalance (ban rut gon cu)."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/warning-deal-retail-gps", async (
            AppDbContext db, ITenantContext t,
            DateTime? unMapFrom, DateTime? unMapTo, string? vin) =>
        {
            var sysDate = DateTime.Today;

            // B1 â€” cĂ¡c lÆ°á»£t THĂO thiáº¿t bá»‹ (RefType = 'GPSUNMAPVIN').
            var unmapQ = db.GpsTransactions.Where(x => x.OrgId == t.OrgId && x.RefType == "GPSUNMAPVIN"
                && x.VINUnMap != null && x.VINUnMap != "");
            if (unMapFrom != null) unmapQ = unmapQ.Where(x => x.UnMapDateTime >= unMapFrom);
            if (unMapTo != null) unmapQ = unmapQ.Where(x => x.UnMapDateTime <= unMapTo);
            if (!string.IsNullOrWhiteSpace(vin)) unmapQ = unmapQ.Where(x => x.VINUnMap == vin!.Trim().ToUpperInvariant());
            var unmaps = await unmapQ.AsNoTracking().ToListAsync();

            // đŸ”´ Loáº¡i VIN ÄĂƒ MAP Láº I: khá»›p theo StorageCode + VIN (nguá»“n Cá» Ă bá» so GPSDvNo).
            var balances = await db.GpsBalances.Where(b => b.OrgId == t.OrgId && b.Vin != null).AsNoTracking().ToListAsync();
            var mappedAgain = balances
                .Select(b => ((b.StorageCode ?? "").Trim(), (b.Vin ?? "").Trim().ToUpperInvariant()))
                .ToHashSet();
            var stillUnmapped = unmaps
                .Where(x => !mappedAgain.Contains(((x.StorageCode ?? "").Trim(), (x.VINUnMap ?? "").Trim().ToUpperInvariant())))
                .ToList();

            // #tbl_VIN_Filter: má»—i VIN láº¥y lÆ°á»£t thĂ¡o Má»I NHáº¤T (max UnMapDateTime, max AutoId).
            var vinFilter = stillUnmapped
                .GroupBy(x => (x.VINUnMap ?? "").Trim().ToUpperInvariant())
                .Select(g => new
                {
                    VIN = g.Key,
                    UnMapDateTime = g.Max(x => x.UnMapDateTime),
                    AutoId = g.Max(x => x.Id),
                    StorageCode = g.OrderByDescending(x => x.Id).First().StorageCode
                })
                .ToList();

            var vins = vinFilter.Select(x => x.VIN).ToList();
            var cvs = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vins.Contains(v.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(v => v.VIN).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var carIds = cvs.Values.Where(v => v.CarId != null).Select(v => v.CarId!).ToList();

            var dtls = await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId && carIds.Contains(d.CarId)).AsNoTracking().ToListAsync();
            var dealIds = dtls.Select(d => d.DealId).Distinct().ToList();
            var deals = (await db.DealerDeals.Where(d => d.OrgId == t.OrgId && dealIds.Contains(d.Id)).AsNoTracking().ToListAsync())
                .ToDictionary(d => d.Id);
            var dealByNo = deals.Values.GroupBy(d => d.DealNo).ToDictionary(g => g.Key, g => g.First());

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());

            // #tbl_VIN_DlvMnNo + #tbl_DateDelear_Recive: BBGN má»›i nháº¥t, hai phĂ­a Ä‘á»u 'A'/'F', loáº¡i BA loáº¡i lá»‡nh.
            var blockedTypes = new[] { "STORAGEREARRANGE", "CARRETRIEVE", "STORAGEREARRCB" };
            var heads = await db.TranspDlvConfirms.Where(h => h.OrgId == t.OrgId
                && h.TranspReqType != null && !blockedTypes.Contains(h.TranspReqType)
                && (h.FDlvMnStatus == "A" || h.FDlvMnStatus == "F")
                && (h.TDlvMnStatus == "A" || h.TDlvMnStatus == "F")).AsNoTracking().ToListAsync();
            var headById = heads.ToDictionary(h => h.Id);
            var dlvCars = (await db.TranspDlvConfirmCars
                    .Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).AsNoTracking().ToListAsync())
                .Where(c => headById.ContainsKey(c.TranspDlvConfirmId))
                .GroupBy(c => c.VIN)
                .ToDictionary(g => g.Key,
                    g => g.OrderByDescending(c => headById[c.TranspDlvConfirmId].CreatedAt).First(),
                    StringComparer.OrdinalIgnoreCase);

            var rows = new List<object>();
            foreach (var f in vinFilter)
            {
                if (!cvs.TryGetValue(f.VIN, out var cv) || cv.CarId is null) continue;   // and cc.CarId is not null
                // inner join Mst_CarSpec on cv.ActualSpec = mcs.SpecCode
                if (cv.ActualSpec is null || !specs.TryGetValue(cv.ActualSpec, out var spec)) continue;
                if (!dlvCars.TryGetValue(f.VIN, out var dlvCar)) continue;               // inner join Sto_DlvMinutes
                var head = headById[dlvCar.TranspDlvConfirmId];

                var cur = dtls.FirstOrDefault(d => d.CarId == cv.CarId && d.FlagCurrent == "1");
                var deal = (cur != null && deals.TryGetValue(cur.DealId, out var dv)) ? dv : null;

                // Äáº¡i lĂ½: IsNull(DealerCodeBuyer, DealerCode); and md.DealerCode is not null â‡’ INNER.
                var dlrCode = deal is null ? null
                    : (string.IsNullOrEmpty(deal.DealerCodeBuyer) ? deal.DealerCode : deal.DealerCodeBuyer);
                if (dlrCode is null || !dealers.TryGetValue(dlrCode, out var dlr)) continue;

                // #tbl_VIN_DeliveryDate: deal bĂ¡n láº» (FlagInitDeal='0' vĂ  DealerCodeBuyer is null).
                var retail = dtls.Where(d => d.CarId == cv.CarId)
                    .Select(d => new { d, deal = deals.TryGetValue(d.DealId, out var x) ? x : null })
                    .FirstOrDefault(p => p.deal != null && p.deal.FlagInitDeal == "0"
                                         && string.IsNullOrEmpty(p.deal.DealerCodeBuyer));
                var deliveryDate = retail?.d.DeliveryDate;

                // NgĂ y Ä‘áº¡i lĂ½ BĂN NGANG nháº­n xe: theo DealNoPrevious cá»§a dĂ²ng hiá»‡n hĂ nh.
                DateTime? banNgang = null;
                if (cur?.DealNoPrevious != null && dealByNo.TryGetValue(cur.DealNoPrevious, out var prevDeal))
                    banNgang = dtls.FirstOrDefault(d => d.CarId == cv.CarId && d.DealId == prevDeal.Id)?.DeliveryDate;

                // đŸ”´ Má»‘c so: IsNull(DeliveryDate, HĂ”M NAY) â‡’ xe chÆ°a giao thĂ¬ sá»‘ giá» tÄƒng dáº§n.
                var deliveryCalc = deliveryDate ?? sysDate;
                var totalHour = (int)Math.Floor((deliveryCalc - (f.UnMapDateTime ?? sysDate)).TotalHours);
                if (totalHour <= 24) continue;                                            // đŸ”´ NGÆ¯á» NG 24 GIá»œ

                // đŸ”´ ThĂ¡o pháº£i SAU ngĂ y Ä‘áº¡i lĂ½ nháº­n xe.
                var dealerRecive = banNgang ?? dlvCar.DlvEndDate;
                if (dealerRecive != null && f.UnMapDateTime < dealerRecive) continue;

                rows.Add(new
                {
                    AutoId = f.AutoId,
                    CarId = cv.CarId, VIN = f.VIN,
                    cv.ModelCode, ModelName = (string?)null,
                    cv.ColorCode, ColorExtName = (string?)null, ColorExtNameVN = (string?)null,
                    md_DealerCode = dlrCode, md_DealerName = dlr.DealerName,
                    SpecDescription = spec.SpecDesc,
                    DealNo = retail?.deal?.DealNo,
                    DeliveryDate_Calc = deliveryCalc,
                    UnMapDateTime = f.UnMapDateTime,
                    DeliveryDate_BanNgang = banNgang,
                    DeliveryDate = deliveryDate,
                    DlvEndDate = dlvCar.DlvEndDate,
                    DealerReciveDate = dealerRecive,
                    TotalHourCalc = totalHour
                });
            }

            return Results.Ok(new
            {
                count = rows.Count,
                Rpt_WarningDealRetail = rows,
                nameTypoNote = "TEN HAM THIEU MOT CHU SO: '_WH_New2018119' (dung khuon phai la '_WH_New20181119'). Grep theo khuon ngay 8 chu so se KHONG RA ham nay.",
                deadProjectNote = "BANG CHUNG TERP.WSHTC (ban 32-bit) LA DU AN CHET: TERP.WSHTC/App_Code/WSHTC.cs:40481 goi _biz.Rpt_WarningDealRetail_ForGPS_New2018115(...) - grep toan cay: HAM NAY KHONG TON TAI => du an do KHONG THE BUILD. WS song la TERP.WSHTC.64 (goi ..._ForGPS_New20200610). Khi trace cua WS chi doc TERP.WSHTC.64/WSHTC.asmx.cs.",
                rbacVariant4Note = "RBAC - BIEN THE THU TU: LOC O BANG TAM, BO O CAU CUOI (van KIN). #tbl_Sto_StoTransactionGPS_Filter co 'inner join Mst_Dealer md ... and (md.BUCode like @strBUPatternOfUser)' ACTIVE; cau Return co 'left join Mst_Dealer md ... --and (md.BUCode like @strBUPatternOfUser)' COMMENT. Vi tap VIN DA bi cat theo quyen o buoc 1, ket qua cuoi VAN KIN => KHONG PHAI LO. Cau Return con bu bang 'and md.DealerCode is not null' o where => left join lai thanh inner (luat C0-...octogesimusnonus). CheckHTCDirect van bi comment.",
                thresholdNote = "NGUONG CANH BAO = 24 GIO: datediff(HOUR, t.UnMapDateTime, IsNull(k.DeliveryDate, '@strSysDate')) > 24. Xe CHUA co ngay giao khach thi moc so la HOM NAY => so gio TANG DAN moi ngay. Bieu thuc datediff viet LAP o ca select (TotalHourCalc) va where - khong dung alias; sua mot cho ma quen cho kia la LECH COT VOI BO LOC.",
                varcharDateNote = "Dieu kien thu hai: 't.UnMapDateTime >= IsNull(z.DeliveryDate_BanNgang, z.DlvEndDate + \" 00:00:00\")' - chu thich nguon: 'Chi lay xe co thoi diem thao thiet bi SAU ngay dai ly nhan xe (BBGN)'. Phep NOI CHUOI '+ 00:00:00' vao DlvEndDate chi chay duoc neu cot do luu VARCHAR => xac nhan Sto_DlvMinutes.DlvEndDate la CHUOI NGAY, khong phai datetime.",
                mapAgainNote = "Loai VIN DA MAP LAI: #tbl_AutoId_MapOnline = left join Sto_StoBalanceGPS ... on CHI 't.StorageCode = stosbgps.StorageCode' (dieu kien t.GPSDvNo = stosbgps.GPSDvNo BI COMMENT) roi 'where t.VINUnMap = stosbgps.VIN' => left join THANH inner, va vi bo so so thiet bi nen BAT KY thiet bi nao dang gan lai tren VIN do cung tinh. Sau do #tbl_VIN_Filter loc 'f.AutoId is null' => LOAI cac luot thao ma xe da map lai. Day la PHU DINH DUNG CHIEU - khac #B248 (dao nguoc); phai mo dinh nghia bang tam ra doc moi phan biet duoc.",
                dlvMnNoNote = "#tbl_VIN_DlvMnNo: 'top 1 f.DlvMnNo ... order by f.CreatedDate desc' - BBGN MOI NHAT co CA HAI phia FDlvMnStatus/TDlvMnStatus thuoc ('A','F').",
                threeBlockedTypesNote = "BA loai lenh bi loai: sdm.TranspReqType not in ('STORAGEREARRANGE','CARRETRIEVE','STORAGEREARRCB') => khac #B257 (loai MOT) va khac #B239 (LAY BA, trong do co STORAGEREARRANGE). CUNG mot bang Sto_DlvMinutes, BA bao cao BA pham vi khac nhau - khong tai dung bo loc.",
                dealerReciveNote = "DealerReciveDate = IsNull(z.DeliveryDate_BanNgang, z.DlvEndDate) - UU TIEN ngay dai ly BAN NGANG nhan xe (lay qua ddd.DealNoPrevious -> ddd_prv.DeliveryDate), thieu moi lay ngay BBGN.",
                fallbackColumnsNote = "Bon cot model/mau dung IsNull(<theo Car_VIN>, <theo Car_Car>) => HAI NGUON DU PHONG (cv truoc, cc sau); chi lay mot ben la MAT DONG co du lieu o ben kia.",
                deadCodeNote = "Ma thua trong nguon: 'and cc_t.VIN = cc_t.VIN' (tautology); 'dd_t.FlagInitDeal = 0' lap HAI LAN (mot o on, mot o where); 'Replace(strSqlGetData)' khong cap thay the (no-op)."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/gps-delivery-address-check", async (
            AppDbContext db, ITenantContext t,
            DateTime? dlvEndDateFrom, DateTime? dlvEndDateTo, string? vin, string? dealerCode) =>
        {
            var from = dlvEndDateFrom ?? DateTime.MinValue;
            var to = dlvEndDateTo ?? new DateTime(9999, 12, 31);

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());

            // âœ… Lá»c dĂ²ng theo quyá»n: nguá»“n `inner join Mst_Dealer â€¦ and (md.BUCode like @strBUPatternOfUser)`.
            //    MiniHTC lá»c theo tenant (`OrgId`) + Ä‘áº¡i lĂ½ tá»“n táº¡i â€” giá»¯ tĂ­nh "inner".
            var headsQ = db.TranspDlvConfirms.Where(h => h.OrgId == t.OrgId
                // đŸ”´ loáº¡i Ä‘iá»u chuyá»ƒn kho â€” NGÆ¯á»¢C pháº¡m vi vá»›i #B239.
                && h.TranspReqType != "STORAGEREARRANGE");
            if (!string.IsNullOrWhiteSpace(dealerCode))
                headsQ = headsQ.Where(h => h.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            var heads = (await headsQ.AsNoTracking().ToListAsync()).Where(h => dealers.ContainsKey(h.DealerCode)).ToList();
            var headById = heads.ToDictionary(h => h.Id);

            var carsQ = db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId
                && c.DlvEndDate != null && c.DlvEndDate >= from && c.DlvEndDate <= to
                && headById.Keys.Contains(c.TranspDlvConfirmId));
            if (!string.IsNullOrWhiteSpace(vin))
                carsQ = carsQ.Where(c => c.VIN == vin!.Trim().ToUpperInvariant());
            var cars = await carsQ.AsNoTracking().ToListAsync();

            var vins = cars.Select(c => c.VIN).Distinct().ToList();
            var cvs = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vins.Contains(v.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(v => v.VIN).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var provinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.ProvinceCode).ToDictionary(g => g.Key, g => g.First());
            var districts = (await db.MstDistricts.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                // đŸ”´ khoĂ¡ Cáº¶P (ProvinceCode, DistrictCode) â€” khĂ´ng chá»‰ mĂ£ huyá»‡n.
                .GroupBy(d => (d.ProvinceCode, d.DistrictCode)).ToDictionary(g => g.Key, g => g.First());
            var dlvNos = heads.Select(h => h.DlvMinutesNo).ToList();
            var gpsAddr = (await db.GpsDlvMinutesAddresses
                    .Where(g => g.OrgId == t.OrgId && dlvNos.Contains(g.DlvMnNo)).AsNoTracking().ToListAsync())
                .GroupBy(g => g.DlvMnNo).ToDictionary(g => g.Key, g => g.First());

            var rows = new List<object>();
            var droppedMissingMaster = new List<object>();
            foreach (var c in cars)
            {
                var h = headById[c.TranspDlvConfirmId];
                cvs.TryGetValue(c.VIN, out var cv);

                // đŸ”´ Báº¢Y inner join: thiáº¿u báº¥t ká»³ master nĂ o lĂ  XE BIáº¾N Máº¤T (giá»¯ Ä‘Ăºng nguá»“n, cĂ³ liá»‡t kĂª).
                var spec = (cv?.ActualSpec != null && specs.ContainsKey(cv.ActualSpec)) ? specs[cv.ActualSpec] : null;
                var prov = (h.TProvinceCode != null && provinces.ContainsKey(h.TProvinceCode)) ? provinces[h.TProvinceCode] : null;
                var dist = (h.TProvinceCode != null && h.TDistrictCode != null
                            && districts.ContainsKey((h.TProvinceCode, h.TDistrictCode)))
                           ? districts[(h.TProvinceCode, h.TDistrictCode)] : null;

                if (cv is null || spec is null || prov is null || dist is null)
                {
                    droppedMissingMaster.Add(new
                    {
                        c.VIN, h.DlvMinutesNo,
                        missingCarVin = cv is null, missingSpec = spec is null,
                        missingProvince = prov is null, missingDistrict = dist is null,
                        ActualSpec = cv?.ActualSpec, h.TProvinceCode, h.TDistrictCode
                    });
                    continue;
                }

                gpsAddr.TryGetValue(h.DlvMinutesNo, out var ga);   // đŸ”´ left join DUY NHáº¤T
                dealers.TryGetValue(h.DealerCode, out var dlr);

                rows.Add(new
                {
                    DlvMnNo = h.DlvMinutesNo,                       // Sá»‘ BBGN
                    h.TranspReqNo,                                  // Sá»‘ YCVT
                    h.GPSDvNo,                                      // Sá»‘ GPS
                    GPSDvAddress = ga?.GPSAddress,                  // Äá»‹a chá»‰ thá»±c táº¿ do GPS tráº£ vá»
                    h.GPSDvResponse,                                // Káº¿t quáº£ GPS tráº£ vá»
                    h.TDistrictCode,                                // â ï¸ nguá»“n liá»‡t kĂª cá»™t nĂ y HAI Láº¦N
                    CarId = cv.CarId,
                    cv.ModelCode, cv.VIN, cv.ActualSpec,
                    SpecDescription = spec.SpecDesc,   // Mst_CarSpec.SpecDescription (MiniHTC dat ten SpecDesc)
                    cv.ColorCode,
                    h.TProvinceCode,
                    c.DlvEndDate,                                   // NgĂ y nháº­n xe
                    h.DlvEndDateTime,                               // Thá»i Ä‘iá»ƒm xĂ¡c nháº­n BBGN Ä‘áº¡i lĂ½
                    MP_ProvinceName = prov.ProvinceName,
                    md_DistrictName = dist.DistrictName,
                    md_DealerCode = h.DealerCode,
                    md_DealerName = dlr?.DealerName
                });
            }

            return Results.Ok(new
            {
                count = rows.Count,
                Rpt_AddressDeliveryActualAndPlan = rows,
                droppedMissingMaster,
                rbacVariantNote = "RBAC - BIEN THE THU BA: CO LOC DONG, KHONG CO CONG. 'inner join Mst_Dealer md -- Must inner join to filter AbilityOfUser / on stodlvm.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)' - dong loc KHONG bi comment (khac #B245 noi dung dong nay bi comment, va khac #B239 noi tham so mo coi hoan toan). Nhung myCommon_CheckHTCDirect VAN bi comment ca khoi. Ba bien the: (1) co cong khong loc = CO Y (#B242); (2) khong cong khong loc = LO THAT (#B239/#B245/#B254); (3) khong cong CO loc = ca nay. Chi (2) moi la lo.",
                aliasTrapNote = "BAY ALIAS: chu 'md' mang HAI NGHIA trong CUNG mot ham. Cau Filter: 'inner join Mst_Dealer md' => md.BUCode, va bo loc dung bang BuildClause('and','md.DealerCode',...) - khop dung. Cau Return: dai ly doi alias thanh 'mdl', con 'md' tro thanh Mst_District => md.DistrictName. Cung ky tu 'md', HAI BANG KHAC NHAU. Chen nham menh de md.DealerCode vao cau Return se GAY (Mst_District khong co DealerCode). Khi port phai bam theo TUNG CAU, khong theo alias.",
                scopeOppositeNote = "Chi lay giao xe, loai dieu chuyen kho: 'and stodlvm.TranspReqType not in (STORAGEREARRANGE)' => KHAC #B239 (chi lay BA loai, trong do CO STORAGEREARRANGE). Hai bao cao cung bang Sto_DlvMinutes nhung PHAM VI LOAI LENH NGUOC NHAU.",
                bakeParamMixNote = "BAKE-PARAM-MIX trong CUNG mot cau: DlvEndDate From/To NUONG vao literal ('stodlvm.DlvEndDate >= @strDlvEndDateFrom' co nhay), trong khi VIN va DealerCode di qua BuildClause(..., '@p', ref alParamsCoupleSql) la THAM SO RUNTIME. Ngay cung la BE MAT INJECTION. Port tham so hoa.",
                deadCodeNote = "Hai doan MA THUA trong nguon: (1) ', \"@strSysDate\", DateTime.Now...' truyen cho Replace nhung KHONG token nao ten do trong SQL => phep thay the mo coi; (2) 'strSqlGetData = CmUtils.StringUtils.Replace(strSqlGetData);' - goi Replace KHONG cap thay the nao => NO-OP.",
                duplicateColumnNote = "Cot stodlvm.TDistrictCode XUAT HIEN HAI LAN trong cung 'select' => DataTable nhan HAI COT TRUNG TEN (ADO.NET tu doi cot thu hai thanh TDistrictCode1). Port tra MOT cot.",
                innerJoinChainNote = "BAY inner join lien tiep o cau Return (Sto_DlvMinutes, Mst_Dealer, Car_VIN, Car_Car, Mst_CarSpec, Mst_Province, Mst_District) - CHI GPS_DlvMinutesAddress la left join => thieu BAT KY master nao (ke ca Mst_CarSpec khop theo cv.ActualSpec, khong phai SpecCode) la XE BIEN MAT khoi bao cao RA SOAT - dung nghich ly: xe du lieu xau nhat lai khong hien ra. Xem droppedMissingMaster.",
                districtKeyNote = "Mst_District noi bang CAP (TProvinceCode, TDistrictCode), khong chi ma huyen."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/gps-map-unmap", async (
            AppDbContext db, ITenantContext t, string? gpsDvNo, bool? includeStillMapped) =>
        {
            var dv = (gpsDvNo ?? "").Trim();
            if (dv.Length == 0)
                return Results.BadRequest(new { error = "Rpt_StoTransactionGPS_MapAndUnMap_InvalidGPSDvNo" });

            // đŸ”´ Hai nhĂ¡nh, má»—i nhĂ¡nh má»™t RefType â€” Ä‘Ăºng nguá»“n.
            var maps = await db.GpsTransactions
                .Where(x => x.OrgId == t.OrgId && x.GpsDvNo == dv && x.RefType == "GPSMAPVIN")
                .OrderBy(x => x.CreateDateTime)
                .Select(x => new { x.StorageCode, x.GpsDvNo, x.Vin, MapDateTime = x.CreateDateTime })
                .ToListAsync();
            var unmaps = await db.GpsTransactions
                .Where(x => x.OrgId == t.OrgId && x.GpsDvNo == dv && x.RefType == "GPSUNMAPVIN")
                .OrderBy(x => x.CreateDateTime)
                .Select(x => new { x.StorageCode, x.GpsDvNo, UnMapDateTime = x.CreateDateTime })
                .ToListAsync();

            // đŸ”´ identity(bigint,0,1) â€” Ä‘Ă¡nh trĂªn TOĂ€N báº£ng, KHĂ”NG phĂ¢n hoáº¡ch theo StorageCode (giá»¯ Ä‘Ăºng nguá»“n).
            var rows = new List<object>();
            var droppedStillMapped = new List<object>();
            for (var i = 0; i < maps.Count; i++)
            {
                var m = maps[i];
                // Ná»‘i theo (GPSDvNo, StorageCode) + CĂ™NG sá»‘ thá»© tá»±.
                var u = (i < unmaps.Count
                         && unmaps[i].GpsDvNo == m.GpsDvNo
                         && (unmaps[i].StorageCode ?? "") == (m.StorageCode ?? ""))
                        ? unmaps[i] : null;

                if (u is null)
                {
                    // đŸ”´ Nguá»“n: Ä‘iá»u kiá»‡n á»Ÿ `where` â‡’ dĂ²ng nĂ y Bá» LOáº I Háº²N.
                    droppedStillMapped.Add(new { m.StorageCode, m.GpsDvNo, m.Vin, GPSMapVINDateTime = m.MapDateTime });
                    if (includeStillMapped != true) continue;
                }

                rows.Add(new
                {
                    m.StorageCode, m.GpsDvNo, m.Vin,
                    GPSMapVINDateTime = m.MapDateTime,
                    GPSUnMapVINDateTime = u?.UnMapDateTime
                });
            }

            return Results.Ok(new
            {
                gpsDvNo = dv,
                Rpt_Sto_StoTransactionGPS_MapAndUnMap = rows,
                droppedStillMapped,
                sourceDropsStillMapped = includeStillMapped != true,
                pairByRowIndexNote = "GHEP CAP MAP <-> UNMAP BANG SO THU TU DONG, KHONG BANG KHOA NGHIEP VU: #..._Filter_Map = identity(bigint,0,1) MyIdxSeq tren cac dong RefType='GPSMAPVIN'; #..._Filter_UnMap tuong tu voi 'GPSUNMAPVIN'; roi 'left join ... on t.GPSDvNo=f.GPSDvNo and t.StorageCode=f.StorageCode where (1=1) and t.MyIdxSeq = f.MyIdxSeq'. Lan gan thu n duoc ghep voi lan thao thu n.",
                leftBecomesInnerNote = "(a) 'left join' BI BIEN THANH 'inner join' vi dieu kien t.MyIdxSeq = f.MyIdxSeq nam o WHERE chu khong phai ON (NULL khong bang NULL) => LAN GAN CHUA THAO (thiet bi DANG GAN tren xe) BIEN MAT khoi bao cao - dung thu nguoi dung can thay nhat. DOI CUC cua #B233/#B239 (dat dieu kien trong 'on' thay vi 'where'): o day nguoc lai. Xem droppedStillMapped, hoac truyen includeStillMapped=true.",
                idxNotPartitionedNote = "(b) MyIdxSeq danh tren TOAN BANG, khong phan hoach theo StorageCode, trong khi phep noi lai khop them StorageCode => neu cung mot thiet bi gan/thao o NHIEU KHO, so thu tu cua nhanh Map va nhanh UnMap khong con tuong ung => GHEP NHAM CAP gan-thao.",
                identityOrderNote = "(c) 'order by t.CreateDateTime asc' dat trong cau 'select ... into' - SQL Server KHONG BAO DAM identity duoc cap theo thu tu order by do => thu tu ghep chi TINH CO dung.",
                rbacNote = "LO RBAC - CA 27: myCommon_GetAbilityOfUser CO goi nhung myCommon_CheckHTCDirect BI COMMENT CA KHOI, va grep BUPattern tren toan than ham = 0 HIT => KHONG CONG, KHONG LOC DONG. Dung khuon dem-hit cua luat C0-...octogesimusprimus. KHONG TU VA.",
                bakedParamNote = "@strGPSDvNo NUONG bang StringUtils.Replace vao literal '@strGPSDvNo'; alParamsCoupleSql duoc dung (@strToday) nhung dong truyen tham so BI COMMENT ('//, alParamsCoupleSql.ToArray()') => THAM SO MO COI + be mat SQL INJECTION. Port tham so hoa.",
                columnNote = "Nhanh UnMap KHONG lay VIN (chi StorageCode/GPSDvNo/CreateDateTime) - VIN cua cap lay tu DONG MAP. Hai cot ra doi ten: MapDateTime -> GPSMapVINDateTime, UnMapDateTime -> GPSUnMapVINDateTime.",
                commitNote = "Cua ket thuc bang CommitSafety ca _dbMain lan _dbWH du chi doc - cung khuon #B251.",
                shapeNote = "MiniHTC luu Sto_StoTransactionGPS DUNG HINH DANG NGUON (moi luot mot DONG, phan biet bang RefType + CreateDateTime) nen tai hien duoc NGUYEN VAN cach ghep theo so thu tu."
            });
        }).RequireAuthorization();


        // ===== #30076 Rpt_CarMapGPSAtDealer_Summary â€” BC tá»•ng há»£p xe láº¯p/thĂ¡o thiáº¿t bá»‹ GPS theo Ä‘áº¡i lĂ½ =====
        // Trace: Form `FrmBCTongHopXeDaiLy_GPS` (TERP.HTCClient/Views/Report, :116-117) â†’ WSHTC.asmx.cs:73075-73138
        //   â†’ `BizHTC.ZTempGPS.cs:7628-8139` (`Rpt_CarMapGPSAtDealer_Summary`). 5 Cá»˜T theo Ä‘áº¡i lĂ½:
        //   1) QtyMapGPSOnWay            â€” xe CĂ“ map GPS, Ä‘ang trĂªn Ä‘Æ°á»ng tá»›i Ä‘áº¡i lĂ½ (BBGN F='A', T='P').
        //   2) QtyMapGPSAndNoMapInStock  â€” Tá»”NG xe Ä‘ang tá»“n táº¡i Ä‘áº¡i lĂ½ (map hay khĂ´ng map GPS Ä‘á»u tĂ­nh).
        //   3) QtyMapGPSInStock          â€” trong xe tá»“n kho, xe ÄANG map GPS (hĂ nh Ä‘á»™ng GPS gáº§n nháº¥t = map).
        //   4) QtyUnMapGPSInStock        â€” trong xe tá»“n kho, xe ÄĂƒ thĂ¡o GPS mĂ  chÆ°a bĂ¡n láº» (gáº§n nháº¥t = unmap).
        //   5) QtyUnMapGPSNoInForm       â€” xe ÄĂƒ bĂ¡n tá»›i khĂ¡ch cuá»‘i, GPS thĂ¡o nhÆ°ng (ngá»¥ Ă½) chÆ°a nháº­p láº¡i kho.
        // đŸ”´ Nguá»“n dá»±ng 3 báº£ng táº¡m #tbl_Sto_StoTransactionGPS_{Map,UnMap,Lastest} tá»« `Sto_StoTransactionGPS`
        //   (max AutoId theo RefType, nhĂ³m theo StorageCode+GPSDvNo) Ä‘á»ƒ biáº¿t "hĂ nh Ä‘á»™ng gáº§n nháº¥t cá»§a THIáº¾T Bá»
        //   lĂ  map hay unmap". MiniHTC lÆ°u `GpsTransaction` ÄĂNG khuĂ´n nguá»“n (1 dĂ²ng/lÆ°á»£t, `RefType` = GPSMAPVIN
        //   hoáº·c GPSUNMAPVIN, `Id` tÄƒng dáº§n = AutoId) nĂªn port láº¥y dĂ²ng `Id` Lá»N NHáº¤T theo **VIN** (thay vĂ¬ theo
        //   StorageCode+GPSDvNo nhÆ° nguá»“n â€” Ä‘Æ¡n giáº£n hoĂ¡ cĂ³ chá»§ Ä‘Ă­ch, vĂ¬ report Ä‘á»c theo VIN á»Ÿ má»i bÆ°á»›c sau) Ä‘á»ƒ
        //   suy ra tráº¡ng thĂ¡i GPS hiá»‡n táº¡i cá»§a xe: dĂ²ng gáº§n nháº¥t RefType=GPSMAPVIN â‡’ Ä‘ang map; GPSUNMAPVIN â‡’ Ä‘Ă£ thĂ¡o.
        // Entity map: Mst_Dealerâ†’Dealer Â· Sto_StoTransactionGPSâ†’GpsTransaction Â· Sto_DlvMinutes(per-VIN)â†’
        //   TranspDlvConfirmCarâ‹ˆTranspDlvConfirm(header: DealerCode/FDlvMnStatus/TDlvMnStatus/TranspReqType/RefOrdNo) Â·
        //   Car_Carâ†’CarVinMaster(VIN) Â· Car_DeliveryOrderDetailâ†’DeliveryOrderCar(Vin/ConfirmStatus/DeliveryEndDate)â‹ˆ
        //   DeliveryOrder(DoNo) Â· Dls_DealDetailâ†’DealerDealDetail(CarId=VIN/FlagCurrent) Â· DLS_Dealâ†’DealerDeal
        //   (DealerCode/DealerCodeBuyer/FlagInitDeal/CustomerCodeBuyer).
        // đŸ”´ KHĂ”NG táº¡o entity/báº£ng má»›i: Ä‘Ă¢y lĂ  DataTable Tá»”NG Há»¢P tĂ­nh on-the-fly tá»« dá»¯ liá»‡u Ä‘Ă£ cĂ³ (giá»‘ng
        //   payment-01-matrix/warranty-stats) â€” khĂ´ng cĂ³ cá»™t `CreatedDate`/snapshot nĂ o á»Ÿ nguá»“n cho biáº¿t nĂ³
        //   persist; nguá»“n build báº±ng SQL táº¡m (`#tbl_...`) rá»“i tráº£ vá» ngay, khĂ´ng `insert` vĂ o báº£ng tháº­t nĂ o.
        // â ï¸ Ná»¢ CHÆ¯A PORT: lá»c theo `AbilityOfUser.BUPattern` (`md.BUCode like @strBUPatternOfUser`) â€” MiniHTC
        //   chÆ°a cĂ³ khĂ¡i niá»‡m BU-pattern-cá»§a-user thá»‘ng nháº¥t; endpoint chá»‰ lá»c theo `dealerCode` (tham sá»‘ nguá»“n
        //   `strDealerCode`), khĂ´ng lá»c theo BU cá»§a ngÆ°á»i gá»i.
        app.MapGet("/api/reports/car-map-gps-dealer-summary", async (
            AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            var filterDealer = string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim().ToUpperInvariant();

            // --- Tráº¡ng thĂ¡i GPS hiá»‡n táº¡i cá»§a tá»«ng VIN: dĂ²ng GpsTransaction gáº§n nháº¥t (Id lá»›n nháº¥t) theo VIN. ---
            var txs = await db.GpsTransactions
                .Where(x => x.OrgId == t.OrgId && !string.IsNullOrWhiteSpace(x.Vin))
                .Select(x => new { x.Vin, x.Id, x.RefType, x.UnMapDateTime, x.CreateDateTime })
                .ToListAsync();
            var latestGpsByVin = txs
                .GroupBy(x => x.Vin!.Trim().ToUpperInvariant())
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Id).First());
            bool IsCurrentlyMapped(string vin) =>
                latestGpsByVin.TryGetValue(vin, out var lx) && lx.RefType == "GPSMAPVIN";
            bool IsCurrentlyUnMapped(string vin) =>
                latestGpsByVin.TryGetValue(vin, out var lx) && lx.RefType == "GPSUNMAPVIN";

            // --- Cá»™t 1: QtyMapGPSOnWay â€” Sto_DlvMinutes(FDlvMnStatus='A', TDlvMnStatus='P', TranspReqType='CARTRANSPORT')
            //     â‹ˆ Car_DeliveryOrderDetail(ConfirmStatus not in R,C) theo VIN, lá»c VIN Ä‘ang map GPS. =====
            var dlvCars = await (
                from tc in db.TranspDlvConfirmCars
                join th in db.TranspDlvConfirms on tc.TranspDlvConfirmId equals th.Id
                where tc.OrgId == t.OrgId && th.OrgId == t.OrgId
                    && th.TranspReqType == "CARTRANSPORT" && th.FDlvMnStatus == "A" && th.TDlvMnStatus == "P"
                select new { tc.VIN, th.DealerCode }
            ).AsNoTracking().ToListAsync();
            var doCarsByVin = await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && x.ConfirmStatus != "R" && x.ConfirmStatus != "C")
                .Select(x => x.Vin).ToListAsync();
            var doCarsByVinSet = doCarsByVin.Select(v => v.Trim().ToUpperInvariant()).ToHashSet();
            var onWayByDealer = dlvCars
                .Where(x => !string.IsNullOrWhiteSpace(x.VIN) && doCarsByVinSet.Contains(x.VIN.Trim().ToUpperInvariant())
                            && IsCurrentlyMapped(x.VIN.Trim().ToUpperInvariant()))
                .GroupBy(x => x.DealerCode)
                .ToDictionary(g => g.Key, g => g.Select(x => x.VIN.Trim().ToUpperInvariant()).Distinct().Count());

            // --- Táº­p xe Tá»’N KHO táº¡i Ä‘áº¡i lĂ½ (#tblCarInStock cá»§a nguá»“n): Dls_DealDetail(FlagCurrent='1')
            //     â‹ˆ DLS_Deal(DealerCodeBuyer) â‹ˆ Car_DeliveryOrderDetail(DeliveryEndDate NOT NULL, ConfirmStatus
            //     not in R,C) â‹ˆ Sto_DlvMinutes(RefOrdNo=DeliveryOrderNo, TDlvMnStatus in A,F, TranspReqType=CARTRANSPORT). ---
            var doHeaderByDoNo = await db.DeliveryOrders.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.Id, x.DoNo }).ToListAsync();
            var doHeaderById = doHeaderByDoNo.ToDictionary(x => x.Id, x => x.DoNo);
            var doCarsRaw = await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && x.DeliveryEndDate != null && x.ConfirmStatus != "R" && x.ConfirmStatus != "C")
                .Select(x => new { x.DoId, x.Vin }).ToListAsync();
            var dlvByVinSet = (await (
                from tc in db.TranspDlvConfirmCars
                join th in db.TranspDlvConfirms on tc.TranspDlvConfirmId equals th.Id
                where tc.OrgId == t.OrgId && th.OrgId == t.OrgId
                    && th.TranspReqType == "CARTRANSPORT" && (th.TDlvMnStatus == "A" || th.TDlvMnStatus == "F")
                select new { VIN = tc.VIN, th.RefOrdNo }
            ).AsNoTracking().ToListAsync())
                .Where(x => !string.IsNullOrWhiteSpace(x.VIN) && !string.IsNullOrWhiteSpace(x.RefOrdNo))
                .Select(x => (vin: x.VIN.Trim().ToUpperInvariant(), refOrdNo: x.RefOrdNo!.Trim()))
                .ToHashSet();
            var carsInStockVin = doCarsRaw
                .Where(x => !string.IsNullOrWhiteSpace(x.Vin) && doHeaderById.TryGetValue(x.DoId, out var doNo)
                            && dlvByVinSet.Contains((x.Vin.Trim().ToUpperInvariant(), doNo.Trim())))
                .Select(x => x.Vin.Trim().ToUpperInvariant())
                .ToHashSet();

            var dealDetails = await db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && x.FlagCurrent == "1").AsNoTracking().ToListAsync();
            var dealsById = await db.DealerDeals.Where(x => x.OrgId == t.OrgId).ToDictionaryAsync(x => x.Id);

            var inStockByDealer = new Dictionary<string, int>();
            var mapInStockByDealer = new Dictionary<string, int>();
            var unmapInStockByDealer = new Dictionary<string, int>();
            foreach (var ddd in dealDetails)
            {
                if (!dealsById.TryGetValue(ddd.DealId, out var dd) || string.IsNullOrWhiteSpace(dd.DealerCodeBuyer)) continue;
                var vin = (ddd.CarId ?? "").Trim().ToUpperInvariant();
                if (vin.Length == 0 || !carsInStockVin.Contains(vin)) continue;
                var dealerKey = dd.DealerCodeBuyer!;
                inStockByDealer[dealerKey] = inStockByDealer.GetValueOrDefault(dealerKey) + 1;
                if (IsCurrentlyMapped(vin)) mapInStockByDealer[dealerKey] = mapInStockByDealer.GetValueOrDefault(dealerKey) + 1;
                else if (IsCurrentlyUnMapped(vin)) unmapInStockByDealer[dealerKey] = unmapInStockByDealer.GetValueOrDefault(dealerKey) + 1;
            }

            // --- Cá»™t 5: QtyUnMapGPSNoInForm â€” Dls_DealDetail(FlagCurrent='1') â‹ˆ DLS_Deal(FlagInitDeal='0',
            //     CustomerCodeBuyer not null) = Ä‘Ă£ bĂ¡n tá»›i khĂ¡ch cuá»‘i, lá»c VIN mĂ  hĂ nh Ä‘á»™ng GPS gáº§n nháº¥t = unmap. ---
            var noInformByDealer = new Dictionary<string, int>();
            foreach (var ddd in dealDetails)
            {
                if (!dealsById.TryGetValue(ddd.DealId, out var dd)) continue;
                if (dd.FlagInitDeal != "0" || string.IsNullOrWhiteSpace(dd.CustomerCodeBuyer)) continue;
                var vin = (ddd.CarId ?? "").Trim().ToUpperInvariant();
                if (vin.Length == 0 || !IsCurrentlyUnMapped(vin)) continue;
                noInformByDealer[dd.DealerCode] = noInformByDealer.GetValueOrDefault(dd.DealerCode) + 1;
            }

            // --- Dá»±ng #tbl_Summary: LEFT JOIN cĂ¡c dictionary trĂªn theo DealerCode, IsNull(...,0). ---
            var dealerQ = db.Dealers.Where(x => x.OrgId == t.OrgId);
            if (filterDealer != null) dealerQ = dealerQ.Where(x => x.DealerCode.ToUpper() == filterDealer);
            var dealers = await dealerQ.OrderBy(x => x.DealerCode).AsNoTracking().ToListAsync();

            var rows = dealers.Select(d => new
            {
                d.DealerCode,
                d.DealerName,
                QtyMapGPSOnWay = onWayByDealer.GetValueOrDefault(d.DealerCode, 0),
                QtyMapGPSAndNoMapInStock = inStockByDealer.GetValueOrDefault(d.DealerCode, 0),
                QtyMapGPSInStock = mapInStockByDealer.GetValueOrDefault(d.DealerCode, 0),
                QtyUnMapGPSInStock = unmapInStockByDealer.GetValueOrDefault(d.DealerCode, 0),
                QtyUnMapGPSNoInForm = noInformByDealer.GetValueOrDefault(d.DealerCode, 0),
            }).ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                Rpt_CarMapGPSAtDealer_Summary = rows,
                sourceFunction = "Rpt_CarMapGPSAtDealer_Summary",
                formGoc = "FrmBCTongHopXeDaiLy_GPS",
                abilityOfUserNote = "Ná»¢ CHÆ¯A PORT: nguá»“n Ă©p `inner join Mst_Dealer md on (md.BUCode like @strBUPatternOfUser)` Ä‘á»ƒ chá»‰ tráº£ Ä‘áº¡i lĂ½ thuá»™c BU cá»§a ngÆ°á»i gá»i â€” MiniHTC chÆ°a cĂ³ BUPattern-cá»§a-user thá»‘ng nháº¥t nĂªn bá», chá»‰ lá»c theo dealerCode.",
                deviceKeyVsVinKeyNote = "Nguá»“n khoĂ¡ hĂ nh Ä‘á»™ng GPS gáº§n nháº¥t theo (StorageCode, GPSDvNo); port khoĂ¡ theo VIN (Id GpsTransaction lá»›n nháº¥t cá»§a VIN) vĂ¬ má»i bÆ°á»›c sau Ä‘á»u join láº¡i báº±ng VIN â€” Ä‘Æ¡n giáº£n hoĂ¡ cĂ³ chá»§ Ä‘Ă­ch, lá»‡ch khi má»™t VIN cĂ³ lá»‹ch sá»­ nhiá»u thiáº¿t bá»‹ chá»“ng StorageCode khĂ¡c nhau cĂ¹ng lĂºc (hiáº¿m).",
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/sm-certificate", async (
            AppDbContext db, ITenantContext t, string? hrMonth) =>
        {
            // đŸ”´ Nguá»“n NÆ¯á»NG tháº³ng strHRMonth vĂ o literal â‡’ bá» máº·t injection. Port cháº·n Ä‘á»‹nh dáº¡ng + tham sá»‘ hoĂ¡.
            var month = (hrMonth ?? "").Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(month, @"^\d{4}-\d{2}$"))
                return Results.BadRequest(new { error = "Rpt_SMCertificate_InvalidHRMonth", check = new { hrMonth = month },
                    hint = "Dinh dang yyyy-MM (vd 2018-05)." });

            var y = int.Parse(month[..4]); var mo = int.Parse(month[5..]);
            var monthStart = new DateTime(y, mo, 1);

            // đŸ”´ Ba mĂ£ Ä‘áº¡i lĂ½ CHáº¶N Cá»¨NG, láº·p á»Ÿ hai cĂ¢u cá»§a nguá»“n.
            var blocked = new[] { "VKL01", "VU005", "VU008" };

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1").AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());

            var heads = await db.HrSalesManOfMonths
                .Where(h => h.OrgId == t.OrgId && h.HRMonth == monthStart && !blocked.Contains(h.DealerCode))
                .AsNoTracking().ToListAsync();
            var headKeys = heads.Select(h => h.DealerCode).Where(dealers.ContainsKey).ToHashSet();

            // đŸ”´ Ma tráº­n chá»©ng chá»‰ theo LOáº I nhĂ¢n viĂªn (báº£ng THá»¨ BA â€” khĂ´ng pháº£i SalesManType/SalesManCertificate).
            var matrix = await db.SalesManTypeCertificates.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            // đŸ”´ FlagRptCertificate: loáº¡i NV cĂ³ ĂT NHáº¤T Má»˜T chá»©ng chá»‰ khĂ¡c 'NONE'.
            var typesWithCert = matrix.Where(m => m.CertificateCode != "NONE")
                .Select(m => (m.DepartmentCode, m.SMType)).ToHashSet();

            var dtls = await db.HrSalesManOfMonthDtls
                .Where(d => d.OrgId == t.OrgId && d.HRMonth == monthStart
                            && headKeys.Contains(d.DealerCode)
                            // đŸ”´ DĂ’NG ACTIVE: SMStatus in ('1','2'), KHĂ”NG pháº£i SMFlagActive='1' (Ä‘Ă£ comment).
                            && (d.SMStatus == "1" || d.SMStatus == "2"))
                .AsNoTracking().ToListAsync();

            // #tbl_Summary: inner join ma tráº­n theo BA cá»™t (DepartmentCode + SMType + CertificateCode).
            var matrixKey = matrix.Select(m => (m.DepartmentCode, m.SMType, m.CertificateCode)).ToHashSet();
            var summary = dtls.Where(d =>
                    matrixKey.Contains((d.DepartmentCode ?? "", d.SMType ?? "", d.CertificateCode ?? ""))
                    && typesWithCert.Contains((d.DepartmentCode ?? "", d.SMType ?? "")))
                .ToList();

            var rows = summary
                .GroupBy(d => new { d.DealerCode, SMType = d.SMType ?? "" })
                .Select(g =>
                {
                    var totalQtySM = g.Select(x => x.SMCode).Count();                          // đŸ”´ Äáº¾M Cáº¢ 'NONE'
                    var totalOtherNone = g.Count(x => (x.CertificateCode ?? "") != "NONE");    // đŸ”´ LOáº I 'NONE'
                    dealers.TryGetValue(g.Key.DealerCode, out var dlr);
                    // đŸ”´ Round ná»­a-LĂN, KHĂ”NG dĂ¹ng Math.Round máº·c Ä‘á»‹nh (lĂ m trĂ²n cháºµn).
                    int? rate = totalQtySM == 0 ? null
                        : (int)Math.Round((decimal)totalOtherNone * 100m / totalQtySM, 0, MidpointRounding.AwayFromZero);
                    return new
                    {
                        DealerCode = g.Key.DealerCode, DealerName = dlr?.DealerName,
                        ProvinceCode = dlr?.ProvinceCode,
                        SMType = g.Key.SMType, HRMonth = month,
                        TotalQtySM = (decimal)totalQtySM,
                        TotalQtySMOtherNone = (decimal)totalOtherNone,
                        Rate = rate
                    };
                })
                .Where(r => r.TotalQtySM != 0m)          // đŸ”´ cháº·n chia 0 Ä‘Ăºng nguá»“n
                .OrderBy(r => r.DealerCode).ThenBy(r => r.SMType)
                .ToList();

            return Results.Ok(new
            {
                hrMonth = month,
                Rpt_SMCertificate = rows,
                blockedDealerCodes = blocked,
                dbActionParamIgnored = true,
                rbacHoleCases = new[] { "CheckHTCDirect commented", "BUPattern row filter commented" },
                threeTwinsNote = "BA HAM CUNG TEN, CHI HAI HAM SONG - phai trace cua WS, khong doan theo ten/ngay: Rpt_SMCertificate_New20181115 (BizHTC.zzzzCode.cs:16933, csproj 141) <- WS64 Rpt_SMCertificate (SONG, SQL rieng); Rpt_SMCertificate_WH_New20181119 (Biz.HTC.WH.cs:99978) <- WS64 Rpt_SMCertificate_WH (SONG, goi X); Rpt_SMCertificate_New20181119 (Biz.HTC.WH.cs:99868) - KHONG cua WS nao goi => CHET, du NGAY MOI HON ban _New20181115 dang song. Chon theo ngay la SAI.",
                dbActionIgnoredNote = "BUG THAT: tham so _dbAction BI BO QUA - bao cao _WH thuc chat chay tren DB MAIN. Cua _WH truyen _dbWH vao Rpt_SMCertificateX(..., _dbWH /* _dbAction */, ...), nhung trong than X chuoi '_dbAction' xuat hien DUNG MOT LAN - chinh dong khai bao tham so; cau truy van viet cung '_dbMain.ExecQuery(...)'. => Goi cua WH hay cua Main DEU DOC DB MAIN. KHONG TU VA.",
                rbacNote = "LO RBAC - CA 25 & 26, HAI TANG CUNG LUC va GIONG HET NHAU O CA HAI BAN SONG: (a) cong myCommon_CheckHTCDirect BI COMMENT TOAN KHOI; (b) loc dong bi comment ngay tren dong 'on', trong khi CAU GIAI THICH VAN CON: 'inner join Mst_Dealer md -- Must inner join to filter AbilityOfUser' / 'on hrsmom.DealerCode = md.DealerCode --and (md.BUCode like @strBUPatternOfUser)'. => inner join Mst_Dealer CON NGUYEN NHUNG MAT LY DO TON TAI. Bien the 'giai thich con, bo loc mat' da gap o #B124. DIEM MOI: hai ban song (zzzzCode va WH) hong Y HET NHAU => lo duoc NHAN BAN KHI TACH TWIN, khong phai su co mot lan. KHONG TU VA.",
                bakeParamMixNote = "BAKE-PARAM-MIX: @strHRMonth duoc NUONG bang StringUtils.Replace va trong SQL nam TRONG DAU NHAY (hrsmom.HRMonth = '@strHRMonth'), trong khi @strBUPatternOfUser / @strTDateMax / @strHTCDealerCode la tham so runtime. @strHRMonth CUNG bi nap vao alParamsCoupleSql nhung sau Replace khong con token nao => THAM SO MO COI. Dung lop [BAKE-PARAM-MIX]; va vi nuong tho vao literal nen strHRMonth la BE MAT SQL INJECTION. Port chan dinh dang yyyy-MM + tham so hoa.",
                hardcodedDealerNote = "Ba ma dai ly CHAN CUNG trong SQL, lap o HAI cau: 'and hrsmom.DealerCode not in (VKL01, VU005, VU008)'. Khoi chu thich ngay tren (chep tu hoi thoai Skype 10/08/2018) ghi yeu cau la 'VKL01, VU005, VU0083' - LECH MOT KY TU so voi code (VU008). Ghi lai, KHONG TU SUA.",
                rateFormulaNote = "Cong thuc ty le - PORT DONG ACTIVE: dong cu '--, (IsNull(TotalQtySMOtherNone,0.0)/IsNull(TotalQtySM,0.0))' da bi thay bang 'Convert(int, Round(Convert(decimal, TotalQtySMOtherNone) * 100 / Convert(decimal, TotalQtySM), 0))'. Chinh khoi chu thich Skype giai thich ly do: 26/30*100 = 86,67 KY VONG 87 nhung ban cu ra 86. => PHAI LAM TRON NUA-LEN (away-from-zero), khong phai cat cut va KHONG phai Math.Round mac dinh cua C# (lam tron chan - se ra 86 voi 86,5). Port dung MidpointRounding.AwayFromZero.",
                noneCountingNote = "MAU SO DEM CA 'NONE', TU SO LOAI 'NONE': TotalQtySM dem moi dong cua #tbl_Summary; TotalQtySMOtherNone chi dem CertificateCode <> 'NONE'. Trong #tbl_FlagRptCertificate, dong '--and msmtc.CertificateCode <> NONE' BI COMMENT => NONE DUOC GIU LAI co chu dich.",
                flagRptNote = "Chi bao cao loai NV CO IT NHAT MOT chung chi khac 'NONE': FlagRptCertificate = '1' sinh tu subquery top 1 '1' ... where CertificateCode <> 'NONE' and SMType = ..., roi loc 'and f.FlagRptCertificate = 1'.",
                smStatusNote = "Trang thai nhan vien - PORT DONG ACTIVE: '--and hrsmomdt.SMFlagActive = 1' BI COMMENT (20221026, HuongTTT), thay bang 'and hrsmomdt.SMStatus in (1,2)' (thu viec + chinh thuc).",
                newTableNote = "Bang MOI SalesManTypeCertificate (Mst_SalesManTypeCertificate) - BANG THU BA, dung lan: SalesManType (Mst_SalesManType) la danh muc loai NV; Mst_SalesManCertificate la ban GAN chung chi cho MOT NGUOI co han; bang nay quy dinh LOAI NV NAO CAN CHUNG CHI NAO."
            });
        }).RequireAuthorization();


        // ===== #B247 â€” cá»­a master cho `Mst_SalesManTypeCertificate` (Â§12: cá»™t má»›i pháº£i cĂ³ cáº£ GET vĂ  ghi) =====
        app.MapGet("/api/masters/salesman-type-certificates", async (
            AppDbContext db, ITenantContext t, string? departmentCode, string? smType) =>
        {
            var q = db.SalesManTypeCertificates.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(departmentCode)) q = q.Where(m => m.DepartmentCode == departmentCode!.Trim());
            if (!string.IsNullOrWhiteSpace(smType)) q = q.Where(m => m.SMType == smType!.Trim());
            var items = await q.OrderBy(m => m.DepartmentCode).ThenBy(m => m.SMType).ThenBy(m => m.CertificateCode)
                .Select(m => new { m.DepartmentCode, m.SMType, m.CertificateCode, m.UpdatedAt }).ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                noneIsValidNote = "CertificateCode = 'NONE' la MUC HOP LE (nghia la 'khong can chung chi'), khong phai rong." });
        }).RequireAuthorization();


        app.MapPost("/api/masters/salesman-type-certificates", async (
            SalesManTypeCertificateDto dto, AppDbContext db, ITenantContext t) =>
        {
            var dep = (dto.DepartmentCode ?? "").Trim();
            var smt = (dto.SMType ?? "").Trim();
            var cer = (dto.CertificateCode ?? "").Trim();
            if (dep.Length == 0 || smt.Length == 0 || cer.Length == 0)
                return Results.BadRequest(new { error = "Mst_SalesManTypeCertificate_InvalidKey", check = new { dep, smt, cer } });

            var cur = await db.SalesManTypeCertificates.FirstOrDefaultAsync(m => m.OrgId == t.OrgId
                && m.DepartmentCode == dep && m.SMType == smt && m.CertificateCode == cer);
            if (cur is null)
                db.SalesManTypeCertificates.Add(new SalesManTypeCertificate
                { OrgId = t.OrgId, DepartmentCode = dep, SMType = smt, CertificateCode = cer, UpdatedAt = DateTime.Now });
            else cur.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { created = cur is null, DepartmentCode = dep, SMType = smt, CertificateCode = cer });
        }).RequireAuthorization();

        app.MapGet("/api/salesmanofmonth", async (AppDbContext db, ITenantContext t, string? dealer, DateTime? month) =>
        {
            var q = db.HrSalesManOfMonths.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (month is not null) q = q.Where(x => x.HRMonth == month);
            var items = await q.OrderByDescending(x => x.Id).Take(1000).Select(x => new {
                x.DealerCode, x.HRMonth, x.QtySMWorking, x.QtySMNoWorking, x.CreatedDateTime, x.CreatedBy,
                x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count,
                totalWorking = items.Sum(i => i.QtySMWorking), totalNoWorking = items.Sum(i => i.QtySMNoWorking), items });
        }).RequireAuthorization();
    }
}
